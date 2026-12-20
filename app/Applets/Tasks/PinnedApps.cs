using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia.Media;
using Microsoft.Win32;

namespace u5shell;

public static class AppIds
{
    [ComImport, Guid("DE25675A-72DE-44B4-9373-05170450C140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationResolver
    {
        [PreserveSig] int GetAppIDForShortcut(IntPtr shellItem, [MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetAppIDForShortcutObject();
        [PreserveSig] int GetAppIDForWindow(IntPtr h, [MarshalAs(UnmanagedType.LPWStr)] out string id, IntPtr a, IntPtr b, IntPtr c);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IntPtr item);

    static Guid shellItem = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    static IApplicationResolver Create()
    {
        return (IApplicationResolver)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("660B90C8-73A9-4B58-8CAE-355B7F55341B")));
    }

    public static string OfWindow(IntPtr h)
    {
        try
        {
            string id;
            return Create().GetAppIDForWindow(h, out id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0 && id != null ? id : "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    public static string OfShortcut(string path)
    {
        // Pass IShellItem directly. The resolver skips QueryInterface
        var item = IntPtr.Zero;
        try
        {
            string id;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItem, out item) != 0) return "";
            return Create().GetAppIDForShortcut(item, out id) == 0 && id != null ? id : "";
        }
        catch (Exception)
        {
            return "";
        }
        finally
        {
            if (item != IntPtr.Zero) Marshal.Release(item);
        }
    }
}

public class PinnedApp
{
    public string Id = "";
    public string Name = "";
    // Empty for pins without a shortcut
    public string Shortcut = "";
    // Executable target, if available
    public string Target = "";
    public IImage Icon;
    // Original Taskband entry, if any
    public byte[] Item;

    // Stable key for the button and saved order
    public string Key
    {
        get { return (Id.Length > 0 ? Id : Shortcut).ToLowerInvariant(); }
    }

    public bool Owns(WindowInfo w)
    {
        var id = w.ShellId.Length > 0 ? w.ShellId : w.AppId;
        if (Id.Length > 0 && id.Length > 0) return Id.Equals(id, StringComparison.OrdinalIgnoreCase);
        return Target.Length > 0 && Target.Equals(w.Path, StringComparison.OrdinalIgnoreCase);
    }

    public void Open()
    {
        //Launch Store apps by ID even if a shortcut exists
        if (Id.Contains("!")) Launcher.StoreApp(Id, "");
        else if (Shortcut.Length > 0) Launcher.Open(Shortcut, "", "", false);
        else Launcher.Open("shell:AppsFolder\\" + Id, "", "", false);
    }
}

public static class PinnedApps
{
    const string KeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Taskband";

    public static Action<string> Log;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetNameFromIDList(IntPtr pidl, uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);

    public static byte[] ReadRaw()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
        {
            var data = key == null ? null : key.GetValue("Favorites") as byte[];
            return data ?? new byte[0];
        }
    }

    // Resolve shortcuts on an STA thread
    public static List<PinnedApp> Load(byte[] data)
    {
        var list = new List<PinnedApp>();
        var t = new Thread(delegate()
        {
            try
            {
                Parse(data, list);
            }
            catch (Exception e)
            {
                if (Log != null) Log("pinned apps: " + e.Message);
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        return list;
    }

    static void Parse(byte[] data, List<PinnedApp> list)
    {
        var at = 0;
        while (at + 5 <= data.Length && data[at] == 0)
        {
            var length = BitConverter.ToInt32(data, at + 1);
            at += 5;
            if (length <= 2 || length > data.Length - at) break;
            PinnedApp app = null;
            // Pad the PIDL with a zero terminator in case it's truncated
            var pidl = Marshal.AllocCoTaskMem(length + 2);
            try
            {
                Marshal.Copy(data, at, pidl, length);
                Marshal.WriteInt16(pidl, length, 0);
                var item = data.AsSpan(at, length).ToArray();
                app = Read(pidl, item);
                if (app != null) app.Item = item;
            }
            finally
            {
                Marshal.FreeCoTaskMem(pidl);
            }
            at += length;
            if (app != null && !list.Exists(delegate(PinnedApp p) { return p.Key == app.Key; })) list.Add(app);
        }
    }

    static PinnedApp Read(IntPtr pidl, byte[] item)
    {
        var app = new PinnedApp();
        string path;
        if (SHGetNameFromIDList(pidl, 0x80028000, out path) != 0 || string.IsNullOrEmpty(path)) return null;
        if (SHGetNameFromIDList(pidl, 0, out app.Name) != 0 || app.Name == null) app.Name = "";

        if (!Path.IsPathRooted(path))
        {
            // AppsFolder uses the app ID as the parsing name
            app.Id = path.StartsWith("::") ? path.Substring(path.IndexOf('\\') + 1) : path;
            app.Icon = ShellIcon.Get(app.Id, 48);
            // The app may have been uninstalled
            return app.Icon == null ? null : app;
        }

        if (!File.Exists(path)) return null;
        app.Shortcut = path;
        if (app.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) app.Name = app.Name.Substring(0, app.Name.Length - 4);
        // Use Explorer's pinned ID to match open windows
        app.Id = PinWriter.IdOf(item);
        if (app.Id.Length == 0) app.Id = AppIds.OfShortcut(path);
        app.Target = JumpList.TargetOf(path);
        app.Icon = ShellIcon.FromPath(path, 48);
        return app;
    }
}

public static class PinOrder
{
    static string FileName
    {
        get { return ConfigFiles.State("pins.order"); }
    }

    static List<string> keys;

    static List<string> Keys
    {
        get
        {
            if (keys != null) return keys;
            keys = new List<string>();
            try
            {
                if (File.Exists(FileName)) keys.AddRange(File.ReadAllLines(FileName, Encoding.UTF8));
            }
            catch (Exception)
            {
            }
            return keys;
        }
    }

    // Append pins that have no saved position
    public static List<PinnedApp> Apply(List<PinnedApp> pins)
    {
        var result = new List<PinnedApp>();
        foreach (var key in Keys)
        {
            var pin = pins.Find(delegate(PinnedApp p) { return p.Key == key; });
            if (pin != null && !result.Contains(pin)) result.Add(pin);
        }
        foreach (var pin in pins)
            if (!result.Contains(pin)) result.Add(pin);
        return result;
    }

    public static void Set(List<string> order)
    {
        keys = order;
    }

    public static void Save()
    {
        try
        {
            File.WriteAllLines(FileName, Keys, Encoding.UTF8);
        }
        catch (Exception e)
        {
            if (PinnedApps.Log != null) PinnedApps.Log("pin order not saved: " + e.Message);
        }
    }
}