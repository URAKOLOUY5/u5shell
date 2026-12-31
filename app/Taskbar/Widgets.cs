using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace u5shell;

public static class PanelInput
{
    public static RECT ButtonRect(Control button, PanelWindow panel)
    {
        if (panel != null) return panel.ShownRect(button);
        var start = button.PointToScreen(default);
        var end = button.PointToScreen(new Point(button.Bounds.Width, button.Bounds.Height));
        return new RECT { left = start.X, top = start.Y, right = end.X, bottom = end.Y };
    }

    public static void Extend(Border hit, Border root, string edge, Thickness inset)
    {
        var margin = root.Margin;
        var area = new Thickness(0);
        var pad = new Thickness(0);
        if (edge == "bottom")
        {
            area = new Thickness(margin.Left, 0, margin.Right, -inset.Bottom);
            pad = new Thickness(0, 0, 0, inset.Bottom);
            root.Margin = new Thickness(0, margin.Top, 0, margin.Bottom);
        }
        else if (edge == "top")
        {
            area = new Thickness(margin.Left, -inset.Top, margin.Right, 0);
            pad = new Thickness(0, inset.Top, 0, 0);
            root.Margin = new Thickness(0, margin.Top, 0, margin.Bottom);
        }
        else if (edge == "left")
        {
            area = new Thickness(-inset.Left, margin.Top, 0, margin.Bottom);
            pad = new Thickness(inset.Left, 0, 0, 0);
            root.Margin = new Thickness(margin.Left, 0, margin.Right, 0);
        }
        else if (edge == "right")
        {
            area = new Thickness(0, margin.Top, -inset.Right, margin.Bottom);
            pad = new Thickness(0, 0, inset.Right, 0);
            root.Margin = new Thickness(margin.Left, 0, margin.Right, 0);
        }
        hit.Margin = area;
        hit.Padding = pad;
    }
}

public abstract class Widget
{
    public RowMode Mode = RowMode.Fixed;
    public string Name;
    public string Signature;
    public PanelWindow Panel;
    public Control Element;

    public abstract Control Build();

    public virtual void Restyle()
    {
    }

    public virtual void Dispose()
    {
    }
}

public class SpacerWidget : Widget
{
    public SpacerWidget()
    {
        Mode = RowMode.Fill;
    }

    public override Control Build()
    {
        return new Border();
    }
}

public class ShowDesktopWidget : Widget
{
    Action changed;
    IDisposable hover;

    void CancelPeek()
    {
        hover?.Dispose();
        hover = null;
        ShowDesktop.Peek(false);
    }

    public override Control Build()
    {
        var button = new ShellBox();
        button.Classes.Add("widget");
        button.Classes.Add("showdesktop");
        ToolTip.SetTip(button, Locale.Get("tasks.show-desktop"));
        button.PointerEntered += delegate
        {
            hover?.Dispose();
            hover = DispatcherTimer.RunOnce(delegate
            {
                if (button.IsPointerOver) ShowDesktop.Peek(true);
            }, TimeSpan.FromMilliseconds(120));
        };
        button.PointerExited += delegate { CancelPeek(); };
        button.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            hover?.Dispose();
            hover = null;
            ShowDesktop.Toggle();
        };
        changed = delegate
        {
            button.Classes.Set("shown", ShowDesktop.Shown);
        };
        ShowDesktop.Changed += changed;
        changed();
        return button;
    }

    public override void Dispose()
    {
        CancelPeek();
        if (changed != null) ShowDesktop.Changed -= changed;
    }
}

public static class WidgetFactory
{
    public static Action<string> Log;

    public static string Signature(string name, ShellConfig config, int index, ScreenInfo screen, List<string> all)
    {
        if (name == "notifications") return config.Signature("clock", index, screen);
        if (name == "clock") return config.Signature("clock", index, screen) + all.Contains("notifications");
        return config.Signature(name, index, screen);
    }

    public static Widget Create(string name, string edge, ShellConfig config, int index, ScreenInfo screen, List<string> all)
    {
        if (name == "notifications") return new NotificationsWidget(config.Clock(index, screen), screen, edge);
        if (name == "spacer") return new SpacerWidget();
        if (name == "showdesktop") return new ShowDesktopWidget();
        if (name == "start") return new StartWidget(config.Start(index, screen), screen, edge);
        if (name == "tasks") return new TasksWidget(config.Tasks(index, screen), screen, edge);
        if (name == "tray") return new TrayWidget(config.Tray(index, screen), screen, edge);
        if (name == "clock") return new ClockWidget(config.Clock(index, screen), screen, edge, all.Contains("notifications"));
        if (Log != null) Log("unknown widget '" + name + "'");
        return null;
    }
}
