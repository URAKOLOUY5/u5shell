using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;

namespace u5shell;

public class SvgImage
{
    class Paint
    {
        public string Fill = "#000000";
        public string Stroke = "none";
        public string Color = "#000000";
        public string FillRule = "nonzero";
        public string Cap = "butt";
        public string Join = "miter";
        public double StrokeWidth = 1;
        public double FillOpacity = 1;
        public double StrokeOpacity = 1;

        public Paint Copy()
        {
            return (Paint)MemberwiseClone();
        }
    }

    readonly Dictionary<string, XElement> ids = new Dictionary<string, XElement>();
    readonly Dictionary<string, Dictionary<string, string>> classes = new Dictionary<string, Dictionary<string, string>>();
    readonly XElement root;

    //Visible part of the drawing
    public Rect ViewBox;

    public SvgImage(XElement svg)
    {
        root = svg;
        ViewBox = ReadViewBox(svg);
        foreach (var e in svg.DescendantsAndSelf())
        {
            var id = (string)e.Attribute("id");
            if (id != null) ids[id] = e;
            if (e.Name.LocalName != "style") continue;
            foreach (Match m in Regex.Matches(e.Value, @"\.([\w-]+)\s*\{([^}]*)\}"))
                classes[m.Groups[1].Value] = Declarations(m.Groups[2].Value);
        }
    }

    // ColorScheme-Text follows the theme text color
    public void Draw(DrawingContext dc, Color text)
    {
        classes["ColorScheme-Text"] = new Dictionary<string, string> { { "color", string.Format("#{0:x2}{1:x2}{2:x2}", text.R, text.G, text.B) } };
        Children(dc, root, new Paint(), 0);
    }

    void Children(DrawingContext dc, XElement parent, Paint paint, int depth)
    {
        foreach (var e in parent.Elements())
            Element(dc, e, paint, depth);
    }

    void Element(DrawingContext dc, XElement e, Paint inherited, int depth)
    {
        var tag = e.Name.LocalName;
        if (tag == "defs" || tag == "style" || tag == "metadata" || tag == "title" || tag == "clipPath"
            || tag == "linearGradient" || tag == "radialGradient" || depth > 20) return;

        var style = StyleOf(e);
        string value;
        if (style.TryGetValue("display", out value) && value == "none") return;
        var paint = Inherit(inherited, style);

        var pushed = new List<IDisposable>();
        var transform = ReadTransform((string)e.Attribute("transform"));
        if (!transform.IsIdentity) pushed.Add(dc.PushTransform(transform));
        if (style.TryGetValue("opacity", out value))
        {
            pushed.Add(dc.PushOpacity(Math.Max(0, Math.Min(1, Number(value, 1)))));
        }
        var clip = style.TryGetValue("clip-path", out value) ? ClipOf(value) : null;
        if (clip != null) pushed.Add(dc.PushGeometryClip(clip));

        if (tag == "g" || tag == "svg" || tag == "a") Children(dc, e, paint, depth + 1);
        else if (tag == "use")
        {
            var used = Referenced(e);
            if (used != null)
            {
                pushed.Add(dc.PushTransform(Matrix.CreateTranslation(Length(e, "x"), Length(e, "y"))));
                Element(dc, used, paint, depth + 1);
            }
        }
        else
        {
            var shape = Shape(e, paint.FillRule);
            if (shape != null) Fill(dc, shape, paint);
        }
        for (var i = pushed.Count - 1; i >= 0; i--) pushed[i].Dispose();
    }

    void Fill(DrawingContext dc, Geometry shape, Paint paint)
    {
        var fill = BrushOf(paint.Fill, paint, paint.FillOpacity);
        Pen pen = null;
        var stroke = BrushOf(paint.Stroke, paint, paint.StrokeOpacity);
        if (stroke != null && paint.StrokeWidth > 0)
        {
            var cap = paint.Cap == "round" ? PenLineCap.Round : paint.Cap == "square" ? PenLineCap.Square : PenLineCap.Flat;
            var join = paint.Join == "round" ? PenLineJoin.Round : paint.Join == "bevel" ? PenLineJoin.Bevel : PenLineJoin.Miter;
            pen = new Pen(stroke, paint.StrokeWidth, null, cap, join, 10);
        }
        if (fill != null || pen != null) dc.DrawGeometry(fill, pen, shape);
    }

    static Geometry Shape(XElement e, string rule)
    {
        var tag = e.Name.LocalName;
        if (tag == "path") return PathData((string)e.Attribute("d"), rule == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero);
        if (tag == "rect")
        {
            var width = Length(e, "width");
            var height = Length(e, "height");
            if (width <= 0 || height <= 0) return null;
            // One radius applies to both axes
            var rx = e.Attribute("rx") != null ? Length(e, "rx") : Length(e, "ry");
            var ry = e.Attribute("ry") != null ? Length(e, "ry") : rx;
            return new RectangleGeometry(new Rect(Length(e, "x"), Length(e, "y"), width, height), Math.Min(rx, width / 2), Math.Min(ry, height / 2));
        }
        if (tag == "circle") { var r = Length(e, "r"); var cx = Length(e, "cx"); var cy = Length(e, "cy"); return new EllipseGeometry(new Rect(cx - r, cy - r, r * 2, r * 2)); }
        if (tag == "ellipse") { var rx = Length(e, "rx"); var ry = Length(e, "ry"); var cx = Length(e, "cx"); var cy = Length(e, "cy"); return new EllipseGeometry(new Rect(cx - rx, cy - ry, rx * 2, ry * 2)); }
        if (tag == "line") return new LineGeometry(new Point(Length(e, "x1"), Length(e, "y1")), new Point(Length(e, "x2"), Length(e, "y2")));
        if (tag == "polygon" || tag == "polyline")
        {
            var n = Numbers((string)e.Attribute("points"));
            if (n.Count < 4) return null;
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.SetFillRule(rule == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero);
                context.BeginFigure(new Point(n[0], n[1]), true);
                for (var i = 2; i + 1 < n.Count; i += 2) context.LineTo(new Point(n[i], n[i + 1]), true);
                context.EndFigure(tag == "polygon");
            }
            return geometry;
        }
        return null;
    }


    class Scanner
    {
        readonly string text;
        int at;

        public Scanner(string text)
        {
            this.text = text;
        }

        void Skip()
        {
            while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ',')) at++;
        }

        public bool Command(out char command)
        {
            Skip();
            command = '\0';
            if (at >= text.Length || !char.IsLetter(text[at])) return false;
            command = text[at++];
            return true;
        }

        public bool HasNumber
        {
            get
            {
                Skip();
                return at < text.Length && (char.IsDigit(text[at]) || text[at] == '-' || text[at] == '+' || text[at] == '.');
            }
        }

        // Read 1.5.5 as 1.5 and .5, and 1-2 as 1 and -2
        public double Number()
        {
            Skip();
            var start = at;
            if (at < text.Length && (text[at] == '-' || text[at] == '+')) at++;
            while (at < text.Length && char.IsDigit(text[at])) at++;
            if (at < text.Length && text[at] == '.') at++;
            while (at < text.Length && char.IsDigit(text[at])) at++;
            if (at + 1 < text.Length && (text[at] == 'e' || text[at] == 'E') && (char.IsDigit(text[at + 1]) || text[at + 1] == '-' || text[at + 1] == '+'))
            {
                at += 2;
                while (at < text.Length && char.IsDigit(text[at])) at++;
            }
            double n;
            if (!double.TryParse(text.Substring(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out n))
                throw new FormatException("bad path data");
            return n;
        }

        // Arc flags can run together. Read one digit at a time
        public bool Flag()
        {
            Skip();
            if (at >= text.Length) throw new FormatException("bad path data");
            return text[at++] == '1';
        }
    }

    static Geometry PathData(string data, FillRule rule)
    {
        if (string.IsNullOrEmpty(data)) return null;
        var geometry = new StreamGeometry();
        var s = new Scanner(data);
        using (var context = geometry.Open())
        {
            context.SetFillRule(rule);
            var at = new Point();
            var start = new Point();
            //  S and T reflect the previous control point
            var control = new Point();
            var last = ' ';
            var open = false;
            char command;
            while (s.Command(out command))
            {
                var c = char.ToUpperInvariant(command);
                var relative = char.IsLower(command);
                if (c == 'Z')
                {
                    if (open) { context.LineTo(start, true); context.EndFigure(true); }
                    at = start;
                    open = false;
                    last = c;
                    continue;
                }
                do
                {
                    var origin = relative ? (Vector)at : new Vector();
                    if (c == 'M')
                    {
                        if (open) context.EndFigure(false);
                        at = new Point(s.Number(), s.Number()) + origin;
                        start = at;
                        context.BeginFigure(at, true);
                        open = true;
                        //  Extra coordinate pairs after a move draw lines
                        last = 'M';
                        c = 'L';
                        continue;
                    }
                    if (!open)
                    {
                        context.BeginFigure(at, true);
                        start = at;
                        open = true;
                    }
                    if (c == 'L') at = new Point(s.Number(), s.Number()) + origin;
                    else if (c == 'H') at = new Point(s.Number() + origin.X, at.Y);
                    else if (c == 'V') at = new Point(at.X, s.Number() + origin.Y);
                    if (c == 'L' || c == 'H' || c == 'V') context.LineTo(at, true);
                    else if (c == 'C' || c == 'S')
                    {
                        var first = c == 'C' ? new Point(s.Number(), s.Number()) + origin
                            : last == 'C' || last == 'S' ? at + (at - control) : at;
                        control = new Point(s.Number(), s.Number()) + origin;
                        at = new Point(s.Number(), s.Number()) + origin;
                        context.CubicBezierTo(first, control, at, true);
                    }
                    else if (c == 'Q' || c == 'T')
                    {
                        control = c == 'Q' ? new Point(s.Number(), s.Number()) + origin
                            : last == 'Q' || last == 'T' ? at + (at - control) : at;
                        at = new Point(s.Number(), s.Number()) + origin;
                        context.QuadraticBezierTo(control, at, true);
                    }
                    else if (c == 'A')
                    {
                        var radius = new Size(Math.Abs(s.Number()), Math.Abs(s.Number()));
                        var angle = s.Number();
                        var large = s.Flag();
                        var sweep = s.Flag();
                        at = new Point(s.Number(), s.Number()) + origin;
                        context.ArcTo(at, radius, angle, large, sweep ? SweepDirection.Clockwise : SweepDirection.CounterClockwise, true);
                    }
                    else throw new FormatException("unknown path command " + command);
                    last = c;
                }
                while (s.HasNumber);
            }
            if (open) context.EndFigure(false);
        }
        return geometry;
    }

    // Styles and colors

    static Dictionary<string, string> Declarations(string text)
    {
        var result = new Dictionary<string, string>();
        foreach (var part in text.Split(';'))
        {
            var colon = part.IndexOf(':');
            if (colon > 0) result[part.Substring(0, colon).Trim()] = part.Substring(colon + 1).Trim();
        }
        return result;
    }

    static readonly string[] Properties = { "fill", "stroke", "color", "opacity", "fill-opacity", "stroke-opacity", "stroke-width",
        "stroke-linecap", "stroke-linejoin", "fill-rule", "display", "clip-path", "stop-color", "stop-opacity" };

    //Apply attributes first, then classes, then inline styles
    Dictionary<string, string> StyleOf(XElement e)
    {
        var style = new Dictionary<string, string>();
        foreach (var name in Properties)
        {
            var a = e.Attribute(name);
            if (a != null) style[name] = a.Value;
        }
        var cls = (string)e.Attribute("class");
        if (cls != null)
            foreach (var name in cls.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Dictionary<string, string> rule;
                if (!classes.TryGetValue(name, out rule)) continue;
                foreach (var pair in rule) style[pair.Key] = pair.Value;
            }
        var inline = (string)e.Attribute("style");
        if (inline != null)
            foreach (var pair in Declarations(inline)) style[pair.Key] = pair.Value;
        return style;
    }

    static Paint Inherit(Paint parent, Dictionary<string, string> style)
    {
        var p = parent.Copy();
        string v;
        if (style.TryGetValue("fill", out v)) p.Fill = v;
        if (style.TryGetValue("stroke", out v)) p.Stroke = v;
        if (style.TryGetValue("color", out v)) p.Color = v;
        if (style.TryGetValue("fill-rule", out v)) p.FillRule = v;
        if (style.TryGetValue("stroke-linecap", out v)) p.Cap = v;
        if (style.TryGetValue("stroke-linejoin", out v)) p.Join = v;
        if (style.TryGetValue("stroke-width", out v)) p.StrokeWidth = Number(v, 1);
        if (style.TryGetValue("fill-opacity", out v)) p.FillOpacity = Number(v, 1);
        if (style.TryGetValue("stroke-opacity", out v)) p.StrokeOpacity = Number(v, 1);
        return p;
    }

    IBrush BrushOf(string value, Paint paint, double opacity)
    {
        if (value == "none") return null;
        if (value.StartsWith("url(")) return Gradient(Id(value), opacity);
        if (value == "currentColor") value = paint.Color;
        Color color;
        if (!TryColor(value, out color)) return null;
        var brush = new SolidColorBrush(color);
        brush.Opacity = Math.Max(0, Math.Min(1, opacity));
        return brush;
    }

    static bool TryColor(string value, out Color color)
    {
        color = Colors.Black;
        value = value.Trim();
        if (value.StartsWith("rgb"))
        {
            var n = Numbers(value.Substring(value.IndexOf('(') + 1).TrimEnd(')'));
            if (n.Count < 3) return false;
            color = Color.FromRgb((byte)n[0], (byte)n[1], (byte)n[2]);
            return true;
        }
        Color parsed;
        if (Color.TryParse(value, out parsed)) { color = parsed; return true; }
        return false;
    }

    static string Id(string url)
    {
        var hash = url.IndexOf('#');
        var end = url.IndexOf(')');
        return hash >= 0 && end > hash ? url.Substring(hash + 1, end - hash - 1).Trim('\'', '"') : "";
    }

    XElement Referenced(XElement e)
    {
        var href = e.Attribute("href") ?? e.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"));
        XElement found;
        return href != null && href.Value.StartsWith("#") && ids.TryGetValue(href.Value.Substring(1), out found) ? found : null;
    }

    IBrush Gradient(string id, double opacity)
    {
        XElement e;
        if (!ids.TryGetValue(id, out e)) return null;
        var chain = new List<XElement>();
        for (var at = e; at != null && chain.Count < 5; at = Referenced(at)) chain.Add(at);
        var get = delegate(string name)
        {
            foreach (var c in chain)
                if (c.Attribute(name) != null) return c.Attribute(name).Value;
            return null;
        };
        var stops = new GradientStops();
        foreach (var c in chain)
        {
            foreach (var stop in c.Elements())
            {
                if (stop.Name.LocalName != "stop") continue;
                var style = StyleOf(stop);
                string v;
                var color = Colors.Black;
                if (style.TryGetValue("stop-color", out v)) TryColor(v, out color);
                if (style.TryGetValue("stop-opacity", out v)) color = Color.FromArgb((byte)Math.Round(255 * Math.Max(0, Math.Min(1, Number(v, 1)))), color.R, color.G, color.B);
                stops.Add(new GradientStop(color, Number((string)stop.Attribute("offset"), 0)));
            }
            if (stops.Count > 0) break;
        }
        if (stops.Count == 0) return null;
        var user = get("gradientUnits") == "userSpaceOnUse";
        var unit = user ? RelativeUnit.Absolute : RelativeUnit.Relative;
        GradientBrush brush;
        if (e.Name.LocalName == "radialGradient")
        {
            var radial = new RadialGradientBrush();
            radial.GradientStops = stops;
            var fallback = user ? 0 : 0.5;
            radial.Center = new RelativePoint(Number(get("cx"), fallback), Number(get("cy"), fallback), unit);
            radial.GradientOrigin = new RelativePoint(Number(get("fx"), Number(get("cx"), fallback)), Number(get("fy"), Number(get("cy"), fallback)), unit);
            var r = Number(get("r"), fallback);
            radial.RadiusX = new RelativeScalar(r, unit);
            radial.RadiusY = new RelativeScalar(r, unit);
            brush = radial;
        }
        else
        {
            var linear  = new LinearGradientBrush();
            linear.GradientStops = stops;
            linear.StartPoint = new RelativePoint(Number(get("x1"), 0), Number(get("y1"), 0), unit);
            linear.EndPoint = new RelativePoint(Number(get("x2"), user ? 0 : 1), Number(get("y2"), 0), unit);
            brush = linear;
        }
        var transform = ReadTransform(get("gradientTransform"));
        if (!transform.IsIdentity) brush.Transform = new MatrixTransform(transform);
        brush.Opacity = Math.Max(0, Math.Min(1, opacity));
        return brush;
    }

    Geometry ClipOf(string url)
    {
        XElement e;
        if (!ids.TryGetValue(Id(url), out e)) return null;
        var group = new GeometryGroup();
        foreach (var child in e.Elements())
        {
            var shape = child.Name.LocalName == "use" ? Referenced(child) ?? child : child;
            var geometry = Shape(shape, "nonzero");
            if (geometry == null) continue;
            var transform = ReadTransform((string)shape.Attribute("transform"));
            if (!transform.IsIdentity) geometry.Transform = new MatrixTransform(transform);
            group.Children.Add(geometry);
        }
        return group.Children.Count > 0 ? group : null;
    }

    // Numbers

    // Apply SVG transforms from right to left
    static Matrix ReadTransform(string value)
    {
        var result = Matrix.Identity;
        if (string.IsNullOrEmpty(value)) return result;
        foreach (Match m in Regex.Matches(value, @"(\w+)\s*\(([^)]*)\)"))
        {
            var n = Numbers(m.Groups[2].Value);
            if (n.Count == 0) continue;
            var step = Matrix.Identity;
            var what = m.Groups[1].Value;
            if (what == "translate") step = Matrix.CreateTranslation(n[0], n.Count > 1 ? n[1] : 0);
            else if (what == "scale") step = Matrix.CreateScale(n[0], n.Count > 1 ? n[1] : n[0]);
            else if (what == "rotate") step = Matrix.CreateRotation(n[0] * Math.PI / 180, new Point(n.Count > 2 ? n[1] : 0, n.Count > 2 ? n[2] : 0));
            else if (what == "skewX") step = Matrix.CreateSkew(n[0] * Math.PI / 180, 0);
            else if (what == "skewY") step = Matrix.CreateSkew(0, n[0] * Math.PI / 180);
            else if (what == "matrix" && n.Count == 6) step = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]);
            else continue;
            result = step * result;
        }
        return result;
    }

    static List<double> Numbers(string value)
    {
        var result = new List<double>();
        if (value == null) return result;
        var s = new Scanner(value);
        while (s.HasNumber) result.Add(s.Number());
        return result;
    }

    // Accept 12, 12px and 50%
    static double Number(string value, double fallback)
    {
        if (value == null) return fallback;
        value = value.Trim();
        double factor = 1;
        if (value.EndsWith("%"))
        {
            factor = 0.01;
            value = value.Substring(0, value.Length - 1);
        }
        else if (value.EndsWith("px")) value = value.Substring(0, value.Length - 2);
        double n;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? n * factor : fallback;
    }

    static double Length(XElement e, string name)
    {
        return Number((string)e.Attribute(name), 0);
    }

    static Rect ReadViewBox(XElement svg)
    {
        var n = Numbers((string)svg.Attribute("viewBox"));
        if (n.Count == 4 && n[2] > 0 && n[3] > 0) return new Rect(n[0], n[1], n[2], n[3]);
        var width = Number((string)svg.Attribute("width"), 0);
        var height = Number((string)svg.Attribute("height"), 0);
        return new Rect(0, 0, width > 0 ? width : 16, height > 0 ? height : 16);
    }
}