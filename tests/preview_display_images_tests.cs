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
}
