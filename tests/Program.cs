using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

// All tests operate on fresh synthetic files. A real Skydive installation is unnecessary.
internal static partial class Tests
{
    private static int failed;
    private static int passed;

    private static int Main(string[] args)
    {
        if (args is ["--stage-69355"])
        {
            Test("prepare a disposable test directory for a manual startup check", 1,
                f => TestInheritedCommand(f, export: true));
            return failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args is not (["--repro"] or ["--cases"] or ["--setup"] or ["--69355"])) return 2;
        if (args is ["--69355"])
        {
            TestMissingStore();
            Console.WriteLine($"{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;
        }
        if (args is ["--setup"])
        {
            TestSetupCases();
            Console.WriteLine($"{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;
        }
        if (args is ["--cases"])
        {
            TestReportedCases(true);
            Console.WriteLine($"{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;
        }
        Test("temporary hard link and independent repair", 1, f =>
            Reproduce(f, args.Length != 0));
        if (args.Length != 0) return failed == 0 ? 0 : 1;

        TestLinkWatch();
        TestPermissions();
        TestStorageReview();
        TestReportedCases(false);
        TestSetupCases();
        TestMissingStore();
        ReleaseChecks();
        Test("discovery accepts only one unambiguous profile", 1, f =>
        {
            var profile = Path.Combine(f.Backups, "com.openai.skydive." + new string('a', 64));
            var one = Path.Combine(profile, new string('b', 64));
            Directory.CreateDirectory(one);
            Directory.CreateDirectory(Path.Combine(profile, "Canvases"));
            File.Copy(f.Db, Path.Combine(one, "primary.sqlite3"));
            Check(Program.Discover(f.Backups) == one);
            Directory.CreateDirectory(Path.Combine(profile, new string('c', 64)));
            bool ambiguous = false;
            try { Program.Discover(f.Backups); }
            catch (Exception e) when (e.Message.Contains("exactly one")) { ambiguous = true; }
            Check(ambiguous);
        });
        Test("single link stays unchanged", 1, f =>
        {
            var id = Inspect(f.Db);
            Check(f.Run(false) == Outcome.SingleLink);
            Check(f.Run(true) == Outcome.SingleLink);
            Check(Inspect(f.Db) == id);
            Check(!Directory.EnumerateFileSystemEntries(f.Backups).Any());
        });
        foreach (int count in new[] { 2, 3 })
            Test($"repair preserves all bytes with {count} links", count, VerifyRepair);

        Test("exclusive lock", 2, f =>
        {
            using var locked = File.Open(f.Db, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Refuses(() => f.Run(true));
        });
        Test("invalid SQLite", 2, f =>
        {
            File.WriteAllText(f.Db, "invalid synthetic data");
            f.ExpectUnchanged();
        });
        Test("unsupported version", 2, f =>
        {
            Execute(f.Db, "PRAGMA user_version=5");
            f.ExpectUnchanged();
        });
        Test("wrong schema", 2, f =>
        {
            Execute(f.Db, "DROP TABLE tasks");
            f.ExpectUnchanged();
        });
        Test("foreign key violation", 2, f =>
        {
            Execute(f.Db, """
                PRAGMA foreign_keys=OFF;
                CREATE TABLE child(task INTEGER REFERENCES tasks(id));
                INSERT INTO child VALUES(99);
                """);
            f.ExpectUnchanged();
        });
        Test("unprotected file ACL", 2, f =>
        {
            var info = new FileInfo(f.Db);
            var acl = info.GetAccessControl();
            acl.SetAccessRuleProtection(false, true);
            info.SetAccessControl(acl);
            Check(!info.GetAccessControl().AreAccessRulesProtected);
            f.ExpectUnchanged();
        });
        foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
        {
            Test($"companion {suffix}", 2, f =>
            {
                File.WriteAllText(f.Db + suffix, "pending");
                f.ExpectUnchanged();
                Check(File.ReadAllText(f.Db + suffix) == "pending");
            });
            Test($"companion link detection {suffix}", 1, f =>
            {
                var path = f.Db + suffix;
                File.WriteAllText(path, "synthetic");
                NativeFiles.LinkForTest(f.Alias, path);
                var row = Program.CompanionLinks(Path.GetDirectoryName(f.Db)!).Single();
                Check(row.Name == "primary.sqlite3" + suffix && row.Links == 2);
                f.ExpectUnchanged();
                Check(File.ReadAllText(path) == "synthetic");
            });
        }
        Test("app starts during staging", 2, f =>
        {
            int checks = 0;
            f.ExpectUnchanged(idle: () =>
            {
                if (++checks > 1) throw new IOException("Simulated process started.");
            });
            Check(checks >= 2);
        });
        Test("another writer is blocked during final checks", 2, f =>
        {
            int checks = 0;
            bool denied = false;
            Check(f.Run(true, idle: () =>
            {
                if (++checks == 2)
                {
                    try { using var writer = File.Open(f.Alias, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); }
                    catch (IOException) { denied = true; }
                }
            }) == Outcome.Repaired);
            Check(denied);
        });
        Test("sidecar appears before commit", 2, f =>
        {
            f.ExpectUnchanged(before: () => File.WriteAllText(f.Db + "-wal", "pending"));
            Check(File.ReadAllText(f.Db + "-wal") == "pending");
        });
        Test("link disappears before commit", 2, f =>
        {
            var id = Inspect(f.Db);
            var bytes = File.ReadAllBytes(f.Db);
            Refuses(() => f.Run(true, before: () => File.Delete(f.Alias)));
            Check(!File.Exists(f.Alias));
            Check(Inspect(f.Db) == (id.FileId, id.Volume, 1u));
            Check(bytes.SequenceEqual(File.ReadAllBytes(f.Db)));
        });
        Test("concurrent edit before commit", 2, f =>
        {
            var id = Inspect(f.Db);
            byte[]? changed = null;
            Refuses(() => f.Run(true, before: () =>
            {
                Execute(f.Db, "UPDATE tasks SET record=x'0102'");
                changed = File.ReadAllBytes(f.Db);
            }));
            Check(Inspect(f.Db) == id);
            Check(changed != null && changed.SequenceEqual(File.ReadAllBytes(f.Db)));
        });
        Test("staging interrupted", 2, f =>
        {
            bool reached = false;
            f.ExpectUnchanged(before: () =>
            {
                reached = true;
                throw new IOException("Simulated interrupted staging.");
            });
            Check(reached);
        });
        Test("tampered staged file", 2, f =>
            f.ExpectUnchanged(before: () => File.AppendAllText(
                Path.Combine(Directory.GetDirectories(f.Backups).Single(), "replacement.sqlite3"), "changed")));
        Test("tampered independent backup", 2, f =>
            f.ExpectUnchanged(before: () => File.AppendAllText(
                Path.Combine(Directory.GetDirectories(f.Backups).Single(), "primary.sqlite3"), "changed")));
        Test("file identity changes despite equal bytes", 2, f =>
        {
            byte[] original = File.ReadAllBytes(f.Db);
            var first = Inspect(f.Db);
            var prior = Path.Combine(f.Backups, "previous.sqlite3");
            Refuses(() => f.Run(true, before: () =>
            {
                var acl = new FileInfo(f.Db).GetAccessControl();
                File.Move(f.Db, prior);
                using (var output = new FileInfo(f.Db).Create(FileMode.CreateNew,
                    FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, acl))
                    output.Write(original);
                NativeFiles.LinkForTest(Path.Combine(f.Backups, "another-name"), f.Db);
            }));
            Check(Inspect(f.Db).Links == 2 && Inspect(f.Db).FileId != first.FileId);
            Check(Inspect(prior) == first && File.ReadAllBytes(f.Db).SequenceEqual(original));
        });
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static void TestLinkWatch()
    {
        // Each pause advances the synthetic file state before the next sample.
        static void Expect(Fixture f, int retries, WaitResult expected, int expectedPauses,
            Action<int>? advance = null)
        {
            var store = Path.GetDirectoryName(f.Db)!;
            var before = Inspect(f.Db);
            byte[] bytes = File.ReadAllBytes(f.Db);
            int pauses = 0;
            var result = LinkWatch.Wait(store, retries, () =>
            {
                Check(++pauses <= retries);
                advance?.Invoke(pauses);
            }, () => store);
            Check(result == expected && pauses == expectedPauses);
            var after = Inspect(f.Db);
            Check(before.Volume == after.Volume && before.FileId == after.FileId);
            Check(bytes.SequenceEqual(File.ReadAllBytes(f.Db)));
            Check(!Directory.EnumerateFileSystemEntries(f.Backups).Any());
        }

        Test("wait requires three clear samples", 1, f =>
        {
            Expect(f, 5, WaitResult.Clear, 2);
        });
        Test("wait rejects a final pair of clear samples", 2, f =>
        {
            Expect(f, 2, WaitResult.Unstable, 2, n =>
            {
                if (n == 1) File.Delete(f.Alias);
            });
        });
        Test("wait for a temporary main link to clear", 2, f =>
        {
            Expect(f, 4, WaitResult.Clear, 3, n =>
            {
                if (n == 1) File.Delete(f.Alias);
            });
            Check(Inspect(f.Db).Links == 1);
        });
        Test("wait restarts the clear streak after a link returns", 2, f =>
        {
            Expect(f, 6, WaitResult.Clear, 6, n =>
            {
                if (n is 1 or 4) File.Delete(f.Alias);
                if (n == 3) NativeFiles.LinkForTest(f.Alias, f.Db);
            });
        });
        Test("wait never calls a fluctuating link persistent", 2, f =>
        {
            Expect(f, 4, WaitResult.Unstable, 4, n =>
            {
                if (n == 1) File.Delete(f.Alias);
                if (n == 2) NativeFiles.LinkForTest(f.Alias, f.Db);
            });
        });
        Test("wait times out with an unchanged extra main link", 2, f =>
        {
            Expect(f, 4, WaitResult.Persistent, 4);
            Check(Inspect(f.Alias) == Inspect(f.Db) && Inspect(f.Db).Links == 2);
        });
        Test("wait notices a companion appearing and disappearing", 1, f =>
        {
            string path = f.Db + "-wal";
            Expect(f, 5, WaitResult.Clear, 4, n =>
            {
                if (n == 1) File.WriteAllText(path, "pending");
                if (n == 2) File.Delete(path);
            });
        });
        Test("wait tracks a companion with a temporary extra link", 1, f =>
        {
            string path = f.Db + "-shm";
            File.WriteAllText(path, "pending");
            NativeFiles.LinkForTest(f.Alias, path);
            Expect(f, 3, WaitResult.Unstable, 3);
            Expect(f, 3, WaitResult.Clear, 3, n =>
            {
                if (n == 1) File.Delete(f.Alias);
            });
            Check(File.ReadAllText(path) == "pending" && Inspect(path).Links == 1);
        });
        Test("wait notices a replaced companion despite equal link counts", 2, f =>
        {
            string path = f.Db + "-journal";
            File.WriteAllText(path, "pending");
            Expect(f, 3, WaitResult.Unstable, 3, n =>
            {
                if (n != 1) return;
                // Keep the previous file to prevent reuse of its NTFS file ID.
                File.Move(path, path + ".previous");
                File.Copy(path + ".previous", path);
            });
        });
        Test("wait refuses a different database with equal bytes", 1, f =>
        {
            string store = Path.GetDirectoryName(f.Db)!;
            string prior = Path.Combine(f.Backups, "prior");
            bool changed = false;
            try
            {
                LinkWatch.Wait(store, 3, () =>
                {
                    Check(!changed);
                    File.Move(f.Db, prior);
                    File.Copy(prior, f.Db);
                    changed = true;
                }, () => store);
                Check(false);
            }
            catch (IOException) when (changed) { }
            Check(Inspect(f.Db).FileId != Inspect(prior).FileId);
        });
        Test("wait refuses a different discovered directory", 1, f =>
        {
            string store = Path.GetDirectoryName(f.Db)!;
            File.Copy(f.Db, Path.Combine(f.Backups, "primary.sqlite3"));
            bool changed = false;
            try
            {
                LinkWatch.Wait(store, 3, () => changed = true,
                    () => changed ? f.Backups : store);
                Check(false);
            }
            catch (IOException) when (changed) { }
            Check(Directory.EnumerateFileSystemEntries(f.Backups).Count() == 1);
        });
        Test("wait rejects replacement before the first sample", 1, f =>
        {
            string store = Path.GetDirectoryName(f.Db)!;
            var priorId = Inspect(f.Db);
            string prior = Path.Combine(f.Backups, "prior");
            File.Move(f.Db, prior);
            File.Copy(prior, f.Db);
            try
            {
                LinkWatch.Wait(store, 2, () => Check(false), () => store, priorId);
                Check(false);
            }
            catch (IOException) { }
            Check(Inspect(f.Db).FileId != priorId.FileId);
        });
        Test("persistent link passes the same identity into repair", 2, f =>
        {
            var folder = Path.GetDirectoryName(f.Db)!;
            var original = LinkWatch.Inspect(f.Db);
            byte[] before = File.ReadAllBytes(f.Db);
            Check(LinkWatch.Wait(folder, 6, () => { }, expected: original) == WaitResult.Persistent);
            Check(Recovery.Run(folder, f.Backups, true, () => { }, expectedPrimary: original)
                == Outcome.Repaired);
            Check(before.SequenceEqual(File.ReadAllBytes(f.Db)) && Inspect(f.Db).Links == 1);
            Check(LinkWatch.Wait(folder, 2, () => { }) == WaitResult.Clear);
        });
        Test("link count changes in the handoff to repair", 2, f =>
        {
            var folder = Path.GetDirectoryName(f.Db)!;
            var original = LinkWatch.Inspect(f.Db);
            Check(LinkWatch.Wait(folder, 6, () => { }, expected: original) == WaitResult.Persistent);
            File.Delete(f.Alias);
            Refuses(() => Recovery.Run(folder, f.Backups, true, () => { }, expectedPrimary: original));
            Check(Inspect(f.Db).FileId == original.FileId && Inspect(f.Db).Links == 1);
            Check(!Directory.EnumerateFileSystemEntries(f.Backups).Any());
        });
    }

    private static void Reproduce(Fixture f, bool verbose)
    {
        // This fixture checks NTFS and SQLite, without pretending to run the Skydive loader.
        byte[] baseline = File.ReadAllBytes(f.Db);
        var original = Inspect(f.Db);
        void Observe(string step, uint links, bool sameFile)
        {
            var key = Inspect(f.Db);
            Check(key.Volume == original.Volume && key.Links == links);
            Check((key.FileId == original.FileId) == sameFile);
            Check(baseline.SequenceEqual(File.ReadAllBytes(f.Db)));
            StoreCheck.Validate(f.Db);
            // Integration point for the maintainer's read-only storage preflight on f.Db.
            if (verbose)
                Console.WriteLine($"{step,-22} links={links}  originalId={sameFile,-5}  bytes=unchanged  SQLite=ok");
        }
        Observe("Baseline", 1, true);
        NativeFiles.LinkForTest(f.Alias, f.Db);
        Observe("Extra link", 2, true);
        File.Delete(f.Alias);
        Observe("Extra name gone", 1, true);
        NativeFiles.LinkForTest(f.Alias, f.Db);
        Observe("Extra link again", 2, true);
        Check(f.Run(true) == Outcome.Repaired);
        Observe("Offline replacement", 1, false);
        Check(Inspect(f.Alias).FileId == original.FileId);
        Check(baseline.SequenceEqual(File.ReadAllBytes(f.Alias)));
        string backup = Path.Combine(Directory.GetDirectories(f.Backups).Single(), "primary.sqlite3");
        Check(baseline.SequenceEqual(File.ReadAllBytes(backup)));
        Check(Inspect(backup).FileId != original.FileId && Inspect(backup).FileId != Inspect(f.Db).FileId);
        if (verbose) Console.WriteLine("Synthetic fixture only. Skydive was not launched.");
    }

    private static void VerifyRepair(Fixture f)
    {
        var original = Inspect(f.Db);
        byte[] bytes = File.ReadAllBytes(f.Db);
        Check(f.Run(false) == Outcome.MultipleLinks);
        Check(Inspect(f.Db) == original);
        Check(!Directory.EnumerateFileSystemEntries(f.Backups).Any());
        Check(f.Run(true) == Outcome.Repaired);
        var current = Inspect(f.Db);
        var backup = Path.Combine(Directory.GetDirectories(f.Backups).Single(), "primary.sqlite3");
        var saved = Inspect(backup);
        Check(File.Exists(Path.Combine(Path.GetDirectoryName(backup)!, "verified.ok")));
        Check(current.Links == 1 && saved.Links == 1);
        Check(current.FileId != saved.FileId && current.FileId != original.FileId &&
              saved.FileId != original.FileId);
        Check(Inspect(f.Alias) == (original.FileId, original.Volume, original.Links - 1));
        foreach (string path in new[] { f.Db, backup, f.Alias })
        {
            Check(bytes.SequenceEqual(File.ReadAllBytes(path)));
            Check(new FileInfo(path).GetAccessControl().AreAccessRulesProtected);
        }
        Check(f.Run(true) == Outcome.SingleLink);
        Check(Inspect(f.Db) == current && Directory.GetDirectories(f.Backups).Length == 1);
        File.WriteAllText(f.Alias, "change through original link");
        Check(bytes.SequenceEqual(File.ReadAllBytes(f.Db)) && bytes.SequenceEqual(File.ReadAllBytes(backup)));
    }

    private static void Test(string name, int links, Action<Fixture> run)
    {
        try
        {
            using var f = new Fixture();
            f.Initialize(links);
            run(f);
            Console.WriteLine($"PASS {name}");
            passed++;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAIL {name} ({error.GetType().Name})");
            failed++;
        }
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Test assertion failed.");
    }

    private static void Refuses(Action attempt)
    {
        try { attempt(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected refusal.");
    }

    private static (ulong FileId, uint Volume, uint Links) Inspect(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return NativeFiles.Inspect(handle);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root;
        private readonly string store;
        public string Backups { get; }
        public string Alias => Path.Combine(root, "alias1");
        public string Db => Path.Combine(store, "primary.sqlite3");

        public Fixture()
        {
            root = Path.Combine(Path.GetFullPath(Path.GetTempPath()), $"Skydive-Test-{Guid.NewGuid():N}");
            store = Path.Combine(root, "store");
            Backups = Path.Combine(root, "backups");
        }

        // Elevated Windows runners can default to a group owner. Model an ordinary
        // user's directories while retaining real inherited rules from the fixture.
        public void CreateOwnedChild(string path)
        {
            var folder = new DirectoryInfo(path);
            Check(folder.FullName.StartsWith(Backups + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            Check(folder.Parent is { Exists: true } && !folder.Exists);
            Recovery.CheckPath(folder.Parent!.FullName);
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User!;
            folder.Create();
            Recovery.CheckPath(folder.FullName);
            const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
            var security = folder.GetAccessControl(sections);
            var rules = security.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            if (!user.Equals(security.GetOwner(typeof(SecurityIdentifier))))
            {
                security.SetOwner(user);
                folder.SetAccessControl(security);
            }
            var actual = folder.GetAccessControl(sections);
            Check(user.Equals(actual.GetOwner(typeof(SecurityIdentifier))));
            Check(rules == actual.GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        }

        public void Initialize(int links)
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User!;
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var dirAcl = new DirectorySecurity();
            var fileAcl = new FileSecurity();
            dirAcl.SetOwner(user);
            fileAcl.SetOwner(user);
            dirAcl.SetAccessRuleProtection(true, false);
            fileAcl.SetAccessRuleProtection(true, false);
            foreach (var account in new[] { user, system })
            {
                dirAcl.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                fileAcl.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl,
                    AccessControlType.Allow));
            }
            foreach (var path in new[] { root, store, Backups })
                new DirectoryInfo(path).Create(dirAcl);
            using (new FileInfo(Db).Create(FileMode.CreateNew, FileSystemRights.FullControl,
                       FileShare.None, 4096, FileOptions.None, fileAcl)) { }
            Execute(Db, """
                PRAGMA user_version=4;
                CREATE TABLE tasks(id INTEGER PRIMARY KEY, record BLOB, wire_bytes INTEGER);
                INSERT INTO tasks VALUES(1, x'7B7D', 2);
                CREATE TABLE history_items(id INTEGER);
                CREATE TABLE state(singleton INTEGER);
                CREATE TABLE store_scope(digest BLOB);
                CREATE TABLE pending(sequence INTEGER);
                CREATE TABLE files(id TEXT);
                CREATE TABLE history_session(singleton INTEGER);
                """);
            for (int i = 1; i < links; i++)
                NativeFiles.LinkForTest(Path.Combine(root, $"alias{i}"), Db);
            Check(Inspect(Db).Links == links);
        }

        public Outcome Run(bool repair, Action? idle = null, Action? before = null) =>
            Recovery.Run(store, Backups, repair, idle ?? (() => { }), before);

        public void ExpectUnchanged(Action? idle = null, Action? before = null)
        {
            var info = Inspect(Db);
            var bytes = File.ReadAllBytes(Db);
            Refuses(() => Run(true, idle, before));
            Check(info == Inspect(Db) && bytes.SequenceEqual(File.ReadAllBytes(Db)));
        }

        public void Dispose()
        {
            if (!Directory.Exists(root)) return;
            var directory = new DirectoryInfo(root);
            Check(directory.Parent!.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())));
            Check(directory.Name.StartsWith("Skydive-Test-", StringComparison.Ordinal));
            Check(!directory.Attributes.HasFlag(FileAttributes.ReparsePoint));
            directory.Delete(recursive: true);
        }
    }

    private static void Execute(string path, string sql)
    {
        const int readWrite = 2;
        int opened = sqlite3_open_v2(path, out nint db, readWrite, 0);
        try
        {
            Check(opened == 0);
            Check(sqlite3_exec(db, sql, 0, 0, 0) == 0);
        }
        finally
        {
            if (db != 0) sqlite3_close(db);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        out nint db, int flags, nint vfs);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        nint callback, nint context, nint error);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_close(nint db);
}
