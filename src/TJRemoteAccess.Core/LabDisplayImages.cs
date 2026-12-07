// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TJ.RemoteAccess.Lab;

internal static class LabDisplayImages
{
    // DrawImageUnscaled uses physical image resolution (DPI). For screen
    // pixels, both source and destination rectangles must be explicit pixels.
    internal static void DrawExactPixels(Graphics g,Image source,Rectangle destination)
    {
        if(destination.Width!=source.Width || destination.Height!=source.Height)
            throw new ArgumentException("Exact pixel copy requires equal dimensions.");
        var state=g.Save();
        try
        {
            g.PageUnit=GraphicsUnit.Pixel;
            g.PageScale=1;
            g.InterpolationMode=InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            using var attributes=new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(source,destination,0,0,source.Width,source.Height,GraphicsUnit.Pixel,attributes);
        }
        finally { g.Restore(state); }
    }

    // PNG decoding yields RGB bytes; use LockBits for reconstruction so GDI+
    // cannot apply physical-DPI scaling, interpolation or color rounding.
    private static void CopyRgb24(Bitmap source,BitmapData destination,int x,int y,byte[] row)
    {
        int bytes=checked(source.Width*3);
        var data=source.LockBits(new Rectangle(0,0,source.Width,source.Height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            for(int r=0;r<source.Height;r++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0,r*data.Stride),row,0,bytes);
                Marshal.Copy(row,0,IntPtr.Add(destination.Scan0,(y+r)*destination.Stride+x*3),bytes);
            }
        }
        finally { source.UnlockBits(data); }
    }

    internal static Bitmap Resize(Bitmap source, int width, int height)
    {
        var target = new Bitmap(width,height,PixelFormat.Format24bppRgb);
        if (source.Width==width && source.Height==height)
        {
            try
            {
                var data=target.LockBits(new Rectangle(0,0,width,height),ImageLockMode.WriteOnly,PixelFormat.Format24bppRgb);
                try { CopyRgb24(source,data,0,0,new byte[width*3]); }
                finally { target.UnlockBits(data); }
                return target;
            }
            catch { target.Dispose(); throw; }
        }
        try { ResizeInto(source,target,false); return target; }
        catch { target.Dispose(); throw; }
    }

    internal static void ResizeInto(Bitmap source,Bitmap target,bool fast)
    {
        using var g = Graphics.FromImage(target);
        g.CompositingMode=CompositingMode.SourceCopy;
        g.InterpolationMode = fast ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = fast ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(source,new Rectangle(0,0,target.Width,target.Height),0,0,source.Width,source.Height,GraphicsUnit.Pixel,attributes);
    }

    private static readonly Lazy<ImageCodecInfo> JpegCodec = new(() =>
        ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg"));
    internal static byte[] Jpeg(Bitmap source, int quality)
    {
        var codec = JpegCodec.Value;
        // A photographic/noisy desktop must not exceed the existing packet cap.
        for (int q = quality; q >= 25; q = Math.Max(24,q-10))
        {
            using var memory = new MemoryStream();
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)q);
            source.Save(memory,codec,parameters);
            if (memory.Length < LabWire.MaxFrameBytes) return memory.ToArray();
        }
        // The compatibility JPEG is allowed to downscale; lossless tiles are not.
        var fit = LabDisplayWire.FitSize(source.Width,source.Height,LabDisplayMode.Performance);
        using var small = Resize(source,fit.Width,fit.Height);
        using var output = new MemoryStream();
        using var fallback = new EncoderParameters(1);
        fallback.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,25L);
        small.Save(output,codec,fallback);
        if (output.Length >= LabWire.MaxFrameBytes) throw new InvalidDataException("Display JPEG exceeds packet limit.");
        return output.ToArray();
    }

    // The published RGB tile arrays are immutable and independent of the
    // disposed capture bitmap. Older viewers can request one shared JPEG.
    internal static byte[] JpegFromSnapshot(LabDisplaySnapshot snapshot,int quality)
    {
        using var bitmap=new Bitmap(snapshot.Width,snapshot.Height,PixelFormat.Format24bppRgb);
        var data=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),ImageLockMode.WriteOnly,PixelFormat.Format24bppRgb);
        try
        {
            for(int i=0;i<snapshot.Tiles.Length;i++)
            {
                var bounds=LabDisplayWire.Bounds(snapshot.Width,snapshot.Height,i);
                var pixels=snapshot.Tiles[i].Pixels;
                int rowBytes=bounds.Width*3;
                if(pixels.Length!=rowBytes*bounds.Height)throw new InvalidDataException("Invalid capture tile pixels.");
                for(int y=0;y<bounds.Height;y++)
                    Marshal.Copy(pixels,y*rowBytes,IntPtr.Add(data.Scan0,(bounds.Y+y)*data.Stride+bounds.X*3),rowBytes);
            }
        }
        finally { bitmap.UnlockBits(data); }
        return Jpeg(bitmap,quality);
    }

    internal static LabDisplaySnapshot Snapshot(Bitmap source, LabDisplaySnapshot? prior)
    {
        int w=source.Width,h=source.Height;
        int count=LabDisplayWire.Count(w,h);
        if (prior?.Width != w || prior.Height != h) prior=null;
        var tiles=new LabDisplayTile[count];
        // Reuse one scratch buffer for all unchanged tiles. Allocate retained
        // RGB bytes only for changed tiles, not an entire new desktop each poll.
        var scratch=new byte[LabDisplayWire.TileSize*LabDisplayWire.TileSize*3];
        // One screen capture; compare exact RGB bytes rather than collision-prone
        // hashes, then encode only changed tiles. All published arrays are immutable.
        var data=source.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            for(int i=0;i<count;i++)
            {
                var r=LabDisplayWire.Bounds(w,h,i);
                int bytesNeeded=r.Width*r.Height*3;
                for(int y=0;y<r.Height;y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0,(r.Y+y)*data.Stride+r.X*3),scratch,y*r.Width*3,r.Width*3);
                var old=prior?.Tiles[i];
                if(old is not null && scratch.AsSpan(0,bytesNeeded).SequenceEqual(old.Pixels))
                { tiles[i]=old; continue; }
                byte[] raw=scratch.AsSpan(0,bytesNeeded).ToArray();
                using var tile=new Bitmap(r.Width,r.Height,PixelFormat.Format24bppRgb);
                var target=tile.LockBits(new Rectangle(0,0,r.Width,r.Height),ImageLockMode.WriteOnly,PixelFormat.Format24bppRgb);
                try
                {
                    for(int y=0;y<r.Height;y++)
                        Marshal.Copy(raw,y*r.Width*3,IntPtr.Add(target.Scan0,y*target.Stride),r.Width*3);
                }
                finally { tile.UnlockBits(target); }
                using var png=new MemoryStream();
                tile.Save(png,ImageFormat.Png);
                byte[] bytes=png.ToArray();
                LabDisplayWire.ValidatePng(bytes,r.Width,r.Height);
                tiles[i]=new LabDisplayTile(raw,bytes);
            }
        }
        finally { source.UnlockBits(data); }
        return new LabDisplaySnapshot(w,h,tiles);
    }

    internal static Bitmap Apply(Bitmap? baseline, LabDisplayWire.Update update)
    {
        int tileCount=LabDisplayWire.Count(update.Width,update.Height);
        if(update.Tiles.Count==0 || (update.Key && update.Tiles.Count!=tileCount))
            throw new InvalidDataException("Incomplete display update.");
        var next=update.Key ? new Bitmap(update.Width,update.Height,PixelFormat.Format24bppRgb) :
            baseline is not null && baseline.Width==update.Width && baseline.Height==update.Height ?
                (Bitmap)baseline.Clone() : throw new InvalidDataException("Missing decoded display baseline.");
        try
        {
            var data=next.LockBits(new Rectangle(0,0,next.Width,next.Height),ImageLockMode.ReadWrite,PixelFormat.Format24bppRgb);
            try
            {
                var row=new byte[LabDisplayWire.TileSize*3];
                foreach(var pair in update.Tiles)
                {
                    var r=LabDisplayWire.Bounds(update.Width,update.Height,pair.Key);
                    LabDisplayWire.ValidatePng(pair.Value,r.Width,r.Height);
                    using var stream=new MemoryStream(pair.Value,false);
                    using var tile=new Bitmap(stream);
                    if(tile.Width!=r.Width || tile.Height!=r.Height) throw new InvalidDataException("Tile dimensions changed.");
                    CopyRgb24(tile,data,r.X,r.Y,row);
                }
            }
            finally { next.UnlockBits(data); }
            return next;
        }
        catch { next.Dispose(); throw; }
    }
}

// Owned by one capture producer only. No bitmap or mutable RGB buffer is
// published to a Viewer. Clear on capture/desktop epochs and idle disconnect.
internal sealed class LabCaptureBuffers : IDisposable
{
    private Bitmap? full, scaled;
    private byte[]? priorPixels, currentPixels, jpeg;
    private Size priorSize;
    private int priorQuality;
    private static Bitmap Ensure(ref Bitmap? bitmap,int width,int height)
    {
        if (bitmap is not null && bitmap.Width==width && bitmap.Height==height) return bitmap;
        bitmap?.Dispose(); bitmap=null;
        return bitmap=new Bitmap(width,height,PixelFormat.Format24bppRgb);
    }

    internal Bitmap Capture(Rectangle desktop,LabDisplaySettings settings)
    {
        var source=Ensure(ref full,desktop.Width,desktop.Height);
        using(var graphics=Graphics.FromImage(source))
            graphics.CopyFromScreen(desktop.Location,Point.Empty,desktop.Size);
        var fit=LabDisplayWire.FitSize(desktop.Width,desktop.Height,settings.Mode);
        if (source.Width==fit.Width && source.Height==fit.Height) return source;
        var target=Ensure(ref scaled,fit.Width,fit.Height);
        LabDisplayImages.ResizeInto(source,target,settings.Mode==LabDisplayMode.Performance);
        return target;
    }

    // Compare visible pixel bytes, excluding stride padding. Reuse the previous
    // immutable JPEG only after a complete exact comparison (never a hash).
    internal byte[] EncodeJpeg(Bitmap source,int quality)
    {
        int row=checked(source.Width*3), bytes=checked(row*source.Height);
        if(priorPixels?.Length!=bytes || priorSize!=source.Size || priorQuality!=quality)
        {
            ResetJpeg();
            priorPixels=new byte[bytes]; currentPixels=new byte[bytes];
            priorSize=source.Size; priorQuality=quality;
        }
        var pixels=currentPixels!;
        var data=source.LockBits(new Rectangle(Point.Empty,source.Size),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            for(int y=0;y<source.Height;y++)
                Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*row,row);
        }
        finally { source.UnlockBits(data); }
        if(jpeg is not null && pixels.AsSpan().SequenceEqual(priorPixels)) return jpeg;
        var next=LabDisplayImages.Jpeg(source,quality);
        (priorPixels,currentPixels)=(pixels,priorPixels);
        jpeg=next;
        return next;
    }
    private void ResetJpeg()
    {
        if(priorPixels is not null) Array.Clear(priorPixels);
        if(currentPixels is not null) Array.Clear(currentPixels);
        priorPixels=currentPixels=jpeg=null;priorSize=Size.Empty;priorQuality=0;
    }
    internal void Reset()
    {
        full?.Dispose();scaled?.Dispose();full=scaled=null;ResetJpeg();
    }
    public void Dispose()=>Reset();
}
