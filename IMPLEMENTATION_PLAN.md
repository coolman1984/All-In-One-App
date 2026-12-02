# All in One — Master Architecture & Agent Handoff Specification ("الـ Agent العام")

> **Single Source of Truth:** Always update THIS root file (`IMPLEMENTATION_PLAN.md`) after every phase or architectural change. Never duplicate the master plan elsewhere.
>
> **Target Audience:** Designed both for the owner (clear Arabic overview + [docs/architecture-visual.html](docs/architecture-visual.html)) AND as a **complete, self-contained engineering handoff blueprint** so any AI coding agent (**Claude Code / Opus 5.5 / Codex Sol 6.2 / Antigravity**) can resume mid-project with 100% fidelity to our vision, exact C# 5 APIs, SQLite schema, COM invariants, performance budget, and design craft standards.

---

## 0. End-State Vision & Non-Negotiable Owner Rules

### End-State Goal ("Zero-Exit Native Windows Super-Workspace")
Turn **All in One** into an ultra-fast, native Windows desktop workspace where the user **never needs to leave the app**, powered by an **Active, Proactive, Autonomous Companion ("الـ Agent العام")** docked on the right across every page — completely independent from the coding `Agents` page — that:
1. **Sees all 20 pages live** (`PageContext` + `app_screenshot`) and **flips pages autonomously** so the user watches it work alongside them.
2. **Supports `Solo`, `Council`, and `Leader Team`** right inside the side companion, with full MCP app access for every member.
3. **Controls Excel, Word, and PowerPoint live via COM** (100% compatible with **NASCA DRM** protected corporate files).
4. **Automatically extracts data** from every opened/previewed Office or PDF file in the background via COM into a permanent, ultra-fast native Windows **`SQLite` database (`data\vault.db`)**, enabling instant cross-report **`SQL JOIN`s** even after files are closed.
5. **Never forgets and improves itself** via a combined **Hermes Agent + OpenClaw + DeepSeek Harness** architecture (3-Tier Prompt Builder, Frozen Memory Snapshots, Daily Logs, `FTS5` + Temporal Decay + MMR session search, Self-Improving `SKILL.md`, Dynamic Tool Registry + Creator Mode `tool_create`, Context Compaction + Memory Flush, Auto Account/Model Fallback, `Cron` + `HEARTBEAT.md` + `GOALS.md` with 0-token pre-checks and alert deduplication).
6. **Renders studio-grade Visual Explanations & Live Canvas views** in the embedded `Browser` as its **primary Visual Communication Channel** (`SOUL.md` + `AssistantHarness.cs` + `canvas_update`, strictly following [skills/anti-slop-web-design/SKILL.md](skills/anti-slop-web-design/SKILL.md) — Obsidian Dark + Warm Drafting Paper, interactive SVG diagrams, animated flows, minimal Egyptian Arabic labels, ZERO AI slop!).
7. **Records any human workflow once (`WorkflowRecorder.cs`)** using lightweight Semantic UIA Events + Smart Keyframe JPEGs (NO heavy video) and compiles it into native COM/SQL/CDP/UIA code + `SKILL.md` + Dynamic Tool (**100% automated forever**).

### Non-Negotiable Rules
1. **Closed Corporate Network & Open Automation:** Runs inside an isolated corporate/factory local intranet behind a strict enterprise firewall. **NEVER** add MCP ACL lock-downs, confirmation prompts, Assistant restrictions, or `MdWeb`/`Mail` HTML sanitizers, and **NEVER** ask the owner to close them.
2. **Zero-Bloat & Self-Contained Single-EXE Budget:** Native **C# 5 / .NET Framework 4.8** (`csc.exe`, `/platform:x64`) + built-in Windows **`winsqlite3.dll`** ONLY. Every user-facing feature must work immediately when double-clicking `AllInOne.exe` on a clean PC with **zero extra installs** (verify all 6 embedded resources including real standalone `ffmpeg.exe.gz` — NEVER a Scoop `.shim` stub! — plus WebView2 DLLs, `marked.umd.js`, `ChatSlides.pptx`, and zero runtime dependency on Python/Node/Vector DBs).
3. **Automatic Documentation & GitHub `main` Sync:** Every agent MUST update `IMPLEMENTATION_PLAN.md`, `HISTORY.md`, `LESSONS.md`, relevant `skills/*/SKILL.md`, and `docs/architecture-visual.html` automatically, and open a pull request to `main` after each verified milestone. GitHub automatically merges same-repository collaborator pull requests when the required Windows check passes. Fast-forward local `main` after the merge.
4. **C# 5 Compiler Guard:** NO `$""` string interpolation, NO `?.` null-conditional, NO `out var`, NO `=>` expression-bodied members, NO `nameof`, NO tuples, NO pattern matching.
5. **Anti-AI-Slop UI Craft:** Every generated HTML/Dashboard/Canvas MUST follow [skills/anti-slop-web-design/SKILL.md](skills/anti-slop-web-design/SKILL.md) (committed studio aesthetic, OKLCH palettes, custom interactive SVG/Canvas, spring-physics animations, minimal scannable text, mandatory critique pass).

---

## 1. Handoff Protocol & Where to Search (For Future Agents: Claude / Codex / Opus)

### Start-of-Session Checklist (Do First, Every Time)
1. Read: `AGENTS.md`, `CLAUDE.md`, top of `HISTORY.md`, `LESSONS.md`, and this `IMPLEMENTATION_PLAN.md`.
2. Read the 3 installed craft skills when relevant:
   - `skills/anti-slop-web-design/SKILL.md`
   - `skills/workflow-to-automation/SKILL.md`
   - `skills/proactive-companion/SKILL.md`
   - `skills/all-in-one-maintenance/SKILL.md`
3. Check current workspace state: `git status --short` and check the Phase Status table in Section 4 below.
4. Verify compiler baseline before editing: `powershell -NoProfile -ExecutionPolicy Bypass -File tools\test-build.ps1`.

### External Research Reference Map (If an Agent Needs Deep Reference Patterns)
| Source Repo / System | Exact Modules & Patterns Adopted (Native C# Adaptation) | Explicitly Rejected (Zero-Bloat Rule) |
|---|---|---|
| **`github.com/NousResearch/hermes-agent`** | `agent/prompt_builder.py` (3-Tier `Stable→Context→Volatile`), `MEMORY.md`/`USER.md`/`SOUL.md` Frozen Snapshot + `memory_tool`, `state.db` `SQLite FTS5` `session_search`, `skill_manage` + Progressive Disclosure, `agent/context_compressor.py` (Memory Flush + boundary-safe compaction), `fallback_providers` (Auto Account/Model Fallback), `cron/scheduler.py` (`[SILENT]` pre-check), `delegate_task`, `todo` | External messaging gateways (Telegram/Slack), Docker/container sandboxes |
| **`github.com/openclaw/openclaw`** | `HEARTBEAT.md` + `HEARTBEAT_OK` (idle-only proactive checks), `memory/YYYY-MM-DD.md` (auto-load today + yesterday), `TOOLS.md` + Lean Subagents (strip persona/memory for workers), `BM25 + Temporal Decay + MMR` ranking, `sessions_spawn` (non-blocking async + `maxSpawnDepth=2`), `Live Canvas` (in embedded `WebView2` Browser) | Node.js Gateway Daemon (port 18789), local Vector DB / embedding models |
| **`github.com/deepseek-ai/deepseek-harness`** (`dsh`) | Dynamic Tool Registry (`data\assistant\tools\*.json` hot-loaded into MCP without rebuild), Creator Mode (`tool_create` agent builds/tests/registers tools in chat), Event-Sourced `Session→Turn→Step` log in SQLite (Fork/Rollback/Crash Recovery), Full-Duplex concurrent tool execution | Node.js / TypeScript `Cordis` runtime |
| **`github.com/microsoft/skill-recorder`** | Multi-signal lightweight capture (Window/App + UIA + URL + Clipboard + Low-rate Keyframe JPEGs) → Intent generalization to native code/COM/SQL/CDP + `SKILL.md` instead of brittle coordinate macros | Electron runtime, 30fps raw video encoding |
| **`github.com/obra/superpowers`** & **`github.com/anthropics/skills`** | Progressive-disclosure `SKILL.md` structure (`SKILL.md` + `references/` + `scripts/`), explicit plan → execute → `verification-before-completion` gates, studio-grade `frontend-design` anti-slop craft | — |
| **Impeccable** (Paul Bakaus) & **ui-ux-pro-max** | OKLCH perceptual palettes, deliberate typography, spring motion (`cubic-bezier(0.22,1,0.36,1)`), `/critique` → `/polish` self-review loop | Heavy external design frameworks when clean native HTML/SVG renders in <30ms |
| **2026 Proactive Agents** (OpenAI Dots, xAI Grok Bot, Claude Code Routines/Daemons) | Standing `GOALS.md`, 0-token local hash/SQL pre-check before waking any LLM, rolling `alert_dedup` hashes (never nag twice), two-clock scheduling (recurring routines + dynamic one-shot self-follow-ups) | Cloud VMs, mandatory human approval gates |

---

## 2. Detailed Technical Architecture & Code Blueprint

### Layer 1: Standalone "الـ Agent العام" + Deep Harness (`src/AssistantHarness.cs`, `src/Assistant.cs`, `src/Agents.cs`)
- **Status:** Phase 1 core DONE ✓; Phase 3 adds 3-Tier Prompt Builder + `AgentMemory.cs` + Compaction + Auto Fallback + `Lean Subagents`.
- **Chat Isolation:**
  - `AssistantHarness.StorageDir` = `<Store.Dir>\assistant` (default `I:\ALL In One\data\assistant`).
  - `AssistantHarness.ChatsDir` = `<Store.Dir>\assistant\chats`.
  - `AgentStore` routes `Collection == "Assistant"` saves/drafts/deletes to `AssistantHarness.ChatsDir`, reads both folders on load (dedup preferring assistant dir), and `ChatHistory` + `AgentsPage` exclude Assistant chats completely.
- **Modes (`Solo` / `Council` / `Leader`):**
  - `AssistantPanel` header exposes 1-click `Solo`, `Council`, `Leader`, `Team…`, `Workspace` buttons + live 1-line `Seeing: <page> · <detail>` status strip wired to `AssistantHarness.Activity`.
  - `ChatPane.StartMember()` wraps Council and Leader Team prompts via `AssistantHarness.WrapTeamPrompt(Chat, prompt)` so EVERY leader and worker inherits MCP + Live Context (with `Lean Subagents` mode in Phase 3 stripping `SOUL.md` from workers to save tokens).
- **3-Tier Prompt Assembly (Phase 3 upgrade inside `AssistantHarness.cs` — shared by Assistant AND `Agents` page opt-in):**
  1. **Tier 1 — Stable (Cache-Pinned):** Identity (`SOUL.md`, omitted for Lean Subagents) + Open-Automation rules + MCP tool registry summary + `TOOLS.md`.
  2. **Tier 2 — Project Context:** Auto-read `CLAUDE.md` / `AGENTS.md` from active folder + brief git branch/status when in a repo.
  3. **Tier 3 — Volatile:** Frozen Session Snapshot (`USER.md`, `MEMORY.md`, `GOALS.md`, today + yesterday `daily\YYYY-MM-DD.md`), compact Skills Index (name + 1-line description ONLY — `Progressive Disclosure`), active `todo_plan`, and live 20-page `PageContext`.
- **Smart Context Compaction + Auto Fallback (Phase 3):**
  - Before a chat exceeds ~75% context window (tracked via `AgentLimits` / message char budget): flush durable facts to `MEMORY.md` / daily log first, preserve last N turns (`protect_last_n = 6`), summarize middle turns safely without splitting tool call/result pairs.
  - Auto Fallback Chain: when `AgentRun` detects rate-limit / quota / transient failure (reusing `AgentLimits` + `AgentAccounts`), automatically retry on the configured fallback account or backup model while preserving conversation history.

### Layer 2: Live 20-Page Awareness & Autonomous Navigation (`src/MainForm.cs`, `src/Explorer.cs`, `src/DocumentsPage.cs`, `src/Browser.cs`)
- **Status:** Phase 1 DONE ✓ (Phase 4 adds `app_screenshot` + Explorer write ops + Browser CDP).
- `MainForm.PageContext()` reads **in-memory state ONLY** (zero disk/network/WMI stalls on UI thread!) across all 20 pages, always supplying cross-page state (`page`, `loaded_pages`, `documents_current`, `documents_tabs`, `documents_editing`, `explorer_folder`, `explorer_selected`, `browser_title`, `browser_url`, `markdown_note`).
- Navigation MCP tools (`open_page`, `document_open`, `document_switch`, `document_save`, `explorer_open`, `browser_open`, `markdown_open`, `terminal_open`) flip screens live and call `AssistantHarness.Report(...)`.

### Layer 3: Live Office COM Control + Background NASCA-Safe Extractor (`src/OfficeCom.cs`, `src/OfficeEdit.cs`)
- **Status:** Implemented. Customer Office/NASCA acceptance still requires the corporate Windows environment.
- **Why COM:** Corporate files are **NASCA DRM** encrypted on disk (`<## NASCA` header). Calling Office via `COM` lets authorized Excel/Word/PowerPoint decrypt in RAM transparently.
- **Live Controls (operate on `OfficeEdit.ComApp` / `OfficeEdit.ComDoc`):**
  - Excel: `excel_info`, `excel_read` (single bulk `UsedRange.Value2` call; handle 1-based `object[,]` and single-cell scalar), `excel_write` (bulk 2D array; supports `=` formulas), `excel_formula`, `excel_sheet_add`, `excel_format` (RGB `#RRGGBB` → OLE BGR int, bold, number format, AutoFit).
  - Word: `word_read` (paragraphs + tables), `word_write` (`append`, `replace`, `insert_table`).
  - PowerPoint: `ppt_read` (slides, titles, texts, tables, speaker notes), `ppt_write` (edit or add slide).
- **Background Extractor (`OfficeCom.ExtractFile(path)`):**
  - Dedicated `ApartmentState.STA` worker thread with `CultureInfo("en-US")`.
  - Non-DRM `.csv` → direct RFC-4180 parser (zero COM).
  - Excel / DRM `.csv` → hidden `Excel.Application` (`Visible=false`, `DisplayAlerts=false`, `ScreenUpdating=false`, `EnableEvents=false`), ReadOnly open, bulk `UsedRange.Value2` per sheet, `Close(false)`, `Quit()`, `Marshal.FinalReleaseComObject`.
  - Word → hidden `Word.Application`, ReadOnly open, paragraphs + tables, `Close(0)`, `Quit(0)`.
  - PowerPoint → check `Process.GetProcessesByName("POWERPNT").Length == 0` BEFORE spawning (`startedByUs`); open `ReadOnly=-1, WithWindow=0`; close ONLY this presentation; `Quit()` ONLY if `startedByUs` and `Presentations.Count == 0`.
  - PDF → hidden `Word.Application` with `ConfirmConversions=false` AND PDF warning suppression (`DisableConvertPdfWarning` / strict STA timeout killing only the spawned hidden PID if a modal stalls) + clean fallback for image-only PDFs via `Snip.cs` Windows OCR.

### Layer 4: Native Windows `SQLite Vault` + Hermes/OpenClaw/DeepSeek Persistence (`src/SqliteVault.cs`, `src/AgentMemory.cs`, `src/CronEngine.cs`)
- **Status:** Implemented. Scheduled action execution is now part of the workflow completion pass.
- **Zero-Dependency P/Invoke (`src/SqliteVault.cs`):**
  - Loads `C:\Windows\System32\winsqlite3.dll` (verified present on Windows 10/11, 0 KB exe overhead).
  - Database file: `<Store.Dir>\vault.db` (default `I:\ALL In One\data\vault.db` — persists permanently, automatically included in Backups & Move Data Folder).
  - Startup PRAGMAs: `PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY; PRAGMA busy_timeout=5000;`.
  - **Core Schema:**
    ```sql
    CREATE TABLE IF NOT EXISTS vault_docs (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      path TEXT UNIQUE NOT NULL,
      file_name TEXT NOT NULL,
      kind TEXT NOT NULL,
      is_drm INTEGER NOT NULL DEFAULT 0,
      file_size INTEGER NOT NULL,
      modified_ticks INTEGER NOT NULL,
      extracted_utc TEXT NOT NULL,
      sheet_count INTEGER NOT NULL DEFAULT 0,
      row_count INTEGER NOT NULL DEFAULT 0,
      summary TEXT,
      full_text TEXT
    );
    CREATE TABLE IF NOT EXISTS vault_tables (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      doc_id INTEGER NOT NULL REFERENCES vault_docs(id) ON DELETE CASCADE,
      sheet_name TEXT NOT NULL,
      sql_table TEXT UNIQUE NOT NULL,
      columns_json TEXT NOT NULL,
      row_count INTEGER NOT NULL
    );
    CREATE VIRTUAL TABLE IF NOT EXISTS vault_fts USING fts5(doc_id UNINDEXED, file_name, sheet_name, content);
    CREATE TABLE IF NOT EXISTS session_msgs (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      chat_id TEXT NOT NULL,
      scope TEXT NOT NULL, -- 'assistant' | 'agents'
      role TEXT NOT NULL,
      agent TEXT,
      text TEXT NOT NULL,
      time_ticks INTEGER NOT NULL
    );
    CREATE VIRTUAL TABLE IF NOT EXISTS session_fts USING fts5(msg_id UNINDEXED, chat_id UNINDEXED, scope UNINDEXED, text);
    CREATE TABLE IF NOT EXISTS step_events (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      chat_id TEXT NOT NULL,
      turn_idx INTEGER NOT NULL,
      step_idx INTEGER NOT NULL,
      kind TEXT NOT NULL, -- 'user'|'tool_call'|'tool_result'|'agent'|'checkpoint'
      tool_name TEXT,
      payload_json TEXT,
      time_ticks INTEGER NOT NULL
    );
    CREATE TABLE IF NOT EXISTS alert_dedup (
      hash TEXT PRIMARY KEY,
      source TEXT NOT NULL,
      first_seen_utc TEXT NOT NULL,
      last_seen_utc TEXT NOT NULL
    );
    ```
  - **Real Per-Sheet SQL Tables:** Every extracted Excel sheet creates/replaces a sanitized SQL table `data_<docId>_<slug>` with typed/text columns (`TEXT` / numeric affinity) so the Assistant can run **arbitrary cross-report `SQL JOIN`s** (`SELECT a.*, b.* FROM data_1_sales a JOIN data_2_stock b ON a.sku = b.sku`) in < 5 ms even after files are closed!
  - **Auto-Extraction Hook:** `DocumentsPage.Show(path)` enqueues `SqliteVault.QueueExtract(path)` on a single background STA worker. If `vault_docs` already matches `(path, file_size, modified_ticks)`, returns immediately (0 ms, no Office launch!). Updates `AssistantHarness.Report("Indexed Report.xlsx (3 sheets, 1,420 rows) -> vault.db")`.
  - **Hybrid Ranking (`session_search`):** Query `session_fts` with `bm25(session_fts)` → apply **Temporal Decay** (`score * exp(-ageDays / 30.0)`) + **MMR deduplication** (Jaccard token similarity filter > 0.75) in C# (0 MB overhead!).
  - **MCP Tools (`ApiTools.cs`):**
    - Vault: `vault_list`, `vault_extract`, `vault_schema`, `vault_query` (full SQL including `JOIN`), `vault_search` (`FTS5`).
    - Memory & Skills (`AgentMemory.cs`): `memory_manage` (`read`/`add`/`replace`/`remove`/`daily_log`), `session_search`, `skill_manage` (`list`/`read`/`save`/`patch`/`delete`), `tool_create` / `tool_list` / `tool_delete` (Dynamic Tool Registry in `data\assistant\tools\*.json`, hot-registered into `ApiTools`!), `todo_plan`.
    - Proactive Engine (`CronEngine.cs`): `cron_manage` (`list`/`create`/`update`/`delete`/`run_now`/`follow_up`), `heartbeat_status` (`GOALS.md` + `HEARTBEAT.md` + `HEARTBEAT_OK` + `FileSystemWatcher` Event Hooks).

### Layer 5: `Live Canvas` Dashboards + `WorkflowRecorder` + Full PC Control (`src/DashboardGen.cs`, `src/WorkflowRecorder.cs`, `src/ApiTools.cs`)
- **Status:** `DashboardGen.cs` in Phase 3; `WorkflowRecorder.cs` + full PC control in Phase 4.
- **`src/DashboardGen.cs` (OpenClaw Live Canvas):**
  - Stores interactive HTML dashboards under `<Store.Dir>\dashboards\<slug>.html`.
  - MCP tools: `dashboard_publish` (`slug`, `title`, `html`, `open=true`), `canvas_update` (live updates active canvas in Browser without flicker), `dashboard_list`.
  - Harness automatically injects `skills/anti-slop-web-design/SKILL.md` rules whenever generating dashboards/visuals!
- **`src/WorkflowRecorder.cs` (Show-Me-Once → 100% Automated — `microsoft/skill-recorder` + `obra/superpowers`):**
  - Zero overhead when idle. When `record_start` (or UI button) is active:
    - Installs lightweight mouse/keyboard hook ONLY during recording.
    - On clicks: queries `UIAutomationClient` (`AutomationElement.FromPoint`) for `ProcessName`, `WindowTitle`, `ControlType`, `AutomationId`, `Name` + enriches with All in One context (Explorer selection, Excel cell, Browser URL/selector) → writes compact JSON line to `data\assistant\recordings\<id>\events.jsonl`.
    - Captures small compressed keyframe JPEG (~40 KB with click reticle) ONLY on click/window change.
    - On `record_stop`: returns manifest to **الـ Agent العام** which applies `skills/workflow-to-automation/SKILL.md` to strip noise, upgrade clicks to native COM/SQL/CDP/UIA, generate `SKILL.md` + Dynamic Tool (`tool_create`), and verify!
- **Two New Studio App Designs (Light + Dark each) + Full Visual Screenshot Anti-Slop Audit (Phase 4):**
  - Inspect `src/Ui.cs`, `src/LookPicker.cs`, `src/SettingsForm.cs`, `src/TopBar.cs`, `src/MainForm.cs`, `src/Dashboard.cs`, and `src/NexusBoard.cs` to preserve the exact existing Look Picker architecture (`Flow`, `SerQ`, `Soft`, `Nexus`, `Classic`).
  - Add 2 new studio-crafted designs inspired by [skills/anti-slop-web-design/SKILL.md](skills/anti-slop-web-design/SKILL.md), each with full Light & Dark palettes:
    1. **`atelier` ("Atelier" — Obsidian & Warm Drafting Paper):** Light (`#F4F0E8` warm paper, `#FCFAF5` cards, `#16181D` ink, `#D94822` Signal Vermilion accent) + Dark (`#0C0E13` Obsidian, `#13161F` cards, `#F1EFE9` ink, `#FF6238` Signal Vermilion accent).
    2. **`nordic` ("Nordic" — Porcelain Sage & Carbon Emerald):** Light (`#F2F5F3` cool mist, `#FFFFFF` cards, `#14211C` pine ink, `#0D8A64` Emerald accent) + Dark (`#0D1311` carbon pine, `#141D1A` cards, `#ECF3F0` ink, `#20C997` Telemetry Emerald accent).
  - Run `tools/test-ui-sweep.ps1` across all 33 screens (including both new themes in Light & Dark), **visually inspect the generated PNG contact sheets & screenshots**, catch every AI-slop / contrast / clipping / dark-mode defect across all screens, and fix them cleanly before building `AllInOne.exe`.

- **Remaining Zero-Exit PC Tools (Phase 4):**
  - `explorer_list`, `explorer_action` (`rename`/`copy`/`move`/`mkdir`/`delete_recycle`)
  - `system_processes`, `system_drives`, `process_kill`, `browser_cdp` (raw WebView2 `CallDevToolsProtocolMethodAsync`), `chrome_bookmarks`, `tagged_list`, `tagged_add`, `activity_recent`, `snip_ocr`, `app_screenshot`
  - `uia_inspect`, `uia_action` (native Windows UI Automation for SAP/ERP/Outlook/external apps)
  - `sessions_spawn` (non-blocking async subagent runner with `maxSpawnDepth = 2` + `sessions_status`)

---

## 2.5 Self-Contained Single-EXE Architecture & Packaging (`build.ps1` + `tools/make-dist.ps1`)

### Packaging Goal (Zero-Install Clean-PC Experience)
A user on a clean 64-bit Windows 10/11 PC MUST be able to copy `AllInOne.exe`, double-click it, and have **every feature work immediately with zero manual installs**.

### Exact 6 Embedded Manifest Resources inside `AllInOne.exe`
1. `webview2.Microsoft.Web.WebView2.Core.dll` — managed WebView2 Core SDK assembly.
2. `webview2.Microsoft.Web.WebView2.WinForms.dll` — WinForms WebView2 control assembly.
3. `webview2.WebView2Loader.dll` — native WebView2 x64 loader (unpacked on first use to `%LocalAppData%\AllInOne\webview2` via `Browser.cs` `AppDomain.AssemblyResolve` hook).
4. `md.marked.js` — `lib\markdown\marked.umd.js` for 100% offline Markdown rendering (`MdWeb.cs`).
5. `ChatSlides.pptx` — bundled PowerPoint export template (`ChatFiles.cs`).
6. `tools.ffmpeg.exe.gz` — real standalone ~212 MB `ffmpeg.exe` gzip-compressed (~83 MB, cached in `build-cache\ffmpeg.exe.gz`, unpacked on first use to `%LocalAppData%\AllInOne\tools`).
   - **CRITICAL GUARD (`LESSONS.md`):** Both `build.ps1` and `tools/make-dist.ps1` MUST dereference Scoop `.shim` files when locating `ffmpeg.exe` and MUST NEVER pack a 0.13 MB shim executable. Verify `tools.ffmpeg.exe.gz` decompressed size > 50 MB!

### Built-In OS Capabilities Leveraged at 0 KB Extra Cost
- **`C:\Windows\System32\winsqlite3.dll`** (Windows 10/11 native SQLite 3.53+ with WAL & FTS5) → powers `SqliteVault.cs` (`data\vault.db`).
- **Windows 11 WebView2 Runtime** (preinstalled on modern Windows) → powers `Browser.cs`, `MdWeb.cs`, `DashboardGen.cs`.
- **Windows `Windows.Media.Ocr.OcrEngine`** → powers `Snip.cs` OCR and fallback OCR for image-only PDFs.
- **Windows `UIAutomationClient`** → powers Phase 4 `WorkflowRecorder.cs` and `uia_*` control tools.
- **Installed Microsoft Office COM** (`Excel.Application`, `Word.Application`, `PowerPoint.Application`) → transparent decryption & live control for **NASCA DRM** corporate documents (`OfficeEdit.cs`, `OfficeCom.cs`).

### Mandatory Phase 4 Post-Build Release Checks
1. Inspect `Assembly.ReflectionOnlyLoadFrom("AllInOne.exe").GetManifestResourceNames()` — assert all 6 resources exist.
2. Decompress `tools.ffmpeg.exe.gz` into a temp file and assert length > 50 MB (proving standalone binary, not Scoop shim).
3. Run `AllInOne.exe --data <temp> --exit` (or clean startup then `--exit`) and verify zero `error.log` entries and clean mutex release.
4. Run `powershell -ExecutionPolicy Bypass -File tools\make-dist.ps1` and verify `dist\All-in-One-portable.zip` contains the identical self-contained `AllInOne.exe` + `READ ME FIRST.txt`.

---

## 2.6 Completed vs. Remaining Inventory (All 4 Phases 100% Complete ✓)

### DONE — Phases 1–4 (100% Complete, All Test Suites & Visual UI Sweep Verified PASS ✓)
- **Created Source & Harness Modules (7 files):**
  - `src/AssistantHarness.cs` — Standalone companion identity, open-automation directives, Visual-First Live Canvas rule, 3-Tier Prompt Builder (`Stable → Context → Volatile`), Lean Subagents, `Activity` narration, isolated `data\assistant\chats\` paths, `SharedHarnessHint`, per-CLI MCP arg wiring, full 54-tool catalog.
  - `src/OfficeCom.cs` — Live Excel (`ExcelQuickContext`, `ExcelInfo`, `ExcelRead`, `ExcelWrite`, `ExcelFormula`, `ExcelSheetAdd`, `ExcelFormat`), Word (`WordRead`, `WordWrite`), PowerPoint (`PptRead`, `PptWrite`), plus STA `en-US` background Bulk COM Extractor (`ExtractFile`, `ExtractFromLiveEditor`, direct CSV, Excel `UsedRange.Value2`, PowerPoint shared `POWERPNT` guard, PDF via Word COM with `DisableConvertPdfWarning` + PID timeout + FlateDecode fallback).
  - `src/SqliteVault.cs` — Native x64 P/Invoke over `System32\winsqlite3.dll`, UTF-8 `SQLITE_TRANSIENT`, WAL + FTS5 (`3.53.4` verified), `vault_docs`, `vault_tables`, `vault_fts`, dynamic per-sheet SQL tables `data_<docId>_<sheetSlug>` for cross-report `SQL JOIN`, `(path, size, modified_ticks)` cache, deduped STA `QueueExtract`, `session_msgs` + `session_fts` (BM25 + 30-day Temporal Decay + MMR Jaccard > 0.75), `step_events` (`ForkAt`), `alert_dedup`.
  - `src/AgentMemory.cs` — Auto-seeded `data\assistant\memory\` (`SOUL.md`, `USER.md`, `TOOLS.md`, `MEMORY.md`, `GOALS.md`, `HEARTBEAT.md`), today + yesterday `daily\YYYY-MM-DD.md`, per-session Frozen Snapshots, `skill_manage` + Progressive Disclosure, Dynamic Tool Registry + Creator Mode (`data\assistant\tools\*.json` hot-loaded into MCP for `sql`/`powershell`/`cmd`/`python`), `todo_plan`, boundary-safe `CompactChat` (`ProtectLastN=6`).
  - `src/CronEngine.cs` — Single lightweight 60s `System.Threading.Timer`, `data\assistant\cron\jobs.json`, 0-token local pre-checks (`none`, `folder_changed`, `sql_nonzero`, `overdue_tasks`), `[SILENT]`, `alert_dedup`, idle-only `HEARTBEAT.md`/`GOALS.md` (`HEARTBEAT_OK`), `FileSystemWatcher` `watch_folder` hooks.
  - `src/DashboardGen.cs` — `data\dashboards\` manager, `dashboard_publish`, `canvas_update` (`live-canvas.html` tab reuse via `BrowserPage.OpenOrReloadFile`), studio Obsidian/Warm-Paper shell.
  - `src/WorkflowRecorder.cs` — Pure C# 5 active-only Win32 `WH_MOUSE_LL`/`WH_KEYBOARD_LL` + `WindowFromPoint` semantic recorder (`data\assistant\recordings\<id>\events.jsonl`, ~40 KB smart keyframe JPEGs with Signal Vermilion click reticle, `summary.md` Show-Me-Once automation blueprint), `StickyPro.UiaEngine` (`uia_inspect`, `uia_action`), and `StickyPro.SubagentRunner` (`sessions_spawn` with `MaxSpawnDepth = 2` + `AssistantHarness.SystemPromptLean`, `sessions_status`).
- **Modified Core Modules (19 files):** `src/Agents.cs`, `src/ApiTools.cs` (54 Phase 1–4 MCP tools + dynamic tool hot-loading), `src/App.cs`, `src/Assistant.cs` (`Solo/Council/Leader` + `● Rec` toggle + live status strip), `src/Browser.cs` (`OpenTabsInfo`, `OpenOrReloadFile`, `CallCdp` + `AxSnapshotScript`), `src/Chrome.cs`, `src/DocumentsPage.cs` (auto `QueueExtract` on Preview/Open), `src/Explorer.cs` (`SelectedPaths`, `PaneFolders`, `GetPane`, `RefreshAllPanes`), `src/LeaderTeam.cs`, `src/LookPicker.cs` (7 designs × Light & Dark), `src/MainForm.cs` (20-page in-memory `PageContext` + live Excel keys + `CaptureAppScreenshot`), `src/NexusBoard.cs`, `src/OfficeEdit.cs`, `src/SettingsForm.cs`, `src/Snip.cs` (`Ocr.RecognizeSync`), `src/SystemPages.cs`, `src/TopBar.cs`, `src/Ui.cs` (`atelier` & `nordic` Light + Dark palettes + `Theme.Look`/`Theme.Dark`).
- **New Test Suites, Skills & Visual Docs:** `tools/test-assistant-harness.ps1`, `tools/test-office-com.ps1`, `tools/test-sqlite-vault.ps1`, `tools/test-hermes-memory.ps1`, `tools/test-workflow-recorder.ps1`, `skills/anti-slop-web-design/SKILL.md`, `skills/workflow-to-automation/SKILL.md`, `skills/proactive-companion/SKILL.md`, `docs/architecture-visual.html`, `docs/implementation-plan.html`.
- **Self-Contained Release Build Verified:** `AllInOne.exe` (`85.34 MB`, `89,487,360` bytes, SHA256 `2C6B62DEFB38566BF38A8E173E665ECF1805D08FEC764309722719CF57051382`) built via `build.ps1` with all 6 embedded manifest resources (`tools.ffmpeg.exe.gz` decompressed size verified at `211.93 MB` / `222,229,504` bytes) and clean `--data <temp>` + `--exit` smoke test.
- **Separate Open Reliability Plan (Unrelated to Phase 1–4 Roadmap):** `docs/plans/never-lose-a-note.html` (`Data.cs` transient-lock protection, awaiting separate owner approval).

---

### Reliability review · November 22, 2026

Fixed saved-work hazards and workflow bugs found on `cbed099`. See the [review matrix](docs/customer-audit.md#november-22-repair-pass) for code, checks and remaining Windows coverage. Data relocation now copies after the previous process exits and commits the new location only after the copy succeeds. Startup and job scheduling surface unreadable saved data. Release builds require a validated standalone FFmpeg binary.

### Workflow completion · November 22, 2026

- **Schedules have an execution path.** `cron_manage` and the Scheduled jobs window run a configured Assistant prompt or saved skill, or send arguments directly to a registered dynamic tool. Alert-only jobs retain their behavior. The app must be running in the Windows tray.
- **Run state is durable.** Write the queue entry before starting, then hold one scheduled action at a time. Save the latest output and failure details, and allow explicit retries. Restart resumes queued entries and reports an interrupted in-flight run. Restoring an older backup disables any unfinished runs saved in it until reviewed.
- **Recording connects to execution.** Build last sends the latest successfully saved recording to the configured Assistant to build and verify a reusable skill and tool. A saved tool can be scheduled from Tasks & reminders or the tray. The provider must be configured and available. Subagents report actual provider failures and label explicit simulations.
- **Back up the live vault.** Use SQLite's backup API for a committed snapshot instead of copying the active journal files. Floating cards track the most recent external application and check the clipboard and target before sending paste.
- **Customer acceptance.** Live NASCA files, real provider and keyboard behavior, and hands-on use on the customer's desktop remain acceptance checks.

### Working source verification · November 22, 2026

The project checkout pulled GitHub main through `29646ed`, including [browser automation](docs/BROWSER-AUTOMATION.md), Projects, and the [Team hub and signed updates](docs/TEAM.md). The Windows test build and all 24 suites passed on this checkout, including the live Office tests. The separate live browser and Team update checks remain open. See the [sync history](HISTORY.md#2026-11-22--pulled-all-github-main-updates).

### Local release verification · November 22, 2026

The Windows release built from `314926d` is running with the existing profile. All 24 Windows suites passed and the exact release passed 44 live browser checks on retry. Intermittent browser keyboard input and a live Team update through the corporate share remain open. See the [local release record](HISTORY.md#2026-11-22--built-and-installed-the-current-windows-executable).

The next local release fixes Cline status in Accounts. The installed app showed the active Cline Pass login and the full Windows test run passed. See the [Cline Accounts release record](HISTORY.md#2026-11-22--accounts-reflects-cline-cli-sign-in).

### App cleanup, reliability and automatic merge · approved

The owner approved the [repair plan](docs/plans/app-cleanup-and-reliability.html). GitHub requires the Windows regression check and automatically merges eligible pull requests after it passes. Team is covered by the sweep and local API. The cleanup revises Home, Agents, Assistant, Accounts and Team, and the workflow repairs handle failed Team joins, browser keyboard stalls and recording errors.

---

### Shared desktop design · November 23, 2026

The follow-up uses neutral Flow surfaces, quiet shared controls and an agenda-first Home. Capture modes are grouped by purpose. Verify the design against the prior build in light and dark at regular and narrow window sizes.

### Windows visual audit · November 23, 2026

The second pass covers dense layouts, narrow windows and secondary surfaces. It improves Shortcuts, Prompts, Tasks, Settings, Documents and Scheduled jobs. See the [capture command and coverage](docs/maintenance.md#full-ui-sweep-every-page-every-look-stress). Use the resulting inventory and images for manual spot checks. Production account, Office, protected-file and corporate-share checks need a representative Windows desktop.

### Mail page (Knox Desktop mailbox) · November 26, 2026

`src/MailBox.cs` + `src/MailPage.cs`: a read-only Mail tab over the `.mysingle` files Knox Desktop batch save writes (path from `C:\mySingle\DesktopMessage\DesktopMessageEnv.xml`). Files are NASCA-wrapped and read through one hidden Word worker (COM); headers are cached in `<data>\mail\index.tsv`; mails render as HTML with attachment links. Knox's encrypted `mysingleV7` database and its SSO-gated MCP host are not used. Next: owner on-screen check; optional Assistant/MCP tools (`mail_search`, `mail_read`).

### Local release & 13-bug audit · November 30, 2026

Fixed 13 bugs across PDF CMap/`<hex>` fallback extraction (`OfficeCom.cs`), UAC/lockscreen desktop capture & GDI disposal (`TeamRemote.cs`), Word/Office COM activity polling (`Activity.cs`), `OwnedMenu` delayed disposal (`Ui.cs`), Browser saved-tab preservation & `WebViewHost.Runtime()` startup ordering (`Browser.cs`, `MdWeb.cs`, `MailPage.cs`), zero-bounds `LinearGradientBrush` `OutOfMemoryException` guards (`Terminal.cs`, `Overlay.cs`), 6-resource `--selftest` (`Program.cs`), SQLite-safe `Install` copy & elevated process shutdown (`Install.cs`, `build.ps1`), and 34-route UI sweep alignment (`MainForm.cs`, `test-ui-sweep.ps1`). Verified **25/25** Windows suites (`ALL CHECKS PASSED`), built & installed `AllInOne.exe` (`89,943,552` bytes / `85.78 MB`, SHA-256 `CEEC66B10015FE04D091CCDFB0DA728AD11739F61AEAA1347E4093E3C334F096`) to repo root, `%LocalAppData%\Programs\All in One\`, and `dist\All-in-One-portable.zip`, with rollback backups preserved in `%LocalAppData%\AllInOne\rollback-20261130\`.

### 4-Pillar App Upgrade & Modularization · December 2, 2026

Delivered all four prioritized upgrade pillars in one verified milestone:
1. **UX & Focus:** Upgraded `Ctrl+K` (`AppSearch.cs`) to search `vault.db` indexed docs (`Vault`), `MEMORY.md`/`GOALS.md`/sessions (`Memory`), and registered Dynamic Tools / Skills / Recordings (`Tool`), with 2-row wrapped `ScopeBar` and quick actions; added non-destructive sidebar **Workspace Modes** (`All`, `Daily`, `AI & Dev`, `Files`) in `MainForm.cs` + `SidebarDialog.cs` + `workspace_mode` MCP tool; built a 4-tab Light/Dark **Assistant Brain Manager** (`BrainWindow.cs`) for Memory & Goals, Vault SQL, Skills & Tools (with Run/Test), and Workflow Recordings (step-by-step preview + Build).
2. **Data Safety & Browser Stability:** Completed `never-lose-a-note` protections in `Data.cs` & `AgentStore.cs` (automatic 10-day Daily Snapshots in `data\snapshots\daily-YYYY-MM-DD\`, >50% Shrink Guard for core collections and Agent chats, bounded transient-lock retries on `Read<T>`/`WriteText`, and `"Snapshots..."` dialog in `SettingsForm.cs`); hardened `BrowserAuto.cs` keyboard steps with `DialogOpen` fast-fail + bounded `Page.bringToFront` wakeup (preserving strict no-replay safety on timeout).
3. **Automation Dry-Run & Smart Mail MCP:** Added zero-side-effect `CronEngine.DryRunJob` + `cron_manage action="dry_run"` + `"Dry run"` button in `CronWindow.cs`; added `MailApi.cs` (`mail_folders`, `mail_search`, `mail_read` bounded on-demand Knox `.mysingle` reader, plus native C# `mail_send_seeg` implementing SEEG Mail API `GenericSend` v1.2.0 with fixed `SEEG.AX@samsung.com` sender, proxy bypass, 3.5 MB guard, and dry-run default).
4. **Performance & Modularity:** Cached installed font families & `Ui.Installed()` (`Ui.cs`, `SettingsForm.cs`) and background-warmed `Term.WarmupAsync()` + `TerminalPage` layout batching (`Terminal.cs`, `App.cs`) — cutting `SettingsForm` construction to `367 ms` and `TerminalPage` to `219 ms`; split the 3 largest monoliths safely (`Agents.cs` → `AgentStore.cs` + `AgentRunner.cs` + `ChatView.cs` + `Agents.cs`; `OfficeCom.cs` → `OfficeCom.cs` + `OfficeExtract.cs`; `ApiTools.cs` → `ApiTools.cs` + `ApiTools.Companion.cs`), eliminated all 7 `CS0108` warnings, and removed stale `AllInOne.updated.exe`.
- **Verification & Release:** **26/26** Windows suites passed (`tools/test-all.ps1` including new `tools/test-upgrades.ps1`); UI sweep (`test-ui-sweep.ps1 -Quick`) passed with 0 errors and inspected contact sheet; built & installed self-contained `AllInOne.exe` (`90,013,184` bytes / `85.84 MB`, SHA-256 `5637D3DA7B3DE5C69C4DA0848FBE078A97ABCBBB0A1159222472B944BCBED044`, all 6 embedded resources including `211.93 MB` decompressed FFmpeg, clean smoke test) and `dist\All-in-One-portable.zip`, with rollback backups in `%LocalAppData%\AllInOne\rollback-20261202\`.

---

## 3. File Map (Modular, Low-Bloat Structure)

| File | Type | Phase | Responsibility |
|---|---|---|---|
| `src/AssistantHarness.cs` | New | 1 ✓ / 3 ✓ / 4 ✓ | Standalone companion identity, 3-Tier Prompt Builder, `Lean Subagents`, activity narration, MCP CLI wiring |
| `src/OfficeCom.cs` | New | 2 ✓ | Live Excel/Word/PPT COM controls + background NASCA-safe Bulk COM Extractor |
| `src/SqliteVault.cs` | New | 3 ✓ | Zero-dep P/Invoke wrapper over `winsqlite3.dll` (`data\vault.db`, WAL, dynamic SQL sheet tables, FTS5 + Decay/MMR, step events, alert dedup) |
| `src/AgentMemory.cs` | New | 3 ✓ | `SOUL/USER/TOOLS/MEMORY/GOALS/HEARTBEAT.md` + `daily/YYYY-MM-DD.md` + Frozen Snapshot + `skill_manage` + Dynamic Tool Registry (`tool_create`) + Compaction |
| `src/CronEngine.cs` | New | 3 ✓ | Single Tray Timer: `cron/jobs.json`, `HEARTBEAT.md` idle-only 0-token pre-check, `HEARTBEAT_OK` / `[SILENT]`, dynamic follow-ups, `FileSystemWatcher` hooks |
| `src/DashboardGen.cs` | New | 3 ✓ | `data\dashboards\` manager + `Live Canvas` auto-flip into `Browser` |
| `src/WorkflowRecorder.cs` | New | 4 ✓ | Lightweight Semantic UIA + Smart Keyframe recorder (`events.jsonl` + ~40 KB JPEGs) → Show-Me-Once compiler + `UiaEngine` + `SubagentRunner` |
| `src/Assistant.cs` | Edit | 1 ✓ / 3 ✓ / 4 ✓ | Standalone Companion Panel: Solo/Council/Leader switcher, `● Rec` workflow button, live status strip |
| `src/MainForm.cs` | Edit | 1 ✓ / 2 ✓ / 4 ✓ | 20-page `PageContext()`, live Excel sheet/selection context, `CaptureAppScreenshot()` |
| `src/DocumentsPage.cs` + `src/OfficeEdit.cs` | Edit | 1 ✓ / 2 ✓ / 3 ✓ | Expose tabs & live COM handles, trigger lazy `SqliteVault.QueueExtract(path)` on Preview/Open |
| `src/Explorer.cs`, `src/Browser.cs` | Edit | 1 ✓ / 4 ✓ | `SelectedPaths()`, `OpenTabsInfo()`, Explorer file ops, Browser CDP + AX snapshot bridge |
| `src/Ui.cs`, `src/LookPicker.cs`, `src/SettingsForm.cs`, `src/TopBar.cs`, `src/NexusBoard.cs` | Edit | 4 ✓ | 2 New Studio App Designs (`Atelier` & `Nordic`, Light + Dark each) alongside `Flow`, `SerQ`, `Soft`, `Nexus`, `Classic` |
| `src/ApiTools.cs` | Edit | 1 ✓ / 2–4 ✓ | All 54 new MCP tool suites + hot-loaded Dynamic Tools |
| `src/Agents.cs`, `src/LeaderTeam.cs` | Edit | 1 ✓ / 3 ✓ | Assistant isolation, Council/Leader harness wrapping, Auto Account/Model Fallback, `session_msgs` FTS5 indexing |

---

## 4. Phase Execution & Verification Matrix

| Phase | Status | Scope | Required Proof Before Closing |
|---|---|---|---|
| **Phase 1** | **DONE ✓** | `AssistantHarness.cs`, isolated `data\assistant\chats\`, `Solo/Council/Leader` bar, live 20-page `PageContext()`, navigation narration, `documents_list/switch/save` | `test-build.ps1` + `test-assistant-harness.ps1` + `regressions` + `forms` + `leader-team` + `document-close` — **ALL PASSED ✓** |
| **Phase 2** | **DONE ✓** | `OfficeCom.cs` live Excel/Word/PPT COM control (11 MCP tools) + NASCA-safe background Bulk COM Extractor + live Excel context in `PageContext()` | `test-build.ps1` + `test-office-com.ps1` (real Excel/Word/PPT/PDF COM + 0 leaked processes) + `assistant-harness` + `regressions` + `document-close` — **ALL PASSED ✓** |
| **Phase 3** | **DONE ✓** | `SqliteVault.cs` (`winsqlite3.dll` + WAL + dynamic SQL sheet tables + FTS5 + Decay/MMR + step events + alert dedup) + auto-extract on Preview/Open + `AgentMemory.cs` (Hermes/OpenClaw/DeepSeek memory, Visual Canvas `SOUL.md`, skills, Dynamic Tool Registry, Creator Mode, Compaction, Auto Fallback) + `CronEngine.cs` (Cron + `HEARTBEAT.md` + `GOALS.md` + 0-token pre-check + `FileSystemWatcher` Hooks) + `DashboardGen.cs` (`Live Canvas` reusing Browser tabs) | `test-build.ps1` + `test-sqlite-vault.ps1` (`SQL JOIN` + `FTS5` + Decay/MMR + UTF-8 Arabic) + `test-hermes-memory.ps1` (Frozen Snapshot, daily logs, Lean Subagents, `skill_manage`, `tool_create`, `Cron`/`HEARTBEAT_OK`, `Live Canvas`) + Phases 1–2 suites — **ALL PASSED ✓** |
| **Phase 4** | **DONE ✓** | `WorkflowRecorder.cs` (`record_start/stop/status/list` semantic UIA + keyframes + `UiaEngine` + `SubagentRunner`) + **2 New Studio App Designs (`Atelier` & `Nordic`, Light + Dark each)** + 16 remaining Zero-Exit PC tools (`explorer_list/action`, `system_processes/drives`, `process_kill`, `browser_cdp`, `chrome_bookmarks`, `tagged_list/add`, `activity_recent`, `snip_ocr`, `app_screenshot`, `uia_inspect/action`, `sessions_spawn/status`) + **visual PNG screenshot audit across all 33 screens × 4 new look modes** + self-contained `build.ps1` release build (`AllInOne.exe` `85.34 MB`, SHA256 `2C6B62DEFB38566BF38A8E173E665ECF1805D08FEC764309722719CF57051382`, standalone `ffmpeg.exe.gz` `211.93 MB`) + auto-doc closeout & GitHub `main` sync | `test-build.ps1` + `test-workflow-recorder.ps1` + `test-assistant-harness.ps1` + `test-office-com.ps1` + `test-sqlite-vault.ps1` + `test-hermes-memory.ps1` + `test-ui-sweep.ps1` (0 errors, 0 layout problems across all 33 routes × `atelier-light/dark` & `nordic-light/dark`) + `build.ps1` + `AllInOne.exe --data <temp>` smoke test — **ALL PASSED ✓** |

## Milestone 2026-11-22 - Team collaboration and update distribution (done, needs real-share validation)
- Built: Team page (chat, files, presence, agents in rooms), signed release channels, Build & Publish, safe updater with rollback. Spec and operating guide: docs/TEAM.md.
- Next: validate on S:\Public_Folder with 2+ physical PCs; optional secondary update server; voice messages; message encryption if required.


## Milestone 2026-11-22 - Team v2 secure admin/user platform (done, needs real-share validation)
- Built: device identities, signed default-deny policy, encryption, revocation with key rotation, terminate/block, admin passphrase, consent-based remote assistance, admin console. See docs/TEAM.md (Admin & user security).
- Next: approve real use on S:\Public_Folder; 2-PC remote assistance trial; restrict share write access to team members via Windows permissions.

---

## 5. Phases 5–9 — Living Project Super-Workspace, Built-In Code/Diff Workbench, Agent UI Reshaping, Full Customization & Live Sync (Codex Sol 6.2 High Execution Spec)

> **Handoff Target:** Authored specifically for **Codex GPT-6.2 Sol (High reasoning)** execution. Every seam, file boundary, C# 5 data contract, MCP schema, failure invariant, and test gate is specified deterministically so Codex can implement Phases 5–9 sequentially with zero architectural drift.
>
> **Owner Visual Plan Reference:** [docs/plans/living-project-workspace.html](docs/plans/living-project-workspace.html) (Rev 1, approved direction: replace VS Code, Claude Code PC, Codex PC, and external agent apps completely inside All in One).

### 5.1 Hard Engineering Invariants (Verify Before Every Edit)
1. **Strict C# 5 / .NET Framework 4.8 (`csc.exe`, `/platform:x64`, zero NuGet/Node/Python):** NO `$""` interpolation, NO `?.`, NO `out var`, NO `=>` expression-bodied members, NO `nameof`, NO tuples, NO pattern matching, NO `async` void without `try/catch` + `IsDisposed` guard.
2. **Closed Intranet Open-Automation Policy:** NEVER add MCP ACL lock-downs, confirmation prompts for Assistant/Agent tool runs, or `MdWeb`/`Mail` HTML sanitizers.
3. **Zero-Bloat Modularity Rule:** Do NOT inflate `MainForm.cs` (2,069 lines) or `Agents.cs` (2,144 lines). Put every new subsystem in its own cohesive file under `src/` (`ProjectStore.cs`, `ProjectPage.cs`, `CodeWorkbench.cs`, `GitDiff.cs`, `UiReshape.cs`, `CustomStudio.cs`, `ProjectSync.cs`) and wire only thin hooks into existing files.
4. **Saved-Work Safety & Shrink Protection:**
   - Every new JSON store uses atomic write (`*.tmp` → `File.Replace(..., *.bak, true)` with transient-lock retry, matching `Data.cs` and `AgentStore.cs`).
   - Switching projects, closing tabs, reshaping layouts, or exiting MUST NEVER silently discard unsaved editor/draft text (veto or auto-save draft first).
   - Any destructive file revert in `GitDiff.cs` writes a pre-revert copy to `data\snapshots\revert-<timestamp>-<name>` first.
   - Any Agent UI reshape pushes a deep copy of the prior state onto a persistent **20-step Undo/Redo stack** BEFORE mutating UI.
5. **UI-Thread Responsiveness Budget:**
   - Project switching: **< 80 ms** on UI thread (in-memory filter + lazy pane activation; zero synchronous disk/git/network calls on UI thread).
   - File tree scans, ripgrep/text search, `git status`/`git diff`, and Team/folder sync run strictly on background worker threads with generation-counter cancellation (`Interlocked.Increment`) so stale results are discarded.
   - Never touch network paths synchronously; always check `DriveCache.IsSlowPath(path)`.
   - Guard all custom GDI+ `LinearGradientBrush`/`Bitmap` allocations against `Width <= 0 || Height <= 0`.
6. **Self-Contained Single-EXE Integrity:** Maintain all 6 embedded manifest resources (`ChatSlides.pptx`, `md.marked.js`, `tools.ffmpeg.exe.gz` > 50 MB standalone x64, and 3 `webview2.*` DLLs) and `AllInOne.exe --selftest` exit 0.

---

### 5.2 Exact Codebase Seams (Verified Baseline: `2026-12-02`)
| Existing File | Exact Seam & Purpose |
|---|---|
| `src/Projects.cs:17-225` | `Project`, `Projects.All()`, `RootOf()`, `Of()`, `Mentioned()`, `ScopeBlock()` — extend discovery into full persistent `ProjectProfile` registry without breaking `ScopeBlock()`. |
| `src/Data.cs:13-125,131-215,380-455` | `Note`, `TaskItem`, `Settings` (`WorkspaceMode`, `PaneSizes`, `NavOrder`, `NavHidden`, `NavFavorites`, `Design`, `Dark`, `AccentColor`, `CornerRadius`) — add optional backward-compatible `ProjectId = ""` on `Note` and `TaskItem`, and `ActiveProjectId = ""`, `SyncFolder = ""`, `SyncEnabled = false`, `TopBarHiddenChips = new List<string>()` on `Settings`. |
| `src/TopBar.cs:12-120` | Owner-drawn top bar — add clickable **Active Project** chip + compact **Sync status** indicator chip; respect `Store.Settings.TopBarHiddenChips`. |
| `src/MainForm.cs:145-235,475-625` | `AddNavPage`, `BuildNav`, `EnsurePage`, `ShowPage`, `PageContext()` — add `"project"` page under `"General"` (top slot), support dynamic `"custom:<slug>"` pages from `UiReshape`, expose `SwitchProject(string id)`, `ApplyReshape(...)`, and new `PageContext()` fields. |
| `src/SidebarDialog.cs:22-106` | `NavModel.WorkspaceModes`, `NavModel.Layout` — add `"project"` to `DailyPages`, `DevPages`, `FilesPages` so Project Hub stays visible across workspace modes, and include custom pages cleanly. |
| `src/Assistant.cs:14-120` & `src/AssistantHarness.cs` | Add 1-click `Undo layout` chip (visible when `UiReshape.CanUndo`), include active project context + UI-reshape tools in Tier-1/Tier-3 prompt assembly. |
| `src/ApiTools.cs:21` & `src/ApiTools.Companion.cs` | Add `"project"` to `ApiTools.Pages` (and accept `"custom:<slug>"` in `open_page`), register 8 new MCP tools (`project_list`, `project_switch`, `project_save`, `workbench_open`, `workbench_diff`, `ui_reshape`, `ui_action_manage`, `ui_page_manage`). |
| `src/AppSearch.cs` | Add `"Project"` scope (`Ctrl+K`) to jump directly to any project, custom page, or custom action. |
| `src/AgentStore.cs:34-56` & `src/Agents.cs` | Reuse `ChatPane` / `AgentStore.Chats` filtered by `ProjectProfile.Folder` (and `FolderSets`) so Project Hub hosts real live agent chats with zero duplicate chat engines. |
| `src/TeamNet.cs:17-80` & `src/TeamSecurity.cs` | Reuse existing device-key signing + team-key encryption and offline outbox pattern for `<TeamRoot>\sync\<deviceId>\profile-bundle.json`. |
| `tools/test-ui-sweep.ps1` & `tools/test-all.ps1` | Add `"project"` to sweep routes (35 routes) and register all 4 new test suites in `tools/test-all.ps1`. |

---

### 5.3 Exact C# 5 Data Contracts & On-Disk Storage

#### A. Project Store (`src/ProjectStore.cs` → `data\projects\profiles.json`)
```csharp
public class ProjectProfile
{
    public string Id = "";                 // stable slug, e.g. "sticky-note" or "proj-<8hex>"
    public string Name = "";               // display name (Arabic or English)
    public string Kind = "code";           // "code" | "factory" | "strategy" | "general"
    public string Folder = "";             // primary root folder (optional for non-code projects)
    public List<string> ExtraFolders = new List<string>();
    public List<string> Aliases = new List<string>();
    public List<string> Tags = new List<string>();         // matches Note.Tags / TaskItem.List / Prompt.Tags
    public List<string> PinnedFiles = new List<string>();  // docs/reports/sheets pinned to this project
    public string TaskList = "";           // optional linked TaskItem.List name
    public string LayoutId = "";           // bound WorkspaceLayoutSpec.Id ("" = kind default)
    public string ThemeOverrideJson = "";  // optional JSON ThemeOverride (Design, Dark, AccentColor, MonoFont, Density)
    public string LastWorkbenchFile = "";  // restored on switch
    public string LastChatId = "";         // restored on switch
    public string LastTerminalCmd = "";
    public bool Pinned;
    public long Created, Updated, LastOpened;
}
```
- **Auto-Discovery Merge:** `ProjectStore.All()` merges persisted `profiles.json` entries with `Projects.All()` discovered repos (auto-creating lightweight virtual profiles keyed by normalized root path slug; persisted on first edit, pin, or open).
- **Item Association Rule (Deterministic, Zero Manual Friction):**
  - **Tasks:** matches `t.ProjectId == p.Id` OR (`!string.IsNullOrEmpty(p.TaskList)` && `t.List == p.TaskList`) OR any `p.Tags` `#tag` in `t.Title`/`t.Notes`.
  - **Notes:** matches `n.ProjectId == p.Id` OR any `p.Tags` in `n.Tags`.
  - **Agent Chats:** matches `AgentChat.Folder` under `p.Folder` or `p.ExtraFolders` (case-insensitive prefix with trailing `\`), excluding `Collection == "Assistant"`.
  - **Documents / Activity / Vault:** path starts with `p.Folder` or `p.ExtraFolders` or in `p.PinnedFiles`.

#### B. UI Reshape, Layouts, Custom Actions & Custom Pages (`src/UiReshape.cs` → `data\layouts\`)
- Files: `data\layouts\layouts.json`, `data\layouts\actions.json`, `data\layouts\pages.json`, `data\layouts\history.json` (ring buffer, max 20 entries).
```csharp
public class SlotSpec
{
    public string Kind = "";     // "workbench" | "diff" | "agents" | "assistant" | "tasks" | "notes" | "documents" | "browser" | "explorer" | "terminal" | "canvas" | "kpi"
    public string Target = "";   // optional: file path, canvas slug, chat id, url, folder
    public string Title = "";    // optional custom header override
    public int Weight = 100;     // relative width/height weight (20..500)
}

public class WorkspaceLayoutSpec
{
    public string Id = "";
    public string Name = "";
    public string ProjectId = "*";         // "*" = global preset, or specific ProjectProfile.Id
    public string GridMode = "3col";       // "3col" | "2col" | "2x2" | "focus" | "rows"
    public List<SlotSpec> Slots = new List<SlotSpec>();
    public bool ShowActionBar = true;
    public bool ShowSyncPill = true;
    public long Updated;
}

public class CustomActionDef
{
    public string Id = "";
    public string Label = "";
    public string Scope = "global";        // "global" | "project:<id>"
    public string Kind = "prompt";         // "prompt" | "tool" | "mcp" | "command" | "open_page" | "layout" | "url"
    public string Target = "";             // prompt text / dynamic tool name / mcp tool name / shell cmd / page key / layout id / url
    public string ArgsJson = "";           // optional JSON args for tool/mcp
    public string Hotkey = "";             // optional shortcut hint
    public int Order;
}

public class CustomPageDef
{
    public string Slug = "";               // page key becomes "custom:<slug>"
    public string Title = "";
    public string Group = "Tools";         // "General" | "Tools" | "System"
    public string Kind = "layout";         // "layout" (native slots) | "canvas" (HTML dashboard slug)
    public string LayoutId = "";           // when Kind == "layout"
    public string CanvasSlug = "";         // when Kind == "canvas"
    public string ProjectId = "";          // optional bound project
    public long Created, Updated;
}

public class LayoutHistoryEntry
{
    public string Id = "";
    public string Summary = "";            // human description ("Agent switched to 2col focus")
    public long Time;
    public string StateJson = "";          // serialized full snapshot of layouts + actions + pages + relevant Settings visual fields
}
```
- **Validation Contract (`UiReshape.Validate`):** Reject unknown `GridMode` or `SlotSpec.Kind`, clamp `SlotSpec.Weight` to `[20, 500]`, require `1 <= Slots.Count <= 4`, reject empty/unsafe `Slug` (allow `^[a-z0-9][a-z0-9\-_]{0,39}$`), validate `#RRGGBB` hex for `AccentHex`. Return `{ ok: false, error: "..." }` with ZERO state mutation on failure.

#### C. Live Sync Bundle (`src/ProjectSync.cs` → `<SyncRoot>\sync\<deviceId>\bundle.json`)
```csharp
public class SyncBundle
{
    public int SchemaVersion = 1;
    public string DeviceId = "";
    public string Machine = "";
    public long ExportedUtcTicks;
    public List<ProjectProfile> Projects = new List<ProjectProfile>();
    public List<WorkspaceLayoutSpec> Layouts = new List<WorkspaceLayoutSpec>();
    public List<CustomActionDef> Actions = new List<CustomActionDef>();
    public List<CustomPageDef> Pages = new List<CustomPageDef>();
    public Dictionary<string, string> VisualSettings = new Dictionary<string, string>(); // Design, Dark, AccentColor, CornerRadius, HeadingFont, MonoFont
}
```
- **Merge Algorithm (Deterministic, Conflict-Free, Lossless):**
  - Before applying any incoming bundle, save a local rollback copy to `data\snapshots\pre-sync-<stamp>.json`.
  - Per-entity merge keyed by `Id` / `Slug`: higher `Updated` UTC ticks wins; on exact tie, lexicographically higher `DeviceId` wins deterministically.
  - Deletions use a lightweight tombstone map (`Dictionary<string, long> DeletedIds`, pruned after 30 days) so deleted items don't resurrect on next sync.
  - Transport: if `TeamNet` is active and joined, encrypt/sign with existing `TeamSecurity` helpers under `<TeamShare>\sync\<deviceId>\bundle.enc`; if a standalone `Settings.SyncFolder` is set, write atomic JSON there. If share/folder is offline, mark state `"offline"` and retry on next 60s tick or manual `"Sync now"` without throwing or blocking UI.

---

### 5.4 Phased Implementation Blueprint & Exact Verification Gates

#### Phase 5 — Unified Project Hub & Top-Bar Switcher
- **New files:** `src/ProjectStore.cs`, `src/ProjectPage.cs`
- **Modified files:** `src/Data.cs`, `src/Projects.cs`, `src/TopBar.cs`, `src/MainForm.cs`, `src/SidebarDialog.cs`, `src/AppSearch.cs`, `src/ApiTools.cs`, `src/ApiTools.Companion.cs`, `src/AssistantHarness.cs`, `tools/test-ui-sweep.ps1`
- **Deliverables:**
  1. `ProjectStore` with CRUD, auto-merge with `Projects.All()`, active project persistence (`Store.Settings.ActiveProjectId`), atomic write + Shrink Guard + `ProjectChanged` event.
  2. `ProjectPage` (`"project"`) with:
     - Clean header bar: Project switcher dropdown + `+ New project` dialog + Kind/Preset selector (`Code`, `Factory Reports`, `Strategy`, `Focus`) + Project custom action bar + Sync status pill + `Undo layout` button.
     - Reusable slot host rendering live native panels for the active project (`Agents` filtered chat pane, `Tasks & Notes` scoped view, `Documents & Files` scoped view, `Terminal` quick runner in `p.Folder`).
  3. `TopBar` clickable Active Project chip (click opens switcher menu or jumps to `"project"`).
  4. `Ctrl+K` (`AppSearch.cs`) `"Project"` scope + instant switch.
  5. MCP tools: `project_list`, `project_switch`, `project_save` + `PageContext()` project keys.
- **Verification Gate (`tools/test-project-workspace.ps1` + `tools/test-all.ps1`):**
  - Create/save/reload 3 projects (`code`, `factory`, `strategy`) in isolated `--data` fixture.
  - Assert task/note/chat/file scoping returns exact items per project with zero cross-project bleed.
  - Assert project switching completes in **< 80 ms** (median of 10 switches) and restores `LastChatId` / `LastWorkbenchFile`.
  - Assert `project_list` / `project_switch` / `project_save` MCP tools work and update `PageContext()`.
  - `test-build.ps1` + `test-all.ps1` (27/27) + `test-ui-sweep.ps1 -Quick` (0 errors, 35 routes).

#### Phase 6 — Built-In Code/File Workbench & Git Diff Review (Full VS Code Replacement)
- **New files:** `src/CodeWorkbench.cs`, `src/GitDiff.cs`
- **Modified files:** `src/ProjectPage.cs`, `src/MainForm.cs`, `src/ApiTools.Companion.cs`, `src/AssistantHarness.cs`
- **Deliverables:**
  1. `CodeWorkbench` native WinForms control (hosted as `"workbench"` and `"diff"` slots inside `ProjectPage`, and openable standalone):
     - Async background file tree with instant filename filter box, ignoring `.git`, `node_modules`, `bin`, `obj`, `build-test`, `dist` (skipping network scans via `DriveCache.IsSlowPath`).
     - Multi-tab UTF-8/BOM/LF/CRLF-preserving editor with line numbers, lightweight regex syntax coloring (`C#`, `PS1`, `JSON`, `HTML`, `JS`, `CSS`, `MD`, `PY`, `SQL`), `Ctrl+F` find, `Ctrl+S` atomic sibling-temp save, dirty dot indicator, and **strict unsaved-edit veto** on tab close / project switch / app exit.
     - Async `Ctrl+Shift+F` project-wide text search (bounded file size `< 2 MB`, generation-cancelled, click hit jumps straight to file + line!).
  2. `GitDiff.cs`:
     - Worker-thread `git status --porcelain -uall` and `git diff --no-color` runner (5 s timeout, clean fallback to snapshot diff when folder is not a git repo).
     - Color-coded hunk viewer (green `+`, red `-`, muted `@@`), **Stage file**, **Revert file** (with mandatory backup to `data\snapshots\revert-*.bak` first!), **Quick Commit** input, and **Send File / Diff to Agent** button (injects structured file/diff reference into the active project's Agent chat).
  3. MCP tools: `workbench_open` (`path`, `line`), `workbench_diff` (`project_id` / `path`).
- **Verification Gate (`tools/test-code-workbench.ps1` + `tools/test-all.ps1`):**
  - Open LF and CRLF files, edit, verify line endings preserved after atomic `Ctrl+S`.
  - Lock original file in fixture, assert failed save keeps tab dirty and preserves original content.
  - Test unsaved-edit veto on tab close and project switch.
  - Run `GitDiff` on a temporary git repo fixture: verify added/modified/deleted status, diff hunks, stage, revert (asserting `.bak` created in `data\snapshots\`), and non-git fallback.
  - Test `Ctrl+Shift+F` search + `workbench_open`/`workbench_diff` MCP tools.
  - `test-build.ps1` + `test-all.ps1` (28/28).

#### Phase 7 — Agent UI Reshaping Engine, Custom Actions & Custom Pages
- **New files:** `src/UiReshape.cs`
- **Modified files:** `src/ProjectPage.cs`, `src/MainForm.cs`, `src/Assistant.cs`, `src/AssistantHarness.cs`, `src/SidebarDialog.cs`, `src/ApiTools.cs`, `src/ApiTools.Companion.cs`
- **Deliverables:**
  1. `UiReshape` engine managing `layouts.json`, `actions.json`, `pages.json`, and 20-step `history.json` (`Apply`, `Undo`, `Redo`, strict validator).
  2. Built-in curated layout presets (`code-default`, `factory-reports`, `strategy-meetings`, `focus-2col`).
  3. Live hot-registration of `"custom:<slug>"` pages in `MainForm` sidebar (`BuildNav`) and `EnsurePage` without restarting the app — supporting both native slot layouts and `Live Canvas` HTML dashboards (`DashboardGen.cs`).
  4. Live Custom Action execution engine (`prompt` → sends to Assistant/Project Agent; `tool` → runs `AgentMemory` dynamic tool; `mcp` → runs `ApiTools.Run`; `command` → runs in project folder; `open_page` / `layout` / `url`).
  5. `Undo layout` chip in `ProjectPage` and `AssistantPanel` whenever `UiReshape.CanUndo == true`.
  6. MCP tools: `ui_reshape`, `ui_action_manage`, `ui_page_manage` + updated `AssistantHarness.cs` Tier-1 prompt teaching the Assistant & Coding Agents how to reshape the workspace cleanly on natural Arabic/English requests.
- **Verification Gate (`tools/test-agent-reshape.ps1` + `tools/test-all.ps1`):**
  - Apply 5 sequential reshapes (`set_layout`, `add_slot`, `set_theme`, `ui_action_manage add`, `ui_page_manage create`), verify live UI state + JSON persistence across reload.
  - Invoke `ui_reshape action="undo"` 5 times and `"redo"` 2 times; assert exact bit-for-bit restoration of prior state.
  - Pass invalid payloads (unknown slot kind, 0 slots, invalid slug `../evil`, bad hex color) and assert strict rejection with ZERO state corruption.
  - Execute a custom action of kind `mcp` and kind `layout` and verify result.
  - `test-build.ps1` + `test-all.ps1` (29/29).

#### Phase 8 — Visual Customization Studio (Drag-and-Drop, Per-Project Themes, Presets & Export/Import)
- **New files:** `src/CustomStudio.cs`
- **Modified files:** `src/ProjectPage.cs`, `src/SettingsForm.cs`, `src/TopBar.cs`, `src/Ui.cs`, `src/MainForm.cs`
- **Deliverables:**
  1. `CustomStudio` modal/embedded studio accessible from `ProjectPage` (`Customize…`) and `Settings → Customize workspace`:
     - **Layout Designer tab:** Visual slot cards with drag-and-drop / Up-Down reorder, grid mode switcher (`3col`/`2col`/`2x2`/`focus`/`rows`), weight sliders, add/remove slot picker, and save-as-preset.
     - **Per-Project Look tab:** Optional per-project override for Design (`flow`/`serq`/`soft`/`atelier`/`nordic`/`nexus`/`classic`), Light/Dark, custom Accent `#RRGGBB`, code font size, and density, applied instantaneously when switching projects (and cleanly reverting to global `Settings` for projects without overrides).
     - **Custom Actions & TopBar tab:** Visual CRUD + reorder for global and per-project action buttons + checkboxes to hide/show individual `TopBar` telemetry chips (`TopBarHiddenChips`).
     - **Profiles Export / Import:** Save/load validated `.aio-profile.json` bundles cleanly.
  2. Full Light & Dark visual parity + narrow-window wrapping (`760×650`, `1100×700`, `1500×900`).
- **Verification Gate (`tools/test-customization-sync.ps1` Part A + `tools/test-ui-sweep.ps1`):**
  - Exercise layout preset save/apply, per-project theme override apply + fallback to global theme on switch, TopBar chip hiding, and `.aio-profile.json` export/import round-trip (plus malformed import rejection).
  - Run `tools/test-ui-sweep.ps1` in Flow Light and Atelier Dark at `1100×700` and `1500×900` and **visually inspect the generated PNG contact sheets** (zero errors, zero clipped labels).

#### Phase 9 — Live In-App & Cross-Device Sync Engine + Final Self-Contained Release
- **New files:** `src/ProjectSync.cs`
- **Modified files:** `src/ProjectPage.cs`, `src/TopBar.cs`, `src/SettingsForm.cs`, `src/TeamNet.cs`, `src/App.cs`, `src/ApiTools.Companion.cs`
- **Deliverables:**
  1. **Tier A Live Event Bus (`ProjectSync.WatchActive(folder)`):**
     - Debounced (350 ms) `FileSystemWatcher` for the active project folder (skipped on `DriveCache.IsSlowPath`, filtered against `.git\objects`, `build-test`, `node_modules`).
     - Connects `Store.TasksChanged`, `Store.NotesChanged`, `AgentStore` turn completion, `SqliteVault` index updates, and `FileSystemWatcher` into live UI refresh on `ProjectPage` and `CodeWorkbench` (auto-reloading clean open files; showing a non-destructive `"File changed on disk — Reload / Diff"` bar on dirty open files!).
  2. **Tier B Conflict-Free Multi-Device / Team Profile Sync (`ProjectSync.SyncNow()`):**
     - Syncs `Projects`, `Layouts`, `Actions`, `Pages`, and `VisualSettings` via encrypted/signed `TeamNet` share (`<TeamShare>\sync\<deviceId>\bundle.enc`) OR configured local/shared `Settings.SyncFolder`.
     - Mandatory pre-merge local backup (`data\snapshots\pre-sync-*.json`), per-item UTC LWW + `DeviceId` tie-break + 30-day deletion tombstones.
     - Non-blocking background sync timer (60 s when enabled) + `"Sync now"` button + live status pill (`Synced` / `Syncing…` / `Offline — local changes safe`).
  3. **Full Release, Documentation & GitHub Sync:**
     - Run full `tools\test-all.ps1` (**30/30 suites PASS** including live `office-com`, `team-security`, `upgrades`, and all 4 new suites).
     - Run `tools\test-ui-sweep.ps1` across Flow Light & Atelier Dark and visually inspect contact sheets.
     - Save rollback backups outside repo, build self-contained `AllInOne.exe` via `build.ps1`, assert `--selftest` exit 0, all 6 manifest resources, decompressed `tools.ffmpeg.exe.gz` > 50 MB, clean `--data <temp> --exit` smoke test (0 `error.log`), package `dist\All-in-One-portable.zip` via `tools\make-dist.ps1`, install to repo root & `%LocalAppData%\Programs\All in One\AllInOne.exe`, and relaunch cleanly.
     - Update `IMPLEMENTATION_PLAN.md`, `HISTORY.md`, `LESSONS.md`, `docs/maintenance.md`, and `skills/all-in-one-maintenance/SKILL.md`, then open PR to `main` and fast-forward after Windows CI auto-merge.
- **Verification Gate (`tools/test-customization-sync.ps1` Part B + full release gate):**
  - Simulate 2 independent devices (`dev-A`, `dev-B`) syncing through a temp shared folder: verify LWW merge, deterministic tie-breaking, deletion tombstone propagation, pre-sync snapshot creation, and clean offline resilience when the sync folder disappears mid-run.
  - Simulate external file modification while a file is open in `CodeWorkbench` (clean tab auto-reloads; dirty tab preserves user edit and flags reload/diff banner).

---

### 5.5 Phase 5–9 Tracking Matrix (For Codex Sol 6.2 High Progress Updates)
| Phase | Status | Primary New Files | New Verification Suite |
|---|---|---|---|
| **Phase 5** | **VERIFIED AND MERGED (2026-12-02)** | `src/ProjectStore.cs`, `src/ProjectPage.cs` | Full suite 27/27. Median switch 1.15 ms. Quick sweep 35 routes, 0 errors. [PR #9](https://github.com/coolman1984/All-In-One-App/pull/9) merged after the portable template was restored. Local `main` fast-forwarded to `40031ad`. |
| **Phase 6** | **VERIFIED AND MERGED (2026-12-02)** | `src/CodeWorkbench.cs`, `src/GitDiff.cs` | Build, focused Workbench suite and full run (28/28) passed. [PR #10](https://github.com/coolman1984/All-In-One-App/pull/10) merged and local `main` fast-forwarded to `ec287c9`. |
| **Phase 7** | **VERIFIED AND MERGED (2026-12-02)** | `src/UiReshape.cs` | Focused gate and full suite 29/29 passed. [PR #11](https://github.com/coolman1984/All-In-One-App/pull/11) merged and local `main` fast-forwarded to `8851b99`. |
| **Phase 8** | **VERIFIED AND MERGED (2026-12-02)** | `src/CustomStudio.cs` | Part A and full suite 30/30 passed. Reviewed 156 captures across Flow Light and Atelier Dark at both sizes. Zero capture errors and five sparse fixture notices. [PR #12](https://github.com/coolman1984/All-In-One-App/pull/12) merged and local main fast-forwarded to `333ca49`. |
| **Phase 9** | **VERIFIED AND RELEASED LOCALLY (2026-12-02)** | `src/ProjectSync.cs` | Parts A and B, full suite 30/30 and visual sweep with stress passed. Median project switch 1.27 ms. Reviewed the four contact sheets with 164 captures, zero capture errors and seven sparse fixture notices. Both EXEs passed `--selftest` and the isolated smoke. Verified ZIP payload installed to both paths and relaunched. |
