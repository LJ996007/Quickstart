namespace Quickstart.Core;

using System.Runtime.InteropServices;

// Raw Input is delivered asynchronously and never blocks other applications' keyboard input.
internal sealed class DoubleCtrlGesture : NativeWindow, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Device { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public uint Type, Size; public nint Device, Parameter; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardPacket
    {
        public Header Header;
        public ushort Scan, Flags, Reserved, Key;
        public uint Message, Extra;
    }

    private bool _enabled;
    private int _held;
    private bool _clean, _firstTap;
    private uint _downTime, _upTime;
    private readonly uint _interval = (uint)SystemInformation.DoubleClickTime;
    public event Action? Pressed;

    public bool SetEnabled(bool enabled)
    {
        if (_enabled == enabled) return true;
        if (Handle == 0) CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        var device = new Device { Page = 1, Usage = 6, Flags = enabled ? 0x100u : 1u, Target = enabled ? Handle : 0 };
        if (!RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<Device>())) return false;
        _enabled = enabled;
        _held = 0;
        _clean = _firstTap = false;
        return true;
    }

    protected override unsafe void WndProc(ref Message m)
    {
        if (_enabled && m.Msg == 0x00ff)
        {
            uint size = (uint)sizeof(KeyboardPacket);
            if (GetRawInputData(m.LParam, 0x10000003, out var packet, ref size, (uint)sizeof(Header)) == sizeof(KeyboardPacket)
                && packet.Header.Type == 1)
            {
                bool ctrl = packet.Key is 0x11 or 0xa2 or 0xa3;
                bool up = (packet.Flags & 1) != 0;
                if (ProcessKey(ctrl, up, (packet.Flags & 2) == 0 ? 1 : 2, unchecked((uint)GetMessageTime())))
                    Pressed?.Invoke();
            }
        }
        base.WndProc(ref m);
    }

    private bool ProcessKey(bool ctrl, bool up, int side, uint time)
    {
        if (!ctrl) { _clean = _firstTap = false; return false; }
        if (!up)
        {
            if ((_held & side) != 0) return false;
            _clean = _held == 0 && (Control.ModifierKeys & (Keys.Shift | Keys.Alt)) == 0
                && GetAsyncKeyState(0x5b) >= 0 && GetAsyncKeyState(0x5c) >= 0;
            _held |= side;
            _downTime = time;
            if (!_clean || time - _upTime > _interval) _firstTap = false;
            return false;
        }
        if ((_held & side) == 0) return false;
        _held &= ~side;
        if (!_clean || time - _downTime > _interval) { _firstTap = false; return false; }
        _clean = false;
        _upTime = time;
        _firstTap = !_firstTap;
        return !_firstTap;
    }

    public void Dispose() { SetEnabled(false); if (Handle != 0) DestroyHandle(); }

    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint input, uint command, out KeyboardPacket packet, ref uint size, uint headerSize);
    [DllImport("user32.dll")] private static extern int GetMessageTime();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
