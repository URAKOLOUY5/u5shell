using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public static class KeyboardIndicator
{
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")]
    static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")]
    static extern bool PostMessageW(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);

    // Use the foreground window's keyboard layout
    public static string Current()
    {
        var hwnd = GetForegroundWindow();
        uint pid;
        var thread = hwnd == IntPtr.Zero ? 0 : GetWindowThreadProcessId(hwnd, out pid);
        var lang = (int)((long)GetKeyboardLayout(thread) & 0xFFFF);
        try
        {
            var name = new CultureInfo(lang).Name; //e.g. en-US or uk-UA
            var dash = name.LastIndexOf('-');
            if (dash >= 0) return name.Substring(dash + 1).ToUpperInvariant();
            return name.ToUpperInvariant();
        }
        catch
        {
            return "??";
        }
    }

    // WM_INPUTLANGCHANGEREQUEST with INPUTLANGCHANGE_FORWARD
    public static void Next()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd != IntPtr.Zero) PostMessageW(hwnd, 0x50, new IntPtr(2), IntPtr.Zero);
    }

    // Hide both versions of the Windows language bar
    public static void HideLangBar()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\CTF\LangBar"))
                key.SetValue("ShowStatus", 3, Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch
        {
        }
    }

    // Scale long layout codes down to fit a tray icon
    public static Control Build(int gap, string edge, Action<DispatcherTimer> keep)
    {
        var text = new TextBlock();
        text.Classes.Add("tray-keyboard-text");
        text.Text = Current();

        var fit = new Viewbox();
        fit.StretchDirection = StretchDirection.DownOnly;
        fit.Child = text;
        var box = new Grid();
        box.Bind(Layoutable.WidthProperty, box.GetObservable(TextElement.FontSizeProperty));
        box.Bind(Layoutable.HeightProperty, box.GetObservable(TextElement.FontSizeProperty));
        box.VerticalAlignment = VerticalAlignment.Center;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(fit);

        var glyph = new Border();
        glyph.Classes.Add("tray-glyph");
        glyph.Background = ScrollArea.Touchable;
        glyph.Child = box;
        var border = new ShellBox();
        border.Classes.Add("tray-icon");
        border.Classes.Add("keyboard");
        border.Child = glyph;
        border.VerticalAlignment = VerticalAlignment.Stretch;
        border.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(border, Locale.Get("devices.keyboard"));
        border.PointerReleased += delegate(object s, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) Next();
        };

        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += delegate
        {
            var now = Current();
            if (text.Text != now) text.Text = now;
        };
        timer.Start();
        keep(timer);

        // Keep spacing outside the styled button
        var half = gap / 2.0;
        var wrapper = new Border();
        wrapper.VerticalAlignment = VerticalAlignment.Stretch;
        wrapper.Margin = PanelSettings.IsVertical(edge) ? new Thickness(0, half, 0, half) : new Thickness(half, 0, half, 0);
        wrapper.Child = border;
        return wrapper;
    }
}