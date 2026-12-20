using System;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace u5shell;

public class ShellBox : Border
{
    public void SetPseudo(string name, bool on)
    {
        PseudoClasses.Set(name, on);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) PseudoClasses.Set(":pressed", true);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        PseudoClasses.Set(":pressed", false);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        PseudoClasses.Set(":pressed", false);
    }
}

public static class CssState
{
    public static void Set(Control control, string state, bool on)
    {
        control.Classes.Set("css-" + state, on);
    }
}

public static class CssMotion
{
    class ExitWait
    {
        public bool Cancelled;
        public bool Fired;
        public Action Done;
        public DispatcherTimer Timer;
    }

    public static void Place(Control control)
    {
        var transitions = control.Transitions;
        if (transitions != null) control.Transitions = null;
        control.Classes.Set("css-exiting", false);
        control.Classes.Set("css-entering", true);
        if (transitions != null) control.Transitions = transitions;
        Backdrop.Wake(control);
    }

    public static void Rest(Control control)
    {
        control.Classes.Set("css-exiting", false);
        control.Classes.Set("css-entering", false);
    }

    public static void Enter(Control control, Action done)
    {
        control.Classes.Set("css-entering", false);
        Backdrop.Wake(control);
        Wait(control, done);
    }

    public static void Open(Control control, Action done)
    {
        Open(control, null, done);
    }

    public static void Open(Control control, Func<bool> ready, Action done)
    {
        Begin(control, ready, delegate { Enter(control, done); });
    }

    public static void Begin(Control host, Func<bool> ready, Action enter)
    {
        Backdrop.Wake(host);
        AfterDraw(host, delegate
        {
            if (ready != null && !ready()) return;
            if (enter != null) enter();
        });
    }

    public static object Exit(Control control, Action done)
    {
        control.Classes.Set("css-entering", false);
        control.Classes.Set("css-exiting", true);
        Backdrop.Wake(control);
        var wait = new ExitWait();
        wait.Done = done;
        var ms = MaxTransitionMs(control);
        if (ms <= 0)
        {
            wait.Fired = true;
            if (done != null) done();
            return wait;
        }
        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms + 50);
        timer.Tick += delegate
        {
            timer.Stop();
            if (wait.Cancelled || wait.Fired) return;
            wait.Fired = true;
            if (wait.Done != null) wait.Done();
        };
        wait.Timer = timer;
        timer.Start();
        return wait;
    }

    public static void Cancel(object exit)
    {
        var wait = exit as ExitWait;
        if (wait == null) return;
        wait.Cancelled = true;
        if (wait.Timer != null) wait.Timer.Stop();
    }

    public static void AfterDraw(Control control, Action done)
    {
        var top = TopLevel.GetTopLevel(control);
        if (top == null)
        {
            done();
            return;
        }
        var frames = 0;
        Action<TimeSpan> tick = null;
        tick = delegate(TimeSpan time)
        {
            if (++frames < 2) top.RequestAnimationFrame(tick);
            else done();
        };
        top.RequestAnimationFrame(tick);
    }

    static void Wait(Control control, Action done)
    {
        var ms = MaxTransitionMs(control);
        if (ms <= 0)
        {
            if (done != null) done();
            return;
        }
        var timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms + 50);
        timer.Tick += delegate
        {
            timer.Stop();
            if (done != null) done();
        };
        timer.Start();
    }

    static double MaxTransitionMs(Control control)
    {
        var transitions = control.Transitions;
        if (transitions == null) return 0;
        double max = 0;
        foreach (var t in transitions)
        {
            var b = t as TransitionBase;
            if (b == null) continue;
            var ms = b.Duration.TotalMilliseconds + b.Delay.TotalMilliseconds;
            if (ms > max) max = ms;
        }
        return max;
    }
}