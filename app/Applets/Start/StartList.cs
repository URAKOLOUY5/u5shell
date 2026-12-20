using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace u5shell;

public class StartRow
{
    public string Text = "";
    public string Tip;
    public IImage Icon;
    public string Glyph;
    public Action Run;
    public Func<List<StartRow>> Children;
    public AppEntry App;
    public bool Passive;
    public Func<StartRow, Control> View;
    public Action Restyled;

    public ShellBox Root;

    public static StartRow Line()
    {
        var r = new StartRow();
        r.Passive = true;
        return r;
    }

    public static StartRow Title(string text)
    {
        var r = Line();
        r.Text = text;
        return r;
    }

    public static StartRow Group(string name, string glyph, Func<List<StartRow>> children)
    {
        var r = new StartRow();
        r.Text = name;
        r.Glyph = glyph;
        r.Children = children;
        return r;
    }

    public static StartRow Of(AppEntry app)
    {
        var r = new StartRow();
        r.Text = app.Name;
        r.Icon = app.Icon;
        r.App = app;
        r.Run = app.Open;
        r.Tip = app.Target.Length > 0 ? app.Target : null;
        return r;
    }

    public static StartRow Of(RecentFile file)
    {
        var r = new StartRow();
        r.Text = file.Name;
        r.Icon = file.Icon;
        r.Tip = file.Path;
        r.Run = delegate { Launcher.Open(file.Path, "", System.IO.Path.GetDirectoryName(file.Path), false); };
        return r;
    }
}

public class StartList
{
    public Grid Root;
    public List<StartRow> Rows = new List<StartRow>();
    public int Selected = -1;
    public event Action<StartRow> Hovered;
    public event Action<StartRow> Clicked;
    public event Action<StartRow> RightClicked;

    public Func<bool> Inert;

    ScrollArea area;
    StackPanel stack = new StackPanel();
    Point lastMouse = new Point(double.NaN, 0);

    public StartList(params string[] classes)
    {
        area = new ScrollArea(stack, "start-scroll");
        Root = area.Root;
        foreach (var name in classes)
            if (!string.IsNullOrEmpty(name)) Root.Classes.Add(name);
    }

    public StartRow Current
    {
        get { return Selected >= 0 && Selected < Rows.Count ? Rows[Selected] : null; }
    }

    public ScrollViewer Scroll
    {
        get { return area.View; }
    }

    public void Append(List<StartRow> rows)
    {
        foreach (var row in rows)
        {
            Rows.Add(row);
            stack.Children.Add(Build(row));
        }
    }

    public void Fill(List<StartRow> rows)
    {
        Rows = rows;
        Selected = -1;
        stack.Children.Clear();
        foreach (var row in rows)
            stack.Children.Add(Build(row));
        area.View.Offset = new Vector(0, 0);
    }

    public static IconView GlyphText(string glyph)
    {
        return IconView.Glyph(glyph);
    }

    Control Build(StartRow row)
    {
        row.Root = new ShellBox();
        if (row.Passive)
        {
            row.Root.Classes.Add(row.Text.Length > 0 ? "start-title" : "start-separator");
            if (row.Text.Length > 0)
            {
                var title = new TextBlock();
                title.Text = row.Text;
                row.Root.Child = title;
            }
            return row.Root;
        }

        row.Root.Classes.Add("start-item");
        if (row.View != null)
        {
            row.Restyled = null;
            row.Root.Child = row.View(row);
            return Wire(row);
        }
        var iconBox = new Border();
        iconBox.Classes.Add("start-item-icon");
        if (row.Glyph != null) iconBox.Child = GlyphText(row.Glyph);
        else
        {
            var image = new IconView();
            image.Classes.Add("start-item-image");
            image.Source = row.Icon;
            iconBox.Child = image;
        }

        var content = new DockPanel();
        content.Children.Add(iconBox);
        if (row.Children != null)
        {
            var arrow = GlyphText("\uE76C");
            arrow.Classes.Add("start-item-arrow");
            DockPanel.SetDock(arrow, Dock.Right);
            content.Children.Add(arrow);
        }
        var text = new TextBlock();
        text.Text = row.Text;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(text);
        row.Root.Child = content;
        return Wire(row);
    }

    Control Wire(StartRow row)
    {
        ToolTip.SetTip(row.Root, row.Tip);
        if (row.Restyled != null) row.Restyled();

        row.Root.PointerMoved += delegate(object sender, PointerEventArgs e)
        {
            if (Inert != null && Inert()) return;
            var p = Native.CursorPosition();
            var now = new Point(p.X, p.Y);
            var dx = now.X - lastMouse.X;
            var dy = now.Y - lastMouse.Y;
            var moved = double.IsNaN(lastMouse.X) || dx * dx + dy * dy > 1;
            lastMouse = now;
            if (moved && Hovered != null) Hovered(row);
        };
        row.Root.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) { if (Clicked != null) Clicked(row); }
            else if (e.InitialPressMouseButton == MouseButton.Right) { if (RightClicked != null) RightClicked(row); }
        };
        return row.Root;
    }

    public void RestMouse()
    {
        var p = Native.CursorPosition();
        lastMouse = new Point(p.X, p.Y);
    }

    public void HoverAtMouse()
    {
        foreach (var row in Rows)
        {
            if (row.Passive || row.Root == null || !row.Root.IsPointerOver) continue;
            if (Hovered != null) Hovered(row);
            return;
        }
    }

    public void Mark(string name)
    {
        if (Root.Classes.Contains(name)) return;
        Root.Classes.Add(name);
        foreach (var row in Rows)
            if (row.Restyled != null) row.Restyled();
    }

    public void Reset()
    {
        Select(null, false);
        area.View.Offset = new Vector(0, 0);
    }

    public void Select(StartRow row, bool show)
    {
        var index = Rows.IndexOf(row);
        if (index != Selected)
        {
            var old = Current;
            Selected = index;
            if (old != null)
            {
                old.Root.Classes.Set("selected", false);
                if (old.Restyled != null) old.Restyled();
            }
            if (Current != null)
            {
                Current.Root.Classes.Set("selected", true);
                if (Current.Restyled != null) Current.Restyled();
            }
        }
        if (show && Current != null) Current.Root.BringIntoView();
    }

    public void Step(int delta)
    {
        if (!Rows.Exists(delegate(StartRow r) { return !r.Passive; })) return;
        var i = Selected < 0 && delta < 0 ? 0 : Selected;
        do i = (i + delta + Rows.Count) % Rows.Count;
        while (Rows[i].Passive);
        Select(Rows[i], true);
    }
}