namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="TriggerTypes.Decode"/>: what a trigger fires on, from the <c>RDB$TRIGGER_TYPE</c> the
/// engine stores — read off the engine's own grammar. The values are the Language Reference's table.
/// </summary>
public class TriggerTypesTests
{
    // -- table triggers: three two-bit slots, one per event, and bit 0 set for BEFORE --

    [Theory]
    [InlineData(1, false, DmlEvents.Insert)]
    [InlineData(2, true, DmlEvents.Insert)]
    [InlineData(3, false, DmlEvents.Update)]
    [InlineData(4, true, DmlEvents.Update)]
    [InlineData(5, false, DmlEvents.Delete)]
    [InlineData(6, true, DmlEvents.Delete)]
    [InlineData(17, false, DmlEvents.Insert | DmlEvents.Update)]
    [InlineData(18, true, DmlEvents.Insert | DmlEvents.Update)]
    [InlineData(25, false, DmlEvents.Insert | DmlEvents.Delete)]
    [InlineData(26, true, DmlEvents.Insert | DmlEvents.Delete)]
    [InlineData(27, false, DmlEvents.Update | DmlEvents.Delete)]
    [InlineData(28, true, DmlEvents.Update | DmlEvents.Delete)]
    [InlineData(113, false, DmlEvents.Insert | DmlEvents.Update | DmlEvents.Delete)]
    [InlineData(114, true, DmlEvents.Insert | DmlEvents.Update | DmlEvents.Delete)]
    [InlineData(11, false, DmlEvents.Insert | DmlEvents.Update)]
    [InlineData(13, false, DmlEvents.Insert | DmlEvents.Delete)]
    public void A_table_trigger_decodes_into_its_time_and_its_events(long type, bool after, DmlEvents events)
    {
        var decoded = TriggerTypes.Decode(type);
        Assert.Equal(TriggerKind.Dml, decoded.Kind);
        Assert.Equal(after, decoded.After);
        Assert.Equal(events, decoded.Dml);
        Assert.Null(decoded.Database);
        Assert.Equal(DdlEvents.None, decoded.Ddl);
    }

    [Theory]
    [InlineData(1, "BEFORE INSERT")]
    [InlineData(6, "AFTER DELETE")]
    [InlineData(17, "BEFORE INSERT OR UPDATE")]
    [InlineData(114, "AFTER INSERT OR UPDATE OR DELETE")]
    [InlineData(11, "BEFORE INSERT OR UPDATE")]
    [InlineData(13, "BEFORE INSERT OR DELETE")]
    public void A_table_trigger_is_written_with_its_events_in_the_order_insert_update_delete(long type, string text)
    {
        // The slots hold the events in the order they were declared — 17 is INSERT OR UPDATE, 11 UPDATE OR
        // INSERT, 13 DELETE OR INSERT — and the text is always written INSERT, UPDATE, DELETE.
        Assert.Equal(text, TriggerTypes.Decode(type).Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(127)]
    public void A_table_trigger_that_names_no_event_is_refused(long type)
    {
        Assert.Throws<InvalidOperationException>(() => TriggerTypes.Decode(type));
    }

    // -- the phrase a trigger header is written with --

    [Theory]
    [InlineData(1, "BEFORE INSERT")]
    [InlineData(4, "AFTER UPDATE")]
    [InlineData(17, "BEFORE INSERT OR UPDATE")]
    [InlineData(11, "BEFORE UPDATE OR INSERT")]
    [InlineData(12, "AFTER UPDATE OR INSERT")]
    [InlineData(13, "BEFORE DELETE OR INSERT")]
    [InlineData(21, "BEFORE DELETE OR UPDATE")]
    [InlineData(53, "BEFORE DELETE OR UPDATE OR INSERT")]
    [InlineData(77, "BEFORE DELETE OR INSERT OR UPDATE")]
    [InlineData(114, "AFTER INSERT OR UPDATE OR DELETE")]
    public void A_table_trigger_s_header_is_spelled_in_the_order_the_slots_keep(long type, string text)
    {
        // The slots hold the events as they were declared, and the engine stores the same value again for
        // a header written in that order (live, 5.0.3: each of these declarations stored this number).
        // Text has one fixed order — the same for 17 and for 11 — and a header in it would make another
        // stored type of an UPDATE OR INSERT trigger: the same events, another catalog value.
        Assert.Equal(text, TriggerTypes.DeclaredText(type));
    }

    [Fact]
    public void A_database_or_ddl_trigger_s_header_is_the_decoded_text()
    {
        // Not slotted: one order only.
        Assert.Equal("ON TRANSACTION START", TriggerTypes.DeclaredText(8194));
        Assert.Equal("BEFORE CREATE TABLE OR ALTER TABLE", TriggerTypes.DeclaredText(16384 | (1 << 1) | (1 << 2)));
        Assert.Equal("AFTER ANY DDL STATEMENT", TriggerTypes.DeclaredText(16384 | 1 | (long)TriggerTypes.AnyDdl));
        // An event this tool does not know is named as the decode names it — never dropped — for the
        // caller to refuse the header.
        Assert.Equal("ON <unknown database event 7>", TriggerTypes.DeclaredText(8192 | 7));
    }

    // -- database triggers --

    [Theory]
    [InlineData(8192, DatabaseTriggerEvent.Connect, "ON CONNECT")]
    [InlineData(8193, DatabaseTriggerEvent.Disconnect, "ON DISCONNECT")]
    [InlineData(8194, DatabaseTriggerEvent.TransactionStart, "ON TRANSACTION START")]
    [InlineData(8195, DatabaseTriggerEvent.TransactionCommit, "ON TRANSACTION COMMIT")]
    [InlineData(8196, DatabaseTriggerEvent.TransactionRollback, "ON TRANSACTION ROLLBACK")]
    public void A_database_trigger_decodes_into_its_event_and_has_no_time(long type, DatabaseTriggerEvent @event, string text)
    {
        var decoded = TriggerTypes.Decode(type);
        Assert.Equal(TriggerKind.Database, decoded.Kind);
        Assert.Equal(@event, decoded.Database);
        Assert.False(decoded.After);
        Assert.Equal(DmlEvents.None, decoded.Dml);
        Assert.Equal(text, decoded.Text);
    }

    [Fact]
    public void A_database_trigger_on_an_event_this_tool_does_not_know_is_still_named()
    {
        // A newer engine's event: the dump goes on, and the text says what was found.
        Assert.Equal("ON <unknown database event 7>", TriggerTypes.Decode(8192 | 7).Text);
    }

    // -- DDL triggers: bit 0 is AFTER, bits 1 to 47 one flag per event --

    [Theory]
    [InlineData(16384 | (1 << 3), "BEFORE DROP TABLE")]
    [InlineData(16384 | 1 | (1 << 4), "AFTER CREATE PROCEDURE")]
    [InlineData(16384 | (1 << 1) | (1 << 2), "BEFORE CREATE TABLE OR ALTER TABLE")]
    [InlineData(16384 | 1 | (1 << 10), "AFTER CREATE TRIGGER")]
    [InlineData(16384 | 1 | (1L << 43), "AFTER CREATE PACKAGE BODY")]
    [InlineData(16384 | (1L << 39), "BEFORE ALTER CHARACTER SET")]
    public void A_ddl_trigger_decodes_into_its_time_and_its_events_in_bit_order(long type, string text)
    {
        var decoded = TriggerTypes.Decode(type);
        Assert.Equal(TriggerKind.Ddl, decoded.Kind);
        Assert.Equal((type & 1) == 1, decoded.After);
        Assert.Equal(DmlEvents.None, decoded.Dml);
        Assert.Null(decoded.Database);
        Assert.Equal(text, decoded.Text);
    }

    [Fact]
    public void Any_ddl_statement_is_every_event_the_engine_defines()
    {
        var decoded = TriggerTypes.Decode(16384 | (long)TriggerTypes.AnyDdl);
        Assert.Equal(TriggerTypes.AnyDdl, decoded.Ddl);
        Assert.Equal("BEFORE ANY DDL STATEMENT", decoded.Text);
        Assert.Equal("AFTER ANY DDL STATEMENT", TriggerTypes.Decode(16384 | 1 | (long)TriggerTypes.AnyDdl).Text);
        // Every named event is a bit of it; the three bits of the kind are not.
        Assert.Equal(44, TriggerTypes.AllDdlEvents.Length);
        foreach (var flag in TriggerTypes.AllDdlEvents)
        {
            Assert.Equal(flag, TriggerTypes.AnyDdl & flag);
        }
        Assert.Equal(DdlEvents.None, TriggerTypes.AnyDdl & (DdlEvents)(1L << 13));
    }

    [Fact]
    public void An_unknown_ddl_event_keeps_its_bit_and_is_named_as_unknown()
    {
        // The engine leaves bits 13 to 15 out of its numbering; a trigger cannot have them set, but a
        // newer engine's events would be — they are carried and named, never dropped silently.
        var decoded = TriggerTypes.Decode(16384 | (1 << 15) | (1 << 2));
        Assert.Equal((1L << 15) | (1L << 2), (long)decoded.Ddl);
        Assert.Equal("BEFORE ALTER TABLE OR <unknown DDL event 15>", decoded.Text);
    }

    [Theory]
    [InlineData(16384)]
    [InlineData(16385)]
    [InlineData(3 << 13)]
    [InlineData(-1)]
    public void A_trigger_that_names_no_kind_or_no_event_is_refused(long type)
    {
        Assert.Throws<InvalidOperationException>(() => TriggerTypes.Decode(type));
    }

    [Fact]
    public void The_raw_value_is_kept_by_the_record_beside_the_decoding()
    {
        // Phase 3 writes the text; the raw RDB$TRIGGER_TYPE stays with it for whatever asks later.
        var trigger = new TriggerRecord("T", "TBL", 17, TriggerTypes.Decode(17), 0, true, "BEGIN END", null, null, null, null, 0);
        Assert.Equal(17, trigger.TriggerType);
        Assert.Equal("BEFORE INSERT OR UPDATE", trigger.Events.Text);
        Assert.Equal(TriggerKind.Dml, trigger.Events.Kind);
    }
}
