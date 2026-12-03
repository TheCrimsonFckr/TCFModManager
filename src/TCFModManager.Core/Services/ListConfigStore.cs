using System.Text.Json;
using System.Text.Json.Serialization;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public sealed class ListConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly JsonFile<ListConfigData> _file;

    public ListConfigStore(string? filePath = null, string? originalsRoot = null)
    {
        _file = new JsonFile<ListConfigData>(
            filePath ?? Path.Combine(AppPaths.DataDirectory, "listConfigs.json"), Options, keepBackups: true);
        OriginalsRoot = originalsRoot ?? Path.Combine(AppPaths.DataDirectory, "listConfigs");
    }

    public string FilePath => _file.FilePath;

    public string OriginalsRoot { get; }

    public ListConfigData Load() => _file.Read() ?? new ListConfigData();

    public void Save(ListConfigData data) => _file.Write(data);

    public ListConfigListState? Find(Guid listId) => Load().Lists.FirstOrDefault(l => l.ListId == listId);

    public ListConfigListState For(ListConfigData data, Guid listId)
    {
        var state = data.Lists.FirstOrDefault(l => l.ListId == listId);
        if (state is not null) return state;

        state = new ListConfigListState { ListId = listId };
        data.Lists.Add(state);
        return state;
    }

    public void Update(Guid listId, Action<ListConfigListState> change)
    {
        var data = Load();
        change(For(data, listId));
        Save(data);
    }

    public string OriginalsDirectory(Guid listId) => Path.Combine(OriginalsRoot, listId.ToString("N"), "originals");
}
