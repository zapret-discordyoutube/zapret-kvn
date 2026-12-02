using System.Diagnostics;
using System.Drawing;
using System.Reflection;

namespace Setup;

sealed class InstallerForm : Form
{
    readonly TextBox _dir = new(); readonly CheckBox _desktop = new() { Text = "Ярлык на рабочем столе", Checked = true, AutoSize = true };
    readonly CheckBox _auto = new() { Text = "Запускать вместе с Windows", AutoSize = true }, _run = new() { Text = "Запустить Zapret KVN", Checked = true, AutoSize = true, Visible = false };
    readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Continuous, Visible = false };
    readonly Label _status = new() { AutoSize = false }, _title = new(), _sub = new();
    readonly Button _ok = new() { Text = "Установить" }, _cancel = new() { Text = "Отмена" }, _browse = new() { Text = "Обзор…" };
    bool _busy, _done;

    public InstallerForm(string dir, bool desktop, bool autostart, bool update)
    {
        Text = $"Установка Zapret KVN {Program.Version}"; ClientSize = new Size(600, 400); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f); BackColor = Color.White; Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png")) { if (s != null) Controls.Add(new PictureBox { Image = Image.FromStream(s), SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(28, 28, 72, 72) }); }
        _title.Text = update || Directory.Exists(Path.Combine(dir, "app")) ? "Обновление Zapret KVN" : "Установка Zapret KVN"; _title.Font = new Font("Segoe UI Semibold", 17f); _title.Bounds = new Rectangle(116, 28, 460, 38);
        _sub.Text = $"Версия {Program.Version}. Программа ставится только для вашего пользователя, права администратора не нужны."; _sub.Bounds = new Rectangle(118, 68, 456, 44); _sub.ForeColor = Color.FromArgb(90, 90, 96);
        var l = new Label { Text = "Папка установки", Bounds = new Rectangle(30, 136, 300, 20), ForeColor = Color.FromArgb(90, 90, 96) };
        _desktop.Checked = desktop; _auto.Checked = autostart; _dir.Text = dir; _dir.Bounds = new Rectangle(30, 160, 450, 26); _browse.Bounds = new Rectangle(490, 158, 84, 30);
        _desktop.Location = new Point(30, 206); _auto.Location = new Point(30, 234); _run.Location = new Point(30, 262);
        _bar.Bounds = new Rectangle(30, 304, 544, 14); _status.Bounds = new Rectangle(30, 324, 544, 22);
        _ok.Bounds = new Rectangle(386, 352, 100, 32); _cancel.Bounds = new Rectangle(494, 352, 80, 32); AcceptButton = _ok; CancelButton = _cancel;
        Controls.AddRange(new Control[] { _title, _sub, l, _dir, _browse, _desktop, _auto, _run, _bar, _status, _ok, _cancel });
        _browse.Click += (_, _) => { using var d = new FolderBrowserDialog { SelectedPath = _dir.Text, Description = "Папка установки Zapret KVN" }; if (d.ShowDialog(this) == DialogResult.OK) _dir.Text = Path.Combine(d.SelectedPath, Path.GetFileName(d.SelectedPath).Equals("Zapret KVN", StringComparison.OrdinalIgnoreCase) ? "" : "Zapret KVN").TrimEnd('\\'); };
        _cancel.Click += (_, _) => { if (!_busy) Close(); };
        _ok.Click += async (_, _) => await OnOk();
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };
    }

    async Task OnOk()
    {
        if (_done) { if (_run.Checked) Process.Start(new ProcessStartInfo(Path.Combine(_dir.Text, "ZapretKVN.exe")) { UseShellExecute = false }); Close(); return; }
        var dir = _dir.Text.Trim(); if (dir.Length < 4 || !Path.IsPathRooted(dir)) { MessageBox.Show(this, "Укажите полный путь к папке.", "Zapret KVN", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        _busy = true; _ok.Enabled = _cancel.Enabled = _browse.Enabled = _dir.Enabled = _desktop.Enabled = _auto.Enabled = false; _bar.Visible = true;
        var progress = new Progress<(int pct, string text)>(p => { _bar.Value = Math.Clamp(p.pct, 0, 100); _status.Text = p.text; });
        bool desktop = _desktop.Checked, auto = _auto.Checked;
        try
        {
            await Task.Run(() => Program.Install(dir, desktop, auto, progress));
            _done = true; _title.Text = "Zapret KVN установлен"; _sub.Text = "Ярлык есть в меню «Пуск». Удалить программу можно в «Параметры → Приложения»."; _run.Visible = true; _ok.Text = "Готово"; _ok.Enabled = true; _status.Text = "Установка завершена."; _cancel.Visible = false;
        }
        catch (Exception e) { MessageBox.Show(this, "Не удалось установить программу:\n" + e.Message, "Zapret KVN", MessageBoxButtons.OK, MessageBoxIcon.Error); _ok.Enabled = _cancel.Enabled = _browse.Enabled = _dir.Enabled = _desktop.Enabled = _auto.Enabled = true; _bar.Visible = false; }
        finally { _busy = false; }
    }
}
