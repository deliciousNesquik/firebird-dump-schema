namespace FirebirdDumpSchema.Tests;

/// <summary>
/// A dump on a Firebird 4 server, end to end and offline: the <see cref="FakeCatalog"/> describes itself
/// with <c>RDB$SQL_SECURITY</c> on the five relations that have it and without Firebird 5's
/// <c>RDB$CONDITION_SOURCE</c>, so the run reads the forms with the security column and the indices
/// without a condition, and spells what a routine and a trigger declared — the shapes the Firebird 3
/// fixture (<see cref="CliDumpTests"/>) never sees. R2's carried FB3/4 catalog forms land here: the
/// offline fakes stand in for the engines CI will never run.
/// </summary>
public class Firebird4DumpTests : IDisposable
{
    readonly LogScope log = new();
    readonly FakeCatalog catalog = new(engine: 4);
    readonly SeamScope seam;

    public Firebird4DumpTests()
    {
        // The declared choices on both spellers: DEFINER on the routine, INVOKER on the trigger. The
        // fixture's procedure P and its table declare none, and no statement of theirs names the clause.
        catalog.Procedure("SECURE", sqlSecurity: true);
        catalog.Trigger("TR", "T", type: 1, sqlSecurity: false);
        seam = new SeamScope(catalog.Connection);
    }

    public void Dispose()
    {
        seam.Dispose();
        log.Dispose();
    }

    // One run of the full dump, everything else default: the exit code, stdout and stderr as text.
    Result Run()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["-d", "DSN"], NoEnv, stdout, stderr);
        return new(code, stdout.ToString(), stderr.ToString());
    }

    static readonly IReadOnlyDictionary<string, string?> NoEnv = new Dictionary<string, string?>();

    sealed record Result(ExitCode Code, string Out, string Err);

    // ---- the declared security, spelled ----

    [Fact]
    public void The_declared_sql_security_is_spelled_on_the_routine_and_the_trigger()
    {
        var r = Run();

        Assert.Equal(ExitCode.Success, r.Code);
        // psql_procedure_clause: sql_security_clause_opt on its own line, right before the AS.
        Assert.Contains("CREATE OR ALTER PROCEDURE SECURE\nSQL SECURITY DEFINER\nAS\nBEGIN END\n", r.Out);
        // trigger_clause: trg_sql_security_clause last of the header line, after the relation.
        Assert.Contains("CREATE OR ALTER TRIGGER TR ACTIVE BEFORE INSERT ON T SQL SECURITY INVOKER\nAS\nBEGIN END\n", r.Out);
        // P declared none, and nothing is written for it: a Firebird 4 server does not mean a clause.
        Assert.DoesNotContain("CREATE OR ALTER PROCEDURE P\nSQL SECURITY", r.Out);
    }

    // ---- the forms the run read ----

    [Fact]
    public void The_run_reads_the_firebird_4_forms_and_the_indices_without_a_condition()
    {
        var r = Run();

        Assert.Equal(ExitCode.Success, r.Code);
        var executed = catalog.Commands.Select(command => command.CommandText).ToList();
        Assert.Contains(Queries.Tables, executed);
        Assert.Contains(Queries.Procedures, executed);
        Assert.Contains(Queries.Triggers, executed);
        Assert.Contains(Queries.IndicesFirebird4, executed);
        Assert.DoesNotContain(Queries.TablesFirebird3, executed);
        Assert.DoesNotContain(Queries.ProceduresFirebird3, executed);
        Assert.DoesNotContain(Queries.TriggersFirebird3, executed);
        // No RDB$INDICES.RDB$CONDITION_SOURCE on this server: the partial-index form would be a refusal.
        Assert.DoesNotContain(Queries.Indices, executed);
    }
}
