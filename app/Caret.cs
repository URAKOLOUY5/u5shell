using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace u5shell;

public static class Caret
{
    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO
    {
        public int cbSize, flags;
        public IntPtr active, focus, capture, menuOwner, moveSize, caret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int x, y;
    }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        [PreserveSig] int P1();
        [PreserveSig] int P2();
        [PreserveSig] int P3();
        [PreserveSig] int P4();
        [PreserveSig] int P5();
        [PreserveSig] int GetFocusedElement([MarshalAs(UnmanagedType.Interface)] out IUIAutomationElement element);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        [PreserveSig] int P1(); [PreserveSig] int P2(); [PreserveSig] int P3(); [PreserveSig] int P4();
        [PreserveSig] int P5(); [PreserveSig] int P6(); [PreserveSig] int P7(); [PreserveSig] int P8();
        [PreserveSig] int P9(); [PreserveSig] int P10(); [PreserveSig] int P11(); [PreserveSig] int P12();
        [PreserveSig] int P13();
        [PreserveSig] int GetCurrentPatternAs(int patternId, ref Guid riid, out IntPtr patternObject);
        [PreserveSig] int P15(); [PreserveSig] int P16(); [PreserveSig] int P17(); [PreserveSig] int P18();
        [PreserveSig] int get_CurrentControlType(out int retVal);
        [PreserveSig] int P20(); [PreserveSig] int P21(); [PreserveSig] int P22(); [PreserveSig] int P23();
        [PreserveSig] int P24(); [PreserveSig] int P25(); [PreserveSig] int P26(); [PreserveSig] int P27();
        [PreserveSig] int P28(); [PreserveSig] int P29(); [PreserveSig] int P30(); [PreserveSig] int P31();
        [PreserveSig] int P32(); [PreserveSig] int P33(); [PreserveSig] int P34(); [PreserveSig] int P35();
        [PreserveSig] int P36(); [PreserveSig] int P37(); [PreserveSig] int P38(); [PreserveSig] int P39();
        [PreserveSig] int P40();
        [PreserveSig] int get_CurrentBoundingRectangle(out RECT retVal);
    }

    [ComImport, Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationTextPattern
    {
        [PreserveSig] int P1();
        [PreserveSig] int P2();
        [PreserveSig] int GetSelection([MarshalAs(UnmanagedType.Interface)] out IUIAutomationTextRangeArray ranges);
    }

    [ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationTextRangeArray
    {
        [PreserveSig] int get_Length(out int length);
        [PreserveSig] int GetElement(int index, [MarshalAs(UnmanagedType.Interface)] out IUIAutomationTextRange element);
    }

    [ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationTextRange
    {
        [PreserveSig] int Clone([MarshalAs(UnmanagedType.Interface)] out IUIAutomationTextRange clone);
        [PreserveSig] int P2();
        [PreserveSig] int P3();
        [PreserveSig] int ExpandToEnclosingUnit(int unit);
        [PreserveSig] int P5();
        [PreserveSig] int P6();
        [PreserveSig] int P7();
        [PreserveSig] int GetBoundingRectangles([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)] out double[] rects);
    }

    [ComImport, Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E")]
    class CUIAutomation
    {
    }

    [ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAccessible
    {
        [PreserveSig] int P1(); [PreserveSig] int P2(); [PreserveSig] int P3(); [PreserveSig] int P4();
        [PreserveSig] int P5(); [PreserveSig] int P6(); [PreserveSig] int P7(); [PreserveSig] int P8();
        [PreserveSig] int P9(); [PreserveSig] int P10(); [PreserveSig] int P11(); [PreserveSig] int P12();
        [PreserveSig] int P13(); [PreserveSig] int P14(); [PreserveSig] int P15();
        [PreserveSig] int accLocation(out int left, out int top, out int width, out int height, [MarshalAs(UnmanagedType.Struct)] object child);
    }

    [DllImport("user32.dll")]
    static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool ClientToScreen(IntPtr h, ref POINT p);

    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);

    const uint OBJID_CARET = 0xFFFFFFF8;

    public static RECT? Find(int timeout)
    {
        var front = GetForegroundWindow();
        if (front == IntPtr.Zero) return null;
        uint pid;
        var info = new GUITHREADINFO();
        info.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
        var focus = front;
        if (GetGUIThreadInfo(Integrity.GetWindowThreadProcessId(front, out pid), ref info))
        {
            if (info.focus != IntPtr.Zero) focus = info.focus;
            if (info.caret != IntPtr.Zero && info.rcCaret.bottom > info.rcCaret.top)
            {
                var top = new POINT { x = info.rcCaret.left, y = info.rcCaret.top };
                var bottom = new POINT { x = info.rcCaret.right, y = info.rcCaret.bottom };
                if (ClientToScreen(info.caret, ref top) && ClientToScreen(info.caret, ref bottom))
                    return new RECT { left = top.x, top = top.y, right = bottom.x, bottom = bottom.y };
            }
        }
        var ask = Task.Run<RECT?>(delegate { return Accessible(focus) ?? Automation(); });
        try
        {
            return ask.Wait(timeout) ? ask.Result : null;
        }
        catch (AggregateException)
        {
            return null;
        }
    }

    static RECT? Accessible(IntPtr window)
    {
        try
        {
            var iid = typeof(IAccessible).GUID;
            object result;
            if (AccessibleObjectFromWindow(window, OBJID_CARET, ref iid, out result) != 0) return null;
            var accessible = result as IAccessible;
            if (accessible == null) return null;
            int left, top, width, height;
            accessible.accLocation(out left, out top, out width, out height, 0);
            if (height <= 0 || (left == 0 && top == 0)) return null;
            return new RECT { left = left, top = top, right = left + width, bottom = top + height };
        }
        catch (Exception)
        {
            return null;
        }
    }

    static RECT? Automation()
    {
        try
        {
            var uia = (IUIAutomation)new CUIAutomation();
            IUIAutomationElement element;
            if (uia.GetFocusedElement(out element) != 0 || element == null) return null;
            IntPtr patternPtr;
            var patternId = 10014;
            var iid = typeof(IUIAutomationTextPattern).GUID;
            if (element.GetCurrentPatternAs(patternId, ref iid, out patternPtr) == 0 && patternPtr != IntPtr.Zero)
            {
                IUIAutomationTextPattern pattern = null;
                try
                {
                    pattern = (IUIAutomationTextPattern)Marshal.GetObjectForIUnknown(patternPtr);
                    IUIAutomationTextRangeArray ranges;
                    if (pattern.GetSelection(out ranges) == 0 && ranges != null)
                    {
                        int length;
                        ranges.get_Length(out length);
                        if (length > 0)
                        {
                            IUIAutomationTextRange range;
                            ranges.GetElement(0, out range);
                            double[] boxes;
                            if (range != null)
                            {
                                if (range.GetBoundingRectangles(out boxes) == 0 && (boxes == null || boxes.Length == 0))
                                {
                                    IUIAutomationTextRange one;
                                    if (range.Clone(out one) == 0 && one != null)
                                    {
                                        one.ExpandToEnclosingUnit(0);
                                        one.GetBoundingRectangles(out boxes);
                                    }
                                }
                                if (boxes != null && boxes.Length >= 4 && boxes[3] > 0)
                                    return new RECT { left = (int)boxes[0], top = (int)boxes[1], right = (int)(boxes[0] + boxes[2]), bottom = (int)(boxes[1] + boxes[3]) };
                            }
                        }
                    }
                }
                finally
                {
                    if (pattern != null) Marshal.ReleaseComObject(pattern);
                    Marshal.Release(patternPtr);
                }
            }
            int type;
            if (element.get_CurrentControlType(out type) != 0) return null;
            RECT box;
            if (element.get_CurrentBoundingRectangle(out box) != 0) return null;
            var field = type == 50004 || type == 50003 || type == 50030;
            var height = box.bottom - box.top;
            if (field && height > 0 && height < 200) return box;
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}