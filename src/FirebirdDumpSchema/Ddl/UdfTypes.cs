using System.Text;

namespace FirebirdDumpSchema;

/// <summary>
/// The type of a legacy UDF's argument and the way it is passed, as <c>DECLARE EXTERNAL FUNCTION</c>
/// spells them. The names, the numeric rule and the character set rule are <see cref="TypeSpeller"/>'s — a
/// domain's. The declaration of an external function differs from a declaration of a column in what its
/// grammar takes (<c>udf_data_type</c> of <c>src/dsql/parse.y</c>, 5.0.3):
/// <list type="bullet">
/// <item><c>CSTRING(n)</c> exists here alone (field type 40), with its length in characters and its
/// <c>CHARACTER SET</c> where it is not the database's default — as for a <c>CHAR</c> or a <c>VARCHAR</c>;</item>
/// <item>a BLOB is the bare word: the grammar takes <c>BLOB</c> and nothing after it, so the sub-type, the
/// segment size and the character set of the catalog's row are not written;</item>
/// <item>an argument or a return is never an array.</item>
/// </list>
/// The mechanisms are the engine's own (<c>param_mechanism</c> and <c>return_mechanism</c>): an input is passed
/// by reference unless it says <c>BY DESCRIPTOR</c>, <c>BY SCALAR_ARRAY</c> or <c>NULL</c> — <c>BY VALUE</c> is
/// the return's alone — and a negative <c>RDB$MECHANISM</c> is <c>FREE_IT</c> on the return. A BLOB is passed
/// as the engine's blob structure, mechanism 3, which no clause spells.
/// </summary>
internal static class UdfTypes
{
    /// <summary><c>RDB$FIELD_TYPE</c> of <c>CSTRING</c>, which <c>RDB$FUNCTION_ARGUMENTS</c> keeps for an argument that has no domain.</summary>
    const int CString = 40;

    /// <summary>
    /// The type of one argument or of the return value. <paramref name="owner"/> names the argument in a
    /// failure's message.
    /// </summary>
    /// <exception cref="InvalidOperationException">The type has no declaration spelling, or a character type names a character set the snapshot does not have.</exception>
    public static string Spell(DataTypeInfo type, DdlContext ctx, string owner)
    {
        var name = type.FieldType == CString ? "CSTRING" : TypeSpeller.Bare(type);
        if (name is null)
        {
            throw new InvalidOperationException($"{owner} has field type {TypeSpeller.Num(type.FieldType)}, which no external function declaration spells");
        }
        var sb = new StringBuilder(name);
        if (type.FieldType is TypeSpeller.Text or TypeSpeller.Varying or CString)
        {
            var set = TypeSpeller.CharacterSet(type, ctx, owner);
            TypeSpeller.AppendLength(sb, type, set);
            TypeSpeller.AppendCharacterSet(sb, set, ctx);
        }
        // A BLOB is the bare word: the grammar's udf_data_type takes BLOB alone.
        return sb.ToString();
    }

    /// <summary>
    /// How an argument is passed: the clause <c>RDB$MECHANISM</c> spells — nothing for a reference (the
    /// default, and the engine's blob structure), <c> BY VALUE</c> (0), <c> BY DESCRIPTOR</c> (2),
    /// <c> BY SCALAR_ARRAY</c> (4), <c> NULL</c> (5) — and <c>FREE_IT</c> when the value is negative.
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
}
