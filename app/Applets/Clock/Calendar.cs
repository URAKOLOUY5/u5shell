using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class CalendarWindow : FlyoutWindow
{
    enum View { Days, Months, Years }

    int turn;

    View view = View.Days;
    DateTime shown;
    DateTime? selected;

    TextBlock title;
    Grid body = new Grid();
    Grid periods = new Grid();
    ShellBox[] cells;
    ShellBox[] wideCells;
    DateTime firstDay;

    ClockSettings settings;
    TextBlock time;
    TextBlock dateText;
    IconView chevronIcon;
    DispatcherTimer timer;
    static bool collapsed;
    DockPanel days = new DockPanel();
    StackPanel reveal;
    Control calendarHeader;
    bool withNotifications;
    StackPanel cards = new StackPanel();
    ScrollArea cardScroll;
    Border center;
    Border calendar;
    Grid outer;

    bool withCalendar;

    public CalendarWindow(ClockSettings settings, ScreenInfo screen, bool showCalendar, bool notifications)
        : base(screen, glass: true)
    {
        WindowTheme.Attach(this, "calendar", "notification");
        withCalendar = showCalendar;
        withNotifications = notifications;
        this.settings = settings;

        outer = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        if (withNotifications) outer.Children.Add(BuildCenter());
        if (withCalendar) BuildCalendar();
        Content = outer;

        SizeChanged += delegate
        {
            if (IsOpen && hwnd != IntPtr.Zero && anchorEdge != null) Place();
        };
        AddHandler(KeyDownEvent, new EventHandler<KeyEventArgs>(OnPreviewKeyDown), RoutingStrategies.Tunnel);
        Closed += OnClosed;
    }

    void BuildCalendar()
    {
        calendar = new Border();
        calendar.Classes.Add("calendar");
        if (withNotifications) calendar.Classes.Add("with-notifications");
        var stack = new StackPanel();
        calendar.Child = stack;
        calendarHeader = BuildHeader();
        stack.Children.Add(calendarHeader);
        var nav = BuildNav();
        DockPanel.SetDock(nav, Dock.Top);
        days.Children.Add(nav);
        body.Classes.Add("calendar-body");
        periods.Classes.Add("calendar-body");
        var pages = new Grid();
        pages.Children.Add(body);
        pages.Children.Add(periods);
        days.Children.Add(pages);
        // Clip the calendar during collapse. Keep its full layout
        reveal = new StackPanel { ClipToBounds = true };
        reveal.Classes.Add("calendar-reveal");
        reveal.Children.Add(days);
        stack.Children.Add(reveal);
        body.HorizontalAlignment = periods.HorizontalAlignment = HorizontalAlignment.Center;
        body.VerticalAlignment = VerticalAlignment.Top;
        periods.IsVisible = false;
        cells = BuildGrid(body, 7, 7);
        Grid.SetRow(calendar, 1);
        outer.Children.Add(calendar);
        ResetCalendar();
        if (time != null)
        {
            timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(250);
            timer.Tick += delegate { UpdateTime(); };
        }

        calendar.PointerWheelChanged += delegate(object sender, PointerWheelEventArgs e)
        {
            if (!collapsed) Step(e.Delta.Y > 0 ? -1 : 1);
        };
    }

    void ResetCalendar()
    {
        var today = DateTime.Today;
        shown = new DateTime(today.Year, today.Month, 1);
        view = View.Days;
        selected = null;
        dateText.Text = Locale.Format("calendar.date", today.ToString("dddd", Locale.Culture), today.ToString("M", Locale.Culture));
        if (time != null) UpdateTime();
        SetCollapsed(collapsed, false);
        Fill();
    }

    internal void ToggleCalendar() => SetCollapsed(!collapsed, true);

    void SetCollapsed(bool value, bool animate)
    {
        collapsed = value;
        chevronIcon.Text = collapsed ? "\uE70D" : "\uE70E";
        days.IsHitTestVisible = !collapsed;
        reveal.Classes.Set("animate", animate);
        reveal.Height = collapsed ? 0 : days.DesiredSize.Height;
    }

    void OnClosed(object sender, EventArgs e)
    {
        if (timer != null) timer.Stop();
        if (withNotifications) NotificationStore.Changed -= OnNotifications;
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!withCalendar || collapsed || FocusManager?.GetFocusedElement() is TextBox) return;
        if (e.Key == Key.Up || e.Key == Key.Left) Step(-1);
        else if (e.Key == Key.Down || e.Key == Key.Right) Step(1);
        else return;
        e.Handled = true;
    }

    Control BuildHeader()
    {
        var lines = new StackPanel();
        lines.VerticalAlignment = VerticalAlignment.Center;
        if (settings.CalendarTime)
        {
            time = new TextBlock();
            var timeBox = new Border();
            timeBox.Classes.Add("calendar-time");
            timeBox.Child = time;
            lines.Children.Add(timeBox);
        }
        dateText = new TextBlock();
        dateText.TextTrimming = TextTrimming.CharacterEllipsis;
        var dateBox = new Border();
        dateBox.Classes.Add("calendar-date");
        dateBox.Child = dateText;
        lines.Children.Add(dateBox);

        var bar = new DockPanel();
        var chevron = NavButton(collapsed ? "\uE70D" : "\uE70E", ToggleCalendar, out chevronIcon);
        DockPanel.SetDock(chevron, Dock.Right);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(chevron);
        bar.Children.Add(lines);

        var box = new Border();
        box.Classes.Add("calendar-header");
        box.Child = bar;
        return box;
    }

    Grid clearArea;
    ShellBox quietBox;

    void ShowQuiet()
    {
        quietBox.Classes.Set("on", NotificationStore.DoNotDisturb);
    }

    Control BuildCenter()
    {
        center = new Border();
        center.Classes.Add("notification-center");
        if (!withCalendar) center.Classes.Add("alone");
        var column = new DockPanel();
        center.Child = column;

        var head = new DockPanel();
        var clear = new TextBlock();
        clear.Text = Locale.Get("notifications.clear");
        var clearBox = new ShellBox();
        clearBox.Classes.Add("notification-center-button");
        clearBox.Child = clear;
        clearArea = new Grid();
        clearArea.Background = Brushes.Transparent;
        clearArea.Children.Add(clearBox);
        clearArea.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) NotificationStore.Clear();
        };
        DockPanel.SetDock(clearArea, Dock.Right);
        head.Children.Add(clearArea);
        var quiet = StartList.GlyphText("\uEA8F");
        quiet.Classes.Add("notification-center-quiet-icon");
        quietBox = new ShellBox();
        quietBox.Classes.Add("notification-center-button");
        quietBox.Classes.Add("quiet");
        quietBox.Child = quiet;
        var quietArea = new Grid();
        quietArea.Background = Brushes.Transparent;
        quietArea.Children.Add(quietBox);
        ToolTip.SetTip(quietArea, Locale.Get("notifications.quiet"));
        quietArea.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) NotificationStore.DoNotDisturb = !NotificationStore.DoNotDisturb;
        };
        DockPanel.SetDock(quietArea, Dock.Right);
        head.Children.Add(quietArea);
        ShowQuiet();
        var heading = new TextBlock();
        heading.Text = Locale.Get("notifications.title");
        heading.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(heading);

        var centerHeader = new Border();
        centerHeader.Classes.Add("notification-center-header");
        centerHeader.Child = head;
        DockPanel.SetDock(centerHeader, Dock.Top);
        column.Children.Add(centerHeader);

        cardScroll = new ScrollArea(cards, "notification-scroll");
        cardScroll.View.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e)
        {
            var scroll = cardScroll.View;
            if (!IsOpen || scroll.Viewport.Height <= 0 || !clearArea.IsVisible) return;
            if (scroll.Extent.Height <= scroll.Viewport.Height ||
                (e.OffsetDelta.Y > 0 && scroll.ScrollBarMaximum.Y - scroll.Offset.Y < 120))
                MoreCards();
        };
        cardScroll.View.AddHandler(InputElement.PointerWheelChangedEvent, new EventHandler<PointerWheelEventArgs>(delegate(object sender, PointerWheelEventArgs e)
        {
            e.Handled = true;
            var offset = cardScroll.View.Offset;
            var max = cardScroll.View.ScrollBarMaximum.Y;
            cardScroll.View.Offset = new Vector(offset.X, Math.Max(0, Math.Min(max, offset.Y - e.Delta.Y * 120)));
        }), RoutingStrategies.Tunnel);
        column.Children.Add(cardScroll.Root);
        return center;
    }

    void FillCards()
    {
        var overlay = OverlayWindow.Instance;
        var any = NotificationStore.Items.Count > 0 && overlay != null;
        clearArea.IsVisible = any;
        if (!any)
        {
            if (cards.Children.Count == 1 && cards.Children[0].Classes.Contains("notification-center-empty")) return;
            cards.Children.Clear();
            var none = new TextBlock();
            none.Text = Locale.Get("notifications.empty");
            none.HorizontalAlignment = HorizontalAlignment.Center;
            var box = new Border();
            box.Classes.Add("notification-center-empty");
            box.Child = none;
            cards.Children.Add(box);
            return;
        }

        // Reuse cards so a refresh keeps unfinished replies
        for (var i = cards.Children.Count - 1; i >= 0; i--)
            if (cards.Children[i].DataContext is not NotificationItem item || !NotificationStore.Items.Contains(item))
                cards.Children.RemoveAt(i);
        var count = Math.Min(NotificationStore.Items.Count, Math.Max(CardBatch, cards.Children.Count));
        for (var i = 0; i < count; i++)
        {
            var n = NotificationStore.Items[i];
            if (i >= cards.Children.Count || cards.Children[i].DataContext != n)
                cards.Children.Insert(i, BuildRow(n));
        }
        for (var i = 0; i < cards.Children.Count; i++)
        {
            var card = ((Border)cards.Children[i]).Child;
            card.Classes.Set("new", i == 0);
            card.Classes.Set("old", i != 0);
        }
    }

    const int CardBatch = 6;

    void MoreCards()
    {
        var count = Math.Min(NotificationStore.Items.Count, cards.Children.Count + CardBatch);
        for (var i = cards.Children.Count; i < count; i++)
            cards.Children.Add(BuildRow(NotificationStore.Items[i]));
    }

    Border BuildRow(NotificationItem n)
    {
        var overlay = OverlayWindow.Instance;
        var row = new Border { ClipToBounds = true, DataContext = n };
        Action<Border> dismiss = c => overlay.SlideOut(c, CardWidth(), () => NotificationStore.Remove(n));
        var card = overlay.BuildCard(n, dismiss, true);
        var shift = new TranslateTransform();
        card.RenderTransform = shift;
        row.Child = card;
        overlay.AttachSwipe(card, row, shift, this, CardWidth, dismiss, delegate
        {
            Dismiss();
            NotificationStore.Remove(n);
            overlay.Activate(n);
        });
        return row;
    }

    double CardWidth()
    {
        if (withCalendar && calendar != null && calendar.Bounds.Width > 0) return calendar.Bounds.Width;
        if (center != null && center.Bounds.Width > 0) return center.Bounds.Width;
        if (calendar != null && calendar.Bounds.Width > 0) return calendar.Bounds.Width;
        if (outer != null && outer.Bounds.Width > 0) return outer.Bounds.Width;
        return Bounds.Width;
    }

    void OnNotifications()
    {
        if (!IsOpen) return;
        ShowQuiet();
        FillCards();
        ResizeAndPlace();
    }

    void ResizeAndPlace()
    {
        UpdateLayout();
        Fit();
        if (hwnd != IntPtr.Zero) Place();
    }

    void Fit()
    {
        var height = screen.WorkHeight;
        if (anchorEdge == "bottom" && side.top > screen.Top)
            height = Math.Min(height, side.top - screen.Top);
        else if (anchorEdge == "top" && side.bottom < screen.Bottom)
            height = Math.Min(height, screen.Bottom - side.bottom);
        var available = height / scale;
        outer.MaxHeight = available;
        if (withNotifications)
        {
            // The star row fills the space above the calendar
            outer.Height = center.GetValue(CssProperties.HeightPercentProperty) >= 100 ? available : double.NaN;
        }
        if (withCalendar)
        {
            var pct = calendar.GetValue(CssProperties.HeightPercentProperty);
            if (withNotifications && pct > 0)
            {
                var both = available - calendar.Margin.Top - calendar.Margin.Bottom - center.Margin.Top - center.Margin.Bottom;
                var fixedHeight = calendarHeader.DesiredSize.Height + calendar.Padding.Top + calendar.Padding.Bottom
                                  + calendar.BorderThickness.Top + calendar.BorderThickness.Bottom;
                days.Height = Math.Max(0, both * Math.Min(1, pct / 100) - fixedHeight);
            }
            else days.ClearValue(HeightProperty);
            UpdateLayout();
            reveal.Height = collapsed ? 0 : days.DesiredSize.Height;
        }
        UpdateLayout();
    }

    void UpdateTime()
    {
        var f = CultureInfo.CurrentCulture.DateTimeFormat;
        time.Text = DateTime.Now.ToString(settings.CalendarSeconds ? f.LongTimePattern : f.ShortTimePattern, CultureInfo.CurrentCulture);
    }

    Control BuildNav()
    {
        var bar = new DockPanel();
        bar.Classes.Add("calendar-navbar");

        var down = NavButton("\uE70D", delegate { Step(1); });
        DockPanel.SetDock(down, Dock.Right);
        bar.Children.Add(down);
        var up = NavButton("\uE70E", delegate { Step(-1); });
        DockPanel.SetDock(up, Dock.Right);
        bar.Children.Add(up);

        title = new TextBlock();
        title.VerticalAlignment = VerticalAlignment.Center;
        var titleBox = new ShellBox();
        titleBox.Classes.Add("calendar-title");
        titleBox.Child = title;
        var area = new Grid();
        area.Background = Brushes.Transparent;
        area.Children.Add(titleBox);
        area.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (view == View.Days) view = View.Months;
            else if (view == View.Months) view = View.Years;
            Fill();
        };
        bar.Children.Add(area);
        return bar;
    }

    Border NavButton(string glyph, Action run)
    {
        IconView unused;
        return NavButton(glyph, run, out unused);
    }

    Border NavButton(string glyph, Action run, out IconView icon)
    {
        var b = new ShellBox();
        b.Classes.Add("calendar-nav");
        var box = new Grid();
        icon = StartList.GlyphText(glyph);
        icon.Classes.Add("calendar-nav-icon");
        box.Children.Add(icon);
        b.Child = box;
        var area = new Grid();
        area.Background = Brushes.Transparent;
        area.Children.Add(b);
        area.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) run();
        };
        var outer = new Border();
        outer.Child = area;
        return outer;
    }

    void Step(int direction)
    {
        if (view == View.Days) shown = shown.AddMonths(direction);
        else if (view == View.Months) shown = shown.AddYears(direction);
        else shown = shown.AddYears(direction * 10);
        Fill();
    }

    void Fill()
    {
        var culture = Locale.Culture;
        var daysView = view == View.Days;
        var resize = daysView != body.IsVisible;
        body.IsVisible = daysView;
        periods.IsVisible = !daysView;

        if (daysView) title.Text = Capital(shown.ToString("Y", culture));
        else if (view == View.Months) title.Text = shown.Year.ToString(culture);
        else
        {
            var first = shown.Year / 10 * 10;
            title.Text = first + " - " + (first + 9);
        }

        if (daysView) FillDays(culture);
        else FillGrid(culture);

        if (resize && IsVisible) ResizeAndPlace();
    }

    static string Capital(string text)
    {
        return text.Length == 0 ? text : char.ToUpper(text[0], Locale.Culture) + text.Substring(1);
    }

    void FillDays(CultureInfo culture)
    {
        var start = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        for (var c = 0; c < 7; c++)
        {
            var name = culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)(((int)start + c) % 7));
            ((TextBlock)cells[c].Child).Text = name.Length > 2 ? name.Substring(0, 2) : name;
        }

        var today = DateTime.Today;
        var offset = ((int)shown.DayOfWeek - (int)start + 7) % 7;
        firstDay = shown.AddDays(-offset);
        for (var i = 7; i < cells.Length; i++)
        {
            var date = firstDay.AddDays(i - 7);
            var cell = cells[i];
            ((TextBlock)cell.Child).Text = date.Day.ToString(culture);
            cell.Classes.Set("other", date.Month != shown.Month);
            cell.Classes.Set("today", date == today);
            cell.Classes.Set("selected", selected == date);
        }
    }

    void FillGrid(CultureInfo culture)
    {
        wideCells ??= BuildGrid(periods, 4, 3);
        var today = DateTime.Today;
        var months = view == View.Months;
        for (var i = 0; i < wideCells.Length; i++)
        {
            var year = months ? shown.Year : shown.Year / 10 * 10 - 1 + i;
            var cell = wideCells[i];
            ((TextBlock)cell.Child).Text = months
                ? Capital(culture.DateTimeFormat.GetAbbreviatedMonthName(i + 1))
                : year.ToString(culture);
            cell.Classes.Set("other", !months && (i == 0 || i == 11));
            cell.Classes.Set("today", year == today.Year && (!months || i + 1 == today.Month));
        }
    }

    void SelectCell(int index)
    {
        if (view == View.Days)
        {
            var date = firstDay.AddDays(index - 7);
            selected = date;
            shown = new DateTime(date.Year, date.Month, 1);
        }
        else if (view == View.Months)
        {
            shown = new DateTime(shown.Year, index + 1, 1);
            view = View.Days;
        }
        else
        {
            shown = new DateTime(shown.Year / 10 * 10 - 1 + index, shown.Month, 1);
            view = View.Months;
        }
        Fill();
    }

    // Reuse the cells when the month or selection changes
    ShellBox[] BuildGrid(Grid grid, int columns, int rows)
    {
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition());

        var boxes = new ShellBox[columns * rows];
        for (var i = 0; i < boxes.Length; i++)
        {
            var weekday = grid == body && i < columns;
            var cell = boxes[i] = new ShellBox();
            cell.Classes.Add(weekday ? "calendar-weekday" : "calendar-day");
            if (grid == periods) cell.Classes.Add("wide");
            cell.Child = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var wrapper = new Grid();
            wrapper.Classes.Add("calendar-cell");
            wrapper.Background = Brushes.Transparent;
            wrapper.Children.Add(cell);
            if (!weekday)
            {
                var index = i;
                wrapper.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
                {
                    if (e.InitialPressMouseButton == MouseButton.Left) SelectCell(index);
                };
            }
            Grid.SetRow(wrapper, i / columns);
            Grid.SetColumn(wrapper, i % columns);
            grid.Children.Add(wrapper);
        }
        return boxes;
    }

    public void ShowAt(RECT button, string edge)
    {
        ShowAt(button, button, edge);
    }

    public override void ShowAt(RECT button, RECT panel, string edge)
    {
        var mine = ++turn;
        leaving = false;
        anchor = button;
        side = PopupMenu.Against(button, panel, edge);
        anchorEdge = edge;
        if (withCalendar)
        {
            ResetCalendar();
            timer?.Start();
            CssMotion.Place(calendar);
        }
        if (withNotifications)
        {
            ShowQuiet();
            cards.Children.Clear();
            cardScroll.View.Offset = default;
            FillCards();
            NotificationStore.Changed += OnNotifications;
            CssMotion.Place(center);
        }
        ShowWindow();
        ResizeAndPlace();
        TakeFocus(opening: true);
        CssMotion.Begin(this, delegate { return mine == turn && IsOpen; }, delegate
        {
            if (withCalendar) CssMotion.Enter(calendar, null);
            if (withNotifications) CssMotion.Enter(center, null);
        });
    }

    RECT anchor;
    RECT side;
    string anchorEdge;

    void Place()
    {
        var width = Bounds.Width > 0 ? Bounds.Width : ClientSize.Width;
        var height = Bounds.Height > 0 ? Bounds.Height : ClientSize.Height;
        PlaceInCorner(anchor, side, anchorEdge, width, height);
    }

    public override void Dismiss()
    {
        if (!IsOpen) return;
        leaving = true;
        var mine = ++turn;
        timer?.Stop();
        if (withNotifications) NotificationStore.Changed -= OnNotifications;
        var parts = (withCalendar ? 1 : 0) + (withNotifications ? 1 : 0);
        Action done = delegate
        {
            if (--parts > 0 || mine != turn || closing) return;
            FlyoutManager.Forget(this);
            Hide();
            cards.Children.Clear();
        };
        if (parts == 0)
        {
            Close();
            return;
        }
        if (withCalendar) CssMotion.Exit(calendar, done);
        if (withNotifications) CssMotion.Exit(center, done);
    }
}