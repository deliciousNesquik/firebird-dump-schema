namespace FbDump;

/// <summary>
/// One statement of a file and how it must be terminated: (<see cref="Sql"/>, <see cref="Psql"/>).
/// <c>fb_dump/render.py</c> spells this <c>tuple[str, bool]</c>.
/// </summary>
/// <param name="Sql">Statement text without terminator; the catalog may still leave a stray one at the end.</param>
/// <param name="Psql">True -> the body ends with a SET TERM terminator instead of <c>;</c>.</param>
public readonly record struct Statement(string Sql, bool Psql);

/// <summary>
/// Turns a file's statements into runnable <c>isql</c> text.
/// The catalog returns statements without terminators and without <c>SET TERM</c>; both are added here.
/// Consecutive PSQL statements share one <c>SET TERM</c> block; everything else ends with <c>;</c>.
/// A statement starting with <c>--</c> is a comment and is emitted verbatim.
/// Line-for-line port of <c>fb_dump/render.py</c>. The result is a byte-parity artifact: it joins
/// with explicit <c>\n</c> (never <see cref="Environment.NewLine"/>) and strips exactly what
/// Python's <c>strip()</c> strips.
/// </summary>
public static class Renderer
{
    // Candidates for the PSQL terminator, in preference order. A body may legally contain '^' inside
    // a string literal or a comment, which would end the statement early, so the terminator is chosen
    // per document from characters the bodies lack.
    const string Terminators = "^~@#!%";

    /// <summary>Drops the terminator the catalog sometimes leaves at the end of a body.</summary>
    static string StripTerminator(string text)
    {
        text = RStrip(text);
        return text.Length > 0 && Terminators.Contains(text[^1]) ? RStrip(text[..^1]) : text;
    }

    /// <summary>The first candidate that no PSQL body contains; <c>^</c> again when the bodies hold all six.</summary>
    static char Terminator(List<Statement> statements)
    {
        var bodies = string.Concat(statements.Where(s => s.Psql).Select(s => StripTerminator(s.Sql)));
        return Terminators.FirstOrDefault(c => !bodies.Contains(c), Terminators[0]);
    }

    /// <summary>True if a trailing <c>--</c> comment would swallow a terminator on the same line.</summary>
    static bool EndsInLineComment(string text)
    {
        var last = text[(text.LastIndexOf('\n') + 1)..];
        var comment = last.IndexOf("--", StringComparison.Ordinal);
        return comment >= 0 && last.AsSpan(0, comment).Count('\'') % 2 == 0;
    }

    /// <summary>Turns one file's statements into text; every statement ends with a single <c>\n</c>.</summary>
    public static string Render(IEnumerable<Statement> statements)
    {
        var items = statements.ToList();
        var term = Terminator(items);
        var output = new List<string>();
        var inPsql = false;
        foreach (var (sql, psql) in items)
        {
            var text = Strip(sql);
            if (text.Length == 0)
            {
                continue;
            }

            if (text.StartsWith("--", StringComparison.Ordinal))
            {
                if (inPsql)
                {
                    output.Add($"SET TERM ; {term}");
                    output.Add("");
                    inPsql = false;
                }

                output.Add(text);
                output.Add("");
                continue;
            }

            if (psql && !inPsql)
            {
                output.Add($"SET TERM {term} ;");
                output.Add("");
                inPsql = true;
            }
            else if (!psql && inPsql)
            {
                output.Add($"SET TERM ; {term}");
                output.Add("");
                inPsql = false;
            }

            if (psql)
            {
                // The terminator sits on its own line: a body ending in a line comment would otherwise swallow it.
                output.Add(StripTerminator(text));
                output.Add(term.ToString());
                output.Add("");
            }
            else
            {
                var body = RStrip(text.TrimEnd(';'));
                if (EndsInLineComment(body))
                {
                    output.Add(body);
                    output.Add(";");
                    output.Add("");
                }
                else
                {
                    output.Add(body + ";");
                    output.Add("");
                }
            }
        }

        if (inPsql)
        {
            output.Add($"SET TERM ; {term}");
            output.Add("");
        }

        return string.Join("\n", output);
    }

    // Python's str.strip()/rstrip() also remove U+001C..U+001F; char.IsWhiteSpace does not count them,
    // so the built-in Trim()/TrimEnd() would leave those four on a body and break byte parity.

    /// <summary>Python <c>str.strip()</c>.</summary>
    static string Strip(string text)
    {
        text = RStrip(text);
        var start = 0;
        while (start < text.Length && IsPythonWhitespace(text[start]))
        {
            start++;
        }

        return start == 0 ? text : text[start..];
    }

    /// <summary>Python <c>str.rstrip()</c>.</summary>
    static string RStrip(string text)
    {
        var end = text.Length;
        while (end > 0 && IsPythonWhitespace(text[end - 1]))
        {
            end--;
        }

        return end == text.Length ? text : text[..end];
    }

    static bool IsPythonWhitespace(char c) => char.IsWhiteSpace(c) || c is >= '\u001C' and <= '\u001F';
}
