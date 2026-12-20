using System;
using System.Collections.Generic;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace u5shell;

public class AudioMenu : TrayFlyoutWindow
{
    public static void OpenSettings() => u5shell.Launcher.Settings("sound");

    class Row
    {
        public Border Box;
        public Grid MuteArea;
        public AudioHost.Device Device;
        public AudioHost.Stream Stream;
        public AudioSlider Slider;
        public TextBlock Value;
        public IconView Glyph;
        public IconView Icon;

        public float Volume { get { return Device != null ? Device.Volume : Stream.Volume; } }
        public bool Muted { get { return Device != null ? Device.Muted : Stream.Muted; } }
    }

    readonly Section playbackDevices = new("audio.outputs");
    readonly Section recordingDevices = new("audio.inputs");
    readonly Section applications = new("common.applications");
    readonly Section recordingApps = new("audio.recording");
    readonly List<Row> rows = new();
    string shown;

    internal AudioMenu(ScreenInfo screen, ShellBox button) : base(screen, button, glass: true)
    {
        var scaling = screen.Scaling > 0 ? screen.Scaling : 1;
        MaxHeight = Math.Floor(screen.WorkHeight / scaling);

        // Share leftover space between the lists that need to scroll
        var sections = new WidgetRow(vertical: true);
        sections.Add(playbackDevices, RowMode.Shrink);
        sections.Add(recordingDevices, RowMode.Shrink);
        sections.Add(applications, RowMode.Shrink);
        sections.Add(recordingApps, RowMode.Shrink);
        BuildBody("audio", BuildHeader(), sections);
    }

    sealed class Section : DockPanel
    {
        const int MaxVisibleRows = 5;
        readonly Border heading;
        readonly UniformGrid items = new() { Columns = 1 };
        readonly ScrollArea scroll;

        public Controls Rows => items.Children;
        double RowHeight => Rows.Count == 0 ? 0 : items.DesiredSize.Height / Rows.Count;

        public Section(string title)
        {
            heading = Text(Locale.Get(title), "audio-section");
            SetDock(heading, Dock.Top);
            Children.Add(heading);
            scroll = new ScrollArea(items, "audio-scroll");
            Children.Add(scroll.Root);
            scroll.Root.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
            scroll.View.ScrollChanged += delegate { Snap(); };
        }

        protected override Size MeasureOverride(Size available)
        {
            var size = base.MeasureOverride(available);
            var height = RowHeight;
            var room = Math.Min(available.Height, size.Height) - heading.DesiredSize.Height;
            if (height <= 0 || room < height) return size;
            var count = Math.Min(MaxVisibleRows, Math.Floor(room / height));
            if (count >= Rows.Count) return size;
            return base.MeasureOverride(new Size(available.Width, heading.DesiredSize.Height + count * height));
        }

        void OnWheel(object sender, PointerWheelEventArgs e)
        {
            if (OverSlider(e.Source) || e.Delta.Y == 0) return;
            e.Handled = true;
            var view = scroll.View;
            var step = Math.Min(RowHeight, view.Viewport.Height);
            view.Offset = new Vector(0, view.Offset.Y - Math.Sign(e.Delta.Y) * step);
        }

        // Snap to a row after dragging the thumb or restoring the scroll position
        void Snap()
        {
            var view = scroll.View;
            var height = RowHeight;
            if (height <= 0 || view.Viewport.Height < height) return;
            var y = Math.Round(view.Offset.Y / height) * height;
            if (Math.Abs(y - view.Offset.Y) > 0.01) view.Offset = new Vector(0, y);
        }
    }

    Control BuildHeader()
    {
        var bar = new DockPanel();
        var glyph = StartList.GlyphText("\uE713");
        glyph.Classes.Add("audio-button-glyph");
        var settings = Button(glyph, Locale.Get("audio.settings"), delegate
        {
            Dismiss();
            OpenSettings();
        });
        DockPanel.SetDock(settings, Dock.Right);
        bar.Children.Add(settings);
        var title = new TextBlock();
        title.Text = Locale.Get("audio.volume");
        title.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(title);

        var box = new Border();
        box.Classes.Add("audio-header");
        box.Child = bar;
        return box;
    }

    Control Button(Control content, string tip, Action run)
    {
        var b = new ShellBox();
        b.Classes.Add("audio-button");
        b.Child = content;
        var area = new Grid();
        area.Background = ScrollArea.Touchable;
        area.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(area, tip);
        area.Children.Add(b);
        area.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            run();
        };
        return area;
    }

    static bool OverSlider(object source)
    {
        var v = source as Visual;
        while (v != null)
        {
            var c = v as Control;
            if (c != null)
            {
                var slider = c.Tag as AudioSlider;
                if (slider != null) return true;
            }
            v = v.GetVisualParent();
        }
        return false;
    }

    // Rebuild rows only when the device or app list changes
    void Refresh()
    {
        foreach (var r in rows)
            if (r.Slider.Dragging) return;

        var outputs = AudioHost.Instance.ActiveDevices(AudioHost.Output);
        var inputs = AudioHost.Instance.ActiveDevices(AudioHost.Input);
        var playing = AudioHost.Instance.Streams(AudioHost.Output);
        var recording = AudioHost.Instance.Streams(AudioHost.Input);

        var sb = new StringBuilder();
        foreach (var d in outputs) sb.Append(d.Id).Append(d.Default ? '*' : ' ').Append(d.Name).Append('|');
        foreach (var d in inputs) sb.Append(d.Id).Append(d.Default ? '*' : ' ').Append(d.Name).Append('|');
        foreach (var s in playing) sb.Append(s.Key).Append('>').Append(s.Controls.Count).Append('|');
        foreach (var s in recording) sb.Append(s.Key).Append('<').Append(s.Controls.Count).Append('|');

        if (sb.ToString() != shown)
        {
            shown = sb.ToString();
            Fill(outputs, inputs, playing, recording);
            return;
        }
        var i = 0;
        foreach (var d in outputs) rows[i++].Device = d;
        foreach (var d in inputs) rows[i++].Device = d;
        foreach (var s in playing) rows[i++].Stream = s;
        foreach (var s in recording) rows[i++].Stream = s;
        foreach (var r in rows) ShowValues(r);
    }

    internal void Fill(List<AudioHost.Device> outputs, List<AudioHost.Device> inputs, List<AudioHost.Stream> playing, List<AudioHost.Stream> recording)
    {
        rows.Clear();
        FillDevices(playbackDevices, outputs, "audio.no-outputs");
        FillDevices(recordingDevices, inputs, "audio.no-inputs");
        applications.Rows.Clear();
        foreach (var s in playing) AddRow(applications, null, s, false);
        if (playing.Count == 0) applications.Rows.Add(Text(Locale.Get("audio.no-apps"), "audio-empty"));
        recordingApps.IsVisible = recording.Count > 0;
        recordingApps.Rows.Clear();
        foreach (var s in recording) AddRow(recordingApps, null, s, false);

        Place();
    }

    void FillDevices(Section list, List<AudioHost.Device> devices, string empty)
    {
        list.Rows.Clear();
        foreach (var d in devices) AddRow(list, d, null, devices.Count > 1);
        if (devices.Count == 0) list.Rows.Add(Text(Locale.Get(empty), "audio-empty"));
    }

    static Border Text(string text, string cls)
    {
        var box = new Border { Child = new TextBlock { Text = text } };
        box.Classes.Add(cls);
        return box;
    }

    void AddRow(Section list, AudioHost.Device device, AudioHost.Stream stream, bool choice)
    {
        var row = new Row();
        row.Device = device;
        row.Stream = stream;
        var box = new Border();
        box.Classes.Add("audio-row");
        box.Classes.Add(device != null ? "device" : "app");
        if (device != null) box.Classes.Add(device.Flow == AudioHost.Output ? "output" : "input");
        if (device != null && device.Default) box.Classes.Add("default");
        row.Box = box;

        var picture = new Grid();
        picture.Classes.Add("audio-picture");
        row.Glyph = StartList.GlyphText("");
        row.Glyph.Classes.Add("audio-glyph");
        picture.Children.Add(row.Glyph);
        if (stream != null && stream.Icon != null)
        {
            row.Icon = new IconView();
            row.Icon.Classes.Add("audio-icon");
            row.Icon.Source = stream.Icon;
            picture.Children.Add(row.Icon);
        }
        var mute = new ShellBox();
        mute.Classes.Add("audio-button");
        mute.Classes.Add("audio-mute");
        mute.Child = picture;
        var muteArea = new Grid();
        muteArea.Background = ScrollArea.Touchable;
        muteArea.VerticalAlignment = VerticalAlignment.Center;
        muteArea.Children.Add(mute);
        muteArea.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (row.Device != null) AudioHost.Instance.SetMute(row.Device, !row.Device.Muted);
            else AudioHost.Instance.SetMute(row.Stream, !row.Stream.Muted);
            ShowValues(row);
        };
        row.MuteArea = muteArea;

        row.Value = new TextBlock();
        var value = new Border();
        value.Classes.Add("audio-value");
        value.Child = row.Value;

        var name = new TextBlock();
        name.Text = device != null ? device.Name : stream.Name;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        var label = new DockPanel();
        if (choice)
        {
            var radio = StartList.GlyphText(device.Default ? "\uECCB" : "\uECCA");
            radio.Classes.Add("audio-radio");
            label.Children.Add(radio);
        }
        label.Children.Add(name);
        var nameBox = new ShellBox();
        nameBox.Classes.Add("audio-name");
        nameBox.Child = label;
        var nameArea = new Grid();
        nameArea.Background = ScrollArea.Touchable;
        ToolTip.SetTip(nameArea, name.Text);
        nameArea.Children.Add(nameBox);
        if (choice)
        {
            nameBox.Classes.Add("choice");
            ToolTip.SetTip(nameArea, device.Default ? name.Text : Locale.Format("audio.make-default", name.Text));
            nameArea.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                AudioHost.Instance.SetDefault(row.Device);
                Refresh();
            };
        }

        var top = new DockPanel();
        DockPanel.SetDock(value, Dock.Right);
        top.Children.Add(value);
        top.Children.Add(nameArea);

        row.Slider = new AudioSlider();
        row.Slider.Changed += delegate(float level)
        {
            if (row.Device != null) AudioHost.Instance.SetVolume(row.Device, level);
            else AudioHost.Instance.SetVolume(row.Stream, level);
            // Moving the slider unmutes the device or app
            if (row.Muted && level > 0)
            {
                if (row.Device != null) AudioHost.Instance.SetMute(row.Device, false);
                else AudioHost.Instance.SetMute(row.Stream, false);
            }
            ShowValues(row);
        };

        var right = new StackPanel();
        right.Children.Add(top);
        right.Children.Add(row.Slider.Root);

        var content = new DockPanel();
        DockPanel.SetDock(muteArea, Dock.Left);
        content.Children.Add(muteArea);
        content.Children.Add(right);

        box.Child = content;
        rows.Add(row);
        list.Rows.Add(box);
        if (row.Muted) box.Classes.Add("muted");
        ToolTip.SetTip(muteArea, row.Muted ? Locale.Get("common.unmute") : Locale.Get("common.mute"));
        ShowValues(row);
    }

    void ShowValues(Row row)
    {
        var muted = row.Muted;
        if (muted != row.Box.Classes.Contains("muted"))
        {
            row.Box.Classes.Set("muted", muted);
            ToolTip.SetTip(row.MuteArea, muted ? Locale.Get("common.unmute") : Locale.Get("common.mute"));
        }
        row.Value.Text = Math.Round(row.Volume * 100) + "%";
        row.Slider.Value = row.Volume;

        string glyph;
        // Mic off, mic on, muted, playing
        if (row.Device != null && row.Device.Flow == AudioHost.Input) glyph = muted ? "\uEC54" : "\uE720";
        else if (row.Device != null) glyph = AudioIndicator.Glyph(row.Volume, muted);
        else glyph = muted ? "\uE74F" : "\uE767";
        row.Glyph.Text = glyph;
        // Show the mute glyph in place of the app icon
        if (row.Icon != null)
        {
            row.Icon.IsVisible = !muted;
            row.Glyph.IsVisible = muted;
        }
    }

    protected override void LoadRows()
    {
        Refresh();
        Poll(TimeSpan.FromMilliseconds(500), Refresh);
    }
}

class AudioSlider
{
    public Grid Root = new Grid();
    public event Action<float> Changed;
    public bool Dragging { get { return dragging; } }

    ShellBox track = new ShellBox();
    ShellBox fill = new ShellBox();
    Grid fillBox = new Grid();
    ShellBox thumb = new ShellBox();
    Border thumbBox = new Border();
    float value;
    bool dragging;

    public float Value
    {
        get { return value; }
        set
        {
            this.value = Math.Max(0, Math.Min(1, value));
            Lay();
        }
    }

    public AudioSlider()
    {
        track.Classes.Add("audio-slider");
        fill.Classes.Add("audio-slider-fill");
        thumb.Classes.Add("audio-slider-thumb");
        Root.Classes.Add("audio-slider-root");

        track.VerticalAlignment = VerticalAlignment.Center;
        fillBox.HorizontalAlignment = HorizontalAlignment.Left;
        fillBox.VerticalAlignment = VerticalAlignment.Center;
        fillBox.Children.Add(fill);
        thumbBox.Child = thumb;
        thumbBox.HorizontalAlignment = HorizontalAlignment.Left;
        thumbBox.VerticalAlignment = VerticalAlignment.Center;

        track.IsHitTestVisible = false;
        fillBox.IsHitTestVisible = false;
        fill.IsHitTestVisible = false;
        thumbBox.IsHitTestVisible = false;
        thumb.IsHitTestVisible = false;

        Root.Tag = this;
        Root.Background = ScrollArea.Touchable;
        Root.Children.Add(track);
        Root.Children.Add(fillBox);
        Root.Children.Add(thumbBox);

        Root.SizeChanged += delegate { Lay(); };
        thumbBox.SizeChanged += delegate { Lay(); };
        Root.PointerEntered += delegate { SetHover(true); };
        Root.PointerExited += delegate { if (!dragging) SetHover(false); };
        Root.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            dragging = true;
            e.Pointer.Capture(Root);
            SetHover(true);
            Drag(e.GetPosition(Root).X);
        };
        Root.PointerMoved += delegate(object sender, PointerEventArgs e)
        {
            if (dragging) Drag(e.GetPosition(Root).X);
        };
        Root.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            dragging = false;
            e.Pointer.Capture(null);
        };
        Root.PointerCaptureLost += delegate
        {
            dragging = false;
            SetHover(Root.IsPointerOver);
        };
        Root.PointerWheelChanged += delegate(object sender, PointerWheelEventArgs e)
        {
            e.Handled = true;
            Set((float)Math.Round(value * 100 + (e.Delta.Y > 0 ? 5 : -5)) / 100);
        };
    }

    void SetHover(bool hover)
    {
        track.SetPseudo(":pointerover", hover);
        fill.SetPseudo(":pointerover", hover);
        thumb.SetPseudo(":pointerover", hover);
    }

    // Use the thumb center for the slider value
    void Drag(double x)
    {
        var knob = thumbBox.Bounds.Width;
        var room = Root.Bounds.Width - knob;
        if (room > 0) Set((float)((x - knob / 2) / room));
    }

    void Set(float level)
    {
        level = (float)Math.Round(Math.Max(0, Math.Min(1, level)) * 100) / 100;
        if (level == value) return;
        Value = level;
        if (Changed != null) Changed(level);
    }

    void Lay()
    {
        var knob = thumbBox.Bounds.Width;
        var room = Math.Max(0, Root.Bounds.Width - knob);
        fillBox.Width = knob / 2 + room * value;
        thumbBox.Margin = new Thickness(room * value, 0, 0, 0);
    }
}
