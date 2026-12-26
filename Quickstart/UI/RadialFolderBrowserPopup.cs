namespace Quickstart.UI;

using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.Utils;

/// <summary>
/// 右滑目录浏览与内嵌分栏预览一体化工作台（方案 A）：
/// - 未预览时为紧凑单栏目录；
/// - 单击文件或按方向键直接向右展开分栏预览，焦点与窗口合一，零遮挡、零丢失；
/// - 支持收藏目录快切、预览内 ↑/↓ 切相邻文件、一键弹出独立/钉住预览窗。
/// </summary>
internal sealed class RadialFolderBrowserPopup : Form
{
    private const int ResizeGrip = 6;
    private const int DefaultLeftLogicalWidth = 400;
    private const int MinLeftLogicalWidth = 280;
    private const int MaxLeftLogicalWidth = 560;
    private const int PreviewDebounceMs = 70;

    private sealed record FolderView(string Folder, string Query, bool IncludeSubfolders, FileSearchPage? Page,
        ListViewport Scroll, string? Selection);
    private sealed record PreviewOrigin(FileSearchResult File, FolderView View, FolderView[] History,
        string Root, string RootName, Point Anchor, bool WasExpanded);

    private readonly FileSearchIconButton _back = new(FileSearchGlyph.Back, "返回上一级或圆环（Alt+左箭头）");
    private readonly FileSearchIconButton _favorites = new(FileSearchGlyph.Folders, "切换收藏或最近目录");
    private readonly Button _breadcrumb = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly FileSearchIconButton _openExternal = new(FileSearchGlyph.ExternalOpen, "在外部文件管理器中打开当前目录");
    private readonly Panel _dragGrip = new() { Cursor = Cursors.SizeAll, AccessibleName = "拖动窗口" };
    private readonly FileSearchIconButton _close = new(FileSearchGlyph.Close, "关闭（Esc）");
    private readonly SearchQueryBox _query = new() { CueText = "筛选当前文件夹", AccessibleName = "查找文件或文件夹", ShowFocusedPlaceholder = true };
    private readonly CheckBox _includeSubfolders = new FileSearchToggle { Text = "含子目录" };
    private readonly FileSearchListView _results = new()
    {
        View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, BorderStyle = BorderStyle.None,
        OwnerDraw = true, AccessibleName = "目录内容"
    };
    private readonly Button _previous = new() { Text = "上一页" };
    private readonly Button _next = new() { Text = "下一页" };
    private readonly OfficePreviewPane _preview = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Label _status = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _workspace = new() { Dock = DockStyle.Fill, BackColor = UiTheme.Card };
    private readonly Panel _leftPane = new() { Dock = DockStyle.Fill, BackColor = UiTheme.Card };
    private readonly Panel _splitter = new() { Dock = DockStyle.Left, Width = 5, Cursor = Cursors.VSplit, Visible = false, BackColor = UiTheme.Card };
    private readonly Panel _rightPane = new() { Dock = DockStyle.Fill, Visible = false, BackColor = UiTheme.Card };
    private readonly TableLayoutPanel _layout = new();
    private readonly TableLayoutPanel _navigation = new();
    private readonly TableLayoutPanel _search = new();
    private readonly TableLayoutPanel _footer = new();
    private readonly ContextMenuStrip _ancestors = new();
    private readonly ContextMenuStrip _favoritesMenu = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolTip _toolTips = new();
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 55 };
    private readonly System.Windows.Forms.Timer _previewDebounce = new() { Interval = PreviewDebounceMs };
    private FileSearchRanking? _ranking;
    private readonly ImageList _icons = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly List<FolderView> _history = [];
    private CancellationTokenSource? _read;
    private FileSearchPage? _page;
    private string _root = "";
    private string _rootName = "";
    private string _folder = "";
    private string? _lastVisitedRoot;
    private string? _lastVisitedRootName;
    private string? _lastVisitedFolder;
    private string? _lastVisitedFile;
    private string? _activePreviewPath;
    private FileSearchResult? _pendingPreviewFile;
    private int _hoverRowIndex = -1;
    private int _hoverExternalRowIndex = -1;
    private bool _draggingOut;
    private bool _previewExpanded;
    private bool _changing;
    private bool _opening;
    private bool _warm;
    private Font? _displayFont;
    private int _displayDpi;
    private int _leftLogicalWidth = DefaultLeftLogicalWidth;
    private Size? _manualExpandedLogicalSize;
    private Size? _manualCompactLogicalSize;
    private PreviewOrigin? _previewOrigin;
    private FilePreviewPopup? _previewPopup;
    private Point _anchor;
    private Point? _dragOffset;
    private bool _splitting;
    private int _splitStartX;
    private int _splitStartLeftWidth;
    private readonly ConfigManager _config;

    public event Action? ReturnToWheel;
    public event Action<FileSearchResult>? OpenItem;

    internal bool PreviewExpanded => _previewExpanded;
    internal bool HasLastSession => !string.IsNullOrWhiteSpace(_lastVisitedFolder) && Directory.Exists(_lastVisitedFolder);

    public RadialFolderBrowserPopup(ConfigManager config)
    {
        _config = config;
        Text = "目录浏览";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Padding = new Padding(ResizeGrip);
        ForeColor = UiTheme.TextPrimary;
        SetStyle(ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        FormStyler.ApplyPopupFrame(this);
        FormStyler.DisablePopupTransitions(this);

        foreach (var button in new[] { _breadcrumb, _previous, _next })
            UiTheme.StyleFlatButton(button, UiTheme.Card);
        _breadcrumb.ForeColor = UiTheme.AccentText;
        _includeSubfolders.AccessibleName = "搜索子目录";
        _status.ForeColor = UiTheme.TextSecondary;
        _results.BackColor = UiTheme.Card;
        _results.ForeColor = UiTheme.TextPrimary;
        _results.Columns.Add("名称");
        _results.Columns.Add("相对位置");
        _results.Columns.Add("操作", 0, HorizontalAlignment.Center);
        _results.SmallImageList = _icons;
        ConfigureMenu();
        _results.Dock = DockStyle.Fill;

        ConfigureNavigationRow();
        ConfigureRow(_search, new FileSearchField(_query, search: true), _includeSubfolders);
        ConfigureRow(_footer, _status, _previous, _next);

        _layout.Dock = DockStyle.Fill;
        _layout.BackColor = UiTheme.Card;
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
        _leftPane.Controls.Add(_layout);

        _preview.UseEmbeddedToolbar();
        _preview.OpenRequested += (_, _) => OpenCurrentPreview();
        _preview.NavigatePreviousRequested += (_, _) => StepPreview(-1);
        _preview.NavigateNextRequested += (_, _) => StepPreview(+1);
        _preview.DetachRequested += (_, _) => ShowStandalonePreview();
        _preview.CloseRequested += (_, _) => CollapsePreview(focusList: true);
        _preview.EscapeRequested += (_, _) => CollapsePreview(focusList: true);
        _rightPane.Controls.Add(_preview);

        // Dock order: Fill first in Controls collection, then Left controls in reverse visual order.
        _workspace.Controls.Add(_rightPane);
        _workspace.Controls.Add(_splitter);
        _workspace.Controls.Add(_leftPane);
        Controls.Add(_workspace);

        UiTheme.StyleMenu(_ancestors);
        UiTheme.StyleMenu(_favoritesMenu);

        _toolTips.SetToolTip(_back, "返回上一级或圆环（Alt+左箭头）");
        _toolTips.SetToolTip(_favorites, "快速切换收藏或最近目录");
        _toolTips.SetToolTip(_openExternal, "在外部文件管理器中打开当前目录");
        _toolTips.SetToolTip(_close, "关闭（Esc）");

        _back.Click += (_, _) => GoBack();
        _favorites.Click += (_, _) => ShowFavoritesMenu();
        _breadcrumb.Click += (_, _) => ShowAncestors();
        _openExternal.Click += (_, _) => OpenCurrentFolderExternally();
        _close.Click += (_, _) => Hide();
        _dragGrip.Paint += PaintDragGrip;
        _dragGrip.MouseDown += BeginDrag;
        _dragGrip.MouseMove += MoveDrag;
        _dragGrip.MouseUp += EndDrag;
        _dragGrip.MouseCaptureChanged += (_, _) => { if (!_dragGrip.Capture) _dragOffset = null; };
        _splitter.Paint += PaintSplitter;
        _splitter.MouseDown += BeginSplit;
        _splitter.MouseMove += MoveSplit;
        _splitter.MouseUp += EndSplit;
        _splitter.MouseCaptureChanged += (_, _) => { if (!_splitter.Capture) _splitting = false; };
        _query.TextChanged += (_, _) => ScheduleSearch();
        _query.CompositionChanged += (_, _) => ScheduleSearch(committed: !_query.Composing);
        _includeSubfolders.CheckedChanged += (_, _) => ScheduleSearch();
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = LoadAsync(); };
        _previewDebounce.Tick += (_, _) =>
        {
            _previewDebounce.Stop();
            var pending = _pendingPreviewFile;
            _pendingPreviewFile = null;
            if (pending != null && Visible) ShowEmbeddedPreview(pending);
        };
        _previous.Click += (_, _) => _ = LoadAsync(_page!.Offset - EverythingIpcProtocol.PageSize);
        _next.Click += (_, _) => _ = LoadAsync(_page!.Offset + EverythingIpcProtocol.PageSize);
        _results.ClientSizeChanged += (_, _) => ResizeColumns();
        _results.DrawItem += DrawResultRow;
        _results.DrawSubItem += DrawResultSubItem;
        _results.MouseMove += OnResultMouseMove;
        _results.MouseLeave += (_, _) => ClearResultHover();
        _results.ItemDrag += OnResultItemDrag;
        _results.MouseDown += OnResultMouseDown;
        _results.MouseUp += OnResultClick;
        _results.MouseDoubleClick += OnResultDoubleClick;
        _results.KeyUp += (_, e) =>
        {
            if (e.KeyCode is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown)
                SchedulePreviewForSelection();
        };
        Deactivate += OnBrowserDeactivate;
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
    }

    private void ConfigureNavigationRow()
    {
        _navigation.ColumnCount = 6;
        _navigation.RowCount = 1;
        _navigation.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        var controls = new Control[] { _back, _favorites, _breadcrumb, _openExternal, _dragGrip, _close };
        for (var i = 0; i < controls.Length; i++)
        {
            controls[i].Dock = DockStyle.Fill;
            controls[i].Margin = Padding.Empty;
            _navigation.Controls.Add(controls[i], i, 0);
        }
    }

    private void OnBrowserDeactivate(object? sender, EventArgs e)
    {
        if (_opening || _draggingOut || _ancestors.Visible || _favoritesMenu.Visible || _menu.Visible) return;
        // 预览展开后切换到其他窗口时保留列表和预览，方便对照粘贴，按 Esc 或关闭按钮退出。
        if (_previewExpanded || Bounds.Contains(Cursor.Position)) return;
        Hide();
    }

    private void OnResultItemDrag(object? sender, ItemDragEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Item is not ListViewItem { Tag: FileSearchResult result }) return;
        if (!File.Exists(result.FullPath) && !Directory.Exists(result.FullPath)) return;
        CancelPendingPreview();
        var data = new DataObject(DataFormats.FileDrop, new[] { result.FullPath });
        _draggingOut = true;
        try { _results.DoDragDrop(data, DragDropEffects.Copy); }
        finally { _draggingOut = false; }
    }

    private void OnResultMouseMove(object? sender, MouseEventArgs e)
    {
        var hit = _results.HitTest(e.Location);
        var nextRow = hit.Item?.Index ?? -1;
        var nextExt = hit.Item?.Tag is FileSearchResult { IsFolder: true } && hit.SubItem == hit.Item.SubItems[2]
            ? nextRow : -1;
        if (nextRow == _hoverRowIndex && nextExt == _hoverExternalRowIndex) return;
        var prevRow = _hoverRowIndex;
        _hoverRowIndex = nextRow;
        _hoverExternalRowIndex = nextExt;
        if (prevRow >= 0 && prevRow < _results.Items.Count) _results.RedrawItems(prevRow, prevRow, false);
        if (nextRow >= 0 && nextRow < _results.Items.Count) _results.RedrawItems(nextRow, nextRow, false);
    }

    private void ClearResultHover()
    {
        if (_hoverRowIndex < 0 && _hoverExternalRowIndex < 0) return;
        var prev = _hoverRowIndex;
        _hoverRowIndex = -1;
        _hoverExternalRowIndex = -1;
        if (prev >= 0 && prev < _results.Items.Count) _results.RedrawItems(prev, prev, false);
    }

    private void DrawResultRow(object? sender, DrawListViewItemEventArgs e)
    {
        var left = e.Bounds.Left;
        for (var column = 0; column < _results.Columns.Count; column++)
        {
            var width = _results.Columns[column].Width;
            if (width > 0 && column < e.Item.SubItems.Count)
                DrawResultCell(e.Graphics, e.Item, column, new Rectangle(left, e.Bounds.Top, width, e.Bounds.Height));
            left += width;
        }
    }

    private void DrawResultSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.Item != null && e.Bounds.Width > 0)
            DrawResultCell(e.Graphics, e.Item, e.ColumnIndex, e.Bounds);
    }

    private void DrawResultCell(Graphics graphics, ListViewItem item, int column, Rectangle cell)
    {
        var dpi = _displayDpi == 0 ? DeviceDpi : _displayDpi;
        int S(int v) => UiScaleHelper.Scale(v, dpi);
        var result = item.Tag as FileSearchResult;
        var isPreviewing = _previewExpanded && result != null && !string.IsNullOrEmpty(_activePreviewPath)
            && string.Equals(result.FullPath, _activePreviewPath, StringComparison.OrdinalIgnoreCase);
        var isSelected = item.Selected || isPreviewing;
        var isHovered = item.Index == _hoverRowIndex && !isSelected;

        using (var bg = new SolidBrush(isSelected ? UiTheme.SelectionFill : isHovered ? UiTheme.HoverFill : UiTheme.Card))
            graphics.FillRectangle(bg, cell);

        if (column == 0 && isPreviewing)
        {
            var barW = Math.Max(2, S(3));
            using var barBrush = new SolidBrush(UiTheme.Accent);
            graphics.FillRectangle(barBrush, cell.Left, cell.Top + S(4), barW, Math.Max(4, cell.Height - S(8)));
        }

        if (column == 2)
        {
            if (result?.IsFolder == true)
            {
                var extHot = item.Index == _hoverExternalRowIndex;
                var box = Rectangle.Inflate(cell, -S(4), -S(3));
                if (extHot && box.Width > 4 && box.Height > 4)
                {
                    using var path = FormStyler.CreateRoundedPath(box, Math.Min(S(5), Math.Min(box.Width, box.Height) / 2));
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using var fill = new SolidBrush(UiTheme.DropTargetFill);
                    using var border = new Pen(UiTheme.Accent);
                    graphics.FillPath(fill, path);
                    graphics.DrawPath(border, path);
                }
                var cx = cell.Left + cell.Width / 2f;
                var cy = cell.Top + cell.Height / 2f;
                var d = S(4);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var pen = new Pen(extHot ? UiTheme.AccentText : isSelected ? UiTheme.TextSecondary : UiTheme.TextMuted, Math.Max(1f, S(13) / 10f))
                {
                    StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                };
                graphics.DrawLines(pen, new PointF[]
                {
                    new(cx + d * 0.1f, cy - d), new(cx - d, cy - d),
                    new(cx - d, cy + d), new(cx + d, cy + d), new(cx + d, cy - d * 0.1f)
                });
                graphics.DrawLine(pen, cx - d * 0.15f, cy + d * 0.15f, cx + d, cy - d);
                graphics.DrawLines(pen, new PointF[]
                {
                    new(cx + d * 0.35f, cy - d), new(cx + d, cy - d), new(cx + d, cy - d * 0.35f)
                });
            }
            return;
        }

        var bounds = Rectangle.Inflate(cell, -S(8), 0);
        if (column == 0)
        {
            var iconDraw = S(18);
            if (_icons.Images.ContainsKey(item.ImageKey))
                graphics.DrawImage(_icons.Images[item.ImageKey]!, bounds.Left + S(2), bounds.Top + (bounds.Height - iconDraw) / 2, iconDraw, iconDraw);
            bounds.X += S(26);
            bounds.Width = Math.Max(0, bounds.Width - S(26));
        }
        if (bounds.Width <= 0) return;
        var text = item.SubItems[column].Text;
        if (column == 0)
            text = FolderPathLabel.Compact(text, Font, bounds.Width, preferPrefix: true);
        TextRenderer.DrawText(graphics, text, Font, bounds,
            isSelected ? UiTheme.AccentText : column == 0 ? UiTheme.TextPrimary : UiTheme.TextSecondary,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            (column == 0 ? TextFormatFlags.NoPadding : TextFormatFlags.EndEllipsis));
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
        _menu.Items[0].Text = folder ? "外部文件管理器打开" : "用默认程序打开（Enter）";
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
        CancelPendingPreview();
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

    private void OpenCurrentFolderExternally()
    {
        if (string.IsNullOrWhiteSpace(_folder)) return;
        Open(new FileSearchResult(_folder, true, null, null));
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

    internal Task WarmPreviewIfPreviouslyUsedAsync() => _preview.WarmUpIfPreviouslyUsedAsync();

    /// <summary>从右滑圆环中心圆一键续接上次浏览/预览的目录与文件。</summary>
    public void ResumeLastSession(Rectangle anchor)
    {
        if (!HasLastSession || string.IsNullOrEmpty(_lastVisitedFolder)) return;
        var root = !string.IsNullOrEmpty(_lastVisitedRoot) && Directory.Exists(_lastVisitedRoot)
            ? _lastVisitedRoot : _lastVisitedFolder;
        var rootName = !string.IsNullOrEmpty(_lastVisitedRootName) ? _lastVisitedRootName : Path.GetFileName(root);
        var previewFile = !string.IsNullOrEmpty(_lastVisitedFile) && File.Exists(_lastVisitedFile)
            && string.Equals(Path.GetDirectoryName(_lastVisitedFile), _lastVisitedFolder, StringComparison.OrdinalIgnoreCase)
            ? _lastVisitedFile : null;
        ShowFolderInternal(root, rootName, anchor, initialPreviewFile: previewFile, startSubfolder: _lastVisitedFolder);
    }

    public void ShowFolder(string folder, string title, Rectangle anchor)
        => ShowFolderInternal(folder, title, anchor, initialPreviewFile: null);

    /// <summary>从右滑圆环单击文件直达预览：自动进入所在目录并展开右侧预览。</summary>
    public void ShowFileInFolder(string filePath, Rectangle anchor)
    {
        var full = Path.GetFullPath(filePath);
        var folder = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(folder)) return;
        var title = Path.GetFileName(folder);
        if (string.IsNullOrEmpty(title)) title = folder;
        ShowFolderInternal(folder, title, anchor, initialPreviewFile: full);
    }

    private void ShowFolderInternal(string folder, string title, Rectangle anchor, string? initialPreviewFile, string? startSubfolder = null)
    {
        SearchUsage.Refresh();
        CancelPendingPreview();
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
        var targetFolder = !string.IsNullOrEmpty(startSubfolder) && Directory.Exists(startSubfolder) ? startSubfolder : _root;
        _activePreviewPath = null;
        var expandImmediately = initialPreviewFile != null && OfficePreviewDocument.IsSupported(initialPreviewFile);
        SetPreviewExpanded(expandImmediately, resizeWindow: false);
        SetFolder(targetFolder, clearPreview: !expandImmediately);
        var screen = Screen.FromRectangle(anchor);
        UiScaleHelper.MoveIntoWorkingArea(this, screen);
        ApplyMetrics(screen, anchor.Location, forceBounds: true);
        ShowBrowser(expandImmediately ? (Control)_results : _query);
        if (expandImmediately && initialPreviewFile != null)
        {
            _activePreviewPath = initialPreviewFile;
            _lastVisitedFile = initialPreviewFile;
            _preview.SetNavigationState(true, false, false);
            _ = _preview.PreviewAsync(initialPreviewFile);
        }
        if (pathError == null)
        {
            _config.RecordFolderBrowserUse(_folder);
            var restore = initialPreviewFile != null
                ? new FolderView(_folder, "", false, null, default, initialPreviewFile)
                : null;
            _ = LoadAsync(restore: restore);
        }
        else ClearResults($"无法读取目录：{pathError}");
    }

    private void ShowBrowser(Control focus)
    {
        _opening = true;
        try
        {
            ActiveControl = focus;
            if (!Visible) Show();
            WindowActivator.TryForceForeground(Handle);
            focus.Focus();
        }
        finally { _opening = false; }
    }

    public void RefreshDisplay()
    {
        if (Visible)
            ApplyMetrics(Screen.FromHandle(Handle), _anchor, forceBounds: false);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (Visible)
            BeginInvoke(() => { if (Visible && !IsDisposed) RefreshDisplay(); });
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        if (!Visible || WindowState != FormWindowState.Normal) return;
        var logical = new Size((int)Math.Round(Width * 96d / DeviceDpi), (int)Math.Round(Height * 96d / DeviceDpi));
        if (_previewExpanded)
        {
            _manualExpandedLogicalSize = logical;
        }
        else
        {
            _manualCompactLogicalSize = logical;
            var leftLogical = (int)Math.Round(_leftPane.Width * 96d / DeviceDpi);
            _leftLogicalWidth = Math.Clamp(leftLogical, MinLeftLogicalWidth, MaxLeftLogicalWidth);
        }
    }

    private void ApplyMetrics(Screen screen, Point anchor, bool forceBounds)
    {
        var dpi = UiScaleHelper.GetDpiForScreen(screen);
        int S(int value) => UiScaleHelper.Scale(value, dpi);
        var area = screen.WorkingArea;
        var margin = S(8);
        var available = new Size(Math.Max(1, area.Width - margin * 2), Math.Max(1, area.Height - margin * 2));
        var grip = S(ResizeGrip);
        _anchor = anchor;

        Size targetSize;
        if (_previewExpanded)
        {
            var wanted = _manualExpandedLogicalSize is { } manual
                ? new Size(S(manual.Width), S(manual.Height))
                : new Size(
                    Math.Clamp((int)(area.Width * .82), S(980), S(1420)),
                    Math.Clamp((int)(area.Height * .82), S(620), S(960)));
            targetSize = PopupScreenLayout.Fit(wanted, available);
        }
        else
        {
            // 紧凑态宽度与展开态左栏宽度保持严格一致：点击文件展开右侧预览时，左侧列表宽度零跳动。
            var wanted = _manualCompactLogicalSize is { } manual
                ? new Size(S(manual.Width), S(manual.Height))
                : new Size(
                    S(_leftLogicalWidth) + grip * 2,
                    Math.Clamp((int)(area.Height * .66), S(460), S(820)));
            targetSize = PopupScreenLayout.Fit(wanted, available);
        }

        Point location;
        if (_dragOffset.HasValue)
        {
            location = Location;
        }
        else if (Visible && !forceBounds)
        {
            location = new Point(
                Math.Clamp(Left, area.Left + margin, Math.Max(area.Left + margin, area.Right - margin - targetSize.Width)),
                Math.Clamp(Top, area.Top + margin, Math.Max(area.Top + margin, area.Bottom - margin - targetSize.Height)));
        }
        else
        {
            // 分栏展开时优先让目录与预览整体居中贴近锚点；紧凑态贴近手势锚点。
            var idealX = _previewExpanded
                ? Math.Min(anchor.X, area.Left + (area.Width - targetSize.Width) / 2)
                : anchor.X;
            var idealY = _previewExpanded
                ? Math.Min(anchor.Y, area.Top + (area.Height - targetSize.Height) / 2)
                : anchor.Y;
            location = new Point(
                Math.Clamp(idealX, area.Left + margin, Math.Max(area.Left + margin, area.Right - margin - targetSize.Width)),
                Math.Clamp(idealY, area.Top + margin, Math.Max(area.Top + margin, area.Bottom - margin - targetSize.Height)));
        }

        var bounds = new Rectangle(location, targetSize);
        var iconSize = Math.Clamp(S(28), 16, 96);
        var leftWidthPx = Math.Clamp(S(_leftLogicalWidth), S(MinLeftLogicalWidth), Math.Min(S(MaxLeftLogicalWidth), Math.Max(S(MinLeftLogicalWidth), targetSize.Width / 2)));

        if (_displayDpi == dpi && Size == bounds.Size && _icons.ImageSize.Width == iconSize && Padding.Left == grip)
        {
            if (Location != location) Location = location;
            if (_previewExpanded && _leftPane.Width != leftWidthPx) _leftPane.Width = leftWidthPx;
            return;
        }

        SuspendLayout();
        _layout.SuspendLayout();
        Padding = new Padding(grip);
        MinimumSize = _previewExpanded
            ? new Size(Math.Min(S(760), available.Width), Math.Min(S(440), available.Height))
            : new Size(Math.Min(S(360), available.Width), Math.Min(S(340), available.Height));
        if (_displayDpi != dpi)
        {
            var previousFont = _displayFont;
            _displayFont = new Font(UiTheme.FontFamily, 12f * dpi / 96f, GraphicsUnit.Pixel);
            Font = _displayFont;
            _menu.Font = _displayFont;
            _ancestors.Font = _displayFont;
            _favoritesMenu.Font = _displayFont;
            previousFont?.Dispose();
            _displayDpi = dpi;
        }
        _layout.Padding = new Padding(S(6), S(4), S(6), S(4));
        _layout.RowStyles[0].Height = S(32);
        _layout.RowStyles[1].Height = S(38);
        _layout.RowStyles[3].Height = S(28);
        var navBtn = S(UiTheme.TitleButtonWidth);
        _navigation.ColumnStyles[0].Width = navBtn;
        _navigation.ColumnStyles[1].Width = navBtn;
        _navigation.ColumnStyles[3].Width = navBtn;
        _navigation.ColumnStyles[4].Width = S(24);
        _navigation.ColumnStyles[5].Width = navBtn;
        _search.ColumnStyles[1].Width = Math.Max(S(78), TextRenderer.MeasureText(_includeSubfolders.Text, Font).Width + S(22));
        _includeSubfolders.Margin = new Padding(S(6), 0, 0, S(5));
        _search.Controls[0].Margin = new Padding(0, 0, 0, S(5));
        _footer.ColumnStyles[1].Width = S(58);
        _footer.ColumnStyles[2].Width = S(58);
        _splitter.Width = Math.Max(4, S(5));
        if (_previewExpanded)
        {
            _leftPane.Dock = DockStyle.Left;
            _leftPane.Width = leftWidthPx;
        }
        else
        {
            _leftPane.Dock = DockStyle.Fill;
        }
        if (_icons.ImageSize.Width != iconSize)
        {
            _icons.ImageSize = new Size(iconSize, iconSize);
            _icons.Images.Clear();
            foreach (ListViewItem row in _results.Items)
                row.ImageKey = EnsureResultIcon((FileSearchResult)row.Tag!);
        }
        Bounds = bounds;
        _layout.ResumeLayout(performLayout: true);
        ResumeLayout(performLayout: true);
        ResizeColumns();
    }

    private void SetPreviewExpanded(bool expanded, bool resizeWindow)
    {
        if (_previewExpanded == expanded && _rightPane.Visible == expanded) return;
        _previewExpanded = expanded;
        TopMost = !expanded;
        _splitter.Visible = expanded;
        _rightPane.Visible = expanded;
        _leftPane.Dock = expanded ? DockStyle.Left : DockStyle.Fill;
        if (expanded && IsHandleCreated)
        {
            var dpi = _displayDpi == 0 ? DeviceDpi : _displayDpi;
            _leftPane.Width = UiScaleHelper.Scale(_leftLogicalWidth, dpi);
        }
        if (resizeWindow && Visible)
        {
            var screen = Screen.FromHandle(Handle);
            ApplyMetrics(screen, _anchor, forceBounds: false);
        }
    }

    private void CollapsePreview(bool focusList)
    {
        CancelPendingPreview();
        _activePreviewPath = null;
        _preview.Clear("选择左侧文件预览");
        if (_previewExpanded)
            SetPreviewExpanded(false, resizeWindow: true);
        _results.Invalidate();
        if (focusList && Visible)
            _results.Focus();
    }

    private void PaintSplitter(object? sender, PaintEventArgs e)
    {
        e.Graphics.Clear(UiTheme.Card);
        var x = _splitter.Width / 2;
        using var pen = new Pen(UiTheme.BorderSubtle);
        e.Graphics.DrawLine(pen, x, 0, x, _splitter.Height);
    }

    private void BeginSplit(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !_previewExpanded) return;
        _splitting = true;
        _splitStartX = _splitter.PointToScreen(e.Location).X;
        _splitStartLeftWidth = _leftPane.Width;
        _splitter.Capture = true;
    }

    private void MoveSplit(object? sender, MouseEventArgs e)
    {
        if (!_splitting || !_splitter.Capture) return;
        var dpi = _displayDpi == 0 ? DeviceDpi : _displayDpi;
        var dx = _splitter.PointToScreen(e.Location).X - _splitStartX;
        var minW = UiScaleHelper.Scale(MinLeftLogicalWidth, dpi);
        var maxW = Math.Min(UiScaleHelper.Scale(MaxLeftLogicalWidth, dpi), Math.Max(minW, ClientSize.Width - UiScaleHelper.Scale(360, dpi)));
        var next = Math.Clamp(_splitStartLeftWidth + dx, minW, maxW);
        if (_leftPane.Width != next)
        {
            _leftPane.Width = next;
            _leftLogicalWidth = (int)Math.Round(next * 96d / dpi);
            ResizeColumns();
        }
    }

    private void EndSplit(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _splitting = false;
        _splitter.Capture = false;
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
        var actionCol = Math.Min(width / 4, UiScaleHelper.Scale(_results, 38));
        var relative = IncludeSubfolders ? Math.Min(width / 3, UiScaleHelper.Scale(_results, 160)) : 0;
        void SetWidth(int column, int value)
        {
            if (_results.Columns[column].Width != value) _results.Columns[column].Width = value;
        }
        SetWidth(0, Math.Max(0, width - actionCol - relative));
        SetWidth(1, relative);
        SetWidth(2, actionCol);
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
                else if (!string.IsNullOrWhiteSpace(_query.Text) && _results.Items.Count > 0)
                {
                    _results.SelectedItems.Clear();
                    _results.Items[0].Selected = true;
                    _results.Items[0].Focused = true;
                }
                UpdatePreviewNavigationState();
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
        CancelPendingPreview();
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
                var row = new ListViewItem([item.Name, relative == "." ? "" : relative, item.IsFolder ? "↗" : ""],
                    EnsureResultIcon(item))
                {
                    Tag = item, UseItemStyleForSubItems = false,
                    ToolTipText = item.IsFolder ? $"{item.Name}（单击浏览，点 ↗ 外部打开）" : $"{item.Name}（单击预览，双击打开）"
                };
                row.SubItems[1].ForeColor = UiTheme.TextSecondary;
                row.SubItems[2].ForeColor = UiTheme.TextMuted;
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
        WarmPreviewFor(page);
    }

    private void WarmPreviewFor(FileSearchPage page)
    {
        if (_warm || !page.Items.Any(item => !item.IsFolder && OfficePreviewDocument.IsSupported(item.FullPath))) return;
        Application.Idle -= WarmOnIdle;
        Application.Idle += WarmOnIdle;
    }

    private void WarmOnIdle(object? sender, EventArgs e)
    {
        Application.Idle -= WarmOnIdle;
        if (!Visible || Disposing || IsDisposed) return;
        _warm = true;
        _ = _preview.WarmUpAsync();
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

    private void SetFolder(string path, string query = "", bool includeSubfolders = false, bool clearPreview = true)
    {
        CancelRead();
        CancelPendingPreview();
        _ranking = null;
        _folder = path;
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
        {
            _lastVisitedFolder = path;
            _lastVisitedRoot = _root;
            _lastVisitedRootName = _rootName;
        }
        _changing = true;
        _query.Text = query;
        _includeSubfolders.Checked = includeSubfolders;
        _includeSubfolders.Enabled = !string.IsNullOrWhiteSpace(query);
        _changing = false;
        _breadcrumb.Text = string.Join("  ›  ", Ancestors().Select(DisplayName));
        _breadcrumb.AccessibleName = $"{_breadcrumb.Text}，选择上级目录";
        if (clearPreview && _previewExpanded)
        {
            _activePreviewPath = null;
            _preview.Clear("点击左侧文件预览");
            _preview.SetNavigationState(true, false, false);
        }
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

    private void ShowFavoritesMenu()
    {
        _favoritesMenu.Items.Clear();
        if (HasLastSession && !string.IsNullOrEmpty(_lastVisitedFolder)
            && !string.Equals(_lastVisitedFolder, _folder, StringComparison.OrdinalIgnoreCase))
        {
            var lastName = Path.GetFileName(_lastVisitedFolder);
            if (string.IsNullOrEmpty(lastName)) lastName = _lastVisitedFolder;
            var lastParent = FolderPathLabel.ParentName(_lastVisitedFolder);
            var resumeLabel = string.IsNullOrEmpty(lastParent)
                ? $"继续上次：{lastName}"
                : $"继续上次：{lastName}   ({lastParent})";
            var resumeItem = new ToolStripMenuItem(resumeLabel) { ToolTipText = _lastVisitedFolder };
            resumeItem.Click += (_, _) => SwitchRootFolder(_lastVisitedFolder, lastName);
            _favoritesMenu.Items.Add(resumeItem);
        }
        var favorites = FolderDirectoryService.GetFavorites(_config.Config, out _).Take(12).ToList();
        var recent = FolderDirectoryService.GetRecent(_config.Config)
            .Where(r => favorites.All(f => !string.Equals(f.Path, r.Path, StringComparison.OrdinalIgnoreCase)))
            .Take(6)
            .ToList();

        void AddSection(string title, List<FolderDirectory> dirs)
        {
            if (dirs.Count == 0) return;
            if (_favoritesMenu.Items.Count > 0) _favoritesMenu.Items.Add(new ToolStripSeparator());
            _favoritesMenu.Items.Add(new ToolStripMenuItem(title) { Enabled = false });
            foreach (var dir in dirs)
            {
                var parent = FolderPathLabel.ParentName(dir.Path);
                var label = string.IsNullOrEmpty(parent) ? dir.Name : $"{dir.Name}   ({parent})";
                var item = new ToolStripMenuItem(label) { ToolTipText = dir.Path };
                item.Click += (_, _) => SwitchRootFolder(dir.Path, dir.Name);
                _favoritesMenu.Items.Add(item);
            }
        }

        AddSection("收藏目录", favorites);
        AddSection("最近目录", recent);
        if (_favoritesMenu.Items.Count == 0)
            _favoritesMenu.Items.Add(new ToolStripMenuItem("暂无收藏或最近目录") { Enabled = false });

        _favoritesMenu.Show(_favorites, new Point(0, _favorites.Height));
    }

    private void SwitchRootFolder(string folder, string title)
    {
        _history.Add(CaptureView(Selected?.FullPath));
        try { _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder))); }
        catch { _root = folder; }
        _rootName = title;
        _config.RecordFolderBrowserUse(_root);
        SetFolder(_root);
        _ = LoadAsync();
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
        if (e.Button == MouseButtons.XButton1) { GoBack(); return; }
        if (e.Button != MouseButtons.Left || e.Clicks > 1) return;
        var hit = _results.HitTest(e.Location);
        if (hit.Item?.Tag is not FileSearchResult result) return;
        var externalBtn = hit.SubItem == hit.Item.SubItems[2];
        ActivateResult(result, externalBtn, reveal: Control.ModifierKeys.HasFlag(Keys.Control), open: false);
    }

    private void OnResultDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (_results.HitTest(e.Location).Item?.Tag is not FileSearchResult result) return;
        CancelPendingPreview();
        ActivateResult(result, externalBtn: false, reveal: Control.ModifierKeys.HasFlag(Keys.Control), open: true);
    }

    private enum ResultClick { Preview, OpenFile, OpenFolder, EnterFolder, Reveal }

    /// <summary>默认单击预览/进目录、双击用外部程序打开、点 ↗ 外部打开文件夹、Ctrl+单击定位所在位置。</summary>
    private static ResultClick ResolveClick(bool isFolder, bool externalBtn, bool reveal, bool open)
    {
        if (reveal) return ResultClick.Reveal;
        if (isFolder) return (externalBtn || open) ? ResultClick.OpenFolder : ResultClick.EnterFolder;
        return open ? ResultClick.OpenFile : ResultClick.Preview;
    }

    private void ActivateResult(FileSearchResult result, bool externalBtn, bool reveal, bool open)
    {
        switch (ResolveClick(result.IsFolder, externalBtn, reveal, open))
        {
            case ResultClick.Reveal: Reveal(result); break;
            case ResultClick.EnterFolder: EnterFolder(result.FullPath); break;
            case ResultClick.OpenFolder:
            case ResultClick.OpenFile: Open(result); break;
            default: ShowEmbeddedPreview(result); break;
        }
    }

    private void CancelPendingPreview()
    {
        _previewDebounce.Stop();
        _pendingPreviewFile = null;
    }

    private void SchedulePreviewForSelection()
    {
        CancelPendingPreview();
        if (Selected is not { IsFolder: false } file)
        {
            UpdatePreviewNavigationState();
            return;
        }
        _pendingPreviewFile = file;
        _previewDebounce.Start();
    }

    private void ShowEmbeddedPreview(FileSearchResult result)
    {
        CancelPendingPreview();
        if (!Visible || result.IsFolder) return;
        if (!FilePreviewPopup.CanPreviewFile(result, out var reason))
        {
            _status.Text = reason;
            if (_previewExpanded)
            {
                _activePreviewPath = null;
                _preview.Clear(reason);
                UpdatePreviewNavigationState();
            }
            return;
        }
        if (string.Equals(_activePreviewPath, result.FullPath, StringComparison.OrdinalIgnoreCase) && _previewExpanded)
        {
            UpdatePreviewNavigationState();
            return;
        }
        _activePreviewPath = result.FullPath;
        _lastVisitedFile = result.FullPath;
        if (!_previewExpanded)
            SetPreviewExpanded(true, resizeWindow: true);
        _results.Invalidate();
        UpdatePreviewNavigationState();
        _ = _preview.PreviewAsync(result.FullPath);
    }

    private List<int> PreviewableRowIndices()
    {
        var indices = new List<int>();
        for (var i = 0; i < _results.Items.Count; i++)
        {
            if (_results.Items[i].Tag is FileSearchResult r && !r.IsFolder && FilePreviewPopup.CanPreviewFile(r, out _))
                indices.Add(i);
        }
        return indices;
    }

    private void UpdatePreviewNavigationState()
    {
        var indices = PreviewableRowIndices();
        var currentIndex = _results.SelectedItems.Count > 0 ? _results.SelectedIndices[0] : -1;
        var pos = indices.IndexOf(currentIndex);
        var canPrev = pos > 0 || (pos < 0 && indices.Any(i => i < currentIndex));
        var canNext = (pos >= 0 && pos < indices.Count - 1) || (pos < 0 && indices.Any(i => i > currentIndex));
        _preview.SetNavigationState(true, canPrev, canNext);
        if (_previewPopup is { IsDisposed: false, Visible: true })
            _previewPopup.SetNavigationState(true, canPrev, canNext);
    }

    private void StepPreview(int delta)
    {
        var indices = PreviewableRowIndices();
        if (indices.Count == 0) return;
        var currentIndex = _results.SelectedItems.Count > 0 ? _results.SelectedIndices[0] : -1;
        int targetIndex;
        var pos = indices.IndexOf(currentIndex);
        if (pos >= 0)
        {
            var nextPos = pos + delta;
            if (nextPos < 0 || nextPos >= indices.Count) return;
            targetIndex = indices[nextPos];
        }
        else
        {
            targetIndex = delta > 0
                ? indices.FirstOrDefault(i => i > currentIndex, -1)
                : indices.LastOrDefault(i => i < currentIndex, -1);
            if (targetIndex < 0) return;
        }

        _results.SelectedItems.Clear();
        var item = _results.Items[targetIndex];
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
        if (item.Tag is not FileSearchResult file) return;

        if (_previewPopup is { IsDisposed: false, Visible: true })
        {
            RememberPreview(file);
            _previewPopup.ShowFile(file.FullPath, Bounds);
            UpdatePreviewNavigationState();
        }
        else
        {
            ShowEmbeddedPreview(file);
        }
    }

    private void OpenCurrentPreview()
    {
        if (Selected is { IsFolder: false } selected) { Open(selected); return; }
        if (!string.IsNullOrEmpty(_activePreviewPath))
            Open(new FileSearchResult(_activePreviewPath, false, null, null));
    }

    private void RememberPreview(FileSearchResult result) =>
        _previewOrigin = new(result, CaptureView(result.FullPath), _history.ToArray(), _root, _rootName, _anchor, _previewExpanded);

    private void ShowStandalonePreview()
    {
        if (!Visible) return;
        var result = Selected is { IsFolder: false } sel ? sel
            : (!string.IsNullOrEmpty(_activePreviewPath) ? new FileSearchResult(_activePreviewPath, false, null, null) : null);
        if (result == null) return;
        if (!FilePreviewPopup.CanPreviewFile(result, out var reason)) { _status.Text = reason; return; }
        RememberPreview(result);
        var popup = EnsurePreviewPopup();
        popup.ShowFile(result.FullPath, Bounds);
        UpdatePreviewNavigationState();
        Hide();
    }

    private FilePreviewPopup EnsurePreviewPopup()
    {
        if (_previewPopup is null || _previewPopup.IsDisposed)
        {
            _previewPopup = new FilePreviewPopup("返回目录");
            _previewPopup.OpenRequested += () => { if (_previewOrigin is { } origin) Open(origin.File); };
            _previewPopup.BackRequested += ReturnFromPreview;
            _previewPopup.NavigatePreviousRequested += () => StepPreview(-1);
            _previewPopup.NavigateNextRequested += () => StepPreview(+1);
            _previewPopup.VisibleChanged += (_, _) =>
            {
                if (!_previewPopup.Visible && !Disposing && !IsDisposed && _previewOrigin is { } pending)
                {
                    BeginInvoke(() =>
                    {
                        if (ReferenceEquals(pending, _previewOrigin)) ReturnFromPreview();
                    });
                }
            };
        }
        return _previewPopup;
    }

    private void ReturnFromPreview()
    {
        if (_previewOrigin is not { } origin) return;
        _previewOrigin = null;
        var reload = !ReferenceEquals(_page, origin.View.Page);
        if (reload)
        {
            _root = origin.Root;
            _rootName = origin.RootName;
            _history.Clear();
            _history.AddRange(origin.History);
            SetFolder(origin.View.Folder, origin.View.Query, origin.View.IncludeSubfolders, clearPreview: false);
            if (origin.View.Page != null)
            {
                ShowPage(origin.View.Page);
                origin.View.Scroll.Restore(_results, origin.View.Selection);
            }
        }
        SetPreviewExpanded(origin.WasExpanded, resizeWindow: false);
        ApplyMetrics(Screen.FromPoint(origin.Anchor), origin.Anchor, forceBounds: false);
        ShowBrowser(_results);
        if (_previewPopup is { IsDisposed: false, Visible: true })
            _previewPopup.Hide();
        if (origin.WasExpanded && origin.File is { } file)
            ShowEmbeddedPreview(file);
        _ = LoadAsync(origin.View.Page?.Offset ?? 0, origin.View, keepRows: origin.View.Page != null);
    }

    private void Open(FileSearchResult result)
    {
        CancelPendingPreview();
        _config.RecordFolderBrowserUse(result.FullPath);
        _previewOrigin = null;
        if (_previewPopup is { IsDisposed: false, Visible: true })
            _previewPopup.Hide();
        Hide();
        OpenItem?.Invoke(result);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_query.Focused && _query.Composing) return base.ProcessCmdKey(ref msg, keyData);
        if (keyData == Keys.Escape)
        {
            if (_previewExpanded) CollapsePreview(focusList: true);
            else Hide();
            return true;
        }
        if (keyData == (Keys.Alt | Keys.Up)) { StepPreview(-1); return true; }
        if (keyData == (Keys.Alt | Keys.Down)) { StepPreview(+1); return true; }
        if (keyData == Keys.Space && _results.Focused) { ShowStandalonePreview(); return true; }
        if (keyData == (Keys.Alt | Keys.Left) || (_results.Focused && keyData == Keys.Back)) { GoBack(); return true; }
        if (keyData == (Keys.Control | Keys.F)) { _query.Focus(); _query.SelectAll(); return true; }
        if (_results.Focused && keyData == (Keys.Control | Keys.Shift | Keys.C)) { RunAction(CopySelectedPath); return true; }
        if (_results.Focused && keyData == (Keys.Control | Keys.C)) { RunAction(CopySelectedFile); return true; }
        if (_query.Focused && keyData == Keys.Down && _results.Items.Count > 0)
        {
            _results.Items[0].Selected = true;
            _results.Items[0].Focused = true;
            _results.Focus();
            SchedulePreviewForSelection();
            return true;
        }
        if ((_query.Focused || _results.Focused) && keyData is Keys.Enter or (Keys.Control | Keys.Enter))
        {
            var row = _results.SelectedItems.Count > 0 ? _results.SelectedItems[0]
                : (_results.Items.Count > 0 ? _results.Items[0] : null);
            if (row?.Tag is FileSearchResult result)
            {
                if (keyData == (Keys.Control | Keys.Enter)) Reveal(result);
                else if (result.IsFolder) EnterFolder(result.FullPath);
                else Open(result);
            }
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0319) // WM_APPCOMMAND
        {
            var cmd = (int)((m.LParam.ToInt64() >> 16) & 0xFFF);
            if (cmd == 1) // APPCOMMAND_BROWSER_BACKWARD (mouse back button)
            {
                GoBack();
                m.Result = (IntPtr)1;
                return;
            }
        }
        base.WndProc(ref m);
        if (m.Msg != 0x84 || m.Result != (IntPtr)1 || WindowState == FormWindowState.Maximized) return; // WM_NCHITTEST
        var packed = m.LParam.ToInt64();
        var p = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
        m.Result = (IntPtr)FilePreviewPopup.ResizeHit(p, ClientSize, Padding.Left);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible && !Disposing && !IsDisposed)
        {
            CancelRead();
            CancelPendingPreview();
            Application.Idle -= WarmOnIdle;
            if (_previewOrigin == null)
            {
                _activePreviewPath = null;
                _preview.Clear();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.Idle -= WarmOnIdle;
            CancelRead();
            CancelPendingPreview();
            _debounce.Dispose();
            _previewDebounce.Dispose();
            _previewPopup?.Dispose();
            _ancestors.Dispose();
            _favoritesMenu.Dispose();
            _menu.Dispose();
            _toolTips.Dispose();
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
