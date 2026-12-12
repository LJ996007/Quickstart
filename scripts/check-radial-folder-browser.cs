// Run: dotnet run --file scripts/check-radial-folder-browser.cs
#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property PublishTrimmed=false
#:property SelfContained=true
#:property RuntimeIdentifier=win-x64
#:project ../Quickstart/Quickstart.csproj

using System.Collections;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.Models;

static class RadialFolderBrowserChecks
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static Func<string>? describeBrowser;
    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("user32.dll")] static extern IntPtr SetActiveWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    static object? Call(object owner, string name, params object?[] args) =>
        owner.GetType().GetMethod(name, Flags)!.Invoke(owner, args);
    static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Flags)!.GetValue(owner)!;
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message + " " + describeBrowser?.Invoke());
    }

    static void WaitFor(Func<bool> condition, string message)
    {
        var timeout = Stopwatch.StartNew();
        // 读系统剪贴板有时会短暂失败，第一次读到预期结果就结束等待。
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (condition()) return;
            Application.DoEvents();
            Thread.Sleep(15);
        }
        Check(condition(), message);
    }

    [STAThread]
    static int Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => { Console.Error.WriteLine(e.Exception); Environment.Exit(1); };
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        // Exercise async directory reads on a running WinForms UI context, as in the tray process.
        var result = 0;
        void Start(object? sender, EventArgs args)
        {
            Application.Idle -= Start;
            try { Run(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); result = 1; }
            finally { Application.ExitThread(); }
        }
        Application.Idle += Start;
        Application.Run();
        return result;
    }

    static void Run()
    {
        var scratch = Path.GetFullPath("artifacts/debug/checks/radial-folder-browser");
        var configRoot = Path.Combine(scratch, Guid.NewGuid().ToString("N"));
        AppPaths.SetRootForTests(configRoot);
        var root = Path.Combine(configRoot, "项目归档");
        var year = Path.Combine(root, "2026");
        var contract = Path.Combine(year, "采购");
        Directory.CreateDirectory(contract);
        CheckRecentParent(contract, configRoot);
        File.WriteAllText(Path.Combine(root, "计划.txt"), "");
        // The preview starts reading on the first click, so its DOCX fixture must be readable.
        using (var docx = ZipFile.Open(Path.Combine(root, "报告.docx"), ZipArchiveMode.Create))
        {
            void AddPart(string name, string xml)
            {
                using var writer = new StreamWriter(docx.CreateEntry(name).Open());
                writer.Write(xml);
            }
            AddPart("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
                """);
            AddPart("_rels/.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
                """);
            AddPart("word/document.xml", """
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>报告</w:t></w:r></w:p></w:body></w:document>
                """);
        }
        foreach (var document in new[] { "清单.xlsx", "演示.pptx", "采购文件.pdf" })
            File.WriteAllText(Path.Combine(root, document), "");
        File.WriteAllText(Path.Combine(year, "合同.txt"), "");
        File.WriteAllText(Path.Combine(contract, "合同.txt"), "");
        Directory.CreateDirectory(Path.Combine(root, "空目录"));
        Directory.SetLastWriteTimeUtc(year, DateTime.UtcNow.AddDays(-5));
        File.SetLastWriteTimeUtc(Path.Combine(root, "报告.docx"), DateTime.UtcNow.AddHours(1));
        var single = LocalFolderBrowser.ReadAsync(root, "合同", 0, 0, 1, CancellationToken.None).GetAwaiter().GetResult();
        var deep = LocalFolderBrowser.ReadAsync(root, "合同", 0, 0, 1, CancellationToken.None,
            includeSubfolders: true).GetAwaiter().GetResult();
        Check(single.Total == 0 && deep.Total == 2 && deep.Items.All(item => item.Name == "合同.txt"),
            "Recursive scope changed the default or missed folders that don't match the search");

        using var config = new ConfigManager();
        config.Config.RememberLastView = false;
        config.Config.Entries.Clear();
        for (var i = 0; i < 25; i++)
            config.Config.Entries.Add(new QuickEntry
            {
                Name = i == 5 ? "轮盘长标题显示测试文件夹名称继续显示" : $"目录 {i:00}",
                Path = root, Type = EntryType.Folder
            });
        var wheelType = typeof(ProcessLauncher).Assembly.GetType("Quickstart.UI.RadialMenuPopup")!;
        using var wheel = (Form)Activator.CreateInstance(wheelType, config, new ProcessLauncher(config), null)!;
        var screen = Screen.PrimaryScreen!;
        var anchor = new Point(screen.WorkingArea.Right - 3, screen.WorkingArea.Bottom - 3);
        Call(wheel, "ShowAtGesturePoint", anchor, IntPtr.Zero);
        Call(wheel, "EnterInteractiveMode");
        Call(wheel, "TryScrollList", 5, null);
        var scroll = Field<int>(wheel, "_scrollIndex");
        Check(scroll == 5, "Could not scroll the saved-folder list");
        var wheelItems = Field<IEnumerable>(wheel, "_items").Cast<object>().ToArray();
        var slot = wheelItems[scroll];
        var row = (RectangleF)slot.GetType().GetProperty("TargetBounds")!.GetValue(slot)!;
        var arrow = (RectangleF)Call(wheel, "FolderArrowBounds", row)!;
        Check(arrow.Width >= row.Width / 3 && arrow.Width < row.Width / 2 && Math.Abs(row.Right - arrow.Right) < .1f,
            "The right-hand folder action must use about a third of the row without taking over the name");
        var point = new Point((int)Math.Ceiling(arrow.Left) + 4, (int)(arrow.Top + arrow.Height / 2));
        Check(row.Right - point.X > 30f * wheel.DeviceDpi / 96f, "The test click must lie outside the old arrow region");
        Call(wheel, "RenderLayered", false);
        var wheelFrame = Field<Bitmap>(wheel, "_layerBmp");
        var textStart = point.X;
        var textEnd = (int)(row.Right - 36f * wheel.DeviceDpi / 96f);
        Check(Enumerable.Range(textStart, textEnd - textStart).Any(x =>
            Enumerable.Range((int)row.Top + 5, (int)(row.Height * .43f)).Any(y =>
            {
                var pixel = wheelFrame.GetPixel(x, y);
                return pixel.A > 240 && pixel.R < 150 && pixel.G < 150 && pixel.B < 150;
            })), "The widened hit area must still render the folder name");
        Call(wheel, "OnInteractiveMouseDown", null, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));

        var browser = Field<Form>(wheel, "_folderBrowser");
        Check(!wheel.Visible && browser.Visible && screen.WorkingArea.Contains(browser.Bounds),
            $"Arrow must replace the wheel at the bottom-right edge: wheel={wheel.Visible}, browser={browser.Visible}, bounds={browser.Bounds}, work={screen.WorkingArea}");
        Check(HasRoundedCorners(browser.Handle), "The folder browser must use rounded window corners");
        if (Environment.GetCommandLineArgs().Contains("--layout-only"))
        {
            var list = Field<ListView>(browser, "_results");
            var dpi = browser.DeviceDpi / 96d;
            Check(browser.Width >= Math.Min(screen.WorkingArea.Width, (int)(540 * dpi)) &&
                list.Columns[0].Width > list.ClientSize.Width / 2 && list.ShowItemToolTips,
                "Folder layout must prioritize names and size to its display");
            Console.WriteLine($"PASS folder layout on {screen.WorkingArea.Size} at {browser.DeviceDpi} DPI: {browser.Bounds}");
            return;
        }
        // Keep the fixture open if another app takes foreground while these synthetic inputs run.
        var dismiss = browser.GetType().GetMethod("OnBrowserDeactivate", Flags)!;
        browser.Deactivate -= (EventHandler)dismiss.CreateDelegate(typeof(EventHandler), browser);
        var results = Field<ListView>(browser, "_results");
        var query = Field<TextBox>(browser, "_query");
        var scope = Field<CheckBox>(browser, "_includeSubfolders");
        var status = Field<Label>(browser, "_status");
        describeBrowser = () => $"visible={browser.Visible}, folder={Field<string>(browser, "_folder")}, " +
            $"page={Field<FileSearchPage?>(browser, "_page")?.Total}, rows={results.Items.Count}, status={status.Text}";
        var search = Field<TableLayoutPanel>(browser, "_search");
        var grip = Field<Control>(browser, "_dragGrip");
        var navigation = Field<TableLayoutPanel>(browser, "_navigation");
        var breadcrumb = Field<Button>(browser, "_breadcrumb");
        Check(grip.Width > 0 && navigation.ClientRectangle.Contains(grip.Bounds) &&
            grip.Left >= breadcrumb.Right && grip.Cursor == Cursors.SizeAll, "The drag grip overlaps the clickable path");
        var originalLocation = browser.Location;
        Call(browser, "BeginDrag", grip, new MouseEventArgs(MouseButtons.Left, 1, 15, 15, 0));
        Check(grip.Capture, "Drag grip did not capture the pointer");
        Call(browser, "MoveDrag", grip, new MouseEventArgs(MouseButtons.Left, 0, -45, -25, 0));
        Call(browser, "EndDrag", grip, new MouseEventArgs(MouseButtons.Left, 1, 15, 15, 0));
        Check(browser.Location == new Point(originalLocation.X - 60, originalLocation.Y - 40) && !grip.Capture,
            "Dragging did not move the browser or release pointer capture");
        Check(search.ClientRectangle.Contains(scope.Bounds) && search.ClientRectangle.Contains(query.Parent!.Bounds)
            && query.Parent.ClientRectangle.Contains(query.Bounds), "The search row clips its text field or scope toggle");
        WaitFor(() => Field<FileSearchPage?>(browser, "_page")?.Total == 7, "Root contents did not load");
        Check(results.Items[0].Text == "报告.docx", "Unused entries must be sorted by modification date");
        var icons = Field<ImageList>(browser, "_icons");
        var visibleIconKeys = results.Items.Cast<ListViewItem>().Select(item => item.ImageKey).ToHashSet();
        Check(visibleIconKeys.SetEquals(["folder", "file.txt", "file.docx", "file.xlsx", "file.pptx", "file.pdf"])
            && visibleIconKeys.All(icons.Images.ContainsKey), "Files must display icons keyed by extension");
        icons.ImageSize = new Size(16, 16);
        Call(browser, "RefreshDisplay");
        Check(results.Items.Cast<ListViewItem>().All(item => icons.Images.ContainsKey(item.ImageKey)),
            "Existing rows lost their icons after rebuilding the image list");
        var menu = Field<ContextMenuStrip>(browser, "_menu");
        Check(results.ContextMenuStrip == menu && menu.Items.Count == 4,
            "The results list must expose the copy menu for the selected entry");
        var reportRow = results.Items.Cast<ListViewItem>().Single(item => item.Text == "报告.docx");
        results.SelectedItems.Clear();
        Call(browser, "OnResultMouseDown", null, new MouseEventArgs(MouseButtons.Right, 1,
            reportRow.SubItems[0].Bounds.Left + 4, reportRow.Bounds.Top + reportRow.Bounds.Height / 2, 0));
        Check(results.SelectedItems.Count == 1 && results.SelectedItems[0] == reportRow,
            "Right-clicking a row must select it before the menu opens");
        Call(browser, "OnMenuOpening", new System.ComponentModel.CancelEventArgs());
        Check(menu.Items[2].Text == "复制文件（Ctrl+C）", "The copy command must name the selected file");
        // 工作站锁屏等情况下系统剪贴板不可用，只校验菜单与选择状态。
        if (ClipboardAvailable())
        {
            Call(browser, "CopySelectedFile");
            WaitFor(() => ReadFileDrop().SequenceEqual([Path.Combine(root, "报告.docx")]),
                "Copying must put the real file on the clipboard so Explorer can paste it");
            Check(status.Text.StartsWith("已复制文件", StringComparison.Ordinal), "Copying a file must confirm in the status bar");
            Call(browser, "CopySelectedPath");
            WaitFor(() => ReadClipboardText() == Path.Combine(root, "报告.docx"),
                "Copy path did not put the full path on the clipboard");
            var folderRowInClipboard = results.Items.Cast<ListViewItem>().Single(item => item.Text == "2026");
            results.SelectedItems.Clear();
            folderRowInClipboard.Selected = true;
            Call(browser, "CopySelectedFile");
            WaitFor(() => ReadFileDrop().SequenceEqual([Path.Combine(root, "2026")]),
                "Copying a folder must place the directory itself on the clipboard");
        }
        else Console.WriteLine("SKIP clipboard checks: the system clipboard is unavailable in this session");
        var folderRowTest = results.Items.Cast<ListViewItem>().Single(item => item.Text == "2026");
        results.SelectedItems.Clear();
        folderRowTest.Selected = true;
        Call(browser, "OnMenuOpening", new System.ComponentModel.CancelEventArgs());
        Check(menu.Items[0].Text == "进入文件夹（Enter）" && menu.Items[2].Text == "复制文件夹（Ctrl+C）",
            "The menu must switch to folder wording for a directory row");
        using (var bitmap = new Bitmap(browser.Width, browser.Height))
        {
            browser.DrawToBitmap(bitmap, browser.ClientRectangle);
            bitmap.Save(Path.Combine(scratch, "directory-file-icons.png"));
        }

        // 单击文件 = 内置预览，双击 = 默认程序打开，Ctrl+单击 = 定位所在文件夹。
        var resolveClick = browser.GetType().GetMethod("ResolveClick",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        string Decision(bool isFolder, bool arrow, bool reveal, bool open) =>
            resolveClick.Invoke(null, [isFolder, arrow, reveal, open])!.ToString()!;
        Check(Decision(false, false, false, false) == "Preview", "Single click must preview a file");
        Check(Decision(false, false, false, true) == "OpenFile", "Double click must open with the default program");
        Check(Decision(false, false, true, false) == "Reveal" && Decision(true, true, true, false) == "Reveal",
            "Ctrl+click must reveal the containing folder, files and folders alike");
        Check(Decision(true, true, false, false) == "EnterFolder" && Decision(true, false, false, true) == "OpenFolder",
            "Folder clicks must still enter or open the folder");
        var compactBounds = browser.Bounds;
        var nameCell = reportRow.SubItems[0].Bounds;
        results.SelectedItems.Clear();
        reportRow.Selected = true;
        browser.Deactivate += (EventHandler)dismiss.CreateDelegate(typeof(EventHandler), browser);
        browser.Activate();
        results.Focus();
        Call(browser, "OnResultClick", null, new MouseEventArgs(MouseButtons.Left, 1,
            nameCell.Left + 4, nameCell.Top + nameCell.Height / 2, 0));
        var side = Field<Quickstart.UI.OfficePreviewPane>(browser, "_preview");
        var previewPopup = Field<Form>(browser, "_previewPopup");
        Check(browser.Visible && results.Focused && previewPopup.Visible && side.FindForm() == previewPopup
            && previewPopup != browser && previewPopup.Owner == null && browser.Bounds == compactBounds
            && Field<string>(side, "_path") == Path.Combine(root, "报告.docx") && screen.WorkingArea.Contains(previewPopup.Bounds),
            "A click must open an independent preview without resizing or deactivating the directory");
        previewPopup.Activate();
        Application.DoEvents();
        Check(browser.Visible && previewPopup.Visible && GetActiveWindow() == previewPopup.Handle,
            "Activating the preview dismissed the directory");
        browser.Activate();
        results.Focus();
        Application.DoEvents();
        Check(browser.Visible && previewPopup.Visible && results.Focused, "Returning to the list dismissed the preview");
        var reader = Field<Task>(side, "_previewTask");
        Call(browser, "ProcessCmdKey", new Message(), Keys.Space);
        WaitFor(() => Field<Form?>(browser, "_previewPopup") is { Visible: true }, "Space did not enlarge the preview");
        var pane = Field<Quickstart.UI.OfficePreviewPane>(previewPopup, "_pane");
        Check(side == pane && ReferenceEquals(reader, Field<Task>(pane, "_previewTask")), "Space restarted the preview");
        Check(!browser.Visible && previewPopup.ShowInTaskbar && !previewPopup.TopMost,
            "The preview must replace the directory with a regular taskbar window");
        Check(screen.WorkingArea.Contains(previewPopup.Bounds), "The preview window left the working area");
        var previewMinWidth = (int)(760 * previewPopup.DeviceDpi / 96d);
        Check(previewPopup.Width >= Math.Min(previewMinWidth, screen.WorkingArea.Width - 16)
            && previewPopup.Height >= (int)(600 * previewPopup.DeviceDpi / 96d),
            $"The preview window is too small to read: {previewPopup.Size}");
        WaitFor(() => (string?)pane.GetType().GetField("_path", Flags)!.GetValue(pane)
                == Path.Combine(root, "报告.docx"),
            "The preview window did not receive the clicked file");
        using (var bitmap = new Bitmap(previewPopup.Width, previewPopup.Height))
        {
            previewPopup.DrawToBitmap(bitmap, previewPopup.ClientRectangle);
            bitmap.Save(Path.Combine(scratch, "directory-preview.png"));
        }

        var pin = Field<Button>(pane, "_pin");
        Check(pin.Visible, "The preview window must offer a pin-to-front button");
        using (var other = new Form())
        {
            other.Show();
            other.Activate();
            SetActiveWindow(other.Handle);
            WaitFor(() => GetActiveWindow() == other.Handle, "Another window could not take focus");
            Check(previewPopup.Visible && !browser.Visible && Field<string>(pane, "_path") == Path.Combine(root, "报告.docx"),
                "Unpinned preview lost its file when another window took focus");
        }
        pin.PerformClick();
        Check(pane.Pinned && previewPopup.TopMost, "Pin must change the window z-order");
        pin.PerformClick();
        Check(!previewPopup.TopMost && previewPopup.Visible, "Unpin must restore normal z-order");
        var back = Field<Button>(pane, "_back");
        back.PerformClick();
        Check(!previewPopup.Visible && browser.Visible && browser.TopMost && reportRow.Selected && browser.Bounds == compactBounds,
            "Back must restore the selected file and original directory bounds");

        var click = new MouseEventArgs(MouseButtons.Left, 1, nameCell.Left + 4, nameCell.Top + nameCell.Height / 2, 0);
        Call(browser, "OnResultClick", results, click);
        var maximize = Field<Button>(side, "_maximize");
        maximize.PerformClick();
        WaitFor(() => previewPopup.Visible && !browser.Visible && previewPopup.WindowState == FormWindowState.Maximized,
            "Maximize did not show the preview on its own");
        maximize.PerformClick();
        Check(previewPopup.WindowState == FormWindowState.Normal, "Preview did not restore to normal size");
        Call(browser, "ShowFolder", year, "另一目录", browser.Bounds);
        WaitFor(() => browser.Visible && results.Items.Count == 2, "Could not browse another folder");
        Check(previewPopup.Visible, "Opening another folder closed the background preview");
        back.PerformClick();
        WaitFor(() => browser.Visible && !previewPopup.Visible && results.SelectedItems.Count == 1 &&
            results.SelectedItems[0].Text == "报告.docx" && Field<string>(browser, "_folder") == root,
            "Back restored the wrong directory or selection after the browser was reused");

        // 不支持预览的类型不弹窗，只在底部状态栏说明。
        var txtRow = results.Items.Cast<ListViewItem>().Single(item => item.Text == "计划.txt");
        var txtCell = txtRow.SubItems[0].Bounds;
        results.SelectedItems.Clear();
        txtRow.Selected = true;
        Call(browser, "OnResultClick", null, new MouseEventArgs(MouseButtons.Left, 1,
            txtCell.Left + 4, txtCell.Top + txtCell.Height / 2, 0));
        WaitFor(() => status.Text.Contains("暂不支持预览"), "An unsupported file must explain itself instead of previewing");
        Check(!previewPopup.Visible, "An unsupported file must not pop up the preview window");
        Check(browser.Visible, "An unsupported file must leave the directory open");
        var child = results.Items.Cast<ListViewItem>().Single(item => item.Text == "2026");
        var arrowCell = child.SubItems[2].Bounds;
        Check(arrowCell.Width >= 60, "The expanded folder action must span the right-hand hit area");
        var arrowPoint = new Point(arrowCell.Left + 4, arrowCell.Top + arrowCell.Height / 2);
        var hit = results.HitTest(arrowPoint);
        Check(hit.Item == child && hit.SubItem == child.SubItems[2],
            $"The folder arrow is not reachable: cell={arrowCell}, client={results.ClientSize}, hit={hit.Item?.Text}/{hit.SubItem?.Text}");
        Call(browser, "OnResultClick", null, new MouseEventArgs(MouseButtons.Left, 1,
            arrowPoint.X, arrowPoint.Y, 0));
        WaitFor(() => Field<FileSearchPage?>(browser, "_page")?.Total == 2 && Field<string>(browser, "_folder") == year,
            "The child-folder arrow did not enter that folder");
        Check(!Field<Form?>(browser, "_previewPopup")!.Visible,
            "Entering another folder must close the unpinned preview");
        Call(browser, "EnterFolder", contract);
        WaitFor(() => Field<FileSearchPage?>(browser, "_page")?.Total == 1 &&
            results.Items.Count == 1 && results.Items[0]?.Text == "合同.txt",
            "Grandchild contents did not load");
        Call(browser, "GoBack");
        WaitFor(() => Field<string>(browser, "_folder") == year && Field<FileSearchPage?>(browser, "_page")?.Total == 2,
            "Back lost the previous folder view");
        Call(browser, "GoBack");
        WaitFor(() => Field<string>(browser, "_folder") == root && Field<FileSearchPage?>(browser, "_page")?.Total == 7,
            "Back lost the root folder view");
        Check(Field<FileSearchPage>(browser, "_page").Items[0].Name == "2026",
            "The most recently visited directory must move above newer unvisited files");

        query.Text = "合同";
        WaitFor(() => status.Text == "未找到匹配项", "Current-layer search should not show nested files");
        scope.Checked = true;
        WaitFor(() => results.Items.Count == 2, "Recursive scope did not locate both matching files");
        Check(results.Items.Cast<ListViewItem>().Select(item => item.SubItems[1].Text)
            .ToHashSet().SetEquals(["2026", Path.Combine("2026", "采购")]), "Relative paths did not identify the duplicate names");
        using (var bitmap = new Bitmap(browser.Width, browser.Height))
        {
            browser.DrawToBitmap(bitmap, browser.ClientRectangle);
            bitmap.Save(Path.Combine(scratch, "directory-search.png"));
        }

        query.Text = "合同 采购";
        WaitFor(() => results.Items.Count == 1 && results.Items[0].SubItems[1].Text == Path.Combine("2026", "采购"),
            "Search did not match the parent project and the file in different path components");
        scope.Checked = false;
        query.Text = "无此文件";
        query.Text = "计划";
        WaitFor(() => results.Items.Count == 1 && results.Items[0].Text == "计划.txt", "Stale requests replaced the newest filter");
        Call(browser, "GoBack");
        Check(wheel.Visible && !browser.Visible && Field<int>(wheel, "_scrollIndex") == scroll, "Back did not restore the wheel scroll position");
        Call(wheel, "HidePanels");
        Console.WriteLine("PASS file-type icons, drag grip, edge placement, three levels, scroll restoration, relative paths, search scope, right-click copy and click-to-preview");
    }

    static bool HasRoundedCorners(IntPtr handle)
    {
        // Win11 由 DWM 圆角，旧系统回退到 FormStyler 设置的圆角 Region。
        if (DwmGetWindowAttribute(handle, 33, out var preference, sizeof(int)) == 0 && preference == 2)
            return true;
        return false;
    }

    static string[] ReadFileDrop()
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try { return Clipboard.GetFileDropList().Cast<string>().ToArray(); }
            catch (Exception) { Thread.Sleep(120); }
        }
        return [];
    }

    static string ReadClipboardText()
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try { return Clipboard.GetText(); }
            catch (Exception) { Thread.Sleep(120); }
        }
        return "";
    }

    static bool ClipboardAvailable()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try { Clipboard.SetText("quickstart clipboard probe"); return true; }
            catch (Exception) { Thread.Sleep(200); }
        }
        return false;
    }

    private static void CheckRecentParent(string target, string fixtureRoot)
    {
        var linkPath = Path.Combine(fixtureRoot, "最近用过.lnk");
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        object? shortcut = null;
        try
        {
            shortcut = ((dynamic)shell).CreateShortcut(linkPath);
            ((dynamic)shortcut).TargetPath = target;
            ((dynamic)shortcut).Save();
        }
        finally
        {
            if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
        var assembly = typeof(ProcessLauncher).Assembly;
        var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var resolver = assembly.GetType("Quickstart.Core.WindowsRecentFolders")!.GetMethod("ReadShortcutTarget", flags, [typeof(string)])!;
        var resolved = (string)resolver.Invoke(null, [linkPath])!;
        var parent = assembly.GetType("Quickstart.UI.FolderPathLabel")!.GetMethod("ParentName", flags)!;
        Check(resolved == target && (string)parent.Invoke(null, [resolved])! == "2026",
            "The recent-folder label must use the real target's parent, not the shortcut's parent");
    }
}
