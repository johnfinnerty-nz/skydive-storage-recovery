# Evidence and limits

## Windows 10 offline test

**Only the recovery tool and Windows file permissions were tested on Windows 10.** The VM stayed offline. Neither ChatGPT nor Skydive was installed or run. This test did not reproduce the Skydive error, verify its Send button or establish a fix for every report in [#69355](https://github.com/openai/codex/issues/69355).

The test used the [experimental prerelease](https://github.com/johnfinnerty-nz/skydive-storage-recovery/releases/tag/v0.3.0-experimental.1) at commit `a3d7d5b` under a standard local user on Windows 10 Enterprise Evaluation 22H2 x64 (build 19045.2006). The filesystem was NTFS, with Windows SQLite 3.29.0 and the self-contained .NET 8.0.30 runtime.

| Check | Result | Scope |
| --- | --- | --- |
| Full release suite | 117 passed, 0 failed | Disposable files and permission tests |
| Focused `--69355` suite | 34 passed, 0 failed | Subset of the 117 tests |
| Separate two-account comparison | 9 checks passed | Additional local harness using the same verified recovery DLL |

The guest verified the release kit against its SHA-256 manifest. In the separate comparison, two local VM accounts inherited Full Control on an empty account folder within a disposable profile. The test created a canvas marker and left the task database absent.

1. The read-only check reported incomplete storage.
2. The opt-in `--protect-empty` command restricted access to the owner and SYSTEM on that same folder. The account-folder warning cleared. Parent permissions and the canvas marker stayed unchanged.
3. The permission backup matched the original. A second run left one backup. The folder remained empty throughout.

This verifies the permission change on an empty folder. Database creation and recovery of lost history were outside the Windows 10 test. The [live app comparison](RELATED-ISSUES.md#what-worked-in-the-69355-experiment) and the Google Drive observations below were on Windows 11.

## Windows 11 incomplete setup and folder permissions

Tests used the installed Windows app (26.1215.5372.0), an empty disposable account folder and a blank canvas marker on local NTFS. The real task tree was kept outside the test. The test rules were applied to a synthetic identity on a temporary Skydive folder and inherited by the empty account directory. No work account was added. No profile or `.codex` permissions were changed.

| Report or control | Installed app before intervention | Outcome |
| --- | --- | --- |
| [#69243](https://github.com/openai/codex/issues/69243), Modify plus Delete Child | Saved-task error, no primary database | Removing the test grant and pressing Retry succeeded. In a fresh run, preparing just the empty account folder also succeeded with the parent grant left intact. |
| [#69306](https://github.com/openai/codex/issues/69306), inherited Full Control | Same error, no primary database | Reducing the test rule to Modify still failed. Removing the synthetic grant and pressing Retry succeeded. In a fresh run, preparing only the empty account folder also succeeded. |
| [#69355](https://github.com/openai/codex/issues/69355), canvas marker without a primary database | Normal startup when there was no additional grant | Skydive created the database itself. Missing files alone did not reproduce the persistent failure. |

The original hard-link repair reported incomplete setup and did not create files in these cases. The experimental `--prepare` command preserved the original empty account directory and installed a new private one. Each test checked the original directory ID, parent permission rules, canvas identity and bytes. A second preparation made no changes. Before launch there was still no primary database. After launch, Skydive displayed the normal prompt and the new empty database passed SQLite checks.

These results concern the tested account-folder layouts. They do not reproduce a registered work identity or an entire Windows profile policy. Replacing an empty directory changes its identity and its access rules together. The experiment cannot say which individual permission matters in every environment. An ancestor warning can remain even when the app successfully initialises a private account folder.

The local test suite separates command diagnostics (`--cases`) from setup recovery and rollback (`--setup`). The suite creates temporary NTFS directories and synthetic database files. It does not launch the installed app.

## Windows 11 application test

The observed build was Microsoft Store OpenAI.Codex 26.1215.5372.0 on Windows 11 x64, local NTFS. Two independent histories were used under the same Windows profile. One had previously failed to reopen. The other had reopened successfully. File-sync applications were closed for the controlled comparison.

| Condition | History A | History B |
| --- | --- | --- |
| One name for the main database | Launcher opened | Launcher opened |
| Same database bytes and access rules, one additional local NTFS name | Couldn’t load saved tasks | Couldn’t load saved tasks |
| Place a verified single-link instance at the normal path, then Retry | Launcher opened | Launcher opened |

The two-link failures occurred before the normal SQLite companion files appeared. In both cases the single-link recovery used a different file ID from the failed copy. Stored task and history records were compared locally with the originals. No application settings were changed.

An end-to-end test with the recovery executable detected a deliberately linked copy in the normal storage location, made a byte-identical independent backup, replaced the primary file, and made no changes on a second run. The installed app reopened with its saved task and history records intact. Later refinements to final locking, backup verification and companion reporting were tested separately with disposable fixtures and isolated copies. No user files or application binaries are part of this repository.

## Live Google Drive test

On Windows 11, with Google Drive for desktop 135.0.1.0 initially closed, a local observer counted NTFS file names before, during and after sync. Three synthetic SQLite databases were copied to an existing synced folder. Three byte-identical controls stayed outside sync. Skydive remained open throughout this experiment.

| Files observed | Before staging | During sync | After quitting Drive |
| --- | ---: | ---: | ---: |
| Skydive primary database | 1 | 2 | 1 |
| SQLite write-ahead log | 1 | 2 | 1 |
| SQLite shared memory | 1 | 2 | 1 |
| Three synced samples, each | 1 | 2 | 1 |
| Three unsynced controls, each | 1 | 1 | 1 |

For each of the six affected files, the extra name was under `.tmp.driveupload` and matched the volume and file ID of the corresponding original. No test link was manually added to any monitored file. All nine files kept their identities. The main database had a second link for approximately 37 seconds, until Drive shut down. This duration reflects when we quit Drive, not a fixed timeout. The three samples matched their controls byte for byte and passed SQLite integrity checks after the test.

This test established that active sync can produce the condition seen in the separate launch test. It did not test a fresh Skydive launch during sync. The observer and the live profile are not part of the synthetic test suite.

## Synthetic control

Run `dotnet run --project tests -c Release -- --repro` on Windows. The first three observations use the **same file ID**. Only the number of file names varies. After adding another link again, offline recovery creates a different single-link file.

| Stage | Names | Original file ID | Bytes | SQLite check |
| --- | ---: | --- | --- | --- |
| Baseline | 1 | Yes | Unchanged | Pass |
| Extra name | 2 | Yes | Unchanged | Pass |
| Extra name gone | 1 | Yes | Unchanged | Pass |
| Extra name again | 2 | Yes | Unchanged | Pass |
| Replacement | 1 | No | Unchanged | Pass |

The database is synthetic. The test reads only the canonical database path with SQLite, never the other name. The SQLite result is a check on a stationary file. Opening a live database through different names can split journal handling, as explained in [SQLite’s documentation on multiple links](https://www.sqlite.org/howtocorrupt.html#multiple_links_to_the_same_file).

## Interpretation

An extra hard link was sufficient to reproduce this failure on the tested machine. The controlled test did not require a particular prompt, a cloud service outage or a running sync client. The live test makes Drive a plausible explanation for the original incidents, although no observer was running at the instant of either original failure.

These findings do not establish that every saved-task error has the same cause, that a single-link file is safe in every other respect, or that the application should weaken any file checks. The synthetic test does not run the private loader. The utility leaves the installed application's checks intact.
