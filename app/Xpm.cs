using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace u5shell;

internal static class Xpm
{
    public static Bitmap Load(string file)
    {
        var lines = File.ReadAllLines(file);
        var rows = lines[0].StartsWith("! XPM2")
            ? lines.Where(line => !line.StartsWith('!')).ToArray()
            : lines.Select(line => line.Trim()).Where(line => line.StartsWith('"'))
                .Select(line => line[1..line.LastIndexOf('"')]).ToArray();
        var header = rows[0].Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Take(4).Select(int.Parse).ToArray();
        int width = header[0], height = header[1], colors = header[2], chars = header[3];
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || colors < 1 || chars < 1 ||
            colors > rows.Length - height - 1) throw new InvalidDataException("Invalid XPM dimensions");

        Dictionary<string, int> palette = new();
        for (var i = 1; i <= colors; i++)
        {
            var line = rows[i];
            var value = Regex.Match(line[chars..], @"\bc\s+(.+?)(?=\s+(?:m|g4?|s)\s+|$)").Groups[1].Value.Trim();
            palette[line[..chars]] = value.Equals("None", StringComparison.OrdinalIgnoreCase)
                ? 0 : (int)Color.Parse(value.Replace(" ", "")).ToUInt32();
        }

        var pixels = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = rows[1 + colors + y];
            for (var x = 0; x < width; x++) pixels[y * width + x] = palette[row.Substring(x * chars, chars)];
        }
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var buffer = bitmap.Lock();
        for (var y = 0; y < height; y++) Marshal.Copy(pixels, y * width, buffer.Address + y * buffer.RowBytes, width);
        return bitmap;
    }
}