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
// OPEN-103 S11 (R6): as the app closes, CloseAsync lets the change under way finish and no other start.
//
public static class InstallGate
{
    private static readonly SemaphoreSlim Slot = new(1, 1);

    private static readonly AsyncLocal<Pass?> Current = new();

    private static readonly Lock State = new();

    private static volatile InstallGateHolder? _holder;

    // Set from CloseAsync until Open, which completes it.
    private static TaskCompletionSource? _closing;

    // Completed when the change under way has finished.
    private static TaskCompletionSource? _finished;

    private sealed class Pass
    {
        public volatile bool Done;
    }

    public static InstallGateHolder? Holder => _holder;

    public static bool IsClosing
    {
        get
        {
            lock (State) return _closing is not null;
        }
    }

    // Lets no other change start until Open. The task is done once the one under way, if any, has finished.
    public static Task CloseAsync()
    {
        lock (State)
        {
            _closing ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_holder is null) return Task.CompletedTask;

            _finished ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _finished.Task;
        }
    }

    // The app is staying open after all: changes held back by CloseAsync go on.
    public static void Open()
    {
        TaskCompletionSource? closing;
        lock (State)
        {
            closing = _closing;
            _closing = null;
            _finished = null;
        }

        closing?.TrySetResult();
    }

    public static bool IsHeldHere => Current.Value is { Done: false };

    public static Task<T> RunAsync<T>(
        InstallWork work, string? name, Func<Task<T>> body, Action<InstallGateHolder>? waiting = null, CancellationToken ct = default)
    {
        if (IsHeldHere) return body();

        return TryEnterNow(work, name) ? Inside(body) : WaitThenRunAsync(work, name, body, waiting, ct);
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

        if (!TryEnterNow(work, name))
        {
            LogWait(work, name);
            Slot.Wait();

            while (!Claim(work, name, out var reopened))
            {
                Slot.Release();
                if (!Thread.CurrentThread.IsBackground) throw new OperationCanceledException("The app is closing.");
                reopened.Wait();
                Slot.Wait();
            }
        }

        var pass = Enter();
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

        while (!Claim(work, name, out var reopened))
        {
            Slot.Release();
            await reopened.WaitAsync(ct);
            await Slot.WaitAsync(ct);
        }

        return await Inside(body).ConfigureAwait(false);
    }

    private static bool TryEnterNow(InstallWork work, string? name)
    {
        if (!Slot.Wait(0)) return false;
        if (Claim(work, name, out _)) return true;

        Slot.Release();
        return false;
    }

    // Takes the gate for whoever holds the slot, unless the app is closing.
    private static bool Claim(InstallWork work, string? name, out Task reopened)
    {
        lock (State)
        {
            reopened = _closing?.Task ?? Task.CompletedTask;
            if (_closing is not null) return false;

            _holder = new InstallGateHolder(work, name);
            return true;
        }
    }

    private static async Task<T> Inside<T>(Func<Task<T>> body)
    {
        var pass = Enter();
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
        AppLog.Info("Install", _holder is { } holder
            ? $"{work} {name}: waiting for {holder.Work} {holder.Name} to finish"
            : $"{work} {name}: not started, the app is closing");

    private static Pass Enter()
    {
        var pass = new Pass();
        Current.Value = pass;
        return pass;
    }

    private static void Leave(Pass pass)
    {
        pass.Done = true;
        Current.Value = null;

        TaskCompletionSource? finished;
        lock (State)
        {
            _holder = null;
            finished = _finished;
        }

        Slot.Release();
        finished?.TrySetResult();
    }
}
