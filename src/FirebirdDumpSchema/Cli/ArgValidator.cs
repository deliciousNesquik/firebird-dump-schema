namespace FirebirdDumpSchema;

/// <summary>
/// The rules a command line must obey beyond its syntax: which options go together. They are
/// checked once the command line is parsed and before anything is done — <c>--print-layout</c>
/// included.
/// </summary>
public static class ArgValidator
{
    /// <summary>
    /// Checks the options against each other: <c>--list</c> takes neither names nor <c>--out</c>;
    /// <c>--type</c> needs names or <c>--list</c>; <c>--allow-partial</c> is for the full dump and
    /// <c>--force</c> for <c>--out</c>. The first rule that is broken is the one reported.
    /// </summary>
    /// <exception cref="UsageException">An option is used where it makes no sense.</exception>
    public static void Validate(Args args)
    {
        var names = args.Names.Count > 0;
        var output = args.OutDir is not null;
        if (args.List && names)
        {
            throw new UsageException("--list cannot be combined with object names");
        }
        if (args.List && output)
        {
            throw new UsageException("--list prints to stdout; --out makes no sense with it");
        }
        if (args.Type is not null && !names && !args.List)
        {
            throw new UsageException("--type needs object names or --list");
        }
        if (args.AllowPartial && (names || args.List))
        {
            throw new UsageException("--allow-partial applies to the full dump only");
        }
        if (args.Force && !output)
        {
            throw new UsageException("--force applies to --out only");
        }
    }
}
