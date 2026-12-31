using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace u5shell;

public static class WinKey
{
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vk);

    const int VK_LWIN = 0x5B;
    const int VK_RWIN = 0x5C;

    const int ModSuper = 1;
    const int ModCtrl = 2;
    const int ModAlt = 4;
    const int ModShift = 8;

    class Bind
    {
        public int Mods;
        public int Vk;
        public bool Release;
        public string Action;
        public string Args;
    }

    public static Action<string> Log;

    // Run unknown commands as programs
    static readonly string[] Actions = { "start", "runner", "clipboard", "emoji", "zoom_in", "zoom_out", "zoom_reset", "show_desktop", "pass", "block" };

    // After a shortcut, releasing Win alone shouldn't open Start
    public static void Used()
    {
        alone = false;
    }

    static List<Bind> binds = new List<Bind>();
    static Bind winAlone;

    static IntPtr hook = IntPtr.Zero;
    static HookProc proc;
    static bool down;
    static bool alone;
    // Last standalone Win press
    static long seen = -1000;
    //Suppress the matching key-up too
    static HashSet<int> swallowed = new HashSet<int>();

    //Windows routes Win and Ctrl+Esc to TaskHost for Start
    public static void FromShell()
    {
        if (winAlone == null || Environment.TickCount64 - seen < 500) return;
        Dispatcher.UIThread.Post(delegate { Run(winAlone); });
    }

    public static void Start()
    {
        if (hook != IntPtr.Zero) return;
        proc = OnKey;
        hook = SetWindowsHookExW(13, proc, GetModuleHandleW(null), 0);
    }

    public static void Stop()
    {
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    //Read binding_* and command_* from [command]
    public static void SetBinds(List<string> lines)
    {
        var list = new List<Bind>();
        Bind win = null;
        // Pair binding_NAME with command_NAME like Wayfire does
        var commands = new Dictionary<string, string>();
        var bindings = new List<KeyValuePair<string, string>>();
        foreach (var line in lines)
        {
            var eq = line.IndexOf('=');
            var name = line.Substring(0, eq).Trim().ToLowerInvariant();
            var value = line.Substring(eq + 1).Trim();
            if (name.StartsWith("command_")) commands[name.Substring(8)] = value;
            else bindings.Add(new KeyValuePair<string, string>(name.Substring(8), value));
        }
        //  Accept comma-separated shortcuts and repeated bindings
        foreach (var pair in bindings)
        {
            string command;
            if (!commands.TryGetValue(pair.Key, out command)) command = "";
            foreach (var keys in pair.Value.Split(','))
            {
                var w = ParseWayfire(keys, command);
                if (w == null)
                {
                    if (Log != null) Log("keys: not understood: binding_" + pair.Key + " = " + keys.Trim() + " / " + command);
                    continue;
                }
                list.Add(w);
                if (w.Release && w.Mods == ModSuper && w.Action == "start") win = w;
            }
        }
        binds = list;
        winAlone = win;
    }

    static Bind ParseWayfire(string binding, string command)
    {
        var b = new Bind();
        command = command.Trim();
        if (command.Length == 0) return null;
        var lower = command.ToLowerInvariant();
        b.Action = Array.IndexOf(Actions, lower) >= 0 ? lower : "exec";
        b.Args = b.Action == "exec" ? command : "";
        foreach (var t in binding.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var n = t.ToLowerInvariant();
            if (n == "<super>") b.Mods |= ModSuper;
            else if (n == "<ctrl>") b.Mods |= ModCtrl;
            else if (n == "<alt>") b.Mods |= ModAlt;
            else if (n == "<shift>") b.Mods |= ModShift;
            else if (b.Vk == 0)
            {
                var key = t.ToUpperInvariant();
                if (key.StartsWith("KEY_")) key = key.Substring(4);
                if (key == "LEFTMETA") key = "SUPER_L";
                else if (key == "RIGHTMETA") key = "SUPER_R";
                else if (key == "SYSRQ") key = "PRINT";
                b.Vk = KeyCode(key);
                if (b.Vk == 0) return null;
            }
            else return null;
        }
        // A lone Win fires on release
        if (b.Vk == 0 && b.Mods == ModSuper)
        {
            b.Vk = VK_LWIN;
            b.Release = true;
        }
        return b.Vk == 0 ? null : b;
    }

    static int KeyCode(string name)
    {
        var n = name.ToUpperInvariant();
        if (n.Length == 1 && ((n[0] >= 'A' && n[0] <= 'Z') || (n[0] >= '0' && n[0] <= '9'))) return n[0];
        int f;
        if (n.Length > 1 && n[0] == 'F' && int.TryParse(n.Substring(1), out f) && f >= 1 && f <= 24) return 0x70 + f - 1;
        switch (n)
        {
            case "SUPER": case "SUPER_L": case "WIN": return VK_LWIN;
            case "SUPER_R": return VK_RWIN;
            case "TAB": return 0x09;
            case "ENTER": case "RETURN": return 0x0D;
            case "ESC": case "ESCAPE": return 0x1B;
            case "SPACE": return 0x20;
            case "PAGEUP": case "PRIOR": return 0x21;
            case "PAGEDOWN": case "NEXT": return 0x22;
            case "END": return 0x23;
            case "HOME": return 0x24;
            case "LEFT": return 0x25;
            case "UP": return 0x26;
            case "RIGHT": return 0x27;
            case "DOWN": return 0x28;
            case "PRINT": case "PRINTSCREEN": return 0x2C;
            case "INSERT": return 0x2D;
            case "DELETE": return 0x2E;
            case "SEMICOLON": return 0xBA;
            case "EQUAL": case "PLUS": return 0xBB;
            case "MINUS": return 0xBD;
            case "KPPLUS": return 0x6B;
            case "KPMINUS": return 0x6D;
            case "DOT": case "PERIOD": return 0xBE;
        }
        return 0;
    }

    static bool Modifier(int vk)
    {
        return vk == 0x10 || vk == 0x11 || vk == 0x12 || (vk >= 0xA0 && vk <= 0xA5);
    }

    static int Mods(KeyPress k)
    {
        var m = 0;
        if (k.WinHeld) m |= ModSuper;
        if (GetAsyncKeyState(0x11) < 0) m |= ModCtrl;
        if (k.Alt || GetAsyncKeyState(0x12) < 0) m |= ModAlt;
        if (k.Shift) m |= ModShift;
        return m;
    }

    static void Run(Bind b)
    {
        if (b.Action == "start")
        {
            StartMenu.Toggle();
            return;
        }
        if (b.Action == "runner")
        {
            Runner.Toggle();
            return;
        }
        if (b.Action == "clipboard")
        {
            ClipboardPopup.Toggle();
            return;
        }
        if (b.Action == "emoji")
        {
            EmojiPopup.Toggle();
            return;
        }
        if (b.Action == "show_desktop")
        {
            ShowDesktop.Toggle();
            return;
        }
        if (b.Action == "zoom_in" || b.Action == "zoom_out")
        {
            Magnifier.Zoom(b.Action == "zoom_in" ? 120 : -120);
            return;
        }
        if (b.Action == "zoom_reset")
        {
            Magnifier.Reset();
            return;
        }
        if (b.Action != "exec") return;
        try
        {
            var text = b.Args;
            var file = text;
            var args = "";
            if (text.StartsWith("\""))
            {
                var end = text.IndexOf('"', 1);
                if (end > 0)
                {
                    file = text.Substring(1, end - 1);
                    args = text.Substring(end + 1).Trim();
                }
            }
            else
            {
                var space = text.IndexOf(' ');
                if (space > 0)
                {
                    file = text.Substring(0, space);
                    args = text.Substring(space + 1).Trim();
                }
            }
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            if (Log != null) Log("keys: " + b.Args + " failed: " + e.Message);
        }
    }

    static IntPtr OnKey(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var k = KeyPress.FromHook(w, l);
            if (!k.Handled && Handle(k)) return new IntPtr(1);
        }
        return CallNextHookEx(hook, code, w, l);
    }

    // Return true to swallow the key
    public static bool Handle(KeyPress k)
    {
        if (k.Vk == KeyPress.Unused) return false;
        if (!k.Down && swallowed.Remove(k.Vk)) return true;
        var isWin = k.Vk == VK_LWIN || k.Vk == VK_RWIN;

        if (!isWin && k.Down && !Modifier(k.Vk))
        {
            alone = false;
            var mods = Mods(k);
            Bind found = null;
            foreach (var b in binds)
                if (!b.Release && b.Vk == k.Vk && b.Mods == mods) { found = b; break; }
            if (found != null && found.Action == "pass") return false;
            if (found != null)
            {
                var first = swallowed.Add(k.Vk);
                // Only a new physical press should toggle the desktop.
                if (!first && found.Action == "show_desktop") return true;
                // Without another key Windows treats Win-up as a request for Start
                if (first && (mods & ModSuper) != 0) k.PressUnused();
                Dispatcher.UIThread.Post(delegate { Run(found); });
                return true;
            }
            return false;
        }
        if (!isWin)
        {
            if (k.Vk != KeyPress.Unused) alone = false;
            return false;
        }
        if (winAlone == null) return false;
        seen = Environment.TickCount64;
        if (k.Down)
        {
            // Don't reset alone on auto-repeat
            if (!down) alone = !k.Others;
            down = true;
            return false;
        }
        if (down && alone && !k.Others)
        {
            // Keep Explorer's Start menu closed
            k.PressUnused();
            var run = winAlone;
            Dispatcher.UIThread.Post(delegate { Run(run); });
        }
        down = false;
        return false;
    }
}
