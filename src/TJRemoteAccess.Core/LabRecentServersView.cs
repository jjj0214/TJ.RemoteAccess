// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Windows.Forms;

namespace TJ.RemoteAccess.Lab;

internal sealed class LabRecentServersView : UserControl
{
    private readonly LabRecentServerStore store;
    private readonly Func<LabRecentServer, bool, Task> connect;
    private readonly Func<LabRecentServer,bool> canSavePassword;
    private readonly CheckBox autoStatus = new() { Text = "Auto status (60s idle)", AutoSize = true, Margin = new Padding(8) };
    private readonly Button checkStatus = new() { Text = "Check status", AutoSize = true, Margin = new Padding(8) };
    private readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 2000 };
    private readonly Dictionary<(string Pin,string Directory),LabPresence> presence = new();
    private readonly List<(LabRecentServer Entry,Label Label)> statusLabels = new();
    private CancellationTokenSource? checking;
    private DateTimeOffset nextPoll = DateTimeOffset.MinValue;
    private bool consentGiven;
    private readonly TextBox search = new() { Width = 210, PlaceholderText = "Search alias or Server ID" };
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly FlowLayoutPanel cards = new() { Dock = DockStyle.Fill, AutoScroll = true,
        WrapContents = true, Padding = new Padding(12), BackColor = Color.FromArgb(238, 241, 245) };
    private readonly Label heading = new() { AutoSize = true, Text = "Recent servers",
        Font = new Font("Segoe UI", 13, FontStyle.Bold), Padding = new Padding(12, 8, 8, 8) };
    internal LabRecentServersView(LabRecentServerStore store, Func<LabRecentServer, bool, Task> connect,
        Func<LabRecentServer,bool> canSavePassword)
    {
        this.store = store; this.connect = connect; this.canSavePassword = canSavePassword;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var refresh = new Button { Text = "Refresh", AutoSize = true, Margin = new Padding(8) };
        refresh.Click += (_, _) => Reload();
        mode.Items.AddRange(new object[] { "Cards", "List" });
        mode.SelectedIndex = 0;
        top.Controls.Add(heading); top.Controls.Add(search); top.Controls.Add(mode); top.Controls.Add(refresh);
        top.Controls.Add(checkStatus); top.Controls.Add(autoStatus);
        checkStatus.Click += async (_, _) => { if (ConfirmPresence()) await RefreshPresenceAsync(); };
        autoStatus.CheckedChanged += (_, _) => {
            if (autoStatus.Checked && !ConfirmPresence()) { autoStatus.Checked = false; return; }
            nextPoll = DateTimeOffset.MinValue;
            if (!autoStatus.Checked) checking?.Cancel();
        };
        statusTimer.Tick += async (_, _) => {
            PaintPresence();
            if (autoStatus.Checked && Visible && Enabled && checking is null &&
                DateTimeOffset.UtcNow >= nextPoll) await RefreshPresenceAsync();
        };
        VisibleChanged += (_, _) => { if (!Visible) checking?.Cancel(); };
        EnabledChanged += (_, _) => { if (!Enabled) checking?.Cancel(); };
        statusTimer.Start();
        search.Margin = new Padding(8); mode.Margin = new Padding(8);
        search.TextChanged += (_, _) => Reload();
        mode.SelectedIndexChanged += (_, _) => Reload();
        cards.Resize += (_, _) => ResizeRows();
        Controls.Add(cards); Controls.Add(top);
    }
    internal void Reload()
    {
        if (IsDisposed) return;
        cards.SuspendLayout();
        try
        {
            statusLabels.Clear();
            foreach (Control child in cards.Controls.Cast<Control>().ToArray()) child.Dispose();
            cards.Controls.Clear();
            var entries = store.Load();
            var keys = entries.Select(e => (e.Pin,e.Directory)).ToHashSet();
            foreach (var key in presence.Keys.Where(k => !keys.Contains(k)).ToArray()) presence.Remove(key);
            var visible = LabRecentServerStore.Filter(entries, search.Text).ToArray();
            heading.Text = "Recent servers (" + visible.Length + "/" + entries.Count + ")";
            if (entries.Count == 0)
            {
                cards.Controls.Add(new Label { Text = "Connect by ID or saved server. Successful connections appear here.\r\nRename a server for easier access. Each connection still requires authentication.",
                    AutoSize = true, MaximumSize = new Size(580, 0), Padding = new Padding(8) });
                return;
            }
            if (visible.Length == 0) { cards.Controls.Add(new Label { AutoSize = true, Text = "No matching server." }); return; }
            foreach (var entry in visible) cards.Controls.Add(mode.SelectedIndex == 1 ? CreateRow(entry) : CreateCard(entry));
            ResizeRows();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            cards.Controls.Add(new Label { Text = "Recent servers could not be loaded. Existing catalog was not overwritten.\r\n" + e.Message,
                AutoSize = true, MaximumSize = new Size(580,0) });
        }
        finally { cards.ResumeLayout(); }
    }
    private Control CreateCard(LabRecentServer entry)
    {
        int Scale(int n) => (int)Math.Ceiling(n * DeviceDpi / 96.0);
        var card = new TableLayoutPanel { Width = Scale(330), Height = Scale(250), ColumnCount = 1,
            RowCount = 5, Padding = new Padding(Scale(10)), Margin = new Padding(Scale(6)),
            BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 22));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 16));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var name = new Label { Text = (entry.Favorite ? "★  " : "") + entry.DisplayName, AutoEllipsis = true, Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.FromArgb(35, 50, 68) };
        var id = new Label { Text = LabIdDirectory.DisplayId(entry.ServerId), AutoEllipsis = true,
            Dock = DockStyle.Fill, ForeColor = Color.FromArgb(70, 86, 102) };
        var meta = new Label { Text = entry.LastConnectedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") +
            "\r\nLast route: " + entry.Route + "\r\n" + PasswordSummary(entry), Dock = DockStyle.Fill, AutoEllipsis = true,
            ForeColor = Color.FromArgb(85, 94, 105) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        var open = new Button { Text = "Connect", AutoSize = true };
        var rename = new Button { Text = "Rename", AutoSize = true };
        var more = new Button { Text = "...", AutoSize = true, AccessibleName = "More server actions" };
        var menu = new ContextMenuStrip();
        menu.Items.Add(entry.Favorite ? "Remove favorite" : "Add to favorites", null, (_, _) =>
            Change(() => store.SetFavorite(entry.Pin, !entry.Favorite)));
        if (entry.IsId && entry.Interactive)
            menu.Items.Add("Connection settings...", null, (_, _) => EditConnection(entry));
        AddPasswordActions(menu,entry);
        menu.Items.Add("Copy Server ID", null, (_, _) => LabIdDialogs.CopyText(this, LabIdDirectory.DisplayId(entry.ServerId)));
        menu.Items.Add("Remove from history", null, (_, _) => {
            if (MessageBox.Show(this, "Remove this recent server and its saved password? Saved TLS profiles and server permissions are unchanged.",
                "Remove recent server", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                Change(() => store.Remove(entry.Pin));
        });
        card.Disposed += (_, _) => menu.Dispose();
        more.Click += (_, _) => menu.Show(more, new Point(0, more.Height));
        open.Click += async (_, _) => await connect(entry,true);
        name.DoubleClick += async (_, _) => await connect(entry,true);
        card.DoubleClick += async (_, _) => await connect(entry,true);
        id.DoubleClick += async (_, _) => await connect(entry,true);
        meta.DoubleClick += async (_, _) => await connect(entry,true);
        rename.Click += (_, _) => Rename(entry);
        buttons.Controls.Add(open); buttons.Controls.Add(rename); buttons.Controls.Add(more);
        card.Controls.Add(name, 0, 0); card.Controls.Add(id, 0, 1);
        card.Controls.Add(meta, 0, 2); card.Controls.Add(StatusLabel(entry), 0, 3); card.Controls.Add(buttons, 0, 4);
        return card;
    }
    private void ResizeRows()
    {
        if (mode.SelectedIndex != 1) return;
        int width = Math.Max(240, cards.ClientSize.Width - cards.Padding.Horizontal -
            SystemInformation.VerticalScrollBarWidth - 20);
        foreach (Control row in cards.Controls)
            if (row is TableLayoutPanel && row.Width != width) row.Width = width;
    }
    private Control CreateRow(LabRecentServer entry)
    {
        int Scale(int n) => (int)Math.Ceiling(n * DeviceDpi / 96.0);
        var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 2, Width = Scale(640),
            Height = Scale(104), Padding = new Padding(Scale(6)), Margin = new Padding(Scale(4)),
            BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var name = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
            Text = (entry.Favorite ? "★  " : "") + entry.DisplayName, Font = new Font("Segoe UI", 10, FontStyle.Bold) };
        var id = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Text = LabIdDirectory.DisplayId(entry.ServerId) };
        var meta = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Text = entry.LastConnectedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " / " + entry.Route + "\r\n" + PasswordSummary(entry) };
        var open = new Button { Text = "Connect", AutoSize = true, Dock = DockStyle.Fill };
        var more = new Button { Text = "...", AutoSize = true, Dock = DockStyle.Fill, AccessibleName = "More server actions" };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Rename", null, (_, _) => Rename(entry));
        menu.Items.Add(entry.Favorite ? "Remove favorite" : "Add to favorites", null, (_, _) => Change(() => store.SetFavorite(entry.Pin, !entry.Favorite)));
        if (entry.IsId && entry.Interactive)
            menu.Items.Add("Connection settings...", null, (_, _) => EditConnection(entry));
        AddPasswordActions(menu,entry);
        menu.Items.Add("Copy Server ID", null, (_, _) => LabIdDialogs.CopyText(this, LabIdDirectory.DisplayId(entry.ServerId)));
        menu.Items.Add("Remove from history", null, (_, _) => {
            if (MessageBox.Show(this, "Remove this recent server and its saved password? Saved TLS profiles and server permissions are unchanged.",
                "Remove recent server", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                Change(() => store.Remove(entry.Pin));
        });
        row.Disposed += (_, _) => menu.Dispose();
        more.Click += (_, _) => menu.Show(more, new Point(0, more.Height));
        open.Click += async (_, _) => await connect(entry,true);
        name.DoubleClick += async (_, _) => await connect(entry,true);
        id.DoubleClick += async (_, _) => await connect(entry,true);
        meta.DoubleClick += async (_, _) => await connect(entry,true);
        row.DoubleClick += async (_, _) => await connect(entry,true);
        row.Controls.Add(name, 0, 0); row.Controls.Add(id, 0, 1);
        row.Controls.Add(meta, 1, 0); row.Controls.Add(StatusLabel(entry), 1, 1);
        row.Controls.Add(open, 2, 0); row.Controls.Add(more, 2, 1);
        return row;
    }
    private string PasswordSummary(LabRecentServer entry) => entry.HasSavedPassword ? "Password saved (Windows protected)" :
        canSavePassword(entry) ? "Password not saved" : "Certificate authentication";

    private void AddPasswordActions(ContextMenuStrip menu,LabRecentServer entry)
    {
        if (canSavePassword(entry))
        {
            menu.Items.Add(entry.HasSavedPassword ? "Change saved password..." : "Save password...", null, (_,_) => EditSavedPassword(entry));
            if (entry.HasSavedPassword)
                menu.Items.Add("Connect without saved password",null,async (_,_)=>await connect(entry,false));
        }
        if (entry.HasSavedPassword)
            menu.Items.Add("Forget saved password",null,(_,_)=> {
                if (MessageBox.Show(this,"Remove the saved password for this Server? Server-side settings are unchanged.",
                    "Forget password",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                    Change(()=>store.ForgetPassword(entry));
            });
    }
    private void EditSavedPassword(LabRecentServer entry)
    {
        if (!canSavePassword(entry)) return;
        using var dialog=new Form { Text="Save Server password",StartPosition=FormStartPosition.CenterParent,
            ClientSize=new Size(590,285),MinimumSize=new Size(500,260),AutoScaleMode=AutoScaleMode.Dpi,
            AutoScaleDimensions=new SizeF(96,96),MinimizeBox=false,MaximizeBox=false };
        var layout=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=1,RowCount=5 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var field=new TextBox { UseSystemPasswordChar=true,Dock=DockStyle.Top,MaxLength=128 };
        var note=new Label { AutoSize=true,MaximumSize=new Size(540,0),Text=
            "Server: "+entry.DisplayName+"\r\nSHA-256: "+entry.Pin+"\r\nThis password will be encrypted for the current Windows user and used only after this exact Server is verified. Anyone using this Windows account can connect using the saved password." };
        var error=new Label { AutoSize=true,ForeColor=Color.DarkRed,MaximumSize=new Size(540,0) };
        var buttons=new FlowLayoutPanel { Dock=DockStyle.Fill,AutoSize=true,FlowDirection=FlowDirection.RightToLeft };
        var save=new Button { Text="Save & use automatically",AutoSize=true };
        var cancel=new Button { Text="Cancel",AutoSize=true,DialogResult=DialogResult.Cancel };
        buttons.Controls.Add(save);buttons.Controls.Add(cancel);
        layout.Controls.Add(note,0,0);
        layout.Controls.Add(new Label{Text="New password (not displayed)",AutoSize=true},0,1);
        layout.Controls.Add(field,0,2);layout.Controls.Add(error,0,3);layout.Controls.Add(buttons,0,4);
        save.Click+=(_,_)=>{
            try
            {
                if (!canSavePassword(entry)) throw new InvalidDataException("Server authentication settings changed.");
                store.SavePassword(entry,field.Text);
                dialog.DialogResult=DialogResult.OK;
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
            {error.Text=e is System.Security.Cryptography.CryptographicException?"Windows could not protect the password. Nothing saved.":e.Message;}
            finally {field.Clear();}
        };
        dialog.Controls.Add(layout);dialog.AcceptButton=save;dialog.CancelButton=cancel;
        if (dialog.ShowDialog(this)==DialogResult.OK) Reload();
        field.Clear();
    }
    private bool ConfirmPresence()
    {
        if (consentGiven) return true;
        consentGiven = MessageBox.Show(this,
            "Check registration of saved Server IDs using their previously configured HTTPS Directories? " +
            "No passwords or remote desktop connection requests are sent. Registered does NOT mean reachable. " +
            "Direct-IP-only entries are not probed. Auto status is off by default each time Viewer starts.",
            "Directory status", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        return consentGiven;
    }
    private Label StatusLabel(LabRecentServer entry)
    {
        var label = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 9f) };
        statusLabels.Add((entry,label));
        PaintPresenceLabel(entry,label);
        return label;
    }
    private void PaintPresence()
    {
        if (IsDisposed) return;
        foreach (var item in statusLabels)
            if (!item.Label.IsDisposed) PaintPresenceLabel(item.Entry,item.Label);
    }
    private void PaintPresenceLabel(LabRecentServer entry, Label label)
    {
        var now = DateTimeOffset.UtcNow;
        LabPresence value = presence.TryGetValue((entry.Pin,entry.Directory),out var sample) ? sample :
            new(entry.IsId ? LabPresenceKind.NotChecked : LabPresenceKind.DirectOnly, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        string stamp = value.CheckedUtc == DateTimeOffset.MinValue ? "" : " / " + value.CheckedUtc.ToLocalTime().ToString("HH:mm:ss");
        string text = value.Text(now) + stamp;
        if (label.Text != text) label.Text = text;
        Color color = value.At(now) switch {
            LabPresenceKind.Registered => Color.DarkGreen,
            LabPresenceKind.IdentityInvalid => Color.DarkRed,
            _ => Color.FromArgb(80,90,105)
        };
        if (label.ForeColor != color) label.ForeColor = color;
    }
    private async Task RefreshPresenceAsync()
    {
        if (checking is not null || IsDisposed || !Enabled || !Visible) return;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        checking = stop; checkStatus.Enabled = false;
        checkStatus.Text = "Checking...";
        try
        {
            var entries = store.Load().Where(e => e.IsId).OrderBy(e =>
                presence.TryGetValue((e.Pin,e.Directory),out var sample) ? sample.CheckedUtc : DateTimeOffset.MinValue).ToArray();
            using var gate = new SemaphoreSlim(3,3);
            var jobs = entries.Select(async entry => {
                await gate.WaitAsync(stop.Token);
                try
                {
                    var value = await LabRecentPresence.CheckAsync(entry,stop.Token);
                    if (!stop.IsCancellationRequested && !IsDisposed)
                    {
                        presence[(entry.Pin,entry.Directory)] = value;
                        PaintPresence();
                    }
                }
                finally { gate.Release(); }
            }).ToArray();
            await Task.WhenAll(jobs);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            if (!IsDisposed) { autoStatus.Checked = false; MessageBox.Show(this,"Recent server status could not be checked. " + e.Message,"Directory status",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        }
        finally
        {
            checking = null; nextPoll = DateTimeOffset.UtcNow.AddSeconds(60);
            if (!IsDisposed) { checkStatus.Enabled = true; checkStatus.Text = "Check status"; PaintPresence(); }
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { checking?.Cancel(); statusTimer.Stop(); statusTimer.Dispose(); }
        base.Dispose(disposing);
    }
    private void EditConnection(LabRecentServer entry)
    {
        using var d = new Form { Text = "Saved server connection settings", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(570,270), MinimumSize = new Size(480,270), AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96,96), MinimizeBox = false, MaximizeBox = false };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 7 };
        for (int i=0;i<5;i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var lan = new CheckBox { Text = "Try local LAN / authorized routed LAN", Checked = entry.TryLan, AutoSize = true };
        var p2p = new CheckBox { Text = "Allow external direct P2P (no relay)", Checked = entry.P2p, AutoSize = true };
        var hint = new TextBox { Text = entry.LanHint, Dock = DockStyle.Top, MaxLength = 64,
            PlaceholderText = "Optional exact private Server IPv4", Enabled = lan.Checked };
        lan.CheckedChanged += (_,_) => hint.Enabled = lan.Checked;
        var error = new Label { AutoSize = true, ForeColor = Color.DarkRed, MaximumSize = new Size(520,0) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(save); buttons.Controls.Add(cancel);
        layout.Controls.Add(new Label { Text = entry.DisplayName+" / "+LabIdDirectory.DisplayId(entry.ServerId),AutoSize=true },0,0);
        layout.Controls.Add(lan,0,1);layout.Controls.Add(p2p,0,2);
        layout.Controls.Add(new Label { Text="Preferred internal IPv4 (blank = automatic discovery)",AutoSize=true },0,3);
        layout.Controls.Add(hint,0,4);
        layout.Controls.Add(error,0,5);layout.Controls.Add(buttons,0,6);
        error.Text = "The original Server pin and Directory are unchanged. These preferences do not grant access.";
        save.Click += (_,_) => {
            try { store.EditConnection(entry.Pin,lan.Checked,p2p.Checked,hint.Text);d.DialogResult=DialogResult.OK; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
            { error.Text=e.Message; }
        };
        d.Controls.Add(layout);d.AcceptButton=save;d.CancelButton=cancel;
        if (d.ShowDialog(this)==DialogResult.OK) Reload();
    }
    private void Rename(LabRecentServer entry)
    {
        using var d = new Form { Text = "Rename recent server", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(460, 130), AutoScaleMode = AutoScaleMode.Dpi,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var value = new TextBox { Text = entry.Alias, MaxLength = 80, Dock = DockStyle.Top };
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        bar.Controls.Add(ok); bar.Controls.Add(cancel);
        layout.Controls.Add(new Label { Text = "Alias (blank = Server ID)", AutoSize = true }, 0, 0);
        layout.Controls.Add(value, 0, 1); layout.Controls.Add(bar, 0, 2);
        d.Controls.Add(layout); d.AcceptButton = ok; d.CancelButton = cancel;
        if (d.ShowDialog(this) == DialogResult.OK) Change(() => store.Rename(entry.Pin, value.Text.Trim()));
    }
    private void Change(Action action)
    {
        try { action(); Reload(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        { MessageBox.Show(this, e.Message, "Recent servers", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}
