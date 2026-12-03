using System.Globalization;

namespace FirebirdDumpSchema;

/// <summary>What a trigger is attached to: a table or view (<see cref="Dml"/>), the database, or the DDL statements run on it.</summary>
public enum TriggerKind
{
    Dml,
    Database,
    Ddl,
}

/// <summary>The events of a table trigger; several may be or-ed in one trigger.</summary>
[Flags]
public enum DmlEvents
{
    None = 0,
    Insert = 1,
    Update = 2,
    Delete = 4,
}

/// <summary>The event a database trigger fires on — <c>ON CONNECT</c> and the like.</summary>
public enum DatabaseTriggerEvent
{
    Connect,
    Disconnect,
    TransactionStart,
    TransactionCommit,
    TransactionRollback,
}

/// <summary>
/// The DDL statements a DDL trigger fires on, one flag per statement, at the bit the engine numbers it
/// with (<c>RDB$TRIGGER_TYPE</c> bits 1 to 47). Bits 13 to 15 are the trigger's kind, not events, and
/// are never set here; <see cref="TriggerTypes.AnyDdl"/> is every event the engine defines.
/// </summary>
[Flags]
public enum DdlEvents : long
{
    None = 0,
    CreateTable = 1L << 1,
    AlterTable = 1L << 2,
    DropTable = 1L << 3,
    CreateProcedure = 1L << 4,
    AlterProcedure = 1L << 5,
    DropProcedure = 1L << 6,
    CreateFunction = 1L << 7,
    AlterFunction = 1L << 8,
    DropFunction = 1L << 9,
    CreateTrigger = 1L << 10,
    AlterTrigger = 1L << 11,
    DropTrigger = 1L << 12,
    CreateException = 1L << 16,
    AlterException = 1L << 17,
    DropException = 1L << 18,
    CreateView = 1L << 19,
    AlterView = 1L << 20,
    DropView = 1L << 21,
    CreateDomain = 1L << 22,
    AlterDomain = 1L << 23,
    DropDomain = 1L << 24,
    CreateRole = 1L << 25,
    AlterRole = 1L << 26,
    DropRole = 1L << 27,
    CreateIndex = 1L << 28,
    AlterIndex = 1L << 29,
    DropIndex = 1L << 30,
    CreateSequence = 1L << 31,
    AlterSequence = 1L << 32,
    DropSequence = 1L << 33,
    CreateUser = 1L << 34,
    AlterUser = 1L << 35,
    DropUser = 1L << 36,
    CreateCollation = 1L << 37,
    DropCollation = 1L << 38,
    AlterCharacterSet = 1L << 39,
    CreatePackage = 1L << 40,
    AlterPackage = 1L << 41,
    DropPackage = 1L << 42,
    CreatePackageBody = 1L << 43,
    DropPackageBody = 1L << 44,
    CreateMapping = 1L << 45,
    AlterMapping = 1L << 46,
    DropMapping = 1L << 47,
}

/// <summary>
/// What a trigger fires on, decoded from its <c>RDB$TRIGGER_TYPE</c>: the kind (<see cref="Kind"/>), the
/// time (<see cref="After"/> — before or after the event; a database trigger has none), the events as
/// flags, and the two phrases for the trigger header: <see cref="Text"/>, <c>BEFORE INSERT OR UPDATE</c>,
/// <c>ON CONNECT</c>, <c>AFTER CREATE TABLE OR DROP VIEW</c> — a table trigger's events always in the one
/// order, INSERT, UPDATE, DELETE, whatever order the slots keep them in — and <see cref="Declared"/>, the
/// order the slots were declared in, the one a header is written with. An event this tool does not know —
/// a newer engine's — is carried and named <c>&lt;unknown … event N&gt;</c>, never dropped;
/// <see cref="UnknownEvents"/> says the decode met one.
/// </summary>
/// <param name="Kind">Whether the trigger is on a table, the database, or DDL.</param>
/// <param name="After">After the event rather than before; false for a database trigger.</param>
/// <param name="Dml">The events of a table trigger.</param>
/// <param name="Database">The event of a database trigger; null for another kind, or for one this tool does not know.</param>
/// <param name="Ddl">The DDL statements of a DDL trigger, one flag each, in the catalog's own bits.</param>
/// <param name="Text">The phrase of the trigger header, a table trigger's events in the order INSERT, UPDATE, DELETE.</param>
/// <param name="Declared">The phrase a declaration spells: a table trigger's events in the order the slots of the stored type keep them; for another kind <see cref="Text"/> itself, whose one order there is.</param>
/// <param name="UnknownEvents">The decode named an event this tool does not know — <see cref="Text"/> carries the <c>&lt;unknown … event N&gt;</c> no declaration spells.</param>
public sealed record TriggerEvents(TriggerKind Kind, bool After, DmlEvents Dml, DatabaseTriggerEvent? Database, DdlEvents Ddl, string Text,
    string Declared, bool UnknownEvents);

/// <summary>
/// Decodes <c>RDB$TRIGGER_TYPE</c> as the engine's grammar defines it (<c>src/dsql/parse.y</c> and
/// <c>src/jrd/constants.h</c>): bits 13 and 14 say the kind — a table trigger has neither set, a
/// database trigger the first, a DDL trigger the second.
/// <list type="bullet">
/// <item>A table trigger is <c>time + (slot1 &lt;&lt; 1 | slot2 &lt;&lt; 3 | slot3 &lt;&lt; 5) − 1</c>: three two-bit
/// slots, 1 for INSERT, 2 for UPDATE, 3 for DELETE, 0 for none, in the order the events were declared;
/// bit 0, which the sum leaves set, means BEFORE — the reverse of a DDL trigger. The single-event
/// values are the historical 1 to 6: 1 BEFORE INSERT, 2 AFTER INSERT, …; INSERT OR UPDATE is 17.</item>
/// <item>A database trigger is <c>8192 + event</c>: 0 CONNECT, 1 DISCONNECT, 2 TRANSACTION START,
/// 3 TRANSACTION COMMIT, 4 TRANSACTION ROLLBACK.</item>
/// <item>A DDL trigger is <c>16384 + time + one bit per statement</c>, bit 0 being AFTER, bits 1 to 47
/// the statements (bits 13 to 15 are skipped for the kind); every bit at once is ANY DDL STATEMENT.</item>
/// </list>
/// </summary>
public static class TriggerTypes
{
    /// <summary>The bit of a database trigger in <c>RDB$TRIGGER_TYPE</c>.</summary>
    public const long DatabaseBit = 1L << 13;

    /// <summary>The bit of a DDL trigger in <c>RDB$TRIGGER_TYPE</c>.</summary>
    public const long DdlBit = 1L << 14;

    /// <summary>Both kind bits together.</summary>
    public const long KindMask = DatabaseBit | DdlBit;

    /// <summary><c>ANY DDL STATEMENT</c>: every DDL event the engine defines, in the bits it numbers them with.</summary>
    public static readonly DdlEvents AnyDdl = (DdlEvents)(0x7FFFFFFFFFFFFFFFL & ~KindMask & ~1L);

    /// <summary>Every DDL event this tool knows, in bit order — what <see cref="AnyDdl"/> is made of.</summary>
    public static readonly DdlEvents[] AllDdlEvents =
    [
        DdlEvents.CreateTable, DdlEvents.AlterTable, DdlEvents.DropTable, DdlEvents.CreateProcedure, DdlEvents.AlterProcedure,
        DdlEvents.DropProcedure, DdlEvents.CreateFunction, DdlEvents.AlterFunction, DdlEvents.DropFunction, DdlEvents.CreateTrigger,
        DdlEvents.AlterTrigger, DdlEvents.DropTrigger, DdlEvents.CreateException, DdlEvents.AlterException, DdlEvents.DropException,
        DdlEvents.CreateView, DdlEvents.AlterView, DdlEvents.DropView, DdlEvents.CreateDomain, DdlEvents.AlterDomain,
        DdlEvents.DropDomain, DdlEvents.CreateRole, DdlEvents.AlterRole, DdlEvents.DropRole, DdlEvents.CreateIndex,
        DdlEvents.AlterIndex, DdlEvents.DropIndex, DdlEvents.CreateSequence, DdlEvents.AlterSequence, DdlEvents.DropSequence,
        DdlEvents.CreateUser, DdlEvents.AlterUser, DdlEvents.DropUser, DdlEvents.CreateCollation, DdlEvents.DropCollation,
        DdlEvents.AlterCharacterSet, DdlEvents.CreatePackage, DdlEvents.AlterPackage, DdlEvents.DropPackage,
        DdlEvents.CreatePackageBody, DdlEvents.DropPackageBody, DdlEvents.CreateMapping, DdlEvents.AlterMapping, DdlEvents.DropMapping,
    ];

    // The name the event is written with in a trigger header, or null for a bit this tool does not know.
    static string? Name(DdlEvents @event) => @event switch
    {
        DdlEvents.CreateTable => "CREATE TABLE", DdlEvents.AlterTable => "ALTER TABLE", DdlEvents.DropTable => "DROP TABLE",
        DdlEvents.CreateProcedure => "CREATE PROCEDURE", DdlEvents.AlterProcedure => "ALTER PROCEDURE", DdlEvents.DropProcedure => "DROP PROCEDURE",
        DdlEvents.CreateFunction => "CREATE FUNCTION", DdlEvents.AlterFunction => "ALTER FUNCTION", DdlEvents.DropFunction => "DROP FUNCTION",
        DdlEvents.CreateTrigger => "CREATE TRIGGER", DdlEvents.AlterTrigger => "ALTER TRIGGER", DdlEvents.DropTrigger => "DROP TRIGGER",
        DdlEvents.CreateException => "CREATE EXCEPTION", DdlEvents.AlterException => "ALTER EXCEPTION", DdlEvents.DropException => "DROP EXCEPTION",
        DdlEvents.CreateView => "CREATE VIEW", DdlEvents.AlterView => "ALTER VIEW", DdlEvents.DropView => "DROP VIEW",
        DdlEvents.CreateDomain => "CREATE DOMAIN", DdlEvents.AlterDomain => "ALTER DOMAIN", DdlEvents.DropDomain => "DROP DOMAIN",
        DdlEvents.CreateRole => "CREATE ROLE", DdlEvents.AlterRole => "ALTER ROLE", DdlEvents.DropRole => "DROP ROLE",
        DdlEvents.CreateIndex => "CREATE INDEX", DdlEvents.AlterIndex => "ALTER INDEX", DdlEvents.DropIndex => "DROP INDEX",
        DdlEvents.CreateSequence => "CREATE SEQUENCE", DdlEvents.AlterSequence => "ALTER SEQUENCE", DdlEvents.DropSequence => "DROP SEQUENCE",
        DdlEvents.CreateUser => "CREATE USER", DdlEvents.AlterUser => "ALTER USER", DdlEvents.DropUser => "DROP USER",
        DdlEvents.CreateCollation => "CREATE COLLATION", DdlEvents.DropCollation => "DROP COLLATION", DdlEvents.AlterCharacterSet => "ALTER CHARACTER SET",
        DdlEvents.CreatePackage => "CREATE PACKAGE", DdlEvents.AlterPackage => "ALTER PACKAGE", DdlEvents.DropPackage => "DROP PACKAGE",
        DdlEvents.CreatePackageBody => "CREATE PACKAGE BODY", DdlEvents.DropPackageBody => "DROP PACKAGE BODY",
        DdlEvents.CreateMapping => "CREATE MAPPING", DdlEvents.AlterMapping => "ALTER MAPPING", DdlEvents.DropMapping => "DROP MAPPING",
        _ => null,
    };

    /// <summary>
    /// Decodes a trigger type. A value that names no kind, or a trigger that names no event, cannot be
    /// written as a trigger at all and is refused.
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="type"/> is not a trigger type the engine could have stored.</exception>
    public static TriggerEvents Decode(long type) => (type & KindMask) switch
    {
        0 => Table(type),
        DatabaseBit => Database(type),
        DdlBit => Ddl(type),
        _ => throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"RDB$TRIGGER_TYPE {type} names no kind of trigger")),
    };

    /// <summary>
    /// The phrase a trigger header is written with, for <paramref name="type"/> — a test-side
    /// shortcut to <see cref="Decode"/>'s <see cref="TriggerEvents.Declared"/>, with no production
    /// caller: the writer spells the header from the decode record directly
    /// (ViewsPackagesTriggers.Events). A table trigger's events are in the order they were declared
    /// in, which is the order the slots of <paramref name="type"/> keep and the one the engine
    /// stores again for a header written in it. <see cref="Decode"/>'s <see cref="TriggerEvents.Text"/>
    /// has the events always INSERT, UPDATE, DELETE — <c>BEFORE INSERT OR UPDATE</c> for 17 and for
    /// 11 alike — and a header in that order would store 17 for a trigger declared <c>UPDATE OR
    /// INSERT</c> (11): the same events, another catalog value. A database or DDL trigger has one
    /// order only, and is spelled as the decoded text.
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="type"/> is not a trigger type the engine could have stored.</exception>
    public static string DeclaredText(long type) => Decode(type).Declared;

    static TriggerEvents Table(long type)
    {
        var after = (type & 1) == 0;
        // The stored value is the slots minus one, plus one for AFTER: adding one gives the slots back.
        var slots = type + 1;
        var events = Event((slots >> 1) & 3) | Event((slots >> 3) & 3) | Event((slots >> 5) & 3);
        if (events == DmlEvents.None)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"RDB$TRIGGER_TYPE {type} names no event"));
        }
        return new TriggerEvents(TriggerKind.Dml, after, events, null, DdlEvents.None, $"{Time(after)} {Join(events)}",
            DeclaredPhrase(after, slots), UnknownEvents: false);
    }

    // The phrase the declaration's order spells: the events in the order their slots keep them, not
    // the canonical INSERT, UPDATE, DELETE order TriggerEvents.Text has. Every DML event is known,
    // so the phrase is always a declaration's.
    static string DeclaredPhrase(bool after, long slots)
    {
        var names = new List<string>(3);
        for (var slot = 1; slot <= 3; slot++)
        {
            var code = Event((slots >> (slot * 2 - 1)) & 3);
            if (code != DmlEvents.None)
            {
                names.Add(Name(code));
            }
        }
        return $"{Time(after)} {string.Join(" OR ", names)}";
    }

    static DmlEvents Event(long slot) => slot switch
    {
        1 => DmlEvents.Insert,
        2 => DmlEvents.Update,
        3 => DmlEvents.Delete,
        _ => DmlEvents.None,
    };

    // The events in the order they are written — INSERT, UPDATE, DELETE — whatever slots they came from.
    static string Join(DmlEvents events)
    {
        var names = new List<string>(3);
        if (events.HasFlag(DmlEvents.Insert))
        {
            names.Add(Name(DmlEvents.Insert));
        }
        if (events.HasFlag(DmlEvents.Update))
        {
            names.Add(Name(DmlEvents.Update));
        }
        if (events.HasFlag(DmlEvents.Delete))
        {
            names.Add(Name(DmlEvents.Delete));
        }
        return string.Join(" OR ", names);
    }

    // An event as the header writes it.
    static string Name(DmlEvents @event) => @event switch
    {
        DmlEvents.Insert => "INSERT",
        DmlEvents.Update => "UPDATE",
        DmlEvents.Delete => "DELETE",
        _ => throw new ArgumentOutOfRangeException(nameof(@event)),
    };

    static TriggerEvents Database(long type)
    {
        var code = (int)(type & ~KindMask);
        var known = code is >= 0 and <= (int)DatabaseTriggerEvent.TransactionRollback ? (DatabaseTriggerEvent?)code : null;
        var text = known is { } knownEvent ? Known(knownEvent) : string.Create(CultureInfo.InvariantCulture, $"<unknown database event {code}>");
        var phrase = "ON " + text;
        return new TriggerEvents(TriggerKind.Database, false, DmlEvents.None, known, DdlEvents.None, phrase, phrase, UnknownEvents: known is null);
    }

    static string Known(DatabaseTriggerEvent @event) => @event switch
    {
        DatabaseTriggerEvent.Connect => "CONNECT",
        DatabaseTriggerEvent.Disconnect => "DISCONNECT",
        DatabaseTriggerEvent.TransactionStart => "TRANSACTION START",
        DatabaseTriggerEvent.TransactionCommit => "TRANSACTION COMMIT",
        DatabaseTriggerEvent.TransactionRollback => "TRANSACTION ROLLBACK",
        _ => throw new ArgumentOutOfRangeException(nameof(@event)),
    };

    static TriggerEvents Ddl(long type)
    {
        var after = (type & 1) == 1;
        var events = (DdlEvents)(type & ~KindMask & ~1L);
        if (events == DdlEvents.None)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"RDB$TRIGGER_TYPE {type} names no event"));
        }
        if (events == AnyDdl)
        {
            var phrase = $"{Time(after)} ANY DDL STATEMENT";
            return new TriggerEvents(TriggerKind.Ddl, after, DmlEvents.None, null, events, phrase, phrase, UnknownEvents: false);
        }
        var names = new List<string>(47);
        var unknown = false;
        for (var bit = 1; bit < 64; bit++)
        {
            if ((events & (DdlEvents)(1L << bit)) != 0)
            {
                var flag = (DdlEvents)(1L << bit);
                if (Name(flag) is { } name)
                {
                    names.Add(name);
                }
                else
                {
                    unknown = true;
                    names.Add(string.Create(CultureInfo.InvariantCulture, $"<unknown DDL event {bit}>"));
                }
            }
        }
        var text = $"{Time(after)} {string.Join(" OR ", names)}";
        return new TriggerEvents(TriggerKind.Ddl, after, DmlEvents.None, null, events, text, text, UnknownEvents: unknown);
    }

    static string Time(bool after) => after ? "AFTER" : "BEFORE";
}
