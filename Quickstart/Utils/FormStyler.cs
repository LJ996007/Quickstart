namespace Quickstart.Utils;

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

/// <summary>
/// Applies a consistent rounded-corner treatment to application-owned forms.
/// </summary>
public static class FormStyler
{
    public const int StandardCornerRadius = 10;
    internal const int ControlCornerRadius = 6;
    private const int DwmWindowCornerPreferenceAttribute = 33;
    private const int DwmTransitionsForceDisabled = 3;

    internal static void ApplyPopupFrame(Form form)
    {
        ApplyDialog(form);
        form.Paint += (_, e) =>
        {
            if (form.WindowState != FormWindowState.Normal) return;
            DrawRoundedSurface(e.Graphics, form, StandardCornerRadius, Color.Empty, UiTheme.Border);
        };
    }

    internal static void DrawRoundedSurface(Graphics graphics, Control control, int logicalRadius,
        Color fill, Color border)
    {
        var rect = new Rectangle(0, 0, control.ClientSize.Width - 1, control.ClientSize.Height - 1);
        var radius = Math.Min(UiScaleHelper.Scale(control, logicalRadius), Math.Min(rect.Width, rect.Height) / 2);
        if (radius <= 0) return;
        using var path = CreateRoundedPath(rect, radius);
        var smoothing = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (!fill.IsEmpty)
        {
            using var brush = new SolidBrush(fill);
            graphics.FillPath(brush, path);
        }
        using var pen = new Pen(border);
        graphics.DrawPath(pen, path);
        graphics.SmoothingMode = smoothing;
    }

    internal static void ApplyDialog(Form form)
    {
        form.BackColor = UiTheme.Card;
        form.ForeColor = UiTheme.TextPrimary;
        ApplyRounded(form);
    }

    public static void ApplyRounded(Form form, int logicalCornerRadius = StandardCornerRadius)
    {
        ArgumentNullException.ThrowIfNull(form);

        var systemCorners = false;
        void RefreshRoundedAppearance()
        {
            systemCorners = TryApplySystemRoundedCorners(form.Handle);
            if (systemCorners)
            {
                ClearRegion(form);
            }
            else
            {
                UpdateRoundedRegion(form, logicalCornerRadius);
            }
        }

        form.HandleCreated += (_, _) => RefreshRoundedAppearance();
        form.Resize += (_, _) =>
        {
            if (form.IsHandleCreated && !systemCorners) UpdateRoundedRegion(form, logicalCornerRadius);
        };
        form.DpiChanged += (_, _) => RefreshRoundedAppearance();
        form.FormClosed += (_, _) => ClearRegion(form);

        if (form.IsHandleCreated)
            RefreshRoundedAppearance();
    }

    internal static void DisablePopupTransitions(Form form)
    {
        void Apply()
        {
            // Gesture windows supply their own motion. Independent DWM transitions
            // on the bar and both columns make the middle-click group appear in stages.
            var disabled = 1;
            DwmSetWindowAttribute(form.Handle, DwmTransitionsForceDisabled, ref disabled, sizeof(int));
        }
        form.HandleCreated += (_, _) => Apply();
        if (form.IsHandleCreated) Apply();
    }

    private static void UpdateRoundedRegion(Form form, int logicalCornerRadius)
    {
        if (form.Width <= 0 || form.Height <= 0)
            return;

        int radius = Math.Min(
            UiScaleHelper.Scale(form, logicalCornerRadius),
            Math.Min(form.Width, form.Height) / 2);

        if (radius <= 0 || form.WindowState == FormWindowState.Maximized)
        {
            ClearRegion(form);
            return;
        }

        using var path = CreateRoundedPath(new Rectangle(Point.Empty, form.Size), radius);
        SetRegion(form, new Region(path));
    }

    private static void ClearRegion(Form form)
    {
        var oldRegion = form.Region;
        form.Region = null;
        oldRegion?.Dispose();
    }

    private static void SetRegion(Form form, Region region)
    {
        var oldRegion = form.Region;
        form.Region = region;
        oldRegion?.Dispose();
    }

    internal static GraphicsPath CreateRoundedPath(Rectangle rect, int radius)
    {
        int diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static bool TryApplySystemRoundedCorners(IntPtr handle)
    {
        if (handle == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return false;

        int preference = (int)DwmWindowCornerPreference.Round;
        return DwmSetWindowAttribute(handle, DwmWindowCornerPreferenceAttribute, ref preference, sizeof(int)) == 0;
    }

    private enum DwmWindowCornerPreference
    {
        Default = 0,
        DoNotRound = 1,
        Round = 2,
        RoundSmall = 3
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);
}
