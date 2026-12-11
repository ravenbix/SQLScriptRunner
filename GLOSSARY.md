# Glossary

Use these terms exactly. Do not introduce synonyms.

| Term | Meaning |
|---|---|
| Workspace | One SQLite file. Holds connections, jobs and run history. A user may have many. |
| Upgrade backup | A copy of a Workspace that the app makes before it upgrades the Workspace to a newer version. The app never deletes it. |
| Connection | A saved target: server, database, auth mode, Display warning, default parallelism. Never contains a password. |
| Display warning | A Connection setting. When on, the band of the main window fills with dark red and the user must type the database name before each Run. Replaces the environment tag. |
| Workspace setting | A value stored in the Workspace that applies to all its Jobs. |
| Job | A saved definition: a script folder, a connection, and settings. Can be run many times. |
| Folder-by-folder mode | A Job setting. The Run completes all Scripts in one folder before it starts the next folder. |
| Run | One execution of a job. Owns all "already ran" state. Locked to its target. |
| Active Run | A Run that the app is working on now: Scripts are in flight or can still start. A Job has at most one. |
| Unfinished | Run state: the Run is not active, and one or more of its Scripts are pending, failed or Interrupted. |
| Completed | Run state: each Script is succeeded, Resolved manually or Skipped. |
| Latest Run | The Run of a Job that started last. Only this Run can change: Resume, rerun-failed-only and marks. Each older Run is view-only. |
| Duplicate Job | A Job with the same script folder and the same Connection as a different Job in the Workspace. The app gives a warning and does not block. |
| Script | One `.sql` file in a Job's script folder or its subfolders, identified by relative path plus content hash. |
| Batch | One chunk of a script between `GO` separators. Sent to the server as one command. |
| Splitter | The component that turns a script into batches. |
| Executor | The component that sends batches to the server. Replaceable by a fake in tests. |
| Validate | A check of a Job's Scripts that executes nothing. A local phase reads and splits each Script. A server phase asks the target server to check the syntax of each Batch. |
| Validate error | A result of Validate that blocks the Run. |
| Validate warning | A result of Validate that does not block the Run. |
| Stop | Let in-flight scripts finish, start nothing new. |
| Force stop | Close the connection of each in-flight Script. The Script is Interrupted at once. The server can still run its Batch. Never a cancel. |
| Resume | Continue an unfinished run, skipping scripts already done. |
| Interrupted | Script state for work cut off by connection loss, crash or force stop. Distinct from failed. |
| Resolved manually | Script state set by the user on a failed or Interrupted Script: the user did the work of the Script on the server by hand. Counts as done in its Run. |
| Skipped | Script state set by the user on a pending, failed or Interrupted Script: the Script must not run in this Run. Counts as done in its Run. |
| Changed Script | A succeeded Script whose file content does not match the hash recorded when it ran, or whose file is gone. Found at Resume. The user must confirm it; it never runs again in the same Run. |
| Export file | A JSON file that holds Connections and Jobs for transfer to a different Workspace. Never contains a password or Run history. |
| Import conflict | An item in an Export file with the same name as an item of the same type in the Workspace. The user selects Override or Rename for each one, or cancels the import. |
| Run report | A CSV or HTML file that shows the result of one Run: target, login and the state of each Script. |
| Run map | A grid of cells in the Run view, in Script order, with one cell for each Script. Each cell shows the state of its Script. Used in place of a progress bar. |
