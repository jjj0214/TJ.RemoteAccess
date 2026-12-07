// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Lab;

internal static class LabIdDialogs
{
    private const string DefaultDirectory = "https://161.33.174.88:8443";
    private const string DefaultStun = "stun:161.33.174.88:3478";
    private static string ServerSettingsPath => Path.Combine(LabCertificates.ConfigDirectory,
        "id-server.json");
    private static string ViewerSettingsPath => Path.Combine(LabCertificates.ConfigDirectory,
        "id-viewer.json");

    internal static LabIdAccessSettings LoadServer()
    {
        if (!File.Exists(ServerSettingsPath)) return new(Enabled: true, DirectoryUrl: DefaultDirectory, LanEnabled: true, P2pEnabled: true, StunServer: DefaultStun);
        var settings = LabCertificates.LoadSettings<LabIdAccessSettings>(ServerSettingsPath);
        if (settings.Enabled)
        {
            LabIdDirectory.DirectoryUri(settings.DirectoryUrl);
            if (!string.IsNullOrWhiteSpace(settings.AdvertisedAddress))
                LabIdDirectory.NormalizeAddress(settings.AdvertisedAddress);
        }
        if (settings.LanInteractiveEnabled && (!settings.LanEnabled || !settings.Enabled))
            throw new InvalidDataException("LAN approval access requires LAN discovery and HTTPS directory.");
        var routed = LabLanDiscovery.ParseRoutedNetworks(settings.RoutedNetworks);
        if (routed.Length > 0 && !settings.LanInteractiveEnabled)
            throw new InvalidDataException("Routed networks require local ID approval access.");
        if (settings.P2pEnabled)
        {
            if (!settings.Enabled) throw new InvalidDataException("External P2P requires an HTTPS directory.");
            LabP2pPipe.ValidateStun(settings.StunServer);
        }
        return settings;
    }

    private sealed record ShortIdCache(string Directory, string Pin, string ShortId);
    private static string ShortIdCachePath => Path.Combine(LabCertificates.ConfigDirectory, "server-short-id.json");

    // Display cache only: never use this file as a TLS/Directory trust decision.
    internal static string? CachedShortId(string origin, string pin)
    {
        try
        {
            if (!File.Exists(ShortIdCachePath) || new FileInfo(ShortIdCachePath).Length > 4096) return null;
            var cache = LabCertificates.LoadSettings<ShortIdCache>(ShortIdCachePath);
            if (cache.Directory != LabIdDirectory.DirectoryUri(origin).AbsoluteUri ||
                cache.Pin != pin || string.IsNullOrEmpty(cache.ShortId)) return null;
            return LabShortId.Normalize(cache.ShortId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Text.Json.JsonException or ArgumentException) { return null; }
    }

    internal static void CacheShortId(string origin, string pin, string? alias) =>
        LabCertificates.WriteSettings(ShortIdCachePath, new ShortIdCache(
            LabIdDirectory.DirectoryUri(origin).AbsoluteUri, pin, alias is null ? "" : LabShortId.Normalize(alias)));

    internal static void ShowShortIdQr(IWin32Window owner, string alias)
    {
        string code = LabShortId.Normalize(alias);
        bool[,] matrix = LabShortIdQr.Encode(code);
        const int quiet=4, scale=9;
        using var bitmap = new Bitmap((LabShortIdQr.Size+quiet*2)*scale,(LabShortIdQr.Size+quiet*2)*scale);
        using(var g=Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            for(int y=0;y<LabShortIdQr.Size;y++)for(int x=0;x<LabShortIdQr.Size;x++)
                if(matrix[y,x])g.FillRectangle(Brushes.Black,(x+quiet)*scale,(y+quiet)*scale,scale,scale);
        }
        using var dialog=NewDialog("Server ID QR");
        dialog.ClientSize=new Size(365,400);
        var table=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(8)};
        table.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var picture=new PictureBox{Image=bitmap,SizeMode=PictureBoxSizeMode.CenterImage,Dock=DockStyle.Fill};
        var label=new Label{Text=LabShortId.Display(code),AutoSize=true,Anchor=AnchorStyles.None,
            Font=new Font("Segoe UI",16,FontStyle.Bold)};
        var note=new Label{Text="QR contains only the 10-digit ID. No password or certificate is encoded.",AutoSize=true,MaximumSize=new Size(330,0)};
        var copy=new Button{Text="Copy ID",AutoSize=true,Anchor=AnchorStyles.None};
        copy.Click+=(_,_)=>CopyText(dialog,code);
        table.Controls.Add(picture,0,0);table.Controls.Add(label,0,1);table.Controls.Add(note,0,2);table.Controls.Add(copy,0,3);
        dialog.Controls.Add(table);
        dialog.ShowDialog(owner);
        picture.Image=null;
    }

    internal static void ConfigureServer(IWin32Window owner, X509Certificate2 certificate,
        Func<string> idPasswordStatus, Action<IWin32Window> configureIdPassword)
    {
        string pin = LabCertificates.Hash(certificate);
        var existing = LoadServer();
        using var dialog = NewDialog("Server ID access (direct TLS)");
        dialog.Height = 690;
        DesktopUi.FormStyle(dialog);DesktopUi.FitWorkArea(dialog);
        var enabled = new CheckBox { Text = "HTTPS directory",
            Checked = existing.Enabled, AutoSize = true };
        var lan = new CheckBox { Text = "LAN discovery (IPv4)",
            Checked = existing.LanEnabled, AutoSize = true };
        var modes = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true };
        modes.Controls.Add(lan);
        modes.Controls.Add(enabled);
        var p2p = new CheckBox { Text = "External P2P (no relay)", Checked = existing.P2pEnabled, AutoSize = true };
        modes.Controls.Add(p2p);
        var lanInteractive = new CheckBox { Text = "Allow approval/password by ID on local subnet",
            Checked = existing.LanInteractiveEnabled, AutoSize = true, Dock = DockStyle.Fill };
        var stun = new TextBox { Text = existing.StunServer, Dock = DockStyle.Fill,
            PlaceholderText = "stun:your-approved-host:3478" };
        var id = new TextBox { ReadOnly = true, Dock = DockStyle.Fill,
            Text = LabIdDirectory.DisplayId(LabIdDirectory.IdFromPin(pin)) };
        var copyId = new Button { Text = "Copy ID", Dock = DockStyle.Fill };
        var copyPin = new Button { Text = "Copy SHA-256", Dock = DockStyle.Fill };
        var idBar = new TableLayoutPanel { AutoSize=true,Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        idBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        idBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        idBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        idBar.Controls.Add(id, 0, 0);
        idBar.Controls.Add(copyId, 1, 0);
        idBar.Controls.Add(copyPin, 2, 0);
        copyId.Click += (_, _) => CopyText(owner, id.Text);
        copyPin.Click += (_, _) => CopyText(owner, pin);
        var directory = new TextBox { Text = existing.DirectoryUrl, Dock = DockStyle.Fill,
            PlaceholderText = "https://directory.example.com" };
        var address = new TextBox { Text = existing.AdvertisedAddress, Dock = DockStyle.Fill,
            PlaceholderText = "Optional reachable LAN/public IP" };
        var routedNetworks = new TextBox { Text = existing.RoutedNetworks, Dock = DockStyle.Fill,
            PlaceholderText = "Optional: 192.168.110.0/24 or exact viewer IP/32" };
        var passwordPanel = DesktopUi.Actions();
        var passwordStatus = new Label { AutoSize = true, Padding = new Padding(0,7,12,0) };
        var setPassword = new Button { Text = "Set / change ID password...", AutoSize = true };
        void RefreshPasswordStatus()
        {
            passwordStatus.Text = idPasswordStatus();
        }
        RefreshPasswordStatus();
        passwordPanel.Controls.Add(passwordStatus);
        passwordPanel.Controls.Add(setPassword);
        setPassword.Click += (_,_) => {
            try { configureIdPassword(dialog); RefreshPasswordStatus(); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            { MessageBox.Show(dialog,ex.Message,"ID password settings",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        };
        var table = NewTable(8);
        Row(table, "Full Server identity", idBar, 0);
        Row(table, "ID password", passwordPanel, 1);
        Row(table, "Connection routes", modes, 2);
        Row(table, "HTTPS directory", directory, 3);
        Row(table, "Advertised IP", address, 4);
        Row(table, "Approved STUN", stun, 5);
        Row(table, "Local ID access", lanInteractive, 6);
        Row(table, "Allowed routed CIDRs", routedNetworks, 7);
        AddNote(table, "LAN approval access is opt-in: requires LAN discovery, Directory, same-subnet discovery ticket and TLS. " +
            "TCP uses the Server port + 2; UDP discovery uses 15546. Routed access is optional: enter only approved private source CIDRs. " +
            "Advertised IP may be set to the exact private Server IPv4 for automatic ID routing; this publishes that address to the Directory. " +
            "No firewall changes are automatic. " +
            "External P2P needs an HTTPS directory and an approved STUN server. " +
            "ID password set: current Viewers can authenticate with password or local approval. Not set: local approval required. " +
            "ID password changes are saved separately and may restart the active Server. Direct-IP password TLS is independent. " +
            "Screen and files travel directly; TURN and relay are prohibited. Some NAT/firewall combinations cannot connect. " +
            "No firewall rules or router mappings are changed. Copy SHA-256 for directory enrollment. " +
            "Stop/start Server after saving.");
        var enroll = new Button { Text = "Enroll server...", AutoSize = true };
        bool enrolling = false;
        dialog.FormClosing += (_, e) => { if (enrolling) e.Cancel = true; };
        enroll.Click += async (_, _) =>
        {
            if (enrolling) return;
            try
            {
                string origin = LabIdDirectory.DirectoryUri(directory.Text.Trim()).AbsoluteUri;
                string? code = PromptEnrollmentCode(dialog, origin);
                if (code is null) return;
                enrolling = true;
                table.Enabled = false;
                enroll.Text = "Enrolling...";
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var client = new LabIdDirectoryClient(origin);
                await client.EnrollAsync(certificate, code, stop.Token);
                enabled.Checked = true;
                p2p.Checked = true;
                if (string.IsNullOrWhiteSpace(stun.Text) && origin == DefaultDirectory + "/")
                    stun.Text = DefaultStun;
                MessageBox.Show(dialog, "Enrollment successful. Save settings and stop/start Server. " +
                    "No enrollment code is stored; this certificate is now authorized.",
                    "Server enrollment", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or
                InvalidDataException or InvalidOperationException or CryptographicException or OperationCanceledException)
            {
                MessageBox.Show(dialog, ex is OperationCanceledException ?
                    "Enrollment timed out. Check HTTPS connectivity and retry with the same valid code." : ex.Message,
                    "Server enrollment", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                enrolling = false;
                if (!dialog.IsDisposed) { table.Enabled = true; enroll.Text = "Enroll server..."; }
            }
        };
        var check = new Button { Text = "Check connection", AutoSize = true };
        check.Click += async (_, _) =>
        {
            if (enrolling) return;
            enrolling = true;
            table.Enabled = false;
            var report = new List<string>();
            try
            {
                using var client = new LabIdDirectoryClient(directory.Text.Trim());
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                bool enrollment = await client.CheckHealthAsync(deadline.Token);
                report.Add("HTTPS Directory: ready (no relay)");
                report.Add("Managed enrollment: " + (enrollment ? "available" : "not enabled"));
                try
                {
                    var lease = await client.ResolveAsync(LabIdDirectory.IdFromPin(pin), pin, deadline.Token);
                    report.Add("Server ID: registered");
                    report.Add("External P2P: " + (lease.ExternalP2p ? "enabled" : "disabled"));
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or CryptographicException or
                    InvalidDataException or OperationCanceledException or FormatException or System.Text.Json.JsonException)
                { report.Add("Server ID lookup: " + ex.Message); }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or
                CryptographicException or OperationCanceledException or ArgumentException or System.Text.Json.JsonException)
            { report.Add("HTTPS Directory check failed: " + ex.Message); }
            try
            {
                var uri = new Uri("udp://" + LabP2pPipe.ValidateStun(stun.Text.Trim())[5..]);
                await LabStunBindingProbe.CheckAsync(uri.Host, uri.Port, CancellationToken.None);
                report.Add("STUN: valid IPv4 Binding reply (direct P2P not tested)");
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or
                InvalidDataException or OperationCanceledException or ArgumentException)
            { report.Add("STUN check failed: " + ex.Message); }
            finally
            {
                enrolling = false;
                if (!dialog.IsDisposed) table.Enabled = true;
            }
            MessageBox.Show(dialog, string.Join(Environment.NewLine, report),
                "Server connection check", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        AddButtons(dialog, table, "Save", enroll, check);
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        var url = directory.Text.Trim();
        var host = address.Text.Trim();
        if (enabled.Checked)
        {
            url = LabIdDirectory.DirectoryUri(url).AbsoluteUri;
            if (host.Length > 0) host = LabIdDirectory.NormalizeAddress(host);
        }
        if (p2p.Checked)
        {
            if (!enabled.Checked) throw new InvalidDataException("Enable HTTPS directory for external P2P.");
            LabP2pPipe.ValidateStun(stun.Text.Trim());
        }
        if (lanInteractive.Checked && (!enabled.Checked || !lan.Checked))
            throw new InvalidDataException("Enable HTTPS directory and LAN discovery for local approval access.");
        string routed = routedNetworks.Text.Trim();
        if (LabLanDiscovery.ParseRoutedNetworks(routed).Length > 0)
        {
            if (!lanInteractive.Checked) throw new InvalidDataException("Enable local ID access for routed CIDRs.");
            if (routed != existing.RoutedNetworks && MessageBox.Show(owner,
                "Allow the explicitly listed private source networks to request access through signed TCP, mutual TLS and local approval/password? No relay or firewall changes. " +
                "Only enter networks you administer.", "Enable routed private LAN", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        }
        if (lanInteractive.Checked && !existing.LanInteractiveEnabled && MessageBox.Show(owner,
            "Allow same-subnet clients to request remote access using a short-lived discovery ticket and verified TLS? " +
            "Local approval or the configured password is still required. The existing paired and password listeners are unchanged.",
            "Enable local ID approval access", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if ((enabled.Checked || lan.Checked) && MessageBox.Show(owner,
            "Enable the selected ID discovery modes? They disclose public identity and endpoint metadata " +
            "to the approved network/directory. ID authentication requires the configured ID password or explicit local approval. TLS remains mandatory.",
            "Enable ID discovery", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        LabCertificates.WriteSettings(ServerSettingsPath,
            new LabIdAccessSettings(enabled.Checked, url, host, lan.Checked,
                p2p.Checked, stun.Text.Trim(), lanInteractive.Checked, routed));
    }

    internal sealed record ConnectRequest(string Directory, string Id, bool Password, bool TryLan,
        bool P2p, string Stun, bool Interactive = false, string LanHint = "", string? ExpectedPin = null, string? ProfileId = null, bool SavedHint = false, string ShortId = "");

    internal static ConnectRequest? PromptViewer(IWin32Window owner, string? selectedPin, bool certificateMode,
        string? initialTarget = null, string initialHint = "", bool openAdvanced = false)
    {
        string lastDirectory = DefaultDirectory;
        bool tryLan = false, external = true;
        string stunServer = DefaultStun;
        if (File.Exists(ViewerSettingsPath))
        {
            try {
                var saved = LabCertificates.LoadSettings<LabIdAccessSettings>(ViewerSettingsPath);
                lastDirectory = string.IsNullOrWhiteSpace(saved.DirectoryUrl) ? DefaultDirectory : saved.DirectoryUrl;
                tryLan = saved.LanEnabled;
                external = saved.P2pEnabled || string.IsNullOrWhiteSpace(lastDirectory);
                stunServer = string.IsNullOrWhiteSpace(saved.StunServer) ? DefaultStun : saved.StunServer;
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        }
        string initialId = selectedPin is null ? "" :
            LabIdDirectory.DisplayId(LabIdDirectory.IdFromPin(selectedPin));
        var quick = initialTarget is null ? PromptQuickViewer(owner, initialId, lastDirectory, stunServer) :
            (initialTarget, openAdvanced);
        if (quick is null) return null;
        if (!quick.Value.Item2)
        {
            string origin = LabIdDirectory.DirectoryUri(lastDirectory).AbsoluteUri;
            string approvedStun = LabP2pPipe.ValidateStun(stunServer);
            string normalizedId = LabShortId.NormalizeTarget(quick.Value.Item1);
            LabCertificates.WriteSettings(ViewerSettingsPath,
                new LabIdAccessSettings(false, origin, LanEnabled: true,
                    P2pEnabled: true, StunServer: approvedStun));
            _ = LabLanDiscovery.ParseHint(initialHint);
            return new(origin, normalizedId, false, true, true, approvedStun, true, initialHint);
        }
        using var dialog = NewDialog("Connect by Server ID - advanced");
        var directory = new TextBox { Text = lastDirectory, Dock = DockStyle.Fill,
            PlaceholderText = "Optional: https://directory.example.com" };
        var id = new TextBox { Dock = DockStyle.Fill, Text = quick.Value.Item1 };
        var method = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill };
        method.Items.Add("Saved paired identity");
        method.Items.Add("Password TLS (verify Server fingerprint)");
        method.Items.Add("ID access (approval or password)");
        method.SelectedIndex = 2;
        var lan = new CheckBox { Text = "Try verified local LAN",
            Checked = tryLan, AutoSize = true };
        var externalBox = new CheckBox { Text = "External direct P2P (no relay)", Checked = external, AutoSize = true };
        var lanHint = new TextBox { Dock = DockStyle.Fill, Text = initialHint, PlaceholderText = "Optional: exact Server private IPv4" };
        var stun = new TextBox { Text = stunServer, Dock = DockStyle.Fill,
            PlaceholderText = "stun:your-approved-host:3478" };
        var modes = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true };
        modes.Controls.Add(externalBox); modes.Controls.Add(lan);
        void UpdateMethod() {
            bool interactive = method.SelectedIndex == 2;
            if (interactive && !lan.Checked && !externalBox.Checked) externalBox.Checked = true;
            externalBox.Enabled = true;
            lan.Enabled = true;
        }
        method.SelectedIndexChanged += (_, _) => UpdateMethod();
        UpdateMethod();
        var table = NewTable(6);
        Row(table, "HTTPS directory", directory, 0);
        Row(table, "Server ID", id, 1);
        Row(table, "Authentication", method, 2);
        Row(table, "Connection mode", modes, 3);
        Row(table, "Approved STUN", stun, 4);
        Row(table, "LAN IP (optional)", lanHint, 5);
        AddNote(table, "For external access, select P2P and enter the same HTTPS directory and an approved STUN endpoint. " +
            "ID access tries signed same-subnet discovery when selected, then external P2P. Approval or the configured password is required after TLS. Legacy paired/password modes remain available. " +
            "LAN-only: select local LAN, uncheck external P2P. Optional LAN IP uses signed discovery or an exact private routed TCP target (no scan). Routed access requires Server CIDR approval. " +
            "Interactive ID still requires HTTPS Directory identity. No relay or automatic firewall changes.");
        AddButtons(dialog, table, "Resolve & connect");
        if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
        string url = directory.Text.Trim();
        if (url.Length != 0) url = LabIdDirectory.DirectoryUri(url).AbsoluteUri;
        if (url.Length == 0 && (!lan.Checked || externalBox.Checked))
            throw new InvalidDataException("External P2P needs HTTPS directory; LAN-only needs LAN discovery.");
        if (method.SelectedIndex == 2 && (url.Length == 0 || (!lan.Checked && !externalBox.Checked)))
            throw new InvalidDataException("Interactive ID requires HTTPS Directory and at least one route.");
        if (!lan.Checked && !string.IsNullOrWhiteSpace(lanHint.Text)) throw new InvalidDataException("Enable LAN discovery for the LAN IP hint.");
        _ = LabLanDiscovery.ParseHint(lanHint.Text);
        if (externalBox.Checked) LabP2pPipe.ValidateStun(stun.Text.Trim());
        string normalized = LabShortId.NormalizeTarget(id.Text);
        if (LabShortId.LooksLike(normalized) && url.Length == 0)
            throw new InvalidDataException("A new short ID needs its HTTPS Directory; use the full ID for offline LAN.");
        LabCertificates.WriteSettings(ViewerSettingsPath,
            new LabIdAccessSettings(false, url, LanEnabled: lan.Checked,
                P2pEnabled: externalBox.Checked, StunServer: stun.Text.Trim()));
        return new(url, normalized, method.SelectedIndex == 1, lan.Checked,
            externalBox.Checked, stun.Text.Trim(), method.SelectedIndex == 2, lanHint.Text.Trim());
    }

    private static (string Id, bool Advanced)? PromptQuickViewer(IWin32Window owner, string id,
        string directory, string stun)
    {
        using var dialog = new Form {
            Text = "Connect by Server ID", StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96F, 96F),
            ClientSize = new Size(660, 300), MinimumSize = new Size(440, 260),
            Font = new Font("Segoe UI", 10f), MinimizeBox = false, MaximizeBox = false
        };
        var table = new TableLayoutPanel {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(16), AutoScroll = true
        };
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading = new Label { Text = "10-digit Server ID or full ID", AutoSize = true };
        var input = new TextBox { Text = id, Dock = DockStyle.Fill, MaxLength = 64, PlaceholderText = "000-000-0000 or full ID" };
        var summary = new Label { Dock = DockStyle.Fill, Text =
            "Automatic local LAN or external direct P2P. Server approval or password required." + Environment.NewLine +
            "Directory: " + directory + Environment.NewLine + "STUN: " + stun };
        var error = new Label { AutoSize = true, ForeColor = Color.DarkRed };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true,
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var connect = new Button { Text = "Resolve & connect", AutoSize = true };
        var advanced = new Button { Text = "Advanced...", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var check = new Button { Text = "Check connection", AutoSize = true };
        using var checkStop = new CancellationTokenSource();
        dialog.FormClosed += (_, _) => checkStop.Cancel();
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            var report = new List<string>();
            try
            {
                using var client = new LabIdDirectoryClient(directory);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(12));
                bool enrolled = await client.CheckHealthAsync(limit.Token);
                report.Add("HTTPS Directory: ready; managed enrollment " + (enrolled ? "available" : "not enabled"));
                if (!string.IsNullOrWhiteSpace(input.Text))
                {
                    var endpoint = await client.ResolveAsync(input.Text, null, limit.Token);
                    report.Add("Server ID: registered; external P2P " + (endpoint.ExternalP2p ? "enabled" : "disabled"));
                    using var identity = LabP2pConnect.CreateViewerIdentity(interactive: true);
                    var traces = new System.Collections.Concurrent.ConcurrentQueue<string>();
                    var local = await LabLanDiscovery.FindRouteAsync(endpoint.Id, endpoint.Pin, false, limit.Token,
                        LabP2pWire.Pin(identity), trace: traces.Enqueue);
                    report.AddRange(traces);
                    report.Add(local is null ? "LAN approval discovery: no verified same-subnet reply" :
                        "LAN approval discovery: verified signed reply");
                    if (local is not null)
                    {
                        try
                        {
                            using var probe = await LabLanDiscovery.ConnectRouteAsync(local, checkStop.Token);
                            report.Add("LAN TCP: connected to " + local.Endpoint.Address + ":" + local.Endpoint.Port +
                                " (transport only; TLS/admission not tested)");
                        }
                        catch (Exception ex) when (!checkStop.IsCancellationRequested &&
                            (ex is System.Net.Sockets.SocketException or IOException or OperationCanceledException))
                        { report.Add("LAN TCP: failed (" + ex.GetType().Name + " / " + ex.Message + ")"); }
                    }
                    else report.Add("LAN TCP: not tested because no verified discovery reply.");
                }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or
                CryptographicException or OperationCanceledException or ArgumentException or System.Text.Json.JsonException or
                System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException)
            { report.Add("Directory / LAN check: " + ex.Message); }
            if (checkStop.IsCancellationRequested) return;
            try
            {
                var uri = new Uri("udp://" + LabP2pPipe.ValidateStun(stun)[5..]);
                await LabStunBindingProbe.CheckAsync(uri.Host, uri.Port, checkStop.Token);
                report.Add("Viewer STUN: valid IPv4 Binding reply (direct P2P not tested)");
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or
                InvalidDataException or OperationCanceledException or ArgumentException)
            { report.Add("Viewer STUN check: " + ex.Message); }
            if (checkStop.IsCancellationRequested || dialog.IsDisposed) return;
            check.Enabled = true;
            string details = string.Join(Environment.NewLine, report);
            if (MessageBox.Show(dialog, details + Environment.NewLine + Environment.NewLine + "Copy diagnostics?",
                "Viewer connection check", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                CopyText(dialog, details);
        };
        bool advancedSelected = false;
        connect.Click += (_, _) => {
            try
            {
                _ = LabShortId.NormalizeTarget(input.Text);
                _ = LabIdDirectory.DirectoryUri(directory);
                _ = LabP2pPipe.ValidateStun(stun);
                dialog.DialogResult = DialogResult.OK;
            }
            catch (InvalidDataException ex)
            { error.Text = ex.Message + " (Use Advanced to edit connection settings.)"; }
        };
        advanced.Click += (_, _) => { advancedSelected = true; dialog.DialogResult = DialogResult.OK; };
        buttons.Controls.Add(connect); buttons.Controls.Add(cancel); buttons.Controls.Add(advanced);
        buttons.Controls.Add(check);
        table.Controls.Add(heading, 0, 0); table.Controls.Add(input, 0, 1);
        table.Controls.Add(summary, 0, 2); table.Controls.Add(error, 0, 3); table.Controls.Add(buttons, 0, 4);
        dialog.Controls.Add(table); dialog.AcceptButton = connect; dialog.CancelButton = cancel;
        return dialog.ShowDialog(owner) == DialogResult.OK ? (input.Text, advancedSelected) : null;
    }

    private static string? PromptEnrollmentCode(IWin32Window owner, string origin)
    {
        using var dialog = new Form {
            Text = "One-time Server enrollment", StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi, Width = 630, Height = 260,
            MinimizeBox = false, MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var note = new Label { Dock = DockStyle.Fill, Text =
            "Enroll this PC with " + origin + "\n\nEnter a one-time code from your Directory administrator. " +
            "It authorizes this Server certificate, not a Viewer session. It expires after 30 minutes." };
        var input = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 64 };
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = "Enroll", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        string? result = null;
        ok.Click += (_, _) => {
            try { result = LabEnrollmentWire.NormalizeCode(input.Text); dialog.DialogResult = DialogResult.OK; }
            catch (InvalidDataException ex) { MessageBox.Show(dialog, ex.Message, "Enrollment code", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
        layout.Controls.Add(note, 0, 0); layout.Controls.Add(input, 0, 1); layout.Controls.Add(buttons, 0, 2);
        dialog.Controls.Add(layout); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        var accepted = dialog.ShowDialog(owner) == DialogResult.OK;
        input.Clear();
        return accepted ? result : null;
    }

    internal static void CopyText(IWin32Window owner, string text)
    {
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(owner, "Clipboard is busy. Select the ID text and copy again.",
                "Server identity", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private static Form NewDialog(string title) => new() {
        Text = title, Width = 960, Height = 560, MinimumSize = new Size(680, 480),
        AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96F, 96F), Font = new Font("Segoe UI", 10f),
        StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false
    };

    private static TableLayoutPanel NewTable(int fieldRows = 5)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16),
            ColumnCount = 2, RowCount = fieldRows + 2, AutoScroll = true };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < fieldRows; i++) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        return table;
    }

    private static void Row(TableLayoutPanel table, string label, Control value, int index)
    {
        table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, index);
        value.MinimumSize=new Size(0,Math.Max(value.MinimumSize.Height,DesktopUi.Px(table,34)));
        if(value is FlowLayoutPanel flow){flow.AutoSize=true;flow.WrapContents=true;}
        value.Margin=new Padding(4,4,4,4);
        table.Controls.Add(value, 1, index);
    }

    private static void AddNote(TableLayoutPanel table, string note)
    {
        var label = new Label { Text = note, AutoSize=true,Dock = DockStyle.Fill,
            ForeColor = DesktopUi.Muted, Padding=new Padding(2,10,2,8) };
        DesktopUi.Wrap(label,table,48);
        table.Controls.Add(label, 0, table.RowCount - 2);
        table.SetColumnSpan(label, 2);
    }

    private static void AddButtons(Form dialog, TableLayoutPanel table, string title, params Button[] extras)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = true };
        var ok = new Button { Text = title, AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        DesktopUi.Action(ok,true);DesktopUi.Action(cancel);
        bar.Controls.Add(ok);
        bar.Controls.Add(cancel);
        foreach (var extra in extras) {DesktopUi.Action(extra);bar.Controls.Add(extra);}
        table.Controls.Add(bar, 0, table.RowCount - 1);
        table.SetColumnSpan(bar, 2);
        dialog.Controls.Add(table);
        DesktopUi.FormStyle(dialog);DesktopUi.FitWorkArea(dialog);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
    }
}
