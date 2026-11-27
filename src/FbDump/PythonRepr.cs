using System.Globalization;
using System.Text;

namespace FbDump;

/// <summary>
/// Python's <c>repr()</c>, which fb-dump 1.x built its layout messages with: 'text' — double quotes
/// only when the text has a single quote and no double one — True/False, 1.0 for floats, None, and
/// {'k': v} / [a, b] for the containers. stderr is not an artifact, so this follows Python as far as
/// is cheap: control characters are escaped, other non-printable Unicode is not.
/// </summary>
internal static class PythonRepr
{
    public static string Of(object? value)
    {
        switch (value)
        {
            case null:
                return "None";
            case string text:
                return Text(text);
            case bool b:
                return b ? "True" : "False";
            case long n:
                return n.ToString(CultureInfo.InvariantCulture);
            case double d:
                return Float(d);
            case IEnumerable<KeyValuePair<string, object>> table:
                return "{" + string.Join(", ", table.Select(pair => Text(pair.Key) + ": " + Of(pair.Value))) + "}";
            case System.Collections.IEnumerable sequence:
                return "[" + string.Join(", ", sequence.Cast<object?>().Select(Of)) + "]";
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? value.GetType().Name;
        }
    }

    /// <summary>Python's repr of a tuple of strings, as tomllib names key paths: ('dirs',), ('a', 'b').</summary>
    public static string Tuple(string[] items) =>
        "(" + string.Join(", ", items.Select(Text)) + (items.Length == 1 ? "," : "") + ")";

    public static string Text(string value)
    {
        var quote = value.Contains('\'') && !value.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder(value.Length + 2);
        sb.Append(quote);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    if (c == quote)
                    {
                        sb.Append('\\').Append(quote);
                    }
                    else if (c < ' ' || c == 0x7f)
                    {
                        sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append(quote);
        return sb.ToString();
    }

    private static string Float(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }
        if (double.IsInfinity(value))
        {
            return value < 0 ? "-inf" : "inf";
        }
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        if (!text.Contains('.') && !text.Contains('E'))
        {
            text += ".0"; // repr(2.0) is "2.0", not "2"
        }
        return text.ToLowerInvariant();
    }
}
