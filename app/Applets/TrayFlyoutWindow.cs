using System;
using Avalonia.Controls;
using Avalonia.Threading;

namespace u5shell;

public abstract class TrayFlyoutWindow : FlyoutWindow
{
    readonly ShellBox button;
    readonly ShellBox root = new();
    RECT anchor;
    string anchorEdge;

    protected TrayFlyoutWindow(ScreenInfo screen, ShellBox button, bool glass = false) : base(screen, glass)
    {
        this.button = button;
        Closed += delegate { if (!leaving) button.Classes.Set("open", false); };
    }

    protected void BuildBody(string name, Control header, Control content)
    {
        WindowTheme.Attach(this, name);
        root.Classes.Add(name + "-menu");
        var stack = new DockPanel();
        stack.Classes.Add(name + "-body");
        DockPanel.SetDock(header, Dock.Top);
        stack.Children.Add(header);
        stack.Children.Add(content);
        root.Child = stack;
        Content = root;
    }

    public override void ShowAt(RECT button, RECT panel, string edge)
    {
        this.button.Classes.Set("open", true);
        anchor = PopupMenu.Against(button, panel, edge);
        CssMotion.Place(root);
        ShowWindow();
        LoadRows();
        anchorEdge = edge;
        Place();
        TakeFocus(opening: true);
        CssMotion.Open(root, () => IsOpen, null);
    }

    protected abstract void LoadRows();

    protected void Poll(TimeSpan interval, Action refresh)
    {
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += delegate { if (IsOpen) refresh(); };
        Closed += delegate { timer.Stop(); };
        timer.Start();
    }

    protected void Place()
    {
        if (anchorEdge == null) return;
        UpdateLayout();
        var w = (int)Math.Ceiling(ClientSize.Width * scale);
        var h = (int)Math.Ceiling(ClientSize.Height * scale);
        var r = PopupMenu.Beside(anchor, anchorEdge, w, h, screen);
        MoveTo(r.left, r.top);
    }

    public override void Dismiss()
    {
        if (!IsOpen) return;
        leaving = true;
        button.Classes.Set("open", false);
        CssMotion.Exit(root, delegate
        {
            if (!closing) Close();
        });
    }
}
