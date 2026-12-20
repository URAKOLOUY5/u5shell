using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;

namespace u5shell;

public class DevicesIndicator
{
    ScreenInfo screen;
    string edge;
    ShellBox button = new ShellBox();
    Action changed;
    bool pressed;

    public Control Element;

    public DevicesIndicator(ScreenInfo screen, string edge, int gap)
    {
        this.screen = screen;
        this.edge = edge;

        button.Classes.Add("tray-icon");
        button.Classes.Add("devices");
        var box = new Grid();
        box.Bind(Layoutable.WidthProperty, box.GetObservable(TextElement.FontSizeProperty));
        box.Bind(Layoutable.HeightProperty, box.GetObservable(TextElement.FontSizeProperty));
        box.VerticalAlignment = VerticalAlignment.Center;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(StartList.GlyphText("drive-removable-media"));
        var inner = new Border();
        inner.Classes.Add("tray-glyph");
        inner.Background = ScrollArea.Touchable;
        inner.Child = box;
        button.Child = inner;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        ToolTip.SetTip(button, Locale.Get("devices.remove"));

        var half = gap / 2.0;
        var wrapper = new Border();
        wrapper.Child = button;
        wrapper.VerticalAlignment = VerticalAlignment.Stretch;
        wrapper.Margin = PanelSettings.IsVertical(edge) ? new Thickness(0, half, 0, half) : new Thickness(half, 0, half, 0);
        Element = wrapper;

        button.PointerPressed += delegate { pressed = true; };
        button.PointerExited += delegate { pressed = false; };
        button.PointerReleased += OnUp;

        changed = Show;
        DeviceHost.Changed += changed;
        Show();
    }

    void Show()
    {
        Element.IsVisible = DeviceHost.Drives.Count > 0;
    }

    // Both mouse buttons open the drive list
    void OnUp(object sender, PointerReleasedEventArgs e)
    {
        // Stop the panel from closing the flyout on this click
        e.Handled = true;
        if (!pressed) return;
        var top = TopLevel.GetTopLevel(button);
        if (top == null) return;
        pressed = false;
        var r = PanelInput.ButtonRect(button, top as PanelWindow);

        FlyoutManager.Close();
        PopupMenu.CloseOpen();

        var entries = new List<MenuEntry>();
        foreach (var drive in DeviceHost.Drives)
        {
            var target = drive;
            entries.Add(new MenuEntry(Locale.Format("devices.eject", drive.Name), delegate { DeviceHost.Eject(target); }, "media-eject"));
        }
        new PopupMenu(entries).ShowAt(r, edge, screen);
    }

    public void Dispose()
    {
        DeviceHost.Changed -= changed;
    }
}