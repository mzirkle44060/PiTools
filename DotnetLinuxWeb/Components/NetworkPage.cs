using DotnetBash;
using DotnetLinuxWeb.Machine;
using Microsoft.AspNetCore.Components;

namespace DotnetLinuxWeb.Components;

/// <summary>What the pages share that use the network helper.</summary>
public abstract class NetworkPage : HelperPage<NetworkRequest, NetworkReply>
{
    [Inject]
    private INetworkControl Network { get; set; } = default!;

    /// <summary>The change that is waiting to be kept, or null.</summary>
    protected PendingUndo? Undo { get; private set; }

    protected override Task<NetworkReply> SendAsync(NetworkRequest request, CancellationToken cancellationToken) =>
        Network.AskAsync(request, cancellationToken);

    protected override NetworkReply Unavailable => new(false, "This machine can't manage its network right now.");

    /// <summary>Reads something. Shows the reason and returns null if that fails.</summary>
    protected async Task<NetworkReply?> ReadAsync(NetworkAction action)
    {
        var reply = await ReadAsync(ticket => new NetworkRequest(ticket, action));
        if (reply is not null)
            Undo = reply.Undo;
        return reply;
    }

    /// <summary>Keeps the change that is waiting.</summary>
    protected Task KeepAsync() => ChangeAsync("Keeping the change...", "The change stays.",
        ticket => new NetworkRequest(ticket, NetworkAction.Keep));
}
