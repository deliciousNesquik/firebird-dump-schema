namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The optional per-project config file, `fb-dump.toml`: found by walking up from a start directory,
/// loaded strictly — every key a string, every key known, the password key refused with the pointer
/// to `ISC_PASSWORD` — and resolved against the file's own directory when its layout names a path.
/// An empty file is a present file: it changes nothing, and says so.
/// </summary>
public class ConfigFileTests : IDisposable
{
    readonly TempDirectory dir = new();

    public void Dispose() => dir.Dispose();

    private string Write(string name, string content)
    {
        dir.Write(name, content);
        return Path.Combine(dir.Path, name);
    }

    [Fact]
    public void Locate_walks_up_and_finds_the_file()
    {
        var config = Write("fb-dump.toml", "database = \"DSN\"\n");
        var nested = Directory.CreateDirectory(Path.Combine(dir.Path, "a", "b"));

        Assert.Equal(config, ConfigFile.Locate(Path.Combine(nested.FullName)));
    }

    [Fact]
    public void Locate_without_a_file_anywhere_up_the_tree_is_null()
    {
        var nested = Directory.CreateDirectory(Path.Combine(dir.Path, "a"));
        Assert.Null(ConfigFile.Locate(nested.FullName));
    }

    [Fact]
    public void Load_parses_every_key_and_trims_nothing_but_the_file_says()
    {
        var config = ConfigFile.Load(Write("fb-dump.toml",
            "database = 'localhost/3050:employee'\nuser = 'SYSDBA'\nrole = 'RDONLY'\n"
            + "charset = 'WIN1251'\nfallback-charset = 'UTF8'\nisolation = 'snapshot'\nlayout = 'flat'\n"));

        Assert.Equal(("localhost/3050:employee", "SYSDBA", "RDONLY", "WIN1251", "UTF8", "snapshot", "flat"),
            (config.Database, config.User, config.Role, config.Charset, config.FallbackCharset, config.Isolation, config.Layout));
        Assert.True(config.Active);
    }

    [Fact]
    public void An_empty_file_is_present_and_inactive()
    {
        var config = ConfigFile.Load(Write("fb-dump.toml", "# nothing but a comment\n"));
        Assert.False(config.Active);
        Assert.Null(config.Database);
    }

    [Fact]
    public void The_password_key_is_refused_with_a_pointer_to_the_environment()
    {
        var config = Write("fb-dump.toml", "password = 'oops'\n");
        var ex = Assert.Throws<ConfigException>(() => ConfigFile.Load(config));
        Assert.Contains("ISC_PASSWORD", ex.Message);
        Assert.Contains(config, ex.Message);
    }

    [Fact]
    public void Unknown_keys_are_refused_in_order()
    {
        var config = Write("fb-dump.toml", "databse = 'x'\nzzz = 'y'\n");
        var ex = Assert.Throws<ConfigException>(() => ConfigFile.Load(config));
        Assert.Contains("unknown keys: \"databse\", \"zzz\"", ex.Message);
    }

    [Fact]
    public void A_non_string_value_is_refused()
    {
        var config = Write("fb-dump.toml", "database = 42\n");
        var ex = Assert.Throws<ConfigException>(() => ConfigFile.Load(config));
        Assert.Contains("database must be a string, not 42", ex.Message);
    }

    [Fact]
    public void A_table_value_is_refused()
    {
        var config = Write("fb-dump.toml", "[database]\nname = 'x'\n");
        var ex = Assert.Throws<ConfigException>(() => ConfigFile.Load(config));
        Assert.Contains("database must be a string", ex.Message);
    }

    [Fact]
    public void Bad_toml_is_refused_with_the_file_s_name_and_the_position()
    {
        var config = Write("fb-dump.toml", "database = 'unterminated\n");
        var ex = Assert.Throws<ConfigException>(() => ConfigFile.Load(config));
        Assert.Contains("fb-dump.toml", ex.Message);
        Assert.Contains("(line ", ex.Message);
    }

    [Fact]
    public void A_missing_file_is_refused_by_its_path_as_given()
    {
        var path = Path.Combine(dir.Path, "nowhere.toml");
        var ex = Assert.Throws<ConfigException>(() => ConfigFile.Load(path));
        Assert.Contains("nowhere.toml", ex.Message);
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public void A_relative_layout_resolves_against_the_config_file_s_directory_and_a_preset_stays()
    {
        var config = Write("fb-dump.toml", "layout = 'custom-layout.toml'\n");
        dir.Write("custom-layout.toml", "file = '{name}.sql'\n");
        var loaded = ConfigFile.Load(config);
        Assert.Equal(Path.Combine(dir.Path, "custom-layout.toml"), loaded.Layout);

        var preset = ConfigFile.Load(Write("preset.toml", "layout = 'flat'\n"));
        Assert.Equal("flat", preset.Layout);
    }
}
