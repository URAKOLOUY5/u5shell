using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace u5shell;

public static class ToastSound
{
    public static bool Enabled = true;
    //  Match lowercase process names with or without .exe, app names or AUMIDs
    public static List<string> Silent = new List<string>();
    // System follows Windows. Dark sounds live under Media\dm
    public static string Variant = "system";

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern bool PlaySound(string sound, IntPtr module, uint flags);

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    static extern bool PlaySound(IntPtr memory, IntPtr module, uint flags);

    const uint SND_ASYNC = 0x0001;
    const uint SND_NODEFAULT = 0x0002;
    const uint SND_MEMORY = 0x0004;
    const uint SND_ALIAS = 0x00010000;

    public static void Play(NotificationItem n)
    {
        if (!Enabled || n.Sound == "") return;
        foreach (var p in Silent)
            if (Matches(n, p)) return;
        // Play alarms and calls once. The card has no stop button
        if (n.Sound != null && PlayEvent(n.Sound)) return;
        PlayEvent("Notification.Default");
    }

    static bool PlayEvent(string alias)
    {
        if (Variant != "light" && Variant != "dark")
            return PlaySound(alias, IntPtr.Zero, SND_ALIAS | SND_ASYNC | SND_NODEFAULT);

        var file = SchemeFile(alias);
        if (file == null) return false;
        //  An empty sound is an explicit choice to stay silent
        if (file.Length == 0) return true;
        file = PickVariant(file, Variant == "dark");
        var wave = Load(file);
        //  Play from memory to prevent Windows from substituting the dark variant
        return wave != IntPtr.Zero && PlaySound(wave, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
    }

    // Null means the event is missing. An empty string means silence
    static string SchemeFile(string alias)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(@"AppEvents\Schemes\Apps\.Default\" + alias + @"\.Current"))
        {
            if (key == null) return null;
            var value = key.GetValue("") as string;
            return value == null ? "" : Environment.ExpandEnvironmentVariables(value.Trim());
        }
    }

    // Media holds the light sounds and Media\dm holds the dark ones
    static string PickVariant(string file, bool dark)
    {
        var folder = Path.GetDirectoryName(file);
        var name = Path.GetFileName(file);
        if (folder == null) return file;
        var inDm = string.Equals(Path.GetFileName(folder), "dm", StringComparison.OrdinalIgnoreCase);
        var other = dark ? (inDm ? file : Path.Combine(folder, "dm", name)) : (inDm ? Path.Combine(Path.GetDirectoryName(folder), name) : file);
        return File.Exists(other) ? other : file;
    }

    // Keep the buffer alive during asynchronous playback
    static Dictionary<string, IntPtr> loaded = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

    static IntPtr Load(string file)
    {
        IntPtr wave;
        if (loaded.TryGetValue(file, out wave)) return wave;
        try
        {
            var bytes = File.ReadAllBytes(file);
            wave = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, wave, bytes.Length);
        }
        catch (Exception)
        {
            wave = IntPtr.Zero;
        }
        loaded[file] = wave;
        return wave;
    }

    static bool Matches(NotificationItem n, string pattern)
    {
        var p = Bare(pattern);
        if (p.Length == 0) return false;
        if (Bare(n.App) == p) return true;
        if (n.Aumid == null) return false;
        var aumid = n.Aumid.ToLowerInvariant();
        if (Bare(aumid) == p) return true;
        //Desktop apps use the exe path. Packaged apps use Package_id!App
        var cut = Math.Max(aumid.LastIndexOf('\\'), aumid.LastIndexOf('!'));
        if (cut >= 0 && Bare(aumid.Substring(cut + 1)) == p) return true;
        var bang = aumid.IndexOf('!');
        return bang > 0 && aumid.Substring(0, bang).Contains(p);
    }

    static string Bare(string s)
    {
        if (s == null) return "";
        s = s.Trim().ToLowerInvariant();
        return s.EndsWith(".exe") ? s.Substring(0, s.Length - 4) : s;
    }
}