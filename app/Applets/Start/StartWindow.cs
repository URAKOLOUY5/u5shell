using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public partial class StartWindow : FlyoutWindow
{
    const int TopApps = 10;

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    StartSettings settings;
    // Stays open through the exit animation
    bool open;
    // Close after hiding
    bool retired;
    //The catalog changed while the menu was open
    bool behind;
    // Ignore callbacks from earlier openings
    int turn;
    // Window to restore focus to
    IntPtr before;
    int favoritesSeen;
    //Fires after hiding
    public event Action Gone;
    // Fires when the fade starts
    public event Action Fading;
    bool leftByFocus;
    object exit;
    // Ignore pointer input during transitions
    bool settling;
    bool Still
    {
        get { return settling || leaving || Sizing; }
    }
    Border rootBox;
    // Keep Start open while its context menu is up
    PopupMenu context;
    RECT contextArea;

    StackPanel favorites = new StackPanel();
    StartList list;
    TextBox search = new TextBox { Text = "" };
    protected override TextBox Search => search;
    TextBlock hint = new TextBlock();

    Window flyout;
    IntPtr flyoutHwnd;
    Border flyoutRoot;
    StartList sub;
    // Parent of the visible submenu
    StartRow openRow;
    bool inSub;

    Win32Properties.CustomWindowStylesCallback flyoutStyles;
    Win32Properties.CustomWndProcHookCallback flyoutFocusHook;

    public StartWindow(StartSettings settings, ScreenInfo screen) : base(screen)
    {
        WindowTheme.Attach(this, "start");
        this.settings = settings;
        var root = new Border();
        rootBox = root;
        root.Classes.Add("start-menu");
        var columns = new DockPanel();
        root.Child = columns;
        columns.Children.Add(BuildSide());

        var main = new DockPanel();
        columns.Children.Add(main);
        main.Children.Add(BuildSearch());
        list = new StartList("start-main");
        list.Inert = delegate { return Still; };
        list.Hovered += HoverMain;
        list.Clicked += delegate(StartRow row) { Activate(row); };
        list.RightClicked += delegate(StartRow row) { OpenContext(row.App); };
        main.Children.Add(list.Root);
        // Keep long queries from stretching the menu
        searchBox.Bind(Layoutable.WidthProperty, list.Root.GetObservable(Layoutable.WidthProperty));
        Content = root;
        FillMain();
        FillFavorites();
        SetUpResize();

        AppCatalog.Changed += OnCatalog;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Closed += OnClosed;
    }

    void OnClosed(object sender, EventArgs e)
    {
        AppCatalog.Changed -= OnCatalog;
        CssMotion.Cancel(exit);
        exit = null;
        if (flyout != null) flyout.Close();
    }

    // Keep the full list size while filtering
    void Measure()
    {
        scale = RenderScaling;
        if (!double.IsNaN(list.Root.Width)) return;
        UpdateLayout();
        list.Root.Width = list.Root.Bounds.Width;
        list.Root.Height = list.Root.Bounds.Height;
    }

    static void PutAway(Window w, IntPtr h)
    {
        if (!w.IsVisible) return;
        w.Hide();
        Native.SetWindowPos(h, IntPtr.Zero, Away, Away, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE | Native.SWP_NOZORDER);
    }

    Border BuildSide()
    {
        var side = new Border();
        this.side = side;
        side.Classes.Add("start-side");
        var panel = new DockPanel();
        panel.LastChildFill = false;
        side.Child = panel;
        DockPanel.SetDock(favorites, Dock.Top);
        panel.Children.Add(favorites);

        var session = new StackPanel();
        session.Classes.Add("start-session");
        DockPanel.SetDock(session, Dock.Bottom);
        panel.Children.Add(session);
        foreach (var a in Session.Actions)
            if (a.InSideBar)
            {
                var glyph = StartList.GlyphText(a.Glyph);
                glyph.Classes.Add("start-session-icon");
                session.Children.Add(SideButton(glyph, a.Name, delegate { RunSession(a); }, null));
            }
        resizeGrab = new Border();
        resizeGrab.Classes.Add("start-resize-grab");
        resizeGrab.IsVisible = false;
        session.Children.Add(resizeGrab);
        return side;
    }

    Border SideButton(Control icon, string tip, Action run, AppEntry app)
    {
        var box = new Border();
        box.Classes.Add("start-button-box");
        box.Child = icon;
        //Make the whole button clickable
        var area = new Grid();
        area.Background = Brushes.Transparent;
        var b = new ShellBox();
        b.Classes.Add("start-button");
        b.IsHitTestVisible = false;
        b.Child = box;
        area.Children.Add(b);
        ToolTip.SetTip(area, tip);
        area.PointerEntered += delegate { if (!Still) b.SetPseudo(":pointerover", true); };
        area.PointerExited += delegate
        {
            b.SetPseudo(":pointerover", false);
            b.SetPseudo(":pressed", false);
        };
        area.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(area).Properties.IsLeftButtonPressed) return;
            if (!Still) b.SetPseudo(":pressed", true);
        };
        area.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            b.SetPseudo(":pressed", false);
            if (e.InitialPressMouseButton == MouseButton.Left) run();
            else if (e.InitialPressMouseButton == MouseButton.Right) OpenContext(app);
        };
        var root = new Border();
        root.Child = area;
        return root;
    }

    void FillFavorites()
    {
        favoritesSeen = Favorites.Version;
        favorites.Children.Clear();
        foreach (var app in Favorites.Apps())
        {
            var image = new IconView();
            image.Classes.Add("start-favorite-icon");
            image.Source = app.Icon;
            favorites.Children.Add(SideButton(image, app.Name, delegate { Dismiss(); app.Open(); }, app));
        }
    }

    Border BuildSearch()
    {
        var box = new Border();
        searchBox = box;
        box.Classes.Add("start-search");
        DockPanel.SetDock(box, Dock.Bottom);
        var content = new DockPanel();
        box.Child = content;
        var icon = StartList.GlyphText("\uE721");
        icon.Classes.Add("start-search-icon");
        content.Children.Add(icon);

        hint.Text = Locale.Get("common.search");
        hint.Classes.Add("start-search-hint");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;

        search.Classes.Add("start-search-input");
        search.ContextMenu = null;
        search.VerticalAlignment = VerticalAlignment.Center;
        search.TextChanged += delegate
        {
            hint.IsVisible = search.Text.Length == 0;
            FillMain();
        };
        var layers = new Grid();
        layers.Children.Add(hint);
        layers.Children.Add(search);
        content.Children.Add(layers);
        return box;
    }

    void OnCatalog()
    {
        if (!open)
        {
            Refill();
            return;
        }
        behind = true;
        // Don't replace a row under the pointer
        if (openRow != null || list.Current != null) return;
        FillFavorites();
        FillMain();
    }

    void Refill()
    {
        behind = false;
        FillFavorites();
        FillMain();
        // Force a fresh measurement
        list.Root.Width = double.NaN;
        list.Root.Height = double.NaN;
    }

    void FillMain()
    {
        HideChildren();
        var text = search.Text.Trim();
        if (text.Length > 0)
        {
            list.Fill(StartSearch.Find(text));
            list.Step(1);
            return;
        }

        var rows = new List<StartRow>();
        if (Usage.Top(TopApps).Count > 0) rows.Add(StartRow.Group(Locale.Get("start.frequent"), "\uE81C", delegate { return Usage.Top(TopApps).ConvertAll(StartRow.Of); }));
        if (AppCatalog.Files.Count > 0) rows.Add(StartRow.Group(Locale.Get("start.recent-files"), "\uE81C", delegate { return AppCatalog.Files.ConvertAll(StartRow.Of); }));
        if (rows.Count > 0) rows.Add(StartRow.Line());

        var apps = AppRows();
        rows.AddRange(apps);
        if (apps.Count > 0) rows.Add(StartRow.Line());

        rows.Add(StartRow.Group(Locale.Get("start.power"), "\uE7E8", delegate { return Session.Actions.ConvertAll(SessionRow); }));
        list.Fill(rows);
    }

    //  Sort folders and apps separately, folders first
    static List<StartRow> AppRows()
    {
        var rows = new List<StartRow>();
        var folders = new Dictionary<string, List<AppEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in AppCatalog.Apps)
        {
            if (a.Folder.Length == 0)
            {
                rows.Add(StartRow.Of(a));
                continue;
            }
            if (!folders.ContainsKey(a.Folder)) folders[a.Folder] = new List<AppEntry>();
            folders[a.Folder].Add(a);
        }
        foreach (var folder in folders)
        {
            // Flatten single-app folders
            if (folder.Value.Count == 1) rows.Add(StartRow.Of(folder.Value[0]));
            else
            {
                var icon = FolderIcon(folder.Value[0].FolderName ?? folder.Key);
                rows.Add(StartRow.Group(folder.Key, icon, delegate { return folder.Value.ConvertAll(StartRow.Of); }));
            }
        }
        rows.Sort(delegate(StartRow a, StartRow b)
        {
            if ((a.Children != null) != (b.Children != null)) return a.Children != null ? -1 : 1;
            return string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase);
        });
        return rows;
    }

    internal static string FolderIcon(string name)
    {
        // Use the on-disk name even when Windows translates the label
        var key = name.ToLowerInvariant().Replace(' ', '-').Replace('_', '-');
        return key switch
        {
            "downloads" => "folder-download",
            "windows-accessories" => "folder-accessories",
            "windows-accessibility" => "folder-accessibility",
            "windows-administrative-tools" => "folder-administrative-tools",
            _ => "folder-" + key
        };
    }

    StartRow SessionRow(SessionAction action)
    {
        var r = new StartRow();
        r.Text = action.Name;
        r.Glyph = action.Glyph;
        r.Run = delegate { RunSession(action); };
        return r;
    }

    void Activate(StartRow row)
    {
        if (row == null || row.Passive) return;
        if (row.Children != null)
        {
            list.Select(row, false);
            ShowChildren(row);
            return;
        }
        Dismiss();
        row.Run();
    }

    void RunSession(SessionAction action)
    {
        Dismiss();
        if (!action.Confirm || !settings.Confirm)
        {
            action.Run();
            return;
        }
        SessionScreen.Show(action, screen);
    }

    void OpenContext(AppEntry app)
    {
        if (app == null) return;
        var entries = new List<MenuEntry>();
        var start = new MenuEntry(Locale.Get("common.open"), delegate { Dismiss(); app.Open(); });
        start.Icon = app.Icon;
        entries.Add(start);
        if (app.CanElevate) entries.Add(new MenuEntry(Locale.Get("common.run-as-admin"), delegate { Dismiss(); app.OpenAsAdmin(); }, "dialog-password"));
        entries.Add(MenuEntry.Line());
        entries.Add(new MenuEntry(Favorites.Contains(app) ? Locale.Get("start.remove-favorite") : Locale.Get("start.add-favorite"), delegate
        {
            Favorites.Toggle(app);
            FillFavorites();
        }, Favorites.Contains(app) ? "bookmark-remove" : "bookmark-new"));
        if (!app.IsDocument)
        {
            var pin = PinWriter.Of(app);
            var pinned = PinWriter.Match(TaskHost.Instance.Pins, pin);
            entries.Add(new MenuEntry(pinned != null ? Locale.Get("common.unpin-taskbar") : Locale.Get("common.pin-taskbar"), delegate
            {
                if (pinned != null) PinWriter.Unpin(pinned);
                else PinWriter.Pin(pin);
                TaskHost.Instance.Reload();
            }, pinned != null ? "unpin" : "pin"));
        }

        var menu = new PopupMenu(entries);
        context = menu;
        menu.Closed += delegate
        {
            var mouse = Native.CursorPosition();
            var stay = Inside(contextArea, mouse) || Over(hwnd, mouse) || Over(flyoutHwnd, mouse);
            Dispatcher.UIThread.Post(delegate
            {
                if (context != menu) return;
                context = null;
                if (!open) return;
                // Clicking outside dismisses both menus
                if (stay) TakeFocus();
                else Dismiss();
            }, DispatcherPriority.Background);
        };
        contextArea = menu.ShowFrom(Native.CursorPosition(), screen);
    }

    static bool Inside(RECT r, Native.POINT p)
    {
        return p.X >= r.left && p.X < r.right && p.Y >= r.top && p.Y < r.bottom;
    }

    static bool Over(IntPtr h, Native.POINT p)
    {
        RECT r;
        return h != IntPtr.Zero && Native.IsWindowVisible(h) && Native.GetWindowRect(h, out r) && Inside(r, p);
    }

    void HoverMain(StartRow row)
    {
        if (context != null) return;
        inSub = false;
        list.Select(row, false);
        ShowChildren(row);
    }

    void HoverSub(StartRow row)
    {
        if (context != null) return;
        inSub = true;
        list.Select(openRow, false);
        sub.Select(row, false);
    }

    void HideChildren()
    {
        openRow = null;
        inSub = false;
        //Move offscreen to avoid flashing at the previous row
        if (flyout != null) PutAway(flyout, flyoutHwnd);
    }

    void BuildFlyout()
    {
        flyout = new Window();
        WindowTheme.Attach(flyout, "start");
        var window = flyout;
        Prepare(window);
        flyoutStyles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW | (uint)Native.WS_EX_NOACTIVATE); };
        Win32Properties.AddWindowStylesCallback(window, flyoutStyles);
        flyoutFocusHook = Native.RefuseFocus(window);
        flyoutRoot = new Border();
        flyoutRoot.Classes.Add("start-flyout");
        flyoutRoot.Classes.Add("right");
        sub = new StartList();
        sub.Inert = delegate { return Still; };
        sub.Hovered += HoverSub;
        sub.Clicked += Activate;
        sub.RightClicked += delegate(StartRow r) { OpenContext(r.App); };
        flyoutRoot.Child = sub.Root;
        window.Content = flyoutRoot;
        window.MaxHeight = screen.Height / scale * 0.9;
        window.Opened += delegate { flyoutHwnd = Win32Window.Handle(window); };
        window.Closed += delegate
        {
            if (flyoutFocusHook != null) Win32Window.RemoveHook(window, flyoutFocusHook);
            flyoutFocusHook = null;
            Win32Properties.RemoveWindowStylesCallback(window, flyoutStyles);
            flyoutStyles = null;
            if (flyout == window)
            {
                flyout = null;
                flyoutHwnd = IntPtr.Zero;
                flyoutRoot = null;
                sub = null;
            }
        };
    }

    void ShowChildren(StartRow row)
    {
        if (!open || row == openRow) return;
        if (row == null || row.Children == null)
        {
            HideChildren();
            return;
        }
        if (flyout == null) BuildFlyout();
        // Only animate when opening the first submenu
        var fresh = openRow == null;
        openRow = row;
        inSub = false;
        sub.Fill(row.Children());
        if (fresh) CssMotion.Place(flyoutRoot);
        flyout.Show();
        if (flyoutHwnd == IntPtr.Zero) flyoutHwnd = Win32Window.Handle(flyout);
        flyout.UpdateLayout();

        RECT main;
        Native.GetWindowRect(hwnd, out main);
        var w = (int)Math.Ceiling(flyout.ClientSize.Width * scale);
        var h = (int)Math.Ceiling(flyout.ClientSize.Height * scale);
        // Skip transparent margins when placing the submenu
        var mm = rootBox.Margin;
        var fm = flyoutRoot.Margin;
        var x = (int)Math.Round(main.right - (mm.Right + fm.Left) * scale);
        var left = x + w > screen.Right;
        if (left) x = (int)Math.Round(main.left + (mm.Left + fm.Right) * scale) - w;
        // Let the theme pick the slide direction
        if (flyoutRoot.Classes.Contains("left") != left)
        {
            flyoutRoot.Classes.Set("left", left);
            flyoutRoot.Classes.Set("right", !left);
            flyout.UpdateLayout();
        }
        // Align the first submenu item with its parent
        var y = (int)Math.Round(row.Root.PointToScreen(new Point(0, 0)).Y - flyoutRoot.Padding.Top * scale);
        y = Math.Max(screen.Top, Math.Min(y, Math.Max(main.bottom, screen.Top + h) - h));
        Native.SetWindowPos(flyoutHwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
        if (fresh)
            CssMotion.Open(flyoutRoot, delegate { return openRow == row; }, null);
        else CssMotion.Rest(flyoutRoot);
    }

    void EnterChildren(StartRow row)
    {
        ShowChildren(row);
        inSub = true;
        if (sub.Current == null) sub.Step(1);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var current = inSub ? sub : list;
        var row = current.Current;
        var group = !inSub && row != null && row.Children != null;
        e.Handled = true;
        if (e.Key == Key.Down || e.Key == Key.Up)
        {
            if (!inSub) HideChildren();
            current.Step(e.Key == Key.Down ? 1 : -1);
        }
        else if (group && (e.Key == Key.Enter || e.Key == Key.Right)) EnterChildren(row);
        else if (e.Key == Key.Enter) Activate(row);
        else if (e.Key == Key.Left && openRow != null) HideChildren();
        else e.Handled = false;
    }

    // Place Start next to the button, inward from the panel edge
    public override void ShowAt(RECT button, RECT panel, string edge)
    {
        if (Leaving)
        {
            Revive(button, panel, edge);
            return;
        }
        var mine = ++turn;
        HideChildren();
        open = true;
        leaving = false;
        leftByFocus = false;
        //  Ignore hover while the menu moves
        settling = true;
        if (favoritesSeen != Favorites.Version) FillFavorites();
        // Apply .start-menu:entering before the first frame
        CssMotion.Place(rootBox);
        if (!IsVisible) Position = new PixelPoint(Away, Away);
        ShowWindow();
        PlaceAt(button, panel, edge);

        var front = GetForegroundWindow();
        if (front != hwnd) before = front;
        TakeFocus(opening: true);
        CssMotion.Open(rootBox, delegate { return mine == turn && !leaving && !closing; }, delegate
        {
            if (mine != turn) return;
            settling = false;
            if (leaving || closing) return;
            list.HoverAtMouse();
            // Defer the catalog scan until the animation finishes
            AppCatalog.Refresh();
        });
    }

    void PlaceAt(RECT button, RECT panel, string edge)
    {
        scale = RenderScaling;
        var room = screen.Height;
        if (edge == "bottom") room = panel.top - screen.Top;
        else if (edge == "top") room = screen.Bottom - panel.bottom;
        MaxHeight = room / scale;
        Measure();
        UpdateLayout();
        // Another monitor may have changed the saved size
        ApplySize(screen.Width / scale, MaxHeight);
        UpdateLayout();

        (growRight, growUp) = PlaceInCorner(button, panel, edge, ClientSize.Width, ClientSize.Height);
    }

    // Hide after .start-menu:exiting finishes
    public override void Dismiss() => Leave(false);

    protected override void OnFocusLost()
    {
        if (context == null) Leave(true);
    }

    void Leave(bool lostFocus)
    {
        if (!open || leaving || closing) return;
        // A shortcut can close Start mid-drag
        if (Sizing) ReleaseSizeCapture();
        leaving = true;
        leftByFocus = lostFocus;
        // The first frame may still be pending
        settling = false;
        HideChildren();
        // Return focus after the first fade frame so keystrokes reach the previous app during the animation
        CssMotion.AfterDraw(rootBox, delegate
        {
            if (!leaving || closing) return;
            GiveBackFocus();
            if (Fading != null) Fading();
        });
        exit = CssMotion.Exit(rootBox, delegate
        {
            if (closing) return;
            open = false;
            FlyoutManager.Forget(this);
            GiveBackFocus();
            PutAway(this, hwnd);
            leaving = false;
            exit = null;
            if (Gone != null) Gone();
            if (retired) Close();
            else Tidy();
        });
    }

    void GiveBackFocus()
    {
        if (GetForegroundWindow() == hwnd && Native.IsWindowVisible(before) && !IsIconic(before)) SetForegroundWindow(before);
    }

    void Tidy()
    {
        // Clearing search also restores the app list
        search.Text = "";
        list.Reset();
        if (behind) Refill();
    }

    //The panel removed this Start button
    public void Retire()
    {
        retired = true;
        if (open) Dismiss();
        else if (!closing) Close();
    }

    public bool Leaving
    {
        get { return open && leaving && !closing; }
    }

    // A click that took focus away should only dismiss Start
    public bool LeftByFocus
    {
        get { return leftByFocus; }
    }

    // Reverse an exit already in progress
    void Revive(RECT button, RECT panel, string edge)
    {
        if (!leaving || closing) return;
        leaving = false;
        leftByFocus = false;
        CssMotion.Cancel(exit);
        exit = null;
        rootBox.Classes.Set("css-exiting", false);
        PlaceAt(button, panel, edge);
        TakeFocus();
    }
}
