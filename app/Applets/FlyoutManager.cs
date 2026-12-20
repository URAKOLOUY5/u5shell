using System;

namespace u5shell;

static class FlyoutManager
{
    static FlyoutWindow current;
    static object owner;

    public static void Toggle(object target, Func<FlyoutWindow> create, RECT button, RECT panel, string edge)
    {
        if (owner == target && current != null && current.IsOpen)
        {
            Close();
            return;
        }
        Show(target, create(), button, panel, edge);
    }

    public static void Show(object target, FlyoutWindow window, RECT button, RECT panel, string edge)
    {
        if (current != window) Close();
        owner = target;
        current = window;
        window.ShowAt(button, panel, edge);
    }

    // Focus can move before mouse-down. Swallow the click so mouse-up won't reopen the menu.
    public static bool CloseOnPress(object target)
    {
        if (owner != target || current == null || !current.IsVisible) return false;
        Close();
        return true;
    }

    public static void CloseOf(object target)
    {
        if (owner == target) Close();
    }

    public static void Close()
    {
        var window = current;
        current = null;
        owner = null;
        window?.Dismiss();
    }

    public static void Forget(FlyoutWindow window)
    {
        if (current != window) return;
        current = null;
        owner = null;
    }
}
