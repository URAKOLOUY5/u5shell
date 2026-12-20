using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class PanelWindow : Window
{
    ScreenInfo screen;
    int index;
    PanelSettings settings;
    WidgetRow row;
    string placedEdge = "";
    List<Widget> widgets = new List<Widget>();
    ShellBox panelBorder;
    ShellBox mover;
    Border slideHost;
    IntPtr hwnd = IntPtr.Zero;
    uint callback;
    double thicknessDip = 40;
    Thickness margin;
    double scale = 1;
    bool ownsWorkArea;
    Action shellChanged;
    DispatcherTimer barWatch;
    bool registered;
    RECT expectedWork;
    bool hasExpected;
    static Dictionary<string, RECT> originalWork = new Dictionary<string, RECT>();
    Win32Properties.CustomWndProcHookCallback hook;
    Win32Properties.CustomWndProcHookCallback focusHook;
    Win32Properties.CustomWindowStylesCallback styles;
    Action fullscreenChanged;
    Action maximizedChanged;
    bool maximized;
    bool behind;
    int slideVersion;
    static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
    Thickness hitInset;

    public PanelWindow(ScreenInfo screen, int index, PanelSettings settings, ShellConfig config)
    {
        WindowTheme.Attach(this, "panel");
        this.screen = screen;
        this.index = index;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        scale = screen.Scaling;

        panelBorder = new ShellBox();
        panelBorder.Classes.Add("panel");
        panelBorder.Classes.Add("screen-" + (index + 1));
        panelBorder.Classes.Add("edge-" + settings.Edge);
        if (screen.Primary) panelBorder.Classes.Add("primary");
        margin = new Thickness(0);

        mover = new ShellBox();
        mover.Classes.Add("panel-mover");
        mover.Child = panelBorder;
        slideHost = new Border();
        slideHost.Classes.Add("panel-host");
        slideHost.Classes.Add("edge-" + settings.Edge);
        slideHost.ClipToBounds = true;
        slideHost.Child = mover;
        Content = slideHost;

        styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_NOACTIVATE | (uint)Native.WS_EX_TOOLWINDOW); };
        Win32Properties.AddWindowStylesCallback(this, styles);
        hook = delegate(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == callback && wParam.ToInt64() == Native.ABN_POSCHANGED) PlacePanel();
            if (msg == Native.WM_WINDOWPOSCHANGING)
            {
                var menu = TrayMenus.Lowest();
                var pos = (Native.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Native.WINDOWPOS));
                if (menu != IntPtr.Zero && (pos.flags & Native.SWP_NOZORDER) == 0)
                {
                    pos.hwndInsertAfter = menu;
                    Marshal.StructureToPtr(pos, lParam, false);
                }
            }
            return IntPtr.Zero;
        };
        Win32Window.AddHook(this, hook);

        PreviewPointerUp();
        Opened += OnOpened;
        Closed += OnClosed;
        Apply(settings, config);
        if (PanelSettings.IsVertical(settings.Edge)) Width = thicknessDip;
        else Height = thicknessDip;
        Position = new PixelPoint(screen.Left, screen.Top);
    }

    void PreviewPointerUp()
    {
        AddHandler(PointerReleasedEvent, delegate(object sender, PointerReleasedEventArgs e) { PopupMenu.CloseOpen(); }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PointerReleased += delegate
        {
            FlyoutManager.Close();
            Runner.Close();
        };
    }

    public void Apply(PanelSettings next, ShellConfig config)
    {
        var edgeChanged = panelBorder == null || settings == null || next.Edge != settings.Edge;
        settings = next;
        if (edgeChanged)
        {
            var oldClass = "edge-" + placedEdge;
            if (placedEdge.Length > 0) { panelBorder.Classes.Remove(oldClass); slideHost.Classes.Remove(oldClass); }
            panelBorder.Classes.Add("edge-" + settings.Edge);
            slideHost.Classes.Add("edge-" + settings.Edge);
        }
        if (NodeMaximized()) panelBorder.Classes.Set("maximized", true);
        MeasureStyle();

        var old = widgets;
        var unused = new List<Widget>(old);
        var kept = new List<Widget>();
        foreach (var name in settings.Widgets)
        {
            var signature = WidgetFactory.Signature(name, config, index, screen, settings.Widgets);
            var same = edgeChanged ? null : unused.Find(delegate(Widget w) { return w.Name == name && w.Signature == signature; });
            if (same != null) unused.Remove(same);
            kept.Add(same);
        }
        foreach (var w in unused)
            w.Dispose();

        widgets = new List<Widget>();
        for (var i = 0; i < kept.Count; i++)
        {
            var widget = kept[i];
            if (widget == null)
            {
                var name = settings.Widgets[i];
                widget = WidgetFactory.Create(name, settings.Edge, config, index, screen, settings.Widgets);
                if (widget == null) continue;
                widget.Name = name;
                widget.Signature = WidgetFactory.Signature(name, config, index, screen, settings.Widgets);
                widget.Panel = this;
                widget.Element = widget.Build();
            }
            widget.Panel = this;
            widgets.Add(widget);
        }

        if (row == null || edgeChanged)
        {
            if (row != null) panelBorder.Child = null;
            row = new WidgetRow(PanelSettings.IsVertical(settings.Edge));
            panelBorder.Child = row;
        }
        foreach (var w in unused)
            row.Children.Remove(w.Element);
        for (var i = 0; i < widgets.Count; i++)
        {
            if (i < row.Children.Count && row.Children[i] == widgets[i].Element) continue;
            row.Children.Remove(widgets[i].Element);
            row.Insert(i, widgets[i].Element, widgets[i].Mode);
        }

        if (hwnd != IntPtr.Zero) PlacePanel();
    }

    bool NodeMaximized()
    {
        return maximized;
    }

    void MeasureStyle()
    {
        panelBorder.Transitions = null;
        var held = panelBorder.Classes.Contains("maximized");
        if (held) panelBorder.Classes.Set("maximized", false);
        panelBorder.ClearValue(Layoutable.HeightProperty);
        panelBorder.ClearValue(Layoutable.WidthProperty);
        //  Theme reload positions the panel before the next layout pass
        panelBorder.ApplyStyling();
        var thickness = panelBorder.Height;
        if (double.IsNaN(thickness) || thickness <= 0) thickness = 40;
        thicknessDip = thickness;
        margin = panelBorder.Margin;
        placedEdge = settings.Edge;
        if (held) panelBorder.Classes.Set("maximized", true);
        panelBorder.Width = double.NaN;
        panelBorder.Height = double.NaN;
        panelBorder.ClearValue(TransitionsProperty);
        RefreshHitInset();
    }

    void RefreshHitInset()
    {
        var pad = panelBorder.Padding;
        var border = panelBorder.BorderThickness;
        var m = panelBorder.Margin;
        hitInset = new Thickness(m.Left + pad.Left + border.Left, m.Top + pad.Top + border.Top, m.Right + pad.Right + border.Right, m.Bottom + pad.Bottom + border.Bottom);
    }

    void FollowMaximized()
    {
        var on = MaximizedWindows.On(screen);
        if (on == maximized) return;
        maximized = on;
        panelBorder.Classes.Set("maximized", on);
        panelBorder.Width = double.NaN;
        panelBorder.Height = double.NaN;
        RefreshHitInset();
        foreach (var w in widgets)
            w.Restyle();
    }

    void OnOpened(object sender, EventArgs e)
    {
        hwnd = Win32Window.Handle(this);
        focusHook = Native.RefuseFocus(this);
        scale = screen.Scaling;
        MeasureStyle();
        shellChanged = delegate
        {
            registered = false;
            Dispatcher.UIThread.Post(delegate { PlacePanel(); });
        };
        TrayHost.Instance.ShellChanged += shellChanged;
        TrayMenus.Shown += StayBelowMenu;
        fullscreenChanged = delegate { Dispatcher.UIThread.Post(delegate { FollowFullscreen(); }); };
        Fullscreen.Changed += fullscreenChanged;
        Fullscreen.Start();
        maximizedChanged = delegate { Dispatcher.UIThread.Post(delegate { FollowMaximized(); }); };
        MaximizedWindows.Changed += maximizedChanged;
        MaximizedWindows.Start();
        FollowMaximized();
        barWatch = new DispatcherTimer();
        barWatch.Interval = TimeSpan.FromMilliseconds(1500);
        barWatch.Tick += delegate { WatchBar(); };
        barWatch.Start();
        callback = Native.RegisterWindowMessage("u5shell_AppBar");
        PlacePanel();
    }

    void OnClosed(object sender, EventArgs e)
    {
        if (barWatch != null) barWatch.Stop();
        if (shellChanged != null) TrayHost.Instance.ShellChanged -= shellChanged;
        TrayMenus.Shown -= StayBelowMenu;
        if (fullscreenChanged != null) Fullscreen.Changed -= fullscreenChanged;
        if (maximizedChanged != null) MaximizedWindows.Changed -= maximizedChanged;
        RestoreWorkArea();
        foreach (var w in widgets)
            w.Dispose();
        if (hwnd != IntPtr.Zero && registered) TrayHost.Instance.WithExplorerTray(delegate { Native.AppBarRemove(hwnd); });
        Win32Window.RemoveHook(this, hook);
        if (focusHook != null) Win32Window.RemoveHook(this, focusHook);
        Win32Properties.RemoveWindowStylesCallback(this, styles);
    }

    void FollowFullscreen()
    {
        if (hwnd == IntPtr.Zero) return;
        var over = Fullscreen.Over(screen);
        if (over != IntPtr.Zero)
        {
            if (behind) return;
            behind = true;
            Slide(true, delegate
            {
                if (!behind || hwnd == IntPtr.Zero) return;
                var current = Fullscreen.Over(screen);
                if (current == IntPtr.Zero) return;
                Native.SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                Native.SetWindowPos(hwnd, current, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            });
        }
        else if (behind)
        {
            behind = false;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Slide(false, null);
        }
    }

    void Slide(bool outOfSight, Action done)
    {
        slideVersion++;
        var version = slideVersion;
        mover.Classes.Set("out", outOfSight);
        var ms = MaxTransitionMs(mover);
        if (ms <= 0)
        {
            if (done != null) done();
            return;
        }
        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms + 30);
        timer.Tick += delegate
        {
            timer.Stop();
            if (version != slideVersion) return;
            if (done != null) done();
        };
        timer.Start();
    }

    static double MaxTransitionMs(Control control)
    {
        var transitions = control.Transitions;
        if (transitions == null) return 0;
        double max = 0;
        foreach (var t in transitions)
        {
            var b = t as Avalonia.Animation.TransitionBase;
            if (b == null) continue;
            var ms = b.Duration.TotalMilliseconds + b.Delay.TotalMilliseconds;
            if (ms > max) max = ms;
        }
        return max;
    }

    void StayBelowMenu()
    {
        var menu = TrayMenus.Lowest();
        if (menu != IntPtr.Zero) Native.SetWindowPos(hwnd, menu, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    public Thickness HitInset
    {
        get { return hitInset; }
    }

    public RECT PanelRect()
    {
        var r = new RECT();
        if (hwnd != IntPtr.Zero) Native.GetWindowRect(hwnd, out r);
        return r;
    }

    public RECT ShownRect(Control element)
    {
        RECT wr;
        Native.GetWindowRect(hwnd, out wr);
        var start = element.TranslatePoint(new Point(0, 0), this) ?? new Point(0, 0);
        var end = element.TranslatePoint(new Point(element.Bounds.Width, element.Bounds.Height), this) ?? new Point(0, 0);
        if (mover.Classes.Contains("out"))
        {
            if (settings.Edge == "bottom") { start = new Point(start.X, start.Y - slideHost.Bounds.Height); end = new Point(end.X, end.Y - slideHost.Bounds.Height); }
            else if (settings.Edge == "top") { start = new Point(start.X, start.Y + slideHost.Bounds.Height); end = new Point(end.X, end.Y + slideHost.Bounds.Height); }
            else if (settings.Edge == "left") { start = new Point(start.X + slideHost.Bounds.Width, start.Y); end = new Point(end.X + slideHost.Bounds.Width, end.Y); }
            else if (settings.Edge == "right") { start = new Point(start.X - slideHost.Bounds.Width, start.Y); end = new Point(end.X - slideHost.Bounds.Width, end.Y); }
        }
        var r = new RECT();
        r.left = wr.left + (int)Math.Round(start.X * scale);
        r.top = wr.top + (int)Math.Round(start.Y * scale);
        r.right = wr.left + (int)Math.Round(end.X * scale);
        r.bottom = wr.top + (int)Math.Round(end.Y * scale);
        return r;
    }

    public void RevealForStart()
    {
        if (hwnd == IntPtr.Zero) return;
        slideVersion++;
        behind = false;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        mover.Classes.Add("instant");
        mover.Classes.Set("out", false);
        mover.Classes.Remove("instant");
    }

    public void StartClosed()
    {
        if (hwnd == IntPtr.Zero) return;
        FollowFullscreen();
    }

    void PlacePanel()
    {
        if (hwnd == IntPtr.Zero) return;
        scale = screen.Scaling;
        var monitor = new RECT();
        monitor.left = screen.Left;
        monitor.top = screen.Top;
        monitor.right = screen.Right;
        monitor.bottom = screen.Bottom;

        var around = PanelSettings.IsVertical(settings.Edge) ? margin.Left + margin.Right : margin.Top + margin.Bottom;
        var thickness = (int)Math.Ceiling((thicknessDip + around) * scale);
        var edge = Native.ABE_TOP;
        if (settings.Edge == "bottom") edge = Native.ABE_BOTTOM;
        else if (settings.Edge == "left") edge = Native.ABE_LEFT;
        else if (settings.Edge == "right") edge = Native.ABE_RIGHT;
        var rc = new RECT();
        var placed = false;
        if (TrayHost.Instance.ExplorerRunning)
            placed = TrayHost.Instance.WithExplorerTray(delegate
            {
                if (!registered)
                {
                    Native.AppBarNew(hwnd, callback);
                    registered = true;
                }
                rc = Native.AppBarSetPos(hwnd, edge, monitor, thickness);
            });

        if (placed)
            ReleaseWorkArea();
        else
        {
            if (registered && TrayHost.Instance.ExplorerRunning) TrayHost.Instance.WithExplorerTray(delegate { Native.AppBarRemove(hwnd); });
            registered = false;
            rc = Native.EdgeRect(monitor, edge, thickness);
        }
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, rc.left, rc.top, rc.right - rc.left, rc.bottom - rc.top, Native.SWP_NOACTIVATE | (behind ? Native.SWP_NOZORDER : 0));
        if (!placed) SetOwnWorkArea(rc);
    }

    void WatchBar()
    {
        if (hasExpected)
        {
            var monitor = new RECT();
            monitor.left = screen.Left;
            monitor.top = screen.Top;
            monitor.right = screen.Right;
            monitor.bottom = screen.Bottom;
            KeepWorkArea(monitor, expectedWork);
        }
        if (registered != ExplorerShell.HasTaskbar()) PlacePanel();
    }

    static void KeepWorkArea(RECT monitor, RECT work)
    {
        var current = Native.GetWorkArea(monitor);
        if (current.top != work.top || current.bottom != work.bottom || current.left != work.left || current.right != work.right) Native.SetWorkArea(work);
    }

    void SetOwnWorkArea(RECT rc)
    {
        var key = screen.DeviceName;
        if (!originalWork.ContainsKey(key))
        {
            var original = new RECT();
            original.left = screen.WorkLeft;
            original.top = screen.WorkTop;
            original.right = screen.WorkRight;
            original.bottom = screen.WorkBottom;
            originalWork[key] = original;
        }
        var work = new RECT();
        work.left = screen.Left;
        work.top = screen.Top;
        work.right = screen.Right;
        work.bottom = screen.Bottom;
        if (settings.Edge == "bottom") work.bottom = rc.top;
        else if (settings.Edge == "left") work.left = rc.right;
        else if (settings.Edge == "right") work.right = rc.left;
        else work.top = rc.bottom;
        var monitor = new RECT();
        monitor.left = screen.Left;
        monitor.top = screen.Top;
        monitor.right = screen.Right;
        monitor.bottom = screen.Bottom;
        KeepWorkArea(monitor, work);
        expectedWork = work;
        hasExpected = true;
        ownsWorkArea = true;
    }

    void ReleaseWorkArea()
    {
        ownsWorkArea = false;
        hasExpected = false;
        originalWork.Remove(screen.DeviceName);
    }

    void RestoreWorkArea()
    {
        if (!ownsWorkArea) return;
        ownsWorkArea = false;
        hasExpected = false;
        RECT original;
        if (originalWork.TryGetValue(screen.DeviceName, out original))
        {
            Native.SetWorkArea(original);
            originalWork.Remove(screen.DeviceName);
        }
    }
}