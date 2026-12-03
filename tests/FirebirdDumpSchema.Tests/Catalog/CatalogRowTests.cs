using System.Text;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="CatalogRow"/>: the captured values of one catalog row. Text of a raw BLOB is decoded
/// strictly in the connection's character set — undecodable bytes are a <see cref="CatalogCharsetException"/>
/// naming the column — while the provider's own strings pass through untouched; NULL reads as null, and a
/// column the query did not select is refused rather than read as null.
/// </summary>
public class CatalogRowTests
{
    static readonly Encoding StrictUtf8 = CatalogConnectionFactory.Strict(CatalogConnectionFactory.EncodingFor("UTF8"));
    static readonly Encoding Strict1251 = CatalogConnectionFactory.Strict(CatalogConnectionFactory.EncodingFor("WIN1251"));

    static CatalogRow Utf8(params (string Column, object? Value)[] cells) => new("UTF8", StrictUtf8, cells);

    // -- Text --

    [Fact]
    public void Text_decodes_raw_bytes_strictly()
    {
        var row = Utf8(("RDB$DESCRIPTION", "Заметка"u8.ToArray()));
        Assert.Equal("Заметка", row.Text("RDB$DESCRIPTION"));
    }

    [Fact]
    public void Text_decodes_in_the_connections_character_set()
    {
        var row = new CatalogRow("WIN1251", Strict1251, ("RDB$DESCRIPTION", new byte[] { 0xC7, 0xE0, 0xEC, 0xE5, 0xF2, 0xEA, 0xE0 }));
        Assert.Equal("Заметка", row.Text("RDB$DESCRIPTION"));
    }

    [Fact]
    public void Text_throws_CatalogCharsetException_on_undecodable_bytes()
    {
        var row = Utf8(("RDB$DESCRIPTION", new byte[] { 0x41, 0xFF, 0x42 }));
        var ex = Assert.Throws<CatalogCharsetException>(() => row.Text("RDB$DESCRIPTION"));
        Assert.Equal("RDB$DESCRIPTION", ex.Column);
        Assert.IsType<DecoderFallbackException>(ex.InnerException);
        Assert.Equal("column \"RDB$DESCRIPTION\" is not UTF8 text: Unable to translate bytes [FF] at index 1 from specified code page to Unicode.", ex.Message);
    }

    [Fact]
    public void Text_names_the_column_and_the_character_set_as_the_user_spelled_it()
    {
        // The character set, not the .NET encoding underneath it (UNICODE_FSS is UTF-8): the message is what the
        // fallback warning quotes, and the user chose by that name.
        var row = new CatalogRow("UNICODE_FSS", StrictUtf8, ("RDB$PROCEDURE_SOURCE", new byte[] { 0xFF }));
        var ex = Assert.Throws<CatalogCharsetException>(() => row.Text("RDB$PROCEDURE_SOURCE"));
        Assert.Equal("RDB$PROCEDURE_SOURCE", ex.Column);
        Assert.StartsWith("column \"RDB$PROCEDURE_SOURCE\" is not UNICODE_FSS text: ", ex.Message);
    }

    [Fact]
    public void Strict_decoding_never_throws_in_a_single_byte_character_set_ASCII_excepted()
    {
        // A platform fact the fallback detection has to be designed around: .NET's code-page decoders map every
        // byte of a single-byte set — the undefined ones too, to U+0080..U+009F or a best fit — where Python's
        // codecs raise (cp1251 byte 0x98). CatalogCharsetException from a single-byte connection can therefore
        // only ever come from ASCII, which has no bytes above 0x7F. The multi-byte sets are the ones that can
        // fail; each of them fails on at least one single byte, so the line is real.
        string[] multiByte = ["UNICODE_FSS", "UTF8", "SJIS_0208", "EUCJ_0208", "ISO2022-JP", "KSC_5601", "BIG_5", "GB_2312"];
        foreach (var charset in CatalogConnectionFactory.Charsets)
        {
            var row = new CatalogRow(charset, CatalogConnectionFactory.Strict(CatalogConnectionFactory.EncodingFor(charset)),
                Enumerable.Range(0, 256).Select(b => ($"B{b}", (object?)new byte[] { (byte)b })).ToArray());
            var failing = Enumerable.Range(0, 256).Where(b => Fails(row, $"B{b}")).ToArray();
            if (multiByte.Contains(charset, StringComparer.Ordinal))
            {
                Assert.NotEmpty(failing);
            }
            else if (charset == "ASCII")
            {
                Assert.Equal(Enumerable.Range(0x80, 0x80), failing);
            }
            else
            {
                Assert.Empty(failing);
            }
        }

        static bool Fails(CatalogRow row, string column)
        {
            try
            {
                _ = row.Text(column);
                return false;
            }
            catch (CatalogCharsetException)
            {
                return true;
            }
        }
    }

    [Fact]
    public void Text_passes_the_providers_strings_through()
    {
        // Already decoded by the provider, replacement character included: that is its verdict, not ours to re-decode.
        var row = Utf8(("RDB$RELATION_NAME", "T\uFFFDX"));
        Assert.Equal("T\uFFFDX", row.Text("RDB$RELATION_NAME"));
    }

    [Fact]
    public void Text_refuses_a_value_that_is_not_text()
    {
        var row = Utf8(("RDB$RELATION_TYPE", 4));
        var ex = Assert.Throws<InvalidOperationException>(() => row.Text("RDB$RELATION_TYPE"));
        Assert.Equal("column \"RDB$RELATION_TYPE\" is Int32, not text", ex.Message);
    }

    // -- NULL and missing columns --

    [Fact]
    public void Null_reads_as_null_in_every_accessor()
    {
        var row = Utf8(("N", null));
        Assert.Null(row.Text("N"));
        Assert.Null(row.Short("N"));
        Assert.Null(row.Int("N"));
        Assert.Null(row.Long("N"));
        Assert.Null(row.Bytes("N"));
    }

    [Fact]
    public void Has_tells_whether_the_query_selected_the_column()
    {
        // A NULL is a selected column: the accessors' null says that, Has says whether there is a column at all.
        var row = Utf8(("RDB$RELATION_NAME", null));
        Assert.True(row.Has("RDB$RELATION_NAME"));
        Assert.False(row.Has("RDB$RELATION_TYPE"));
    }

    [Fact]
    public void An_accessor_refuses_a_column_the_query_did_not_select()
    {
        var row = Utf8(("RDB$RELATION_TYPE", 0), ("RDB$RELATION_NAME", "T"));
        var ex = Assert.Throws<ArgumentException>(() => row.Text("RDB$FOO"));
        Assert.Equal("no column \"RDB$FOO\" in the row; it has RDB$RELATION_NAME, RDB$RELATION_TYPE", ex.Message);
        Assert.Throws<ArgumentException>(() => row.Int("RDB$FOO"));
    }

    // -- numbers and bytes --

    [Fact]
    public void Number_accessors_convert_between_the_integral_types()
    {
        // The catalog's counts and flags are SMALLINT, INTEGER and BIGINT; a reader asks for the width it wants.
        var row = new CatalogRow("UTF8", StrictUtf8, ("S", (short)7), ("I", 7), ("B", 7L));
        Assert.Equal(((short?)7, (int?)7, (long?)7), (row.Short("S"), row.Int("S"), row.Long("S")));
        Assert.Equal(((int?)7, (long?)7), (row.Int("I"), row.Long("I")));
        Assert.Equal((int?)7, row.Int("B"));
    }

    [Fact]
    public void Number_accessors_read_numbers_from_text_invariantly()
    {
        var row = Utf8(("N", "7"));
        Assert.Equal(7, row.Int("N"));
    }

    [Fact]
    public void Number_accessors_refuse_what_does_not_fit_or_parse()
    {
        var row = Utf8(("BIG", 5_000_000_000L), ("T", "x"));
        Assert.Throws<OverflowException>(() => row.Int("BIG"));
        Assert.Throws<FormatException>(() => row.Int("T"));
    }

    [Fact]
    public void Bytes_returns_the_raw_bytes()
    {
        byte[] bytes = [0x00, 0xFF];
        var row = Utf8(("B", bytes));
        Assert.Same(bytes, row.Bytes("B"));
    }

    [Fact]
    public void Bytes_refuses_the_providers_strings()
    {
        var row = Utf8(("NAME", "T"));
        Assert.Equal("column \"NAME\" is String, not bytes", Assert.Throws<InvalidOperationException>(() => row.Bytes("NAME")).Message);
    }
}
