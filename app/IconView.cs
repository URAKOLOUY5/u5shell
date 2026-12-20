using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace u5shell;

public class IconView : Control
{
    static readonly FontFamily Font = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol");

    static readonly Dictionary<string, string> Names = new Dictionary<string, string>
    {
        { "\uE74F", "audio-volume-muted" }, { "\uE992", "audio-volume-muted" }, { "\uE993", "audio-volume-low" },
        { "\uE994", "audio-volume-medium" }, { "\uE995", "audio-volume-high" }, { "\uE767", "audio-volume-high" },
        { "\uE720", "microphone-sensitivity-high" }, { "\uEC54", "microphone-sensitivity-muted" }, { "\uE713", "configure" },
        { "\uECCB", "radio-on" }, { "\uECCA", "radio-off" },
        { "\uE7E7", "notifications" }, { "\uEA8F", "notifications-disabled" }, { "\uE708", "system-suspend" },
        { "\uE72E", "system-lock-screen" }, { "\uE748", "system-switch-user" }, { "\uF3B1", "system-log-out" }, { "\uE823", "system-suspend-hibernate" },
        { "\uE81C", "document-open-recent" }, { "\uE777", "system-reboot" }, { "\uE7E8", "system-shutdown" },
        { "\uE892", "media-skip-backward" }, { "\uE893", "media-skip-forward" }, { "\uE768", "media-playback-start" },
        { "\uE769", "media-playback-pause" },
        { "\uE70D", "arrow-down" }, { "\uE70E", "arrow-up" }, { "\uE76C", "arrow-right" },
        // Clipboard icons
        { "\uE894", "edit-clear-history" }, { "\uE74D", "edit-delete" }, { "\uE735", "starred" },
        { "\uE734", "non-starred" }, { "\uE77F", "edit-paste" }, { "\uE783", "edit-none" },
        { "\u2715", "window-close" }, { "\uE721", "edit-find" }, { "\uE8B7", "folder" }, { "\uE774", "internet-web-browser" },
        { "\uE756", "system-run" },
        // Wi-Fi strength, limited access, Ethernet and offline icons
        { "\uE701", "network-wireless-signal-excellent" }, { "\uE874", "network-wireless-signal-good" },
        { "\uE873", "network-wireless-signal-ok" }, { "\uE872", "network-wireless-signal-weak" },
        { "\uEB63", "network-wireless-100-limited" }, { "\uEB5E", "network-wireless-disconnected" },
        { "\uE839", "network-wired" }, { "\uEB56", "network-wired-no-route" }, { "\uEB55", "network-wired-disconnected" },
        { "\uF384", "network-offline" }, { "\uE709", "network-flightmode-on" }, { "\uE72C", "view-refresh" },
        { "\uE7B3", "view-hidden" },
    };

    public static readonly StyledProperty<IImage> SourceProperty = AvaloniaProperty.Register<IconView, IImage>("Source");
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<IconView, string>("Text", "");

    Action changed;

    public string FallbackFile;

    static IconView()
    {
        AffectsMeasure<IconView>(TextElement.FontSizeProperty);
        AffectsRender<IconView>(SourceProperty, TextProperty, TextElement.FontSizeProperty, TextElement.ForegroundProperty);
    }

    public IconView()
    {
        UseLayoutRounding = true;
        changed = InvalidateVisual;
        AttachedToVisualTree += delegate
        {
            IconTheme.Changed -= changed;
            IconTheme.Changed += changed;
            InvalidateVisual();
        };
        DetachedFromVisualTree += delegate { IconTheme.Changed -= changed; };
    }

    public static IconView Glyph(string character)
    {
        var view = new IconView();
        view.Text = character;
        view.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        view.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        return view;
    }

    public IImage Source
    {
        get { return GetValue(SourceProperty); }
        set { SetValue(SourceProperty, value); }
    }

    public string Text
    {
        get { return GetValue(TextProperty); }
        set { SetValue(TextProperty, value); }
    }

    double FontSize
    {
        get { return TextElement.GetFontSize(this); }
    }

    double Box
    {
        get
        {
            if (!double.IsNaN(Width) && !double.IsNaN(Height)) return Math.Min(Width, Height);
            if (!double.IsNaN(Width)) return Width;
            if (!double.IsNaN(Height)) return Height;
            return FontSize;
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        var box = Math.Ceiling(Box);
        return new Size(box, box);
    }

    public override void Render(DrawingContext dc)
    {
        double scale = 1;
        var top = TopLevel.GetTopLevel(this);
        if (top != null) scale = top.RenderScaling;
        var side = Math.Min(Box, Math.Min(Bounds.Width, Bounds.Height));
        if (side <= 0 || !double.IsFinite(side)) return;
        var pixels = (int)Math.Round(side * scale);

        if (Source != null)
        {
            Put(dc, Source, side, scale);
            return;
        }

        var glyph = Text;
        var name = glyph?.Length == 1 ? Names.GetValueOrDefault(glyph) : glyph;
        var size = (int)Math.Round(side);
        var file = IconTheme.Find(name, size, scale);
        if (name?.StartsWith("folder-", StringComparison.Ordinal) == true)
        {
            glyph = "\uE8B7";
            file ??= IconTheme.Find("folder", size, scale);
        }
        file ??= FallbackFile;
        if (file != null)
        {
            var brush = TextElement.GetForeground(this) as ISolidColorBrush;
            var picture = IconTheme.Draw(file, pixels, brush == null ? Colors.White : brush.Color);
            if (picture != null)
            {
                Put(dc, picture, pixels / scale, scale);
                return;
            }
        }

        if (glyph?.Length == 1)
        {
            var foreground = TextElement.GetForeground(this) ?? Brushes.White;
            var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Font, FontStyle.Normal, Avalonia.Media.FontWeight.Normal, FontStretch.Normal), side, foreground);
            dc.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (Bounds.Height - text.Height) / 2));
        }
    }

    void Put(DrawingContext dc, IImage picture, double side, double scale)
    {
        var x = Math.Round((Bounds.Width - side) / 2 * scale) / scale;
        var y = Math.Round((Bounds.Height - side) / 2 * scale) / scale;
        dc.DrawImage(picture, new Rect(x, y, side, side));
    }
}
