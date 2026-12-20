using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace u5shell;

public abstract class SearchPopup
{
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll")]
    static extern short GetKeyState(int vk);

    protected static ShellConfig config;
    static SearchPopup open;
    static SearchPopup prepared;
    protected bool IsOpen => open == this && !leaving;
    protected virtual int CaretTimeout => 400;
    protected virtual void Reset() { }
    protected virtual void BeforeShow() { }

    Window window;
    IntPtr hwnd;
    // Window to return focus to
    IntPtr before;
    // The window covers the work area. Position the box inside it
    ShellBox box = new ShellBox();
    Border holder = new Border();
    Control field;
    Control body;
    // Zero lets the theme set the height
    double limit;
    protected TextBox search = new TextBox { Text = "" };
    TextBlock hint = new TextBlock();
    protected StartList list;
    protected ScreenInfo screen;
    protected Dictionary<string, string> settings;
    // Runs after focus returns to the previous window
    protected Action afterClose;
    bool leaving;
    protected bool closed;
    Win32Properties.CustomWindowStylesCallback styles;
    object exit;
    bool windowClosed;

    // config.ini section
    protected abstract string Section { get; }
    // Base CSS classes, before .top, .left, etc.
    protected abstract string[] Classes { get; }
    protected abstract string Hint { get; }
    protected virtual string DefaultPosition { get { return "bottom left"; } }

    // Fill the list from the current query
    protected abstract void Fill();
    protected abstract void Activate(StartRow row, KeyModifiers modifiers);

    // Add controls next to the search field here
    protected virtual Control BuildHeader(Control searchField) { return searchField; }
    // List container
    protected virtual Control BuildBody(Control results) { return results; }
    // Put the field at the bottom if the results grow upward
    protected virtual bool FieldFollows { get { return true; } }
    // Return true to consume the key
    protected virtual bool HandleKey(KeyEventArgs e) { return false; }
    // Open and close hooks
    protected virtual void Opened() { }
    protected virtual void Removed() { }

    //Also runs on config or theme reload
    internal static void ClearCache() => Setup(null);

    protected static void Setup(ShellConfig newConfig)
    {
        config = newConfig;
        var previous = prepared;
        prepared = null;
        open?.Remove();
        previous?.Remove();
    }

    protected static KeyModifiers Modifiers()
    {
        var modifiers = KeyModifiers.None;
        if ((GetKeyState(0x11) & 0x8000) != 0) modifiers |= KeyModifiers.Control;
        if ((GetKeyState(0x10) & 0x8000) != 0) modifiers |= KeyModifiers.Shift;
        if ((GetKeyState(0x12) & 0x8000) != 0) modifiers |= KeyModifiers.Alt;
        if ((GetKeyState(0x5B) & 0x8000) != 0 || (GetKeyState(0x5C) & 0x8000) != 0) modifiers |= KeyModifiers.Meta;
        return modifiers;
    }

    static ScreenInfo ScreenAt(int x, int y)
    {
        var name = ScreenService.DeviceNameFromRect(x, y, x + 1, y + 1);
        var all = ScreenService.All;
        foreach (var s in all)
            if (s.DeviceName == name) return s;
        return all.Count > 0 ? all[0] : null;
    }

    protected static void Toggle<T>(bool reuse = false) where T : SearchPopup, new()
    {
        if (open is T && !open.leaving)
        {
            Close();
            return;
        }
        if (open != null) open.Remove();
        if (config == null) return;
        FlyoutManager.Close();
        PopupMenu.CloseOpen();
        open = prepared as T ?? new T();
        if (reuse) prepared = open;
        var p = Native.CursorPosition();
        open.Show(ScreenAt(p.X, p.Y));
    }

    public static void Close()
    {
        if (open != null) open.Leave();
    }

    // Center any missing axis, e.g. "top" means top center
    static void Place(string position, out string vertical, out string horizontal)
    {
        vertical = "middle";
        horizontal = "center";
        foreach (var word in position.ToLowerInvariant().Split(new char[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word == "top" || word == "bottom") vertical = word;
            else if (word == "left" || word == "right") horizontal = word;
        }
    }

    void Show(ScreenInfo screen)
    {
        var all = ScreenService.All;
        var index = Math.Max(0, all.FindIndex(delegate(ScreenInfo s) { return s.DeviceName == screen.DeviceName; }));
        settings = config.Section(Section, index, screen);
        string position;
        if (!settings.TryGetValue("position", out position)) position = DefaultPosition;
        // Fall back to the mouse if the app doesn't report a caret
        RECT? anchor = null;
        if (position.Trim().ToLowerInvariant() == "cursor")
        {
            anchor = Caret.Find(CaretTimeout);
            if (anchor == null)
            {
                var mouse = Native.CursorPosition();
                anchor = new RECT { left = mouse.X, top = mouse.Y, right = mouse.X, bottom = mouse.Y };
            }
            screen = ScreenAt(anchor.Value.left, anchor.Value.top);
            position = "top left";
        }
        this.screen = screen;
        string vertical, horizontal;
        Place(position, out vertical, out horizontal);

        if (window == null) Build(vertical, horizontal);
        else
        {
            Align(vertical, horizontal);
            holder.Margin = default;
            holder.MaxHeight = double.PositiveInfinity;
            limit = 0;
            box.ClearValue(Layoutable.MaxHeightProperty);
            list.RestMouse();
        }
        BeforeShow();
        CssMotion.Place(box);

        var monitor = new RECT();
        monitor.left = screen.Left;
        monitor.top = screen.Top;
        monitor.right = screen.Right;
        monitor.bottom = screen.Bottom;
        var work = Native.GetWorkArea(monitor);
        var width = (work.right - work.left) / screen.Scaling;
        var height = (work.bottom - work.top) / screen.Scaling;
        window.Position = new PixelPoint(work.left, work.top);
        window.Width = width;
        window.Height = height;
        var workSize = new Size(width, height);
        holder.Measure(workSize);
        if (anchor != null) PlaceAt(anchor.Value, work);
        else
        {
            // Center the initial results
            var above = vertical == "middle" ? Math.Max(0, Math.Round((height - holder.DesiredSize.Height) / 2)) : 0;
            holder.Margin = new Thickness(0, above, 0, 0);
            // Cap the theme size at the screen bounds
            holder.MaxHeight = height - above;
        }

        holder.Measure(workSize);
        holder.Arrange(new Rect(workSize));
        before = GetForegroundWindow();
        window.Show();
        hwnd = Win32Window.Handle(window);
        window.UpdateLayout();
        // Windows checks who got the last input before allowing a focus change
        keybd_event(0xE8, 0, 0, UIntPtr.Zero);
        keybd_event(0xE8, 0, 2, UIntPtr.Zero);
        SetForegroundWindow(hwnd);
        ElevatedHelper.EnsureFocus(hwnd);
        window.Activate();
        search.Focus();

        CssMotion.Open(box, delegate { return IsOpen; }, null);
    }

    void Align(string vertical, string horizontal)
    {
        foreach (var name in new[] { "top", "bottom", "left", "right", "middle", "center" })
            box.Classes.Set(name, name == vertical || name == horizontal);
        holder.HorizontalAlignment = horizontal == "left" ? HorizontalAlignment.Left : horizontal == "right" ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        holder.VerticalAlignment = vertical == "bottom" ? VerticalAlignment.Bottom : VerticalAlignment.Top;
    }

    void Build(string vertical, string horizontal)
    {
        foreach (var name in Classes) box.Classes.Add(name);
        Align(vertical, horizontal);
        var panel = new DockPanel();
        box.Child = panel;
        list = new StartList("runner-results");
        list.RestMouse();
        list.Hovered += delegate(StartRow row) { list.Select(row, false); };
        list.Clicked += delegate(StartRow row) { Activate(row, Modifiers()); };
        //Keep the field still as results come in
        field = BuildHeader(BuildSearch());
        var low = vertical == "bottom" && FieldFollows;
        DockPanel.SetDock(field, low ? Dock.Bottom : Dock.Top);
        panel.Children.Add(field);
        body = BuildBody(list.Root);
        // Fixed height can leave a gap between the field and the results
        body.VerticalAlignment = low ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        panel.Children.Add(body);

        holder.Child = box;

        window = new Window();
        WindowTheme.Attach(window, "runner", "start", Section);
        window.Title = Locale.Get(Section + ".title");
        window.WindowDecorations = WindowDecorations.None;
        window.CanResize = false;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Topmost = true;
        window.Background = Brushes.Transparent;
        window.TransparencyLevelHint = new WindowTransparencyLevel[] { WindowTransparencyLevel.Transparent };
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(-20000, -20000);
        window.Content = holder;
        styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW); };
        Win32Properties.AddWindowStylesCallback(window, styles);
        window.AddHandler(InputElement.KeyDownEvent, new EventHandler<KeyEventArgs>(OnKey), RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerPressedEvent, new EventHandler<PointerPressedEventArgs>(OnOutside), RoutingStrategies.Tunnel);
        window.Deactivated += delegate { if (IsOpen) Leave(); };
        window.Closed += delegate
        {
            windowClosed = true;
            if (styles != null) { Win32Properties.RemoveWindowStylesCallback(window, styles); styles = null; }
            if (!closed) Remove();
        };
        Opened();
    }

    void OnOutside(object sender, PointerPressedEventArgs e)
    {
        if (!box.IsPointerOver) Leave();
    }

    void Limit()
    {
        if (limit <= 0) return;
        var cap = box.MaxHeight;
        if (double.IsNaN(cap) || limit < cap) box.MaxHeight = limit;
    }

    //Try below the caret, then above. Move sideways if neither fits
    void PlaceAt(RECT anchor, RECT work)
    {
        var scale = screen.Scaling;
        var width = (work.right - work.left) / scale;
        var height = (work.bottom - work.top) / scale;
        var top = Math.Max(0, Math.Min(height, (anchor.top - work.top) / scale));
        var bottom = Math.Max(0, Math.Min(height, (anchor.bottom - work.top) / scale));
        var wanted = holder.DesiredSize.Height;
        var room = Math.Max(height - bottom, top);
        var below = height - bottom >= wanted || height - bottom >= top;
        var beside = wanted > room && room < 300;

        var x = (anchor.left - work.left) / scale - box.Margin.Left;
        if (beside) x = (anchor.right - work.left) / scale;
        x = Math.Round(Math.Max(0, Math.Min(x, width - holder.DesiredSize.Width)));
        holder.HorizontalAlignment = HorizontalAlignment.Left;

        if (beside)
        {
            holder.Margin = new Thickness(x, Math.Max(0, Math.Round(height - wanted)), 0, 0);
            holder.MaxHeight = height;
            return;
        }
        if (wanted > room)
        {
            limit = Math.Floor(room - box.Margin.Top - box.Margin.Bottom);
            Limit();
        }
        if (below)
        {
            holder.Margin = new Thickness(x, Math.Round(bottom), 0, 0);
            holder.MaxHeight = height - Math.Round(bottom);
            return;
        }
        //Keep the field next to the caret and grow up
        holder.VerticalAlignment = VerticalAlignment.Bottom;
        holder.Margin = new Thickness(x, 0, 0, Math.Round(height - top));
        holder.MaxHeight = Math.Round(top);
        if (FieldFollows)
        {
            DockPanel.SetDock(field, Dock.Bottom);
            body.VerticalAlignment = VerticalAlignment.Bottom;
        }
        if (box.Classes.Contains("top"))
        {
            box.Classes.Remove("top");
            box.Classes.Add("bottom");
        }
        CssMotion.Place(box);
    }

    Control BuildSearch()
    {
        var field = new ShellBox();
        field.Classes.Add("runner-search");
        var content = new DockPanel();
        field.Child = content;
        var icon = IconView.Glyph("\uE721");
        icon.Classes.Add("runner-search-icon");
        content.Children.Add(icon);

        hint.Text = Hint;
        hint.Classes.Add("runner-hint");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;

        search.Classes.Add("runner-search-input");
        search.ContextMenu = null;
        search.VerticalAlignment = VerticalAlignment.Center;
        search.TextChanged += delegate
        {
            hint.IsVisible = search.Text.Length == 0;
            if (IsOpen) Fill();
        };
        var layers = new Grid();
        layers.Children.Add(hint);
        layers.Children.Add(search);
        content.Children.Add(layers);
        return field;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (HandleKey(e)) return;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (e.Key == Key.Escape)
        {
            if (search.Text.Length > 0) search.Text = "";
            else Leave();
        }
        else if (e.Key == Key.Down || (e.Key == Key.Tab && !shift)) list.Step(1);
        else if (e.Key == Key.Up || e.Key == Key.Tab) list.Step(-1);
        else if (e.Key == Key.Enter) Activate(list.Current, e.KeyModifiers);
        else e.Handled = false;
    }

    // Wait for :exiting transitions before hiding the window
    protected void Leave()
    {
        if (leaving || closed) return;
        leaving = true;
        exit = CssMotion.Exit(box, delegate
        {
            if (closed) return;
            // A newly launched app may already have focus
            if (GetForegroundWindow() == hwnd && Native.IsWindowVisible(before) && !IsIconic(before)) SetForegroundWindow(before);
            var after = afterClose;
            var target = before;
            Remove();
            // Only send input to the original window
            if (after != null && GetForegroundWindow() == target) after();
        });
    }

    void Remove()
    {
        if (closed) return;
        if (exit != null) { CssMotion.Cancel(exit); exit = null; }
        if (open == this) open = null;
        afterClose = null;
        if (prepared == this && !windowClosed)
        {
            window.Hide();
            leaving = false;
            CssMotion.Place(box);
            Reset();
            return;
        }
        if (prepared == this) prepared = null;
        closed = true;
        Removed();
        if (styles != null && window != null) { Win32Properties.RemoveWindowStylesCallback(window, styles); styles = null; }
        if (!windowClosed && window != null) window.Close();
    }
}