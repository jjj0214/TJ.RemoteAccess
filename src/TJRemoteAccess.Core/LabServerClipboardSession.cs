// SPDX-License-Identifier: GPL-2.0-or-later
// On-device-approved text clipboard operations on the pinned TLS channel.
// Automatic synchronization is negotiated and granted only for this Controller session.
using System.Net.Security;
using System.Security.Authentication;
using System.Windows.Forms;

namespace TJ.RemoteAccess.Lab;

internal sealed class LabServerClipboardSession
{
    private readonly Form _owner;
    private readonly SslStream _tls;
    private readonly SemaphoreSlim _writer;
    private readonly string _peer;
    private readonly Func<bool> _authorized;
    private uint? _syncSequence;
    private long _lastSyncRequest;
    private long _lastSyncStart;

    internal LabServerClipboardSession(Form owner, SslStream tls,
        SemaphoreSlim writer, string peer, Func<bool> authorized)
    {
        _owner = owner;
        _tls = tls;
        _writer = writer;
        _peer = peer;
        _authorized = authorized;
    }

    internal static bool IsClipboardMessage(LabMessage type) =>
        type is LabMessage.ClipboardSet or LabMessage.ClipboardGet;

    internal async Task HandleAsync(LabPacket packet, CancellationToken stop)
    {
        if (!_authorized() || stop.IsCancellationRequested)
            throw new AuthenticationException("Clipboard action requires a current Controller on the normal desktop.");
        if (packet.Type == LabMessage.ClipboardSet)
        {
            var change = LabClipboardWire.ParseText(packet.Payload);
            bool approved = await LabClipboardConsent.SetTextAsync(
                _owner, change.Text, _peer, _authorized, stop).ConfigureAwait(false);
            if (!_authorized() || stop.IsCancellationRequested)
                throw new AuthenticationException("Clipboard permission revoked during approval.");
            await LabWire.WriteAsync(_tls, _writer, LabMessage.ClipboardDecision,
                LabClipboardWire.Decision(change.Id, approved), stop).ConfigureAwait(false);
            return;
        }
        if (packet.Type == LabMessage.ClipboardGet)
        {
            Guid id = LabClipboardWire.ParseRequest(packet.Payload);
            string? text = await LabClipboardConsent.GetTextAsync(
                _owner, _peer, _authorized, stop).ConfigureAwait(false);
            if (!_authorized() || stop.IsCancellationRequested)
                throw new AuthenticationException("Clipboard permission revoked during approval.");
            if (text is null)
                await LabWire.WriteAsync(_tls, _writer, LabMessage.ClipboardDecision,
                    LabClipboardWire.Decision(id, false), stop).ConfigureAwait(false);
            else
                await LabWire.WriteAsync(_tls, _writer, LabMessage.ClipboardText,
                    LabClipboardWire.Text(id, text), stop).ConfigureAwait(false);
            return;
        }
        throw new InvalidDataException("Unsupported clipboard request.");
    }

    internal async Task<byte[]> PrepareSyncReplyAsync(LabClipboardSyncRequest request,bool fileApprovalPending,CancellationToken stop)
    {
        if(!LabWire.HasClipboardSync(_tls.NegotiatedApplicationProtocol))
            throw new InvalidDataException("Clipboard sync was not negotiated.");
        var status=LabClipboardSyncStatus.Denied;
        string? text=null;
        if(request.Op==LabClipboardSyncOp.Stop)
        {
            _syncSequence=null;
            status=LabClipboardSyncStatus.Ok;
        }
        else if(!_authorized() || stop.IsCancellationRequested)
        {
            _syncSequence=null;
        }
        else if(fileApprovalPending)
        {
            status=LabClipboardSyncStatus.Busy;
        }
        else if(request.Op==LabClipboardSyncOp.Start || _syncSequence.HasValue)
        {
            long now=Environment.TickCount64;
            if((_lastSyncRequest!=0 && now-_lastSyncRequest<60) ||
                (request.Op==LabClipboardSyncOp.Start && _lastSyncStart!=0 && now-_lastSyncStart<30000))
                status=LabClipboardSyncStatus.Busy;
            else
            {
                _lastSyncRequest=now;
                if(request.Op==LabClipboardSyncOp.Start){_syncSequence=null;_lastSyncStart=now;}
                var result=await LabClipboardConsent.SyncAsync(_owner,request,_syncSequence??0,_peer,_authorized,stop).ConfigureAwait(false);
                if(!_authorized() || stop.IsCancellationRequested)
                    throw new AuthenticationException("Clipboard synchronization authorization revoked.");
                status=result.Status;text=result.Text;
                if(status==LabClipboardSyncStatus.Denied) _syncSequence=null;
                else if(status!=LabClipboardSyncStatus.Busy) _syncSequence=result.Sequence;
            }
        }
        return LabClipboardWire.SyncReply(request.Id,status,text);
    }

    internal async Task SendSyncReplyAsync(byte[] reply,CancellationToken stop)
    {
        try
        {
            if(reply[0]==(byte)LabClipboardSyncStatus.Text && !_authorized())
                throw new AuthenticationException("Clipboard synchronization authorization revoked.");
            await LabWire.WriteAsync(_tls,_writer,LabMessage.ClipboardSyncReply,reply,stop).ConfigureAwait(false);
        }
        finally{Array.Clear(reply);}
    }
}
