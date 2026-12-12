// Run: dotnet run --file scripts/check-middle-click-panel.cs
#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property PublishTrimmed=false
#:property SelfContained=true
#:property RuntimeIdentifier=win-x64
#:project ../Quickstart/Quickstart.csproj

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.UI;

static class MiddleClickChecks
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static object? Call(object owner, string method, params object?[] args) => owner.GetType().GetMethod(method, Flags)!.Invoke(owner, args);
    static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Flags)!.GetValue(owner)!;
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    [StructLayout(LayoutKind.Sequential)]
    struct BoundsRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32", EntryPoint = "SendMessageW")] static extern IntPtr SendDpi(IntPtr hwnd, int message, IntPtr wp, ref BoundsRect rect);
    [DllImport("user32")] static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wp, IntPtr lp);
    static async Task Until(Func<bool> condition, string failure)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed.TotalSeconds > 12) throw new TimeoutException(failure);
            await Task.Delay(30);
        }
    }

    private static string CreateTestLauncher(string root, string name = "Quickstart应用启动回归", string? icon = null)
    {
        if (icon == null) Directory.CreateDirectory(Path.Combine(root, name));
        var path = Path.Combine(root, name + ".lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic link = shell.CreateShortcut(path);
        try
        {
            var exe = Environment.ProcessPath!;
            var prefix = Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                ? $"\"{typeof(MiddleClickChecks).Assembly.Location}\" " : "";
            link.TargetPath = exe;
            link.WorkingDirectory = Environment.CurrentDirectory;
            link.Arguments = prefix + "--record-launch";
            if (icon != null) link.IconLocation = icon + ",0";
            link.WindowStyle = 7;
            link.Save();
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
            Marshal.FinalReleaseComObject(shell);
        }
        return path;
    }

    static async Task CheckShellAndDrag(FileSearchPopup host, string root)
    {
        var folder = Path.Combine(root, "shell-icons");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "目录"));
        File.WriteAllText(Path.Combine(folder, "样例.txt"), "fixture");
        foreach (var (name, icon) in new[] { ("A", SystemIcons.Error), ("B", SystemIcons.Information) })
        {
            var path = Path.Combine(folder, name + ".ico");
            using (var stream = File.Create(path)) icon.Save(stream);
            CreateTestLauncher(folder, name, path);
        }
        var start = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        foreach (var name in new[] { "微信.lnk", "微信输入法.lnk", "企业微信.lnk" })
        {
            var installed = Directory.EnumerateFiles(start, name, SearchOption.AllDirectories).FirstOrDefault();
            if (installed != null) File.Copy(installed, Path.Combine(folder, name), true);
        }
        var query = Field<TextBox>(host, "_query");
        var grip = query.Parent!;
        var area = Screen.FromControl(host).WorkingArea;
        void Drag(int dx, int dy)
        {
            var before = host.Location;
            static IntPtr XY(int x, int y) => (IntPtr)((x & 0xffff) | ((y & 0xffff) << 16));
            var gripX = grip.Width - 12;
            SendMessage(grip.Handle, 0x201, 1, XY(gripX, 14));
            Check(grip.Capture, "Grip did not capture the drag");
            SendMessage(grip.Handle, 0x200, 1, XY(gripX + dx, 14 + dy));
            SendMessage(grip.Handle, 0x202, 0, XY(gripX, 14));
            Check(!grip.Capture && host.Location != before && area.Contains(host.Bounds), "Drag or work-area clamp failed");
        }
        Drag(32, 15);
        var anchor = host.Location;
        await (Task)Call(host, "BrowseFolderAsync", folder)!;
        Check(host.Location == anchor && query.FindForm() == host, "Expansion lost the dragged origin");
        var list = Field<ListView>(host, "_results");
        var cache = Field<Dictionary<string, Icon>>(Field<object>(host, "_shellIcons"), "_cache");
        var rows = list.Items.Cast<ListViewItem>().Select(i => ((FileSearchResult)i.Tag!).FullPath).ToArray();
        foreach (var row in list.Items.Cast<ListViewItem>())
        {
            row.EnsureVisible();
            list.Refresh();
            await Until(() => cache.ContainsKey(((FileSearchResult)row.Tag!).FullPath), "Missing icon: " + row.Text);
        }
        static string Hash(Icon icon)
        {
            using var image = icon.ToBitmap();
            using var bytes = new MemoryStream();
            image.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()));
        }
        Check(Hash(cache[Path.Combine(folder, "A.lnk")]) != Hash(cache[Path.Combine(folder, "B.lnk")]),
            "Explicit .lnk icons did not override the identical executable target");
        var appHashes = rows.Where(p => Path.GetFileName(p).Contains("微信") && p.EndsWith(".lnk")).Select(p => Hash(cache[p])).Distinct().Count();
        if (rows.Any(p => Path.GetFileName(p) == "企业微信.lnk") && rows.Any(p => Path.GetFileName(p) == "微信.lnk"))
            Check(appHashes >= 2, "Installed launchers have identical placeholder icons");
        list.Items[0].EnsureVisible();
        using (var shot = new Bitmap(host.Width, host.Height))
        {
            host.DrawToBitmap(shot, host.ClientRectangle);
            shot.Save(Path.Combine(root, "shell-results.png"));
        }
        query.Focus();
        query.Text = "微信";
        await Until(() => list.Items.Count == rows.Count(p => Path.GetFileName(p).Contains("微信")) &&
            list.Items.Cast<ListViewItem>().All(i => i.Text.Contains("微信")) &&
            !Field<System.Windows.Forms.Timer>(host, "_debounce").Enabled, "Filter still pending");
        using (var shot = new Bitmap(host.Width, host.Height))
        {
            host.DrawToBitmap(shot, host.ClientRectangle);
            shot.Save(Path.Combine(root, "focused-search.png"));
        }
        query.Clear();
        await Until(() => list.Items.Count == rows.Length, "Could not clear filter");
        Drag(42, 25);
        var expanded = host.Location;
        var scratch = Path.Combine(root, "slow-icons");
        Directory.CreateDirectory(scratch);
        var fresh = Path.Combine(scratch, "切词-A.txt");
        var other = Path.Combine(scratch, "切词-B.txt");
        File.WriteAllText(fresh, "fixture");
        File.WriteAllText(other, "fixture");
        var loader = Field<Quickstart.Utils.AsyncIconLoader>(Field<object>(host, "_shellIcons"), "_loader");
        using var release = new ManualResetEventSlim();
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        loader.Enqueue(() => { release.Wait(TimeSpan.FromSeconds(10)); resumed.TrySetResult(); });
        try
        {
            await (Task)Call(host, "BrowseFolderAsync", scratch)!;
            query.Text = "切词-A";
            await Until(() => list.Items.Count == 1 && list.Items[0].Text == "切词-A.txt", "Slow icon blocked text");
            list.Refresh();
            query.Text = "切词-B";
            await Until(() => list.Items.Count == 1 && list.Items[0].Text == "切词-B.txt", "Slow icon blocked replacement query");
            list.Refresh();
        }
        finally { release.Set(); await resumed.Task; }
        await Until(() => cache.ContainsKey(other), "Current row icon missing after query replacement");
        Check(((FileSearchResult)list.Items[0].Tag!).FullPath == other, "Late icon changed result identity");
        await (Task)Call(host, "GoBackAsync")!;
        query.Text = "样例";
        await Until(() => list.Items.Count == 1 && list.Items[0].Text == "样例.txt", "Wrong row after filtering");
        query.SelectAll();
        Check(query.SelectedText == "样例" && host.Location == expanded, "Filtering or text selection moved the window");
        Drag(area.Right, area.Bottom);
        var nativeDpi = host.DeviceDpi;
        foreach (var dpi in new[] { 96, 144, 192, nativeDpi })
        {
            var bounds = host.Bounds;
            var rect = new BoundsRect { Left = bounds.Left, Top = bounds.Top,
                Right = bounds.Left + bounds.Width * dpi / host.DeviceDpi, Bottom = bounds.Top + bounds.Height * dpi / host.DeviceDpi };
            SendDpi(host.Handle, 0x02E0, (IntPtr)(dpi | dpi << 16), ref rect);
            Check(area.Contains(host.Bounds) && grip.ClientRectangle.Contains(query.Bounds),
                $"DPI {dpi} clipped input or moved the window offscreen");
        }
        Console.WriteLine($"PASS shell icons for {rows.Length} paths, distinct installed launchers={appHashes}, explicit link icons, compact/expanded drag, clamping, filter and selection.");
    }

    // Run after scripts/check-office-preview.ps1 has created the local fixtures.
    static async Task MeasurePreview(FileSearchPopup host)
    {
        var folder = Path.GetFullPath("artifacts/debug/checks/office-preview");
        await (Task)Call(host, "BrowseFolderAsync", folder)!;
        var list = Field<ListView>(host, "_results");
        foreach (var name in new[] { "合同 中文.docx", "预览 测试.xlsx", "说明.md", "合同 中文.docx", "文字 PDF.pdf", "预览 测试.xlsx" })
        {
            await Until(() => list.Items.Cast<ListViewItem>().Any(i => i.Text == name), "Missing fixture " + name);
            var row = list.Items.Cast<ListViewItem>().Single(i => i.Text == name);
            row.Selected = row.Focused = true;
            row.EnsureVisible();
            var cell = row.Bounds;
            var clock = Stopwatch.StartNew();
            Call(list, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, cell.Left + 10, cell.Top + cell.Height / 2, 0));
            var pane = Field<OfficePreviewPane>(host, "_preview");
            Check(host.Visible && list.Visible && pane.Visible && pane.FindForm() != host, "Click did not open a separate preview");
            var opened = clock.ElapsedMilliseconds;
            await Until(() => Field<string?>(pane, "_path") == Path.Combine(folder, name) && !Field<Label>(pane, "_message").Visible,
                "Document still loading: " + name);
            Console.WriteLine($"PERF {name}: click-to-window={opened} ms, click-to-content={clock.ElapsedMilliseconds} ms");
        }
        await Until(() => list.Items.Cast<ListViewItem>().Any(i => i.Text == "说明.md"), "Back did not restore the file list");
        var cancelled = list.Items.Cast<ListViewItem>().Single(i => i.Text == "说明.md");
        cancelled.Selected = cancelled.Focused = true;
        cancelled.EnsureVisible();
        var pos = new Point(cancelled.Bounds.Left + 10, cancelled.Bounds.Top + cancelled.Bounds.Height / 2);
        var prepared = Field<OfficePreviewPane>(host, "_preview");
        var reported = new List<string>();
        var history = typeof(OfficePreviewPane).GetEvent("FilePreviewed", BindingFlags.NonPublic | BindingFlags.Static)!;
        Action<string> record = reported.Add;
        history.GetAddMethod(true)!.Invoke(null, [record]);
        try
        {
            Call(list, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, pos.X, pos.Y, 0));
            await Until(() => Field<string?>(prepared, "_path") == Path.Combine(folder, cancelled.Text), "File did not prepare");
            Call(host, "ProcessCmdKey", new Message(), Keys.Escape);
            await Task.Delay(SystemInformation.DoubleClickTime + 100);
            Check(host.Visible && !prepared.Visible && reported.Count == 0 && Field<string?>(prepared, "_path") == null,
                "Escape left a preview open or added a hidden document to history");
            Console.WriteLine("PASS preview cancellation and hidden preview history");
        }
        finally { history.GetRemoveMethod(true)!.Invoke(null, [record]); }
    }

    [STAThread]
    static void Main(string[] args)
    {
        var root = Path.GetFullPath("artifacts/debug/checks/middle-click");
        var receipt = Path.Combine(root, "launch-receipt.txt");
        if (args.Contains("--record-launch"))
        {
            File.WriteAllText(receipt, "launched");
            return;
        }
        AppPaths.SetRootForTests(Path.Combine(root, "config"));
        Directory.CreateDirectory(root);
        var appLink = args.Contains("--live") ? CreateTestLauncher(root) : null;
        var file = Path.Combine(root, "Quickstart中键长文件名预览测试_公开招标项目全流程采购文件及评审报告归档材料_征求意见汇总与修改说明_最终核对版_第六稿_2026-12-09.md");
        File.WriteAllText(file, "# Quickstart 搜索预览测试");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var config = new ConfigManager();
        config.Config.FileDialogNavigationEnabled = false;
        var launcher = new ProcessLauncher(config);
        using var source = new Form { Text = "Quickstart search fixture" };
        using var host = new FileSearchPopup(config, launcher, compact: true);
        using var classic = new MainPopup(config, launcher);
        using var actions = (Form)Activator.CreateInstance(typeof(MainPopup).Assembly.GetType("Quickstart.UI.AiActionPickerPopup")!, config)!;
        source.Shown += async (_, _) =>
        {
            try
            {
                await Task.Delay(250); // Let the source finish its first WinForms activation.
                var point = new Point(500, 300);
                Call(host, "ShowMiddleSearch", point, source.Handle);
                var query = Field<TextBox>(host, "_query");
                var list = Field<ListView>(host, "_results");
                var split = Field<SplitContainer>(host, "_split");
                var idle = host.Bounds;
                Check(host.Visible && query.Focused && !list.Visible && !classic.Visible && !actions.Visible, "Initial focus/visibility");
                Check(idle.Height <= 48 * host.DeviceDpi / 96 && split.Panel2.Controls.Count == 0, $"Initial window contains extra UI: size={idle.Size}, dpi={host.DeviceDpi}");
                void Snapshot(string name)
                {
                    using var image = new Bitmap(host.Width, host.Height);
                    host.DrawToBitmap(image, host.ClientRectangle);
                    image.Save(Path.Combine(root, name + ".png"));
                }
                if (args.Contains("--preview-latency"))
                {
                    await MeasurePreview(host);
                    return;
                }
                if (args.Contains("--shell"))
                {
                    Snapshot("bar");
                    await CheckShellAndDrag(host, root);
                    return;
                }
                if (args.Contains("--capture")) Snapshot("bar");
                SendMessage(query.Handle, 0x010D, 0, 0);
                query.Text = "wei";
                await Task.Delay(220);
                Check(!list.Visible && !Field<System.Windows.Forms.Timer>(host, "_debounce").Enabled, "IME queried preedit");
                query.Text = "微信";
                SendMessage(query.Handle, 0x010E, 0, 0);
                Check(list.Visible && list.FindForm() == query.FindForm() && host.Location == idle.Location, "Results moved or detached from input");
                Check(!Field<System.Windows.Forms.Timer>(host, "_debounce").Enabled && Field<object?>(host, "_searchCts") != null,
                    "Committed IME text should start the query without another typing delay");
                if (args.Contains("--live"))
                {
                    await Until(() => Field<FileSearchPage?>(host, "_page") != null, "Everything did not complete: " + Field<Label>(host, "_status").Text);
                    Check(list.Items.Count > 0 && list.Items[0].Text.Equals("微信.lnk", StringComparison.OrdinalIgnoreCase), "WeChat launcher must be first");
                    var path = ((FileSearchResult)list.Items[0].Tag!).FullPath;
                    var resolve = typeof(FileSearchPopup).Assembly.GetType("Quickstart.Core.WindowsRecentFolders")!.GetMethod("ReadShortcutTarget", BindingFlags.Static | BindingFlags.NonPublic, [typeof(string)])!;
                    var target = (string)resolve.Invoke(null, [path])!;
                    Check(File.Exists(target) && Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase), "WeChat shortcut target missing");
                    Console.WriteLine($"PASS live Everything: first {Path.GetFileName(path)} -> {Path.GetFileName(target)}.");
                    Check(list.Items.Count >= 2, "Too few rows to exercise keyboard selection");
                    Call(query, "OnKeyDown", new KeyEventArgs(Keys.Down));
                    SendMessage(list.Handle, 0x0100, (IntPtr)Keys.Down, 0);
                    Check(list.Focused && list.SelectedIndices.Count == 1 && list.SelectedIndices[0] == 1,
                        "Down must move from the input into the results and select the next row");
                    query.Focus();

                }
                query.Text = "Quickstart";
                await Task.Delay(160);
                query.Text = "Quickstart中键长文件名预览测试";
                if (args.Contains("--live"))
                    await Until(() => list.Items.Cast<ListViewItem>().Any(i => ((FileSearchResult)i.Tag!).FullPath == file)
                        && list.Items.Cast<ListViewItem>().All(i => i.Text.Contains(query.Text, StringComparison.OrdinalIgnoreCase)),
                        "Latest query did not win");
                else
                {
                    await (Task)Call(host, "BrowseFolderAsync", root)!;
                    query.Text = "Quickstart中键长文件名预览测试";
                    await Until(() => list.Items.Count == 1, "Folder live search failed");
                }
                var row = list.Items.Cast<ListViewItem>().Single(i => ((FileSearchResult)i.Tag!).FullPath == file);
                Check(Screen.FromControl(host).WorkingArea.Contains(host.Bounds) && host.Width >= idle.Width,
                    "Expanded search must fit the display and give results at least the input width");
                Check(list.Columns[0].Width > list.ClientSize.Width / 2 && list.ShowItemToolTips
                    && row.ToolTipText.StartsWith(row.Text + "\n", StringComparison.Ordinal),
                    "Search must prioritize the name and expose the original text");
                row.Selected = row.Focused = true;
                row.EnsureVisible();
                var cell = row.Bounds;
                list.Focus();
                var originalBounds = host.Bounds;
                Call(list, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, cell.Left + 12, cell.Top + cell.Height / 2, 0));
                var side = Field<OfficePreviewPane>(host, "_preview");
                var preview = Field<Form>(host, "_standalonePreview");
                Check(host.Visible && list.Focused && side.Visible && Field<string>(side, "_path") == file &&
                    side.FindForm() == preview && preview != host && preview.Owner == null && host.Bounds == originalBounds,
                    "A click must open a preview window without changing the list or keyboard focus");
                await Until(() => Field<bool>(side, "_ready"), "Preview did not render");
                preview.Activate();
                await Task.Delay(120);
                Check(host.Visible && preview.Visible && Form.ActiveForm == preview, "Preview focus dismissed the list");
                host.Activate();
                list.Focus();
                await Task.Delay(80);
                var document = Field<object>(side, "_document");
                Call(host, "ProcessCmdKey", new Message(), Keys.Space);
                await Until(() => !host.Visible && Field<Form?>(host, "_standalonePreview") is { Visible: true }, "Space did not open independent preview");
                var pane = Field<OfficePreviewPane>(preview, "_pane");
                Check(pane == side && ReferenceEquals(document, Field<object>(pane, "_document")), "Space reloaded the document");
                await Until(() => Field<bool>(pane, "_ready"), "Document did not render");
                Field<Button>(pane, "_back").PerformClick();
                await Until(() => host.Visible && list.SelectedItems.Count == 1, "Back did not restore selection");
                Check(query.Text == "Quickstart中键长文件名预览测试" && ((FileSearchResult)list.SelectedItems[0].Tag!).FullPath == file, "Lost preview origin");
                Call(list, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, cell.Left + 12, cell.Top + cell.Height / 2, 0));
                await Until(() => preview.Visible && host.Visible, "Could not preview twice");
                Field<Button>(side, "_pin").PerformClick();
                host.Hide();
                Check(preview.Visible && preview.TopMost && !host.Visible, "Pinned preview did not survive closing the list");
                Field<Button>(side, "_pin").PerformClick();
                Field<Button>(pane, "_close").PerformClick();
                await Until(() => host.Visible && list.SelectedItems.Count == 1, "Close lost search");
                if (args.Contains("--live"))
                {
                    query.Text = Path.GetFileNameWithoutExtension(appLink);
                    await Until(() => list.Items.Count >= 2 && list.Items[0].Tag is FileSearchResult first &&
                        first.FullPath == appLink && list.Items.Cast<ListViewItem>().Any(i => ((FileSearchResult)i.Tag!).IsFolder),
                        "Indexed test launcher must rank ahead of its namesake folder");
                    File.WriteAllText(receipt, "waiting");
                    query.Focus();
                    Call(host, "ProcessCmdKey", new Message(), Keys.Enter);
                    await Until(() => File.ReadAllText(receipt) == "launched", "Enter did not launch the shortcut target");
                    Console.WriteLine("PASS Enter started the indexed test application via its .lnk.");
                    Call(host, "ShowMiddleSearch", point, source.Handle);
                    query.Text = "folder: Quickstart";
                    await Until(() => list.Items.Count > 0 && list.Items[0].Tag is FileSearchResult { IsFolder: true }, "Folder query");
                    var folder = ((FileSearchResult)list.Items[0].Tag!).FullPath;
                    query.Focus();
                    Call(host, "ProcessCmdKey", new Message(), Keys.Enter);
                    await Until(() => Field<string?>(host, "_folder") == folder, "Enter did not open selected directory");
                    Call(host, "ProcessCmdKey", new Message(), Keys.Alt | Keys.Left);
                    await Until(() => query.Text == "folder: Quickstart" && Field<string?>(host, "_folder") == null, "Directory back");
                }
                Call(host, "ShowMiddleSearch", point, source.Handle);
                Check(!list.Visible && query.Text.Length == 0, "New invocation retained old rows");
                Call(host, "ProcessCmdKey", new Message(), Keys.Escape);
                classic.ShowAtGesturePoint(point, source.Handle);
                Check(classic.Visible && !host.Visible && !actions.Visible, "Right gesture");
                classic.Hide();
                Call(actions, "ShowAtGesturePoint", point);
                Check(actions.Visible && !host.Visible && !classic.Visible, "Left gesture");
                Console.WriteLine("PASS compact entry, IME commit, live list, preview/back/close, keyboard and standalone gestures.");
            }
            catch (Exception ex)
            {
                var rows = Field<ListView>(host, "_results");
                Console.Error.WriteLine($"visible={host.Visible}, query={Field<TextBox>(host, "_query").Text}, rows={rows.Items.Count}, selected={rows.SelectedItems.Count}, status={Field<Label>(host, "_status").Text}, preview={Field<Form?>(host, "_standalonePreview")?.Visible}");
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally { source.Close(); }
        };
        Application.Run(source);
    }
}
