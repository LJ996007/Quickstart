namespace Quickstart.UI;

using System.Drawing.Drawing2D;
using Quickstart.Utils;

internal sealed class RoundedComboBox : ComboBox
{
    private bool _hovered;

    public RoundedComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        BackColor = UiTheme.Card;
        ForeColor = UiTheme.TextPrimary;
        IntegralHeight = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }

    // Keep the native list, keyboard navigation and accessibility. Paint only the closed field.
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? UiTheme.Card);
        FormStyler.DrawRoundedSurface(g, this, FormStyler.ControlCornerRadius,
            _hovered && Enabled ? UiTheme.HoverFill : BackColor,
            Focused || DroppedDown ? UiTheme.Accent : _hovered ? UiTheme.AccentMuted : UiTheme.Border);
        var scale = DeviceDpi / 96f;
        var inset = LogicalToDeviceUnits(10);
        var text = new Rectangle(inset, 0, Math.Max(0, Width - inset - LogicalToDeviceUnits(27)), Height);
        TextRenderer.DrawText(g, Text, Font, text, Enabled ? ForeColor : UiTheme.TextDisabled,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var x = Width - 15 * scale;
        var y = Height / 2f;
        using var pen = new Pen(Enabled ? UiTheme.TextSecondary : UiTheme.TextDisabled, 1.35f * scale);
        g.DrawLines(pen, new PointF[] { new(x - 4 * scale, y - 2 * scale), new(x, y + 2 * scale), new(x + 4 * scale, y - 2 * scale) });
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        using var background = new SolidBrush(selected ? UiTheme.SelectionFill : BackColor);
        e.Graphics.FillRectangle(background, e.Bounds);
        var bounds = Rectangle.Inflate(e.Bounds, -(int)Math.Round(8 * DeviceDpi / 96d), 0);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, bounds,
            selected ? UiTheme.AccentText : ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }
}
