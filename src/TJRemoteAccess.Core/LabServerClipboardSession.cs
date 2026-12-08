// SPDX-License-Identifier: GPL-2.0-or-later
// One-time clipboard approval plus an explicit, session-bound auto-sync option.
// No file paths or clipboard contents are logged.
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
    private readonly Func<bool> _syncAllowed;
    private Guid? _syncId;
    private LabClipboardSyncState? _syncState;

    internal LabServerClipboardSession(Form owner, SslStream tls,
        SemaphoreSlim writer, string peer, Func<bool> authorized, Func<bool> syncAllowed)
    {
        _owner = owner;
        _tls = tls;
        _writer = writer;
        _peer = peer;
        _authorized = authorized;
        _syncAllowed = syncAllowed;
    }

    internal static bool IsClipboardMessage(LabMessage type) =>
        type is LabMessage.ClipboardSet or LabMessage.ClipboardGet or
            LabMessage.ClipboardSyncStart or LabMessage.ClipboardSyncExchange or LabMessage.ClipboardSyncStop;

    internal async Task HandleAsync(LabPacket packet, CancellationToken stop)
    {
        if (!_authorized() || stop.IsCancellationRequested)
            throw new AuthenticationException("Clipboard action requires a current Controller on the normal desktop.");
        if (packet.Type is LabMessage.ClipboardSyncStart or LabMessage.ClipboardSyncExchange or LabMessage.ClipboardSyncStop)
        { await HandleSyncAsync(packet, stop).ConfigureAwait(false); return; }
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
    private bool SyncAuthorized(CancellationToken stop) =>
        !stop.IsCancellationRequested && _authorized() && _syncAllowed();

    private async Task HandleSyncAsync(LabPacket packet, CancellationToken stop)
    {
        if (!LabWire.HasClipboardSync(_tls.NegotiatedApplicationProtocol))
            throw new InvalidDataException("Clipboard sync was not negotiated.");
        if (packet.Type == LabMessage.ClipboardSyncStop)
        {
            Guid id = LabClipboardWire.ParseRequest(packet.Payload);
            if (_syncId == id) { _syncId = null; _syncState = null; }
            return;
        }
        if (packet.Type == LabMessage.ClipboardSyncStart)
        {
            Guid id = LabClipboardWire.ParseRequest(packet.Payload);
            _syncId = null; _syncState = null;
            LabClipboardSyncState? baseline = await LabClipboardConsent.OnSyncDesktopAsync<LabClipboardSyncState?>(
                _owner, () => SyncAuthorized(stop),
                () => new LabClipboardSyncState(LabClipboardWire.SyncValue(Clipboard.GetText(TextDataFormat.UnicodeText))),
                null, stop).ConfigureAwait(false);
            bool accepted = baseline is not null && SyncAuthorized(stop);
            if (accepted) { _syncId = id; _syncState = baseline; }
            await LabWire.WriteAsync(_tls, _writer, LabMessage.ClipboardSyncDecision,
                LabClipboardWire.Decision(id, accepted), stop).ConfigureAwait(false);
            return;
        }
        var request = LabClipboardWire.ParseSync(packet.Payload);
        if (request.Status != LabClipboardWire.SyncStatus.Ready)
            throw new InvalidDataException("Invalid clipboard sync request status.");
        var state = _syncState;
        var reply = new LabClipboardWire.SyncPacket(request.Id, LabClipboardWire.SyncStatus.Revoked, null);
        if (_syncId.HasValue && state is not null && SyncAuthorized(stop))
        {
            var busy = new LabClipboardWire.SyncPacket(request.Id, LabClipboardWire.SyncStatus.Busy, null);
            reply = await LabClipboardConsent.OnSyncDesktopAsync(_owner, () => SyncAuthorized(stop), () =>
            {
                string? local = LabClipboardWire.SyncValue(Clipboard.GetText(TextDataFormat.UnicodeText));
                string? changed = state.Changed(local);
                // If both peers copied concurrently, the Server's new text wins this exchange.
                if (changed is null && request.Value is not null)
                {
                    if (!SyncAuthorized(stop)) return busy;
                    Clipboard.SetText(request.Value, TextDataFormat.UnicodeText);
                    local = request.Value;
                }
                state.Commit(local);
                return new LabClipboardWire.SyncPacket(request.Id, LabClipboardWire.SyncStatus.Ready, changed);
            }, busy, stop).ConfigureAwait(false);
        }
        if (!SyncAuthorized(stop))
            reply = new(request.Id, LabClipboardWire.SyncStatus.Revoked, null);
        if (reply.Status == LabClipboardWire.SyncStatus.Revoked) { _syncId = null; _syncState = null; }
        await LabWire.WriteAsync(_tls, _writer, LabMessage.ClipboardSyncReply,
            LabClipboardWire.Sync(reply.Id, reply.Status, reply.Value), stop).ConfigureAwait(false);
    }
}
