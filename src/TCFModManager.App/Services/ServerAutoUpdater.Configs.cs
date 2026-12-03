using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

public sealed partial class ServerAutoUpdater
{
    private static readonly ConfigBaselineStore ConfigBaselines = new();

    private readonly Dictionary<string, string> _configKeys = new(StringComparer.OrdinalIgnoreCase);

    public string? ConfigsLine => LastRun is { CarriesConfigs: true } run
        ? string.Join(
            Environment.NewLine,
            new[]
            {
                run.TakingConfigs ? Strings.KeepUp_ConfigsTaking : Strings.KeepUp_ConfigsNotTaking,
                run.ConfigsHeld > 0 ? LocalizationService.Text(Strings.ModLists_HeldConfigsFormat, run.ConfigsHeld) : null,
            }.OfType<string>())
        : null;

    [RelayCommand]
    private void ReviewConfigs()
    {
        if (AppServices.ServerMap.List is { } list) AppNavigation.ReviewList(list.Id);
    }

    private async Task<ServerAutoUpdateRun> ApplyConfigsAsync(ModList list, ServerAutoUpdateRun run)
    {
        if (!list.HasConfigs) return run;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return run;

        var data = AppServices.ListConfigs.Load();
        var state = AppServices.ListConfigs.For(data, list.Id);
        run = run with { CarriesConfigs = true, TakingConfigs = state.Taking };

        if (!state.Taking) return run;

        if (ModInstallService.RunningBlockers(installPath).Count > 0)
        {
            var waiting = await Task.Run(() => PlanConfigs(installPath, list, state));
            if (waiting.Writes.Any()) AppLog.Info("ListConfigs", $"keep up: \"{list.Name}\" configs wait for the game and server to close");
            return run with { ConfigsWaitForSpt = waiting.Writes.Any(), ConfigsHeld = waiting.HeldCount };
        }

        var (plan, result) = await Task.Run(() =>
        {
            var planned = PlanConfigs(installPath, list, state);
            return (planned, ListConfigApplier.Apply(
                installPath, planned, state, AppServices.ListConfigs.OriginalsDirectory(list.Id), DateTimeOffset.Now));
        });

        AppServices.ListConfigs.Save(data);

        AppLog.Info("ListConfigs", $"keep up: \"{list.Name}\" wrote {result.Written.Count} config file(s), {result.Failed.Count} failed, {plan.HeldCount} held");
        foreach (var (action, failure) in result.Failed) AppLog.Warn("ListConfigs", $"keep up: {action.FullPath}: {failure}");

        var names = list.Entries.ToDictionary(ListConfigListState.ModKeyFor, e => e.Name, StringComparer.OrdinalIgnoreCase);
        string NameOf(string modKey) => names.TryGetValue(modKey, out var name) ? name : modKey;

        var asks = new List<KeepUpAsk>();
        foreach (var kept in plan.Actions.Where(a => a.KeptUsers.Count > 0).GroupBy(a => a.ModKey, StringComparer.OrdinalIgnoreCase))
        {
            var name = NameOf(kept.Key);
            _configKeys[name] = kept.Key;

            var ask = new KeepUpAsk(
                KeepUpAskKind.ConfigKept,
                name,
                LocalizationService.Text(Strings.KeepUp_ConfigKeptFormat, name, kept.Sum(a => a.KeptUsers.Count)),
                Strings.ModLists_UseListsValues,
                Strings.KeepUp_ConfigKeepMine);

            if (_answers.TryGetValue(ask.Key, out var answer) && !answer) continue;
            asks.Add(ask);
        }

        return run with
        {
            ConfigsUpdated = [.. result.Written.Select(w => NameOf(w.ModKey)).Distinct(StringComparer.OrdinalIgnoreCase)],
            ConfigsHeld = plan.HeldCount,
            Asks = [.. run.Asks, .. asks],
        };
    }

    private async Task UseListsValuesAsync(ModList list, string modKey)
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return;

        var data = AppServices.ListConfigs.Load();
        var state = AppServices.ListConfigs.For(data, list.Id);
        var plan = await Task.Run(() => PlanConfigs(installPath, list, state));

        ListConfigApplier.UseListsValues(plan, state, modKey);
        AppServices.ListConfigs.Save(data);
    }

    private static ListConfigPlan PlanConfigs(string installPath, ModList list, ListConfigListState state) =>
        ListConfigApplier.Plan(installPath, list, state, ModListService.MachineScope, InstalledScan.Run(installPath), ConfigBaselines);
}
