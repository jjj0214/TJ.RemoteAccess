// SPDX-License-Identifier: GPL-2.0-or-later
// On-device UI: configure optional TLS-protected password authentication.
using System.Drawing;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Lab;

internal static class LabPasswordAccessDialog
{
    internal static void Show(IWin32Window owner, LabPasswordAccess access,
                              LabServerSettings settings,
                              System.Security.Cryptography.X509Certificates.X509Certificate2 cert, bool idOnly = false,
                              LabPasswordAccess? companion = null)
    {
        using var form = new Form {
            Text = idOnly ? "ID password (encrypted TLS)" : "IP password access (TLS required, separate port)",
            Width = 800, Height = 510, MinimumSize = new Size(640, 410),
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96F,96F),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = false, MinimizeBox = false
        };
        DesktopUi.FormStyle(form);DesktopUi.FitWorkArea(form);
        var settingsNow = access.Current();
        var layout = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(13),
            ColumnCount = 2, RowCount = 8,AutoScroll=true
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 8; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var password = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 128 };
        var again = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 128 };
        var controller = new CheckBox {
            Text = "Allow remote keyboard / mouse (default: View only)",
            Checked = settingsNow.CanControl, Dock = DockStyle.Fill
        };
        var pin = LabCertificates.Hash(cert);
        var pinBox = new TextBox { ReadOnly = true, Text = pin, Dock = DockStyle.Fill };
        Row("New password", password, 0);
        Row("Confirm password", again, 1);
        Row("Password access", new Label {
            Text = settingsNow.Enabled ? (idOnly ? "Enabled (password or local approval)" : "Enabled") : (idOnly ? "Not set (local approval)" : "Disabled"),
            AutoSize = true, Anchor = AnchorStyles.Left
        }, 2);
        Row("Password privileges", controller, 3);
        Row("Server TLS pin", pinBox, 4);
        var also = new CheckBox { Text = idOnly ? "Set the same password for IP access" : "Set the same password for ID access",
            AutoSize = true, Checked = false };
        if (companion is not null) Row("Both routes",also,5);
        var info = new Label {
            Dock = DockStyle.Fill,AutoSize=true,ForeColor=DesktopUi.Muted,Padding=new Padding(3,8,3,10),
#if TJRA_STANDALONE_PREVIEW
            Text = idOnly ? "Set 6..128 printable characters. Current ID Viewers can connect with this password or local approval.\n" +
                   "Disable password to require local approval instead. This does not enable the separate IP password port.\n" +
                   "Viewer can explicitly save it for this verified Server. Changing the policy disconnects existing viewers." :
                   $"Password TLS port: {settings.Port + 1} (certificate port: {settings.Port}).\n" +
                   "Viewer > Connect (ID or IP)...: enter IP + password. Verify the full Server SHA-256 on first use.\n" +
                   "Recent servers can optionally retain the password encrypted for the current Windows user. ID password is independent."
#else
            Text = $"Password TLS port: {settings.Port + 1} (certificate port: {settings.Port}).\n" +
                   "Use Viewer > Add password server and copy this SHA-256 pin using a trusted channel.\n" +
                   "No password is stored in the Viewer; no raw/unencrypted password listener exists."
#endif
        };
        DesktopUi.Wrap(info,layout,40);
        layout.Controls.Add(info, 0, 6);
        layout.SetColumnSpan(info, 2);
        var buttons = new FlowLayoutPanel {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,AutoSize=true,WrapContents=true
        };
        void ActionButton(string label, Action action)
        {
            var button = new Button { Text = label, AutoSize = true };
            DesktopUi.Action(button,label=="Set / change password");
            button.Click += (_, _) => action();
            buttons.Controls.Add(button);
        }
        ActionButton("Close", () => form.Close());
        ActionButton("Copy Server pin", () => Clipboard.SetText(pin));
        ActionButton("Disable password", () => {
            if (MessageBox.Show(form,
                    idOnly ? "Disable the ID password and require local approval for new ID sessions? Active viewers will be disconnected." :
                    "Disable password authentication and revoke all current password sessions?",
                    "Disable password access", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                access.Disable();
#if TJRA_STANDALONE_PREVIEW
                MessageBox.Show(form,
                    idOnly ? "ID password disabled. New ID connections require local approval. Active Server will restart." :
                    "Password access disabled. Active Server will restart and revoke existing sessions.",
                    "Password disabled");
#else
                MessageBox.Show(form, "Password access disabled. Restart Server to close its listener.",
                    "Password disabled");
#endif
                form.Close();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(form, ex.Message, "Unable to disable password");
            }
        });
        ActionButton("Set / change password", () => {
            try
            {
                if (password.Text != again.Text)
                    throw new InvalidDataException("Passwords do not match.");
                if (!LabPasswordAccess.ValidPassword(password.Text))
                    throw new InvalidDataException("Password must be 6..128 printable characters (max 256 UTF-8 bytes).");
                bool setBoth = companion is not null && also.Checked;
                var other = setBoth ? companion!.Current() : null;
                if (setBoth)
                {
                    string otherRoute = idOnly ? "IP password TLS listener" : "ID password authentication";
                    string effect = other!.Enabled ? "Update the existing " : "Enable the currently disabled ";
                    if (MessageBox.Show(form, effect + otherRoute + " with the same new password? " +
                        "The other route retains its existing permissions, or View only if newly enabled. Active connections will be disconnected.",
                        "Set password on both routes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                }
                else if (idOnly && MessageBox.Show(form, "Enable this ID password as an alternative to local approval? Active sessions will be disconnected if Server is running. The separate IP password is unchanged.",
                    "Set ID password", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                access.Configure(password.Text, controller.Checked);
                if (setBoth)
                {
                    try { companion!.Configure(password.Text, other!.Enabled && other.CanControl); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                    {
                        MessageBox.Show(form,"The first password was saved, but the second route was not updated: " + ex.Message +
                            "\nReview the two settings. Active Server will restart to revoke stale sessions.","Partial password update",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                        form.Close(); return;
                    }
                }
#if TJRA_STANDALONE_PREVIEW
                MessageBox.Show(form,
                    (setBoth ? "Both password verifiers saved independently. " : "Password verifier saved. ") + "Plaintext password was NOT stored.\n" +
                    "Active Server will restart TLS listeners and disconnect existing sessions.\n" +
                    (idOnly ? "Viewer: connect by Server ID using this password or local approval." :
                    "Viewer: Connect (ID or IP)... using IP on port " + (settings.Port + 1) + "."),
                    "Password access configured");
#else
                MessageBox.Show(form,
                    "Password verifier saved; plaintext password was NOT stored.\n" +
                    "Stop and Start the Lab Server to activate the password listener.",
                    "Password access configured");
#endif
                form.Close();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                      or InvalidDataException or InvalidOperationException)
            {
                MessageBox.Show(form, ex.Message, "Invalid password settings",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { password.Clear(); again.Clear(); }
        });
        layout.Controls.Add(buttons, 0, 7);
        layout.SetColumnSpan(buttons, 2);
        form.Controls.Add(layout);
        form.ShowDialog(owner);
        password.Clear();
        again.Clear();

        void Row(string label, Control ctrl, int row)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true,
                Anchor = AnchorStyles.Left }, 0, row);
            ctrl.Margin=new Padding(4,6,4,6);
            ctrl.MinimumSize=new Size(0,DesktopUi.Px(layout,30));
            layout.Controls.Add(ctrl, 1, row);
        }
    }
}
