using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace u5shell;

public class DesktopSettings
{
    public bool Enabled = true;
    public string Wallpaper = "system";
    public string Fit = "system";
}

public class PanelSettings
{
    public bool Enabled = true;
    public string Edge = "top";
    public List<string> Widgets = new List<string>();

    public static bool IsVertical(string edge)
    {
        return edge == "left" || edge == "right";
    }
}

public class ClockSettings
{
    public string Show = "time";
    // Date position when show = datetime
    public string DatePosition = "left";
    public string Format = "";
    public bool Seconds = false;
    public string DateFormat = "system";
    public string TimeFormat = "system";
    // Calendar time includes seconds
    public bool CalendarTime = true;
    // Show the unread count beside the bell
    public bool Bell = true;
    public string BellPosition = "right";
    public bool CalendarSeconds = true;
}

public class TraySettings
{
    public List<string> Hide = new List<string>();
    public List<string> Only = new List<string>();
    public int Gap = 6;
    public bool ShowHidden = false;
    public bool Volume = true;
    public bool Network = true;
    public bool Devices = true;
}

public class StartSettings
{
    public string Icon = "";
    public bool Confirm = true;
}

public class TasksSettings
{
    public string Apps = "all";
    public string Show = "icons";
    public string Group = "combine";
    public string GroupClick = "preview";
    public string Previews = "all";
    public string Badges = "on";
    public string Mute = "on";
    public string Sort = "manual";
    public bool NewAtStart = false;
    public bool CurrentScreen = false;
    public List<string> Hide = new List<string>();
    public int PreviewDelay = 400;
    public int PreviewSwitchDelay = 100;
    public int DragDelay = 500;
}

public static class ClockPattern
{
    public static string Date(ClockSettings s, DateTime now)
    {
        var system = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
        if (IsSystem(s.DateFormat)) return now.ToString(system, CultureInfo.CurrentCulture);
        return Write(now, Convert(s.DateFormat, false), system);
    }

    public static string Time(ClockSettings s, DateTime now)
    {
        var f = CultureInfo.CurrentCulture.DateTimeFormat;
        var system = s.Seconds ? f.LongTimePattern : f.ShortTimePattern;
        if (IsSystem(s.TimeFormat)) return now.ToString(system, CultureInfo.CurrentCulture);

        //Without a day or year, M means minutes
        var date = s.TimeFormat.IndexOfAny(new char[] { 'd', 'D', 'y', 'Y' }) >= 0;
        var pattern = Convert(s.TimeFormat, !date);
        if (s.Seconds && pattern.IndexOf('s') < 0)
        {
            // Insert seconds before AM or PM
            var minutes = pattern.LastIndexOf('m');
            if (minutes >= 0) pattern = pattern.Insert(minutes + 1, "\\:ss");
        }
        return Write(now, pattern, system);
    }

    // A single letter selects a standard .NET format
    public static string Full(ClockSettings s, DateTime now)
    {
        var pattern = s.Format.Length == 1 ? s.Format : Convert(s.Format, false);
        return Write(now, pattern, CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern);
    }

    static bool IsSystem(string format)
    {
        return format.Length == 0 || format.ToLowerInvariant() == "system";
    }

    static string Write(DateTime now, string pattern, string fallback)
    {
        try
        {
            return now.ToString(pattern, CultureInfo.CurrentCulture);
        }
        catch (FormatException)
        {
            return now.ToString(fallback, CultureInfo.CurrentCulture);
        }
    }

    // Keep / and : literal. Only H and h differ by case. Leave quoted and escaped text alone.
    static string Convert(string format, bool minutes)
    {
        var result = new StringBuilder();
        var quote = '\0';
        // Use the previous field to tell minutes from months
        var last = '\0';
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c == '\\' && i + 1 < format.Length)
            {
                c = format[++i];
                if (c == 'n') result.Append('\n');
                else result.Append('\\').Append(c);
                continue;
            }
            if (quote == '\0' && (c == 'm' || c == 'M'))
            {
                var end = i;
                while (end < format.Length && (format[end] == 'm' || format[end] == 'M')) end++;
                var next = end;
                while (next < format.Length && !char.IsLetter(format[next])) next++;
                var seconds = next < format.Length && (format[next] == 's' || format[next] == 'S');
                var minute = end - i < 3 && (minutes || last == 'h' || seconds);
                result.Append(minute ? 'm' : 'M', end - i);
                last = 'm';
                i = end - 1;
                continue;
            }
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c == '\'' || c == '"') quote = c;
            else if (c == '/' || c == ':') result.Append('\\');
            else if (c == 'h' || c == 'H') last = 'h';
            else if ("yYdDsS".IndexOf(c) >= 0)
            {
                c = char.ToLowerInvariant(c);
                last = c;
            }
            result.Append(c);
        }
        // Escape single letters so .NET treats them as custom formats
        return result.Length == 1 ? "%" + result : result.ToString();
    }
}

class IniSection
{
    public string Name;
    public string Screen;
    public Dictionary<string, string> Values = new Dictionary<string, string>();
    public List<string> Binds = new List<string>();
}

public class ShellConfig
{
    List<IniSection> sections = new List<IniSection>();

    public static ShellConfig Read(string text)
    {
        var c = new ShellConfig();
        c.Parse(text.Split('\n'));
        return c;
    }

    // Snapshot this screen's settings for comparison
    public string Signature(string name, int index, ScreenInfo screen)
    {
        var sb = new StringBuilder();
        foreach (var pair in new SortedDictionary<string, string>(Section(name, index, screen)))
            sb.Append(pair.Key).Append('=').Append(pair.Value).Append('\n');
        return sb.ToString();
    }

    void Parse(string[] lines)
    {
        IniSection current = null;
        foreach (var raw in lines)
        {
            var line = WithoutComment(raw).Trim();
            if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;

            if (line.StartsWith("[") && line.EndsWith("]"))
            {
                current = new IniSection();
                var header = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                var at = header.IndexOf('@');
                if (at >= 0)
                {
                    current.Name = header.Substring(0, at).Trim();
                    current.Screen = header.Substring(at + 1).Trim();
                }
                else
                    current.Name = header;
                sections.Add(current);
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq < 0 || current == null) continue;
            var key = line.Substring(0, eq).Trim().ToLowerInvariant();
            var value = line.Substring(eq + 1).Trim();
            if (value.Length >= 2 && value.StartsWith("\"") && value.EndsWith("\"")) value = value.Substring(1, value.Length - 2);
            // Keys can repeat
            if (current.Name == "command" && (key.StartsWith("binding_") || key.StartsWith("command_"))) current.Binds.Add(key + "=" + value);
            else current.Values[key] = value;
        }
    }

    // A semicolon starts a comment only after whitespace and outside quotes
    static string WithoutComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ';' && !quoted && i > 0 && char.IsWhiteSpace(line[i - 1])) return line.Substring(0, i);
        }
        return line;
    }

    internal Dictionary<string, string> Messages()
    {
        var messages = new Dictionary<string, string>();
        foreach (var section in sections)
            if (section.Screen == null)
                foreach (var pair in section.Values)
                    if (pair.Value.Length > 0) messages[section.Name + "." + pair.Key] = pair.Value;
        return messages;
    }

    public List<string> Binds()
    {
        var result = new List<string>();
        foreach (var s in sections)
            if (s.Name == "command" && s.Screen == null) result.AddRange(s.Binds);
        return result;
    }

    public Dictionary<string, string> Section(string name, int index, ScreenInfo screen)
    {
        var merged = new Dictionary<string, string>();
        foreach (var s in sections)
            if (s.Name == name && s.Screen == null) Merge(merged, s.Values);

        foreach (var s in sections)
            if (s.Name == name && s.Screen != null && KeyMatches(s.Screen, index, screen)) Merge(merged, s.Values);
        return merged;
    }

    static void Merge(Dictionary<string, string> target, Dictionary<string, string> source)
    {
        foreach (var pair in source)
            target[pair.Key] = pair.Value;
    }

    static bool KeyMatches(string key, int index, ScreenInfo screen)
    {
        if (key == "primary") return screen.Primary;
        int n;
        if (int.TryParse(key, out n)) return n == index + 1;
        return key.Length > 0 && screen.DeviceName.ToLowerInvariant().EndsWith(key);
    }

    static void ReadBool(Dictionary<string, string> v, string key, ref bool target)
    {
        string s;
        if (!v.TryGetValue(key, out s)) return;
        s = s.ToLowerInvariant();
        if (s == "true" || s == "yes" || s == "on" || s == "1") target = true;
        else if (s == "false" || s == "no" || s == "off" || s == "0") target = false;
    }

    // For options with "off", yes picks the first value and no disables it. Unknown values keep the default.
    static void ReadChoice(Dictionary<string, string> v, string key, ref string target, params string[] choices)
    {
        string s;
        if (!v.TryGetValue(key, out s)) return;
        s = s.ToLowerInvariant();
        if (Array.IndexOf(choices, "off") >= 0)
        {
            var yes = false;
            ReadBool(v, key, ref yes);
            if (yes) s = choices[0];
            else if (s == "false" || s == "no" || s == "0") s = "off";
        }
        if (Array.IndexOf(choices, s) >= 0) target = s;
    }

    static void ReadString(Dictionary<string, string> v, string key, ref string target)
    {
        string s;
        if (v.TryGetValue(key, out s)) target = s;
    }

    public DesktopSettings Desktop(int index, ScreenInfo screen)
    {
        var v = Section("desktop", index, screen);
        var s = new DesktopSettings();
        ReadBool(v, "enabled", ref s.Enabled);
        ReadString(v, "wallpaper", ref s.Wallpaper);
        ReadString(v, "fit", ref s.Fit);
        s.Fit = s.Fit.ToLowerInvariant();
        return s;
    }

    public PanelSettings Panel(int index, ScreenInfo screen)
    {
        var v = Section("panel", index, screen);
        var s = new PanelSettings();
        ReadBool(v, "enabled", ref s.Enabled);
        ReadString(v, "edge", ref s.Edge);
        s.Edge = s.Edge.ToLowerInvariant();
        if (s.Edge != "bottom" && !PanelSettings.IsVertical(s.Edge)) s.Edge = "top";

        string list;
        if (v.TryGetValue("widgets", out list))
            foreach (var part in list.Split(new char[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                s.Widgets.Add(part.ToLowerInvariant());
        return s;
    }

    static List<string> ReadCommaList(string value)
    {
        var list = new List<string>();
        foreach (var part in value.Split(','))
        {
            var t = part.Trim().ToLowerInvariant();
            if (t.Length > 0) list.Add(t);
        }
        return list;
    }

    public bool Flag(string section, string key, bool fallback)
    {
        var result = fallback;
        foreach (var s in sections)
            if (s.Name == section && s.Screen == null) ReadBool(s.Values, key, ref result);
        return result;
    }

    // Lowercase, comma-separated
    public List<string> List(string section, string key)
    {
        return ReadCommaList(Text(section, key, ""));
    }

    public string Text(string section, string key, string fallback)
    {
        var result = fallback;
        foreach (var s in sections)
            if (s.Name == section && s.Screen == null) ReadString(s.Values, key, ref result);
        return result;
    }

    //Use the fallback for negative or invalid counts
    public int Number(string section, string key, int fallback)
    {
        int n;
        return int.TryParse(Text(section, key, ""), out n) && n >= 0 ? n : fallback;
    }

    // Expect a nonnegative number with a decimal point for fractions
    public double Decimal(string section, string key, double fallback)
    {
        double n;
        return double.TryParse(Text(section, key, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n >= 0 ? n : fallback;
    }

    public bool TrayTakeover()
    {
        var result = true;
        foreach (var s in sections)
        {
            string v;
            if (s.Name == "tray" && s.Screen == null && s.Values.TryGetValue("takeover", out v))
                ReadBool(s.Values, "takeover", ref result);
        }
        return result;
    }

    public TraySettings Tray(int index, ScreenInfo screen)
    {
        var v = Section("tray", index, screen);
        var s = new TraySettings();
        string text;
        if (v.TryGetValue("hide", out text)) s.Hide = ReadCommaList(text);
        if (v.TryGetValue("only", out text)) s.Only = ReadCommaList(text);
        if (v.TryGetValue("gap", out text))
        {
            int g;
            if (int.TryParse(text, out g) && g >= 0) s.Gap = g;
        }
        ReadBool(v, "show_hidden", ref s.ShowHidden);
        ReadBool(v, "volume", ref s.Volume);
        ReadBool(v, "network", ref s.Network);
        ReadBool(v, "devices", ref s.Devices);
        return s;
    }

    public StartSettings Start(int index, ScreenInfo screen)
    {
        var v = Section("start", index, screen);
        var s = new StartSettings();
        ReadString(v, "icon", ref s.Icon);
        ReadBool(v, "confirm", ref s.Confirm);
        return s;
    }

    public TasksSettings Tasks(int index, ScreenInfo screen)
    {
        var v = Section("tasks", index, screen);
        var s = new TasksSettings();
        ReadChoice(v, "apps", ref s.Apps, "all", "pinned", "opened");
        ReadChoice(v, "show", ref s.Show, "icons", "titles", "text");
        ReadChoice(v, "group", ref s.Group, "combine", "together", "off");
        ReadChoice(v, "group_click", ref s.GroupClick, "preview", "cycle", "list");
        ReadChoice(v, "previews", ref s.Previews, "all", "groups", "off");
        ReadChoice(v, "badges", ref s.Badges, "on", "off");
        ReadChoice(v, "mute_button", ref s.Mute, "on", "off");
        ReadChoice(v, "sort",ref s.Sort, "manual", "name", "off");
        var place = "end";
        ReadChoice(v, "new_apps", ref place, "end", "start");
        s.NewAtStart = place == "start";
        ReadBool(v, "current_screen", ref s.CurrentScreen);
        string text;
        if (v.TryGetValue("hide", out text)) s.Hide = ReadCommaList(text);
        int delay;
        if (v.TryGetValue("preview_delay", out text) && int.TryParse(text, out delay) && delay >= 0) s.PreviewDelay = delay;
        if (v.TryGetValue("preview_switch_delay", out text) && int.TryParse(text, out delay) && delay >= 0) s.PreviewSwitchDelay = delay;
        if (v.TryGetValue("drag_delay", out text) && int.TryParse(text, out delay) && delay >= 0) s.DragDelay = delay;
        return s;
    }

    public ClockSettings Clock(int index, ScreenInfo screen)
    {
        var v = Section("clock", index, screen);
        var s = new ClockSettings();
        ReadChoice(v, "show", ref s.Show, "time", "date", "datetime");
        ReadChoice(v, "date_position", ref s.DatePosition, "left", "right");
        ReadString(v, "format", ref s.Format);
        ReadBool(v, "seconds", ref s.Seconds);
        ReadString(v, "date_format", ref s.DateFormat);
        ReadString(v, "time_format", ref s.TimeFormat);
        ReadBool(v, "bell", ref s.Bell);
        ReadChoice(v, "bell_position", ref s.BellPosition, "right", "left");
        ReadBool(v, "calendar_time", ref s.CalendarTime);
        ReadBool(v, "calendar_seconds", ref s.CalendarSeconds);
        return s;
    }
}