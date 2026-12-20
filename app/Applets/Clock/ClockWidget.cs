using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class ClockWidget : CalendarWidget
{
    TextBlock time;
    TextBlock date;
    TextBlock[] lines;
    DispatcherTimer timer;

    bool vertical;
    bool hasBell;
    ShellBox clockBorder;
    readonly Dictionary<TextBlock, (string Pattern, Typeface Typeface, double Size)> measured = new();

    public ClockWidget(ClockSettings settings, ScreenInfo screen, string edge, bool hasBell)
        : base(settings, screen, edge, showCalendar: true, notifications: !hasBell)
    {
        this.hasBell = hasBell;
        vertical = PanelSettings.IsVertical(edge);
    }

    public override Control Build()
    {
        var border = new ShellBox();
        border.Classes.Add("widget");
        border.Classes.Add("clock");
        var parts = new StackPanel();
        parts.VerticalAlignment = VerticalAlignment.Center;
        if (settings.Format.Length > 0)
        {
            lines = new TextBlock[FullLines(DateTime.Now).Length];
            for (var i = 0; i < lines.Length; i++)
                lines[i] = AddPart(parts, new string[] { "clock-line", "line-" + (i + 1) }, false);
        }
        else
        {
            var both = settings.Show == "datetime";
            if (both)
            {
                border.Classes.Add(vertical ? "stacked" : "date-" + settings.DatePosition);
                parts.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            }
            if (both || settings.Show == "time") time = AddPart(parts, new string[] { "clock-time" }, false);
            if (both || settings.Show == "date") date = AddPart(parts, new string[] { "clock-date" }, settings.DatePosition == "left");
        }

        var fit = new Viewbox();
        fit.StretchDirection = StretchDirection.DownOnly;
        fit.HorizontalAlignment = HorizontalAlignment.Center;
        fit.Child = parts;
        var textBox = new ShellBox();
        textBox.Classes.Add("clock-text");
        textBox.Child = fit;
        clockBorder = border;
        if (settings.Bell && !hasBell)
        {
            var both = new StackPanel();
            both.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            var bell = BuildBell();
            if (settings.BellPosition == "left") both.Children.Add(bell);
            both.Children.Add(textBox);
            if (settings.BellPosition != "left") both.Children.Add(bell);
            border.Child = both;
        }
        else border.Child = textBox;
        clockBorder.PropertyChanged += delegate(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TextBlock.TextAlignmentProperty) ApplyAlign(fit);
        };
        clockBorder.Loaded += delegate
        {
            ApplyAlign(fit);
            Update();
        };

        Update();
        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += delegate { Update(); };
        timer.Start();

        return BuildButton(border, textBox);
    }

    void ApplyAlign(Viewbox fit)
    {
        var alignment = clockBorder == null ? TextAlignment.Center : TextBlock.GetTextAlignment(clockBorder);
        if (alignment == TextAlignment.Left) fit.HorizontalAlignment = HorizontalAlignment.Left;
        else if (alignment == TextAlignment.Right) fit.HorizontalAlignment = HorizontalAlignment.Right;
        else fit.HorizontalAlignment = HorizontalAlignment.Center;
    }

    Control BuildBell()
    {
        var icon = new Grid();
        var bellIcon = StartList.GlyphText("\uE7E7");
        bellIcon.Classes.Add("clock-bell-icon");
        var bellBox = new Border();
        bellBox.Classes.Add("clock-bell");
        bellBox.Child = bellIcon;
        icon.Children.Add(bellBox);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Classes.Add("clock-bell-wrap");
        icon.Classes.Add(settings.BellPosition == "left" ? "bell-left" : "bell-right");

        AddBadge(icon, bellIcon, bellBox);
        return icon;
    }

    string[] FullLines(DateTime now)
    {
        var value = ClockPattern.Full(settings, now);
        if (vertical) value = value.Replace("  ", "\n");
        return value.Split('\n');
    }

    static TextBlock AddPart(StackPanel parts, string[] classes, bool first)
    {
        var text = new TextBlock();
        var border = new Border();
        foreach (var name in classes) border.Classes.Add(name);
        border.Child = text;
        border.VerticalAlignment = VerticalAlignment.Center;
        if (first) parts.Children.Insert(0, border);
        else parts.Children.Add(border);
        return text;
    }

    void Update()
    {
        var now = DateTime.Now;
        if (time != null) SetFixed(time, ClockPattern.Time(settings, now));
        if (date != null) SetFixed(date, ClockPattern.Date(settings, now));
        if (lines != null)
        {
            var values = FullLines(now);
            for (var i = 0; i < lines.Length; i++)
                SetFixed(lines[i], i < values.Length ? values[i] : "");
        }
    }

    void SetFixed(TextBlock block, string value)
    {
        block.Text = value;
        var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
        var fontSize = block.FontSize;
        var pattern = string.Create(value.Length, value, static (span, text) =>
        {
            for (var i = 0; i < text.Length; i++)
                span[i] = char.IsAsciiDigit(text[i]) ? '0' : text[i];
        });
        var key = (pattern, typeface, fontSize);
        if (measured.TryGetValue(block, out var previous) && previous.Equals(key)) return;
        measured[block] = key;
        var widest = 0d;
        for (var d = '0'; d <= '9'; d++)
        {
            var sample = pattern.Replace('0', d);
            var ft = new FormattedText(sample, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, fontSize, Brushes.Black);
            widest = Math.Max(widest, ft.WidthIncludingTrailingWhitespace);
        }
        widest = Math.Ceiling(widest) + 1;
        if (widest > block.MinWidth) block.MinWidth = widest;
    }

    public override void Dispose()
    {
        if (timer != null) timer.Stop();
        base.Dispose();
    }
}