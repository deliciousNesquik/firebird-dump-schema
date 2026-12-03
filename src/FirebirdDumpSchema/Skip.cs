namespace FirebirdDumpSchema;

/// <summary>
/// Something the catalog has and the output lacks — the run's result is incomplete (<see
/// cref="ExitCode.Incomplete"/>). Two kinds: an object the walk dropped (its generator threw) and a
/// privilege row the grants layer could not write. Both taint a dump the same way.
/// </summary>
/// <param name="What">The owner the output lacks: "table ACCOUNT", "database-level privileges", "privilege on T".</param>
/// <param name="Why">One line, the warning's own text: the exception message for an object skip, and a rewording for
/// a row skip — carrying the row counts where they are aggregated.</param>
public sealed record Skip(string What, string Why);
