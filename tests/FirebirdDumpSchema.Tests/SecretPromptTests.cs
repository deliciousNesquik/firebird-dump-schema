namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="SecretPrompt.For"/>: the environment's <c>ISC_PASSWORD</c> wins without a prompt;
/// an unset (or empty) one prompts only when the input is an interactive terminal, and what the
/// reader returns is what the run uses — null included, meaning "no password", which is what the
/// engine's own auth refusal answers to. The seams are static like the factories', so each test
/// replaces them and restores them in its own finally.
/// </summary>
public class SecretPromptTests
{
    const string Prompt = "ISC_PASSWORD: ";

    private static IReadOnlyDictionary<string, string?> Env(params (string Key, string? Value)[] pairs)
    {
        var env = new Dictionary<string, string?>();
        foreach (var (key, value) in pairs)
        {
            env[key] = value;
        }
        return env;
    }

    [Fact]
    public void An_env_password_is_used_and_nothing_is_read()
    {
        string? prompted = null;
        try
        {
            SecretPrompt.Read = text => throw new InvalidOperationException("the prompt must not run");
            SecretPrompt.InputInteractive = () => true;

            prompted = SecretPrompt.For(Env(("ISC_PASSWORD", "pw")));
        }
        finally
        {
            SecretPrompt.Reset();
        }

        Assert.Equal("pw", prompted);
    }

    [Fact]
    public void An_interactive_terminal_is_asked_and_its_answer_is_used()
    {
        string? read = null;
        string? prompted = null;
        try
        {
            SecretPrompt.InputInteractive = () => true;
            SecretPrompt.Read = text => { read = text; return "typed"; };

            prompted = SecretPrompt.For(Env(("FB_DATABASE", "x")));
        }
        finally
        {
            SecretPrompt.Reset();
        }

        Assert.Equal(Prompt, read);
        Assert.Equal("typed", prompted);
    }

    [Fact]
    public void A_non_interactive_input_is_never_asked()
    {
        string? prompted = null;
        try
        {
            SecretPrompt.InputInteractive = () => false;
            SecretPrompt.Read = text => throw new InvalidOperationException("the prompt must not run");

            prompted = SecretPrompt.For(Env(("FB_DATABASE", "x")));
        }
        finally
        {
            SecretPrompt.Reset();
        }

        Assert.Null(prompted);
    }

    [Fact]
    public void An_empty_env_password_counts_as_unset_and_prompts()
    {
        string? prompted = null;
        try
        {
            SecretPrompt.InputInteractive = () => true;
            SecretPrompt.Read = text => "typed";

            prompted = SecretPrompt.For(Env(("ISC_PASSWORD", "")));
        }
        finally
        {
            SecretPrompt.Reset();
        }

        Assert.Equal("typed", prompted);
    }

    [Fact]
    public void A_null_answer_stays_null()
    {
        string? prompted = null;
        try
        {
            SecretPrompt.InputInteractive = () => true;
            SecretPrompt.Read = text => null;

            prompted = SecretPrompt.For(Env(("FB_DATABASE", "x")));
        }
        finally
        {
            SecretPrompt.Reset();
        }

        Assert.Null(prompted);
    }
}
