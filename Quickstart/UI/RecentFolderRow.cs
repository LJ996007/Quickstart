namespace Quickstart.UI;

using Quickstart.Utils;

// Keep native menu selection, scrolling, keyboard navigation and full-path tooltips.
internal sealed class RecentFolderRow : ToolStripMenuItem
{
    private readonly string[] _cells;
    private readonly int[] _edges;
    private readonly Font _nameFont;
    private readonly int _inset;
    private readonly bool _header;

    public RecentFolderRow(string[] cells, Font font, Font nameFont, Size size, int inset, bool header = false)
    {
        Font = font;
        _header = header;
        Enabled = !header;
        AutoSize = false;
        Size = size;
        _inset = inset;
        _edges = [0, size.Width * 36 / 100, size.Width * 78 / 100, size.Width];
        _nameFont = nameFont;
        _cells = new string[cells.Length];
        for (int i = 0; i < cells.Length; i++)
            _cells[i] = FolderPathLabel.Compact(cells[i], i == 0 && !header ? nameFont : font, _edges[i + 1] - _edges[i] - 2 * inset);
        Text = string.Join(" · ", cells);
        AccessibleName = Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_header ? UiTheme.SurfaceAlt : Selected ? UiTheme.SelectionFill : UiTheme.Card);
        for (int i = 0; i < _cells.Length; i++)
        {
            var rect = new Rectangle(_edges[i] + _inset, 0, _edges[i + 1] - _edges[i] - 2 * _inset, Height);
            TextRenderer.DrawText(e.Graphics, _cells[i], i == 0 && !_header ? _nameFont : Font, rect,
                i == 0 && !_header ? UiTheme.TextPrimary : UiTheme.TextSecondary,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
        }
    }
}
