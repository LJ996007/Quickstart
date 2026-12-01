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

    private readonly OfficePreviewPane _pane = new() { Dock = DockStyle.Fill };
    private string? _path;
    private Size? _manualSize;
    private Size? _imagePixels;
    private Rectangle _folderBounds;
    private const int ResizeGrip = 6;

    public event Action? BackRequested;
    public event Action? OpenRequested;

    internal static bool CanPreviewFile(FileSearchResult file, out string reason)
    {
        reason = !OfficePreviewDocument.IsSupported(file.FullPath) ? "此类型暂不支持预览，双击或用默认程序打开"
            : file.Size > OfficePreviewDocument.MaxFileBytes ? "文件超过 64 MB，双击用默认程序打开" : "";
        return reason.Length == 0;
    }

    public FilePreviewPopup() : this("返回目录") { }

    internal FilePreviewPopup(string backLabel)
    {
        Text = "文件预览";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        BackColor = UiTheme.Card;
        SetStyle(ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        ForeColor = UiTheme.TextPrimary;
        FormStyler.ApplyRounded(this);
        FormStyler.DisablePopupTransitions(this);
        Controls.Add(_pane);
        _pane.UseStandaloneToolbar(backLabel);
        _pane.TitleDragRequested += BeginTitleDrag;
        _pane.ImageDecoded += pixels =>
        {
            _imagePixels = pixels;
            if (Visible && _manualSize == null && _path != null)
                ApplyBounds(_path, _folderBounds);
        };

        _pane.OpenRequested += (_, _) => OpenRequested?.Invoke();
        _pane.BackRequested += (_, _) => BackRequested?.Invoke();
        _pane.PinToggled += (_, _) => TopMost = _pane.Pinned;
        _pane.EscapeRequested += (_, _) => Hide();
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
            _path = null;
            _imagePixels = null;
            _pane.Clear();
        }
    }

    internal Task WarmUpAsync(string path, Rectangle ownerBounds)
    {
        if (!Visible)
            PopupWarmup.Run(() =>
            {
                ApplyBounds(path, ownerBounds);
                PopupWarmup.CreateHiddenHandles(this);
            });
        return _pane.WarmUpAsync();
    }

    // Start the same preview while the list is still receiving a possible second click.
    // Never replace a visible (possibly pinned) document before the click is confirmed.
    internal void PrepareFile(string path, Rectangle ownerBounds)
    {
        if (Visible) return;
        _path = path;
        _imagePixels = null;
        _folderBounds = ownerBounds;
        PopupWarmup.Run(() =>
        {
            ApplyBounds(path, ownerBounds);
            if (!IsHandleCreated) PopupWarmup.CreateHiddenHandles(this);
        });
        _ = _pane.PreviewAsync(path);
    }

    internal void DiscardPreparedFile()
    {
        if (Visible || _path == null) return;
        _path = null;
        _imagePixels = null;
        _pane.Clear();
    }

    public void ShowFile(string path, Rectangle folderBounds)
    {
        if (!string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) _imagePixels = null;
        _path = path;
        _folderBounds = folderBounds;
        Text = Path.GetFileName(path) + " - 文件预览";
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        // Keep a manually arranged preview in place while switching documents.
        if (!Visible || _manualSize == null) ApplyBounds(path, folderBounds);
        _ = _pane.PreviewAsync(path);
        if (!Visible) Show();
        _pane.ReportVisibleDocument();
        Activate();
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
        _manualSize = new Size((int)Math.Round(Width * 96d / DeviceDpi), (int)Math.Round(Height * 96d / DeviceDpi));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        using var border = new Pen(UiTheme.Border);
        e.Graphics.DrawRectangle(border, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
    }

    private void BeginTitleDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Clicks != 1) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        Hide();
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x84 || m.Result != (IntPtr)1) return; // WM_NCHITTEST, HTCLIENT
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
        return new Rectangle(
            new Point(
                Math.Clamp(folderBounds.Left, area.Left + margin, Math.Max(area.Left + margin, area.Right - margin - size.Width)),
                Math.Clamp(folderBounds.Top, area.Top + margin, Math.Max(area.Top + margin, area.Bottom - margin - size.Height))),
            size);
    }

    /// <summary>预览窗默认大小（逻辑像素）：表格偏宽、文档和 PDF 偏高、图片按自身比例。</summary>
    private Size WantedSize(string path, int dpi)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".xlsx" or ".xls" => new Size(980, 780),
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
