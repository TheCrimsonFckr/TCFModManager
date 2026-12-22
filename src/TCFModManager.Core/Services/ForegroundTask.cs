namespace TCFModManager.Core.Services;

// Runs work off the calling thread, on one the process waits for when the app closes.
public static class ForegroundTask
{
    public static Task<T> Run<T>(Func<T> work, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);

        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        new Thread(() =>
        {
            try
            {
                done.SetResult(work());
            }
            catch (OperationCanceledException ex)
            {
                done.SetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        })
        {
            IsBackground = false,
            Name = nameof(ForegroundTask),
        }.Start();

        return done.Task;
    }
}
