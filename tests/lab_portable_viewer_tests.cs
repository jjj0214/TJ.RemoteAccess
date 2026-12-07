// SPDX-License-Identifier: GPL-2.0-or-later
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TJ.RemoteAccess.Lab;
using TJ.RemoteAccess.Portable;
using Xunit;

public sealed class PortableViewerTests
{
    private static X509Certificate2 Certificate()
    {
        using var rsa=RSA.Create(2048);
        var request=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new(LabCertificates.ServerEku)},true));
        using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx,"fixture"),"fixture",X509KeyStorageFlags.UserKeySet);
    }
    private static SslServerAuthenticationOptions Options(X509Certificate2 cert)=>new(){
        ServerCertificate=cert,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
        ApplicationProtocols=LabWire.HealthProtocols(display:true)};
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortableSessionUsesPinnedTlsAndServerGrantedRole(bool control)
    {
        using var cert=Certificate();
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server=Task.Run(async()=>{
            using var tcp=await listener.AcceptTcpClientAsync(stop.Token);
            using var ssl=new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsServerAsync(Options(cert),stop.Token);
            var login=await LabWire.ReadAsync(ssl,stop.Token);
            Assert.Equal(LabMessage.PasswordLogin,login.Type);
            Assert.Equal("test-password",LabWire.ParsePasswordLogin(login.Payload));
            var hello=await LabWire.ReadAsync(ssl,stop.Token);
            Assert.Equal(LabMessage.Hello,hello.Type);
            Assert.Equal(control?new byte[]{1}:new byte[]{1,1},hello.Payload);
            using var writer=new SemaphoreSlim(1);
            await LabWire.WriteAsync(ssl,writer,LabMessage.Welcome,LabWire.Welcome(
                new LabWelcome(control?LabRole.Controller:LabRole.ViewOnly,1,1,0,0)),stop.Token);
            byte[] png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADUlEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC");
            var snapshot=new LabDisplaySnapshot(1,1,[new LabDisplayTile([0,0,0],png)]);
            foreach(var body in LabDisplayWire.Batches(1,snapshot,null))
                await LabWire.WriteAsync(ssl,writer,LabMessage.DisplayTiles,body,stop.Token);
            var message=await LabWire.ReadAsync(ssl,stop.Token);
            Assert.Equal(control?LabMessage.DisplayOptions:LabMessage.RefreshFrame,message.Type);
            if(control)
            {
                Assert.Equal(LabDisplayMode.SharpText,LabDisplaySettings.Parse(message.Payload).Mode);
                var key=await LabWire.ReadAsync(ssl,stop.Token);
                Assert.Equal(LabMessage.Key,key.Type);
                Assert.Equal(((ushort)65,true),LabWire.ParseKey(key.Payload));
            }
            ready.TrySetResult();
        },stop.Token);
        await using var session=await ViewerSession.ConnectAsync("127.0.0.1",
            ((IPEndPoint)listener.LocalEndpoint).Port,LabCertificates.Hash(cert),"test-password",control,stop.Token);
        Assert.Equal(control,session.CanControl);
        Assert.True(session.SupportsLossless);
        var update=await session.ReadUpdateAsync(stop.Token);
        Assert.True(update.KeyFrame);
        Assert.Equal(1,update.Width);
        Assert.Equal(1,Assert.Single(update.Tiles).Width);
        if(control)
        {
            await session.SetQualityAsync(DisplayPreset.SharpText,90,8,stop.Token);
            await session.SendKeyAsync(65,true,stop.Token);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(()=>{_ = session.SendKeyAsync(65,true);});
            await session.RefreshAsync(stop.Token);
        }
        await server.WaitAsync(stop.Token);
        Assert.True(ready.Task.IsCompletedSuccessfully);
    }
    [Fact]
    public async Task WrongPinNeverReachesPasswordExchange()
    {
        using var cert=Certificate();
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        bool loginSeen=false;
        var server=Task.Run(async()=>{
            using var tcp=await listener.AcceptTcpClientAsync(stop.Token);
            using var ssl=new SslStream(tcp.GetStream());
            try
            {
                await ssl.AuthenticateAsServerAsync(Options(cert),stop.Token);
                var message=await LabWire.ReadAsync(ssl,stop.Token);
                loginSeen=message.Type==LabMessage.PasswordLogin;
            }
            catch(Exception e)when(e is AuthenticationException or IOException){}
        },stop.Token);
        await Assert.ThrowsAnyAsync<AuthenticationException>(async()=>{
            await using var session=await ViewerSession.ConnectAsync("127.0.0.1",
                ((IPEndPoint)listener.LocalEndpoint).Port,new string('0',64),"test-password",false,stop.Token);
        });
        await server.WaitAsync(stop.Token);
        Assert.False(loginSeen);
    }

    [Fact]
    public void BalancedAdaptationIsBoundedAndLosslessIsNotDowngraded()
    {
        var store=new LabSharedFrameStore();
        var balanced=new LabDisplaySettings(LabDisplayMode.Balanced,85,10);
        store.Configure(balanced);
        for(int i=0;i<3;i++)store.ObserveControllerWrite(balanced,300);
        Assert.Equal(80,store.Quality);Assert.Equal(8,store.FramesPerSecond);
        for(int i=0;i<8;i++)store.ObserveControllerWrite(balanced,10);
        Assert.Equal(85,store.Quality);Assert.Equal(9,store.FramesPerSecond);
        for(int i=0;i<100;i++)store.ObserveControllerWrite(balanced,5000);
        Assert.Equal(45,store.Quality);Assert.Equal(2,store.FramesPerSecond);
        var sharp=LabDisplaySettings.Sharp;store.Configure(sharp);
        for(int i=0;i<100;i++)
        {
            store.ObserveControllerWrite(balanced,5000);
            store.ObserveControllerWrite(sharp,5000);
        }
        Assert.Equal(sharp,store.EffectiveSettings);
    }

    [Fact]
    public void PerformancePresetAlsoAdaptsAndReturnsToRequestedCeiling()
    {
        var store=new LabSharedFrameStore();
        var fast=new LabDisplaySettings(LabDisplayMode.Performance,65,20);
        store.Configure(fast);
        for(int i=0;i<3;i++)store.ObserveControllerWrite(fast,250);
        Assert.Equal(60,store.Quality);Assert.Equal(18,store.FramesPerSecond);
        for(int i=0;i<16;i++)store.ObserveControllerWrite(fast,10);
        Assert.Equal(65,store.Quality);Assert.Equal(20,store.FramesPerSecond);
        Assert.Equal(LabDisplayMode.Performance,store.EffectiveSettings.Mode);
    }
}
