namespace Quickstart.UI;

using System.Collections.Specialized;
using System.ComponentModel;
using Quickstart.Core;
using Quickstart.Utils;

internal sealed class RadialFolderBrowserPopup : Form
{
    private sealed record FolderView(string Folder, string Query, bool IncludeSubfolders, FileSearchPage? Page,
        ListViewport Scroll, string? Selection);
    private sealed record PreviewOrigin(FileSearchResult File, FolderView View, FolderView[] History,
        string Root, string RootName, Point Anchor);

    private readonly FileSearchIconButton _back = new(FileSearchGlyph.Back, "返回（Alt+左箭头）");
    private readonly Button _breadcrumb = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Panel _dragGrip = new() { Cursor = Cursors.SizeAll, AccessibleName = "拖动窗口" };
    private readonly SearchQueryBox _query = new() { CueText = "筛选当前文件夹", AccessibleName = "查找文件或文件夹", ShowFocusedPlaceholder = true };
    private readonly CheckBox _includeSubfolders = new() { Appearance = Appearance.Button, Text = "含子目录", TextAlign = ContentAlignment.MiddleCenter };
    private readonly BufferedListView _results = new()
    {
        View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, AccessibleName = "目录内容"
    };
    private readonly Button _previous = new() { Text = "上一页" };
    private readonly Button _next = new() { Text = "下一页" };
    private readonly OfficePreviewPane _preview = new() { Margin = Padding.Empty };
    private readonly ResultPreview _sidePreview;
    private readonly Label _status = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TableLayoutPanel _layout = new();
    private readonly TableLayoutPanel _navigation = new();
    private readonly TableLayoutPanel _search = new();
    private readonly TableLayoutPanel _footer = new();
    private readonly ContextMenuStrip _ancestors = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 55 };
    private FileSearchRanking? _ranking;
    private readonly ImageList _icons = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly List<FolderView> _history = [];
    private CancellationTokenSource? _read;
    private FileSearchPage? _page;
    private string _root = "";
    private string _rootName = "";
    private string _folder = "";
    private bool _changing;
    private bool _opening;
    private Font? _displayFont;
    private int _displayDpi;
    private PreviewOrigin? _previewOrigin;
    private FilePreviewPopup? _previewPopup;
    private Point _anchor;
    private Point? _dragOffset;
    private readonly ConfigManager _config;

    public event Action? ReturnToWheel;
    public event Action<FileSearchResult>? OpenItem;

    public RadialFolderBrowserPopup(ConfigManager config)
    {
        _config = config;
        Text = "目录浏览";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = UiTheme.Border;
        Padding = new Padding(1);
        ForeColor = UiTheme.TextPrimary;
        FormStyler.ApplyRounded(this);
        FormStyler.DisablePopupTransitions(this);

        foreach (var button in new[] { _breadcrumb, _previous, _next })
            UiTheme.StyleFlatButton(button, UiTheme.Surface);
        _breadcrumb.ForeColor = UiTheme.AccentText;
        _includeSubfolders.FlatStyle = FlatStyle.Flat;
        _includeSubfolders.FlatAppearance.BorderColor = UiTheme.Border;
        _includeSubfolders.FlatAppearance.CheckedBackColor = UiTheme.SelectionFill;
        _includeSubfolders.AccessibleName = "搜索子目录";
        _status.ForeColor = UiTheme.TextSecondary;
        _results.BackColor = UiTheme.Card;
        _results.ForeColor = UiTheme.TextPrimary;
        _results.Columns.Add("名称");
        _results.Columns.Add("相对位置");
        _results.Columns.Add("展开", 0, HorizontalAlignment.Center);
        _results.SmallImageList = _icons;
        ConfigureMenu();
        _results.Dock = DockStyle.Fill;

        ConfigureRow(_navigation, _back, _breadcrumb, _dragGrip);
        _navigation.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute);
        _navigation.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100);
        ConfigureRow(_search, new FileSearchField(_query, search: true), _includeSubfolders);
        ConfigureRow(_footer, _status, _previous, _next);

        _layout.Dock = DockStyle.Fill;
        _layout.BackColor = UiTheme.Surface;
        _layout.ColumnCount = 1;
        _layout.RowCount = 4;
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute));
        foreach (var control in new Control[] { _navigation, _search, _results, _footer })
        {
            control.Dock = DockStyle.Fill;
            _layout.Controls.Add(control, 0, _layout.Controls.Count);
        }
        Controls.Add(_layout);
        _sidePreview = new ResultPreview(this, _results, EnsurePreviewPopup(), _status, RememberPreview, ShowStandalonePreview);

        _back.Click += (_, _) => GoBack();
        _breadcrumb.Click += (_, _) => ShowAncestors();
        _dragGrip.Paint += PaintDragGrip;
        _dragGrip.MouseDown += BeginDrag;
        _dragGrip.MouseMove += MoveDrag;
        _dragGrip.MouseUp += EndDrag;
        _dragGrip.MouseCaptureChanged += (_, _) => { if (!_dragGrip.Capture) _dragOffset = null; };
        _query.TextChanged += (_, _) => ScheduleSearch();
        _query.CompositionChanged += (_, _) => ScheduleSearch(committed: !_query.Composing);
        _includeSubfolders.CheckedChanged += (_, _) => ScheduleSearch();
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = LoadAsync(); };
        _previous.Click += (_, _) => _ = LoadAsync(_page!.Offset - EverythingIpcProtocol.PageSize);
        _next.Click += (_, _) => _ = LoadAsync(_page!.Offset + EverythingIpcProtocol.PageSize);
        _results.ClientSizeChanged += (_, _) => ResizeColumns();
        _results.MouseDown += OnResultMouseDown;
        _results.MouseUp += OnResultClick;
        _results.MouseDoubleClick += OnResultDoubleClick;
        _results.KeyUp += (_, e) =>
        {
            if (e.KeyCode is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown)
                _sidePreview.Show(Selected);
        };
        Deactivate += OnBrowserDeactivate;
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
    }

    private void OnBrowserDeactivate(object? sender, EventArgs e)
    {
        if (_opening || _ancestors.Visible || _menu.Visible) return;
        if (Bounds.Contains(Cursor.Position) || _sidePreview.CheckActivation()) return;
        Hide();
    }

    private void ConfigureMenu()
    {
        UiTheme.StyleMenu(_menu);
        AddMenu("打开（Enter）", () => { if (Selected is { } result) Open(result); });
        AddMenu("打开所在位置（Ctrl+Enter）", LocateSelected);
        AddMenu("复制文件（Ctrl+C）", CopySelectedFile);
        AddMenu("复制完整路径（Ctrl+Shift+C）", CopySelectedPath);
        _menu.Opening += (_, e) => OnMenuOpening(e);
        _results.ContextMenuStrip = _menu;
    }

    private void OnMenuOpening(CancelEventArgs e)
    {
        e.Cancel = Selected == null;
        if (e.Cancel) return;
        var folder = Selected!.IsFolder;
        _menu.Items[0].Text = folder ? "进入文件夹（Enter）" : "打开（Enter）";
        _menu.Items[2].Text = folder ? "复制文件夹（Ctrl+C）" : "复制文件（Ctrl+C）";
    }

    private void AddMenu(string title, Action action) =>
        _menu.Items.Add(title, null, (_, _) => RunAction(action));

    private void RunAction(Action action)
    {
        try { action(); }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private FileSearchResult? Selected => _results.SelectedItems.Count > 0
        ? _results.SelectedItems[0].Tag as FileSearchResult
        : null;

    private void OnResultMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right) return;
        _sidePreview.Reset();
        // 右键先选中光标下的条目，避免误操作上一次选中的文件。
        _results.SelectedItems.Clear();
        if (_results.GetItemAt(e.X, e.Y) is { } item) item.Selected = true;
    }

    private void CopySelectedFile()
    {
        if (Selected is not { } result) return;
        var files = new StringCollection { result.FullPath };
        Clipboard.SetFileDropList(files);
        _status.Text = result.IsFolder ? "已复制文件夹，可粘贴到资源管理器" : "已复制文件，可粘贴到资源管理器";
    }

    private void CopySelectedPath()
    {
        if (Selected is not { } result) return;
        Clipboard.SetText(result.FullPath);
        _status.Text = "已复制完整路径";
    }

    private void LocateSelected()
    {
        if (Selected is { } result) Reveal(result);
    }

    private void Reveal(FileSearchResult result)
    {
        ProcessLauncher.OpenFileManager(result.FullPath, _config.Config.DefaultOpenWith, selectItem: true);
    }

    private static void ConfigureRow(TableLayoutPanel row, params Control[] controls)
    {
        row.ColumnCount = controls.Length;
        row.RowCount = 1;
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < controls.Length; i++)
        {
            if (i > 0) row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
            controls[i].Dock = DockStyle.Fill;
            controls[i].Margin = Padding.Empty;
            row.Controls.Add(controls[i], i, 0);
        }
    }

    public void ShowFolder(string folder, string title, Rectangle anchor)
    {
        SearchUsage.Refresh();
        _history.Clear();
        _root = folder;
        string? pathError = null;
        try
        {
            _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder)));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            pathError = ex.Message;
        }
        _rootName = title;
        SetFolder(_root);
        var screen = Screen.FromRectangle(anchor);
        UiScaleHelper.MoveIntoWorkingArea(this, screen);
        ApplyMetrics(screen, anchor.Location);
        ShowBrowser(_query);
        if (pathError == null)
        {
            _config.RecordFolderBrowserUse(_folder);
            _ = LoadAsync();
        }
        else ClearResults($"无法读取目录：{pathError}");
    }

    private void ShowBrowser(Control focus)
    {
        _opening = true;
        try
        {
            ActiveControl = focus;
            Show();
            WindowActivator.TryForceForeground(Handle);
            focus.Focus();
        }
        finally { _opening = false; }
    }

    public void RefreshDisplay()
    {
        if (Visible)
            ApplyMetrics(Screen.FromHandle(Handle), _anchor);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (Visible)
            BeginInvoke(() => { if (Visible && !IsDisposed) RefreshDisplay(); });
    }

    private void ApplyMetrics(Screen screen, Point anchor)
    {
        var dpi = UiScaleHelper.GetDpiForScreen(screen);
        int S(int value) => UiScaleHelper.Scale(value, dpi);
        var area = screen.WorkingArea;
        _anchor = anchor;
        var size = PopupScreenLayout.Fit(new Size(
            Math.Clamp((int)(area.Width * .46), S(540), S(960)),
            Math.Clamp((int)(area.Height * .66), S(430), S(820))), area.Size);
        var location = _dragOffset.HasValue ? Location : new Point(
            Math.Clamp(anchor.X, area.Left, Math.Max(area.Left, area.Right - size.Width)),
            Math.Clamp(anchor.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)));
        var bounds = new Rectangle(location, size);
        var iconSize = Math.Clamp(S(22), 16, 96);
        if (_displayDpi == dpi && Size == bounds.Size && _icons.ImageSize.Width == iconSize)
        {
            if (Location != location) Location = location;
            return;
        }
        _layout.SuspendLayout();
        if (_displayDpi != dpi)
        {
            var previousFont = _displayFont;
            _displayFont = new Font(UiTheme.FontFamily, 12f * dpi / 96f, GraphicsUnit.Pixel);
            Font = _displayFont;
            _menu.Font = _displayFont;
            previousFont?.Dispose();
            _displayDpi = dpi;
        }
        _layout.Padding = new Padding(S(8));
        _layout.RowStyles[0].Height = S(34);
        _layout.RowStyles[1].Height = S(40);
        _layout.RowStyles[3].Height = S(30);
        _navigation.ColumnStyles[0].Width = S(34);
        _navigation.ColumnStyles[2].Width = S(34);
        _search.ColumnStyles[1].Width = Math.Max(S(82), TextRenderer.MeasureText(_includeSubfolders.Text, Font).Width + S(24));
        _includeSubfolders.Margin = new Padding(S(6), 0, 0, S(5));
        _search.Controls[0].Margin = new Padding(0, 0, 0, S(5));
        _footer.ColumnStyles[1].Width = S(60);
        _footer.ColumnStyles[2].Width = S(60);
        if (_icons.ImageSize.Width != iconSize)
        {
            _icons.ImageSize = new Size(iconSize, iconSize);
            _icons.Images.Clear();
            foreach (ListViewItem row in _results.Items)
                row.ImageKey = EnsureResultIcon((FileSearchResult)row.Tag!);
        }
        Bounds = bounds;
        _layout.ResumeLayout(performLayout: true);
        ResizeColumns();
    }

    private void PaintDragGrip(object? sender, PaintEventArgs e)
    {
        var dpi = _displayDpi == 0 ? DeviceDpi : _displayDpi;
        var step = UiScaleHelper.Scale(4, dpi);
        var dot = UiScaleHelper.Scale(2, dpi);
        var x = (_dragGrip.Width - dot - step) / 2;
        var y = (_dragGrip.Height - dot - step * 2) / 2;
        using var brush = new SolidBrush(UiTheme.TextSecondary);
        for (var row = 0; row < 3; row++)
        {
            e.Graphics.FillEllipse(brush, x, y, dot, dot);
            e.Graphics.FillEllipse(brush, x + step, y, dot, dot);
            y += step;
        }
    }

    private void BeginDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var origin = _dragGrip.PointToScreen(e.Location);
        _dragOffset = new Point(origin.X - Left, origin.Y - Top);
        _dragGrip.Capture = true;
    }

    private void MoveDrag(object? sender, MouseEventArgs e)
    {
        if (_dragOffset is not { } offset) return;
        var cursor = _dragGrip.PointToScreen(e.Location);
        Location = new Point(cursor.X - offset.X, cursor.Y - offset.Y);
    }

    private void EndDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !_dragOffset.HasValue) return;
        _dragOffset = null;
        _dragGrip.Capture = false;
        _anchor = Location;
        RefreshDisplay();
    }

    private void ResizeColumns()
    {
        var width = _results.ClientSize.Width;
        if (width <= 0) return;
        var arrow = Math.Min(width / 3, UiScaleHelper.Scale(_results, 68));
        var relative = IncludeSubfolders ? Math.Min(width / 4, UiScaleHelper.Scale(_results, 230)) : 0;
        void SetWidth(int column, int value)
        {
            if (_results.Columns[column].Width != value) _results.Columns[column].Width = value;
        }
        SetWidth(0, Math.Max(0, width - arrow - relative));
        SetWidth(1, relative);
        SetWidth(2, arrow);
    }

    private bool IncludeSubfolders => _includeSubfolders.Checked && !string.IsNullOrWhiteSpace(_query.Text);

    private void ScheduleSearch(bool committed = false)
    {
        if (_changing) return;
        CancelRead();
        _ranking = null;
        if (_query.Composing) return;
        _includeSubfolders.Enabled = !string.IsNullOrWhiteSpace(_query.Text);
        if (committed) _ = LoadAsync();
        else
        {
            ClearResults("正在读取…");
            _debounce.Start();
        }
    }

    private void CancelRead()
    {
        _debounce.Stop();
        var pending = _read;
        _read = null;
        pending?.Cancel();
    }

    private async Task LoadAsync(uint offset = 0, FolderView? restore = null, bool keepRows = false)
    {
        CancelRead();
        if (!keepRows) ClearResults("正在读取…");
        var request = new CancellationTokenSource();
        _read = request;
        try
        {
            var terms = new FileSearchTerms(_query.Text);
            if (terms.Text.Length > 0) _ranking ??= SearchUsage.Snapshot(_config, terms, _folder);
            var page = await LocalFolderBrowser.ReadAsync(_folder, terms.Text, 0, offset, 1, request.Token,
                selectedPath: restore?.Selection, includeSubfolders: IncludeSubfolders,
                lastUsed: _ranking == null ? _config.GetFolderBrowserUsage() : null, ranking: _ranking);
            if (ReferenceEquals(_read, request) && Visible)
            {
                if (keepRows && page.HasSameContents(_page)) return;
                if (keepRows) restore = CaptureView(Selected?.FullPath);
                ShowPage(page);
                if (restore != null) restore.Scroll.Restore(_results, restore.Selection);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_read, request) && Visible)
                ClearResults($"无法读取目录：{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_read, request)) _read = null;
            request.Dispose();
        }
    }

    private void ClearResults(string status)
    {
        _sidePreview.Reset();
        _page = null;
        if (_results.Items.Count != 0) _results.Items.Clear();
        _previous.Visible = _next.Visible = false;
        _status.Text = status;
    }

    private void ShowPage(FileSearchPage page)
    {
        _results.BeginUpdate();
        try
        {
            _results.Items.Clear();
            foreach (var item in page.Items)
            {
                var parent = Path.GetDirectoryName(item.FullPath);
                var relative = IncludeSubfolders && parent != null ? Path.GetRelativePath(_folder, parent) : "";
                var row = new ListViewItem([item.Name, relative == "." ? "" : relative, item.IsFolder ? "›" : ""],
                    EnsureResultIcon(item))
                {
                    Tag = item, UseItemStyleForSubItems = false, ToolTipText = item.Name
                };
                row.SubItems[1].ForeColor = UiTheme.TextSecondary;
                row.SubItems[2].ForeColor = UiTheme.AccentText;
                _results.Items.Add(row);
            }
        }
        finally { _results.EndUpdate(); }
        _page = page;
        _previous.Visible = _next.Visible = page.Total > EverythingIpcProtocol.PageSize;
        _previous.Enabled = page.Offset > 0;
        _next.Enabled = page.Offset + (uint)page.Items.Count < page.Total;
        _status.Text = page.Total == 0
            ? (string.IsNullOrWhiteSpace(_query.Text) ? "此文件夹为空" : "未找到匹配项")
            : (_next.Visible ? $"{page.Offset + 1}–{page.Offset + page.Items.Count} / {page.Total}" : "");
        ResizeColumns();
        _sidePreview.WarmFor(page);
    }

    private string EnsureResultIcon(FileSearchResult item)
    {
        var extension = Path.GetExtension(item.FullPath).ToLowerInvariant();
        var key = item.IsFolder ? "folder" : "file" + extension;
        if (!_icons.Images.ContainsKey(key))
        {
            var useLargeIcon = _icons.ImageSize.Width > 24;
            var icon = item.IsFolder
                ? IconExtractor.GetIcon("folder", isDirectory: true, useLargeIcon)
                : IconExtractor.GetGenericTypeIcon(extension, useLargeIcon);
            _icons.Images.Add(key, icon ?? SystemIcons.Application);
        }
        return key;
    }

    private void SetFolder(string path, string query = "", bool includeSubfolders = false)
    {
        CancelRead();
        _ranking = null;
        _folder = path;
        _changing = true;
        _query.Text = query;
        _includeSubfolders.Checked = includeSubfolders;
        _includeSubfolders.Enabled = !string.IsNullOrWhiteSpace(query);
        _changing = false;
        _breadcrumb.Text = string.Join("  ›  ", Ancestors().Select(DisplayName));
        _breadcrumb.AccessibleName = $"{_breadcrumb.Text}，选择上级目录";
        ClearResults("");
    }

    private List<string> Ancestors()
    {
        var paths = new List<string> { _folder };
        while (!string.Equals(paths[^1], _root, StringComparison.OrdinalIgnoreCase) &&
               Path.GetDirectoryName(paths[^1]) is { } parent)
            paths.Add(parent);
        paths.Reverse();
        return paths;
    }

    private string DisplayName(string path) =>
        string.Equals(path, _root, StringComparison.OrdinalIgnoreCase) ? _rootName : Path.GetFileName(path);

    private void ShowAncestors()
    {
        _ancestors.Items.Clear();
        var paths = Ancestors();
        if (paths.Count < 2) return;
        foreach (var path in paths.Take(paths.Count - 1))
        {
            var item = _ancestors.Items.Add(DisplayName(path));
            item.Click += (_, _) =>
            {
                var index = _history.FindLastIndex(view => string.Equals(view.Folder, path, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) Restore(index);
                else EnterFolder(path);
            };
        }
        _ancestors.Show(_breadcrumb, new Point(0, _breadcrumb.Height));
    }

    private void EnterFolder(string path)
    {
        _history.Add(CaptureView(Selected?.FullPath));
        _config.RecordFolderBrowserUse(path);
        SetFolder(path);
        _ = LoadAsync();
    }

    private FolderView CaptureView(string? selection) =>
        new(_folder, _query.Text, _includeSubfolders.Checked, _page, ListViewport.Capture(_results), selection);

    private void Restore(int index)
    {
        var view = _history[index];
        _history.RemoveRange(index, _history.Count - index);
        SetFolder(view.Folder, view.Query, view.IncludeSubfolders);
        _ = LoadAsync(view.Page?.Offset ?? 0, view);
    }

    private void GoBack()
    {
        if (_history.Count > 0) Restore(_history.Count - 1);
        else { Hide(); ReturnToWheel?.Invoke(); }
    }

    private void OnResultClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Clicks > 1) return;
        var hit = _results.HitTest(e.Location);
        if (hit.Item?.Tag is not FileSearchResult result) return;
        var arrow = hit.SubItem == hit.Item.SubItems[2];
        if (result.IsFolder && !arrow && hit.SubItem != hit.Item.SubItems[0]) return;
        ActivateResult(result, arrow, reveal: Control.ModifierKeys.HasFlag(Keys.Control), open: false);
    }

    private void OnResultDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (_results.HitTest(e.Location).Item?.Tag is not FileSearchResult result) return;
        ActivateResult(result, arrow: false, reveal: Control.ModifierKeys.HasFlag(Keys.Control), open: true);
    }

    private enum ResultClick { Preview, OpenFile, OpenFolder, EnterFolder, Reveal }

    /// <summary>单击文件预览、双击用默认程序打开、Ctrl+单击定位所在文件夹。</summary>
    private static ResultClick ResolveClick(bool isFolder, bool arrow, bool reveal, bool open)
    {
        if (reveal) return ResultClick.Reveal;
        if (isFolder) return arrow ? ResultClick.EnterFolder : ResultClick.OpenFolder;
        return open ? ResultClick.OpenFile : ResultClick.Preview;
    }

    private void ActivateResult(FileSearchResult result, bool arrow, bool reveal, bool open)
    {
        switch (ResolveClick(result.IsFolder, arrow, reveal, open))
        {
            case ResultClick.Reveal: Reveal(result); break;
            case ResultClick.EnterFolder: EnterFolder(result.FullPath); break;
            case ResultClick.OpenFolder:
            case ResultClick.OpenFile: Open(result); break;
            default: _sidePreview.Show(result); break;
        }
    }

    private void RememberPreview(FileSearchResult result) =>
        _previewOrigin = new(result, CaptureView(result.FullPath), _history.ToArray(), _root, _rootName, _anchor);

    private void ShowStandalonePreview()
    {
        if (!Visible || Selected is not { IsFolder: false } result) return;
        if (!FilePreviewPopup.CanPreviewFile(result, out var reason)) { _status.Text = reason; return; }
        RememberPreview(result);
        EnsurePreviewPopup().ShowFile(result.FullPath, Bounds);
        Hide();
    }

    private FilePreviewPopup EnsurePreviewPopup()
    {
        if (_previewPopup is null || _previewPopup.IsDisposed)
        {
            _previewPopup = new FilePreviewPopup("返回目录", _preview);
            _previewPopup.OpenRequested += () => { if (_previewOrigin is { } origin) Open(origin.File); };
            _previewPopup.BackRequested += () =>
            {
                if (_sidePreview.IsOpen) _sidePreview.Close();
                else ReturnFromPreview();
            };
            _previewPopup.VisibleChanged += (_, _) => { if (!_previewPopup.Visible) _previewOrigin = null; };
        }
        return _previewPopup;
    }

    private void ReturnFromPreview()
    {
        if (_previewOrigin is not { } origin) return;
        // The wheel may have reused this browser for a different folder while the preview was in the background.
        var reload = !ReferenceEquals(_page, origin.View.Page);
        if (reload)
        {
            _root = origin.Root;
            _rootName = origin.RootName;
            _history.Clear();
            _history.AddRange(origin.History);
            SetFolder(origin.View.Folder, origin.View.Query, origin.View.IncludeSubfolders);
            if (origin.View.Page != null)
            {
                ShowPage(origin.View.Page);
                origin.View.Scroll.Restore(_results, origin.View.Selection);
            }
        }
        ApplyMetrics(Screen.FromPoint(origin.Anchor), origin.Anchor);
        ShowBrowser(_results);
        _previewPopup!.Hide();
        _ = LoadAsync(origin.View.Page?.Offset ?? 0, origin.View, keepRows: origin.View.Page != null);
    }

    private void Open(FileSearchResult result)
    {
        _config.RecordFolderBrowserUse(result.FullPath);
        Hide();
        OpenItem?.Invoke(result);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_query.Focused && _query.Composing) return base.ProcessCmdKey(ref msg, keyData);
        if (keyData == Keys.Escape)
        {
            if (_sidePreview.IsOpen) _sidePreview.Close(); else Hide();
            return true;
        }
        if (keyData == Keys.Space && _results.Focused) { ShowStandalonePreview(); return true; }
        if (keyData == (Keys.Alt | Keys.Left)) { GoBack(); return true; }
        if (keyData == (Keys.Control | Keys.F)) { _query.Focus(); _query.SelectAll(); return true; }
        if (_results.Focused && keyData == (Keys.Control | Keys.Shift | Keys.C)) { RunAction(CopySelectedPath); return true; }
        if (_results.Focused && keyData == (Keys.Control | Keys.C)) { RunAction(CopySelectedFile); return true; }
        if (_query.Focused && keyData == Keys.Down && _results.Items.Count > 0)
        {
            _results.Items[0].Selected = true;
            _results.Items[0].Focused = true;
            _results.Focus();
            _sidePreview.Show(Selected);
            return true;
        }
        if ((_query.Focused || _results.Focused) && keyData is Keys.Enter or (Keys.Control | Keys.Enter))
        {
            var row = _results.SelectedItems.Count > 0 ? _results.SelectedItems[0]
                : (_results.Items.Count > 0 ? _results.Items[0] : null);
            if (row?.Tag is FileSearchResult result)
            {
                if (result.IsFolder && keyData == Keys.Enter) EnterFolder(result.FullPath);
                else Open(result);
            }
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible && !Disposing && !IsDisposed)
        {
            CancelRead();
            _sidePreview.Reset();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelRead();
            _debounce.Dispose();
            _previewPopup?.Dispose();
            _ancestors.Dispose();
            _menu.Dispose();
            _results.SmallImageList = null;
            _icons.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _displayFont?.Dispose();
            _displayFont = null;
        }
    }
}
