namespace Quickstart.UI;

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Quickstart.Core;
using Quickstart.Utils;

/// <summary>
/// 左滑动作面板（方案 A · 三区分层无重复）：
/// - 顶栏：标题 + 统一矢量设置/关闭按钮；
/// - 上栏：3 个高频系统工具横向大卡片热区（粘贴纯文本 / 截图 OCR / Everything）；
/// - 下栏：左「AI 提问」（带星标与 AI/网页↗ 微标） / 右「网页查询」（带网站 Favicon 或首字圆标）。
/// 完整保留「按住右键拖到动作上松手直达」的极速手势交互。
/// </summary>
internal sealed class AiActionPickerPopup : Form
{
    private const string PromptHeader = "AI 提问";
    private const string WebHeader = "网页查询";

    private const int PreferredWidth = 560;
    private const int CompactWidth = 360;
    private const int MaxWidth = 680;
    private const int MinHeight = 160;
    private const int MaxHeight = 640;
    private const int TopBarLogicalHeight = 30;
    private const int TopBarBottomGap = 6;
    private const int QuickToolsRowLogicalHeight = 48;
    private const int GroupHeaderLogicalHeight = 26;
    private const int RowLogicalHeight = 34;
    private const int SkillRowLogicalHeight = 44;
    private const int RowGap = 2;
    private const int RootPadding = 10;
    private const int ContentBottomSlack = 18;
    private const int ChromeLogical = 8;
    private const int ListBottomPadding = 6;
    private const int FooterLogicalHeight = 24;
    private const string GestureHint = "拖到动作上松手直达 · 空白处松手停靠";
    private const string InteractiveHint = "↑↓←→ 选择 · Enter 执行 · 1-3 工具 · Esc 关闭";

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    private static readonly Regex SiteOperatorRegex = new(@"(?:^|[+\s])site(?:%3A|:)([a-zA-Z0-9.-]+\.[a-zA-Z]{2,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ConfigManager _configManager;
    private readonly FaviconService _faviconService = new();
    private readonly TableLayoutPanel _root;
    private readonly Panel _topBar;
    private readonly Panel _quickToolsHost;
    private readonly TableLayoutPanel _quickToolsGrid;
    private readonly TableLayoutPanel _content;
    private readonly Panel _columnDivider;
    private readonly Panel _promptHeaderPanel;
    private readonly Label _promptHeaderLabel;
    private readonly Panel _webHeaderPanel;
    private readonly Label _webHeaderLabel;
    private readonly FlowLayoutPanel _promptList;
    private readonly FlowLayoutPanel _webList;
    private readonly Label _footerHint;
    private readonly ToolTip _toolTips = new();
    private readonly List<ActionControlBase> _allItems = [];
    private readonly List<QuickToolCardControl> _quickTools = [];
    private readonly List<ActionItemControl> _promptItems = [];
    private readonly List<ActionItemControl> _webItems = [];
    private readonly List<Control> _dragHandles = [];

    private string? _actionsSignature;
    private ActionControlBase? _lastHighlighted;
    private Size _lastPopupSize;
    private int _lastPopupDpi;

    private bool _gestureMode = true;
    private bool _showWithoutActivation = true;
    private bool _suppressAutoHide;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Form? MiddleClickHost { get; set; }
    private Size? _middleClickViewport;

    internal void FitMiddleClickPanel(Size? viewport)
    {
        if (_middleClickViewport == viewport) return;
        _middleClickViewport = viewport;
        _lastPopupSize = Size.Empty;
        _footerHint.Visible = viewport == null;
        _root.RowStyles[3].Height = viewport == null ? UiScaleHelper.Scale(this, FooterLogicalHeight) : 0;
        EnsurePopupSizeForScreen(Screen.FromHandle(Handle));
    }

    public event Action<AiActionSelection, Point>? ActionSelected;
    public event Action? ShowSettings;

    public AiActionPickerPopup(ConfigManager configManager)
    {
        _configManager = configManager;

        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        Padding = new Padding(1);
        SetStyle(
            ControlStyles.ResizeRedraw
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint,
            true);
        DoubleBuffered = true;
        FormStyler.ApplyPopupFrame(this);
        FormStyler.DisablePopupTransitions(this);

        var border = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(1),
            BackColor = UiTheme.Card
        };

        _root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            ColumnCount = 1,
            RowCount = 4,
            Padding = UiScaleHelper.ScalePadding(this, new Padding(RootPadding, RootPadding - 2, RootPadding, RootPadding - 2)),
            Margin = Padding.Empty
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiScaleHelper.Scale(this, TopBarLogicalHeight + TopBarBottomGap)));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiScaleHelper.Scale(this, QuickToolsRowLogicalHeight)));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiScaleHelper.Scale(this, FooterLogicalHeight)));

        // ── 1. 顶栏：标题 + 设置/关闭矢量按钮 ───────────────────────────
        _topBar = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(0, 0, 0, UiScaleHelper.Scale(this, TopBarBottomGap))
        };
        var topDivider = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 1,
            BackColor = UiTheme.BorderSubtle
        };
        var titleLabel = new Label
        {
            Text = "快捷动作",
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = UiTheme.CreateWindowTitleFont(),
            ForeColor = UiTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        var closeButton = CreateCloseButton();
        closeButton.Dock = DockStyle.Right;
        closeButton.Width = UiScaleHelper.Scale(this, UiTheme.TitleButtonWidth);
        closeButton.Height = UiScaleHelper.Scale(this, UiTheme.TitleButtonHeight);

        var settingsButton = CreateSettingsButton();
        settingsButton.Dock = DockStyle.Right;
        settingsButton.Width = UiScaleHelper.Scale(this, UiTheme.TitleButtonWidth);
        settingsButton.Height = UiScaleHelper.Scale(this, UiTheme.TitleButtonHeight);

        _topBar.Controls.Add(titleLabel);
        _topBar.Controls.Add(settingsButton);
        _topBar.Controls.Add(closeButton);
        _topBar.Controls.Add(topDivider);
        _root.Controls.Add(_topBar, 0, 0);
        InstallTitleDragHandlers(_topBar, titleLabel, _root, border, this);

        // ── 2. 中栏：高频系统工具横向大卡片 ─────────────────────────────
        _quickToolsHost = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(0, UiScaleHelper.Scale(this, 6), 0, UiScaleHelper.Scale(this, 6))
        };
        var quickDivider = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 1,
            BackColor = UiTheme.BorderSubtle
        };
        _quickToolsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Card
        };
        _quickToolsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _quickToolsHost.Controls.Add(_quickToolsGrid);
        _quickToolsHost.Controls.Add(quickDivider);
        _root.Controls.Add(_quickToolsHost, 0, 1);
        InstallTitleDragHandlers(_quickToolsHost, _quickToolsGrid);

        // ── 3. 下栏：左 AI 提问 / 右 网页查询 对称双栏 ──────────────────
        _content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            Margin = new Padding(0, UiScaleHelper.Scale(this, 4), 0, 0),
            Padding = Padding.Empty,
            BackColor = UiTheme.Card
        };
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScaleHelper.Scale(this, 15)));
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _content.RowStyles.Add(new RowStyle(SizeType.Absolute, UiScaleHelper.Scale(this, GroupHeaderLogicalHeight)));
        _content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _root.Controls.Add(_content, 0, 2);

        _columnDivider = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = UiTheme.Card
        };
        _columnDivider.Paint += (_, e) =>
        {
            var x = _columnDivider.Width / 2;
            using var pen = new Pen(UiTheme.BorderSubtle);
            e.Graphics.DrawLine(pen, x, UiScaleHelper.Scale(this, 4), x, Math.Max(0, _columnDivider.Height - UiScaleHelper.Scale(this, 6)));
        };
        _content.Controls.Add(_columnDivider, 1, 0);
        _content.SetRowSpan(_columnDivider, 2);

        (_promptHeaderPanel, _promptHeaderLabel) = CreateGroupHeader(PromptHeader, "带入选区");
        (_webHeaderPanel, _webHeaderLabel) = CreateGroupHeader(WebHeader, "查选区");
        _content.Controls.Add(_promptHeaderPanel, 0, 0);
        _content.Controls.Add(_webHeaderPanel, 2, 0);
        InstallTitleDragHandlers(_promptHeaderPanel, _promptHeaderLabel, _webHeaderPanel, _webHeaderLabel, _content, _columnDivider);

        _promptList = CreateListPanel();
        _webList = CreateListPanel();
        _promptList.ClientSizeChanged += (_, _) => SyncListItemWidths(_promptList, _promptItems);
        _webList.ClientSizeChanged += (_, _) => SyncListItemWidths(_webList, _webItems);
        _content.Controls.Add(_promptList, 0, 1);
        _content.Controls.Add(_webList, 2, 1);
        InstallTitleDragHandlers(_promptList, _webList);

        // ── 4. 极简底栏提示 ─────────────────────────────────────────────
        _footerHint = new Label
        {
            Text = GestureHint,
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            Font = UiTheme.CreateFont(8.25f),
            ForeColor = UiTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        _root.Controls.Add(_footerHint, 0, 3);
        InstallTitleDragHandlers(_footerHint);

        border.Controls.Add(_root);
        Controls.Add(border);

        Deactivate += (_, _) =>
        {
            if (Visible && _interactiveDocked && !_suppressAutoHide && MiddleClickHost == null)
                Hide();
        };
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        UiScaleHelper.InvalidateDeviceDpiCache();
        base.OnDpiChanged(e);
        HandleDisplayEnvironmentChanged();
    }

    private void InvalidateScaledLayout()
    {
        if (IsDisposed) return;
        _lastPopupSize = Size.Empty;
        _lastPopupDpi = 0;
        if (!IsHandleCreated) return;
        _actionsSignature = null;
        RefreshActions();
    }

    public void HandleDisplayEnvironmentChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        InvalidateScaledLayout();
        if (!Visible) return;
        var screen = Screen.FromHandle(Handle);
        EnsurePopupSizeForScreen(screen);
        UiScaleHelper.MoveIntoWorkingArea(this, screen);
        Invalidate(true);
    }

    private bool _interactiveDocked => !_gestureMode;

    public bool HasActions => _allItems.Count > 0;

    public void ShowAtGesturePoint(Point screenPt)
    {
        PrepareAtGesturePoint(screenPt);
        if (!HasActions) return;
        if (MiddleClickHost == null) PopupMotion.SlideIn(this, direction: -1);
        if (!Visible) Show();
        HighlightAtScreenPoint(screenPt);
    }

    internal void PrepareAtGesturePoint(Point screenPt)
    {
        if (MiddleClickHost == null) FitMiddleClickPanel(null);
        SuspendLayout();
        try
        {
            RefreshActions();
            if (!HasActions) return;
            EnterGestureMode();
            var screen = Screen.FromPoint(screenPt);
            UiScaleHelper.MoveIntoWorkingArea(this, screen);
            EnsurePopupSizeForScreen(screen);
            if (MiddleClickHost != null) return;
            var workingArea = screen.WorkingArea;
            var margin = UiScaleHelper.Scale(this, 8);
            var x = Math.Max(workingArea.Left + margin, Math.Min(screenPt.X - Width + margin, workingArea.Right - Width - margin));
            var y = Math.Max(workingArea.Top + margin, Math.Min(screenPt.Y - (Height / 2), workingArea.Bottom - Height - margin));
            Location = new Point(x, y);
        }
        finally
        {
            ResumeLayout(performLayout: true);
            SyncListItemWidths(_promptList, _promptItems);
            SyncListItemWidths(_webList, _webItems);
        }
    }

    public void EnterInteractiveMode()
    {
        if (!Visible || IsDisposed) return;
        _gestureMode = false;
        _showWithoutActivation = false;
        ApplyNoActivateStyle(enabled: false);
        UpdateDragCursors();
        _footerHint.Text = InteractiveHint;
        if (_lastHighlighted == null)
            MoveKeyboardHighlight(_promptItems.FirstOrDefault() ?? (ActionControlBase?)_quickTools.FirstOrDefault() ?? _webItems.FirstOrDefault());

        if (MiddleClickHost != null) return;

        _suppressAutoHide = true;
        try
        {
            if (IsHandleCreated) WindowActivator.TryForceForeground(Handle);
            else { WindowActivator.ClaimForegroundRights(); Activate(); }
            if (!Focused) Focus();
        }
        finally
        {
            BeginInvoke(new Action(() =>
            {
                _suppressAutoHide = false;
                if (MiddleClickHost == null && Visible && !ContainsFocus && Form.ActiveForm != this)
                {
                    WindowActivator.TryForceForeground(Handle);
                    Focus();
                }
            }));
        }
    }

    protected override bool ShowWithoutActivation => _showWithoutActivation;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW;
            if (_showWithoutActivation) cp.ExStyle |= WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public void HighlightAtScreenPoint(Point screenPt)
    {
        if (!_gestureMode) return;
        var active = GetControlAtScreenPoint(screenPt);
        if (!ReferenceEquals(_lastHighlighted, active))
        {
            _lastHighlighted?.SetHighlighted(false);
            active?.SetHighlighted(true);
            _lastHighlighted = active;
        }
    }

    public AiActionSelection? TryReleaseAtScreenPoint(Point screenPt)
    {
        if (!Bounds.Contains(screenPt)) return null;
        var hit = GetControlAtScreenPoint(screenPt);
        if (hit == null) return null;
        _configManager.TouchAiAction(hit.Selection.RecentKey);
        Hide();
        return hit.Selection;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) EnterGestureMode();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        if (!_gestureMode && HandleNavigationKey(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Hide(); e.Handled = true; e.SuppressKeyPress = true; return; }
        base.OnKeyDown(e);
    }

    private void EnterGestureMode()
    {
        _gestureMode = true;
        _showWithoutActivation = true;
        ApplyNoActivateStyle(enabled: true);
        ClearHighlight();
        UpdateDragCursors();
        _footerHint.Text = GestureHint;
    }

    private void ClearHighlight()
    {
        _lastHighlighted?.SetHighlighted(false);
        _lastHighlighted = null;
    }

    private bool HandleNavigationKey(Keys keyData)
    {
        var toolShortcut = keyData switch
        {
            Keys.D1 or Keys.NumPad1 => 0,
            Keys.D2 or Keys.NumPad2 => 1,
            Keys.D3 or Keys.NumPad3 => 2,
            _ => -1
        };
        if (toolShortcut >= 0)
        {
            if (toolShortcut >= _quickTools.Count) return false;
            var card = _quickTools[toolShortcut];
            RaiseActionSelected(card.Selection, card.PointToScreen(new Point(card.Width / 2, card.Height / 2)));
            return true;
        }

        if (keyData == Keys.Enter)
        {
            if (_lastHighlighted == null) return false;
            var target = _lastHighlighted;
            RaiseActionSelected(target.Selection, target.PointToScreen(new Point(target.Width / 2, target.Height / 2)));
            return true;
        }

        if (keyData is not (Keys.Up or Keys.Down or Keys.Left or Keys.Right)) return false;

        if (_lastHighlighted is QuickToolCardControl currentTool)
        {
            var idx = _quickTools.IndexOf(currentTool);
            ActionControlBase? next = keyData switch
            {
                Keys.Left => _quickTools[Math.Max(0, idx - 1)],
                Keys.Right => _quickTools[Math.Min(_quickTools.Count - 1, idx + 1)],
                Keys.Down => (idx >= _quickTools.Count - 1 && _webItems.Count > 0 ? (ActionControlBase?)_webItems[0] : _promptItems.FirstOrDefault() ?? (ActionControlBase?)_webItems.FirstOrDefault()) ?? currentTool,
                _ => currentTool
            };
            MoveKeyboardHighlight(next);
            return true;
        }

        var inWeb = _lastHighlighted is ActionItemControl item && _webItems.Contains(item);
        var column = inWeb ? _webItems : _promptItems;
        if (column.Count == 0) column = _promptItems.Count > 0 ? _promptItems : _webItems;
        var rowIndex = _lastHighlighted is ActionItemControl row ? column.IndexOf(row) : -1;

        ActionControlBase? nextItem = keyData switch
        {
            Keys.Up when rowIndex <= 0 && _quickTools.Count > 0 => _quickTools[inWeb ? _quickTools.Count - 1 : 0],
            Keys.Up when column.Count > 0 => column[Math.Max(0, rowIndex - 1)],
            Keys.Down when column.Count > 0 => column[Math.Min(column.Count - 1, rowIndex + 1)],
            Keys.Left when inWeb && _promptItems.Count > 0 => _promptItems[Math.Clamp(rowIndex, 0, _promptItems.Count - 1)],
            Keys.Right when !inWeb && _webItems.Count > 0 => _webItems[Math.Clamp(rowIndex, 0, _webItems.Count - 1)],
            _ => _lastHighlighted ?? (ActionControlBase?)column.FirstOrDefault() ?? _quickTools.FirstOrDefault()
        };
        MoveKeyboardHighlight(nextItem);
        return true;
    }

    private void MoveKeyboardHighlight(ActionControlBase? target)
    {
        if (ReferenceEquals(_lastHighlighted, target)) return;
        _lastHighlighted?.SetHighlighted(false);
        _lastHighlighted = target;
        if (target == null) return;
        target.SetHighlighted(true);
        if (target.Parent is ScrollableControl list)
            list.ScrollControlIntoView(target);
    }

    private void ApplyNoActivateStyle(bool enabled)
    {
        if (!IsHandleCreated) return;
        var ex = GetWindowLong(Handle, GWL_EXSTYLE);
        var next = enabled ? ex | WS_EX_NOACTIVATE : ex & ~WS_EX_NOACTIVATE;
        if (next != ex) SetWindowLong(Handle, GWL_EXSTYLE, next);
    }

    private void RefreshActions()
    {
        var config = _configManager.Config.Ai;
        var signature = BuildActionsSignature();
        if (string.Equals(_actionsSignature, signature, StringComparison.Ordinal) && _allItems.Count > 0)
            return;

        ClearHighlight();
        _quickToolsGrid.SuspendLayout();
        _promptList.SuspendLayout();
        _webList.SuspendLayout();
        DisposeChildControls(_quickToolsGrid);
        DisposeChildControls(_promptList);
        DisposeChildControls(_webList);
        _allItems.Clear();
        _quickTools.Clear();
        _promptItems.Clear();
        _webItems.Clear();
        try
        {
            // 1. 上栏高频系统工具（横向均分）
            var systemTools = new List<AiActionSelection>
            {
                new() { Kind = AiActionKind.PlainTextPaste, Id = "plain-text-paste", Name = "粘贴为纯文本" }
            };
            if (_configManager.Config.Ocr?.Enabled != false)
                systemTools.Add(new() { Kind = AiActionKind.ScreenshotOcr, Id = "screenshot-ocr", Name = "截图 OCR" });
            systemTools.Add(new() { Kind = AiActionKind.EverythingSearch, Id = "everything-search", Name = "Everything 搜索" });

            _quickToolsGrid.ColumnCount = systemTools.Count;
            _quickToolsGrid.ColumnStyles.Clear();
            var pct = 100f / Math.Max(1, systemTools.Count);
            var gap = UiScaleHelper.Scale(this, 6);
            for (var i = 0; i < systemTools.Count; i++)
            {
                _quickToolsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, pct));
                var sel = systemTools[i];
                var card = new QuickToolCardControl(sel)
                {
                    Dock = DockStyle.Fill,
                    Margin = new Padding(i == 0 ? 0 : gap / 2, 0, i == systemTools.Count - 1 ? 0 : gap / 2, 0)
                };
                WireActionControl(card);
                _quickTools.Add(card);
                _allItems.Add(card);
                _quickToolsGrid.Controls.Add(card, i, 0);
            }

            // 2. 左栏 AI 提问
            foreach (var prompt in config.PromptPresets)
            {
                var sel = new AiActionSelection
                {
                    Kind = AiActionKind.Prompt,
                    Id = prompt.Id,
                    Name = prompt.Name,
                    IsWebPrompt = prompt.Target == AiPromptTarget.Web
                };
                var item = CreateActionRow(_promptList, sel);
                _promptItems.Add(item);
            }

            // 3. 右栏 网页查询（带 Favicon）
            foreach (var tool in _configManager.Config.WebSearchTools.Where(t => t.Enabled))
            {
                if (string.IsNullOrWhiteSpace(tool.Name) || string.IsNullOrWhiteSpace(tool.UrlTemplate))
                    continue;
                var sel = new AiActionSelection
                {
                    Kind = AiActionKind.WebSearch,
                    Id = tool.Id,
                    Name = tool.Name,
                    UrlTemplate = tool.UrlTemplate
                };
                var item = CreateActionRow(_webList, sel);
                _webItems.Add(item);
                LoadWebFavicon(item, tool.UrlTemplate);
            }

            _promptHeaderLabel.Text = _promptItems.Count > 0 ? $"{PromptHeader} · {_promptItems.Count}" : PromptHeader;
            _webHeaderLabel.Text = _webItems.Count > 0 ? $"{WebHeader} · {_webItems.Count}" : WebHeader;

            var showPrompt = _promptItems.Count > 0;
            var showWeb = _webItems.Count > 0;
            _promptHeaderPanel.Visible = _promptList.Visible = showPrompt;
            _webHeaderPanel.Visible = _webList.Visible = showWeb;
            _columnDivider.Visible = showPrompt && showWeb;
            _content.Visible = showPrompt || showWeb;
            _content.ColumnStyles[0].SizeType = showPrompt ? SizeType.Percent : SizeType.Absolute;
            _content.ColumnStyles[0].Width = showPrompt ? 50 : 0;
            _content.ColumnStyles[1].SizeType = SizeType.Absolute;
            _content.ColumnStyles[1].Width = (showPrompt && showWeb) ? UiScaleHelper.Scale(this, 15) : 0;
            _content.ColumnStyles[2].SizeType = showWeb ? SizeType.Percent : SizeType.Absolute;
            _content.ColumnStyles[2].Width = showWeb ? 50 : 0;

            _actionsSignature = signature;
            _lastPopupSize = Size.Empty;
            _lastPopupDpi = 0;
        }
        finally
        {
            _quickToolsGrid.ResumeLayout(performLayout: true);
            _promptList.ResumeLayout(performLayout: true);
            _webList.ResumeLayout(performLayout: true);
        }
    }

    private void LoadWebFavicon(ActionItemControl item, string urlTemplate)
    {
        var iconUrl = ResolveFaviconUrl(urlTemplate);
        if (string.IsNullOrEmpty(iconUrl)) return;
        var cached = _faviconService.TryGetMemoryCached(iconUrl);
        if (cached != null) { item.SetFavicon(cached); return; }
        if (_faviconService.IsKnownMiss(iconUrl)) return;
        _ = LoadWebFaviconAsync(item, iconUrl);
    }

    private async Task LoadWebFaviconAsync(ActionItemControl item, string iconUrl)
    {
        try
        {
            var img = await _faviconService.GetFaviconAsync(iconUrl);
            if (img == null || IsDisposed || item.IsDisposed) return;
            if (InvokeRequired) BeginInvoke(() => { if (!item.IsDisposed) item.SetFavicon(img); });
            else item.SetFavicon(img);
        }
        catch { /* 抓取失败自动保留清爽的首字圆标 */ }
    }

    private static string ResolveFaviconUrl(string urlTemplate)
    {
        // 如果模板是类似 google.com/search?q=site:ccgp.gov.cn+{query}，优先取 site: 指定的真实目标站图标。
        var match = SiteOperatorRegex.Match(urlTemplate);
        if (match.Success)
            return "https://" + match.Groups[1].Value;
        var clean = urlTemplate.Replace("{query}", "test", StringComparison.OrdinalIgnoreCase);
        return Uri.TryCreate(clean, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Host}/" : "";
    }

    private string BuildActionsSignature()
    {
        var cfg = _configManager.Config;
        var ocr = cfg.Ocr?.Enabled != false ? "1" : "0";
        var sb = new System.Text.StringBuilder(160);
        sb.Append("ocr=").Append(ocr).Append('|');
        foreach (var p in cfg.Ai.PromptPresets)
            sb.Append("P:").Append(p.Id).Append(':').Append(p.Name).Append(':').Append((int)p.Target).Append(';');
        sb.Append("T:plain;T:ocr;T:everything;");
        foreach (var tool in cfg.WebSearchTools.Where(t => t.Enabled))
            sb.Append("W:").Append(tool.Id).Append(':').Append(tool.Name).Append(':').Append(tool.UrlTemplate).Append(';');
        return sb.ToString();
    }

    private ActionItemControl CreateActionRow(FlowLayoutPanel host, AiActionSelection selection)
    {
        var rowH = selection.IsSkill ? SkillRowLogicalHeight : RowLogicalHeight;
        var item = new ActionItemControl(selection)
        {
            Width = Math.Max(UiScaleHelper.Scale(this, 140), host.ClientSize.Width - UiScaleHelper.Scale(this, 4)),
            Height = UiScaleHelper.Scale(this, rowH),
            Margin = new Padding(0, 0, 0, UiScaleHelper.Scale(this, RowGap))
        };
        WireActionControl(item);
        _allItems.Add(item);
        host.Controls.Add(item);
        return item;
    }

    private void WireActionControl(ActionControlBase control)
    {
        control.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            RaiseActionSelected(control.Selection, control.PointToScreen(e.Location));
        };
        control.MouseEnter += (_, _) =>
        {
            if (!_gestureMode) MoveKeyboardHighlight(control);
        };
    }

    private void RaiseActionSelected(AiActionSelection selection, Point screenPoint)
    {
        _configManager.TouchAiAction(selection.RecentKey);
        Hide();
        ActionSelected?.Invoke(selection, screenPoint);
    }

    private ActionControlBase? GetControlAtScreenPoint(Point screenPt)
    {
        if (_allItems.Count == 0) return null;

        if (_quickToolsGrid.IsHandleCreated
            && _quickToolsGrid.RectangleToScreen(_quickToolsGrid.ClientRectangle).Contains(screenPt))
        {
            foreach (var card in _quickTools)
                if (card.Visible && card.RectangleToScreen(card.ClientRectangle).Contains(screenPt))
                    return card;
        }

        if (_promptList.Visible && _promptList.IsHandleCreated
            && _promptList.RectangleToScreen(_promptList.ClientRectangle).Contains(screenPt))
        {
            foreach (var item in _promptItems)
                if (item.RectangleToScreen(item.ClientRectangle).Contains(screenPt))
                    return item;
        }

        if (_webList.Visible && _webList.IsHandleCreated
            && _webList.RectangleToScreen(_webList.ClientRectangle).Contains(screenPt))
        {
            foreach (var item in _webItems)
                if (item.RectangleToScreen(item.ClientRectangle).Contains(screenPt))
                    return item;
        }

        return null;
    }

    private void EnsurePopupSizeForScreen(Screen screen)
    {
        var dpi = UiScaleHelper.GetDpi(this);
        int S(int logical) => UiScaleHelper.Scale(logical, dpi);

        var hasBothColumns = _promptItems.Count > 0 && _webItems.Count > 0;
        var neededColPx = EstimateNeededColumnWidthPx(dpi);
        var autoContentW = hasBothColumns
            ? neededColPx * 2 + S(RootPadding * 2 + 15 + ChromeLogical + 8)
            : neededColPx + S(RootPadding * 2 + ChromeLogical + 8);
        var baseLogicalW = hasBothColumns ? PreferredWidth : Math.Max(CompactWidth, _quickTools.Count * 145 + RootPadding * 2);
        var margin = S(8);
        var maxFormW = Math.Max(1, screen.WorkingArea.Width - margin * 2);
        var maxFormH = Math.Max(1, screen.WorkingArea.Height - margin * 2);

        var hasContent = _promptItems.Count > 0 || _webItems.Count > 0;
        var listContentPx = hasContent
            ? Math.Max(MeasureListContentHeight(_promptItems, _promptList), MeasureListContentHeight(_webItems, _webList))
            : 0;
        if (hasContent && listContentPx <= 0)
        {
            var rows = Math.Max(1, Math.Max(_promptItems.Count, _webItems.Count));
            listContentPx = rows * S(RowLogicalHeight) + Math.Max(0, rows - 1) * S(RowGap) + S(ListBottomPadding);
        }

        var neededHeight =
            S(TopBarLogicalHeight + TopBarBottomGap)
            + S(QuickToolsRowLogicalHeight)
            + (hasContent ? S(GroupHeaderLogicalHeight) + listContentPx + S(4) : 0)
            + (_footerHint.Visible ? S(FooterLogicalHeight) : 0)
            + S(RootPadding) * 2
            + S(ContentBottomSlack)
            + S(ChromeLogical);

        var finalW = Math.Min(Math.Min(Math.Max(S(baseLogicalW), autoContentW), S(MaxWidth)), maxFormW);
        var finalH = Math.Clamp(neededHeight, Math.Min(S(MinHeight), maxFormH), Math.Min(S(MaxHeight), maxFormH));
        if (_middleClickViewport is { } viewport)
            (finalW, finalH) = (viewport.Width, viewport.Height);
        var finalSize = new Size(finalW, finalH);

        if (finalSize == _lastPopupSize && dpi == _lastPopupDpi && Size == finalSize)
        {
            SyncListItemWidths(_promptList, _promptItems);
            SyncListItemWidths(_webList, _webItems);
            return;
        }

        Size = finalSize;
        PerformLayout();
        _root.PerformLayout();
        _quickToolsGrid.PerformLayout();
        _promptList.PerformLayout();
        _webList.PerformLayout();

        SyncListItemWidths(_promptList, _promptItems);
        SyncListItemWidths(_webList, _webItems);

        ApplyListScrollMetrics(_promptList, _promptItems);
        ApplyListScrollMetrics(_webList, _webItems);
        _lastPopupSize = finalSize;
        _lastPopupDpi = dpi;
    }

    private int EstimateNeededColumnWidthPx(int dpi)
    {
        int S(int logical) => UiScaleHelper.Scale(logical, dpi);
        var maxNeeded = S(220);
        using var g = CreateGraphics();
        foreach (var item in _promptItems.Concat(_webItems))
        {
            var textW = TextRenderer.MeasureText(g, item.Selection.Name, item.Font,
                new Size(int.MaxValue, S(RowLogicalHeight)),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            var badgeExtra = item.Selection.IsPrompt ? S(52) : S(8);
            var rowW = S(10 + 16 + 8) + textW + badgeExtra + S(12);
            if (rowW > maxNeeded) maxNeeded = rowW;
        }
        return maxNeeded;
    }

    private void SyncListItemWidths(FlowLayoutPanel host, List<ActionItemControl> items)
    {
        if (items.Count == 0 || IsDisposed) return;
        var dpi = UiScaleHelper.GetDpi(this);
        int S(int logical) => UiScaleHelper.Scale(logical, dpi);
        var hostWidth = host.ClientSize.Width;
        if (hostWidth <= 0)
        {
            var hasBoth = _promptItems.Count > 0 && _webItems.Count > 0;
            var innerW = Math.Max(S(160), ClientSize.Width - S(RootPadding * 2 + 4));
            hostWidth = hasBoth ? Math.Max(S(140), (innerW - S(15)) / 2) : innerW;
        }
        var targetWidth = Math.Max(S(140), hostWidth - S(2));
        foreach (var item in items)
        {
            if (item.Width != targetWidth)
                item.Width = targetWidth;
        }
    }

    private int MeasureListContentHeight(IReadOnlyList<ActionItemControl> items, FlowLayoutPanel list)
    {
        var dpi = UiScaleHelper.GetDpi(this);
        int S(int logical) => UiScaleHelper.Scale(logical, dpi);
        if (items.Count == 0) return 0;
        var total = 0;
        foreach (var item in items)
        {
            var h = item.Height > 0 ? item.Height : S(item.Selection.IsSkill ? SkillRowLogicalHeight : RowLogicalHeight);
            var m = item.Margin.Vertical > 0 ? item.Margin.Vertical : S(RowGap);
            total += h + m;
        }
        total += Math.Max(list.Padding.Bottom, S(ListBottomPadding));
        return total;
    }

    private void ApplyListScrollMetrics(FlowLayoutPanel list, IReadOnlyList<ActionItemControl> items)
    {
        var contentH = MeasureListContentHeight(items, list);
        var bottomPad = UiScaleHelper.Scale(this, ListBottomPadding);
        list.Padding = new Padding(0, 0, 0, bottomPad);
        list.AutoScroll = true;
        list.AutoScrollMinSize = new Size(0, Math.Max(0, contentH));
        list.HorizontalScroll.Enabled = false;
        list.HorizontalScroll.Visible = false;
    }

    private void InstallTitleDragHandlers(params Control[] controls)
    {
        foreach (var control in controls)
        {
            if (control is Button) continue;
            _dragHandles.Add(control);
            control.MouseDown += OnDragHandleMouseDown;
        }
        UpdateDragCursors();
    }

    private void UpdateDragCursors()
    {
        foreach (var handle in _dragHandles)
        {
            if (handle is Button) continue;
            if (ReferenceEquals(handle, _promptList) || ReferenceEquals(handle, _webList) || ReferenceEquals(handle, _quickToolsGrid))
            {
                handle.Cursor = Cursors.Default;
                continue;
            }
            handle.Cursor = _interactiveDocked ? Cursors.SizeAll : Cursors.Default;
        }
    }

    private void OnDragHandleMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !_interactiveDocked) return;
        if (sender is Control control)
        {
            var screenPt = control.PointToScreen(e.Location);
            if (GetControlAtScreenPoint(screenPt) != null || IsPointOverButton(screenPt))
                return;
        }
        _suppressAutoHide = true;
        try { BeginSystemMove(); }
        finally { BeginInvoke(new Action(() => _suppressAutoHide = false)); }
    }

    private bool IsPointOverButton(Point screenPt)
    {
        foreach (Control child in GetAllControls(this))
            if (child is Button button && button.Visible && button.RectangleToScreen(button.ClientRectangle).Contains(screenPt))
                return true;
        return false;
    }

    private static IEnumerable<Control> GetAllControls(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in GetAllControls(child)) yield return nested;
        }
    }

    private void BeginSystemMove()
    {
        ReleaseCapture();
        SendMessage(MiddleClickHost?.Handle ?? Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    private static void DisposeChildControls(Control parent)
    {
        foreach (Control child in parent.Controls.Cast<Control>().ToArray())
            child.Dispose();
        parent.Controls.Clear();
    }

    private Button CreateSettingsButton()
    {
        var btn = new FileSearchIconButton(FileSearchGlyph.Settings, "打开设置")
        {
            Cursor = Cursors.Hand, TabStop = false, Margin = Padding.Empty
        };
        _toolTips.SetToolTip(btn, "打开设置");
        btn.Click += (_, _) =>
        {
            _suppressAutoHide = true;
            try { Hide(); ShowSettings?.Invoke(); }
            finally { _suppressAutoHide = false; }
        };
        return btn;
    }

    private Button CreateCloseButton()
    {
        var btn = new FileSearchIconButton(FileSearchGlyph.Close, "关闭（Esc）")
        {
            Cursor = Cursors.Hand, TabStop = false, Margin = Padding.Empty
        };
        _toolTips.SetToolTip(btn, "关闭（Esc）");
        btn.Click += (_, _) => Hide();
        return btn;
    }

    private (Panel Host, Label Title) CreateGroupHeader(string text, string hint)
    {
        var panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = UiTheme.Card };
        var title = new Label
        {
            Text = text,
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = UiTheme.CreateFont(8.5f, FontStyle.Bold),
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(UiScaleHelper.Scale(this, 4), 0, 0, 0),
            Margin = Padding.Empty
        };
        var sub = new Label
        {
            Text = hint,
            AutoSize = true,
            Dock = DockStyle.Right,
            Font = UiTheme.CreateFont(8f),
            ForeColor = Color.FromArgb(148, 163, 184),
            TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(0, 0, UiScaleHelper.Scale(this, 4), 0),
            Margin = Padding.Empty
        };
        panel.Controls.Add(title);
        panel.Controls.Add(sub);
        return (panel, title);
    }

    private FlowLayoutPanel CreateListPanel() => new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        Padding = new Padding(0, 0, 0, UiScaleHelper.Scale(this, ListBottomPadding)),
        Margin = Padding.Empty
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTips.Dispose();
            _faviconService.Dispose();
        }
        base.Dispose(disposing);
    }

    private abstract class ActionControlBase : Control
    {
        protected bool Highlighted;

        protected ActionControlBase(AiActionSelection selection)
        {
            Selection = selection;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
        }

        public AiActionSelection Selection { get; }

        public void SetHighlighted(bool highlighted)
        {
            if (Highlighted == highlighted) return;
            Highlighted = highlighted;
            Invalidate();
        }

        protected int S(int logicalPixels)
            => (int)Math.Round(logicalPixels * DeviceDpi / 96f, MidpointRounding.AwayFromZero);

        protected static GraphicsPath CreateRoundRect(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            var diameter = Math.Max(2, Math.Min(radius * 2, Math.Min(rect.Width, rect.Height)));
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>上栏横向高频系统工具大卡片（语义矢量图标 + 居中名称）。</summary>
    private sealed class QuickToolCardControl : ActionControlBase
    {
        public QuickToolCardControl(AiActionSelection selection) : base(selection)
        {
            Font = UiTheme.CreateFont(9f, FontStyle.Regular);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? UiTheme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var rect = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            using var path = CreateRoundRect(rect, S(8));
            using var fill = new SolidBrush(Highlighted ? UiTheme.SelectionFill : Color.FromArgb(248, 250, 252));
            using var border = new Pen(Highlighted ? UiTheme.Accent : UiTheme.BorderSubtle);
            g.FillPath(fill, path);
            g.DrawPath(border, path);

            var iconSize = S(15);
            var gap = S(6);
            var textSize = TextRenderer.MeasureText(g, Selection.Name, Font, new Size(Math.Max(16, Width - iconSize - S(16)), Height),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            var totalW = Math.Min(Width - S(12), iconSize + gap + textSize.Width);
            var startX = Math.Max(S(8), (Width - totalW) / 2);
            var iconRect = new RectangleF(startX, (Height - iconSize) / 2f, iconSize, iconSize);
            DrawToolGlyph(g, Selection.Kind, iconRect);

            var textX = startX + iconSize + gap;
            var textRect = new Rectangle(textX, 0, Math.Max(8, Width - textX - S(6)), Height);
            TextRenderer.DrawText(g, Selection.Name, Font, textRect,
                Highlighted ? UiTheme.AccentText : UiTheme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void DrawToolGlyph(Graphics g, AiActionKind kind, RectangleF r)
        {
            var color = kind switch
            {
                AiActionKind.PlainTextPaste => UiTheme.Accent,
                AiActionKind.ScreenshotOcr => Color.FromArgb(43, 138, 62),
                _ => Color.FromArgb(217, 119, 6)
            };
            using var pen = new Pen(color, Math.Max(1.3f, DeviceDpi / 96f * 1.45f))
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            var x = r.X; var y = r.Y; var w = r.Width; var h = r.Height;
            switch (kind)
            {
                case AiActionKind.PlainTextPaste:
                    g.DrawRectangle(pen, x + w * 0.2f, y + h * 0.18f, w * 0.6f, h * 0.72f);
                    g.DrawLine(pen, x + w * 0.36f, y + h * 0.12f, x + w * 0.64f, y + h * 0.12f);
                    g.DrawLine(pen, x + w * 0.34f, y + h * 0.48f, x + w * 0.66f, y + h * 0.48f);
                    g.DrawLine(pen, x + w * 0.34f, y + h * 0.68f, x + w * 0.56f, y + h * 0.68f);
                    break;
                case AiActionKind.ScreenshotOcr:
                    var c = w * 0.24f;
                    g.DrawLines(pen, new PointF[] { new(x + w * 0.12f, y + h * 0.12f + c), new(x + w * 0.12f, y + h * 0.12f), new(x + w * 0.12f + c, y + h * 0.12f) });
                    g.DrawLines(pen, new PointF[] { new(x + w * 0.88f - c, y + h * 0.12f), new(x + w * 0.88f, y + h * 0.12f), new(x + w * 0.88f, y + h * 0.12f + c) });
                    g.DrawLines(pen, new PointF[] { new(x + w * 0.88f, y + h * 0.88f - c), new(x + w * 0.88f, y + h * 0.88f), new(x + w * 0.88f - c, y + h * 0.88f) });
                    g.DrawLines(pen, new PointF[] { new(x + w * 0.12f + c, y + h * 0.88f), new(x + w * 0.12f, y + h * 0.88f), new(x + w * 0.12f, y + h * 0.88f - c) });
                    g.DrawLine(pen, x + w * 0.34f, y + h * 0.38f, x + w * 0.66f, y + h * 0.38f);
                    g.DrawLine(pen, x + w * 0.50f, y + h * 0.38f, x + w * 0.50f, y + h * 0.70f);
                    break;
                default:
                    g.DrawEllipse(pen, x + w * 0.14f, y + h * 0.14f, w * 0.52f, h * 0.52f);
                    g.DrawLine(pen, x + w * 0.58f, y + h * 0.58f, x + w * 0.86f, y + h * 0.86f);
                    break;
            }
        }
    }

    /// <summary>下栏 AI 提问 / 网页查询行控件（星标或网站 Favicon/首字圆标 + 右侧去向微标）。</summary>
    private sealed class ActionItemControl : ActionControlBase
    {
        private Image? _favicon;
        private readonly Font _badgeFont;

        public ActionItemControl(AiActionSelection selection) : base(selection)
        {
            Font = UiTheme.CreateFont(9.25f);
            _badgeFont = UiTheme.CreateFont(7.75f);
        }

        public void SetFavicon(Image image)
        {
            _favicon = image;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _badgeFont.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? UiTheme.Card);
            g.SmoothingMode = Highlighted ? SmoothingMode.HighSpeed : SmoothingMode.AntiAlias;

            var rect = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            if (Highlighted)
            {
                using var backBrush = new SolidBrush(UiTheme.SelectionFill);
                using var path = CreateRoundRect(rect, S(FormStyler.ControlCornerRadius));
                g.FillPath(backBrush, path);

                var barW = Math.Max(2, S(3));
                var barPad = S(7);
                var barRect = new Rectangle(S(2), barPad, barW, Math.Max(4, Height - barPad * 2));
                using var barPath = CreateRoundRect(barRect, Math.Max(1, barW / 2));
                using var barBrush = new SolidBrush(UiTheme.Accent);
                g.FillPath(barBrush, barPath);
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            var iconSize = S(16);
            var iconLeft = S(10);
            var iconRect = new Rectangle(iconLeft, (Height - iconSize) / 2, iconSize, iconSize);
            if (Selection.IsPrompt || Selection.IsSkill)
                DrawSparkleIcon(g, iconRect);
            else
                DrawWebIcon(g, iconRect);

            var rightLimit = Width - S(8);
            if (Selection.IsPrompt)
            {
                var badgeText = Selection.IsWebPrompt ? "网页↗" : "AI";
                var badgeSize = TextRenderer.MeasureText(g, badgeText, _badgeFont, new Size(S(60), Height),
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                var bw = badgeSize.Width + S(8);
                var bh = S(17);
                var bx = Width - bw - S(6);
                var by = (Height - bh) / 2;
                var badgeRect = new Rectangle(bx, by, bw, bh);
                using var badgePath = CreateRoundRect(badgeRect, S(4));
                using var badgeBg = new SolidBrush(Highlighted ? Color.FromArgb(220, 235, 255) : Color.FromArgb(241, 245, 249));
                g.FillPath(badgeBg, badgePath);
                TextRenderer.DrawText(g, badgeText, _badgeFont, badgeRect,
                    Highlighted ? UiTheme.AccentText : UiTheme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                rightLimit = bx - S(6);
            }

            var textLeft = iconLeft + iconSize + S(8);
            var textWidth = Math.Max(8, rightLimit - textLeft);
            TextRenderer.DrawText(g, Selection.Name, Font, new Rectangle(textLeft, 0, textWidth, Height),
                Highlighted ? UiTheme.AccentText : UiTheme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static void DrawSparkleIcon(Graphics g, Rectangle rect)
        {
            var cx = rect.Left + rect.Width / 2f;
            var cy = rect.Top + rect.Height / 2f;
            var r = rect.Width * 0.44f;
            var inner = r * 0.28f;
            var pts = new PointF[]
            {
                new(cx, cy - r), new(cx + inner, cy - inner),
                new(cx + r, cy), new(cx + inner, cy + inner),
                new(cx, cy + r), new(cx - inner, cy + inner),
                new(cx - r, cy), new(cx - inner, cy - inner)
            };
            using var brush = new SolidBrush(UiTheme.Accent);
            g.FillPolygon(brush, pts);
        }

        private void DrawWebIcon(Graphics g, Rectangle rect)
        {
            if (_favicon != null)
            {
                try
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_favicon, rect);
                    return;
                }
                catch { /* fallback to monogram */ }
            }

            var name = Selection.Name.Trim();
            var ch = name.Length > 0 ? name[..1].ToUpperInvariant() : "W";
            var (bg, fg) = WebBadgeColors(ch);
            using var bgBrush = new SolidBrush(bg);
            g.FillEllipse(bgBrush, rect);
            using var font = UiTheme.CreateFont(7.75f, FontStyle.Bold);
            TextRenderer.DrawText(g, ch, font, rect, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private static (Color Bg, Color Fg) WebBadgeColors(string ch) => ch switch
        {
            "G" => (Color.FromArgb(238, 244, 255), Color.FromArgb(37, 99, 235)),
            "B" => (Color.FromArgb(230, 247, 245), Color.FromArgb(13, 148, 136)),
            "政" => (Color.FromArgb(254, 242, 242), Color.FromArgb(220, 38, 38)),
            "信" => (Color.FromArgb(239, 246, 255), Color.FromArgb(29, 78, 216)),
            _ => (Color.FromArgb(241, 245, 249), UiTheme.TextSecondary)
        };
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
