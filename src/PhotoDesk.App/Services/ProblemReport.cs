using System.IO.Compression;
using System.Text;

namespace PhotoDesk.Services;

/// <summary>Local summary without raw logs, user details, paths or server addresses.</summary>
public static class ProblemReport
{
    public static string Create()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var path = Path.Combine(desktop, $"PhotoDeskPublic-report-{DateTime.Now:yyyy-MM-dd-HHmm}.zip");
        if (File.Exists(path)) path = Path.ChangeExtension(path, $"{Guid.NewGuid():N}.zip");

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add(zip, "summary.txt", Describe());
        return path;
    }

    private static string Describe()
    {
        var text = new StringBuilder();
        text.AppendLine($"PhotoDesk Public {typeof(App).Assembly.GetName().Version?.ToString(3)}");
        text.AppendLine($"Windows: {Environment.OSVersion.VersionString}");
        text.AppendLine($"Library available: {AppServices.Library.HasData}");
        text.AppendLine($"Uploading: {AppServices.Upload.IsRunning}");
        text.AppendLine($"Thumbnail count: {CountFiles("thumbs")}");
        return text.ToString();
    }

    private static string CountFiles(string folder)
    {
        try
        {
            var dir = Path.Combine(AppServices.Media.RootDir, folder);
            return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count().ToString("N0") : "0";
        }
        catch (Exception)
        {
            return "?";
        }
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(true));
        writer.Write(content);
    }
}
