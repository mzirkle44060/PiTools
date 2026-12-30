using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DotnetBash;

/// <summary>The certificate that lets a web app on this machine use HTTPS.</summary>
/// <remarks>
/// It vouches only for itself. Trusting it on a PC therefore can't be abused to imitate any other site, unlike
/// trusting an authority that signs certificates.
/// </remarks>
public static class WebCertificate
{
    public const string FileName = "https.crt";

    private const string KeyFileName = "https.key";
    private const int Days = 825;

    /// <summary>Loads the certificate from a folder, or makes one if there is none or it is about to expire.</summary>
    [SupportedOSPlatform("linux")]
    public static X509Certificate2 LoadOrCreate(string folder)
    {
        string path = Path.Combine(folder, FileName), keyPath = Path.Combine(folder, KeyFileName);
        if (File.Exists(path) && File.Exists(keyPath))
        {
            var existing = X509Certificate2.CreateFromPemFile(path, keyPath);
            if (existing.NotAfter > DateTime.Now.AddDays(30))
                return existing;
            existing.Dispose();
        }

        var made = Create();
        // The key first, readable only by this user, so that there is never a certificate without one.
        File.Delete(keyPath);
        using (var key = new FileStream(keyPath, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        }))
        using (var writer = new StreamWriter(key))
            writer.Write(made.PrivateKey);
        File.WriteAllText(path, made.Certificate);
        return X509Certificate2.CreateFromPem(made.Certificate, made.PrivateKey);
    }

    private static PemPair Create()
    {
        string name = Environment.MachineName.ToLowerInvariant();
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(name);

        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        names.AddDnsName(name + ".local");
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        foreach (var address in LocalAddresses())
            names.AddIpAddress(address);
        request.CertificateExtensions.Add(names.Build());

        // Backdated by a day, because a Pi's clock can be behind until it has been online.
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(Days - 1));
        return new PemPair(certificate.ExportCertificatePem() + "\n", key.ExportPkcs8PrivateKeyPem() + "\n");
    }

    /// <summary>This machine's IPv4 addresses on its networks.</summary>
    public static IReadOnlyList<IPAddress> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .ToList();
}
