using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace u5shell;

[StructLayout(LayoutKind.Sequential)]
public struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
}

[StructLayout(LayoutKind.Sequential)]
public struct PROPVARIANT
{
    public ushort vt;
    public ushort r1;
    public ushort r2;
    public ushort r3;
    public IntPtr p;
    public IntPtr p2;
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
    [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
    [PreserveSig] int Commit();
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct NOTIFICATION_USER_INPUT_DATA
{
    [MarshalAs(UnmanagedType.LPWStr)] public string Key;
    [MarshalAs(UnmanagedType.LPWStr)] public string Value;
}

[ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface INotificationActivationCallback
{
    void Activate(
        [In, MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
        [In, MarshalAs(UnmanagedType.LPWStr)] string invokedArguments,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] NOTIFICATION_USER_INPUT_DATA[] data,
        [In] uint count);
}

public static class Activation
{
    public static Action<string> Log;

    static Dictionary<string, Guid> activators = new Dictionary<string, Guid>();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid riid, out IPropertyStore store);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PROPVARIANT value);

    static void Say(string s)
    {
        if (Log != null) Log(s);
    }

    public static Guid FindActivator(string aumid)
    {
        Guid cached;
        lock (activators)
        {
            if (activators.TryGetValue(aumid, out cached)) return cached;
        }

        var result = Guid.Empty;
        IPropertyStore store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            var hr = SHGetPropertyStoreFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, 0, ref iid, out store);
            if (hr == 0 && store != null)
            {
                var key = new PROPERTYKEY();
                key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
                key.pid = 26;
                PROPVARIANT value;
                if (store.GetValue(ref key, out value) == 0)
                {
                    if (value.vt == 72 && value.p != IntPtr.Zero)
                        result = (Guid)Marshal.PtrToStructure(value.p, typeof(Guid));
                    PropVariantClear(ref value);
                }
            }
        }
        catch (Exception e)
        {
            Say("ACT lookup error " + e.Message);
        }
        finally
        {
            if (store != null) Marshal.ReleaseComObject(store);
        }

        lock (activators)
        {
            activators[aumid] = result;
        }
        return result;
    }

    public static void Toast(NotificationItem n, string type, string args, Dictionary<string, string> inputs)
    {
        if (type == "system") return;
        if (n.Aumid == null || n.Aumid.Length == 0) return;
        var aumid = n.Aumid;
        Task.Run(delegate { Execute(aumid, type, args, inputs); });
    }

    static void Execute(string aumid, string type, string args, Dictionary<string, string> inputs)
    {
        try
        {
            if (type == "protocol")
            {
                if (args.Length == 0) return;
                var psi = new ProcessStartInfo(args);
                psi.UseShellExecute = true;
                Process.Start(psi);
                Say("ACT protocol ok");
                return;
            }

            var clsid = FindActivator(aumid);
            if (clsid != Guid.Empty)
            {
                var t = Type.GetTypeFromCLSID(clsid);
                var o = Activator.CreateInstance(t);
                var callback = (INotificationActivationCallback)o;

                var list = new List<NOTIFICATION_USER_INPUT_DATA>();
                if (inputs != null)
                {
                    foreach (var pair in inputs)
                    {
                        var d = new NOTIFICATION_USER_INPUT_DATA();
                        d.Key = pair.Key;
                        d.Value = pair.Value;
                        list.Add(d);
                    }
                }
                var data = list.ToArray();
                callback.Activate(aumid, args, data, (uint)data.Length);
                Marshal.ReleaseComObject(o);
                Say("ACT com ok " + aumid);
                return;
            }
        }
        catch (Exception e)
        {
            Say("ACT failed " + aumid + " " + e.Message);
        }

        try
        {
            Process.Start("explorer.exe", "shell:AppsFolder\\" + aumid);
            Say("ACT fallback launch " + aumid);
        }
        catch (Exception)
        {
        }
    }
}