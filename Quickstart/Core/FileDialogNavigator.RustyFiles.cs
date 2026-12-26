namespace Quickstart.Core;

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

public static partial class FileDialogNavigator
{
    private static bool IsRustyFilesPickerWindow(Process process, IntPtr window)
    {
        // RustyFiles changed its GPUI class from Zed::Window to GPUI::Window in 1.3.x.
        // Its picker, unlike the manager, disables the external window that owns it.
        if (!process.ProcessName.Equals("rustyfiles", StringComparison.OrdinalIgnoreCase)) return false;
        var owner = GetWindow(window, 4); // GW_OWNER
        return owner != IntPtr.Zero && GetProcessId(owner) != process.Id && !IsWindowEnabled(owner);
    }

    // Owned windows (including our attached bar) can be UIA descendants of the picker.
    private static AutomationElementCollection RustyPickerEdits(AutomationElement root) =>
        root.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.ProcessIdProperty, root.Current.ProcessId)));

    private static AutomationElement? RustyPickerNameField(AutomationElement root)
    {
        var bounds = root.Current.BoundingRectangle;
        foreach (AutomationElement edit in RustyPickerEdits(root))
        {
            // The dedicated provider identifies the filename directly, even in narrow dialogs.
            // Older GPUI trees expose anonymous edits, including toolbar edits at the top.
            if (!IsVisible(edit) || !edit.Current.IsEnabled || !edit.TryGetCurrentPattern(ValuePattern.Pattern, out var value)
                || ((ValuePattern)value).Current.IsReadOnly) continue;
            if (edit.Current.AutomationId == "1001") return edit;
            var rect = edit.Current.BoundingRectangle;
            if (root.Current.ClassName is "Zed::Window" or "GPUI::Window"
                && rect.Top > bounds.Top + bounds.Height * 0.65 && rect.Width > bounds.Width / 2) return edit;
        }
        return null;
    }

    private static bool NavigateRustyPicker(FileDialogTarget target, string directory, CancellationToken token)
    {
        var root = GetLiveRoot(target);
        AutomationElement NameField()
        {
            var field = RustyPickerNameField(root);
            if (field == null || !field.GetRuntimeId().SequenceEqual(target.FileNameRuntimeId))
                throw new InvalidOperationException("原 RustyFiles 选择框已更换。");
            return field;
        }

        AutomationElement? FocusedAddress()
        {
            return RustyPickerEdits(root).Cast<AutomationElement>().FirstOrDefault(e => e.Current.HasKeyboardFocus
                && e.Current.Name is "输入路径" or "輸入路徑" or "Enter a path" or "Yol girin");
        }

        void WaitUntil(Func<bool> condition, string error)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                token.ThrowIfCancellationRequested();
                RequireForeground(target);
                try { if (condition()) return; }
                catch (ElementNotAvailableException) { /* GPUI is rebuilding the address field. */ }
                token.WaitHandle.WaitOne(25);
            } while (clock.ElapsedMilliseconds < 2500);
            throw new InvalidOperationException(error);
        }

        AutomationElement OpenAddress()
        {
            token.ThrowIfCancellationRequested();
            RequireForeground(target);
            SendChord(0x11, 0x4C);
            AutomationElement? address = null;
            WaitUntil(() => (address = FocusedAddress()) != null, "未找到 RustyFiles 地址栏，请检查 Ctrl+L 快捷键。");
            return address!;
        }

        WaitForKeysReleased(token);
        var nameField = NameField();
        var original = Value(nameField);
        if (nameField.Current.AutomationId == "1001")
        {
            // The dedicated picker provider exposes the filename, but omits the address bar.
            return NavigateRustyAddress(target, nameField, directory, original, token);
        }
        // Reactivating the HWND may leave keyboard focus on the window chrome.
        RequireForeground(target);
        nameField.SetFocus();
        WaitUntil(() => nameField.Current.HasKeyboardFocus, "无法激活原 RustyFiles 选择框。");
        var path = Path.TrimEndingDirectorySeparator(directory);
        var address = OpenAddress();
        SetValue(address, path);
        WaitUntil(() => FocusedAddress() is { } focused && Automation.Compare(focused, address)
            && Value(focused) == path, "RustyFiles 地址栏未接收目标路径。");
        RequireForeground(target);
        SendEnter();
        WaitUntil(() => FocusedAddress() == null, "RustyFiles 尚未完成跳转。");

        // Reopening the address bar reads the active tab's actual location, including
        // its parent path when two different directories share the same display name.
        address = OpenAddress();
        var actual = Value(address);
        nameField = NameField();
        RequireForeground(target);
        nameField.SetFocus();
        if (!string.Equals(Path.TrimEndingDirectorySeparator(actual), path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("RustyFiles 未切换到所选目录。");
        var currentName = Value(nameField);
        if (currentName != original)
        {
            if (currentName.Length != 0) throw new InvalidOperationException("目录已切换，文件名已变化，请检查原选择框。");
            SetValue(nameField, original);
            WaitUntil(() => Value(NameField()) == original, "目录已切换，请检查原文件名。");
        }
        return true;
    }

    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);

    private static void FocusRustyName(FileDialogTarget target, AutomationElement name)
    {
        var bounds = name.Current.BoundingRectangle;
        var point = new Point((int)(bounds.Left + bounds.Width / 2), (int)(bounds.Top + bounds.Height / 2));
        if (!ScreenToClient(target.Window, ref point)) throw new InvalidOperationException("无法定位文件名输入框。");
        var location = (IntPtr)((point.Y << 16) | (point.X & 0xffff));
        RequireForeground(target);
        if (!PostMessage(target.Window, 0x0200, IntPtr.Zero, location)
            || !PostMessage(target.Window, 0x0201, (IntPtr)1, location)
            || !PostMessage(target.Window, 0x0202, IntPtr.Zero, location))
            throw new InvalidOperationException("无法激活 RustyFiles 文件名输入框。");
    }

    private static bool NavigateRustyAddress(FileDialogTarget target, AutomationElement name, string directory,
        string original, CancellationToken token)
    {
        void Check()
        {
            token.ThrowIfCancellationRequested();
            RequireForeground(target);
        }

        void Pause(int ms)
        {
            token.WaitHandle.WaitOne(ms);
            Check();
        }

        // Including the trailing separator makes the address explicitly a directory.
        // If Ctrl+L is unbound, typing stays in the filename field. Do not press Enter in that case.
        var path = Path.TrimEndingDirectorySeparator(directory);
        var address = string.Equals(directory, original, StringComparison.Ordinal) ? path : directory;
        if (address == original)
            throw new InvalidOperationException("文件名和目标目录相同，请先调整文件名。");

        DateTime LastVisit() => RecentHistorySource.ReadRustyFilesFolders(RecentHistorySource.RustyFilesHistory)
            .Where(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.UsedUtc).DefaultIfEmpty().Max();

        Check();
        FocusRustyName(target, name);
        Pause(50);
        SendChord(0x11, 0x4C);
        Pause(90);
        SendChord(0x11, 0x41);
        var input = new List<Input>(address.Length * 2);
        foreach (char ch in address)
        {
            var key = Key(0);
            key.Data.Keyboard.Scan = ch;
            key.Data.Keyboard.Flags = 4;
            input.Add(key);
            key.Data.Keyboard.Flags |= 2;
            input.Add(key);
        }
        Check();
        SendKeys(input.ToArray());
        Pause(160);
        var current = Value(name);
        if (current != original)
        {
            if (current.Length > 0 && address.StartsWith(current, StringComparison.Ordinal)) SetValue(name, original);
            throw new InvalidOperationException("RustyFiles 地址栏未接收目标目录，请检查 Ctrl+L 快捷键。");
        }

        // RustyFiles persists the exact visited path after navigation, even when adjacent
        // directories have identical names. The visit is saved asynchronously (~2 seconds).
        var previous = LastVisit();
        var requestedAt = DateTime.UtcNow.AddMilliseconds(-1);
        Check();
        SendEnter();
        var timer = Stopwatch.StartNew();
        do
        {
            Pause(120);
            var visitedAt = LastVisit();
            if (visitedAt > previous && visitedAt >= requestedAt)
            {
                current = Value(name);
                if (current.Length == 0 && original.Length != 0) SetValue(name, original);
                if (Value(name) != original)
                    throw new InvalidOperationException("目录已切换，请检查原文件名。");
                return true;
            }
        } while (timer.ElapsedMilliseconds < 5000);
        throw new InvalidOperationException("未能确认 RustyFiles 已切换到所选目录。");
    }
}
