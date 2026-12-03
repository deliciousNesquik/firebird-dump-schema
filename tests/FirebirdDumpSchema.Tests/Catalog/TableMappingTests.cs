namespace FirebirdDumpSchema.Tests;

/// <summary>
/// Tables with their columns, views with theirs, constraints and indices: the rows of their queries into
/// <see cref="CatalogMapping"/>, composed. What is pinned: a column's identity, its domain, its default
/// and computed expression; a table's type and SQL security; a foreign key's partner through the
/// constraints of every table; NOT NULL made from the columns; a constraint's index left out of the
/// indices; and the system rows left out everywhere but where they are needed.
/// </summary>
public class TableMappingTests : IDisposable
{
    // A dropped stray parenthesis is reported; the warnings land here.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public TableMappingTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    static string Pad(string text) => CatalogRows.Char(text);

    // -- tables and columns --

    [Fact]
    public void Tables_come_sorted_by_name_with_their_columns_by_position_and_without_the_engine_s()
    {
        var tables = CatalogMapping.Tables(
        [
            Table("ORDERS", type: 0, security: true, owner: "OPS", description: "orders"),
            Table("RDB$SYSTEM", type: 0, security: false, flag: 1),
            Table("TMP", type: 4, security: false),
            Table("LOG", type: 5, security: null),
            Table("EXT", type: 2, security: null, file: "ext.dat"),
        ],
        [
            Column("ORDERS", "N", 1, domain: "RDB$2", identityType: 1, generator: "GEN_N", identityIncrement: 1),
            Column("ORDERS", "ID", 0, domain: "RDB$1", identityType: 0, generator: "GEN_ID", identityInitial: 100, identityIncrement: 5),
            Column("LOG", "L", 0, domain: "RDB$6"),
            Column("NOWHERE", "Z", 0, domain: "RDB$7"),
        ], []);
        Assert.Equal(["EXT", "LOG", "ORDERS", "TMP"], tables.Select(table => table.Name));
        var orders = tables[2];
        Assert.Equal(["ID", "N"], orders.Columns.Select(column => column.Name));
        Assert.Equal<(string?, string?, bool, int, bool?)>(("OPS", "orders", false, TableRecord.Persistent, true), (orders.OwnerName, orders.Description, orders.IsSystem, orders.RelationType, orders.SqlSecurity));
        Assert.Equal([false, true, false, true], tables.Select(table => table.IsGlobalTemporary));
        Assert.Equal([4, 5], new[] { tables[3].RelationType, tables[1].RelationType });
        Assert.Equal("ext.dat", tables[0].ExternalFile);
        Assert.Null(tables[1].SqlSecurity);
    }

    [Fact]
    public void A_column_declared_with_a_user_domain_is_marked_so_and_the_engine_s_record_is_not_a_domain()
    {
        var tables = CatalogMapping.Tables([Table("T")],
        [
            Column("T", "X", 0, domain: "USER_DOM", domainFlag: 0),
            Column("T", "Y", 1, domain: "RDB$3", domainFlag: 1),
            Column("T", "Z", 2, domain: "RDB$4", domainFlag: null),
        ], []);
        Assert.Equal([true, false, false], tables[0].Columns.Select(column => column.IsDomainUserDefined));
        Assert.Equal(["USER_DOM", "RDB$3", "RDB$4"], tables[0].Columns.Select(column => column.DomainName));
    }

    [Fact]
    public void An_identity_column_carries_its_generation_and_the_start_and_increment_of_its_sequence()
    {
        var columns = CatalogMapping.Tables([Table("T")],
        [
            Column("T", "ID", 0, domain: "RDB$1", identityType: 0, generator: "GEN_ID", identityInitial: 100, identityIncrement: 5, length: 4),
            Column("T", "N", 1, domain: "RDB$2", identityType: 1, generator: "GEN_N", identityIncrement: 1),
            Column("T", "X", 2, domain: "RDB$5"),
        ], [])[0].Columns;
        Assert.True(columns[0].IsIdentity);
        Assert.Equal(new IdentityInfo(0, "GEN_ID", 100, 5), columns[0].Identity);
        Assert.Equal(new IdentityInfo(1, "GEN_N", null, 1), columns[1].Identity);
        Assert.Null(columns[2].Identity);
        Assert.False(columns[2].IsIdentity);
        Assert.Equal(new DataTypeInfo(7, 0, 4, 0, null, null, null, null, null, 0, null), columns[0].Type);
    }

    [Fact]
    public void A_column_loses_the_default_keyword_and_a_computed_expression_its_stray_parenthesis()
    {
        var columns = CatalogMapping.Tables([Table("T")],
        [
            Column("T", "X", 0, notNull: 1, defaultSource: "=1"),
            Column("T", "C", 1, computed: "(a + b)))"),
            Column("T", "P", 2, defaultSource: "DEFAULT 'x'"),
        ], [])[0].Columns;
        Assert.Equal("1", columns[0].DefaultSource);
        Assert.True(columns[0].NotNull);
        Assert.Null(columns[0].ComputedSource);
        Assert.Equal("(a + b)", columns[1].ComputedSource);
        Assert.True(columns[1].IsComputed);
        Assert.Null(columns[1].DefaultSource);
        Assert.Equal("'x'", columns[2].DefaultSource);
        Assert.False(columns[2].NotNull);
        Assert.Equal("[WARNING] computed expression of T.C carries 2 stray character(s) after its last balanced parenthesis; they were dropped\n",
            stderr.ToString());
    }

    [Fact]
    public void A_column_of_the_engine_is_left_out_even_under_a_user_table()
    {
        var columns = CatalogMapping.Tables([Table("T")], [Column("T", "A", 0), Column("T", "SYS", 1, flag: 1), Column("T", "B", 2, flag: null)], [])[0].Columns;
        Assert.Equal(["A", "B"], columns.Select(column => column.Name));
        Assert.Equal([false, false], columns.Select(column => CatalogText.IsSystem(column.SystemFlag)));
    }

    [Fact]
    public void On_a_firebird_3_server_a_table_s_sql_security_reads_as_not_declared()
    {
        // The Firebird 3 form of the query selects no RDB$SQL_SECURITY; nothing was declared, and
        // nothing is written.
        var table = Assert.Single(CatalogMapping.Tables([Table("T", firebird3: true)], [], []));
        Assert.Null(table.SqlSecurity);
        Assert.Empty(table.Columns);
    }

    [Fact]
    public void A_column_s_comment_and_collation_come_along()
    {
        var column = CatalogMapping.Tables([Table("T")], [Column("T", "NAME", 0, type: 37, length: 40, charLength: 20, charset: 51, collation: 73, description: "who ordered")], [])[0].Columns[0];
        Assert.Equal<(int?, string?)>((73, "who ordered"), (column.CollationId, column.Description));
        Assert.Equal<(int, int, int?, int?)>((37, 40, 20, 51), (column.Type.FieldType, column.Type.FieldLength, column.Type.CharacterLength, column.Type.CharacterSetId));
    }

    [Fact]
    public void An_array_column_carries_the_bounds_of_its_domain_s_dimensions_whatever_the_domain()
    {
        // Live, Firebird 5.0.3: a column on an array domain takes the domain's bounds; a column declared
        // INTEGER[1:2] with no domain of its own gets a record of the engine's (RDB$65 that day) with
        // bounds of its own — which is why the bounds are looked up by the column's RDB$FIELD_SOURCE,
        // not among the user domains.
        var columns = CatalogMapping.Tables([Table("T")],
        [
            Column("T", "A", 0, domain: "LC_DOM_ARR", domainFlag: 0, type: 8, length: 4, dimensions: 2),
            Column("T", "C", 1, domain: "RDB$65", dimensions: 1),
            Column("T", "N", 2, domain: "RDB$66"),
        ],
        [
            CatalogRows.Dimension("LC_DOM_ARR", 1, 0, 4),
            CatalogRows.Dimension("LC_DOM_ARR", 0, 1, 3),
            CatalogRows.Dimension("RDB$65", 0, 1, 2),
        ]).Single().Columns;
        Assert.Equal([(1, 3), (0, 4)], columns[0].Type.Bounds);
        Assert.Equal([(1, 2)], columns[1].Type.Bounds);
        Assert.Equal(("RDB$65", false, 1), (columns[1].DomainName, columns[1].IsDomainUserDefined, columns[1].Type.Dimensions));
        Assert.Null(columns[2].Type.Bounds);
    }

    // -- views --

    [Fact]
    public void Views_carry_their_source_their_columns_and_their_security()
    {
        var views = CatalogMapping.Views(
        [
            View("V1", " select 1 from t\r\n", security: true, owner: "OPS"),
            View("RDB$SYSTEM_VIEW", null, flag: 1),
        ],
        [
            ViewColumn("V1", "A", 1, "second"),
            ViewColumn("V1", "B", 0, null),
        ]);
        var v1 = Assert.Single(views);
        Assert.Equal(" select 1 from t\r\n", v1.Source);
        Assert.Equal<(string?, bool?)>(("OPS", true), (v1.OwnerName, v1.SqlSecurity));
        Assert.Equal<(int?, bool)>((0, false), (v1.SystemFlag, v1.IsSystem));
        Assert.Equal(["B", "A"], v1.Columns.Select(column => column.Name));
        Assert.Equal([null, "second"], v1.Columns.Select(column => column.Description));
    }

    [Fact]
    public void On_a_firebird_3_server_a_view_s_sql_security_reads_as_not_declared()
    {
        var view = Assert.Single(CatalogMapping.Views([View("V", "select 1", firebird3: true)], []));
        Assert.Null(view.SqlSecurity);
        Assert.Empty(view.Columns);
    }

    // -- constraints --

    [Fact]
    public void Constraints_come_sorted_per_table_with_their_segments_and_a_foreign_key_with_its_partner()
    {
        var constraints = CatalogMapping.Constraints(
        [
            Constraint("INTEG_3", "PRIMARY KEY", "P", index: "RDB$PRIMARY2", relationFlag: 0),
            Constraint("PK_O", "PRIMARY KEY", "ORDERS", index: "RDB$PRIMARY1", relationFlag: null),
            Constraint("FK_O_P", "FOREIGN KEY", "ORDERS", index: "RDB$FOREIGN3", partner: "INTEG_3", match: "SIMPLE", update: "CASCADE", delete: "RESTRICT", relationFlag: 0),
            Constraint("CK_O", "CHECK", "ORDERS", relationFlag: 0),
            Constraint("PK_SYS", "PRIMARY KEY", "RDB$SYSTEM", index: "RDB$PRIMARY9", relationFlag: 1),
            Constraint("FK_T_SYS", "FOREIGN KEY", "T", index: "RDB$FOREIGN7", partner: "PK_SYS", match: "SIMPLE", update: "NO ACTION", delete: "NO ACTION", relationFlag: 0),
        ],
        [
            Segment("RDB$PRIMARY1", "ID", 0),
            Segment("RDB$PRIMARY2", "A", 1),
            Segment("RDB$PRIMARY2", "B", 0),
            Segment("RDB$PRIMARY9", "S1", 0),
            Segment("RDB$FOREIGN3", "CUST_ID", 0),
            Segment("RDB$FOREIGN7", "SYS_ID", 0),
        ],
        [
            Check("CK_O", "RDB$TRIGGER_11", "CHECK (X > 0)"),
            Check("CK_O", "RDB$TRIGGER_12", "CHECK (X > 0)"),
        ],
        [
            NotNull("ORDERS", "X", 2),
            NotNull("P", "B", 1),
        ]);
        Assert.Equal([("ORDERS", "CK_O"), ("ORDERS", "FK_O_P"), ("ORDERS", "PK_O"), ("ORDERS", "X"), ("P", "B"), ("P", "INTEG_3"), ("T", "FK_T_SYS")],
            constraints.Select(c => (c.RelationName, c.Name)));
        Assert.Equal([ConstraintKind.Check, ConstraintKind.ForeignKey, ConstraintKind.PrimaryKey, ConstraintKind.NotNull, ConstraintKind.NotNull, ConstraintKind.PrimaryKey, ConstraintKind.ForeignKey],
            constraints.Select(c => c.Kind));

        var primaryKey = constraints[2];
        Assert.Equal(["ID"], primaryKey.Segments);
        Assert.Equal("RDB$PRIMARY1", primaryKey.IndexName);
        Assert.Equal("CHECK (X > 0)", constraints[0].CheckSource);
        Assert.Null(constraints[0].IndexName);

        var foreignKey = constraints[1];
        Assert.Equal(["CUST_ID"], foreignKey.Segments);
        Assert.Equal<(string?, string?)>(("P", "INTEG_3"), (foreignKey.PartnerRelationName, foreignKey.PartnerConstraintName));
        // The partner's columns in index order, whatever order the rows came in.
        Assert.Equal(["B", "A"], foreignKey.PartnerSegments);
        Assert.Equal<(string?, string?, string?)>(("SIMPLE", "CASCADE", "RESTRICT"), (foreignKey.MatchOption, foreignKey.UpdateRule, foreignKey.DeleteRule));

        // A foreign key may reference the engine's table: its constraint is not dumped, but it is read.
        Assert.Equal("RDB$SYSTEM", constraints[6].PartnerRelationName);
        Assert.Equal(["S1"], constraints[6].PartnerSegments!);
    }

    [Fact]
    public void A_not_null_constraint_is_made_from_the_column()
    {
        var notNull = Assert.Single(CatalogMapping.Constraints([], [], [], [NotNull("T", "X", 0)]));
        Assert.Equal(("T", "X", ConstraintKind.NotNull), (notNull.RelationName, notNull.Name, notNull.Kind));
        Assert.Equal(["X"], notNull.Segments);
        Assert.Null(notNull.IndexName);
        Assert.Null(notNull.CheckSource);
        Assert.Null(notNull.PartnerRelationName);
    }

    [Fact]
    public void The_constraints_of_the_engine_s_tables_are_not_constraints_of_the_dump()
    {
        Assert.Empty(CatalogMapping.Constraints(
            [Constraint("PK_SYS", "PRIMARY KEY", "RDB$SYSTEM", index: "RDB$PRIMARY9", relationFlag: 1)], [], [], []));
    }

    // -- indices --

    [Fact]
    public void Indices_come_sorted_with_their_segments_and_without_the_constraints_own()
    {
        var indices = CatalogMapping.Indices(
        [
            Index("IX_A", "ORDERS", unique: 1, type: 0, inactive: 0, enforcer: 0),
            Index("RDB$PRIMARY1", "ORDERS", unique: 1, enforcer: 1),
            Index("IX_DESC", "ORDERS", type: 1, enforcer: 0),
            Index("IX_PART", "T", condition: "(A > 0)", enforcer: 0),
            Index("RDB$SYSTEM_INDEX", "RDB$SYSTEM", enforcer: 0, flag: 1),
            Index("IX_OFF", "T", inactive: 1, enforcer: 0),
        ],
        [
            Segment("IX_A", "B", 1),
            Segment("IX_A", "A", 0),
        ]);
        Assert.Equal(["IX_A", "IX_DESC", "IX_OFF", "IX_PART"], indices.Select(index => index.Name));
        Assert.Equal((true, false, true), (indices[0].Unique, indices[0].Descending, indices[0].Active));
        Assert.Equal(["A", "B"], indices[0].Segments);
        Assert.True(indices[1].Descending);
        Assert.False(indices[2].Active);
        Assert.Equal("(A > 0)", indices[3].ConditionSource);
        Assert.Empty(indices[3].Segments);
        Assert.False(indices[3].IsExpression);
        Assert.All(indices, index => Assert.False(index.IsSystem));
    }

    [Fact]
    public void An_expression_index_is_known_by_its_expression()
    {
        var index = Assert.Single(CatalogMapping.Indices([Index("IX_UP", "T", expression: "UPPER(NAME)", enforcer: 0, description: "case-blind")], []));
        Assert.True(index.IsExpression);
        Assert.Equal("UPPER(NAME)", index.ExpressionSource);
        Assert.Equal("case-blind", index.Description);
    }

    [Fact]
    public void On_a_firebird_3_or_4_server_an_index_has_no_condition()
    {
        var index = Assert.Single(CatalogMapping.Indices([Index("IX", "T", enforcer: 0, firebird4: true)], []));
        Assert.Null(index.ConditionSource);
    }

    [Fact]
    public void A_null_or_zero_system_flag_is_a_user_s_and_a_set_one_the_engine_s()
    {
        // coalesce(rdb$system_flag, 0) = 0 is the queries' rule and the mappers', for tables and columns,
        // views and indices alike.
        var tables = CatalogMapping.Tables(
            [Table("T_ONE", flag: 1), Table("T_ZERO", flag: 0), Table("T_NULL", flag: null)],
            [Column("T_NULL", "C_ONE", 0, flag: 1), Column("T_NULL", "C_ZERO", 1, flag: 0), Column("T_NULL", "C_NULL", 2, flag: null), Column("T_ONE", "C", 0)], []);
        Assert.Equal(["T_NULL", "T_ZERO"], tables.Select(table => table.Name));
        // By position, as the column came out: the engine's column (position 0) is gone, the others keep their order.
        Assert.Equal(["C_ZERO", "C_NULL"], tables[0].Columns.Select(column => column.Name));
        var views = CatalogMapping.Views(
            [View("V_ONE", "select 1", flag: 1), View("V_ZERO", "select 1", flag: 0), View("V_NULL", "select 1", flag: null)], []);
        Assert.Equal(["V_NULL", "V_ZERO"], views.Select(view => view.Name));
        Assert.Equal([false, false], views.Select(view => view.IsSystem));
        Assert.Equal(["I_NULL", "I_ZERO"], CatalogMapping.Indices(
            [Index("I_ONE", "T", enforcer: 0, flag: 1), Index("I_ZERO", "T", enforcer: 0, flag: 0), Index("I_NULL", "T", enforcer: 0, flag: null)], []).Select(index => index.Name));
    }

    // -- the rows, under the names their queries select --

    static CatalogRow Table(string name, int type = 0, bool? security = null, string? owner = null, string? description = null, string? file = null,
        short? flag = 0, bool firebird3 = false)
    {
        var cells = new List<(string, object?)> { ("RDB$RELATION_NAME", Pad(name)), ("RDB$RELATION_TYPE", (short)type) };
        if (!firebird3)
        {
            cells.Add(("RDB$SQL_SECURITY", security));
        }
        cells.AddRange([("RDB$EXTERNAL_FILE", file), ("RDB$OWNER_NAME", owner is null ? null : Pad(owner)),
            ("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)), ("RDB$SYSTEM_FLAG", flag)]);
        return CatalogRows.Row(cells.ToArray());
    }

    static CatalogRow View(string name, string? source, bool? security = null, string? owner = null, short? flag = 0, bool firebird3 = false)
    {
        var cells = new List<(string, object?)> { ("RDB$RELATION_NAME", Pad(name)), ("RDB$VIEW_SOURCE", source is null ? null : CatalogRows.Blob(source)) };
        if (!firebird3)
        {
            cells.Add(("RDB$SQL_SECURITY", security));
        }
        cells.AddRange([("RDB$OWNER_NAME", owner is null ? null : Pad(owner)), ("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag)]);
        return CatalogRows.Row(cells.ToArray());
    }

    static CatalogRow ViewColumn(string relation, string name, int position, string? description) =>
        CatalogRows.Row(("RDB$RELATION_NAME", Pad(relation)), ("RDB$FIELD_NAME", Pad(name)), ("RDB$FIELD_POSITION", (short)position),
            ("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)));

    static CatalogRow Column(string relation, string name, int position, string domain = "RDB$1", short? domainFlag = null, short? flag = null,
        int type = 7, int length = 2, int? charLength = null, int? charset = null, int? collation = null, short? notNull = null,
        string? defaultSource = null, string? computed = null, short? identityType = null, string? generator = null,
        long? identityInitial = null, int? identityIncrement = null, string? description = null, int dimensions = 0) =>
        CatalogRows.Row(
            ("RDB$RELATION_NAME", Pad(relation)), ("RDB$FIELD_NAME", Pad(name)), ("RDB$FIELD_POSITION", (short)position), ("RDB$FIELD_SOURCE", Pad(domain)),
            ("RDB$NULL_FLAG", notNull),
            ("RDB$DEFAULT_SOURCE", defaultSource is null ? null : CatalogRows.Blob(defaultSource)), ("RDB$COLLATION_ID", collation is null ? null : (short)collation),
            ("RDB$IDENTITY_TYPE", identityType), ("RDB$GENERATOR_NAME", generator is null ? null : Pad(generator)),
            ("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)), ("RDB$SYSTEM_FLAG", flag),
            ("RDB$FIELD_TYPE", (short)type), ("RDB$FIELD_SUB_TYPE", (short)0), ("RDB$FIELD_LENGTH", (short)length), ("RDB$FIELD_SCALE", (short)0),
            ("RDB$FIELD_PRECISION", null), ("RDB$CHARACTER_LENGTH", charLength is null ? null : (short)charLength), ("RDB$CHARACTER_SET_ID", charset is null ? null : (short)charset),
            ("DOMAIN_COLLATION_ID", null),
            ("RDB$SEGMENT_LENGTH", null), ("RDB$DIMENSIONS", (short)dimensions),
            ("RDB$COMPUTED_SOURCE", computed is null ? null : CatalogRows.Blob(computed)), ("DOMAIN_SYSTEM_FLAG", domainFlag),
            ("IDENTITY_INITIAL_VALUE", identityInitial), ("IDENTITY_INCREMENT", identityIncrement));

    static CatalogRow Constraint(string name, string type, string relation, string? index = null, string? partner = null, string? match = null,
        string? update = null, string? delete = null, short? relationFlag = 0) =>
        CatalogRows.Row(("RDB$CONSTRAINT_NAME", Pad(name)), ("RDB$CONSTRAINT_TYPE", type.PadRight(11)), ("RDB$RELATION_NAME", Pad(relation)),
            ("RDB$DEFERRABLE", "NO "), ("RDB$INITIALLY_DEFERRED", "NO "), ("RDB$INDEX_NAME", index is null ? null : Pad(index)),
            ("RDB$CONST_NAME_UQ", partner is null ? null : Pad(partner)), ("RDB$MATCH_OPTION", match is null ? null : match.PadRight(7)),
            ("RDB$UPDATE_RULE", update is null ? null : update.PadRight(11)), ("RDB$DELETE_RULE", delete is null ? null : delete.PadRight(11)),
            ("RELATION_SYSTEM_FLAG", relationFlag));

    static CatalogRow Segment(string index, string field, int position) =>
        CatalogRows.Row(("RDB$INDEX_NAME", Pad(index)), ("RDB$FIELD_NAME", Pad(field)), ("RDB$FIELD_POSITION", (short)position));

    static CatalogRow Check(string constraint, string trigger, string source) =>
        CatalogRows.Row(("RDB$CONSTRAINT_NAME", Pad(constraint)), ("RDB$TRIGGER_SOURCE", CatalogRows.Blob(source)));

    static CatalogRow NotNull(string relation, string name, int position) =>
        CatalogRows.Row(("RDB$RELATION_NAME", Pad(relation)), ("RDB$FIELD_NAME", Pad(name)), ("RDB$FIELD_POSITION", (short)position));

    static CatalogRow Index(string name, string relation, int unique = 0, int type = 0, int inactive = 0, string? expression = null,
        string? condition = null, string? description = null, short? flag = 0, int enforcer = 0, bool firebird4 = false)
    {
        var cells = new List<(string, object?)>
        {
            ("RDB$INDEX_NAME", Pad(name)), ("RDB$RELATION_NAME", Pad(relation)), ("RDB$UNIQUE_FLAG", (short)unique), ("RDB$INDEX_TYPE", (short)type),
            ("RDB$INDEX_INACTIVE", (short)inactive), ("RDB$EXPRESSION_SOURCE", expression is null ? null : CatalogRows.Blob(expression)),
        };
        if (!firebird4)
        {
            cells.Add(("RDB$CONDITION_SOURCE", condition is null ? null : CatalogRows.Blob(condition)));
        }
        cells.AddRange([("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)), ("RDB$SYSTEM_FLAG", flag), ("ENFORCER", enforcer)]);
        return CatalogRows.Row(cells.ToArray());
    }
}
