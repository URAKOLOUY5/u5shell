using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace u5shell;

public enum ClipKind : byte { Text, Image, Files }
public class ClipEntry
{
    // Random file ID, independent of clipboard contents
    public string Name;
    // Content hash for duplicate detection
    public string Hash;
    public ClipKind Kind;
    public DateTime Time;
    public bool Starred;
    public string App = "";
    //Search text or one path per line. Images leave this empty
    public string Text = "";
    // The index holds a preview. Load the rest from disk
    public bool Long;
    public int Width, Height;
}

public class ClipboardStore
{
    const int Format = 1;
    // Maximum text length in the index
    public const int IndexText = 4000;

    // Keep the format 1 entropy. Other apps under this account can also decrypt these files.
    static readonly byte[] Entropy = Encoding.ASCII.GetBytes("WinNC.Clipboard");

    [StructLayout(LayoutKind.Sequential)]
    struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptProtectData(ref DATA_BLOB dataIn, IntPtr description, ref DATA_BLOB entropy, IntPtr reserved, IntPtr prompt, int flags, out DATA_BLOB dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref DATA_BLOB dataIn, IntPtr description, ref DATA_BLOB entropy, IntPtr reserved, IntPtr prompt, int flags, out DATA_BLOB dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr h);

    public readonly string Folder = Path.Combine(ConfigFiles.DataFolder, "clipboard");

    public Action<string> Log;

    // Serialize index writes so the newest one wins
    Task writing = Task.CompletedTask;

    string Index
    {
        get { return Path.Combine(Folder, "index.dat"); }
    }

    string ItemFile(string name, string kind)
    {
        return Path.Combine(Folder, "items", name + "." + kind);
    }

    void Write(string text)
    {
        if (Log != null) Log("clipboard: " + text);
    }

    static DATA_BLOB Blob(byte[] data)
    {
        var blob = new DATA_BLOB();
        blob.cbData = data.Length;
        blob.pbData = Marshal.AllocHGlobal(Math.Max(1, data.Length));
        if (data.Length > 0) Marshal.Copy(data, 0, blob.pbData, data.Length);
        return blob;
    }

    static void FreeBlob(ref DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(blob.pbData);
        blob.pbData = IntPtr.Zero;
    }

    static byte[] ReadBlob(DATA_BLOB blob)
    {
        var data = new byte[blob.cbData];
        if (blob.cbData > 0) Marshal.Copy(blob.pbData, data, 0, blob.cbData);
        return data;
    }

    static byte[] Protect(byte[] data)
    {
        var input = Blob(data);
        var entropy = Blob(Entropy);
        var output = new DATA_BLOB();
        try
        {
            if (!CryptProtectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, 1, out output)) throw new CryptographicException(Marshal.GetLastWin32Error());
            return ReadBlob(output);
        }
        finally
        {
            FreeBlob(ref input);
            FreeBlob(ref entropy);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    static byte[] Unprotect(byte[] secret)
    {
        var input = Blob(secret);
        var entropy = Blob(Entropy);
        var output = new DATA_BLOB();
        try
        {
            if (!CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, 1, out output)) throw new CryptographicException(Marshal.GetLastWin32Error());
            return ReadBlob(output);
        }
        finally
        {
            FreeBlob(ref input);
            FreeBlob(ref entropy);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    static void Save(string path, byte[] data)
    {
        var secret = Protect(data);
        // Replace the file only after the write finishes
        File.WriteAllBytes(path + ".tmp", secret);
        File.Move(path + ".tmp", path, true);
    }

    static byte[] Load(string path)
    {
        return Unprotect(File.ReadAllBytes(path));
    }

    //Valid kinds are text, image and thumb
    public void SaveItem(string name, string kind, byte[] data)
    {
        Directory.CreateDirectory(Path.Combine(Folder, "items"));
        Save(ItemFile(name, kind), data);
    }

    // Missing or unreadable files return null
    public byte[] LoadItem(string name, string kind)
    {
        try
        {
            return Load(ItemFile(name, kind));
        }
        catch (Exception e)
        {
            Write("can not read an item: " + e.Message);
            return null;
        }
    }

    public void DeleteItem(string name)
    {
        foreach (var kind in new string[] { "text", "image", "thumb" })
        {
            try
            {
                File.Delete(ItemFile(name, kind));
            }
            catch (IOException)
            {
                // Clean up leftovers on the next launch
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public void SaveIndex(List<ClipEntry> entries)
    {
        var data = new MemoryStream();
        using (var w = new BinaryWriter(data, Encoding.UTF8))
        {
            w.Write(Format);
            w.Write(entries.Count);
            foreach (var e in entries)
            {
                w.Write(e.Name);
                w.Write(e.Hash);
                w.Write((byte)e.Kind);
                w.Write(e.Time.ToUniversalTime().Ticks);
                w.Write(e.Starred);
                w.Write(e.App);
                w.Write(e.Text);
                w.Write(e.Long);
                w.Write(e.Width);
                w.Write(e.Height);
            }
        }
        var bytes = data.ToArray();
        writing = writing.ContinueWith(delegate
        {
            try
            {
                Directory.CreateDirectory(Folder);
                Save(Index, bytes);
            }
            catch (Exception e)
            {
                Write("not saved: " + e.Message);
            }
        }, TaskScheduler.Default);
    }

    // Wait for pending writes to finish
    public void Flush()
    {
        writing.Wait(3000);
    }

    public List<ClipEntry> LoadIndex()
    {
        var entries = new List<ClipEntry>();
        if (!File.Exists(Index)) return entries;
        try
        {
            using (var r = new BinaryReader(new MemoryStream(Load(Index)), Encoding.UTF8))
            {
                var format = r.ReadInt32();
                if (format != Format) throw new InvalidDataException("format " + format);
                var count = r.ReadInt32();
                for (var i = 0; i < count; i++)
                {
                    var e = new ClipEntry();
                    e.Name = r.ReadString();
                    e.Hash = r.ReadString();
                    e.Kind = (ClipKind)r.ReadByte();
                    e.Time = new DateTime(r.ReadInt64(), DateTimeKind.Utc).ToLocalTime();
                    e.Starred = r.ReadBoolean();
                    e.App = r.ReadString();
                    e.Text = r.ReadString();
                    e.Long = r.ReadBoolean();
                    e.Width = r.ReadInt32();
                    e.Height = r.ReadInt32();
                    entries.Add(e);
                }
            }
            RemoveLeftovers(entries);
        }
        catch (Exception e)
        {
            // Keep the old copy before overwriting it
            Write("index can not be read, kept as index.bad: " + e.Message);
            entries.Clear();
            try
            {
                File.Move(Index, Index + ".bad", true);
            }
            catch (Exception move)
            {
                Write(move.Message);
            }
        }
        return entries;
    }

    // Remove files missing from the index
    void RemoveLeftovers(List<ClipEntry> entries)
    {
        var items = Path.Combine(Folder, "items");
        if (!Directory.Exists(items)) return;
        var names = new HashSet<string>();
        foreach (var e in entries) names.Add(e.Name);
        foreach (var file in Directory.GetFiles(items))
            if (!names.Contains(Path.GetFileName(file).Split('.')[0])) File.Delete(file);
    }
}