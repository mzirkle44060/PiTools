namespace DotnetLinuxWeb.Machine;

/// <summary>Lets a page put a question in the chat window, for its reader to look over and send.</summary>
public sealed class ClaudeDesk
{
    public event Action<string>? Asked;

    public void Ask(string question) => Asked?.Invoke(question);
}
