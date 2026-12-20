using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public class ClipboardPopup : SearchPopup
{
    [DllImport("user32.dll")]
    static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    const string ClearGlyph = "";
    const string ConfigureGlyph = "";
    const string DeleteGlyph = "";
    const string StarGlyph = "";
    const string StarredGlyph = "";
    const string EmptyGlyph = "";
    const string NoMatchGlyph = "";
    // Load another page as the user scrolls
    const int Page = 8;

    List<ClipEntry> found = new List<ClipEntry>();
    int shown;
    bool filling;
    bool starredOnly;
    Dictionary<StartRow, ClipEntry> rows = new Dictionary<StartRow, ClipEntry>();
    Dictionary<string, IImage> thumbs = new Dictionary<string, IImage>();

    ShellBox clearButton;
    Control tabs;
    ShellBox allTab, starredTab;
    // Confirm before clearing history
    ShellBox question;
    // Empty list placeholder
    ShellBox placeholder = new ShellBox();

    protected override string Section { get { return "clipboard"; } }
    // Inherit the runner's styles
    protected override string[] Classes { get { return classes; } }
    static readonly string[] classes = { "runner", "clipboard" };
    protected override string Hint { get { return Locale.Get("common.search"); } }
    protected override string DefaultPosition { get { return "cursor"; } }
    protected override bool FieldFollows { get { return false; } }

    protected override int CaretTimeout => 32;
    bool dirty;

    protected override void Reset()
    {
        question.IsVisible = false;
        if (starredOnly || search.Text.Length != 0 || shown > Page * 2)
        {
            starredOnly = false;
            search.Text = "";
            dirty = true;
        }
        else
        {
            list.Reset();
            list.Step(1);
        }
    }

    protected override void BeforeShow()
    {
        if (!dirty) return;
        dirty = false;
        thumbs.Clear();
        Fill();
    }

    public static void Toggle()
    {
        Toggle<ClipboardPopup>(reuse: ClipboardHistory.Recording);
    }

    protected override void Opened()
    {
        list.Scroll.ScrollChanged += OnScroll;
        ClipboardHistory.Changed += Refresh;
        Fill();
    }

    protected override void Removed()
    {
        list.Scroll.ScrollChanged -= OnScroll;
        ClipboardHistory.Changed -= Refresh;
    }

    protected override Control BuildHeader(Control searchField)
    {
        var header = new StackPanel();

        var top = new DockPanel();
        var configure = Button("clip-button", Icon(ConfigureGlyph, "clip-button-icon"), Locale.Get("clipboard.configure"), delegate
        {
            Leave();
            Launcher.Open(ConfigFiles.Config, "", "", false);
        });
        DockPanel.SetDock(configure, Dock.Right);
        top.Children.Add(configure);
        clearButton = Button("clip-button", Icon(ClearGlyph, "clip-button-icon"), Locale.Get("clipboard.clear"), delegate { Ask(true); });
        DockPanel.SetDock(clearButton, Dock.Right);
        top.Children.Add(clearButton);
        top.Children.Add(searchField);
        header.Children.Add(top);

        var two = new Grid();
        two.ColumnDefinitions.Add(new ColumnDefinition());
        two.ColumnDefinitions.Add(new ColumnDefinition());
        allTab = Button("clip-tab", Label(Locale.Get("clipboard.all")), null, delegate { ShowTab(false); });
        starredTab = Button("clip-tab", Label(Locale.Get("clipboard.starred")), null, delegate { ShowTab(true); });
        Grid.SetColumn(starredTab, 1);
        two.Children.Add(allTab);
        two.Children.Add(starredTab);
        tabs = two;
        header.Children.Add(two);

        header.Children.Add(BuildQuestion());
        return header;
    }

    ShellBox BuildQuestion()
    {
        question = new ShellBox();
        question.Classes.Add("clip-message");
        var content = new StackPanel();
        var text = new TextBlock();
        text.Text = Locale.Get("clipboard.confirm");
        text.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(text);
        var buttons = new StackPanel();
        buttons.Orientation = Orientation.Horizontal;
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(Button("clip-answer", Label(Locale.Get("clipboard.clear")), null, delegate
        {
            Ask(false);
            ClipboardHistory.Clear();
        }));
        buttons.Children.Add(Button("clip-answer", Label(Locale.Get("common.cancel")), null, delegate { Ask(false); }));
        content.Children.Add(buttons);
        question.Child = content;
        question.IsVisible = false;
        return question;
    }

    void Ask(bool on)
    {
        question.IsVisible = on;
    }

    static TextBlock Label(string text)
    {
        var label = new TextBlock();
        label.Text = text;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }

    static IconView Icon(string glyph, string cls)
    {
        var icon = IconView.Glyph(glyph);
        icon.Classes.Add(cls);
        return icon;
    }

    ShellBox Button(string name, Control content, string tip, Action run)
    {
        var button = new ShellBox();
        button.Classes.Add(name);
        button.Child = content;
        if (tip != null) ToolTip.SetTip(button, tip);
        // Don't trigger the row click too
        button.PointerReleased += delegate(object sender, PointerReleasedEventArgs a)
        {
            if (a.InitialPressMouseButton != MouseButton.Left) return;
            a.Handled = true;
            run();
        };
        return button;
    }

    protected override Control BuildBody(Control results)
    {
        var body = new Grid();
        body.Children.Add(results);
        placeholder.Classes.Add("clip-empty");
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Top;
        body.Children.Add(placeholder);
        return body;
    }

    void ShowTab(bool starred)
    {
        starredOnly = starred;
        Fill();
    }

    // Update tabs, buttons and the empty state together
    void Update(string words)
    {
        var starred = ClipboardHistory.Entries.Exists(delegate(ClipEntry e) { return e.Starred; });
        clearButton.IsVisible = ClipboardHistory.Entries.Count > 0;
        tabs.IsVisible = starred;
        if (!starred) starredOnly = false;
        Mark(allTab, !starredOnly);
        Mark(starredTab, starredOnly);
    }

    void Empty(string words)
    {
        placeholder.IsVisible = found.Count == 0;
        if (found.Count > 0) return;
        var content = new StackPanel();
        content.HorizontalAlignment = HorizontalAlignment.Center;
        var icon = IconView.Glyph(words.Length > 0 ? NoMatchGlyph : EmptyGlyph);
        icon.Classes.Add("clip-empty-icon");
        content.Children.Add(icon);
        var text = words.Length > 0 ? Locale.Get("common.no-matches") : ClipboardHistory.Recording ? Locale.Get("clipboard.empty") : Locale.Get("clipboard.disabled");
        content.Children.Add(Label(text));
        placeholder.Child = content;
    }

    void Mark(ShellBox tab, bool selected)
    {
        tab.Classes.Set("selected", selected);
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        if (closed || filling || shown >= found.Count) return;
        var scroll = list.Scroll;
        if (scroll.Viewport.Height <= 0) return;
        if (scroll.Extent.Height <= scroll.Viewport.Height ||
            (e.OffsetDelta.Y > 0 && scroll.ScrollBarMaximum.Y - scroll.Offset.Y < 200))
            More();
    }

    protected override void Fill()
    {
        var words = search.Text.Trim();
        Update(words);
        found = ClipboardHistory.Entries.FindAll(delegate(ClipEntry e) { return Matches(e, words) && (!starredOnly || e.Starred); });
        Empty(words);

        filling = true;
        rows.Clear();
        shown = 0;
        list.Fill(Next());
        list.Step(1);
        filling = false;
    }

    //  Keep the selection in place when history changes
    void Refresh()
    {
        if (!IsOpen)
        {
            dirty = true;
            return;
        }
        var at = list.Selected;
        var offset = list.Scroll.Offset.Y;
        list.RestMouse();
        Fill();
        while (list.Rows.Count <= at && shown < found.Count) More();
        list.Scroll.UpdateLayout();
        list.Scroll.Offset = new Vector(list.Scroll.Offset.X, offset);
        var i = Math.Min(at, list.Rows.Count - 1);
        if (i >= 0) list.Select(list.Rows[i], true);
    }

    List<StartRow> Next()
    {
        var next = new List<StartRow>();
        for (var end = Math.Min(found.Count, shown + Page); shown < end; shown++)
        {
            var row = Row(found[shown]);
            rows[row] = found[shown];
            next.Add(row);
        }
        return next;
    }

    void More()
    {
        if (!filling && shown < found.Count) list.Append(Next());
    }

    static bool Matches(ClipEntry e, string words)
    {
        if (words.Length == 0) return true;
        var where = e.Text + "\n" + e.App + (e.Kind == ClipKind.Image ? "\n" + Locale.Get("clipboard.images") : e.Kind == ClipKind.Files ? "\n" + Locale.Get("clipboard.files") : "");
        foreach (var word in words.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (where.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
        return true;
    }

    StartRow Row(ClipEntry e)
    {
        var row = new StartRow();
        // Show source and time in the tooltip
        row.Tip = e.Time.ToString("f", CultureInfo.CurrentCulture) + (e.App.Length > 0 ? "\n" + e.App : "")
                                                                   + (e.Kind == ClipKind.Image ? "\n" + e.Width + " × " + e.Height : "");
        row.View = delegate(StartRow r) { return View(r, e); };
        return row;
    }

    Control View(StartRow row, ClipEntry e)
    {
        var layers = new Grid();

        Control content;
        if (e.Kind == ClipKind.Image) content = Picture(e);
        else if (e.Kind == ClipKind.Files) content = Files(row, e);
        else content = Words(Preview(e.Text));
        content.Classes.Add("clip-content");
        if (e.Starred) content.Classes.Add("starred");
        layers.Children.Add(content);

        IconView star = null;
        if (e.Starred)
        {
            star = Icon(StarredGlyph, "clip-action-icon");
            star.HorizontalAlignment = HorizontalAlignment.Right;
            layers.Children.Add(star);
        }

        ShellBox actions = null;
        row.Restyled += delegate
        {
            var selected = row.Root.Classes.Contains("selected");
            if (star != null) star.IsVisible = !selected;
            if (!selected || actions != null) return;
            actions = Actions(e);
            layers.Children.Add(actions);
        };
        return layers;
    }

    ShellBox Actions(ClipEntry e)
    {
        var strip = new ShellBox();
        strip.Classes.Add("clip-actions");
        strip.HorizontalAlignment = HorizontalAlignment.Right;
        strip.VerticalAlignment = e.Kind == ClipKind.Text ? VerticalAlignment.Center : VerticalAlignment.Top;
        var buttons = new StackPanel();
        buttons.Orientation = Orientation.Horizontal;
        strip.Child = buttons;
        buttons.Children.Add(Button("clip-action", Icon(DeleteGlyph, "clip-action-icon"), Locale.Get("clipboard.remove"), delegate { ClipboardHistory.Delete(e); }));
        buttons.Children.Add(Button("clip-action", Icon(e.Starred ? StarredGlyph : StarGlyph, "clip-action-icon"),
            e.Starred ? Locale.Get("clipboard.unstar") : Locale.Get("clipboard.star"), delegate { ClipboardHistory.Star(e); }));
        return strip;
    }

    Control Picture(ClipEntry e)
    {
        var image = new Image();
        image.Classes.Add("clip-picture");
        image.Source = Thumb(e);
        image.Stretch = Stretch.Uniform;
        image.StretchDirection = StretchDirection.DownOnly;
        image.HorizontalAlignment = HorizontalAlignment.Left;
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    // Overlay each filename on its preview and count the remaining files
    Control Files(StartRow row, ClipEntry e)
    {
        var files = e.Text.Split('\n');
        var squares = new StackPanel();
        squares.Orientation = Orientation.Horizontal;
        squares.Classes.Add("clip-files");
        var fit = 5;
        var iconSize = 144;
        Action<int, int> fill = null;
        fill = delegate(int count, int size)
        {
            squares.Children.Clear();
            for (var i = 0; i < files.Length && i < count; i++)
            {
                var square = new Grid();
                square.Classes.Add("clip-file");
                // An offline share can stall the popup
                var icon = files[i].StartsWith("\\\\") ? null : ShellIcon.FromPath(files[i], size);
                if (icon != null)
                {
                    var image = new Image();
                    image.Classes.Add("clip-file-icon");
                    image.Source = icon;
                    RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
                    square.Children.Add(image);
                }
                var bar = new Border();
                bar.VerticalAlignment = VerticalAlignment.Bottom;
                bar.Classes.Add("clip-file-name");
                var name = Label(Path.GetFileName(files[i].TrimEnd('\\')));
                if (name.Text.Length == 0) name.Text = files[i];
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                bar.Child = name;
                square.Children.Add(bar);
                squares.Children.Add(square);
            }
            if (files.Length > count)
            {
                var more = Label("+" + (files.Length - count));
                more.VerticalAlignment = VerticalAlignment.Bottom;
                squares.Children.Add(more);
            }
        };
        fill(fit, iconSize);
        squares.SizeChanged += delegate
        {
            var width = squares.Bounds.Width;
            if (width <= 0 || squares.Children.Count < 2) return;
            var first = squares.Children[0] as Control;
            var second = squares.Children[1] as Control;
            if (first == null || second == null || !first.Classes.Contains("clip-file") || !second.Classes.Contains("clip-file")) return;
            var pitch = second.Bounds.X - first.Bounds.X;
            var side = first.Bounds.Width;
            if (pitch <= 0 || side <= 0) return;
            var next = Math.Max(1, (int)(width / pitch));
            var size = Math.Max(1, (int)Math.Round(side * 2));
            if (next == fit && size == iconSize) return;
            fit = next;
            iconSize = size;
            fill(fit, iconSize);
        };
        return squares;
    }

    //Drop blank lines and shared indentation
    static string Preview(string text)
    {
        if (text.Length > 600) text = text.Substring(0, 600);
        text = Regex.Replace(text.Replace("\r", "").Replace("\t", "    "), @"\n\s*\n", "\n").Trim('\n').TrimEnd();
        var indent = int.MaxValue;
        var lines = text.Split('\n');
        foreach (var line in lines)
            if (line.Trim().Length > 0) indent = Math.Min(indent, line.Length - line.TrimStart(' ').Length);
        for (var i = 0; i < lines.Length; i++)
            lines[i] = lines[i].Substring(Math.Min(indent, lines[i].Length));
        //Limit the preview to three lines and mark clipped text
        if (lines.Length > 3) return string.Join("\n", lines, 0, 3) + " ...";
        return string.Join("\n", lines);
    }

    Control Words(string text)
    {
        var block = new TextBlock();
        block.Classes.Add("clip-words");
        block.Text = text;
        block.TextWrapping = TextWrapping.Wrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.VerticalAlignment = VerticalAlignment.Center;
        // Leave room for the action buttons on single-line entries
        var box = new Grid();
        box.Classes.Add("clip-row");
        box.Children.Add(block);
        return box;
    }

    IImage Thumb(ClipEntry e)
    {
        IImage source;
        if (thumbs.TryGetValue(e.Name, out source)) return source;
        var data = ClipboardHistory.Thumb(e);
        if (data != null)
        {
            try
            {
                source = new Bitmap(new MemoryStream(data));
            }
            catch (Exception)
            {
                source = null;
            }
        }
        thumbs[e.Name] = source;
        return source;
    }

    protected override bool HandleKey(KeyEventArgs e)
    {
        ClipEntry entry = null;
        if (list.Current != null) rows.TryGetValue(list.Current, out entry);
        var modifiers = e.KeyModifiers;
        var control = (modifiers & KeyModifiers.Control) != 0;
        var key = e.Key;

        // Esc cancels the confirmation first
        if (key == Key.Escape && question.IsVisible)
        {
            Ask(false);
            return true;
        }
        if (tabs.IsVisible)
        {
            if ((modifiers == KeyModifiers.Alt && key == Key.D1) || (control && key == Key.PageUp))
            {
                ShowTab(false);
                return true;
            }
            if ((modifiers == KeyModifiers.Alt && key == Key.D2) || (control && key == Key.PageDown))
            {
                ShowTab(true);
                return true;
            }
        }
        if (key == Key.F && control)
        {
            search.SelectAll();
            return true;
        }
        if (key == Key.PageDown || key == Key.PageUp)
        {
            for (var i = 0; i < 6; i++)
            {
                //Stop at the last item
                if (key == Key.PageDown && list.Selected >= list.Rows.Count - 1) break;
                if (key == Key.PageUp && list.Selected <= 0) break;
                Move(key == Key.PageDown ? 1 : -1);
            }
            return true;
        }
        if (key == Key.Home || key == Key.End)
        {
            if (key == Key.End)
                while (shown < found.Count) More();
            if (list.Rows.Count > 0) list.Select(list.Rows[key == Key.Home ? 0 : list.Rows.Count - 1], true);
            return true;
        }
        if (key == Key.Down || (key == Key.Tab && (modifiers & KeyModifiers.Shift) == 0))
        {
            Move(1);
            return true;
        }
        // Delete edits the query until the caret reaches the end
        if (key == Key.Delete && entry != null && search.SelectionStart == search.SelectionEnd && search.CaretIndex == search.Text.Length)
        {
            ClipboardHistory.Delete(entry);
            return true;
        }
        if (key == Key.S && control && entry != null)
        {
            ClipboardHistory.Star(entry);
            return true;
        }
        return false;
    }

    // Load more rows before keyboard navigation reaches the bottom
    void Move(int delta)
    {
        if (delta > 0 && list.Selected >= list.Rows.Count - 3) More();
        list.Step(delta);
    }

    protected override void Activate(StartRow row, KeyModifiers modifiers)
    {
        ClipEntry e;
        if (row == null || !rows.TryGetValue(row, out e)) return;
        string value;
        var paste = !settings.TryGetValue("paste", out value) || value.ToLowerInvariant() != "false";
        if ((modifiers & KeyModifiers.Shift) != 0) paste = false;
        // Defer reordering until the popup closes
        ClipboardHistory.Changed -= Refresh;
        try
        {
            if (ClipboardHistory.Copy(e) && paste) afterClose = Paste;
        }
        finally
        {
            ClipboardHistory.Changed += Refresh;
        }
        dirty = true;
        Leave();
    }

    // Wait for focus to return before Ctrl+V. Elevated windows can reject it.
    static void Paste()
    {
        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(60);
        timer.Tick += delegate
        {
            timer.Stop();
            keybd_event(0x11, 0, 0, UIntPtr.Zero);
            keybd_event(0x56, 0, 0, UIntPtr.Zero);
            keybd_event(0x56, 0, 2, UIntPtr.Zero);
            keybd_event(0x11, 0, 2, UIntPtr.Zero);
        };
        timer.Start();
    }
}