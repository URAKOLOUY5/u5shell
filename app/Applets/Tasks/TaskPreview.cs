using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public class TaskPreview : Window
{
    class Card
    {
        public TaskWindow Window;
        public ShellBox Root;
        public IconView Icon;
        public TextBlock Title;
        public Border Picture;
        public Image Fallback;
        public double SlotWidth;
        public double SlotHeight;
        public IntPtr Thumb = IntPtr.Zero;
    }

    public event Action Chosen;
    public event Action FileDragLeft;

    TasksSettings settings;
    string edge;
    ScreenInfo screen;
    RECT button;
    IntPtr hwnd = IntPtr.Zero;
    double scale = 1;
    WrapPanel row = new WrapPanel();
    List<Card> cards = new List<Card>();
    Grid mediaRow = new Grid();
    MediaBar mediaBar;
    ShellBox rootBox;
    DispatcherTimer fileDragTimer = new DispatcherTimer();
    Card fileDragCard;
    Win32Properties.CustomWindowStylesCallback styles;
    Win32Properties.CustomWndProcHookCallback focusHook;

    public bool FileDragOver { get; private set; }

    public TaskPreview(TasksSettings settings, string edge, ScreenInfo screen)
    {
        WindowTheme.Attach(this, "preview", "media");
        this.settings = settings;
        this.edge = edge;
        this.screen = screen;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(-20000, -20000);

        var stack = new StackPanel();
        stack.Children.Add(row);
        stack.Children.Add(mediaRow);
        mediaBar = new MediaBar();
        mediaRow.Children.Add(mediaBar.Root);
        rootBox = new ShellBox();
        rootBox.Classes.Add("task-preview");
        rootBox.Child = stack;
        DragDrop.SetAllowDrop(rootBox, true);
        DragDrop.AddDragEnterHandler(rootBox, delegate(object sender, DragEventArgs e) { FileDrag(e, true); });
        DragDrop.AddDragOverHandler(rootBox, delegate(object sender, DragEventArgs e) { FileDrag(e, true); });
        DragDrop.AddDragLeaveHandler(rootBox, delegate(object sender, DragEventArgs e) { FileDrag(e, false); });
        DragDrop.AddDropHandler(rootBox, delegate(object sender, DragEventArgs e) { FileDrag(e, false); });
        Content = rootBox;
        fileDragTimer.Tick += delegate { OnFileDragTimer(); };

        styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW | (uint)Native.WS_EX_NOACTIVATE); };
        Win32Properties.AddWindowStylesCallback(this, styles);
        focusHook = Native.RefuseFocus(this);
        Opened += OnOpened;
        Closed += OnClosed;
        MediaHost.Instance.Changed += OnMedia;
    }

    void OnOpened(object sender, EventArgs e)
    {
        hwnd = Win32Window.Handle(this);
        Native.ExtendGlass(hwnd);
    }

    void OnClosed(object sender, EventArgs e)
    {
        MediaHost.Instance.Changed -= OnMedia;
        fileDragTimer.Stop();
        fileDragCard = null;
        FileDragOver = false;
        ReleaseThumbs();
        if (focusHook != null) Win32Window.RemoveHook(this, focusHook);
        focusHook = null;
        Win32Properties.RemoveWindowStylesCallback(this, styles);
        hwnd = IntPtr.Zero;
    }

    // Keep cards on title changes so a click still reaches the same window. Button bounds are in pixels.
    public void Display(List<TaskWindow> windows, RECT button)
    {
        this.button = button;
        var same = windows.Count == cards.Count;
        for (var i = 0; same && i < cards.Count; i++)
            same = cards[i].Window == windows[i];
        if (!same)
        {
            fileDragTimer.Stop();
            fileDragCard = null;
            ReleaseThumbs();
            cards.Clear();
            row.Children.Clear();
            foreach (var w in windows)
                BuildCard(w);
        }
        foreach (var c in cards)
            Refresh(c);
        RefreshMedia();
        if (!IsVisible)
        {
            scale = screen.Scaling;
            hwnd = Win32Window.Handle(this);
            MeasurePreview();
            rootBox.Measure(new Size(screen.Width / scale, screen.Height / scale));
            var position = PopupMenu.Beside(button, edge, (int)Math.Ceiling(rootBox.DesiredSize.Width * scale),
                (int)Math.Ceiling(rootBox.DesiredSize.Height * scale), screen);
            Position = new PixelPoint(position.left, position.top);
            Show();
        }
        Arrange();
    }

    // Keep the native window and styling, but don't keep live thumbnails while hidden.
    internal void Dismiss()
    {
        fileDragTimer.Stop();
        fileDragCard = null;
        FileDragOver = false;
        Hide();
        ReleaseThumbs();
    }

    void OnMedia()
    {
        if (!IsVisible) return;
        RefreshMedia();
        Arrange();
    }

    bool UpdateSlots()
    {
        var ready = true;
        foreach (var c in cards)
        {
            if (c.SlotWidth > 0 && c.SlotHeight > 0) continue;
            var width = c.Picture.Width;
            var height = c.Picture.Height;
            if (double.IsNaN(width) || double.IsNaN(height) || width <= 0 || height <= 0)
            {
                ready = false;
                continue;
            }
            c.SlotWidth = width;
            c.SlotHeight = height;
        }
        return ready;
    }

    void MeasurePreview()
    {
        if (!UpdateSlots())
        {
            UpdateLayout();
            UpdateSlots();
        }
        UpdatePictures();
        // Wrap cards that don't fit on one row
        if (PanelSettings.IsVertical(edge))
        {
            row.Orientation = Orientation.Vertical;
            row.MaxHeight = screen.Bounds.Height / scale * 0.9;
        }
        else row.MaxWidth = screen.Bounds.Width / scale * 0.95;
        //  Limit the media bar width for long titles
        row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        mediaRow.Width = row.DesiredSize.Width;
    }

    void Arrange()
    {
        if (!IsVisible) return;
        scale = RenderScaling;
        MeasurePreview();
        UpdateLayout();
        var w = (int)Math.Ceiling(ClientSize.Width * scale);
        var h = (int)Math.Ceiling(ClientSize.Height * scale);
        var position = PopupMenu.Beside(button, edge, w, h, screen);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, position.left, position.top, w, h, Native.SWP_NOACTIVATE);

        foreach (var c in cards)
        {
            if (c.Thumb == IntPtr.Zero) continue;
            var at = c.Picture.TranslatePoint(new Point(0, 0), this);
            if (at == null) continue;
            var box = new Rect(at.Value.X * scale, at.Value.Y * scale, c.Picture.Bounds.Width * scale, c.Picture.Bounds.Height * scale);
            Thumbnail.Place(c.Thumb, box);
        }
    }

    void UpdatePictures()
    {
        if (hwnd == IntPtr.Zero) return;
        foreach (var c in cards)
        {
            if (c.Thumb == IntPtr.Zero) c.Thumb = Thumbnail.Create(hwnd, c.Window.Info.Handle);
            int width;
            int height;
            if (c.Thumb != IntPtr.Zero && Thumbnail.Fit(c.Thumb, c.SlotWidth * scale, c.SlotHeight * scale, out width, out height))
            {
                c.Picture.Width = width / scale;
                c.Picture.Height = height / scale;
                c.Fallback.IsVisible = false;
            }
            else
            {
                c.Picture.Width = c.SlotWidth;
                c.Picture.Height = c.SlotHeight;
                c.Fallback.Source = c.Window.Info.Icon;
                c.Fallback.IsVisible = true;
            }
        }
    }

    void ReleaseThumbs()
    {
        foreach (var c in cards)
        {
            Thumbnail.Release(c.Thumb);
            c.Thumb = IntPtr.Zero;
        }
    }

    static bool HasFiles(DragEventArgs e)
    {
        try
        {
            return e.DataTransfer != null && e.DataTransfer.Contains(DataFormat.File);
        }
        catch (Exception)
        {
            return false;
        }
    }

    static DragDropEffects DraggedEffect(DragEventArgs e)
    {
        var allowed = e.DragEffects;
        if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        if ((allowed & DragDropEffects.Move) != 0) return DragDropEffects.Move;
        if ((allowed & DragDropEffects.Link) != 0) return DragDropEffects.Link;
        return DragDropEffects.None;
    }

    Card CardAt(Point p)
    {
        foreach (var c in cards)
        {
            if (c.Root == null || !c.Root.IsVisible) continue;
            var at = c.Root.TranslatePoint(new Point(0, 0), rootBox);
            if (at == null) continue;
            var r = new Rect(at.Value.X, at.Value.Y, c.Root.Bounds.Width, c.Root.Bounds.Height);
            if (r.Contains(p)) return c;
        }
        return null;
    }

    void FileDrag(DragEventArgs e, bool over)
    {
        var files = HasFiles(e);
        e.DragEffects = over && files ? DraggedEffect(e) : DragDropEffects.None;
        e.Handled = true;
        if (!over || !files)
        {
            EndFileDrag();
            return;
        }
        FileDragOver = true;
        var c = CardAt(e.GetPosition(rootBox));
        if (c == fileDragCard) return;
        fileDragTimer.Stop();
        fileDragCard = c;
        if (TaskHost.Instance.Log != null) TaskHost.Instance.Log("file drag: preview card " + (c == null ? "none" : c.Window.Info.Title));
        if (c == null) return;
        fileDragTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(0, settings.DragDelay));
        fileDragTimer.Start();
    }

    void EndFileDrag()
    {
        fileDragTimer.Stop();
        fileDragCard = null;
        if (!FileDragOver) return;
        FileDragOver = false;
        if (TaskHost.Instance.Log != null) TaskHost.Instance.Log("file drag: preview leave");
        if (FileDragLeft != null) FileDragLeft();
    }

    void OnFileDragTimer()
    {
        fileDragTimer.Stop();
        var c = fileDragCard;
        if (c == null || !FileDragOver || !cards.Contains(c)) return;
        if (!TaskHost.Instance.Windows.Contains(c.Window) || c.Window.Info.Handle == IntPtr.Zero) return;
        if (!Native.IsWindow(c.Window.Info.Handle)) return;
        if (TaskHost.Instance.Log != null) TaskHost.Instance.Log("file drag: preview activate " + c.Window.Info.Title);
        c.Window.SetAnimationButton(button);
        Switcher.ActivateForDrag(c.Window.Info.Handle);
    }

    void BuildCard(TaskWindow w)
    {
        var c = new Card();
        c.Window = w;

        c.Icon = new IconView();
        c.Icon.Classes.Add("task-preview-icon");
        c.Title = new TextBlock();
        c.Title.TextTrimming = TextTrimming.CharacterEllipsis;
        c.Title.VerticalAlignment = VerticalAlignment.Center;
        var titleBox = new Border();
        titleBox.Classes.Add("task-preview-title");
        titleBox.Child = c.Title;

        var close = new ShellBox();
        close.Classes.Add("task-preview-close");
        close.Child = StartList.GlyphText("\u2715");
        close.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            TaskHost.Instance.CloseWindow(w);
        };

        //DWM draws the thumbnail above our content
        var header = new DockPanel();
        header.Classes.Add("task-preview-header");
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(c.Icon);
        header.Children.Add(titleBox);

        c.Picture = new Border();
        c.Picture.Classes.Add("task-preview-picture");
        c.Picture.HorizontalAlignment = HorizontalAlignment.Center;
        c.Fallback = new Image();
        c.Fallback.Classes.Add("task-preview-fallback");
        c.Fallback.Stretch = Stretch.Uniform;
        c.Fallback.HorizontalAlignment = HorizontalAlignment.Center;
        c.Fallback.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapInterpolationMode(c.Fallback, BitmapInterpolationMode.HighQuality);
        c.Picture.Child = c.Fallback;

        var content = new StackPanel();
        content.Children.Add(header);
        content.Children.Add(c.Picture);
        c.Root = new ShellBox();
        c.Root.Classes.Add("task-preview-card");
        c.Root.Child = content;
        c.Root.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Middle) TaskHost.Instance.CloseWindow(w);
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            w.SetAnimationButton(button);
            Switcher.Activate(w.Info.Handle);
            if (Chosen != null) Chosen();
        };
        cards.Add(c);
        row.Children.Add(c.Root);
    }

    void Refresh(Card c)
    {
        var w = c.Window.Info;
        c.Title.Text = w.Title;
        c.Icon.Source = w.Icon;
        c.Root.Classes.Set("active", w.Handle == TaskHost.Instance.Active);
        c.Root.Classes.Set("minimized", w.Minimized);
        c.Root.Classes.Set("attention", c.Window.Attention);
    }

    void RefreshMedia()
    {
        // The group shares one app
        var media = cards.Count == 0 ? null : MediaHost.Instance.Find(cards[0].Window.Info);
        mediaRow.IsVisible = media != null;
        if (media != null) mediaBar.Show(media);
    }
}
