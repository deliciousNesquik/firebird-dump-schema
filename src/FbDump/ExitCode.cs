namespace FbDump;

/// <summary>
/// Process exit codes, mirroring the Python CLI contract: 0 ok, 1 infrastructure failure,
/// 2 usage error, 3 incomplete result (any skipped object discards the dump).
/// </summary>
public enum ExitCode
{
    Success = 0,
    Infrastructure = 1,
    Usage = 2,
    Incomplete = 3,
}
