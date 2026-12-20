using System;
using System.Collections.Generic;

namespace u5shell;

public static class NotificationStore
{
    const int Max = 100;

    public static List<NotificationItem> Items = new List<NotificationItem>();
    public static event Action Changed;

    public static void Add(NotificationItem n)
    {
        Items.Insert(0, n);
        if (Items.Count > Max) Items.RemoveRange(Max, Items.Count - Max);
        Raise();
    }

    public static void Remove(NotificationItem n)
    {
        if (Items.Remove(n)) Raise();
    }

    //Suppress popups but keep notifications in history. Save this setting across restarts.
    static bool? quiet;

    static string QuietFile
    {
        get { return ConfigFiles.State("dnd.on"); }
    }

    public static bool DoNotDisturb
    {
        get
        {
            if (!quiet.HasValue) quiet = System.IO.File.Exists(QuietFile);
            return quiet.Value;
        }
        set
        {
            if (DoNotDisturb == value) return;
            quiet = value;
            try
            {
                if (value) System.IO.File.WriteAllText(QuietFile, "");
                else System.IO.File.Delete(QuietFile);
            }
            catch (Exception)
            {
            }
            Raise();
        }
    }

    public static void Clear()
    {
        if (Items.Count == 0) return;
        Items.Clear();
        Raise();
    }

    static void Raise()
    {
        if (Changed != null) Changed();
    }
}