using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace u5shell;

static class ShowDesktop
{
    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr h, int cmd);

    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr h, int index);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);

    const int SW_MINIMIZE = 6;
    const int SW_RESTORE = 9;

    // Windows minimized by the last Win+D, top first, plus the old focus
    static List<IntPtr> hidden = new List<IntPtr>();
    static IntPtr focused;
    // Wait for restore to finish
    static DispatcherTimer waiting;

    // We still have windows to restore on the next Win+D
    public static bool Shown
    {
        get { return hidden.Count > 0 && !TaskHost.Instance.Windows.Exists(delegate(TaskWindow w) { return !w.Info.Minimized; }); }
    }

    public static void Toggle()
    {
        if (waiting != null) waiting.Stop();
        var front = GetForegroundWindow();
        var open = new List<IntPtr>();
        foreach (var w in WindowList.Enumerate())
            if (!w.Minimized) open.Add(w.Handle);

        if (open.Count > 0)
        {
            hidden = open;
            focused = front;
            // Minimize bottom up to avoid bringing other windows forward
            for (var i = open.Count - 1; i >= 0; i--)
                if (!ElevatedHelper.Minimize(open[i])) ShowWindowAsync(open[i], SW_MINIMIZE);
            // Minimizing sends each window to the bottom. Fix the reversed Alt+Tab order.
            AfterSettled(open, delegate(IntPtr h) { return !IsIconic(h); }, delegate { Stack(open, false); });
            return;
        }

        //Put the focused window first and keep the rest in order
        var back = hidden;
        hidden = new List<IntPtr>();
        back.RemoveAll(delegate(IntPtr h) { return !IsWindow(h); });
        if (back.Remove(focused)) back.Insert(0, focused);
        if (back.Count == 0) return;
        for (var i = back.Count - 1; i >= 0; i--)
            if (!ElevatedHelper.Restore(back[i])) ShowWindowAsync(back[i], SW_RESTORE);

        //  A slow app can restore on top. Recheck the order after all windows return.
        AfterSettled(back, IsIconic, delegate { Stack(back, true); });
    }

    // Run done after a second at most, then once more after a short delay
    static void AfterSettled(List<IntPtr> windows, Predicate<IntPtr> pending, Action done)
    {
        var ticks = 0;
        var settled = 0;
        waiting = new DispatcherTimer();
        waiting.Interval = TimeSpan.FromMilliseconds(50);
        waiting.Tick += delegate
        {
            if (++ticks < 20 && windows.Exists(delegate(IntPtr h) { return IsWindow(h) && pending(h); })) return;
            if (++settled < 4) return;
            waiting.Stop();
            windows.RemoveAll(delegate(IntPtr h) { return !IsWindow(h); });
            if (windows.Count > 0) done();
        };
        waiting.Start();
    }

    // Stack each window just below the previous one. Only raise the first if focus was requested.
    static void Stack(List<IntPtr> windows, bool focus)
    {
        if (focus)
        {
            SetForegroundWindow(windows[0]);
            ElevatedHelper.EnsureFocus(windows[0]);
        }
        var above = IntPtr.Zero;
        foreach (var h in windows)
        {
            // Placing a window after a topmost one can make it topmost too
            if ((GetWindowLong(h, -20) & 0x8) != 0) continue;
            // Only change Z order. Don't wait for hung apps
            if (above != IntPtr.Zero) SetWindowPos(h, above, 0, 0, 0, 0, 0x4013);
            above = h;
        }
    }
}