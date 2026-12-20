using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace u5shell;

public static class RunnerSearch
{
    [DllImport("user32.dll")]
    static extern bool OpenClipboard(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    static extern IntPtr SetClipboardData(uint format, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool CloseClipboard();

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalFree(IntPtr h);

    // Replace %s with the query. An empty URL disables web search
    public static List<StartRow> Find(string text, string web, Action<SessionAction> session)
    {
        var rows = new List<StartRow>();
        var result = Calc.Solve(text);
        if (result != null)
        {
            rows.Add(StartRow.Title(Locale.Get("runner.calculator")));
            rows.Add(Row("= " + result, "", Locale.Get("runner.copy-result"), delegate { Copy(result); }));
        }
        // A leading = skips all other searches
        if (text.StartsWith("=")) return rows;

        var found = StartSearch.Find(text);
        // Skip the empty result if web search is available
        if (found.Count == 1 && found[0].Passive) found.Clear();
        rows.AddRange(found);

        var actions = Session.Actions.FindAll(delegate(SessionAction a) { return text.Length > 1 && a.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase); });
        if (actions.Count > 0) rows.Add(StartRow.Title(Locale.Get("start.power")));
        foreach (var action in actions)
        {
            var a = action;
            rows.Add(Row(a.Name, a.Glyph, null, delegate { session(a); }));
        }

        // Accept bare URLs like github.com/user
        var address = Regex.IsMatch(text, @"^([a-z0-9-]+\.)+(com|org|net|io|dev|app|gg|me|tv|info|de|uk|ua|ru|fr|nl|pl)(/\S*)?$", RegexOptions.IgnoreCase);
        if (address || web.Length > 0) rows.Add(StartRow.Title(Locale.Get("runner.web")));
        if (address) rows.Add(Row(Locale.Format("common.open-item", text), "", null, delegate { Launcher.Open("https://" + text, "", "", false); }));
        if (web.Length > 0)
        {
            var url = web.Replace("%s", Uri.EscapeDataString(text));
            rows.Add(Row(Locale.Format("runner.search-web", text), "", url, delegate { Launcher.Open(url, "", "", false); }));
        }
        if (rows.Count == 0) rows.Add(StartRow.Title(Locale.Get("common.no-matches")));
        return rows;
    }

    static StartRow Row(string text, string glyph, string tip, Action run)
    {
        var r = new StartRow();
        r.Text = text;
        r.Glyph = glyph;
        r.Tip = tip;
        r.Run = run;
        return r;
    }

    static void Copy(string text)
    {
        try
        {
            SetText(text);
        }
        catch (Exception e)
        {
            // Another app has the clipboard open
            if (Launcher.Log != null) Launcher.Log("copy failed: " + e.Message);
        }
    }

    static void SetText(string text)
    {
        var buffer = System.Text.Encoding.Unicode.GetBytes(text + "\0");
        for (var i = 0; i < 10; i++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                System.Threading.Thread.Sleep(100);
                continue;
            }
            try
            {
                EmptyClipboard();
                var data = GlobalAlloc(2, new UIntPtr((uint)buffer.Length));
                if (data == IntPtr.Zero) return;
                var address = GlobalLock(data);
                if (address == IntPtr.Zero)
                {
                    GlobalFree(data);
                    return;
                }
                Marshal.Copy(buffer, 0, address, buffer.Length);
                GlobalUnlock(data);
                if (SetClipboardData(13, data) == IntPtr.Zero) GlobalFree(data);
                return;
            }
            finally
            {
                CloseClipboard();
            }
        }
    }
}