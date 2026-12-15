namespace FirebirdDumpSchema;

/// <summary>
/// The connection a dump reads the catalog with. Produced by <see cref="Config.Resolve"/>; every
/// member is final there — the character set and the isolation are normalized, and the database
/// name is trimmed of surrounding blanks.
/// </summary>
/// <param name="Database">The database to dump: a file path, a host:alias or a host/port:alias.</param>
/// <param name="User">The user to connect as, or null to let the client decide.</param>
/// <param name="Password">The password: from the environment, or asked for on an interactive terminal; or null.</param>
/// <param name="Role">The SQL role to assume, or null.</param>
/// <param name="Charset">The character set of the dump files, e.g. UTF8.</param>
/// <param name="FallbackCharset">
/// The second character set tried when a value does not decode as <paramref name="Charset"/>, or null.
/// </param>
/// <param name="Isolation">The transaction isolation of the catalog read — one of <see cref="Config.Isolations"/>.</param>
public sealed record Settings(
    string Database,
    string? User,
    string? Password,
    string? Role,
    string Charset,
    string? FallbackCharset,
    string? Isolation);

/// <summary>Missing or contradictory connection settings.</summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>
/// Connection settings: command-line flags first, environment second.
/// <c>ISC_USER</c> / <c>ISC_PASSWORD</c> are the standard Firebird client variables —
/// <c>fbclient</c> itself honours them — so fb-dump only passes them through. The password is never
/// accepted on the command line (it would leak via <c>ps</c>).
/// </summary>
public static class Config
{
    public const string EnvDatabase = "FB_DATABASE";
    public const string EnvCharset = "FB_CHARSET";
    public const string EnvUser = "ISC_USER";
    public const string EnvPassword = "ISC_PASSWORD";
    public const string EnvRole = "FB_ROLE";
    public const string EnvIsolation = "FB_ISOLATION";

    /// <summary>The character set of the dump files when nothing names one.</summary>
    public const string DefaultCharset = "UTF8";

    /// <summary>The transaction isolation when nothing names one.</summary>
    public const string DefaultIsolation = "read-committed";

    // Transaction isolation for reading the catalog. All are read-only and NO WAIT; they differ in
    // what they guarantee and what they cost (see the README). Levels that would block writers
    // (SNAPSHOT TABLE STABILITY) or fail on any record being modified (read committed without record
    // version) are deliberately not offered.
    public static readonly string[] Isolations = ["read-committed", "read-consistency", "snapshot"];

    /// <summary>
    /// Resolves the settings: every parameter is the flag when it names a value and the environment
    /// when it does not; an empty string means "not given" as well. The character set and the
    /// fallback are normalized (blanks and dashes out, upper case), the isolation is one of the
    /// three offered levels, and the database must name one. <paramref name="password"/> is not an
    /// answer but a question — the run asks through it when the settings are built, after every
    /// check above has passed, so a refused run never asks anything (<see cref="SecretPrompt.For"/>
    /// is the policy Program hands in: the environment first, then the echo-off question on an
    /// interactive terminal). There is no flag for the password, so it cannot leak through the
    /// command line.
    /// </summary>
    /// <exception cref="ConfigException">No database is named, the fallback equals the charset, the isolation is unknown, or a character set is not one the provider knows.</exception>
    public static Settings Resolve(
        IReadOnlyDictionary<string, string?> env,
        string? database = null,
        string? user = null,
        string? role = null,
        string? charset = null,
        string? fallbackCharset = null,
        string? isolation = null,
        Func<string?>? password = null,
        FileConfig? file = null)
    {
        // The chain is the flag, the environment, the config file, the default — every key the same
        // way. The password is not in the chain: it is the environment's and the prompt's alone, and
        // the config file refuses to carry one.
        var db = FirstSet(FirstSet(database, Get(env, EnvDatabase)), file?.Database) ?? "";
        if (string.IsNullOrWhiteSpace(db))
        {
            throw new ConfigException($"no database given: use --database or set {EnvDatabase}");
        }
        var cs = NormalizeCharset(FirstSet(FirstSet(charset, Get(env, EnvCharset)), file?.Charset, DefaultCharset));
        var fbFlag = FirstSet(fallbackCharset, file?.FallbackCharset);
        var fb = string.IsNullOrEmpty(fbFlag) ? null : NormalizeCharset(fbFlag);
        if (fb is not null && fb == cs)
        {
            throw new ConfigException("--fallback-charset must differ from --charset");
        }
        var iso = FirstSet(FirstSet(isolation, Get(env, EnvIsolation)), file?.Isolation, DefaultIsolation).Trim().ToLowerInvariant();
        if (!Isolations.Contains(iso))
        {
            throw new ConfigException($"unknown isolation {Layout.Quote(iso)}; choose from {string.Join(", ", Isolations)}");
        }
        // The character sets are the settings' own refusal too: a name the provider cannot spell is
        // answered here, with every other refusal of the settings, before the password question —
        // the same refusal Open would make, made earlier.
        CatalogConnectionFactory.CheckCharset(cs);
        if (fb is not null)
        {
            CatalogConnectionFactory.CheckCharset(fb);
        }
        return new Settings(
            Database: db.Trim(),
            User: FirstSet(FirstSet(user, Get(env, EnvUser)), file?.User),
            Password: FirstSet(FirstSet(password?.Invoke(), Get(env, EnvPassword)), null),
            Role: FirstSet(FirstSet(role, Get(env, EnvRole)), file?.Role),
            Charset: cs,
            FallbackCharset: fb,
            Isolation: iso);
    }

    // The character set as the code spells it: no surrounding blanks, no dashes, upper case.
    private static string NormalizeCharset(string value) => value.Trim().ToUpperInvariant().Replace("-", "");

    // The first value that is actually set: null and "" both mean "not given".
    private static string? FirstSet(string? first, string? second) =>
        !string.IsNullOrEmpty(first) ? first : second;

    // The same chain, closed with the terminal default: when neither the flag nor the environment
    // names a value, the default does.
    private static string FirstSet(string? first, string? second, string fallback) =>
        FirstSet(first, second) is { Length: > 0 } value ? value : fallback;

    // A missing key and a null value are the same "not set".
    private static string? Get(IReadOnlyDictionary<string, string?> env, string key) =>
        env.TryGetValue(key, out var value) ? value : null;
}
