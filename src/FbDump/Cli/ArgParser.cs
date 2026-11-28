namespace FbDump;

/// <summary>
/// Turns a command line into <see cref="Args"/> with the semantics of Python's argparse — the reader
/// of the previous fb-dump — so that the scripts in use keep working:
/// <list type="bullet">
/// <item>a long option takes its value after a space or after <c>=</c>, and an unambiguous prefix of
/// its name stands for it (<c>--data</c> is <c>--database</c>);</item>
/// <item>short options cluster (<c>-qv</c> is <c>-q -v</c>), and one that takes a value also takes it
/// attached (<c>-dDSN</c>, <c>-d=DSN</c>);</item>
/// <item>object names are one contiguous stretch of tokens that are not options — before the options,
/// or after them when the command line starts with an option; a name past that stretch is
/// unrecognized;</item>
/// <item>the first <c>--</c> ends the options: every token after it is a name;</item>
/// <item>a repeated option takes its last value, and an empty value is no value;</item>
/// <item><c>-h</c>/<c>--help</c> and <c>--version</c> end the command line where they stand, and a
/// token that looks like an option but names none is reported after everything else;</item>
/// <item>a token that looks like a negative number, or that contains a space, is a name.</item>
/// </list>
/// A command line that cannot be read is refused with one <c>[ERROR]</c> line on the error writer.
/// </summary>
public static class ArgParser
{
    /// <summary>
    /// The values <c>--type</c> accepts, in the order a refusal lists them: every category under its
    /// key and under its aliases.
    /// </summary>
    public static readonly string[] TypeChoices =
    [
        "collation", "domain", "exception", "external-function", "external_function", "function", "generator",
        "index", "package", "proc", "procedure", "role", "sequence", "table", "trigger", "udf", "view",
    ];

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
        new(Opt.FallbackCharset, "--fallback-charset", null, true),
        new(Opt.Out, "--out", 'o', true),
        new(Opt.Layout, "--layout", null, true),
        new(Opt.PrintLayout, "--print-layout", null, false),
        new(Opt.AllowPartial, "--allow-partial", null, false),
        new(Opt.Force, "--force", null, false),
        new(Opt.Type, "--type", null, true, ("type", TypeChoices)),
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
        OutDir: null, Layout: null,
        PrintLayout: false, AllowPartial: false, Force: false, Type: null, List: false, Quiet: false, Verbose: false,
        Names: []);

    /// <summary>
    /// Parses the command line. A command line that cannot be read is reported as one
    /// <c>[ERROR]</c> line on <paramref name="err"/> and yields null.
    /// </summary>
    public static Args? Parse(string[] argv, TextWriter err)
    {
        try
        {
            return Read(argv);
        }
        catch (UsageException ex)
        {
            // The line Log.Error writes — to the writer this call was given, not to the process-wide
            // one, which a log level could also have muted.
            err.Write($"[ERROR] {ex.Message}\n");
            err.Flush();
            return null;
        }
    }

    private static Args Read(string[] argv)
    {
        var tokens = Tokenize(argv);
        var values = new Dictionary<Opt, string>();   // options with a value: the last one given
        var on = new HashSet<Opt>();                  // switches
        var names = new List<string>();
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
                case Given given when given.Option.Opt == Opt.Help:
                {
                    return Nothing with { Help = true };
                }
                case Given given when given.Option.Opt == Opt.Version:
                {
                    return Nothing with { Version = true };
                }
                case Given given when !given.Option.TakesValue:
                {
                    TurnOn(given, on);
                    break;
                }
                case Given given:
                {
                    var value = given.Value;
                    if (value is null)
                    {
                        // The value is the next token, and it has to be a name: an option, a token that
                        // looks like one, and the marker are none. (A cluster of short options has
                        // already been refused as a whole in that case.)
                        if (i + 1 >= tokens.Count || tokens[i + 1] is not Name next)
                        {
                            throw new UsageException(ExpectsValue(given.Option));
                        }
                        value = next.Text;
                        i++;
                    }
                    values[given.Option.Opt] = Checked(given.Option, value);
                    break;
                }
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
            OutDir: Value(Opt.Out),
            Layout: Value(Opt.Layout),
            PrintLayout: on.Contains(Opt.PrintLayout),
            AllowPartial: on.Contains(Opt.AllowPartial),
            Force: on.Contains(Opt.Force),
            Type: Value(Opt.Type),
            List: on.Contains(Opt.List),
            Quiet: on.Contains(Opt.Quiet),
            Verbose: on.Contains(Opt.Verbose),
            Names: names);

        // The last value given; an empty one is no value.
        string? Value(Opt opt) => values.TryGetValue(opt, out var value) && value.Length > 0 ? value : null;
    }

    // Turns a switch on — unless the switch it excludes is on already. A switch takes no value.
    private static void TurnOn(Given given, HashSet<Opt> on)
    {
        var option = given.Option;
        if (given.Value is not null)
        {
            throw new UsageException(TakesNoValue(option));
        }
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

    // What a token is once read: a name; the marker that ends the options; an option with the value
    // attached to it, if any; a token that looks like an option and names none — or several; or a
    // cluster of short options that cannot be read.
    private abstract record Token;
    private sealed record Name(string Text) : Token;
    private sealed record End : Token;
    private sealed record Unknown(string Text) : Token;
    private sealed record Ambiguous(string Text, IReadOnlyList<Option> Matches) : Token;
    private sealed record Given(Option Option, string? Value) : Token;
    private sealed record Refused(string Message) : Token;

    // Classifies every token on its own, except that the marker turns every token after it into a
    // name, and that a cluster of short options may need the token after it.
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
            }
            else if (text == "--")
            {
                afterEnd = true;
                tokens.Add(new End());
            }
            else if (IsName(text))
            {
                tokens.Add(new Name(text));
            }
            else if (text.StartsWith("--", StringComparison.Ordinal))
            {
                tokens.Add(ReadLong(text));
            }
            else
            {
                tokens.AddRange(ReadShort(text, i + 1 < argv.Length ? argv[i + 1] : null));
            }
        }
        return tokens;
    }

    // A token that is a name although it could be taken for an option: it has no leading dash, or is
    // just the dash; it starts like a negative number, or contains a space — neither of the two is
    // read as a misspelt option.
    private static bool IsName(string text) =>
        text.Length <= 1 || text[0] != '-' || text[1] is >= '0' and <= '9'
        || (text.Length > 2 && text[1] == '.' && text[2] is >= '0' and <= '9')
        || text.Contains(' ');

    // "--database", "--database=DSN", "--data" and "--data=DSN" all name --database; a prefix that
    // fits several options is ambiguous.
    private static Token ReadLong(string text)
    {
        var eq = text.IndexOf('=');
        var name = eq < 0 ? text : text[..eq];
        var value = eq < 0 ? null : text[(eq + 1)..];
        var exact = Array.Find(Options, o => o.Long == name);
        if (exact is not null)
        {
            return new Given(exact, value);
        }
        var fits = Options.Where(o => o.Long.StartsWith(name, StringComparison.Ordinal)).ToList();
        switch (fits.Count)
        {
            case 1:
                return new Given(fits[0], value);
            case > 1:
                return new Ambiguous(text, fits);
            // Not an option after all: with a space it is a name, as above; otherwise it names no option.
            default:
                return text.Contains(' ') ? new Name(text) : new Unknown(text);
        }
    }

    // "-qv" is "-q -v"; "-dDSN" and "-d=DSN" are "-d DSN"; the value of a "-d" on its own is the token
    // after it (next), which has to be a name. A cluster is read whole before any of its options is
    // acted on, so a fault in it refuses the cluster as one and the options before the fault are not
    // acted on: not even to be found at odds with an earlier option.
    private static List<Token> ReadShort(string text, string? next)
    {
        var tokens = new List<Token>();
        var rest = text[1..];                         // the letters after the dash
        while (true)
        {
            var option = Array.Find(Options, o => o.Short == rest[0]);
            if (option is null)
            {
                // What is left of the cluster names no option: the whole token if that is its first letter.
                tokens.Add(new Unknown(tokens.Count == 0 ? text : "-" + rest));
                return tokens;
            }
            var tail = rest[1..];
            if (option.TakesValue)
            {
                var value = Attached(tail);
                return value is null && (next is null || !IsName(next))
                    ? [new Refused(ExpectsValue(option))]
                    : [.. tokens, new Given(option, value)];
            }
            if (tail.StartsWith('='))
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
        Out,
        Layout,
        PrintLayout,
        AllowPartial,
        Force,
        Type,
        List,
    }

    private sealed record Option(Opt Opt, string Long, char? Short, bool TakesValue, (string Noun, string[] Values)? Choice = null);
}
