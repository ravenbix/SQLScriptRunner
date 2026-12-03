# SQL Script Runner

A desktop tool that runs a folder of T-SQL scripts against one target database, several at a time. It stops safely on a failure and can resume from where it stopped.

## Definitions

**Connection**:
A named, reusable server and sign-in, with a default database and its own **Overrides**. Many **Jobs** can use one Connection.
_Avoid_: Server, data source, profile

**Job**:
A named, reusable definition of what to run: a **Connection**, a database, a folder, a file pattern, a subfolder setting, **Exclusions** and **Overrides**. It does not store a fixed list of files.
_Avoid_: Run, saved run, quick run, project, deployment

**Exclusion**:
A file that matches a **Job**'s file pattern but that the Job must not run.
_Avoid_: Skip, ignore

**Override**:
A setting value on a **Job** or **Connection** that replaces the value from the level above. A Job's setting comes from its Override, else its Connection's Override, else the **Global default**.
_Avoid_: Custom setting

**Global default**:
The value of a setting when no **Override** replaces it.

## Executing

**Execution**:
One start of a **Job**. It fixes its **Script** list, Connection, database and settings when it starts.
_Avoid_: Run, deployment, job run

**Execution on show**:
The **Execution** that the Execution tab shows. It is the most recent Execution, unless the user opened a **past Execution** from History.
_Avoid_: Current execution, selected execution

**Past Execution**:
An **Execution** of the Job that is not the most recent one. It cannot be resumed or rerun.
_Avoid_: Old execution, history item

**Pass**:
One Start, Resume or Rerun selected within an **Execution**. Each Pass records who started it and the sign-in that it used.
_Avoid_: Part, round, resume

**Active pass**:
A **Pass** that has started and not yet ended. An **Execution** is in progress only while it has an Active pass.
_Avoid_: Running execution, current run

**Target**:
The server and database where an **Execution** runs, as the server reports them (`@@SERVERNAME` and `DB_NAME()`).
_Avoid_: Destination, environment

**Script**:
One file in an **Execution**'s script list, identified by its path relative to the **Job**'s folder.
_Avoid_: File, query

**Attempt**:
One try at running a **Script** within a **Pass**. A Script's status is the status of its latest Attempt.
_Avoid_: Try, retry

**Script status**:
Queued, Running, Succeeded, Failed or Cancelled. Succeeded, Failed and Cancelled are final.

**Succeeded earlier**:
The mark on a **Script** that succeeded in an earlier **Pass** of the same **Execution** and did not run in this Pass. It is not a **Script status**: the Script's status stays Succeeded.
_Avoid_: Skipped, Succeeded*

**Error to review**:
The mark on a **Job** after a **Pass** failed or was interrupted. It stays until the user dismisses it, or until a later Pass ends with its **Execution** Succeeded.
_Avoid_: Unread error, alert

**New**:
The mark on a file that is in a **Job**'s script list now but was not in its most recent **Execution**'s script list.
_Avoid_: Added

**Validation**:
A check of a **Job**'s Connection, files and script syntax that changes nothing in the target database. It is not an **Execution**.
_Avoid_: Dry run, test run
