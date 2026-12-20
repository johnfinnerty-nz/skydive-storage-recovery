using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

internal static partial class Tests
{
    private static void TestSetupCases()
    {
        var full = FileSystemRights.FullControl;
        var modify = FileSystemRights.Modify;
        var plus = modify | FileSystemRights.DeleteSubdirectoriesAndFiles;
        string profile = Path.Combine("tasks", "com.openai.skydive." + new string('a', 64));
        string account = Path.Combine(profile, new string('b', 64));
        string marker = Path.Combine(profile, "Canvases", "windows.json");
        static string Acl(string directory) => new DirectoryInfo(directory).GetAccessControl()
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        // All grants belong to disposable fixture directories and a synthetic SID.
        (string Home, string Tree, string Backup) Setup(Fixture f, FileSystemRights? grant,
            bool unsafeParent = false)
        {
            using var identity = WindowsIdentity.GetCurrent();
            var normal = Program.PrivateDirectory(identity.User!);
            var other = Program.PrivateDirectory(identity.User!);
            if (grant.HasValue)
                other.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-21-1-2-3-1002"),
                    grant.Value, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            string home = Path.Combine(f.Backups, "home");
            string backup = Path.Combine(f.Backups, "recovery");
            string codex = Path.Combine(home, ".codex");
            string tree = Path.Combine(codex, "skydive");
            new DirectoryInfo(home).Create(normal);
            new DirectoryInfo(backup).Create(normal);
            new DirectoryInfo(codex).Create(unsafeParent ? other : normal);
            new DirectoryInfo(tree).Create(other);
            f.CreateOwnedChild(Path.Combine(tree, "tasks"));
            f.CreateOwnedChild(Path.Combine(tree, profile));
            f.CreateOwnedChild(Path.Combine(tree, account));
            f.CreateOwnedChild(Path.Combine(tree, profile, "Canvases"));
            File.WriteAllText(Path.Combine(tree, marker), """{"version":1,"windows":[]}""");
            return (home, tree, backup);
        }

        foreach (var (label, rights) in new[] { ("Modify plus Delete Child", plus), ("Full Control", full), ("Modify", modify) })
            Test($"prepare private setup after {label}", 1, f =>
            {
                var (home, tree, backup) = Setup(f, rights);
                string canvas = Path.Combine(tree, marker);
                string leaf = Path.Combine(tree, account);
                string parent = Path.Combine(tree, profile);
                string initialAcl = Acl(parent);
                var id = Inspect(canvas);
                var bytes = File.ReadAllBytes(canvas);
                Check(PermissionReview.Inspect(leaf, true).Length > 0);
                var result = SetupRecovery.Prepare(home, backup, () => { });
                Check(result.Changed && Guid.TryParse(result.BackupId, out _));
                string original = Path.Combine(backup, result.BackupId!, "original");
                Check(!Directory.EnumerateFileSystemEntries(original).Any());
                Check(Inspect(canvas) == id && bytes.SequenceEqual(File.ReadAllBytes(canvas)));
                Check(Acl(parent) == initialAcl && new DirectoryInfo(leaf).GetAccessControl().AreAccessRulesProtected);
                Check(!Directory.EnumerateFileSystemEntries(leaf).Any() && PermissionReview.Inspect(leaf, true).Length == 0);
                Check(StorageReview.Scan(home, null).Incomplete);
                Check(!SetupRecovery.Prepare(home, backup, () => { }).Changed);
                Check(Acl(parent) == initialAcl && Directory.GetDirectories(backup).Length == 1);
            });

        Test("prepare leaves a healthy incomplete setup alone", 1, f =>
        {
            var (home, tree, backup) = Setup(f, null);
            var id = Inspect(Path.Combine(tree, marker));
            Check(!SetupRecovery.Prepare(home, backup, () => { }).Changed);
            Check(Inspect(Path.Combine(tree, marker)) == id && !Directory.EnumerateFileSystemEntries(backup).Any());
        });

        Test("prepare refuses an unsafe parent", 1, f =>
        {
            var (home, tree, backup) = Setup(f, full, unsafeParent: true);
            var id = Inspect(Path.Combine(tree, marker));
            Refuses(() => SetupRecovery.Prepare(home, backup, () => { }));
            Check(Inspect(Path.Combine(tree, marker)) == id && PermissionReview.Inspect(Path.Combine(home, ".codex")).Length > 0);
        });

        foreach (string file in new[] { "primary.sqlite3", "primary.sqlite3-wal", "primary.sqlite3-shm",
                     "primary.sqlite3-journal", "unrelated.txt" })
            Test($"prepare preserves existing {file}", 1, f =>
            {
                var (home, tree, backup) = Setup(f, full);
                string unexpected = Path.Combine(tree, account, file);
                File.Copy(f.Db, unexpected);
                var id = Inspect(unexpected);
                Refuses(() => SetupRecovery.Prepare(home, backup, () => { }));
                Check(Inspect(unexpected) == id && File.ReadAllBytes(unexpected).SequenceEqual(File.ReadAllBytes(f.Db)));
            });

        Test("prepare protects a file created before commit", 1, f =>
        {
            var (home, tree, backup) = Setup(f, plus);
            var id = Inspect(Path.Combine(tree, marker));
            string late = Path.Combine(tree, account, "primary.sqlite3");
            Refuses(() => SetupRecovery.Prepare(home, backup, () => { }, () => File.Copy(f.Db, late)));
            Check(Inspect(Path.Combine(tree, marker)) == id && File.ReadAllBytes(late).SequenceEqual(File.ReadAllBytes(f.Db)));
        });
        Test("prepare refuses unexpected files outside the account", 1, f =>
        {
            var (home, tree, backup) = Setup(f, full);
            string extra = Path.Combine(tree, "unexpected.txt");
            string initial = Acl(Path.Combine(tree, account));
            File.WriteAllText(extra, "fixture");
            Refuses(() => SetupRecovery.Prepare(home, backup, () => { }));
            Check(File.ReadAllText(extra) == "fixture" && Acl(Path.Combine(tree, account)) == initial);
        });
        Test("prepare refuses ambiguous accounts", 1, f =>
        {
            var (home, tree, backup) = Setup(f, full);
            string initial = Acl(Path.Combine(tree, account));
            Directory.CreateDirectory(Path.Combine(tree, profile, new string('c', 64)));
            Refuses(() => SetupRecovery.Prepare(home, backup, () => { }));
            Check(Acl(Path.Combine(tree, account)) == initial);
        });
        Test("prepare stops if an application starts", 1, f =>
        {
            var (home, tree, backup) = Setup(f, full);
            var id = Inspect(Path.Combine(tree, marker));
            string initial = Acl(Path.Combine(tree, account));
            int calls = 0;
            Refuses(() => SetupRecovery.Prepare(home, backup, () =>
            {
                if (++calls > 1) throw new IOException("Simulated activity.");
            }));
            Check(calls >= 2 && Inspect(Path.Combine(tree, marker)) == id && Acl(Path.Combine(tree, account)) == initial);
        });
        Test("prepare rolls back an interruption between directory moves", 1, f =>
        {
            var (home, tree, backup) = Setup(f, full);
            string leaf = Path.Combine(tree, account);
            var prior = Acl(leaf);
            bool interrupted = false;
            Refuses(() => SetupRecovery.Prepare(home, backup, () => { }, afterMove: () =>
            {
                interrupted = !Directory.Exists(leaf);
                throw new IOException("Simulated interruption.");
            }));
            Check(interrupted && Directory.Exists(leaf) && Acl(leaf) == prior);
        });
        Test("prepare does not overwrite a concurrent new directory", 1, f =>
        {
            var (home, tree, backup) = Setup(f, full);
            string leaf = Path.Combine(tree, account);
            var created = Directory.GetCreationTimeUtc(leaf);
            Refuses(() => SetupRecovery.Prepare(home, backup, () => { }, afterMove: () =>
            {
                Directory.CreateDirectory(leaf);
                File.WriteAllText(Path.Combine(leaf, "concurrent"), "test");
            }));
            Check(File.ReadAllText(Path.Combine(leaf, "concurrent")) == "test");
            var held = Path.Combine(Directory.GetDirectories(backup).Single(), "original");
            // Inherited permissions can follow the new parent. Verify the old empty folder
            // survives and its permissions follow the original parent when returned.
            Check(Directory.GetCreationTimeUtc(held) == created);
            Check(!Directory.EnumerateFileSystemEntries(held).Any());
            Check(PermissionReview.Inspect(leaf, true).Length > 0);
        });
    }
}
