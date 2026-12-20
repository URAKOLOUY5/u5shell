using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace u5shell;

internal static class Locale
{
    record Catalog(string Language, Dictionary<string, string> Messages);

    static readonly Catalog english = English();
    static List<Catalog> catalogs = new() { english };
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en");

    static Catalog English()
    {
        using var stream = typeof(Locale).Assembly.GetManifestResourceStream("u5shell.locales.en.ini");
        using var reader = new StreamReader(stream);
        return new Catalog("en", ShellConfig.Read(reader.ReadToEnd()).Messages());
    }

    // Load translations before building widgets and flyouts
    public static void Load(string language, string defaults, string folder)
    {
        Culture = Resolve(language);
        var next = new List<Catalog>();
        void Add(string root, CultureInfo culture)
        {
            var path = Path.Combine(root, "locales", culture.Name + ".ini");
            if (!File.Exists(path)) return;
            var text = ConfigFiles.Read(path);
            if (text != null) next.Add(new Catalog(culture.TwoLetterISOLanguageName, ShellConfig.Read(text).Messages()));
        }

        void AddLanguage(CultureInfo culture)
        {
            if (!string.Equals(folder, defaults, StringComparison.OrdinalIgnoreCase)) Add(folder, culture);
            Add(defaults, culture);
        }

        for (var culture = Culture; culture.Name.Length > 0 && culture.Name != "en"; culture = culture.Parent)
            AddLanguage(culture);
        AddLanguage(CultureInfo.GetCultureInfo("en"));
        next.Add(english);
        catalogs = next;
    }

    static CultureInfo Resolve(string language)
    {
        if (string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return CultureInfo.CurrentUICulture;
        try
        {
            return CultureInfo.GetCultureInfo(language.Replace('_', '-'));
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo("en");
        }
    }

    public static string Get(string key) => Render(key, null, null);

    public static string Format(string key, params object[] args) => Render(key, null, args);

    public static string Plural(string key, int count) => Render(key, count, new object[] { count });

    static string Render(string key, int? count, object[] args)
    {
        foreach (var catalog in catalogs)
        {
            // Use the fallback language's plural rules for its strings
            var name = count.HasValue ? key + "-" + Form(catalog.Language, count.Value) : key;
            if (!catalog.Messages.TryGetValue(name, out var text)) continue;
            if (args == null) return text;
            try
            {
                return string.Format(CultureInfo.CurrentCulture, text, args);
            }
            catch (FormatException)
            {
                //Ignore bad overrides so the menu still opens
            }
        }
        return "#" + key;
    }

    static string Form(string language, int n)
    {
        if (language == "ru" || language == "uk")
        {
            if (n % 100 is >= 11 and <= 14) return "many";
            if (n % 10 == 1) return "one";
            if (n % 10 is >= 2 and <= 4) return "few";
            return "many";
        }
        return n == 1 ? "one" : "other";
    }
}