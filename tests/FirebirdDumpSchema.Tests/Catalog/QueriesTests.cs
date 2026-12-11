using System.Reflection;
using System.Text.RegularExpressions;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Queries"/>: the catalog SQL as data, checked against the data dictionary itself. The
/// engine builds its system tables from <c>relations.h</c>; the fixture under <c>tests/Fixtures</c>
/// lists every column of every one of them with the ODS version it appeared in — so a typo in a column
/// name, or a column an engine version does not have, fails here instead of failing a collection on a
/// live server. Every variant is held to its own version, and the variants of one collection are held
/// to each other.
/// </summary>
public class QueriesTests
{
    /// <summary>An engine version and the newest ODS it reads.</summary>
    sealed record Engine(string Name, (int Major, int Minor) NewestOds)
    {
        public bool HasColumn((int Major, int Minor) appearedIn) => appearedIn.CompareTo(NewestOds) <= 0;
    }

    static readonly Engine Firebird3 = new("Firebird 3.0", (12, 0));
    static readonly Engine Firebird4 = new("Firebird 4.0", (13, 0));
    static readonly Engine Firebird5 = new("Firebird 5.0", (13, 1));

    // The queries every supported engine can run...
    static readonly (string Name, string Sql)[] EveryEngine =
    [
        ("catalog columns", Queries.CatalogColumns), ("dialect", Queries.Dialect), ("database", Queries.Database),
        ("roles", Queries.Roles), ("collations", Queries.Collations), ("character sets", Queries.CharacterSets),
        ("function arguments", Queries.FunctionArguments), ("generators", Queries.Generators), ("exceptions", Queries.Exceptions),
        ("domains", Queries.Domains), ("field dimensions", Queries.FieldDimensions), ("table columns", Queries.TableColumns), ("not null columns", Queries.NotNullColumns),
        ("table dependencies", Queries.TableDependencies),
        ("view columns", Queries.ViewColumns), ("index segments", Queries.IndexSegments),
        ("constraints", Queries.Constraints), ("constraint segments", Queries.ConstraintSegments), ("check sources", Queries.CheckSources),
        ("procedure parameters", Queries.ProcedureParameters), ("privileges", Queries.Privileges),
    ];

    // ... the Firebird 3 form of the six collections with a column Firebird 4 added, and of the one
    // with a column Firebird 5 added ...
    static readonly (string Name, string Sql)[] Firebird3Forms =
    [
        ("tables", Queries.TablesFirebird3), ("views", Queries.ViewsFirebird3), ("procedures", Queries.ProceduresFirebird3),
        ("functions", Queries.FunctionsFirebird3), ("packages", Queries.PackagesFirebird3), ("triggers", Queries.TriggersFirebird3),
        ("indices", Queries.IndicesFirebird4),
    ];

    // ... and the current forms, with RDB$SQL_SECURITY (Firebird 4) and RDB$CONDITION_SOURCE (Firebird 5).
    static readonly (string Name, string Sql, Engine[] Engines)[] CurrentForms =
    [
        ("tables", Queries.Tables, [Firebird4, Firebird5]), ("views", Queries.Views, [Firebird4, Firebird5]),
        ("procedures", Queries.Procedures, [Firebird4, Firebird5]), ("functions", Queries.Functions, [Firebird4, Firebird5]),
        ("packages", Queries.Packages, [Firebird4, Firebird5]), ("triggers", Queries.Triggers, [Firebird4, Firebird5]), ("indices", Queries.Indices, [Firebird5]),
    ];

    // The queries that leave the engine's objects out, with the alias their system flag is read under.
    static readonly (string Name, string Sql, string Alias)[] FilteredQueries =
    [
        ("functions", Queries.Functions, "f"), ("functions, Firebird 3", Queries.FunctionsFirebird3, "f"), ("function arguments", Queries.FunctionArguments, "f"),
        ("generators", Queries.Generators, "g"), ("exceptions", Queries.Exceptions, "e"), ("domains", Queries.Domains, "f"),
        ("tables", Queries.Tables, "r"), ("tables, Firebird 3", Queries.TablesFirebird3, "r"), ("table columns", Queries.TableColumns, "r"),
        ("table dependencies", Queries.TableDependencies, "r"),
        ("not null columns", Queries.NotNullColumns, "r"),
        ("views", Queries.Views, "r"), ("views, Firebird 3", Queries.ViewsFirebird3, "r"), ("view columns", Queries.ViewColumns, "r"),
        ("indices", Queries.Indices, "i"), ("indices, Firebird 4", Queries.IndicesFirebird4, "i"), ("index segments", Queries.IndexSegments, "i"),
        ("procedures", Queries.Procedures, "p"), ("procedures, Firebird 3", Queries.ProceduresFirebird3, "p"), ("procedure parameters", Queries.ProcedureParameters, "p"),
        ("packages", Queries.Packages, "p"), ("packages, Firebird 3", Queries.PackagesFirebird3, "p"), ("triggers", Queries.Triggers, "t"), ("triggers, Firebird 3", Queries.TriggersFirebird3, "t"),
    ];

    // The queries that read everything: the flag is a fact they carry, or one they do not need — never a filter.
    static readonly (string Name, string Sql)[] UnfilteredQueries =
    [
        ("catalog columns", Queries.CatalogColumns), ("dialect", Queries.Dialect), ("database", Queries.Database), ("roles", Queries.Roles),
        ("collations", Queries.Collations), ("character sets", Queries.CharacterSets), ("privileges", Queries.Privileges), ("constraints", Queries.Constraints),
        ("field dimensions", Queries.FieldDimensions),
        ("constraint segments", Queries.ConstraintSegments), ("check sources", Queries.CheckSources),
    ];

    // relation → column → the ODS the column appeared in
    static readonly Dictionary<string, Dictionary<string, (int Major, int Minor)>> Dictionary = Load();

    [Fact]
    public void Every_query_that_leaves_the_engine_s_objects_out_filters_on_the_system_flag_the_same_way()
    {
        // One predicate everywhere — a NULL flag is a user object's, 0 is, anything else the engine's — and
        // the mappers apply the same rule to the rows they are given (the mapping tests).
        foreach (var (name, sql, alias) in FilteredQueries)
        {
            Assert.True(sql.Contains($"coalesce({alias}.rdb$system_flag, 0) = 0", StringComparison.Ordinal), $"{name} does not filter on the system flag");
        }
        foreach (var (name, sql) in UnfilteredQueries)
        {
            Assert.False(sql.Contains("coalesce(", StringComparison.Ordinal), $"{name} filters on a flag it should carry");
        }
        // Every query is one or the other: a new query has to take a side here.
        Assert.Equal(EveryEngine.Length + Firebird3Forms.Length + CurrentForms.Length, FilteredQueries.Length + UnfilteredQueries.Length);
    }

    [Fact]
    public void The_packaged_routine_queries_tolerate_a_blank_package_name()
    {
        // RDB$PACKAGE_NAME is a CHAR(31): a top-level routine's is NULL, and a blank one must read the same.
        foreach (var (sql, aliases) in new[]
        {
            (Queries.Functions, new[] { "f" }), (Queries.FunctionsFirebird3, new[] { "f" }), (Queries.FunctionArguments, new[] { "a", "f" }),
            (Queries.Procedures, new[] { "p" }), (Queries.ProceduresFirebird3, new[] { "p" }), (Queries.ProcedureParameters, new[] { "a", "p" }),
        })
        {
            foreach (var alias in aliases)
            {
                Assert.True(sql.Contains($"coalesce({alias}.rdb$package_name, '') = ''", StringComparison.Ordinal), $"{alias}.rdb$package_name is not blank-tolerant in {sql}");
            }
        }
    }

    [Fact]
    public void The_function_arguments_query_carries_the_argument_s_own_type_columns()
    {
        // Live, Firebird 5.0.3: a legacy UDF's argument has no domain (RDB$FIELD_SOURCE is NULL), so the
        // join to RDB$FIELDS gives it no type; RDB$FUNCTION_ARGUMENTS keeps the type in its own columns
        // for that case alone — a PSQL function's argument has nothing there. The query selects both
        // sets: the domain's under the catalog names, the argument's own under argument_* names.
        foreach (var column in new[] { "field_type", "field_sub_type", "field_length", "field_scale", "field_precision", "character_length", "character_set_id" })
        {
            Assert.Contains($"d.rdb${column}", Queries.FunctionArguments, StringComparison.Ordinal);
            Assert.Contains($"a.rdb${column} as argument_{column}", Queries.FunctionArguments, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_query_names_only_what_the_data_dictionary_has()
    {
        var problems = new List<string>();
        foreach (var engine in new[] { Firebird3, Firebird4, Firebird5 })
        {
            foreach (var (name, sql) in EveryEngine.Concat(engine == Firebird3 ? Firebird3Forms : Array.Empty<(string Name, string Sql)>()))
            {
                problems.AddRange(Problems(name, sql, engine));
            }
            foreach (var (name, sql, engines) in CurrentForms.Where(form => form.Engines.Contains(engine)))
            {
                problems.AddRange(Problems(name, sql, engine));
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_validator_sees_a_misspelled_column_written_with_its_table_s_alias()
    {
        // A column behind an alias is looked up in that table like a bare one: a name the table does not
        // have is a problem, whatever precedes it. This is the hole that let a phantom column into the
        // triggers query for a whole review round: the lookup was silent about a column it did not know.
        var mutant = Queries.Generators.Replace("g.rdb$generator_increment", "g.rdb$generator_incrementt");
        Assert.NotEqual(Queries.Generators, mutant);
        Assert.Equal("generators on Firebird 5.0: RDB$GENERATORS has no column RDB$GENERATOR_INCREMENTT",
            Assert.Single(Problems("generators", mutant, Firebird5)));
        Assert.Empty(Problems("generators", Queries.Generators, Firebird5));
    }

    [Fact]
    public void A_firebird_3_form_is_the_current_one_without_the_column_that_engine_lacks()
    {
        // The pairs are one query apart from a column: editing one and not the other fails here.
        Assert.Equal(Queries.TablesFirebird3, Queries.Tables.Replace(", r.rdb$sql_security", ""));
        Assert.Equal(Queries.ViewsFirebird3, Queries.Views.Replace(", r.rdb$sql_security", ""));
        Assert.Equal(Queries.ProceduresFirebird3, Queries.Procedures.Replace(", p.rdb$sql_security", ""));
        Assert.Equal(Queries.FunctionsFirebird3, Queries.Functions.Replace(", f.rdb$sql_security", ""));
        Assert.Equal(Queries.TriggersFirebird3, Queries.Triggers.Replace(", t.rdb$sql_security", ""));
        Assert.Equal(Queries.PackagesFirebird3, Queries.Packages.Replace(", p.rdb$sql_security", ""));
        Assert.Equal(Queries.IndicesFirebird4, Queries.Indices.Replace(", i.rdb$condition_source", ""));
    }

    [Fact]
    public void No_query_selects_a_column_twice()
    {
        // Two columns of one name would silently overwrite each other; CatalogConnection.Fetch refuses
        // them at run time, on the server. Here, before that.
        var all = EveryEngine.Select(q => (q.Name, q.Sql)).Concat(Firebird3Forms).Concat(CurrentForms.Select(q => (q.Name, q.Sql)));
        foreach (var (name, sql) in all)
        {
            var names = OutputNames(sql);
            Assert.True(names.Count == names.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                $"{name}: {string.Join(", ", names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))} selected twice");
        }
    }

    [Fact]
    public void Every_column_is_selected_under_its_catalog_name_unless_it_is_aliased()
    {
        // A catalog column answers to its own name in the row the mapper reads; where two tables of a
        // join share a column, the query says so by aliasing one — never by renaming silently.
        var all = EveryEngine.Select(q => (q.Name, q.Sql)).Concat(Firebird3Forms).Concat(CurrentForms.Select(q => (q.Name, q.Sql)));
        foreach (var (name, sql) in all)
        {
            foreach (var (item, output) in Items(sql))
            {
                var alias = Regex.Match(item, @"\bas\s+(\w+)\s*$", RegexOptions.IgnoreCase);
                if (alias.Success)
                {
                    continue; // an expression or a shared column, named by the alias it declares
                }
                Assert.True(Regex.IsMatch(item, @"\A(?:[a-z]\w*\.)?(rdb|mon)\$\w+\z", RegexOptions.IgnoreCase), $"{name}: {item} is not a catalog column");
                Assert.Equal(item[(item.LastIndexOf('.') + 1)..], output);
            }
        }
    }

    [Fact]
    public void The_sql_is_data()
    {
        // Constants, nothing built at run time: a query is exactly what this file says, on every run.
        var fields = typeof(Queries).GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.NotEmpty(fields);
        Assert.All(fields, field => Assert.True(field.IsLiteral && field.FieldType == typeof(string), $"{field.Name} is not a string constant"));
    }

    [Fact]
    public void Every_query_is_one_select_with_nothing_to_bind()
    {
        // The catalog queries take no parameters and run as one statement each.
        var all = EveryEngine.Select(q => q.Sql).Concat(Firebird3Forms.Select(q => q.Sql)).Concat(CurrentForms.Select(q => q.Sql));
        Assert.All(all, sql =>
        {
            Assert.StartsWith("select ", sql);
            Assert.DoesNotContain("@", sql);
            Assert.DoesNotContain(";", sql);
            Assert.DoesNotContain("\r", sql);
        });
    }

    // ---- the checks ----

    // What is wrong with the query on that engine: a table it does not have, a column it does not have,
    // an alias naming no table, a column named with no table to own it.
    static IEnumerable<string> Problems(string name, string sql, Engine engine)
    {
        var aliases = Aliases(sql);
        var relations = aliases.Values.Concat(BareTables(sql)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var relation in relations)
        {
            if (!Dictionary.TryGetValue(relation, out var columns))
            {
                yield return $"{name} on {engine.Name}: no table {relation}";
            }
            else
            {
                // A table is only any use with its columns; an empty dictionary would mean a parsing slip above.
                Assert.NotEmpty(columns);
            }
        }
        foreach (Match m in Regex.Matches(sql, @"(?<![.\w])([a-z]\w*)\.((?:rdb|mon)\$\w+)", RegexOptions.IgnoreCase))
        {
            var (alias, column) = (m.Groups[1].Value, m.Groups[2].Value);
            if (!aliases.TryGetValue(alias, out var relation))
            {
                yield return $"{name} on {engine.Name}: alias {alias} of {column} names no table";
            }
            else if (Missing(engine, relation, column) is { } problem)
            {
                yield return $"{name} on {engine.Name}: {problem}";
            }
        }
        // A token with no alias before it is a table — or a column, written bare, of the query's table.
        foreach (Match m in Regex.Matches(sql, @"(?<![.\w'$])((?:rdb|mon)\$\w+)", RegexOptions.IgnoreCase))
        {
            var token = m.Value;
            if (relations.Contains(token))
            {
                continue;
            }
            if (relations.Count == 0)
            {
                yield return $"{name} on {engine.Name}: no table in the query";
            }
            foreach (var relation in relations)
            {
                if (!Dictionary[relation].ContainsKey(token))
                {
                    yield return $"{name} on {engine.Name}: {token} is neither a table of the query nor a column of {relation}";
                }
                else if (Missing(engine, relation, token) is { } problem)
                {
                    yield return $"{name} on {engine.Name}: {problem}";
                }
            }
        }
        yield break;
    }

    // What is wrong with the column of that table on that engine: the table does not exist, or does not
    // have the column — a name behind an alias is looked up like a bare one — or has it only from a
    // newer ODS. Nothing here is silent about a name the dictionary does not know.
    static string? Missing(Engine engine, string relation, string column)
    {
        var table = relation.ToUpperInvariant();
        var name = column.ToUpperInvariant();
        if (!Dictionary.TryGetValue(relation, out var columns))
        {
            return $"{table} is no system table";
        }
        if (!columns.TryGetValue(column, out var appearedIn))
        {
            return $"{table} has no column {name}";
        }
        return engine.HasColumn(appearedIn)
            ? null
            : $"{table} has no column {name} before ODS {appearedIn.Major}.{appearedIn.Minor}";
    }

    // alias → the table it names, from every FROM and JOIN of the query.
    static Dictionary<string, string> Aliases(string sql)
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(sql,
            @"\b(?:from|join)\s+((?:rdb|mon)\$\w+)(?:\s+(?:as\s+)?((?!(?:where|order|group|on|left|right|inner|full|cross|join|union)\b)[a-z]\w*))?",
            RegexOptions.IgnoreCase))
        {
            if (m.Groups[2].Success)
            {
                aliases[m.Groups[2].Value] = m.Groups[1].Value;
            }
        }
        return aliases;
    }

    static IEnumerable<string> BareTables(string sql) =>
        Regex.Matches(sql, @"\b(?:from|join)\s+((?:rdb|mon)\$\w+)", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value);

    // The select list's items with the names they come out under.
    static IEnumerable<(string Item, string Output)> Items(string sql)
    {
        var start = sql.IndexOf("select ", StringComparison.Ordinal) + "select ".Length;
        var depth = 0;
        int end;
        for (end = start; end < sql.Length; end++)
        {
            if (sql[end] == '(')
            {
                depth++;
            }
            else if (sql[end] == ')')
            {
                depth--;
            }
            else if (depth == 0 && char.IsWhiteSpace(sql[end]) && sql.AsSpan(end).TrimStart().StartsWith("from "))
            {
                break;
            }
        }
        var items = new List<(string, string)>();
        var itemStart = start;
        depth = 0;
        for (var i = start; i <= end; i++)
        {
            if (i == end || (depth == 0 && sql[i] == ','))
            {
                var item = sql[itemStart..i].Trim();
                var alias = Regex.Match(item, @"\bas\s+(\w+)\s*$", RegexOptions.IgnoreCase);
                var column = Regex.Replace(item, @"\s+as\s+\w+\s*$", "", RegexOptions.IgnoreCase).Trim();
                items.Add((item, alias.Success ? alias.Groups[1].Value : column[(column.LastIndexOf('.') + 1)..]));
                itemStart = i + 1;
            }
            else if (sql[i] == '(')
            {
                depth++;
            }
            else if (sql[i] == ')')
            {
                depth--;
            }
        }
        return items;
    }

    static List<string> OutputNames(string sql) => Items(sql).Select(item => item.Output).ToList();

    // The fixture is at the repository root; the test assembly runs from tests/FirebirdDumpSchema.Tests/bin/…/.
    static Dictionary<string, Dictionary<string, (int Major, int Minor)>> Load()
    {
        string path;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(path = Path.Combine(dir.FullName, "FirebirdDumpSchema.sln")))
            {
                return File.ReadLines(Path.Combine(dir.FullName, "tests", "Fixtures", "catalog-columns.txt"))
                    .Where(line => line.Length > 0 && line[0] != '#')
                    .Select(line => line.Split(' '))
                    .GroupBy(parts => parts[0], StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(relation => relation.Key,
                        relation => relation.ToDictionary(parts => parts[1], ColumnOds, StringComparer.OrdinalIgnoreCase),
                        StringComparer.OrdinalIgnoreCase);
            }
        }
        throw new DirectoryNotFoundException($"The repository root (FirebirdDumpSchema.sln) was not found above {AppContext.BaseDirectory}");
    }

    static (int Major, int Minor) ColumnOds(string[] parts)
    {
        var ods = parts[2]["ODS_".Length..].Split('_').Select(int.Parse).ToArray();
        return (ods[0], ods[1]);
    }
}
