using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public class TrayWidget : Widget
{
    TraySettings settings;
    StackPanel panel;
    Border host;
    Action changed;
    string edge;
    Control keyboard;
    DispatcherTimer keyboardTimer;
    AudioIndicator audio;
    NetworkIndicator network;
    DevicesIndicator devices;
    ScreenInfo screen;

    public TrayWidget(TraySettings settings, ScreenInfo screen, string edge)
    {
        this.screen = screen;
        this.edge = edge;
        this.settings = settings;
    }

    public override Control Build()
    {
        panel = new StackPanel();
        panel.Orientation = PanelSettings.IsVertical(edge) ? Orientation.Vertical : Orientation.Horizontal;

        host = new Border();
        host.Classes.Add("widget");
        host.Classes.Add("tray");
        host.Child = panel;
        host.VerticalAlignment = VerticalAlignment.Stretch;

        changed = delegate { Rebuild(); };
        TrayHost.Instance.Changed += changed;
        Rebuild();
        return host;
    }

    bool Allowed(TrayIcon icon)
    {
        if (icon.Hidden && !settings.ShowHidden) return false;
        if (icon.Image == null) return false;

        if (settings.Only.Count > 0)
        {
            var found = false;
            foreach (var p in settings.Only)
                if (Matches(icon, p)) found = true;
            if (!found) return false;
        }

        foreach (var p in settings.Hide)
            if (Matches(icon, p)) return false;
        return true;
    }

    static bool Matches(TrayIcon icon, string pattern)
    {
        if (pattern == "*") return true;
        if (icon.Process == pattern || icon.Process + ".exe" == pattern) return true;
        return icon.Tip.ToLowerInvariant().Contains(pattern);
    }

    class Shown
    {
        public Control Root;
        public ShellBox Button;
        public Image Image;
    }

    Dictionary<TrayIcon, Shown> shown = new Dictionary<TrayIcon, Shown>();

    //Tray updates are frequent. Touch only the changed icon
    void Rebuild()
    {
        if (keyboard == null)
        {
            keyboard = KeyboardIndicator.Build(settings.Gap, edge, delegate(DispatcherTimer t) { keyboardTimer = t; });
            panel.Children.Add(keyboard);
            //  App icons go between the keyboard and these items
            if (settings.Devices)
            {
                devices = new DevicesIndicator(screen, edge, settings.Gap);
                panel.Children.Add(devices.Element);
            }
            if (settings.Network)
            {
                network = new NetworkIndicator(screen, edge, settings.Gap);
                panel.Children.Add(network.Element);
            }
            if (settings.Volume)
            {
                audio = new AudioIndicator(screen, edge, settings.Gap);
                panel.Children.Add(audio.Element);
            }
        }

        var icons = TrayHost.Instance.Icons.FindAll(Allowed);
        foreach (var old in new List<TrayIcon>(shown.Keys))
        {
            if (icons.Contains(old)) continue;
            panel.Children.Remove(shown[old].Root);
            shown.Remove(old);
        }

        // Keyboard comes first
        var place = 1;
        foreach (var icon in icons)
        {
            Shown s;
            if (!shown.TryGetValue(icon, out s))
            {
                s = BuildIcon(icon);
                shown[icon] = s;
                panel.Children.Insert(place, s.Root);
            }
            place++;
            if (s.Image.Source != icon.Image) s.Image.Source = icon.Image;
            var tip = icon.Tip.Length > 0 ? icon.Tip : icon.Process;
            var oldTip = ToolTip.GetTip(s.Button) as string;
            if (!tip.Equals(oldTip)) ToolTip.SetTip(s.Button, tip);
        }
    }

    Shown BuildIcon(TrayIcon icon)
    {
        var image = new Image();
        image.Bind(Layoutable.WidthProperty, image.GetObservable(TextElement.FontSizeProperty));
        image.Bind(Layoutable.HeightProperty, image.GetObservable(TextElement.FontSizeProperty));
        image.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);

        var glyph = new Border();
        glyph.Classes.Add("tray-glyph");
        glyph.Background = ScrollArea.Touchable;
        glyph.Child = image;
        var border = new ShellBox();
        border.Classes.Add("tray-icon");
        border.Child = glyph;
        border.VerticalAlignment = VerticalAlignment.Stretch;

        var target = icon;
        border.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            var button = "left";
            if (e.InitialPressMouseButton == MouseButton.Right) button = "right";
            else if (e.InitialPressMouseButton == MouseButton.Middle) button = "middle";
            var top = TopLevel.GetTopLevel(border);
            if (top == null) return;
            RECT wr;
            Native.GetWindowRect(Win32Window.Handle(top), out wr);
            var start = border.TranslatePoint(new Point(0, 0), top) ?? new Point(0, 0);
            var end = border.TranslatePoint(new Point(border.Bounds.Width, border.Bounds.Height), top) ?? new Point(0, 0);
            var scale = top.RenderScaling;
            var x = (int)Math.Round(wr.left + (start.X + end.X) / 2 * scale);
            var y = (int)Math.Round(wr.top + start.Y * scale);
            if (edge == "top") y = (int)Math.Round(wr.top + end.Y * scale);
            else if (edge == "left") x = (int)Math.Round(wr.left + end.X * scale);
            else if (edge == "right") x = (int)Math.Round(wr.left + start.X * scale);
            TrayHost.Instance.Click(target, button, false, x, y);
        };

        // Put the margin on the unstyled wrapper
        var half = settings.Gap / 2.0;
        var wrapper = new Border();
        wrapper.VerticalAlignment = VerticalAlignment.Stretch;
        wrapper.Margin = PanelSettings.IsVertical(edge) ? new Thickness(0, half, 0, half) : new Thickness(half, 0, half, 0);
        wrapper.Child = border;
        return new Shown { Root = wrapper, Button = border, Image = image };
    }

    public override void Dispose()
    {
        if (changed != null) TrayHost.Instance.Changed -= changed;
        if (keyboardTimer != null) keyboardTimer.Stop();
        if (audio != null) audio.Dispose();
        if (network != null) network.Dispose();
        if (devices != null) devices.Dispose();
    }
}