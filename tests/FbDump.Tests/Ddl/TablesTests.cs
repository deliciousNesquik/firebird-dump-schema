using System.Globalization;

namespace FbDump.Tests;

/// <summary>
/// <see cref="Tables.Table"/> — a table's DDL from its <see cref="TableRecord"/> and
/// <see cref="ColumnRecord"/>s: the multi-line <c>CREATE [GLOBAL TEMPORARY] TABLE</c>, one column per line,
/// and the <c>ALTER TABLE</c> statements the engine keeps elsewhere — an identity column's generation and
/// increment, the table's <c>SQL SECURITY</c> — with the table's and its columns' comments behind them.
/// These strings are the canonical output of the product (ADR-0002); the seed database's tables are the
/// data where they have them, so the round-trip of Task 24 meets exactly these.
/// </summary>
public class TablesTests
{
    // -- inputs --

    // UTF8 is the database's default here; WIN1251 is the set the collation test's WIN1251 column is of.
    // The ids are the engine's own.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);
    static readonly CharacterSetRecord Win1251 = new("WIN1251", 52, "WIN1251", 1, "SYSDBA", null, 1);

    // The engine's collations the tests name, by their number within their character set (live):
    // UNICODE_CI_AI is 4 of UTF8, PXW_CYRL is 1 of WIN1251.
    static readonly CollationRecord UnicodeCiAi = new("UNICODE_CI_AI", 4, 4, "UNICODE", 7, null, "SYSDBA", null, 1);
    static readonly CollationRecord PxwCyrl = new("PXW_CYRL", 1, 52, "PXW_CYRL", 1, null, "SYSDBA", null, 1);

    static DdlContext Context(IReadOnlyList<CollationRecord>? collations = null, Func<string, bool>? isKeyword = null) =>
        new([], isKeyword ?? Keywords.IsKeyword, "SYSDBA", [Utf8, Win1251], collations ?? [UnicodeCiAi, PxwCyrl], "UTF8");

    // A type as RDB$FIELDS stores it, by the columns a domain reads.
    static DataTypeInfo Type(int fieldType, int subType = 0, int length = 0, int scale = 0, int? precision = null,
        int? characters = null, int? charset = null, int? collation = null, int? segment = null, int? dimensions = null,
        IReadOnlyList<(int Lower, int Upper)>? bounds = null) =>
        new(fieldType, subType, length, scale, precision, characters, charset, collation, segment, dimensions, bounds);

    // BIGINT, as an identity column carries it.
    static DataTypeInfo Bigint() => Type(16, 0, 8);

    static ColumnRecord Col(string name, DataTypeInfo? type = null, int position = 0, string? @default = null,
        bool notNull = false, IdentityInfo? identity = null, int? collation = null, string? computed = null,
        string? description = null, string domain = "T_ID", bool domainUserDefined = false) =>
        new("T", name, position, domain, domainUserDefined, type ?? Type(8, 0, 4), @default, computed, notNull,
            identity, collation, description, 0);

    static IdentityInfo Identity(int type = 0, long? initial = null, int? increment = null, string generator = "T_ID_SEQ") =>
        new(type, generator, initial, increment);

    static TableRecord Table(params ColumnRecord[] columns) => Table_("T", columns);

    static TableRecord Table_(string name, ColumnRecord[] columns, int relationType = TableRecord.Persistent,
        bool? sqlSecurity = null, string? external = null, string? description = null, string owner = "SYSDBA") =>
        new(name, relationType, sqlSecurity, external, owner, description, 0, columns);

    static Artifact In(string path, string sql, Phase phase) => new(path, sql, false, phase);

    const string Path = "07_TABLES/T.sql";

    // The numbered layout's file for a table: named after it, whatever its name is.
    static string PathOf(string table) => $"07_TABLES/{table}.sql";

    // ---- the shape ----

    [Fact]
    public void A_two_column_table_is_one_multi_line_artifact_in_the_numbered_layout()
    {
        // One line and two blanks per column, a comma after every column but the last, the closing
        // parenthesis alone on the last line. No terminator and no trailing newline: the renderer adds both.
        var table = Table(
            Col("ID", notNull: true),
            Col("CITY", Type(37, 0, 20, 0, characters: 10, charset: 4, collation: 0), position: 1, @default: "'anon'"));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  ID INTEGER NOT NULL,\n  CITY VARCHAR(10) DEFAULT 'anon'\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void A_single_column_table_has_no_comma_and_the_parenthesis_still_on_its_own_line()
    {
        var table = Table(Col("ID"));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  ID INTEGER\n)", Phase.Table)], Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void The_columns_are_written_in_the_order_the_record_carries_them()
    {
        // The reader hands them from the left; the generator does not sort — the caller's order is the
        // declaration's.
        var table = Table(Col("B", position: 1), Col("A"));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  B INTEGER,\n  A INTEGER\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    // ---- the default and the not null ----

    [Fact]
    public void The_default_is_the_catalogs_stripped_source_verbatim_and_the_not_null_is_the_flags()
    {
        // RDB$DEFAULT_SOURCE without its keyword (CatalogText.Default), nothing re-spelled; NOT NULL from
        // RDB$NULL_FLAG — never from a constraint: the signature takes no constraints at all.
        var table = Table(Col("N", @default: "CURRENT_TIMESTAMP", notNull: true));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  N INTEGER DEFAULT CURRENT_TIMESTAMP NOT NULL\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  N INTEGER\n)", Phase.Table)],
            Tables.Table(table, [Col("N", @default: null, notNull: false)], Context()));
    }

    [Fact]
    public void A_column_based_on_a_user_domain_is_written_by_that_domains_name()
    {
        // The column's type is its domain: altering the domain later must reach the column again, so the
        // domain's type is never inlined here (a column of the engine's own domain is spelled out instead).
        var table = Table(Col("D", domain: "LC_DOM_INT", domainUserDefined: true, notNull: true));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  D LC_DOM_INT NOT NULL\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    // ---- the global temporary forms ----

    [Fact]
    public void A_global_temporary_table_of_type_4_keeps_its_rows_to_the_end_of_the_connection()
    {
        // RDB$RELATION_TYPE 4 is the PRESERVE form, 5 the DELETE one — the record's constants carry both.
        var table = Table_(
            "T", [Col("ID")], relationType: TableRecord.GlobalTemporaryPreserveRows);
        Assert.Equal([In(Path, "CREATE GLOBAL TEMPORARY TABLE T (\n  ID INTEGER\n)\nON COMMIT PRESERVE ROWS", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void A_global_temporary_table_of_type_5_loses_its_rows_at_every_commit()
    {
        var table = Table_(
            "T", [Col("ID")], relationType: TableRecord.GlobalTemporaryDeleteRows);
        Assert.Equal([In(Path, "CREATE GLOBAL TEMPORARY TABLE T (\n  ID INTEGER\n)\nON COMMIT DELETE ROWS", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    // ---- the external form ----

    [Fact]
    public void An_external_table_names_its_file_in_an_external_file_clause()
    {
        // EXTERNAL [FILE] of the grammar: FILE is written always, as the 1.x tool wrote it — one spelling.
        var table = Table_("EXT_DATA", [Col("LINE", Type(37, 0, 80, 0, characters: 20, charset: 4, collation: 0))],
            external: "/tmp/data.txt");
        Assert.Equal([In(PathOf("EXT_DATA"), "CREATE TABLE EXT_DATA EXTERNAL FILE '/tmp/data.txt' (\n  LINE VARCHAR(20)\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void The_external_path_is_a_literal_with_its_quotes_doubled()
    {
        var table = Table_("EXT_DATA", [Col("LINE")], external: "/tmp/it's.txt");
        Assert.Equal([In(PathOf("EXT_DATA"), "CREATE TABLE EXT_DATA EXTERNAL FILE '/tmp/it''s.txt' (\n  LINE INTEGER\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    // ---- the computed column ----

    [Fact]
    public void A_computed_column_is_its_name_and_the_catalogs_own_expression_and_nothing_else()
    {
        // RDB$COMPUTED_SOURCE is the parenthesized expression as stored (CatalogText.Computed has taken a
        // stray trailing parenthesis off): the clause is written around it as it is, and a computed column
        // takes no type, default, NOT NULL or COLLATE — the engine keeps none of those with it.
        var table = Table(Col("FULL_NAME", computed: "(FIRST_NAME || LAST_NAME)", notNull: true, @default: "'x'"));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  FULL_NAME COMPUTED BY (FIRST_NAME || LAST_NAME)\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    // ---- the identity columns ----

    [Fact]
    public void An_identity_column_is_declared_by_default_and_an_alter_makes_it_always()
    {
        // The engine's create only ever says GENERATED BY DEFAULT AS IDENTITY — the base every identity
        // column needs — and the record's ALWAYS becomes an alter on its own (TableAlter), as the 1.x tool
        // and the live seed's dump wrote it.
        var table = Table(Col("ID", Bigint(), identity: Identity(type: 0)));
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table),
            In(Path, "ALTER TABLE T ALTER COLUMN ID SET GENERATED ALWAYS", Phase.TableAlter),
        ], Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void An_identity_by_default_column_needs_no_alter()
    {
        // GENERATED BY DEFAULT is what the create already says: altering it again would say nothing.
        var table = Table(Col("ID", Bigint(), identity: Identity(type: 1)));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void A_start_with_value_is_written_with_the_identity_declaration_when_it_has_one()
    {
        // The engine keeps the column's START WITH on its own sequence (IdentityInfo.InitialValue); zero
        // and null are what the engine writes when no start was declared, and nothing is written then.
        var table = Table(Col("ID", Bigint(), identity: Identity(type: 0, initial: 100)));
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY (START WITH 100)\n)", Phase.Table),
            In(Path, "ALTER TABLE T ALTER COLUMN ID SET GENERATED ALWAYS", Phase.TableAlter),
        ], Tables.Table(table, table.Columns, Context()));
        Assert.Equal(
            [In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table)],
            Tables.Table(Table(Col("ID", Bigint(), identity: Identity(type: 1, initial: 0))),
                [Col("ID", Bigint(), identity: Identity(type: 1, initial: 0))], Context()));
    }

    [Fact]
    public void An_increment_off_the_default_one_is_an_alter_of_its_own()
    {
        // The create says nothing of the increment — the engine's default 1 is what it gets — so the
        // record's increment becomes SET INCREMENT BY when it is neither 1 nor the un-storable 0, as the
        // 1.x tool wrote it. An identity column takes no DEFAULT, NOT NULL or COLLATE clause of its own.
        var table = Table(Col("ID", Bigint(), identity: Identity(type: 1, increment: 5), notNull: true));
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table),
            In(Path, "ALTER TABLE T ALTER COLUMN ID SET INCREMENT BY 5", Phase.TableAlter),
        ], Tables.Table(table, table.Columns, Context()));
        Assert.Equal(
            [In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table)],
            Tables.Table(Table(Col("ID", Bigint(), identity: Identity(type: 1, increment: 1))),
                [Col("ID", Bigint(), identity: Identity(type: 1, increment: 1))], Context()));
        Assert.Equal(
            [In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table)],
            Tables.Table(Table(Col("ID", Bigint(), identity: Identity(type: 1, increment: 0))),
                [Col("ID", Bigint(), identity: Identity(type: 1, increment: 0))], Context()));
    }

    [Fact]
    public void Two_identity_columns_get_their_alters_in_column_order()
    {
        var table = Table(
            Col("ID", Bigint(), identity: Identity(type: 0, increment: 5)),
            Col("N", Bigint(), position: 1, identity: Identity(type: 1, increment: 2)));
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY,\n  N BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table),
            In(Path, "ALTER TABLE T ALTER COLUMN ID SET GENERATED ALWAYS", Phase.TableAlter),
            In(Path, "ALTER TABLE T ALTER COLUMN ID SET INCREMENT BY 5", Phase.TableAlter),
            In(Path, "ALTER TABLE T ALTER COLUMN N SET INCREMENT BY 2", Phase.TableAlter),
        ], Tables.Table(table, table.Columns, Context()));
    }

    // ---- the sql security ----

    [Fact]
    public void A_sql_security_choice_is_an_alter_of_its_own_whatever_it_is()
    {
        // RDB$SQL_SECURITY non-null — DEFINER for true, INVOKER for false — is written as its own statement,
        // and null (Firebird 3, or never declared) says nothing: the table keeps the database's default.
        var definer = Table_("T", [Col("ID")], sqlSecurity: true);
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID INTEGER\n)", Phase.Table),
            In(Path, "ALTER TABLE T ALTER SQL SECURITY DEFINER", Phase.TableAlter),
        ], Tables.Table(definer, definer.Columns, Context()));
        var invoker = Table_("T", [Col("ID")], sqlSecurity: false);
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID INTEGER\n)", Phase.Table),
            In(Path, "ALTER TABLE T ALTER SQL SECURITY INVOKER", Phase.TableAlter),
        ], Tables.Table(invoker, invoker.Columns, Context()));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  ID INTEGER\n)", Phase.Table)],
            Tables.Table(Table(Col("ID")), new[] { Col("ID") }, Context()));
    }

    // ---- the collation ----

    [Fact]
    public void A_character_column_carries_its_collation_when_it_is_not_the_sets_default()
    {
        // TypeSpeller.Collation decides, from the column's own RDB$COLLATION_ID: written when the column
        // names another collation than its character set's default, left out when it is the default (0, the
        // set's own) or the column has none.
        var table = Table(Col("CITY", Type(37, 0, 160, 0, characters: 40, charset: 4), collation: 4));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  CITY VARCHAR(40) COLLATE UNICODE_CI_AI\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  CITY VARCHAR(40)\n)", Phase.Table)],
            Tables.Table(Table(Col("CITY", Type(37, 0, 160, 0, characters: 40, charset: 4), collation: 0)),
                [Col("CITY", Type(37, 0, 160, 0, characters: 40, charset: 4), collation: 0)], Context()));
    }

    [Fact]
    public void A_non_character_column_is_never_asked_for_a_collation()
    {
        // Only a character type has a collation: a number in RDB$COLLATION_ID of anything else is catalog
        // garbage the 1.x tool passed over, not a clause — not even asked for, for it would fail to resolve.
        var table = Table(Col("N", Type(8, 0, 4, 0, 0), collation: 4));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  N INTEGER\n)", Phase.Table)], Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void A_win1251_column_takes_its_own_character_set_and_collation()
    {
        var table = Table(Col("CYR", Type(37, 0, 20, 0, characters: 10, charset: 52), collation: 1));
        Assert.Equal([In(Path, "CREATE TABLE T (\n  CYR VARCHAR(10) CHARACTER SET WIN1251 COLLATE PXW_CYRL\n)", Phase.Table)],
            Tables.Table(table, table.Columns, Context()));
    }

    // ---- the comments ----

    [Fact]
    public void The_tables_comment_and_its_columns_come_after_every_definition_statement()
    {
        // The table's own comment first, then one per described column in column order; a comment is an
        // artifact of its own — a comment in front of a definition would leave it unterminated.
        var table = Table_("T", [
            Col("ID", notNull: true, description: "the key"),
            Col("CITY", position: 1),
            Col("NOTE", Type(261, 1, 8, segment: 80, charset: 4, collation: 0), position: 2, description: "it's\na note"),
        ], description: "the table");
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID INTEGER NOT NULL,\n  CITY INTEGER,\n  NOTE BLOB SUB_TYPE 1\n)", Phase.Table),
            In(Path, "COMMENT ON TABLE T IS 'the table'", Phase.Comment),
            In(Path, "COMMENT ON COLUMN T.ID IS 'the key'", Phase.Comment),
            In(Path, "COMMENT ON COLUMN T.NOTE IS 'it''s\na note'", Phase.Comment),
        ], Tables.Table(table, table.Columns, Context()));
    }

    // ---- names ----

    [Fact]
    public void A_keyword_table_or_column_name_is_quoted_and_the_column_comment_with_it()
    {
        var table = Table_("SESSION", [Col("SESSION", description: "a keyword for both")]);
        Assert.Equal([In(PathOf("SESSION"), "CREATE TABLE \"SESSION\" (\n  \"SESSION\" INTEGER\n)", Phase.Table),
            In(PathOf("SESSION"), "COMMENT ON COLUMN \"SESSION\".\"SESSION\" IS 'a keyword for both'", Phase.Comment),
        ], Tables.Table(table, table.Columns, Context()));
    }

    // ---- failures ----

    [Fact]
    public void A_column_whose_type_cannot_be_spelled_fails_naming_the_table_and_the_column()
    {
        var table = Table(Col("GOOD"), Col("BAD", Type(45, length: 8), position: 1));
        var error = Assert.Throws<InvalidOperationException>(() => Tables.Table(table, table.Columns, Context()));
        Assert.Equal("table T column BAD has field type 45, which no declaration spells", error.Message);
    }

    [Fact]
    public void A_column_whose_collation_the_snapshot_does_not_have_fails_naming_the_column()
    {
        var table = Table(Col("CITY", Type(37, 0, 160, 0, characters: 40, charset: 4), collation: 99));
        var error = Assert.Throws<InvalidOperationException>(() => Tables.Table(table, table.Columns, Context()));
        Assert.Equal("table T column CITY names collation 99 of character set 4, which the snapshot does not have", error.Message);
    }

    // ---- what every generator promises ----

    [Fact]
    public void Every_artifact_is_one_unterminated_non_psql_statement_in_the_numbered_layout()
    {
        var table = Table_(
            "A",
            [
                Col("ID", Bigint(), identity: Identity(type: 0, increment: 5), notNull: true, description: "d"),
                Col("NOTE", Type(261, 0, 8, segment: 100, charset: 4, collation: 0), position: 1),
            ],
            sqlSecurity: true);
        var artifacts = Tables.Table(table, table.Columns, Context()).ToList();
        Assert.Equal(5, artifacts.Count);
        Assert.All(artifacts, a =>
        {
            Assert.False(a.Psql);
            Assert.DoesNotContain(";", a.Sql);
            Assert.False(a.Sql.StartsWith("--", StringComparison.Ordinal));
            Assert.Equal(a.Sql.Trim(), a.Sql);
            Assert.StartsWith("07_TABLES/", a.Path);
        });
        Assert.Equal(
        [
            "CREATE TABLE A (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY,\n  NOTE BLOB SEGMENT SIZE 100\n)",
            "ALTER TABLE A ALTER COLUMN ID SET GENERATED ALWAYS",
            "ALTER TABLE A ALTER COLUMN ID SET INCREMENT BY 5",
            "ALTER TABLE A ALTER SQL SECURITY DEFINER",
            "COMMENT ON COLUMN A.ID IS 'd'",
        ], artifacts.Select(a => a.Sql));
        Assert.Equal([Phase.Table, Phase.TableAlter, Phase.TableAlter, Phase.TableAlter, Phase.Comment], artifacts.Select(a => a.Phase));
    }

    // The same rule by name: the identity clause is what makes the column not null, and the create says it
    // once, with the identity.

    [Fact]
    public void An_identity_column_takes_no_default_not_null_or_collate_of_its_own()
    {
        // GENERATED ... AS IDENTITY makes the column not null by itself; the record's flag is what the
        // engine keeps with the identity, and the create says it once, with the identity.
        var table = Table(Col("ID", Bigint(), identity: Identity(type: 1, increment: 5), notNull: true));
        Assert.Equal(
        [
            In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY\n)", Phase.Table),
            In(Path, "ALTER TABLE T ALTER COLUMN ID SET INCREMENT BY 5", Phase.TableAlter),
        ], Tables.Table(table, table.Columns, Context()));
    }

    [Fact]
    public void The_numbers_do_not_depend_on_the_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            Assert.NotEqual("-2", (-2).ToString(CultureInfo.CurrentCulture));
            var table = Table(
                Col("ID", Bigint(), identity: Identity(type: 1, initial: -5, increment: -1)),
                Col("M", Type(16, 2, 8, -2, 12), position: 1, @default: "-2.5"));
            Assert.Equal(
            [
                In(Path, "CREATE TABLE T (\n  ID BIGINT GENERATED BY DEFAULT AS IDENTITY (START WITH -5),\n  M DECIMAL(12,2) DEFAULT -2.5\n)", Phase.Table),
                In(Path, "ALTER TABLE T ALTER COLUMN ID SET INCREMENT BY -1", Phase.TableAlter),
            ], Tables.Table(table, table.Columns, Context()));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
