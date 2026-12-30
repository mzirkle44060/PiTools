using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Threading.Channels;

namespace DotnetBash;

public enum LogAction { Read, Follow, Details, Keep, DoNotKeep }

/// <param name="Cursor">Which entry, for its details.</param>
public sealed record LogRequest(string AdminTicket, LogAction Action, LogQuery? Query = null, string? Cursor = null);

/// <param name="Entry">A new entry, while following the log.</param>
/// <param name="Details">Everything that the log knows about one entry.</param>
public sealed record LogReply(
    bool Done, string? Problem = null, string? Text = null, LogResult? Result = null, LogKeeping? Keeping = null,
    LogEntry? Entry = null, IReadOnlyList<KeyValuePair<string, string>>? Details = null) : IHelperReply;

/// <summary>Lets a program without any rights search the whole system log, for an admin who logged in.</summary>
public static class LogHelper
{
    private const string SocketPath = "/run/webdevkit-log.sock";

    /// <summary>Asks the helper. For the program without rights. If this is canceled, the helper stops looking.</summary>
    public static Task<LogReply> AskAsync(LogRequest request, CancellationToken cancellationToken = default) =>
        HelperSocket.AskAsync<LogRequest, LogReply>(SocketPath, request, TimeSpan.FromSeconds(60), cancellationToken);

    /// <summary>Returns new entries as they come. Ends if the helper does.</summary>
    public static IAsyncEnumerable<LogReply> FollowAsync(LogRequest request, CancellationToken cancellationToken) =>
        HelperSocket.AskForManyAsync<LogRequest, LogReply>(SocketPath, request, cancellationToken);

    /// <summary>Handles one request. For the helper, which runs as root.</summary>
    [SupportedOSPlatform("linux")]
    public static async Task AnswerAsync(Stream input, Stream output, ICommandRunner runner, Action<string> audit)
    {
        var request = await HelperSocket.ReadRequestAsync<LogRequest>(input);
        if (request is not { AdminTicket: string })
        {
            await HelperSocket.ReplyAsync(output, new LogReply(false, "That request makes no sense."));
            return;
        }
        string? user = await AdminTicket.CheckAdminAsync(request.AdminTicket, runner);
        if (user is null)
        {
            audit("Refused: not a valid admin login");
            await HelperSocket.ReplyAsync(output, new LogReply(false, "Your admin login is no longer valid. Log out and in again."));
            return;
        }

        using var gone = new CancellationTokenSource();
        _ = WatchAsync(input, gone);
        try
        {
            if (request.Action == LogAction.Follow)
                await FollowAsync(request.Query ?? new LogQuery(), output, runner, gone.Token);
            else
                await HelperSocket.ReplyAsync(output, await HandleAsync(request, user, runner, audit, gone.Token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException && gone.IsCancellationRequested)
        {
            // Nobody waits for the answer any more.
        }
        catch (Exception ex) when (ex is ArgumentException or CommandFailedException or IOException or UnauthorizedAccessException)
        {
            await HelperSocket.ReplyAsync(output, new LogReply(false, ex.Message));
        }
    }

    [SupportedOSPlatform("linux")]
    private static async Task<LogReply> HandleAsync(LogRequest request, string user, ICommandRunner runner, Action<string> audit, CancellationToken gone)
    {
        var reader = new LogReader(runner);
        switch (request.Action)
        {
            case LogAction.Read:
                return new LogReply(true, Result: await reader.ReadAsync(request.Query ?? new LogQuery(), gone), Keeping: LogStorage.Read());

            case LogAction.Details:
                return new LogReply(true, Details: await reader.GetDetailsAsync(request.Cursor ?? "", gone));

            case LogAction.Keep or LogAction.DoNotKeep:
                bool keep = request.Action == LogAction.Keep;
                audit($"{user} {(keep ? "keeps the system log after a restart" : "stops keeping the system log after a restart")}");
                await new LogStorage(runner).KeepAsync(keep, CancellationToken.None);
                return new LogReply(true);

            default:
                return new LogReply(false, "That request makes no sense.");
        }
    }

    private static async Task FollowAsync(LogQuery query, Stream output, ICommandRunner runner, CancellationToken gone)
    {
        // A program that logs faster than this can send loses some of it here, and not all of this machine's memory.
        var waiting = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropOldest });
        var follow = Task.Run(async () =>
        {
            try
            {
                await new LogReader(runner).FollowAsync(query, e => waiting.Writer.TryWrite(e), gone);
                waiting.Writer.Complete();
            }
            catch (Exception ex)
            {
                waiting.Writer.Complete(ex);
            }
        }, CancellationToken.None);
        // Says that it works, because the first entry can take a while.
        await HelperSocket.ReplyAsync(output, new LogReply(true));
        await foreach (var entry in waiting.Reader.ReadAllAsync(gone))
            await HelperSocket.ReplyAsync(output, new LogReply(true, Entry: entry));
        await follow;
    }

    /// <summary>The other side sends nothing more, so the end of its input means that it is gone.</summary>
    private static async Task WatchAsync(Stream input, CancellationTokenSource gone)
    {
        byte[] nothing = new byte[256];
        try
        {
            while (await input.ReadAsync(nothing) > 0) { }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
        try
        {
            gone.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Finished already.
        }
    }
}
