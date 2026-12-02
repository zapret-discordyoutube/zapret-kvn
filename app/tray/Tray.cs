using System.Drawing;
using System.Windows.Forms;
namespace Kvn.Tray;

/// Notification-area icon with a small menu; the icon colour follows the connection state.
public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon _ni; readonly ToolStripMenuItem _toggle; Icon? _icon;
    public event Action? Open, Toggle, Exit;
    /// The right button: the app shows its own popup menu at this screen point (the native menu is not used).
    public event Action<System.Drawing.Point>? RightClick;
    public TrayIcon()
    {
        _toggle = new ToolStripMenuItem("Подключиться");
        _ni = new NotifyIcon { Text = "Zapret KVN", Visible = true };
        _ni.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) RightClick?.Invoke(Cursor.Position); else if (e.Button == MouseButtons.Left) Open?.Invoke(); };
        SetState("off");
    }
    public void SetState(string key)
    {
        var c = key switch { "on" => Color.FromArgb(46, 194, 126), "connecting" or "stopping" => Color.FromArgb(245, 166, 35), _ => Color.FromArgb(142, 142, 147) };
        using var bmp = new Bitmap(32, 32); using (var g = Graphics.FromImage(bmp)) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.Clear(Color.Transparent); using var b = new SolidBrush(c); g.FillEllipse(b, 3, 3, 26, 26); using var p = new Pen(Color.White, 3); g.DrawArc(p, 9, 9, 14, 14, -60, 300); g.DrawLine(p, 16, 7, 16, 15); }
        var old = _icon; _icon = Icon.FromHandle(bmp.GetHicon()); _ni.Icon = _icon; old?.Dispose();
        _toggle.Text = key == "on" ? "Отключиться" : "Подключиться"; _ni.Text = key == "on" ? "Zapret KVN: подключено" : "Zapret KVN: отключено";
    }
    public void Balloon(string text) => _ni.ShowBalloonTip(2500, "Zapret KVN", text, ToolTipIcon.None);
    public void Dispose() { _ni.Visible = false; _ni.Dispose(); _icon?.Dispose(); }
}
