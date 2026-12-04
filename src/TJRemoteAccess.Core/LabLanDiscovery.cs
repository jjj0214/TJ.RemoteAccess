// SPDX-License-Identifier: GPL-2.0-or-later
// Opt-in, same-subnet IPv4 discovery. The response is identity-bound and
// challenge-bound; remote control still uses the existing pinned TCP/TLS listener.
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace TJ.RemoteAccess.Lab;

internal static class LabLanDiscovery
{
    internal const int Port = 15546;
    private const string Marker = "TJRA-LAN-v1";
    private const string InteractiveMarker = "TJRA-LAN-INTERACTIVE-v1";
    private const int QueryLength = 11 + 1 + 32 + 1 + 32;
    internal const int MaxReplyBytes = 4096;

    internal sealed record Subnet(IPAddress Local, IPAddress Mask)
    {
        internal bool Contains(IPAddress peer)
        {
            if (Local.AddressFamily != AddressFamily.InterNetwork ||
                peer.AddressFamily != AddressFamily.InterNetwork ||
                Mask.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] a = Local.GetAddressBytes(), b = peer.GetAddressBytes(), m = Mask.GetAddressBytes();
            if (m.All(x => x == 0) || m.All(x => x == 255)) return false;
            bool hostZero = true, hostOnes = true;
            for (int i = 0; i < 4; i++)
            {
                if ((a[i] & m[i]) != (b[i] & m[i])) return false;
                hostZero &= (b[i] & ~m[i] & 255) == 0;
                hostOnes &= (b[i] & ~m[i] & 255) == (~m[i] & 255);
            }
            if (hostZero || hostOnes) return false;
            try { LabIdDirectory.NormalizeAddress(peer.ToString()); return true; }
            catch (InvalidDataException) { return false; }
        }

        internal IPAddress Broadcast
        {
            get
            {
                byte[] a = Local.GetAddressBytes(), m = Mask.GetAddressBytes();
                return new IPAddress(a.Select((x, i) => (byte)(x | ~m[i])).ToArray());
            }
        }
    }

    internal static Subnet[] GetSubnets(IPAddress? bind = null)
    {
        var result = new List<Subnet>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            foreach (var ip in nic.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily != AddressFamily.InterNetwork ||
                    ip.PrefixLength < 8 || ip.PrefixLength > 30 ||
                    (bind is not null && !bind.Equals(IPAddress.Any) && !bind.Equals(ip.Address)))
                    continue;
                var subnet = new Subnet(ip.Address, ip.IPv4Mask);
                if (subnet.Contains(ip.Address) && !result.Contains(subnet))
                    result.Add(subnet);
            }
        }
        return result.Take(16).ToArray();
    }

    // A short-lived discovery grant is bound to both actual TCP endpoints
    // and the Viewer TLS identity. It never grants desktop access.
    internal sealed class InteractiveTickets
    {
        private readonly object _gate = new();
        private readonly Dictionary<(IPAddress Local, IPAddress Peer, string Pin), long> _tickets = new();
        private const int Capacity = 128;
        private const long LifetimeMs = 15000;
        private void Prune(long now)
        {
            foreach (var key in _tickets.Where(x => x.Value <= now).Select(x => x.Key).ToArray())
                _tickets.Remove(key);
        }
        internal bool Issue(IPAddress local, IPAddress peer, string pin, long now)
        {
            if (!ValidPin(pin)) return false;
            lock (_gate)
            {
                Prune(now);
                var key = (local, peer, pin);
                if (!_tickets.ContainsKey(key) && _tickets.Count >= Capacity) return false;
                _tickets[key] = now + LifetimeMs;
                return true;
            }
        }
        internal bool HasPending(IPAddress local, IPAddress peer, long now)
        {
            lock (_gate)
            {
                Prune(now);
                return _tickets.Keys.Any(k => k.Local.Equals(local) && k.Peer.Equals(peer));
            }
        }
        internal bool Consume(IPAddress local, IPAddress peer, string pin, long now)
        {
            lock (_gate)
            {
                Prune(now);
                return _tickets.Remove((local, peer, pin));
            }
        }
    }

    private static bool ValidPin(string? value) => value is { Length: 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static byte[] CreateInteractiveQuery(string id, string nonce, string viewerPin)
    {
        if (!LabIdDirectory.IsChallenge(nonce) || !ValidPin(viewerPin))
            throw new InvalidDataException("Invalid LAN interactive discovery identity.");
        return Encoding.ASCII.GetBytes(InteractiveMarker + "\n" + LabIdDirectory.NormalizeId(id) +
            "\n" + nonce + "\n" + viewerPin);
    }

    internal static bool TryParseInteractiveQuery(byte[] bytes, string id, out string nonce, out string pin)
    {
        nonce = pin = "";
        if (bytes.Length != InteractiveMarker.Length + 1 + 32 + 1 + 32 + 1 + 64 ||
            bytes.Any(b => b > 127)) return false;
        string[] parts = Encoding.ASCII.GetString(bytes).Split('\n');
        if (parts.Length != 4 || parts[0] != InteractiveMarker || parts[1] != id ||
            !LabIdDirectory.IsChallenge(parts[2]) || !ValidPin(parts[3])) return false;
        nonce = parts[2]; pin = parts[3]; return true;
    }

    // Bind the signed discovery response to the exact Viewer identity.
    internal static string InteractiveChallenge(string nonce, string pin) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(InteractiveMarker + "\n" + nonce + "\n" + pin)))[..32];

    internal static byte[] CreateQuery(string id, string nonce)
    {
        if (!LabIdDirectory.IsChallenge(nonce)) throw new InvalidDataException("Invalid discovery nonce.");
        return Encoding.ASCII.GetBytes(Marker + "\n" + LabIdDirectory.NormalizeId(id) + "\n" + nonce);
    }

    internal static bool TryParseQuery(byte[] bytes, string id, out string nonce)
    {
        nonce = "";
        if (bytes.Length != QueryLength || bytes.Any(b => b > 127)) return false;
        string[] parts = Encoding.ASCII.GetString(bytes).Split('\n');
        if (parts.Length != 3 || parts[0] != Marker || parts[1] != id ||
            !LabIdDirectory.IsChallenge(parts[2])) return false;
        nonce = parts[2];
        return true;
    }

    internal static LabIdEndpoint ValidateReply(byte[] bytes, IPAddress source,
        string id, string? expectedPin, string nonce, DateTimeOffset now)
    {
        if (bytes.Length == 0 || bytes.Length > MaxReplyBytes)
            throw new InvalidDataException("Invalid discovery response size.");
        var lease = JsonSerializer.Deserialize<LabIdLease>(bytes) ??
            throw new InvalidDataException("Empty discovery response.");
        var endpoint = LabIdDirectory.Verify(lease, now, id, expectedPin, nonce);
        if (!source.Equals(IPAddress.Parse(endpoint.Address)))
            throw new InvalidDataException("Discovery reply source does not match signed address.");
        return endpoint;
    }

    internal static async Task RunAsync(X509Certificate2 cert, IPAddress bind,
        int certPort, int passwordPort, Action<string> status, CancellationToken stop,
        int discoveryPort = Port, Action<int>? ready = null,
        int interactivePort = 0, InteractiveTickets? tickets = null)
    {
        if (bind.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(bind))
        {
            status("LAN ID discovery requires a non-loopback IPv4 listener.");
            return;
        }
        using var socket = new UdpClient(AddressFamily.InterNetwork);
        // Closing synchronously on stop prevents old listeners surviving a restart.
        using var cancel = stop.Register(() => socket.Dispose());
        try
        {
            stop.ThrowIfCancellationRequested();
            // No port sharing: another process must never receive our queries.
            socket.Client.ExclusiveAddressUse = true;
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
            int actualPort = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
            string id = LabIdDirectory.IdFromPin(LabCertificates.Hash(cert));
            status("LAN ID discovery listening on UDP " + actualPort + " (same subnet only).");
            ready?.Invoke(actualPort);
            long lastReply = long.MinValue / 2;
            var subnets = GetSubnets(bind);
            long refreshAt = Environment.TickCount64 + 30000;
            while (!stop.IsCancellationRequested)
            {
                var packet = await socket.ReceiveAsync(stop).ConfigureAwait(false);
                bool interactive = false;
                string viewerPin = "";
                if (!TryParseQuery(packet.Buffer, id, out string nonce))
                {
                    if (interactivePort == 0 || tickets is null ||
                        !TryParseInteractiveQuery(packet.Buffer, id, out nonce, out viewerPin)) continue;
                    interactive = true;
                }
                long now = Environment.TickCount64;
                if (now >= refreshAt)
                {
                    subnets = GetSubnets(bind);
                    refreshAt = now + 30000;
                }
                var subnet = subnets.FirstOrDefault(s => s.Contains(packet.RemoteEndPoint.Address));
                if (subnet is null || now - lastReply < 200) continue;
                lastReply = now; // Global cap: no more than 5 signed replies/sec.
                try
                {
                    var lease = LabIdDirectory.CreateLease(cert, subnet.Local.ToString(),
                        interactive ? interactivePort : certPort, interactive ? 0 : passwordPort,
                        DateTimeOffset.UtcNow, interactive ? InteractiveChallenge(nonce, viewerPin) : nonce,
                        lanInteractive: interactive);
                    if (interactive && !tickets!.Issue(subnet.Local, packet.RemoteEndPoint.Address,
                        viewerPin, now)) continue;
                    byte[] reply = JsonSerializer.SerializeToUtf8Bytes(lease);
                    if (reply.Length > MaxReplyBytes) continue;
                    using var response = new UdpClient(new IPEndPoint(subnet.Local, 0));
                    await response.SendAsync(reply, packet.RemoteEndPoint, stop).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is SocketException or InvalidDataException or
                    CryptographicException or ArgumentException)
                { /* An invalid or unreachable requester never affects the TLS listener. */ }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is SocketException or NetworkInformationException or
            InvalidOperationException or CryptographicException)
        { if (!stop.IsCancellationRequested) status("LAN discovery unavailable: " + ex.GetType().Name); }
    }

    internal static Task<LabIdEndpoint?> FindAsync(string id, string? expectedPin,
        bool password, CancellationToken stop, string? interactiveViewerPin = null)
    {
        var subnets = GetSubnets();
        return FindOnTargetsAsync(id, expectedPin, password, subnets,
            subnets.Select(s => new IPEndPoint(s.Broadcast, Port)).ToArray(), stop, interactiveViewerPin);
    }

    // A separately injected unicast destination is used only by the socket
    // integration test. The product always uses its own subnet broadcasts.
    internal static async Task<LabIdEndpoint?> FindOnTargetsAsync(string id,
        string? expectedPin, bool password, Subnet[] subnets, IPEndPoint[] targets,
        CancellationToken stop, string? interactiveViewerPin = null)
    {
        id = LabIdDirectory.NormalizeId(id);
        if (subnets.Length == 0 || targets.Length == 0) return null;
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        if (interactiveViewerPin is not null && (expectedPin is null || password))
            throw new InvalidDataException("LAN interactive discovery requires a verified Server pin.");
        byte[] request = interactiveViewerPin is null ? CreateQuery(id, nonce) :
            CreateInteractiveQuery(id, nonce, interactiveViewerPin);
        string challenge = interactiveViewerPin is null ? nonce : InteractiveChallenge(nonce, interactiveViewerPin);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        socket.EnableBroadcast = true;
        try
        {
            foreach (var target in targets)
            {
                try { await socket.SendAsync(request, target,
                    deadline.Token).ConfigureAwait(false); }
                catch (SocketException) { }
            }
            int seen = 0;
            while (seen++ < 64)
            {
                var packet = await socket.ReceiveAsync(deadline.Token).ConfigureAwait(false);
                if (!subnets.Any(s => s.Contains(packet.RemoteEndPoint.Address))) continue;
                try
                {
                    var endpoint = ValidateReply(packet.Buffer, packet.RemoteEndPoint.Address,
                        id, expectedPin, challenge, DateTimeOffset.UtcNow);
                    if (endpoint.LanInteractive != (interactiveViewerPin is not null)) continue;
                    if (!password || endpoint.PasswordPort != 0) return endpoint;
                }
                catch (Exception ex) when (ex is InvalidDataException or CryptographicException or
                    FormatException or JsonException or ArgumentException) { }
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        stop.ThrowIfCancellationRequested();
        return null;
    }
}
