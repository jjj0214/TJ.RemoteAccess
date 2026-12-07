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
    public void InteractiveLanDiscoveryBindsModeServerViewerNonceAndPort()
    {
        using var cert = TestServerCertificate();
        string pin = LabCertificates.Hash(cert), id = LabIdDirectory.IdFromPin(pin);
        string viewerPin = new string('A', 64), otherPin = new string('B', 64);
        string nonce = new string('C', 32);
        var query = LabLanDiscovery.CreateInteractiveQuery(id, nonce, viewerPin);
        Assert.True(LabLanDiscovery.TryParseInteractiveQuery(query, id, out var parsedNonce, out var parsedPin));
        Assert.Equal(nonce, parsedNonce);
        Assert.Equal(viewerPin, parsedPin);
        Assert.False(LabLanDiscovery.TryParseQuery(query, id, out _));
        Assert.False(LabLanDiscovery.TryParseInteractiveQuery(
            LabLanDiscovery.CreateQuery(id, nonce), id, out _, out _));
        Assert.False(LabLanDiscovery.TryParseInteractiveQuery(query.Concat(new byte[] { 0 }).ToArray(), id, out _, out _));
        string challenge = LabLanDiscovery.InteractiveChallenge(nonce, viewerPin);
        var now = DateTimeOffset.UtcNow;
        var ip = IPAddress.Parse("192.168.1.20");
        var lease = LabIdDirectory.CreateLease(cert, ip.ToString(), 15546, 0, now, challenge, lanInteractive: true);
        var reply = JsonSerializer.SerializeToUtf8Bytes(lease);
        Assert.True(LabLanDiscovery.ValidateReply(reply, ip, id, pin, challenge, now).LanInteractive);
        Assert.Throws<InvalidDataException>(() => LabLanDiscovery.ValidateReply(reply, ip, id, pin,
            LabLanDiscovery.InteractiveChallenge(nonce, otherPin), now));
        Assert.Throws<CryptographicException>(() => LabLanDiscovery.ValidateReply(
            JsonSerializer.SerializeToUtf8Bytes(lease with { LanInteractive = false }), ip, id, pin, challenge, now));
        Assert.Throws<CryptographicException>(() => LabLanDiscovery.ValidateReply(
            JsonSerializer.SerializeToUtf8Bytes(lease with { Port = 15547 }), ip, id, pin, challenge, now));
        Assert.Throws<InvalidDataException>(() => new LabIdLeaseStore().Register(lease, now));
        Assert.Throws<InvalidDataException>(() =>
            LabIdDirectory.CreateLease(cert, ip.ToString(), 15546, 0, now, lanInteractive: true));
    }

    [Fact]
    public void LanTicketRequiresExactEndpointsPinIsOneUseAndExpires()
    {
        var tickets = new LabLanDiscovery.InteractiveTickets();
        var local = IPAddress.Parse("192.168.1.20");
        var peer = IPAddress.Parse("192.168.1.21");
        var other = IPAddress.Parse("192.168.1.22");
        string pin = new string('A', 64);
        Assert.False(tickets.Issue(local, peer, "invalid", 0));
        Assert.True(tickets.Issue(local, peer, pin, 100));
        Assert.True(tickets.HasPending(local, peer, 101));
        Assert.False(tickets.HasPending(local, other, 101));
        Assert.False(tickets.Consume(other, peer, pin, 101));
        Assert.False(tickets.Consume(local, other, pin, 101));
        Assert.False(tickets.Consume(local, peer, new string('B', 64), 101));
        Assert.True(tickets.Consume(local, peer, pin, 101));
        Assert.False(tickets.Consume(local, peer, pin, 102));
        Assert.True(tickets.Issue(local, peer, pin, 200));
        Assert.False(tickets.Consume(local, peer, pin, 15200));
    }

    [Fact]
    public void LanTicketCapacityIsBoundedAndExpiredEntriesAreReclaimed()
    {
        var tickets = new LabLanDiscovery.InteractiveTickets();
        var local = IPAddress.Parse("192.168.1.20");
        var peer = IPAddress.Parse("192.168.1.21");
        for (int i = 0; i < 128; i++)
            Assert.True(tickets.Issue(local, peer, i.ToString("X64"), 0));
        Assert.False(tickets.Issue(local, peer, 128.ToString("X64"), 1));
        Assert.True(tickets.Issue(local, peer, 128.ToString("X64"), 15000));
    }

    [Fact]
    [Trait("Category", "RequiresIPv4Interface")]
    public async Task ActualInteractiveLanDiscoveryRequiresTicketAndPinnedMutualTls()
    {
        using var cert = TestServerCertificate();
        using var viewerCert = TestServerCertificate(LabCertificates.ClientEku);
        string pin = LabCertificates.Hash(cert), id = LabIdDirectory.IdFromPin(pin);
        string viewerPin = LabCertificates.Hash(viewerCert);
        var subnet = LabLanDiscovery.GetSubnets().FirstOrDefault() ??
            throw new InvalidOperationException("An active IPv4 subnet is required.");
        using var listener = new TcpListener(subnet.Local, 0);
        listener.Start();
        int tcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var tickets = new LabLanDiscovery.InteractiveTickets();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var responder = LabLanDiscovery.RunAsync(cert, subnet.Local, 15544, 0, _ => { }, stop.Token,
            discoveryPort: 0, ready: p => ready.TrySetResult(p), interactivePort: tcpPort, tickets: tickets);
        try
        {
            int udpPort = await ready.Task.WaitAsync(stop.Token);
            var result = await LabLanDiscovery.FindOnTargetsAsync(id, pin, false,
                new[] { subnet }, new[] { new IPEndPoint(subnet.Local, udpPort) }, stop.Token, viewerPin);
            Assert.NotNull(result);
            Assert.True(result.LanInteractive);
            Assert.Equal(tcpPort, result.Port);
            Assert.True(tickets.HasPending(subnet.Local, subnet.Local, Environment.TickCount64));
            var accept = listener.AcceptTcpClientAsync(stop.Token).AsTask();
            using var viewer = await LabLanDiscovery.ConnectRouteAsync(new LabLanDiscovery.Route(result, subnet.Local), stop.Token);
            using var server = await accept;
            Assert.Equal(subnet.Local, ((IPEndPoint)server.Client.RemoteEndPoint!).Address);
            using var serverTls = new SslStream(server.GetStream(), false);
            using var viewerTls = new SslStream(viewer, false);
            string? consumed = null;
            var serverAuth = serverTls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate = cert, ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = (_, remote, _, _) => {
                    if (!LabCertificates.ValidatePinned(remote, viewerPin, LabCertificates.ClientEku)) return false;
                    if (consumed == viewerPin) return true;
                    if (!tickets.Consume(subnet.Local, subnet.Local, viewerPin, Environment.TickCount64)) return false;
                    consumed = viewerPin; return true;
                }
            }, stop.Token);
            await viewerTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = "localhost", ClientCertificates = new X509CertificateCollection { viewerCert },
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = (_, remote, _, _) =>
                    LabCertificates.ValidatePinned(remote, result.Pin, LabCertificates.ServerEku)
            }, stop.Token);
            await serverAuth;
            Assert.Equal(viewerPin, consumed);
            Assert.False(tickets.HasPending(subnet.Local, subnet.Local, Environment.TickCount64));
            Assert.False(tickets.Consume(subnet.Local, subnet.Local, viewerPin, Environment.TickCount64));
        }
        finally
        {
            stop.Cancel();
            await responder.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Theory]
    [InlineData("192.168.110.0/24", "192.168.110.103", true)]
    [InlineData("192.168.110.103/32", "192.168.110.103", true)]
    [InlineData("192.168.110.103/32", "192.168.110.104", false)]
    [InlineData("192.168.110.0/24", "192.168.20.103", false)]
    [InlineData("10.0.0.0/8", "8.8.8.8", false)]
    [InlineData("", "192.168.110.103", false)]
    public void RoutedPrivateAdmissionRequiresExplicitSourceCidr(string cidrs,string peer,bool allowed)
    {
        var networks=LabLanDiscovery.ParseRoutedNetworks(cidrs);
        Assert.Equal(allowed,LabLanDiscovery.RoutedAllowed(networks,
            IPAddress.Parse("192.168.193.115"),IPAddress.Parse(peer)));
        Assert.False(LabLanDiscovery.RoutedAllowed(networks,IPAddress.Parse("8.8.8.8"),IPAddress.Parse(peer)));
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("192.168.110.0/8")]
    [InlineData("192.168.110.103/24")]
    [InlineData("172.16.0.0/11")]
    [InlineData("8.8.8.8/32")]
    [InlineData("::1/128")]
    [InlineData("192.168.110.0/33")]
    public void RoutedPolicyRejectsNoncanonicalOrNonPrivateNetworks(string value) =>
        Assert.Throws<InvalidDataException>(() => LabLanDiscovery.ParseRoutedNetworks(value));

    [Fact]
    public void RoutedTargetNeverProbesPublicAddressOrSubnetRange()
    {
        var endpoint = new LabIdEndpoint(new string('A',32),new string('A',64),
            "192.168.193.115",15544,0,0);
        Assert.Equal(IPAddress.Parse("192.168.193.115"),LabLanDiscovery.RoutedTarget("",endpoint));
        Assert.Equal(IPAddress.Parse("192.168.20.33"),LabLanDiscovery.RoutedTarget("192.168.20.33",endpoint));
        Assert.Null(LabLanDiscovery.RoutedTarget("",endpoint with { Address="8.8.8.8" }));
        Assert.Null(LabLanDiscovery.RoutedTarget("",endpoint with { Address="2001:db8::1" }));
        Assert.Null(LabLanDiscovery.RoutedTarget("8.8.8.8",endpoint));
        Assert.Throws<InvalidDataException>(()=>LabLanDiscovery.RoutedTarget("192.168.193.0/24",endpoint));
    }

    [Fact]
    public async Task RoutedSignedTcpChallengeThenMutualTlsOnSameSocket()
    {
        using var cert=TestServerCertificate();
        using var viewer=TestServerCertificate(LabCertificates.ClientEku);
        string pin=LabCertificates.Hash(cert), viewerPin=LabCertificates.Hash(viewer);
        var local=LabLanDiscovery.GetSubnets().Select(s=>s.Local).FirstOrDefault(LabLanDiscovery.IsPrivate)
            ?? throw new InvalidOperationException("A private IPv4 interface is required.");
        using var listener=new TcpListener(local,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var trusted=new LabIdEndpoint(LabIdDirectory.IdFromPin(pin),pin,local.ToString(),port-2,0,0);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        async Task Server()
        {
            using var tcp=await listener.AcceptTcpClientAsync(stop.Token);
            using var stream=tcp.GetStream();
            string expected=await LabLanDiscovery.AcceptRoutedAsync(stream,cert,local,port,stop.Token);
            Assert.Equal(viewerPin,expected);
            using var tls=new SslStream(stream,false);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate=cert, ClientCertificateRequired=true,
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                RemoteCertificateValidationCallback=(_,remote,_,_)=>LabCertificates.ValidatePinned(remote,expected,LabCertificates.ClientEku)
            },stop.Token);
            // No desktop/approval is granted by the preflight or TLS alone.
            byte[] packet=new byte[1];
            await tls.ReadExactlyAsync(packet,stop.Token);
            Assert.Equal(0x42,packet[0]);
        }
        var server=Server();
        try
        {
            var result=await LabLanDiscovery.ConnectRoutedAsync(trusted,local,viewerPin,stop.Token);
            Assert.NotNull(result);
            Assert.Equal(pin,result.Value.Endpoint.Pin);
            Assert.Equal(port,result.Value.Endpoint.Port);
            using var stream=result.Value.Stream;
            using var tls=new SslStream(stream,false);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost="localhost",ClientCertificates=new X509CertificateCollection{viewer},
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                RemoteCertificateValidationCallback=(_,remote,_,_)=>LabCertificates.ValidatePinned(remote,pin,LabCertificates.ServerEku)
            },stop.Token);
            await tls.WriteAsync(new byte[]{0x42},stop.Token);
            await server;
        }
        finally { stop.Cancel(); try { await server; } catch (OperationCanceledException) {} }
    }

    [Fact]
    public async Task RoutedReplyWithWrongPinnedIdentityIsTerminal()
    {
        using var cert=TestServerCertificate();
        using var viewer=TestServerCertificate(LabCertificates.ClientEku);
        string pin=LabCertificates.Hash(cert);
        var local=LabLanDiscovery.GetSubnets().Select(s=>s.Local).FirstOrDefault(LabLanDiscovery.IsPrivate)
            ?? throw new InvalidOperationException("A private IPv4 interface is required.");
        using var listener=new TcpListener(local,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var trusted=new LabIdEndpoint(LabIdDirectory.IdFromPin(pin),new string('F',64),local.ToString(),port-2,0,0);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        async Task Serve()
        {
            using var tcp=await listener.AcceptTcpClientAsync(stop.Token);
            await LabLanDiscovery.AcceptRoutedAsync(tcp.GetStream(),cert,local,port,stop.Token);
        }
        var server=Serve();
        try
        {
            await Assert.ThrowsAsync<CryptographicException>(()=>LabLanDiscovery.ConnectRoutedAsync(
                trusted,local,LabCertificates.Hash(viewer),stop.Token));
            await server;
        }
        finally { stop.Cancel(); try { await server; } catch (OperationCanceledException) {} }
    }

    [Fact]
    public async Task LanDiscoveryRetriesAfterDroppedQueryWithoutAcceptingWrongPin()
    {
        using var cert = TestServerCertificate();
        using var otherCert = TestServerCertificate();
        var pin = LabCertificates.Hash(cert);
        var id = LabIdDirectory.IdFromPin(pin);
        var subnet = LabLanDiscovery.GetSubnets().FirstOrDefault() ??
            throw new InvalidOperationException("An active IPv4 subnet is required.");
        using var responder = new UdpClient(new IPEndPoint(subnet.Local, 0));
        var target = (IPEndPoint)responder.Client.LocalEndPoint!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var query = LabLanDiscovery.FindOnTargetsAsync(id, pin, false,
            new[] { subnet }, new[] { target }, stop.Token);
        // Drop the first query and inject a signed but incorrect identity on
        // the second. The correct reply must still be accepted.
        var first = await responder.ReceiveAsync(stop.Token);
        var second = await responder.ReceiveAsync(stop.Token);
        Assert.Equal(first.Buffer, second.Buffer);
        Assert.True(LabLanDiscovery.TryParseQuery(second.Buffer, id, out string nonce));
        var wrong = LabIdDirectory.CreateLease(otherCert, subnet.Local.ToString(), 15544, 0,
            DateTimeOffset.UtcNow, nonce);
        await responder.SendAsync(JsonSerializer.SerializeToUtf8Bytes(wrong), second.RemoteEndPoint, stop.Token);
        var correct = LabIdDirectory.CreateLease(cert, subnet.Local.ToString(), 15544, 0,
            DateTimeOffset.UtcNow, nonce);
        await responder.SendAsync(JsonSerializer.SerializeToUtf8Bytes(correct), second.RemoteEndPoint, stop.Token);
        var result = await query;
        Assert.NotNull(result);
        Assert.Equal(pin, result.Pin);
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
    [Trait("Category", "RequiresIPv4Interface")]
    public async Task LanDiscoveryRetriesLostDatagramAndRejectsWrongSignedIdentity()
    {
        using var cert = TestServerCertificate();
        using var wrong = TestServerCertificate();
        string pin = LabCertificates.Hash(cert), id = LabIdDirectory.IdFromPin(pin);
        var subnet = LabLanDiscovery.GetSubnets().FirstOrDefault() ??
            throw new InvalidOperationException("An active IPv4 interface is required.");
        using var udp = new UdpClient(new IPEndPoint(subnet.Local, 0));
        int port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        async Task Reply()
        {
            // Drop the first valid datagram to exercise a real retransmission.
            var first = await udp.ReceiveAsync(stop.Token);
            Assert.True(LabLanDiscovery.TryParseQuery(first.Buffer, id, out string nonce));
            var second = await udp.ReceiveAsync(stop.Token);
            Assert.Equal(first.RemoteEndPoint, second.RemoteEndPoint);
            Assert.True(LabLanDiscovery.TryParseQuery(second.Buffer, id, out var again));
            Assert.Equal(nonce,again);
            var invalid = LabIdDirectory.CreateLease(wrong,subnet.Local.ToString(),15544,0,
                DateTimeOffset.UtcNow,nonce);
            await udp.SendAsync(JsonSerializer.SerializeToUtf8Bytes(invalid),second.RemoteEndPoint,stop.Token);
            var correct = LabIdDirectory.CreateLease(cert,subnet.Local.ToString(),15544,0,
                DateTimeOffset.UtcNow,nonce);
            await udp.SendAsync(JsonSerializer.SerializeToUtf8Bytes(correct),second.RemoteEndPoint,stop.Token);
        }
        Task reply = Reply();
        try
        {
            var result = await LabLanDiscovery.FindOnTargetsAsync(id,pin,false,[subnet],
                [new IPEndPoint(subnet.Local,port)],stop.Token);
            await reply;
            Assert.NotNull(result);
            Assert.Equal(pin,result.Pin);
        }
        finally { stop.Cancel(); }
    }

    private static byte[] BindingReply(byte[] request)
    {
        byte[] reply = new byte[32];
        request.CopyTo(reply, 0);
        reply[0] = 1; reply[1] = 1; reply[3] = 12;
        reply[21] = 0x20; reply[23] = 8; reply[25] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(26, 2),
            (ushort)(12345 ^ 0x2112));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(28, 4),
            0xC0000201 ^ 0x2112A442);
        return reply;
    }

    [Fact]
    public void StunDiagnosticRequiresExactBindingTransactionAndMappedAddress()
    {
        var request = LabStunBindingProbe.CreateRequest();
        var reply = BindingReply(request);
        Assert.True(LabStunBindingProbe.IsValidReply(reply, request));
        Assert.False(LabStunBindingProbe.IsValidReply(reply, LabStunBindingProbe.CreateRequest()));
        Assert.False(LabStunBindingProbe.IsValidReply(reply[..^1], request));
        Assert.False(LabStunBindingProbe.IsValidReply(reply.Concat(new byte[] { 0 }).ToArray(), request));
        var noMapping = reply.ToArray(); noMapping[21] = 0x21;
        Assert.False(LabStunBindingProbe.IsValidReply(noMapping, request));
        var errorReply = reply.ToArray(); errorReply[1] = 0x11;
        Assert.False(LabStunBindingProbe.IsValidReply(errorReply, request));
        var malformed = reply.ToArray(); malformed[23] = 255;
        Assert.False(LabStunBindingProbe.IsValidReply(malformed, request));
        var zeroPort = reply.ToArray(); zeroPort[26] = 0x21; zeroPort[27] = 0x12;
        Assert.False(LabStunBindingProbe.IsValidReply(zeroPort, request));
    }

    [Fact]
    public async Task StunDiagnosticUsesActualUdpBindingAndHonorsCancellation()
    {
        using var responder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)responder.Client.LocalEndPoint!).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var check = LabStunBindingProbe.CheckAsync("127.0.0.1", port, stop.Token);
        var request = await responder.ReceiveAsync(stop.Token);
        Assert.Equal(20, request.Buffer.Length);
        Assert.Equal(1, request.Buffer[1]);
        await responder.SendAsync(BindingReply(request.Buffer).AsMemory(), request.RemoteEndPoint, stop.Token);
        await check;
        using var cancel = new CancellationTokenSource();
        var pending = LabStunBindingProbe.CheckAsync("127.0.0.1", port, cancel.Token);
        await responder.ReceiveAsync(stop.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public void EnrollmentStateIsExplicitPersistentAndNeverStoresRawCodes()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-enrollment-");
        try
        {
            string path = Path.Combine(folder.FullName, "enrollment.json");
            var now = DateTimeOffset.UtcNow;
            var store = new LabEnrollmentStore(path);
            Assert.Throws<FileNotFoundException>(() => store.Validate());
            store.Initialize();
            Assert.Throws<InvalidOperationException>(() => store.Initialize());
            using var server = TestServerCertificate();
            string pin = LabCertificates.Hash(server);
            string code = store.Issue(now);
            Assert.Equal(32, code.Length);
            Assert.DoesNotContain(code, File.ReadAllText(path), StringComparison.Ordinal);
            Assert.Contains(LabEnrollmentWire.HashCode(code), File.ReadAllText(path));
            Assert.False(store.IsEnrolled(pin));
            Assert.True(store.Redeem(LabEnrollmentWire.Create(server, code, now), now));
            var reopened = new LabEnrollmentStore(path);
            Assert.True(reopened.IsEnrolled(pin));
            Assert.Equal(new[] { pin }, reopened.ListPins());
            Assert.DoesNotContain(code, File.ReadAllText(path), StringComparison.Ordinal);
            Assert.True(reopened.Redeem(LabEnrollmentWire.Create(server, code, now.AddSeconds(1)), now.AddSeconds(1)));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task EnrollmentCodeCanBeConsumedByOnlyOneCertificateAcrossStoreInstances()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-enrollment-");
        try
        {
            string path = Path.Combine(folder.FullName, "enrollment.json");
            var first = new LabEnrollmentStore(path);
            first.Initialize();
            var now = DateTimeOffset.UtcNow;
            string code = first.Issue(now);
            using var a = TestServerCertificate();
            using var b = TestServerCertificate();
            var aProof = LabEnrollmentWire.Create(a, code, now);
            var bProof = LabEnrollmentWire.Create(b, code, now);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> Claim(LabEnrollmentRequest proof)
            {
                await gate.Task;
                return new LabEnrollmentStore(path).Redeem(proof, now);
            }
            var aTask = Task.Run(() => Claim(aProof));
            var bTask = Task.Run(() => Claim(bProof));
            gate.SetResult();
            bool[] result = await Task.WhenAll(aTask, bTask);
            Assert.Single(result, x => x);
            string winner = LabCertificates.Hash(result[0] ? a : b);
            Assert.Equal(new[] { winner }, first.ListPins());
            Assert.True(first.Redeem(result[0] ? aProof : bProof, now));
            Assert.False(first.Redeem(result[0] ? bProof : aProof, now));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void ExpiredForgedOrWrongCodeCannotEnrollAndDoesNotConsumeValidCode()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-enrollment-");
        try
        {
            var store = new LabEnrollmentStore(Path.Combine(folder.FullName, "enrollment.json"));
            store.Initialize();
            var now = DateTimeOffset.UtcNow;
            using var server = TestServerCertificate();
            using var other = TestServerCertificate();
            using var clientOnly = TestServerCertificate(LabCertificates.ClientEku);
            string code = store.Issue(now), second = store.Issue(now);
            var proof = LabEnrollmentWire.Create(server, code, now);
            Assert.Throws<CryptographicException>(() => store.Redeem(proof with { Code = second }, now));
            Assert.Throws<CryptographicException>(() => store.Redeem(proof with {
                Certificate = Convert.ToBase64String(other.RawData) }, now));
            Assert.Throws<CryptographicException>(() => LabEnrollmentWire.Create(clientOnly, code, now));
            Assert.Throws<InvalidDataException>(() => store.Redeem(proof, now.AddSeconds(121)));
            Assert.False(store.Redeem(LabEnrollmentWire.Create(server, new string('0', 32), now), now));
            Assert.True(store.Redeem(proof, now));
            var expired = now.AddMinutes(30);
            Assert.False(store.Redeem(LabEnrollmentWire.Create(other, second, expired), expired));
            Assert.Equal(new[] { LabCertificates.Hash(server) }, store.ListPins());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void RevocationRejectsReplayedEnrollmentAndRemovesLiveDirectoryLease()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-enrollment-");
        try
        {
            var store = new LabEnrollmentStore(Path.Combine(folder.FullName, "enrollment.json"));
            store.Initialize();
            var now = DateTimeOffset.UtcNow;
            using var server = TestServerCertificate();
            using var viewer = TestServerCertificate(LabCertificates.ClientEku);
            string pin = LabCertificates.Hash(server), id = LabIdDirectory.IdFromPin(pin);
            string code = store.Issue(now);
            var proof = LabEnrollmentWire.Create(server, code, now);
            Assert.True(store.Redeem(proof, now));
            var leases = new LabIdLeaseStore(allowPin: store.IsEnrolled);
            var lease = LabIdDirectory.CreateLease(server, "192.168.1.20", 15544, 0, now, externalP2p: true);
            leases.Register(lease, now);
            var box = new LabP2pMailbox(leases);
            string vp = LabP2pWire.Pin(viewer), sid = LabP2pWire.NewSession();
            box.Offer(LabP2pWire.Sign(viewer, "offer", sid, id, vp, false, DirectSdp, now), now);
            Assert.NotNull(box.Poll(LabP2pWire.Sign(server, "poll", LabP2pWire.NewSession(), id, pin, false, "", now), now));
            box.Answer(LabP2pWire.Sign(server, "answer", sid, id, vp, false, DirectSdp, now), now);
            Assert.True(store.Revoke(pin, now));
            Assert.False(store.IsEnrolled(pin));
            Assert.Null(leases.Resolve(id, now));
            Assert.Throws<UnauthorizedAccessException>(() => leases.Register(lease, now));
            Assert.Throws<InvalidOperationException>(() => box.Fetch(LabP2pWire.Sign(viewer, "fetch", sid, id, vp, false, "", now), now));
            Assert.False(store.Redeem(proof, now));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void DamagedEnrollmentStoreFailsClosedAndCannotBeImplicitlyReset()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-enrollment-");
        try
        {
            string path = Path.Combine(folder.FullName, "enrollment.json");
            var store = new LabEnrollmentStore(path);
            store.Initialize();
            var now = DateTimeOffset.UtcNow;
            using var server = TestServerCertificate();
            string code = store.Issue(now), pin = LabCertificates.Hash(server);
            Assert.True(store.Redeem(LabEnrollmentWire.Create(server, code, now), now));
            File.WriteAllText(path, "{invalid");
            Assert.False(store.IsEnrolled(pin));
            Assert.Throws<JsonException>(() => store.Validate());
            Assert.Throws<JsonException>(() => store.Issue(now));
            Assert.Throws<InvalidOperationException>(() => store.Initialize());
            Assert.Throws<JsonException>(() => LabIdDirectoryHost.Create([], builder =>
                builder.Configuration["Directory:EnrollmentStatePath"] = path));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task ManagedEnrollmentHttpsRegistersNewServerAndKeepsStaticPins()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-enrollment-");
        try
        {
            string path = Path.Combine(folder.FullName, "enrollment.json");
            var store = new LabEnrollmentStore(path);
            store.Initialize();
            using var staticServer = TestServerCertificate();
            using var server = TestServerCertificate();
            using var other = TestServerCertificate();
            string staticPin = LabCertificates.Hash(staticServer), pin = LabCertificates.Hash(server);
            string code = store.Issue(DateTimeOffset.UtcNow);
            await using var app = LabIdDirectoryHost.Create([], builder => {
                builder.Configuration["Directory:AllowedServerPins"] = staticPin;
                builder.Configuration["Directory:EnrollmentStatePath"] = path;
                builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(staticServer)));
            });
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await app.StartAsync(stop.Token);
            try
            {
                string url = Assert.Single(app.Urls);
                HttpClientHandler Handler() => new() {
                    AllowAutoRedirect = false, UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, remote, _, _) =>
                        remote is not null && LabCertificates.Hash(remote) == staticPin
                };
                using var directory = new LabIdDirectoryClient(url, Handler());
                using var http = new HttpClient(Handler()) { BaseAddress = new Uri(url) };
                var now = DateTimeOffset.UtcNow;
                var lease = LabIdDirectory.CreateLease(server, "192.168.1.20", 15544, 0, now, externalP2p: true, interactive: true);
                using var denied = await http.PostAsJsonAsync("/v1/leases", lease, stop.Token);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                await directory.RegisterAsync(LabIdDirectory.CreateLease(staticServer, "192.168.1.21", 15544, 0, now), stop.Token);
                await directory.EnrollAsync(server, code, stop.Token);
                await directory.EnrollAsync(server, code, stop.Token); // lost-response retry
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => directory.EnrollAsync(other, code, stop.Token));
                await directory.RegisterAsync(lease, stop.Token);
                Assert.True((await directory.ResolveAsync(LabIdDirectory.IdFromPin(pin), pin, stop.Token)).Interactive);
                Assert.Contains("\"enrollment\":true", await http.GetStringAsync("/health", stop.Token));
                Assert.True(await directory.CheckHealthAsync(stop.Token));
                Assert.Equal(new[] { pin }, new LabEnrollmentStore(path).ListPins());
                Assert.True(store.Revoke(pin, DateTimeOffset.UtcNow));
                await Assert.ThrowsAsync<IOException>(() => directory.ResolveAsync(LabIdDirectory.IdFromPin(pin), pin, stop.Token));
                Assert.Equal(staticPin, (await directory.ResolveAsync(LabIdDirectory.IdFromPin(staticPin), staticPin, stop.Token)).Pin);
                using var noAdmin = await http.PostAsync("/v1/enrollment/issue", null, stop.Token);
                Assert.Equal(HttpStatusCode.NotFound, noAdmin.StatusCode);
            }
            finally { await app.StopAsync(CancellationToken.None); }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void ManagedEnrollmentAndOpenRegistrationCannotBeCombined()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-enrollment-");
        try
        {
            string path = Path.Combine(folder.FullName, "enrollment.json");
            new LabEnrollmentStore(path).Initialize();
            Assert.Throws<InvalidOperationException>(() => LabIdDirectoryHost.Create([], builder => {
                builder.Configuration["Directory:EnrollmentStatePath"] = path;
                builder.Configuration["Directory:AllowOpenRegistration"] = "true";
            }));
        }
        finally { folder.Delete(recursive: true); }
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

    // Independent fixtures generated by Python qrcode, version 1-L, mask 0.
    [Theory]
    [InlineData("1234567897","714B488D673F58750A5F7EA2870010F43E86D6BA15DDB1171BF901BF1B16E7AD")]
    [InlineData("0000000075","F4D52F360F650CC5A2403FDAE9892D160779307A00815A83C77D7AE3E7B66873")]
    [InlineData("0000000000","7FFA417843B5C58CB12A56DEF27D967717D96F02E091625DD8D8754EB95FFEC0")]
    public void NumericQrMatchesIndependentEncoder(string code,string expected)
    {
        var matrix=LabShortIdQr.Encode(code);
        string text=new(Enumerable.Range(0,21).SelectMany(y=>Enumerable.Range(0,21)
            .Select(x=>matrix[y,x]?'1':'0')).ToArray());
        Assert.Equal(expected,Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(text))));
    }


    [Fact]
    public void NumericIdHasNineDataDigitsAndChecksum()
    {
        foreach (int number in new[] { 0, 1, 42, 123456789, 482731596, 999999999 })
        {
            string id = LabShortId.Create(number);
            Assert.Equal(10, id.Length);
            Assert.Equal(number.ToString("D9"), id[..9]);
            Assert.Equal(id, LabShortId.Normalize(LabShortId.Display(id)));
            Assert.Equal(id, LabShortId.Normalize(id[..3] + " " + id[3..6] + " " + id[6..]));
            for (int i = 0; i < id.Length; i++)
            {
                char[] changed = id.ToCharArray();
                changed[i] = changed[i] == '9' ? '0' : (char)(changed[i] + 1);
                Assert.Throws<InvalidDataException>(() => LabShortId.Normalize(new string(changed)));
            }
        }
        Assert.Equal("1234567897", LabShortId.Create(123456789));
        Assert.Equal(new string('A',32), LabShortId.NormalizeTarget(new string('a',32)));
        Assert.Throws<InvalidDataException>(() => LabShortId.Normalize("123456789"));
        Assert.Throws<InvalidDataException>(() => LabShortId.Normalize("１２３４５６７８９０"));
        Assert.Throws<InvalidDataException>(() => LabIdDirectory.NormalizeId(LabShortId.Create(1)));
    }

    [Fact]
    public async Task LedgerSerializesConcurrentAllocationAndRetainsRetiredIdsAndBackups()
    {
        var folder = Directory.CreateTempSubdirectory("tjra-shortid-");
        string path = Path.Combine(folder.FullName, "ids.json");
        try
        {
            var store = new LabShortIdStore(path, () => 7);
            Assert.ThrowsAny<IOException>(() => store.GetOrCreate(new string('A',64)));
            store.Initialize();
            Assert.Throws<InvalidOperationException>(() => store.Initialize());
            string pinA = new string('A',64), pinB = new string('B',64);
            var first = store.GetOrCreate(pinA);
            Assert.Equal("0000000075", first.ShortId);
            Assert.Throws<InvalidOperationException>(() => store.GetOrCreate(pinB));
            int candidate = 6;
            Func<int> next = () => Interlocked.Increment(ref candidate);
            var all = await Task.WhenAll(Enumerable.Range(0,16).Select(i => Task.Run(() =>
                new LabShortIdStore(path,next).GetOrCreate((i+1).ToString("X32") + new string('C',32)))));
            Assert.Equal(16, all.Select(x => x.ShortId).Distinct().Count());
            Assert.DoesNotContain(all, x => x.ShortId == first.ShortId);
            var repeated = await Task.WhenAll(Enumerable.Range(0,8).Select(_ => Task.Run(() =>
                new LabShortIdStore(path,next).GetOrCreate(pinB))));
            Assert.Single(repeated.Distinct());
            Assert.Equal(first, new LabShortIdStore(path).Find(first.ShortId));
            Assert.Equal(first, store.Find(first.CanonicalId));
            string backup = Path.Combine(folder.FullName,"backup.json");
            store.Backup(backup);
            Assert.Equal(first,new LabShortIdStore(backup).Find(first.ShortId));
            Assert.ThrowsAny<IOException>(() => store.Backup(backup));
            Assert.Throws<InvalidOperationException>(() => store.RestoreMissing(backup));
            File.WriteAllText(path,"{");
            Assert.Throws<JsonException>(() => store.GetOrCreate(pinA));
            Assert.Throws<JsonException>(() => store.Find(first.ShortId));
            Assert.Throws<InvalidOperationException>(() => store.RestoreMissing(backup));
            File.Delete(path);
            Assert.ThrowsAny<IOException>(() => store.GetOrCreate(pinA));
            store.RestoreMissing(backup);
            Assert.Equal(first,store.Find(first.ShortId));
            Assert.Equal(repeated[0],store.Find(repeated[0].ShortId));
            Assert.Throws<InvalidOperationException>(() => store.RestoreMissing(backup));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task ShortIdHttpsResolutionPreservesSignedIdentityAndLegacyCompatibility()
    {
        using var cert = TestServerCertificate();
        using var other = TestServerCertificate();
        string pin = LabCertificates.Hash(cert);
        var folder = Directory.CreateTempSubdirectory("tjra-shortid-https-");
        string path = Path.Combine(folder.FullName,"ids.json");
        new LabShortIdStore(path).Initialize();
        try
        {
            await using var app = LabIdDirectoryHost.Create([], builder =>
            {
                builder.Configuration["Directory:AllowedServerPins"] = pin;
                builder.Configuration["Directory:ShortIdStatePath"] = path;
                builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback,0,l => l.UseHttps(cert)));
            });
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await app.StartAsync(stop.Token);
            try
            {
                string url = Assert.Single(app.Urls);
                using var handler = new HttpClientHandler {
                    AllowAutoRedirect = false, UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, remote, _, _) => remote is not null && LabCertificates.Hash(remote) == pin
                };
                using var directory = new LabIdDirectoryClient(url,handler);
                var now = DateTimeOffset.UtcNow;
                var lease = LabIdDirectory.CreateLease(cert,"192.168.1.20",15544,15545,now,externalP2p:true);
                string? alias = await directory.RegisterAsync(lease,stop.Token);
                Assert.NotNull(alias);
                var canonical = LabIdDirectory.IdFromPin(pin);
                var byShort = await directory.ResolveAsync(LabShortId.Display(alias),pin,stop.Token);
                var byFull = await directory.ResolveAsync(canonical,pin,stop.Token);
                Assert.Equal(byFull,byShort);
                Assert.Equal(alias,(await directory.LookupShortIdAsync(canonical,pin,stop.Token))!.ShortId);
                await Assert.ThrowsAsync<CryptographicException>(() => directory.ResolveAsync(alias,LabCertificates.Hash(other),stop.Token));
                var wrong = LabIdDirectory.CreateLease(other,"192.168.1.21",15544,0,now);
                var denied = await Assert.ThrowsAsync<HttpRequestException>(() => directory.RegisterAsync(wrong,stop.Token));
                Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
                Assert.Null(new LabShortIdStore(path).Find(LabIdDirectory.IdFromPin(LabCertificates.Hash(other))));
                await directory.RegisterAsync(LabIdDirectory.CreateLease(cert,"192.168.1.20",15544,15545,now,offline:true,externalP2p:true),stop.Token);
                Assert.Null(await directory.LookupShortIdAsync(alias,pin,stop.Token));
                Assert.Equal(alias,new LabShortIdStore(path).GetOrCreate(pin).ShortId);
                using var http = new HttpClient(handler,disposeHandler:false) { BaseAddress=new Uri(url) };
                using var health = await http.GetAsync("/health",stop.Token);
                Assert.Equal(HttpStatusCode.OK,health.StatusCode);
                using var healthBody = JsonDocument.Parse(await health.Content.ReadAsStringAsync(stop.Token));
                Assert.True(healthBody.RootElement.GetProperty("shortIds").GetBoolean());
                string invalid = alias[..9] + (alias[^1]=='9'?'0':(char)(alias[^1]+1));
                using var bad = await http.GetAsync("/v1/short-ids/"+invalid,stop.Token);
                Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                bool limited=false;
                for(int i=0;i<125;i++)
                {
                    using var lookup=await http.GetAsync("/v1/short-ids/"+alias,stop.Token);
                    if((int)lookup.StatusCode==429){limited=true;break;}
                    Assert.Equal(HttpStatusCode.NotFound,lookup.StatusCode); // withdrawn lease
                }
                Assert.True(limited);
                using var legacyLookup=await http.GetAsync("/v1/leases/"+canonical,stop.Token);
                Assert.Equal(HttpStatusCode.NotFound,legacyLookup.StatusCode); // separate budget, no 429
            }
            finally { await app.StopAsync(CancellationToken.None); }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task AutomaticEnrollmentRequiresSignedLeasePersistsAliasAndHonorsRevocation()
    {
        using var cert=TestServerCertificate();
        using var other=TestServerCertificate();
        string pin=LabCertificates.Hash(cert);
        var folder=Directory.CreateTempSubdirectory("tjra-auto-enroll-");
        string enrollmentPath=Path.Combine(folder.FullName,"enrollment.json");
        string aliasPath=Path.Combine(folder.FullName,"short-ids.json");
        var state=new LabEnrollmentStore(enrollmentPath);
        state.Initialize();
        new LabShortIdStore(aliasPath).Initialize();
        try
        {
            await using var app=LabIdDirectoryHost.Create([],builder=>{
                builder.Configuration["Directory:EnrollmentStatePath"]=enrollmentPath;
                builder.Configuration["Directory:ShortIdStatePath"]=aliasPath;
                builder.Configuration["Directory:AutoEnrollment"]="true";
                builder.WebHost.ConfigureKestrel(o=>o.Listen(IPAddress.Loopback,0,l=>l.UseHttps(cert)));
            });
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await app.StartAsync(stop.Token);
            try
            {
                using var handler=new HttpClientHandler {
                    AllowAutoRedirect=false,UseProxy=false,
                    ServerCertificateCustomValidationCallback=(_,remote,_,_)=>remote is not null&&LabCertificates.Hash(remote)==pin
                };
                using var client=new LabIdDirectoryClient(Assert.Single(app.Urls),handler);
                var now=DateTimeOffset.UtcNow;
                var lease=LabIdDirectory.CreateLease(cert,"192.168.1.20",15544,0,now,externalP2p:true,interactive:true);
                var forged=LabIdDirectory.CreateLease(other,"192.168.1.21",15544,0,now) with {Signature=lease.Signature};
                var bad=await Assert.ThrowsAsync<HttpRequestException>(()=>client.RegisterAsync(forged,stop.Token));
                Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                Assert.Empty(state.ListPins());
                var alias=await client.RegisterAsync(lease,stop.Token);
                Assert.NotNull(alias);
                Assert.True(new LabEnrollmentStore(enrollmentPath).IsEnrolled(pin));
                Assert.Equal(pin,(await client.ResolveAsync(alias,pin,stop.Token))!.Pin);
                Assert.Equal(alias,new LabShortIdStore(aliasPath).GetOrCreate(pin).ShortId);
                Assert.True(state.Revoke(pin,now));
                Assert.Null(await client.LookupShortIdAsync(alias,pin,stop.Token));
                await Assert.ThrowsAsync<IOException>(()=>client.ResolveAsync(alias,pin,stop.Token));
                var denied=await Assert.ThrowsAsync<HttpRequestException>(()=>client.RegisterAsync(lease,stop.Token));
                Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
                Assert.False(new LabEnrollmentStore(enrollmentPath).TryAutoEnroll(lease,now));
                Assert.Empty(state.ListPins());
                var code=state.Issue(now);
                await client.EnrollAsync(cert,code,stop.Token);
                var fresh=LabIdDirectory.CreateLease(cert,"192.168.1.20",15544,0,now.AddSeconds(1),externalP2p:true,interactive:true);
                Assert.Equal(alias,await client.RegisterAsync(fresh,stop.Token));
            }
            finally {await app.StopAsync(CancellationToken.None);}
        }
        finally {folder.Delete(true);}
    }
}
