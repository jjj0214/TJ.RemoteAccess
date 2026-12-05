// SPDX-License-Identifier: GPL-2.0-or-later
// Run the production .NET connection path and actual native carrier processes.
// All test traffic stays on this host; no external STUN, desktop or firewall changes.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using TJ.RemoteAccess.Lab;
using Xunit;

public class LabP2pIntegrationTests
{
    private static X509Certificate2 Certificate(string eku)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(eku) }, true));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,true));
        using var original = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2),
            DateTimeOffset.UtcNow.AddHours(2));
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        byte[] pfx = original.Export(X509ContentType.Pfx,password);
        try { return X509CertificateLoader.LoadPkcs12(pfx,password,X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    // Minimal RFC 8489 binding responder for this local integration fixture.
    // It is not a deployable service; no relay, public listener or forwarding.
    private sealed class LocalStun : IAsyncDisposable
    {
        private readonly UdpClient _udp;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public string Url { get; }
        private int _requests;
        public int Requests => Volatile.Read(ref _requests);
        internal LocalStun(IPAddress local)
        {
            _udp = new UdpClient(new IPEndPoint(local,0));
            var bound=(IPEndPoint)_udp.Client.LocalEndPoint!;
            Url = $"stun:{bound.Address}:{bound.Port}";
            _loop=Respond();
        }
        private async Task Respond()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var request=await _udp.ReceiveAsync(_stop.Token);
                    byte[] b=request.Buffer;
                    if (b.Length<20 || BinaryPrimitives.ReadUInt16BigEndian(b)!=1 ||
                        BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(4))!=0x2112A442u ||
                        BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(2))!=b.Length-20)
                        continue;
                    var response=new byte[32];
                    BinaryPrimitives.WriteUInt16BigEndian(response,0x0101);
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2),12);
                    b.AsSpan(4,16).CopyTo(response.AsSpan(4));
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(20),0x0020);
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(22),8);
                    response[25]=1;
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(26),
                        (ushort)(request.RemoteEndPoint.Port^0x2112));
                    var ip=request.RemoteEndPoint.Address.MapToIPv4().GetAddressBytes();
                    for(int i=0;i<4;i++) response[28+i]=(byte)(ip[i]^response[4+i]);
                    await _udp.SendAsync(response,request.RemoteEndPoint,_stop.Token);
                    Interlocked.Increment(ref _requests);
                }
            }
            catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
            catch(ObjectDisposedException) when(_stop.IsCancellationRequested) { }
        }
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _udp.Dispose();
            try { await _loop; } finally { _stop.Dispose(); }
        }
    }

    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, 1, false)]
    [InlineData(false, 2, false)]
    [InlineData(false, 1, true)]
    public async Task ActualCarrierSignedRendezvousPinnedTlsAndDataIntegrity(bool passwordMode, int interactiveAuth, bool soak)
    // Local CI uses the existing signed carrier negotiation for all four cases.
    // Public-candidate filtering and signed Interactive capability are tested separately.
    // Cases 1 and 2 run the real pre-admission protocol inside pinned mutual TLS.
    {
        Assert.True(LabP2pPipe.IsAvailable,"Actual production carrier must be installed in test output.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(soak ? 240 : 110));
        var stop=deadline.Token;
        var subnet=LabLanDiscovery.GetSubnets().FirstOrDefault() ??
            throw new InvalidOperationException("Integration requires an active IPv4 interface.");
        await using var stun = new LocalStun(subnet.Local);
        using var server=Certificate("1.3.6.1.5.5.7.3.1");
        using var viewer=interactiveAuth == 0 ? Certificate("1.3.6.1.5.5.7.3.2") :
            LabP2pConnect.CreateViewerIdentity(interactive: true);
        string pin=LabP2pWire.Pin(server), id=LabIdDirectory.IdFromPin(pin);
        string viewerPin=LabP2pWire.Pin(viewer);
        await using var host=LabIdDirectoryHost.Create(Array.Empty<string>(),builder =>
        {
            builder.Configuration["Directory:AllowedServerPins"]=pin;
            builder.WebHost.ConfigureKestrel(o=>o.Listen(IPAddress.Loopback,0,l=>l.UseHttps(server)));
        });
        await host.StartAsync(stop);
        string url=Assert.Single(host.Urls);
        HttpClientHandler Handler()=>new()
        {
            UseProxy=false,AllowAutoRedirect=false,
            ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert is not null &&
                LabP2pWire.Pin(cert)==pin
        };
        using var directory=new LabIdDirectoryClient(url,Handler());
        await directory.RegisterAsync(LabIdDirectory.CreateLease(server,subnet.Local.ToString(),
            15544,15545,DateTimeOffset.UtcNow,externalP2p:true),stop);
        Assert.True((await directory.ResolveAsync(id,pin,stop)).ExternalP2p);
        byte[] outgoing=RandomNumberGenerator.GetBytes(1024*1024+37);
        byte[] returning=RandomNumberGenerator.GetBytes(1024*1024+53);
        var complete=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted=new TaskCompletionSource<LabP2pSignal>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker=LabP2pConnect.PollAsync(url,stun.Url,server,
            (offer,_)=>Task.FromResult(offer.ViewerPin==viewerPin && offer.Password==passwordMode),
            async (pipe,offer,token)=>
            {
                try
                {
                    accepted.TrySetResult(offer);
                    using var tls=new SslStream(pipe,leaveInnerStreamOpen:true,
                        (_,remote,_,_)=>passwordMode || remote is not null &&
                            Convert.ToHexString(SHA256.HashData(remote.GetRawCertData()))==viewerPin);
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate=server,ClientCertificateRequired=!passwordMode,
                        ApplicationProtocols=LabWire.HealthProtocols(),
                        EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                        CertificateRevocationCheckMode=X509RevocationMode.NoCheck
                    },token);
                    if (interactiveAuth != 0)
                    {
                        var admission = await LabInteractiveAuth.AuthenticateServerAsync(tls,
                            interactiveAuth == 2,
                            (decision, _) => {
                                Assert.Equal(1,interactiveAuth); // password-only must not invoke local approval
                                decision.TryLocal(LabRole.ViewOnly);
                            },
                            candidate => candidate == "test-123456" ?
                                new LabInteractiveGrant(LabRole.Controller, "test-verifier") : null,
                            token,passwordRequired:interactiveAuth==2);
                        Assert.Equal(interactiveAuth == 1 ? LabRole.ViewOnly : LabRole.Controller,
                            admission.Grant.Role);
                        Assert.Equal(interactiveAuth == 1 ? null : "test-verifier", admission.Grant.PasswordVerifier);
                        Assert.Equal(LabMessage.Hello, admission.Hello.Type);
                        Assert.Equal(new byte[] { LabWire.Version }, admission.Hello.Payload);
                    }
                    byte[] received=new byte[outgoing.Length];
                    await tls.ReadExactlyAsync(received,token);
                    Assert.Equal(outgoing,received);
                    await tls.WriteAsync(returning,token);
                    await tls.FlushAsync(token);
                    if (soak)
                    {
                        Assert.Equal(LabWire.HealthProtocol,tls.NegotiatedApplicationProtocol);
                        using var writer=new SemaphoreSlim(1);
                        // Exceed the 65/75/85-second negotiation budgets AND
                        // the reported 68/90-second disconnect durations.
                        for (int i=0;i<21;i++)
                        {
                            var beat=await LabWire.ReadSessionAsync(tls,token,LabWire.MaxControlPacketBytes);
                            Assert.Equal(LabMessage.KeepAlive,beat.Type);
                            Assert.Equal(8,beat.Payload.Length);
                            await LabWire.WriteAsync(tls,writer,LabMessage.KeepAlive,beat.Payload,token);
                            await LabWire.WriteAsync(tls,writer,LabMessage.JpegFrame,returning.AsMemory(0,32768),token);
                        }
                    }
                    // Keep the stream alive until peer confirms receipt (no TLS close race).
                    var ack=new byte[1];
                    await tls.ReadExactlyAsync(ack,token);
                    Assert.Equal((byte)0xAC,ack[0]);
                    complete.TrySetResult();
                }
                catch(Exception ex) { complete.TrySetException(ex); throw; }
            },_=>{},stop,Handler());
        try
        {
            using var pipe=await LabP2pConnect.ConnectAsync(url,stun.Url,id,pin,viewer,
                passwordMode,stop,Handler());
            using var tls=new SslStream(pipe,leaveInnerStreamOpen:true,
                (_,remote,_,_)=>remote is not null &&
                    Convert.ToHexString(SHA256.HashData(remote.GetRawCertData()))==pin);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost="localhost",
                ClientCertificates=passwordMode?null:new X509CertificateCollection { viewer },
                ApplicationProtocols=LabWire.HealthProtocols(),
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck
            },stop);
            if (interactiveAuth != 0)
            {
                using var writes = new SemaphoreSlim(1, 1);
                await LabWire.WriteAsync(tls, writes, LabMessage.InteractiveStart, ReadOnlyMemory<byte>.Empty, stop);
                var challenge = await LabWire.ReadAsync(tls, stop, LabWire.MaxControlPacketBytes);
                Assert.Equal(LabMessage.InteractiveChallenge, challenge.Type);
                Assert.Equal(new byte[] { interactiveAuth == 2 ? (byte)1 : (byte)0 }, challenge.Payload);
                if (interactiveAuth == 2)
                {
                    await LabWire.WriteAsync(tls, writes, LabMessage.PasswordLogin, LabWire.PasswordLogin("wrong1"), stop);
                    var retry = await LabWire.ReadAsync(tls, stop, LabWire.MaxControlPacketBytes);
                    Assert.Equal(LabMessage.InteractiveResult, retry.Type);
                    Assert.Equal(new byte[] { LabInteractiveAuth.Retry }, retry.Payload);
                    await LabWire.WriteAsync(tls, writes, LabMessage.PasswordLogin, LabWire.PasswordLogin("test-123456"), stop);
                }
                var grant = await LabWire.ReadAsync(tls, stop, LabWire.MaxControlPacketBytes);
                Assert.Equal(LabMessage.InteractiveResult, grant.Type);
                Assert.Equal(new byte[] { LabInteractiveAuth.Accept }, grant.Payload);
                await LabWire.WriteAsync(tls, writes, LabMessage.Hello, new byte[] { LabWire.Version }, stop);
            }
            await tls.WriteAsync(outgoing,stop);
            await tls.FlushAsync(stop);
            byte[] received=new byte[returning.Length];
            await tls.ReadExactlyAsync(received,stop);
            Assert.Equal(returning,received);
            if (soak)
            {
                Assert.Equal(LabWire.HealthProtocol,tls.NegotiatedApplicationProtocol);
                using var writer=new SemaphoreSlim(1);
                var health=new LabSessionHealth(true);
                for (int i=0;i<21;i++)
                {
                    await Task.Delay(LabWire.HeartbeatInterval,stop);
                    await LabWire.WriteAsync(tls,writer,LabMessage.KeepAlive,health.Ping(),stop);
                    var echo=await LabWire.ReadSessionAsync(tls,stop);
                    Assert.Equal(LabMessage.KeepAlive,echo.Type);
                    health.Received();
                    Assert.True(health.AcceptEcho(echo.Payload));
                    var frame=await LabWire.ReadSessionAsync(tls,stop);
                    Assert.Equal(LabMessage.JpegFrame,frame.Type);
                    Assert.Equal(returning[..32768],frame.Payload);
                    health.Received();
                }
                Assert.Equal("Healthy",health.State);
                Assert.True(health.RttMs>=0);
            }
            await tls.WriteAsync(new byte[]{0xAC},stop);
            await tls.FlushAsync(stop);
            await complete.Task.WaitAsync(stop);
            Assert.Equal(id,(await accepted.Task.WaitAsync(stop)).ServerId);
            Assert.True(stun.Requests>0,"The real carrier must perform local STUN binding.");
        }
        finally
        {
            deadline.Cancel();
            await worker.WaitAsync(TimeSpan.FromSeconds(10));
            await host.StopAsync(CancellationToken.None);
        }
    }
}
