namespace FirebirdDumpSchema.Tests;

public class LayoutTests
{
    [Fact]
    public void Numbered_places_account_in_07_tables() =>
        Assert.Equal("07_TABLES/ACCOUNT.sql", Layout.Preset("numbered").PathFor(CategoryKey.Table, "ACCOUNT"));

    [Theory]
    [InlineData("plain", "TABLES/ACCOUNT.sql")]
    [InlineData("flat", "ACCOUNT.table.sql")]
    public void Preset_paths(string preset, string expected) =>
        Assert.Equal(expected, Layout.Preset(preset).PathFor(CategoryKey.Table, "ACCOUNT"));

    [Fact]
    public void Root_category_has_no_leading_slash() =>
        // An empty directory must add no leading slash; the flat preset gives every category the
        // "{name}.{type}.sql" template.
        Assert.Equal("MY_ROLE.role.sql", Layout.Preset("flat").PathFor(CategoryKey.Role, "MY_ROLE"));

    [Fact]
    public void File_override_wins()
    {
        var layout = Layout.Preset("numbered") with
        {
            FileOverrides = new Dictionary<CategoryKey, string> { [CategoryKey.Index] = "{name}.index.sql" },
        };
        Assert.Equal("08_INDICES/ACC.index.sql", layout.PathFor(CategoryKey.Index, "ACC"));
        Assert.Equal("07_TABLES/ACCOUNT.sql", layout.PathFor(CategoryKey.Table, "ACCOUNT")); // other keys keep the base template
    }

    // -- Frozen data contracts: the canonical names and the preset directories --

    [Fact]
    public void CategoryKeys_are_the_canonical_snake_case_names_in_dump_order()
    {
        Assert.Equal(new[]
        {
            "role", "collation", "external_function", "generator", "exception", "domain",
            "table", "index", "function", "view", "procedure", "package", "trigger",
        }, Layout.CategoryKeys);
    }

    [Fact]
    public void Plain_preset_uses_the_exact_directory_table()
    {
        var expected = new Dictionary<CategoryKey, string>
        {
            [CategoryKey.Role] = "ROLES",
            [CategoryKey.Collation] = "COLLATIONS",
            [CategoryKey.ExternalFunction] = "EXTERNAL_FUNCTIONS",
            [CategoryKey.Generator] = "GENERATORS",
            [CategoryKey.Exception] = "EXCEPTIONS",
            [CategoryKey.Domain] = "DOMAINS",
            [CategoryKey.Table] = "TABLES",
            [CategoryKey.Index] = "INDICES",
            [CategoryKey.Function] = "FUNCTIONS",
            [CategoryKey.View] = "VIEWS",
            [CategoryKey.Procedure] = "PROCEDURES",
            [CategoryKey.Package] = "PACKAGES",
            [CategoryKey.Trigger] = "TRIGGERS",
        };
        Assert.Equal(expected, Layout.Preset("plain").Dirs);
    }

    [Fact]
    public void Numbered_preset_numbers_the_13_directories_in_dump_order()
    {
        var dirs = Layout.Preset("numbered").Dirs;
        Assert.Equal(13, dirs.Count);
        Assert.Equal("01_ROLES", dirs[CategoryKey.Role]);
        Assert.Equal("02_COLLATIONS", dirs[CategoryKey.Collation]);
        Assert.Equal("03_EXTERNAL_FUNCTIONS", dirs[CategoryKey.ExternalFunction]);
        Assert.Equal("04_GENERATORS", dirs[CategoryKey.Generator]);
        Assert.Equal("05_EXCEPTIONS", dirs[CategoryKey.Exception]);
        Assert.Equal("06_DOMAINS", dirs[CategoryKey.Domain]);
        Assert.Equal("07_TABLES", dirs[CategoryKey.Table]);
        Assert.Equal("08_INDICES", dirs[CategoryKey.Index]);
        Assert.Equal("09_FUNCTIONS", dirs[CategoryKey.Function]);
        Assert.Equal("10_VIEWS", dirs[CategoryKey.View]);
        Assert.Equal("11_PROCEDURES", dirs[CategoryKey.Procedure]);
        Assert.Equal("12_PACKAGES", dirs[CategoryKey.Package]);
        Assert.Equal("13_TRIGGERS", dirs[CategoryKey.Trigger]);
    }

    [Fact]
    public void Flat_preset_puts_every_category_in_the_root_with_a_typed_template()
    {
        var layout = Layout.Preset("flat");
        Assert.Equal("{name}.{type}.sql", layout.FileTemplate);
        Assert.All(Enum.GetValues<CategoryKey>(), key => Assert.Equal("", layout.Dirs[key]));
    }

    [Fact]
    public void Type_placeholder_uses_the_snake_case_canonical_key() =>
        Assert.Equal("STRLEN.external_function.sql", Layout.Preset("flat").PathFor(CategoryKey.ExternalFunction, "STRLEN"));

    [Fact]
    public void Record_defaults_are_the_default_template_and_database_file()
    {
        var layout = new Layout(Layout.Preset("plain").Dirs);
        Assert.Equal("{name}.sql", layout.FileTemplate);
        Assert.Equal("DATABASE.sql", layout.DatabaseFile);
        Assert.Null(layout.FileOverrides);
        Assert.Equal("TABLES/ACCOUNT.sql", layout.PathFor(CategoryKey.Table, "ACCOUNT"));
    }

    [Fact]
    public void Unknown_preset_names_are_rejected_with_the_layout_error()
    {
        // One exception type for every layout refusal.
        var ex = Assert.Throws<LayoutException>(() => Layout.Preset("nope"));
        Assert.Equal("unknown layout preset \"nope\"; choose from numbered, plain, flat", ex.Message);
    }

    // -- The template fill and the category table --

    [Fact]
    public void Template_fill_is_single_pass_and_never_re_scans_substituted_values()
    {
        // Braces are neither unsafe nor control characters, so they survive SafeComponent. The template
        // is scanned once and a substituted value is never re-scanned: the '{type}' inside the name
        // stays literal.
        Assert.Equal("WEIRD{type}.table.sql", Layout.Preset("flat").PathFor(CategoryKey.Table, "WEIRD{type}"));
    }

    [Fact]
    public void CategoryKeys_are_positionally_aligned_with_the_CategoryKey_enum()
    {
        // The {type} value is CategoryKeys[(int)key]; if either side is reordered, or a member
        // is added on one side only, this must fail loudly instead of shifting every category.
        // The strings are compared against the pinned canonical names: indexing CategoryKeys by
        // the enum positions would make the assertion vacuous (it always yields CategoryKeys,
        // so it would pass no matter what order the strings are in). The member count is pinned
        // too, or an extra enum member alone would go unnoticed.
        Assert.Equal(12, (int)CategoryKey.Trigger);
        Assert.Equal(13, Enum.GetValues<CategoryKey>().Length);
        Assert.Equal(13, Layout.CategoryKeys.Length);
        Assert.Equal(new[]
        {
            "role", "collation", "external_function", "generator", "exception", "domain",
            "table", "index", "function", "view", "procedure", "package", "trigger",
        }, Layout.CategoryKeys);
    }

    // ---- equality: a layout is its content ----
    // A targeted export compares the requested layout with the one recorded in the tree's manifest, so
    // `==` has to see the same layout in two separately built records. A record's own equality compares
    // the dictionaries by reference; written out by hand, the directories and the overrides count by
    // content — whatever their order — the template and the database file by value, and "no overrides"
    // is the same as an empty override table.

    [Fact]
    public void Equal_presets_are_equal()
    {
        Assert.Equal(Layout.Preset("numbered"), Layout.Preset("numbered"));
        Assert.True(Layout.Preset("numbered") == Layout.Preset("numbered"));
        Assert.False(Layout.Preset("numbered") != Layout.Preset("numbered"));
    }

    [Fact]
    public void Layouts_are_compared_by_content_not_by_reference()
    {
        var plain = Layout.Preset("plain");
        // The same directories, inserted in the opposite order.
        var dirs = new Dictionary<CategoryKey, string>();
        for (var i = Layout.CategoryKeys.Length - 1; i >= 0; i--)
        {
            dirs[(CategoryKey)i] = plain.Dirs[(CategoryKey)i];
        }
        var rebuilt = new Layout(dirs, plain.FileTemplate, new Dictionary<CategoryKey, string>(), plain.DatabaseFile);

        Assert.Equal(plain, rebuilt);
        Assert.True(plain == rebuilt);
        Assert.False(plain != rebuilt);
        Assert.True(plain.Equals(rebuilt));
        Assert.True(plain.Equals((object)rebuilt));
        Assert.Equal(plain.GetHashCode(), rebuilt.GetHashCode());
    }

    [Fact]
    public void A_loaded_layout_equals_the_preset_it_describes()
    {
        // An empty document means the numbered preset.
        Assert.Equal(Layout.Preset("numbered"), LayoutLoader.FromToml("", "<manual>"));
        Assert.NotEqual(Layout.Preset("numbered"), Layout.Preset("plain"));
        Assert.True(Layout.Preset("numbered") != Layout.Preset("plain"));
    }

    [Fact]
    public void One_differing_directory_makes_two_layouts_unequal()
    {
        var plain = Layout.Preset("plain");
        var moved = plain with { Dirs = new Dictionary<CategoryKey, string>(plain.Dirs) { [CategoryKey.Table] = "Tables" } };

        Assert.NotEqual(plain, moved);
        Assert.True(plain != moved);
        Assert.False(plain.Equals(moved));
    }

    [Fact]
    public void Differing_templates_or_database_files_make_two_layouts_unequal()
    {
        var plain = Layout.Preset("plain");
        Assert.NotEqual(plain, plain with { FileTemplate = "{name}.{type}.sql" });
        Assert.NotEqual(plain, plain with { DatabaseFile = "БАЗА.sql" });
        Assert.NotEqual(plain, plain with
        {
            FileOverrides = new Dictionary<CategoryKey, string> { [CategoryKey.Index] = "{name}.index.sql" },
        });
    }

    [Fact]
    public void No_overrides_equals_an_empty_override_table()
    {
        // The record has null for "no overrides"; a `with` expression can just as well hand it an empty table.
        var dirs = Layout.Preset("plain").Dirs;
        var bare = new Layout(dirs);
        var empty = new Layout(dirs, FileOverrides: new OrderedDictionary<CategoryKey, string>());
        var one = empty with { FileOverrides = new Dictionary<CategoryKey, string> { [CategoryKey.Index] = "{name}.index.sql" } };

        Assert.Equal(bare, empty);
        Assert.Equal(empty, bare);
        Assert.True(bare == empty);
        Assert.Equal(bare.GetHashCode(), empty.GetHashCode());
        Assert.Equal(Layout.Preset("plain"), empty);
        Assert.NotEqual(empty, one);
    }

    [Fact]
    public void The_order_of_overrides_does_not_change_equality_but_does_change_the_manifest()
    {
        var triggerFirst = LayoutLoader.FromToml("[files]\ntrigger = \"{name}.t.sql\"\nindex = \"{name}.i.sql\"\n", "<manual>");
        var indexFirst = LayoutLoader.FromToml("[files]\nindex = \"{name}.i.sql\"\ntrigger = \"{name}.t.sql\"\n", "<manual>");

        // The content is the same, whatever the order — and so is the hash...
        Assert.Equal(triggerFirst, indexFirst);
        Assert.Equal(triggerFirst.GetHashCode(), indexFirst.GetHashCode());
        // ...but the manifest writes the order, so the two texts differ.
        Assert.NotEqual(triggerFirst.ToToml(), indexFirst.ToToml());
    }

    [Fact]
    public void The_hash_covers_every_field()
    {
        // Equal layouts hash alike — every test above. A hash that ignored a field would be consistent too,
        // but it would put layouts differing in that field into one bucket. Distinct hashes are no contract;
        // for one layout differing in each field they are what a hash over every field gives.
        var plain = Layout.Preset("plain");
        var differing = new[]
        {
            plain with { FileTemplate = "{name}.{type}.sql" },
            plain with { DatabaseFile = "БАЗА.sql" },
            plain with { Dirs = new Dictionary<CategoryKey, string>(plain.Dirs) { [CategoryKey.Table] = "Tables" } },
            plain with { FileOverrides = new Dictionary<CategoryKey, string> { [CategoryKey.Index] = "{name}.index.sql" } },
        };
        var hashes = new[] { plain }.Concat(differing).Select(layout => layout.GetHashCode()).ToList();
        Assert.Equal(5, hashes.Distinct().Count());
    }

    [Fact]
    public void A_layout_equals_neither_null_nor_another_type()
    {
        var plain = Layout.Preset("plain");
        Assert.False(plain.Equals(null));
        Assert.False(plain.Equals((object?)null));
        Assert.False(plain.Equals((object)"plain"));
        Assert.True(plain != null);
        Assert.False(plain == null);
    }

    // ---- what the writer asks the layout ----
    // The writer's unowned-entries check starts from the tree's own top-level entries and asks the
    // layout whether a file standing in the root is its own.

    [Fact]
    public void Top_level_entries_are_the_database_file_and_the_first_component_of_every_directory()
    {
        var numbered = Layout.Preset("numbered").TopLevelEntries();
        Assert.Equal(14, numbered.Count); // 13 directories + the database file
        Assert.Contains("DATABASE.sql", numbered);
        Assert.Contains("07_TABLES", numbered);

        // The flat preset puts every category in the root: only the database file is accounted.
        var flat = Layout.Preset("flat").TopLevelEntries();
        Assert.Single(flat);
        Assert.Contains("DATABASE.sql", flat);

        // A nested directory accounts for its first component only.
        var nested = LayoutLoader.FromToml("[dirs]\nindex = \"INDICES/sub\"", "t").TopLevelEntries();
        Assert.Equal(14, nested.Count);
        Assert.Contains("INDICES", nested);
    }

    [Fact]
    public void A_root_file_is_owned_by_the_database_file_and_by_a_root_category_template_suffix()
    {
        var numbered = Layout.Preset("numbered");
        Assert.True(numbered.OwnsRootFile("DATABASE.sql"));
        Assert.False(numbered.OwnsRootFile("notes.sql")); // numbered has no categories in the root
        Assert.False(numbered.OwnsRootFile(".git"));

        var flat = Layout.Preset("flat");
        Assert.True(flat.OwnsRootFile("ANY.table.sql")); // the typed template's suffix is ".sql"
        Assert.True(flat.OwnsRootFile("notes.sql"));
        Assert.False(flat.OwnsRootFile("notes.md"));
    }

    [Fact]
    public void A_template_without_an_extension_owns_every_root_file()
    {
        var dirs = Enum.GetValues<CategoryKey>().ToDictionary(key => key, _ => "");
        var layout = new Layout(dirs, "{name}");
        Assert.True(layout.OwnsRootFile("notes.md"));
        Assert.True(layout.OwnsRootFile("whatever"));
    }
}
