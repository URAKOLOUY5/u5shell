using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public class EmojiPopup : SearchPopup
{
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
        public int type;
        public KEYBDINPUT key;
    }

    // INPUT shares this space with MOUSEINPUT
    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort vk, scan;
        public uint flags, time;
        public IntPtr extra;
        long unused;
    }

    [DllImport("user32.dll")]
    static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    static extern bool OpenClipboard(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    static extern IntPtr SetClipboardData(uint format, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool CloseClipboard();

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalFree(IntPtr h);

    // Add cells in batches as the grid scrolls
    const int Page = 108;
    const double TabSize = 17;
    const double ItemSize = 24;

    class Cell
    {
        public Emoji Emoji;
        public ShellBox Box;
        public Image Picture;
    }

    class Tab
    {
        public string Group;
        public ShellBox Box;
    }

    // Group ID, label and tab icon
    static readonly string[][] groups =
    {
        new string[] { "recent", Locale.Get("common.recent"), "\U0001F552" },
        new string[] { "smileys", Locale.Get("emoji.smileys"), "\U0001F600" },
        new string[] { "people", Locale.Get("emoji.people"), "\U0001F44B" },
        new string[] { "animals", Locale.Get("emoji.animals"), "\U0001F43B" },
        new string[] { "food", Locale.Get("emoji.food"), "\U0001F354" },
        new string[] { "travel", Locale.Get("emoji.travel"), "\U0001F697" },
        new string[] { "activities", Locale.Get("emoji.activities"), "⚽" },
        new string[] { "objects", Locale.Get("emoji.objects"), "\U0001F4A1" },
        new string[] { "symbols", Locale.Get("emoji.symbols"), "\U0001F523" },
        new string[] { "flags", Locale.Get("emoji.flags"), "\U0001F3C1" },
    };

    List<Tab> tabs = new List<Tab>();
    List<Emoji> found = new List<Emoji>();
    List<Cell> cells = new List<Cell>();
    int shown;
    int selected = -1;
    string group;
    int tone;
    Point lastMouse = new Point(double.NaN, 0);

    WrapPanel grid = new WrapPanel();
    ScrollArea area;
    TextBlock name = new TextBlock();
    TextBlock empty = new TextBlock();

    protected override string Section { get { return "emoji"; } }
    // Use the runner theme as a fallback
    protected override string[] Classes { get { return classes; } }
    static readonly string[] classes = { "runner", "emoji" };
    protected override string Hint { get { return Locale.Get("common.search"); } }
    protected override string DefaultPosition { get { return "cursor"; } }
    protected override bool FieldFollows { get { return false; } }

    public static void Toggle()
    {
        Toggle<EmojiPopup>();
    }

    // Render at double size for high DPI
    static int Pixels(double size)
    {
        return (int)Math.Round(size * 2);
    }

    protected override void Removed()
    {
        EmojiRender.NewPage();
    }

    protected override void Opened()
    {
        string value;
        if (settings.TryGetValue("skin_tone", out value))
            tone = Array.IndexOf(new string[] { "light", "medium-light", "medium", "medium-dark", "dark" }, value.Trim().ToLowerInvariant()) + 1;
        area.View.ScrollChanged += OnScroll;
        ShowGroup(EmojiCatalog.Recent.Count > 0 ? "recent" : "smileys");
    }

    protected override Control BuildHeader(Control searchField)
    {
        var header = new StackPanel();
        header.Children.Add(searchField);
        var row = new UniformGrid();
        row.Rows = 1;
        foreach (var one in groups)
        {
            var tab = new Tab();
            tab.Group = one[0];
            tab.Box = new ShellBox();
            tab.Box.Classes.Add("emoji-tab");
            var icon = Picture("emoji-tab-icon");
            EmojiRender.Get(one[2], Pixels(TabSize), false, delegate(IImage picture) { icon.Source = picture; });
            tab.Box.Child = icon;
            ToolTip.SetTip(tab.Box, one[1]);
            tab.Box.PointerReleased += delegate(object sender, PointerReleasedEventArgs a)
            {
                if (a.InitialPressMouseButton != MouseButton.Left) return;
                search.Text = "";
                ShowGroup(tab.Group);
            };
            tabs.Add(tab);
            row.Children.Add(tab.Box);
        }
        header.Children.Add(row);
        return header;
    }

    //  Replace the results list with a grid
    protected override Control BuildBody(Control results)
    {
        grid.VerticalAlignment = VerticalAlignment.Top;
        area = new ScrollArea(grid, "start-scroll");

        var body = new DockPanel();
        var footer = new ShellBox();
        footer.Classes.Add("emoji-name");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        footer.Child = name;
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);

        var middle = new ShellBox();
        middle.Classes.Add("emoji-grid");
        var layers = new Grid();
        layers.Children.Add(area.Root);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.IsHitTestVisible = false;
        layers.Children.Add(empty);
        middle.Child = layers;
        body.Children.Add(middle);
        return body;
    }

    //Leave the cell blank until rendering finishes
    static Image Picture(string cls)
    {
        var image = new Image();
        image.Classes.Add(cls);
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    void ShowGroup(string next)
    {
        group = next;
        Fill();
    }

    protected override void Fill()
    {
        // Text can change before the grid exists
        if (area == null || group == null) return;
        var words = search.Text.Trim();
        if (words.Length > 0) found = EmojiCatalog.Find(words);
        else if (group == "recent") found = new List<Emoji>(EmojiCatalog.Recent);
        else found = EmojiCatalog.All.FindAll(delegate(Emoji e) { return e.Group == group; });

        foreach (var tab in tabs)
            tab.Box.Classes.Set("selected", words.Length == 0 && tab.Group == group);
        empty.Text = found.Count > 0 ? "" : words.Length > 0 ? Locale.Get("common.no-matches") : Locale.Get("emoji.unused");

        EmojiRender.NewPage();
        grid.Children.Clear();
        cells.Clear();
        shown = 0;
        selected = -1;
        name.Text = "";
        area.View.Offset = new Vector(0, 0);
        More();
        Select(0, false);
    }

    int ItemPixels()
    {
        if (cells.Count > 0 && cells[0].Picture != null && cells[0].Picture.Bounds.Width > 0)
        {
            var pixels = (int)Math.Floor(cells[0].Picture.Bounds.Width * 2 / 1.4);
            if (pixels > 0) return pixels;
        }
        return Pixels(ItemSize);
    }

    int Columns()
    {
        if (cells.Count == 0 || area == null) return 9;
        var cell = cells[0].Box.Bounds.Width;
        var view = area.View.Viewport.Width;
        if (cell <= 0 || view <= 0) return 9;
        var count = (int)(view / cell);
        return count < 1 ? 1 : count;
    }

    void More()
    {
        var pixels = ItemPixels();
        for (var end = Math.Min(found.Count, shown + Page); shown < end; shown++)
        {
            var cell = new Cell();
            cell.Emoji = found[shown];
            cell.Box = new ShellBox();
            cell.Box.Classes.Add("emoji-item");
            cell.Box.Classes.Add("emoji-cell");
            var picture = Picture("emoji-item-icon");
            cell.Picture = picture;
            cell.Box.Child = picture;
            cell.Box.PointerMoved += delegate(object sender, PointerEventArgs a)
            {
                // Scrolling under a stationary pointer shouldn't move the selection
                var p = Native.CursorPosition();
                var now = new Point(p.X, p.Y);
                var dx = now.X - lastMouse.X;
                var dy = now.Y - lastMouse.Y;
                var moved = !double.IsNaN(lastMouse.X) && dx * dx + dy * dy > 1;
                lastMouse = now;
                if (moved) Select(cells.IndexOf(cell), false);
            };
            cell.Box.PointerReleased += delegate(object sender, PointerReleasedEventArgs a)
            {
                if (a.InitialPressMouseButton != MouseButton.Left) return;
                Pick(cell.Emoji, a.KeyModifiers);
            };
            cells.Add(cell);
            grid.Children.Add(cell.Box);
            EmojiRender.Get(cell.Emoji.In(tone), pixels, true, delegate(IImage source)
            {
                if (source != null) picture.Source = source;
                else Drop(cell);
            });
        }
    }

    // Unsupported on this Windows version
    void Drop(Cell cell)
    {
        var at = cells.IndexOf(cell);
        if (at < 0) return;
        cells.RemoveAt(at);
        grid.Children.Remove(cell.Box);
        if (at < selected) selected--;
        else if (at == selected)
        {
            selected = -1;
            Select(at, false);
        }
    }

    void Select(int index, bool show)
    {
        index = Math.Min(index, cells.Count - 1);
        if (index == selected) return;
        if (selected >= 0 && selected < cells.Count) Mark(cells[selected], false);
        selected = index;
        if (selected < 0) return;
        var cell = cells[selected];
        Mark(cell, true);
        name.Text = cell.Emoji.Name;
        if (show) cell.Box.BringIntoView();
    }

    void Mark(Cell cell, bool on)
    {
        cell.Box.Classes.Set("selected", on);
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.Y > 0 && area.View.ScrollBarMaximum.Y - area.View.Offset.Y < 200) More();
    }

    void Move(int delta)
    {
        var columns = Columns();
        if (delta > 0 && selected + delta >= cells.Count - columns) More();
        var next = selected + delta;
        // Stop at the grid edges. Allow a short final row
        if (next < 0) return;
        if (next >= cells.Count)
        {
            if (selected / columns == (cells.Count - 1) / columns) return;
            next = cells.Count - 1;
        }
        Select(next, true);
    }

    void NextGroup(int delta)
    {
        var at = Array.FindIndex(groups, delegate(string[] g) { return g[0] == group; });
        search.Text = "";
        ShowGroup(groups[(at + delta + groups.Length) % groups.Length][0]);
    }

    protected override bool HandleKey(KeyEventArgs e)
    {
        var modifiers = e.KeyModifiers;
        var control = (modifiers & KeyModifiers.Control) != 0;
        var shift = (modifiers & KeyModifiers.Shift) != 0;
        var key = e.Key;
        var columns = Columns();
        switch (key)
        {
            case Key.Enter:
                if (selected >= 0 && selected < cells.Count) Pick(cells[selected].Emoji, modifiers);
                return true;
            case Key.Tab:
                NextGroup(shift ? -1 : 1);
                return true;
            case Key.PageDown:
                if (control) NextGroup(1);
                else for (var i = 0; i < 5; i++) Move(columns);
                return true;
            case Key.PageUp:
                if (control) NextGroup(-1);
                else for (var i = 0; i < 5; i++) Move(-columns);
                return true;
            case Key.Down:
                Move(columns);
                return true;
            case Key.Up:
                Move(-columns);
                return true;
            // Leave Ctrl and Shift combinations to the text field
            case Key.Left:
                if (control || shift) return false;
                Move(-1);
                return true;
            case Key.Right:
                if (control || shift) return false;
                Move(1);
                return true;
        }
        return false;
    }

    // Enter is handled above the list
    protected override void Activate(StartRow row, KeyModifiers modifiers) { }

    void Pick(Emoji emoji, KeyModifiers modifiers)
    {
        var text = emoji.In(tone);
        string value;
        var type = !settings.TryGetValue("paste", out value) || value.ToLowerInvariant() != "false";
        if ((modifiers & KeyModifiers.Shift) != 0) type = false;
        EmojiCatalog.Used(emoji);
        if (type) afterClose = delegate { Type(text); };
        else SetClipboardText(text);
        Leave();
    }

    static void SetClipboardText(string text)
    {
        var buffer = Encoding.Unicode.GetBytes(text + "\0");
        for (var i = 0; i < 5; i++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                System.Threading.Thread.Sleep(100);
                continue;
            }
            try
            {
                EmptyClipboard();
                var data = GlobalAlloc(2, new UIntPtr((uint)buffer.Length));
                if (data == IntPtr.Zero) return;
                var address = GlobalLock(data);
                if (address == IntPtr.Zero)
                {
                    GlobalFree(data);
                    return;
                }
                Marshal.Copy(buffer, 0, address, buffer.Length);
                GlobalUnlock(data);
                if (SetClipboardData(13, data) == IntPtr.Zero) GlobalFree(data);
                return;
            }
            finally
            {
                CloseClipboard();
            }
        }
    }

    // Send Unicode input once focus returns. This leaves the clipboard intact and can fail for elevated apps.
    static void Type(string text)
    {
        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(60);
        timer.Tick += delegate
        {
            timer.Stop();
            var keys = new INPUT[text.Length * 2];
            for (var i = 0; i < keys.Length; i++)
            {
                keys[i].type = 1;
                keys[i].key.scan = text[i / 2];
                // KEYEVENTF_UNICODE = 4, KEYEVENTF_KEYUP = 2
                keys[i].key.flags = (uint)(i % 2 == 0 ? 4 : 6);
            }
            SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(INPUT)));
        };
        timer.Start();
    }
}