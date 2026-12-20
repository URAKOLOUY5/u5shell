using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace u5shell;

public class ScrollArea
{
    public static readonly IBrush Touchable = new ImmutableSolidColorBrush(Color.FromArgb(1, 0, 0, 0));

    public Grid Root = new Grid();
    public ScrollViewer View = new ScrollViewer();

    Border track = new Border();
    ShellBox thumb = new ShellBox();
    // Grab point inside the thumb
    double grip;
    bool dragging;

    public ScrollArea(Control content, string thumbClass)
    {
        View.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        View.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        View.Focusable = false;
        View.Content = content;
        View.ScrollChanged += delegate { PlaceThumb(); };
        Root.Children.Add(View);
        Root.Children.Add(track);

        thumb.Classes.Add(thumbClass);
        thumb.IsHitTestVisible = false;
        thumb.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        thumb.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        track.Child = thumb;
        track.Classes.Add("scroll-track");
        track.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        track.Background = Touchable;

        track.PointerEntered += delegate { RestyleThumb(true); };
        track.PointerExited += delegate { RestyleThumb(dragging); };
        track.PointerCaptureLost += delegate { dragging = false; RestyleThumb(track.IsPointerOver); };
        track.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(track).Properties.IsLeftButtonPressed) return;
            Grab(e.GetPosition(track).Y);
            dragging = true;
            e.Pointer.Capture(track);
        };
        track.PointerMoved += delegate(object sender, PointerEventArgs e)
        {
            if (dragging) DragThumb(e.GetPosition(track).Y);
        };
        track.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            dragging = false;
            e.Pointer.Capture(null);
        };
        track.PointerWheelChanged += delegate(object sender, PointerWheelEventArgs e)
        {
            View.Offset = new Vector(View.Offset.X, Math.Max(0, Math.Min(View.ScrollBarMaximum.Y, View.Offset.Y - e.Delta.Y * 120)));
            e.Handled = true;
        };
    }

    void RestyleThumb(bool hover)
    {
        thumb.SetPseudo(":pointerover", hover);
        PlaceThumb();
    }

    void PlaceThumb()
    {
        var viewport = View.Viewport.Height;
        var extent = View.Extent.Height;
        var maximum = View.ScrollBarMaximum.Y;
        var scrolls = maximum > 0 && extent > 0;
        track.IsVisible = scrolls;
        if (!scrolls) return;
        thumb.Height = Math.Max(20, viewport * viewport / extent);
        thumb.Margin = new Thickness(0, (viewport - thumb.Height) * View.Offset.Y / maximum, 0, 0);
    }

    void Grab(double y)
    {
        grip = y - thumb.Margin.Top;
        if (grip >= 0 && grip <= thumb.Height) return;
        grip = thumb.Height / 2;
        DragThumb(y);
    }

    void DragThumb(double y)
    {
        var room = View.Viewport.Height - thumb.Height;
        if (room > 0) View.Offset = new Vector(View.Offset.X, Math.Max(0, Math.Min(View.ScrollBarMaximum.Y, (y - grip) / room * View.ScrollBarMaximum.Y)));
    }
}