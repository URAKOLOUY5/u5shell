using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace u5shell;

public enum RowMode
{
    Fixed,
    Shrink,
    Fill
}

public class WidgetRow : Panel
{
    public static readonly AttachedProperty<RowMode> ModeProperty = AvaloniaProperty.RegisterAttached<WidgetRow, Control, RowMode>("Mode", RowMode.Fixed);

    bool vertical;

    public WidgetRow(bool vertical)
    {
        this.vertical = vertical;
    }

    public void Add(Control child, RowMode mode)
    {
        Insert(Children.Count, child, mode);
    }

    public void Insert(int index, Control child, RowMode mode)
    {
        child.SetValue(ModeProperty, mode);
        Children.Insert(index, child);
    }

    static RowMode ModeOf(Control child)
    {
        return child.GetValue(ModeProperty);
    }

    double Length(Size s)
    {
        return vertical ? s.Height : s.Width;
    }

    double Across(Size s)
    {
        return vertical ? s.Width : s.Height;
    }

    Size Make(double length, double across)
    {
        return vertical ? new Size(across, length) : new Size(length, across);
    }

    protected override Size MeasureOverride(Size available)
    {
        var across = Across(available);
        var left = Length(available);
        var shrink = new List<Control>();
        var fills = 0;
        foreach (var child in Children)
        {
            var mode = ModeOf(child);
            if (mode == RowMode.Fill)
            {
                fills++;
                continue;
            }
            child.Measure(Make(double.PositiveInfinity, across));
            if (mode == RowMode.Shrink) shrink.Add(child);
            else left -= Length(child.DesiredSize);
        }

        var cap = Cap(shrink, Math.Max(0, left));
        foreach (var child in shrink)
        {
            if (Length(child.DesiredSize) > cap) child.Measure(Make(cap, across));
            left -= Length(child.DesiredSize);
        }

        double length = 0;
        double thickness = 0;
        foreach (var child in Children)
        {
            if (ModeOf(child) == RowMode.Fill) child.Measure(Make(Math.Max(0, left) / fills, across));
            length += Length(child.DesiredSize);
            thickness = Math.Max(thickness, Across(child.DesiredSize));
        }
        return Make(length, thickness);
    }

    double Cap(List<Control> children, double available)
    {
        var lengths = new List<double>();
        foreach (var child in children)
            lengths.Add(Length(child.DesiredSize));
        lengths.Sort();

        for (var i = 0; i < lengths.Count; i++)
        {
            var share = available / (lengths.Count - i);
            if (lengths[i] > share) return Math.Floor(share);
            available -= lengths[i];
        }
        return double.PositiveInfinity;
    }

    protected override Size ArrangeOverride(Size final)
    {
        var left = Length(final);
        var fills = 0;
        foreach (var child in Children)
        {
            if (ModeOf(child) == RowMode.Fill) fills++;
            else left -= Length(child.DesiredSize);
        }

        double pos = 0;
        foreach (var child in Children)
        {
            var length = ModeOf(child) == RowMode.Fill ? Math.Max(0, left) / fills : Length(child.DesiredSize);
            var origin = vertical ? new Point(0, pos) : new Point(pos, 0);
            child.Arrange(new Rect(origin, Make(length, Across(final))));
            pos += length;
        }
        return final;
    }
}