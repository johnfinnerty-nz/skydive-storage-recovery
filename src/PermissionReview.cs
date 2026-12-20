using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

internal static class PermissionReview
{
    private enum Pattern { AccountModify, DeleteChild, ModifyAndDeleteChild, FullControl }
    [Flags] private enum Origin { Explicit = 1, Inherited = 2 }

    internal static string[] Inspect(string directory, bool accountFolder = false)
    {
        Recovery.CheckPath(directory);
        using var identity = WindowsIdentity.GetCurrent();
        var current = identity.User ?? throw new IOException("Cannot identify the current Windows user.");
        var acl = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Access);
        return Evaluate(acl, current, accountFolder);
    }

    // Report individual Allow patterns. Effective access also depends on group membership and Deny rules.
    internal static string[] Evaluate(DirectorySecurity acl, SecurityIdentifier current, bool accountFolder = false)
    {
        var findings = new Dictionary<SecurityIdentifier, (Pattern Kind, Origin Source)>();
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow ||
                (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;

            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (sid.Equals(current) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) continue;

            var rights = rule.FileSystemRights;
            bool modify = (rights & FileSystemRights.Modify) == FileSystemRights.Modify;
            bool deleteChild = (rights & FileSystemRights.DeleteSubdirectoriesAndFiles) != 0;
            if (!deleteChild && !(accountFolder && modify)) continue;
            var kind = (rights & FileSystemRights.FullControl) == FileSystemRights.FullControl
                ? Pattern.FullControl
                : !deleteChild ? Pattern.AccountModify
                : modify ? Pattern.ModifyAndDeleteChild : Pattern.DeleteChild;
            var source = rule.IsInherited ? Origin.Inherited : Origin.Explicit;

            // Full Control already includes Delete Child. Count each identity once per directory.
            if (findings.TryGetValue(sid, out var previous))
            {
                if (previous.Kind > kind) continue;
                if (previous.Kind == kind) source |= previous.Source;
            }
            findings[sid] = (kind, source);
        }

        return findings.Values.GroupBy(item => item)
            .OrderByDescending(group => group.Key.Kind).ThenBy(group => group.Key.Source)
            .Select(group => Describe(group.Key.Kind, group.Key.Source, group.Count())).ToArray();
    }

    private static string Describe(Pattern kind, Origin source, int count)
    {
        string origin = source switch
        {
            Origin.Explicit => "Explicit",
            Origin.Inherited => "Inherited",
            _ => "Explicit and inherited"
        };
        string rights = kind switch
        {
            Pattern.FullControl => "Full Control (#69306 pattern)",
            Pattern.ModifyAndDeleteChild => "Modify plus Delete Child (#69243 pattern)",
            Pattern.AccountModify => "Modify on the account folder (local test observation)",
            _ => "Delete Child (one right discussed in #69243)"
        };
        string who = count == 1 ? "1 additional identity" : $"{count} additional identities";
        return $"{origin} Allow rules include {rights} for {who}.";
    }
}
