// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class LabRfbProtocolTests
{
    [Fact]
    public void VncChallengeUsesStandardBitReversedDesKey()
    {
        byte[] challenge=Enumerable.Range(0,16).Select(i=>(byte)i).ToArray();
        Assert.Equal("657F4B6AD8A6C7DEF5AB601A06AFE768",
            Convert.ToHexString(LabRfbProtocol.ChallengeResponse("Abcd2345",challenge)));
        string temporary=LabRfbProtocol.TemporaryPassword();
        Assert.Equal(8,temporary.Length);
        Assert.Equal(16,LabRfbProtocol.ChallengeResponse(temporary,challenge).Length);
    }

    [Fact]
    public void PixelFormatAndRawRectangleAreExactAndBounded()
    {
        var f=LabRfbPixelFormat.Parse(LabRfbPixelFormat.Default.Encode());
        var snapshot=new LabDisplaySnapshot(2,1,[new LabDisplayTile([0,0,255,255,0,0],[])]);
        byte[] raw=LabRfbProtocol.RawRectangle(snapshot,0,new(0,0,2,1),f);
        Assert.Equal(new byte[]{0,0,0,0,0,2,0,1,0,0,0,0,0,0,255,0,255,0,0,0},raw);
        var rgb565=new LabRfbPixelFormat(16,16,true,31,63,31,11,5,0);
        Assert.Equal(new byte[]{0xf8,0x00,0x00,0x1f},
            LabRfbProtocol.RawRectangle(snapshot,0,new(0,0,2,1),LabRfbPixelFormat.Parse(rgb565.Encode()))[12..]);
        byte[] bad=rgb565.Encode();bad[11]=11;
        Assert.Throws<InvalidDataException>(()=>LabRfbPixelFormat.Parse(bad));
        Assert.Throws<InvalidDataException>(()=>LabRfbProtocol.RawRectangle(snapshot,0,new(1,0,2,1),f));
        Assert.Equal((ushort)0x41,LabRfbProtocol.MapKey('a'));
        Assert.Equal((ushort)0x25,LabRfbProtocol.MapKey(0xff51));
        Assert.Equal((ushort)0,LabRfbProtocol.MapKey(0x12345678));
    }

    private static async Task<byte[]> Read(Stream s,int n,CancellationToken ct)
    { byte[] b=new byte[n];await s.ReadExactlyAsync(b,ct);return b; }
    private static async Task Login(Stream s,int minor,string password,CancellationToken ct)
    {
        Assert.Equal("RFB 003.008\n",Encoding.ASCII.GetString(await Read(s,12,ct)));
        await s.WriteAsync(Encoding.ASCII.GetBytes("RFB 003.00"+minor+"\n"),ct);
        if(minor==3) Assert.Equal(new byte[]{0,0,0,2},await Read(s,4,ct));
        else { Assert.Equal(new byte[]{1,2},await Read(s,2,ct));await s.WriteAsync(new byte[]{2},ct); }
        byte[] challenge=await Read(s,16,ct);
        await s.WriteAsync(LabRfbProtocol.ChallengeResponse(password,challenge),ct);
    }

    [Theory]
    [InlineData(3,false)]
    [InlineData(7,false)]
    [InlineData(8,false)]
    [InlineData(8,true)]
    public async Task RfbClientCanAuthenticateReceiveExactPixelsAndUseOnlyGrantedInput(int minor,bool controller)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));var ct=stop.Token;
        var pixels=new LabDisplaySnapshot(2,1,[new LabDisplayTile([0,0,255,255,0,0],[])]);
        int approvals=0,keys=0,pointers=0;
        var task=Task.Run(async()=>
        {
            using var tcp=await listener.AcceptTcpClientAsync(ct);
            using var stream=tcp.GetStream();
            var role=await LabRfbProtocol.AuthenticateAsync(stream,"Abcd2345",_=>
            {Interlocked.Increment(ref approvals);return Task.FromResult<LabRole?>(controller?LabRole.Controller:LabRole.ViewOnly);},ct);
            try
            {
                await LabRfbProtocol.RunAsync(stream,role,()=>pixels,()=>ct.ThrowIfCancellationRequested(),
                    (key,down)=>{Assert.Equal((ushort)0x41,key);Assert.True(down);Interlocked.Increment(ref keys);},
                    (x,y,buttons)=>{Assert.Equal((ushort)65535,x);Assert.Equal((ushort)0,y);Assert.Equal((byte)1,buttons);Interlocked.Increment(ref pointers);},ct);
            }
            catch(EndOfStreamException){}
            catch(OperationCanceledException)when(ct.IsCancellationRequested){}
            catch(IOException)when(ct.IsCancellationRequested){}
        },ct);
        using(var client=new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,ct);
            using var stream=client.GetStream();
            await Login(stream,minor,"Abcd2345",ct);
            Assert.Equal(new byte[4],await Read(stream,4,ct));
            await stream.WriteAsync(new byte[]{1},ct);
            byte[] init=await Read(stream,24,ct);
            Assert.Equal((ushort)2,BinaryPrimitives.ReadUInt16BigEndian(init));
            Assert.Equal((ushort)1,BinaryPrimitives.ReadUInt16BigEndian(init.AsSpan(2)));
            Assert.Contains("TJ.RemoteAccess",Encoding.UTF8.GetString(await Read(stream,BinaryPrimitives.ReadInt32BigEndian(init.AsSpan(20)),ct)));
            await stream.WriteAsync(new byte[]{3,0,0,0,0,0,0,2,0,1},ct);
            Assert.Equal(new byte[]{0,0,0,1},await Read(stream,4,ct));
            Assert.Equal(new byte[]{0,0,0,0,0,2,0,1,0,0,0,0,0,0,255,0,255,0,0,0},await Read(stream,20,ct));
            await stream.WriteAsync(new byte[]{4,1,0,0,0,0,0,0x61},ct);
            await stream.WriteAsync(new byte[]{5,1,0,1,0,0},ct);
            await stream.WriteAsync(new byte[]{3,1,0,0,0,0,0,2,0,1},ct);
            Assert.Equal(new byte[4],await Read(stream,4,ct)); // no changed rectangle
        }
        await task;
        Assert.Equal(1,approvals);
        Assert.Equal(controller?1:0,keys);Assert.Equal(controller?1:0,pointers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WrongPasswordOrRejectedLocalApprovalNeverAdmits(bool correctPassword)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));var ct=stop.Token;
        int approvals=0;
        var server=Task.Run(async()=>
        {
            using var tcp=await listener.AcceptTcpClientAsync(ct);
            await Assert.ThrowsAsync<AuthenticationException>(()=>LabRfbProtocol.AuthenticateAsync(
                tcp.GetStream(),"Abcd2345",_=>
                {Interlocked.Increment(ref approvals);return Task.FromResult<LabRole?>(null);},ct));
        },ct);
        using var client=new TcpClient();await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,ct);
        using var stream=client.GetStream();
        await Login(stream,8,correctPassword?"Abcd2345":"Wrong234",ct);
        Assert.Equal(new byte[]{0,0,0,1},await Read(stream,4,ct));
        int reason=BinaryPrimitives.ReadInt32BigEndian(await Read(stream,4,ct));
        Assert.InRange(reason,1,128);await Read(stream,reason,ct);
        await server;
        Assert.Equal(correctPassword?1:0,approvals);
    }
}
