// SPDX-License-Identifier: GPL-2.0-or-later
// User-facing, dual-pane file manager for the existing authenticated TLS session.
// Remote side is restricted to the current user's Received folder, not the system drive.
using System.Drawing;
using System.Windows.Forms;
using TJ.RemoteAccess.UI;

namespace TJ.RemoteAccess.Lab;

internal sealed class LabTransferFilesForm : Form
{
    private readonly Func<string, string, string, int, CancellationToken, Task<LabRemoteFileReply>> _remote;
    private readonly Func<string, string, CancellationToken, Task> _upload;
    private readonly Func<string, string, CancellationToken, Task> _download;
    private readonly Func<bool> _isController;
    private readonly Action _disconnect;
    private readonly Func<bool, Task> _setPaused;
    private readonly ListView _localList = MakeList();
    private readonly ListView _remoteList = MakeList();
    private readonly Label _localPath = MakeCaption();
    private readonly Label _remotePathLabel = MakeCaption();
    private readonly Label _status = new() {
        AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Color.FromArgb(38, 56, 75), Text = "Loading shared folder. Local approval may be required (expires after 45 seconds)."
    };
    private readonly ProgressBar _progress = new() {
        Dock = DockStyle.Fill, Style = ProgressBarStyle.Blocks, Minimum = 0, Maximum = 100
    };
    private readonly Label _metrics = new() {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = DesktopUi.Muted, Text = "Select files to transfer."
    };
    private readonly ListView _history = new() {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        HideSelection = false, GridLines = false, BackColor = DesktopUi.Panel
    };
    private DateTime _progressStartedUtc = DateTime.UtcNow;
    private long _progressTotal = -1;
    private long _lastProgressUiAt;
    private int _succeeded;
    private int _failed;
    private readonly Button _sendButton = MakeButton("Send →", true);
    private readonly Button _receiveButton = MakeButton("← Receive", true);
    private readonly Button _newFolderButton = MakeButton("New folder");
    private readonly Button _renameButton = MakeButton("Rename");
    private readonly Button _deleteButton = MakeButton("Delete");
    private readonly Button _copyRemoteButton = MakeButton("Copy");
    private readonly Button _pasteRemoteButton = MakeButton("Paste");
    private readonly Button _cancelButton = MakeButton("Cancel transfer");
    private readonly Button _pauseButton = MakeButton("Pause");
    private bool _paused;
    private readonly List<Button> _actions = new();
    private readonly List<Button> _navigation = new();
    private string _localFolder = Directory.Exists(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)) ?
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private string _remoteFolder = "";
    private string? _copiedRemoteFile;
    private CancellationTokenSource? _operation;
    private bool _busy;

    internal string CurrentLocalFolder => _localFolder;

    internal LabTransferFilesForm(
        Func<string, string, string, int, CancellationToken, Task<LabRemoteFileReply>> remote,
        Func<string, string, CancellationToken, Task> upload,
        Func<string, string, CancellationToken, Task> download,
        Func<bool> isController,
        Action disconnect,
        Func<bool, Task> setPaused)
    {
        _remote = remote; _upload = upload; _download = download;
        _isController = isController; _disconnect = disconnect;
        _setPaused = setPaused;
        Text = "TJ.RemoteAccess v"+LabWire.RunningVersion+" | Transfer Files";
        DesktopUi.FormStyle(this);DesktopUi.FitWorkArea(this);
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(920, 690);
        Size = new Size(1190, 730);
        BackColor = DesktopUi.Surface;
        ForeColor = DesktopUi.Ink;
        Padding = new Padding(12);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1,
            RowCount = 3, BackColor = BackColor,AutoScroll=true };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 205));

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = DesktopUi.Panel, Padding = new Padding(12),AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false };
        top.Controls.Add(new Label {
            Text = "Transfer Files  |  파일 송수신", Font = new Font(Font.FontFamily, 15f, FontStyle.Bold),
            ForeColor = DesktopUi.Ink, AutoSize = true
        });
        top.Controls.Add(new Label {
            Text = "Remote: Server-selected shared folder  ·  Controller required  ·  Server file-sharing policy",
            ForeColor = DesktopUi.Muted, AutoSize = true
        });
        layout.Controls.Add(top, 0, 0);
        foreach(Label l in top.Controls.OfType<Label>())DesktopUi.Wrap(l,top,28);

        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3,
            RowCount = 1, Padding = new Padding(0, 8, 0, 8) };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        middle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        middle.Controls.Add(BuildPane("내 PC  /  Local computer", _localPath, _localList,
            ("Drives", () => ChooseDrive()), ("Folder...", () => ChooseLocalFolder()),
            ("Up", () => GoLocalUp()), ("Refresh", RefreshLocal)), 0, 0);
        middle.Controls.Add(BuildPane("원격 PC  /  Remote · Shared", _remotePathLabel, _remoteList,
            ("Root", () => _ = ExecuteAsync(ct => BrowseRemoteAsync("", ct))),
            ("Up", () => _ = ExecuteAsync(ct => BrowseRemoteAsync(ParentRemote(_remoteFolder), ct))),
            ("Refresh", () => _ = ExecuteAsync(ct => BrowseRemoteAsync(_remoteFolder, ct)))), 2, 0);
        var operations = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(5, 55, 5, 0) };
        operations.Controls.Add(_sendButton);
        operations.Controls.Add(_receiveButton);
        operations.Controls.Add(new Label { Height = 15, Width = 115 });
        operations.Controls.Add(_newFolderButton);
        operations.Controls.Add(_renameButton);
        operations.Controls.Add(_deleteButton);
        operations.Controls.Add(_copyRemoteButton);
        operations.Controls.Add(_pasteRemoteButton);
        foreach (Button b in operations.Controls.OfType<Button>())
        { b.Width = 117; b.Height = 36; b.Margin = new Padding(0, 4, 0, 4); _actions.Add(b); }
        middle.Controls.Add(operations, 1, 0);
        layout.Controls.Add(middle, 0, 1);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4,
            RowCount = 4, BackColor = DesktopUi.Panel, Padding = new Padding(12, 9, 12, 8) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 154));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 144));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Controls.Add(_status, 0, 0);
        footer.SetColumnSpan(_status, 4);
        footer.Controls.Add(_progress, 0, 1);
        _cancelButton.Dock = DockStyle.Fill;
        _cancelButton.Enabled = false;
        footer.Controls.Add(_cancelButton, 2, 1);
        _pauseButton.Dock = DockStyle.Fill;
        _pauseButton.Enabled = false;
        footer.Controls.Add(_pauseButton, 1, 1);
        var close = MakeButton("Close");
        close.Dock = DockStyle.Fill;
        close.Click += (_, _) => Close();
        footer.Controls.Add(close, 3, 1);
        _history.Columns.Add("Result", 85);
        _history.Columns.Add("Direction", 90);
        _history.Columns.Add("File / folder", 330);
        _history.Columns.Add("Details", 450);
        _history.Resize += (_, _) =>
        {
            _history.Columns[3].Width = Math.Max(140,
                _history.ClientSize.Width - _history.Columns[0].Width -
                _history.Columns[1].Width - _history.Columns[2].Width - 26);
        };
        footer.Controls.Add(_metrics, 0, 2);
        footer.SetColumnSpan(_metrics, 4);
        footer.Controls.Add(_history, 0, 3);
        footer.SetColumnSpan(_history, 4);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);

        _sendButton.Click += async (_, _) => await ExecuteAsync(UploadSelectedAsync);
        _receiveButton.Click += async (_, _) => await ExecuteAsync(DownloadSelectedAsync);
        _newFolderButton.Click += async (_, _) => await ExecuteAsync(async ct =>
        {
            string? name = PromptName("New remote folder", "");
            if (name is null) return;
            await CommandAsync("CreateFolder", _remoteFolder, name, ct);
        });
        _renameButton.Click += async (_, _) => await ExecuteAsync(async ct =>
        {
            var selected = SelectedRemote();
            if (selected is null) return;
            string? name = PromptName("Rename remote entry", selected.Name);
            if (name is null || name == selected.Name) return;
            await CommandAsync("Rename", Join(_remoteFolder, selected.Name), name, ct);
        });
        _deleteButton.Click += async (_, _) => await ExecuteAsync(async ct =>
        {
            var selected = SelectedRemote();
            if (selected is null) return;
            if (MessageBox.Show(this, "Delete remote " + selected.Name +
                "? Server user must approve. Only empty folders can be removed.",
                "Confirm remote deletion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await CommandAsync("Delete", Join(_remoteFolder, selected.Name), "", ct);
        });
        _copyRemoteButton.Click += (_, _) =>
        {
            var selected = SelectedRemote();
            if (selected is null) return;
            if (selected.IsDirectory)
            {
                SetStatus("Remote Copy currently supports individual files, not folders.");
                return;
            }
            _copiedRemoteFile = Join(_remoteFolder, selected.Name);
            SetStatus("Selected for remote copy: " + _copiedRemoteFile +
                ". Open the destination folder and click Paste.");
            RefreshActions();
        };
        _pasteRemoteButton.Click += async (_, _) => await ExecuteAsync(async ct =>
        {
            if (_copiedRemoteFile is null)
                throw new InvalidOperationException("Choose a remote file to copy first.");
            string source = _copiedRemoteFile;
            try
            {
                await CommandAsync("Copy", source, _remoteFolder, ct);
                RecordOutcome("Remote copy", source, true,
                    "Server approved copy to Received/" + _remoteFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                InvalidDataException or InvalidOperationException)
            {
                RecordOutcome("Remote copy", source, false, ex.Message);
                throw;
            }
        });
        _pauseButton.Click += async (_, _) =>
        {
            if (!_busy) return;
            try
            {
                bool next = !_paused;
                await _setPaused(next);
                _paused = next;
                _pauseButton.Text = _paused ? "Resume" : "Pause";
                SetStatus(_paused ? "Transfer paused; Viewer remains connected." :
                    "Transfer resumed.");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or
                OperationCanceledException)
            {
                SetStatus("Pause/resume unavailable: " + ex.Message);
            }
        };
        _cancelButton.Click += (_, _) => CancelTransfer();
        var retryMenu = new ContextMenuStrip();
        retryMenu.Items.Add("Retry selected failed transfer", null, async (_, _) =>
            await RetrySelectedAsync());
        _history.ContextMenuStrip = retryMenu;
        _history.DoubleClick += async (_, _) => await RetrySelectedAsync();
        InstallLocalContextMenu();
        _localList.ItemDrag += (_, _) =>
        {
            if (_busy || !_isController()) return;
            var files = _localList.SelectedItems.Cast<ListViewItem>()
                .Select(item => item.Tag as LocalEntry)
                .Where(item => item is not null)
                .Select(item => item!.FullPath).ToArray();
            if (files.Length == 0) return;
            _localList.DoDragDrop(new DataObject(DataFormats.FileDrop, files),
                DragDropEffects.Copy);
        };
        _remoteList.AllowDrop = true;
        _remoteList.DragEnter += (_, args) =>
        {
            args.Effect = !_busy && _isController() &&
                args.Data?.GetDataPresent(DataFormats.FileDrop) == true ?
                DragDropEffects.Copy : DragDropEffects.None;
        };
        _remoteList.DragDrop += async (_, args) =>
        {
            if (_busy || !_isController() ||
                args.Data?.GetData(DataFormats.FileDrop) is not string[] dropped ||
                dropped.Length == 0) return;
            string[] files = dropped.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (MessageBox.Show(this, "Send " + files.Length +
                " local files/folders to Server Received/" + _remoteFolder +
                "? The Server must approve every operation.",
                "Transfer dropped files", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes) return;
            await ExecuteAsync(ct => UploadPathsAsync(files, ct));
        };
        _localList.DoubleClick += (_, _) =>
        {
            if (_busy || _localList.SelectedItems.Count == 0) return;
            if (_localList.SelectedItems[0].Tag is LocalEntry entry && entry.IsDirectory)
            { _localFolder = entry.FullPath; RefreshLocal(); }
        };
        _remoteList.DoubleClick += async (_, _) =>
        {
            if (_busy || SelectedRemote() is not { IsDirectory: true } entry) return;
            await ExecuteAsync(ct => BrowseRemoteAsync(Join(_remoteFolder, entry.Name), ct));
        };
        Shown += async (_, _) =>
        {
            RefreshLocal();
            await ExecuteAsync(ct => BrowseRemoteAsync("", ct));
        };
        FormClosing += (_, e) =>
        {
            // Closing the dialog never silently interrupts an in-flight transfer.
            if (_busy)
            {
                e.Cancel = true;
                SetStatus("Finish the transfer or use Cancel transfer before closing.");
            }
        };
        RefreshActions();
    }

    internal void ReportStatus(string message)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action<string>(ReportStatus), message); }
            catch (InvalidOperationException) { }
            return;
        }
        SetStatus(message);
    }

    internal void ReportProgress(long done, long total)
    {
        if (IsDisposed) return;
        // Throttle UI updates during multi-gigabyte transfers. One callback
        // per 48-KiB chunk would otherwise flood the WinForms message queue.
        long now = Environment.TickCount64;
        if (done > 0 && done < total && now - Interlocked.Read(ref _lastProgressUiAt) < 120)
            return;
        Interlocked.Exchange(ref _lastProgressUiAt, now);
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => RenderProgress(done, total))); }
            catch (InvalidOperationException) { }
            return;
        }
        RenderProgress(done, total);
    }

    private void RenderProgress(long done, long total)
    {
        if (IsDisposed) return;
        done = Math.Clamp(done, 0L, Math.Max(0L, total));
        if (done == 0 || total != _progressTotal)
        {
            _progressStartedUtc = DateTime.UtcNow;
            _progressTotal = total;
        }
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Value = total <= 0 ? 0 : (int)Math.Clamp((double)done * 100 / total, 0, 100);
        double seconds = Math.Max(0.1, (DateTime.UtcNow - _progressStartedUtc).TotalSeconds);
        double rate = done / seconds;
        string eta = rate < 1 || total <= done ? "--" :
            TimeSpan.FromSeconds((total - done) / rate).ToString(@"hh\:mm\:ss");
        _metrics.Text = FormatSize(done) + " / " + FormatSize(total) +
            "  |  " + FormatSize((long)rate) + "/s  |  ETA " + eta +
            "  |  OK " + _succeeded + " / Failed " + _failed;
    }

    internal void SessionClosed()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(new Action(SessionClosed)); return; }
        _operation?.Cancel();
        _copiedRemoteFile = null;
        _paused = false;
        _pauseButton.Text = "Pause";
        // The active operation owns _busy and its CancellationTokenSource.
        // Let its finally block clean up; never enable a second transfer early.
        SetStatus("TLS session disconnected. Remote file operations unavailable.");
    }

    private static Button MakeButton(string text, bool primary = false) => new() {
        Text = text, AutoSize = false, Width = 117, Height = 33, FlatStyle = SystemInformation.HighContrast?FlatStyle.System:FlatStyle.Flat,
        ForeColor = SystemInformation.HighContrast?SystemColors.ControlText:primary?Color.White:DesktopUi.Ink,
        BackColor = SystemInformation.HighContrast?SystemColors.Control:primary?DesktopUi.Accent:DesktopUi.Surface,
        Font = new Font("Segoe UI", 9f, primary ? FontStyle.Bold : FontStyle.Regular),
        UseVisualStyleBackColor = false
    };

    private static Label MakeCaption() => new() {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true, ForeColor = DesktopUi.Muted
    };

    private static ListView MakeList()
    {
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            GridLines = false, MultiSelect = true, HideSelection = false,
            BackColor = DesktopUi.Panel, ForeColor = Color.FromArgb(38, 49, 67) };
        list.Columns.Add("Name", 270);
        list.Columns.Add("Type", 85);
        list.Columns.Add("Size", 95, HorizontalAlignment.Right);
        list.Columns.Add("Modified", 135);
        int sortedColumn = 0;
        bool descending = false;
        list.ColumnClick += (_, e) =>
        {
            descending = sortedColumn == e.Column && !descending;
            sortedColumn = e.Column;
            list.ListViewItemSorter = new EntryComparer(sortedColumn, descending);
            list.Sort();
        };
        list.Resize += (_, _) =>
        {
            int available=Math.Max(1,list.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-8);
            list.Columns[1].Width=Math.Max(DesktopUi.Px(list,46),available*12/100);
            list.Columns[2].Width=Math.Max(DesktopUi.Px(list,66),available*18/100);
            list.Columns[3].Width=Math.Max(DesktopUi.Px(list,98),available*28/100);
            list.Columns[0].Width=Math.Max(DesktopUi.Px(list,110),available-list.Columns[1].Width-list.Columns[2].Width-list.Columns[3].Width);
        };
        return list;
    }

    private Control BuildPane(string title, Label path, ListView list,
        params (string Text, Action Click)[] actions)
    {
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3,
            ColumnCount = 1, BackColor = DesktopUi.Panel, Padding = new Padding(9) };
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        frame.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.Controls.Add(new Label {
            Text = title, Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            ForeColor = DesktopUi.Ink, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,AutoSize=true };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        bar.RowStyles.Add(new RowStyle(SizeType.Absolute,DesktopUi.Px(this,27)));
        bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bar.Controls.Add(path, 0, 0);
        var commands = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true, Dock = DockStyle.Fill };
        foreach (var action in actions)
        {
            var button = MakeButton(action.Text);
            button.Width = action.Text.Length > 7 ? 77 : 62;
            button.Height = 29;
            button.Margin = new Padding(2);
            button.Click += (_, _) => action.Click();
            commands.Controls.Add(button);
            _navigation.Add(button);
        }
        bar.Controls.Add(commands, 0, 1);
        frame.Controls.Add(bar, 0, 1);
        frame.Controls.Add(list, 0, 2);
        return frame;
    }

    private sealed record LocalEntry(string FullPath, bool IsDirectory, long Size);
    private sealed record RetryEntry(bool Upload, string LocalPath, string RemotePath);

    private sealed class EntryComparer(int column, bool descending) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (ListViewItem)x!;
            var b = (ListViewItem)y!;
            int value;
            if (column == 2)
            {
                long sizeA = a.Tag is LocalEntry la ? la.Size :
                    a.Tag is LabRemoteFileItem ra ? ra.Size : 0;
                long sizeB = b.Tag is LocalEntry lb ? lb.Size :
                    b.Tag is LabRemoteFileItem rb ? rb.Size : 0;
                value = sizeA.CompareTo(sizeB);
            }
            else
                value = string.Compare(a.SubItems[column].Text, b.SubItems[column].Text,
                    StringComparison.CurrentCultureIgnoreCase);
            if (value == 0) value = string.Compare(a.Text, b.Text,
                StringComparison.CurrentCultureIgnoreCase);
            return descending ? -value : value;
        }
    }

    private void RefreshActions()
    {
        bool editable = !_busy && _isController();
        foreach (Button b in _actions) b.Enabled = editable;
        _pasteRemoteButton.Enabled = editable && _copiedRemoteFile is not null;
        foreach (Button b in _navigation) b.Enabled = !_busy;
        _cancelButton.Enabled = _busy;
        _pauseButton.Enabled = _busy && _isController();
    }

    private void SetStatus(string text) => _status.Text = text;

    private void RecordOutcome(string direction, string path, bool success, string detail,
        RetryEntry? retry = null)
    {
        if (success) _succeeded++;
        else _failed++;
        var row = new ListViewItem(success ? "PASS" : "FAILED") {
            ForeColor = success ? Color.FromArgb(23, 106, 67) : Color.FromArgb(176, 48, 48),
            Tag = success ? null : retry
        };
        row.SubItems.Add(direction);
        row.SubItems.Add(path);
        row.SubItems.Add(detail);
        _history.Items.Insert(0, row);
        if (_history.Items.Count > 500) _history.Items.RemoveAt(_history.Items.Count - 1);
        _metrics.Text = "Successful operations: " + _succeeded +
            "   |   Failed / skipped operations: " + _failed;
    }

    private async Task TransferOneAsync(bool upload, string localPath, string remotePath,
        CancellationToken stop)
    {
        string direction = upload ? "Upload" : "Download";
        string display = upload ? localPath : remotePath;
        try
        {
            if (upload) await _upload(localPath, remotePath, stop);
            else await _download(remotePath, localPath, stop);
            RecordOutcome(direction, display, true, "Server approved; SHA-256 verified.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException)
        {
            RecordOutcome(direction, display, false, ex.Message,
                new RetryEntry(upload, localPath, remotePath));
            // Continue independent files, but stop immediately on disconnect.
            if (stop.IsCancellationRequested || !_isController()) throw;
        }
    }

    private async Task RetrySelectedAsync()
    {
        if (_busy || !_isController()) return;
        if (_history.SelectedItems.Count != 1 ||
            _history.SelectedItems[0].Tag is not RetryEntry failed)
        {
            SetStatus("Select a FAILED file entry in the transfer history first.");
            return;
        }
        if (MessageBox.Show(this,
            "Retry this failed " + (failed.Upload ? "upload" : "download") +
            " from the beginning? Server approval is required again.\n\n" +
            (failed.Upload ? failed.LocalPath : failed.RemotePath),
            "Retry file", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await ExecuteAsync(ct => TransferOneAsync(
            failed.Upload, failed.LocalPath, failed.RemotePath, ct));
        if (_isController())
        {
            if (failed.Upload)
                await ExecuteAsync(ct => BrowseRemoteAsync(_remoteFolder, ct));
            else RefreshLocal();
        }
    }

    private void ChooseDrive()
    {
        using var menu = new ContextMenuStrip();
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives().Where(d => d.IsReady))
            {
                string path = drive.RootDirectory.FullName;
                menu.Items.Add(path + "  (" + drive.DriveType + ")", null, (_, _) =>
                {
                    _localFolder = path;
                    RefreshLocal();
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Unable to list local drives: " + ex.Message);
            return;
        }
        if (menu.Items.Count == 0) { SetStatus("No accessible local drives."); return; }
        menu.Show(_localList, new Point(10, 10));
    }

    private void ChooseLocalFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Local folder to browse",
            SelectedPath = Directory.Exists(_localFolder) ? _localFolder : "" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _localFolder = dialog.SelectedPath;
        RefreshLocal();
    }

    private void GoLocalUp()
    {
        var parent = Directory.GetParent(_localFolder);
        if (parent is null) return;
        _localFolder = parent.FullName;
        RefreshLocal();
    }

    // A context menu provides the same basic local-file tools as TightVNC.
    // It never accesses the remote Server or bypasses Server-side consent.
    private void InstallLocalContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("New local folder...", null, (_, _) => EditLocal("CreateFolder"));
        menu.Items.Add("Rename selected local entry...", null, (_, _) => EditLocal("Rename"));
        menu.Items.Add("Delete selected local entry...", null, (_, _) => EditLocal("Delete"));
        _localList.ContextMenuStrip = menu;
    }

    private void EditLocal(string operation)
    {
        if (_busy) { SetStatus("Complete the current transfer first."); return; }
        try
        {
            if (operation == "CreateFolder")
            {
                string? name = PromptName("New local folder", "");
                if (name is null) return;
                string folder = Path.Combine(_localFolder, name);
                if (File.Exists(folder) || Directory.Exists(folder))
                    throw new IOException("A local file or folder already uses that name.");
                Directory.CreateDirectory(folder);
                SetStatus("Created local folder: " + name);
            }
            else
            {
                if (_localList.SelectedItems.Count != 1 ||
                    _localList.SelectedItems[0].Tag is not LocalEntry selection)
                    throw new InvalidDataException("Select exactly one local file or folder.");
                if ((File.GetAttributes(selection.FullPath) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Linked local entries cannot be changed.");
                if (operation == "Rename")
                {
                    string original = Path.GetFileName(selection.FullPath);
                    string? name = PromptName("Rename local entry", original);
                    if (name is null || name == original) return;
                    string target = Path.Combine(_localFolder, name);
                    if (File.Exists(target) || Directory.Exists(target))
                        throw new IOException("A local file or folder already uses that name.");
                    if (selection.IsDirectory) Directory.Move(selection.FullPath, target);
                    else File.Move(selection.FullPath, target);
                    SetStatus("Renamed local entry: " + name);
                }
                else
                {
                    if (MessageBox.Show(this,
                        "Permanently delete this local " + (selection.IsDirectory ? "EMPTY folder" : "file") +
                        "? This cannot be undone.\n\n" + selection.FullPath,
                        "Delete local entry", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                        != DialogResult.Yes) return;
                    if (selection.IsDirectory) Directory.Delete(selection.FullPath, recursive: false);
                    else File.Delete(selection.FullPath);
                    SetStatus("Deleted local entry: " + Path.GetFileName(selection.FullPath));
                }
            }
            RefreshLocal();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException)
        { SetStatus("Local file action failed: " + ex.Message); }
    }

    private void RefreshLocal()
    {
        _localPath.Text = _localFolder;
        _localList.BeginUpdate();
        try
        {
            _localList.Items.Clear();
            var visiblePaths = Directory.EnumerateFileSystemEntries(_localFolder)
                .Take(LabRemoteFileWire.MaxFolderEntries + 1).ToArray();
            if (visiblePaths.Length > LabRemoteFileWire.MaxFolderEntries)
                throw new InvalidDataException("Local folder has over 10000 entries; select a narrower folder.");
            var entries = visiblePaths
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => (info.Attributes & FileAttributes.Directory) != 0)
                .ThenBy(info => info.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var info in entries)
            {
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                bool folder = (info.Attributes & FileAttributes.Directory) != 0;
                var row = new ListViewItem(info.Name) {
                    Tag = new LocalEntry(info.FullName, folder, folder ? 0 : info.Length)
                };
                row.SubItems.Add(folder ? "Folder" : "File");
                row.SubItems.Add(folder ? "" : FormatSize(info.Length));
                row.SubItems.Add(info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                if (folder) row.ForeColor = Color.FromArgb(35, 100, 165);
                _localList.Items.Add(row);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { SetStatus("Unable to view local folder: " + ex.Message); }
        finally { _localList.EndUpdate(); }
    }

    private static string FormatSize(long bytes) =>
        bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024 ?
            (bytes / 1024.0).ToString("N1") + " KB" :
            bytes < 1024L * 1024 * 1024 ?
            (bytes / (1024.0 * 1024)).ToString("N1") + " MB" :
            (bytes / (1024.0 * 1024 * 1024)).ToString("N2") + " GB";

    private async Task<LabRemoteFileReply> CommandAsync(string action, string path,
        string newName, CancellationToken stop)
    {
        if (!_isController()) throw new UnauthorizedAccessException("Controller access required.");
        var reply = await _remote(action, path, newName, 0, stop);
        if (!reply.Success)
            throw new InvalidOperationException(reply.Error.Length > 0 ? reply.Error :
                "Server rejected the remote file operation.");
        await BrowseRemoteAsync(reply.Path, stop);
        SetStatus("Server approved and completed: " + action + ".");
        return reply;
    }

    private async Task BrowseRemoteAsync(string relative, CancellationToken stop)
    {
        SetStatus("Loading remote folder / waiting for Server file policy. If prompted, approve locally within 45 seconds.");
        var reply = await ReadAllRemoteAsync(relative, stop);
        _remoteFolder = reply.Path;
        DisplayRemote(reply);
        SetStatus("Remote folder loaded completely: " + reply.Items.Length + " entries.");
    }

    private async Task<LabRemoteFileReply> ReadAllRemoteAsync(
        string relative, CancellationToken stop)
    {
        var items = new List<LabRemoteFileItem>();
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int offset = 0;
        int? expectedCount = null;
        LabRemoteFileReply? last = null;
        do
        {
            stop.ThrowIfCancellationRequested();
            var page = await _remote("List", relative, "", offset, stop);
            if (!page.Success)
                throw new InvalidOperationException(page.Error);
            if (!string.Equals(page.Path, relative, StringComparison.Ordinal))
                throw new InvalidDataException("Server returned an unrelated remote folder.");
            if (expectedCount.HasValue && page.TotalCount != expectedCount.Value)
                throw new InvalidDataException("Remote folder changed during paged listing; refresh.");
            expectedCount ??= page.TotalCount;
            foreach (var item in page.Items)
            {
                if (!uniqueNames.Add(item.Name))
                    throw new InvalidDataException("Remote folder changed during paged listing; duplicate.");
                items.Add(item);
            }
            if (items.Count > LabRemoteFileWire.MaxFolderEntries)
                throw new InvalidDataException("Remote folder exceeds 10000 entries.");
            if (page.HasMore &&
                (page.NextOffset != offset + page.Items.Length || page.NextOffset <= offset))
                throw new InvalidDataException("Invalid remote listing cursor.");
            offset = page.NextOffset;
            last = page;
        } while (last.HasMore);
        if (expectedCount > 0 && items.Count != expectedCount)
            throw new InvalidDataException("Remote folder changed during paged listing; refresh.");
        return last! with { Items = items.ToArray(), NextOffset = 0, HasMore = false };
    }

    private void DisplayRemote(LabRemoteFileReply reply)
    {
        _remotePathLabel.Text = "Shared" + (reply.Path.Length > 0 ? "/" + reply.Path : "");
        _remoteList.BeginUpdate();
        try
        {
            _remoteList.Items.Clear();
            foreach (var entry in reply.Items)
            {
                var row = new ListViewItem(entry.Name) { Tag = entry };
                row.SubItems.Add(entry.IsDirectory ? "Folder" : "File");
                row.SubItems.Add(entry.IsDirectory ? "" : FormatSize(entry.Size));
                row.SubItems.Add(entry.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                if (entry.IsDirectory) row.ForeColor = Color.FromArgb(35, 100, 165);
                _remoteList.Items.Add(row);
            }
            // All available pages are validated before presenting a complete list;
            // never silently show a truncated remote folder.
        }
        finally { _remoteList.EndUpdate(); }
    }

    private LabRemoteFileItem? SelectedRemote()
    {
        if (_remoteList.SelectedItems.Count == 1)
            return _remoteList.SelectedItems[0].Tag as LabRemoteFileItem;
        SetStatus("Select exactly one remote file or folder.");
        return null;
    }

    private static string Join(string parent, string name) =>
        parent.Length == 0 ? name : parent + "/" + name;

    private static string ParentRemote(string relative) =>
        relative.Length == 0 ? "" : relative.Contains('/') ?
            relative[..relative.LastIndexOf('/')] : "";

    private async Task ExecuteAsync(Func<CancellationToken, Task> work)
    {
        if (_busy) return;
        _busy = true;
        _operation = new CancellationTokenSource();
        _progress.Style = ProgressBarStyle.Marquee;
        RefreshActions();
        try
        {
            await work(_operation.Token);
        }
        catch (OperationCanceledException) { SetStatus("Operation cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException or TimeoutException or
            System.Security.Authentication.AuthenticationException)
        { SetStatus("Operation failed: " + ex.Message); }
        finally
        {
            _operation.Dispose();
            _operation = null;
            _busy = false;
            _paused = false;
            _pauseButton.Text = "Pause";
            _progress.Style = ProgressBarStyle.Continuous;
            RefreshActions();
        }
    }

    private const int MaxBatchEntries = 128;
    private const long MaxBatchBytes = 8L * 1024 * 1024 * 1024;

    // Preflight everything before the first Server mutation; never claim a
    // complete folder transfer when links, depth, item or byte limits are hit.
    private static void CheckLocalTree(string path, int depth, CancellationToken stop,
        ref int entries, ref long bytes)
    {
        stop.ThrowIfCancellationRequested();
        if (++entries > MaxBatchEntries) throw new InvalidDataException("Batch exceeds 128 files/folders.");
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked local folders or files cannot be transferred.");
        LabFileTransfer.SafeFileName(Path.GetFileName(path));
        if ((attrs & FileAttributes.Directory) != 0)
        {
            if (depth >= 8) throw new InvalidDataException("Folder depth exceeds 8.");
            foreach (var child in Directory.EnumerateFileSystemEntries(path))
                CheckLocalTree(child, depth + 1, stop, ref entries, ref bytes);
        }
        else
        {
            long size = new FileInfo(path).Length;
            if (size > LabFileTransfer.MaxFileBytes)
                throw new InvalidDataException("A file exceeds the 4 GiB per-file limit.");
            bytes = checked(bytes + size);
            if (bytes > MaxBatchBytes)
                throw new InvalidDataException("Batch exceeds 8 GiB.");
        }
    }

    private async Task<(int Entries, long Bytes)> CheckRemoteTreeAsync(
        string remotePath, int depth, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (depth > 8) throw new InvalidDataException("Remote folder depth exceeds 8.");
        var listing = await ReadAllRemoteAsync(remotePath, stop);
        if (!listing.Success) throw new InvalidOperationException(listing.Error);
        int count = 1; long total = 0;
        foreach (var item in listing.Items)
        {
            if (item.IsDirectory)
            {
                var nested = await CheckRemoteTreeAsync(Join(remotePath, item.Name), depth + 1, stop);
                count += nested.Entries;
                total += nested.Bytes;
            }
            else
            {
                count++; total += item.Size;
                if (item.Size > LabFileTransfer.MaxFileBytes)
                    throw new InvalidDataException("A remote file exceeds 4 GiB.");
            }
            if (count > MaxBatchEntries || total > MaxBatchBytes)
                throw new InvalidDataException("Batch exceeds 128 entries or 8 GiB.");
        }
        return (count, total);
    }

    private Task UploadSelectedAsync(CancellationToken stop) =>
        UploadPathsAsync(_localList.SelectedItems.Cast<ListViewItem>()
            .Select(row => row.Tag as LocalEntry)
            .Where(entry => entry is not null)
            .Select(entry => entry!.FullPath).ToArray(), stop);

    private async Task UploadPathsAsync(string[] selected, CancellationToken stop)
    {
        if (selected.Length == 0)
            throw new InvalidOperationException("Select local files or folders first.");
        if (selected.Length > MaxBatchEntries)
            throw new InvalidDataException("Batch exceeds 128 files/folders.");
        int planned = 0; long totalBytes = 0;
        foreach (var selectedEntry in selected)
            CheckLocalTree(selectedEntry, 0, stop, ref planned, ref totalBytes);
        int sentEntries = 0;
        int beforeSuccess = _succeeded, beforeFailed = _failed;
        string startingRemoteFolder = _remoteFolder;
        SetStatus("Uploading up to " + planned + " entries (" + FormatSize(totalBytes) +"). Server approval is required per change.");
        foreach (var item in selected)
        {
            stop.ThrowIfCancellationRequested();
            if (Directory.Exists(item))
                await UploadFolderAsync(item, startingRemoteFolder, 0, stop, () => ++sentEntries);
            else
            {
                if (++sentEntries > MaxBatchEntries)
                    throw new InvalidDataException("Batch limit: 128 entries.");
                await TransferOneAsync(true, item, startingRemoteFolder, stop);
            }
        }
        await BrowseRemoteAsync(startingRemoteFolder, stop);
        int succeeded = _succeeded - beforeSuccess, failed = _failed - beforeFailed;
        SetStatus("Upload finished: " + succeeded + " succeeded, " + failed +
            " failed/skipped (" + sentEntries + " entries visited). " +
            (failed == 0 ? "All confirmed." : "Review the transfer history below."));
    }

    private async Task UploadFolderAsync(string source, string remoteParent, int depth,
        CancellationToken stop, Func<int> count)
    {
        if (depth >= 8) throw new InvalidDataException("Folder depth limited to 8.");
        if (count() > MaxBatchEntries) throw new InvalidDataException("Batch exceeds 128 files/folders.");
        var info = new DirectoryInfo(source);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked or missing local folder.");
        string name = LabFileTransfer.SafeFileName(info.Name);
        try
        {
            await CommandAsync("CreateFolder", remoteParent, name, stop);
            RecordOutcome("Upload folder", source, true, "Created on Server.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException)
        {
            RecordOutcome("Upload folder", source, false,
                ex.Message + " The entire subtree was skipped.");
            if (stop.IsCancellationRequested || !_isController()) throw;
            return;
        }
        string remoteChild = Join(remoteParent, name);
        foreach (var file in info.EnumerateFileSystemInfos())
        {
            stop.ThrowIfCancellationRequested();
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked local file or folder cannot be transferred.");
            if (file is DirectoryInfo)
                await UploadFolderAsync(file.FullName, remoteChild, depth + 1, stop, count);
            else
            {
                if (count() > MaxBatchEntries) throw new InvalidDataException("Batch exceeds 128 files/folders.");
                await TransferOneAsync(true, file.FullName, remoteChild, stop);
            }
        }
    }

    private async Task DownloadSelectedAsync(CancellationToken stop)
    {
        var selected = _remoteList.SelectedItems.Cast<ListViewItem>()
            .Select(row => row.Tag as LabRemoteFileItem).Where(item => item is not null).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("Select remote files or folders first.");
        int plannedEntries = 0; long plannedBytes = 0;
        foreach (var candidate in selected)
        {
            stop.ThrowIfCancellationRequested();
            if (candidate!.IsDirectory)
            {
                var plan = await CheckRemoteTreeAsync(Join(_remoteFolder, candidate.Name), 1, stop);
                plannedEntries += plan.Entries; plannedBytes += plan.Bytes;
            }
            else
            {
                plannedEntries++; plannedBytes += candidate.Size;
                if (candidate.Size > LabFileTransfer.MaxFileBytes)
                    throw new InvalidDataException("Remote file exceeds 4 GiB.");
            }
            if (plannedEntries > MaxBatchEntries || plannedBytes > MaxBatchBytes)
                throw new InvalidDataException("Batch exceeds 128 entries or 8 GiB.");
        }
        SetStatus("Downloading up to " + plannedEntries + " entries (" + FormatSize(plannedBytes) +").");
        int beforeSuccess = _succeeded, beforeFailed = _failed;
        int count = 0;
        foreach (var item in selected)
        {
            stop.ThrowIfCancellationRequested();
            var remotePath = Join(_remoteFolder, item!.Name);
            if (item.IsDirectory)
            {
                string localPath = Path.Combine(_localFolder, item.Name);
                if (File.Exists(localPath) || (Directory.Exists(localPath) &&
                    (File.GetAttributes(localPath) & FileAttributes.ReparsePoint) != 0))
                    throw new InvalidDataException("Local destination is an existing link or file.");
                Directory.CreateDirectory(localPath);
                await DownloadFolderAsync(remotePath, localPath, 1, stop, () => ++count);
            }
            else
            {
                if (++count > MaxBatchEntries) throw new InvalidDataException("Batch exceeds 128 files/folders.");
                await TransferOneAsync(false, _localFolder, remotePath, stop);
            }
        }
        RefreshLocal();
        int succeeded = _succeeded - beforeSuccess, failed = _failed - beforeFailed;
        SetStatus("Download finished: " + succeeded + " succeeded, " + failed +
            " failed/skipped (" + count + " entries visited). " +
            (failed == 0 ? "All confirmed." : "Review the transfer history below."));
    }

    private async Task DownloadFolderAsync(string remotePath, string localPath, int depth,
        CancellationToken stop, Func<int> count)
    {
        if (depth > 8) throw new InvalidDataException("Folder depth limited to 8.");
        if (count() > MaxBatchEntries) throw new InvalidDataException("Batch exceeds 128 files/folders.");
        RecordOutcome("Download folder", remotePath, true, "Local destination folder created.");
        var reply = await ReadAllRemoteAsync(remotePath, stop);
        if (!reply.Success) throw new InvalidOperationException(reply.Error);
        foreach (var entry in reply.Items)
        {
            stop.ThrowIfCancellationRequested();
            string remoteChild = Join(remotePath, entry.Name);
            if (entry.IsDirectory)
            {
                string localChild = Path.Combine(localPath, entry.Name);
                if (File.Exists(localChild) || (Directory.Exists(localChild) &&
                    (File.GetAttributes(localChild) & FileAttributes.ReparsePoint) != 0))
                    throw new InvalidDataException("Local destination contains a link or file.");
                Directory.CreateDirectory(localChild);
                await DownloadFolderAsync(remoteChild, localChild, depth + 1, stop, count);
            }
            else
            {
                if (count() > MaxBatchEntries) throw new InvalidDataException("Batch exceeds 128 files/folders.");
                await TransferOneAsync(false, localPath, remoteChild, stop);
            }
        }
    }

    private string? PromptName(string title, string original)
    {
        using var form = new Form { Text = title, Width = 440, Height = 185,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false };
        var field = new TextBox { Dock = DockStyle.Top, Text = original, Margin = new Padding(14) };
        var okay = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 43,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 3, 10, 3) };
        buttons.Controls.Add(okay);
        buttons.Controls.Add(cancel);
        form.Controls.Add(field);
        form.Controls.Add(buttons);
        form.AcceptButton = okay;
        form.CancelButton = cancel;
        if (form.ShowDialog(this) != DialogResult.OK) return null;
        return LabFileTransfer.SafeFileName(field.Text);
    }

    private void CancelTransfer()
    {
        if (!_busy) return;
        if (MessageBox.Show(this,
            "Cancel this transfer and disconnect the Viewer?\n" +
            "An incomplete file can be retained as a hidden partial for up to 24 hours " +
            "for a verified retry. It never becomes a completed file before SHA-256 succeeds.",
            "Cancel transfer", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _operation?.Cancel();
        _disconnect(); // Incomplete resumable files remain hidden and time-bounded.
        SetStatus("Transfer canceled; disconnected. Verified-prefix retry remains available.");
    }
}
