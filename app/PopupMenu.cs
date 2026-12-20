using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace u5shell;

public class MenuEntry
{
    public string Text;
    public Action Run;
    public IImage Icon;
    public string Symbol;

    public MenuEntry(string text, Action run)
    {
        Text = text;
        Run = run;
    }

    public MenuEntry(string text, Action run, string symbol) : this(text, run)
    {
        Symbol = symbol;
    }

    public static MenuEntry Line()
    {
        return new MenuEntry("", null);
    }
}

public class PopupMenu : Window
{
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr h);

    bool closing;
    static PopupMenu open;
    ShellBox root;

    public static void CloseOpen()
    {
        if (open != null) open.Dismiss();
    }

    public PopupMenu(List<MenuEntry> entries)
    {
        WindowTheme.Attach(this, "menu");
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
        Win32Properties.AddWindowStylesCallback(this, delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW); });

        root = new ShellBox();
        root.Classes.Add("menu");
        var stack = new StackPanel();
        root.Child = stack;
        foreach (var entry in entries)
            stack.Children.Add(BuildEntry(entry));
        Content = root;

        Deactivated += delegate { Dismiss(); };
        open = this;
        Closing += delegate { closing = true; };
        Closed += delegate { if (open == this) open = null; };
        KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Dismiss();
        };
    }

    Control BuildEntry(MenuEntry entry)
    {
        var border = new ShellBox();
        if (entry.Run == null && entry.Text.Length == 0)
        {
            border.Classes.Add("menu-separator");
            return border;
        }

        var text = new TextBlock();
        text.Text = entry.Text;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.VerticalAlignment = VerticalAlignment.Center;
        if (entry.Run == null)
        {
            border.Child = text;
            border.Classes.Add("menu-title");
            return border;
        }

        var icon = new IconView();
        icon.Classes.Add("menu-icon");
        icon.Source = entry.Icon;
        if (entry.Symbol != null) icon.Text = entry.Symbol;
        var content = new DockPanel();
        content.Children.Add(icon);
        content.Children.Add(text);
        border.Child = content;
        var line = new Grid();
        line.Background = Brushes.Transparent;
        line.Children.Add(border);
        border.Classes.Add("menu-item");
        line.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            Dismiss();
            if (entry.Run != null) entry.Run();
        };
        return line;
    }

    void Dismiss()
    {
        if (!closing) Close();
    }

    public void ShowAt(RECT button, string edge, ScreenInfo screen)
    {
        int w;
        int h;
        ShowHidden(out w, out h);
        var gap = (int)Math.Round(2 * RenderScaling);
        if (edge == "top") button.bottom += gap;
        else if (edge == "bottom") button.top -= gap;
        else if (edge == "left") button.right += gap;
        else button.left -= gap;
        var r = Beside(button, edge, w, h, screen);
        Place(r.left, r.top, w, h, screen);
    }

    public static RECT Against(RECT button, RECT panel, string edge)
    {
        if (panel.right <= panel.left || panel.bottom <= panel.top) return button;
        if (edge == "top") button.bottom = panel.bottom;
        else if (edge == "bottom") button.top = panel.top;
        else if (edge == "left") button.right = panel.right;
        else button.left = panel.left;
        return button;
    }

    public static RECT Beside(RECT button, string edge, int w, int h, ScreenInfo screen)
    {
        var x = (button.left + button.right - w) / 2;
        var y = (button.top + button.bottom - h) / 2;
        if (edge == "top") y = button.bottom;
        else if (edge == "bottom") y = button.top - h;
        else if (edge == "left") x = button.right;
        else x = button.left - w;
        return Fit(x, y, w, h, screen);
    }

    static RECT Fit(int x, int y, int w, int h, ScreenInfo screen)
    {
        var r = new RECT();
        r.left = Math.Max(screen.Left, Math.Min(x, screen.Right - w));
        r.top = Math.Max(screen.Top, Math.Min(y, screen.Bottom - h));
        r.right = r.left + w;
        r.bottom = r.top + h;
        return r;
    }

    public RECT ShowFrom(Native.POINT mouse, ScreenInfo screen)
    {
        int w;
        int h;
        ShowHidden(out w, out h);
        return Place(mouse.X, mouse.Y + h > screen.Bottom ? mouse.Y - h : mouse.Y, w, h, screen);
    }

    public void ShowCentered(ScreenInfo screen)
    {
        int w;
        int h;
        ShowHidden(out w, out h);
        Place(screen.Left + (screen.Width - w) / 2, screen.Top + (screen.Height - h) / 2, w, h, screen);
    }

    void ShowHidden(out int w, out int h)
    {
        CssMotion.Place(root);
        Show();
        UpdateLayout();
        var scale = RenderScaling;
        w = (int)Math.Ceiling(ClientSize.Width * scale);
        h = (int)Math.Ceiling(ClientSize.Height * scale);
    }

    RECT Place(int x, int y, int w, int h, ScreenInfo screen)
    {
        var r = Fit(x, y, w, h, screen);
        var hwnd = Win32Window.Handle(this);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, r.left, r.top, w, h, Native.SWP_NOACTIVATE);
        SetForegroundWindow(hwnd);
        ElevatedHelper.EnsureFocus(hwnd);
        CssMotion.Open(root, delegate { return !closing; }, null);
        return r;
    }
}