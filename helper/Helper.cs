using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace u5shell
{
    class Helper : NativeWindow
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
        static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vk);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr h);

        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr h);

        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr h);

        [DllImport("user32.dll")]
        static extern bool ShowWindowAsync(IntPtr h, int cmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowW(string cls, string title);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint RegisterWindowMessageW(string name);

        [DllImport("user32.dll")]
        static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll")]
        static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint msg, uint action, IntPtr info);

        const int VK_TAB = 0x09;
        const int VK_LWIN = 0x5B;
        const int VK_RWIN = 0x5C;
        const int VK_LMENU = 0xA4;
        const int VK_RMENU = 0xA5;
        const int VK_UNUSED = 0xE8;
        // Only forward switcher keys here. Never forward typed text
        static readonly int[] SwitcherKeys = { 0x0D, 0x1B, 0x20, 0x25, 0x26, 0x27, 0x28, 0x2E };

        readonly uint helloMessage = RegisterWindowMessageW(HelperProtocol.HelloMessage);
        readonly uint keyMessage = RegisterWindowMessageW(HelperProtocol.KeyMessage);
        readonly uint windowMessage = RegisterWindowMessageW(HelperProtocol.WindowMessage);

        readonly uint wheelMessage = RegisterWindowMessageW(HelperProtocol.WheelMessage);

        IntPtr mouseHook;
        HookProc mouseProc;
        IntPtr client;
        Process clientProcess;
        int clientLevel;
        DateTime alone = DateTime.UtcNow;

        IntPtr hook;
        HookProc proc;
        uint checkedProcess;
        bool checkedHigher;
        bool switcherOpen;
        bool winHeld;
        // Swallow key-up if we swallowed key-down
        HashSet<int> swallowed = new HashSet<int>();

        public void Run()
        {
            CreateParams p = new CreateParams();
            p.Caption = HelperProtocol.ProcessName;
            CreateHandle(p);
            //Windows blocks messages from lower integrity levels by default
            ChangeWindowMessageFilterEx(Handle, windowMessage, 1, IntPtr.Zero);

            proc = OnKey;
            hook = SetWindowsHookExW(13, proc, GetModuleHandleW(null), 0);
            mouseProc = OnMouse;
            mouseHook = SetWindowsHookExW(14, mouseProc, GetModuleHandleW(null), 0);

            Timer watch = new Timer();
            watch.Interval = 500;
            watch.Tick += delegate { Watch(); };
            watch.Start();
            Watch();
            Application.Run();
            UnhookWindowsHookEx(hook);
            UnhookWindowsHookEx(mouseHook);
        }

        // The magnifier only uses Ctrl+wheel and Win+wheel
        IntPtr OnMouse(int code, IntPtr w, IntPtr l)
        {
            if (code < 0 || client == IntPtr.Zero || w.ToInt32() != 0x20A) return CallNextHookEx(mouseHook, code, w, l);
            int mods = 0;
            if (Held(VK_LWIN) || Held(VK_RWIN)) mods |= HelperProtocol.KeyWin;
            if (Held(0x11)) mods |= HelperProtocol.KeyCtrl;
            if ((mods == 0) || !ForegroundHigher()) return CallNextHookEx(mouseHook, code, w, l);
            if (Held(0x12)) mods |= HelperProtocol.KeyAlt;
            if (Held(0x10)) mods |= HelperProtocol.KeyShift;

            // Wheel delta is in the high word
            long send = ((long)(Marshal.ReadInt32(l, 8) >> 16) << 16) | (long)mods;
            IntPtr answer;
            if (SendMessageTimeoutW(client, wheelMessage, new IntPtr(send), new IntPtr(Marshal.ReadInt32(l, 16)), 2, 200, out answer) == IntPtr.Zero) answer = IntPtr.Zero;
            return (answer.ToInt32() & HelperProtocol.ReplySwallow) != 0 ? new IntPtr(1) : CallNextHookEx(mouseHook, code, w, l);
        }

        // Give u5shell time to restart before we exit
        void Watch()
        {
            if (client != IntPtr.Zero && IsWindow(client) && !clientProcess.HasExited) return;
            if (client != IntPtr.Zero) alone = DateTime.UtcNow;
            client = IntPtr.Zero;

            IntPtr found = FindWindowW(null, HelperProtocol.ClientTitle);
            if (found == IntPtr.Zero)
            {
                if (DateTime.UtcNow - alone > TimeSpan.FromSeconds(10)) Application.Exit();
                return;
            }
            uint pid;
            Integrity.GetWindowThreadProcessId(found, out pid);
            try
            {
                clientProcess = Process.GetProcessById((int)pid);
            }
            catch (ArgumentException)
            {
                return;
            }
            clientLevel = Integrity.OfProcess(pid);
            checkedProcess = 0;
            switcherOpen = false;
            winHeld = false;
            swallowed.Clear();
            client = found;
            PostMessageW(client, helloMessage, Handle, new IntPtr(HelperProtocol.Version));
        }

        //  Otherwise u5shell already sees these keys
        bool ForegroundHigher()
        {
            uint pid;
            Integrity.GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            if (pid == 0) return false;
            if (pid != checkedProcess)
            {
                checkedProcess = pid;
                checkedHigher = Integrity.OfProcess(pid) > clientLevel;
            }
            return checkedHigher;
        }

        static bool Held(int vk)
        {
            return GetAsyncKeyState(vk) < 0;
        }

        static void PressUnused()
        {
            keybd_event(VK_UNUSED, 0, 0, UIntPtr.Zero);
            keybd_event(VK_UNUSED, 0, 2, UIntPtr.Zero);
        }

        IntPtr OnKey(int code, IntPtr w, IntPtr l)
        {
            if (code < 0 || client == IntPtr.Zero) return CallNextHookEx(hook, code, w, l);
            int vk = Marshal.ReadInt32(l);
            if (vk == VK_UNUSED) return CallNextHookEx(hook, code, w, l);
            if (!ForegroundHigher())
            {
                winHeld = false;
                switcherOpen = false;
                swallowed.Clear();
                return CallNextHookEx(hook, code, w, l);
            }

            bool down = w.ToInt32() == 0x100 || w.ToInt32() == 0x104;
            bool alt = (Marshal.ReadInt32(l, 8) & 0x20) != 0;
            bool win = vk == VK_LWIN || vk == VK_RWIN;
            int send = vk;
            if (win) winHeld = down;
            else if (vk == VK_LMENU || vk == VK_RMENU || (vk == VK_TAB && (alt || switcherOpen))) { }
            else if (switcherOpen && Array.IndexOf(SwitcherKeys, vk) >= 0) { }
            else if (!down && swallowed.Contains(vk)) { }
            //Let u5shell decide which Win shortcuts to pass through
            else if (winHeld && down) { }
            else return CallNextHookEx(hook, code, w, l);

            if (Held(VK_LWIN) || Held(VK_RWIN)) send |= HelperProtocol.KeyWin;
            if (down) send |= HelperProtocol.KeyDown;
            if (alt) send |= HelperProtocol.KeyAlt;
            if (Held(0x10)) send |= HelperProtocol.KeyShift;
            if (Held(0x01) || Held(0x02) || Held(0x10) || Held(0x11) || Held(0x12)) send |= HelperProtocol.KeyOthers;

            // Keep the hook within the 300 ms timeout
            IntPtr answer;
            if (SendMessageTimeoutW(client, keyMessage, new IntPtr(send), new IntPtr(Marshal.ReadInt32(l, 12)), 2, 200, out answer) == IntPtr.Zero) answer = IntPtr.Zero;
            int reply = answer.ToInt32();
            switcherOpen = (reply & HelperProtocol.ReplyActive) != 0;
            if ((reply & HelperProtocol.ReplyInject) != 0) PressUnused();

            bool swallow = (reply & HelperProtocol.ReplySwallow) != 0;
            if (!down) swallowed.Remove(vk);
            else if (swallow) swallowed.Add(vk);
            return swallow ? new IntPtr(1) : CallNextHookEx(hook, code, w, l);
        }

        protected override void WndProc(ref Message m)
        {
            if ((uint)m.Msg != windowMessage)
            {
                base.WndProc(ref m);
                return;
            }
            m.Result = Change(m.WParam.ToInt32(), m.LParam) ? new IntPtr(1) : IntPtr.Zero;
        }

        static bool Change(int what, IntPtr h)
        {
            if (!IsWindow(h)) return false;
            if (what == HelperProtocol.DoMinimize) return ShowWindowAsync(h, 6);
            if (what == HelperProtocol.DoMaximize) return ShowWindowAsync(h, 3);
            if (what == HelperProtocol.DoRestore) return ShowWindowAsync(h, 9);
            if (what == HelperProtocol.DoClose) return PostMessageW(h, 0x10, IntPtr.Zero, IntPtr.Zero);
            if (what != HelperProtocol.DoFocus) return false;

            if (IsIconic(h)) ShowWindowAsync(h, 9);
            // The last input recipient can change focus
            PressUnused();
            SetForegroundWindow(h);
            return GetForegroundWindow() == h;
        }
    }
}
