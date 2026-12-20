namespace SkydiveRecovery;

// Labels in the report are fixed. Never include paths, account names or filesystem exceptions.
internal sealed class StorageReview
{
    private const string Prefix = "com.openai.skydive.";
    private readonly List<string> messages = new();
    private readonly Func<string, bool, string[]>? permissions;
    private int checkedFolders;
    private bool permissionWarning;
    private string step = "Windows profile";

    internal string? Store { get; private set; }
    internal bool Incomplete { get; private set; }
    internal bool HasWarnings => permissionWarning || CustomHome;
    internal bool CustomHome { get; private set; }
    internal bool MissingAccount { get; private set; }
    internal bool EmptyAccount { get; private set; }
    internal bool AccountWarning { get; private set; }
    internal bool OuterWarning { get; private set; }
    internal bool PermissionReadFailed { get; private set; }
    internal IReadOnlyList<string> Messages => messages;

    private StorageReview(Func<string, bool, string[]>? permissions) => this.permissions = permissions;

    internal static StorageReview Scan(string home, string? configuredHome,
        Func<string, string[]>? inspect = null)
    {
        var result = new StorageReview(inspect == null ? PermissionReview.Inspect : (path, _) => inspect(path));
        string codex = Path.Combine(home, ".codex");
        if (UsesCustomHome(codex, configuredHome))
        {
            result.CustomHome = true;
            result.messages.Add("Review: CODEX_HOME differs from the default in this process. Only the default location was checked.");
            result.messages.Add("Confirm which location the app uses before troubleshooting. No alternate paths were opened.");
        }
        result.Trace(() =>
        {
            if (!result.DirectoryReady(home, "Windows profile", outer: true)) return;
            if (!result.DirectoryReady(codex, ".codex", outer: true)) return;
            string app = Path.Combine(codex, "skydive");
            if (!result.DirectoryReady(app, "Skydive folder")) return;
            result.ScanTasks(Path.Combine(app, "tasks"));
        });
        if (result.permissionWarning)
            result.messages.Add("These Allow entries are possible clues. They do not establish effective access or a cause. Review them with your administrator before changing anything.");
        else if (result.checkedFolders > 0)
        {
            string noun = result.checkedFolders == 1 ? "folder" : "folders";
            result.messages.Add($"No matching permission warnings on {result.checkedFolders} inspected {noun}.");
        }
        return result;
    }

    private static bool UsesCustomHome(string standard, string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return false;
        if (!Path.IsPathFullyQualified(configured)) return true;
        try
        {
            return !Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured))
                .Equals(standard, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException || ReadError(e)) { return true; }
    }

    // Lightweight repeat of the same directory checks while waiting for file links to clear.
    internal static string Locate(string root)
    {
        var scan = new StorageReview(null);
        scan.Trace(() => scan.ScanTasks(root));
        return scan.Store ?? throw new IOException(scan.messages.LastOrDefault() ?? "Storage is unavailable.");
    }

    private static bool ReadError(Exception e) =>
        e is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException;

    private void Trace(Action walk)
    {
        try { walk(); }
        catch (Exception e) when (ReadError(e))
        {
            Stop($"Cannot inspect {step}. Access may be restricted or the path may have changed.");
        }
    }

    private bool Stop(string reason)
    {
        Incomplete = true;
        messages.Add(reason);
        return false;
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private bool DirectoryReady(string path, string label, bool accountFolder = false, bool outer = false)
    {
        step = label;
        var flags = Attributes(path);
        if (flags == null)
            return Stop($"Missing {label}. Setup may not have reached this location yet. Check the active profile.");
        if (flags.Value.HasFlag(FileAttributes.ReparsePoint))
            return Stop($"Redirected {label} (junction, symbolic link or other reparse point). Stopped before following it. See #69243.");
        if (!flags.Value.HasFlag(FileAttributes.Directory))
            return Stop($"Expected a directory at {label}. No changes made.");
        Recovery.CheckPath(path);
        if (permissions == null) return true;
        try
        {
            var findings = permissions(path, accountFolder);
            checkedFolders++;
            foreach (string notice in findings)
            {
                permissionWarning = true;
                AccountWarning |= accountFolder;
                OuterWarning |= outer;
                messages.Add($"Review: {label}. {notice}");
            }
        }
        catch (Exception e) when (ReadError(e))
        {
            PermissionReadFailed = true;
            Stop($"Could not read permissions on {label}. Permission review is incomplete.");
        }
        return true;
    }

    private static bool IsId(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);

    private void ScanTasks(string root)
    {
        if (!DirectoryReady(root, "tasks folder")) return;
        var profiles = Directory.EnumerateDirectories(root)
            .Where(p => Path.GetFileName(p).StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (profiles.Length == 0) { Stop("Tasks folder exists but no Skydive profile folder was found."); return; }
        if (profiles.Length > 1) { Stop("Expected exactly one Skydive profile. No profile was selected."); return; }
        string profile = profiles[0];
        if (!IsId(Path.GetFileName(profile)[Prefix.Length..])) { Stop("Unexpected profile layout."); return; }
        if (!DirectoryReady(profile, "Skydive profile folder")) return;
        var stores = Directory.EnumerateDirectories(profile)
            .Where(d => !Path.GetFileName(d).Equals("Canvases", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (stores.Length > 1) { Stop("Expected exactly one account folder. No account was selected."); return; }
        if (stores.Length == 0)
        {
            MissingDatabase(profile, null);
            return;
        }
        string store = stores[0];
        if (!IsId(Path.GetFileName(store))) { Stop("Unexpected account folder layout."); return; }
        if (!DirectoryReady(store, "account folder", accountFolder: true)) return;
        step = "primary.sqlite3";
        string primary = Path.Combine(store, step);
        var flags = Attributes(primary);
        if (flags == null) { MissingDatabase(profile, store); return; }
        if (flags.Value.HasFlag(FileAttributes.ReparsePoint))
        {
            Stop("Redirected primary.sqlite3. The target was not opened.");
            return;
        }
        if (flags.Value.HasFlag(FileAttributes.Directory))
        {
            Stop("A directory occupies the primary.sqlite3 path.");
            return;
        }
        if (new FileInfo(primary).Length == 0)
        {
            Stop("primary.sqlite3 exists but is empty. Check again after setup. Do not reset the folder.");
            return;
        }
        Store = store;
    }

    private void MissingDatabase(string profile, string? store)
    {
        MissingAccount = store == null;
        Stop(store == null
            ? "Skydive profile exists but no account folder was found. Task storage may not be initialised."
            : "Account folder exists but primary.sqlite3 is missing. Task storage may not be initialised.");
        if (store != null)
        {
            var files = Directory.EnumerateFileSystemEntries(store);
            if (files.Any(p => Path.GetFileName(p).ToLowerInvariant() is
                "primary.sqlite3-shm" or "primary.sqlite3-wal" or "primary.sqlite3-journal"))
                messages.Add("SQLite companion files remain without the primary. Preserve the entire folder.");
            else if (files.Any())
                messages.Add("There are other entries in the account folder. Preserve the entire folder.");
            else EmptyAccount = true;
        }
        step = "canvas metadata";
        string canvas = Path.Combine(profile, "Canvases");
        var dir = Attributes(canvas);
        if (dir is null) return;
        if (dir.Value.HasFlag(FileAttributes.ReparsePoint))
        {
            messages.Add("Redirected Canvases folder skipped.");
            return;
        }
        if (!dir.Value.HasFlag(FileAttributes.Directory)) return;
        var marker = Attributes(Path.Combine(canvas, "windows.json"));
        if (marker.HasValue && (marker.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
            messages.Add("Canvases/windows.json exists without a task database, as reported in #69355. This does not identify the cause.");
    }
}
