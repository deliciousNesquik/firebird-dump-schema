namespace FirebirdDumpSchema;

/// <summary>
/// A comment on an object — <c>COMMENT ON kind name IS 'text'</c> — as an artifact of its own, after the
/// object's definition: a comment in front of a definition in the same artifact would leave the definition
/// unterminated (<see cref="Artifact.Sql"/>). Every generator's comment goes through here, so the kind, the
/// phase and the escaping are the same for every category.
/// </summary>
internal static class Comments
{
    /// <summary>
    /// Appends the comment on an object to its artifacts when it has a description, and nothing without one.
    /// <paramref name="kind"/> is what <c>COMMENT ON</c> names the object's category by;
    /// <paramref name="name"/> is the object's name as the script carries it, already quoted.
    /// </summary>
    public static void Append(List<Artifact> artifacts, string path, string kind, string name, string? description)
    {
        if (description is not null)
        {
            artifacts.Add(new Artifact(path, $"COMMENT ON {kind} {name} IS {Literal.Quote(description)}", Phase: Phase.Comment));
        }
    }

    /// <summary>
    /// The same for the database itself, whose comment names no object after <c>COMMENT ON</c>.
    /// </summary>
    public static void Append(List<Artifact> artifacts, string path, string kind, string? description)
    {
        if (description is not null)
        {
            artifacts.Add(new Artifact(path, $"COMMENT ON {kind} IS {Literal.Quote(description)}", Phase: Phase.Comment));
        }
    }
}
