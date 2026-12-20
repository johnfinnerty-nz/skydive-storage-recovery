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

An extra hard link was sufficient to reproduce this failure on the tested machine. The controlled test did not require a particular prompt, a cloud service outage or a running sync client. Earlier observations included temporary names in a sync staging folder. That association alone does not establish which process created the links at the moment of the original failures.

These findings do not establish that every saved-task error has the same cause, that a single-link file is safe in every other respect, or that the application should weaken any file checks. The synthetic test does not run the private loader. The utility leaves the installed application's checks intact.
