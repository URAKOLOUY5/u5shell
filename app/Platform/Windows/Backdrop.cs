using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Win32;
using Windows.Graphics.Effects;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using Visual = Avalonia.Visual;

namespace u5shell;

internal readonly record struct BackdropFilter(double Blur, double Saturation);

internal sealed class Backdrop
{
    internal static readonly AttachedProperty<BackdropFilter?> FilterProperty =
        AvaloniaProperty.RegisterAttached<Visual, BackdropFilter?>("BackdropFilter", typeof(Backdrop));

    static readonly Dictionary<Window, Backdrop> windows = new();
    static DispatcherQueueController queue;
    static Compositor compositor;
    static bool unavailable;
    static bool enabled = ReadTransparency();

    static bool ReadTransparency()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        return Registry.GetValue(key, "EnableTransparency", 1) is not 0;
    }

    internal static void RefreshTransparency()
    {
        var next = ReadTransparency();
        if (next == enabled) return;
        enabled = next;
        foreach (var backdrop in windows.Values)
            backdrop.FollowWindow();
    }

    sealed class Pane
    {
        public Visual Element;
        public int Depth;
        public SpriteVisual Sprite;
        public CompositionRoundedRectangleGeometry Shape;
        public Rect Area;
        public Rect Bounds;
        public CornerRadius Radius;
        public double Opacity;
        public double Scale;
    }

    readonly Window owner;
    readonly List<Pane> panes = new();
    readonly Dictionary<BackdropFilter, CompositionEffectBrush> brushes = new();
    readonly Win32Properties.CustomWndProcHookCallback hook;
    nint host;
    nint window;
    DesktopWindowTarget target;
    ContainerVisual root;
    bool following;
    int stillFrames;

    static Backdrop()
    {
        FilterProperty.Changed.AddClassHandler<Visual>(OnFilterChanged);
    }

    static void OnFilterChanged(Visual visual, AvaloniaPropertyChangedEventArgs e)
    {
        visual.AttachedToVisualTree -= OnAttached;
        visual.DetachedFromVisualTree -= OnDetached;
        Untrack(visual);
        if (e.NewValue == null) return;
        visual.AttachedToVisualTree += OnAttached;
        visual.DetachedFromVisualTree += OnDetached;
        if (visual.IsAttachedToVisualTree()) Track(visual);
    }

    static void OnAttached(object sender, VisualTreeAttachmentEventArgs e) => Track((Visual)sender);
    static void OnDetached(object sender, VisualTreeAttachmentEventArgs e) => Untrack((Visual)sender);

    static void Track(Visual visual)
    {
        if (TopLevel.GetTopLevel(visual) is not Window owner) return;
        if (!windows.TryGetValue(owner, out var backdrop))
        {
            if (owner.TryGetPlatformHandle()?.HandleDescriptor != "HWND") return;
            backdrop = new Backdrop(owner);
            windows.Add(owner, backdrop);
        }
        backdrop.Add(visual);
    }

    static void Untrack(Visual visual)
    {
        foreach (var backdrop in windows.Values)
            backdrop.Remove(visual);
    }

    internal static void Wake(Visual visual)
    {
        if (TopLevel.GetTopLevel(visual) is Window w && windows.TryGetValue(w, out var backdrop))
            backdrop.FollowFrames();
    }

    Backdrop(Window owner)
    {
        this.owner = owner;
        hook = OnHostMessage;
        owner.Closed += OnClosed;
        owner.LayoutUpdated += OnLayout;
        host = Win32Window.Handle(owner);
        if (host == 0 || unavailable) return;
        try
        {
            if (compositor == null)
            {
                queue = DispatcherQueueController.CreateOnDedicatedThread();
                var ready = new TaskCompletionSource<Compositor>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!queue.DispatcherQueue.TryEnqueue(() =>
                {
                    try { ready.SetResult(new Compositor()); }
                    catch (Exception ex) { ready.SetException(ex); }
                })) throw new InvalidOperationException("Composition queue unavailable");
                compositor = ready.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            }

            window = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_LAYERED |
                Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW, "Static", "u5shell.Backdrop",
                WS_POPUP, 0, 0, 1, 1, 0, 0, 0, 0);
            if (window == 0) return;
            var interop = (ICompositorDesktopInterop)Marshal.GetObjectForIUnknown(((IWinRTObject)compositor).NativeObject.ThisPtr);
            var ptr = interop.CreateDesktopWindowTarget(window, true);
            try { target = DesktopWindowTarget.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }
            root = compositor.CreateContainerVisual();
            target.Root = root;
            Win32Window.AddHook(owner, hook);
        }
        catch (Exception ex)
        {
            unavailable = true;
            System.Diagnostics.Trace.TraceError("Backdrop initialization failed: {0}", ex);
            Release();
        }
    }

    CompositionEffectBrush Brush(BackdropFilter filter)
    {
        if (brushes.TryGetValue(filter, out var brush)) return brush;
        IGraphicsEffectSource source = new CompositionEffectSourceParameter("source");
        IGraphicsEffect effect = Effect.GaussianBlur((float)Math.Min(250, filter.Blur), source);
        if (filter.Saturation != 1)
            effect = Effect.Saturation((float)filter.Saturation, (IGraphicsEffectSource)effect);
        using var factory = compositor.CreateEffectFactory(effect);
        brush = factory.CreateBrush();
        brush.SetSourceParameter("source", compositor.CreateBackdropBrush());
        brushes.Add(filter, brush);
        return brush;
    }

    void Add(Visual element)
    {
        if (root == null || panes.Exists(p => p.Element == element)) return;
        Pane pane = new() { Element = element };
        for (var v = element; v != null && v != owner; v = v.GetVisualParent()) pane.Depth++;
        pane.Shape = compositor.CreateRoundedRectangleGeometry();
        pane.Sprite = compositor.CreateSpriteVisual();
        pane.Sprite.Clip = compositor.CreateGeometricClip(pane.Shape);

        //Use the parent's backdrop for child panels
        var index = panes.FindIndex(p => p.Depth > pane.Depth);
        if (index < 0)
        {
            root.Children.InsertAtTop(pane.Sprite);
            panes.Add(pane);
        }
        else
        {
            root.Children.InsertBelow(pane.Sprite, panes[index].Sprite);
            panes.Insert(index, pane);
        }
        element.PropertyChanged += OnPaneChanged;
        FollowFrames();
    }

    void Remove(Visual element)
    {
        var index = panes.FindIndex(p => p.Element == element);
        if (index < 0) return;
        var pane = panes[index];
        panes.RemoveAt(index);
        element.PropertyChanged -= OnPaneChanged;
        root.Children.Remove(pane.Sprite);
        pane.Sprite.Dispose();
        pane.Shape.Dispose();
        if (panes.Count == 0)
        {
            foreach (var brush in brushes.Values) brush.Dispose();
            brushes.Clear();
            FollowWindow();
        }
    }

    void OnPaneChanged(object sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.OpacityProperty || e.Property == Visual.RenderTransformProperty ||
            e.Property == Visual.IsVisibleProperty || e.Property == Border.CornerRadiusProperty)
            FollowFrames();
    }

    void OnLayout(object sender, EventArgs e)
    {
        if (Sync()) FollowFrames();
    }

    void FollowFrames()
    {
        if (root == null || panes.Count == 0) return;
        stillFrames = 0;
        if (following) return;
        following = true;
        owner.RequestAnimationFrame(OnFrame);
    }

    void OnFrame(TimeSpan time)
    {
        if (!following) return;
        if (Sync()) stillFrames = 0;
        else stillFrames++;
        FollowWindow(allowShow: true);
        if (stillFrames < 4 && panes.Count > 0) owner.RequestAnimationFrame(OnFrame);
        else following = false;
    }

    bool Sync()
    {
        var changed = false;
        foreach (var pane in panes) changed |= Place(pane);
        return changed;
    }

    bool LaidOut()
    {
        foreach (var pane in panes)
            if (pane.Area.Width > 0 && pane.Area.Height > 0) return true;
        return false;
    }

    internal static Rect VisibleArea(Visual element, out Rect bounds)
    {
        bounds = default;
        if (!element.IsEffectivelyVisible || element.GetTransformedBounds() is not { } transformed) return default;
        bounds = transformed.Bounds.TransformToAABB(transformed.Transform);
        var area = bounds.Intersect(transformed.Clip);
        var top = TopLevel.GetTopLevel(element);
        if (top != null) area = area.Intersect(new Rect(top.ClientSize));
        return area;
    }

    bool Place(Pane pane)
    {
        var element = pane.Element;
        var area = VisibleArea(element, out var bounds);
        var opacity = owner.Opacity;
        for (var v = element; v != null && v != owner; v = v.GetVisualParent()) opacity *= v.Opacity;
        var radius = element is Border border ? border.CornerRadius : default;
        var scale = owner.RenderScaling;
        if (area == pane.Area && bounds == pane.Bounds && opacity == pane.Opacity &&
            scale == pane.Scale && radius == pane.Radius) return false;

        if (scale != pane.Scale && element.GetValue(FilterProperty) is BackdropFilter filter)
        {
            try { pane.Sprite.Brush = Brush(filter with { Blur = filter.Blur * scale }); }
            catch (COMException ex)
            {
                System.Diagnostics.Trace.TraceError("Backdrop brush failed: {0}", ex);
                pane.Sprite.Brush = null;
            }
        }
        pane.Area = area;
        pane.Bounds = bounds;
        pane.Opacity = opacity;
        pane.Scale = scale;
        pane.Radius = radius;
        pane.Sprite.Offset = new Vector3((float)(area.X * scale), (float)(area.Y * scale), 0);
        pane.Sprite.Size = new Vector2((float)(area.Width * scale), (float)(area.Height * scale));
        pane.Sprite.Opacity = (float)opacity;
        if (area.Width <= 0 || area.Height <= 0) return true;

        //Keep the corner radius when a parent clips the panel mid-animation
        var zoom = element.Bounds.Width > 0 ? bounds.Width / element.Bounds.Width : 1;
        var r = (float)(Math.Max(Math.Max(radius.TopLeft, radius.TopRight),
            Math.Max(radius.BottomLeft, radius.BottomRight)) * scale * zoom);
        var left = radius.TopLeft + radius.BottomLeft == 0 ? r : 0;
        var top = radius.TopLeft + radius.TopRight == 0 ? r : 0;
        var right = radius.TopRight + radius.BottomRight == 0 ? r : 0;
        var bottom = radius.BottomLeft + radius.BottomRight == 0 ? r : 0;
        Vector2 size = new((float)(bounds.Width * scale) + left + right, (float)(bounds.Height * scale) + top + bottom);
        pane.Shape.CornerRadius = new Vector2(Math.Min(r, Math.Min(size.X, size.Y) / 2));
        pane.Shape.Offset = new Vector2((float)((bounds.X - area.X) * scale) - left, (float)((bounds.Y - area.Y) * scale) - top);
        pane.Shape.Size = size;
        return true;
    }

    nint OnHostMessage(nint h, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGED)
        {
            Sync();
            FollowWindow();
            FollowFrames();
        }
        return 0;
    }

    void FollowWindow(bool allowShow = false)
    {
        if (window == 0 || !Native.GetWindowRect(host, out var r)) return;
        var visible = enabled && panes.Count > 0 && Native.IsWindowVisible(host);
        var shown = Native.IsWindowVisible(window);
        // WM_WINDOWPOSCHANGED can arrive before the first layout
        if (visible && !shown && !allowShow && !LaidOut())
        {
            FollowFrames();
            return;
        }
        var flags = Native.SWP_NOACTIVATE;
        if (visible != shown) flags |= visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW;
        if (!visible && flags == Native.SWP_NOACTIVATE) return;
        var width = r.right - r.left;
        var height = r.bottom - r.top;
        if (Native.GetWindowRect(window, out var current))
        {
            if (current.left == r.left && current.top == r.top) flags |= Native.SWP_NOMOVE;
            if (current.right - current.left == width && current.bottom - current.top == height) flags |= Native.SWP_NOSIZE;
            if (GetWindow(window, 3) == host) flags |= Native.SWP_NOZORDER;
            if (flags == (Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER)) return;
        }
        Native.SetWindowPos(window, host, r.left, r.top, width, height, flags);
    }

    void OnClosed(object sender, EventArgs e)
    {
        owner.LayoutUpdated -= OnLayout;
        owner.Closed -= OnClosed;
        windows.Remove(owner);
        if (root != null) Win32Window.RemoveHook(owner, hook);
        Release();
    }

    void Release()
    {
        following = false;
        while (panes.Count > 0) Remove(panes[^1].Element);
        target?.Dispose();
        target = null;
        root?.Dispose();
        root = null;
        if (window != 0) DestroyWindow(window);
        window = 0;
    }

    const int WM_WINDOWPOSCHANGED = 0x47;
    const uint SWP_SHOWWINDOW = 0x40;
    const uint SWP_HIDEWINDOW = 0x80;
    const int WS_EX_NOREDIRECTIONBITMAP = 0x200000;
    const int WS_EX_TRANSPARENT = 0x20;
    const int WS_EX_LAYERED = 0x80000;
    const uint WS_POPUP = 0x80000000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateWindowExW(int ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint module, nint param);

    [DllImport("user32.dll")]
    static extern bool DestroyWindow(nint h);

    [DllImport("user32.dll")]
    static extern nint GetWindow(nint h, uint command);

    [ComImport]
    [Guid("29E691FA-4567-4DCA-B319-D0F207EB6807")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompositorDesktopInterop
    {
        nint CreateDesktopWindowTarget(nint hwnd, bool topmost);
    }

    [ComImport]
    [Guid("2FC57384-A068-44D7-A331-30982FCF7177")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsEffectD2D1Interop
    {
        Guid GetEffectId();

        [PreserveSig]
        int GetNamedPropertyMapping(nint name, nint index, nint mapping);

        uint GetPropertyCount();

        nint GetProperty(uint index);

        nint GetSource(uint index);

        uint GetSourceCount();
    }

    class Effect : IGraphicsEffect, IGraphicsEffectSource, IGraphicsEffectD2D1Interop, ICustomQueryInterface
    {
        static readonly Guid PropertyValueId = new Guid("4BD682DD-7554-40E9-9A9B-82654EDE7E62");

        readonly Guid id;
        readonly object[] properties;
        readonly IGraphicsEffectSource source;

        public string Name { get; set; }

        Effect(string name, string id, IGraphicsEffectSource source, params object[] properties)
        {
            Name = name;
            this.id = new Guid(id);
            this.source = source;
            this.properties = properties;
        }

        public static Effect GaussianBlur(float sigma, IGraphicsEffectSource source)
        {
            return new Effect("blur", "1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5", source, sigma, 1u, 1u);
        }

        public static Effect Saturation(float amount, IGraphicsEffectSource source)
        {
            return new Effect("saturation", "5CB2D9CF-327D-459F-A0CE-40C0B2086BF7", source, amount);
        }

        public Guid GetEffectId()
        {
            return id;
        }

        public int GetNamedPropertyMapping(nint name, nint index, nint mapping)
        {
            return -2147024809;
        }

        public uint GetPropertyCount()
        {
            return (uint)properties.Length;
        }

        public nint GetProperty(uint index)
        {
            var value = MarshalInspectable<object>.FromManaged(properties[index]);
            try
            {
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(value, in PropertyValueId, out var result));
                return result;
            }
            finally { Marshal.Release(value); }
        }

        public nint GetSource(uint index)
        {
            return MarshalInterface<IGraphicsEffectSource>.FromManaged(source);
        }

        public uint GetSourceCount()
        {
            return 1u;
        }

        public CustomQueryInterfaceResult GetInterface(ref Guid iid, out nint ppv)
        {
            ppv = IntPtr.Zero;
            if (iid != typeof(IGraphicsEffectD2D1Interop).GUID)
            {
                return CustomQueryInterfaceResult.NotHandled;
            }
            ppv = Marshal.GetComInterfaceForObject(this, typeof(IGraphicsEffectD2D1Interop), CustomQueryInterfaceMode.Ignore);
            return CustomQueryInterfaceResult.Handled;
        }
    }
}
