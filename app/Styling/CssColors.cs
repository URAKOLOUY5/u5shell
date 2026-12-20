using System;
using System.Globalization;
using Avalonia.Media;

namespace u5shell;

public static class CssColors
{
    public static Color Parse(string text)
    {
        if (text == null) return Colors.Transparent;
        text = text.Trim().ToLowerInvariant();
        if (text.Length == 0 || text == "transparent" || text == "none") return Colors.Transparent;
        if (text == "white") return Colors.White;
        if (text == "black") return Colors.Black;
        if (text.StartsWith("#"))
        {
            var h = text.Substring(1);
            if (h.Length == 3 || h.Length == 4)
            {
                var expanded = "";
                foreach (var ch in h) expanded += ch.ToString() + ch.ToString();
                h = expanded;
            }
            try
            {
                if (h.Length == 6) return Color.FromRgb(Convert.ToByte(h.Substring(0, 2), 16), Convert.ToByte(h.Substring(2, 2), 16), Convert.ToByte(h.Substring(4, 2), 16));
                if (h.Length == 8) return Color.FromArgb(Convert.ToByte(h.Substring(6, 2), 16), Convert.ToByte(h.Substring(0, 2), 16), Convert.ToByte(h.Substring(2, 2), 16), Convert.ToByte(h.Substring(4, 2), 16));
            }
            catch (FormatException)
            {
            }
            return Colors.Transparent;
        }
        var open = text.IndexOf('(');
        var close = text.LastIndexOf(')');
        if (open >= 0 && close > open)
        {
            var p = text.Substring(open + 1, close - open - 1).Split(',');
            if (p.Length >= 3)
            {
                double r, g, b;
                if (!double.TryParse(p[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out r)) return Colors.Transparent;
                if (!double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out g)) return Colors.Transparent;
                if (!double.TryParse(p[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out b)) return Colors.Transparent;
                byte a = 255;
                if (p.Length > 3)
                {
                    double alpha;
                    if (double.TryParse(p[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out alpha)) a = (byte)Math.Max(0, Math.Min(255, Math.Round(alpha * 255)));
                }
                return Color.FromArgb(a, (byte)Math.Max(0, Math.Min(255, r)), (byte)Math.Max(0, Math.Min(255, g)), (byte)Math.Max(0, Math.Min(255, b)));
            }
        }
        Color parsed;
        return Color.TryParse(text, out parsed) ? parsed : Colors.Transparent;
    }
}