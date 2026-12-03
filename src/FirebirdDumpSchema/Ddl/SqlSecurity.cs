namespace FirebirdDumpSchema;

/// <summary>
/// The <c>SQL SECURITY</c> clause's one spelling: true DEFINER, false INVOKER — the choice a header
/// declares, written the same way by the tables', the routines' and the packages' and triggers'
/// generators. A body takes no clause of its own (the engine refuses it there); null in a record is
/// nothing declared, and nothing is written.
/// </summary>
internal static class SqlSecurity
{
    /// <summary><c>DEFINER</c> or <c>INVOKER</c>, as the clause spells the choice.</summary>
    public static string Spelled(bool choice) => choice ? "DEFINER" : "INVOKER";
}
