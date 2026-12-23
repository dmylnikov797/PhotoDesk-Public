using Android.Media;
using Android.Widget;
using Microsoft.Maui.Handlers;
using Color = Android.Graphics.Color;

namespace PhotoDesk.Mobile;

/// <summary>
/// A video from Immich, played by Android's own player with play/pause and a position bar. The stream uses a local session proxy; nothing is saved on the phone.
/// </summary>
public sealed class VideoPlayer : Microsoft.Maui.Controls.View
{
    public string Url { get; init; } = "";
    public IDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>The video could not be played (no connection, a format the phone can't decode).</summary>
    public event Action? Failed;
    /// <summary>The first frame is ready.</summary>
    public event Action? Started;

    internal void OnFailed() => Failed?.Invoke();
    internal void OnStarted() => Started?.Invoke();

    public void Stop() => (Handler as VideoPlayerHandler)?.Stop();
}

public sealed class VideoPlayerHandler() : ViewHandler<VideoPlayer, FrameLayout>(PropertyMapper)
{
    private static readonly IPropertyMapper<VideoPlayer, VideoPlayerHandler> PropertyMapper = new PropertyMapper<VideoPlayer, VideoPlayerHandler>(ViewMapper);
    private VideoView? _video;

    protected override FrameLayout CreatePlatformView()
    {
        var frame = new FrameLayout(Context);
        frame.SetBackgroundColor(Color.Black);
        _video = new VideoView(Context);
        frame.AddView(_video, new FrameLayout.LayoutParams(FrameLayout.LayoutParams.MatchParent, FrameLayout.LayoutParams.WrapContent, Android.Views.GravityFlags.Center));
        var controls = new MediaController(Context);
        controls.SetAnchorView(_video);
        _video.SetMediaController(controls);
        _video.Prepared += (_, _) =>
        {
            _video.Start();
            controls.Show(3000);
            VirtualView?.OnStarted();
        };
        _video.Error += (_, e) =>
        {
            e.Handled = true;
            VirtualView?.OnFailed();
        };
        frame.Click += (_, _) => controls.Show(3000);
        return frame;
    }

    protected override void ConnectHandler(FrameLayout platformView)
    {
        base.ConnectHandler(platformView);
        if (VirtualView is { Url.Length: > 0 } view)
            _video?.SetVideoURI(Android.Net.Uri.Parse(view.Url), view.Headers);
    }

    protected override void DisconnectHandler(FrameLayout platformView)
    {
        Stop();
        base.DisconnectHandler(platformView);
    }

    public void Stop() => _video?.StopPlayback();
}
