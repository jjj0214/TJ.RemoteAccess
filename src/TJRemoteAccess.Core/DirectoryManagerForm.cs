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
                script.Contains("tjra-directory-upgrade.lock", StringComparison.Ordinal) ? 0 : 1;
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
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(12) };
    private readonly FlowLayoutPanel operations = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
    private readonly FlowLayoutPanel packages = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
    private DirectoryArtifact? artifact;
    private string? selectedZip;
    private string? ownedDownload;
    private bool busy;

    internal ManagerForm()
    {
        Text = "TJ.RemoteAccess Directory Manager 0.5.8-preview";
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(800, 510);
        Size = new Size(1020, 680);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { AutoSize = true, Text = "Oracle Directory: " + ManagerCore.Origin +
            "\nExisting OpenSSH host trust and local key only. Changes require explicit confirmation." }, 0, 0);
        var keyRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2 };
        keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        keyRow.Controls.Add(key, 0, 0);
        var browseKey = new Button { Text = "Choose SSH key...", AutoSize = true };
        browseKey.Click += (_, _) => {
            using var d = new OpenFileDialog { Title = "Choose your existing SSH private key", CheckFileExists = true, Filter = "SSH key files|*.key;*.pem;*|All files|*.*" };
            if (d.ShowDialog(this) == DialogResult.OK) key.Text = d.FileName;
        };
        keyRow.Controls.Add(browseKey, 1, 0);
        layout.Controls.Add(keyRow, 0, 1);
        layout.Controls.Add(operations, 0, 2);
        layout.Controls.Add(packages, 0, 3);
        layout.Controls.Add(output, 0, 4);
        layout.Controls.Add(status, 0, 5);
        Controls.Add(layout);
        channel.Items.Add("feature/chatgpt-id-relay-connection");
        channel.Items.Add("main");
        channel.SelectedIndex = 0;
        channel.SelectedIndexChanged += (_, _) => InvalidateArtifact();
        run.TextChanged += (_, _) => InvalidateArtifact();
        Add(operations, "Check status", async () => {
            output.Text = await ManagerCore.PreflightAsync(Key());
            await ManagerCore.HealthAsync();
            output.AppendText("\r\nEXTERNAL_HTTPS=READY (not a P2P acceptance test)");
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
            output.Text = await ManagerCore.SshAsync(Key(), "sudo -n journalctl --unit=tjra-directory.service --lines=80 --no-pager");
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
            await ManagerCore.VerifyZipAsync(path, a);
            selectedZip = path;
            output.Text = Describe(a) + "\r\nZIP_VERIFIED=PASS";
        });
        Add(packages, "Choose ZIP", async () => {
            var a = Artifact();
            using var d = new OpenFileDialog { Filter = "Original Actions ZIP|*.zip", CheckFileExists = true };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            ClearZip();
            await ManagerCore.VerifyZipAsync(d.FileName, a);
            selectedZip = d.FileName;
            output.Text = Describe(a) + "\r\nZIP_VERIFIED=PASS";
        });
        Add(packages, "Update Directory...", async () => {
            var a = Artifact();
            if (selectedZip is null) throw new InvalidOperationException("Download or select the exact verified ZIP first.");
            string sshKey = Key();
            string check = await ManagerCore.PreflightAsync(sshKey);
            string current = Field(check, "CURRENT");
            output.Text = check + "\r\n\r\n" + Describe(a);
            if (current == a.Revision) { output.AppendText("\r\nAlready active; no update necessary."); return; }
            if (Field(check, "HEALTH") != "READY" || check.Split('\n').Any(x => x.StartsWith("PENDING=", StringComparison.Ordinal)))
                throw new InvalidOperationException("Server health or unresolved transaction blocks update.");
            if (!Confirm("Update reviewed Directory release?\r\nCurrent: " + current + "\r\nTarget: " + a.Revision +
                "\r\nBranch: " + a.Branch + "\r\nSHA-256: " + a.Digest +
                "\r\nService restarts. Existing config, TLS and enrollment are retained.")) return;
            status.Text = "Applying reviewed update; do not close the application.";
            string result = await ManagerCore.ApplyAsync(sshKey, selectedZip, a, current);
            await AfterSwitchAsync(result);
        });
        Add(packages, "Rollback...", async () => {
            string sshKey = Key();
            string check = await ManagerCore.PreflightAsync(sshKey);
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
            string result = await ManagerCore.RollbackAsync(sshKey, current, target);
            await AfterSwitchAsync(result);
        });
        FormClosing += (_, e) => {
            if (busy) { e.Cancel = true; status.Text = "Operation active. Closing cannot cancel remote work safely."; }
            else ClearZip();
        };
    }

    private string Key() => File.Exists(key.Text) ? key.Text : throw new FileNotFoundException("Choose the existing SSH key.");
    private DirectoryArtifact Artifact() => artifact ?? throw new InvalidOperationException("Find a successful Directory package first.");
    private void ClearZip()
    {
        selectedZip = null;
        if (ownedDownload is not null)
        {
            try { Directory.Delete(ownedDownload, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            ownedDownload = null;
        }
    }
    private void InvalidateArtifact() { artifact = null; ClearZip(); }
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
        string raw = await ManagerCore.SshAsync(Key(), ManagerCore.Admin + " list");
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
            layout.Enabled = false;
            // Keep status readable while action controls are disabled.
            status.Text = label + "...";
            try { await action(); status.Text = label + " complete. Review result."; }
            catch (Exception ex)
            {
                status.Text = label + " failed or unconfirmed. Review status before retry.";
                // Never include issued one-time codes or tokens in the diagnostic output.
                output.AppendText("\r\n" + ex.Message + "\r\n");
                MessageBox.Show(this, ex.Message, "Operation failed / unconfirmed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { layout.Enabled = true; busy = false; }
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
