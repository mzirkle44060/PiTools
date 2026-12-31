using System.Runtime.Versioning;

namespace DotnetBash;

public enum NetworkAction
{
    WifiStatus, WifiConnect, WifiJoin, Keep,
    RouterStatus, RouterSetUp, RouterOn, RouterOff,
    UserList, UserAdd, UserChangePassword, UserDescribe, UserDelete, UserGreeting,
    RouterLan,
    PortStatus, PortSet,
    WifiForget,
    SettingsStatus, StandardPortsSet, PowerSavingSet, FanSet, FanTest, ServicesSet,
    PinStatus, PinSet, PinBusSet, I2cScan,
    AlertStatus, AlertSet, AlertMute,
    UpdateStatus, UpdateCheck, UpdateInstall, UpdateHold, UpdateDaily, Restart,
    PiStatus, PiAdd, PiRemove, PiShare, PiUnshare,
    SecurityStatus, FirewallSet, FirewallOff, SshSet, SshKeyAdd, SshKeyRemove, BlockingSet, Unblock,
    RemoteStatus, RemoteSetup, RemoteConnect, RemoteDisconnect, RemoteLogOut, RemoteShare,
    ContainerStatus, ContainerInstall, ContainerControl, ContainerLog, ContainerRemove, AppFile, AppSave, AppUpdate, AppRemove
}

/// <param name="Name">The Wi-Fi network to join, or the RADIUS user.</param>
/// <param name="StoredId">For <see cref="NetworkAction.WifiConnect"/>: see <see cref="WifiNetwork.StoredId"/>.</param>
/// <param name="ConnectedThrough">For <see cref="NetworkAction.RouterOn"/>: see <see cref="RouterManager.TurnOnAsync"/>.</param>
/// <param name="Password">Also the code for <see cref="NetworkAction.PiAdd"/>, with the address as <paramref name="Name"/>.</param>
/// <param name="Lan">For <see cref="NetworkAction.RouterLan"/>.</param>
/// <param name="Port">For <see cref="NetworkAction.PortSet"/>, with <paramref name="Address"/>.</param>
/// <param name="TurnOn">
/// Also for <see cref="NetworkAction.StandardPortsSet"/>, and for <see cref="NetworkAction.AlertMute"/> and <see cref="NetworkAction.UpdateHold"/>, with <paramref name="Name"/>. For
/// <see cref="NetworkAction.UpdateInstall"/>, whether only security fixes are wanted.
/// </param>
/// <param name="Key">
/// The public key for <see cref="NetworkAction.SshKeyAdd"/>, with its name as <paramref name="Description"/>, or the fingerprint for
/// <see cref="NetworkAction.SshKeyRemove"/>. Both are for the user <paramref name="Name"/>.
/// Or the key to join with, for <see cref="NetworkAction.RemoteSetup"/>.
/// </param>
/// <param name="Content">
/// For <see cref="NetworkAction.AppSave"/>, the file for Docker Compose, with whether the app is new as <paramref name="TurnOn"/>. For
/// <see cref="NetworkAction.ContainerControl"/>, what to do.
/// </param>
/// <param name="ExitNode">For <see cref="NetworkAction.RemoteShare"/> and <see cref="NetworkAction.RemoteSetup"/>, with whether to share the home network as <paramref name="TurnOn"/>.</param>
/// <param name="RootLogin">For <see cref="NetworkAction.SshSet"/>, with whether passwords work as <paramref name="TurnOn"/>.</param>
/// <param name="Bus">For <see cref="NetworkAction.PinBusSet"/>, with <paramref name="TurnOn"/>.</param>
public sealed record NetworkRequest(
    string AdminTicket, NetworkAction Action, string? Name = null, string? Password = null, string? StoredId = null,
    RouterSettings? Router = null, string? ConnectedThrough = null, RouterLan? Lan = null, string? Port = null, PortSettings? Address = null, bool PowerSaving = false,
    IReadOnlyList<FanStep>? Fan = null, IReadOnlyList<string>? Services = null, string? Description = null,
    PinSetting? Pin = null, PinBus? Bus = null, bool TurnOn = false, AlertSettings? Alerts = null,
    IReadOnlyList<FirewallRule>? Firewall = null, bool RootLogin = false, string? Key = null, bool ExitNode = false, string? Content = null)
{
    // Keeps the password and ticket out of anything that prints a request.
    public override string ToString() => $"{Action}";
}

/// <param name="SuggestedAddress">A free address range for the shared side.</param>
public sealed record RouterOverview(
    RouterStatus Status, IReadOnlyList<NetworkPort> Ports, string SuggestedAddress, RouterLan Lan);

/// <param name="PowerSaving">Whether Wi-Fi saves power, or null if there is no Wi-Fi adapter.</param>
/// <param name="Fan">Null if there is no fan that this machine controls.</param>
/// <param name="Services">The services that this machine watches.</param>
/// <param name="OtherServices">Services that could be added to them.</param>
/// <param name="StandardPorts">Whether the web app should use the usual ports of websites too.</param>
/// <param name="StandardPortsWork">Whether it got them.</param>
public sealed record SettingsOverview(
    bool? PowerSaving, FanStatus? Fan, IReadOnlyList<string> Services, IReadOnlyList<string> OtherServices,
    bool StandardPorts = false, bool StandardPortsWork = false);

/// <param name="Problem">Why it wasn't done, or null.</param>
/// <param name="Text">What came out of it, if that is worth telling.</param>
/// <param name="Undo">The change that is waiting to be kept, or null.</param>
/// <param name="Users">Everybody, or null if FreeRADIUS isn't installed. Never includes passwords.</param>
public sealed record NetworkReply(
    bool Done, string? Problem = null, IReadOnlyList<WifiNetwork>? Wifi = null, RouterOverview? Router = null,
    IReadOnlyList<RadiusUser>? Users = null, IReadOnlyList<PortDetails>? Ports = null, PendingUndo? Undo = null, SettingsOverview? Settings = null, string? Text = null,
    PinOverview? Pins = null, IReadOnlyList<I2cDevice>? I2c = null, AlertOverview? Alerts = null, UpdateOverview? Updates = null,
    PiOverview? Pis = null, SecurityOverview? Security = null, RemoteStatus? Remote = null, ContainerOverview? Containers = null) : IHelperReply;

/// <summary>
/// Lets a program without any rights manage the network, the RADIUS users and this machine's settings for an admin who
/// logged in. A helper that runs as root does it.
/// </summary>
public static class NetworkHelper
{
    private const string SocketPath = "/run/webdevkit-network.sock";

    /// <summary>Asks the helper. For the program without rights.</summary>
    public static Task<NetworkReply> AskAsync(NetworkRequest request, CancellationToken cancellationToken = default) =>
        HelperSocket.AskAsync<NetworkRequest, NetworkReply>(
            SocketPath, request, TimeSpan.FromMinutes(5), cancellationToken);

    /// <summary>Handles one request. For the helper, which runs as root.</summary>
    /// <param name="radiusUsersPath">FreeRADIUS's "users" file.</param>
    /// <param name="configuration">This machine's configuration.json.</param>
    /// <param name="audit">Records who did what in the system log.</param>
    [SupportedOSPlatform("linux")]
    public static async Task AnswerAsync(Stream input, Stream output, ICommandRunner runner, string? radiusUsersPath,
        UtilsConfiguration configuration, Action<string> audit)
    {
        var request = await HelperSocket.ReadRequestAsync<NetworkRequest>(input);
        var reply = request is { AdminTicket: string }
            ? await HandleAsync(request, runner, radiusUsersPath, configuration, audit)
            : new NetworkReply(false, "That request makes no sense.");
        try
        {
            await HelperSocket.ReplyAsync(output, reply);
        }
        catch (IOException)
        {
            // The page is gone, as expected after a switch to another network. The work is done all the same.
        }
    }

    [SupportedOSPlatform("linux")]
    private static async Task<NetworkReply> HandleAsync(
        NetworkRequest request, ICommandRunner runner, string? radiusUsersPath, UtilsConfiguration configuration, Action<string> audit)
    {
        string? admin = await AdminTicket.CheckAdminAsync(request.AdminTicket, runner);
        if (admin is null)
        {
            audit("Refused: not a valid admin login");
            return new NetworkReply(false, "Your admin login is no longer valid. Log out and in again.");
        }

        string name = request.Name ?? "", password = request.Password ?? "";
        // Without line breaks, so that a name can't fake other lines in the log.
        string shownName = string.Concat(name.Take(64).Select(c => char.IsControl(c) ? '?' : c));
        void Record(string what) => audit($"{admin} {what}");

        var wifi = new WifiManager(runner);
        var router = new RouterManager(runner);
        var undo = new NetworkUndo(runner);
        var alerts = new AlertManager(runner, configuration.GetServices());
        var updates = new UpdateManager(runner);
        var pis = new PiNetwork(runner);
        var remote = new RemoteManager(runner);
        var containers = new ContainerManager(runner);
        var users = new RadiusUserStore(radiusUsersPath ?? "", runner);
        try
        {
            switch (request.Action)
            {
                case NetworkAction.WifiStatus:
                    return new NetworkReply(true, Wifi: await wifi.GetNetworksAsync(), Undo: await undo.GetAsync());
                case NetworkAction.WifiConnect:
                    Record("switches Wi-Fi to a stored network");
                    await wifi.ConnectStoredAsync(request.StoredId ?? "");
                    return new NetworkReply(true);
                case NetworkAction.WifiJoin:
                    Record($"switches Wi-Fi to {shownName}");
                    await wifi.ConnectNewAsync(name, password);
                    return new NetworkReply(true);
                case NetworkAction.WifiForget:
                    Record($"forgets Wi-Fi network {shownName}");
                    await wifi.ForgetNetworkAsync(name);
                    return new NetworkReply(true);
                case NetworkAction.Keep:
                    Record("keeps the network change");
                    return await undo.KeepAsync()
                        ? new NetworkReply(true)
                        : new NetworkReply(false, "That change has already been undone.");

                case NetworkAction.RouterStatus:
                    var status = await router.GetStatusAsync();
                    var ports = await router.GetPortsAsync();
                    return new NetworkReply(true, Router: new RouterOverview(status, ports,
                        RouterManager.SuggestAddress(status.On ? [] : ports), RouterManager.ReadLan()),
                        Undo: await undo.GetAsync());
                case NetworkAction.RouterSetUp when request.Router is { From: string, To: string, Address: string } settings:
                    Record("changes the router's settings");
                    await router.SetUpAsync(settings);
                    return new NetworkReply(true);
                case NetworkAction.RouterLan when request.Lan is { DnsServers: not null, Domain: not null, Reservations: not null } lan
                    && lan.DnsServers.All(s => s is not null)
                    && lan.Reservations.All(r => r is { HardwareAddress: not null, Address: not null, Name: not null }):
                    Record("changes the router's DHCP and DNS settings");
                    await router.SetLanAsync(lan);
                    return new NetworkReply(true);
                case NetworkAction.RouterOn:
                    Record("turns the router on");
                    await router.TurnOnAsync(request.ConnectedThrough);
                    return new NetworkReply(true);
                case NetworkAction.RouterOff:
                    Record("turns the router off");
                    await router.TurnOffAsync();
                    return new NetworkReply(true);

                case NetworkAction.PortStatus:
                    return new NetworkReply(true, Ports: await new PortManager(runner).GetAsync(), Undo: await undo.GetAsync());
                case NetworkAction.PortSet when request is { Port: string port, Address: { Address: not null, Gateway: not null, DnsServers: not null } address }
                    && address.DnsServers.All(s => s is not null):
                    Record($"changes the address of {string.Concat(port.Take(15).Where(char.IsAsciiLetterOrDigit))}");
                    await new PortManager(runner).SetAsync(port, address);
                    return new NetworkReply(true);

                case NetworkAction.UserList:
                    return File.Exists(users.FilePath) ? new NetworkReply(true, Users: await users.GetUsersAsync(), Text: await users.GetGreetingAsync()) : new NetworkReply(true);
                case NetworkAction.UserGreeting:
                    Record("changes the greeting of the RADIUS users");
                    await users.SetGreetingAsync(request.Content ?? "");
                    await users.RestartServiceAsync();
                    return new NetworkReply(true);
                case NetworkAction.UserAdd:
                    Record($"adds RADIUS user {shownName}");
                    await users.AddAsync(name, password, request.Description ?? "");
                    await users.RestartServiceAsync();
                    return new NetworkReply(true);
                case NetworkAction.UserChangePassword:
                    Record($"changes the password of RADIUS user {shownName}");
                    await users.ChangePasswordAsync(name, password);
                    await users.RestartServiceAsync();
                    return new NetworkReply(true);
                case NetworkAction.UserDescribe:
                    Record($"changes the description of RADIUS user {shownName}");
                    await users.SetDescriptionAsync(name, request.Description ?? "");
                    return new NetworkReply(true);
                case NetworkAction.UserDelete:
                    Record($"deletes RADIUS user {shownName}");
                    if (name is "" or "DEFAULT" || !await users.DeleteAsync(name))
                        return new NetworkReply(false, "There is no such user.");
                    await users.RestartServiceAsync();
                    return new NetworkReply(true);

                case NetworkAction.SettingsStatus:
                    var watched = configuration.GetServices();
                    return new NetworkReply(true, Undo: await undo.GetAsync(), Settings: new SettingsOverview(
                        await wifi.GetPowerSavingSettingAsync(), new FanManager(runner).GetStatus(), watched,
                        [.. (await new ServiceManager(runner).GetEnabledAsync()).Except(watched)],
                        WebAddress.StandardWanted, WebAddress.StandardWorks));
                case NetworkAction.StandardPortsSet:
                    Record($"turns the usual web ports {(request.TurnOn ? "on" : "off")}");
                    return new NetworkReply(true, Text: await new WebDevKitManager(runner).SetStandardPortsAsync(request.TurnOn, soon: true) is { } note
                        ? $"Saved. The web app restarts now. {note}" : null);
                case NetworkAction.PowerSavingSet:
                    Record($"turns Wi-Fi power saving {(request.PowerSaving ? "on" : "off")}");
                    return new NetworkReply(true, Text: await wifi.SetPowerSavingAsync(request.PowerSaving)
                        ? "Saved, and it applies now." : "Saved. It applies the next time Wi-Fi connects.");
                case NetworkAction.FanSet when request.Fan is { } steps && steps.All(s => s is not null):
                    Record("changes the fan");
                    return new NetworkReply(true, Text: await new FanManager(runner).SetAsync(steps)
                        ? "Saved. The temperatures apply now, and the speeds after a restart." : "Saved, and it applies now.");
                case NetworkAction.FanTest:
                    Record("tests the fan");
                    int rpm = await new FanManager(runner).TestAsync();
                    return rpm > 0 ? new NetworkReply(true, Text: $"The fan works. It reached {rpm} rpm.")
                        : new NetworkReply(false, "The fan didn't turn. Check its cable, and that nothing blocks it.");
                case NetworkAction.ServicesSet when request.Services is { } services && services.All(s => s is not null):
                    Record($"changes the watched services to: {string.Join(' ', services.Take(40).Select(s => string.Concat(s.Take(60).Where(c => !char.IsControl(c)))))}");
                    await configuration.SetServicesAsync(services);
                    return new NetworkReply(true);

                case NetworkAction.PinStatus:
                    return await new PinManager(runner).GetAsync() is { } pins
                        ? new NetworkReply(true, Pins: pins)
                        : new NetworkReply(false, "This machine has no pins that it can control. Only a Raspberry Pi does.");
                case NetworkAction.PinSet when request.Pin is { Name: not null } pin:
                    Record($"sets GPIO {pin.Pin} to {pin.Use}{(pin.Keep ? ", also after a restart" : "")}");
                    await new PinManager(runner).SetAsync(pin);
                    return new NetworkReply(true);
                case NetworkAction.PinBusSet when request.Bus is { } bus:
                    Record($"turns {bus} {(request.TurnOn ? "on" : "off")}");
                    return new NetworkReply(true, Text: await new PinManager(runner).SetBusAsync(bus, request.TurnOn)
                        ? "Saved. It applies after a restart." : "Saved, and it applies now.");
                case NetworkAction.I2cScan:
                    Record("looks for I2C devices");
                    return new NetworkReply(true, I2c: await new PinManager(runner).ScanI2cAsync());

                case NetworkAction.AlertStatus:
                    return new NetworkReply(true, Alerts: await alerts.GetOverviewAsync());
                case NetworkAction.AlertSet when request.Alerts is { Server: not null, User: not null, From: not null, To: { } to } wanted && to.All(t => t is not null):
                    Record($"turns email alerts {(wanted.On ? "on" : "off")}");
                    await alerts.SetAsync(wanted, password);
                    return new NetworkReply(true, Text: wanted.On ? "Saved. A test is on its way to you. Look in the spam folder if it doesn't arrive." : "Alerts are off.");
                case NetworkAction.AlertMute:
                    Record($"{(request.TurnOn ? "mutes" : "unmutes")} alerts about {shownName}");
                    await alerts.MuteAsync(name, request.TurnOn);
                    return new NetworkReply(true);

                case NetworkAction.UpdateStatus:
                    return new NetworkReply(true, Updates: await updates.GetAsync());
                case NetworkAction.UpdateCheck:
                    Record("looks for updates");
                    await updates.CheckAsync();
                    return new NetworkReply(true);
                case NetworkAction.UpdateInstall:
                    Record($"installs {(request.TurnOn ? "security fixes" : "all updates")}");
                    await updates.StartAsync(securityOnly: request.TurnOn);
                    return new NetworkReply(true);
                case NetworkAction.UpdateHold:
                    Record($"{(request.TurnOn ? "holds" : "releases")} package {shownName}");
                    await updates.HoldAsync(name, request.TurnOn);
                    return new NetworkReply(true);
                case NetworkAction.UpdateDaily:
                    Record($"turns looking for updates every day {(request.TurnOn ? "on" : "off")}");
                    await updates.SetDailyAsync(request.TurnOn);
                    return new NetworkReply(true);
                case NetworkAction.Restart:
                    Record("restarts this machine");
                    await updates.RestartAsync();
                    return new NetworkReply(true);

                case NetworkAction.PiStatus:
                    return new NetworkReply(true, Pis: await pis.GetAsync());
                case NetworkAction.PiAdd:
                    Record($"adds the Pi at {shownName}");
                    return new NetworkReply(true, Text: $"{await pis.AddAsync(name, password)} was added.");
                case NetworkAction.PiRemove:
                    Record("removes another Pi");
                    pis.Remove(name);
                    return new NetworkReply(true);
                case NetworkAction.PiShare:
                    Record(request.TurnOn ? "makes a new code for other Pis" : "looks at the code for other Pis");
                    return new NetworkReply(true, Text: await pis.ShareAsync(renew: request.TurnOn));
                case NetworkAction.PiUnshare:
                    Record("stops showing this machine to other Pis");
                    pis.Unshare();
                    return new NetworkReply(true);

                case NetworkAction.SecurityStatus:
                    var ssh = new SshManager(runner);
                    var blocker = new LoginBlocker(runner);
                    return new NetworkReply(true, Undo: await undo.GetAsync(), Security: new SecurityOverview(await ssh.GetAsync(), await ssh.GetActivityAsync(7),
                        await new FirewallManager(runner).GetAsync(), await blocker.IsOnAsync(), await blocker.GetBlockedAsync()));
                case NetworkAction.FirewallSet when request.Firewall is { } rules && rules.All(r => r is not null):
                    Record($"sets up the firewall: {string.Join(", ", rules.Take(50).Select(r => $"{r.Port}/{(r.Tcp ? "tcp" : "udp")}{(r.Anywhere ? " from anywhere" : "")}"))}");
                    await new FirewallManager(runner).SetAsync(rules);
                    return new NetworkReply(true);
                case NetworkAction.FirewallOff:
                    Record("turns the firewall off");
                    await new FirewallManager(runner).TurnOffAsync();
                    return new NetworkReply(true);
                case NetworkAction.SshSet:
                    Record($"sets SSH: passwords {(request.TurnOn ? "on" : "off")}, root {(request.RootLogin ? "on" : "off")}");
                    await new SshManager(runner).SetAsync(passwords: request.TurnOn, root: request.RootLogin);
                    return new NetworkReply(true);
                case NetworkAction.SshKeyAdd:
                    var key = await new SshManager(runner).AddKeyAsync(name, request.Key ?? "", request.Description ?? "");
                    Record($"added an SSH key for {shownName}: {key.Fingerprint}");
                    return new NetworkReply(true, Text: $"{(key.Name is "" or "no comment" ? "The key" : key.Name)} can log in as {name} now. Try it from that device.");
                case NetworkAction.SshKeyRemove:
                    await new SshManager(runner).RemoveKeyAsync(name, request.Key ?? "");
                    Record($"removed an SSH key of {shownName}: {string.Concat((request.Key ?? "").Take(80).Where(c => !char.IsControl(c)))}");
                    return new NetworkReply(true);
                case NetworkAction.BlockingSet:
                    Record($"turns blocking attackers {(request.TurnOn ? "on" : "off")}");
                    await new LoginBlocker(runner).SetAsync(request.TurnOn);
                    return new NetworkReply(true);
                case NetworkAction.Unblock:
                    Record($"unblocks {shownName}");
                    await new LoginBlocker(runner).UnblockAsync(name);
                    return new NetworkReply(true);

                case NetworkAction.RemoteStatus:
                    return new NetworkReply(true, Remote: await remote.GetAsync());
                case NetworkAction.RemoteSetup:
                    Record($"sets up Tailscale: home network {(request.TurnOn ? "on" : "off")}, internet connection {(request.ExitNode ? "on" : "off")}{(string.IsNullOrWhiteSpace(request.Key) ? "" : ", with a key")}");
                    await remote.StartSetupAsync(new RemotePlan(request.TurnOn, request.ExitNode, request.Key));
                    return new NetworkReply(true);
                case NetworkAction.RemoteConnect:
                    Record("connects to Tailscale");
                    await remote.ConnectAsync();
                    return new NetworkReply(true);
                case NetworkAction.RemoteDisconnect:
                    Record("disconnects from Tailscale");
                    await remote.DisconnectAsync();
                    return new NetworkReply(true);
                case NetworkAction.RemoteLogOut:
                    Record("logs this machine out of Tailscale");
                    await remote.LogOutAsync();
                    return new NetworkReply(true);
                case NetworkAction.RemoteShare:
                    Record($"shares through Tailscale: home network {(request.TurnOn ? "on" : "off")}, internet connection {(request.ExitNode ? "on" : "off")}");
                    await remote.ShareAsync(home: request.TurnOn, exitNode: request.ExitNode);
                    return new NetworkReply(true);

                case NetworkAction.ContainerStatus:
                    return new NetworkReply(true, Containers: await containers.GetAsync());
                case NetworkAction.ContainerInstall:
                    Record("installs Docker");
                    await containers.StartInstallAsync();
                    return new NetworkReply(true);
                case NetworkAction.ContainerControl:
                    Record($"did a {request.Content} of container {await containers.ControlAsync(name, request.Content ?? "")}");
                    return new NetworkReply(true);
                case NetworkAction.ContainerLog:
                    return new NetworkReply(true, Text: await containers.GetLogAsync(name));
                case NetworkAction.ContainerRemove:
                    Record($"removed container {await containers.RemoveContainerAsync(name)}");
                    return new NetworkReply(true);
                case NetworkAction.AppFile:
                    return new NetworkReply(true, Text: await containers.GetFileAsync(name));
                case NetworkAction.AppSave:
                    Record($"{(request.TurnOn ? "adds" : "changes")} app {shownName}");
                    await containers.SaveAsync(name, request.Content ?? "", isNew: request.TurnOn);
                    return new NetworkReply(true);
                case NetworkAction.AppUpdate:
                    Record($"updates app {shownName}");
                    await containers.StartUpdateAsync(name);
                    return new NetworkReply(true);
                case NetworkAction.AppRemove:
                    Record($"removes app {shownName}");
                    await containers.StartRemoveAsync(name);
                    return new NetworkReply(true);

                default:
                    return new NetworkReply(false, "That request makes no sense.");
            }
        }
        catch (Exception ex) when (ex is CommandFailedException or ArgumentException or InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            audit($"Failed: {ex.Message}");
            return new NetworkReply(false, ex.Message);
        }
    }
}
