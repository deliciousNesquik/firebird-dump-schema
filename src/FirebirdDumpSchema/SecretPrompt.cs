namespace FirebirdDumpSchema;

/// <summary>
/// The password the run connects with, when <c>ISC_PASSWORD</c> does not name one: an interactive
/// terminal is asked with the echo off, a redirected one is not asked at all. The policy lives here
/// because it is one decision, and the console mechanics behind the <see cref="Read"/> seam are
/// someone else's problem — a test replaces both seams and never sees a console.
/// </summary>
public static class SecretPrompt
{
    /// <summary>Whether the standard input is an interactive terminal the password may be asked on.</summary>
    internal static Func<bool> InputInteractive { get; set; } = () => !Console.IsInputRedirected;

    /// <summary>
    /// Reads the answer to <paramref name="prompt"/> with the echo off, or returns null when the
    /// read is impossible — the engine's own auth refusal then says what is wrong, as it did before
    /// the prompt existed.
    /// </summary>
    internal static Func<string, string?> Read { get; set; } = ReadWithEchoOff;

    /// <summary>Restores both seams to their console-backed defaults.</summary>
    internal static void Reset()
    {
        InputInteractive = () => !Console.IsInputRedirected;
        Read = ReadWithEchoOff;
    }

    /// <summary>The prompt the reader is asked with.</summary>
    internal const string Prompt = "ISC_PASSWORD: ";

    /// <summary>
    /// The password for a run whose environment is <paramref name="env"/>: the environment's
    /// <c>ISC_PASSWORD</c> when it names one (an empty string counts as unset), otherwise the answer
    /// of <see cref="Read"/> when <see cref="InputInteractive"/> says the input is a terminal, and
    /// null otherwise.
    /// </summary>
    public static string? For(IReadOnlyDictionary<string, string?> env)
    {
        if (env.TryGetValue(Config.EnvPassword, out var fromEnv) && !string.IsNullOrEmpty(fromEnv))
        {
            return fromEnv;
        }
        return InputInteractive() ? Read(Prompt) : null;
    }

    static string? ReadWithEchoOff(string prompt)
    {
        try
        {
            Console.Error.Write(prompt);
            var secret = new System.Text.StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    Console.Error.WriteLine();
                    return secret.ToString();
                }
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (secret.Length > 0) secret.Remove(secret.Length - 1, 1);
                    continue;
                }
                if (key.KeyChar != '\0') secret.Append(key.KeyChar);
            }
        }
        catch (Exception)
        {
            // The console disappeared under the read: fall back to "no password" — the engine's own
            // auth refusal then says what is wrong, as it did before the prompt existed. The newline
            // still goes out when there is anywhere for it to go, so the user's shell prompt does
            // not sit glued to the half-printed question.
            try { Console.Error.WriteLine(); } catch { /* nowhere left to say it */ }
            return null;
        }
    }
}
