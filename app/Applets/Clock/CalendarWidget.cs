using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace u5shell;

public abstract class CalendarWidget : Widget
{
    protected readonly ClockSettings settings;
    readonly ScreenInfo screen;
    readonly string edge;
    readonly bool showCalendar;
    readonly bool notifications;
    internal CalendarWindow Menu { get; private set; }
    Action bellChanged;

    protected CalendarWidget(ClockSettings settings, ScreenInfo screen, string edge, bool showCalendar, bool notifications)
    {
        this.settings = settings;
        this.screen = screen;
        this.edge = edge;
        this.showCalendar = showCalendar;
        this.notifications = notifications;
    }

    CalendarWindow GetMenu()
    {
        if (Menu != null) return Menu;
        Menu = new CalendarWindow(settings, screen, showCalendar, notifications);
        Menu.Closed += delegate { Menu = null; };
        return Menu;
    }

    protected Control BuildButton(Control content, ShellBox pressedTarget = null)
    {
        var root = new Grid { Background = Brushes.Transparent };
        root.Children.Add(content);
        var pressed = false;
        void Press(bool on)
        {
            pressed = on;
            pressedTarget?.SetPseudo(":pressed", on);
        }

        root.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(root).Properties.IsLeftButtonPressed)
                Press(!FlyoutManager.CloseOnPress(this));
        };
        root.PointerExited += delegate { Press(false); };
        root.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            var which = e.InitialPressMouseButton;
            if (which != MouseButton.Left && which != MouseButton.Right) return;
            e.Handled = true;
            var click = pressed;
            Press(false);
            if (Panel == null || TopLevel.GetTopLevel(root) == null) return;
            if (which == MouseButton.Right) ShowContextMenu(Panel.ShownRect(root));
            else
            {
                PopupMenu.CloseOpen();
                if (click) Toggle(Panel.ShownRect(root));
            }
        };
        return root;
    }

    void Toggle(RECT button)
    {
        FlyoutManager.Toggle(this, GetMenu, button, Panel.PanelRect(), edge);
    }

    protected void AddBadge(Grid icon, IconView bell, Control box)
    {
        var count = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border
        {
            Child = count,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };
        badge.Classes.Add("notifications-badge");
        icon.Children.Add(badge);
        bellChanged = delegate
        {
            bell.Text = NotificationStore.DoNotDisturb ? "\uEA8F" : "\uE7E7";
            var n = NotificationStore.Items.Count;
            box.Classes.Set("empty", n == 0);
            box.Classes.Set("dnd", NotificationStore.DoNotDisturb);
            count.Text = n > 99 ? "99+" : n.ToString();
            badge.IsVisible = n > 0;
        };
        NotificationStore.Changed += bellChanged;
        bellChanged();
    }

    public override void Dispose()
    {
        if (bellChanged != null) NotificationStore.Changed -= bellChanged;
        Menu?.Close();
    }

    void ShowContextMenu(RECT button)
    {
        var entries = new List<MenuEntry>();
        if (!showCalendar) entries.Add(new MenuEntry(Locale.Get("notifications.open"), () => Toggle(button), "notifications"));
        else entries.Add(new MenuEntry(Locale.Get("notifications.adjust-time"), delegate { Launcher.Settings("dateandtime"); }, "clock"));
        entries.Add(MenuEntry.Line());
        entries.Add(new MenuEntry(NotificationStore.DoNotDisturb ? Locale.Get("notifications.quiet-off") : Locale.Get("notifications.quiet-on"), delegate
        {
            NotificationStore.DoNotDisturb = !NotificationStore.DoNotDisturb;
        }, NotificationStore.DoNotDisturb ? "notifications" : "notifications-disabled"));
        if (!showCalendar) entries.Add(new MenuEntry(Locale.Get("notifications.settings"), delegate { Launcher.Settings("notifications"); }, "configure"));
        new PopupMenu(entries).ShowAt(button, edge, screen);
    }
}
