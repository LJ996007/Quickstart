namespace Quickstart.UI;

using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.Models;
using Quickstart.Utils;

public sealed partial class FileSearchPopup : Form
{
    private readonly ConfigManager _config;
    private readonly ProcessLauncher _launcher;
    private readonly EverythingSearchClient _client = new();
    private readonly SearchQueryBox _query = new() { Dock = DockStyle.Fill, CueText = "搜索本机文件、文件夹（支持 Everything 搜索语法）" };
    private readonly ComboBox _filter = new RoundedComboBox { AccessibleName = "文件类型" };
    private readonly ComboBox _sort = new RoundedComboBox { AccessibleName = "排序方式" };
    private readonly ListView _results = new FileSearchListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, BorderStyle = BorderStyle.None,
        OwnerDraw = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, BackColor = UiTheme.Card, ForeColor = UiTheme.TextPrimary };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _previous = new() { Text = "上一页", AutoSize = true, Enabled = false };
    private readonly Button _next = new() { Text = "下一页", AutoSize = true, Enabled = false };
    private readonly Button _external = new() { Text = "在 Everything 中打开", AutoSize = true };
    private readonly TableLayoutPanel _navigation = new() { Dock = DockStyle.Fill, ColumnCount = 4, Visible = false };
    private readonly Button _back = new FileSearchIconButton(FileSearchGlyph.Back, "返回（Alt+左箭头）");
    private readonly Button _up = new FileSearchIconButton(FileSearchGlyph.Up, "上一级（Alt+上箭头）");
    private readonly Button _returnToSearch = new() { Text = "搜索结果", AutoSize = true };
    private readonly TextBox _location = new() { Dock = DockStyle.Fill, ReadOnly = true, AccessibleName = "当前文件夹" };
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 55 };
    private readonly SearchResultIcons? _shellIcons;
    private readonly Dictionary<string, string> _displayNames = new(StringComparer.Ordinal);
    private (int Width, Font? Font) _nameMetrics;
    private readonly ImageList _icons = new() { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(20, 20) };
    private readonly ContextMenuStrip _menu = new();
    private readonly OfficePreviewPane _preview = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _contentHost = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = UiTheme.Card };
    private readonly Panel _previewSplitter = new() { Dock = DockStyle.Left, Width = 5, Cursor = Cursors.VSplit, Visible = false, BackColor = UiTheme.Card };
    private readonly Panel _previewHost = new() { Dock = DockStyle.Fill, Visible = false, BackColor = UiTheme.Card };
    private readonly System.Windows.Forms.Timer _previewDebounce = new() { Interval = 70 };
    private bool _previewExpanded;
    private bool _previewWarm;
    private bool _draggingOut;
    private bool _splitting;
    private int _splitStartX;
    private int _splitStartListWidth;
    private int _listLogicalWidth = 440;
    private Size? _prePreviewBoundsSize;
    private string? _activePreviewPath;
    private FileSearchResult? _pendingPreviewFile;
    private readonly CheckBox _previewEnabled = new FileSearchToggle { Text = "预览", Checked = true, AccessibleName = "文件预览" };
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, RowCount = 6, ColumnCount = 1 };
    private readonly TableLayoutPanel _header = new() { Dock = DockStyle.Fill, ColumnCount = 4 };
    private readonly FileSearchIconButton _pin = new(FileSearchGlyph.Pin, "置顶");
    private readonly TableLayoutPanel _top = new() { Dock = DockStyle.Fill, ColumnCount = 4 };
    private readonly TableLayoutPanel _footer = new() { Dock = DockStyle.Fill, ColumnCount = 4 };
    private readonly Label _title = new() { Text = "本地搜索", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly FileSearchIconButton _maximize = new(FileSearchGlyph.Maximize, "最大化");
    private readonly FileSearchIconButton _close = new(FileSearchGlyph.Close, "关闭");
    private readonly ToolTip _toolTip = new();
    private bool _layoutReady;
    private CancellationTokenSource? _searchCts;
    private int _revision;
    private uint _offset;
    private bool _changing;
    private string? _folder;
    private FileSearchPage? _page;
    private FileSearchResult[] _promoted = [];
    private FileSearchPage? _rankedWindow;
    private FileSearchRanking? _ranking;
    private readonly Stack<SearchView> _history = new();
    private SearchView? _searchView;
    private sealed record SearchView(string? Folder, string Query, int Filter, int Sort, uint Offset,
        string? Selection, FileSearchPage? Page, FileSearchResult[] Promoted, ListViewport Scroll,
        FileSearchPage? RankedWindow, FileSearchRanking? Ranking);
    private readonly CheckBox _dialogMode = new() { AutoSize = true, Dock = DockStyle.Fill, Visible = false };
    private FileDialogTarget? _dialogTarget;
    private bool _detectingDialog;
    private bool _dialogDetectionFailed;
    private string? _dialogDetectionError;
    private bool _navigating;
    private int _showSession;
    private CancellationTokenSource? _dialogProbe;

    public FileSearchPopup(ConfigManager config, ProcessLauncher launcher) : this(config, launcher, false) { }

    public FileSearchPopup(ConfigManager config, ProcessLauncher launcher, bool compact)
    {
        _compact = compact;
        if (compact) _shellIcons = new(_results);
        SuspendLayout();
        foreach (var panel in new[] { _layout, _top, _footer, _header, _navigation }) panel.SuspendLayout();
        _config = config;
        _launcher = launcher;
        Text = "Quickstart · 本地搜索";
        Font = UiTheme.CreateFont(9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(900, 720);
        MinimumSize = new Size(720, 420);
        FormBorderStyle = FormBorderStyle.None;
        FormStyler.DisablePopupTransitions(this);
        FormStyler.ApplyPopupFrame(this);
        DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = false;
        KeyPreview = true;
        _filter.Items.AddRange(["全部", "文件", "文件夹"]);
        _sort.Items.AddRange(["智能排序", "最近修改", "文件最大", "名称排序"]);
        _filter.SelectedIndex = _sort.SelectedIndex = 0;
        foreach (var row in new[] { _header, _top, _navigation, _footer })
        {
            row.RowCount = 1;
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        }
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
        _header.Controls.Add(_title, 0, 0);
        _header.Controls.Add(_pin, 1, 0);
        _header.Controls.Add(_maximize, 2, 0);
        _header.Controls.Add(_close, 3, 0);
        _pin.Click += (_, _) =>
        {
            TopMost = !TopMost;
            if (_standalonePreview is { Alongside: true }) _standalonePreview.SyncTopMost();
            _pin.BackColor = TopMost ? UiTheme.SelectionFill : UiTheme.Card;
            _pin.AccessibleName = TopMost ? "取消置顶" : "置顶";
            _toolTip.SetToolTip(_pin, _pin.AccessibleName);
            _pin.Invalidate();
        };
        _title.Font = UiTheme.CreateWindowTitleFont();
        _header.MouseDown += BeginWindowDrag;
        _title.MouseDown += BeginWindowDrag;
        _header.DoubleClick += (_, _) => ToggleMaximize();
        _title.DoubleClick += (_, _) => ToggleMaximize();
        _maximize.Click += (_, _) => ToggleMaximize();
        _close.Click += (_, _) => Hide();
        foreach (var control in new Control[] { _title, _pin, _maximize, _close }) { control.Margin = Padding.Empty; control.Dock = DockStyle.Fill; }
        _top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 3; i++) _top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _top.Controls.Add(new FileSearchField(_query, true, compact), 0, 0);
        _top.Controls.Add(_filter, 1, 0);
        _top.Controls.Add(_sort, 2, 0);
        _top.Controls.Add(_previewEnabled, 3, 0);
        _footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 3; i++) _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _external.Click += async (_, _) => await OpenExternalAsync();
        _footer.Controls.Add(_status, 0, 0);
        _footer.Controls.Add(_previous, 1, 0);
        _footer.Controls.Add(_next, 2, 0);
        _footer.Controls.Add(_external, 3, 0);
        _status.Margin = Padding.Empty;
        _status.ForeColor = UiTheme.TextSecondary;
        for (var i = 0; i < 3; i++) _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _navigation.Controls.Add(_back, 0, 0);
        _navigation.Controls.Add(_up, 1, 0);
        _navigation.Controls.Add(_returnToSearch, 2, 0);
        _navigation.Controls.Add(new FileSearchField(_location, false), 3, 0);
        _back.Click += async (_, _) => await GoBackAsync();
        _up.Click += async (_, _) => await GoUpAsync();
        _returnToSearch.Click += async (_, _) => await ReturnToSearchAsync();
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        _layout.Controls.Add(_header, 0, 0);
        _layout.Controls.Add(_dialogMode, 0, 1);
        _layout.Controls.Add(_top, 0, 2);
        _layout.Controls.Add(_navigation, 0, 3);
        _results.Margin = Padding.Empty;
        _preview.UseEmbeddedToolbar();
        _preview.OpenRequested += (_, _) => RunAction(OpenSelected);
        _preview.NavigatePreviousRequested += (_, _) => StepPreview(-1);
        _preview.NavigateNextRequested += (_, _) => StepPreview(+1);
        _preview.DetachRequested += (_, _) => ShowStandalonePreview();
        _preview.CloseRequested += (_, _) => CollapsePreview(focusList: true);
        _preview.EscapeRequested += (_, _) => CollapsePreview(focusList: true);
        _previewHost.Controls.Add(_preview);
        _contentHost.Controls.Add(_previewHost);
        _contentHost.Controls.Add(_previewSplitter);
        _contentHost.Controls.Add(_results);
        _layout.Controls.Add(_contentHost, 0, 4);
        _layout.Controls.Add(_footer, 0, 5);
        Controls.Add(_layout);
        _previewSplitter.Paint += PaintPreviewSplitter;
        _previewSplitter.MouseDown += BeginPreviewSplit;
        _previewSplitter.MouseMove += MovePreviewSplit;
        _previewSplitter.MouseUp += EndPreviewSplit;
        _previewSplitter.MouseCaptureChanged += (_, _) => { if (!_previewSplitter.Capture) _splitting = false; };
        _previewDebounce.Tick += (_, _) =>
        {
            _previewDebounce.Stop();
            var pending = _pendingPreviewFile;
            _pendingPreviewFile = null;
            if (pending != null && Visible && CanPreview) ShowEmbeddedPreview(pending);
        };
        _results.Columns.Add("名称", 250);
        _results.Columns.Add("所在文件夹", 330);
        _results.Columns.Add("大小", 85);
        _results.Columns.Add("修改时间", 145);
        _results.SmallImageList = _icons;
        _results.Resize += (_, _) => ResizeColumns();
        _results.DrawColumnHeader += DrawResultHeader;
        _results.DrawItem += DrawResultRow;
        _results.DrawSubItem += DrawResultSubItem;
        _results.ColumnWidthChanging += (_, e) => { e.Cancel = true; e.NewWidth = _results.Columns[e.ColumnIndex].Width; };
        _query.CompositionChanged += (_, _) => ScheduleSearch(committed: !_query.Composing);
        var previousText = _query.Text;
        _query.TextChanged += (_, _) =>
        {
            var text = _query.Text;
            // Paste and whole-query replacements need no pause for the next keystroke.
            var batch = text.Length > 1 && (text.Length > previousText.Length + 1 ||
                !text.StartsWith(previousText, StringComparison.Ordinal) && !previousText.StartsWith(text, StringComparison.Ordinal));
            previousText = text;
            ScheduleSearch(committed: batch);
        };
        _filter.SelectedIndexChanged += (_, _) => ScheduleSearch();
        _sort.SelectedIndexChanged += (_, _) => ScheduleSearch();
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await SearchAsync(); };
        _previous.Click += async (_, _) => { _offset -= EverythingIpcProtocol.PageSize; await SearchAsync(); };
        _next.Click += async (_, _) => { _offset += EverythingIpcProtocol.PageSize; await SearchAsync(); };
        _results.ItemDrag += OnResultItemDrag;
        _results.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && _results.GetItemAt(e.X, e.Y) != null)
            {
                CancelPendingPreview();
                RunAction(OpenSelected);
            }
        };
        _results.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.XButton1) _ = GoBackAsync();
        };
        _results.MouseClick += (_, e) => { if (e.Button != MouseButtons.Left || _results.GetItemAt(e.X, e.Y) == null) return;
            if (_compact && ModifierKeys.HasFlag(Keys.Control)) RunAction(LocateSelected); else PreviewSelected(immediate: true); };
        _results.KeyUp += (_, e) => { if (e.KeyCode is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown) PreviewSelected(immediate: false); };
        _previewEnabled.CheckedChanged += (_, _) =>
        {
            UpdatePreviewToggle();
            if (_previewEnabled.Checked) PreviewSelected(immediate: true);
        };
        _dialogMode.CheckedChanged += (_, _) => UpdatePreviewToggle();
        _query.KeyDown += (_, e) =>
        {
            if (!_query.Composing && e.KeyCode == Keys.Down && _results.Items.Count > 0)
            {
                _results.Focus(); _results.Items[0].Selected = true; _results.Items[0].Focused = true;
                PreviewSelected(immediate: false);
                e.SuppressKeyPress = true;
            }
        };
        AddMenu("打开（Enter）", OpenSelected);
        AddMenu("打开所在位置（Ctrl+Enter）", LocateSelected);
        AddMenu("复制完整路径（Ctrl+C）", CopySelectedPath);
        AddMenu("加入 Quickstart 收藏", AddSelectedFavorite);
        AddMenu(ExternalFolderLabel, () => { if (Selected is { IsFolder: true } folder) OpenExternalFolder(folder.FullPath); });
        _results.ContextMenuStrip = _menu;
        _menu.Opening += (_, e) =>
        {
            e.Cancel = Selected == null;
            _menu.Items[0].Text = UseDialog ? "跳转到此目录（Enter）" : Selected?.IsFolder == true ? "进入文件夹（Enter）" : "打开（Enter）";
            _menu.Items[1].Text = UseDialog ? "跳转到所在目录（Ctrl+Enter）" : "打开所在位置（Ctrl+Enter）";
            _menu.Items[4].Visible = !UseDialog && Selected?.IsFolder == true;
            _menu.Items[4].Text = ExternalFolderLabel;
        };
        _results.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            CancelPendingPreview();
            _results.SelectedItems.Clear();
            var item = _results.GetItemAt(e.X, e.Y);
            if (item != null) item.Selected = true;
        };
        _toolTip.SetToolTip(_back, "返回（Alt+左箭头）");
        _toolTip.SetToolTip(_up, "上一级（Alt+上箭头）");
        _toolTip.SetToolTip(_returnToSearch, "返回原搜索结果");
        _toolTip.SetToolTip(_maximize, "最大化 / 还原");
        _toolTip.SetToolTip(_pin, "置顶");
        _toolTip.SetToolTip(_close, "关闭（Esc）");
        _status.TextChanged += (_, _) => _toolTip.SetToolTip(_status, _status.Text);
        UiTheme.StyleMenu(_menu);
        _menu.Font = Font;
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        VisibleChanged += (_, _) =>
        {
            if (Visible || Disposing || IsDisposed) return;
            _debounce.Stop(); _searchCts?.Cancel(); _revision++;
            _dialogProbe?.Cancel();
            Application.Idle -= WarmPreviewOnIdle;
            CancelPendingPreview();
            if (_returnFromPreview == null)
            {
                _activePreviewPath = null;
                _preview.Clear();
                if (_previewExpanded) SetPreviewExpanded(false, resizeWindow: false);
            }
        };
        if (_compact) ConfigureMiddleSearch();
        foreach (var panel in new[] { _navigation, _header, _footer, _top, _layout }) panel.ResumeLayout(false);
        _layoutReady = true;
        ApplyScaledLayout();
        ResumeLayout(true);
        UpdatePreviewToggle();
    }

    private int S(int value) => (int)Math.Round(value * DeviceDpi / 96d);

    private void ApplyScaledLayout()
    {
        if (!_layoutReady) return;
        SuspendLayout();
        if (_compact)
        {
            ApplyMiddleLayout();
            ResumeLayout(true);
            return;
        }
        Padding = new Padding(S(6));
        _layout.Padding = new Padding(S(8), 0, S(8), S(2));
        _layout.Margin = Padding.Empty;
        foreach (var row in new[] { 0, 2, 5 }) _layout.RowStyles[row].Height = S(48);
        _layout.RowStyles[3].Height = _folder == null ? 0 : S(48);
        foreach (var panel in new[] { _header, _top, _navigation }) panel.Margin = new Padding(0, 0, 0, S(12));
        _layout.RowStyles[0].Height = S(UiTheme.TitleButtonHeight) + S(9);
        _layout.RowStyles[5].Height = S(42);
        _header.Margin = new Padding(0, 0, 0, S(9));
        _footer.Margin = new Padding(0, S(6), 0, 0);
        _header.ColumnStyles[1].Width = S(UiTheme.TitleButtonWidth);
        _header.ColumnStyles[2].Width = _header.ColumnStyles[3].Width = S(UiTheme.TitleButtonWidth) + S(UiTheme.TitleButtonGap);
        foreach (var combo in new[] { _filter, _sort })
        {
            combo.Margin = new Padding(S(8), 0, 0, 0);
            combo.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            combo.ItemHeight = S(28);
            combo.ItemHeight = Math.Max(S(20), combo.ItemHeight + S(36) - combo.Height);
            combo.DropDownHeight = S(180);
        }
        _filter.Width = S(88);
        _sort.Width = S(128);
        _previewEnabled.Size = new Size(S(64), S(36));
        _previewEnabled.Margin = new Padding(S(8), 0, 0, 0);
        foreach (var button in new[] { _previous, _next, _external, _returnToSearch }) StyleTextButton(button);
        _previous.Margin = _next.Margin = _external.Margin = new Padding(S(8), 0, 0, 0);
        _back.Size = _up.Size = new Size(S(36), S(36));
        _back.Margin = _up.Margin = _returnToSearch.Margin = new Padding(0, 0, S(8), 0);
        _back.AutoSize = _up.AutoSize = false;
        _title.Margin = _pin.Margin = Padding.Empty;
        _maximize.Margin = _close.Margin = new Padding(S(UiTheme.TitleButtonGap), 0, 0, 0);
        _results.Margin = Padding.Empty;
        _dialogMode.Margin = new Padding(0, 0, 0, _dialogMode.Visible ? S(12) : 0);
        ResumeLayout(true);
        ResizeColumns();
    }

    private void StyleTextButton(Button button)
    {
        button.AutoSize = false;
        button.MinimumSize = Size.Empty;
        button.Size = new Size(Math.Max(S(64), TextRenderer.MeasureText(button.Text, Font).Width + S(24)), S(36));
        UiTheme.StyleFlatButton(button, UiTheme.Card);
        button.ForeColor = UiTheme.TextSecondary;
    }

    private void DrawResultHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using var background = new SolidBrush(UiTheme.SurfaceAlt);
        e.Graphics.FillRectangle(background, e.Bounds);
        var bounds = Rectangle.Inflate(e.Bounds, -S(10), 0);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, Font, bounds, UiTheme.TextSecondary,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void DrawResultRow(object? sender, DrawListViewItemEventArgs e)
    {
        // The compact list suppresses native hover tracking and paints each cell in DrawSubItem.
        if (_compact) return;
        // Native hover redraws can request only DrawItem, without DrawSubItem.
        // Paint the complete row here so the selection never flashes back to native colors.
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
        // Scroll/column resizing can repaint only cells. The row callback alone
        // cannot supply their contents once the native control clears that area.
        if (e.Item != null && e.Bounds.Width > 0)
            DrawResultCell(e.Graphics, e.Item, e.ColumnIndex, e.Bounds);
    }

    private void DrawResultCell(Graphics graphics, ListViewItem item, int column, Rectangle cell)
    {
        var isPreviewing = _previewExpanded && item.Tag is FileSearchResult r && !string.IsNullOrEmpty(_activePreviewPath)
            && string.Equals(r.FullPath, _activePreviewPath, StringComparison.OrdinalIgnoreCase);
        var isSelected = item.Selected || isPreviewing;
        using var background = new SolidBrush(isSelected ? UiTheme.SelectionFill : UiTheme.Card);
        graphics.FillRectangle(background, cell);
        if (column == 0 && isPreviewing)
        {
            using var bar = new SolidBrush(UiTheme.Accent);
            graphics.FillRectangle(bar, cell.Left, cell.Top + S(4), Math.Max(2, S(3)), Math.Max(4, cell.Height - S(8)));
        }
        var bounds = Rectangle.Inflate(cell, -S(10), 0);
        if (column == 0)
        {
            if (_shellIcons != null && item.Tag is FileSearchResult result)
            {
                if (_shellIcons.ForRow(result) is { } icon)
                    graphics.DrawIcon(icon, new Rectangle(bounds.Left, bounds.Top + (bounds.Height - S(20)) / 2, S(20), S(20)));
            }
            else if (_icons.Images.ContainsKey(item.ImageKey))
                graphics.DrawImage(_icons.Images[item.ImageKey]!, bounds.Left, bounds.Top + (bounds.Height - S(20)) / 2, S(20), S(20));
            bounds.X += S(30);
            bounds.Width = Math.Max(0, bounds.Width - S(30));
        }
        if (bounds.Width <= 0) return;
        var text = item.SubItems[column].Text;
        if (column == 0)
        {
            if (_nameMetrics != (bounds.Width, Font))
            {
                _nameMetrics = (bounds.Width, Font);
                _displayNames.Clear();
            }
            if (!_displayNames.TryGetValue(text, out var label))
                _displayNames[text] = label = FolderPathLabel.Compact(text, Font, bounds.Width, preferPrefix: true);
            text = label;
        }
        TextRenderer.DrawText(graphics, text, Font, bounds,
            isSelected ? UiTheme.AccentText : column == 0 ? UiTheme.TextPrimary : UiTheme.TextSecondary,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            (column == 0 ? TextFormatFlags.NoPadding : TextFormatFlags.EndEllipsis));
        if (column == 0 && item.Focused && _results.Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(cell, -1, -1));
    }

    private void BeginWindowDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Clicks > 1) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
    }

    private void ToggleMaximize()
    {
        MaximizedBounds = Screen.FromControl(this).WorkingArea;
        WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        _maximize.Glyph = WindowState == FormWindowState.Maximized ? FileSearchGlyph.Restore : FileSearchGlyph.Maximize;
        _maximize.AccessibleName = WindowState == FormWindowState.Maximized ? "还原" : "最大化";
        _maximize.Invalidate();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyScaledLayout();
        FitToWorkingArea(Screen.FromControl(this));
        ResizeColumns();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // AutoScale has finished; settle location and metrics before the first visible paint.
        _metricsDpi = 0;
        ApplyScaledLayout();
        FitToWorkingArea(Screen.FromControl(this));
        ResizeColumns();
    }

    private void FitToWorkingArea(Screen screen)
    {
        if (_compact) { FitMiddleSearch(); return; }
        var area = screen.WorkingArea;
        MinimumSize = new Size(Math.Min(S(720), area.Width), Math.Min(S(420), area.Height));
        MaximizedBounds = area;
        if (WindowState != FormWindowState.Normal) return;
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (_title != null) _title.Text = Text.Replace("Quickstart · ", "", StringComparison.Ordinal);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0319) // WM_APPCOMMAND
        {
            var cmd = (int)((m.LParam.ToInt64() >> 16) & 0xFFF);
            if (cmd == 1) // APPCOMMAND_BROWSER_BACKWARD
            {
                _ = GoBackAsync();
                m.Result = (IntPtr)1;
                return;
            }
        }
        base.WndProc(ref m);
        if (_compact || m.Msg != 0x84 || m.Result != (IntPtr)1 || WindowState == FormWindowState.Maximized) return;
        var packed = m.LParam.ToInt64();
        var point = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
        var grip = S(6);
        var left = point.X < grip;
        var right = point.X >= ClientSize.Width - grip;
        var top = point.Y < grip;
        var bottom = point.Y >= ClientSize.Height - grip;
        var hit = top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17
            : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 1;
        m.Result = (IntPtr)hit;
    }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private bool CanPreview => Visible && _previewEnabled.Checked && !UseDialog && !_detectingDialog && !_dialogDetectionFailed;

    internal Task WarmPreviewIfPreviouslyUsedAsync() => _previewEnabled.Checked
        ? _preview.WarmUpIfPreviouslyUsedAsync() : Task.CompletedTask;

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

    private void PaintPreviewSplitter(object? sender, PaintEventArgs e)
    {
        e.Graphics.Clear(UiTheme.Card);
        var x = _previewSplitter.Width / 2;
        using var pen = new Pen(UiTheme.BorderSubtle);
        e.Graphics.DrawLine(pen, x, 0, x, _previewSplitter.Height);
    }

    private void BeginPreviewSplit(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !_previewExpanded) return;
        _splitting = true;
        _splitStartX = _previewSplitter.PointToScreen(e.Location).X;
        _splitStartListWidth = _results.Width;
        _previewSplitter.Capture = true;
    }

    private void MovePreviewSplit(object? sender, MouseEventArgs e)
    {
        if (!_splitting || !_previewSplitter.Capture) return;
        var dx = _previewSplitter.PointToScreen(e.Location).X - _splitStartX;
        var minW = S(260);
        var maxW = Math.Max(minW, _contentHost.ClientSize.Width - S(340));
        var next = Math.Clamp(_splitStartListWidth + dx, minW, maxW);
        if (_results.Width != next)
        {
            _results.Width = next;
            _listLogicalWidth = (int)Math.Round(next * 96d / DeviceDpi);
            ResizeColumns();
        }
    }

    private void EndPreviewSplit(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _splitting = false;
        _previewSplitter.Capture = false;
    }

    private void CancelPendingPreview()
    {
        _previewDebounce.Stop();
        _pendingPreviewFile = null;
    }

    private void PreviewSelected(bool immediate = true)
    {
        CancelPendingPreview();
        if (!CanPreview) return;
        if (Selected is not { IsFolder: false } file)
        {
            UpdatePreviewNavigationState();
            return;
        }
        if (immediate) ShowEmbeddedPreview(file);
        else
        {
            _pendingPreviewFile = file;
            _previewDebounce.Start();
        }
    }

    private void ShowEmbeddedPreview(FileSearchResult file)
    {
        CancelPendingPreview();
        if (!CanPreview || file.IsFolder) return;
        if (!FilePreviewPopup.CanPreviewFile(file, out var reason))
        {
            _status.Text = reason;
            if (_previewExpanded)
            {
                _activePreviewPath = null;
                _preview.Clear(reason);
                _results.Invalidate();
                UpdatePreviewNavigationState();
            }
            return;
        }
        if (string.Equals(_activePreviewPath, file.FullPath, StringComparison.OrdinalIgnoreCase) && _previewExpanded)
        {
            UpdatePreviewNavigationState();
            return;
        }
        _activePreviewPath = file.FullPath;
        if (!_previewExpanded)
            SetPreviewExpanded(true, resizeWindow: true);
        _results.Invalidate();
        UpdatePreviewNavigationState();
        _ = _preview.PreviewAsync(file.FullPath);
    }

    private void SetPreviewExpanded(bool expanded, bool resizeWindow)
    {
        if (_previewExpanded == expanded && _previewHost.Visible == expanded) return;
        _previewExpanded = expanded;
        _previewSplitter.Visible = expanded;
        _previewHost.Visible = expanded;
        _results.Dock = expanded ? DockStyle.Left : DockStyle.Fill;
        if (resizeWindow && Visible)
        {
            if (_compact)
            {
                FitMiddleSearch();
                if (expanded)
                {
                    var listW = Math.Clamp(S(_listLogicalWidth), S(280), Math.Max(S(280), _contentHost.ClientSize.Width * 45 / 100));
                    _results.Width = listW;
                }
            }
            else
            {
                var area = Screen.FromControl(this).WorkingArea;
                if (expanded)
                {
                    if (WindowState == FormWindowState.Normal)
                    {
                        _prePreviewBoundsSize ??= Size;
                        var targetW = Math.Min(area.Width - S(16), Math.Max(Width, S(1320)));
                        var targetH = Math.Min(area.Height - S(16), Math.Max(Height, S(780)));
                        var left = Math.Clamp(Left, area.Left + S(8), Math.Max(area.Left + S(8), area.Right - S(8) - targetW));
                        var top = Math.Clamp(Top, area.Top + S(8), Math.Max(area.Top + S(8), area.Bottom - S(8) - targetH));
                        Bounds = new Rectangle(left, top, targetW, targetH);
                    }
                    var listW = Math.Clamp(S(_listLogicalWidth), S(300), Math.Max(S(300), _contentHost.ClientSize.Width * 44 / 100));
                    _results.Width = listW;
                }
                else if (WindowState == FormWindowState.Normal && _prePreviewBoundsSize is { } saved)
                {
                    _prePreviewBoundsSize = null;
                    Size = new Size(Math.Min(saved.Width, area.Width), Math.Min(saved.Height, area.Height));
                }
            }
        }
        else if (expanded)
        {
            var listW = Math.Clamp(S(_listLogicalWidth), S(280), Math.Max(S(280), _contentHost.ClientSize.Width * 44 / 100));
            _results.Width = listW;
        }
        ResizeColumns();
    }

    private void CollapsePreview(bool focusList)
    {
        CancelPendingPreview();
        _activePreviewPath = null;
        _preview.Clear("选择文件预览");
        if (_previewExpanded)
            SetPreviewExpanded(false, resizeWindow: true);
        _results.Invalidate();
        if (focusList && Visible) _results.Focus();
    }

    private void WarmPreviewFor(FileSearchPage page)
    {
        if (_previewWarm || !CanPreview || !page.Items.Any(item => !item.IsFolder && OfficePreviewDocument.IsSupported(item.FullPath))) return;
        Application.Idle -= WarmPreviewOnIdle;
        Application.Idle += WarmPreviewOnIdle;
    }

    private void WarmPreviewOnIdle(object? sender, EventArgs e)
    {
        Application.Idle -= WarmPreviewOnIdle;
        if (!Visible || Disposing || IsDisposed) return;
        _previewWarm = true;
        _ = _preview.WarmUpAsync();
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
        if (_standalonePreview is { IsDisposed: false, Visible: true })
            _standalonePreview.SetNavigationState(true, canPrev, canNext);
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

        if (_standalonePreview is { IsDisposed: false, Visible: true })
        {
            RememberPreviewSearch();
            _standalonePreview.ShowFile(file.FullPath, Bounds);
            UpdatePreviewNavigationState();
        }
        else
        {
            ShowEmbeddedPreview(file);
        }
    }

    private void UpdatePreviewToggle()
    {
        _previewEnabled.Enabled = !UseDialog && !_dialogDetectionFailed;
        _toolTip.SetToolTip(_previewEnabled, "单击文件或按方向键时在右侧分栏预览（空格弹出独立窗口）");
        if (!CanPreview) CollapsePreview(focusList: false);
    }

    private void ResizeColumns()
    {
        if (_results.Columns.Count != 4 || (_compact && !_results.Visible)) return;
        var scale = DeviceDpi / 96d;
        int S(int value) => (int)Math.Round(value * scale);
        var width = Math.Max(0, _results.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
        void SetWidth(int column, int value) { if (_results.Columns[column].Width != value) _results.Columns[column].Width = value; }
        var size = width >= S(440) ? S(68) : 0;
        var modified = width >= S(680) ? S(136) : 0;
        var parent = _folder == null && width >= S(500) ? Math.Min(S(250), width / 5) : 0;
        SetWidth(0, width - size - modified - parent);
        SetWidth(1, parent);
        SetWidth(2, size);
        SetWidth(3, modified);
        var iconSize = Math.Clamp(S(30), 16, 96);
        if (_icons.ImageSize.Width != iconSize)
        {
            // ImageSize recreates the native image list and drops its images on a DPI change.
            _icons.ImageSize = new Size(iconSize, iconSize);
            _icons.Images.Clear();
            foreach (ListViewItem item in _results.Items)
                if (!_compact && item.Tag is FileSearchResult result) item.ImageKey = EnsureResultIcon(result);
            _results.Invalidate();
        }
    }

    public Task ShowFolderAsync(string folder)
    {
        ShowSearchCore("", IntPtr.Zero, detectDialog: false, folder, selectAll: true);
        return SearchAsync();
    }

    public void ShowSearch(string query = "", IntPtr sourceWindow = default, bool detectDialog = true, bool selectAll = true)
        => ShowSearchCore(query, sourceWindow, detectDialog, initialFolder: null, selectAll: selectAll);

    private void ShowSearchCore(string query, IntPtr sourceWindow, bool detectDialog, string? initialFolder, bool selectAll)
    {
        SearchUsage.Refresh();
        if (sourceWindow == IntPtr.Zero) sourceWindow = FileDialogNavigator.CaptureForegroundWindow();
        var session = ++_showSession;
        _dialogProbe?.Cancel();
        _dialogProbe?.Dispose();
        _dialogProbe = new CancellationTokenSource();
        _dialogTarget = null;
        _dialogMode.Visible = false;
        _dialogMode.Checked = false;
        _dialogDetectionFailed = false;
        _dialogDetectionError = null;
        _detectingDialog = detectDialog && _config.Config.FileDialogNavigationEnabled;
        Text = "Quickstart · 本地搜索";
        _changing = true;
        _folder = null;
        _page = null;
        _history.Clear();
        _searchView = null;
        ResetRanking();
        _query.Text = query;
        _filter.SelectedIndex = 0;
        _offset = 0;
        _changing = false;
        if (initialFolder != null)
        {
            // Establish folder mode before the first visible frame. Showing the
            // search layout and then inserting navigation caused a visible jump.
            var search = CaptureView();
            _searchView = search;
            _history.Push(search);
            _folder = initialFolder;
        }
        UpdateNavigation();
        if (!_compact) PositionSearchWindow();
        // Drop the previous session's rows before the first visible frame.
        CancelPendingSearch();
        ActiveControl = _query;
        Show();
        WindowActivator.TryForceForeground(Handle);
        _query.Focus();
        if (selectAll) _query.SelectAll();
        else _query.SelectionStart = _query.TextLength;
        if (initialFolder == null) _status.Text = string.IsNullOrWhiteSpace(query) ? "输入关键词开始搜索" : "正在搜索…";
        if (initialFolder == null && !string.IsNullOrWhiteSpace(query)) _ = SearchAsync();
        if (_detectingDialog) _ = DetectDialogAsync(sourceWindow, session, _dialogProbe.Token);
        else UpdatePreviewToggle();
    }

    private void PositionSearchWindow()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(S(720), area.Width), Math.Min(S(420), area.Height));
        MaximizedBounds = area;
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        var spare = area.Width - Width;
        Location = new Point(area.Left + Math.Max(0, spare / 2), area.Top + Math.Max(0, (area.Height - Height) / 3));
    }

    private bool UseDialog => _dialogTarget != null && _dialogMode.Checked;

    private async Task DetectDialogAsync(IntPtr source, int session, CancellationToken token)
    {
        try
        {
            // Resolving the foreground window and starting the probe process can both
            // block. Keep the captured HWND and return to the UI only to apply its result.
            var target = await Task.Run(() => FileDialogNavigator.DetectAsync(source, token), token);
            if (IsDisposed || session != _showSession || token.IsCancellationRequested) return;
            _dialogTarget = target;
            if (target != null)
            {
                _dialogMode.Text = $"跳转到 {target.Description} · 保留原文件名，不自动打开或保存";
                _dialogMode.Checked = true;
                _dialogMode.Visible = !_compact || MiddleExpanded;
                Text = $"Quickstart · 为{target.Description}选择目录";
                _filter.SelectedIndex = 2;
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed || session != _showSession || token.IsCancellationRequested) return;
            _dialogDetectionFailed = true;
            _dialogDetectionError = ex is OperationCanceledException ? "识别文件对话框超时，请重新呼出搜索。" : $"无法识别文件对话框：{ex.GetBaseException().Message}";
            _status.Text = _dialogDetectionError;
        }
        finally
        {
            if (!IsDisposed && session == _showSession)
            {
                _detectingDialog = false;
                UpdatePreviewToggle();
            }
        }
    }

    private string EffectiveQuery => new FileSearchTerms(_query.Text).EverythingQuery(_filter.SelectedIndex);

    private void ResetRanking()
    {
        _ranking = null;
        _rankedWindow = null;
        _promoted = [];
    }

    private SearchView CaptureView() => new(_folder, _query.Text, _filter.SelectedIndex, _sort.SelectedIndex,
        _offset, Selected?.FullPath, _page, _promoted, ListViewport.Capture(_results), _rankedWindow, _ranking);

    private string ExternalFolderLabel => _config.Config.DefaultOpenWith == OpenWith.RustyFiles
        ? "在 RustyFiles 中打开" : "在资源管理器中打开";

    private void UpdateNavigation()
    {
        var browsing = _folder != null;
        _navigation.Visible = browsing;
        _back.Enabled = _history.Count > 0;
        _up.Enabled = browsing && Directory.GetParent(_folder!) != null;
        _returnToSearch.Enabled = _searchView != null;
        _location.Text = _folder ?? "";
        _query.CueText = browsing ? "筛选当前文件夹" : _compact ? "搜索应用、文件或文件夹" : "搜索本机文件、文件夹（支持 Everything 搜索语法）";
        _query.AccessibleName = browsing ? "筛选当前文件夹" : "搜索本机文件、文件夹";
        _external.Text = browsing ? ExternalFolderLabel : "在 Everything 中打开";
        _layout.RowStyles[3].Height = browsing ? S(48) : 0;
        if (!_compact) StyleTextButton(_external);
        if (_compact) FitMiddleSearch();
        ResizeColumns();
    }

    private Task BrowseFolderAsync(string folder) => BrowseFolderAndSelectAsync(folder, null);

    private async Task BrowseFolderAndSelectAsync(string folder, string? selection)
    {
        var current = CaptureView();
        if (_folder == null) _searchView = current;
        _history.Push(current);
        _changing = true;
        ResetRanking();
        _folder = folder;
        _query.Clear();
        _filter.SelectedIndex = 0;
        _offset = 0;
        _changing = false;
        UpdateNavigation();
        _results.Focus();
        await SearchAsync(selection);
    }

    private async Task RestoreViewAsync(SearchView view)
    {
        CancelPendingSearch();
        ApplySearchView(view);
        _results.Focus();
        // A return to search restores the exact page without waiting for Everything again.
        if (view.Folder == null && view.Page != null)
        {
            ShowPage(view.Page, view.Selection);
            view.Scroll.Restore(_results);
        }
        else if (_folder != null || !string.IsNullOrWhiteSpace(_query.Text)) await SearchAsync(view.Selection);
        else ScheduleSearch();
    }

    private void ApplySearchView(SearchView view)
    {
        _changing = true;
        _promoted = view.Promoted;
        _ranking = view.Ranking;
        _rankedWindow = view.RankedWindow;
        _folder = view.Folder;
        _query.Text = view.Query;
        _filter.SelectedIndex = view.Filter;
        _sort.SelectedIndex = view.Sort;
        _offset = view.Offset;
        _changing = false;
        UpdateNavigation();
    }

    private async Task GoBackAsync()
    {
        if (_history.TryPop(out var view))
        {
            if (view.Folder == null) _searchView = null;
            await RestoreViewAsync(view);
        }
    }

    private async Task GoUpAsync()
    {
        if (_folder != null && Directory.GetParent(_folder) is { } parent)
        {
            var child = _folder;
            await BrowseFolderAndSelectAsync(parent.FullName, child);
        }
    }

    private async Task ReturnToSearchAsync()
    {
        if (_searchView is not { } view) return;
        _history.Clear();
        _searchView = null;
        await RestoreViewAsync(view);
    }

    private void CancelPendingSearch(bool clearRows = true)
    {
        _debounce.Stop();
        _searchCts?.Cancel();
        _revision++;
        _shellIcons?.NewPage();
        CancelPendingPreview();
        _activePreviewPath = null;
        if (_previewExpanded) _preview.Clear("选择文件预览");
        _page = null;
        _previous.Enabled = _next.Enabled = false;
        if (clearRows) ClearRows();
    }

    private void ClearRows()
    {
        if (_results.Items.Count > 0)
        {
            _results.BeginUpdate();
            try { _results.Items.Clear(); }
            finally { _results.EndUpdate(); }
        }
    }

    private void ScheduleSearch(bool committed = false)
    {
        if (_changing) return;
        if (_query.Composing)
        {
            _debounce.Stop();
            _searchCts?.Cancel();
            _revision++;
            return;
        }
        ResetRanking();
        _offset = 0;
        var searching = _folder != null || !string.IsNullOrWhiteSpace(_query.Text);
        if (Visible && searching && committed) _ = SearchAsync();
        else
        {
            CancelPendingSearch();
            if (Visible && searching) _debounce.Start();
            if (Visible) _status.Text = _folder != null ? "正在读取文件夹…" : searching ? "正在搜索…" : "输入关键词开始搜索";
        }
        if (_compact) FitMiddleSearch();
    }

    private async Task SearchAsync(string? selection = null, bool keepRows = false)
    {
        if (keepRows) _searchCts?.Cancel();
        else CancelPendingSearch(clearRows: false);
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var revision = ++_revision;
        if (!keepRows) _status.Text = _folder != null ? "正在读取文件夹…" : "正在搜索…";
        try
        {
            var terms = new FileSearchTerms(_query.Text);
            if (_sort.SelectedIndex == 0 && (_folder == null ? terms.IsPlain : terms.Text.Length > 0))
                _ranking ??= SearchUsage.Snapshot(_config, terms, _folder);
            var sort = _sort.SelectedIndex switch { 1 => 14u, 2 => 6u, _ => 1u };
            var pending = _folder == null
                ? SearchIndexAsync(sort, selection, Current, cts.Token)
                : LocalFolderBrowser.ReadAsync(_folder, terms.Text, _filter.SelectedIndex,
                    _offset, sort, cts.Token, selection, ranking: _ranking);
            // Start IPC before touching the native list. Cached pages can be swapped in one paint.
            if (!keepRows && !pending.IsCompletedSuccessfully) ClearRows();
            var page = await pending;
            if (!Current()) return;
            if (keepRows && page.HasSameContents(_page)) return;
            var scroll = keepRows ? ListViewport.Capture(_results) : default;
            if (keepRows) selection = Selected?.FullPath;
            if (_results.Focused) selection ??= Selected?.FullPath;
            ShowPage(page, selection);
            if (keepRows) scroll.Restore(_results, selection);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsDisposed && revision == _revision)
            {
                if (keepRows && ex is (DirectoryNotFoundException or UnauthorizedAccessException))
                    CancelPendingSearch();
                _status.Text = _folder != null ? $"无法读取文件夹：{ex.Message}" : ex.Message;
                _previous.Enabled = _offset > 0;
            }
        }
        bool Current() => revision == _revision && !IsDisposed && Visible && !cts.IsCancellationRequested;
    }

    private void ShowPage(FileSearchPage page, string? selection = null)
    {
        _shellIcons?.NewPage();
        _displayNames.Clear();
        _results.BeginUpdate();
        try
        {
            _results.Items.Clear();
            var items = page.Items.AsEnumerable();
            if (_folder == null && _promoted.Length > 0)
            {
                var paths = _promoted.Select(item => item.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                items = items.Where(item => !paths.Contains(item.FullPath));
                if (page.Offset == 0) items = _promoted.Concat(items);
            }
            var rows = items.Select(result =>
            {
                var item = new ListViewItem(result.Name) { Tag = result, ToolTipText = result.Name + "\n" + (Path.GetDirectoryName(result.FullPath) ?? result.FullPath) };
                if (!_compact) item.ImageKey = EnsureResultIcon(result);
                item.SubItems.Add(Path.GetDirectoryName(result.FullPath) ?? result.FullPath);
                item.SubItems.Add(result.IsFolder ? "文件夹" : FormatSize(result.Size));
                item.SubItems.Add(result.ModifiedAt?.ToString("yyyy-MM-dd HH:mm") ?? "—");
                return item;
            }).ToArray();
            _results.Items.AddRange(rows);
            SelectResult(selection);
        }
        finally { _results.EndUpdate(); }
        _page = page;
        if (CanPreview) WarmPreviewFor(page);
        UpdatePreviewNavigationState();
        _offset = page.Offset;
        _previous.Enabled = _offset > 0;
        _next.Enabled = (ulong)_offset + (uint)page.Items.Count < page.Total && page.Items.Count > 0;
        var empty = _folder != null && string.IsNullOrWhiteSpace(_query.Text) && _filter.SelectedIndex == 0
            ? "此文件夹为空" : "未找到匹配结果";
        _status.Text = _dialogDetectionError ?? (_promoted.Length > 0 && _folder == null ? $"第 {_offset / EverythingIpcProtocol.PageSize + 1} 页" : page.Total == 0 ? empty : $"共 {page.Total:N0} 项 · 第 {_offset / EverythingIpcProtocol.PageSize + 1} 页");
    }

    private string EnsureResultIcon(FileSearchResult result)
    {
        var key = result.IsFolder ? "<folder>" : Path.GetExtension(result.FullPath).ToLowerInvariant();
        if (!_icons.Images.ContainsKey(key))
        {
            var icon = result.IsFolder ? IconExtractor.GetIcon("folder", true) : IconExtractor.GetGenericTypeIcon(key);
            _icons.Images.Add(key, icon ?? SystemIcons.Application);
        }
        return key;
    }

    private void SelectResult(string? path)
    {
        if (_results.Items.Count == 0) return;
        var item = _results.Items[0];
        if (path != null)
            item = _results.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag is FileSearchResult result &&
                string.Equals(result.FullPath, path, StringComparison.OrdinalIgnoreCase)) ?? item;
        _results.SelectedItems.Clear();
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
    }

    private static string FormatSize(long? size) => size switch
    {
        null => "—", < 1024 => $"{size} B", < 1048576 => $"{size / 1024d:0.#} KB",
        < 1073741824 => $"{size / 1048576d:0.#} MB", _ => $"{size / 1073741824d:0.#} GB"
    };
    private FileSearchResult? Selected => _results.SelectedItems.Count > 0 ? _results.SelectedItems[0].Tag as FileSearchResult : null;
    private string SelectedDirectory => Selected is { } item
        ? (item.IsFolder ? item.FullPath : Path.GetDirectoryName(item.FullPath) ?? "")
        : _folder ?? _query.Text.Trim().Trim('"');
    private static QuickEntry ToEntry(FileSearchResult result) => new() { Name = result.Name, Path = result.FullPath,
        Type = result.IsFolder ? EntryType.Folder : EntryType.File };
    private async void OpenSelected()
    {
        if (_detectingDialog || _navigating) { _status.Text = "正在识别或操作文件对话框，请稍候…"; return; }
        if (_dialogDetectionFailed) { _status.Text = _dialogDetectionError ?? "未能完成对话框识别，请关闭后重新呼出搜索。"; return; }
        if (UseDialog)
        {
            await NavigateFolderAsync(SelectedDirectory);
            return;
        }
        try
        {
            if (Selected is not { } result) return;
            if (result.IsFolder)
            {
                await BrowseFolderAsync(result.FullPath);
                return;
            }
            if (!File.Exists(result.FullPath) && !Directory.Exists(result.FullPath))
                throw new FileNotFoundException("文件已移动或删除，请重新搜索。");
            var entry = _config.Config.Entries.FirstOrDefault(e => string.Equals(e.Path, result.FullPath, StringComparison.OrdinalIgnoreCase)) ?? ToEntry(result);
            _launcher.Open(entry);
            if (_compact) Hide();
        }
        catch (Exception ex) { if (!IsDisposed) _status.Text = ex.Message; }
    }
    private void LocateSelected()
    {
        if (_detectingDialog || _navigating) { _status.Text = "正在识别或操作文件对话框，请稍候…"; return; }
        if (_dialogDetectionFailed) { _status.Text = _dialogDetectionError ?? "未能完成对话框识别，请关闭后重新呼出搜索。"; return; }
        if (Selected is not { } result) return;
        if (UseDialog) { _ = NavigateFolderAsync(result.IsFolder ? result.FullPath : Path.GetDirectoryName(result.FullPath) ?? ""); return; }
        ProcessLauncher.OpenFileManager(result.FullPath, _config.Config.DefaultOpenWith, selectItem: true);
        Hide();
    }

    private void OpenExternalFolder(string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("文件夹已移动、删除或无法访问。");
        ProcessLauncher.OpenFileManager(folder, _config.Config.DefaultOpenWith, selectItem: false);
        _config.RecordRecentFolder(folder);
        var favorite = _config.Config.Entries.FirstOrDefault(e => e.Type == EntryType.Folder &&
            string.Equals(FolderDirectoryService.NormalizePath(e.Path), FolderDirectoryService.NormalizePath(folder), StringComparison.OrdinalIgnoreCase));
        if (favorite != null) _config.TouchEntry(favorite.Id);
        Hide();
    }

    private async Task NavigateFolderAsync(string folder)
    {
        if (_navigating || _dialogTarget == null) return;
        _navigating = true;
        var session = _showSession;
        var target = _dialogTarget;
        try
        {
            Hide();
            await FileDialogNavigator.NavigateAsync(target, folder);
            _config.RecordRecentFolder(folder);
            var favorite = _config.Config.Entries.FirstOrDefault(e => e.Type == EntryType.Folder &&
                string.Equals(FolderDirectoryService.NormalizePath(e.Path), FolderDirectoryService.NormalizePath(folder), StringComparison.OrdinalIgnoreCase));
            if (favorite != null) _config.TouchEntry(favorite.Id);
        }
        catch (Exception ex)
        {
            if (IsDisposed || session != _showSession) return;
            Show(); Activate();
            _status.Text = ex is OperationCanceledException ? "目录跳转超时，请检查原对话框后重试。" : ex.Message;
        }
        finally { _navigating = false; }
    }
    private void CopySelectedPath() { if (Selected is { } result) { Clipboard.SetText(result.FullPath); _status.Text = "已复制完整路径"; } }
    private void AddSelectedFavorite()
    {
        if (Selected is { } result)
            _status.Text = _config.AddEntry(ToEntry(result)) ? "已加入收藏" : "该路径已在收藏中";
    }
    private void AddMenu(string title, Action action) => _menu.Items.Add(title, null, (_, _) => RunAction(action));
    private void RunAction(Action action) { try { action(); } catch (Exception ex) { _status.Text = ex.Message; } }
    private async Task OpenExternalAsync()
    {
        try
        {
            if (_folder != null) { OpenExternalFolder(_folder); return; }
            if (string.IsNullOrWhiteSpace(_query.Text)) return;
            var path = _config.Config.EverythingPath;
            if (!File.Exists(path)) path = await Task.Run(() => EverythingDetector.Detect()) ?? "";
            await EverythingLauncher.SearchAsync(path, EffectiveQuery);
            if (!IsDisposed) Hide();
        }
        catch (Exception ex) { if (!IsDisposed) _status.Text = ex.Message; }
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_query.Focused && _query.Composing) return base.ProcessCmdKey(ref msg, keyData);
        if (keyData == Keys.Escape)
        {
            if (_previewExpanded) CollapsePreview(focusList: true); else Hide();
            return true;
        }
        if (keyData == (Keys.Alt | Keys.Up) && _previewExpanded) { StepPreview(-1); return true; }
        if (keyData == (Keys.Alt | Keys.Down) && _previewExpanded) { StepPreview(+1); return true; }
        if (keyData == (Keys.Control | Keys.L)) { _query.Focus(); _query.SelectAll(); return true; }
        if (keyData == (Keys.Alt | Keys.Left) || (keyData == Keys.Back && _results.Focused))
        { _ = GoBackAsync(); return true; }
        if (keyData == (Keys.Alt | Keys.Up)) { _ = GoUpAsync(); return true; }
        if (keyData == Keys.Space && _results.Focused && !UseDialog) { ShowStandalonePreview(); return true; }
        if (keyData == Keys.F5)
        {
            ResetRanking();
            if (_folder != null || !string.IsNullOrWhiteSpace(_query.Text)) _ = SearchAsync(Selected?.FullPath);
            return true;
        }
        if (keyData == Keys.Enter && (_query.Focused || _results.Focused)) { RunAction(OpenSelected); return true; }
        if (keyData == (Keys.Control | Keys.Enter)) { RunAction(LocateSelected); return true; }
        if (keyData == (Keys.Control | Keys.C) && _results.Focused) { RunAction(CopySelectedPath); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            _returnFromPreview = null;
            Application.Idle -= WarmPreviewOnIdle;
            _previewDebounce.Dispose();
            _showSession++; _dialogProbe?.Cancel(); _dialogProbe?.Dispose();
            _revision++; _searchCts?.Cancel(); _searchCts?.Dispose();
            _shellIcons?.Dispose();
            _debounce.Dispose(); _client.Dispose(); _menu.Dispose(); _icons.Dispose(); _toolTip.Dispose();
            _standalonePreview?.Dispose(); _recentMenu?.Dispose(); _recentNameFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}
