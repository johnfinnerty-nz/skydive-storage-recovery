using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

internal static partial class Tests
{
    private sealed class PartialStore
    {
        public readonly string Home, Codex, Tree, Tasks, Profile, Leaf, Marker, Backups;
        public string Database => Path.Combine(Leaf, "primary.sqlite3");
        public string[] Parents => [Home, Codex, Tree, Tasks, Profile];

        public PartialStore(Fixture f, int extra = 2, bool account = true)
        {
            Home = Path.Combine(f.Backups, "profile");
            Codex = Path.Combine(Home, ".codex");
            Tree = Path.Combine(Codex, "skydive");
            Tasks = Path.Combine(Tree, "tasks");
            Profile = Path.Combine(Tasks, "com.openai.skydive." + new string('d', 64));
            Leaf = Path.Combine(Profile, new string('e', 64));
            Marker = Path.Combine(Profile, "Canvases", "windows.json");
            Backups = Path.Combine(f.Backups, "private-backups");
            using var user = WindowsIdentity.GetCurrent();
            var personal = Program.PrivateDirectory(user.User!);
            new DirectoryInfo(Backups).Create(personal);

            // Two synthetic account SIDs on the fake profile, with real NTFS inheritance.
            for (int n = 0; n < extra; n++)
                personal.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier($"S-1-5-21-1-2-3-{1100+n}"), FileSystemRights.FullControl,
                    InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(Home).Create(personal);
            foreach (string directory in new[] { Codex, Tree, Tasks, Profile, Path.GetDirectoryName(Marker)! })
                f.CreateOwnedChild(directory);
            File.WriteAllText(Marker, """{"version":1,"windows":[]}""");
            if (account) f.CreateOwnedChild(Leaf);
        }

        public static string Access(string path) => new DirectoryInfo(path).GetAccessControl()
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner);
    }

    private static void TestInheritedCommand(Fixture f, bool export)
    {
        var s = new PartialStore(f);
        using var user = WindowsIdentity.GetCurrent();
        var local = Path.Combine(f.Backups, "disposable-local");
        new DirectoryInfo(local).Create(Program.PrivateDirectory(user.User!));
        var parents = s.Parents.Select(PartialStore.Access).ToArray();
        var marker = Inspect(s.Marker);
        var old = PartialStore.Access(s.Leaf);
        int Invoke(string mode)
        {
            var output = Console.Out;
            var log = new StringWriter();
            try
            {
                Console.SetOut(log);
                int result = Program.RunForProfile([mode], false, s.Home, null, local);
                Check(!log.ToString().Contains("S-1-") && !log.ToString().Contains(s.Home));
                if (mode == "--check") Check(log.ToString().Contains("--protect-empty"));
                return result;
            }
            finally { Console.SetOut(output); }
        }
        Check(Invoke("--check") == 2);
        Check(PartialStore.Access(s.Leaf) == old && !Directory.EnumerateFileSystemEntries(local).Any());
        if (!export) return;
        Check(Invoke("--protect-empty") == 0);
        Check(Invoke("--protect-empty") == 0);
        Check(Directory.EnumerateFiles(local, "original-access.bin", SearchOption.AllDirectories).Count() == 1);
        Check(Inspect(s.Marker) == marker && s.Parents.Select(PartialStore.Access).SequenceEqual(parents));
        Check(PartialStore.Access(s.Leaf) != old && !Directory.EnumerateFileSystemEntries(s.Leaf).Any());
        Recovery.PrivateDirectory(s.Leaf);
        // Retain only the empty result for a manual test, never the temporary access backup or profile.
        string label = $"Skydive-Prepared-{Guid.NewGuid():N}";
        string destination = Path.Combine(Path.GetTempPath(), label);
        Directory.Move(s.Leaf, destination);
        Recovery.PrivateDirectory(destination);
        Check(!Directory.EnumerateFileSystemEntries(destination).Any());
        Console.WriteLine("Retained empty test folder in TEMP under " + label);
    }

    private static void TestMissingStore()
    {
        TestRawAcls();
        Test("#69355 unknown access cannot be reported as already private", 1, f =>
        {
            var s = new PartialStore(f, extra: 0);
            Check(InheritedSetup.Assess(s.Home) == InheritedSetup.Eligibility.Unsupported);
            Check(!Directory.EnumerateFileSystemEntries(s.Backups).Any());
        });
        Test("#69355 read-only command recognises the exact inheritance pattern", 1,
            f => TestInheritedCommand(f, export: false));
        Test("#69355 protect only the empty account with two inherited Full Control grants", 1, f =>
        {
            var s = new PartialStore(f);
            var before = s.Parents.Select(PartialStore.Access).ToArray();
            var initial = PartialStore.Access(s.Leaf);
            var id = Inspect(s.Marker);
            var text = File.ReadAllBytes(s.Marker);
            Check(InheritedSetup.Matches(s.Home));
            Check(PartialStore.Access(s.Leaf) == initial && !Directory.EnumerateFileSystemEntries(s.Backups).Any());
            using var directory = NativeFiles.HoldDirectory(s.Leaf, false);
            var identity = NativeFiles.Inspect(directory);
            var result = InheritedSetup.Protect(s.Home, s.Backups, () => { });
            Check(result.Changed && result.BackupId != null);
            using var reopened = NativeFiles.HoldDirectory(s.Leaf, false);
            Check(NativeFiles.Inspect(reopened) == identity);
            var accessBackup = Path.Combine(s.Backups, result.BackupId!, "original-access.bin");
            var old = new DirectorySecurity();
            old.SetSecurityDescriptorBinaryForm(File.ReadAllBytes(accessBackup));
            Check(old.GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner) == initial);
            Check(Directory.GetFileSystemEntries(s.Leaf).Length == 0);
            Check(Inspect(s.Marker) == id && File.ReadAllBytes(s.Marker).SequenceEqual(text));
            Check(s.Parents.Select(PartialStore.Access).SequenceEqual(before));
            Check(PermissionReview.Inspect(s.Leaf, true).Length == 0);
            Recovery.PrivateDirectory(s.Leaf);
            Check(!InheritedSetup.Protect(s.Home, s.Backups, () => { }).Changed);
            Check(Directory.EnumerateDirectories(s.Backups).Count() == 1);
            Check(!InheritedSetup.Matches(s.Home));
            Check(InheritedSetup.Assess(s.Home) == InheritedSetup.Eligibility.AlreadyPrivate);
        });
        Test("#69355 profile with two extra Full Control accounts blocks ordinary preparation", 1, f =>
        {
            var s = new PartialStore(f);
            var before = PartialStore.Access(s.Leaf);
            var scan = StorageReview.Scan(s.Home, null);
            Check(scan.Messages.Any(m => m.Contains("Windows profile") && m.Contains("2 additional identities")));
            Check(scan.Messages.Any(m => m.Contains("account folder.") && m.Contains("Inherited Allow") &&
                                         m.Contains("2 additional identities")));
            Check(scan.Messages.Any(m => m.Contains("#69355")));
            Refuses(() => SetupRecovery.Prepare(s.Home, s.Backups, () => { }));
            Check(PartialStore.Access(s.Leaf) == before && !File.Exists(s.Database));
        });

        Test("#69355 canvas only with no account directory is left intact", 1, f =>
        {
            var s = new PartialStore(f, extra: 0, account: false);
            var id = Inspect(s.Marker);
            var scan = StorageReview.Scan(s.Home, null);
            Check(scan.Messages.Any(m => m.Contains("#69355")));
            Refuses(() => SetupRecovery.Prepare(s.Home, s.Backups, () => { }));
            Check(Inspect(s.Marker) == id && !Directory.Exists(s.Leaf));
            Check(!InheritedSetup.Matches(s.Home));
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(!Directory.Exists(s.Leaf));
        });

        foreach (string file in new[] { "primary.sqlite3", "primary.sqlite3-wal", "primary.sqlite3-shm",
                                          "primary.sqlite3-journal", "unexpected.txt" })
            Test($"#69355 refuses existing {file}", 1, f =>
            {
                var s = new PartialStore(f);
                string p = Path.Combine(s.Leaf, file);
                File.WriteAllText(p, "control");
                var before = PartialStore.Access(s.Leaf);
                var fileId = Inspect(p);
                Check(!InheritedSetup.Matches(s.Home));
                Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
                Check(PartialStore.Access(s.Leaf) == before && Inspect(p) == fileId && File.ReadAllText(p) == "control");
            });

        Test("#69355 no inherited Full Control is not an automatic diagnosis", 1, f =>
        {
            var s = new PartialStore(f, extra: 0);
            var before = PartialStore.Access(s.Leaf);
            Check(!InheritedSetup.Matches(s.Home));
            Check(!SetupRecovery.Prepare(s.Home, s.Backups, () => { }).Changed);
            Check(PartialStore.Access(s.Leaf) == before && !File.Exists(s.Database));
        });
        Test("#69355 one matching inherited account also qualifies", 1, f =>
        {
            var s = new PartialStore(f, extra: 1);
            var parents = s.Parents.Select(PartialStore.Access).ToArray();
            Check(InheritedSetup.Matches(s.Home));
            Check(InheritedSetup.Protect(s.Home, s.Backups, () => { }).Changed);
            Recovery.PrivateDirectory(s.Leaf);
            Check(parents.SequenceEqual(s.Parents.Select(PartialStore.Access)));
            Check(!Directory.EnumerateFileSystemEntries(s.Leaf).Any());
        });
        Test("#69355 refuses interrupted inheritance even when the leaf grants match", 1, f =>
        {
            var s = new PartialStore(f);
            var middle = new DirectoryInfo(s.Tree);
            var rules = middle.GetAccessControl();
            rules.SetAccessRuleProtection(true, true);
            middle.SetAccessControl(rules);
            Check(PermissionReview.Inspect(s.Leaf, true).Single().Contains("2 additional identities"));
            var before = PartialStore.Access(s.Leaf);
            Check(!InheritedSetup.Matches(s.Home));
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(before == PartialStore.Access(s.Leaf) && !Directory.EnumerateFileSystemEntries(s.Backups).Any());
        });
        Test("#69355 preserves an empty subfolder inside the account", 1, f =>
        {
            var s = new PartialStore(f);
            var nested = Directory.CreateDirectory(Path.Combine(s.Leaf, "nested")).FullName;
            var before = PartialStore.Access(s.Leaf);
            var childBefore = PartialStore.Access(nested);
            Check(!InheritedSetup.Matches(s.Home));
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(before == PartialStore.Access(s.Leaf) && childBefore == PartialStore.Access(nested));
            Check(!Directory.EnumerateFileSystemEntries(s.Backups).Any());
        });
        Test("#69355 refuses to store a descriptor in a non-private backup folder", 1, f =>
        {
            var s = new PartialStore(f);
            var backup = new DirectoryInfo(s.Backups);
            var rules = backup.GetAccessControl();
            rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-21-1-2-3-3103"),
                FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            backup.SetAccessControl(rules);
            var before = PartialStore.Access(s.Leaf);
            Check(InheritedSetup.Matches(s.Home));
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(before == PartialStore.Access(s.Leaf) && !backup.EnumerateFileSystemInfos().Any());
        });

        Test("#69355 does not touch explicitly configured rights", 1, f =>
        {
            var s = new PartialStore(f);
            var leaf = new DirectoryInfo(s.Leaf);
            var security = leaf.GetAccessControl();
            security.SetAccessRuleProtection(true, true);
            leaf.SetAccessControl(security);
            var before = PartialStore.Access(s.Leaf);
            Check(!InheritedSetup.Matches(s.Home));
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(PartialStore.Access(s.Leaf) == before);
        });

        Test("#69355 refuses an unrelated Deny rule", 1, f =>
        {
            var s = new PartialStore(f);
            var leaf = new DirectoryInfo(s.Leaf);
            var security = leaf.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-21-1-2-3-3022"),
                FileSystemRights.Write, AccessControlType.Deny));
            leaf.SetAccessControl(security);
            var before = PartialStore.Access(s.Leaf);
            Check(!InheritedSetup.Matches(s.Home));
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(PartialStore.Access(s.Leaf) == before);
        });

        Test("#69355 refuses an account appearing during preparation", 1, f =>
        {
            var s = new PartialStore(f);
            var before = PartialStore.Access(s.Leaf);
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { },
                () => Directory.CreateDirectory(Path.Combine(s.Profile, new string('c', 64)))));
            Check(Directory.GetDirectories(s.Profile).Length == 3);
            Check(PartialStore.Access(s.Leaf) == before);
        });
        Test("#69355 refuses a file created during preparation", 1, f =>
        {
            var s = new PartialStore(f);
            var before = PartialStore.Access(s.Leaf);
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { },
                () => File.WriteAllText(s.Database, "appeared")));
            Check(PartialStore.Access(s.Leaf) == before && File.ReadAllText(s.Database) == "appeared");
        });
        Test("#69355 stops on an altered access backup", 1, f =>
        {
            var s = new PartialStore(f);
            var before = PartialStore.Access(s.Leaf);
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { },
                () => File.WriteAllText(Directory.GetFiles(s.Backups, "*.bin", SearchOption.AllDirectories).Single(), "changed")));
            Check(PartialStore.Access(s.Leaf) == before);
        });
        Test("#69355 refuses a linked access backup even when its bytes are unchanged", 1, f =>
        {
            var s = new PartialStore(f);
            var before = PartialStore.Access(s.Leaf);
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }, () =>
                NativeFiles.LinkForTest(f.Alias, Directory.GetFiles(s.Backups, "*.bin", SearchOption.AllDirectories).Single())));
            Check(Inspect(f.Alias).Links == 2 && PartialStore.Access(s.Leaf) == before);
        });
        Test("#69355 stops if Skydive starts before commit", 1, f =>
        {
            var s = new PartialStore(f);
            var before = PartialStore.Access(s.Leaf);
            int calls = 0;
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () =>
            {
                if (++calls == 3) throw new IOException("Process started");
            }));
            Check(calls == 3 && PartialStore.Access(s.Leaf) == before);
        });
        Test("#69355 mixed unrelated rights are preserved", 1, f =>
        {
            var s = new PartialStore(f);
            var folder = new DirectoryInfo(s.Home);
            var acl = folder.GetAccessControl();
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-21-1-2-3-1102"),
                FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            folder.SetAccessControl(acl);
            string before = PartialStore.Access(s.Leaf);
            Check(!InheritedSetup.Matches(s.Home));
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(PartialStore.Access(s.Leaf) == before);
        });
        Test("#69355 refuses a changed parent during approval", 1, f =>
        {
            var s = new PartialStore(f);
            var before = PartialStore.Access(s.Leaf);
            string? afterParentUpdate = null;
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }, () =>
            {
                var folder = new DirectoryInfo(s.Profile);
                var acl = folder.GetAccessControl();
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-21-1-2-3-1102"),
                    FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                folder.SetAccessControl(acl);
                // Windows may update the automatic-inheritance flag on descendants, even
                // for a rule on this folder alone. Record the actual state after that change.
                afterParentUpdate = PartialStore.Access(s.Leaf);
            }));
            var current = PartialStore.Access(s.Leaf);
            Check(afterParentUpdate != null && current == afterParentUpdate);
            Check(current.Replace("D:AI", "D:") == before.Replace("D:AI", "D:"));
            Check(!new DirectoryInfo(s.Leaf).GetAccessControl().AreAccessRulesProtected);
        });
        Test("#69355 existing account gets no repair after database creation", 1, f =>
        {
            var s = new PartialStore(f);
            Check(InheritedSetup.Protect(s.Home, s.Backups, () => { }).Changed);
            File.Copy(f.Db, s.Database);
            var info = Inspect(s.Database);
            var access = PartialStore.Access(s.Leaf);
            var scan = StorageReview.Scan(s.Home, null);
            Check(scan.OuterWarning && !scan.AccountWarning && !scan.EmptyAccount && scan.Store == s.Leaf);
            Refuses(() => InheritedSetup.Protect(s.Home, s.Backups, () => { }));
            Check(Inspect(s.Database) == info && access == PartialStore.Access(s.Leaf));
        });
    }
}
