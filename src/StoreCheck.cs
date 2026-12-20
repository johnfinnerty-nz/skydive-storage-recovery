using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SkydiveRecovery;

internal static class StoreCheck
{
    private const int OpenReadOnly = 0x01;
    private const int OpenUri = 0x40;
    private const int Row = 100;
    private const int Done = 101;
    private const string Library = "winsqlite3.dll";

    private static InvalidDataException InvalidStore() =>
        new("Could not verify an intact Skydive version 4 task database.");

    // Call only on a private, stationary copy of a closed and checkpointed store.
    internal static void Validate(string path)
    {
        nint db = 0;
        try
        {
            var file = new Uri(Path.GetFullPath(path));
            if (!file.IsFile || file.IsUnc)
                throw InvalidStore();
            // On Windows both the long-path VFS and extended path syntax are needed.
            // Escape the question mark in the path prefix so SQLite sees only one query.
            string uri = file.LocalPath.Length < 260
                ? file.AbsoluteUri + "?mode=ro&immutable=1"
                : "file:" + Uri.EscapeDataString(NativeFiles.LocalPath(file.LocalPath))
                    + "?mode=ro&immutable=1&vfs=win32-longpath";
            if (sqlite3_open_v2(uri, out db, OpenReadOnly | OpenUri, 0) != 0)
                throw InvalidStore();

            Expect(db, "PRAGMA query_only=ON");
            Expect(db, "PRAGMA trusted_schema=OFF");
            Expect(db, "PRAGMA user_version", "4");
            Expect(db, """
                SELECT count(*) FROM main.sqlite_master
                WHERE type = 'table' AND name IN (
                    'tasks', 'history_items', 'state', 'store_scope',
                    'pending', 'files', 'history_session'
                )
                """, "7");
            Expect(db, """
                SELECT count(*) FROM pragma_table_info('tasks')
                WHERE name IN ('id', 'record', 'wire_bytes')
                """, "3");
            Expect(db, "PRAGMA integrity_check", "ok");
            Expect(db, "PRAGMA foreign_key_check");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or IOException or ArgumentException or NotSupportedException
            or UriFormatException or UnauthorizedAccessException)
        {
            throw InvalidStore();
        }
        finally
        {
            if (db != 0)
                sqlite3_close(db);
        }
    }

    // Expect exactly one known scalar, or no rows. Never return database text or paths.
    private static void Expect(nint db, string sql, string expected = "")
    {
        if (sqlite3_prepare_v2(db, sql, -1, out var statement, 0) != 0 || statement == 0)
            throw InvalidStore();
        try
        {
            if (expected.Length != 0 &&
                (sqlite3_step(statement) != Row ||
                 Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 0)) != expected))
                throw InvalidStore();
            if (sqlite3_step(statement) != Done)
                throw InvalidStore();
        }
        finally
        {
            sqlite3_finalize(statement);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out nint db, int flags, nint vfs);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_prepare_v2(
        nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint statement, nint tail);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_step(nint statement);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, ExactSpelling = true)]
    private static extern nint sqlite3_column_text(nint statement, int column);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_finalize(nint statement);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_close(nint db);
}
