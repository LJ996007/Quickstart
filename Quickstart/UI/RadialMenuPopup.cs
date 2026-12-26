namespace Quickstart.UI;

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.Models;
using Quickstart.Utils;

/// <summary>
/// 右滑圆环轮：透明分层窗体。
/// 中心圆 + 右侧扇形分类环 +（有分组时）更外侧窄环写分组名，再往右横向列表。
/// 手势只负责呼出；松手停靠后点击分类、分组和条目，点外部或执行后关闭。
/// </summary>
internal sealed class RadialMenuPopup : Form
{
    private enum TabKind { Folders, Files, Urls, Texts, ClipboardHistory, RecentItems }

    private sealed class TabSlot
    {
        public required TabKind Kind { get; init; }
        public required string Label { get; init; }
        public int Count { get; set; }
        /// <summary>扇区起始角（度，GDI+：0=右，顺时针为正）。</summary>
        public float StartDeg { get; set; }
        public float SweepDeg { get; set; }
        public float MidDeg => StartDeg + SweepDeg / 2f;
        public float MidRad => MidDeg * MathF.PI / 180f;
    }

    /// <summary>分类环外侧窄环上的分组扇区；仅当该标签下存在非空分组时生成。</summary>
    private sealed class GroupSlot
    {
        public required TabKind ParentTab { get; init; }
        public required string Name { get; init; }
        public int Count { get; set; }
        public float StartDeg { get; set; }
        public float SweepDeg { get; set; }
        public float MidDeg => StartDeg + SweepDeg / 2f;
    }

    private sealed class ItemSlot
    {
        public required string Title { get; init; }
        public string? Subtitle { get; set; }
        public object? Payload { get; set; }
        public Image? Icon { get; set; }
        public bool OwnsIcon { get; set; }
        public bool IconRequested { get; set; }
        public float Stagger { get; set; }
        public float AnimT { get; set; }
        public RectangleF TargetBounds { get; set; }
    }

    /// <summary>默认顺序（与经典 MainPopup 一致）；用户可通过设置 / 主面板拖拽调整 MainPopupTabOrder。</summary>
    private static readonly TabKind[] DefaultTabOrder =
    [
        TabKind.Folders, TabKind.Files, TabKind.Urls, TabKind.Texts,
        TabKind.ClipboardHistory, TabKind.RecentItems
    ];

    // 平面 UI 色板：无阴影，靠细线与轻填充分层
    private static readonly Color HubFill = UiTheme.Card;
    private static readonly Color HubRing = UiTheme.Accent;
    private static readonly Color Accent = UiTheme.Accent;
    private static readonly Color AccentSoft = UiTheme.SelectionFill;
    private static readonly Color AccentMuted = UiTheme.AccentMuted;
    private static readonly Color SegmentFill = UiTheme.Card;
    private static readonly Color SegmentBorder = UiTheme.Border;
    private static readonly Color SegmentDivider = UiTheme.Divider;
    private static readonly Color SegmentText = UiTheme.TextPrimary;
    private static readonly Color SegmentCount = UiTheme.TextMuted;
    private static readonly Color SegmentTextHot = UiTheme.AccentText;
    /// <summary>悬停（未选中）扇区底色。必须不透明：高亮层靠它盖住静态层的普通色文字。</summary>
    private static readonly Color SegmentHoverFill = UiTheme.HoverFill;
    private static readonly Color RowFill = UiTheme.Card;
    private static readonly Color RowFillHot = UiTheme.SelectionFill;
    private static readonly Color RowBorder = UiTheme.BorderSubtle;
    private static readonly Color RowBorderHot = UiTheme.Accent;
    private static readonly Color TitleColor = UiTheme.TextPrimary;
    private static readonly Color SubColor = UiTheme.TextMuted;
    private static readonly Color HintColor = UiTheme.TextMuted;
    private static readonly Color ListPanelFill = UiTheme.Card;
    private static readonly Color ListPanelBorder = UiTheme.Border;
    private static readonly Color ScrollTrack = UiTheme.BorderSubtle;
    private static readonly Color ScrollThumb = Color.FromArgb(160, 170, 185);
    private static readonly Color GroupRingFill = UiTheme.SurfaceAlt;
    private static readonly Color GroupRingBorder = UiTheme.Border;
    private static readonly Color GroupText = UiTheme.TextSecondary;
    private static readonly Color GroupTextHot = UiTheme.AccentText;

    /// <summary>右侧列表可视行数（面板高度固定）；超出可用滚轮上下滑动。</summary>
    private const int MaxVisibleItems = 12;
    // 扇区缩小，为右侧列表让出空间，避免互相遮挡
    private const float HubRadiusLogical = 40f;
    private const float FanInnerRadiusLogical = 48f;
    private const float FanOuterRadiusLogical = 108f;
    /// <summary>分类环外再套一层窄环，仅用于显示该标签下的分组名（略加宽以容纳沿弧文字）。</summary>
    private const float FanGroupRingWidthLogical = 26f;
    // 右侧扇区：从上(-90°)到下(+90°)，覆盖右半环，便于右滑连贯
    private const float FanStartDeg = -90f;
    private const float FanTotalSweepDeg = 180f;
    private const float ListGapFromFanLogical = 14f;
    private const float ListRowWidthLogical = 260f;
    private const float ListRowMinWidthLogical = 160f;
    private const float ListScrollGutterLogical = 8f;
    private const float ListRowHeightLogical = 44f;
    private const float ListRowGapLogical = 5f;
    private const float ListPanelPadLogical = 8f;
    private const float IconLogical = 20f;
    private const float FormPadLogical = 12f;
    private const int AnimDurationMs = 180;
    private const int AnimFrameMs = 12;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int ULW_ALPHA = 0x00000002;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOSENDCHANGING = 0x0400;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;

    private readonly ConfigManager _configManager;
    private readonly ProcessLauncher _launcher;
    private readonly ClipboardHistoryService? _clipboardHistory;
    private readonly FaviconService _faviconService = new();
    private readonly AsyncIconLoader _iconLoader = new("Quickstart.RadialIcons");
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly List<TabSlot> _tabs = [];
    private readonly List<GroupSlot> _groups = [];
    private readonly List<ItemSlot> _items = [];
    private readonly Dictionary<string, Image> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private Font _segmentTitleFont = null!;
    private Font _segmentCountFont = null!;
    private Font _groupFont = null!;
    private Font _itemFont = null!;
    private Font _itemSubFont = null!;
    private Font _hubTitleFont = null!;
    private Font _hubCountFont = null!;
    private float _fontScale;

    private Image? _webPlaceholder;
    private int _cachedGlyphSize;
    private readonly ContextMenuStrip _contextMenu = new();
    private RadialFolderBrowserPopup? _folderBrowser;
    private TabKind? _activeTab;
    private TabKind? _hoverTab;
    private string _activeGroup = EntryQueries.AllGroupsLabel;
    private string? _hoverGroup;
    private int _hoverItemIndex = -1;
    private bool _hoverExternalAction;
    private bool _hoverHub;
    private long _animStartTick;
    private bool _animating;
    private PointF _center;
    private float _dpiScale = 1f;
    private float _hubR;
    private float _fanInnerR;
    private float _fanOuterR;
    /// <summary>分组外环外径；无任何分组时与 _fanOuterR 相同。</summary>
    private float _fanGroupOuterR;
    /// <summary>内容最外沿（列表左侧对齐基准）：有分组时为分组环外径，否则为分类环外径。</summary>
    private float _contentOuterR;
    private RectangleF _listPanelBounds;
    private RectangleF _listClipBounds;
    /// <summary>列表首个可见项下标；超出当前工作区容量时可滚动。</summary>
    private int _scrollIndex;
    private int _visibleItemCapacity = MaxVisibleItems;
    private bool _renderPending;
    private Bitmap? _layerBmp;
    private Graphics? _layerGfx;
    private IntPtr _screenDc;
    private IntPtr _memDc;
    private IntPtr _hLayerBmp;
    private IntPtr _oldMemBmp;
    private bool _layerReady;
    /// <summary>静态层缓存签名（只由标签集合与计数决定）：滑动手势过程中静态层不再重建。</summary>
    private (TabKind Kind, int Count)[] _staticTabs = [];
    /// <summary>分类环底 + 分割线 + 标签文字；高亮、分组外环、中心圆改为每帧叠加绘制。</summary>
    private Bitmap? _staticLayer;
    private BitmapData? _staticPixels;
    private IntPtr _layerPixels;

    // 手势跟踪阶段：NOACTIVATE；松手后进入交互模式：可点选 / ESC / 点外部关闭。
    private bool _gestureMode = true;
    private bool _showWithoutActivation = true;
    private bool _suppressAutoHide;
    /// <summary>呼出前的目标窗口，用于「直接粘贴到光标处」。</summary>
    private IntPtr _deliveryTargetWindow;

    public RadialMenuPopup(ConfigManager configManager, ProcessLauncher launcher, ClipboardHistoryService? clipboardHistory = null)
    {
        _configManager = configManager;
        _launcher = launcher;
        _clipboardHistory = clipboardHistory;
        if (_clipboardHistory != null) _clipboardHistory.Changed += OnClipboardHistoryChanged;
        WindowsRecentItemsService.Changed += OnRecentItemsChanged;

        // This layered surface owns every physical pixel, including its fonts.
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        BackColor = Color.Black;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

        _animTimer = new System.Windows.Forms.Timer { Interval = AnimFrameMs };
        _animTimer.Tick += (_, _) => OnAnimTick();
        UiTheme.StyleMenu(_contextMenu);
        _contextMenu.Closed += (_, _) => _suppressAutoHide = false;

        ApplyContentSize();
        _center = ComputeWheelCenter();

        Resize += (_, _) =>
        {
            DisposeLayerResources();
            _center = ComputeWheelCenter();
            RelayoutGeometry();
            InvalidateStaticLayer();
            RequestRender();
        };

        LocationChanged += (_, _) =>
        {
            // 仅位置变化：直接推当前图层，不必整帧重绘
            if (_layerReady && Visible)
                PushLayeredBitmap();
        };
        Deactivate += (_, _) =>
        {
            if (Visible && !_gestureMode && !_suppressAutoHide)
                Hide();
        };
        MouseMove += OnInteractiveMouseMove;
        MouseDown += OnInteractiveMouseDown;
        MouseWheel += OnListMouseWheel;
    }

    public void ShowAtGesturePoint(Point screenPt, IntPtr sourceWindow = default)
    {
        if (_folderBrowser is { IsHandleCreated: true } && sourceWindow == _folderBrowser.Handle)
            sourceWindow = _deliveryTargetWindow;
        _folderBrowser?.Hide();
        CaptureDeliveryTarget(sourceWindow);

        // 先搬到目标显示器再算几何：窗口 DPI 由所在显示器决定，跨屏（尤其缩放不同）呼出时
        // 若先按原显示器的缩放算半径与行高，圆环和列表都会错位甚至被裁切。
        var screen = Screen.FromPoint(screenPt);
        UiScaleHelper.MoveIntoWorkingArea(this, screen);

        ApplyContentSizeForArea(screen.WorkingArea.Size, UiScaleHelper.GetDpiForScreen(screen));
        _center = ComputeWheelCenter();

        EnterGestureMode();

        RebuildTabs();
        _activeTab = ResolveInitialTab();
        _hoverTab = _activeTab;
        _activeGroup = ResolveInitialGroup(_activeTab);
        _hoverGroup = IsAllGroups(_activeGroup) ? null : _activeGroup;
        _hoverItemIndex = -1;
        // 焦点标签就绪后再建外环（仅当前标签有分组时显示，并均分整个右半环）
        RebuildGroupSlots();
        if (_activeTab.HasValue)
            PersistLastView(_activeTab.Value, _activeGroup);
        _animating = false;
        _animTimer.Stop();
        LoadItemsForActiveTab(restartAnim: false);

        var wa = screen.WorkingArea;
        // 手势点对齐到中心圆，松手后即可点选分类与列表
        var x = screenPt.X - (int)_center.X;
        var y = screenPt.Y - (int)_center.Y;
        x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
        y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height));
        Location = new Point(x, y);

        // 首帧在显示前就提交给分层窗口，避免排队绘制时先收到松键事件。
        _ = Handle;
        RenderLayered(fast: false);
        Show();
    }

    private void CaptureDeliveryTarget(IntPtr preferred = default)
    {
        if (PlainTextPasteService.IsValidTargetWindow(preferred) && preferred != Handle)
        {
            _deliveryTargetWindow = preferred;
            return;
        }

        try
        {
            var fg = GetForegroundWindow();
            if (PlainTextPasteService.IsValidTargetWindow(fg) && fg != Handle)
            {
                _deliveryTargetWindow = fg;
                return;
            }
        }
        catch
        {
            // ignore
        }

        if (!PlainTextPasteService.IsValidTargetWindow(_deliveryTargetWindow)
            || _deliveryTargetWindow == Handle)
            _deliveryTargetWindow = IntPtr.Zero;
    }

    /// <summary>右滑松手后停靠，支持左键点选、ESC 和点击外部关闭。</summary>
    public void EnterInteractiveMode()
    {
        if (!Visible || IsDisposed)
            return;

        _gestureMode = false;
        _showWithoutActivation = false;
        ApplyNoActivateStyle(enabled: false);

        _suppressAutoHide = true;
        try
        {
            if (IsHandleCreated)
                WindowActivator.TryForceForeground(Handle);
            else
            {
                WindowActivator.ClaimForegroundRights();
                Activate();
            }

            if (!Focused)
                Focus();
        }
        finally
        {
            BeginInvoke(() =>
            {
                _suppressAutoHide = false;
                if (Visible && !ContainsFocus && Form.ActiveForm != this)
                {
                    WindowActivator.TryForceForeground(Handle);
                    Focus();
                }
            });
        }

        // 松手瞬间清掉悬停高亮，并把分组外环锁回当前标签。
        // 即使悬停状态刚好无需清理，也要重建一次：切换模式本身会改变外环焦点规则。
        _hoverItemIndex = -1;
        _hoverExternalAction = false;
        _hoverHub = false;
        _hoverTab = _activeTab;
        _hoverGroup = null;
        RebuildGroupSlots();
        InvalidateStaticLayer();
        RequestRender();
    }

    protected override bool ShowWithoutActivation => _showWithoutActivation;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
            if (_showWithoutActivation)
                cp.ExStyle |= WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        EnsureVisibleIcons();
        RequestRender();
    }

    protected override void OnPaint(PaintEventArgs e) => RequestRender();

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Hide();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (!_gestureMode && CanScrollList)
        {
            if (e.KeyCode is Keys.Up or Keys.PageUp)
            {
                TryScrollList(e.KeyCode == Keys.PageUp ? -_visibleItemCapacity : -1);
                e.Handled = true;
                return;
            }

            if (e.KeyCode is Keys.Down or Keys.PageDown)
            {
                TryScrollList(e.KeyCode == Keys.PageDown ? _visibleItemCapacity : 1);
                e.Handled = true;
                return;
            }

            if (e.KeyCode == Keys.Home)
            {
                TryScrollList(-_scrollIndex);
                e.Handled = true;
                return;
            }

            if (e.KeyCode == Keys.End)
            {
                TryScrollList(MaxScrollIndex - _scrollIndex);
                e.Handled = true;
                return;
            }
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!_gestureMode && !char.IsControl(e.KeyChar) && e.KeyChar != ' ')
        {
            e.Handled = true;
            Hide();
            ShowFileSearch?.Invoke(e.KeyChar.ToString());
            return;
        }
        base.OnKeyPress(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            Hide();
            ShowFileSearch?.Invoke("");
            return true;
        }
        if (keyData == Keys.Escape)
        {
            Hide();
            return true;
        }
        if (!_gestureMode && _items.Count > 0)
        {
            if (keyData == Keys.Down)
            {
                MoveKeyboardItem(1);
                return true;
            }
            if (keyData == Keys.Up)
            {
                MoveKeyboardItem(-1);
                return true;
            }
            if (keyData == Keys.Enter && _hoverItemIndex >= 0 && _hoverItemIndex < _items.Count)
            {
                TriggerItemPrimary(_items[_hoverItemIndex]);
                return true;
            }
            if (keyData == (Keys.Control | Keys.Enter) && _hoverItemIndex >= 0 && _hoverItemIndex < _items.Count)
            {
                ExecutePayload(_items[_hoverItemIndex].Payload);
                Hide();
                return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void MoveKeyboardItem(int delta)
    {
        if (_items.Count == 0) return;
        var next = _hoverItemIndex < 0
            ? (delta > 0 ? _scrollIndex : Math.Min(_items.Count - 1, _scrollIndex + _visibleItemCapacity - 1))
            : Math.Clamp(_hoverItemIndex + delta, 0, _items.Count - 1);
        _hoverItemIndex = next;
        _hoverExternalAction = false;
        if (next < _scrollIndex)
            TryScrollList(next - _scrollIndex);
        else if (next >= _scrollIndex + _visibleItemCapacity)
            TryScrollList(next - (_scrollIndex + _visibleItemCapacity) + 1);
        else
            RequestRender();
    }

    public event Action<string>? ShowFileSearch;
    public IntPtr SourceWindow => _deliveryTargetWindow;

    public void HidePanels()
    {
        if (_folderBrowser is { Visible: true }) _folderBrowser.Hide();
        if (Visible) Hide();
    }

    internal Task WarmPreviewIfPreviouslyUsedAsync()
    {
        EnsureFolderBrowser();
        return _folderBrowser!.WarmPreviewIfPreviouslyUsedAsync();
    }

    private void EnsureFolderBrowser()
    {
        if (_folderBrowser != null && !_folderBrowser.IsDisposed) return;
        _folderBrowser = new RadialFolderBrowserPopup(_configManager);
        _folderBrowser.ReturnToWheel += () =>
        {
            if (IsDisposed) return;
            RenderLayered(fast: false);
            Show();
            EnterInteractiveMode();
        };
        _folderBrowser.OpenItem += item => ExecuteEntry(new QuickEntry
        {
            Name = item.Name, Path = item.FullPath,
            Type = item.IsFolder ? EntryType.Folder : EntryType.File
        });
    }

    private void BrowseFolder(string folder, string title)
    {
        EnsureFolderBrowser();
        var anchor = RectangleToScreen(Rectangle.Round(_listPanelBounds));
        Hide();
        _folderBrowser!.ShowFolder(folder, title, anchor);
    }

    private void BrowseFile(string filePath)
    {
        EnsureFolderBrowser();
        var anchor = RectangleToScreen(Rectangle.Round(_listPanelBounds));
        Hide();
        _folderBrowser!.ShowFileInFolder(filePath, anchor);
    }

    private static string? FolderForItem(ItemSlot item) => item.Payload switch
    {
        QuickEntry { Type: EntryType.Folder } entry when !string.IsNullOrWhiteSpace(entry.Path) => entry.Path,
        WindowsRecentItem { IsDirectory: true } recent => recent.DisplayPath,
        _ => null
    };

    private static string? PreviewableFileForItem(ItemSlot item)
    {
        var path = item.Payload switch
        {
            QuickEntry { Type: EntryType.File } entry when !string.IsNullOrWhiteSpace(entry.Path) => entry.Path,
            WindowsRecentItem { IsDirectory: false } recent when !string.IsNullOrWhiteSpace(recent.DisplayPath) => recent.DisplayPath,
            _ => null
        };
        return !string.IsNullOrEmpty(path) && OfficePreviewDocument.IsSupported(path) && File.Exists(path) ? path : null;
    }

    private static bool SupportsInlinePreview(ItemSlot item)
        => FolderForItem(item) != null || PreviewableFileForItem(item) != null;

    /// <summary>行尾外部程序打开按钮热区（文件夹 / 可预览文件专用）。</summary>
    private RectangleF ExternalActionBounds(RectangleF row)
    {
        var width = S(30);
        var padY = S(4);
        var padRight = S(4);
        return new RectangleF(row.Right - width - padRight, row.Top + padY, width, Math.Max(1f, row.Height - padY * 2));
    }

    private void TriggerItemPrimary(ItemSlot item)
    {
        if (FolderForItem(item) is { } folder)
        {
            BrowseFolder(folder, item.Title);
            return;
        }
        if (PreviewableFileForItem(item) is { } file)
        {
            BrowseFile(file);
            return;
        }
        ExecutePayload(item.Payload);
        Hide();
    }

    private void EnterGestureMode()
    {
        _gestureMode = true;
        _showWithoutActivation = true;
        _suppressAutoHide = false;
        ApplyNoActivateStyle(enabled: true);
    }

    private void ApplyNoActivateStyle(bool enabled)
    {
        if (!IsHandleCreated)
            return;

        var ex = GetWindowLong(Handle, GWL_EXSTYLE);
        var next = enabled
            ? ex | WS_EX_NOACTIVATE
            : ex & ~WS_EX_NOACTIVATE;
        if (next != ex)
            SetWindowLong(Handle, GWL_EXSTYLE, next);
    }

    private void OnInteractiveMouseMove(object? sender, MouseEventArgs e)
    {
        if (!Visible || _gestureMode)
            return;

        // 交互模式：仅高亮，不因悬停切换分类（点击扇区才切换）
        ApplyPointerAtClientPoint(e.Location);
    }

    private void OnInteractiveMouseDown(object? sender, MouseEventArgs e)
    {
        if (!Visible || _gestureMode)
            return;

        HitTest(e.Location, out var tab, out var group, out var itemIndex);

        if (e.Button == MouseButtons.Right && itemIndex >= 0 && itemIndex < _items.Count)
        {
            var rightItem = _items[itemIndex];
            if (rightItem.Payload is ClipboardHistoryItem history)
            {
                ShowHistoryContextMenu(history, e.Location);
                return;
            }
            if (FolderForItem(rightItem) != null || rightItem.Payload is QuickEntry { Type: EntryType.File } or WindowsRecentItem)
            {
                ShowFileContextMenu(rightItem, e.Location);
                return;
            }
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (itemIndex >= 0 && itemIndex < _items.Count)
        {
            var item = _items[itemIndex];
            if (SupportsInlinePreview(item) && ExternalActionBounds(item.TargetBounds).Contains(e.Location))
            {
                ExecutePayload(item.Payload);
                Hide();
                return;
            }
            TriggerItemPrimary(item);
            return;
        }

        if (IsOverHub(e.Location))
        {
            if (_folderBrowser is { HasLastSession: true })
            {
                var anchor = RectangleToScreen(Rectangle.Round(_listPanelBounds));
                Hide();
                _folderBrowser.ResumeLastSession(anchor);
            }
            else
            {
                Hide();
                ShowFileSearch?.Invoke("");
            }
            return;
        }

        if (tab.HasValue)
        {
            var nextGroup = string.IsNullOrEmpty(group)
                ? EntryQueries.AllGroupsLabel
                : group;
            var tabChanged = tab != _activeTab;
            var groupChanged = !string.Equals(_activeGroup, nextGroup, StringComparison.OrdinalIgnoreCase);
            if (tabChanged || groupChanged)
            {
                _activeTab = tab;
                _hoverTab = tab;
                _activeGroup = nextGroup;
                _hoverGroup = group;
                _hoverItemIndex = -1;
                PersistLastView(tab.Value, _activeGroup);
                if (!IsAllGroups(nextGroup))
                    _configManager.TouchGroup(nextGroup);
                RebuildGroupSlots();
                InvalidateStaticLayer();
                LoadItemsForActiveTab(restartAnim: false);
                RequestRender();
            }

            return;
        }

        // 点在中心或当前扇区：保持打开；点在窗体透明区不会进到这里（分层窗体 hit-test 透明穿透）
    }

    private void ShowHistoryContextMenu(ClipboardHistoryItem item, Point location)
    {
        _contextMenu.Items.Clear();
        var target = _deliveryTargetWindow;
        _contextMenu.Items.Add("复制", null, async (_, _) =>
        {
            Hide();
            await DeliverHistoryAsync(item, target, paste: false);
        });
        _contextMenu.Items.Add("粘贴到原窗口", null, async (_, _) =>
        {
            Hide();
            await DeliverHistoryAsync(item, target, paste: true);
        });
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add("删除本条", null, (_, _) => _clipboardHistory?.Remove(item.Id));
        ShowManagedContextMenu(location);
    }

    private void ShowFileContextMenu(ItemSlot item, Point location)
    {
        _contextMenu.Items.Clear();
        var folder = FolderForItem(item);
        var previewFile = PreviewableFileForItem(item);
        var path = folder ?? (item.Payload is QuickEntry q ? q.Path : item.Payload is WindowsRecentItem r ? r.DisplayPath : "");
        if (folder != null)
        {
            _contextMenu.Items.Add("内置浏览目录", null, (_, _) => BrowseFolder(folder, item.Title));
            _contextMenu.Items.Add("在外部文件管理器中打开", null, (_, _) => { ExecutePayload(item.Payload); Hide(); });
        }
        else
        {
            if (previewFile != null)
                _contextMenu.Items.Add("预览文件", null, (_, _) => BrowseFile(previewFile));
            _contextMenu.Items.Add("用默认程序打开", null, (_, _) => { ExecutePayload(item.Payload); Hide(); });
            if (!string.IsNullOrWhiteSpace(path))
                _contextMenu.Items.Add("打开所在位置", null, (_, _) =>
                {
                    ProcessLauncher.OpenFileManager(path, _configManager.Config.DefaultOpenWith, selectItem: true);
                    Hide();
                });
        }
        if (!string.IsNullOrWhiteSpace(path))
        {
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add("复制完整路径", null, (_, _) => { try { Clipboard.SetText(path); } catch { } });
        }
        ShowManagedContextMenu(location);
    }

    private void ShowManagedContextMenu(Point location)
    {
        _suppressAutoHide = true;
        _contextMenu.Show(this, location);
    }

    private void ApplyPointerAtClientPoint(Point client)
    {
        HitTest(client, out var tab, out var group, out var itemIndex);
        var hoverHub = itemIndex < 0 && IsOverHub(client);
        var hoverExternal = itemIndex >= 0 && itemIndex < _items.Count
            && SupportsInlinePreview(_items[itemIndex])
            && ExternalActionBounds(_items[itemIndex].TargetBounds).Contains(client);
        if (tab == _hoverTab && group == _hoverGroup && itemIndex == _hoverItemIndex
            && hoverExternal == _hoverExternalAction && hoverHub == _hoverHub)
            return;

        _hoverTab = tab;
        _hoverGroup = group;
        _hoverItemIndex = itemIndex;
        _hoverExternalAction = hoverExternal;
        _hoverHub = hoverHub;
        RequestRender();
    }

    private static bool IsAllGroups(string? group)
        => string.IsNullOrWhiteSpace(group)
           || string.Equals(group, EntryQueries.AllGroupsLabel, StringComparison.OrdinalIgnoreCase);

    private bool IsOverHub(Point client)
    {
        var dx = client.X - _center.X;
        var dy = client.Y - _center.Y;
        // 中心圆附近保持当前分类。
        var r = _hubR + S(6);
        return dx * dx + dy * dy <= r * r;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _contextMenu.Dispose();
            _folderBrowser?.Dispose();
            if (_clipboardHistory != null) _clipboardHistory.Changed -= OnClipboardHistoryChanged;
            WindowsRecentItemsService.Changed -= OnRecentItemsChanged;
            _animTimer.Stop();
            _animTimer.Dispose();
            _iconLoader.Dispose();
            ClearItems(disposeOwned: true);
            _faviconService.Dispose();
            _segmentTitleFont.Dispose();
            _segmentCountFont.Dispose();
            _groupFont.Dispose();
            _itemFont.Dispose();
            _itemSubFont.Dispose();
            _hubTitleFont.Dispose();
            _hubCountFont.Dispose();
            ResetDpiDependentIcons();
            DisposeLayerResources();
        }

        base.Dispose(disposing);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        UiScaleHelper.InvalidateDeviceDpiCache();
        e.Cancel = true;
        base.OnDpiChanged(e);
        RefreshForDisplayEnvironment();
    }

    private void UpdateFonts()
    {
        if (_fontScale == _dpiScale)
            return;
        // Point fonts inherit Bitmap's default (startup/system) DPI. After a
        // display change that can differ from the monitor used by the geometry.
        Font Create(float points, FontStyle style = FontStyle.Regular)
            => new(UiTheme.FontFamily, S(points * 96f / 72f), style, GraphicsUnit.Pixel);
        void Replace(ref Font font, float points, FontStyle style = FontStyle.Regular)
        {
            font?.Dispose();
            font = Create(points, style);
        }
        Replace(ref _segmentTitleFont, 8.25f);
        Replace(ref _segmentCountFont, 7f);
        Replace(ref _groupFont, 7f);
        Replace(ref _itemFont, 9f);
        Replace(ref _itemSubFont, 7.5f);
        Replace(ref _hubTitleFont, 11f, FontStyle.Bold);
        Replace(ref _hubCountFont, 8f);
        _fontScale = _dpiScale;
        InvalidateStaticLayer();
    }

    /// <summary>
    /// 分辨率 / DPI / 显示器布局变化后重建几何与图层。
    /// 半径、行高、字形图标都是按 DPI 预计算的固定像素，必须整体重算，否则会残留旧缩放的尺寸。
    /// </summary>
    private void RefreshForDisplayEnvironment()
    {
        if (IsDisposed || !IsHandleCreated)
            return;

        DisposeLayerResources();
        ApplyContentSize();
        _center = ComputeWheelCenter();
        RelayoutGeometry();
        InvalidateStaticLayer();

        if (!Visible)
            return;

        // 可见时夹回新工作区，并按新 DPI 重建列表。
        var area = Screen.FromHandle(Handle).WorkingArea;
        var x = Math.Max(area.Left, Math.Min(Left, Math.Max(area.Left, area.Right - Width)));
        var y = Math.Max(area.Top, Math.Min(Top, Math.Max(area.Top, area.Bottom - Height)));
        Location = new Point(x, y);

        if (_activeTab.HasValue)
            LoadItemsForActiveTab(restartAnim: false);
        else
            RequestRender();
    }

    /// <summary>字形图标与网页占位图按 DPI 生成为固定像素位图，DPI 变化后必须丢弃重建。</summary>
    private void ResetDpiDependentIcons()
    {
        foreach (var image in _iconCache.Values)
            image.Dispose();
        _iconCache.Clear();
        _webPlaceholder?.Dispose();
        _webPlaceholder = null;
    }

    /// <summary>
    /// 分辨率变化 / 显示器热插拔 / DPI 变化后的实时适配（由显示环境监听触发，已回到 UI 线程）。
    /// </summary>
    public void HandleDisplayEnvironmentChanged()
    {
        RefreshForDisplayEnvironment();
        _folderBrowser?.RefreshDisplay();
    }

    private float S(float logical) => logical * _dpiScale;

    private void ApplyContentSize()
    {
        var screen = IsHandleCreated ? Screen.FromHandle(Handle) : Screen.PrimaryScreen!;
        ApplyContentSizeForArea(screen.WorkingArea.Size, UiScaleHelper.GetDpiForScreen(screen));
    }

    private void ApplyContentSizeForArea(Size available, int dpi)
    {
        var groupRingLogical = HasAnyConfiguredGroups() ? FanGroupRingWidthLogical : 0f;
        var outerLogical = FanOuterRadiusLogical + groupRingLogical;
        // Keep normal DPI and readable row heights first: narrow the list and
        // show fewer rows. Only shrink the whole wheel if its minimum footprint
        // cannot fit the work area at all.
        var minWidth = FormPadLogical * 2 + HubRadiusLogical + outerLogical
            + ListGapFromFanLogical + ListRowMinWidthLogical + ListPanelPadLogical * 2 + ListScrollGutterLogical;
        var minHeight = (outerLogical + FormPadLogical) * 2;
        _dpiScale = Math.Min(Math.Max(1, dpi) / 96f,
            Math.Min(Math.Max(1, available.Width) / minWidth, Math.Max(1, available.Height) / minHeight));
        UpdateFonts();
        _hubR = S(HubRadiusLogical);
        _fanInnerR = S(FanInnerRadiusLogical);
        _fanOuterR = S(FanOuterRadiusLogical);

        // 有配置分组时预留外环宽度，保证右半环完整落在窗体内；无分组则不占位
        _fanGroupOuterR = S(FanOuterRadiusLogical + groupRingLogical);
        _contentOuterR = _fanGroupOuterR;

        var listW = S(ListRowWidthLogical + ListPanelPadLogical * 2 + ListScrollGutterLogical);
        var gap = S(ListGapFromFanLogical);
        var pad = S(FormPadLogical);
        var maxListH = MaxVisibleItems * S(ListRowHeightLogical)
            + Math.Max(0, MaxVisibleItems - 1) * S(ListRowGapLogical)
            + S(ListPanelPadLogical) * 2;

        // 中心靠左：pad + hub；内容外沿 = centerX + contentOuter；列表在外沿右侧
        // centerX = pad + hubR  →  总宽 = centerX + contentOuter + gap + listW + pad
        // 高度取半环直径与列表高度的较大者，保证右半环完整可见
        var centerX = pad + _hubR;
        var width = (int)Math.Ceiling(centerX + _contentOuterR + gap + listW + pad);
        var height = (int)Math.Ceiling(Math.Max(_contentOuterR * 2f + pad * 2, maxListH + pad * 2));
        var size = PopupScreenLayout.Fit(new Size(width, height), available);
        if (Size == size)
            return;

        // Form.Size also clamps to the system tracking limit, which can be smaller
        // than the target monitor's work area. The borderless surface is already fitted.
        var trackingLimit = SystemInformation.MaxWindowTrackSize;
        if (IsHandleCreated && (size.Width > trackingLimit.Width || size.Height > trackingLimit.Height)
            && SetWindowPos(Handle, IntPtr.Zero, 0, 0, size.Width, size.Height,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING))
            return;

        Size = size;
    }

    /// <summary>是否存在任意可显示的配置分组（剪贴板/最近无分组）。</summary>
    private bool HasAnyConfiguredGroups()
    {
        foreach (var entry in _configManager.Config.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Group))
                continue;
            if (entry.Type is EntryType.Folder or EntryType.File or EntryType.Url or EntryType.Text)
                return true;
        }

        return false;
    }

    private PointF ComputeWheelCenter()
    {
        // 中心圆靠左，扇区向右展开，右侧整块留给列表
        var pad = S(FormPadLogical);
        return new PointF(pad + _hubR, Height / 2f);
    }

    private void InvalidateStaticLayer()
    {
        if (_staticPixels != null)
        {
            _staticLayer!.UnlockBits(_staticPixels);
            _staticPixels = null;
        }
        _staticLayer?.Dispose();
        _staticLayer = null;

    }

    private void DisposeLayerResources()
    {
        InvalidateStaticLayer();

        if (_layerGfx != null)
        {
            _layerGfx.Dispose();
            _layerGfx = null;
        }
        _layerBmp?.Dispose();
        _layerBmp = null;
        _layerPixels = IntPtr.Zero;

        if (_layerReady)
        {
            if (_memDc != IntPtr.Zero && _oldMemBmp != IntPtr.Zero)
                SelectObject(_memDc, _oldMemBmp);
            if (_hLayerBmp != IntPtr.Zero)
            {
                DeleteObject(_hLayerBmp);
                _hLayerBmp = IntPtr.Zero;
            }
            if (_memDc != IntPtr.Zero)
            {
                DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            if (_screenDc != IntPtr.Zero)
            {
                ReleaseDC(IntPtr.Zero, _screenDc);
                _screenDc = IntPtr.Zero;
            }
            _oldMemBmp = IntPtr.Zero;
            _layerReady = false;
        }

    }

    private void EnsureLayerResources()
    {
        if (_layerReady && _layerBmp != null && _layerBmp.Width == Width && _layerBmp.Height == Height)
            return;

        DisposeLayerResources();
        if (Width <= 0 || Height <= 0)
            return;

        _screenDc = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(_screenDc);
        var info = new BitmapInfo
        {
            Size = (uint)Marshal.SizeOf<BitmapInfo>(), Width = Width, Height = -Height,
            Planes = 1, BitCount = 32,
        };
        _hLayerBmp = CreateDIBSection(_screenDc, ref info, 0, out var pixels, IntPtr.Zero, 0);
        // All native resources are owned from here, including a partial failure.
        _layerReady = true;
        if (_hLayerBmp == IntPtr.Zero || pixels == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            DisposeLayerResources();
            throw new System.ComponentModel.Win32Exception(error);
        }
        _oldMemBmp = SelectObject(_memDc, _hLayerBmp);
        // GDI+ writes directly into the premultiplied-alpha bitmap selected into
        // the native DC. No full bitmap copy or HBITMAP allocation per frame.
        _layerPixels = pixels;
        _layerBmp = new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppPArgb, pixels);
        _layerGfx = Graphics.FromImage(_layerBmp);
        _layerGfx.CompositingMode = CompositingMode.SourceOver;
    }

    private void SyncLayerBitmapToHbitmap()
    {
        _layerGfx?.Flush(FlushIntention.Sync);
    }

    private void PushLayeredBitmap()
    {
        if (!_layerReady || !IsHandleCreated)
            return;

        var size = new SizeApi { Cx = Width, Cy = Height };
        var pointSource = new PointApi { X = 0, Y = 0 };
        var topPos = new PointApi { X = Left, Y = Top };
        var blend = new BlendFunction
        {
            BlendOp = AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = AC_SRC_ALPHA
        };

        UpdateLayeredWindow(Handle, _screenDc, ref topPos, ref size, _memDc, ref pointSource, 0, ref blend, ULW_ALPHA);
    }

    private void RequestRender()
    {
        if (!IsHandleCreated)
            return;

        // 动画进行中同样要允许渲染：原来这里直接 return，入场动画期间的指针位置会被丢弃，
        // 画面停在上一帧，是「不跟手」的来源之一。_renderPending 已保证不会重复排队。
        if (_renderPending)
            return;

        _renderPending = true;
        try
        {
            BeginInvoke(() =>
            {
                _renderPending = false;
                if (!IsDisposed && IsHandleCreated && Visible && !_animating)
                    RenderLayered(fast: false);
            });
        }
        catch (InvalidOperationException)
        {
            _renderPending = false;
        }
    }

    private void RenderLayered(bool fast)
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0)
            return;

        EnsureLayerResources();
        if (_layerGfx == null || _layerBmp == null)
            return;

        var g = _layerGfx;

        if (fast)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.InterpolationMode = InterpolationMode.Low;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        }
        else
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        // 静态层：分类环底与标签文字（滑动手势过程中不再重建）
        EnsureStaticLayer(fast);
        // Both surfaces are top-down PArgb. Restore the background without asking
        // GDI+ to sample and composite an entire monitor-scaled bitmap each frame.
        if (_staticPixels is { } pixels)
        {
            unsafe
            {
                var destination = (byte*)_layerPixels;
                var source = (byte*)pixels.Scan0;
                int stride = _layerBmp.Width * 4;
                if (stride == pixels.Stride)
                {
                    long bytes = (long)stride * _layerBmp.Height;
                    Buffer.MemoryCopy(source, destination, bytes, bytes);
                }
                else
                    for (int y = 0; y < _layerBmp.Height; y++)
                        Buffer.MemoryCopy(source + y * pixels.Stride, destination + y * stride, stride, stride);
            }
        }

        // 动态叠加：随指针实时变化，但每帧只画命中的少数扇区，成本远低于重建静态层
        DrawSegmentHighlights(g);
        DrawGroupRing(g);
        DrawHub(g);

        DrawListPanel(g);
        DrawItems(g);

        SyncLayerBitmapToHbitmap();
        PushLayeredBitmap();
    }

    /// <summary>
    /// 静态层只画分类环的底、分割线与标签文字 —— 这些只在标签集合/计数或窗体尺寸变化时才变。
    /// 悬停高亮、分组外环、中心圆都随指针实时变化，改由 RenderLayered 每帧叠加绘制；
    /// 否则每滑过一个扇区就要 new 一张整窗位图重画全部内容，这正是原来「不跟手」的主因。
    /// </summary>
    private void EnsureStaticLayer(bool fast)
    {
        if (_staticLayer != null
            && _staticLayer.Width == Width
            && _staticLayer.Height == Height
            && StaticTabsMatch())
        {
            return;
        }

        InvalidateStaticLayer();
        _staticLayer = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(_staticLayer))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = fast ? PixelOffsetMode.Default : PixelOffsetMode.HighQuality;
            g.CompositingQuality = fast ? CompositingQuality.HighSpeed : CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            DrawSegmentsBase(g);
        }
        _staticPixels = _staticLayer.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        _staticTabs = _tabs.Select(tab => (tab.Kind, tab.Count)).ToArray();
    }

    /// <summary>静态层缓存签名：标签种类与计数，任一变化都要重绘标签文字。</summary>
    private bool StaticTabsMatch()
    {
        if (_staticTabs.Length != _tabs.Count) return false;
        for (int i = 0; i < _tabs.Count; i++)
            if (_staticTabs[i] != (_tabs[i].Kind, _tabs[i].Count)) return false;
        return true;
    }

    private void RebuildTabs()
    {
        _tabs.Clear();
        var historyEnabled = _configManager.Config.ClipboardHistory?.Enabled != false;

        // 右侧扇区自上而下 = 用户配置的标签顺序（MainPopupTabOrder，与经典面板共用）
        foreach (var kind in CreateTabOrder(_configManager.Config.MainPopupTabOrder))
        {
            if (kind == TabKind.ClipboardHistory && !historyEnabled)
                continue;

            _tabs.Add(new TabSlot
            {
                Kind = kind,
                Label = GetTabLabel(kind)
            });
        }

        RelayoutGeometry();
    }

    private static IEnumerable<TabKind> CreateTabOrder(IEnumerable<string>? savedOrder)
    {
        var included = new HashSet<TabKind>();
        foreach (var saved in savedOrder ?? [])
        {
            if (Enum.TryParse<TabKind>(saved, ignoreCase: true, out var kind)
                && Enum.IsDefined(kind)
                && included.Add(kind))
            {
                yield return kind;
            }
        }

        foreach (var kind in DefaultTabOrder)
        {
            if (included.Add(kind))
                yield return kind;
        }
    }

    private int CountForTab(TabKind kind)
    {
        return kind switch
        {
            TabKind.Folders => _configManager.Config.Entries.Count(e => e.Type == EntryType.Folder),
            TabKind.Files => _configManager.Config.Entries.Count(e => e.Type == EntryType.File),
            TabKind.Urls => _configManager.Config.Entries.Count(e => e.Type == EntryType.Url),
            // +1：内置「今天日期」动态条目
            TabKind.Texts => _configManager.Config.Entries.Count(e => e.Type == EntryType.Text) + 1,
            TabKind.ClipboardHistory => _clipboardHistory?.Count ?? 0,
            TabKind.RecentItems => WindowsRecentItemsService.GetItems().Count,
            _ => 0
        };
    }

    private void RelayoutGeometry()
    {
        _hubR = S(HubRadiusLogical);
        _fanInnerR = S(FanInnerRadiusLogical);
        _fanOuterR = S(FanOuterRadiusLogical);

        if (_tabs.Count == 0)
        {
            _groups.Clear();
            _fanGroupOuterR = _fanOuterR;
            _contentOuterR = _fanOuterR;
            return;
        }

        var n = _tabs.Count;
        var sweep = FanTotalSweepDeg / n;
        for (var i = 0; i < n; i++)
        {
            _tabs[i].StartDeg = FanStartDeg + i * sweep;
            _tabs[i].SweepDeg = sweep;
        }

        RebuildGroupSlots();
        LayoutItemList();
    }

    /// <summary>
    /// 仅当「焦点标签」存在分组时生成外环。
    /// 始终跟随已点击的分类，悬停其他标签不会替换分组或列表。
    /// 分组均分整个右半大扇形；「全部」落在焦点标签中线最近的扇区，保证径向最短滑轨先到「全部」。
    /// </summary>
    private void RebuildGroupSlots()
    {
        _groups.Clear();

        var focusTab = _activeTab;
        if (!focusTab.HasValue || !TabSupportsGroups(focusTab.Value))
        {
            UpdateGroupRingRadius();
            return;
        }

        var typeEntries = GetTypeEntriesForTab(focusTab.Value);
        var names = EntryQueries.OrderedGroupNames(typeEntries);
        if (names.Count == 0)
        {
            UpdateGroupRingRadius();
            return;
        }

        // 「全部」+ 具体分组，均分右半环；「全部」插到离焦点标签中线最近的位置
        var total = names.Count + 1;
        var unit = FanTotalSweepDeg / total;
        var tabMid = _tabs.FirstOrDefault(t => t.Kind == focusTab.Value)?.MidDeg
                     ?? (FanStartDeg + FanTotalSweepDeg / 2f);

        var allIndex = 0;
        var bestDist = float.MaxValue;
        for (var i = 0; i < total; i++)
        {
            var mid = FanStartDeg + i * unit + unit / 2f;
            var dist = MathF.Abs(mid - tabMid);
            if (dist < bestDist)
            {
                bestDist = dist;
                allIndex = i;
            }
        }

        var ordered = new string[total];
        ordered[allIndex] = EntryQueries.AllGroupsLabel;
        var nameIndex = 0;
        for (var i = 0; i < total; i++)
        {
            if (i == allIndex)
                continue;
            ordered[i] = names[nameIndex++];
        }

        for (var i = 0; i < total; i++)
        {
            var name = ordered[i];
            var count = string.Equals(name, EntryQueries.AllGroupsLabel, StringComparison.OrdinalIgnoreCase)
                ? typeEntries.Count
                : typeEntries.Count(e =>
                    string.Equals(EntryQueries.NormalizeGroupName(e.Group), name, StringComparison.OrdinalIgnoreCase));
            _groups.Add(new GroupSlot
            {
                ParentTab = focusTab.Value,
                Name = name,
                Count = count,
                StartDeg = FanStartDeg + i * unit,
                SweepDeg = unit
            });
        }

        UpdateGroupRingRadius();
    }

    /// <summary>有分组扇区时外环可点可选；列表侧始终按「是否配置过分组」预留宽度，避免跳动。</summary>
    private void UpdateGroupRingRadius()
    {
        _fanGroupOuterR = _groups.Count > 0
            ? S(FanOuterRadiusLogical + FanGroupRingWidthLogical)
            : _fanOuterR;
        _contentOuterR = HasAnyConfiguredGroups()
            ? S(FanOuterRadiusLogical + FanGroupRingWidthLogical)
            : _fanOuterR;
    }

    private static bool TabSupportsGroups(TabKind kind)
        => kind is TabKind.Folders or TabKind.Files or TabKind.Urls or TabKind.Texts;

    private List<QuickEntry> GetTypeEntriesForTab(TabKind kind)
    {
        var type = kind switch
        {
            TabKind.Folders => EntryType.Folder,
            TabKind.Files => EntryType.File,
            TabKind.Urls => EntryType.Url,
            TabKind.Texts => EntryType.Text,
            _ => EntryType.Folder
        };
        return EntryQueries.ByType(_configManager.Config.Entries, type);
    }

    /// <summary>列表固定在扇区更右侧；高度按最多 MaxVisibleItems 行，超出靠 _scrollIndex 滑动。</summary>
    private void LayoutItemList()
    {
        _listPanelBounds = RectangleF.Empty;
        _listClipBounds = RectangleF.Empty;
        if (_items.Count == 0)
        {
            _scrollIndex = 0;
            return;
        }

        var rowH = S(ListRowHeightLogical);
        var gap = S(ListRowGapLogical);
        var pad = S(ListPanelPadLogical);
        var n = _items.Count;
        var margin = S(FormPadLogical);
        _visibleItemCapacity = Math.Clamp((int)MathF.Floor(
            (Height - margin * 2 - pad * 2 + gap) / (rowH + gap)), 1, MaxVisibleItems);
        var visible = Math.Min(n, _visibleItemCapacity);
        _scrollIndex = ClampScrollIndex(_scrollIndex, n, visible);

        var totalH = visible * rowH + Math.Max(0, visible - 1) * gap;
        // 可滚动时右侧预留细滚动条
        var scrollGutter = CanScrollList ? S(ListScrollGutterLogical) : 0f;
        var panelH = totalH + pad * 2;

        // 内容最右点 = center.X + contentOuterR（含分组外环）；列表必须完全在其右侧
        var fanRight = _center.X + _contentOuterR;
        var listLeft = fanRight + S(ListGapFromFanLogical);

        var panelW = Math.Min(S(ListRowWidthLogical) + pad * 2 + scrollGutter, Width - margin - listLeft);
        var rowW = Math.Max(1f, panelW - pad * 2 - scrollGutter);

        // 垂直居中于窗体（比跟随扇区中点更稳，减少上下跳动）
        var listTop = (Height - panelH) / 2f;
        listTop = Math.Clamp(listTop, margin, Math.Max(margin, Height - panelH - margin));

        _listPanelBounds = new RectangleF(listLeft, listTop, panelW, panelH);
        _listClipBounds = new RectangleF(listLeft + pad, listTop + pad, rowW, totalH);

        for (var i = 0; i < n; i++)
        {
            var visRow = i - _scrollIndex;
            if (visRow < 0 || visRow >= visible)
            {
                _items[i].TargetBounds = RectangleF.Empty;
                _items[i].Stagger = 0f;
                continue;
            }

            _items[i].TargetBounds = new RectangleF(
                listLeft + pad,
                listTop + pad + visRow * (rowH + gap),
                rowW,
                rowH);
            // 更小错峰，动画更干脆（仅当前视口内）
            _items[i].Stagger = visRow * 0.02f;
        }

        EnsureVisibleIcons();
    }

    private static int ClampScrollIndex(int scroll, int itemCount, int visibleCount)
    {
        if (itemCount <= visibleCount)
            return 0;
        return Math.Clamp(scroll, 0, itemCount - visibleCount);
    }

    private bool CanScrollList => _items.Count > _visibleItemCapacity;

    private int MaxScrollIndex => Math.Max(0, _items.Count - _visibleItemCapacity);

    private bool TryScrollList(int deltaRows, Point? screenPtForHover = null)
    {
        if (!CanScrollList || deltaRows == 0)
            return false;

        var next = ClampScrollIndex(_scrollIndex + deltaRows, _items.Count, _visibleItemCapacity);
        if (next == _scrollIndex)
            return false;

        _scrollIndex = next;
        LayoutItemList();

        // 滚轮浏览后刷新指针下的高亮，不自动执行。
        if (screenPtForHover.HasValue)
            ApplyPointerAtClientPoint(PointToClient(screenPtForHover.Value));
        else if (_hoverItemIndex >= 0
                 && (_hoverItemIndex < _scrollIndex || _hoverItemIndex >= _scrollIndex + _visibleItemCapacity))
        {
            _hoverItemIndex = -1;
        }

        // 滚动不重跑入场动画
        foreach (var item in _items)
        {
            if (!item.TargetBounds.IsEmpty)
                item.AnimT = 1f;
        }

        RequestRender();
        return true;
    }

    private void OnListMouseWheel(object? sender, MouseEventArgs e)
    {
        if (!Visible || _gestureMode || _items.Count == 0 || !CanScrollList)
            return;

        // WinForms：Delta>0 为向上滚 → 列表内容上移 → 减小首行下标
        var steps = Math.Max(1, Math.Abs(e.Delta) / 120);
        var deltaRows = e.Delta > 0 ? -steps : steps;
        TryScrollList(deltaRows, PointToScreen(e.Location));
    }

    private void ClearItems(bool disposeOwned)
    {
        if (disposeOwned)
        {
            foreach (var item in _items)
            {
                if (item.OwnsIcon)
                    item.Icon?.Dispose();
            }
        }

        _items.Clear();
        _listPanelBounds = RectangleF.Empty;
        _listClipBounds = RectangleF.Empty;
        _scrollIndex = 0;
    }

    private void OnClipboardHistoryChanged()
    {
        if (IsDisposed || !IsHandleCreated || !Visible) return;
        if (_activeTab == TabKind.ClipboardHistory)
        {
            var scroll = _scrollIndex;
            LoadItemsForActiveTab(restartAnim: false);
            _scrollIndex = scroll;
            LayoutItemList();
        }
        else
            foreach (var tab in _tabs) tab.Count = CountForTab(tab.Kind);
        RequestRender();
    }

    private void OnRecentItemsChanged()
    {
        if (!Visible || IsDisposed) return;
        if (_activeTab == TabKind.RecentItems)
        {
            var scroll = _scrollIndex;
            LoadItemsForActiveTab(restartAnim: false);
            _scrollIndex = scroll;
            LayoutItemList();
        }
        else if (_tabs.FirstOrDefault(t => t.Kind == TabKind.RecentItems) is { } tab)
            tab.Count = CountForTab(tab.Kind);
        RequestRender();
    }

    private void LoadItemsForActiveTab(bool restartAnim)
    {
        ClearItems(disposeOwned: true);
        // 隐藏窗口可以直接按目标屏重排，不一定先收到 DPI 变更消息。
        // 清掉引用旧图标的条目后，再按实际绘制尺寸更新缓存。
        var glyphSize = GlyphSize;
        if (_cachedGlyphSize != glyphSize)
        {
            ResetDpiDependentIcons();
            _cachedGlyphSize = glyphSize;
        }
        _hoverItemIndex = -1;
        _scrollIndex = 0;

        if (!_activeTab.HasValue)
        {
            RequestRender();
            return;
        }

        // 刷新扇区计数；分组无效时回退「全部」再加载
        foreach (var tab in _tabs)
            tab.Count = CountForTab(tab.Kind);
        ReconcileActiveGroup();

        switch (_activeTab.Value)
        {
            case TabKind.ClipboardHistory:
                foreach (var hist in (_clipboardHistory?.GetItems() ?? []))
                {
                    _items.Add(new ItemSlot
                    {
                        Title = hist.Preview(40),
                        Subtitle = hist.Kind == ClipboardHistoryKind.Image ? FormatRelativeTime(hist.CopiedAt)
                            : $"{FormatRelativeTime(hist.CopiedAt)} · {hist.Details}",
                        Payload = hist,
                    });
                }
                break;

            case TabKind.RecentItems:
                foreach (var recent in WindowsRecentItemsService.GetItems())
                {
                    _items.Add(new ItemSlot
                    {
                        Title = Truncate(recent.Name, 32),
                        Subtitle = recent.IsDirectory ? FolderPathLabel.ParentName(recent.DisplayPath) : "",
                        Payload = recent,
                        OwnsIcon = false
                    });
                }
                break;

            default:
                foreach (var entry in GetEntriesForTab(_activeTab.Value))
                {
                    var slot = new ItemSlot
                    {
                        Title = Truncate(entry.Name, 32),
                        Subtitle = entry.Type == EntryType.Text
                            ? Truncate(entry.Path.Replace("\r\n", " ").Replace('\n', ' '), 48)
                            : Truncate(entry.Path, 48),
                        Payload = entry
                    };
                    _items.Add(slot);
                }
                break;
        }

        LayoutItemList();
        // 这里只是刷新了各标签的计数，静态层缓存签名会自行判断要不要重绘；
        // 不要无条件失效 —— 否则每次跨标签都会重建整张静态位图，正是卡顿的来源。

        if (restartAnim)
            StartFireworkAnim();
        else
        {
            foreach (var item in _items)
                item.AnimT = 1f;
            RequestRender();
        }
    }

    private void AssignEntryIcon(ItemSlot slot, QuickEntry entry)
    {
        switch (entry.Type)
        {
            case EntryType.Folder:
                QueuePathIcon(slot, entry.Path, isDirectory: true);
                break;
            case EntryType.File:
                QueuePathIcon(slot, entry.Path, isDirectory: false);
                break;
            case EntryType.Url:
                var cached = _faviconService.TryGetMemoryCached(entry.Path);
                slot.Icon = cached ?? GetWebPlaceholder();
                if (cached == null && !_faviconService.IsKnownMiss(entry.Path))
                    _ = LoadFaviconAsync(slot, entry.Path);
                break;
            case EntryType.Text:
                slot.Icon = GetCachedGlyphIcon("text");
                break;
        }
    }

    private void EnsureVisibleIcons()
    {
        if (!IsHandleCreated)
            return;

        var end = Math.Min(_items.Count, _scrollIndex + _visibleItemCapacity);
        for (var i = _scrollIndex; i < end; i++)
        {
            var slot = _items[i];
            if (slot.IconRequested)
                continue;
            slot.IconRequested = true;
            if (slot.Payload is QuickEntry entry)
                AssignEntryIcon(slot, entry);
            else if (slot.Payload is ClipboardHistoryItem history)
            {
                var thumbnail = ClipboardHistoryContent.CreateThumbnail(history);
                slot.Icon = thumbnail ?? GetCachedGlyphIcon(history.Kind == ClipboardHistoryKind.Files ? "file" : "clipboard");
                slot.OwnsIcon = thumbnail != null;
            }
            else if (slot.Payload is WindowsRecentItem recent)
            {
                QueuePathIcon(slot, recent.LaunchPath, recent.IsDirectory);
                if (!recent.IsDirectory) QueueRecentParent(slot, recent);
            }
        }
    }

    private void QueueRecentParent(ItemSlot slot, WindowsRecentItem recent)
    {
        _iconLoader.Enqueue(() =>
        {
            var target = WindowsRecentFolders.ReadShortcutTarget(recent.LaunchPath);
            if (target.Length == 0 || IsDisposed || !IsHandleCreated) return;
            var parent = FolderPathLabel.ParentName(target);
            var isDirectory = Directory.Exists(target);
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || !_items.Contains(slot)) return;
                    slot.Subtitle = parent;
                    slot.Payload = recent with { DisplayPath = target, IsDirectory = isDirectory };
                    RequestRender();
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    private void QueuePathIcon(ItemSlot slot, string path, bool isDirectory)
    {
        slot.Icon = GetCachedGlyphIcon(isDirectory ? "folder" : "file");
        if (string.IsNullOrWhiteSpace(path))
            return;

        var useLargeIcon = S(IconLogical) >= 32f;
        _iconLoader.Enqueue(() =>
        {
            Bitmap? bitmap = null;
            try
            {
                if (IsDisposed)
                    return;
                // Shell 图标读取在现有 STA 工作者上执行，不阻塞点击和滚动。
                bitmap = IconExtractor.GetIcon(path, isDirectory, useLargeIcon)?.ToBitmap();
                if (bitmap == null)
                    return;
                if (IsDisposed || !IsHandleCreated)
                {
                    bitmap.Dispose();
                    return;
                }
                BeginInvoke(() =>
                {
                    // 分类已切换或窗口已释放时，不把旧图标交给新的列表。
                    if (IsDisposed || !_items.Contains(slot))
                    {
                        bitmap.Dispose();
                        return;
                    }
                    slot.Icon = bitmap;
                    slot.OwnsIcon = true;
                    RequestRender();
                });
            }
            catch
            {
                bitmap?.Dispose();
            }
        });
    }

    private Image GetWebPlaceholder()
    {
        if (_webPlaceholder != null)
            return _webPlaceholder;

        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("Quickstart.Resources.web-url.png");
            if (stream != null)
            {
                _webPlaceholder = Image.FromStream(stream);
                return _webPlaceholder;
            }
        }
        catch
        {
            // ignore
        }

        _webPlaceholder = CreateGlyphBitmap("\uE774", Accent);
        return _webPlaceholder;
    }

    private Image GetCachedGlyphIcon(string kind)
    {
        if (_iconCache.TryGetValue("glyph:" + kind, out var cached))
            return cached;

        var (glyph, color) = kind switch
        {
            "folder" => ("\uE8B7", Color.FromArgb(120, 130, 145)),
            "file" => ("\uE8A5", Color.FromArgb(120, 130, 145)),
            "text" => ("\uE8C1", Color.FromArgb(120, 130, 145)),
            "clipboard" => ("\uE77F", Color.FromArgb(120, 130, 145)),
            _ => ("\uE8A5", Color.FromArgb(120, 130, 145))
        };

        var bmp = CreateGlyphBitmap(glyph, color);
        _iconCache["glyph:" + kind] = bmp;
        return bmp;
    }

    private int GlyphSize => Math.Max(22, (int)S(22));

    private Bitmap CreateGlyphBitmap(string glyph, Color color)
    {
        var size = GlyphSize;
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);
        using var font = new Font("Segoe MDL2 Assets", size * 0.58f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, font, brush, new RectangleF(0, 0, size, size), sf);
        return bmp;
    }

    private async Task LoadFaviconAsync(ItemSlot slot, string url)
    {
        try
        {
            var image = await _faviconService.GetFaviconAsync(url);
            if (image == null || IsDisposed || !_items.Contains(slot)) return;
            slot.Icon = image;
            RequestRender();
        }
        catch
        {
            // ignore
        }
    }

    private IEnumerable<QuickEntry> GetEntriesForTab(TabKind kind)
    {
        var typeEntries = GetTypeEntriesForTab(kind);
        var activeGroup = TabSupportsGroups(kind) ? _activeGroup : EntryQueries.AllGroupsLabel;

        IEnumerable<QuickEntry> scoped = string.Equals(activeGroup, EntryQueries.AllGroupsLabel, StringComparison.OrdinalIgnoreCase)
            ? typeEntries
            : typeEntries.Where(e =>
                string.Equals(EntryQueries.NormalizeGroupName(e.Group), activeGroup, StringComparison.OrdinalIgnoreCase));

        IEnumerable<QuickEntry> ordered = kind == TabKind.Folders && _configManager.Config.SortFoldersByFrequency
            ? EntryQueries.ByUsageFrequency(scoped)
            : _configManager.Config.SortByRecentUsage
            ? scoped.OrderBy(e => e.SortOrder).ThenByDescending(e => e.LastUsedAt)
            : scoped.OrderBy(e => e.SortOrder);

        // 文本分类 +「全部」时置顶内置「今天日期」动态条目
        if (kind == TabKind.Texts
            && string.Equals(activeGroup, EntryQueries.AllGroupsLabel, StringComparison.OrdinalIgnoreCase))
        {
            ordered = ordered.Prepend(DynamicTextEntries.CreateTodayDateEntry());
        }

        return ordered;
    }

    private void ReconcileActiveGroup()
    {
        if (string.Equals(_activeGroup, EntryQueries.AllGroupsLabel, StringComparison.OrdinalIgnoreCase))
            return;
        if (!_activeTab.HasValue || !TabSupportsGroups(_activeTab.Value))
        {
            _activeGroup = EntryQueries.AllGroupsLabel;
            return;
        }

        var names = EntryQueries.OrderedGroupNames(GetTypeEntriesForTab(_activeTab.Value));
        if (names.All(n => !string.Equals(n, _activeGroup, StringComparison.OrdinalIgnoreCase)))
            _activeGroup = EntryQueries.AllGroupsLabel;
    }

    private void StartFireworkAnim()
    {
        _animStartTick = Environment.TickCount64;
        _animating = true;
        foreach (var item in _items)
        {
            // 仅视口内做入场动画；屏外项保持就绪，滚到时直接显示
            item.AnimT = item.TargetBounds.IsEmpty ? 1f : 0f;
        }

        // 先出一帧静态层，再进动画
        EnsureStaticLayer(fast: false);
        if (!_animTimer.Enabled)
            _animTimer.Start();
        RenderLayered(fast: true);
    }

    private void OnAnimTick()
    {
        if (!_animating)
        {
            _animTimer.Stop();
            return;
        }

        var elapsed = Environment.TickCount64 - _animStartTick;
        var allDone = true;
        var end = Math.Min(_items.Count, _scrollIndex + _visibleItemCapacity);

        for (var i = _scrollIndex; i < end; i++)
        {
            var item = _items[i];
            if (item.TargetBounds.IsEmpty)
            {
                item.AnimT = 1f;
                continue;
            }

            var local = (elapsed / (float)AnimDurationMs) - item.Stagger;
            if (local < 0f)
            {
                item.AnimT = 0f;
                allDone = false;
                continue;
            }

            var t = Math.Clamp(local, 0f, 1f);
            // easeOutCubic：前快后稳
            item.AnimT = 1f - (1f - t) * (1f - t) * (1f - t);
            if (t < 1f)
                allDone = false;
        }

        // 定时器线程即 UI 线程：直接渲染，不走 BeginInvoke
        if (allDone)
        {
            _animating = false;
            _animTimer.Stop();
            foreach (var item in _items)
                item.AnimT = 1f;
            // 结束时高质量补一帧
            RenderLayered(fast: false);
        }
        else RenderLayered(fast: true);
    }

    /// <summary>
    /// 指针命中判定：圆环内按扇区选择，圆环外到列表之间保留当前分类与分组。
    /// </summary>
    private void HitTest(Point client, out TabKind? tab, out string? group, out int itemIndex)
    {
        tab = null;
        group = null;
        itemIndex = -1;

        // 1) 列表：只命中实际可见条目，不向空白区扩展。
        var listHit = _listPanelBounds;
        if (!listHit.IsEmpty && listHit.Contains(client))
        {
            itemIndex = FindVisibleItem(client);
            // 返回当前标签 + 当前分组，避免外层把 group=null 误判为「全部」
            tab = _activeTab;
            group = IsAllGroups(_activeGroup) ? null : _activeGroup;
            return;
        }

        var dx = client.X - _center.X;
        var dy = client.Y - _center.Y;
        var dist = MathF.Sqrt(dx * dx + dy * dy);
        var deg = MathF.Atan2(dy, dx) * 180f / MathF.PI;

        // 2) 中心圆和圆环外的过渡区保持选择，不能把扇区按角度无限延伸到列表旁。
        var hubCutoff = (_hubR + _fanInnerR) / 2f;
        if (dist <= hubCutoff || dist > _fanGroupOuterR)
        {
            tab = _activeTab;
            group = IsAllGroups(_activeGroup) ? null : _activeGroup;
            return;
        }

        // 3) 分组外环：只在实际外环范围内切换分组。
        if (_groups.Count > 0 && dist > _fanOuterR)
        {
            if (TryPickGroup(deg, out var groupSlot))
            {
                tab = groupSlot.ParentTab;
                group = groupSlot.Name;
                return;
            }

            tab = _activeTab;
            group = IsAllGroups(_activeGroup) ? null : _activeGroup;
            return;
        }

        // 4) 分类环：中心圆外侧到分组环内沿都算；命中即「该标签全部」（group 保持 null）
        if (TryPickTab(deg, out var tabSlot))
        {
            tab = tabSlot.Kind;
            return;
        }

        // 5) 左半环等未覆盖区域：保持当前分类与分组
        tab = _activeTab;
        group = IsAllGroups(_activeGroup) ? null : _activeGroup;
    }

    private bool TryPickTab(float deg, out TabSlot slot)
    {
        slot = _tabs.FirstOrDefault(t => AngleInSweep(deg, t.StartDeg, t.SweepDeg))!;
        return slot != null;
    }

    private bool TryPickGroup(float deg, out GroupSlot slot)
    {
        slot = _groups.FirstOrDefault(g => AngleInSweep(deg, g.StartDeg, g.SweepDeg))!;
        return slot != null;
    }

    /// <summary>仅实际可见行可以点击；边距、滚动条和行间空白不吸附到条目。</summary>
    private int FindVisibleItem(Point client)
    {
        var end = Math.Min(_items.Count, _scrollIndex + _visibleItemCapacity);
        for (var i = _scrollIndex; i < end; i++)
        {
            if (_items[i].AnimT >= 0.4f && GetAnimatedItemBounds(_items[i]).Contains(client))
                return i;
        }
        return -1;
    }

    private static bool AngleInSweep(float deg, float start, float sweep)
    {
        // 归一化到 [-180, 180)
        static float Norm(float a)
        {
            while (a < -180f) a += 360f;
            while (a >= 180f) a -= 360f;
            return a;
        }

        var d = Norm(deg);
        var s = Norm(start);
        var e = Norm(start + sweep);

        if (sweep >= 359.9f)
            return true;

        // start→end 顺时针扫过（GDI 正方向）
        // 在屏幕 atan2 中，顺时针：角度增加
        if (s <= e)
            return d >= s && d <= e;

        // 跨越 ±180
        return d >= s || d <= e;
    }

    private RectangleF GetAnimatedItemBounds(ItemSlot item)
    {
        var target = item.TargetBounds;
        if (target.IsEmpty)
            return RectangleF.Empty;

        var t = Math.Clamp(item.AnimT, 0f, 1f);
        if (t >= 0.999f)
            return target;

        // 轻量：从左侧（扇区外缘）水平滑入，不缩放，减少每帧几何计算
        var slide = S(28f) * (1f - t);
        return new RectangleF(target.X - slide, target.Y, target.Width, target.Height);
    }

    /// <summary>分类环基础外观：整块浅底、分割线、标签文字（普通色）。属于静态层。</summary>
    private void DrawSegmentsBase(Graphics g)
    {
        if (_tabs.Count == 0)
            return;

        // 外环底：整块浅底 + 细描边，平面分割
        using (var fanPath = CreateDonutSegmentPath(_center, _fanInnerR, _fanOuterR, FanStartDeg, FanTotalSweepDeg))
        {
            using (var brush = new SolidBrush(SegmentFill))
                g.FillPath(brush, fanPath);
            using (var pen = new Pen(SegmentBorder, Math.Max(1f, S(1.1f))))
                g.DrawPath(pen, fanPath);
        }

        foreach (var slot in _tabs)
        {
            // 扇区分割线（平面 UI：细线而非描边块）
            DrawSegmentDivider(g, slot.StartDeg);
            if (slot == _tabs[^1])
                DrawSegmentDivider(g, slot.StartDeg + slot.SweepDeg);

            DrawTabLabel(g, slot, SegmentText, SegmentCount);
        }
    }

    /// <summary>
    /// 分类环的悬停 / 选中高亮，属于动态层。
    /// 底色刻意用不透明色：直接盖住静态层里的普通色文字后再重绘强调色，省掉一次整窗重建。
    /// </summary>
    private void DrawSegmentHighlights(Graphics g)
    {
        foreach (var slot in _tabs)
        {
            var active = slot.Kind == _activeTab;
            var hot = slot.Kind == _hoverTab && !active;
            if (!active && !hot)
                continue;

            using (var path = CreateDonutSegmentPath(_center, _fanInnerR, _fanOuterR, slot.StartDeg, slot.SweepDeg))
            {
                using var brush = new SolidBrush(active ? AccentSoft : SegmentHoverFill);
                g.FillPath(brush, path);
            }

            // 底色盖掉了分割线，补回该扇区两侧
            DrawSegmentDivider(g, slot.StartDeg);
            if (slot == _tabs[^1])
                DrawSegmentDivider(g, slot.StartDeg + slot.SweepDeg);

            if (active)
            {
                // 外弧强调条：贴在分类环外缘内侧（分组环在更外侧时仍清晰）
                const float degPad = 0.6f;
                using var outerAccent = CreateDonutSegmentPath(
                    _center,
                    _fanOuterR - S(3.2f),
                    _fanOuterR - S(0.4f),
                    slot.StartDeg + degPad,
                    Math.Max(1f, slot.SweepDeg - degPad * 2f));
                using var accentBrush = new SolidBrush(Accent);
                g.FillPath(accentBrush, outerAccent);
            }

            DrawTabLabel(g, slot, SegmentTextHot, Color.FromArgb(70, 118, 180));
        }
    }

    /// <summary>标签名与计数画在扇区中线处；颜色由调用方给，基础层与高亮层复用。</summary>
    private void DrawTabLabel(Graphics g, TabSlot slot, Color titleColor, Color countColor)
    {
        var midR = (_fanInnerR + _fanOuterR) / 2f;
        var rad = slot.MidDeg * MathF.PI / 180f;
        var tx = _center.X + MathF.Cos(rad) * midR;
        var ty = _center.Y + MathF.Sin(rad) * midR;

        var title = slot.Label;
        var count = $"{slot.Count} 项";
        var titleSize = g.MeasureString(title, _segmentTitleFont);
        var countSize = g.MeasureString(count, _segmentCountFont);

        var blockH = titleSize.Height + countSize.Height - S(2);
        var titlePos = new PointF(tx - titleSize.Width / 2f, ty - blockH / 2f);
        var countPos = new PointF(tx - countSize.Width / 2f, titlePos.Y + titleSize.Height - S(2));

        using (var b = new SolidBrush(titleColor))
            g.DrawString(title, _segmentTitleFont, b, titlePos);
        using (var b = new SolidBrush(countColor))
            g.DrawString(count, _segmentCountFont, b, countPos);
    }

    /// <summary>
    /// 分类环外侧窄环：仅焦点标签有分组时绘制；分组均分整个右半大扇形。
    /// 名称沿弧绘制并裁剪在扇区内，避免溢出到列表。
    /// </summary>
    private void DrawGroupRing(Graphics g)
    {
        if (_groups.Count == 0 || _fanGroupOuterR <= _fanOuterR + 0.5f)
            return;

        var ringInner = _fanOuterR + S(0.6f);
        var ringOuter = _fanGroupOuterR;

        // 整半环底
        using (var basePath = CreateDonutSegmentPath(_center, ringInner, ringOuter, FanStartDeg, FanTotalSweepDeg))
        {
            using (var brush = new SolidBrush(GroupRingFill))
                g.FillPath(brush, basePath);
            using (var pen = new Pen(GroupRingBorder, Math.Max(1f, S(1f))))
                g.DrawPath(pen, basePath);
        }

        foreach (var slot in _groups)
        {
            var active = slot.ParentTab == _activeTab
                && string.Equals(slot.Name, _activeGroup, StringComparison.OrdinalIgnoreCase);
            var hot = string.Equals(slot.Name, _hoverGroup, StringComparison.OrdinalIgnoreCase)
                && !active;

            if (active || hot)
            {
                using var path = CreateDonutSegmentPath(_center, ringInner, ringOuter, slot.StartDeg, slot.SweepDeg);
                using var brush = new SolidBrush(active ? AccentSoft : SegmentHoverFill);
                g.FillPath(brush, path);
            }

            DrawGroupDivider(g, ringInner, ringOuter, slot.StartDeg);
            if (slot == _groups[^1])
                DrawGroupDivider(g, ringInner, ringOuter, slot.StartDeg + slot.SweepDeg);

            if (active)
            {
                const float degPad = 0.5f;
                using var outerAccent = CreateDonutSegmentPath(
                    _center,
                    ringOuter - S(2.4f),
                    ringOuter - S(0.3f),
                    slot.StartDeg + degPad,
                    Math.Max(1f, slot.SweepDeg - degPad * 2f));
                using var accentBrush = new SolidBrush(Accent);
                g.FillPath(accentBrush, outerAccent);
            }

            DrawGroupLabel(g, slot, ringInner, ringOuter, active || hot);
        }
    }

    private void DrawGroupDivider(Graphics g, float innerR, float outerR, float deg)
    {
        var rad = deg * MathF.PI / 180f;
        var cos = MathF.Cos(rad);
        var sin = MathF.Sin(rad);
        var x1 = _center.X + cos * (innerR + S(0.5f));
        var y1 = _center.Y + sin * (innerR + S(0.5f));
        var x2 = _center.X + cos * (outerR - S(0.5f));
        var y2 = _center.Y + sin * (outerR - S(0.5f));
        using var pen = new Pen(SegmentDivider, Math.Max(1f, S(0.9f)));
        g.DrawLine(pen, x1, y1, x2, y2);
    }

    /// <summary>
    /// 窄环上的分组名：单字正立、沿弧切线依次排布，既可读又不会水平撑出环外。
    /// </summary>
    private void DrawGroupLabel(Graphics g, GroupSlot slot, float innerR, float outerR, bool emphasize)
    {
        if (string.IsNullOrEmpty(slot.Name))
            return;

        var midR = (innerR + outerR) / 2f;
        var rad = slot.MidDeg * MathF.PI / 180f;
        var tx = _center.X + MathF.Cos(rad) * midR;
        var ty = _center.Y + MathF.Sin(rad) * midR;
        var color = emphasize ? GroupTextHot : GroupText;

        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoClip | StringFormatFlags.NoWrap
        };

        // 字距按单字高度；可排字数受弧长限制
        var probe = g.MeasureString("国", _groupFont, int.MaxValue, sf);
        var step = Math.Max(S(9f), probe.Height * 0.92f);
        var arcLen = midR * (slot.SweepDeg * MathF.PI / 180f);
        var maxChars = Math.Max(1, (int)MathF.Floor((arcLen - S(3f)) / step));

        var name = slot.Name.Trim();
        string display;
        if (name.Length <= maxChars)
            display = name;
        else if (maxChars <= 1)
            display = name[..1];
        else
            display = name[..(maxChars - 1)] + "…";

        // 切线方向（顺时针）；下半环反向，使字序从上到下/从左到右更自然
        var tangentDeg = slot.MidDeg + 90f;
        if (slot.MidDeg > 0f)
            tangentDeg += 180f;
        var tRad = tangentDeg * MathF.PI / 180f;
        var tdx = MathF.Cos(tRad);
        var tdy = MathF.Sin(tRad);

        var n = display.Length;
        var totalSpan = (n - 1) * step;
        using var brush = new SolidBrush(color);
        for (var i = 0; i < n; i++)
        {
            var ch = display[i].ToString();
            var offset = -totalSpan / 2f + i * step;
            var cx = tx + tdx * offset;
            var cy = ty + tdy * offset;
            var size = g.MeasureString(ch, _groupFont, int.MaxValue, sf);
            g.DrawString(
                ch,
                _groupFont,
                brush,
                new RectangleF(cx - size.Width / 2f, cy - size.Height / 2f, size.Width, size.Height),
                sf);
        }
    }

    private void DrawSegmentDivider(Graphics g, float deg)
    {
        var rad = deg * MathF.PI / 180f;
        var cos = MathF.Cos(rad);
        var sin = MathF.Sin(rad);
        var x1 = _center.X + cos * (_fanInnerR + S(1));
        var y1 = _center.Y + sin * (_fanInnerR + S(1));
        var x2 = _center.X + cos * (_fanOuterR - S(1));
        var y2 = _center.Y + sin * (_fanOuterR - S(1));
        using var pen = new Pen(SegmentDivider, Math.Max(1f, S(1f)));
        g.DrawLine(pen, x1, y1, x2, y2);
    }

    private void DrawHub(Graphics g)
    {
        var rect = new RectangleF(_center.X - _hubR, _center.Y - _hubR, _hubR * 2, _hubR * 2);

        using (var path = new GraphicsPath())
        {
            path.AddEllipse(rect);
            using var brush = new SolidBrush(_hoverHub ? AccentSoft : HubFill);
            g.FillPath(brush, path);

            // 内圈细线 + 外圈强调环：扁平层次
            using var borderPen = new Pen(_hoverHub ? Accent : SegmentBorder, Math.Max(1f, S(1.15f)));
            g.DrawPath(borderPen, path);

            var ringInset = S(3.5f);
            var ringRect = RectangleF.Inflate(rect, -ringInset, -ringInset);
            using var ringPen = new Pen(_hoverHub ? Accent : AccentMuted, Math.Max(1.2f, S(1.5f)));
            g.DrawEllipse(ringPen, ringRect);
        }

        // 顶部小点：当前分类指示
        if (_activeTab.HasValue)
        {
            var dotR = S(3.2f);
            var dotCenter = new PointF(_center.X, rect.Y + S(11));
            using var dotBrush = new SolidBrush(HubRing);
            g.FillEllipse(dotBrush, dotCenter.X - dotR, dotCenter.Y - dotR, dotR * 2, dotR * 2);
        }

        var hasLast = _folderBrowser is { HasLastSession: true };
        var title = _hoverHub ? (hasLast ? "上次目录" : "本地搜索")
            : (_activeTab.HasValue ? GetTabLabel(_activeTab.Value) : "Quickstart");
        var count = _hoverHub ? "点击续接"
            : (_activeTab.HasValue ? $"{_tabs.FirstOrDefault(t => t.Kind == _activeTab.Value)?.Count ?? 0} 项" : "");

        using var titleBrush = new SolidBrush(_hoverHub ? SegmentTextHot : SegmentText);
        using var countBrush = new SolidBrush(_hoverHub ? Accent : SegmentCount);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        if (string.IsNullOrEmpty(count))
        {
            g.DrawString(title, _hubTitleFont, titleBrush, rect, sf);
        }
        else
        {
            var titleRect = new RectangleF(rect.X, rect.Y + rect.Height * 0.30f, rect.Width, rect.Height * 0.32f);
            var countRect = new RectangleF(rect.X, rect.Y + rect.Height * 0.56f, rect.Width, rect.Height * 0.24f);
            g.DrawString(title, _hubTitleFont, titleBrush, titleRect, sf);
            g.DrawString(count, _hubCountFont, countBrush, countRect, sf);
        }
    }

    private void DrawListPanel(Graphics g)
    {
        if (_listPanelBounds.IsEmpty || _items.Count == 0)
            return;

        var maxT = 0f;
        var end = Math.Min(_items.Count, _scrollIndex + _visibleItemCapacity);
        for (var i = _scrollIndex; i < end; i++)
            if (_items[i].AnimT > maxT) maxT = _items[i].AnimT;
        if (maxT < 0.04f)
            return;

        var alpha = (int)(Math.Clamp(maxT, 0f, 1f) * 255);

        using var path = CreateRoundRect(_listPanelBounds, S(FormStyler.StandardCornerRadius));
        using (var brush = new SolidBrush(Color.FromArgb(Math.Min(255, alpha), ListPanelFill)))
            g.FillPath(brush, path);
        using (var pen = new Pen(Color.FromArgb(Math.Min(255, alpha), ListPanelBorder), Math.Max(1f, S(1f))))
            g.DrawPath(pen, path);

        if (CanScrollList)
            DrawListScrollbar(g, alpha);
    }

    private void DrawListScrollbar(Graphics g, int alpha)
    {
        if (_listClipBounds.IsEmpty || !CanScrollList)
            return;

        var trackW = S(3.5f);
        var trackPad = S(3f);
        var trackX = _listPanelBounds.Right - trackPad - trackW;
        var trackY = _listClipBounds.Y;
        var trackH = _listClipBounds.Height;
        var track = new RectangleF(trackX, trackY, trackW, trackH);

        using (var brush = new SolidBrush(Color.FromArgb(Math.Min(200, alpha), ScrollTrack)))
        using (var path = CreateRoundRect(track, trackW / 2f))
            g.FillPath(brush, path);

        var visibleRatio = _visibleItemCapacity / (float)_items.Count;
        var thumbH = Math.Max(S(18f), trackH * visibleRatio);
        var maxScroll = MaxScrollIndex;
        var thumbT = maxScroll <= 0 ? 0f : _scrollIndex / (float)maxScroll;
        var thumbY = trackY + (trackH - thumbH) * thumbT;
        var thumb = new RectangleF(trackX, thumbY, trackW, thumbH);

        using (var brush = new SolidBrush(Color.FromArgb(Math.Min(230, alpha), ScrollThumb)))
        using (var path = CreateRoundRect(thumb, trackW / 2f))
            g.FillPath(brush, path);
    }

    private void DrawItems(Graphics g)
    {
        if (_items.Count == 0)
        {
            if (_activeTab.HasValue)
            {
                using var brush = new SolidBrush(HintColor);
                var msg = "暂无项目";
                var size = g.MeasureString(msg, _itemFont);
                var x = _center.X + _contentOuterR + S(18);
                g.DrawString(msg, _itemFont, brush, x, _center.Y - size.Height / 2f);
            }
            return;
        }

        var corner = S(10f);
        var accentBarW = S(3f);
        var visStart = _scrollIndex;
        var visEnd = Math.Min(_items.Count, _scrollIndex + _visibleItemCapacity);

        // 单遍绘制；高亮项最后画
        var hotIndex = _hoverItemIndex;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = visStart; i < visEnd; i++)
            {
                var hot = i == hotIndex;
                if (pass == 0 && hot) continue;
                if (pass == 1 && !hot) continue;

                var item = _items[i];
                if (item.TargetBounds.IsEmpty || item.AnimT <= 0.02f)
                    continue;

                var bounds = GetAnimatedItemBounds(item);
                if (bounds.IsEmpty)
                    continue;
                var alpha = (int)(Math.Clamp(item.AnimT, 0f, 1f) * 255);

                using (var path = CreateRoundRect(bounds, Math.Min(corner, bounds.Height / 2f)))
                using (var brush = new SolidBrush(Color.FromArgb(alpha, hot ? RowFillHot : RowFill)))
                using (var pen = new Pen(
                    Color.FromArgb(Math.Min(255, alpha), hot ? RowBorderHot : RowBorder),
                    hot ? Math.Max(1.2f, S(1.25f)) : Math.Max(1f, S(1f))))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }

                // 高亮左侧色条：平面强调
                if (hot && item.AnimT > 0.4f)
                {
                    var bar = new RectangleF(bounds.X + S(1), bounds.Y + S(8), accentBarW, bounds.Height - S(16));
                    using var barPath = CreateRoundRect(bar, accentBarW / 2f);
                    using var barBrush = new SolidBrush(Color.FromArgb(alpha, Accent));
                    g.FillPath(barBrush, barPath);
                }

                if (item.AnimT < 0.2f)
                    continue;

                var contentLeft = bounds.X + S(hot ? 12 : 10);
                var iconSize = S(item.Payload is ClipboardHistoryItem { ThumbnailPng.Length: > 0 } ? 36 : IconLogical);
                if (item.Icon != null)
                {
                    var ix = contentLeft;
                    var iy = bounds.Y + (bounds.Height - iconSize) / 2f;
                    try
                    {
                        // 动画中不做 ColorMatrix，直接贴图更快
                        g.DrawImage(item.Icon, ix, iy, iconSize, iconSize);
                    }
                    catch
                    {
                        // ignore
                    }
                    contentLeft = ix + iconSize + S(8);
                }

                var textRight = bounds.Right - S(10);
                if (SupportsInlinePreview(item))
                {
                    var extRect = ExternalActionBounds(bounds);
                    textRight = extRect.Left - S(4);
                    var extHot = hot && _hoverExternalAction;
                    if (extHot)
                    {
                        using var extPath = CreateRoundRect(extRect, S(6));
                        using var extFill = new SolidBrush(Color.FromArgb(alpha, UiTheme.DropTargetFill));
                        using var extBorder = new Pen(Color.FromArgb(alpha, UiTheme.Accent), Math.Max(1f, S(1f)));
                        g.FillPath(extFill, extPath);
                        g.DrawPath(extBorder, extPath);
                    }
                    else if (hot)
                    {
                        using var extPath = CreateRoundRect(extRect, S(6));
                        using var extFill = new SolidBrush(Color.FromArgb(Math.Min(190, alpha), UiTheme.Card));
                        using var extBorder = new Pen(Color.FromArgb(Math.Min(190, alpha), UiTheme.BorderSubtle), Math.Max(1f, S(1f)));
                        g.FillPath(extFill, extPath);
                        g.DrawPath(extBorder, extPath);
                    }
                    // 右侧清晰的外链图标（↗）：直接用外部程序打开；主区域默认浏览/预览。
                    var cx = extRect.X + extRect.Width / 2f;
                    var cy = extRect.Y + extRect.Height / 2f;
                    var d = S(4.2f);
                    var iconColor = extHot ? UiTheme.AccentText : hot ? UiTheme.TextSecondary : UiTheme.TextMuted;
                    using var extPen = new Pen(Color.FromArgb(alpha, iconColor), S(1.35f))
                    {
                        StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                    };
                    g.DrawLines(extPen, new PointF[]
                    {
                        new(cx + d * 0.1f, cy - d), new(cx - d, cy - d),
                        new(cx - d, cy + d), new(cx + d, cy + d), new(cx + d, cy - d * 0.1f)
                    });
                    g.DrawLine(extPen, cx - d * 0.15f, cy + d * 0.15f, cx + d, cy - d);
                    g.DrawLines(extPen, new PointF[]
                    {
                        new(cx + d * 0.35f, cy - d), new(cx + d, cy - d), new(cx + d, cy - d * 0.35f)
                    });
                }
                var textWidth = Math.Max(8f, textRight - contentLeft);
                var titleRect = new RectangleF(contentLeft, bounds.Y + S(4), textWidth, bounds.Height * 0.48f);
                using (var brush = new SolidBrush(Color.FromArgb(alpha, TitleColor)))
                using (var sf = new StringFormat
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                })
                    g.DrawString(item.Title, _itemFont, brush, titleRect, sf);

                if (!string.IsNullOrEmpty(item.Subtitle) && item.AnimT > 0.35f)
                {
                    var subRect = new RectangleF(contentLeft, bounds.Y + bounds.Height * 0.48f, textWidth, bounds.Height * 0.42f);
                    using var brush = new SolidBrush(Color.FromArgb(alpha, SubColor));
                    using var sf = new StringFormat
                    {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap
                    };
                    g.DrawString(item.Subtitle, _itemSubFont, brush, subRect, sf);
                }
            }
        }
    }

    /// <summary>环形扇区路径（GDI+ 角度：0=右，顺时针）。</summary>
    private static GraphicsPath CreateDonutSegmentPath(PointF center, float innerR, float outerR, float startDeg, float sweepDeg)
    {
        var path = new GraphicsPath();
        if (sweepDeg <= 0.01f || outerR <= innerR)
            return path;

        var outer = new RectangleF(center.X - outerR, center.Y - outerR, outerR * 2, outerR * 2);
        var inner = new RectangleF(center.X - innerR, center.Y - innerR, innerR * 2, innerR * 2);

        path.AddArc(outer, startDeg, sweepDeg);
        path.AddArc(inner, startDeg + sweepDeg, -sweepDeg);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath CreateRoundRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        var arc = new RectangleF(rect.X, rect.Y, d, d);
        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - d;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - d;
        path.AddArc(arc, 0, 90);
        arc.X = rect.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void ExecutePayload(object? payload)
    {
        switch (payload)
        {
            case QuickEntry entry:
                ExecuteEntry(entry);
                break;
            case ClipboardHistoryItem hist:
                ExecuteHistory(hist);
                break;
            case WindowsRecentItem recent:
                ExecuteRecent(recent);
                break;
        }
    }

    private void ExecuteEntry(QuickEntry entry)
    {
        if (entry.Type == EntryType.Folder)
        {
            _ = _launcher.OpenFolderOrNavigateAsync(entry, _deliveryTargetWindow);
            return;
        }
        if (entry.Type == EntryType.Text)
        {
            if (!DynamicTextEntries.IsDynamic(entry))
                _configManager.TouchEntry(entry.Id);
            DeliverText(
                DynamicTextEntries.ResolveContent(entry),
                _configManager.Config.TextEntryAction,
                fromHistory: false);
            return;
        }

        WindowActivator.AllowAnyForeground();
        try
        {
            if (entry.Type == EntryType.Url)
            {
                _configManager.TouchEntry(entry.Id);
                ProcessLauncher.OpenUrl(entry.Path);
            }
            else
            {
                _launcher.Open(entry);
            }
        }
        catch
        {
            // ignore
        }
    }

    private void ExecuteHistory(ClipboardHistoryItem item)
    {
        if (_clipboardHistory == null) return;
        var target = _deliveryTargetWindow == Handle ? IntPtr.Zero : _deliveryTargetWindow;
        _ = DeliverHistoryAsync(item, target);
    }

    private async Task DeliverHistoryAsync(ClipboardHistoryItem item, IntPtr target, bool? paste = null)
    {
        try
        {
            await _clipboardHistory!.DeliverItemAsync(item,
                paste ?? _configManager.Config.ClipboardHistoryAction == TextDeliveryAction.PasteAtCursor, target);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                MessageBox.Show(ex.Message, "剪贴板", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void DeliverText(string text, TextDeliveryAction action, bool fromHistory)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var canPaste = action == TextDeliveryAction.PasteAtCursor
            && PlainTextPasteService.IsValidTargetWindow(_deliveryTargetWindow)
            && _deliveryTargetWindow != Handle;

        if (canPaste)
        {
            var target = _deliveryTargetWindow;
            _ = PasteTextToTargetAsync(text, target, fromHistory);
            return;
        }

        _ = CopyHistoryAsync(text);
    }

    private async Task PasteTextToTargetAsync(string text, IntPtr targetWindow, bool fromHistory)
    {
        try
        {
            if (fromHistory && _clipboardHistory != null)
                await _clipboardHistory.CopyPlainTextAsync(text);

            await PlainTextPasteService.PasteTextAsync(text, targetWindow);
        }
        catch
        {
            try
            {
                await CopyHistoryAsync(text);
            }
            catch
            {
                // ignore
            }
        }
    }

    private async Task CopyHistoryAsync(string text)
    {
        try
        {
            if (_clipboardHistory != null)
                await _clipboardHistory.CopyPlainTextAsync(text);
            else if (!string.IsNullOrEmpty(text))
                Clipboard.SetText(text);
        }
        catch
        {
            // ignore
        }
    }

    private void ExecuteRecent(WindowsRecentItem item)
    {
        try
        {
            WindowActivator.AllowAnyForeground();
            _launcher.OpenRecentItem(item);
        }
        catch
        {
            // ignore
        }
    }

    private TabKind ResolveInitialTab()
    {
        if (_configManager.Config.RememberLastView
            && Enum.TryParse<TabKind>(_configManager.Config.LastViewTab, ignoreCase: true, out var saved)
            && _tabs.Any(t => t.Kind == saved))
        {
            return saved;
        }

        // 默认使用用户排序后的第一个标签
        return _tabs.Count > 0 ? _tabs[0].Kind : TabKind.Folders;
    }

    private string ResolveInitialGroup(TabKind? tab)
    {
        if (!tab.HasValue || !TabSupportsGroups(tab.Value))
            return EntryQueries.AllGroupsLabel;

        if (!_configManager.Config.RememberLastView)
            return EntryQueries.AllGroupsLabel;

        var saved = string.IsNullOrWhiteSpace(_configManager.Config.LastViewGroup)
            ? EntryQueries.AllGroupsLabel
            : _configManager.Config.LastViewGroup.Trim();
        if (string.Equals(saved, EntryQueries.AllGroupsLabel, StringComparison.OrdinalIgnoreCase))
            return EntryQueries.AllGroupsLabel;

        var names = EntryQueries.OrderedGroupNames(GetTypeEntriesForTab(tab.Value));
        return names.Any(n => string.Equals(n, saved, StringComparison.OrdinalIgnoreCase))
            ? saved
            : EntryQueries.AllGroupsLabel;
    }

    private void PersistLastView(TabKind kind, string group)
    {
        if (!_configManager.Config.RememberLastView)
            return;

        var normalizedGroup = string.IsNullOrWhiteSpace(group)
            ? EntryQueries.AllGroupsLabel
            : group.Trim();
        _configManager.SetLastView(kind.ToString(), normalizedGroup);
    }

    private static string GetTabLabel(TabKind kind)
        => kind switch
        {
            TabKind.Folders => "文件夹",
            TabKind.Files => "文件",
            TabKind.Urls => "网页",
            TabKind.Texts => "文本",
            TabKind.ClipboardHistory => "剪贴板",
            TabKind.RecentItems => "最近",
            _ => kind.ToString()
        };

    private static string Truncate(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var one = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (one.Length <= maxChars)
            return one;
        return one[..maxChars] + "…";
    }

    private static string FormatRelativeTime(DateTime time)
    {
        var span = DateTime.Now - time;
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} 分钟前";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时前";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天前";
        return time.ToString("MM-dd HH:mm");
    }

    #region Layered window interop

    [StructLayout(LayoutKind.Sequential)]
    private struct PointApi
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeApi
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref PointApi pptDst,
        ref SizeApi psize,
        IntPtr hdcSrc,
        ref PointApi pptSrc,
        int crKey,
        ref BlendFunction pblend,
        int dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo info, uint usage,
        out IntPtr pixels, IntPtr section, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);

    #endregion
}
