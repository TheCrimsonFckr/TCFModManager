using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed class ConfigOpenFile
{
    private IConfigSettingsFile? _parsed;

    private string? _parsedText;

    public ConfigOpenFile(ConfigEntryViewModel entry, ModConfigDocument loaded, JsonConfigContext? jsonContext = null)
    {
        Entry = entry;
        Loaded = loaded;
        Text = loaded.Text;
        JsonContext = jsonContext;
    }

    public ConfigEntryViewModel Entry { get; internal set; }

    public ModConfigDocument Loaded { get; private set; }

    public string Text { get; set; }

    public JsonConfigContext? JsonContext { get; }

    public bool IsDirty => !string.Equals(Text, Loaded.Text, StringComparison.Ordinal);

    public bool IsCfg => Entry.Entry.Format == ModConfigFormat.BepInExCfg;

    public JsonConfigUnreadable? FormUnavailable { get; private set; }

    public IConfigSettingsFile? Parsed
    {
        get
        {
            if (_parsedText is not null && string.Equals(_parsedText, Text, StringComparison.Ordinal)) return _parsed;

            FormUnavailable = null;

            if (IsCfg)
            {
                _parsed = BepInExConfigFile.Parse(Text);
            }
            else
            {
                _parsed = JsonConfigFile.Read(Text, JsonContext, out var reason);
                FormUnavailable = reason;
            }

            _parsedText = Text;
            return _parsed;
        }
    }

    public bool WriteRefused => _parsed is JsonConfigFile { WriteRefused: true };

    public int ChangedCount => Parsed?.ChangedFromDefaultCount ?? 0;

    public int SettingCount => Parsed?.Settings.Count ?? 0;

    public bool HasSetting(string term) =>
        Parsed?.Settings.Any(s => s.Key.Contains(term, StringComparison.OrdinalIgnoreCase)) == true;

    public void Commit()
    {
        if (_parsed is null || !string.Equals(_parsedText, Text, StringComparison.Ordinal)) return;

        Text = _parsed.ToText();
        _parsedText = Text;
    }

    public void Reread(ModConfigDocument loaded)
    {
        Loaded = loaded;
        Text = loaded.Text;
    }

    public void Saved(ModConfigDocument saved) => Loaded = saved;

    public void Revert() => Text = Loaded.Text;
}
