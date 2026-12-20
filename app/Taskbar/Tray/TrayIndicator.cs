using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace u5shell;

public abstract class TrayIndicator
{
    protected readonly ScreenInfo screen;
    readonly string edge;
    protected readonly ShellBox button = new();
    protected readonly Grid box = new();
    protected readonly IconView glyph = StartList.GlyphText("");
    bool pressed;

    public Control Element { get; }

    protected TrayIndicator(string name, ScreenInfo screen, string edge, int gap)
    {
        this.screen = screen;
        this.edge = edge;
        button.Classes.Add("tray-icon");
        button.Classes.Add(name);
        box.VerticalAlignment = VerticalAlignment.Center;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(glyph);
        var inner = new Border { Background = ScrollArea.Touchable, Child = box };
        inner.Classes.Add("tray-glyph");
        button.Child = inner;
        button.VerticalAlignment = VerticalAlignment.Stretch;

        var half = gap / 2.0;
        Element = new Border
        {
            Child = button,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = PanelSettings.IsVertical(edge) ? new Thickness(0, half, 0, half) : new Thickness(half, 0, half, 0)
        };

        button.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            pressed = e.GetCurrentPoint(button).Properties.IsLeftButtonPressed && !FlyoutManager.CloseOnPress(this);
        };
        button.PointerExited += delegate { pressed = false; };
        button.PointerReleased += OnUp;
    }

    protected abstract TrayFlyoutWindow CreateMenu();
    protected abstract List<MenuEntry> ContextEntries();
    protected virtual void MiddleClick() { }

    void OnUp(object sender, PointerReleasedEventArgs e)
    {
        e.Handled = true;
        var which = e.InitialPressMouseButton;
        if (which == MouseButton.Middle)
        {
            MiddleClick();
            return;
        }
        var top = TopLevel.GetTopLevel(button);
        if (top == null) return;
        var panel = top as PanelWindow;
        var rect = PanelInput.ButtonRect(button, panel);
        if (which == MouseButton.Right)
        {
            FlyoutManager.Close();
            new PopupMenu(ContextEntries()).ShowAt(rect, edge, screen);
            return;
        }
        if (!pressed || which != MouseButton.Left) return;
        pressed = false;
        PopupMenu.CloseOpen();
        FlyoutManager.Toggle(this, CreateMenu, rect, panel?.PanelRect() ?? rect, edge);
    }

    public virtual void Dispose() => FlyoutManager.CloseOf(this);
}
