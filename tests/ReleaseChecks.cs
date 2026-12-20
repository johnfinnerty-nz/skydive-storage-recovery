using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

internal static partial class Tests
{
    private static void ReleaseChecks()
    {
        Test("long Unicode paths preserve the database, the other name and the backup", 1, f =>
        {
            using var user = WindowsIdentity.GetCurrent();
            var acl = Program.PrivateDirectory(user.User!);
            var parent = Path.Combine(f.Backups, "Māori #1 & 中文 100%", new string('a', 95), new string('b', 95));
            Directory.CreateDirectory(parent);
            var store = Path.Combine(parent, "store");
            var backups = Path.Combine(parent, "backups");
            new DirectoryInfo(store).Create(acl);
            new DirectoryInfo(backups).Create(acl);
            string primary = Path.Combine(store, "primary.sqlite3");
            string other = Path.Combine(parent, "other");
            Check(primary.Length > 260);
            var bytes = File.ReadAllBytes(f.Db);
            File.Move(f.Db, primary);
            NativeFiles.LinkForTest(other, primary);
            var initial = Inspect(primary);
            Check(initial.Links == 2 && Inspect(other) == initial);
            Check(Recovery.Run(store, backups, true, () => { }) == Outcome.Repaired);
            var backup = Path.Combine(Directory.GetDirectories(backups).Single(), "primary.sqlite3");
            foreach (string path in new[] { other, primary, backup })
            {
                Check(Inspect(path).Links == 1 && File.ReadAllBytes(path).SequenceEqual(bytes));
                StoreCheck.Validate(path);
            }
            Check(Inspect(other).FileId == initial.FileId && Inspect(primary).FileId != initial.FileId);
        });

        Test("directory-only access cannot count as private for child files", 1, f =>
        {
            var s = new PartialStore(f, extra: 0);
            using var current = WindowsIdentity.GetCurrent();
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            foreach (var who in new[] { current.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                acl.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, AccessControlType.Allow));
            new DirectoryInfo(s.Leaf).SetAccessControl(acl);
            string initial = PartialStore.Access(s.Leaf);
            Check(InheritedSetup.Assess(s.Home) == InheritedSetup.Eligibility.Unsupported);
            Refuses(() => Recovery.PrivateDirectory(s.Leaf));
            Check(initial == PartialStore.Access(s.Leaf));
        });

        Test("ordinary setup rejects a nonstandard rule without moving the empty folder", 1, f =>
        {
            var s = new PartialStore(f, extra: 0);
            var leaf = new DirectoryInfo(s.Leaf);
            var acl = leaf.GetAccessControl();
            acl.SetAccessRuleProtection(true, true);
            var other = new SecurityIdentifier("S-1-5-21-1-2-3-1310");
            acl.AddAccessRule(new FileSystemAccessRule(other, FileSystemRights.FullControl, AccessControlType.Allow));
            var raw = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
            var rules = raw.DiscretionaryAcl!;
            rules.InsertAce(rules.Count, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
                (int)FileSystemRights.ReadAttributes, new SecurityIdentifier("S-1-5-21-1-2-3-1311"), true, null));
            var bytes = new byte[raw.BinaryLength];
            raw.GetBinaryForm(bytes, 0);
            acl.SetSecurityDescriptorBinaryForm(bytes, AccessControlSections.Access);
            leaf.SetAccessControl(acl);
            using (var handle = NativeFiles.HoldDirectory(s.Leaf, false))
            {
                var actual = new RawSecurityDescriptor(NativeFiles.ReadOwnerAndAccess(handle), 0);
                Check(actual.DiscretionaryAcl!.Cast<GenericAce>().Any(a => a.AceType == AceType.AccessAllowedCallback));
            }
            Check(PermissionReview.Inspect(s.Leaf, true).Length > 0);
            var initial = PartialStore.Access(s.Leaf);
            Refuses(() => SetupRecovery.Prepare(s.Home, s.Backups, () => { }));
            Check(initial == PartialStore.Access(s.Leaf) && !Directory.EnumerateFileSystemEntries(s.Backups).Any());
        });
    }
}
