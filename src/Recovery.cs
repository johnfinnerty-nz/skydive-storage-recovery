using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using FileKey = (ulong FileId, uint Volume, uint Links);

namespace SkydiveRecovery;

internal enum Outcome { SingleLink, MultipleLinks, Repaired }

internal static class Recovery
{
    private const string Name = "primary.sqlite3";
    private const AccessControlSections Sections = AccessControlSections.Owner | AccessControlSections.Access;
    private sealed class Refusal(string reason) : IOException(reason);

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new Refusal(reason);
    }

    internal static void CheckPath(string path)
    {
        try
        {
            Require(Path.IsPathFullyQualified(path) && Path.GetPathRoot(path)?.Length == 3,
                "Expected an absolute path on a local drive.");
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            Require(drive.DriveType == DriveType.Fixed && drive.DriveFormat == "NTFS",
                "Recovery requires a fixed NTFS drive.");
            for (string? part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
                Require((File.GetAttributes(part) & FileAttributes.ReparsePoint) == 0,
                    "A redirected file or directory was found. Recovery stopped.");
        }
        catch (Refusal) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      SecurityException or ArgumentException or NotSupportedException)
        {
            throw new Refusal("A required path is missing or inaccessible.");
        }
    }

    internal static void RequirePrivate(FileSystemSecurity acl)
    {
        using var user = WindowsIdentity.GetCurrent();
        var me = user.User;
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToArray();
        Require(me != null && !me.Equals(system) && me.Equals(acl.GetOwner(typeof(SecurityIdentifier))) &&
            acl.AreAccessRulesProtected && rules.Length == 2 &&
            rules.Any(rule => me.Equals(rule.IdentityReference)) &&
            rules.Any(rule => system.Equals(rule.IdentityReference)) &&
            rules.All(rule => !rule.IsInherited && rule.AccessControlType == AccessControlType.Allow &&
                              rule.FileSystemRights == FileSystemRights.FullControl &&
                              rule.PropagationFlags == PropagationFlags.None &&
                              (acl is not DirectorySecurity ||
                               rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit))),
            "The owner or permissions differ from the expected private Skydive storage layout.");
    }

    internal static DirectorySecurity PrivateDirectory(string path)
    {
        CheckPath(path);
        var acl = new DirectoryInfo(path).GetAccessControl(Sections);
        RequirePrivate(acl);
        return acl;
    }

    private static FileSecurity PrivateFile(string path)
    {
        CheckPath(path);
        const FileAttributes unsupported = FileAttributes.Directory | FileAttributes.ReadOnly |
            FileAttributes.Offline | FileAttributes.Encrypted | FileAttributes.SparseFile;
        Require((File.GetAttributes(path) & unsupported) == 0, "The database has unsupported file attributes.");
        var acl = new FileInfo(path).GetAccessControl(Sections);
        RequirePrivate(acl);
        return acl;
    }

    private static void OnlyPrimary(string directory)
    {
        var entries = Directory.EnumerateFileSystemEntries(directory).Take(2).ToArray();
        Require(entries.Length == 1 && Path.GetFileName(entries[0]) == Name,
            "Expected only primary.sqlite3. Leave all companion files in place and quit Skydive cleanly.");
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.None);

    private static void CopyPrivate(FileStream source, string path, FileSecurity security)
    {
        source.Position = 0;
        using var output = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write,
            FileShare.None, 81920, FileOptions.SequentialScan, security);
        source.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    private static FileKey Verify(string path, FileSecurity acl, byte[] hash, FileKey? expected = null)
    {
        using var input = Open(path);
        return VerifyOpen(input, path, acl, hash, expected);
    }

    private static FileKey VerifyOpen(FileStream input, string path, FileSecurity acl, byte[] hash,
        FileKey? expected = null)
    {
        Require(PrivateFile(path).GetSecurityDescriptorSddlForm(Sections) ==
                acl.GetSecurityDescriptorSddlForm(Sections), "File permissions changed during recovery.");
        var key = NativeFiles.Inspect(input.SafeFileHandle);
        Require((expected.HasValue ? key == expected.Value : key.Links == 1) &&
                SHA256.HashData(input).AsSpan().SequenceEqual(hash) &&
                NativeFiles.Inspect(input.SafeFileHandle) == key,
            "File identity, link count or contents changed during recovery.");
        return key;
    }

    internal static Outcome Run(string storeDirectory, string backupRoot, bool repair, Action checkIdle,
        Action? beforeCommit = null, Action<string>? verifiedBackup = null, FileKey? expectedPrimary = null)
    {
        bool replaced = false;
        try
        {
            checkIdle();
            var directoryAcl = PrivateDirectory(storeDirectory);
            OnlyPrimary(storeDirectory);
            string primary = Path.Combine(storeDirectory, Name);
            var acl = PrivateFile(primary);
            string work, backup, staged;
            FileKey original;
            byte[] digest;
            using (var source = Open(primary))
            {
                original = NativeFiles.Inspect(source.SafeFileHandle);
                Require(!expectedPrimary.HasValue || expectedPrimary.Value == original,
                    "The database changed after observation. No files were replaced.");
                Require(original.Links > 0, "The file has no stable directory entry.");
                if (original.Links == 1) return Outcome.SingleLink;
                if (!repair) return Outcome.MultipleLinks;

                PrivateDirectory(backupRoot);
                Require(string.Equals(Path.GetPathRoot(backupRoot), Path.GetPathRoot(storeDirectory),
                            StringComparison.OrdinalIgnoreCase) &&
                        !Path.GetFullPath(backupRoot).TrimEnd('\\').Equals(
                            Path.GetFullPath(storeDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase),
                    "Use a separate private backup directory on the same drive.");
                work = Path.Combine(backupRoot, Guid.NewGuid().ToString("N"));
                new DirectoryInfo(work).Create(directoryAcl);
                PrivateDirectory(work);
                backup = Path.Combine(work, Name);
                staged = Path.Combine(work, "replacement.sqlite3");
                digest = SHA256.HashData(source);
                CopyPrivate(source, backup, acl);
                CopyPrivate(source, staged, acl);
            }

            var saved = Verify(backup, acl, digest);
            var next = Verify(staged, acl, digest);
            Require(original.Volume == saved.Volume && original.Volume == next.Volume &&
                    saved.FileId != next.FileId && original.FileId != saved.FileId &&
                    original.FileId != next.FileId, "The private copies must be independent and on the same volume.");
            StoreCheck.Validate(backup);

            // Recheck after staging. A same-volume rename is atomic but is not a compare-and-swap.
            beforeCommit?.Invoke();
            PrivateDirectory(backupRoot);
            PrivateDirectory(work);
            // Hold all three files exclusively while rechecking them. Windows requires
            // releasing the destination before MoveFileEx replaces it, so keep the gap short.
            using (var savedFile = Open(backup))
            {
                using (var oldFile = Open(primary))
                using (var newFile = Open(staged))
                {
                    VerifyOpen(savedFile, backup, acl, digest, saved);
                    VerifyOpen(newFile, staged, acl, digest, next);
                    PrivateDirectory(storeDirectory);
                    VerifyOpen(oldFile, primary, acl, digest, original);
                    checkIdle();
                    OnlyPrimary(storeDirectory);
                    Require(NativeFiles.Inspect(oldFile.SafeFileHandle) == original,
                        "The database link count changed before replacement.");
                }
                NativeFiles.Replace(staged, primary);
                replaced = true;
            }

            OnlyPrimary(storeDirectory);
            Verify(primary, acl, digest, next);
            Verify(backup, acl, digest, saved);
            using (new FileStream(Path.Combine(work, "verified.ok"), FileMode.CreateNew,
                       FileAccess.Write, FileShare.None)) { }
            verifiedBackup?.Invoke(Path.GetFileName(work));
            return Outcome.Repaired;
        }
        catch (Exception) when (replaced)
        {
            throw new IOException("The replacement completed but verification failed. Keep the private backup and inspect before restarting.");
        }
        catch (Refusal) { throw; }
        catch (InvalidDataException)
        {
            throw new IOException("The private copy failed SQLite integrity or Skydive schema checks.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      SecurityException or ArgumentException or NotSupportedException or CryptographicException)
        {
            throw new IOException("Recovery stopped before replacement. Check file access, free space and running applications.");
        }
    }
}
