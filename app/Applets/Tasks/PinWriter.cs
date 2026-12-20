using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace u5shell;

public static class PinWriter
{
    const string KeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Taskband";

    [ComImport, Guid("0DD79AE2-D156-45D4-9EEB-3B549769E940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPinnedList3
    {
        // Preserve the vtable slots before Modify. See Firefox and geelaw.blog/entries/msedge-pins for IPinnedList3.
        void EnumObjects();
        void GetPinnableInfo();
        void IsPinnable();
        void Resolve();
        void LegacyModify();
        void GetChangeCount();
        void IsPinned();
        void GetPinnedItem();
        void GetAppIDForPinnedItem();
        void ItemChangeNotify();
        void UpdateForRemovedItemsAsNecessary();
        void PinShellLink();
        void GetPinnedItemForAppID();
        [PreserveSig] int Modify(IntPtr unpin, IntPtr pin, int caller);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath();
        void GetIDList();
        void SetIDList(IntPtr pidl);
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation();
        void SetIconLocation();
        void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkDataList
    {
        void AddDataBlock();
        void CopyDataBlock();
        void RemoveDataBlock();
        void GetFlags(out uint flags);
        void SetFlags(uint flags);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint attributes, out uint found);

    [DllImport("shell32.dll")]
    static extern int ILGetSize(IntPtr pidl);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetVolumeInformationW(string root, StringBuilder label, int labelSize, out uint serial, out uint length, out uint flags, StringBuilder system, int systemSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll")]
    static extern int WideCharToMultiByte(uint codePage, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string text, int length, byte[] result, int size, IntPtr defaultChar, out bool usedDefault);

    class Entry
    {
        public byte[] Item;
        public byte[] Resolve;
    }

    static string PinnedRoot
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft\\Internet Explorer\\Quick Launch\\User Pinned"); }
    }

    static string Folder
    {
        get { return Path.Combine(PinnedRoot, "TaskBar"); }
    }

    static string ImplicitFolder
    {
        get { return Path.Combine(PinnedRoot, "ImplicitAppShortcuts"); }
    }

    static bool IsIn(string file, string folder)
    {
        return file.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // Find the existing pin for this app
    public static PinnedApp Match(List<PinnedApp> list, PinnedApp app)
    {
        return list.Find(delegate(PinnedApp p)
        {
            if (p.Key == app.Key) return true;
            return app.Target.Length > 0 && p.Target.Equals(app.Target, StringComparison.OrdinalIgnoreCase)
                                         && p.Name.Equals(app.Name, StringComparison.CurrentCultureIgnoreCase);
        });
    }

    // Build a pin from a Start entry
    public static PinnedApp Of(AppEntry app)
    {
        var pin = new PinnedApp();
        pin.Id = app.Shortcut.Length > 0 ? AppIds.OfShortcut(app.Shortcut) : app.Id;
        pin.Shortcut = app.Shortcut;
        pin.Target = app.Target;
        pin.Name = app.Name;
        return pin;
    }

    //Prefer the launch shortcut, then Start, then the executable
    public static PinnedApp Of(WindowInfo w)
    {
        var pin = new PinnedApp();
        pin.Id = w.ShellId.Length > 0 ? w.ShellId : w.AppId;
        // The frame host doesn't identify the app inside it
        pin.Target = w.Path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) ? "" : w.Path;
        var kept = pin.Id.Length > 0 ? ImplicitShortcut(pin.Id) : null;
        var known = pin.Id.Length > 0 ? AppCatalog.Find(pin.Id) : null;
        if (kept != null)
        {
            pin.Shortcut = kept;
            pin.Name = Path.GetFileNameWithoutExtension(kept);
        }
        else if (known != null)
        {
            pin.Shortcut = known.Shortcut;
            pin.Name = known.Name;
        }
        else if (!pin.Id.Contains("!") && pin.Target.Length > 0)
        {
            pin.Shortcut = pin.Target;
            pin.Name = ProgramName(pin.Target);
        }
        else pin.Name = w.AppName;
        return pin;
    }

    // Use the shortcut name Explorer would suggest
    static string ProgramName(string exe)
    {
        try
        {
            var text = FileVersionInfo.GetVersionInfo(exe).FileDescription;
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
        }
        catch (Exception)
        {
        }
        return Path.GetFileNameWithoutExtension(exe);
    }

    static string ImplicitShortcut(string id)
    {
        try
        {
            if (!Directory.Exists(ImplicitFolder)) return null;
            foreach (var file in Directory.EnumerateFiles(ImplicitFolder, "*.lnk", SearchOption.AllDirectories))
                if (AppIds.OfShortcut(file).Equals(id, StringComparison.OrdinalIgnoreCase)) return file;
        }
        catch (Exception)
        {
        }
        return null;
    }

    public static void Pin(PinnedApp app)
    {
        string made = null;
        try
        {
            var entries = Read();
            string file;
            if (IsIn(app.Shortcut, ImplicitFolder) && File.Exists(app.Shortcut)) file = app.Shortcut;
            else
            {
                var source = app.Shortcut.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? app.Shortcut : AppCatalog.ShortcutOf(app.Id);
                if (source != null && !File.Exists(source)) source = null;
                // Pin the AppsFolder entry directly if there's no shortcut to copy
                if (source != null || app.Shortcut.Length > 0) made = MakeShortcut(app, source);
                file = made;
            }

            var entry = new Entry();
            if (file != null)
            {
                var id = AppIds.OfShortcut(file);
                if (id.Length == 0) id = app.Id;
                entry.Item = ItemOf(file, id);
                entry.Resolve = LinkTo(file, entry.Item);
            }
            else
            {
                entry.Item = Parse("shell:AppsFolder\\" + app.Id);
                entry.Resolve = ShellLinkTo(entry.Item);
            }
            entries.Add(entry);
            Write(entries);
        }
        catch (Exception e)
        {
            Log("not pinned: " + e.Message);
            if (made != null) File.Delete(made);
        }
    }

    public static void Unpin(PinnedApp app)
    {
        if (app.Item == null) return;
        try
        {
            // Append a terminator in case the PIDL is truncated
            var pidl = Marshal.AllocCoTaskMem(app.Item.Length + 2);
            try
            {
                Marshal.Copy(app.Item, 0, pidl, app.Item.Length);
                Marshal.WriteInt16(pidl, app.Item.Length, 0);
                Backup();
                // Use this only to unpin. On Windows 11 24H2 pinning can succeed without adding a pin.
                var list = (IPinnedList3)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("90AA3A4E-1CBA-4233-B8BB-535773D48449")));
                var result = list.Modify(pidl, IntPtr.Zero, int.MaxValue);
                if (result != 0) Log("Windows did not unpin " + app.Name + ": 0x" + result.ToString("X8"));
            }
            finally
            {
                Marshal.FreeCoTaskMem(pidl);
            }

            // Windows left the pin behind. Remove it here
            var entries = Read();
            if (entries.RemoveAll(delegate(Entry x) { return x.Item.SequenceEqual(app.Item); }) == 0) return;
            Write(entries);
            // Windows owns shortcuts in ImplicitAppShortcuts. Keep the file
            if (IsIn(app.Shortcut, Folder)) File.Delete(app.Shortcut);
        }
        catch (Exception e)
        {
            Log("not unpinned: " + e.Message);
        }
    }

    // Move unlisted pins to the end
    public static void Order(List<PinnedApp> apps)
    {
        try
        {
            var before = Read();
            var left = new List<Entry>(before);
            var ordered = new List<Entry>();
            foreach (var app in apps)
            {
                var entry = app.Item == null ? null : left.Find(delegate(Entry x) { return x.Item.SequenceEqual(app.Item); });
                if (entry == null) continue;
                left.Remove(entry);
                ordered.Add(entry);
            }
            ordered.AddRange(left);
            if (!ordered.SequenceEqual(before)) Write(ordered);
        }
        catch (Exception e)
        {
            Log("pin order not saved: " + e.Message);
        }
    }

    // Read the app ID from the pin's extension block
    public static string IdOf(byte[] item)
    {
        try
        {
            var items = Split(item);
            if (items.Count == 0) return "";
            var last = items[items.Count - 1];
            var id = "";
            foreach (var block in Blocks(last))
                if (block.Key == 0xBEEF001D && block.Value.Length > 2) id = Encoding.Unicode.GetString(block.Value, 2, block.Value.Length - 2).TrimEnd('\0');
            return id;
        }
        catch (Exception)
        {
            return "";
        }
    }

    // Create the shortcut in User Pinned
    static string MakeShortcut(PinnedApp app, string source)
    {
        Directory.CreateDirectory(Folder);
        // Reuse the original filename
        var name = source != null ? Path.GetFileNameWithoutExtension(source) : app.Name;
        name = string.Join("", name.Split(Path.GetInvalidFileNameChars())).Trim();
        if (name.Length == 0) name = "app";
        var file = Path.Combine(Folder, name + ".lnk");
        for (var i = 2; File.Exists(file); i++)
            file = Path.Combine(Folder, name + " (" + i + ").lnk");

        // Copy the shortcut to preserve arguments and the icon
        if (source != null)
        {
            File.Copy(source, file);
            return file;
        }

        //New links need a target, working directory and optional app ID
        var link = NewLink();
        link.SetPath(app.Shortcut);
        link.SetWorkingDirectory(Path.GetDirectoryName(app.Shortcut));
        if (app.Id.Length > 0 && !app.Id.Contains("\\")) SetAppId(link, app.Id);
        ((IPersistFile)link).Save(file, true);
        return file;
    }

    // Explorer groups windows by this ID
    static void SetAppId(IShellLinkW link, string id)
    {
        var store = (IPropertyStore)link;
        var key = new PROPERTYKEY();
        key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
        key.pid = 5;
        var value = new PROPVARIANT();
        value.vt = 31;
        value.p = Marshal.StringToCoTaskMemUni(id);
        try
        {
            store.SetValue(ref key, ref value);
            store.Commit();
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.p);
        }
    }

    // Build the pinned shortcut's PIDL, including the terminator
    static byte[] ItemOf(string file, string id)
    {
        var parsed = Parse(file);
        var items = Split(parsed);
        var list = new MemoryStream();
        if (IsIn(file, Folder) && items.Count >= 2)
        {
            list.Write(PinnedRootItem());
            items = items.GetRange(items.Count - 2, 2);
        }
        for (var i = 0; i < items.Count - 1; i++)
            list.Write(items[i]);

        var last = items[items.Count - 1];
        var first = BitConverter.ToUInt16(last, last.Length - 2);
        //Only file items carry extension blocks
        if ((last[2] & 0x70) != 0x30 || first < 4 || first >= last.Length)
        {
            list.Write(last);
        }
        else
        {
            var item = new MemoryStream();
            item.Write(last, 2, last.Length - 2);
            // Implicit shortcuts carry the app ID twice, before and after the pin type and timestamp
            if (IsIn(file, ImplicitFolder) && id.Length > 0) item.Write(Block(0xBEEF001D, Text(id), first));
            item.Write(Block(0xBEEF001E, Text("UserPinned"), first));
            item.Write(Block(0xBEEF002B, BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), first));
            if (id.Length > 0) item.Write(Block(0xBEEF001D, Text(id), first));
            list.Write(BitConverter.GetBytes((ushort)(item.Length + 2)));
            list.Write(item.ToArray());
        }
        list.Write(new byte[2]);
        return list.ToArray();
    }

    // Use the User Pinned alias with the real folder's metadata
    static byte[] PinnedRootItem()
    {
        var folder = new DirectoryInfo(PinnedRoot);
        var m = new MemoryStream();
        m.Write(new byte[] { 0x3A, 0, 0x1F, 0x80 });
        m.Write(new Guid("1F3427C8-5C10-4210-AA03-2EE45287D668").ToByteArray());
        m.Write(new byte[] { 0x26, 0, 1, 0, 0x26, 0, 0xEF, 0xBE });
        m.Write(BitConverter.GetBytes((uint)folder.Attributes));
        m.Write(BitConverter.GetBytes(folder.CreationTimeUtc.ToFileTimeUtc()));
        m.Write(BitConverter.GetBytes(folder.LastWriteTimeUtc.ToFileTimeUtc()));
        m.Write(BitConverter.GetBytes(folder.LastAccessTimeUtc.ToFileTimeUtc()));
        m.Write(new byte[] { 0x14, 0 });
        return m.ToArray();
    }

    static byte[] Block(uint signature, byte[] body, ushort first)
    {
        var m = new MemoryStream();
        m.Write(BitConverter.GetBytes((ushort)(8 + body.Length + 2)));
        m.Write(new byte[2]);
        m.Write(BitConverter.GetBytes(signature));
        m.Write(body);
        m.Write(BitConverter.GetBytes(first));
        return m.ToArray();
    }

    static byte[] Text(string text)
    {
        var m = new MemoryStream();
        m.Write(new byte[] { 2, 0 });
        m.Write(Encoding.Unicode.GetBytes(text + "\0"));
        return m.ToArray();
    }

    //Each PIDL item includes its size
    static List<byte[]> Split(byte[] list)
    {
        var items = new List<byte[]>();
        for (var at = 0; at + 2 <= list.Length; )
        {
            int size = BitConverter.ToUInt16(list, at);
            if (size < 2 || size > list.Length - at) break;
            items.Add(list.AsSpan(at, size).ToArray());
            at += size;
        }
        return items;
    }

    // Keep each extension's signature and data. Skip the trailing offset
    static List<KeyValuePair<uint, byte[]>> Blocks(byte[] item)
    {
        var blocks = new List<KeyValuePair<uint, byte[]>>();
        if (item.Length < 6 || (item[2] & 0x70) != 0x30) return blocks;
        int at = BitConverter.ToUInt16(item, item.Length - 2);
        while (at >= 4 && at + 10 <= item.Length)
        {
            int size = BitConverter.ToUInt16(item, at);
            if (size < 10 || at + size > item.Length) break;
            blocks.Add(new KeyValuePair<uint, byte[]>(BitConverter.ToUInt32(item, at + 4), item.AsSpan(at + 8, size - 10).ToArray()));
            at += size;
        }
        return blocks;
    }

    // FavoritesResolve needs a link to the shortcut itself. IShellLink would follow the target.
    static byte[] LinkTo(string file, byte[] item)
    {
        var info = new FileInfo(file);
        var m = new MemoryStream();
        m.Write(BitConverter.GetBytes(0x4C));
        m.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
        // Include the PIDL, link info, Unicode strings and shortcut-to-shortcut flag
        m.Write(BitConverter.GetBytes(0x00800083u));
        m.Write(BitConverter.GetBytes((uint)info.Attributes));
        m.Write(BitConverter.GetBytes(info.CreationTimeUtc.ToFileTimeUtc()));
        m.Write(BitConverter.GetBytes(info.LastAccessTimeUtc.ToFileTimeUtc()));
        m.Write(BitConverter.GetBytes(info.LastWriteTimeUtc.ToFileTimeUtc()));
        m.Write(BitConverter.GetBytes((uint)info.Length));
        m.Write(BitConverter.GetBytes(0));
        m.Write(BitConverter.GetBytes(1));
        m.Write(new byte[12]);
        m.Write(BitConverter.GetBytes((ushort)item.Length));
        m.Write(item);
        m.Write(LinkInfo(info.FullName));
        var tracker = Tracker(info.FullName);
        if (tracker != null) m.Write(tracker);
        var volume = VolumeBlock(Path.GetPathRoot(info.FullName));
        if (volume != null) m.Write(volume);
        m.Write(new byte[4]);
        return m.ToArray();
    }

    // Include a Unicode path when the system code page can't represent it
    static byte[] LinkInfo(string path)
    {
        var root = Path.GetPathRoot(path);
        var label = new StringBuilder(261);
        uint serial, length, flags;
        if (!GetVolumeInformationW(root, label, label.Capacity, out serial, out length, out flags, null, 0)) serial = 0;

        bool wideLabel;
        var ansiLabel = Ansi(label.ToString(), out wideLabel);
        var volume = new MemoryStream();
        var labelBytes = wideLabel ? Encoding.Unicode.GetBytes(label + "\0") : ansiLabel;
        var header = wideLabel ? 0x14 : 0x10;
        volume.Write(BitConverter.GetBytes(header + labelBytes.Length));
        volume.Write(BitConverter.GetBytes(GetDriveTypeW(root)));
        volume.Write(BitConverter.GetBytes(serial));
        volume.Write(BitConverter.GetBytes(header));
        if (wideLabel) volume.Write(BitConverter.GetBytes(0x14));
        volume.Write(labelBytes);

        bool wide;
        var ansiPath = Ansi(path, out wide);
        var size = wide ? 0x24 : 0x1C;
        var pathAt = size + (int)volume.Length;
        var suffixAt = pathAt + ansiPath.Length;
        var widePathAt = suffixAt + 1;
        var widePath = Encoding.Unicode.GetBytes(path + "\0");
        var wideSuffixAt = widePathAt + widePath.Length;
        var total = wide ? wideSuffixAt + 2 : suffixAt + 1;

        var m = new MemoryStream();
        m.Write(BitConverter.GetBytes(total));
        m.Write(BitConverter.GetBytes(size));
        //  Volume ID and local path
        m.Write(BitConverter.GetBytes(1));
        m.Write(BitConverter.GetBytes(size));
        m.Write(BitConverter.GetBytes(pathAt));
        m.Write(BitConverter.GetBytes(0));
        m.Write(BitConverter.GetBytes(suffixAt));
        if (wide)
        {
            m.Write(BitConverter.GetBytes(widePathAt));
            m.Write(BitConverter.GetBytes(wideSuffixAt));
        }
        m.Write(volume.ToArray());
        m.Write(ansiPath);
        m.WriteByte(0);
        if (wide)
        {
            m.Write(widePath);
            m.Write(new byte[2]);
        }
        return m.ToArray();
    }

    //  Null-terminated ANSI bytes. Flag any lossy conversion
    static byte[] Ansi(string text, out bool wide)
    {
        wide = false;
        if (text.Length == 0) return new byte[1];
        var size = WideCharToMultiByte(0, 0, text, text.Length, null, 0, IntPtr.Zero, out wide);
        var bytes = new byte[size + 1];
        WideCharToMultiByte(0, 0, text, text.Length, bytes, size, IntPtr.Zero, out wide);
        return bytes;
    }

    // Link tracking uses the machine name and the volume and file IDs
    static byte[] Tracker(string path)
    {
        var ids = new byte[64];
        // Requesting a tracking ID can assign one to the file
        using (var h = CreateFileW(path, 0x80000000 | 0x100, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            int returned;
            if (h.IsInvalid || !DeviceIoControl(h, 0x000900C0, IntPtr.Zero, 0, ids, ids.Length, out returned, IntPtr.Zero)) return null;
        }
        var machine = new byte[16];
        var name = Encoding.ASCII.GetBytes(Environment.MachineName.ToLowerInvariant());
        Array.Copy(name, machine, Math.Min(name.Length, 15));

        var m = new MemoryStream();
        m.Write(BitConverter.GetBytes(0x60));
        m.Write(BitConverter.GetBytes(0xA0000003));
        m.Write(BitConverter.GetBytes(0x58));
        m.Write(BitConverter.GetBytes(0));
        m.Write(machine);
        //The original and current IDs match until the file moves
        m.Write(ids, 16, 16);
        m.Write(ids, 0, 16);
        m.Write(ids, 16, 16);
        m.Write(ids, 32, 16);
        return m.ToArray();
    }

    //Store the volume ID as a shell property
    static byte[] VolumeBlock(string root)
    {
        var name = new StringBuilder(64);
        Guid volume;
        if (root == null || !GetVolumeNameForVolumeMountPointW(root, name, name.Capacity)) return null;
        var text = name.ToString();
        var open = text.IndexOf('{');
        if (open < 0 || !Guid.TryParse(text.Substring(open, Math.Min(38, text.Length - open)), out volume)) return null;

        var m = new MemoryStream();
        m.Write(BitConverter.GetBytes(0x45));
        m.Write(BitConverter.GetBytes(0xA0000009));
        m.Write(BitConverter.GetBytes(0x39));
        m.Write(BitConverter.GetBytes(0x53505331));
        m.Write(new Guid("446D16B1-8DAD-4870-A748-402EA43D788C").ToByteArray());
        m.Write(BitConverter.GetBytes(0x1D));
        m.Write(BitConverter.GetBytes(0x68));
        m.WriteByte(0);
        // VT_CLSID
        m.Write(BitConverter.GetBytes((ushort)0x48));
        m.Write(new byte[2]);
        m.Write(volume.ToByteArray());
        m.Write(new byte[8]);
        return m.ToArray();
    }

    // IShellLink works for targets other than shortcuts
    static byte[] ShellLinkTo(byte[] item)
    {
        var pidl = Marshal.AllocCoTaskMem(item.Length);
        try
        {
            Marshal.Copy(item, 0, pidl, item.Length);
            var link = NewLink();
            var data = (IShellLinkDataList)link;
            uint flags;
            data.GetFlags(out flags);
            data.SetFlags(flags | 0x00800000);
            link.SetIDList(pidl);
            var temp = Path.Combine(Path.GetTempPath(), "u5shell-pin.lnk");
            ((IPersistFile)link).Save(temp, true);
            var bytes = File.ReadAllBytes(temp);
            File.Delete(temp);
            return bytes;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    static IShellLinkW NewLink()
    {
        return (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
    }

    // Include the PIDL terminator
    static byte[] Parse(string name)
    {
        IntPtr pidl;
        uint found;
        Marshal.ThrowExceptionForHR(SHParseDisplayName(name, IntPtr.Zero, out pidl, 0, out found));
        try
        {
            var bytes = new byte[ILGetSize(pidl)];
            Marshal.Copy(pidl, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    static List<Entry> Read()
    {
        var entries = new List<Entry>();
        using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
        {
            if (key == null) return entries;
            var data = key.GetValue("Favorites") as byte[] ?? new byte[0];
            for (var at = 0; at + 5 <= data.Length && data[at] == 0; )
            {
                var length = BitConverter.ToInt32(data, at + 1);
                at += 5;
                if (length <= 0 || length > data.Length - at) break;
                var entry = new Entry();
                entry.Item = data.AsSpan(at, length).ToArray();
                entries.Add(entry);
                at += length;
            }

            var resolve = key.GetValue("FavoritesResolve") as byte[] ?? new byte[0];
            var links = new List<byte[]>();
            for (var at = 0; at + 4 <= resolve.Length; )
            {
                var length = BitConverter.ToInt32(resolve, at);
                at += 4;
                if (length <= 0 || length > resolve.Length - at) break;
                links.Add(resolve.AsSpan(at, length).ToArray());
                at += length;
            }
            // Favorites and FavoritesResolve pair by index. Skip the links if the counts differ.
            if (links.Count == entries.Count)
                for (var i = 0; i < links.Count; i++)
                    entries[i].Resolve = links[i];
        }
        return entries;
    }

    static void Write(List<Entry> entries)
    {
        Backup();
        var items = new MemoryStream();
        var links = new MemoryStream();
        // Favorites stores a zero byte, length and PIDL per pin, then 0xFF for the whole list
        foreach (var entry in entries)
        {
            items.WriteByte(0);
            items.Write(BitConverter.GetBytes(entry.Item.Length));
            items.Write(entry.Item);
            if (entry.Resolve == null) continue;
            links.Write(BitConverter.GetBytes(entry.Resolve.Length));
            links.Write(entry.Resolve);
        }
        items.WriteByte(0xFF);
        using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
        {
            if (entries.TrueForAll(delegate(Entry x) { return x.Resolve != null; })) key.SetValue("FavoritesResolve", links.ToArray(), RegistryValueKind.Binary);
            key.SetValue("Favorites", items.ToArray(), RegistryValueKind.Binary);
            key.SetValue("FavoritesChanges", (int)key.GetValue("FavoritesChanges", 0) + 1, RegistryValueKind.DWord);
        }
    }

    // Save the original pins once. Import the .reg file to restore them
    static void Backup()
    {
        var file = ConfigFiles.State("pins-backup.reg");
        if (File.Exists(file)) return;
        var text = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\" + KeyPath + "]\r\n");
        using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
            foreach (var name in new string[] { "Favorites", "FavoritesResolve" })
            {
                var data = key == null ? null : key.GetValue(name) as byte[];
                if (data != null) text.Append("\"" + name + "\"=hex:" + string.Join(",", data.Select(delegate(byte b) { return b.ToString("x2"); })) + "\r\n");
            }
        File.WriteAllText(file, text.ToString(), Encoding.Unicode);
    }

    static void Log(string text)
    {
        if (PinnedApps.Log != null) PinnedApps.Log("pins: " + text);
    }
}