namespace FirebirdDumpSchema;

/// <summary>
/// What a generator needs about the run beyond the record it is given: the privileges — through one
/// <see cref="GrantIndex"/> — the keyword test every identifier is quoted by, the database's owner, the
/// layout the file paths come from, and the character sets and collations that resolve the ids the
/// types and the collation statements carry. Built once per run from the snapshot; a generator reads
/// nothing else, so the DDL is a pure function of records and this.
/// </summary>
/// <param name="privileges">Every row of <c>RDB$USER_PRIVILEGES</c>, as <see cref="PrivilegeRow"/>s.</param>
/// <param name="isKeyword">Tells a keyword; null when every plain name is taken as it is (<see cref="Ident.Quote"/>).</param>
/// <param name="databaseOwner">
/// The database's owner — <c>RDB$OWNER_NAME</c> of <c>RDB$DATABASE</c>: whoever else granted is written as
/// <c>GRANTED BY</c>. An object's grants are left out by the object's own owner, which the record carries.
/// </param>
/// <param name="characterSets">Every character set, to resolve <see cref="DataTypeInfo.CharacterSetId"/> and a collation's <see cref="CollationRecord.CharacterSetId"/>.</param>
/// <param name="collations">Every collation, to tell a collation's base that is one of the database's from an external one, and to resolve the <see cref="DataTypeInfo.CollationId"/> a type carries.</param>
/// <param name="defaultCharsetName">The database's default character set (<c>RDB$DATABASE.RDB$CHARACTER_SET_NAME</c>); a type of it is written without its <c>CHARACTER SET</c> clause.</param>
/// <param name="stubs">
/// Whether the run writes a stub before every PSQL routine's body — the script mode, where the stubs
/// break the call cycles without a dependency graph (<see cref="Phase.RoutineStub"/>). Off by default:
/// a tree keeps a routine's one definition.
/// </param>
public sealed class DdlContext(
    IReadOnlyList<PrivilegeRow> privileges,
    Func<string, bool>? isKeyword,
    string? databaseOwner,
    IReadOnlyList<CharacterSetRecord>? characterSets = null,
    IReadOnlyList<CollationRecord>? collations = null,
    string? defaultCharsetName = null,
    bool stubs = false)
{
    readonly IReadOnlyDictionary<int, CharacterSetRecord> setsById =
        characterSets?.ToDictionary(set => set.Id) ?? new Dictionary<int, CharacterSetRecord>();

    // Tuple equality is ordinal for the strings, which is what names are compared by everywhere.
    readonly IReadOnlyDictionary<(int CharacterSetId, string Name), CollationRecord> collationsByCharset =
        collations?.ToDictionary(collation => (collation.CharacterSetId, collation.Name))
        ?? new Dictionary<(int, string), CollationRecord>();

    readonly IReadOnlyDictionary<(int CharacterSetId, int CollationId), CollationRecord> collationsById =
        collations?.ToDictionary(collation => (collation.CharacterSetId, collation.CollationId))
        ?? new Dictionary<(int, int), CollationRecord>();

    GrantIndex? grants;

    // The rows the run could not write: the grants layer records them as it warns, and the walk copies
    // them into Dump.RowsSkipped at its end.
    internal readonly List<Skip> skips = [];

    // The numbered layout, the one a run gets when it says none: one copy for both paths that hand it
    // out, so they cannot drift apart.
    static readonly Layout Default = Layout.Preset(Layout.DefaultPreset);

    /// <summary>
    /// The layout the paths of this run come from — numbered unless the run says otherwise; the tree's
    /// manifest records the same one. Every generator reads its paths through it, so the two views of a
    /// run — the script and the tree — cannot disagree about where a statement belongs.
    /// </summary>
    public Layout Layout { get; init; } = Default;

    /// <summary>Tells a keyword; null when every plain name is taken as it is. Handed to <see cref="Ident.Quote"/> and <see cref="GrantRenderer.RenderGrants"/>.</summary>
    public Func<string, bool>? IsKeyword => isKeyword;

    /// <summary>The database's owner; null when it was not read.</summary>
    public string? DatabaseOwner => databaseOwner;

    /// <summary>
    /// The database's default character set — <c>RDB$DATABASE.RDB$CHARACTER_SET_NAME</c>; null when it
    /// was not read. A type of it is written without its <c>CHARACTER SET</c> clause.
    /// </summary>
    public string? DefaultCharsetName => defaultCharsetName;

    /// <summary>
    /// Whether a stub — the header with <c>BEGIN END</c> for a body, <see cref="Phase.RoutineStub"/> — is
    /// written before the body of every PSQL routine (<see cref="Routines"/>). An external-engine routine
    /// is written once either way: its create is a header already.
    /// </summary>
    public bool Stubs => stubs;

    /// <summary>
    /// The privileges bucketed by subject — built from the privileges on the first ask and the same
    /// index ever after: what a generator asks for is recorded once for the whole run.
    /// </summary>
    public GrantIndex Grants() => grants ??= new GrantIndex(privileges);

    /// <summary>
    /// The rows the run could not write; the grants layer records them, the walk copies them into
    /// <see cref="Dump.RowsSkipped"/>.
    /// </summary>
    public IReadOnlyList<Skip> Skips => skips;

    /// <summary>The character set an id names; null when the snapshot has none with it.</summary>
    public CharacterSetRecord? CharacterSet(int? id) =>
        id is int known && setsById.TryGetValue(known, out var set) ? set : null;

    /// <summary>
    /// The collation <paramref name="name"/> of the character set <paramref name="characterSetId"/>; null
    /// when there is none — the name is then an external one, looked up in the engine's <c>intl</c> configuration.
    /// </summary>
    public CollationRecord? Collation(string name, int characterSetId) =>
        collationsByCharset.TryGetValue((characterSetId, name), out var collation) ? collation : null;

    /// <summary>
    /// The collation number <paramref name="collationId"/> of the character set <paramref name="characterSetId"/>:
    /// <c>RDB$COLLATION_ID</c> names a collation within its character set, 0 being the set's own default. Null
    /// when there is none.
    /// </summary>
    public CollationRecord? CollationById(int collationId, int characterSetId) =>
        collationsById.TryGetValue((characterSetId, collationId), out var collation) ? collation : null;

    /// <summary>
    /// Whether a type of the character set is written with its <c>CHARACTER SET</c> clause: when the set
    /// is not the database's default — and always when the default is not known, since nothing can then
    /// be left out safely.
    /// </summary>
    public bool SpellsCharacterSet(CharacterSetRecord set) =>
        defaultCharsetName is null || !string.Equals(set.Name, defaultCharsetName, StringComparison.Ordinal);

    /// <summary>
    /// The context of a whole snapshot: its privileges, character sets and collations, the database's
    /// owner and default character set — and, for the single-script run, whether the routines are stubbed
    /// (<see cref="stubs"/>). The layout is the run's own where it says one, numbered otherwise.
    /// </summary>
    public static DdlContext For(CatalogSnapshot snapshot, Func<string, bool>? isKeyword, bool stubs = false, Layout? layout = null) =>
        new(snapshot.Privileges, isKeyword, snapshot.DatabaseInfo.OwnerName, snapshot.CharacterSets, snapshot.Collations,
            snapshot.DatabaseInfo.DefaultCharsetName, stubs)
        { Layout = layout ?? Default };
}
