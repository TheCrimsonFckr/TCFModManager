using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// 
// Loads/saves AppSettings as JSON under &lt;app folder&gt;\Data\settings.json (see AppPaths).
// 
public sealed class SettingsService(string? filePath = null)
{
    private readonly JsonFile<AppSettings> _file =
        new(filePath ?? Path.Combine(AppPaths.DataDirectory, "settings.json"), JsonFileOptions.Indented, keepBackups: true, skipUnknown: true);

    public AppSettings Load() => _file.Read() ?? new AppSettings();

    /// <summary>The settings as last loaded while settings.json is unchanged, for reading only - never change
    /// what this returns; Load is for load-change-save.</summary>
    public AppSettings Snapshot() => JsonFileCache.Shared(_file.FilePath, Load);

    public void Save(AppSettings settings) => _file.Write(settings);
}
