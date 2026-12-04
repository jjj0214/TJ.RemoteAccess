// SPDX-License-Identifier: GPL-2.0-or-later
// ID directory carries signed, expiring endpoint metadata only, never remote desktop traffic.
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace TJ.RemoteAccess.Lab;

internal sealed record LabIdLease(string Certificate, string Address, int Port,
    int PasswordPort, long IssuedUnix, string Signature, string Challenge = "",
    bool Offline = false, bool ExternalP2p = false, bool Interactive = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool LanInteractive = false);
internal sealed record LabIdEndpoint(string Id, string Pin, string Address, int Port,
    int PasswordPort, long ExpiresUnix, bool ExternalP2p = false, bool Interactive = false,
    bool LanInteractive = false);
internal sealed record LabIdAccessSettings(bool Enabled = false, string DirectoryUrl = "",
    string AdvertisedAddress = "", bool LanEnabled = false, bool P2pEnabled = false,
    string StunServer = "", bool LanInteractiveEnabled = false, string RoutedNetworks = "");

internal static class LabIdDirectory
{
    internal const int MaxBody = 8192;
    internal const int LeaseSeconds = 120;
    internal const int HeartbeatSeconds = 30;

    internal static string NormalizeId(string id)
    {
        if (id is null || id.Length > 64)
            throw new InvalidDataException("Invalid Server ID length.");
        string value = id.Replace("-", "").Replace(" ", "").ToUpperInvariant();
        if (value.Length != 32 || !value.All(Uri.IsHexDigit))
            throw new InvalidDataException("Enter a 32-hex-character Server ID.");
        return value;
    }

    internal static string IdFromPin(string pin)
    {
        if (pin is not { Length: 64 } || !pin.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid Server certificate fingerprint.");
        return pin[..32].ToUpperInvariant();
    }

    internal static string DisplayId(string id)
    {
        string v = NormalizeId(id);
        return string.Join("-", Enumerable.Range(0, 4).Select(i => v.Substring(i * 8, 8)));
    }

    internal static Uri DirectoryUri(string value)
    {
        if (value is null || value.Length > 512 ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? url) ||
            url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0 ||
            url.Query.Length != 0 || url.Fragment.Length != 0 ||
            url.AbsolutePath != "/")
            throw new InvalidDataException("Use an HTTPS directory origin (no path, query, or credentials).");
        return url;
    }

    internal static string NormalizeAddress(string value)
    {
        if (value is not { Length: > 0 and <= 64 } || !IPAddress.TryParse(value, out var ip))
            throw new InvalidDataException("Directory endpoints must be literal IP addresses.");
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) ||
            ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast) ||
            ip.IsIPv6Multicast || ip.IsIPv6LinkLocal ||
            (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0))
            throw new InvalidDataException("Directory endpoint must be a reachable unicast IP.");
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = ip.GetAddressBytes();
            if (bytes[0] == 0 || bytes[0] >= 224 ||
                (bytes[0] == 169 && bytes[1] == 254))
                throw new InvalidDataException("Invalid unicast directory endpoint.");
        }
        return ip.ToString();
    }

    private static byte[] SignedBytes(LabIdLease lease, string pin) =>
        Encoding.UTF8.GetBytes(string.Join("\n",
            lease.Offline ? "TJRA-ID-WITHDRAW-v1" :
                lease.Challenge.Length == 0 ? "TJRA-ID-LEASE-v1" : "TJRA-LAN-LEASE-v1", pin,
            lease.Address, lease.Port.ToString(CultureInfo.InvariantCulture),
            lease.PasswordPort.ToString(CultureInfo.InvariantCulture),
            lease.IssuedUnix.ToString(CultureInfo.InvariantCulture)) +
            (lease.Challenge.Length == 0 ? "" : "\n" + lease.Challenge) +
             (lease.ExternalP2p ? "\nTJRA-EXTERNAL-P2P-v1" : "") +
             (lease.Interactive ? "\nTJRA-INTERACTIVE-v1" : "") +
             (lease.LanInteractive ? "\nTJRA-LAN-INTERACTIVE-v1" : ""));

    internal static bool IsChallenge(string? value) =>
        value is { Length: 32 } && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static LabIdLease CreateLease(X509Certificate2 cert, string address, int port,
        int passwordPort, DateTimeOffset now, string challenge = "", bool offline = false,
        bool externalP2p = false, bool interactive = false, bool lanInteractive = false)
    {
        if (((offline || externalP2p) && challenge.Length != 0) ||
            (challenge.Length != 0 && !IsChallenge(challenge)))
            throw new InvalidDataException("Invalid LAN challenge.");
        string pin = Convert.ToHexString(SHA256.HashData(cert.RawData));
        var lease = new LabIdLease(Convert.ToBase64String(cert.RawData),
            NormalizeAddress(address), port, passwordPort, now.ToUnixTimeSeconds(), "", challenge, offline, externalP2p, interactive, lanInteractive);
        using var key = cert.GetRSAPrivateKey() ??
            throw new InvalidDataException("Server certificate requires an RSA private key.");
        lease = lease with { Signature = Convert.ToBase64String(key.SignData(
            SignedBytes(lease, pin), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) };
        Verify(lease, now, expectedChallenge: challenge);
        return lease;
    }

    internal static LabIdEndpoint Verify(LabIdLease lease, DateTimeOffset now,
        string? expectedId = null, string? expectedPin = null, string expectedChallenge = "")
    {
        if (lease.Challenge is null || lease.Challenge != expectedChallenge ||
            (lease.Challenge.Length != 0 && !IsChallenge(lease.Challenge)) ||
            ((lease.Offline || lease.ExternalP2p) && expectedChallenge.Length != 0) ||
            (lease.Interactive && !lease.ExternalP2p) ||
            (lease.LanInteractive && (lease.Challenge.Length == 0 || lease.Offline ||
                lease.ExternalP2p || lease.Interactive || lease.PasswordPort != 0)))
            throw new InvalidDataException("Unexpected or invalid LAN challenge.");
        if (lease.Certificate is not { Length: > 0 and <= 6144 } ||
            lease.Signature is not { Length: > 0 and <= 1024 } ||
            lease.Address is not { Length: > 0 and <= 64 } ||
            lease.Port is < 1 or > 65535 ||
            (lease.PasswordPort != 0 && (lease.Port == 65535 ||
                lease.PasswordPort != lease.Port + 1)))
            throw new InvalidDataException("Invalid ID lease.");
        long time = now.ToUnixTimeSeconds();
        if (lease.IssuedUnix < time - LeaseSeconds || lease.IssuedUnix > time + 10)
            throw new InvalidDataException("ID lease expired or future-dated.");
        string address = NormalizeAddress(lease.Address);
        if (address != lease.Address)
            throw new InvalidDataException("Noncanonical directory endpoint.");
        using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(lease.Certificate));
        string pin = Convert.ToHexString(SHA256.HashData(cert.RawData));
        string id = IdFromPin(pin);
        if (expectedId is not null && id != NormalizeId(expectedId) ||
            expectedPin is not null && !string.Equals(pin, expectedPin, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("Directory identity does not match the requested Server.");
        if (now.UtcDateTime < cert.NotBefore.ToUniversalTime() ||
            now.UtcDateTime > cert.NotAfter.ToUniversalTime() ||
            !cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e =>
                e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1")))
            throw new CryptographicException("Invalid Server certificate.");
        using var key = cert.GetRSAPublicKey();
        if (key is null || key.KeySize < 2048 ||
            !key.VerifyData(SignedBytes(lease, pin), Convert.FromBase64String(lease.Signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("Invalid ID lease signature.");
        return new(id, pin, address, lease.Port, lease.PasswordPort,
            lease.IssuedUnix + LeaseSeconds, lease.ExternalP2p, lease.Interactive, lease.LanInteractive);
    }
}

internal sealed class LabIdLeaseStore
{
    private readonly object _sync = new();
    private readonly Dictionary<string, (LabIdLease Lease, LabIdEndpoint Endpoint)> _leases = new();
    private readonly int _limit;
    private readonly Func<string, bool> _allowPin;

    internal LabIdLeaseStore(int limit = 10000, Func<string, bool>? allowPin = null)
    {
        _limit = limit > 0 ? limit : throw new ArgumentOutOfRangeException(nameof(limit));
        _allowPin = allowPin ?? (_ => true);
    }

    internal LabIdEndpoint Register(LabIdLease lease, DateTimeOffset now)
    {
        var endpoint = LabIdDirectory.Verify(lease, now);
        if (!_allowPin(endpoint.Pin))
            throw new UnauthorizedAccessException("Server certificate is not enrolled in this directory.");
        lock (_sync)
        {
            foreach (string id in _leases.Where(x => x.Value.Endpoint.ExpiresUnix <
                now.ToUnixTimeSeconds()).Select(x => x.Key).ToArray())
                _leases.Remove(id);
            if (_leases.TryGetValue(endpoint.Id, out var previous))
            {
                if (previous.Endpoint.Pin != endpoint.Pin ||
                    lease.IssuedUnix < previous.Lease.IssuedUnix ||
                    (lease.IssuedUnix == previous.Lease.IssuedUnix &&
                        (!lease.Offline || previous.Lease.Offline)))
                    throw new InvalidDataException("Stale or conflicting registration.");
                // A withdrawal is tied to exactly the active signed lease. It cannot
                // invalidate a newer registration from another process/restart.
                if (lease.Offline && (lease.IssuedUnix != previous.Lease.IssuedUnix ||
                    lease.Address != previous.Lease.Address ||
                    lease.Port != previous.Lease.Port ||
                    lease.PasswordPort != previous.Lease.PasswordPort ||
                     lease.ExternalP2p != previous.Lease.ExternalP2p ||
                     lease.Interactive != previous.Lease.Interactive))
                    throw new InvalidDataException("Withdrawal does not match the current registration.");
            }
            else if (_leases.Count >= _limit)
                throw new InvalidOperationException("Directory capacity reached.");
            _leases[endpoint.Id] = (lease, endpoint);
            return endpoint;
        }
    }

    internal LabIdLease? Resolve(string id, DateTimeOffset now)
    {
        id = LabIdDirectory.NormalizeId(id);
        lock (_sync)
        {
            if (!_leases.TryGetValue(id, out var item)) return null;
            if (item.Endpoint.ExpiresUnix < now.ToUnixTimeSeconds() || !_allowPin(item.Endpoint.Pin))
            {
                _leases.Remove(id);
                return null;
            }
            return item.Lease.Offline ? null : item.Lease;
        }
    }
}

internal sealed class LabIdDirectoryClient : IDisposable
{
    private readonly Uri _origin;
    private readonly HttpClient _http;

    internal LabIdDirectoryClient(string origin, HttpMessageHandler? testHandler = null)
    {
        _origin = LabIdDirectory.DirectoryUri(origin);
        _http = new HttpClient(testHandler ?? new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false
        }) { Timeout = TimeSpan.FromSeconds(10),
             MaxResponseContentBufferSize = LabIdDirectory.MaxBody };
    }

    internal async Task<bool> CheckHealthAsync(CancellationToken stop)
    {
        using var response = await _http.GetAsync(new Uri(_origin, "/health"), stop).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop).ConfigureAwait(false));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
            status.GetString() != "ready" ||
            !root.TryGetProperty("relay", out var relay) || relay.ValueKind != JsonValueKind.False)
            throw new InvalidDataException("Directory did not report ready/direct-only health.");
        return root.TryGetProperty("enrollment", out var enrollment) && enrollment.ValueKind == JsonValueKind.True;
    }

    internal async Task<string> ObservedAddressAsync(CancellationToken stop)
    {
        using var response = await _http.GetAsync(new Uri(_origin, "/v1/address"), stop)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return LabIdDirectory.NormalizeAddress(
            (await response.Content.ReadAsStringAsync(stop).ConfigureAwait(false)).Trim());
    }

    internal async Task EnrollAsync(X509Certificate2 cert, string code, CancellationToken stop)
    {
        var proof = LabEnrollmentWire.Create(cert, code, DateTimeOffset.UtcNow);
        using var response = await _http.PostAsJsonAsync(new Uri(_origin, "/v1/enrollment"), proof, stop)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException("Enrollment code is invalid, expired or already used.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("This Directory does not have managed enrollment enabled.");
        if ((int)response.StatusCode == 429)
            throw new InvalidOperationException("Enrollment request limit reached. Try again later.");
        if (response.StatusCode != HttpStatusCode.NoContent)
            throw new IOException("Enrollment failed: HTTP " + (int)response.StatusCode + ".");
    }

    internal async Task RegisterAsync(LabIdLease lease, CancellationToken stop)
    {
        using var response = await _http.PostAsJsonAsync(new Uri(_origin, "/v1/leases"), lease, stop)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    internal async Task<LabIdEndpoint> ResolveAsync(string id, string? expectedPin, CancellationToken stop) =>
        await ResolveRegisteredAsync(id, expectedPin, stop).ConfigureAwait(false)
            ?? throw new IOException("Server ID is offline or not registered.");

    // Only an authoritative 404 is absence. TLS/network/parse/signature
    // errors must not be converted to an offline indication.
    internal async Task<LabIdEndpoint?> ResolveRegisteredAsync(string id, string? expectedPin, CancellationToken stop)
    {
        string normalized = LabIdDirectory.NormalizeId(id);
        using var response = await _http.GetAsync(new Uri(_origin, "/v1/leases/" + normalized), stop)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var lease = await response.Content.ReadFromJsonAsync<LabIdLease>(cancellationToken: stop)
            .ConfigureAwait(false) ?? throw new InvalidDataException("Empty ID directory response.");
        var endpoint = LabIdDirectory.Verify(lease, DateTimeOffset.UtcNow, normalized, expectedPin);
        if (lease.Offline) return null;
        return endpoint;
    }

    internal async Task PublishAsync(X509Certificate2 cert, string address, int port,
        int passwordPort, Action<string> status, CancellationToken stop, bool externalP2p = false,
        bool interactive = false)
    {
        string? previousStatus = null;
        void Report(string message)
        {
            if (previousStatus == message) return;
            previousStatus = message;
            status(message);
        }
        LabIdLease? withdrawal = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                string candidate = string.IsNullOrWhiteSpace(address) ?
                    await ObservedAddressAsync(stop).ConfigureAwait(false) : address;
                var now = DateTimeOffset.UtcNow;
                var lease = LabIdDirectory.CreateLease(cert, candidate, port, passwordPort, now,
                    externalP2p: externalP2p, interactive: interactive);
                // Pre-sign while the private key is available. If the registration
                // request succeeds but the response is lost, this can still revoke it.
                withdrawal = LabIdDirectory.CreateLease(cert, candidate, port, passwordPort,
                    now, offline: true, externalP2p: externalP2p, interactive: interactive);
                await RegisterAsync(lease, stop).ConfigureAwait(false);
                Report(externalP2p ? "ID directory registered (external P2P available; no relay)." :
                    "ID directory registered (direct TCP/TLS only).");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or HttpRequestException or
                InvalidDataException or CryptographicException or OperationCanceledException or ArgumentException)
            {
                Report(ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden }
                    ? "ID registration denied: Server not enrolled. Open Server ID and use Enroll server."
                    : "ID directory unavailable; direct IP remains available. " + ex.GetType().Name);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(LabIdDirectory.HeartbeatSeconds), stop)
                .ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
        }
        // Best effort, with an independent bounded timeout. Expiry remains
        // the fail-safe if the directory cannot be reached during shutdown.
        if (withdrawal is not null)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await RegisterAsync(withdrawal, deadline.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or
                OperationCanceledException or ObjectDisposedException) { }
        }
    }

    public void Dispose() => _http.Dispose();
}

// One explicit Binding check against the operator-selected IPv4 STUN server.
// A valid reply proves STUN access, not peer-to-peer NAT traversal.
internal static class LabStunBindingProbe
{
    private const uint Cookie = 0x2112A442;

    internal static byte[] CreateRequest()
    {
        byte[] request = new byte[20];
        request[1] = 1; // Binding Request
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(4, 4), Cookie);
        RandomNumberGenerator.Fill(request.AsSpan(8, 12));
        return request;
    }

    internal static bool IsValidReply(ReadOnlySpan<byte> reply, ReadOnlySpan<byte> request)
    {
        if (request.Length != 20 || reply.Length < 20 || reply.Length > 2048 ||
            reply[0] != 1 || reply[1] != 1 ||
            !reply.Slice(4, 16).SequenceEqual(request.Slice(4, 16)))
            return false;
        int body = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(reply.Slice(2, 2));
        if (body != reply.Length - 20 || body % 4 != 0) return false;
        bool mapped = false;
        for (int i = 20; i < reply.Length;)
        {
            if (reply.Length - i < 4) return false;
            int kind = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(reply.Slice(i, 2));
            int size = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(reply.Slice(i + 2, 2));
            int padded = (size + 3) & ~3;
            i += 4;
            if (padded > reply.Length - i) return false;
            if (kind == 0x0020 && size == 8 && reply[i] == 0 && reply[i + 1] == 1)
            {
                int port = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(reply.Slice(i + 2, 2)) ^ (int)(Cookie >> 16);
                uint ip = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(reply.Slice(i + 4, 4)) ^ Cookie;
                if (port != 0 && ip != 0) mapped = true;
            }
            i += padded;
        }
        return mapped;
    }

    internal static async Task CheckAsync(string host, int port, CancellationToken stop)
    {
        if (port is < 1 or > 65535) throw new InvalidDataException("Invalid STUN port.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = deadline.Token;
        var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
        var address = addresses.FirstOrDefault() ?? throw new IOException("No IPv4 STUN address.");
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Connect(address, port);
        byte[] request = CreateRequest();
        await udp.SendAsync(request.AsMemory(), ct).ConfigureAwait(false);
        var response = await udp.ReceiveAsync(ct).ConfigureAwait(false);
        if (!IsValidReply(response.Buffer, request))
            throw new InvalidDataException("Invalid STUN Binding reply.");
    }
}
