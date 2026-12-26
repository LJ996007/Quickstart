namespace Quickstart.UI;

using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.Utils;

public sealed class AiPopup : Form
{
    private static readonly Size PopupLogicalSize = new(620, 640);
    private static readonly Size MinimumPopupLogicalSize = new(480, 420);

    private readonly ConfigManager _configManager;
    private readonly AiInputCaptureService _captureService;
    private readonly AiFileContentReader _fileReader;
    private readonly AiClient _aiClient;
    private readonly SkillRunner _skillRunner;

    private readonly TableLayoutPanel _inner;
    private readonly TableLayoutPanel _selectorRow;
    private readonly ComboBox _modeBox;
    private readonly ComboBox _actionBox;
    private readonly TextBox _inputBox;
    private readonly RichTextBox _resultBox;
    private readonly Label _statusLabel;
    private readonly Button _runButton;
    private readonly Button _cancelButton;
    private readonly Button _copyButton;
    private readonly Button _settingsButton;
    private readonly Button _backButton;
    private readonly Button _closeButton;
    private readonly ToolTip _toolTips = new();
    private string _resultMarkdown = string.Empty;
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _captureCts;
    private bool _showWithoutActivation;
    /// <summary>本次呼出的目标显示器；句柄未创建时用它估算布局。</summary>
    private Screen? _targetScreen;

    public event Action<Form?>? ShowAiSettings;
    public event Action<Point>? BackToPickerRequested;

    public AiPopup(
        ConfigManager configManager,
        AiInputCaptureService captureService,
        AiFileContentReader fileReader,
        AiClient aiClient)
    {
        _configManager = configManager;
        _captureService = captureService;
        _fileReader = fileReader;
        _aiClient = aiClient;
        _skillRunner = new SkillRunner(aiClient);

        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = PopupLogicalSize;
        MinimumSize = MinimumPopupLogicalSize;
        TopMost = true;
        KeyPreview = true;
        Padding = new Padding(1);
        SetStyle(ControlStyles.ResizeRedraw, true);
        FormStyler.ApplyPopupFrame(this);
        FormStyler.DisablePopupTransitions(this);

        _inner = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(10)
        };
        var inner = _inner;
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 66));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _backButton = new FileSearchIconButton(FileSearchGlyph.Back, "返回动作选择")
        {
            Margin = new Padding(0, 0, 6, 0),
            TabStop = false
        };
        _backButton.Click += (_, _) =>
        {
            var anchor = new Point(Left + Width / 2, Top + Height / 2);
            Hide();
            BackToPickerRequested?.Invoke(anchor);
        };
        _toolTips.SetToolTip(_backButton, "返回左滑动作选择");
        titleRow.Controls.Add(_backButton, 0, 0);
        var titleLabel = new Label
        {
            Text = "AI 助手",
            AutoSize = true,
            Font = UiTheme.CreateWindowTitleFont(),
            ForeColor = UiTheme.TextPrimary,
            Margin = new Padding(0, 3, 0, 0)
        };
        titleRow.Controls.Add(titleLabel, 1, 0);
        _closeButton = new FileSearchIconButton(FileSearchGlyph.Close, "关闭")
        {
            Margin = new Padding(8, 0, 0, 0),
            TabStop = false
        };
        _closeButton.Click += (_, _) => Hide();
        _toolTips.SetToolTip(_closeButton, "关闭（Esc）");
        titleRow.Controls.Add(_closeButton, 2, 0);
        InstallTitleDragHandlers(titleRow, titleLabel);

        _modeBox = new RoundedComboBox { Anchor = AnchorStyles.Left };
        _modeBox.Items.AddRange(["Prompt", "Skill"]);
        _modeBox.SelectedIndex = 0;
        _modeBox.SelectedIndexChanged += (_, _) => RefreshActions();

        _actionBox = new RoundedComboBox { Anchor = AnchorStyles.Left | AnchorStyles.Right };

        _selectorRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };
        _selectorRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _selectorRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _selectorRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _selectorRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _selectorRow.Controls.Add(CreateInlineLabel("类型"), 0, 0);
        _selectorRow.Controls.Add(_modeBox, 1, 0);
        _selectorRow.Controls.Add(CreateInlineLabel("动作"), 2, 0);
        _selectorRow.Controls.Add(_actionBox, 3, 0);

        _inputBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            PlaceholderText = "选中的文本或文件内容会出现在这里，也可以手动输入。"
        };

        _resultBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BackColor = UiTheme.Card,
            ForeColor = UiTheme.TextPrimary,
            Font = new Font("Microsoft YaHei UI", 9.5f),
            DetectUrls = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            Margin = new Padding(0),
            HideSelection = false
        };

        _statusLabel = new Label
        {
            Text = "就绪",
            AutoSize = false,
            Dock = DockStyle.Fill,
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = new Padding(0)
        };

        _runButton = new RoundedButton { Text = "运行", Margin = new Padding(0, 0, 8, 0) };
        _cancelButton = new RoundedButton { Text = "取消", Enabled = false, Margin = new Padding(0, 0, 8, 0) };
        _copyButton = new RoundedButton { Text = "复制结果", Margin = new Padding(0, 0, 8, 0) };
        _settingsButton = new RoundedButton { Text = "AI 设置", Margin = new Padding(0, 0, 8, 0) };
        ButtonStyler.ApplyPrimary(_runButton);
        ButtonStyler.ApplySecondary(_cancelButton);
        ButtonStyler.ApplySecondary(_copyButton);
        ButtonStyler.ApplySecondary(_settingsButton);
        _runButton.Click += async (_, _) => await RunSelectedActionAsync(showInputWarning: true);
        _cancelButton.Click += (_, _) => _runCts?.Cancel();
        _copyButton.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_resultMarkdown))
                Clipboard.SetText(_resultMarkdown);
        };
        _settingsButton.Click += (_, _) => ShowAiSettings?.Invoke(this);

        var buttonsRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoSize = true,
            Margin = new Padding(0, 8, 0, 0)
        };
        buttonsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttonsRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttonsRow.Controls.Add(_statusLabel, 0, 0);

        var buttonFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0)
        };
        buttonFlow.Controls.Add(_settingsButton);
        buttonFlow.Controls.Add(_copyButton);
        buttonFlow.Controls.Add(_cancelButton);
        buttonFlow.Controls.Add(_runButton);
        buttonsRow.Controls.Add(buttonFlow, 1, 0);

        inner.Controls.Add(titleRow, 0, 0);
        inner.Controls.Add(_selectorRow, 0, 1);
        inner.Controls.Add(CreateLabeledBox("输入", _inputBox), 0, 2);
        inner.Controls.Add(new Label { Height = 8, Dock = DockStyle.Fill }, 0, 3);
        inner.Controls.Add(CreateLabeledBox("结果", _resultBox), 0, 4);
        inner.Controls.Add(buttonsRow, 0, 5);
        Controls.Add(inner);
        InstallResizeHandlers(inner);

        ApplyScaledMetrics();
    }

    public void ShowAtGesturePoint(Point screenPt, IntPtr captureSourceWindow)
        => ShowInternal(screenPt, captureSourceWindow, selectedAction: null, autoRun: false);

    internal void ShowForSelectedAction(Point screenPt, IntPtr captureSourceWindow, AiActionSelection selectedAction, bool autoRun)
        => ShowInternal(screenPt, captureSourceWindow, selectedAction, autoRun);

    private void ShowInternal(Point screenPt, IntPtr captureSourceWindow, AiActionSelection? selectedAction, bool autoRun)
    {
        if (selectedAction == null) RefreshSelectors();
        else ApplyActionSelection(selectedAction);
        PreparePendingCapture();

        var screen = Screen.FromPoint(screenPt);
        _targetScreen = screen;
        // 先搬屏再算尺寸：窗口 DPI 由所在显示器决定，跨屏（尤其缩放不同）呼出时必须先落屏。
        UiScaleHelper.MoveIntoWorkingArea(this, screen);
        ApplyScaledMetrics();
        var workingArea = screen.WorkingArea;
        var margin = UiScaleHelper.Scale(this, 8);
        var x = Math.Max(workingArea.Left + margin, Math.Min(screenPt.X - Width + margin, workingArea.Right - Width - margin));
        var y = Math.Max(workingArea.Top + margin, Math.Min(screenPt.Y - margin, workingArea.Bottom - Height - margin));
        Location = new Point(x, y);

        _showWithoutActivation = true;
        if (!Visible)
            Show();
        else
            Invalidate();
        Update();
        _showWithoutActivation = false;

        var captureCts = _captureCts;
        if (captureCts != null)
            BeginInvoke(new Action(() => _ = CaptureInputAsync(captureCts, captureSourceWindow, autoRun)));
    }

    public void RefreshSelectors()
    {
        RefreshActions();
    }

    private void PreparePendingCapture()
    {
        _captureCts?.Cancel();
        _captureCts = new CancellationTokenSource();
        _inputBox.Clear();
        _inputBox.Modified = false;
        ApplySplitRatio(focusResult: false);
        SetResultMarkdown(string.Empty);
        _statusLabel.Text = "正在读取选中内容...";
    }

    private void ApplySplitRatio(bool focusResult)
    {
        var inputPercent = focusResult ? 30f : 66f;
        var resultPercent = 100f - inputPercent;
        if (Math.Abs(_inner.RowStyles[2].Height - inputPercent) < 0.1f) return;
        _inner.SuspendLayout();
        _inner.RowStyles[2].Height = inputPercent;
        _inner.RowStyles[4].Height = resultPercent;
        _inner.ResumeLayout(true);
    }

    private async Task CaptureInputAsync(CancellationTokenSource captureCts, IntPtr captureSourceWindow, bool autoRun)
    {
        var token = captureCts.Token;
        try
        {
            await WaitForRightButtonReleaseAsync(token);
            token.ThrowIfCancellationRequested();

            await ActivateCaptureSourceAsync(captureSourceWindow, token);
            token.ThrowIfCancellationRequested();

            var captured = await _captureService.CaptureSelectionAsync(token);
            token.ThrowIfCancellationRequested();

            var warnings = new List<string>();
            if (!string.IsNullOrWhiteSpace(captured.Warning))
                warnings.Add(captured.Warning);

            var inputText = string.Empty;
            if (captured.Kind == AiCapturedInputKind.Text)
            {
                inputText = captured.Text;
            }
            else if (captured.Kind == AiCapturedInputKind.Files)
            {
                _statusLabel.Text = "正在读取文件内容...";
                var maxFileBytes = _configManager.Config.Ai.MaxFileBytes;
                var fileResult = await Task.Run(() => _fileReader.ReadFiles(captured.FilePaths, maxFileBytes), token);
                token.ThrowIfCancellationRequested();
                inputText = fileResult.Text;
                warnings.AddRange(fileResult.Warnings);
            }

            if (!Visible || IsDisposed)
                return;

            if (!_inputBox.Modified || string.IsNullOrWhiteSpace(_inputBox.Text))
            {
                _inputBox.Text = inputText;
                _inputBox.Modified = false;
            }

            _statusLabel.Text = warnings.Count == 0
                ? "已读取选中内容"
                : string.Join("  ", warnings);

            if (autoRun && !string.IsNullOrWhiteSpace(_inputBox.Text))
            {
                await RunSelectedActionAsync(showInputWarning: false);
                return;
            }

            ActivateAfterCapture();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!Visible || IsDisposed)
                return;

            _statusLabel.Text = $"自动捕获失败：{ex.Message}";
            ActivateAfterCapture();
        }
        finally
        {
            if (ReferenceEquals(_captureCts, captureCts))
                _captureCts = null;

            captureCts.Dispose();
        }
    }

    private static async Task WaitForRightButtonReleaseAsync(CancellationToken token)
    {
        const int maxWaitMs = 500;
        const int stepMs = 20;

        for (var waited = 0; waited < maxWaitMs; waited += stepMs)
        {
            if ((Control.MouseButtons & MouseButtons.Right) == 0)
                return;

            await Task.Delay(stepMs, token);
        }
    }

    private async Task ActivateCaptureSourceAsync(IntPtr sourceWindow, CancellationToken token)
    {
        if (sourceWindow == IntPtr.Zero || sourceWindow == Handle || !IsWindow(sourceWindow))
            return;

        SetForegroundWindow(sourceWindow);
        await Task.Delay(80, token);
    }

    private void ActivateAfterCapture()
    {
        if (!Visible || IsDisposed)
            return;

        _showWithoutActivation = false;
        Activate();
        _inputBox.Focus();
        if (!string.IsNullOrEmpty(_inputBox.Text))
            _inputBox.SelectAll();
    }

    private async Task RunSelectedActionAsync(bool showInputWarning)
    {
        var input = _inputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            if (showInputWarning)
                DialogPresenter.ShowMessage(this, "请输入或选中要分析的内容。", "AI 助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var config = _configManager.Config.Ai;
        var provider = config.Providers.FirstOrDefault(item => item.Id == config.CurrentProviderId)
            ?? config.Providers.FirstOrDefault();
        if (provider == null)
        {
            DialogPresenter.ShowMessage(this, "请先配置 AI Provider。", "AI 助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SetRunning(true);
        ApplySplitRatio(focusResult: true);
        SetResultMarkdown(string.Empty);
        _runCts = new CancellationTokenSource();

        try
        {
            var model = provider.DefaultModel.Trim();
            string output;
            if (_modeBox.SelectedIndex == 1)
            {
                if (_actionBox.SelectedItem is not AiSkill skill)
                    throw new InvalidOperationException("请选择 Skill。");

                var skillProvider = string.IsNullOrWhiteSpace(skill.ProviderId)
                    ? provider
                    : config.Providers.FirstOrDefault(item => item.Id == skill.ProviderId) ?? provider;
                var skillModel = string.IsNullOrWhiteSpace(skill.Model) ? model : skill.Model;
                output = await _skillRunner.RunSkillAsync(
                    config,
                    skill,
                    skillProvider,
                    skillModel,
                    input,
                    new Progress<SkillRunProgress>(progress => _statusLabel.Text = $"{progress.Message} ({progress.CurrentStep}/{progress.TotalSteps})"),
                    _runCts.Token);
            }
            else
            {
                if (_actionBox.SelectedItem is not AiPromptPreset prompt)
                    throw new InvalidOperationException("请选择 Prompt。");

                _statusLabel.Text = "正在请求 AI...";
                output = await _skillRunner.RunPromptAsync(provider, model, prompt, input, _runCts.Token);
            }

            SetResultMarkdown(output);
            _statusLabel.Text = "完成";
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = "已取消";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "失败";
            SetResultMarkdown($"```text\r\n{ex.Message}\r\n```");
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            SetRunning(false);
        }
    }

    private void SetRunning(bool running)
    {
        _runButton.Enabled = !running;
        _cancelButton.Enabled = running;
        _modeBox.Enabled = !running;
        _actionBox.Enabled = !running;
    }

    private void RefreshActions()
    {
        var config = _configManager.Config.Ai;
        _actionBox.Items.Clear();
        if (_modeBox.SelectedIndex == 1)
        {
            foreach (var skill in config.Skills)
                _actionBox.Items.Add(skill);
            var index = config.Skills.FindIndex(skill => skill.Id == config.DefaultSkillId);
            _actionBox.SelectedIndex = index >= 0 ? index : (_actionBox.Items.Count > 0 ? 0 : -1);
        }
        else
        {
            foreach (var prompt in config.PromptPresets)
                _actionBox.Items.Add(prompt);
            var index = config.PromptPresets.FindIndex(prompt => prompt.Id == config.DefaultPromptId);
            _actionBox.SelectedIndex = index >= 0 ? index : (_actionBox.Items.Count > 0 ? 0 : -1);
        }
    }

    private void ApplyActionSelection(AiActionSelection? selection)
    {
        if (selection == null)
            return;

        var mode = selection.IsSkill ? 1 : 0;
        if (_modeBox.SelectedIndex == mode) RefreshActions();
        else _modeBox.SelectedIndex = mode; // SelectedIndexChanged refreshes the actions.

        for (var i = 0; i < _actionBox.Items.Count; i++)
        {
            var matches = selection.Kind switch
            {
                AiActionKind.Prompt => _actionBox.Items[i] is AiPromptPreset prompt && prompt.Id == selection.Id,
                AiActionKind.Skill => _actionBox.Items[i] is AiSkill skill && skill.Id == selection.Id,
                _ => false
            };

            if (matches)
            {
                _actionBox.SelectedIndex = i;
                return;
            }
        }
    }

    private void SetResultMarkdown(string markdown)
    {
        if (_resultMarkdown == markdown && _resultBox.TextLength > 0) return;
        _resultMarkdown = markdown;
        RenderMarkdownToResultBox(markdown);
    }

    private void RenderMarkdownToResultBox(string markdown)
    {
        // Compose a single RTF document so RichEdit lays out and paints the result once.
        var rtf = new System.Text.StringBuilder(@"{\rtf1\ansi\uc1{\fonttbl{\f0 Microsoft YaHei UI;}{\f1 Consolas;}}{\colortbl;\red32\green33\blue36;\red31\green41\blue55;\red75\green85\blue99;\red35\green35\blue35;\red245\green246\blue248;\red138\green143\blue152;}");
        void Line(string text, string format)
        {
            rtf.Append('{').Append(format).Append(' ');
            foreach (char ch in text)
            {
                if (ch is '\\' or '{' or '}') rtf.Append('\\').Append(ch);
                else if (ch == '\t') rtf.Append(@"\tab ");
                else if (ch is >= ' ' and <= '~') rtf.Append(ch);
                else rtf.Append(@"\u").Append(unchecked((short)ch)).Append('?');
            }
            rtf.Append(@"\par}");
        }

        if (string.IsNullOrWhiteSpace(markdown))
            Line("AI 输出会显示在这里。", @"\f0\fs19\cf6\i");
        var lines = string.IsNullOrWhiteSpace(markdown) ? Array.Empty<string>() : markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var inCode = false;
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            var trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }

            if (inCode)
            {
                Line(line, @"\f1\fs19\cf4\highlight5");
                continue;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
                Line(trimmed[4..].Trim(), @"\f0\fs22\cf2\b");
            else if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                Line(trimmed[3..].Trim(), @"\f0\fs24\cf2\b");
            else if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                Line(trimmed[2..].Trim(), @"\f0\fs26\cf2\b");
            else if (trimmed.StartsWith("> ", StringComparison.Ordinal))
                Line("│ " + StripInlineMarkdown(trimmed[2..].Trim()), @"\f0\fs19\cf3");
            else if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
                Line("• " + StripInlineMarkdown(trimmed[2..].Trim()), @"\f0\fs19\cf1");
            else if (TryParseOrderedList(trimmed, out var orderedText))
                Line(orderedText, @"\f0\fs19\cf1");
            else
                Line(StripInlineMarkdown(line), @"\f0\fs19\cf1");
        }

        _resultBox.Rtf = rtf.Append('}').ToString();
        _resultBox.Select(0, 0);
    }

    private static bool TryParseOrderedList(string text, out string orderedText)
    {
        orderedText = string.Empty;
        var dotIndex = text.IndexOf(". ", StringComparison.Ordinal);
        if (dotIndex <= 0 || !text[..dotIndex].All(char.IsDigit))
            return false;

        orderedText = text[..(dotIndex + 1)] + " " + StripInlineMarkdown(text[(dotIndex + 2)..].Trim());
        return true;
    }

    private static string StripInlineMarkdown(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        return text
            .Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace("*", string.Empty, StringComparison.Ordinal);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        UiScaleHelper.InvalidateDeviceDpiCache();
        base.OnDpiChanged(e);
        ApplyScaledMetrics();
    }

    private void ApplyScaledMetrics()
    {
        Padding = UiScaleHelper.ScalePadding(this, new Padding(1));
        _runButton.Size = UiScaleHelper.GetButtonSize(this, _runButton.Text, _runButton.Font, 76, 32, horizontalLogicalPadding: 12);
        _cancelButton.Size = UiScaleHelper.GetButtonSize(this, _cancelButton.Text, _cancelButton.Font, 76, 32, horizontalLogicalPadding: 12);
        _copyButton.Size = UiScaleHelper.GetButtonSize(this, _copyButton.Text, _copyButton.Font, 96, 32, horizontalLogicalPadding: 12);
        _settingsButton.Size = UiScaleHelper.GetButtonSize(this, _settingsButton.Text, _settingsButton.Font, 92, 32, horizontalLogicalPadding: 12);
        _backButton.Size = new Size(UiScaleHelper.Scale(this, UiTheme.TitleButtonWidth),
            UiScaleHelper.Scale(this, UiTheme.TitleButtonHeight));
        _closeButton.Size = new Size(UiScaleHelper.Scale(this, UiTheme.TitleButtonWidth),
            UiScaleHelper.Scale(this, UiTheme.TitleButtonHeight));
        _modeBox.Width = UiScaleHelper.Scale(this, 106);
        _modeBox.ItemHeight = _actionBox.ItemHeight = UiScaleHelper.Scale(this, 24);
        // Owner-drawn combo boxes can be taller than the font-based TableLayoutPanel measurement.
        _selectorRow.MinimumSize = new Size(0, UiScaleHelper.Scale(this, 38));

        // 尺寸始终按目标显示器重算（隐藏期间的分辨率/DPI 变化也要在下次呼出时立即生效）。
        EnsurePopupSizeForScreen(ResolveLayoutScreen());
        if (Visible)
            PerformLayout();
    }

    /// <summary>
    /// 布局参考显示器：句柄已创建时按窗口所在显示器，否则用最近一次呼出的目标屏。
    /// </summary>
    private Screen ResolveLayoutScreen()
        => UiScaleHelper.GetScreenOf(this)
            ?? _targetScreen
            ?? Screen.PrimaryScreen
            ?? Screen.FromPoint(Cursor.Position);

    /// <summary>
    /// 分辨率变化 / 显示器热插拔 / DPI 变化后的实时适配（由显示环境监听触发，已回到 UI 线程）。
    /// </summary>
    public void HandleDisplayEnvironmentChanged()
    {
        if (IsDisposed || !IsHandleCreated)
            return;

        var screen = Screen.FromHandle(Handle);
        _targetScreen = screen;
        ApplyScaledMetrics();

        if (!Visible)
            return;

        UiScaleHelper.MoveIntoWorkingArea(this, screen);
        PerformLayout();
        Invalidate(true);
    }

    private void EnsurePopupSizeForScreen(Screen screen)
    {
        // 按目标显示器 DPI 计算，跨屏呼出时窗口可能还没搬过去。
        var dpi = UiScaleHelper.GetDpiForScreen(screen);
        int S(int logical) => UiScaleHelper.Scale(logical, dpi);

        var margin = S(8);
        var preferred = new Size(S(PopupLogicalSize.Width), S(PopupLogicalSize.Height));
        var minimum = new Size(S(MinimumPopupLogicalSize.Width), S(MinimumPopupLogicalSize.Height));
        var available = new Size(screen.WorkingArea.Width - margin * 2, screen.WorkingArea.Height - margin * 2);
        MinimumSize = PopupScreenLayout.Fit(minimum, available);
        Size = PopupScreenLayout.Fit(preferred, available);
    }

    private static Label CreateInlineLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 0, 6, 0)
    };

    private static Control CreateLabeledBox(string labelText, TextBoxBase input)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label
        {
            Text = labelText,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
            ForeColor = UiTheme.TextSecondary
        }, 0, 0);
        var frame = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        void SetInset() => frame.Padding = new Padding(UiScaleHelper.Scale(frame, 6));
        SetInset();
        frame.DpiChangedAfterParent += (_, _) => SetInset();
        frame.Paint += (_, e) => FormStyler.DrawRoundedSurface(e.Graphics, frame,
            FormStyler.ControlCornerRadius, Color.Empty, input.Focused ? UiTheme.Accent : UiTheme.Border);
        input.BorderStyle = BorderStyle.None;
        input.GotFocus += (_, _) => frame.Invalidate();
        input.LostFocus += (_, _) => frame.Invalidate();
        frame.Controls.Add(input);
        panel.Controls.Add(frame, 0, 1);
        return panel;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _captureCts?.Cancel();
        _runCts?.Cancel();
        base.OnFormClosing(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible)
            _captureCts?.Cancel();

        base.OnVisibleChanged(e);
    }

    protected override bool ShowWithoutActivation => _showWithoutActivation;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);

        if (m.Msg != WM_NCHITTEST || m.Result != (IntPtr)HTCLIENT)
            return;

        var screenPoint = GetPointFromLParam(m.LParam);
        var clientPoint = PointToClient(screenPoint);
        if (!ClientRectangle.Contains(clientPoint))
            return;

        var resizeGrip = UiScaleHelper.Scale(this, 8);
        var onLeft = clientPoint.X <= resizeGrip;
        var onRight = clientPoint.X >= ClientSize.Width - resizeGrip;
        var onTop = clientPoint.Y <= resizeGrip;
        var onBottom = clientPoint.Y >= ClientSize.Height - resizeGrip;

        if (onTop && onLeft)
            m.Result = (IntPtr)HTTOPLEFT;
        else if (onTop && onRight)
            m.Result = (IntPtr)HTTOPRIGHT;
        else if (onBottom && onLeft)
            m.Result = (IntPtr)HTBOTTOMLEFT;
        else if (onBottom && onRight)
            m.Result = (IntPtr)HTBOTTOMRIGHT;
        else if (onLeft)
            m.Result = (IntPtr)HTLEFT;
        else if (onRight)
            m.Result = (IntPtr)HTRIGHT;
        else if (onTop)
            m.Result = (IntPtr)HTTOP;
        else if (onBottom)
            m.Result = (IntPtr)HTBOTTOM;
        else if (IsInDraggableTitleArea(screenPoint, clientPoint))
            m.Result = (IntPtr)HTCAPTION;
    }

    private bool IsInDraggableTitleArea(Point screenPoint, Point clientPoint)
    {
        if (_closeButton.RectangleToScreen(_closeButton.ClientRectangle).Contains(screenPoint))
            return false;
        if (_backButton.RectangleToScreen(_backButton.ClientRectangle).Contains(screenPoint))
            return false;

        return clientPoint.Y <= UiScaleHelper.Scale(this, 44);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Hide();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _toolTips.Dispose();
        base.Dispose(disposing);
    }

    private void InstallTitleDragHandlers(params Control[] controls)
    {
        foreach (var control in controls)
        {
            control.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left)
                    return;

                BeginSystemMove();
            };
            control.Cursor = Cursors.SizeAll;
        }
    }

    private void InstallResizeHandlers(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (!IsInteractiveControl(child))
            {
                child.MouseMove += (_, e) =>
                {
                    var hitTest = GetResizeHitTest(child.PointToScreen(e.Location));
                    child.Cursor = hitTest == HTCLIENT ? Cursors.Default : GetResizeCursor(hitTest);
                };
                child.MouseLeave += (_, _) => child.Cursor = Cursors.Default;
                child.MouseDown += (_, e) =>
                {
                    if (e.Button != MouseButtons.Left)
                        return;

                    var hitTest = GetResizeHitTest(child.PointToScreen(e.Location));
                    if (hitTest != HTCLIENT)
                        BeginSystemResize(hitTest);
                };
            }

            InstallResizeHandlers(child);
        }
    }

    private int GetResizeHitTest(Point screenPoint)
    {
        var clientPoint = PointToClient(screenPoint);
        if (!ClientRectangle.Contains(clientPoint))
            return HTCLIENT;

        var resizeGrip = UiScaleHelper.Scale(this, 8);
        var onLeft = clientPoint.X <= resizeGrip;
        var onRight = clientPoint.X >= ClientSize.Width - resizeGrip;
        var onTop = clientPoint.Y <= resizeGrip;
        var onBottom = clientPoint.Y >= ClientSize.Height - resizeGrip;

        if (onTop && onLeft)
            return HTTOPLEFT;
        if (onTop && onRight)
            return HTTOPRIGHT;
        if (onBottom && onLeft)
            return HTBOTTOMLEFT;
        if (onBottom && onRight)
            return HTBOTTOMRIGHT;
        if (onLeft)
            return HTLEFT;
        if (onRight)
            return HTRIGHT;
        if (onTop)
            return HTTOP;
        if (onBottom)
            return HTBOTTOM;

        return HTCLIENT;
    }

    private static bool IsInteractiveControl(Control control)
        => control is TextBoxBase
            or ComboBox
            or Button
            or ListControl
            or TabControl;

    private static Cursor GetResizeCursor(int hitTest)
        => hitTest switch
        {
            HTLEFT or HTRIGHT => Cursors.SizeWE,
            HTTOP or HTBOTTOM => Cursors.SizeNS,
            HTTOPLEFT or HTBOTTOMRIGHT => Cursors.SizeNWSE,
            HTTOPRIGHT or HTBOTTOMLEFT => Cursors.SizeNESW,
            _ => Cursors.Default
        };

    private void BeginSystemMove()
    {
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    private void BeginSystemResize(int hitTest)
    {
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)hitTest, IntPtr.Zero);
    }

    private static Point GetPointFromLParam(IntPtr lParam)
    {
        var value = lParam.ToInt64();
        var x = unchecked((short)(value & 0xFFFF));
        var y = unchecked((short)((value >> 16) & 0xFFFF));
        return new Point(x, y);
    }

    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCLIENT = 1;
    private const int HTCAPTION = 2;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);
}
