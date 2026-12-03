using System.Globalization;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The manifest — <c>.fb-dump.toml</c>, the file that records a tree's layout. <see cref="Layout.ToToml"/>
/// writes it and has to be deterministic; the loader reads back what it wrote and what fb-dump 1.x wrote.
/// The files under <c>tests/Fixtures</c> are manifests 1.x produced: they are read, never compared as bytes.
/// </summary>
public class LayoutManifestTests
{
    // ---- the canonical form ----

    [Fact]
    public void The_default_manifest_is_the_version_and_the_numbered_directories() =>
        Assert.Equal("""
            version = 1

            [dirs]
            role = "01_ROLES"
            collation = "02_COLLATIONS"
            external_function = "03_EXTERNAL_FUNCTIONS"
            generator = "04_GENERATORS"
            exception = "05_EXCEPTIONS"
            domain = "06_DOMAINS"
            table = "07_TABLES"
            index = "08_INDICES"
            function = "09_FUNCTIONS"
            view = "10_VIEWS"
            procedure = "11_PROCEDURES"
            package = "12_PACKAGES"
            trigger = "13_TRIGGERS"
            """ + "\n", Layout.Preset("numbered").ToToml());

    [Theory]
    [InlineData("numbered")]
    [InlineData("plain")]
    [InlineData("flat")]
    public void A_manifest_starts_with_the_version_and_lists_every_directory_under_dirs(string preset)
    {
        var layout = Layout.Preset(preset);
        var text = layout.ToToml();

        Assert.StartsWith("version = 1\n", text);
        Assert.Contains("\n\n[dirs]\n", text);
        foreach (var (key, directory) in layout.Dirs)
        {
            Assert.Contains($"\n{Layout.CategoryKeys[(int)key]} = \"{directory}\"\n", text);
        }
    }

    [Fact]
    public void Directory_values_are_written_as_they_are()
    {
        Assert.Contains("\ntable = \"07_TABLES\"\n", Layout.Preset("numbered").ToToml());
        Assert.Contains("\ntable = \"TABLES\"\n", Layout.Preset("plain").ToToml());
        Assert.Contains("\nrole = \"\"\n", Layout.Preset("flat").ToToml()); // the tree root is the empty string
    }

    [Fact]
    public void File_and_database_are_written_only_when_they_are_not_the_defaults()
    {
        var plain = Layout.Preset("plain").ToToml();
        Assert.DoesNotContain("\nfile = ", plain);
        Assert.DoesNotContain("\ndatabase = ", plain);

        // The flat preset has a template of its own; its database file is still the default one.
        Assert.StartsWith("version = 1\nfile = \"{name}.{type}.sql\"\n\n[dirs]\n", Layout.Preset("flat").ToToml());
        Assert.DoesNotContain("\ndatabase = ", Layout.Preset("flat").ToToml());

        // Version, file, database — in that order, all before the first table.
        var databaseOnly = new Layout(Layout.Preset("plain").Dirs, DatabaseFile: "БАЗА.sql");
        Assert.StartsWith("version = 1\ndatabase = \"БАЗА.sql\"\n\n[dirs]\n", databaseOnly.ToToml());
        var both = Layout.Preset("plain") with { FileTemplate = "{type}-{name}.sql", DatabaseFile = "БАЗА.sql" };
        Assert.StartsWith("version = 1\nfile = \"{type}-{name}.sql\"\ndatabase = \"БАЗА.sql\"\n\n[dirs]\n", both.ToToml());
    }

    [Fact]
    public void Overrides_appear_under_files_in_the_order_they_were_given()
    {
        var triggerFirst = LayoutLoader.FromToml("[files]\ntrigger = \"{name}.t.sql\"\nindex = \"{name}.i.sql\"\n", "<manual>");
        var indexFirst = LayoutLoader.FromToml("[files]\nindex = \"{name}.i.sql\"\ntrigger = \"{name}.t.sql\"\n", "<manual>");

        Assert.EndsWith("\n\n[files]\ntrigger = \"{name}.t.sql\"\nindex = \"{name}.i.sql\"\n", triggerFirst.ToToml());
        Assert.EndsWith("\n\n[files]\nindex = \"{name}.i.sql\"\ntrigger = \"{name}.t.sql\"\n", indexFirst.ToToml());
    }

    [Fact]
    public void Without_overrides_there_is_no_files_table()
    {
        Assert.DoesNotContain("[files]", Layout.Preset("numbered").ToToml());
        Assert.DoesNotContain("[files]", (Layout.Preset("plain") with { FileOverrides = new Dictionary<CategoryKey, string>() }).ToToml());
    }

    [Fact]
    public void Directories_are_written_in_canonical_order_whatever_the_dictionary_order()
    {
        var numbered = Layout.Preset("numbered");
        var scrambled = new Dictionary<CategoryKey, string>();
        for (var i = Layout.CategoryKeys.Length - 1; i >= 0; i--)
        {
            scrambled[(CategoryKey)i] = numbered.Dirs[(CategoryKey)i];
        }
        Assert.Equal(numbered.ToToml(), (numbered with { Dirs = scrambled }).ToToml());
    }

    // ---- determinism and text quality ----

    [Fact]
    public void The_same_layout_gives_the_same_text_every_time()
    {
        var layout = LayoutLoader.FromToml("base = \"plain\"\n[files]\nindex = \"{name}.index.sql\"\n", "<manual>");
        var first = layout.ToToml();
        Assert.Equal(first, layout.ToToml());
        Assert.Equal(first, LayoutLoader.FromToml("base = \"plain\"\n[files]\nindex = \"{name}.index.sql\"\n", "<manual>").ToToml());
    }

    [Fact]
    public void The_text_does_not_depend_on_the_culture()
    {
        // "version = 1" carries invariant digits; an integer has no culture-sensitive form, and this pins
        // that it stays that way should the version ever stop being one.
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            foreach (var preset in new[] { "numbered", "plain", "flat" })
            {
                Assert.StartsWith("version = 1\n", Layout.Preset(preset).ToToml());
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void There_is_no_carriage_return_anywhere()
    {
        // A "\r" in a value is written escaped — as the two characters backslash and r — never as a byte.
        var layouts = new[]
        {
            Layout.Preset("numbered"),
            Layout.Preset("plain"),
            Layout.Preset("flat"),
            LayoutLoader.FromToml(Fixture("layout-custom.toml"), "<fixture>"),
            new Layout(Layout.Preset("plain").Dirs, "a\rb\r\n", null, "c\rd.sql"),
        };
        foreach (var layout in layouts)
        {
            Assert.DoesNotContain('\r', layout.ToToml());
        }
    }

    [Fact]
    public void A_value_is_written_as_a_basic_string()
    {
        // The quote, the backslash, the control characters and DEL are escaped; everything else is written
        // as it is.
        var layout = new Layout(Layout.Preset("plain").Dirs, "a\"b\\c\t\r\u0001\u007f.sql", null, "БАЗА.sql");
        const string fileLine = """
            file = "a\"b\\c\t\r\u0001\u007f.sql"
            """;
        var text = layout.ToToml();
        Assert.Contains("\n" + fileLine + "\n", text);
        Assert.Contains("\ndatabase = \"БАЗА.sql\"\n", text);
    }

    [Fact]
    public void An_undefined_category_in_the_overrides_is_refused_rather_than_written()
    {
        // No loader can produce it; a hand-built record with a cast key is a programming error, not a layout.
        var layout = Layout.Preset("plain") with
        {
            FileOverrides = new Dictionary<CategoryKey, string> { [(CategoryKey)99] = "{name}.x.sql" },
        };
        Assert.Throws<InvalidOperationException>(() => layout.ToToml());
    }

    // ---- round trip: what is written loads back as the same layout ----

    public static TheoryData<string> RoundTripDocuments => new()
    {
        "",
        "base = \"flat\"\n",
        "base = \"plain\"\nfile = \"{type}-{name}.sql\"\ndatabase = \"БАЗА.sql\"\n",
        "base = \"plain\"\n\n[dirs]\ntable = \"Таблицы\"\nindex = \"Tables//Indices\"\nrole = \"\"\n\n[files]\ntable = \"{name}.таблица.sql\"\nindex = \"{name}.index.sql\"\n",
        "[files]\ntrigger = \"{name}.t.sql\"\nindex = \"{name}.i.sql\"\n",
    };

    [Theory]
    [MemberData(nameof(RoundTripDocuments))]
    public void A_written_manifest_loads_back_as_the_same_layout_and_the_same_text(string document)
    {
        var layout = LayoutLoader.FromToml(document, "<document>");
        var text = layout.ToToml();

        var reloaded = LayoutLoader.FromToml(text, "<roundtrip>");
        Assert.Equal(layout, reloaded);
        Assert.Equal(text, reloaded.ToToml());
    }

    [Fact]
    public void A_del_in_a_name_loads_back()
    {
        // Validation lets U+007F through, and a basic string may not carry it: escaped, the manifest is one
        // fb-dump can read again (1.x wrote it raw and then refused its own manifest).
        var layout = LayoutLoader.FromToml("file = \"{name}\\u007F.sql\"\ndatabase = \"D\\u007F.sql\"\n[dirs]\ntable = \"T\\u007F\"\n", "<document>");
        var text = layout.ToToml();
        Assert.Contains("\\u007f", text);
        Assert.Equal(layout, LayoutLoader.FromToml(text, "<roundtrip>"));
    }

    // ---- manifests fb-dump 1.x wrote: they must load ----

    public static TheoryData<string, string> PresetManifests => new()
    {
        { "layout-numbered.toml", "numbered" },
        { "layout-plain.toml", "plain" },
        { "layout-flat.toml", "flat" },
    };

    public static TheoryData<string> Manifests1x => new()
    {
        { "layout-numbered.toml" },
        { "layout-plain.toml" },
        { "layout-flat.toml" },
        { "layout-custom.toml" },
    };

    [Theory]
    [MemberData(nameof(PresetManifests))]
    public void A_manifest_1x_wrote_for_a_preset_loads_as_that_preset(string fixture, string preset) =>
        Assert.Equal(Layout.Preset(preset), LayoutLoader.FromToml(Fixture(fixture), fixture));

    [Fact]
    public void A_manifest_1x_wrote_for_a_custom_layout_loads_with_its_directories_and_overrides()
    {
        var layout = LayoutLoader.FromToml(Fixture("layout-custom.toml"), "layout-custom.toml");

        Assert.Equal("Tables", layout.Dirs[CategoryKey.Table]);
        Assert.Equal("Tables/Indices", layout.Dirs[CategoryKey.Index]);
        Assert.Equal("ROLES", layout.Dirs[CategoryKey.Role]); // a category the manifest does not mention keeps the base
        Assert.Equal("{name}.index.sql", Assert.Single(layout.FileOverrides!).Value);
        Assert.Equal(CategoryKey.Index, layout.FileOverrides!.Keys.Single());
        Assert.Equal("{name}.sql", layout.FileTemplate);
        Assert.Equal("DATABASE.sql", layout.DatabaseFile);
        Assert.Equal("Tables/ACCOUNT.sql", layout.PathFor(CategoryKey.Table, "ACCOUNT"));
        Assert.Equal("Tables/Indices/IX1.index.sql", layout.PathFor(CategoryKey.Index, "IX1"));
    }

    [Theory]
    [MemberData(nameof(Manifests1x))]
    public void A_tree_with_a_1x_manifest_yields_its_layout(string fixture)
    {
        // The manifest 1.x left in a tree is what a targeted export reads: LoadManifest must take it.
        using var tree = new TempDirectory();
        tree.Copy(FixturePath(fixture), Layout.ManifestName);

        Assert.Equal(LayoutLoader.FromToml(Fixture(fixture), fixture), LayoutLoader.LoadManifest(tree.Path));
    }

    [Fact]
    public void A_1x_manifest_of_a_custom_layout_is_rewritten_in_the_canonical_form()
    {
        // What this fb-dump writes into a tree that 1.x laid out this way: the same layout, without the banner
        // comment and without the two default names.
        Assert.Equal("""
            version = 1

            [dirs]
            role = "ROLES"
            collation = "COLLATIONS"
            external_function = "EXTERNAL_FUNCTIONS"
            generator = "GENERATORS"
            exception = "EXCEPTIONS"
            domain = "DOMAINS"
            table = "Tables"
            index = "Tables/Indices"
            function = "FUNCTIONS"
            view = "VIEWS"
            procedure = "PROCEDURES"
            package = "PACKAGES"
            trigger = "TRIGGERS"

            [files]
            index = "{name}.index.sql"
            """ + "\n", LayoutLoader.FromToml(Fixture("layout-custom.toml"), "<fixture>").ToToml());
    }

    // ---- helpers ----

    static string FixturePath(string name)
    {
        // The test assembly runs from tests/FirebirdDumpSchema.Tests/bin/<configuration>/<tfm>/; the fixtures sit at the repo root.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "FirebirdDumpSchema.sln");
            if (File.Exists(path))
            {
                return Path.Combine(dir.FullName, "tests", "Fixtures", name);
            }
        }
        throw new DirectoryNotFoundException($"The repository root (FirebirdDumpSchema.sln) was not found above {AppContext.BaseDirectory}");
    }

    static string Fixture(string name) => File.ReadAllText(FixturePath(name));
}
