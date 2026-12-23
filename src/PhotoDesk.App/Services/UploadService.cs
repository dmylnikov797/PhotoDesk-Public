using PhotoDesk.Core;
using Microsoft.UI.Dispatching;
using PhotoDesk.Core.Settings;
using PhotoDesk.Core.Upload;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

/// <summary>
/// Runs the upload queue while PhotoDesk is open: manual uploads are checked first and then confirmed.
/// Only user-selected files and folders are queued.
/// </summary>
public sealed class UploadService
{
    public const int SpeedHistorySeconds = 180;

    private readonly List<double> _speed = [];
    private DispatcherQueueTimer? _timer;
    private CancellationTokenSource? _cts;
    private long _lastBytes;
    private bool _rerun;

    private UploadStore? _store;
    private string? _owner;
    public UploadStore Store
    {
        get
        {
            var owner = AppServices.Settings.Current.LastUserId;
            if (_store is null || _owner != owner)
            {
                _owner = owner;
                var file = Core.Demo.DemoMode.IsOn ? "upload.db" : $"upload-{owner}.db";
                _store = new UploadStore(Path.Combine(SettingsStore.DataDir, file));
            }
            return _store;
        }
    }
    public UploadProgress Progress { get; private set; } = new();
    public PauseGate Pause { get; private set; } = new();
    public bool IsRunning { get; private set; }
    public IReadOnlyList<double> SpeedHistory => _speed;

    /// <summary>Once a second while running, and on start/finish.</summary>
    public event Action? Updated;

    public void Start(DispatcherQueue ui)
    {
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        if (Core.Demo.DemoMode.IsOn)
            return; // the demo queue starts only when asked (--demo-page=upload or a drop)
        _ = RunAsync(); // continue a queue left over from the last session
    }

    private void Tick()
    {
        if (IsRunning)
        {
            var bytes = Progress.BytesSent;
            _speed.Add(Math.Max(0, (bytes - _lastBytes) / 1024d / 1024d));
            _lastBytes = bytes;
            if (_speed.Count > SpeedHistorySeconds)
                _speed.RemoveAt(0);
            Updated?.Invoke();
            return;
        }

    }

    // ---- Adding work ----

    /// <summary>Files/folders chosen or dropped by the user: they are checked first and wait for confirmation.</summary>
    public async Task<int> AddManualAsync(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        var added = await Task.Run(() => Store.Enqueue(UploadEngine.ExpandPaths(list)));
        await RunAsync();
        return added;
    }

    public async Task ConfirmAsync(string? albumId)
    {
        await Task.Run(() => Store.Confirm(albumId));
        await RunAsync();
    }

    public async Task CancelWaitingAsync()
    {
        await Task.Run(Store.CancelUnconfirmed);
        Progress = new UploadProgress();
        Updated?.Invoke();
    }

    public async Task RetryFailedAsync()
    {
        await Task.Run(Store.RetryFailed);
        await RunAsync();
    }

    // ---- Running ----

    public void PauseJob() { Pause.Pause(); Updated?.Invoke(); }
    public void ResumeJob() { Pause.Resume(); Updated?.Invoke(); }
    public void Stop() { Pause.Resume(); _cts?.Cancel(); }

    public double AverageSpeed(int seconds)
    {
        var tail = _speed.TakeLast(seconds).ToList();
        return tail.Count == 0 ? 0 : tail.Average();
    }

    public TimeSpan? Remaining
    {
        get
        {
            var speed = AverageSpeed(30);
            var left = Progress.BytesToSend - Progress.BytesSent;
            return speed > 0.05 && left > 0 ? TimeSpan.FromSeconds(left / 1024d / 1024d / speed) : null;
        }
    }

    /// <summary>Demo mode: simulated upload of the queue, nothing leaves the computer.</summary>
    private async Task RunDemoAsync()
    {
        IsRunning = true;
        Progress = new UploadProgress();
        Pause = new PauseGate();
        _cts = new CancellationTokenSource();
        _speed.Clear();
        _lastBytes = 0;
        Updated?.Invoke();
        var progress = Progress;
        var pause = Pause;
        var ct = _cts.Token;
        try
        {
            await Task.Run(() => Core.Demo.DemoMode.SimulateUploadAsync(Store, progress, pause, ct));
        }
        catch (OperationCanceledException)
        {
            progress.Phase = UploadPhase.Stopped;
            progress.Message = T("Остановлено.");
        }
        IsRunning = false;
        _cts = null;
        Updated?.Invoke();
    }

    /// <summary>Works through the queue; if more work arrives meanwhile, runs again right after.</summary>
    /// <summary>
    /// Immich reads the date and size from the file a few seconds after the upload; one more sync then puts the photo
    /// at its real date in the timeline instead of waiting for the next round.
    /// </summary>
    private static async Task SyncAfterMetadataAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(20));
        await AppServices.Library.SyncNowAsync();
    }

    public async Task RunAsync()
    {
        if (IsRunning)
        {
            _rerun = true;
            return;
        }
        if (Core.Demo.DemoMode.IsOn)
        {
            await RunDemoAsync();
            return;
        }
        if (AppServices.Connection.Client is not { } client)
            return;

        IsRunning = true;
        do
        {
            _rerun = false;
            Progress = new UploadProgress();
            Pause = new PauseGate();
            _cts = new CancellationTokenSource();
            _speed.Clear();
            _lastBytes = 0;
            Updated?.Invoke();
            var engine = new UploadEngine(client, Store);
            var progress = Progress;
            var pause = Pause;
            var ct = _cts.Token;
            await Task.Run(() => engine.RunAsync(progress, pause, ct));
            if (progress.Snapshot().Uploaded > 0)
            {
                _ = AppServices.Library.SyncNowAsync(); // bring the new photos into the library
                _ = SyncAfterMetadataAsync();
            }
        }
        while (_rerun && !(_cts?.IsCancellationRequested ?? false));
        IsRunning = false;
        _cts = null;
        Updated?.Invoke();
    }
}
