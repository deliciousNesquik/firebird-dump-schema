namespace FbDump;

/// <summary>
/// The unit of output: one SQL statement addressed to one file. Decouples "which object produces
/// which SQL" (categories) from "how files are written" (the writer). Port of
/// <c>fb_dump/model.py::Artifact</c>.
/// </summary>
/// <param name="Path">Tree-relative path with POSIX separators, e.g. <c>07_TABLES/ACCOUNT.sql</c>.</param>
/// <param name="Sql">One statement without terminator; lines starting with <c>--</c> are emitted verbatim.</param>
/// <param name="Psql">True -> wrapped in a SET TERM block (see the render port).</param>
/// <param name="Phase">Only the single-script output sorts by this.</param>
public sealed record Artifact(string Path, string Sql, bool Psql = false, Phase Phase = Phase.Table);
