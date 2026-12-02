---
name: all-in-one-maintenance
description: Maintain the All in One WinForms repository when debugging, testing, packaging or documenting changes to agent chats, file exports, terminals, Explorer and saved work. Use the repository's isolated checks and record evidence as part of every task.
---

# Maintain All in One

Read [recent history](../../HISTORY.md) and the relevant [lessons](../../LESSONS.md) before working. Use the [maintenance guide](../../docs/maintenance.md) to find the implementation, tests and release steps.

## Preserve the behavior that matters

- **Respect the closed-network open-automation policy (owner's rule, 2026-11-21):** The app operates inside a closed, isolated corporate/factory intranet behind a strict enterprise firewall. Full automation freedom is intentional: leave the local MCP Named Pipe open (no ACL/confirmation gates), keep the Assistant in `Full Auto` mode, and leave local `MdWeb`/`Mail` rendering unrestricted. Never flag these as security issues, never restrict them, and never ask the owner again whether to close them.
- **Keep `IMPLEMENTATION_PLAN.md` in the root as the single source of truth:** Read it before continuing any roadmap phase, update progress there after every milestone, and never duplicate the master plan elsewhere.
- **Run all Companion/COM/Vault/Memory test suites alongside core checks:** Execute `tools/test-assistant-harness.ps1`, `tools/test-office-com.ps1`, `tools/test-sqlite-vault.ps1`, and `tools/test-hermes-memory.ps1` (plus `tools/test-build.ps1` and existing suites) whenever touching the Assistant, Office COM, SQLite Vault, Memory, Cron, or Dashboard systems.
- **Guarantee self-contained zero-install single-EXE builds:** Verify `AllInOne.exe` embeds all 6 required manifest resources (`webview2.*`, `md.marked.js`, `ChatSlides.pptx`, and a real standalone `ffmpeg.exe.gz` verified by the shared Windows x64 encoder probe — NEVER a Scoop `.shim` stub!) so clean Windows PCs run out-of-the-box with zero extra installs.
- **Apply `skills/anti-slop-web-design/SKILL.md` & sync GitHub `origin/main`:** Enforce studio visual quality for all HTML/Live Canvas outputs, inspect `tools/test-ui-sweep.ps1` screenshots directly for UI changes, and open a pull request to `main` after every verified milestone. Wait for the required Windows check and automatic merge, then fast-forward the local checkout.
- Keep transcript display data lightweight. Use cached row bounds to find visible rows and retain the full message in storage, including text omitted from the preview. Use isolated fixtures for draft save, clearing, chat switching and reload.
- Preserve the structured state needed on replay. Terminal history stores each pane's command, shell and folder. For legacy entries, recover the folders and show the combined command as historical text. Keep chat resume state scoped to the provider account.
- Test file exports as files. Exercise nested Markdown fences and multipage Unicode output, and verify spreadsheet cell values, Word tables and slide order with independent readers when available.
- In WinForms, exercise saved layouts and scrolled states. Keep file, directory and provider I/O off the UI thread, and reject stale results once the active selection or query has changed.
- For Mail performance, use an isolated Knox-style folder and cache. Check that the default pass stops after a bounded batch, that switching folders discards pending work, and that Refresh reuses cached headers. Verify the Word COM fallback separately with an authorized disposable protected file.
- Keep Office edit windows independent of the WinForms input queue. Use `tools/test-office-edit.ps1` for a separate UI thread, including the busy editor case. Test real Office clicks separately when a disposable file is available.
- For document and data-folder changes, stage the actual failure in a fixture. Deny replacement of an edited note, or update the source after scheduling relocation. Confirm the original stays recoverable.
- For Project Hub changes, use `tools/test-project-workspace.ps1` to verify persisted profiles, scoped tasks, notes, agent chats and files, and the project switch budget. Pump the UI after each timed switch to verify the selected chat actually changed. Exercise terminal drafts before and after the background save.
- For Workbench changes, use `tools/test-code-workbench.ps1`. Keep the non-Git fixture outside any repository. Exercise editor actions on the owning UI thread and check the original bytes and dirty state after a failed replacement. Inspect the outgoing file in the pre-revert copy.
- For workspace layout changes, use `tools/test-agent-reshape.ps1`. Compare canonical state across undo, redo and reload. Hash the layout files before sending malformed requests and verify sidebar updates without a restart.
- For Customization Studio changes, verify preset save and apply, fallback to the global look, chip hiding, and profile export and import. Inspect Flow Light and Atelier Dark contact sheets and the four Studio captures at both required parent sizes.
- For whole-app visual audits, use `tools/test-ui-sweep.ps1`. It walks 35 screen routes with synthetic content and captures labeled contact sheets. Add `-Interactions` to inventory visible native controls and record open menus, selected records, scrolled settings and sampled dialogs. Review narrow dark layouts and verify state changes with isolated fixtures. Test document close and save with `tools/test-document-close.ps1`.
- For Office PDF extraction tests on corporate PCs, keep synthetic plain-PDF fixtures in `%TEMP%` (outside DRM-monitored `D:\WORK\` folders) and rely on `OfficeCom.TryExtractPdfTextFallback`'s `/ToUnicode` CMap + `<hex>` decoder when Word's PDF converter is unavailable.
- For customer maps, reconcile the page constructors, sweep routes and shared tools. Trace handoffs through the receiver and its defaults. Probe the local executable with disposable files for failure paths. Distinguish observed failures, source-only findings and blocked integration checks. Use only reviewed synthetic UI crops in customer artifacts.
- For releases, start from an extracted source archive. Use Windows PowerShell and the current test binary, check embedded resources, and verify the shipped executable separately from the workspace source.

Update the history before replying. When you discover a proven rule or a procedure worth reusing, update the relevant lesson, guide or skill at the same time. Include any checks still open and distinguish synthetic tests from live behavior.
