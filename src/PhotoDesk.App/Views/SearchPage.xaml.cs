using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Controls;
using PhotoDesk.Core;
using PhotoDesk.Core.Library;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>
/// Search: a "smart" text query (server) plus metadata filter chips (local library, offline too).
/// Before anything is searched it shows people and places to start from.
/// </summary>
public sealed partial class SearchPage : Page
{
    private static readonly string Any = T("Любая");
    private static readonly string AnyModel = T("Любая модель");

    private static readonly CultureInfo RuCulture = PhotoDesk.Core.Lang.Culture;

    private readonly HashSet<string> _selectedPeople = [];
    private List<BirthdayItem> _allPeople = [];
    private bool _exploreLoaded;
    private bool _miniMapOpened;
    private int _miniMapVersion;
    private bool _miniMapReady;
    private List<string> _miniMapArea = [];
    private bool _updatingUi;
    private string? _savedName;
    private int _searchVersion;

    public SearchPage()
    {
        InitializeComponent();
        PeoplePicker.SelectionChanged += PeoplePicker_SelectionChanged;
        AppServices.Library.LibraryChanged += () => _exploreLoaded = false;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        await EnsureExploreAsync();
        if (_exploreLoaded)
            StartMiniMap();   // reopens the map only when the key was changed in Settings
        if (e.NavigationMode == NavigationMode.Back)
            return;

        var args = e.Parameter as SearchArgs;
        _savedName = args?.SavedName;
        TitleText.Text = _savedName ?? T("Поиск");
        DeleteSavedButton.Visibility = Ui.Visible(_savedName is not null);
        ApplyFilterToUi(args?.Filter ?? new SearchFilter());
        await RunSearchAsync();
    }

    // ---- Explore and pickers ----

    private async Task EnsureExploreAsync()
    {
        if (_exploreLoaded || !AppServices.Library.HasData)
            return;
        _exploreLoaded = true;

        var people = await AppServices.Library.GetPeopleSummaryAsync(2000);
        _allPeople = people.Select(p => new BirthdayItem(p.Id, p.Name, PhotoCountText(p.PhotoCount), false) { BirthDate = p.BirthDate }).ToList();
        var top = _allPeople.Take(48).ToList();
        PeopleRow.ItemsSource = top;
        foreach (var p in top) p.Load();
        FillPeoplePicker("");

        var places = (await AppServices.Library.GetPlacesAsync(24)).Select(p => new PlaceItem(p)).ToList();
        PlacesRow.ItemsSource = places;
        foreach (var p in places) p.Load();
        if (_miniMapReady)
            await MapHost.SendPointsAsync(MiniMap);
        else
            StartMiniMap();

        _updatingUi = true;
        CountryBox.ItemsSource = new[] { Any }.Concat(await AppServices.Library.GetDistinctAsync("country")).ToList();
        CityBox.ItemsSource = new[] { Any }.Concat(await AppServices.Library.GetDistinctAsync("city")).ToList();
        MakeBox.ItemsSource = new[] { Any }.Concat(await AppServices.Library.GetDistinctAsync("make")).ToList();
        ModelBox.ItemsSource = new[] { AnyModel }.Concat(await AppServices.Library.GetDistinctAsync("model")).ToList();
        CountryBox.SelectedIndex = CityBox.SelectedIndex = MakeBox.SelectedIndex = ModelBox.SelectedIndex = 0;
        _updatingUi = false;
    }

    private void FillPeoplePicker(string text)
    {
        _updatingUi = true;
        var list = string.IsNullOrWhiteSpace(text)
            ? _allPeople
            : _allPeople.Where(p => p.Name.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        PeoplePicker.ItemsSource = list;
        PeoplePicker.SelectedItems.Clear();
        foreach (var p in list.Where(p => _selectedPeople.Contains(p.PersonId)))
            PeoplePicker.SelectedItems.Add(p);
        _updatingUi = false;
    }

    private void PeopleFilterBox_TextChanged(object sender, TextChangedEventArgs e) => FillPeoplePicker(PeopleFilterBox.Text);

    private void PeoplePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi)
            return;
        foreach (var p in e.AddedItems.OfType<BirthdayItem>()) _selectedPeople.Add(p.PersonId);
        foreach (var p in e.RemovedItems.OfType<BirthdayItem>()) _selectedPeople.Remove(p.PersonId);
    }

    private void PeoplePicker_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is BirthdayItem { Photo: null } p)
            p.Load();
    }

    private async void CountryBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi)
            return;
        var country = Selected(CountryBox, Any);
        CityBox.ItemsSource = new[] { Any }.Concat(await AppServices.Library.GetDistinctAsync("city", "country", country)).ToList();
        CityBox.SelectedIndex = 0;
    }

    private async void MakeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi)
            return;
        var make = Selected(MakeBox, Any);
        ModelBox.ItemsSource = new[] { AnyModel }.Concat(await AppServices.Library.GetDistinctAsync("model", "make", make)).ToList();
        ModelBox.SelectedIndex = 0;
    }

    private void ThisYear_Click(object sender, RoutedEventArgs e) => SetYear(DateTime.Today.Year);

    private void LastYear_Click(object sender, RoutedEventArgs e) => SetYear(DateTime.Today.Year - 1);

    private void SetYear(int year)
    {
        FromPicker.Date = new DateTimeOffset(new DateTime(year, 1, 1));
        ToPicker.Date = new DateTimeOffset(new DateTime(year, 12, 31));
    }

    private void ClearDates_Click(object sender, RoutedEventArgs e)
    {
        FromPicker.Date = null;
        ToPicker.Date = null;
    }

    // ---- Filter <-> UI ----

    private SearchFilter ReadFilterFromUi() => new()
    {
        Text = string.IsNullOrWhiteSpace(QueryBox.Text) ? null : QueryBox.Text.Trim(),
        PersonIds = _selectedPeople.ToList(),
        From = FromPicker.Date is { } from ? DateOnly.FromDateTime(from.Date) : null,
        To = ToPicker.Date is { } to ? DateOnly.FromDateTime(to.Date) : null,
        Country = Selected(CountryBox, Any),
        City = Selected(CityBox, Any),
        Make = Selected(MakeBox, Any),
        Model = Selected(ModelBox, AnyModel),
        IsVideo = TypeRadios.SelectedIndex switch { 1 => false, 2 => true, _ => null },
        FavoritesOnly = FavoritesCheck.IsChecked == true,
        NotInAlbum = NotInAlbumCheck.IsChecked == true,
        RejectedOnly = RejectedCheck.IsChecked == true,
        MinRating = RatingPicker.Value >= 1 ? (int)RatingPicker.Value : null,
    };

    private void ApplyFilterToUi(SearchFilter f)
    {
        _updatingUi = true;
        QueryBox.Text = f.Text ?? "";
        _selectedPeople.Clear();
        foreach (var id in f.PersonIds) _selectedPeople.Add(id);
        FillPeoplePicker("");
        PeopleFilterBox.Text = "";
        FromPicker.Date = f.From is { } from ? new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue)) : null;
        ToPicker.Date = f.To is { } to ? new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue)) : null;
        Select(CountryBox, f.Country);
        Select(CityBox, f.City);
        Select(MakeBox, f.Make);
        Select(ModelBox, f.Model);
        TypeRadios.SelectedIndex = f.IsVideo switch { false => 1, true => 2, _ => 0 };
        FavoritesCheck.IsChecked = f.FavoritesOnly;
        NotInAlbumCheck.IsChecked = f.NotInAlbum;
        RejectedCheck.IsChecked = f.RejectedOnly;
        RatingPicker.Value = f.MinRating ?? -1;
        _updatingUi = false;
        UpdateChips(f);
    }

    private void UpdateChips(SearchFilter f)
    {
        var names = _allPeople.Where(p => f.PersonIds.Contains(p.PersonId)).Select(p => p.Name.Split(' ')[0]).ToList();
        SetChip(PeopleChip, T("Люди"), names.Count == 0 ? null : string.Join(", ", names.Take(2)) + (names.Count > 2 ? $" +{names.Count - 2}" : ""));
        SetChip(DatesChip, T("Даты"), f.From is null && f.To is null ? null
            : $"{f.From?.ToString("d.MM.yyyy", RuCulture) ?? "…"} – {f.To?.ToString("d.MM.yyyy", RuCulture) ?? "…"}");
        SetChip(PlaceChip, T("Место"), f.City ?? f.Country);
        SetChip(CameraChip, T("Камера"), f.Model ?? f.Make);
        SetChip(TypeChip, T("Тип"), f.IsVideo switch { true => "Видео", false => "Фото", _ => null });
        var more = new[] { f.FavoritesOnly ? T("избранное") : null, f.NotInAlbum ? T("не в альбоме") : null, f.RejectedOnly ? T("отклонённые") : null, f.MinRating is { } r ? F("от {0}★", r) : null }
            .Where(s => s is not null).ToList();
        SetChip(MoreChip, T("Ещё"), more.Count == 0 ? null : string.Join(", ", more));

        ResetButton.Visibility = Ui.Visible(!f.IsEmpty);
        SaveButton.Visibility = Ui.Visible(!f.IsEmpty);
    }

    private static void SetChip(DropDownButton chip, string label, string? value)
    {
        chip.Content = value is null ? label : $"{label}: {value}";
        chip.FontWeight = value is null ? FontWeights.Normal : FontWeights.SemiBold;
        chip.BorderBrush = value is null
            ? (Brush)Application.Current.Resources["ControlElevationBorderBrush"]
            : (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
    }

    private static string? Selected(ComboBox box, string any) => box.SelectedItem is string s && s != any ? s : null;

    private static void Select(ComboBox box, string? value)
    {
        if (box.ItemsSource is not IList<string> items)
            return;
        var index = value is null ? 0 : items.IndexOf(value);
        if (index < 0 && value is not null)
        {
            // A saved search may refer to a value the picker list does not have (yet).
            var copy = items.ToList();
            copy.Add(value);
            box.ItemsSource = copy;
            index = copy.Count - 1;
        }
        box.SelectedIndex = Math.Max(0, index);
    }

    // ---- Running the search ----

    private async void FilterFlyout_Closed(object sender, object e) => await RunSearchAsync();

    private async void QueryBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => await RunSearchAsync();

    private async Task RunSearchAsync()
    {
        var filter = ReadFilterFromUi();
        UpdateChips(filter);
        SearchError.IsOpen = false;
        var version = ++_searchVersion;

        if (filter.IsEmpty)
        {
            ExplorePanel.Visibility = Visibility.Visible;
            ResultsHeader.Visibility = Visibility.Collapsed;
            Results.Clear();
            return;
        }

        ExplorePanel.Visibility = Visibility.Collapsed;
        ResultsHeader.Visibility = Visibility.Visible;
        ResultsTitle.Text = filter.Text is { } text ? $"«{text}»" : T("Найдено");
        PersonEditButton.Visibility = Ui.Visible(filter.PersonIds.Count == 1 && _allPeople.Any(p => p.PersonId == filter.PersonIds[0]));
        CountPill.Visibility = Visibility.Collapsed;
        Busy.IsActive = true;
        try
        {
            var assets = await AppServices.Library.SearchAsync(filter);
            if (version != _searchVersion)
                return;
            // Smart search is ordered by relevance, so keep that order in one section.
            Results.ShowAssets(assets, filter.Text is null ? null : T("Самые подходящие сверху"));
        }
        catch (Exception ex)
        {
            if (version != _searchVersion)
                return;
            Results.Clear();
            SearchError.Message = ex is InvalidOperationException ? ex.Message : T("Поиск не удался: ") + ex.Message;
            SearchError.IsOpen = true;
        }
        finally
        {
            if (version == _searchVersion)
                Busy.IsActive = false;
        }
    }

    private void Results_StateChanged(object? sender, TimelineState state)
    {
        CountText.Text = Ru.Photos(state.Total);
        CountPill.Visibility = Ui.Visible(ResultsHeader.Visibility == Visibility.Visible && !Busy.IsActive);
        CullButton.Visibility = Ui.Visible(state.Total > 0);
        SelectAllButton.Visibility = Ui.Visible(state.Total > 0);
        Results_SelectionChanged(null, EventArgs.Empty);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (Results.AllSelected)
            Results.UnselectAll();
        else
            Results.SelectAll();
    }

    private void Results_SelectionChanged(object? sender, EventArgs e) =>
        SelectAllText.Text = Results.AllSelected ? T("Снять выбор") : T("Выбрать все");

    private void Cull_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(CullPage), new CullArgs(Results.AllIds, ResultsTitle.Text));

    private void Results_PhotoInvoked(object? sender, ViewerArgs args) => Frame.Navigate(typeof(ViewerPage), args);

    private async void PeopleRow_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not BirthdayItem person)
            return;
        ApplyFilterToUi(new SearchFilter { PersonIds = [person.PersonId] });
        await RunSearchAsync();
    }

    private async void PersonEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPeople.Count != 1 || _allPeople.FirstOrDefault(p => _selectedPeople.Contains(p.PersonId)) is not { } person)
            return;
        if (await PersonEditor.ShowAsync(XamlRoot, person.PersonId, person.Name, person.BirthDate, person.Photo) is { } saved)
        {
            person.Name = saved.Name;
            person.BirthDate = saved.BirthDate;
            UpdateChips(ReadFilterFromUi());
        }
    }

    private async void Birthday_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BirthdayItem person)
            return;
        if (await PersonEditor.ShowAsync(XamlRoot, person.PersonId, person.Name, person.BirthDate, person.Photo) is { } saved)
        {
            person.Name = saved.Name;
            person.BirthDate = saved.BirthDate;
        }
    }

    // ---- Mini map ----

    private async void StartMiniMap()
    {
        if (_miniMapOpened)
            return;
        _miniMapOpened = true;
        var version = ++_miniMapVersion;
        _miniMapReady = false;
        MiniMapBusy.IsActive = true;
        MiniMapMessage.Visibility = Visibility.Collapsed;
        if (await MapHost.InitAsync(MiniMap, OnMiniMapMessage) is { } error)
        {
            ShowMiniMapMessage(error);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (!_miniMapReady && version == _miniMapVersion)
            ShowMiniMapMessage(MapHost.NotLoadedText);
    }

    private async void OnMiniMapMessage(System.Text.Json.JsonElement root)
    {
        switch (root.GetProperty("type").GetString())
        {
            case "ready":
                _miniMapReady = true;
                MiniMapBusy.IsActive = false;
                MiniMapMessage.Visibility = Visibility.Collapsed;
                if (await MapHost.SendPointsAsync(MiniMap) == 0)
                    ShowMiniMapMessage(T("Ни у одного фото нет координат."));
                break;
            case "error":
                ShowMiniMapMessage(MapHost.ErrorText(root));
                break;
            case "area":
                _miniMapArea = root.GetProperty("ids").EnumerateArray().Select(e => e.GetString()!).ToList();
                MiniMapAreaText.Text = F("Показать {0} в этой области", Ru.Photos(_miniMapArea.Count));
                MiniMapAreaButton.Visibility = Ui.Visible(_miniMapArea.Count > 0);
                break;
            case "open":
                var id = root.GetProperty("id").GetString()!;
                var index = _miniMapArea.IndexOf(id);
                Frame.Navigate(typeof(ViewerPage), index >= 0 ? new ViewerArgs(_miniMapArea, index) : new ViewerArgs([id], 0));
                break;
        }
    }

    private void ShowMiniMapMessage(string text)
    {
        MiniMapBusy.IsActive = false;
        MiniMapMessage.Text = text;
        MiniMapMessage.Visibility = Visibility.Visible;
    }

    private async void MiniMapArea_Click(object sender, RoutedEventArgs e)
    {
        var version = ++_searchVersion;
        var assets = (await AppServices.Library.GetAssetsAsync(_miniMapArea))
            .OrderByDescending(a => a.LocalDateTime, StringComparer.Ordinal)
            .ToList();
        if (version != _searchVersion)
            return;
        ExplorePanel.Visibility = Visibility.Collapsed;
        ResultsHeader.Visibility = Visibility.Visible;
        ResultsTitle.Text = T("На карте");
        ResetButton.Visibility = Visibility.Visible;
        Results.ShowAssets(assets);
    }

    private void OpenMap_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(MapPage));

    private async void PlacesRow_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PlaceItem place)
            return;
        ApplyFilterToUi(new SearchFilter { City = place.City });
        await RunSearchAsync();
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        ApplyFilterToUi(new SearchFilter());
        await RunSearchAsync();
    }

    // ---- Saved searches ----

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox { PlaceholderText = T("Например: «Мама и папа на даче»"), Text = _savedName ?? "" };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Сохранить поиск"),
            Content = nameBox,
            PrimaryButtonText = T("Сохранить"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(nameBox.Text))
            return;

        var name = nameBox.Text.Trim();
        var settings = AppServices.Settings;
        settings.Current.SavedSearches.RemoveAll(s => s.Name == name || s.Name == _savedName);
        settings.Current.SavedSearches.Add(new SavedSearch(name, ReadFilterFromUi()));
        settings.Save();
        _savedName = name;
        TitleText.Text = name;
        DeleteSavedButton.Visibility = Visibility.Visible;
        App.Window?.RefreshSavedSearches("saved:" + name);
    }

    private async void DeleteSaved_Click(object sender, RoutedEventArgs e)
    {
        if (_savedName is null)
            return;
        var settings = AppServices.Settings;
        settings.Current.SavedSearches.RemoveAll(s => s.Name == _savedName);
        settings.Save();
        _savedName = null;
        TitleText.Text = T("Поиск");
        DeleteSavedButton.Visibility = Visibility.Collapsed;
        App.Window?.RefreshSavedSearches("search");
        await RunSearchAsync();
    }

    /// <summary>The badge at the top right of a face: how many photos the person is on ("1 193", "12 тыс.").</summary>
    private static string PhotoCountText(int photos) =>
        photos >= 10_000 ? F("{0} тыс.", photos / 1000) : photos.ToString("N0", PhotoDesk.Core.Lang.Culture);
}
