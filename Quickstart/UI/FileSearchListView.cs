namespace Quickstart.UI;

/// <summary>Keep native hot-label painting out of the custom Details renderer.</summary>
internal sealed class FileSearchListView : ListView
{
    public FileSearchListView() => DoubleBuffered = true;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x2A1 && OwnerDraw && View == View.Details) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == 0x200 && m.WParam == IntPtr.Zero && OwnerDraw && View == View.Details)
        {
            // comctl32 repaints the name label on hover independently of custom row drawing.
            // Passive movement needs no native hot tracking; button/drag/scroll messages still pass through.
            var value = m.LParam.ToInt64();
            var point = new Point(unchecked((short)value), unchecked((short)(value >> 16)));
            var tracking = new MouseTracking { Size = System.Runtime.InteropServices.Marshal.SizeOf<MouseTracking>(), Flags = 2, Window = Handle };
            TrackMouseEvent(ref tracking);
            OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, point.X, point.Y, 0));
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MouseTracking { public int Size; public int Flags; public IntPtr Window; public int HoverTime; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref MouseTracking tracking);
}
