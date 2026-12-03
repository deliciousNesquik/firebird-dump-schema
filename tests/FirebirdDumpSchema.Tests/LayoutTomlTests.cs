using System.Text;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// Reading a layout from TOML: what is accepted, what is refused, and with which message. Whether a
/// document is valid TOML — its syntax and its duplicate keys — is the parser's verdict (Tomlyn,
/// reported as the first error and its position); the rules on top of that are the layout's own, and a
/// document that breaks one is refused with a <see cref="LayoutException"/>. Rules that look like
/// mistakes are pinned on purpose.
/// </summary>
public class LayoutTomlTests
{
    const string Manual = "<manual>";
    const string KnownCategories =
        "role, collation, external_function, generator, exception, domain, table, index, function, view, procedure, package, trigger";

    // README.md, "Directory layout and file names": start from a preset and change what you need.
    const string Readme = """
        base = "plain"                  # preset to start from
        file = "{name}.sql"             # file name template; placeholders: {name}, {type}
        database = "DATABASE.sql"       # database-level file

        [dirs]                          # category -> directory; "" is the directory root, "/" is for subdirectories
        table  = "Tables"
        index  = "Tables/Indices"
        view   = "Views"
        role   = ""

        [files]                         # file name overrides for specific categories
        index  = "{name}.index.sql"
        """;

    // ---- a valid document, then one refusal per rule ----

    [Fact]
    public void Readme_example_parses_to_the_expected_layout()
    {
        var layout = LayoutLoader.FromToml(Readme, Manual);

        // Mentioned categories take their directory, the rest keep the base preset's.
        Assert.Equal(new Dictionary<CategoryKey, string>
        {
            [CategoryKey.Role] = "",
            [CategoryKey.Collation] = "COLLATIONS",
            [CategoryKey.ExternalFunction] = "EXTERNAL_FUNCTIONS",
            [CategoryKey.Generator] = "GENERATORS",
            [CategoryKey.Exception] = "EXCEPTIONS",
            [CategoryKey.Domain] = "DOMAINS",
            [CategoryKey.Table] = "Tables",
            [CategoryKey.Index] = "Tables/Indices",
            [CategoryKey.Function] = "FUNCTIONS",
            [CategoryKey.View] = "Views",
            [CategoryKey.Procedure] = "PROCEDURES",
            [CategoryKey.Package] = "PACKAGES",
            [CategoryKey.Trigger] = "TRIGGERS",
        }, layout.Dirs);
        Assert.Equal("{name}.sql", layout.FileTemplate);
        Assert.Equal("DATABASE.sql", layout.DatabaseFile);
        Assert.Equal(new Dictionary<CategoryKey, string> { [CategoryKey.Index] = "{name}.index.sql" }, layout.FileOverrides);

        Assert.Equal("Tables/ACCOUNT.sql", layout.PathFor(CategoryKey.Table, "ACCOUNT"));
        Assert.Equal("Tables/Indices/IX1.index.sql", layout.PathFor(CategoryKey.Index, "IX1"));
        Assert.Equal("Views/V.sql", layout.PathFor(CategoryKey.View, "V"));
        Assert.Equal("R.sql", layout.PathFor(CategoryKey.Role, "R")); // "" is the tree root: no leading slash
        Assert.Equal("FUNCTIONS/F.sql", layout.PathFor(CategoryKey.Function, "F")); // untouched category keeps the base
    }

    [Theory]
    [InlineData("version = 2", "layout version must be the integer 1, not 2")]
    [InlineData("base = \"nope\"", "unknown base preset \"nope\"; choose from numbered, plain, flat")]
    [InlineData("dirs.table = \"../x\"", "dirs.table: directory must be relative to the tree")]
    [InlineData("dirs.table = \"/abs\"", "dirs.table: directory must be relative to the tree")]
    [InlineData("file = \"{email}.sql\"", "file: template must contain {name}")]
    [InlineData("foo = 1", "unknown keys: \"foo\"")]
    public void Each_layout_rule_is_refused_with_its_message(string toml, string message) =>
        Assert.Contains(message, Refused(toml).Message);

    [Fact]
    public void The_source_names_the_document_in_every_message()
    {
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.FromToml("version = 2", "lay.toml"));
        Assert.Equal("lay.toml: layout version must be the integer 1, not 2", ex.Message);
    }

    // ---- directories: a base preset, then what the document changes ----
    [Fact]
    public void Custom_layout_russian_and_nested()
    {
        var layout = LayoutLoader.FromToml(
            """
            base = "plain"
            database = "БАЗА.sql"

            [dirs]
            table = "Таблицы"
            index = "Таблицы/Индексы"
            role = ""

            [files]
            index = "{name}.index.sql"
            """, Manual);

        Assert.Equal("Таблицы/ACCOUNT.sql", layout.PathFor(CategoryKey.Table, "ACCOUNT"));
        Assert.Equal("Таблицы/Индексы/IX1.index.sql", layout.PathFor(CategoryKey.Index, "IX1"));
        Assert.Equal("R.sql", layout.PathFor(CategoryKey.Role, "R"));
        Assert.Equal("VIEWS/V.sql", layout.PathFor(CategoryKey.View, "V"));
        Assert.Equal("БАЗА.sql", layout.DatabaseFile);
    }

    [Fact]
    public void Dir_normalisation()
    {
        var layout = LayoutLoader.FromToml("[dirs]\ntable = \"a//b/\"\nview = '.\\c'\n", Manual);
        Assert.Equal("a/b", layout.Dirs[CategoryKey.Table]);
        Assert.Equal("c", layout.Dirs[CategoryKey.View]);
    }

    [Theory]
    [InlineData("[dirs]\ntable = \"../x\"", "dirs.table: directory must be relative")]
    [InlineData("[dirs]\ntable = \"/abs\"", "dirs.table: directory must be relative")]
    [InlineData("[dirs]\ntables = \"X\"", "[dirs]: unknown category \"tables\"; known: " + KnownCategories)]
    [InlineData("[dirz]", "unknown keys: \"dirz\"")]
    [InlineData("file = \"{type}.sql\"", "file: template must contain {name}")]
    [InlineData("file = \"{name}.{owner}.sql\"", "file: unknown placeholders owner; allowed: {name}, {type}")]
    [InlineData("file = \"sub/{name}.sql\"", "file: template must not contain path separators (use [dirs])")]
    [InlineData("base = \"nope\"", "unknown base preset \"nope\"")]
    [InlineData("database = \"dir/DB.sql\"", "database must be a plain file name without : * ? \" < > |")]
    [InlineData("database = \"\"", "database must be a plain file name")]
    [InlineData("dirs = \"not a table\"", "<manual>: [dirs] must be a table")]
    [InlineData("[dirs]\ntable = 5", "[dirs]: table must be a string")]
    public void Invalid_layouts_raise(string toml, string message) =>
        Assert.Contains(message, Refused(toml).Message);

    [Fact]
    public void Unicode_layout_loads_with_every_category_present()
    {
        // The manifest round trip of this layout is
        // LayoutManifestTests.A_written_manifest_loads_back_as_the_same_layout_and_the_same_text.
        var layout = LayoutLoader.FromToml(
            """
            base = "plain"

            [dirs]
            table = "Таблицы"

            [files]
            table = "{name}.таблица.sql"
            """, Manual);
        Assert.Equal(13, layout.Dirs.Count);
        Assert.Equal("Таблицы/ACCOUNT.таблица.sql", layout.PathFor(CategoryKey.Table, "ACCOUNT"));
        Assert.Equal("{name}.таблица.sql", layout.FileOverrides![CategoryKey.Table]);
    }

    [Fact]
    public void An_empty_document_is_the_numbered_preset()
    {
        // An empty document is the numbered preset, whichever way it is spelled.
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml("", Manual));
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml("# only a comment\n", Manual));
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml("base = \"numbered\"\nversion = 1\n", Manual));
    }

    [Theory]
    [InlineData("[dirs]\ntable = './C:/x'")]
    [InlineData("[dirs]\ntable = 'a/C:b'")]
    [InlineData("[dirs]\ntable = 'a*b'")]
    [InlineData("[dirs]\ntable = 'a. '")]
    [InlineData("file = \"C:{name}.sql\"")]
    [InlineData("file = \"{type}:{name}.sql\"")]
    [InlineData("file = \"{name!r}.sql\"")]
    [InlineData("file = \"{name:>10}.sql\"")]
    [InlineData("file = \"{name}\\u0001.sql\"")]
    [InlineData("database = \"C:DB.sql\"")]
    [InlineData("database = \"DB?.sql\"")]
    public void Paths_that_escape_or_break_are_rejected(string toml) =>
        Assert.Throws<LayoutException>(() => LayoutLoader.FromToml(toml, Manual));

    [Fact]
    public void Layout_file_with_bom_loads()
    {
        // Files are read as UTF-8; a leading byte-order mark is dropped.
        using var dir = new TempDirectory();
        var file = dir.Write("lay.toml", "\uFEFFbase = \"flat\"\n");
        AssertLayoutEquals(Layout.Preset("flat"), LayoutLoader.Load(file));

        dir.Write(Layout.ManifestName, "\uFEFFbase = \"plain\"\n");
        AssertLayoutEquals(Layout.Preset("plain"), LayoutLoader.LoadManifest(dir.Path));
    }

    [Fact]
    public void Manifest_with_broken_toml_is_refused()
    {
        using var dir = new TempDirectory();
        dir.Write(Layout.ManifestName, "= broken");
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.LoadManifest(dir.Path));
        Assert.StartsWith(Path.Combine(dir.Path, Layout.ManifestName) + ": ", ex.Message);
    }

    [Fact]
    public void Layout_edge_validation()
    {
        Assert.Equal("10_VIEWS/view-V.sql", LayoutLoader.FromToml("[files]\nview = \"{type}-{name}.sql\"\n", Manual)
            .PathFor(CategoryKey.View, "V"));
        Assert.Contains("files.table must be a non-empty string",
            Refused("[files]\ntable = \"\"").Message);
        Assert.Contains("file: template has an unmatched '{'", Refused("file = \"{name\"").Message);
        Assert.Contains("dirs.table: directory must be relative", Refused("[dirs]\ntable = \"C:\\\\x\"").Message);
    }

    [Fact]
    public void Base_plain_with_version_2_is_refused_mentioning_the_version()
    {
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.FromToml("base = \"plain\"\nversion = 2\n", Manual));
        Assert.Contains("version", ex.Message);
    }

    // ---- version: the integer 1, and nothing else ----

    [Theory]
    [InlineData("version = 1")]
    [InlineData("version = +1")]
    public void The_version_1_is_accepted(string toml) =>
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml(toml, Manual));

    [Theory]
    [InlineData("version = 0", "layout version must be the integer 1, not 0")]
    [InlineData("version = 2", "layout version must be the integer 1, not 2")]
    // A float, a boolean, a string, a container or a date is not the integer 1.
    [InlineData("version = 1.0", "layout version must be the integer 1, not 1.0")]
    [InlineData("version = 1e0", "layout version must be the integer 1, not 1.0")]
    [InlineData("version = true", "layout version must be the integer 1, not true")]
    [InlineData("version = false", "layout version must be the integer 1, not false")]
    [InlineData("version = \"1\"", "layout version must be the integer 1, not \"1\"")]
    [InlineData("version = [1]", "layout version must be the integer 1, not an array")]
    [InlineData("version = { major = 1 }", "layout version must be the integer 1, not a table")]
    [InlineData("version = 1979-05-27", "layout version must be the integer 1, not a date or time")]
    public void Any_other_version_is_refused(string toml, string message) =>
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);

    // ---- base and the overlay ----

    [Fact]
    public void Default_base_is_numbered_and_base_flat_keeps_its_template()
    {
        var flat = LayoutLoader.FromToml("base = \"flat\"\n", Manual);
        Assert.Equal("{name}.{type}.sql", flat.FileTemplate);
        Assert.Equal("ACCOUNT.table.sql", flat.PathFor(CategoryKey.Table, "ACCOUNT"));

        // An explicit file replaces the base's template for every category without an override.
        flat = LayoutLoader.FromToml("base = \"flat\"\nfile = \"{name}.sql\"\n", Manual);
        Assert.Equal("{name}.sql", flat.FileTemplate);
        Assert.Null(flat.FileOverrides);
        Assert.Equal("ACCOUNT.sql", flat.PathFor(CategoryKey.Table, "ACCOUNT"));

        // ...and an explicit directory moves one category only.
        flat = LayoutLoader.FromToml("base = \"flat\"\n[dirs]\ntable = \"X\"\n", Manual);
        Assert.Equal("X/ACCOUNT.table.sql", flat.PathFor(CategoryKey.Table, "ACCOUNT"));
        Assert.Equal("R.role.sql", flat.PathFor(CategoryKey.Role, "R"));
    }

    [Theory]
    // An empty base is not "no preset": the document starts from a named one or from the default.
    [InlineData("base = \"\"", "unknown base preset \"\"; choose from numbered, plain, flat")]
    [InlineData("base = \"Flat\"", "unknown base preset \"Flat\"; choose from numbered, plain, flat")]
    [InlineData("base = 1", "unknown base preset 1; choose from numbered, plain, flat")]
    [InlineData("base = true", "unknown base preset true; choose from numbered, plain, flat")]
    [InlineData("base = 1.5", "unknown base preset 1.5; choose from numbered, plain, flat")]
    // A base that is not even a string is refused like any other unknown one.
    [InlineData("base = [\"plain\"]", "unknown base preset an array; choose from numbered, plain, flat")]
    [InlineData("base = { name = \"plain\" }", "unknown base preset a table; choose from numbered, plain, flat")]
    public void An_unknown_base_preset_is_refused(string toml, string message) =>
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);

    [Fact]
    public void A_value_is_named_as_a_quoted_string_that_stays_on_one_line()
    {
        // A quote, a backslash, a line break or a control character in a value is escaped as in a TOML
        // basic string, so the refusal stays one unambiguous line whatever the document holds.
        Assert.Equal("<manual>: unknown base preset \"a\\\"b\\\\c\"; choose from numbered, plain, flat",
            Refused("base = \"a\\\"b\\\\c\"").Message);
        Assert.Equal("<manual>: layout version must be the integer 1, not \"line1\\nline2\"",
            Refused("version = \"\"\"line1\nline2\"\"\"").Message);
        Assert.Equal("<manual>: layout version must be the integer 1, not \"a\\u0001\\u007f\\t\\rb\"",
            Refused("version = \"a\\u0001\\u007F\\t\\rb\"").Message);
        Assert.Equal("<manual>: unknown base preset \"Таблица\"; choose from numbered, plain, flat",
            Refused("base = \"Таблица\"").Message);
    }

    // ---- [dirs]: "" is the tree root, "/" nests (backslashes count as "/"), "." and empty parts drop ----

    [Theory]
    [InlineData("", "")]
    [InlineData(".", "")]
    [InlineData("./", "")]
    [InlineData("a/", "a")]
    [InlineData("a\\b", "a/b")]
    [InlineData("a/./b", "a/b")]
    [InlineData("a//b/", "a/b")]
    [InlineData("a.b", "a.b")]
    [InlineData("a..b", "a..b")]
    [InlineData("a b", "a b")]
    [InlineData("-a", "-a")]
    [InlineData("~", "~")]
    [InlineData("$HOME/x", "$HOME/x")]
    [InlineData("CON", "CON")]            // reserved device names are SafeComponent's business, not a directory's
    [InlineData("NUL.txt", "NUL.txt")]
    [InlineData("Таблицы/Индексы", "Таблицы/Индексы")]
    public void Accepted_directories_are_normalised(string value, string expected) =>
        Assert.Equal(expected, LayoutLoader.FromToml($"[dirs]\ntable = '{value}'\n", Manual).Dirs[CategoryKey.Table]);

    [Theory]
    [InlineData("/abs")]                  // absolute
    [InlineData("//x")]
    [InlineData("\\abs")]
    [InlineData("\\\\server\\share")]
    [InlineData("C:\\x")]                 // drive letter (the colon is unsafe)
    [InlineData("..")]                    // ".." anywhere
    [InlineData("../x")]
    [InlineData("x/..")]
    [InlineData("a/../b")]
    [InlineData("a/C:b")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("a. ")]                  // a component must not start or end with a dot or a space
    [InlineData("a.")]
    [InlineData(" a")]
    [InlineData("a ")]
    [InlineData(".a")]
    [InlineData("..a")]
    public void Refused_directories(string value) =>
        Assert.Equal(
            "<manual>: dirs.table: directory must be relative to the tree, without '..', drive letters or : * ? \" < > |",
            Refused($"[dirs]\ntable = '{value}'\n").Message);

    [Fact]
    public void Control_characters_in_a_directory_are_refused()
    {
        // Basic strings, so the escapes become real control characters.
        Assert.Contains("dirs.table: directory must be relative", Refused("[dirs]\ntable = \"a\\tb\"\n").Message);
        Assert.Contains("dirs.table: directory must be relative", Refused("[dirs]\ntable = \"a\\u0001b\"\n").Message);
    }

    [Fact]
    public void Dirs_must_be_a_table_of_strings()
    {
        Assert.Equal("<manual>: [dirs] must be a table", Refused("dirs = \"not a table\"\n").Message);
        Assert.Equal("<manual>: [dirs] must be a table", Refused("dirs = 5\n").Message);
        Assert.Equal("<manual>: [dirs] must be a table", Refused("dirs = true\n").Message);
        Assert.Equal("<manual>: [dirs] must be a table", Refused("dirs = [\"table\"]\n").Message);
        Assert.Equal("<manual>: [dirs] must be a table", Refused("[[dirs]]\ntable = \"X\"\n").Message);
        Assert.Equal("<manual>: [dirs]: table must be a string", Refused("[dirs]\ntable = 5\n").Message);
        Assert.Equal("<manual>: [dirs]: table must be a string", Refused("[dirs]\ntable = [\"X\"]\n").Message);
        Assert.Equal("<manual>: [dirs]: table must be a string", Refused("[dirs]\ntable = { nested = \"X\" }\n").Message);
    }

    [Theory]
    [InlineData("Table")]
    [InlineData("TABLE")]
    [InlineData("tables")]
    [InlineData("external function")]
    [InlineData("external-function")]
    [InlineData("")]
    public void Unknown_category_in_dirs_is_refused(string key) =>
        Assert.Equal("<manual>: [dirs]: unknown category \"" + key + "\"; known: " + KnownCategories,
            Refused($"[dirs]\n\"{key}\" = \"X\"\n").Message);

    [Fact]
    public void An_unknown_category_is_reported_escaped()
    {
        // The key is a user string: it is quoted like any other value in a refusal, so a quote or a
        // line break in it arrives escaped, not raw.
        Assert.Equal("<manual>: [dirs]: unknown category \"a\\\"b\\n\"; known: " + KnownCategories,
            Refused("[dirs]\n\"a\\\"b\\n\" = \"X\"\n").Message);
    }

    [Fact]
    public void Every_syntax_for_a_table_works_the_same()
    {
        // A dotted key, a header and an inline table all produce the same [dirs] table.
        const string message = "<manual>: [dirs]: unknown category \"tables\"; known: " + KnownCategories;
        Assert.Equal(message, Refused("[dirs]\ntables = \"X\"\n").Message);
        Assert.Equal(message, Refused("dirs.tables = \"X\"\n").Message);
        Assert.Equal(message, Refused("dirs = { tables = \"X\" }\n").Message);
        Assert.Equal("X/ACC.sql", LayoutLoader.FromToml("dirs.table = \"X\"\n", Manual).PathFor(CategoryKey.Table, "ACC"));
    }

    // ---- file and [files]: templates take the bare {name} and {type} placeholders only ----

    [Theory]
    [InlineData("{name}.sql", "{name}.sql", "07_TABLES/X.sql")]
    [InlineData("{name}", "{name}", "07_TABLES/X")]
    [InlineData("{type}-{name}.sql", "{type}-{name}.sql", "07_TABLES/table-X.sql")]
    [InlineData("{name}.{type}.sql", "{name}.{type}.sql", "07_TABLES/X.table.sql")]
    [InlineData("{name}{name}.sql", "{name}{name}.sql", "07_TABLES/XX.sql")]
    [InlineData("{name} .sql", "{name} .sql", "07_TABLES/X .sql")]
    [InlineData("{name}\\u00e9.sql", "{name}é.sql", "07_TABLES/Xé.sql")]
    [InlineData("{name}\\u007f.sql", "{name}\u007f.sql", "07_TABLES/X\u007f.sql")] // DEL is not below U+0020
    // Doubled braces are literal braces, before and after a field:
    [InlineData("{name}{{x}}.sql", "{name}{{x}}.sql", "07_TABLES/X{x}.sql")]
    [InlineData("{name}}}.sql", "{name}}}.sql", "07_TABLES/X}.sql")]
    [InlineData("{{{name}}}.sql", "{{{name}}}.sql", "07_TABLES/{X}.sql")]
    // An empty format spec does not count as one, so {name:} passes.
    [InlineData("{name:}", "{name:}", "07_TABLES/X")]
    public void Accepted_templates(string toml, string template, string path)
    {
        var layout = LayoutLoader.FromToml($"file = \"{toml}\"\n", Manual);
        Assert.Equal(template, layout.FileTemplate);
        Assert.Equal(path, layout.PathFor(CategoryKey.Table, "X"));
    }

    [Fact]
    public void An_empty_format_spec_fills_like_the_bare_placeholder()
    {
        // The empty format spec is the bare placeholder, and validation lets it through — so PathFor
        // must fill it instead of leaving the braces in a file name.
        var layout = LayoutLoader.FromToml("base = \"flat\"\nfile = \"{name:}.{type:}.sql\"\n", Manual);
        Assert.Equal("{name:}.{type:}.sql", layout.FileTemplate);
        Assert.Equal("ACC.table.sql", layout.PathFor(CategoryKey.Table, "ACC"));
    }

    [Fact]
    public void Toml_string_kinds_give_the_same_template() =>
        Assert.Equal("{name}.sql", LayoutLoader.FromToml("file = '{name}.sql'\n", Manual).FileTemplate);

    [Theory]
    [InlineData("file = \"\"", "file must be a non-empty string")]
    [InlineData("file = 5", "file must be a non-empty string")]
    [InlineData("file = true", "file must be a non-empty string")]
    [InlineData("file = [\"{name}.sql\"]", "file must be a non-empty string")]
    [InlineData("file = \"{type}.sql\"", "file: template must contain {name}")]
    [InlineData("file = \"{{name}}\"", "file: template must contain {name}")]
    [InlineData("file = \"{{}}\"", "file: template must contain {name}")]
    [InlineData("file = \"{0}.sql\"", "file: template must contain {name}")]
    [InlineData("file = \"{ name }.sql\"", "file: template must contain {name}")]
    [InlineData("file = \"{Name}.sql\"", "file: template must contain {name}")]
    [InlineData("file = \"{name.name}\"", "file: template must contain {name}")]
    [InlineData("file = \"{email}.sql\"", "file: template must contain {name}")] // no {name} at all: that is reported first
    [InlineData("file = \"{name}.{owner}.sql\"", "file: unknown placeholders owner; allowed: {name}, {type}")]
    [InlineData("file = \"{zeta}{Alpha}{name}{beta}\"", "file: unknown placeholders Alpha, beta, zeta; allowed: {name}, {type}")]
    // Braces: doubled ones are a literal brace; a single one opens or closes a placeholder and nothing else.
    [InlineData("file = \"{name\"", "file: template has an unmatched '{'")]
    [InlineData("file = \"{name.sql\"", "file: template has an unmatched '{'")]
    [InlineData("file = \"{\"", "file: template has an unmatched '{'")]
    [InlineData("file = \"{name}{\"", "file: template has an unmatched '{'")]
    [InlineData("file = \"{name}}.sql\"", "file: template has an unmatched '}'")]
    [InlineData("file = \"{ {name} }\"", "file: template has a '{' inside a placeholder")]
    [InlineData("file = \"{na{me}\"", "file: template has a '{' inside a placeholder")]
    // A placeholder is {name} and nothing more: a conversion or a format spec is refused, closed or not.
    [InlineData("file = \"{name!r}.sql\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name!\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name!xyz}\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name:>10}.sql\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name:>5\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name:{x}\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name:\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{owner!\"", "file: placeholders take no format spec or conversion ({owner} only)")] // before the unknown placeholder
    [InlineData("file = \"{name:>{type}}\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"sub/{name}.sql\"", "file: template must not contain path separators (use [dirs])")]
    [InlineData("file = \"a\\\\{name}.sql\"", "file: template must not contain path separators (use [dirs])")]
    [InlineData("file = \"C:{name}.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    [InlineData("file = \"{name}?.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    [InlineData("file = \"{name}\\u0001.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    [InlineData("file = \"{name}\\t.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    public void Refused_templates(string toml, string message) =>
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);

    [Fact]
    public void The_template_rules_name_the_entry_of_files_the_same_way()
    {
        Assert.Equal("<manual>: files.index: template has an unmatched '{'", Refused("[files]\nindex = \"{name\"\n").Message);
        Assert.Equal("<manual>: files.index: template has an unmatched '}'", Refused("[files]\nindex = \"{name}}\"\n").Message);
        Assert.Equal("<manual>: files.index: placeholders take no format spec or conversion ({name} only)", Refused("[files]\nindex = \"{name!r}\"\n").Message);
    }

    [Fact]
    public void Files_overrides_take_the_same_rules_as_dirs_and_file()
    {
        var layout = LayoutLoader.FromToml("[files]\nindex = \"{name}.index.sql\"\n", Manual);
        Assert.Equal("08_INDICES/IX.index.sql", layout.PathFor(CategoryKey.Index, "IX"));
        Assert.Equal("07_TABLES/X.sql", layout.PathFor(CategoryKey.Table, "X"));

        Assert.Equal("<manual>: [files] must be a table", Refused("files = \"{name}.sql\"\n").Message);
        Assert.Equal("<manual>: [files]: unknown category \"indices\"; known: " + KnownCategories,
            Refused("[files]\nindices = \"{name}.sql\"\n").Message);
        Assert.Equal("<manual>: [files]: index must be a string", Refused("[files]\nindex = 5\n").Message);
        Assert.Equal("<manual>: files.index: template must contain {name}", Refused("[files]\nindex = \"{type}.sql\"\n").Message);
    }

    [Fact]
    public void File_is_checked_before_the_per_category_templates()
    {
        // The template is checked before the per-category ones, so it is the one reported.
        Assert.Equal("<manual>: file: template must contain {name}", Refused("file = \"a\"\n[files]\ntable = \"b\"\n").Message);
    }

    [Fact]
    public void Files_overrides_keep_document_order()
    {
        // The manifest writes [files] back in this order (LayoutManifestTests).
        var layout = LayoutLoader.FromToml("[files]\ntrigger = \"{name}.t.sql\"\nindex = \"{name}.i.sql\"\n", Manual);
        Assert.Equal(new[] { CategoryKey.Trigger, CategoryKey.Index }, layout.FileOverrides!.Keys.ToArray());
    }

    // ---- database: a plain file name ----

    [Theory]
    [InlineData("БАЗА.sql")]
    [InlineData("DB.sql")]
    [InlineData("a.b.c")]
    public void Accepted_database_names(string name) =>
        Assert.Equal(name, LayoutLoader.FromToml($"database = \"{name}\"\n", Manual).DatabaseFile);

    [Theory]
    [InlineData("database = \"\"")]
    [InlineData("database = 5")]
    [InlineData("database = true")]
    [InlineData("database = [\"a\"]")]
    [InlineData("database = \"dir/DB.sql\"")]
    [InlineData("database = \"DB\\\\x.sql\"")]
    [InlineData("database = \"C:DB.sql\"")]
    [InlineData("database = \"DB?.sql\"")]
    [InlineData("database = \" DATABASE.sql\"")]
    [InlineData("database = \"DATABASE.sql \"")]
    [InlineData("database = \"DATABASE.sql.\"")]
    [InlineData("database = \".DATABASE.sql\"")]
    [InlineData("database = \"DB\\t.sql\"")]
    public void Refused_database_names(string toml) =>
        Assert.Equal("<manual>: database must be a plain file name without : * ? \" < > |", Refused(toml).Message);

    // ---- document keys ----

    [Fact]
    public void Every_allowed_key_can_be_present() => AssertLayoutEquals(Layout.Preset("plain"),
        LayoutLoader.FromToml("version = 1\nbase = \"plain\"\nfile = \"{name}.sql\"\ndatabase = \"DATABASE.sql\"\n\n[dirs]\n\n[files]\n", Manual));

    [Theory]
    [InlineData("[dirz]", "unknown keys: \"dirz\"")]
    [InlineData("foo = 1", "unknown keys: \"foo\"")]
    [InlineData("extra = 1\n[files]\nindex = \"{name}.sql\"\n", "unknown keys: \"extra\"")]
    [InlineData("foo = 1\nbar = 2\nBaz = 3", "unknown keys: \"Baz\", \"bar\", \"foo\"")]
    [InlineData("foo.bar = 1", "unknown keys: \"foo\"")]
    public void Unknown_top_level_keys_are_refused(string toml, string message) =>
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);

    [Theory]
    [InlineData(10, "\"k00\", \"k01\", \"k02\", \"k03\", \"k04\", \"k05\", \"k06\", \"k07\", \"k08\", \"k09\"")]
    [InlineData(11, "\"k00\", \"k01\", \"k02\", \"k03\", \"k04\", \"k05\", \"k06\", \"k07\", \"k08\", \"k09\", … and 1 more")]
    [InlineData(13, "\"k00\", \"k01\", \"k02\", \"k03\", \"k04\", \"k05\", \"k06\", \"k07\", \"k08\", \"k09\", … and 3 more")]
    [InlineData(40, "\"k00\", \"k01\", \"k02\", \"k03\", \"k04\", \"k05\", \"k06\", \"k07\", \"k08\", \"k09\", … and 30 more")]
    public void Unknown_keys_are_listed_up_to_ten_then_counted(int count, string list)
    {
        // Written in reverse order: the list follows ordinal order whatever the document's.
        var document = string.Join("\n", Enumerable.Range(0, count).Reverse().Select(i => $"k{i:D2} = 1")) + "\n";
        Assert.Equal("<manual>: unknown keys: " + list, Refused(document).Message);
    }

    [Fact]
    public void An_unknown_key_is_reported_escaped()
    {
        // A key of the document is a user string too: the refusal quotes it like any other value, so a
        // quote or a line break in it arrives escaped, not raw.
        Assert.Equal("<manual>: unknown keys: \"a\\\"b\\n\"", Refused("\"a\\\"b\\n\" = 1\n").Message);
    }

    // ---- TOML syntax and duplicate keys: the parser's verdict ----

    [Theory]
    [InlineData("this is not toml = = =")]
    [InlineData("version = 1\nfoo = \n")]
    [InlineData("file = \"abc\n")]
    [InlineData("file = \"\\uD800\"")]              // a lone surrogate is no Unicode scalar value
    [InlineData("file = \"a\u007Fb\"")]            // a raw DEL is a control character
    [InlineData("version = 9223372036854775808")]
    public void A_document_that_is_not_valid_toml_is_refused_with_the_first_error_and_its_position(string toml) =>
        Assert.Matches(@"^<manual>: .+ \(line \d+, column \d+\)$", Refused(toml).Message);

    [Fact]
    public void The_first_error_comes_with_its_line_and_column()
    {
        Assert.Equal("<manual>: Unexpected token end-of-line found while expecting a value (line 2, column 7)",
            Refused("version = 1\nfoo = \n").Message);
        Assert.Equal("<manual>: Invalid control character found (line 1, column 8)",
            Refused("file = \"a\u007Fb\"").Message);
        // Of several errors, the first one.
        Assert.Equal("<manual>: Invalid newline in a string (line 1, column 12)", Refused("file = \"abc\n").Message);
    }

    [Theory]
    [InlineData("file = \"a\\", "unterminated string or escape sequence (line 1, column 10)")]
    [InlineData("file = \"a\\u", "unterminated string or escape sequence (line 1, column 10)")]
    [InlineData("file = \"a\\u12", "unterminated string or escape sequence (line 1, column 10)")]
    [InlineData("file = \"a\\U00", "unterminated string or escape sequence (line 1, column 10)")]
    [InlineData("file = \"a\\U0000000", "unterminated string or escape sequence (line 1, column 10)")] // one digit short of a complete \U escape
    [InlineData("file = \"\"\"a\\u", "unterminated string or escape sequence (line 1, column 12)")]
    [InlineData("file = \"a\\\\\\u", "unterminated string or escape sequence (line 1, column 12)")] // of a run of backslashes, the one that starts the cut-off escape
    [InlineData("\"a\\u", "unterminated string or escape sequence (line 1, column 3)")] // in a quoted key
    [InlineData("version = 1\nfile = \"a\\u", "unterminated string or escape sequence (line 2, column 10)")]
    [InlineData("version = 1\r\nfile = \"a\\u1", "unterminated string or escape sequence (line 2, column 10)")]
    [InlineData("version = 1\rfile = \"a\\u", "unterminated string or escape sequence (line 1, column 22)")] // a lone CR is not a line break
    [InlineData("\tfile = \"a\\u", "unterminated string or escape sequence (line 1, column 11)")]
    [InlineData("file = \"\U0001F600\\u", "unterminated string or escape sequence (line 1, column 10)")] // a surrogate pair is one column, as the parser counts
    public void An_escape_sequence_cut_off_by_the_end_of_the_input_is_a_refusal_not_a_crash(string toml, string message)
    {
        // Tomlyn reads the digits of a "\u" or "\U" escape — or the character after a backslash — without
        // checking that the text still has them, and throws instead of reporting a diagnostic. The refusal
        // names the backslash's position, counted as the parser counts its own.
        Assert.Equal("<manual>: " + message, Refused(toml).Message);
    }

    [Fact]
    public void A_document_nested_deeper_than_the_parser_takes_is_a_refusal_not_a_crash()
    {
        // The parser throws at its nesting limit (64 levels) instead of reporting a diagnostic. The refusal
        // quotes the first sentence of its message — the rest advises the program and names the library's
        // options — and carries no position, because the exception names none.
        var deep = "x = " + new string('[', 64) + new string(']', 64) + "\n";
        Assert.Equal("<manual>: The maximum depth of 64 has been exceeded.", Refused(deep).Message);
        // One level less is simply a document with an unknown key.
        var shallow = "x = " + new string('[', 63) + new string(']', 63) + "\n";
        Assert.Equal("<manual>: unknown keys: \"x\"", Refused(shallow).Message);
    }

    [Fact]
    public void A_deeply_dotted_key_is_refused_with_the_cause_and_where_the_reader_stopped()
    {
        // A key or header with more than 64 segments passes the parser and makes the reader throw. The
        // reader wraps that exception in a message naming its converter and its target type ("Exception
        // while trying to convert TOML value to type '…' using converter '…'. Reason: …"); the refusal
        // quotes the reason, and the position of the 64th segment.
        var key = string.Join(".", Enumerable.Repeat("a", 65));
        var header = "[" + string.Join(".", Enumerable.Repeat("a", 64)) + "]";
        Assert.Equal("<manual>: The maximum depth of 64 has been exceeded. (line 1, column 127)", Refused(key + " = 1\n").Message);
        Assert.Equal("<manual>: The maximum depth of 64 has been exceeded. (line 1, column 128)", Refused(header + "\n").Message);
        Assert.Equal("<manual>: The maximum depth of 64 has been exceeded. (line 2, column 128)", Refused("version = 1\n" + header + "\n").Message);
    }

    [Fact]
    public void Positions_in_a_message_are_all_counted_from_one()
    {
        // The parser quotes the earlier definition's position inside its own message ("at (1,11)"), and the
        // refusal appends the later one. Both are counted from one, as an editor counts: the first `index`
        // starts at column 11 of line 1 and the second at column 24; the two `table` keys open lines 2 and 3.
        Assert.Equal("<manual>: The key `files.index` is already defined at (1,11) with `index = \"a\"` and cannot be redefined (line 1, column 24)",
            Refused("files = { index = \"a\", index = \"b\" }\n").Message);
        Assert.Equal("<manual>: The key `dirs.table` is already defined at (2,1) with `table = \"A\"` and cannot be redefined (line 3, column 1)",
            Refused("[dirs]\ntable = \"A\"\ntable = \"B\"\n").Message);
    }

    [Fact]
    public void A_refusal_shows_neither_the_librarys_types_nor_its_own_position_format()
    {
        string[] documents =
        [
            "x = " + new string('[', 64) + new string(']', 64) + "\n",
            string.Join(".", Enumerable.Repeat("a", 65)) + " = 1\n",
            "file = \"a\\u",
            "file = \"a\\",
            "this is not toml = = =",
            "file = \"a\"\nfile = \"b\"\n",
        ];
        foreach (var document in documents)
        {
            var message = Refused(document).Message;
            Assert.DoesNotContain("Toml", message, StringComparison.Ordinal);
            Assert.DoesNotContain("Reason:", message, StringComparison.Ordinal);
            Assert.DoesNotContain(" : error : ", message, StringComparison.Ordinal);
            Assert.DoesNotContain('\n', message);
        }
    }

    [Fact]
    public void A_byte_order_mark_in_the_text_is_accepted() =>
        // The parser reads it; the file readers strip one before that anyway.
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml("\uFEFFversion = 1", Manual));

    [Theory]
    [InlineData("file = \"a\"\nfile = \"b\"\n")]
    [InlineData("[dirs]\ntable = \"A\"\ntable = \"B\"\n")]
    [InlineData("[dirs]\ntable = \"A\"\n\n[dirs]\nview = \"B\"\n")]
    [InlineData("dirs = 1\nversion = 1\n[dirs]\ntable = \"T\"\n")]
    [InlineData("files = { index = \"a\", index = \"b\" }\n")]
    [InlineData("files = { index = \"a\", index.b = 1 }\n")]
    [InlineData("files = { a = { b = 1 }, a.c = 2 }\n")]
    [InlineData("dirs = { table = \"X\" }\ndirs.view = \"Y\"\n")]
    [InlineData("x = [1]\n[[x]]\n")]
    [InlineData("x = [1]\n[x]\n")]
    [InlineData("[a]\nb.c = 1\n[a.b]\nd = 2\n")]
    [InlineData("a.b = 1\n[a.b]\nc = 2\n")]
    [InlineData("[a]\nb = 1\n[a.b]\n")]
    [InlineData("version = 1\n[version]\n")]
    [InlineData("dirs.table = \"A\"\ndirs.view = \"B\"\ndirs.table = \"C\"\n")]
    [InlineData("x = [{a = 1, a = 2}]\n")]
    [InlineData("x = 1\ny = [{a = 1}]\n[x]\n")]
    // A header over a root key, whatever else follows it.
    [InlineData("version = 1\nbase = \"plain\"\n[version]\nx = 1\n")]
    [InlineData("file = \"{name}.sql\"\nbase = \"plain\"\n[file]\nx = 1\n")]
    public void A_redefined_key_is_refused(string toml) =>
        Assert.Matches(
            @"^<manual>: The key `.+` is already defined at \(\d+,\d+\) with `.+` and cannot be redefined \(line \d+, column \d+\)$",
            Refused(toml).Message);

    [Fact]
    public void A_redefinition_names_the_key_and_where_it_was_first_defined()
    {
        Assert.Equal("<manual>: The key `file` is already defined at (1,1) with `file = \"a\"` and cannot be redefined (line 2, column 1)",
            Refused("file = \"a\"\nfile = \"b\"\n").Message);
        // A definition that spans lines is quoted on one line, its line break shown as a symbol.
        Assert.Equal("<manual>: The key `dirs` is already defined at (1,1) with `[dirs]\u2424table = \"A\"` and cannot be redefined (line 4, column 1)",
            Refused("[dirs]\ntable = \"A\"\n\n[dirs]\nview = \"B\"\n").Message);
    }

    [Fact]
    public void What_the_parser_accepts_is_not_second_guessed()
    {
        // Appending to an array of tables and opening a sub-table of its last element are legal...
        Assert.Equal("<manual>: unknown keys: \"x\"", Refused("[[x]]\na = 1\n[[x]]\na = 2\n[x.b]\nc = 1\n").Message);
        // ...and so is opening an implicitly created super-table with a header, once.
        Assert.Equal("<manual>: unknown keys: \"a\"", Refused("a.b.c = 1\nversion = 1\n[a.b.d]\ne = 2\n").Message);
        Assert.Equal("<manual>: unknown keys: \"a\"", Refused("[a.b]\nc = 1\n[a.d]\ne = 2\n").Message);
    }

    [Theory]
    [InlineData("[files]\nextra = 5\ne = 7\n[files.extra]\n", "[files]: unknown category \"extra\"; known: " + KnownCategories)]
    [InlineData("[files]\nextra = 5\ne = 7\n[[files.extra]]\n", "[files]: unknown category \"extra\"; known: " + KnownCategories)]
    [InlineData("base = \"plain\"\n[dirs]\nrole = \"\"\ntable = \"Tables\"\nview = \"Views\"\n[dirs.role]\n", "[dirs]: role must be a string")]
    [InlineData("[files]\nindex = \"{name}.sql\"\nx = 1\n[files.index]\n", "[files]: index must be a string")]
    public void A_table_header_over_an_earlier_value_inside_a_table_is_refused_by_the_layout_rules(string toml, string message)
    {
        // The parser's duplicate check does not see a "[header]" over a key of a table when other keys
        // follow it (at the document root it does). That is accepted as it is: the header turns the value
        // into a table, and no slot of a layout takes a table — so the document is refused all the same,
        // by the layout rules.
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);
    }

    [Fact]
    public void A_backslash_that_ends_a_line_after_whitespace_is_refused()
    {
        // The line-ending backslash of a multi-line string has to be the last character of its line.
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.FromToml("file = \"\"\"{name}\\ \n.sql\"\"\"\n", Manual));
        Assert.Equal("<manual>: Invalid escape `\\`. It must skip at least one line. (line 1, column 18)", ex.Message);
    }

    [Fact]
    public void A_backslash_newline_inside_a_single_line_string_joins_the_lines()
    {
        var layout = LayoutLoader.FromToml("file = \"{name}\\\n.sql\"\n", Manual);
        Assert.Equal("{name}.sql", layout.FileTemplate);
        Assert.Equal("07_TABLES/X.sql", layout.PathFor(CategoryKey.Table, "X"));
    }

    // ---- Load: a preset name or a TOML file ----

    [Fact]
    public void Load_accepts_a_preset_name() => AssertLayoutEquals(Layout.Preset("flat"), LayoutLoader.Load("flat"));

    [Fact]
    public void Load_refuses_what_is_neither_a_preset_nor_a_file()
    {
        using var dir = new TempDirectory();
        Assert.Equal("layout \"does-not-exist\" is neither a preset (numbered, plain, flat) nor an existing file",
            Assert.Throws<LayoutException>(() => LayoutLoader.Load("does-not-exist")).Message);
        Assert.Equal("layout \"\" is neither a preset (numbered, plain, flat) nor an existing file",
            Assert.Throws<LayoutException>(() => LayoutLoader.Load("")).Message);
        Assert.Equal($"layout \"{dir.Path}\" is neither a preset (numbered, plain, flat) nor an existing file",
            Assert.Throws<LayoutException>(() => LayoutLoader.Load(dir.Path)).Message);
    }

    [Fact]
    public void Load_refusal_spells_the_spec_as_given()
    {
        // The refusal is a message, not layout TOML: the spec is spelled verbatim, no TOML
        // escaping. A backslashed spec (a Windows path, or a legal Unix file name — it need not
        // exist for the refusal) must read with single separators.
        Assert.Equal("layout \"no\\such.toml\" is neither a preset (numbered, plain, flat) nor an existing file",
            Assert.Throws<LayoutException>(() => LayoutLoader.Load("no\\such.toml")).Message);
    }

    [Fact]
    public void Load_reads_a_toml_file()
    {
        using var dir = new TempDirectory();
        var file = dir.Write("lay.toml", "base = \"plain\"\n[dirs]\ntable = \"T\"\n");
        Assert.Equal("T/X.sql", LayoutLoader.Load(file).PathFor(CategoryKey.Table, "X"));
    }

    [Fact]
    public void Load_names_the_file_in_its_messages()
    {
        using var dir = new TempDirectory();
        var broken = dir.Write("broken.toml", "this is not toml = = =");
        Assert.StartsWith(broken + ": ", Assert.Throws<LayoutException>(() => LayoutLoader.Load(broken)).Message);
        var unknown = dir.Write("unknown.toml", "foo = 1");
        Assert.Equal(unknown + ": unknown keys: \"foo\"", Assert.Throws<LayoutException>(() => LayoutLoader.Load(unknown)).Message);
    }

    [Fact]
    public void Load_refuses_a_file_that_is_not_utf8()
    {
        using var dir = new TempDirectory();
        var file = Path.Combine(dir.Path, "latin1.toml");
        File.WriteAllBytes(file, [.. Encoding.UTF8.GetBytes("base = \"flat\" # "), 0xE9]);
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.Load(file));
        Assert.StartsWith(file + ": ", ex.Message);
    }

    // ---- LoadManifest: the layout recorded in a tree ----

    [Fact]
    public void LoadManifest_returns_null_without_a_manifest()
    {
        using var dir = new TempDirectory();
        Assert.Null(LayoutLoader.LoadManifest(Path.Combine(dir.Path, "no-such-tree")));
        Assert.Null(LayoutLoader.LoadManifest(dir.Path));
        Directory.CreateDirectory(Path.Combine(dir.Path, Layout.ManifestName)); // a directory of that name is not a manifest
        Assert.Null(LayoutLoader.LoadManifest(dir.Path));
    }

    [Fact]
    public void LoadManifest_reads_the_tree_manifest()
    {
        using var dir = new TempDirectory();
        dir.Write(Layout.ManifestName, "base = \"flat\"\n");
        AssertLayoutEquals(Layout.Preset("flat"), LayoutLoader.LoadManifest(dir.Path));
    }

    [Fact]
    public void LoadManifest_refuses_a_manifest_from_a_newer_manifest()
    {
        using var dir = new TempDirectory();
        dir.Write(Layout.ManifestName, "version = 2\n");
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.LoadManifest(dir.Path));
        Assert.Equal(Path.Combine(dir.Path, Layout.ManifestName) + ": layout version must be the integer 1, not 2", ex.Message);
    }

    // ---- line endings: a file is read with CR, LF and CRLF each ending a line ----

    // Every row is the same layout — base flat, tables in "X" — written with a different line-ending
    // convention.
    public static TheoryData<string> CrLineEndings => new()
    {
        "base = \"flat\"\r[dirs]\rtable = \"X\"\r",                         // CR-only line endings
        "\uFEFFbase = \"flat\"\r[dirs]\rtable = \"X\"\r",                  // ...with a byte-order mark
        "base = \"flat\" # a comment\r[dirs]\ntable = \"X\"\n",            // a lone CR ends the comment
        "base = \"flat\"\r\n[dirs]\r\ntable = \"X\"\r\n\r",                // a trailing CR after CRLF
        "base = \"flat\"\n[dirs]\ntable = \"X\"\n\r",                      // a trailing CR after LF
        "base = \"flat\"\r\n[dirs]\rtable = \"X\"\n",                      // mixed
        "base = \"flat\"\r\r\n[dirs]\r\r\ntable = \"X\"\r\r\n",            // a CR before each CRLF: a blank line
    };

    [Theory]
    [MemberData(nameof(CrLineEndings))]
    public void Load_reads_CR_CRLF_and_mixed_line_endings(string text)
    {
        // The line endings of a file are translated as it is read: "\r\n" and a lone "\r" both arrive
        // as "\n". Handed to the parser raw, a lone "\r" is refused ("Invalid \r not followed by \n").
        // The other file tests write LF only.
        using var dir = new TempDirectory();
        var file = dir.Write("lay.toml", text);
        AssertLayoutEquals(LayoutLoader.FromToml("base = \"flat\"\n[dirs]\ntable = \"X\"\n", Manual), LayoutLoader.Load(file));
    }

    [Theory]
    [MemberData(nameof(CrLineEndings))]
    public void LoadManifest_reads_CR_CRLF_and_mixed_line_endings(string text)
    {
        // The manifest is read the same way.
        using var dir = new TempDirectory();
        dir.Write(Layout.ManifestName, text);
        AssertLayoutEquals(LayoutLoader.FromToml("base = \"flat\"\n[dirs]\ntable = \"X\"\n", Manual), LayoutLoader.LoadManifest(dir.Path));
    }

    [Fact]
    public void Newlines_are_translated_inside_strings_too()
    {
        // A newline right after the opening delimiter is the one TOML trims; unread, it is a lone CR.
        const string text = "file = \"\"\"\r{name}.sql\"\"\"\rbase = \"flat\"\r";
        using var dir = new TempDirectory();
        var file = dir.Write("lay.toml", text);
        dir.Write(Layout.ManifestName, text);
        Assert.Equal("{name}.sql", LayoutLoader.Load(file).FileTemplate);
        Assert.Equal("{name}.sql", LayoutLoader.LoadManifest(dir.Path)!.FileTemplate);
    }

    [Fact]
    public void FromToml_refuses_a_lone_CR_in_the_text_it_is_given()
    {
        // The translation belongs to the file readers: handed a lone CR itself, the parser refuses it.
        Assert.Equal("<manual>: Invalid \\r not followed by \\n (line 1, column 14)", Refused("base = \"flat\"\r[dirs]\r").Message);
    }

    // ---- helpers ----

    static LayoutException Refused(string toml, string source = Manual)
    {
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.FromToml(toml, source));
        Assert.StartsWith(source + ": ", ex.Message);
        return ex;
    }

    // The member-wise checks come first for the readable failure they give. Then the real thing: `==` on
    // layouts is structural, so Assert.Equal sees the dictionary contents — and every layout this suite
    // loads is checked against that comparison here too.
    static void AssertLayoutEquals(Layout expected, Layout? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.FileTemplate, actual.FileTemplate);
        Assert.Equal(expected.DatabaseFile, actual.DatabaseFile);
        Assert.Equal(Sorted(expected.Dirs), Sorted(actual.Dirs));
        Assert.Equal(Sorted(expected.FileOverrides), Sorted(actual.FileOverrides));
        Assert.Equal(expected, actual);
        Assert.Equal(expected.GetHashCode(), actual.GetHashCode());
    }

    static KeyValuePair<CategoryKey, string>[]? Sorted(IReadOnlyDictionary<CategoryKey, string>? table) =>
        table?.OrderBy(kv => kv.Key).ToArray();
}
