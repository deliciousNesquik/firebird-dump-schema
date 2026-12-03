namespace FirebirdDumpSchema.Tests;

public class ModelTests
{
    [Fact]
    public void Phase_names_match_the_frozen_22_name_apply_order()
    {
        Assert.Equal(new[]
        {
            "Dialect", "Role", "Collation", "CharacterSet", "Udf", "Generator",
            "Exception", "Domain", "Table", "TableAlter", "Key", "RoutineStub",
            "Check", "ForeignKey", "Index", "IndexState", "View", "Routine",
            "Trigger", "TriggerDdl", "Comment", "Grant",
        }, Enum.GetNames<Phase>());
    }

    [Fact]
    public void Phase_values_run_from_zero_to_21()
    {
        Assert.Equal(0, (int)Phase.Dialect);
        Assert.Equal(21, (int)Phase.Grant);
    }

    [Fact]
    public void Phase_values_are_exactly_0_through_21_in_declared_order() =>
        Assert.Equal(Enumerable.Range(0, 22), Enum.GetValues<Phase>().Select(p => (int)p));

    [Fact]
    public void An_artifact_names_its_phase_and_takes_no_default_for_it()
    {
        // Phase is required: a statement that forgot where it applies would silently sort as a table's,
        // so every construction site says where its statement goes. Psql is the plain statement's
        // default; the record's `with` changes either.
        var a = new Artifact("07_TABLES/A.sql", "X", Phase.Table);
        Assert.False(a.Psql);
        Assert.Equal(Phase.Table, a.Phase);
        Assert.Equal(Phase.Comment, (a with { Phase = Phase.Comment }).Phase);
        Assert.True((a with { Psql = true }).Psql);
        // Pinned on the type, not the call site: the one public constructor is the record's primary
        // one, and its third parameter — Phase, after Path and Sql — carries no default, or a
        // construction site that forgot the phase would silently sort as a table's again.
        Assert.False(typeof(Artifact).GetConstructors().Single().GetParameters()[2].HasDefaultValue);
    }
}
