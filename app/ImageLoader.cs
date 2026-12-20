using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace u5shell;

public static class ImageLoader
{
    static HttpClient http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient();
        c.Timeout = TimeSpan.FromSeconds(10);
        return c;
    }

    public static async Task<IImage> Load(string src)
    {
        if (src == null || src.Length == 0) return null;
        try
        {
            var lower = src.ToLowerInvariant();
            if (lower.StartsWith("http://") || lower.StartsWith("https://"))
            {
                var data = await Download(src);
                if (data == null) return null;
                var decoded = Decode(data);
                if (decoded == null && src.Contains("format=webp"))
                {
                    data = await Download(src.Replace("&format=webp", "").Replace("&quality=lossless", ""));
                    if (data != null) decoded = Decode(data);
                }
                return decoded;
            }

            var path = src;
            if (lower.StartsWith("file:")) path = new Uri(src).LocalPath;
            else if (lower.StartsWith("ms-")) return null;
            if (!File.Exists(path)) return null;
            return Decode(File.ReadAllBytes(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    static async Task<byte[]> Download(string url)
    {
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            if (!response.IsSuccessStatusCode) return null;
            var length = response.Content.Headers.ContentLength;
            if (length.HasValue && length.Value > 8000000) return null;
            var data = await response.Content.ReadAsByteArrayAsync();
            if (data.Length > 8000000) return null;
            return data;
        }
    }

    public static IImage Decode(byte[] data)
    {
        try
        {
            return new Bitmap(new MemoryStream(data));
        }
        catch (Exception)
        {
            return null;
        }
    }
}