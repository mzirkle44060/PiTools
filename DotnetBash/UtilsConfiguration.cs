using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>Changes configuration.json and keeps the comments in it.</summary>
/// <param name="path">The file.</param>
public sealed partial class UtilsConfiguration(string path, ICommandRunner runner)
{
    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Returns the services that this machine watches.</summary>
    public IReadOnlyList<string> GetServices()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path), Options);
        return document.RootElement.TryGetProperty("Services", out var services)
            ? services.EnumerateArray().Select(s => s.GetString() ?? "").ToList() : [];
    }

    /// <summary>
    /// Changes the services that this machine watches. New ones have to be installed. Ones that were listed before may
    /// be missing, because the same list can be used on several machines.
    /// </summary>
    public async Task SetServicesAsync(IReadOnlyList<string> names, CancellationToken cancellationToken = default)
    {
        names = names.Select(n => n.Trim()).Select(n => n.EndsWith(".service") ? n[..^".service".Length] : n).ToList();
        if (names.FirstOrDefault(n => !ServiceName().IsMatch(n)) is string invalid)
            throw new ArgumentException($"\"{invalid}\" can't be the name of a service.");
        if (names.Count > 40 || names.Distinct().Count() != names.Count)
            throw new ArgumentException("List each service once, and at most 40.");
        var added = names.Except(GetServices()).ToList();
        var missing = (await new ServiceManager(runner).GetStatusAsync(added, cancellationToken)).FirstOrDefault(s => !s.Installed);
        if (missing is not null)
            throw new ArgumentException($"There is no service {missing.Name} on this machine.");

        string content = await File.ReadAllTextAsync(path, cancellationToken);
        if (ServiceList().Count(content) != 1)
            throw new InvalidOperationException($"The list of services in {path} can't be found. Change it by hand.");
        // Nothing in the names needs escaping: see ServiceName.
        string list = $"\"Services\": [ {string.Join(", ", names.Select(n => $"\"{n}\""))} ]";
        content = ServiceList().Replace(content, _ => list);
        JsonDocument.Parse(content, Options).Dispose();

        var result = await runner.RunAsync("sudo", ["tee", "--", path], cancellationToken: cancellationToken, standardInput: content);
        result.EnsureSuccess("Saving the list of services");
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9@_.:-]{0,99}\z")]
    private static partial Regex ServiceName();

    // At the start of a line, so that it doesn't match a comment.
    [GeneratedRegex("""(?<=^[ \t]*)"Services"\s*:\s*\[[^\]]*\]""", RegexOptions.Multiline)]
    private static partial Regex ServiceList();
}
