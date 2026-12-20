using System;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Styling;

namespace u5shell;

internal sealed class WindowTheme
{
    static readonly ConditionalWeakTable<Window, WindowTheme> windows = new();
    static CssTheme current;
    readonly string[] scopes;
    Styles group;

    WindowTheme(string[] scopes)
    {
        this.scopes = scopes;
    }

    internal static void Attach(Window window, params string[] scopes)
    {
        var theme = new WindowTheme(scopes);
        windows.Add(window, theme);
        window.Closed += delegate { windows.Remove(window); };
        if (current != null) theme.Apply(window);
    }

    internal static void Install(CssTheme theme)
    {
        current = theme;
        foreach (var pair in windows) pair.Value.Apply(pair.Key);
    }

    void Apply(Window window)
    {
        if (group != null)
        {
            window.Styles.Remove(group);
            group = null;
        }
        if (current == null) return;
        group = new Styles();
        foreach (var rule in current.Rules)
        {
            if (rule.Scope != null && Array.IndexOf(scopes, rule.Scope) < 0) continue;
            // Each style needs its own owner
            var style = new Style();
            style.Selector = rule.Style.Selector;
            foreach (var item in rule.Style.Setters)
            {
                var setter = (Setter)item;
                style.Setters.Add(new Setter(setter.Property, setter.Value));
            }
            group.Add(style);
        }
        window.Styles.Add(group);
    }

    internal static string Scope(SelNode node)
    {
        var parts = (node as ComplexNode)?.Parts ?? (node as CompoundNode)?.Parts;
        if (parts != null)
            foreach (var part in parts)
            {
                var scope = Scope(part);
                if (scope != null) return scope;
            }

        var s = node as SimpleNode;
        if (s == null || s.Kind != "class") return null;
        var name = s.Name;
        if (name is "audio" or "network" or "start" or "start-icon") return "panel";
        if (name == "task-preview" || name.StartsWith("task-preview-", StringComparison.Ordinal)) return "preview";
        var dash = name.IndexOf('-');
        if (dash >= 0) name = name.Substring(0, dash);
        if (name is "panel" or "edge" or "clock" or "notifications" or "task" or "tasks" or "tray" or "showdesktop" or "widget") return "panel";
        if (name is "clipboard" or "clip") return "clipboard";
        if (name is "desktop" or "calendar" or "notification" or "start" or "audio" or "network" or "menu" or
            "session" or "media" or "switcher" or "runner" or "emoji") return name;
        return null;
    }
}
