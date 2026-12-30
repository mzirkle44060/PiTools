using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DotnetBash;

/// <summary>Certificates in PEM text form.</summary>
public sealed record PemPair(string Certificate, string PrivateKey);

/// <summary>
/// Makes the certificates that let devices recognize this machine's Wi-Fi before they send it a password.
/// </summary>
public static class RouterCertificates
{
    // Apple devices refuse server certificates that last longer.
    private const int ServerDays = 825;

    /// <summary>Makes the authority that devices are told to trust. Keep its key private and safe.</summary>
    public static PemPair CreateAuthority(string name)
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest(CommonName($"{name} Authority"), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

        // Backdated by a day, because a Pi's clock can be behind until it has been online.
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        return new PemPair(certificate.ExportCertificatePem() + "\n", key.ExportPkcs8PrivateKeyPem() + "\n");
    }

    /// <summary>Makes the certificate that FreeRADIUS shows to devices.</summary>
    /// <param name="hostName">The name devices see, and can be told to check.</param>
    public static PemPair CreateServer(PemPair authority, string hostName)
    {
        using var issuer = X509Certificate2.CreateFromPem(authority.Certificate, authority.PrivateKey);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(CommonName(hostName), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false)); // Server authentication, which Windows insists on.
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(hostName);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));

        using var certificate = request.Create(issuer, DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(ServerDays - 1), RandomNumberGenerator.GetBytes(16));
        return new PemPair(certificate.ExportCertificatePem() + "\n", key.ExportPkcs8PrivateKeyPem() + "\n");
    }

    public static DateTimeOffset Expiry(string certificatePem)
    {
        using var certificate = X509Certificate2.CreateFromPem(certificatePem);
        return certificate.NotAfter;
    }

    private static X500DistinguishedName CommonName(string name)
    {
        var builder = new X500DistinguishedNameBuilder();
        builder.AddCommonName(name);
        return builder.Build();
    }
}
