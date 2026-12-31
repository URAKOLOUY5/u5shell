using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace u5shell;

public partial class OverlayWindow : Window
{
    public int TimeoutSeconds = 10;
    public int AnimationMs = 400;
    public int MaxCards = 50;

    ScrollArea area;
    public static OverlayWindow Instance;

    string mode = "primary";
    string modeKey = "";
    string cloneScreen;
    readonly List<OverlayWindow> clones = new List<OverlayWindow>();
    Win32Properties.CustomWindowStylesCallback styles;
    readonly Dictionary<Border, CancellationTokenSource> opacityMotions = new Dictionary<Border, CancellationTokenSource>();
    readonly Dictionary<Border, CancellationTokenSource> heightMotions = new Dictionary<Border, CancellationTokenSource>();
    readonly Dictionary<Border, DispatcherTimer> timers = new Dictionary<Border, DispatcherTimer>();
    bool closed;

    public OverlayWindow() : this(false)
    {
    }

    OverlayWindow(bool clone)
    {
        if (!clone) Instance = this;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new WindowTransparencyLevel[] { WindowTransparencyLevel.Transparent };
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Height;
        Position = new PixelPoint(-20000, -20000);
        Classes.Add("notification-overlay");
        InitializeComponent();
        WindowTheme.Attach(this, "notification");
        Content = null;
        area = new ScrollArea(Stack, "notification-scroll");
        Content = area.Root;
        area.View.ScrollChanged += delegate { Stack.Background = area.View.ScrollBarMaximum.Y > 0 ? ScrollArea.Touchable : null; };
        area.View.AddHandler(InputElement.PointerWheelChangedEvent, new EventHandler<PointerWheelEventArgs>(delegate(object sender, PointerWheelEventArgs e)
        {
            e.Handled = true;
            var offset = area.View.Offset;
            var max = area.View.ScrollBarMaximum.Y;
            area.View.Offset = new Vector(offset.X, Math.Max(0, Math.Min(max, offset.Y - e.Delta.Y * 120)));
        }), RoutingStrategies.Tunnel);
        styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_NOACTIVATE | (uint)Native.WS_EX_TOOLWINDOW); };
        Win32Properties.AddWindowStylesCallback(this, styles);
        Opened += delegate { Reposition(); };
        SizeChanged += OnSizeChanged;
        Closed += OnClosed;
        Reposition();
    }

    void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Reposition();
    }

    void OnClosed(object sender, EventArgs e)
    {
        closed = true;
        foreach (var cts in new List<CancellationTokenSource>(opacityMotions.Values)) cts.Cancel();
        opacityMotions.Clear();
        foreach (var cts in new List<CancellationTokenSource>(heightMotions.Values)) cts.Cancel();
        heightMotions.Clear();
        foreach (var timer in new List<DispatcherTimer>(timers.Values)) timer.Stop();
        timers.Clear();
        if (styles != null)
        {
            Win32Window.RemoveStylesCallback(this, styles);
            styles = null;
        }
        if (this == Instance)
        {
            var list = new List<OverlayWindow>(clones);
            clones.Clear();
            foreach (var c in list) c.Close();
        }
    }

    public void SetTarget(string value)
    {
        var v = (value ?? "primary").Trim().ToLowerInvariant();
        int n;
        if (v != "clone" && !int.TryParse(v, out n)) v = "primary";
        var screens = ScreenService.All;
        var key = v + "/" + screens.Count;
        if (key == modeKey) return;
        modeKey = key;
        mode = v;

        foreach (var c in clones) c.Close();
        clones.Clear();
        if (mode == "clone")
            foreach (var s in screens)
            {
                if (s.Primary) continue;
                var c = new OverlayWindow(true);
                c.cloneScreen = s.DeviceName;
                clones.Add(c);
            }
        Reposition();
    }

    ScreenInfo TargetScreen()
    {
        var all = ScreenService.All;
        if (cloneScreen != null)
            foreach (var s in all)
                if (s.DeviceName == cloneScreen) return s;
        int n;
        if (cloneScreen == null && int.TryParse(mode, out n) && n >= 1 && n <= all.Count) return all[n - 1];
        foreach (var s in all)
            if (s.Primary) return s;
        return all.Count > 0 ? all[0] : null;
    }

    bool AnyHover()
    {
        if (area.Root.IsPointerOver) return true;
        foreach (var c in clones)
            if (c.area.Root.IsPointerOver) return true;
        return false;
    }

    public void SetFocusable(bool on)
    {
        var h = Win32Window.Handle(this);
        if (h == IntPtr.Zero) return;
        var ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        if (on) ex = ex & ~Native.WS_EX_NOACTIVATE;
        else ex = ex | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex);
        if (on) Activate();
    }

    void Reposition()
    {
        var target = TargetScreen();
        if (target == null) return;
        var scale = RenderScaling;
        if (scale <= 0) scale = target.Scaling > 0 ? target.Scaling : 1;
        var width = Bounds.Width;
        if (width <= 0) width = ClientSize.Width;
        var x = (int)(target.WorkRight - width * scale - 8 * scale);
        var y = (int)(target.WorkTop + 8 * scale);
        var h = Win32Window.Handle(this);
        if (h != IntPtr.Zero) Native.SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        area.Root.MaxHeight = Math.Max(100, target.WorkHeight / scale - 16);
    }

    double CardWidth()
    {
        var width = Bounds.Width;
        if (width <= 0) width = ClientSize.Width;
        if (width <= 0 && !double.IsNaN(Width)) width = Width;
        if (width <= 0) width = 380;
        return width;
    }

    void KeepPlace(Border row, double change)
    {
        var offset = area.View.Offset.Y;
        if (change == 0 || offset <= 0) return;
        var p = row.TranslatePoint(new Point(0, 0), area.View) ?? new Point(0, 0);
        if (p.Y < 0) area.View.Offset = new Vector(area.View.Offset.X, offset + change);
    }

    bool desktopHidden;

    internal void SetDesktopHidden(bool hidden)
    {
        if (closed) return;
        desktopHidden = hidden;
        foreach (var c in clones) c.SetDesktopHidden(hidden);
        if (hidden && IsVisible) Hide();
        if (!hidden && !IsVisible && Stack.Children.Count > 0) Show();
    }

    public void Push(NotificationItem n)
    {
        NotificationStore.Add(n);
        if (NotificationStore.DoNotDisturb) return;
        ToastSound.Play(n);
        if (desktopHidden) return;
        AddCard(n);
        foreach (var c in clones) c.AddCard(n);
    }

    void StopTimer(Border card)
    {
        DispatcherTimer timer;
        if (!timers.TryGetValue(card, out timer)) return;
        timers.Remove(card);
        timer.Stop();
    }

    void StopOpacity(Border card)
    {
        CancellationTokenSource cts;
        if (!opacityMotions.TryGetValue(card, out cts)) return;
        var o = card.Opacity;
        opacityMotions.Remove(card);
        cts.Cancel();
        card.Opacity = o;
    }

    void StopHeight(Border row)
    {
        CancellationTokenSource cts;
        if (!heightMotions.TryGetValue(row, out cts)) return;
        var h = row.Bounds.Height;
        heightMotions.Remove(row);
        cts.Cancel();
        row.Height = h;
    }

    Animation MakeAnimation(AvaloniaProperty property, double from, double to, int delay)
    {
        var animation = new Animation();
        animation.Duration = TimeSpan.FromMilliseconds(AnimationMs);
        animation.Delay = TimeSpan.FromMilliseconds(delay);
        animation.Easing = new QuinticEaseOut();
        animation.FillMode = FillMode.Forward;
        var first = new KeyFrame();
        first.Cue = new Cue(0);
        first.Setters.Add(new Setter(property, from));
        var last = new KeyFrame();
        last.Cue = new Cue(1);
        last.Setters.Add(new Setter(property, to));
        animation.Children.Add(first);
        animation.Children.Add(last);
        return animation;
    }

    Transitions ShiftTransitions()
    {
        var transition = new DoubleTransition();
        transition.Property = TranslateTransform.XProperty;
        transition.Duration = TimeSpan.FromMilliseconds(AnimationMs);
        transition.Easing = new QuinticEaseOut();
        var transitions = new Transitions();
        transitions.Add(transition);
        return transitions;
    }

    async void RunAnimation(Animatable target, Animation animation, CancellationTokenSource cts, Action completed)
    {
        try
        {
            await animation.RunAsync(target, cts.Token);
        }
        catch (Exception)
        {
        }
        if (cts.IsCancellationRequested || closed) return;
        if (completed != null) completed();
    }

    void AnimateOpacity(Border card, double from, double to)
    {
        Backdrop.Wake(card);
        StopOpacity(card);
        if (AnimationMs <= 0)
        {
            card.Opacity = to;
            return;
        }
        var cts = new CancellationTokenSource();
        opacityMotions[card] = cts;
        var animation = MakeAnimation(Visual.OpacityProperty, from, to, 0);
        RunAnimation(card, animation, cts, delegate
        {
            if (opacityMotions.ContainsKey(card) && opacityMotions[card] == cts) opacityMotions.Remove(card);
            if (!closed) card.Opacity = to;
        });
    }

    void StartGrow(Border row, double full)
    {
        StopHeight(row);
        if (AnimationMs <= 0)
        {
            row.Height = double.NaN;
            return;
        }
        row.Height = 0;
        var cts = new CancellationTokenSource();
        heightMotions[row] = cts;
        var animation = MakeAnimation(Layoutable.HeightProperty, 0, full, 0);
        RunAnimation(row, animation, cts, delegate
        {
            if (heightMotions.ContainsKey(row) && heightMotions[row] == cts) heightMotions.Remove(row);
            if (row.Tag != null) return;
            row.Height = double.NaN;
        });
    }

    void StartShrink(Border row, double from, Action removed)
    {
        if (AnimationMs <= 0)
        {
            row.Height = 0;
            if (removed != null) removed();
            return;
        }
        var cts = new CancellationTokenSource();
        heightMotions[row] = cts;
        row.Height = from;
        var animation = MakeAnimation(Layoutable.HeightProperty, from, 0, AnimationMs / 2);
        RunAnimation(row, animation, cts, delegate
        {
            if (heightMotions.ContainsKey(row) && heightMotions[row] == cts) heightMotions.Remove(row);
            if (removed != null) removed();
        });
    }

    void AddCard(NotificationItem n)
    {
        var card = BuildCard(n, Dismiss, false);
        card.Tag = n;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Opacity = 0;
        var shift = new TranslateTransform();
        card.RenderTransform = shift;

        var row = new Border();
        row.ClipToBounds = true;
        row.Child = card;
        row.Height = 0;
        row.SizeChanged += delegate(object sender, SizeChangedEventArgs e) { KeepPlace(row, e.NewSize.Height - e.PreviousSize.Height); };
        Stack.Children.Insert(0, row);

        while (Stack.Children.Count > MaxCards)
            Stack.Children.RemoveAt(Stack.Children.Count - 1);

        if (!IsVisible) Show();
        UpdateLayout();
        var width = CardWidth();
        shift.X = width;
        Reposition();
        if (!area.Root.IsPointerOver)
        {
            area.View.Offset = new Vector(0, 0);
            area.View.UpdateLayout();
        }
        var h = Win32Window.Handle(this);
        if (h != IntPtr.Zero) Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

        card.Measure(new Size(width, double.PositiveInfinity));
        var full = card.DesiredSize.Height;

        StartGrow(row, full);
        AnimateOpacity(card, 0, 1);
        if (AnimationMs <= 0) shift.X = 0;
        else
        {
            shift.Transitions = ShiftTransitions();
            shift.X = 0;
        }

        AttachSwipe(card, row, shift, this, delegate { return CardWidth(); }, Dismiss, delegate
        {
            NotificationStore.Remove(n);
            Activate(n);
        });

        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromSeconds(TimeoutSeconds);
        timer.Tick += delegate
        {
            timer.Stop();
            if (card.IsKeyboardFocusWithin || AnyHover())
            {
                timer.Start();
                return;
            }
            Dismiss(card);
        };
        card.PointerEntered += delegate { timer.Stop(); };
        card.PointerExited += delegate { timer.Start(); };
        timers[card] = timer;
        timer.Start();
    }

    public void AttachSwipe(Border card, Border row, TranslateTransform shift, Visual space, double width, Action<Border> dismiss, Action click)
    {
        AttachSwipe(card, row, shift, space, delegate { return width; }, dismiss, click);
    }

    public void AttachSwipe(Border card, Border row, TranslateTransform shift, Visual space, Func<double> width, Action<Border> dismiss, Action click)
    {
        var start = new Point();
        var down = false;
        var moved = false;

        card.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (row.Tag != null) return;
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            var x = shift.X;
            var o = card.Opacity;
            shift.Transitions = null;
            shift.X = x;
            StopOpacity(card);
            card.Opacity = o;
            start = e.GetPosition(space);
            down = true;
            moved = false;
            e.Pointer.Capture(card);
        };

        card.PointerMoved += delegate(object sender, PointerEventArgs e)
        {
            if (!down) return;
            var dx = e.GetPosition(space).X - start.X;
            if (Math.Abs(dx) > 4) moved = true;
            if (!moved) return;
            if (dx < 0) dx = dx * 0.2;
            shift.X = dx;
            var w = width();
            var fade = w > 0 ? 1 - dx / w : 1;
            if (fade < 0.3) fade = 0.3;
            if (fade > 1) fade = 1;
            card.Opacity = fade;
        };

        card.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (!down) return;
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            down = false;
            e.Pointer.Capture(null);
            if (!moved)
            {
                click();
                dismiss(card);
                return;
            }
            var w = width();
            if (shift.X > w * 0.3)
            {
                dismiss(card);
                return;
            }
            if (AnimationMs <= 0) shift.X = 0;
            else
            {
                shift.Transitions = ShiftTransitions();
                shift.X = 0;
            }
            AnimateOpacity(card, card.Opacity, 1);
        };
        card.PointerCaptureLost += delegate { down = false; };
    }

    void Dismiss(Border card)
    {
        var main = Instance;
        var n = card.Tag as NotificationItem;
        var all = new List<OverlayWindow>();
        if (main != null) all.Add(main);
        if (main != null) all.AddRange(main.clones);
        foreach (var w in all)
        {
            if (w == this) continue;
            var other = n == null ? null : w.FindCard(n);
            if (other != null) w.DismissOwn(other);
        }
        DismissOwn(card);
    }

    Border FindCard(NotificationItem n)
    {
        foreach (var e in Stack.Children)
        {
            var row = e as Border;
            var c = row == null ? null : row.Child as Border;
            if (c != null && c.Tag == n) return c;
        }
        return null;
    }

    void DismissOwn(Border card)
    {
        var row = card.Parent as Border;
        if (row == null) return;
        SlideOut(card, CardWidth(), delegate
        {
            Stack.Children.Remove(row);
            if (Stack.Children.Count == 0) Hide();
        });
    }

    public void SlideOut(Border card, double width, Action removed)
    {
        var row = card.Parent as Border;
        if (row == null) return;
        if (row.Tag != null) return;
        row.Tag = "closing";
        StopTimer(card);

        var shift = card.RenderTransform as TranslateTransform;
        if (shift != null)
        {
            var fromX = shift.X;
            shift.Transitions = null;
            shift.X = fromX;
            if (AnimationMs <= 0) shift.X = width;
            else
            {
                shift.Transitions = ShiftTransitions();
                shift.X = width;
            }
        }

        AnimateOpacity(card, card.Opacity, 0);

        var height = row.Bounds.Height;
        StopHeight(row);
        row.Height = height;
        StartShrink(row, height, removed);
    }

    public void Activate(NotificationItem n)
    {
        if (n.Clicked != null) n.Clicked();
        else Activation.Toast(n, n.LaunchType, n.Launch, null);
    }

    void RunAction(ActionItem a)
    {
        try
        {
            var psi = new ProcessStartInfo(a.Command);
            psi.Arguments = a.Args;
            psi.UseShellExecute = true;
            Process.Start(psi);
        }
        catch (Exception)
        {
        }
    }

    void Fire(NotificationItem n, ActionItem a, Dictionary<string, string> inputs)
    {
        NotificationStore.Remove(n);
        if (a.IsToast) Activation.Toast(n, a.ActivationType, a.ToastArgs, inputs);
        else RunAction(a);
    }

    ImageBrush PictureBrush(IImage image)
    {
        var brush = new ImageBrush();
        brush.Source = image as IImageBrushSource;
        brush.Stretch = Stretch.UniformToFill;
        return brush;
    }

    Border Picture(IImage source, bool circle)
    {
        var pic = new Border();
        pic.Classes.Add("notification-picture");
        if (circle) pic.Classes.Add("circle");
        pic.Background = PictureBrush(source);
        return pic;
    }

    Border LetterAvatar(string app)
    {
        var letter = "?";
        var hash = 0;
        if (app != null && app.Length > 0)
        {
            letter = app.Substring(0, 1).ToUpper();
            foreach (var c in app) hash = hash * 31 + c;
        }
        double hue = Math.Abs(hash) % 360;
        var back = FromHsv(hue, 0.45, 0.62);

        var text = new TextBlock();
        text.Classes.Add("notification-avatar-text");
        text.Text = letter;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;

        var pic = new Border();
        pic.Classes.Add("notification-avatar");
        pic.Background = new SolidColorBrush(back);
        pic.Child = text;
        return pic;
    }

    Color FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        var m = v - c;
        double r = 0;
        double g = 0;
        double b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    Action dimNewest;

    public Border BuildCard(NotificationItem n, Action<Border> dismiss, bool center)
    {
        var newest = NotificationStore.Items.Count > 0 && NotificationStore.Items[0] == n;

        var stack = new StackPanel();

        if (n.Hero != null)
        {
            var hero = new Border();
            hero.Classes.Add("notification-hero");
            hero.Background = PictureBrush(n.Hero);
            stack.Children.Add(hero);
        }

        var title = new TextBlock();
        title.Classes.Add("notification-title");
        title.Text = n.Title;
        title.TextWrapping = TextWrapping.Wrap;

        var texts = new StackPanel();
        texts.Classes.Add("notification-texts");
        texts.VerticalAlignment = VerticalAlignment.Center;
        texts.Children.Add(title);

        if (n.Body.Length > 0)
        {
            var body = new TextBlock();
            body.Classes.Add("notification-body");
            body.Text = n.Body;
            body.TextWrapping = TextWrapping.Wrap;
            body.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(body);
        }

        if (n.Attribution.Length > 0)
        {
            var attribution = new TextBlock();
            attribution.Classes.Add("notification-attribution");
            attribution.Text = n.Attribution;
            attribution.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(attribution);
        }

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var primary = n.Image ?? n.Icon;
        var letterAvatar = primary == null && n.Aumid != null && n.Aumid.Length > 0;
        if (primary != null || letterAvatar)
        {
            var host = new Grid();
            host.Classes.Add("notification-icon-host");
            host.VerticalAlignment = VerticalAlignment.Top;
            if (letterAvatar) host.Children.Add(LetterAvatar(n.App));
            else host.Children.Add(Picture(primary, n.Image != null ? n.ImageCircle : false));
            if (n.Image != null && n.Icon != null)
            {
                var small = Picture(n.Icon, false);
                small.Classes.Add("small");
                small.HorizontalAlignment = HorizontalAlignment.Right;
                small.VerticalAlignment = VerticalAlignment.Bottom;
                host.Children.Add(small);
            }
            Grid.SetColumn(host, 0);
            content.Children.Add(host);
        }
        Grid.SetColumn(texts, 1);
        content.Children.Add(texts);
        stack.Children.Add(content);

        if (n.Inline != null)
        {
            var ratio = n.Inline.Size.Width > 0 ? n.Inline.Size.Height / n.Inline.Size.Width : 0;
            var inline = new Border();
            inline.Classes.Add("notification-inline");
            inline.Background = PictureBrush(n.Inline);
            inline.SizeChanged += delegate(object sender, SizeChangedEventArgs e)
            {
                var w = e.NewSize.Width;
                if (w <= 0) return;
                var cap = inline.MaxHeight;
                if (double.IsNaN(cap) || cap <= 0) cap = double.PositiveInfinity;
                var h = Math.Min(cap, w * ratio);
                if (double.IsNaN(inline.Height) || Math.Abs(inline.Height - h) > 0.01) inline.Height = h;
            };
            stack.Children.Add(inline);
        }

        var card = new ShellBox();
        card.Classes.Add("notification");
        card.Classes.Add(newest ? "new" : "old");

        var inputs = new Dictionary<string, string>();
        ActionItem sendAction = null;
        TextBox box = null;
        if (n.Inputs.Count > 0)
        {
            var input = n.Inputs[0];
            foreach (var a in n.Actions)
            {
                if (a.InputId == input.Id)
                {
                    sendAction = a;
                    break;
                }
            }

            box = new TextBox { Text = "" };
            box.Classes.Add("notification-reply-field");
            box.AcceptsReturn = false;

            var hint = new TextBlock();
            hint.Classes.Add("notification-reply-hint");
            hint.Text = input.Placeholder.Length > 0 ? input.Placeholder : Locale.Get("notifications.reply");
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.IsHitTestVisible = false;
            box.TextChanged += delegate { hint.IsVisible = box.Text.Length == 0; };

            var boxHost = new Grid();
            boxHost.Children.Add(box);
            boxHost.Children.Add(hint);

            var boxBorder = new ShellBox();
            boxBorder.Classes.Add("notification-reply");
            boxBorder.Child = boxHost;

            var row = new Grid();
            row.Classes.Add("notification-reply-row");
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(boxBorder, 0);
            row.Children.Add(boxBorder);

            if (sendAction != null)
            {
                var send = BuildButton(card, n, sendAction, inputs, box, input.Id, dismiss);
                send.Classes.Add("send");
                Grid.SetColumn(send, 1);
                row.Children.Add(send);
            }

            row.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) e.Handled = true;
            };
            box.AddHandler(InputElement.PointerPressedEvent, new EventHandler<PointerPressedEventArgs>(delegate(object sender, PointerPressedEventArgs e)
            {
                if (!e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) return;
                if (!center) SetFocusable(true);
                box.Focus();
            }), RoutingStrategies.Tunnel);
            box.LostFocus += delegate { if (!center) SetFocusable(false); };
            var enterAction = sendAction;
            var enterId = input.Id;
            box.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    if (!center) dismiss(card);
                    return;
                }
                if (e.Key != Key.Enter) return;
                if (enterAction == null || box.Text.Length == 0) return;
                inputs[enterId] = box.Text;
                Fire(n, enterAction, inputs);
                dismiss(card);
            };
            stack.Children.Add(row);
        }

        var buttons = new UniformGrid();
        buttons.Classes.Add("notification-actions");
        buttons.Rows = 1;
        foreach (var action in n.Actions)
        {
            if (action == sendAction) continue;
            buttons.Children.Add(BuildButton(card, n, action, inputs, null, null, dismiss));
        }
        if (buttons.Children.Count > 0) stack.Children.Add(buttons);

        var cross = new TextBlock();
        cross.Text = "\u2715";
        cross.HorizontalAlignment = HorizontalAlignment.Center;
        cross.VerticalAlignment = VerticalAlignment.Center;

        var close = new ShellBox();
        close.Classes.Add("notification-close");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Child = cross;
        close.Cursor = new Cursor(StandardCursorType.Hand);
        close.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(close).Properties.IsLeftButtonPressed) e.Handled = true;
        };
        close.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            dismiss(card);
        };

        var grid = new Grid();
        grid.Children.Add(stack);
        grid.Children.Add(close);
        card.Child = grid;
        card.Cursor = new Cursor(StandardCursorType.Hand);

        if (newest && !center)
        {
            var previous = dimNewest;
            if (previous != null) previous();
            dimNewest = delegate
            {
                card.Classes.Set("new", false);
                card.Classes.Set("old", true);
            };
        }
        return card;
    }

    ShellBox BuildButton(Border card, NotificationItem n, ActionItem action, Dictionary<string, string> inputs, TextBox box, string inputId, Action<Border> dismiss)
    {
        var label = new TextBlock();
        label.Text = action.Label;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.TextTrimming = TextTrimming.CharacterEllipsis;

        var button = new ShellBox();
        button.Classes.Add("notification-action");
        button.Child = label;
        button.Cursor = new Cursor(StandardCursorType.Hand);
        button.PointerPressed += delegate(object sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) e.Handled = true;
        };
        button.PointerReleased += delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            if (box != null)
            {
                if (box.Text.Length == 0) return;
                inputs[inputId] = box.Text;
            }
            Fire(n, action, inputs);
            dismiss(card);
        };
        return button;
    }
}
