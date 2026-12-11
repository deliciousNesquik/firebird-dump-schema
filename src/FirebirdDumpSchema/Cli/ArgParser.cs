namespace FirebirdDumpSchema;

/// <summary>
/// Turns a command line into <see cref="Args"/> with the semantics of Python's argparse — the reader
/// of the previous fb-dump — so that the scripts in use keep working:
/// <list type="bullet">
/// <item>a long option takes its value after a space or after <c>=</c>, and an unambiguous prefix of
/// its name stands for it (<c>--data</c> is <c>--database</c>);</item>
/// <item>short options cluster (<c>-qv</c> is <c>-q -v</c>), and one that takes a value also takes it
/// attached (<c>-dDSN</c>, <c>-d=DSN</c>);</item>
/// <item>a token that names an option is never a name, whatever else it looks like, so a value may
/// contain a space (<c>--database=x y</c>); a token that names none is a name when it looks like a
/// negative number or contains a space, and an unknown option otherwise;</item>
/// <item>object names are the first stretch of tokens that are not options, wherever it is; a name
/// outside that stretch is unrecognized;</item>
/// <item>the first <c>--</c> ends the options: what follows is read as names, under that same rule —
/// the marker is dropped inside the stretch and unrecognized outside it;</item>
/// <item>a repeated option takes its last value, and an empty value is no value;</item>
/// <item>no switch takes a value; <c>-h</c>/<c>--help</c> and <c>--version</c> end the command line
/// where they stand, and a token that names no option is reported after everything else.</item>
/// </list>
/// A command line that cannot be read is refused with a <see cref="UsageException"/>; <see cref="Cli"/>
/// reports it and exits with the usage code.
/// </summary>
public static class ArgParser
{
    /// <summary>
    /// The values <c>--type</c> accepts, in the order a refusal lists them: every category under its
    /// key and under its aliases — <see cref="CategoryAliases.Names"/> itself, so the parser and the
    /// resolver cannot drift apart.
    /// </summary>
    internal static readonly string[] TypeChoices = CategoryAliases.Names;

    // The options as a message names them (the long name), with the short one where there is one,
    // whether a value follows — and, for the two whose value is one of a fixed set, how the refusal
    // names that set. An ambiguous abbreviation lists the options it fits in this order.
    private static readonly Option[] Options =
    [
        new(Opt.Help, "--help", 'h', false),
        new(Opt.Version, "--version", null, false),
        new(Opt.Quiet, "--quiet", 'q', false),
        new(Opt.Verbose, "--verbose", 'v', false),
        new(Opt.Database, "--database", 'd', true),
        new(Opt.User, "--user", 'u', true),
        new(Opt.Role, "--role", 'r', true),
        new(Opt.Charset, "--charset", null, true),
        new(Opt.Isolation, "--isolation", null, true, ("isolation", Config.Isolations)),
        new(Opt.ConfigPath, "--config", null, true),
        new(Opt.FallbackCharset, "--fallback-charset", null, true),
        new(Opt.Out, "--out", 'o', true),
        new(Opt.Layout, "--layout", null, true),
        new(Opt.PrintLayout, "--print-layout", null, false),
        new(Opt.AllowPartial, "--allow-partial", null, false),
        new(Opt.Force, "--force", null, false),
        new(Opt.Type, "--type", null, true, ("type", TypeChoices)),
        new(Opt.Include, "--include", null, true),
        new(Opt.Exclude, "--exclude", null, true),
        new(Opt.List, "--list", null, false),
    ];

    // The switch that cannot be on together with another one.
    private static readonly Dictionary<Opt, Opt> Excludes = new()
    {
        [Opt.Quiet] = Opt.Verbose,
        [Opt.Verbose] = Opt.Quiet,
    };

    // What --help and --version leave: the command line ends there, and nothing else of it is read.
    private static readonly Args Nothing = new(
        Database: null, User: null, Role: null, Charset: null, FallbackCharset: null, Isolation: null,
        ConfigPath: null, OutDir: null, Layout: null,
        PrintLayout: false, AllowPartial: false, Force: false, Type: null, Include: [], Exclude: [],
        List: false, Quiet: false, Verbose: false,
        Names: []);

    /// <summary>
    /// Parses the command line.
    /// </summary>
    /// <exception cref="UsageException">
    /// An option names none, lacks its value, was given one it takes none of, or excludes one already on.
    /// </exception>
    public static Args Parse(string[] argv)
    {
        var tokens = Tokenize(argv);
        var values = new Dictionary<Opt, string>();   // options with a value: the last one given
        var on = new HashSet<Opt>();                  // switches
        var names = new List<string>();
        var include = new List<string>();             // the patterns, in the order given
        var exclude = new List<string>();
        var extras = new List<string>();              // tokens that name no option, and names past the stretch of names
        var inNames = false;                          // the token being read belongs to the stretch of names

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];

            // The stretch of names is read once. The marker belongs to it — and is dropped — when it
            // opens or continues it; past the stretch, a name is unrecognized, and so is the marker.
            if (token is Name or End)
            {
                if (inNames || names.Count == 0)
                {
                    inNames = true;
                    if (token is Name name)
                    {
                        names.Add(name.Text);
                    }
                }
                else
                {
                    extras.Add(token is Name late ? late.Text : "--");
                }
                continue;
            }
            inNames = false;

            switch (token)
            {
                case Unknown unknown:
                {
                    extras.Add(unknown.Text);
                    break;
                }
                case Ambiguous ambiguous:
                {
                    var fits = string.Join(", ", ambiguous.Matches.Select(o => o.Long));
                    throw new UsageException($"ambiguous option {Quote(ambiguous.Text)} could match {fits}");
                }
                case Refused refused:
                {
                    throw new UsageException(refused.Message);
                }
                case Given given when !given.Option.TakesValue:
                {
                    // No switch takes a value — and that is settled before --help and --version end
                    // the command line.
                    if (given.Value is not null)
                    {
                        throw new UsageException(TakesNoValue(given.Option));
                    }
                    if (given.Option.Opt == Opt.Help)
                    {
                        return Nothing with { Help = true };
                    }
                    if (given.Option.Opt == Opt.Version)
                    {
                        return Nothing with { Version = true };
                    }
                    TurnOn(given.Option, on);
                    break;
                }
                case Given { Value: not null } given:
                {
                    // The patterns accumulate — every occurrence is one filter — and an empty or blank
                    // one is refused here, where the option's name is at hand: silence would mean a
                    // full dump where a filter was wanted.
                    if (given.Option.Opt is Opt.Include or Opt.Exclude)
                    {
                        if (string.IsNullOrWhiteSpace(given.Value))
                        {
                            throw new UsageException(ExpectsValue(given.Option));
                        }
                        (given.Option.Opt == Opt.Include ? include : exclude).Add(given.Value);
                        break;
                    }
                    // Reading the tokens gave every option that takes a value its value.
                    values[given.Option.Opt] = Checked(given.Option, given.Value);
                    break;
                }
                default:
                    throw new InvalidOperationException($"{token} was not read.");
            }
        }

        if (extras.Count > 0)
        {
            throw new UsageException($"unrecognized arguments: {string.Join(", ", extras.Select(Quote))}");
        }
        return new Args(
            Database: Value(Opt.Database),
            User: Value(Opt.User),
            Role: Value(Opt.Role),
            Charset: Value(Opt.Charset),
            FallbackCharset: Value(Opt.FallbackCharset),
            Isolation: Value(Opt.Isolation),
            ConfigPath: Value(Opt.ConfigPath),
            OutDir: Value(Opt.Out),
            Layout: Value(Opt.Layout),
            PrintLayout: on.Contains(Opt.PrintLayout),
            AllowPartial: on.Contains(Opt.AllowPartial),
            Force: on.Contains(Opt.Force),
            Type: Value(Opt.Type),
            Include: include,
            Exclude: exclude,
            List: on.Contains(Opt.List),
            Quiet: on.Contains(Opt.Quiet),
            Verbose: on.Contains(Opt.Verbose),
            Names: names);

        // The last value given; an empty one is no value.
        string? Value(Opt opt) => values.TryGetValue(opt, out var value) && value.Length > 0 ? value : null;
    }

    // Turns a switch on — unless the switch it excludes is on already.
    private static void TurnOn(Option option, HashSet<Opt> on)
    {
        if (Excludes.TryGetValue(option.Opt, out var other) && on.Contains(other))
        {
            throw new UsageException($"{option.Long} cannot be used with {For(other).Long}");
        }
        on.Add(option.Opt);
    }

    // A value of an option whose values are a fixed set, once checked to be in it.
    private static string Checked(Option option, string value)
    {
        if (option.Choice is { } choice && !choice.Values.Contains(value))
        {
            throw new UsageException($"unknown {choice.Noun} {Quote(value)}; choose from {string.Join(", ", choice.Values)}");
        }
        return value;
    }

    // ---- reading the tokens ----

    // What a token is once read: a name; the marker that ends the options; an option with its value —
    // attached, or the token after it — when it takes one; a token that looks like an option and
    // names none — or several; or a cluster of short options that cannot be read.
    private abstract record Token;
    private sealed record Name(string Text) : Token;
    private sealed record End : Token;
    private sealed record Unknown(string Text) : Token;
    private sealed record Ambiguous(string Text, IReadOnlyList<Option> Matches) : Token;
    private sealed record Given(Option Option, string? Value) : Token;
    private sealed record Refused(string Message) : Token;

    // Reads every token. Once the marker is read, every token is a name. An option that takes a value
    // and has none attached takes the token after it, which has to be a name; a cluster of short
    // options is read whole before any of its options is acted on, so one whose last option finds no
    // value is refused as one.
    private static List<Token> Tokenize(string[] argv)
    {
        var tokens = new List<Token>(argv.Length);
        var afterEnd = false;
        for (var i = 0; i < argv.Length; i++)
        {
            var text = argv[i];
            if (afterEnd)
            {
                tokens.Add(new Name(text));
                continue;
            }
            if (text == "--")
            {
                afterEnd = true;
                tokens.Add(new End());
                continue;
            }
            if (IsName(text))
            {
                tokens.Add(new Name(text));
                continue;
            }
            var read = ReadOption(text) ?? [new Unknown(text)];
            if (read[^1] is Given { Option.TakesValue: true, Value: null } open)
            {
                if (i + 1 < argv.Length && IsName(argv[i + 1]))
                {
                    read[^1] = new Given(open.Option, argv[i + 1]);
                    i++;
                }
                else
                {
                    read = [new Refused(ExpectsValue(open.Option))];
                }
            }
            tokens.AddRange(read);
        }
        return tokens;
    }

    // Whether a token is a name rather than an option. What has no leading dash, or is just the dash,
    // is one. A token that names an option never is one, whatever else it looks like. One that names
    // none is a name when it looks like a negative number or contains a space, and an unknown option
    // otherwise.
    private static bool IsName(string text) =>
        text.Length <= 1 || text[0] != '-' || (ReadOption(text) is null && LooksLikeNoOption(text));

    // The two looks that make a token naming no option a name: it starts like a negative number, or
    // it contains a space.
    private static bool LooksLikeNoOption(string text) =>
        text[1] is >= '0' and <= '9'
        || (text.Length > 2 && text[1] == '.' && text[2] is >= '0' and <= '9')
        || text.Contains(' ');

    // What a token that is not a name reads to, or null when it names no option: the option with the
    // value attached to it, if any; the options an ambiguous abbreviation fits; or, for a cluster of
    // short options, one token per letter.
    private static List<Token>? ReadOption(string text) =>
        text.StartsWith("--", StringComparison.Ordinal) ? ReadLong(text) : ReadShort(text);

    // A long option: its part before "=" names it — exactly, or as the only option it is a prefix of.
    // "--database", "--database=DSN", "--data" and "--data=DSN" all name --database. A prefix that
    // fits several options is ambiguous; one that fits none names no option.
    private static List<Token>? ReadLong(string text)
    {
        var eq = text.IndexOf('=');
        var name = eq < 0 ? text : text[..eq];
        var value = eq < 0 ? null : text[(eq + 1)..];
        var fits = Options.Where(o => o.Long.StartsWith(name, StringComparison.Ordinal)).ToList();
        var exact = fits.Find(o => o.Long == name);     // an option's own name is never ambiguous
        if (exact is not null)
        {
            return [new Given(exact, value)];
        }
        return fits.Count switch
        {
            1 => [new Given(fits[0], value)],
            > 1 => [new Ambiguous(text, fits)],
            _ => null,
        };
    }

    // A short token is a cluster of options, one per letter: "-qv" is "-q -v". An option that takes a
    // value ends the cluster and takes the rest as its value ("-dDSN", "-d=DSN", "-dx y") — or, when
    // nothing follows, the token after it, which is left to the caller. A switch followed by "=" or by
    // "-" is given a value it does not take: the cluster is read to be refused, and the options before
    // the fault in it are not acted on. A first letter that names no option means the token names none.
    private static List<Token>? ReadShort(string text)
    {
        var tokens = new List<Token>();
        var rest = text[1..];                         // the letters after the dash
        while (true)
        {
            var option = Array.Find(Options, o => o.Short == rest[0]);
            if (option is null)
            {
                if (tokens.Count == 0)
                {
                    return null;
                }
                // The rest of the cluster names no option, and is not looked at again.
                tokens.Add(new Unknown("-" + rest));
                return tokens;
            }
            var tail = rest[1..];
            if (option.TakesValue)
            {
                tokens.Add(new Given(option, Attached(tail)));
                return tokens;
            }
            if (tail.Length > 0 && tail[0] is '=' or '-')
            {
                return [new Refused(TakesNoValue(option))];
            }
            tokens.Add(new Given(option, null));
            if (tail.Length == 0)
            {
                return tokens;
            }
            rest = tail;
        }
    }

    // The value attached to a short option: after "=" when there is one; none when nothing follows.
    private static string? Attached(string tail) => tail.Length == 0 ? null : tail[0] == '=' ? tail[1..] : tail;

    private static string ExpectsValue(Option option) => $"{option.Long} expects a value";

    private static string TakesNoValue(Option option) => $"{option.Long} takes no value";

    private static Option For(Opt opt) => Array.Find(Options, o => o.Opt == opt)
        ?? throw new InvalidOperationException($"{opt} is not an option.");

    // A token as a refusal names it: quoted like any other user value, so that a quote or a line
    // break in it arrives escaped.
    private static string Quote(string text) => Layout.Quote(text);

    private enum Opt
    {
        Help,
        Version,
        Quiet,
        Verbose,
        Database,
        User,
        Role,
        Charset,
        Isolation,
        FallbackCharset,
        ConfigPath,
        Out,
        Layout,
        PrintLayout,
        AllowPartial,
        Force,
        Type,
        Include,
        Exclude,
        List,
    }

    private sealed record Option(Opt Opt, string Long, char? Short, bool TakesValue, (string Noun, string[] Values)? Choice = null);
}
