using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="App">The app that it is a part of, or null if it was started by itself.</param>
/// <param name="State">Such as "running", "exited" or "restarting".</param>
/// <param name="Status">The same for people.</param>
/// <param name="Ports">Where it can be reached, such as "8080".</param>
/// <param name="Cpu">How much of the whole machine it uses, or null if it doesn't run.</param>
/// <param name="Memory">Such as "35.2MiB", or null if it doesn't run or this machine doesn't count that.</param>
public sealed record ContainerInfo(
    string Id, string Name, string Image, string? App, string State, HealthLevel Level, string Status, IReadOnlyList<string> Ports,
    double? Cpu = null, string? Memory = null);

/// <summary>Containers that belong together, described by a file for Docker Compose.</summary>
/// <param name="Own">Whether it was added on the Containers page, which can then also change it.</param>
public sealed record ContainerApp(string Name, bool Own, string Folder);

/// <param name="Working">What is being done in the background now, or null.</param>
/// <param name="Failed">What failed the last time, or null.</param>
/// <param name="Output">The end of what that said.</param>
/// <param name="Problem">Why the containers can't be read, or null.</param>
public sealed record ContainerOverview(
    bool Installed, IReadOnlyList<ContainerInfo> Containers, IReadOnlyList<ContainerApp> Apps,
    string? Working, string? Failed, string? Output, string? Problem);

public enum ContainerJob { Install, Apply, Update, Remove }

/// <summary>Manages Docker containers. Needs to run as root.</summary>
public sealed partial class ContainerManager(ICommandRunner runner)
{
    /// <summary>Where the apps are that were added on the Containers page, each in a folder of its own.</summary>
    public const string AppsFolder = "/srv/containers";
    public const int MaxFile = 20_000;

    private const string UnitName = "pi-containers";
    private const string Program = "/opt/dotnet-linux-utils/DotnetLinuxUtils";
    private const string Folder = "/var/lib/dotnet-linux-utils-containers";
    private const string LogPath = $"{Folder}/last.log";
    private const string JobPath = $"{Folder}/job.json";
    private const string FileName = "compose.yaml";
    private const string Source = "https://download.docker.com/linux";

    /// <summary>Something that takes long, such as downloading an app.</summary>
    private sealed record Job(ContainerJob Kind, string App, string? Problem = null);

    /// <summary>What Compose needs to know about an app, as it wrote it on the app's containers.</summary>
    private sealed record Project(string Name, string Folder, string[] Files, string[] Environment);

    public async Task<ContainerOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        bool working = await IsWorkingAsync(cancellationToken);
        var job = File.Exists(JobPath) ? JsonSerializer.Deserialize<Job>(await File.ReadAllTextAsync(JobPath, cancellationToken)) : null;
        string? output = job is not null && (working || job.Problem is not null) && File.Exists(LogPath) ? Clean(string.Join('\n', File.ReadLines(LogPath).TakeLast(30))) : null;
        ContainerOverview Result(bool installed, IReadOnlyList<ContainerInfo> containers, IReadOnlyList<ContainerApp> apps, string? problem) =>
            new(installed, containers, apps, working && job is not null ? Describe(job, "Installing Docker", "Starting", "Updating", "Removing") : null,
                !working && job?.Problem is not null ? $"{Describe(job, "Installing Docker", "Starting", "Updating", "Removing")} failed. {job.Problem}" : null, output, problem);

        if (!File.Exists("/usr/bin/docker"))
            return Result(false, [], [], null);
        var inspected = await InspectAsync(cancellationToken);
        if (inspected.Problem is not null)
            return Result(true, [], [], inspected.Problem);

        var stats = await runner.RunAsync("docker", ["stats", "--no-stream", "--no-trunc", "--format", "json"], TimeSpan.FromSeconds(30), cancellationToken);
        var containers = AddUse(Parse(inspected.Json!), stats.Success ? stats.StandardOutput : "");
        var apps = ParseProjects(inspected.Json!).Select(p => new ContainerApp(p.Name, IsOwn(p.Name) && p.Folder == $"{AppsFolder}/{p.Name}", p.Folder)).ToList();
        // Also those of which nothing runs.
        if (Directory.Exists(AppsFolder))
            apps.AddRange(Directory.GetDirectories(AppsFolder).Select(d => Path.GetFileName(d)).Where(n => IsOwn(n) && apps.All(a => a.Name != n)).Select(n => new ContainerApp(n, true, $"{AppsFolder}/{n}")));
        return Result(true, containers, apps.OrderBy(a => a.Name, StringComparer.Ordinal).ToList(), null);
    }

    /// <summary>For <see cref="HealthReader"/>, when it runs as root. Others may not ask Docker.</summary>
    public async Task<IReadOnlyList<HealthCheck>> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists("/usr/bin/docker") || await InspectAsync(cancellationToken) is not { Json: { } json })
            return [];
        return Parse(json).Where(c => c.Level != HealthLevel.Ok)
            .Select(c => new HealthCheck(c.Level, $"Container {c.Name}", c.Status, "See why on the Containers page.")).ToList();
    }

    /// <summary>Starts, stops or restarts a container.</summary>
    /// <returns>Its name.</returns>
    public async Task<string> ControlAsync(string id, string action, CancellationToken cancellationToken = default)
    {
        if (action is not ("start" or "stop" or "restart"))
            throw new ArgumentException("That can't be done with a container.");
        string name = await GetNameAsync(id, cancellationToken);
        (await runner.RunAsync("docker", [action, id], TimeSpan.FromMinutes(2), cancellationToken)).EnsureSuccess($"The {action}");
        return name;
    }

    /// <summary>Returns the end of what a container wrote.</summary>
    public async Task<string> GetLogAsync(string id, CancellationToken cancellationToken = default)
    {
        // Containers write to two places, and only together are they in the right order.
        var result = await runner.RunAsync("bash", ["-c", "exec docker logs --tail 200 --timestamps \"$1\" 2>&1", "bash", CheckId(id)], TimeSpan.FromSeconds(30), cancellationToken);
        string text = Clean(result.StandardOutput);
        return text.Length <= 100_000 ? text : text[^100_000..];
    }

    /// <summary>Returns the file of an app that was added on the Containers page.</summary>
    public async Task<string> GetFileAsync(string app, CancellationToken cancellationToken = default) =>
        IsOwn(app) ? await File.ReadAllTextAsync($"{AppsFolder}/{app}/{FileName}", cancellationToken) : throw new ArgumentException("There is no such app.");

    /// <summary>Adds an app or changes one, and starts it in the background.</summary>
    /// <param name="file">A file for Docker Compose.</param>
    public async Task SaveAsync(string app, string file, bool isNew, CancellationToken cancellationToken = default)
    {
        if (!AppName().IsMatch(app))
            throw new ArgumentException("The name can have small letters, digits, - and _, and starts with a letter or digit.");
        if (file.Trim() == "" || file.Length > MaxFile)
            throw new ArgumentException($"Paste the file for Docker Compose. It can have up to {MaxFile:N0} characters.");
        await EnsureIdleAsync(cancellationToken);
        var inspected = await InspectAsync(cancellationToken);
        if (inspected.Problem is not null)
            throw new InvalidOperationException(inspected.Problem);
        string folder = $"{AppsFolder}/{app}", path = $"{folder}/{FileName}";
        if (isNew ? File.Exists(path) || ParseProjects(inspected.Json!).Any(p => p.Name == app) : !File.Exists(path))
            throw new ArgumentException(isNew ? "There is an app with that name already." : "There is no such app.");

        // Others may enter it, because the app itself can keep files there under another user.
        RootFile.MakeFolder(folder, everybodyReads: true);
        // The file can have passwords in it.
        string waiting = $"{folder}/waiting.yaml";
        RootFile.Write(waiting, file.ReplaceLineEndings("\n").TrimEnd() + "\n");
        var check = await runner.RunAsync("docker", ["compose", "-p", app, "--project-directory", folder, "-f", waiting, "config", "--quiet"], cancellationToken: cancellationToken);
        if (!check.Success)
        {
            File.Delete(waiting);
            string message = check.StandardError.Trim().Split('\n')[^1].Replace(waiting, "the file");
            throw new ArgumentException(message.Contains("'compose' is not a docker command") || message.Contains("unknown shorthand flag")
                ? "This needs Docker Compose, which isn't installed. Install the package docker-compose-plugin or docker-compose-v2."
                : $"Docker Compose doesn't accept that: {message}");
        }
        File.Move(waiting, path, overwrite: true);
        await StartJobAsync(new Job(ContainerJob.Apply, app), cancellationToken);
    }

    /// <summary>Downloads the newest version of an app and starts it, in the background.</summary>
    public async Task StartUpdateAsync(string app, CancellationToken cancellationToken = default)
    {
        await FindProjectAsync(app, cancellationToken);
        await StartJobAsync(new Job(ContainerJob.Update, app), cancellationToken);
    }

    /// <summary>Stops an app that was added on the Containers page and takes it away. What it stored stays.</summary>
    public async Task StartRemoveAsync(string app, CancellationToken cancellationToken = default)
    {
        if (!IsOwn(app))
            throw new ArgumentException("There is no such app.");
        await StartJobAsync(new Job(ContainerJob.Remove, app), cancellationToken);
    }

    /// <summary>Takes a container away that doesn't run. What it stored in volumes stays.</summary>
    /// <returns>Its name.</returns>
    public async Task<string> RemoveContainerAsync(string id, CancellationToken cancellationToken = default)
    {
        string name = await GetNameAsync(id, cancellationToken);
        (await runner.RunAsync("docker", ["rm", id], cancellationToken: cancellationToken)).EnsureSuccess("Removing the container");
        return name;
    }

    private async Task<string> GetNameAsync(string id, CancellationToken cancellationToken) =>
        (await runner.RunAsync("docker", ["inspect", "--type", "container", "--format", "{{.Name}}", CheckId(id)], cancellationToken: cancellationToken))
            .EnsureSuccess("Finding the container").StandardOutput.Trim().TrimStart('/');

    public async Task StartInstallAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists("/usr/bin/docker"))
            throw new InvalidOperationException("Docker is installed already.");
        await StartJobAsync(new Job(ContainerJob.Install, ""), cancellationToken);
    }

    /// <summary>Does what is waiting to be done. systemd runs it.</summary>
    public async Task RunJobAsync(CancellationToken cancellationToken = default)
    {
        var job = JsonSerializer.Deserialize<Job>(await File.ReadAllTextAsync(JobPath, cancellationToken))!;
        try
        {
            await RunJobAsync(job, cancellationToken);
        }
        catch (Exception ex) when (ex is CommandFailedException or InvalidOperationException or ArgumentException or IOException or HttpRequestException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RootFile.Write(JobPath, JsonSerializer.Serialize(job with { Problem = ex.Message }));
            throw;
        }
        File.Delete(JobPath);
    }

    private async Task RunJobAsync(Job job, CancellationToken cancellationToken)
    {
        var source = new PackageSource(runner, LogPath);
        if (job.Kind == ContainerJob.Install)
        {
            var (id, codename) = await PackageSource.GetSystemAsync(cancellationToken);
            if (!File.Exists("/etc/docker/daemon.json"))
                // Without a limit, the logs of containers fill an SD card sooner or later. And without the other setting,
                // Docker stops this machine from being a router.
                RootFile.Write("/etc/docker/daemon.json", """
                    {
                      "log-driver": "json-file",
                      "log-opts": { "max-size": "10m", "max-file": "3" },
                      "ip-forward-no-drop": true
                    }

                    """.ReplaceLineEndings("\n"), everybodyReads: true);
            await source.InstallAsync("docker", $"{Source}/{id}/gpg", $"{Source}/{id} {codename} stable",
                ["docker-ce", "docker-ce-cli", "containerd.io", "docker-compose-plugin", "docker-buildx-plugin"], cancellationToken);
            await source.RunAsync(["systemctl", "enable", "--now", "docker"], cancellationToken);
            return;
        }

        var project = await FindProjectAsync(job.App, cancellationToken);
        string[] compose = ["docker", "compose", "--ansi", "never", "--progress", "plain", "-p", project.Name, "--project-directory", project.Folder,
            .. project.Files.SelectMany(f => new[] { "-f", f }), .. project.Environment.SelectMany(e => new[] { "--env-file", e })];
        switch (job.Kind)
        {
            case ContainerJob.Update:
                await source.RunAsync([.. compose, "pull", "--ignore-buildable"], cancellationToken);
                goto case ContainerJob.Apply;
            case ContainerJob.Apply:
                await source.RunAsync([.. compose, "up", "-d", "--remove-orphans"], cancellationToken);
                // The versions that were replaced. Nothing uses them any more.
                await source.RunAsync(["docker", "image", "prune", "--force"], cancellationToken);
                break;
            case ContainerJob.Remove:
                await source.RunAsync([.. compose, "down", "--remove-orphans"], cancellationToken);
                // Kept under another name, because it can hold settings that somebody needs again.
                File.Move($"{project.Folder}/{FileName}", $"{project.Folder}/{FileName}.removed", overwrite: true);
                break;
        }
    }

    /// <summary>Parses the answer of "docker inspect" for containers.</summary>
    public static IReadOnlyList<ContainerInfo> Parse(string json) => (JsonNode.Parse(json) as JsonArray ?? []).Select(c => c!).Select(c =>
    {
        var state = c["State"]!;
        string status = (string?)state["Status"] ?? "", health = (string?)state["Health"]?["Status"] ?? "";
        long code = (long?)state["ExitCode"] ?? 0;
        var started = (DateTimeOffset?)state["StartedAt"] ?? default;
        string uptime = HealthReader.FormatDuration(DateTimeOffset.UtcNow - started);
        var (level, text) = (status, health) switch
        {
            ("running", "unhealthy") => (HealthLevel.Problem, "Runs, but says that it isn't well"),
            ("running", "starting") => (HealthLevel.Ok, "Starting"),
            ("running", _) => (HealthLevel.Ok, $"Running for {uptime}"),
            ("restarting", _) => (HealthLevel.Problem, $"Keeps failing. It ended with code {code} {(long?)c["RestartCount"] ?? 0} times"),
            ("paused", _) => (HealthLevel.Ok, "Paused"),
            ("dead", _) => (HealthLevel.Problem, "Broken. Remove it"),
            ("created", _) => (HealthLevel.Ok, "Never started"),
            // Docker gave up starting it again.
            _ when code is not (0 or 137 or 143) && (string?)c["HostConfig"]?["RestartPolicy"]?["Name"] == "on-failure" => (HealthLevel.Problem, $"Kept failing. It ended with code {code}"),
            // 137 and 143 mean that somebody stopped it.
            _ => (HealthLevel.Ok, code is 0 or 137 or 143 ? "Stopped" : $"Ended with code {code}")
        };
        return new ContainerInfo(((string)c["Id"]!)[..12], ((string?)c["Name"] ?? "").TrimStart('/'), (string?)c["Config"]?["Image"] ?? "",
            (string?)c["Config"]?["Labels"]?["com.docker.compose.project"], status, level, text, ParsePorts(c["NetworkSettings"]?["Ports"]));
    }).OrderBy(c => c.App ?? c.Name, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();

    private static IReadOnlyList<string> ParsePorts(JsonNode? ports) => (ports as JsonObject ?? [])
        .SelectMany(p => (p.Value as JsonArray ?? []).Select(b => (string?)b?["HostIp"] is "127.0.0.1" or "::1"
            ? $"{(string?)b["HostPort"]} (only from this machine)" : $"{(string?)b?["HostPort"]}{(p.Key.EndsWith("/udp") ? " UDP" : "")}"))
        // Once for IPv4 and once for IPv6.
        .Distinct().ToList();

    /// <summary>Adds what "docker stats" says, with one line of JSON for each container.</summary>
    public static IReadOnlyList<ContainerInfo> AddUse(IReadOnlyList<ContainerInfo> containers, string stats)
    {
        var use = stats.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith('{')).Select(l => JsonNode.Parse(l)!)
            .Where(n => (string?)n["ID"] is { Length: >= 12 }).DistinctBy(n => ((string)n["ID"]!)[..12]).ToDictionary(n => ((string)n["ID"]!)[..12]);
        return containers.Select(c =>
        {
            if (c.State != "running" || !use.TryGetValue(c.Id, out var node))
                return c;
            // Docker says 100% for each processor.
            double? cpu = double.TryParse(((string?)node["CPUPerc"] ?? "").TrimEnd('%'), CultureInfo.InvariantCulture, out double percent) ? percent / Environment.ProcessorCount : null;
            string memory = ((string?)node["MemUsage"] ?? "").Split('/')[0].Trim();
            // Raspberry Pi OS doesn't count it unless that is turned on.
            return c with { Cpu = cpu, Memory = memory is "" or "0B" or "--" ? null : memory };
        }).ToList();
    }

    private static IReadOnlyList<Project> ParseProjects(string json) => (JsonNode.Parse(json) as JsonArray ?? [])
        .Select(c => c?["Config"]?["Labels"]).OfType<JsonNode>().Where(l => (string?)l["com.docker.compose.project"] is { Length: > 0 })
        .Select(l => new Project((string)l["com.docker.compose.project"]!, (string?)l["com.docker.compose.project.working_dir"] ?? "",
            Split(l["com.docker.compose.project.config_files"]), Split(l["com.docker.compose.project.environment_file"])))
        .DistinctBy(p => p.Name).ToList();

    private static string[] Split(JsonNode? list) => ((string?)list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    private async Task<Project> FindProjectAsync(string app, CancellationToken cancellationToken)
    {
        if (IsOwn(app))
            return new Project(app, $"{AppsFolder}/{app}", [$"{AppsFolder}/{app}/{FileName}"], []);
        var inspected = await InspectAsync(cancellationToken);
        var project = inspected.Json is null ? null : ParseProjects(inspected.Json).FirstOrDefault(p => p.Name == app);
        if (project is null)
            throw new ArgumentException("There is no such app.");
        if (project.Files.Length == 0 || project.Files.FirstOrDefault(f => !File.Exists(f)) is not null)
            throw new InvalidOperationException($"The file that this app was started from isn't there any more: {string.Join(", ", project.Files)}");
        return project;
    }

    private async Task<(string? Json, string? Problem)> InspectAsync(CancellationToken cancellationToken)
    {
        // Both in one go, so that a container that ends in between doesn't matter much.
        var result = await runner.RunAsync("bash", ["-c", "ids=$(docker ps -aq) || exit 9; if [ -z \"$ids\" ]; then echo '[]'; else docker inspect --type container $ids; fi"],
            TimeSpan.FromSeconds(30), cancellationToken);
        return result.ExitCode == 9 || result.TimedOut || !result.StandardOutput.TrimStart().StartsWith('[')
            ? (null, "Docker doesn't run. See why with: services log docker") : (result.StandardOutput, null);
    }

    private async Task StartJobAsync(Job job, CancellationToken cancellationToken)
    {
        await EnsureIdleAsync(cancellationToken);
        RootFile.Write(JobPath, JsonSerializer.Serialize(job));
        RootFile.Write(LogPath, "");
        (await runner.RunAsync("systemd-run", ["--quiet", "--collect", $"--unit={UnitName}", "--setenv=HOME=/root", Program, "run-containers"], cancellationToken: cancellationToken))
            .EnsureSuccess("Starting that");
    }

    private async Task EnsureIdleAsync(CancellationToken cancellationToken)
    {
        if (await IsWorkingAsync(cancellationToken))
            throw new InvalidOperationException("Something else is being done with the containers. Try again when that has finished.");
    }

    private async Task<bool> IsWorkingAsync(CancellationToken cancellationToken) =>
        (await runner.RunAsync("systemctl", ["is-active", $"{UnitName}.service"], cancellationToken: cancellationToken)).StandardOutput.Trim() is "active" or "activating";

    private static string Describe(Job job, string install, string apply, string update, string remove) => job.Kind switch
    {
        ContainerJob.Install => install,
        ContainerJob.Apply => $"{apply} {job.App}",
        ContainerJob.Update => $"{update} {job.App}",
        _ => $"{remove} {job.App}"
    };

    private static bool IsOwn(string app) => AppName().IsMatch(app) && File.Exists($"{AppsFolder}/{app}/{FileName}");

    private static string CheckId(string id) => ContainerId().IsMatch(id) ? id : throw new ArgumentException("There is no such container.");

    /// <summary>Takes out colors and other codes for terminals.</summary>
    private static string Clean(string text) => string.Concat(TerminalCode().Replace(text, "").Where(c => c is '\n' or '\t' || !char.IsControl(c)));

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,39}\z")]
    private static partial Regex AppName();

    [GeneratedRegex(@"^[0-9a-f]{12,64}\z")]
    private static partial Regex ContainerId();

    [GeneratedRegex(@"\x1B(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07]*\x07|[@-Z\\-_])")]
    private static partial Regex TerminalCode();
}
