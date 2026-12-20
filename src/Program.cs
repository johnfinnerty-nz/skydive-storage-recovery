using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

internal static class Program
{
    private const string BackupFolder = "Skydive-Recovery";
    private const string PackagePrefix = "com.openai.skydive.";

    private static int Main(string[] args)
    {
        bool interactive = args.Length == 0 && !Console.IsInputRedirected;
        int result;
        try
        {
            result = Start(args, interactive);
        }
        catch (StopCheck stop)
        {
            Console.Error.WriteLine(stop.Message);
            result = 2;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Check incomplete. Leave all files in place and check local permissions and available space.");
            result = 2;
        }
        if (interactive)
        {
            Console.WriteLine("Press Enter to close.");
            Console.ReadLine();
        }
        return result;
    }

    private static int Start(string[] args, bool interactive)
    {
        if (args.Length > 1 || (args.Length == 1 && args[0] is not ("--check" or "--wait" or "--repair" or "--help")))
        {
            Console.Error.WriteLine("Use --check, --wait, --repair or --help.");
            return 2;
        }
        Console.WriteLine("Skydive storage recovery for Windows  |  Independent local utility");
        if (args is ["--help"])
        {
            Console.WriteLine("--check   Read link counts for the database and SQLite companion files.");
            Console.WriteLine("--wait    Watch for three stable single-link checks over about 30 seconds. Read only.");
            Console.WriteLine("--repair  Back up a closed, multiply linked store and give the main file its own copy.");
            Console.WriteLine("Close Skydive and all sync software first. Run as the ordinary Windows account.");
            return 0;
        }
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new StopCheck("This utility requires 64-bit Windows.");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home)) throw new StopCheck("Cannot identify the user profile.");
        string tasks = Path.Combine(home, ".codex", "skydive", "tasks");
        string store = Discover(tasks);
        string db = Path.Combine(store, "primary.sqlite3");
        var original = LinkWatch.Inspect(db);
        uint links = original.Links;
        Console.WriteLine($"Task database link count = {links}");
        bool companionLinked = false;
        foreach (var companion in CompanionLinks(store))
        {
            Console.WriteLine($"  {companion.Name}   links = {companion.Links}");
            companionLinked |= companion.Links > 1;
        }
        if (args is ["--wait"])
        {
            Console.WriteLine("Checking every half second for up to 30 seconds. No files will be changed.");
            var observed = Watch(store, tasks, 60, original);
            if (observed == WaitResult.Clear)
            {
                Console.WriteLine("Three stable checks. Try Retry in Skydive. No changes made.");
                return 0;
            }
            Console.WriteLine("Links persisted or changed. Check again with sync off. No changes made.");
            return 1;
        }
        if (companionLinked)
        {
            Console.WriteLine("A SQLite companion has an extra link. No changes made.");
            Console.WriteLine("Keep all files together. Quit sync and Skydive cleanly and check again.");
            return args is ["--repair"] ? 2 : 1;
        }
        if (links == 1)
        {
            Console.WriteLine("No extra database link detected. No changes made.");
            return 0;
        }
        if (links < 1) throw new StopCheck("Cannot verify the file link count.");
        Console.WriteLine("An extra file name can prevent Skydive from loading saved tasks.");
        Console.WriteLine("First quit file sync and check again. If the count falls to one, try Retry.");
        Console.WriteLine("Only separate links you recognise. Other names retain a copy of the private history.");
        bool requested = args is ["--repair"];
        if (interactive)
        {
            Console.WriteLine("Only repair after closing Skydive and sync apps. This makes a private backup");
            Console.WriteLine("and replaces the task database with a byte-identical independent copy.");
            Console.Write("Type REPAIR to proceed, or press Enter to leave everything unchanged. ");
            requested = Console.ReadLine() == "REPAIR";
        }
        if (!requested) return 1;
        CheckIdle();
        Console.WriteLine("Waiting three seconds for temporary links to clear before making a backup.");
        switch (Watch(store, tasks, 6, original))
        {
            case WaitResult.Clear:
                Console.WriteLine("Temporary link cleared. Try reopening Skydive. No changes made.");
                return 0;
            case WaitResult.Unstable:
                throw new StopCheck("The file links are changing. Check again when sync is idle. No changes made.");
        }
        CheckIdle();
        using var user = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            throw new StopCheck("Use a normal, non-elevated Windows session.");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) throw new StopCheck("Cannot identify local application data.");
        Recovery.CheckPath(local);
        var root = new DirectoryInfo(Path.Combine(local, BackupFolder));
        if (!root.Exists) root.Create(PrivateDirectory(user.User!));
        Console.WriteLine(@"Backups for this tool are under %LOCALAPPDATA%\Skydive-Recovery.");
        Outcome outcome;
        try
        {
            outcome = Recovery.Run(store, root.FullName, true, CheckIdle,
                verifiedBackup: id => Console.WriteLine($"Verified backup folder = {id}"),
                expectedPrimary: original);
        }
        catch (StopCheck) { throw; }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Repair could not be verified. Preserve the database and any backups.");
            Console.Error.WriteLine("Keep Skydive closed until you check the files.");
            if (ex is IOException && ex.InnerException == null && !ex.Message.Contains('\\') && !ex.Message.Contains('/'))
                Console.Error.WriteLine(ex.Message);
            return 2;
        }
        if (outcome == Outcome.SingleLink)
        {
            Console.WriteLine("The extra link cleared. No repair needed.");
            return 0;
        }
        if (outcome != Outcome.Repaired) throw new StopCheck("Repair was not completed.");
        Console.WriteLine("Verified independent backup and single-link database. Reopen Skydive with sync off.");
        return 0;
    }

    private static WaitResult Watch(string store, string tasks, int retries, (ulong, uint, uint) original)
    {
        try
        {
            return LinkWatch.Wait(store, retries, () => Thread.Sleep(500), () => Discover(tasks), original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StopCheck)
        {
            throw new StopCheck("The store changed or became unavailable. Check again. No changes made.");
        }
    }

    internal static IEnumerable<(string Name, uint Links)> CompanionLinks(string store)
    {
        foreach (var path in Directory.EnumerateFiles(store))
        {
            var name = Path.GetFileName(path).ToLowerInvariant();
            if (name is "primary.sqlite3-wal" or "primary.sqlite3-shm" or "primary.sqlite3-journal")
                yield return (name, LinkWatch.Inspect(path).Links);
        }
    }

    internal static string Discover(string root)
    {
        if (!Directory.Exists(root)) throw new StopCheck("No Skydive storage found in the default profile.");
        Recovery.CheckPath(root);
        var stores = new List<string>();
        foreach (string profile in Directory.EnumerateDirectories(root))
        {
            string name = Path.GetFileName(profile);
            if (!name.StartsWith(PackagePrefix, StringComparison.Ordinal)) continue;
            if (!IsId(name[PackagePrefix.Length..])) throw new StopCheck("Unexpected profile layout.");
            Recovery.CheckPath(profile);
            foreach (string directory in Directory.EnumerateDirectories(profile))
            {
                string child = Path.GetFileName(directory);
                if (child == "Canvases") continue;
                if (!IsId(child)) throw new StopCheck("Unexpected task storage layout.");
                Recovery.CheckPath(directory);
                stores.Add(directory);
            }
        }
        if (stores.Count != 1 || !File.Exists(Path.Combine(stores[0], "primary.sqlite3")))
            throw new StopCheck("Expected exactly one populated Skydive storage folder. No changes made.");
        return stores[0];
    }

    private static bool IsId(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);

    private static void CheckIdle()
    {
        foreach (string name in new[] { "Skydive", "GoogleDriveFS", "OneDrive", "Dropbox" })
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0)
                throw new StopCheck($"Quit {name} before attempting a repair.");
        }
    }

    internal static DirectorySecurity PrivateDirectory(SecurityIdentifier user)
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(user);
        foreach (var sid in new[] { user, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        return acl;
    }

    private sealed class StopCheck(string message) : Exception(message);
}
