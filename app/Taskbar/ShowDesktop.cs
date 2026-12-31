using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

static class ShowDesktop
{
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    // Keep the real desktop at the bottom. Only the shell's wallpaper copies fade.
    const int FadeMs = 90;
    static readonly List<Surface> surfaces = new();
    static IDisposable pendingHide;
    static bool peeking;
    static IntPtr previous;
    public static bool Shown { get; private set; }
    public static event Action Changed;

    sealed class Surface : Window
    {
        internal readonly ScreenInfo Screen;
        internal readonly PanelWindow Panel;
        internal readonly Border Wallpaper;
        readonly Win32Properties.CustomWindowStylesCallback styles;

        internal Surface(ScreenInfo screen, Border source, PanelWindow panel)
        {
            Screen = screen;
            Panel = panel;
            WindowDecorations = WindowDecorations.None;
            CanResize = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = screen.Bounds.Position;
            Width = screen.Width / screen.Scaling;
            Height = screen.Height / screen.Scaling;
            const uint WS_EX_APPWINDOW = 0x40000;
            styles = (style, ex) => (style, (ex & ~WS_EX_APPWINDOW) | Native.WS_EX_TOOLWINDOW);
            Win32Properties.AddWindowStylesCallback(this, styles);

            // Share the decoded bitmap with DesktopWindow, including the configured fit.
            Wallpaper = new Border
            {
                Background = source.Background ?? Brushes.Black,
                Child = new Border { Background = (source.Child as Border)?.Background },
                Opacity = 0,
                Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = Visual.OpacityProperty,
                        Duration = TimeSpan.FromMilliseconds(FadeMs),
                        Easing = new CubicEaseOut()
                    }
                }
            };
            Content = Wallpaper;
            Activated += delegate { Panel?.RevealForStart(); };
            Deactivated += delegate { Dispatcher.UIThread.Post(CheckFocus); };
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                Dismiss(true);
            };
            Closing += delegate(object sender, WindowClosingEventArgs e)
            {
                if (e.CloseReason != WindowCloseReason.WindowClosing || !surfaces.Contains(this)) return;
                e.Cancel = true;
                Dismiss(true);
            };
            Closed += delegate { Win32Properties.RemoveWindowStylesCallback(this, styles); };
        }

        internal void Reveal()
        {
            if (!IsVisible) Show();
            // The first show can start with the primary monitor's scale.
            var hwnd = Win32Window.Handle(this);
            if (hwnd != IntPtr.Zero)
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, Screen.Left, Screen.Top, Screen.Width, Screen.Height, Native.SWP_NOACTIVATE);
            Wallpaper.Opacity = 1;
            Panel?.RevealForStart();
        }
    }

    internal static Window Add(ScreenInfo screen, Border source, PanelWindow panel)
    {
        var view = new Surface(screen, source, panel);
        surfaces.Add(view);
        return view;
    }

    internal static void Reset()
    {
        if (Shown || peeking) Dismiss(true);
        pendingHide?.Dispose();
        pendingHide = null;
        previous = IntPtr.Zero;
        var old = surfaces.ToArray();
        surfaces.Clear();
        foreach (var view in old) view.Close();
    }

    public static void Peek(bool enable)
    {
        if (Shown || peeking == enable || surfaces.Count == 0) return;
        if (!enable)
        {
            Dismiss(false);
            return;
        }
        peeking = true;
        Reveal();
    }

    public static void Toggle()
    {
        if (Shown)
        {
            Dismiss(true);
            return;
        }
        if (surfaces.Count == 0) return;
        var primary = surfaces.Find(view => view.Screen.Primary) ?? surfaces[0];
        var active = primary.TryGetPlatformHandle()?.HandleDescriptor == "HWND" ? GetForegroundWindow() : IntPtr.Zero;
        if (active != IntPtr.Zero && !surfaces.Exists(view => Win32Window.Handle(view) == active)) previous = active;
        Shown = true;
        if (!peeking) Reveal();
        peeking = false;
        foreach (var view in surfaces) view.Wallpaper.IsHitTestVisible = true;
        primary.Activate();
        var hwnd = Win32Window.Handle(primary);
        if (hwnd != IntPtr.Zero && active != IntPtr.Zero && GetForegroundWindow() == active)
            ElevatedHelper.EnsureFocus(hwnd);
        Dispatcher.UIThread.Post(CheckFocus, DispatcherPriority.Background);
        Changed?.Invoke();
    }

    // Never leave an opaque, topmost surface over an app that received keyboard focus.
    static void CheckFocus()
    {
        if (Shown && !surfaces.Exists(view => view.IsActive)) Dismiss(false);
    }

    static void Reveal()
    {
        pendingHide?.Dispose();
        pendingHide = null;
        OverlayWindow.Instance?.SetDesktopHidden(true);
        foreach (var view in surfaces)
        {
            view.Wallpaper.IsHitTestVisible = Shown;
            view.Reveal();
        }
    }

    static void Dismiss(bool returnFocus)
    {
        if (!Shown && !peeking) return;
        var wasShown = Shown;
        Shown = peeking = false;
        if (returnFocus && wasShown && previous != IntPtr.Zero && Native.IsWindowVisible(previous) &&
            !IsIconic(previous) && surfaces.Exists(view => view.IsActive))
            SetForegroundWindow(previous);
        foreach (var view in surfaces)
        {
            view.Wallpaper.IsHitTestVisible = false;
            view.Wallpaper.Opacity = 0;
        }
        pendingHide = DispatcherTimer.RunOnce(delegate
        {
            pendingHide = null;
            previous = IntPtr.Zero;
            foreach (var view in surfaces)
            {
                view.Hide();
                view.Panel?.StartClosed();
            }
        }, TimeSpan.FromMilliseconds(FadeMs + 16));
        OverlayWindow.Instance?.SetDesktopHidden(false);
        if (wasShown) Changed?.Invoke();
    }
}
