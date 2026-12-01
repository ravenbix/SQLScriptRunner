# Verdict: the main window of SQL Script Runner

Prototype branch: `prototype/main-window` (not merged, not pushed). Code: `prototype/MainWindow/`. Screenshots: `prototype/MainWindow/screenshots/`.

## Question and answer

**Question:** What should the main window look like during an Execution?

**Answer:** Use variant A (Tabs), restyled. The window has an app header with the Jobs, Connections and Settings tabs. The Jobs tab shows a job list on the left and the selected Job on the right. The Job has four tabs: Setup, Validate, Execution and History. Each action is on the tab that it acts on.

## Winner and reasons

The user chose variant A in its first form, and kept it after each review.

- A gives each task its own tab. You set up the Job on Setup, check it on Validate, watch and control it on Execution, and look back on History.
- The Execution tab can use the full height for progress, the Script list and the Script detail.
- The Target strip stays above the tabs, so the Target is always visible during an Execution (US-1).

Variants that lost:

- **B (Execution panel):** one scrolling job page with an execution panel at the bottom. The panel and the page compete for height. At 1280 x 720 both are too small.
- **C (Three panes):** Jobs, then Scripts, then the selected Script. Setup, Validate and History had to go into expanders above the Script list. That pushes the Script list down.

## Window

- The app launches at 16:9, 1280 x 720, in the centre of the screen.
- 1280 x 720 is also the minimum size. A larger size from `--size` is kept; a smaller one is raised to the minimum.
- **How the size was chosen:** a fake Job with 50 Scripts was shown at 16:9 and 4:3 sizes from 1024 x 576 to 1600 x 900. The test: every part of the Execution tab is visible, and each list shows enough rows to work with. Scrolling in the lists is acceptable.
  - At 1280 x 720 the Script list shows 9 rows. With the crash warning and a Pass error both open, it shows 5 rows.
  - 1024 x 576 and 1152 x 648 fail: the Script list is cut off.
  - 4:3 is worse: 1024 x 768 is too narrow for the job list and the two Execution panes, and the Script list shows 4 rows. The layout needs width more than height.
- Below 760 px of window height, the progress band is compact (see Execution tab). At the minimum size it is compact.
- The window icon is the logo: a database with a play mark, in white on the header navy. The same logo is in the app header. It comes from the design canvas.

## Visual direction

- **Main element:** the Script strip on the Execution tab. It is one cell for each Script, in run order, coloured by status. It shows the whole Execution at a glance. It is the only bold element; all else stays quiet.
- **Colour:** the header is slate navy `#1B2A3A` in both themes. The light ground is a cool grey `#F2F4F6`. The ink is `#17212B`. Signal colours mean status only: blue Running, green Succeeded, pale green Succeeded earlier, vermilion Failed, amber Cancelled, grey Queued. They also differ in lightness. The primary action is filled ink, so that it never looks like a status. All tokens are in `App.axaml`.
- **Status:** always a colour plus a text label (a pill). A dot or a cell has a tooltip with the label.
- **Type:** Bahnschrift (a DIN-style face) for the title, headings and large numbers. Segoe UI Variable for body text. Cascadia Mono only for Script paths, folder paths, patterns and messages. No all-caps labels.
- **Surfaces:** panes with a hairline border and a 6 px radius, no shadows. A selected list row has a light tint and a bar on the left.
- **Light and dark mode:** the default follows the operating system. Settings, Appearance, has: Use the system setting, Light, Dark.

## Tooltips

- Every action has a tooltip that says what it does.
- An unavailable action has a tooltip that says why. Examples: "Unavailable while a Pass is in progress.", "Unavailable: the folder is not found.", "Unavailable: only the most recent Execution can be resumed."
- Tooltips also show on disabled buttons.
- Status pills, counters, setting sources, New marks, Script strip cells and the Attempt pills have tooltips.

## App header

- Logo and "SQL Script Runner" on the left.
- Tabs: Jobs, Connections, Settings.
- Import and Export on the right (not in the prototype).
- Leaving the Jobs tab with unsaved changes asks: Save and continue, Discard changes, Cancel.
- **Crash-recovery warning:** a band under the header. It is one line, with Details (shows the whole text) and Dismiss. It stays until the user dismisses it.

## Jobs tab

### Job list (left, 300 px)

- Header: "Jobs" and the count, and the primary button "Add job…" (a dialog).
- A search box: name, database or Connection.
- "Most recent activity first".
- Each item: Job name, when (Now, a time today, or a date), "<database> on <Connection>", and a status pill (for example "Pass 3, 82%", "Failed", "Folder not found", "Not executed yet").
- **Error marker:** a red "Error to review" pill. Its tooltip shows the last Pass error. It stays until the user dismisses the error on the Job.

### Job header (above the tabs)

- The Pass error banner, with Dismiss, when the Job has one.
- The Job name and its status pill.
- **Target strip:** Connection, Server, Database, Sign-in, and "Target of Execution N, reported by the server" (`@@SERVERNAME`, `DB_NAME()`). A blue dot shows while a Pass is active. The strip wraps when it must.
- No action buttons. Each action is on its tab.

### Setup tab

- **Save bar** at the top: "All changes saved" or "Unsaved changes" (amber), with Discard and Save. Discard and Save are unavailable when nothing changed.
- **Left column (440 px), three panes:**
  1. Job: Name. Connection and Database on one line. Under them: the server and sign-in, Test, and "Edit connection" (opens the Connection on the Connections tab).
  2. Scripts: Folder with Browse and Refresh. "Folder not found" notice. File pattern. "This pattern names a folder, but Include subfolders is off" notice. Include subfolders switch.
  3. Settings, collapsible and **collapsed by default**. The header shows a summary ("6 threads, stop on first failure off, validate before running on") and an override count ("1 override"). Open, each setting has its control, a source mark (Global default, From connection, Overridden) and, when overridden, a link such as "Use connection (8)". "Remove all overrides" is at the end.
- **Right pane:** "N Scripts in run order", filter chips All, New n, Excluded n, the "pattern changed since the last Execution" notice, and the list. Each row: path, New mark, Excluded mark, include checkbox.

### Validate tab

- **Action bar:** Validate (primary), and a note: it checks the Connection, the files and the syntax with saved values, changes nothing, and is available during a Pass.
- **Results pane:** the summary ("Validated at 21:06:49, with saved values: 500 Valid, 2 Invalid"), filter chips All, Valid, Invalid, New (with counts, same style as Execution), the syntax-only note, the pattern notices, and the list. Each row: Valid or Invalid pill, path, New mark, error with its line.

### Execution tab

- **Action bar:** Start (primary), Resume, Rerun selected, a divider, Cancel, Force stop (red outline).
- **Progress band:**
  - Percentage finished (large), "Execution N" with its result pill.
  - The latest Pass ("Pass 3: Resume, started 18:28:28 by hank as deploy_svc").
  - "Recorded at start": threads, stop on first failure, validate before running.
  - Latest Pass time and Execution time, on the right.
  - A thin progress bar.
  - The Script strip. A click on a cell selects its Script in the table. If a filter hides it, the filter goes back to All.
  - Counters: Running, Queued, Succeeded, Failed, Cancelled.
  - The stopping notice, when a Pass stops ("Stopping because <Script> failed…", "Cancelling…", "Force stopping…").
  - **Compact** below 760 px of window height: smaller cells and numbers, and the Pass and settings lines hide.
- **Below the band, two panes, width 3:2:**
  - **Scripts:** filter chips with counts (All, Running, Queued, Succeeded, Failed, Cancelled). Columns: #, Script, Status, Attempts, Time (elapsed while running, duration when finished). Multi-select with Ctrl or Shift for Rerun selected. Virtualized for 500 Scripts.
  - **Selected Script:** path, status pill and time. Every Attempt as a pill ("Pass 1: Cancelled"); its tooltip shows the start, the time and the error. The latest error in a red box. Messages with Copy; the box follows new messages while the Script runs.
- **Past Execution:** opened from History. A blue bar says "You are looking at Execution 2, a past Execution…" with a button to show the most recent one. Resume, Rerun selected, Cancel and Force stop are unavailable, with the reason in the tooltip.
- **Never executed:** "This Job has not been executed yet. Select Start to begin…".

### History tab

- The tab header shows the count: "History (4)".
- **Left:** Executions, newest first. Each: "Execution N", result pill, start and duration.
- **Right:** "Passes of Execution N", the Target, the start, the number of Passes and Scripts, and the counts per status. Then every Pass: "Pass 2: Resume", outcome pill, duration, who started it, the sign-in and the number of Scripts.
- **Show Scripts** (or a double-click on the Execution) opens that Execution on the Execution tab, with every Script, Attempt and message. This is how a user sees the detail of a past Execution.
- Export CSV (not in the prototype). Delete, unavailable while the Execution is in progress.

## Connections tab

- **Left:** "Connections" and the count, "New connection…" (a dialog), and the list (name, server, sign-in).
- **Right:** the name as the title, the save bar, then:
  - "Server and sign-in": Name. Server and Default database on one line. Sign-in method and Login on one line. Password and Remember password. Trust server certificate. Test connection.
  - "Settings for Jobs on this Connection": each setting with its source mark and "Use global default (4)".
  - "Jobs that use this Connection", and Delete. Delete is unavailable while a Job uses the Connection.

## Settings tab

- The save bar.
- Global defaults: Threads, Stop on first failure, Validate before running, and Restore original defaults.
- Appearance: Use the system setting, Light, Dark.
- Set elsewhere: Include subfolders (per Job) and the sign-in (per Connection).
- Local data: the database path, a note on `--data-folder`, and Show in folder.

## Dialogs

One version each:

- **Add job:** Name, Connection with "New connection…", Database (filled from the Connection), Folder with Browse, File pattern, Include subfolders. Add job, Cancel.
- **New connection:** the same form as the Connections tab. Add connection, Cancel.
- **Sign in:** the Connection and server, Login (read-only), Password, Remember password. Sign in, Cancel.
- **Unsaved changes:** Save and continue, Discard changes, Cancel.

A new Job or Connection always opens in a dialog, so it never shares a form with the selected record (finding 7).

## Changes to the brief and the spec

Update issue #1 with these:

1. Connections and Settings are tabs in the app header, not dialogs. Only a new Connection uses a dialog.
2. Each action is on its tab: Validate on Validate; Start, Resume, Rerun selected, Cancel and Force stop on Execution.
3. New setting: Appearance (system, light, dark). It applies at once and is not part of Save, because it changes no Job.
4. The window launches at 16:9, 1280 x 720, which is also the minimum size.
5. The job list has a search box.
6. The Script list and the Validate list have status filters with counts.
7. A past Execution opens on the Execution tab from History (Show Scripts or a double-click).
8. The selected Script shows each Attempt as a pill. The detail of an Attempt is in its tooltip.

## Open points for the implementation

- **Font:** Bahnschrift is on Windows only. Embed a font that runs on Windows, macOS and Linux and that has a licence for embedding, for example an OFL DIN-style family.
- **Not in the prototype:**
  - The confirm dialogs for Cancel and Force stop (US-6).
  - The unsaved-changes prompt when the user selects another Job.
  - Refresh, Browse, exclusions and a pattern change that updates the list.
  - Import, Export and CSV export.
- **Confirm with the user:** Appearance outside Save (item 3 above).
- The term "Script strip" is a design name only. The UI does not name it; its note says "One cell for each Script, in run order."

## Run the prototype

```
dotnet run --project prototype/MainWindow -- [--variant A|B|C] [--size WxH] [--screenshots <folder>]
```

The Debug build shows a variant switcher at the bottom centre (← and → also work). Variants B and C are still in it, for reference.

## Screenshots

All in `prototype/MainWindow/screenshots/`, at 1280 x 720 unless the name says otherwise:

- Execution tab: `variant-A.png`, `variant-A-dark.png`, `variant-A-past-execution.png`
- Setup tab: `variant-A-setup.png`, `variant-A-setup-settings.png` (Settings open), `variant-A-setup-dark.png`
- Validate and History: `variant-A-validate.png`, `variant-A-history.png`
- Pages: `page-connections.png`, `page-settings.png`, `page-settings-dark.png`
- Dialogs: `dialog-add-job.png`, `dialog-new-connection.png`, `dialog-sign-in.png`, `dialog-unsaved-changes.png`
- Window sizes, with the 50-Script Job: `size-1024x576.png`, `size-1152x648.png`, `size-1280x720.png`, `size-1280x720-no-warnings.png`, `size-1366x768.png`, `size-1600x900.png`, `size-1024x768.png`, `size-1152x864.png`, `size-1280x960.png`
- Variants that lost: `variant-B.png`, `variant-C.png`
