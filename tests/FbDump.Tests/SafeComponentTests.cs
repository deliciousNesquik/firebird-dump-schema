namespace FbDump.Tests;

/// <summary>
/// Port parity of <see cref="Layout.SafeComponent"/> against
/// <c>fb_dump/layout.py::safe_component</c>: unsafe chars → '_', trailing dots/spaces dropped,
/// Windows reserved stems get a '_' suffix, non-ASCII passes through.
/// </summary>
public class SafeComponentTests
{
    [Theory]
    [InlineData("a/b", "a_b")]            // POSIX separator
    [InlineData("a\\b", "a_b")]           // Windows separator
    [InlineData("a:b", "a_b")]            // drive-letter colon
    [InlineData("x..", "x")]              // trailing dots dropped
    [InlineData(" ", "_")]                // whitespace-only → '_'
    [InlineData("con.sql", "con.sql_")]   // the '_' suffix goes to the END of the component (Python: safe += "_"),
                                          // not before the extension — verified against layout.py:89-90
    [InlineData("CON", "CON_")]
    [InlineData("COM1", "COM1_")]
    [InlineData("a\u0001b", "a_b")]       // control chars → '_'
    [InlineData("  name  ", "name")]
    [InlineData("Таблица", "Таблица")]    // non-ASCII passes through untouched
    // Parity with the Python suite (tests/test_layout.py::test_safe_component):
    [InlineData("A:B*?", "A_B__")]
    [InlineData("com1", "com1_")]         // the stem check is case-insensitive
    [InlineData("Счёт", "Счёт")]
    [InlineData("x.", "x")]
    [InlineData("...", "_")]              // dots-only: TrimEnd empties it, the empty→'_' fallback fires (layout.py:88)
    // U+001C..U+001F are whitespace for Python's str.strip() (but not for char.IsWhiteSpace):
    // they are trimmed before mapping, so "\u001ca." loses the leading char AND the trailing dot.
    [InlineData("\u001ca.", "a")]
    [InlineData("\u001c\u001c.", "_")]
    // DEL (127) is not in the unsafe set and not < 32, so it passes through:
    [InlineData("a\u007fb", "a\u007fb")]
    public void Matches_python_safe_component(string raw, string expected) =>
        Assert.Equal(expected, Layout.SafeComponent(raw));

    [Fact]
    public void Braces_are_not_unsafe_and_pass_through()
    {
        // layout.py:68 _UNSAFE_CHARS = '/\\:*?"<>|' contains no braces, and '{'/'}' are >= 32:
        // a name may carry template-looking text into the file name (PathFor must not re-scan it).
        Assert.Equal("WEIRD{type}", Layout.SafeComponent("WEIRD{type}"));
        Assert.Equal("{name}.sql", Layout.SafeComponent("{name}.sql"));
    }
}
