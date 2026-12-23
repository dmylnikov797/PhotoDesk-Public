using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Setup;

/// <summary>
/// Installs PhotoDesk for the current user into %LOCALAPPDATA%\Programs\PhotoDesk: no administrator rights needed.
/// The program is a zip appended to this exe: [setup exe][zip][zip length: 8 bytes][magic: "PDSETUP1"].
/// The same exe without the zip is the uninstaller.
/// </summary>
public sealed class Installer
{
    private const string Magic = "PDSETUP1";
    public const string AppName = "PhotoDeskPublic";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PhotoDeskPublic";

    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    public static string AppExe => Path.Combine(InstallDir, "PhotoDesk.exe");

    private static string DesktopShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

    private static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");

    private readonly string _self = Process.GetCurrentProcess().MainModule!.FileName;
    private readonly long _stubLength;
    private readonly long _payloadLength;

    public Installer()
    {
        using var file = File.OpenRead(_self);
        if (file.Length < 16)
            return;
        file.Seek(-16, SeekOrigin.End);
        var tail = new byte[16];
        file.Read(tail, 0, 16);
        if (Encoding.ASCII.GetString(tail, 8, 8) != Magic)
        {
            _stubLength = file.Length;
            return;
        }
        _payloadLength = BitConverter.ToInt64(tail, 0);
        _stubLength = file.Length - 16 - _payloadLength;
    }

    /// <summary>False for the uninstaller (the stub without the program).</summary>
    public bool HasPayload => _payloadLength > 0;

    public static bool IsInstalled => File.Exists(AppExe);

    public static bool DesktopShortcutExists => File.Exists(DesktopShortcut);

    /// <summary>Version of the program inside this installer (install-info.json in the zip).</summary>
    public string PayloadVersion
    {
        get
        {
            using var zip = OpenPayload();
            var entry = zip.GetEntry("install-info.json");
            if (entry is null)
                return "";
            using var reader = new StreamReader(entry.Open());
            var m = Regex.Match(reader.ReadToEnd(), "\"version\"\\s*:\\s*\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : "";
        }
    }

    public static string? InstalledVersion =>
        Registry.CurrentUser.OpenSubKey(UninstallKey)?.GetValue("DisplayVersion") as string;

    /// <summary>PhotoDesk processes started from the install folder.</summary>
    public static List<Process> RunningApps()
    {
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName("PhotoDesk"))
        {
            try
            {
                if (string.Equals(Path.GetDirectoryName(p.MainModule!.FileName), InstallDir, StringComparison.OrdinalIgnoreCase))
                    list.Add(p);
            }
            catch (Exception)
            {
                // Another user's process or already gone.
            }
        }
        return list;
    }

    /// <summary>Asks the running copies to close (as if their window was closed), then waits.</summary>
    public static bool CloseRunningApps(TimeSpan timeout)
    {
        foreach (var p in RunningApps())
            p.CloseMainWindow();
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (RunningApps().Count == 0)
                return true;
            Thread.Sleep(300);
        }
        return RunningApps().Count == 0;
    }

    public void Install(bool desktopShortcut, Action<double, string> progress)
    {
        var version = PayloadVersion;
        var staging = InstallDir + ".new";
        var old = InstallDir + ".old";
        DeleteDir(staging);
        DeleteDir(old);
        Directory.CreateDirectory(staging);

        progress(0, T("Распаковка файлов…"));
        using (var zip = OpenPayload())
        {
            long total = zip.Entries.Sum(e => e.Length), done = 0;
            foreach (var entry in zip.Entries)
            {
                var target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                if (!target.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
                done += entry.Length;
                progress(total > 0 ? 0.9 * done / total : 0, T("Распаковка файлов…"));
            }
        }

        // The uninstaller is this exe without the program.
        using (var src = File.OpenRead(_self))
        using (var dst = File.Create(Path.Combine(staging, "uninstall.exe")))
        {
            var buffer = new byte[1 << 16];
            long left = _stubLength;
            while (left > 0)
            {
                var n = src.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n <= 0) break;
                dst.Write(buffer, 0, n);
                left -= n;
            }
        }

        progress(0.92, T("Замена прежней версии…"));
        if (!Directory.Exists(InstallDir))
        {
            Retry(() => Directory.Move(staging, InstallDir));
        }
        else
        {
            var moved = false;
            try
            {
                Retry(() => Directory.Move(InstallDir, old));
                moved = true;
            }
            catch (IOException)
            {
                // The folder itself is held (the Windows indexer, a window opened from it) while its files are free:
                // replace the files one by one instead.
                ReplaceFiles(staging, InstallDir);
                DeleteDir(staging);
            }
            if (moved)
            {
                try
                {
                    Retry(() => Directory.Move(staging, InstallDir));
                }
                catch (Exception)
                {
                    Directory.Move(old, InstallDir); // put the previous version back
                    throw;
                }
                DeleteDir(old);
            }
        }

        progress(0.96, T("Ярлыки и регистрация…"));
        CreateShortcut(StartMenuShortcut);
        if (desktopShortcut)
            CreateShortcut(DesktopShortcut);
        Register(version);
        progress(1, T("Готово"));
    }

    public static void Uninstall(bool removeData)
    {
        CloseRunningApps(TimeSpan.FromSeconds(10));
        foreach (var p in RunningApps())
        {
            try { p.Kill(); } catch (Exception) { }
        }
        DeleteFile(DesktopShortcut);
        DeleteFile(StartMenuShortcut);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        DeleteDir(InstallDir);
        if (removeData)
            DeleteDir(DataDir);
    }

    public static void Launch() => Process.Start(new ProcessStartInfo(AppExe) { UseShellExecute = true, WorkingDirectory = InstallDir });

    private ZipArchive OpenPayload()
    {
        var file = File.OpenRead(_self);
        return new ZipArchive(new SubStream(file, _stubLength, _payloadLength), ZipArchiveMode.Read);
    }

    private static void CreateShortcut(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic shell = Activator.CreateInstance(type)!;
        var link = shell.CreateShortcut(path);
        link.TargetPath = AppExe;
        link.WorkingDirectory = InstallDir;
        link.IconLocation = AppExe + ",0";
        link.Description = T("PhotoDesk — фото из Immich на компьютере");
        link.Save();
    }

    private static void Register(string version)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", version);
        key.SetValue("DisplayIcon", AppExe + ",0");
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{Path.Combine(InstallDir, "uninstall.exe")}\" /uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        var size = new DirectoryInfo(InstallDir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        key.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
    }

    /// <summary>Makes <paramref name="target"/> hold exactly the files of <paramref name="source"/>, file by file.</summary>
    private static void ReplaceFiles(string source, string target)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = file.Substring(source.Length + 1);
            wanted.Add(relative);
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Retry(() => File.Copy(file, destination, true));
        }
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).ToList())
        {
            if (!wanted.Contains(file.Substring(target.Length + 1)))
                DeleteFile(file);
        }
        foreach (var dir in Directory.EnumerateDirectories(target, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch (IOException)
            {
                // An empty folder left behind is harmless.
            }
        }
    }

    /// <summary>Files can stay locked for a moment after PhotoDesk exits (antivirus, the indexer).</summary>
    private static void Retry(Action action)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && i < 20)
            {
                Thread.Sleep(500);
            }
        }
    }

    private static void DeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Retry(() => Directory.Delete(path, true));
        }
        catch (Exception)
        {
            // Leftovers in a folder nobody uses are harmless.
        }
    }

    private static void DeleteFile(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }
}

/// <summary>A read-only window into a larger stream: the zip appended to the exe.</summary>
internal sealed class SubStream(Stream inner, long offset, long length) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => _position = value;
    }

    public override int Read(byte[] buffer, int index, int count)
    {
        count = (int)Math.Min(count, length - _position);
        if (count <= 0)
            return 0;
        inner.Position = offset + _position;
        var n = inner.Read(buffer, index, count);
        _position += n;
        return n;
    }

    public override long Seek(long delta, SeekOrigin origin) => _position = origin switch
    {
        SeekOrigin.Begin => delta,
        SeekOrigin.Current => _position + delta,
        _ => length + delta,
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int index, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}
