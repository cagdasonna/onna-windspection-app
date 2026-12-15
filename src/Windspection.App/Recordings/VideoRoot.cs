using System.IO;
using System.Text.Json;

namespace Windspection.App.Recordings;

/// <summary>
/// The folder that holds one sub-folder per recording (Saha-Türbin-Kanat-Bölüm), e.g. E:\360-videos.
/// Remembered in %LOCALAPPDATA%\Windspection\settings.json; first guess: the nearest folder above
/// the app that has recording sub-folders (the app lives in E:\360-videos\_windspection-test\uygulama).
/// </summary>
public static class VideoRoot
{
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windspection", "settings.json");

    public static string? Get()
    {
        try
        {
            if (File.Exists(SettingsPath)
                && JsonDocument.Parse(File.ReadAllText(SettingsPath)).RootElement.TryGetProperty("videoRoot", out var v)
                && v.GetString() is { } saved && Directory.Exists(saved))
                return saved;
        }
        catch { /* bad settings file: fall back to the guess */ }
        return Guess();
    }

    public static void Set(string root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { videoRoot = root }));
    }

    private static string? Guess()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 4 && dir is not null; i++, dir = dir.Parent)
        {
            try
            {
                if (dir.EnumerateDirectories().Any(d => !d.Name.StartsWith('_') && d.EnumerateFiles("VID_*.insv").Any()))
                    return dir.FullName;
            }
            catch { /* no access: go on up */ }
        }
        return null;
    }
}
