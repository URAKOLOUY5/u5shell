using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using AngleSharp;
using AngleSharp.Css;
using AngleSharp.Css.Values;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;
using AngleSharp.Dom;
using AngleSharp.Dom.Events;
using AngleSharp.Css.Dom.Events;
using AngleSharp.Browser;
using AngleSharp.Text;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Media.Immutable;
using Avalonia.Media.Transformation;
using Avalonia.Styling;

namespace u5shell;

sealed class BorderColorConverter(DeclarationInfo color, IValueConverter image) : IValueConverter, IValueAggregator
{
    public ICssValue Convert(StringSource source)
    {
        if (source.Content.AsSpan(source.Index).StartsWith("linear-gradient(", StringComparison.OrdinalIgnoreCase))
            return image.Convert(source);
        return color.Converter.Convert(source);
    }

    public ICssValue[] Split(ICssValue value)
    {
        if (value is CssLinearGradientValue) return [value, value, value, value];
        return color.Aggregator?.Split(value);
    }

    public ICssValue Merge(ICssValue[] values) => color.Aggregator?.Merge(values);

    public static IDeclarationFactory CreateFactory()
    {
        var factory = new DefaultDeclarationFactory();
        var image = factory.Create("border-image-source").Converter;
        var color = factory.Unregister("border-color");
        factory.Register(color.Name, new DeclarationInfo(color.Name, new BorderColorConverter(color, image),
            color.Flags, color.InitialValue, color.Shorthands, color.Longhands));
        return factory;
    }
}

class CssRawValue : ICssValue
{
    public string CssText { get; set; }
    public ICssValue Compute(ICssComputeContext context) { return this; }
    public bool Equals(ICssValue other) { var o = other as CssRawValue; return o != null && o.CssText == CssText; }
}

class CssValueContext : ICssComputeContext
{
    public Dictionary<string, string> Vars = new Dictionary<string, string>();
    public IBrowsingContext Context { get { return null; } }
    public IValueConverter Converter { get { return null; } }
    public IRenderDevice Device { get { return DeviceInstance; } }
    public static DefaultRenderDevice DeviceInstance = new DefaultRenderDevice { ViewPortWidth = 1920, ViewPortHeight = 1080, DeviceWidth = 1920, DeviceHeight = 1080, Resolution = 96, FontSize = 16 };
    public ICssValue Resolve(string name)
    {
        string v;
        if (Vars.TryGetValue(name, out v)) return new CssRawValue { CssText = v };
        return new CssRawValue { CssText = "" };
    }
}

abstract class SelNode { }
class SimpleNode : SelNode { public string Kind; public string Name; public Type ClrType; }
class CompoundNode : SelNode { public List<SelNode> Parts = new List<SelNode>(); }
class ComplexNode : SelNode { public List<SelNode> Parts = new List<SelNode>(); public List<string> Combs = new List<string>(); }
class ListNode : SelNode { public List<SelNode> Parts = new List<SelNode>(); }
class BadNode : SelNode { }

class ShellPseudoSelector : ISelector
{
    string name;
    public ShellPseudoSelector(string name) { this.name = name; }
    public string Text { get { return ":" + name; } }
    public Priority Specificity { get { return Priority.OneClass; } }
    public bool Match(IElement element, IElement scope) { return false; }
    public void Accept(ISelectorVisitor visitor) { visitor.PseudoClass(name); }
}
class ShellPseudoFactory : IPseudoClassSelectorFactory
{
    public ISelector Create(string name) { return new ShellPseudoSelector(name); }
}

class SelVisitor : ISelectorVisitor
{
    public SelNode Result;
    public void Attribute(string name, string op, string value) { Result = new BadNode(); }
    public void Child(string name, int step, int offset, ISelector selector) { Result = new BadNode(); }
    public void Class(string name) { var n = new SimpleNode(); n.Kind = "class"; n.Name = name; Result = n; }
    public void Combinator(IEnumerable<ISelector> selectors, IEnumerable<string> symbols)
    {
        var c = new ComplexNode();
        foreach (var s in selectors) c.Parts.Add(CssTheme.Translate(s));
        foreach (var s in symbols) c.Combs.Add(s);
        Result = c;
    }
    public void Id(string value) { var n = new SimpleNode(); n.Kind = "id"; n.Name = value; Result = n; }
    public void List(IEnumerable<ISelector> selectors)
    {
        var l = new ListNode();
        foreach (var s in selectors) l.Parts.Add(CssTheme.Translate(s));
        Result = l;
    }
    public void Many(IEnumerable<ISelector> selectors)
    {
        var c = new CompoundNode();
        foreach (var s in selectors) c.Parts.Add(CssTheme.Translate(s));
        Result = c;
    }
    public void PseudoClass(string name) { var n = new SimpleNode(); n.Kind = "pseudo"; n.Name = name; Result = n; }
    public void PseudoElement(string name) { Result = new BadNode(); }
    public void Type(string name) { var n = new SimpleNode(); n.Kind = "type"; n.Name = name; Result = n; }
}

class CssSets
{
    public Dictionary<AvaloniaProperty, object> Universal = new Dictionary<AvaloniaProperty, object>();
    public Dictionary<AvaloniaProperty, object> Border = new Dictionary<AvaloniaProperty, object>();
    public Dictionary<AvaloniaProperty, object> Templated = new Dictionary<AvaloniaProperty, object>();
    public Dictionary<AvaloniaProperty, object> Caret = new Dictionary<AvaloniaProperty, object>();
    public Dictionary<AvaloniaProperty, object> InputText = new Dictionary<AvaloniaProperty, object>();
}

class CssStyleEntry
{
    public Style Style;
    public string Scope;
    public int Ids;
    public int Classes;
    public int Tags;
    public int Order;
    public int Seq;
}

public class CssThemeException : Exception
{
    public CssThemeException(string message) : base(message) { }
}

public class CssTheme
{
    internal List<CssStyleEntry> Rules;
    public List<IStyle> Styles = new List<IStyle>();
    public List<string> Warnings = new List<string>();
    static CssParser Parser;
    static IBrowsingContext Context;
    static List<string> Errors = new List<string>();
    static List<string> Fatal = new List<string>();
    public static int RuleCount;

    public static CssTheme Read(string css)
    {
        Errors.Clear();
        Fatal.Clear();
        RuleCount = 0;
        var options = new CssParserOptions();
        options.IsToleratingInvalidSelectors = true;
        options.IsIncludingUnknownDeclarations = true;
        var config = Configuration.Default.WithCss(options)
            .WithOnly(BorderColorConverter.CreateFactory())
            .WithOnly((IPseudoClassSelectorFactory)new ShellPseudoFactory());
        Context = BrowsingContext.New(config);
        Parser = new CssParser(options, Context);
        var parser = Parser;
        parser.Error += delegate(object sender, AngleSharp.Dom.Events.Event ev)
        {
            var error = ev as CssErrorEvent;
            Fatal.Add(error != null ? error.Message : ev.ToString());
        };
        var sheet = parser.ParseStyleSheet(css);

        var ctx = new CssValueContext();
        // The user theme starts as a copy of the bundled one. Keep the last copy of each rule in cascade order.
        var rules = sheet.Rules.OfType<ICssStyleRule>().Reverse().DistinctBy(r => r.CssText).Reverse().ToList();
        foreach (var r in rules)
        {
            SelNode sn;
            try { sn = Translate(r.Selector); } catch (Exception ex) { Errors.Add("selector " + r.SelectorText + ": " + ex.GetType().Name + " " + ex.Message); continue; }
            if (!IsRoot(sn)) continue;
            foreach (var p in r.Style)
                if (p.Name.StartsWith("--")) ctx.Vars[p.Name] = p.RawValue == null ? p.Value : p.RawValue.CssText;
        }
        for (var pass = 0; pass < 20; pass++)
        {
            var changed = false;
            foreach (var key in new List<string>(ctx.Vars.Keys))
            {
                var expanded = ExpandVarValue(ctx.Vars[key], ctx.Vars);
                if (expanded != ctx.Vars[key]) { ctx.Vars[key] = expanded; changed = true; }
            }
            if (!changed) break;
        }
        var entries = new List<CssStyleEntry>();
        var order = 0;
        foreach (var r in rules)
        {
            order++;
            SelNode rootCheck;
            try { rootCheck = Translate(r.Selector); } catch (Exception ex) { Errors.Add("selector " + r.SelectorText + ": " + ex.Message); continue; }
            if (IsRoot(rootCheck)) continue;
            var branches = new List<SelNode>();
            SplitBranches(rootCheck, branches);
            if (branches.Count == 0) { Errors.Add("selector unsupported: " + r.SelectorText); continue; }
            var sets = new CssSets();
            var transitions = new Transitions();
            var computed = new Dictionary<string, ICssProperty>();
            var raw = new Dictionary<string, string>();
            foreach (var p in r.Style)
            {
                if (p.Name.StartsWith("--")) continue;
                if (p.Value == "initial") continue;
                raw[p.Name] = p.Value;
                ICssProperty c;
                try { c = p.Compute(ctx); } catch (Exception ex) { Fatal.Add(p.Name + ": " + ex.Message); continue; }
                if (c == null || c.RawValue == null) continue;
                var rvName = c.RawValue.GetType().Name;
                if (rvName == "CssInitialValue" || rvName == "CssChildValue") continue;
                computed[p.Name] = c;
            }
            Convert(r, ctx, parsed: parser, computed: computed, rawValues: raw, sets: sets, transitions: transitions);
            var hasUniversal = sets.Universal.Count > 0 || transitions.Count > 0;
            if (!hasUniversal && sets.Border.Count == 0 && sets.Templated.Count == 0 && sets.Caret.Count == 0 && sets.InputText.Count == 0) continue;
            foreach (var branch in branches)
            {
                int ids = 0, classes = 0, tags = 0;
                Specificity(branch, ref ids, ref classes, ref tags);
                var first = entries.Count;
                if (hasUniversal) AddStyle(entries, ids, classes, tags, order, BuildSelectorNode(branch), sets.Universal, transitions);
                if (sets.Border.Count > 0) AddStyle(entries, ids, classes, tags, order, BuildSelectorNode(Restrict(branch, typeof(Border))), sets.Border, null);
                if (sets.Templated.Count > 0) AddStyle(entries, ids, classes, tags, order, BuildSelectorNode(Restrict(branch, typeof(TemplatedControl))), sets.Templated, null);
                if (sets.Caret.Count > 0) AddStyle(entries, ids, classes, tags, order, BuildSelectorNode(Restrict(branch, typeof(TextBox))), sets.Caret, null);
                if (sets.InputText.Count > 0) AddStyle(entries, ids, classes, tags, order, BuildSelectorNode(DescendantTextBox(branch)), sets.InputText, null);
                var scope = WindowTheme.Scope(branch);
                for (var i = first; i < entries.Count; i++) entries[i].Scope = scope;
            }
        }
        entries.Sort(delegate(CssStyleEntry a, CssStyleEntry b)
        {
            if (a.Ids != b.Ids) return a.Ids - b.Ids;
            if (a.Classes != b.Classes) return a.Classes - b.Classes;
            if (a.Tags != b.Tags) return a.Tags - b.Tags;
            if (a.Order != b.Order) return a.Order - b.Order;
            return a.Seq - b.Seq;
        });
        var styles = new List<IStyle>();
        foreach (var entry in entries) styles.Add(entry.Style);
        if (Fatal.Count > 0) throw new CssThemeException(string.Join("; ", Fatal));
        var result = new CssTheme();
        result.Rules = entries;
        result.Styles = styles;
        result.Warnings = new List<string>(Errors);
        return result;
    }

    static bool IsRoot(SelNode n)
    {
        var s = n as SimpleNode;
        return s != null && s.Kind == "pseudo" && s.Name == "root";
    }

    static string ExpandVarValue(string value, Dictionary<string, string> vars)
    {
        if (string.IsNullOrEmpty(value) || value.IndexOf("var(", StringComparison.Ordinal) < 0) return value;
        var d = Parser.ParseDeclaration("--p: " + value);
        var prop = d.GetProperty("--p");
        if (prop == null) return value;
        if (prop.RawValue is not CssReferenceValue rv) return prop.Value;
        var text = rv.Value;
        for (var i = rv.References.Length - 1; i >= 0; i--)
        {
            var reference = rv.References[i];
            var range = rv.Ranges[i];
            if (!vars.TryGetValue(reference.VariableName, out var replacement))
                replacement = reference.DefaultValue == null ? "" : ExpandVarValue(reference.DefaultValue.CssText, vars);
            // Start just past var(
            var start = range.Start.Position - "var(".Length;
            var end = range.End.Position;
            if (start >= 0 && end <= text.Length && start <= end &&
                text.AsSpan(start).StartsWith("var(", StringComparison.OrdinalIgnoreCase))
                text = text[..start] + replacement + text[end..];
        }
        return text;
    }

    internal static SelNode Translate(ISelector s)
    {
        var v = new SelVisitor();
        s.Accept(v);
        return v.Result;
    }

    static List<Selector> BuildSelector(ISelector s)
    {
        var n = Translate(s);
        var list = new List<Selector>();
        AddBranches(n, list);
        return list;
    }

    static void AddBranches(SelNode n, List<Selector> list)
    {
        var l = n as ListNode;
        if (l != null) { foreach (var part in l.Parts) AddBranches(part, list); return; }
        var sel = BuildSelectorNode(n);
        if (sel != null) list.Add(sel);
    }

    static Selector BuildSelectorNode(SelNode n)
    {
        if (n is BadNode) return null;
        var cx = n as ComplexNode;
        if (cx != null)
        {
            if (cx.Parts.Count == 0 || cx.Combs.Count != cx.Parts.Count - 1) return null;
            Selector cur = null;
            for (var i = 0; i < cx.Parts.Count; i++)
            {
                if (i > 0)
                {
                    var comb = cx.Combs[i - 1];
                    if (comb == ">") cur = Selectors.Child(cur);
                    else if (comb == " " || comb == "") cur = Selectors.Descendant(cur);
                    else return null;
                }
                cur = ApplyCompound(cur, cx.Parts[i]);
                if (cur == null) return null;
            }
            return cur;
        }
        return ApplyCompound(null, n);
    }

    static void SplitBranches(SelNode n, List<SelNode> list)
    {
        var l = n as ListNode;
        if (l != null) { foreach (var part in l.Parts) SplitBranches(part, list); return; }
        list.Add(n);
    }

    static void AddStyle(List<CssStyleEntry> entries, int ids, int classes, int tags, int order, Selector selector, Dictionary<AvaloniaProperty, object> setters, Transitions transitions)
    {
        if (selector == null) return;
        if (setters.Count == 0 && (transitions == null || transitions.Count == 0)) return;
        var st = new Style();
        st.Selector = selector;
        foreach (var pair in setters) st.Setters.Add(new Setter(pair.Key, pair.Value));
        if (transitions != null && transitions.Count > 0) st.Setters.Add(new Setter(Animatable.TransitionsProperty, transitions));
        var entry = new CssStyleEntry();
        entry.Style = st;
        entry.Ids = ids;
        entry.Classes = classes;
        entry.Tags = tags;
        entry.Order = order;
        entry.Seq = entries.Count;
        entries.Add(entry);
        RuleCount++;
    }

    static void Specificity(SelNode n, ref int ids, ref int classes, ref int tags)
    {
        if (n == null) return;
        var l = n as ListNode;
        if (l != null) { foreach (var part in l.Parts) Specificity(part, ref ids, ref classes, ref tags); return; }
        var cx = n as ComplexNode;
        if (cx != null) { foreach (var part in cx.Parts) Specificity(part, ref ids, ref classes, ref tags); return; }
        var c = n as CompoundNode;
        if (c != null) { foreach (var part in c.Parts) Specificity(part, ref ids, ref classes, ref tags); return; }
        var s = n as SimpleNode;
        if (s == null) return;
        if (s.Kind == "id") ids++;
        else if (s.Kind == "class" || s.Kind == "pseudo") classes++;
        else if (s.Kind == "type" || s.Kind == "avtype") tags++;
    }

    static SelNode Restrict(SelNode n, Type type)
    {
        if (n is BadNode) return n;
        var l = n as ListNode;
        if (l != null) { var r = new ListNode(); foreach (var part in l.Parts) r.Parts.Add(Restrict(part, type)); return r; }
        var cx = n as ComplexNode;
        if (cx != null)
        {
            var r = new ComplexNode();
            r.Parts.AddRange(cx.Parts);
            r.Combs.AddRange(cx.Combs);
            if (r.Parts.Count > 0) r.Parts[r.Parts.Count - 1] = WithType(r.Parts[r.Parts.Count - 1], type);
            return r;
        }
        return WithType(n, type);
    }

    static SelNode WithType(SelNode n, Type type)
    {
        var t = new SimpleNode();
        t.Kind = "avtype";
        t.ClrType = type;
        var c = n as CompoundNode;
        if (c != null) { var r = new CompoundNode(); r.Parts.AddRange(c.Parts); r.Parts.Add(t); return r; }
        var w = new CompoundNode(); w.Parts.Add(n); w.Parts.Add(t); return w;
    }

    static SelNode DescendantTextBox(SelNode branch)
    {
        var c = new ComplexNode();
        var src = branch as ComplexNode;
        if (src != null) { c.Parts.AddRange(src.Parts); c.Combs.AddRange(src.Combs); }
        else c.Parts.Add(branch);
        if (c.Parts.Count > 0) c.Combs.Add(" ");
        var target = new CompoundNode();
        var t = new SimpleNode();
        t.Kind = "avtype";
        t.ClrType = typeof(TextBox);
        target.Parts.Add(t);
        c.Parts.Add(target);
        return c;
    }

    static Selector ApplyCompound(Selector cur, SelNode n)
    {
        var c = n as CompoundNode;
        if (c != null)
        {
            for (var pass = 0; pass < 2; pass++)
            {
                foreach (var part in c.Parts)
                {
                    var simple = part as SimpleNode;
                    var isType = simple != null && (simple.Kind == "type" || simple.Kind == "avtype");
                    if ((pass == 0) != isType) continue;
                    cur = ApplyCompound(cur, part);
                    if (cur == null) return null;
                }
            }
            return cur;
        }
        var s = n as SimpleNode;
        if (s == null) return null;
        if (s.Kind == "class")
        {
            // Avalonia checks Name before it starts watching classes on the control and its parents
            if (s.Name is "task" or "task-icon" or "task-title" or "task-indicator" or "task-stack" or "task-mute" or "task-badge")
                cur = Selectors.Name(cur, s.Name);
            return Selectors.Class(cur, s.Name);
        }
        if (s.Kind == "pseudo")
        {
            var name = s.Name;
            if (name == "hover") name = "pointerover";
            else if (name == "active") name = "pressed";
            else if (name == "focus") name = "focus";
            else return Selectors.Class(cur, "css-" + name);
            return Selectors.Class(cur, ":" + name);
        }
        if (s.Kind == "avtype") return Selectors.Is(cur, s.ClrType);
        if (s.Kind == "type")
        {
            var t = TypeOf(s.Name);
            if (t == null) return null;
            return Selectors.Is(cur, t);
        }
        return null;
    }

    static Type TypeOf(string name)
    {
        switch (name.ToLowerInvariant())
        {
            case "border": return typeof(Border);
            case "textblock": return typeof(TextBlock);
            case "panel": return typeof(Panel);
            case "grid": return typeof(Grid);
            case "stackpanel": return typeof(StackPanel);
            case "dockpanel": return typeof(DockPanel);
            case "wrappanel": return typeof(WrapPanel);
            case "canvas": return typeof(Canvas);
            case "button": return typeof(Button);
            case "textbox": return typeof(TextBox);
            case "image": return typeof(Image);
            case "scrollviewer": return typeof(ScrollViewer);
            default: return typeof(Control);
        }
    }

    static double Px(ICssProperty p, double fallback)
    {
        if (p == null) return fallback;
        var multi = p.RawValue as ICssMultipleValue;
        if (multi != null && multi.Count > 0)
        {
            var m0 = multi[0] as ICssMetricValue;
            if (m0 != null) return MetricPx(m0, p.Value, fallback);
            return LengthFromText(multi[0].CssText, fallback);
        }
        var m = p.RawValue as ICssMetricValue;
        if (m != null) return MetricPx(m, p.Value, fallback);
        return LengthFromText(p.Value, fallback);
    }
    static double MetricPx(ICssMetricValue m, string text, double fallback)
    {
        var unit = (m.UnitString ?? "").Trim().ToLowerInvariant();
        if (unit.Length == 0 || unit == "px") return m.Value;
        return LengthFromText(text, fallback);
    }
    public static double LengthFromText(string text, double fallback)
    {
        text = text.Trim().ToLowerInvariant();
        if (text.EndsWith("px")) text = text.Substring(0, text.Length - 2);
        double v;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
        return fallback;
    }

    static bool TryColor(ICssValue value, out Color color)
    {
        color = Colors.Transparent;
        object o = value;
        if (o is CssColorValue) { var c = (CssColorValue)o; color = Color.FromArgb(c.A, c.R, c.G, c.B); return true; }
        if (o == null) return false;
        var t = o.GetType();
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(CssColorValue)) return false;
        return false;
    }

    static IBrush BrushFromColor(Color color)
    {
        return new ImmutableSolidColorBrush(color);
    }

    static IBrush ParseColorText(string text, out Color color)
    {
        color = Colors.Transparent;
        text = (text ?? "").Trim();
        if (text.Length == 0 || text == "none" || text == "transparent" || text == "initial") return null;
        var d = Parser.ParseDeclaration("color: " + text);
        var p = d.GetProperty("color");
        if (p != null && p.RawValue is CssColorValue) { var c = (CssColorValue)p.RawValue; color = Color.FromArgb(c.A, c.R, c.G, c.B); return BrushFromColor(color); }
        Color parsed;
        if (Color.TryParse(text, out parsed)) { color = parsed; return BrushFromColor(parsed); }
        return null;
    }

    static IBrush GradientOrColor(ICssProperty p, out Color color)
    {
        color = Colors.Transparent;
        IBrush solid = null;
        var cv = p.RawValue as CssColorValue?;
        if (cv != null && cv.HasValue)
        {
            var c = cv.Value;
            color = Color.FromArgb(c.A, c.R, c.G, c.B);
            return BrushFromColor(color);
        }
        try
        {
            var g = FindGradient(p.RawValue);
            if (g != null) return Gradient(g);
        }
        catch { }
        solid = ParseColorText(p.Value, out color);
        if (solid != null) return solid;
        return null;
    }

    static CssLinearGradientValue FindGradient(ICssValue v)
    {
        if (v == null) return null;
        var g = v as CssLinearGradientValue;
        if (g != null) return g;
        var list = v as ICssMultipleValue;
        if (list != null)
        {
            for (var i = 0; i < list.Count; i++) { var inner = FindGradient(list[i]); if (inner != null) return inner; }
        }
        var special = v as ICssSpecialValue;
        if (special != null && special.Value != null) return FindGradient(special.Value);
        return null;
    }
    static IBrush Gradient(CssLinearGradientValue g)
    {
        var brush = new LinearGradientBrush();
        double deg = 180;
        if (g.Angle != null)
        {
            var av = g.Angle as CssAngleValue?;
            if (av != null && av.HasValue) deg = av.Value.ToDegree();
            else if (g.Angle.CssText != null && g.Angle.CssText.ToLowerInvariant() == "to bottom") deg = 180;
            else if (g.Angle.CssText != null && g.Angle.CssText.ToLowerInvariant() == "to top") deg = 0;
            else if (g.Angle.CssText != null && g.Angle.CssText.ToLowerInvariant() == "to right") deg = 90;
            else if (g.Angle.CssText != null && g.Angle.CssText.ToLowerInvariant() == "to left") deg = 270;
        }
        var rad = deg * Math.PI / 180;
        double dx = Math.Sin(rad), dy = -Math.Cos(rad);
        brush.StartPoint = new RelativePoint(0.5 - dx / 2, 0.5 - dy / 2, RelativeUnit.Relative);
        brush.EndPoint = new RelativePoint(0.5 + dx / 2, 0.5 + dy / 2, RelativeUnit.Relative);
        var stops = g.Stops.OfType<CssGradientStopValue>().ToArray();
        var previous = 0;
        double offset = 0;
        for (var i = 0; i < stops.Length; i++)
        {
            var stop = stops[i];
            var c = stop.Color;
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(c.A, c.R, c.G, c.B), 0));
            if (stop.Location == null && i != 0 && i < stops.Length - 1) continue;

            double next = i == 0 ? 0 : 1;
            var position = stop.Location?.CssText;
            if (position != null && position.EndsWith('%'))
                next = LengthFromText(position[..^1], next * 100) / 100;
            next = Math.Clamp(next, offset, 1);
            for (var j = previous + 1; j < i; j++)
                brush.GradientStops[j].Offset = offset + (next - offset) * (j - previous) / (i - previous);
            brush.GradientStops[i].Offset = next;
            previous = i;
            offset = next;
        }
        return brush;
    }

    static void Convert(ICssStyleRule rule, CssValueContext ctx, CssParser parsed, Dictionary<string, ICssProperty> computed, Dictionary<string, string> rawValues, CssSets sets, Transitions transitions)
    {
        ICssProperty p;
        double topWidth = 0, rightWidth = 0, bottomWidth = 0, leftWidth = 0;
        var anyWidth = false;
        var noneTop = StyleIsNone(computed, "border-top-style");
        var noneRight = StyleIsNone(computed, "border-right-style");
        var noneBottom = StyleIsNone(computed, "border-bottom-style");
        var noneLeft = StyleIsNone(computed, "border-left-style");
        if (computed.TryGetValue("border-top-width", out p)) topWidth = Math.Max(0, Px(p, 0));
        if (computed.TryGetValue("border-right-width", out p)) rightWidth = Math.Max(0, Px(p, 0));
        if (computed.TryGetValue("border-bottom-width", out p)) bottomWidth = Math.Max(0, Px(p, 0));
        if (computed.TryGetValue("border-left-width", out p)) leftWidth = Math.Max(0, Px(p, 0));
        if (noneTop) topWidth = 0;
        if (noneRight) rightWidth = 0;
        if (noneBottom) bottomWidth = 0;
        if (noneLeft) leftWidth = 0;
        if (noneTop || computed.ContainsKey("border-top-width")) { sets.Border[CssProperties.BorderTopWidthProperty] = topWidth; anyWidth = true; }
        if (noneRight || computed.ContainsKey("border-right-width")) { sets.Border[CssProperties.BorderRightWidthProperty] = rightWidth; anyWidth = true; }
        if (noneBottom || computed.ContainsKey("border-bottom-width")) { sets.Border[CssProperties.BorderBottomWidthProperty] = bottomWidth; anyWidth = true; }
        if (noneLeft || computed.ContainsKey("border-left-width")) { sets.Border[CssProperties.BorderLeftWidthProperty] = leftWidth; anyWidth = true; }
        if (anyWidth) sets.Templated[TemplatedControl.BorderThicknessProperty] = new Thickness(leftWidth, topWidth, rightWidth, bottomWidth);
        double tl = 0, tr = 0, br = 0, bl = 0;
        var anyRadius = false;
        if (computed.TryGetValue("border-top-left-radius", out p)) { tl = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.RadiusTopLeftProperty] = tl; anyRadius = true; }
        if (computed.TryGetValue("border-top-right-radius", out p)) { tr = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.RadiusTopRightProperty] = tr; anyRadius = true; }
        if (computed.TryGetValue("border-bottom-right-radius", out p)) { br = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.RadiusBottomRightProperty] = br; anyRadius = true; }
        if (computed.TryGetValue("border-bottom-left-radius", out p)) { bl = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.RadiusBottomLeftProperty] = bl; anyRadius = true; }
        if (anyRadius) sets.Templated[TemplatedControl.CornerRadiusProperty] = new CornerRadius(tl, tr, br, bl);
        double pt = 0, pr = 0, pb = 0, pl = 0;
        var anyPadding = false;
        if (computed.TryGetValue("padding-top", out p)) { pt = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.PadTopProperty] = pt; anyPadding = true; }
        if (computed.TryGetValue("padding-right", out p)) { pr = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.PadRightProperty] = pr; anyPadding = true; }
        if (computed.TryGetValue("padding-bottom", out p)) { pb = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.PadBottomProperty] = pb; anyPadding = true; }
        if (computed.TryGetValue("padding-left", out p)) { pl = Math.Max(0, Px(p, 0)); sets.Border[CssProperties.PadLeftProperty] = pl; anyPadding = true; }
        if (anyPadding) sets.Templated[TemplatedControl.PaddingProperty] = new Thickness(pl, pt, pr, pb);
        if (computed.TryGetValue("margin-top", out p)) sets.Universal[CssProperties.MarTopProperty] = Px(p, 0);
        if (computed.TryGetValue("margin-right", out p)) sets.Universal[CssProperties.MarRightProperty] = Px(p, 0);
        if (computed.TryGetValue("margin-bottom", out p)) sets.Universal[CssProperties.MarBottomProperty] = Px(p, 0);
        if (computed.TryGetValue("margin-left", out p)) sets.Universal[CssProperties.MarLeftProperty] = Px(p, 0);

        IBrush background = null;
        if (computed.TryGetValue("background-image", out p)) background = GradientOrColor(p, out var _);
        if (background == null && computed.TryGetValue("background-color", out p)) background = GradientOrColor(p, out var _);
        if (background == null)
        {
            var raw = rule.Style.GetPropertyValue("background");
            if (!string.IsNullOrEmpty(raw) && raw.IndexOf("gradient", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var resolved = ExpandVarValue(raw, ctx.Vars);
                var bd = parsed.ParseDeclaration("background-image: " + resolved);
                var bp = bd.GetProperty("background-image");
                if (bp != null && bp.RawValue != null) { var bc = bp.Compute(ctx); background = bc == null ? null : GradientOrColor(bc, out var _); }
            }
        }
        if (background != null)
        {
            sets.Border[Border.BackgroundProperty] = background;
            sets.Templated[TemplatedControl.BackgroundProperty] = background;
        }
        else if (computed.TryGetValue("background-image", out p) && p.Value == "none") { sets.Border[Border.BackgroundProperty] = Brushes.Transparent; sets.Templated[TemplatedControl.BackgroundProperty] = Brushes.Transparent; }
        else if (computed.TryGetValue("background-color", out p) && p.Value == "transparent") { sets.Border[Border.BackgroundProperty] = Brushes.Transparent; sets.Templated[TemplatedControl.BackgroundProperty] = Brushes.Transparent; }

        var borderColor = ExpandVarValue(rule.Style.GetPropertyValue("border-color"), ctx.Vars);
        IBrush borderBrush = null;
        if (!string.IsNullOrEmpty(borderColor) && borderColor.StartsWith("linear-gradient(", StringComparison.OrdinalIgnoreCase))
        {
            // Resolve percentages against the viewport
            var image = parsed.ParseDeclaration("border-image-source: " + borderColor);
            if (image.GetProperty("border-image-source")?.RawValue is CssLinearGradientValue gradient)
                borderBrush = Gradient(gradient);
        }
        if (borderBrush == null)
        {
            foreach (var side in new[] { "border-top-color", "border-right-color", "border-bottom-color", "border-left-color" })
                if (computed.TryGetValue(side, out p))
                    borderBrush = GradientOrColor(p, out _) ?? borderBrush;
            if (borderBrush == null && !string.IsNullOrEmpty(borderColor))
                borderBrush = ParseColorText(borderColor, out _);
        }
        if (borderBrush != null)
        {
            sets.Border[Border.BorderBrushProperty] = borderBrush;
            sets.Templated[TemplatedControl.BorderBrushProperty] = borderBrush;
        }

        if (computed.TryGetValue("width", out p)) { string rv; rawValues.TryGetValue("width", out rv); SetSize(sets.Universal, p, rv, Layoutable.WidthProperty, CssProperties.WidthPercentProperty); }
        if (computed.TryGetValue("height", out p)) { string rv; rawValues.TryGetValue("height", out rv); SetSize(sets.Universal, p, rv, Layoutable.HeightProperty, CssProperties.HeightPercentProperty); }
        if (computed.TryGetValue("min-width", out p)) sets.Universal[Layoutable.MinWidthProperty] = Math.Max(0, Px(p, 0));
        if (computed.TryGetValue("min-height", out p)) sets.Universal[Layoutable.MinHeightProperty] = Math.Max(0, Px(p, 0));
        if (computed.TryGetValue("max-width", out p)) sets.Universal[Layoutable.MaxWidthProperty] = Math.Max(0, Px(p, 0));
        if (computed.TryGetValue("max-height", out p)) sets.Universal[Layoutable.MaxHeightProperty] = Math.Max(0, Px(p, 0));
        if (computed.TryGetValue("opacity", out p)) { var o = ParseNumber(p.Value, double.NaN); if (!double.IsNaN(o)) sets.Universal[Visual.OpacityProperty] = Math.Max(0, Math.Min(1, o)); }

        if (computed.TryGetValue("transform", out p))
        {
            var t = p.Value;
            try { sets.Universal[Visual.RenderTransformProperty] = TransformOperations.Parse(t); } catch (Exception ex) { Fatal.Add("transform " + t + ": " + ex.Message); }
        }
        if (rawValues.TryGetValue("transform-origin", out var origin))
        {
            sets.Universal[Visual.RenderTransformOriginProperty] = ParseOrigin(origin);
        }

        IBrush textBrush = null;
        if (computed.TryGetValue("color", out p))
        {
            var b = GradientOrColor(p, out var _);
            if (b != null)
            {
                textBrush = b;
                sets.Universal[TextElement.ForegroundProperty] = b;
                sets.Templated[TemplatedControl.ForegroundProperty] = b;
                sets.Caret[TextBox.CaretBrushProperty] = b;
                sets.InputText[TemplatedControl.ForegroundProperty] = b;
                sets.InputText[TextBox.CaretBrushProperty] = b;
            }
        }
        if (computed.TryGetValue("font-size", out p))
        {
            var fs = Px(p, 14);
            sets.Universal[TextElement.FontSizeProperty] = fs;
            sets.Templated[TemplatedControl.FontSizeProperty] = fs;
            sets.InputText[TemplatedControl.FontSizeProperty] = fs;
        }
        if (computed.TryGetValue("font-weight", out p))
        {
            var fw = ParseWeight(p.Value);
            sets.Universal[TextElement.FontWeightProperty] = fw;
            sets.Templated[TemplatedControl.FontWeightProperty] = fw;
            sets.InputText[TemplatedControl.FontWeightProperty] = fw;
        }
        if (computed.TryGetValue("font-family", out p))
        {
            var fam = p.Value.Replace("\"", "").Replace("'", "").Trim();
            if (fam.Length > 0)
            {
                var family = new FontFamily(fam);
                sets.Universal[TextElement.FontFamilyProperty] = family;
                sets.Templated[TemplatedControl.FontFamilyProperty] = family;
                sets.InputText[TemplatedControl.FontFamilyProperty] = family;
            }
        }
        if (computed.TryGetValue("text-align", out p))
        {
            var align = ParseAlign(p.Value);
            sets.Universal[TextBlock.TextAlignmentProperty] = align;
        }

        if (computed.TryGetValue("backdrop-filter", out p))
            sets.Universal[Backdrop.FilterProperty] = ParseBackdrop(p);

        if (computed.ContainsKey("transition-property") || computed.ContainsKey("transition-duration"))
        {
            var props = ListOf(computed, "transition-property");
            var durations = ListOf(computed, "transition-duration");
            var timings = ListOf(computed, "transition-timing-function");
            var delays = ListOf(computed, "transition-delay");
            var n = Math.Max(props.Count, Math.Max(durations.Count, Math.Max(timings.Count, delays.Count)));
            for (var i = 0; i < n; i++)
            {
                var name = props.Count == 0 ? "all" : props[Math.Min(i, props.Count - 1)];
                var dur = durations.Count == 0 ? "0s" : durations[Math.Min(i, durations.Count - 1)];
                var tim = timings.Count == 0 ? "ease" : timings[Math.Min(i, timings.Count - 1)];
                var del = delays.Count == 0 ? "0s" : delays[Math.Min(i, delays.Count - 1)];
                var ms = TimeMs(dur);
                var delay = TimeMs(del);
                AddTransition(transitions, name, ms, delay, tim);
            }
        }
    }

    static bool StyleIsNone(Dictionary<string, ICssProperty> computed, string name)
    {
        ICssProperty style;
        return computed.TryGetValue(name, out style) && style.Value != null && style.Value.Trim().ToLowerInvariant() == "none";
    }

    static void SetSize(Dictionary<AvaloniaProperty, object> setters, ICssProperty p, string rawValue, AvaloniaProperty sizeProperty, AvaloniaProperty percentProperty)
    {
        var s = ((rawValue ?? p.Value) ?? "").Trim().ToLowerInvariant();
        if (s.EndsWith("%"))
        {
            double pct;
            if (double.TryParse(s.Substring(0, s.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out pct))
            {
                setters[percentProperty] = pct;
                setters[sizeProperty] = double.NaN;
            }
            return;
        }
        if (s == "full")
        {
            setters[percentProperty] = 100.0;
            setters[sizeProperty] = double.NaN;
            return;
        }
        var w = ParseSize(p);
        if (!double.IsNaN(w))
        {
            setters[sizeProperty] = w;
            setters[percentProperty] = double.NaN;
        }
    }

    static double ParseSize(ICssProperty p)
    {
        var s = p.Value.Trim().ToLowerInvariant();
        if (s == "auto" || s == "none" || s.Length == 0) return double.NaN;
        if (s.EndsWith("%"))
        {
            double n;
            if (double.TryParse(s.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return double.NaN;
        }
        return Px(p, double.NaN);
    }

    static double ParseNumber(string s, double fallback)
    {
        double v;
        return double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
    }

    static List<string> ListOf(Dictionary<string, ICssProperty> d, string key)
    {
        ICssProperty p;
        var list = new List<string>();
        if (!d.TryGetValue(key, out p)) return list;
        var v = (p.Value ?? "").Trim();
        if (v.Length == 0 || v == "initial") return list;
        foreach (var part in v.Split(',')) list.Add(part.Trim());
        return list;
    }

    static double TimeMs(string s)
    {
        s = (s ?? "").Trim().ToLowerInvariant();
        double n;
        if (s.EndsWith("ms")) { if (double.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return n; return 0; }
        if (s.EndsWith("s")) { if (double.TryParse(s.Substring(0, s.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return n * 1000; return 0; }
        return 0;
    }

    static Easing ParseEasing(string s)
    {
        s = (s ?? "").Trim().ToLowerInvariant();
        if (s.StartsWith("cubic-bezier("))
        {
            var a = s.Substring(13, s.LastIndexOf(')') - 13).Split(',');
            var n = new double[4];
            var ok = a.Length == 4;
            for (var i = 0; ok && i < 4; i++) ok = double.TryParse(a[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]);
            if (ok) return new SplineEasing(n[0], n[1], n[2], n[3]);
            return new SplineEasing(0.25, 0.1, 0.25, 1);
        }
        if (s == "ease-in-back") return new SplineEasing(0.36, 0, 0.66, -0.56);
        if (s == "ease-out-back") return new SplineEasing(0.34, 1.56, 0.64, 1);
        if (s == "ease-in-out-back") return new SplineEasing(0.68, -0.6, 0.32, 1.6);
        if (s == "ease-out-quart") return new SplineEasing(0.25, 1, 0.5, 1);
        if (s == "ease-in-out-quart") return new SplineEasing(0.76, 0, 0.24, 1);
        if (s == "ease-out-elastic") return new ElasticEaseOut();
        if (s == "ease-in-elastic") return new ElasticEaseIn();
        if (s == "ease-out-bounce") return new BounceEaseOut();
        if (s == "ease-in-bounce") return new BounceEaseIn();
        if (s == "linear") return new SplineEasing(0, 0, 1, 1);
        if (s == "ease") return new SplineEasing(0.25, 0.1, 0.25, 1);
        if (s == "ease-in") return new SplineEasing(0.42, 0, 1, 1);
        if (s == "ease-out") return new SplineEasing(0, 0, 0.58, 1);
        if (s == "ease-in-out") return new SplineEasing(0.42, 0, 0.58, 1);
        try { return Easing.Parse(s); } catch { return new SplineEasing(0.25, 0.1, 0.25, 1); }
    }

    static BackdropFilter? ParseBackdrop(ICssProperty property)
    {
        if (property.RawValue is not CssFilterValue value) return null;
        double blur = 0;
        double saturation = 1;
        foreach (var function in value.Functions)
        {
            if (function.Arguments == null || function.Arguments.Length == 0) continue;
            var arg = function.Arguments[0].CssText;
            if (function.Name == "blur") blur = Math.Max(0, LengthFromText(arg, 0));
            else if (function.Name == "saturate" || function.Name == "grayscale")
            {
                var amount = arg.EndsWith("%") ? LengthFromText(arg[..^1], 100) / 100 : LengthFromText(arg, 1);
                saturation *= function.Name == "grayscale" ? 1 - Math.Clamp(amount, 0, 1) : Math.Max(0, amount);
            }
        }
        if (blur == 0 && saturation == 1) return null;
        return new BackdropFilter(blur, Math.Clamp(saturation, 0, 2));
    }

    static void AddTransition(Transitions transitions, string cssName, double ms, double delay, string timing)
    {
        var ease = ParseEasing(timing);
        var names = cssName == "all" ? new string[] { "background-color", "border-color", "opacity", "transform", "width", "height", "padding", "margin", "border-width", "border-radius", "color", "font-size" } : new string[] { cssName };
        // AddOwner shares these properties across controls. Duplicate targets can restart an old animation.
        foreach (var name in names)
        {
            if (name == "opacity") Add(new DoubleTransition(), Visual.OpacityProperty);
            else if (name == "background" || name == "background-color") Add(new BrushTransition(), Border.BackgroundProperty);
            else if (name == "border-color") Add(new BrushTransition(), Border.BorderBrushProperty);
            else if (name == "color") Add(new BrushTransition(), TextElement.ForegroundProperty);
            else if (name == "border-width") Add(new ThicknessTransition(), Border.BorderThicknessProperty);
            else if (name == "border-radius") Add(new CornerRadiusTransition(), Border.CornerRadiusProperty);
            else if (name == "margin") Add(new ThicknessTransition(), Layoutable.MarginProperty);
            else if (name == "padding") Add(new ThicknessTransition(), Decorator.PaddingProperty);
            else if (name == "width") Add(new DoubleTransition(), Layoutable.WidthProperty);
            else if (name == "height") Add(new DoubleTransition(), Layoutable.HeightProperty);
            else if (name == "transform") Add(new TransformOperationsTransition(), Visual.RenderTransformProperty);
            else if (name == "font-size") Add(new DoubleTransition(), TextElement.FontSizeProperty);
        }

        void Add(TransitionBase transition, AvaloniaProperty property)
        {
            //Last match wins, even after "all"
            for (var i = 0; i < transitions.Count; i++)
            {
                if (transitions[i] is not TransitionBase previous || previous.Property != property) continue;
                transitions.RemoveAt(i);
                break;
            }
            if (ms <= 0 && delay <= 0) return;
            transition.Property = property;
            transition.Duration = TimeSpan.FromMilliseconds(ms);
            transition.Delay = TimeSpan.FromMilliseconds(delay);
            transition.Easing = ease;
            transitions.Add(transition);
        }
    }

    static Avalonia.Media.FontWeight ParseWeight(string v)
    {
        v = (v ?? "").Trim().ToLowerInvariant();
        if (v == "bold") return Avalonia.Media.FontWeight.Bold;
        if (v == "normal") return Avalonia.Media.FontWeight.Normal;
        int n;
        if (!int.TryParse(v, out n)) return Avalonia.Media.FontWeight.Normal;
        if (n <= 300) return Avalonia.Media.FontWeight.Light;
        if (n <= 400) return Avalonia.Media.FontWeight.Normal;
        if (n <= 500) return Avalonia.Media.FontWeight.Medium;
        if (n <= 600) return Avalonia.Media.FontWeight.SemiBold;
        return Avalonia.Media.FontWeight.Bold;
    }

    static TextAlignment ParseAlign(string v)
    {
        v = (v ?? "").Trim().ToLowerInvariant();
        if (v == "center") return TextAlignment.Center;
        if (v == "right" || v == "end") return TextAlignment.Right;
        return TextAlignment.Left;
    }

    static RelativePoint ParseOrigin(string origin)
    {
        var a = origin.Trim().ToLowerInvariant().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        double x = 0.5, y = 0.5;
        var xSet = false;
        foreach (var s in a)
        {
            if (s == "left") x = 0;
            else if (s == "right") x = 1;
            else if (s == "top") y = 0;
            else if (s == "bottom") y = 1;
            else if (s == "center") { }
            else
            {
                var n = s.EndsWith("%") ? LengthFromText(s.Substring(0, s.Length - 1), 50) / 100 : LengthFromText(s, 0);
                if (!xSet) { x = n; xSet = true; } else y = n;
            }
        }
        return new RelativePoint(x, y, RelativeUnit.Relative);
    }
}