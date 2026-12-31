using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <summary>Reaches Claude Code on this machine.</summary>
public interface IClaudeControl
{
    /// <summary>Whether somebody installed it. Quick, and only a first impression.</summary>
    bool IsThere { get; }

    Task<ClaudeReply> AskAsync(ClaudeRequest request, CancellationToken cancellationToken);
    Task<IClaudeConnection> OpenAsync(ClaudeRequest request, CancellationToken cancellationToken);
}

public sealed class SystemClaudeControl : IClaudeControl
{
    public bool IsThere => File.Exists("/usr/bin/claude") || File.Exists("/usr/local/bin/claude");
    public Task<ClaudeReply> AskAsync(ClaudeRequest request, CancellationToken cancellationToken) => ClaudeHelper.AskAsync(request, cancellationToken);
    public async Task<IClaudeConnection> OpenAsync(ClaudeRequest request, CancellationToken cancellationToken) => await ClaudeConnection.OpenAsync(request, cancellationToken);
}

/// <summary>Something in a chat. Never changes: a newer version takes its place.</summary>
public abstract record ClaudeItem(string Id);

public sealed record ClaudeSaid(string Id, string Text) : ClaudeItem(Id);

/// <param name="Growing">Whether Claude is still writing it.</param>
public sealed record ClaudeWrote(string Id, string Text, bool Growing = false) : ClaudeItem(Id);

public enum StepState { Running, Asking, Done, Failed, Refused, Stopped }

/// <summary>Something that Claude does, such as running a command.</summary>
/// <param name="Question">What to answer with an OK, while <see cref="StepState.Asking"/>.</param>
/// <param name="Reason">Why Claude Code asks, if it says so.</param>
public sealed record ClaudeStep(string Id, string Tool, JsonObject Input, StepState State = StepState.Running, string? Output = null,
    string? Question = null, string? Reason = null) : ClaudeItem(Id)
{
    /// <summary>The value of one of its inputs, or an empty text.</summary>
    public string this[string name] => Input[name] is JsonValue value ? value.TryGetValue(out string? text) ? text : value.ToJsonString() : "";
}

public enum PasswordState { Asking, Given, Refused, Over }

/// <param name="Command">What sudo is about to run.</param>
/// <param name="Again">Whether the last one was wrong.</param>
public sealed record ClaudePassword(string Id, string Command, bool Again, PasswordState State = PasswordState.Asking) : ClaudeItem(Id);

public enum ClaudeNoteKind { Stopped, Problem, Restarted }

public sealed record ClaudeNote(string Id, ClaudeNoteKind Kind, string Text = "") : ClaudeItem(Id);

/// <summary>
/// One person's chat with Claude. It doesn't belong to a page: it goes on when the browser is closed, and all of that
/// person's browsers show the same one.
/// </summary>
public sealed class ClaudeChat(IClaudeControl control, TimeProvider time, ILogger logger)
{
    private const int MaxItems = 600;
    private const int MaxOutput = 20_000;
    private const string SignInProblem =
        "Claude's sign-in doesn't work any more. Over SSH, start claude-pi and type /login. If you use an API key, run: claude-pi key";

    // Claude Code takes a few hundred MB. It carries on from where it was when somebody says something again.
    private static readonly TimeSpan MaxQuiet = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MaxWaiting = TimeSpan.FromHours(4);

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _opening = new(1);
    private IClaudeConnection? _connection;
    private CancellationTokenSource _over = new();
    private DateTimeOffset _lastActive;
    private bool _stopping;
    private int _count;

    /// <summary>Raised from any thread, and often while Claude writes.</summary>
    public event Action? Changed;

    public ImmutableList<ClaudeItem> Items { get; private set; } = [];

    /// <summary>Whether Claude is at work, or waits for an answer.</summary>
    public bool Busy { get; private set; }

    /// <summary>Whether Claude can't go on without an answer.</summary>
    public bool Waiting => Items.Any(i => i is ClaudeStep { State: StepState.Asking } or ClaudePassword { State: PasswordState.Asking });

    /// <summary>Whether there is something that nobody has looked at yet.</summary>
    public bool Unread { get; private set; }

    /// <summary>Why it takes longer, if Claude Code has to try again and again. Otherwise null.</summary>
    public string? Trouble { get; private set; }

    /// <summary>Which of the kept conversations this is, once Claude Code gave it a name.</summary>
    public string? Conversation { get; private set; }

    /// <summary>What <see cref="ClaudeAction.Status"/> said, once it all works.</summary>
    public ClaudeWebStatus? Status { get; private set; }

    public async Task<ClaudeReply> CheckAsync(string ticket, CancellationToken cancellationToken)
    {
        var reply = await control.AskAsync(new ClaudeRequest(ticket, ClaudeAction.Status), cancellationToken);
        if (reply.Status is { Installed: true, SignedIn: true } status)
            Status = status;
        return reply;
    }

    public void MarkRead()
    {
        if (!Unread)
            return;
        Unread = false;
        Changed?.Invoke();
    }

    /// <summary>Returns what went wrong, or null. What was typed is only lost if this returns null.</summary>
    /// <param name="language">The code of the page's language, which Claude answers in.</param>
    public async Task<string?> SayAsync(string ticket, string text, string language)
    {
        await _opening.WaitAsync();
        try
        {
            if (Busy)
                return "Claude is still at work.";
            if (_connection is null && await OpenAsync(ticket) is string problem)
                return problem;
            lock (_lock)
            {
                Add(new ClaudeSaid(NewId(), text));
                Busy = true;
                _stopping = false;
            }
            Changed?.Invoke();
            await SendAsync(new ClaudeCommand(ClaudeCommandKind.Say, text, Language: language));
            return null;
        }
        catch (Exception ex) when (IsProblem(ex))
        {
            logger.LogWarning(ex, "Claude can't be reached");
            return ex.Message;
        }
        finally
        {
            _opening.Release();
        }
    }

    public Task AnswerAsync(ClaudeStep step, bool allow)
    {
        lock (_lock)
        {
            if (Find<ClaudeStep>(step.Id) is not { State: StepState.Asking } current)
                return Task.CompletedTask;
            Replace(current with { State = allow ? StepState.Running : StepState.Refused, Question = null });
        }
        Changed?.Invoke();
        return SendAsync(new ClaudeCommand(allow ? ClaudeCommandKind.Allow : ClaudeCommandKind.Refuse, Id: step.Question));
    }

    /// <param name="password">Goes straight on to sudo and is kept nowhere. Null refuses.</param>
    public Task AnswerAsync(ClaudePassword question, string? password)
    {
        lock (_lock)
        {
            if (Find<ClaudePassword>(question.Id) is not { State: PasswordState.Asking } current)
                return Task.CompletedTask;
            Replace(current with { State = password is null ? PasswordState.Refused : PasswordState.Given });
        }
        Changed?.Invoke();
        return SendAsync(new ClaudeCommand(ClaudeCommandKind.Password, password, question.Id));
    }

    public Task StopAsync()
    {
        _stopping = true;
        return SendAsync(new ClaudeCommand(ClaudeCommandKind.Stop));
    }

    /// <summary>Starts an empty conversation. The one before is kept by Claude Code.</summary>
    public async Task StartNewAsync() => await ShowAsync(null, []);

    /// <summary>Shows an earlier conversation, to carry on with. Returns what went wrong, or null.</summary>
    public async Task<string?> ReturnToAsync(string ticket, string conversation)
    {
        var reply = await control.AskAsync(new ClaudeRequest(ticket, ClaudeAction.History, conversation), CancellationToken.None);
        if (reply.Lines is null)
            return reply.Problem ?? "Claude gave no answer.";
        await ShowAsync(conversation, reply.Lines);
        return null;
    }

    /// <summary>Ends Claude Code if nobody needs it now. Called now and then.</summary>
    public async Task RestAsync()
    {
        if (_connection is null || time.GetUtcNow() - _lastActive < (Waiting ? MaxWaiting : Busy ? TimeSpan.MaxValue : MaxQuiet))
            return;
        await _opening.WaitAsync();
        try
        {
            await CloseAsync();
            lock (_lock)
                Settle();
        }
        finally
        {
            _opening.Release();
        }
        Changed?.Invoke();
    }

    private async Task ShowAsync(string? conversation, IReadOnlyList<string> lines)
    {
        await _opening.WaitAsync();
        try
        {
            await CloseAsync();
            lock (_lock)
            {
                Items = [];
                Conversation = conversation;
                foreach (string line in lines)
                    Read(line, earlier: true);
                Settle();
                Unread = false;
            }
        }
        finally
        {
            _opening.Release();
        }
        Changed?.Invoke();
    }

    private async Task<string?> OpenAsync(string ticket)
    {
        _over = new CancellationTokenSource();
        var connection = await control.OpenAsync(new ClaudeRequest(ticket, ClaudeAction.Chat, Conversation), _over.Token);
        var events = connection.ReadAsync(_over.Token).GetAsyncEnumerator(_over.Token);
        try
        {
            bool answered = await events.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            if (!answered || events.Current.Kind != ClaudeEventKind.Ready)
            {
                string? problem = answered ? events.Current.Text : null;
                await connection.DisposeAsync();
                return problem ?? "Claude gave no answer.";
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        _connection = connection;
        _lastActive = time.GetUtcNow();
        _ = ListenAsync(connection, events);
        return null;
    }

    private async Task CloseAsync()
    {
        var connection = _connection;
        _connection = null;
        await _over.CancelAsync();
        if (connection is not null)
            await connection.DisposeAsync();
    }

    private async Task ListenAsync(IClaudeConnection connection, IAsyncEnumerator<ClaudeEvent> events)
    {
        string? problem = null;
        try
        {
            while (await events.MoveNextAsync())
            {
                _lastActive = time.GetUtcNow();
                var found = events.Current;
                if (found.Kind == ClaudeEventKind.Ended)
                {
                    problem = found.Text;
                    break;
                }
                lock (_lock)
                {
                    if (_connection != connection)
                        return;
                    if (found is { Kind: ClaudeEventKind.Output, Text: { } line })
                        Read(line, earlier: false);
                    else if (found is { Kind: ClaudeEventKind.AskPassword, Text: { } command, Id: { } id })
                        Add(new ClaudePassword(id, command, found.Again));
                    else if (found is { Kind: ClaudeEventKind.PasswordOver, Id: { } over } && Find<ClaudePassword>(over) is { State: PasswordState.Asking } password)
                        Replace(password with { State = PasswordState.Over });
                    Unread = true;
                }
                Changed?.Invoke();
            }
        }
        catch (Exception ex) when (IsProblem(ex))
        {
            problem = ex.Message;
        }
        lock (_lock)
        {
            // Somebody closed it, or it is about another one already.
            if (_connection != connection)
                return;
            _connection = null;
            if (Busy || problem is not null)
                Add(new ClaudeNote(NewId(), ClaudeNoteKind.Problem, problem ?? "Claude ended before it was done."));
            Settle();
        }
        await connection.DisposeAsync();
        Changed?.Invoke();
    }

    private async Task SendAsync(ClaudeCommand command)
    {
        _lastActive = time.GetUtcNow();
        try
        {
            if (_connection is { } connection)
                await connection.SendAsync(command, _over.Token);
        }
        catch (Exception ex) when (IsProblem(ex))
        {
            // ListenAsync notices too, and says so in the chat.
            logger.LogWarning(ex, "Claude is gone");
        }
    }

    private static bool IsProblem(Exception ex) => ex is IOException or SocketException or OperationCanceledException or TimeoutException or JsonException or ObjectDisposedException;

    /// <summary>Nothing goes on any more.</summary>
    private void Settle()
    {
        Busy = false;
        Trouble = null;
        Items = Items.ConvertAll(i => i switch
        {
            ClaudeStep { State: StepState.Running or StepState.Asking } step => step with { State = StepState.Stopped, Question = null },
            ClaudePassword { State: PasswordState.Asking } password => password with { State = PasswordState.Over },
            ClaudeWrote { Growing: true } text => text with { Growing = false },
            _ => i
        });
    }

    /// <summary>Takes in one line of what Claude Code reports. What it doesn't know is left out, as newer versions say more.</summary>
    private void Read(string line, bool earlier)
    {
        JsonObject? found;
        try
        {
            found = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return;
        }
        // Not what a helper of Claude's says to Claude.
        if (found is null || Text(found["parent_tool_use_id"]) is not null)
            return;

        if (Text(found["type"]) == "system" && Text(found["subtype"]) == "api_retry")
        {
            Trouble = Text(found["error"]) == "authentication_failed" ? SignInProblem : "Anthropic can't be reached right now. Claude keeps trying.";
            return;
        }
        Trouble = null;

        switch (Text(found["type"]))
        {
            case "system" when Text(found["subtype"]) == "init":
                Conversation = Text(found["session_id"]) ?? Conversation;
                break;

            case "stream_event" when found["event"] is JsonObject part:
                if (Text(part["type"]) == "content_block_delta" && Text(part["delta"]?["type"]) == "text_delta" && Text(part["delta"]?["text"]) is { } more)
                {
                    if (Items.LastOrDefault() is ClaudeWrote { Growing: true } growing)
                        Replace(growing with { Text = growing.Text + more });
                    else
                        Add(new ClaudeWrote(NewId(), more, Growing: true));
                }
                break;

            case "assistant" when Text(found["error"]) == "authentication_failed":
                Add(new ClaudeNote(NewId(), ClaudeNoteKind.Problem, SignInProblem));
                break;

            case "assistant":
                foreach (var part in Parts(found))
                    if (Text(part["type"]) == "text" && Text(part["text"]) is { } text)
                    {
                        // The whole text, after its pieces.
                        if (Items.LastOrDefault() is ClaudeWrote { Growing: true } growing)
                            Replace(growing with { Text = text, Growing = false });
                        else if (!string.IsNullOrWhiteSpace(text))
                            Add(new ClaudeWrote(NewId(), text));
                    }
                    else if (Text(part["type"]) == "tool_use" && Text(part["id"]) is { } id && Text(part["name"]) is { } tool && Find<ClaudeStep>(id) is null)
                        Add(new ClaudeStep(id, tool, part["input"]?.DeepClone() as JsonObject ?? []));
                break;

            case "user":
                foreach (var part in Parts(found))
                    if (Text(part["type"]) == "tool_result" && Find<ClaudeStep>(Text(part["tool_use_id"]) ?? "") is { } step)
                    {
                        string output = string.Join('\n', Texts(part["content"]));
                        Replace(step with
                        {
                            Output = output.Length > MaxOutput ? output[..MaxOutput] + "…" : output,
                            State = step.State == StepState.Refused ? step.State : part["is_error"] is JsonValue error && error.TryGetValue(out bool failed) && failed ? _stopping ? StepState.Stopped : StepState.Failed : StepState.Done
                        });
                    }
                    else if (Text(part["type"]) == "text" && Text(part["text"]) is { } said)
                    {
                        if (said.StartsWith("[Request interrupted", StringComparison.Ordinal))
                            Add(new ClaudeNote(NewId(), ClaudeNoteKind.Stopped));
                        // Otherwise it is already there. Those with a tag come from the program itself.
                        else if (earlier && !string.IsNullOrWhiteSpace(said) && !said.StartsWith('<'))
                            Add(new ClaudeSaid(NewId(), said));
                    }
                break;

            case "control_request" when found["request"] is JsonObject request && Text(request["subtype"]) == "can_use_tool":
                string question = Text(found["request_id"]) ?? "";
                string about = Text(request["tool_use_id"]) ?? question;
                var asked = Find<ClaudeStep>(about) ?? new ClaudeStep(about, Text(request["tool_name"]) ?? "", []);
                Replace(asked with
                {
                    // What will really happen, if it isn't what Claude first said.
                    Input = request["input"]?.DeepClone() as JsonObject ?? [], State = StepState.Asking, Question = question,
                    Reason = Text(request["decision_reason_type"]) == "rule" ? null : Text(request["decision_reason"])
                });
                break;

            // Claude Code doesn't need an answer any more.
            case "control_cancel_request" when Items.OfType<ClaudeStep>().FirstOrDefault(s => s.Question == Text(found["request_id"])) is { } cancelled:
                Replace(cancelled with { State = StepState.Stopped, Question = null });
                break;

            case "result":
                bool wrong = found["is_error"] is JsonValue isError && isError.TryGetValue(out bool yes) && yes;
                string? why = Text(found["result"]) ?? string.Join('\n', Texts(found["errors"]));
                // Often its last words already say it.
                if (wrong && !_stopping && Items.LastOrDefault() is not ClaudeNote { Kind: ClaudeNoteKind.Problem } && (Items.LastOrDefault() as ClaudeWrote)?.Text != why)
                    Add(new ClaudeNote(NewId(), ClaudeNoteKind.Problem, string.IsNullOrWhiteSpace(why) ? "Claude ended before it was done." : why));
                _stopping = false;
                Settle();
                break;
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonArray parts => parts.Select(p => Text(p) ?? Text((p as JsonObject)?["text"])).OfType<string>(),
        _ => Text(node) is { } text ? [text] : []
    };

    private static IEnumerable<JsonObject> Parts(JsonObject message) => message["message"]?["content"] switch
    {
        JsonArray parts => parts.OfType<JsonObject>().ToList(),
        JsonValue value when Text(value) is { } text => [new JsonObject { ["type"] = "text", ["text"] = text }],
        _ => []
    };

    private string NewId() => $"i{++_count}";

    private T? Find<T>(string id) where T : ClaudeItem => Items.LastOrDefault(i => i.Id == id) as T;

    private void Add(ClaudeItem item)
    {
        Items = Items.Add(item);
        if (Items.Count > MaxItems)
            Items = Items.RemoveRange(0, Items.Count - MaxItems);
    }

    private void Replace(ClaudeItem item)
    {
        int index = Items.FindLastIndex(i => i.Id == item.Id);
        if (index < 0)
            Add(item);
        else
            Items = Items.SetItem(index, item);
    }
}

/// <summary>Everybody's chat with Claude.</summary>
public sealed class ClaudeChats(IClaudeControl control, TimeProvider time, ILogger<ClaudeChats> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, ClaudeChat> _chats = new();

    public bool IsThere => control.IsThere;

    /// <param name="user">Who logged in.</param>
    public ClaudeChat For(string user) => _chats.GetOrAdd(user, _ => new ClaudeChat(control, time, logger));

    public Task<ClaudeReply> ListAsync(string ticket, CancellationToken cancellationToken) =>
        control.AskAsync(new ClaudeRequest(ticket, ClaudeAction.Conversations), cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                foreach (var chat in _chats.Values)
                    await chat.RestAsync();
        }
        catch (OperationCanceledException)
        {
            // The web app ends.
        }
    }
}
