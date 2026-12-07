// SPDX-License-Identifier: GPL-2.0-or-later
// Authenticated interactive desktop sharing; no secure desktop/UAC support.
// Standard RFB is separately gated, temporary, and standalone-preview only.
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;
using Microsoft.Win32;

namespace TJ.RemoteAccess.Lab;

internal static class LabServerProgram
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
#if TJRA_STANDALONE_PREVIEW
        // A per-session instance prevents duplicated notification icons,
        // conflicting TLS listeners and unexpected duplicate desktop capture.
        using var single = new Mutex(true, ServerTrayInstance.MutexName, out bool first);
        if (!first)
        {
            try
            {
                using var restore = EventWaitHandle.OpenExisting(
                    ServerTrayInstance.RestoreEventName);
                restore.Set();
            }
            catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or
                UnauthorizedAccessException or IOException)
            {
                MessageBox.Show("TJ.RemoteAccess Server is already running. " +
                    "Open it from the notification area.", "TJ.RemoteAccess",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }
        try
        {
            using var openEvent = new EventWaitHandle(
                false, EventResetMode.AutoReset, ServerTrayInstance.RestoreEventName);
            RunServer(args, openEvent);
        }
        finally { single.ReleaseMutex(); }
#else
        RunServer(args);
#endif
    }

    private static void RunServer(string[] args, EventWaitHandle? openEvent = null)
    {
        try
        {
            var settings = LabCertificates.LoadSettings<LabServerSettings>(LabCertificates.ServerFile);
            var launch = LabServerLaunchOptions.Parse(args);
            bool explicitlyAllowLan = launch.AllowLan;
            if (!IPAddress.TryParse(settings.ListenAddress, out var ip))
                throw new InvalidDataException("ListenAddress must be an explicit IP address.");
            if (!IPAddress.IsLoopback(ip) && !explicitlyAllowLan)
                throw new InvalidOperationException(
                    "LAN exposure requires an explicit --allow-lan argument. " +
                    "TLS and verified Server identity remain mandatory.");
            if (settings.Port is < 1024 or > 65535)
                throw new InvalidDataException("Port must be 1024..65535.");
            using var cert = LabCertificates.LoadPrivateCertificate(
                settings.ServerCertificateThumbprint);
            if (!LabCertificates.ValidatePinned(cert, LabCertificates.Hash(cert),
                                                LabCertificates.ServerEku))
                throw new InvalidDataException("Configured local server certificate invalid.");
            using var form = new LabServerForm(settings, ip, cert, launch.AutoStart, args.Contains("--auto-start",StringComparer.Ordinal));
#if TJRA_STANDALONE_PREVIEW
            if (openEvent is not null)
            {
                // A WinForms timer continues to tick while the window is hidden
                // and restores it only on a local, same-session launch signal.
                using var restorePoll = new System.Windows.Forms.Timer { Interval = 250 };
                restorePoll.Tick += (_, _) => {
                    if (!form.IsDisposed && openEvent.WaitOne(0))
                        form.RestoreFromTray();
                };
                restorePoll.Start();
                Application.Run(form);
            }
            else Application.Run(form);
#else
            Application.Run(form);
#endif
        }
        catch (Exception ex)
        {
#if TJRA_STANDALONE_PREVIEW
            MessageBox.Show(ex.Message, "TJ.RemoteAccess Server: startup blocked",
#else
            MessageBox.Show(ex.Message, "TJ.RemoteAccess Lab Server: startup blocked",
#endif
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed partial class LabServerForm : Form
{
    private readonly LabServerSettings _settings;
    private readonly IPAddress _address;
    private readonly X509Certificate2 _serverCert;
    private readonly LabServerClientRoster _clientRoster;
    private readonly LabPasswordAccess _passwordAccess = new();
#if TJRA_STANDALONE_PREVIEW
    private readonly LabPasswordAccess _idPasswordAccess;
#endif
    private readonly LabPasswordAttemptLimiter _passwordLimiter = new();
    private readonly LabAuditWriter _audit = new();
    private readonly RichTextBox _events = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer _logFlushTimer = new() { Interval = 120 };
    private readonly System.Text.StringBuilder _pendingLog = new();
    private readonly Label _runningBadge=DesktopUi.Heading("Stopped",true);
    private readonly Label _viewersBadge=DesktopUi.Heading("Viewers 0 / 3");
    private readonly Label _controllerBadge=DesktopUi.Heading("Controller: none");
    private readonly Label _listenBadge=DesktopUi.Heading("");
    private readonly CheckBox _followLog=new(){Text="Follow latest",Checked=true,AutoSize=true};
#if TJRA_STANDALONE_PREVIEW
    private readonly TextBox _serverIdField=new(){ReadOnly=true,Width=390,Font=new Font("Segoe UI",14f,FontStyle.Bold)};
    private readonly Label _serverIdCaption=DesktopUi.Heading("Server ID");
    private readonly Button _qrServerId=new(){Text="QR",AutoSize=true,Enabled=false};
    private readonly Label _authBadge=DesktopUi.Heading("ID password: not checked");
    private readonly Button _idPasswordButton=new(){Text="ID password...",AutoSize=true};
#endif
    private readonly Label _summary = new() {
        AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(12)
    };
    private readonly Button _start = new() { Text = "Start Server" };
    private readonly Button _stopButton = new() { Text = "Stop", Enabled = false };
    private readonly Button _clientsButton = new() { Text = "Access & transfers", AutoSize = true };
#if TJRA_STANDALONE_PREVIEW
    private readonly Button _idAccessButton = new() { Text = "ID connection settings...", AutoSize = true };
    private readonly Button _copyServerId = new() { Text = "Copy ID", AutoSize = true };
    private readonly Button _copyDiagnostics = new() { Text = "Copy diagnostics", AutoSize = true };
    private readonly Button _passwordButton = new() { Text = "IP password...", AutoSize = true };
    private string _directoryState = "Stopped";
    private string _p2pState = "Stopped";
    private string _lanDiscoveryState = "Stopped";
    private string _lanApprovalState = "Stopped";
    private TcpListener? _lanInteractiveListener;
#endif
    private readonly object _guard = new();
    private readonly HashSet<Guid> _sessions = new();
    private Guid? _controller;
    private bool _running;
    private readonly HashSet<ushort> _pressedKeys = new();
    private byte _pressedMouse;
    private readonly SemaphoreSlim _handshakeLimit = new(4);
#if TJRA_STANDALONE_PREVIEW
    private readonly LabServerTray _tray;
    private bool _serviceSupervisionEnabled;
    private bool _resumeAfterUnlock;
    private DateTime _resumeDeadlineUtc;
    private readonly System.Windows.Forms.Timer _resumeTimer = new() { Interval = 500 };
#endif
    private TcpListener? _listener;
    private TcpListener? _passwordListener;
    private CancellationTokenSource? _shutdown;
    // Read the current virtual desktop rather than caching startup geometry.
    private static Rectangle CurrentDesktop => SystemInformation.VirtualScreen;
    // Protected by _guard; only published capture geometry can accept pointer input.
    private Rectangle _capturedDesktop;

    internal LabServerForm(LabServerSettings settings, IPAddress address,
                           X509Certificate2 serverCert,
                           bool autoStart = false, bool startInTray = false)
    {
        _settings = settings;
#if TJRA_STANDALONE_PREVIEW
        _idPasswordAccess = LabPasswordAccess.CreateIdPolicy(_passwordAccess);
#endif
        _address = address;
        _serverCert = serverCert;
        _clientRoster = new LabServerClientRoster(legacyPin: settings.AllowedClientSha256);
        _clientRoster.Load();
        DoubleBuffered = true;
#if TJRA_STANDALONE_PREVIEW
        Text = "TJ.RemoteAccess Server v" + LabWire.RunningVersion + "-preview (interactive desktop only)";
#else
        Text = "TJ.RemoteAccess Lab Server - TEST ONLY";
#endif
        DesktopUi.FormStyle(this);
        DesktopUi.FitWorkArea(this);
        MinimumSize = new Size(700, 450);
        Width = 980;
        Height = 650;
        StartPosition=FormStartPosition.CenterScreen;
        var controls=DesktopUi.Actions();
        var state=DesktopUi.Actions();
        state.BackColor=DesktopUi.Panel;
        state.Controls.AddRange(new Control[]{_runningBadge,_viewersBadge,_controllerBadge,_listenBadge});
        var identity=DesktopUi.Actions();
        identity.BackColor=DesktopUi.Panel;
#if TJRA_STANDALONE_PREVIEW
        RefreshCachedShortId();
        _serverIdField.AccessibleName="Server ID";
        identity.Controls.Add(_serverIdCaption);
        identity.Controls.Add(_serverIdField);
        identity.Controls.Add(_copyServerId);
        identity.Controls.Add(_qrServerId);
        // Access status sits with the settings buttons, separate from the copyable ID.
#endif
        var settingsRow=DesktopUi.Actions();
        settingsRow.Controls.Add(DesktopUi.Heading("Access settings"));
        _start.AutoSize = true;
        _stopButton.AutoSize = true;
        controls.Controls.Add(_start);
        controls.Controls.Add(_stopButton);
        settingsRow.Controls.Add(_clientsButton);
#if TJRA_STANDALONE_PREVIEW
        settingsRow.Controls.Add(_idAccessButton);
        settingsRow.Controls.Add(_idPasswordButton);
        settingsRow.Controls.Add(_passwordButton);
        settingsRow.Controls.Add(_authBadge);
        settingsRow.Controls.Add(_rfbButton);
        _rfbButton.Click += (_,_) => ToggleRfb();
        settingsRow.Controls.Add(TJ.RemoteAccess.Updates.DesktopUpdateDialog.CreateButton(this,TJ.RemoteAccess.Updates.DesktopUpdateKind.Product));
        _idPasswordButton.Click+=(_,_)=>{
            try{ShowIdPasswordAccess(this);RefreshAuthenticationBadge();}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {MessageBox.Show(this,e.Message,"ID password",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        };
        _copyDiagnostics.Click += (_, _) => {
            FlushLogUi(); UpdateSummary();
            LabIdDialogs.CopyText(this,
                "TJ.RemoteAccess Server v" + LabWire.RunningVersion + " diagnostics (review before sharing)" + Environment.NewLine +
                _summary.Text + Environment.NewLine + _events.Text);
        };
        // IP password remains independent from ID admission.
        _copyServerId.Click += (_, _) =>
            LabIdDialogs.CopyText(this, _serverIdField.Text);
        _qrServerId.Click += (_,_) => { if (LabShortId.LooksLike(_serverIdField.Text)) LabIdDialogs.ShowShortIdQr(this,_serverIdField.Text); };
        _passwordButton.Click += (_, _) => ShowPasswordAccess();
        _idAccessButton.Click += (_, _) => {
            try {
                LabIdDialogs.ConfigureServer(this, _serverCert);
                RefreshAuthenticationBadge();
                if (!_running) RefreshCachedShortId();
                Log("ID access settings checked. Stop/start Server to apply changes.");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or
                UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
            { MessageBox.Show(this, ex.Message, "ID access settings", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
#endif
        var logs=DesktopUi.Actions();
        logs.Controls.Add(DesktopUi.Heading("Activity & diagnostics"));
        logs.Controls.Add(_followLog);
#if TJRA_STANDALONE_PREVIEW
        logs.Controls.Add(_copyDiagnostics);
#endif
        var selectLog=new Button{Text="Select log",AutoSize=true};
        selectLog.Click+=(_,_)=>{_followLog.Checked=false;_events.Focus();_events.SelectAll();};
        logs.Controls.Add(selectLog);
        var layout = new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1,RowCount=7,Padding=new Padding(10),AutoScroll=true };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<6;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        _summary.Dock=DockStyle.Fill;
        _summary.Padding=new Padding(8);
        _summary.BackColor=DesktopUi.Panel;
        _summary.ForeColor=DesktopUi.Muted;
        DesktopUi.Log(_events);
        _events.MinimumSize=new Size(0,105);
        foreach(var bar in new[]{controls,identity,settingsRow,logs})
            foreach(Button button in bar.Controls.OfType<Button>())DesktopUi.Action(button,button==_start);
        Controls.Add(layout);
        layout.Controls.Add(state,0,0);
        layout.Controls.Add(controls,0,1);
        layout.Controls.Add(identity,0,2);
        layout.Controls.Add(settingsRow,0,3);
        layout.Controls.Add(_summary,0,4);
        layout.Controls.Add(logs,0,5);
        layout.Controls.Add(_events,0,6);
        layout.SizeChanged+=(_,_)=>{
            int width=Math.Max(1,layout.ClientSize.Width-layout.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-6);
            foreach(var row in new[]{state,controls,identity,settingsRow,logs})
                if(row.MaximumSize.Width!=width)row.MaximumSize=new Size(width,0);
            if(_summary.MaximumSize.Width!=width)_summary.MaximumSize=new Size(width,0);
        };
#if TJRA_STANDALONE_PREVIEW
        RefreshAuthenticationBadge();
#endif

        _start.Click += (_, _) => StartServer();
        _stopButton.Click += (_, _) => StopServer();
        _clientsButton.Click += (_, _) => ShowClientAccess();
#if TJRA_STANDALONE_PREVIEW
        _serviceSupervisionEnabled =
            TJ.RemoteAccess.M3.M3DesktopEnrollmentStore.IsEnabledForCurrentUser();
        _tray = new LabServerTray(RestoreFromTray, StartServer, StopServer,
                                  () => { RestoreFromTray(); ShowClientAccess(); },
                                  () => { RestoreFromTray(); ShowPasswordAccess(); },
                                  ToggleServiceSupervision, Close);
        FormClosing += (_, e) => {
            if (_tray.ShouldHideOnClose(e.CloseReason)) {
                e.Cancel = true;
                HideToTray();
            }
            else StopServer();
        };
        FormClosed += (_, _) => _tray.Dispose();
        _resumeTimer.Tick += (_, _) => TryResumeAfterUnlock();
        FormClosed += (_, _) => _resumeTimer.Dispose();
        SizeChanged += (_, _) => {
            if (WindowState == FormWindowState.Minimized) HideToTray();
        };
#else
        FormClosing += (_, _) => StopServer();
#endif
        SystemEvents.SessionSwitch += OnWindowsSessionSwitch;
        FormClosed += (_, _) => SystemEvents.SessionSwitch -= OnWindowsSessionSwitch;
        _logFlushTimer.Tick += (_, _) => FlushLogUi();
        FormClosed += (_, _) => { _logFlushTimer.Stop(); _logFlushTimer.Dispose(); };
        FormClosed += (_, _) => _ = _audit.DisposeAsync();
        if (autoStart)
            Shown += (_, _) => {
                StartServer();
#if TJRA_STANDALONE_PREVIEW
                // Normal app launches stay visible for status/settings.
                // Explicit supervised or --auto-start launches retain tray behavior.
                if (startInTray && _listener is not null)
                    BeginInvoke(new Action(() => HideToTray(showHint: false)));
#endif
            };
        UpdateSummary();
        Log("Server v" + LabWire.RunningVersion + " | session receive 60s, write 30s, heartbeat 5s when supported.");
        Log("Interactive screen share only. Lock screen/UAC are NOT supported.");
        Log("Mutual TLS certificate access remains available; optional password TLS is disabled by default.");
    }

    // Security boundary: stop TLS, capture and input on desktop changes.
    // Product Preview may resume ONLY a previously listening same-user Server
    // after an explicit Windows unlock AND verified Default desktop.
    private void OnWindowsSessionSwitch(object sender, SessionSwitchEventArgs args)
    {
#if TJRA_STANDALONE_PREVIEW
        if (args.Reason == SessionSwitchReason.SessionUnlock)
        {
            if (IsDisposed || !IsHandleCreated) return;
            void Resume()
            {
                if (IsDisposed || !_resumeAfterUnlock) return;
                _resumeDeadlineUtc = DateTime.UtcNow.AddSeconds(10);
                _resumeTimer.Start();
                TryResumeAfterUnlock();
            }
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(Resume)); }
                catch (InvalidOperationException) { }
            }
            else Resume();
            return;
        }
#endif
        if (args.Reason is not (SessionSwitchReason.SessionLock or
            SessionSwitchReason.SessionLogoff or
            SessionSwitchReason.ConsoleDisconnect or
            SessionSwitchReason.RemoteDisconnect or
            SessionSwitchReason.SessionRemoteControl)) return;
        if (IsDisposed || !IsHandleCreated) return;
        void Suspend()
        {
#if TJRA_STANDALONE_PREVIEW
            // Logoff, console switch or remote disconnect always invalidate a
            // pending unlock resume, even if the listener was already stopped.
            if (args.Reason != SessionSwitchReason.SessionLock)
            {
                _resumeAfterUnlock = false;
                _resumeTimer.Stop();
            }
#endif
            if (IsDisposed || _listener is null) return;
            Log("Windows session changed (" + args.Reason + "); remote access stopped.");
#if TJRA_STANDALONE_PREVIEW
            if (args.Reason == SessionSwitchReason.SessionLock && _running)
            {
                _resumeAfterUnlock = true;
                StopServerCore();
                return;
            }
#endif
            StopServer();
        }
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(Suspend)); }
            catch (InvalidOperationException) { }
        }
        else Suspend();
    }

    private void ShowClientAccess()
    {
        using var dialog = new LabServerClientAccessForm(_clientRoster, _settings, _serverCert, ShowPasswordAccess);
        dialog.ShowDialog(this);
    }

    private void ShowPasswordAccess()
    {
#if TJRA_STANDALONE_PREVIEW
        ShowProductPasswordAccess(this, idOnly: false);
#else
        LabPasswordAccessDialog.Show(this, _passwordAccess, _settings, _serverCert);
#endif
    }

#if TJRA_STANDALONE_PREVIEW
    private void RefreshAuthenticationBadge()
    {
        try
        {
            var policy=_idPasswordAccess.Current();
            var ipPolicy=_passwordAccess.Current();
            string idState=policy.Enabled?"ID: password / approval ("+(policy.CanControl?"Control":"View only")+")":"ID: local approval";
            string ipState=ipPolicy.Enabled?"IP: password ("+(ipPolicy.CanControl?"Control":"View only")+")":"IP: password off";
            _authBadge.Text=idState+" | "+ipState;
            _authBadge.ForeColor=policy.Enabled?DesktopUi.Good:DesktopUi.Muted;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _authBadge.Text="ID policy invalid / admission blocked";
            _authBadge.ForeColor=DesktopUi.Error;
        }
    }

    private string IdPasswordStatus()
    {
        var policy=_idPasswordAccess.Current();
        return policy.Enabled ? "Password or approval / password: " + (policy.CanControl ? "Control" : "View only") : "Not set / local approval";
    }

    private void ShowIdPasswordAccess(IWin32Window owner) =>
        ShowProductPasswordAccess(owner, idOnly: true);

    private void ShowProductPasswordAccess(IWin32Window owner,bool idOnly)
    {
        var beforeIp = _passwordAccess.Current();
        LabPasswordSettings? beforeId = null;
        try { beforeId = _idPasswordAccess.Current(); }
        catch(InvalidDataException) when(!idOnly) { /* Invalid ID policy stays blocked. */ }
        LabPasswordAccessDialog.Show(owner, idOnly ? _idPasswordAccess : _passwordAccess,
            _settings, _serverCert, idOnly,
            idOnly ? _passwordAccess : beforeId is null ? null : _idPasswordAccess);
        bool changed = LabPasswordAccess.NeedsListenerRestart(beforeIp, _passwordAccess.Current());
        if(beforeId is not null)
        {
            try { changed |= LabPasswordAccess.NeedsListenerRestart(beforeId, _idPasswordAccess.Current()); }
            catch(InvalidDataException) { changed = true; }
        }
        RefreshAuthenticationBadge();
        if (changed && _listener is not null)
        {
            Log("Password access changed; restarting TLS listeners and disconnecting viewers.");
            StopServer();
            StartServer();
        }
    }

    private void ToggleServiceSupervision()
    {
        RestoreFromTray();
        try
        {
            bool enrolled = TJ.RemoteAccess.M3.M3DesktopEnrollmentStore.IsEnabledForCurrentUser();
            if (enrolled)
            {
                if (MessageBox.Show(this,
                    "Disable Windows Service supervision for this user? A supervised " +
                    "remote Server will be closed when the Agent checks enrollment.",
                    "TJ.RemoteAccess", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                TJ.RemoteAccess.M3.M3DesktopEnrollmentStore.DisableForCurrentUser();
                _serviceSupervisionEnabled = false;
                Log("Windows Service desktop supervision consent disabled.");
            }
            else
            {
                if (MessageBox.Show(this,
                    "Allow the administrator-configured TJ.RemoteAccess Windows Service " +
                    "to start this user's visible Server after sign-in? " +
                    "A separate administrator policy is also required. " +
                    "Locked and secure desktops remain blocked.",
                    "TJ.RemoteAccess", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                TJ.RemoteAccess.M3.M3DesktopEnrollmentStore.EnableForCurrentUser(true);
                _serviceSupervisionEnabled = true;
                Log("Windows Service desktop supervision consent enabled for current user.");
            }
            UpdateSummary();
        }
        catch (Exception ex) when (ex is AuthenticationException or InvalidDataException
            or IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            MessageBox.Show(this, ex.Message, "Service supervision setting",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void TryResumeAfterUnlock()
    {
        if (IsDisposed || !_resumeAfterUnlock)
        {
            _resumeTimer.Stop();
            return;
        }
        if (_listener is not null)
        {
            _resumeAfterUnlock = false;
            _resumeTimer.Stop();
            return;
        }
        if (TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop())
        {
            _resumeAfterUnlock = false;
            _resumeTimer.Stop();
            StartServer(); // Rebind only after unlock; never controls Winlogon/UAC.
            if (_listener is not null)
                Log("Interactive TLS Server resumed after Windows unlock.");
            return;
        }
        if (DateTime.UtcNow >= _resumeDeadlineUtc)
        {
            _resumeAfterUnlock = false;
            _resumeTimer.Stop();
            Log("Automatic unlock resume skipped: normal desktop unavailable.");
        }
    }

    private void HideToTray(bool showHint = true)
    {
        if (IsDisposed) return;
        Hide();
        ShowInTaskbar = false;
        if (showHint) _tray.NotifyHidden();
    }

    internal void RestoreFromTray()
    {
        if (IsDisposed) return;
        ShowInTaskbar = true;
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Show();
        Activate();
    }
#endif

    private void UpdateSummary()
    {
        lock (_guard)
        {
            bool listening=_running && _listener is not null;
            _runningBadge.Text=listening?"Server running":"Server stopped";
            _runningBadge.ForeColor=listening?DesktopUi.Good:DesktopUi.Muted;
            _viewersBadge.Text="Viewers "+_sessions.Count+" / 3";
            _controllerBadge.Text="Controller: "+(_controller is null?"none":"active");
            _listenBadge.Text=_address+":"+_settings.Port;
            var desktop = CurrentDesktop;
            string summary = $"Bind {_address}:{_settings.Port}  |  " +
                $"Viewers {_sessions.Count}/3  |  " +
                $"Controller {(_controller is null ? "none" : "1")}  |  " +
                $"Desktop {desktop.Width} x {desktop.Height}";
#if TJRA_STANDALONE_PREVIEW
            summary += Environment.NewLine + "Server ID: " +
                LabIdDirectory.DisplayId(LabIdDirectory.IdFromPin(LabCertificates.Hash(_serverCert))) +
                Environment.NewLine + "Directory: " + _directoryState +
                Environment.NewLine + "External P2P: " + _p2pState +
                Environment.NewLine + "LAN: " + _lanDiscoveryState + " | Approval: " + _lanApprovalState;
#endif
            if (_summary.Text != summary) _summary.Text = summary;
#if TJRA_STANDALONE_PREVIEW
            _tray?.Update(new ServerTraySnapshot(_running && _listener is not null,
                                                  _sessions.Count,
                                                  _controller is not null,
                _serviceSupervisionEnabled));
#endif
        }
    }

    private void Log(string value)
    {
        // Persist the event at its origin even if the GUI thread is busy.
        _audit.TryRecord("LabServer", value);
        var timestamp = DateTime.Now;
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => LogUi(value,timestamp))); } catch (InvalidOperationException) { }
            return;
        }
        LogUi(value,timestamp);
    }
    private void LogUi(string value,DateTime timestamp)
    {
        if (IsDisposed) return;
        _pendingLog.Append($"[{timestamp:HH:mm:ss}] {value}{Environment.NewLine}");
        if (_pendingLog.Length > 45000) _pendingLog.Remove(0,_pendingLog.Length-25000);
        if (!_logFlushTimer.Enabled) _logFlushTimer.Start();
    }

    private void FlushLogUi()
    {
        _logFlushTimer.Stop();
        if (IsDisposed || _pendingLog.Length == 0) return;
        int selection=_events.SelectionStart, length=_events.SelectionLength;
        _events.AppendText(_pendingLog.ToString());
        _pendingLog.Clear();
        if (_events.TextLength > 45000)
        {
            int removed=_events.TextLength-25000;
            _events.Text = _events.Text[^25000..];
            selection=Math.Max(0,selection-removed);
        }
        if(_followLog.Checked)_events.ScrollToCaret();
        else _events.Select(Math.Min(selection,_events.TextLength),Math.Min(length,Math.Max(0,_events.TextLength-selection)));
        UpdateSummary();
    }

#if TJRA_STANDALONE_PREVIEW
    private void ReportLanDiscovery(CancellationToken token, string message)
    {
        if (IsDisposed || token.IsCancellationRequested) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ReportLanDiscovery(token, message))); }
            catch (InvalidOperationException) { }
            return;
        }
        if (token.IsCancellationRequested) return;
        if (message.StartsWith("LAN ID discovery listening", StringComparison.Ordinal)) _lanDiscoveryState = "UDP " + LabLanDiscovery.Port + " listening";
        else if (message.StartsWith("LAN discovery unavailable", StringComparison.Ordinal) || message.StartsWith("LAN ID discovery requires", StringComparison.Ordinal))
            _lanDiscoveryState = "Unavailable (see log)";
        Log(message);
    }
    private void SetShortIdDisplay(string? alias,bool verified)
    {
        _serverIdField.Text = alias is null ?
            LabIdDirectory.DisplayId(LabIdDirectory.IdFromPin(LabCertificates.Hash(_serverCert))) :
            LabShortId.Display(alias);
        _serverIdCaption.Text = alias is null ? "Full Server ID" : verified ? "Server ID" : "Server ID (cached)";
        _qrServerId.Enabled=alias is not null;
    }
    private void RefreshCachedShortId()
    {
        string? alias=null;
        try
        {
            var settings=LabIdDialogs.LoadServer();
            if(settings.Enabled)alias=LabIdDialogs.CachedShortId(settings.DirectoryUrl,LabCertificates.Hash(_serverCert));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or ArgumentException){}
        SetShortIdDisplay(alias,false);
    }
    private void ReportShortId(CancellationToken token, string origin, string? alias)
    {
        if (IsDisposed || token.IsCancellationRequested) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ReportShortId(token, origin, alias))); }
            catch (InvalidOperationException) { }
            return;
        }
        if (token.IsCancellationRequested) return;
        try { LabIdDialogs.CacheShortId(origin,LabCertificates.Hash(_serverCert),alias); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { Log("Server ID display cache could not be saved."); }
        SetShortIdDisplay(alias,true);
    }
    private void ReportDirectoryState(CancellationToken token, string message)
    {
        if (IsDisposed || token.IsCancellationRequested) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ReportDirectoryState(token, message))); }
            catch (InvalidOperationException) { }
            return;
        }
        if (token.IsCancellationRequested) return;
        _directoryState = message;
        Log(message);
    }
#endif

    private void StartServer()
    {
        if (_listener is not null) return;
        try
        {
#if TJRA_STANDALONE_PREVIEW
            if (!TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop())
                throw new AuthenticationException(
                    "Remote access is available only on the signed-in Default desktop.");
#endif
            _shutdown = new CancellationTokenSource();
            _listener = new TcpListener(_address, _settings.Port);
            _listener.Start(backlog: 6);
            var passwordEnabled = _passwordAccess.Current().Enabled;
            if (passwordEnabled)
            {
                if (_settings.Port >= 65535)
                    throw new InvalidOperationException("No port available for password TLS listener.");
                _passwordListener = new TcpListener(_address, _settings.Port + 1);
                _passwordListener.Start(backlog: 4);
                Log($"Password TLS enabled on {_address}:{_settings.Port + 1} (server pin required).");
            }
            lock (_guard)
            {
                _capturedDesktop = Rectangle.Empty;
                _running = true;
            }
            _start.Enabled = false;
            _stopButton.Enabled = true;
            Log("Listening with mandatory TLS 1.2/1.3 + client certificate pinning.");
            // TLS, screen capture and input handling must not run on UI thread.
            var run = _shutdown;
            var token = run.Token;
            var frames = new LabSharedFrameStore();
#if TJRA_STANDALONE_PREVIEW
            _runningFrames = frames;
#endif
#if TJRA_STANDALONE_PREVIEW
            frames.Configure(LabDisplaySettings.Stable);
#endif
            _ = Task.Run(() => CaptureFramesShared(frames, run), token);
#if TJRA_STANDALONE_PREVIEW
            _ = Task.Run(() => MonitorDesktopAsync(frames, run), token);
#endif
            var certListener = _listener;
            _ = Task.Run(() => AcceptLoop(certListener, frames, false, token), token);
            if (_passwordListener is { } passListener)
                _ = Task.Run(() => AcceptLoop(passListener, frames, true, token), token);
#if TJRA_STANDALONE_PREVIEW
            // Registration is opt-in and only runs while the interactive listener is active.
            // Optional LAN discovery adds a subnet-scoped UDP responder, not a firewall rule.
            try
            {
                var idSettings = LabIdDialogs.LoadServer();
                Log("ID authentication: " + IdPasswordStatus());
                bool externalP2p = idSettings.Enabled && idSettings.P2pEnabled &&
                    !IPAddress.IsLoopback(_address) && LabP2pPipe.IsAvailable;
                _directoryState = !idSettings.Enabled ? "Disabled" : IPAddress.IsLoopback(_address) ?
                    "Unavailable (loopback only)" : "Registering...";
                _p2pState = externalP2p ? "Enabled (direct only; STUN tested on connection)" :
                    idSettings.P2pEnabled ? "Unavailable (check listener/engine)" : "Disabled";
                _lanDiscoveryState = idSettings.LanEnabled ? "Starting..." : "Disabled in Server ID settings";
                _lanApprovalState = idSettings.LanInteractiveEnabled ? "Starting..." : "Disabled (opt-in)";
                UpdateSummary();
                if (externalP2p) LabP2pPipe.ValidateStun(idSettings.StunServer);
                if (idSettings.LanEnabled)
                {
                    int lanPort = 0;
                    LabLanDiscovery.InteractiveTickets? tickets = null;
                    if (idSettings.Enabled && idSettings.LanInteractiveEnabled &&
                        _address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(_address))
                    {
                        try
                        {
                            if (_settings.Port > 65533) throw new InvalidOperationException("LAN port unavailable.");
                            var listener = new TcpListener(_address, _settings.Port + 2);
                            listener.Server.ExclusiveAddressUse = true;
                            listener.Start(backlog: 4);
                            _lanInteractiveListener = listener;
                            lanPort = _settings.Port + 2;
                            tickets = new LabLanDiscovery.InteractiveTickets();
                            var grants = tickets;
                            var routed = LabLanDiscovery.ParseRoutedNetworks(idSettings.RoutedNetworks);
                            _ = Task.Run(() => AcceptLanInteractiveAsync(listener, frames, grants, token, routed), token);
                            _lanApprovalState = "TCP " + lanPort + " listening (ticket required)" +
                                (routed.Length > 0 ? " + routed CIDRs" : "");
                            if (routed.Length > 0) Log("Routed private LAN enabled for " + routed.Length + " explicitly approved source CIDR(s); signed TCP challenge, mutual TLS and approval required.");
                            else Log("Routed private LAN is OFF: add the approved Viewer source CIDR in Server ID settings and Stop/Start.");
                            Log("LAN approval access enabled (same subnet, discovery ticket and TLS required), TCP " + lanPort);
                        }
                        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
                        { _lanApprovalState = "Unavailable (see log)"; Log("LAN approval access unavailable: " + ex.GetType().Name + " / " + ex.Message + "; external P2P unchanged."); }
                    }
                    if (idSettings.LanInteractiveEnabled && lanPort == 0) _lanApprovalState = "Unavailable (listener or port)";
                    _ = Task.Run(() => LabLanDiscovery.RunAsync(_serverCert, _address,
                        _settings.Port, passwordEnabled ? _settings.Port + 1 : 0,
                        message => ReportLanDiscovery(token, message), token,
                        interactivePort: lanPort, tickets: tickets), token);
                }
                else Log("LAN discovery disabled; enable LAN discovery and local approval in Server ID settings, then Stop/Start.");
                if (idSettings.Enabled && !IPAddress.IsLoopback(_address))
                {
                    _ = Task.Run(async () => {
                        using var directory = new LabIdDirectoryClient(idSettings.DirectoryUrl);
                        await directory.PublishAsync(_serverCert, idSettings.AdvertisedAddress,
                            _settings.Port, passwordEnabled ? _settings.Port + 1 : 0,
                            message => ReportDirectoryState(token, message),
                            token, externalP2p: externalP2p, interactive: externalP2p,
                            shortIdChanged: alias => ReportShortId(token, idSettings.DirectoryUrl, alias));
                    }, token);
                }
                else if (idSettings.Enabled)
                    Log("ID registration skipped: listener is loopback-only.");
                if (idSettings.Enabled && idSettings.P2pEnabled && !IPAddress.IsLoopback(_address))
                {
                    if (!LabP2pPipe.IsAvailable)
                        Log("External P2P unavailable: verified sidecar not installed.");
                    else
                    {
                        string stun = LabP2pPipe.ValidateStun(idSettings.StunServer);
                        _ = Task.Run(() => LabP2pConnect.PollAsync(idSettings.DirectoryUrl, stun,
                            _serverCert, ApproveExternalP2pAsync,
                            (pipe, offer, stop) => HandleStreamAsync(pipe, "External P2P / " + offer.ViewerPin,
                                "external-p2p", frames, offer.Password, stop, offer.ViewerPin, offer.Interactive),
                            Log, token), token);
                        Log("External direct P2P enabled (approval or password on authenticated TLS; no relay).");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or
                UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
            {
                _directoryState = "Invalid settings";
                _p2pState = "Unavailable";
                _lanDiscoveryState = "Unavailable (settings)";
                _lanApprovalState = "Unavailable (settings)";
                Log("ID registration disabled: " + ex.GetType().Name + ". Direct IP remains available.");
            }
#endif
        }
        catch (Exception ex)
        {
            Log("Start failed: " + ex.Message);
            StopServer();
        }
    }

#if TJRA_STANDALONE_PREVIEW
    private int _externalPrompt;
    private long _lastInteractiveRequest;
    private bool AllowInteractiveNegotiation(CancellationToken stop)
    {
        if (IsDisposed || !IsHandleCreated || stop.IsCancellationRequested ||
            Volatile.Read(ref _externalPrompt) != 0) return false;
        long now = Environment.TickCount64;
        long previous = Interlocked.Read(ref _lastInteractiveRequest);
        if (previous != 0 && now - previous < 5000) return false;
        return Interlocked.CompareExchange(ref _lastInteractiveRequest, now, previous) == previous;
    }

    private async Task<bool> ApproveExternalP2pAsync(LabP2pSignal offer, CancellationToken stop)
    {
        if (offer.Interactive)
            return AllowInteractiveNegotiation(stop); // TLS negotiation only, not desktop admission.
        if (IsDisposed || !IsHandleCreated || stop.IsCancellationRequested ||
            (offer.Password ? !_passwordAccess.Current().Enabled :
                _clientRoster.GetAuthorized(offer.ViewerPin) is null)) return false;
        if (Interlocked.CompareExchange(ref _externalPrompt, 1, 0) != 0) return false;
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (IsDisposed || stop.IsCancellationRequested ||
                        !TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop())
                    { reply.TrySetResult(false); return; }
                    using var prompt = new Form { Text = "External P2P connection request",
                        StartPosition = FormStartPosition.CenterParent, Width = 620, Height = 250,
                        MinimizeBox = false, MaximizeBox = false };
                    var description = new Label { Dock = DockStyle.Fill, Padding = new Padding(16),
                        Text = "An external Viewer requests direct remote access.\n" +
                            "Viewer SHA-256: " + offer.ViewerPin + "\n" +
                            "Authentication: " + (offer.Password ? "Password TLS" : "Paired certificate") +
                            "\nOnly approve an expected request. Existing TLS and access permissions still apply." };
                    var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48,
                        FlowDirection = FlowDirection.RightToLeft };
                    var allow = new Button { Text = "Allow once", AutoSize = true, DialogResult = DialogResult.Yes };
                    var deny = new Button { Text = "Reject", AutoSize = true, DialogResult = DialogResult.No };
                    bar.Controls.Add(deny); bar.Controls.Add(allow); prompt.Controls.Add(description); prompt.Controls.Add(bar);
                    prompt.CancelButton = deny;
                    using var timer = new System.Windows.Forms.Timer { Interval = 250 };
                    timer.Tick += (_, _) => { if (stop.IsCancellationRequested) prompt.Close(); };
                    timer.Start();
                    reply.TrySetResult(prompt.ShowDialog(this) == DialogResult.Yes && !stop.IsCancellationRequested);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                { reply.TrySetResult(false); }
                finally { Interlocked.Exchange(ref _externalPrompt, 0); }
            }));
        }
        catch (InvalidOperationException)
        { Interlocked.Exchange(ref _externalPrompt, 0); return false; }
        try { return await reply.Task.WaitAsync(stop).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
    }
    private void PromptInteractive(string viewerPin, LabInteractiveDecision decision, CancellationToken stop, bool vnc = false)
    {
        if (IsDisposed || !IsHandleCreated || stop.IsCancellationRequested ||
            Interlocked.CompareExchange(ref _externalPrompt, 1, 0) != 0)
        { decision.TryLocal(null); return; }
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (IsDisposed || stop.IsCancellationRequested || decision.Completion.IsCompleted ||
                        !TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop())
                    { decision.TryLocal(null); return; }
                    using var prompt = new Form { Text = "Incoming remote connection", Width = 650,
                        Height = 265, StartPosition = FormStartPosition.CenterScreen, TopMost = true,
                        MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi };
                    var description = new Label { Dock = DockStyle.Fill, Padding = new Padding(16),
                         Text = vnc ?
                             "A LAN VNC client requests access.\nClient IP: " + viewerPin +
                             "\nThe temporary VNC password was checked. Screen and input are NOT encrypted. Only approve your expected phone on a trusted network." :
                             "A Viewer requests access to this computer.\nViewer SHA-256: " + viewerPin +
                             "\n\nAllow only an expected request. A correct configured password also permits access.\nThis request expires automatically." };
                    var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 55,
                        FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
                    var reject = new Button { Text = "Reject", AutoSize = true, DialogResult = DialogResult.No };
                    var allow = new Button { Text = "Allow control", AutoSize = true, DialogResult = DialogResult.Yes };
                    var view = new Button { Text = "View only", AutoSize = true, DialogResult = DialogResult.OK };
                    void Choose(LabRole? role)
                    {
                        if (stop.IsCancellationRequested ||
                            !TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop()) role = null;
                        decision.TryLocal(role);
                    }
                    reject.Click += (_, _) => Choose(null);
                    view.Click += (_, _) => Choose(LabRole.ViewOnly);
                    allow.Click += (_, _) => Choose(LabRole.Controller);
                    prompt.FormClosing += (_, _) => decision.TryLocal(null);
                    bar.Controls.Add(reject); bar.Controls.Add(view); bar.Controls.Add(allow);
                    prompt.Controls.Add(description); prompt.Controls.Add(bar); prompt.CancelButton = reject;
                    using var timer = new System.Windows.Forms.Timer { Interval = 100 };
                    timer.Tick += (_, _) => { if (stop.IsCancellationRequested || decision.Completion.IsCompleted ||
                        !TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop())
                        { decision.TryLocal(null); prompt.Close(); } };
                    timer.Start();
                    if(Visible && WindowState!=FormWindowState.Minimized) prompt.ShowDialog(this);
                    else prompt.ShowDialog();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                { decision.TryLocal(null); }
                finally { decision.TryLocal(null); Interlocked.Exchange(ref _externalPrompt, 0); }
            }));
        }
        catch (InvalidOperationException)
        { Interlocked.Exchange(ref _externalPrompt, 0); decision.TryLocal(null); }
    }
#endif

    private void StopServer()
    {
#if TJRA_STANDALONE_PREVIEW
        // Explicit stop, exit, logoff, or disconnect cancels any queued
        // restart. Only SessionLock retains an unlock-resume intent.
        _resumeAfterUnlock = false;
        _resumeTimer.Stop();
#endif
        StopServerCore();
    }

    private void StopServerCore()
    {
        _shutdown?.Cancel();
#if TJRA_STANDALONE_PREVIEW
        StopRfb();
        _runningFrames = null;
        _directoryState = "Stopped";
        RefreshCachedShortId();
        _p2pState = "Stopped";
        _lanDiscoveryState = "Stopped";
        _lanApprovalState = "Stopped";
        _lanInteractiveListener?.Stop();
        _lanInteractiveListener = null;
#endif
        _listener?.Stop();
        _passwordListener?.Stop();
        _passwordListener = null;
        _listener = null;
        _start.Enabled = true;
        _stopButton.Enabled = false;
        lock (_guard)
        {
            _running = false;
            LabNativeInput.ReleaseAll(_pressedKeys, ref _pressedMouse);
            _controller = null;
            _sessions.Clear();
        }
        Log("Server stopped (existing TLS connections closing).");
    }

    private async Task AcceptLoop(TcpListener listener, LabSharedFrameStore frames,
                                  bool passwordMode, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient? tcp = null;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(token);
                tcp.NoDelay = true;
                _ = HandleClientAsync(tcp, frames, passwordMode, token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                tcp?.Dispose();
                if (!token.IsCancellationRequested) Log("Accept failed: " + ex.Message);
            }
        }
    }

#if TJRA_STANDALONE_PREVIEW
    private async Task AcceptLanInteractiveAsync(TcpListener listener, LabSharedFrameStore frames,
        LabLanDiscovery.InteractiveTickets tickets, CancellationToken token, LabLanDiscovery.PrivateNetwork[] routed)
    {
        var gate = new SemaphoreSlim(3, 3);
        long lastRejection = long.MinValue / 2;
        long lastRoutedChallenge = long.MinValue / 2;
        void Reject(string reason)
        {
            long now = Environment.TickCount64;
            if (now - lastRejection < 2000) return;
            lastRejection = now;
            Log("LAN TCP rejected: " + reason);
        }
        while (!token.IsCancellationRequested)
        {
            TcpClient? tcp = null;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(token);
                if (tcp.Client.LocalEndPoint is not IPEndPoint local ||
                    tcp.Client.RemoteEndPoint is not IPEndPoint remote)
                { Reject("invalid endpoints"); tcp.Dispose(); continue; }
                bool sameSubnet = LabLanDiscovery.GetSubnets(local.Address).Any(s => s.Contains(remote.Address));
                bool useTicket = sameSubnet && tickets.HasPending(local.Address, remote.Address, Environment.TickCount64);
                bool useRouted = !sameSubnet && LabLanDiscovery.RoutedAllowed(routed, local.Address, remote.Address);
                if (!useTicket && !useRouted)
                { Reject("same-subnet discovery ticket missing or expired, or routed source not allowlisted"); tcp.Dispose(); continue; }
                long now = Environment.TickCount64;
                if (useRouted && now - lastRoutedChallenge < 200)
                { Reject("routed challenge rate limit"); tcp.Dispose(); continue; }
                tcp.NoDelay = true;
                if (!gate.Wait(0)) { Reject("handshake capacity busy"); tcp.Dispose(); continue; }
                if (useRouted) lastRoutedChallenge = now;
                Log((useRouted ? "Routed LAN TCP accepted for signed challenge: " : "LAN TCP accepted for pinned TLS: ") + remote.Address + " -> " + local.Address);
                var accepted = tcp;
                tcp = null;
                _ = HandleLan(accepted, local, remote, useRouted);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException || token.IsCancellationRequested)
            { tcp?.Dispose(); break; }
            catch (Exception ex)
            { tcp?.Dispose(); Log("LAN accept failed: " + ex.GetType().Name); }
        }
        async Task HandleLan(TcpClient tcp, IPEndPoint local, IPEndPoint remote, bool useRouted)
        {
            try
            {
                using (tcp)
                {
                    var stream = tcp.GetStream();
                    if (useRouted)
                    {
                        string expected = await LabLanDiscovery.AcceptRoutedAsync(stream, _serverCert, local.Address, local.Port, token);
                        // One stream, one exact TLS identity. A signed challenge
                        // is not permission: the ordinary interactive gate follows.
                        int consumed = 0;
                        await HandleStreamAsync(stream, "Routed LAN / " + remote, "interactive-lan",
                            frames, false, token, interactiveMode: true,
                            consumeLanTicket: pin => pin == expected && Interlocked.Exchange(ref consumed, 1) == 0);
                    }
                    else
                        await HandleStreamAsync(stream, "LAN / " + remote, "interactive-lan",
                            frames, false, token, interactiveMode: true,
                            consumeLanTicket: pin => tickets.Consume(local.Address, remote.Address, pin,
                                Environment.TickCount64));
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            { Log("LAN connection ended: " + ex.GetType().Name); }
            catch (Exception) when (token.IsCancellationRequested) { }
            finally { gate.Release(); }
        }
    }
#endif

    private async Task HandleClientAsync(TcpClient tcp, LabSharedFrameStore frames,
                                         bool passwordMode, CancellationToken shutdown)
    {
        using (tcp)
            await HandleStreamAsync(tcp.GetStream(), tcp.Client.RemoteEndPoint?.ToString() ?? "unknown",
                (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown",
                frames, passwordMode, shutdown);
    }

    private async Task HandleStreamAsync(Stream transport, string peer, string rateKey,
        LabSharedFrameStore frames, bool passwordMode, CancellationToken shutdown,
        string? expectedViewerPin = null, bool interactiveMode = false,
        Func<string, bool>? consumeLanTicket = null)
    {
        Guid session = Guid.NewGuid();
        LabPasswordAccess sessionPasswords = _passwordAccess;
#if TJRA_STANDALONE_PREVIEW
        if (interactiveMode) sessionPasswords = _idPasswordAccess;
#endif
        bool registered = false;
        LabRole role = LabRole.ViewOnly;
        bool handshakePermit = false;
        LabSessionHealth? health = null;
        // An authentication attempt must not cross a protected-desktop epoch.
        long desktopGeneration = frames.DesktopGeneration;
        SslStream? sessionTls = null;
        string route = peer.StartsWith("External P2P", StringComparison.Ordinal) ? "External P2P" :
            peer.StartsWith("Routed LAN",StringComparison.Ordinal) ? "Routed LAN" :
            consumeLanTicket is not null ? "LAN" : "Direct TCP";
        string stage = "handshake / admission";
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        var token = lifetime.Token;
#if TJRA_STANDALONE_PREVIEW
        Task desktopWatch = Task.CompletedTask;
        Func<Task>? desktopNotice = null;
#endif
        using (transport)
        {
            try
            {
#if TJRA_STANDALONE_PREVIEW
                if (!IsDesktopAvailable(frames, desktopGeneration))
                    throw new AuthenticationException("Cannot start authentication on a protected desktop.");
                // Observe pending authentication as well as the active session.
                // No pre-authentication peer receives a desktop status notice.
                desktopWatch = WatchProtectedDesktopAsync(frames, desktopGeneration, lifetime,
                    () => Volatile.Read(ref desktopNotice)?.Invoke() ?? Task.CompletedTask, transport);
#endif
                // Limit pre-auth resources and abort a stalled handshake.
                handshakePermit = await _handshakeLimit.WaitAsync(
                    TimeSpan.FromSeconds(2), token);
                if (!handshakePermit) return;
                using var tls = new SslStream(transport, leaveInnerStreamOpen: false);
                sessionTls = tls;
                if (interactiveMode && (passwordMode || (expectedViewerPin is null) == (consumeLanTicket is null)))
                    throw new AuthenticationException("Interactive authentication requires exactly one verified admission path.");
                if (!interactiveMode && consumeLanTicket is not null)
                    throw new AuthenticationException("LAN ticket outside interactive admission.");
                string? lanPin = null;
                bool ValidateInteractive(X509Certificate? cert)
                {
                    if (consumeLanTicket is null)
                        return LabCertificates.ValidatePinned(cert, expectedViewerPin!, LabCertificates.ClientEku);
                    if (cert is null) return false;
                    string pin = LabCertificates.Hash(cert);
                    if (!LabCertificates.ValidatePinned(cert, pin, LabCertificates.ClientEku)) return false;
                    if (lanPin is not null) return lanPin == pin;
                    if (!consumeLanTicket(pin)) return false;
                    lanPin = pin;
                    return true;
                }
                var tlsOptions = new SslServerAuthenticationOptions
                {
                    ServerCertificate = _serverCert,
                    ClientCertificateRequired = !passwordMode,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
#if TJRA_STANDALONE_PREVIEW
                    ApplicationProtocols = LabWire.HealthProtocols(display: true, dualAdmission: interactiveMode, clipboardSync:true),
#else
                    ApplicationProtocols = LabWire.HealthProtocols(),
#endif
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = (_, cert, _, _) =>
                        interactiveMode ? ValidateInteractive(cert) :
                        passwordMode || _clientRoster.IsCertificateAllowed(cert)
                };
                await tls.AuthenticateAsServerAsync(tlsOptions, token)
                         .WaitAsync(TimeSpan.FromSeconds(12), token);
                // Authentication modes are deliberately isolated by listener.
                // Certificate listener keeps its existing mutual-TLS policy.
                X509Certificate? remoteCert = passwordMode ? null : tls.RemoteCertificate ??
                    throw new AuthenticationException("Missing Viewer certificate.");
                string clientPin = passwordMode ? "" : LabCertificates.Hash(remoteCert!);
                if (!passwordMode && expectedViewerPin is not null && clientPin != expectedViewerPin)
                    throw new AuthenticationException("P2P and TLS Viewer identities differ.");
#if TJRA_STANDALONE_PREVIEW
                if (consumeLanTicket is not null && (lanPin != clientPin || !AllowInteractiveNegotiation(token)))
                    throw new AuthenticationException("LAN admission ticket or request limit rejected.");
                if (interactiveMode) Log((consumeLanTicket is null ? "P2P" : "LAN") + " TLS authenticated; applying ID authentication policy.");
#endif
                string passwordVerifier = "";
                bool mayControl;
                bool approvedSession = false;
                LabPasswordSettings? approvalPolicy = null;
                LabPacket? authenticatedHello = null;
                if (interactiveMode)
                {
#if TJRA_STANDALONE_PREVIEW
                    approvalPolicy = sessionPasswords.Current();
                    bool dual = LabWire.HasDualAdmission(tls.NegotiatedApplicationProtocol);
                    // Preserve password-only compatibility with older Viewers.
                    bool requirePassword = approvalPolicy.Enabled && !dual;
                    var admission = await LabInteractiveAuth.AuthenticateServerAsync(tls,
                        approvalPolicy.Enabled && _passwordLimiter.MayAttempt(rateKey),
                        (decision, ct) => PromptInteractive(clientPin, decision, ct), candidate => {
                            if (!_passwordLimiter.MayAttempt(rateKey)) return null;
                            if (!sessionPasswords.TryAuthenticate(candidate, out var access))
                            { _passwordLimiter.Failed(rateKey); Log("ID password rejected."); return null; }
                            _passwordLimiter.Succeeded(rateKey);
                            return new LabInteractiveGrant(access.CanControl ? LabRole.Controller : LabRole.ViewOnly,
                                access.VerifierBase64);
                        }, token, passwordRequired: requirePassword, reportMethod: dual);
                    authenticatedHello = admission.Hello;
                    approvedSession = admission.Grant.PasswordVerifier is null;
                    passwordMode = !approvedSession;
                    passwordVerifier = admission.Grant.PasswordVerifier ?? "";
                    mayControl = admission.Grant.Role == LabRole.Controller;
                    Log((consumeLanTicket is null ? "External P2P" : "LAN") +
                        (approvedSession ? " request approved locally: " : " password authenticated: ") + clientPin);
#else
                    throw new AuthenticationException("Interactive mode is unavailable.");
#endif
                }
                else if (passwordMode)
                {
                    string peerIp = rateKey;
                    if (!_passwordLimiter.MayAttempt(peerIp) || !_passwordAccess.Current().Enabled)
                        throw new AuthenticationException("Password access temporarily unavailable.");
                    var login = await LabWire.ReadAsync(tls, token, LabWire.MaxPasswordPacketBytes)
                                             .WaitAsync(TimeSpan.FromSeconds(10), token);
                    string entered;
                    try
                    {
                        if (login.Type != LabMessage.PasswordLogin)
                            throw new InvalidDataException("Password login required.");
                        entered = LabWire.ParsePasswordLogin(login.Payload);
                    }
                    catch (InvalidDataException)
                    {
                        _passwordLimiter.Failed(peerIp);
                        throw new AuthenticationException("Password login rejected.");
                    }
                    finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(login.Payload); }
                    if (!_passwordAccess.TryAuthenticate(entered, out var access))
                    {
                        _passwordLimiter.Failed(peerIp);
                        throw new AuthenticationException("Password login rejected.");
                    }
                    _passwordLimiter.Succeeded(peerIp);
                    if (!access.Enabled) throw new AuthenticationException("Password access disabled.");
                    passwordVerifier = access.VerifierBase64;
                    mayControl = access.CanControl;
                }
                else
                {
                    var admission = _clientRoster.GetAuthorized(clientPin) ??
                        throw new AuthenticationException("Viewer identity not authorized.");
                    mayControl = admission.CanControl;
                }

                // A TLS-authenticated channel still needs an application-level
                // protocol/version check before reserving one of three slots.
                var hello = authenticatedHello ?? await LabWire.ReadAsync(tls, token, LabWire.MaxControlPacketBytes)
                                         .WaitAsync(TimeSpan.FromSeconds(5), token);
                if (hello.Type != LabMessage.Hello ||
                    hello.Payload.Length is not (1 or 2) || hello.Payload[0] != LabWire.Version ||
                    (hello.Payload.Length == 2 && hello.Payload[1] != 1))
                    throw new InvalidDataException("Unsupported viewer protocol.");
                bool requestedViewOnly = hello.Payload.Length == 2;

                if (approvedSession && LabPasswordAccess.NeedsListenerRestart(approvalPolicy!,sessionPasswords.Current()))
                    throw new AuthenticationException("ID password policy changed; reconnect.");
                if (passwordMode)
                {
                    if (!sessionPasswords.IsSessionAuthorized(passwordVerifier, false))
                        throw new AuthenticationException("Password access was revoked.");
                    mayControl = sessionPasswords.Current().CanControl;
                }
                else if (!approvedSession)
                {
                    var admission = _clientRoster.GetAuthorized(clientPin) ??
                        throw new AuthenticationException("Client was revoked during admission.");
                    mayControl = admission.CanControl;
                }
                if (requestedViewOnly) mayControl = false;
#if TJRA_STANDALONE_PREVIEW
                if (!IsDesktopAvailable(frames, desktopGeneration))
                {
                    using var deniedWriter = new SemaphoreSlim(1, 1);
                    await LabWire.TrySendProtectedDesktopStatusAsync(tls, deniedWriter, token);
                    throw new LabProtectedDesktopException();
                }
#endif
                lock (_guard)
                {
                    if (!_running || token.IsCancellationRequested)
                        throw new OperationCanceledException("Server is stopping.", token);
#if TJRA_STANDALONE_PREVIEW
                    if (!IsDesktopAvailable(frames, desktopGeneration))
                        throw new AuthenticationException("Desktop changed during admission.");
#endif
                    if (_sessions.Count >= 3)
                        throw new InvalidOperationException("Maximum three viewers reached.");
                    _sessions.Add(session);
                    registered = true;
                    if (_controller is null && mayControl) {
                        _controller = session;
                        role = LabRole.Controller;
                    }
                }
                // Bound TLS, protocol Hello and admission by the same
                // semaphore to limit pending/unauthenticated sessions.
                _handshakeLimit.Release();
                handshakePermit = false;
                health = new LabSessionHealth(LabWire.HasHeartbeat(tls.NegotiatedApplicationProtocol));
                Log($"{(approvedSession ? "Approved TLS" : passwordMode ? "Password TLS" : "Mutual TLS")} client connected ({role}). " +
                    "Session=" + session.ToString("N")[..8] + "; route=" + route + "; " + (health.Negotiated ? "heartbeat/RTT enabled" : "legacy heartbeat"));
                stage = "welcome";
                using var writeMutex = new SemaphoreSlim(1, 1);
                var desktop = CurrentDesktop;
                await LabWire.WriteAsync(tls, writeMutex, LabMessage.Welcome,
                    LabWire.Welcome(new LabWelcome(role, desktop.Width, desktop.Height,
                                                   desktop.Left, desktop.Top)), token);

                // The Server owner chooses the share root and permissions locally.
                // A root change revokes access for existing sessions.
                var sharePolicy = new LabRemoteFileAccessPolicy(_settings);
                var shareStore = new LabRemoteFileStore(sharePolicy.Root);
                // Recheck the complete session authorization for delayed file work,
                // not only the Controller slot. No old desktop or revoked credential survives.
                bool FileAuthorized()
                {
                    bool allowed;
                    lock (_guard)
                        allowed = _running && _controller == session && _sessions.Contains(session) && !token.IsCancellationRequested;
                    if (!allowed) return false;
#if TJRA_STANDALONE_PREVIEW
                    if (!IsDesktopAvailable(frames,desktopGeneration)) return false;
#endif
                    if (approvedSession) return !LabPasswordAccess.NeedsListenerRestart(approvalPolicy!,sessionPasswords.Current());
                    if (passwordMode) return sessionPasswords.IsSessionAuthorized(passwordVerifier,true);
                    var rights = _clientRoster.GetAuthorized(clientPin);
                    return rights is not null && rights.CanControl;
                }
                using var transfers = new LabServerTransferSession(this, tls, writeMutex,
                    peer, FileAuthorized, Log, failure => {
                        // A failed asynchronous sender must tear down this TLS
                        // session; otherwise the Viewer would wait forever for
                        // FileComplete and retain an unfinished temporary file.
                        Log("File download failed: " + failure.Message);
                        try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
                        transport.Dispose();
                    }, shareStore, sharePolicy);
                var clipboard = new LabServerClipboardSession(this, tls, writeMutex,
                    peer, FileAuthorized);
                var fileBrowser = new LabServerRemoteFiles(this, tls, writeMutex,
                    peer, FileAuthorized, shareStore, sharePolicy);
                transfers.SetRemoteFiles(fileBrowser);
                // One best-effort notification shared by the send and receive paths.
                // A transition never keeps an unauthorized session alive for diagnostics.
                object noticeGate = new();
                Task? protectedNotice = null;
                Task NotifyProtectedDesktopAsync()
                {
                    health.EndOnce("Protected desktop transition; fresh authorization required.");
                    lock (noticeGate)
                        return protectedNotice ??= LabWire.TrySendProtectedDesktopStatusAsync(tls, writeMutex, token);
                }
#if TJRA_STANDALONE_PREVIEW
                Volatile.Write(ref desktopNotice, (Func<Task>)NotifyProtectedDesktopAsync);
#endif
                int refreshVersion = 0;
                var capture = SendFrames(tls, writeMutex, frames, remoteCert, clientPin,
                                         passwordMode, passwordVerifier, role, token, approvedSession, sessionPasswords, approvalPolicy,
                                         desktopGeneration, NotifyProtectedDesktopAsync, () => Volatile.Read(ref refreshVersion));
                // If capture fails (locked desktop, lost display, encoder),
                // terminate the TLS session instead of leaving a frozen viewer.
                _ = capture.ContinueWith(task => {
                    var failure = LabWire.DeadlineFailure(tls) ?? task.Exception?.GetBaseException();
                    string reason = "Screen transmission / authorization: " + failure?.GetType().Name + " / " + failure?.Message;
                    health.EndOnce(reason);
                    if (!shutdown.IsCancellationRequested)
                        Log("Desktop capture or client authorization ended: Session=" + session.ToString("N")[..8] + "; " + reason);
                    try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
                    transport.Dispose(); // Unblock the read loop.
                }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                long lastRefreshAt = 0; // per-viewer refresh throttling
                Task pendingFile = Task.CompletedTask;
                Task pendingClipboardReply = Task.CompletedTask;
                Task pendingClipboardApproval = Task.CompletedTask;
                // Approval, folder enumeration and initial file hashing must not
                // occupy the receive loop. File messages remain strictly serial.
                // Do not queue unbounded requests from a misbehaving Viewer.
                void BeginFileOperation(LabPacket packet)
                {
                    pendingFile = Task.Run(async () =>
                    {
                        if (packet.Type == LabMessage.FileManagerRequest)
                            await fileBrowser.HandleAsync(packet,token);
                        else await transfers.HandleAsync(packet,token);
                    },token);
                    _ = pendingFile.ContinueWith(task =>
                    {
                        var ex=task.Exception?.GetBaseException();
                        Log("File operation failed: "+ex?.GetType().Name);
                        try { lifetime.Cancel(); } catch(ObjectDisposedException) {}
                        transport.Dispose();
                    },CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
                }
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        stage = "receive Viewer packet";
                        var packet = await LabWire.ReadSessionAsync(tls, token, LabFileTransfer.MaxPacketBytes);
                        health.Received();
                        stage = "handle " + packet.Type;
#if TJRA_STANDALONE_PREVIEW
                        // Do not dispatch any packet from a retired desktop epoch.
                        if (!IsDesktopAvailable(frames, desktopGeneration))
                            throw new AuthenticationException("Protected desktop transition; fresh authorization required.");
#endif
                        if (approvedSession && LabPasswordAccess.NeedsListenerRestart(approvalPolicy!,sessionPasswords.Current()))
                            throw new AuthenticationException("ID password policy changed; reconnect.");
                        if (passwordMode)
                        {
                            if (!sessionPasswords.IsSessionAuthorized(passwordVerifier, role == LabRole.Controller))
                                throw new AuthenticationException("Password access revoked or downgraded.");
                        }
                        else if (!approvedSession)
                        {
                            var rights = _clientRoster.GetAuthorized(clientPin);
                            if (rights is null || (role == LabRole.Controller && !rights.CanControl))
                                throw new AuthenticationException("Viewer access revoked or downgraded.");
                        }
                        // The keepalive is still authenticated and can never
                        // turn a view-only session into a controller.
                        if (packet.Type == LabMessage.KeepAlive)
                        {
                            if (packet.Payload.Length == 0) { health.HeartbeatReceived(); continue; }
                            if (!health.Negotiated || packet.Payload.Length != 8)
                                throw new InvalidDataException("Unexpected heartbeat payload.");
                            health.HeartbeatReceived();
                            stage = "send heartbeat echo";
                            await LabWire.WriteAsync(tls, writeMutex, LabMessage.KeepAlive, packet.Payload, token);
                            continue;
                        }
                        if (packet.Type == LabMessage.RefreshFrame)
                        {
                            LabWire.ValidateRefreshFrame(packet.Payload);
                            bool allowed;
                            lock (_guard)
                                allowed = _running && _sessions.Contains(session) &&
                                          !token.IsCancellationRequested;
#if TJRA_STANDALONE_PREVIEW
                            // A manual refresh must never reveal a locked/UAC desktop.
                            if (!IsDesktopAvailable(frames, desktopGeneration))
                                throw new AuthenticationException("Refresh denied on protected desktop.");
#endif
                            long now = Environment.TickCount64;
                            if (allowed && (lastRefreshAt == 0 || now - lastRefreshAt >= 800))
                            {
                                lastRefreshAt = now;
                                // A single frame sender owns all JPEG and tile transactions.
                                Interlocked.Increment(ref refreshVersion);
                            }
                            continue;
                        }
                        if (packet.Type == LabMessage.FileManagerRequest || LabServerTransferSession.IsFileMessage(packet.Type))
                        {
                            if(!pendingClipboardApproval.IsCompleted)
                                throw new InvalidDataException("Concurrent clipboard and file approvals are not supported.");
                            // A normal client waits for its reply/offer before the
                            // next file message. Join any prior operation before
                            // touching the transfer state machine.
                            await pendingFile;
                            if (packet.Type is LabMessage.FileManagerRequest or LabMessage.FileOffer or LabMessage.FileRequest)
                            {
                                // Release held keys/buttons while a physical
                                // owner approval may be displayed. Heartbeats
                                // and frames continue, but remote input cannot
                                // approve the pending operation.
                                lock (_guard)
                                    if (_controller == session)
                                        LabNativeInput.ReleaseAll(_pressedKeys,ref _pressedMouse);
                                BeginFileOperation(packet);
                            }
                            else await transfers.HandleAsync(packet,token);
                            continue;
                        }
                        if ((!pendingFile.IsCompleted || !pendingClipboardApproval.IsCompleted) &&
                            packet.Type is (LabMessage.Key or LabMessage.Pointer or LabMessage.Wheel))
                            continue;
                        if (packet.Type==LabMessage.ClipboardSyncRequest)
                        {
                            // At most one automatic exchange. Apply a push before
                            // dispatching following input, but do not stall input
                            // while its acknowledgement waits for the TLS writer.
                            if(!pendingClipboardApproval.IsCompleted)
                                throw new InvalidDataException("Clipboard approval already pending.");
                            await pendingClipboardReply;
                            var request=LabClipboardWire.ParseSyncRequest(packet.Payload);
                            if(request.Op==LabClipboardSyncOp.Start && FileAuthorized())
                            {
                                lock(_guard)
                                    if(_controller==session) LabNativeInput.ReleaseAll(_pressedKeys,ref _pressedMouse);
                            }
                            if(request.Op==LabClipboardSyncOp.Start)
                            {
                                bool fileApprovalPending=!pendingFile.IsCompleted;
                                // Continue heartbeat; discard remote input while the
                                // owner decides instead of queueing approval clicks.
                                var approval=Task.Run(()=>clipboard.PrepareSyncReplyAsync(request,fileApprovalPending,token),token);
                                pendingClipboardApproval=approval;
                                async Task SendApprovalAsync()
                                {
                                    await clipboard.SendSyncReplyAsync(await approval,token);
                                }
                                pendingClipboardReply=SendApprovalAsync();
                            }
                            else
                            {
                                byte[] reply=await clipboard.PrepareSyncReplyAsync(request,!pendingFile.IsCompleted,token);
                                pendingClipboardReply=clipboard.SendSyncReplyAsync(reply,token);
                            }
                            _=pendingClipboardReply.ContinueWith(task=>{
                                Log("Clipboard reply failed: "+task.Exception?.GetBaseException().GetType().Name);
                                try{lifetime.Cancel();}catch(ObjectDisposedException){}
                                transport.Dispose();
                            },CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
                            continue;
                        }
                        if (LabServerClipboardSession.IsClipboardMessage(packet.Type))
                        {
                            if (!pendingFile.IsCompleted || !pendingClipboardApproval.IsCompleted)
                                throw new InvalidDataException("Concurrent clipboard and file approvals are not supported.");
                            await clipboard.HandleAsync(packet, token);
                            continue;
                        }
                        if (packet.Type is not (LabMessage.Key or LabMessage.Pointer or
                            LabMessage.Wheel or LabMessage.CaptureOptions or LabMessage.DisplayOptions))
                            throw new InvalidDataException("Unexpected viewer packet.");
                        lock (_guard)
                        {
                            // This is the FINAL input permission check, not a
                            // hint from the viewer or the welcome packet.
                            if (!_running || token.IsCancellationRequested ||
                                _controller != session || !_sessions.Contains(session))
                                continue;
#if TJRA_STANDALONE_PREVIEW
                            // FINAL sink check: UAC/Winlogon/locked desktop never
                            // receives key or pointer input, even if a session
                            // switch notification was lost or delayed.
                            if (!IsDesktopAvailable(frames, desktopGeneration))
                                throw new AuthenticationException("Windows desktop is locked or protected.");
#endif
                            if (packet.Type == LabMessage.Key) {
                                var key = LabWire.ParseKey(packet.Payload);
                                LabNativeInput.ApplyKey(_pressedKeys, key.Key, key.Pressed);
                            }
                            else if (packet.Type == LabMessage.Pointer) {
                                var pointer = LabWire.ParsePointer(packet.Payload);
                                var pointerDesktop = CurrentDesktop;
                                // During a mode switch the last image is not safe for clicks.
                                if (frames.Latest is null || _capturedDesktop != pointerDesktop) continue;
                                LabNativeInput.ApplyPointer(pointerDesktop,
                                    pointer.X, pointer.Y, pointer.Buttons,
                                    ref _pressedMouse);
                            }
                            else if (packet.Type == LabMessage.Wheel) {
                                LabNativeInput.ApplyWheel(LabWire.ParseWheel(packet.Payload));
                            }
                            else if (packet.Type == LabMessage.CaptureOptions) {
                                var opts = LabWire.ParseCaptureSettings(packet.Payload);
                                frames.Configure(opts.Quality, opts.Fps);
                            }
                            else if (packet.Type == LabMessage.DisplayOptions) {
                                if (!LabWire.HasDisplay(tls.NegotiatedApplicationProtocol))
                                    throw new InvalidDataException("Display options not negotiated.");
                                frames.Configure(LabDisplaySettings.Parse(packet.Payload));
                            }
                        }
                    }
                }
#if TJRA_STANDALONE_PREVIEW
                catch (AuthenticationException) when (!frames.IsDesktopGenerationAllowed(desktopGeneration))
                {
                    await NotifyProtectedDesktopAsync();
                    throw;
                }
#endif
                finally
                {
                    lifetime.Cancel();
                    try { await pendingFile; }
                    catch (Exception) { /* canceled or failed file operation; session closes */ }
                    try { await pendingClipboardReply; }
                    catch (Exception) { /* session closes; no clipboard grant survives */ }
                    try { await capture; }
                    catch (Exception) { /* capture cancellation or socket closure */ }
                }
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException
                or InvalidDataException or InvalidOperationException
                or OperationCanceledException or ObjectDisposedException
                or System.Net.Sockets.SocketException or TimeoutException)
            {
                Exception cause = sessionTls is null ? ex : LabWire.DeadlineFailure(sessionTls) ?? ex;
                string reason = stage + ": " + cause.GetType().Name + " / " + cause.Message;
                health?.EndOnce(reason);
                if (!shutdown.IsCancellationRequested)
                    Log("Connection closed: Session=" + session.ToString("N")[..8] + "; " + (health?.Ended ?? reason));
            }
            finally
            {
#if TJRA_STANDALONE_PREVIEW
                // Join the retirement observer even when admission failed.
                lifetime.Cancel();
                await desktopWatch;
#endif
                if (handshakePermit) _handshakeLimit.Release();
                lock (_guard)
                {
                    if (registered) _sessions.Remove(session);
                    if (_sessions.Count == 0) frames.ClearLatest();
                    if (_controller == session)
                    {
                        // Release held inputs BEFORE another viewer can gain
                        // control. Existing viewers stay view-only until reconnect.
                        LabNativeInput.ReleaseAll(_pressedKeys, ref _pressedMouse);
                        _controller = null;
                    }
                }
                if (registered)
                {
                    string carrier = "";
#if TJRA_STANDALONE_PREVIEW
                    if (transport is LabP2pPipe pipe) carrier = "; " + pipe.Diagnostics;
#endif
                    Log("Viewer disconnected; input state released. Session=" + session.ToString("N")[..8] +
                        "; route=" + route + "; reason=" + (shutdown.IsCancellationRequested ? "Server stopped / desktop policy" : health?.Ended ?? "Session ended") +
                        "; " + health?.Describe());
                    if (carrier.Length > 0) Log("Carrier diagnostic " + session.ToString("N")[..8] + carrier);
                }
            }
        }
    }

#if TJRA_STANDALONE_PREVIEW
    private bool IsDesktopAvailable(LabSharedFrameStore frames, long generation)
    {
        lock (_guard)
        {
            if (!TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop())
            {
                if (frames.BlockDesktop())
                    Log("Protected desktop detected; cached frames and existing authorization invalidated.");
                return false;
            }
            return frames.IsDesktopGenerationAllowed(generation);
        }
    }

    private async Task MonitorDesktopAsync(LabSharedFrameStore frames, CancellationTokenSource run)
    {
        var token = run.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                lock (_guard)
                {
                    if (!_running || !ReferenceEquals(_shutdown, run) || token.IsCancellationRequested)
                        return;
                    if (!TJ.RemoteAccess.M3.M3InteractiveDesktopGuard.IsNormalInteractiveDesktop())
                    {
                        if (frames.BlockDesktop())
                            Log("Protected desktop detected; waiting for local approval or unlock.");
                    }
                    else if (_sessions.Count == 0 && frames.ResumeDesktop())
                        Log("Normal desktop restored; fresh remote authentication available.");
                }
                await Task.Delay(100, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            frames.BlockDesktop(); // never reopen following a failed observer
            if (!token.IsCancellationRequested)
                Log("Desktop monitor failed; remote access blocked: " + ex.GetType().Name);
        }
    }

    private static async Task WatchProtectedDesktopAsync(LabSharedFrameStore frames, long generation,
        CancellationTokenSource lifetime, Func<Task> notify, Stream transport)
    {
        var token = lifetime.Token;
        try
        {
            await frames.WaitForDesktopInvalidationAsync(generation, token);
            if (token.IsCancellationRequested) return;
            try { await notify().WaitAsync(TimeSpan.FromSeconds(1), token); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or
                IOException or InvalidOperationException or ObjectDisposedException) { }
            finally
            {
                try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
                try { transport.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
#endif

    // Exactly one producer captures/encodes each desktop frame, regardless of
    // the number of authorized viewers. A slow Viewer skips obsolete frames.
    private async Task CaptureFramesShared(LabSharedFrameStore frames, CancellationTokenSource run)
    {
        var token = run.Token;
        LabDisplaySettings? lastCaptureSettings = null;
        int consecutiveCaptureFailures = 0;
        using var captureBuffers = new LabCaptureBuffers();
        long bufferEpoch = -1;
        try
        {
            while (!token.IsCancellationRequested)
            {
                long cycleStarted=Environment.TickCount64;
                bool hasViewer;
                lock (_guard) { hasViewer = _running && _sessions.Count != 0; }
#if TJRA_STANDALONE_PREVIEW
                // Desktop monitoring and transport retirement are independent
                // of capture latency; the producer cannot reopen a blocked epoch.
                if (frames.DesktopBlocked)
                {
                    captureBuffers.Reset();bufferEpoch=-1;
                    await Task.Delay(100, token);
                    continue;
                }
#endif
                if (hasViewer)
                {
                    var desktop = CurrentDesktop;
                    if (desktop.Width < 1 || desktop.Height < 1)
                    {
                        await Task.Delay(100, token);
                        continue;
                    }
                    bool geometryChanged = false;
                    lock (_guard)
                    {
                        if (!ReferenceEquals(_shutdown,run) || !_running) return;
                        if (_capturedDesktop != desktop && !_capturedDesktop.IsEmpty)
                        {
#if TJRA_STANDALONE_PREVIEW
                            if (IsDesktopAvailable(frames,frames.DesktopGeneration))
#endif
                                LabNativeInput.ReleaseAll(_pressedKeys,ref _pressedMouse);
                            frames.ClearLatest();
                            _capturedDesktop = Rectangle.Empty;
                            lastCaptureSettings = null;
                            geometryChanged = true;
                        }
                    }
                    if (geometryChanged) Log($"Display geometry changed: {desktop.Width} x {desktop.Height}; refreshing frame.");
                    long generation = frames.DesktopGeneration;
                    long epoch=frames.CaptureEpoch;
                    if(bufferEpoch!=epoch || geometryChanged)
                    {
                        captureBuffers.Reset();bufferEpoch=epoch;
                    }
#if TJRA_STANDALONE_PREVIEW
                    if (!IsDesktopAvailable(frames, generation))
                    {
                        await Task.Delay(100, token);
                        continue;
                    }
#endif
                    var settings = frames.EffectiveSettings;
                    (byte[]? Jpeg, LabDisplaySnapshot? Tiles, Func<byte[]>? JpegFactory) captured;
                    try
                    {
                        captured = CaptureJpeg(desktop, settings, lastCaptureSettings == settings ? frames.Latest : null,captureBuffers);
                    }
                    catch (System.Runtime.InteropServices.ExternalException)
                    {
#if TJRA_STANDALONE_PREVIEW
                        if (!IsDesktopAvailable(frames, generation))
                        {
                            await Task.Delay(100, token);
                            continue;
                        }
#endif
                        // A display driver may briefly reject BitBlt or image allocation
                        // during a resolution change, even after the metrics have settled.
                        // Retry only a bounded number of times on the normal desktop.
                        if (++consecutiveCaptureFailures > 20) throw;
                        lock (_guard)
                        {
                            if (!ReferenceEquals(_shutdown,run) || !_running) return;
                            if (_capturedDesktop != Rectangle.Empty)
                            {
#if TJRA_STANDALONE_PREVIEW
                                if (IsDesktopAvailable(frames,generation))
#endif
                                    LabNativeInput.ReleaseAll(_pressedKeys,ref _pressedMouse);
                                frames.ClearLatest();
                                _capturedDesktop = Rectangle.Empty;
                                lastCaptureSettings = null;
                            }
                        }
                        if (consecutiveCaptureFailures == 1) Log("Display capture temporarily unavailable; retrying.");
                        await Task.Delay(100,token);
                        continue;
                    }
#if TJRA_STANDALONE_PREVIEW
                    if (!IsDesktopAvailable(frames, generation))
                        continue;
#endif
                    // Discard captures spanning a mode switch; publish only the new geometry.
                    if (CurrentDesktop != desktop) { await Task.Delay(25,token); continue; }
                    consecutiveCaptureFailures = 0;
                    lock (_guard)
                    {
                        if (_running && _sessions.Count != 0 && ReferenceEquals(_shutdown,run) &&
                            !token.IsCancellationRequested && frames.TryPublishCapture(generation,epoch,captured.Jpeg,captured.Tiles,captured.JpegFactory))
                        {
                            _capturedDesktop = desktop;
                            lastCaptureSettings = settings;
                        }
                    }
                }
                else if(bufferEpoch!=-1) { captureBuffers.Reset();bufferEpoch=-1; }
                // Do not capture a private desktop when no one is connected.
                await Task.Delay(hasViewer ? LabSharedFrameStore.CaptureDelayMilliseconds(frames.FramesPerSecond,Environment.TickCount64-cycleStarted) : 100, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !IsDisposed)
            {
                Log("Shared desktop capture failed; Server stopped: " + ex.Message);
                try
                {
                    BeginInvoke(new Action(() => {
                        // A delayed fault from a previous run must not stop
                        // a newly started Server generation.
                        if (!IsDisposed && ReferenceEquals(_shutdown, run))
                            StopServer();
                    }));
                }
                catch (InvalidOperationException) { }
            }
        }
    }
    private async Task SendFrames(SslStream tls, SemaphoreSlim writeMutex,
                                   LabSharedFrameStore frames,
                                   X509Certificate? clientCertificate, string clientPin,
                                   bool passwordMode, string passwordVerifier,
                                     LabRole role, CancellationToken token, bool approvedSession, LabPasswordAccess sessionPasswords, LabPasswordSettings? approvalPolicy,
                                      long desktopGeneration, Func<Task> notifyProtectedDesktop, Func<int> refreshVersion)
    {
        long lastSequence = 0, wireSequence = 0;
        int sentRefresh = 0;
        LabDisplaySnapshot? baseline = null;
        bool display = LabWire.HasDisplay(tls.NegotiatedApplicationProtocol);
#if TJRA_STANDALONE_PREVIEW
        async Task CheckFrameAuthorizationAsync()
#else
        Task CheckFrameAuthorizationAsync()
#endif
        {
            if (approvedSession && LabPasswordAccess.NeedsListenerRestart(approvalPolicy!,sessionPasswords.Current()))
                throw new AuthenticationException("ID password policy changed; reconnect.");
            if (passwordMode)
            {
                if (!sessionPasswords.IsSessionAuthorized(passwordVerifier, role == LabRole.Controller))
                    throw new AuthenticationException("Password session disabled or reconfigured.");
            }
            else if (!approvedSession)
            {
                var rights = _clientRoster.GetAuthorized(clientPin);
                if (!_clientRoster.IsCertificateAllowed(clientCertificate) ||
                    rights is null || (role == LabRole.Controller && !rights.CanControl))
                    throw new AuthenticationException("Viewer authorization disabled or downgraded.");
            }
#if TJRA_STANDALONE_PREVIEW
            if (!IsDesktopAvailable(frames, desktopGeneration))
            {
                await notifyProtectedDesktop();
                throw new AuthenticationException("Protected desktop; frame transmission denied. Reconnect after local approval.");
            }
#else
            return Task.CompletedTask;
#endif
        }
        while (!token.IsCancellationRequested)
        {
            await CheckFrameAuthorizationAsync();
            var frame = frames.Latest;
            int refresh = refreshVersion();
            bool force = refresh != sentRefresh;
            if (frame is not null && (frame.Sequence != lastSequence || force))
            {
                if (display && frame.Tiles is { } tiles)
                {
                    // The transaction holds one immutable snapshot. If a
                    // newer capture arrives, it is used only after this one
                    // completes. Control and heartbeat can interleave batches.
                    foreach (byte[] body in LabDisplayWire.Batches(++wireSequence,tiles,force ? null : baseline))
                    {
                        while (true)
                        {
                            token.ThrowIfCancellationRequested();
                            await CheckFrameAuthorizationAsync();
                            if (await LabWire.TryWriteDisplayTilesAsync(tls,writeMutex,body,token)) break;
                            await Task.Delay(10,token);
                        }
                    }
                    baseline = tiles;
                    lastSequence = frame.Sequence;
                    sentRefresh = refresh;
                }
                else
                {
                    var requested=frames.Settings;
                    long started=Environment.TickCount64;
                    // JPEG is lazy in lossless mode. Recheck authorization after encoding.
                    _ = frame.Jpeg;
                    await CheckFrameAuthorizationAsync();
                    if (await LabWire.TryWriteLatestFrameAsync(tls, writeMutex, frame.Jpeg, token))
                    {
                        baseline=null;
                        lastSequence=frame.Sequence;
                        sentRefresh=refresh;
                        if (role==LabRole.Controller && !token.IsCancellationRequested)
                            frames.ObserveControllerWrite(requested,Environment.TickCount64-started);
                    }
                }
            }
            // A busy writer is retried without replaying obsolete frames.
            if (frame is not null && (frame.Sequence!=lastSequence || force && refresh!=sentRefresh))
                await Task.Delay(10,token);
            else await frames.WaitForFrameChangeAsync(frame,TimeSpan.FromMilliseconds(50),token);
        }
    }

    private static (byte[]? Jpeg, LabDisplaySnapshot? Tiles, Func<byte[]>? JpegFactory) CaptureJpeg(Rectangle desktop,
        LabDisplaySettings settings, LabSharedFrame? prior,LabCaptureBuffers buffers)
    {
        if (desktop.Width < 1 || desktop.Height < 1 || (long)desktop.Width * desktop.Height > 32_000_000)
            throw new InvalidDataException("Desktop exceeds bounded capture capacity.");
        Bitmap source = buffers.Capture(desktop,settings);
        LabDisplaySnapshot? tiles = settings.UsesTiles ? LabDisplayImages.Snapshot(source,prior?.Tiles) : null;
        // No full-screen JPEG compression on the native PNG capture path.
        if (tiles is not null)
            return (null,tiles,()=>LabDisplayImages.JpegFromSnapshot(tiles,settings.Quality));
        return (buffers.EncodeJpeg(source,settings.Quality),null,null);
    }
}

internal static class LabNativeInput
{
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint LEFTDOWN = 0x0002, LEFTUP = 0x0004;
    private const uint RIGHTDOWN = 0x0008, RIGHTUP = 0x0010;
    private const uint MIDDLEDOWN = 0x0020, MIDDLEUP = 0x0040;

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan,
        uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx,
        uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    internal static void ApplyKey(HashSet<ushort> pressed, ushort vk, bool down)
    {
        if (vk is < 1 or > 254) return;
        if (down && pressed.Add(vk))
            keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
        else if (!down && pressed.Remove(vk))
            keybd_event((byte)vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    internal static void ApplyPointer(Rectangle desktop, ushort x, ushort y,
                                       byte buttons, ref byte pressed)
    {
        int absoluteX = desktop.Left +
            (int)Math.Round(x / 65535.0 * Math.Max(0, desktop.Width - 1));
        int absoluteY = desktop.Top +
            (int)Math.Round(y / 65535.0 * Math.Max(0, desktop.Height - 1));
        SetCursorPos(absoluteX, absoluteY);
        uint flags = 0;
        if ((buttons & 1) != (pressed & 1)) flags |= (buttons & 1) != 0 ? LEFTDOWN : LEFTUP;
        if ((buttons & 2) != (pressed & 2)) flags |= (buttons & 2) != 0 ? RIGHTDOWN : RIGHTUP;
        if ((buttons & 4) != (pressed & 4)) flags |= (buttons & 4) != 0 ? MIDDLEDOWN : MIDDLEUP;
        if (flags != 0) mouse_event(flags, 0, 0, 0, UIntPtr.Zero);
        pressed = buttons;
    }

    internal static void ApplyWheel(short delta)
    {
        // Called ONLY after TLS, Controller ACL and normal-desktop checks.
        if (delta == 0 || delta is < -1200 or > 1200)
            throw new InvalidDataException("Invalid wheel input.");
        mouse_event(0x0800, 0, 0, unchecked((uint)(int)delta), UIntPtr.Zero);
    }

    internal static void ReleaseAll(HashSet<ushort> pressed, ref byte pressedMouse)
    {
        foreach (var key in pressed)
            keybd_event((byte)key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        pressed.Clear();
        uint flags = 0;
        if ((pressedMouse & 1) != 0) flags |= LEFTUP;
        if ((pressedMouse & 2) != 0) flags |= RIGHTUP;
        if ((pressedMouse & 4) != 0) flags |= MIDDLEUP;
        if (flags != 0) mouse_event(flags, 0, 0, 0, UIntPtr.Zero);
        pressedMouse = 0;
    }
}
