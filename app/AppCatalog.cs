using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class AppEntry
{
    // AppsFolder accepts an app ID, path or URI
    public string Id = "";
    public string Name = "";
    public string Target = "";
    //  Empty for top-level shortcuts
    public string Folder = "";
    internal string FolderName;
    public IImage Icon;
    // Path for desktop-only shortcuts
    public string Shortcut = "";

    public void Open()
    {
        Usage.Add(Id);
        if (Shortcut.Length > 0) Launcher.Open(Shortcut, "", "", false);
        else if (Id =="Microsoft.Windows.Shell.RunDialog") Launcher.Open("rundll32.exe", "shell32.dll,#61", "", false);
        else if (Id.Contains("!")) Launcher.StoreApp(Id, "");
        else Launcher.Open(Id.Contains("://") ? Id : "shell:AppsFolder\\" + Id, "", "", false);
    }

    public bool CanElevate
    {
        get { return Shortcut.Length > 0 || (!Id.Contains("!") && !Id.Contains("://") && !IsDocument); }
    }

    // Docs and web links bundled with the app
    public bool IsDocument
    {
        get
        {
            if (Id.StartsWith("http:") || Id.StartsWith("https:")) return true;
            foreach (var end in new string[] { ".url", ".html", ".htm", ".chm", ".pdf", ".txt", ".rtf" })
                if (Id.EndsWith(end, StringComparison.OrdinalIgnoreCase) || Target.EndsWith(end, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    // Folder links and uninstallers
    public bool IsNoise
    {
        get
        {
            var name = Name.ToLowerInvariant();
            var file = Path.GetFileName(Target).ToLowerInvariant();
            foreach (var word in new string[] { "uninstall", "unins0", "witchunins", "деинсталл", "удалить " })
                if (name.Contains(word) || file.StartsWith(word)) return true;
            return Target.Length > 0 && Directory.Exists(Target);
        }
    }

    public void OpenAsAdmin()
    {
        Usage.Add(Id);
        Launcher.Open(Shortcut.Length > 0 ? Shortcut : "shell:AppsFolder\\" + Id, "", "", true);
    }
}

public class RecentFile
{
    public string Name = "";
    public string Path = "";
    public IImage Icon;
}

public static class AppCatalog
{
    const int MaxFiles = 15;

    public static Action<string> Log;
    public static List<AppEntry> Apps = new List<AppEntry>();
    public static List<RecentFile> Files = new List<RecentFile>();
    public static event Action Changed;
    // Desktop-only apps appear in search
    public static List<AppEntry> Desktop = new List<AppEntry>();

    public static List<AppEntry> Searchable()
    {
        var all = new List<AppEntry>(Apps);
        all.AddRange(Desktop);
        return all;
    }

    static bool busy;
    static bool loaded;
    static bool pending;
    static bool watching;
    static long loadedAt;
    static Dispatcher dispatcher;
    static DispatcherTimer watchTimer;
    static List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();

    [ComImport, Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem2
    {
        [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid riid, out IEnumShellItems result);
        void GetParent();
        [PreserveSig] int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetAttributes();
        void Compare();
        void GetPropertyStore();
        void GetPropertyStoreWithCreateObject();
        void GetPropertyStoreForKeys();
        void Update();
        void GetProperty();
        void GetCLSID();
        void GetFileTime();
        void GetInt32();
        [PreserveSig] int GetString(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.IUnknown)] out object item, out uint fetched);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem2 item);

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] out string path);

    //Keep showing the old list during refresh
    public static void Refresh()
    {
        Refresh(false);
    }

    static void Refresh(bool force)
    {
        if (busy)
        {
            if (force) pending = true;
            return;
        }
        if (!force && loaded && Environment.TickCount64 - loadedAt < 10000) return;
        Watch();
        busy = true;
        pending = false;
        var caller = Dispatcher.UIThread;
        var known = new Dictionary<string, AppEntry>();
        foreach (var a in Searchable())
            known[a.Id] = a;
        var t = new Thread(delegate()
        {
            List<AppEntry> apps = null;
            var files = new List<RecentFile>();
            var desktop = new List<AppEntry>();
            var watch = Stopwatch.StartNew();
            try
            {
                apps = ReadApps(known);
                // Show names first. Loading icons can take seconds
                if (known.Count == 0) caller.Post(delegate { Publish(apps, new List<RecentFile>(), new List<AppEntry>()); });
                foreach (var a in apps)
                    if (a.Icon == null) a.Icon = ShellIcon.Get(a.Id, 32);
                files = ReadFiles();
                desktop = ReadDesktop(apps, known);
            }
            catch (Exception e)
            {
                if (Log != null) Log("app list: " + e.Message);
            }
            caller.Post(delegate
            {
                busy = false;
                if (apps == null) return;
                if (!loaded && Log != null) Log("app list: " + apps.Count + " apps in " + watch.ElapsedMilliseconds + "ms");
                // Rebuilding an open menu causes a visible stutter
                var same = loaded && Same(apps, files) && SameDesktop(desktop);
                loaded = true;
                loadedAt = Environment.TickCount64;
                if (!same) Publish(apps, files, desktop);
                if (pending)
                {
                    pending = false;
                    Refresh(true);
                }
            });
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
    }

    static void Watch()
    {
        if (watching) return;
        watching = true;
        dispatcher = Dispatcher.UIThread;
        foreach (var menu in new Environment.SpecialFolder[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var root = Environment.GetFolderPath(menu);
            if (!Directory.Exists(root)) continue;
            try
            {
                var watch = new FileSystemWatcher(root);
                watch.IncludeSubdirectories = true;
                watch.Filter = "*.*";
                watch.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime;
                watch.Created += delegate(object sender, FileSystemEventArgs e) { ShortcutChanged(e.FullPath, null); };
                watch.Deleted += delegate(object sender, FileSystemEventArgs e) { ShortcutChanged(e.FullPath, null); };
                watch.Changed += delegate(object sender, FileSystemEventArgs e) { ShortcutChanged(e.FullPath, null); };
                watch.Renamed += delegate(object sender, RenamedEventArgs e) { ShortcutChanged(e.FullPath, e.OldFullPath); };
                watch.Error += delegate { ScheduleRefresh(); };
                watch.EnableRaisingEvents = true;
                watchers.Add(watch);
            }
            catch (Exception e)
            {
                if (Log != null) Log("app list watch: " + e.Message);
            }
        }
    }

    static void ShortcutChanged(string path, string oldPath)
    {
        if (path != null)
            lock (shortcutIds)
                shortcutIds.Remove(path);
        if (oldPath != null)
            lock (shortcutIds)
                shortcutIds.Remove(oldPath);
        ScheduleRefresh();
    }

    static void ScheduleRefresh()
    {
        var d = dispatcher;
        if (d == null) return;
        d.Post(delegate
        {
            if (watchTimer == null)
            {
                watchTimer = new DispatcherTimer();
                watchTimer.Interval = TimeSpan.FromMilliseconds(400);
                watchTimer.Tick += delegate
                {
                    watchTimer.Stop();
                    Refresh(true);
                };
            }
            watchTimer.Stop();
            watchTimer.Start();
        }, DispatcherPriority.Background);
    }

    static bool Same(List<AppEntry> apps, List<RecentFile> files)
    {
        if (apps.Count != Apps.Count || files.Count != Files.Count) return false;
        for (var i = 0; i < apps.Count; i++)
        {
            AppEntry a = apps[i], b = Apps[i];
            if (a.Id != b.Id || a.Name != b.Name || a.Target != b.Target || a.Folder != b.Folder || a.FolderName != b.FolderName || a.Icon != b.Icon) return false;
        }
        for (var i = 0; i < files.Count; i++)
            if (files[i].Path != Files[i].Path) return false;
        return true;
    }

    static bool SameDesktop(List<AppEntry> desktop)
    {
        if (desktop.Count != Desktop.Count) return false;
        for (var i = 0; i < desktop.Count; i++)
            if (desktop[i].Id != Desktop[i].Id || desktop[i].Target != Desktop[i].Target) return false;
        return true;
    }

    static void Publish(List<AppEntry> apps, List<RecentFile> files, List<AppEntry> desktop)
    {
        Apps = apps;
        Files = files;
        Desktop = desktop;
        if (Changed != null) Changed();
    }

    public static AppEntry Find(string id)
    {
        return Searchable().Find(delegate(AppEntry a) { return a.Id.Equals(id, StringComparison.OrdinalIgnoreCase); });
    }
    static List<AppEntry> ReadDesktop(List<AppEntry> apps, Dictionary<string, AppEntry> known)
    {
        var list = new List<AppEntry>();
        foreach (var place in new Environment.SpecialFolder[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            var root = Environment.GetFolderPath(place);
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.EnumerateFiles(root, "*.lnk"))
            {
                var app = new AppEntry();
                app.Id = file;
                app.Shortcut = file;
                app.Name = Path.GetFileNameWithoutExtension(file);
                try
                {
                    app.Target = JumpList.TargetOf(file);
                }
                catch (Exception)
                {
                    continue;
                }
                if (!app.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || app.Target.StartsWith("\\\\") || !File.Exists(app.Target) || app.IsNoise) continue;
                Predicate<AppEntry> listed = delegate(AppEntry a) { return a.Target.Equals(app.Target, StringComparison.OrdinalIgnoreCase) || a.Name.Equals(app.Name, StringComparison.CurrentCultureIgnoreCase); };
                if (apps.Exists(listed) || list.Exists(listed)) continue;
                AppEntry old;
                app.Icon = known.TryGetValue(app.Id, out old) ? old.Icon : ShellIcon.FromPath(file, 32);
                list.Add(app);
            }
        }
        return list;
    }

    static List<AppEntry> ReadApps(Dictionary<string, AppEntry> known)
    {
        var list = new List<AppEntry>();
        var itemId = typeof(IShellItem2).GUID;
        var enumId = typeof(IEnumShellItems).GUID;
        var enumHandler = new Guid("94F60519-2850-4924-AA5A-D15E84868039");
        IShellItem2 folder;
        IEnumShellItems items;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref itemId, out folder));
        Marshal.ThrowExceptionForHR(folder.BindToHandler(IntPtr.Zero, ref enumHandler, ref enumId, out items));

        object next;
        uint fetched;
        while (items.Next(1, out next, out fetched) == 0 && fetched == 1)
        {
            var item = (IShellItem2)next;
            var app = new AppEntry();
            if (item.GetDisplayName(0x80018001, out app.Id) != 0 || string.IsNullOrEmpty(app.Id)) continue;
            AppEntry old;
            if (item.GetDisplayName(0, out app.Name) != 0 || string.IsNullOrEmpty(app.Name)) continue;
            if (known.TryGetValue(app.Id, out old)) app.Icon = old.Icon;

            var target = new PROPERTYKEY();
            target.fmtid = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25");
            target.pid = 2;
            if (item.GetString(ref target, out app.Target) != 0 || app.Target == null) app.Target = "";
            if (app.Target.Length == 0) app.Target = Expand(app.Id);
            if (app.IsNoise) continue;
            list.Add(app);
        }

        ReadFolders(list);
        TellApart(list);
        list.Sort(delegate(AppEntry a, AppEntry b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
        return list;
    }

    // App IDs can start with a known folder GUID
    static string Expand(string id)
    {
        Guid folder;
        string path;
        var slash = id.IndexOf('\\');
        if (slash > 0 && Guid.TryParse(id.Substring(0, slash), out folder) && SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out path) == 0)
            return path + id.Substring(slash);
        return slash > 0 && Path.IsPathRooted(id) ? id : "";
    }

    // AppsFolder is flat. Read groups from both Start menu folders
    static void ReadFolders(List<AppEntry> list)
    {
        var placed = new Dictionary<AppEntry, bool>();
        var names = new Dictionary<string, string>();
        foreach (var menu in new Environment.SpecialFolder[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var root = Environment.GetFolderPath(menu);
            if (!Directory.Exists(root)) continue;
            var all = new EnumerationOptions();
            all.RecurseSubdirectories = true;
            foreach (var file in Directory.EnumerateFiles(root, "*.*", all))
            {
                var link = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
                if (!link && !file.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) continue;
                // Use the outermost folder for nested shortcuts
                var relative = file.Substring(root.Length).TrimStart('\\');
                var slash = relative.IndexOf('\\');
                var folder = slash < 0 ? "" : relative.Substring(0, slash);

                var id = ShortcutId(file, link);
                var title = Path.GetFileNameWithoutExtension(file);
                var apps = list.FindAll(delegate(AppEntry a) { return a.Id.Equals(id, StringComparison.OrdinalIgnoreCase); });
                if (apps.Count == 0) apps = list.FindAll(delegate(AppEntry a) { return a.Name.Equals(title, StringComparison.OrdinalIgnoreCase); });
                if (apps.Count == 1)
                {
                    // Prefer a top-level shortcut over a grouped one
                    var app = apps[0];
                    if (placed.ContainsKey(app) && folder.Length > 0) continue;
                    placed[app] = true;
                    if (folder.Length > 0 && !names.ContainsKey(folder)) names[folder] = DisplayName(Path.Combine(root, folder), folder);
                    app.Folder = folder.Length > 0 ? names[folder] : "";
                    app.FolderName = folder;
                    continue;
                }
                // Ambiguous name
                if (apps.Count > 1 || !link) continue;

                string target;
                try
                {
                    target = JumpList.TargetOf(file);
                }
                catch (Exception)
                {
                    continue;
                }
                if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || target.StartsWith("\\\\") || !File.Exists(target)) continue;
                var fallback = new AppEntry();
                fallback.Id = id.Length > 0 ? id : file;
                fallback.Shortcut = file;
                fallback.Name = title;
                fallback.Target = target;
                if (fallback.IsNoise) continue;
                if (list.Exists(delegate(AppEntry a) { return a.Target.Equals(target, StringComparison.OrdinalIgnoreCase) || a.Name.Equals(title, StringComparison.CurrentCultureIgnoreCase); })) continue;
                if (folder.Length > 0 && !names.ContainsKey(folder)) names[folder] = DisplayName(Path.Combine(root, folder), folder);
                fallback.Folder = folder.Length > 0 ? names[folder] : "";
                fallback.FolderName = folder;
                fallback.Icon = ShellIcon.FromPath(file, 32);
                list.Add(fallback);
            }
        }
    }

    static string ShortcutId(string file, bool link)
    {
        if (link)
        {
            string id;
            lock (shortcutIds)
                if (shortcutIds.TryGetValue(file, out id)) return id;
            id = AppIds.OfShortcut(file);
            lock (shortcutIds)
                shortcutIds[file] = id;
            return id;
        }
        foreach (var line in File.ReadAllLines(file))
            if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line.Substring(4).Trim();
        return "";
    }

    static Dictionary<string, string> shortcutIds = new Dictionary<string, string>();
    public static string ShortcutOf(string id)
    {
        if (id.Length == 0) return null;
        lock (shortcutIds)
            foreach (var pair in shortcutIds)
                if (pair.Value.Equals(id, StringComparison.OrdinalIgnoreCase)) return pair.Key;
        return null;
    }

    // Windows localizes its folder names
    static string DisplayName(string path, string fallback)
    {
        var itemId = typeof(IShellItem2).GUID;
        IShellItem2 item;
        string name;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out item) != 0) return fallback;
        return item.GetDisplayName(0, out name) == 0 && !string.IsNullOrEmpty(name) ? name : fallback;
    }

    // Include the version to tell these apart
    static void TellApart(List<AppEntry> list)
    {
        var names = new Dictionary<string, int>();
        foreach (var a in list)
        {
            int n;
            names.TryGetValue(a.Name, out n);
            names[a.Name] = n + 1;
        }
        foreach (var a in list)
        {
            if (names[a.Name] < 2 || !File.Exists(a.Target)) continue;
            var version = FileVersionInfo.GetVersionInfo(a.Target).ProductVersion;
            if (string.IsNullOrWhiteSpace(version)) continue;
            version = version.Trim();
            //Unity often appends a build hash
            var end = version.IndexOfAny(new char[] { '_', ' ', '+' });
            a.Name += " " + (end > 0 ? version.Substring(0, end) : version);
        }
    }

    static List<RecentFile> ReadFiles()
    {
        var list = new List<RecentFile>();
        var recent = new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.Recent));
        if (!recent.Exists) return list;
        var links = new List<FileInfo>(recent.GetFiles("*.lnk"));
        links.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
        foreach (var link in links)
        {
            if (list.Count >= MaxFiles) break;
            string path;
            try
            {
                path = JumpList.TargetOf(link.FullName);
            }
            catch (Exception)
            {
                continue;
            }
            // An offline network share can block the scan
            if (path.Length == 0 || path.StartsWith("\\\\") || !File.Exists(path)) continue;
            if (list.Exists(delegate(RecentFile f) { return f.Path.Equals(path, StringComparison.OrdinalIgnoreCase); })) continue;
            var file = new RecentFile();
            file.Path = path;
            file.Name = Path.GetFileName(path);
            file.Icon = JumpList.FileIcon(path);
            list.Add(file);
        }
        return list;
    }
}

public static class Usage
{
    static Dictionary<string, int> counts;
    static Dictionary<string, long> lastAdd = new Dictionary<string, long>();

    static string FileName
    {
        get { return ConfigFiles.State("apps.usage"); }
    }

    static Dictionary<string, int> Counts
    {
        get
        {
            if (counts != null) return counts;
            counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FileName))
                    foreach (var line in File.ReadAllLines(FileName, Encoding.UTF8))
                    {
                        int n;
                        var tab = line.IndexOf('\t');
                        if (tab > 0 && int.TryParse(line.Substring(0, tab), out n)) counts[line.Substring(tab + 1)] = n;
                    }
            }
            catch (Exception)
            {
            }
            return counts;
        }
    }

    public static int Of(string id)
    {
        int n;
        Counts.TryGetValue(id, out n);
        return n;
    }

    // Count launch and window creation once
    public static void Add(string id)
    {
        if (id.Length == 0) return;
        var now = Environment.TickCount64;
        long last;
        if (lastAdd.TryGetValue(id, out last) && now - last < 30000) return;
        lastAdd[id] = now;
        Counts[id] = Of(id) + 1;
        try
        {
            var lines = new List<string>();
            foreach (var pair in Counts)
                lines.Add(pair.Value + "\t" + pair.Key);
            File.WriteAllLines(FileName, lines, Encoding.UTF8);
        }
        catch (Exception)
        {
        }
    }

    public static List<AppEntry> Top(int count)
    {
        var list = AppCatalog.Searchable().FindAll(delegate(AppEntry a) { return Of(a.Id) > 0; });
        list.Sort(delegate(AppEntry a, AppEntry b)
        {
            var result = Of(b.Id).CompareTo(Of(a.Id));
            return result != 0 ? result : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });
        if (list.Count > count) list.RemoveRange(count, list.Count - count);
        return list;
    }
}
