# Skydive storage recovery for Windows

**Experimental prerelease · Windows x64 · Source only**

The [offline Windows 10 results](EVIDENCE.md#windows-10-offline-test) cover the recovery tool and permissions only. All 117 tests passed. The live Skydive tests were on Windows 11.

Start with `--check`. If your history disappeared, preserve the files and check the active profile before trying a repair. The setup commands cannot recover lost tasks.

Diagnose **“Couldn’t load saved tasks”** in Skydive on Windows. The read-only check looks for unusual folder permissions, incomplete setup, redirected folders and extra NTFS hard links. [The #69355 test and related reports](RELATED-ISSUES.md) explain which symptoms were reproduced.

Independent community project. It does not patch the installed app, change safety settings, edit tasks, stop processes or send telemetry. Two optional setup commands can change access to an **empty** account folder. Start with the read-only check.

## Start with the read-only check

Use ordinary Windows PowerShell or PowerShell 7 on x64 Windows with the .NET 8 SDK. From a checkout of this repository, run

```powershell
dotnet run --project src -c Release -- --check
```

| Result | Next step |
| --- | --- |
| No warnings and one link per file | Leave the history in place. The checked conditions do not explain the error. |
| Extra Delete Child or Full Control grant | Note the folder and whether the rule is explicit or inherited. Ask an administrator to review the rule if the problem persists. Avoid resetting permissions. |
| Inherited Full Control reaches the empty account folder | Review the [narrow inherited-access option](#inherited-full-control-on-an-empty-account-folder) if setup has already failed. |
| Missing setup folder or missing primary database | Confirm the active Windows profile and check whether setup has completed. Do not create an empty database or discard existing files. |
| Redirected path or a nondefault `CODEX_HOME` | Verify which folder the desktop app actually uses. The tool will not repair an alternate location. |
| Extra links | Quit file sync, let it finish shutting down, and check again. If the counts fall to one, try Retry in Skydive. |
| Extra link on a SQLite companion | Quit Skydive cleanly, keep all files together and check again. Never remove WAL, SHM or journal files to force a repair. |
| Multiple profiles, unreadable permissions or an unexpected layout | The check is incomplete. Do not select a database by guesswork. |

### How to interpret the additional checks

The checker walks from the Windows profile through the default task account directory. It reports fixed folder labels and counts. It does not print personal paths, account names or security identifiers.

- [#69243](https://github.com/openai/codex/issues/69243) describes Modify plus Delete Child. A standalone Delete Child grant is labelled separately. The checker stops at a junction or other reparse point without following the redirected folder.
- [#69306](https://github.com/openai/codex/issues/69306) describes additional Full Control inherited from a profile directory. The tool reports the permission pattern without inferring whether an identity is a work account.
- The checker also reports an additional Modify grant on the account folder directly containing the database. In a local first-launch test, reducing Full Control to Modify on that folder still left Skydive unable to initialise storage. The tool does not flag ordinary Modify throughout the Windows profile.
- [#69355](https://github.com/openai/codex/issues/69355) describes canvas metadata present without `primary.sqlite3`. The checker looks for that combination, a zero-byte database and leftover companion files. These observations cannot establish why initialisation stopped.

Permission checks look for Allow rules applying to the directory itself. They ignore inherit-only rules and grants for the current user, SYSTEM and built-in Administrators. They report the strongest matching entry per additional identity per folder. They do not calculate effective access, resolve group memberships or identify a definitive Skydive policy violation. No mode resets permissions on the Windows profile or `.codex`, follows an alternate home or creates a missing task database.

## Experimental recovery for incomplete setup

Try a normal launch first. A missing database by itself can be normal before initialisation. When there are no other restrictions, Skydive can create the database itself.

**If you previously had saved tasks and they disappeared, stop.** Confirm the active profile and preserve your backups. Initialising a new empty store cannot recover deleted history. Keep any SQLite companion files intact.

### Empty account folder with a local permission warning

Only consider this option if initialisation has failed and the **empty account folder** has an extra Modify, Delete Child or Full Control grant. Quit Skydive and all sync clients first. Keep other writers stopped, use a normal Windows account and keep a separate backup. Do not use it on a managed machine without reviewing the intended permissions with your administrator.

```powershell
dotnet run --project src -c Release -- --prepare
```

The command preserves the old empty directory under `%LOCALAPPDATA%\Skydive-Recovery\<id>\original` and installs an empty private directory for the current user and SYSTEM. It does not modify the parent permission rules or move canvas metadata. Inherited permissions on the preserved directory can reflect its new parent. If the account folder is already suitable, it is left alone. A populated account folder, companion file, redirected path, ambiguous store or flagged profile-level grant stops preparation.

Two directory moves are required. If interrupted, leave the old and new directories in place for inspection. The tool tries to restore the original only if the normal location is still absent. It never overwrites a folder another process created. After successful preparation open Skydive to finish setup and run `--check` again. An ancestor warning can remain even when startup succeeds.

### Inherited Full Control on an empty account folder

This is a separate, experimental **permission change** for one variant of [#69355](https://github.com/openai/codex/issues/69355). Use it only when `--check` identifies the inherited pattern and the additional accounts are not meant to access Skydive storage. On managed or shared PCs, ask the administrator to review the intended access first. Quit Skydive and all sync clients, keep other writers closed and use your ordinary Windows login.

```powershell
dotnet run --project src -c Release -- --protect-empty
```

The command requires one existing, empty account directory and matching additional Full Control grants inherited from the Windows profile. It checks ownership and the access rules along the path. The current user and SYSTEM must already have inheritable Full Control. A populated directory, a redirection, a Deny rule, an ambiguous profile, explicit account-folder grants or unrelated permissions in the account folder cause a refusal.

The tool saves and verifies a local copy of the original Windows access descriptor, then turns off permission inheritance **only on the empty account directory**. It keeps Full Control for the owner and SYSTEM only. This removes inherited access for all other identities there, including an inherited Administrators entry if present. The parent folders, canvas metadata and Windows profile permissions stay unchanged. Parent permissions may still affect the ability to rename or replace folders. This command does not secure the whole profile.

The backup at `%LOCALAPPDATA%\Skydive-Recovery\<id>\original-access.bin` contains local security identifiers. Keep it private. It is a permission record, not a database backup. If verification fails, keep Skydive closed and have the record reviewed before changing anything. This utility does not automatically regrant access.

After success, open Skydive and try a harmless typed request. Then run `--check` again. It may still report the parent grants. Check whether the database now exists and the account-folder warning has cleared. If there is no account directory at all, do not guess an account ID, create a blank database or copy one from another profile.

## Existing database with extra links

A hard link is another name for the same underlying file. The link count alone cannot identify who created it. If you don't recognise why there is another name, leave the file alone. Separating an intentional link means the other name will no longer follow new writes. **Other names may still expose the old private history.**

## Wait for a temporary sync link

If the app shows the saved-tasks error, quit sync and run the read-only watcher.

```powershell
dotnet run --project src -c Release -- --wait
```

It checks the main file and any SQLite companion files every half second for roughly 30 seconds at most. Three consecutive samples with the same files and one link apiece mean you can try **Retry** in Skydive. A change to the main file's identity or the selected store stops the check. The watcher never replaces a file or starts Skydive. A clear result describes the files at that moment and cannot guarantee that the app will load.

In a [live Google Drive test](EVIDENCE.md#live-google-drive-test), the extra link persisted for about 37 seconds until Drive shut down. If the watcher times out while sync is still shutting down, let it finish and run the check again before considering repair.

## Optional offline repair

Only use this when the main database still has multiple links, you understand their origin, and you want an independent copy at the original path. Keep your own backup. Quit Skydive and all sync and backup clients first. Leave them closed throughout the operation. Use your normal account without elevation.

```powershell
dotnet run --project src -c Release -- --repair
```

The tool checks for running Skydive, Google Drive for desktop, OneDrive and Dropbox. It cannot detect every writer. It refuses to repair if any other entry remains in the database folder, including an empty SQLite companion file. The single-link case is a no-op. A requested repair waits up to three seconds for temporary links to clear. If the links clear, no backup or replacement is needed. If they fluctuate without settling, the tool stops. Only a persistent extra link on the same main file can proceed to offline repair.

On success the tool prints a backup folder ID. The backup is under `%LOCALAPPDATA%\Skydive-Recovery\<id>\primary.sqlite3`. A `verified.ok` file in that folder indicates the replacement and backup passed verification at the time of repair. Keep this folder private. Open Skydive with sync off and confirm your history loads. This is a point-in-time recovery. If sync makes new hard links later the symptom can return.

If interrupted, preserve the original folder and the entire backup folder. An unmarked folder can contain partial or unverified files. Do not restore a database over an active store or mix it with a different journal. If the tool reports a verification failure after replacement, keep Skydive closed and seek help before using either copy.

## Scope and safeguards

- Targets one standard profile under `%USERPROFILE%\.codex\skydive\tasks`, with the observed version 4 storage schema. Requires local fixed NTFS storage, matching volumes, ordinary paths and protected user/SYSTEM permissions. Redirected paths and unsupported layouts are refused.
- Both setup commands check the underlying Windows access entries before acting on an account directory. They refuse unsupported policy entries. A private directory must pass its owner and SYSTEM access rules on to child folders and files.
- For a long backup path the integrity check uses the Windows SQLite long-path provider. If that provider is unavailable or the backup cannot be verified, repair stops before the original is replaced.
- Checks file identity, permissions and hard-link counts. Copies the closed primary file twice into a private directory with separate file IDs. Compares SHA-256 digests and runs SQLite integrity, foreign key and schema checks on the isolated backup using Windows SQLite.
- Rechecks all three files with exclusive handles immediately before replacement. Uses one same-volume Windows rename with replacement and write-through. Checks the new file and backup again. There is a small interval between releasing the file handles and the rename. This is why all writers must stay closed.
- Does not interpret task contents or decrypt any data. Free space for two full copies is needed. No third-party NuGet packages are required.
- For `--check`, exit 0 means no reported findings, 1 means review the findings and 2 means incomplete. For `--wait`, 0 means stable single links and 1 means no stable result. For `--repair`, 0 means no repair needed or a verified repair, and 1 means other warnings remain. For `--prepare` or `--protect-empty`, 0 means the folder was prepared or left unchanged without a warning on the account folder. Skydive itself must still initialise the database. Refusals return 2. With no arguments in an interactive console, hard-link repair requires typing `REPAIR`.

## Reproduce and test

```powershell
dotnet run --project tests -c Release -- --repro
dotnet run --project tests -c Release -- --cases
dotnet run --project tests -c Release -- --setup
dotnet run --project tests -c Release -- --69355
dotnet run --project tests -c Release
dotnet publish src/Recovery.csproj -c Release --self-contained false -o out
```

The test project creates disposable SQLite files in a private temporary directory. It never uses the real profile or launches Skydive. The focused scenario shows what changes when another name appears, disappears and then returns. The full suite tests recovery, concurrent changes, repeated runs and refusal cases.

The optional publish command produces a local Windows build requiring the x64 .NET 8 runtime. Keep the contents of `out` together.

See [observations and test limits](EVIDENCE.md) and [the original issue](https://github.com/openai/codex/issues/69491). Please keep databases, personal paths, task details and logs out of public bug reports.

## License

[MIT](LICENSE)
