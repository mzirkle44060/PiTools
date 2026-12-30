using DotnetBash;

public static class ContainerModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args is not ([] or ["update", _]))
        {
            ConsoleBuffer.WriteBufferLine("Containers Usage:");
            ConsoleBuffer.WriteBufferLine("sudo containers: Show the Docker containers of this machine");
            ConsoleBuffer.WriteBufferLine("sudo containers update <app>: Download the newest version of an app and start it, in the background");
            ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
            ConsoleBuffer.WriteBufferLine("Add and change apps on the Containers page of the web app. For everything else, there is Docker's own command: docker");
            return args is ["--help"] ? 0 : 1;
        }
        if (!Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine($"This needs administrator rights. Use: sudo containers {string.Join(' ', args)}".TrimEnd());
            return 1;
        }

        var manager = new ContainerManager(new BashExecutor());
        if (args is ["update", var app])
        {
            await manager.StartUpdateAsync(app);
            Console.WriteLine($"{app} is being updated in the background. See how it goes with: sudo containers");
            return 0;
        }

        var overview = await manager.GetAsync();
        // Not through the console buffer, which gives some characters a meaning.
        if (overview.Working is not null)
            Console.WriteLine($"{overview.Working}...");
        if ((overview.Failed ?? overview.Problem) is { } problem)
            Console.WriteLine(problem);
        if (overview.Output is not null)
            Console.WriteLine(overview.Output);
        if (!overview.Installed)
            Console.WriteLine("Docker isn't installed. Do that on the Containers page of the web app: webdevkit");
        else if (overview.Problem is null && overview.Containers.Count == 0)
            Console.WriteLine("There are no containers yet.");
        foreach (var group in overview.Containers.GroupBy(c => c.App))
        {
            Console.WriteLine(group.Key ?? "Started by themselves");
            foreach (var c in group)
                Console.WriteLine($"  {c.Name,-28} {c.Status,-30} {(c.Ports.Count == 0 ? "" : $"port {string.Join(", ", c.Ports)}")}".TrimEnd());
        }
        return overview.Failed is null && overview.Problem is null && overview.Containers.All(c => c.Level == HealthLevel.Ok) ? 0 : 1;
    }
}
