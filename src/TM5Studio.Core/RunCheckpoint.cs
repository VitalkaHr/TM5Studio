namespace Studio;

public sealed class RunCheckpoint(string folder)
{
    internal const string Marker = "telemetry.lock";
    internal const string Pending = "telemetry.pending.json";
    const int PeriodSeconds = 30;
    FileStream? lease;
    Task writer = Task.CompletedTask;
    double next;
    public Task PendingWrite => writer;
    public string? Error { get; private set; }

    // Only the UI thread touches the capture. Workers receive immutable snapshots.
    public void Tick(RunCapture capture, double elapsed)
    {
        if (!writer.IsCompleted || elapsed < next) return;
        next = elapsed + PeriodSeconds;
        var snapshot = capture.Finish(elapsed, Result.Running);
        writer = Task.Run(() =>
        {
            try
            {
                // The elevated host creates its own directory after checking it is absent.
                if (!Directory.Exists(folder)) { next = 0; return; }
                lease ??= File.Open(Path.Combine(folder, Marker), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                RunHistory.Write(Path.Combine(folder, Pending), snapshot);
                Error = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error = ex.Message;
            }
        });
    }

    public async Task CompleteAsync(RunRecord? final)
    {
        await writer.ConfigureAwait(false);
        await Task.Run(() =>
        {
            try
            {
                if (final != null) RunHistory.Save(folder, final);
                if (lease != null) File.Delete(Path.Combine(folder, Pending));
            }
            finally
            {
                lease?.Dispose();
            }
            if (lease != null) File.Delete(Path.Combine(folder, Marker));
        }).ConfigureAwait(false);
    }
}
