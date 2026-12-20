using System;
using System.Globalization;

namespace u5shell;

public class Calc
{
    string text;
    int at;
    // Track whether the input contains an operation
    bool worked;

    //A leading = forces evaluation even for a single number
    public static string Solve(string input)
    {
        var c = new Calc();
        c.text = input.Trim().ToLowerInvariant().Replace(',', '.').Replace(" ", "");
        var asked = c.text.StartsWith("=");
        if (asked) c.text = c.text.Substring(1);
        try
        {
            var result = c.Sum();
            if (c.at < c.text.Length || !(c.worked || asked)) return null;
            if (double.IsNaN(result) || double.IsInfinity(result)) return null;
            //Hide floating-point rounding in results such as 0.1 + 0.2
            return result.ToString("G15", CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    bool Take(char c)
    {
        if (at >= text.Length || text[at] != c) return false;
        at++;
        return true;
    }

    double Sum()
    {
        var v = Product();
        while (true)
        {
            if (Take('+')) v += Product();
            else if (Take('-')) v -= Product();
            else return v;
            worked = true;
        }
    }

    double Product()
    {
        var v = Signed();
        while (true)
        {
            if (Take('*')) v *= Signed();
            else if (Take('/')) v /= Signed();
            else if (Take('%')) v %= Signed();
            else return v;
            worked = true;
        }
    }

    // Exponentiation comes first, so -2^2 gives -4
    double Signed()
    {
        if (Take('-')) return -Signed();
        if (Take('+')) return Signed();
        var v = Value();
        if (!Take('^')) return v;
        worked = true;
        return Math.Pow(v, Signed());
    }

    double Value()
    {
        if (Take('('))
        {
            var inner = Sum();
            if (!Take(')')) throw new FormatException();
            return inner;
        }
        var start = at;
        if (at + 1 < text.Length && text[at] == '0' && text[at + 1] == 'x')
        {
            at += 2;
            while (at < text.Length && Uri.IsHexDigit(text[at])) at++;
            long hex;
            if (!long.TryParse(text.AsSpan(start + 2, at - start - 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hex)) throw new FormatException();
            worked = true;
            return hex;
        }
        while (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.')) at++;
        if (at > start) return double.Parse(text.Substring(start, at - start), CultureInfo.InvariantCulture);

        while (at < text.Length && char.IsLetter(text[at])) at++;
        var name = text.Substring(start, at - start);
        if (name == "pi") return Math.PI;
        if (name == "e") return Math.E;
        var f = Function(name);
        if (f == null || at >= text.Length || text[at] != '(') throw new FormatException();
        worked = true;
        return f(Value());
    }

    // Use radians
    static Func<double, double> Function(string name)
    {
        switch (name)
        {
            case "sqrt": return Math.Sqrt;
            case "abs": return Math.Abs;
            case "sin": return Math.Sin;
            case "cos": return Math.Cos;
            case "tan": return Math.Tan;
            case "ln": return Math.Log;
            case "log": return Math.Log10;
            case "round": return Math.Round;
            case "floor": return Math.Floor;
            case "ceil": return Math.Ceiling;
        }
        return null;
    }
}