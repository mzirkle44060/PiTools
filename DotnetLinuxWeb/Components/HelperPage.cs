using System.Net.Sockets;
using DotnetBash;
using DotnetLinuxWeb.Accounts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace DotnetLinuxWeb.Components;

/// <summary>What the pages for admins share: asking a helper that has the rights, and showing how it went.</summary>
public abstract class HelperPage<TRequest, TReply> : ComponentBase, IDisposable where TReply : class, IHelperReply
{
    private readonly CancellationTokenSource _stop = new();

    // Kept, because the source can't be asked for it any more once the page has closed.
    protected HelperPage() => Closed = _stop.Token;

    [Inject]
    private ILogger<HelperPage<TRequest, TReply>> Logger { get; set; } = default!;

    [CascadingParameter]
    protected Task<AuthenticationState> Login { get; set; } = default!;

    /// <summary>
    /// Goes up with every change. As part of the key of a switch, it makes the page draw the switch again. Otherwise, one
    /// that somebody clicked would stay that way if the change failed.
    /// </summary>
    protected int Changes { get; private set; }

    /// <summary>How the last change went, or null.</summary>
    protected string? Message { get; private set; }

    protected bool Failed { get; private set; }

    /// <summary>What is being done right now, or null.</summary>
    protected string? Busy { get; private set; }

    /// <summary>Canceled when the page closes.</summary>
    protected CancellationToken Closed { get; }

    // The page is first built without a live connection, which is too early to read anything.
    protected override Task OnInitializedAsync() => RendererInfo.IsInteractive ? LoadAsync() : Task.CompletedTask;

    /// <summary>Reads what the page shows.</summary>
    protected abstract Task LoadAsync();

    /// <summary>Asks the helper.</summary>
    protected abstract Task<TReply> SendAsync(TRequest request, CancellationToken cancellationToken);

    /// <summary>Makes an answer for when the helper doesn't give one.</summary>
    protected abstract TReply Unavailable { get; }

    /// <summary>Reads something. Shows the reason and returns null if that fails.</summary>
    /// <param name="request">Makes the request from the admin's ticket.</param>
    protected async Task<TReply?> ReadAsync(Func<string, TRequest> request)
    {
        var reply = await AskAsync(request);
        if (reply.Done)
            return reply;
        Show(reply.Problem!, failed: true);
        return null;
    }

    /// <summary>Does something that can take a while, shows how it went, and reads the page again.</summary>
    /// <param name="done">What to show afterwards, unless the answer says something itself.</param>
    /// <param name="answered">Receives the answer.</param>
    protected async Task<bool> ChangeAsync(
        string busy, string? done, Func<string, TRequest> request, Action<TReply>? answered = null)
    {
        // Ignores a second click that arrives before the button is gone.
        if (Busy is not null)
            return false;
        Message = null;
        Busy = busy;
        StateHasChanged();
        var reply = await AskAsync(request);
        answered?.Invoke(reply);
        Changes++;
        await LoadAsync();
        Busy = null;
        if (!reply.Done)
            Show(reply.Problem!, failed: true);
        else if ((reply.Text ?? done) is string text)
            Show(text, failed: false);
        return reply.Done;
    }

    protected void ClearMessage() => Message = null;

    /// <summary>Tells how something went.</summary>
    protected void Show(string message, bool failed) => (Message, Failed) = (message, failed);

    private async Task<TReply> AskAsync(Func<string, TRequest> request)
    {
        string ticket = (await Login).User.FindFirst(Roles.TicketClaim)?.Value ?? "";
        try
        {
            return await SendAsync(request(ticket), Closed);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            if (!Closed.IsCancellationRequested)
                Logger.LogError(ex, "The helper can't be reached");
            return Unavailable;
        }
    }

    // Leaving the page doesn't stop a change that is under way: the helper finishes it.
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        GC.SuppressFinalize(this);
    }
}
