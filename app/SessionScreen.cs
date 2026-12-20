using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class SessionScreen
{
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

    // Most apps don't give a reason for blocking shutdown
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool ShutdownBlockReasonQuery(IntPtr h, StringBuilder reason, ref uint length);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);

    const uint WM_CLOSE = 0x10;
    // Give apps time to exit before showing the list
    const int QuietMs = 1500;
    const int MaxListed = 8;

    static SessionScreen open;

    SessionAction chosen;
    Func<List<WindowInfo>> apps;
    Action<WindowInfo> close;

    List<Window> windows = new List<Window>();
    Window main;
    IntPtr mainHandle;
    StackPanel content;

    class Choice
    {
        public ShellBox Box;
        public Action Run;
    }

    List<Choice> choices = new List<Choice>();
    int selected;

    DispatcherTimer timer;
    DateTime asked;
    Dictionary<IntPtr, IImage> icons = new Dictionary<IntPtr, IImage>();
    string listed;
    bool waiting;
    bool reading;
    bool closed;
    bool holdingEnter;

    public static void Show(SessionAction action, ScreenInfo screen)
    {
        Show(action, screen, delegate { return WindowList.Enumerate(); }, CloseApp);
    }

    // Tests can supply fake apps and a close handler
    public static void Show(SessionAction action, ScreenInfo screen, Func<List<WindowInfo>> apps,
        Action<WindowInfo> close)
    {
        CloseOpen();
        open = new SessionScreen();
        open.chosen = action;
        open.apps = apps;
        open.close = close;
        open.Build(screen);
    }

    public static void CloseOpen()
    {
        if (open != null) open.Dismiss();
    }

    static void CloseApp(WindowInfo w)
    {
        if (!ElevatedHelper.Close(w.Handle)) PostMessageW(w.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    static bool Down(int key)
    {
        return (GetAsyncKeyState(key) & 0x8000) != 0;
    }

    void Build(ScreenInfo screen)
    {
        foreach (var s in ScreenService.All)
        {
            var here = s.DeviceName == screen.DeviceName;
            var w = MakeWindow(s, here);
            if (here) main = w;
        }
        if (main == null)
        {
            Dismiss();
            return;
        }
        holdingEnter = Down(0x0D) || Down(0x20);
        ShowQuestion();
        mainHandle = Win32Window.Handle(main);
        SetForegroundWindow(mainHandle);
        ElevatedHelper.EnsureFocus(mainHandle);
    }

    Window MakeWindow(ScreenInfo screen, bool here)
    {
        var w = new Window();
        WindowTheme.Attach(w, "session");
        w.Title = Locale.Get("session.title");
        w.WindowDecorations = WindowDecorations.None;
        w.CanResize = false;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Topmost = true;
        w.Background = Brushes.Transparent;
        w.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Position = new PixelPoint(-20000, -20000);
        Win32Properties.CustomWindowStylesCallback styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW); };
        Win32Properties.AddWindowStylesCallback(w, styles);

        var root = new ShellBox();
        root.Classes.Add("session-screen");
        if (here) root.Classes.Add("primary");
        CssMotion.Place(root);
        w.Content = root;
        if (here)
        {
            content = new StackPanel();
            content.HorizontalAlignment = HorizontalAlignment.Center;
            content.VerticalAlignment = VerticalAlignment.Center;
            root.Child = content;
            w.AddHandler(InputElement.KeyDownEvent, new EventHandler<KeyEventArgs>(OnKey), RoutingStrategies.Tunnel);
            w.AddHandler(InputElement.KeyUpEvent, new EventHandler<KeyEventArgs>(OnKeyUp), RoutingStrategies.Tunnel);
            w.Deactivated += delegate { OnDeactivated(); };
        }
        // Click outside to cancel
        root.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left && e.Source == root && !waiting) Dismiss();
        };
        w.Closed += delegate
        {
            Win32Properties.RemoveWindowStylesCallback(w, styles);
            Dismiss();
        };

        windows.Add(w);
        w.Show();
        var hwnd = Win32Window.Handle(w);
        // Changing monitors can resize the window on a DPI change. Position it twice.
        for (var i = 0; i < 2; i++)
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, screen.Left, screen.Top, screen.Width, screen.Height, Native.SWP_NOACTIVATE);
        CssMotion.AfterDraw(w, delegate { if (!closed) CssMotion.Enter(root, null); });
        return w;
    }

    // Cancel on focus loss or Win until apps start closing
    void OnDeactivated()
    {
        Dispatcher.UIThread.Post(delegate
        {
            if (closed || waiting) return;
            foreach (var w in windows)
                if (w.IsActive) return;
            Dismiss();
        }, DispatcherPriority.Background);
    }

    ShellBox Box(string style, Control child)
    {
        var b = new ShellBox();
        b.Classes.Add(style);
        b.Child = child;
        b.HorizontalAlignment = HorizontalAlignment.Center;
        return b;
    }

    ShellBox Label(string style, string text)
    {
        var t = new TextBlock();
        t.Text = text;
        t.TextAlignment = TextAlignment.Center;
        t.TextWrapping = TextWrapping.Wrap;
        return Box(style, t);
    }

    void ShowQuestion()
    {
        content.Children.Clear();
        content.Children.Add(Label("session-title", Locale.Format("session.confirm", chosen.Name)));
        content.Children.Add(Label("session-note", Locale.Get("session.warning")));
        var busy = apps().FindAll(delegate(WindowInfo w) { return Reason(w.Handle).Length > 0; });
        if (busy.Count > 0) content.Children.Add(AppList(busy));

        var row = Row();
        AddChoice(row, chosen.Glyph, chosen.Name, delegate { Begin(chosen); });
        AddChoice(row, "dialog-cancel", Locale.Get("common.cancel"), Dismiss);
        Select(0);
    }

    StackPanel Row()
    {
        choices.Clear();
        selected = 0;
        var row = new StackPanel();
        row.Orientation = Orientation.Horizontal;
        row.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(row);
        return row;
    }

    void AddChoice(StackPanel row, string glyph, string text, Action run)
    {
        var icon = IconView.Glyph(glyph);
        icon.Classes.Add("session-icon");
        var label = new TextBlock();
        label.Text = text;
        label.TextAlignment = TextAlignment.Center;
        label.Classes.Add("session-button-label");
        var stack = new StackPanel();
        stack.VerticalAlignment = VerticalAlignment.Center;
        stack.Children.Add(icon);
        stack.Children.Add(label);

        var c = new Choice();
        c.Box = new ShellBox();
        c.Box.Classes.Add("session-button");
        c.Box.Child = stack;
        c.Run = run;
        c.Box.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            run();
        };
        choices.Add(c);
        row.Children.Add(c.Box);
    }

    void Select(int index)
    {
        selected = (index + choices.Count) % choices.Count;
        for (var i = 0; i < choices.Count; i++)
            choices[i].Box.Classes.Set("selected", i == selected);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key;
        if (key == Key.Escape) Dismiss();
        else if (choices.Count == 0) return;
        else if (key == Key.Right || key == Key.Down) Select(selected + 1);
        else if (key == Key.Left || key == Key.Up) Select(selected - 1);
        else if (key == Key.Tab) Select(selected + ((e.KeyModifiers & KeyModifiers.Shift) != 0 ? -1 : 1));
        // Ignore Enter held down from the Start menu
        else if ((key == Key.Enter || key == Key.Space) && !holdingEnter) choices[selected].Run();
        // Leave Alt+F4 and Alt+Tab to Windows
        else e.Handled = false;
    }

    void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (holdingEnter && (e.Key == Key.Enter || e.Key == Key.Space) && !Down(0x0D) && !Down(0x20)) holdingEnter = false;
    }

    // Wait for the apps to close before continuing
    void Begin(SessionAction action)
    {
        if (waiting || closed) return;
        chosen = action;
        waiting = true;
        asked = DateTime.UtcNow;
        content.Children.Clear();
        content.Children.Add(Label("session-title", Locale.Get("session.closing")));
        AddChoice(Row(), "dialog-cancel", Locale.Get("common.cancel"), Dismiss);
        Select(0);

        foreach (var w in apps()) close(w);

        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.Tick += delegate { Check(); };
        timer.Start();
    }

    //  A hung window can block the icon lookup. Stay off the UI thread
    async void Check()
    {
        if (reading || closed) return;
        reading = true;
        try
        {
            var read = apps;
            var left = await System.Threading.Tasks.Task.Run(read);
            if (closed) return;
            if (left.Count == 0)
            {
                Finish(chosen.Run);
                return;
            }
            foreach (var w in windows)
                Native.SetWindowPos(Win32Window.Handle(w), Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOACTIVATE | 0x1 | 0x2);
            if ((DateTime.UtcNow - asked).TotalMilliseconds >= QuietMs) ShowBlocked(left);
        }
        catch (Exception e)
        {
            if (Switcher.Instance.Log != null) Switcher.Instance.Log("session screen ERR " + e.Message);
        }
        finally
        {
            reading = false;
        }
    }

    void ShowBlocked(List<WindowInfo> left)
    {
        var now = "";
        foreach (var w in left) now += w.Handle + "\t" + w.Title + "\t" + Reason(w.Handle) + "\n";
        if (now == listed) return;
        listed = now;

        var cancel = choices.Count > 1 && selected == 1;
        content.Children.Clear();
        content.Children.Add(Label("session-title", Locale.Plural("session.open", left.Count)));
        content.Children.Add(Label("session-note", Locale.Format("session.return", chosen.Name.ToLower(Locale.Culture))));
        content.Children.Add(AppList(left));
        var row = Row();
        AddChoice(row, chosen.Glyph, Locale.Format("session.anyway", chosen.Name), delegate { Finish(chosen.Force); });
        AddChoice(row, "dialog-cancel", Locale.Get("common.cancel"), Dismiss);
        // Keep Enter on the safe choice
        Select(cancel || selected == 0 ? 1 : 0);
    }

    static string Reason(IntPtr window)
    {
        uint length = 256;
        var reason = new StringBuilder((int)length);
        return ShutdownBlockReasonQuery(window, reason, ref length) ? reason.ToString() : "";
    }

    ShellBox AppList(List<WindowInfo> list)
    {
        var rows = new StackPanel();
        for (var i = 0; i < list.Count && i < MaxListed; i++)
            rows.Children.Add(AppRow(list[i]));
        if (list.Count > MaxListed) rows.Children.Add(Label("session-note", Locale.Format("session.more", list.Count - MaxListed)));
        return Box("session-apps", rows);
    }

    ShellBox AppRow(WindowInfo w)
    {
        if (w.Icon != null) icons[w.Handle] = w.Icon;
        var icon = new IconView();
        icon.Classes.Add("session-app-icon");
        IImage known;
        icon.Source = icons.TryGetValue(w.Handle, out known) ? known : null;

        var title = new TextBlock();
        title.Text = w.Title;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = new TextBlock();
        detail.Classes.Add("session-app-detail");
        var reason = Reason(w.Handle);
        detail.Text = reason.Length > 0 ? reason : w.AppName;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = new StackPanel();
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Children.Add(title);
        text.Children.Add(detail);

        var line = new DockPanel();
        line.Children.Add(icon);
        line.Children.Add(text);
        var row = new ShellBox();
        row.Classes.Add("session-app");
        row.Child = line;
        var handle = w.Handle;
        row.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            Dismiss();
            Switcher.Activate(handle);
        };
        return row;
    }

    void Finish(Action action)
    {
        Dismiss();
        action();
    }

    void Dismiss()
    {
        if (closed) return;
        closed = true;
        if (timer != null) timer.Stop();
        if (open == this) open = null;
        var copy = windows.ToArray();
        windows.Clear();
        foreach (var w in copy) w.Close();
    }
}