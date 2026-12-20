using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public class Switcher
{
    public static Switcher Instance = new Switcher();

    public Action<string> Log;
    public bool Enabled = true;
    public bool Marquee = true;
    public bool Media = true;
    public bool Active;
    const int DefaultDelay = 70;
    internal int Delay { get; private set; } = DefaultDelay;
    bool warmQueued;

    SwitcherWindow window;
    List<WindowInfo> items = new List<WindowInfo>();
    int selected;
    Native.POINT openedAt;
    DispatcherTimer watch;
    IDisposable pending;
    int steps;
    bool reading;
    IntPtr hook = IntPtr.Zero;
    HookProc proc;
    HashSet<uint> swallowed = new HashSet<uint>();

    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr h, int cmd);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    [DllImport("user32.dll")]
    static extern bool AttachThreadInput(uint a, uint b, bool attach);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    static extern void SwitchToThisWindow(IntPtr h, bool altTab);

    [DllImport("user32.dll")]
    static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

    const int WH_KEYBOARD_LL = 13;

    const uint VK_TAB = 0x09;
    const uint VK_RETURN = 0x0D;
    const uint VK_MENU = 0x12;
    const uint VK_ESCAPE = 0x1B;
    const uint VK_SPACE = 0x20;
    const uint VK_LEFT = 0x25;
    const uint VK_UP = 0x26;
    const uint VK_RIGHT = 0x27;
    const uint VK_DOWN = 0x28;
    const uint VK_DELETE = 0x2E;
    const uint VK_LMENU = 0xA4;
    const uint VK_RMENU = 0xA5;

    internal void Configure(ShellConfig config, bool restyle)
    {
        Enabled = config.Flag("switcher", "enabled", true);
        Marquee = config.Flag("switcher", "marquee", true);
        Media = config.Flag("switcher", "media", true);
        Delay = config.Number("switcher", "delay", DefaultDelay);
        if (!Enabled || restyle) ResetWindow();
        QueueWarm();
    }

    void OnTasksChanged()
    {
        if (TaskHost.Instance.Windows.Count != (window?.CardCount ?? 0)) QueueWarm();
    }

    void OnMediaChanged()
    {
        if (Media) QueueWarm();
    }

    void QueueWarm()
    {
        if (warmQueued || !Enabled || hook == IntPtr.Zero || Active) return;
        warmQueued = true;
        Dispatcher.UIThread.Post(delegate
        {
            warmQueued = false;
            if (!Enabled || hook == IntPtr.Zero || Active || window?.IsVisible == true) return;
            var tasks = TaskHost.Instance.Windows;
            if (tasks.Count == 0)
            {
                ResetWindow();
                return;
            }
            window ??= new SwitcherWindow(this);
            if (!window.Prepare(tasks)) QueueWarm();
        }, DispatcherPriority.Background);
    }

    public void Start()
    {
        if (hook != IntPtr.Zero) return;
        MediaHost.Instance.Start();
        proc = new HookProc(OnKey);
        hook = SetWindowsHookExW(WH_KEYBOARD_LL, proc, GetModuleHandleW(null), 0);
        if (hook == IntPtr.Zero)
        {
            Log?.Invoke("switcher: keyboard hook failed");
            return;
        }
        TaskHost.Instance.Changed += OnTasksChanged;
        MediaHost.Instance.Changed += OnMediaChanged;
        QueueWarm();
    }

    public void Stop()
    {
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
        TaskHost.Instance.Changed -= OnTasksChanged;
        MediaHost.Instance.Changed -= OnMediaChanged;
        ResetWindow();
    }

    void ResetWindow()
    {
        Close();
        if (window != null)
        {
            window.Close();
            window = null;
        }
    }

    IntPtr OnKey(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var k = KeyPress.FromHook(w, l);
            if (!k.Handled && Handle(k)) return new IntPtr(1);
        }
        return CallNextHookEx(hook, code, w, l);
    }

    public bool Handle(KeyPress k)
    {
        if (k.Vk == KeyPress.Unused || !Enabled) return false;
        var vk = (uint)k.Vk;
        if (!k.Down && swallowed.Remove(vk)) return true;

        if (k.Down && vk == VK_TAB && k.Alt)
        {
            var shift = k.Shift;
            Active = true;
            swallowed.Add(vk);
            Post(delegate { Step(shift ? -1 : 1); });
            return true;
        }
        if (!Active) return false;

        if (!k.Down)
        {
            if (vk == VK_LMENU || vk == VK_RMENU || vk == VK_MENU)
            {
                k.PressUnused();
                Active = false;
                Post(Finish);
            }
            return false;
        }

        switch (vk)
        {
            case VK_TAB: { var shift = k.Shift; Post(delegate { Step(shift ? -1 : 1); }); break; }
            case VK_RIGHT: Post(delegate { Step(1); }); break;
            case VK_LEFT: Post(delegate { Step(-1); }); break;
            case VK_DOWN: Post(delegate { Move(1); }); break;
            case VK_UP: Post(delegate { Move(-1); }); break;
            case VK_DELETE: Post(delegate { CloseSelected(); }); break;
            case VK_ESCAPE: Active = false; Post(Dismiss); break;
            case VK_RETURN:
            case VK_SPACE: Active = false; Post(Finish); break;
            default: return false;
        }
        swallowed.Add(vk);
        return true;
    }

    void Post(Action a)
    {
        Dispatcher.UIThread.Post(a);
    }

    public void Open()
    {
        Active = true;
        Step(1);
        ShowPending();
    }

    void Step(int delta)
    {
        if (window != null && window.IsVisible)
        {
            Move(delta, true);
            return;
        }
        steps += delta;
        pending ??= DispatcherTimer.RunOnce(ShowPending, TimeSpan.FromMilliseconds(Delay));
    }

    internal static int Selection(int count, int foreground, int delta)
    {
        if (count == 0) return -1;
        var start = foreground >= 0 ? foreground : delta > 0 ? -1 : 0;
        return ((start + delta) % count + count) % count;
    }

    void ShowPending()
    {
        if (pending == null || !Active) return;
        var delta = steps;
        CancelPending();
        if (!Show()) return;
        var foreground = GetForegroundWindow();
        selected = Selection(items.Count, items.FindIndex(w => w.Handle == foreground), delta);
        window.Select(selected);
    }

    void CancelPending()
    {
        pending?.Dispose();
        pending = null;
        steps = 0;
    }

    void Finish()
    {
        if (pending != null)
        {
            // Quick Alt+Tab only needs the current window order
            var delta = steps;
            CancelPending();
            var handles = WindowList.OrderedHandles();
            var index = Selection(handles.Count, handles.IndexOf(GetForegroundWindow()), delta);
            if (index >= 0) Activate(handles[index]);
            return;
        }
        if (window != null && window.IsVisible) Choose(selected);
    }

    void Move(int delta)
    {
        Move(delta, false);
    }

    void Move(int delta, bool wrap)
    {
        if (items.Count == 0 || window == null || !window.IsVisible) return;
        var step = delta;
        if (!wrap)
        {
            var cols = window.Columns;
            step = delta * cols;
            var target = selected + step;
            if (target < 0 || target >= items.Count) return;
        }
        selected = ((selected + step) % items.Count + items.Count) % items.Count;
        window.Select(selected);
    }

    bool Show()
    {
        items = WindowList.ForSwitcher(TaskHost.Instance.Windows);
        if (items.Count == 0)
        {
            Active = false;
            return false;
        }
        if (window == null) window = new SwitcherWindow(this);
        DisplayAtCursor();
        if (watch == null)
        {
            watch = new DispatcherTimer();
            watch.Interval = TimeSpan.FromMilliseconds(250);
            watch.Tick += delegate { ReadWindows(); };
        }
        watch.Start();
        return true;
    }

    async void ReadWindows()
    {
        if (!Active || window == null || !window.IsVisible)
        {
            watch.Stop();
            return;
        }
        if (reading) return;
        reading = true;
        try
        {
            var shown = items;
            var icons = new Dictionary<IntPtr, IImage>();
            foreach (var w in shown)
                if (w.Icon != null) icons[w.Handle] = w.Icon;
            var now = await System.Threading.Tasks.Task.Run(delegate { return WindowList.Enumerate(icons); });
            if (Active && window != null && window.IsVisible && items == shown) Update(now);
        }
        catch (Exception e)
        {
            if (Log != null) Log("switcher ERR " + e.Message);
        }
        finally
        {
            reading = false;
        }
    }

    void Update(List<WindowInfo> now)
    {
        var next = new List<WindowInfo>();
        foreach (var old in items)
        {
            var w = now.Find(delegate(WindowInfo x) { return x.Handle == old.Handle; });
            if (w != null) next.Add(w);
        }
        var closed = next.Count < items.Count;
        foreach (var w in now)
            if (!next.Contains(w)) next.Add(w);
        if (!closed && next.Count == items.Count)
        {
            items = next;
            window.Rename(items);
            return;
        }
        if (next.Count == 0)
        {
            Close();
            return;
        }

        var chosen = items[selected].Handle;
        var index = next.FindIndex(delegate(WindowInfo w) { return w.Handle == chosen; });
        selected = index >= 0 ? index : Math.Min(selected, next.Count - 1);
        items = next;
        Redraw();
    }

    public void Redraw()
    {
        DisplayAtCursor();
        window.Select(selected);
    }

    static ScreenInfo ScreenAt(int x, int y)
    {
        var screens = ScreenService.All;
        if (screens.Count == 0) return null;
        var name = ScreenService.DeviceNameFromRect(x, y, x + 1, y + 1);
        var fallback = screens[0];
        foreach (var s in screens)
        {
            if (name.Length > 0 && s.DeviceName == name) return s;
            if (s.Primary) fallback = s;
        }
        return fallback;
    }

    void DisplayAtCursor()
    {
        openedAt = Native.CursorPosition();
        var target = ScreenAt(openedAt.X, openedAt.Y);
        if (target != null) window.Display(items, target);
    }

    public void FollowCursor()
    {
        if (!Active || window == null || !window.IsVisible) return;
        var cursor = Native.CursorPosition();
        var current = window.CurrentScreen;
        if (current == null) return;
        var b = current.Bounds;
        if (cursor.X >= b.X && cursor.X < b.Right && cursor.Y >= b.Y && cursor.Y < b.Bottom) return;
        var target = ScreenAt(cursor.X, cursor.Y);
        if (target == null || target.DeviceName == current.DeviceName) return;

        if (target.Width == current.Width && target.Height == current.Height)
        {
            openedAt = cursor;
            window.MoveTo(target);
            return;
        }
        Redraw();
    }

    public void Close()
    {
        Active = false;
        Dismiss();
    }

    void Dismiss()
    {
        CancelPending();
        watch?.Stop();
        if (window != null && window.IsVisible) window.Dismiss();
        items.Clear();
    }

    public void Commit(int index)
    {
        Active = false;
        Choose(index);
    }

    void Choose(int index)
    {
        var target = index >= 0 && index < items.Count ? items[index] : null;
        Dismiss();
        if (target == null) return;
        Activate(target.Handle);
    }

    public static void Activate(IntPtr h)
    {
        if (!Native.IsWindow(h)) return;
        if (IsIconic(h)) ShowWindow(h, 9);
        SwitchToThisWindow(h, true);
        SetForegroundWindow(h);
        ElevatedHelper.EnsureFocus(h);
    }

    public static void ActivateForDrag(IntPtr h)
    {
        if (h == IntPtr.Zero) return;
        var before = GetForegroundWindow();
        if (IsIconic(h)) ShowWindow(h, 9);
        Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        SwitchToThisWindow(h, true);
        SetForegroundWindow(h);
        ElevatedHelper.EnsureFocus(h);
        if (GetForegroundWindow() != h)
        {
            var foreground = GetForegroundWindow();
            uint pid;
            var thread = GetWindowThreadProcessId(foreground, out pid);
            var mine = GetCurrentThreadId();
            if (thread != 0 && thread != mine && AttachThreadInput(mine, thread, true))
            {
                SetForegroundWindow(h);
                AttachThreadInput(mine, thread, false);
            }
            ElevatedHelper.EnsureFocus(h);
        }
        if (Instance.Log != null) Instance.Log("file drag: activate " + h.ToInt64() + " foreground " + before.ToInt64() + " -> " + GetForegroundWindow().ToInt64());
    }

    void CloseSelected()
    {
        if (selected < 0 || selected >= items.Count) return;
        CloseWindow(selected);
    }

    public void CloseWindow(int index)
    {
        if (index < 0 || index >= items.Count) return;
        if (!ElevatedHelper.Close(items[index].Handle)) PostMessageW(items[index].Handle, 0x10, IntPtr.Zero, IntPtr.Zero);
    }
}

public class Marquee
{
    Border host;
    TextBlock text;
    TranslateTransform shift = new TranslateTransform();
    DispatcherTimer timer;
    System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
    double distance;
    double slide;
    double hold = 0.5;

    public Marquee(Border host, TextBlock text)
    {
        this.host = host;
        this.text = text;
        host.ClipToBounds = true;
        text.RenderTransform = shift;
    }

    public void Start(double speed)
    {
        Stop();
        var avail = host.Bounds.Width - host.Padding.Left - host.Padding.Right;
        if (avail <= 0 || text.Text == null || text.Text.Length == 0) return;

        var ft = new FormattedText(text.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black);
        var full = Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 2;
        if (full <= avail) return;
        var dist = full - avail;
        distance = dist;
        slide = dist / Math.Max(10, speed);

        text.TextTrimming = TextTrimming.None;
        text.HorizontalAlignment = HorizontalAlignment.Left;
        text.Width = full;
        text.Margin = new Thickness(0, 0, -dist, 0);
        host.ClipToBounds = true;

        clock.Restart();
        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += delegate { Tick(); };
        timer.Start();
    }

    void Tick()
    {
        var cycle = hold * 2 + slide * 2;
        if (cycle <= 0) return;
        var phase = clock.Elapsed.TotalSeconds % cycle;
        double x;
        if (phase < hold) x = 0;
        else if (phase < hold + slide) x = -distance * (phase - hold) / slide;
        else if (phase < hold * 2 + slide) x = -distance;
        else x = -distance + distance * (phase - (hold * 2 + slide)) / slide;
        shift.X = x;
    }

    public void Stop()
    {
        if (timer != null)
        {
            timer.Stop();
            timer = null;
        }
        clock.Reset();
        shift.X = 0;
        text.ClearValue(Layoutable.WidthProperty);
        text.ClearValue(Layoutable.MarginProperty);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.HorizontalAlignment = HorizontalAlignment.Stretch;
    }
}

public class SwitcherWindow : Window
{
    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr h, uint cmd);

    DispatcherTimer keepTop;
    DispatcherTimer frameWatch;
    Window iconLayer;
    Canvas iconCanvas;
    readonly MatrixTransform iconTransform = new MatrixTransform();
    IntPtr iconHwnd = IntPtr.Zero;
    Win32Properties.CustomWindowStylesCallback iconStyles;
    Win32Properties.CustomWindowStylesCallback styles;
    Win32Properties.CustomWndProcHookCallback hook;

    class Card
    {
        public ShellBox Border;
        public Grid Header;
        public Border Preview;
        public Rect PreviewBounds;
        public Image Fallback;
        public IconView Icon;
        public double SlotWidth;
        public double SlotHeight;
        public IntPtr Thumb = IntPtr.Zero;
        public WindowInfo Info;
        public TextBlock TitleText;
        public TextBlock AppText;
        public Marquee Title;
        public Marquee App;
        public MediaBar Media;
    }

    Switcher owner;
    IntPtr hwnd = IntPtr.Zero;
    double scale = 1;
    ShellBox rootBorder;
    StackPanel stack;
    WrapPanel grid;
    Viewbox viewbox;
    List<Card> cards = new List<Card>();
    ScreenInfo screen;
    public int Columns = 1;
    int selectedIndex = -1;
    HashSet<IntPtr> unbeatable = new HashSet<IntPtr>();
    int raises;
    const double MarqueeSpeed = 60;

    public ScreenInfo CurrentScreen
    {
        get { return screen; }
    }

    public SwitcherWindow(Switcher owner)
    {
        WindowTheme.Attach(this, "switcher", "media");
        this.owner = owner;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(-20000, -20000);
        styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW | (uint)Native.WS_EX_NOACTIVATE); };
        Win32Properties.AddWindowStylesCallback(this, styles);
        hook = OnMessage;
        Win32Window.AddHook(this, hook);
        Opened += OnOpened;
        Closed += OnClosed;
    }

    void OnOpened(object sender, EventArgs e)
    {
        hwnd = Win32Window.Handle(this);
        Native.ExtendGlass(hwnd);
        Native.MakeToolWindow(hwnd);
    }

    void OnClosed(object sender, EventArgs e)
    {
        StopKeepTop();
        ReleaseThumbs();
        cards.Clear();
        if (iconLayer != null)
        {
            var layer = iconLayer;
            iconLayer = null;
            if (iconStyles != null) Win32Properties.RemoveWindowStylesCallback(layer, iconStyles);
            layer.Close();
        }
        iconLayer = null;
        iconCanvas = null;
        iconHwnd = IntPtr.Zero;
        Win32Window.RemoveHook(this, hook);
        Win32Properties.RemoveWindowStylesCallback(this, styles);
        hwnd = IntPtr.Zero;
    }

    IntPtr OnMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (uint)Native.WM_WINDOWPOSCHANGING && IsVisible)
        {
            var pos = (Native.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Native.WINDOWPOS));
            if ((pos.flags & Native.SWP_NOZORDER) == 0 && pos.hwndInsertAfter != Native.HWND_TOPMOST && (iconHwnd == IntPtr.Zero || pos.hwndInsertAfter != iconHwnd))
            {
                pos.hwndInsertAfter = Native.HWND_TOPMOST;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    void Raise()
    {
        if (hwnd == IntPtr.Zero || !IsVisible) return;
        var layer = iconHwnd != IntPtr.Zero && iconLayer != null && iconLayer.IsVisible;
        var top = layer ? iconHwnd : hwnd;
        var above = GetWindow(top, 3);
        var ordered = !layer || GetWindow(hwnd, 3) == iconHwnd;
        if ((above == IntPtr.Zero || unbeatable.Contains(above)) && ordered) return;

        raises++;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        if (layer) Native.SetWindowPos(iconHwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        if (above != IntPtr.Zero && GetWindow(top, 3) == above) unbeatable.Add(above);
    }

    void EnsureIconLayer()
    {
        if (iconLayer != null) return;
        var layer = new Window();
        WindowTheme.Attach(layer, "switcher");
        layer.WindowDecorations = WindowDecorations.None;
        layer.CanResize = false;
        layer.ShowInTaskbar = false;
        layer.ShowActivated = false;
        layer.Topmost = true;
        layer.Background = Brushes.Transparent;
        layer.TransparencyLevelHint = new WindowTransparencyLevel[] { WindowTransparencyLevel.Transparent };
        layer.WindowStartupLocation = WindowStartupLocation.Manual;
        layer.Position = new PixelPoint(-20000, -20000);
        iconLayer = layer;
        Win32Properties.CustomWindowStylesCallback layerStyles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_NOACTIVATE | (uint)Native.WS_EX_TOOLWINDOW | 0x20); };
        iconStyles = layerStyles;
        Win32Properties.AddWindowStylesCallback(layer, layerStyles);
        iconCanvas = new Canvas { RenderTransform = iconTransform, RenderTransformOrigin = RelativePoint.TopLeft };
        layer.Content = iconCanvas;
        layer.Opened += delegate
        {
            iconHwnd = Win32Window.Handle(layer);
            if (iconHwnd != IntPtr.Zero)
                Native.SetWindowLong(iconHwnd, Native.GWL_EXSTYLE, Native.GetWindowLong(iconHwnd, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | 0x20);
        };
        layer.Closed += delegate
        {
            Win32Properties.RemoveWindowStylesCallback(layer, layerStyles);
            if (iconLayer == layer)
            {
                iconLayer = null;
                iconCanvas = null;
                iconHwnd = IntPtr.Zero;
            }
        };
    }

    void PlaceIconLayer(int x, int y, int w, int h)
    {
        EnsureIconLayer();
        iconLayer.Width = w / scale;
        iconLayer.Height = h / scale;
        if (!iconLayer.IsVisible) iconLayer.Show();
        if (iconHwnd != IntPtr.Zero)
            Native.SetWindowPos(iconHwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
    }

    IconView CreateIcon()
    {
        var img = new IconView();
        img.Classes.Add("switcher-icon");
        img.IsHitTestVisible = false;
        var shadow = new DropShadowEffect();
        shadow.BlurRadius = 8;
        shadow.OffsetY = 1;
        shadow.Opacity = 0.6;
        shadow.Color = Colors.Black;
        img.Effect = shadow;
        iconCanvas.Children.Add(img);
        return img;
    }

    static void PlaceIcon(IconView img, Rect preview)
    {
        var width = img.Width;
        var height = img.Height;
        if (double.IsNaN(width) || width <= 0)
        {
            width = 40;
            img.Width = width;
        }
        if (double.IsNaN(height) || height <= 0)
        {
            height = 40;
            img.Height = height;
        }
        var margin = img.Margin;
        var insetX = margin.Right > 0 ? margin.Right : 8;
        var insetY = margin.Bottom > 0 ? margin.Bottom : 8;
        Canvas.SetLeft(img, preview.Left + insetX);
        Canvas.SetTop(img, preview.Top + preview.Height - height - insetY);
    }

    void StartKeepTop()
    {
        if (keepTop != null) return;
        keepTop = new DispatcherTimer();
        keepTop.Interval = TimeSpan.FromMilliseconds(100);
        keepTop.Tick += delegate { Raise(); };
        keepTop.Start();
        frameWatch = new DispatcherTimer();
        frameWatch.Interval = TimeSpan.FromMilliseconds(16);
        frameWatch.Tick += delegate { owner.FollowCursor(); };
        frameWatch.Start();
        MediaHost.Instance.Changed += RefreshMedia;

    }

    void StopKeepTop()
    {
        MediaHost.Instance.Changed -= RefreshMedia;
        if (keepTop != null) keepTop.Stop();
        keepTop = null;
        if (frameWatch != null) frameWatch.Stop();
        frameWatch = null;
    }

    public void Display(List<WindowInfo> items, ScreenInfo target)
    {
        var total = System.Diagnostics.Stopwatch.StartNew();
        screen = target;
        ReleaseThumbs();
        unbeatable.Clear();

        if (IsVisible)
        {
            if (iconLayer != null) iconLayer.Hide();
        }
        else
        {
            Position = new PixelPoint(-20000, -20000);
        }

        Bind(items);
        if (!IsVisible) Show();
        else UpdateLayout();
        StartKeepTop();
        scale = RenderScaling;
        MeasureSlots();
        SizeThumbs();
        ApplyLimits();
        UpdateLayout();
        var layoutMs = total.ElapsedMilliseconds;
        Place();
        Dispatcher.UIThread.Post(delegate
        {
            if (!IsVisible) return;
            UpdateLayout();
            SizeThumbs();
            ApplyLimits();
            UpdateLayout();
            Place();
            RegisterThumbs();
            CssMotion.Rest(rootBorder);
            RestartMarquee();
            if (owner.Log != null)
                owner.Log("switcher: shown in " + total.ElapsedMilliseconds + "ms (layout " + layoutMs + ", thumbs+place " + (total.ElapsedMilliseconds - layoutMs) + "), ws=" + (System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576) + "MB");
        }, DispatcherPriority.Loaded);
    }

    public void MoveTo(ScreenInfo target)
    {
        screen = target;
        Place();
    }

    PixelRect TargetRect()
    {
        var w = (int)Math.Ceiling(ClientSize.Width * scale);
        var h = (int)Math.Ceiling(ClientSize.Height * scale);
        var b = screen.Bounds;
        return new PixelRect(b.X + (b.Width - w) / 2, b.Y + (b.Height - h) / 2, w, h);
    }

    void ApplyLimits()
    {
        var maxW = screen.Width / scale * 0.92;
        var maxH = screen.Height / scale * 0.88;
        var pad = rootBorder.Padding;
        var padW = pad.Left + pad.Right;
        var padV = pad.Top + pad.Bottom;

        double cardW = 0;
        if (cards.Count > 0)
        {
            cards[0].Border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            cardW = cards[0].Border.DesiredSize.Width;
        }
        var n = cards.Count;
        var cols = Math.Max(1, (int)Math.Floor((maxW - padW) / Math.Max(1, cardW)));
        if (cols > n) cols = n;
        var rows = (int)Math.Ceiling((double)n / cols);
        cols = (int)Math.Ceiling((double)n / rows);
        Columns = cols;
        grid.Width = cols * cardW;
        viewbox.MaxWidth = maxW - padW;
        viewbox.MaxHeight = maxH - padV;
    }

    void Place()
    {
        if (hwnd == IntPtr.Zero) return;
        var t = TargetRect();
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, t.X, t.Y, t.Width, t.Height, Native.SWP_NOACTIVATE);
        PlaceIconLayer(t.X, t.Y, t.Width, t.Height);
    }

    internal int CardCount => cards.Count;

    internal bool Prepare(List<TaskWindow> tasks)
    {
        const int batchSize = 2;
        if (tasks.Count > cards.Count + batchSize)
        {
            EnsureGrid();
            for (var i = 0; i < batchSize; i++)
            {
                var index = cards.Count;
                BuildCard(index);
                UpdateCard(cards[index], tasks[index].Info);
            }
            return false;
        }
        Bind(tasks.ConvertAll(task => task.Info));
        if (hwnd != IntPtr.Zero) return true;
        Show();
        MeasureSlots();
        UpdateLayout();
        Hide();
        iconLayer.Show();
        iconLayer.UpdateLayout();
        iconLayer.Hide();
        return true;
    }

    void Bind(List<WindowInfo> items)
    {
        EnsureGrid();
        while (cards.Count > items.Count)
        {
            var last = cards.Count - 1;
            iconCanvas.Children.Remove(cards[last].Icon);
            grid.Children.RemoveAt(last);
            cards.RemoveAt(last);
        }
        var media = MediaOf(items);
        for (var i = 0; i < items.Count; i++)
        {
            var info = items[i];
            if (i == cards.Count) BuildCard(i);
            var card = cards[i];
            UpdateCard(card, info);
            if (media[i] != null)
            {
                if (card.Media == null)
                {
                    card.Media = new MediaBar();
                    if (card.SlotWidth > 0) card.Media.Root.Width = card.SlotWidth;
                    ((StackPanel)card.Border.Child).Children.Add(card.Media.Root);
                }
                card.Media.Show(media[i]);
            }
            else if (card.Media != null)
            {
                ((StackPanel)card.Border.Child).Children.Remove(card.Media.Root);
                card.Media = null;
            }
        }
    }

    void EnsureGrid()
    {
        if (rootBorder != null) return;
        EnsureIconLayer();
        rootBorder = new ShellBox();
        rootBorder.Classes.Add("switcher");
        CssMotion.Place(rootBorder);
        rootBorder.PropertyChanged += delegate(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            // DWM previews and the icon window need separate updates
            if (iconCanvas == null) return;
            if (e.Property == Visual.RenderTransformProperty || e.Property == Visual.RenderTransformOriginProperty)
            {
                if (IsVisible) SyncTransform();
                return;
            }
            if (e.Property != Visual.OpacityProperty) return;
            iconCanvas.Opacity = rootBorder.Opacity;
            var opacity = PreviewOpacity;
            foreach (var card in cards)
                if (card.Thumb != IntPtr.Zero) Thumbnail.SetOpacity(card.Thumb, opacity);
        };

        stack = new StackPanel();
        grid = new WrapPanel();
        grid.HorizontalAlignment = HorizontalAlignment.Center;

        viewbox = new Viewbox();
        viewbox.Stretch = Stretch.Uniform;
        viewbox.StretchDirection = StretchDirection.DownOnly;
        viewbox.Child = grid;
        stack.Children.Add(viewbox);

        rootBorder.Child = stack;
        Content = rootBorder;
    }

    MediaInfo[] MediaOf(List<WindowInfo> items)
    {
        return owner.Media ? MediaHost.Instance.Assign(items) : new MediaInfo[items.Count];
    }

    void RefreshMedia()
    {
        var infos = new List<WindowInfo>();
        foreach (var c in cards) infos.Add(c.Info);
        var media = MediaOf(infos);
        for (var i = 0; i < cards.Count; i++)
            if ((media[i] == null) != (cards[i].Media == null))
            {
                owner.Redraw();
                return;
            }
        for (var i = 0; i < cards.Count; i++)
            if (media[i] != null) cards[i].Media.Show(media[i]);
    }

    void MeasureSlots()
    {
        foreach (var c in cards)
        {
            if (c.SlotWidth > 0) continue;
            var w = c.Preview.Width;
            var h = c.Preview.Height;
            if (double.IsNaN(w) || w <= 0) w = 240;
            if (double.IsNaN(h) || h <= 0) h = 135;
            c.SlotWidth = w;
            c.SlotHeight = h;
            c.Preview.Width = w;
            c.Preview.Height = h;
            if (c.Header != null) c.Header.Width = w;
            if (c.Media != null) c.Media.Root.Width = w;
            if (c.Fallback != null)
            {
                if (double.IsNaN(c.Fallback.Width) || c.Fallback.Width <= 0) c.Fallback.Width = 64;
                if (double.IsNaN(c.Fallback.Height) || c.Fallback.Height <= 0) c.Fallback.Height = 64;
            }
        }
    }

    void BuildCard(int index)
    {
        var card = new Card();
        card.Icon = CreateIcon();
        card.Border = new ShellBox();
        card.Border.Classes.Add("switcher-card");
        card.Border.Cursor = new Cursor(StandardCursorType.Hand);

        var col = new StackPanel();
        card.Border.Child = col;

        var header = new Grid();
        header.Classes.Add("switcher-header");
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.Header = header;
        col.Children.Add(header);

        var names = new StackPanel();
        names.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(names, 0);
        header.Children.Add(names);

        var titleBox = new Border();
        titleBox.Classes.Add("switcher-title");
        var title = new TextBlock();
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        titleBox.Child = title;
        card.TitleText = title;
        card.Title = new Marquee(titleBox, title);
        names.Children.Add(titleBox);

        var appBox = new Border();
        appBox.Classes.Add("switcher-app");
        var app = new TextBlock();
        app.TextTrimming = TextTrimming.CharacterEllipsis;
        appBox.Child = app;
        card.AppText = app;
        card.App = new Marquee(appBox, app);
        names.Children.Add(appBox);

        var close = new ShellBox();
        close.Classes.Add("switcher-close");
        close.VerticalAlignment = VerticalAlignment.Center;
        var glyph = StartList.GlyphText("✕");
        glyph.Classes.Add("switcher-close-glyph");
        close.Child = glyph;
        ToolTip.SetTip(close, Locale.Get("tasks.close-window"));
        close.PointerReleased += delegate(object s, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            owner.CloseWindow(index);
        };
        Grid.SetColumn(close, 1);
        header.Children.Add(close);

        card.Preview = new Border();
        card.Preview.Classes.Add("switcher-preview");
        card.Preview.HorizontalAlignment = HorizontalAlignment.Center;
        card.Fallback = new Image();
        card.Fallback.Classes.Add("switcher-fallback");
        card.Fallback.Stretch = Stretch.Uniform;
        card.Fallback.HorizontalAlignment = HorizontalAlignment.Center;
        card.Fallback.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapInterpolationMode(card.Fallback, BitmapInterpolationMode.HighQuality);
        card.Preview.Child = card.Fallback;
        col.Children.Add(card.Preview);
        card.Border.PointerReleased += delegate(object s, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            owner.Commit(index);
        };
        cards.Add(card);
        grid.Children.Add(card.Border);
    }

    static bool UpdateCard(Card card, WindowInfo info)
    {
        card.Info = info;
        card.Border.Classes.Set("minimized", info.Minimized);
        card.Fallback.Source = info.Icon;
        card.Icon.Source = info.Icon;
        card.Icon.IsVisible = info.Icon != null;
        var app = info.Minimized ? Locale.Format("tasks.minimized", info.AppName) : info.AppName;
        if (card.TitleText.Text == info.Title && card.AppText.Text == app) return false;
        card.TitleText.Text = info.Title;
        ToolTip.SetTip(card.TitleText, info.Title);
        card.AppText.Text = app;
        return true;
    }

    public void Rename(List<WindowInfo> items)
    {
        var changed = false;
        var restart = false;
        for (var i = 0; i < cards.Count; i++)
        {
            if (!UpdateCard(cards[i], items[i])) continue;
            changed = true;
            if (i == selectedIndex) restart = true;
        }
        if (restart) RestartMarquee();
        if (changed) RefreshMedia();
    }

    public void Select(int index)
    {
        selectedIndex = index;
        for (var i = 0; i < cards.Count; i++)
        {
            var c = cards[i];
            var on = i == index;
            if (c.Border.Classes.Contains("selected") == on) continue;
            c.Border.Classes.Set("selected", on);
        }
        if (index >= 0 && index < cards.Count) cards[index].Border.BringIntoView();
        RestartMarquee();
    }

    void RestartMarquee()
    {
        for (var i = 0; i < cards.Count; i++)
        {
            if (i == selectedIndex && owner.Marquee)
            {
                cards[i].Title.Start(MarqueeSpeed);
                cards[i].App.Start(MarqueeSpeed);
            }
            else
            {
                cards[i].Title.Stop();
                cards[i].App.Stop();
            }
        }
    }

    void SizeThumbs()
    {
        if (hwnd == IntPtr.Zero) return;
        foreach (var c in cards)
        {
            if (c.Thumb == IntPtr.Zero) c.Thumb = Thumbnail.Create(hwnd, c.Info.Handle);
            int width;
            int height;
            if (c.Thumb != IntPtr.Zero && Thumbnail.Fit(c.Thumb, c.SlotWidth * scale, c.SlotHeight * scale, out width, out height))
            {
                c.Preview.Width = width / scale;
                c.Preview.Height = height / scale;
                c.Fallback.IsVisible = false;
            }
            else
            {
                c.Preview.Width = c.SlotWidth;
                c.Preview.Height = c.SlotHeight;
                c.Fallback.Source = c.Info.Icon;
                c.Fallback.IsVisible = true;
            }
        }
    }

    byte PreviewOpacity => (byte)Math.Round(Math.Clamp(rootBorder.Opacity, 0, 1) * 255);

    void RegisterThumbs()
    {
        if (hwnd == IntPtr.Zero) return;
        EnsureIconLayer();
        foreach (var c in cards)
        {
            if (c.Preview.TransformToVisual(rootBorder) is not Matrix local) continue;
            c.PreviewBounds = new Rect(c.Preview.Bounds.Size).TransformToAABB(local);
            PlaceIcon(c.Icon, c.PreviewBounds);
        }
        SyncTransform();
    }

    void SyncTransform()
    {
        if (rootBorder.TransformToVisual(this) is not Matrix transform) return;
        iconTransform.Matrix = transform;
        var pixels = transform * Matrix.CreateScale(scale, scale);
        var opacity = PreviewOpacity;
        foreach (var c in cards)
        {
            if (c.Thumb == IntPtr.Zero) continue;
            Thumbnail.PlaceSized(c.Thumb, c.PreviewBounds.TransformToAABB(pixels), opacity);
        }
    }

    void ReleaseThumbs()
    {
        foreach (var c in cards)
        {
            if (c.Title != null) c.Title.Stop();
            if (c.App != null) c.App.Stop();
            Thumbnail.Release(c.Thumb);
            c.Thumb = IntPtr.Zero;
        }
    }

    public void Dismiss()
    {
        StopKeepTop();
        if (owner.Log != null) owner.Log("switcher: closed, z-order raises=" + raises);
        raises = 0;
        if (iconLayer != null) iconLayer.Hide();
        ReleaseThumbs();
        Hide();
        CssMotion.Place(rootBorder);
        if (owner.Log != null) owner.Log("switcher: hidden, ws=" + (System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576) + "MB");
    }
}