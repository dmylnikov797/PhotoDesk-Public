namespace PhotoDesk.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        Services.CrashLog.Start();
        Core.Lang.Set(Preferences.Get(Services.Phone.LanguageKey, Core.Lang.English));
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureMauiHandlers(handlers =>
            {
                handlers.AddHandler(typeof(Shell), typeof(AppShellRenderer));
                handlers.AddHandler<PhotoGrid, PhotoGridHandler>();
                handlers.AddHandler<MapView, MapViewHandler>();
                handlers.AddHandler<PhotoPager, PhotoPagerHandler>();
                handlers.AddHandler<VideoPlayer, VideoPlayerHandler>();
            })
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });
        return builder.Build();
    }
}
