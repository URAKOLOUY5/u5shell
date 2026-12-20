using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace u5shell;

public class AudioIndicator : TrayIndicator
{
    const float Step = 0.05f;

    DispatcherTimer timer;
    AudioHost.Device device;
    int ticks;

    public AudioIndicator(ScreenInfo screen, string edge, int gap) : base("audio", screen, edge, gap)
    {
        if (AudioHost.Instance.Log == null) AudioHost.Instance.Log = TaskHost.Instance.Log;

        // Fix the width so changing the volume icon doesn't shift the tray
        box.Bind(Layoutable.WidthProperty, box.GetObservable(TextElement.FontSizeProperty));
        box.Bind(Layoutable.HeightProperty, box.GetObservable(TextElement.FontSizeProperty));
        button.PointerWheelChanged += delegate(object sender, PointerWheelEventArgs e)
        {
            e.Handled = true;
            Change(e.Delta.Y > 0 ? Step : -Step);
        };

        // Volume can change outside the shell
        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.Tick += delegate { Refresh(); };
        timer.Start();
        Refresh();
    }

    void Change(float by)
    {
        device = AudioHost.Instance.DefaultDevice(AudioHost.Output);
        if (device == null) return;
        // Round to 5% steps. Raising the volume also unmutes
        var level = (float)Math.Round((device.Volume + by) * 100) / 100;
        AudioHost.Instance.SetVolume(device, level);
        if (by > 0 && device.Muted) AudioHost.Instance.SetMute(device, false);
        Show();
    }

    void Mute()
    {
        device = AudioHost.Instance.DefaultDevice(AudioHost.Output);
        if (device == null) return;
        AudioHost.Instance.SetMute(device, !device.Muted);
        Show();
    }

    protected override TrayFlyoutWindow CreateMenu() => new AudioMenu(screen, button);
    protected override void MiddleClick() => Mute();

    protected override List<MenuEntry> ContextEntries()
    {
        var entries = new List<MenuEntry>();
        entries.Add(new MenuEntry(device != null && device.Muted ? Locale.Get("common.unmute") : Locale.Get("common.mute"), Mute, device != null && device.Muted ? "audio-volume-high" : "audio-volume-muted"));
        entries.Add(MenuEntry.Line());
        entries.Add(new MenuEntry(Locale.Get("audio.settings"), AudioMenu.OpenSettings, "configure"));
        return entries;
    }

    public static string Glyph(float volume, bool muted)
    {
        // Segoe Fluent glyphs for mute and levels 0-3
        if (muted) return "\uE74F";
        var percent = (int)Math.Round(volume * 100);
        if (percent == 0) return "\uE992";
        if (percent <= 33) return "\uE993";
        if (percent <= 66) return "\uE994";
        return "\uE995";
    }

    void Refresh()
    {
        if (device == null || ++ticks % 5 == 0 || !AudioHost.RefreshVolume(device))
            device = AudioHost.Instance.DefaultDevice(AudioHost.Output);
        Show();
    }

    void Show()
    {
        var muted = device == null || device.Muted;
        var now = Glyph(device == null ? 0 : device.Volume, muted);
        if (glyph.Text != now) glyph.Text = now;
        var tip = Locale.Get("audio.no-device");
        if (device != null) tip = device.Name + ": " + (device.Muted ? Locale.Get("audio.muted") : Math.Round(device.Volume * 100) + "%");
        var oldTip = ToolTip.GetTip(button) as string;
        if (!tip.Equals(oldTip)) ToolTip.SetTip(button, tip);
        if (muted == button.Classes.Contains("muted")) return;
        button.Classes.Set("muted", muted);
    }

    public override void Dispose()
    {
        timer.Stop();
        base.Dispose();
    }
}