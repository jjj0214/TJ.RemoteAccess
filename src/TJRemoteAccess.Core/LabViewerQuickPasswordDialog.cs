// SPDX-License-Identifier: GPL-2.0-or-later
// User-facing IP + password shortcut. No Viewer certificate or manual
// certificate import is required; TLS is still mandatory.
// Password is collected in memory and only transmitted AFTER a separately
// confirmed first-use Server SHA-256 identity.
using System.Drawing;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Lab;

internal static class LabViewerQuickPasswordDialog
{
    internal sealed record ConnectionChoice(string? Id, string Hint, bool Advanced, LabQuickPasswordRequest? Password);

    internal static ConnectionChoice? Prompt(IWin32Window owner, string? defaultTarget)
    {
        using var dialog = new Form {
            Text = "Connect to remote Server",
            ClientSize = new Size(650, 350), MinimumSize = new Size(520, 350),
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96F, 96F),
            Font = new Font("Segoe UI", 10f), StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false
        };
        DesktopUi.FormStyle(dialog);DesktopUi.FitWorkArea(dialog);
        dialog.ClientSize=new Size(720,400);
        var table = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(16),
            ColumnCount = 2, RowCount = 7, AutoScroll = true
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) table.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var target = new TextBox { Text = defaultTarget ?? "", Dock = DockStyle.Fill,
            PlaceholderText = "Server ID or IP / host", MaxLength = 253 };
        var kind = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var port = new NumericUpDown { Minimum = 1024, Maximum = 65535,
            Value = LabCertificates.DefaultPort + 1, Width = 115 };
        var password = new TextBox { UseSystemPasswordChar = true, Dock = DockStyle.Fill, MaxLength = 128 };
        var hint = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Optional exact private Server IPv4", MaxLength = 64 };
        var portLabel = new Label { Text = "Password TLS port", AutoSize = true, Anchor = AnchorStyles.Left };
        var passwordLabel = new Label { Text = "Password", AutoSize = true, Anchor = AnchorStyles.Left };
        var hintLabel = new Label { Text = "Internal IPv4", AutoSize = true, Anchor = AnchorStyles.Left };
        var info = new Label { Dock = DockStyle.Fill, AutoSize=true,ForeColor=DesktopUi.Muted };
        DesktopUi.Wrap(info,table,44);
        var error = new Label { AutoSize = true, ForeColor = DesktopUi.Error };
        DesktopUi.Wrap(error,table,44);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.RightToLeft };
        var connect = new Button { Text = "Connect", AutoSize = true };
        var advanced = new Button { Text = "Advanced ID settings...", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        ConnectionChoice? choice = null;
        string? Id()
        {
            try { return LabShortId.NormalizeTarget(target.Text.Trim()); }
            catch (InvalidDataException) { return null; }
        }
        void RefreshMode()
        {
            bool isId = Id() is not null || LabShortId.LooksLike(target.Text.Trim());
            bool empty = string.IsNullOrWhiteSpace(target.Text);
            kind.Text = empty ? "Enter Server ID or IP / hostname" : isId ? "Server ID (10 digits or full ID) / automatic direct connection" : "Direct IP / password TLS";
            port.Visible = portLabel.Visible = password.Visible = passwordLabel.Visible = !isId;
            hint.Visible = hintLabel.Visible = isId;
            if (isId) password.Clear();
            advanced.Enabled = isId || empty;
            info.Text = isId
                ? "Try same-subnet discovery, then an exact authorized private route, then direct external P2P. Server approval or password required. No relay."
                : "No Viewer certificate needed. First connection requires verifying the full Server fingerprint. After connecting, save it optionally in Recent servers.";
            error.Text = "";
        }
        void Choose(bool useAdvanced)
        {
            try
            {
                string? id = Id();
                if (id is not null || (useAdvanced && string.IsNullOrWhiteSpace(target.Text)))
                {
                    _ = LabLanDiscovery.ParseHint(hint.Text);
                    choice = new(id ?? "", hint.Text.Trim(), useAdvanced, null);
                }
                else
                {
                    string host = target.Text.Trim();
                    string compact = host.Replace("-", "").Replace(" ", "");
                    if (compact.Length > 0 && compact.All(char.IsAsciiDigit))
                        _ = LabShortId.NormalizeTarget(host); // never treat a mistyped numeric ID as a DNS/IP target
                    if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
                        throw new InvalidDataException("Enter a valid Server ID or IP / hostname.");
                    if (!LabWire.ValidPassword(password.Text))
                        throw new InvalidDataException("Enter the configured Server password (6..128 printable characters).");
                    choice = new(null, "", false, new LabQuickPasswordRequest(host, (int)port.Value, password.Text));
                }
                password.Clear();
                dialog.DialogResult = DialogResult.OK;
            }
            catch (InvalidDataException ex) { error.Text = ex.Message; }
        }
        table.Controls.Add(new Label { Text = "Remote Server", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        table.Controls.Add(target, 1, 0);
        table.Controls.Add(kind, 1, 1);
        var detailLabel = new Panel { Dock = DockStyle.Fill };
        var detailInput = new Panel { Dock = DockStyle.Fill };
        portLabel.Dock = hintLabel.Dock = DockStyle.Fill;
        port.Dock = DockStyle.Left;
        detailLabel.Controls.Add(portLabel); detailLabel.Controls.Add(hintLabel);
        detailInput.Controls.Add(port); detailInput.Controls.Add(hint);
        table.Controls.Add(detailLabel, 0, 2); table.Controls.Add(detailInput, 1, 2);
        table.Controls.Add(passwordLabel, 0, 3); table.Controls.Add(password, 1, 3);
        table.Controls.Add(info, 0, 4); table.SetColumnSpan(info, 2);
        table.Controls.Add(error, 0, 5); table.SetColumnSpan(error, 2);
        DesktopUi.Action(connect,true);DesktopUi.Action(cancel);DesktopUi.Action(advanced);
        buttons.Controls.Add(connect); buttons.Controls.Add(cancel); buttons.Controls.Add(advanced);
        table.Controls.Add(buttons, 0, 6); table.SetColumnSpan(buttons, 2);
        target.TextChanged += (_, _) => RefreshMode();
        connect.Click += (_, _) => Choose(false);
        advanced.Click += (_, _) => Choose(true);
        dialog.Controls.Add(table); dialog.AcceptButton = connect; dialog.CancelButton = cancel;
        RefreshMode();
        target.Select();
        return dialog.ShowDialog(owner) == DialogResult.OK ? choice : null;
    }

    internal static bool ConfirmFirstUse(IWin32Window owner, string host, int port,
                                          string fullSha256)
    {
        // The TLS handshake is encrypted but not yet trusted. Nothing
        // password-related has been sent at this point.
        string grouped = string.Join("  ", Enumerable.Range(0, 8)
            .Select(i => fullSha256.Substring(i * 8, 8)));
        var message = $"First connection to {host}:{port}.\n\n" +
            "Verify this SHA-256 fingerprint on the Server PC:\n\n" +
            grouped + "\n\n" +
            "On that PC: Server tray > Password access > Copy Server pin.\n\n" +
            "An impostor on this network could display a DIFFERENT fingerprint. " +
            "Do not proceed unless you can verify the match.\n" +
            "Only after you choose Yes will your password be transmitted over TLS.\n\n" +
            "Trust and save this server identity?";
        return MessageBox.Show(owner, message, "Verify Server identity before sending password",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }
}
