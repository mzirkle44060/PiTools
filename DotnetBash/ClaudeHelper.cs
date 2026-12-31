using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DotnetBash;

public enum ClaudeAction { Status, Conversations, History, Chat }

/// <param name="Ticket">Proves who logged in. Not only for admins: everybody uses Claude as themselves.</param>
/// <param name="Conversation">Which earlier one to show or to carry on with, or null for a new one.</param>
public sealed record ClaudeRequest(string Ticket, ClaudeAction Action, string? Conversation = null);

/// <param name="Installed">Also that sudo asks Claude for a password of its own. See <see cref="ClaudeManager.KeepSudoApartAsync"/>.</param>
public sealed record ClaudeWebStatus(bool Installed, bool SignedIn, string? Version);

/// <param name="Title">What it started with.</param>
public sealed record ClaudeConversationInfo(string Id, string Title, DateTimeOffset Last);

/// <param name="Lines">An earlier conversation, as Claude Code itself reports one while it goes on.</param>
public sealed record ClaudeReply(
    bool Done, string? Problem = null, string? Text = null, ClaudeWebStatus? Status = null,
    IReadOnlyList<ClaudeConversationInfo>? Conversations = null, IReadOnlyList<string>? Lines = null) : IHelperReply;

public enum ClaudeCommandKind { Say, Allow, Refuse, Password, Stop }

/// <summary>What a person does in a chat.</summary>
/// <param name="Id">What they answer, for all but the first and the last.</param>
/// <param name="Text">What they say, or their password. Null refuses to give one.</param>
/// <param name="Language">With what they say: the code of the language to answer in, such as "es". One of <see cref="Texts.Languages"/>.</param>
public sealed record ClaudeCommand(ClaudeCommandKind Kind, string? Text = null, string? Id = null, string? Language = null)
{
    // Keeps passwords out of anything that prints this.
    public override string ToString() => $"{Kind}";
}

public enum ClaudeEventKind { Ready, Output, AskPassword, PasswordOver, Ended, Refused }

/// <summary>What comes back in a chat.</summary>
/// <param name="Text">
/// For <see cref="ClaudeEventKind.Output"/>, a line of JSON from Claude Code. For <see cref="ClaudeEventKind.AskPassword"/>,
/// the command that sudo is about to run. Otherwise, what went wrong, or null.
/// </param>
/// <param name="Again">Whether the last password for the same command was wrong.</param>
public sealed record ClaudeEvent(ClaudeEventKind Kind, string? Text = null, string? Id = null, bool Again = false);

/// <summary>A chat with Claude. Goes on until it is disposed or Claude ends.</summary>
public interface IClaudeConnection : IAsyncDisposable
{
    IAsyncEnumerable<ClaudeEvent> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Only after <see cref="ClaudeEventKind.Ready"/>.</summary>
    Task SendAsync(ClaudeCommand command, CancellationToken cancellationToken);
}

/// <summary>A chat through the helper, for the program without rights.</summary>
public sealed class ClaudeConnection : IClaudeConnection
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _writing = new(1);

    private ClaudeConnection(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket);
        _reader = new StreamReader(_stream, Encoding.UTF8);
    }

    public static async Task<ClaudeConnection> OpenAsync(ClaudeRequest request, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(ClaudeHelper.SocketPath), cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        var connection = new ClaudeConnection(socket);
        await connection.WriteAsync(request, cancellationToken);
        return connection;
    }

    public async IAsyncEnumerable<ClaudeEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await _reader.ReadLineAsync(cancellationToken) is string line)
            if (JsonSerializer.Deserialize<ClaudeEvent>(line) is { } found)
                yield return found;
    }

    public Task SendAsync(ClaudeCommand command, CancellationToken cancellationToken) => WriteAsync(command, cancellationToken);

    private async Task WriteAsync<T>(T message, CancellationToken cancellationToken)
    {
        await _writing.WaitAsync(cancellationToken);
        try
        {
            await _stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n"), cancellationToken);
        }
        finally
        {
            _writing.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _reader.Dispose();
        await _stream.DisposeAsync();
        _socket.Dispose();
    }
}

/// <summary>
/// Lets the web app talk to Claude Code, which runs as the person who logged in, with the same guide and rules as
/// "claude-pi". The helper itself runs as root, only to become that person, and to pass on passwords to sudo.
/// </summary>
public static partial class ClaudeHelper
{
    internal const string SocketPath = "/run/webdevkit-claude.sock";

    private const string App = "/opt/dotnet-linux-utils";
    private const string Program = $"{App}/DotnetLinuxUtils";
    private const string SudoPath = "/usr/bin/sudo";
    private const string AskFolder = "/run/webdevkit-claude";
    private const int MaxText = 100_000;

    /// <summary>Asks the helper. For the program without rights.</summary>
    public static Task<ClaudeReply> AskAsync(ClaudeRequest request, CancellationToken cancellationToken = default) =>
        HelperSocket.AskAsync<ClaudeRequest, ClaudeReply>(SocketPath, request, TimeSpan.FromSeconds(60), cancellationToken);

    /// <summary>Handles one request or a whole chat. For the helper, which runs as root.</summary>
    [SupportedOSPlatform("linux")]
    public static async Task AnswerAsync(Stream input, Stream output, ICommandRunner runner, Action<string> audit)
    {
        var request = await HelperSocket.ReadRequestAsync<ClaudeRequest>(input);
        bool chat = request?.Action == ClaudeAction.Chat;
        Task RefuseAsync(string why) => chat ? HelperSocket.ReplyAsync(output, new ClaudeEvent(ClaudeEventKind.Refused, why))
            : HelperSocket.ReplyAsync(output, new ClaudeReply(false, why));

        if (request is not { Ticket: string ticket } || request.Conversation is { } id && !Guid.TryParseExact(id, "D", out _))
        {
            await RefuseAsync("That request makes no sense.");
            return;
        }
        if (AdminTicket.Check(ticket) is not string name)
        {
            audit("Refused: not a valid login");
            await RefuseAsync("Your login is no longer valid. Log out and in again.");
            return;
        }
        var account = (await runner.RunAsync("getent", ["passwd", "--", name])).StandardOutput.TrimEnd('\n').Split(':');
        if (account.Length < 7 || !uint.TryParse(account[2], out uint user) || !uint.TryParse(account[3], out _) || !Directory.Exists(account[5]))
        {
            await RefuseAsync("Your account has no home folder on this machine, which Claude needs.");
            return;
        }
        if (user == 0)
        {
            await RefuseAsync("Claude doesn't run as root. Log in as a normal user of this machine.");
            return;
        }
        try
        {
            if (chat)
                await ChatAsync(request, name, account, input, output, runner, audit);
            else
                await HelperSocket.ReplyAsync(output, await LookAsync(request, account, runner));
        }
        catch (Exception ex) when (ex is CommandFailedException or IOException or JsonException or InvalidOperationException)
        {
            await RefuseAsync(ex.Message);
        }
    }

    [SupportedOSPlatform("linux")]
    private static async Task<ClaudeReply> LookAsync(ClaudeRequest request, string[] account, ICommandRunner runner)
    {
        // Runs as that person, because it reads files that they can change.
        async Task<T> AskAsync<T>(params string[] arguments)
        {
            var result = await runner.RunAsync("setpriv", Become(account, null, [Program, "claude-pi", .. arguments]), TimeSpan.FromSeconds(45));
            result.EnsureSuccess("Asking Claude Code");
            return JsonSerializer.Deserialize<T>(result.StandardOutput) ?? throw new JsonException("Claude Code gave no answer.");
        }

        return request.Action switch
        {
            ClaudeAction.Status => new ClaudeReply(true, Status: await AskAsync<ClaudeWebStatus>("web-status") is var status
                && new ClaudeManager(runner, account[5]).KeepsSudoApart ? status : status with { Installed = false }),
            ClaudeAction.Conversations => new ClaudeReply(true, Conversations: await AskAsync<List<ClaudeConversationInfo>>("web-conversations")),
            ClaudeAction.History when request.Conversation is { } id => new ClaudeReply(true, Lines: await AskAsync<List<string>>("web-history", id)),
            _ => new ClaudeReply(false, "That request makes no sense.")
        };
    }

    /// <summary>What setpriv needs to run something as somebody, with nothing from this program's own surroundings.</summary>
    private static List<string> Become(string[] account, string? askSocket, IEnumerable<string> command)
    {
        List<string> arguments =
        [
            $"--reuid={account[2]}", $"--regid={account[3]}", "--init-groups", "--inh-caps=-all", "--", "env", "-i", $"--chdir={account[5]}",
            $"HOME={account[5]}", $"USER={account[0]}", $"LOGNAME={account[0]}", "SHELL=/bin/bash", "LANG=C.UTF-8", "DOTNET_LINUX_UTILS_QUIET=1",
            $"PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:{account[5]}/.local/bin"
        ];
        if (askSocket is not null)
            arguments.Add($"WEBDEVKIT_ASK={askSocket}");
        arguments.AddRange(command);
        return arguments;
    }

    /// <summary>
    /// What Claude has to know besides the message. It can't go in the guide that Claude Code starts with, because a
    /// conversation keeps the one that it began with, maybe in another language or outside the web app.
    /// </summary>
    /// <param name="moved">Whether this conversation may have begun somewhere else.</param>
    private static string? MakeNote(string? code, bool moved)
    {
        string? name = code switch
        {
            "en" => "English", "es" => "Spanish", "fr" => "French", "de" => "German", "ja" => "Japanese", "zh" => "Simplified Chinese", _ => null
        };
        var note = new StringBuilder();
        if (moved && File.Exists($"{App}/claude/guide-web.md"))
            note.AppendLine(File.ReadAllText($"{App}/claude/guide-web.md").Trim()).AppendLine();
        if (name is not null)
            note.AppendLine($"""
                The web app is set to {name}. Until you hear otherwise, write everything that the owner reads in {name}, whatever
                language their messages or earlier parts of the conversation are in: your answers, the descriptions of your commands,
                and your lists of what to do. Only use another language if they ask you for it. Commands, file names, settings and
                quotes from logs stay as they are. Don't mention this note.
                """);
        // The web app doesn't show texts that begin with a tag.
        return note.Length == 0 ? null : $"<web-app>\n{note.ToString().Trim()}\n</web-app>";
    }

    [SupportedOSPlatform("linux")]
    private static async Task ChatAsync(ClaudeRequest request, string name, string[] account, Stream input, Stream output, ICommandRunner runner, Action<string> audit)
    {
        using var over = new CancellationTokenSource();
        var writing = new SemaphoreSlim(1);
        async Task TellAsync(ClaudeEvent found)
        {
            await writing.WaitAsync();
            try
            {
                await HelperSocket.ReplyAsync(output, found);
            }
            finally
            {
                writing.Release();
            }
        }

        // sudo asks for passwords here. Only that person can connect, and what connects is checked too.
        Directory.CreateDirectory(AskFolder);
        File.SetUnixFileMode(AskFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        // Left behind if this was ended the hard way.
        foreach (string old in Directory.GetFiles(AskFolder).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
            File.Delete(old);
        string askPath = $"{AskFolder}/{Guid.NewGuid():N}";
        using var askSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        askSocket.Bind(new UnixDomainSocketEndPoint(askPath));
        File.SetUnixFileMode(askPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        (await runner.RunAsync("chown", ["--", account[2], askPath])).EnsureSuccess("Preparing the password box");
        askSocket.Listen(4);

        List<string> command = ["/usr/bin/claude-pi", "web"];
        if (request.Conversation is not null)
            command.AddRange(["--resume", request.Conversation]);
        using var claude = new Process
        {
            StartInfo = new ProcessStartInfo("setpriv", Become(account, askPath, command))
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            }
        };
        var passwords = new ConcurrentDictionary<string, TaskCompletionSource<string?>>();
        // What Claude asked permission for. It gets back exactly that, whatever the web app says.
        var questions = new ConcurrentDictionary<string, JsonNode?>();
        var errors = new StringBuilder();
        try
        {
            claude.Start();
            var says = new StreamWriter(claude.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            await TellAsync(new ClaudeEvent(ClaudeEventKind.Ready));
            audit($"{name} talks to Claude in the web app");

            var asking = AnswerPasswordsAsync(askSocket, TellAsync, passwords, name, audit, over.Token);
            var reading = Task.Run(async () =>
            {
                while (await claude.StandardOutput.ReadLineAsync(over.Token) is string line)
                {
                    if (line.Contains("\"control_request\"", StringComparison.Ordinal) && JsonNode.Parse(line) is JsonObject question
                        && (string?)question["type"] == "control_request" && (string?)question["request_id"] is string questionId)
                        questions[questionId] = question["request"]?["input"]?.DeepClone();
                    await TellAsync(new ClaudeEvent(ClaudeEventKind.Output, line));
                }
            });
            var complaining = Task.Run(async () =>
            {
                while (await claude.StandardError.ReadLineAsync(over.Token) is string line)
                    if (errors.Length < 4000)
                        errors.AppendLine(line);
            });
            var listening = Task.Run(async () =>
            {
                string? told = null;
                bool first = true;
                using var lines = new StreamReader(input, Encoding.UTF8, false, 4096, leaveOpen: true);
                while (await lines.ReadLineAsync(over.Token) is string line)
                    if (JsonSerializer.Deserialize<ClaudeCommand>(line) is { } wish && Translate(wish, questions, passwords) is { } message)
                    {
                        if (wish.Kind == ClaudeCommandKind.Say && (first || wish.Language != told))
                        {
                            if (MakeNote(wish.Language, first && request.Conversation is not null) is { } note)
                                message["message"]!["content"]!.AsArray().Add(new JsonObject { ["type"] = "text", ["text"] = note });
                            (first, told) = (false, wish.Language);
                        }
                        await says.WriteLineAsync(message.ToJsonString());
                    }
            });

            // The web app is gone, or Claude is.
            await Task.WhenAny(reading, listening);
            if (listening.IsCompleted && !reading.IsCompleted)
                return;
            await claude.WaitForExitAsync(over.Token).WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAny(complaining, Task.Delay(500));
            await TellAsync(new ClaudeEvent(ClaudeEventKind.Ended, errors.Length > 0 && claude.ExitCode != 0 ? errors.ToString().Trim() : null));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            // The other side hung up.
        }
        finally
        {
            over.Cancel();
            foreach (var waiting in passwords.Values)
                waiting.TrySetResult(null);
            try
            {
                if (!claude.HasExited)
                    claude.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Never started.
            }
            File.Delete(askPath);
        }
    }

    /// <summary>Returns what to tell Claude Code, or null if it is about something else or makes no sense.</summary>
    private static JsonObject? Translate(ClaudeCommand wish, ConcurrentDictionary<string, JsonNode?> questions, ConcurrentDictionary<string, TaskCompletionSource<string?>> passwords)
    {
        switch (wish.Kind)
        {
            case ClaudeCommandKind.Say when wish.Text is { Length: > 0 and <= MaxText } text:
                return new JsonObject
                {
                    ["type"] = "user", ["parent_tool_use_id"] = null, ["session_id"] = "",
                    ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) }
                };

            case ClaudeCommandKind.Allow or ClaudeCommandKind.Refuse when wish.Id is { } id && questions.TryRemove(id, out var asked):
                var answer = wish.Kind == ClaudeCommandKind.Allow
                    ? new JsonObject { ["behavior"] = "allow", ["updatedInput"] = asked ?? new JsonObject() }
                    : new JsonObject { ["behavior"] = "deny", ["message"] = "The owner refused this. Don't look for another way to do it. Ask what they would like instead." };
                return new JsonObject
                {
                    ["type"] = "control_response",
                    ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = id, ["response"] = answer }
                };

            case ClaudeCommandKind.Password when wish.Id is { } id && passwords.TryRemove(id, out var waiting):
                waiting.TrySetResult(wish.Text is { Length: > 0 and < 1000 } password && !password.Any(char.IsControl) ? password : null);
                return null;

            case ClaudeCommandKind.Stop:
                // A command that waits for a password would otherwise go on waiting.
                foreach (var waitingId in passwords.Keys)
                    if (passwords.TryRemove(waitingId, out var stopped))
                        stopped.TrySetResult(null);
                return new JsonObject
                {
                    ["type"] = "control_request", ["request_id"] = Guid.NewGuid().ToString(), ["request"] = new JsonObject { ["subtype"] = "interrupt" }
                };

            default:
                return null;
        }
    }

    [SupportedOSPlatform("linux")]
    private static async Task AnswerPasswordsAsync(Socket listener, Func<ClaudeEvent, Task> tell, ConcurrentDictionary<string, TaskCompletionSource<string?>> passwords,
        string name, Action<string> audit, CancellationToken cancellationToken)
    {
        int lastSudo = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var asker = await listener.AcceptAsync(cancellationToken);
                if (WhatSudoRuns(asker) is not var (sudo, command))
                {
                    audit($"Refused a password for {name}: it wasn't sudo that asked");
                    continue;
                }
                string id = Guid.NewGuid().ToString();
                var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                passwords[id] = answer;
                await tell(new ClaudeEvent(ClaudeEventKind.AskPassword, command, id, Again: sudo == lastSudo));
                lastSudo = sudo;
                // It never sends anything, so this only ends when sudo gave up, such as because Claude stopped the command.
                var gone = asker.ReceiveAsync(new byte[1], cancellationToken).AsTask();
                if (await Task.WhenAny(answer.Task, gone) == gone)
                {
                    passwords.TryRemove(id, out _);
                    await tell(new ClaudeEvent(ClaudeEventKind.PasswordOver, null, id));
                    continue;
                }
                string? password = await answer.Task;
                audit($"{name} {(password is null ? "refused" : "gave")} the password for: {command}");
                if (password is not null)
                    await asker.SendAsync(Encoding.UTF8.GetBytes(password + "\n"), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException)
            {
                // Whoever asked is gone.
            }
        }
    }

    /// <summary>
    /// Makes sure that it is really sudo that waits for the answer, and returns its process and what it is about to run. Not
    /// what somebody says it is: what Claude reads could have talked it into a trick.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static (int Sudo, string Command)? WhatSudoRuns(Socket asker)
    {
        const int socketLevel = 1, peerCredentials = 17;
        Span<byte> peer = stackalloc byte[12];
        asker.GetRawSocketOption(socketLevel, peerCredentials, peer);
        int process = BitConverter.ToInt32(peer);
        try
        {
            if (File.ResolveLinkTarget($"/proc/{process}/exe", false)?.FullName != Program)
                return null;
            int parent = int.Parse(File.ReadLines($"/proc/{process}/status").First(l => l.StartsWith("PPid:", StringComparison.Ordinal))[5..]);
            // Nobody but root can start a program that runs as root, except through sudo itself.
            if (File.ResolveLinkTarget($"/proc/{parent}/exe", false)?.FullName != SudoPath
                || File.ReadLines($"/proc/{parent}/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal)).Split('\t')[2] != "0")
                return null;
            // What it prints has to go to sudo and nowhere else.
            string? pipe = new FileInfo($"/proc/{process}/fd/1").LinkTarget;
            if (pipe?.StartsWith("pipe:", StringComparison.Ordinal) != true || !Directory.GetFiles($"/proc/{parent}/fd").Any(f => new FileInfo(f).LinkTarget == pipe))
                return null;
            var arguments = File.ReadAllText($"/proc/{parent}/cmdline").TrimEnd('\0').Split('\0').Skip(1).SkipWhile(a => a is "-k" or "-A");
            return (parent, string.Join(' ', arguments.Select(Quote)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // Shows characters that can't be seen, so that the command looks like what it is.
    private static string Quote(string argument) => PlainArgument().IsMatch(argument) ? argument
        : $"'{string.Concat(argument.Select(c => c == '\'' ? "'\\''" : c is '\n' ? "\n" : char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? $"\\u{(int)c:x4}" : c.ToString()))}'";

    [GeneratedRegex(@"^[A-Za-z0-9_./:=@%+,-]+$")]
    private static partial Regex PlainArgument();
}
