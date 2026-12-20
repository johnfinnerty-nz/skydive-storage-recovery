using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;

namespace SkydiveRecovery;

internal static partial class Tests
{
    private static void TestReportedCases(bool verbose)
    {
        var modifyPlus = FileSystemRights.Modify | FileSystemRights.DeleteSubdirectoriesAndFiles;
        foreach (var (label, grant, missing) in new (string, FileSystemRights?, bool)[]
        {
            ("#69243", modifyPlus, false),
            ("#69306", FileSystemRights.FullControl, false),
            ("Modify", FileSystemRights.Modify, false),
            ("Modify before initialisation", FileSystemRights.Modify, true),
            ("#69355", null, true),
            ("#69355 plus Full Control", FileSystemRights.FullControl, true),
            ("#69243 before initialisation", modifyPlus, true)
        })
        {
            Test(label + " check, repair and recheck", 1, f =>
            {
                var home = new DirectoryInfo(Path.Combine(f.Backups, "disposable"));
                var local = Path.Combine(f.Backups, "local");
                using var user = WindowsIdentity.GetCurrent();
                var normal = Program.PrivateDirectory(user.User!);
                // A synthetic SID lets Windows propagate the rule without adding any account.
                var extra = new SecurityIdentifier("S-1-5-21-1-2-3-1002");
                var acl = Program.PrivateDirectory(user.User!);
                if (grant.HasValue)
                    acl.AddAccessRule(new FileSystemAccessRule(extra, grant.Value,
                        InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit,
                        PropagationFlags.None, AccessControlType.Allow));
                home.Create(acl);
                string profile = Path.Combine(home.FullName, ".codex", "skydive", "tasks",
                    "com.openai.skydive." + new string('a', 64));
                var canvases = Directory.CreateDirectory(Path.Combine(profile, "Canvases"));
                File.WriteAllText(Path.Combine(canvases.FullName, "windows.json"), "{}");
                var store = Directory.CreateDirectory(Path.Combine(profile, new string('b', 64)));
                var db = Path.Combine(store.FullName, "primary.sqlite3");
                if (!missing) File.Copy(f.Db, db);

                (int Code, string Text) Invoke(string mode)
                {
                    var sink = new StringWriter();
                    var stdout = Console.Out;
                    try
                    {
                        Console.SetOut(sink);
                        int code = Program.RunForProfile([mode], false, home.FullName, null, local);
                        return (code, sink.ToString());
                    }
                    finally { Console.SetOut(stdout); }
                }

                string[] Snapshot() => Directory.EnumerateFileSystemEntries(f.Backups, "*", SearchOption.AllDirectories)
                    .OrderBy(p => p).Select(p =>
                    {
                        var info = new FileInfo(p);
                        string extraInfo = info.Exists
                            ? Inspect(p).ToString() + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) : "";
                        FileSystemSecurity security = info.Exists ? info.GetAccessControl() : new DirectoryInfo(p).GetAccessControl();
                        return p + security.GetSecurityDescriptorSddlForm(AccessControlSections.Access) + extraInfo;
                    }).ToArray();

                var initial = Snapshot();
                var before = Invoke("--check");
                var attempt = Invoke("--repair");
                var after = Invoke("--check");
                Check(initial.SequenceEqual(Snapshot()));
                Check(before == after && after.Code == (missing ? 2 : 1));
                Check(attempt.Code == (missing ? 2 : 1));
                if (!missing) Check(attempt.Text.Contains("Review findings remain"));
                Check(!Directory.Exists(local) && !before.Text.Contains(extra.Value));
                Check(before.Text.Contains(label.Split(' ')[0]));
                if (missing)
                    Check(!File.Exists(db) && before.Text.Contains("#69355"));
                if (grant == FileSystemRights.Modify)
                {
                    Check(before.Text.Contains("Inherited Allow") && before.Text.Contains("Modify on the account folder"));
                    Check(!before.Text.Contains("#69243") && !before.Text.Contains("#69306"));
                    Check(before.Text.Split("Review: ").Length == 2);
                }
                else if (grant.HasValue)
                    Check(before.Text.Contains("Explicit Allow") && before.Text.Contains("Inherited Allow") &&
                        before.Text.Contains(grant == FileSystemRights.FullControl ? "#69306" : "#69243"));

                // Positive control only. The tool itself must leave these conditions alone.
                if (grant.HasValue) home.SetAccessControl(normal);
                if (missing) File.Copy(f.Db, db);
                var corrected = Invoke("--check");
                if (verbose)
                    Console.WriteLine($"{label}   check={before.Code}   repair={attempt.Code}   recheck={after.Code}   unchanged=yes   control={corrected.Code}");
                Check(corrected.Code == 0 && !corrected.Text.Contains("Review:"));
            });
        }
    }
}
