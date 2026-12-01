namespace Quickstart.UI;

using Quickstart.Utils;
using System.Drawing.Drawing2D;

internal sealed class RecentFolderMenu : ContextMenuStrip
{
    private int _first, _capacity = 12, _wheelRemainder;
    private bool _systemCorners;
    public event Action? NearEnd;

    public RecentFolderMenu()
    {
        ShowImageMargin = false;
        ShowItemToolTips = false;
        DropShadowEnabled = false;
        BackColor = UiTheme.Card;
        Renderer = new ToolStripProfessionalRenderer { RoundedEdges = false };
    }

    public void PrepareViewport(int availableHeight, int rowHeight)
    {
        _capacity = Math.Clamp((availableHeight - Padding.Vertical - 2) / rowHeight - 1, 1, 12);
        _wheelRemainder = 0;
        PositionRows(0);
    }

    public void PositionRows(int first)
    {
        _first = Math.Clamp(first, 0, Math.Max(0, Items.Count - 1 - _capacity));
        SuspendLayout();
        try
        {
            for (int i = 1; i < Items.Count; i++)
            {
                bool show = i > _first && i <= _first + _capacity;
                if (Items[i].Available != show) Items[i].Available = show;
            }
        }
        finally { ResumeLayout(true); }
    }

    public void UpdatePage() => PositionRows(_first);

    private void ScrollRows(int distance)
    {
        var next = Math.Clamp(_first + distance, 0, Math.Max(0, Items.Count - 1 - _capacity));
        if (next != _first)
        {
            var old = _first;
            _first = next;
            SuspendLayout();
            try
            {
                for (int i = old + 1; i <= old + _capacity; i++)
                    if (i <= next || i > next + _capacity) Items[i].Available = false;
                for (int i = next + 1; i <= next + _capacity; i++)
                    if (i <= old || i > old + _capacity) Items[i].Available = true;
            }
            finally { ResumeLayout(true); }
        }
        if (distance > 0 && _first + _capacity + 3 >= Items.Count - 1) NearEnd?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _wheelRemainder += e.Delta;
        var ticks = _wheelRemainder / SystemInformation.MouseWheelScrollDelta;
        _wheelRemainder %= SystemInformation.MouseWheelScrollDelta;
        var lines = SystemInformation.MouseWheelScrollLines;
        if (ticks != 0 && lines != 0) ScrollRows(-ticks * (lines < 0 ? _capacity : lines));
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        var end = Math.Min(Items.Count - 1, _first + _capacity);
        if (end > 0 && keyData == Keys.Down && Items[end].Selected)
        {
            ScrollRows(1);
            Items[Math.Min(Items.Count - 1, _first + _capacity)].Select();
            return true;
        }
        if (_first > 0 && keyData == Keys.Up && Items[_first + 1].Selected)
        {
            ScrollRows(-1);
            Items[_first + 1].Select();
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _systemCorners = FormStyler.TryApplySystemRoundedCorners(Handle);
        UpdateOutline();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsHandleCreated && !_systemCorners) UpdateOutline();
    }

    private void UpdateOutline()
    {
        var old = Region;
        if (_systemCorners)
        {
            if (old == null) return;
            Region = null;
        }
        else
        {
            if (Width < 3 || Height < 3) return;
            using var path = Outline(ClientRectangle);
            Region = new Region(path);
        }
        old?.Dispose();
    }

    private GraphicsPath Outline(Rectangle rect)
    {
        var radius = Math.Min(UiScaleHelper.Scale(this, FormStyler.StandardCornerRadius), Math.Min(rect.Width, rect.Height) / 2);
        return FormStyler.CreateRoundedPath(rect, radius);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_systemCorners || Width < 3 || Height < 3) return;
        using var path = Outline(new Rectangle(0, 0, Width - 1, Height - 1));
        using var pen = new Pen(UiTheme.Border);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(pen, path);
    }
}
