namespace TCFModManager.Core.Services;

public enum InstallWork
{
    Install,
    Remove,
    Undo,
    GoBack,
    Disable,
    Enable,
    SortOutDuplicate,
    ApplyList,
}

public sealed record InstallGateHolder(InstallWork Work, string? Name);

//
// One change to an SPT install at a time: every install, removal, undo, go-back, disable/enable and
// list apply runs inside RunAsync or Run. Work already inside the gate passes straight through.
// Run blocks its thread, so the UI thread only ever waits through RunAsync.
//
public static class InstallGate
{
    private static readonly SemaphoreSlim Slot = new(1, 1);

    private static readonly AsyncLocal<Pass?> Current = new();

    private static volatile InstallGateHolder? _holder;

    private sealed class Pass
    {
        public volatile bool Done;
    }

    public static InstallGateHolder? Holder => _holder;

    public static bool IsHeldHere => Current.Value is { Done: false };

    public static Task<T> RunAsync<T>(
        InstallWork work, string? name, Func<Task<T>> body, Action<InstallGateHolder>? waiting = null, CancellationToken ct = default)
    {
        if (IsHeldHere) return body();

        return Slot.Wait(0) ? Inside(work, name, body) : WaitThenRunAsync(work, name, body, waiting, ct);
    }

    public static Task RunAsync(
        InstallWork work, string? name, Func<Task> body, Action<InstallGateHolder>? waiting = null, CancellationToken ct = default) =>
        RunAsync(work, name, async () =>
        {
            await body().ConfigureAwait(false);
            return true;
        }, waiting, ct);

    public static T Run<T>(InstallWork work, string? name, Func<T> body)
    {
        if (IsHeldHere) return body();

        if (!Slot.Wait(0))
        {
            LogWait(work, name);
            Slot.Wait();
        }

        var pass = Enter(work, name);
        try
        {
            return body();
        }
        finally
        {
            Leave(pass);
        }
    }

    public static void Run(InstallWork work, string? name, Action body) =>
        Run(work, name, () =>
        {
            body();
            return true;
        });

    private static async Task<T> WaitThenRunAsync<T>(
        InstallWork work, string? name, Func<Task<T>> body, Action<InstallGateHolder>? waiting, CancellationToken ct)
    {
        if (waiting is not null && _holder is { } holder) waiting(holder);
        LogWait(work, name);

        await Slot.WaitAsync(ct);

        return await Inside(work, name, body).ConfigureAwait(false);
    }

    private static async Task<T> Inside<T>(InstallWork work, string? name, Func<Task<T>> body)
    {
        var pass = Enter(work, name);
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            Leave(pass);
        }
    }

    private static void LogWait(InstallWork work, string? name) =>
        AppLog.Info("Install", $"{work} {name}: waiting for {_holder?.Work} {_holder?.Name} to finish");

    private static Pass Enter(InstallWork work, string? name)
    {
        var pass = new Pass();
        Current.Value = pass;
        _holder = new InstallGateHolder(work, name);
        return pass;
    }

    private static void Leave(Pass pass)
    {
        pass.Done = true;
        Current.Value = null;
        _holder = null;
        Slot.Release();
    }
}
