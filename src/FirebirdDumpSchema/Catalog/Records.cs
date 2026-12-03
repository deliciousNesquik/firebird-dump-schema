namespace FirebirdDumpSchema;

/// <summary>
/// A domain's, column's or parameter's data type as <c>RDB$FIELDS</c> stores it: the raw codes, not
/// their SQL spelling — that is written where the DDL is, from these. A type of Firebird 4 or 5
/// (<c>INT128</c>, <c>DECFLOAT</c>, the time-zone types) is carried by its code like any other.
/// </summary>
/// <param name="FieldType">
/// <c>RDB$FIELD_TYPE</c>: 7 SMALLINT, 8 INTEGER, 10 FLOAT, 12 DATE, 13 TIME, 14 CHAR, 16 BIGINT,
/// 23 BOOLEAN, 24 DECFLOAT(16), 25 DECFLOAT(34), 26 INT128, 27 DOUBLE PRECISION, 28 and 30 TIME WITH
/// TIME ZONE, 29 and 31 TIMESTAMP WITH TIME ZONE, 35 TIMESTAMP, 37 VARCHAR, 261 BLOB.
/// </param>
/// <param name="FieldSubType"><c>RDB$FIELD_SUB_TYPE</c>: of an integer type 1 NUMERIC or 2 DECIMAL, else 0; of a BLOB 0 binary, 1 text.</param>
/// <param name="FieldLength"><c>RDB$FIELD_LENGTH</c>: the length in bytes.</param>
/// <param name="FieldScale"><c>RDB$FIELD_SCALE</c>: the scale — negative for digits after the point.</param>
/// <param name="FieldPrecision"><c>RDB$FIELD_PRECISION</c>: null, or 0, where the database predates it.</param>
/// <param name="CharacterLength"><c>RDB$CHARACTER_LENGTH</c>: the length in characters of a CHAR or VARCHAR; null for any other type.</param>
/// <param name="CharacterSetId"><c>RDB$CHARACTER_SET_ID</c>: of a character type; null for any other.</param>
/// <param name="CollationId"><c>RDB$COLLATION_ID</c> of the domain itself: the number of its collation within its character set — 0, not NULL, is the binary collation, the set's own, and an id names another; null for a non-character type. A type declared without <c>COLLATE</c> gets the number of the set's default collation as it is at that moment (live, Firebird 5 with the default unaltered: every character type's implicit domain carries 0). Whether 0 is also the default is the character set's to say — <c>ALTER CHARACTER SET … SET DEFAULT COLLATION</c> changes it (<see cref="CharacterSetRecord.DefaultCollationName"/>).</param>
/// <param name="SegmentLength"><c>RDB$SEGMENT_LENGTH</c> of a BLOB; null for any other type.</param>
/// <param name="Dimensions"><c>RDB$DIMENSIONS</c>: how many dimensions an array has; null or 0 for none.</param>
/// <param name="Bounds">
/// <c>RDB$FIELD_DIMENSIONS</c> of the field, in dimension order — <c>RDB$DIMENSION</c> counts from 0: the
/// lower and the upper bound of each dimension, as <c>INTEGER [1:3, 0:4]</c> declares them. Null for a
/// field that is not an array, and for one whose dimensions that table has no row for: no bounds are
/// made up. A parameter's or an argument's type is never an array — PSQL refuses a domain of array type
/// on both — so it is null there.
/// </param>
public sealed record DataTypeInfo(
    int FieldType,
    int FieldSubType,
    int FieldLength,
    int FieldScale,
    int? FieldPrecision,
    int? CharacterLength,
    int? CharacterSetId,
    int? CollationId,
    int? SegmentLength,
    int? Dimensions,
    IReadOnlyList<(int Lower, int Upper)>? Bounds);

/// <summary>The database itself, as the <c>DATABASE.sql</c> file needs it.</summary>
/// <param name="Dialect">The database's SQL dialect — <c>MON$SQL_DIALECT</c>, 1 or 3; 0 until it is read.</param>
/// <param name="Description"><c>RDB$DATABASE.RDB$DESCRIPTION</c>: the comment on the database.</param>
/// <param name="DefaultCharsetName"><c>RDB$DATABASE.RDB$CHARACTER_SET_NAME</c>, trimmed.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c> of the <c>RDB$DATABASE</c> relation: who created the database.</param>
public sealed record DatabaseInfo(int Dialect, string? Description, string? DefaultCharsetName, string? OwnerName);

/// <summary>A row of <c>RDB$ROLES</c> — the system roles included (<c>RDB$ADMIN</c>): they are not dumped as objects, but who holds them is written to the database file.</summary>
/// <param name="Name"><c>RDB$ROLE_NAME</c>.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null in a database born on InterBase means a user role.</param>
public sealed record RoleRecord(string Name, string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the role.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);
}

/// <summary>
/// A row of <c>RDB$COLLATIONS</c> — every collation, the engine's included (<see cref="IsSystem"/> says
/// which): a <c>COLLATE</c> clause names a collation of either kind, by its id within its character set.
/// </summary>
/// <param name="Name"><c>RDB$COLLATION_NAME</c>.</param>
/// <param name="CollationId"><c>RDB$COLLATION_ID</c>: the collation's number within its character set.</param>
/// <param name="CharacterSetId"><c>RDB$CHARACTER_SET_ID</c>: the character set the collation sorts.</param>
/// <param name="BaseCollationName"><c>RDB$BASE_COLLATION_NAME</c>: the collation it is defined on — not a collation of this database when it is an external one.</param>
/// <param name="Attributes"><c>RDB$COLLATION_ATTRIBUTES</c>: bit 0 PAD SPACE, bit 1 CASE INSENSITIVE, bit 2 ACCENT INSENSITIVE.</param>
/// <param name="SpecificAttributes"><c>RDB$SPECIFIC_ATTRIBUTES</c>: the attributes of the collation implementation, verbatim.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record CollationRecord(string Name, int CollationId, int CharacterSetId, string? BaseCollationName, int Attributes,
    string? SpecificAttributes, string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the collation.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);
}

/// <summary>
/// A row of <c>RDB$CHARACTER_SETS</c> — every character set of the database, the engine's included:
/// a default collation changed from the character set's own is written to the database file, and the
/// character sets resolve the ids the types carry.
/// </summary>
/// <param name="Name"><c>RDB$CHARACTER_SET_NAME</c>.</param>
/// <param name="Id"><c>RDB$CHARACTER_SET_ID</c>: what <see cref="DataTypeInfo.CharacterSetId"/> names.</param>
/// <param name="DefaultCollationName"><c>RDB$DEFAULT_COLLATE_NAME</c>: the collation a column of the set has unless it names another.</param>
/// <param name="BytesPerCharacter"><c>RDB$BYTES_PER_CHARACTER</c>: the maximum per character.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record CharacterSetRecord(string Name, int Id, string? DefaultCollationName, int? BytesPerCharacter,
    string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the character set.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);
}

/// <summary>A user-defined row of <c>RDB$GENERATORS</c> — a sequence. Its current value is not schema and is never read.</summary>
/// <param name="Name"><c>RDB$GENERATOR_NAME</c>.</param>
/// <param name="InitialValue"><c>RDB$INITIAL_VALUE</c>: the <c>START WITH</c> value, where the engine keeps it (Firebird 4 and later).</param>
/// <param name="Increment"><c>RDB$GENERATOR_INCREMENT</c>: the <c>INCREMENT BY</c> value; 1 where the engine keeps none.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>: null or 0 a user's, 6 the internal sequence of an identity column.</param>
public sealed record GeneratorRecord(string Name, long? InitialValue, int? Increment, string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>The system flag of the sequence an identity column generates its values with.</summary>
    public const int IdentityFlag = 6;

    /// <summary>Whether the engine owns the sequence.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);

    /// <summary>Whether the sequence is an identity column's internal one: it is created with the column and never dumped as a sequence.</summary>
    public bool IsIdentity => SystemFlag == IdentityFlag;
}

/// <summary>A user-defined row of <c>RDB$EXCEPTIONS</c>.</summary>
/// <param name="Name"><c>RDB$EXCEPTION_NAME</c>.</param>
/// <param name="Number"><c>RDB$EXCEPTION_NUMBER</c>: the number the engine assigned.</param>
/// <param name="Message"><c>RDB$MESSAGE</c>, verbatim: it is a VARCHAR, and its blanks are the message's.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record ExceptionRecord(string Name, int Number, string Message, string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the exception.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);
}

/// <summary>
/// A user-defined row of <c>RDB$FIELDS</c>: a domain. The column-specific records the engine makes for
/// every column that is not based on a user domain are not domains here; a column carries its own
/// type and the name of the domain it is based on.
/// </summary>
/// <param name="Name"><c>RDB$FIELD_NAME</c>.</param>
/// <param name="Type">The type, from the row's type columns.</param>
/// <param name="ValidationSource"><c>RDB$VALIDATION_SOURCE</c>: the <c>CHECK (…)</c> clause, as stored.</param>
/// <param name="DefaultSource"><c>RDB$DEFAULT_SOURCE</c> without its leading <c>=</c> or <c>DEFAULT</c>; null for none.</param>
/// <param name="ComputedSource"><c>RDB$COMPUTED_SOURCE</c> without a stray trailing parenthesis; null for none.</param>
/// <param name="NotNull">Whether <c>RDB$NULL_FLAG</c> is set: the domain does not accept NULL.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record DomainRecord(string Name, DataTypeInfo Type, string? ValidationSource, string? DefaultSource, string? ComputedSource,
    bool NotNull, string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the domain.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);

    /// <summary>Whether the domain is a computed expression.</summary>
    public bool IsComputed => ComputedSource is not null;
}
