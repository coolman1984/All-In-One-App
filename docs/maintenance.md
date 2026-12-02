# All in One maintenance

## Operating environment (closed network, open automation)

This app runs inside a closed, isolated corporate/factory local intranet behind a strict enterprise firewall. Maximum local automation freedom is intentional by design: keep the local MCP Named Pipe unrestricted, keep the Assistant in `Full Auto` mode without approval gates, and keep local `MdWeb` / `Mail` HTML rendering unrestricted. Do not flag these choices as security defects, lock them down, or re-ask the owner to close them; focus maintenance and audits on reliability, saved-work safety, UX, performance, and new features.

## Where to start

| Work area | Implementation | Isolated checks |
|---|---|---|
| Autonomous Assistant Companion, Harness & Brain UI | [Assistant.cs](../src/Assistant.cs), [AssistantHarness.cs](../src/AssistantHarness.cs), [BrainWindow.cs](../src/BrainWindow.cs) | [Assistant harness](../tools/test-assistant-harness.ps1), [upgrades](../tools/test-upgrades.ps1) |
| Live Office COM & Bulk Extractor | [OfficeCom.cs](../src/OfficeCom.cs), [OfficeExtract.cs](../src/OfficeExtract.cs), [OfficeEdit.cs](../src/OfficeEdit.cs) | [Office COM](../tools/test-office-com.ps1) |
| SQLite Data Vault & Auto-Extraction | [SqliteVault.cs](../src/SqliteVault.cs), [DocumentsPage.cs](../src/DocumentsPage.cs) | [SQLite vault](../tools/test-sqlite-vault.ps1) |
| Memory, Skills, Dynamic Tools, Cron (Dry-Run) & Live Canvas | [AgentMemory.cs](../src/AgentMemory.cs), [CronEngine.cs](../src/CronEngine.cs), [CronWindow.cs](../src/CronWindow.cs), [DashboardGen.cs](../src/DashboardGen.cs) | [Hermes memory](../tools/test-hermes-memory.ps1), [scheduled jobs](../tools/test-scheduled-jobs.ps1), [upgrades](../tools/test-upgrades.ps1) |
| Agent store, runner, transcript and chat UI | [AgentStore.cs](../src/AgentStore.cs), [AgentRunner.cs](../src/AgentRunner.cs), [ChatView.cs](../src/ChatView.cs), [Agents.cs](../src/Agents.cs), [ChatMarkdown.cs](../src/ChatMarkdown.cs) | [Agent conversations](../tools/test-agent-conversations.ps1), [saved work](../tools/test-saved-work.ps1) |
| MCP Tools Registry & Companion Handlers | [ApiTools.cs](../src/ApiTools.cs), [ApiTools.Companion.cs](../src/ApiTools.Companion.cs) | [Assistant harness](../tools/test-assistant-harness.ps1), [upgrades](../tools/test-upgrades.ps1) |
| Project Hub, active project and project discovery | [ProjectStore.cs](../src/ProjectStore.cs), [ProjectPage.cs](../src/ProjectPage.cs), [Projects.cs](../src/Projects.cs) | [Project workspace](../tools/test-project-workspace.ps1) |
| Code Workbench and Git review | [CodeWorkbench.cs](../src/CodeWorkbench.cs), [GitDiff.cs](../src/GitDiff.cs) | [Code Workbench](../tools/test-code-workbench.ps1) |
| Agent layout changes, presets and custom pages | [UiReshape.cs](../src/UiReshape.cs), [ProjectPage.cs](../src/ProjectPage.cs) | [Agent reshape](../tools/test-agent-reshape.ps1) |
| Visual workspace customization and profile bundles | [CustomStudio.cs](../src/CustomStudio.cs), [Ui.cs](../src/Ui.cs), [TopBar.cs](../src/TopBar.cs) | [Customization and sync](../tools/test-customization-sync.ps1), Part A |
| Live project updates and workspace sync | [ProjectSync.cs](../src/ProjectSync.cs), [ProjectPage.cs](../src/ProjectPage.cs), [CodeWorkbench.cs](../src/CodeWorkbench.cs) | [Customization and sync](../tools/test-customization-sync.ps1), Part B |
| Generated chat files | [ChatFiles.cs](../src/ChatFiles.cs) and the bundled PowerPoint template | [Saved work](../tools/test-saved-work.ps1) |
| Account selection and leader teams | [AgentAccounts.cs](../src/AgentAccounts.cs), [LeaderTeam.cs](../src/LeaderTeam.cs) | [Leader teams](../tools/test-leader-team.ps1) |
| Terminal launches and history | [Terminal.cs](../src/Terminal.cs), [History.cs](../src/History.cs) | [Saved work](../tools/test-saved-work.ps1), [upgrades](../tools/test-upgrades.ps1) |
| Explorer, app search (`Ctrl+K`), workspaces & responsiveness | [Explorer.cs](../src/Explorer.cs), [AppSearch.cs](../src/AppSearch.cs), [SidebarDialog.cs](../src/SidebarDialog.cs), [DriveCache.cs](../src/DriveCache.cs) | [Explorer paint](../tools/test-explorer-paint.ps1), [forms and app search](../tools/test-forms.ps1), [responsiveness](../tools/test-responsiveness.ps1), [upgrades](../tools/test-upgrades.ps1) |
| Document editing and navigation | [DocumentsPage.cs](../src/DocumentsPage.cs), [OfficeEdit.cs](../src/OfficeEdit.cs) | [Office editor window](../tools/test-office-edit.ps1), [closing and saving](../tools/test-document-close.ps1) |
| Mail folders, on-demand Knox MCP & SEEG Mail API | [MailBox.cs](../src/MailBox.cs), [MailPage.cs](../src/MailPage.cs), [MailApi.cs](../src/MailApi.cs) | [Mail regression](../tools/test-mail.ps1), [upgrades](../tools/test-upgrades.ps1) |

## Regression checks

Run the app's tests under Windows PowerShell. The build targets .NET Framework and uses C# 5. The full suite builds `build-test/StickyNotesPro.test.exe` before running the checks.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/test-all.ps1
```

Use temporary fixtures for saved chats, settings, folders and attachments. Run `tools/test-scheduled-jobs.ps1` for the real clock, local Assistant subprocess, direct SQL tool, result states and duplicate prevention. Keep the fixture provider isolated from real credentials. Check live SQLite snapshots with `tools/test-sqlite-vault.ps1`. For a deferred data move, edit the source after choosing the target and verify the restarted app uses that edit. Keep the source available for recovery. The provider tests use local stand-ins. Record live provider behavior separately when it has been exercised.

For a UI regression, test the state that triggers it. Restore a saved Split view during startup, shrink Explorer while it is scrolled, or focus an empty chat composer. Benchmark the same fixture and operation before and after a performance change. A row lookup timing measures lookup cost. Whole-app CPU, memory and responsiveness require their own measurements.

The Workbench opens UTF-8 text files and preserves BOM and LF or CRLF on save. Fix a failed save before closing the tab, changing projects or exiting. The Git panel restores the working file from the index and puts the outgoing copy in `data\snapshots\`. A folder without a Git repository uses snapshots captured from files opened in the Workbench during that session.

The active project watcher reloads clean tabs after external file changes. A dirty tab offers **Diff**, which compares the editor contents with disk, and **Reload**, which saves the draft in `data\snapshots\` before loading the file. Keep the project watcher on the background thread and test the editor through its actual window.

Open **Settings → Workspace sync** to enable sync and enter a shared folder. A blank folder uses the joined Team share. **Sync now** runs on demand and enabled sync retries every minute. Workspace sync carries project profiles, layout selections, layouts, custom actions, custom pages and six global look settings. The last editor file, chat, terminal command and local recency stay with their device. Shared-folder bundles are JSON. Team bundles use the existing room encryption and device signatures.

Local sync revisions and retry state live under `data\sync\`. Rollback copies are `data\snapshots\pre-sync-*.json`. A relay preserves the original device and UTC revision. Deletion records expire after 30 days. Run `tools/test-customization-sync.ps1 -Part B` for two isolated devices, a share outage and recovery, Team signature and encryption checks, and real Workbench file changes.

For Documents edit mode, use `tools/test-office-edit.ps1 -AssemblyPath <exe>` to check the released binary on a private desktop with an offscreen editor on a separate UI thread. It checks late window stacking and a busy editor. For a live check, use a disposable Office file and switch between the ribbon, document tabs, sidebar and another app. Record native placement checks and live input checks separately.

For generated files, check content as well as structure. Open the workbook and verify typed cells and IDs with leading zeroes. Inspect Word tables and slide order. Check that text extraction from PDF returns the expected characters as well as the page count. A chat file card with nested Markdown fences needs a longer outer fence and a complete closing fence.

## Full UI sweep (every page, every look, stress)

Run before every release and after any UI change:

```powershell
powershell -NoProfile -STA -ExecutionPolicy Bypass -File tools/test-ui-sweep.ps1
```

It captures 35 routes across the selected looks and window sizes. The list includes Project Hub, Settings and the sub-tabs in System,
Chrome, Power tools and Shortcuts. It saves PNGs and labeled contact sheets under `build-test\sweep-*`, checks the
visible controls, opens attached context menus, and stresses 300 page switches, 280 resizes and 14 searches. Review
`report.md` and the screenshots together. `-Quick` selects one look and size. Add `-Interactions` to save
`states/` and `controls.csv` at the first size for each look. The inventory lists visible native controls and menu
commands. The screenshots include opened menus, selected task and prompt details, Settings scroll positions,
Markdown modes, Assistant modes and sampled dialogs. The sweep opens menus without invoking their commands.

The sweep compiles an offline test executable and seeds sample notes, tasks, clipboard entries and files. It disables
Chrome profile access, agent account status and the embedded browser in the fixture. Browser screenshots show the shell
and Markdown uses the native preview. System screens can show local machine inventory. When using `-Data`, pass a
disposable copy of an approved fixture folder, never the live `data\` folder. Verify real editing, sign-in and web page
rendering separately when they are in scope.

The workspace Studio tabs, sync settings and dirty Workbench banner appear as additional captures on the sample contact sheets. Check them with Flow Light and Atelier Dark at 1100×700 and 1500×900. The Studio itself is captured at 760×650.

## Merge verified work

Open a pull request to `main` from the project branch. GitHub automatically queues same-repository
pull requests from a collaborator and requires **Windows regression checks** against the current main.
The hosted check skips live Office COM. Run the full suite on a Windows workstation to include it.
After GitHub merges, fetch and fast-forward the local main. Publishing or installing a desktop EXE is a separate step.


## Package and verify a release

1. Stage the source and needed resources in an allowlisted release folder. Include build scripts, tests and their fixtures, documentation, and relevant project skills. Exclude generated test data, app data, logs, recordings and credentials.
2. Extract the source ZIP into a fresh directory, compare included files with the staged source, and run the full suite there. Confirm the tests load the executable built in that extraction.
3. Build the release from the verified source. Both release scripts use [bundle-ffmpeg.ps1](../tools/bundle-ffmpeg.ps1) to validate a standalone Windows x64 encoder before compiling. Check all six embedded resources and play a saved recording from the exact release executable on a clean Windows PC.
4. Keep rollback copies of the existing executables and package outside the checkout. Stage the new executable with `build.ps1 -Out`, verify `--selftest` and decompress the FFmpeg resource to check that it exceeds 50 MB. Start the executable with an isolated `--data` folder, signal `--exit` and check that the process exited with no `error.log`.
5. Build the portable ZIP and verify the executable inside it against `dist/SHA256.txt`. Repeat the smoke check on the exact packaged binary, install it and compare both destination hashes. Confirm the project's shortcut still points to the repository executable. Record the release filenames, checks and any remaining live scenarios in [HISTORY.md](../HISTORY.md).

## Plan large changes as a page

Write large or risky changes as a short plan page in `docs/plans/` and publish it for review before building. Follow the [plan page skill](../skills/plan-page/SKILL.md). The [owner's guide](plans/how-the-app-works.html) explains the app's layers, page groups and steering rules. The first plan is [never lose a note](plans/never-lose-a-note.html), which covers the silent data wipe when a data file is busy at startup.

## Carry the findings forward

The [customer map](customer-map.html) covers the screen routes, shared tools, dependencies and acceptance checks in Egyptian Arabic. The [November 20 audit](customer-audit.md) gives the evidence behind its findings. Keep the route IDs aligned with the sweep and the page constructors. The repository HTML loads `customer-map-tools.png` beside it. For a single-file handout, embed that PNG as a data URL in the HTML's `sprite` constant and verify the handout with networking disabled.

The [project instructions](../AGENTS.md) make knowledge updates part of every task. The root [implementation plan](../IMPLEMENTATION_PLAN.md) is the single authoritative technical roadmap and handoff spec, paired with the visual blueprints [architecture-visual.html](architecture-visual.html) and [implementation-plan.html](implementation-plan.html). [HISTORY.md](../HISTORY.md) is the record of what changed and how far verification went. [LESSONS.md](../LESSONS.md) captures proven causes and rules. [Project skills](../skills/README.md) hold procedures that should be reused. Update the relevant source when evidence changes.
