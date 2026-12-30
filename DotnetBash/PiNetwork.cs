using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>What a Pi tells another one about itself.</summary>
/// <param name="AlertsOn">Whether it sends emails about itself.</param>
public sealed record PiReport(string Name, string Version, TimeSpan Uptime, bool AlertsOn, IReadOnlyList<HealthCheck> Checks);

/// <param name="Address">Its name or address, with a port if it isn't the usual one.</param>
/// <param name="Name">What it called itself when it was added.</param>
public sealed record OtherPi(string Id, string Name, string Address);

/// <param name="Report">What it said, or null if it didn't answer.</param>
/// <param name="Problem">Why there is no report, or null.</param>
public sealed record OtherPiStatus(OtherPi Pi, PiReport? Report, string? Problem);

/// <param name="Shared">Whether others with the code can see this machine.</param>
public sealed record PiOverview(IReadOnlyList<OtherPiStatus> Others, bool Shared);

/// <summary>
/// Lets Pis that run the web app see each other's health. A Pi shows itself to whoever has its code. Nobody can change
/// anything with it.
/// </summary>
/// <remarks>
/// The code itself never travels. Whoever asks proves that they have it, and the answer is signed with it. That holds
/// although the web app's certificates are made by the Pis themselves, so that nobody vouches for them.
/// </remarks>
public sealed partial class PiNetwork(ICommandRunner runner)
{
    /// <summary>Where the web app answers.</summary>
    public const string Path = "/pi-status";
    public const string NonceHeader = "X-Pi-Nonce";
    public const string ProofHeader = "X-Pi-Proof";

    private const string Folder = "/etc/dotnet-linux-utils/pis";
    private const string OthersPath = $"{Folder}/others.json";
    // The web app may read it: it answers the others, and knows how this machine is doing anyway.
    private const string CodePath = $"{Folder}/code";
    private const int MaxReport = 256 * 1024;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    /// <param name="Code">The other Pi's code.</param>
    private sealed record Stored(OtherPi Pi, string Code);

    /// <summary>Asks all other Pis how they are. Needs to run as root, like everything here that isn't static.</summary>
    public async Task<PiOverview> GetAsync(CancellationToken cancellationToken = default) =>
        new(await GetOthersAsync(cancellationToken), File.Exists(CodePath));

    public async Task<IReadOnlyList<OtherPiStatus>> GetOthersAsync(CancellationToken cancellationToken = default) =>
        await Task.WhenAll(ReadOthers().Select(async other =>
        {
            try
            {
                return new OtherPiStatus(other.Pi, await AskAsync(other.Pi.Address, other.Code, cancellationToken), null);
            }
            catch (InvalidOperationException ex)
            {
                return new OtherPiStatus(other.Pi, null, ex.Message);
            }
        }));

    /// <summary>Adds a Pi after trying it. Returns its name.</summary>
    public async Task<string> AddAsync(string address, string code, CancellationToken cancellationToken = default)
    {
        address = address.Trim();
        if (address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            address = address["https://".Length..];
        address = address.Split('/')[0];
        if (address.EndsWith($":{WebDevKitManager.HttpsPort}"))
            address = address[..address.LastIndexOf(':')];
        if (!AddressText().IsMatch(address))
            throw new ArgumentException("Enter its name or address, such as 10.0.0.20.");
        code = Spaces().Replace(code, "");
        if (!CodeText().IsMatch(code))
            throw new ArgumentException("That isn't a Pi's code. It is on the All my Pis page of the other Pi.");
        if (File.Exists(CodePath) && File.ReadAllText(CodePath) == code)
            throw new ArgumentException("That is this machine's own code. Enter the one of the other Pi.");
        var others = ReadOthers();
        if (others.Any(o => o.Pi.Address.Equals(address, StringComparison.OrdinalIgnoreCase) || o.Code == code))
            throw new ArgumentException("That Pi is here already.");
        if (others.Count >= 30)
            throw new ArgumentException("At most 30 Pis are possible.");

        var report = await AskAsync(address, code, cancellationToken);
        Write([.. others, new Stored(new OtherPi(Guid.NewGuid().ToString("N")[..12], report.Name, address), code)]);
        return report.Name;
    }

    public void Remove(string id)
    {
        var others = ReadOthers();
        if (others.All(o => o.Pi.Id != id))
            throw new ArgumentException("There is no such Pi.");
        Write([.. others.Where(o => o.Pi.Id != id)]);
    }

    /// <summary>Returns the code with which others can see this machine, and makes one if there is none.</summary>
    /// <param name="renew">Whether to make a new one, so that nobody can use the old one any more.</param>
    public async Task<string> ShareAsync(bool renew, CancellationToken cancellationToken = default)
    {
        if (!renew && File.Exists(CodePath))
            return File.ReadAllText(CodePath);
        MakeFolder();
        string code = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789", 40);
        RootFile.Write(CodePath, code);
        (await runner.RunAsync("chgrp", ["webdevkit", CodePath], cancellationToken: cancellationToken)).EnsureSuccess("Sharing the code with the web app");
        (await runner.RunAsync("chmod", ["640", CodePath], cancellationToken: cancellationToken)).EnsureSuccess("Sharing the code with the web app");
        return code;
    }

    /// <summary>Stops showing this machine to others.</summary>
    public void Unshare() => File.Delete(CodePath);

    /// <summary>For the web app: answers another Pi. Returns null if it doesn't have this machine's code.</summary>
    /// <param name="nonce">What it sent as <see cref="NonceHeader"/>, different each time.</param>
    /// <param name="proof">What it sent as <see cref="ProofHeader"/>.</param>
    public static async Task<(string Body, string Proof)?> AnswerAsync(string? nonce, string? proof, Func<Task<PiReport>> report)
    {
        if (nonce is null or { Length: < 16 or > 100 } || proof is null || !File.Exists(CodePath))
            return null;
        string code = await File.ReadAllTextAsync(CodePath);
        if (!Matches(proof, Sign(code, "ask", nonce, "")))
            return null;
        string body = JsonSerializer.Serialize(await report());
        return (body, Sign(code, "answer", nonce, body));
    }

    private static async Task<PiReport> AskAsync(string address, string code, CancellationToken cancellationToken)
    {
        string nonce = RandomNumberGenerator.GetHexString(32);
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false,
            // Nothing secret is sent, and the answer proves itself. See the remarks above.
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }
        };
        using var http = new HttpClient(handler) { Timeout = Timeout, MaxResponseContentBufferSize = MaxReport };
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://{address}{(address.Contains(':') ? "" : $":{WebDevKitManager.HttpsPort}")}{Path}");
        request.Headers.Add(NonceHeader, nonce);
        request.Headers.Add(ProofHeader, Sign(code, "ask", nonce, ""));
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidOperationException(response.StatusCode == HttpStatusCode.Forbidden
                    ? "It doesn't accept that code. Copy the one that it shows now."
                    : "It has an older version of the web app. Update it first.");
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.Headers.TryGetValues(ProofHeader, out var proofs) || !Matches(proofs.First(), Sign(code, "answer", nonce, body)))
                throw new InvalidOperationException("Something else answered at that address.");
            return JsonSerializer.Deserialize<PiReport>(body) is { Name: not null, Checks: not null } report
                ? report with { Name = Clean(report.Name) } : throw new InvalidOperationException("Its answer makes no sense.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(ex.InnerException is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }
                ? "There is no machine with that name."
                : ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused }
                ? "It is on, but its web app isn't." : "It doesn't answer.");
        }
    }

    private static string Sign(string code, string purpose, string nonce, string body) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes($"{purpose}\n{nonce}\n{body}")));

    private static bool Matches(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string Clean(string name) => string.Concat(name.Where(c => !char.IsControl(c)).Take(60));

    private static IReadOnlyList<Stored> ReadOthers() =>
        File.Exists(OthersPath) ? JsonSerializer.Deserialize<List<Stored>>(File.ReadAllText(OthersPath)) ?? [] : [];

    private static void Write(IReadOnlyList<Stored> others)
    {
        MakeFolder();
        RootFile.Write(OthersPath, JsonSerializer.Serialize(others));
    }

    private static void MakeFolder()
    {
        RootFile.MakeFolder("/etc/dotnet-linux-utils", everybodyReads: true);
        RootFile.MakeFolder(Folder, everybodyReads: true);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}(:[0-9]{1,5})?\z")]
    private static partial Regex AddressText();

    [GeneratedRegex(@"^[A-Za-z0-9]{40}\z")]
    private static partial Regex CodeText();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
