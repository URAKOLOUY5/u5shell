using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace u5shell;

public class StartWidget : Widget
{
    public StartSettings Settings;
    public ScreenInfo Screen;
    public string Edge;
    public StartWindow Menu;

    ShellBox hit;
    ShellBox root;
    ShellBox iconBox;
    // Ignore releases that started outside the button
    bool pressed;
    Thickness baseMargin;
    bool hasMargin;
    bool extended;
    TopLevel host;
    EventHandler hostOpened;

    public StartWidget(StartSettings settings, ScreenInfo screen, string edge)
    {
        Settings = settings;
        Screen = screen;
        Edge = edge;
    }

    public override Control Build()
    {
        root = new ShellBox();
        root.Classes.Add("widget");
        root.Classes.Add("start");
        iconBox = new ShellBox();
        iconBox.Classes.Add("start-icon");
        iconBox.Child = BuildIcon();
        root.Child = iconBox;
        hit = new ShellBox();
        hit.Background = Brushes.Transparent;
        hit.Child = root;
        hit.PointerEntered += delegate { root.SetPseudo(":pointerover", true); };
        hit.PointerExited += delegate { root.SetPseudo(":pointerover", false); Press(false); };
        hit.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(hit).Properties.IsLeftButtonPressed) return;
            Press(true);
        };
        hit.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            //Consume this click before the panel dismisses Start
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            var click = pressed;
            Press(false);
            if (click) StartMenu.Toggle(this);
        };
        root.LayoutUpdated += delegate
        {
            if (extended) return;
            extended = true;
            Extend();
        };
        root.AttachedToVisualTree += delegate
        {
            host = TopLevel.GetTopLevel(root);
            if (host == null) return;
            hostOpened = delegate { Extend(); };
            host.Opened += hostOpened;
        };
        root.DetachedFromVisualTree += delegate
        {
            if (host != null && hostOpened != null) host.Opened -= hostOpened;
            host = null;
            hostOpened = null;
        };
        StartMenu.Add(this);
        return hit;
    }

    // Apply :active to both the button and its icon
    void Press(bool on)
    {
        pressed = on;
        root.SetPseudo(":pressed", on);
        iconBox.SetPseudo(":pressed", on);
    }

    public override void Restyle()
    {
        Extend();
    }

    void Extend()
    {
        if (Panel == null) return;
        if (!hasMargin)
        {
            baseMargin = root.Margin;
            hasMargin = true;
        }
        else root.Margin = baseMargin;
        PanelInput.Extend(hit, root, Edge, Panel.HitInset);
    }

    Control BuildIcon()
    {
        if (Settings.Icon.Length > 0)
        {
            // Check the custom path, user config and bundled icons in order
            var file = Path.Combine(ConfigFiles.Folder, Environment.ExpandEnvironmentVariables(Settings.Icon));
            if (!File.Exists(file)) file = Path.Combine(ConfigFiles.Defaults, Environment.ExpandEnvironmentVariables(Settings.Icon));
            // SVGs inherit the current .start-icon color
            if (file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && File.Exists(file))
            {
                var svg = IconView.Glyph("");
                svg.FallbackFile = file;
                return svg;
            }
            try
            {
                var image = new IconView();
                image.Source = new Bitmap(file);
                RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
                return image;
            }
            catch (Exception e)
            {
                if (StartMenu.Log != null) StartMenu.Log("start icon: " + e.Message);
            }
        }

        var logo = IconView.Glyph("start-here");
        logo.FallbackFile = Path.Combine(IconLookup.BundledRoot, IconLookup.BundledTheme, "24x24", "start-here.svg");
        return logo;
    }

    public void ShowOpen(bool open)
    {
        root.Classes.Set("open", open);
    }

    // Screen pixels
    public bool ButtonRect(out RECT r)
    {
        r = new RECT();
        if (TopLevel.GetTopLevel(root) == null) return false;
        r = PanelInput.ButtonRect(root, Panel);
        return true;
    }

    public override void Dispose()
    {
        StartMenu.Remove(this);
    }
}

public static class StartMenu
{
    public static Action<string> Log;

    static List<StartWidget> widgets = new List<StartWidget>();
    static StartWidget openAt;

    public static void Add(StartWidget w)
    {
        widgets.Add(w);
        // Track app launches
        TaskHost.Instance.Start();
        AppCatalog.Refresh();
    }

    static StartWindow MenuOf(StartWidget w)
    {
        if (w.Menu != null) return w.Menu;
        w.Menu = new StartWindow(w.Settings, w.Screen);
        w.Menu.Gone += delegate { Closed(w); };
        w.Menu.Closed += delegate
        {
            if (openAt == w) Closed(w);
            w.Menu = null;
        };
        // Reset the button as soon as the fade starts
        w.Menu.Fading += delegate { if (openAt == w) w.ShowOpen(false); };
        return w.Menu;
    }

    public static void Remove(StartWidget w)
    {
        widgets.Remove(w);
        if (w.Menu != null) w.Menu.Retire();
    }

    // A second press reverses the fade unless it caused focus loss
    public static void Toggle(StartWidget w)
    {
        if (openAt == w && (!w.Menu.Leaving || w.Menu.LeftByFocus))
        {
            w.Menu.Dismiss();
            return;
        }
        if (!w.ButtonRect(out var button)) return;
        w.Panel?.RevealForStart();
        var panel = w.Panel?.PanelRect() ?? button;
        if (openAt != null && openAt != w) openAt.ShowOpen(false);
        var menu = MenuOf(w);
        openAt = w;
        TaskHost.Instance.MenuOpen = true;
        w.ShowOpen(true);
        FlyoutManager.Show(w, menu, button, panel, w.Edge);
    }

    //Win opens Start on the monitor under the pointer
    public static void Toggle()
    {
        if (widgets.Count == 0) return;
        var cursor = Native.CursorPosition();
        var screen = ScreenService.DeviceNameFromRect(cursor.X, cursor.Y, cursor.X + 1, cursor.Y + 1);
        var w = widgets.Find(delegate(StartWidget x) { return x.Screen.DeviceName == screen; }) ?? widgets[0];
        Toggle(w);
    }

    static void Closed(StartWidget w)
    {
        w.Panel?.StartClosed();
        if (openAt != w) return;
        w.ShowOpen(false);
        openAt = null;
        TaskHost.Instance.MenuOpen = false;
    }
}

public static class Favorites
{
    static List<string> ids;

    // Let menus on other monitors detect changes
    public static int Version;

    static string FileName
    {
        get { return ConfigFiles.State("apps.favorites"); }
    }

    static List<string> Ids
    {
        get
        {
            if (ids != null) return ids;
            try
            {
                if (File.Exists(FileName)) ids = new List<string>(File.ReadAllLines(FileName, Encoding.UTF8));
            }
            catch (Exception)
            {
            }
            // Wait for the app list before looking up the browser
            if (ids == null && AppCatalog.Apps.Count > 0) ids = Defaults();
            return ids ?? new List<string>();
        }
    }

    //Default favorites in display order 
    // (TODO: MAKE THEM EDITABLE)
    static List<string> Defaults()
    {
        var list = new List<string>();
        list.Add("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel");
        list.Add("Microsoft.Windows.Explorer");
        list.Add("Microsoft.WindowsStore_8wekyb3d8bbwe!App");
        var browser = DefaultBrowser();
        if (browser != null) list.Add(browser.Id);
        return list;
    }

    static AppEntry DefaultBrowser()
    {
        using (var choice = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\Shell\\Associations\\UrlAssociations\\https\\UserChoice"))
        {
            var prog = choice == null ? null : choice.GetValue("ProgId") as string;
            if (prog != null)
                using (var app = Registry.ClassesRoot.OpenSubKey(prog + "\\Application"))
                {
                    var id = app == null ? null : app.GetValue("AppUserModelId") as string;
                    var found = id == null ? null : AppCatalog.Find(id);
                    if (found != null) return found;
                }
        }
        foreach (var name in new string[] { "Zen", "Firefox", "Google Chrome", "Brave", "Vivaldi", "Opera", "Microsoft Edge" })
        {
            var found = AppCatalog.Apps.Find(delegate(AppEntry a) { return a.Name.Equals(name, StringComparison.OrdinalIgnoreCase); });
            if (found != null) return found;
        }
        return null;
    }

    public static List<AppEntry> Apps()
    {
        var list = new List<AppEntry>();
        foreach (var id in Ids)
        {
            var a = AppCatalog.Find(id);
            if (a != null) list.Add(a);
        }
        return list;
    }

    public static bool Contains(AppEntry app)
    {
        return Ids.Exists(delegate(string id) { return id.Equals(app.Id, StringComparison.OrdinalIgnoreCase); });
    }

    public static void Toggle(AppEntry app)
    {
        if (Contains(app)) Ids.RemoveAll(delegate(string id) { return id.Equals(app.Id, StringComparison.OrdinalIgnoreCase); });
        else Ids.Add(app.Id);
        Version++;
        try
        {
            File.WriteAllLines(FileName, Ids, Encoding.UTF8);
        }
        catch (Exception e)
        {
            if (StartMenu.Log != null) StartMenu.Log("favorites not saved: " + e.Message);
        }
    }
}
