using System.Buffers.Text;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace DotnetBash;

/// <summary>
/// Proof that somebody logged in, which the web app can keep and show but not make. The login helper hands one out, and
/// the service helper checks it. Only root can read the key that signs them.
/// </summary>
/// <remarks>
/// Because of this, somebody who breaks into the web app still can't use the service helper, unless an admin logs in
/// while they are there.
/// </remarks>
[SupportedOSPlatform("linux")]
internal static class AdminTicket
{
    /// <summary>How long a login lasts. The web app uses the same time for its own cookie.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    // The folder is made by systemd. See StateDirectory in the helpers' service files.
    private const string KeyPath = "/var/lib/dotnet-linux-utils/ticket.key";
    private const int KeyLength = 32;

    public static string Create(string user)
    {
        string content = $"{user} {(DateTimeOffset.UtcNow + Lifetime).ToUnixTimeSeconds()}";
        return $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(content))}.{Base64Url.EncodeToString(Sign(content))}";
    }

    /// <summary>
    /// Returns whose ticket it is, or null if it is forged, damaged or expired. Everybody who logs in gets one, so this is
    /// only enough for what somebody may do as themselves.
    /// </summary>
    public static string? Check(string ticket)
    {
        string[] parts = ticket.Split('.');
        if (parts.Length != 2 || !Base64Url.IsValid(parts[0]) || !Base64Url.IsValid(parts[1]))
            return null;

        string content = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0]));
        if (!CryptographicOperations.FixedTimeEquals(Base64Url.DecodeFromChars(parts[1]), Sign(content)))
            return null;

        string[] fields = content.Split(' ');
        return DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[1])) > DateTimeOffset.UtcNow ? fields[0] : null;
    }

    /// <summary>
    /// Like <see cref="Check"/>, but also returns null if the account isn't an admin any more, which can have changed
    /// since the login.
    /// </summary>
    public static async Task<string?> CheckAdminAsync(string ticket, ICommandRunner runner) =>
        Check(ticket) is string user && await SystemLogin.IsAdminAsync(user, runner) ? user : null;

    private static byte[] Sign(string content) => HMACSHA256.HashData(LoadKey(), Encoding.UTF8.GetBytes(content));

    private static byte[] LoadKey()
    {
        if (!File.Exists(KeyPath))
        {
            // Written elsewhere first and then moved, so that two helpers starting at once end up with the same key.
            string temporary = $"{KeyPath}.{Environment.ProcessId}";
            using (var file = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.Create, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
                file.Write(RandomNumberGenerator.GetBytes(KeyLength));
            try
            {
                File.Move(temporary, KeyPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(KeyPath))
            {
                File.Delete(temporary);
            }
        }

        byte[] key = File.ReadAllBytes(KeyPath);
        return key.Length == KeyLength ? key : throw new IOException($"{KeyPath} is damaged. Delete it to make a new one.");
    }
}
