using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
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
    internal static ReadOnlySpan<byte> DpapiMagicHeader => "MBYDPAPI"u8;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private X509Certificate2? _certificate;
    private string? _fingerprintSha256;
    private string? _windowsCngKeyUniqueName;
    private string? _windowsCngProviderName;
    private bool _disposed;

    internal string? ActiveWindowsCngKeyUniqueName => _windowsCngKeyUniqueName;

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
                _certificate = loaded.Certificate;
                _windowsCngKeyUniqueName = loaded.CngKeyUniqueName;
                _windowsCngProviderName = loaded.CngProviderName;
                _fingerprintSha256 = ComputeFingerprint(loaded.Certificate);
                return loaded.Certificate;
            }

            var created = CreateAndExportSelfSignedPfx();
            try
            {
                var toStore = ProtectStorageBytes(created);
                await AtomicFileWriter.WriteBytesAsync(
                    CertPath,
                    toStore,
                    restrictToCurrentUserOnUnix: true,
                    cancellationToken: cancellationToken,
                    diagnostics: diagnostics);

                var certLoaded = LoadPkcs12(created);
                _certificate = certLoaded.Certificate;
                _windowsCngKeyUniqueName = certLoaded.CngKeyUniqueName;
                _windowsCngProviderName = certLoaded.CngProviderName;
                _fingerprintSha256 = ComputeFingerprint(certLoaded.Certificate);
                return certLoaded.Certificate;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(created);
            }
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

    private sealed record LoadedCertHandle(
        X509Certificate2 Certificate,
        string? CngKeyUniqueName,
        string? CngProviderName);

    private async Task<LoadedCertHandle?> TryLoadExistingAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(CertPath))
            return null;

        byte[]? unprotected = null;
        try
        {
            var storedBytes = await File.ReadAllBytesAsync(CertPath, cancellationToken);
            unprotected = UnprotectStorageBytes(storedBytes);
            var loaded = LoadPkcs12(unprotected);
            if (!loaded.Certificate.HasPrivateKey || loaded.Certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow.AddDays(1))
            {
                loaded.Certificate.Dispose();
                DeleteWindowsCngKey(loaded.CngKeyUniqueName, loaded.CngProviderName);
                return null;
            }

            return loaded;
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
        finally
        {
            if (unprotected is not null)
                CryptographicOperations.ZeroMemory(unprotected);
        }
    }

    private static byte[] ProtectStorageBytes(byte[] pfxBytes)
    {
        if (!OperatingSystem.IsWindows())
            return pfxBytes;

        var encrypted = WindowsDpapiProtector.Protect(pfxBytes);
        var wrapped = new byte[DpapiMagicHeader.Length + encrypted.Length];
        DpapiMagicHeader.CopyTo(wrapped);
        Buffer.BlockCopy(encrypted, 0, wrapped, DpapiMagicHeader.Length, encrypted.Length);
        return wrapped;
    }

    private static byte[] UnprotectStorageBytes(byte[] storedBytes)
    {
        if (!OperatingSystem.IsWindows())
            return storedBytes;

        if (storedBytes.Length <= DpapiMagicHeader.Length ||
            !storedBytes.AsSpan(0, DpapiMagicHeader.Length).SequenceEqual(DpapiMagicHeader))
        {
            throw new CryptographicException("Stored LAN Sync certificate is missing the DPAPI protection header.");
        }

        var cipherBytes = storedBytes.AsSpan(DpapiMagicHeader.Length).ToArray();
        return WindowsDpapiProtector.Unprotect(cipherBytes);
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

    private static LoadedCertHandle LoadPkcs12(byte[] pfxBytes)
    {
        var flags = OperatingSystem.IsWindows()
            ? X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet
            : X509KeyStorageFlags.Exportable;
        var cert = X509CertificateLoader.LoadPkcs12(pfxBytes, password: null, flags);

        string? cngUniqueName = null;
        string? cngProviderName = null;
        if (OperatingSystem.IsWindows())
        {
            (cngUniqueName, cngProviderName) = TryReadWindowsCngKeyIdentity(cert);
        }

        return new LoadedCertHandle(cert, cngUniqueName, cngProviderName);
    }

    [SupportedOSPlatform("windows")]
    private static (string? UniqueName, string? ProviderName) TryReadWindowsCngKeyIdentity(X509Certificate2 cert)
    {
        try
        {
            using var ecdsa = cert.GetECDsaPrivateKey();
            if (ecdsa is ECDsaCng cng)
            {
                return (cng.Key.UniqueName, cng.Key.Provider?.Provider);
            }
        }
        catch
        {
            // Ignore non-CNG key handles.
        }

        return (null, null);
    }

    private static void DeleteWindowsCngKey(string? uniqueName, string? providerName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(uniqueName))
            return;

        DeleteWindowsCngKeyCore(uniqueName, providerName);
    }

    [SupportedOSPlatform("windows")]
    private static void DeleteWindowsCngKeyCore(string uniqueName, string? providerName)
    {
        try
        {
            var provider = string.IsNullOrWhiteSpace(providerName)
                ? CngProvider.MicrosoftSoftwareKeyStorageProvider
                : new CngProvider(providerName);

            if (CngKey.Exists(uniqueName, provider))
            {
                using var key = CngKey.Open(uniqueName, provider);
                key.Delete();
            }
        }
        catch
        {
            // Best-effort cleanup of transient Windows CNG key container.
        }
    }

    private static string ComputeFingerprint(X509Certificate2 cert) =>
        Convert.ToHexStringLower(cert.GetCertHash(HashAlgorithmName.SHA256));

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        var cngUniqueName = _windowsCngKeyUniqueName;
        var cngProviderName = _windowsCngProviderName;
        _windowsCngKeyUniqueName = null;
        _windowsCngProviderName = null;

        _certificate?.Dispose();
        _certificate = null;

        DeleteWindowsCngKey(cngUniqueName, cngProviderName);
        _gate.Dispose();
    }

    [SupportedOSPlatform("windows")]
    private static class WindowsDpapiProtector
    {
        private const int CryptProtectUiForbidden = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int CbData;
            public IntPtr PbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string? szDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static byte[] Protect(byte[] plaintext)
        {
            var inputBlob = new DataBlob
            {
                CbData = plaintext.Length,
                PbData = Marshal.AllocHGlobal(plaintext.Length)
            };
            var outputBlob = default(DataBlob);
            try
            {
                Marshal.Copy(plaintext, 0, inputBlob.PbData, plaintext.Length);
                if (!CryptProtectData(
                        ref inputBlob,
                        "Meloberry LAN Sync TLS Key",
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        CryptProtectUiForbidden,
                        out outputBlob))
                {
                    throw new CryptographicException(Marshal.GetLastWin32Error());
                }

                var result = new byte[outputBlob.CbData];
                Marshal.Copy(outputBlob.PbData, result, 0, outputBlob.CbData);
                return result;
            }
            finally
            {
                if (inputBlob.PbData != IntPtr.Zero)
                    Marshal.FreeHGlobal(inputBlob.PbData);
                if (outputBlob.PbData != IntPtr.Zero)
                    LocalFree(outputBlob.PbData);
            }
        }

        public static byte[] Unprotect(byte[] ciphertext)
        {
            var inputBlob = new DataBlob
            {
                CbData = ciphertext.Length,
                PbData = Marshal.AllocHGlobal(ciphertext.Length)
            };
            var outputBlob = default(DataBlob);
            try
            {
                Marshal.Copy(ciphertext, 0, inputBlob.PbData, ciphertext.Length);
                if (!CryptUnprotectData(
                        ref inputBlob,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        CryptProtectUiForbidden,
                        out outputBlob))
                {
                    throw new CryptographicException(Marshal.GetLastWin32Error());
                }

                var result = new byte[outputBlob.CbData];
                Marshal.Copy(outputBlob.PbData, result, 0, outputBlob.CbData);
                return result;
            }
            finally
            {
                if (inputBlob.PbData != IntPtr.Zero)
                    Marshal.FreeHGlobal(inputBlob.PbData);
                if (outputBlob.PbData != IntPtr.Zero)
                    LocalFree(outputBlob.PbData);
            }
        }
    }
}
