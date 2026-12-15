namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Config.Resolve"/>: a flag beats the environment in every parameter, the character set
/// is normalized (blanks, case, dashes), the fallback must differ from it, and the isolation is one
/// of the three offered levels. The password comes from the environment only — there is no flag for
/// it, so it cannot leak through the command line.
/// </summary>
public class ConfigTests
{
    private static readonly IReadOnlyDictionary<string, string?> DbX =
        new Dictionary<string, string?> { ["FB_DATABASE"] = "x" };

    private static IReadOnlyDictionary<string, string?> Env(params (string Key, string? Value)[] pairs)
    {
        var env = new Dictionary<string, string?>();
        foreach (var (key, value) in pairs)
        {
            env[key] = value;
        }
        return env;
    }

    [Fact]
    public void Flags_win_over_env()
    {
        var s = Config.Resolve(
            Env(("FB_DATABASE", "envdb"), ("ISC_USER", "ENVU"), ("ISC_PASSWORD", "pw"),
                ("FB_CHARSET", "win1251"), ("FB_ROLE", "ENVR")),
            database: "flagdb", user: "FLAGU", role: "FLAGR", charset: "utf-8");
        Assert.Equal(("flagdb", "FLAGU", "pw", "FLAGR", "UTF8", null),
            (s.Database, s.User, s.Password, s.Role, s.Charset, s.FallbackCharset));
    }

    [Fact]
    public void Env_only_and_defaults()
    {
        var s = Config.Resolve(Env(("FB_DATABASE", "host:alias"), ("FB_ROLE", "RDONLY")));
        Assert.Equal(("host:alias", null, null, "RDONLY", "UTF8"),
            (s.Database, s.User, s.Password, s.Role, s.Charset));
    }

    [Fact]
    public void A_provider_s_answer_beats_the_env_and_alone_leaves_it_null()
    {
        // Resolve's own chain: the provider's answer wins over the environment. A real run cannot
        // see this ordering — SecretPrompt.For answers from the environment without asking when
        // ISC_PASSWORD names one — so what protects the user there is SecretPromptTests.
        var s = Config.Resolve(Env(("FB_DATABASE", "x"), ("ISC_PASSWORD", "envpw")), password: () => "typed");
        Assert.Equal("typed", s.Password);
        // No answer (a redirected input, say): null, exactly as before the prompt existed.
        Assert.Null(Config.Resolve(DbX).Password);
    }

    [Fact]
    public void The_config_file_fills_the_gaps_the_flags_and_env_leave()
    {
        // The chain is the flag, the environment, the file, the default: the file's database fills
        // where the environment is silent, the environment's user beats the file's, the flag beats both.
        var file = new FileConfig(Database: "filedb", User: "FILEU", Role: "FILER", Charset: null,
            FallbackCharset: null, Isolation: "snapshot", Layout: null);
        var s = Config.Resolve(Env(("FB_DATABASE", "envdb"), ("ISC_USER", "ENVU")), user: "FLAGU", file: file);
        Assert.Equal(("envdb", "FLAGU", "FILER", "snapshot"),
            (s.Database, s.User, s.Role, s.Isolation));

        var silent = Config.Resolve(Env(("ISC_USER", "ENVU")), file: file);
        Assert.Equal(("filedb", "ENVU"), (silent.Database, silent.User));
    }

    [Fact]
    public void Missing_database_is_a_config_error()
    {
        var ex = Assert.Throws<ConfigException>(() => Config.Resolve(Env()));
        Assert.Contains("FB_DATABASE", ex.Message);
        // A whitespace-only database is no database either — from the environment or from the flag.
        Assert.Throws<ConfigException>(() => Config.Resolve(Env(("FB_DATABASE", "  "))));
        Assert.Throws<ConfigException>(() => Config.Resolve(DbX, database: "  "));
    }

    [Fact]
    public void Fallback_charset_must_differ_from_charset()
    {
        // Both spellings normalize to UTF8, so a fallback of "UTF-8" clashes with the charset.
        Assert.Throws<ConfigException>(() => Config.Resolve(DbX, charset: "utf8", fallbackCharset: "UTF-8"));
        // A different fallback survives, normalized like the charset is.
        Assert.Equal("WIN1251", Config.Resolve(DbX, fallbackCharset: "win1251").FallbackCharset);
    }

    [Fact]
    public void Charset_is_normalized_blanks_case_and_dashes()
    {
        Assert.Equal("WIN1251", Config.Resolve(DbX, charset: " win-1251 ").Charset);
        Assert.Equal("UTF8", Config.Resolve(Env(("FB_DATABASE", "x"), ("FB_CHARSET", " utf-8 "))).Charset);
        Assert.Equal("UTF8", Config.Resolve(DbX).Charset);
    }

    [Fact]
    public void Isolation_default_flag_and_env()
    {
        Assert.Equal("read-committed", Config.Resolve(DbX).Isolation);
        Assert.Equal("snapshot", Config.Resolve(Env(("FB_DATABASE", "x"), ("FB_ISOLATION", "snapshot"))).Isolation);
        Assert.Equal("read-committed",
            Config.Resolve(Env(("FB_DATABASE", "x"), ("FB_ISOLATION", "snapshot")), isolation: "read-committed").Isolation);
        Assert.Equal("snapshot", Config.Resolve(DbX, isolation: " SNAPSHOT ").Isolation);
    }

    [Fact]
    public void Unknown_isolation_is_a_config_error()
    {
        var ex = Assert.Throws<ConfigException>(() => Config.Resolve(DbX, isolation: "serializable"));
        Assert.Equal("unknown isolation \"serializable\"; choose from read-committed, read-consistency, snapshot", ex.Message);
        Assert.Throws<ConfigException>(() => Config.Resolve(Env(("FB_DATABASE", "x"), ("FB_ISOLATION", "repeatable-read"))));
    }

    [Fact]
    public void An_unknown_isolation_is_named_escaped_however_it_comes()
    {
        // A flag value that is not one of the levels is refused by the parser already; the environment
        // can still carry anything, and the refusal has to stay one line whatever it holds.
        const string Levels = "; choose from read-committed, read-consistency, snapshot";
        var ex = Assert.Throws<ConfigException>(() => Config.Resolve(DbX, isolation: "a\"b\nc\\d"));
        Assert.Equal("unknown isolation \"a\\\"b\\nc\\\\d\"" + Levels, ex.Message);
        ex = Assert.Throws<ConfigException>(() =>
            Config.Resolve(Env(("FB_DATABASE", "x"), ("FB_ISOLATION", "\"x\""))));
        Assert.Equal("unknown isolation \"\\\"x\\\"\"" + Levels, ex.Message);
    }

    [Fact]
    public void Empty_values_mean_not_given()
    {
        // An empty flag defers to the environment, and an empty user, role or password becomes null
        // rather than an empty string.
        var s = Config.Resolve(Env(("FB_DATABASE", "envdb"), ("ISC_USER", "ENVU")), database: "", user: "");
        Assert.Equal(("envdb", "ENVU"), (s.Database, s.User));
        Assert.Null(Config.Resolve(Env(("FB_DATABASE", "x"), ("ISC_PASSWORD", ""))).Password);
    }

    [Fact]
    public void Empty_env_values_fall_through_to_the_defaults()
    {
        // The chain does not stop at the environment: an explicitly empty value there defers to the
        // terminal default, and the isolation default applies without a throw.
        var s = Config.Resolve(Env(("FB_DATABASE", "x"), ("ISC_USER", ""), ("FB_ROLE", ""),
            ("FB_CHARSET", ""), ("FB_ISOLATION", "")));
        Assert.Null(s.User);
        Assert.Null(s.Role);
        Assert.Equal("UTF8", s.Charset);
        Assert.Equal("read-committed", s.Isolation);
    }
}
