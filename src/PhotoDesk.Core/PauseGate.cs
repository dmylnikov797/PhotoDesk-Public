namespace PhotoDesk.Core;

/// <summary>Pause/resume for long-running work: workers await <see cref="WaitAsync"/> between files and chunks.</summary>
public sealed class PauseGate
{
    private volatile TaskCompletionSource _gate = CompletedSource();

    public bool IsPaused { get; private set; }

    public void Pause()
    {
        if (IsPaused) return;
        IsPaused = true;
        _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Resume()
    {
        if (!IsPaused) return;
        IsPaused = false;
        _gate.TrySetResult();
    }

    public Task WaitAsync(CancellationToken ct) => _gate.Task.WaitAsync(ct);

    private static TaskCompletionSource CompletedSource()
    {
        var tcs = new TaskCompletionSource();
        tcs.SetResult();
        return tcs;
    }
}
