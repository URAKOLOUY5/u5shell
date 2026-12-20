using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace u5shell;

public static class CssProperties
{
    public static readonly AttachedProperty<double> BorderTopWidthProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssBorderTopWidth", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> BorderRightWidthProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssBorderRightWidth", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> BorderBottomWidthProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssBorderBottomWidth", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> BorderLeftWidthProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssBorderLeftWidth", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> RadiusTopLeftProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssRadiusTopLeft", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> RadiusTopRightProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssRadiusTopRight", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> RadiusBottomRightProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssRadiusBottomRight", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> RadiusBottomLeftProperty = AvaloniaProperty.RegisterAttached<Border, double>("CssRadiusBottomLeft", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> PadTopProperty = AvaloniaProperty.RegisterAttached<Decorator, double>("CssPadTop", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> PadRightProperty = AvaloniaProperty.RegisterAttached<Decorator, double>("CssPadRight", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> PadBottomProperty = AvaloniaProperty.RegisterAttached<Decorator, double>("CssPadBottom", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> PadLeftProperty = AvaloniaProperty.RegisterAttached<Decorator, double>("CssPadLeft", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> WidthPercentProperty = AvaloniaProperty.RegisterAttached<Layoutable, double>("CssWidthPercent", typeof(CssProperties), double.NaN);
    public static readonly AttachedProperty<double> HeightPercentProperty = AvaloniaProperty.RegisterAttached<Layoutable, double>("CssHeightPercent", typeof(CssProperties), double.NaN);
    public static readonly AttachedProperty<double> MarTopProperty = AvaloniaProperty.RegisterAttached<Layoutable, double>("CssMarTop", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> MarRightProperty = AvaloniaProperty.RegisterAttached<Layoutable, double>("CssMarRight", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> MarBottomProperty = AvaloniaProperty.RegisterAttached<Layoutable, double>("CssMarBottom", typeof(CssProperties), 0);
    public static readonly AttachedProperty<double> MarLeftProperty = AvaloniaProperty.RegisterAttached<Layoutable, double>("CssMarLeft", typeof(CssProperties), 0);

    static CssProperties()
    {
        BorderTopWidthProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncBorder(b); });
        BorderRightWidthProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncBorder(b); });
        BorderBottomWidthProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncBorder(b); });
        BorderLeftWidthProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncBorder(b); });
        RadiusTopLeftProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncRadius(b); });
        RadiusTopRightProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncRadius(b); });
        RadiusBottomRightProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncRadius(b); });
        RadiusBottomLeftProperty.Changed.AddClassHandler<Border>(delegate(Border b, AvaloniaPropertyChangedEventArgs e) { SyncRadius(b); });
        PadTopProperty.Changed.AddClassHandler<Decorator>(delegate(Decorator d, AvaloniaPropertyChangedEventArgs e) { SyncPad(d); });
        PadRightProperty.Changed.AddClassHandler<Decorator>(delegate(Decorator d, AvaloniaPropertyChangedEventArgs e) { SyncPad(d); });
        PadBottomProperty.Changed.AddClassHandler<Decorator>(delegate(Decorator d, AvaloniaPropertyChangedEventArgs e) { SyncPad(d); });
        PadLeftProperty.Changed.AddClassHandler<Decorator>(delegate(Decorator d, AvaloniaPropertyChangedEventArgs e) { SyncPad(d); });
        MarTopProperty.Changed.AddClassHandler<Layoutable>(delegate(Layoutable l, AvaloniaPropertyChangedEventArgs e) { SyncMar(l); });
        MarRightProperty.Changed.AddClassHandler<Layoutable>(delegate(Layoutable l, AvaloniaPropertyChangedEventArgs e) { SyncMar(l); });
        MarBottomProperty.Changed.AddClassHandler<Layoutable>(delegate(Layoutable l, AvaloniaPropertyChangedEventArgs e) { SyncMar(l); });
        MarLeftProperty.Changed.AddClassHandler<Layoutable>(delegate(Layoutable l, AvaloniaPropertyChangedEventArgs e) { SyncMar(l); });
    }
    static void SyncBorder(Border b)
    {
        b.BorderThickness = new Thickness(b.GetValue(BorderLeftWidthProperty), b.GetValue(BorderTopWidthProperty), b.GetValue(BorderRightWidthProperty), b.GetValue(BorderBottomWidthProperty));
    }
    static void SyncRadius(Border b)
    {
        b.CornerRadius = new CornerRadius(b.GetValue(RadiusTopLeftProperty), b.GetValue(RadiusTopRightProperty), b.GetValue(RadiusBottomRightProperty), b.GetValue(RadiusBottomLeftProperty));
    }
    static void SyncPad(Decorator d)
    {
        d.Padding = new Thickness(d.GetValue(PadLeftProperty), d.GetValue(PadTopProperty), d.GetValue(PadRightProperty), d.GetValue(PadBottomProperty));
    }
    static void SyncMar(Layoutable l)
    {
        l.Margin = new Thickness(l.GetValue(MarLeftProperty), l.GetValue(MarTopProperty), l.GetValue(MarRightProperty), l.GetValue(MarBottomProperty));
    }
}