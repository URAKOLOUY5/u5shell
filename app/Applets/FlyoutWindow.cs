using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace u5shell;

public abstract class FlyoutWindow : Window
{
    [DllImport("user32.dll")]
    protected static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    protected const int Away = -20000;
    protected readonly ScreenInfo screen;
    protected IntPtr hwnd;
    protected double scale = 1;
    protected bool closing;
    protected bool leaving;
    protected virtual TextBox Search => null;
    internal bool IsOpen => IsVisible && !leaving && !closing;

    protected FlyoutWindow(ScreenInfo screen, bool glass = false)
    {
        this.screen = screen;
        Prepare(this);
        Win32Properties.CustomWindowStylesCallback styles = (style, ex) => (style, ex | (uint)Native.WS_EX_TOOLWINDOW);
        Win32Window.AddStylesCallback(this, styles);
        Opened += delegate
        {
            hwnd = Win32Window.Handle(this);
            if (glass && hwnd != IntPtr.Zero) Native.ExtendGlass(hwnd);
        };
        Closing += delegate { closing = true; };
        Closed += delegate
        {
            FlyoutManager.Forget(this);
            Win32Window.RemoveStylesCallback(this, styles);
            hwnd = IntPtr.Zero;
        };
        Deactivated += delegate { OnFocusLost(); };
        AddHandler(KeyDownEvent, delegate(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (!string.IsNullOrEmpty(Search?.Text)) Search.Text = "";
            else Dismiss();
        }, RoutingStrategies.Tunnel);
    }

    protected static void Prepare(Window w)
    {
        w.WindowDecorations = WindowDecorations.None;
        w.CanResize = false;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Topmost = true;
        w.Background = Brushes.Transparent;
        w.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Position = new PixelPoint(Away, Away);
    }

    public abstract void ShowAt(RECT button, RECT panel, string edge);
    public abstract void Dismiss();
    protected virtual void OnFocusLost() => Dismiss();

    protected void ShowWindow()
    {
        if (!IsVisible) Show();
        if (hwnd == IntPtr.Zero) hwnd = Win32Window.Handle(this);
        scale = RenderScaling;
    }

    protected void TakeFocus(bool opening = false)
    {
        if (hwnd != IntPtr.Zero)
        {
            if (opening)
            {
                // Windows gives the last input recipient foreground rights
                keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                keybd_event(0xE8, 0, 2, UIntPtr.Zero);
            }
            SetForegroundWindow(hwnd);
            ElevatedHelper.EnsureFocus(hwnd);
        }
        Activate();
        Search?.Focus();
    }

    protected void MoveTo(int x, int y)
    {
        if (hwnd != IntPtr.Zero)
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
    }

    // Anchor the nearest corner to the panel button
    protected (bool growRight, bool growUp) PlaceInCorner(RECT button, RECT panel, string edge, double width, double height)
    {
        var w = (int)Math.Ceiling(width * scale);
        var h = (int)Math.Ceiling(height * scale);
        var nearLeft = (button.left + button.right) / 2 < (screen.Left + screen.Right) / 2;
        var nearTop = (button.top + button.bottom) / 2 < (screen.Top + screen.Bottom) / 2;
        var x = nearLeft ? screen.Left : screen.Right - w;
        var y = nearTop ? screen.Top : screen.Bottom - h;
        if (edge == "top") y = panel.bottom;
        else if (edge == "bottom") y = panel.top - h;
        else if (edge == "left") x = panel.right;
        else x = panel.left - w;
        x = Math.Max(screen.Left, Math.Min(x, screen.Right - w));
        y = Math.Max(screen.Top, Math.Min(y, screen.Bottom - h));
        MoveTo(x, y);
        return (edge == "left" || (edge != "right" && nearLeft), edge == "bottom" || (edge != "top" && !nearTop));
    }
}
