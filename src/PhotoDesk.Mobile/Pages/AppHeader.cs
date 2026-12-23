using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>
/// The header of a tab: its title, a cloud that tells how the library stands with the server (in step, syncing,
/// changes waiting, no connection — a tap says it in words and offers what can be done), and the account's round badge,
/// which opens the settings.
/// </summary>
public sealed class AppHeader : Grid
{
    private enum State { Done, Busy, Off }

    private readonly ContentPage _page;
    private readonly ImageButton _cloud = Ui.Icon("ic_cloud_done_l.png", 44);
    private readonly ContentView _avatar = new() { VerticalOptions = LayoutOptions.Center, Margin = new Thickness(Space.XS, 0, Space.S, 0) };
    private string _avatarName = "";

    private AppHeader(ContentPage page, string title)
    {
        _page = page;
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Add(new Label
        {
            Text = title, FontSize = 22, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
        }.Paint(Label.TextColorProperty, Theme.OnSurface));
        this.Add(_cloud, 1);
        this.Add(_avatar, 2);
        _cloud.Clicked += (_, _) => Explain();
        _avatar.OnTap(() => _page.Navigation.PushAsync(new SettingsPage()));
        page.Appearing += (_, _) => Update();
        this.WhileLoaded(h => Phone.StatusChanged += h, h => Phone.StatusChanged -= h, Update);
        this.WhileLoaded(h => Phone.Edited += h, h => Phone.Edited -= h, Update);
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, Update);
        Update();
    }

    /// <summary>Puts the header on a tab's page (in Shell's top bar).</summary>
    public static void Attach(ContentPage page, string title)
    {
        page.Title = title;
        Shell.SetTitleView(page, new AppHeader(page, title));
    }

    private static int Pending
    {
        get
        {
            try
            {
                return Phone.Db?.GetPending().Count ?? 0;
            }
            catch (Exception)
            {
                return 0; // the library is being opened or replaced
            }
        }
    }

    private static State Now =>
        Phone.IsDemo ? State.Done
        : Phone.IsSyncing || PhoneBackup.IsRunning ? State.Busy
        : Phone.IsOffline || Phone.LastSyncError is not null ? State.Off
        : Pending > 0 ? State.Busy
        : State.Done;

    private void Update()
    {
        var icon = Now switch
        {
            State.Busy => "cloud_sync",
            State.Off => "cloud_off",
            _ => "cloud_done",
        };
        _cloud.Themed(ImageButton.SourceProperty, icon);
        var name = Phone.IsDemo ? Core.Demo.DemoMode.User.Name : Phone.Connection.User?.Name is { Length: > 0 } n ? n : Phone.Settings.Email;
        if (name != _avatarName)
        {
            _avatarName = name;
            _avatar.Content = Ui.Avatar(name);
        }
    }

    /// <summary>The cloud in words, with the thing that can be done about it.</summary>
    private void Explain()
    {
        var pending = Pending;
        var waiting = pending > 0 ? " " + F("Изменений ждут отправки: {0}.", pending) : "";
        if (Phone.IsDemo)
            Snack.Show(T("Демо-режим: выдуманная библиотека, без сервера."));
        else if (Phone.IsSyncing)
            Snack.Show(T("Идёт синхронизация с сервером…"));
        else if (PhoneBackup.IsRunning)
            Snack.Show(T("Загружаем снимки с телефона в Immich…"));
        else if (Phone.IsOffline)
            Snack.Show(T("Нет связи с сервером — показана библиотека, сохранённая на телефоне.") + waiting, T("Подключиться"), SyncAsync);
        else if (Phone.LastSyncError is { } error)
            Snack.Show(error + waiting, T("Повторить"), SyncAsync);
        else if (pending > 0)
            Snack.Show(waiting.Trim(), T("Отправить"), SyncAsync);
        else
            Snack.Show(T("Библиотека совпадает с сервером."), T("Обновить"), SyncAsync);
    }

    private static async Task SyncAsync()
    {
        var error = await Phone.SyncAsync();
        Snack.Show(error ?? T("Библиотека обновлена."));
    }
}
