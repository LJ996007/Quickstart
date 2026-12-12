namespace Quickstart.UI;

using System.Globalization;
using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.Models;
using Quickstart.Utils;

public sealed class MainPopup : Form
{
    private enum TabKind { Folders, Files, Urls, Texts, ClipboardHistory, RecentItems }
    private static readonly TabKind[] DefaultTabOrder =
    [
        TabKind.Folders, TabKind.Files, TabKind.Urls, TabKind.Texts,
        TabKind.ClipboardHistory, TabKind.RecentItems
    ];
    private readonly record struct PathStatus(bool Exists, DateTime CheckedAtUtc);
    private readonly record struct EntryView(QuickEntry Entry, string Id, string Name, string Path, EntryType Type,
        string Group, int SortOrder, DateTime LastUsed, long Uses, string? Icon);
    private (TabKind Tab, string Group, string Query, bool Recent, bool Frequency)? _renderedView;
    private EntryView[] _renderedEntries = [];
    private DateTime _listRefreshedAt;

    private static EntryView CaptureEntry(QuickEntry e) =>
        new(e, e.Id, e.Name, e.Path, e.Type, e.Group, e.SortOrder, e.LastUsedAt, e.UseCount, e.CustomIconPath);

    private bool EntriesMatch()
    {
        var entries = _configManager.Config.Entries;
        if (_renderedEntries.Length != entries.Count) return false;
        for (var i = 0; i < entries.Count; i++)
            if (_renderedEntries[i] != CaptureEntry(entries[i])) return false;
        return true;
    }

    private (TabKind, string, string, bool, bool) CaptureView() => (_activeTab, _activeGroup, _searchBox.Text,
        _configManager.Config.SortByRecentUsage, _configManager.Config.SortFoldersByFrequency);

    private void RefreshListForOpening()
    {
        // Reuse native list rows only when every input is unchanged. Dynamic dates,
        // clipboard and recent history always take the normal path.
        if (_activeTab is TabKind.Folders or TabKind.Files or TabKind.Urls
            && _renderedView == CaptureView() && EntriesMatch())
        {
            if (_activeTab is TabKind.Folders or TabKind.Files && DateTime.UtcNow - _listRefreshedAt >= TimeSpan.FromSeconds(30))
            {
                _listRefreshedAt = DateTime.UtcNow;
                QueuePathValidation(_listView.Items.Cast<ListViewItem>().Select(item => (QuickEntry)item.Tag!));
            }
            _listView.SelectedItems.Clear();
            if (_listView.TopItem is { Index: > 0 }) _listView.TopItem = _listView.Items[0];
            return;
        }
        RefreshList();
    }

    private static readonly Size ExpandedPopupLogicalSize = new(380, 440);
    private const int CollapsedPopupHeightDeltaLogical = 28;
    private const string AllGroupsLabel = "全部";
    private const string EntryReorderDataFormat = "Quickstart.EntryReorder";

    private int _dragInsertIndex = -1;
    private bool _justFinishedDrag;

    private readonly ConfigManager _configManager;
    private readonly ProcessLauncher _launcher;
    private readonly ClipboardHistoryService? _clipboardHistory;
    private readonly TextBox _searchBox;
    private readonly ListView _listView;
    private readonly ImageList _imageList;
    private Image? _webEntryImage;
    private readonly FaviconService _faviconService = new();
    private readonly AsyncIconLoader _iconLoader = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _iconLoadsInFlight = new(StringComparer.OrdinalIgnoreCase);
    // 统一存放高分辨率原图，自绘时再用高质量插值缩放到统一尺寸，保证图标大小/清晰度一致
    private readonly Dictionary<string, Image> _iconImages = new(StringComparer.OrdinalIgnoreCase);
    // 按当前 DPI 预缩放后的图标。列表重绘时直接贴图，避免鼠标划过时反复做高质量插值。
    private readonly Dictionary<string, Bitmap> _renderedIconImages = new(StringComparer.OrdinalIgnoreCase);
    private int _iconRenderSize;
    private const int IconSourceSize = 48;
    private const int MaxTruncateCacheEntries = 2000;
    private static readonly Font BoldMenuFont = UiTheme.CreateFont(9f, FontStyle.Bold);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PathStatus> _pathExistsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _pathChecksInFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _pathCheckGate = new(4);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly System.Windows.Forms.Timer _debounceTimer;
    private readonly List<Label> _tabLabels = [];
    private readonly List<TabKind> _tabOrder = [];
    private readonly TableLayoutPanel _tabLayout;
    private readonly Panel _tabViewport;
    private int _tabContentWidth;
    private int _tabContentHeight;
    private bool _listColumnUpdatePending;
    private readonly FlowLayoutPanel _groupLayout;
    private readonly List<Label> _groupLabels = [];
    private readonly Label _toastLabel;
    private readonly System.Windows.Forms.Timer _toastTimer;
    private readonly TableLayoutPanel _outerLayout;
    private readonly Panel _searchPanel;
    private readonly Panel _searchCollapsedPanel;
    private readonly Panel _searchCollapsedIndicator;
    private readonly Panel _separatorPanel;
    private readonly TableLayoutPanel _toolbarLayout;
    private readonly Button _addButton;
    private readonly Button _settingsButton;
    private readonly Button _fileSearchButton;
    private readonly ToolTip _toolTip = new();
    private readonly Label _countLabel;
    private readonly Panel _listHost;
    private readonly Panel _tabSeparator;
    private readonly Panel _groupSeparator;
    private TabKind _activeTab = TabKind.Folders;
    private string _activeGroup = AllGroupsLabel;
    private bool _isSearchExpanded;
    private Label? _tabDragLabel;
    private Point _tabDragStart;
    private bool _tabDragging;
    private int _tabDropIndex = -1;
    private bool _suppressTabClick;
    private List<string>? _lastGroupSignature;
    private readonly Dictionary<(string Text, int Width), string> _truncateCache = new();
    // 嵌套计数：右键菜单 / 子对话框打开期间禁止失焦自动隐藏
    private int _autoHideSuspendCount;
    private bool SuppressAutoHide => _autoHideSuspendCount > 0;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Form? MiddleClickHost { get; set; }
    internal bool IsContextInteraction => SuppressAutoHide;
    private Size? _middleClickViewport;
    // 中键两栏：头部与动作面板顶栏同高（无分隔线），筛选框画成与「最近」chip 同款的胶囊；
    // 行高 = 动作行高 + 行距，视觉上对齐成一组。
    private const int MiddleClickHeaderLogicalHeight = 55;
    private const int MiddleClickPillLogicalHeight = 28;
    private const int MiddleClickPillLogicalInset = 12;
    private const int MiddleClickRowLogicalHeight = 40;
    private bool InMiddleClickLayout => _middleClickViewport != null;

    /// <summary>null 恢复独立面板；有值时按该尺寸精确铺满（可放大），筛选框常驻头部。</summary>
    internal void FitMiddleClickPanel(Size? viewport)
    {
        if (_middleClickViewport == viewport) return;
        var modeChanged = (_middleClickViewport == null) != (viewport == null);
        _middleClickViewport = viewport;
        if (!modeChanged)
        {
            EnsurePopupSizeForScreen(ResolveLayoutScreen());
            return;
        }
        if (viewport == null && _isSearchExpanded && string.IsNullOrWhiteSpace(_searchBox.Text))
            _isSearchExpanded = false;
        _listView.BackColor = viewport == null ? SystemColors.Window : UiTheme.Surface;
        _searchPanel.BackColor = viewport == null ? UiTheme.Card : UiTheme.Surface;
        _separatorPanel.Visible = viewport == null;
        ApplyScaledMetrics();
    }
    /// <summary>呼出前的目标窗口，用于「直接粘贴到光标处」。</summary>
    private IntPtr _deliveryTargetWindow;
    /// <summary>本次呼出的目标显示器；句柄未创建时用它估算布局，跨屏呼出时先搬屏再算尺寸。</summary>
    private Screen? _targetScreen;
    /// <summary>最近一次应用度量时窗口的 DPI；据此判断呼出时是否需要重算，避免每条手势都重排。</summary>
    private int _appliedMetricsDpi;

    public event Action? ShowSettings;
    public event Action? ShowFileSearch;
    public IntPtr SourceWindow => _deliveryTargetWindow;

    public MainPopup(ConfigManager configManager, ProcessLauncher launcher, ClipboardHistoryService? clipboardHistory = null)
    {
        _configManager = configManager;
        _launcher = launcher;
        _clipboardHistory = clipboardHistory;
        RestoreRememberedView();
        _tabOrder.AddRange(CreateTabOrder(_configManager.Config.MainPopupTabOrder));

        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = ExpandedPopupLogicalSize;
        BackColor = UiTheme.Surface;
        Font = UiTheme.CreateFont(9f);
        TopMost = true;
        FormStyler.ApplyRounded(this);
        FormStyler.DisablePopupTransitions(this);
        WindowsRecentItemsService.Changed += OnRecentItemsChanged;

        var border = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(1),
            BackColor = UiTheme.Border
        };

        var inner = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Surface
        };

        _outerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        _outerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _outerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _outerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
        _outerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _outerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _searchBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Font = UiTheme.CreateFont(10.5f),
            PlaceholderText = "搜索文件夹... (拼音首字母也可)",
            BorderStyle = BorderStyle.None,
            Margin = new Padding(0),
            BackColor = UiTheme.Card
        };

        _searchCollapsedIndicator = new Panel
        {
            BackColor = UiTheme.Divider,
            Cursor = Cursors.Hand
        };

        _searchCollapsedPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            BackColor = UiTheme.Card,
            Cursor = Cursors.Hand
        };
        _searchCollapsedPanel.Controls.Add(_searchCollapsedIndicator);

        _searchPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            Margin = new Padding(0)
        };
        _searchPanel.Controls.Add(_searchBox);
        _searchPanel.Controls.Add(_searchCollapsedPanel);

        _separatorPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Height = 1,
            BackColor = UiTheme.Border,
            Margin = new Padding(0)
        };

        _imageList = new ImageList
        {
            ImageSize = new Size(16, 16),
            ColorDepth = ColorDepth.Depth32Bit
        };

        _listView = new BufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.None,
            SmallImageList = _imageList,
            BorderStyle = BorderStyle.None,
            Font = UiTheme.CreateFont(9.5f),
            ForeColor = UiTheme.TextPrimary,
            ShowGroups = false,
            MultiSelect = false,
            Margin = new Padding(0)
        };
        _listView.Columns.Add("名称", 100);
        _listView.OwnerDraw = true;
        _listView.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        _listView.DrawItem += OnDrawListItem;
        _listView.DrawSubItem += OnDrawSubItem;

        _toastLabel = new Label
        {
            Text = "已复制",
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = UiTheme.CreateFont(9f),
            ForeColor = Color.White,
            BackColor = UiTheme.ToastFill,
            Visible = false
        };

        _toastTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _toastLabel.Visible = false;
        };

        _listHost = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            BackColor = Color.Transparent
        };
        _listHost.Controls.Add(_listView);
        _listHost.Controls.Add(_toastLabel);

        _tabLayout = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = _tabOrder.Count + 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = UiTheme.SurfaceAlt
        };
        _tabLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _tabViewport = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = new Padding(0),
            BackColor = UiTheme.SurfaceAlt
        };
        _tabViewport.Controls.Add(_tabLayout);
        _tabViewport.SizeChanged += (_, _) => UpdateTabScrollWidth();
        for (var i = 0; i < _tabOrder.Count; i++)
            _tabLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        _tabLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        for (var i = 0; i < _tabOrder.Count; i++)
        {
            var kind = _tabOrder[i];
            var label = new CategoryLabel
            {
                Text = GetTabText(kind),
                Tag = kind,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = UiTheme.CreateFont(9f),
                Dock = DockStyle.Fill,
                Cursor = Cursors.Hand,
                Margin = new Padding(0)
            };
            label.Click += (_, _) => OnTabLabelClick(kind);
            label.MouseDown += OnTabLabelMouseDown;
            label.MouseMove += OnTabLabelMouseMove;
            label.MouseUp += OnTabLabelMouseUp;

            var tooltip = kind switch
            {
                TabKind.ClipboardHistory => "剪贴板历史",
                TabKind.RecentItems => "最近使用的文件和文件夹",
                _ => kind.ToString()
            };
            _toolTip.SetToolTip(label, $"{tooltip}\n按住并上下拖动可调整顺序");
            _tabLabels.Add(label);
            _tabLayout.Controls.Add(label, 0, i);
        }

        _tabSeparator = new Panel
        {
            Dock = DockStyle.Fill,
            Width = 1,
            BackColor = UiTheme.Border,
            Margin = new Padding(0)
        };

        _groupSeparator = new Panel
        {
            Dock = DockStyle.Fill,
            Width = 1,
            BackColor = UiTheme.Border,
            Margin = new Padding(0)
        };

        _groupLayout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = UiTheme.SurfaceAlt
        };
        _groupLayout.Resize += (_, _) => UpdateGroupLabelMetrics();

        var contentLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        contentLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        contentLayout.Controls.Add(_tabViewport, 0, 0);
        contentLayout.Controls.Add(_tabSeparator, 1, 0);
        contentLayout.Controls.Add(_listHost, 2, 0);
        contentLayout.Controls.Add(_groupSeparator, 3, 0);
        contentLayout.Controls.Add(_groupLayout, 4, 0);

        _addButton = CreateToolbarIconButton("\uE710", "添加");
        _addButton.Click += (_, _) => AddNewEntry();

        _settingsButton = CreateToolbarIconButton("\uE713", "设置");
        _settingsButton.Margin = new Padding(4, 0, 0, 0);
        _settingsButton.Click += (_, _) => ShowSettings?.Invoke();

        _countLabel = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = UiTheme.CreateFont(8.5f),
            ForeColor = UiTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true,
            Margin = new Padding(8, 0, 0, 0)
        };

        var buttonFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0)
        };
        buttonFlow.Controls.Add(_addButton);
        buttonFlow.Controls.Add(_settingsButton);
        _fileSearchButton = CreateToolbarIconButton("\uE721", "本地文件搜索（Ctrl+F）");
        _fileSearchButton.Margin = new Padding(4, 0, 0, 0);
        _fileSearchButton.Click += (_, _) => ShowFileSearch?.Invoke();
        buttonFlow.Controls.Add(_fileSearchButton);

        _toolbarLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoSize = true,
            Margin = new Padding(0),
            Padding = new Padding(8, 0, 8, 0),
            BackColor = UiTheme.SurfaceAlt
        };
        _toolbarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _toolbarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _toolbarLayout.Controls.Add(buttonFlow, 0, 0);
        _toolbarLayout.Controls.Add(_countLabel, 1, 0);

        _outerLayout.Controls.Add(_searchPanel, 0, 0);
        _outerLayout.Controls.Add(_separatorPanel, 0, 1);
        _outerLayout.Controls.Add(contentLayout, 0, 2);
        _outerLayout.Controls.Add(_toolbarLayout, 0, 3);

        inner.Controls.Add(_outerLayout);
        border.Controls.Add(inner);
        Controls.Add(border);

        _isSearchExpanded = false;
        ApplyTabStyles();
        ApplyScaledMetrics();

        _listView.MouseUp += OnListMouseUp;

        // 左键单击打开/复制；右键弹出条目菜单（见 OnListMouseUp）

        if (_clipboardHistory != null)
            _clipboardHistory.Changed += OnClipboardHistoryChanged;

        _listView.ItemDrag += OnListItemDrag;

        _listView.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _listView.SelectedItems.Count > 0)
            {
                OpenSelectedEntry();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Delete && _listView.SelectedItems.Count > 0)
            {
                if (_activeTab == TabKind.ClipboardHistory)
                {
                    var hist = GetSelectedHistoryItem();
                    if (hist != null)
                    {
                        _clipboardHistory?.Remove(hist.Id);
                        RefreshList();
                    }
                }
                else
                {
                    DeleteSelectedEntry();
                }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                Hide();
                e.Handled = true;
            }
        };

        // 拼音有记忆化、分组签名未变时不重建 UI，120ms 比 200ms 更跟手
        _debounceTimer = new System.Windows.Forms.Timer { Interval = 120 };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            RefreshList();
        };

        _searchBox.TextChanged += (_, _) =>
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
        };

        void ExpandSearch()
        {
            SetSearchExpanded(true, focusSearch: true);
        }

        _searchCollapsedPanel.Click += (_, _) => ExpandSearch();
        _searchCollapsedIndicator.Click += (_, _) => ExpandSearch();
        _searchPanel.Paint += (_, e) =>
        {
            if (InMiddleClickLayout && _isSearchExpanded)
                DrawMiddleClickPill(e.Graphics, GetMiddleClickPillBounds(_searchPanel.ClientSize.Width));
        };
        _searchPanel.Resize += (_, _) => _searchPanel.Invalidate();
        _searchPanel.Click += (_, _) =>
        {
            if (_isSearchExpanded)
                _searchBox.Focus();
        };
        _searchBox.Leave += (_, _) =>
        {
            BeginInvoke(() => CollapseSearchIfIdle());
        };

        _searchBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down && _listView.Items.Count > 0)
            {
                _listView.Focus();
                _listView.Items[0].Selected = true;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                Hide();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter && _listView.Items.Count > 0)
            {
                _listView.Items[0].Selected = true;
                OpenSelectedEntry();
                e.Handled = true;
            }
        };

        AllowDrop = true;
        _listView.AllowDrop = true;
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        _listView.DragEnter += OnDragEnter;
        _listView.DragOver += OnDragOver;
        _listView.DragDrop += OnDragDrop;
        _listView.DragLeave += OnDragLeave;

        Resize += (_, _) =>
        {
            UpdateListColumnWidth();
            UpdateGroupLabelMetrics();
            CenterToast();
            UpdateSearchIndicatorBounds();
        };
        _listView.Resize += (_, _) => QueueListColumnWidthUpdate();
        _searchCollapsedPanel.Resize += (_, _) => UpdateSearchIndicatorBounds();


        Deactivate += (_, _) =>
        {
            // 右键菜单 / 编辑对话框期间不自动隐藏，方便连续操作
            if (Visible && !SuppressAutoHide && MiddleClickHost == null) Hide();
        };
    }

    private Button CreateToolbarIconButton(string glyph, string tooltip)
    {
        var button = new Button
        {
            Text = glyph,
            AccessibleName = tooltip,
            Font = new Font("Segoe MDL2 Assets", 10f),
            TextAlign = ContentAlignment.MiddleCenter,
            FlatStyle = FlatStyle.Flat,
            BackColor = UiTheme.Surface,
            ForeColor = UiTheme.TextSecondary,
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand,
            Margin = new Padding(0),
            TabStop = false
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = UiTheme.ButtonHoverFill;
        button.FlatAppearance.MouseDownBackColor = UiTheme.ButtonPressedFill;
        _toolTip.SetToolTip(button, tooltip);
        return button;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        UiScaleHelper.InvalidateDeviceDpiCache();
        // Form raises DpiChanged before scaling its children. Reapply physical
        // metrics afterwards, otherwise WinForms scales them a second time.
        base.OnDpiChanged(e);
        ApplyScaledMetrics();
    }

    private void ApplyScaledMetrics()
    {
        // 字体/DPI 变化会使按 (文本,宽度) 缓存的截断结果失效
        _truncateCache.Clear();
        _appliedMetricsDpi = UiScaleHelper.GetDpi(this);

        var separatorWidth = Math.Max(1, UiScaleHelper.Scale(this, 1));
        _separatorPanel.Height = separatorWidth;
        _separatorPanel.MinimumSize = new Size(0, separatorWidth);
        _tabSeparator.Width = separatorWidth;
        _groupSeparator.Width = separatorWidth;

        var expandedPadding = UiScaleHelper.ScalePadding(this, new Padding(6, 2, 6, 2));
        var collapsedPadding = UiScaleHelper.ScalePadding(this, new Padding(0));
        var expandedSearchHeight = Math.Max(UiScaleHelper.Scale(this, 24), _searchBox.PreferredHeight);
        var collapsedSearchHeight = Math.Max(UiScaleHelper.Scale(this, 8), UiScaleHelper.Scale(this, 6));
        if (InMiddleClickLayout)
        {
            // 文字在胶囊内垂直居中；胶囊本身由 _searchPanel.Paint 绘制
            expandedSearchHeight = _searchBox.PreferredHeight;
            var headerHeight = UiScaleHelper.Scale(this, MiddleClickHeaderLogicalHeight);
            var pill = GetMiddleClickPillBounds(0);
            var top = pill.Top + (pill.Height - expandedSearchHeight) / 2;
            var sidePadding = UiScaleHelper.Scale(this, MiddleClickPillLogicalInset * 2);
            expandedPadding = new Padding(sidePadding, top, sidePadding, headerHeight - expandedSearchHeight - top);
        }
        var expandedRowHeight = expandedSearchHeight + expandedPadding.Vertical;
        var collapsedRowHeight = collapsedSearchHeight + collapsedPadding.Vertical;

        _searchBox.MinimumSize = new Size(0, expandedSearchHeight);
        _searchCollapsedPanel.MinimumSize = new Size(0, collapsedSearchHeight);
        _searchCollapsedIndicator.Size = new Size(UiScaleHelper.Scale(this, 36), Math.Max(2, UiScaleHelper.Scale(this, 3)));

        _searchPanel.Padding = _isSearchExpanded ? expandedPadding : collapsedPadding;
        var activeRowHeight = _isSearchExpanded ? expandedRowHeight : collapsedRowHeight;
        _searchPanel.MinimumSize = new Size(0, activeRowHeight);
        _searchPanel.MaximumSize = new Size(0, activeRowHeight);
        _searchPanel.Height = activeRowHeight;
        _outerLayout.RowStyles[0].SizeType = SizeType.Absolute;
        _outerLayout.RowStyles[0].Height = activeRowHeight;
        _outerLayout.RowStyles[1].SizeType = SizeType.Absolute;
        _outerLayout.RowStyles[1].Height = InMiddleClickLayout ? 0 : separatorWidth;
        UpdateSearchIndicatorBounds();
        UpdateSearchPresentation();

        var toolbarHorizontalPadding = UiScaleHelper.Scale(this, 6);
        var toolbarVerticalPadding = UiScaleHelper.Scale(this, 4);
        _toolbarLayout.Padding = new Padding(
            toolbarHorizontalPadding,
            toolbarVerticalPadding,
            toolbarHorizontalPadding,
            toolbarVerticalPadding);
        var toolbarButtonSize = UiScaleHelper.Scale(this, 28);
        _addButton.Size = new Size(toolbarButtonSize, toolbarButtonSize);
        _settingsButton.Size = new Size(toolbarButtonSize, toolbarButtonSize);
        _fileSearchButton.Size = new Size(toolbarButtonSize, toolbarButtonSize);
        _countLabel.MinimumSize = new Size(UiScaleHelper.Scale(this, 64), Math.Max(_addButton.Height, _settingsButton.Height));
        _countLabel.Margin = new Padding(UiScaleHelper.Scale(this, 8), 0, 0, 0);
        _countLabel.Padding = new Padding(0);
        _toolbarLayout.MinimumSize = new Size(0, Math.Max(_addButton.Height, _settingsButton.Height));

        // 宽度保持原逻辑：按竖排多行文本测量（单字宽），不改为整词横向宽度
        // 高度按行数测算，紧凑但不挤
        var tabWidth = 0;
        var lineHeight = TextRenderer.MeasureText("国", _tabLabels.Count > 0 ? _tabLabels[0].Font : Font).Height;
        var tabPadY = UiScaleHelper.Scale(this, 10);
        var tabMinH = UiScaleHelper.Scale(this, 40);
        var totalTabHeight = 0;

        // 保证 RowStyles 数量与标签一致（顺序重载后可能刚重建）
        while (_tabLayout.RowStyles.Count < _tabLabels.Count + 1)
            _tabLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, tabMinH));
        while (_tabLayout.RowStyles.Count > _tabLabels.Count + 1)
            _tabLayout.RowStyles.RemoveAt(_tabLayout.RowStyles.Count - 2);

        for (var i = 0; i < _tabLabels.Count; i++)
        {
            var label = _tabLabels[i];
            var lines = Math.Max(1, label.Text.Split('\n').Length);
            // 与改动前一致：MeasureText 含 \n 时宽度约为单字宽
            var measured = TextRenderer.MeasureText(label.Text, label.Font);
            tabWidth = Math.Max(tabWidth, measured.Width + UiScaleHelper.Scale(this, 10));

            var tabHeight = Math.Max(tabMinH, lines * lineHeight + tabPadY);
            _tabLayout.RowStyles[i].SizeType = SizeType.Absolute;
            _tabLayout.RowStyles[i].Height = tabHeight;
            totalTabHeight += tabHeight;
        }

        if (_tabLayout.RowStyles.Count > _tabLabels.Count)
        {
            _tabLayout.RowStyles[_tabLabels.Count].SizeType = SizeType.Percent;
            _tabLayout.RowStyles[_tabLabels.Count].Height = 100;
        }

        _tabContentWidth = tabWidth;
        _tabContentHeight = totalTabHeight;
        UpdateTabScrollWidth();

        _groupLayout.Padding = UiScaleHelper.ScalePadding(this, new Padding(0));
        _groupLayout.MinimumSize = new Size(GetGroupColumnWidth(), 0);
        _groupLayout.Width = GetGroupColumnWidth();

        var toastSize = UiScaleHelper.GetButtonSize(this, _toastLabel.Text, _toastLabel.Font, 80, 28, horizontalLogicalPadding: 10, verticalLogicalPadding: 3);
        _toastLabel.Size = toastSize;

        UpdateImageList();
        UpdateListColumnWidth();
        UpdateGroupLabelMetrics();
        CenterToast();
        ApplyTabStyles();
        ApplyGroupStyles();

        // 无论是否可见都按目标显示器重算尺寸：窗口隐藏期间的分辨率 / 缩放变化
        // 必须在这次就落到尺寸上，否则会带着旧口径的尺寸被显示出来。
        var screen = ResolveLayoutScreen();
        EnsurePopupSizeForScreen(screen);
        ClampToWorkingArea(screen.WorkingArea);
    }

    private void UpdateTabScrollWidth()
    {
        if (_tabContentWidth <= 0) return;
        var scrollbar = _tabContentHeight > _tabViewport.ClientSize.Height
            ? Math.Max(SystemInformation.VerticalScrollBarWidth, _tabViewport.Width - _tabViewport.ClientSize.Width)
            : 0;
        var width = _tabContentWidth + scrollbar;
        _tabLayout.Size = new Size(_tabContentWidth, _tabContentHeight);
        if (_tabViewport.MinimumSize.Width != width)
            _tabViewport.MinimumSize = new Size(width, 0);
        if (_tabViewport.Width != width)
            _tabViewport.Width = width;
    }

    /// <summary>
    /// 布局参考显示器：句柄已创建时按窗口所在显示器（含负坐标的多屏布局），
    /// 否则用最近一次呼出的目标屏，保证隐藏期间也能按正确分辨率/DPI 重算尺寸。
    /// </summary>
    private Screen ResolveLayoutScreen()
    {
        var current = UiScaleHelper.GetScreenOf(this);
        if (current != null)
            return current;

        return _targetScreen
            ?? Screen.PrimaryScreen
            ?? Screen.FromPoint(Cursor.Position);
    }

    /// <summary>
    /// 分辨率变化 / 显示器热插拔 / DPI 变化后的实时适配（由显示环境监听触发，已回到 UI 线程）。
    /// 重算随 DPI 变化的度量与图标尺寸，按新工作区重设窗体尺寸并夹回可见区域，
    /// 保证不用重启程序界面也能立即恢复正常。
    /// </summary>
    public void HandleDisplayEnvironmentChanged()
    {
        if (IsDisposed || !IsHandleCreated)
            return;

        _truncateCache.Clear();
        ApplyScaledMetrics();
        UpdateSearchIndicatorBounds();
        PerformLayout();

        if (!Visible)
            return;

        RefreshList();
        Invalidate(true);
    }

    private void UpdateSearchPresentation()
    {
        _searchBox.Visible = _isSearchExpanded;
        _searchCollapsedPanel.Visible = !_isSearchExpanded;
        _searchCollapsedIndicator.Visible = !_isSearchExpanded;
        _outerLayout.PerformLayout();
        _searchPanel.PerformLayout();
        PerformLayout();
    }

    private void UpdateSearchIndicatorBounds()
    {
        if (_searchCollapsedPanel.Width <= 0 || _searchCollapsedPanel.Height <= 0)
            return;

        _searchCollapsedIndicator.Location = new Point(
            Math.Max(0, (_searchCollapsedPanel.Width - _searchCollapsedIndicator.Width) / 2),
            Math.Max(0, (_searchCollapsedPanel.Height - _searchCollapsedIndicator.Height) / 2));
    }

    private void SetSearchExpanded(bool expanded, bool focusSearch = false)
    {
        if (_isSearchExpanded == expanded)
        {
            if (expanded && focusSearch)
                _searchBox.Focus();
            return;
        }

        _isSearchExpanded = expanded;
        ApplyScaledMetrics();

        var screen = ResolveLayoutScreen();
        EnsurePopupSizeForScreen(screen);
        ClampToWorkingArea(screen.WorkingArea);

        if (expanded)
        {
            if (focusSearch)
                _searchBox.Focus();
        }
        else if (Visible && _listView.Items.Count > 0)
        {
            _listView.Focus();
        }
    }

    private void CollapseSearchIfIdle()
    {
        if (!_isSearchExpanded || MiddleClickHost != null)
            return;

        if (!string.IsNullOrWhiteSpace(_searchBox.Text))
            return;

        if (_searchBox.Focused || _searchPanel.ContainsFocus)
            return;

        SetSearchExpanded(false);
    }

    private void UpdateImageList(bool refresh = true)
    {
        var iconSize = UiScaleHelper.GetIconSize(this, 20);
        _iconRenderSize = iconSize;
        var rowSize = new Size(iconSize, _activeTab == TabKind.ClipboardHistory ? UiScaleHelper.Scale(this, 52)
            : InMiddleClickLayout ? UiScaleHelper.Scale(this, MiddleClickRowLogicalHeight) : iconSize);
        if (_imageList.ImageSize == rowSize)
            return;

        // ImageList 仅用于撑起行高；实际绘制用 _iconImages 的高分原图
        _imageList.ImageSize = rowSize;
        _imageList.Images.Clear();
        DisposeRenderedIcons();
        // 通用网页占位图按固定高分辨率生成一次，缩放交给自绘
        _webEntryImage ??= LoadWebEntryImage(IconSourceSize);

        // 原图与 DPI 无关，保留缓存；仅重建 ImageList 的行高占位图和目标尺寸绘制缓存。
        foreach (var pair in _iconImages)
            _imageList.Images.Add(pair.Key, pair.Value);

        if (refresh && IsHandleCreated)
            RefreshList();
    }

    private void UpdateListColumnWidth()
    {
        if (_listView.Columns.Count == 0)
            return;

        var width = Math.Max(1, _listView.ClientSize.Width - UiScaleHelper.Scale(this, 6));
        if (_listView.Columns[0].Width != width)
            _listView.Columns[0].Width = width;
    }

    private void QueueListColumnWidthUpdate()
    {
        // Native scrollbars can change the client width after Resize is raised.
        // Wait for that layout to finish before fitting the single column.
        if (_listColumnUpdatePending || !IsHandleCreated || IsDisposed) return;
        _listColumnUpdatePending = true;
        BeginInvoke(() =>
        {
            _listColumnUpdatePending = false;
            if (!IsDisposed) UpdateListColumnWidth();
        });
    }

    private void CenterToast()
    {
        if (_listHost.Width <= 0 || _listHost.Height <= 0)
            return;

        _toastLabel.Location = new Point(
            Math.Max(0, (_listHost.Width - _toastLabel.Width) / 2),
            Math.Max(0, (_listHost.Height - _toastLabel.Height) / 2));
        _toastLabel.BringToFront();
    }

    private int GetGroupColumnWidth()
    {
        var minWidth = UiScaleHelper.Scale(this, 32);
        var maxWidth = UiScaleHelper.Scale(this, 48);
        var horizontalPadding = UiScaleHelper.Scale(this, 10);
        var font = _tabLabels[0].Font;
        var maxMeasuredWidth = TextRenderer.MeasureText(GetVerticalLabelText(AllGroupsLabel), font).Width + horizontalPadding;

        foreach (var group in GetOrderedGroupNames(GetEntriesForActiveTab()))
        {
            maxMeasuredWidth = Math.Max(
                maxMeasuredWidth,
                TextRenderer.MeasureText(GetVerticalLabelText(group), font).Width + horizontalPadding);
        }

        return Math.Max(minWidth, Math.Min(maxWidth, maxMeasuredWidth));
    }

    private void UpdateGroupLabelMetrics()
    {
        if (_groupLabels.Count == 0)
            return;

        var labelWidth = Math.Max(UiScaleHelper.Scale(this, 32), _groupLayout.ClientSize.Width - UiScaleHelper.Scale(this, 1));
        var font = _tabLabels[0].Font;
        var verticalPadding = UiScaleHelper.Scale(this, 8);
        var minLabelHeight = UiScaleHelper.Scale(this, 40);

        foreach (var label in _groupLabels)
        {
            label.Font = font;
            var displayText = label.Text;
            var lineCount = Math.Max(1, displayText.Count(c => c == '\n') + 1);
            var singleLineHeight = TextRenderer.MeasureText("中", font).Height;
            var labelHeight = Math.Max(minLabelHeight, lineCount * singleLineHeight + verticalPadding);
            label.Size = new Size(labelWidth, labelHeight);
            label.Margin = new Padding(0);
            label.AutoEllipsis = true;
        }
    }

    private static string GetTabText(TabKind kind)
        => kind switch
        {
            TabKind.Folders => "文\n件\n夹",
            TabKind.Files => "文\n件",
            TabKind.Urls => "网\n页",
            TabKind.Texts => "文\n本",
            TabKind.ClipboardHistory => "剪\n贴\n板",
            TabKind.RecentItems => "最\n近",
            _ => kind.ToString()
        };

    private static IEnumerable<TabKind> CreateTabOrder(IEnumerable<string>? savedOrder)
    {
        var included = new HashSet<TabKind>();
        foreach (var savedTab in savedOrder ?? [])
        {
            if (Enum.TryParse<TabKind>(savedTab, ignoreCase: true, out var kind)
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

    private void OnTabLabelClick(TabKind kind)
    {
        if (_suppressTabClick)
            return;

        if (CanSwitchTab(kind))
            SwitchTab(kind);
    }

    private void OnTabLabelMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || sender is not Label label)
            return;

        _tabDragLabel = label;
        _tabDragStart = Cursor.Position;
        _tabDragging = false;
        _tabDropIndex = -1;
    }

    private void OnTabLabelMouseMove(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _tabDragLabel == null)
            return;

        if (!_tabDragging)
        {
            var dragSize = SystemInformation.DragSize;
            var dragBounds = new Rectangle(
                _tabDragStart.X - dragSize.Width / 2,
                _tabDragStart.Y - dragSize.Height / 2,
                dragSize.Width,
                dragSize.Height);
            if (dragBounds.Contains(Cursor.Position))
                return;

            _tabDragging = true;
            _tabDragLabel.Cursor = Cursors.SizeNS;
        }

        var tabPoint = _tabLayout.PointToClient(Cursor.Position);
        var targetIndex = _tabLabels.FindIndex(label => label.Bounds.Contains(tabPoint));
        if (targetIndex < 0)
        {
            if (tabPoint.Y < 0)
                targetIndex = 0;
            else if (tabPoint.Y >= _tabLayout.ClientSize.Height)
                targetIndex = _tabLabels.Count - 1;
            else
                return;
        }

        if (_tabDropIndex == targetIndex)
            return;

        _tabDropIndex = targetIndex;
        ApplyTabStyles();
        if (_tabLabels[targetIndex].Tag is TabKind targetKind && targetKind != _activeTab)
            _tabLabels[targetIndex].BackColor = UiTheme.DropTargetFill;
    }

    private void OnTabLabelMouseUp(object? sender, MouseEventArgs e)
    {
        if (_tabDragging)
        {
            _suppressTabClick = true;
            BeginInvoke(() => _suppressTabClick = false);
        }

        var sourceIndex = _tabDragLabel == null ? -1 : _tabLabels.IndexOf(_tabDragLabel);
        if (_tabDragging
            && sourceIndex >= 0
            && _tabDropIndex >= 0
            && _tabDropIndex < _tabLabels.Count
            && sourceIndex != _tabDropIndex)
        {
            MoveTabLabel(sourceIndex, _tabDropIndex);
            _configManager.SetMainPopupTabOrder(_tabOrder.Select(kind => kind.ToString()));
            ShowToast("标签顺序已保存");
        }

        ResetTabDragState();
    }

    private void MoveTabLabel(int sourceIndex, int targetIndex)
    {
        var label = _tabLabels[sourceIndex];
        var kind = _tabOrder[sourceIndex];
        _tabLabels.RemoveAt(sourceIndex);
        _tabLabels.Insert(targetIndex, label);
        _tabOrder.RemoveAt(sourceIndex);
        _tabOrder.Insert(targetIndex, kind);

        _tabLayout.SuspendLayout();
        try
        {
            foreach (var tabLabel in _tabLabels)
                _tabLayout.Controls.Remove(tabLabel);
            for (var index = 0; index < _tabLabels.Count; index++)
                _tabLayout.Controls.Add(_tabLabels[index], 0, index);
        }
        finally
        {
            _tabLayout.ResumeLayout(performLayout: true);
        }

        ApplyTabStyles();
    }

    /// <summary>设置保存后重载标签顺序（与圆环轮共用 MainPopupTabOrder）。</summary>
    public void ReloadTabOrderFromConfig()
    {
        var newOrder = CreateTabOrder(_configManager.Config.MainPopupTabOrder).ToList();
        if (newOrder.Count == 0)
            return;

        if (_tabOrder.Count == newOrder.Count
            && _tabOrder.Zip(newOrder, (a, b) => a == b).All(eq => eq))
        {
            ApplyTabStyles();
            return;
        }

        // 按新顺序重排已有 Label，避免销毁重建事件
        var byKind = _tabLabels
            .Where(l => l.Tag is TabKind)
            .ToDictionary(l => (TabKind)l.Tag!, l => l);

        _tabOrder.Clear();
        _tabOrder.AddRange(newOrder);
        _tabLabels.Clear();
        foreach (var kind in _tabOrder)
        {
            if (byKind.TryGetValue(kind, out var label))
                _tabLabels.Add(label);
        }

        // 若有缺失标签则补建
        if (_tabLabels.Count != _tabOrder.Count)
        {
            _tabLabels.Clear();
            foreach (var kind in _tabOrder)
            {
                if (byKind.TryGetValue(kind, out var existing))
                {
                    _tabLabels.Add(existing);
                    continue;
                }

                var label = new CategoryLabel
                {
                    Text = GetTabText(kind),
                    Tag = kind,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = UiTheme.CreateFont(9f),
                    Dock = DockStyle.Fill,
                    Cursor = Cursors.Hand,
                    Margin = new Padding(0)
                };
                var captured = kind;
                label.Click += (_, _) => OnTabLabelClick(captured);
                label.MouseDown += OnTabLabelMouseDown;
                label.MouseMove += OnTabLabelMouseMove;
                label.MouseUp += OnTabLabelMouseUp;
                var tooltip = kind switch
                {
                    TabKind.ClipboardHistory => "剪贴板历史",
                    TabKind.RecentItems => "最近使用的文件和文件夹",
                    _ => kind.ToString()
                };
                _toolTip.SetToolTip(label, $"{tooltip}\n按住并上下拖动可调整顺序");
                _tabLabels.Add(label);
            }
        }

        _tabLayout.SuspendLayout();
        try
        {
            _tabLayout.Controls.Clear();
            _tabLayout.RowCount = _tabOrder.Count + 1;
            _tabLayout.RowStyles.Clear();
            // 占位行高，真正尺寸由 ApplyScaledMetrics 按文字重算
            var placeholderH = UiScaleHelper.Scale(this, 44);
            for (var i = 0; i < _tabOrder.Count; i++)
                _tabLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, placeholderH));
            _tabLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (var i = 0; i < _tabLabels.Count; i++)
                _tabLayout.Controls.Add(_tabLabels[i], 0, i);
        }
        finally
        {
            _tabLayout.ResumeLayout(performLayout: true);
        }

        if (!_tabOrder.Contains(_activeTab) && _tabOrder.Count > 0)
            _activeTab = _tabOrder[0];

        ApplyScaledMetrics();
        UpdateSearchPlaceholder();
        RefreshList();
    }

    private void ResetTabDragState()
    {
        if (_tabDragLabel != null)
            _tabDragLabel.Cursor = Cursors.Hand;
        _tabDragLabel = null;
        _tabDragging = false;
        _tabDropIndex = -1;
        ApplyTabStyles();
    }

    private bool CanSwitchTab(TabKind kind)
        => kind != TabKind.ClipboardHistory
            || _configManager.Config.ClipboardHistory?.Enabled != false
            || _activeTab == TabKind.ClipboardHistory;

    private void SwitchTab(TabKind kind)
    {
        if (_activeTab == kind) return;
        _activeTab = kind;
        _activeGroup = AllGroupsLabel;
        PersistCurrentView();
        ApplyTabStyles();
        UpdateSearchPlaceholder();
        RefreshList();
    }

    private void ApplyTabStyles()
    {
        var historyEnabled = _configManager.Config.ClipboardHistory?.Enabled != false;
        foreach (var label in _tabLabels)
        {
            var kind = label.Tag is TabKind taggedKind ? taggedKind : TabKind.Folders;
            var active = kind == _activeTab;
            var available = kind != TabKind.ClipboardHistory || historyEnabled || active;
            ApplyCategoryStyle(label, active);
            if (!active && !available)
                label.ForeColor = UiTheme.TextDisabled;
        }
    }

    /// <summary>当前分类与圆环轮一致：浅蓝底、主色文字、外侧主色指示条。</summary>
    private static void ApplyCategoryStyle(Label label, bool active)
    {
        label.BackColor = active ? UiTheme.SelectionFill : UiTheme.SurfaceAlt;
        label.ForeColor = active ? UiTheme.AccentText : UiTheme.TextSecondary;
        if (label is CategoryLabel category)
            category.Active = active;
    }

    private void ApplyGroupStyles()
    {
        foreach (var label in _groupLabels)
        {
            var group = label.Tag as string ?? AllGroupsLabel;
            var active = string.Equals(group, _activeGroup, StringComparison.OrdinalIgnoreCase);
            ApplyCategoryStyle(label, active);
        }
    }

    private void UpdateSearchPlaceholder()
    {
        _searchBox.PlaceholderText = _activeTab switch
        {
            TabKind.Folders => "搜索文件夹... (拼音首字母也可)",
            TabKind.Files => "搜索要打开的文件... (拼音首字母也可)",
            TabKind.Urls => "搜索网页...",
            TabKind.Texts => "搜索文本...",
            TabKind.ClipboardHistory => "搜索剪贴板历史...",
            TabKind.RecentItems => "搜索最近使用的文件和文件夹...",
            _ => "搜索..."
        };

        // 系统数据 Tab 不支持新增收藏
        var canAdd = _activeTab is not (TabKind.ClipboardHistory or TabKind.RecentItems);
        _addButton.Enabled = canAdd;
        _addButton.Visible = canAdd;
    }

    private void SuspendAutoHide() => _autoHideSuspendCount++;

    private void ResumeAutoHide()
    {
        if (_autoHideSuspendCount > 0)
            _autoHideSuspendCount--;
    }

    private void OnListMouseUp(object? sender, MouseEventArgs e)
    {
        var hit = FindListItemAtClientPoint(new Point(e.X, e.Y));
        if (hit == null)
            return;

        // 右键：选中光标下的项再弹菜单（不要依赖 FocusedItem，避免点偏/焦点漂移）
        if (e.Button == MouseButtons.Right)
        {
            hit.Selected = true;
            hit.Focused = true;
            ShowItemContextMenu(e.Location);
            return;
        }

        // 左键单击：直接打开/复制（拖拽排序走 ItemDrag，不会走到这里）
        if (e.Button != MouseButtons.Left)
            return;

        // 刚结束拖拽排序，抑制本次 MouseUp 的打开动作
        if (_justFinishedDrag)
        {
            _justFinishedDrag = false;
            return;
        }

        hit.Selected = true;
        OpenSelectedEntry();
    }

    /// <summary>
    /// Details 模式下 GetItemAt 常只命中图标/文字区域，行内空白点不中；
    /// 点击需要按「整行」命中，与 FullRowSelect 视觉一致。
    /// </summary>
    private ListViewItem? FindListItemAtClientPoint(Point clientPt)
    {
        if (!_listView.ClientRectangle.Contains(clientPt))
            return null;

        // 先走系统 HitTest / GetItemAt
        var hit = _listView.HitTest(clientPt);
        if (hit.Item != null)
            return hit.Item;

        var byAt = _listView.GetItemAt(clientPt.X, clientPt.Y);
        if (byAt != null)
            return byAt;

        // 回退：按行 Bounds 的整行矩形命中（X 扩到列表客户区宽度）
        foreach (ListViewItem item in _listView.Items)
        {
            var bounds = item.Bounds;
            if (bounds.Height <= 0)
                continue;

            var fullRow = new Rectangle(
                _listView.ClientRectangle.Left,
                bounds.Top,
                _listView.ClientSize.Width,
                bounds.Height);
            if (fullRow.Contains(clientPt))
                return item;
        }

        return null;
    }

    /// <summary>
    /// 列表项右键菜单。必须延迟 Dispose：若菜单项 Click 里再开模态对话框，
    /// 会泵消息触发 Closed，过早 Dispose 会抛 ObjectDisposedException(ContextMenuStrip)。
    /// 菜单打开期间同样要抑制失焦隐藏，否则 Deactivate 会先 Hide 主窗体导致打开/编辑失效。
    /// </summary>
    private void ShowItemContextMenu(Point location)
    {
        var menu = BuildItemContextMenu();
        if (menu.Items.Count == 0)
        {
            menu.Dispose();
            return;
        }

        SuspendAutoHide();
        menu.Closed += (_, _) =>
        {
            // 等当前 Click / 即将弹出的模态框消息队列走完再释放
            BeginInvoke(() =>
            {
                try
                {
                    if (!menu.IsDisposed)
                        menu.Dispose();
                }
                catch
                {
                    // ignore dispose races
                }

                ResumeAutoHide();
            });
        };

        menu.Show(_listView, location);
    }

    // 打开子对话框时保持主弹窗可见（抑制失焦自动隐藏），关闭后重新激活，便于连续编辑
    private DialogResult ShowChildDialog(Form dialog)
    {
        SuspendAutoHide();
        try
        {
            return DialogPresenter.ShowModal(dialog, this);
        }
        finally
        {
            ResumeAutoHide();
            ReactivateAfterChildDialog();
        }
    }

    private void ReactivateAfterChildDialog()
    {
        if (!Visible)
            return;

        Activate();
        if (_listView.Items.Count > 0)
            _listView.Focus();
    }

    // 按条目类型汇总各自已有的分组名，供编辑对话框下拉选择
    private Dictionary<EntryType, List<string>> BuildGroupSuggestions()
    {
        var result = new Dictionary<EntryType, List<string>>();
        foreach (var type in new[] { EntryType.Folder, EntryType.File, EntryType.Url, EntryType.Text })
        {
            var entries = _configManager.Config.Entries.Where(e => e.Type == type);
            result[type] = GetOrderedGroupNames(entries).ToList();
        }

        return result;
    }

    private ContextMenuStrip BuildItemContextMenu()
    {
        var menu = new ContextMenuStrip();

        if (_activeTab == TabKind.ClipboardHistory)
        {
            var hist = GetSelectedHistoryItem();
            if (hist == null)
                return menu;

            var copy = new ToolStripMenuItem(hist.Kind == ClipboardHistoryKind.Text ? "复制为纯文本" : "复制") { Font = BoldMenuFont };
            copy.Click += async (_, _) =>
            {
                var selected = GetSelectedHistoryItem();
                if (selected == null)
                    return;
                await DeliverHistoryItemAsync(selected, paste: false, IntPtr.Zero);
            };
            menu.Items.Add(copy);

            var paste = new ToolStripMenuItem("粘贴到原窗口");
            paste.Click += async (_, _) =>
            {
                var target = _deliveryTargetWindow;
                Hide();
                await DeliverHistoryItemAsync(hist, paste: true, target);
            };
            menu.Items.Add(paste);

            menu.Items.Add(new ToolStripSeparator());

            var del = new ToolStripMenuItem("删除本条");
            del.Click += (_, _) =>
            {
                _clipboardHistory?.Remove(hist.Id);
                RefreshList();
            };
            menu.Items.Add(del);

            var clear = new ToolStripMenuItem("清空历史");
            clear.Click += (_, _) =>
            {
                if (MessageBox.Show(this, "确定清空全部剪贴板历史？", "剪贴板历史",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                _clipboardHistory?.Clear();
                RefreshList();
            };
            menu.Items.Add(clear);
            return menu;
        }

        if (_activeTab == TabKind.RecentItems)
        {
            var recent = GetSelectedRecentItem();
            if (recent == null)
                return menu;

            var open = new ToolStripMenuItem("打开") { Font = BoldMenuFont };
            open.Click += (_, _) => OpenSelectedEntry();
            menu.Items.Add(open);

            var locate = new ToolStripMenuItem("打开所在位置");
            locate.Click += (_, _) => _launcher.OpenRecentItem(recent, selectItem: true);
            menu.Items.Add(locate);
            return menu;
        }

        var entry = GetSelectedEntry();
        if (entry == null) return menu;

        switch (entry.Type)
        {
            case EntryType.Folder:
            case EntryType.File:
            {
                var openDefault = new ToolStripMenuItem("打开") { Font = BoldMenuFont };
                openDefault.Click += (_, _) => OpenSelectedEntry();
                menu.Items.Add(openDefault);

                if (entry.Type == EntryType.Folder)
                {
                    var openTc = new ToolStripMenuItem("用 Total Commander 打开");
                    openTc.Click += (_, _) => OpenSelectedEntry(OpenWith.TotalCommander);
                    menu.Items.Add(openTc);

                    var openExplorer = new ToolStripMenuItem("用资源管理器打开");
                    openExplorer.Click += (_, _) => OpenSelectedEntry(OpenWith.Explorer);
                    menu.Items.Add(openExplorer);

                    var openDopus = new ToolStripMenuItem("用 Directory Opus 打开");
                    openDopus.Click += (_, _) => OpenSelectedEntry(OpenWith.DirectoryOpus);
                    menu.Items.Add(openDopus);

                    var openRusty = new ToolStripMenuItem("用 RustyFiles 打开");
                    openRusty.Click += (_, _) => OpenSelectedEntry(OpenWith.RustyFiles);
                    menu.Items.Add(openRusty);
                }

                menu.Items.Add(new ToolStripSeparator());

                var editItem = new ToolStripMenuItem("编辑(&E)");
                editItem.Click += (_, _) => EditSelectedEntry();
                menu.Items.Add(editItem);

                var deleteItem = new ToolStripMenuItem("删除(&D)");
                deleteItem.Click += (_, _) => DeleteSelectedEntry();
                menu.Items.Add(deleteItem);

                menu.Items.Add(new ToolStripSeparator());

                var locateItem = new ToolStripMenuItem("打开所在位置");
                locateItem.Click += (_, _) =>
                {
                    var selected = GetSelectedEntry();
                    if (selected != null) LocatePath(selected.Path);
                };
                menu.Items.Add(locateItem);
                break;
            }

            case EntryType.Url:
            {
                var openUrl = new ToolStripMenuItem("在浏览器中打开") { Font = BoldMenuFont };
                openUrl.Click += (_, _) => OpenSelectedEntry();
                menu.Items.Add(openUrl);

                var copyUrl = new ToolStripMenuItem("复制网址");
                copyUrl.Click += (_, _) =>
                {
                    var selected = GetSelectedEntry();
                    if (selected != null) CopyToClipboard(selected.Path);
                };
                menu.Items.Add(copyUrl);

                menu.Items.Add(new ToolStripSeparator());

                var editUrl = new ToolStripMenuItem("编辑(&E)");
                editUrl.Click += (_, _) => EditSelectedEntry();
                menu.Items.Add(editUrl);

                var deleteUrl = new ToolStripMenuItem("删除(&D)");
                deleteUrl.Click += (_, _) => DeleteSelectedEntry();
                menu.Items.Add(deleteUrl);
                break;
            }

            case EntryType.Text:
            {
                // 右键「复制」始终只写剪贴板；主点击才走设置里的复制/粘贴策略
                var copyText = new ToolStripMenuItem("复制文本") { Font = BoldMenuFont };
                copyText.Click += (_, _) =>
                {
                    var selected = GetSelectedEntry();
                    if (selected == null)
                        return;
                    if (!DynamicTextEntries.IsDynamic(selected))
                        _configManager.TouchEntry(selected.Id);
                    CopyToClipboard(DynamicTextEntries.ResolveContent(selected));
                };
                menu.Items.Add(copyText);

                // 内置动态条目：仅可复制，不可编辑/删除
                if (!DynamicTextEntries.IsDynamic(entry))
                {
                    menu.Items.Add(new ToolStripSeparator());

                    var editText = new ToolStripMenuItem("编辑(&E)");
                    editText.Click += (_, _) => EditSelectedEntry();
                    menu.Items.Add(editText);

                    var deleteText = new ToolStripMenuItem("删除(&D)");
                    deleteText.Click += (_, _) => DeleteSelectedEntry();
                    menu.Items.Add(deleteText);
                }
                break;
            }
        }

        return menu;
    }

    public void ShowPopup()
    {
        if (_configManager.Config.RememberLastView)
        {
            RestoreRememberedView();
            ShowPopup(_activeTab, preserveGroup: true);
        }
        else
        {
            ShowPopup(TabKind.Folders);
        }
    }

    private void ShowPopup(TabKind kind, bool focusList = true, bool preserveGroup = false)
    {
        CaptureDeliveryTarget();
        _activeTab = kind;
        if (!preserveGroup)
            _activeGroup = AllGroupsLabel;
        _searchBox.Clear();
        SetSearchExpanded(MiddleClickHost != null);
        ApplyTabStyles();
        UpdateSearchPlaceholder();
        PrepareTargetScreen(GetTrayScreen());
        RefreshListForOpening();
        PersistCurrentView();
        PositionNearTray();
        Show();
        Activate();
        if (focusList && _listView.Items.Count > 0)
            _listView.Focus();
    }

    /// <summary>
    /// 托盘呼出所对应的显示器（托盘图标位于系统任务栏，取主屏；无主屏时退回鼠标所在屏）。
    /// </summary>
    private static Screen GetTrayScreen()
        => Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position);

    /// <summary>
    /// 记录本次呼出的目标显示器并按该屏重算布局。
    /// 必须先把窗口搬到目标屏：窗口 DPI 由所在显示器决定，跨屏（尤其缩放不同）呼出时
    /// 不搬屏就会沿用原显示器的缩放，尺寸与字体都会错位。
    /// </summary>
    private void PrepareTargetScreen(Screen screen)
    {
        // Keep the hidden middle-click layout warm. Restore standalone metrics only
        // when a tray/right-swipe invocation actually needs them.
        if (MiddleClickHost == null) FitMiddleClickPanel(null);
        _targetScreen = screen;
        UiScaleHelper.MoveIntoWorkingArea(this, screen);

        // 只在 DPI 真的变了（跨了不同缩放的显示器）时才重算度量，避免每条手势都做一次重排。
        if (UiScaleHelper.GetDpi(this) != _appliedMetricsDpi)
            ApplyScaledMetrics();

        EnsurePopupSizeForScreen(screen);
    }

    public void HandleExternalRequest(string request)
    {
        if (QuickstartProtocol.IsProtocolUri(request))
        {
            if (!QuickstartProtocol.TryParseAddUrlRequest(request, out var addUrlRequest) || addUrlRequest == null)
            {
                DialogPresenter.ShowMessage(
                    this,
                    "无效的网站添加请求。",
                    "Quickstart",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            AddUrlEntry(addUrlRequest.Url, addUrlRequest.Title);
            return;
        }

        AddPathEntry(request);
    }

    public void AddPathEntry(string path)
    {
        var isDir = Directory.Exists(path);
        var isFile = File.Exists(path);
        if (!isDir && !isFile) return;

        if (TryFocusExistingEntry(path, showDuplicateToast: true))
            return;

        var entry = new QuickEntry
        {
            Name = Path.GetFileName(path),
            Path = path,
            Type = isDir ? EntryType.Folder : EntryType.File
        };

        ShowPopup(GetTabKind(entry.Type), focusList: false);
        using var form = new EntryEditForm(entry, BuildGroupSuggestions());
        if (ShowChildDialog(form) == DialogResult.OK)
            AddEntryAndFocus(entry);
    }

    public void AddUrlEntry(string url, string title)
    {
        if (TryFocusExistingUrl(url, showDuplicateToast: true))
            return;

        ShowPopup(TabKind.Urls, focusList: false);

        var entry = new QuickEntry
        {
            Name = string.IsNullOrWhiteSpace(title) ? GetFallbackUrlName(url) : title.Trim(),
            Path = url,
            Type = EntryType.Url
        };

        using var form = new EntryEditForm(entry, BuildGroupSuggestions());
        if (ShowChildDialog(form) == DialogResult.OK)
            AddEntryAndFocus(entry);
    }

    private void AddNewEntry()
    {
        if (_activeTab == TabKind.ClipboardHistory)
            return;

        var entry = new QuickEntry
        {
            Type = _activeTab switch
            {
                TabKind.Files => EntryType.File,
                TabKind.Urls => EntryType.Url,
                TabKind.Texts => EntryType.Text,
                _ => EntryType.Folder
            }
        };
        using var form = new EntryEditForm(entry, BuildGroupSuggestions());
        if (ShowChildDialog(form) == DialogResult.OK)
            AddEntryAndFocus(entry);
    }

    private void EditSelectedEntry()
    {
        var entry = GetSelectedEntry();
        if (entry == null || DynamicTextEntries.IsDynamic(entry)) return;

        var originalPath = entry.Path;
        using var form = new EntryEditForm(entry, BuildGroupSuggestions());
        if (ShowChildDialog(form) == DialogResult.OK)
        {
            _configManager.UpdateEntry(entry);
            _pathExistsCache.TryRemove(originalPath, out _);
            _pathExistsCache.TryRemove(entry.Path, out _);
            RemoveCachedIcon(CustomIconKey(entry.Id)); // 图标可能已更改，丢弃旧缓存
            ReconcileActiveGroup();
            RefreshList();
            SelectEntryById(entry.Id);
        }
    }

    private void DeleteSelectedEntry()
    {
        var entry = GetSelectedEntry();
        if (entry == null || DynamicTextEntries.IsDynamic(entry)) return;

        DialogResult result;
        SuspendAutoHide();
        try
        {
            result = DialogPresenter.ShowMessage(
                this,
                $"确定要删除 \"{entry.Name}\" 吗？",
                "确认删除",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
        }
        finally
        {
            ResumeAutoHide();
            ReactivateAfterChildDialog();
        }

        if (result == DialogResult.Yes)
        {
            _configManager.RemoveEntry(entry.Id);
            _pathExistsCache.TryRemove(entry.Path, out _);
            CustomIconStore.Remove(entry.Id);
            RemoveCachedIcon(CustomIconKey(entry.Id));
            ReconcileActiveGroup();
            RefreshList();
        }
    }

    private void OpenSelectedEntry(OpenWith? overrideWith = null)
    {
        if (_activeTab == TabKind.ClipboardHistory)
        {
            var hist = GetSelectedHistoryItem();
            if (hist != null)
                ExecuteHistoryItem(hist, hideFirst: true);
            return;
        }

        if (_activeTab == TabKind.RecentItems)
        {
            var recent = GetSelectedRecentItem();
            if (recent != null)
                ExecuteRecentItem(recent, hideFirst: true);
            return;
        }

        var entry = GetSelectedEntry();
        if (entry == null) return;
        ExecuteEntry(entry, overrideWith, hideFirst: true);
    }

    private void ExecuteHistoryItem(ClipboardHistoryItem item, bool hideFirst = false)
    {
        if (_clipboardHistory == null) return;
        var paste = _configManager.Config.ClipboardHistoryAction == TextDeliveryAction.PasteAtCursor;
        var target = _deliveryTargetWindow == Handle ? IntPtr.Zero : _deliveryTargetWindow;
        if (hideFirst || paste) Hide();
        _ = DeliverHistoryItemAsync(item, paste, target);
    }

    private async Task DeliverHistoryItemAsync(ClipboardHistoryItem item, bool paste, IntPtr target)
    {
        try
        {
            if (_clipboardHistory == null) return;
            var pasted = await _clipboardHistory.DeliverItemAsync(item, paste, target);
            if (!IsDisposed) ShowToast(pasted ? "已粘贴" : paste ? "已复制（无法粘贴）" : "已复制");
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                MessageBox.Show(this, ex.Message, "剪贴板", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private async Task CopyHistoryItemAsync(string text)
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
            // 写剪贴板失败时不再弹窗打扰
        }
    }

    private void ExecuteEntry(QuickEntry entry, OpenWith? overrideWith = null, bool hideFirst = false)
    {
        // 文本：按设置复制或直接粘贴到呼出前的光标窗口
        if (entry.Type == EntryType.Text)
        {
            // 动态条目不落盘、不 Touch；内容取实时日期
            if (!DynamicTextEntries.IsDynamic(entry))
                _configManager.TouchEntry(entry.Id);
            DeliverText(
                DynamicTextEntries.ResolveContent(entry),
                _configManager.Config.TextEntryAction,
                fromHistory: false,
                hideFirst);
            return;
        }

        // 先在仍有前台权限时授权，再关弹窗。Process.Start 必须留在 UI 线程：
        // 放到 Task.Run 后，Windows 会把外部程序视为后台抢焦点，Directory Opus /
        // Everything 一类单实例程序尤其容易首次正常、后续只显示不激活。
        WindowActivator.AllowAnyForeground();
        if (hideFirst)
            Hide();

        LaunchEntry(entry, overrideWith);
    }

    private void LaunchEntry(QuickEntry entry, OpenWith? overrideWith)
    {
        try
        {
            if (entry.Type == EntryType.Folder && overrideWith == null)
            {
                _ = _launcher.OpenFolderOrNavigateAsync(entry, _deliveryTargetWindow);
                return;
            }
            if (entry.Type == EntryType.Url)
            {
                _configManager.TouchEntry(entry.Id);
                ProcessLauncher.OpenUrl(entry.Path);
                return;
            }

            // File / Folder：ProcessLauncher 内部会 TouchEntry。
            _launcher.Open(entry, overrideWith);
        }
        catch
        {
            // 打开失败静默忽略，与 ProcessLauncher 原有行为一致。
        }
    }

    private void CopyToClipboard(string text)
    {
        if (!string.IsNullOrEmpty(text))
            Clipboard.SetText(text);
        ShowToast();
    }

    /// <summary>
    /// 按配置投递文本：仅复制，或写入剪贴板后 Ctrl+V 到目标窗口。
    /// 右键菜单「复制」始终走 CopyToClipboard，不经过此方法。
    /// </summary>
    private void DeliverText(string text, TextDeliveryAction action, bool fromHistory, bool hideFirst)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var canPaste = action == TextDeliveryAction.PasteAtCursor
            && PlainTextPasteService.IsValidTargetWindow(_deliveryTargetWindow)
            && _deliveryTargetWindow != Handle;

        if (canPaste)
        {
            var target = _deliveryTargetWindow;
            if (hideFirst)
                Hide();
            else
                ShowToast("已粘贴");

            _ = PasteTextToTargetAsync(text, target, fromHistory);
            return;
        }

        // 复制模式，或粘贴目标无效时回退为仅复制
        if (fromHistory)
        {
            ShowToast(action == TextDeliveryAction.PasteAtCursor ? "已复制（无法粘贴）" : "已复制");
            if (hideFirst)
                Hide();
            _ = CopyHistoryItemAsync(text);
            return;
        }

        CopyToClipboard(text);
        if (action == TextDeliveryAction.PasteAtCursor)
            ShowToast("已复制（无法粘贴）");
        if (hideFirst)
            Hide();
    }

    private async Task PasteTextToTargetAsync(string text, IntPtr targetWindow, bool fromHistory)
    {
        try
        {
            // 历史项：先入队刷新「最近」，再粘贴；普通文本直接写剪贴板+粘贴
            if (fromHistory && _clipboardHistory != null)
                await _clipboardHistory.CopyPlainTextAsync(text);

            await PlainTextPasteService.PasteTextAsync(text, targetWindow);
        }
        catch
        {
            // 粘贴失败时至少保证剪贴板里有内容
            try
            {
                if (fromHistory && _clipboardHistory != null)
                    await _clipboardHistory.CopyPlainTextAsync(text);
                else if (!string.IsNullOrEmpty(text))
                    Clipboard.SetText(text);
            }
            catch
            {
                // ignore
            }
        }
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

        // 保留上一次有效目标；无效则清空
        if (!PlainTextPasteService.IsValidTargetWindow(_deliveryTargetWindow)
            || _deliveryTargetWindow == Handle)
            _deliveryTargetWindow = IntPtr.Zero;
    }

    private void ShowToast(string message = "已复制")
    {
        _toastLabel.Text = message;
        _toastLabel.Size = UiScaleHelper.GetButtonSize(this, message, _toastLabel.Font, 80, 28,
            horizontalLogicalPadding: 10, verticalLogicalPadding: 3);
        CenterToast();
        _toastLabel.Visible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void AddEntryAndFocus(QuickEntry entry)
    {
        if (_configManager.AddEntry(entry))
        {
            FocusEntry(entry);
            return;
        }

        var existing = FindEntryByPath(entry.Path);
        if (existing != null)
        {
            FocusEntry(existing, GetDuplicateMessage(existing));
            return;
        }

        ShowToast("该项目已存在");
    }

    private bool TryFocusExistingUrl(string url, bool showDuplicateToast)
    {
        var existing = FindEntryByPath(url, EntryType.Url);
        if (existing == null)
            return false;

        FocusEntry(existing, showDuplicateToast ? "该网站已存在" : null);
        return true;
    }

    private bool TryFocusExistingEntry(string path, bool showDuplicateToast)
    {
        var existing = FindEntryByPath(path);
        if (existing == null)
            return false;

        FocusEntry(existing, showDuplicateToast ? GetDuplicateMessage(existing) : null);
        return true;
    }

    private void FocusEntry(QuickEntry entry, string? toastMessage = null)
    {
        _activeTab = GetTabKind(entry.Type);
        _activeGroup = AllGroupsLabel;
        _searchBox.Clear();
        SetSearchExpanded(MiddleClickHost != null);
        ApplyTabStyles();
        UpdateSearchPlaceholder();
        PrepareTargetScreen(GetTrayScreen());
        RefreshList();
        PersistCurrentView();

        if (!Visible)
        {
            PositionNearTray();
            Show();
            Activate();
        }

        SelectEntryById(entry.Id);
        if (!string.IsNullOrWhiteSpace(toastMessage))
            ShowToast(toastMessage);
    }

    private static TabKind GetTabKind(EntryType type)
        => type switch
        {
            EntryType.File => TabKind.Files,
            EntryType.Url => TabKind.Urls,
            EntryType.Text => TabKind.Texts,
            _ => TabKind.Folders
        };

    private void RestoreRememberedView()
    {
        var config = _configManager.Config;
        if (!config.RememberLastView)
            return;

        _activeTab = Enum.TryParse<TabKind>(config.LastViewTab, ignoreCase: true, out var tab)
            ? tab
            : TabKind.Folders;
        _activeGroup = string.IsNullOrWhiteSpace(config.LastViewGroup)
            ? AllGroupsLabel
            : config.LastViewGroup.Trim();
    }

    private void PersistCurrentView()
    {
        if (_configManager.Config.RememberLastView)
            _configManager.SetLastView(_activeTab.ToString(), _activeGroup);
    }

    private static string GetDuplicateMessage(QuickEntry entry)
        => entry.Type == EntryType.Url ? "该网站已存在" : "该项目已存在";

    private QuickEntry? FindEntryByPath(string path, EntryType? type = null)
        => _configManager.Config.Entries.FirstOrDefault(e =>
            (!type.HasValue || e.Type == type.Value)
            && string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

    private bool SelectEntryById(string id)
    {
        foreach (ListViewItem item in _listView.Items)
        {
            if (item.Tag is not QuickEntry entry || entry.Id != id)
                continue;

            _listView.SelectedItems.Clear();
            item.Selected = true;
            item.Focused = true;
            item.EnsureVisible();
            _listView.Focus();
            return true;
        }

        return false;
    }

    private static string GetFallbackUrlName(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.Host;

        return url;
    }

    private QuickEntry? GetSelectedEntry()
    {
        if (_listView.SelectedItems.Count == 0) return null;
        return _listView.SelectedItems[0].Tag as QuickEntry;
    }

    public void RefreshList()
    {
        _renderedView = null;
        UpdateImageList(refresh: false);
        if (_activeTab == TabKind.ClipboardHistory)
        {
            RefreshClipboardHistoryList();
            return;
        }

        if (_activeTab == TabKind.RecentItems)
        {
            RefreshRecentItemsList();
            return;
        }

        var query = _searchBox.Text.Trim();
        var typeEntries = GetEntriesForActiveTab();
        RebuildGroupLabels(typeEntries);

        var entries = _activeGroup == AllGroupsLabel
            ? typeEntries
            : typeEntries
                .Where(e => string.Equals(NormalizeGroupName(e.Group), _activeGroup, StringComparison.OrdinalIgnoreCase))
                .ToList();

        if (!string.IsNullOrEmpty(query))
        {
            // 命中项按匹配质量排序（前缀 > 子串 > 路径子串 > 仅拼音），同级再按用户排序
            entries = entries
                .Where(e => PinyinHelper.MatchesPinyin(e.Name, query)
                    || PinyinHelper.MatchesPinyin(e.Path, query))
                .OrderBy(e => GetMatchRank(e, query))
                .ThenBy(e => e.SortOrder)
                .ToList();
        }
        else
        {
            entries = _activeTab == TabKind.Folders && _configManager.Config.SortFoldersByFrequency
                ? EntryQueries.ByUsageFrequency(entries).ToList()
                : _configManager.Config.SortByRecentUsage
                ? entries.OrderBy(e => e.SortOrder).ThenByDescending(e => e.LastUsedAt).ToList()
                : entries.OrderBy(e => e.SortOrder).ToList();
        }

        // 文本分类：置顶内置「今天日期」动态条目（不落盘，内容随系统日期刷新）
        if (_activeTab == TabKind.Texts && DynamicTextEntries.MatchesSearch(query))
            entries.Insert(0, DynamicTextEntries.CreateTodayDateEntry());

        var faviconsToLoad = new List<string>();
        var fileIconsToLoad = new List<(string IconKey, string Path)>();
        var customIconsToLoad = new List<(string IconKey, string Path)>();
        var pathsToValidate = new List<QuickEntry>();

        _listView.BeginUpdate();
        _listView.Items.Clear();

        foreach (var entry in entries)
        {
            string? iconKey;
            if (entry.Type == EntryType.Url)
            {
                var customKey = CustomIconKey(entry.Id);
                if (!string.IsNullOrEmpty(entry.CustomIconPath) && _iconImages.ContainsKey(customKey))
                {
                    // 用户自定义图标（已在内存）
                    iconKey = customKey;
                }
                else if (!string.IsNullOrEmpty(entry.CustomIconPath))
                {
                    // 自定义图标走后台读盘，先用网页通用占位
                    iconKey = EnsureUrlPlaceholderIcon();
                    customIconsToLoad.Add((customKey, entry.CustomIconPath));
                }
                else
                {
                    // 仅查内存 favicon；磁盘/网络加载走后台，避免 UI 同步 I/O
                    var host = FaviconService.GetHost(entry.Path);
                    var favicon = host != null ? _faviconService.TryGetMemoryCached(entry.Path) : null;
                    if (favicon != null && host != null)
                    {
                        iconKey = FaviconKey(host);
                        RegisterIcon(iconKey, favicon, clone: true);
                    }
                    else
                    {
                        iconKey = EnsureUrlPlaceholderIcon();
                        if (host != null && !_faviconService.IsKnownMiss(entry.Path))
                            faviconsToLoad.Add(entry.Path);
                    }
                }
            }
            else if (entry.Type == EntryType.Text)
                iconKey = null;
            else if (entry.Type == EntryType.Folder)
            {
                iconKey = "<DIR>";
                if (!_iconImages.ContainsKey(iconKey))
                    RegisterIcon(iconKey, IconExtractor.GetIcon(entry.Path, isDirectory: true, useLargeIcon: true)?.ToBitmap());
            }
            else
            {
                // .exe/.lnk 等：未缓存时用扩展名通用图标占位，后台补真实图标
                if (IconExtractor.NeedsPerFileIcon(entry.Path))
                {
                    var realKey = FileIconKey(entry.Path);
                    if (_iconImages.ContainsKey(realKey))
                    {
                        iconKey = realKey;
                    }
                    else
                    {
                        iconKey = EnsureGenericExtensionIcon(entry.Path);
                        fileIconsToLoad.Add((realKey, entry.Path));
                    }
                }
                else
                {
                    iconKey = EnsureGenericExtensionIcon(entry.Path);
                }
            }

            var item = string.IsNullOrEmpty(iconKey)
                ? new ListViewItem(entry.Name)
                : new ListViewItem(entry.Name, iconKey) { ImageKey = iconKey };

            item.Tag = entry;
            item.ToolTipText = entry.Type == EntryType.Text
                ? (entry.Path.Length > 200 ? entry.Path[..200] + "..." : entry.Path)
                : entry.Path;

            if (entry.Type is EntryType.Folder or EntryType.File)
            {
                var known = _pathExistsCache.TryGetValue(entry.Path, out var status);
                if (known && !status.Exists) item.ForeColor = Color.Red;
                if (!known || DateTime.UtcNow - status.CheckedAtUtc >= TimeSpan.FromSeconds(30))
                    pathsToValidate.Add(entry);
            }

            _listView.Items.Add(item);
        }

        _listView.EndUpdate();

        SetCountText(entries.Count);
        UpdateListColumnWidth();

        foreach (var url in faviconsToLoad.Distinct(StringComparer.OrdinalIgnoreCase))
            _ = LoadFaviconAsync(url);

        foreach (var (iconKey, path) in fileIconsToLoad)
            QueueFileIconLoad(iconKey, path);

        foreach (var (iconKey, path) in customIconsToLoad)
            QueueCustomIconLoad(iconKey, path);

        QueuePathValidation(pathsToValidate);
        _renderedView = CaptureView();
        _renderedEntries = _configManager.Config.Entries.Select(CaptureEntry).ToArray();
        _listRefreshedAt = DateTime.UtcNow;
    }

    private static string FaviconKey(string host) => "<FAV:" + host + ">";
    private static string FileIconKey(string path) => "<FILE:" + path + ">";

    private string EnsureUrlPlaceholderIcon()
    {
        if (_webEntryImage != null)
        {
            const string key = "<URL_CUSTOM>";
            RegisterIcon(key, _webEntryImage, clone: true);
            return key;
        }

        const string fallback = ".url";
        if (!_iconImages.ContainsKey(fallback))
            RegisterIcon(fallback, IconExtractor.GetGenericTypeIcon(".url", useLargeIcon: true)?.ToBitmap());
        return fallback;
    }

    private string EnsureGenericExtensionIcon(string path)
    {
        var iconKey = Path.GetExtension(path).ToLowerInvariant();
        if (string.IsNullOrEmpty(iconKey))
            iconKey = "<NOEXT>";
        if (!_iconImages.ContainsKey(iconKey))
            RegisterIcon(iconKey, IconExtractor.GetGenericTypeIcon(
                iconKey == "<NOEXT>" ? string.Empty : iconKey,
                useLargeIcon: true)?.ToBitmap());
        return iconKey;
    }

    // 登记一张原图：_iconImages 供自绘高质量缩放，_imageList 仅用于撑行高
    private void RegisterIcon(string key, Image? image, bool clone = false)
    {
        if (image == null || _iconImages.ContainsKey(key))
            return;

        // FaviconService 和网页占位图仍由各自服务持有；登记时复制一份，避免重复释放。
        var ownedImage = clone ? new Bitmap(image) : image;
        _iconImages[key] = ownedImage;
        if (!_imageList.Images.ContainsKey(key))
            _imageList.Images.Add(key, ownedImage);
    }

    /// <summary>覆盖登记图标（异步真图到达时替换占位）。</summary>
    private void ReplaceIcon(string key, Image image)
    {
        RemoveCachedIcon(key);
        RegisterIcon(key, image);
    }

    private static string CustomIconKey(string id) => "<CUSTOM:" + id + ">";

    private void QueueFileIconLoad(string iconKey, string path)
    {
        if (!_iconLoadsInFlight.TryAdd(iconKey, 0))
            return;

        var token = _disposeCts.Token;
        _iconLoader.Enqueue(() =>
        {
            try
            {
                if (token.IsCancellationRequested)
                    return;

                // Icon 由 IconExtractor 全局缓存持有，不可 Dispose
                var icon = IconExtractor.ExtractRealFileIcon(path, useLargeIcon: true);
                if (icon == null)
                    return;

                var bitmap = icon.ToBitmap();
                if (IsDisposed || !IsHandleCreated || token.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }

                try
                {
                    BeginInvoke(() =>
                    {
                        try
                        {
                            if (IsDisposed || token.IsCancellationRequested)
                            {
                                bitmap.Dispose();
                                return;
                            }

                            ReplaceIcon(iconKey, bitmap);
                            ApplyIconKeyToItems(iconKey, match: tag =>
                                tag is QuickEntry entry
                                && entry.Type == EntryType.File
                                && string.Equals(FileIconKey(entry.Path), iconKey, StringComparison.OrdinalIgnoreCase));
                            ApplyIconKeyToRecentItems(iconKey, path);
                        }
                        catch
                        {
                            bitmap.Dispose();
                        }
                    });
                }
                catch
                {
                    bitmap.Dispose();
                }
            }
            finally
            {
                _iconLoadsInFlight.TryRemove(iconKey, out _);
            }
        });
    }

    private void QueueCustomIconLoad(string iconKey, string path)
    {
        if (!_iconLoadsInFlight.TryAdd(iconKey, 0))
            return;

        var token = _disposeCts.Token;
        _iconLoader.Enqueue(() =>
        {
            try
            {
                if (token.IsCancellationRequested)
                    return;

                var image = CustomIconStore.TryLoad(path);
                if (image == null)
                    return;

                if (IsDisposed || !IsHandleCreated || token.IsCancellationRequested)
                {
                    image.Dispose();
                    return;
                }

                try
                {
                    BeginInvoke(() =>
                    {
                        try
                        {
                            if (IsDisposed || token.IsCancellationRequested)
                            {
                                image.Dispose();
                                return;
                            }

                            ReplaceIcon(iconKey, image);
                            ApplyIconKeyToItems(iconKey, match: tag =>
                                tag is QuickEntry entry
                                && entry.Type == EntryType.Url
                                && string.Equals(CustomIconKey(entry.Id), iconKey, StringComparison.OrdinalIgnoreCase));
                        }
                        catch
                        {
                            image.Dispose();
                        }
                    });
                }
                catch
                {
                    image.Dispose();
                }
            }
            finally
            {
                _iconLoadsInFlight.TryRemove(iconKey, out _);
            }
        });
    }

    private void ApplyIconKeyToItems(string iconKey, Func<object?, bool> match)
    {
        if (IsDisposed || !IsHandleCreated)
            return;

        var changed = false;
        foreach (ListViewItem item in _listView.Items)
        {
            if (match(item.Tag) && item.ImageKey != iconKey)
            {
                item.ImageKey = iconKey;
                changed = true;
            }
        }

        if (changed)
            _listView.Invalidate();
    }

    private void ApplyIconKeyToRecentItems(string iconKey, string path)
    {
        if (_activeTab != TabKind.RecentItems)
            return;

        var changed = false;
        foreach (ListViewItem item in _listView.Items)
        {
            if (item.Tag is WindowsRecentItem recent
                && string.Equals(recent.DisplayPath, path, StringComparison.OrdinalIgnoreCase)
                && item.ImageKey != iconKey)
            {
                item.ImageKey = iconKey;
                changed = true;
            }
        }

        if (changed)
            _listView.Invalidate();
    }

    // 清除某个 key 的图标缓存（编辑/删除后强制重新加载）
    private void RemoveCachedIcon(string key)
    {
        if (_iconImages.Remove(key, out var image))
            image?.Dispose();

        if (_renderedIconImages.Remove(key, out var rendered))
            rendered.Dispose();

        if (_imageList.Images.ContainsKey(key))
            _imageList.Images.RemoveByKey(key);

        _iconLoadsInFlight.TryRemove(key, out _);
    }

    private async Task LoadFaviconAsync(string url)
    {
        try
        {
            var favicon = await _faviconService.GetFaviconAsync(url);
            if (favicon == null || IsDisposed || !IsHandleCreated)
                return;

            var host = FaviconService.GetHost(url);
            if (host == null)
                return;

            if (InvokeRequired)
                BeginInvoke(() => ApplyFaviconToItems(host, favicon));
            else
                ApplyFaviconToItems(host, favicon);
        }
        catch
        {
            // 加载失败保持通用图标即可
        }
    }

    private void ApplyFaviconToItems(string host, Image favicon)
    {
        if (IsDisposed || !IsHandleCreated)
            return;

        var key = FaviconKey(host);
        RegisterIcon(key, favicon, clone: true);

        var changed = false;
        foreach (ListViewItem item in _listView.Items)
        {
            if (item.Tag is QuickEntry entry
                && entry.Type == EntryType.Url
                && string.Equals(FaviconService.GetHost(entry.Path), host, StringComparison.OrdinalIgnoreCase)
                && item.ImageKey != key)
            {
                item.ImageKey = key;
                changed = true;
            }
        }

        if (changed)
            _listView.Invalidate();
    }

    // 匹配质量分级，数值越小越靠前
    private static int GetMatchRank(QuickEntry entry, string query)
    {
        var name = entry.Name ?? string.Empty;
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 1;
        if (!string.IsNullOrEmpty(entry.Path) && entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase)) return 2;
        return 3; // 仅拼音首字母匹配
    }

    private List<QuickEntry> GetEntriesForActiveTab()
    {
        if (_activeTab is TabKind.ClipboardHistory or TabKind.RecentItems)
            return [];

        var entries = _configManager.Config.Entries;
        return _activeTab switch
        {
            TabKind.Folders => entries.Where(e => e.Type == EntryType.Folder).ToList(),
            TabKind.Files => entries.Where(e => e.Type == EntryType.File).ToList(),
            TabKind.Urls => entries.Where(e => e.Type == EntryType.Url).ToList(),
            TabKind.Texts => entries.Where(e => e.Type == EntryType.Text).ToList(),
            _ => entries
        };
    }

    private void RefreshRecentItemsList()
    {
        RebuildGroupLabels([]);
        SetGroupColumnVisible(false);

        var query = _searchBox.Text.Trim();
        var items = WindowsRecentItemsService.GetItems().ToList();
        if (!string.IsNullOrEmpty(query))
        {
            items = items
                .Where(item => PinyinHelper.MatchesPinyin(item.Name, query)
                    || PinyinHelper.MatchesPinyin(item.DisplayPath, query))
                .ToList();
        }

        _listView.BeginUpdate();
        _listView.Items.Clear();

        if (items.Count == 0)
        {
            var empty = new ListViewItem(string.IsNullOrEmpty(query)
                ? "暂无最近使用记录"
                : "无匹配的最近使用记录")
            {
                ForeColor = UiTheme.TextMuted
            };
            _listView.Items.Add(empty);
        }
        else
        {
            var fileIconsToLoad = new List<(string IconKey, string Path)>();
            foreach (var recent in items)
            {
                string iconKey;
                if (recent.IsDirectory)
                {
                    iconKey = "<DIR>";
                    if (!_iconImages.ContainsKey(iconKey))
                        RegisterIcon(iconKey, IconExtractor.GetIcon(recent.DisplayPath, isDirectory: true, useLargeIcon: true)?.ToBitmap());
                }
                else if (IconExtractor.NeedsPerFileIcon(recent.DisplayPath))
                {
                    var realKey = FileIconKey(recent.DisplayPath);
                    if (_iconImages.ContainsKey(realKey))
                    {
                        iconKey = realKey;
                    }
                    else
                    {
                        iconKey = EnsureGenericExtensionIcon(recent.DisplayPath);
                        fileIconsToLoad.Add((realKey, recent.DisplayPath));
                    }
                }
                else
                {
                    iconKey = EnsureGenericExtensionIcon(recent.DisplayPath);
                }

                var item = new ListViewItem(recent.Name, iconKey)
                {
                    ImageKey = iconKey,
                    Tag = recent,
                    ToolTipText = $"{FormatRelativeTime(recent.LastUsedAt)}\n{recent.DisplayPath}"
                };
                _listView.Items.Add(item);
            }

            foreach (var (iconKey, path) in fileIconsToLoad)
                QueueFileIconLoad(iconKey, path);
        }

        _listView.EndUpdate();
        SetCountText(items.Count);
        UpdateListColumnWidth();
    }

    private void OnRecentItemsChanged()
    {
        if (Visible && !IsDisposed && _activeTab == TabKind.RecentItems) RefreshRecentItemsList();
    }

    private WindowsRecentItem? GetSelectedRecentItem()
        => _listView.SelectedItems.Count == 0
            ? null
            : _listView.SelectedItems[0].Tag as WindowsRecentItem;

    private void ExecuteRecentItem(WindowsRecentItem item, bool hideFirst = false)
    {
        try
        {
            WindowActivator.AllowAnyForeground();
            if (hideFirst)
                Hide();

            _launcher.OpenRecentItem(item);
        }
        catch
        {
            // 最近记录可能在显示后被移动或删除；打开失败时静默忽略。
        }
    }

    private void LocatePath(string path)
    {
        if (_configManager.Config.DefaultOpenWith == OpenWith.RustyFiles && RustyFilesLauncher.TryOpen(path, selectItem: true))
            return;
        ProcessLauncher.OpenInExplorer(path);
    }

    private void RefreshClipboardHistoryList()
    {
        // 历史无分组
        RebuildGroupLabels([]);
        SetGroupColumnVisible(false);

        var query = _searchBox.Text.Trim();
        var items = _clipboardHistory?.GetItems().ToList() ?? [];
        var liveImageKeys = items.Where(i => i.ThumbnailPng.Length > 0)
            .Select(i => "<CLIP:" + i.Id + ">").ToHashSet();
        foreach (var key in _iconImages.Keys.Where(k => k.StartsWith("<CLIP:") && !liveImageKeys.Contains(k)).ToArray())
            RemoveCachedIcon(key);
        if (!string.IsNullOrEmpty(query))
        {
            items = items
                .Where(i => i.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || PinyinHelper.MatchesPinyin(i.Preview(80), query))
                .ToList();
        }

        _listView.BeginUpdate();
        _listView.Items.Clear();

        if (items.Count == 0)
        {
            var empty = new ListViewItem(
                string.IsNullOrEmpty(query)
                    ? "暂无剪贴板记录"
                    : "无匹配历史");
            empty.ForeColor = UiTheme.TextMuted;
            empty.Tag = null;
            _listView.Items.Add(empty);
        }
        else
        {
            foreach (var hist in items)
            {
                var item = new ListViewItem(hist.Preview());
                item.Tag = hist;
                if (hist.ThumbnailPng.Length > 0)
                {
                    var key = "<CLIP:" + hist.Id + ">";
                    if (!_iconImages.ContainsKey(key)) RegisterIcon(key, ClipboardHistoryContent.CreateThumbnail(hist));
                    item.ImageKey = key;
                }
                else if (hist.Kind == ClipboardHistoryKind.Files)
                {
                    var extension = Path.GetExtension(hist.FilePaths.FirstOrDefault() ?? "");
                    var key = "<CLIPFILE:" + extension.ToLowerInvariant() + ">";
                    if (!_iconImages.ContainsKey(key))
                    {
                        var icon = IconExtractor.GetGenericTypeIcon(extension.Length == 0 ? ".file" : extension, useLargeIcon: true);
                        RegisterIcon(key, icon?.ToBitmap());
                    }
                    item.ImageKey = key;
                }
                var text = hist.SearchText;
                var tip = text.Length > 800 ? text[..800] + "…" : text;
                item.ToolTipText = $"{FormatRelativeTime(hist.CopiedAt)} · {hist.Details}\n{tip}";
                _listView.Items.Add(item);
            }
        }

        _listView.EndUpdate();
        SetCountText(items.Count);
        UpdateListColumnWidth();
    }

    /// <summary>底栏右侧：操作提示 + 条目数。右滑面板是“松手停留、点击执行”，与左滑的拖选不同，在这里点明。</summary>
    private void SetCountText(int count)
        => _countLabel.Text = $"点击或 Enter 执行 · {count} 项";

    private static string FormatRelativeTime(DateTime time)
    {
        var span = DateTime.Now - time;
        if (span.TotalSeconds < 45) return "刚刚";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} 分钟前";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时前";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天前";
        return time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private ClipboardHistoryItem? GetSelectedHistoryItem()
    {
        if (_listView.SelectedItems.Count == 0) return null;
        return _listView.SelectedItems[0].Tag as ClipboardHistoryItem;
    }

    private void OnClipboardHistoryChanged()
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        if (!Visible || _activeTab != TabKind.ClipboardHistory)
            return;
        RefreshList();
    }

    private void SetGroupColumnVisible(bool visible)
    {
        _groupLayout.Visible = visible;
        _groupSeparator.Visible = visible;
    }

    private void RebuildGroupLabels(IEnumerable<QuickEntry> currentTypeEntries)
    {
        if (_activeTab is TabKind.ClipboardHistory or TabKind.RecentItems)
        {
            // 清空分组 UI
            if (_lastGroupSignature is { Count: 0 })
            {
                ApplyGroupStyles();
                SetGroupColumnVisible(false);
                return;
            }

            _lastGroupSignature = [];
            _groupLayout.SuspendLayout();
            foreach (var label in _groupLabels)
                label.Dispose();
            _groupLabels.Clear();
            _groupLayout.Controls.Clear();
            _groupLayout.ResumeLayout();
            SetGroupColumnVisible(false);
            return;
        }

        SetGroupColumnVisible(true);
        var groups = GetOrderedGroupNames(currentTypeEntries).ToList();
        if (_activeGroup != AllGroupsLabel
            && groups.All(group => !string.Equals(group, _activeGroup, StringComparison.OrdinalIgnoreCase)))
        {
            _activeGroup = AllGroupsLabel;
        }

        // 分组集合（名称+顺序）未变时无需重建 UI。搜索过滤不会改变分组集合
        // （分组取自整类条目），这能避免每次按键都 Dispose/重建 Label + 重新布局测量。
        if (_lastGroupSignature != null && _lastGroupSignature.SequenceEqual(groups, StringComparer.Ordinal))
        {
            ApplyGroupStyles();
            return;
        }
        _lastGroupSignature = new List<string>(groups);

        _groupLayout.SuspendLayout();
        foreach (var label in _groupLabels)
            label.Dispose();
        _groupLabels.Clear();
        _groupLayout.Controls.Clear();

        AddGroupLabel(AllGroupsLabel);
        foreach (var group in groups)
            AddGroupLabel(group);

        _groupLayout.ResumeLayout();
        _groupLayout.PerformLayout();
        _groupLayout.MinimumSize = new Size(GetGroupColumnWidth(), 0);
        _groupLayout.Width = GetGroupColumnWidth();
        UpdateGroupLabelMetrics();
        ApplyGroupStyles();
    }

    private IEnumerable<string> GetOrderedGroupNames(IEnumerable<QuickEntry> entries)
    {
        var groups = entries
            .Select((entry, index) => new
            {
                Entry = entry,
                Index = index,
                Group = NormalizeGroupName(entry.Group)
            })
            .Where(item => !string.IsNullOrEmpty(item.Group))
            .GroupBy(item => item.Group, StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                Name = group.First().Group,
                FirstSortOrder = group.Min(item => item.Entry.SortOrder),
                FirstIndex = group.Min(item => item.Index)
            })
            .OrderBy(item => item.FirstSortOrder)
            .ThenBy(item => item.FirstIndex)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => item.Name);

        return groups;
    }

    private void AddGroupLabel(string group)
    {
        var label = new CategoryLabel
        {
            Text = GetVerticalLabelText(group),
            Tag = group,
            TextAlign = ContentAlignment.MiddleCenter,
            Cursor = Cursors.Hand,
            Margin = new Padding(0),
            AutoSize = false,
            AutoEllipsis = true,
            IndicatorOnRight = true
        };
        label.Click += (_, _) => SwitchGroup(group);
        _groupLabels.Add(label);
        _groupLayout.Controls.Add(label);
    }

    private void SwitchGroup(string group)
    {
        if (string.IsNullOrWhiteSpace(group))
            group = AllGroupsLabel;

        if (string.Equals(_activeGroup, group, StringComparison.OrdinalIgnoreCase))
            return;

        _activeGroup = group;
        _configManager.TouchGroup(group);
        PersistCurrentView();
        RefreshList();
    }

    private void ReconcileActiveGroup()
    {
        if (_activeGroup == AllGroupsLabel)
            return;

        var groups = GetOrderedGroupNames(GetEntriesForActiveTab());
        if (groups.All(group => !string.Equals(group, _activeGroup, StringComparison.OrdinalIgnoreCase)))
            _activeGroup = AllGroupsLabel;
    }

    private static string NormalizeGroupName(string? group)
        => string.IsNullOrWhiteSpace(group) ? string.Empty : group.Trim();

    private static string GetVerticalLabelText(string text)
    {
        var normalized = string.IsNullOrWhiteSpace(text) ? AllGroupsLabel : text.Trim();
        var indices = StringInfo.ParseCombiningCharacters(normalized);
        if (indices.Length <= 1)
            return normalized;

        var parts = new List<string>(indices.Length);
        for (int i = 0; i < indices.Length; i++)
        {
            int start = indices[i];
            int length = (i + 1 < indices.Length ? indices[i + 1] : normalized.Length) - start;
            parts.Add(normalized.Substring(start, length));
        }

        return string.Join("\n", parts);
    }

    private static Image? LoadWebEntryImage(int size)
    {
        try
        {
            var asm = typeof(MainPopup).Assembly;
            using var stream = asm.GetManifestResourceStream("Quickstart.Resources.web-url.png");
            if (stream == null) return null;

            using var original = Image.FromStream(stream);
            return new Bitmap(original, new Size(size, size));
        }
        catch
        {
            return null;
        }
    }

    private void OnDrawListItem(object? sender, DrawListViewItemEventArgs e)
    {
        using (var bg = new SolidBrush(_listView.BackColor))
            e.Graphics.FillRectangle(bg, e.Bounds);
        if (InMiddleClickLayout)
            DrawMiddleClickCard(e.Graphics, e.Bounds, e.Item.Selected);
        else if (e.Item.Selected)
            DrawSelectedRow(e.Graphics, e.Bounds);

        // 拖拽插入提示线
        if (_dragInsertIndex >= 0)
        {
            var clientWidth = _listView.ClientSize.Width;
            if (e.ItemIndex == _dragInsertIndex)
                DrawDragInsertionLine(e.Graphics, e.Bounds.Top, clientWidth);
            else if (e.ItemIndex == _listView.Items.Count - 1 && _dragInsertIndex > e.ItemIndex)
                DrawDragInsertionLine(e.Graphics, e.Bounds.Bottom, clientWidth);
        }
    }

    /// <summary>选中行与轮盘、动作面板一致：浅蓝圆角底 + 主色描边。</summary>
    private void DrawSelectedRow(Graphics g, Rectangle bounds)
    {
        var inset = UiScaleHelper.Scale(this, 2);
        var radius = UiScaleHelper.Scale(this, 4);
        var rect = new Rectangle(bounds.X + inset, bounds.Y + 1, bounds.Width - inset * 2 - 1, bounds.Height - 3);
        if (rect.Width <= radius * 2 || rect.Height <= radius * 2)
            return;

        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        var d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();

        var previous = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(UiTheme.SelectionFill))
            g.FillPath(fill, path);
        using (var pen = new Pen(UiTheme.Accent))
            g.DrawPath(pen, path);
        g.SmoothingMode = previous;
    }

    /// <summary>与动作面板「最近」chip 同一垂直中线（窗体顶 + 边框 + 内边距 + 半个顶栏）。</summary>
    private Rectangle GetMiddleClickPillBounds(int panelWidth)
    {
        var inset = UiScaleHelper.Scale(this, MiddleClickPillLogicalInset);
        var height = UiScaleHelper.Scale(this, MiddleClickPillLogicalHeight);
        var center = UiScaleHelper.Scale(this, 28) + 1;
        return new Rectangle(inset, center - height / 2, Math.Max(0, panelWidth - inset * 2 - 1), height);
    }

    private static void DrawMiddleClickPill(Graphics g, Rectangle rect)
    {
        var d = rect.Height;
        if (rect.Width <= d)
            return;

        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 90, 180);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 180);
        path.CloseFigure();
        var previous = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(UiTheme.Card))
            g.FillPath(fill, path);
        using (var pen = new Pen(UiTheme.Border))
            g.DrawPath(pen, path);
        g.SmoothingMode = previous;
    }

    /// <summary>中键两栏：行画成与动作面板相同的圆角卡片，行间留 4 px 间距。</summary>
    private void DrawMiddleClickCard(Graphics g, Rectangle bounds, bool selected)
    {
        var insetX = UiScaleHelper.Scale(this, 6);
        var insetY = UiScaleHelper.Scale(this, 2);
        var radius = UiScaleHelper.Scale(this, 8);
        var rect = new Rectangle(bounds.X + insetX, bounds.Y + insetY, bounds.Width - insetX * 2 - 1, bounds.Height - insetY * 2 - 1);
        if (rect.Width <= radius * 2 || rect.Height <= radius * 2)
            return;

        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        var d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();

        var previous = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(selected ? UiTheme.SelectionFill : UiTheme.Card))
            g.FillPath(fill, path);
        using (var pen = new Pen(selected ? UiTheme.Accent : UiTheme.BorderSubtle))
            g.DrawPath(pen, path);
        g.SmoothingMode = previous;
    }

    private static void DrawDragInsertionLine(Graphics g, int y, int width)
    {
        var color = UiTheme.Accent;
        using var pen = new Pen(color, 2);
        g.DrawLine(pen, 2, y, width - 2, y);
        // 两端小三角箭头
        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, new Point[] { new(0, y - 3), new(6, y - 3), new(3, y) });
        g.FillPolygon(brush, new Point[] { new(width - 7, y - 3), new(width - 1, y - 3), new(width - 4, y) });
    }

    private void OnDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        var g = e.Graphics;
        var item = e.Item!;
        var bounds = e.Bounds;

        int textX = bounds.X + UiScaleHelper.Scale(this, InMiddleClickLayout ? 16 : 2);
        if (e.ColumnIndex == 0)
        {
            var key = item.ImageKey;
            if (!string.IsNullOrEmpty(key) && _iconImages.TryGetValue(key, out var img) && img != null)
            {
                var target = item.Tag is ClipboardHistoryItem { ThumbnailPng.Length: > 0 }
                    ? UiScaleHelper.Scale(this, 44) : _iconRenderSize > 0 ? _iconRenderSize : _imageList.ImageSize.Width;
                var rendered = GetRenderedIcon(key, img, target);
                var dy = bounds.Y + (bounds.Height - rendered.Height) / 2;
                g.DrawImageUnscaled(rendered, textX, dy);
                textX += target + UiScaleHelper.Scale(this, 4);
            }
        }

        var textColor = item.Selected ? UiTheme.AccentText : item.ForeColor;
        var textBounds = new Rectangle(textX, bounds.Y, bounds.Right - textX - UiScaleHelper.Scale(this, InMiddleClickLayout ? 14 : 2), bounds.Height);
        var display = GetTruncatedText(item.Text, textBounds.Width);

        TextRenderer.DrawText(
            g,
            display,
            _listView.Font,
            textBounds,
            textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private Bitmap GetRenderedIcon(string key, Image source, int target)
    {
        if (_renderedIconImages.TryGetValue(key, out var cached))
            return cached;

        var rendered = new Bitmap(target, target, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var fit = Math.Min((double)target / source.Width, (double)target / source.Height);
        var width = Math.Max(1, (int)Math.Round(source.Width * fit));
        var height = Math.Max(1, (int)Math.Round(source.Height * fit));
        var x = (target - width) / 2;
        var y = (target - height) / 2;

        using (var graphics = Graphics.FromImage(rendered))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, new Rectangle(x, y, width, height));
        }

        _renderedIconImages[key] = rendered;
        return rendered;
    }

    private void DisposeRenderedIcons()
    {
        foreach (var image in _renderedIconImages.Values)
            image.Dispose();
        _renderedIconImages.Clear();
    }

    private string GetTruncatedText(string text, int maxPx)
    {
        if (string.IsNullOrEmpty(text) || maxPx <= 0)
            return text;

        var key = (text, maxPx);
        if (_truncateCache.TryGetValue(key, out var cached))
            return cached;

        // DPI/改名会让 (文本,宽度) 键不断积累；超上限整表清空
        if (_truncateCache.Count > MaxTruncateCacheEntries)
            _truncateCache.Clear();

        var result = MidTruncate(text, _listView.Font, maxPx);
        _truncateCache[key] = result;
        return result;
    }

    private static string MidTruncate(string text, Font font, int maxPx)
    {
        if (string.IsNullOrEmpty(text) || maxPx <= 0) return text;
        if (TextRenderer.MeasureText(text, font).Width <= maxPx) return text;

        const string dots = "...";
        int dotsWidth = TextRenderer.MeasureText(dots, font).Width;
        int available = maxPx - dotsWidth;
        if (available <= 0) return dots;

        int half = available / 2;
        int lo = 0;
        int hi = text.Length / 2;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (TextRenderer.MeasureText(text[..mid], font).Width <= half) lo = mid;
            else hi = mid - 1;
        }
        int startLen = lo;
        int usedStart = startLen > 0 ? TextRenderer.MeasureText(text[..startLen], font).Width : 0;

        int endAvailable = available - usedStart;
        lo = 0;
        hi = text.Length - startLen;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (TextRenderer.MeasureText(text[^mid..], font).Width <= endAvailable) lo = mid;
            else hi = mid - 1;
        }

        int endLen = lo;
        return text[..startLen] + dots + (endLen > 0 ? text[^endLen..] : "");
    }

    private void QueuePathValidation(IEnumerable<QuickEntry> entries)
    {
        foreach (var entry in entries
                     .Where(entry => !string.IsNullOrWhiteSpace(entry.Path))
                     .DistinctBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase))
        {
            var path = entry.Path;
            if (!_pathChecksInFlight.TryAdd(path, 0))
                continue;

            _ = ValidatePathAsync(path, entry.Type);
        }
    }

    private async Task ValidatePathAsync(string path, EntryType type)
    {
        var token = _disposeCts.Token;
        var gateEntered = false;
        try
        {
            await _pathCheckGate.WaitAsync(token).ConfigureAwait(false);
            gateEntered = true;

            // File/Directory.Exists 可能在断开的网络盘上阻塞，必须与 UI 和鼠标钩子线程隔离。
            var exists = await Task.Run(
                () => type == EntryType.Folder ? Directory.Exists(path) : File.Exists(path),
                CancellationToken.None).ConfigureAwait(false);

            if (token.IsCancellationRequested)
                return;

            var previouslyExisted = !_pathExistsCache.TryGetValue(path, out var previous) || previous.Exists;
            _pathExistsCache[path] = new PathStatus(exists, DateTime.UtcNow);
            if (previouslyExisted == exists || IsDisposed || !IsHandleCreated)
                return;

            try
            {
                BeginInvoke(() => ApplyPathStatus(path, exists));
            }
            catch (InvalidOperationException)
            {
                // 窗口正在销毁，无需再更新颜色。
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (gateEntered)
                _pathCheckGate.Release();
            _pathChecksInFlight.TryRemove(path, out _);
        }
    }

    private void ApplyPathStatus(string path, bool exists)
    {
        if (IsDisposed)
            return;

        foreach (ListViewItem item in _listView.Items)
        {
            if (item.Tag is QuickEntry entry
                && entry.Type is EntryType.Folder or EntryType.File
                && string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                item.ForeColor = exists ? _listView.ForeColor : Color.Red;
            }
        }
    }

    private void OnListItemDrag(object? sender, ItemDragEventArgs e)
    {
        if (e.Item is not ListViewItem { Tag: QuickEntry entry })
            return;

        // 内置动态条目固定置顶，不可拖拽排序
        if (DynamicTextEntries.IsDynamic(entry) || !CanReorderEntries())
            return;

        var data = new DataObject();
        data.SetData(EntryReorderDataFormat, entry.Id);
        _justFinishedDrag = true;
        _dragInsertIndex = -1;
        SuspendAutoHide();
        try
        {
            _listView.DoDragDrop(data, DragDropEffects.Move);
        }
        finally
        {
            ResumeAutoHide();
            _dragInsertIndex = -1;
            _listView.Invalidate();
        }
    }

    private bool CanReorderEntries()
        => _activeTab is not (TabKind.ClipboardHistory or TabKind.RecentItems);

    private static bool HasEntryReorderData(IDataObject? data)
        => data?.GetDataPresent(EntryReorderDataFormat) == true;

    private static string? GetEntryReorderId(IDataObject? data)
        => data?.GetData(EntryReorderDataFormat) as string;

    private bool TryReorderEntryFromDrop(DragEventArgs e)
    {
        var draggedId = GetEntryReorderId(e.Data);
        if (string.IsNullOrWhiteSpace(draggedId)
            || DynamicTextEntries.IsDynamic(draggedId)
            || !CanReorderEntries())
            return false;

        var scopeEntries = GetDisplayedEntries().ToList();
        var oldIndex = scopeEntries.FindIndex(entry => string.Equals(entry.Id, draggedId, StringComparison.OrdinalIgnoreCase));
        if (oldIndex < 0)
            return false;

        var clientPoint = _listView.PointToClient(new Point(e.X, e.Y));
        var targetItem = _listView.GetItemAt(clientPoint.X, clientPoint.Y);
        var insertIndex = scopeEntries.Count;

        if (targetItem?.Tag is QuickEntry targetEntry)
        {
            // 动态项固定置顶；拖到其上视为插到用户列表最前
            if (DynamicTextEntries.IsDynamic(targetEntry))
            {
                insertIndex = 0;
            }
            else
            {
                insertIndex = scopeEntries.FindIndex(entry => string.Equals(entry.Id, targetEntry.Id, StringComparison.OrdinalIgnoreCase));
                if (insertIndex < 0)
                    insertIndex = scopeEntries.Count;
                else if (clientPoint.Y > targetItem.Bounds.Top + targetItem.Bounds.Height / 2)
                    insertIndex++;
            }
        }

        var draggedEntry = scopeEntries[oldIndex];
        scopeEntries.RemoveAt(oldIndex);
        if (insertIndex > oldIndex)
            insertIndex--;

        insertIndex = Math.Clamp(insertIndex, 0, scopeEntries.Count);
        scopeEntries.Insert(insertIndex, draggedEntry);

        // 排序只针对用户条目；动态项不写入 config
        var fullCategoryEntries = GetEntriesForActiveTab()
            .Where(e => !DynamicTextEntries.IsDynamic(e))
            .OrderBy(e => e.SortOrder)
            .ThenBy(e => e.AddedAt)
            .ToList();

        var userScope = scopeEntries.Where(e => !DynamicTextEntries.IsDynamic(e)).ToList();
        var orderedEntries = string.Equals(_activeGroup, AllGroupsLabel, StringComparison.OrdinalIgnoreCase)
            ? userScope
            : MergeReorderedGroupEntries(fullCategoryEntries, userScope);

        _configManager.ReorderEntries(orderedEntries.Select(entry => entry.Id));
        RefreshList();
        SelectEntryById(draggedId);
        ShowToast("已调整顺序");
        return true;
    }

    private IEnumerable<QuickEntry> GetDisplayedEntries()
    {
        var entries = GetEntriesForActiveTab()
            .OrderBy(e => e.SortOrder)
            .ThenBy(e => e.AddedAt);

        if (string.Equals(_activeGroup, AllGroupsLabel, StringComparison.OrdinalIgnoreCase))
            return entries.ToList();

        return entries
            .Where(IsEntryInActiveGroup)
            .ToList();
    }

    private List<QuickEntry> MergeReorderedGroupEntries(List<QuickEntry> fullCategoryEntries, List<QuickEntry> reorderedGroupEntries)
    {
        var groupQueue = new Queue<QuickEntry>(reorderedGroupEntries);
        var merged = new List<QuickEntry>(fullCategoryEntries.Count);

        foreach (var entry in fullCategoryEntries)
            merged.Add(IsEntryInActiveGroup(entry) ? groupQueue.Dequeue() : entry);

        return merged;
    }

    private bool IsEntryInActiveGroup(QuickEntry entry)
        => string.Equals(NormalizeGroupName(entry.Group), _activeGroup, StringComparison.OrdinalIgnoreCase);

    public void ShowAtGesturePoint(Point screenPt, IntPtr sourceWindow = default)
    {
        PrepareAtGesturePoint(screenPt, sourceWindow);
        if (MiddleClickHost == null) PopupMotion.SlideIn(this, direction: +1);
        Show();
    }

    internal void PrepareAtGesturePoint(Point screenPt, IntPtr sourceWindow = default)
    {
        CaptureDeliveryTarget(sourceWindow);
        if (_configManager.Config.RememberLastView)
            RestoreRememberedView();
        else
        {
            _activeTab = TabKind.Folders;
            _activeGroup = AllGroupsLabel;
        }
        _searchBox.Clear();
        SetSearchExpanded(MiddleClickHost != null);
        ApplyTabStyles();
        UpdateSearchPlaceholder();

        var screen = Screen.FromPoint(screenPt);
        PrepareTargetScreen(screen);
        RefreshListForOpening();
        PersistCurrentView();
        if (MiddleClickHost != null) return; // The group places both panels together.

        var workingArea = screen.WorkingArea;
        var popupMargin = UiScaleHelper.Scale(this, 8);
        var listAnchorOffsetY = _searchPanel.Height + _separatorPanel.Height + popupMargin;
        int x = Math.Max(workingArea.Left + popupMargin, Math.Min(screenPt.X - popupMargin, workingArea.Right - Width - popupMargin));
        int y = Math.Max(workingArea.Top + popupMargin, Math.Min(screenPt.Y - listAnchorOffsetY, workingArea.Bottom - Height - popupMargin));
        Location = new Point(x, y);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>右滑松手后停留，条目统一由左键点击或 Enter 执行。</summary>
    public void EnterInteractiveMode()
    {
        if (!Visible || IsDisposed)
            return;

        SuspendAutoHide();
        try
        {
            WindowActivator.TryForceForeground(Handle);
            if (_isSearchExpanded)
                _searchBox.Focus();
            else
                _listView.Focus();
        }
        finally
        {
            ResumeAutoHide();
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            ShowFileSearch?.Invoke();
            return true;
        }
        if (keyData == Keys.Escape)
        {
            Hide();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void EnsurePopupSizeForScreen(Screen screen)
    {
        // 按目标显示器（而非窗口当前所在显示器）的 DPI 计算：跨屏呼出时窗口可能还没搬过去。
        var dpi = UiScaleHelper.GetDpiForScreen(screen);
        int S(int logical) => UiScaleHelper.Scale(logical, dpi);
        Size ScaleSize(Size logical) => new(S(logical.Width), S(logical.Height));

        var margin = S(8);
        var preferred = ScaleSize(GetPreferredPopupLogicalSize());
        Size = _middleClickViewport ?? PopupScreenLayout.Fit(preferred,
            new Size(screen.WorkingArea.Width - margin * 2, screen.WorkingArea.Height - margin * 2));
    }

    private Size GetPreferredPopupLogicalSize()
        => _isSearchExpanded
            ? ExpandedPopupLogicalSize
            : new Size(ExpandedPopupLogicalSize.Width, ExpandedPopupLogicalSize.Height - CollapsedPopupHeightDeltaLogical);

    private void ClampToWorkingArea(Rectangle workingArea)
    {
        var margin = UiScaleHelper.Scale(this, 8);
        int x = Math.Max(workingArea.Left + margin, Math.Min(Left, workingArea.Right - Width - margin));
        int y = Math.Max(workingArea.Top + margin, Math.Min(Top, workingArea.Bottom - Height - margin));
        Location = new Point(x, y);
    }

    private void PositionNearTray()
    {
        // 用本次呼出的目标屏，而不是固定主屏：多显示器下分辨率/工作区各不相同。
        var target = _targetScreen ?? GetTrayScreen();
        var workingArea = target.WorkingArea;
        var taskbarOnBottom = workingArea.Bottom < target.Bounds.Bottom;
        var margin = UiScaleHelper.Scale(this, 8);

        int x = workingArea.Right - Width - margin;
        int y = taskbarOnBottom
            ? workingArea.Bottom - Height - margin
            : workingArea.Top + margin;

        Location = new Point(
            Math.Max(workingArea.Left + margin, x),
            Math.Max(workingArea.Top + margin, y));
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (sender == _listView && HasEntryReorderData(e.Data) && CanReorderEntries())
            e.Effect = DragDropEffects.Move;
        else if (_activeTab is TabKind.Folders or TabKind.Files && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Link;
        else
            e.Effect = DragDropEffects.None;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (sender == _listView && HasEntryReorderData(e.Data) && CanReorderEntries())
        {
            e.Effect = DragDropEffects.Move;
            UpdateDragInsertIndex(e);
        }
        else if (_activeTab is TabKind.Folders or TabKind.Files && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Link;
        else
            e.Effect = DragDropEffects.None;
    }

    private void OnDragLeave(object? sender, EventArgs e)
    {
        if (_dragInsertIndex >= 0)
        {
            _dragInsertIndex = -1;
            _listView.Invalidate();
        }
    }

    private void UpdateDragInsertIndex(DragEventArgs e)
    {
        var clientPoint = _listView.PointToClient(new Point(e.X, e.Y));
        var targetItem = _listView.GetItemAt(clientPoint.X, clientPoint.Y);
        int newIndex;

        if (targetItem != null)
        {
            newIndex = targetItem.Index;
            if (clientPoint.Y > targetItem.Bounds.Top + targetItem.Bounds.Height / 2)
                newIndex++;
        }
        else if (_listView.Items.Count > 0 && clientPoint.Y > _listView.Items[_listView.Items.Count - 1].Bounds.Bottom)
        {
            // 鼠标在所有条目下方→插入到末尾
            newIndex = _listView.Items.Count;
        }
        else
        {
            newIndex = -1;
        }

        if (newIndex != _dragInsertIndex)
        {
            _dragInsertIndex = newIndex;
            _listView.Invalidate();
        }
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (sender == _listView && HasEntryReorderData(e.Data))
        {
            TryReorderEntryFromDrop(e);
            return;
        }

        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var path in files)
                AddPathEntry(path);
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            // 注意：不要在此处加 WS_EX_COMPOSITED（0x02000000）。它会继承到所有子控件，
            // 与 OwnerDraw 的 BufferedListView / Label 命中检测不兼容，会让右滑松手打不开
            // 文件夹/文件（HitTest/GetItemAt 返回 null）。BufferedListView 自身已开双缓冲。
            return cp;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        using var pen = new Pen(UiTheme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        var release = disposing && !IsDisposed;
        if (release)
        {
            WindowsRecentItemsService.Changed -= OnRecentItemsChanged;
            if (_clipboardHistory != null)
                _clipboardHistory.Changed -= OnClipboardHistoryChanged;
            _disposeCts.Cancel();
            _iconLoader.Dispose();
            _debounceTimer.Dispose();
            _toastTimer.Dispose();
            _toolTip.Dispose();
            DisposeRenderedIcons();
            foreach (var image in _iconImages.Values)
                image?.Dispose();
            _iconImages.Clear();
            _webEntryImage?.Dispose();
            _faviconService.Dispose();
            _disposeCts.Dispose();
        }

        base.Dispose(disposing);

        if (release)
            _imageList.Dispose();
    }

    /// <summary>标签 / 分组按钮：当前项在外侧画一条主色指示条（标签在左、分组在右）。</summary>
    private sealed class CategoryLabel : Label
    {
        private bool _active;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IndicatorOnRight { get; init; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Active
        {
            get => _active;
            set
            {
                if (_active == value)
                    return;
                _active = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!_active)
                return;

            var barWidth = Math.Max(2, UiScaleHelper.Scale(this, 3));
            var x = IndicatorOnRight ? ClientSize.Width - barWidth : 0;
            using var brush = new SolidBrush(UiTheme.Accent);
            e.Graphics.FillRectangle(brush, x, 0, barWidth, ClientSize.Height);
        }
    }
}
