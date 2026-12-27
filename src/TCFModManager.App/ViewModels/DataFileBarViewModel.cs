using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// OPEN-103 S6: the bar at the top of the window when one of the app's own data files was damaged.
public sealed partial class DataFileBarViewModel : LocalizedViewModel
{
    private readonly List<DamagedFile> _files = [];

    [ObservableProperty]
    private bool _isOpen;

    public string Message => string.Join(Environment.NewLine, _files.Select(DataFileProblems.Describe));

    // Called once the main window has loaded.
    public void Start()
    {
        DamagedFiles.Found += () => Application.Current?.Dispatcher.BeginInvoke(ShowFound);
        ShowFound();
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (!value) _files.Clear();
    }

    private void ShowFound()
    {
        var found = DamagedFiles.Take();
        if (found.Count == 0) return;

        foreach (var file in found)
        {
            _files.RemoveAll(f => string.Equals(f.Path, file.Path, StringComparison.OrdinalIgnoreCase));
            _files.Add(file);
        }

        OnPropertyChanged(nameof(Message));
        IsOpen = true;
    }
}
