// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class LabDisplayWireTests
{
    // Minimal syntactically bounded header for the pure wire tests. Actual
    // native PNG encode/decode and pixel equality are exercised in Preview tests.
    private static LabDisplayTile Tile(int w,int h,int length=80)
    {
        byte[] png=new byte[length];
        new byte[]{137,80,78,71,13,10,26,10}.CopyTo(png,0);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(8),13);
        "IHDR"u8.CopyTo(png.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16),w);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20),h);
        png[24]=8;png[25]=2;
        return new LabDisplayTile([],png);
    }
    private static LabDisplaySnapshot Snapshot(int w,int h,int length=80) =>
        new(w,h,Enumerable.Range(0,LabDisplayWire.Count(w,h)).Select(i=>{
            var b=LabDisplayWire.Bounds(w,h,i);
            return Tile(b.Width,b.Height,length);
        }).ToArray());

    [Fact]
    public void JpegDimensionsAreCheckedBeforeDecode()
    {
        byte[] header=[255,216,255,192,0,11,8,4,56,7,128,1,1,17,0,255,217];
        Assert.Equal((1920,1080),LabDisplayWire.JpegSize(header));
        var oversized=(byte[])header.Clone();
        oversized[9]=255;oversized[10]=255;
        Assert.Throws<InvalidDataException>(()=>LabDisplayWire.JpegSize(oversized));
        Assert.Throws<InvalidDataException>(()=>LabDisplayWire.JpegSize(header[..7]));
        Assert.Throws<InvalidDataException>(()=>LabDisplayWire.JpegSize([255,216,255,217]));
    }

    [Theory]
    [InlineData(1920,1080,2,1920,1080)]
    [InlineData(3840,2160,3,3840,2160)]
    [InlineData(1920,1080,0,1600,900)]
    [InlineData(3440,1440,1,3440,1440)]
    [InlineData(7680,4320,2,4000,2250)]
    [InlineData(1920,1080,1,1920,1080)]
    public void CaptureDimensionsAreBoundedAndNativeWhenPossible(int w,int h,int mode,int ew,int eh)
    {
        Assert.Equal((ew,eh),LabDisplayWire.FitSize(w,h,(LabDisplayMode)mode));
    }

    [Fact]
    public void CompleteKeyframeThenOnlyChangedTile()
    {
        var original=Snapshot(520,300);
        var receiver=new LabDisplayWire.Receiver();
        var key=Assert.Single(LabDisplayWire.Batches(1,original,null));
        var decoded=receiver.Accept(key)!;
        Assert.True(decoded.Key);
        Assert.Equal(6,decoded.Tiles.Count);
        Assert.Empty(LabDisplayWire.Batches(2,original,original));
        var changed=(LabDisplayTile[])original.Tiles.Clone();
        changed[4]=Tile(256,44);
        var next=original with { Tiles=changed };
        var delta=receiver.Accept(Assert.Single(LabDisplayWire.Batches(3,next,original)))!;
        Assert.False(delta.Key);
        Assert.Equal(4,Assert.Single(delta.Tiles).Key);
        var refresh=receiver.Accept(Assert.Single(LabDisplayWire.Batches(4,next,null)))!;
        Assert.True(refresh.Key);
        Assert.Equal(6,refresh.Tiles.Count);
    }

    [Fact]
    public void MultiPacketKeyframeNeverRendersPartialAndEveryPacketIsBounded()
    {
        var snapshot=Snapshot(1920,1080,290_000);
        var packets=LabDisplayWire.Batches(1,snapshot,null).ToArray();
        Assert.True(packets.Length>1);
        var receiver=new LabDisplayWire.Receiver();
        foreach(var packet in packets[..^1])
        {
            Assert.InRange(packet.Length,1,LabDisplayWire.MaxBatchBytes);
            Assert.Null(receiver.Accept(packet));
        }
        var result=receiver.Accept(packets[^1])!;
        Assert.Equal(snapshot.Tiles.Length,result.Tiles.Count);
    }

    [Fact]
    public void RejectsDeltaWithoutBaselineMissingTileAndBadPng()
    {
        var first=Snapshot(512,256);
        var changed=first with { Tiles=[Tile(256,256),first.Tiles[1]] };
        byte[] delta=Assert.Single(LabDisplayWire.Batches(2,changed,first));
        Assert.Throws<InvalidDataException>(()=>new LabDisplayWire.Receiver().Accept(delta));
        delta[16]|=4;
        Assert.Throws<InvalidDataException>(()=>new LabDisplayWire.Receiver().Accept(delta));
        var key=Assert.Single(LabDisplayWire.Batches(1,first,null));
        key[18+6+16]=0xff; // malicious claimed PNG width
        Assert.Throws<InvalidDataException>(()=>new LabDisplayWire.Receiver().Accept(key));
    }

    [Fact]
    public void RejectsDuplicateStaleTruncatedAndOversizedPackets()
    {
        var first=Snapshot(512,256);
        var packets=LabDisplayWire.Batches(1,first,null).ToArray();
        byte[] key=Assert.Single(packets);
        var receiver=new LabDisplayWire.Receiver();
        Assert.NotNull(receiver.Accept(key));
        Assert.Throws<InvalidDataException>(()=>receiver.Accept(key));
        Assert.Throws<InvalidDataException>(()=>new LabDisplayWire.Receiver().Accept(key[..^1]));
        Assert.Throws<InvalidDataException>(()=>new LabDisplayWire.Receiver().Accept(new byte[LabDisplayWire.MaxBatchBytes+1]));
        byte[] dup=(byte[])key.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(dup.AsSpan(18+6+80),0);
        Assert.Throws<InvalidDataException>(()=>new LabDisplayWire.Receiver().Accept(dup));
    }

    [Fact]
    public void FullKeyframeAfterJpegResetAndNewDimensions()
    {
        var receiver=new LabDisplayWire.Receiver();
        var one=Snapshot(256,256);
        Assert.NotNull(receiver.Accept(Assert.Single(LabDisplayWire.Batches(1,one,null))));
        receiver.Reset();
        Assert.NotNull(receiver.Accept(Assert.Single(LabDisplayWire.Batches(2,one,null))));
        var two=Snapshot(300,256);
        var changed=receiver.Accept(Assert.Single(LabDisplayWire.Batches(3,two,one)))!;
        Assert.True(changed.Key);
        Assert.Equal(300,changed.Width);
    }

    [Fact]
    public void DisplayModePacketIsStrict()
    {
        foreach(var mode in Enum.GetValues<LabDisplayMode>())
        {
            var settings=new LabDisplaySettings(mode,90,8);
            Assert.Equal(settings,LabDisplaySettings.Parse(settings.Encode()));
        }
        foreach(byte[] bad in new byte[][] { [],[1,90],[4,90,8],[2,91,8],[2,90,21],[2,90,8,0] })
            Assert.Throws<InvalidDataException>(()=>LabDisplaySettings.Parse(bad));
    }

    [Fact]
    public void ProtectedDesktopClearsLosslessSnapshotAndRejectsRetiredCapture()
    {
        var store=new LabSharedFrameStore();
        long gen=store.DesktopGeneration;
        var frame=Snapshot(256,256);
        byte[] jpeg=[0xff,0xd8,0xff,0xd9];
        Assert.True(store.TryPublishDesktopFrame(gen,jpeg,frame));
        Assert.Same(frame,store.Latest!.Tiles);
        store.BlockDesktop();
        Assert.Null(store.Latest);
        store.ResumeDesktop();
        Assert.False(store.TryPublishDesktopFrame(gen,jpeg,frame));
    }
}
