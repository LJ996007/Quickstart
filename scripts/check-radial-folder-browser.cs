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
        File.WriteAllText(Path.Combine(root, "说明.md"), "# 预览说明");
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
        var ext = (RectangleF)Call(wheel, "ExternalActionBounds", row)!;
        Check(ext.Width > 0 && ext.Width < row.Width / 3 && ext.Right <= row.Right,
            "The right-hand external-open button must sit cleanly on the right edge without taking over the name");
        // Click main folder row -> opens single-window folder browser.
        var point = new Point((int)(row.Left + row.Width * 0.45f), (int)(row.Top + row.Height / 2));
        Call(wheel, "RenderLayered", false);
        var wheelFrame = Field<Bitmap>(wheel, "_layerBmp");
        var textStart = (int)(row.Left + 36f * wheel.DeviceDpi / 96f);
        var textEnd = (int)(ext.Left - 4f * wheel.DeviceDpi / 96f);
        Check(Enumerable.Range(textStart, Math.Max(1, textEnd - textStart)).Any(x =>
            Enumerable.Range((int)row.Top + 5, (int)(row.Height * .43f)).Any(y =>
            {
                var pixel = wheelFrame.GetPixel(x, y);
                return pixel.A > 240 && pixel.R < 150 && pixel.G < 150 && pixel.B < 150;
            })), "The folder row must render the folder name cleanly");
        Call(wheel, "OnInteractiveMouseDown", null, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));

        var browser = Field<Form>(wheel, "_folderBrowser");
        Check(!wheel.Visible && browser.Visible && screen.WorkingArea.Contains(browser.Bounds),
            $"Clicking folder must replace the wheel at the bottom-right edge: wheel={wheel.Visible}, browser={browser.Visible}, bounds={browser.Bounds}, work={screen.WorkingArea}");
        Check(HasRoundedCorners(browser.Handle), "The folder browser must use rounded window corners");
        if (Environment.GetCommandLineArgs().Contains("--layout-only"))
        {
            var list = Field<ListView>(browser, "_results");
            var dpi = browser.DeviceDpi / 96d;
            Check(browser.Width >= Math.Min(screen.WorkingArea.Width, (int)(400 * dpi)) &&
                list.Columns[0].Width > list.ClientSize.Width / 2 && list.ShowItemToolTips,
                "Folder layout must prioritize names and size to its display");
            Console.WriteLine($"PASS folder layout on {screen.WorkingArea.Size} at {browser.DeviceDpi} DPI: {browser.Bounds}");
            return;
        }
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
        WaitFor(() => Field<FileSearchPage?>(browser, "_page")?.Total == 8, "Root contents did not load");
        Check(results.Items[0].Text == "报告.docx", "Unused entries must be sorted by modification date");
        var icons = Field<ImageList>(browser, "_icons");
        var visibleIconKeys = results.Items.Cast<ListViewItem>().Select(item => item.ImageKey).ToHashSet();
        Check(visibleIconKeys.SetEquals(["folder", "file.txt", "file.docx", "file.xlsx", "file.pptx", "file.pdf", "file.md"])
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
        Check(menu.Items[0].Text == "外部文件管理器打开" && menu.Items[2].Text == "复制文件夹（Ctrl+C）",
            "The menu must switch to folder wording for a directory row");
        using (var bitmap = new Bitmap(browser.Width, browser.Height))
        {
            browser.DrawToBitmap(bitmap, browser.ClientRectangle);
            bitmap.Save(Path.Combine(scratch, "directory-file-icons.png"));
        }

        // 默认单击预览/进目录、双击外部程序打开、点 ↗ 外部打开文件夹、Ctrl+单击定位所在位置。
        var resolveClick = browser.GetType().GetMethod("ResolveClick",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        string Decision(bool isFolder, bool externalBtn, bool reveal, bool open) =>
            resolveClick.Invoke(null, [isFolder, externalBtn, reveal, open])!.ToString()!;
        Check(Decision(false, false, false, false) == "Preview", "Single click must preview a file");
        Check(Decision(false, false, false, true) == "OpenFile", "Double click must open with the default program");
        Check(Decision(false, false, true, false) == "Reveal" && Decision(true, true, true, false) == "Reveal",
            "Ctrl+click must reveal the containing folder, files and folders alike");
        Check(Decision(true, false, false, false) == "EnterFolder" && Decision(true, true, false, false) == "OpenFolder"
            && Decision(true, false, false, true) == "OpenFolder",
            "Folder clicks must enter by default and open externally via button or double-click");

        // 方案 A：单击文件在单窗右侧展开内嵌分栏预览。
        var compactWidth = browser.Width;
        var nameCell = reportRow.SubItems[0].Bounds;
        results.SelectedItems.Clear();
        reportRow.Selected = true;
        browser.Deactivate += (EventHandler)dismiss.CreateDelegate(typeof(EventHandler), browser);
        browser.Activate();
        results.Focus();
        Call(browser, "OnResultClick", null, new MouseEventArgs(MouseButtons.Left, 1,
            nameCell.Left + 4, nameCell.Top + nameCell.Height / 2, 0));
        var embeddedPane = Field<Quickstart.UI.OfficePreviewPane>(browser, "_preview");
        Check(browser.Visible && embeddedPane.Visible && embeddedPane.FindForm() == browser
            && browser.Width > compactWidth && Field<string>(embeddedPane, "_path") == Path.Combine(root, "报告.docx")
            && screen.WorkingArea.Contains(browser.Bounds),
            "Single click must expand the embedded split-pane preview inside the same window");

        // 窗内 Alt+Down 直接切换到下一个可预览文件，无需返回。
        Call(browser, "ProcessCmdKey", new Message(), Keys.Alt | Keys.Down);
        Check(results.SelectedItems.Count == 1 && results.SelectedItems[0].Text != "报告.docx"
            && Field<string>(embeddedPane, "_path") == ((FileSearchResult)results.SelectedItems[0].Tag!).FullPath,
            "Alt+Down must step directly to the next previewable file inside the split-pane");

        // 切回 报告.docx 测试空格拆出独立预览窗 + Esc 返回恢复目录。
        Call(browser, "ProcessCmdKey", new Message(), Keys.Alt | Keys.Up);
        Check(results.SelectedItems[0].Text == "报告.docx", "Alt+Up did not step back to 报告.docx");
        Call(browser, "ProcessCmdKey", new Message(), Keys.Space);
        WaitFor(() => Field<Form?>(browser, "_previewPopup") is { Visible: true }, "Space did not open detached standalone preview");
        var previewPopup = Field<Form>(browser, "_previewPopup");
        var pane = Field<Quickstart.UI.OfficePreviewPane>(previewPopup, "_pane");
        Check(!browser.Visible && previewPopup.ShowInTaskbar && !previewPopup.TopMost,
            "The detached preview must replace the directory with a regular taskbar window");
        Check(screen.WorkingArea.Contains(previewPopup.Bounds), "The preview window left the working area");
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
        pin.PerformClick();
        Check(pane.Pinned && previewPopup.TopMost, "Pin must change the window z-order");
        pin.PerformClick();
        Check(!previewPopup.TopMost && previewPopup.Visible, "Unpin must restore normal z-order");

        // 独立预览按 Esc 自动返回目录窗（不再丢回桌面）。
        Call(previewPopup, "ProcessCmdKey", new Message(), Keys.Escape);
        WaitFor(() => !previewPopup.Visible && browser.Visible && results.SelectedItems.Count == 1 && results.SelectedItems[0].Text == "报告.docx",
            "Escape from standalone preview must restore the directory window and selection");
        Check(embeddedPane.Visible && browser.Width > compactWidth,
            "Returning from standalone preview should preserve the split-pane preview state");

        // 在单窗分栏预览中按一次 Esc 收起预览、保持目录窗打开。
        Call(browser, "ProcessCmdKey", new Message(), Keys.Escape);
        Check(browser.Visible && !Field<bool>(browser, "_previewExpanded") && browser.Width <= compactWidth + 2,
            "First Escape must collapse the embedded preview without dismissing the directory");

        // 不支持预览的类型不展开预览，只在底部状态栏说明。
        var txtRow = results.Items.Cast<ListViewItem>().Single(item => item.Text == "计划.txt");
        var txtCell = txtRow.SubItems[0].Bounds;
        results.SelectedItems.Clear();
        txtRow.Selected = true;
        Call(browser, "OnResultClick", null, new MouseEventArgs(MouseButtons.Left, 1,
            txtCell.Left + 4, txtCell.Top + txtCell.Height / 2, 0));
        WaitFor(() => status.Text.Contains("暂不支持预览"), "An unsupported file must explain itself instead of previewing");
        Check(!Field<bool>(browser, "_previewExpanded"), "An unsupported file must not expand the preview pane");
        Check(browser.Visible, "An unsupported file must leave the directory open");

        // 单击子文件夹直接进入目录。
        var child = results.Items.Cast<ListViewItem>().Single(item => item.Text == "2026");
        var childCell = child.SubItems[0].Bounds;
        Call(browser, "OnResultClick", null, new MouseEventArgs(MouseButtons.Left, 1,
            childCell.Left + 4, childCell.Top + childCell.Height / 2, 0));
        WaitFor(() => Field<FileSearchPage?>(browser, "_page")?.Total == 2 && Field<string>(browser, "_folder") == year,
            "Clicking a child folder did not enter that folder");
        Call(browser, "EnterFolder", contract);
        WaitFor(() => Field<FileSearchPage?>(browser, "_page")?.Total == 1 &&
            results.Items.Count == 1 && results.Items[0]?.Text == "合同.txt",
            "Grandchild contents did not load");
        Call(browser, "GoBack");
        WaitFor(() => Field<string>(browser, "_folder") == year && Field<FileSearchPage?>(browser, "_page")?.Total == 2,
            "Back lost the previous folder view");
        Call(browser, "GoBack");
        WaitFor(() => Field<string>(browser, "_folder") == root && Field<FileSearchPage?>(browser, "_page")?.Total == 8,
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
        Console.WriteLine("PASS split-pane preview, step prev/next, standalone Esc return, click-to-preview, folder browse, icons, search scope and right-click copy");
    }

    static bool HasRoundedCorners(IntPtr handle)
    {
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
