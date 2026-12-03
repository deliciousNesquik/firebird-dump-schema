using System.Collections;
using System.Globalization;
using System.Text;
using System.Reflection;
using FirebirdSql.Data.FirebirdClient;
using FirebirdDumpSchema;

namespace LiveCheck;

/// <summary>
/// The catalog reader against a live server: opens a database the way a dump does (<see cref="ResilientCatalog"/>),
/// reads every collection and prints one <c>name count</c> line per collection — the lines to diff against
/// <c>counts.sql</c>, the same counts from isql. <c>--types</c> prints the .NET type of every column of every
/// query of <see cref="Queries"/> as the provider hands it over; <c>--dump</c> prints every record. The DDL
/// engine's own outputs, for the self-goldens and the isql round-trip of the plan's Task 24: <c>--script</c>
/// writes the whole dump as one apply-order script (the routine stubs on), <c>--artifacts</c> the same dump's
/// artifacts one line each, to be diffed against the re-dump of what the script built; <c>--tree</c> writes
/// the tree's files one after another, the stubs off, as the layout keeps them.
/// </summary>
static class Program
{
    const string Usage = """
        live-check <database> [--user name] [--role name] [--charset name] [--fallback-charset name]
                   [--isolation read-committed|read-consistency|snapshot] [--types] [--dump] [--sources dir]
                   [--script file] [--artifacts file] [--tree file]

        Reads the catalog of <database> with fb-dump's reader and prints a count per collection.
        --sources writes every source it read (a procedure's, a trigger's, a package's header and body,
        a view's) to its own file under <dir>, as UTF-8, to be diffed against another reader's.
        --script writes the dump as one script whose statement order can be executed against an empty
        database; --artifacts writes the dump's artifacts (path, psql, phase, sql) one line each, to be
        diffed against the re-dump of the database the script built; --tree writes the tree's files one
        after another with a "-- ===== path =====" line before each, the stubs off. All three are UTF-8
        without a BOM, LF line endings. The settings resolve as fb-dump's do: the password from
        ISC_PASSWORD only, FB_ROLE and FB_CHARSET as the defaults of their flags.
        """;

    static int Main(string[] args)
    {
        string? database = null, user = null, role = null, charset = null, fallback = null, isolation = null;
        var types = false;
        var dump = false;
        string? sources = null;
        string? script = null, artifacts = null, tree = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? value;
            switch (arg)
            {
                case "--help" or "-h": Line(Usage); return 0;
                case "--types": types = true; continue;
                case "--dump": dump = true; continue;
                case "--sources": value = sources = Option(args, ++i, arg); break;
                case "--user": value = user = Option(args, ++i, arg); break;
                case "--role": value = role = Option(args, ++i, arg); break;
                case "--charset": value = charset = Option(args, ++i, arg); break;
                case "--fallback-charset": value = fallback = Option(args, ++i, arg); break;
                case "--isolation": value = isolation = Option(args, ++i, arg); break;
                case "--script": value = script = Option(args, ++i, arg); break;
                case "--artifacts": value = artifacts = Option(args, ++i, arg); break;
                case "--tree": value = tree = Option(args, ++i, arg); break;
                default:
                    if (database is null && !arg.StartsWith('-'))
                    {
                        database = arg;
                        continue;
                    }
                    Console.Error.Write($"unknown argument {arg}\n{Usage}\n");
                    return 2;
            }
            if (value is null)
            {
                return 2;
            }
        }
        if (database is null)
        {
            Console.Error.Write($"no database given\n{Usage}\n");
            return 2;
        }

        Settings settings;
        try
        {
            settings = Config.Resolve(EnvironmentVariables(), database, user, role, charset, fallback, isolation);
        }
        catch (ConfigException ex)
        {
            Console.Error.Write(ex.Message + "\n");
            return 2;
        }

        if (types)
        {
            Types(settings);
        }

        CatalogSnapshot snapshot;
        using (var catalog = ResilientCatalog.Open(settings))
        {
            snapshot = catalog.ReadAll();
            Line($"fallback {catalog.FallbackCollections.Count}");
        }

        Line($"database 1 dialect {Number(snapshot.DatabaseInfo.Dialect)}");
        Line($"roles {Number(snapshot.Roles.Count)} system {Number(snapshot.Roles.Count(role => role.IsSystem))}");
        Line($"collations {Number(snapshot.Collations.Count)} system {Number(snapshot.Collations.Count(collation => collation.IsSystem))}");
        Line($"external_functions {Number(snapshot.ExternalFunctions.Count)}");
        Line($"generators {Number(snapshot.Generators.Count)}");
        Line($"exceptions {Number(snapshot.Exceptions.Count)}");
        Line($"domains {Number(snapshot.Domains.Count)}");
        Line($"array_bounds {Number(snapshot.Domains.Sum(domain => domain.Type.Bounds?.Count ?? 0)
            + snapshot.Tables.Sum(table => table.Columns.Sum(column => column.Type.Bounds?.Count ?? 0)))}");
        Line($"tables {Number(snapshot.Tables.Count)} columns {Number(snapshot.Tables.Sum(table => table.Columns.Count))}");
        Line($"indices {Number(snapshot.Indices.Count)}");
        Line($"functions {Number(snapshot.Functions.Count)} arguments {Number(snapshot.Functions.Sum(function => function.Arguments.Count))}");
        Line($"views {Number(snapshot.Views.Count)} columns {Number(snapshot.Views.Sum(view => view.Columns.Count))}");
        Line($"procedures {Number(snapshot.Procedures.Count)} parameters {Number(snapshot.Procedures.Sum(procedure => procedure.InputParameters.Count + procedure.OutputParameters.Count))}");
        Line($"packages {Number(snapshot.Packages.Count)}");
        Line($"triggers {Number(snapshot.Triggers.Count)}");
        Line($"privileges {Number(snapshot.Privileges.Count)}");
        Line($"character_sets {Number(snapshot.CharacterSets.Count)}");
        Line($"constraints {Number(snapshot.Constraints.Count)} not_null {Number(snapshot.Constraints.Count(constraint => constraint.Kind == ConstraintKind.NotNull))}");

        if (dump)
        {
            Dump(snapshot);
        }
        if (sources is { } directory)
        {
            WriteSources(snapshot, directory);
        }
        if (script is not null || artifacts is not null || tree is not null)
        {
            WriteDdl(snapshot, script, artifacts, tree);
        }
        return 0;
    }

    // The DDL engine's outputs, written as bytes — UTF-8 without a BOM, LF endings, one closing newline —
    // so a diff between two runs is a diff of what the dump says, not of how a platform wrote it.
    static void WriteDdl(CatalogSnapshot snapshot, string? script, string? artifacts, string? tree)
    {
        // One walk for every view asked for: --script and --artifacts are two views over the same
        // artifact list — the script its sorted-by-phase rendering (<see cref="Collector.Script"/>),
        // the artifacts one line each — so the list is walked once however the flags combine. The
        // tree's stubs are off, so it walks with its own context.
        IReadOnlyList<Artifact>? all = null;
        if (script is { } scriptPath)
        {
            all ??= Collector.All(snapshot, Context(snapshot, stubs: true));
            Write(scriptPath, Collector.Script(all));
        }
        if (artifacts is { } artifactsPath)
        {
            all ??= Collector.All(snapshot, Context(snapshot, stubs: true));
            // One line per artifact, the statement's line breaks escaped: a diff of two of these files is
            // a diff of the artifact lists as wholes — path, terminator, phase, text.
            var lines = all.Select(artifact => $"{artifact.Path}\t{(artifact.Psql ? "psql" : "-")}\t{(int)artifact.Phase}\t{Escape(artifact.Sql)}");
            Write(artifactsPath, string.Join("\n", lines) + "\n");
        }
        if (tree is { } treePath)
        {
            // The tree: the collector's files, one after another, a header line before each — the
            // writer's own listing form (Writer.Listing), so the golden and the product cannot
            // drift apart. Pinned for the self-goldens by the round-trip GoldensTests test.
            Write(treePath, Writer.Listing(Collector.Collect(snapshot, Context(snapshot, stubs: false))));
        }
    }

    static DdlContext Context(CatalogSnapshot snapshot, bool stubs) => DdlContext.For(snapshot, Keywords.IsKeyword, stubs);

    // The one text form of a statement for the artifacts file: the backslash, then the line break and the
    // tab, escaped — nothing else, so a diff shows the statement, not the escaping.
    static string Escape(string sql) => sql.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\t", "\\t");

    static void Write(string path, string text) => File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));

    // The value of the option at <paramref name="i"/>; a missing one is reported, and null comes back.
    static string? Option(string[] args, int i, string name)
    {
        if (i < args.Length)
        {
            return args[i];
        }
        Console.Error.Write($"{name} needs a value\n{Usage}\n");
        return null;
    }

    // By their exact names, as Config.Resolve looks them up: a Unix environment may hold the same
    // variable under two spellings (no_proxy and NO_PROXY on macOS).
    static IReadOnlyDictionary<string, string?> EnvironmentVariables() => Environment.GetEnvironmentVariables()
        .Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value, StringComparer.Ordinal);

    static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    static void Line(string line) => Console.Out.Write(line + "\n");

    // The .NET type and the provider's type name of every column of every query, as the product's Fetch
    // sees them: on a connection of the product's settings, in a read-only NO WAIT transaction.
    static void Types(Settings settings)
    {
        var builder = new FbConnectionStringBuilder { DataSource = "localhost", Database = settings.Database, Charset = settings.Charset, Pooling = false };
        if (settings.User is { } user)
        {
            builder.UserID = user;
        }
        if (settings.Password is { } password)
        {
            builder.Password = password;
        }
        if (settings.Role is { } role)
        {
            builder.Role = role;
        }
        using var connection = new FbConnection(builder.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction(new FbTransactionOptions
        {
            TransactionBehavior = FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait,
        });
        foreach (var query in typeof(Queries).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = (string)query.GetValue(null)!;
            try
            {
                using var reader = command.ExecuteReader();
                var columns = new string[reader.FieldCount];
                for (var i = 0; i < columns.Length; i++)
                {
                    columns[i] = $"{reader.GetName(i)}={reader.GetFieldType(i).Name}:{reader.GetDataTypeName(i)}";
                }
                Line($"{query.Name}: {string.Join(" ", columns)}");
            }
            catch (FbException ex)
            {
                Line($"{query.Name}: {ex.Message.Split('\n')[0].Trim()}");
            }
        }
    }

    // The bounds of an array's dimensions as they are written — [1:3, 0:4] — or nothing for a scalar.
    static string Bounds(DataTypeInfo type) => type.Bounds is { } bounds
        ? string.Join(", ", bounds.Select(bound => $"{Number(bound.Lower)}:{Number(bound.Upper)}"))
        : "";

    // Every source the reader got, as its own file: <dir>/<kind>/<name>.sql, UTF-8 without a BOM.
    static void WriteSources(CatalogSnapshot snapshot, string directory)
    {
        foreach (var (kind, name, text) in Sources(snapshot))
        {
            var path = Path.Combine(directory, kind, name + ".sql");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text ?? ""));
        }
    }

    static IEnumerable<(string Kind, string Name, string? Text)> Sources(CatalogSnapshot snapshot) =>
        snapshot.Procedures.Select(procedure => ("procedures", procedure.Name, procedure.Source))
            .Concat(snapshot.Functions.Select(function => ("functions", function.Name, function.Source)))
            .Concat(snapshot.Triggers.Select(trigger => ("triggers", trigger.Name, trigger.Source)))
            .Concat(snapshot.Packages.SelectMany(package => new[] { ("packages", package.Name + ".header", package.HeaderSource), ("packages", package.Name + ".body", package.BodySource) }))
            .Concat(snapshot.Views.Select(view => ("views", view.Name, view.Source)));

    // Every record, one line each (a table with its columns, a procedure with its parameters...).
    static void Dump(CatalogSnapshot snapshot)
    {
        Line($"database: {snapshot.DatabaseInfo}");
        foreach (var role in snapshot.Roles) Line($"role: {role}");
        foreach (var collation in snapshot.Collations.Where(collation => !collation.IsSystem)) Line($"collation: {collation}");
        foreach (var function in snapshot.ExternalFunctions) Line($"external function: {function}");
        foreach (var generator in snapshot.Generators) Line($"generator: {generator}");
        foreach (var exception in snapshot.Exceptions) Line($"exception: {exception}");
        foreach (var domain in snapshot.Domains) Line($"domain: {domain} bounds [{Bounds(domain.Type)}]");
        foreach (var table in snapshot.Tables)
        {
            Line($"table: {table with { Columns = [] }}");
            foreach (var column in table.Columns) Line($"  column: {column} bounds [{Bounds(column.Type)}]");
        }
        foreach (var index in snapshot.Indices) Line($"index: {index with { Segments = [] }} segments [{string.Join(", ", index.Segments)}]");
        foreach (var function in snapshot.Functions)
        {
            Line($"function: {function with { Arguments = [] }}");
            foreach (var argument in function.Arguments) Line($"  argument: {argument}");
        }
        foreach (var view in snapshot.Views)
        {
            Line($"view: {view with { Columns = [] }}");
            foreach (var column in view.Columns) Line($"  column: {column}");
        }
        foreach (var procedure in snapshot.Procedures)
        {
            Line($"procedure: {procedure with { InputParameters = [], OutputParameters = [] }}");
            foreach (var parameter in procedure.InputParameters) Line($"  in: {parameter}");
            foreach (var parameter in procedure.OutputParameters) Line($"  out: {parameter}");
        }
        foreach (var package in snapshot.Packages) Line($"package: {package}");
        foreach (var trigger in snapshot.Triggers) Line($"trigger: {trigger}");
        foreach (var privilege in snapshot.Privileges.Where(privilege => privilege.SubjectName.StartsWith("LC_", StringComparison.Ordinal))) Line($"privilege: {privilege}");
        foreach (var set in snapshot.CharacterSets.Where(set => !set.IsSystem)) Line($"character set: {set}");
        foreach (var constraint in snapshot.Constraints)
        {
            Line($"constraint: {constraint with { Segments = [], PartnerSegments = [] }} segments [{string.Join(", ", constraint.Segments)}]"
                + $" partner [{string.Join(", ", constraint.PartnerSegments ?? [])}]");
        }
    }
}
