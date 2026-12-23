using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>Something whose picture is loaded when it scrolls into view.</summary>
public abstract class LazyPicture : INotifyPropertyChanged
{
    private ImageSource? _image;

    public bool Requested { get; set; }

    protected ImageSource? Picture
    {
        get => _image;
        set
        {
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(PictureProperty));
        }
    }

    protected abstract string PictureProperty { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A person in the "All people" grid.</summary>
public sealed class PersonTile(PersonInfo person) : LazyPicture
{
    private PersonInfo _person = person;

    public PersonInfo Person
    {
        get => _person;
        set
        {
            _person = value;
            Raise(nameof(Title));
            Raise(nameof(Details));
        }
    }

    public string Title => PeoplePage.NameOf(Person);
    public string Details => Core.Ru.Photos(Person.Photos) + (Person.BirthDate is { } b ? " · " + b.ToString("d MMM yyyy", PeoplePage.Ru) : "");
    public ImageSource? Face { get => Picture; set => Picture = value; }
    protected override string PictureProperty => nameof(Face);
}

public sealed partial class PeoplePage : Page
{
    public static readonly CultureInfo Ru = PhotoDesk.Core.Lang.Culture;

    private List<PersonTile> _people = [];

    public PeoplePage()
    {
        InitializeComponent();
    }

    public static string NameOf(PersonInfo p) => p.Name.Length > 0 ? p.Name : T("Без имени");

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        await LoadPeopleAsync();
    }


    // ---- All people ----

    private async Task LoadPeopleAsync()
    {
        var people = await PeopleService.GetPeopleAsync();
        _people = people.Where(p => p.Photos > 0 && !p.IsHidden)
            .OrderByDescending(p => p.Name.Length > 0)
            .ThenByDescending(p => p.Photos)
            .Select(p => new PersonTile(p))
            .ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var text = FilterBox.Text.Trim();
        var shown = _people
            .Where(p => UnnamedToggle.IsOn || p.Person.Name.Length > 0)
            .Where(p => text.Length == 0 || p.Person.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        PeopleGrid.ItemsSource = shown;
        CountText.Text = F("Людей: {0:N0}", shown.Count);
    }

    private void FilterBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

    private void UnnamedToggle_Toggled(object sender, RoutedEventArgs e) => ApplyFilter();

    private void PeopleGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PersonTile tile)
            Frame.Navigate(typeof(SearchPage), new SearchArgs(new SearchFilter { PersonIds = [tile.Person.Id] }));
    }

    private async void EditPerson_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PersonTile tile)
            return;
        var p = tile.Person;
        if (await PersonEditor.ShowAsync(XamlRoot, p.Id, p.Name, p.BirthDate, tile.Face) is { } saved)
            tile.Person = p with { Name = saved.Name, BirthDate = saved.BirthDate };
    }

    private async void PeopleGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is PersonTile { Requested: false } tile)
        {
            tile.Requested = true;
            tile.Face = await FaceAsync(tile.Person.Id);
        }
    }

    private static async Task<ImageSource?> FaceAsync(string personId) =>
        await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(personId, MediaKind.PersonFace), 192);
}
