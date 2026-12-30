using System.Text;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="Description">Whatever helps to recognize the user, or empty.</param>
public sealed record RadiusUser(string Name, string Description);

/// <summary>
/// Reads and edits a FreeRADIUS "users" file, and restarts the service. Uses sudo, because only FreeRADIUS
/// itself can normally read the file.
/// </summary>
public sealed partial class RadiusUserStore(string filePath, ICommandRunner runner)
{
    // A comment right above the entry, which FreeRADIUS ignores.
    private const string DescriptionStart = "# Description: ";

    // Also a comment, so that it stays with the users that get it.
    private const string GreetingStart = "# Greeting: ";

    /// <summary>What users are told when they sign in, until somebody chooses another greeting.</summary>
    public const string DefaultGreeting = "Hello, welcome to z4labs.tech 5G Network. A zero carbon footprint endeavor.";
    public const int MaxGreeting = 200;

    public string FilePath { get; } = filePath;

    /// <summary>Holds the file as it was before the last delete.</summary>
    public string DeleteBackupPath => FilePath + ".before-delete.bak";

    public async Task<string> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        var result = await runner.RunAsync("sudo", ["cat", "--", FilePath], cancellationToken: cancellationToken);
        return result.EnsureSuccess("Reading the Radius users").StandardOutput;
    }

    /// <summary>Returns everybody, without passwords and without the entries that apply to all users.</summary>
    public async Task<IReadOnlyList<RadiusUser>> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        string[] lines = (await ReadAllAsync(cancellationToken)).Split('\n');
        return Enumerable.Range(0, lines.Length)
            .Where(i => ParseName(lines[i]) is not (null or "DEFAULT"))
            .Select(i => new RadiusUser(ParseName(lines[i])!, DescriptionAbove(lines, i)))
            .DistinctBy(u => u.Name).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Returns what new users will be told when they sign in.</summary>
    public async Task<string> GetGreetingAsync(CancellationToken cancellationToken = default) => FindGreeting(await ReadAllAsync(cancellationToken));

    /// <summary>
    /// Changes the greeting for new users and for those who get one already, after backing up the file.
    /// The service must be restarted before it takes effect.
    /// </summary>
    public async Task SetGreetingAsync(string greeting, CancellationToken cancellationToken = default)
    {
        // The other apostrophe would end the text for FreeRADIUS.
        greeting = greeting.Trim().Replace('\'', '\u2019');
        string quoted = QuoteValue(greeting, "greeting");
        // RADIUS has room for 253 bytes.
        if (greeting.Length > MaxGreeting || Encoding.UTF8.GetByteCount(greeting) > 253 || greeting.Any(c => c is '\u2028' or '\u2029'))
            throw new ArgumentException($"A greeting is one line of at most {MaxGreeting} characters.");

        var lines = (await ReadAllAsync(cancellationToken)).Split('\n').ToList();
        bool ofUser = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (ParseName(lines[i]) is { } name)
                ofUser = name != "DEFAULT";
            else if (ofUser && ReplyMessage().IsMatch(lines[i]))
                lines[i] = ReplyMessage().Replace(lines[i], match => match.Groups[1].Value + quoted);
        }
        lines.RemoveAll(line => line.StartsWith(GreetingStart));
        lines.Insert(0, GreetingStart + greeting);
        await BackupAsync(cancellationToken);
        await WriteAsync(string.Join('\n', lines), cancellationToken);
    }

    /// <summary>Changes a user's description. An empty one removes it. Takes effect without a restart.</summary>
    public async Task SetDescriptionAsync(string username, string description, CancellationToken cancellationToken = default)
    {
        string comment = FormatDescription(description);
        var lines = (await ReadAllAsync(cancellationToken)).Split('\n').ToList();
        int entry = lines.FindIndex(line => ParseName(line) == username);
        if (entry < 0 || username == "DEFAULT")
            throw new ArgumentException($"There is no user {username}.");
        if (entry > 0 && lines[entry - 1].StartsWith(DescriptionStart))
            lines.RemoveAt(--entry);
        if (comment.Length > 0)
            lines.Insert(entry, comment);
        await WriteAsync(string.Join('\n', lines), cancellationToken);
    }

    /// <summary>
    /// Changes a password and leaves the rest of the entry alone. The service must be restarted before it takes effect.
    /// </summary>
    public async Task ChangePasswordAsync(
        string username, string password, CancellationToken cancellationToken = default)
    {
        string quoted = QuoteValue(password, "password");
        string[] lines = (await ReadAllAsync(cancellationToken)).Split('\n');
        int[] entries = Enumerable.Range(0, lines.Length).Where(i => ParseName(lines[i]) == username).ToArray();
        if (entries.Length == 0)
            throw new ArgumentException($"There is no user {username}.");
        if (entries.Length > 1 || PasswordCheck().Count(lines[entries[0]]) != 1)
            throw new ArgumentException($"{username} has an unusual entry. Change it by hand in {FilePath}.");

        lines[entries[0]] = PasswordCheck().Replace(lines[entries[0]], match => match.Groups[1].Value + quoted);
        await WriteAsync(string.Join('\n', lines), cancellationToken);
    }

    /// <summary>Returns the user's whole entry, or null if there is none.</summary>
    public async Task<string?> FindAsync(string username, CancellationToken cancellationToken = default)
    {
        string[] lines = (await ReadAllAsync(cancellationToken)).Split('\n');
        int start = Array.FindIndex(lines, line => ParseName(line) == username);
        return start < 0 ? null : string.Join('\n', lines[start..EntryEnd(lines, start)]).TrimEnd('\r');
    }

    /// <summary>Adds a user. The service must be restarted before it takes effect.</summary>
    public async Task AddAsync(
        string username, string password, string description = "", CancellationToken cancellationToken = default)
    {
        if (username is "" or "DEFAULT")
            throw new ArgumentException("The username can't be empty or DEFAULT, which matches every user.");

        string comment = FormatDescription(description);
        string current = await ReadAllAsync(cancellationToken);
        string entry = (comment.Length > 0 ? comment + "\n" : "") + $"{QuoteName(username)}     Cleartext-Password := {QuoteValue(password, "password")}\n"
            + $"         Reply-Message = {QuoteValue(FindGreeting(current), "greeting")}\n\n";
        if (current.Split('\n').Any(line => ParseName(line) == username))
            throw new ArgumentException($"{username} already exists.");

        string separator = current.Length > 0 && !current.EndsWith('\n') ? "\n" : string.Empty;
        await WriteAsync(current + separator + entry, cancellationToken);
    }

    /// <summary>
    /// Removes every entry for the user, however many lines each has, after backing up the file.
    /// Returns false, and changes nothing, if there is no such user.
    /// </summary>
    public async Task<bool> DeleteAsync(string username, CancellationToken cancellationToken = default)
    {
        string[] lines = (await ReadAllAsync(cancellationToken)).Split('\n');
        var kept = new List<string>(lines.Length);
        bool found = false;

        for (int i = 0; i < lines.Length;)
        {
            if (ParseName(lines[i]) != username)
            {
                kept.Add(lines[i++]);
                continue;
            }

            found = true;
            if (kept.Count > 0 && kept[^1].StartsWith(DescriptionStart))
                kept.RemoveAt(kept.Count - 1);
            i = EntryEnd(lines, i);
            // Drop the blank lines after the entry, but keep the file's final line break.
            while (i < lines.Length - 1 && string.IsNullOrWhiteSpace(lines[i]))
                i++;
        }

        if (!found)
            return false;

        await CopyToAsync(DeleteBackupPath, cancellationToken);
        await WriteAsync(string.Join('\n', kept), cancellationToken);
        return true;
    }

    /// <summary>Copies the file to a .bak file beside it and returns that path.</summary>
    public async Task<string> BackupAsync(CancellationToken cancellationToken = default)
    {
        string backupPath = FilePath + ".bak";
        await CopyToAsync(backupPath, cancellationToken);
        return backupPath;
    }

    public async Task RestartServiceAsync(CancellationToken cancellationToken = default)
    {
        // Stopping fails if the service is already down; only the start matters.
        await runner.RunAsync("sudo", ["service", "freeradius", "stop"], cancellationToken: cancellationToken);
        var start = await runner.RunAsync("sudo", ["service", "freeradius", "start"], cancellationToken: cancellationToken);
        start.EnsureSuccess("Starting the Radius service");
    }

    private async Task CopyToAsync(string path, CancellationToken cancellationToken)
    {
        // -p keeps the owner and mode, so that the passwords in the copy stay as private.
        var result = await runner.RunAsync("sudo", ["cp", "-p", "--", FilePath, path], cancellationToken: cancellationToken);
        result.EnsureSuccess("Backing up the Radius users");
    }

    private async Task WriteAsync(string content, CancellationToken cancellationToken)
    {
        // Text that wasn't UTF-8 was replaced by this character when reading, and would be lost.
        if (content.Contains('\uFFFD'))
            throw new InvalidOperationException($"{FilePath} contains text that isn't UTF-8. Fix that first, by hand.");

        // tee writes in place: replacing the file would lose its owner and mode, or a symlink that leads to it.
        var result = await runner.RunAsync("sudo", ["tee", "--", FilePath],
            cancellationToken: cancellationToken, standardInput: content);
        result.EnsureSuccess("Saving the Radius users");
    }

    /// <summary>An entry is its first line plus the indented lines that follow it.</summary>
    private static int EntryEnd(string[] lines, int start)
    {
        int end = start + 1;
        while (end < lines.Length && !string.IsNullOrWhiteSpace(lines[end]) && lines[end][0] is ' ' or '\t')
            end++;
        return end;
    }

    /// <summary>Returns the user that an entry's first line names, or null for any other line.</summary>
    private static string? ParseName(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || char.IsWhiteSpace(line[0]) || line[0] is '#' or '$')
            return null;

        if (line[0] == '"')
        {
            int close = line.IndexOf('"', 1);
            return close < 0 ? null : line[1..close];
        }

        return line.Split([' ', '\t', '\r'], 2)[0];
    }

    private static string DescriptionAbove(string[] lines, int entry) =>
        entry > 0 && lines[entry - 1].StartsWith(DescriptionStart) ? lines[entry - 1][DescriptionStart.Length..].Trim() : "";

    private static string FindGreeting(string content) =>
        content.Split('\n').FirstOrDefault(line => line.StartsWith(GreetingStart))?[GreetingStart.Length..].Trim() is { Length: > 0 } greeting ? greeting : DefaultGreeting;

    private static string FormatDescription(string description)
    {
        description = description.Trim();
        // A line break would turn the rest of it into settings for FreeRADIUS.
        if (description.Length > 200 || description.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
            throw new ArgumentException("A description is one line of at most 200 characters.");
        return description.Length == 0 ? "" : DescriptionStart + description;
    }

    private static string QuoteName(string name)
    {
        if (name.All(IsPlain))
            return name;
        if (name.Any(c => char.IsControl(c) || c is '"' or '\\'))
            throw new ArgumentException("The username can't contain double quotes, backslashes or control characters.");
        return $"\"{name}\"";
    }

    // Single quotes keep % and $ literal. Escaping differs between FreeRADIUS versions, so avoid needing it.
    private static string QuoteValue(string value, string description)
    {
        if (value.Length == 0 || value.Any(c => char.IsControl(c) || c is '\'' or '\\'))
            throw new ArgumentException(
                $"The {description} can't be empty or contain single quotes, backslashes or control characters.");
        return $"'{value}'";
    }

    // The part before the password, then the password with or without quotes.
    [GeneratedRegex("""(Cleartext-Password\s*:=\s*)("(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*'|[^\s,"']+)""")]
    private static partial Regex PasswordCheck();

    // The same for a greeting, which is on a line of its own below the user's name.
    [GeneratedRegex("""^(\s+Reply-Message\s*[:+]?=\s*)("(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*')""")]
    private static partial Regex ReplyMessage();

    private static bool IsPlain(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@';
}
