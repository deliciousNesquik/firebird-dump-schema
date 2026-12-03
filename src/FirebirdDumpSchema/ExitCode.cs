namespace FirebirdDumpSchema;

/// <summary>
/// Process exit codes: 0 ok, 1 infrastructure failure,
/// 2 usage error, 3 incomplete result (without --allow-partial any skipped object discards the
/// dump; with it, the incomplete result is written and the exit stays 3).
/// </summary>
public enum ExitCode
{
    Success = 0,
    Infrastructure = 1,
    Usage = 2,
    Incomplete = 3,
}
