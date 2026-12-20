using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace SkydiveRecovery;

// Specific to an empty account that inherited other accounts' Full Control from
// the Windows profile. No folder is moved and no parent is opened for modification.
internal static class InheritedSetup
{
    private const AccessControlSections Access = AccessControlSections.Access;
    private const AccessControlSections Sections = Access | AccessControlSections.Owner;
    private const InheritanceFlags Children = InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit;

    private sealed class HandleAccess(SafeFileHandle handle)
        : ObjectSecurity<FileSystemRights>(true, ResourceType.FileObject, handle, Sections)
    {
        internal void SetAccess(DirectorySecurity acl)
        {
            SetSecurityDescriptorBinaryForm(acl.GetSecurityDescriptorBinaryForm(), Access);
            Persist(handle, Access);
        }
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new SetupRecovery.Refusal(reason);
    }

    private static string Describe(DirectorySecurity acl) => acl.GetSecurityDescriptorSddlForm(Sections);

    internal static void ValidateRules(byte[] descriptor, int ruleCount)
    {
        var raw = new RawSecurityDescriptor(descriptor, 0);
        var dacl = raw.DiscretionaryAcl;
        if (dacl == null || dacl.Count == 0 || dacl.Count != ruleCount ||
            !raw.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent))
            throw new SetupRecovery.Refusal("Cannot account for all access rules. No permission change allowed.");
        foreach (GenericAce ace in dacl)
        {
            Require(ace is CommonAce { AceType: AceType.AccessAllowed, IsCallback: false, OpaqueLength: 0 },
                "Only plain Allow entries are supported. Other policies require manual review.");
        }
    }

    private static DirectorySecurity Read(SafeFileHandle handle)
    {
        byte[] bytes = NativeFiles.ReadOwnerAndAccess(handle);
        var acl = new DirectorySecurity();
        acl.SetSecurityDescriptorBinaryForm(bytes, Sections);
        ValidateRules(bytes, acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count);
        return acl;
    }

    // Match on SID only. No account-name lookups and no assumption that an SID is a person.
    private static HashSet<SecurityIdentifier> ExtraGrants(DirectorySecurity acl, SecurityIdentifier user,
        bool leaf, bool profile)
    {
        Require(user.Equals(acl.GetOwner(typeof(SecurityIdentifier))) && acl.AreAccessRulesCanonical,
            "Ownership or permissions require manual review.");
        bool userFull = false, systemFull = false;
        var extras = new HashSet<SecurityIdentifier>();
        foreach (FileSystemAccessRule entry in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            Require(entry.AccessControlType == AccessControlType.Allow, "A Deny rule requires manual review.");
            var sid = (SecurityIdentifier)entry.IdentityReference;
            bool full = entry.FileSystemRights == FileSystemRights.FullControl &&
                        entry.InheritanceFlags == Children && entry.PropagationFlags == PropagationFlags.None;
            bool system = sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
            bool admin = sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
            if (leaf) Require(entry.IsInherited && full, "The account folder contains unrelated or explicit rules.");
            if (sid.Equals(user)) userFull |= full;
            else if (system) systemFull |= full;
            else if (!admin && full)
            {
                Require(sid.IsAccountSid() && (profile || entry.IsInherited),
                    "An additional grant did not match the inherited account pattern.");
                extras.Add(sid);
            }
            else if (!admin)
            {
                const FileSystemRights allowed = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
                Require((entry.FileSystemRights & ~allowed) == 0, "Other write permissions require manual review.");
            }
        }
        Require(userFull && systemFull, "Current user and SYSTEM must already have inheritable Full Control.");
        return extras;
    }

    internal enum Eligibility { Unsupported, AlreadyPrivate, Eligible }

    internal static Eligibility Assess(string home)
    {
        // No write-access handles or backups for a diagnostic check.
        try
        {
            return Inspect(home, null, () => { }, null).Changed
                ? Eligibility.Eligible : Eligibility.AlreadyPrivate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                      System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return Eligibility.Unsupported;
        }
    }

    internal static bool Matches(string home) => Assess(home) == Eligibility.Eligible;

    internal static SetupRecovery.Result Protect(string home, string backupRoot, Action checkIdle,
        Action? beforeCommit = null) => Inspect(home, backupRoot, checkIdle, beforeCommit);

    private static SetupRecovery.Result Inspect(string home, string? backupRoot, Action checkIdle,
        Action? beforeCommit)
    {
        checkIdle();
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new SetupRecovery.Refusal("Cannot verify the Windows user.");
        var candidate = SetupRecovery.LocateEmptyAccount(home, user);
        string leaf = candidate.Directory;
        var dirs = new Stack<string>();
        for (string? p = leaf; p != null && p != home; p = Path.GetDirectoryName(p)) dirs.Push(p);
        Require(dirs.Count == 5 && Path.GetDirectoryName(dirs.Peek()) == home,
            "The account directory is outside the expected storage path.");
        dirs.Push(home);
        var handles = new List<SafeFileHandle>();
        try
        {
            foreach (string path in dirs)
                handles.Add(NativeFiles.HoldDirectory(path, backupRoot != null && path == leaf));
            var acls = handles.Select(Read).ToArray();
            if (!candidate.Flagged)
            {
                Recovery.RequirePrivate(acls[^1]);
                Recovery.PrivateDirectory(leaf);
                return new(false, null);
            }

            Require(!acls[^1].AreAccessRulesProtected, "This account already has explicit protection.");
            var expected = ExtraGrants(acls[0], user, false, true);
            Require(expected.Count > 0, "No qualifying inherited profile grant. Check ordinary setup instead.");
            for (int i = 1; i < acls.Length; i++)
                Require(expected.SetEquals(ExtraGrants(acls[i], user, i == acls.Length - 1, false)),
                    "The additional accounts differ along the storage path. No changes made.");

            if (backupRoot == null) return new(true, null);
            Recovery.PrivateDirectory(backupRoot);
            string id = Guid.NewGuid().ToString("N");
            string work = Path.Combine(backupRoot, id);
            var privateAcl = Program.PrivateDirectory(user);
            new DirectoryInfo(work).Create(privateAcl);
            Recovery.PrivateDirectory(work);
            string backup = Path.Combine(work, "original-access.bin");
            var original = acls[^1].GetSecurityDescriptorBinaryForm();
            using (var stream = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(original);
                stream.Flush(true);
            }
            beforeCommit?.Invoke();
            checkIdle();
            Recovery.PrivateDirectory(backupRoot);
            Recovery.PrivateDirectory(work);
            Recovery.CheckPath(backup);
            using var saved = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.None);
            Require(NativeFiles.Inspect(saved.SafeFileHandle).Links == 1 && saved.Length == original.Length,
                "Access backup could not be verified.");
            var bytes = new byte[original.Length];
            saved.ReadExactly(bytes);
            Require(bytes.SequenceEqual(original), "The access backup changed during inspection.");
            for (int i = 0; i < handles.Count; i++)
                Require(Describe(Read(handles[i])) == Describe(acls[i]),
                    "Permissions changed during inspection.");
            checkIdle();
            Require(SetupRecovery.LocateEmptyAccount(home, user) == candidate, "Account changed during inspection.");
            Require(!Directory.EnumerateFileSystemEntries(leaf).Any(), "The account folder is no longer empty.");
            try
            {
                new HandleAccess(handles[^1]).SetAccess(privateAcl);
                var updated = Read(handles[^1]);
                // Windows can retain auto-inheritance bookkeeping on a protected ACL.
                // Compare principals and actual rights rather than the serialized flags.
                Recovery.RequirePrivate(updated);
                Require(updated.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                    .All(rule => rule.InheritanceFlags == Children), "Expected inheritable private access.");
                Recovery.PrivateDirectory(leaf);
                Require(!Directory.EnumerateFileSystemEntries(leaf).Any(), "Concurrent change.");
                for (int i = 0; i < handles.Count - 1; i++)
                    Require(Describe(Read(handles[i])) == Describe(acls[i]),
                        "A parent changed during verification.");
            }
            catch
            {
                throw new SetupRecovery.Refusal($"Could not verify protection. Keep Skydive closed and review access backup {id}.");
            }
            return new(true, id);
        }
        finally
        {
            foreach (var handle in handles) handle.Dispose();
        }
    }
}
