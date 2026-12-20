# Evidence and limits

## Windows application test

The observed build was Microsoft Store OpenAI.Codex 26.1215.5372.0 on Windows 11 x64, local NTFS. Two independent histories were used under the same Windows profile. One had previously failed to reopen. The other had reopened successfully. File-sync applications were closed for the controlled comparison.

| Condition | History A | History B |
| --- | --- | --- |
| One name for the main database | Launcher opened | Launcher opened |
| Same database bytes and access rules, one additional local NTFS name | Couldn’t load saved tasks | Couldn’t load saved tasks |
| Place a verified single-link instance at the normal path, then Retry | Launcher opened | Launcher opened |

The two-link failures occurred before the normal SQLite companion files appeared. In both cases the single-link recovery used a different file ID from the failed copy. Stored task and history records were compared locally with the originals. No application settings were changed.

An end-to-end test with the recovery executable detected a deliberately linked copy in the normal storage location, made a byte-identical independent backup, replaced the primary file, and made no changes on a second run. The installed app reopened with its saved task and history records intact. Later refinements to final locking, backup verification and companion reporting were tested separately with disposable fixtures and isolated copies. No user files or application binaries are part of this repository.

## Live Google Drive test

With Google Drive for desktop 135.0.1.0 initially closed, a local observer counted NTFS file names before, during and after sync. Three synthetic SQLite databases were copied to an existing synced folder. Three byte-identical controls stayed outside sync. Skydive remained open throughout this experiment.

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
