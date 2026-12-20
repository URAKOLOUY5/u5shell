using Avalonia.Controls;
using Avalonia.Layout;

namespace u5shell;

public class NotificationsWidget : CalendarWidget
{
    public NotificationsWidget(ClockSettings clock, ScreenInfo screen, string edge)
        : base(clock, screen, edge, showCalendar: false, notifications: true)
    {
    }

    public override Control Build()
    {
        var icon = new Grid();
        var bell = StartList.GlyphText("\uE7E7");
        bell.Classes.Add("notifications-icon");
        icon.Children.Add(bell);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var box = new ShellBox();
        box.Classes.Add("widget");
        box.Classes.Add("notifications");
        box.Child = icon;
        box.VerticalAlignment = VerticalAlignment.Stretch;

        AddBadge(icon, bell, box);
        return BuildButton(box);
    }
}
