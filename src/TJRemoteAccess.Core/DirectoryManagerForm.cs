// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace TJ.RemoteAccess.DirectoryManager;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test")
        {
            string script = ManagerCore.UpdateScript();
            return script.StartsWith("#!/usr/bin/env bash", StringComparison.Ordinal) &&
                script.Contains("tjra-directory-upgrade.lock", StringComparison.Ordinal) &&
                ManagerCore.InspectCommand(script).EndsWith(" tjra-inspect inspect", StringComparison.Ordinal) ? 0 : 1;
        }
        if (args.Length==3 && args[0]=="--update-handoff")
        {
            ApplicationConfiguration.Initialize();
            return ManagerAppHandoff.RunChild(args[1],args[2]);
        }
        if (args.Length != 0) return 2;
        ApplicationConfiguration.Initialize();
        Application.Run(new ManagerForm());
        return 0;
    }
}

internal sealed class ManagerForm : Form
{
    private readonly TextBox key = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly TextBox run = new() { Width = 145, PlaceholderText = "Latest success", MaxLength = 19 };
    private readonly ComboBox channel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270 };
    private readonly TextBox output = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
        ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10f) };
    private readonly Label status = new() { AutoSize = true, Text = "Choose existing SSH key. No automatic server changes." };
    private readonly CheckBox rememberKey = new() { Text = "Remember key path", AutoSize = true };
    private readonly Label summary = new() { AutoSize = true, Text = "Current: not checked | Package: not selected" };
    private readonly ManagerLocalState localState = ManagerLocalState.ForCurrentUser();
    private string lastZipFolder = "", currentRevision = "", currentVersion = "", packageVersion = "";
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(12) };
    private readonly FlowLayoutPanel appUpdates = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
    private readonly ManagerAppStore appStore = ManagerAppStore.ForCurrentUser();
    private ManagerAppHandoff? pendingHandoff;
    private FileStream? pendingHandoffGate;
    private bool handoffPending;
    private readonly FlowLayoutPanel operations = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
    private readonly FlowLayoutPanel packages = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
    private DirectoryArtifact? artifact;
    private string? selectedZip;
    private string? ownedDownload;
    private bool busy;

    internal ManagerForm(bool handoffPending=false)
    {
        this.handoffPending=handoffPending;
        Text = "TJ.RemoteAccess Directory Manager v" + TJ.RemoteAccess.Updates.DesktopUpdateCatalog.InstalledVersion().ToString(3) + "-preview";
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(860, 560);
        Size = new Size(1120, 720);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        for (int i = 0; i < 6; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { AutoSize = true, Text = "Oracle Directory: " + ManagerCore.Origin +
            "\nExisting OpenSSH host trust and local key only. Changes require explicit confirmation." }, 0, 0);
        var keyRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 3 };
        keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        keyRow.Controls.Add(key, 0, 0);
        var browseKey = new Button { Text = "Choose SSH key...", AutoSize = true };
        browseKey.Click += (_, _) => {
            using var d = new OpenFileDialog { Title = "Choose your existing SSH private key", CheckFileExists = true, Filter = "SSH key files|*.key;*.pem;*|All files|*.*" };
            if (d.ShowDialog(this) == DialogResult.OK) { key.Text = d.FileName; SavePreferences(); }
        };
        keyRow.Controls.Add(browseKey, 1, 0);
        keyRow.Controls.Add(rememberKey, 2, 0);
        layout.Controls.Add(keyRow, 0, 1);
        layout.Controls.Add(appUpdates, 0, 2);
        layout.Controls.Add(operations, 0, 3);
        layout.Controls.Add(packages, 0, 4);
        layout.Controls.Add(summary, 0, 5);
        layout.Controls.Add(output, 0, 6);
        layout.Controls.Add(status, 0, 7);
        Controls.Add(layout);
        channel.Items.Add("feature/chatgpt-id-relay-connection");
        channel.Items.Add("main");
        var prefs = localState.Load();
        channel.SelectedItem = prefs.Channel;
        if (channel.SelectedIndex < 0) channel.SelectedIndex = 0;
        run.Text = prefs.RunId;
        rememberKey.Checked = prefs.RememberKeyPath;
        if (prefs.RememberKeyPath && File.Exists(prefs.KeyPath)) key.Text = prefs.KeyPath;
        lastZipFolder = prefs.LastZipFolder;
        rememberKey.CheckedChanged += (_, _) => SavePreferences();
        channel.SelectedIndexChanged += (_, _) => { InvalidateArtifact(); SavePreferences(); };
        run.TextChanged += (_, _) => InvalidateArtifact();
        appUpdates.Controls.Add(new Label {Text="Manager app (this PC)",AutoSize=true,Padding=new Padding(0,6,8,0)});
        appUpdates.Controls.Add(TJ.RemoteAccess.Updates.DesktopUpdateDialog.CreateButton(this,TJ.RemoteAccess.Updates.DesktopUpdateKind.Manager,PrepareManagerUpdateAsync));
        var retained=new Button{Text="Installed Manager versions...",AutoSize=true};
        retained.Click+=(_,_)=>ShowRetainedManagers();
        appUpdates.Controls.Add(retained);
        var currentFolder=new Button{Text="Open current app folder",AutoSize=true};
        currentFolder.Click+=(_,_)=>OpenAppFolder(AppContext.BaseDirectory);
        appUpdates.Controls.Add(currentFolder);
        operations.Controls.Add(new Label{Text="Oracle Directory (remote)",AutoSize=true,Padding=new Padding(0,6,8,0)});
        Add(operations, "Check status", async () => {
            output.Text = "Checking server over SSH...";
            string check = await ManagerCore.PreflightAsync(Key(), SetProgress);
            SetCurrent(check);
            output.Text = check;
            SetProgress("Checking external trusted HTTPS");
            await ManagerCore.HealthAsync();
            output.AppendText("\r\nEXTERNAL_HTTPS=READY (not a P2P acceptance test)");
            if (Field(check, "HEALTH") != "READY") throw new IOException("Server internal health is not READY.");
        });
        Add(operations, "Registered Servers", async () => {
            var pins = await PinsAsync();
            output.Text = $"Dynamic registrations: {pins.Length}\r\n" + string.Join("\r\n", pins);
        });
        Add(operations, "Issue code", async () => {
            if (!Confirm("Issue one registration code, valid for 30 minutes?")) return;
            await ManagerCore.HealthAsync();
            var secret = await ManagerCore.SshAsync(Key(), ManagerCore.Admin + " issue");
            if (!ManagerCore.Hex(secret, 32)) throw new InvalidDataException("Unexpected registration code.");
            ShowCode(secret);
        });
        Add(operations, "Revoke registration", async () => {
            var pin = PromptPin();
            if (pin is null) return;
            var pins = await PinsAsync();
            if (!pins.Contains(pin, StringComparer.Ordinal)) throw new InvalidDataException("Pin is not in the dynamic registration list.");
            if (!Confirm("Revoke this dynamic registration?\r\n" + pin +
                "\r\nStatic pins and already established direct sessions are unaffected.")) return;
            output.Text = await ManagerCore.SshAsync(Key(), ManagerCore.Admin + " revoke " + pin);
        });
        Add(operations, "Recent logs", async () => {
            output.Text = await ManagerCore.ReadOnlySshAsync(Key(), "sudo -n journalctl --unit=tjra-directory.service --lines=80 --no-pager", SetProgress);
        });
        Add(operations, "Restart", async () => {
            if (!Confirm("Restart Directory during a maintenance window? Leases need to register again.")) return;
            await ManagerCore.SshAsync(Key(), "sudo -n systemctl restart tjra-directory.service");
            await AfterSwitchAsync("Restart requested.");
        });
        Add(operations, "Copy result", () => {
            if (output.TextLength > 0 && Confirm("Copy diagnostic result? Review addresses and paths before sharing."))
                Clipboard.SetText(output.Text);
            return Task.CompletedTask;
        });
        Add(operations, "Open history", () => {
            Directory.CreateDirectory(localState.Folder);
            Process.Start(new ProcessStartInfo(localState.Folder) { UseShellExecute = true });
            return Task.CompletedTask;
        });
        // Local application updates are separate from remote Directory changes.
        packages.Controls.Add(new Label { Text = "Channel", AutoSize = true, Padding = new Padding(0, 6, 0, 0) });
        packages.Controls.Add(channel);
        packages.Controls.Add(new Label { Text = "Run ID (optional)", AutoSize = true, Padding = new Padding(0, 6, 0, 0) });
        packages.Controls.Add(run);
        Add(packages, "Find package", async () => {
            InvalidateArtifact();
            if (run.Text.Length != 0 && (!long.TryParse(run.Text, out long n) || n <= 0))
                throw new InvalidDataException("Enter a positive Actions run ID or leave blank.");
            artifact = await ManagerCore.FindAsync(run.Text.Length == 0 ? 0 : long.Parse(run.Text), channel.Text);
            output.Text = Describe(artifact);
            SavePreferences();
            RefreshSummary();
        });
        Add(packages, "Open download page", () => {
            var a = Artifact();
            Process.Start(new ProcessStartInfo("https://github.com/" + ManagerCore.Repository + "/actions/runs/" + a.Run) { UseShellExecute = true });
            return Task.CompletedTask;
        });
        Add(packages, "Download (GitHub CLI)", async () => {
            var a = Artifact();
            // Use the existing GitHub CLI account, never prompt for/store a token.
            string gh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe");
            if (!File.Exists(gh)) throw new FileNotFoundException("Optional GitHub CLI not installed at its standard path. Use Open download page and Choose ZIP instead.");
            ClearZip();
            string dir = Directory.CreateTempSubdirectory("TJRA-manager-").FullName;
            ownedDownload = dir;
            string path = Path.Combine(dir, "tjra-id-directory-linux.zip");
            await ManagerCore.RunAsync(gh, ["api", "--hostname", "github.com", "--method", "GET",
                "repos/" + ManagerCore.Repository + "/actions/artifacts/" + a.Id + "/zip"],
                TimeSpan.FromMinutes(5), binaryOutput: path);
            packageVersion = await ManagerCore.VerifyZipAsync(path, a);
            selectedZip = path;
            RefreshSummary();
            output.Text = Describe(a) + "\r\nZIP_VERIFIED=PASS";
        });
        Add(packages, "Choose ZIP", async () => {
            var a = Artifact();
            using var d = new OpenFileDialog { Filter = "Original Actions ZIP|*.zip", CheckFileExists = true };
            if (Directory.Exists(lastZipFolder)) d.InitialDirectory = lastZipFolder;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            ClearZip();
            packageVersion = await ManagerCore.VerifyZipAsync(d.FileName, a);
            selectedZip = d.FileName;
            lastZipFolder = Path.GetDirectoryName(d.FileName) ?? "";
            SavePreferences();
            RefreshSummary();
            output.Text = Describe(a) + "\r\nZIP_VERIFIED=PASS";
        });
        Add(packages, "Update Directory...", async () => {
            var a = Artifact();
            if (selectedZip is null) throw new InvalidOperationException("Download or select the exact verified ZIP first.");
            string sshKey = Key();
            string check = await ManagerCore.PreflightAsync(sshKey, SetProgress);
            SetCurrent(check);
            string current = Field(check, "CURRENT");
            output.Text = check + "\r\n\r\n" + Describe(a);
            if (current == a.Revision) { output.AppendText("\r\nAlready active; no update necessary."); return; }
            if (Field(check, "HEALTH") != "READY" || check.Split('\n').Any(x => x.StartsWith("PENDING=", StringComparison.Ordinal)))
                throw new InvalidOperationException("Server health or unresolved transaction blocks update.");
            if (!Confirm("Update reviewed Directory release?\r\nCurrent: " + current + "\r\nTarget: " + a.Revision +
                "\r\nBranch: " + a.Branch + "\r\nSHA-256: " + a.Digest +
                "\r\nService restarts. Existing config, TLS and enrollment are retained.")) return;
            status.Text = "Applying reviewed update; do not close the application.";
            string result = await ManagerCore.ApplyAsync(sshKey, selectedZip, a, current, SetProgress);
            await VerifySwitchAsync(sshKey, result, a.Revision, "Update");
        });
        Add(packages, "Rollback Directory...", async () => {
            string sshKey = Key();
            string check = await ManagerCore.PreflightAsync(sshKey, SetProgress);
            SetCurrent(check);
            string current = Field(check, "CURRENT");
            var pending = TryField(check, "PENDING");
            string? target = TryField(check, "PREVIOUS");
            if (pending is not null)
            {
                var parts = pending.Split(':');
                if (parts.Length != 2 || parts[1] != current)
                    throw new InvalidOperationException("Interrupted transaction requires manual review.");
                target = parts[0];
            }
            if (target is null || !ManagerCore.Hex(target,40))
                throw new InvalidOperationException("No verified previous Manager release.");
            output.Text = check;
            if (!Confirm("Switch to retained prior release?\r\nCurrent: " + current +
                "\r\nTarget: " + target + "\r\nRegistration state is NOT reverted.")) return;
            SetProgress("Switching to reviewed previous release; no automatic retry");
            string result = await ManagerCore.RollbackAsync(sshKey, current, target);
            await VerifySwitchAsync(sshKey, result, target, "Rollback");
        });
        FormClosing += (_, e) => {
            if (busy) { e.Cancel = true; status.Text = "Operation active. Closing cannot cancel remote work safely."; }
            else if (pendingHandoff is not null && !pendingHandoff.IsReady)
            {
                ReleasePendingHandoff();e.Cancel=true;
                status.Text="New Manager exited; this version remains active.";
            }
            else if(!this.handoffPending) { SavePreferences(); ClearZip(); }
        };
        FormClosed+=(_,_)=>{
            if(pendingHandoff is not null)
            {
                try { pendingHandoff.Commit(); }
                catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException)
                { MessageBox.Show("New Manager startup was not confirmed. Reopen the retained original version.","Manager update"); }
                finally { ReleasePendingHandoff(); }
            }
        };
        if(this.handoffPending)
        {
            Enabled=false;
            status.Text="Waiting for the previous Manager to finish the local handoff...";
        }
    }

    internal void CompleteAppHandoff()
    {
        handoffPending=false;
        Enabled=true;
        status.Text="Manager app ready. Oracle Directory unchanged.";
        Record("Manager app","Activated");
    }
    private async Task PrepareManagerUpdateAsync(TJ.RemoteAccess.Updates.DesktopUpdate artifact,string? zip,CancellationToken stop)
    {
        await BeginManagerSwitchAsync(ct=>appStore.PrepareAsync(artifact,
            TJ.RemoteAccess.Updates.DesktopUpdateCatalog.InstalledVersion(),zip,ct),stop);
    }
    private async Task BeginManagerSwitchAsync(Func<CancellationToken,Task<ManagerAppCopy>> select,CancellationToken stop)
    {
        if(busy || handoffPending || pendingHandoff is not null || pendingHandoffGate is not null)
            throw new InvalidOperationException("Finish the current Manager operation first.");
        SavePreferences();
        FileStream? gate=appStore.Lock();
        try
        {
            var copy=await select(stop);
            var handoff=await ManagerAppHandoff.StartAsync(appStore,copy,stop);
            if(stop.IsCancellationRequested)
            {
                handoff.Dispose();
                stop.ThrowIfCancellationRequested();
            }
            pendingHandoff=handoff;
            pendingHandoffGate=gate;
            gate=null;
        }
        finally { gate?.Dispose(); }
    }
    private void ReleasePendingHandoff()
    {
        try { pendingHandoff?.Dispose(); }
        finally
        {
            pendingHandoff=null;
            pendingHandoffGate?.Dispose();
            pendingHandoffGate=null;
        }
    }
    private void OpenAppFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo(path){UseShellExecute=true}); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { MessageBox.Show(this,e.Message,"Manager app folder"); }
    }
    private void ShowRetainedManagers()
    {
        if(busy||handoffPending||pendingHandoff is not null)return;
        try
        {
            var copies=appStore.List();
            using var d=new Form{Text="Installed Manager versions (local only)",StartPosition=FormStartPosition.CenterParent,
                ClientSize=new Size(660,260),MinimumSize=new Size(560,260),AutoScaleMode=AutoScaleMode.Dpi,
                MinimizeBox=false,MaximizeBox=false};
            using var stop=new CancellationTokenSource();
            var table=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=4};
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var list=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
            list.Items.AddRange(copies.Cast<object>().ToArray());
            var details=new Label{Dock=DockStyle.Fill,AutoEllipsis=true};
            var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
            var use=new Button{Text="Switch to selected version...",AutoSize=true};
            var open=new Button{Text="Open versions folder",AutoSize=true};
            var close=new Button{Text="Close",AutoSize=true};
            bool switching=false,success=false,closeRequested=false;
            void Refresh()
            {
                var c=list.SelectedItem as ManagerAppCopy;
                bool same=c is not null&&string.Equals(Path.Combine(appStore.Folder(c),ManagerAppStore.ExeName),
                    Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
                details.Text=c is null?"No retained copies yet. The original portable Manager remains at its existing path.":
                    c.Artifact.PreviewVersion+" / "+c.Artifact.Revision+"\r\nEXE SHA-256: "+c.Hashes[ManagerAppStore.ExeName]+
                    (same?"\r\nCurrently running.":"\r\nExplicit switch only; all files are reverified before launch.");
                use.Enabled=!switching&&c is not null&&!same;
                list.Enabled=open.Enabled=!switching;
            }
            list.SelectedIndexChanged+=(_,_)=>Refresh();
            if(list.Items.Count>0)list.SelectedIndex=0;
            use.Click+=async (_,_)=>{
                if(switching||list.SelectedItem is not ManagerAppCopy c)return;
                if(MessageBox.Show(d,"Launch retained unsigned Manager "+c.Artifact.PreviewVersion+
                    "? This can be an older version. Oracle Directory will not change.",
                    "Confirm local version switch",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                switching=true;Refresh();
                try
                {
                    await BeginManagerSwitchAsync(_=>Task.FromResult(c),stop.Token);
                    success=true;
                }
                catch(Exception e) when(e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or
                    InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or ArgumentException or System.ComponentModel.Win32Exception)
                {details.Text="Version switch not completed: "+ManagerProcessException.SafeDiagnostic(e.Message);}
                finally
                {
                    switching=false;
                    if(success||closeRequested)d.Close();
                    else {list.Enabled=open.Enabled=use.Enabled=true;}
                }
            };
            open.Click+=(_,_)=>OpenAppFolder(appStore.Root);
            close.Click+=(_,_)=>d.Close();
            d.FormClosing+=(_,e)=>{if(switching){e.Cancel=true;closeRequested=true;stop.Cancel();}};
            table.Controls.Add(new Label{AutoSize=true,Text="Previously verified copies. Existing Manager files and settings are not overwritten."},0,0);
            table.Controls.Add(list,0,1);table.Controls.Add(details,0,2);
            actions.Controls.AddRange(new Control[]{use,open,close});table.Controls.Add(actions,0,3);
            d.Controls.Add(table);Refresh();
            d.ShowDialog(this);
            if(success)Close();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or InvalidOperationException)
        {MessageBox.Show(this,e.Message,"Manager versions");}
    }

    private string Key() => File.Exists(key.Text) ? key.Text : throw new FileNotFoundException("Choose the existing SSH key.");
    private DirectoryArtifact Artifact() => artifact ?? throw new InvalidOperationException("Find a successful Directory package first.");
    private void ClearZip()
    {
        selectedZip = null;
        packageVersion = "";
        if (ownedDownload is not null)
        {
            try { Directory.Delete(ownedDownload, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            ownedDownload = null;
        }
    }
    private void InvalidateArtifact() { artifact = null; ClearZip(); RefreshSummary(); }
    private void SetCurrent(string result)
    {
        currentRevision = Field(result, "CURRENT");
        currentVersion = Field(result, "VERSION");
        RefreshSummary();
    }
    private void RefreshSummary()
    {
        string Short(string s) => s.Length >= 8 ? s[..8] : s;
        summary.Text = "Current: " + (currentRevision.Length == 0 ? "not checked" : currentVersion + " / " + Short(currentRevision)) +
            " | Package: " + (artifact is null ? "not selected" : (packageVersion.Length == 0 ? "ZIP not verified" : packageVersion) + " / " + Short(artifact.Revision)) +
            (artifact is not null && currentRevision.Length > 0 ? (currentRevision == artifact.Revision ? " | Same revision" : " | Different revision") : "");
    }
    private void SavePreferences()
    {
        try { localState.Save(new(channel.Text, run.Text, rememberKey.Checked, key.Text, lastZipFolder)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = "Local preferences could not be saved."; }
    }
    private void Record(string operation, string outcome, string? rev = null)
    {
        try { localState.Record(operation, outcome, rev); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { output.AppendText("\r\nLocal history could not be saved."); }
    }
    private void SetProgress(string message)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => SetProgress(message))); return; }
        if (!busy) return;
        status.Text = message;
        Record("Progress", message);
    }
    private async Task VerifySwitchAsync(string sshKey, string result, string target, string operation)
    {
        output.Text = result;
        if (TryField(result, "SWITCH_PASS") != target && TryField(result, "ALREADY_ACTIVE") != target)
            throw new IOException("Switch outcome unconfirmed. Inspect server before retry.");
        SetProgress("Checking active release after service switch");
        string check = await ManagerCore.PreflightAsync(sshKey, SetProgress);
        SetCurrent(check);
        if (currentRevision != target || Field(check, "HEALTH") != "READY" || TryField(check, "PENDING") is not null)
            throw new IOException("Active revision, internal health or pending transaction differs from expected. Inspect before retry.");
        await AfterSwitchAsync(result + "\r\n" + check);
        Record(operation, "SWITCH_PASS", target);
    }
    private static string Describe(DirectoryArtifact a) => $"Directory CI: {a.Run}\r\nBranch: {a.Branch}\r\nRevision: {a.Revision}\r\nArtifact: {a.Id}\r\nSHA-256: {a.Digest}\r\nSize: {a.Bytes:N0} bytes";
    private static string? TryField(string text, string field) =>
        text.Split('\n').Select(s => s.TrimEnd('\r')).SingleOrDefault(s => s.StartsWith(field + "=", StringComparison.Ordinal))?[(field.Length + 1)..];
    private static string Field(string text, string field) => TryField(text, field) ?? throw new InvalidDataException("Missing server field: " + field);
    private async Task AfterSwitchAsync(string result)
    {
        output.Text = result + "\r\n";
        for (int i = 0; i < 4; i++)
        {
            try { await ManagerCore.HealthAsync(); output.AppendText("EXTERNAL_HTTPS=READY\r\n"); return; }
            catch (Exception ex) when (i < 3 && ex is HttpRequestException or TaskCanceledException or InvalidDataException)
            { await Task.Delay(2000); }
            catch (Exception) { break; }
        }
        output.AppendText("EXTERNAL_HTTPS=UNCONFIRMED. Check status/logs; rollback requires explicit approval.\r\n");
        throw new IOException("External health not verified. Do not assume the server update failed or retry blindly.");
    }
    private async Task<string[]> PinsAsync()
    {
        string raw = await ManagerCore.ReadOnlySshAsync(Key(), ManagerCore.Admin + " list", SetProgress);
        string[] pins = raw.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
        if (pins.Any(p => !ManagerCore.Hex(p, 64))) throw new InvalidDataException("Unexpected registration list.");
        return pins;
    }
    private bool Confirm(string message) => MessageBox.Show(this, message, "Confirm Directory operation",
        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    private void Add(FlowLayoutPanel panel, string label, Func<Task> action)
    {
        var b = new Button { Text = label, AutoSize = true };
        panel.Controls.Add(b);
        b.Click += async (_, _) => {
            if (busy) return;
            busy = true;
            appUpdates.Enabled = false;
            operations.Enabled = false;
            packages.Enabled = false;
            key.Parent!.Enabled = false;
            // Keep status readable while action controls are disabled.
            status.Text = label + "...";
            Record(label, "Started");
            try { await action(); status.Text = label + " complete. Review result."; Record(label, "Completed"); }
            catch (Exception ex)
            {
                status.Text = label + " failed or unconfirmed. Review status before retry.";
                // Never include issued one-time codes or tokens in the diagnostic output.
                string detail = ManagerProcessException.SafeDiagnostic(ex.Message);
                output.AppendText("\r\n" + detail + "\r\n");
                Record(label, ex is ManagerProcessException pe ? "Failed exit " + (pe.ExitCode?.ToString() ?? "UNKNOWN") : "Failed or unconfirmed");
                MessageBox.Show(this, detail, "Operation failed / unconfirmed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { appUpdates.Enabled = true; operations.Enabled = true; packages.Enabled = true; key.Parent!.Enabled = true; busy = false; }
        };
    }
    private void ShowCode(string code)
    {
        using var d = new Form { Text = "One-time registration code", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(520, 145), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var box = new TextBox { Text = code, ReadOnly = true, Dock = DockStyle.Top };
        var copy = new Button { Text = "Copy code", Dock = DockStyle.Bottom, Height = 36 };
        copy.Click += (_, _) => { try { Clipboard.SetText(box.Text); } catch (System.Runtime.InteropServices.ExternalException) { } };
        d.Controls.Add(new Label { Text = "Valid for 30 minutes. Share privately with the intended operator.", Dock = DockStyle.Fill });
        d.Controls.Add(box); d.Controls.Add(copy);
        try { d.ShowDialog(this); } finally { box.Clear(); }
    }
    private string? PromptPin()
    {
        using var d = new Form { Text = "Dynamic registration pin", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(600, 115), FormBorderStyle = FormBorderStyle.FixedDialog };
        var box = new TextBox { Dock = DockStyle.Top, MaxLength = 64 };
        var ok = new Button { Text = "Review revoke", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom };
        d.Controls.Add(box); d.Controls.Add(ok); d.AcceptButton = ok;
        if (d.ShowDialog(this) != DialogResult.OK) return null;
        string pin = box.Text.Trim().ToUpperInvariant();
        if (!ManagerCore.Hex(pin,64)) throw new InvalidDataException("Enter exact 64-character SHA-256.");
        return pin;
    }
}
