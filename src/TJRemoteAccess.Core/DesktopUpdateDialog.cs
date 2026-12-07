// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Updates;

internal sealed record DesktopUpdatePreferences(string Channel, bool AutoCheck)
{
    private static string FileName(DesktopUpdateKind kind) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TJ.RemoteAccess",
        "desktop-update-"+kind.ToString().ToLowerInvariant()+".json");
    internal static DesktopUpdatePreferences Load(DesktopUpdateKind kind)
    {
        try
        {
            string path=FileName(kind);
            if (File.Exists(path) && new FileInfo(path).Length<=4096)
            {
                var p=JsonSerializer.Deserialize<DesktopUpdatePreferences>(File.ReadAllText(path));
                if (p is not null && DesktopUpdateCatalog.AllowedBranch(p.Channel)) return p;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return new(DesktopUpdateCatalog.PreviewBranch,false);
    }
    internal void Save(DesktopUpdateKind kind)
    {
        string path=FileName(kind);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(tmp,JsonSerializer.Serialize(this)); File.Move(tmp,path,true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}

internal static class DesktopUpdateDialog
{
    internal static Button CreateButton(Form owner,DesktopUpdateKind kind,
        Func<DesktopUpdate,string?,CancellationToken,Task>? restartManager=null)
    {
        string label=kind==DesktopUpdateKind.Manager?"Update Manager app...":"Check updates...";
        var button=new Button { Text=label,AutoSize=true };
        bool opened=false;
        button.Click+=(_,_)=>{
            if (opened) return;
            opened=true;
            try { if (Show(owner,kind,restartManager)) owner.Close(); }
            finally { opened=false;if(!button.IsDisposed)button.Text=label; }
        };
        AttachAutoCheck(owner,kind,t=>{ if (!button.IsDisposed && !opened) button.Text=t; });
        return button;
    }
    private static void AttachAutoCheck(Form owner,DesktopUpdateKind kind,Action<string> show)
    {
        var stop=new CancellationTokenSource();
        owner.Disposed+=(_,_)=>{ try { stop.Cancel(); } catch(ObjectDisposedException) {} };
        owner.Shown+=async (_,_)=>{
            var prefs=DesktopUpdatePreferences.Load(kind);
            if (!prefs.AutoCheck || !owner.Enabled) { stop.Dispose(); return; }
            try
            {
                var a=await DesktopUpdateCatalog.FindAsync(kind,prefs.Channel,stop.Token);
                if (!owner.IsDisposed && a.Version>DesktopUpdateCatalog.InstalledVersion())
                    show("Update available ("+a.PreviewVersion+")");
            }
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or
                OperationCanceledException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException) { }
            finally { stop.Dispose(); }
        };
    }
    internal static bool Show(Form owner,DesktopUpdateKind kind,
        Func<DesktopUpdate,string?,CancellationToken,Task>? restartManager=null,bool downloadOnly=false)
    {
        if(downloadOnly && (kind!=DesktopUpdateKind.Product || restartManager is not null))
            throw new ArgumentException("Download-only mode is for Compact Installer distribution.");
        using var form=new Form {
            Text=downloadOnly?"Download Compact Installer":kind==DesktopUpdateKind.Product?"TJ.RemoteAccess updates":"Directory Manager app updates",
            Font=new Font("Segoe UI",10),AutoScaleMode=AutoScaleMode.Dpi,AutoScaleDimensions=new SizeF(96,96),
            StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(760,460),MinimumSize=new Size(580,360),
            MinimizeBox=false,MaximizeBox=false
        };
        DesktopUi.FormStyle(form);DesktopUi.FitWorkArea(form);
        form.ClientSize=new Size(840,510);
        using var lifetime=new CancellationTokenSource();
        var current=DesktopUpdateCatalog.InstalledVersion();
        var prefs=downloadOnly?new DesktopUpdatePreferences(DesktopUpdateCatalog.PreviewBranch,false):DesktopUpdatePreferences.Load(kind);
        var channel=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=270};
        channel.Items.AddRange(new object[]{DesktopUpdateCatalog.PreviewBranch,"main"});
        channel.SelectedItem=prefs.Channel;
        var auto=new CheckBox { Text="Check automatically at startup",AutoSize=true,Checked=prefs.AutoCheck,Visible=!downloadOnly };
        var status=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical};
        var check=new Button{Text="Check now",AutoSize=true};
        var browser=new Button{Text="Open Actions",AutoSize=true,Enabled=false};
        var download=new Button{Text="Download & verify (GitHub CLI)",AutoSize=true,Enabled=false};
        var verify=new Button{Text="Verify downloaded ZIP...",AutoSize=true,Enabled=false};
        var open=new Button{Text="Open verified folder",AutoSize=true,Enabled=false};
        var close=new Button{Text="Close",AutoSize=true};
        var restart=new Button{Text="Update & Restart...",AutoSize=true,Enabled=false,Visible=restartManager is not null};
        var top=DesktopUi.Actions();
        top.Controls.Add(new Label{Text="Channel",AutoSize=true,Margin=new Padding(3,8,3,3)});
        top.Controls.Add(channel);top.Controls.Add(check);top.Controls.Add(auto);
        var actions=DesktopUi.Actions();
        actions.Controls.AddRange(new Control[]{restart,download,verify,browser,open,close});
        foreach(Button button in actions.Controls.OfType<Button>())DesktopUi.Action(button,button==restart || (restartManager is null&&button==verify));
        DesktopUi.Action(check,true);DesktopUi.Log(status);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=1,RowCount=5,AutoScroll=true};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var note=new Label{AutoSize=true,MaximumSize=new Size(720,0),Text=downloadOnly?
            "Download the latest successful Server/Viewer Compact Installer to a folder you choose. Original ZIP, verified EXE and corresponding source are retained. No installation or remote server change. Unsigned preview; scan and review before use. GitHub CLI login or browser ZIP required.":
            "Installed: "+current.ToString(3)+
            "-preview. Checks successful builds on the selected channel. Packages are unsigned previews. "+
            "Nothing is installed, executed or restarted without your approval. Review and scan verified files before using them."+
            (restartManager is null?"":" Update & Restart retains the old Manager and does not change the Oracle server.")};
        var updateState=DesktopUi.Heading(downloadOnly?"Compact Installer | Not checked":"Installed "+current.ToString(3)+" | Not checked",true);
        note.ForeColor=DesktopUi.Muted;DesktopUi.Wrap(note,layout,42);
        status.MinimumSize=new Size(0,100);
        layout.Controls.Add(updateState,0,0);layout.Controls.Add(note,0,1);layout.Controls.Add(top,0,2);layout.Controls.Add(status,0,3);layout.Controls.Add(actions,0,4);
        layout.SizeChanged+=(_,_)=>{
            int width=Math.Max(1,layout.ClientSize.Width-layout.Padding.Horizontal-20);
            if(top.MaximumSize.Width!=width)top.MaximumSize=new Size(width,0);
            if(actions.MaximumSize.Width!=width)actions.MaximumSize=new Size(width,0);
        };
        form.Controls.Add(layout);
        DesktopUpdate? candidate=null;
        StagedDesktopUpdate? staged=null;
        bool busy=false, closeAfterCancel=false, switched=false;
        void Refresh()
        {
            channel.Enabled=check.Enabled=auto.Enabled=!busy;
            browser.Enabled=!busy && candidate is not null;
            bool newer=!busy && candidate is not null && candidate.Version>current;
            bool canDownload=DesktopUpdateCatalog.CanDownload(busy,candidate?.Version,current,downloadOnly);
            download.Enabled=canDownload;
            download.Text=DesktopUpdateCatalog.DownloadButtonLabel(DesktopUpdateCatalog.HasGitHubCli);
            verify.Enabled=canDownload;
            open.Enabled=!busy && staged is not null;
            restart.Enabled=newer && restartManager is not null && candidate!.Version>=new Version(0,5,11);
            close.Text=busy?"Cancel / close":"Close";
            updateState.Text=downloadOnly?
                "Compact Installer | "+(busy?"Working...":candidate is null?"Not checked / unavailable":"Available "+candidate.PreviewVersion):
                "Installed "+current.ToString(3)+" | "+(busy?"Working...":candidate is null?"Not checked / unavailable":candidate.Version>current?"Available "+candidate.PreviewVersion:"No newer version");
            updateState.ForeColor=busy?DesktopUi.Warning:candidate is not null&&(downloadOnly||candidate.Version>current)?DesktopUi.Good:DesktopUi.Ink;
        }
        void Save()
        {
            if(downloadOnly)return; // Do not overwrite the installed Product's updater preferences.
            try { new DesktopUpdatePreferences(channel.Text,auto.Checked).Save(kind); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            { status.AppendText("\r\nPreferences could not be saved."); }
        }
        void Invalidate() { candidate=null;staged=null;status.Text="Select Check now.";Refresh(); }
        async Task Run(Func<Task> action)
        {
            if(busy)return;
            busy=true;Refresh();
            try { await action(); }
            catch(OperationCanceledException) { if(!form.IsDisposed)status.AppendText("\r\nCanceled or timed out. Running version unchanged; a verified retained copy may remain."); }
            catch(Exception e) when(e is IOException or TimeoutException or HttpRequestException or InvalidDataException or UnauthorizedAccessException or
                JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
            { if(!form.IsDisposed)status.AppendText("\r\nVerification/check failed: "+e.Message); }
            finally
            {
                busy=false;
                if (!form.IsDisposed) { if (closeAfterCancel || switched) form.Close(); else Refresh(); }
            }
        }
        async Task Check()
        {
            Invalidate();
            await Run(async ()=>{
                status.Text="Checking trusted GitHub Actions metadata...";
                var found=await DesktopUpdateCatalog.FindAsync(kind,channel.Text,lifetime.Token);
                if(form.IsDisposed)return;
                candidate=found;
                status.Text=(downloadOnly?"COMPACT INSTALLER AVAILABLE":found.Version>current?"NEWER PREVIEW AVAILABLE":found.Version==current?"SAME VERSION":"SELECTED CHANNEL IS OLDER")+
                    "\r\nVersion: "+found.PreviewVersion+"\r\nSource: "+found.Revision+"\r\nRun: "+found.Run+
                     "\r\nArtifact: "+found.Name+"\r\nZIP SHA-256: "+found.Digest+
                     "\r\n\r\n"+DesktopUpdateCatalog.DownloadHelp(DesktopUpdateCatalog.HasGitHubCli);
            });
        }
        async Task Stage(bool fromCli)
        {
            var a=candidate;
            if(a is null || (!downloadOnly && a.Version<=current))return;
            string? path=null;
            if(!fromCli)
            {
                using var pick=new OpenFileDialog{Filter="Original Actions ZIP|*.zip",CheckFileExists=true};
                if(pick.ShowDialog(form)!=DialogResult.OK)return;
                path=pick.FileName;
            }
            string? destination=null;
            if(downloadOnly)
            {
                using var folder=new FolderBrowserDialog { Description="Choose where to save the verified Compact Installer and source files",UseDescriptionForTitle=true,ShowNewFolderButton=true };
                if(folder.ShowDialog(form)!=DialogResult.OK)return;
                destination=folder.SelectedPath;
            }
            if(MessageBox.Show(form,"Prepare unsigned preview "+a.PreviewVersion+" from revision "+a.Revision+
                " in a separate folder? No application or service will be stopped or replaced.",
                "Verify update",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            staged=null;
            await Run(async ()=>{
                status.Text="Rechecking reviewed artifact metadata...";
                var confirmed=await DesktopUpdateCatalog.FindAsync(kind,a.Branch,lifetime.Token,a.Run);
                if(confirmed!=a)throw new InvalidDataException("Reviewed artifact changed; check again.");
                status.AppendText("\r\nVerifying ZIP and executable SHA-256...");
                var result=downloadOnly?
                    (fromCli?await DesktopUpdateCatalog.DownloadCompactAsync(a,destination!,lifetime.Token):
                        await DesktopUpdateCatalog.SaveCompactAsync(path!,a,destination!,lifetime.Token)):
                    (fromCli?await DesktopUpdateCatalog.DownloadAsync(a,current,lifetime.Token):
                        await DesktopUpdateCatalog.StageAsync(path!,a,current,lifetime.Token));
                if(form.IsDisposed)return;
                staged=result;
                status.Text=(downloadOnly?"VERIFIED COMPACT DOWNLOAD COMPLETE\r\n":"VERIFIED STAGING COMPLETE\r\n")+result.Executable+"\r\nEXE SHA-256: "+result.Digest+
                    "\r\n\r\nThe file is unsigned. Scan and review it."+
                    (kind==DesktopUpdateKind.Manager?" For Manager, use Update & Restart or close only Manager and copy the verified files to a durable folder; LocalAppData settings remain.":" Exit all current Server/Viewer/Setup processes (including tray) before installing.")+
                    (downloadOnly?"\r\nOriginal Actions ZIP and verified files saved to: "+result.Folder:
                        "\r\nStaging is temporary; retain the original downloaded package and corresponding source.");
            });
        }
        restart.Click+=async (_,_)=>{
            var a=candidate;
            if(a is null||restartManager is null||a.Version<=current||a.Version<new Version(0,5,11))return;
            string? path=null;
            bool cli=DesktopUpdateCatalog.HasGitHubCli;
            if(cli)
            {
                var choice=MessageBox.Show(form,"Download this exact artifact using your existing GitHub CLI login?\r\nYes: download\r\nNo: select original ZIP\r\nCancel: leave unchanged",
                    "Update Manager app",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                if(choice==DialogResult.Cancel)return;
                cli=choice==DialogResult.Yes;
            }
            if(!cli)
            {
                var choice=MessageBox.Show(form,"Use an already downloaded original Actions ZIP?\r\n\r\nYes: select ZIP\r\nNo: open the exact download page\r\nCancel: leave unchanged",
                    "Update Manager from ZIP",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1);
                if(choice==DialogResult.Cancel)return;
                if(choice==DialogResult.No)
                {
                    OpenTarget(DesktopUpdateCatalog.ActionsUrl(a.Run));
                    status.AppendText("\r\nDownload "+a.Name+" from Artifacts, then click Update & Restart again and select the original ZIP.");
                    return;
                }
            }
            if(!cli)
            {
                using var pick=new OpenFileDialog{Filter="Original Actions ZIP|*.zip",CheckFileExists=true};
                if(pick.ShowDialog(form)!=DialogResult.OK)return;
                path=pick.FileName;
            }
            if(MessageBox.Show(form,"Prepare and launch unsigned Manager "+a.PreviewVersion+
                " from revision "+a.Revision+"?\r\nThe original Manager stays intact. Windows security checks still apply. "+
                "Existing settings are retained. The Oracle Directory and other apps/services will NOT be updated or restarted.",
                "Confirm local Manager update",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            await Run(async ()=>{
                status.Text="Rechecking reviewed artifact, verifying and retaining a separate Manager copy...";
                var confirmed=await DesktopUpdateCatalog.FindAsync(kind,a.Branch,lifetime.Token,a.Run);
                if(confirmed!=a)throw new InvalidDataException("Reviewed artifact changed; check again.");
                await restartManager(a,path,lifetime.Token);
                switched=true;
            });
        };
        channel.SelectedIndexChanged+=(_,_)=>{Invalidate();Save();};
        auto.CheckedChanged+=(_,_)=>Save();
        check.Click+=async (_,_)=>await Check();
        void OpenTarget(string target)
        {
            try { Process.Start(new ProcessStartInfo(target){UseShellExecute=true}); }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { status.AppendText("\r\nCould not open target: "+e.Message); }
        }
        browser.Click+=(_,_)=>{if(candidate is not null)OpenTarget(DesktopUpdateCatalog.ActionsUrl(candidate.Run));};
        download.Click+=async (_,_)=>{
            var a=candidate;
            if(a is null || !DesktopUpdateCatalog.CanDownload(busy,a.Version,current,downloadOnly))return;
            if(DesktopUpdateCatalog.HasGitHubCli)await Stage(true);
            else
            {
                OpenTarget(DesktopUpdateCatalog.ActionsUrl(a.Run));
                status.AppendText("\r\nDownload "+a.Name+" from Artifacts. Keep the ZIP unopened, then select "+
                    (restartManager is not null?"Update & Restart...":"Verify downloaded ZIP...")+".");
            }
        };
        verify.Click+=async (_,_)=>await Stage(false);
        open.Click+=(_,_)=>{if(staged is not null && Directory.Exists(staged.Folder))
            OpenTarget(staged.Folder);};
        close.Click+=(_,_)=>form.Close();
        form.FormClosing+=(_,e)=>{if(busy){e.Cancel=true;closeAfterCancel=true;lifetime.Cancel();status.AppendText("\r\nCanceling operation...");}};
        form.Shown+=async (_,_)=>await Check();
        form.ShowDialog(owner);
        return switched;
    }
}
