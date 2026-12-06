using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;

namespace TCFModManager.App.ViewModels;

public enum StartupStep
{
    GettingReady,
    SptVersions,
    ModCatalog,
    Addons,
    InstalledMods,
    ModLists,
    ServerMap,
    KeepUp,
    AppUpdate,
}

public enum StartupStepState
{
    Waiting,
    Working,
    Done,
    Skipped,
    Failed,
}

public sealed partial class StartupStepViewModel(StartupStep step, bool runsInBackground) : LocalizedViewModel
{
    private Func<string?>? _fact;

    public StartupStep Step { get; } = step;

    public bool RunsInBackground { get; } = runsInBackground;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(IsDone))]
    [NotifyPropertyChangedFor(nameof(IsSkipped))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(StateName))]
    [NotifyPropertyChangedFor(nameof(ShowsBackgroundTag))]
    private StartupStepState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProgress))]
    private int _progressTotal;

    [ObservableProperty]
    private int _progressDone;

    public string Name => Step switch
    {
        StartupStep.GettingReady => Strings.Startup_Step_GettingReady,
        StartupStep.SptVersions => Strings.Startup_Step_SptVersions,
        StartupStep.ModCatalog => Strings.Startup_Step_ModCatalog,
        StartupStep.Addons => Strings.Startup_Step_Addons,
        StartupStep.InstalledMods => Strings.Startup_Step_InstalledMods,
        StartupStep.ModLists => Strings.Startup_Step_ModLists,
        StartupStep.ServerMap => Strings.Startup_Step_ServerMap,
        StartupStep.KeepUp => Strings.Startup_Step_KeepUp,
        _ => Strings.Startup_Step_AppUpdate,
    };

    public string StateName => State switch
    {
        StartupStepState.Working => Strings.Startup_State_Working,
        StartupStepState.Done => Strings.Startup_State_Done,
        StartupStepState.Skipped => Strings.Startup_State_Skipped,
        StartupStepState.Failed => Strings.Startup_State_Failed,
        _ => Strings.Startup_State_Waiting,
    };

    public string? Fact => _fact?.Invoke();

    public bool HasFact => !string.IsNullOrEmpty(Fact);

    public bool HasProgress => ProgressTotal > 0 && State == StartupStepState.Working;

    public bool IsWaiting => State == StartupStepState.Waiting;

    public bool IsWorking => State == StartupStepState.Working;

    public bool IsDone => State == StartupStepState.Done;

    public bool IsSkipped => State == StartupStepState.Skipped;

    public bool IsFailed => State == StartupStepState.Failed;

    public bool ShowsBackgroundTag => RunsInBackground && State is StartupStepState.Waiting or StartupStepState.Working;

    public void Set(StartupStepState state, Func<string?>? fact = null)
    {
        _fact = fact;
        State = state;
        if (state != StartupStepState.Working) ProgressTotal = 0;
        OnPropertyChanged(nameof(Fact));
        OnPropertyChanged(nameof(HasFact));
        OnPropertyChanged(nameof(HasProgress));
    }

    public void ShowProgress(int done, int total, Func<string?> fact)
    {
        _fact = fact;
        ProgressDone = done;
        ProgressTotal = total;
        OnPropertyChanged(nameof(Fact));
        OnPropertyChanged(nameof(HasFact));
    }
}
