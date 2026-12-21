using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
namespace Kvn.Tray;

/// Notification-area icon; the icon colour follows the connection state. Plain Win32 (Shell_NotifyIcon and a hidden window) since 2026-12-21 (owner: «размер пакета жирный»): the Windows Forms version pulled the whole
/// Windows desktop framework (System.Windows.Forms, its designer, WPF helpers) into the package for this one icon. Create it on the window thread: its messages come through that thread's queue.
/// The icon comes back by itself after Explorer restarts («TaskbarCreated»).
public sealed class TrayIcon : IDisposable
{
    const uint WmTray = 0x8000 + 17, IconId = 1; const uint WmLButtonUp = 0x0202, WmRButtonUp = 0x0205;
    const uint NimAdd = 0, NimModify = 1, NimDelete = 2; const uint NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 16;
    static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated"); static int _classes;
    readonly WndProc _proc; readonly IntPtr _hwnd; readonly string _class; IntPtr _icon; string _tip = "Zapret KVN"; bool _shown, _disposed;
    /// The left button.
    public event Action? Open;
    /// The right button: the app shows its own popup menu at this screen point (there is no native menu).
    public event Action<Point>? RightClick;

    public TrayIcon()
    {
        _proc = OnMessage; _class = "ZapretKvnTray" + Interlocked.Increment(ref _classes); var instance = GetModuleHandle(null);
        var wc = new WndClass { Proc = Marshal.GetFunctionPointerForDelegate(_proc), Instance = instance, ClassName = _class };
        if (RegisterClass(ref wc) == 0) throw new Win32Exception();
        _hwnd = CreateWindowEx(0, _class, "Zapret KVN tray", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);   // a hidden top-level window: a message-only one would never hear the «TaskbarCreated» broadcast
        if (_hwnd == IntPtr.Zero) throw new Win32Exception();
        // the app runs elevated and Explorer does not: without this Windows drops Explorer's messages to the window
        foreach (var m in new[] { TaskbarCreated, WmTray }) ChangeWindowMessageFilterEx(_hwnd, m, 1, IntPtr.Zero);
        SetState("off");
    }

    public void SetState(string key)
    {
        if (_disposed) return;
        var c = key switch { "on" => Color.FromArgb(46, 194, 126), "silent" => Color.FromArgb(229, 72, 77), "connecting" or "stopping" => Color.FromArgb(245, 166, 35), _ => Color.FromArgb(142, 142, 147) };
        var old = _icon; _icon = ToIcon(TrayGlyph.Draw(32, c), 32); _tip = key == "on" ? "Zapret KVN: подключено" : key == "silent" ? "Zapret KVN: сервер не отвечает" : "Zapret KVN: отключено";
        Show(); if (old != IntPtr.Zero) DestroyIcon(old);
    }

    public void Balloon(string text)
    {
        if (_disposed) return; var d = Data(NifInfo); d.InfoTitle = "Zapret KVN"; d.Info = text.Length > 255 ? text[..254] + "…" : text; Shell_NotifyIcon(NimModify, ref d);
    }

    /// Whether Explorer really holds the icon now (its place on the screen can be asked), for the self-test.
    public bool IsPresent { get { var id = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = _hwnd, Id = IconId }; return Shell_NotifyIconGetRect(ref id, out _) == 0; } }
    /// The self-test presses the icon the way Explorer does: by its message to the hidden window.
    public void PressForTest(bool right = false) => PostMessage(_hwnd, WmTray, (IntPtr)IconId, (IntPtr)(right ? WmRButtonUp : WmLButtonUp));

    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        if (_shown) { var d = Data(0); Shell_NotifyIcon(NimDelete, ref d); _shown = false; }
        DestroyWindow(_hwnd); UnregisterClass(_class, GetModuleHandle(null)); if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
    }

    void Show()
    {
        var d = Data(NifMessage | NifIcon | NifTip); d.Tip = _tip; d.Icon = _icon;
        // change first, add when there is nothing to change: Windows also says «TaskbarCreated» on a scale change, with the icon still there. False while Explorer is not there yet (sign-in): «TaskbarCreated» adds it later.
        _shown = Shell_NotifyIcon(NimModify, ref d) || Shell_NotifyIcon(NimAdd, ref d);
    }

    NotifyIconData Data(uint flags) => new() { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = _hwnd, Id = IconId, Flags = flags, CallbackMessage = WmTray, Tip = "", Info = "", InfoTitle = "" };

    IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            if (msg == WmTray)
            {
                var button = (uint)(l.ToInt64() & 0xFFFF);
                if (button == WmLButtonUp) Open?.Invoke(); else if (button == WmRButtonUp && GetCursorPos(out var p)) RightClick?.Invoke(new Point(p.X, p.Y));
                return IntPtr.Zero;
            }
            if (msg == TaskbarCreated && !_disposed) { Show(); return IntPtr.Zero; }
        }
        catch (Exception) { }   // an exception must never cross into the window procedure's native caller
        return DefWindowProc(hwnd, msg, w, l);
    }

    static IntPtr ToIcon(byte[] bgra, int size)
    {
        var mask = CreateBitmap(size, size, 1, 1, new byte[(size + 15) / 16 * 2 * size]); var color = CreateBitmap(size, size, 1, 32, bgra);
        try { var info = new IconInfo { IsIcon = true, Mask = mask, Color = color }; var icon = CreateIconIndirect(ref info); return icon != IntPtr.Zero ? icon : throw new Win32Exception(); }
        finally { DeleteObject(mask); DeleteObject(color); }
    }

    delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WndClass { public uint Style; public IntPtr Proc; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background; public string? MenuName; public string ClassName; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct NotifyIconData
    {
        public uint Size; public IntPtr Window; public uint Id, Flags, CallbackMessage; public IntPtr Icon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip; public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info; public uint Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle; public uint InfoFlags; public Guid Item; public IntPtr BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] struct IconIdentifier { public uint Size; public IntPtr Window; public uint Id; public Guid Item; }
    [StructLayout(LayoutKind.Sequential)] struct IconInfo { [MarshalAs(UnmanagedType.Bool)] public bool IsIcon; public uint HotX, HotY; public IntPtr Mask, Color; }
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref IconIdentifier id, out NativeRect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClass(ref WndClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClass(string name, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr changed);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint p);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr CreateIconIndirect(ref IconInfo info);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll")] static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bits, byte[] data);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}

/// The picture of the icon: a disc in the state's colour with a white power sign, drawn without a graphics library (8×8 samples a pixel), the same shape as before on its 32-point canvas.
public static class TrayGlyph
{
    /// `size`×`size` pixels, rows from the top, blue-green-red-alpha, alpha not multiplied in.
    public static byte[] Draw(int size, Color disc)
    {
        const int S = 8; var px = new byte[size * size * 4]; double unit = 32.0 / size;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int inDisc = 0, inSign = 0;
                for (int j = 0; j < S; j++)
                    for (int i = 0; i < S; i++)
                    {
                        double dx = (x + (i + 0.5) / S) * unit - 16, dy = (y + (j + 0.5) / S) * unit - 16, r = Math.Sqrt(dx * dx + dy * dy);
                        if (r > 13) continue; inDisc++;
                        bool ring = r is >= 5.5 and <= 8.5 && !(dy < 0 && Math.Abs(dx) < -dy * 0.57735);   // open at the top: 30 degrees to each side of the vertical
                        bool bar = Math.Abs(dx) <= 1.5 && dy is >= -9 and <= -1;
                        if (ring || bar) inSign++;
                    }
                if (inDisc == 0) continue; int at = (y * size + x) * 4; double white = (double)inSign / inDisc;
                px[at] = Mix(disc.B, white); px[at + 1] = Mix(disc.G, white); px[at + 2] = Mix(disc.R, white); px[at + 3] = (byte)Math.Round(255.0 * inDisc / (S * S));
            }
        return px;
        static byte Mix(byte c, double white) => (byte)Math.Round(c + (255 - c) * white);
    }
}
