using System;
using System.Collections.Generic;

namespace u5shell;

public static class AppBadge
{
    //  Prefer the active window's badge. For tray-only apps, match the executable.
    public static TaskOverlay Find(List<TaskWindow> windows, PinnedApp pin)
    {
        var all = TrayHost.Instance.Overlays;
        TaskOverlay found = null;
        foreach (var w in windows)
        {
            TaskOverlay o;
            if (!all.TryGetValue(w.Info.Handle, out o)) continue;
            if (found == null || w.Info.Handle == TaskHost.Instance.Active) found = o;
        }
        if (found != null || windows.Count > 0 || pin == null || pin.Target.Length == 0) return found;
        foreach (var o in all.Values)
            if (pin.Target.Equals(o.Path, StringComparison.OrdinalIgnoreCase)) return o;
        return null;
    }
}