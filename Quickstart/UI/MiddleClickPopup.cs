namespace Quickstart.UI;

using Quickstart.Core;
using Quickstart.Utils;

/// <summary>Middle-button layout and navigation for the local search window.</summary>
public sealed partial class FileSearchPopup
{
    private readonly bool _compact;
    private Button? _recent;
    private RecentFolderMenu? _recentMenu;
    private WindowsRecentFolders? _recentSource;
    private bool _loadingOlder;
    private readonly List<FolderDirectory> _olderFolders = [];
    private Font? _recentNameFont;
    private Task<IReadOnlyList<FolderDirectory>>? _recentRead;
    private long _recentReadAt;
    private IReadOnlyList<FolderDirectory>? _displayedFolders;
    private (int Width, int Dpi, Font Font) _recentMetrics;
    private int _recentRequest;
    private bool _recentPending;
    private FilePreviewPopup? _standalonePreview;
    private Point _anchor;
    private bool _dragged;
    private bool _moving;
    private int _metricsDpi;
    private sealed record PreviewReturn(SearchView View, SearchView? Search, SearchView[] History,
        Point Anchor, bool Dragged, int Session, bool WasExpanded);
    private PreviewReturn? _returnFromPreview;

    private bool MiddleExpanded => _folder != null || (!_query.Composing && !string.IsNullOrWhiteSpace(_query.Text));

    private async Task<FileSearchPage> SearchIndexAsync(uint sort, string? selection, Func<bool> current, CancellationToken token)
    {
        var query = _query.Text.Trim();
        var ranking = _ranking;
        var offset = _offset;
        var limit = ranking == null ? EverythingIpcProtocol.PageSize : EverythingIpcProtocol.RankingWindow;
        var start = offset / (uint)limit * (uint)limit;
        // Rank a bounded window once, then slice it into ordinary pages. Re-sorting each
        // page against live preview history would duplicate or skip files on Back.
        async Task<FileSearchPage> ReadIndexAsync()
        {
            var window = _rankedWindow;
            if (ranking == null || window?.Offset != start)
            {
                window = await _client.SearchAsync(_config.Config.EverythingPath, EffectiveQuery, start,
                    ranking == null ? sort : 14u, token, retry =>
                    {
                        if (current()) _status.Text = $"Everything 查询超时，正在自动重试（{retry}/2）…";
                    }, limit);
                if (ranking == null) return window;
                var sorted = await Task.Run(() => ranking.Order(window.Items).ToArray(), token);
                token.ThrowIfCancellationRequested();
                window = window with { Items = sorted };
                if (current()) _rankedWindow = window;
            }
            return new FileSearchPage(window.Total, offset, window.Items.Skip((int)(offset - start))
                .Take(EverythingIpcProtocol.PageSize).ToArray());
        }
        var indexed = ReadIndexAsync();
        if (!_compact || _offset != 0 || _sort.SelectedIndex != 0 || _filter.SelectedIndex == 2 || !ApplicationShortcuts.IsNameQuery(query))
            return await indexed;

        // Let a valid launcher open immediately even when the Everything server is still starting.
        async Task<ApplicationShortcuts.Match[]> FindLaunchersAsync()
        {
            var matches = await ApplicationShortcuts.FindAsync(query, null, token);
            if (current() && matches.Length > 0)
            {
                _promoted = ApplicationShortcuts.Rank(matches);
                ShowPage(new FileSearchPage(0, 0, []), selection);
                _page = null; // Returning before IPC completes resumes the file query.
                _status.Text = "正在搜索文件…";
            }
            return matches;
        }

        var launchers = FindLaunchersAsync();
        await Task.WhenAll(indexed, launchers);
        token.ThrowIfCancellationRequested();
        var page = await indexed;
        var standard = await launchers;
        var extra = (_rankedWindow ?? page).Items.Where(i => !i.IsFolder && Path.GetExtension(i.FullPath).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                && !i.FullPath.Contains(@"\Microsoft\Windows\Recent\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => Path.GetFileNameWithoutExtension(i.Name).Equals(query, StringComparison.OrdinalIgnoreCase))
            .Select(i => i.FullPath).Except(standard.Select(i => i.Link.FullPath), StringComparer.OrdinalIgnoreCase).Take(32).ToArray();
        if (extra.Length > 0)
        {
            var matches = await ApplicationShortcuts.FindAsync(query, extra, token);
            if (current()) _promoted = ApplicationShortcuts.Rank(standard.Concat(matches));
        }
        return page;
    }

    private void ConfigureMiddleSearch()
    {
        MinimumSize = Size.Empty;
        _query.ShowFocusedPlaceholder = true;
        _top.BackColor = UiTheme.Card;
        _debounce.Interval = 35;
        foreach (var surface in new Control[] { _query.Parent!, _top, _layout })
            EnableSearchDrag(surface);
        _toolTip.SetToolTip(_query.Parent!, "拖动搜索窗口");
        _header.Visible = _filter.Visible = _sort.Visible = _previewEnabled.Visible = _external.Visible = false;
        _recentMenu = new RecentFolderMenu();
        _recentMenu.NearEnd += LoadOlderFolders;
        _recentMenu.Closed += (_, e) =>
        {
            if (Visible && e.CloseReason == ToolStripDropDownCloseReason.Keyboard) _query.Focus();
        };
        VisibleChanged += (_, _) => { if (!Visible) CancelRecentMenu(); };
        _query.TextChanged += (_, _) => CancelRecentMenu();
        _recent = new RoundedButton
        {
            Text = "最近目录", AccessibleName = "最近目录", Dock = DockStyle.Fill,
            CornerRadius = FormStyler.StandardCornerRadius, NormalBackColor = UiTheme.Card,
            NormalBorderColor = UiTheme.Border, HoverBorderColor = UiTheme.AccentMuted,
            PressedBorderColor = UiTheme.AccentMuted, HoverBackColor = UiTheme.ButtonHoverFill,
            PressedBackColor = UiTheme.ButtonPressedFill
        };
        UiTheme.StyleFlatButton(_recent, UiTheme.Card);
        _top.ColumnCount = 5;
        _top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _top.Controls.Add(_recent, 4, 0);
        _recent.Cursor = _results.Cursor = _footer.Cursor = _navigation.Cursor = Cursors.Default;
        _recent.Click += async (_, _) => await ShowRecentFoldersAsync();
        Deactivate += (_, _) =>
        {
            if (!Disposing && !IsDisposed && Visible && !_draggingOut && !_recentMenu.Visible && !_menu.Visible && !_query.Composing
                && !_previewExpanded) Hide();
        };
    }

    private void EnableSearchDrag(Control surface)
    {
        surface.Cursor = Cursors.SizeAll;
        PointF offset = default;
        surface.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Clicks != 1) return;
            if (surface == _query.Parent && e.X < _query.Left)
            {
                _query.Focus();
                return;
            }
            var point = surface.PointToScreen(e.Location);
            offset = new PointF((point.X - Left) * 96f / DeviceDpi, (point.Y - Top) * 96f / DeviceDpi);
            surface.Capture = true;
            _moving = surface.Capture;
        };
        surface.MouseMove += (_, e) =>
        {
            if (!_moving || !surface.Capture) return;
            var point = surface.PointToScreen(e.Location);
            var screen = Screen.FromPoint(point);
            var area = screen.WorkingArea;
            var dpi = UiScaleHelper.GetDpiForScreen(screen);
            var left = point.X - (int)Math.Round(offset.X * dpi / 96);
            var top = point.Y - (int)Math.Round(offset.Y * dpi / 96);
            Location = new Point(Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - Width)),
                Math.Clamp(top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        };
        surface.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) surface.Capture = false; };
        surface.MouseCaptureChanged += (_, _) =>
        {
            if (!_moving || surface.Capture) return;
            _moving = false;
            _dragged = true;
            _anchor = new Point(Left + Math.Min(S(760), Screen.FromControl(this).WorkingArea.Width) / 2, Top + S(21));
            FitMiddleSearch();
        };
    }

    private void ApplyMiddleLayout()
    {
        if (_metricsDpi == DeviceDpi) return;
        _metricsDpi = DeviceDpi;
        Padding = new Padding(S(5), S(2), S(5), S(2));
        _recent!.AutoSize = false;
        StyleTextButton(_previous);
        StyleTextButton(_next);
        foreach (var button in new[] { _back, _up }) button.Size = new Size(S(32), S(32));
        StyleTextButton(_returnToSearch);
        _layout.Padding = Padding.Empty;
        _top.Margin = Padding.Empty;
        _recent!.Margin = new Padding(S(4), 0, 0, 0);
        _recent.Width = S(78);
        _footer.Margin = new Padding(S(10), 0, S(4), 0);
        _layout.RowStyles[0].Height = 0;
        _layout.RowStyles[2].Height = S(42);
        FitMiddleSearch();
    }

    internal void ShowMiddleSearch(Point anchor, IntPtr source)
    {
        _anchor = anchor;
        _dragged = false;
        var screen = Screen.FromPoint(anchor);
        if (Screen.FromControl(this).DeviceName != screen.DeviceName)
            UiScaleHelper.MoveIntoWorkingArea(this, screen);
        ShowSearch("", source, detectDialog: true);
    }

    internal void FitMiddleSearch()
    {
        if (!_compact || !_layoutReady || _moving) return;
        var expanded = MiddleExpanded;
        var dialogVisible = expanded && _dialogTarget != null;
        var footerHeight = expanded ? S(38) : 0;
        var changeRows = _layout.RowStyles[5].Height != footerHeight || (Visible && (expanded != _contentHost.Visible || dialogVisible != _dialogMode.Visible));
        if (changeRows)
        {
            _layout.SuspendLayout();
            _contentHost.Visible = _footer.Visible = expanded;
            _dialogMode.Visible = dialogVisible;
            _layout.RowStyles[5].Height = footerHeight;
        }
        var area = Screen.FromPoint(_anchor).WorkingArea;
        var idleWidth = Math.Min(S(760), area.Width);
        var expandedWidth = _previewExpanded
            ? Math.Clamp((int)(area.Width * .82), S(1040), S(1420))
            : Math.Clamp((int)(area.Width * .68), S(900), S(1320));
        var expandedHeight = _previewExpanded
            ? Math.Min(Math.Clamp((int)(area.Height * .74), S(540), S(860)), area.Height)
            : Math.Min(Math.Clamp((int)(area.Height * .48), S(340), S(600)), area.Height);
        var width = expanded ? Math.Min(expandedWidth, area.Width) : idleWidth;
        var height = expanded ? expandedHeight : Math.Min(S(42) + Padding.Vertical, area.Height);
        // Reserve expansion space so typing near the bottom never moves the caret.
        var left = Math.Clamp(_anchor.X - idleWidth / 2, area.Left, area.Right - width);
        var top = Math.Clamp(_anchor.Y - S(21), area.Top, area.Bottom - (_dragged ? height : expandedHeight));
        var bounds = new Rectangle(left, top, width, height);
        if (Bounds != bounds) Bounds = bounds;
        if (changeRows) _layout.ResumeLayout(true);
    }

    private void RememberPreviewSearch() =>
        _returnFromPreview = new(CaptureView(), _searchView, _history.ToArray(), _anchor, _dragged, _showSession, _previewExpanded);

    private void ShowStandalonePreview()
    {
        if (!Visible || UseDialog || _detectingDialog || _dialogDetectionFailed || Selected is not { IsFolder: false } file) return;
        if (!FilePreviewPopup.CanPreviewFile(file, out var reason)) { _status.Text = reason; return; }
        RememberPreviewSearch();
        var origin = Bounds;
        var popup = EnsureStandalonePreview();
        popup.ShowFile(file.FullPath, origin);
        UpdatePreviewNavigationState();
        Hide();
    }

    private FilePreviewPopup EnsureStandalonePreview()
    {
        if (_standalonePreview == null)
        {
            _standalonePreview = new FilePreviewPopup("返回搜索结果");
            _standalonePreview.BackRequested += () => RestorePreviewSearch(force: true);
            _standalonePreview.NavigatePreviousRequested += () => StepPreview(-1);
            _standalonePreview.NavigateNextRequested += () => StepPreview(+1);
            _standalonePreview.OpenRequested += () =>
            {
                if (_returnFromPreview?.View.Selection is { } path)
                {
                    _returnFromPreview = null;
                    _standalonePreview.Hide();
                    _launcher.Open(ToEntry(new FileSearchResult(path, false, null, null)));
                }
            };
            _standalonePreview.VisibleChanged += (_, _) =>
            {
                if (!_standalonePreview.Visible && !Disposing && !IsDisposed && _returnFromPreview is { } pending)
                    BeginInvoke(() =>
                    {
                        if (ReferenceEquals(pending, _returnFromPreview)) RestorePreviewSearch(force: false);
                    });
            };
        }
        return _standalonePreview;
    }

    private void RestorePreviewSearch(bool force)
    {
        if (_returnFromPreview is not { } origin) return;
        _returnFromPreview = null;
        if (!force && origin.Session != _showSession) return;
        var retained = origin.Session == _showSession && ReferenceEquals(_page, origin.View.Page);
        _dialogProbe?.Cancel();
        _showSession++;
        _detectingDialog = _dialogDetectionFailed = false;
        _dialogDetectionError = null;
        _dialogTarget = null;
        _dialogMode.Checked = false;
        _anchor = origin.Anchor;
        _dragged = origin.Dragged;
        var view = origin.View;
        if (!retained)
        {
            _history.Clear();
            foreach (var previous in origin.History.Reverse()) _history.Push(previous);
            _searchView = origin.Search;
            CancelPendingSearch();
            ApplySearchView(view);
            if (view.Page != null)
            {
                ShowPage(view.Page, view.Selection);
                view.Scroll.Restore(_results, view.Selection);
            }
        }
        SetPreviewExpanded(origin.WasExpanded, resizeWindow: false);
        ActiveControl = _results;
        if (!Visible) Show();
        WindowActivator.TryForceForeground(Handle);
        _results.Focus();
        if (_standalonePreview is { IsDisposed: false, Visible: true })
            _standalonePreview.Hide();
        if (origin.WasExpanded && Selected is { IsFolder: false } selected)
            ShowEmbeddedPreview(selected);
        if (view.Folder != null || view.Page == null)
            _ = SearchAsync(view.Selection, keepRows: view.Folder != null && view.Page != null);
    }

    private void CancelRecentMenu()
    {
        _recentRequest++;
        _recentPending = false;
        if (_recentMenu is { IsDisposed: false, Visible: true }) _recentMenu.Close();
    }

    private async Task ShowRecentFoldersAsync()
    {
        var menu = _recentMenu!;
        if (_recentPending || menu.Visible) { CancelRecentMenu(); return; }
        var revision = ++_recentRequest;
        _recentPending = true;
        IReadOnlyList<FolderDirectory> folders;
        string? error = null;
        try
        {
            if (_recentRead == null || _recentRead.IsFaulted ||
                (_recentRead.IsCompleted && Environment.TickCount64 - _recentReadAt > 5000))
            {
                _recentReadAt = Environment.TickCount64;
                _recentSource = new WindowsRecentFolders();
                _olderFolders.Clear();
                _loadingOlder = false;
                _recentRead = _recentSource.ReadAsync();
            }
            folders = await _recentRead;
        }
        catch (Exception) { folders = []; error = "无法读取 最近目录"; }
        if (IsDisposed || revision != _recentRequest || !Visible) return;
        _recentPending = false;
        PopulateRecentFolders(folders);
        if (error != null) menu.Items[^1].Text = error;
        var anchor = new Point(Left, _top.PointToScreen(new Point(0, _top.Height)).Y + Padding.Bottom);
        var area = Screen.FromControl(this).WorkingArea;
        var below = area.Bottom - anchor.Y;
        var above = Top - area.Top;
        var up = below < S(100) && above > below;
        menu.PrepareViewport(up ? above : below, S(28));
        menu.MinimumSize = new Size(Width, 0);
        menu.MaximumSize = new Size(Width, Math.Max(S(32), up ? above : below));
        menu.Show(up ? new Point(Left, Top) : anchor,
            up ? ToolStripDropDownDirection.AboveRight : ToolStripDropDownDirection.BelowRight);
    }

    private void PopulateRecentFolders(IReadOnlyList<FolderDirectory> folders)
    {
        var menu = _recentMenu!;
        var metrics = (Width, DeviceDpi, Font);
        if (ReferenceEquals(folders, _displayedFolders) && folders.Count > 0 && metrics == _recentMetrics) return;
        _displayedFolders = folders;
        _recentMetrics = metrics;
        menu.SuspendLayout();
        try
        {
            while (menu.Items.Count > 0) menu.Items[^1].Dispose();
            menu.Font = Font;
            _recentNameFont?.Dispose();
            _recentNameFont = new Font(Font, FontStyle.Bold);
            menu.Padding = new Padding(1, 1, 1, S(5));
            var size = new Size(Math.Max(1, Width - menu.Padding.Horizontal - S(2)), S(28));
            menu.Items.Add(new RecentFolderRow(["最近目录", "上一级", "上两级"], Font, _recentNameFont, size, S(18), header: true));
            AddFolderRows(folders, size);
            AddFolderRows(_olderFolders, size);
            if (folders.Count == 0) menu.Items.Add(new ToolStripMenuItem("暂无最近目录") { Enabled = false });
        }
        finally { menu.ResumeLayout(true); }
    }

    private void AddFolderRows(IReadOnlyList<FolderDirectory> folders, Size size)
    {
        foreach (var folder in folders)
        {
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder.Path));
            var ancestor = string.IsNullOrEmpty(parent) ? "" : FolderPathLabel.ParentName(parent);
            var row = new RecentFolderRow([folder.Name, FolderPathLabel.ParentName(folder.Path), ancestor],
                Font, _recentNameFont!, size, S(18)) { AccessibleDescription = folder.Path };
            row.Click += async (_, _) => await BrowseFolderAsync(folder.Path);
            _recentMenu!.Items.Add(row);
        }
    }

    private async void LoadOlderFolders()
    {
        var source = _recentSource;
        if (_loadingOlder || source == null || !source.HasMore) return;
        _loadingOlder = true;
        try
        {
            var page = await source.ReadAsync();
            if (IsDisposed || source != _recentSource || page.Count == 0) return;
            _olderFolders.AddRange(page);
            var menu = _recentMenu!;
            menu.SuspendLayout();
            try
            {
                AddFolderRows(page, menu.Items[0].Size);
                menu.UpdatePage();
            }
            finally { menu.ResumeLayout(true); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { /* Already loaded rows remain usable. The next scroll can retry. */ }
        finally { if (source == _recentSource) _loadingOlder = false; }
    }
}
