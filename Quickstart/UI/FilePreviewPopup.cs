namespace Quickstart.UI;

using System.Runtime.InteropServices;
using Quickstart.Core;
using Quickstart.Utils;

/// <summary>
/// 从目录进入的独立预览窗口，可通过任务栏切回，或返回原目录。
/// </summary>
internal sealed class FilePreviewPopup : Form
{
    private const int MinLogicalWidth = 760;
    private const int MinLogicalHeight = 700;

    private readonly OfficePreviewPane _pane;
    private string? _path;
    private Size? _manualSize;
    private Size? _imagePixels;
    private Rectangle _folderBounds;
    private readonly System.Windows.Forms.Timer _raiseAfterClick = new();
    private Form? _pairedList;
    private const int ResizeGrip = 6;

    public event Action? BackRequested;
    public event Action? OpenRequested;
    public event Action? NavigatePreviousRequested;
    public event Action? NavigateNextRequested;
    internal event Action? SeparateRequested;
    internal bool Alongside => _pairedList != null;
    internal bool Pinned => _pane.Pinned;
    internal string? CurrentPath => _path;
    protected override bool ShowWithoutActivation => Alongside;

    internal static bool CanPreviewFile(FileSearchResult file, out string reason)
    {
        reason = !OfficePreviewDocument.IsSupported(file.FullPath) ? "此类型暂不支持预览，双击或用默认程序打开"
            : file.Size > OfficePreviewDocument.MaxFileBytes ? "文件超过 64 MB，双击用默认程序打开" : "";
        return reason.Length == 0;
    }

    public FilePreviewPopup() : this("返回目录") { }

    internal FilePreviewPopup(string backLabel, OfficePreviewPane? pane = null)
    {
        _pane = pane ?? new OfficePreviewPane();
        _pane.Dock = DockStyle.Fill;
        Text = "文件预览";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        FormStyler.ApplyPopupFrame(this);
        FormStyler.DisablePopupTransitions(this);
        Controls.Add(_pane);
        _pane.UseStandaloneToolbar(backLabel);
        _raiseAfterClick.Tick += (_, _) =>
        {
            _raiseAfterClick.Stop();
            if (Visible && _pairedList is { IsDisposed: false, ContainsFocus: true })
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
        };
        Disposed += (_, _) => _raiseAfterClick.Dispose();
        _pane.TitleDragRequested += BeginTitleDrag;
        _pane.MaximizeRequested += (_, _) => ToggleMaximize();
        Resize += (_, _) => _pane.SetMaximized(WindowState == FormWindowState.Maximized);
        _pane.ImageDecoded += pixels =>
        {
            _imagePixels = pixels;
            if (Visible && WindowState == FormWindowState.Normal && _manualSize == null && _path != null)
                ApplyBounds(_path, _folderBounds);
        };

        _pane.OpenRequested += (_, _) => OpenRequested?.Invoke();
        _pane.BackRequested += (_, _) => BackRequested?.Invoke();
        _pane.NavigatePreviousRequested += (_, _) => NavigatePreviousRequested?.Invoke();
        _pane.NavigateNextRequested += (_, _) => NavigateNextRequested?.Invoke();
        _pane.PinToggled += (_, _) => SyncTopMost();
        _pane.EscapeRequested += (_, _) => HandleEscape();
        _pane.CloseRequested += (_, _) => Hide();
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            Hide();
        };
    }

    protected override void SetVisibleCore(bool value)
    {
        var wasVisible = Visible;
        base.SetVisibleCore(value);
        if (!value && wasVisible)
        {
            Detach();
            _path = null;
            _imagePixels = null;
            _pane.Clear();
        }
    }

    public void ShowFile(string path, Rectangle folderBounds)
        => DisplayFile(path, folderBounds, null);

    internal void ShowBeside(string path, Form list)
    {
        DisplayFile(path, list.Bounds, list);
        // On a small display both windows may cover the click point. The list must
        // receive the second click, even when a manually sized preview overlaps it.
        var pointer = Cursor.Position;
        var behind = TopMost == list.TopMost && list.Bounds.Contains(pointer) && Bounds.Contains(pointer);
        SetWindowPos(Handle, behind ? list.Handle : IntPtr.Zero, 0, 0, 0, 0, 0x0013); // no activation/move/resize
        if (behind)
        {
            // A maximized search can otherwise cover the preview indefinitely.
            _raiseAfterClick.Interval = SystemInformation.DoubleClickTime + 30;
            _raiseAfterClick.Start();
        }
    }

    // A pinned search must not obscure its preview. Once detached, only the
    // preview's own pin determines whether it stays above other applications.
    internal void SyncTopMost()
    {
        // Reassigning Form.TopMost can activate an already visible preview.
        var pinned = Pinned || _pairedList?.TopMost == true;
        if (TopMost != pinned) TopMost = pinned;
    }

    internal void Detach()
    {
        _raiseAfterClick.Stop();
        _pairedList = null;
        SyncTopMost();
    }

    internal Task WarmUpAsync()
    {
        if (!IsHandleCreated) PopupWarmup.Run(() => PopupWarmup.CreateHiddenHandles(this));
        return _pane.WarmUpAsync();
    }

    private void DisplayFile(string path, Rectangle folderBounds, Form? list)
    {
        _raiseAfterClick.Stop();
        _pairedList = list;
        SyncTopMost();
        if (!string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) _imagePixels = null;
        _path = path;
        _folderBounds = folderBounds;
        Text = Path.GetFileName(path) + " - 文件预览";
        if (WindowState == FormWindowState.Minimized || (Alongside && WindowState == FormWindowState.Maximized))
            WindowState = FormWindowState.Normal;
        // Keep a manually arranged window in place, including on a second monitor.
        if (WindowState == FormWindowState.Normal && (!Visible || _manualSize == null))
            ApplyBounds(path, folderBounds);
        _ = _pane.PreviewAsync(path);
        if (!Visible) Show();
        _pane.ReportVisibleDocument();
        if (!Alongside) Activate();
    }

    private void ApplyBounds(string path, Rectangle folderBounds)
    {
        var screen = Screen.FromRectangle(folderBounds);
        ApplyFrameMetrics(UiScaleHelper.GetDpiForScreen(screen), screen.WorkingArea.Size);
        Bounds = ComputeBounds(path, folderBounds);
    }

    private void ApplyFrameMetrics(int dpi, Size available)
    {
        int S(int value) => UiScaleHelper.Scale(value, dpi);
        // Reserve real client space so the WebView's child HWND doesn't consume edge hits.
        Padding = new Padding(S(ResizeGrip));
        MinimumSize = new Size(Math.Min(S(420), available.Width), Math.Min(S(300), available.Height));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyFrameMetrics(e.DeviceDpiNew, Screen.FromRectangle(e.SuggestedRectangle).WorkingArea.Size);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        if (WindowState != FormWindowState.Normal) return;
        _manualSize = new Size((int)Math.Round(Width * 96d / DeviceDpi), (int)Math.Round(Height * 96d / DeviceDpi));
    }

    private void BeginTitleDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Clicks == 2) { ToggleMaximize(); return; }
        if (e.Button != MouseButtons.Left || e.Clicks != 1) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
    }

    private void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized) { WindowState = FormWindowState.Normal; return; }
        if (Alongside) SeparateRequested?.Invoke();
        MaximizedBounds = Screen.FromControl(this).WorkingArea;
        WindowState = FormWindowState.Maximized;
    }

    internal void SetNavigationState(bool visible, bool canPrevious, bool canNext)
        => _pane.SetNavigationState(visible, canPrevious, canNext);

    private void HandleEscape()
    {
        if (!Alongside && BackRequested != null) BackRequested.Invoke();
        else Hide();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            HandleEscape();
            return true;
        }
        if (keyData == (Keys.Alt | Keys.Up))
        {
            NavigatePreviousRequested?.Invoke();
            return true;
        }
        if (keyData == (Keys.Alt | Keys.Down))
        {
            NavigateNextRequested?.Invoke();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x84 || m.Result != (IntPtr)1 || WindowState == FormWindowState.Maximized) return; // WM_NCHITTEST, HTCLIENT
        var packed = m.LParam.ToInt64();
        var p = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
        m.Result = (IntPtr)ResizeHit(p, ClientSize, Padding.Left);
    }

    internal static int ResizeHit(Point p, Size size, int grip)
    {
        var left = p.X < grip;
        var right = p.X >= size.Width - grip;
        var top = p.Y < grip;
        var bottom = p.Y >= size.Height - grip;
        return top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17
            : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 1;
    }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    private Rectangle ComputeBounds(string path, Rectangle folderBounds)
    {
        var screen = Screen.FromRectangle(folderBounds);
        var dpi = UiScaleHelper.GetDpiForScreen(screen);
        int S(int value) => UiScaleHelper.Scale(value, dpi);
        var area = screen.WorkingArea;
        var margin = S(8);
        var available = new Size(Math.Max(1, area.Width - margin * 2), Math.Max(1, area.Height - margin * 2));
        var wanted = _manualSize ?? WantedSize(path, dpi);
        var min = _manualSize.HasValue ? MinimumSize : new Size(S(MinLogicalWidth), S(MinLogicalHeight));
        var size = new Size(
            Math.Clamp(S(wanted.Width), Math.Min(min.Width, available.Width), available.Width),
            Math.Clamp(S(wanted.Height), Math.Min(min.Height, available.Height), available.Height));
        if (Alongside)
        {
            var work = new Rectangle(area.Left + margin, area.Top + margin, available.Width, available.Height);
            return BesideBounds(folderBounds, work, size, S(10), _manualSize.HasValue ? 0 : S(640));
        }
        return new Rectangle(
            new Point(
                Math.Clamp(folderBounds.Left, area.Left + margin, Math.Max(area.Left + margin, area.Right - margin - size.Width)),
                Math.Clamp(folderBounds.Top, area.Top + margin, Math.Max(area.Top + margin, area.Bottom - margin - size.Height))),
            size);
    }

    // Tile the initial windows when there's enough room. Never constrain a user's
    // manual size to the remaining strip beside the list, or tie the two heights together.
    internal static Rectangle BesideBounds(Rectangle list, Rectangle work, Size wanted, int gap, int readableWidth)
    {
        var width = Math.Min(wanted.Width, work.Width);
        var height = Math.Min(wanted.Height, work.Height);
        var right = work.Right - list.Right - gap;
        var left = list.Left - work.Left - gap;
        var free = Math.Max(left, right);
        if (readableWidth > 0 && free < width)
            width = free >= readableWidth ? free : Math.Min(width, Math.Max(readableWidth, work.Width * 55 / 100));
        var x = right >= width || (left < width && right >= left)
            ? list.Right + gap : list.Left - gap - width;
        return new Rectangle(Math.Clamp(x, work.Left, work.Right - width),
            Math.Clamp(list.Top, work.Top, work.Bottom - height), width, height);
    }

    /// <summary>预览窗默认大小（逻辑像素）：表格偏宽、文档和 PDF 偏高、图片按自身比例。</summary>
    private Size WantedSize(string path, int dpi)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".xlsx" or ".xlsm" or ".xls" => new Size(1080, 900),
            ".pdf" => new Size(820, 940),
            ".docx" or ".md" or ".markdown" => new Size(780, 940),
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".webp" =>
                _imagePixels is { } pixels && string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)
                    ? ImageSize(pixels, dpi) : new Size(820, 820),
            _ => new Size(760, 700)
        };
    }

    private static Size ImageSize(Size pixels, int dpi)
    {
        var logicalWidth = pixels.Width * 96f / dpi;
        var logicalHeight = pixels.Height * 96f / dpi;
        const int maxWidth = 1100, maxHeight = 960, minWidth = 520, minHeight = 480;
        var width = Math.Clamp(logicalWidth, minWidth, maxWidth);
        var height = width * logicalHeight / Math.Max(1f, logicalWidth);
        if (height > maxHeight)
        {
            height = maxHeight;
            width = height * logicalWidth / Math.Max(1f, logicalHeight);
        }
        if (height < minHeight)
        {
            height = minHeight;
            width = height * logicalWidth / Math.Max(1f, logicalHeight);
        }
        return new Size((int)Math.Round(Math.Min(width, maxWidth)), (int)Math.Round(Math.Min(height, maxHeight)));
    }
}
