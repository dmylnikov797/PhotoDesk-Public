using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Setup;

/// <summary>Shared look of the installer and uninstaller windows: icon and title on top, text, then buttons.</summary>
internal class SetupWindow : Form
{
    protected readonly TableLayoutPanel Body = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 1,
        Padding = new Padding(28, 24, 28, 12),
        AutoSize = true,
    };

    protected readonly FlowLayoutPanel Buttons = new()
    {
        Dock = DockStyle.Bottom,
        FlowDirection = FlowDirection.RightToLeft,
        AutoSize = true,
        Padding = new Padding(20, 12, 20, 16),
        BackColor = Color.FromArgb(243, 243, 246),
    };

    protected readonly Label Title = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 16f), Margin = new Padding(12, 6, 0, 0) };

    protected SetupWindow()
    {
        Text = "PhotoDesk";
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        ClientSize = new Size(560, 360);
        Icon = Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule!.FileName);

        var header = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 0, 0, 14) };
        header.Controls.Add(new PictureBox { Image = Icon!.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(44, 44) });
        header.Controls.Add(Title);
        Body.Controls.Add(header);

        Controls.Add(Body);
        Controls.Add(Buttons);
    }

    protected Label AddText(string text, Color? color = null)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(500, 0),
            ForeColor = color ?? Color.FromArgb(60, 60, 67),
            Margin = new Padding(0, 0, 0, 10),
        };
        Body.Controls.Add(label);
        return label;
    }

    protected Button AddButton(string text, bool primary, EventHandler click)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(110, 34),
            Margin = new Padding(8, 0, 0, 0),
            FlatStyle = primary ? FlatStyle.Flat : FlatStyle.System,
        };
        if (primary)
        {
            button.BackColor = Color.FromArgb(0x5B, 0x5F, 0xD6);
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderSize = 0;
        }
        button.Click += click;
        Buttons.Controls.Add(button);
        return button;
    }

    protected static void Error(IWin32Window owner, string text) =>
        MessageBox.Show(owner, text, "PhotoDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
}

internal sealed class SetupForm : SetupWindow
{
    private readonly Installer _installer;
    private readonly bool _update;
    private readonly int _waitPid;
    private readonly CheckBox _desktop = new() { Text = T("Ярлык на рабочем столе"), AutoSize = true, Checked = true, Margin = new Padding(0, 4, 0, 10) };
    private readonly CheckBox _launch = new() { Text = T("Запустить PhotoDesk"), AutoSize = true, Checked = true, Visible = false, Margin = new Padding(0, 4, 0, 10) };
    private readonly ProgressBar _progress = new() { Width = 500, Height = 8, Maximum = 1000, Visible = false, Style = ProgressBarStyle.Continuous };
    private readonly Label _status;
    private readonly Label _intro;
    private readonly Button _install;
    private readonly Button _cancel;
    private bool _done;

    public SetupForm(Installer installer, bool update, int waitPid)
    {
        _installer = installer;
        _update = update;
        _waitPid = waitPid;
        var version = installer.PayloadVersion;
        Title.Text = $"PhotoDesk {version}";
        Text = update ? T("Обновление PhotoDesk") : T("Установка PhotoDesk");

        var installed = Installer.InstalledVersion;
        _intro = AddText(update
            ? T("Устанавливается новая версия. PhotoDesk запустится сам, как только всё будет готово.")
            : installed is { Length: > 0 }
                ? F("Сейчас установлена версия {0} — она будет заменена на {1}. Настройки, вход и офлайн-библиотека сохранятся.", installed, version)
                : T("PhotoDesk — ваши фото из Immich на компьютере: лента, поиск, альбомы и отбор.\n\nПрограмма устанавливается только для вашей учётной записи Windows, права администратора не нужны."));
        AddText(T("Папка: ") + Installer.InstallDir, Color.FromArgb(110, 110, 120));
        _desktop.Checked = !Installer.IsInstalled || Installer.DesktopShortcutExists;
        Body.Controls.Add(_desktop);
        Body.Controls.Add(_progress);
        _status = AddText("", Color.FromArgb(110, 110, 120));
        Body.Controls.Add(_launch);

        _cancel = AddButton(T("Отмена"), false, (_, _) => Close());
        _install = AddButton(installed is { Length: > 0 } ? T("Обновить") : T("Установить"), true, Install_Click);
        AcceptButton = _install;

        if (update)
        {
            _desktop.Visible = false;
            Shown += async (_, _) => await RunAsync();
        }
    }

    private async void Install_Click(object? sender, EventArgs e)
    {
        if (_done)
        {
            if (_launch.Checked)
                TryLaunch();
            Close();
            return;
        }

        if (Installer.RunningApps().Count > 0)
        {
            var answer = MessageBox.Show(this, T("PhotoDesk сейчас открыт. Закрыть его и продолжить установку?"), "PhotoDesk",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.OK)
                return;
        }
        await RunAsync();
    }

    private async Task RunAsync()
    {
        _install.Enabled = false;
        _cancel.Enabled = false;
        _desktop.Enabled = false;
        _progress.Visible = true;
        var desktop = _update ? Installer.DesktopShortcutExists || !Installer.IsInstalled : _desktop.Checked;
        try
        {
            _status.Text = T("Ожидание закрытия PhotoDesk…");
            await Task.Run(() =>
            {
                if (_waitPid > 0)
                {
                    try { Process.GetProcessById(_waitPid).WaitForExit(60_000); }
                    catch (ArgumentException) { /* already exited */ }
                }
                if (!Installer.CloseRunningApps(TimeSpan.FromSeconds(30)))
                    throw new InvalidOperationException(T("PhotoDesk не закрылся. Закройте его и запустите установку ещё раз."));
            });

            var progress = new Progress<(double Share, string Text)>(p =>
            {
                _progress.Value = (int)(p.Share * 1000);
                _status.Text = p.Text;
            });
            IProgress<(double, string)> report = progress;
            await Task.Run(() => _installer.Install(desktop, (share, text) => report.Report((share, text))));
        }
        catch (Exception ex)
        {
            _status.Text = "";
            _progress.Visible = false;
            Error(this, T("Установка не удалась: ") + ex.Message);
            _install.Enabled = true;
            _cancel.Enabled = true;
            _desktop.Enabled = true;
            return;
        }

        if (_update)
        {
            TryLaunch();
            Close();
            return;
        }

        _done = true;
        _intro.Text = T("PhotoDesk установлен. Ярлык есть в меню «Пуск»") + (desktop ? T(" и на рабочем столе.") : ".");
        _status.Text = T("Удалить программу можно в «Параметры Windows → Приложения».");
        _progress.Visible = false;
        _desktop.Visible = false;
        _launch.Visible = true;
        _cancel.Visible = false;
        _install.Text = T("Готово");
        _install.Enabled = true;
    }

    private void TryLaunch()
    {
        try { Installer.Launch(); }
        catch (Exception ex) { Error(this, T("Не удалось запустить PhotoDesk: ") + ex.Message); }
    }
}

internal sealed class UninstallForm : SetupWindow
{
    private readonly CheckBox _data = new()
    {
        Text = T("Удалить также настройки и офлайн-библиотеку"),
        AutoSize = true,
        Margin = new Padding(0, 4, 0, 10),
    };

    public UninstallForm()
    {
        Title.Text = T("Удаление PhotoDesk");
        Text = T("Удаление PhotoDesk");
        ClientSize = new Size(560, 300);
        AddText(T("PhotoDesk будет удалён с компьютера. Фото на сервере Immich это не затрагивает."));
        Body.Controls.Add(_data);
        AddText(T("Без этой галочки настройки и кэш останутся в ") + Installer.DataDir + T(" — пригодятся, если установить PhotoDesk снова."),
            Color.FromArgb(110, 110, 120));

        AddButton(T("Отмена"), false, (_, _) => Close());
        AddButton(T("Удалить"), true, async (sender, _) =>
        {
            ((Button)sender!).Enabled = false;
            UseWaitCursor = true;
            try
            {
                var removeData = _data.Checked;
                await Task.Run(() => Installer.Uninstall(removeData));
                MessageBox.Show(this, T("PhotoDesk удалён."), "PhotoDesk", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Error(this, T("Не удалось удалить полностью: ") + ex.Message);
            }
            Close();
        });
    }
}
