using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DotnetBash;

[JsonConverter(typeof(JsonStringEnumConverter<BackupPlace>))]
public enum BackupPlace { Drive, Pi, Share, OneDrive, GoogleDrive, B2, S3 }

/// <summary>What is backed up, when, and for how long.</summary>
/// <param name="Settings">This machine's settings, and the list of installed packages.</param>
/// <param name="Homes">Everybody's home folder.</param>
/// <param name="Databases">The databases that run on this machine.</param>
/// <param name="Folders">Other folders.</param>
/// <param name="Scheduled">Whether it happens every day by itself.</param>
/// <param name="Time">When, such as "03:00".</param>
/// <param name="Daily">For how many days the newest backup of the day is kept.</param>
/// <param name="Weekly">The same for weeks.</param>
/// <param name="Monthly">The same for months.</param>
public sealed partial record BackupPlan(
    bool Settings, bool Homes, bool Databases, IReadOnlyList<string> Folders,
    bool Scheduled, string Time, int Daily, int Weekly, int Monthly)
{
    public static readonly BackupPlan Default = new(true, true, true, [], true, "03:00", 7, 4, 6);

    // Made by the kernel, or thrown away at every start.
    private static readonly string[] Unfit = ["/proc", "/sys", "/dev", "/run", "/tmp"];

    /// <summary>Returns the plan in its tidiest form, or throws <see cref="ArgumentException"/>.</summary>
    public BackupPlan Check()
    {
        var folders = Folders.Select(f => f.Trim()).Where(f => f != "")
            .Select(f => f.Length > 1 ? f.TrimEnd('/') : f).Distinct().ToList();
        foreach (string folder in folders)
        {
            if (!folder.StartsWith('/') || folder.Any(char.IsControl) || folder.Split('/').Any(part => part is "." or ".."))
                throw new ArgumentException($"\"{folder}\" isn't a full path, such as /mnt/data/photos.");
            if (folder is "/" or "" || Unfit.Any(u => folder == u || folder.StartsWith(u + "/")))
                throw new ArgumentException($"{(folder == "" ? "/" : folder)} can't be backed up. Choose the folders inside it that matter.");
            if (!Directory.Exists(folder))
                throw new ArgumentException($"There is no folder {folder}.");
        }
        if (folders.Count > 40)
            throw new ArgumentException("At most 40 folders are possible.");
        if (!Settings && !Homes && !Databases && folders.Count == 0)
            throw new ArgumentException("Choose something to back up.");
        if (!TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Enter a time such as 03:00.");
        if (Daily is < 1 or > 365 || Weekly is < 0 or > 520 || Monthly is < 0 or > 120)
            throw new ArgumentException("Keep between 1 and 365 days, at most 520 weeks and at most 120 months.");
        return this with { Folders = folders };
    }
}

/// <param name="Id">Names it in files. Never shown.</param>
/// <param name="Folder">The folder there that holds the backups.</param>
/// <param name="Address">The name or address of the other machine or of the S3 service.</param>
/// <param name="User">Who to log in as, or the ID of the key.</param>
/// <param name="Share">The share or bucket. For a drive, where it is mounted.</param>
public sealed record BackupDestination(string Id, BackupPlace Place, string Folder, string Address, string User, string Share)
{
    [JsonIgnore]
    public string Name => Place switch
    {
        BackupPlace.Drive => $"Drive {Share}",
        BackupPlace.Pi => $"{Address} (SSH)",
        BackupPlace.Share => $@"\\{Address}\{Share}",
        BackupPlace.OneDrive => "OneDrive",
        BackupPlace.GoogleDrive => "Google Drive",
        BackupPlace.B2 => $"Backblaze B2, {Share}",
        _ => $"S3, {Share}"
    };
}

/// <summary>A destination as somebody enters it. See <see cref="BackupDestination"/>.</summary>
/// <param name="Secret">The password, the key, or what rclone printed after signing in to a cloud drive.</param>
/// <param name="ClientId">Only for Google Drive, and optional.</param>
public sealed partial record NewBackupDestination(
    BackupPlace Place, string Folder, string Address = "", string User = "", string Share = "", string Secret = "",
    string ClientId = "", string ClientSecret = "")
{
    // Keeps the secrets out of anything that prints it.
    public override string ToString() => $"{Place}";

    /// <summary>Returns the destination, or throws <see cref="ArgumentException"/>.</summary>
    /// <remarks>
    /// The values end up in settings files and in the command that starts ssh, so they are limited to characters that
    /// mean nothing special there.
    /// </remarks>
    public BackupDestination Check()
    {
        string address = Address.Trim(), user = User.Trim(), share = Share.Trim(), folder = Folder.Trim().Trim('/');
        if (Place == BackupPlace.S3)
        {
            address = address.TrimEnd('/');
            // Without encryption only if asked for, as a NAS at home may need. The backups themselves are encrypted anyway.
            if (!address.Contains("://"))
                address = "https://" + address;
            if (!Endpoint().IsMatch(address))
                throw new ArgumentException("Enter the endpoint, such as s3.us-east-1.amazonaws.com or http://10.0.0.20:9000.");
        }

        if (!FolderName().IsMatch(folder) || folder.Split('/').Any(p => p is "." or ".." || p.EndsWith(' ') || p.EndsWith('.')))
            throw new ArgumentException("The folder can have letters, digits, spaces and . _ - /, and starts with a letter or digit.");
        if (Place is BackupPlace.Pi or BackupPlace.Share && !HostName().IsMatch(address))
            throw new ArgumentException("Enter a name or address such as nas.local or 10.0.0.20.");
        if (Place is BackupPlace.Pi && !LinuxUser().IsMatch(user))
            throw new ArgumentException("Enter the user to log in as, such as pi.");
        if (Place is BackupPlace.Share && !WindowsUser().IsMatch(user))
            throw new ArgumentException("Enter the user to log in as. Not an email address: use the name of a local account.");
        if (Place is BackupPlace.B2 or BackupPlace.S3 && !Key().IsMatch(user))
            throw new ArgumentException("Enter the ID of the key.");
        if (Place is BackupPlace.Share && !ShareName().IsMatch(share))
            throw new ArgumentException("Enter the name of the share, without the machine's name or a folder.");
        if (Place is BackupPlace.B2 or BackupPlace.S3 && !Bucket().IsMatch(share))
            throw new ArgumentException("Enter the name of the bucket.");
        if (Place is not (BackupPlace.Drive or BackupPlace.Pi) && Secret.Trim() == "")
            throw new ArgumentException(Place is BackupPlace.OneDrive or BackupPlace.GoogleDrive
                ? "Paste what rclone printed after signing in." : "Enter the password or key.");
        if (Place is BackupPlace.Share or BackupPlace.B2 or BackupPlace.S3 && Secret.Any(char.IsControl))
            throw new ArgumentException("The password or key can't contain line breaks.");
        if ((ClientId.Trim() == "") != (ClientSecret.Trim() == "")
            || ClientId.Trim() != "" && !(Key().IsMatch(ClientId.Trim()) && Key().IsMatch(ClientSecret.Trim())))
            throw new ArgumentException("Enter both the client ID and the client secret, or neither.");

        bool other = Place is BackupPlace.Pi or BackupPlace.Share or BackupPlace.S3;
        bool login = Place is BackupPlace.Pi or BackupPlace.Share or BackupPlace.B2 or BackupPlace.S3;
        bool inside = Place is BackupPlace.Drive or BackupPlace.Share or BackupPlace.B2 or BackupPlace.S3;
        return new BackupDestination($"backup{Guid.NewGuid():N}"[..14], Place, folder,
            other ? address : "", login ? user : "", inside ? share : "");
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._/-]{0,199}\z")]
    private static partial Regex FolderName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}\z")]
    private static partial Regex HostName();

    [GeneratedRegex(@"^https?://[A-Za-z0-9][A-Za-z0-9.-]{0,252}(:[0-9]{1,5})?\z")]
    private static partial Regex Endpoint();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.-]{0,31}\z")]
    private static partial Regex LinuxUser();

    [GeneratedRegex(@"^[\p{L}0-9_][\p{L}0-9 ._-]{0,63}\z")]
    private static partial Regex WindowsUser();

    [GeneratedRegex(@"^[\p{L}0-9_][\p{L}0-9 ._-]{0,79}\$?\z")]
    private static partial Regex ShareName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{1,62}\z")]
    private static partial Regex Bucket();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/+=-]{0,199}\z")]
    private static partial Regex Key();
}
