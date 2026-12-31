using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <summary>
/// A made-up Claude, for developing on Windows. "ask" makes it ask for an OK, and "sudo" for a password too. Program.cs
/// never uses it on Linux or outside development.
/// </summary>
public sealed class SampleClaudeControl : IClaudeControl
{
    private const string Earlier = "0f3a7c52-5f0e-4c39-9a55-0d5b6c0a1e11";

    public bool IsThere => true;

    public Task<ClaudeReply> AskAsync(ClaudeRequest request, CancellationToken cancellationToken) => Task.FromResult(request.Action switch
    {
        ClaudeAction.Status => new ClaudeReply(true, Status: new ClaudeWebStatus(true, true, "2.1.0")),
        ClaudeAction.Conversations => new ClaudeReply(true, Conversations: [new ClaudeConversationInfo(Earlier, "Why is the disk so full?", DateTimeOffset.Now.AddDays(-2))]),
        _ => new ClaudeReply(true, Lines: [Message("user", Words("Why is the disk so full?")), Message("assistant", Words("Old **Docker images** take 11 GB."))])
    });

    public Task<IClaudeConnection> OpenAsync(ClaudeRequest request, CancellationToken cancellationToken) => Task.FromResult<IClaudeConnection>(new Connection());

    private static JsonObject Words(string text) => new() { ["type"] = "text", ["text"] = text };
    private static string Message(string who, JsonObject part) =>
        new JsonObject { ["type"] = who, ["message"] = new JsonObject { ["role"] = who, ["content"] = new JsonArray(part) } }.ToJsonString();

    private sealed class Connection : IClaudeConnection
    {
        private readonly Channel<ClaudeEvent> _events = Channel.CreateUnbounded<ClaudeEvent>();
        private string _step = "";
        private bool _sudo;

        public async IAsyncEnumerable<ClaudeEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new ClaudeEvent(ClaudeEventKind.Ready);
            await foreach (var found in _events.Reader.ReadAllAsync(cancellationToken))
                yield return found;
        }

        public Task SendAsync(ClaudeCommand command, CancellationToken cancellationToken)
        {
            _ = AnswerAsync(command);
            return Task.CompletedTask;
        }

        private void Tell(string line) => _events.Writer.TryWrite(new ClaudeEvent(ClaudeEventKind.Output, line));

        private async Task AnswerAsync(ClaudeCommand command)
        {
            switch (command.Kind)
            {
                case ClaudeCommandKind.Say when command.Text!.Contains("ask") || command.Text.Contains("sudo"):
                    _sudo = command.Text.Contains("sudo");
                    _step = Guid.NewGuid().ToString();
                    var input = new JsonObject { ["command"] = _sudo ? "sudo systemctl restart ssh" : "touch notes.txt", ["description"] = "Does what you asked" };
                    Tell(Message("assistant", new JsonObject { ["type"] = "tool_use", ["id"] = _step, ["name"] = "Bash", ["input"] = input }));
                    Tell(new JsonObject { ["type"] = "control_request", ["request_id"] = "q", ["request"] = new JsonObject { ["subtype"] = "can_use_tool", ["tool_name"] = "Bash", ["tool_use_id"] = _step, ["input"] = input.DeepClone() } }.ToJsonString());
                    return;
                case ClaudeCommandKind.Allow when _sudo:
                    _events.Writer.TryWrite(new ClaudeEvent(ClaudeEventKind.AskPassword, "systemctl restart ssh", Guid.NewGuid().ToString()));
                    return;
                case ClaudeCommandKind.Allow or ClaudeCommandKind.Refuse or ClaudeCommandKind.Password:
                    bool well = command.Kind == ClaudeCommandKind.Allow || command is { Kind: ClaudeCommandKind.Password, Text: not null };
                    Tell(Message("user", new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = _step, ["content"] = well ? "Done." : "It wasn't allowed.", ["is_error"] = !well }));
                    break;
            }
            if (command.Kind != ClaudeCommandKind.Stop)
            {
                const string text = "This is a **sample**, because this computer isn't a Raspberry Pi.\n\n| Part | State |\n|---|---|\n| Processor | 48 °C |\n| Disk | 61% full |\n\nSay `ask` or `sudo` to see its questions.";
                foreach (string word in text.Split(' '))
                {
                    Tell(new JsonObject { ["type"] = "stream_event", ["event"] = new JsonObject { ["type"] = "content_block_delta", ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = word + " " } } }.ToJsonString());
                    await Task.Delay(40);
                }
                Tell(Message("assistant", Words(text)));
            }
            Tell("""{"type":"result","subtype":"success","is_error":false}""");
        }

        public ValueTask DisposeAsync()
        {
            _events.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
