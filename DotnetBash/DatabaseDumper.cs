namespace DotnetBash;

/// <param name="Problem">Why it can't be backed up, or null.</param>
public sealed record FoundDatabase(string Name, string? Problem);

/// <summary>
/// Exports the databases on this machine. The files of a running database change all the time, so a plain copy of them
/// can be useless.
/// </summary>
public sealed class DatabaseDumper(ICommandRunner runner)
{
    private static readonly TimeSpan DumpTimeout = TimeSpan.FromHours(3);

    /// <param name="Services">What it can be called in systemd.</param>
    /// <param name="Tools">What exports it. Any of them will do.</param>
    /// <param name="Package">What has the tool in it.</param>
    /// <param name="Script">Exports to $2 with the tool $1. The folder of $2 exists and belongs to root.</param>
    private sealed record Kind(string Name, string[] Services, string[] Tools, string Package, string FileName, string Script);

    private static readonly Kind[] Kinds =
    [
        new("MongoDB", ["mongod", "mongodb"], ["mongodump"], "mongodb-database-tools", "mongodb.archive", """exec "$1" --quiet --archive="$2" """),
        new("PostgreSQL", ["postgresql"], ["pg_dumpall"], "postgresql-client", "postgresql.sql", """exec runuser -u postgres -- "$1" >"$2" """),
        new("MariaDB or MySQL", ["mariadb", "mysql"], ["mariadb-dump", "mysqldump"], "mariadb-client", "mysql.sql",
            """exec "$1" --all-databases --single-transaction --routines --events --result-file="$2" """),
        new("InfluxDB", ["influxdb"], ["influxd"], "influxdb", "influxdb",
            """case $("$1" version) in *v2.*|*\ 2.*) echo "InfluxDB 2 needs its own access token for this" >&2; exit 1;; esac; exec "$1" backup -portable "$2" """),
        new("Redis", ["redis-server", "redis"], ["redis-cli"], "redis-tools", "redis.rdb", """exec "$1" --rdb "$2" """),
    ];

    /// <summary>Returns the databases that run now.</summary>
    public async Task<IReadOnlyList<FoundDatabase>> FindAsync(CancellationToken cancellationToken = default) =>
        (await FindKindsAsync(cancellationToken)).Select(f => new FoundDatabase(f.Kind.Name, f.Tool is null ? Missing(f.Kind) : null)).ToList();

    /// <summary>Exports every database that runs now, and returns what went wrong.</summary>
    /// <param name="folder">An empty folder that only root can read.</param>
    public async Task<IReadOnlyList<string>> DumpAsync(string folder, CancellationToken cancellationToken = default)
    {
        var problems = new List<string>();
        foreach (var (kind, tool) in await FindKindsAsync(cancellationToken))
        {
            if (tool is null)
            {
                problems.Add($"{kind.Name} is missing: {Missing(kind)}");
                continue;
            }
            var result = await runner.RunAsync("bash", ["-c", kind.Script, "bash", tool, Path.Combine(folder, kind.FileName)], DumpTimeout, cancellationToken);
            if (!result.Success)
                problems.Add($"{kind.Name} is missing: {(result.TimedOut ? "exporting it took too long" : LastLine(result))}");
        }
        return problems;
    }

    private async Task<IReadOnlyList<(Kind Kind, string? Tool)>> FindKindsAsync(CancellationToken cancellationToken)
    {
        var found = new List<(Kind, string?)>();
        foreach (var kind in Kinds)
        {
            // Succeeds if any of them is active.
            var active = await runner.RunAsync("systemctl", ["is-active", "--quiet", .. kind.Services], cancellationToken: cancellationToken);
            if (!active.Success)
                continue;
            string? tool = kind.Tools.FirstOrDefault(t => (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin").Split(':').Any(p => File.Exists(Path.Combine(p, t))));
            found.Add((kind, tool));
        }
        return found;
    }

    private static string Missing(Kind kind) => $"{kind.Tools[0]} isn't installed. It is in the package {kind.Package}";

    private static string LastLine(CommandResult result) =>
        (result.StandardError + "\n" + result.StandardOutput).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase) || l.Contains("fail", StringComparison.OrdinalIgnoreCase))
        ?? result.StandardError.Trim().Split('\n')[^1];
}
