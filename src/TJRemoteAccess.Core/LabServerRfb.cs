// SPDX-License-Identifier: GPL-2.0-or-later
#if TJRA_STANDALONE_PREVIEW
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Lab;

internal sealed partial class LabServerForm
{
    private readonly Button _rfbButton=new(){Text="VNC LAN (experimental)...",AutoSize=true};
    private LabSharedFrameStore? _runningFrames;
    private sealed record RfbLease(TcpListener Listener,CancellationTokenSource Stop,
        LabSharedFrameStore Frames,long Generation,LabLanDiscovery.Subnet Subnet,IPAddress Peer,string Password);
    private RfbLease? _rfb;

    private void ToggleRfb()
    {
        if(_rfb is not null){StopRfb();return;}
        var frames=_runningFrames;
        var run=_shutdown;
        if(!_running || frames is null || run is null ||
           !IsDesktopAvailable(frames,frames.DesktopGeneration))
        {
            MessageBox.Show(this,"Start Server on the normal Windows desktop first.","VNC LAN");
            return;
        }
        var subnets=LabLanDiscovery.GetSubnets().Where(x=>LabLanDiscovery.IsPrivate(x.Local)).ToArray();
        if(subnets.Length==0){MessageBox.Show(this,"No eligible private IPv4 interface.","VNC LAN");return;}
        using var form=new Form{Text="Temporary VNC LAN access",Width=630,Height=415,
            StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false};
        DesktopUi.FormStyle(form);DesktopUi.FitWorkArea(form);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=6,Padding=new Padding(12),AutoScroll=true};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,140));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<6;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var warning=new Label{AutoSize=true,Text="Standard VNC is NOT encrypted. Use only a trusted, private network. " +
            "Never forward the port to the Internet. One phone IP, one approved session, maximum 15 minutes. " +
            "The generated eight-character password is separate from TJ.RemoteAccess ID/IP passwords. " +
            "VNC stops on lock/UAC, Server stop, session close or a non-lossless preset."};
        DesktopUi.Wrap(warning,layout,28);
        layout.Controls.Add(warning,0,0);layout.SetColumnSpan(warning,2);
        var local=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
        local.Items.AddRange(subnets.Select(x=>(object)x.Local.ToString()).ToArray());local.SelectedIndex=0;
        var peer=new TextBox{Width=180,PlaceholderText="Phone private IPv4"};
        var port=new NumericUpDown{Minimum=1024,Maximum=65535,Value=5901,Width=95};
        var agree=new CheckBox{Text="I understand the unencrypted LAN restriction",AutoSize=true};
        var start=new Button{Text="Enable for one session",DialogResult=DialogResult.OK,Enabled=false,AutoSize=true};
        var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel,AutoSize=true};
        agree.CheckedChanged+=(_,_)=>start.Enabled=agree.Checked;
        void Add(int row,string name,Control control)
        { layout.Controls.Add(new Label{Text=name,AutoSize=true,Anchor=AnchorStyles.Left},0,row);layout.Controls.Add(control,1,row); }
        Add(1,"Local interface",local);Add(2,"Phone IP",peer);Add(3,"TCP port",port);
        layout.Controls.Add(agree,0,4);layout.SetColumnSpan(agree,2);
        var bar=DesktopUi.Actions();bar.Controls.Add(start);bar.Controls.Add(cancel);
        layout.Controls.Add(bar,0,5);layout.SetColumnSpan(bar,2);form.Controls.Add(layout);form.CancelButton=cancel;
        if(form.ShowDialog(this)!=DialogResult.OK||!agree.Checked)return;
        var subnet=subnets[local.SelectedIndex];
        if(!IPAddress.TryParse(peer.Text.Trim(),out var phone)||!LabLanDiscovery.IsPrivate(phone)||
           phone.Equals(subnet.Local)||!subnet.Contains(phone))
        {MessageBox.Show(this,"The phone must have a distinct private IPv4 address on the selected local subnet.","VNC LAN");return;}
        long generation=frames.DesktopGeneration;
        bool tiles;
        lock(_guard)
        {
            if(!_running || !ReferenceEquals(_runningFrames,frames)||!ReferenceEquals(_shutdown,run)||
                run.IsCancellationRequested||!IsDesktopAvailable(frames,generation))return;
            if(_sessions.Count==0)frames.Configure(LabDisplaySettings.Sharp);
            tiles=frames.Settings.UsesTiles;
        }
        if(!tiles)
        {
            MessageBox.Show(this,"Switch the active Controller to Sharp Text or Lossless first.","VNC LAN");
            return;
        }
        var listener=new TcpListener(subnet.Local,(int)port.Value);
        CancellationTokenSource? stop=null;
        try
        {
            listener.Server.ExclusiveAddressUse=true;
            listener.Start(1);
            stop=CancellationTokenSource.CreateLinkedTokenSource(run.Token);
            stop.CancelAfter(TimeSpan.FromMinutes(15));
            var lease=new RfbLease(listener,stop,frames,generation,subnet,phone,LabRfbProtocol.TemporaryPassword());
            _rfb=lease;
            _rfbButton.Text="Stop VNC LAN";
            Log("Temporary VNC LAN enabled on "+subnet.Local+":"+port.Value+" for one specified private peer; local approval required.");
            _=Task.Run(()=>RunRfbLeaseAsync(lease));
            MessageBox.Show(this,"Remote Ripple address: "+subnet.Local+":"+port.Value+
                "\nTemporary VNC password: "+lease.Password+
                "\n\nUse the specified phone, then approve its incoming request locally.\n" +
                "No firewall rules or router forwarding were created. Connection is NOT encrypted.",
                "VNC LAN - temporary password",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        catch(Exception ex) when(ex is SocketException or InvalidOperationException or IOException or AuthenticationException)
        {
            if(_rfb is { } current && ReferenceEquals(current.Listener,listener))StopRfb();
            else { stop?.Cancel();stop?.Dispose();listener.Stop(); }
            MessageBox.Show(this,"VNC LAN could not start: "+ex.Message,"VNC LAN",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    private void StopRfb()
    {
        var old=_rfb;
        _rfb=null;
        _rfbButton.Text="VNC LAN (experimental)...";
        if(old is null)return;
        try{old.Stop.Cancel();}catch(ObjectDisposedException){}
        old.Listener.Stop();
    }

    private async Task RunRfbLeaseAsync(RfbLease lease)
    {
        var token=lease.Stop.Token;
        using var cancelListener=token.Register(()=>{try{lease.Listener.Stop();}catch(SocketException){}});
        async Task ObserveDesktop()
        {
            try
            {
                var invalidated=lease.Frames.WaitForDesktopInvalidationAsync(lease.Generation,token);
                while(!token.IsCancellationRequested)
                {
                    await Task.WhenAny(invalidated,Task.Delay(1000,token)).ConfigureAwait(false);
                    if(invalidated.IsCompleted||!lease.Frames.Settings.UsesTiles||
                       !LabLanDiscovery.GetSubnets(lease.Subnet.Local).Any(x=>x.Contains(lease.Peer)))
                    { if(!token.IsCancellationRequested)lease.Stop.Cancel();break; }
                }
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch(Exception ex)when(ex is System.Net.NetworkInformation.NetworkInformationException or SocketException or InvalidOperationException)
            {
                if(!token.IsCancellationRequested)lease.Stop.Cancel();
            }
        }
        var watch=ObserveDesktop();
        try
        {
            // A fixed peer and temporary password do not grant desktop access.
            // At most five connections/attempts are accepted per local lease.
            for(int attempt=0;attempt<5&&!token.IsCancellationRequested;attempt++)
            {
                using var tcp=await lease.Listener.AcceptTcpClientAsync(token);
                if(tcp.Client.RemoteEndPoint is not IPEndPoint remote||!remote.Address.Equals(lease.Peer)||
                    !lease.Subnet.Contains(remote.Address)||
                    !LabLanDiscovery.GetSubnets(lease.Subnet.Local).Any(x=>x.Contains(remote.Address)))
                    continue;
                tcp.NoDelay=true;
                using var stream=tcp.GetStream();
                using var abort=token.Register(()=>tcp.Dispose());
                Guid session=Guid.NewGuid();
                bool registered=false;
                byte previousWheel=0;
                // Raw RFB uses a fixed ServerInit size; retire rather than map old coordinates.
                Rectangle? rfbDesktop = null;
                LabDisplaySnapshot? CurrentRfbFrame()
                {
                    var frame = lease.Frames.Latest;
                    if (frame?.DesktopBounds is not Rectangle bounds || bounds != CurrentDesktop) return null;
                    if (rfbDesktop is Rectangle established && established != bounds)
                        throw new AuthenticationException("VNC desktop changed; reconnect with local approval.");
                    rfbDesktop = bounds;
                    return frame.Tiles;
                }
                void EnsureAuthorized()
                {
                    token.ThrowIfCancellationRequested();
                    lock(_guard)
                    {
                        if(!_running||!ReferenceEquals(_runningFrames,lease.Frames)||
                           !_sessions.Contains(session)||!lease.Frames.Settings.UsesTiles||
                           !IsDesktopAvailable(lease.Frames,lease.Generation)||
                           (rfbDesktop is Rectangle established && established != CurrentDesktop))
                            throw new AuthenticationException("VNC session is no longer authorized.");
                    }
                }
                try
                {
                    var role=await LabRfbProtocol.AuthenticateAsync(stream,lease.Password,async ct=>
                    {
                        if(ct.IsCancellationRequested||!IsDesktopAvailable(lease.Frames,lease.Generation))return null;
                        var decision=new LabInteractiveDecision();
                        PromptInteractive(remote.Address.ToString(),decision,ct,vnc:true);
                        var choice=await decision.Completion.WaitAsync(ct);
                        if(choice is null)return null;
                        lock(_guard)
                        {
                            if(ct.IsCancellationRequested||!_running||!ReferenceEquals(_runningFrames,lease.Frames)||
                                _sessions.Count>=3||!lease.Frames.Settings.UsesTiles||
                                !IsDesktopAvailable(lease.Frames,lease.Generation))return null;
                            _sessions.Add(session);registered=true;
                            if(choice.Role==LabRole.Controller&&_controller is null)
                            {_controller=session;return LabRole.Controller;}
                            return LabRole.ViewOnly;
                        }
                    },token);
                    Log("VNC LAN local approval granted ("+role+"). Session="+session.ToString("N")[..8]);
                    await LabRfbProtocol.RunAsync(stream,role,CurrentRfbFrame,EnsureAuthorized,
                        (key,down)=>
                        {
                            lock(_guard)
                            {
                                EnsureAuthorized();
                                if(_controller==session)LabNativeInput.ApplyKey(_pressedKeys,key,down);
                            }
                        },
                        (x,y,buttons)=>
                        {
                            lock(_guard)
                            {
                                EnsureAuthorized();
                                if(_controller!=session)return;
                                byte native=(byte)((buttons&1)|((buttons&2)<<1)|((buttons&4)>>1));
                                LabNativeInput.ApplyPointer(rfbDesktop ?? throw new AuthenticationException("VNC desktop unavailable."),
                                    x,y,native,ref _pressedMouse);
                                byte wheel=(byte)(buttons&24);
                                if((wheel&8)!=0&&(previousWheel&8)==0)LabNativeInput.ApplyWheel(120);
                                if((wheel&16)!=0&&(previousWheel&16)==0)LabNativeInput.ApplyWheel(-120);
                                previousWheel=wheel;
                            }
                        },token);
                }
                catch(Exception ex) when(ex is IOException or AuthenticationException or InvalidDataException or
                    OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
                { if(!token.IsCancellationRequested)Log("VNC LAN connection ended: "+ex.GetType().Name); }
                finally
                {
                    lock(_guard)
                    {
                        if(registered)_sessions.Remove(session);
                        if(_controller==session)
                        {
                            LabNativeInput.ReleaseAll(_pressedKeys,ref _pressedMouse);_controller=null;
                        }
                        if(_sessions.Count==0)lease.Frames.ClearLatest();
                    }
                    if(registered)Log("VNC LAN session closed; input state released.");
                }
                if(registered)break; // never silently authorize a reconnect
                await Task.Delay(500,token);
            }
        }
        catch(Exception ex)when(ex is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
        { if(!token.IsCancellationRequested)Log("VNC LAN listener ended: "+ex.GetType().Name); }
        finally
        {
            lease.Stop.Cancel();lease.Listener.Stop();
            await watch;
            lease.Stop.Dispose();
            try
            {
                if(!IsDisposed)BeginInvoke(new Action(()=>{
                    if(ReferenceEquals(_rfb,lease)){_rfb=null;_rfbButton.Text="VNC LAN (experimental)...";}
                    Log("Temporary VNC LAN disabled.");
                }));
            }
            catch(InvalidOperationException){}
        }
    }
}
#endif
