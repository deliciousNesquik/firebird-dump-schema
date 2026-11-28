using System.Text;

namespace FbDump.Tests;

/// <summary>
/// Port parity of layout loading — <c>fb_dump/layout.py</c> <c>load</c>, <c>load_manifest</c>,
/// <c>from_dict</c> and their helpers: a layout is data (a preset name or a TOML document), and every
/// refusal is a <see cref="LayoutException"/>. Expected values were traced against layout.py and
/// verified with the Python oracle; the rules that look like mistakes are pinned on purpose.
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

    // ---- the brief's step 1: a valid document, then one refusal per rule ----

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
    [InlineData("version = 2", "layout version 2 is not supported by this fb-dump (expected 1)")]
    [InlineData("base = \"nope\"", "unknown base preset 'nope'; choose from numbered, plain, flat")]
    [InlineData("dirs.table = \"../x\"", "dirs.table: directory must be relative to the tree")]
    [InlineData("dirs.table = \"/abs\"", "dirs.table: directory must be relative to the tree")]
    [InlineData("file = \"{email}.sql\"", "file: template must contain {name}")]
    [InlineData("foo = 1", "unknown keys: foo")]
    public void Refusals_named_in_the_brief(string toml, string message) =>
        Assert.Contains(message, Refused(toml).Message);

    [Fact]
    public void The_source_names_the_document_in_every_message()
    {
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.FromToml("version = 2", "lay.toml"));
        Assert.Equal("lay.toml: layout version 2 is not supported by this fb-dump (expected 1)", ex.Message);
    }

    // ---- ports of the Python suite: tests/test_layout.py ----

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
    [InlineData("[dirs]\ntables = \"X\"", "[dirs]: unknown category 'tables'; known: " + KnownCategories)]
    [InlineData("[dirz]", "unknown keys: dirz")]
    [InlineData("file = \"{type}.sql\"", "file: template must contain {name}")]
    [InlineData("file = \"{name}.{owner}.sql\"", "file: unknown placeholders owner; allowed: {name}, {type}")]
    [InlineData("file = \"sub/{name}.sql\"", "file: template must not contain path separators (use [dirs])")]
    [InlineData("base = \"nope\"", "unknown base preset 'nope'")]
    [InlineData("database = \"dir/DB.sql\"", "database must be a plain file name without : * ? \" < > |")]
    [InlineData("database = \"\"", "database must be a plain file name")]
    [InlineData("dirs = \"not a table\"", "<manual>: [dirs] must be a table")]
    [InlineData("[dirs]\ntable = 5", "[dirs]: table must be a string")]
    public void Invalid_layouts_raise(string toml, string message) =>
        Assert.Contains(message, Refused(toml).Message);

    [Fact]
    public void Unicode_layout_loads_with_every_category_present()
    {
        // test_layout.py::test_toml_round_trip_with_unicode (the loading half; the manifest round trip is
        // LayoutManifestTests.A_written_manifest_loads_back_as_the_same_layout_and_the_same_text)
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
        // test_layout.py::test_layout_equality_is_structural: from_dict({}, "t") == preset("numbered").
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml("", Manual));
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml("# only a comment\n", Manual));
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml("base = \"numbered\"\nversion = 1\n", Manual));
    }

    // ---- ports of the Python suite: tests/test_review_fixes.py ----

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
        // test_review_fixes.py::test_layout_file_with_bom_loads: files are read as utf-8-sig.
        using var dir = new TempDir();
        var file = dir.Write("lay.toml", "\uFEFFbase = \"flat\"\n");
        AssertLayoutEquals(Layout.Preset("flat"), LayoutLoader.Load(file));

        dir.Write(Layout.ManifestName, "\uFEFFbase = \"plain\"\n");
        AssertLayoutEquals(Layout.Preset("plain"), LayoutLoader.LoadManifest(dir.Path));
    }

    // ---- ports of the Python suite: tests/test_units.py and test_expertise_fixes.py ----

    [Fact]
    public void Manifest_with_broken_toml_is_refused()
    {
        using var dir = new TempDir();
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
        Assert.Contains("file: expected '}' before end of string", Refused("file = \"{name\"").Message);
        Assert.Contains("dirs.table: directory must be relative", Refused("[dirs]\ntable = \"C:\\\\x\"").Message);
    }

    [Fact]
    public void Base_plain_with_version_2_is_refused_mentioning_the_version()
    {
        // test_expertise_fixes.py:238-241
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.FromToml("base = \"plain\"\nversion = 2\n", Manual));
        Assert.Contains("version", ex.Message);
    }

    // ---- version ----

    [Theory]
    // layout.py:190 is `version != LAYOUT_VERSION`, and in Python 1 == 1.0 == True: the float and the
    // boolean pass exactly like the integer does.
    [InlineData("version = 1")]
    [InlineData("version = 1.0")]
    [InlineData("version = true")]
    public void Accepted_versions(string toml) =>
        AssertLayoutEquals(Layout.Preset("numbered"), LayoutLoader.FromToml(toml, Manual));

    [Theory]
    [InlineData("version = 0", "layout version 0 is not supported")]
    [InlineData("version = 1.5", "layout version 1.5 is not supported")]
    [InlineData("version = false", "layout version False is not supported")]
    [InlineData("version = \"1\"", "layout version '1' is not supported")]
    [InlineData("version = [1]", "layout version [1] is not supported")]
    public void Refused_versions(string toml, string message) =>
        Assert.Contains(message, Refused(toml).Message);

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
    // An empty base is not "no preset": only a Python None means that (layout.py:195), and TOML has no null.
    [InlineData("base = \"\"", "unknown base preset ''")]
    [InlineData("base = \"Flat\"", "unknown base preset 'Flat'")]
    [InlineData("base = 1", "unknown base preset 1")]
    [InlineData("base = true", "unknown base preset True")]
    [InlineData("base = 1.5", "unknown base preset 1.5")]
    // Python cannot even look an unhashable base up (TypeError, a crash); the port refuses it like any other.
    [InlineData("base = [\"plain\"]", "unknown base preset ['plain']")]
    [InlineData("base = { name = \"plain\" }", "unknown base preset {'name': 'plain'}")]
    public void Unknown_base_preset_is_refused(string toml, string message) =>
        Assert.Contains(message, Refused(toml).Message);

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
    [InlineData("CON", "CON")]            // reserved device names are safe_component's business, not a directory's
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
        Assert.Equal("<manual>: [dirs]: unknown category '" + key + "'; known: " + KnownCategories,
            Refused($"[dirs]\n\"{key}\" = \"X\"\n").Message);

    [Fact]
    public void Every_syntax_for_a_table_works_the_same()
    {
        // A dotted key, a header and an inline table all produce the same [dirs] table.
        const string message = "<manual>: [dirs]: unknown category 'tables'; known: " + KnownCategories;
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
    // Doubled braces are literal braces (str.format), before and after a field:
    [InlineData("{name}{{x}}.sql", "{name}{{x}}.sql", "07_TABLES/X{x}.sql")]
    [InlineData("{name}}}.sql", "{name}}}.sql", "07_TABLES/X}.sql")]
    [InlineData("{{{name}}}.sql", "{{{name}}}.sql", "07_TABLES/{X}.sql")]
    // An empty format spec is falsy for layout.py:260 (`if spec or conversion`), so {name:} passes.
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
        // str.format treats "{name:}" as "{name}", and layout.py:260 lets it through (`if spec or
        // conversion`) — so PathFor must fill it instead of leaving the braces in a file name.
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
    [InlineData("file = \"{name!r}.sql\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name:>10}.sql\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"{name:>{type}}\"", "file: placeholders take no format spec or conversion ({name} only)")]
    [InlineData("file = \"sub/{name}.sql\"", "file: template must not contain path separators (use [dirs])")]
    [InlineData("file = \"a\\\\{name}.sql\"", "file: template must not contain path separators (use [dirs])")]
    [InlineData("file = \"C:{name}.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    [InlineData("file = \"{name}?.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    [InlineData("file = \"{name}\\u0001.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    [InlineData("file = \"{name}\\t.sql\"", "file: template must not contain : * ? \" < > | or control characters")]
    [InlineData("file = \"{name\"", "file: expected '}' before end of string")]
    [InlineData("file = \"{name.sql\"", "file: expected '}' before end of string")]
    [InlineData("file = \"{\"", "file: Single '{' encountered in format string")]
    [InlineData("file = \"{name}{\"", "file: Single '{' encountered in format string")]
    [InlineData("file = \"{name}}.sql\"", "file: Single '}' encountered in format string")]
    [InlineData("file = \"{ {name} }\"", "file: unexpected '{' in field name")]
    [InlineData("file = \"{na{me}\"", "file: unexpected '{' in field name")]
    [InlineData("file = \"{name!\"", "file: end of string while looking for conversion specifier")]
    [InlineData("file = \"{name!xyz}\"", "file: expected ':' after conversion specifier")]
    [InlineData("file = \"{name:>5\"", "file: unmatched '{' in format spec")]
    [InlineData("file = \"{name:{x}\"", "file: unmatched '{' in format spec")]
    public void Refused_templates(string toml, string message) =>
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);

    [Fact]
    public void Files_overrides_take_the_same_rules_as_dirs_and_file()
    {
        var layout = LayoutLoader.FromToml("[files]\nindex = \"{name}.index.sql\"\n", Manual);
        Assert.Equal("08_INDICES/IX.index.sql", layout.PathFor(CategoryKey.Index, "IX"));
        Assert.Equal("07_TABLES/X.sql", layout.PathFor(CategoryKey.Table, "X"));

        Assert.Equal("<manual>: [files] must be a table", Refused("files = \"{name}.sql\"\n").Message);
        Assert.Equal("<manual>: [files]: unknown category 'indices'; known: " + KnownCategories,
            Refused("[files]\nindices = \"{name}.sql\"\n").Message);
        Assert.Equal("<manual>: [files]: index must be a string", Refused("[files]\nindex = 5\n").Message);
        Assert.Equal("<manual>: files.index: template must contain {name}", Refused("[files]\nindex = \"{type}.sql\"\n").Message);
    }

    [Fact]
    public void File_is_checked_before_the_per_category_templates()
    {
        // layout.py:216-218: _check_template(file) runs before the loop over files.
        Assert.Equal("<manual>: file: template must contain {name}", Refused("file = \"a\"\n[files]\ntable = \"b\"\n").Message);
    }

    [Fact]
    public void Files_overrides_keep_document_order()
    {
        // layout.py:144 writes [files] back in dict order, which for a loaded layout is the document
        // order — the manifest writes it back in that order (LayoutManifestTests).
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
    [InlineData("[dirz]", "unknown keys: dirz")]
    [InlineData("foo = 1", "unknown keys: foo")]
    [InlineData("extra = 1\n[files]\nindex = \"{name}.sql\"\n", "unknown keys: extra")]
    [InlineData("foo = 1\nbar = 2\nBaz = 3", "unknown keys: Baz, bar, foo")]
    [InlineData("foo.bar = 1", "unknown keys: foo")]
    public void Unknown_top_level_keys_are_refused(string toml, string message) =>
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);

    // ---- TOML syntax: a document that does not parse is a refusal with a position ----

    [Theory]
    [InlineData("this is not toml = = =")]
    [InlineData("version = 1\nfoo = \n")]
    [InlineData("file = \"abc\n")]
    // An escape sequence cut off by the end of the input: Tomlyn's syntax parser throws on these
    // instead of reporting a diagnostic (found by differential fuzzing against tomllib).
    [InlineData("file = \"a\\")]
    [InlineData("file = \"a\\u")]
    [InlineData("file = \"a\\U00")]
    [InlineData("file = \"\\uD800\"")]
    // tomllib refuses these; Tomlyn's own checks do not — TomlDocument does, with tomllib's words.
    [InlineData("file = \"a\"\nfile = \"b\"\n")]
    [InlineData("[dirs]\ntable = \"A\"\ntable = \"B\"\n")]
    [InlineData("[dirs]\ntable = \"A\"\n\n[dirs]\nview = \"B\"\n")]
    // tomllib.loads refuses a byte-order mark; only the file readers strip one (utf-8-sig).
    [InlineData("\uFEFFversion = 1")]
    public void Malformed_toml_is_refused_with_a_position(string toml) =>
        Assert.Matches(@"^<manual>: .+ \(at (line \d+, column \d+|end of document)\)$", Refused(toml).Message);

    [Fact]
    public void An_escape_cut_off_by_the_end_of_the_input_is_refused_as_an_unterminated_string()
    {
        // tomllib's wording, for the input Tomlyn's syntax parser throws on instead of diagnosing.
        Assert.Equal("<manual>: Unterminated string (at end of document)", Refused("file = \"a\\u").Message);
        Assert.Equal("<manual>: Unterminated string (at end of document)", Refused("file = \"a\\U00").Message);
    }

    // ---- redefined keys: tomllib's rules, wording and positions ----

    [Theory]
    [InlineData("file = \"a\"\nfile = \"b\"\n", "Cannot overwrite a value (at line 2, column 11)")]
    [InlineData("[dirs]\ntable = \"A\"\ntable = \"B\"\n", "Cannot overwrite a value (at line 3, column 12)")]
    [InlineData("[dirs]\ntable = \"A\"\n\n[dirs]\nview = \"B\"\n", "Cannot declare ('dirs',) twice (at line 4, column 6)")]
    // A header over a key that is not the last entry of its table. Tomlyn 2.11's own semantic
    // check lets these through; the layout rules caught them only because a string slot became a table.
    [InlineData("[files]\nextra = 5\ne = 7\n[files.extra]\n", "Cannot overwrite a value (at line 4, column 13)")]
    [InlineData("[files]\nextra = 5\ne = 7\n[[files.extra]]\n", "Cannot overwrite a value (at line 4, column 14)")]
    [InlineData("[files]\nextra = 5\ne = 7\n[files.extra.deeper]\nx = 1\n", "Cannot overwrite a value (at line 4, column 20)")]
    [InlineData("dirs = 1\nversion = 1\n[dirs]\ntable = \"T\"\n", "Cannot overwrite a value (at line 3, column 6)")]
    [InlineData("base = \"plain\"\n[dirs]\nrole = \"\"\ntable = \"Tables\"\nview = \"Views\"\n[dirs.role]\n", "Cannot overwrite a value (at line 6, column 11)")]
    [InlineData("files = { index = \"a\", index = \"b\" }\n", "Duplicate inline table key 'index' (at line 1, column 35)")]
    [InlineData("files = { index = \"a\", index.b = 1 }\n", "Cannot overwrite a value (at line 1, column 35)")]
    [InlineData("files = { a = { b = 1 }, a.c = 2 }\n", "Cannot mutate immutable namespace ('a', 'c') (at line 1, column 33)")]
    [InlineData("dirs = { table = \"X\" }\ndirs.view = \"Y\"\n", "Cannot mutate immutable namespace ('dirs',) (at line 2, column 16)")]
    [InlineData("x = [1]\n[[x]]\n", "Cannot mutate immutable namespace ('x',) (at line 2, column 4)")]
    [InlineData("x = [1]\n[x]\n", "Cannot declare ('x',) twice (at line 2, column 3)")]
    [InlineData("[a]\nb.c = 1\n[a.b]\nd = 2\n", "Cannot declare ('a', 'b') twice (at line 3, column 5)")]
    [InlineData("a.b = 1\n[a.b]\nc = 2\n", "Cannot overwrite a value (at line 2, column 5)")]
    [InlineData("[a]\nb = 1\n[a.b]\n", "Cannot overwrite a value (at line 3, column 5)")]
    [InlineData("version = 1\n[version]\n", "Cannot overwrite a value (at line 2, column 9)")]
    [InlineData("[files]\nindex = \"{name}.sql\"\nx = 1\n[files.index]\n", "Cannot overwrite a value (at line 4, column 13)")]
    [InlineData("dirs.table = \"A\"\ndirs.view = \"B\"\ndirs.table = \"C\"\n", "Cannot overwrite a value (at line 3, column 17)")]
    [InlineData("x = [{a = 1, a = 2}]\n", "Duplicate inline table key 'a' (at line 1, column 19)")]
    [InlineData("x = 1\ny = [{a = 1}]\n[x]\n", "Cannot overwrite a value (at line 3, column 3)")]
    public void Redefined_keys_are_refused_with_tomllibs_words(string toml, string message) =>
        Assert.Equal(Manual + ": " + message, Refused(toml).Message);

    [Fact]
    public void What_tomllib_accepts_is_not_mistaken_for_a_redefinition()
    {
        // Appending to an array of tables and opening a sub-table of its last element are legal.
        Assert.Equal("<manual>: unknown keys: x", Refused("[[x]]\na = 1\n[[x]]\na = 2\n[x.b]\nc = 1\n").Message);
        // Implicitly created super-tables may be opened by a header, once.
        Assert.Equal("<manual>: unknown keys: a", Refused("a.b.c = 1\nversion = 1\n[a.b.d]\ne = 2\n").Message);
        Assert.Equal("<manual>: unknown keys: a", Refused("[a.b]\nc = 1\n[a.d]\ne = 2\n").Message);
    }

    // ---- known divergences from tomllib (labelled on the controller's ruling) ----
    // The port reads a superset of what fb-dump 1.x read — EXCEPT for the two forms pinned below, one in
    // each direction. FbDump.csproj and TomlDocument.cs point here. If either test starts failing, the
    // divergence has moved: update this list and those comments together.

    [Fact]
    public void Known_divergence_line_ending_backslash_after_whitespace_is_refused()
    {
        // TOML trims a line-ending backslash "along with all whitespace" up to the next non-whitespace
        // character, so tomllib loads this as "{name}.sql". Tomlyn 2.11 wants the backslash to be the
        // last character before the newline and refuses it. Layout files effectively never contain
        // multi-line strings and the failure is a clean refusal, so this is left as it is.
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.FromToml("file = \"\"\"{name}\\ \n.sql\"\"\"\n", Manual));
        Assert.StartsWith("<manual>: Invalid escape `\\`. It must skip at least one line.", ex.Message);
    }

    [Fact]
    public void Known_divergence_backslash_newline_in_a_single_line_string_is_accepted()
    {
        // The other way round: the line-ending backslash belongs to multi-line strings, and tomllib
        // refuses it in a single-line basic string ("Unescaped '\' in a string"). Tomlyn 2.11 reads it
        // as the multi-line form, so the port accepts a document fb-dump 1.x refused — and builds the
        // layout 1.x built from the equivalent multi-line string.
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
        using var dir = new TempDir();
        Assert.Equal("layout 'does-not-exist' is neither a preset (numbered, plain, flat) nor an existing file",
            Assert.Throws<LayoutException>(() => LayoutLoader.Load("does-not-exist")).Message);
        Assert.Equal("layout '' is neither a preset (numbered, plain, flat) nor an existing file",
            Assert.Throws<LayoutException>(() => LayoutLoader.Load("")).Message);
        Assert.Equal($"layout '{dir.Path}' is neither a preset (numbered, plain, flat) nor an existing file",
            Assert.Throws<LayoutException>(() => LayoutLoader.Load(dir.Path)).Message);
    }

    [Fact]
    public void Load_reads_a_toml_file()
    {
        using var dir = new TempDir();
        var file = dir.Write("lay.toml", "base = \"plain\"\n[dirs]\ntable = \"T\"\n");
        Assert.Equal("T/X.sql", LayoutLoader.Load(file).PathFor(CategoryKey.Table, "X"));
    }

    [Fact]
    public void Load_names_the_file_in_its_messages()
    {
        using var dir = new TempDir();
        var broken = dir.Write("broken.toml", "this is not toml = = =");
        Assert.StartsWith(broken + ": ", Assert.Throws<LayoutException>(() => LayoutLoader.Load(broken)).Message);
        var unknown = dir.Write("unknown.toml", "foo = 1");
        Assert.Equal(unknown + ": unknown keys: foo", Assert.Throws<LayoutException>(() => LayoutLoader.Load(unknown)).Message);
    }

    [Fact]
    public void Load_refuses_a_file_that_is_not_utf8()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "latin1.toml");
        File.WriteAllBytes(file, [.. Encoding.UTF8.GetBytes("base = \"flat\" # "), 0xE9]);
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.Load(file));
        Assert.StartsWith(file + ": ", ex.Message);
    }

    // ---- LoadManifest: the layout recorded in a tree ----

    [Fact]
    public void LoadManifest_returns_null_without_a_manifest()
    {
        using var dir = new TempDir();
        Assert.Null(LayoutLoader.LoadManifest(Path.Combine(dir.Path, "no-such-tree")));
        Assert.Null(LayoutLoader.LoadManifest(dir.Path));
        Directory.CreateDirectory(Path.Combine(dir.Path, Layout.ManifestName)); // a directory of that name is not a manifest
        Assert.Null(LayoutLoader.LoadManifest(dir.Path));
    }

    [Fact]
    public void LoadManifest_reads_the_tree_manifest()
    {
        using var dir = new TempDir();
        dir.Write(Layout.ManifestName, "base = \"flat\"\n");
        AssertLayoutEquals(Layout.Preset("flat"), LayoutLoader.LoadManifest(dir.Path));
    }

    [Fact]
    public void LoadManifest_refuses_a_manifest_from_a_newer_fb_dump()
    {
        using var dir = new TempDir();
        dir.Write(Layout.ManifestName, "version = 2\n");
        var ex = Assert.Throws<LayoutException>(() => LayoutLoader.LoadManifest(dir.Path));
        Assert.Equal(Path.Combine(dir.Path, Layout.ManifestName) + ": layout version 2 is not supported by this fb-dump (expected 1)", ex.Message);
    }

    // ---- universal newlines: layout.py reads its files in text mode, where CR ends a line too ----

    // Every row is the same layout — base flat, tables in "X" — written with a different line-ending
    // convention. Each was checked against layout.load() on the real file.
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
    public void Load_reads_CR_line_endings_like_pythons_text_mode(string text)
    {
        // layout.py:167 reads the file with Path.read_text(): in text mode "\r\n" and a lone "\r" both
        // arrive as "\n". Handing the raw bytes to the parser makes Tomlyn refuse ("Invalid \r not
        // followed by \n") a file fb-dump 1.x loads. The other file tests write LF only.
        using var dir = new TempDir();
        var file = dir.Write("lay.toml", text);
        AssertLayoutEquals(LayoutLoader.FromToml("base = \"flat\"\n[dirs]\ntable = \"X\"\n", Manual), LayoutLoader.Load(file));
    }

    [Theory]
    [MemberData(nameof(CrLineEndings))]
    public void LoadManifest_reads_CR_line_endings_like_pythons_text_mode(string text)
    {
        // layout.py:179 — the manifest is read the same way.
        using var dir = new TempDir();
        dir.Write(Layout.ManifestName, text);
        AssertLayoutEquals(LayoutLoader.FromToml("base = \"flat\"\n[dirs]\ntable = \"X\"\n", Manual), LayoutLoader.LoadManifest(dir.Path));
    }

    [Fact]
    public void Newlines_are_translated_inside_strings_too()
    {
        // A newline right after the opening delimiter is the one TOML trims; unread, it is a lone CR.
        const string text = "file = \"\"\"\r{name}.sql\"\"\"\rbase = \"flat\"\r";
        using var dir = new TempDir();
        var file = dir.Write("lay.toml", text);
        dir.Write(Layout.ManifestName, text);
        Assert.Equal("{name}.sql", LayoutLoader.Load(file).FileTemplate);
        Assert.Equal("{name}.sql", LayoutLoader.LoadManifest(dir.Path)!.FileTemplate);
    }

    [Fact]
    public void FromToml_keeps_a_lone_CR_like_tomllib_loads()
    {
        // The translation belongs to the file readers only. tomllib.loads() refuses a lone CR in the
        // text it is given ("Expected newline or end of document after a statement"), and so does FromToml.
        Assert.StartsWith("<manual>: Invalid \\r not followed by \\n", Refused("base = \"flat\"\r[dirs]\r").Message);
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

    sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fb-dump-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, string text)
        {
            var file = System.IO.Path.Combine(Path, name);
            File.WriteAllText(file, text, new UTF8Encoding(false));
            return file;
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
