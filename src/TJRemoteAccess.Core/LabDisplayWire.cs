// SPDX-License-Identifier: GPL-2.0-or-later
// Transport-only, platform-neutral display framing for Windows and future mobile clients.
using System.Buffers.Binary;

namespace TJ.RemoteAccess.Lab;

internal sealed record LabDisplayTile(byte[] Pixels, byte[] Png);

internal sealed record LabDisplaySnapshot(int Width, int Height, LabDisplayTile[] Tiles)
{
    internal bool SameTiles(LabDisplaySnapshot? other) =>
        other is not null && Width == other.Width && Height == other.Height &&
        Tiles.AsSpan().SequenceEqual(other.Tiles);
}

internal static class LabDisplayWire
{
    internal const int TileSize = 256;
    internal const int MaxWidth = 4096, MaxHeight = 2304, MaxPixels = 9_000_000;
    internal const int MaxTileBytes = 300_000, MaxBatchBytes = 1_048_576;
    internal const int TargetBatchBytes = 262_144; // keep control/heartbeat interleave opportunities
    private const int Header = 18, Entry = 6;
    private static readonly byte[] PngSignature = [137,80,78,71,13,10,26,10];

    internal static bool ValidSize(int width, int height) =>
        width is > 0 and <= MaxWidth && height is > 0 and <= MaxHeight &&
        (long)width * height <= MaxPixels;

    // Bound decoded dimensions before passing untrusted compressed data to a
    // platform decoder. GDI emits baseline JPEG; progressive JPEG is accepted.
    internal static (int Width,int Height) JpegSize(ReadOnlySpan<byte> jpeg)
    {
        if(jpeg.Length<4||jpeg[0]!=255||jpeg[1]!=216)
            throw new InvalidDataException("Invalid JPEG header.");
        int i=2;
        while(i<jpeg.Length)
        {
            if(jpeg[i++]!=255)break;
            while(i<jpeg.Length&&jpeg[i]==255)i++;
            if(i>=jpeg.Length)break;
            int marker=jpeg[i++];
            if(marker is 0 or 216 or 217 or 218 or 1 || marker is >=208 and <=215)break;
            if(jpeg.Length-i<2)break;
            int length=BinaryPrimitives.ReadUInt16BigEndian(jpeg[i..]);
            if(length<2||length>jpeg.Length-i)break;
            if(marker is 192 or 193 or 194)
            {
                if(length<8||jpeg[i+2]!=8)break;
                int h=BinaryPrimitives.ReadUInt16BigEndian(jpeg[(i+3)..]);
                int w=BinaryPrimitives.ReadUInt16BigEndian(jpeg[(i+5)..]);
                if(!ValidSize(w,h))throw new InvalidDataException("JPEG dimensions exceed limits.");
                return (w,h);
            }
            i+=length;
        }
        throw new InvalidDataException("Missing supported JPEG frame header.");
    }

    internal static (int Width, int Height) FitSize(int width, int height, LabDisplayMode mode)
    {
        if (width < 1 || height < 1) throw new InvalidDataException("Invalid capture size.");
        int maxW = mode == LabDisplayMode.Performance ? 1600 : MaxWidth;
        int maxH = mode == LabDisplayMode.Performance ? 900 : MaxHeight;
        double factor = Math.Min(1, Math.Min(Math.Min((double)maxW / width, (double)maxH / height),
            Math.Sqrt((double)MaxPixels / ((long)width * height))));
        return (Math.Max(1, (int)Math.Floor(width * factor)),
                Math.Max(1, (int)Math.Floor(height * factor)));
    }

    internal static int Count(int width, int height)
    {
        if (!ValidSize(width, height)) throw new InvalidDataException("Invalid display size.");
        return ((width + TileSize - 1) / TileSize) * ((height + TileSize - 1) / TileSize);
    }

    internal static (int X, int Y, int Width, int Height) Bounds(int width, int height, int index)
    {
        if (index < 0 || index >= Count(width, height)) throw new InvalidDataException("Invalid tile index.");
        int columns = (width + TileSize - 1) / TileSize;
        int x = index % columns * TileSize, y = index / columns * TileSize;
        return (x, y, Math.Min(TileSize, width - x), Math.Min(TileSize, height - y));
    }

    internal static void ValidatePng(ReadOnlySpan<byte> png, int width, int height)
    {
        // Reject oversized or non-RGB PNGs before native decoding. Exact tile
        // dimensions prevent a claimed small tile allocating a huge bitmap.
        if (png.Length is < 45 or > MaxTileBytes || !png[..8].SequenceEqual(PngSignature) ||
            BinaryPrimitives.ReadInt32BigEndian(png[8..]) != 13 || !png.Slice(12,4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(png[16..]) != width ||
            BinaryPrimitives.ReadInt32BigEndian(png[20..]) != height ||
            png[24] != 8 || png[25] is not (2 or 6) || png[26] != 0 || png[27] != 0 || png[28] != 0)
            throw new InvalidDataException("Invalid lossless display tile.");
    }

    // All packets of a snapshot are written in order by the same session task.
    // A skipped/busy write retains the packet; the baseline is advanced only
    // after the final successful write. No delta can depend on a dropped frame.
    internal static IEnumerable<byte[]> Batches(long sequence, LabDisplaySnapshot current, LabDisplaySnapshot? baseline)
    {
        int count = Count(current.Width, current.Height);
        if (sequence <= 0 || current.Tiles.Length != count) throw new InvalidDataException("Invalid display snapshot.");
        bool key = baseline is null || baseline.Width != current.Width || baseline.Height != current.Height;
        int[] changes = Enumerable.Range(0, count).Where(i => key ||
            !ReferenceEquals(current.Tiles[i], baseline!.Tiles[i])).ToArray();
        if (changes.Length == 0) yield break;
        int cursor = 0;
        while (cursor < changes.Length)
        {
            int first = cursor, size = Header;
            while (cursor < changes.Length)
            {
                byte[] png = current.Tiles[changes[cursor]].Png;
                var bounds = Bounds(current.Width, current.Height, changes[cursor]);
                ValidatePng(png, bounds.Width, bounds.Height);
                if (cursor > first && size + Entry + png.Length > TargetBatchBytes) break;
                size += Entry + png.Length;
                cursor++;
            }
            byte[] body = new byte[size];
            BinaryPrimitives.WriteInt64BigEndian(body, sequence);
            BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(8), current.Width);
            BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(12), current.Height);
            body[16] = (byte)((first == 0 ? 1 : 0) | (cursor == changes.Length ? 2 : 0) | (key ? 4 : 0));
            body[17] = checked((byte)(cursor-first));
            int offset = Header;
            for (int j = first; j < cursor; j++)
            {
                int i = changes[j];
                byte[] png = current.Tiles[i].Png;
                BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(offset), checked((ushort)i));
                BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(offset+2), png.Length);
                png.CopyTo(body.AsSpan(offset+Entry));
                offset += Entry + png.Length;
            }
            yield return body;
        }
    }

    internal sealed record Update(int Width, int Height, bool Key, IReadOnlyDictionary<int, byte[]> Tiles);

    // Per authenticated receive stream. A complete keyframe is mandatory
    // after connecting or switching from JPEG; incomplete frames never render.
    internal sealed class Receiver
    {
        private long last, pending;
        private int width, height;
        private bool key, initialized;
        private Dictionary<int, byte[]>? tiles;

        internal void Reset()
        {
            if (tiles is not null) throw new InvalidDataException("JPEG interleaved an incomplete tile transaction.");
            pending = 0; width = height = 0; initialized = false;
        }

        internal Update? Accept(ReadOnlySpan<byte> body)
        {
            if (body.Length < Header || body.Length > MaxBatchBytes) throw new InvalidDataException("Invalid display batch size.");
            long seq = BinaryPrimitives.ReadInt64BigEndian(body);
            int w = BinaryPrimitives.ReadInt32BigEndian(body[8..]), h = BinaryPrimitives.ReadInt32BigEndian(body[12..]);
            int count = Count(w,h), flags = body[16], n = body[17];
            bool start = (flags & 1) != 0, end = (flags & 2) != 0, isKey = (flags & 4) != 0;
            if ((flags & ~7) != 0 || n < 1 || n > count || seq <= last || seq <= 0)
                throw new InvalidDataException("Invalid display batch header.");
            if (start)
            {
                if (tiles is not null || (!isKey && (!initialized || width != w || height != h)))
                    throw new InvalidDataException("Missing display keyframe or incomplete prior update.");
                pending = seq; width = w; height = h; key = isKey;
                tiles = new();
            }
            if (tiles is null || pending != seq || width != w || height != h || key != isKey)
                throw new InvalidDataException("Display batch sequence mismatch.");
            int offset = Header;
            for (int i = 0; i < n; i++)
            {
                if (body.Length-offset < Entry) throw new InvalidDataException("Truncated tile entry.");
                int index = BinaryPrimitives.ReadUInt16BigEndian(body[offset..]);
                int length = BinaryPrimitives.ReadInt32BigEndian(body[(offset+2)..]);
                offset += Entry;
                if (length < 1 || length > body.Length-offset || tiles.ContainsKey(index))
                    throw new InvalidDataException("Invalid or duplicate tile.");
                var bounds = Bounds(w,h,index);
                var png = body.Slice(offset,length);
                ValidatePng(png,bounds.Width,bounds.Height);
                tiles.Add(index,png.ToArray());
                offset += length;
            }
            if (offset != body.Length) throw new InvalidDataException("Trailing display bytes.");
            if (!end) return null;
            if (key && tiles.Count != count) throw new InvalidDataException("Incomplete display keyframe.");
            var update = new Update(w,h,key,tiles);
            tiles = null; last = seq; initialized = true;
            return update;
        }
    }
}
