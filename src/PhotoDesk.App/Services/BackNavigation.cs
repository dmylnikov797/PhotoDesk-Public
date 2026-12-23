namespace PhotoDesk.Services;

/// <summary>
/// A page with its own inner steps (an open editor layer, a second step) handles "back" itself first;
/// <see cref="MainWindow.GoBack"/> goes to the previous page only when the page returns false.
/// </summary>
public interface IBackHandler
{
    bool TryGoBack();

    bool TryGoForward() => false;
}
