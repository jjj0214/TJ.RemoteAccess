// SPDX-License-Identifier: GPL-2.0-or-later
// Bounded, signed rendezvous metadata; no application traffic, no relay.
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace TJ.RemoteAccess.Lab;

internal sealed record LabP2pSignal(string Kind, string Session, string ServerId,
    string ViewerPin, string Certificate, bool Password, long IssuedUnix,
    string Sdp, string Signature, bool Interactive = false);
internal sealed record LabP2pIdentity(string Pin, string Id);

internal static class LabP2pWire
{
    internal const int MaxSdp = 16384;
    internal const int MaxBody = 65536;
    internal const int Lifetime = 90;
    internal static string NewSession() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal static string Pin(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.RawData));
    private static bool Hex(string? s, int n) => s is not null && s.Length == n &&
        s.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    // Only a direct UDP data channel is accepted. Do not permit TURN,
    // media tracks or arbitrary SDP blobs on the rendezvous endpoint.
    internal static void ValidateSdp(string sdp)
    {
        if (sdp is null || sdp.Length is < 1 or > MaxSdp ||
            sdp.Any(c => c != '\r' && c != '\n' && (c < 32 || c > 126)))
            throw new InvalidDataException("Invalid P2P SDP length or text.");
        var lines = sdp.Split('\n').Select(x => x.TrimEnd('\r')).ToArray();
        var media = lines.Where(x => x.StartsWith("m=", StringComparison.Ordinal)).ToArray();
        if (media.Length != 1 || !media[0].StartsWith("m=application ", StringComparison.Ordinal) ||
            !media[0].Contains("UDP/DTLS/SCTP", StringComparison.Ordinal) ||
            !lines.Any(x => x.StartsWith("a=fingerprint:sha-256 ", StringComparison.Ordinal)) ||
            !lines.Any(x => x.StartsWith("a=ice-ufrag:", StringComparison.Ordinal)) ||
            !lines.Any(x => x.StartsWith("a=ice-pwd:", StringComparison.Ordinal)))
            throw new InvalidDataException("Only a fingerprint-authenticated WebRTC data channel is supported.");
        var candidates = lines.Where(x => x.StartsWith("a=candidate:", StringComparison.Ordinal)).ToArray();
        if (candidates.Length is < 1 or > 64) throw new InvalidDataException("Invalid ICE candidate count.");
        foreach (string candidate in candidates)
        {
            var parts = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 8 || !parts[2].Equals("udp", StringComparison.OrdinalIgnoreCase) ||
                parts[6] != "typ" || parts[7] is not ("host" or "srflx" or "prflx") ||
                !int.TryParse(parts[5], out int port) || port is < 1 or > 65535)
                throw new InvalidDataException("Only direct UDP ICE candidates are permitted.");
            // mDNS names are disabled in the sidecar; reject other names.
            string normalized = LabIdDirectory.NormalizeAddress(parts[4]);
            if (!System.Net.IPAddress.TryParse(normalized, out var address) ||
                address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                parts[4] != normalized)
                throw new InvalidDataException("Only canonical IPv4 ICE candidates are supported.");
        }
    }

    // An unapproved external peer must not direct connectivity checks at the
    // receiving PC's private LAN. Legacy explicitly paired/LAN modes are unchanged.
    internal static bool PublicCandidate(string value)
    {
        if (!System.Net.IPAddress.TryParse(value, out var ip) ||
            ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        byte[] b = ip.GetAddressBytes();
        return b[0] is > 0 and < 224 &&
            b[0] is not (10 or 127) &&
            !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
            !(b[0] == 169 && b[1] == 254) &&
            !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
            !(b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 ||
                b[1] == 88 && b[2] == 99)) &&
            !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)) &&
            !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    internal static string RestrictInteractiveSdp(string sdp)
    {
        ValidateSdp(sdp);
        var lines = new List<string>();
        int count = 0;
        foreach (string raw in sdp.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("a=remote-candidates:", StringComparison.Ordinal))
                continue;
            if (line.StartsWith("a=candidate:", StringComparison.Ordinal))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (!PublicCandidate(fields[4])) continue;
                if (++count > 8) throw new InvalidDataException("Too many public ICE candidates.");
            }
            lines.Add(line);
        }
        if (count == 0) throw new InvalidDataException("No public IPv4 candidate; use the authorized LAN mode or another network.");
        string filtered = string.Join("\r\n", lines);
        ValidateSdp(filtered);
        return filtered;
    }

    private static byte[] Signed(LabP2pSignal x) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]
    {
        "TJRA-P2P-v1", x.Kind, x.Session, x.ServerId, x.ViewerPin, x.Certificate,
        x.Password ? "1" : "0", x.IssuedUnix.ToString(CultureInfo.InvariantCulture), x.Sdp
    }.Concat(x.Interactive ? new[] { "TJRA-INTERACTIVE-v1" } : Array.Empty<string>()).ToArray()));

    internal static LabP2pSignal Sign(X509Certificate2 cert, string kind, string session,
        string serverId, string viewerPin, bool password, string sdp, DateTimeOffset now, bool interactive = false)
    {
        var x = new LabP2pSignal(kind, session, serverId, viewerPin,
            Convert.ToBase64String(cert.RawData), password, now.ToUnixTimeSeconds(), sdp, "", interactive);
        using var key = cert.GetRSAPrivateKey() ?? throw new CryptographicException("RSA identity required.");
        x = x with { Signature = Convert.ToBase64String(key.SignData(Signed(x),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) };
        Verify(x, now);
        return x;
    }

    internal static LabP2pIdentity Verify(LabP2pSignal x, DateTimeOffset now)
    {
        if (x.Kind is not ("offer" or "answer" or "reject" or "poll" or "fetch") ||
            !Hex(x.Session,64) || !Hex(x.ServerId,32) || !Hex(x.ViewerPin,64) ||
            x.Certificate is not { Length: > 0 and <= 6144 } ||
            x.Signature is not { Length: > 0 and <= 1024 } || x.Sdp is null ||
            (x.Interactive && (x.Password || x.Kind == "poll")))
            throw new InvalidDataException("Invalid rendezvous envelope.");
        long time = now.ToUnixTimeSeconds();
        if (x.IssuedUnix < time - Lifetime || x.IssuedUnix > time + 10)
            throw new InvalidDataException("Expired rendezvous envelope.");
        if (x.Kind is "offer" or "answer")
        {
            ValidateSdp(x.Sdp);
            if (x.Interactive) _ = RestrictInteractiveSdp(x.Sdp);
        }
        else if (x.Sdp.Length != 0) throw new InvalidDataException("Unexpected SDP.");
        using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(x.Certificate));
        if (now.UtcDateTime < cert.NotBefore.ToUniversalTime() ||
            now.UtcDateTime > cert.NotAfter.ToUniversalTime())
            throw new CryptographicException("Expired rendezvous certificate.");
        string pin = Pin(cert), id = LabIdDirectory.IdFromPin(pin);
        if (x.Kind is "offer" or "fetch" ? pin != x.ViewerPin : id != x.ServerId)
            throw new CryptographicException("Rendezvous signer does not own this identity.");
        if (x.Interactive && x.Kind is "offer" or "fetch" &&
            !cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e =>
                e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.2")))
            throw new CryptographicException("Interactive Viewer client authentication EKU required.");
        if (x.Kind is "answer" or "reject" or "poll" &&
            !cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e =>
                e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1")))
            throw new CryptographicException("Server authentication EKU required.");
        using var key = cert.GetRSAPublicKey();
        if (key is null || key.KeySize < 2048 || !key.VerifyData(Signed(x),
            Convert.FromBase64String(x.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("Invalid rendezvous signature.");
        return new(pin, id);
    }
}

internal sealed class LabP2pMailbox
{
    private sealed record Entry(LabP2pSignal Offer, string ServerPin, long Expiry,
        LabP2pSignal? Answer = null, bool Delivered = false);
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly LabIdLeaseStore _leases;
    internal LabP2pMailbox(LabIdLeaseStore leases) => _leases = leases;

    private void Prune(long now)
    {
        foreach (var key in _entries.Where(x => x.Value.Expiry < now).Select(x => x.Key).ToArray())
            _entries.Remove(key);
    }

    internal void Offer(LabP2pSignal offer, DateTimeOffset now)
    {
        if (offer.Kind != "offer") throw new InvalidDataException("Offer required.");
        LabP2pWire.Verify(offer, now);
        var lease = _leases.Resolve(offer.ServerId, now) ??
            throw new InvalidOperationException("Server offline.");
        var endpoint = LabIdDirectory.Verify(lease, now, offer.ServerId);
        if (!endpoint.ExternalP2p)
            throw new InvalidOperationException("External P2P is not enabled on this Server.");
        if (offer.Interactive && !endpoint.Interactive)
            throw new InvalidOperationException("Interactive authentication unavailable.");
        if (offer.Password && endpoint.PasswordPort == 0)
            throw new InvalidOperationException("Password access unavailable.");
        lock (_gate)
        {
            Prune(now.ToUnixTimeSeconds());
            if (_entries.ContainsKey(offer.Session))
                throw new InvalidDataException("Session already exists.");
            if (_entries.Count >= 256 || _entries.Values.Count(x =>
                x.Offer.ServerId == offer.ServerId && x.Answer is null) >= 3)
                throw new InvalidOperationException("Rendezvous capacity reached.");
            if (offer.Interactive && _entries.Values.Count(x => x.Offer.Interactive &&
                    x.Offer.ServerId == offer.ServerId && x.Offer.IssuedUnix >= now.ToUnixTimeSeconds() - 60) >= 6)
                throw new InvalidOperationException("Interactive request rate limit reached.");
            _entries.Add(offer.Session, new(offer, endpoint.Pin,
                offer.IssuedUnix + LabP2pWire.Lifetime));
        }
    }

    internal LabP2pSignal? Poll(LabP2pSignal proof, DateTimeOffset now)
    {
        if (proof.Kind != "poll") throw new InvalidDataException("Poll proof required.");
        var signer = LabP2pWire.Verify(proof, now);
        var lease = _leases.Resolve(proof.ServerId, now);
        if (lease is null || !lease.ExternalP2p || LabIdDirectory.Verify(lease, now).Pin != signer.Pin)
            return null;
        lock (_gate)
        {
            Prune(now.ToUnixTimeSeconds());
            var pair = _entries.FirstOrDefault(x => x.Value.Offer.ServerId == proof.ServerId &&
                x.Value.ServerPin == signer.Pin && !x.Value.Delivered && x.Value.Answer is null &&
                (!x.Value.Offer.Interactive || lease.Interactive));
            if (pair.Key is null) return null;
            _entries[pair.Key] = pair.Value with { Delivered = true };
            return pair.Value.Offer;
        }
    }

    internal void Answer(LabP2pSignal answer, DateTimeOffset now)
    {
        if (answer.Kind is not ("answer" or "reject")) throw new InvalidDataException("Answer required.");
        var signer = LabP2pWire.Verify(answer, now);
        var lease = _leases.Resolve(answer.ServerId, now);
        if (lease is null || !lease.ExternalP2p || (answer.Interactive && !lease.Interactive) ||
            LabIdDirectory.Verify(lease, now).Pin != signer.Pin)
            throw new InvalidOperationException("External P2P is offline.");
        lock (_gate)
        {
            Prune(now.ToUnixTimeSeconds());
            if (!_entries.TryGetValue(answer.Session, out var item) || !item.Delivered ||
                item.Answer is not null || item.ServerPin != signer.Pin ||
                item.Offer.ServerId != answer.ServerId || item.Offer.ViewerPin != answer.ViewerPin ||
                item.Offer.Password != answer.Password || item.Offer.Interactive != answer.Interactive)
                throw new InvalidDataException("Unsolicited or conflicting answer.");
            _entries[answer.Session] = item with { Answer = answer };
        }
    }

    internal LabP2pSignal? Fetch(LabP2pSignal proof, DateTimeOffset now)
    {
        if (proof.Kind != "fetch") throw new InvalidDataException("Fetch proof required.");
        var signer = LabP2pWire.Verify(proof, now);
        var lease = _leases.Resolve(proof.ServerId, now);
        if (lease is null || !lease.ExternalP2p)
            throw new InvalidOperationException("External P2P is offline.");
        string currentPin = LabIdDirectory.Verify(lease, now).Pin;
        lock (_gate)
        {
            Prune(now.ToUnixTimeSeconds());
            if (!_entries.TryGetValue(proof.Session, out var item) ||
                currentPin != item.ServerPin ||
                signer.Pin != item.Offer.ViewerPin || proof.ServerId != item.Offer.ServerId ||
                proof.Password != item.Offer.Password || proof.Interactive != item.Offer.Interactive)
                throw new InvalidDataException("Unknown session or viewer.");
            return item.Answer;
        }
    }
}
