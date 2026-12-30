using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <summary>Records how this machine is doing, for the History page.</summary>
public sealed class HistoryRecorder(ICommandRunner runner, HistoryStore store, ILogger<HistoryRecorder> logger) : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(20);
    private const int LooksInMinute = 3, MinutesUnsaved = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sampler = new MachineSampler(runner);
        // The start of the first minute, for what is counted since then.
        sampler.Finish(DateTimeOffset.Now);
        using var timer = new PeriodicTimer(Look);
        try
        {
            for (int looks = 1; await timer.WaitForNextTickAsync(stoppingToken); looks++)
            {
                try
                {
                    await sampler.LookAsync(stoppingToken);
                    if (looks % LooksInMinute == 0)
                        store.Add(sampler.Finish(DateTimeOffset.Now));
                    if (looks % (LooksInMinute * MinutesUnsaved) == 0)
                        store.Save(DateTimeOffset.Now);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                {
                    logger.LogError(ex, "Recording the history failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The app stops.
        }
        try
        {
            store.Save(DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Saving the history failed");
        }
    }
}

/// <summary>A made-up history, for developing on Windows. Program.cs never uses it on Linux or outside development.</summary>
public static class SampleHistory
{
    public static HistoryStore Make()
    {
        var store = new HistoryStore(Path.Combine(Path.GetTempPath(), "webdevkit-sample-history"));
        var now = DateTimeOffset.Now;
        for (int i = 3 * 24 * 60; i > 0; i--)
        {
            double day = Math.Sin(i / 1440.0 * Math.Tau), noise = Random.Shared.NextDouble();
            // An evening on which the machine was off.
            if (i is not (> 1500 and < 1700))
                store.Add(new MachineMinute(now.AddMinutes(-i), 48 + 5 * day + noise, 12 + 8 * day + 6 * noise, 31 + 2 * day, 5.05 - 0.05 * noise, 42,
                    noise > 0.6 ? 2500 : 0, 40_000 + 90_000 * noise, 9_000 + 20_000 * noise));
        }
        return store;
    }
}
