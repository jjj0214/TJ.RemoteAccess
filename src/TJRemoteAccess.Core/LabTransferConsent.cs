// SPDX-License-Identifier: GPL-2.0-or-later
// Explicit on-device consent for every file transfer. Remote peers do not select local paths.
using System.Windows.Forms;

namespace TJ.RemoteAccess.Lab;

internal static class LabTransferConsent
{
    internal static Task<bool> ApproveUploadAsync(Form owner, LabFileOffer offer,
        string peerDescription, CancellationToken stop, string? sharedRoot = null, Func<bool>? authorized = null) =>
        RequestApprovalAsync(owner,
            "An authenticated remote Viewer requests to SEND a file to this PC.\n\n" +
            "Viewer: " + peerDescription + "\nFile: " + offer.FileName +
            "\nSize: " + offer.Length.ToString("N0") + " bytes\nDestination: " +
            (sharedRoot ?? LabFileReceiver.ServerReceivedDirectory) +
            (offer.TargetFolder.Length == 0 ? "" : "/" + offer.TargetFolder) +
            "\n\nApprove this transfer?", "TJ.RemoteAccess - Incoming file",
            authorized ?? (() => !stop.IsCancellationRequested), stop);

    internal static async Task<bool> RequestApprovalAsync(Form owner,string question,string title,
        Func<bool> authorized,CancellationToken stop)
    {
        if (owner.IsDisposed || !owner.IsHandleCreated || stop.IsCancellationRequested || !authorized()) return false;
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        long expires=Environment.TickCount64+45_000;
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                try
                {
                    if(owner.IsDisposed||stop.IsCancellationRequested||!authorized()||Environment.TickCount64>=expires)
                    {completion.TrySetResult(false);return;}
                    using var dialog=new Form {
                        Text=title,TopMost=true,StartPosition=FormStartPosition.CenterScreen,
                        Width=580,Height=340,MinimizeBox=false,MaximizeBox=false,
                        AutoScaleMode=AutoScaleMode.Dpi
                    };
                    var layout=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=3};
                    layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    var text=new TextBox {Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,Text=question};
                    var countdown=new Label {AutoSize=true};
                    var actions=new FlowLayoutPanel {AutoSize=true,Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
                    var deny=new Button {Text="Deny",AutoSize=true,DialogResult=DialogResult.No};
                    var approve=new Button {Text="Approve",AutoSize=true,DialogResult=DialogResult.Yes};
                    actions.Controls.Add(deny);actions.Controls.Add(approve);
                    layout.Controls.Add(text,0,0);layout.Controls.Add(countdown,0,1);layout.Controls.Add(actions,0,2);
                    dialog.Controls.Add(layout);dialog.AcceptButton=deny;dialog.CancelButton=deny;
                    using var timer=new System.Windows.Forms.Timer {Interval=200};
                    void Refresh()
                    {
                        long remaining=expires-Environment.TickCount64;
                        if(remaining<=0||stop.IsCancellationRequested||!authorized()||owner.IsDisposed||completion.Task.IsCompleted)
                        {dialog.DialogResult=DialogResult.No;dialog.Close();return;}
                        countdown.Text="Approval expires in "+((remaining+999)/1000)+" seconds.";
                    }
                    timer.Tick+=(_,_)=>Refresh();
                    dialog.Shown+=(_,_)=>{deny.Focus();Refresh();};
                    timer.Start();
                    var answer=owner.Visible&&owner.WindowState!=FormWindowState.Minimized?
                        dialog.ShowDialog(owner):dialog.ShowDialog();
                    timer.Stop();
                    completion.TrySetResult(answer==DialogResult.Yes&&authorized()&&!stop.IsCancellationRequested&&Environment.TickCount64<expires);
                }
                catch(Exception ex){completion.TrySetException(ex);}
            }));
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(50),stop).ConfigureAwait(false);
        }
        catch(Exception ex)when(ex is InvalidOperationException or ObjectDisposedException or TimeoutException or OperationCanceledException)
        {completion.TrySetResult(false);return false;}
    }

    internal static async Task<string?> SelectServerFileAsync(Form owner,
        string peerDescription, CancellationToken stop)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (owner.IsDisposed || !owner.IsHandleCreated) return null;
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (owner.IsDisposed) { completion.TrySetResult(null); return; }
                    var approve = MessageBox.Show(owner,
                        "An authenticated remote Viewer requests to RECEIVE a file from this PC.\n\n" +
                        "Viewer: " + peerDescription + "\n\nSelect one file to share? " +
                        "Only files explicitly chosen here can be sent.",
                        "TJ.RemoteAccess - Remote file request",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2);
                    if (approve != DialogResult.Yes)
                    {
                        completion.TrySetResult(null); return;
                    }
                    using var pick = new OpenFileDialog {
                        Title = "Choose file to send to Viewer", Filter = "All files (*.*)|*.*",
                        CheckFileExists = true, Multiselect = false
                    };
                    completion.TrySetResult(pick.ShowDialog(owner) == DialogResult.OK
                        ? pick.FileName : null);
                }
                catch (Exception e) { completion.TrySetException(e); }
            }));
            return await completion.Task.WaitAsync(TimeSpan.FromMinutes(2), stop)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or
            TimeoutException or OperationCanceledException)
        {
            return null;
        }
    }
}
