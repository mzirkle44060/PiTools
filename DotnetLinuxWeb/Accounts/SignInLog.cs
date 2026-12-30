using System.Text.Json;

namespace DotnetLinuxWeb.Accounts;

/// <param name="WrongPasswords">How many were tried for this name after it.</param>
public sealed record SignIn(DateTimeOffset Time, string Address, int WrongPasswords = 0);

/// <summary>Remembers when and from where everybody last logged in, so that they can notice if it wasn't them.</summary>
/// <param name="stateFolder">Where to remember it, or null to forget it at the next start.</param>
public sealed class SignInLog(string? stateFolder, TimeProvider time, ILogger<SignInLog> logger)
{
    private readonly Lock _lock = new();
    private readonly string? _path = stateFolder is null ? null : Path.Combine(stateFolder, "sign-ins.json");
    private Dictionary<string, SignIn>? _last;

    /// <summary>Returns the login before this one, or null if this is the first.</summary>
    public SignIn? Succeeded(string user, string address)
    {
        lock (_lock)
        {
            var last = Read();
            var before = last.GetValueOrDefault(user);
            last[user] = new SignIn(time.GetUtcNow(), address);
            Write(last);
            return before;
        }
    }

    /// <summary>Only counts for names that have logged in before, so that made-up ones can't fill the file.</summary>
    public void Failed(string user)
    {
        lock (_lock)
        {
            var last = Read();
            if (last.GetValueOrDefault(user) is not { } before)
                return;
            last[user] = before with { WrongPasswords = before.WrongPasswords + 1 };
            Write(last);
        }
    }

    private Dictionary<string, SignIn> Read()
    {
        if (_last is not null)
            return _last;
        try
        {
            if (_path is not null && File.Exists(_path))
                return _last = JsonSerializer.Deserialize<Dictionary<string, SignIn>>(File.ReadAllText(_path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "The last logins can't be read");
        }
        return _last = [];
    }

    // Nobody is kept out because this can't be saved.
    private void Write(Dictionary<string, SignIn> last)
    {
        if (_path is null)
            return;
        try
        {
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(last));
            File.Move(_path + ".new", _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The last logins can't be saved");
        }
    }
}
