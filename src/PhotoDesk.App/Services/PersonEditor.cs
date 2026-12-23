using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

/// <summary>
/// "Имя и дата рождения" of a person — one dialog for the People page and the search. Saved in Immich and in the
/// local library; the birth date also feeds the birthdays.
/// </summary>
public static class PersonEditor
{
    /// <summary>Shows the dialog; returns what was saved, or null when cancelled.</summary>
    public static async Task<(string Name, DateOnly? BirthDate)?> ShowAsync(XamlRoot root, string personId, string name, DateOnly? birthDate, ImageSource? face = null)
    {
        var nameBox = new TextBox { Header = T("Имя"), Text = name, PlaceholderText = T("Например, Анна Смирнова"), MaxLength = 100 };
        var picker = new DatePicker
        {
            Header = T("Дата рождения"),
            MinYear = new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero),
            MaxYear = DateTimeOffset.Now,
            SelectedDate = birthDate is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null,
        };
        var clearDate = new HyperlinkButton { Content = T("Без даты рождения"), Padding = new Thickness(0, 2, 0, 2) };
        clearDate.Click += (_, _) => picker.SelectedDate = null;
        var error = new TextBlock { Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], TextWrapping = TextWrapping.Wrap };

        var content = new StackPanel { Spacing = 12, MinWidth = 340 };
        if (face is not null)
            content.Children.Add(new PersonPicture { Width = 72, Height = 72, ProfilePicture = face, HorizontalAlignment = HorizontalAlignment.Left });
        content.Children.Add(nameBox);
        content.Children.Add(picker);
        content.Children.Add(clearDate);
        content.Children.Add(new TextBlock
        {
            Text = T("Сохранится в Immich. По дате рождения человек появится в «Именинниках»."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        content.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = T("Имя и дата рождения"),
            Content = content,
            PrimaryButtonText = T("Сохранить"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Primary,
        };
        (string, DateOnly?)? saved = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var newName = nameBox.Text.Trim();
            if (newName.Length == 0 && name.Length > 0)
            {
                error.Text = T("Введите имя.");
                args.Cancel = true;
                return;
            }
            var newDate = picker.SelectedDate is { } picked ? DateOnly.FromDateTime(picked.Date) : (DateOnly?)null;
            if (newDate is { } nd && nd > DateOnly.FromDateTime(DateTime.Today))
            {
                error.Text = T("Дата рождения не может быть в будущем.");
                args.Cancel = true;
                return;
            }
            var deferral = args.GetDeferral();
            try
            {
                await AppServices.Library.UpdatePersonAsync(personId, newName, newDate);
                saved = (newName, newDate);
            }
            catch (Exception ex)
            {
                error.Text = T("Не удалось сохранить: ") + ex.Message;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        return saved;
    }
}
