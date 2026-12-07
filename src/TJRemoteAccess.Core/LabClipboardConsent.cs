// SPDX-License-Identifier: GPL-2.0-or-later
// Clipboard transport is opt-in per operation or per authenticated session.
// Clipboard APIs run ONLY on the logged-in user's STA UI thread, never LocalSystem.
using System.Windows.Forms;

namespace TJ.RemoteAccess.Lab;

internal static class LabClipboardConsent
{
    internal static async Task<bool> SetTextAsync(Form owner, string text,
        string peer, Func<bool> authorized, CancellationToken stop)
    {
        if (owner.IsDisposed || !owner.IsHandleCreated || !authorized()) return false;
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (owner.IsDisposed || !authorized())
                    { signal.TrySetResult(false); return; }
                    var answer = MessageBox.Show(owner,
                        "The authenticated remote Controller requests to PASTE text " +
                        "into this PC's clipboard.\n\n" +
                        "Viewer: " + peer + "\nLength: " + text.Length.ToString("N0") +
                        " characters\n\nApprove this one-time clipboard change?",
                        "TJ.RemoteAccess - Remote clipboard write",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes || !authorized() || stop.IsCancellationRequested)
                    { signal.TrySetResult(false); return; }
                    Clipboard.SetText(text, TextDataFormat.UnicodeText);
                    signal.TrySetResult(true);
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException
                    or InvalidOperationException or System.Threading.ThreadStateException)
                { signal.TrySetResult(false); }
            }));
            return await signal.Task.WaitAsync(TimeSpan.FromMinutes(2), stop).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException
            or TimeoutException or OperationCanceledException)
        { return false; }
    }

    internal static async Task<string?> GetTextAsync(Form owner, string peer,
        Func<bool> authorized, CancellationToken stop)
    {
        if (owner.IsDisposed || !owner.IsHandleCreated || !authorized()) return null;
        var signal = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (owner.IsDisposed || !authorized())
                    { signal.TrySetResult(null); return; }
                    var answer = MessageBox.Show(owner,
                        "The authenticated remote Controller requests the contents " +
                        "of THIS PC's text clipboard. It may contain secrets.\n\n" +
                        "Viewer: " + peer + "\n\nShare only this one text value?",
                        "TJ.RemoteAccess - Remote clipboard read",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes || !authorized() || stop.IsCancellationRequested ||
                        !Clipboard.ContainsText(TextDataFormat.UnicodeText))
                    { signal.TrySetResult(null); return; }
                    string text = Clipboard.GetText(TextDataFormat.UnicodeText);
                    // Reject unbounded or malformed content instead of silently truncating.
                    LabClipboardWire.Text(Guid.NewGuid(), text);
                    signal.TrySetResult(text);
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException
                    or InvalidDataException or InvalidOperationException
                    or System.Threading.ThreadStateException)
                { signal.TrySetResult(null); }
            }));
            return await signal.Task.WaitAsync(TimeSpan.FromMinutes(2), stop).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException
            or TimeoutException or OperationCanceledException)
        { return null; }
    }

    internal readonly record struct SyncResult(LabClipboardSyncStatus Status,uint Sequence,string? Text=null);

    // The UI delegate rechecks the exact live controller and deadline before
    // reading/writing. An expired queued delegate must not apply clipboard data.
    internal static async Task<SyncResult> SyncAsync(Form owner,LabClipboardSyncRequest request,
        uint sequence,string peer,Func<bool> authorized,CancellationToken stop)
    {
        var denied=new SyncResult(LabClipboardSyncStatus.Denied,sequence);
        var busy=new SyncResult(LabClipboardSyncStatus.Busy,sequence);
        if(owner.IsDisposed || !owner.IsHandleCreated || !authorized() || stop.IsCancellationRequested) return denied;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(request.Op==LabClipboardSyncOp.Start?TimeSpan.FromSeconds(25):TimeSpan.FromSeconds(1));
        var token=deadline.Token;
        var signal=new TaskCompletionSource<SyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                try
                {
                    bool Allowed()=>!owner.IsDisposed && !token.IsCancellationRequested && authorized();
                    if(!Allowed()){signal.TrySetResult(denied);return;}
                    if(request.Op==LabClipboardSyncOp.Start)
                    {
                        if(!PromptSyncGrant(owner,peer,Allowed,token) || !Allowed()){signal.TrySetResult(denied);return;}
                        uint initial=LabClipboardWire.GetClipboardSequenceNumber();
                        signal.TrySetResult(initial==0?denied:new SyncResult(LabClipboardSyncStatus.Ok,initial));
                        return;
                    }
                    uint current=LabClipboardWire.GetClipboardSequenceNumber();
                    if(current==0){signal.TrySetResult(busy);return;}
                    if(request.Op==LabClipboardSyncOp.Push)
                    {
                        if(!Allowed()){signal.TrySetResult(denied);return;}
                        Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText,request.Text!),true,0,0);
                        uint written=LabClipboardWire.GetClipboardSequenceNumber();
                        signal.TrySetResult(written==0?denied:new SyncResult(LabClipboardSyncStatus.Ok,written));
                        return;
                    }
                    if(request.Op!=LabClipboardSyncOp.Poll){signal.TrySetResult(denied);return;}
                    if(!LabClipboardWire.Changed(sequence,current)){signal.TrySetResult(new(LabClipboardSyncStatus.Ok,sequence));return;}
                    string? text=null;
                    if(Allowed() && Clipboard.ContainsText(TextDataFormat.UnicodeText))
                    {
                        text=Clipboard.GetText(TextDataFormat.UnicodeText);
                        try{LabClipboardWire.Text(request.Id,text);}
                        catch(InvalidDataException){text=null;} // non-transferable content is not logged
                    }
                    if(!Allowed()){signal.TrySetResult(denied);return;}
                    if(LabClipboardWire.GetClipboardSequenceNumber()!=current){signal.TrySetResult(busy);return;}
                    signal.TrySetResult(text is null?new(LabClipboardSyncStatus.Ok,current):new(LabClipboardSyncStatus.Text,current,text));
                }
                catch(Exception ex) when(ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException or
                    InvalidDataException or System.Threading.ThreadStateException)
                {signal.TrySetResult(busy);}
            }));
            return await signal.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){return request.Op==LabClipboardSyncOp.Start?denied:busy;}
        catch(InvalidOperationException){return denied;}
        finally{deadline.Cancel();}
    }

    private static bool PromptSyncGrant(Form owner,string peer,Func<bool> allowed,CancellationToken stop)
    {
        if(!allowed())return false;
        using var dialog=new Form{
            Text="TJ.RemoteAccess - Automatic clipboard",Width=560,Height=290,
            StartPosition=FormStartPosition.CenterScreen,MinimizeBox=false,MaximizeBox=false,
            FormBorderStyle=FormBorderStyle.FixedDialog,AutoScaleMode=AutoScaleMode.Dpi
        };
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new System.Windows.Forms.Padding(16),ColumnCount=1,RowCount=2};
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var note=new Label{Dock=DockStyle.Fill,Text="Allow automatic two-way plain-text clipboard sharing for this connection only?\n\nViewer: "+peer+
            "\nNewly copied text may contain secrets. Existing clipboard text is not sent on enabling.\n\nExpires after 25 seconds. Disconnect to revoke.",AutoSize=false};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
        var deny=new Button{Text="Deny",AutoSize=true,DialogResult=DialogResult.No};
        var allow=new Button{Text="Allow this session",AutoSize=true,DialogResult=DialogResult.Yes};
        actions.Controls.Add(deny);actions.Controls.Add(allow);layout.Controls.Add(note,0,0);layout.Controls.Add(actions,0,1);
        dialog.Controls.Add(layout);dialog.CancelButton=deny;dialog.AcceptButton=deny;
        using var timer=new System.Windows.Forms.Timer{Interval=200};
        timer.Tick+=(_,_)=>{if(stop.IsCancellationRequested||!allowed())dialog.DialogResult=DialogResult.No;};
        dialog.Shown+=(_,_)=>{deny.Focus();timer.Start();};
        return dialog.ShowDialog(owner)==DialogResult.Yes&&allowed()&&!stop.IsCancellationRequested;
    }
}
