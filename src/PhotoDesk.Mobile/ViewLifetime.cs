namespace PhotoDesk.Mobile;

internal static class ViewLifetime
{
    // Process-wide events must not retain views from a destroyed Android activity.
    internal static void WhileLoaded(this VisualElement view, Action<Action> add, Action<Action> remove, Action callback)
    {
        void OnEvent()
        {
            if (view.IsLoaded)
                callback();
        }

        view.Loaded += (_, _) => add(OnEvent);
        view.Unloaded += (_, _) => remove(OnEvent);
    }
}
