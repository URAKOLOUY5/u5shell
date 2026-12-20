using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace u5shell;

public static class StartSearch
{
    const int MaxApps = 12;

    public static List<StartRow> Find(string text)
    {
        var rows = new List<StartRow>();
        var hits = new List<KeyValuePair<int, AppEntry>>();
        var program = text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && text.Length > 4 ? text.Substring(0, text.Length - 4) : text;
        foreach (var a in AppCatalog.Searchable())
        {
            var score = Math.Max(Score(a.Name, text), ProgramScore(a.Target, program));
            if (score == 0) continue;
            if (a.IsDocument) score -= 5;
            hits.Add(new KeyValuePair<int, AppEntry>(score * 1000 + Math.Min(999, Usage.Of(a.Id)), a));
        }
        hits.Sort(delegate(KeyValuePair<int, AppEntry> a, KeyValuePair<int, AppEntry> b)
        {
            var result = b.Key.CompareTo(a.Key);
            return result != 0 ? result : string.Compare(a.Value.Name, b.Value.Name, StringComparison.CurrentCultureIgnoreCase);
        });
        if (hits.Count > 0) rows.Add(StartRow.Title(Locale.Get("common.applications")));
        for (var i = 0; i < hits.Count && i < MaxApps; i++)
            rows.Add(StartRow.Of(hits[i].Value));

        var command = Command(text);
        if (command != null)
        {
            rows.Add(StartRow.Title(Locale.Get("start.command")));
            rows.Add(command);
        }

        var files = AppCatalog.Files.FindAll(delegate(RecentFile f) { return f.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase); });
        if (files.Count > 0) rows.Add(StartRow.Title(Locale.Get("start.recent-files")));
        rows.AddRange(files.ConvertAll(StartRow.Of));
        if (rows.Count == 0) rows.Add(StartRow.Title(Locale.Get("common.no-matches")));
        return rows;
    }

    // Rank an executable name just below an app name match
    static int ProgramScore(string target, string text)
    {
        if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return 0;
        var score = Score(Path.GetFileNameWithoutExtension(target), text);
        return score > 0 ? score - 5 : 0;
    }

    // Exact, prefix, word prefix, initials, substring. Zero means no match.
    static int Score(string name, string text)
    {
        if (name.Equals(text, StringComparison.CurrentCultureIgnoreCase)) return 50;
        if (name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase)) return 40;
        if (name.Contains(" " + text, StringComparison.CurrentCultureIgnoreCase)) return 30;
        var initials = new StringBuilder();
        foreach (var word in name.Split(new char[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries))
            initials.Append(word[0]);
        if (text.Length > 1 && initials.ToString().StartsWith(text, StringComparison.CurrentCultureIgnoreCase)) return 20;
        return name.Contains(text, StringComparison.CurrentCultureIgnoreCase) ? 10 : 0;
    }

    // Accept paths, URLs and commands with arguments
    static StartRow Command(string text)
    {
        var file = Environment.ExpandEnvironmentVariables(text.Trim('"'));
        var args = "";
        // Checking a network path can block
        var local = Path.IsPathRooted(file) && !file.StartsWith("\\\\");
        var folder = local && Directory.Exists(file);
        var link = file.Contains("://") || file.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || file.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) && file.Contains(':');
        if (!folder && !link && !(local && File.Exists(file)))
        {
            var space = text.IndexOf(' ');
            file = InPath(space < 0 ? text : text.Substring(0, space));
            if (file == null) return null;
            if (space > 0) args = text.Substring(space + 1);
        }
        var r = new StartRow();
        r.Text = Locale.Format(folder || link ? "common.open-item" : "start.run", text);
        r.Glyph = folder ? "" : link ? "" : "";
        r.Tip = file;
        r.Run = delegate { Launcher.Open(file, args, "", false); };
        return r;
    }

    static string InPath(string program)
    {
        if (program.Length == 0 || program.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var ends = Path.HasExtension(program) ? new string[] { "" } : new string[] { ".exe", ".cmd", ".bat", ".msc", ".cpl" };
        foreach (var part in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var folder = part.Trim().Trim('"');
            if (folder.Length == 0 || folder.StartsWith("\\\\")) continue;
            foreach (var end in ends)
            {
                var path = Path.Combine(folder, program + end);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }
}