namespace Quickstart.UI;

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Quickstart.Utils;

internal sealed class SearchQueryBox : TextBox
{
    internal bool Composing { get; private set; }
    internal event EventHandler? CompositionChanged;

    [System.ComponentModel.DefaultValue(false)]
    internal bool ShowFocusedPlaceholder { get; set; }

    private string _cueText = "";
    [System.ComponentModel.DefaultValue("")]
    internal string CueText
    {
        get => _cueText;
        set
        {
            if (_cueText == value) return;
            _cueText = value;
            ApplyCue();
        }
    }

    private void ApplyCue()
    {
        // The native EDIT owns the background, text, caret and cue in one paint.
        // TextBox.PlaceholderText would paint an additional managed cue when unfocused.
        if (IsHandleCreated)
            SendMessage(Handle, 0x1501, ShowFocusedPlaceholder ? 1 : 0, _cueText);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyCue();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string text);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x010D) // WM_IME_STARTCOMPOSITION
        {
            Composing = true;
            CompositionChanged?.Invoke(this, EventArgs.Empty);
        }
        base.WndProc(ref m);
        if (m.Msg == 0x010E && Composing) // WM_IME_ENDCOMPOSITION
        {
            Composing = false;
            CompositionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>Centers a native, accessible text input inside a flat field.</summary>
internal sealed class FileSearchField : Panel
{
    private readonly TextBox _input;
    private readonly bool _search;

    private readonly bool _grip;

    public FileSearchField(TextBox input, bool search, bool dragGrip = false)
    {
        _input = input;
        _search = search;
        _grip = dragGrip;
        if (_grip) Cursor = Cursors.SizeAll;
        input.Cursor = Cursors.IBeam;
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = search ? UiTheme.Card : UiTheme.SurfaceAlt;
        input.BorderStyle = BorderStyle.None;
        input.Dock = DockStyle.None;
        input.BackColor = BackColor;
        input.ForeColor = UiTheme.TextPrimary;
        input.Margin = Padding.Empty;
        input.GotFocus += (_, _) => Invalidate();
        input.LostFocus += (_, _) => Invalidate();
        Controls.Add(input);
        if (!_grip) MouseDown += (_, _) => input.Focus();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        var scale = DeviceDpi / 96f;
        var left = (int)Math.Round((_search ? 36 : 12) * scale);
        var right = (int)Math.Round((_grip ? 32 : 12) * scale);
        _input.SetBounds(left, Math.Max(0, (Height - _input.PreferredHeight) / 2),
            Math.Max(0, Width - left - right), _input.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_grip)
        {
            e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Card);
            FormStyler.DrawRoundedSurface(e.Graphics, this, FormStyler.ControlCornerRadius,
                BackColor, _input.Focused ? UiTheme.Accent : UiTheme.Border);
        }
        if (!_search) return;
        var scale = DeviceDpi / 96f;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(UiTheme.TextSecondary, 1.5f * scale);
        if (_grip)
        {
            using var dot = new SolidBrush(UiTheme.TextMuted);
            for (var row = -1; row <= 1; row++)
                for (var col = 0; col < 2; col++)
                    e.Graphics.FillEllipse(dot, Width - (19 - col * 4) * scale, Height / 2f + (row * 4 - 1) * scale, 2 * scale, 2 * scale);
        }
        var x = 12 * scale;
        var y = Height / 2f - 6 * scale;
        e.Graphics.DrawEllipse(pen, x, y, 10 * scale, 10 * scale);
        e.Graphics.DrawLine(pen, x + 8 * scale, y + 8 * scale, x + 13 * scale, y + 13 * scale);
    }
}

internal sealed class FileSearchToggle : CheckBox
{
    private bool _hovered;
    public FileSearchToggle()
    {
        DoubleBuffered = true;
        Appearance = Appearance.Button;
        FlatStyle = FlatStyle.Flat;
        TextAlign = ContentAlignment.MiddleCenter;
        UseVisualStyleBackColor = false;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Card);
        var fill = Checked ? UiTheme.SelectionFill : _hovered && Enabled ? UiTheme.HoverFill : UiTheme.Card;
        var edge = Focused && ShowFocusCues ? UiTheme.Accent : Checked || _hovered ? UiTheme.AccentMuted : UiTheme.Border;
        FormStyler.DrawRoundedSurface(e.Graphics, this, FormStyler.ControlCornerRadius, fill, edge);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
            !Enabled ? UiTheme.TextDisabled : Checked ? UiTheme.AccentText : UiTheme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal enum FileSearchGlyph { Back, Up, Maximize, Restore, Close, Pin, Settings, Previous, Next, PopOut, ExternalOpen, Folders, CopyFile }

/// <summary>Small vector buttons retain native Button keyboard and accessibility behavior.</summary>
internal sealed class FileSearchIconButton : Button
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal FileSearchGlyph Glyph { get; set; }
    private bool _hovered;
    private bool _pressed;

    public FileSearchIconButton(FileSearchGlyph glyph, string name)
    {
        Glyph = glyph;
        AccessibleName = name;
        Text = "";
        DoubleBuffered = true;
        UiTheme.StyleFlatButton(this, UiTheme.Card);
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var background = _pressed ? UiTheme.ButtonPressedFill : _hovered ? UiTheme.ButtonHoverFill : BackColor;
        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Card);
        if (background != UiTheme.Card)
            FormStyler.DrawRoundedSurface(e.Graphics, this, FormStyler.ControlCornerRadius, background, background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = DeviceDpi / 96f;
        var x = Width / 2f;
        var y = Height / 2f;
        var d = 5 * scale;
        using var pen = new Pen(Enabled ? UiTheme.TextSecondary : UiTheme.TextDisabled, 1.5f * scale);
        pen.StartCap = LineCap.Round;
        pen.EndCap = LineCap.Round;
        pen.LineJoin = LineJoin.Round;
        switch (Glyph)
        {
            case FileSearchGlyph.Pin:
                e.Graphics.DrawLine(pen, x - d, y - d, x + d, y - d);
                e.Graphics.DrawLines(pen, new PointF[] { new(x - d / 2, y - d), new(x - d / 2, y), new(x - d, y + d / 2), new(x + d, y + d / 2), new(x + d / 2, y), new(x + d / 2, y - d) });
                e.Graphics.DrawLine(pen, x, y + d / 2, x, y + d * 1.5f);
                break;
            case FileSearchGlyph.Back:
                e.Graphics.DrawLines(pen, new PointF[] { new(x, y - d), new(x - d, y), new(x, y + d) });
                e.Graphics.DrawLine(pen, x - d, y, x + d, y);
                break;
            case FileSearchGlyph.Up:
                e.Graphics.DrawLines(pen, new PointF[] { new(x - d, y), new(x, y - d), new(x + d, y) });
                e.Graphics.DrawLine(pen, x, y - d, x, y + d);
                break;
            case FileSearchGlyph.Previous:
                e.Graphics.DrawLines(pen, new PointF[] { new(x - d * 0.85f, y + d * 0.35f), new(x, y - d * 0.55f), new(x + d * 0.85f, y + d * 0.35f) });
                break;
            case FileSearchGlyph.Next:
                e.Graphics.DrawLines(pen, new PointF[] { new(x - d * 0.85f, y - d * 0.35f), new(x, y + d * 0.55f), new(x + d * 0.85f, y - d * 0.35f) });
                break;
            case FileSearchGlyph.PopOut:
            case FileSearchGlyph.ExternalOpen:
                e.Graphics.DrawLines(pen, new PointF[] { new(x + d * 0.1f, y - d), new(x - d, y - d), new(x - d, y + d), new(x + d, y + d), new(x + d, y - d * 0.1f) });
                e.Graphics.DrawLine(pen, x - d * 0.15f, y + d * 0.15f, x + d, y - d);
                e.Graphics.DrawLines(pen, new PointF[] { new(x + d * 0.35f, y - d), new(x + d, y - d), new(x + d, y - d * 0.35f) });
                break;
            case FileSearchGlyph.Folders:
                e.Graphics.DrawPolygon(pen, new PointF[]
                {
                    new(x - d * 1.1f, y - d * 0.75f),
                    new(x - d * 0.25f, y - d * 0.75f),
                    new(x, y - d * 0.4f),
                    new(x + d * 1.1f, y - d * 0.4f),
                    new(x + d * 1.1f, y + d * 0.85f),
                    new(x - d * 1.1f, y + d * 0.85f)
                });
                break;
            case FileSearchGlyph.Settings:
                var innerR = d * 0.48f;
                var outerR = d * 1.05f;
                e.Graphics.DrawEllipse(pen, x - innerR, y - innerR, innerR * 2, innerR * 2);
                for (var i = 0; i < 6; i++)
                {
                    var rad = i * MathF.PI / 3f;
                    var cos = MathF.Cos(rad);
                    var sin = MathF.Sin(rad);
                    e.Graphics.DrawLine(pen, x + cos * (innerR + scale * 0.7f), y + sin * (innerR + scale * 0.7f),
                        x + cos * outerR, y + sin * outerR);
                }
                break;
            case FileSearchGlyph.CopyFile:
                e.Graphics.DrawRectangle(pen, x - d * 0.85f, y - d * 0.45f, d * 1.25f, d * 1.45f);
                e.Graphics.DrawLines(pen, new PointF[]
                {
                    new(x - d * 0.35f, y - d * 0.45f),
                    new(x - d * 0.35f, y - d * 0.95f),
                    new(x + d * 0.9f, y - d * 0.95f),
                    new(x + d * 0.9f, y + d * 0.55f),
                    new(x + d * 0.4f, y + d * 0.55f)
                });
                break;
            case FileSearchGlyph.Close:
                e.Graphics.DrawLine(pen, x - d, y - d, x + d, y + d);
                e.Graphics.DrawLine(pen, x + d, y - d, x - d, y + d);
                break;
            case FileSearchGlyph.Restore:
                e.Graphics.DrawRectangle(pen, x - d + 3 * scale, y - d, 8 * scale, 8 * scale);
                using (var fill = new SolidBrush(background)) e.Graphics.FillRectangle(fill, x - d, y - d + 3 * scale, 8 * scale, 8 * scale);
                e.Graphics.DrawRectangle(pen, x - d, y - d + 3 * scale, 8 * scale, 8 * scale);
                break;
            default:
                e.Graphics.DrawRectangle(pen, x - d, y - d, d * 2, d * 2);
                break;
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4));
    }
}
