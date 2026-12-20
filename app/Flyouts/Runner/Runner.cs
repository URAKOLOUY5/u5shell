using System;
using System.Collections.Generic;
using Avalonia.Input;

namespace u5shell;

public class Runner : SearchPopup
{
    string web;

    protected override string Section { get { return "runner"; } }
    protected override string[] Classes { get { return classes; } }
    static readonly string[] classes = { "runner" };
    protected override string Hint { get { return Locale.Get("runner.hint"); } }
    public static void Use(ShellConfig newConfig)
    {
        Setup(newConfig);
        AppCatalog.Refresh();
    }

    public static void Toggle()
    {
        Toggle<Runner>();
    }

    protected override void Opened()
    {
        if (!settings.TryGetValue("web", out web)) web = "https://duckduckgo.com/?q=%s";
        list.Root.IsVisible = false;
        AppCatalog.Changed += Fill;
    }

    protected override void Removed()
    {
        AppCatalog.Changed -= Fill;
    }

    protected override void Fill()
    {
        var text = search.Text.Trim();
        list.Root.IsVisible = text.Length > 0;
        list.Fill(text.Length > 0 ? RunnerSearch.Find(text, web, RunSession) : new List<StartRow>());
        list.Step(1);
    }

    void RunSession(SessionAction action)
    {
        // Honor the same confirmation setting as Start
        if (action.Confirm && config.Flag("start", "confirm", true)) SessionScreen.Show(action, screen);
        else action.Run();
    }

    protected override void Activate(StartRow row, KeyModifiers modifiers)
    {
        if (row == null || row.Passive) return;
        Leave();
        // Ctrl+Shift+Enter runs as administrator
        var admin = modifiers == (KeyModifiers.Control | KeyModifiers.Shift);
        if (admin && row.App != null && row.App.CanElevate) row.App.OpenAsAdmin();
        else row.Run();
    }
}