using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace u5shell;

internal sealed class IconLookup
{
    public const string BundledTheme = "papirus";
    public static string BundledRoot => Path.Combine(ConfigFiles.Defaults, "icons");

    readonly record struct Folder(string Root, string Path, double Min, double Max, int Scale);
    readonly List<List<Folder>> themes = new();
    readonly Dictionary<(string, int, double), string> cache = new();
    static readonly string[] Extensions = { ".png", ".svg", ".xpm" };
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string UserIcons
    {
        get
        {
            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!Path.IsPathFullyQualified(data ?? "")) data = Path.Combine(Home, ".local", "share");
            return Path.Combine(data, "icons");
        }
    }

    public static IEnumerable<string> Roots()
    {
        yield return Path.Combine(Home, ".icons");
        yield return UserIcons;

        var dirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS");
        var drive = Path.GetPathRoot(Environment.SystemDirectory);
        if (string.IsNullOrEmpty(dirs)) dirs = Path.Combine(drive, "usr", "local", "share") + ";" + Path.Combine(drive, "usr", "share");
        foreach (var dir in dirs.Split(Path.PathSeparator, StringSplitOptions.TrimEntries))
            if (Path.IsPathFullyQualified(dir)) yield return Path.Combine(dir, "icons");
        yield return Path.Combine(drive, "usr", "share", "pixmaps");
        yield return BundledRoot;
    }

    public IconLookup(string name, string[] roots)
    {
        if (string.Equals(name, "none", StringComparison.OrdinalIgnoreCase)) return;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Load(string theme, string[] searchRoots)
        {
            if (!ValidName(theme)) return;
            var bases = searchRoots.Where(root => Directory.Exists(Path.Combine(root, theme))).ToArray();
            var index = bases.Select(root => Path.Combine(root, theme, "index.theme")).FirstOrDefault(File.Exists);
            if (index == null || !visited.Add(index)) return;
            var sections = ReadIndex(ConfigFiles.Read(index) ?? "");
            if (!sections.TryGetValue("Icon Theme", out var header)) return;

            string[] List(string key) => header.GetValueOrDefault(key, "").Split(',',
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            List<Folder> folders = new();
            foreach (var dir in List("Directories").Concat(List("ScaledDirectories")))
            {
                var parts = dir.Split('/');
                if (!sections.TryGetValue(dir, out var fields) || !parts.All(ValidName)) continue;
                int Number(string key, int fallback) => int.TryParse(fields.GetValueOrDefault(key), out var n) ? n : fallback;
                var scale = Number("Scale", 1);
                var size = Number("Size", 0);
                if (scale <= 0 || size <= 0) continue;
                double threshold = Number("Threshold", 2);
                (var min, var max) = fields.GetValueOrDefault("Type") switch
                {
                    "Fixed" => (size, size),
                    "Scalable" => (Number("MinSize", size), Number("MaxSize", size)),
                    _ => (size - threshold, size + threshold)
                };
                foreach (var root in bases)
                {
                    var folder = Path.Join(root, theme);
                    foreach (var part in parts)
                    {
                        folder = Resolve(root, Path.Join(folder, part), true);
                        if (folder == null) break;
                    }
                    if (folder != null) folders.Add(new Folder(root, folder, min * scale, max * scale, scale));
                }
            }
            themes.Add(folders);
            foreach (var parent in List("Inherits"))
                if (parent != "hicolor") Load(parent, roots);
        }

        if (string.Equals(name, "u5shell", StringComparison.OrdinalIgnoreCase)) name = BundledTheme;
        Load(name, roots);
        Load("hicolor", roots);
        themes.Add(roots.Select(root => new Folder(root, root, 0, double.MaxValue, 1)).ToList());
        // A user-installed Papirus can have a different index.theme
        Load(BundledTheme, [BundledRoot]);
    }

    static bool ValidName(string name) =>
        !string.IsNullOrEmpty(name) && name[^1] != '.' && name[^1] != ' ' && name.IndexOfAny(Invalid) < 0;

    // Git may store the symlink target as plain text on Windows
    static string Resolve(string root, string path, bool directory)
    {
        for (var i = 0; i < 12; i++)
        {
            if (directory && Directory.Exists(path)) return path;
            var file = new FileInfo(path);
            if (!file.Exists) break;
            if (file.Length > 512) return directory ? null : path;
            var target = ConfigFiles.Read(path)?.Trim();
            if (string.IsNullOrEmpty(target) || target.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                target.Contains(':') || Path.IsPathRooted(target) || (!directory && !Extensions.Contains(Path.GetExtension(target))))
                return directory ? null : path;
            path = Path.GetFullPath(target, file.DirectoryName);
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) break;
        }
        return null;
    }

    // Keep @ in icon directory names such as actions/16@2x
    static Dictionary<string, Dictionary<string, string>> ReadIndex(string text)
    {
        Dictionary<string, Dictionary<string, string>> sections = new();
        Dictionary<string, string> current = null;
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[' && line[^1] == ']') current = sections[line[1..^1]] = new();
            else if (current != null)
            {
                var i = line.IndexOf('=');
                if (i > 0) current[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
        }
        return sections;
    }

    public string Find(string name, int size, double scale)
    {
        if (!ValidName(name)) return null;
        var key = (name, size, scale);
        if (cache.TryGetValue(key, out var file)) return file;
        var pixels = size * scale;
        foreach (var theme in themes)
        {
            var best = double.MaxValue;
            foreach (var folder in theme)
            {
                var distance = Math.Max(0, Math.Max(folder.Min - pixels, pixels - folder.Max));
                // Prefer the exact scale even on a tie (freedesktop Icon Theme Specification, sections 3-5)
                if (distance == 0 && scale == folder.Scale) distance = -1;
                if (distance >= best) continue;
                foreach (var extension in Extensions)
                {
                    var path = Resolve(folder.Root, Path.Join(folder.Path, name + extension), false);
                    if (path == null) continue;
                    if (distance < 0) return cache[key] = path;
                    file = path;
                    best = distance;
                    break;
                }
            }
            if (file != null) break;
        }
        return cache[key] = file;
    }
}
