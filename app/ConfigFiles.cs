using System;
using System.IO;
using System.Reflection;

public static class ConfigFiles
{
    public const string Name = "u5shell";

    public static readonly string Defaults = FindDefaults();

    // Fall back to bundled defaults if the config folder can't be created
    public static string Folder { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", Name);

    public static string Config => Path.Combine(Folder, "config.ini");

    public static string Theme => Path.Combine(Folder, "theme.css");

    //Local state, including clipboard history
    public static string DataFolder 
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);

    public static string State(string name)
    {
        return Path.Combine(DataFolder, name);
    }

    private static string FindDefaults()
    {
        // Debug builds use the project folder
        foreach (var a in typeof(ConfigFiles).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            if (a.Key == "DefaultsFolder" && File.Exists(Path.Combine(a.Value, "config.ini"))) return a.Value;
        return AppContext.BaseDirectory;
    }

    // Copy missing defaults only. Return a summary for the log
    public static string Prepare()
    {
        var done = "";
        try
        {
            Directory.CreateDirectory(DataFolder);
        }
        catch (Exception e)
        {
            done += " can not make " + DataFolder + ": " + e.Message + ";";
        }
        try
        {
            Directory.CreateDirectory(Folder);
        }
        catch (Exception e)
        {
            done += " can not make " + Folder + ", using " + Defaults + ": " + e.Message + ";";
            Folder = Defaults;
            return done;
        }
        foreach (var name in new string[] { "config.ini", "theme.css" })
        {
            var mine = Path.Combine(Folder, name);
            var given = Path.Combine(Defaults, name);
            if (File.Exists(mine) || !File.Exists(given)) continue;
            File.Copy(given, mine);
            done += " " + name + " copied from " + Defaults + ";";
        }
        return done;
    }

    //A file can briefly disappear or be empty during a save
    public static string Read(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            return text.Trim().Length == 0 ? null : text;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
