using System;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;
using Avalonia.Platform;

namespace u5shell;

public static class Win32Window
{
    public static IntPtr Handle(TopLevel top)
    {
        if (top == null) return IntPtr.Zero;
        var handle = top.TryGetPlatformHandle();
        return handle == null ? IntPtr.Zero : handle.Handle;
    }

    public static void AddStylesCallback(TopLevel top, Win32Properties.CustomWindowStylesCallback callback)
    {
        Win32Properties.AddWindowStylesCallback(top, callback);
    }

    public static void RemoveStylesCallback(TopLevel top, Win32Properties.CustomWindowStylesCallback callback)
    {
        Win32Properties.RemoveWindowStylesCallback(top, callback);
    }

    sealed class WindowHooks
    {
        public ImmutableArray<Win32Properties.CustomWndProcHookCallback> Handlers = [];

        // Avalonia only returns the last hook's result. Keep the one that handled the message.
        public nint Dispatch(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
        {
            foreach (var handler in Handlers)
            {
                var result = handler(hwnd, msg, wParam, lParam, ref handled);
                if (handled) return result;
            }
            return 0;
        }
    }

    static readonly ConditionalWeakTable<TopLevel, WindowHooks> hooks = new();

    public static void AddHook(TopLevel top, Win32Properties.CustomWndProcHookCallback hook)
    {
        var group = hooks.GetOrCreateValue(top);
        if (group.Handlers.IsEmpty) Win32Properties.AddWndProcHookCallback(top, group.Dispatch);
        group.Handlers = group.Handlers.Add(hook);
    }

    public static void RemoveHook(TopLevel top, Win32Properties.CustomWndProcHookCallback hook)
    {
        if (!hooks.TryGetValue(top, out var group)) return;
        group.Handlers = group.Handlers.Remove(hook);
        if (!group.Handlers.IsEmpty) return;
        Win32Properties.RemoveWndProcHookCallback(top, group.Dispatch);
        hooks.Remove(top);
    }

    [DllImport("user32.dll")]
    static extern bool ClientToScreen(IntPtr hwnd, ref Native.POINT p);

    static readonly ConditionalWeakTable<Window, Win32Properties.CustomWndProcHookCallback> hitTests = new();

    public static void MakeClickThrough(Window window)
    {
        if (hitTests.TryGetValue(window, out _)) return;
        Win32Properties.CustomWndProcHookCallback hook = delegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != 0x84) return IntPtr.Zero;
            var lp = lParam.ToInt64();
            int sx = (short)(lp & 0xFFFF);
            int sy = (short)((lp >> 16) & 0xFFFF);
            var origin = new Native.POINT();
            if (!ClientToScreen(hwnd, ref origin)) return IntPtr.Zero;
            var scale = window.RenderScaling;
            if (scale <= 0) scale = 1;
            var pt = new Point((sx - origin.X) / scale, (sy - origin.Y) / scale);
            var hit = window.InputHitTest(pt);
            if (!Opaque(window, hit))
            {
                handled = true;
                return new IntPtr(-1);
            }
            return IntPtr.Zero;
        };
        AddHook(window, hook);
        hitTests.Add(window, hook);
        window.Closed += delegate
        {
            RemoveHook(window, hook);
            hitTests.Remove(window);
        };
    }

    static bool Opaque(Window window, IInputElement hit)
    {
        var v = hit as Visual;
        if (v == null || v == window) return false;
        var content = window.Content as Visual;
        if (content == null) return false;
        return v == content || content.IsVisualAncestorOf(v);
    }
}