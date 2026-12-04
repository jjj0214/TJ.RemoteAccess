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

    internal sealed record Subnet(IPAddress Local, IPAddress Mask, int InterfaceIndex = 0)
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
            if (!nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
            IPInterfaceProperties properties;
            int index;
            try { properties = nic.GetIPProperties(); index = properties.GetIPv4Properties()?.Index ?? 0; }
            catch (NetworkInformationException) { continue; }
            foreach (var ip in properties.UnicastAddresses)
            {
                if (ip.Address.AddressFamily != AddressFamily.InterNetwork ||
                    ip.PrefixLength < 8 || ip.PrefixLength > 30 ||
                    (bind is not null && !bind.Equals(IPAddress.Any) && !bind.Equals(ip.Address)))
                    continue;
                var subnet = new Subnet(ip.Address, ip.IPv4Mask, index);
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
            socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
            int actualPort = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
            string id = LabIdDirectory.IdFromPin(LabCertificates.Hash(cert));
            status("LAN ID discovery listening on UDP " + actualPort + " (same subnet only).");
            ready?.Invoke(actualPort);
            long lastReply = long.MinValue / 2;
            var subnets = GetSubnets(bind);
            status("LAN IPv4 interfaces: " + DescribeSubnets(subnets));
            long refreshAt = Environment.TickCount64 + 30000;
            byte[] receive = new byte[2048];
            long lastDiagnostic = long.MinValue / 2;
            while (!stop.IsCancellationRequested)
            {
                SocketReceiveMessageFromResult received;
                try { received = await socket.Client.ReceiveMessageFromAsync(receive.AsMemory(), SocketFlags.None,
                    new IPEndPoint(IPAddress.Any, 0), stop).ConfigureAwait(false); }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.MessageSize or SocketError.ConnectionReset)
                { continue; }
                if (received.RemoteEndPoint is not IPEndPoint peer || (received.SocketFlags & SocketFlags.Truncated) != 0) continue;
                byte[] request = receive.AsSpan(0, received.ReceivedBytes).ToArray();
                bool interactive = false;
                string viewerPin = "";
                if (!TryParseQuery(request, id, out string nonce))
                {
                    if (!TryParseInteractiveQuery(request, id, out nonce, out viewerPin)) continue;
                    interactive = true;
                    if (interactivePort == 0 || tickets is null)
                    {
                        long tick = Environment.TickCount64;
                        if (tick - lastDiagnostic >= 2000) { lastDiagnostic = tick; status("LAN approval query received but local approval access is disabled/unavailable."); }
                        continue;
                    }
                }
                long now = Environment.TickCount64;
                if (now >= refreshAt)
                {
                    subnets = GetSubnets(bind);
                    refreshAt = now + 30000;
                }
                var subnet = SelectReplySubnet(subnets, peer.Address, received.PacketInformation.Address,
                    received.PacketInformation.Interface);
                if (subnet is null)
                {
                    if (now - lastDiagnostic >= 2000) { lastDiagnostic = now; status("LAN query rejected: no matching ingress IPv4 subnet."); }
                    continue;
                }
                if (now - lastReply < 200) continue;
                lastReply = now; // Global cap: no more than 5 signed replies/sec.
                try
                {
                    // Reply from the discovery listener port (rather than an
                    // arbitrary UDP source port). Verify the route's source is
                    // the ingress subnet IP before signing it.
                    using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    route.Connect(peer);
                    if (route.LocalEndPoint is not IPEndPoint source || !source.Address.Equals(subnet.Local))
                    {
                        if (now - lastDiagnostic >= 2000) { lastDiagnostic = now; status("LAN query received but OS reply route uses another IPv4 interface."); }
                        continue;
                    }
                    var lease = LabIdDirectory.CreateLease(cert, subnet.Local.ToString(),
                        interactive ? interactivePort : certPort, interactive ? 0 : passwordPort,
                        DateTimeOffset.UtcNow, interactive ? InteractiveChallenge(nonce, viewerPin) : nonce,
                        lanInteractive: interactive);
                    if (interactive && !tickets!.Issue(subnet.Local, peer.Address,
                        viewerPin, now)) continue;
                    byte[] reply = JsonSerializer.SerializeToUtf8Bytes(lease);
                    if (reply.Length > MaxReplyBytes) continue;
                    await socket.Client.SendToAsync(reply.AsMemory(), SocketFlags.None, peer, stop).ConfigureAwait(false);
                    if (now - lastDiagnostic >= 2000)
                    {
                        lastDiagnostic = now;
                        status("LAN signed " + (interactive ? "approval" : "identity") + " reply sent: " + subnet.Local + " -> " + peer.Address);
                    }
                }
                catch (Exception ex) when (ex is SocketException or InvalidDataException or
                    CryptographicException or ArgumentException)
                { if (now - lastDiagnostic >= 2000) { lastDiagnostic = now; status("LAN reply failed: " + ex.GetType().Name); } }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is SocketException or NetworkInformationException or
            InvalidOperationException or CryptographicException)
        { if (!stop.IsCancellationRequested) status("LAN discovery unavailable: " + ex.GetType().Name + " / " + ex.Message); }
    }

    internal sealed record Route(LabIdEndpoint Endpoint, IPAddress LocalAddress);

    // Cross-subnet admission is separate from same-subnet discovery. Only
    // operator-approved RFC1918 source CIDRs and private local listeners qualify.
    internal sealed record PrivateNetwork(uint Network, uint Mask)
    {
        internal bool Contains(IPAddress address) => IsPrivate(address) && (V4(address) & Mask) == Network;
    }
    private static uint V4(IPAddress ip) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
    internal static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        uint n = V4(ip);
        return (n & 0xff000000u) == 0x0a000000u ||
            (n & 0xfff00000u) == 0xac100000u || (n & 0xffff0000u) == 0xc0a80000u;
    }
    internal static PrivateNetwork[] ParseRoutedNetworks(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        if (value.Length > 512) throw new InvalidDataException("Too many routed LAN networks.");
        var parts = value.Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 16) throw new InvalidDataException("Use at most 16 explicit private CIDRs.");
        return parts.Select(s => {
            var pair = s.Split('/');
            if (pair.Length != 2 || !IPAddress.TryParse(pair[0], out var ip) || !IsPrivate(ip) ||
                ip.ToString() != pair[0] || !int.TryParse(pair[1], out int bits) || bits is < 8 or > 32)
                throw new InvalidDataException("Use explicit RFC1918 network CIDRs, e.g. 192.168.110.0/24.");
            uint mask = uint.MaxValue << (32 - bits), network = V4(ip);
            if ((network & mask) != network || !IsPrivate(new IPAddress(
                new byte[] { (byte)((network | ~mask) >> 24), (byte)((network | ~mask) >> 16),
                    (byte)((network | ~mask) >> 8), (byte)(network | ~mask) })))
                throw new InvalidDataException("CIDR must be canonical and wholly within private IPv4 space.");
            return new PrivateNetwork(network, mask);
        }).Distinct().ToArray();
    }
    internal static bool RoutedAllowed(PrivateNetwork[] allowed, IPAddress local, IPAddress peer) =>
        IsPrivate(local) && allowed.Any(n => n.Contains(peer));

    // No address scanning or directory protocol change: use only one exact
    // explicit/saved private address, or the Server's signed advertised IP.
    internal static IPAddress? RoutedTarget(string? hint, LabIdEndpoint endpoint)
    {
        if (string.IsNullOrWhiteSpace(hint))
            return IPAddress.TryParse(endpoint.Address, out var advertised) && IsPrivate(advertised) ? advertised : null;
        var ip = ParseHint(hint);
        return ip is not null && IsPrivate(ip) ? ip : null;
    }
    private const int RoutedQueryLength = 1 + 32 + 1 + 32 + 1 + 64;
    private const string RoutedMarker = "TJRA-ROUTED-v1";
    private static string RoutedChallenge(string nonce, string pin) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(RoutedMarker + "\n" + nonce + "\n" + pin)))[..32];

    // A fresh, exact identity challenge on the SAME TCP stream binds the
    // subsequent mutual TLS authentication to this preflight. It does not
    // grant desktop access. Only the allowlisted listener calls this method.
    internal static async Task<string> AcceptRoutedAsync(Stream stream, X509Certificate2 cert,
        IPAddress local, int port, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var ct = deadline.Token;
        byte[] query = new byte[RoutedMarker.Length + RoutedQueryLength];
        await stream.ReadExactlyAsync(query, ct).ConfigureAwait(false);
        var id = LabIdDirectory.IdFromPin(LabCertificates.Hash(cert));
        string[] fields = Encoding.ASCII.GetString(query).Split('\n');
        if (fields.Length != 4 || fields[0] != RoutedMarker || fields[1] != id ||
            !LabIdDirectory.IsChallenge(fields[2]) || !ValidPin(fields[3]))
            throw new InvalidDataException("Invalid routed LAN identity challenge.");
        byte[] response = JsonSerializer.SerializeToUtf8Bytes(LabIdDirectory.CreateLease(cert,
            local.ToString(), port, 0, DateTimeOffset.UtcNow, RoutedChallenge(fields[2], fields[3]),
            lanInteractive: true));
        if (response.Length > MaxReplyBytes) throw new InvalidDataException("Routed reply too large.");
        byte[] length = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, response.Length);
        await stream.WriteAsync(length, ct).ConfigureAwait(false);
        await stream.WriteAsync(response, ct).ConfigureAwait(false);
        return fields[3];
    }

    internal static async Task<(NetworkStream Stream, LabIdEndpoint Endpoint)?> ConnectRoutedAsync(
        LabIdEndpoint trusted, IPAddress ip, string viewerPin, CancellationToken stop, Action<string>? trace = null)
    {
        if (!IsPrivate(ip) || !ValidPin(viewerPin) || trusted.Port > 65533)
            throw new InvalidDataException("Routed LAN requires an exact private address and valid port/identity.");
        int port = trusted.Port + 2;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var ct = deadline.Token;
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        NetworkStream? stream = null;
        bool success = false;
        try
        {
            trace?.Invoke("Routed LAN TCP: " + ip + ":" + port);
            try { await socket.ConnectAsync(ip, port, ct).ConfigureAwait(false); }
            catch (Exception ex) when (!stop.IsCancellationRequested && (ex is SocketException or OperationCanceledException))
            { trace?.Invoke("Routed LAN unreachable: " + ex.Message); return null; }
            if (socket.LocalEndPoint is not IPEndPoint source || !IsPrivate(source.Address))
                throw new InvalidDataException("Routed LAN must originate from a private IPv4 address.");
            stream = new NetworkStream(socket, ownsSocket: true);
            string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            byte[] query = Encoding.ASCII.GetBytes(RoutedMarker + "\n" + trusted.Id + "\n" + nonce + "\n" + viewerPin);
            byte[] length = new byte[4];
            byte[] bytes;
            // Transport failure before a signed identity is received is not
            // authentication denial. Automatic mode may try external P2P.
            // A malformed reply, bad signature/pin or later TLS/admission
            // failure remains terminal: never retry via another route.
            try
            {
                await stream.WriteAsync(query, ct).ConfigureAwait(false);
                await stream.ReadExactlyAsync(length, ct).ConfigureAwait(false);
                int size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(length);
                if (size is < 1 or > MaxReplyBytes) throw new InvalidDataException("Invalid routed reply length.");
                bytes = new byte[size];
                await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested &&
                (ex is SocketException or OperationCanceledException ||
                    ex is IOException && ex is not InvalidDataException))
            { trace?.Invoke("Routed LAN signed preflight unavailable: " + ex.GetType().Name); return null; }
            var endpoint = ValidateReply(bytes, ip, trusted.Id, trusted.Pin,
                RoutedChallenge(nonce, viewerPin), DateTimeOffset.UtcNow);
            if (!endpoint.LanInteractive || endpoint.Port != port)
                throw new InvalidDataException("Routed LAN signed response does not match the connection.");
            trace?.Invoke("Routed LAN signed identity verified; mutual TLS and approval still required.");
            success = true;
            return (stream, endpoint);
        }
        finally { if (!success) { stream?.Dispose(); socket.Dispose(); } }
    }

    // The same local address used for signed UDP discovery must be used
    // for TCP, otherwise the endpoint-bound admission ticket will fail.
    internal static async Task<NetworkStream> ConnectRouteAsync(Route route, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.NoDelay = true;
            socket.Bind(new IPEndPoint(route.LocalAddress, 0));
            await socket.ConnectAsync(IPAddress.Parse(route.Endpoint.Address), route.Endpoint.Port, deadline.Token)
                .ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }
    internal static string DescribeSubnets(IEnumerable<Subnet> subnets) =>
        string.Join(", ", subnets.Select(s => s.Local + "/" + s.Mask + " (NIC " + s.InterfaceIndex + ")"));
    internal static Subnet? SelectReplySubnet(Subnet[] subnets, IPAddress peer, IPAddress destination, int index)
    {
        // Windows/Linux can deliver an exact self-address UDP packet via
        // the loopback route. Only allow this exception when both addresses
        // equal the same configured local IP; remote peers still require ingress.
        var self = subnets.Where(s => s.Local.Equals(peer) && s.Local.Equals(destination)).ToArray();
        if (self.Length == 1) return self[0];
        var matching = subnets.Where(s => s.Contains(peer) &&
            (index <= 0 || s.InterfaceIndex == 0 || s.InterfaceIndex == index)).ToArray();
        var exact = matching.Where(s => s.Local.Equals(destination)).ToArray();
        if (exact.Length == 1) return exact[0];
        var directed = matching.Where(s => s.Broadcast.Equals(destination)).ToArray();
        if (directed.Length == 1) return directed[0];
        if (destination.Equals(IPAddress.Broadcast) || destination.Equals(IPAddress.Any))
            return matching.Length == 1 ? matching[0] : null;
        return null;
    }

    internal static async Task<LabIdEndpoint?> FindAsync(string id, string? expectedPin,
        bool password, CancellationToken stop, string? interactiveViewerPin = null) =>
        (await FindRouteAsync(id, expectedPin, password, stop, interactiveViewerPin).ConfigureAwait(false))?.Endpoint;

    internal static IPAddress? ParseHint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!IPAddress.TryParse(text.Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            throw new InvalidDataException("LAN IP must be a literal IPv4 address.");
        _ = LabIdDirectory.NormalizeAddress(ip.ToString());
        return ip;
    }

    internal static IPEndPoint[] TargetsFor(Subnet subnet, IPAddress? hint, int port = Port) =>
        hint is not null
            ? (subnet.Contains(hint) ? new[] { new IPEndPoint(hint, port) } : Array.Empty<IPEndPoint>())
            : new[] { new IPEndPoint(subnet.Broadcast, port), new IPEndPoint(IPAddress.Broadcast, port) }
                .Distinct().ToArray();

    internal static Task<Route?> FindRouteAsync(string id, string? expectedPin, bool password,
        CancellationToken stop, string? interactiveViewerPin = null, string? lanHint = null, Action<string>? trace = null, bool savedHint = false)
    {
        var subnets = GetSubnets();
        var hint = ParseHint(lanHint);
        trace?.Invoke("LAN IPv4 interfaces: " + (subnets.Length == 0 ? "none" : DescribeSubnets(subnets)));
        var routes = subnets.Select(s => (Subnet: s, Targets: savedHint ?
            TargetsFor(s, hint).Concat(TargetsFor(s, null)).Distinct().ToArray() : TargetsFor(s, hint)))
            .Where(x => x.Targets.Length > 0).ToArray();
        if (hint is not null && !savedHint && routes.Length == 0)
            throw new InvalidDataException("Specified LAN IP is not on a current local IPv4 subnet.");
        return FindRoutesAsync(id, expectedPin, password, routes, stop, interactiveViewerPin, trace);
    }

    // Test-only injected target; production never scans address ranges.
    internal static async Task<LabIdEndpoint?> FindOnTargetsAsync(string id, string? expectedPin, bool password,
        Subnet[] subnets, IPEndPoint[] targets, CancellationToken stop, string? interactiveViewerPin = null) =>
        (await FindRoutesAsync(id, expectedPin, password, subnets.Select(s => (s, targets)).ToArray(),
            stop, interactiveViewerPin, null).ConfigureAwait(false))?.Endpoint;

    private static async Task<Route?> FindRoutesAsync(string id, string? expectedPin, bool password,
        (Subnet Subnet, IPEndPoint[] Targets)[] routes, CancellationToken stop,
        string? interactiveViewerPin, Action<string>? trace)
    {
        id = LabIdDirectory.NormalizeId(id);
        if (interactiveViewerPin is not null && (expectedPin is null || password))
            throw new InvalidDataException("LAN interactive discovery requires a verified Server pin.");
        if (routes.Length == 0) { trace?.Invoke("LAN: no usable IPv4 target."); return null; }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var tasks = routes.Select(x => ProbeAsync(x.Subnet, x.Targets, id, expectedPin, password,
            interactiveViewerPin, deadline.Token, trace)).ToList();
        var all = tasks.ToArray();
        try
        {
            while (tasks.Count > 0)
            {
                var done = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(done);
                var result = await done.ConfigureAwait(false);
                if (result is not null) return result;
            }
            stop.ThrowIfCancellationRequested();
            trace?.Invoke("LAN: no verified reply; check Server LAN approval, UDP 15546, subnet/VLAN and firewall.");
            return null;
        }
        finally
        {
            deadline.Cancel();
            // Observe every probe; no outstanding UDP receive survives selection.
            await Task.WhenAll(all).ConfigureAwait(false);
        }
    }

    private static async Task<Route?> ProbeAsync(Subnet subnet, IPEndPoint[] targets, string id,
        string? expectedPin, bool password, string? viewerPin, CancellationToken stop, Action<string>? trace)
    {
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        byte[] request = viewerPin is null ? CreateQuery(id, nonce) : CreateInteractiveQuery(id, nonce, viewerPin);
        string challenge = viewerPin is null ? nonce : InteractiveChallenge(nonce, viewerPin);
        int sent = 0, seen = 0, rejected = 0;
        try
        {
            using var socket = new UdpClient(new IPEndPoint(subnet.Local, 0));
            socket.EnableBroadcast = true;
            for (int attempt = 0; attempt < 3 && seen < 64; attempt++)
            {
                stop.ThrowIfCancellationRequested();
                foreach (var target in targets)
                {
                    try { await socket.SendAsync(request, target, stop).ConfigureAwait(false); sent++; }
                    catch (SocketException ex) { trace?.Invoke("LAN UDP send " + subnet.Local + ": " + ex.SocketErrorCode); }
                }
                using var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
                round.CancelAfter(TimeSpan.FromMilliseconds(1050));
                try
                {
                    while (seen < 64)
                    {
                        UdpReceiveResult packet;
                        try { packet = await socket.ReceiveAsync(round.Token).ConfigureAwait(false); }
                        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
                        { rejected++; seen++; continue; }
                        seen++;
                        if (!subnet.Contains(packet.RemoteEndPoint.Address)) { rejected++; continue; }
                        try
                        {
                            var endpoint = ValidateReply(packet.Buffer, packet.RemoteEndPoint.Address,
                                id, expectedPin, challenge, DateTimeOffset.UtcNow);
                            if (endpoint.LanInteractive != (viewerPin is not null) ||
                                (password && endpoint.PasswordPort == 0)) { rejected++; continue; }
                            // A unicast hint must be the actual signed address.
                            if (targets.All(t => !t.Address.Equals(IPAddress.Broadcast) && !t.Address.Equals(subnet.Broadcast)) &&
                                !targets.Any(t => t.Address.Equals(packet.RemoteEndPoint.Address))) { rejected++; continue; }
                            trace?.Invoke("LAN verified reply: " + subnet.Local + " -> " + endpoint.Address + ":" + endpoint.Port);
                            return new(endpoint, subnet.Local);
                        }
                        catch (Exception ex) when (ex is InvalidDataException or CryptographicException or
                            FormatException or JsonException or ArgumentException) { rejected++; }
                    }
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (SocketException ex) { trace?.Invoke("LAN UDP " + subnet.Local + ": " + ex.SocketErrorCode); }
        trace?.Invoke("LAN " + subnet.Local + ": sent=" + sent + ", replies=" + seen + ", rejected=" + rejected);
        return null;
    }
}
