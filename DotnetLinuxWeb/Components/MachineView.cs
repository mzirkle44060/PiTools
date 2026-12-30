using DotnetBash;
using DotnetLinuxWeb.Machine;
using Microsoft.AspNetCore.Components;

namespace DotnetLinuxWeb.Components;

/// <summary>What the header and the Health page share: a reading of this machine that stays up to date.</summary>
public abstract class MachineView : ComponentBase, IDisposable
{
    protected const int RefreshSeconds = 10;

    private readonly CancellationTokenSource _stop = new();

    [Inject]
    private MachineMonitor Monitor { get; set; } = default!;

    [Inject]
    private ILogger<MachineView> Logger { get; set; } = default!;

    protected MachineSnapshot? Snapshot { get; private set; }

    /// <summary>Whether the last reading failed.</summary>
    protected bool Failed { get; private set; }

    protected override Task OnInitializedAsync() => ReadAsync();

    protected override void OnAfterRender(bool firstRender)
    {
        // Only runs once the page is live in a browser, not while it is first sent.
        if (firstRender)
            _ = RefreshAsync(_stop.Token);
    }

    private async Task RefreshAsync(CancellationToken closed)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(RefreshSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(closed))
            {
                await ReadAsync();
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The page was closed.
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            Snapshot = await Monitor.GetAsync();
            Failed = false;
        }
        catch (Exception ex) when (ex is CommandFailedException or IOException or UnauthorizedAccessException)
        {
            Logger.LogError(ex, "Reading the machine failed");
            Failed = true;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        GC.SuppressFinalize(this);
    }
}
