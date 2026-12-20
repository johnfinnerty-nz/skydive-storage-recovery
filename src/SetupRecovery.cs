using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

// Recovery for an incomplete first launch. An existing store, even an empty DB file,
// is outside this operation. Preserve the old empty directory and every parent.
internal static class SetupRecovery
{
    internal sealed record Result(bool Changed, string? BackupId);
    internal sealed class Refusal(string reason) : IOException(reason);
    internal sealed record Candidate(string Directory, string Access, DateTime Created, bool Flagged);

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new Refusal(reason);
    }

    private static DirectorySecurity CheckDirectory(string path, SecurityIdentifier me)
    {
        Recovery.CheckPath(path);
        var acl = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        Require(me.Equals(acl.GetOwner(typeof(SecurityIdentifier))), "Unexpected directory owner. No setup repair.");
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            Require(rule.AccessControlType == AccessControlType.Allow,
                "A directory contains a Deny rule. Leave existing policy in place.");
        return acl;
    }

    private static string OnlyChild(string directory)
    {
        var items = Directory.EnumerateFileSystemEntries(directory).Take(2).ToArray();
        Require(items.Length == 1 && Directory.Exists(items[0]), "Expected exactly one setup folder.");
        return items[0];
    }

    private static bool Id(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);

    private static Candidate Locate(string home, SecurityIdentifier me)
    {
        string codex = Path.Combine(home, ".codex");
        Recovery.CheckPath(home);
        Recovery.CheckPath(codex);
        Require(PermissionReview.Inspect(home).Length == 0 && PermissionReview.Inspect(codex).Length == 0,
            "A parent outside Skydive needs review. Profile and .codex permissions must remain untouched.");
        return LocateEmptyAccount(home, me);
    }

    // Both setup modes require exactly one empty account. Their parent ACL checks differ.
    internal static Candidate LocateEmptyAccount(string home, SecurityIdentifier me)
    {
        string codex = Path.Combine(home, ".codex");
        Recovery.CheckPath(home);
        Recovery.CheckPath(codex);
        string tree = Path.Combine(codex, "skydive");
        CheckDirectory(tree, me);
        string tasks = OnlyChild(tree);
        Require(Path.GetFileName(tasks) == "tasks", "Unexpected Skydive storage layout.");
        CheckDirectory(tasks, me);
        string profile = OnlyChild(tasks);
        const string prefix = "com.openai.skydive.";
        var name = Path.GetFileName(profile);
        Require(name.StartsWith(prefix, StringComparison.Ordinal) && Id(name[prefix.Length..]),
            "Unexpected Skydive profile.");
        CheckDirectory(profile, me);
        string? account = null;
        foreach (var entry in Directory.EnumerateFileSystemEntries(profile))
        {
            string child = Path.GetFileName(entry);
            Recovery.CheckPath(entry);
            Require(Directory.Exists(entry), "Unexpected profile file.");
            if (child == "Canvases")
            {
                foreach (var item in Directory.EnumerateFileSystemEntries(entry))
                {
                    Recovery.CheckPath(item);
                    Require(Path.GetFileName(item) == "windows.json" && File.Exists(item),
                        "Unexpected canvas contents. No setup repair.");
                }
            }
            else
            {
                Require(Id(child) && account == null, "Ambiguous account folders.");
                account = entry;
            }
        }
        if (account == null) throw new Refusal("There is no account folder. Let Skydive create it.");
        var access = CheckDirectory(account, me);
        Require(!Directory.EnumerateFileSystemEntries(account).Any(),
            "The account folder contains data. Setup repair is only for an empty folder.");
        return new(account, access.GetSecurityDescriptorSddlForm(AccessControlSections.Access),
            Directory.GetCreationTimeUtc(account), PermissionReview.Inspect(account, true).Length > 0);
    }

    internal static Result Prepare(string home, string backupRoot, Action checkIdle,
        Action? beforeCommit = null, Action? afterMove = null)
    {
        checkIdle();
        using var identity = WindowsIdentity.GetCurrent();
        var me = identity.User ?? throw new Refusal("Cannot verify the current user.");
        var candidate = Locate(home, me);
        if (!candidate.Flagged) return new(false, null);
        Recovery.PrivateDirectory(backupRoot);
        Require(string.Equals(Path.GetPathRoot(home), Path.GetPathRoot(backupRoot), StringComparison.OrdinalIgnoreCase),
            "Backup must be on the same local volume.");
        string id = Guid.NewGuid().ToString("N");
        string work = Path.Combine(backupRoot, id);
        string old = Path.Combine(work, "original");
        string replacement = Path.Combine(work, "prepared");
        var acl = Program.PrivateDirectory(me);
        new DirectoryInfo(work).Create(acl);
        Recovery.PrivateDirectory(work);
        new DirectoryInfo(replacement).Create(acl);
        Recovery.PrivateDirectory(replacement);

        beforeCommit?.Invoke();
        checkIdle();
        Require(Locate(home, me) == candidate, "Account contents or permissions changed. Stopped.");
        Recovery.PrivateDirectory(work);
        Recovery.PrivateDirectory(replacement);
        Require(!Directory.EnumerateFileSystemEntries(replacement).Any(), "Staging folder changed. Stopped.");
        Directory.Move(candidate.Directory, old);
        bool installed = false;
        try
        {
            afterMove?.Invoke();
            Require(!Directory.EnumerateFileSystemEntries(old).Any(), "The account folder changed during preparation.");
            checkIdle();
            Directory.Move(replacement, candidate.Directory);
            installed = true;
            Recovery.PrivateDirectory(candidate.Directory);
            Require(!Locate(home, me).Flagged && !Directory.EnumerateFileSystemEntries(old).Any(),
                "The replacement needs review.");
            return new(true, id);
        }
        catch
        {
            // Roll back only while the destination is still absent. Never overwrite a new file or folder.
            if (!installed && !Path.Exists(candidate.Directory))
            {
                try { Directory.Move(old, candidate.Directory); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (Directory.Exists(old))
                throw new Refusal($"Setup changed during preparation. Keep Skydive closed. Inspect backup folder {id}.");
            throw;
        }
    }
}
