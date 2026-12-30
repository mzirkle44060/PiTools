using System.Globalization;
using DotnetBash;

public static class SecurityModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args is not ([] or ["firewall", "off"] or ["passwords", "on"] or ["unblock", _]))
        {
            ConsoleBuffer.WriteBufferLine("Security Usage:");
            ConsoleBuffer.WriteBufferLine("sudo security: Show failed logins, open ports, the firewall and SSH");
            ConsoleBuffer.WriteBufferLine("sudo security firewall off: Turn the firewall off, if it keeps something out that you need");
            ConsoleBuffer.WriteBufferLine("sudo security passwords on: Let people log in with a password over SSH again");
            ConsoleBuffer.WriteBufferLine("sudo security unblock <address>: Let an address in again that was blocked for guessing passwords");
            ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
            ConsoleBuffer.WriteBufferLine("Everything else is on the Security page of the web app, where a mistake undoes itself.");
            return args is ["--help"] ? 0 : 1;
        }
        if (!Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine($"This needs administrator rights. Use: sudo security {string.Join(' ', args)}".TrimEnd());
            return 1;
        }

        var runner = new BashExecutor();
        switch (args)
        {
            case ["firewall", "off"]:
                await new FirewallManager(runner).TurnOffAsync();
                Console.WriteLine("The firewall is off.");
                return 0;
            case ["passwords", "on"]:
                var ssh = new SshManager(runner);
                await ssh.SetAsync(passwords: true, root: (await ssh.GetAsync())?.Root ?? false);
                await new NetworkUndo(runner).KeepAsync();
                Console.WriteLine("Passwords work again.");
                return 0;
            case ["unblock", var address]:
                await new LoginBlocker(runner).UnblockAsync(address);
                Console.WriteLine($"{address} is let in again.");
                return 0;
        }

        // Not through the console buffer, because attackers choose some of this text.
        var status = await new SshManager(runner).GetAsync();
        Console.WriteLine(status is null ? "SSH: not here" : $"SSH: port {status.Port}, passwords {(status.Passwords ? "work" : "don't work, only keys")}, root {(status.Root ? "can log in with a key" : "can't log in")}");
        foreach (var key in status?.Keys ?? [])
            Console.WriteLine($"  Key of {key.User}: {key.Name} ({key.Type}, {key.Fingerprint})");

        var firewall = await new FirewallManager(runner).GetAsync();
        Console.WriteLine($"\nFirewall: {(firewall.On ? "on" : firewall.Other is null ? "off" : $"{firewall.Other} is in use")}");
        foreach (var port in firewall.Open)
        {
            var rule = firewall.Rules.FirstOrDefault(r => r.Port == port.Port && r.Tcp == port.Tcp);
            string who = !firewall.On ? "" : rule is null ? "blocked" : rule.Anywhere ? "anywhere" : "local network";
            Console.WriteLine($"  {port.Port.ToString(CultureInfo.InvariantCulture) + (port.Tcp ? "/tcp" : "/udp"),-10} {who,-14} {port.Program}{(port.Hint is null ? "" : $". {port.Hint}")}");
        }

        var activity = await new SshManager(runner).GetActivityAsync(7);
        Console.WriteLine($"\nFailed logins over SSH in 7 days: {activity.Failed}");
        foreach (var attacker in activity.Attackers.Take(10))
            Console.WriteLine($"  {attacker.Address,-20} {attacker.Count,6}  as {string.Join(", ", attacker.Names)}");
        var blocker = new LoginBlocker(runner);
        Console.WriteLine($"Blocking them: {(await blocker.IsOnAsync() ? "on" : "off")}");
        foreach (var blocked in await blocker.GetBlockedAsync())
            Console.WriteLine($"  {blocked.Address} is blocked for {HealthReader.FormatDuration(blocked.Left)}");
        return 0;
    }
}
