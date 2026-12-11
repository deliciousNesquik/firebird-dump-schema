namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The command line of the previous fb-dump was read by Python's argparse; the parser keeps its
/// semantics so that the scripts in use keep working. On top of the syntax come five rules of
/// combination. Refusals that look odd are argparse's own behaviour, pinned on purpose: a name after
/// an option is unrecognized, and an unknown option is reported last.
/// </summary>
public class ArgsTests
{
    const string Types =
        "collation, domain, exception, external-function, external_function, function, generator, index, " +
        "package, proc, procedure, role, sequence, table, trigger, udf, view";
    const string Isolations = "read-committed, read-consistency, snapshot";

    // ---- what a command line parses to ----

    // A value follows its option: after a space, after "=" or attached to a short option — and it may
    // look like an option itself.
    [Theory]
    [InlineData(new[] { "-d", "DSN" }, "database=DSN")]
    [InlineData(new[] { "-d", "DSN", "ACCOUNT", "--type", "table" }, "database=DSN type=table names=[ACCOUNT]")]
    [InlineData(new[] { "-o", "out", "--layout", "my.toml" }, "out=out layout=my.toml")]
    [InlineData(new[] { "-d", "DSN", "-q" }, "database=DSN quiet")]
    [InlineData(new[] { "--database=DSN" }, "database=DSN")]
    [InlineData(new[] { "-dDSN" }, "database=DSN")]
    [InlineData(new[] { "-d=DSN" }, "database=DSN")]
    [InlineData(new[] { "-d=a=b" }, "database=a=b")]
    [InlineData(new[] { "-oout" }, "out=out")]
    [InlineData(new[] { "-uo", "-ro" }, "user=o role=o")]
    [InlineData(new[] { "--layout=-x" }, "layout=-x")] // after "=" the value may look like an option
    [InlineData(new[] { "-d", "-1" }, "database=-1")] // so may a negative number
    [InlineData(new[] { "-d", "-" }, "database=-")]
    [InlineData(new[] { "-d", "-x y" }, "database=-x y")] // and a token with a space
    public void A_value_follows_its_option_after_a_space_after_an_equals_sign_or_attached(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // An unambiguous prefix of a long option names it.
    [Theory]
    [InlineData(new[] { "--data", "DSN" }, "database=DSN")]
    [InlineData(new[] { "--d=DSN" }, "database=DSN")]
    [InlineData(new[] { "--typ", "table", "A" }, "type=table names=[A]")]
    [InlineData(new[] { "--t=proc", "A" }, "type=proc names=[A]")]
    [InlineData(new[] { "--li" }, "list")]
    [InlineData(new[] { "--la=x" }, "layout=x")]
    [InlineData(new[] { "--p" }, "print-layout")]
    [InlineData(new[] { "--a" }, "allow-partial")]
    [InlineData(new[] { "--verb" }, "verbose")]
    [InlineData(new[] { "--fallback", "UTF8" }, "fallback-charset=UTF8")]
    [InlineData(new[] { "--iso=snapshot" }, "isolation=snapshot")]
    public void An_unambiguous_prefix_of_a_long_option_names_it(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // Short switches cluster; a cluster may end with an option that takes a value.
    [Theory]
    [InlineData(new[] { "-qdDSN" }, "database=DSN quiet")]
    [InlineData(new[] { "-d", "DSN", "-v" }, "database=DSN verbose")]
    [InlineData(new[] { "-d", "DSN", "-qq" }, "database=DSN quiet")] // a repeated switch stays on
    [InlineData(new[] { "-v", "-od", "x" }, "out=d verbose names=[x]")] // a switch, then an option with its value
    [InlineData(new[] { "--list", "--list" }, "list")]
    [InlineData(new[] { "-q", "--quiet" }, "quiet")]
    public void Short_switches_cluster_and_a_cluster_may_end_with_a_value(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // The last occurrence of an option wins.
    [Theory]
    [InlineData(new[] { "-d", "a", "-d", "b" }, "database=b")]
    [InlineData(new[] { "-d", "a", "--database=b" }, "database=b")]
    [InlineData(new[] { "--layout", "plain", "A", "--layout", "flat" }, "layout=flat names=[A]")]
    public void The_last_occurrence_of_an_option_wins(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // An empty value counts as no value.
    [Theory]
    [InlineData(new[] { "--out=" }, "")]
    [InlineData(new[] { "--out", "" }, "")]
    [InlineData(new[] { "--database=" }, "")]
    [InlineData(new[] { "-d=" }, "")]
    [InlineData(new[] { "--layout=" }, "")]
    [InlineData(new[] { "--database=", "DSN" }, "names=[DSN]")] // the empty value is the value
    [InlineData(new[] { "--list", "-o", "" }, "list")]
    public void An_empty_value_counts_as_no_value(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // Every option.
    [Theory]
    [InlineData(
        new[] { "-d", "DSN", "-o", "out", "-u", "U", "-r", "R", "--charset", "win1251", "--fallback-charset", "UTF8",
            "--isolation", "snapshot" },
        "database=DSN user=U role=R charset=win1251 fallback-charset=UTF8 isolation=snapshot out=out")]
    [InlineData(new[] { "-o", "out", "--force", "--allow-partial", "--print-layout" },
        "out=out print-layout allow-partial force")]
    [InlineData(new[] { "--print-layout" }, "print-layout")]
    [InlineData(new[] { "--list", "--type", "table" }, "type=table list")]
    [InlineData(new[] { "--include", "A*", "--include", "B?", "--exclude", "C*" }, "include=[A*, B?] exclude=[C*]")]
    [InlineData(new[] { "--include=A", "--exclude=B" }, "include=[A] exclude=[B]")] // --include=-x* works too
    [InlineData(new[] { "--config", "proj.toml", "--list" }, "config=proj.toml list")]
    [InlineData(new[] { "--config=proj.toml", "-d", "DSN" }, "database=DSN config=proj.toml")]
    [InlineData(new[] { "--config=" }, "")] // an empty value is no value, as everywhere
    public void Every_option_is_read(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // Object names.
    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "A", "B" }, "names=[A, B]")]
    [InlineData(new[] { "A", "A", "B" }, "names=[A, A, B]")] // as given: order and repeats
    [InlineData(new[] { "", "A" }, "names=[, A]")]
    [InlineData(new[] { "-", "-" }, "names=[-, -]")]
    [InlineData(new[] { "-1", "-12", "-.5", "-1.5", "-1x", "-5", "-.5x", "-1.5.5" },
        "names=[-1, -12, -.5, -1.5, -1x, -5, -.5x, -1.5.5]")] // what starts like a negative number is a name
    public void Object_names_are_read_as_given(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // Names come before the options, or — when the command line starts with an option — after them.
    [Theory]
    [InlineData(new[] { "A", "B", "--type", "table" }, "type=table names=[A, B]")]
    [InlineData(new[] { "--type", "table", "A", "B" }, "type=table names=[A, B]")]
    [InlineData(new[] { "ACCOUNT", "PROC", "-d", "DSN", "--type", "procedure" },
        "database=DSN type=procedure names=[ACCOUNT, PROC]")]
    [InlineData(new[] { "-q", "A" }, "quiet names=[A]")]
    [InlineData(new[] { "A", "-q" }, "quiet names=[A]")]
    [InlineData(new[] { "-d", "DSN", "-o", "out", "A", "-q" }, "database=DSN out=out quiet names=[A]")]
    public void Names_come_before_the_options_or_after_them(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // The first "--" ends the options; what follows is names, whatever it looks like.
    [Theory]
    [InlineData(new[] { "--" }, "")]
    [InlineData(new[] { "--", "--list" }, "names=[--list]")]
    [InlineData(new[] { "--", "-d", "X" }, "names=[-d, X]")]
    [InlineData(new[] { "--", "--", "A" }, "names=[--, A]")]
    [InlineData(new[] { "A", "--", "B" }, "names=[A, B]")]
    [InlineData(new[] { "A", "--", "--type", "table" }, "names=[A, --type, table]")]
    [InlineData(new[] { "-d", "DSN", "A", "--", "B" }, "database=DSN names=[A, B]")]
    [InlineData(new[] { "-d", "DSN", "--", "A", "B" }, "database=DSN names=[A, B]")]
    [InlineData(new[] { "-d", "DSN", "A", "B", "--" }, "database=DSN names=[A, B]")]
    public void The_first_double_dash_ends_the_options(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // An option is resolved before a space in the token is looked at, so its value may contain one.
    [Theory]
    [InlineData(new[] { "--database=x y" }, "database=x y")]
    [InlineData(new[] { "--d=x y" }, "database=x y")]
    [InlineData(new[] { "--datab=x y" }, "database=x y")]
    [InlineData(new[] { "--data=x y" }, "database=x y")]
    [InlineData(new[] { "--d=x y=z" }, "database=x y=z")]
    [InlineData(new[] { "--database=x y", "A" }, "database=x y names=[A]")]
    [InlineData(new[] { "--out=x y" }, "out=x y")]
    [InlineData(new[] { "--layout=x y" }, "layout=x y")]
    [InlineData(new[] { "-d=x y" }, "database=x y")]
    [InlineData(new[] { "-d=x y=z" }, "database=x y=z")]
    [InlineData(new[] { "-dx y" }, "database=x y")]
    [InlineData(new[] { "-d/path x" }, "database=/path x")]
    [InlineData(new[] { "-dd=x y" }, "database=d=x y")]
    [InlineData(new[] { "-qd=x y" }, "database=x y quiet")]
    [InlineData(new[] { "-qd-1" }, "database=-1 quiet")]
    [InlineData(new[] { "-d1" }, "database=1")]
    [InlineData(new[] { "-u=x y" }, "user=x y")]
    [InlineData(new[] { "-r=x y" }, "role=x y")]
    [InlineData(new[] { "-o=out dir" }, "out=out dir")]
    [InlineData(new[] { "-oMy Dir" }, "out=My Dir")]
    public void An_option_is_resolved_before_a_space_in_the_token_is_looked_at(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // A token that names no option is a name when it contains a space.
    [Theory]
    [InlineData(new[] { "--lo=x y" }, "names=[--lo=x y]")]
    [InlineData(new[] { "--x y" }, "names=[--x y]")]
    [InlineData(new[] { "-x y" }, "names=[-x y]")]
    [InlineData(new[] { "-1 x" }, "names=[-1 x]")]
    [InlineData(new[] { "-1x y" }, "names=[-1x y]")]
    [InlineData(new[] { "-q", "x y" }, "quiet names=[x y]")]
    public void A_token_that_names_no_option_is_a_name_when_it_contains_a_space(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // The token after an option that needs a value is its value when it is a name — a space included.
    [Theory]
    [InlineData(new[] { "-d", "--lo=x y" }, "database=--lo=x y")]
    [InlineData(new[] { "-d", "-1 x" }, "database=-1 x")]
    [InlineData(new[] { "-qd", "--lo=x y" }, "database=--lo=x y quiet")]
    public void The_token_after_an_option_that_needs_a_value_is_its_value_when_it_is_a_name(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    [Theory]
    [InlineData(new[] { "-h" }, "help")]
    [InlineData(new[] { "--help" }, "help")]
    [InlineData(new[] { "--he" }, "help")]
    [InlineData(new[] { "-hq" }, "help")]
    [InlineData(new[] { "-vh" }, "help")]
    [InlineData(new[] { "-q", "-h" }, "help")]
    [InlineData(new[] { "--version" }, "version")]
    [InlineData(new[] { "--vers" }, "version")]
    // The first of the two ends the command line, whatever else is on it — an unknown option included.
    [InlineData(new[] { "-h", "--version" }, "help")]
    [InlineData(new[] { "--version", "--help" }, "version")]
    [InlineData(new[] { "--help", "-qv" }, "help")]
    [InlineData(new[] { "--version", "--bogus" }, "version")]
    [InlineData(new[] { "--bogus", "--help" }, "help")]
    [InlineData(new[] { "-d", "DSN", "-q", "--help" }, "help")] // what came before is not read into the result
    [InlineData(new[] { "-h", "-qd" }, "help")] // the cluster after --help is never read
    [InlineData(new[] { "-hd", "x" }, "help")] // the cluster reads, so --help is reached
    [InlineData(new[] { "--", "--help" }, "names=[--help]")] // after "--" it is a name
    public void Help_and_version_end_the_command_line(string[] argv, string expected) =>
        Assert.Equal(expected, Describe(ArgParser.Parse(argv)));

    // ---- what is refused ----

    [Theory]
    [InlineData(new[] { "-d" }, "--database expects a value")]
    [InlineData(new[] { "-d", "-x" }, "--database expects a value")] // the next token looks like an option
    [InlineData(new[] { "-d", "--" }, "--database expects a value")]
    [InlineData(new[] { "-d", "--bogus" }, "--database expects a value")]
    [InlineData(new[] { "-o" }, "--out expects a value")]
    [InlineData(new[] { "-o", "-x" }, "--out expects a value")]
    [InlineData(new[] { "--layout", "-x" }, "--layout expects a value")]
    [InlineData(new[] { "--c" }, "ambiguous option \"--c\" could match --charset, --config")]
    [InlineData(new[] { "--i" }, "ambiguous option \"--i\" could match --isolation, --include")]
    [InlineData(new[] { "--r" }, "--role expects a value")] // a long option that has a short form too
    [InlineData(new[] { "-qd" }, "--database expects a value")]
    [InlineData(new[] { "A", "-d" }, "--database expects a value")]
    [InlineData(new[] { "--force=1" }, "--force takes no value")]
    [InlineData(new[] { "--force=" }, "--force takes no value")]
    [InlineData(new[] { "--fo=1" }, "--force takes no value")]
    [InlineData(new[] { "--list=1" }, "--list takes no value")]
    [InlineData(new[] { "-q=1" }, "--quiet takes no value")]
    [InlineData(new[] { "-q=" }, "--quiet takes no value")]
    [InlineData(new[] { "-vq=1" }, "--quiet takes no value")]
    [InlineData(new[] { "--l" }, "ambiguous option \"--l\" could match --layout, --list")]
    [InlineData(new[] { "--v" }, "ambiguous option \"--v\" could match --version, --verbose")]
    [InlineData(new[] { "--ver" }, "ambiguous option \"--ver\" could match --version, --verbose")]
    [InlineData(new[] { "--f" }, "ambiguous option \"--f\" could match --fallback-charset, --force")]
    // Quiet and verbose exclude each other; the second one is refused.
    [InlineData(new[] { "-qv" }, "--verbose cannot be used with --quiet")]
    [InlineData(new[] { "-vq" }, "--quiet cannot be used with --verbose")]
    [InlineData(new[] { "-qqv" }, "--verbose cannot be used with --quiet")]
    [InlineData(new[] { "-q", "-v" }, "--verbose cannot be used with --quiet")]
    [InlineData(new[] { "--verbose", "-q" }, "--quiet cannot be used with --verbose")]
    [InlineData(new[] { "--quiet", "--verbose" }, "--verbose cannot be used with --quiet")]
    [InlineData(new[] { "-qv", "--help" }, "--verbose cannot be used with --quiet")] // before --help is reached
    // An option-like token that names no option.
    [InlineData(new[] { "--bogus" }, "unrecognized arguments: \"--bogus\"")]
    [InlineData(new[] { "--bogus", "--other" }, "unrecognized arguments: \"--bogus\", \"--other\"")]
    [InlineData(new[] { "-x" }, "unrecognized arguments: \"-x\"")]
    [InlineData(new[] { "-xh" }, "unrecognized arguments: \"-xh\"")] // a cluster is read from its first letter
    [InlineData(new[] { "-qx" }, "unrecognized arguments: \"-x\"")] // the unread rest of a cluster
    [InlineData(new[] { "--lo" }, "unrecognized arguments: \"--lo\"")]
    [InlineData(new[] { "--z" }, "unrecognized arguments: \"--z\"")]
    [InlineData(new[] { "---x" }, "unrecognized arguments: \"---x\"")]
    [InlineData(new[] { "--bogus", "-d" }, "--database expects a value")] // an unknown option is reported last
    [InlineData(new[] { "--bogus\nx" }, "unrecognized arguments: \"--bogus\\nx\"")] // a name is quoted, not raw
    // A cluster of short options is read whole before any of them is acted on: a fault in it is
    // reported first, whatever the options before it in the cluster — or earlier on the command line —
    // would have said.
    [InlineData(new[] { "-v", "-qd" }, "--database expects a value")]
    [InlineData(new[] { "-qqd" }, "--database expects a value")]
    [InlineData(new[] { "-hd" }, "--database expects a value")] // before --help, in the same cluster
    [InlineData(new[] { "-hd", "-x" }, "--database expects a value")]
    [InlineData(new[] { "-hd", "--" }, "--database expects a value")]
    [InlineData(new[] { "-q", "-vq=1" }, "--quiet takes no value")]
    [InlineData(new[] { "-hq=1" }, "--quiet takes no value")]
    [InlineData(new[] { "-v", "-qd", "x" }, "--quiet cannot be used with --verbose")] // the cluster reads: the conflict is next
    [InlineData(new[] { "-v", "-qdDSN" }, "--quiet cannot be used with --verbose")]
    // A name after the stretch of names.
    [InlineData(new[] { "A", "--type", "table", "B" }, "unrecognized arguments: \"B\"")]
    [InlineData(new[] { "A", "-q", "B" }, "unrecognized arguments: \"B\"")]
    [InlineData(new[] { "-q", "A", "--list", "B" }, "unrecognized arguments: \"B\"")]
    [InlineData(new[] { "-d", "DSN", "ACCOUNT", "--type", "table", "PROC" }, "unrecognized arguments: \"PROC\"")]
    [InlineData(new[] { "A", "-q", "--", "B" }, "unrecognized arguments: \"--\", \"B\"")]
    // No switch takes a value, --help and --version included: the refusal comes before either ends
    // the command line, and after whatever was refused earlier on it.
    [InlineData(new[] { "--help=1" }, "--help takes no value")]
    [InlineData(new[] { "--help=" }, "--help takes no value")]
    [InlineData(new[] { "--he=1" }, "--help takes no value")]
    [InlineData(new[] { "-h=1" }, "--help takes no value")]
    [InlineData(new[] { "--version=x" }, "--version takes no value")]
    [InlineData(new[] { "--vers=1" }, "--version takes no value")]
    [InlineData(new[] { "--version=" }, "--version takes no value")]
    [InlineData(new[] { "--version=1", "--help" }, "--version takes no value")]
    [InlineData(new[] { "-qv", "--help=1" }, "--verbose cannot be used with --quiet")]
    [InlineData(new[] { "--force=x" }, "--force takes no value")]
    [InlineData(new[] { "--li=1" }, "--list takes no value")]
    [InlineData(new[] { "--p=x" }, "--print-layout takes no value")]
    [InlineData(new[] { "--print-layout=x y" }, "--print-layout takes no value")]
    [InlineData(new[] { "--a=1" }, "--allow-partial takes no value")]
    [InlineData(new[] { "--verb=1" }, "--verbose takes no value")]
    [InlineData(new[] { "-v=1" }, "--verbose takes no value")]
    // What follows a switch in a cluster is a value when it starts with "-" — one the switch cannot take.
    [InlineData(new[] { "-q-1" }, "--quiet takes no value")]
    [InlineData(new[] { "-q-x" }, "--quiet takes no value")]
    [InlineData(new[] { "-q-" }, "--quiet takes no value")]
    [InlineData(new[] { "-q-x y" }, "--quiet takes no value")]
    [InlineData(new[] { "-q--" }, "--quiet takes no value")]
    [InlineData(new[] { "-vq-x" }, "--quiet takes no value")]
    [InlineData(new[] { "-h-1" }, "--help takes no value")]
    [InlineData(new[] { "-hq-1" }, "--quiet takes no value")]
    [InlineData(new[] { "-q-1", "-d" }, "--quiet takes no value")] // before the option after it is read
    // An option is resolved before a space in the token is looked at — for the token after an option
    // that needs a value as well: one that names an option is no value.
    [InlineData(new[] { "--l=x y" }, "ambiguous option \"--l=x y\" could match --layout, --list")]
    [InlineData(new[] { "-d", "--d=x y" }, "--database expects a value")]
    [InlineData(new[] { "--database", "--d=x y" }, "--database expects a value")]
    [InlineData(new[] { "-d", "--database=x y" }, "--database expects a value")]
    [InlineData(new[] { "-d", "--l=x y" }, "--database expects a value")]
    [InlineData(new[] { "-d", "--print-layout=x y" }, "--database expects a value")]
    [InlineData(new[] { "--type", "--type=x y" }, "--type expects a value")]
    [InlineData(new[] { "-v", "-qd", "--d=x y" }, "--database expects a value")]
    [InlineData(new[] { "--type=x y" }, "unknown type \"x y\"; choose from " + Types)]
    [InlineData(new[] { "--isolation=x y" }, "unknown isolation \"x y\"; choose from " + Isolations)]
    [InlineData(new[] { "A", "-q", "x y" }, "unrecognized arguments: \"x y\"")]
    [InlineData(new[] { "A", "-q", "--lo=x y" }, "unrecognized arguments: \"--lo=x y\"")]
    // A value that must be one of a set.
    [InlineData(new[] { "--isolation", "SNAPSHOT" }, "unknown isolation \"SNAPSHOT\"; choose from " + Isolations)]
    [InlineData(new[] { "--iso=bogus" }, "unknown isolation \"bogus\"; choose from " + Isolations)]
    [InlineData(new[] { "--isolation", "snapshot", "--isolation", "bogus" },
        "unknown isolation \"bogus\"; choose from " + Isolations)]
    [InlineData(new[] { "--list", "--type", "bogus" }, "unknown type \"bogus\"; choose from " + Types)]
    [InlineData(new[] { "--type", "" }, "unknown type \"\"; choose from " + Types)]
    public void A_misused_command_line_is_refused_with_a_usage_exception(string[] argv, string message) =>
        Assert.Equal(message, Assert.Throws<UsageException>(() => ArgParser.Parse(argv)).Message);

    [Fact]
    public void A_command_line_that_reads_throws_nothing() =>
        Assert.Null(Record.Exception(() => ArgParser.Parse(["-d", "DSN", "ACCOUNT", "-q"])));

    [Fact]
    public void Type_choices_are_every_category_and_its_aliases()
    {
        // A category is always its own type; the aliases are the other accepted spellings. The refusal
        // of an unknown type lists all of them in that order (the refused table pins that text), and
        // every one of them is accepted.
        Assert.All(Layout.CategoryKeys, key => Assert.Contains(key, Types.Split(", ")));
        Assert.All(Types.Split(", "), type => Assert.Equal(type, ArgParser.Parse(["--type", type]).Type));
    }

    [Fact]
    public void TypeChoices_are_the_alias_names_in_their_order()
    {
        // One table or two: a drift would teach --type a value the refusal does not name, or name
        // one it refuses. Both are pinned against the spelled-out list the refusal texts above use.
        Assert.Equal(Types.Split(", "), CategoryAliases.Names);
        Assert.Equal(Types.Split(", "), ArgParser.TypeChoices);
    }

    // ---- the rules of combination ----

    [Theory]
    [InlineData(new[] { "--list", "A" }, "--list cannot be combined with object names")]
    [InlineData(new[] { "--list", "-o", "out" }, "--list prints to stdout; --out makes no sense with it")]
    [InlineData(new[] { "--include", "A", "NAME" }, "--include/--exclude cannot be combined with object names")]
    [InlineData(new[] { "--exclude", "B", "--include", "A", "NAME" }, "--include/--exclude cannot be combined with object names")]
    [InlineData(new[] { "--allow-partial", "A" }, "--allow-partial applies to the full dump only")]
    [InlineData(new[] { "--allow-partial", "--list" }, "--allow-partial applies to the full dump only")]
    [InlineData(new[] { "--force" }, "--force applies to --out only")]
    // --print-layout does not suspend the rules: they are checked before it is honoured.
    [InlineData(new[] { "--print-layout", "--force" }, "--force applies to --out only")]
    [InlineData(new[] { "--force", "-o", "" }, "--force applies to --out only")] // an empty --out is no --out
    [InlineData(new[] { "--print-layout", "--list", "A" }, "--list cannot be combined with object names")]
    // The first rule that is broken is the one reported.
    [InlineData(new[] { "--list", "A", "-o", "out", "--include", "A*", "--allow-partial", "--force" },
        "--list cannot be combined with object names")]
    [InlineData(new[] { "--list", "-o", "out", "--allow-partial", "--force" },
        "--list prints to stdout; --out makes no sense with it")]
    [InlineData(new[] { "--type", "table", "--force" }, "--force applies to --out only")]
    [InlineData(new[] { "--allow-partial", "--list", "--force" }, "--allow-partial applies to the full dump only")]
    public void A_broken_rule_of_combination_is_a_usage_exception(string[] argv, string message) =>
        Assert.Equal(message, Assert.Throws<UsageException>(() => ArgValidator.Validate(ArgParser.Parse(argv))).Message);

    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "--print-layout" }, "print-layout")]
    [InlineData(new[] { "-d", "DSN", "ACCOUNT", "--type", "table" }, "database=DSN type=table names=[ACCOUNT]")]
    [InlineData(new[] { "-o", "out", "--layout", "my.toml" }, "out=out layout=my.toml")]
    [InlineData(new[] { "--print-layout", "--list" }, "print-layout list")]
    [InlineData(new[] { "--print-layout", "--allow-partial" }, "print-layout allow-partial")]
    [InlineData(new[] { "--print-layout", "A" }, "print-layout names=[A]")]
    [InlineData(new[] { "--print-layout", "A", "--force", "-o", "out" }, "out=out print-layout force names=[A]")]
    [InlineData(new[] { "--list", "--type", "table" }, "type=table list")]
    // A targeted export into a tree: --force and --layout are its options too.
    [InlineData(new[] { "-d", "DSN", "-o", "out", "A", "--force", "--layout", "plain" },
        "database=DSN out=out layout=plain force names=[A]")]
    [InlineData(new[] { "--force", "--allow-partial", "--print-layout", "-o", "out" },
        "out=out print-layout allow-partial force")]
    public void A_command_line_that_breaks_no_rule_validates(string[] argv, string parsed)
    {
        var args = ArgParser.Parse(argv);
        Assert.Equal(parsed, Describe(args));
        Assert.Null(Record.Exception(() => ArgValidator.Validate(args)));
    }

    [Fact]
    public void No_database_is_not_a_usage_error()
    {
        // Which database is Config's to demand, after --print-layout has had its way — never the parser's.
        Assert.Equal("", Describe(ArgParser.Parse([])));
        Assert.Null(Record.Exception(() => ArgValidator.Validate(ArgParser.Parse([]))));
    }

    [Fact]
    public void A_name_is_a_list_of_strings()
    {
        var args = ArgParser.Parse(["-d", "DSN", "ACCOUNT", "PROC"]);
        Assert.Equal(new[] { "ACCOUNT", "PROC" }, args.Names);
        Assert.Empty(ArgParser.Parse([]).Names);
    }

    // ---- helpers ----

    // What differs from an empty command line, as "option=value" and the switches by name.
    private static string Describe(Args a) =>
        string.Join(" ", new[]
        {
            Given("database", a.Database),
            Given("user", a.User),
            Given("role", a.Role),
            Given("charset", a.Charset),
            Given("fallback-charset", a.FallbackCharset),
            Given("isolation", a.Isolation),
            Given("config", a.ConfigPath),
            Given("out", a.OutDir),
            Given("layout", a.Layout),
            a.PrintLayout ? "print-layout" : null,
            a.AllowPartial ? "allow-partial" : null,
            a.Force ? "force" : null,
            Given("type", a.Type),
            a.Include.Count > 0 ? "include=[" + string.Join(", ", a.Include) + "]" : null,
            a.Exclude.Count > 0 ? "exclude=[" + string.Join(", ", a.Exclude) + "]" : null,
            a.List ? "list" : null,
            a.Quiet ? "quiet" : null,
            a.Verbose ? "verbose" : null,
            a.Names.Count > 0 ? "names=[" + string.Join(", ", a.Names) + "]" : null,
            a.Help ? "help" : null,
            a.Version ? "version" : null,
        }.OfType<string>());

    private static string? Given(string option, string? value) => value is null ? null : option + "=" + value;
}
