namespace TCFModManager.Core.Services;

public interface IConfigSettingsFile
{
    IReadOnlyList<BepInExConfigSection> Sections { get; }

    IReadOnlyList<BepInExConfigSetting> Settings { get; }

    int ChangedFromDefaultCount { get; }

    string ToText();

    void ResetAllToDefault();
}
