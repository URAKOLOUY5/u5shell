using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using u5shell;

class TestApp : Application
{
}

class Program
{
    static int failed;
    static int passed;

    static void Check(bool ok, string name)
    {
        if (ok) passed++;
        else { failed++; Console.WriteLine("FAIL " + name); }
    }

    static void Equal<T>(T expected, T actual, string name)
    {
        bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
        if (!ok) Console.WriteLine("  " + name + ": expected [" + expected + "] got [" + actual + "]");
        Check(ok, name);
    }

    static List<IStyle> Apply(CssTheme theme)
    {
        List<IStyle> added = new List<IStyle>();
        foreach (IStyle s in theme.Styles)
        {
            Application.Current.Styles.Add(s);
            added.Add(s);
        }
        return added;
    }

    static void Remove(List<IStyle> styles)
    {
        foreach (IStyle s in styles) Application.Current.Styles.Remove(s);
    }

    static ScreenInfo FakeScreen(string device, int index, bool primary, PixelRect bounds, PixelRect work)
    {
        ScreenInfo s = new ScreenInfo();
        s.DeviceName = device;
        s.Bounds = bounds;
        s.WorkingArea = work;
        s.Primary = primary;
        s.Scaling = 1;
        return s;
    }

    static void TestDefaultTheme()
    {
        string css = File.ReadAllText("app/theme.css");
        CssTheme theme = CssTheme.Read(css);
        Equal(0, theme.Warnings.Count, "default theme has no warnings");
        Check(theme.Styles.Count > 500, "default theme loads many styles");
        bool panel = false, entering = false, textBoxInput = false, calendar = false;
        foreach (IStyle s in theme.Styles)
        {
            Style st = s as Style;
            if (st == null) continue;
            string text = st.Selector == null ? "" : st.Selector.ToString();
            if (text == ".panel") panel = true;
            if (text.IndexOf("css-entering", StringComparison.Ordinal) >= 0) entering = true;
            if (text.IndexOf("start-search-input", StringComparison.Ordinal) >= 0) textBoxInput = true;
            if (text.IndexOf(".calendar", StringComparison.Ordinal) >= 0) calendar = true;
        }
        Check(panel, "default theme has panel rule");
        Check(entering, "default theme maps custom entering state");
        Check(textBoxInput, "default theme has TextBox input rule");
        Check(calendar, "default theme has calendar rules");
    }

    static void TestCssRulesAndStates()
    {
        string css = "\n.box { width: 100px; height: 40px; padding: 2px 4px; margin: 3px; opacity: 0.8; background: rgba(10, 20, 30, 0.5); border: 2px solid rgb(255, 0, 0); border-radius: 5px; color: rgb(1, 2, 3); font-size: 17px; }\n" +
            ".box.wide { width: 150px; }\n" +
            ".box { width: 120px; }\n" +
            ".box:hover { background: rgb(0, 255, 0); }\n" +
            ".box:active { opacity: 0.25; }\n" +
            ".box:focus { height: 55px; }\n" +
            ".box:entering { transform: scale(0.9); }\n" +
            ".parent .child { height: 25px; }\n" +
            ".pct { width: 25%; height: 50%; }\n" +
            ".grad { background: linear-gradient(to bottom, rgb(255, 0, 0), rgb(0, 0, 255)); border-radius: 4px; }\n" +
            ".anim { transition: opacity 120ms linear; }\n" +
            ".inp { background: transparent; border-width: 0; padding: 4px 6px; color: rgb(1, 2, 3); }\n" +
            ".holder { color: rgb(9, 8, 7); font-size: 13px; }\n" +
            ".none { border: 2px solid red; }\n.none.cleared { border: none; }\n";
        CssTheme theme = CssTheme.Read(css);
        Equal(0, theme.Warnings.Count, "test sheet has no warnings");
        List<IStyle> styles = Apply(theme);
        Window window = new Window();
        window.Width = 400;
        window.Height = 300;
        Grid root = new Grid();
        root.Background = Brushes.Transparent;
        ShellBox box = new ShellBox();
        box.Classes.Add("box");
        box.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        box.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        root.Children.Add(box);
        ShellBox child = new ShellBox();
        child.Classes.Add("child");
        ShellBox parent = new ShellBox();
        parent.Classes.Add("parent");
        parent.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        parent.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        parent.Margin = new Thickness(200, 0, 0, 0);
        parent.Child = child;
        root.Children.Add(parent);
        ShellBox pct = new ShellBox();
        pct.Classes.Add("pct");
        root.Children.Add(pct);
        ShellBox grad = new ShellBox();
        grad.Classes.Add("grad");
        root.Children.Add(grad);
        ShellBox anim = new ShellBox();
        anim.Classes.Add("anim");
        root.Children.Add(anim);
        TextBox input = new TextBox();
        input.Text = "";
        input.Classes.Add("inp");
        root.Children.Add(input);
        ShellBox holder = new ShellBox();
        holder.Classes.Add("holder");
        TextBox inner = new TextBox();
        inner.Text = "";
        holder.Child = inner;
        root.Children.Add(holder);
        ShellBox none = new ShellBox();
        none.Classes.Add("none");
        none.Classes.Add("cleared");
        root.Children.Add(none);
        window.Content = root;
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Equal(120.0, box.Width, "later equal-specificity rule wins");
        box.Classes.Add("wide");
        Dispatcher.UIThread.RunJobs();
        Equal(150.0, box.Width, "higher specificity class wins");
        Equal(40.0, box.Height, "height applies");
        Equal(new Thickness(4, 2, 4, 2), box.Padding, "padding applies");
        Equal(new Thickness(3, 3, 3, 3), box.Margin, "margin applies");
        Equal(0.8, box.Opacity, "opacity applies");
        Equal(new Thickness(2, 2, 2, 2), box.BorderThickness, "border width applies");
        Equal(new CornerRadius(5, 5, 5, 5), box.CornerRadius, "border radius applies");
        Check(box.Background is ISolidColorBrush && ((ISolidColorBrush)box.Background).Color == Color.FromArgb(128, 10, 20, 30), "background color applies");
        Check(box.BorderBrush is ISolidColorBrush && ((ISolidColorBrush)box.BorderBrush).Color == Colors.Red, "border color applies");
        Equal(17.0, TextElement.GetFontSize(box), "font size applies through inheritance");
        Check(TextElement.GetForeground(box) is ISolidColorBrush && ((ISolidColorBrush)TextElement.GetForeground(box)).Color == Color.FromRgb(1, 2, 3), "color applies");

        box.SetPseudo(":pointerover", true);
        Dispatcher.UIThread.RunJobs();
        Check(box.Background is ISolidColorBrush && ((ISolidColorBrush)box.Background).Color == Color.FromRgb(0, 255, 0), "hover maps to pointerover");
        box.SetPseudo(":pointerover", false);
        box.SetPseudo(":pressed", true);
        Dispatcher.UIThread.RunJobs();
        Check(Math.Abs(box.Opacity - 0.25) < 0.001, "active maps to pressed");
        box.SetPseudo(":pressed", false);
        box.Focusable = true;
        box.Focus();
        Dispatcher.UIThread.RunJobs();
        if (box.Height != 55) box.SetPseudo(":focus", true);
        Dispatcher.UIThread.RunJobs();
        Equal(55.0, box.Height, "focus state applies");
        box.SetPseudo(":focus", false);
        CssState.Set(box, "entering", true);
        Dispatcher.UIThread.RunJobs();
        Check(box.RenderTransform != null && !box.RenderTransform.Value.IsIdentity, "custom pseudo state applies transform");
        CssState.Set(box, "entering", false);
        Dispatcher.UIThread.RunJobs();

        Equal(25.0, child.Height, "descendant selector applies");
        Equal(25.0, pct.GetValue(CssProperties.WidthPercentProperty), "width percent attached");
        Equal(50.0, pct.GetValue(CssProperties.HeightPercentProperty), "height percent attached");
        Equal(double.NaN, pct.Width, "percent width does not set pixel width");
        LinearGradientBrush gradient = grad.Background as LinearGradientBrush;
        Check(gradient != null && gradient.GradientStops.Count == 2 && gradient.GradientStops[0].Color == Colors.Red && gradient.GradientStops[1].Color == Colors.Blue, "linear gradient applies");
        Equal(new CornerRadius(4, 4, 4, 4), grad.CornerRadius, "gradient rule radius applies");
        Check(anim.Transitions != null && anim.Transitions.Count == 1, "transition creates one transition");
        if (anim.Transitions != null && anim.Transitions.Count == 1)
        {
            Avalonia.Animation.TransitionBase t = anim.Transitions[0] as Avalonia.Animation.TransitionBase;
            Check(t != null && t.Property == Visual.OpacityProperty && Math.Abs(t.Duration.TotalMilliseconds - 120) < 0.1, "transition has type, property and duration");
        }
        Check(input.Background is ISolidColorBrush && ((ISolidColorBrush)input.Background).Color.A == 0, "textbox background transparent");
        Equal(new Thickness(0, 0, 0, 0), input.BorderThickness, "textbox border width zero");
        Equal(new Thickness(6, 4, 6, 4), input.Padding, "textbox padding applies");
        Check(input.Foreground is ISolidColorBrush && ((ISolidColorBrush)input.Foreground).Color == Color.FromRgb(1, 2, 3), "textbox foreground applies");
        Check(input.CaretBrush is ISolidColorBrush && ((ISolidColorBrush)input.CaretBrush).Color == Color.FromRgb(1, 2, 3), "textbox caret brush follows color");
        Check(inner.Foreground is ISolidColorBrush && ((ISolidColorBrush)inner.Foreground).Color == Color.FromRgb(9, 8, 7), "ancestor color inherits into textbox");
        Equal(13.0, inner.FontSize, "ancestor font size inherits into textbox");
        Equal(new Thickness(0, 0, 0, 0), none.BorderThickness, "border none clears border width");

        box.Classes.Remove("wide");
        box.SetPseudo(":pointerover", false);
        box.SetPseudo(":pressed", false);
        window.Close();
        Remove(styles);
    }

    static void TestWindowTheme()
    {
        var css = File.ReadAllText("app/theme.css");
        var theme = CssTheme.Read(css + "\n" + css);
        Equal(CssTheme.Read(css).Styles.Count, theme.Styles.Count, "a copied user theme does not double the style count");
        var list = new StartList("start-main");
        list.Fill([new StartRow { Text = "Example" }]);
        var menu = new Window { Content = list.Root };
        WindowTheme.Attach(menu, "start");
        WindowTheme.Install(theme);
        menu.Show();
        var row = list.Rows[0].Root;
        var group = menu.Styles.OfType<Styles>().Single();
        Check(group.Count > 0 && group.Count < theme.Styles.Count / 4, "Start rows only subscribe to a fraction of the theme");
        Check(!group.OfType<Style>().Any(s => s.Selector.ToString().Contains("network-row")), "Start excludes network rules");

        WindowTheme.Install(CssTheme.Read("""
            .start-item, .network-row { height: 23px; }
            .start-item { height: 62px; }
            .start-item, .network-row { height: 23px; }
            .start-main .start-item.selected { height: 35px; }
            .custom { width: 93px; }
            """));
        menu.UpdateLayout();
        Equal(23d, row.Height, "reloading preserves the position of the final duplicate");
        row.Classes.Add("custom");
        Equal(93d, row.Width, "unknown classes remain available");
        list.Step(1);
        Equal(35d, row.Height, "descendant state activates after reload");
        var network = new Window();
        WindowTheme.Attach(network, "network");
        var other = new ShellBox();
        other.Classes.Add("network-row");
        network.Content = other;
        network.Show();
        Equal(23d, other.Height, "a new window receives its own branch of a selector list");
        menu.Close();
        network.Close();
        WindowTheme.Install(null);
    }

    static void TestNativePointerStates()
    {
        CssTheme theme = CssTheme.Read("\n.ptr { background: rgb(255, 0, 0); opacity: 1; }\n.ptr:hover { background: rgb(0, 255, 0); }\n.ptr:active { opacity: 0.5; }\n");
        List<IStyle> styles = Apply(theme);
        Window window = new Window();
        window.WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        window.Width = 200;
        window.Height = 100;
        ShellBox box = new ShellBox();
        box.Classes.Add("ptr");
        box.Width = 100;
        box.Height = 40;
        box.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        box.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        box.Focusable = true;
        window.Content = box;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.MouseMove(new Point(10, 10), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(box.Background is ISolidColorBrush && ((ISolidColorBrush)box.Background).Color == Color.FromRgb(0, 255, 0), "pointerover state via native pointer");
        window.MouseDown(new Point(10, 10), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(Math.Abs(box.Opacity - 0.5) < 0.001, "pressed state via native pointer");
        window.MouseUp(new Point(10, 10), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(Math.Abs(box.Opacity - 1) < 0.001, "released state clears pressed");
        window.MouseMove(new Point(180, 80), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(box.Background is ISolidColorBrush && ((ISolidColorBrush)box.Background).Color == Colors.Red, "leaving clears pointerover");
        window.Close();
        Remove(styles);
    }

    static void TestCssTransitions()
    {
        var styles = Apply(CssTheme.Read("""
            .box { margin: 4px; padding: 0; border: 1px solid; border-radius: 18px;
                   transition: border-radius 150ms ease-out, margin 150ms ease-out, padding 150ms ease-out; }
            .box.expanded { margin: 0 0 4px; padding: 4px 4px 0; border-radius: 0 0 18px 18px; }
            .other { transition: all 100ms linear, padding 200ms linear, opacity 0ms; }
            """));
        var content = new Border();
        var box = new ShellBox { Child = content, Classes = { "box" } };
        var other = new TextBox { Classes = { "other" } };
        var host = new Window { Width = 800, Height = 44, Content = new Grid { Children = { box, other } } };
        host.Show();
        host.UpdateLayout();
        Equal(3, box.Transitions.Count, "one animation per CSS property");
        var targets = other.Transitions.Cast<Avalonia.Animation.TransitionBase>().ToList();
        Equal(targets.Count, targets.Select(t => t.Property).Distinct().Count(), "transition all has unique targets");
        Check(targets.Any(t => t.Property == TextBox.PaddingProperty && t.Duration.TotalMilliseconds == 200),
            "explicit padding transition overrides all on a templated control");
        Check(!targets.Any(t => t.Property == Visual.OpacityProperty), "zero duration disables the transition from all");
        Rect Position() => new Rect(content.TranslatePoint(default, host).Value, content.Bounds.Size);
        var expected = Position();
        foreach (var expanded in new[] { true, false })
        {
            var steady = true;
            void CheckPosition(object sender, EventArgs e) => steady &= Position() == expected;
            host.LayoutUpdated += CheckPosition;
            box.Classes.Set("expanded", expanded);
            var frame = new DispatcherFrame();
            DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(350));
            Dispatcher.UIThread.PushFrame(frame);
            host.LayoutUpdated -= CheckPosition;
            Check(steady, "opposite margin and padding transitions keep the child in place");
            Equal(expanded ? 0d : 4d, box.Bounds.Y, "animated margin reaches its target");
            Equal(expected, Position(), "child bounds after transition");
        }
        host.Close();
        Remove(styles);
    }

    static void TestPanelThemeReload()
    {
        var styles = Apply(CssTheme.Read(".panel { height: 40px; margin: 0; }"));
        var screen = FakeScreen("panel", 0, true, new PixelRect(0, 0, 800, 600), new PixelRect(0, 0, 800, 560));
        var settings = new PanelSettings { Edge = "bottom" };
        var config = ShellConfig.Read("");
        var window = new PanelWindow(screen, 0, settings, config);
        // Test the panel without registering a system app bar
        var content = window.Content;
        window.Content = null;
        var bar = new Window { Width = 800, Height = 40, Content = content };
        bar.Show();
        bar.UpdateLayout();
        var surface = bar.GetVisualDescendants().OfType<ShellBox>().Single(b => b.Classes.Contains("panel"));
        surface.Classes.Add("maximized");
        Remove(styles);
        styles = Apply(CssTheme.Read("""
            .panel { height: 36px; margin: 4px; border: 1px solid; border-radius: 18px; }
            .panel.edge-bottom { margin-top: 0; }
            .panel.edge-bottom.maximized { margin: 0 0 4px; padding: 0 4px; border-radius: 0 0 18px 18px; }
            """));
        window.Apply(settings, config);
        Equal(new Thickness(5, 1, 5, 5), window.HitInset, "theme reload measures the new panel before layout");
        bar.UpdateLayout();
        Equal(new Rect(0, 0, 800, 36), surface.Bounds, "expanded panel meets the window");
        surface.Classes.Remove("maximized");
        bar.UpdateLayout();
        Equal(new Rect(4, 0, 792, 36), surface.Bounds, "floating panel keeps the same vertical bounds");
        bar.Close();
        window.Close();
        Remove(styles);
    }

    static void TestCssReload()
    {
        CssTheme first = CssTheme.Read("\n.reload { width: 10px; opacity: 0.5; }");
        List<IStyle> active = Apply(first);
        Window window = new Window();
        window.Width = 200;
        window.Height = 100;
        ShellBox box = new ShellBox();
        box.Classes.Add("reload");
        window.Content = box;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Equal(10.0, box.Width, "first theme applies");
        CssTheme second = CssTheme.Read("\n.reload { width: 20px; opacity: 0.25; }");
        List<IStyle> next = new List<IStyle>();
        foreach (IStyle s in second.Styles) next.Add(s);
        Remove(active);
        foreach (IStyle s in next) Application.Current.Styles.Add(s);
        Dispatcher.UIThread.RunJobs();
        Equal(20.0, box.Width, "reloaded theme updates existing control");
        Equal(0.25, box.Opacity, "reloaded opacity updates");
        window.Close();
        Remove(next);
    }

    static void TestInvalidCss()
    {
        bool threw = false;
        try { CssTheme.Read("not css {{{"); } catch (CssThemeException) { threw = true; }
        Check(threw, "invalid syntax is rejected");
        threw = false;
        try { CssTheme.Read(".bad { width: ; }"); } catch (CssThemeException) { threw = true; }
        Check(threw, "invalid declaration is rejected");
        threw = false;
        try { CssTheme.Read(":root { --x: 10px; } .ok { color: rgb(1, 2, 3); }"); } catch (Exception) { threw = true; }
        Check(!threw, "root variables and valid rules load");
    }

    static void TestConfig()
    {
        ShellConfig defaults = ShellConfig.Read(File.ReadAllText("app/config.ini"));
        ScreenInfo primary = FakeScreen("\\\\.\\DISPLAY1", 0, true, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040));
        ScreenInfo second = FakeScreen("\\\\.\\DISPLAY2", 1, false, new PixelRect(-1920, 0, 1920, 1080), new PixelRect(-1920, 0, 1920, 1040));
        PanelSettings p = defaults.Panel(0, primary);
        Check(p.Enabled && p.Edge == "bottom", "default panel settings");
        Check(string.Join(",", p.Widgets.ToArray()) == "start,tasks,spacer,tray,clock,showdesktop", "default widget order");
        TasksSettings t = defaults.Tasks(0, primary);
        Equal(200, t.PreviewDelay, "default preview delay");
        Equal(70, t.PreviewSwitchDelay, "default preview switch delay");
        Equal(500, t.DragDelay, "default drag delay");
        ClockSettings c = defaults.Clock(0, primary);
        Equal(true, c.Bell, "default clock bell");

        string ini = "[panel]\nedge = left\nwidgets = start tasks\n[panel@primary]\nedge = right\n[panel@display2]\nwidgets = clock\n[panel@2]\nwidgets = tray\n[tasks]\npreview_delay = 700\npreview_switch_delay = 250\ndrag_delay = 900\n[command]\nbinding_one = run a\nbinding_two = run b\ncommand_three = c\n";
        ShellConfig custom = ShellConfig.Read(ini);
        PanelSettings pp = custom.Panel(0, primary);
        Equal("right", pp.Edge, "primary screen override");
        Equal("start,tasks", string.Join(",", pp.Widgets.ToArray()), "primary screen override resets widget list");
        PanelSettings ps = custom.Panel(1, second);
        Equal("left", ps.Edge, "base panel applies to second screen");
        Equal("tray", string.Join(",", ps.Widgets.ToArray()), "number and device overrides merge in order");
        TasksSettings ct = custom.Tasks(0, primary);
        Equal(700, ct.PreviewDelay, "custom preview delay");
        Equal(250, ct.PreviewSwitchDelay, "custom preview switch delay");
        Equal(900, ct.DragDelay, "custom drag delay");
        List<string> binds = custom.Binds();
        Equal(3, binds.Count, "repeated command binds are kept");
        Equal("binding_one=run a", binds[0], "first bind order");
        Equal("binding_two=run b", binds[1], "second bind order");
        Equal("command_three=c", binds[2], "repeated command key kept");

        string quoted = "[desktop]\nwallpaper = \"C:/wall paper.jpg\" ; comment\n[panel]\nedge = left ; trailing comment\n";
        ShellConfig q = ShellConfig.Read(quoted);
        Equal("C:/wall paper.jpg", q.Desktop(0, primary).Wallpaper, "quoted value with semicolon comment");
        Equal("left", q.Panel(0, primary).Edge, "trailing comment removed");
    }

    static void TestSharedComponents()
    {
        ScreenInfo s = FakeScreen("\\\\.\\DISPLAY2", 1, false, new PixelRect(-1920, 0, 1920, 1080), new PixelRect(-1920, 0, 1920, 1040));
        Equal(-1920, s.Left, "screen left");
        Equal(1920, s.Width, "screen width");
        Equal(1040, s.WorkHeight, "screen work height");
        Equal("\\\\.\\DISPLAY2", s.DeviceName, "screen device name");
        bool threw = false;
        try { CssMotion.Exit(new ShellBox(), null); } catch (Exception) { threw = true; }
        Check(!threw, "exit motion without transition is safe");
        ShellBox mode = new ShellBox();
        CssMotion.Place(mode);
        Check(mode.Classes.Contains("css-entering"), "motion place adds entering class");
        CssMotion.Rest(mode);
        Check(!mode.Classes.Contains("css-entering") && !mode.Classes.Contains("css-exiting"), "motion rest clears classes");
        CssState.Set(mode, "exiting", true);
        Check(mode.Classes.Contains("css-exiting"), "state helper sets internal class");
        RECT tray = new RECT { left = 1760, top = 1044, right = 1784, bottom = 1072 };
        RECT bar = new RECT { left = 0, top = 1036, right = 1920, bottom = 1080 };
        RECT placed = PopupMenu.Against(tray, bar, "bottom");
        Equal(1036, placed.top, "flyout anchor uses the panel edge");
        Equal(tray.left, placed.left, "flyout anchor keeps the button across the panel");
        RECT loose = PopupMenu.Against(tray, default, "bottom");
        Equal(tray.top, loose.top, "missing panel keeps the button edge");
    }

    static void TestPapirus()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "icons");
        var start = Path.Combine(root, "papirus", "24x24", "start-here.svg");
        foreach (var name in new[] { "papirus", "u5shell" })
            Equal(start, new IconLookup(name, [root]).Find("start-here", 24, 1), name + " finds the bundled Start icon");

        var bundled = new IconLookup("papirus", [root]);
        var downloads = StartWindow.FolderIcon("Downloads");
        Equal("folder-download", downloads, "Downloads uses the Papirus folder name");
        Equal("folder-windows-tools", StartWindow.FolderIcon("Windows Tools"), "folder icons use dashed names");
        Equal(Path.Combine(root, "papirus", "24x24", "folder-download.svg"), bundled.Find(downloads, 16, 1), "bundled folder variant");

        var user = Directory.CreateTempSubdirectory("u5shell-icons-");
        try
        {
            var theme = user.CreateSubdirectory("papirus");
            var icons = theme.CreateSubdirectory("actions");
            File.WriteAllText(Path.Combine(theme.FullName, "index.theme"), "[Icon Theme]\nDirectories=actions\n[actions]\nSize=16");
            var arrow = Path.Combine(icons.FullName, "arrow-down.svg");
            File.WriteAllText(arrow, "<svg/>");
            var lookup = new IconLookup("papirus", [user.FullName, root]);
            Equal(arrow, lookup.Find("arrow-down", 16, 1), "user Papirus takes priority");
            var fallback = lookup.Find("start-here", 24, 1);
            Equal(Path.Combine(IconLookup.BundledRoot, "papirus", "24x24", "start-here.svg"), fallback, "missing icons fall back to bundled Papirus");

            var custom = theme.CreateSubdirectory("24x24");
            var folder = Path.Combine(custom.FullName, "folder-download.svg");
            File.WriteAllText(folder, "<svg/>");
            File.Copy(Path.Combine(root, "papirus", "index.theme"), Path.Combine(theme.FullName, "index.theme"), true);
            lookup = new IconLookup("papirus", [user.FullName, root]);
            Equal(folder, lookup.Find(downloads, 16, 1), "same path in user theme overrides bundled folder");
            Equal(start, lookup.Find("start-here", 24, 1), "other icons still use bundled files");
        }
        finally
        {
            user.Delete(true);
        }
    }

    static void TestIconLayout()
    {
        List<IStyle> styles = Apply(CssTheme.Read(".icon-holder { font-size: 18px; } .icon-holder.large { font-size: 24px; }"));
        Window window = new Window { Width = 100, Height = 100 };
        ShellBox holder = new ShellBox();
        holder.Classes.Add("icon-holder");
        IconView icon = IconView.Glyph("x");
        holder.Child = icon;
        window.Content = holder;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        icon.Measure(new Size(100, 100));
        Equal(18.0, icon.DesiredSize.Width, "icon uses CSS font size");
        holder.Classes.Add("large");
        Dispatcher.UIThread.RunJobs();
        icon.Measure(new Size(100, 100));
        Equal(24.0, icon.DesiredSize.Width, "icon remeasures on inherited CSS size change");
        window.Close();
        Remove(styles);
    }

    static void TestStartupApps()
    {
        var session = new HashSet<string>();
        var apps = new StartupApps();
        apps.Add(@"""C:\My Tools\A.exe"" --open ""file name""", new byte[] { 2 }, false);
        apps.Add(@"C:\Program Files\B.exe -silent", new byte[] { 6 }, false);
        apps.Add(@"C:\Startup\C.lnk", null, true);
        Check(apps.Select(session.Add) == null && session.Count == 0, "leave normal startup to Windows");

        apps.Add("off.exe", new byte[] { 3, 0, 0, 0 }, false);
        apps.Add("also-off.exe", new byte[] { 7 }, false);
        apps.Add(@"C:\Startup\off.lnk", new byte[] { 3 }, true);
        var selected = apps.Select(session.Add);
        Check(selected.Select(p => p.FileName).SequenceEqual(new[] {
            @"C:\My Tools\A.exe", @"C:\Program Files\B.exe", @"C:\Startup\C.lnk"
        }), "skip disabled commands and shortcuts while preserving enabled and unlisted entries");
        Equal(@"--open ""file name""", selected[0].Arguments, "startup keeps quoted arguments");
        Equal("-silent", selected[1].Arguments, "startup splits unquoted executable paths with spaces");
        Check(selected[2].UseShellExecute, "startup shortcut uses the shell");
        Equal(0, apps.Select(session.Add).Count, "restarting the shell does not replay startup");
        var partial = apps.Select(name => name == "StartupHasBeenRun");
        Check(partial.Count == 1 && partial[0].FileName.EndsWith("C.lnk"), "already handled Run entries stay skipped");
    }

    static void TestShellEvents()
    {
        Check(TaskmanTest.Run(), "task manager recovers only from the managed Store host");
        TestDesktopReveal();
        ScreenInfo before = new ScreenInfo { DeviceName = "A", Bounds = new PixelRect(0, 0, 1920, 1080), Scaling = 1 };
        ScreenInfo after = new ScreenInfo { DeviceName = "A", Bounds = before.Bounds, Scaling = 1 };
        after.WorkingArea = new PixelRect(0, 0, 1920, 1040);
        Check(before.SameDisplay(after), "panel space does not trigger a screen reload");
        after.Scaling = 1.5;
        Check(!before.SameDisplay(after), "DPI change reloads screens");
        after.Scaling = 1;
        after.Bounds = new PixelRect(-1920, 0, 1920, 1080);
        Check(!before.SameDisplay(after), "monitor move reloads screens");

        TaskHost host = new TaskHost();
        int calls = 0;
        host.Changed += () => calls++;
        host.Raise();
        host.Raise();
        Equal(0, calls, "native events defer task updates");
        Dispatcher.UIThread.RunJobs();
        Equal(1, calls, "pending task updates are combined");
    }

    static void TestDesktopReveal()
    {
        var source = new Border { Background = Brushes.Black, Child = new Border { Background = Brushes.Teal } };
        var left = new PixelRect(-1280, 0, 1280, 720);
        var right = new PixelRect(0, 0, 1920, 1080);
        var first = ShowDesktop.Add(FakeScreen("left", 0, false, left, left), source, null);
        var second = ShowDesktop.Add(FakeScreen("right", 1, true, right, right), source, null);
        try
        {
            ShowDesktop.Peek(true);
            Check(first.IsVisible && second.IsVisible && !ShowDesktop.Shown, "peek covers both monitors without latching");
            Check(first.Position.X == left.X && second.Position.X == right.X, "desktop views retain monitor coordinates");
            Check(((Border)((Border)first.Content).Child).Background == ((Border)source.Child).Background, "desktop reuses the wallpaper brush");
            ShowDesktop.Toggle();
            ShowDesktop.Peek(false);
            Check(ShowDesktop.Shown, "leaving the button after a click keeps desktop shown");
            ShowDesktop.Toggle();
            ShowDesktop.Toggle();
            Check(ShowDesktop.Shown && first.IsVisible && second.IsVisible, "another toggle reverses the pending fade out");
            ShowDesktop.Toggle();
            Check(!ShowDesktop.Shown && !((Border)second.Content).IsHitTestVisible, "dismissed desktop releases pointer input immediately");
        }
        finally { ShowDesktop.Reset(); }
        Check(!first.IsVisible && !second.IsVisible && !ShowDesktop.Shown, "display reload closes both surfaces");
    }

    static void TestNotificationWrites()
    {
        var folder = Directory.CreateTempSubdirectory("u5shell-test-");
        try
        {
            using var wake = new System.Threading.AutoResetEvent(false);
            using var watcher = WpnDatabase.Watch(() => wake.Set(), folder.FullName);
            File.WriteAllText(Path.Combine(folder.FullName, "wpndatabase.db-shm"), "reader");
            Check(!wake.WaitOne(150), "notification watcher ignores SQLite reader activity");
            File.WriteAllText(Path.Combine(folder.FullName, "wpndatabase.db-wal"), "writer");
            Check(wake.WaitOne(2000), "notification watcher wakes on a WAL write");
        }
        finally
        {
            File.Delete(Path.Combine(folder.FullName, "wpndatabase.db-shm"));
            File.Delete(Path.Combine(folder.FullName, "wpndatabase.db-wal"));
            folder.Delete();
        }
    }

    static void TestTaskAnimationButton()
    {
        var host = new TaskHost();
        var task = new TaskWindow { Info = new WindowInfo { Handle = 1, Screen = "right" } };
        host.Windows.Add(task);
        var left = new RECT { left = -1600, top = 1000, right = -1550, bottom = 1040 };
        var right = new RECT { left = 300, top = 1000, right = 350, bottom = 1040 };
        var now = Environment.TickCount64;
        task.SetAnimationButton(left);
        Check(host.ButtonRect(1, now, out var rect) && rect.Equals(left), "clicked monitor overrides window monitor");
        task.Info = new WindowInfo { Handle = 1, Minimized = true };
        Check(host.ButtonRect(1, now + 250, out rect) && rect.Equals(left), "animation target survives window refresh");
        task.SetAnimationButton(right);
        Check(host.ButtonRect(1, Environment.TickCount64, out rect) && rect.Equals(right), "next click replaces animation target");
        Check(!task.TryAnimationButton(Environment.TickCount64 + 2000, out _), "animation target expires");
    }

    static void TestTaskStyles()
    {
        var host = TaskHost.Instance;
        host.Windows.Add(new TaskWindow { Info = new WindowInfo { Handle = 1, Title = "Test", AppId = "test" } });
        var settings = new TasksSettings { Apps = "opened", Mute = "off", Previews = "off" };
        var widget = new TasksWidget(settings, new ScreenInfo(), "bottom");
        var window = new Window { Content = widget.BuildView() };
        WindowTheme.Attach(window, "panel");
        WindowTheme.Install(CssTheme.Read("""
            .task { height: 36px; }
            .task-icon { width: 18px; }
            .task.active .task-icon { width: 24px; }
            """));
        window.Show();
        var task = window.GetVisualDescendants().OfType<ShellBox>().Single(b => b.Classes.Contains("task"));
        var icon = task.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("task-icon"));
        Equal(36d, task.Height, "task part receives its base style");
        Equal(18d, icon.Width, "task icon receives its base style");
        task.Classes.Add("active");
        Equal(24d, icon.Width, "task part tracks its ancestor's active state");
        window.Close();
        widget.Dispose();
        host.Windows.Clear();
        WindowTheme.Install(null);
    }

    static void TestTaskDrag(bool vertical, bool grouped = false)
    {
        var host = TaskHost.Instance;
        var settings = new TasksSettings { Apps = "opened", Mute = "off", Previews = "off" };
        if (grouped) settings.Group = "together";
        var screen = new ScreenInfo { DeviceName = vertical ? "left" : "bottom" };
        for (var i = 0; i < 4; i++)
        {
            var app = grouped && (i == 1 || i == 2) ? "pair" : "app" + i;
            host.Windows.Add(new TaskWindow { Info = new WindowInfo { Handle = i + 1, Title = "Task " + i, AppId = app } });
        }
        var widget = new TasksWidget(settings, screen, vertical ? "left" : "bottom");
        var view = (ShellBox)widget.BuildView();
        var row = (WidgetRow)view.Child;
        var tasks = row.Children.ToArray();
        var detached = 0;
        foreach (var task in tasks)
        {
            var size = task == tasks[1] ? 80 : 40;
            task.Width = vertical ? 40 : size;
            task.Height = vertical ? size : 40;
            task.DetachedFromVisualTree += delegate { detached++; };
        }
        var window = new Window { Width = vertical ? 40 : 200, Height = vertical ? 200 : 40, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Point At(double pos) => vertical ? new Point(15, pos) : new Point(pos, 15);
        double Position(Control task)
        {
            var p = task.TranslatePoint(default, row).Value;
            return vertical ? p.Y : p.X;
        }
        void Frame()
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        IPointer pointer = null;
        tasks[0].PointerPressed += (_, e) => pointer = e.Pointer;
        window.MouseDown(At(10), MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(At(35), RawInputModifiers.LeftMouseButton);
        Frame();
        Equal(25d, Position(tasks[0]), "drag keeps the grab offset");
        Equal(tasks[0], row.Children[0], "wide neighbor waits for midpoint");
        if (grouped)
        {
            window.MouseMove(At(60), RawInputModifiers.LeftMouseButton);
            Frame();
            Equal(tasks[0], row.Children[0], "pair waits for its combined midpoint");
        }
        var changes = 0;
        row.Children.CollectionChanged += delegate { changes++; };
        // MouseMove advances the headless renderer. Keep the whole burst in one frame.
        var properties = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
        for (var i = 0; i < 40; i++)
            tasks[0].RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, tasks[0], pointer, window,
                At(i % 2 == 0 ? 10 : 170), 0, properties, KeyModifiers.None));
        Equal(0, changes, "moves wait for the next frame");
        Frame();
        Equal(1, changes, "burst of pointer events produces one reorder");
        Equal(tasks[0], row.Children[3], "fast drag crosses multiple tasks");
        Equal(160d, Position(tasks[0]), "dragged task stays under pointer after swap");
        Check(Position(tasks[1]) > 0, "neighbor slides from its previous position");
        window.MouseMove(At(10), RawInputModifiers.LeftMouseButton);
        Frame();
        Equal(tasks[0], row.Children[0], "reverse drag during slide");
        window.MouseMove(At(170), RawInputModifiers.LeftMouseButton);
        window.MouseUp(At(grouped ? 60 : 100), MouseButton.Left, RawInputModifiers.None);
        Frame();
        Equal(tasks[0], row.Children[grouped ? 0 : 1], "release uses final pointer position and whole group midpoint");
        Equal(0, detached, "drag keeps task visuals attached");
        var settling = false;
        var shift = (TranslateTransform)tasks[0].RenderTransform;
        shift.PropertyChanged += delegate
        {
            var offset = vertical ? shift.Y : shift.X;
            if (offset > 0 && offset < (grouped ? 50 : 10)) settling = true;
        };
        var frame = new DispatcherFrame();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(300));
        Dispatcher.UIThread.PushFrame(frame);
        Check(settling, "drop animates through intermediate positions");
        Equal(grouped ? 0d : 80d, Position(tasks[0]), "released task settles in its slot");
        Equal(grouped ? 40d : 0d, Position(tasks[1]), "neighbor settles after reversal");
        if (grouped)
        {
            window.MouseDown(At(50), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(At(0), RawInputModifiers.LeftMouseButton);
            Frame();
            Check(row.Children[0] == tasks[1] && row.Children[1] == tasks[2], "dragged windows stay together");
            window.MouseMove(At(170), RawInputModifiers.LeftMouseButton);
            Frame();
            Check(row.Children[2] == tasks[1] && row.Children[3] == tasks[2], "pair moves to the end together");
            window.MouseUp(At(170), MouseButton.Left, RawInputModifiers.None);
            Check(row.Children[2] == tasks[1] && row.Children[3] == tasks[2], "release keeps the same group order");
            Check(row.GetVisualChildren().SequenceEqual(row.Children), "group order matches the visual tree");
        }
        window.Close();
        widget.Dispose();
        host.Windows.Clear();
    }

    sealed class TestTrayMenu : TrayFlyoutWindow
    {
        public TestTrayMenu(ScreenInfo screen, ShellBox button) : base(screen, button)
        {
            BuildBody("test", new Border { Width = 80, Height = 40 }, new Border());
        }

        protected override void LoadRows() { }
    }

    sealed class TestTrayIndicator : TrayIndicator
    {
        public TrayFlyoutWindow Menu;

        public TestTrayIndicator(ScreenInfo screen) : base("test", screen, "bottom", 0)
        {
            box.Width = box.Height = 32;
        }

        protected override TrayFlyoutWindow CreateMenu() => Menu = new TestTrayMenu(screen, button);
        protected override List<MenuEntry> ContextEntries() => [];
    }

    static void TestPanelFlyouts()
    {
        var bounds = new PixelRect(0, 0, 1920, 1080);
        var screen = new ScreenInfo { Bounds = bounds, WorkingArea = bounds };
        var panel = new RECT { left = 0, top = 1040, right = 1920, bottom = 1080 };
        var anchor = new RECT { left = 1800, top = 1040, right = 1840, bottom = 1080 };
        var other = new ShellBox();
        var indicator = new TestTrayIndicator(screen);
        var host = new Window { Width = 32, Height = 32, Content = indicator.Element };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        void ClickTray()
        {
            var point = new Point(16, 16);
            host.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            host.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }
        ClickTray();
        var first = indicator.Menu;
        var icon = host.GetVisualDescendants().OfType<ShellBox>().Single();
        Check(first.IsOpen && icon.Classes.Contains("open"), "tray opening marks its button");
        Check(!FlyoutManager.CloseOnPress(other) && first.IsOpen, "press of another owner leaves the flyout");
        ClickTray();
        Check(indicator.Menu == first && !first.IsVisible, "second tray click closes without reopening on release");
        Check(!icon.Classes.Contains("open"), "owner press resets its button");
        Check(!FlyoutManager.CloseOnPress(indicator), "press after hide does not consume");
        ClickTray();
        Check(indicator.Menu != first && indicator.Menu.IsOpen, "tray builds a new window for the next click");
        indicator.Dispose();
        Check(!indicator.Menu.IsVisible, "disposing the tray indicator closes its own flyout");
        host.Close();

        var start = new StartWindow(new StartSettings(), screen);
        FlyoutManager.Show(start, start, anchor, panel, "bottom");
        var search = start.GetVisualDescendants().OfType<TextBox>().Single();
        search.Text = "query";
        void Escape() => start.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Escape();
        Check(start.IsOpen && search.Text == "", "first Escape clears Start search");
        Escape();
        Check(!start.IsVisible, "second Escape hides Start");
        FlyoutManager.Show(start, start, anchor, panel, "bottom");
        Check(start.IsOpen, "Start reuses its hidden window");

        var second = new TestTrayMenu(screen, other);
        FlyoutManager.Toggle(other, () => second, anchor, panel, "bottom");
        Check(!start.IsOpen && second.IsOpen, "switching to a tray flyout dismisses Start");
        start.Close();
        FlyoutManager.CloseOf(indicator);
        Check(second.IsOpen, "removing an unrelated owner leaves the active flyout open");
        FlyoutManager.Toggle(other, () => throw new Exception("unexpected menu creation"), anchor, panel, "bottom");
        Check(!second.IsVisible && !other.Classes.Contains("open"), "same owner toggles off without creating another window");
    }

    static void TestAudioMenu()
    {
        var simple = new Avalonia.Themes.Simple.SimpleTheme();
        Application.Current.Styles.Add(simple);
        WindowTheme.Install(CssTheme.Read(File.ReadAllText("app/theme.css")));
        var screen = new ScreenInfo
        {
            Bounds = new PixelRect(-900, 0, 900, 1440),
            WorkingArea = new PixelRect(-900, 0, 900, 1380),
            Scaling = 1.5
        };
        var menu = new AudioMenu(screen, new ShellBox());
        var devices = Enumerable.Range(1, 12).Select(i => new AudioHost.Device
        {
            Name = "Playback device with a very long display name " + i,
            Flow = AudioHost.Output
        }).ToList();
        var inputs = devices.Select(d => new AudioHost.Device { Name = d.Name, Flow = AudioHost.Input }).ToList();
        var apps = devices.Select(d => new AudioHost.Stream { Name = d.Name }).ToList();
        menu.Fill(devices, inputs, apps, apps);
        menu.Show();
        Dispatcher.UIThread.RunJobs();
        menu.UpdateLayout();
        var lists = menu.GetVisualDescendants().OfType<ScrollViewer>().ToList();
        Equal(920d, menu.MaxHeight, "audio height limit uses the scaled work area");
        Check(menu.Bounds.Height > 480 && menu.Bounds.Height <= 920, "audio flyout can grow past half the screen within the work area");
        Check(menu.Bounds.Width > 300, "audio flyout keeps the theme width on narrow screens");
        Equal(4, lists.Count, "each audio section has its own list");
        Check(lists.All(v => v.Viewport.Height > 0 && v.ScrollBarMaximum.Y > 0), "all four long audio lists can scroll");
        static bool WholeRows(ScrollViewer view)
        {
            var items = (Panel)view.Content;
            var row = items.Children[0].Bounds.Height;
            bool Aligned(double value) => Math.Abs(value - Math.Round(value / row) * row) < 0.01;
            return row > 0 && view.Viewport.Height >= row && Aligned(view.Viewport.Height) && Aligned(view.Offset.Y);
        }
        Check(lists.All(WholeRows), "each audio viewport contains only whole rows");
        var height = lists[0].Viewport.Height;
        var name = lists[0].GetVisualDescendants().OfType<ShellBox>().First(c => c.Classes.Contains("audio-name"));
        var point = name.TranslatePoint(new Point(12, 8), menu).Value;
        menu.MouseMove(point, RawInputModifiers.None);
        menu.MouseWheel(point, new Vector(0, -1), RawInputModifiers.None);
        menu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Check(lists[0].Offset.Y > 0 && lists.Skip(1).All(v => v.Offset.Y == 0), "scrolling playback leaves the other lists in place");
        Check(WholeRows(lists[0]), "wheel scrolling lands on a row boundary");
        var step = lists[0].Offset.Y;
        lists[0].Offset = new Vector(0, step * 2.7);
        menu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Check(WholeRows(lists[0]) && lists[0].Offset.Y == step * 3, "partial scrollbar offsets snap to the nearest row");
        menu.Fill(devices, [], apps, []);
        menu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Check(lists[0].Viewport.Height > height && lists[1].ScrollBarMaximum.Y == 0, "empty and hidden sections leave space for long lists");
        Check(lists[0].Offset.Y > 0, "device list retains its scroll position when streams change");
        Check(WholeRows(lists[0]) && WholeRows(lists[2]), "redistributing space keeps complete audio rows");
        static double VisibleRows(ScrollViewer view) => view.Viewport.Height / ((Panel)view.Content).Children[0].Bounds.Height;
        Equal(5d, VisibleRows(lists[0]), "five playback devices remain visible alongside applications");
        Equal(5d, VisibleRows(lists[2]), "five applications remain visible alongside playback devices");
        lists[2].ScrollToEnd();
        menu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Check(WholeRows(lists[2]) && lists[2].Offset.Y == lists[2].ScrollBarMaximum.Y, "last application is fully visible at the end");
        menu.Fill(devices.Take(4).ToList(), [], apps.Take(6).ToList(), []);
        menu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Equal(4d, VisibleRows(lists[0]), "four playback devices fit alongside six applications");
        Equal(0d, lists[0].ScrollBarMaximum.Y, "four playback devices need no scrollbar");
        var appHeight = ((Panel)lists[2].Content).Children[0].Bounds.Height;
        Equal(5 * appHeight, lists[2].Viewport.Height, "audio lists show at most five rows even with room for six");
        Equal(appHeight, lists[2].ScrollBarMaximum.Y, "sixth application is one scroll step away");
        menu.Fill([], [], apps.Take(5).ToList(), []);
        menu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Equal(0d, lists[2].ScrollBarMaximum.Y, "exactly five applications fit without scrolling");
        menu.Fill([devices[0]], [], [], []);
        menu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Check(menu.Bounds.Height < 480, "short audio menu shrinks to fit");
        Check(!lists[3].IsEffectivelyVisible, "empty recording apps section is hidden");
        Check(lists.Take(3).All(v => v.ScrollBarMaximum.Y == 0), "short audio lists have no overflow");
        menu.Close();
        WindowTheme.Install(null);
        Application.Current.Styles.Remove(simple);
    }

    static void TestFlyout()
    {
        List<IStyle> styles = Apply(CssTheme.Read(
            ".start-menu { transform-origin: bottom; transition: opacity 140ms ease-out, transform 140ms ease-out; }" +
            ".start-menu:entering { opacity: 0; transform: translateY(48px) scale(0.97); }"));
        Border flyout = new Border { Height = 100, Margin = new Thickness(8) };
        flyout.Classes.Add("start-menu");
        CssMotion.Place(flyout);
        StackPanel stack = new StackPanel();
        stack.Children.Add(new Border { Height = 80 });
        stack.Children.Add(flyout);
        Window window = new Window { Width = 200, Height = 200, Content = stack };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Equal(new RelativePoint(0.5, 1, RelativeUnit.Relative), flyout.RenderTransformOrigin, "bottom origin stays relative");
        Equal(2, flyout.Transitions.Count, "flyout transitions include opacity and transform");
        Point? start = flyout.TranslatePoint(default, window);
        Check(start.HasValue && start.Value.X > 8 && start.Value.X < 12 &&
            start.Value.Y > 130 && start.Value.Y < 140, "entering flyout stays on screen");
        Rect area = Backdrop.VisibleArea(flyout, out Rect bounds);
        Check(bounds.Bottom > 200 && area.Bottom == 200, "blur clips at the window edge");
        flyout.Transitions = null;
        CssMotion.Enter(flyout, null);
        Equal(new Rect(8, 88, 184, 100), Backdrop.VisibleArea(flyout, out _), "second pane respects margins and preceding pane");
        stack.IsVisible = false;
        Equal(default(Rect), Backdrop.VisibleArea(flyout, out _), "hidden parent hides blur");
        window.Close();
        Remove(styles);
    }

    static void TestBackdrop()
    {
        List<IStyle> styles = Apply(CssTheme.Read(
            ":root { --strength: 18px; } .outer { backdrop-filter: blur(var(--strength)); }" +
            ".inner { backdrop-filter: blur(7px) saturate(0.5); } .inner.off { backdrop-filter: none; }"));
        Border child = new Border();
        child.Classes.Add("inner");
        Border parent = new Border { Child = child };
        parent.Classes.Add("outer");
        Window window = new Window { Content = parent };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Equal<BackdropFilter?>(new BackdropFilter(18, 1), parent.GetValue(Backdrop.FilterProperty), "panel blur from CSS variable");
        Equal<BackdropFilter?>(new BackdropFilter(7, 0.5), child.GetValue(Backdrop.FilterProperty), "independent child blur");
        child.Classes.Add("off");
        Check(child.GetValue(Backdrop.FilterProperty) == null, "none clears nested blur");
        Check(parent.GetValue(Backdrop.FilterProperty) != null, "parent blur remains");
        window.Close();
        Remove(styles);
    }

    static void TestGlassBorders()
    {
        List<IStyle> styles = Apply(CssTheme.Read("""
            :root { --line: 1px solid; --glass: var(--edge); --edge: linear-gradient(to bottom, rgba(0,0,0,0.3), rgba(0,0,0,0.1) 40%, rgba(255,255,255,0.04) 70%, rgba(255,255,255,0.1)); }
            .glass { border: var(--line); border-color: var(--glass); border-radius: 6px; }
            .glass.selected { border-color: linear-gradient(to right, red, green, blue); }
            .glass.solid { border-color: #123456; }
            .glass.lit { border-color: linear-gradient(to bottom, white, rgba(255,255,255,0.05) 30%, black); }
            """));
        ShellBox box = new ShellBox();
        box.Classes.Add("glass");
        Window window = new Window { Content = box };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Equal(new Thickness(1), box.BorderThickness, "glass border thickness");
        Equal(new CornerRadius(6), box.CornerRadius, "glass corner radius");
        Check(box.BorderBrush is ILinearGradientBrush, "variable glass border");
        if (box.BorderBrush is ILinearGradientBrush glass)
        {
            Equal(4, glass.GradientStops.Count, "glass stops");
            Check(glass.StartPoint.Point.Y < glass.EndPoint.Point.Y, "top to bottom border");
            Equal(0.4, glass.GradientStops[1].Offset, "explicit glass stop");
            Equal(0.7, glass.GradientStops[2].Offset, "second explicit glass stop");
            Equal(1.0, glass.GradientStops[3].Offset, "implicit end stop");
            Check(Math.Abs(glass.GradientStops[0].Color.A - 76) <= 1, "glass alpha");
        }
        box.Classes.Add("selected");
        Check(box.BorderBrush is ILinearGradientBrush selected &&
            selected.StartPoint.Point.X < selected.EndPoint.Point.X &&
            selected.GradientStops.Count == 3 && selected.GradientStops[1].Offset == 0.5,
            "inline gradient direction and implicit midpoint");
        box.Classes.Add("solid");
        Check(box.BorderBrush is ISolidColorBrush solid && solid.Color == Color.Parse("#123456"), "solid override");
        box.Classes.Remove("solid");
        box.Classes.Remove("selected");
        Check(box.BorderBrush is ILinearGradientBrush, "glass restored after state change");
        box.Classes.Add("lit");
        Check(box.BorderBrush is ILinearGradientBrush lit && lit.GradientStops[1].Offset == 0.3,
            "inline percent stop stays relative");
        window.Close();
        Remove(styles);
    }

    static void TestWindowSwitching()
    {
        var switcher = new Switcher();
        foreach (var (value, expected) in new[] { ("", 70), ("-1", 70), ("bad", 70), ("90", 90), ("0", 0), ("175", 175) })
        {
            switcher.Configure(ShellConfig.Read("[switcher]\ndelay = " + value), false);
            Equal(expected, switcher.Delay, "switcher delay " + value);
        }
        WindowTheme.Install(CssTheme.Read(File.ReadAllText("app/theme.css")));
        var grid = new SwitcherWindow(switcher);
        var tasks = new List<TaskWindow>();
        for (int i = 0; i < 4; i++)
            tasks.Add(new TaskWindow { Info = new WindowInfo { Title = "Task " + i } });
        Check(!grid.Prepare(tasks), "switcher yields between batches");
        Check(grid.Prepare(tasks) && !grid.IsVisible, "preparing switcher keeps it hidden");
        var content = grid.Content;
        tasks.RemoveAt(0);
        grid.Prepare(tasks);
        Equal(3, grid.CardCount, "closed window removed from switcher");
        Check(ReferenceEquals(content, grid.Content), "switcher reuses the grid");
        var root = (ShellBox)content;
        var screen = new ScreenInfo { Bounds = new PixelRect(0, 0, 1920, 1080), Scaling = 1 };
        var items = tasks.ConvertAll(task => task.Info);
        Check(root.Opacity > 0.75 && root.Opacity < 1, "switcher starts nearly opaque");
        var zoom = root.RenderTransform?.Value ?? Matrix.Identity;
        Check(Math.Abs(zoom.M11 - 0.98) < 0.0001 && zoom.M11 == zoom.M22, "switcher starts at 98% scale");
        Equal(RelativePoint.Center, root.RenderTransformOrigin, "switcher zooms from the center");
        Check(root.Transitions.OfType<Avalonia.Animation.TransformOperationsTransition>().Any(t =>
            t.Property == Visual.RenderTransformProperty && t.Duration.TotalMilliseconds is > 0 and <= 70),
            "switcher zoom uses a brief CSS transition");
        Check(root.Transitions.OfType<Avalonia.Animation.DoubleTransition>().Any(t =>
            t.Property == Visual.OpacityProperty && t.Duration.TotalMilliseconds is > 0 and <= 70),
            "switcher uses a brief CSS opacity transition");
        grid.Display(items, screen);
        Dispatcher.UIThread.RunJobs();
        Check(grid.IsVisible && !root.Classes.Contains("css-entering"), "switcher starts fading in without a frame delay");
        var frame = new DispatcherFrame();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(150));
        Dispatcher.UIThread.PushFrame(frame);
        Equal(1.0, root.Opacity, "short switcher fade completes");
        Check((root.RenderTransform?.Value ?? Matrix.Identity).IsIdentity, "switcher zoom reaches full size");
        grid.Select(1);
        grid.Display(items, screen);
        Equal(1.0, root.Opacity, "selection and redraw keep the switcher visible");
        Check((root.RenderTransform?.Value ?? Matrix.Identity).IsIdentity, "selection and redraw keep full size");
        grid.Dismiss();
        Check(!grid.IsVisible && root.Classes.Contains("css-entering"), "switcher hides immediately and resets for next display");
        grid.Close();
        WindowTheme.Install(null);
        Equal(-1, Switcher.Selection(0, -1, 1), "no windows to switch");
        Equal(0, Switcher.Selection(1, 0, 1), "one window wraps");
        Equal(1, Switcher.Selection(4, 0, 1), "Alt+Tab chooses next window");
        Equal(3, Switcher.Selection(4, 0, -1), "Alt+Shift+Tab wraps backwards");
        Equal(2, Switcher.Selection(4, 0, 2), "rapid double Tab");
        Equal(0, Switcher.Selection(4, -1, 1), "start with first app when shell has focus");
        Equal(2, Switcher.Selection(4, 1, 1), "skip foreground behind topmost app");
    }

    sealed class ClipboardFixture : ClipboardPopup
    {
        public void CheckReuse()
        {
            list = new StartList();
            BuildHeader(search);
            BuildBody(list.Root);
            Opened();
            try
            {
                Check(list.Rows.Count > 0 && list.Rows.Count < ClipboardHistory.Entries.Count,
                    "clipboard builds a partial page");
                list.Step(1);
                Reset();
                Equal(0, list.Selected, "clipboard resets selection");
                search.Text = "needle";
                Fill();
                Equal(1, list.Rows.Count, "clipboard search includes unloaded rows");
                Reset();
                ClipboardHistory.Entries.Clear();
                ClipboardHistory.Entries.Add(new ClipEntry { Text = "replacement" });
                BeforeShow();
                Equal("", search.Text, "clipboard resets search");
                Equal(1, list.Rows.Count, "clipboard refreshes before reopening");
                Equal(0, list.Selected, "clipboard selects new first result");
            }
            finally
            {
                Removed();
            }
        }
    }

    static void TestClipboardReuse()
    {
        var original = ClipboardHistory.Entries;
        ClipboardHistory.Entries = new List<ClipEntry>();
        try
        {
            for (int i = 0; i < 50; i++)
                ClipboardHistory.Entries.Add(new ClipEntry { Text = "entry " + i });
            ClipboardHistory.Entries.Add(new ClipEntry { Text = "needle" });
            new ClipboardFixture().CheckReuse();
        }
        finally
        {
            ClipboardHistory.Entries = original;
        }
    }

    static void CheckCatalogs(Dictionary<string, string> en, Dictionary<string, string> ru)
    {
        var errors = new List<string>();

        foreach(var (key,text) in en)
        {
            var keys = key.EndsWith("-other")
                ? new[] { key.Replace("-other","-few"),  key.Replace("-other", "-many") }
                : new[] { key };

            foreach (var name in keys)
            {
                if(!ru.TryGetValue(name,out var value)) {
                    errors.Add("missing " + name); continue;
                }

                try
                {
                    // Russian uses the singular for 21 too. English can omit the count
                    var count = System.Text.CompositeFormat.Parse(text).MinimumArgumentCount;
                    if (key.EndsWith("-one")) count=1;

                    var args = Enumerable.Range(0, count).Select(i => $"<arg{i}>").ToArray();
                    var result =  string.Format(value,args);
                    if (!args.All(result.Contains)) errors.Add("missing placeholder in " + name);
                }
                catch(FormatException) { errors.Add("invalid format in "+name); }
            }
        }

        Check(errors.Count==0, "translation catalogs " + string.Join(", ", errors));
    }

    static void TestLocale()
    {
        var defaults = AppContext.BaseDirectory;

        var en = ShellConfig.Read(File.ReadAllText(Path.Combine(defaults, "locales", "en.ini"))).Messages();
        var ru = ShellConfig.Read(File.ReadAllText(Path.Combine(defaults, "locales", "ru.ini"))).Messages();
        CheckCatalogs(en,ru);

        var root = Directory.CreateTempSubdirectory("u5shell-");
        var user = root.CreateSubdirectory("locales");
        var original = CultureInfo.CurrentUICulture;

        try
        {
            File.WriteAllText(Path.Combine(user.FullName,"ru.ini"),
                "[common]\nsearch = parent\ncancel = override\nopen-item = {3}");
            File.WriteAllText(Path.Combine(user.FullName, "ru-RU.ini"), "[common]\nsearch = region\nopen = ");

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
            Locale.Load("auto",defaults, root.FullName);

            Equal("region", Locale.Get("common.search"), "auto selects the regional override");
            Equal("override", Locale.Get("common.cancel"), "user file overrides bundled parent");
            Equal(ru["common.open"],  Locale.Get("common.open"), "empty translation falls through");
            Equal(string.Format(ru["common.open-item"], "item"),
                Locale.Format("common.open-item","item"), "invalid placeholder falls through");

            Equal("#common.missing", Locale.Get("common.missing"), "missing label shows its token");
            Equal("#common.missing", Locale.Format("common.missing", "item"), "missing format shows its token");
            Equal("#common.missing", Locale.Plural("common.missing", 2), "missing plural shows its base token");

            foreach(var (n,form) in new[] { (5,"many"), (11,"many"), (14,"many"), (21,"one"), (22,"few") })
                Equal(string.Format(ru["network.minutes-" + form], n), Locale.Plural("network.minutes", n), "Russian plural " + n);

            Locale.Load("en", defaults,root.FullName);
            Equal(string.Format(en["network.hours-one"], 1), Locale.Plural("network.hours", 1), "explicit English overrides Windows");

            Locale.Load("ru",root.FullName, root.FullName);
            Equal(string.Format(en["network.hours-other"], 21),
                Locale.Plural("network.hours",21), "embedded fallback uses English plural rules");

            Locale.Load("../invalid", defaults, root.FullName);
            Equal("en", Locale.Culture.Name, "invalid language falls back to English");
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
            Locale.Load("en", defaults, root.FullName);
            root.Delete(true);
        }
    }

    static void TestCalendar()
    {
        var simple = new Avalonia.Themes.Simple.SimpleTheme();
        Application.Current.Styles.Add(simple);
        var theme = CssTheme.Read(File.ReadAllText("app/theme.css"));
        WindowTheme.Install(theme);
        // The work area may still include the panel at startup
        var bounds = new PixelRect(0, -1080, 1920, 1080);
        var screen = new ScreenInfo { Bounds = bounds, WorkingArea = bounds };
        var bottomPanel = new RECT { left = 0, top = -40, right = 1920, bottom = 0 };
        var button = new RECT { left = 1820, top = -36, right = 1916, bottom = -4 };
        var window = new CalendarWindow(new ClockSettings(), screen, true, true);
        Check(!window.IsVisible, "calendar starts hidden");
        window.ShowAt(button, bottomPanel, "bottom");
        var calendar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("calendar"));
        calendar.Transitions = null;
        CssMotion.Rest(calendar);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Equal(1040d, window.Bounds.Height, "calendar fits above the bottom panel despite a stale work area");
        Grid CurrentGrid() => window.GetVisualDescendants().OfType<Grid>()
            .Single(g => g.Classes.Contains("calendar-body") && g.IsVisible);
        Grid body = CurrentGrid();
        Equal(49, body.Children.Count, "calendar has weekday headers and six weeks");
        var first = body.Children[7];
        ShellBox Cell(int index) => (ShellBox)((Grid)body.Children[index]).Children[0];
        int TodayCount() => body.Children.OfType<Grid>().Count(g => g.Children[0].Classes.Contains("today"));
        Equal(1, TodayCount(), "calendar marks today");
        for (int i = 0; i < 12; i++)
        {
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            window.UpdateLayout();
        }
        Check(first == body.Children[7], "calendar keeps day cells across months");
        Equal(0, TodayCount(), "paging clears the old today marker");
        void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window).Value;
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        var notifications = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("notification-center"));
        var header = calendar.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("calendar-header"));
        var arrow = header.GetVisualDescendants().OfType<ShellBox>().Single(b => b.Classes.Contains("calendar-nav"));
        double half = calendar.Bounds.Height;
        Equal(half, notifications.Bounds.Height, "expanded calendar splits the space equally with notifications");
        double Vertical(Thickness t) => t.Top + t.Bottom;
        double compact = header.DesiredSize.Height + Vertical(calendar.Padding) + Vertical(calendar.BorderThickness);
        var reveal = calendar.GetVisualDescendants().OfType<StackPanel>().Single(c => c.Classes.Contains("calendar-reveal"));
        void AnimateTo(double target, bool reverse = false)
        {
            Click(arrow);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            bool intermediate = false;
            bool aligned = true;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += delegate
            {
                double height = calendar.Bounds.Height;
                intermediate |= height > compact && height < half;
                aligned &= height + notifications.Bounds.Height == 2 * half;
                if (reverse && height < (half + compact) / 2)
                {
                    reverse = false;
                    window.ToggleCalendar();
                }
                if ((!reverse && height == target) || elapsed.ElapsedMilliseconds >= 1500) frame.Continue = false;
            };
            timer.Start();
            Dispatcher.UIThread.PushFrame(frame);
            timer.Stop();
            Check(intermediate, "calendar moves through intermediate heights");
            Check(aligned, "notification center follows the calendar throughout the transition");
        }
        AnimateTo(compact);
        Equal(compact, calendar.Bounds.Height, "collapsed calendar fits just the clock and date header");
        Equal(2 * half - compact, notifications.Bounds.Height, "notifications fill the space released by the calendar");
        AnimateTo(half);
        Equal(half, calendar.Bounds.Height, "expanding restores the calendar half");
        Equal(half, notifications.Bounds.Height, "expanding restores the notification half");
        AnimateTo(half, reverse: true);
        Equal(half, calendar.Bounds.Height, "reversing a collapse restores the split");
        Click(Cell(24));
        Check(Cell(24).Classes.Contains("selected"), "reused date selects the displayed day");
        Click(Cell(48));
        Check(!Cell(24).Classes.Contains("selected") && Cell(48).Classes.Contains("other"), "adjacent day opens next month");
        var title = window.GetVisualDescendants().OfType<ShellBox>().Single(b => b.Classes.Contains("calendar-title"));
        Click(title);
        var periods = CurrentGrid();
        Equal(12, periods.Children.Count, "calendar shows twelve months");
        Click(title);
        Check(CurrentGrid() == periods && ((Grid)periods.Children[0]).Children[0].Classes.Contains("other"),
            "year picker reuses the month grid");
        Click(periods.Children[3]);
        Check(!((Grid)periods.Children[0]).Children[0].Classes.Contains("other"), "month picker clears decade markers");
        Click(periods.Children[5]);
        Check(CurrentGrid() == body && body.Children[7] == first, "returning from month picker reuses day grid");
        Click(arrow);
        window.Dismiss();
        window.ShowAt(button, bottomPanel, "bottom");
        CssMotion.Rest(calendar);
        window.UpdateLayout();
        Equal(compact, calendar.Bounds.Height, "reopening during collapse goes straight to the compact header");
        reveal.Transitions = null;
        Click(arrow);
        Equal(half, calendar.Bounds.Height, "without transitions the arrow resizes immediately");
        Check(window.IsOpen && TodayCount() == 1, "reopen during exit shows current month");
        Check(!body.Children.OfType<Grid>().Any(g => g.Children[0].Classes.Contains("selected")), "reopen clears selection");
        window.Close();

        var settings = new ClockSettings();
        var panel = new PanelWindow(screen, 0, new PanelSettings(), ShellConfig.Read(""));
        var clock = new ClockWidget(settings, screen, "bottom", false) { Panel = panel };
        var host = new Window { Width = 160, Height = 50, Content = clock.Build() };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        Check(clock.Menu == null, "clock defers building the calendar until a click");
        var point = new Point(40, 20);
        void PressClock() => host.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        void ReleaseClock() => host.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        PressClock();
        ReleaseClock();
        var menu = clock.Menu;
        Check(menu.IsOpen, "first clock click opens the calendar");
        Check(!FlyoutManager.CloseOnPress(new object()) && menu.IsOpen, "another clock does not consume this clock's press");
        PressClock();
        ReleaseClock();
        Check(!menu.IsOpen, "second clock click closes the calendar");
        PressClock();
        ReleaseClock();
        Check(menu.IsOpen, "a separate press can reopen during the fade");
        PressClock();
        menu.Dismiss(); // focus leaves before the panel sees the button release
        ReleaseClock();
        Check(!menu.IsOpen, "release after focus loss keeps the calendar closed");
        PressClock();
        ReleaseClock();
        Check(menu.IsOpen, "next clock click can reopen immediately");
        menu.Dismiss();
        PressClock();
        menu.Hide(); // exit finishes with the button still down
        ReleaseClock();
        Check(!menu.IsOpen, "holding the clock through the exit does not reopen the calendar");
        PressClock();
        ReleaseClock();
        var bellWidget = new NotificationsWidget(settings, screen, "bottom") { Panel = panel };
        var bellHost = new Window { Width = 80, Height = 50, Content = bellWidget.Build() };
        bellHost.Show();
        Dispatcher.UIThread.RunJobs();
        void ClickBell()
        {
            bellHost.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            bellHost.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }
        ClickBell();
        var centerMenu = bellWidget.Menu;
        Check(centerMenu.IsOpen && !menu.IsOpen, "bell replaces the clock flyout");
        Check(!centerMenu.GetVisualDescendants().Any(v => v is Control c && c.Classes.Contains("calendar")), "standalone bell has no calendar");
        clock.Dispose();
        Check(centerMenu.IsOpen, "closing the old clock leaves the bell open");
        ClickBell();
        Check(!centerMenu.IsOpen, "second bell click closes the center");
        ClickBell();
        Check(centerMenu.IsOpen && bellWidget.Menu == centerMenu, "bell reuses its own center during exit");
        centerMenu.Close();
        Check(bellWidget.Menu == null, "a closed center is removed from the widget cache");
        ClickBell();
        var replacement = bellWidget.Menu;
        Check(replacement.IsOpen, "bell opens a fresh center after its window was closed");
        bellWidget.Dispose();
        Check(!replacement.IsVisible, "disposing the bell closes its center");
        bellHost.Close();
        host.Close();
        panel.Close();

        var oldOverlay = OverlayWindow.Instance;
        var overlay = new OverlayWindow();
        var bell = new CalendarWindow(new ClockSettings(), screen, false, true);
        for (uint i = 0; i < 50; i++)
            NotificationStore.Add(new NotificationItem(i, "Test", "Title", "Card " + i, DateTime.Now));
        var topPanel = new RECT { left = 0, top = -1080, right = 1920, bottom = -1032 };
        bell.ShowAt(topPanel, "top");
        var center = bell.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("notification-center"));
        center.Transitions = null;
        CssMotion.Rest(center);
        Dispatcher.UIThread.RunJobs();
        Equal(1032d, bell.Bounds.Height, "notification center fits below the top panel");
        var scroll = bell.GetVisualDescendants().OfType<ScrollViewer>().Single();
        var cards = ((StackPanel)scroll.Content).Children;
        Check(cards.Count > 0 && cards.Count < 50, "notification center builds a partial page");
        Check(scroll.ScrollBarMaximum.Y > 0, "first notification page is scrollable when more cards remain");
        var newest = cards[0];
        var item = new NotificationItem(51, "Test", "Title", "New", DateTime.Now);
        NotificationStore.Add(item);
        Check(cards[1] == newest, "notification insertion preserves other cards");
        NotificationStore.Remove(item);
        Check(cards[0] == newest, "notification removal preserves other cards");
        for (int i = 0; i < 12 && cards.Count < 50; i++)
        {
            scroll.ScrollToEnd();
            bell.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        Equal(50, cards.Count, "scrolling loads all notification pages");
        bell.Dismiss();
        Check(!bell.IsVisible && cards.Count == 0, "hidden notification center releases cards");
        NotificationStore.Clear();
        Check(cards.Count == 0, "hidden notification center ignores changes");
        screen.WorkingArea = new PixelRect(0, -1080, 1920, 1040);
        bell.ShowAt(button, bottomPanel, "bottom");
        Check(cards.Count == 1 && cards[0].Classes.Contains("notification-center-empty"), "reopening refreshes notifications");
        Dispatcher.UIThread.RunJobs();
        Equal(1040d, bell.Bounds.Height, "reopening with an updated work area counts the panel only once");
        bell.Close();
        overlay.SetDesktopHidden(true);
        var silent = new NotificationItem(52, "Test", "Desktop", "Hidden", DateTime.Now) { Sound = "" };
        overlay.Push(silent);
        Check(!overlay.IsVisible && NotificationStore.Items.Contains(silent), "desktop view keeps incoming toasts in history only");
        overlay.SetDesktopHidden(false);
        Check(!overlay.IsVisible, "leaving desktop does not show an empty toast container");
        NotificationStore.Remove(silent);
        if (!NotificationStore.DoNotDisturb)
        {
            overlay.AnimationMs = 0;
            overlay.Push(silent);
            Check(overlay.IsVisible, "normal toast is visible before desktop peek");
            overlay.SetDesktopHidden(true);
            Check(!overlay.IsVisible, "desktop peek hides an existing toast");
            overlay.SetDesktopHidden(false);
            Check(overlay.IsVisible, "an unexpired toast returns after desktop peek");
            NotificationStore.Remove(silent);
        }
        overlay.Close();
        OverlayWindow.Instance = oldOverlay;
        WindowTheme.Install(null);
        Application.Current.Styles.Remove(simple);
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--native-hooks")
        {
            TaskmanTest.IsolateDesktop(() =>
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                Check(TaskmanTest.CheckHookResult(), "click-through preserves the minimize rectangle reply");
                TaskmanTest.CheckDesktopReveal();
            });
            if (failed == 0) Console.WriteLine("PASS native Win32 hooks");
            Environment.Exit(failed == 0 ? 0 : 1);
        }
        AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        var draft = new Uri(CrashReport.IssueUrl(true, "1+abc&extra=test", "26100"));
        Equal("https://github.com/URAKOLOUY5/u5shell/issues/new", draft.GetLeftPart(UriPartial.Path), "project issue tracker");
        Check(draft.Query.Contains("failed%20to%20start") && draft.Query.Contains("1%2Babc%26extra%3Dtest")
            && draft.Query.Contains("26100") && draft.Query.Split('&').Length == 2, "encoded startup report");
        Check(CrashReport.IssueUrl(false, "1", "26100").Contains("u5shell%20crashed"), "runtime crash title");
        TestLocale();
        TestAudioMenu();
        TestCalendar();
        TestDefaultTheme();
        TestWindowTheme();
        TestCssRulesAndStates();
        TestCssTransitions();
        TestPanelThemeReload();
        TestNativePointerStates();
        TestCssReload();
        TestInvalidCss();
        TestConfig();
        TestSharedComponents();
        TestPapirus();
        TestIconLayout();
        TestStartupApps();
        TestShellEvents();
        TestNotificationWrites();
        TestTaskAnimationButton();
        TestTaskStyles();
        TestTaskDrag(false);
        TestTaskDrag(true);
        TestTaskDrag(false, true);
        TestPanelFlyouts();
        TestFlyout();
        TestBackdrop();
        TestGlassBorders();
        TestWindowSwitching();
        TestClipboardReuse();
        Console.WriteLine((failed == 0 ? "PASS" : "FAIL") + " " + passed + " passed, " + failed + " failed");
        Environment.Exit(failed == 0 ? 0 : 1);
    }
}
