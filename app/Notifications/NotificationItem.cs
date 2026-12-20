using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace u5shell;

public class ActionItem
{
    public string Label;
    public string Command;
    public string Args;
    public bool IsToast;
    public string ToastArgs;
    public string ActivationType;
    public string InputId;
}

public class InputItem
{
    public string Id;
    public string Placeholder;
}

public class NotificationItem
{
    public uint Id;
    public string App;
    public string Title;
    public string Body;
    public DateTime Time;
    public string Aumid;
    public IImage Icon;
    public IImage Image;
    public bool ImageCircle = true;
    public IImage Hero;
    public IImage Inline;
    public string Attribution = "";
    public string Launch = "";
    public string LaunchType = "";
    public string Sound;
    public Action Clicked;
    public List<ActionItem> Actions = new List<ActionItem>();
    public List<InputItem> Inputs = new List<InputItem>();

    public NotificationItem(uint id, string app, string title, string body, DateTime time)
    {
        Id = id;
        App = app;
        Title = title;
        Body = body;
        Time = time;
    }
}