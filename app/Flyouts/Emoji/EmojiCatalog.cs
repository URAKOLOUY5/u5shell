using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace u5shell;

public class Emoji
{
    public string Group;
    public string Text;
    public string Name;
    // Search terms include the name and aliases
    public string[] Words;
    // Variants from light to dark, or null if unsupported
    public string[] Tones;

    // 0 uses the default tone. 1-5 go from light to dark
    public string In(int tone)
    {
        return tone > 0 && Tones != null ? Tones[tone - 1] : Text;
    }
}

public static class EmojiCatalog
{
    const int RecentCount = 45;

    static List<Emoji> all;
    static Dictionary<string, Emoji> byText = new Dictionary<string, Emoji>();
    static List<Emoji> recent;
    static readonly string recentFile = Path.Combine(ConfigFiles.DataFolder, "emoji-recent.txt");
    static readonly char[] separators = { ' ', '|', ':', ',', '-', '_', '(', ')' };

    public static List<Emoji> All
    {
        get
        {
            if (all == null) Load();
            return all;
        }
    }

    static void Load()
    {
        all = new List<Emoji>();
        var file = Path.Combine(AppContext.BaseDirectory, "emoji.txt");
        if (!File.Exists(file)) return;
        foreach (var line in File.ReadLines(file, Encoding.UTF8))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var part = line.Split('\t');
            if (part.Length < 4) continue;
            var e = new Emoji();
            e.Group = part[0];
            e.Text = part[1];
            e.Name = part[2];
            e.Words = (part[2] + "|" + part[3]).ToLowerInvariant().Split(separators, StringSplitOptions.RemoveEmptyEntries);
            if (part.Length >= 9)
            {
                e.Tones = new string[5];
                Array.Copy(part, 4, e.Tones, 0, 5);
            }
            all.Add(e);
            byText[e.Text] = e;
        }
    }

    // Match each query word by prefix. Rank name matches ahead of keywords.
    public static List<Emoji> Find(string typed)
    {
        var words = typed.ToLowerInvariant().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var first = new List<Emoji>();
        var named = new List<Emoji>();
        var others = new List<Emoji>();
        foreach (var e in All)
        {
            var match = true;
            foreach (var word in words)
                if (!Array.Exists(e.Words, delegate(string w) { return w.StartsWith(word, StringComparison.Ordinal); })) { match = false; break; }
            if (!match) continue;
            var at = e.Name.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
            (at == 0 ? first : at > 0 ? named : others).Add(e);
        }
        first.AddRange(named);
        first.AddRange(others);
        return first;
    }
    public static List<Emoji> Recent
    {
        get
        {
            if (recent != null) return recent;
            if (all == null) Load();
            recent = new List<Emoji>();
            try
            {
                if (File.Exists(recentFile))
                    foreach (var line in File.ReadAllLines(recentFile, Encoding.UTF8))
                    {
                        Emoji e;
                        if (byText.TryGetValue(line, out e) && !recent.Contains(e)) recent.Add(e);
                    }
            }
            catch (IOException) { }
            return recent;
        }
    }

    public static void Used(Emoji e)
    {
        Recent.Remove(e);
        Recent.Insert(0, e);
        if (Recent.Count > RecentCount) Recent.RemoveRange(RecentCount, Recent.Count - RecentCount);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(recentFile));
            File.WriteAllLines(recentFile, Recent.ConvertAll(delegate(Emoji x) { return x.Text; }), Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}