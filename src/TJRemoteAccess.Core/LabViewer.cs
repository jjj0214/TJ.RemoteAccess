// SPDX-License-Identifier: GPL-2.0-or-later
// Interactive mutually authenticated Windows desktop viewer (LAB ONLY).
using System.Drawing;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Lab;

internal static class LabViewerProgram
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var launch = LabViewerLaunchOptions.Parse(args);
            var store = new LabViewerProfileStore();
            // Resolve before opening: an invalid ID must never silently
            // connect the previously selected, different server.
            launch.Resolve(store.Load());
            Application.Run(new LabViewerForm(store, launch));
        }
        catch (Exception ex)
        {
#if TJRA_STANDALONE_PREVIEW
            MessageBox.Show(ex.Message, "TJ.RemoteAccess Viewer Preview",
#else
            MessageBox.Show(ex.Message, "TJ.RemoteAccess Lab Viewer",
#endif
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed class LabViewerForm : Form
{
    private readonly LabViewerProfileStore _profileStore;
    private readonly ComboBox _profilePicker = new() {
        Width = 275, DropDownStyle = ComboBoxStyle.DropDownList
    };
    private readonly Button _addProfile = new() { Text = "Add server", AutoSize = true };
    private readonly Button _addPassword = new() { Text = "Add password server", AutoSize = true };
#if TJRA_STANDALONE_PREVIEW
    private readonly Button _quickConnect = new() {
        Text = "Connect (ID or IP)...", AutoSize = true
    };
    private CancellationTokenSource? _idLookup;
    private LabIdDialogs.ConnectRequest? _lastIdRequest;
    private readonly LabRecentServerStore _recentStore = new();
    private readonly LabRecentServersView _recentView;
    private string _idDiagnostics = "";
#endif
    private readonly Button _editProfile = new() { Text = "Edit", AutoSize = true };
    private readonly Button _removeProfile = new() { Text = "Remove", AutoSize = true };
    private readonly Button _detailsProfile = new() { Text = "Identity", AutoSize = true };
    private readonly Button _refreshProfile = new() { Text = "Refresh", AutoSize = true };
    private readonly TextBox _host = new() { Width = 210 };
    private readonly NumericUpDown _port = new() {
        Minimum = 1024, Maximum = 65535, Width = 80
    };
    private readonly Button _connect = new() { Text = "Connect", AutoSize = true };
    private readonly Button _disconnect = new() { Text = "Disconnect", AutoSize = true, Enabled = false };
    private readonly ComboBox _displayMode = new() { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Panel _canvasHost = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(25, 25, 25) };
    private readonly Button _pauseDisplay = new() { Text = "Pause display", AutoSize = true };
    private readonly Button _snapshot = new() { Text = "Save snapshot", AutoSize = true };
    private readonly Button _sendTaskManager = new() { Text = "Send Ctrl+Shift+Esc", AutoSize = true };
    private readonly Button _refreshScreen = new() { Text = "Refresh screen", AutoSize = true };
    private readonly Button _connectionInfo = new() { Text = "Connection info", AutoSize = true };
    private readonly Button _sendFile = new() { Text = "Send file...", AutoSize = true };
    private readonly Button _receiveFile = new() { Text = "Receive file...", AutoSize = true };
    private readonly Button _transferFiles = new() { Text = "Transfer Files...", AutoSize = true };
    private readonly LabRemoteFileClient _remoteFileClient;
    private readonly LabViewerTransfers _transfers;
    private readonly Button _connectionOptionsButton = new() { Text = "Connection options...", AutoSize = true };
    private readonly Button _reconnect = new() { Text = "Reconnect", AutoSize = true };
    private readonly Button _fullScreenButton = new() { Text = "Full screen", AutoSize = true };
    private LabViewerConnectionOptions _options;
    private readonly System.Windows.Forms.Timer _reconnectTimer = new() { Interval = 4000 };
    private int _reconnectAttempts;
    private LabViewerProfile? _retryProfile;
    private LabViewerProfile? _protectedRetryProfile;
#if TJRA_STANDALONE_PREVIEW
    private LabIdDialogs.ConnectRequest? _retryId;
    private LabIdDialogs.ConnectRequest? _protectedRetryId;
#endif
    private bool HasProtectedRecovery => _protectedRetryProfile is not null
#if TJRA_STANDALONE_PREVIEW
        || _protectedRetryId is not null
#endif
        ;
    private void ClearProtectedRecovery()
    {
        _protectedRetryProfile=null;
#if TJRA_STANDALONE_PREVIEW
        _protectedRetryId=null;
#endif
    }
    private LabSessionHealth? _health;
    private string _lastSessionDiagnostics = "";
    private readonly Label _linkHealth = new() { Text = "Disconnected", AutoSize = true, Padding = new Padding(8,6,0,0) };
    private readonly FlowLayoutPanel _connectActions = DesktopUi.Actions();
    private readonly FlowLayoutPanel _sessionActions = DesktopUi.Actions();
    private readonly FlowLayoutPanel _profileActions = DesktopUi.Actions();
    private readonly FlowLayoutPanel _sessionSummary = DesktopUi.Actions();
    private readonly Label _sessionIdentity = new() { AutoSize=true, Padding=new Padding(4,6,4,0) };
    private readonly Label _sessionRole = new() { AutoSize=true, Padding=new Padding(4,6,4,0) };
    private readonly Label _sessionRoute = new() { AutoSize=true, Padding=new Padding(4,6,4,0) };
    private readonly Button _profilesButton = new() {Text="Saved TLS profiles...",AutoSize=true};
    private readonly Button _detailsButton = new() {Text="Connection details",AutoSize=true};
    private bool _showProfiles;
    private bool _showDetails;
    private FormWindowState _previousWindowState;
    private Rectangle _previousBounds;
    private readonly LabAuditWriter _viewerAudit = new(Path.Combine(LabCertificates.ConfigDirectory,"Audit","Viewer"));
    private LabViewerProfile? _activeProfile;
    private DateTimeOffset _connectedAt;
    private ToolStripMenuItem? _ctrlToggle;
    private ToolStripMenuItem? _altToggle;
    private readonly object _clipboardGuard = new();
    private Guid? _clipboardWriteId;
    private Guid? _clipboardReadId;
    private LabViewerClipboardSync? _clipboardSync;
    private ToolStripMenuItem? _autoClipboardMenu = null;
    private bool _manualDisconnect;
    private bool _idSession;
    private string _connectionRoute = "IP / direct TLS";
    private bool _fullScreen;
    private volatile bool _displayPaused;
    private LabTransferFilesForm? _transferFilesWindow;
    private string? _managerDownloadFolder;
    private string? _managerExpectedFile;
    // Selectable, wrapped diagnostics remain visible at narrow widths.
    private readonly TextBox _status = new() {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        WordWrap = true, ScrollBars = ScrollBars.Vertical,
        BackColor = SystemColors.Control, ForeColor = SystemColors.ControlText,
        BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(4)
    };
    private readonly RemoteCanvas _picture = new() {
        Dock = DockStyle.Fill, BackColor = Color.FromArgb(30, 30, 30),
        SizeMode = PictureBoxSizeMode.Zoom
    };
    private SemaphoreSlim _outgoingMutex = new(1);
    private readonly HashSet<ushort> _heldKeys = new();
    private CancellationTokenSource? _stop;
    private TcpClient? _tcp;
    private Stream? _externalTransport;
    private SslStream? _tls;
    private LabRole _role;
    private int _desktopWidth = 1, _desktopHeight = 1;
    private int _frameCount;
    // A busy UI must not accumulate an unbounded backlog of decoded Bitmaps.
    private string _receivedCodec = "Waiting for frame";
    private int _lastX, _lastY;
    private long _lastMoveAt;
    private bool _connected;
    private bool _loadingProfiles;
    private bool _connecting;
    // KeepAlive is a per-session background task; never depend on the UI message pump.

    internal LabViewerForm(LabViewerProfileStore profileStore, LabViewerLaunchOptions? launch = null)
    {
        _profileStore = profileStore;
        _options = LabViewerConnectionOptions.Load();
        _picture.FastScaling=_options.DisplayQuality==LabDisplayMode.Performance;
        _remoteFileClient = new LabRemoteFileClient(SendTransferAsync);
        _transfers = new LabViewerTransfers(SendTransferAsync, SelectDownloadDestinationAsync,
            message => {
                ShowStatus(message);
                _transferFilesWindow?.ReportStatus(message);
            }, (done, total) => _transferFilesWindow?.ReportProgress(done, total));
#if TJRA_STANDALONE_PREVIEW
        Text = "TJ.RemoteAccess Viewer v" + LabWire.RunningVersion + "-preview";
#else
        Text = "TJ.RemoteAccess Lab Viewer - TEST ONLY";
#endif
        DoubleBuffered = true;
        DesktopUi.FormStyle(this);
        DesktopUi.FitWorkArea(this);
        MinimumSize = new Size(720, 440);
        Width = 1210;
        Height = 790;
        KeyPreview = true;
        _port.Value = LabCertificates.DefaultPort;
        // One compact toolbar adapts to the current session; profile
        // administration is separate from everyday ID connections.
        var toolbar = new FlowLayoutPanel {
            Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,
            WrapContents=false,AutoScroll=true,Margin=Padding.Empty
        };
        _connectActions.Controls.Add(DesktopUi.Heading("Connections"));
#if TJRA_STANDALONE_PREVIEW
        _connectActions.Controls.Add(_quickConnect);
        _quickConnect.Click += async (_, _) => await ConnectUnifiedAsync();
        _connect.Text = "Connect saved";
        var updateButton=TJ.RemoteAccess.Updates.DesktopUpdateDialog.CreateButton(this,TJ.RemoteAccess.Updates.DesktopUpdateKind.Product);
        _connectActions.Controls.Add(updateButton);
#else
        _showProfiles=true;
#endif
        _connectActions.Controls.Add(_profilesButton);
        _connectActions.Controls.Add(_connectionOptionsButton);
        _profileActions.Controls.Add(new Label { Text="Saved TLS profile",AutoSize=true,Padding=new Padding(0,8,0,0) });
        _profileActions.Controls.Add(_profilePicker);
        _profileActions.Controls.Add(_connect);
        _profileActions.Controls.Add(_addProfile);
        _profileActions.Controls.Add(_addPassword);
        _profileActions.Controls.Add(_editProfile);
        _profileActions.Controls.Add(_removeProfile);
        _profileActions.Controls.Add(_detailsProfile);
        _profileActions.Controls.Add(_refreshProfile);
        _profileActions.Controls.Add(new Label {Text="Host / port",AutoSize=true,Padding=new Padding(0,8,0,0)});
        _profileActions.Controls.Add(_host);
        _profileActions.Controls.Add(_port);
        _profilesButton.Click+=(_,_)=>{_showProfiles=!_showProfiles;UpdateProfileControls();};
        _sessionActions.Controls.Add(_disconnect);
        _sessionActions.Controls.Add(_reconnect);
        _sessionActions.Controls.Add(_transferFiles);
        _sessionActions.Controls.Add(_connectionInfo);
        _sessionActions.Controls.Add(_fullScreenButton);
        _displayMode.Items.AddRange(new object[] { "Fit", "10%", "15%", "25%", "50%", "75%", "90%", "100%", "125%", "150%", "200%", "400%" });
        _displayMode.SelectedIndex=0;
        _sessionActions.Controls.Add(_displayMode);
        _sessionActions.Controls.Add(_pauseDisplay);
        _sessionActions.Controls.Add(_refreshScreen);
        _sessionActions.Controls.Add(_detailsButton);
        // Less frequent operations remain accessible from the menu.
        _detailsButton.Click+=(_,_)=>{_showDetails=!_showDetails;_detailsButton.Text=_showDetails?"Hide details":"Connection details";MeasureChromeRequest();};
        _sessionSummary.Controls.Add(_linkHealth);
        _sessionSummary.Controls.Add(_sessionIdentity);
        _sessionSummary.Controls.Add(_sessionRole);
        _sessionSummary.Controls.Add(_sessionRoute);
        _sessionSummary.BackColor=DesktopUi.Panel;
        DesktopUi.Emphasize(_linkHealth,DesktopUi.Ink);
        foreach(var button in _connectActions.Controls.OfType<Button>().Concat(_profileActions.Controls.OfType<Button>())
            .Concat(_sessionActions.Controls.OfType<Button>()))
            DesktopUi.Action(button,button==_connect || button==_transferFiles
#if TJRA_STANDALONE_PREVIEW
                || button==_quickConnect
#endif
            );
        toolbar.Controls.AddRange(new Control[]{_connectActions,_profileActions,_sessionActions,_sessionSummary});
        toolbar.SizeChanged+=(_,_)=>{
            int width=Math.Max(1,toolbar.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-4);
            foreach(Control group in toolbar.Controls)
            {
                if(group.MaximumSize.Width!=width)group.MaximumSize=new Size(width,0);
                if(group.Width!=width)group.Width=width;
            }
        };

        _canvasHost.Controls.Add(_picture);
#if TJRA_STANDALONE_PREVIEW
        _recentView = new LabRecentServersView(_recentStore, ConnectRecentAsync, CanSaveRecentPassword);
        _canvasHost.Controls.Add(_recentView);
        _recentView.BringToFront();
        _recentView.Reload();
#endif
        // Separate layout rows keep the canvas from covering controls or status.
        var layout = new TableLayoutPanel {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            Margin = Padding.Empty, Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        Controls.Add(layout);
        layout.Controls.Add(InstallViewerMenu(toolbar), 0, 0);
        layout.Controls.Add(toolbar, 0, 1);
        _canvasHost.Margin = Padding.Empty;
        layout.Controls.Add(_canvasHost, 0, 2);
        layout.Controls.Add(_status, 0, 3);
        bool measuring = false;
        void MeasureChrome()
        {
            if (measuring || layout.IsDisposed || layout.ClientSize.Width <= 0) return;
            measuring = true;
            try
            {
                // Full diagnostics remain in the selectable textbox, but
                // normal active sessions use a compact one-line footer.
                int statusHeight = _showDetails || !_connected
                    ? Math.Max(_status.Font.Height*3+16,DesktopUi.Px(this,68))
                    : Math.Max(_status.Font.Height+14,DesktopUi.Px(this,30));
                int toolbarHeight = 0;
                if (toolbar.Visible)
                {
                    int available = Math.Max(1, layout.ClientSize.Width - 8);
                    int desired=toolbar.Controls.Cast<Control>().Where(c=>c.Visible)
                        .Sum(c=>c.GetPreferredSize(new Size(available,0)).Height+c.Margin.Vertical)+4;
                    // Preserve remote image area. Overflow scrolls only the
                    // toolbar and all actions remain available in menus.
                    int cap=Math.Max(toolbar.Font.Height*3,
                        Math.Min(layout.ClientSize.Height*35/100,
                            layout.ClientSize.Height-statusHeight-DesktopUi.Px(this,180)-(MainMenuStrip?.Height??28)));
                    toolbarHeight = Math.Min(desired, cap);
                }
                if (layout.RowStyles[1].Height != toolbarHeight)
                    layout.RowStyles[1].Height = toolbarHeight;
                if (layout.RowStyles[3].Height != statusHeight)
                    layout.RowStyles[3].Height = statusHeight;
            }
            finally { measuring = false; }
        }
        _measureChrome=MeasureChrome;
        layout.SizeChanged += (_, _) => MeasureChrome();
        toolbar.Layout += (_, _) => MeasureChrome();
        toolbar.VisibleChanged += (_, _) => MeasureChrome();
        _status.FontChanged += (_, _) => MeasureChrome();
        _status.TextChanged += (_,_)=>{ if(!_connected) MeasureChrome(); };
        DpiChanged += (_, _) => MeasureChrome();
        Shown += (_, _) => MeasureChrome();
        _connect.Click += async (_, _) => await ConnectAsync();
        _profilePicker.SelectedIndexChanged += (_, _) => ApplySelectedProfile();
        _addProfile.Click += (_, _) => AddServerProfile();
        _addPassword.Click += (_, _) => AddPasswordServerProfile();
        _editProfile.Click += (_, _) => EditServerProfile();
        _removeProfile.Click += (_, _) => RemoveServerProfile();
        _detailsProfile.Click += (_, _) => {
            if (SelectedProfile is { } profile)
                LabViewerProfileDialogs.ShowIdentity(this, profile);
        };
        _refreshProfile.Click += (_, _) => ReloadProfiles();
        _disconnect.Click += (_, _) => { _manualDisconnect = true; Disconnect(); };
        _reconnect.Click += async (_, _) => await ReconnectFromUiAsync();
        _connectionOptionsButton.Click += async (_, _) => await ConfigureConnectionOptionsAsync();
        _connectionInfo.Click += (_, _) => ShowConnectionInfo();
        _refreshScreen.Click += async (_, _) => await RequestScreenRefreshAsync();
        _fullScreenButton.Click += (_, _) => SetFullScreen(!_fullScreen);
        _displayMode.SelectedIndexChanged += (_, _) => ApplyDisplayScale();
        _pauseDisplay.Click += async (_, _) => await ToggleDisplayPauseAsync();
        _snapshot.Click += (_, _) => SaveSnapshot(); // Save a local copy of the current frame.
        _sendTaskManager.Click += async (_, _) => await SendTaskManagerShortcutAsync();
        _sendFile.Click += async (_, _) => await SendSelectedFileAsync();
        _receiveFile.Click += async (_, _) => await RequestFileAsync();
        _transferFiles.Click += (_, _) => OpenTransferFiles();
        _picture.MouseDown += async (_, e) => {
            _picture.Focus();
            await SendPointerAsync(e.Location, force: true);
        };
        _picture.MouseMove += async (_, e) => await SendPointerAsync(e.Location);
        _picture.MouseUp += async (_, e) => await SendPointerAsync(e.Location, force: true);
        _picture.MouseWheel += async (_, e) => {
            if (CanControl && e.Delta != 0)
                await SendAsync(LabMessage.Wheel, LabWire.Wheel((short)Math.Clamp(e.Delta, -1200, 1200)));
        };
        KeyDown += async (_, e) => {
            if (_fullScreen && e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true; SetFullScreen(false); return;
            }
            await OnRemoteKey(e, pressed: true);
        };
        KeyUp += async (_, e) => await OnRemoteKey(e, pressed: false);
        Activated += async (_,_)=>{if(_clipboardSync is { } sync) await sync.PumpAsync();};
        Deactivate += async (_, _) => await ReleaseHeldKeysAsync();
        _picture.LostFocus += async (_, _) => await ReleaseHeldKeysAsync();
        FormClosing += (_, _) => { _manualDisconnect = true; Disconnect(); };
        FormClosed += (_, _) => _ = _viewerAudit.DisposeAsync();
        _reconnectTimer.Tick += async (_, _) => {
            _reconnectTimer.Stop();
            if (_connected || _connecting || _manualDisconnect) return;
#if TJRA_STANDALONE_PREVIEW
            if (_retryId is { } id)
            {
                _retryId = null;
                if (_options.AutoReconnectId && id.ExpectedPin is { Length:64 })
                    await ConnectByIdAsync(explicitRequest: id);
                return;
            }
#endif
            if (_retryProfile is { } profile && _options.AutoReconnect)
                await ConnectAsync(resolvedProfile: profile, autoRetry: true);
        };
        ReloadProfiles(launch?.ProfileId);
        if (launch is { Connect: true })
        {
            Shown += async (_, _) => await ConnectAsync();
        }
#if TJRA_STANDALONE_PREVIEW
        _status.Text = SelectedProfile is null
            ? "Connect (ID or IP)... or add a certificate server."
            : "Ready. Select a saved server or enter a Server ID / IP.";
#else
        _status.Text = SelectedProfile is null ? "No server paired. Click Add server." : "Ready. Select a saved server to connect.";
#endif
    }

    private async Task ReconnectFromUiAsync()
    {
        if(_connecting)return;
        if(HasProtectedRecovery)
        {
            await ReconnectAfterProtectedDesktopAsync();
            return;
        }
        var profile=_activeProfile?.Copy();
#if TJRA_STANDALONE_PREVIEW
        bool byId=_idSession && _lastIdRequest is not null;
#endif
        _manualDisconnect=true;
        Disconnect();
        _manualDisconnect=false;
#if TJRA_STANDALONE_PREVIEW
        if(byId) await ConnectByIdAsync(reuseLast:true);
        else
#endif
        await ConnectAsync(resolvedProfile:profile);
    }

    private async Task ReconnectAfterProtectedDesktopAsync()
    {
        var former=_protectedRetryProfile?.Copy();
#if TJRA_STANDALONE_PREVIEW
        var request=_protectedRetryId;
#endif
        _manualDisconnect=true;
        Disconnect();
        _manualDisconnect=false;
        try
        {
#if TJRA_STANDALONE_PREVIEW
            if(request is not null)
            {
                // A fresh lookup and authenticated connection, no previous
                // session grant or saved password may be resumed here.
                await ConnectByIdAsync(explicitRequest:request,useSavedPassword:false);
            }
            else
#endif
            if(former is not null)
            {
                var current=_profileStore.Load().Profiles.SingleOrDefault(former.MatchesRecoveryTarget);
                if(current is null)
                {
                    ShowStatus("Previous Server profile changed or was removed. Choose and verify a Server again.");
                    return;
                }
                await ConnectAsync(resolvedProfile:current,useSavedPassword:false);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            ShowStatus("Reconnect unavailable: "+ex.GetType().Name+". Choose and verify a Server again.");
            return;
        }
        // A local prompt may still be open. Keep only the same public target
        // for another deliberate attempt, never schedule a reconnect loop.
        if(!IsDisposed && !Disposing && !_connected && !_connecting && !_manualDisconnect)
        {
            _protectedRetryProfile=former;
#if TJRA_STANDALONE_PREVIEW
            _protectedRetryId=request;
#endif
            UpdateProfileControls();
        }
    }

    private Action? _measureChrome;
    private void MeasureChromeRequest()=>_measureChrome?.Invoke();

    // Every everyday action remains reachable when the toolbar is hidden.
    private MenuStrip InstallViewerMenu(FlowLayoutPanel toolbar)
    {
        var menu = new MenuStrip { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var session = new ToolStripMenuItem("&Connection");
        session.DropDownItems.Add("Connection &info...", null, (_, _) => ShowConnectionInfo());
#if TJRA_STANDALONE_PREVIEW
        session.DropDownItems.Add("Connect (&ID or IP)...", null, async (_, _) => await ConnectUnifiedAsync());
        session.DropDownItems.Add("ID connection check / advanced...", null, async (_, _) => await ConnectByIdAsync());
        session.DropDownItems.Add("Check updates...",null,(_,_)=>{if(!_connected&&!_connecting)TJ.RemoteAccess.Updates.DesktopUpdateDialog.Show(this,TJ.RemoteAccess.Updates.DesktopUpdateKind.Product);});
        session.DropDownItems.Add("Copy connection diagnostics", null, (_, _) =>
            LabIdDialogs.CopyText(this, "TJ.RemoteAccess Viewer v" + LabWire.RunningVersion +
                " diagnostics (review before sharing)" + Environment.NewLine + _status.Text +
                Environment.NewLine + (_health?.Describe() ?? "") + Environment.NewLine +
                (_health?.DescribeDisplay() ?? "") + Environment.NewLine +
                _lastSessionDiagnostics + Environment.NewLine + _idDiagnostics));
#endif
        session.DropDownItems.Add("&Refresh screen", null, async (_, _) => await RequestScreenRefreshAsync());
        session.DropDownItems.Add("&New connection...", null, (_, _) => {
            _manualDisconnect = true; Disconnect();
#if TJRA_STANDALONE_PREVIEW
            _quickConnect.Focus();
#else
            _showProfiles=true;UpdateProfileControls();_profilePicker.Focus();
#endif
        });
        session.DropDownItems.Add("Connect saved TLS profile",null,async (_,_)=>{if(_connect.Enabled)await ConnectAsync();});
        session.DropDownItems.Add("Disconnect / cancel",null,(_,_)=>{if(_disconnect.Enabled){_manualDisconnect=true;Disconnect();}});
        session.DropDownItems.Add("Reconnect",null,async (_,_)=>{if(_reconnect.Enabled)await ReconnectFromUiAsync();});
        session.DropDownItems.Add("Connection options...",null,async (_,_)=>await ConfigureConnectionOptionsAsync());
        var profiles=new ToolStripMenuItem("Saved TLS profiles");
        profiles.DropDownItems.Add("Show profile controls",null,(_,_)=>{_showProfiles=true;toolbar.Visible=true;UpdateProfileControls();});
        profiles.DropDownItems.Add("Add certificate server...",null,(_,_)=>{if(_addProfile.Enabled)AddServerProfile();});
        profiles.DropDownItems.Add("Add password server...",null,(_,_)=>{if(_addPassword.Enabled)AddPasswordServerProfile();});
        profiles.DropDownItems.Add("Edit...",null,(_,_)=>{if(_editProfile.Enabled)EditServerProfile();});
        profiles.DropDownItems.Add("Remove...",null,(_,_)=>{if(_removeProfile.Enabled)RemoveServerProfile();});
        profiles.DropDownItems.Add("Identity...",null,(_,_)=>{if(_detailsProfile.Enabled&&SelectedProfile is { } p)LabViewerProfileDialogs.ShowIdentity(this,p);});
        profiles.DropDownItems.Add("Refresh",null,(_,_)=>{if(_refreshProfile.Enabled)ReloadProfiles();});
        session.DropDownItems.Add(profiles);
        session.DropDownOpening+=(_,_)=>{
            bool busy=_connecting||_connected||_tcp is not null;
            profiles.Enabled=!busy;
        };
        var view = new ToolStripMenuItem("&View");
        var toolbarItem = new ToolStripMenuItem("Show &toolbar") {
            Checked = true, CheckOnClick = true, ShortcutKeys = Keys.F8
        };
        toolbarItem.CheckedChanged += (_, _) => toolbar.Visible = toolbarItem.Checked;
        toolbar.VisibleChanged+=(_,_)=>{if(Visible && toolbarItem.Checked!=toolbar.Visible)toolbarItem.Checked=toolbar.Visible;};
        view.DropDownItems.Add(toolbarItem);
        view.DropDownItems.Add("&Fit to window", null, (_, _) => _displayMode.SelectedIndex = 0);
        view.DropDownItems.Add("&Actual size (100%)", null, (_, _) => _displayMode.SelectedIndex = 7);
#if TJRA_STANDALONE_PREVIEW
        view.DropDownItems.Add("Use Balanced display (recommended)",null,async (_,_)=>
            await ApplyConnectionOptionsAsync(_options with { DisplayQuality=LabDisplayMode.Balanced,JpegQuality=85,FramesPerSecond=15 }));
#endif
        view.DropDownItems.Add("&Full screen", null, (_, _) => SetFullScreen(!_fullScreen));
        view.DropDownItems.Add("&Pause / Resume", null, async (_, _) => { if(_connected)await ToggleDisplayPauseAsync(); });
        view.DropDownItems.Add("Save snapshot...",null,(_,_)=>{if(_connected)SaveSnapshot();});
        view.DropDownItems.Add("Connection details",null,(_,_)=>{_showDetails=!_showDetails;_detailsButton.Text=_showDetails?"Hide details":"Connection details";MeasureChromeRequest();});
        var keyMenu = new ToolStripMenuItem("Send &keys");
        keyMenu.DropDownItems.Add("Ctrl+Esc (Start)", null, async (_, _) =>
            await SendShortcutAsync((ushort)Keys.ControlKey, (ushort)Keys.Escape));
        keyMenu.DropDownItems.Add("Alt+Tab", null, async (_, _) =>
            await SendShortcutAsync((ushort)Keys.Menu, (ushort)Keys.Tab));
        keyMenu.DropDownItems.Add("Ctrl+Shift+Esc (Task Manager)", null, async (_, _) =>
            await SendTaskManagerShortcutAsync());
        _ctrlToggle = new ToolStripMenuItem("Hold Ctrl");
        _altToggle = new ToolStripMenuItem("Hold Alt");
        _ctrlToggle.Click += async (_, _) => await ToggleModifierAsync((ushort)Keys.ControlKey);
        _altToggle.Click += async (_, _) => await ToggleModifierAsync((ushort)Keys.Menu);
        keyMenu.DropDownItems.Add(_ctrlToggle);
        keyMenu.DropDownItems.Add(_altToggle);
        var clipboardMenu = new ToolStripMenuItem("&Clipboard");
#if TJRA_STANDALONE_PREVIEW
        _autoClipboardMenu=new ToolStripMenuItem("Automatic text sync (this session)");
        _autoClipboardMenu.Click+=async (_,_)=>await ToggleClipboardSyncAsync();
        clipboardMenu.DropDownItems.Add(_autoClipboardMenu);
        clipboardMenu.DropDownOpening+=(_,_)=>{
            _autoClipboardMenu.Enabled=_clipboardSync?.Enabled==true ||
                (CanControl && _tls is { } live && LabWire.HasClipboardSync(live.NegotiatedApplicationProtocol) &&
                 _clipboardSync?.IsBusy!=true);
        };
#endif
        clipboardMenu.DropDownItems.Add("Send local &text to Server...", null,
            async (_, _) => await SendLocalClipboardAsync());
        clipboardMenu.DropDownItems.Add("Request Server text &clipboard...", null,
            async (_, _) => await RequestRemoteClipboardAsync());
        var filesMenu = new ToolStripMenuItem("&Files");
        filesMenu.DropDownItems.Add("Transfer Files...", null, (_, _) => OpenTransferFiles());
        filesMenu.DropDownItems.Add("Quick send one file...", null,
            async (_, _) => await SendSelectedFileAsync());
        filesMenu.DropDownItems.Add("Quick receive Server-selected file...", null,
            async (_, _) => await RequestFileAsync());
        menu.Items.Add(session);
        menu.Items.Add(view);
        menu.Items.Add(keyMenu);
        menu.Items.Add(clipboardMenu);
        menu.Items.Add(filesMenu);
        MainMenuStrip = menu;
        return menu;
    }

    private void OpenTransferFiles()
    {
        if (!CanControl)
        { ShowStatus("Connect as Controller to open Transfer Files."); return; }
        if (_transferFilesWindow is { IsDisposed: false } existing)
        { existing.BringToFront(); existing.Activate(); return; }
        var window = new LabTransferFilesForm(
            (action, relative, name, offset, stop) =>
                _remoteFileClient.ExecuteAsync(action, relative, name, stop, offset),
            async (localFile, remoteFolder, stop) =>
            {
                if (!CanControl || _stop?.IsCancellationRequested != false)
                    throw new IOException("Remote session no longer permits file transfer.");
                if (!await _transfers.UploadAsync(localFile, stop, remoteFolder))
                    throw new InvalidOperationException("Server did not approve or verify the upload.");
            },
            async (remoteFile, localFolder, stop) =>
            {
                if (!CanControl || _stop?.IsCancellationRequested != false)
                    throw new IOException("Remote session no longer permits file transfer.");
                _managerDownloadFolder = localFolder;
                _managerExpectedFile = remoteFile.Split('/')[^1];
                try
                {
                    if (!await _transfers.DownloadAsync(stop, remoteFile))
                        throw new InvalidOperationException("Server did not approve or verify the download.");
                }
                finally
                { _managerDownloadFolder = null; _managerExpectedFile = null; }
            },
            () => CanControl,
            () => { _manualDisconnect = true; Disconnect(); },
            pause => _transfers.SetPausedAsync(pause));
        _transferFilesWindow = window;
        window.FormClosed += (_, _) => {
            if (ReferenceEquals(_transferFilesWindow, window)) _transferFilesWindow = null;
        };
        window.Show(this);
    }

    private bool CanControl => _connected && !_displayPaused && !_options.ViewOnly && _role == LabRole.Controller;

    private async Task RequestScreenRefreshAsync()
    {
        if (!_connected || _displayPaused)
        {
            ShowStatus(_displayPaused ? "Resume display before refreshing." : "Connect before refreshing remote screen.");
            return;
        }
        await SendAsync(LabMessage.RefreshFrame, ReadOnlyMemory<byte>.Empty);
        ShowStatus("Requested full remote screen refresh over authenticated TLS.");
    }

    private async Task ToggleClipboardSyncAsync()
    {
        if(_clipboardSync is { Enabled:true } active) { await active.ToggleAsync();return; }
        if(!CanControl || _tls is not { } live || _stop is null ||
            !LabWire.HasClipboardSync(live.NegotiatedApplicationProtocol))
        { ShowStatus("Automatic clipboard requires compatible Server and Viewer with Controller permission.");return; }
        lock(_clipboardGuard)
        {
            if(_clipboardWriteId.HasValue || _clipboardReadId.HasValue)
            {ShowStatus("Finish the manual clipboard operation first.");return;}
        }
        if(_clipboardSync is null)
            Volatile.Write(ref _clipboardSync,new LabViewerClipboardSync(this,live,_outgoingMutex,_stop.Token,
                ()=>CanControl && ReferenceEquals(_tls,live),ShowStatus,
                enabled=>{if(_autoClipboardMenu is not null)_autoClipboardMenu.Checked=enabled;}));
        await _clipboardSync!.ToggleAsync();
    }

    private async Task SendLocalClipboardAsync()
    {
        if(_clipboardSync?.IsActiveOrPending==true)
        {ShowStatus("Automatic clipboard is enabled or pending. Turn it off to use manual transfer.");return;}
        if (!CanControl || _stop is null)
        { ShowStatus("Controller permission required for clipboard transfer."); return; }
        Guid id = Guid.NewGuid();
        lock (_clipboardGuard)
        {
            if (_clipboardWriteId.HasValue || _clipboardReadId.HasValue)
            { ShowStatus("A clipboard request is already in progress."); return; }
            _clipboardWriteId = id;
        }
        try
        {
            if (!Clipboard.ContainsText(TextDataFormat.UnicodeText))
                throw new InvalidDataException("Local clipboard has no text.");
            string text = Clipboard.GetText(TextDataFormat.UnicodeText);
            byte[] payload = LabClipboardWire.Text(id, text);
            await SendTransferAsync(LabMessage.ClipboardSet, payload);
            ShowStatus("Waiting for Server user's clipboard write approval...");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
            InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or
            System.Runtime.InteropServices.ExternalException)
        {
            lock (_clipboardGuard) if (_clipboardWriteId == id) _clipboardWriteId = null;
            ShowStatus("Unable to send clipboard text: " + ex.Message);
        }
    }

    private async Task RequestRemoteClipboardAsync()
    {
        if(_clipboardSync?.IsActiveOrPending==true)
        {ShowStatus("Automatic clipboard is enabled or pending. Turn it off to use manual transfer.");return;}
        if (!CanControl) { ShowStatus("Controller permission required for clipboard transfer."); return; }
        Guid id = Guid.NewGuid();
        lock (_clipboardGuard)
        {
            if (_clipboardWriteId.HasValue || _clipboardReadId.HasValue)
            { ShowStatus("A clipboard request is already in progress."); return; }
            _clipboardReadId = id;
        }
        try
        {
            await SendTransferAsync(LabMessage.ClipboardGet, LabClipboardWire.Request(id));
            ShowStatus("Waiting for Server user's permission to share text clipboard...");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
            InvalidOperationException or OperationCanceledException)
        {
            lock (_clipboardGuard) if (_clipboardReadId == id) _clipboardReadId = null;
            ShowStatus("Unable to request remote clipboard: " + ex.Message);
        }
    }

    private async Task HandleClipboardResponseAsync(LabPacket packet, CancellationToken token)
    {
        if (packet.Type == LabMessage.ClipboardDecision)
        {
            var decision = LabClipboardWire.ParseDecision(packet.Payload);
            bool isWrite;
            lock (_clipboardGuard)
            {
                isWrite = _clipboardWriteId == decision.Id;
                if (isWrite) _clipboardWriteId = null;
                else if (_clipboardReadId == decision.Id && !decision.Approved) _clipboardReadId = null;
                else throw new InvalidDataException("Unsolicited clipboard decision.");
            }
            ShowStatus(isWrite ? (decision.Approved ? "Server clipboard text updated by approval." :
                "Server denied clipboard write.") : "Server denied clipboard sharing.");
            return;
        }
        if (packet.Type != LabMessage.ClipboardText)
            throw new InvalidDataException("Unexpected clipboard response.");
        var response = LabClipboardWire.ParseText(packet.Payload);
        lock (_clipboardGuard)
            if (_clipboardReadId != response.Id)
                throw new InvalidDataException("Unrequested remote clipboard text.");
        bool applied = false;
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke(new Action(() => {
                try
                {
                    if (!CanControl || IsDisposed) { signal.TrySetResult(false); return; }
                    bool accepted = MessageBox.Show(this,
                        "The Server user approved sharing text (" + response.Text.Length +
                        " characters). Replace THIS PC's clipboard? It may contain secrets.",
                        "TJ.RemoteAccess - Receive clipboard text", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    if (accepted && CanControl) Clipboard.SetText(response.Text, TextDataFormat.UnicodeText);
                    signal.TrySetResult(accepted && CanControl);
                }
                catch (Exception ex) when (ex is InvalidOperationException or
                    System.Runtime.InteropServices.ExternalException)
                { signal.TrySetResult(false); }
            }));
            applied = await signal.Task.WaitAsync(TimeSpan.FromMinutes(2), token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or
            TimeoutException or OperationCanceledException)
        { applied = false; }
        finally
        {
            lock (_clipboardGuard) if (_clipboardReadId == response.Id) _clipboardReadId = null;
        }
        ShowStatus(applied ? "Remote clipboard text copied after local approval." :
            "Remote clipboard was not pasted.");
    }

    private void ShowConnectionInfo()
    {
        var profile = _activeProfile;
        if (!_connected || _tls is null || profile is null)
        {
            MessageBox.Show(this, _lastSessionDiagnostics.Length == 0 ? "Not connected." : _lastSessionDiagnostics, "Connection information");
            return;
        }
        string details = string.Join(Environment.NewLine,
            "Endpoint: " + profile.Host + ":" + profile.Port,
            "Connection route: " + _connectionRoute + " (no relay)",
            "Profile: " + profile.Name,
            "Access: " + profile.AuthMode + " / " + _role,
            "TLS: " + _tls.SslProtocol,
            "Server SHA-256 pin: " + profile.ServerSha256,
            "Desktop at connect: " + _desktopWidth + " x " + _desktopHeight,
            "Received image: " + (_picture.Image is { } frame ? frame.Width + " x " + frame.Height : "not available"),
            "Received encoding: " + _receivedCodec,
            "Requested display preset: " + _options.DisplayQuality,
            "Frames presented: " + _frameCount,
            _health?.DescribeDisplay() ?? "Display metrics unavailable",
            "Session started (UTC): " + _connectedAt.ToString("u"),
            "Preferred JPEG quality: " + _options.JpegQuality,
            "Preferred FPS: " + _options.FramesPerSecond,
            "Health: " + (_health?.Describe() ?? "not available"),
            "Secure desktop / UAC: Not supported");
        MessageBox.Show(this, details, "TJ.RemoteAccess - Connection information",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task SendShortcutAsync(params ushort[] shortcut)
    {
        if (!CanControl) { ShowStatus("Controller permission required to send keys."); return; }
        ushort[] keys = shortcut.Where(key => !_heldKeys.Contains(key)).ToArray();
        try
        {
            foreach (ushort key in keys)
                await SendAsync(LabMessage.Key, LabWire.Key(key, true));
        }
        finally
        {
            for (int i = keys.Length - 1; i >= 0; i--)
                await SendAsync(LabMessage.Key, LabWire.Key(keys[i], false));
        }
    }

    private async Task ToggleModifierAsync(ushort key)
    {
        if (!CanControl) { ShowStatus("Controller permission required to hold keys."); return; }
        bool pressed = _heldKeys.Add(key);
        if (!pressed) _heldKeys.Remove(key);
        await SendAsync(LabMessage.Key, LabWire.Key(key, pressed));
        UpdateModifierMenus();
    }

    private void UpdateModifierMenus()
    {
        if (_ctrlToggle is not null)
        {
            _ctrlToggle.Checked = _heldKeys.Contains((ushort)Keys.ControlKey);
            _ctrlToggle.Enabled = CanControl;
        }
        if (_altToggle is not null)
        {
            _altToggle.Checked = _heldKeys.Contains((ushort)Keys.Menu);
            _altToggle.Enabled = CanControl;
        }
    }

    private async Task ConfigureConnectionOptionsAsync()
    {
        var next = LabViewerConnectionOptionsDialog.Prompt(this, _options);
        if (next is null) return;
        await ApplyConnectionOptionsAsync(next);
    }

    private async Task ApplyConnectionOptionsAsync(LabViewerConnectionOptions next)
    {
        var previous = _options;
        try { next.Save(); _options = next; _picture.FastScaling=next.DisplayQuality==LabDisplayMode.Performance; _picture.Invalidate(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or OverflowException)
        { ShowStatus("Unable to save Connection Options: " + ex.Message); return; }
        if (_connected && next.FullScreen != previous.FullScreen)
            SetFullScreen(next.FullScreen);
        if (_connected && _role == LabRole.Controller && !next.ViewOnly && next.Capture != previous.Capture &&
            _tls is { } live)
        {
            var capture = next.CapturePacket(live.NegotiatedApplicationProtocol);
            await SendAsync(capture.Type,capture.Payload);
        }
        UpdateProfileControls();
        ShowStatus(_connected && next.ViewOnly != previous.ViewOnly
            ? "View-only preference changed. Reconnect to negotiate the Server role."
            : "Connection Options saved.");
    }

    private void SetFullScreen(bool enabled)
    {
        if (_fullScreen == enabled) return;
        _fullScreen = enabled;
        if (enabled)
        {
            _previousWindowState=WindowState;
            _previousBounds=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            WindowState = FormWindowState.Normal;
            if(_previousBounds.Width>0 && _previousBounds.Height>0)Bounds=_previousBounds;
            if(_previousWindowState==FormWindowState.Maximized)WindowState=FormWindowState.Maximized;
        }
        _fullScreenButton.Text = enabled ? "Exit full screen (Esc)" : "Full screen";
    }

    private void ApplyDisplayScale()
    {
        if (_displayMode.SelectedIndex <= 0)
        {
            _canvasHost.AutoScroll = false;
            _picture.Dock = DockStyle.Fill;
            _picture.SizeMode = PictureBoxSizeMode.Zoom;
            return;
        }
        string text = (string)_displayMode.SelectedItem!;
        double scale = int.Parse(text.TrimEnd('%'), System.Globalization.CultureInfo.InvariantCulture) / 100.0;
        bool changeMode = _picture.Dock != DockStyle.None;
        _picture.Dock = DockStyle.None;
        if (changeMode) _picture.Location = Point.Empty;
        _picture.SizeMode = PictureBoxSizeMode.StretchImage;
        _canvasHost.AutoScroll = true;
        if (_picture.Image is { } image)
        {
            var size = new Size(Math.Max(1,(int)Math.Round(image.Width*scale)),
                                Math.Max(1,(int)Math.Round(image.Height*scale)));
            if (_picture.Size != size) _picture.Size = size;
        }
    }

    private async Task ToggleDisplayPauseAsync()
    {
        if (!_displayPaused) await ReleaseHeldKeysAsync();
        _displayPaused = !_displayPaused;
        _pauseDisplay.Text = _displayPaused ? "Resume display" : "Pause display";
        UpdateProfileControls();
        _status.Text = _displayPaused ? "Display paused locally; session stays active." : "Display resumed.";
        if (!_displayPaused && _connected)
            await RequestScreenRefreshAsync();
    }

    private async Task SendSelectedFileAsync()
    {
        if (!CanControl || _stop is null) return;
        using var pick = new OpenFileDialog {
            Title = "Select files (up to 32; each <=4 GiB; Server approves each)",
            Filter = "All files (*.*)|*.*", CheckFileExists = true, Multiselect = true
        };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        if (pick.FileNames.Length > 32) { ShowStatus("Select at most 32 files per batch."); return; }
        try
        {
            foreach (string file in pick.FileNames)
            {
                if (!CanControl || _stop.Token.IsCancellationRequested) break;
                // Every file is a separate, user-approved TLS transfer.
                await _transfers.UploadAsync(file, _stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
            UnauthorizedAccessException or OperationCanceledException or TimeoutException or
            InvalidOperationException or System.Security.Cryptography.CryptographicException)
        { ShowStatus("Send file failed: " + ex.Message); }
    }

    private async Task RequestFileAsync()
    {
        if (!CanControl || _stop is null) return;
        try { await _transfers.DownloadAsync(_stop.Token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
            UnauthorizedAccessException or OperationCanceledException or TimeoutException or
            InvalidOperationException)
        { ShowStatus("Receive file failed: " + ex.Message); }
    }

    private async Task<string?> SelectDownloadDestinationAsync(LabFileOffer offer, CancellationToken stop)
    {
        if (IsDisposed || !IsHandleCreated) return null;
        var completion = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || !CanControl) { completion.TrySetResult(null); return; }
                if (_managerDownloadFolder is { } selectedFolder)
                {
                    try
                    {
                        string safeName = LabFileTransfer.SafeFileName(offer.FileName);
                        if (!string.Equals(safeName, _managerExpectedFile,
                                StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Server offered an unexpected filename.");
                        if (!Directory.Exists(selectedFolder) ||
                            (File.GetAttributes(selectedFolder) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("Local destination is missing or redirected.");
                        string destination = Path.Combine(selectedFolder, safeName);
                        if (File.Exists(destination) || Directory.Exists(destination))
                            throw new IOException("Local file already exists; no overwrite permitted.");
                        completion.TrySetResult(destination);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or
                        UnauthorizedAccessException)
                    {
                        ShowStatus("Download destination denied: " + ex.Message);
                        completion.TrySetResult(null);
                    }
                    return;
                }
                using var save = new SaveFileDialog {
                    Title = "Save file offered by Server (4 GiB maximum)",
                    FileName = offer.FileName, Filter = "All files (*.*)|*.*",
                    AddExtension = false, OverwritePrompt = true
                };
                completion.TrySetResult(save.ShowDialog(this) == DialogResult.OK
                    ? save.FileName : null);
            }));
            return await completion.Task.WaitAsync(TimeSpan.FromMinutes(2), stop);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or
            OperationCanceledException or TimeoutException)
        { return null; }
    }

    private void SaveSnapshot()
    {
        if (_picture.Image is null) { _status.Text = "No image to save."; return; }
        using var dialog = new SaveFileDialog {
            Filter = "PNG image (*.png)|*.png", DefaultExt = "png",
            AddExtension = true, FileName = "TJ.RemoteAccess-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { _picture.Image.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        { MessageBox.Show(this, ex.Message, "Unable to save image", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private async Task SendTaskManagerShortcutAsync()
    {
        if (!CanControl) { _status.Text = "Control permission required to send remote keys."; return; }
        ushort[] keys = { (ushort)Keys.ControlKey, (ushort)Keys.ShiftKey, (ushort)Keys.Escape };
        try
        {
            foreach (ushort key in keys) await SendAsync(LabMessage.Key, LabWire.Key(key, true));
        }
        finally
        {
            for (int i = keys.Length - 1; i >= 0; i--)
                await SendAsync(LabMessage.Key, LabWire.Key(keys[i], false));
        }
    }

private LabViewerProfile? SelectedProfile =>
        _profilePicker.SelectedItem as LabViewerProfile;

    private void ReloadProfiles(string? preferredId = null)
    {
        if (_connected || _tcp is not null) return;
        try
        {
            var catalog = _profileStore.Load();
            string selected = preferredId ?? catalog.SelectedProfileId;
            _loadingProfiles = true;
            _profilePicker.BeginUpdate();
            try
            {
                _profilePicker.Items.Clear();
                foreach (var profile in catalog.Profiles)
                    _profilePicker.Items.Add(profile);
                var index = catalog.Profiles.FindIndex(p => p.Id == selected);
                _profilePicker.SelectedIndex = index >= 0 ? index :
                    (catalog.Profiles.Count == 0 ? -1 : 0);
            }
            finally
            {
                _profilePicker.EndUpdate();
                _loadingProfiles = false;
            }
            ApplySelectedProfile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                  or InvalidDataException or InvalidOperationException)
        {
            _loadingProfiles = true;
            _profilePicker.Items.Clear();
            _loadingProfiles = false;
            _host.Clear();
            _port.Value = LabCertificates.DefaultPort;
            _status.Text = "Unable to load server profiles: " + ex.Message;
            _connect.Enabled = false;
        }
        UpdateProfileControls();
    }

    private void ApplySelectedProfile()
    {
        if (_loadingProfiles || _connected || _tcp is not null) return;
        if (SelectedProfile is not { } profile)
        {
            _host.Clear();
            _port.Value = LabCertificates.DefaultPort;
            _status.Text = "No server paired. Click Add server.";
            UpdateProfileControls();
            return;
        }
        _host.Text = profile.Host;
        _port.Value = profile.Port;
        try
        {
            _profileStore.Select(profile.Id);
            _status.Text = $"Ready: {profile.Name} | TLS identity {profile.ServerSha256[..12]}...";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                  or InvalidDataException or KeyNotFoundException)
        {
            _status.Text = "Unable to select server: " + ex.Message;
        }
        UpdateProfileControls();
    }

    private void UpdateProfileControls()
    {
        bool busy = _connecting || _connected || _tcp is not null;
        _connectActions.Visible=!_connected && !_connecting;
        _profileActions.Visible=!busy && _showProfiles;
        _profilesButton.Text=_showProfiles?"Hide TLS profiles":"Saved TLS profiles...";
        // Cancellation remains visible throughout every connection phase.
        _sessionActions.Visible=true;
        _disconnect.Visible=busy || _reconnectTimer.Enabled;
        _reconnect.Visible=_connected || (!busy && (HasProtectedRecovery || _idSession || SelectedProfile is not null));
        _reconnect.Text=HasProtectedRecovery?"Reconnect after local approval":"Reconnect";
        _transferFiles.Visible=_connected;
        _connectionInfo.Visible=_connected || _lastSessionDiagnostics.Length>0;
        _fullScreenButton.Visible=_connected;
        _displayMode.Visible=_connected;
        _pauseDisplay.Visible=_connected;
        _refreshScreen.Visible=_connected;
        _detailsButton.Visible=_connected;
        _sessionIdentity.Text=_connected ? "Server: "+(_activeProfile?.Name??"") : "";
        _sessionRole.Text=_connected ? (_displayPaused?"Display paused":CanControl?"Controller":"View only") : "";
        _sessionRoute.Text=_connected?_connectionRoute+(_picture.Image is { } frame ? " | "+frame.Width+" x "+frame.Height+" "+_receivedCodec : " | Waiting for frame"):"";
        if(!_connected)
        {
            _linkHealth.Text=_connecting?"Connecting...":_reconnectTimer.Enabled?"Reconnect scheduled":HasProtectedRecovery?"Protected desktop / reconnect required":"Disconnected";
            _linkHealth.ForeColor=_connecting||_reconnectTimer.Enabled||HasProtectedRecovery?DesktopUi.Warning:DesktopUi.Muted;
        }
        _sessionSummary.Visible=busy||_reconnectTimer.Enabled||_lastSessionDiagnostics.Length>0;
        _profilePicker.Enabled = !busy;
        _addProfile.Enabled = !busy;
        _addPassword.Enabled = !busy;
#if TJRA_STANDALONE_PREVIEW
        _quickConnect.Enabled = !busy;
        if (_recentView is not null) { _recentView.Visible = !_connected; _recentView.Enabled = !busy; }
#endif
        _editProfile.Enabled = !busy && SelectedProfile is not null;
        _removeProfile.Enabled = !busy && SelectedProfile is not null;
        _detailsProfile.Enabled = !busy && SelectedProfile is not null;
        _refreshProfile.Enabled = !busy;
        _host.Enabled = !busy && SelectedProfile is not null;
        _port.Enabled = !busy && SelectedProfile is not null;
        _connect.Enabled = !busy && SelectedProfile is not null;
        _disconnect.Enabled = busy || _reconnectTimer.Enabled;
        _disconnect.Text = !busy && _reconnectTimer.Enabled ? "Cancel reconnect" :
            _connecting && !_connected ? "Cancel connection" : "Disconnect";
#if TJRA_STANDALONE_PREVIEW
        _reconnect.Enabled = !_connecting && (HasProtectedRecovery || (_idSession ?
            _lastIdRequest is not null : SelectedProfile is not null));
#else
        _reconnect.Enabled = !_connecting && (HasProtectedRecovery || SelectedProfile is not null);
#endif
        _transferFiles.Enabled = CanControl;
        _sendFile.Enabled = CanControl;
        _receiveFile.Enabled = CanControl;
        _connectionInfo.Enabled = _connected || _lastSessionDiagnostics.Length > 0;
        _refreshScreen.Enabled = _connected && !_displayPaused;
        _pauseDisplay.Enabled = _connected;
        _snapshot.Enabled = _connected && _picture.Image is not null;
        _sendTaskManager.Enabled = CanControl;
        UpdateModifierMenus();
        MeasureChromeRequest();
    }

    private void AddServerProfile()
    {
        if (_connected || _tcp is not null) return;
        var profile = LabViewerProfileDialogs.Import(this, _profileStore);
        if (profile is not null)
            ReloadProfiles(profile.Id);
    }

    private void AddPasswordServerProfile()
    {
        if (_connecting || _connected || _tcp is not null) return;
        var profile = LabViewerPasswordDialogs.Add(this, _profileStore);
        if (profile is not null)
            ReloadProfiles(profile.Id);
    }

    private void EditServerProfile()
    {
        if (_connected || _tcp is not null || SelectedProfile is not { } selected)
            return;
        var updated = LabViewerProfileDialogs.Edit(this, _profileStore, selected);
        if (updated is not null)
            ReloadProfiles(updated.Id);
    }

    private void RemoveServerProfile()
    {
        if (_connected || _tcp is not null || SelectedProfile is not { } selected)
            return;
        if (MessageBox.Show(this,
                $"Remove '{selected.Name}' from this Viewer?\n" +
                "The Windows client certificate and legacy configuration will be preserved.",
                "Remove saved server", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try
        {
            _profileStore.Remove(selected.Id);
            ReloadProfiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                  or KeyNotFoundException or InvalidDataException)
        {
            MessageBox.Show(this, ex.Message, "Unable to remove server",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
#if TJRA_STANDALONE_PREVIEW
    private async Task ConnectUnifiedAsync()
    {
        if (_connecting || _connected || _tcp is not null || _externalTransport is not null) return;
        try
        {
            var choice = LabViewerQuickPasswordDialog.Prompt(this,
                SelectedProfile is { } p ? p.Host : "");
            if (choice is null) return;
            if (choice.Password is { } password)
                await ConnectAsync(password);
            else
            {
                var request = LabIdDialogs.PromptViewer(this, SelectedProfile?.ServerSha256,
                    SelectedProfile?.AuthMode == "Certificate", choice.Id ?? "", choice.Hint, choice.Advanced);
                if (request is not null)
                {
                    // Recall the exact identity and last verified private target for
                    // this ID; never carry a prior Server's IP into another ID.
                    var saved = _recentStore.Load().Where(e => e.IsId && e.Directory == request.Directory &&
                        (e.ServerId == request.Id || e.ShortId == request.Id)).ToArray();
                    if (saved.Length > 1)
                        throw new InvalidDataException("Ambiguous saved Server ID; select the exact saved server or use its full ID.");
                    if (saved.Length == 1)
                        request = request with { ShortId = saved[0].ShortId, ExpectedPin = saved[0].Pin,
                            LanHint = string.IsNullOrWhiteSpace(request.LanHint) ? saved[0].LanHint : request.LanHint,
                            SavedHint = string.IsNullOrWhiteSpace(request.LanHint) };
                    await ConnectByIdAsync(explicitRequest: request);
                }
            }
        }
        catch (Exception ex) { ShowConnectionFailure("Connection", "Settings", ex); }
    }

    private async Task ConnectRecentAsync(LabRecentServer entry, bool useSavedPassword)
    {
        if (_connecting || _connected || _tcp is not null || _externalTransport is not null) return;
        try
        {
            if (entry.IsId)
                await ConnectByIdAsync(explicitRequest: new LabIdDialogs.ConnectRequest(
                    entry.Directory, entry.ServerId, entry.Password, entry.TryLan, entry.P2p,
                    entry.Stun, entry.Interactive, LanHint: entry.LanHint, ExpectedPin: entry.Pin, ProfileId: entry.ProfileId, SavedHint: true, ShortId: entry.ShortId), useSavedPassword: useSavedPassword);
            else
            {
                var profile = _profileStore.Load().Profiles.SingleOrDefault(p => p.Id == entry.ProfileId &&
                    string.Equals(p.ServerSha256, entry.Pin, StringComparison.OrdinalIgnoreCase));
                if (profile is null) throw new AuthenticationException("Saved profile was removed or identity changed. Pair again.");
                ReloadProfiles(profile.Id);
                await ConnectAsync(resolvedProfile: profile, useSavedPassword: useSavedPassword);
            }
        }
        catch (Exception ex) { ShowConnectionFailure("Recent server", "Saved identity", ex); }
    }

    private bool CanSaveRecentPassword(LabRecentServer entry)
    {
        if (entry.IsId && (entry.Interactive || entry.Password)) return true;
        try
        {
            return _profileStore.Load().Profiles.Any(p => p.Id == entry.ProfileId &&
                p.AuthMode == "Password" && string.Equals(p.ServerSha256,entry.Pin,StringComparison.OrdinalIgnoreCase));
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        { return false; }
    }

    private LabRecentServer RecentEntry(LabViewerProfile profile)
    {
        var request = _idSession ? _lastIdRequest : null;
        bool byId = request is not null && !string.IsNullOrWhiteSpace(request.Directory);
        return new LabRecentServer(profile.ServerSha256,
            byId ? "" : profile.Name, DateTimeOffset.UtcNow, _connectionRoute,
            byId && (request!.Interactive || request.Password) ? "" : profile.Id,
            byId ? request!.Directory : "", byId ? request!.Stun : "",
            byId && request!.Password, byId && request!.Interactive,
            byId && request!.TryLan, byId && request!.P2p,
            byId && (_connectionRoute == "ID / LAN / direct TLS" || _connectionRoute == "ID / Routed LAN / direct TLS") ? profile.Host : "", ShortId: byId ? request!.ShortId : "");
    }

    private LabSavedPassword? ReadSavedPassword(LabRecentServer target)
    {
        try { return _recentStore.LoadPassword(target); }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Text.Json.JsonException or ArgumentException or System.Security.Cryptography.CryptographicException or FormatException)
        { _status.Text="Saved password unavailable. Enter the password manually."; return null; }
    }

    private void ForgetRejectedPassword(LabSavedPassword rejected)
    {
        try { _recentStore.ForgetRejectedPassword(rejected); }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Text.Json.JsonException or ArgumentException)
        { _status.Text="Saved password rejected. Remove or change it in Recent servers."; }
    }

    private void RememberSuccessfulServer(LabViewerProfile profile, string? passwordToRemember)
    {
        try
        {
            var entry=RecentEntry(profile);
            _recentStore.RecordSuccessful(entry);
            if(passwordToRemember is not null && CanSaveRecentPassword(entry))
                _recentStore.SavePassword(entry,passwordToRemember);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Text.Json.JsonException or ArgumentException or System.Security.Cryptography.CryptographicException)
        { _status.AppendText(Environment.NewLine + "Recent server or optional saved password could not be saved."); }
    }

    private async Task ConnectByIdAsync(bool reuseLast = false, LabIdDialogs.ConnectRequest? explicitRequest = null,
        bool useSavedPassword = true)
    {
        if (_connecting || _connected || _tcp is not null) return;
        ClearProtectedRecovery();
        _reconnectTimer.Stop();
        _retryId = null; _retryProfile = null;
        LabIdDialogs.ConnectRequest? request = null;
        LabIdEndpoint? endpoint = null;
        Stream? p2p = null;
        X509Certificate2? interactiveIdentity = null;
        LabViewerProfile? selected = null;
        string? password = null;
        bool usingSavedPassword=false;
        string route = "ID / LAN / direct TLS";
        string phase = "Connection settings";
        _manualDisconnect = false;
        _connecting = true;
        _idDiagnostics = "";
        var traces = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Trace(string value) { if (traces.Count < 128) traces.Enqueue(value); }
        using var lookup = new CancellationTokenSource();
        _idLookup = lookup;
        try
        {
            request = explicitRequest ?? (reuseLast ? _lastIdRequest :
                LabIdDialogs.PromptViewer(this, SelectedProfile?.ServerSha256,
                    SelectedProfile?.AuthMode == "Certificate"));
            if (request is null || lookup.IsCancellationRequested) return;
            _lastIdRequest = request;
            _idSession = true;
            _status.Text = "Preparing Server ID connection...";
            UpdateProfileControls();
            string? expectedPin = request.ExpectedPin;
            // Keep the existing first-use trust decision separate from alias resolution.
            // The alias pin constrains lookup but does not count as prior user approval.
            string? aliasPin = null;
            lookup.CancelAfter(TimeSpan.FromSeconds(15));
            if (LabShortId.LooksLike(request.Id))
            {
                phase = "Short Server ID";
                _status.Text = "Resolving 10-digit Server ID via HTTPS Directory...";
                if (string.IsNullOrWhiteSpace(request.Directory))
                    throw new IOException("A new short ID requires its HTTPS Directory. Use the full ID for offline LAN.");
                using var resolver = new LabIdDirectoryClient(request.Directory);
                var binding = await resolver.LookupShortIdAsync(request.Id, expectedPin, lookup.Token) ??
                    throw new IOException("Short ID is offline, not registered, or requires a newer Directory.");
                aliasPin = binding.Pin;
                request = request with { Id = binding.CanonicalId, ShortId = binding.ShortId };
                // Do not replace the retry target before the first-use trust decision.
                // A rejected or failed attempt must resolve and confirm the alias again.
            }
            Trace("Route selection: LAN=" + request.TryLan + ", external P2P=" + request.P2p + ", interactive=" + request.Interactive);
            if (!request.Password && !request.Interactive)
            {
                selected = request.ProfileId is { Length: > 0 } ?
                    _profileStore.Load().Profiles.SingleOrDefault(p => p.Id == request.ProfileId) : SelectedProfile;
                if (selected is null || LabIdDirectory.IdFromPin(selected.ServerSha256) != request.Id ||
                    (expectedPin is not null && !string.Equals(selected.ServerSha256, expectedPin, StringComparison.OrdinalIgnoreCase)))
                    throw new AuthenticationException(
                        "Select a saved paired Server identity matching this ID, or choose password TLS.");
                expectedPin = selected.ServerSha256;
                if (aliasPin is not null && !string.Equals(aliasPin, expectedPin, StringComparison.OrdinalIgnoreCase))
                    throw new AuthenticationException("Short ID does not match the saved paired certificate.");
            }
            lookup.CancelAfter(TimeSpan.FromSeconds(15));
            if (request.TryLan && !request.Interactive)
            {
                phase = "LAN discovery";
                _status.Text = "Searching local LAN for signed Server ID...";
                try
                {
                    endpoint = (await LabLanDiscovery.FindRouteAsync(request.Id, expectedPin ?? aliasPin,
                        request.Password || selected?.AuthMode == "Password", lookup.Token,
                        lanHint: request.LanHint, trace: Trace, savedHint: request.SavedHint))?.Endpoint;
                }
                catch (Exception ex) when (ex is System.Net.Sockets.SocketException or
                    System.Net.NetworkInformation.NetworkInformationException)
                { Trace("LAN discovery unavailable: " + ex.GetType().Name + ": " + ex.Message); endpoint = null; }
            }
            if (endpoint is null)
            {
                if (string.IsNullOrEmpty(request.Directory))
                    throw new IOException("Server ID not found on the local IPv4 LAN. Check its discovery setting and firewall.");
                route = "ID / Directory / direct TLS";
                phase = "HTTPS Directory lookup";
                _status.Text = "Resolving signed Server ID via HTTPS directory (up to 15 seconds)...";
                using var directory = new LabIdDirectoryClient(request.Directory);
                endpoint = await directory.ResolveAsync(request.Id, expectedPin ?? aliasPin, lookup.Token);
            }
            lookup.Token.ThrowIfCancellationRequested();
            phase = "Server capability and identity";
            lookup.CancelAfter(Timeout.InfiniteTimeSpan);
            // Existing saved entries acquire an alias opportunistically, without
            // changing their pin, password scope or route on an old Directory.
            if (request.ShortId.Length == 0 && request.Directory.Length > 0)
            {
                using var aliasDeadline = CancellationTokenSource.CreateLinkedTokenSource(lookup.Token);
                aliasDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    using var resolver = new LabIdDirectoryClient(request.Directory);
                    var binding = await resolver.LookupShortIdAsync(endpoint.Id, endpoint.Pin, aliasDeadline.Token);
                    if (binding is not null) request = request with { ShortId = binding.ShortId };
                }
                catch (Exception ex) when (!lookup.IsCancellationRequested &&
                    (ex is HttpRequestException or IOException or InvalidDataException or System.Security.Cryptography.CryptographicException or
                     OperationCanceledException or System.Text.Json.JsonException or ArgumentException))
                { Trace("Optional short ID unavailable: " + ex.GetType().Name); }
            }
            lookup.Token.ThrowIfCancellationRequested();
            if (request.Interactive)
            {
                if (aliasPin is not null && expectedPin is null)
                {
                    // A decimal alias is not a self-certifying fingerprint.
                    // Confirm the independently supplied full pin once before
                    // negotiating a new interactive connection or sending passwords.
                    var verified = MessageBox.Show(this,
                        "First connection using short ID " + LabShortId.Display(request.ShortId) +
                        ".\n\nVerify this SHA-256 fingerprint against ID connection settings > Advanced > Copy SHA-256 on the remote PC:\n\n" +
                        endpoint.Pin + "\n\nDirectory: " + request.Directory +
                        "\n\nDo not continue unless the identity matches. Trust this Server?",
                        "Verify new short Server ID", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    if (!verified) throw new AuthenticationException("Short ID identity not approved. No password sent.");
                }
                if (route != "ID / Directory / direct TLS")
                    throw new AuthenticationException("Interactive ID access requires a verified Directory identity.");
                interactiveIdentity = LabP2pConnect.CreateViewerIdentity(interactive: true);
                if (request.TryLan)
                {
                    phase = "Signed local LAN discovery";
                    _status.Text = "Checking the local subnet for this exact Server identity...";
                    LabLanDiscovery.Route? local = null;
                    try
                    {
                        var hint = LabLanDiscovery.ParseHint(request.LanHint);
                        bool hintOnSubnet = hint is null || LabLanDiscovery.GetSubnets().Any(s => s.Contains(hint));
                        if (hintOnSubnet || request.SavedHint)
                            local = await LabLanDiscovery.FindRouteAsync(request.Id, endpoint.Pin, false,
                                lookup.Token, LabP2pWire.Pin(interactiveIdentity), request.LanHint, Trace, request.SavedHint);
                        else Trace("Exact private hint is on another subnet; skipping broadcast and trying authorized routed TCP.");
                    }
                    catch (Exception ex) when (ex is SocketException or System.Net.NetworkInformation.NetworkInformationException)
                    { Trace("LAN discovery unavailable: " + ex.GetType().Name + ": " + ex.Message); }
                    if (local is not null)
                    {
                        phase = "LAN direct TCP connection";
                        _status.Text = "Verified same-subnet Server found; connecting directly...";
                        try
                        {
                            Trace("LAN TCP connecting " + local.LocalAddress + " -> " + local.Endpoint.Address + ":" + local.Endpoint.Port);
                            p2p = await LabLanDiscovery.ConnectRouteAsync(local, lookup.Token);
                            endpoint = local.Endpoint;
                            route = "ID / LAN / direct TLS";
                            Trace("LAN TCP connected; pinned TLS and approval still required.");
                        }
                        catch (Exception ex) when (!lookup.IsCancellationRequested &&
                            (ex is SocketException or OperationCanceledException or IOException))
                        { Trace("LAN TCP failed: " + ex.GetType().Name + ": " + ex.Message); }
                    }
                }
                if (p2p is null && request.TryLan)
                {
                    phase = "Routed private LAN";
                    var target = LabLanDiscovery.RoutedTarget(request.LanHint, endpoint);
                    if (target is not null && !LabLanDiscovery.GetSubnets().Any(s => s.Contains(target)))
                    {
                        _status.Text = "Trying exact authorized private IPv4 over TCP...";
                        var routed = await LabLanDiscovery.ConnectRoutedAsync(endpoint, target,
                            LabP2pWire.Pin(interactiveIdentity), lookup.Token, Trace);
                        if (routed is { } direct)
                        {
                            p2p = direct.Stream;
                            endpoint = direct.Endpoint;
                            route = "ID / Routed LAN / direct TLS";
                        }
                    }
                    else Trace("Routed LAN skipped: no exact cross-subnet private IPv4 hint or signed advertised address.");
                }
                if (p2p is null && !request.P2p)
                    throw new IOException("LAN-only connection failed. No external P2P attempted. See LAN discovery/TCP diagnostics.");
                if (p2p is null && (!endpoint.ExternalP2p || !endpoint.Interactive))
                    throw new AuthenticationException("No authorized LAN route and this Server does not support external approval/password P2P.");
                selected = new LabViewerProfile {
                    Id = Guid.NewGuid().ToString("N"), Name = "ID " + LabShortId.DisplayTarget(request.ShortId.Length > 0 ? request.ShortId : request.Id),
                    Host = endpoint.Address, Port = endpoint.Port, AuthMode = "Certificate",
                    ClientCertificateThumbprint = "", ServerSha256 = endpoint.Pin
                };
            }
            else if (request.Password)
            {
                if (endpoint.PasswordPort == 0)
                    throw new AuthenticationException("Server has not enabled the separate IP password TLS mode.");
                if (string.IsNullOrEmpty(request.Directory))
                {
                    // Legacy LAN-only discovery, still use the existing
                    // separately confirmed quick-password trust path.
                    password = LabViewerPasswordDialogs.PromptPassword(this);
                    if (password is null || lookup.IsCancellationRequested) return;
                }
                else
                {
                    if (!string.Equals(expectedPin,endpoint.Pin,StringComparison.OrdinalIgnoreCase) &&
                        !LabViewerQuickPasswordDialog.ConfirmFirstUse(this,endpoint.Address,endpoint.PasswordPort,endpoint.Pin))
                        throw new AuthenticationException("Server identity not approved. Password was NOT sent.");
                    selected=new LabViewerProfile {
                        Id=Guid.NewGuid().ToString("N"),Name="ID "+LabShortId.DisplayTarget(request.ShortId.Length > 0 ? request.ShortId : request.Id),
                        Host=endpoint.Address,Port=endpoint.PasswordPort,AuthMode="Password",
                        ClientCertificateThumbprint="",ServerSha256=endpoint.Pin
                    };
                }
            }
            else
            {
                selected = selected!.Copy();
                selected.Host = endpoint.Address;
                selected.Port = selected.AuthMode == "Password" ? endpoint.PasswordPort : endpoint.Port;
                if (selected.Port == 0)
                    throw new AuthenticationException("Server has not enabled the selected authentication method.");
            }
            // Older password-TLS listeners allow only ten seconds after TLS.
            // Collect any manual input BEFORE negotiating the carrier, but
            // never transmit it until the pinned inner TLS handshake succeeds.
            if (!request.Interactive && selected?.AuthMode == "Password")
            {
                if (useSavedPassword)
                {
                    var saved=ReadSavedPassword(RecentEntry(selected));
                    password=saved?.Password;
                    usingSavedPassword=saved is not null;
                }
                password ??= LabViewerPasswordDialogs.PromptPassword(this);
                if(password is null || lookup.IsCancellationRequested) return;
            }
            if (p2p is null && request.P2p && route == "ID / Directory / direct TLS")
            {
                if (!endpoint.ExternalP2p)
                    throw new IOException("This Server has not enabled external P2P, or its P2P engine is missing.");
                bool passwordMode = request.Password || selected?.AuthMode == "Password";
                // Password transmission remains gated by pinned inner TLS.
                using var signing = request.Interactive ? null : passwordMode ? LabP2pConnect.CreateViewerIdentity() :
                    LabCertificates.LoadPrivateCertificate(selected!.ClientCertificateThumbprint);
                Trace(request.TryLan ? "LAN route unavailable; switching to external direct P2P." : "LAN skipped; using external direct P2P.");
                route = "ID / External P2P / direct TLS";
                phase = "Direct P2P / STUN / ICE";
                _status.Text = request.Interactive ?
                    "Negotiating encrypted direct P2P (up to 75 seconds). Approval/password appears AFTER a direct connection is ready. Cancel connection to stop." :
                    "Negotiating direct external P2P; approve the request on the Server (no relay)...";
                IProgress<string> progress = new Progress<string>(stage => {
                    if (!IsDisposed && ReferenceEquals(_idLookup, lookup) && !lookup.IsCancellationRequested)
                        _status.Text = "Direct P2P: " + stage;
                });
                p2p = await LabP2pConnect.ConnectAsync(request.Directory, request.Stun,
                    request.Id, endpoint.Pin, interactiveIdentity ?? signing!, passwordMode, lookup.Token,
                    interactive: request.Interactive, progress: progress.Report);
            }
        }
        catch (Exception ex)
        {
            _idDiagnostics = string.Join(Environment.NewLine, traces);
            p2p?.Dispose();
            interactiveIdentity?.Dispose();
            if (!IsDisposed && !Disposing)
            {
                if (_manualDisconnect) _status.Text = "ID connection canceled.";
                else ShowConnectionFailure("ID connection", phase, ex);
            }
            return;
        }
        finally
        {
            _idDiagnostics = string.Join(Environment.NewLine, traces);
            _idLookup = null;
            _connecting = false;
            if (!IsDisposed) UpdateProfileControls();
        }
        try
        {
            if (IsDisposed || lookup.IsCancellationRequested || request is null || endpoint is null)
            { p2p?.Dispose(); return; }
            _lastIdRequest = request with { ExpectedPin = endpoint.Pin,
                ProfileId = request.Interactive || request.Password ? null : selected?.Id,
                LanHint = route is "ID / LAN / direct TLS" or "ID / Routed LAN / direct TLS" ? endpoint.Address : request.LanHint,
                SavedHint = true };
            if (request.Password && string.IsNullOrEmpty(request.Directory))
                await ConnectAsync(new LabQuickPasswordRequest(endpoint.Address,
                    endpoint.PasswordPort, password!), directoryPin: endpoint.Pin, idRoute: route,
                    externalTransport: p2p, useSavedPassword: false);
            else
                await ConnectAsync(resolvedProfile: selected, directoryPin: endpoint.Pin, idRoute: route,
                    externalTransport: p2p, suppliedPassword: password, interactiveIdentity: interactiveIdentity,
                    useSavedPassword: useSavedPassword, suppliedSavedPassword: usingSavedPassword);
        }
        finally { interactiveIdentity?.Dispose(); }
    }
#endif

    private async Task ConnectAsync(LabQuickPasswordRequest? quick = null,
        LabViewerProfile? resolvedProfile = null, string? directoryPin = null,
        string? idRoute = null, Stream? externalTransport = null, string? suppliedPassword = null,
        X509Certificate2? interactiveIdentity = null, bool autoRetry = false, bool useSavedPassword = true,
        bool suppliedSavedPassword = false)
    {
        if (_connecting || _connected || _tcp is not null || _externalTransport is not null)
        { externalTransport?.Dispose(); return; }
        ClearProtectedRecovery();
        _reconnectTimer.Stop();
#if TJRA_STANDALONE_PREVIEW
        _retryId = null;
#endif
        if (!autoRetry) { _retryProfile = null; _reconnectAttempts = 0; }
        // A stale writer from a retired connection cannot take this new gate.
        _outgoingMutex = new SemaphoreSlim(1,1);
        _externalTransport = externalTransport;
        _idSession = directoryPin is not null;
        _connectionRoute = _idSession ? idRoute ?? "ID / direct TLS" : "IP / direct TLS";
        _connecting = true;
        _manualDisconnect = false;
        string phase = "Connection settings";
        bool savedLoginAttempted=suppliedSavedPassword;
#if TJRA_STANDALONE_PREVIEW
        string? passwordToRemember=null;
#endif
        try
        {
            UpdateProfileControls();
            LabViewerProfile profile;
            string? loginPassword;
            bool firstUse = false;
            if (interactiveIdentity is not null)
            {
                if (externalTransport is null || directoryPin is null || resolvedProfile is null)
                    throw new AuthenticationException("Interactive identity requires a verified direct ID transport.");
                profile = resolvedProfile;
                loginPassword = null;
            }
            else if (quick is not null)
            {
                if (!LabWire.ValidPassword(quick.Password))
                    throw new InvalidDataException("Enter a valid Server password (6..128 printable characters).");
                // P2P already confirmed the full directory pin with the local operator.
                // Never persist or reuse a NAT endpoint as a direct-IP password profile.
                var existing = externalTransport is null ?
                    _profileStore.FindPasswordEndpoint(quick.Host, quick.Port) : null;
                firstUse = existing is null && externalTransport is null;
                if (existing is not null && directoryPin is not null &&
                    !string.Equals(existing.ServerSha256, directoryPin, StringComparison.OrdinalIgnoreCase))
                    throw new AuthenticationException("ID endpoint conflicts with the saved Server identity.");
                profile = existing ?? new LabViewerProfile {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = ("Password " + quick.Host)[..Math.Min(80, 9 + quick.Host.Length)],
                    Host = quick.Host, Port = quick.Port,
                    AuthMode = "Password", ClientCertificateThumbprint = "",
                    ServerSha256 = externalTransport is null ? "" :
                        directoryPin ?? throw new AuthenticationException("Missing P2P identity pin.")
                };
                loginPassword = quick.Password;
            }
            else
            {
                var selected = resolvedProfile ?? SelectedProfile ?? throw new InvalidOperationException(
                    "Select or pair a saved server before connecting.");
                // A resolved endpoint is transient. Never rewrite the user's original IP profile.
                if (resolvedProfile is not null) profile = resolvedProfile;
                else
                {
                    var host = _host.Text.Trim();
                    var port = (int)_port.Value;
                    profile = (host != selected.Host || port != selected.Port)
                        ? _profileStore.Edit(selected.Id, selected.Name, host, port)
                        : selected;
                }
                loginPassword = profile.AuthMode == "Password" ? suppliedPassword : null;
                if (profile.AuthMode == "Password" && loginPassword is null)
                {
#if TJRA_STANDALONE_PREVIEW
                    if(useSavedPassword)
                    {
                        var saved=ReadSavedPassword(RecentEntry(profile));
                        loginPassword=saved?.Password;
                        savedLoginAttempted=saved is not null;
                    }
#endif
                    loginPassword ??= LabViewerPasswordDialogs.PromptPassword(this);
                    if(loginPassword is null) { _manualDisconnect=true; return; }
                }
            }
            phase = "TLS authentication";
            _status.Text = $"Authenticating TLS: {profile.Name}...";
            bool passwordMode = profile.AuthMode == "Password";
            bool firstUseApproved = false;
            if (firstUse)
            {
#if TJRA_STANDALONE_PREVIEW
                // Phase 1: TLS fingerprint-only probe. No PasswordLogin or
                // Hello packet is sent; close this connection before the
                // operator compares SHA-256 on the actual Server computer.
                string presentedSha = await LabQuickPasswordTrust.ProbeServerIdentityAsync(
                    profile.Host, profile.Port, CancellationToken.None);
                if (directoryPin is not null &&
                    !string.Equals(presentedSha, directoryPin, StringComparison.OrdinalIgnoreCase))
                    throw new AuthenticationException("Resolved ID and TLS certificate disagree. Password was NOT sent.");
                _status.Text = "Verify Server identity before sending password.";
                firstUseApproved = LabViewerQuickPasswordDialog.ConfirmFirstUse(
                    this, profile.Host, profile.Port, presentedSha);
                if (!firstUseApproved)
                    throw new AuthenticationException(
                        "Server identity not approved. Password was NOT sent.");
                // Phase 2 MUST verify this exact pin again. A changed Server
                // certificate between probe/confirm and login is rejected.
                profile.ServerSha256 = presentedSha;
#else
                throw new AuthenticationException("First-use trust is not available in Lab.");
#endif
            }
            if (directoryPin is not null &&
                !string.Equals(profile.ServerSha256, directoryPin, StringComparison.OrdinalIgnoreCase))
                throw new AuthenticationException("ID endpoint did not match the trusted Server pin.");
            string? observedServerPin = null;
            using var ownedClientCert = passwordMode || interactiveIdentity is not null ? null :
                LabCertificates.LoadPrivateCertificate(profile.ClientCertificateThumbprint);
            var clientCert = interactiveIdentity ?? ownedClientCert;
            if (clientCert is not null &&
                !LabCertificates.ValidatePinned(clientCert, LabCertificates.Hash(clientCert),
                                                LabCertificates.ClientEku))
                throw new AuthenticationException("Viewer certificate has invalid EKU/expiry.");

            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            Stream transport;
            if (externalTransport is null)
            {
                phase = "Direct TCP connection";
                _tcp = new TcpClient();
                _tcp.NoDelay = true;
                await _tcp.ConnectAsync(profile.Host, profile.Port, token)
                          .AsTask().WaitAsync(TimeSpan.FromSeconds(12), token);
                transport = _tcp.GetStream();
            }
            else transport = externalTransport;
            _tls = new SslStream(transport, leaveInnerStreamOpen: false);
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = "localhost", // exact DER pin, not DNS-based PKI trust
                ClientCertificates = clientCert is null ? null : new X509CertificateCollection { clientCert },
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
#if TJRA_STANDALONE_PREVIEW
                ApplicationProtocols = LabWire.HealthProtocols(display: true, dualAdmission: interactiveIdentity is not null, clipboardSync:true),
#else
                ApplicationProtocols = LabWire.HealthProtocols(),
#endif
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (passwordMode)
                    {
                        // The real password TLS session always uses an EXACT
                        // Server pin. For first use, it was confirmed using a
                        // separate, closed, fingerprint-only TLS probe.
                        observedServerPin = LabQuickPasswordTrust.ExamineServer(
                            cert, profile.ServerSha256);
                        return observedServerPin is not null;
                    }
                    return LabCertificates.ValidatePinned(cert, profile.ServerSha256,
                                                          LabCertificates.ServerEku);
                }
            };
            phase = "TLS authentication";
            await _tls.AuthenticateAsClientAsync(options, token)
                      .WaitAsync(TimeSpan.FromSeconds(12), token);
#if TJRA_STANDALONE_PREVIEW
            if (interactiveIdentity is not null)
            {
                phase = "Server approval or password";
                passwordToRemember = await AwaitInteractiveAdmissionAsync(_tls, RecentEntry(profile), useSavedPassword, token);
            }
#endif
            if (passwordMode)
            {
                bool identityApproved = !firstUse || firstUseApproved;
                // Encrypted TLS handshake alone does NOT authenticate an
                // unknown Server. NEVER send a password before verification.
                if (!LabQuickPasswordTrust.MaySendPassword(
                    _tls.IsAuthenticated, _tls.IsEncrypted,
                    observedServerPin, identityApproved))
                    throw new AuthenticationException(
                        "Server identity was not verified. Password was NOT sent.");
                if(savedLoginAttempted) _status.Text="Authenticating with saved password...";
                token.ThrowIfCancellationRequested();
                byte[] secret = LabWire.PasswordLogin(loginPassword!);
                loginPassword = null;
                try {
                    await LabWire.WriteAsync(_tls, _outgoingMutex,
                                             LabMessage.PasswordLogin, secret, token);
                }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret); }
            }
            await LabWire.WriteAsync(_tls, _outgoingMutex,
                                     LabMessage.Hello,
                                     _options.ViewOnly ? new byte[] { LabWire.Version, 1 } :
                                     new byte[] { LabWire.Version }, token);
            phase = "Authenticated session start";
            var welcome = await LabWire.ReadAsync(_tls, token)
                                       .WaitAsync(TimeSpan.FromSeconds(8), token);
            LabWire.ThrowIfProtectedDesktopStatus(welcome, _tls.NegotiatedApplicationProtocol);
            if (welcome.Type != LabMessage.Welcome)
                throw new AuthenticationException("Server did not authorize this viewer.");
            var metadata = LabWire.ParseWelcome(welcome.Payload);
            if (firstUse)
            {
                // Successful welcome proves knowledge of the configured
                // Server password on this accepted TLS channel; pin the
                // exact Host:Port+SHA for future silent verification.
                profile = _profileStore.RememberQuickPasswordEndpoint(
                    profile.Name, profile.Host, profile.Port, observedServerPin!);
            }
            _desktopWidth = metadata.Width;
            _desktopHeight = metadata.Height;
            _role = metadata.Role;
            if (_role == LabRole.Controller)
            {
                var capture = _options.CapturePacket(_tls.NegotiatedApplicationProtocol);
                await LabWire.WriteAsync(_tls,_outgoingMutex,capture.Type,capture.Payload,token);
            }
            _activeProfile = profile;
            _connectedAt = DateTimeOffset.UtcNow;
            _health = new LabSessionHealth(LabWire.HasHeartbeat(_tls.NegotiatedApplicationProtocol));
            _connected = true;
            _retryProfile = null;
            _linkHealth.Text = "Connected / checking";
            _linkHealth.ForeColor = SystemColors.ControlText;
            _viewerAudit.TryRecord("Connected", "v" + LabWire.RunningVersion + " / " + _connectionRoute + " / " + _health.Describe());
            _manualDisconnect = false;
            _reconnectAttempts = 0;
            _reconnectTimer.Stop();
            if (_options.FullScreen) SetFullScreen(true);
            _status.Text = $"Connected to {profile.Name} ({_role}), desktop {_desktopWidth}x{_desktopHeight}. " +
                _connectionRoute + " (no relay). UAC requires local approval; reconnect after protected desktop.";
#if TJRA_STANDALONE_PREVIEW
            RememberSuccessfulServer(profile,passwordToRemember);
            passwordToRemember=null;
#endif
            // Both transport loops belong to this exact stream and writer.
            var activeStream = _tls;
            var activeHealth = _health;
            var activeWriter = _outgoingMutex;
            _ = Task.Run(() => ReadFramesAsync(activeStream, activeHealth, token), token);
            _ = Task.Run(() => KeepAliveAsync(activeStream, activeWriter, activeHealth, token), token);
        }
        catch (Exception ex)
        {
            Disconnect();
            if (!IsDisposed && !Disposing)
            {
                if (_manualDisconnect) _status.Text = "Connection canceled.";
                else if (ex is LabProtectedDesktopException)
                {
                    _linkHealth.Text = "Protected desktop";
                    _linkHealth.ForeColor = DesktopUi.Warning;
                    _status.Text = LabProtectedDesktopException.UserMessage;
                }
                else if (_idSession) ShowConnectionFailure("ID connection", phase, ex);
                else _status.Text = "Connection failed: " + ex.Message;
                if(savedLoginAttempted && !_manualDisconnect && ex is not LabProtectedDesktopException)
                    _status.AppendText(Environment.NewLine + "Saved password was tried. If it changed, use Recent servers > ... > Change saved password or Connect without saved password.");
            }
            if (autoRetry && !_idSession && _reconnectAttempts > 0 && _reconnectAttempts < 3 &&
                LabSessionHealth.IsTransportFailure(ex) && resolvedProfile is not null &&
                _options.MayAutoReconnect(resolvedProfile.AuthMode == "Certificate", _manualDisconnect))
            {
                _retryProfile = resolvedProfile.Copy();
                _reconnectAttempts++;
                _reconnectTimer.Start();
            }
        }
        finally {
            if (!_connected && _externalTransport is not null)
            {
                _externalTransport.Dispose();
                _externalTransport = null;
            }
            _connecting = false;
            UpdateProfileControls();
        }
    }

    private void ShowConnectionFailure(string title, string phase, Exception ex)
    {
        string detail = $"{title} failed [{phase}]: {ex.Message}";
        if (ex.InnerException is { } inner)
            detail += Environment.NewLine + inner.GetType().Name + ": " + inner.Message;
        _status.Text = detail;
#if TJRA_STANDALONE_PREVIEW
        if (title == "ID connection" && _idDiagnostics.Length > 0)
            detail += Environment.NewLine + Environment.NewLine + _idDiagnostics;
        _status.Text = detail;
#endif
        string popup = detail.Length > 1200 ? detail[..1200] + "\r\n...\r\nSee Connection > Copy connection diagnostics for full details." : detail;
        MessageBox.Show(this, popup, "TJ.RemoteAccess - connection failed",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

#if TJRA_STANDALONE_PREVIEW
    private async Task<string?> AwaitInteractiveAdmissionAsync(SslStream tls, LabRecentServer target,
        bool useSavedPassword, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(65));
        var ct = deadline.Token;
        await LabWire.WriteAsync(tls, _outgoingMutex, LabMessage.InteractiveStart,
            ReadOnlyMemory<byte>.Empty, ct);
        var challenge = await LabWire.ReadAsync(tls, ct, LabWire.MaxControlPacketBytes).WaitAsync(ct);
        bool dual=LabWire.HasDualAdmission(tls.NegotiatedApplicationProtocol);
        if (challenge.Type != LabMessage.InteractiveChallenge || challenge.Payload.Length != (dual?2:1) ||
            challenge.Payload[0] > 1 || (dual && challenge.Payload[1]>1))
            throw new AuthenticationException("Invalid interactive authentication challenge.");
        bool passwordAvailable = challenge.Payload[0] == 1;
        bool approvalAvailable = dual ? challenge.Payload[1]==1 : !passwordAvailable;
        string ApprovalStatus() => approvalAvailable ?
            "Approval request sent to Server. You can wait for local approval." :
            "This Server does not advertise simultaneous local approval.";

        async Task<byte> ReadResult()
        {
            var reply=await LabWire.ReadAsync(tls,ct,LabWire.MaxControlPacketBytes).WaitAsync(ct);
            if(reply.Type!=LabMessage.InteractiveResult || reply.Payload.Length!=1)
                throw new AuthenticationException("Invalid interactive authentication result.");
            return reply.Payload[0];
        }
        async Task SendPasswordAsync(byte[] secret)
        {
            try { await LabWire.WriteAsync(tls,_outgoingMutex,LabMessage.PasswordLogin,secret,ct); }
            catch { deadline.Cancel(); throw; }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret); }
        }

        string? automaticStatus=null;
        if (passwordAvailable && useSavedPassword)
        {
            // Caller has already completed TLS with the verified full Server
            // pin. Never load or send a saved secret to the Directory/STUN.
            var saved=ReadSavedPassword(target);
            if(saved is not null)
            {
                _status.Text="Authenticating with saved ID password...";
                await SendPasswordAsync(LabWire.PasswordLogin(saved.Password));
                byte result=await ReadResult();
                switch(result)
                {
                    case LabInteractiveAuth.Accept when !dual:
                    case LabInteractiveAuth.AcceptPassword when dual:
                    case LabInteractiveAuth.AcceptLocal when dual && approvalAvailable:
                        return null;
                    case LabInteractiveAuth.Retry:
                        ForgetRejectedPassword(saved);
                        automaticStatus="Saved password rejected. Enter the new password; the rejected saved value will not be retried.";
                        break;
                    case LabInteractiveAuth.PasswordUnavailable:
                        passwordAvailable=false;
                        automaticStatus="Password temporarily unavailable. Wait for approval if the Server allows it, or cancel.";
                        break;
                    case LabInteractiveAuth.Reject:
                        throw new AuthenticationException("Server rejected the saved-password request. Update the saved password or connect without it.");
                    default:
                        throw new AuthenticationException("Invalid interactive authentication state.");
                }
            }
        }

        using var dialog = new Form { Text = "Connect by Server ID - Authentication",
            Width = 680, Height = 420, MinimumSize=new Size(550,340),
            StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96,96), MinimizeBox = false, MaximizeBox = false };
        DesktopUi.FormStyle(dialog);DesktopUi.FitWorkArea(dialog);
        var content = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(15), AutoScroll = true };
        var status = new Label { AutoSize = true, MaximumSize = new Size(590, 0),
            Text = (automaticStatus ?? (passwordAvailable ?
                "Enter the Server ID password to connect without local interaction." :
                "Password access is unavailable.")) +
                "\nServer SHA-256: " + target.Pin };
        var approval = new Label { AutoSize=true, MaximumSize=new Size(590,0),
            Text=ApprovalStatus() };
        var input = new TextBox { Width = 420, UseSystemPasswordChar = true, MaxLength = 128,
            Visible = passwordAvailable };
        var remember = new CheckBox { Text="Remember entered password after successful connection (Windows user)",
            AutoSize=true,Checked=false,Visible=passwordAvailable };
        var note=new Label{AutoSize=true,MaximumSize=new Size(590,0),Visible=passwordAvailable,
            Text="Saved passwords can be used by anyone signed into this Windows account."};
        var submit = new Button { Text = "Connect with password", AutoSize = true, Visible = passwordAvailable };
        var cancel = new Button { Text = "Cancel", AutoSize = true };
        DesktopUi.Action(submit,true);DesktopUi.Action(cancel);
        DesktopUi.Wrap(status,content,55);DesktopUi.Wrap(note,content,55);DesktopUi.Wrap(approval,content,55);
        content.Controls.Add(approval);content.Controls.Add(status);content.Controls.Add(input);content.Controls.Add(remember);
        content.Controls.Add(note);content.Controls.Add(submit);content.Controls.Add(cancel);
        dialog.Controls.Add(content);
        dialog.AcceptButton = submit; dialog.CancelButton = cancel;
        bool completed = false, authorized = false;
        string? rememberCandidate=null;
        Task send = Task.CompletedTask;
        void Submit()
        {
            if (completed || !passwordAvailable || !submit.Enabled || ct.IsCancellationRequested) return;
            if (!LabWire.ValidPassword(input.Text))
            { status.Text = "Enter at least 6 printable characters (maximum 128)."; return; }
            rememberCandidate=remember.Checked?input.Text:null;
            byte[] secret = LabWire.PasswordLogin(input.Text);
            input.Clear(); submit.Enabled = false; input.Enabled = false; remember.Enabled=false;
            status.Text = "Authenticating...";
            send = SendPasswordAsync(secret);
        }
        submit.Click += (_, _) => Submit();
        cancel.Click += (_, _) => dialog.Close();
        dialog.FormClosed += (_, _) => {
            if (!completed) { _manualDisconnect = true; deadline.Cancel(); }
        };
        _status.Text = passwordAvailable && approvalAvailable ? "Waiting for password or Server approval..." : passwordAvailable ? "Waiting for ID password authentication..." : "Waiting for Server approval...";
        dialog.Show(this);
        try
        {
            while (true)
            {
                byte result=await ReadResult();
                switch (result)
                {
                    case LabInteractiveAuth.Accept when !dual:
                    case LabInteractiveAuth.AcceptPassword when dual:
                    case LabInteractiveAuth.AcceptLocal when dual && approvalAvailable:
                        completed = true;
                        dialog.Close();
                        await send.WaitAsync(ct);
                        authorized = true;
                        // A local approval may win while a password is in flight.
                        // Persist only the password the Server actually verified.
                        return dual && result==LabInteractiveAuth.AcceptLocal ? null : rememberCandidate;
                    case LabInteractiveAuth.Reject:
                        throw new AuthenticationException("Server rejected the request or password attempts were limited.");
                    case LabInteractiveAuth.Retry when passwordAvailable:
                        await send.WaitAsync(ct);
                        rememberCandidate=null;
                        status.Text = "Incorrect password. Enter the current Server password. " + ApprovalStatus();
                        input.Enabled = submit.Enabled = remember.Enabled = true;
                        input.Focus();
                        break;
                    case LabInteractiveAuth.PasswordUnavailable:
                        await send.WaitAsync(ct);
                        rememberCandidate=null;
                        passwordAvailable = false;
                        input.Enabled = submit.Enabled = remember.Enabled = false;
                        status.Text = "Password attempts limited. " + ApprovalStatus();
                        break;
                    default:
                        throw new AuthenticationException("Invalid interactive authentication state.");
                }
            }
        }
        finally
        {
            completed = true;
            rememberCandidate=null;
            if (!input.IsDisposed) input.Clear();
            if (!dialog.IsDisposed) dialog.Close();
            deadline.Cancel();
            if (!authorized) tls.Dispose();
            try { await send.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception) { _ = send.ContinueWith(t => { _ = t.Exception; },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default); }
        }
    }
#endif

    private async Task ReadFramesAsync(SslStream stream, LabSessionHealth health, CancellationToken token)
    {
        Exception? failure = null;
        var receiver = new LabDisplayWire.Receiver();
        Bitmap? tileBaseline = null;
        // One replaceable pending image per receive session. Unlike dropping
        // decoded frames, this also preserves the final static update.
        object renderGate = new();
        Bitmap? pendingBitmap = null;
        string pendingCodec = "";
        long pendingQueuedAt=0;
        bool renderPosted = false, retired = false;
        void QueueFrame(Bitmap bitmap, string codec)
        {
            lock (renderGate)
            {
                if (retired || IsDisposed) { bitmap.Dispose(); return; }
                if (pendingBitmap is not null) { pendingBitmap.Dispose(); health.DisplayCoalesced(); }
                pendingBitmap = bitmap;
                pendingCodec = codec;
                pendingQueuedAt=System.Diagnostics.Stopwatch.GetTimestamp();
                if (renderPosted) return;
                renderPosted = true;
            }
            try
            {
                BeginInvoke(new Action(() =>
                {
                    Bitmap? next;
                    string encoding;
                    long queuedAt;
                    lock (renderGate)
                    {
                        next=pendingBitmap; pendingBitmap=null;
                        encoding=pendingCodec; queuedAt=pendingQueuedAt; renderPosted=false;
                    }
                    if (next is null) return;
                    if (IsDisposed || !_connected || _displayPaused || !ReferenceEquals(_tls,stream))
                    { next.Dispose(); return; }
                    var oldImage=_picture.Image;
                    bool changed=oldImage is null || oldImage.Size!=next.Size || _receivedCodec!=encoding;
                    _picture.Image=next;
                    _receivedCodec=encoding;
                    if (changed)
                    {
                        // Refit against the received image, not the connect-time metadata.
                        ApplyDisplayScale();
                        _picture.Invalidate();
                        _sessionRoute.Text=_connectionRoute+" | "+next.Width+" x "+next.Height+" "+encoding;
                    }
                    oldImage?.Dispose();
                    _frameCount++;
                    health.DisplayPresented((long)(System.Diagnostics.Stopwatch.GetElapsedTime(queuedAt).TotalMilliseconds*1000));
                    if (changed || _frameCount%30==0)
                    {
                        _status.Text=$"Connected ({_role}) | {next.Width}x{next.Height} {encoding} | {_connectionRoute} | {health.State}";
                    }
                }));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                lock (renderGate)
                {
                    pendingBitmap?.Dispose(); pendingBitmap=null;
                    renderPosted=false;
                }
            }
        }
        try
        {
            while (!token.IsCancellationRequested)
            {
                var packet = await LabWire.ReadSessionAsync(stream, token);
                health.Received();
                LabWire.ThrowIfProtectedDesktopStatus(packet, stream.NegotiatedApplicationProtocol);
                if (packet.Type == LabMessage.KeepAlive)
                {
                    if (!health.AcceptEcho(packet.Payload))
                        throw new InvalidDataException("Unexpected heartbeat echo.");
                    continue;
                }
                // File packets share the authenticated TLS stream, not the JPEG decoder.
                if (LabViewerTransfers.IsFileMessage(packet.Type))
                {
                    await _transfers.HandleAsync(packet, token);
                    continue;
                }
                if(packet.Type==LabMessage.ClipboardSyncReply)
                {
                    var sync=Volatile.Read(ref _clipboardSync);
                    if(token.IsCancellationRequested) return;
                    if(!LabWire.HasClipboardSync(stream.NegotiatedApplicationProtocol) || sync is null || !sync.Owns(stream))
                        throw new InvalidDataException("Unsolicited automatic clipboard reply.");
                    sync.Accept(packet.Payload);
                    continue;
                }
                if (packet.Type is LabMessage.ClipboardDecision or LabMessage.ClipboardText)
                {
                    await HandleClipboardResponseAsync(packet, token);
                    continue;
                }
                if (packet.Type == LabMessage.FileManagerReply)
                {
                    _remoteFileClient.HandleReply(packet.Payload);
                    continue;
                }
                if (packet.Type == LabMessage.DisplayTiles)
                {
                    if (!LabWire.HasDisplay(stream.NegotiatedApplicationProtocol))
                        throw new InvalidDataException("Display tiles not negotiated.");
                    health.DisplayPacket(packet.Payload.Length);
                    var update = receiver.Accept(packet.Payload);
                    if (update is null) continue;
                    long decodeStarted=System.Diagnostics.Stopwatch.GetTimestamp();
                    Bitmap decoded = LabDisplayImages.Apply(tileBaseline,update);
                    tileBaseline?.Dispose(); tileBaseline=decoded;
                    // Paused displays still consume all deltas. Resume asks
                    // for a fresh keyframe even if the screen is static.
                    Bitmap? ready = _displayPaused ? null : (Bitmap)decoded.Clone();
                    health.DisplayDecoded((long)(System.Diagnostics.Stopwatch.GetElapsedTime(decodeStarted).TotalMilliseconds*1000));
                    if (ready is not null) QueueFrame(ready,"PNG lossless");
                    continue;
                }
                if (packet.Type != LabMessage.JpegFrame)
                    throw new InvalidDataException("Unexpected server packet.");
                receiver.Reset();
                tileBaseline?.Dispose(); tileBaseline=null;
                health.DisplayPacket(packet.Payload.Length);
                if (_displayPaused) continue;
                long jpegStarted=System.Diagnostics.Stopwatch.GetTimestamp();
                var size=LabDisplayWire.JpegSize(packet.Payload);
                using var memory = new MemoryStream(packet.Payload, writable: false);
                using var image = Image.FromStream(memory);
                if (image.Width!=size.Width || image.Height!=size.Height)
                    throw new InvalidDataException("Remote JPEG dimensions exceed lab limits.");
                var jpegBitmap=new Bitmap(image);
                health.DisplayDecoded((long)(System.Diagnostics.Stopwatch.GetElapsedTime(jpegStarted).TotalMilliseconds*1000));
                QueueFrame(jpegBitmap,"JPEG");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException
                                   or OperationCanceledException or ObjectDisposedException or SocketException
                                   or AuthenticationException or InvalidOperationException
                                   or ArgumentException or System.Runtime.InteropServices.ExternalException)
        { failure = ex; }
        finally
        {
            tileBaseline?.Dispose();
            lock (renderGate)
            {
                retired=true;
                pendingBitmap?.Dispose(); pendingBitmap=null;
            }
            if (!token.IsCancellationRequested)
                EndSession(stream, health, "receive", failure ?? new EndOfStreamException("Reader ended."), token);
        }
    }

    private async Task KeepAliveAsync(SslStream stream, SemaphoreSlim writer, LabSessionHealth health, CancellationToken token)
    {
        using var timer = new PeriodicTimer(LabWire.HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false) && health.Ended is null)
            {
                // One pending heartbeat per session. No UI timer and no queued bursts.
                ReportHealth(health,stream);
                ReadOnlyMemory<byte> ping = health.Negotiated ? health.Ping() : ReadOnlyMemory<byte>.Empty;
                await LabWire.WriteAsync(stream, writer, LabMessage.KeepAlive, ping, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or
            InvalidOperationException or SocketException or OperationCanceledException)
        { if (!token.IsCancellationRequested) EndSession(stream,health,"heartbeat write",ex,token); }
    }

    private void ReportHealth(LabSessionHealth health,SslStream stream)
    {
        if (IsDisposed || !health.TryQueueUi()) return;
        try
        {
            BeginInvoke(new Action(() => {
                try
                {
                    if (!IsDisposed && ReferenceEquals(_tls,stream) && ReferenceEquals(_health,health))
                    {
                        _linkHealth.Text = health.State + (health.RttMs >= 0 ? " / RTT " + health.RttMs + " ms" : "");
                        _linkHealth.ForeColor = health.State == "Delayed" ? DesktopUi.Warning :
                            health.State == "Checking" ? DesktopUi.Muted : DesktopUi.Good;
                    }
                }
                finally { health.UiDone(); }
            }));
        }
        catch (InvalidOperationException) { health.UiDone(); }
    }

    private void EndSession(SslStream stream,LabSessionHealth health,string stage,Exception failure,CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        // Prefer the explicit desktop notice to a secondary transport timeout.
        if (failure is not LabProtectedDesktopException)
            failure = LabWire.DeadlineFailure(stream) ?? failure;
        string reason = stage + ": " + failure.GetType().Name + " / " + failure.Message;
        if (!health.EndOnce(reason)) return;
        _viewerAudit.TryRecord("TransportEnded", reason + "; " + health.Describe());
        // Retire this exact transport even if the GUI thread is blocked.
        try { stream.Dispose(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        if (IsDisposed) return;
        try
        {
            BeginInvoke(new Action(() => {
                // An old reader/writer must never close a newly connected session.
                if (!ReferenceEquals(_tls,stream) || !ReferenceEquals(_health,health)) return;
                bool retry = ! _manualDisconnect && LabSessionHealth.IsTransportFailure(failure);
                var profile = _activeProfile?.Copy();
                bool directRetry = retry && !_idSession &&
                    _options.MayAutoReconnect(profile?.AuthMode == "Certificate", _manualDisconnect);
#if TJRA_STANDALONE_PREVIEW
                var id = retry && _idSession && _options.AutoReconnectId &&
                    _lastIdRequest is { ExpectedPin.Length:64 } request ? request : null;
#endif
#if TJRA_STANDALONE_PREVIEW
                var protectedId = _idSession && _lastIdRequest is { ExpectedPin.Length:64 } previous &&
                    profile is not null && string.Equals(previous.ExpectedPin,profile.ServerSha256,StringComparison.OrdinalIgnoreCase)
                    ? previous : null;
#endif
                bool wasId=_idSession;
                Disconnect();
                if (failure is LabProtectedDesktopException)
                {
                    if(!wasId && profile is not null && profile.ServerSha256.Length==64)
                        _protectedRetryProfile=profile;
#if TJRA_STANDALONE_PREVIEW
                    _protectedRetryId=protectedId;
#endif
                    UpdateProfileControls();
                    _linkHealth.Text = "Protected desktop";
                    _linkHealth.ForeColor = DesktopUi.Warning;
                    _status.Text = LabProtectedDesktopException.UserMessage +
                        (HasProtectedRecovery ? Environment.NewLine+"After local approval, use Reconnect after local approval to reauthenticate the same Server." : "");
                    return;
                }
#if TJRA_STANDALONE_PREVIEW
                if (id is not null)
                {
                    // One new attempt, with the same verified full pin and fresh
                    // authentication/approval. Never retain a grant or password.
                    _retryId = id;
                    _reconnectTimer.Start();
                    _status.AppendText("\r\nID reconnect scheduled; fresh authorization required.");
                    UpdateProfileControls();
                }
                else
#endif
                if (directRetry && profile is not null && _reconnectAttempts < 3)
                {
                    _retryProfile = profile;
                    _reconnectAttempts++;
                    _reconnectTimer.Start();
                    _status.AppendText("\r\nCertificate reconnect attempt " + _reconnectAttempts + "/3 scheduled.");
                    UpdateProfileControls();
                }
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void ShowStatus(string text)
    {
        if (IsDisposed) return;
        if (InvokeRequired) {
            try { BeginInvoke(new Action<string>(ShowStatus), text); }
            catch (InvalidOperationException) { }
            return;
        }
        _status.Text = text;
    }

    private async Task SendTransferAsync(LabMessage type, ReadOnlyMemory<byte> payload)
    {
        // Transfer commands must propagate socket failure to the caller;
        // best-effort pointer/keyboard SendAsync intentionally remains separate.
        var stream = _tls ?? throw new IOException("Transfer connection is closed.");
        var token = _stop?.Token ?? throw new IOException("Transfer session has ended.");
        if (!_connected || token.IsCancellationRequested)
            throw new IOException("Transfer connection is not active.");
        var writer = _outgoingMutex;
        var health = _health;
        try { await LabWire.WriteAsync(stream, writer, type, payload, token); }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            if (health is not null && !token.IsCancellationRequested) EndSession(stream,health,"transfer write",ex,token);
            throw;
        }
    }

    private async Task SendAsync(LabMessage type, ReadOnlyMemory<byte> payload, bool latestPointerMove=false)
    {
        var tls = _tls;
        var token = _stop?.Token ?? CancellationToken.None;
        if (!_connected || tls is null || token.IsCancellationRequested) return;
        var writer = _outgoingMutex;
        var health = _health;
        try
        {
            bool input=type is LabMessage.Pointer or LabMessage.Key or LabMessage.Wheel;
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            if(latestPointerMove && type==LabMessage.Pointer)
            {
                if(!await LabWire.TryWritePointerMoveAsync(tls,writer,payload,token))
                {
                    health?.PointerMoveSkipped();
                    return;
                }
            }
            else await LabWire.WriteAsync(tls,writer,type,payload,token);
            if(input && !token.IsCancellationRequested)
                health?.InputWritten((long)(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds*1000));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
                                   or ObjectDisposedException or InvalidOperationException)
        {
            if (health is not null && !token.IsCancellationRequested) EndSession(tls,health,"control write",ex,token);
        }
    }

    private async Task OnRemoteKey(KeyEventArgs e, bool pressed)
    {
        if (!CanControl || !_picture.Focused) return;
        ushort vk = (ushort)e.KeyCode;
        if (vk is < 1 or > 254) return;
        bool shouldSend = pressed ? _heldKeys.Add(vk) : _heldKeys.Remove(vk);
        if (!shouldSend) return;
        e.SuppressKeyPress = true;
        await SendAsync(LabMessage.Key, LabWire.Key(vk, pressed));
    }

    private async Task ReleaseHeldKeysAsync()
    {
        if (!CanControl) {
            _heldKeys.Clear();
            UpdateModifierMenus();
            return;
        }
        var oldKeys = _heldKeys.ToArray();
        _heldKeys.Clear();
        foreach (ushort key in oldKeys)
            await SendAsync(LabMessage.Key, LabWire.Key(key, pressed: false));
        await SendAsync(LabMessage.Pointer, LabWire.Pointer((ushort)_lastX,
                                                           (ushort)_lastY, 0));
        UpdateModifierMenus();
    }

    private async Task SendPointerAsync(Point location, bool force = false)
    {
        if (!CanControl || _picture.Image is null) return;
        long now = Environment.TickCount64;
        if (!force && now - _lastMoveAt < 16) return; // capped ~60 motion events/s
        _lastMoveAt = now;
        var rectangle = _picture.DisplayedImageBounds();
        float displayedWidth=rectangle.Width, displayedHeight=rectangle.Height;
        float left=rectangle.Left, top=rectangle.Top;
        if (displayedWidth <= 0 || displayedHeight <= 0) return;
        float x = (location.X - left) / displayedWidth;
        float y = (location.Y - top) / displayedHeight;
        // A button-up event may arrive outside the image during a drag.
        // Always release at the nearest edge instead of leaving it held.
        if (!force && Control.MouseButtons == MouseButtons.None &&
            (x is < 0 or > 1 || y is < 0 or > 1)) return;
        x = Math.Clamp(x, 0, 1); y = Math.Clamp(y, 0, 1);
        ushort normalizedX = (ushort)Math.Clamp((int)Math.Round(x * 65535), 0, 65535);
        ushort normalizedY = (ushort)Math.Clamp((int)Math.Round(y * 65535), 0, 65535);
        _lastX = normalizedX;
        _lastY = normalizedY;
        byte buttons = 0;
        if ((Control.MouseButtons & MouseButtons.Left) != 0) buttons |= 1;
        if ((Control.MouseButtons & MouseButtons.Right) != 0) buttons |= 2;
        if ((Control.MouseButtons & MouseButtons.Middle) != 0) buttons |= 4;
        buttons = _options.MapMouseButtons(buttons);
        await SendAsync(LabMessage.Pointer, LabWire.Pointer(normalizedX,
                                                           normalizedY, buttons), latestPointerMove: !force && buttons==0);
    }

    private void Disconnect()
    {
        ClearProtectedRecovery();
#if TJRA_STANDALONE_PREVIEW
        _idLookup?.Cancel();
#endif
        var endedHealth = _health;
        var endedTransport = _externalTransport;
        _health = null;
        _connected = false;
        _linkHealth.Text = "Disconnected";
        _linkHealth.ForeColor = SystemColors.ControlText;
        _activeProfile = null;
        _reconnectTimer.Stop();
        _retryProfile = null;
#if TJRA_STANDALONE_PREVIEW
        _retryId = null;
#endif
        _remoteFileClient.Disconnect();
        _transfers.Disconnect();
        _transferFilesWindow?.SessionClosed();
        _managerDownloadFolder = null;
        _managerExpectedFile = null;
        _stop?.Cancel();
        Interlocked.Exchange(ref _clipboardSync,null)?.Dispose();
        _tcp?.Dispose();
        _externalTransport?.Dispose();
        _externalTransport = null;
        _tls?.Dispose();
        _tcp = null;
        _tls = null;
        if (endedHealth is not null)
        {
            endedHealth.EndOnce(_manualDisconnect ? "Local disconnect" : "Session closed");
            _lastSessionDiagnostics = "Disconnected: " + endedHealth.Ended + Environment.NewLine +
                "Route=" + _connectionRoute + "; " + endedHealth.Describe() + Environment.NewLine + endedHealth.DescribeDisplay();
#if TJRA_STANDALONE_PREVIEW
            if (endedTransport is LabP2pPipe pipe)
            {
                _lastSessionDiagnostics += Environment.NewLine + pipe.Diagnostics;
                _viewerAudit.TryRecord("Carrier",pipe.Diagnostics);
            }
#endif
            _viewerAudit.TryRecord("Disconnected",_lastSessionDiagnostics);
        }
        _stop?.Dispose();
        _stop = null;
        lock (_clipboardGuard)
        {
            _clipboardWriteId = null;
            _clipboardReadId = null;
        }
        _heldKeys.Clear();
        UpdateModifierMenus();
        _displayPaused = false;
        _pauseDisplay.Text = "Pause display";
        _role = LabRole.ViewOnly;
        _frameCount = 0;
        _receivedCodec = "Waiting for frame";
        var oldImage = _picture.Image;
        _picture.Image = null;
        oldImage?.Dispose();
        if (!IsDisposed) {
            ReloadProfiles();
            UpdateProfileControls();
            _status.Text = _lastSessionDiagnostics.Length == 0 ? "Disconnected. Choose a saved server to reconnect." : _lastSessionDiagnostics;
#if TJRA_STANDALONE_PREVIEW
            _recentView?.Reload();
#endif
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) {
            Interlocked.Exchange(ref _clipboardSync,null)?.Dispose();
            _picture.Image?.Dispose();
            // Network tasks already own their exact retired stream/gate.
            _reconnectTimer.Dispose();
            _transfers.Dispose();
            // The managed semaphore may still be unwinding a canceled write.
        }
        base.Dispose(disposing);
    }
}

// PictureBox is not focusable by default. The remote desktop must be the
// selected keyboard target after a user clicks its image area.
internal sealed class RemoteCanvas : PictureBox
{
    internal bool FastScaling;
    internal RemoteCanvas()
    {
        SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = true;
    }
    internal Rectangle DisplayedImageBounds()
    {
        if (Image is not { } image) return Rectangle.Empty;
        var area=ClientRectangle;
        if (SizeMode == PictureBoxSizeMode.StretchImage) return area;
        double factor=Math.Min((double)area.Width/image.Width,(double)area.Height/image.Height);
        int w=(int)Math.Round(image.Width*factor),h=(int)Math.Round(image.Height*factor);
        return new Rectangle((area.Width-w)/2,(area.Height-h)/2,w,h);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image is not { } image) { base.OnPaint(e); return; }
        var bounds=DisplayedImageBounds();
        if (bounds.Width<1 || bounds.Height<1) return;
        // Never resample a 1:1 frame. Integer magnification preserves pixel
        // edges; fractional zoom uses an explicit high-quality filter.
        if (bounds.Size==image.Size)
        {
            LabDisplayImages.DrawExactPixels(e.Graphics,image,bounds);
            return;
        }
        bool integerZoom=bounds.Width>=image.Width && bounds.Width%image.Width==0 &&
                         bounds.Height%image.Height==0;
        e.Graphics.InterpolationMode=integerZoom ?
            System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor :
            FastScaling ? System.Drawing.Drawing2D.InterpolationMode.Bilinear : System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
        using var attributes=new System.Drawing.Imaging.ImageAttributes();
        attributes.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
        e.Graphics.DrawImage(image,bounds,0,0,image.Width,image.Height,GraphicsUnit.Pixel,attributes);
    }
    protected override bool IsInputKey(Keys keyData) => true;
}

// One instance belongs to one exact authenticated TLS stream. Clipboard calls
// and the timer run on the STA UI thread; the reader only matches responses.
internal sealed class LabViewerClipboardSync : IDisposable
{
    private readonly Form owner;
    private readonly SslStream stream;
    private readonly SemaphoreSlim writer;
    private readonly CancellationToken stop;
    private readonly Func<bool> allowed;
    private readonly Action<string> status;
    private readonly Action<bool> changed;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=150};
    private readonly object gate=new();
    private TaskCompletionSource<LabClipboardSyncReply>? pending;
    private Guid pendingId;
    private LabClipboardSyncOp pendingOp;
    private volatile bool disposed;
    private bool granted,busy;
    private uint sequence;
    private string? retryText;
    private uint retrySequence;
    private int retries;
    internal bool Enabled { get; private set; }
    internal bool IsBusy=>busy;
    internal bool IsActiveOrPending=>granted||busy;
    internal LabViewerClipboardSync(Form owner,SslStream stream,SemaphoreSlim writer,CancellationToken stop,
        Func<bool> allowed,Action<string> status,Action<bool> changed)
    {
        this.owner=owner;this.stream=stream;this.writer=writer;this.stop=stop;
        this.allowed=allowed;this.status=status;this.changed=changed;
        timer.Tick+=async (_,_)=>await PumpAsync();
    }
    internal bool Owns(SslStream candidate)=>ReferenceEquals(stream,candidate);
    private bool Allowed()=>!disposed&&!stop.IsCancellationRequested&&allowed();
    private void SetEnabled(bool enabled)
    {
        Enabled=enabled;
        if(enabled)timer.Start();else{timer.Stop();retryText=null;}
        changed(enabled);
    }
    internal async Task ToggleAsync()
    {
        if(disposed)return;
        if(Enabled)
        {
            SetEnabled(false);
            if(!busy)await StopGrantAsync();
            return;
        }
        if(busy||granted||!Allowed())return;
        if(MessageBox.Show(owner,
            "Share newly copied plain text in both directions for this connection?\n\nClipboard text may contain secrets. Existing clipboard text will not be transferred on enabling. Disable from Clipboard or disconnect.",
            "TJ.RemoteAccess - Automatic clipboard",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(!Allowed())return;
        busy=true;
        try
        {
            var reply=await ExchangeAsync(LabClipboardSyncOp.Start);
            if(disposed)return;
            granted=reply.Status==LabClipboardSyncStatus.Ok;
            if(granted&&Allowed()&&(sequence=LabClipboardWire.GetClipboardSequenceNumber())!=0)
            {
                SetEnabled(true);
                status("Automatic text clipboard enabled for this connection.");
            }
            else status(reply.Status==LabClipboardSyncStatus.Busy?"Clipboard busy. Enable again when ready.":"Automatic clipboard not granted.");
        }
        catch(Exception ex) when(IsExpected(ex)){Fail(ex);}
        finally
        {
            busy=false;
            if(!disposed&&!Enabled&&granted)await StopGrantAsync();
        }
    }

    internal void Accept(byte[] body)
    {
        var reply=LabClipboardWire.ParseSyncReply(body);
        lock(gate)
        {
            if(disposed||stop.IsCancellationRequested)return;
            if(pending is null||reply.Id!=pendingId||
                (reply.Status==LabClipboardSyncStatus.Text&&pendingOp!=LabClipboardSyncOp.Poll))
                throw new InvalidDataException("Unexpected clipboard synchronization reply.");
            if(!pending.TrySetResult(reply))throw new InvalidDataException("Duplicate clipboard synchronization reply.");
        }
    }
    private async Task<LabClipboardSyncReply> ExchangeAsync(LabClipboardSyncOp op,string? text=null)
    {
        stop.ThrowIfCancellationRequested();
        if(disposed)throw new ObjectDisposedException(nameof(LabViewerClipboardSync));
        Guid id=Guid.NewGuid();
        var signal=new TaskCompletionSource<LabClipboardSyncReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] body=LabClipboardWire.SyncRequest(id,op,text);
        lock(gate)
        {
            if(disposed)throw new ObjectDisposedException(nameof(LabViewerClipboardSync));
            if(pending is not null)throw new InvalidOperationException("Clipboard request already pending.");
            pending=signal;pendingId=id;pendingOp=op;
        }
        try
        {
            await LabWire.WriteAsync(stream,writer,LabMessage.ClipboardSyncRequest,body,stop);
            return await signal.Task.WaitAsync(TimeSpan.FromSeconds(op==LabClipboardSyncOp.Start?35:5),stop);
        }
        catch(TimeoutException)
        {
            // An uncertain grant cannot be reused. Close the exact session.
            stream.Dispose();throw;
        }
        finally
        {
            Array.Clear(body);
            lock(gate)if(ReferenceEquals(pending,signal))pending=null;
        }
    }
    internal async Task PumpAsync()
    {
        if(disposed||busy||!Enabled)return;
        if(!Allowed()){SetEnabled(false);await StopGrantAsync();return;}
        busy=true;
        try
        {
            uint observed=LabClipboardWire.GetClipboardSequenceNumber();
            if(observed==0)return;
            if(retryText is not null)
            {
                if(retrySequence!=observed)retryText=null;
                else
                {
                    if(TryApply(retryText,observed))retryText=null;
                    else if(++retries>=3){retryText=null;status("Local clipboard busy; copy the remote text again.");}
                    return;
                }
            }
            string? text=null;
            if(LabClipboardWire.Changed(sequence,observed))
            {
                if(Clipboard.ContainsText(TextDataFormat.UnicodeText))
                {
                    text=Clipboard.GetText(TextDataFormat.UnicodeText);
                    try{LabClipboardWire.Text(Guid.NewGuid(),text);}
                    catch(InvalidDataException){text=null;}
                }
                if(LabClipboardWire.GetClipboardSequenceNumber()!=observed)return;
                if(text is null)sequence=observed;
            }
            if(!Allowed()||!Enabled)return;
            var op=text is null?LabClipboardSyncOp.Poll:LabClipboardSyncOp.Push;
            var reply=await ExchangeAsync(op,text);
            if(disposed||!Enabled)return;
            if(!Allowed()){SetEnabled(false);return;}
            if(reply.Status==LabClipboardSyncStatus.Denied)
            {
                granted=false;SetEnabled(false);status("Server revoked automatic clipboard sharing.");return;
            }
            if(reply.Status==LabClipboardSyncStatus.Busy)return;
            if(op==LabClipboardSyncOp.Push){sequence=observed;return;}
            if(reply.Status==LabClipboardSyncStatus.Text&&reply.Text is { } incoming &&
                LabClipboardWire.GetClipboardSequenceNumber()==observed)
            {
                if(!TryApply(incoming,observed))
                {retryText=incoming;retrySequence=observed;retries=0;}
            }
        }
        catch(System.Runtime.InteropServices.ExternalException){/* Clipboard momentarily busy; retry. */}
        catch(Exception ex) when(IsExpected(ex)){Fail(ex);}
        finally
        {
            busy=false;
            if(!disposed&&!Enabled&&granted)await StopGrantAsync();
        }
    }
    private bool TryApply(string text,uint observed)
    {
        if(!Allowed()||!Enabled||LabClipboardWire.GetClipboardSequenceNumber()!=observed)return true;
        try
        {
            Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText,text),true,0,0);
            sequence=LabClipboardWire.GetClipboardSequenceNumber();
            if(sequence==0){SetEnabled(false);status("Clipboard sequence unavailable; sharing stopped.");}
            return true;
        }
        catch(System.Runtime.InteropServices.ExternalException){return false;}
    }
    private async Task StopGrantAsync()
    {
        if(disposed||busy||!granted)return;
        busy=true;
        try
        {
            var reply=await ExchangeAsync(LabClipboardSyncOp.Stop);
            if(reply.Status!=LabClipboardSyncStatus.Ok){stream.Dispose();throw new IOException("Clipboard stop not acknowledged.");}
            if(!disposed)status("Automatic clipboard sharing stopped.");
        }
        catch(Exception ex) when(IsExpected(ex)){Fail(ex);}
        finally{granted=false;busy=false;}
    }
    private static bool IsExpected(Exception ex)=>ex is IOException or InvalidDataException or TimeoutException or InvalidOperationException or OperationCanceledException or AuthenticationException;
    private void Fail(Exception ex)
    {
        if(disposed||stop.IsCancellationRequested)return;
        SetEnabled(false);
        granted=false;
        // Do not keep an uncertain session grant after a protocol/transport failure.
        stream.Dispose();
        status("Automatic clipboard ended: "+ex.GetType().Name);
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;timer.Stop();timer.Dispose();retryText=null;
        Enabled=false;granted=false;changed(false);
        lock(gate)pending?.TrySetCanceled();
    }
}
