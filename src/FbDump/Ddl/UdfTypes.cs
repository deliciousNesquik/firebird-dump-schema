using System.Globalization;
using System.Text;

namespace FbDump;

/// <summary>
/// The type of a legacy UDF's argument and the way it is passed, as <c>DECLARE EXTERNAL FUNCTION</c>
/// spells them — the UDF dialect of the type names, which differs from a column's in three ways:
/// <list type="bullet">
/// <item><c>CSTRING(n)</c> exists here alone (field type 40);</item>
/// <item>a character type's length is in characters — <c>RDB$CHARACTER_LENGTH</c> — and only, where the
/// catalog has none, its bytes over the character set's width. <c>CHARACTER SET</c> is written when the set
/// is not the database's default, as for a domain;</item>
/// <item>an integer family type or a double with a negative scale is a <c>NUMERIC</c> or <c>DECIMAL</c>:
/// by precision and scale where the engine kept them, else by the storage type's own width (4, 9, 15).</item>
/// </list>
/// The mechanisms are the engine's own (<c>src/dsql/parse.y</c> of 5.0.3, <c>param_mechanism</c> and
/// <c>return_mechanism</c>): an input is passed by reference unless it says <c>BY DESCRIPTOR</c>,
/// <c>BY SCALAR_ARRAY</c> or <c>NULL</c> — <c>BY VALUE</c> is the return's alone — and a negative
/// <c>RDB$MECHANISM</c> is <c>FREE_IT</c> on the return. A BLOB is passed as the engine's blob structure,
/// mechanism 3, which no clause spells.
/// </summary>
internal static class UdfTypes
{
    // RDB$FIELD_TYPE -> the bare name of the type; the character types (14, 37, 40) and the BLOB take more after it.
    static readonly Dictionary<int, string> Names = new()
    {
        [7] = "SMALLINT", [8] = "INTEGER", [16] = "BIGINT", [26] = "INT128", [23] = "BOOLEAN", [10] = "FLOAT",
        [27] = "DOUBLE PRECISION", [12] = "DATE", [13] = "TIME", [35] = "TIMESTAMP", [28] = "TIME WITH TIME ZONE",
        [29] = "TIMESTAMP WITH TIME ZONE", [24] = "DECFLOAT(16)", [25] = "DECFLOAT(34)",
        [14] = "CHAR", [37] = "VARCHAR", [40] = "CSTRING", [261] = "BLOB",
    };

    const int Text = 14, Varying = 37, CString = 40, Blob = 261;

    /// <summary>
    /// The type of one argument or of the return value. <paramref name="owner"/> names the argument in a
    /// failure's message.
    /// </summary>
    /// <exception cref="InvalidOperationException">The type has no declaration spelling, or a character type names a character set the snapshot does not have.</exception>
    public static string Spell(DataTypeInfo type, DdlContext ctx, string owner)
    {
        if (!Names.TryGetValue(type.FieldType, out var name))
        {
            throw new InvalidOperationException($"{owner} has field type {Num(type.FieldType)}, which no external function declaration spells");
        }
        var sb = new StringBuilder();
        sb.Append(FixedPoint(type) ?? name);
        if (type.FieldType is Text or Varying or CString)
        {
            var set = ctx.CharacterSet(type.CharacterSetId)
                ?? throw new InvalidOperationException($"{owner} names character set {Num(type.CharacterSetId)}, which the snapshot does not have");
            sb.Append('(').Append(Num(Characters(type, set))).Append(')');
            AppendCharacterSet(sb, set, ctx);
        }
        else if (type.FieldType == Blob)
        {
            if (type.FieldSubType != 0)
            {
                sb.Append(" SUB_TYPE ").Append(Num(type.FieldSubType));
            }
            // A BLOB's character set is the catalog's to carry; it is written when it is there.
            if (ctx.CharacterSet(type.CharacterSetId) is { } set)
            {
                AppendCharacterSet(sb, set, ctx);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// How an argument is passed: the clause <c>RDB$MECHANISM</c> spells — nothing for a reference (the
    /// default, and the engine's blob structure), <c> BY VALUE</c> (0), <c> BY DESCRIPTOR</c> (2),
    /// <c> BY SCALAR_ARRAY</c> (4), <c> NULL</c> (5) — and <c> FREE_IT</c> when the value is negative.
    /// </summary>
    public static string Mechanism(int? mechanism)
    {
        if (mechanism is not int stored)
        {
            return "";
        }
        var clause = Math.Abs(stored) switch
        {
            0 => " BY VALUE",
            2 => " BY DESCRIPTOR",
            4 => " BY SCALAR_ARRAY",
            5 => " NULL",
            _ => "",
        };
        return stored < 0 ? clause + " FREE_IT" : clause;
    }

    // NUMERIC(p,s) or DECIMAL(p,s) with the precision the engine kept, else with the storage type's own
    // width where the scale says fixed point — or null for a type that is spelled by its name alone.
    static string? FixedPoint(DataTypeInfo type)
    {
        if (type.FieldPrecision is int precision && type.FieldSubType is 1 or 2)
        {
            return $"{(type.FieldSubType == 1 ? "NUMERIC" : "DECIMAL")}({Num(precision)},{Num(-type.FieldScale)})";
        }
        if (type.FieldScale >= 0)
        {
            return null;
        }
        return type.FieldType switch
        {
            7 => $"NUMERIC(4,{Num(-type.FieldScale)})",
            8 => $"NUMERIC(9,{Num(-type.FieldScale)})",
            27 => $"NUMERIC(15,{Num(-type.FieldScale)})",
            _ => null,
        };
    }

    // The length in characters: the catalog's, else the bytes over the character set's width.
    static int Characters(DataTypeInfo type, CharacterSetRecord set) =>
        type.CharacterLength
        ?? (set.BytesPerCharacter is int width && width > 0 ? type.FieldLength / width : type.FieldLength);

    static void AppendCharacterSet(StringBuilder sb, CharacterSetRecord set, DdlContext ctx)
    {
        if (ctx.SpellsCharacterSet(set))
        {
            sb.Append(" CHARACTER SET ").Append(Ident.Quote(set.Name, ctx.IsKeyword));
        }
    }

    // Invariant digits: a number is written the same under every culture.
    static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    static string Num(int? value) => value is int known ? Num(known) : "NULL";
}
