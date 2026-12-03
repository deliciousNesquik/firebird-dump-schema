using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Tomlyn.Serialization;
using Tomlyn.Syntax;

namespace FirebirdDumpSchema;

/// <summary>
/// The metadata for reading a layout document into a <see cref="TomlTable"/> — generated at compile time
/// from the attribute, so that nothing in the reader depends on reflection and it survives NativeAOT.
/// </summary>
[TomlSerializable(typeof(TomlTable))]
internal sealed partial class LayoutTomlContext : TomlSerializerContext;

/// <summary>
/// TOML text as a <see cref="TomlTable"/>, or a <see cref="LayoutException"/> saying what is wrong with
/// the text and where. Tomlyn does the reading, and its verdict is the standard: the document is parsed
/// and validated as a whole first — its syntax and its duplicate keys; the first error is reported with
/// its line and column — and only then are its values read into the table, which keeps the document's
/// key order.
/// A refusal is one line that names no type of the library, and every position in it is counted from
/// one, whether it is appended here or quoted from the parser's own message.
/// </summary>
internal static class LayoutToml
{
    /// <exception cref="LayoutException">The text is not valid TOML, or the reader cannot take it.</exception>
    public static TomlTable Parse(string toml, string source)
    {
        try
        {
            var syntax = SyntaxParser.Parse(toml, sourceName: null, validate: true);
            if (syntax.HasErrors)
            {
                var error = syntax.Diagnostics.First(diagnostic => diagnostic.Kind == DiagnosticMessageKind.Error);
                // Tomlyn keeps its messages on one line (a multi-line definition is quoted with a newline
                // symbol); one of them ends in a stray space.
                throw new LayoutException($"{source}: {error.Message.Trim()} {Spot.At(error.Span.Start)}");
            }
            return TomlSerializer.Deserialize<TomlTable>(toml, LayoutTomlContext.Default.TomlTable)
                ?? throw new LayoutException($"{source}: the document is not a table");
        }
        catch (ArgumentOutOfRangeException)
        {
            // The lexer reads the digits of a "\u" or "\U" escape — or the character after a backslash —
            // without checking that the text still has them, and throws this instead of reporting a
            // diagnostic when the end of the text cuts the escape off.
            throw new LayoutException($"{source}: {Located("unterminated string or escape sequence", Spot.CutOffEscape(toml))}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not LayoutException)
        {
            // Anything else the library throws on a user's file is a refusal of that file, never a crash.
            throw new LayoutException($"{source}: {Refusal(ex)}", ex);
        }
    }

    /// <summary>The text, followed by the position when there is one.</summary>
    private static string Located(string text, Spot? spot) => spot is null ? text : $"{text} {spot}";

    // What an exception of the library says as a refusal. The exception closest to the cause says what went
    // wrong — a converter wraps the exception of the value it was reading in a message that names the
    // converter and its target type — and the last of them that names a position says where, which is where
    // the reader stopped. Of the message only its first line and its first sentence are quoted: the rest is
    // advice to the program ("Change … to allow …").
    private static string Refusal(Exception exception)
    {
        Spot? spot = null;
        string message;
        for (var cause = exception; ; cause = cause.InnerException!)
        {
            if (cause is TomlException toml)
            {
                if (Spot.Of(toml) is { } where)
                {
                    spot = where;
                }
                // A diagnostic is the message without the position the exception puts in front of it.
                message = toml.Diagnostics is { Count: > 0 } diagnostics ? diagnostics[0].Message : toml.Message;
            }
            else
            {
                message = cause.Message;
            }
            if (cause.InnerException is null)
            {
                break;
            }
        }

        var line = message.Split('\n')[0].Trim();
        var sentenceEnd = line.IndexOf(". ", StringComparison.Ordinal);
        if (sentenceEnd >= 0)
        {
            line = line[..(sentenceEnd + 1)];
        }
        return Located(line, spot);
    }

    /// <summary>
    /// A place in a document as a refusal names it: the line and the column, both counted from one as an
    /// editor counts them.
    /// </summary>
    private readonly record struct Spot(int Line, int Column)
    {
        public override string ToString() => $"(line {Line}, column {Column})";

        /// <summary>A position of the parser, which counts both from zero.</summary>
        public static Spot At(TextPosition position) => new(position.Line + 1, position.Column + 1);

        /// <summary>Where a <see cref="TomlException"/> says it happened, or null when it does not say.</summary>
        public static Spot? Of(TomlException exception) =>
            exception.Line is { } line && exception.Column is { } column ? new Spot(line, column) : null;

        /// <summary>
        /// The start of the escape sequence that the end of <paramref name="text"/> cuts off, or null when
        /// the text does not end in one: a lone backslash, or <c>\u</c>/<c>\U</c> with fewer hexadecimal
        /// digits than the escape takes.
        /// </summary>
        public static Spot? CutOffEscape(string text)
        {
            // Nothing in such an escape is a backslash and the text ends with it, so it starts at the last one.
            var start = text.LastIndexOf('\\');
            if (start < 0 || !IsCutOff(text.AsSpan(start + 1)))
            {
                return null;
            }

            // Counted as the parser counts: a line ends at "\n", and every other character is one column —
            // a surrogate pair counts as one, and the "\r" of a "\r\n" as the last of its line.
            var line = 1;
            var column = 1;
            foreach (var rune in text.AsSpan(0, start).EnumerateRunes())
            {
                if (rune.Value == '\n')
                {
                    line++;
                    column = 1;
                }
                else
                {
                    column++;
                }
            }
            return new Spot(line, column);
        }

        // Whether what follows the backslash is cut off: an escape marker and no more digits than the
        // escape takes. The bound is inclusive, so a complete escape matches too — but the lexer never
        // throws on one: on the throw path the digits are always fewer than the escape takes. (Whenever
        // the lexer throws, the digits are hexadecimal: a wrong one is a diagnostic instead.)
        private static bool IsCutOff(ReadOnlySpan<char> rest) =>
            rest.Length == 0 || (rest[0] is 'u' or 'U' && rest.Length <= (rest[0] == 'u' ? 5 : 9));
    }
}
