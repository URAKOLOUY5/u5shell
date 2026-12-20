using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace u5shell;

public static class WpnDatabase
{
    static readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows", "Notifications");
    const string Database = "wpndatabase.db";
    const int SQLITE_OPEN_READONLY = 1;
    const int SQLITE_ROW = 100;

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int nByte, out IntPtr stmt, IntPtr tail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_column_bytes(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_close(IntPtr db);

    internal static FileSystemWatcher Watch(Action changed, string directory = null)
    {
        var watcher = new FileSystemWatcher(directory ?? folder) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
        try
        {
            watcher.Filters.Add(Database);
            watcher.Filters.Add(Database + "-wal");
            watcher.Changed += delegate { changed(); };
            watcher.Created += delegate { changed(); };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    public static async Task<string> ReadPayload(long id)
    {
        for (var i = 0; i < 10; i++)
        {
            var xml = ReadOnce(id);
            if (xml != null) return xml;
            await Task.Delay(100);
        }
        return null;
    }

    static string ReadOnce(long id)
    {
        var path = Path.Combine(folder, Database);
        if (!File.Exists(path)) return null;

        var db = IntPtr.Zero;
        var stmt = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(path, out db, SQLITE_OPEN_READONLY, IntPtr.Zero) != 0) return null;
            sqlite3_busy_timeout(db, 300);
            if (sqlite3_prepare_v2(db, "SELECT Payload FROM Notification WHERE Id = ?1", -1, out stmt, IntPtr.Zero) != 0) return null;
            sqlite3_bind_int64(stmt, 1, id);
            if (sqlite3_step(stmt) != SQLITE_ROW) return null;

            var length = sqlite3_column_bytes(stmt, 0);
            if (length <= 0) return null;
            var blob = sqlite3_column_blob(stmt, 0);
            if (blob == IntPtr.Zero) return null;
            var data = new byte[length];
            Marshal.Copy(blob, data, 0, length);
            return Encoding.UTF8.GetString(data).TrimStart('﻿').TrimEnd('\0');
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
            if (db != IntPtr.Zero) sqlite3_close(db);
        }
    }
}