using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Controls;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>Photo grid page; reused for all photos, favorites, archive, trash, albums and people.</summary>
public sealed partial class TimelinePage : Page
{
    public TimelinePage()
    {
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var args = e.Parameter as TimelineArgs ?? TimelineArgs.AllPhotos;
        // The page is cached: coming back from the viewer keeps the loaded grid and scroll position.
        if (Timeline.IsShowing(args.Query))
        {
            return;
        }

        TitleText.Text = args.Title;
        Timeline.EmptyText = _emptyText = args.EmptyText ?? T("Здесь пока пусто.");
        // Another section starts with all ratings.
        RatingBox.SelectedIndex = 0;
        Timeline.MinRating = null;
        await Timeline.LoadAsync(args.Query);
    }

    private void Timeline_StateChanged(object? sender, TimelineState state)
    {
        Busy.IsActive = state.IsLoading;
        CountText.Text = Ru.Photos(state.Total);
        CountPill.Visibility = state.Total > 0 ? Visibility.Visible : Visibility.Collapsed;
        CullButton.Visibility = Ui.Visible(state.Total > 0 && !state.IsLoading);
        RatingBox.Visibility = Ui.Visible(Timeline.CanFilterByRating && (state.Total > 0 || Timeline.MinRating is not null));
        ErrorBar.Message = state.Error;
        ErrorBar.IsOpen = state.Error is not null;
    }

    private void RatingBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Timeline is null)
            return;
        Timeline.MinRating = RatingBox.SelectedIndex switch { 1 => 3, 2 => 4, 3 => 5, _ => null };
        Timeline.EmptyText = Timeline.MinRating is { } min
            ? (min == 5 ? T("Фото с оценкой 5 ★ здесь нет.") : F("Фото с оценкой от {0} ★ здесь нет.", min))
            : _emptyText;
    }

    private string _emptyText = "";
    private void Timeline_PhotoInvoked(object? sender, ViewerArgs args) => Frame.Navigate(typeof(ViewerPage), args);

    private void Cull_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(CullPage), new CullArgs(Timeline.AllIds, TitleText.Text));

}
