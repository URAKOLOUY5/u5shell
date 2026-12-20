using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class JumpItem
{
    public string Title = "";
    public string Path = "";
    public string Args = "";
    public string Folder = "";
    // Store apps launch by ID
    public string StoreId = "";
    public bool Admin;
    public bool Separator;
    public IImage Icon;

    public void Open()
    {
        if (StoreId.Length > 0) Launcher.StoreApp(StoreId, Args);
        else Launcher.Open(Path, Args, Folder, Admin);
    }
}

public class JumpCategory
{
    public string Title = "";
    public List<JumpItem> Items = new List<JumpItem>();
}

public static class JumpList
{
    const int MaxFiles = 10;
    const uint CategoryEnd = 0xBABFFBAB;

    public static Action<string> Log;

    [ComImport, Guid("3C594F9F-9F30-47A1-979A-C9E83D3D0A06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationDocumentLists
    {
        [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int GetList(int type, uint count, ref Guid riid, out IObjectArray list);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjectArray
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        [PreserveSig] int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        [PreserveSig] int GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, IntPtr data, uint flags);
        [PreserveSig] int GetIDList(out IntPtr pidl);
        void SetIDList();
        [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription();
        [PreserveSig] int GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size);
        void SetWorkingDirectory();
        [PreserveSig] int GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        [PreserveSig] int GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
    }

    [ComImport, Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkDataList
    {
        void AddDataBlock();
        void CopyDataBlock();
        void RemoveDataBlock();
        [PreserveSig] int GetFlags(out uint flags);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shlwapi.dll")]
    static extern IStream SHCreateMemStream(byte[] data, uint size);

    [DllImport("ole32.dll")]
    static extern int OleLoadFromStream(IStream stream, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object item);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PROPVARIANT value);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string source, StringBuilder result, int size, IntPtr reserved);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetNameFromIDList(IntPtr pidl, uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHDefExtractIconW(string file, int index, uint flags, out IntPtr large, IntPtr small, uint size);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    static readonly Guid AppModel = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    static readonly Guid Link = new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674");
    static readonly Guid Summary = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9");
    static Guid unknown = new Guid("00000000-0000-0000-C000-000000000046");

    //Shell links need an STA thread. Send results back to the caller
    public static void Load(string id, Action<List<JumpCategory>> done)
    {
        var caller = Dispatcher.UIThread;
        var t = new Thread(delegate()
        {
            var list = new List<JumpCategory>();
            try
            {
                Read(id, list);
            }
            catch (Exception e)
            {
                if (Log != null) Log("jump list of " + id + ": " + e.Message);
            }
            caller.Post(new Action(delegate { done(list); }));
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
    }

    static void Read(string id, List<JumpCategory> list)
    {
        if (id.Length == 0) return;
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Recent), "CustomDestinations", Hash(id).ToString("x") + ".customDestinations-ms");
        if (File.Exists(file)) ReadCustom(File.ReadAllBytes(file), id, list);
        // Fall back to recent files if the app has no custom list
        else AddFiles(id, 0, list);
        list.RemoveAll(delegate(JumpCategory c) { return c.Items.Count == 0; });
    }

    // Hash the uppercase app ID with CRC-64
    static ulong Hash(string id)
    {
        var crc = ulong.MaxValue;
        foreach (var b in Encoding.Unicode.GetBytes(id.ToUpperInvariant()))
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x92C64265D32139A4 : crc >> 1;
        }
        return crc;
    }

    // Read version, category count and reserved field, then each tagged category
    static void ReadCustom(byte[] data, string id, List<JumpCategory> list)
    {
        var stream = SHCreateMemStream(data, (uint)data.Length);
        ReadInt(stream);
        var categories = ReadInt(stream);
        ReadInt(stream);
        JumpCategory tasks = null;
        for (var i = 0; i < categories; i++)
        {
            var type = ReadInt(stream);
            if (type == 1)
            {
                // Windows list IDs are 1 for frequent and 2 for recent
                var known = ReadInt(stream);
                AddFiles(id, known == 1 ? 1 : 0, list);
            }
            else
            {
                var c = new JumpCategory();
                if (type == 0)
                {
                    int length = BitConverter.ToUInt16(ReadBytes(stream, 2), 0);
                    c.Title = Localized(Encoding.Unicode.GetString(ReadBytes(stream, length * 2)));
                }
                var count = ReadInt(stream);
                for (var n = 0; n < count; n++)
                {
                    object item;
                    Marshal.ThrowExceptionForHR(OleLoadFromStream(stream, ref unknown, out item));
                    var j = Convert(item);
                    if (j != null) c.Items.Add(j);
                }
                if (type == 2)
                {
                    c.Title = Locale.Get("tasks.tasks");
                    tasks = c;
                }
                else list.Add(c);
            }
            if ((uint)ReadInt(stream) != CategoryEnd) throw new InvalidDataException("unexpected format");
        }
        if (tasks != null) list.Add(tasks);
    }

    static byte[] ReadBytes(IStream stream, int count)
    {
        var data = new byte[count];
        var read = Marshal.AllocHGlobal(4);
        try
        {
            stream.Read(data, count, read);
            if (Marshal.ReadInt32(read) != count) throw new EndOfStreamException();
        }
        finally
        {
            Marshal.FreeHGlobal(read);
        }
        return data;
    }

    static int ReadInt(IStream stream)
    {
        return BitConverter.ToInt32(ReadBytes(stream, 4), 0);
    }

    // Jump list types use 0 for recent and 1 for frequent
    static void AddFiles(string id, int type, List<JumpCategory> list)
    {
        var documents = (IApplicationDocumentLists)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("86BEC222-30F2-47E0-9F25-60D11CD75C28")));
        if (documents.SetAppID(id) != 0) return;
        var iid = typeof(IObjectArray).GUID;
        IObjectArray items;
        if (documents.GetList(type, MaxFiles, ref iid, out items) != 0 || items == null) return;

        var c = new JumpCategory();
        c.Title = type == 1 ? Locale.Get("tasks.frequent") : Locale.Get("common.recent");
        uint count;
        items.GetCount(out count);
        for (uint i = 0; i < count && i < MaxFiles; i++)
        {
            object item;
            if (items.GetAt(i, ref unknown, out item) != 0) continue;
            var j = Convert(item);
            if (j != null) c.Items.Add(j);
        }
        list.Add(c);
    }

    // Empty when the item has no executable target
    public static string TargetOf(string shortcut)
    {
        var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
        ((IPersistFile)link).Load(shortcut, 0);
        var sb = new StringBuilder(2048);
        return link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0) == 0 ? sb.ToString() : "";
    }

    static JumpItem Convert(object item)
    {
        var j = new JumpItem();
        var link = item as IShellLinkW;
        if (link != null) ReadLink(link, j);
        else
        {
            var file = item as IShellItem;
            if (file == null) return null;
            file.GetDisplayName(0, out j.Title);
            file.GetDisplayName(0x80028000, out j.Path);
            j.Path = Openable(j.Path);
            j.Icon = FileIcon(j.Path);
        }
        return j.Separator || (!string.IsNullOrEmpty(j.Title) && j.Path.Length + j.StoreId.Length > 0) ? j : null;
    }

    static void ReadLink(IShellLinkW link, JumpItem j)
    {
        var store = (IPropertyStore)link;
        var value = Read(store, AppModel, 6);
        j.Separator = value.vt == 11 && (value.p.ToInt64() & 0xFFFF) != 0;
        if (j.Separator) return;

        var sb = new StringBuilder(2048);
        if (link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0) == 0) j.Path = sb.ToString();
        sb.Clear();
        if (link.GetArguments(sb, sb.Capacity) == 0) j.Args = sb.ToString();
        if (j.Args.Length == 0) j.Args = Text(store, Link, 100);
        sb.Clear();
        if (link.GetWorkingDirectory(sb, sb.Capacity) == 0) j.Folder = Environment.ExpandEnvironmentVariables(sb.ToString());
        uint flags;
        if (((IShellLinkDataList)link).GetFlags(out flags) == 0) j.Admin = (flags & 0x2000) != 0;

        var name = "";
        IntPtr pidl;
        if (link.GetIDList(out pidl) == 0 && pidl != IntPtr.Zero)
        {
            SHGetNameFromIDList(pidl, 0, out name);
            if (j.Path.Length == 0)
            {
                string target;
                if (SHGetNameFromIDList(pidl, 0x80028000, out target) == 0) j.Path = Openable(target);
            }
            Marshal.FreeCoTaskMem(pidl);
        }

        // Store IDs look like Package_hash!App
        var owner = Text(store, AppModel, 5);
        if (owner.Contains("!") && !File.Exists(j.Path)) j.StoreId = owner;

        j.Title = Localized(Text(store, Summary, 2));
        if (j.Title.Length == 0) j.Title = name ?? "";

        sb.Clear();
        int index;
        if (link.GetIconLocation(sb, sb.Capacity, out index) == 0 && sb.Length > 0)
        {
            IntPtr icon;
            if (SHDefExtractIconW(Environment.ExpandEnvironmentVariables(sb.ToString()), index, 0, out icon, IntPtr.Zero, 32) == 0) j.Icon = Take(icon);
        }
        if (j.Icon == null) j.Icon = FileIcon(j.Path);
    }

    // Virtual shell paths starting with :: need the shell: prefix
    static string Openable(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        return name.StartsWith("::") ? "shell:" + name : name;
    }

    static PROPVARIANT Read(IPropertyStore store, Guid set, uint id)
    {
        var key = new PROPERTYKEY();
        key.fmtid = set;
        key.pid = id;
        PROPVARIANT value;
        if (store.GetValue(ref key, out value) != 0) value = new PROPVARIANT();
        return value;
    }

    static string Text(IPropertyStore store, Guid set, uint id)
    {
        var value = Read(store, set, id);
        var s = value.vt == 31 || value.vt == 8 ? Marshal.PtrToStringUni(value.p) : "";
        PropVariantClear(ref value);
        return s ?? "";
    }

    // Resolve @file,-id as a string resource
    static string Localized(string s)
    {
        if (!s.StartsWith("@")) return s;
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : s;
    }

    public static IImage FileIcon(string path)
    {
        if (path.Length == 0) return null;
        var info = new SHFILEINFO();
        // Pick the icon by extension to avoid accessing network shares
        var flags = path.StartsWith("\\\\") ? 0x100u | 0x10u : 0x100u;
        if (SHGetFileInfoW(path, 0x80, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), flags) == IntPtr.Zero) return null;
        return Take(info.hIcon);
    }

    static IImage Take(IntPtr icon)
    {
        if (icon == IntPtr.Zero) return null;
        try
        {
            return ShellIcon.FromHIcon(icon);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            DestroyIcon(icon);
        }
    }
}