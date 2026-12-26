namespace Quickstart;

using System.Diagnostics;
using System.Reflection;
using System.Text;
using Quickstart.Core;
using Quickstart.UI;
using Quickstart.Utils;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Reader workers must bypass single-instance IPC, hooks, config and all application UI.
        if (FileDialogProbe.HandleCommandLine(args)) return;
        var startupSw = Stopwatch.StartNew();
        var perfEnabled = string.Equals(
            Environment.GetEnvironmentVariable("QUICKSTART_PERF"),
            "1",
            StringComparison.Ordinal);
        void Perf(string milestone)
        {
            if (!perfEnabled)
                return;
            StartupPerf.Log(milestone, startupSw.ElapsedMilliseconds);
        }

        Perf("main-enter");

        // Parse command line first — secondary-instance path should do zero extra work
        string? externalRequest = null;
        var openSettingsOnStart = false;
        if (args.Length >= 2 && args[0] == "--add")
        {
            externalRequest = args[1];
        }
        else if (args.Length >= 1 && args[0] is "--settings" or "/settings")
        {
            openSettingsOnStart = true;
            externalRequest = "__SETTINGS__";
        }
        else if (args.Length >= 1 && QuickstartProtocol.IsProtocolUri(args[0]))
        {
            externalRequest = args[0];
        }

        // Single instance check (before Encoding/DPAPI registration for --add fast path)
        using var singleInstance = new SingleInstance();
        if (!singleInstance.TryAcquire())
        {
            // Already running — send request via pipe
            if (externalRequest != null)
                SingleInstance.SendToRunningInstance(externalRequest);
            // Plain launches stay silent when the tray instance is already running.
            return;
        }

        // Register GB2312 encoding for pinyin helper
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // 注册 Windows 平台的密钥保护器（DPAPI）
        AiSecretStore.Protector = new DpapiSecretProtector();

        ApplicationConfiguration.Initialize();

        // Core services
        var configManager = new ConfigManager();
        configManager.Load();
        using var opusRecentFolders = new OpusRecentFolderTracker(configManager);
        opusRecentFolders.Start();
        Perf("config-loaded");

        var launcher = new ProcessLauncher(configManager);
        var aiClient = new AiClient();
        var aiInputCapture = new AiInputCaptureService();
        var aiFileReader = new AiFileContentReader();

        // UI
        MainPopup? mainPopup = null;
        RadialMenuPopup? radialMenuPopup = null;
        AiPopup? aiPopup = null;
        AiActionPickerPopup? aiActionPicker = null;
        FileSearchPopup? fileSearchPopup = null;
        using var dialogQuickBar = new DialogQuickBarController(configManager);
        launcher.DialogTargetResolver = dialogQuickBar.ResolveAsync;
        FileSearchPopup? middleClickPopup = null;
        IntPtr leftGestureSourceWindow = IntPtr.Zero;
        CancellationTokenSource? everythingSearchCts = null;
        CancellationTokenSource? everythingGestureSearchCts = null;
        var settingsDialogOpen = false;
        var trayIcon = new TrayIcon();
        launcher.NavigationFailed += message => trayIcon.ShowBalloon("目录跳转", message, ToolTipIcon.Warning);
        using var uiDispatcher = new Control();
        _ = uiDispatcher.Handle;
        using var recentDocuments = new RecentDocumentRecorder(uiDispatcher);
        OfficePreviewPane.FilePreviewed += recentDocuments.Record;
        OfficePreviewPane.FilePreviewed += SearchUsage.RecordPreview;
        var mouseHook = new GlobalMouseHook();
        using var doubleCtrl = new DoubleCtrlGesture();
        using var searchBarHotKey = new GlobalHotKey();
        using var globalHotKey = new GlobalHotKey();
        using var fileSearchHotKey = new GlobalHotKey();
        using var clipboardHistory = new ClipboardHistoryService(configManager);
        clipboardHistory.Start(uiDispatcher);
        Perf("tray-and-hook-ready");

        // 分辨率切换 / 显示器热插拔 / DPI 变化：让常驻弹窗实时重新适配，无需重启程序。
        // 监听器已去抖并回投到 UI 线程，这里只做「通知各窗体重排」。
        DisplayEnvironmentWatcher.Start(uiDispatcher);
        DisplayEnvironmentWatcher.Changed += () =>
        {
            // 显示器 DPI 可能已变，先丢弃缓存，否则各窗体会继续按旧 DPI 布局。
            UiScaleHelper.InvalidateDeviceDpiCache();

            if (mainPopup is { IsDisposed: false })
                mainPopup.HandleDisplayEnvironmentChanged();

            if (radialMenuPopup is { IsDisposed: false })
                radialMenuPopup.HandleDisplayEnvironmentChanged();

            if (aiPopup is { IsDisposed: false })
                aiPopup.HandleDisplayEnvironmentChanged();

            if (aiActionPicker is { IsDisposed: false })
                aiActionPicker.HandleDisplayEnvironmentChanged();
            middleClickPopup?.FitMiddleSearch();

            // 正在显示的对话框（设置等）可能因分辨率变小落到屏幕外，夹回可见工作区。
            foreach (Form form in Application.OpenForms)
            {
                if (form is MainPopup or RadialMenuPopup or RadialFolderBrowserPopup or AiPopup or AiActionPickerPopup or RegionCaptureOverlay)
                    continue;
                if (form is { IsDisposed: false, Visible: true } && form.Opacity >= 1f && form.Width > 1)
                    EnsureFormVisibleOnScreen(form);
            }
        };

        MainPopup EnsureMainPopup()
        {
            if (mainPopup == null || mainPopup.IsDisposed)
            {
                mainPopup = new MainPopup(configManager, launcher, clipboardHistory);
                mainPopup.ShowSettings += ShowSettings;
                mainPopup.ShowFileSearch += () => ShowFileSearch(sourceWindow: mainPopup.SourceWindow);
                _ = mainPopup.Handle;
            }

            return mainPopup;
        }

        RadialMenuPopup EnsureRadialMenuPopup()
        {
            if (radialMenuPopup == null || radialMenuPopup.IsDisposed)
            {
                radialMenuPopup = new RadialMenuPopup(configManager, launcher, clipboardHistory);
                radialMenuPopup.ShowFileSearch += query => ShowFileSearch(query, sourceWindow: radialMenuPopup.SourceWindow, selectAll: string.IsNullOrEmpty(query));
                _ = radialMenuPopup.Handle;
            }

            return radialMenuPopup;
        }

        AiPopup EnsureAiPopup()
        {
            if (aiPopup == null || aiPopup.IsDisposed)
            {
                aiPopup = new AiPopup(configManager, aiInputCapture, aiFileReader, aiClient);
                aiPopup.ShowAiSettings += ShowAiSettings;
                aiPopup.BackToPickerRequested += point =>
                {
                    var picker = EnsureAiActionPicker();
                    picker.ShowAtGesturePoint(point);
                    picker.EnterInteractiveMode();
                };
                _ = aiPopup.Handle;
            }

            return aiPopup;
        }

        AiActionPickerPopup EnsureAiActionPicker()
        {
            if (aiActionPicker == null || aiActionPicker.IsDisposed)
            {
                aiActionPicker = new AiActionPickerPopup(configManager);
                aiActionPicker.ActionSelected += ExecuteLeftAction;
                aiActionPicker.ShowSettings += ShowSettings;
                _ = aiActionPicker.Handle;
            }

            return aiActionPicker;
        }

        trayIcon.ShowMainWindow += () =>
        {
            middleClickPopup?.Hide();
            var popup = EnsureMainPopup();
            if (popup.Visible)
                popup.Hide();
            else
                popup.ShowPopup();
        };

        // 绝不能在 ContextMenuStrip 的 Click 栈上同步 ShowDialog，否则会与菜单的
        // 模态消息循环嵌套冲突：设置窗体出不来，UI 线程卡住；本进程的 WH_MOUSE_LL
        // 钩子无法及时返回，表现为整机鼠标严重卡顿。必须等菜单关闭后再弹出。
        // （钩子已迁到专用线程后整机鼠标不再受影响，但菜单嵌套仍会导致设置窗异常。）
        trayIcon.ShowSettings += () => PostToUi(ShowSettings);
        trayIcon.ShowFileSearch += () => PostToUi(() => ShowFileSearch());

        trayIcon.ExitRequested += () =>
        {
            trayIcon.Dispose();
            aiClient.Dispose();
            Application.Exit();
        };

        // Listen for IPC messages from other instances. The pipe continuation may run on a
        // worker thread, so create and touch WinForms controls only after dispatching to UI.
        singleInstance.ArgumentReceived += message =>
        {
            if (uiDispatcher.IsDisposed || !uiDispatcher.IsHandleCreated)
                return;

            try
            {
                uiDispatcher.BeginInvoke(() =>
                {
                    if (message == "__SETTINGS__")
                    {
                        ShowSettings();
                        return;
                    }

                    var popup = EnsureMainPopup();
                    middleClickPopup?.Hide();
                    if (message == "__SHOW__")
                        popup.ShowPopup();
                    else
                        popup.HandleExternalRequest(message);
                });
            }
            catch (InvalidOperationException)
            {
                // 应用正在退出。
            }
        };
        singleInstance.StartListening();

        // Handle external request on first launch（等消息循环就绪后再弹，避免偶发不显示）
        if (openSettingsOnStart)
        {
            void OpenSettingsOnce(object? sender, EventArgs e)
            {
                Application.Idle -= OpenSettingsOnce;
                trayIcon.ShowBalloon("Quickstart", "程序已启动，正在打开设置…", ToolTipIcon.Info);
                ShowSettings();
            }

            Application.Idle += OpenSettingsOnce;
        }
        else if (externalRequest != null)
        {
            EnsureMainPopup().HandleExternalRequest(externalRequest);
        }

        // Global right-drag gesture: hold right button, drag right to show popup
        var gestureMoveTimer = new System.Windows.Forms.Timer { Interval = 16 };
        // 钩子线程写、UI 线程读：独立对象字段 + Interlocked，避免 Point 撕裂与 lambda ref 限制
        var gestureMove = new GestureMoveState();
        var initialUiPrewarmed = false;
        var deferredStartupDone = false;
        var aiPopupPrewarmTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        var popupPrewarmTimer = new System.Windows.Forms.Timer { Interval = 150 };
        var popupPrewarmPhase = 0;

        void PostToUi(Action action)
        {
            if (uiDispatcher.IsDisposed || !uiDispatcher.IsHandleCreated)
                return;

            try
            {
                uiDispatcher.BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                // 应用退出、句柄销毁期间丢弃尚未处理的消息。
            }
        }

        void PostGestureAction(Action action) => PostToUi(action);

        void ProcessPendingGestureMove()
        {
            if (Interlocked.Exchange(ref gestureMove.Pending, 0) == 0)
                return;

            var direction = (RightDragDirection)Volatile.Read(ref gestureMove.Direction);
            var point = GestureMoveState.UnpackPoint(Interlocked.Read(ref gestureMove.PackedPoint));

            if (direction == RightDragDirection.Left && aiActionPicker is { Visible: true })
            {
                aiActionPicker.HighlightAtScreenPoint(point);
            }
        }

        gestureMoveTimer.Tick += (_, _) => ProcessPendingGestureMove();

        globalHotKey.Pressed += () =>
        {
            middleClickPopup?.Hide();
            var popup = EnsureMainPopup();
            if (popup.Visible)
                popup.Hide();
            else
                popup.ShowPopup();
        };

        void ApplyRuntimeInputSettings(bool showRegistrationError)
        {
            var config = configManager.Config;
            mouseHook.UpdateSettings(
                config.RightDragEnabled,
                config.RightDragTriggerDistance,
                config.RightDragVerticalTolerance,
                config.MiddleClickEnabled);

            searchBarHotKey.TryRegister(null, out _);
            if (!globalHotKey.TryRegister(config.HotKey, out var error)
                && showRegistrationError
                && !string.IsNullOrWhiteSpace(config.HotKey))
            {
                trayIcon.ShowBalloon("Quickstart", error, ToolTipIcon.Warning);
            }
            if (fileSearchHotKey.TryRegisterFileSearch(config.FileSearchHotKey,
                out var effectiveSearchHotKey, out var searchError))
            {
                if (effectiveSearchHotKey != config.FileSearchHotKey)
                {
                    var previous = config.FileSearchHotKey;
                    config.FileSearchHotKey = effectiveSearchHotKey;
                    configManager.Save();
                    trayIcon.ShowBalloon("本地搜索快捷键已调整",
                        $"{previous} 已被占用，已改为 {effectiveSearchHotKey}。可在设置 → 快捷启动中修改。", ToolTipIcon.Info);
                }
            }
            else if (showRegistrationError)
                trayIcon.ShowBalloon("本地搜索", searchError +
                    " 可在设置 → 快捷启动中修改；仍可使用中键面板、托盘菜单和对话框底栏。", ToolTipIcon.Warning);
            var useDoubleCtrl = config.SearchBarHotKey == AppConfig.DoubleCtrl;
            if (!doubleCtrl.SetEnabled(useDoubleCtrl) && showRegistrationError)
                trayIcon.ShowBalloon("搜索条", "双击 Ctrl 监听注册失败。", ToolTipIcon.Warning);
            if (!useDoubleCtrl && !searchBarHotKey.TryRegister(config.SearchBarHotKey, out var barError) && showRegistrationError)
                trayIcon.ShowBalloon("搜索条", barError, ToolTipIcon.Warning);
        }

        fileSearchHotKey.Pressed += () =>
        {
            if (fileSearchPopup is { Visible: true }) fileSearchPopup.Hide();
            else ShowFileSearch();
        };

        ApplyRuntimeInputSettings(showRegistrationError: true);
        dialogQuickBar.Start();

        void HideInputPanels()
        {
            middleClickPopup?.Hide();
            if (mainPopup is { Visible: true }) mainPopup.Hide();
            radialMenuPopup?.HidePanels();
            if (aiActionPicker is { Visible: true }) aiActionPicker.Hide();
            if (aiPopup is { Visible: true }) aiPopup.Hide();
            if (fileSearchPopup is { Visible: true }) fileSearchPopup.Hide();
            if (dialogQuickBar.Bar.Visible) dialogQuickBar.Bar.Hide();
        }

        async void ShowFileSearch(string query = "", IntPtr sourceWindow = default, bool selectAll = true)
        {
            if (sourceWindow == IntPtr.Zero) sourceWindow = FileDialogNavigator.CaptureForegroundWindow();
            HideInputPanels();
            try
            {
                if (await dialogQuickBar.ShowSearchAsync(query, sourceWindow)) return;
                if (fileSearchPopup == null || fileSearchPopup.IsDisposed)
                    fileSearchPopup = new FileSearchPopup(configManager, launcher);
                // The quick bar has already resolved this source window.
                fileSearchPopup.ShowSearch(query, sourceWindow, detectDialog: false, selectAll: selectAll);
            }
            catch (Exception ex)
            {
                trayIcon.ShowBalloon("目录助手", ex is OperationCanceledException ? "识别超时，请重新呼出。" : ex.Message, ToolTipIcon.Warning);
            }
        }

        FileSearchPopup EnsureMiddleClickPopup() =>
            middleClickPopup ??= new FileSearchPopup(configManager, launcher, compact: true);

        void ToggleSearchBar(Point point, IntPtr sourceWindow)
        {
            if (settingsDialogOpen) return;
            if (middleClickPopup is { Visible: true }) { middleClickPopup.Hide(); return; }
            HideInputPanels();
            EnsureMiddleClickPopup().ShowMiddleSearch(point, sourceWindow);
        }

        void ToggleFromKeyboard() => ToggleSearchBar(Cursor.Position, FileDialogNavigator.CaptureForegroundWindow());
        doubleCtrl.Pressed += () => PostToUi(ToggleFromKeyboard);
        searchBarHotKey.Pressed += ToggleFromKeyboard;
        mouseHook.MiddleClicked += (point, sourceWindow) => PostToUi(() => ToggleSearchBar(point, sourceWindow));

        mouseHook.GestureTriggered += (direction, pt, sourceWindow) =>
        {
            // 低级鼠标钩子必须尽快返回。所有窗口创建、布局和显示都投递到 UI 消息队列。
            PostGestureAction(() =>
            {
                middleClickPopup?.Hide();
                if (direction == RightDragDirection.Left && !gestureMoveTimer.Enabled)
                    gestureMoveTimer.Start();

                if (direction == RightDragDirection.Left)
                {
                    if (mainPopup is { Visible: true }) mainPopup.Hide();
                    radialMenuPopup?.HidePanels();
                    if (aiPopup is { Visible: true }) aiPopup.Hide();

                    leftGestureSourceWindow = sourceWindow;
                    if (configManager.Config.LeftDragAction == LeftDragAction.EverythingSearch)
                    {
                        if (aiActionPicker is { Visible: true }) aiActionPicker.Hide();
                        _ = SearchSelectedTextInEverythingAsync(sourceWindow, duringGesture: true);
                    }
                    else
                    {
                        var picker = EnsureAiActionPicker();
                        picker.ShowAtGesturePoint(pt);
                        if (!picker.HasActions)
                            EnsureAiPopup().ShowAtGesturePoint(pt, sourceWindow);
                    }
                }
                else
                {
                    if (aiPopup is { Visible: true }) aiPopup.Hide();
                    if (aiActionPicker is { Visible: true }) aiActionPicker.Hide();
                    if (configManager.Config.RightSwipePresentation == RightSwipePresentation.RadialRing)
                    {
                        if (mainPopup is { Visible: true }) mainPopup.Hide();
                        EnsureRadialMenuPopup().ShowAtGesturePoint(pt, sourceWindow);
                    }
                    else
                    {
                        radialMenuPopup?.HidePanels();
                        EnsureMainPopup().ShowAtGesturePoint(pt, sourceWindow);
                    }
                }
            });
        };
        mouseHook.GestureMove += (direction, pt) =>
        {
            // 右滑只呼出，松手后点击选择；连续拖动选择仅保留给左滑动作面板。
            if (direction != RightDragDirection.Left)
                return;
            // 只保留最新坐标，由 16 ms UI 定时器统一处理，避免高回报率鼠标淹没消息泵。
            Volatile.Write(ref gestureMove.Direction, (int)direction);
            Interlocked.Exchange(ref gestureMove.PackedPoint, GestureMoveState.PackPoint(pt));
            Interlocked.Exchange(ref gestureMove.Pending, 1);
        };
        mouseHook.GestureReleased += (direction, pt) =>
        {
            PostGestureAction(() =>
            {
                if (direction == RightDragDirection.Left)
                {
                    Volatile.Write(ref gestureMove.Direction, (int)direction);
                    Interlocked.Exchange(ref gestureMove.PackedPoint, GestureMoveState.PackPoint(pt));
                    Interlocked.Exchange(ref gestureMove.Pending, 1);
                    ProcessPendingGestureMove();
                }

                if (direction == RightDragDirection.Right && radialMenuPopup is { Visible: true })
                    radialMenuPopup.EnterInteractiveMode();
                else if (direction == RightDragDirection.Right && mainPopup is { Visible: true })
                    mainPopup.EnterInteractiveMode();
                else if (direction == RightDragDirection.Left && aiActionPicker is { Visible: true })
                {
                    var selection = aiActionPicker.TryReleaseAtScreenPoint(pt);
                    if (selection != null)
                        ExecuteLeftAction(selection, pt);
                    else
                        // 未选中动作：面板停靠在屏幕上，进入可拖动/ESC 关闭的交互模式。
                        aiActionPicker.EnterInteractiveMode();
                }

                if (direction == RightDragDirection.Left)
                    everythingGestureSearchCts = null;
                Interlocked.Exchange(ref gestureMove.Pending, 0);
                gestureMoveTimer.Stop();
            });
        };
        mouseHook.GestureCancelled += () =>
        {
            PostGestureAction(() =>
            {
                everythingGestureSearchCts?.Cancel();
                everythingGestureSearchCts = null;
                Interlocked.Exchange(ref gestureMove.Pending, 0);
                gestureMoveTimer.Stop();
                if (mainPopup is { Visible: true }) mainPopup.Hide();
                radialMenuPopup?.HidePanels();
                if (aiActionPicker is { Visible: true }) aiActionPicker.Hide();
            });
        };
        Application.ApplicationExit += (_, _) =>
        {
            OfficePreviewPane.FilePreviewed -= recentDocuments.Record;
            OfficePreviewPane.FilePreviewed -= SearchUsage.RecordPreview;
            DisplayEnvironmentWatcher.Stop();
            gestureMoveTimer.Stop();
            gestureMoveTimer.Dispose();
            aiPopupPrewarmTimer.Stop();
            aiPopupPrewarmTimer.Dispose();
            popupPrewarmTimer.Stop();
            popupPrewarmTimer.Dispose();
            mouseHook.Dispose();
            middleClickPopup?.Dispose();
            radialMenuPopup?.Dispose();
            fileSearchPopup?.Dispose();
            everythingSearchCts?.Cancel();
            everythingSearchCts?.Dispose();
            aiClient.Dispose();
            configManager.Dispose(); // 落盘任何挂起的防抖写入
        };

        aiPopupPrewarmTimer.Tick += (_, _) =>
        {
            if (settingsDialogOpen || Application.OpenForms.Cast<Form>().Any(form => form.Visible)) return;
            aiPopupPrewarmTimer.Stop();
            if (ShouldPrewarmAiPopup(configManager.Config))
                _ = EnsureAiPopup();
        };
        popupPrewarmTimer.Tick += (_, _) =>
        {
            if (settingsDialogOpen || Application.OpenForms.Cast<Form>().Any(form => form.Visible)) return;
            try
            {
                PopupWarmup.Run(() =>
                {
                    switch (popupPrewarmPhase++)
                    {
                        case 0:
                            SearchUsage.Refresh();
                            if (configManager.Config.MiddleClickEnabled || !string.IsNullOrWhiteSpace(configManager.Config.SearchBarHotKey))
                                PopupWarmup.CreateHiddenHandles(EnsureMiddleClickPopup());
                            break;
                        case 1:
                            if (configManager.Config.RightSwipePresentation == RightSwipePresentation.RadialRing)
                                _ = EnsureRadialMenuPopup();
                            else
                                _ = EnsureMainPopup();
                            break;
                        case 2:
                            if (configManager.Config.LeftDragAction == LeftDragAction.AiActionPicker)
                                _ = EnsureAiActionPicker();
                            break;
                        case 3:
                            fileSearchPopup ??= new FileSearchPopup(configManager, launcher);
                            break;
                        case 4:
                            if (fileSearchPopup is { IsDisposed: false }) PopupWarmup.CreateHiddenHandles(fileSearchPopup);
                            break;
                        default:
                            popupPrewarmTimer.Stop();
                            if (radialMenuPopup is { IsDisposed: false }) _ = radialMenuPopup.WarmPreviewIfPreviouslyUsedAsync();
                            if (fileSearchPopup is { IsDisposed: false }) _ = fileSearchPopup.WarmPreviewIfPreviouslyUsedAsync();
                            if (middleClickPopup is { IsDisposed: false }) _ = middleClickPopup.WarmPreviewIfPreviouslyUsedAsync();
                            Perf($"popup-prewarm-done; visible={Application.OpenForms.Cast<Form>().Count(form => form.Visible)}");
                            break;
                    }
                });
            }
            catch { popupPrewarmTimer.Stop(); } // Optional warmup must never block normal opening.
        };
        Application.Idle += PrewarmInitialUi;
        Application.Idle += RunDeferredStartupOnce;

        void ExecuteLeftAction(AiActionSelection selection, Point point)
        {
            if (selection.IsPlainTextPaste)
            {
                _ = PasteClipboardAsPlainTextAsync(leftGestureSourceWindow);
            }
            else if (selection.IsScreenshotOcr)
            {
                _ = RunScreenshotOcrAsync(point);
            }
            else if (selection.IsEverythingSearch)
            {
                _ = SearchSelectedTextInEverythingAsync(leftGestureSourceWindow);
            }
            else if (selection.IsWebSearch)
            {
                _ = SearchSelectedTextOnWebAsync(selection, leftGestureSourceWindow);
            }
            else
            {
                var webPrompt = selection.IsPrompt
                    ? configManager.Config.Ai.PromptPresets.FirstOrDefault(p => p.Id == selection.Id)
                    : null;
                if (webPrompt is { Target: AiPromptTarget.Web })
                    _ = SendPromptToWebAsync(webPrompt, leftGestureSourceWindow);
                else
                    EnsureAiPopup().ShowForSelectedAction(point, leftGestureSourceWindow, selection, autoRun: true);
            }
        }

        async Task RunScreenshotOcrAsync(Point gesturePoint)
        {
            try
            {
                if (!ScreenshotOcrService.HasCredentials())
                {
                    trayIcon.ShowBalloon(
                        "Quickstart",
                        "请先在设置中填写百度 OCR 的 API Key / Secret Key。",
                        ToolTipIcon.Warning);
                    ShowSettings();
                    return;
                }

                var screen = Screen.FromPoint(gesturePoint);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var ocrConfig = configManager.Config.Ocr ?? new OcrConfig();

                // 框选是同步模态；完成后后台识别
                var text = await ScreenshotOcrService.CaptureAndRecognizeAsync(
                    ocrConfig,
                    screen,
                    status: null,
                    cts.Token);

                if (text == null)
                    return; // 取消框选

                if (string.IsNullOrWhiteSpace(text))
                {
                    trayIcon.ShowBalloon("Quickstart", "未识别到文字。", ToolTipIcon.Warning);
                    return;
                }

                await ScreenshotOcrService.SetClipboardPlainTextAsync(text, cts.Token);
                var preview = text.Length > 40 ? text[..40] + "…" : text;
                var lines = text.Split('\n').Length;
                trayIcon.ShowBalloon(
                    "Quickstart",
                    $"已复制 {text.Length} 字（{lines} 行），可直接粘贴。\n{preview}",
                    ToolTipIcon.Info);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                trayIcon.ShowBalloon("Quickstart", ex.Message, ToolTipIcon.Error);
            }
        }

        void PrewarmInitialUi(object? sender, EventArgs e)
        {
            if (initialUiPrewarmed)
                return;

            initialUiPrewarmed = true;
            Application.Idle -= PrewarmInitialUi;
            // Spread hidden native-handle creation over idle ticks. Never Show a
            // popup as a warmup: tray startup must remain silent and keep focus.
            popupPrewarmTimer.Start();
            // AI 编辑窗口较重；仅在用户配置了 API 类动作时预热
            if (ShouldPrewarmAiPopup(configManager.Config))
                aiPopupPrewarmTimer.Start();

            Perf("prewarm-done");
        }

        void RunDeferredStartupOnce(object? sender, EventArgs e)
        {
            if (deferredStartupDone)
                return;

            deferredStartupDone = true;
            Application.Idle -= RunDeferredStartupOnce;

            var exePath = Application.ExecutablePath;
            var appVersion = GetAppVersion();
            var configSnapshot = configManager.Config;

            // Shell 注册表 + 外部工具探测全部后移到后台，托盘更早就绪
            _ = Task.Run(() =>
            {
                try
                {
                    if (!ShellIntegration.IsProtocolRegistered(exePath))
                        ShellIntegration.RegisterProtocol(exePath);

                    if (configSnapshot.ShellMenuEnabled)
                    {
                        if (!ShellIntegration.IsRegistered(exePath))
                            ShellIntegration.Register(exePath);
                    }
                }
                catch
                {
                    // 注册表失败不影响主功能
                }

                try
                {
                    RunToolDetection(configManager, appVersion);
                }
                catch
                {
                    // 探测失败下次版本升级再试
                }

                Perf("deferred-startup-done");
            });
        }

        Perf("entering-run");
        // Run without a main form — tray icon keeps the app alive
        Application.Run();

        async Task PasteClipboardAsPlainTextAsync(IntPtr sourceWindow)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var pasted = await PlainTextPasteService.PasteAsync(sourceWindow, cts.Token);
                if (!pasted)
                {
                    trayIcon.ShowBalloon(
                        "Quickstart",
                        "剪贴板中没有可粘贴的文字。",
                        ToolTipIcon.Warning);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                trayIcon.ShowBalloon("Quickstart", $"纯文本粘贴失败：{ex.Message}", ToolTipIcon.Error);
            }
        }

        async Task SendPromptToWebAsync(AiPromptPreset prompt, IntPtr sourceWindow)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                // 不恢复原始剪贴板：随后要写入渲染后的文本，少一次写操作可避免 OLE 剪贴板冲突
                var captured = await aiInputCapture.CaptureFromSourceAsync(sourceWindow, cts.Token, restoreClipboard: false);

                var input = captured.Kind == AiCapturedInputKind.Files
                    ? aiFileReader.ReadFiles(captured.FilePaths, configManager.Config.Ai.MaxFileBytes).Text
                    : captured.Text;

                if (string.IsNullOrWhiteSpace(input))
                {
                    trayIcon.ShowBalloon("Quickstart", "未捕获到选中文字，已取消发送。", ToolTipIcon.Warning);
                    return;
                }

                var rendered = PromptRenderer.Render(prompt.Template, input);
                var url = string.IsNullOrWhiteSpace(configManager.Config.Ai.WebChatUrl)
                    ? "https://chat.deepseek.com/"
                    : configManager.Config.Ai.WebChatUrl;
                await WebPromptSender.SendAsync(rendered, url, autoPaste: true, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                trayIcon.ShowBalloon("Quickstart", $"发送到网页失败：{ex.Message}", ToolTipIcon.Error);
            }
        }

        async Task SearchSelectedTextInEverythingAsync(IntPtr sourceWindow, bool duringGesture = false)
        {
            everythingSearchCts?.Cancel();
            // 捕获选区 + 启动/前置 Everything 需要更长时间（微信切前台 + 单实例 IPC）
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            everythingSearchCts = cts;
            if (duringGesture)
                everythingGestureSearchCts = cts;

            // 捕获期间抑制剪贴板历史：避免 Clear/Ctrl+C/Restore 触发监听与捕获抢同一把剪贴板锁
            clipboardHistory.BeginCaptureSuppress();
            try
            {
                var captured = await aiInputCapture.CaptureFromSourceAsync(
                    sourceWindow,
                    cts.Token,
                    waitForRightButtonRelease: !duringGesture);

                cts.Token.ThrowIfCancellationRequested();
                if (captured.Kind != AiCapturedInputKind.Text || string.IsNullOrWhiteSpace(captured.Text))
                {
                    ShowFileSearch(sourceWindow: sourceWindow);
                    return;
                }
                ShowFileSearch(EverythingLauncher.NormalizeQuery(captured.Text), sourceWindow);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                trayIcon.ShowBalloon("Quickstart", $"Everything 搜索失败：{ex.Message}", ToolTipIcon.Error);
            }
            finally
            {
                clipboardHistory.EndCaptureSuppress();
                if (ReferenceEquals(everythingSearchCts, cts))
                    everythingSearchCts = null;
                if (ReferenceEquals(everythingGestureSearchCts, cts))
                    everythingGestureSearchCts = null;
                cts.Dispose();
            }
        }

        async Task SearchSelectedTextOnWebAsync(AiActionSelection selection, IntPtr sourceWindow)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var captured = await aiInputCapture.CaptureFromSourceAsync(
                    sourceWindow,
                    cts.Token,
                    restoreClipboard: true);

                if (captured.Kind != AiCapturedInputKind.Text || string.IsNullOrWhiteSpace(captured.Text))
                {
                    trayIcon.ShowBalloon("Quickstart", "未捕获到选中文字。", ToolTipIcon.Warning);
                    return;
                }

                var query = Uri.EscapeDataString(EverythingLauncher.NormalizeQuery(captured.Text));
                var url = selection.UrlTemplate.Replace(
                    "{query}",
                    query,
                    StringComparison.OrdinalIgnoreCase);

                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https"))
                {
                    trayIcon.ShowBalloon("Quickstart", $"“{selection.Name}”的网址模板无效。", ToolTipIcon.Warning);
                    return;
                }

                ProcessLauncher.OpenUrl(url);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                trayIcon.ShowBalloon("Quickstart", $"网页查询失败：{ex.Message}", ToolTipIcon.Error);
            }
        }

        void ShowSettings()
        {
            middleClickPopup?.Hide();
            // 防止托盘/快捷方式/IPC 重复触发时叠多个设置窗
            if (settingsDialogOpen)
            {
                foreach (Form form in Application.OpenForms)
                {
                    if (form is SettingsForm { IsDisposed: false })
                    {
                        form.BringToFront();
                        form.Activate();
                        break;
                    }
                }
                return;
            }

            settingsDialogOpen = true;
            try
            {
                using var settingsForm = new SettingsForm(configManager, clipboardHistory);
                if (DialogPresenter.ShowModal(settingsForm) == DialogResult.OK)
                {
                    ApplyRuntimeInputSettings(showRegistrationError: true);
                    clipboardHistory.ApplyConfigLimits();
                    if (mainPopup is { IsDisposed: false })
                    {
                        mainPopup.ReloadTabOrderFromConfig();
                        mainPopup.RefreshList();
                    }
                }
            }
            finally
            {
                settingsDialogOpen = false;
            }
        }

        void ShowAiSettings(Form? owner)
        {
            using var settingsForm = new AiSettingsForm(configManager);
            try
            {
                DialogPresenter.ShowModal(settingsForm, owner);
            }
            finally
            {
                if (aiPopup is { IsDisposed: false })
                {
                    aiPopup.RefreshSelectors();
                    if (owner is AiPopup)
                        aiPopup.Activate();
                }
            }
        }
    }

    /// <summary>
    /// 把已打开的窗体夹回它当前所在显示器的可见工作区。
    /// 分辨率变小或显示器被拔掉后，窗口可能整体落在屏幕外，仅靠用户拖动无法找回。
    /// </summary>
    private static void EnsureFormVisibleOnScreen(Form form)
    {
        if (form.IsDisposed || !form.IsHandleCreated)
            return;

        var screen = Screen.FromHandle(form.Handle);
        var area = screen.WorkingArea;
        var margin = UiScaleHelper.Scale(form, 8);
        var x = Math.Max(area.Left + margin, Math.Min(form.Left, area.Right - form.Width - margin));
        var y = Math.Max(area.Top + margin, Math.Min(form.Top, area.Bottom - form.Height - margin));

        var target = new Point(x, y);
        if (form.Location != target)
            form.Location = target;
    }

    /// <summary>
    /// 后台探测 TC/DOpus/Everything：路径为空时才探测；本版本已探测过且仍空则跳过。
    /// </summary>
    private static void RunToolDetection(ConfigManager configManager, string appVersion)
    {
        var config = configManager.Config;
        var alreadyAttemptedThisVersion = string.Equals(
            config.ToolDetectionAttemptedVersion,
            appVersion,
            StringComparison.OrdinalIgnoreCase);

        var changed = false;

        if (string.IsNullOrEmpty(config.TotalCommanderPath) && !alreadyAttemptedThisVersion)
        {
            var detectedTc = TcDetector.Detect();
            if (detectedTc != null)
            {
                config.TotalCommanderPath = detectedTc;
                changed = true;
            }
        }

        if (string.IsNullOrEmpty(config.DirectoryOpusPath) && !alreadyAttemptedThisVersion)
        {
            var detectedDopus = DopusDetector.Detect();
            if (detectedDopus != null)
            {
                config.DirectoryOpusPath = detectedDopus;
                changed = true;
            }
        }

        if (string.IsNullOrEmpty(config.EverythingPath) && !alreadyAttemptedThisVersion)
        {
            var detectedEverything = EverythingDetector.Detect();
            if (detectedEverything != null)
            {
                config.EverythingPath = detectedEverything;
                changed = true;
            }
        }

        // 无论是否找到，都记下本版本已探测，避免未安装工具的用户每次启动都重扫
        if (!alreadyAttemptedThisVersion)
        {
            config.ToolDetectionAttemptedVersion = appVersion;
            changed = true;
        }

        if (changed)
            configManager.Save();
    }

    private static bool ShouldPrewarmAiPopup(AppConfig config)
    {
        // 左滑直接 Everything 且没有 API 类 Prompt/Skill 时跳过 AiPopup 预热
        if (config.LeftDragAction == LeftDragAction.EverythingSearch)
        {
            var ai = config.Ai;
            var hasApiPrompt = ai.PromptPresets.Any(p => p.Target == AiPromptTarget.Api);
            var hasSkill = ai.Skills.Count > 0;
            if (!hasApiPrompt && !hasSkill)
                return false;
        }

        return true;
    }

    private static string GetAppVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null
            ? "0.0.0"
            : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}

/// <summary>手势移动跨线程状态（钩子线程写、UI 定时器读）。</summary>
file sealed class GestureMoveState
{
    public long PackedPoint;
    public int Direction = (int)RightDragDirection.Right;
    public int Pending;

    public static long PackPoint(Point pt) => ((long)pt.Y << 32) | (uint)pt.X;
    public static Point UnpackPoint(long packed) => new((int)packed, (int)(packed >> 32));
}

/// <summary>启动打点：QUICKSTART_PERF=1 时追加写入 %LOCALAPPDATA%\Quickstart\startup-trace.log</summary>
file static class StartupPerf
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Quickstart",
        "startup-trace.log");

    private static readonly object Lock = new();

    public static void Log(string milestone, long elapsedMs)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\t+{elapsedMs}ms\t{milestone}{Environment.NewLine}";
            lock (Lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath, line);
            }
        }
        catch
        {
            // 打点失败不影响功能
        }
    }
}
