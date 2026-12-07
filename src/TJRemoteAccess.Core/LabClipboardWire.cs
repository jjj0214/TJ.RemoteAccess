// SPDX-License-Identifier: GPL-2.0-or-later
// Bounded clipboard text over the authenticated TLS channel. Manual operations
// retain one-time consent; negotiated automatic synchronization requires a session grant.
using System.Text;

namespace TJ.RemoteAccess.Lab;

internal static class LabClipboardWire
{
    internal const int MaxTextBytes = 16 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static byte[] Request(Guid id)
    {
        if (id == Guid.Empty) throw new InvalidDataException("Missing clipboard request ID.");
        return id.ToByteArray();
    }

    internal static Guid ParseRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16) throw new InvalidDataException("Invalid clipboard request.");
        var id = new Guid(body);
        if (id == Guid.Empty) throw new InvalidDataException("Missing clipboard request ID.");
        return id;
    }

    internal static byte[] Text(Guid id, string text)
    {
        if (id == Guid.Empty || text is null) throw new InvalidDataException("Invalid clipboard text.");
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException("Clipboard text includes forbidden controls.");
        byte[] bytes;
        try { bytes = StrictUtf8.GetBytes(text); }
        catch (EncoderFallbackException ex) { throw new InvalidDataException("Invalid clipboard Unicode.", ex); }
        if (bytes.Length is < 1 or > MaxTextBytes)
            throw new InvalidDataException("Clipboard text exceeds 16 KiB or is empty.");
        byte[] body = new byte[16 + bytes.Length];
        id.TryWriteBytes(body.AsSpan(0, 16));
        bytes.CopyTo(body.AsSpan(16));
        return body;
    }

    internal static (Guid Id, string Text) ParseText(ReadOnlySpan<byte> body)
    {
        if (body.Length < 17 || body.Length > 16 + MaxTextBytes)
            throw new InvalidDataException("Invalid clipboard text length.");
        Guid id = ParseRequest(body[..16]);
        string text;
        try { text = StrictUtf8.GetString(body[16..]); }
        catch (DecoderFallbackException ex)
        { throw new InvalidDataException("Invalid clipboard UTF-8.", ex); }
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException("Clipboard text includes forbidden controls.");
        return (id, text);
    }

    internal static byte[] Decision(Guid id, bool approved)
    {
        byte[] result = new byte[17];
        Request(id).CopyTo(result, 0);
        result[16] = approved ? (byte)1 : (byte)0;
        return result;
    }

    internal static (Guid Id, bool Approved) ParseDecision(ReadOnlySpan<byte> body)
    {
        if (body.Length != 17 || body[16] > 1)
            throw new InvalidDataException("Invalid clipboard decision.");
        return (ParseRequest(body[..16]), body[16] == 1);
    }

    internal static byte[] SyncRequest(Guid id,LabClipboardSyncOp op,string? text=null)
    {
        if(!Enum.IsDefined(op) || (op==LabClipboardSyncOp.Push)!=(text is not null))
            throw new InvalidDataException("Invalid clipboard synchronization request.");
        return SyncEnvelope((byte)op,id,text);
    }
    internal static LabClipboardSyncRequest ParseSyncRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length<17 || !Enum.IsDefined((LabClipboardSyncOp)body[0]))
            throw new InvalidDataException("Invalid clipboard synchronization request.");
        var op=(LabClipboardSyncOp)body[0];
        if(op==LabClipboardSyncOp.Push)
        {
            var data=ParseText(body[1..]);
            return new(data.Id,op,data.Text);
        }
        return new(ParseRequest(body[1..]),op,null);
    }
    internal static byte[] SyncReply(Guid id,LabClipboardSyncStatus status,string? text=null)
    {
        if(!Enum.IsDefined(status) || (status==LabClipboardSyncStatus.Text)!=(text is not null))
            throw new InvalidDataException("Invalid clipboard synchronization reply.");
        return SyncEnvelope((byte)status,id,text);
    }
    internal static LabClipboardSyncReply ParseSyncReply(ReadOnlySpan<byte> body)
    {
        if(body.Length<17 || !Enum.IsDefined((LabClipboardSyncStatus)body[0]))
            throw new InvalidDataException("Invalid clipboard synchronization reply.");
        var status=(LabClipboardSyncStatus)body[0];
        if(status==LabClipboardSyncStatus.Text)
        {
            var data=ParseText(body[1..]);
            return new(data.Id,status,data.Text);
        }
        return new(ParseRequest(body[1..]),status,null);
    }
    private static byte[] SyncEnvelope(byte type,Guid id,string? text)
    {
        byte[] data=text is null?Request(id):Text(id,text);
        var result=new byte[data.Length+1];result[0]=type;
        data.CopyTo(result,1);return result;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();
    internal static bool Changed(uint baseline,uint current) => current!=0 && current!=baseline;
}

internal enum LabClipboardSyncOp : byte { Start=1,Poll=2,Push=3,Stop=4 }
internal enum LabClipboardSyncStatus : byte { Denied=0,Ok=1,Text=2,Busy=3 }
internal readonly record struct LabClipboardSyncRequest(Guid Id,LabClipboardSyncOp Op,string? Text);
internal readonly record struct LabClipboardSyncReply(Guid Id,LabClipboardSyncStatus Status,string? Text);
