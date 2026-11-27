namespace FbDump.Tests;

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
    public void Artifact_defaults_are_psql_false_and_phase_table()
    {
        var a = new Artifact("07_TABLES/A.sql", "X");
        Assert.False(a.Psql);
        Assert.Equal(Phase.Table, a.Phase);
    }
}
