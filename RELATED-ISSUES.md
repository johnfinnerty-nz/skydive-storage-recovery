# Missing Skydive task database on Windows

## What worked in the #69355 experiment

The live app observations in this section are from Windows 11. The [separate Windows 10 test](EVIDENCE.md#windows-10-offline-test) covered only the recovery tool and file permissions in an offline VM.

The [original report](https://github.com/openai/codex/issues/69355) describes Windows 10 build 19045, app 26.1215.4371.0, an account directory, canvas metadata, no `primary.sqlite3`, and two extra identities with inheritable Full Control. The author also reported a missing Send button and an unresponsive Enter key.

The local comparison used Windows 11 x64, app 26.1215.5372.0, NTFS and disposable task folders. It reproduced one plausible failure mode, not the exact installation or all reports on the issue.

| Test | What we observed |
| --- | --- |
| Simulated Windows profile with two extra synthetic Full Control rules | The regular `--prepare` command refused the parent permissions. The read-only checker identified the inherited pattern. |
| New `--protect-empty` mode on that synthetic profile | The account folder kept its identity. The command backed up the original descriptor and restricted the empty account directory in place. Ancestor permissions and canvas bytes stayed identical. No database was created by the tool. Running it again made no changes. |
| Installed app with a matching untreated account folder | The app showed the saved-tasks error. Only the blank canvas marker remained. |
| Installed app with the protected empty folder | Both extra grants remained on the temporary parent. Skydive created a database that passed SQLite integrity checks. A typed arithmetic request returned the correct result and one completed task was recorded. |
| Installed app with only a blank canvas marker and no extra grants | The app created its own private account folder and database, with no intervention from the utility. |

The permission test started at a simulated profile. The installed app comparison used two distinct disposable account directories under the same temporary Skydive parent in the normal app location. The prepared directory came from the synthetic profile test. The real Windows profile permissions were unchanged, and the original task history was set aside and restored. The startup test did not exercise Windows 10, a real secondary account, voice input or a managed profile. It did not attempt a typed request on the failing side. A successful typed request after recovery does not establish why the Send button was missing in the original report. Later backup and permission verification checks were also tested independently on synthetic fixtures.

A [later Windows 10 report](https://github.com/openai/codex/issues/69355#issuecomment-7871718490) describes only canvas metadata without a confirmed extra grant. The clean control did not reproduce that persistent failure. If no matching empty directory exists, this tool declines to apply the permission change.

**Safety note.** A [warning in the issue](https://github.com/openai/codex/issues/69355#issuecomment-7869765032) flags an unsafe command posted as a fix. The closed status is not evidence of a verified vendor fix. This test used locally built code and no commands from issue comments.

## Other reports to compare

| Issue | Why it matters |
| --- | --- |
| [#69321, input controls unresponsive](https://github.com/openai/codex/issues/69321#issuecomment-7865440523) | A commenter also reported the saved-tasks error on a different desktop build. This is a close symptom match, without a confirmed storage cause. |
| [#69306, inherited Full Control](https://github.com/openai/codex/issues/69306) | Similar additional access from a work identity. Folder creation progressed as permissions were narrowed. |
| [#69243, directory permissions](https://github.com/openai/codex/issues/69243) | A different grant and additional reports about path redirection. A [custom home report](https://github.com/openai/codex/issues/69243#issuecomment-7877729900) describes canvas metadata without a primary database. Confirm that the app and checker use the same location. |
| [#69343, onboarding and path resolution](https://github.com/openai/codex/issues/69343#issuecomment-7874154568) | A reporter saw a junction, a mismatch between the profile name and sign-in name, and no attempt to open the main database. The link to onboarding remains uncertain. |
| [#69304, settings connection closed](https://github.com/openai/codex/issues/69304) | An older background process coincided with a settings-connection error. This is a separate diagnostic path if storage is healthy. |
| [#69328](https://github.com/openai/codex/issues/69328#issuecomment-7867860117), [#69350](https://github.com/openai/codex/issues/69350#issuecomment-7867859505) and [#69354](https://github.com/openai/codex/issues/69354#issuecomment-7867399702), connection after startup | One reporter described the same laptop in several threads. A storage error cleared, but a separate connection error remained. Do not repeatedly repair storage for a connection-only failure. |
| [#69279, Windows Repair failure](https://github.com/openai/codex/issues/69279) | Saved tasks were missing, but the verified error was from Windows package repair. This does not confirm another database failure. |
| [#69491, existing database with hard links](https://github.com/openai/codex/issues/69491) | A different reproduction. Check link counts if a populated database already exists. The empty-folder command refuses this layout. |

## Reproduction checks

Run `dotnet run --project tests -c Release -- --69355` for the focused synthetic suite. The tests use disposable NTFS directories with synthetic account identifiers. They compare folder identities, parent access rules, backup contents and canvas bytes. They include refusals for pre-existing data, an additional account appearing, ordinary unrelated rules, and a change to the permission backup. They make no changes to your installed app or real user profile.

See [the local recovery options](README.md) and [the earlier test results](EVIDENCE.md).
