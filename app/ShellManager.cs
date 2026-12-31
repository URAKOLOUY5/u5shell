using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace u5shell;

public class ShellManager
{
    public Action<string> Log;

    class ScreenWindows
    {
        public ScreenInfo Screen;
        public DesktopWindow Desktop;
        public PanelWindow Panel;
    }

    OverlayWindow overlay;
    List<ScreenWindows> screens = new List<ScreenWindows>();
    FileSystemWatcher watcher;
    DispatcherTimer fileChange;
    DispatcherTimer debounce;
    string configText;
    string themeText;
    CssTheme theme;
    int retries;

    public ShellManager(OverlayWindow overlay)
    {
        this.overlay = overlay;
    }

    public void Start()
    {
        debounce = new DispatcherTimer();
        debounce.Interval = TimeSpan.FromMilliseconds(400);
        debounce.Tick += delegate
        {
            debounce.Stop();
            if (DisplayChanged()) Reload();
        };
        fileChange = new DispatcherTimer();
        fileChange.Interval = TimeSpan.FromMilliseconds(100);
        fileChange.Tick += delegate
        {
            fileChange.Stop();
            ApplyFiles();
        };

        if (Log != null) Log("config.ini and theme.css from " + ConfigFiles.Folder + ", defaults and icons from " + ConfigFiles.Defaults);
        watcher = new FileSystemWatcher(ConfigFiles.Folder);
        watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
        watcher.Changed += OnFileChanged;
        watcher.Created += OnFileChanged;
        watcher.Renamed += OnFileRenamed;
        watcher.EnableRaisingEvents = true;

        ScreenService.Changed += OnDisplayChanged;
        ExplorerShell.Log = Log;
        StoreAppHost.Log = Log;
        WindowsToasts.Log = Log;
        ExplorerShell.SendAway();
        Load();
        TrayHost.Instance.Start();
        KeyboardIndicator.HideLangBar();
        Switcher.Instance.Log = Log;
        Switcher.Instance.Start();
        WinKey.Start();
        Magnifier.Start();
        ElevatedHelper.Log = Log;
        ElevatedHelper.Start();
    }

    void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        Schedule(e.Name);
    }

    void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        Schedule(e.Name);
    }

    void Schedule(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower != "theme.css" && lower != "config.ini") return;
        Dispatcher.UIThread.Post(delegate
        {
            retries = 0;
            fileChange.Stop();
            fileChange.Start();
        });
    }

    bool DisplayChanged()
    {
        var current = ScreenService.All;
        if (screens.Count != current.Count) return true;
        // Each reload can change the work area when panels reserve space
        for (var i = 0; i < screens.Count; i++)
            if (!screens[i].Screen.SameDisplay(current[i])) return true;
        return false;
    }

    void OnDisplayChanged()
    {
        Dispatcher.UIThread.Post(delegate
        {
            debounce.Stop();
            debounce.Start();
        });
    }

    public void Reload()
    {
        CloseWindows();
        Load();
    }

    void ApplyFiles()
    {
        var newConfig = ConfigFiles.Read(ConfigFiles.Config);
        var newTheme = ConfigFiles.Read(ConfigFiles.Theme);
        if (newConfig == null || newTheme == null)
        {
            if (retries++ < 20) fileChange.Start();
            else if (Log != null) Log("config.ini or theme.css is empty or can not be read, nothing changed");
        }
        if (newConfig == null) newConfig = configText;
        if (newTheme == null) newTheme = themeText;
        if (newConfig == configText && newTheme == themeText) return;
        try
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            var what = newConfig == configText ? "theme.css" : newTheme == themeText ? "config.ini" : "config.ini and theme.css";
            Use(newConfig, newTheme);
            if (Log != null) Log(what + " applied in " + time.ElapsedMilliseconds + "ms");
        }
        catch (Exception e)
        {
            if (Log != null) Log("SHELL ERR " + e.ToString());
        }
    }


    string FullTheme(string userText)
    {
        var defaults = "";
        try
        {
            var path = Path.Combine(ConfigFiles.Defaults, "theme.css");
            if (File.Exists(path))
            {
                var full = Path.GetFullPath(path);
                var mine = Path.GetFullPath(ConfigFiles.Theme);
                if (!string.Equals(full, mine, StringComparison.OrdinalIgnoreCase)) defaults = File.ReadAllText(path);
            }
        }
        catch (Exception)
        {
        }
        if (defaults.Length == 0) return userText;
        return defaults + "\n" + userText;
    }

    void InstallStyles(CssTheme next)
    {
        if (Application.Current == null) return;
        WindowTheme.Install(next);
        foreach (var warning in next.Warnings)
            if (Log != null) Log("theme: " + warning);
    }

    void Use(string newConfig, string newTheme)
    {
        var restyle = theme == null || newTheme != themeText;
        CssTheme nextTheme = null;
        if (restyle) nextTheme = CssTheme.Read(FullTheme(newTheme));
        var config = ShellConfig.Read(newConfig);
        if (configText == null)
            Locale.Load(config.Text("general", "language", "auto"), ConfigFiles.Defaults, ConfigFiles.Folder);
        configText = newConfig;
        themeText = newTheme;
        if (nextTheme != null)
        {
            InstallStyles(nextTheme);
            theme = nextTheme;
            SessionScreen.CloseOpen();
        }
        IconTheme.Log = Log;
        IconTheme.Use(config.Text("icons", "theme", IconLookup.BundledTheme));
        overlay.SetTarget(config.Text("notifications", "screen", "primary"));
        ToastSound.Enabled = config.Flag("notifications", "sound", true);
        ToastSound.Silent = config.List("notifications", "silent_apps");
        ToastSound.Variant = config.Text("notifications", "sound_theme", "system").Trim().ToLowerInvariant();
        Switcher.Instance.Configure(config, restyle);
        WinKey.Log = Log;
        WinKey.SetBinds(config.Binds());
        Runner.Use(config);
        Magnifier.Log = Log;
        Magnifier.Use(config.Flag("zoom", "enabled", true), config.Text("zoom", "modifier", "<ctrl> <alt>"), config.Decimal("zoom", "step", 1.25),
            config.Decimal("zoom", "max", 16), config.Decimal("zoom", "glide", 60), config.Flag("zoom", "smoothing", true));
        ClipboardHistory.Log = Log;
        ClipboardHistory.Use(config.Flag("clipboard", "enabled", true), config.Number("clipboard", "days", 30),
            config.Number("clipboard", "items", 1000), config.Flag("clipboard", "images", true));
        DeviceHost.Log = Log;
        DeviceHost.Start();
        TrayHost.Instance.Takeover = config.TrayTakeover();

        ShowDesktop.Reset();
        for (var i = 0; i < screens.Count; i++)
            Show(screens[i], i, config);

        if (config.Flag("shell", "store_apps", true))
        {
            WindowsToasts.Start();
            StoreAppHost.WindowsKeys = config.Flag("shell", "windows_keys", false);
            StoreAppHost.Start();
        }
    }

    void Show(ScreenWindows s, int index, ShellConfig config)
    {
        var desktop = config.Desktop(index, s.Screen);
        if (!desktop.Enabled)
        {
            if (s.Desktop != null) s.Desktop.Close();
            s.Desktop = null;
        }
        else if (s.Desktop != null) s.Desktop.Apply(index, desktop);
        else
        {
            s.Desktop = new DesktopWindow(s.Screen, index, desktop);
            s.Desktop.Show();
        }

        var panel = config.Panel(index, s.Screen);
        if (!panel.Enabled)
        {
            if (s.Panel != null) s.Panel.Close();
            s.Panel = null;
        }
        else if (s.Panel != null) s.Panel.Apply(panel, config);
        else
        {
            s.Panel = new PanelWindow(s.Screen, index, panel, config);
            s.Panel.Show();
        }
        var wallpaper = s.Desktop?.Content as Border ?? DesktopWindow.BuildRoot(s.Screen, index, desktop);
        ShowDesktop.Add(s.Screen, wallpaper, s.Panel);
    }

    void Load()
    {
        WidgetFactory.Log = Log;
        TrayHost.Instance.Log = Log;
        TaskHost.Instance.Log = Log;
        MediaHost.Instance.Log = Log;
        JumpList.Log = Log;
        PinnedApps.Log = Log;
        AppCatalog.Log = Log;
        StartMenu.Log = Log;
        Launcher.Log = Log;
        try
        {
            foreach (var screen in ScreenService.All)
                screens.Add(new ScreenWindows { Screen = screen });
            Use(ConfigFiles.Read(ConfigFiles.Config) ?? configText ?? "", ConfigFiles.Read(ConfigFiles.Theme) ?? themeText ?? "");
            if (Log != null) Log("shell loaded: " + screens.Count + " screens");
        }
        catch (Exception e)
        {
            if (Log != null) Log("SHELL ERR " + e.ToString());
        }
    }

    void CloseWindows()
    {
        ShowDesktop.Reset();
        foreach (var s in screens)
        {
            if (s.Desktop != null) s.Desktop.Close();
            if (s.Panel != null) s.Panel.Close();
        }
        screens.Clear();
    }

    public void Close()
    {
        ScreenService.Changed -= OnDisplayChanged;
        if (watcher != null) watcher.Dispose();
        if (debounce != null) debounce.Stop();
        if (fileChange != null) fileChange.Stop();
        Switcher.Instance.Stop();
        WinKey.Stop();
        Magnifier.Stop();
        SearchPopup.ClearCache();
        ClipboardHistory.Stop();
        DeviceHost.Stop();
        ElevatedHelper.Stop();
        TrayHost.Instance.Stop();
        TaskHost.Instance.Stop();
        CloseWindows();
        WindowsToasts.Stop();
        StoreAppHost.Stop();
        RestartExplorer();
    }

    void EndLeftoverExplorer()
    {
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("explorer"))
        {
            if (p.MainWindowHandle != IntPtr.Zero) continue;
            p.Kill();
            p.WaitForExit(2000);
            if (Log != null) Log("ended leftover explorer " + p.Id);
        }
    }

    void RestartExplorer()
    {
        try
        {
            if (ExplorerShell.WaitForTaskbar(3000)) return;
            EndLeftoverExplorer();
            if (ExplorerShell.WaitForTaskbar(1500)) return;
            ExplorerShell.StartAsShell();
        }
        catch (Exception e)
        {
            if (Log != null) Log("explorer restart failed: " + e.Message);
        }
    }
}
