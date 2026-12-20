using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Xml;

namespace u5shell;

public static class ToastParser
{
    public static async Task<bool> Fill(NotificationItem item, string xml)
    {
        var doc = new XmlDocument();
        var settings = new XmlReaderSettings();
        settings.DtdProcessing = DtdProcessing.Prohibit;
        settings.XmlResolver = null;
        try
        {
            using (var reader = XmlReader.Create(new StringReader(xml), settings))
                doc.Load(reader);
        }
        catch (XmlException)
        {
            return false;
        }

        var toast = doc.DocumentElement;
        if (toast == null || toast.Name != "toast") return false;

        item.Launch = toast.GetAttribute("launch");
        item.LaunchType = toast.GetAttribute("activationType");

        // Example sound URI ms-winsoundevent:Notification.IM
        var audio = toast.SelectSingleNode("audio") as XmlElement;
        if (audio != null)
        {
            const string scheme = "ms-winsoundevent:";
            var src = audio.GetAttribute("src");
            if (audio.GetAttribute("silent").ToLowerInvariant() == "true") item.Sound = "";
            else if (src.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) item.Sound = src.Substring(scheme.Length);
        }

        XmlElement binding = null;
        foreach (XmlNode node in toast.SelectNodes("visual/binding"))
        {
            var b = node as XmlElement;
            if (b == null) continue;
            if (binding == null) binding = b;
            if (b.GetAttribute("template") == "ToastGeneric")
            {
                binding = b;
                break;
            }
        }
        if (binding == null) return false;

        var generic = binding.GetAttribute("template") == "ToastGeneric";
        ReadTexts(item, binding);
        await ReadImages(item, binding, generic);
        ReadActions(item, toast);
        return true;
    }

    static void ReadTexts(NotificationItem item, XmlElement binding)
    {
        var texts = new List<string>();
        foreach (XmlNode node in binding.SelectNodes(".//text"))
        {
            var t = node as XmlElement;
            if (t == null) continue;
            if (t.GetAttribute("placement") == "attribution") item.Attribution = t.InnerText;
            else if (t.InnerText.Length > 0) texts.Add(t.InnerText);
        }
        if (texts.Count == 0) return;

        item.Title = texts[0];
        var body = "";
        for (var i = 1; i < texts.Count; i++)
        {
            if (body.Length > 0) body += "\n";
            body += texts[i];
        }
        item.Body = body;
    }

    static async Task ReadImages(NotificationItem item, XmlElement binding, bool generic)
    {
        var logoTaken = false;
        var inlineTaken = false;
        foreach (XmlNode node in binding.SelectNodes(".//image"))
        {
            var im = node as XmlElement;
            if (im == null) continue;
            var place = im.GetAttribute("placement");
            var src = im.GetAttribute("src");
            if (src.Length == 0) continue;

            var legacyLogo = !generic && place.Length == 0 && !logoTaken;
            if (place == "appLogoOverride" || legacyLogo)
            {
                if (logoTaken) continue;
                logoTaken = true;
                item.Image = await ImageLoader.Load(src);
                item.ImageCircle = im.GetAttribute("hint-crop") == "circle";
            }
            else if (place == "hero")
            {
                item.Hero = await ImageLoader.Load(src);
            }
            else if (generic && place.Length == 0 && !inlineTaken)
            {
                inlineTaken = true;
                item.Inline = await ImageLoader.Load(src);
            }
        }
    }

    static void ReadActions(NotificationItem item, XmlElement toast)
    {
        var actions = toast.SelectSingleNode("actions") as XmlElement;
        if (actions == null) return;

        foreach (XmlNode node in actions.SelectNodes("input"))
        {
            var input = node as XmlElement;
            if (input == null) continue;
            if (input.GetAttribute("type") != "text") continue;
            if (item.Inputs.Count > 0) break;
            var i = new InputItem();
            i.Id = input.GetAttribute("id");
            i.Placeholder = input.GetAttribute("placeHolderContent");
            item.Inputs.Add(i);
        }

        foreach (XmlNode node in actions.SelectNodes("action"))
        {
            var a = node as XmlElement;
            if (a == null) continue;
            if (a.GetAttribute("placement") == "contextmenu") continue;
            if (item.Actions.Count >= 4) break;
            var label = a.GetAttribute("content");
            if (label.Length == 0) continue;

            var action = new ActionItem();
            action.Label = label;
            action.IsToast = true;
            action.ToastArgs = a.GetAttribute("arguments");
            action.ActivationType = a.GetAttribute("activationType");
            action.InputId = a.GetAttribute("hint-inputId");
            item.Actions.Add(action);
        }
    }
}