using System.Collections.Generic;
using Avalonia.Controls;

namespace u5shell;

public class NetworkIndicator : TrayIndicator
{
    public NetworkIndicator(ScreenInfo screen, string edge, int gap) : base("network", screen, edge, gap)
    {
        if (NetworkHost.Instance.Log == null) NetworkHost.Instance.Log = TaskHost.Instance.Log;

        button.Background = ScrollArea.Touchable;
        NetworkHost.Instance.Changed += Show;
        NetworkHost.Instance.Update();
    }

    protected override TrayFlyoutWindow CreateMenu() => new NetworkMenu(screen, button);

    protected override List<MenuEntry> ContextEntries()
    {
        var host = NetworkHost.Instance;
        var entries = new List<MenuEntry>();
        if (host.WifiPresent)
        {
            var on = host.WifiOn;
            entries.Add(new MenuEntry(on ? Locale.Get("network.wifi-off") : Locale.Get("network.wifi-on"), delegate { host.SetWifi(!on); },
                on ? "network-wireless-disconnected" : "network-wireless-signal-excellent"));
            entries.Add(MenuEntry.Line());
        }
        entries.Add(new MenuEntry(Locale.Get("network.settings"), NetworkMenu.OpenSettings, "configure"));
        return entries;
    }

    void Show()
    {
        var host = NetworkHost.Instance;
        var s = host.Current;
        var now = NetworkHost.Glyph(s, host.WifiOn);
        if (glyph.Text != now) glyph.Text = now;

        string tip;
        if (s.Kind == NetworkHost.Kind.None) tip = host.WifiPresent && !host.WifiOn ? Locale.Get("network.off") : Locale.Get("network.offline");
        else
        {
            tip = s.Kind == NetworkHost.Kind.Wifi ? Locale.Format("network.wifi", s.Name, s.Signal) : Locale.Format("network.wired", s.Name);
            if (s.Reach != NetworkHost.Reach.Internet) tip += "\n" + Locale.Get("network.no-internet");
        }
        if (!Equals(ToolTip.GetTip(button), tip)) ToolTip.SetTip(button, tip);

        Toggle("wifi", s.Kind == NetworkHost.Kind.Wifi);
        Toggle("wired", s.Kind == NetworkHost.Kind.Wired);
        Toggle("offline", s.Kind == NetworkHost.Kind.None);
        Toggle("limited", s.Kind != NetworkHost.Kind.None && s.Reach != NetworkHost.Reach.Internet);
    }

    bool Toggle(string cls, bool on)
    {
        if (on == button.Classes.Contains(cls)) return false;
        if (on) button.Classes.Add(cls);
        else button.Classes.Remove(cls);
        return true;
    }

    public override void Dispose()
    {
        NetworkHost.Instance.Changed -= Show;
        base.Dispose();
    }
}