using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meloberry.Application.Kernel;
using Meloberry.Application.LanSync;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.LanSync;

public sealed class SelfSignedTlsCertificateStore(
    MeloberryStorageOptions storageOptions,
    IKernelDiagnostics? diagnostics = null) : ILanSyncCertificateProvider, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private X509Certificate2? _certificate;
    private string? _fingerprintSha256;
    private bool _disposed;

    private string CertPath => Path.Combine(storageOptions.AppDataDirectory, "lan_sync", "cert.pfx");

    public async Task<X509Certificate2> GetOrCreateCertificateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_certificate is not null)
            return _certificate;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_certificate is not null)
                return _certificate;

            var loaded = await TryLoadExistingAsync(cancellationToken);
            if (loaded is not null)
            {
                _certificate = loaded;
                _fingerprintSha256 = ComputeFingerprint(loaded);
                return loaded;
            }

            var created = CreateAndExportSelfSignedPfx();
            await AtomicFileWriter.WriteBytesAsync(
                CertPath,
                created,
                restrictToCurrentUserOnUnix: true,
                cancellationToken: cancellationToken,
                diagnostics: diagnostics);

            var cert = LoadPkcs12(created);
            _certificate = cert;
            _fingerprintSha256 = ComputeFingerprint(cert);
            return cert;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> GetFingerprintSha256Async(CancellationToken cancellationToken = default)
    {
        if (_fingerprintSha256 is not null)
            return _fingerprintSha256;

        var cert = await GetOrCreateCertificateAsync(cancellationToken);
        return _fingerprintSha256 ?? ComputeFingerprint(cert);
    }

    private async Task<X509Certificate2?> TryLoadExistingAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(CertPath))
            return null;

        try
        {
            var bytes = await File.ReadAllBytesAsync(CertPath, cancellationToken);
            var cert = LoadPkcs12(bytes);
            if (!cert.HasPrivateKey || cert.NotAfter.ToUniversalTime() <= DateTime.UtcNow.AddDays(1))
            {
                cert.Dispose();
                return null;
            }

            return cert;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                nameof(SelfSignedTlsCertificateStore),
                $"Existing LAN Sync certificate at '{CertPath}' could not be loaded and will be regenerated.",
                ex);
            return null;
        }
    }

    private static byte[] CreateAndExportSelfSignedPfx()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            "CN=Meloberry Studio LAN",
            ecdsa,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: false,
            hasPathLengthConstraint: false,
            pathLengthConstraint: 0,
            critical: true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")],
            critical: true));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("meloberry.local");
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        foreach (var ip in NetworkAddressHelper.GetLocalLanIpv4Addresses())
        {
            san.AddIpAddress(ip);
        }
        req.CertificateExtensions.Add(san.Build());

        var now = DateTimeOffset.UtcNow;
        using var selfSigned = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return selfSigned.Export(X509ContentType.Pfx);
    }

    private static X509Certificate2 LoadPkcs12(byte[] pfxBytes)
    {
        var flags = OperatingSystem.IsWindows()
            ? X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet
            : X509KeyStorageFlags.Exportable;
        return X509CertificateLoader.LoadPkcs12(pfxBytes, password: null, flags);
    }

    private static string ComputeFingerprint(X509Certificate2 cert) =>
        Convert.ToHexStringLower(cert.GetCertHash(HashAlgorithmName.SHA256));

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _certificate?.Dispose();
        _certificate = null;
        _gate.Dispose();
    }
}
