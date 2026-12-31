using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public class TasksWidget : Widget
{
    class Button
    {
        public string Key;
        // Shared by all windows of this app
        public string App;
        //Only set on the pinned launcher
        public PinnedApp Pin;
        public List<TaskWindow> Windows = new List<TaskWindow>();
        public ShellBox Hit;
        public TranslateTransform Shift = new TranslateTransform();
        public double Slot;
        public ShellBox Root;
        public Border IconBox;
        public Border TitleBox;
        public Border Indicator;
        public Border Stack;
        public Border Badge;
        public Image BadgeImage;
        public ShellBox MuteBox;
        public IconView MuteIcon;
        public AudioHost.AppAudio Audio;
        public IconView Image;
        public TextBlock Title;
        public string State = "";
        public DispatcherTimer BounceTimer;
        public string BounceClass;
    }

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    TasksSettings settings;
    ScreenInfo screen;
    string edge;
    WidgetRow row;
    // Display order
    List<Button> buttons = new List<Button>();
    Button pressed;
    Point pressedAt;
    bool dragging;
    double grabOffset;
    double dragPosition;
    double placedPosition;
    bool dragFramePending;
    readonly Transitions slide;
    // Hover ends on mouse-down
    Button hovered;
    TaskPreview preview;
    bool PreviewOpen => preview?.IsVisible == true;
    // Owner of the current preview
    Button previewed;
    // Was the preview open on mouse-down?
    bool wasOpen;
    DispatcherTimer rest;
    DispatcherTimer fileDragTimer;
    Button fileDragButton;
    IPointer pointer;
    // Keep drag order per monitor across config reloads
    static Dictionary<string, List<string>> remembered = new Dictionary<string, List<string>>();
    static int dragWidth = -1;
    static int dragHeight = -1;

    public TasksWidget(TasksSettings settings, ScreenInfo screen, string edge)
    {
        this.settings = settings;
        this.screen = screen;
        this.edge = edge;
        slide = new Transitions
        {
            new DoubleTransition
            {
                Property = Vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty,
                Duration = TimeSpan.FromMilliseconds(140),
                Easing = new CubicEaseOut()
            }
        };
        Mode = RowMode.Shrink;
    }

    public string ScreenName
    {
        get { return screen.DeviceName; }
    }

    bool Vertical
    {
        get { return PanelSettings.IsVertical(edge); }
    }

    public override Control Build()
    {
        if (settings.Previews != "off") MediaHost.Instance.Start();
        TaskHost.Instance.Start();
        if (settings.Mute == "on")
        {
            AudioHost.Instance.Log = TaskHost.Instance.Log;
            AudioHost.Instance.Start();
        }
        return BuildView();
    }

    internal Control BuildView()
    {
        row = new WidgetRow(Vertical);
        var host = new ShellBox();
        host.Classes.Add("widget");
        host.Classes.Add("tasks");
        host.Child = row;

        rest = new DispatcherTimer();
        rest.Tick += delegate { OnRest(); };
        fileDragTimer = new DispatcherTimer();
        fileDragTimer.Tick += delegate { OnFileDragTimer(); };
        TaskHost.Instance.Widgets.Add(this);
        TaskHost.Instance.Changed += Update;
        TrayHost.Instance.OverlaysChanged += RefreshBadges;
        if (settings.Mute == "on") AudioHost.Instance.Changed += RefreshMutes;
        Update();
        RestoreOrder();
        return host;
    }

    public override void Dispose()
    {
        ClosePreview();
        preview?.Close();
        preview = null;
        if (fileDragTimer != null) fileDragTimer.Stop();
        if (rest != null) rest.Stop();
        TaskHost.Instance.Widgets.Remove(this);
        TaskHost.Instance.Changed -= Update;
        TrayHost.Instance.OverlaysChanged -= RefreshBadges;
        if (settings.Mute == "on")
        {
            AudioHost.Instance.Changed -= RefreshMutes;
            AudioHost.Instance.Stop();
        }
        foreach (var b in buttons)
            StopBounce(b);
        remembered[RememberKey] = buttons.ConvertAll(delegate(Button b) { return b.Key; });
    }

    public override void Restyle()
    {
        foreach (var b in buttons)
            Restyle(b);
    }

    //Discard the order if the grouping or sort settings changed
    string RememberKey
    {
        get { return screen.DeviceName + " " + settings.Apps + " " + settings.Group + " " + settings.Sort + " " + settings.NewAtStart; }
    }

    void RestoreOrder()
    {
        List<string> keys;
        if (settings.Sort != "manual" || !remembered.TryGetValue(RememberKey, out keys)) return;
        var sorted = new List<Button>();
        foreach (var key in keys)
        {
            var b = buttons.Find(delegate(Button x) { return x.Key == key; });
            if (b != null) sorted.Add(b);
        }
        foreach (var b in buttons)
            if (!sorted.Contains(b)) sorted.Add(b);
        buttons = sorted;
        ShowOrder();
    }

    //  Button bounds in screen pixels
    public bool ButtonRect(IntPtr window, out RECT rect)
    {
        foreach (var b in buttons)
        foreach (var w in b.Windows)
            if (w.Info.Handle == window && TryButtonRect(b, out rect)) return true;
        rect = default;
        return false;
    }

    internal void TargetButton(TaskWindow window)
    {
        ButtonRect(window.Info.Handle, out var rect);
        window.SetAnimationButton(rect);
    }

    static bool TryButtonRect(Button b, out RECT rect)
    {
        rect = default;
        var top = TopLevel.GetTopLevel(b.Root);
        if (top == null || top.TryGetPlatformHandle() == null) return false;
        var origin = b.Root.TranslatePoint(default, top);
        var corner = b.Root.TranslatePoint(new Point(b.Root.Bounds.Width, b.Root.Bounds.Height), top);
        if (!origin.HasValue || !corner.HasValue) return false;
        var start = top.PointToScreen(origin.Value);
        var end = top.PointToScreen(corner.Value);
        rect.left = start.X;
        rect.top = start.Y;
        rect.right = end.X;
        rect.bottom = end.Y;
        return true;
    }

    bool Allowed(WindowInfo w)
    {
        if (settings.CurrentScreen && w.Screen != screen.DeviceName) return false;
        var process = System.IO.Path.GetFileNameWithoutExtension(w.Path).ToLowerInvariant();
        var title = w.Title.ToLowerInvariant();
        foreach (var p in settings.Hide)
            if (p == "*" || process == p || process + ".exe" == p || title.Contains(p)) return false;
        return true;
    }

    bool Allowed(PinnedApp pin)
    {
        var process = System.IO.Path.GetFileNameWithoutExtension(pin.Target).ToLowerInvariant();
        var name = pin.Name.ToLowerInvariant();
        foreach (var p in settings.Hide)
            if (p == "*" || process == p || process + ".exe" == p || name.Contains(p)) return false;
        return true;
    }

    static string AppOf(WindowInfo w)
    {
        if (w.ShellId.Length > 0) return w.ShellId.ToLowerInvariant();
        if (w.AppId.Length > 0) return w.AppId.ToLowerInvariant();
        if (w.Path.Length > 0) return w.Path.ToLowerInvariant();
        return w.Handle.ToString();
    }

    Button Find(string key)
    {
        return buttons.Find(delegate(Button b) { return b.Key == key; });
    }

    // Reuse buttons to keep hover and clicks intact
    void Update()
    {
        foreach (var b in buttons)
        {
            b.Windows.Clear();
            b.Pin = null;
        }

        var pins = new List<PinnedApp>();
        if (settings.Apps != "opened") pins = TaskHost.Instance.Pins.FindAll(Allowed);
        if (settings.Sort == "manual") pins = PinOrder.Apply(pins);
        foreach (var pin in pins)
        {
            var button = Find(pin.Key);
            if (button == null)
            {
                button = BuildButton(pin.Key, pin.Key);
                buttons.Insert(buttons.FindLastIndex(delegate(Button b) { return b.Pin != null; }) + 1, button);
            }
            button.Pin = pin;
        }

        foreach (var w in TaskHost.Instance.Windows)
        {
            if (!Allowed(w.Info)) continue;
            var pin = pins.Find(delegate(PinnedApp p) { return p.Owns(w.Info); });
            if (pin == null && settings.Apps == "pinned") continue;

            var app = pin != null ? pin.Key : AppOf(w.Info);
            var key = app;
            // The first window takes the pin's slot even with grouping off
            if (settings.Group != "combine" && (pin == null || Find(app).Windows.Count > 0)) key = w.Info.Handle.ToString();
            var button = Find(key);
            if (button == null)
            {
                button = BuildButton(key, app);
                buttons.Insert(PlaceFor(app), button);
            }
            button.Windows.Add(w);
        }

        for (var i = buttons.Count - 1; i >= 0; i--)
            if (buttons[i].Windows.Count == 0 && buttons[i].Pin == null)
            {
                StopBounce(buttons[i]);
                buttons.RemoveAt(i);
            }
        if (fileDragButton != null && (!buttons.Contains(fileDragButton) || fileDragButton.Windows.Count == 0)) CancelFileDrag();
        if (settings.Sort == "name") SortByName();
        else if (settings.Sort == "manual" && !dragging) OrderPins(pins);
        if (settings.Group == "together") JoinApps();
        ShowOrder();
        foreach (var b in buttons)
            Refresh(b);

        if (!PreviewOpen) return;
        // Recheck the button position
        row.UpdateLayout();
        ShowPreview(previewed, fileDragButton == previewed && fileDragButton != null);
    }

    // Insertion point for a new task
    int PlaceFor(string app)
    {
        if (settings.Group == "together")
        {
            var sibling = buttons.FindLastIndex(delegate(Button b) { return b.App == app; });
            if (sibling >= 0) return sibling + 1;
        }
        return settings.NewAtStart ? 0 : buttons.Count;
    }

    static string NameOf(Button b)
    {
        return b.Pin != null ? b.Pin.Name : b.Windows[0].Info.AppName;
    }

    // Keep the original order for equal names
    void SortByName()
    {
        var before = new List<Button>(buttons);
        buttons.Sort(delegate(Button a, Button b)
        {
            var result = string.Compare(NameOf(a), NameOf(b), StringComparison.CurrentCultureIgnoreCase);
            return result != 0 ? result : before.IndexOf(a).CompareTo(before.IndexOf(b));
        });
    }

    // Reorder the pins in their current slots when another panel changes them
    void OrderPins(List<PinnedApp> pins)
    {
        var pinned = pins.ConvertAll(delegate(PinnedApp p) { return Find(p.Key); });
        var next = 0;
        for (var i = 0; i < buttons.Count; i++)
            if (buttons[i].Pin != null) buttons[i] = pinned[next++];
    }

    void JoinApps()
    {
        var joined = new List<Button>();
        foreach (var first in buttons)
            if (!joined.Contains(first)) joined.AddRange(buttons.FindAll(delegate(Button b) { return b.App == first.App; }));
        buttons = joined;
    }

    // Moving in place keeps styles and pointer capture
    void ShowOrder()
    {
        var children = row.Children;
        for (var i = children.Count - 1; i >= 0; i--)
            if (!buttons.Exists(delegate(Button b) { return b.Hit == children[i]; })) children.RemoveAt(i);

        for (var i = 0; i < buttons.Count; i++)
        {
            var wanted = buttons[i].Hit;
            if (i < children.Count && children[i] == wanted) continue;
            var old = children.IndexOf(wanted);
            if (old >= 0) children.Move(old, i);
            else row.Insert(i, wanted, RowMode.Shrink);
        }
    }

    void Press(Button b, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(b.Hit).Properties.IsLeftButtonPressed) return;
        pressed = b;
        pressedAt = e.GetPosition(row);
        var local = e.GetPosition(b.Hit);
        grabOffset = Vertical ? local.Y : local.X;
        dragging = false;
        b.Root.SetPseudo(":pressed", true);
        pointer = e.Pointer;
        e.Pointer.Capture(b.Hit);
    }

    void Drag(Button b, Point now)
    {
        if (pressed != b || settings.Sort != "manual") return;
        if (!dragging)
        {
            if (dragWidth < 0)
            {
                dragWidth = GetSystemMetrics(68);
                dragHeight = GetSystemMetrics(69);
            }
            if (Math.Abs(now.X - pressedAt.X) < dragWidth && Math.Abs(now.Y - pressedAt.Y) < dragHeight) return;
            dragging = true;
            placedPosition = double.NaN;
            b.Hit.ZIndex = 1;
            Refresh(b);
        }

        dragPosition = Vertical ? now.Y : now.X;
        if (dragFramePending) return;
        dragFramePending = true;
        TopLevel.GetTopLevel(row).RequestAnimationFrame(delegate
        {
            dragFramePending = false;
            if (dragging) PlaceDragged(pressed);
        });
    }

    double Extent(Button b)
    {
        var size = b.Hit.DesiredSize;
        return Vertical ? size.Height : size.Width;
    }

    //A new drag can interrupt a slide. Start where the button is now
    void Slide(Button b, double delta)
    {
        var shift = b.Shift;
        var axis = Vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty;
        var offset = shift.GetValue(axis) + delta;
        shift.Transitions = null;
        shift.SetValue(axis, offset);
        if (offset == 0) return;
        shift.Transitions = slide;
        shift.SetValue(axis, 0d);
    }

    void PlaceDragged(Button b)
    {
        if (placedPosition == dragPosition) return;
        placedPosition = dragPosition;
        var from = buttons.IndexOf(b);
        if (from < 0) return;
        var margin = b.Hit.Margin;
        var start = dragPosition - grabOffset - (Vertical ? margin.Top : margin.Left);
        var own = Extent(b);
        var to = from;
        // Hit-test the final slots, including margins, even during a slide
        var pos = 0d;
        var first = 0;
        for (var i = 0; i < buttons.Count; i++)
        {
            var other = buttons[i];
            other.Slot = pos;
            pos += Extent(other);
            // Move other groups together. Allow reordering within the dragged group.
            if (settings.Group == "together" && other.App != b.App &&
                i + 1 < buttons.Count && buttons[i + 1].App == other.App) continue;
            var middle = (buttons[first].Slot + pos) / 2;
            if (i < from && start < middle && to == from) to = first;
            if (i > from && start + own > middle) to = i;
            first = i + 1;
        }
        start = Math.Clamp(start, 0, Math.Max(0, pos - own));
        if (to != from)
        {
            Move(from, to);
            pos = 0;
            foreach (var other in buttons)
            {
                if (other != b && other.Slot != pos) Slide(other, other.Slot - pos);
                other.Slot = pos;
                pos += Extent(other);
            }
        }
        b.Shift.Transitions = null;
        if (Vertical) b.Shift.Y = start - b.Slot;
        else b.Shift.X = start - b.Slot;
    }

    // Drag grouped windows together
    void Move(int from, int to)
    {
        var b = buttons[from];
        var first = from;
        var last = from;
        if (settings.Group == "together" && buttons[to].App != b.App)
        {
            while (first > 0 && buttons[first - 1].App == b.App) first--;
            while (last + 1 < buttons.Count && buttons[last + 1].App == b.App) last++;
        }
        // Move the leading edge first to keep the other indices valid
        if (to > from)
            for (var i = last; i >= first; i--) MoveOne(i, to--);
        else
            for (var i = first; i <= last; i++) MoveOne(i, to++);
    }

    void MoveOne(int from, int to)
    {
        var b = buttons[from];
        buttons.RemoveAt(from);
        buttons.Insert(to, b);
        row.Children.Move(from, to);
    }

    // Append hidden pins last
    void SavePins()
    {
        var keys = new List<string>();
        foreach (var b in buttons)
            if (b.Pin != null) keys.Add(b.Key);
        if (keys.Count < 2) return;
        var pins = PinOrder.Apply(TaskHost.Instance.Pins);
        // Compare only the pins visible here
        var next = 0;
        foreach (var pin in pins)
            if (next < keys.Count && keys[next] == pin.Key) next++;
        if (next == keys.Count) return;
        foreach (var pin in pins)
            if (!keys.Contains(pin.Key)) keys.Add(pin.Key);
        PinOrder.Set(keys);
        PinOrder.Save();
        PinWriter.Order(PinOrder.Apply(TaskHost.Instance.Pins));
        TaskHost.Instance.Reload();
        // Sync the other panels
        TaskHost.Instance.Raise();
    }

    void Release(Button b)
    {
        b.Root.SetPseudo(":pressed", false);
        if (pressed != b) return;
        var dragged = dragging;
        if (dragged)
        {
            PlaceDragged(b);
            Slide(b, 0);
            b.Hit.ZIndex = 0;
        }
        pressed = null;
        dragging = false;
        var captured = pointer;
        pointer = null;
        if (captured != null && captured.Captured == b.Hit) captured.Capture(null);
        if (!dragged) return;
        if (buttons.Contains(b)) Refresh(b);
        SavePins();
    }

    //CSS sets the bounce distance and direction. Use the icon's transform duration.
    void Bounce(Button b, bool press)
    {
        StopBounce(b);
        b.IconBox.Classes.Set("bounce", false);
        b.IconBox.Classes.Set("bounce-press", false);
        var duration = MaxTransitionMs(b.IconBox);
        if (duration <= 0) return;
        var name = press && b.Root.Classes.Contains("active") ? "bounce-press" : "bounce";
        b.IconBox.Classes.Add(name);
        b.BounceClass = name;
        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(duration);
        timer.Tick += delegate
        {
            timer.Stop();
            if (b.BounceTimer == timer) b.BounceTimer = null;
            if (b.BounceClass != null)
            {
                b.IconBox.Classes.Remove(b.BounceClass);
                b.BounceClass = null;
            }
        };
        b.BounceTimer = timer;
        timer.Start();
    }

    void StopBounce(Button b)
    {
        if (b.BounceTimer != null)
        {
            b.BounceTimer.Stop();
            b.BounceTimer = null;
        }
        if (b.BounceClass != null)
        {
            b.IconBox.Classes.Remove(b.BounceClass);
            b.BounceClass = null;
        }
    }

    static double MaxTransitionMs(Control control)
    {
        var transitions = control.Transitions;
        if (transitions == null) return 0;
        double max = 0;
        foreach (var t in transitions)
        {
            var b = t as Avalonia.Animation.TransitionBase;
            if (b == null) continue;
            var ms = b.Duration.TotalMilliseconds + b.Delay.TotalMilliseconds;
            if (ms > max) max = ms;
        }
        return max;
    }

    void Click(Button b)
    {
        if (b.Windows.Count == 0)
        {
            if (b.Pin != null) b.Pin.Open();
        }
        else if (b.Windows.Count > 1 && settings.GroupClick == "list") ShowMenu(b, WindowEntries(b.Windows));
        // Show previews immediately. The press already closed an open preview.
        else if (b.Windows.Count > 1 && settings.GroupClick == "preview" && HasPreview(b))
        {
            if (!wasOpen) ShowPreview(b);
        }
        else TaskHost.Instance.Click(b.Windows, this);
    }

    static void NewWindow(PinnedApp pin, List<TaskWindow> windows)
    {
        if (pin != null) pin.Open();
        else if (windows.Count > 0) TaskHost.Instance.NewInstance(windows[0]);
    }

    //Refresh replaces classes, so keep the part name for the CSS matcher
    static T Part<T>(string name) where T : Border, new()
    {
        var part = new T { Name = name };
        part.Classes.Add(name);
        return part;
    }

    Button BuildButton(string key, string app)
    {
        var b = new Button();
        b.Key = key;
        b.App = app;

        b.Image = new IconView();
        b.Image.VerticalAlignment = VerticalAlignment.Center;
        b.Image.HorizontalAlignment = HorizontalAlignment.Center;
        // App overlay in the upper right
        b.BadgeImage = new Image();
        RenderOptions.SetBitmapInterpolationMode(b.BadgeImage, BitmapInterpolationMode.HighQuality);
        b.BadgeImage.Stretch = Stretch.Uniform;
        b.Badge = Part<Border>("task-badge");
        b.Badge.Child = b.BadgeImage;
        b.Badge.HorizontalAlignment = HorizontalAlignment.Right;
        b.Badge.VerticalAlignment = VerticalAlignment.Top;
        b.Badge.IsHitTestVisible = false;
        b.Badge.IsVisible = false;
        var iconLayers = new Grid();
        iconLayers.HorizontalAlignment = HorizontalAlignment.Center;
        iconLayers.VerticalAlignment = VerticalAlignment.Center;
        iconLayers.Children.Add(b.Image);
        iconLayers.Children.Add(b.Badge);
        // Size the mute button from .task-mute font-size
        b.MuteIcon = new IconView();
        b.MuteIcon.HorizontalAlignment = HorizontalAlignment.Center;
        b.MuteIcon.VerticalAlignment = VerticalAlignment.Center;
        b.MuteBox = Part<ShellBox>("task-mute");
        b.MuteBox.Child = b.MuteIcon;
        b.MuteBox.HorizontalAlignment = HorizontalAlignment.Right;
        b.MuteBox.VerticalAlignment = VerticalAlignment.Bottom;
        b.MuteBox.IsVisible = false;
        // Center the speaker on the icon's lower right corner
        b.MuteBox.SizeChanged += delegate(object sender, SizeChangedEventArgs e) { b.MuteBox.RenderTransform = new TranslateTransform(e.NewSize.Width / 2, e.NewSize.Height / 2); };
        // Consume both events so mute clicks never activate the app
        b.MuteBox.PointerPressed += delegate(object sender, PointerPressedEventArgs e) { e.Handled = true; };
        b.MuteBox.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            e.Handled = true;
            if (e.InitialPressMouseButton == MouseButton.Left && b.Audio != null) AudioHost.Instance.ToggleMute(b.Audio);
        };
        iconLayers.Children.Add(b.MuteBox);
        b.IconBox = Part<Border>("task-icon");
        b.IconBox.Child = iconLayers;

        var content = new DockPanel();
        DockPanel.SetDock(b.IconBox, Dock.Left);
        content.Children.Add(b.IconBox);
        b.TitleBox = Part<Border>("task-title");
        if (settings.Show != "icons" && !Vertical)
        {
            b.Title = new TextBlock();
            b.Title.TextTrimming = TextTrimming.CharacterEllipsis;
            b.Title.VerticalAlignment = VerticalAlignment.Center;
            b.TitleBox.Child = b.Title;
            content.Children.Add(b.TitleBox);
        }

        // Keep both lines at the top even on a vertical panel
        b.Indicator = Part<Border>("task-indicator");
        b.Stack = Part<Border>("task-stack");
        var lines = new StackPanel();
        lines.VerticalAlignment = VerticalAlignment.Top;
        lines.Children.Add(b.Indicator);
        lines.Children.Add(b.Stack);

        var layers = new Grid();
        layers.Children.Add(content);
        layers.Children.Add(lines);
        b.Root = Part<ShellBox>("task");
        b.Root.Child = layers;
        b.Root.ClipToBounds = true;
        b.Hit = new ShellBox();
        b.Hit.RenderTransform = b.Shift;
        b.Hit.Background = Brushes.Transparent;
        b.Hit.Child = b.Root;
        b.Root.AttachedToVisualTree += delegate { Restyle(b); };

        DragDrop.SetAllowDrop(b.Hit, true);
        DragDrop.AddDragEnterHandler(b.Hit, delegate(object sender, DragEventArgs e) { FileDrag(b, e); });
        DragDrop.AddDragOverHandler(b.Hit, delegate(object sender, DragEventArgs e) { FileDrag(b, e); });
        DragDrop.AddDragLeaveHandler(b.Hit, delegate(object sender, DragEventArgs e) { FileDragLeave(b, e); });
        DragDrop.AddDropHandler(b.Hit, delegate(object sender, DragEventArgs e) { FileDragDrop(e); });
        b.Hit.PointerEntered += delegate { Hover(b, true); };
        b.Hit.PointerExited += delegate { Hover(b, false); };
        b.Hit.AddHandler(InputElement.PointerPressedEvent, delegate(object sender, PointerPressedEventArgs e) { wasOpen = previewed == b; ClosePreview(); }, RoutingStrategies.Tunnel);
        b.Hit.PointerPressed += delegate(object sender, PointerPressedEventArgs e) { Press(b, e); };
        b.Hit.PointerMoved += delegate(object sender, PointerEventArgs e) { Drag(b, e.GetPosition(row)); };
        b.Hit.PointerCaptureLost += delegate { Release(b); };
        b.Hit.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                if (pressed == b && dragging)
                {
                    var now = e.GetPosition(row);
                    dragPosition = Vertical ? now.Y : now.X;
                }
                // Only click on the original button after a press without a drag
                var click = pressed == b && !dragging && b.Hit.IsPointerOver;
                // Check :active before changing the window state
                if (click) Bounce(b, true);
                Release(b);
                if (click) Click(b);
            }
            else if (e.InitialPressMouseButton == MouseButton.Middle) NewWindow(b.Pin, b.Windows);
            else if (e.InitialPressMouseButton == MouseButton.Right) JumpList.Load(AppIdOf(b), delegate(List<JumpCategory> jumps) { OpenMenu(b, jumps); });
        };
        return b;
    }

    static string AppIdOf(Button b)
    {
        if (b.Pin != null) return b.Pin.Id;
        if (b.Windows.Count == 0) return "";
        var w = b.Windows[0].Info;
        return w.ShellId.Length > 0 ? w.ShellId : w.AppId;
    }

    void Hover(Button b, bool on)
    {
        if (on) hovered = b;
        else if (hovered == b) hovered = null;
        //  Wait briefly so passing over a button won't switch previews
        if (on && PreviewOpen) Rest(settings.PreviewSwitchDelay);
        else Rest(on ? settings.PreviewDelay : LeaveDelay);
    }

    // Allow time to cross the gap to the preview
    const double LeaveDelay = 250;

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

    void FileDrag(Button b, DragEventArgs e)
    {
        var files = HasFiles(e);
        e.DragEffects = files && b.Windows.Count > 0 ? DraggedEffect(e) : DragDropEffects.None;
        e.Handled = true;
        if (!files)
        {
            if (fileDragButton == b) CancelFileDrag();
            return;
        }
        if (fileDragButton == b) return;
        CancelFileDrag();
        fileDragButton = b;
        b.Root.SetPseudo(":pointerover", true);
        if (TaskHost.Instance.Log != null) TaskHost.Instance.Log("file drag: over " + b.Key + " windows=" + b.Windows.Count);
        if (b.Windows.Count == 0) return;
        double delay = b.Windows.Count > 1 ? settings.PreviewDelay : settings.DragDelay;
        fileDragTimer.Stop();
        fileDragTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(0, delay));
        fileDragTimer.Start();
    }

    void FileDragLeave(Button b, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.None;
        e.Handled = true;
        if (fileDragButton == b)
        {
            fileDragTimer.Stop();
            fileDragButton = null;
            b.Root.SetPseudo(":pointerover", false);
            if (TaskHost.Instance.Log != null) TaskHost.Instance.Log("file drag: leave " + b.Key);
        }
        if (PreviewOpen && !preview.FileDragOver) Rest(LeaveDelay);
    }

    void FileDragDrop(DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.None;
        e.Handled = true;
        if (TaskHost.Instance.Log != null) TaskHost.Instance.Log("file drag: drop");
        CancelFileDrag();
        if (PreviewOpen) Rest(LeaveDelay);
    }

    void CancelFileDrag()
    {
        if (fileDragTimer != null) fileDragTimer.Stop();
        if (fileDragButton == null) return;
        var b = fileDragButton;
        fileDragButton = null;
        b.Root.SetPseudo(":pointerover", false);
    }

    void OnFileDragTimer()
    {
        fileDragTimer.Stop();
        var b = fileDragButton;
        if (b == null || !buttons.Contains(b))
        {
            CancelFileDrag();
            return;
        }
        if (b.Windows.Count == 0)
        {
            CancelFileDrag();
            return;
        }
        if (b.Windows.Count > 1)
        {
            if (TaskHost.Instance.Log != null) TaskHost.Instance.Log("file drag: preview " + b.Key);
            ShowPreview(b, true);
            return;
        }
        var handle = b.Windows[0].Info.Handle;
        if (!Native.IsWindow(handle)) return;
        TargetButton(b.Windows[0]);
        Switcher.ActivateForDrag(handle);
    }

    void Rest(double milliseconds)
    {
        rest.Stop();
        rest.Interval = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        rest.Start();
    }

    void OnRest()
    {
        rest.Stop();
        if (PreviewOpen && preview.FileDragOver) return;
        // The pointer returned to the current preview's owner
        if (hovered != null && hovered == previewed && PreviewOpen) return;
        if (hovered != null) ShowPreview(hovered);
        else if (PreviewOpen && !preview.IsPointerOver && !preview.FileDragOver) ClosePreview();
    }

    bool HasPreview(Button b)
    {
        if (settings.Previews == "off") return false;
        return b.Windows.Count > (settings.Previews == "groups" ? 1 : 0);
    }

    void ShowPreview(Button b)
    {
        ShowPreview(b, false);
    }

    void ShowPreview(Button b, bool force)
    {
        if ((!force && !HasPreview(b)) || !buttons.Contains(b) || pressed != null ||
            TaskHost.Instance.MenuOpen || !TryButtonRect(b, out var bounds))
        {
            ClosePreview();
            return;
        }
        previewed = b;
        if (preview == null)
        {
            preview = new TaskPreview(settings, edge, screen);
            preview.PointerExited += delegate { Rest(LeaveDelay); };
            preview.FileDragLeft += delegate { Rest(LeaveDelay); };
            preview.Chosen += ClosePreview;
        }
        var panel = bounds;
        if (Panel != null) panel = Panel.PanelRect();
        preview.Display(b.Windows, PopupMenu.Against(bounds, panel, edge));
    }

    //Reopen when the pointer returns to a button
    void ClosePreview()
    {
        rest.Stop();
        hovered = null;
        previewed = null;
        if (PreviewOpen) preview.Dismiss();
    }

    void Restyle(Button b)
    {
        if (Panel == null || TopLevel.GetTopLevel(b.Root) == null) return;
        b.Root.Margin = new Thickness(b.Root.GetValue(CssProperties.MarLeftProperty), b.Root.GetValue(CssProperties.MarTopProperty), b.Root.GetValue(CssProperties.MarRightProperty), b.Root.GetValue(CssProperties.MarBottomProperty));
        PanelInput.Extend(b.Hit, b.Root, edge, Panel.HitInset);
    }

    void RefreshMutes()
    {
        foreach (var b in buttons)
            ShowMute(b);
    }

    void ShowMute(Button b)
    {
        AudioHost.AppAudio audio = null;
        if (settings.Mute == "on" && b.Windows.Count > 0)
        {
            var pids = new HashSet<uint>();
            foreach (var w in b.Windows)
                pids.Add(w.Info.Pid);
            audio = AudioHost.Instance.For(pids);
        }
        b.Audio = audio;
        b.MuteBox.IsVisible = audio != null;
        if (audio == null) return;
        // Volume and mute glyphs
        b.MuteIcon.Text = audio.Muted ? "\uE74F" : "\uE767";
        ToolTip.SetTip(b.MuteBox, audio.Muted ? Locale.Get("common.unmute") : Locale.Get("common.mute"));
        b.MuteBox.Classes.Set("muted", audio.Muted);
    }

    void RefreshBadges()
    {
        foreach (var b in buttons)
            ShowBadge(b);
    }

    void ShowBadge(Button b)
    {
        var o = settings.Badges == "on" ? AppBadge.Find(b.Windows, b.Pin) : null;
        var shown = o != null && o.Icon != null;
        b.Badge.IsVisible = shown;
        if (!shown) return;
        b.BadgeImage.Source = o.Icon;
    }

    void Refresh(Button b)
    {
        var active = false;
        var attention = false;
        var closed = b.Windows.Count == 0;
        var minimized = !closed;
        foreach (var w in b.Windows)
        {
            if (w.Info.Handle == TaskHost.Instance.Active) active = true;
            if (w.Attention) attention = true;
            if (!w.Info.Minimized) minimized = false;
        }
        var group = b.Windows.Count > 1;

        var state = "task" + (active ? " active" : "") + (attention ? " attention" : "") + (minimized ? " minimized" : "") + (group ? " group" : "")
                    + (b.Pin != null ? " pinned" : "") + (closed ? " closed" : "") + (dragging && pressed == b ? " dragged" : "") + (b.Title != null && settings.Show == "text" ? " text" : "");
        if (state != b.State)
        {
            var asks = attention && !b.Root.Classes.Contains("attention");
            b.State = state;
            b.Root.Classes.Clear();
            b.Root.Classes.AddRange(state.Split(' '));
            if (asks) Bounce(b, false);
            //  A closed app only needs the launcher icon
            if (b.Title != null && settings.Show == "text") b.IconBox.IsVisible = false;
            else b.TitleBox.IsVisible = !closed;
            b.Stack.IsVisible = group;
            Restyle(b);
        }

        var latest = closed ? null : TaskHost.Latest(b.Windows).Info;
        b.Image.Source = b.Pin != null && b.Pin.Icon != null ? b.Pin.Icon : closed ? null : latest.Icon;
        if (b.Title != null) b.Title.Text = closed ? b.Pin.Name : latest.Title;
        ToolTip.SetTip(b.Hit, HasPreview(b) ? null : Tip(b));
        ShowBadge(b);
        ShowMute(b);
    }

    static string Tip(Button b)
    {
        if (b.Windows.Count == 0) return b.Pin.Name;
        if (b.Windows.Count == 1) return b.Windows[0].Info.Title;
        var sb = new StringBuilder(NameOf(b));
        foreach (var w in b.Windows)
            sb.Append("\n\u2022 ").Append(w.Info.Title);
        return sb.ToString();
    }

    void OpenMenu(Button b, List<JumpCategory> jumps)
    {
        // The app may exit while its menu loads
        if (b.Windows.Count == 0 && b.Pin == null) return;
        var tasks = TaskHost.Instance;
        var pin = b.Pin;
        var windows = new List<TaskWindow>(b.Windows);
        var entries = new List<MenuEntry>();
        foreach (var c in jumps)
        {
            entries.Add(new MenuEntry(c.Title, null));
            foreach (var j in c.Items)
            {
                var entry = j.Separator ? MenuEntry.Line() : new MenuEntry(j.Title, j.Open);
                entry.Icon = j.Icon;
                entries.Add(entry);
            }
        }
        if (jumps.Count > 0) entries.Add(MenuEntry.Line());
        if (windows.Count > 1)
        {
            entries.AddRange(WindowEntries(windows));
            entries.Add(MenuEntry.Line());
        }
        if (windows.Count == 0)
        {
            var open = new MenuEntry(Locale.Format("common.open-item", pin.Name), pin.Open);
            open.Icon = pin.Icon;
            entries.Add(open);
            entries.Add(PinEntry(pin, null));
            ShowMenu(b, entries);
            return;
        }
        entries.Add(new MenuEntry(Locale.Get("tasks.new-window"), delegate { NewWindow(pin, windows); }, "window-new"));
        entries.Add(PinEntry(pin, windows[0].Info));
        entries.Add(MenuEntry.Line());
        if (windows.Count == 1)
        {
            var w = windows[0];
            var minimized = w.Info.Minimized;
            var maximized = !minimized && WindowList.IsMaximized(w.Info.Handle);
            if (minimized || maximized) entries.Add(new MenuEntry(Locale.Get("tasks.restore"), delegate { TargetButton(w); tasks.Restore(w); }, "window-restore"));
            if (!minimized) entries.Add(new MenuEntry(Locale.Get("tasks.minimize"), delegate { TargetButton(w); tasks.Minimize(w); }, "window-minimize"));
            if (!maximized) entries.Add(new MenuEntry(Locale.Get("tasks.maximize"), delegate { TargetButton(w); tasks.Maximize(w); }, "window-maximize"));
            entries.Add(new MenuEntry(Locale.Get("tasks.close"), delegate { tasks.CloseWindow(w); }, "window-close"));
        }
        else
        {
            entries.Add(new MenuEntry(Locale.Get("tasks.minimize-all"), delegate { windows.ForEach(w => { TargetButton(w); tasks.Minimize(w); }); }, "window-minimize"));
            entries.Add(new MenuEntry(Locale.Get("tasks.close-all"), delegate { windows.ForEach(tasks.CloseWindow); }, "window-close"));
        }
        entries.Add(new MenuEntry(Locale.Get("tasks.end"), delegate { tasks.EndTask(windows); }, "process-stop"));
        ShowMenu(b, entries);
    }

    // No pin for unpinned apps or in opened-only mode
    static MenuEntry PinEntry(PinnedApp pin, WindowInfo window)
    {
        var app = pin ?? PinWriter.Of(window);
        var pinned = pin ?? PinWriter.Match(TaskHost.Instance.Pins, app);
        if (pinned != null) return new MenuEntry(Locale.Get("common.unpin-taskbar"), delegate
        {
            PinWriter.Unpin(pinned);
            TaskHost.Instance.Reload();
        }, "unpin");
        return new MenuEntry(Locale.Get("common.pin-taskbar"), delegate
        {
            PinWriter.Pin(app);
            TaskHost.Instance.Reload();
        }, "pin");
    }

    List<MenuEntry> WindowEntries(List<TaskWindow> windows)
    {
        var entries = new List<MenuEntry>();
        foreach (var w in windows)
        {
            var entry = new MenuEntry(w.Info.Title, delegate { TargetButton(w); Switcher.Activate(w.Info.Handle); });
            entry.Icon = w.Info.Icon;
            entries.Add(entry);
        }
        return entries;
    }

    void ShowMenu(Button b, List<MenuEntry> entries)
    {
        //The button might have disappeared
        if (!TryButtonRect(b, out var bounds)) return;
        var menu = new PopupMenu(entries);
        TaskHost.Instance.MenuOpen = true;
        menu.Closed += delegate { TaskHost.Instance.MenuOpen = false; };
        menu.ShowAt(bounds, edge, screen);
    }
}
