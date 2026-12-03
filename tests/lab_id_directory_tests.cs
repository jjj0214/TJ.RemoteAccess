using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using TJ.RemoteAccess.Lab;
using Xunit;

public class LabIdDirectoryTests
{
    private static X509Certificate2 TestServerCertificate(string eku = LabCertificates.ServerEku)
    {
        // Temporary user keys: no certificate store registration or PersistKeySet.
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=TJRA-ID-Test", rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(eku) }, true));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(1));
        string password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        byte[] pfx = ephemeral.Export(X509ContentType.Pfx, password);
        try
        {
            // Windows Schannel cannot perform server TLS with an ephemeral RSA key.
            return X509CertificateLoader.LoadPkcs12(pfx, password, X509KeyStorageFlags.UserKeySet);
        }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private const string DirectSdp = "v=0\r\nm=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n" +
        "a=fingerprint:sha-256 AA\r\na=ice-ufrag:test\r\na=ice-pwd:test\r\n" +
        "a=candidate:1 1 udp 123 192.0.2.1 12345 typ host\r\n";

    [Fact]
    public void P2pMailboxBindsBothIdentitiesAndRejectsDuplicateOrForgedAnswers()
    {
        using var server = TestServerCertificate();
        using var viewer = TestServerCertificate();
        using var other = TestServerCertificate();
        var now = DateTimeOffset.UtcNow;
        string pin = LabP2pWire.Pin(server), id = LabIdDirectory.IdFromPin(pin);
        string vp = LabP2pWire.Pin(viewer), session = LabP2pWire.NewSession();
        var leases = new LabIdLeaseStore();
        leases.Register(LabIdDirectory.CreateLease(server,"192.168.1.20",15544,15545,now, externalP2p: true),now);
        var box = new LabP2pMailbox(leases);
        var offer = LabP2pWire.Sign(viewer,"offer",session,id,vp,true,DirectSdp,now);
        Assert.Throws<CryptographicException>(() => box.Offer(offer with { Password = false }, now));
        box.Offer(offer,now);
        Assert.Throws<InvalidDataException>(() => box.Offer(offer,now));
        var answer = LabP2pWire.Sign(server,"answer",session,id,vp,true,DirectSdp,now);
        Assert.Throws<InvalidDataException>(() => box.Answer(answer,now));
        string otherPin=LabP2pWire.Pin(other), otherId=LabIdDirectory.IdFromPin(otherPin);
        Assert.Null(box.Poll(LabP2pWire.Sign(other,"poll",LabP2pWire.NewSession(),otherId,otherPin,false,"",now),now));
        var poll=LabP2pWire.Sign(server,"poll",LabP2pWire.NewSession(),id,pin,false,"",now);
        Assert.Equal(offer,box.Poll(poll,now));
        Assert.Null(box.Poll(poll,now));
        Assert.Throws<CryptographicException>(() => box.Answer(answer with { ViewerPin = otherPin },now));
        var fetch=LabP2pWire.Sign(viewer,"fetch",session,id,vp,true,"",now);
        Assert.Null(box.Fetch(fetch,now));
        Assert.Throws<InvalidDataException>(() => box.Fetch(
            LabP2pWire.Sign(other,"fetch",session,id,otherPin,true,"",now),now));
        box.Answer(answer,now);
        Assert.Equal(answer,box.Fetch(fetch,now));
        Assert.Throws<InvalidDataException>(() => box.Answer(answer,now));
        var later=now.AddSeconds(LabP2pWire.Lifetime+1);
        Assert.Throws<InvalidDataException>(() => box.Fetch(
            LabP2pWire.Sign(viewer,"fetch",session,id,vp,true,"",later),later));
    }

    [Fact]
    public void ExternalP2pCapabilityIsSignedAndOfflineDisablesRendezvous()
    {
        using var server=TestServerCertificate();
        using var viewer=TestServerCertificate();
        var now=DateTimeOffset.UtcNow;
        var store=new LabIdLeaseStore();
        string pin=LabP2pWire.Pin(server), id=LabIdDirectory.IdFromPin(pin);
        string vp=LabP2pWire.Pin(viewer), sid=LabP2pWire.NewSession();
        var disabled=LabIdDirectory.CreateLease(server,"192.168.1.20",15544,15545,now);
        Assert.False(store.Register(disabled,now).ExternalP2p);
        Assert.Throws<CryptographicException>(() => LabIdDirectory.Verify(disabled with { ExternalP2p=true },now));
        var box=new LabP2pMailbox(store);
        var offer=LabP2pWire.Sign(viewer,"offer",sid,id,vp,true,DirectSdp,now);
        Assert.Throws<InvalidOperationException>(()=>box.Offer(offer,now));
        var later=now.AddSeconds(1);
        var enabled=LabIdDirectory.CreateLease(server,"192.168.1.20",15544,15545,later,externalP2p:true);
        Assert.True(store.Register(enabled,later).ExternalP2p);
        Assert.Throws<CryptographicException>(()=>LabIdDirectory.Verify(enabled with { ExternalP2p=false },later));
        box.Offer(offer,later);
        var proof=LabP2pWire.Sign(server,"poll",LabP2pWire.NewSession(),id,pin,false,"",later);
        Assert.Equal(offer,box.Poll(proof,later));
        var withdrawal=LabIdDirectory.CreateLease(server,"192.168.1.20",15544,15545,later,offline:true,externalP2p:true);
        store.Register(withdrawal,later);
        Assert.Null(box.Poll(proof,later));
        var answer=LabP2pWire.Sign(server,"answer",sid,id,vp,true,DirectSdp,later);
        Assert.Throws<InvalidOperationException>(()=>box.Answer(answer,later));
        Assert.Throws<InvalidDataException>(()=>LabIdDirectory.CreateLease(server,"192.168.1.20",15544,0,later,
            challenge:new string('A',32),externalP2p:true));
    }

    [Fact]
    public void InteractiveModeRequiresSignedCapabilityAndClientIdentityWithoutPasswordPort()
    {
        using var server = TestServerCertificate();
        using var viewer = TestServerCertificate(LabCertificates.ClientEku);
        var now = DateTimeOffset.UtcNow;
        string pin = LabP2pWire.Pin(server), id = LabIdDirectory.IdFromPin(pin);
        string vp = LabP2pWire.Pin(viewer), sid = LabP2pWire.NewSession();
        string sdp = DirectSdp.Replace("192.0.2.1", "8.8.8.8");
        var store = new LabIdLeaseStore();
        var lease = LabIdDirectory.CreateLease(server, "192.168.1.20", 15544, 0, now,
            externalP2p: true, interactive: true);
        Assert.True(store.Register(lease, now).Interactive);
        Assert.Throws<CryptographicException>(() => LabIdDirectory.Verify(lease with { Interactive = false }, now));
        var box = new LabP2pMailbox(store);
        var offer = LabP2pWire.Sign(viewer, "offer", sid, id, vp, false, sdp, now, interactive: true);
        Assert.Throws<CryptographicException>(() => LabP2pWire.Verify(offer with { Interactive = false }, now));
        Assert.Throws<InvalidDataException>(() => LabP2pWire.Verify(offer with { Password = true }, now));
        box.Offer(offer, now);
        Assert.Equal(offer, box.Poll(LabP2pWire.Sign(server, "poll", LabP2pWire.NewSession(), id,
            pin, false, "", now), now));
        var oldAnswer = LabP2pWire.Sign(server, "answer", sid, id, vp, false, sdp, now);
        Assert.Throws<InvalidDataException>(() => box.Answer(oldAnswer, now));
        var answer = LabP2pWire.Sign(server, "answer", sid, id, vp, false, sdp, now, interactive: true);
        box.Answer(answer, now);
        Assert.Equal(answer, box.Fetch(LabP2pWire.Sign(viewer, "fetch", sid, id, vp, false, "", now,
            interactive: true), now));
        Assert.Throws<InvalidDataException>(() => box.Fetch(LabP2pWire.Sign(viewer, "fetch", sid, id,
            vp, false, "", now), now));
        Assert.Throws<CryptographicException>(() => LabP2pWire.Sign(server, "offer", sid, id, pin,
            false, sdp, now, interactive: true));
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("198.18.0.1")]
    [InlineData("192.0.2.1")]
    public void InteractiveSdpDropsPrivateAndSpecialAddressCandidates(string address)
    {
        Assert.False(LabP2pWire.PublicCandidate(address));
        string only = DirectSdp.Replace("192.0.2.1", address);
        Assert.Throws<InvalidDataException>(() => LabP2pWire.RestrictInteractiveSdp(only));
        string mixed = only + "a=candidate:2 1 udp 123 8.8.8.8 12345 typ srflx\r\n";
        string filtered = LabP2pWire.RestrictInteractiveSdp(mixed);
        Assert.Contains("8.8.8.8", filtered);
        Assert.DoesNotContain(address, filtered);
    }

    [Fact]
    public void InteractiveOfferRateLimitIncludesAnsweredRequests()
    {
        using var server = TestServerCertificate();
        using var viewer = TestServerCertificate(LabCertificates.ClientEku);
        var now = DateTimeOffset.UtcNow;
        string pin = LabP2pWire.Pin(server), id = LabIdDirectory.IdFromPin(pin), vp = LabP2pWire.Pin(viewer);
        string sdp = DirectSdp.Replace("192.0.2.1", "8.8.8.8");
        var store = new LabIdLeaseStore();
        store.Register(LabIdDirectory.CreateLease(server, "192.168.1.20", 15544, 0, now,
            externalP2p: true, interactive: true), now);
        var box = new LabP2pMailbox(store);
        for (int i = 0; i < 6; i++)
        {
            string sid = LabP2pWire.NewSession();
            var offer = LabP2pWire.Sign(viewer, "offer", sid, id, vp, false, sdp, now, interactive: true);
            box.Offer(offer, now);
            Assert.Equal(offer, box.Poll(LabP2pWire.Sign(server, "poll", LabP2pWire.NewSession(),
                id, pin, false, "", now), now));
            box.Answer(LabP2pWire.Sign(server, "reject", sid, id, vp, false, "", now, interactive: true), now);
        }
        Assert.Throws<InvalidOperationException>(() => box.Offer(LabP2pWire.Sign(viewer, "offer",
            LabP2pWire.NewSession(), id, vp, false, sdp, now, interactive: true), now));
    }

    [Theory]
    [InlineData("typ relay")]
    [InlineData("typ unknown")]
    public void P2pSdpRejectsNonDirectCandidates(string candidate)
    {
        Assert.Throws<InvalidDataException>(() => LabP2pWire.ValidateSdp(DirectSdp.Replace("typ host",candidate)));
    }

    [Fact]
    public void P2pSdpRejectsExtraMediaOversizeAndInvalidAddress()
    {
        LabP2pWire.ValidateSdp(DirectSdp);
        Assert.Throws<InvalidDataException>(() => LabP2pWire.ValidateSdp(DirectSdp+"m=audio 9 UDP/TLS/RTP/SAVPF 0\r\n"));
        Assert.Throws<InvalidDataException>(() => LabP2pWire.ValidateSdp(new string('x',LabP2pWire.MaxSdp+1)));
        Assert.Throws<InvalidDataException>(() => LabP2pWire.ValidateSdp(DirectSdp.Replace("192.0.2.1","127.0.0.1")));
    }

    [Fact]
    public void SignedLeaseRejectsTamperingAndWrongIdentity()
    {
        using var cert = TestServerCertificate();
        var now = DateTimeOffset.UtcNow;
        var lease = LabIdDirectory.CreateLease(cert, "192.168.1.20", 15544, 15545, now);
        var pin = LabCertificates.Hash(cert);
        var id = LabIdDirectory.IdFromPin(pin);
        Assert.Equal(id, LabIdDirectory.Verify(lease, now, id, pin).Id);
        Assert.Throws<CryptographicException>(() =>
            LabIdDirectory.Verify(lease with { Address = "192.168.1.21" }, now));
        Assert.Throws<InvalidDataException>(() => LabIdDirectory.Verify(lease, now.AddMinutes(3)));
        Assert.Throws<CryptographicException>(() =>
            LabIdDirectory.Verify(lease, now, expectedPin: new string('0',64)));
        Assert.Throws<InvalidDataException>(() => LabIdDirectory.DirectoryUri("http://example.com"));
    }

    [Fact]
    public void StoreExpiresAndRejectsReplay()
    {
        using var cert = TestServerCertificate();
        var now = DateTimeOffset.UtcNow;
        var lease = LabIdDirectory.CreateLease(cert, "192.168.1.20", 15544, 0, now);
        var store = new LabIdLeaseStore(1);
        var endpoint = store.Register(lease, now);
        Assert.NotNull(store.Resolve(endpoint.Id, now));
        Assert.Throws<InvalidDataException>(() => store.Register(lease, now));
        Assert.Null(store.Resolve(endpoint.Id, now.AddMinutes(3)));
    }

    [Fact]
    public void WithdrawalRejectsReplayAndCannotRemoveNewerLease()
    {
        using var cert = TestServerCertificate();
        var now = DateTimeOffset.UtcNow;
        var store = new LabIdLeaseStore();
        var first = LabIdDirectory.CreateLease(cert, "192.168.1.20", 15544, 0, now);
        var id = store.Register(first, now).Id;
        var offline = LabIdDirectory.CreateLease(cert, "192.168.1.20", 15544, 0, now, offline: true);
        Assert.Throws<CryptographicException>(() => store.Register(first with { Offline = true }, now));
        store.Register(offline, now);
        Assert.Null(store.Resolve(id, now));
        Assert.Throws<InvalidDataException>(() => store.Register(first, now));
        var later = now.AddSeconds(1);
        var next = LabIdDirectory.CreateLease(cert, "192.168.1.21", 15544, 0, later);
        store.Register(next, later);
        Assert.Throws<InvalidDataException>(() => store.Register(offline, later));
        Assert.Equal("192.168.1.21", store.Resolve(id, later)?.Address);
    }

    [Fact]
    public void LanReplyIsBoundToFreshChallengeSourceAndIdentity()
    {
        using var cert = TestServerCertificate();
        var now = DateTimeOffset.UtcNow;
        var id = LabIdDirectory.IdFromPin(LabCertificates.Hash(cert));
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var query = LabLanDiscovery.CreateQuery(id, nonce);
        Assert.True(LabLanDiscovery.TryParseQuery(query, id, out string parsed));
        Assert.Equal(nonce, parsed);
        Assert.False(LabLanDiscovery.TryParseQuery(query, new string('0', 32), out _));
        Assert.False(LabLanDiscovery.TryParseQuery(query.Concat(new byte[] { 0 }).ToArray(), id, out _));
        var lease = LabIdDirectory.CreateLease(cert, "192.168.1.20", 15544, 15545, now, nonce);
        byte[] reply = JsonSerializer.SerializeToUtf8Bytes(lease);
        Assert.Equal(id, LabLanDiscovery.ValidateReply(reply, IPAddress.Parse("192.168.1.20"),
            id, null, nonce, now).Id);
        Assert.Throws<InvalidDataException>(() => LabLanDiscovery.ValidateReply(reply,
            IPAddress.Parse("192.168.1.21"), id, null, nonce, now));
        Assert.Throws<InvalidDataException>(() => LabLanDiscovery.ValidateReply(reply,
            IPAddress.Parse("192.168.1.20"), id, null, new string('A', 32), now));
        Assert.Throws<CryptographicException>(() => LabLanDiscovery.ValidateReply(
            JsonSerializer.SerializeToUtf8Bytes(lease with { PasswordPort = 0 }),
            IPAddress.Parse("192.168.1.20"), id, null, nonce, now));
        // A LAN lease must not be accepted by the Internet directory.
        Assert.Throws<InvalidDataException>(() => new LabIdLeaseStore().Register(lease, now));
    }

    [Theory]
    [InlineData("192.168.10.10", true)]
    [InlineData("192.168.10.254", true)]
    [InlineData("192.168.10.0", false)]
    [InlineData("192.168.10.255", false)]
    [InlineData("192.168.11.10", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    public void LanDiscoveryOnlyAllowsUnicastOnLocalSubnet(string candidate, bool expected)
    {
        var subnet = new LabLanDiscovery.Subnet(IPAddress.Parse("192.168.10.5"),
            IPAddress.Parse("255.255.255.0"));
        Assert.Equal(expected, subnet.Contains(IPAddress.Parse(candidate)));
        Assert.Equal(IPAddress.Parse("192.168.10.255"), subnet.Broadcast);
    }

    [Fact]
    [Trait("Category", "RequiresIPv4Interface")]
    public async Task ActualUdpDiscoveryFindsPinnedTlsListenerAndStopsCleanly()
    {
        using var cert = TestServerCertificate();
        string pin = LabCertificates.Hash(cert);
        string id = LabIdDirectory.IdFromPin(pin);
        var subnet = LabLanDiscovery.GetSubnets().FirstOrDefault() ??
            throw new InvalidOperationException("An active non-loopback IPv4 subnet is required for UDP socket integration.");
        using var tcp = new TcpListener(subnet.Local, 0);
        tcp.Start();
        int tcpPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var responderStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var responder = LabLanDiscovery.RunAsync(cert, subnet.Local, tcpPort, 0,
            _ => { }, responderStop.Token, discoveryPort: 0, ready: p => ready.TrySetResult(p));
        try
        {
            int udpPort = await ready.Task.WaitAsync(deadline.Token);
            var discovered = await LabLanDiscovery.FindOnTargetsAsync(id, pin, false,
                new[] { subnet }, new[] { new IPEndPoint(subnet.Local, udpPort) }, deadline.Token);
            Assert.NotNull(discovered);
            Assert.Equal(tcpPort, discovered.Port);
            Assert.Equal(subnet.Local.ToString(), discovered.Address);
            using var viewer = new TcpClient(AddressFamily.InterNetwork);
            var accept = tcp.AcceptTcpClientAsync(deadline.Token).AsTask();
            await viewer.ConnectAsync(discovered.Address, discovered.Port, deadline.Token);
            using var server = await accept;
            using var serverTls = new SslStream(server.GetStream(), false);
            using var viewerTls = new SslStream(viewer.GetStream(), false);
            var serverAuth = serverTls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate = cert, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, deadline.Token);
            await viewerTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = (_, remote, _, _) =>
                    remote is not null && LabCertificates.Hash(remote) == discovered.Pin
            }, deadline.Token);
            await serverAuth;
            byte[] sent = new byte[] { 10, 20, 30, 40 };
            await viewerTls.WriteAsync(sent, deadline.Token);
            byte[] received = new byte[sent.Length];
            await serverTls.ReadExactlyAsync(received, deadline.Token);
            Assert.Equal(sent, received);
            responderStop.Cancel();
            await responder.WaitAsync(deadline.Token);
            using var rebound = new UdpClient(AddressFamily.InterNetwork);
            rebound.Client.Bind(new IPEndPoint(IPAddress.Any, udpPort));
        }
        finally
        {
            responderStop.Cancel();
            await responder.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public async Task DirectoryHttpsEndpointsRegisterAndResolveSignedLease()
    {
        using var cert = TestServerCertificate();
        string pin = LabCertificates.Hash(cert);
        await using var app = LabIdDirectoryHost.Create(Array.Empty<string>(), builder =>
        {
            builder.Configuration["Directory:AllowedServerPins"] = pin;
            builder.WebHost.ConfigureKestrel(o =>
                o.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(cert)));
        });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await app.StartAsync(stop.Token);
        try
        {
            string url = Assert.Single(app.Urls);
            HttpClientHandler PinnedHandler() => new()
            {
                AllowAutoRedirect = false, UseProxy = false,
                ServerCertificateCustomValidationCallback = (_, remote, _, _) =>
                    remote is not null && LabCertificates.Hash(remote) == pin
            };
            using var directory = new LabIdDirectoryClient(url, PinnedHandler());
            var now = DateTimeOffset.UtcNow;
            var lease = LabIdDirectory.CreateLease(cert, "192.168.1.20", 15544, 15545, now, externalP2p: true);
            string id = LabIdDirectory.IdFromPin(pin);
            await directory.RegisterAsync(lease, stop.Token);
            var resolved = await directory.ResolveAsync(id, pin, stop.Token);
            Assert.Equal("192.168.1.20", resolved.Address);
            Assert.Equal(15545, resolved.PasswordPort);
            using var http = new HttpClient(PinnedHandler()) { BaseAddress = new Uri(url) };
            using var bad = await http.PostAsJsonAsync("/v1/leases",
                lease with { Port = 15546 }, stop.Token);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            using var unapproved = TestServerCertificate();
            using var denied = await http.PostAsJsonAsync("/v1/leases",
                LabIdDirectory.CreateLease(unapproved, "192.168.1.21", 15544, 0,
                    DateTimeOffset.UtcNow), stop.Token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var health = await http.GetAsync("/health", stop.Token);
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            Assert.Contains("\"relay\":false", await health.Content.ReadAsStringAsync(stop.Token));
            Assert.True(health.Headers.CacheControl?.NoStore);
            using var nonexistent = await http.GetAsync("/v1/leases/" + new string('0', 32), stop.Token);
            Assert.Equal(HttpStatusCode.NotFound, nonexistent.StatusCode);
            using var relay = await http.GetAsync("/v1/relay", stop.Token);
            Assert.Equal(HttpStatusCode.NotFound, relay.StatusCode);
            string vp=LabP2pWire.Pin(unapproved), session=LabP2pWire.NewSession();
            var offer=LabP2pWire.Sign(unapproved,"offer",session,id,vp,true,DirectSdp,DateTimeOffset.UtcNow);
            using var offered=await http.PostAsJsonAsync("/v1/p2p/offer",offer,stop.Token);
            Assert.Equal(HttpStatusCode.NoContent,offered.StatusCode);
            using var polled=await http.PostAsJsonAsync("/v1/p2p/poll",
                LabP2pWire.Sign(cert,"poll",LabP2pWire.NewSession(),id,pin,false,"",DateTimeOffset.UtcNow),stop.Token);
            Assert.Equal(offer,await polled.Content.ReadFromJsonAsync<LabP2pSignal>(cancellationToken:stop.Token));
            var reject=LabP2pWire.Sign(cert,"reject",session,id,vp,true,"",DateTimeOffset.UtcNow);
            using var rejected=await http.PostAsJsonAsync("/v1/p2p/reject",reject,stop.Token);
            Assert.Equal(HttpStatusCode.NoContent,rejected.StatusCode);
            using var fetched=await http.PostAsJsonAsync("/v1/p2p/fetch",
                LabP2pWire.Sign(unapproved,"fetch",session,id,vp,true,"",DateTimeOffset.UtcNow),stop.Token);
            Assert.Equal(reject,await fetched.Content.ReadFromJsonAsync<LabP2pSignal>(cancellationToken:stop.Token));
            using var badOffer=await http.PostAsJsonAsync("/v1/p2p/offer",offer with { Sdp=DirectSdp.Replace("typ host","typ relay") },stop.Token);
            Assert.Equal(HttpStatusCode.BadRequest,badOffer.StatusCode);
            await directory.RegisterAsync(LabIdDirectory.CreateLease(cert, "192.168.1.20",
                15544, 15545, now, offline: true, externalP2p: true), stop.Token);
            await Assert.ThrowsAsync<IOException>(() => directory.ResolveAsync(id, pin, stop.Token));
            using var replay = await http.PostAsJsonAsync("/v1/leases", lease, stop.Token);
            Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        }
        finally { await app.StopAsync(CancellationToken.None); }
    }
}
