using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Controls;
using PhotoDesk.Core;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>
/// Photos on OpenStreetMap in WebView2.
/// the panel on the right lists the photos inside the visible area.
/// </summary>
public sealed partial class MapPage : Page
{
    private bool _mapOpened;
    private int _openVersion;
    private bool _mapReady;
    private int _areaVersion;
    private List<string> _areaIds = [];

    public MapPage()
    {
        InitializeComponent();
        AppServices.Library.LibraryChanged += () => { if (_mapReady) _ = SendPointsAsync(); };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (!AppServices.Library.HasData)
        {
            ShowMessage(T("Карта станет доступна после первой синхронизации библиотеки."));
            return;
        }
        if (_mapOpened)
            return;
        var version = ++_openVersion;
        _mapReady = false;
        MapBusy.IsActive = true;
        MapMessage.Visibility = Visibility.Collapsed;

        if (await MapHost.InitAsync(MapView, OnMapMessage) is { } error)
        {
            ShowMessage(error);
            return;
        }
        _mapOpened = true;

        // The map scripts and tiles come from the internet; without it the page never reports "ready".
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (!_mapReady && version == _openVersion)
            ShowMessage(MapHost.NotLoadedText);
    }

    private async void OnMapMessage(JsonElement root)
    {
        switch (root.GetProperty("type").GetString())
        {
            case "ready":
                _mapReady = true;
                MapBusy.IsActive = false;
                MapMessage.Visibility = Visibility.Collapsed;
                await SendPointsAsync();
                break;
            case "error":
                ShowMessage(MapHost.ErrorText(root));
                break;
            case "area":
                var ids = root.GetProperty("ids").EnumerateArray().Select(e => e.GetString()!).ToList();
                await ShowAreaAsync(ids);
                break;
            case "open":
                var id = root.GetProperty("id").GetString();
                var index = _areaIds.IndexOf(id!);
                Frame.Navigate(typeof(ViewerPage), index >= 0 ? new ViewerArgs(_areaIds, index) : new ViewerArgs([id!], 0));
                break;
        }
    }

    private async Task SendPointsAsync()
    {
        var count = await MapHost.SendPointsAsync(MapView);
        AreaText.Text = count == 0
            ? T("Ни у одного фото нет координат.")
            : F("На карте {0} с координатами. Двигайте и приближайте карту — справа фото из видимой области.", Ru.Photos(count));
    }

    private async Task ShowAreaAsync(List<string> ids)
    {
        var version = ++_areaVersion;
        var assets = (await AppServices.Library.GetAssetsAsync(ids))
            .OrderByDescending(a => a.LocalDateTime, StringComparer.Ordinal)
            .ToList();
        if (version != _areaVersion)
            return;
        _areaIds = assets.Select(a => a.Id).ToList();
        AreaPhotos.ShowAssets(assets);
    }

    private void AreaPhotos_StateChanged(object? sender, TimelineState state)
    {
        if (_mapReady)
            AreaText.Text = F("В видимой области: {0}", Ru.Photos(state.Total));
    }

    private void AreaPhotos_PhotoInvoked(object? sender, ViewerArgs args) => Frame.Navigate(typeof(ViewerPage), args);

    private void ShowMessage(string text)
    {
        MapBusy.IsActive = false;
        MapMessageText.Text = text;
        MapMessage.Visibility = Visibility.Visible;
    }
}
