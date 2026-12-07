// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Drawing.Imaging;
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class PreviewDisplayImagesTests
{
    [Fact]
    public void NativePngPixelsRoundTripExactlyAndStaticTilesAreReused()
    {
        using var image=new Bitmap(519,301,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            using var pen=new Pen(Color.FromArgb(23,89,201));
            g.DrawLine(pen,0,0,518,300);
            g.DrawLine(Pens.Black,1,3,518,3);
        }
        image.SetPixel(256,256,Color.FromArgb(17,31,77));
        var one=LabDisplayImages.Snapshot(image,null);
        var same=LabDisplayImages.Snapshot(image,one);
        Assert.True(same.SameTiles(one));
        for(int i=0;i<one.Tiles.Length;i++) Assert.Same(one.Tiles[i],same.Tiles[i]);
        var receiver=new LabDisplayWire.Receiver();
        LabDisplayWire.Update? update=null;
        foreach(var body in LabDisplayWire.Batches(1,one,null)) update=receiver.Accept(body);
        using var rendered=LabDisplayImages.Apply(null,update!);
        Assert.Equal(image.Size,rendered.Size);
        for(int y=0;y<image.Height;y+=3)
            for(int x=0;x<image.Width;x+=3)
                Assert.Equal(image.GetPixel(x,y).ToArgb(),rendered.GetPixel(x,y).ToArgb());
        image.SetPixel(518,300,Color.Red);
        var changed=LabDisplayImages.Snapshot(image,one);
        Assert.Single(changed.Tiles.Where((tile,i)=>!ReferenceEquals(tile,one.Tiles[i])));
        var delta=receiver.Accept(Assert.Single(LabDisplayWire.Batches(2,changed,one)))!;
        using var patched=LabDisplayImages.Apply(rendered,delta);
        Assert.Equal(Color.Red.ToArgb(),patched.GetPixel(518,300).ToArgb());
        Assert.Equal(image.GetPixel(256,256).ToArgb(),patched.GetPixel(256,256).ToArgb());
    }

    [Theory]
    [InlineData(144,96)]
    [InlineData(96,144)]
    [InlineData(192,120)]
    public void ExactPixelCopyIgnoresImageAndDestinationDpi(int sourceDpi,int destinationDpi)
    {
        using var tile=new Bitmap(256,256,PixelFormat.Format24bppRgb);
        tile.SetResolution(sourceDpi,sourceDpi);
        using(var g=Graphics.FromImage(tile)) g.Clear(Color.White);
        tile.SetPixel(255,255,Color.Red);
        using var canvas=new Bitmap(520,520,PixelFormat.Format24bppRgb);
        canvas.SetResolution(destinationDpi,destinationDpi);
        using(var g=Graphics.FromImage(canvas))
        {
            g.Clear(Color.Black);
            LabDisplayImages.DrawExactPixels(g,tile,new Rectangle(256,256,256,256));
        }
        Assert.Equal(Color.White.ToArgb(),canvas.GetPixel(256,256).ToArgb());
        Assert.Equal(Color.White.ToArgb(),canvas.GetPixel(511,510).ToArgb());
        Assert.Equal(Color.Red.ToArgb(),canvas.GetPixel(511,511).ToArgb());
        Assert.Equal(Color.Black.ToArgb(),canvas.GetPixel(512,511).ToArgb());
        Assert.Equal(Color.Black.ToArgb(),canvas.GetPixel(255,256).ToArgb());
    }

    [Fact]
    public void MixedDpiPngTilesCoverEveryPixelOfOddSizedFrame()
    {
        const int w=519,h=301;
        var tiles=new Dictionary<int,byte[]>();
        for(int i=0;i<LabDisplayWire.Count(w,h);i++)
        {
            var r=LabDisplayWire.Bounds(w,h,i);
            using var tile=new Bitmap(r.Width,r.Height,PixelFormat.Format24bppRgb);
            tile.SetResolution(i%2==0?144:96,i%2==0?144:96);
            using(var g=Graphics.FromImage(tile))g.Clear(Color.White);
            using var png=new MemoryStream();
            tile.Save(png,ImageFormat.Png);
            tiles.Add(i,png.ToArray());
        }
        using var full=LabDisplayImages.Apply(null,new LabDisplayWire.Update(w,h,true,tiles));
        for(int y=0;y<h;y++)
            for(int x=0;x<w;x++)
                Assert.Equal(Color.White.ToArgb(),full.GetPixel(x,y).ToArgb());
    }

    [Fact]
    public void NativeJpegRetainsFullHdDimensionsAndPacketBound()
    {
        using var image=new Bitmap(1920,1080,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(image)) g.Clear(Color.CornflowerBlue);
        byte[] bytes=LabDisplayImages.Jpeg(image,90);
        Assert.InRange(bytes.Length,4,LabWire.MaxFrameBytes-1);
        using var stream=new MemoryStream(bytes);
        using var decoded=Image.FromStream(stream);
        Assert.Equal(image.Size,decoded.Size);
    }
    [Fact]
    public void LazyCompatibilityJpegUsesImmutableSnapshotAfterCaptureDisposed()
    {
        LabDisplaySnapshot snapshot;
        byte[] expected;
        using(var image=new Bitmap(519,301,PixelFormat.Format24bppRgb))
        {
            using(var g=Graphics.FromImage(image)){g.Clear(Color.Navy);g.FillRectangle(Brushes.Yellow,256,11,240,250);}
            expected=LabDisplayImages.Jpeg(image,85);
            snapshot=LabDisplayImages.Snapshot(image,null);
        }
        byte[] actual=LabDisplayImages.JpegFromSnapshot(snapshot,85);
        Assert.Equal(expected,actual);
        Assert.Equal((519,301),LabDisplayWire.JpegSize(actual));
    }

    [Theory]
    [InlineData(1920,1080,144)]
    [InlineData(1919,1079,192)]
    public void HighEntropyDesktopAcrossMultipleBatchesAndSkippedCapturesPreservesEveryPixel(int width,int height,int dpi)
    {
        using var source=new Bitmap(width,height,PixelFormat.Format24bppRgb);
        source.SetResolution(dpi,dpi);
        var data=source.LockBits(new Rectangle(0,0,width,height),ImageLockMode.WriteOnly,PixelFormat.Format24bppRgb);
        try
        {
            var random=new Random(123456);
            var row=new byte[width*3];
            for(int y=0;y<height;y++)
            {
                random.NextBytes(row);
                System.Runtime.InteropServices.Marshal.Copy(row,0,IntPtr.Add(data.Scan0,y*data.Stride),row.Length);
            }
        }
        finally { source.UnlockBits(data); }
        var initial=LabDisplayImages.Snapshot(source,null);
        var receiver=new LabDisplayWire.Receiver();
        var packets=LabDisplayWire.Batches(1,initial,null).ToArray();
        Assert.True(packets.Length>1);
        LabDisplayWire.Update? update=null;
        for(int i=0;i<packets.Length;i++)
        {
            update=receiver.Accept(packets[i]);
            if(i<packets.Length-1) Assert.Null(update);
        }
        using var decoded=LabDisplayImages.Apply(null,update!);
        using(var rendered=(Bitmap)decoded.Clone()) AssertRgbEqual(source,rendered);

        // A slow session can skip intermediate captures, but its baseline
        // remains the last completely transmitted image, not the latest capture.
        using(var g=Graphics.FromImage(source)) g.FillRectangle(Brushes.Black,256,256,256,256);
        var skipped=LabDisplayImages.Snapshot(source,initial);
        using(var g=Graphics.FromImage(source)) g.FillRectangle(Brushes.White,width-100,height-100,100,100);
        var current=LabDisplayImages.Snapshot(source,skipped);
        update=null;
        foreach(var packet in LabDisplayWire.Batches(2,current,initial))
            update=receiver.Accept(packet);
        Assert.NotNull(update);
        Assert.False(update!.Key);
        using var patched=LabDisplayImages.Apply(decoded,update);
        using(var rendered=(Bitmap)patched.Clone()) AssertRgbEqual(source,rendered);

        // Explicit refresh must replace every tile even with no new capture.
        update=null;
        foreach(var packet in LabDisplayWire.Batches(3,current,null))
            update=receiver.Accept(packet);
        Assert.True(update!.Key);
        using var refreshed=LabDisplayImages.Apply(patched,update);
        AssertRgbEqual(source,refreshed);
    }

    [Theory]
    [InlineData(1920,1080,1280,720)]
    [InlineData(1280,720,1920,1080)]
    [InlineData(1600,900,1365,767)]
    public void ResolutionChangeRetiresOldFrameAndReplacesEveryPixel(int oldW,int oldH,int newW,int newH)
    {
        using var oldImage=new Bitmap(oldW,oldH,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(oldImage))g.Clear(Color.Red);
        using var newImage=new Bitmap(newW,newH,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(newImage))g.Clear(Color.White);
        var store=new LabSharedFrameStore();
        long generation=store.DesktopGeneration,oldEpoch=store.CaptureEpoch;
        var first=LabDisplayImages.Snapshot(oldImage,null);
        Assert.True(store.TryPublishCapture(generation,oldEpoch,null,first,()=>LabDisplayImages.JpegFromSnapshot(first,85)));
        var receiver=new LabDisplayWire.Receiver();
        LabDisplayWire.Update? update=null;
        foreach(var packet in LabDisplayWire.Batches(1,first,null))update=receiver.Accept(packet);
        using var oldDecoded=LabDisplayImages.Apply(null,update!);
        store.ClearLatest();
        Assert.False(store.TryPublishCapture(generation,oldEpoch,null,first,()=>LabDisplayImages.JpegFromSnapshot(first,85)));
        Assert.Null(store.Latest);
        var next=LabDisplayImages.Snapshot(newImage,null);
        Assert.True(store.TryPublishCapture(generation,store.CaptureEpoch,null,next,()=>LabDisplayImages.JpegFromSnapshot(next,85)));
        update=null;
        foreach(var packet in LabDisplayWire.Batches(2,next,first))update=receiver.Accept(packet);
        Assert.True(update!.Key);
        using var replaced=LabDisplayImages.Apply(oldDecoded,update);
        AssertRgbEqual(newImage,replaced);
        Assert.Equal((newW,newH),LabDisplayWire.JpegSize(store.Latest!.Jpeg));
        using var jpegStream=new MemoryStream(store.Latest.Jpeg);
        using var jpeg=Image.FromStream(jpegStream);
        Assert.Equal(new Size(newW,newH),jpeg.Size);
    }


    [Fact]
    public void CaptureCacheReusesExactStaticJpegAndInvalidatesOnPixelsQualityGeometryOrReset()
    {
        using var cache=new LabCaptureBuffers();
        using var source=new Bitmap(519,301,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(source))g.Clear(Color.White);
        var original=cache.EncodeJpeg(source,85);
        Assert.Same(original,cache.EncodeJpeg(source,85));
        source.SetPixel(518,300,Color.Black);
        var changed=cache.EncodeJpeg(source,85);
        Assert.NotSame(original,changed);
        Assert.Same(changed,cache.EncodeJpeg(source,85));
        var quality=cache.EncodeJpeg(source,65);
        Assert.NotSame(changed,quality);
        using var resized=new Bitmap(301,519,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(resized))g.Clear(Color.White);
        var differentGeometry=cache.EncodeJpeg(resized,65);
        Assert.Equal((301,519),LabDisplayWire.JpegSize(differentGeometry));
        cache.Reset();
        Assert.NotSame(differentGeometry,cache.EncodeJpeg(resized,65));
    }

    [Fact]
    public void PerformanceResizeOverwritesOldTargetPixelsAndKeepsExactDimensions()
    {
        using var input=new Bitmap(1920,1080,PixelFormat.Format24bppRgb);
        using var target=new Bitmap(1600,900,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(input))g.Clear(Color.White);
        using(var g=Graphics.FromImage(target))g.Clear(Color.Black);
        LabDisplayImages.ResizeInto(input,target,true);
        Assert.Equal(new Size(1600,900),target.Size);
        Assert.Equal(Color.White.ToArgb(),target.GetPixel(1599,899).ToArgb());
        Assert.Equal(Color.White.ToArgb(),target.GetPixel(0,0).ToArgb());
        Assert.Equal(Color.White.ToArgb(),target.GetPixel(800,450).ToArgb());
    }

    [Fact]
    public void SixtySyntheticFullHdCapturesEncodeAndPublishOnlyFiveChangedImages()
    {
        using var cache=new LabCaptureBuffers();
        using var image=new Bitmap(1920,1080,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(image))g.Clear(Color.White);
        var store=new LabSharedFrameStore();
        byte[]? prior=null;
        int encodes=0,updates=0;
        long priorSequence=0;
        for(int frame=0;frame<60;frame++)
        {
            if(frame%12==0)
            {
                using var g=Graphics.FromImage(image);
                using var brush=new SolidBrush(Color.FromArgb(30+frame*3,60,120));
                g.FillRectangle(brush,100,100,300,200);
            }
            byte[] jpeg=cache.EncodeJpeg(image,85);
            if(!ReferenceEquals(prior,jpeg))encodes++;
            long sequence=store.Publish(jpeg);
            if(sequence!=priorSequence)updates++;
            Assert.Equal((1920,1080),LabDisplayWire.JpegSize(jpeg));
            prior=jpeg;
            priorSequence=sequence;
        }
        // Deterministic work reduction, not a wall-clock or two-PC speed claim.
        Assert.Equal(5,encodes);
        Assert.Equal(5,updates);
        Assert.Equal(5L,store.Latest!.Sequence);
    }

    private static void AssertRgbEqual(Bitmap expected,Bitmap actual)
    {
        Assert.Equal(expected.Size,actual.Size);
        var bounds=new Rectangle(0,0,expected.Width,expected.Height);
        var a=expected.LockBits(bounds,ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            var b=actual.LockBits(bounds,ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            try
            {
                var ar=new byte[expected.Width*3];
                var br=new byte[expected.Width*3];
                for(int y=0;y<expected.Height;y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(a.Scan0,y*a.Stride),ar,0,ar.Length);
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(b.Scan0,y*b.Stride),br,0,br.Length);
                    Assert.True(ar.AsSpan().SequenceEqual(br),"RGB mismatch on row "+y);
                }
            }
            finally { actual.UnlockBits(b); }
        }
        finally { expected.UnlockBits(a); }
    }
}
