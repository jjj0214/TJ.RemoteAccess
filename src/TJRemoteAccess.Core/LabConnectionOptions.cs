// SPDX-License-Identifier: GPL-2.0-or-later
// Local per-user Viewer preferences. Never stores passwords, certificates or trust pins.
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Lab;

internal sealed record LabViewerConnectionOptions(
    bool ViewOnly = false, bool FullScreen = false, bool AutoReconnect = false,
    int JpegQuality = 85, int FramesPerSecond = 15, bool SwapMouseButtons = false, bool AutoReconnectId = false,
    LabDisplayMode DisplayQuality = LabDisplayMode.Balanced, int DisplayPolicyRevision = 0)
{
    internal static string SettingsFile =>
        Path.Combine(LabCertificates.ConfigDirectory, "viewer-connection-options.json");

    internal LabViewerConnectionOptions Validate()
    {
        Capture.Encode();
        return this;
    }

    internal LabDisplaySettings Capture => new(DisplayQuality,checked((byte)JpegQuality),checked((byte)FramesPerSecond));
    internal (LabMessage Type, byte[] Payload) CapturePacket(System.Net.Security.SslApplicationProtocol protocol) =>
        LabWire.HasDisplay(protocol) ? (LabMessage.DisplayOptions,Capture.Encode()) :
            (LabMessage.CaptureOptions,LabWire.CaptureSettings(Capture.Quality,Capture.Fps));

    // Original TightVNC Viewer supports swapping only the two primary mouse buttons.
    // Middle-button state must remain unchanged; never alter remote click authority.
    internal byte MapMouseButtons(byte buttons)
    {
        if ((buttons & ~7) != 0) throw new InvalidDataException("Invalid mouse buttons.");
        if (!SwapMouseButtons) return buttons;
        return (byte)((buttons & 4) | ((buttons & 1) << 1) | ((buttons & 2) >> 1));
    }

    internal bool MayAutoReconnect(bool authenticatedWithCertificate, bool manualDisconnect) =>
        AutoReconnect && authenticatedWithCertificate && !manualDisconnect;

    internal static LabViewerConnectionOptions Load()
    {
        if (!File.Exists(SettingsFile)) return new();
        try
        {
            return ParseSaved(File.ReadAllText(SettingsFile));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or
            IOException or UnauthorizedAccessException or OverflowException)
        { return new(); }
    }

    // Earlier releases selected experimental PNG tiles by default. Migrate only
    // old display preferences; a later explicit selection is retained on Save.
    internal static LabViewerConnectionOptions ParseSaved(string json)
    {
        var saved = (JsonSerializer.Deserialize<LabViewerConnectionOptions>(json) ?? new()).Validate();
        if (saved.DisplayPolicyRevision != 0) return saved;
        return saved with { DisplayQuality = saved.Capture.UsesTiles ? LabDisplayMode.Balanced : saved.DisplayQuality,
                            DisplayPolicyRevision = 1 };
    }

    internal void Save()
    {
        Validate();
        Directory.CreateDirectory(LabCertificates.ConfigDirectory);
        string staging = SettingsFile + ".tmp";
        File.WriteAllText(staging, JsonSerializer.Serialize(this with { DisplayPolicyRevision = 1 },
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(staging, SettingsFile, overwrite: true);
    }
}

internal static class LabViewerConnectionOptionsDialog
{
    internal static LabViewerConnectionOptions? Prompt(IWin32Window owner,
        LabViewerConnectionOptions current)
    {
        using var form = new Form {
            Text = "TJ.RemoteAccess - Connection Options",
            Width = 760, Height = 560, MinimumSize = new Size(540, 430),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = false, MinimizeBox = false
        };
        DesktopUi.FormStyle(form);DesktopUi.FitWorkArea(form);
        var layout = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(14),
            RowCount = 10, ColumnCount = 2,AutoScroll=true
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for(int i=0;i<10;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var viewOnly = new CheckBox { Text = "View only (no input)", AutoSize = true, Checked = current.ViewOnly };
        var fullScreen = new CheckBox { Text = "Full screen on connect", AutoSize = true, Checked = current.FullScreen };
        var autoReconnect = new CheckBox {
            Text = "Reconnect certificate profiles automatically", AutoSize = true,
            Checked = current.AutoReconnect
        };
        var autoId = new CheckBox {
            Text = "Retry ID once after transport timeout (reauthenticate)", AutoSize = true,
            Checked = current.AutoReconnectId
        };
#if !TJRA_STANDALONE_PREVIEW
        autoId.Enabled = false;
#endif
        var quality = new NumericUpDown {
            Minimum = 25, Maximum = 90, Value = current.JpegQuality,
            DecimalPlaces = 0, Width = 80
        };
        var fps = new NumericUpDown {
            Minimum = 2, Maximum = 20, Value = current.FramesPerSecond,
            DecimalPlaces = 0, Width = 80
        };
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width=330 };
        mode.Items.AddRange(new object[] { "Performance - reduced JPEG (20 FPS)", "Balanced - native JPEG (recommended)",
            "Sharp Text - PNG tiles (experimental)", "Lossless - PNG tiles (experimental)" });
        mode.SelectedIndex=(int)current.DisplayQuality;
#if !TJRA_STANDALONE_PREVIEW
        mode.Enabled=false;
#endif
        mode.SelectedIndexChanged += (_,_) =>
        {
            (int q,int rate) = mode.SelectedIndex switch { 0 => (65,20), 1 => (85,15), 2 => (90,12), _ => (90,6) };
            quality.Value=q; fps.Value=rate;
        };
        var swapMouse = new CheckBox { Text = "Swap left / right mouse buttons", AutoSize = true,
            Checked = current.SwapMouseButtons };
        AddRow(0, "Input mode", viewOnly);
        AddRow(1, "Display", fullScreen);
        AddRow(2, "Recovery", autoReconnect);
        AddRow(3, "ID recovery", autoId);
        AddRow(4, "Quality preset", mode);
        AddRow(5, "JPEG / fallback (25–90)", quality);
        AddRow(6, "Max FPS (2–20)", fps);
        AddRow(7, "Mouse", swapMouse);
        var message = new Label {
            Dock = DockStyle.Fill,
            Text = "Balanced is recommended for stable full-frame display. PNG tile presets are experimental; switch to Balanced if grid artifacts appear. " +
                   "JPEG is the fallback for older peers. Capture settings are shared and applied only by the Controller. View-only requires reconnect. " +
                   "ID retry reauthenticates with approval or an explicitly saved password. No retry after authentication denial. " +
                   "Passwords are not stored in Connection Options. " +
                   "Ctrl+Alt+Del / Winlogon / UAC are not supported.",
            AutoSize = true, ForeColor=DesktopUi.Muted,Padding=new Padding(0,8,0,8)
        };
        DesktopUi.Wrap(message,layout,44);layout.Controls.Add(message, 0, 8);
        layout.SetColumnSpan(message, 2);
        var buttons = new FlowLayoutPanel {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,AutoSize=true,WrapContents=true
        };
        var save = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        DesktopUi.Action(save,true);DesktopUi.Action(cancel);
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons, 0, 9);
        layout.SetColumnSpan(buttons, 2);
        form.Controls.Add(layout);
        form.AcceptButton = save;
        form.CancelButton = cancel;
        if (form.ShowDialog(owner) != DialogResult.OK) return null;
        return new LabViewerConnectionOptions(viewOnly.Checked, fullScreen.Checked,
            autoReconnect.Checked, (int)quality.Value, (int)fps.Value, swapMouse.Checked, autoId.Checked,
            (LabDisplayMode)mode.SelectedIndex).Validate();

        void AddRow(int row, string label, Control ctrl)
        {
            layout.Controls.Add(new Label {
                Text = label, AutoSize = true, Anchor = AnchorStyles.Left
            }, 0, row);
            ctrl.Margin=new Padding(4,7,4,7);
            if(ctrl is CheckBox box){box.MaximumSize=new Size(480,0);box.AutoSize=true;}
            layout.Controls.Add(ctrl, 1, row);
        }
    }
}
