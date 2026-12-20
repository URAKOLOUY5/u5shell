using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace u5shell;

public class MediaBar
{
    class Button
    {
        public ShellBox Root;
        public IconView Glyph;
    }

    const string PreviousGlyph = "\uE892";
    const string NextGlyph = "\uE893";
    const string PlayGlyph = "\uE768";
    const string PauseGlyph = "\uE769";

    public ShellBox Root = new ShellBox();

    TextBlock track = new TextBlock();
    Button previous;
    Button toggle;
    Button next;
    MediaInfo media;

    public MediaBar()
    {
        Root.Classes.Add("media");
        previous = BuildButton(PreviousGlyph, delegate { media.Previous(); });
        toggle = BuildButton(PlayGlyph, delegate { media.Toggle(); });
        next = BuildButton(NextGlyph, delegate { media.Next(); });
        var buttons = new StackPanel();
        buttons.Orientation = Orientation.Horizontal;
        buttons.Children.Add(previous.Root);
        buttons.Children.Add(toggle.Root);
        buttons.Children.Add(next.Root);

        track.TextTrimming = TextTrimming.CharacterEllipsis;
        track.VerticalAlignment = VerticalAlignment.Center;
        var trackBox = new ShellBox();
        trackBox.Classes.Add("media-track");
        trackBox.Child = track;

        var content = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        content.Children.Add(buttons);
        content.Children.Add(trackBox);
        Root.Child = content;
    }

    Button BuildButton(string glyph, Action run)
    {
        var b = new Button();
        b.Glyph = new IconView();
        b.Glyph.Classes.Add("media-glyph");
        b.Glyph.Text = glyph;
        b.Root = new ShellBox();
        b.Root.Classes.Add("media-button");
        b.Root.Child = b.Glyph;
        b.Root.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            if (media != null && !b.Root.Classes.Contains("disabled")) run();
        };
        return b;
    }

    public void Show(MediaInfo m)
    {
        media = m;
        track.Text = m.Artist.Length > 0 ? m.Title + " \u2013 " + m.Artist : m.Title;
        toggle.Glyph.Text = m.Playing ? PauseGlyph : PlayGlyph;
        Enable(previous, m.CanPrevious);
        Enable(toggle, m.CanToggle);
        Enable(next, m.CanNext);
    }

    void Enable(Button b, bool on)
    {
        if (on) b.Root.Classes.Remove("disabled");
        else if (!b.Root.Classes.Contains("disabled")) b.Root.Classes.Add("disabled");
    }
}