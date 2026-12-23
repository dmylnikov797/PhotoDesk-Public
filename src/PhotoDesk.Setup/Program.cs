using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PhotoDesk.Setup;

/// <summary>
/// PhotoDesk-Setup.exe            — the installer window;
/// PhotoDesk-Setup.exe /update /pid=N — started by PhotoDesk: waits for it to exit, installs, starts the new version;
/// PhotoDesk-Setup.exe /silent    — no window (tests);
/// uninstall.exe /uninstall       — removes PhotoDesk (the stub without the program).
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var installer = new Installer();
        bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

        if (!installer.HasPayload || Has("/uninstall"))
            return Uninstall(args, Has("/silent"));

        if (Has("/silent"))
        {
            Installer.CloseRunningApps(TimeSpan.FromSeconds(20));
            installer.Install(true, (_, _) => { });
            return 0;
        }

        var pid = args.Select(a => a.StartsWith("/pid=", StringComparison.OrdinalIgnoreCase) && int.TryParse(a.Substring(5), out var n) ? n : 0)
            .FirstOrDefault(n => n > 0);
        Application.Run(new SetupForm(installer, Has("/update"), pid));
        return 0;
    }

    private static int Uninstall(string[] args, bool silent)
    {
        // The uninstaller lives in the folder it deletes: run a copy from %TEMP%.
        var self = Process.GetCurrentProcess().MainModule!.FileName;
        if (self.StartsWith(Installer.InstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var copy = Path.Combine(Path.GetTempPath(), "PhotoDesk-uninstall.exe");
            File.Copy(self, copy, true);
            Process.Start(new ProcessStartInfo(copy, string.Join(" ", args.Concat(["/uninstall"]))) { UseShellExecute = false });
            return 0;
        }

        if (silent)
        {
            Installer.Uninstall(false);
            return 0;
        }

        using var form = new UninstallForm();
        Application.Run(form);
        return 0;
    }
}
