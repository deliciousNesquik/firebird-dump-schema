using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Tomlyn.Serialization;
using Tomlyn.Syntax;

namespace FbDump;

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
                throw new LayoutException($"{source}: {error.Message.Trim()} (line {error.Span.Start.Line + 1}, column {error.Span.Start.Column + 1})");
            }
            return TomlSerializer.Deserialize<TomlTable>(toml, LayoutTomlContext.Default.TomlTable)
                ?? throw new LayoutException($"{source}: the document is not a table");
        }
        catch (ArgumentOutOfRangeException)
        {
            // Tomlyn 2.11 throws this instead of reporting a diagnostic when a "\u" or "\U" escape runs
            // off the end of the input.
            throw new LayoutException($"{source}: unterminated string or escape sequence");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not LayoutException)
        {
            // Anything else the library throws on a user's file is a refusal of that file, never a crash.
            // The first line of its message, to keep the refusal on one line like every other.
            throw new LayoutException($"{source}: {ex.Message.Split('\n')[0].TrimEnd()}", ex);
        }
    }
}
