namespace SkydiveRecovery;

internal static partial class Tests
{
    private static void TestStorageReview()
    {
        string appName = "com.openai.skydive." + new string('a', 64);
        string accountName = new string('b', 64);
        string Tasks(Fixture f) => Path.Combine(f.Backups, ".codex", "skydive", "tasks");
        string Profile(Fixture f) => Path.Combine(Tasks(f), appName);
        string Store(Fixture f) => Path.Combine(Profile(f), accountName);
        string CreateStore(Fixture f)
        {
            string store = Store(f);
            Directory.CreateDirectory(store);
            File.Copy(f.Db, Path.Combine(store, "primary.sqlite3"));
            return store;
        }

        string Report(StorageReview review)
        {
            string text = string.Join("\n", review.Messages);
            Check(!text.Contains(appName) && !text.Contains(accountName) && !text.Contains("Skydive-Test-"));
            Check(!text.Contains("S-1-") && !text.Contains("private-error"));
            return text;
        }

        Test("diagnosis checks a complete store without writing", 1, f =>
        {
            string store = CreateStore(f);
            var db = Path.Combine(store, "primary.sqlite3");
            var id = Inspect(db);
            var bytes = File.ReadAllBytes(db);
            var scan = StorageReview.Scan(f.Backups, null);
            Check(scan.Store == store && !scan.Incomplete && !scan.HasWarnings);
            Check(Report(scan).Contains("6 inspected folders"));
            Check(Inspect(db) == id && bytes.SequenceEqual(File.ReadAllBytes(db)));
            Check(Directory.GetFileSystemEntries(store).Length == 1);
        });
        Test("missing ancestor stops at first absent folder", 1, f =>
        {
            foreach (var (path, label) in new[]
            {
                (Path.Combine(f.Backups, ".codex"), ".codex"),
                (Path.GetDirectoryName(Tasks(f))!, "Skydive folder"),
                (Tasks(f), "tasks folder"), (Profile(f), "profile folder")
            })
            {
                var scan = StorageReview.Scan(f.Backups, null);
                Check(scan.Incomplete && scan.Store == null && Report(scan).Contains(label));
                Check(!Directory.Exists(path));
                Directory.CreateDirectory(path);
            }
        });
        Test("canvas-only setup is distinguished from an empty account folder", 1, f =>
        {
            string canvas = Path.Combine(Profile(f), "Canvases");
            Directory.CreateDirectory(canvas);
            var marker = Path.Combine(canvas, "windows.json");
            File.WriteAllText(marker, "private-error");
            using var held = File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None);
            var partial = StorageReview.Scan(f.Backups, null);
            Check(partial.Incomplete && Report(partial).Contains("#69355"));
            Check(Report(partial).Contains("no account folder"));
            Directory.CreateDirectory(Store(f));
            var empty = StorageReview.Scan(f.Backups, null);
            Check(empty.Incomplete && Report(empty).Contains("primary.sqlite3 is missing"));
            Check(Report(empty).Contains("#69355") && !Directory.EnumerateFileSystemEntries(Store(f)).Any());
        });
        Test("missing primary with companion files leaves them intact", 1, f =>
        {
            Directory.CreateDirectory(Store(f));
            string path = Path.Combine(Store(f), "primary.sqlite3-wal");
            File.WriteAllText(path, "private-error");
            var scan = StorageReview.Scan(f.Backups, null);
            Check(scan.Incomplete && Report(scan).Contains("companion files remain"));
            Check(File.ReadAllText(path) == "private-error");
            Check(Directory.EnumerateFileSystemEntries(Store(f)).Count() == 1);
        });
        Test("zero-byte database is not treated as a populated store", 1, f =>
        {
            Directory.CreateDirectory(Store(f));
            var db = Path.Combine(Store(f), "primary.sqlite3");
            File.WriteAllBytes(db, []);
            var scan = StorageReview.Scan(f.Backups, null);
            Check(scan.Incomplete && scan.Store == null && Report(scan).Contains("empty"));
            Check(new FileInfo(db).Length == 0);
        });
        Test("default and nondefault CODEX_HOME are distinguished without following the override", 1, f =>
        {
            string store = CreateStore(f);
            string normal = Path.Combine(f.Backups, ".codex") + Path.DirectorySeparatorChar;
            Check(!StorageReview.Scan(f.Backups, normal).CustomHome);
            string other = Path.Combine(f.Backups, "private-error");
            var scan = StorageReview.Scan(f.Backups, other);
            Check(scan.HasWarnings && scan.CustomHome && Report(scan).Contains("CODEX_HOME"));
            Check(scan.Store == store && !Directory.Exists(other));
        });
        Test("permission findings survive a missing database", 1, f =>
        {
            Directory.CreateDirectory(Store(f));
            var scan = StorageReview.Scan(f.Backups, null,
                path => path == f.Backups ? ["Full Control (#69306 pattern)"] : []);
            Check(scan.Incomplete && scan.HasWarnings);
            Check(Report(scan).Contains("Windows profile") && Report(scan).Contains("#69306"));
            Check(Report(scan).Contains("primary.sqlite3 is missing"));
        });
        Test("unreadable ACL is incomplete and redacts exception text", 1, f =>
        {
            var store = CreateStore(f);
            var scan = StorageReview.Scan(f.Backups, null,
                path => path == Tasks(f) ? throw new UnauthorizedAccessException("private-error") : []);
            Check(scan.Incomplete && scan.Store == store);
            Check(Report(scan).Contains("Could not read permissions on tasks folder"));
        });
        Test("multiple profiles do not select a database", 1, f =>
        {
            CreateStore(f);
            Directory.CreateDirectory(Path.Combine(Tasks(f), "com.openai.skydive." + new string('d', 64)));
            var scan = StorageReview.Scan(f.Backups, null);
            Check(scan.Incomplete && scan.Store == null && Report(scan).Contains("exactly one"));
        });
        Test("unexpected account folder is not printed", 1, f =>
        {
            Directory.CreateDirectory(Path.Combine(Profile(f), "private-error"));
            var scan = StorageReview.Scan(f.Backups, null);
            Check(scan.Incomplete && Report(scan).Contains("Unexpected account"));
        });
    }
}
