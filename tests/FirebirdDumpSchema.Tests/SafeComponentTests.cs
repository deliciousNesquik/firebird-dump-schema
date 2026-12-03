namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Layout.SafeComponent"/>: unsafe characters become '_', trailing dots and spaces are
/// dropped, Windows reserved stems get a '_' suffix, and everything else passes through as it is.
/// </summary>
public class SafeComponentTests
{
    [Theory]
    [InlineData("a/b", "a_b")]            // POSIX separator
    [InlineData("a\\b", "a_b")]           // Windows separator
    [InlineData("a:b", "a_b")]            // drive-letter colon
    [InlineData("x..", "x")]              // trailing dots dropped
    [InlineData(" ", "_")]                // whitespace-only → '_'
    [InlineData("con.sql", "con.sql_")]   // the '_' suffix goes to the END of the component, not before the extension
    [InlineData("CON", "CON_")]
    [InlineData("COM1", "COM1_")]
    [InlineData("a\u0001b", "a_b")]       // control chars → '_'
    [InlineData("  name  ", "name")]
    [InlineData("Таблица", "Таблица")]    // non-ASCII passes through untouched
    [InlineData("A:B*?", "A_B__")]
    [InlineData("com1", "com1_")]         // the stem check is case-insensitive
    [InlineData("Счёт", "Счёт")]
    [InlineData("x.", "x")]
    [InlineData("...", "_")]              // dots only: the trailing dots are dropped, and the empty result becomes '_'
    // U+001C..U+001F are control characters, not whitespace: the ends-trim leaves them and the
    // character mapping turns them into '_' like any other control character.
    [InlineData("\u001ca.", "_a")]
    [InlineData("\u001c\u001c.", "__")]
    // DEL (127) is not in the unsafe set and not < 32, so it passes through:
    [InlineData("a\u007fb", "a\u007fb")]
    public void Makes_a_name_safe_as_one_file_name_component(string raw, string expected) =>
        Assert.Equal(expected, Layout.SafeComponent(raw));

    [Fact]
    public void Braces_are_not_unsafe_and_pass_through()
    {
        // Braces are neither unsafe characters nor below 32: a name may carry template-looking text into
        // the file name (PathFor must not re-scan it).
        Assert.Equal("WEIRD{type}", Layout.SafeComponent("WEIRD{type}"));
        Assert.Equal("{name}.sql", Layout.SafeComponent("{name}.sql"));
    }
}
