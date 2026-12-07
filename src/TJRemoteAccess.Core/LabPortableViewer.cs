// SPDX-License-Identifier: GPL-2.0-or-later
// Platform-neutral native Viewer session. No Windows UI, certificate store, or process dependency.
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TJ.RemoteAccess.Lab;

namespace TJ.RemoteAccess.Portable;

public enum DisplayPreset : byte { Performance, Balanced, SharpText, Lossless }
public sealed record DisplayTile(int X, int Y, int Width, int Height, ReadOnlyMemory<byte> Png);
public sealed record DisplayUpdate(int Width, int Height, bool KeyFrame,
    ReadOnlyMemory<byte> Jpeg, IReadOnlyList<DisplayTile> Tiles);

// Consume updates in order. A tile delta is relative to the preceding complete
// update; UI implementations must compose before discarding any rendered frame.
public sealed class ViewerSession : IAsyncDisposable
{
    private readonly TcpClient tcp;
    private readonly SslStream tls;
    private readonly SemaphoreSlim writer = new(1,1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly LabDisplayWire.Receiver receiver = new();
    private readonly LabSessionHealth health;
    private readonly Task heartbeat;
    private int reading, closed, disposed;
    public int DesktopWidth { get; }
    public int DesktopHeight { get; }
    public bool CanControl { get; }
    public bool SupportsLossless { get; }
    private ViewerSession(TcpClient tcp, SslStream tls, LabWelcome welcome)
    {
        this.tcp=tcp;this.tls=tls;
        DesktopWidth=welcome.Width;DesktopHeight=welcome.Height;
        CanControl=welcome.Role==LabRole.Controller;
        SupportsLossless=tls.NegotiatedApplicationProtocol==LabWire.DisplayProtocol;
        health=new LabSessionHealth(LabWire.HasHeartbeat(tls.NegotiatedApplicationProtocol));
        heartbeat=HeartbeatAsync();
    }

    // The 64-digit pin must come from the Server owner through a trusted
    // channel. No trust-on-first-use, automatic retry, or password storage.
    public static async Task<ViewerSession> ConnectAsync(string host,int passwordPort,
        string serverSha256,string password,bool requestControl=false,CancellationToken stop=default)
    {
        if(serverSha256 is null || serverSha256.Length!=64)
            throw new ArgumentException("An independently verified server SHA-256 pin is required.");
        byte[] expected=Convert.FromHexString(serverSha256);
        if(!LabWire.ValidPassword(password))throw new ArgumentException("Invalid password.");
        var tcp=new TcpClient();
        SslStream? tls=null;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await tcp.ConnectAsync(host,passwordPort,deadline.Token).ConfigureAwait(false);
            tcp.NoDelay=true;
            tls=new SslStream(tcp.GetStream(),false,(_,cert,_,_)=>ValidatePin(cert,expected));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{
                TargetHost=host,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                ApplicationProtocols=LabWire.HealthProtocols(display:true),
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck
            },deadline.Token).ConfigureAwait(false);
            using var loginWriter=new SemaphoreSlim(1,1);
            byte[] secret=LabWire.PasswordLogin(password);
            try{await LabWire.WriteAsync(tls,loginWriter,LabMessage.PasswordLogin,secret,deadline.Token).ConfigureAwait(false);}
            finally{CryptographicOperations.ZeroMemory(secret);}
            byte[] hello=requestControl?[LabWire.Version]:[LabWire.Version,1];
            await LabWire.WriteAsync(tls,loginWriter,LabMessage.Hello,hello,deadline.Token).ConfigureAwait(false);
            var packet=await LabWire.ReadSessionAsync(tls,deadline.Token,LabWire.MaxControlPacketBytes).ConfigureAwait(false);
            LabWire.ThrowIfProtectedDesktopStatus(packet,tls.NegotiatedApplicationProtocol);
            if(packet.Type!=LabMessage.Welcome)throw new AuthenticationException("Server did not admit the Viewer.");
            var welcome=LabWire.ParseWelcome(packet.Payload);
            if(!requestControl&&welcome.Role!=LabRole.ViewOnly)throw new AuthenticationException("Unexpected control role.");
            return new ViewerSession(tcp,tls,welcome);
        }
        catch{tls?.Dispose();tcp.Dispose();throw;}
    }
    private static bool ValidatePin(X509Certificate? raw,byte[] expected)
    {
        if(raw is null)return false;
        try
        {
            using var cert=new X509Certificate2(raw);
            return DateTime.UtcNow>=cert.NotBefore.ToUniversalTime()&&DateTime.UtcNow<=cert.NotAfter.ToUniversalTime()&&
                cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e=>e.EnhancedKeyUsages.Cast<Oid>()
                .Any(o=>o.Value=="1.3.6.1.5.5.7.3.1"))&&
                CryptographicOperations.FixedTimeEquals(expected,SHA256.HashData(cert.RawData));
        }
        catch(CryptographicException){return false;}
    }
    private void Close()
    {
        if(Interlocked.Exchange(ref closed,1)!=0)return;
        lifetime.Cancel();
        try{tls.Dispose();}finally{tcp.Dispose();}
    }
    private void EnsureOpen()
    {
        if(Volatile.Read(ref closed)!=0)throw new ObjectDisposedException(nameof(ViewerSession));
    }
    private async Task HeartbeatAsync()
    {
        try
        {
            while(!lifetime.IsCancellationRequested)
            {
                await Task.Delay(LabWire.HeartbeatInterval,lifetime.Token).ConfigureAwait(false);
                await LabWire.WriteAsync(tls,writer,LabMessage.KeepAlive,
                    health.Negotiated?health.Ping():Array.Empty<byte>(),lifetime.Token).ConfigureAwait(false);
            }
        }
        catch(Exception e)when(e is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or SocketException){Close();}
    }
    public async Task<DisplayUpdate> ReadUpdateAsync(CancellationToken stop=default)
    {
        EnsureOpen();
        if(Interlocked.CompareExchange(ref reading,1,0)!=0)throw new InvalidOperationException("Only one receive loop is supported.");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop,lifetime.Token);
        try
        {
            while(true)
            {
                var packet=await LabWire.ReadSessionAsync(tls,linked.Token).ConfigureAwait(false);
                health.Received();
                LabWire.ThrowIfProtectedDesktopStatus(packet,tls.NegotiatedApplicationProtocol);
                if(packet.Type==LabMessage.KeepAlive)
                {
                    if(health.Negotiated?!health.AcceptEcho(packet.Payload):packet.Payload.Length!=0)
                        throw new InvalidDataException("Invalid heartbeat.");
                    continue;
                }
                if(packet.Type==LabMessage.JpegFrame)
                {
                    receiver.Reset();
                    var size=LabDisplayWire.JpegSize(packet.Payload);
                    return new DisplayUpdate(size.Width,size.Height,true,packet.Payload,Array.Empty<DisplayTile>());
                }
                if(packet.Type!=LabMessage.DisplayTiles||!SupportsLossless)
                    throw new InvalidDataException("Unsupported server message.");
                var update=receiver.Accept(packet.Payload);
                if(update is null)continue;
                return new DisplayUpdate(update.Width,update.Height,update.Key,ReadOnlyMemory<byte>.Empty,
                    update.Tiles.Select(pair=>{
                        var b=LabDisplayWire.Bounds(update.Width,update.Height,pair.Key);
                        return new DisplayTile(b.X,b.Y,b.Width,b.Height,pair.Value);
                    }).ToArray());
            }
        }
        catch{Close();throw;}
        finally{Volatile.Write(ref reading,0);}
    }
    private async Task SendAsync(LabMessage type,byte[] data,CancellationToken stop)
    {
        EnsureOpen();
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop,lifetime.Token);
        try{await LabWire.WriteAsync(tls,writer,type,data,linked.Token).ConfigureAwait(false);}
        catch{Close();throw;}
    }
    private void RequireControl()
    {
        if(!CanControl)throw new InvalidOperationException("The Server granted view-only access.");
    }
    public Task RefreshAsync(CancellationToken stop=default)=>SendAsync(LabMessage.RefreshFrame,[],stop);
    public Task SetQualityAsync(DisplayPreset preset,byte quality,byte fps,CancellationToken stop=default)
    {
        RequireControl();
        var settings=new LabDisplaySettings((LabDisplayMode)preset,quality,fps);
        byte[] body=settings.Encode();
        return SupportsLossless?SendAsync(LabMessage.DisplayOptions,body,stop):
            SendAsync(LabMessage.CaptureOptions,LabWire.CaptureSettings(quality,fps),stop);
    }
    public Task SendKeyAsync(ushort key,bool pressed,CancellationToken stop=default)
    {
        RequireControl();
        if(key is <1 or >254)throw new ArgumentOutOfRangeException(nameof(key));
        return SendAsync(LabMessage.Key,LabWire.Key(key,pressed),stop);
    }
    public Task SendPointerAsync(ushort x,ushort y,byte buttons,CancellationToken stop=default)
    {
        RequireControl();return SendAsync(LabMessage.Pointer,LabWire.Pointer(x,y,buttons),stop);
    }
    public Task SendWheelAsync(short delta,CancellationToken stop=default)
    {
        RequireControl();return SendAsync(LabMessage.Wheel,LabWire.Wheel(delta),stop);
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        Close();
        await heartbeat.ConfigureAwait(false);
        // In-flight application operations may still unwind using these
        // synchronization objects. They are managed-only and left to GC.
    }
}
