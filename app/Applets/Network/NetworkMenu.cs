using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class NetworkMenu : TrayFlyoutWindow
{
    public static void OpenSettings() => u5shell.Launcher.Settings("network");

    class Row
    {
        public string Key;
        public NetworkHost.WifiNetwork Wifi;
        public NetworkHost.Wired Wired;
        public IconView Icon;
        public TextBlock Status;
        public Control Area;
        public TextBox Password;
        public TrafficGraph Graph;
        public TextBlock DownText;
        public TextBlock UpText;
        public bool Active { get { return Wifi != null ? Wifi.Connected : Wired.Up; } }
    }

    class Switch
    {
        public ShellBox Box;
        public Border Track;
        public Border Knob;
        public Control Area;
    }

    readonly StackPanel list = new();
    readonly ScrollArea scroll;
    List<Row> rows = new List<Row>();
    Switch wifiSwitch;
    Switch planeSwitch;
    TextBox search = new TextBox { Text = "" };
    Control clear;
    string shown;
    //Remember the open tab, input and errors across refreshes
    string expanded = "";
    string tab = "speed";
    Dictionary<string, string> typed = new Dictionary<string, string>();
    Dictionary<string, string> errors = new Dictionary<string, string>();

    protected override TextBox Search => search;

    internal NetworkMenu(ScreenInfo screen, ShellBox button) : base(screen, button)
    {
        scroll = new ScrollArea(list, "network-scroll");
        scroll.Root.Classes.Add("network-list");
        BuildBody("network", BuildToolbar(), scroll.Root);
    }

    Control BuildToolbar()
    {
        var bar = new DockPanel();

        wifiSwitch = BuildSwitch("wifi", "\uE701", delegate { NetworkHost.Instance.SetWifi(!NetworkHost.Instance.WifiOn); });
        DockPanel.SetDock(wifiSwitch.Area, Dock.Left);
        bar.Children.Add(wifiSwitch.Area);
        planeSwitch = BuildSwitch("airplane", "\uE709", delegate { NetworkHost.Instance.SetAirplane(!NetworkHost.Instance.Airplane); });
        DockPanel.SetDock(planeSwitch.Area, Dock.Left);
        bar.Children.Add(planeSwitch.Area);

        var settings = Button(Glyph("\uE713", "network-button-icon"), new string[] { "network-button", "configure" },
            Locale.Get("network.configure"), delegate
            {
                Dismiss();
                OpenSettings();
            });
        DockPanel.SetDock(settings, Dock.Right);
        bar.Children.Add(settings);
        var reload = Button(Glyph("\uE72C", "network-button-icon"), new string[] { "network-button", "reload" },
            Locale.Get("network.rescan"), delegate
            {
                NetworkHost.Instance.Scan();
                NetworkHost.Instance.Update();
            });
        DockPanel.SetDock(reload, Dock.Right);
        bar.Children.Add(reload);
        bar.Children.Add(BuildSearch());

        var box = new ShellBox();
        box.Classes.Add("network-toolbar");
        box.Child = bar;
        return box;
    }

    Switch BuildSwitch(string kind, string glyph, Action run)
    {
        var s = new Switch();
        s.Box = new ShellBox();
        s.Box.Classes.Add("network-switch");
        s.Box.Classes.Add(kind);
        s.Knob = new Border();
        s.Knob.Classes.Add("network-switch-knob");
        s.Knob.HorizontalAlignment = HorizontalAlignment.Left;
        s.Knob.VerticalAlignment = VerticalAlignment.Center;
        s.Track = new Border();
        s.Track.Classes.Add("network-switch-track");
        s.Track.Child = s.Knob;
        s.Track.VerticalAlignment = VerticalAlignment.Center;
        var icon = Glyph(glyph, "network-switch-icon");
        var content = new StackPanel();
        content.Orientation = Orientation.Horizontal;
        content.Children.Add(s.Track);
        content.Children.Add(icon);
        s.Box.Child = content;
        var area = new Grid();
        area.Background = ScrollArea.Touchable;
        area.VerticalAlignment = VerticalAlignment.Center;
        area.Children.Add(s.Box);
        area.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            run();
        };
        s.Area = area;
        return s;
    }

    void ShowSwitch(Switch s, bool visible, bool on, string tip)
    {
        s.Area.IsVisible = visible;
        ToolTip.SetTip(s.Area, tip);
        if (on == s.Box.Classes.Contains("on")) return;
        s.Box.Classes.Set("on", on);
    }

    void ShowSwitches()
    {
        var host = NetworkHost.Instance;
        ShowSwitch(wifiSwitch, host.WifiPresent, host.WifiOn, host.WifiOn ? Locale.Get("network.disable-wifi") : Locale.Get("network.enable-wifi"));
        ShowSwitch(planeSwitch, host.AirplaneSupported, host.Airplane, host.Airplane ? Locale.Get("network.disable-airplane") : Locale.Get("network.enable-airplane"));
    }

    Control BuildSearch()
    {
        var box = new ShellBox();
        box.Classes.Add("network-search");
        var content = new DockPanel();
        var icon = Glyph("\uE721", "network-search-icon");
        DockPanel.SetDock(icon, Dock.Left);
        content.Children.Add(icon);

        clear = Button(Glyph("\u2715", "network-search-clear-icon"), new string[] { "network-search-clear" }, Locale.Get("network.clear"), delegate
        {
            search.Text = "";
            search.Focus();
        });
        clear.IsVisible = false;
        DockPanel.SetDock(clear, Dock.Right);
        content.Children.Add(clear);

        var hint = new TextBlock();
        hint.Text = Locale.Get("common.search");
        hint.Classes.Add("network-search-hint");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        search.Classes.Add("network-input");
        search.ContextMenu = null;
        search.VerticalAlignment = VerticalAlignment.Center;
        search.TextChanged += delegate
        {
            hint.IsVisible = search.Text.Length == 0;
            clear.IsVisible = search.Text.Length > 0;
            Refresh();
        };
        var layers = new Grid();
        layers.Children.Add(hint);
        layers.Children.Add(search);
        content.Children.Add(layers);

        box.Child = content;
        box.VerticalAlignment = VerticalAlignment.Center;
        return box;
    }

    // Keep button clicks from toggling the whole row
    Control Button(Control content, string[] classes, string tip, Action run)
    {
        ShellBox box;
        return Button(content, classes, tip, run, out box);
    }

    Control Button(Control content, string[] classes, string tip, Action run, out ShellBox box)
    {
        box = new ShellBox();
        foreach (var name in classes)
            if (!string.IsNullOrEmpty(name)) box.Classes.Add(name);
        box.Child = content;
        var area = new Grid();
        area.Background = ScrollArea.Touchable;
        area.VerticalAlignment = VerticalAlignment.Center;
        if (tip != null) ToolTip.SetTip(area, tip);
        area.Children.Add(box);
        area.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            run();
        };
        return area;
    }

    Control TextButton(string text, string[] classes, Action run)
    {
        var t = new TextBlock();
        t.Text = text;
        return Button(t, classes, null, run);
    }

    IconView Glyph(string glyph, string cls)
    {
        var icon = StartList.GlyphText(glyph);
        icon.Classes.Add(cls);
        return icon;
    }

    // Hide unplugged adapters before filtering
    List<Row> Wanted()
    {
        var host = NetworkHost.Instance;
        var filter = search.Text.Trim();
        var wanted = new List<Row>();
        foreach (var w in host.WiredAdapters)
            if (w.Up && Matches(w.Name, filter)) wanted.Add(new Row { Wired = w, Key = "e:" + w.Id });
        foreach (var n in host.Networks)
            if (Matches(n.Ssid, filter)) wanted.Add(new Row { Wifi = n, Key = "w:" + n.Ssid });
        // Active connections first, Ethernet before Wi-Fi
        var sorted = wanted.FindAll(delegate(Row r) { return r.Active; });
        sorted.AddRange(wanted.FindAll(delegate(Row r) { return !r.Active; }));
        return sorted;
    }

    static bool Matches(string name, string filter)
    {
        return filter.Length == 0 || name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    string Signature(List<Row> wanted)
    {
        var host = NetworkHost.Instance;
        var sb = new StringBuilder();
        sb.Append(host.WifiPresent).Append(host.WifiOn).Append(host.Airplane).Append(host.LocationDenied).Append('|')
            .Append(expanded).Append('|').Append(tab).Append('|').Append(host.Connecting).Append('|').Append(search.Text.Trim()).Append('|');
        foreach (var e in errors) sb.Append(e.Key).Append('=').Append(e.Value).Append('|');
        foreach (var r in wanted)
        {
            sb.Append(r.Key).Append(r.Active ? 'c' : ' ');
            if (r.Wifi != null) sb.Append(r.Wifi.Saved ? 's' : ' ').Append(r.Wifi.Secure ? 'l' : ' ');
            sb.Append('|');
        }
        return sb.ToString();
    }

    // Reuse rows until the network list or connection state changes
    void Refresh()
    {
        if (leaving || closing) return;
        ShowSwitches();
        var wanted = Wanted();
        var now = Signature(wanted);
        if (now != shown)
        {
            shown = now;
            Fill(wanted);
            return;
        }
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Wifi = wanted[i].Wifi;
            rows[i].Wired = wanted[i].Wired;
            ShowValues(rows[i]);
        }
    }

    void Fill(List<Row> wanted)
    {
        // Save typed passwords before rebuilding the rows
        foreach (var r in rows)
            if (r.Password != null) typed[r.Key] = r.Password.Text;
        rows.Clear();
        list.Children.Clear();
        var host = NetworkHost.Instance;

        var line = false;
        foreach (var r in wanted)
        {
            if (!r.Active && !line && rows.Count > 0)
            {
                var separator = new Border();
                separator.Classes.Add("network-separator");
                list.Children.Add(separator);
            }
            if (!r.Active) line = true;
            AddRow(r);
        }

        if (host.Airplane) Placeholder(Locale.Get("network.airplane"), Locale.Get("network.disable-airplane"), delegate { host.SetAirplane(false); });
        else if (host.WifiPresent && !host.WifiOn) Placeholder(Locale.Get("network.disabled"), Locale.Get("network.enable-wifi"), delegate { host.SetWifi(true); });
        else if (host.LocationDenied)
            Placeholder(Locale.Get("network.location"), Locale.Get("network.location-settings"), delegate
            {
                Dismiss();
                u5shell.Launcher.Settings("privacy-location");
            });
        else if (wanted.Count == 0) Placeholder(search.Text.Trim().Length > 0 ? Locale.Get("common.no-matches") : Locale.Get("network.unavailable"), null, null);

        foreach (var r in rows)
        {
            if (r.Password == null || r.Key != expanded) continue;
            var box = r.Password;
            Dispatcher.UIThread.Post(delegate { box.Focus(); }, DispatcherPriority.Input);
        }
        Place();
    }

    void Placeholder(string text, string action, Action run)
    {
        var panel = new StackPanel();
        var t = new TextBlock();
        t.Text = text;
        t.TextWrapping = TextWrapping.Wrap;
        t.TextAlignment = TextAlignment.Center;
        panel.Children.Add(t);
        if (action != null)
        {
            var button = TextButton(action, new string[] { "network-action" }, run);
            button.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(button);
        }
        var box = new Border();
        box.Classes.Add("network-placeholder");
        box.Child = panel;
        list.Children.Add(box);
    }

    void AddRow(Row row)
    {
        var wifi = row.Wifi;
        var open = row.Key == expanded;
        var rowClasses = new List<string>();
        rowClasses.Add("network-row");
        rowClasses.Add(wifi != null ? "wifi" : "wired");
        if (open) rowClasses.Add("expanded");
        if (row.Active) rowClasses.Add("connected");
        if (wifi != null && wifi.Saved) rowClasses.Add("saved");
        if (wifi != null && wifi.Secure) rowClasses.Add("secure");
        if (wifi != null && NetworkHost.Instance.Connecting == wifi.Ssid) rowClasses.Add("connecting");
        string error;
        errors.TryGetValue(row.Key, out error);
        if (error != null) rowClasses.Add("failed");

        var picture = new Grid();
        row.Icon = Glyph("", "network-row-icon");
        picture.Children.Add(row.Icon);
        if (wifi != null && wifi.Secure)
        {
            var lockBox = new Border();
            lockBox.Classes.Add("network-lock");
            lockBox.Child = Glyph("\uE72E", "network-lock-icon");
            lockBox.HorizontalAlignment = HorizontalAlignment.Right;
            lockBox.VerticalAlignment = VerticalAlignment.Bottom;
            picture.Children.Add(lockBox);
        }
        var iconBox = new Border();
        iconBox.Classes.Add("network-icon");
        iconBox.Child = picture;
        iconBox.VerticalAlignment = VerticalAlignment.Center;

        var name = new TextBlock();
        name.Text = wifi != null ? wifi.Ssid : row.Wired.Name;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var nameBox = new Border();
        nameBox.Classes.Add("network-name");
        nameBox.Child = name;
        row.Status = new TextBlock();
        row.Status.TextTrimming = TextTrimming.CharacterEllipsis;
        var statusBox = new Border();
        statusBox.Classes.Add("network-status");
        statusBox.Child = row.Status;
        var texts = new StackPanel();
        texts.VerticalAlignment = VerticalAlignment.Center;
        texts.Children.Add(nameBox);
        texts.Children.Add(statusBox);

        var top = new DockPanel();
        DockPanel.SetDock(iconBox, Dock.Left);
        top.Children.Add(iconBox);
        if (wifi != null)
        {
            var action = TextButton(wifi.Connected ? Locale.Get("network.disconnect") : Locale.Get("network.connect"), new string[] { "network-action" }, delegate { Act(row); });
            DockPanel.SetDock(action, Dock.Right);
            top.Children.Add(action);
        }
        top.Children.Add(texts);

        var content = new StackPanel();
        content.Children.Add(top);
        if (open) content.Children.Add(BuildExpanded(row, error));
        else if (error != null) content.Children.Add(ErrorLine(error));

        var box = new ShellBox();
        foreach (var nameClass in rowClasses) box.Classes.Add(nameClass);
        box.Child = content;
        var area = new Grid();
        area.Background = ScrollArea.Touchable;
        area.Children.Add(box);
        area.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (e.Handled) return;
            // Clicks inside the details area shouldn't collapse the row
            if (row.Key == expanded && !top.IsPointerOver) return;
            e.Handled = true;
            expanded = row.Key == expanded ? "" : row.Key;
            Refresh();
        };
        row.Area = area;
        rows.Add(row);
        list.Children.Add(area);
        ShowValues(row);
    }

    void Act(Row row)
    {
        var host = NetworkHost.Instance;
        var n = row.Wifi;
        errors.Remove(row.Key);
        if (n.Connected)
        {
            host.Disconnect(n);
            Refresh();
            return;
        }
        if (!n.Saved && n.Enterprise)
        {
            Dismiss();
            u5shell.Launcher.Settings("network-wifi");
            return;
        }
        if (!n.Saved && NeedsPassword(n))
        {
            if (expanded == row.Key && row.Password != null && row.Password.Text.Length > 0)
            {
                Join(row);
                return;
            }
            expanded = row.Key;
            Refresh();
            return;
        }
        host.Connect(n, null);
        Refresh();
    }

    static bool NeedsPassword(NetworkHost.WifiNetwork n)
    {
        //  Open networks and OWE don't need a password
        return n.Secure && n.Auth != 10 && !(n.Auth == 1 && n.Cipher == 0);
    }

    void Join(Row row)
    {
        var password = row.Password.Text;
        if (password.Length == 0) return;
        typed.Remove(row.Key);
        errors.Remove(row.Key);
        expanded = "";
        NetworkHost.Instance.Connect(row.Wifi, password);
        Refresh();
    }

    Control ErrorLine(string error)
    {
        var t = new TextBlock();
        t.Text = error;
        t.TextWrapping = TextWrapping.Wrap;
        var box = new Border();
        box.Classes.Add("network-error");
        box.Child = t;
        return box;
    }

    Control BuildExpanded(Row row, string error)
    {
        var panel = new StackPanel();
        var n = row.Wifi;
        if (error != null) panel.Children.Add(ErrorLine(error));

        if (n != null && !n.Saved && !n.Connected && NeedsPassword(n) && !n.Enterprise) panel.Children.Add(BuildPassword(row));
        else if (row.Active)
        {
            panel.Children.Add(BuildTabs(row));
            if (tab == "speed") panel.Children.Add(BuildSpeed(row));
            else panel.Children.Add(BuildDetails(row));
        }
        else panel.Children.Add(BuildDetails(row));

        if (n != null && n.Saved && (!row.Active || tab == "details"))
        {
            var forget = TextButton(Locale.Get("network.forget"), new string[] { "network-action", "forget" }, delegate
            {
                errors.Remove(row.Key);
                expanded = "";
                NetworkHost.Instance.Forget(n);
            });
            forget.HorizontalAlignment = HorizontalAlignment.Right;
            panel.Children.Add(forget);
        }

        var box = new Border();
        box.Classes.Add("network-details");
        box.Child = panel;
        return box;
    }

    // Enter connects. The eye toggles password visibility
    Control BuildPassword(Row row)
    {
        var password = new TextBox { Text = "" };
        password.PasswordChar = '\u25CF';
        var plain = new TextBox { Text = "" };
        foreach (var c in new TextBox[] { password, plain })
        {
            c.Classes.Add("network-input");
            c.ContextMenu = null;
            c.VerticalAlignment = VerticalAlignment.Center;
        }
        plain.IsVisible = false;
        string before;
        if (typed.TryGetValue(row.Key, out before)) password.Text = before;
        row.Password = password;

        var hint = new TextBlock();
        hint.Text = Locale.Get("network.password");
        hint.Classes.Add("network-password-hint");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsVisible = password.Text.Length == 0;
        var syncing = false;
        password.TextChanged += delegate
        {
            hint.IsVisible = password.Text.Length == 0;
            typed[row.Key] = password.Text;
            if (syncing) return;
            syncing = true;
            plain.Text = password.Text;
            syncing = false;
        };
        plain.TextChanged += delegate
        {
            if (syncing) return;
            syncing = true;
            password.Text = plain.Text;
            syncing = false;
        };
        EventHandler<KeyEventArgs> enter = delegate(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Join(row);
        };
        password.KeyDown += enter;
        plain.KeyDown += enter;

        ShellBox eyeBox = null;
        Grid eye = null;
        eye = (Grid)Button(Glyph("\uE7B3", "network-password-show-icon"), new string[] { "network-password-show" }, Locale.Get("network.show-password"), delegate
        {
            var show = !plain.IsVisible;
            plain.IsVisible = show;
            password.IsVisible = !show;
            ToolTip.SetTip(eye, show ? Locale.Get("network.hide-password") : Locale.Get("network.show-password"));
            eyeBox.Classes.Set("on", show);
            if (show)
            {
                plain.Focus();
                plain.CaretIndex = plain.Text.Length;
            }
            else password.Focus();
        }, out eyeBox);

        var layers = new Grid();
        layers.Children.Add(hint);
        layers.Children.Add(password);
        layers.Children.Add(plain);
        var line = new DockPanel();
        DockPanel.SetDock(eye, Dock.Right);
        line.Children.Add(eye);
        line.Children.Add(layers);
        var field = new Border();
        field.Classes.Add("network-password");
        field.Child = line;
        return field;
    }

    Control BuildTabs(Row row)
    {
        var bar = new StackPanel();
        bar.Orientation = Orientation.Horizontal;
        foreach (var t in new string[][] { new string[] { "speed", Locale.Get("network.speed") }, new string[] { "details", Locale.Get("network.details") } })
        {
            var which = t[0];
            var classes = which == tab ? new string[] { "network-tab", "selected" } : new string[] { "network-tab" };
            bar.Children.Add(TextButton(t[1], classes, delegate
            {
                tab = which;
                Refresh();
            }));
        }
        var box = new Border();
        box.Classes.Add("network-tabs");
        box.Child = bar;
        return box;
    }

    // Plot the last minute and show live rates below
    Control BuildSpeed(Row row)
    {
        row.Graph = new TrafficGraph();
        row.Graph.Data = NetworkHost.Instance.TrafficOf(row.Wifi, row.Wired);
        var graphBox = new Border();
        graphBox.Classes.Add("network-graph");
        graphBox.Child = row.Graph;
        row.Graph.LinesSource = graphBox;

        row.DownText = new TextBlock();
        row.UpText = new TextBlock();
        var legend = new StackPanel();
        legend.Orientation = Orientation.Horizontal;
        legend.HorizontalAlignment = HorizontalAlignment.Center;
        Border downMark;
        Border upMark;
        legend.Children.Add(LegendItem("network-graph-download", "network-legend-download", Locale.Get("network.download"), row.DownText, out downMark));
        legend.Children.Add(LegendItem("network-graph-upload", "network-legend-upload", Locale.Get("network.upload"), row.UpText, out upMark));
        row.Graph.DownSource = downMark;
        row.Graph.UpSource = upMark;

        var panel = new StackPanel();
        panel.Children.Add(graphBox);
        panel.Children.Add(legend);
        ShowSpeed(row);
        return panel;
    }

    Control LegendItem(string colorClass, string markClass, string label, TextBlock value, out Border mark)
    {
        mark = new Border();
        mark.Classes.Add("network-legend-mark");
        mark.Classes.Add(markClass);
        mark.Classes.Add(colorClass);
        mark.VerticalAlignment = VerticalAlignment.Center;
        var text = new TextBlock();
        text.Text = label + ": ";
        var item = new StackPanel();
        item.Orientation = Orientation.Horizontal;
        item.Children.Add(mark);
        item.Children.Add(text);
        item.Children.Add(value);
        var box = new Border();
        box.Classes.Add("network-legend");
        box.Child = item;
        return box;
    }

    Control BuildDetails(Row row)
    {
        var d = NetworkHost.Instance.DetailsOf(row.Wifi, row.Wired);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < d.Lines.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddCell(grid, d.Lines[i].Key, i, 0, "network-detail-name");
            AddCell(grid, d.Lines[i].Value, i, 1, "network-detail-value");
        }
        return grid;
    }

    void AddCell(Grid grid, string text, int line, int column, string cellClass)
    {
        var t = new TextBox { Text = "" };
        // Allow copying addresses from the details view
        t.Text = text;
        t.IsReadOnly = true;
        t.Classes.Add("network-input");
        t.Focusable = column == 1;
        t.IsHitTestVisible = column == 1;
        var box = new Border();
        box.Classes.Add(cellClass);
        box.Child = t;
        Grid.SetRow(box, line);
        Grid.SetColumn(box, column);
        grid.Children.Add(box);
    }

    void ShowSpeed(Row row)
    {
        if (row.Graph == null) return;
        var t = NetworkHost.Instance.TrafficOf(row.Wifi, row.Wired);
        row.Graph.Data = t;
        row.Graph.InvalidateVisual();
        row.DownText.Text = NetworkHost.Rate(t == null ? 0 : t.DownRate);
        row.UpText.Text = NetworkHost.Rate(t == null ? 0 : t.UpRate);
    }

    void ShowValues(Row row)
    {
        var host = NetworkHost.Instance;
        string status, glyph, tip = null;
        if (row.Active)
        {
            var t = host.TrafficOf(row.Wifi, row.Wired);
            status = Locale.Format("network.connected", NetworkHost.Rate(t == null ? 0 : t.DownRate), NetworkHost.Rate(t == null ? 0 : t.UpRate));
        }
        else if (row.Wifi != null && host.Connecting == row.Wifi.Ssid) status = Locale.Get("network.connecting");
        else if (row.Wifi != null && row.Wifi.Saved) status = host.LastUsed(row.Wifi);
        else if (row.Wifi != null) status = NetworkHost.SecurityName(row.Wifi.Auth, row.Wifi.Cipher);
        else status = Locale.Get("network.disconnected");

        if (row.Wired != null) glyph = "\uE839";
        else
        {
            glyph = NetworkHost.WifiGlyph(row.Wifi.Signal);
            tip = Locale.Format("network.signal-tip", row.Wifi.Signal);
        }
        if (row.Icon.Text != glyph) row.Icon.Text = glyph;
        if (row.Status.Text != status) row.Status.Text = status;
        if (!Equals(ToolTip.GetTip(row.Area), tip)) ToolTip.SetTip(row.Area, tip);
        ShowSpeed(row);
    }

    protected override void LoadRows()
    {
        var availableHeight = screen.WorkHeight / scale - 100;
        var configured = scroll.Root.MaxHeight;
        if (double.IsNaN(configured)) configured = 520;
        scroll.Root.MaxHeight = Math.Max(200, Math.Min(configured, availableHeight));

        var host = NetworkHost.Instance;
        void Failed(string ssid, string why)
        {
            var key = "w:" + ssid;
            errors[key] = why;
            expanded = key;
            Refresh();
        }
        host.Changed += Refresh;
        host.Failed += Failed;
        Closed += delegate
        {
            host.Changed -= Refresh;
            host.Failed -= Failed;
        };
        host.SampleTraffic(true);
        host.Update();
        host.Scan();
        Poll(TimeSpan.FromSeconds(1), delegate
        {
            host.SampleTraffic();
            if (leaving || closing) return;
            foreach (var r in rows) ShowValues(r);
        });
        Poll(TimeSpan.FromSeconds(3), host.Update);
        Poll(TimeSpan.FromSeconds(10), host.Scan);
    }
}

class TrafficGraph : Control
{
    public NetworkHost.Traffic Data;
    public Color Down = Colors.DodgerBlue;
    public Color Up = Colors.Orange;
    public Color Lines = Colors.Gray;
    public Control DownSource;
    public Control UpSource;
    public Control LinesSource;

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        double top = 1024;
        if (Data != null)
        {
            foreach (var v in Data.Down) top = Math.Max(top, v);
            foreach (var v in Data.Up) top = Math.Max(top, v);
        }
        top = Nice(top);
        var down = ColorOf(DownSource, Down);
        var up = ColorOf(UpSource, Up);
        var lines = ColorOf(LinesSource, Lines);

        var grid = new Pen(new SolidColorBrush(Color.FromArgb(50, lines.R, lines.G, lines.B)), 1);
        for (var i = 0; i <= 4; i++)
        {
            var y = Math.Round(h * i / 4) + 0.5;
            dc.DrawLine(grid, new Point(0, y), new Point(w, y));
        }
        var label = new FormattedText(NetworkHost.Rate(top), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Normal, FontStretch.Normal), 10, new SolidColorBrush(Color.FromArgb(160, lines.R, lines.G, lines.B)));
        dc.DrawText(label, new Point(3, 2));

        if (Data == null) return;
        Plot(dc, Data.Down, down, top, w, h);
        Plot(dc, Data.Up, up, top, w, h);
    }

    static Color ColorOf(Control source, Color fallback)
    {
        if (source == null) return fallback;
        var brush = TextElement.GetForeground(source) as ISolidColorBrush;
        return brush == null ? fallback : brush.Color;
    }

    static void Plot(DrawingContext dc, List<double> values, Color color, double top, double w, double h)
    {
        if (values.Count < 2) return;
        var step = w / (NetworkHost.Traffic.Samples - 1);
        var start = w - (values.Count - 1) * step;
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var l = line.Open())
        using (var a = area.Open())
        {
            a.BeginFigure(new Point(start, h), true);
            for (var i = 0; i < values.Count; i++)
            {
                var p = new Point(start + i * step, h - Math.Min(1, values[i] / top) * (h - 1));
                if (i == 0) l.BeginFigure(p, false);
                else l.LineTo(p, true);
                a.LineTo(p, true);
            }
            a.LineTo(new Point(w, h), true);
            a.EndFigure(true);
            l.EndFigure(false);
        }
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(60, color.R, color.G, color.B)), null, area);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.5), line);
    }

    // Round the top label to 1, 2 or 5 times a power of 10 or 1024
    static double Nice(double value)
    {
        double unit = 1;
        while (value >= unit * 1024) unit *= 1024;
        var scaled = value / unit;
        foreach (var n in new double[] { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1024 })
            if (scaled <= n) return n * unit;
        return 1024 * unit;
    }
}
