namespace FbDump.Tests;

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
        // An empty directory must add no leading slash. The brief's literal expected value
        // ("MY_ROLE.sql") contradicts the port source of truth: layout.py's flat preset gives
        // every category the "{name}.{type}.sql" template, so Python yields "MY_ROLE.role.sql".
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

    // -- Frozen data contracts: the presets are byte-identical to fb_dump/layout.py:33-64 --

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
    public void Record_defaults_are_the_python_module_constants()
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
        // One exception type for every layout refusal, like Python's single LayoutError.
        var ex = Assert.Throws<LayoutException>(() => Layout.Preset("nope"));
        Assert.Equal("unknown layout preset 'nope'; choose from numbered, plain, flat", ex.Message);
    }

    // -- Controller rulings carried from the Task 5 review (Task 6) --

    [Fact]
    public void Template_fill_is_single_pass_and_never_re_scans_substituted_values()
    {
        // Braces are not in layout.py:68 _UNSAFE_CHARS, so they survive SafeComponent. The
        // chained-Replace implementation would substitute the '{type}' inside the name; Python
        // str.format (layout.py:104) scans the template once and leaves it literal.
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
}
