using System.Text.Json;

namespace TCFModManager.Core.Services;

public sealed class JsonFile<T>(string path, JsonSerializerOptions? options = null, bool keepBackups = false, bool preserveDamaged = true)
    where T : class
{
    public string FilePath => path;

    public T? Read()
    {
        if (!File.Exists(path)) return null;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return JsonSerializer.Deserialize<T>(stream, options);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or System.Text.DecoderFallbackException)
        {
            AppLog.Debug("Json", $"{Path.GetFileName(path)}: reading it as text instead ({ex.Message})");
        }

        var json = File.ReadAllText(path);

        try
        {
            return JsonSerializer.Deserialize<T>(json, options);
        }
        catch (JsonException)
        {
            if (preserveDamaged) SafeFile.PreserveDamaged(path);
            return null;
        }
    }

    public void Write(T value) =>
        SafeFile.Write(path, stream => JsonSerializer.Serialize(stream, value, options), keepBackups);
}

public static class JsonFileOptions
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
