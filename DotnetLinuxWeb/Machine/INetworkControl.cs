using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <summary>Manages Wi-Fi, the router and the RADIUS users, for admins.</summary>
public interface INetworkControl
{
    Task<NetworkReply> AskAsync(NetworkRequest request, CancellationToken cancellationToken);
}

public sealed class SystemNetworkControl : INetworkControl
{
    public Task<NetworkReply> AskAsync(NetworkRequest request, CancellationToken cancellationToken) =>
        NetworkHelper.AskAsync(request, cancellationToken);
}

/// <summary>
/// A made-up network that remembers changes, for developing on Windows. Program.cs never uses it on Linux or outside
/// development.
/// </summary>
public sealed class SampleNetworkControl : INetworkControl
{
    private static readonly NetworkPort[] Ports =
    [
        new("eth0", false, true, true, ["10.0.0.70/24"]),
        new("wlan0", true, true, true, ["10.0.0.62/24"])
    ];

    private string _greeting = RadiusUserStore.DefaultGreeting;
    private readonly List<RadiusUser> _users = [new("alice", "Alice's phone and laptop"), new("bob", "")];
    private string _ssid = "Home";
    private string? _previous;
    private DateTime _undoAt;
    private bool _standardPorts;
    private bool _powerSaving = true;
    private IReadOnlyList<FanStep> _fan = FanManager.Default;
    private List<string> _services = ["mongod", "influxdb"];
    private IReadOnlyList<FirewallRule>? _firewall;
    private bool _blocking;
    private RemoteStatus _remote = new(RemoteState.NotInstalled, HomeNetwork: "10.0.0.0/24");

    private RemoteStatus Connected() => new(RemoteState.Connected, Name: "pi.example.ts.net", Addresses: ["100.64.0.5"], Account: "you@example.com",
        LoginEnds: DateTimeOffset.Now.AddDays(180), HomeNetwork: "10.0.0.0/24", SharesHome: _remote.SharesHome, ExitNode: _remote.ExitNode,
        NeedsApproval: _remote.SharesHome || _remote.ExitNode, HomeWaits: _remote.SharesHome, ExitWaits: _remote.ExitNode, Devices: [new("phone", "100.64.0.6", "iOS", true, null)]);
    private readonly HashSet<string> _held = [];
    private bool _daily;
    private AlertSettings _alerts = AlertSettings.Default;
    private readonly HashSet<PinBus> _buses = [PinBus.I2c];
    private readonly PinStatus[] _pins = [.. Enumerable.Range(0, 28).Select(n => new PinStatus(n, "unused", PinUse.Unused, null, n < 2 ? "It is how add-on boards tell the Pi what they are." : null, "", null))];
    private bool _accessPointWaits;
    private PortSettings _address = PortSettings.Default;
    private PortSettings? _newAddress;
    private RouterLan _lan = RouterLan.Default;
    private RouterStatus _router = new(null, false, null, []);

    public async Task<NetworkReply> AskAsync(NetworkRequest request, CancellationToken cancellationToken)
    {
        await Task.Delay(500, cancellationToken);
        if (_previous is not null && DateTime.UtcNow > _undoAt)
            (_ssid, _previous) = (_previous, null);
        if (DateTime.UtcNow > _undoAt)
            _newAddress = null;

        switch (request.Action)
        {
            case NetworkAction.WifiStatus:
                WifiNetwork[] networks =
                [
                    new("Home", 82, "5260 MHz", "WPA2 WPA3", _ssid == "Home", "home"),
                    new("Workshop", 61, "2437 MHz", "WPA2", _ssid == "Workshop", "workshop"),
                    new("Neighbour", 38, "2412 MHz", "WPA2", _ssid == "Neighbour", null),
                    new("Office", 35, "5180 MHz", "WPA2 802.1X", false, null)
                ];
                return new NetworkReply(true, Wifi: [.. networks.OrderByDescending(n => n.Connected)], Undo: Undo());
            case NetworkAction.WifiConnect:
                return Switch(request.StoredId == "home" ? "Home" : "Workshop");
            case NetworkAction.WifiJoin:
                return request.Password == "wrong password" ? new NetworkReply(false, "Connecting failed.") : Switch(request.Name!);
            case NetworkAction.Keep:
                (_previous, _accessPointWaits, _address) = (null, false, _newAddress ?? _address);
                _newAddress = null;
                break;
            case NetworkAction.RouterStatus:
                return new NetworkReply(true, Router: new RouterOverview(_router, Ports, "192.168.50.1/24", _lan), Undo: Undo());
            case NetworkAction.RouterSetUp:
                _router = _router with { Settings = request.Router };
                break;
            case NetworkAction.RouterLan:
                _lan = request.Lan!;
                break;
            case NetworkAction.RouterOn:
                _router = _router with { On = true, Clients = [new("192.168.50.23", "alices-phone", "3c:22:fb:01:02:03", "alice")] };
                (_accessPointWaits, _undoAt) = (_router.Settings!.AccessPoint, DateTime.UtcNow + NetworkUndo.ConfirmTime);
                break;
            case NetworkAction.RouterOff:
                _router = _router with { On = false, Clients = [] };
                _accessPointWaits = false;
                break;
            case NetworkAction.PortStatus:
                return new NetworkReply(true, Undo: Undo(), Ports:
                [
                    new(Ports[0], "eth0", "10.0.0.1", ["10.0.0.1"], _newAddress ?? _address, null),
                    new(Ports[1], _ssid, "10.0.0.1", ["10.0.0.1"], null, "The router shares through it. Turn the router off to change it.")
                ]);
            case NetworkAction.SettingsStatus:
                return new NetworkReply(true, Undo: Undo(), Settings: new SettingsOverview(_powerSaving,
                    new FanStatus(47.5, 2570, 1, FanManager.Default, _fan.SequenceEqual(FanManager.Default) ? null : _fan), [.. _services], ["bluetooth", "cron", "ssh"], _standardPorts, _standardPorts));
            case NetworkAction.StandardPortsSet:
                _standardPorts = request.TurnOn;
                return new NetworkReply(true);
            case NetworkAction.PowerSavingSet:
                _powerSaving = request.PowerSaving;
                return new NetworkReply(true, Text: "Saved, and it applies now.");
            case NetworkAction.FanSet:
                _fan = request.Fan!;
                return new NetworkReply(true, Text: "Saved. The temperatures apply now, and the speeds after a restart.");
            case NetworkAction.FanTest:
                return new NetworkReply(true, Text: "The fan works. It reached 8200 rpm.");
            case NetworkAction.ServicesSet:
                _services = [.. request.Services!];
                break;
            case NetworkAction.AlertStatus:
                return new NetworkReply(true, Alerts: new AlertOverview(_alerts, _alerts.On,
                    AlertReport.Empty with { On = _alerts.On, LastSent = _alerts.On ? DateTimeOffset.Now.AddHours(-3) : null },
                    [new(HealthLevel.Warning, "Power", "Since startup: low voltage"), new(HealthLevel.Problem, "influxdb", "Failed")]));
            case NetworkAction.AlertSet:
                _alerts = request.Alerts! with { Muted = _alerts.Muted };
                return new NetworkReply(true, Text: _alerts.On ? "Saved. A test is on its way to you." : "Alerts are off.");
            case NetworkAction.AlertMute:
                _alerts = _alerts with { Muted = [.. _alerts.Muted.Where(m => m != request.Name), .. request.TurnOn ? new[] { request.Name! } : []] };
                break;
            case NetworkAction.UpdateStatus:
                return new NetworkReply(true, Updates: new UpdateOverview(new UpdateReport(_daily, DateTimeOffset.Now.AddHours(-2), null, ["openssl"], null),
                    [.. new PackageUpdate[] { new("openssl", "3.5.4-1", "3.5.4-1+deb13u2", true), new("curl", "8.14.1-2", "8.14.1-3", false) }.Where(p => !_held.Contains(p.Name))],
                    [.. _held], [], false, null, "To use the new kernel, 6.18.66+rpt-rpi-2712"));
            case NetworkAction.UpdateHold:
                if (!request.TurnOn || !_held.Add(request.Name!))
                    _held.Remove(request.Name!);
                break;
            case NetworkAction.UpdateDaily:
                _daily = request.TurnOn;
                break;
            case NetworkAction.PiStatus:
                return new NetworkReply(true, Pis: new PiOverview(
                [
                    new(new("1", "garage-pi", "10.0.0.20"), new PiReport("garage-pi", "1.17.0", TimeSpan.FromDays(12), true, [new(HealthLevel.Ok, "Temperature", "52 °C")]), null),
                    new(new("2", "attic-pi", "10.0.0.21"), null, "It doesn't answer.")
                ], false));
            case NetworkAction.PiShare:
                return new NetworkReply(true, Text: "SampleSampleSampleSampleSampleSample2345");
            case NetworkAction.SecurityStatus:
                return new NetworkReply(true, Security: new SecurityOverview(new SshStatus(22, true, false, [new("pi", "ED25519", "me@laptop", "SHA256:example")], ["pi"]),
                    new SshActivity(212, [new("203.0.113.9", 212, ["root", "admin"], DateTimeOffset.Now.AddHours(-2))], [new(DateTimeOffset.Now.AddHours(-1), "pi", "10.0.0.20", "publickey")]),
                    new FirewallStatus(_firewall is not null, null, [new(22, true, "sshd", "SSH, for logging in"), new(5443, true, "DotnetLinuxWeb", "This web app"), new(27017, true, "mongod", "MongoDB")], _firewall ?? []),
                    _blocking, _blocking ? [new("203.0.113.9", TimeSpan.FromMinutes(42))] : []));
            case NetworkAction.FirewallSet:
                _firewall = request.Firewall;
                break;
            case NetworkAction.FirewallOff:
                _firewall = null;
                break;
            case NetworkAction.BlockingSet:
                _blocking = request.TurnOn;
                break;
            case NetworkAction.RemoteStatus:
                return new NetworkReply(true, Remote: _remote);
            case NetworkAction.RemoteSetup:
                _remote = new RemoteStatus(RemoteState.Installing, SharesHome: request.TurnOn, ExitNode: request.ExitNode, Output: "Adding the package source of Tailscale");
                _ = Task.Delay(3000, CancellationToken.None).ContinueWith(_ => _remote = _remote with { State = RemoteState.NeedsLogin, LoginUrl = "https://login.tailscale.com/a/0123456789abcd" }, TaskScheduler.Default)
                    .ContinueWith(_ => Task.Delay(8000), TaskScheduler.Default).Unwrap().ContinueWith(_ => _remote = Connected(), TaskScheduler.Default);
                break;
            case NetworkAction.RemoteConnect:
                _remote = Connected();
                break;
            case NetworkAction.RemoteDisconnect or NetworkAction.RemoteLogOut:
                _remote = new RemoteStatus(RemoteState.Off);
                break;
            case NetworkAction.RemoteShare:
                _remote = _remote with { SharesHome = request.TurnOn, ExitNode = request.ExitNode, NeedsApproval = request.TurnOn || request.ExitNode, HomeWaits = request.TurnOn, ExitWaits = request.ExitNode };
                break;
            case NetworkAction.ContainerStatus:
                return new NetworkReply(true, Containers: new ContainerOverview(true,
                    [new("0123456789ab", "web-1", "nginx:latest", "web", "running", HealthLevel.Ok, "Running for 3d 2h", ["8080"], 1.5, "35.2MiB"),
                     new("1123456789ab", "old", "busybox", null, "exited", HealthLevel.Ok, "Stopped", [])], [new("web", true, "/srv/containers/web")], null, null, null, null));
            case NetworkAction.ContainerLog or NetworkAction.AppFile:
                return new NetworkReply(true, Text: "services:\n  web:\n    image: nginx:latest\n    ports: [\"8080:80\"]\n");
            case NetworkAction.PinStatus:
                return new NetworkReply(true, Pins: new PinOverview("Raspberry Pi 5 Model B Rev 1.1", [.. _pins],
                    [.. Enum.GetValues<PinBus>().Select(b => new PinBusStatus(b, _buses.Contains(b), _buses.Contains(b)))], [new("28-0316a2795bff", 21.4)]));
            case NetworkAction.PinSet:
                var set = request.Pin!;
                _pins[set.Pin] = _pins[set.Pin] with
                {
                    Use = set.Use, Name = set.Name, Kept = set.Keep ? set.Use : null, High = set.Use is PinUse.OutputHigh or PinUse.InputPullUp,
                    Function = set.Use == PinUse.Unused ? "unused" : set.Use >= PinUse.OutputLow ? "output" : "input"
                };
                break;
            case NetworkAction.PinBusSet:
                if (!request.TurnOn || !_buses.Add(request.Bus!.Value))
                    _buses.Remove(request.Bus!.Value);
                return new NetworkReply(true, Text: "Saved, and it applies now.");
            case NetworkAction.I2cScan:
                return new NetworkReply(true, I2c: [new("0x3C", false, "small OLED display (SSD1306)"), new("0x68", true, null)]);
            case NetworkAction.PortSet:
                (_newAddress, _undoAt) = (request.Address, DateTime.UtcNow + NetworkUndo.ConfirmTime);
                break;
            case NetworkAction.UserList:
                return new NetworkReply(true, Users: [.. _users], Text: _greeting);
            case NetworkAction.UserGreeting:
                _greeting = request.Content!;
                return new NetworkReply(true);
            case NetworkAction.UserAdd:
                _users.Add(new(request.Name!, request.Description ?? ""));
                break;
            case NetworkAction.UserDescribe:
                _users[_users.FindIndex(u => u.Name == request.Name)] = new(request.Name!, request.Description ?? "");
                break;
            case NetworkAction.UserDelete:
                _users.RemoveAll(u => u.Name == request.Name);
                break;
        }
        return new NetworkReply(true);

        PendingUndo? Undo() => _previous is not null ? new($"Wi-Fi goes back to {_previous}", _undoAt - DateTime.UtcNow)
            : _accessPointWaits ? new("The access point is turned off again", _undoAt - DateTime.UtcNow)
            : _newAddress is not null ? new("eth0 goes back to its previous address", _undoAt - DateTime.UtcNow)
            : null;

        NetworkReply Switch(string ssid)
        {
            (_previous, _ssid, _undoAt) = (_ssid, ssid, DateTime.UtcNow + NetworkUndo.ConfirmTime);
            return new NetworkReply(true);
        }
    }
}
