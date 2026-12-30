namespace DotnetBash;

/// <param name="What">What happens if the change isn't kept, such as "Wi-Fi goes back to Home".</param>
public sealed record PendingUndo(string What, TimeSpan Left);

/// <summary>
/// Undoes a network change by itself unless somebody confirms it in time, so that a mistake can't cut off a machine that
/// is only reachable over the network. Only one change can be waiting at a time.
/// </summary>
/// <remarks>
/// systemd runs the undo, because the change may end the session that made it. Changes should also be made in a way that
/// a restart undoes, and only be stored for good by the commands for keeping them.
/// </remarks>
public sealed class NetworkUndo(ICommandRunner runner)
{
    /// <summary>How long a change has to be confirmed.</summary>
    public static readonly TimeSpan ConfirmTime = TimeSpan.FromMinutes(2);

    private const string Unit = "network-undo";
    // Gone after a restart, like the timer.
    private const string Folder = "/run/dotnet-linux-utils";

    /// <summary>Schedules the undo. Call this before making the change.</summary>
    /// <param name="undo">The commands that go back. All of them run, and again if the last one fails.</param>
    /// <param name="keep">The commands that store the change for good.</param>
    public async Task ScheduleAsync(
        string what, IReadOnlyList<string[]> undo, IReadOnlyList<string[]> keep, CancellationToken cancellationToken = default)
    {
        await ThrowIfWaitingAsync(cancellationToken);
        await RunAsync("Preparing to undo", ["install", "-d", "-m", "755", Folder], null, cancellationToken);
        await WriteAsync("undo.sh", Script(undo), cancellationToken);
        await WriteAsync("keep.sh", "set -e\n" + Script(keep), cancellationToken);
        await WriteAsync("what", what, cancellationToken);
        await RunAsync("Preparing to undo",
            ["systemd-run", "--quiet", "--collect", $"--unit={Unit}",
                $"--on-active={ConfirmTime.TotalSeconds}", "--timer-property=AccuracySec=1s",
                "--property=Restart=on-failure", "--property=RestartSec=15",
                "--property=StartLimitIntervalSec=600", "--property=StartLimitBurst=10",
                "bash", $"{Folder}/undo.sh"], null, cancellationToken);
    }

    /// <summary>Stores the change that is waiting. Returns false if none is.</summary>
    public async Task<bool> KeepAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsWaitingAsync(cancellationToken))
            return false;
        await RunAsync("Keeping the change", ["bash", $"{Folder}/keep.sh"], null, cancellationToken);
        await CancelAsync(cancellationToken);
        return true;
    }

    /// <summary>Goes back at once, for a change that failed. If that fails too, the schedule stays and keeps trying.</summary>
    public async Task UndoNowAsync(CancellationToken cancellationToken = default)
    {
        var result = await runner.RunAsync("sudo", ["bash", $"{Folder}/undo.sh"], cancellationToken: cancellationToken);
        if (result.Success)
            await CancelAsync(cancellationToken);
    }

    /// <summary>Returns the change that is waiting, or null if none is.</summary>
    public async Task<PendingUndo?> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsWaitingAsync(cancellationToken))
            return null;
        var started = await runner.RunAsync("systemctl",
            ["show", "-p", "ActiveEnterTimestampMonotonic", "--value", $"{Unit}.timer"], cancellationToken: cancellationToken);
        // Both count from when the machine started.
        var left = long.TryParse(started.StandardOutput.Trim(), out long microseconds) && microseconds > 0
            ? TimeSpan.FromMicroseconds(microseconds) + ConfirmTime - TimeSpan.FromMilliseconds(Environment.TickCount64)
            : TimeSpan.Zero;
        string what = File.Exists($"{Folder}/what") ? await File.ReadAllTextAsync($"{Folder}/what", cancellationToken) : "";
        return new PendingUndo(what, left > TimeSpan.Zero ? left : TimeSpan.Zero);
    }

    public async Task ThrowIfWaitingAsync(CancellationToken cancellationToken = default)
    {
        if (await IsWaitingAsync(cancellationToken))
            throw new InvalidOperationException(
                "An earlier network change is waiting to be confirmed. Keep it with \"network keep\", or wait for it to undo itself.");
    }

    private async Task CancelAsync(CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("sudo",
            ["systemctl", "stop", $"{Unit}.timer", $"{Unit}.service"], cancellationToken: cancellationToken);
        // Stopping also fails if one of the two is already gone, which is fine.
        if (await IsWaitingAsync(cancellationToken))
            result.EnsureSuccess("Keeping the change");
    }

    private async Task<bool> IsWaitingAsync(CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("systemctl",
            ["show", "-p", "ActiveState", "--value", $"{Unit}.timer", $"{Unit}.service"], cancellationToken: cancellationToken);
        return result.StandardOutput.Split('\n').Any(state => state is "active" or "activating");
    }

    private Task WriteAsync(string name, string content, CancellationToken cancellationToken) =>
        RunAsync("Preparing to undo", ["install", "-m", "644", "/dev/stdin", $"{Folder}/{name}"], content, cancellationToken);

    private async Task RunAsync(string action, string[] command, string? standardInput, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("sudo", command, cancellationToken: cancellationToken, standardInput: standardInput);
        result.EnsureSuccess(action);
    }

    internal static string Script(IEnumerable<string[]> commands) =>
        string.Concat(commands.Select(c => string.Join(' ', c.Select(a => $"'{a.Replace("'", "'\\''")}'")) + "\n"));
}
