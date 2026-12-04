// SPDX-License-Identifier: GPL-2.0-or-later
// One-time administrative enrollment, separate from remote desktop authentication.
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace TJ.RemoteAccess.Lab;

internal sealed record LabEnrollmentRequest(string Certificate, string Code, long IssuedUnix, string Signature)
{
    public override string ToString() => "Server enrollment request (redacted)";
}

internal static class LabEnrollmentWire
{
    internal const int CodeLifetimeSeconds = 1800;

    internal static string NormalizeCode(string? code)
    {
        if (code is null || code.Length > 64) throw new InvalidDataException("Enter the one-time enrollment code.");
        string value = code.Replace("-", "").Trim().ToUpperInvariant();
        if (value.Length != 32 || !value.All(Uri.IsHexDigit))
            throw new InvalidDataException("Enrollment code must contain 32 hexadecimal characters.");
        return value;
    }

    internal static string NormalizePin(string pin)
    {
        _ = LabIdDirectory.IdFromPin(pin);
        return pin.ToUpperInvariant();
    }

    internal static string HashCode(string code) =>
        Convert.ToHexString(SHA256.HashData(Convert.FromHexString(NormalizeCode(code))));

    private static byte[] Signed(string pin, string codeHash, long issued) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "TJRA-ENROLLMENT-v1", pin, codeHash,
            issued.ToString(CultureInfo.InvariantCulture)));

    internal static LabEnrollmentRequest Create(X509Certificate2 cert, string code, DateTimeOffset now)
    {
        string normalized = NormalizeCode(code);
        string pin = Convert.ToHexString(SHA256.HashData(cert.RawData));
        long issued = now.ToUnixTimeSeconds();
        using var key = cert.GetRSAPrivateKey() ?? throw new CryptographicException("Server private key required.");
        var result = new LabEnrollmentRequest(Convert.ToBase64String(cert.RawData), normalized, issued,
            Convert.ToBase64String(key.SignData(Signed(pin, HashCode(normalized), issued),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
        _ = Verify(result, now);
        return result;
    }

    internal static (string Pin, string CodeHash) Verify(LabEnrollmentRequest request, DateTimeOffset now)
    {
        if (request.Certificate is not { Length: > 0 and <= 6144 } ||
            request.Signature is not { Length: > 0 and <= 1024 } ||
            request.IssuedUnix < now.ToUnixTimeSeconds() - 120 ||
            request.IssuedUnix > now.ToUnixTimeSeconds() + 10)
            throw new InvalidDataException("Invalid or stale enrollment proof.");
        string codeHash = HashCode(request.Code);
        using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(request.Certificate));
        string pin = Convert.ToHexString(SHA256.HashData(cert.RawData));
        if (now.UtcDateTime < cert.NotBefore.ToUniversalTime() ||
            now.UtcDateTime > cert.NotAfter.ToUniversalTime() ||
            !cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e =>
                e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1")))
            throw new CryptographicException("Invalid Server enrollment certificate.");
        using var key = cert.GetRSAPublicKey();
        if (key is null || key.KeySize < 2048 ||
            !key.VerifyData(Signed(pin, codeHash, request.IssuedUnix),
                Convert.FromBase64String(request.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("Invalid enrollment proof.");
        return (pin, codeHash);
    }
}
