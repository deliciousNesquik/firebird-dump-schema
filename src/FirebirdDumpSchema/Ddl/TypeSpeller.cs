using System.Globalization;
using System.Text;

namespace FirebirdDumpSchema;

/// <summary>
/// The type of a domain, a column or a parameter as a declaration spells it — <c>CREATE DOMAIN</c>,
/// <c>CREATE TABLE</c>, a routine's header — from the raw codes <see cref="DataTypeInfo"/> carries. Every
/// type in the product is spelled here or through here (<see cref="UdfTypes"/> adds what the declaration of
/// a legacy UDF has of its own), so the names, the numeric rule and the character set rule are written once.
/// <list type="bullet">
/// <item><b>Names.</b> The Firebird 5.0.3 grammar's (<c>src/dsql/parse.y</c>): <c>SMALLINT</c>, <c>INTEGER</c>,
/// <c>BIGINT</c>, <c>INT128</c>, <c>BOOLEAN</c>, <c>FLOAT</c>, <c>DOUBLE PRECISION</c>, <c>DATE</c>, <c>TIME</c>,
/// <c>TIMESTAMP</c>, <c>DECFLOAT(16|34)</c>, <c>TIME WITH TIME ZONE</c>, <c>TIMESTAMP WITH TIME ZONE</c>,
/// <c>CHAR(n)</c>, <c>VARCHAR(n)</c> and <c>BLOB</c>. <c>TIME</c> and <c>TIMESTAMP</c> are written without
/// <c>WITHOUT TIME ZONE</c>, which is what they are by default. Code 35 is written <c>TIMESTAMP</c> in a
/// dialect-1 database as well: there <c>DATE</c> is a timestamp, and an explicit <c>TIMESTAMP</c> names the
/// same type under both dialects — the spelling needs no dialect.</item>
/// <item><b>Scaled integers.</b> A <c>NUMERIC(p,s)</c> or <c>DECIMAL(p,s)</c> — sub-type 1 or 2 of
/// <c>SMALLINT</c>, <c>INTEGER</c>, <c>BIGINT</c> or <c>INT128</c> — is spelled by its precision and scale where
/// the engine kept a precision. Zero, and null, are what a database that predates the column has, not a
/// precision: the type is then spelled by its storage type's own width — 4, 9, 18, 38, and 15 for the doubles
/// of a dialect-1 database — <c>NUMERIC</c> or <c>DECIMAL</c> as its sub-type says, as for a kept precision.
/// That is isql's rule (which writes <c>NUMERIC</c> whatever the sub-type), carried to the two wide integers
/// isql had no need of and to the sub-type.</item>
/// <item><b>Character types.</b> The length is in characters (<c>RDB$CHARACTER_LENGTH</c>), or the bytes over
/// the character set's width where the catalog has none. <c>CHARACTER SET</c> is written only when the set is
/// not the database's default (<see cref="DdlContext.SpellsCharacterSet"/>). A <c>BINARY(n)</c> or
/// <c>VARBINARY(n)</c> of Firebird 4 and later is a <c>CHAR(n)</c> or <c>VARCHAR(n)</c> in the OCTETS character
/// set (<c>binary_character_type</c> of the grammar) and is spelled that way, which restores on Firebird 3
/// too, where <c>BINARY(n)</c> does not exist.</item>
/// <item><b>Collation.</b> <see cref="Collation"/> writes <c>COLLATE name</c> for a character type or a
/// text BLOB (<see cref="TakesCollation"/>) unless the collation is the character set's current default —
/// and <c>ALTER CHARACTER SET … SET DEFAULT COLLATION</c> changes that.</item>
/// <item><b>BLOB.</b> Bare <c>BLOB</c> is what the engine makes of the word alone: sub-type 0, segment size 80
/// and the database's character set (<c>blob_subtype</c> and <c>blob_segsize</c> of the grammar). Each clause —
/// <c>SUB_TYPE n</c>, <c>SEGMENT SIZE n</c>, <c>CHARACTER SET x</c> — is written when the catalog says otherwise,
/// in the grammar's order. A binary BLOB has no character set to carry.</item>
/// <item><b>Arrays.</b> The bounds of each dimension, <c>[lower:upper, …]</c>, after the element type and before
/// the character set, as the grammar takes them (<c>array_type</c>). A field that has dimensions but no bounds in
/// the catalog cannot be spelled and fails: no bounds are made up.</item>
/// <item><b>30 and 31.</b> <c>blr_ex_time_tz</c> and <c>blr_ex_timestamp_tz</c> are <c>TIME</c> and
/// <c>TIMESTAMP WITH TIME ZONE</c> in their extended form. The grammar has them as the targets of
/// <c>SET BIND … TO EXTENDED …</c> alone, never as a declared type, so no declaration stores them; they are
/// spelled like 28 and 29, the SQL types they are.</item>
/// </list>
/// </summary>
internal static class TypeSpeller
{
    // RDB$FIELD_TYPE -> the bare name of a type that takes no clause after it. The character types and the
    // BLOB take clauses after theirs; a code that is not here is no type a declaration spells.
    static readonly Dictionary<int, string> Names = new()
    {
        [7] = "SMALLINT", [8] = "INTEGER", [16] = "BIGINT", [26] = "INT128", [23] = "BOOLEAN", [10] = "FLOAT",
        [27] = "DOUBLE PRECISION", [12] = "DATE", [13] = "TIME", [35] = "TIMESTAMP",
        [28] = "TIME WITH TIME ZONE", [30] = "TIME WITH TIME ZONE",
        [29] = "TIMESTAMP WITH TIME ZONE", [31] = "TIMESTAMP WITH TIME ZONE",
        [24] = "DECFLOAT(16)", [25] = "DECFLOAT(34)",
        [14] = "CHAR", [37] = "VARCHAR", [261] = "BLOB",
    };

    /// <summary><c>RDB$FIELD_TYPE</c> of <c>CHAR</c>.</summary>
    public const int Text = 14;

    /// <summary><c>RDB$FIELD_TYPE</c> of <c>VARCHAR</c>.</summary>
    public const int Varying = 37;

    /// <summary><c>RDB$FIELD_TYPE</c> of <c>BLOB</c>.</summary>
    public const int Blob = 261;

    /// <summary><c>RDB$FIELD_SUB_TYPE</c> of a text BLOB: the one BLOB that is a character type — it has a character set, and a declaration of it may name a collation.</summary>
    public const int TextBlobSubType = 1;

    // RDB$FIELD_SUB_TYPE of a scaled integer: 1 NUMERIC, 2 DECIMAL. Named for what they are: a bare
    // `Decimal` in a pattern is taken for the type System.Decimal.
    const int NumericSubType = 1, DecimalSubType = 2;

    // What the engine makes of the word BLOB alone.
    const int DefaultBlobSubType = 0, DefaultSegmentSize = 80;

    /// <summary>
    /// Whether a declaration of the type takes a <c>COLLATE</c> clause: the character types, and a text BLOB.
    /// The grammar's <c>collate_clause</c> closes every column definition and every domain clause whatever
    /// the type (<c>column_def</c>, <c>domain_clause</c>), and the catalog keeps the collation id of exactly
    /// these: a text BLOB is given its character set and its collation, a binary BLOB neither
    /// (<c>DdlNodes.epp</c>, where a blob of sub-type <c>isc_blob_text</c> is handed both). A collation
    /// number on any other type is catalog garbage and is never resolved — the type has no character set
    /// to resolve it in — so <see cref="Collation"/> is asked only of a type this says yes to.
    /// </summary>
    public static bool TakesCollation(DataTypeInfo type) =>
        type.FieldType is Text or Varying || (type.FieldType == Blob && type.FieldSubType == TextBlobSubType);

    /// <summary>
    /// The type as a declaration spells it, arrays included. <paramref name="owner"/> names the domain, the
    /// column or the parameter in a failure's message.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The type is one no declaration spells, a character type names a character set the snapshot does not
    /// have, or an array's bounds are not in the catalog.
    /// </exception>
    public static string Spell(DataTypeInfo type, DdlContext ctx, string owner)
    {
        var sb = new StringBuilder(Bare(type) ?? throw NoSpelling(owner, type.FieldType));
        CharacterSetRecord? set;
        if (type.FieldType is Text or Varying)
        {
            set = CharacterSet(type, ctx, owner);
            AppendLength(sb, type, set);
        }
        else if (type.FieldType == Blob)
        {
            if (type.FieldSubType != DefaultBlobSubType)
            {
                sb.Append(" SUB_TYPE ").Append(Num(type.FieldSubType));
            }
            if (type.SegmentLength is int segment && segment != DefaultSegmentSize)
            {
                sb.Append(" SEGMENT SIZE ").Append(Num(segment));
            }
            // A text BLOB's character set is the catalog's to carry; a binary one has none.
            set = ctx.CharacterSet(type.CharacterSetId);
        }
        else
        {
            set = null;
        }
        AppendBounds(sb, type, owner);
        if (set is not null)
        {
            AppendCharacterSet(sb, set, ctx);
        }
        return sb.ToString();
    }

    /// <summary>
    /// The type without its clauses and without its array: <c>NUMERIC(p,s)</c> or <c>DECIMAL(p,s)</c> for a
    /// scaled integer the engine kept the precision of, else its name — or null for a code no declaration spells.
    /// </summary>
    public static string? Bare(DataTypeInfo type)
    {
        if ((type.FieldPrecision is int precision) && precision > 0
            && (type.FieldSubType is NumericSubType or DecimalSubType)
            && (type.FieldType is 7 or 8 or 16 or 26))
        {
            return $"{Keyword(type)}({Num(precision)},{Num(-type.FieldScale)})";
        }
        return ScaledByWidth(type) ?? Names.GetValueOrDefault(type.FieldType);
    }

    // NUMERIC or DECIMAL as the sub-type says; a type that says nothing is NUMERIC.
    static string Keyword(DataTypeInfo type) =>
        type.FieldSubType == DecimalSubType ? "DECIMAL" : "NUMERIC";

    // A scaled type without a usable precision, by its storage type's own width — or null.
    static string? ScaledByWidth(DataTypeInfo type)
    {
        if (type.FieldScale >= 0)
        {
            return null;
        }
        var width = type.FieldType switch
        {
            7 => "4", 8 => "9", 16 => "18", 26 => "38", 27 => "15", _ => null,
        };
        return width is null ? null : $"{Keyword(type)}({width},{Num(-type.FieldScale)})";
    }

    /// <summary>
    /// The character set of a character type: the one its <c>RDB$CHARACTER_SET_ID</c> names, resolved
    /// through the context.
    /// </summary>
    /// <exception cref="InvalidOperationException">The snapshot has no character set with that id.</exception>
    public static CharacterSetRecord CharacterSet(DataTypeInfo type, DdlContext ctx, string owner) =>
        ctx.CharacterSet(type.CharacterSetId)
        ?? throw new InvalidOperationException($"{owner} names character set {Num(type.CharacterSetId)}, which the snapshot does not have");

    /// <summary><c>(n)</c>: the length in characters — the catalog's, else the bytes over the character set's width.</summary>
    public static void AppendLength(StringBuilder sb, DataTypeInfo type, CharacterSetRecord set) =>
        sb.Append('(').Append(Num(type.CharacterLength
            ?? (set.BytesPerCharacter is int width && width > 0 ? type.FieldLength / width : type.FieldLength))).Append(')');

    /// <summary><c> CHARACTER SET name</c> when the set is not the database's default; nothing otherwise.</summary>
    public static void AppendCharacterSet(StringBuilder sb, CharacterSetRecord set, DdlContext ctx)
    {
        if (ctx.SpellsCharacterSet(set))
        {
            sb.Append(" CHARACTER SET ").Append(Ident.Quote(set.Name, ctx.IsKeyword));
        }
    }

    /// <summary>
    /// <c> COLLATE name</c> for a character type whose collation is not its character set's default — and null
    /// when there is nothing to write: no collation (<paramref name="collationId"/> null), or the default.
    /// <paramref name="collationId"/> is the type's <c>RDB$COLLATION_ID</c>, the number of its collation within
    /// the character set <paramref name="characterSetId"/> — a domain's own, or a column's declared one — and is
    /// resolved to its name through the context; number 0 is the binary collation, named after its set.
    /// </summary>
    /// <remarks>
    /// The clause is left out only when the collation's name is the character set's
    /// <see cref="CharacterSetRecord.DefaultCollationName"/>: that is what a declaration without
    /// <c>COLLATE</c> gets when the statement is applied, and <c>ALTER CHARACTER SET … SET DEFAULT
    /// COLLATION</c> changes it. The binary collation is the default only while nobody has — the script
    /// applies that alter before any domain (<see cref="Phase.CharacterSet"/> comes before
    /// <see cref="Phase.Domain"/>), so after it a binary-collated domain must say so, or it would come back
    /// with the altered default. Where the default is not known nothing can be left out: the clause is written.
    /// </remarks>
    /// <param name="owner">Names the domain or the column in a failure's message; "a type" without one.</param>
    /// <exception cref="InvalidOperationException">The collation or the character set is not in the context.</exception>
    public static string? Collation(int? collationId, int characterSetId, DdlContext ctx, string? owner = null)
    {
        if (collationId is not int id)
        {
            return null;
        }
        var who = owner ?? "a type";
        var set = ctx.CharacterSet(characterSetId)
            ?? throw new InvalidOperationException($"{who} names character set {Num(characterSetId)}, which the snapshot does not have");
        // Number 0 is named after its character set — also where the snapshot has no collation row for it.
        var name = ctx.CollationById(id, characterSetId)?.Name
            ?? (id == 0 ? set.Name : null)
            ?? throw new InvalidOperationException(
                $"{who} names collation {Num(id)} of character set {Num(characterSetId)}, which the snapshot does not have");
        return set.DefaultCollationName is { Length: > 0 } defaultName && string.Equals(name, defaultName, StringComparison.Ordinal)
            ? null
            : " COLLATE " + Ident.Quote(name, ctx.IsKeyword);
    }

    // " [lower:upper, …]": the bounds of each dimension, in the order the record carries them.
    static void AppendBounds(StringBuilder sb, DataTypeInfo type, string owner)
    {
        if (type.Bounds is not { Count: > 0 } bounds)
        {
            if (type.Dimensions is int dimensions && dimensions > 0)
            {
                throw new InvalidOperationException(
                    $"{owner} is an array of {Num(dimensions)} dimension(s) that the catalog has no bounds for");
            }
            return;
        }
        if (type.Dimensions is int count && count != bounds.Count)
        {
            throw new InvalidOperationException(
                $"{owner} is an array of {Num(count)} dimension(s) but has bounds for {Num(bounds.Count)}");
        }
        sb.Append(" [").Append(string.Join(", ", bounds.Select(b => $"{Num(b.Lower)}:{Num(b.Upper)}"))).Append(']');
    }

    static InvalidOperationException NoSpelling(string owner, int fieldType) =>
        new($"{owner} has field type {Num(fieldType)}, which no declaration spells");

    /// <summary>Invariant digits: a number is written the same under every culture.</summary>
    public static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The same for a number the catalog may not have: NULL, as the catalog would say it.</summary>
    public static string Num(int? value) => value is int known ? Num(known) : "NULL";
}
