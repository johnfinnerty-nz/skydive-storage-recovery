# Skydive storage recovery for Windows

A local tool for one cause of **“Couldn’t load saved tasks”** in Skydive. It checks for extra NTFS hard links and can give a closed task database its own independent, byte-identical file. It preserves a separate verified backup.

Independent community project. It does not modify Skydive, change safety settings, edit tasks, stop processes or send telemetry. It cannot fix every error with this message.

## Start with the read-only check

Use ordinary Windows PowerShell or PowerShell 7 on x64 Windows with the .NET 8 SDK. From a checkout of this repository, run

```powershell
dotnet run --project src -c Release -- --check
```

| Result | Next step |
| --- | --- |
| One link per file | Leave the history in place. This tool has no repair to make. |
| Extra links | Quit file sync, let it finish shutting down, and check again. If the counts fall to one, try Retry in Skydive. |
| Extra link on a SQLite companion | Quit Skydive cleanly, keep all files together and check again. Never remove WAL, SHM or journal files to force a repair. |
| Missing, ambiguous, redirected or inaccessible storage | Stop and investigate the specific installation. |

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
- Checks file identity, permissions and hard-link counts. Copies the closed primary file twice into a private directory with separate file IDs. Compares SHA-256 digests and runs SQLite integrity, foreign key and schema checks on the isolated backup using Windows SQLite.
- Rechecks all three files with exclusive handles immediately before replacement. Uses one same-volume Windows rename with replacement and write-through. Checks the new file and backup again. There is a small interval between releasing the file handles and the rename. This is why all writers must stay closed.
- Does not interpret task contents or decrypt any data. Free space for two full copies is needed. No third-party NuGet packages are required.
- Exit codes are 0 for a single link or verified repair, 1 for extra links or a wait that ended without a stable result, and 2 for refusal or an incomplete check. With no arguments in an interactive console, repair requires typing `REPAIR`.

## Reproduce and test

```powershell
dotnet run --project tests -c Release -- --repro
dotnet run --project tests -c Release
dotnet publish src/Recovery.csproj -c Release --self-contained false -o out
```

The test project creates disposable SQLite files in a private temporary directory. It never uses the real profile or launches Skydive. The focused scenario shows what changes when another name appears, disappears and then returns. The full suite tests recovery, concurrent changes, repeated runs and refusal cases.

The optional publish command produces a local Windows build requiring the x64 .NET 8 runtime. Keep the contents of `out` together.

See [observations and test limits](EVIDENCE.md) and [the original issue](https://github.com/openai/codex/issues/69491). Please keep databases, personal paths, task details and logs out of public bug reports.

## License

[MIT](LICENSE)
