using System;
using System.Runtime.InteropServices;

namespace u5shell;

public class KeyPress
{
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll")]
    static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    // Send a spare key so Windows sees a combination instead of a lone modifier
    public const int Unused = 0xE8;

    // Zero if the helper has no name for this key
    public int Vk;
    public bool Down;
    public bool Alt;
    int time;

    bool fromHelper;
    bool shift;
    bool others;
    bool win;
    // Only the helper can send this key to an elevated window
    public bool WantsUnused;
 
    // A focus change can send the same key through both hooks
    static KeyPress lastOwn = new KeyPress();
    static KeyPress lastHelper = new KeyPress();
 
    public static KeyPress FromHook(IntPtr w, IntPtr l)
    {
        var k = new KeyPress();
        k.Vk = Marshal.ReadInt32(l);
        k.Down = w.ToInt32() == 0x100 || w.ToInt32() == 0x104;
        k.Alt = (Marshal.ReadInt32(l, 8) & 0x20) != 0;
        k.time = Marshal.ReadInt32(l, 12);
        lastOwn = k;
        return k;
    }
 
    public static KeyPress FromHelper(IntPtr w, IntPtr l)
    {
        var flags = w.ToInt32();
        var k = new KeyPress();
        k.Vk = flags & 0xFF;
        k.Down = (flags & HelperProtocol.KeyDown) != 0;
        k.Alt = (flags & HelperProtocol.KeyAlt) != 0;
        k.shift = (flags & HelperProtocol.KeyShift) != 0;
        k.others = (flags & HelperProtocol.KeyOthers) != 0;
        k.win = (flags & HelperProtocol.KeyWin) != 0;
        k.time = (int)l.ToInt64();
        k.fromHelper = true;
        lastHelper = k;
        return k;
    }
 
    public bool Handled
    {
        get
        {
            var other = fromHelper ? lastOwn : lastHelper;
            return Vk != 0 && other.Vk == Vk && other.Down == Down && other.time == time;
        }
    } 

    public bool Shift
    {
        get { return fromHelper ? shift : GetAsyncKeyState(0x10) < 0; }
    }
 
    // Win is down
    public bool WinHeld
    {
        get { return fromHelper ? win : GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0; }
    }

    // Check mouse buttons and the other modifiers
    public bool Others
    {
        get
        {
            if (fromHelper) return others;
            foreach (var vk in new int[] { 0x01, 0x02, 0x10, 0x11, 0x12 })
                if (GetAsyncKeyState(vk) < 0) return true;
            return false;
        }
    }
 
    public void PressUnused()
    {
        if (fromHelper)
        {
            WantsUnused = true;
            return;
        }
        keybd_event(Unused, 0, 0, UIntPtr.Zero);
        keybd_event(Unused, 0, 2, UIntPtr.Zero);
    }
}