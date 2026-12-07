// SPDX-License-Identifier: GPL-2.0-or-later
// Experimental RFC 6143 RFB adapter. Standard VNC authentication is NOT TLS.
// The listener must enforce explicit private-peer binding, temporary password,
// local admission, a bounded lifetime and the same desktop/controller guard.
using System.Buffers.Binary;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace TJ.RemoteAccess.Lab;

internal sealed record LabRfbPixelFormat(int Bits, int Depth, bool BigEndian,
    ushort RedMax, ushort GreenMax, ushort BlueMax, int RedShift, int GreenShift, int BlueShift)
{
    internal static LabRfbPixelFormat Default => new(32,24,false,255,255,255,16,8,0);
    internal int Bytes => Bits/8;
    private static bool ValidMax(ushort max) => max>0 && (max & (max+1))==0;
    internal static LabRfbPixelFormat Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length!=16 || b[2]>1 || b[3]!=1 || b[0] is not (8 or 16 or 32) || b[1]<1 || b[1]>b[0])
            throw new InvalidDataException("Unsupported VNC pixel format.");
        var f=new LabRfbPixelFormat(b[0],b[1],b[2]!=0,
            BinaryPrimitives.ReadUInt16BigEndian(b[4..]),BinaryPrimitives.ReadUInt16BigEndian(b[6..]),
            BinaryPrimitives.ReadUInt16BigEndian(b[8..]),b[10],b[11],b[12]);
        ulong mask=0;
        int used=0;
        foreach(var (max,shift) in new[]{(f.RedMax,f.RedShift),(f.GreenMax,f.GreenShift),(f.BlueMax,f.BlueShift)})
        {
            if(!ValidMax(max)||shift<0||shift>=f.Bits) throw new InvalidDataException("Invalid VNC channel.");
            ulong channel=(ulong)max<<shift;
            if(channel>=(1UL<<f.Bits)||(channel&mask)!=0) throw new InvalidDataException("Overlapping VNC channels.");
            used+=System.Numerics.BitOperations.PopCount((uint)max);
            mask|=channel;
        }
        if(used>f.Depth) throw new InvalidDataException("Invalid VNC depth.");
        return f;
    }
    internal byte[] Encode()
    {
        byte[] b=new byte[16];
        b[0]=(byte)Bits;b[1]=(byte)Depth;b[2]=BigEndian?(byte)1:(byte)0;b[3]=1;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4),RedMax);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(6),GreenMax);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8),BlueMax);
        b[10]=(byte)RedShift;b[11]=(byte)GreenShift;b[12]=(byte)BlueShift;
        return b;
    }
    internal void WritePixel(Span<byte> output,byte red,byte green,byte blue)
    {
        uint pixel=((uint)((red*(uint)RedMax+127)/255)<<RedShift) |
            ((uint)((green*(uint)GreenMax+127)/255)<<GreenShift) |
            ((uint)((blue*(uint)BlueMax+127)/255)<<BlueShift);
        for(int i=0;i<Bytes;i++) output[BigEndian?Bytes-i-1:i]=(byte)(pixel>>(8*i));
    }
}

internal readonly record struct LabRfbRect(int X,int Y,int Width,int Height)
{
    internal LabRfbRect Intersect(LabRfbRect other)
    {
        int x=Math.Max(X,other.X),y=Math.Max(Y,other.Y);
        return new(x,y,Math.Max(0,Math.Min(X+Width,other.X+other.Width)-x),
            Math.Max(0,Math.Min(Y+Height,other.Y+other.Height)-y));
    }
    internal bool Empty=>Width==0||Height==0;
}

internal static class LabRfbProtocol
{
    internal static string TemporaryPassword()
    {
        const string alphabet="ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        while(true)
        {
            string password=new(Enumerable.Range(0,8).Select(_=>alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
            byte[] key=Key(password);
            try { if(!DES.IsWeakKey(key)&&!DES.IsSemiWeakKey(key)) return password; }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
    }
    private static byte[] Key(string password)
    {
        if(password.Length!=8||password.Any(c=>c<33||c>126)) throw new InvalidDataException("Temporary VNC password must be eight ASCII characters.");
        return password.Select(c=>{
            int v=c,r=0;for(int i=0;i<8;i++){r=(r<<1)|(v&1);v>>=1;}return (byte)r;
        }).ToArray();
    }
    internal static byte[] ChallengeResponse(string password,ReadOnlySpan<byte> challenge)
    {
        if(challenge.Length!=16)throw new InvalidDataException("Invalid VNC challenge.");
        byte[] key=Key(password);
        try
        {
            using var des=DES.Create();
            des.Key=key;
            return des.EncryptEcb(challenge,PaddingMode.None);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static async Task<byte[]> Read(Stream stream,int bytes,CancellationToken token)
    {
        byte[] b=new byte[bytes];
        await stream.ReadExactlyAsync(b,token).ConfigureAwait(false);return b;
    }
    private static async Task Write(Stream stream,ReadOnlyMemory<byte> data,CancellationToken token)
    {
        await stream.WriteAsync(data,token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    internal static async Task<LabRole> AuthenticateAsync(Stream stream,string password,
        Func<CancellationToken,Task<LabRole?>> approve,CancellationToken stop)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));var ct=deadline.Token;
        await Write(stream,"RFB 003.008\n"u8.ToArray(),ct);
        string version=Encoding.ASCII.GetString(await Read(stream,12,ct));
        int minor=version switch {"RFB 003.003\n"=>3,"RFB 003.007\n"=>7,"RFB 003.008\n"=>8,
            _=>throw new InvalidDataException("Unsupported RFB version.")};
        if(minor==3) await Write(stream,new byte[]{0,0,0,2},ct);
        else
        {
            await Write(stream,new byte[]{1,2},ct);
            if((await Read(stream,1,ct))[0]!=2) throw new AuthenticationException("VNC password required.");
        }
        byte[] challenge=RandomNumberGenerator.GetBytes(16);
        await Write(stream,challenge,ct);
        byte[] received=await Read(stream,16,ct);
        byte[] expected=ChallengeResponse(password,challenge);
        bool valid=CryptographicOperations.FixedTimeEquals(received,expected);
        CryptographicOperations.ZeroMemory(received);CryptographicOperations.ZeroMemory(expected);
        LabRole? role=valid?await approve(ct).ConfigureAwait(false):null;
        ct.ThrowIfCancellationRequested();
        await Write(stream,new byte[]{0,0,0,role is null?(byte)1:(byte)0},ct);
        if(role is null)
        {
            if(minor==8)
            {
                byte[] reason=Encoding.UTF8.GetBytes("Access denied.");
                byte[] reply=new byte[4+reason.Length];
                BinaryPrimitives.WriteInt32BigEndian(reply,reason.Length);reason.CopyTo(reply,4);
                await Write(stream,reply,ct);
            }
            throw new AuthenticationException("VNC admission rejected.");
        }
        if((await Read(stream,1,ct))[0]>1)throw new InvalidDataException("Invalid RFB ClientInit.");
        return role.Value;
    }

    internal static ushort MapKey(uint key)
    {
        if(key is >= 'a' and <= 'z')return (ushort)(key-'a'+'A');
        if(key is >= 'A' and <= 'Z' or >= '0' and <= '9')return (ushort)key;
        if(key is >= 0xffbe and <= 0xffd5)return (ushort)(0x70+key-0xffbe); // F1-F24
        return key switch
        {
            0x20=>0x20,0xff08=>0x08,0xff09=>0x09,0xff0d=>0x0d,0xff1b=>0x1b,
            0xff50=>0x24,0xff51=>0x25,0xff52=>0x26,0xff53=>0x27,0xff54=>0x28,
            0xff55=>0x21,0xff56=>0x22,0xff57=>0x23,0xff63=>0x2d,0xffff=>0x2e,
            0xffe1 or 0xffe2=>0x10,0xffe3 or 0xffe4=>0x11,0xffe9 or 0xffea=>0x12,
            _=>0 // unsupported keysyms are never interpreted as Windows VKs
        };
    }

    internal static byte[] RawRectangle(LabDisplaySnapshot frame,int index,LabRfbRect rect,LabRfbPixelFormat format)
    {
        var b=LabDisplayWire.Bounds(frame.Width,frame.Height,index);
        var full=new LabRfbRect(b.X,b.Y,b.Width,b.Height);
        if(rect.Empty||rect.Intersect(full)!=rect)throw new InvalidDataException("Invalid VNC rectangle.");
        byte[] pixels=frame.Tiles[index].Pixels;
        if(pixels.Length!=b.Width*b.Height*3)throw new InvalidDataException("Invalid VNC source pixels.");
        byte[] body=new byte[12+rect.Width*rect.Height*format.Bytes];
        BinaryPrimitives.WriteUInt16BigEndian(body,(ushort)rect.X);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2),(ushort)rect.Y);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(4),(ushort)rect.Width);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(6),(ushort)rect.Height);
        int offset=12;
        for(int y=rect.Y;y<rect.Y+rect.Height;y++)
            for(int x=rect.X;x<rect.X+rect.Width;x++)
            {
                int i=((y-b.Y)*b.Width+x-b.X)*3;
                format.WritePixel(body.AsSpan(offset,format.Bytes),pixels[i+2],pixels[i+1],pixels[i]);
                offset+=format.Bytes;
            }
        return body;
    }

    internal static async Task RunAsync(Stream stream,LabRole role,Func<LabDisplaySnapshot?> latest,
        Action authorize,Action<ushort,bool> key,Action<ushort,ushort,byte> pointer,
        CancellationToken stop)
    {
        LabDisplaySnapshot? initial=null;
        using(var start=CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            start.CancelAfter(TimeSpan.FromSeconds(15));
            while(initial is null)
            {
                authorize();initial=latest();
                if(initial is null)await Task.Delay(100,start.Token);
            }
        }
        int w=initial.Width,h=initial.Height;
        int count=LabDisplayWire.Count(w,h);
        var known=new LabDisplayTile?[count];
        var format=LabRfbPixelFormat.Default;
        byte[] name=Encoding.UTF8.GetBytes("TJ.RemoteAccess LAN VNC (experimental)");
        byte[] init=new byte[24+name.Length];
        BinaryPrimitives.WriteUInt16BigEndian(init,(ushort)w);
        BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(2),(ushort)h);
        format.Encode().CopyTo(init,4);
        BinaryPrimitives.WriteInt32BigEndian(init.AsSpan(20),name.Length);name.CopyTo(init,24);
        authorize();await Write(stream,init,stop);
        while(!stop.IsCancellationRequested)
        {
            using var packet=CancellationTokenSource.CreateLinkedTokenSource(stop);
            packet.CancelAfter(TimeSpan.FromSeconds(90));var ct=packet.Token;
            int type=(await Read(stream,1,ct))[0];
            authorize();
            switch(type)
            {
                case 0:
                    var f=await Read(stream,19,ct);
                    format=LabRfbPixelFormat.Parse(f.AsSpan(3));Array.Clear(known);break;
                case 2:
                    var enc=await Read(stream,3,ct);
                    int n=BinaryPrimitives.ReadUInt16BigEndian(enc.AsSpan(1));
                    if(n>256)throw new InvalidDataException("Too many VNC encodings.");
                    await Read(stream,n*4,ct);break; // Raw is mandatory even when not listed
                case 3:
                    var req=await Read(stream,9,ct);
                    if(req[0]>1)throw new InvalidDataException("Invalid VNC update request.");
                    var area=new LabRfbRect(BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(1)),
                        BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(3)),BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(5)),
                        BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(7)));
                    if(area.Empty||area.X+area.Width>w||area.Y+area.Height>h)
                        throw new InvalidDataException("VNC update outside desktop.");
                    var frame=latest()??throw new AuthenticationException("VNC lossless capture unavailable.");
                    if(frame.Width!=w||frame.Height!=h)throw new InvalidDataException("VNC desktop changed; reconnect.");
                    var changed=new List<(int Index,LabRfbRect Rect,bool Full)>();
                    for(int i=0;i<count;i++)
                    {
                        var b=LabDisplayWire.Bounds(w,h,i);
                        var tile=new LabRfbRect(b.X,b.Y,b.Width,b.Height);
                        var rect=tile.Intersect(area);
                        if(!rect.Empty&&(req[0]==0||!ReferenceEquals(known[i],frame.Tiles[i])))
                            changed.Add((i,rect,tile==rect));
                    }
                    if(changed.Count==0)await Task.Delay(150,ct);
                    byte[] header=new byte[4];
                    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2),(ushort)changed.Count);
                    using(var send=CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        send.CancelAfter(TimeSpan.FromSeconds(30));
                        authorize();await Write(stream,header,send.Token);
                        foreach(var entry in changed)
                        {
                            authorize();await Write(stream,RawRectangle(frame,entry.Index,entry.Rect,format),send.Token);
                            if(entry.Full)known[entry.Index]=frame.Tiles[entry.Index];
                        }
                    }
                    break;
                case 4:
                    var k=await Read(stream,7,ct);
                    if(k[0]>1)throw new InvalidDataException("Invalid VNC key event.");
                    ushort vk=MapKey(BinaryPrimitives.ReadUInt32BigEndian(k.AsSpan(3)));
                    if(role==LabRole.Controller&&vk!=0){authorize();key(vk,k[0]!=0);}break;
                case 5:
                    var p=await Read(stream,5,ct);
                    int x=BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(1)),y=BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(3));
                    if(x>=w||y>=h)throw new InvalidDataException("VNC pointer outside desktop.");
                    if(role==LabRole.Controller)
                    {
                        authorize();pointer((ushort)Math.Round(x*65535.0/Math.Max(1,w-1)),
                            (ushort)Math.Round(y*65535.0/Math.Max(1,h-1)),p[0]);
                    }
                    break;
                case 6:
                    var cut=await Read(stream,7,ct);
                    uint length=BinaryPrimitives.ReadUInt32BigEndian(cut.AsSpan(3));
                    if(length>16384)throw new InvalidDataException("VNC clipboard disabled / oversized.");
                    await Read(stream,(int)length,ct);break; // never access the OS clipboard
                default:throw new InvalidDataException("Unsupported VNC message.");
            }
        }
    }
}
