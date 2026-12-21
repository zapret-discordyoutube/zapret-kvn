using System.Drawing;
using System.Reflection;

namespace Setup;

/// The wizard: welcome, folder, options, progress, done. Back / Next / Cancel at the bottom, one page at a time.
sealed class InstallerForm : Form
{
    enum Page { Welcome, Folder, Options, Progress, Done }
    Page _page = Page.Welcome;
    readonly bool _update, _moving;
    readonly Panel _body = new() { Bounds = new Rectangle(0, 112, 640, 300), BackColor = Color.White };
    readonly Panel _bottom = new() { Bounds = new Rectangle(0, 412, 640, 58), BackColor = Color.FromArgb(243, 243, 245) };
    readonly Label _title = new(), _sub = new();
    readonly Button _back = new() { Text = "< Назад" }, _next = new() { Text = "Далее >" }, _cancel = new() { Text = "Отмена" };
    readonly TextBox _dir = new(); readonly Button _browse = new() { Text = "Обзор…" }; readonly Label _dirNote = new() { AutoSize = false, ForeColor = Color.FromArgb(90, 90, 96) }, _space = new() { AutoSize = false, ForeColor = Color.FromArgb(90, 90, 96) };
    readonly CheckBox _desktop = new() { Text = "Ярлык на рабочем столе", AutoSize = true }, _auto = new() { Text = "Запускать вместе с Windows (в области уведомлений)", AutoSize = true }, _run = new() { Text = "Запустить Zapret KVN", Checked = true, AutoSize = true };
    readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Continuous };
    readonly Label _status = new() { AutoSize = false, ForeColor = Color.FromArgb(90, 90, 96) };
    bool _busy; string _installedDir = "";
    static readonly Color Muted = Color.FromArgb(90, 90, 96);

    public InstallerForm(string dir, bool desktop, bool autostart, bool update, bool moving)
    {
        _update = update; _moving = moving;
        Text = $"Zapret KVN {Program.Version}"; ClientSize = new Size(640, 470); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.75f); BackColor = Color.White; Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        var header = new Panel { Bounds = new Rectangle(0, 0, 640, 112), BackColor = Color.FromArgb(247, 247, 250) };
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png")) { if (s != null) header.Controls.Add(new PictureBox { Image = Image.FromStream(s), SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(28, 22, 68, 68), BackColor = Color.Transparent }); }
        _title.Font = new Font("Segoe UI Semibold", 16f); _title.Bounds = new Rectangle(112, 22, 500, 34); _title.BackColor = Color.Transparent;
        _sub.Bounds = new Rectangle(114, 58, 500, 44); _sub.ForeColor = Muted; _sub.BackColor = Color.Transparent;
        header.Controls.AddRange(new Control[] { _title, _sub }); header.Controls.Add(new Label { Bounds = new Rectangle(0, 111, 640, 1), BackColor = Color.FromArgb(225, 225, 230) });
        _bottom.Controls.Add(new Label { Bounds = new Rectangle(0, 0, 640, 1), BackColor = Color.FromArgb(225, 225, 230) });
        _back.Bounds = new Rectangle(330, 13, 96, 32); _next.Bounds = new Rectangle(432, 13, 104, 32); _cancel.Bounds = new Rectangle(546, 13, 80, 32);
        _bottom.Controls.AddRange(new Control[] { _back, _next, _cancel });
        Controls.AddRange(new Control[] { header, _body, _bottom }); AcceptButton = _next; CancelButton = _cancel;
        _dir.Text = dir; _desktop.Checked = desktop; _auto.Checked = autostart;
        _browse.Click += (_, _) => { using var d = new FolderBrowserDialog { SelectedPath = Directory.Exists(_dir.Text) ? _dir.Text : Path.GetDirectoryName(_dir.Text) ?? "", Description = "Папка установки Zapret KVN", UseDescriptionForTitle = true }; if (d.ShowDialog(this) == DialogResult.OK) { _dir.Text = Program.OwnFolder(d.SelectedPath); UpdateSpace(); } };
        _dir.TextChanged += (_, _) => UpdateSpace();
        _back.Click += (_, _) => Go(_page - 1);
        _next.Click += async (_, _) => await OnNext();
        _cancel.Click += (_, _) => { if (!_busy) Close(); };
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };
        Go(Page.Welcome);
    }

    void Go(Page page)
    {
        _page = page; _body.Controls.Clear();
        _back.Visible = page is Page.Folder or Page.Options; _cancel.Visible = page != Page.Done; _next.Enabled = page != Page.Progress; _back.Enabled = true; _cancel.Enabled = page != Page.Progress;
        switch (page)
        {
            case Page.Welcome:
                _title.Text = _update ? "Обновление Zapret KVN" : "Установка Zapret KVN";
                _sub.Text = $"Версия {Program.Version}. Программа ставится для всех пользователей этого компьютера.";
                Add(Para(_update
                    ? "Мастер обновит Zapret KVN до новой версии. Заменятся только изменившиеся файлы, а подписки, серверы и настройки останутся как были."
                    : "Мастер установит Zapret KVN на этот компьютер. Понадобятся права администратора: программа ставится в Program Files, чтобы ею могли пользоваться все пользователи.", 28, 26, 584, 60));
                if (_moving) Add(Para("Сейчас Zapret KVN стоит только для вашего пользователя. Мастер перенесёт программу в Program Files и уберёт прежнюю копию. Подписки, серверы и настройки хранятся отдельно и не пропадут.", 28, 96, 584, 60, Muted));
                Add(Para("Нажмите «Далее», чтобы продолжить.", 28, 176, 584, 24, Muted));
                _next.Text = "Далее >"; break;
            case Page.Folder:
                _title.Text = "Папка установки"; _sub.Text = "Куда поставить программу. Если выбрать папку, где уже лежат другие файлы, программа встанет в отдельную подпапку «Zapret KVN».";
                Add(Para("Папка", 28, 26, 300, 22, Muted)); _dir.Bounds = new Rectangle(28, 52, 490, 28); _browse.Bounds = new Rectangle(526, 50, 86, 32); Add(_dir); Add(_browse);
                _dirNote.Bounds = new Rectangle(28, 92, 584, 44); _space.Bounds = new Rectangle(28, 140, 584, 44); Add(_dirNote); Add(_space); UpdateSpace();
                _next.Text = "Далее >"; break;
            case Page.Options:
                _title.Text = "Параметры"; _sub.Text = "Их можно поменять потом в настройках программы.";
                _desktop.Location = new Point(28, 28); _auto.Location = new Point(28, 62); Add(_desktop); Add(_auto);
                Add(Para("Ярлык в меню «Пуск» создаётся всегда. Удалить программу можно в «Параметры → Приложения»: уйдут только её собственные файлы.", 28, 104, 584, 44, Muted));
                _next.Text = _update ? "Обновить" : "Установить"; break;
            case Page.Progress:
                _title.Text = _update ? "Обновление…" : "Установка…"; _sub.Text = "Файлы копируются в папку программы. Это займёт около минуты.";
                _bar.Bounds = new Rectangle(28, 40, 584, 18); _status.Bounds = new Rectangle(28, 66, 584, 24); Add(_bar); Add(_status); break;
            case Page.Done:
                _title.Text = _update ? "Zapret KVN обновлён" : "Zapret KVN установлен"; _sub.Text = $"Версия {Program.Version} в папке {_installedDir}";
                Add(Para("Ярлык есть в меню «Пуск». Удалить программу можно в «Параметры → Приложения».", 28, 26, 584, 44));
                _run.Location = new Point(28, 80); Add(_run); _next.Text = "Готово"; _next.Enabled = true; break;
        }
    }

    void Add(Control c) => _body.Controls.Add(c);
    static Label Para(string text, int x, int y, int w, int h, Color? color = null) => new() { Text = text, Bounds = new Rectangle(x, y, w, h), ForeColor = color ?? Color.FromArgb(30, 30, 34) };

    void UpdateSpace()
    {
        var dir = _dir.Text.Trim(); long need = Program.PayloadBytes();
        _dirNote.Text = Directory.Exists(dir) && File.Exists(Path.Combine(dir, Kvn.Swap.AppSwap.LauncherName)) ? "В этой папке уже стоит Zapret KVN: заменятся только изменившиеся файлы." : "";
        try { var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!); _space.Text = $"Нужно на диске: около {need / 1048576} МБ. Свободно на диске {drive.Name.TrimEnd('\\')} {drive.AvailableFreeSpace / 1073741824.0:0.#} ГБ."; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { _space.Text = $"Нужно на диске: около {need / 1048576} МБ."; }
    }

    async Task OnNext()
    {
        switch (_page)
        {
            case Page.Welcome: Go(Page.Folder); return;
            case Page.Folder:
            {
                var dir = _dir.Text.Trim(); if (dir.Length < 4 || !Path.IsPathRooted(dir)) { MessageBox.Show(this, "Укажите полный путь к папке.", "Zapret KVN", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                var own = Program.OwnFolder(dir); if (own != dir.TrimEnd('\\')) { _dir.Text = own; MessageBox.Show(this, "В выбранной папке уже есть другие файлы, поэтому программа встанет в подпапку:\n" + own, "Zapret KVN", MessageBoxButtons.OK, MessageBoxIcon.Information); }
                Go(Page.Options); return;
            }
            case Page.Options:
            {
                var dir = _dir.Text.Trim().TrimEnd('\\'); bool desktop = _desktop.Checked, auto = _auto.Checked; Go(Page.Progress); _busy = true;
                var progress = new Progress<(int Percent, string Text)>(p => { _bar.Value = Math.Clamp(p.Percent, 0, 100); _status.Text = p.Text; });
                try { await Task.Run(() => Program.Install(dir, desktop, auto, progress)); _installedDir = dir; _busy = false; Go(Page.Done); }
                catch (Exception e) { _busy = false; MessageBox.Show(this, "Не удалось установить программу:\n" + e.Message, "Zapret KVN", MessageBoxButtons.OK, MessageBoxIcon.Error); Go(Page.Options); }
                return;
            }
            case Page.Done: if (_run.Checked) { try { Program.Start(_installedDir); } catch (Exception) { } } Close(); return;
        }
    }

    /// Render mode: every page drawn to a PNG (the owner's rule: show every picture that changed). Nothing is installed.
    public static void Shoot(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var (update, moving, name) in new[] { (false, false, "install"), (true, true, "move") })
        {
            using var f = new InstallerForm(Program.DefaultDir, true, false, update, moving) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) }; f.Show(); Application.DoEvents();
            void Save(string page) { Application.DoEvents(); using var bmp = new Bitmap(f.Width, f.Height); f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(folder, $"setup-{name}-{page}.png"), System.Drawing.Imaging.ImageFormat.Png); }
            f.Go(Page.Welcome); Save("1-welcome"); f.Go(Page.Folder); Save("2-folder"); f.Go(Page.Options); Save("3-options");
            f.Go(Page.Progress); f._bar.Value = 42; f._status.Text = "Копирование файлов…"; Save("4-progress");
            f._installedDir = Program.DefaultDir; f.Go(Page.Done); Save("5-done"); f._busy = false; f.Close();
        }
    }
}
