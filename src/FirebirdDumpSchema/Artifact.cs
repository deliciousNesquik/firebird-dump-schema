namespace FirebirdDumpSchema;

/// <summary>
/// The unit of output: one SQL statement addressed to one file. Decouples "which object produces
/// which SQL" (categories) from "how files are written" (the writer).
/// </summary>
/// <param name="Path">Tree-relative path with POSIX separators, e.g. <c>07_TABLES/ACCOUNT.sql</c>.</param>
/// <param name="Sql">
/// One statement without terminator. A statement that — trimmed — starts with <c>--</c> is a comment and
/// is emitted verbatim, the whole statement, without a terminator: a comment line put in front of a DDL
/// body in the same artifact leaves that body unterminated, so a comment is an artifact of its own.
/// </param>
/// <param name="Phase">Only the single-script output sorts by this. No default: a statement's phase is where it applies, and every site says so.</param>
/// <param name="Psql">True -> wrapped in a SET TERM block (see <see cref="Renderer"/>); false, the default, a plain statement.</param>
public sealed record Artifact(string Path, string Sql, Phase Phase, bool Psql = false);
