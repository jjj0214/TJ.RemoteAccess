// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Windows.Forms;

namespace TJ.RemoteAccess.Lab;

internal sealed class LabRecentServersView : UserControl
{
    private readonly LabRecentServerStore store;
    private readonly Func<LabRecentServer, Task> connect;
    private readonly TextBox search = new() { Width = 210, PlaceholderText = "Search alias or Server ID" };
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly FlowLayoutPanel cards = new() { Dock = DockStyle.Fill, AutoScroll = true,
        WrapContents = true, Padding = new Padding(12), BackColor = Color.FromArgb(238, 241, 245) };
    private readonly Label heading = new() { AutoSize = true, Text = "Recent servers",
        Font = new Font("Segoe UI", 13, FontStyle.Bold), Padding = new Padding(12, 8, 8, 8) };
    internal LabRecentServersView(LabRecentServerStore store, Func<LabRecentServer, Task> connect)
    {
        this.store = store; this.connect = connect;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var refresh = new Button { Text = "Refresh", AutoSize = true, Margin = new Padding(8) };
        refresh.Click += (_, _) => Reload();
        mode.Items.AddRange(new object[] { "Cards", "List" });
        mode.SelectedIndex = 0;
        top.Controls.Add(heading); top.Controls.Add(search); top.Controls.Add(mode); top.Controls.Add(refresh);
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
            foreach (Control child in cards.Controls.Cast<Control>().ToArray()) child.Dispose();
            cards.Controls.Clear();
            var entries = store.Load();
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
        var card = new TableLayoutPanel { Width = Scale(300), Height = Scale(182), ColumnCount = 1,
            RowCount = 4, Padding = new Padding(Scale(10)), Margin = new Padding(Scale(6)),
            BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 26));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var name = new Label { Text = (entry.Favorite ? "★  " : "") + entry.DisplayName, AutoEllipsis = true, Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.FromArgb(35, 50, 68) };
        var id = new Label { Text = LabIdDirectory.DisplayId(entry.ServerId), AutoEllipsis = true,
            Dock = DockStyle.Fill, ForeColor = Color.FromArgb(70, 86, 102) };
        var meta = new Label { Text = entry.LastConnectedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") +
            "\r\nLast route: " + entry.Route, Dock = DockStyle.Fill, AutoEllipsis = true,
            ForeColor = Color.FromArgb(85, 94, 105) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        var open = new Button { Text = "Connect", AutoSize = true };
        var rename = new Button { Text = "Rename", AutoSize = true };
        var more = new Button { Text = "...", AutoSize = true, AccessibleName = "More server actions" };
        var menu = new ContextMenuStrip();
        menu.Items.Add(entry.Favorite ? "Remove favorite" : "Add to favorites", null, (_, _) =>
            Change(() => store.SetFavorite(entry.Pin, !entry.Favorite)));
        menu.Items.Add("Copy Server ID", null, (_, _) => LabIdDialogs.CopyText(this, LabIdDirectory.DisplayId(entry.ServerId)));
        menu.Items.Add("Remove from history", null, (_, _) => {
            if (MessageBox.Show(this, "Remove this recent server? Saved TLS profiles and server permissions are unchanged.",
                "Remove recent server", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                Change(() => store.Remove(entry.Pin));
        });
        card.Disposed += (_, _) => menu.Dispose();
        more.Click += (_, _) => menu.Show(more, new Point(0, more.Height));
        open.Click += async (_, _) => await connect(entry);
        name.DoubleClick += async (_, _) => await connect(entry);
        card.DoubleClick += async (_, _) => await connect(entry);
        id.DoubleClick += async (_, _) => await connect(entry);
        meta.DoubleClick += async (_, _) => await connect(entry);
        rename.Click += (_, _) => Rename(entry);
        buttons.Controls.Add(open); buttons.Controls.Add(rename); buttons.Controls.Add(more);
        card.Controls.Add(name, 0, 0); card.Controls.Add(id, 0, 1);
        card.Controls.Add(meta, 0, 2); card.Controls.Add(buttons, 0, 3);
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
            Height = Scale(90), Padding = new Padding(Scale(6)), Margin = new Padding(Scale(4)),
            BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var name = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
            Text = (entry.Favorite ? "★  " : "") + entry.DisplayName, Font = new Font("Segoe UI", 10, FontStyle.Bold) };
        var id = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Text = LabIdDirectory.DisplayId(entry.ServerId) };
        var meta = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Text = entry.LastConnectedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " / " + entry.Route };
        var open = new Button { Text = "Connect", AutoSize = true, Dock = DockStyle.Fill };
        var more = new Button { Text = "...", AutoSize = true, Dock = DockStyle.Fill, AccessibleName = "More server actions" };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Rename", null, (_, _) => Rename(entry));
        menu.Items.Add(entry.Favorite ? "Remove favorite" : "Add to favorites", null, (_, _) => Change(() => store.SetFavorite(entry.Pin, !entry.Favorite)));
        menu.Items.Add("Copy Server ID", null, (_, _) => LabIdDialogs.CopyText(this, LabIdDirectory.DisplayId(entry.ServerId)));
        menu.Items.Add("Remove from history", null, (_, _) => {
            if (MessageBox.Show(this, "Remove this recent server? Saved TLS profiles and server permissions are unchanged.",
                "Remove recent server", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                Change(() => store.Remove(entry.Pin));
        });
        row.Disposed += (_, _) => menu.Dispose();
        more.Click += (_, _) => menu.Show(more, new Point(0, more.Height));
        open.Click += async (_, _) => await connect(entry);
        name.DoubleClick += async (_, _) => await connect(entry);
        id.DoubleClick += async (_, _) => await connect(entry);
        meta.DoubleClick += async (_, _) => await connect(entry);
        row.DoubleClick += async (_, _) => await connect(entry);
        row.Controls.Add(name, 0, 0); row.Controls.Add(id, 0, 1);
        row.Controls.Add(meta, 1, 0); row.SetRowSpan(meta, 2);
        row.Controls.Add(open, 2, 0); row.Controls.Add(more, 2, 1);
        return row;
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
