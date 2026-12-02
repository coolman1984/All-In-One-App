# Isolated verification for Workspace Modes, Ctrl+K Vault/Memory/Tools, BrainWindow,
# Daily Snapshots & Shrink Guard (Store + AgentStore), Cron Dry-Run, Smart Mail MCP & SEEG Dry-Run,
# and Settings/Terminals performance.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::SetUnhandledExceptionMode([System.Windows.Forms.UnhandledExceptionMode]::ThrowException)

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$asm = [Reflection.Assembly]::LoadFile((Join-Path $root 'build-test\StickyNotesPro.test.exe'))
$S = [Reflection.BindingFlags]'Public,NonPublic,Static'
$I = [Reflection.BindingFlags]'Public,NonPublic,Instance'

function Assert($cond, $msg) { if (-not $cond) { throw "ASSERT FAILED: $msg" } }
function T($name) { return $asm.GetType("StickyPro.$name") }
function Call($type, $method, [object[]]$argv) {
    $t = T $type
    $m = $t.GetMethods($S) | Where-Object { $_.Name -eq $method -and $_.GetParameters().Count -eq $argv.Count } | Select-Object -First 1
    if (-not $m) { throw "Method not found: $type.$method/$($argv.Count)" }
    $ps = $m.GetParameters()
    $fixed = New-Object object[] $argv.Count
    for ($idx = 0; $idx -lt $argv.Count; $idx++) {
        $v = $argv[$idx]
        if ($v -is [Management.Automation.PSObject]) { $v = $v.PSObject.BaseObject }
        $fixed[$idx] = $v
    }
    try { return $m.Invoke($null, $fixed) }
    catch { throw "Call $type.$method failed: $($_.Exception.Message)" }
}

$fixture = Join-Path $root ('build-test\upgrades-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null

$storeT = T 'Store'
$origDir = $storeT.GetField('Dir', $S).GetValue($null)
$origImg = $storeT.GetField('ImgDir', $S).GetValue($null)

try {
    # Isolate Store.Dir
    $storeT.GetField('Dir', $S).SetValue($null, $fixture)
    $storeT.GetField('ImgDir', $S).SetValue($null, (Join-Path $fixture 'images'))
    [IO.Directory]::CreateDirectory((Join-Path $fixture 'images')) | Out-Null
    $storeT.GetField('lastDailySnapshotKey', $S).SetValue($null, '')
    $settings = [Activator]::CreateInstance((T 'Settings'))
    $storeT.GetField('Settings', $S).SetValue($null, $settings)
    $notes = $storeT.GetField('Notes', $S).GetValue($null); $notes.Clear()
    $tasks = $storeT.GetField('Tasks', $S).GetValue($null); $tasks.Clear()
    $prompts = $storeT.GetField('Prompts', $S).GetValue($null); $prompts.Clear()
    $clips = $storeT.GetField('Clips', $S).GetValue($null); $clips.Clear()
    (T 'SqliteVault').GetMethod('Close', $S).Invoke($null, @())

    # 1) Daily Snapshots + Shrink Guard (Store)
    for ($k = 1; $k -le 6; $k++) {
        $n = [Activator]::CreateInstance((T 'Note'))
        $n.Id = "n$k"; $n.Text = "Important note number $k"
        $notes.Add($n)
    }
    Call 'Store' 'RecordBaselineCounts' @()
    Call 'Store' 'MarkNotes' @()
    Call 'Store' 'SaveNow' @()
    # Second save now that notes.json exists on disk must capture today's daily snapshot
    $notes[0].Text = 'Important note number 1 edited'
    Call 'Store' 'MarkNotes' @()
    Call 'Store' 'SaveNow' @()

    $snapDir = $storeT.GetProperty('SnapshotsDir', $S).GetValue($null)
    $todayDir = Join-Path $snapDir ('daily-' + (Get-Date).ToString('yyyy-MM-dd'))
    Assert (Test-Path (Join-Path $todayDir 'notes.json')) 'Daily snapshot was not created once data existed.'

    # Shrink from 6 notes -> 1 note (must trigger Shrink Guard!)
    $notes.RemoveRange(1, 5)
    Call 'Store' 'MarkNotes' @()
    Call 'Store' 'SaveNow' @()
    $shrinkFiles = @(Get-ChildItem -LiteralPath $snapDir -Filter 'shrink-notes-*.json')
    Assert ($shrinkFiles.Count -ge 1) 'Shrink guard did not save pre-shrink snapshot for notes.json.'
    $shrinkBody = [IO.File]::ReadAllText($shrinkFiles[0].FullName)
    Assert ($shrinkBody -like '*Important note number 6*') 'Shrink guard snapshot missed original note content.'

    # 10-day daily snapshot retention check
    for ($d = 1; $d -le 12; $d++) {
        $oldDay = Join-Path $snapDir ('daily-2025-01-' + $d.ToString('00'))
        [IO.Directory]::CreateDirectory($oldDay) | Out-Null
    }
    $storeT.GetMethod('PruneDailySnapshots', $S).Invoke($null, @($snapDir, 10))
    $remainingDaily = @(Get-ChildItem -LiteralPath $snapDir -Directory -Filter 'daily-*')
    Assert ($remainingDaily.Count -eq 10) "Expected 10 daily snapshots after prune, got $($remainingDaily.Count)."

    # 2) AgentStore Chat Shrink Guard
    $chat = [Activator]::CreateInstance((T 'AgentChat'))
    $chat.Id = 'shrink-chat-test'; $chat.Title = 'Shrink test'
    for ($m = 1; $m -le 6; $m++) {
        $msg = [Activator]::CreateInstance((T 'AgentMsg'))
        $msg.Role = 'user'; $msg.Text = "Message $m"
        $chat.Messages.Add($msg)
    }
    Call 'AgentStore' 'Save' @($chat)
    Assert (Call 'AgentStore' 'FlushWrites' @()) 'AgentStore initial flush failed.'
    $chat.Messages.RemoveRange(1, 5)
    Call 'AgentStore' 'Save' @($chat)
    Assert (Call 'AgentStore' 'FlushWrites' @()) 'AgentStore second flush failed.'
    $chatShrinks = @(Get-ChildItem -LiteralPath $snapDir -Filter 'shrink-chat-*.json')
    Assert ($chatShrinks.Count -ge 1) 'AgentStore chat shrink guard did not trigger.'
    Assert (([IO.File]::ReadAllText($chatShrinks[0].FullName)) -like '*Message 6*') 'Chat shrink snapshot missed original messages.'

    # 3) Workspace Modes (NavModel + MainForm)
    $form = [Activator]::CreateInstance((T 'MainForm'))
    try {
        $form.SetWorkspaceMode('daily')
        Assert ($settings.WorkspaceMode -eq 'daily') 'SetWorkspaceMode did not persist daily.'
        $ctx = $form.PageContext()
        Assert ($ctx['workspace_mode'] -eq 'daily') 'PageContext did not report workspace_mode.'
        $navState = (T 'NavState').GetMethod('Of', $S).Invoke($null, @($settings))
        $dailyGroups = (T 'NavModel').GetMethods($S) | Where-Object { $_.Name -eq 'Layout' -and $_.GetParameters().Count -eq 4 } | Select-Object -First 1
        $resDaily = $dailyGroups.Invoke($null, @($form.NavPages, $navState, $false, 'daily'))
        $dailyKeys = @($resDaily | ForEach-Object { $_.Value } | ForEach-Object { $_.Key })
        Assert ($dailyKeys -contains 'tasks' -and $dailyKeys -contains 'documents') 'Daily workspace missing tasks/documents.'
        Assert ($dailyKeys -notcontains 'agents') 'Daily workspace should hide agents.'
        # Direct navigation still works even when filtered out of sidebar
        $form.ShowPage('agents')
        Assert ($form.Page -eq 'agents') 'Direct ShowPage failed while workspace filter was active.'
        $form.SetWorkspaceMode('dev')
        $resDev = $dailyGroups.Invoke($null, @($form.NavPages, $navState, $false, 'dev'))
        $devKeys = @($resDev | ForEach-Object { $_.Value } | ForEach-Object { $_.Key })
        Assert ($devKeys -contains 'agents' -and $devKeys -contains 'terminals') 'Dev workspace missing agents/terminals.'
        $form.SetWorkspaceMode('all')

        # 4) Ctrl+K Search over Vault, Memory, Dynamic Tools, Skills & Recordings
        $csvPath = Join-Path $fixture 'q4_factory_kpi.csv'
        [IO.File]::WriteAllText($csvPath, "line,yield_pct,notes`nL1,99.4,SuperYieldToken`nL2,98.7,Normal`n")
        $extRes = Call 'SqliteVault' 'ExtractAndStore' @($csvPath, $true, 1000)
        Assert ($extRes.ContainsKey('doc_id') -and [long]$extRes['doc_id'] -gt 0) 'Vault CSV extraction failed.'

        Call 'AgentMemory' 'MemoryManage' @('MEMORY.md', 'add', 'Remember AlphaMemoryToken for quarterly audit.', '') | Out-Null
        $builtIn = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        Call 'AgentMemory' 'ToolCreate' @('kpi_audit_tool', 'KPI Audit Tool', 'Checks SuperToolToken metrics', 'sql', 'SELECT 1 AS ok', $null, $true, $builtIn) | Out-Null
        Call 'AgentMemory' 'SkillManage' @('save', 'factory-audit-skill', "# Factory Audit`nChecks SuperSkillToken playbook", '') | Out-Null
        Call 'WorkflowRecorder' 'Start' @('Weekly Audit Demo', 'SuperRecToken steps') | Out-Null
        Call 'WorkflowRecorder' 'RecordClick' @(100, 100, 'left') | Out-Null
        Call 'WorkflowRecorder' 'Stop' @() | Out-Null

        $gsT = T 'GlobalSearch'
        $findM = $gsT.GetMethod('Find', $S)

        $vHits = @($findM.Invoke($null, @($form, 'SuperYieldToken')) | Where-Object { $_ -ne $null -and $_.Group.ToString() -eq 'Vault' })
        Assert ($vHits.Count -ge 1) 'Ctrl+K did not find Vault CSV content.'

        $mHits = @($findM.Invoke($null, @($form, 'AlphaMemoryToken')) | Where-Object { $_ -ne $null -and $_.Group.ToString() -eq 'Memory' })
        Assert ($mHits.Count -ge 1) 'Ctrl+K did not find MEMORY.md entry.'

        $tHits = @($findM.Invoke($null, @($form, 'SuperToolToken')) | Where-Object { $_ -ne $null -and $_.Group.ToString() -eq 'Tool' })
        Assert ($tHits.Count -ge 1) 'Ctrl+K did not find Dynamic Tool.'

        $sHits = @($findM.Invoke($null, @($form, 'SuperSkillToken')) | Where-Object { $_ -ne $null -and $_.Group.ToString() -eq 'Tool' })
        Assert ($sHits.Count -ge 1) 'Ctrl+K did not find Saved Skill.'

        $rHits = @($findM.Invoke($null, @($form, 'SuperRecToken')) | Where-Object { $_ -ne $null -and $_.Group.ToString() -eq 'Tool' })
        Assert ($rHits.Count -ge 1) 'Ctrl+K did not find Workflow Recording.'

        $aHits = @($findM.Invoke($null, @($form, 'Assistant Brain')) | Where-Object { $_ -ne $null -and $_.Group.ToString() -eq 'Action' })
        Assert ($aHits.Count -ge 1) 'Ctrl+K missing Assistant Brain quick action.'

        # 5) BrainWindow Light & Dark construction across all 4 tabs
        foreach ($dark in @($false, $true)) {
            $settings.Dark = $dark
            (T 'Ui').GetMethod('ApplyLook', $S).Invoke($null, @())
            foreach ($tab in @('memory', 'vault', 'tools', 'recordings')) {
                $bw = [Activator]::CreateInstance((T 'BrainWindow'), [object[]]@($tab, $null))
                try {
                    Assert ($bw.Controls.Count -gt 0) "BrainWindow empty on tab $tab (dark=$dark)."
                } finally { $bw.Dispose() }
            }
        }
        $settings.Dark = $false
        (T 'Ui').GetMethod('ApplyLook', $S).Invoke($null, @())
    } finally { $form.Dispose() }

    # 6) Cron Dry-Run (zero side effects + readiness validation)
    $overdueTask = [Activator]::CreateInstance((T 'TaskItem'))
    $overdueTask.Id = 't1'; $overdueTask.Title = 'Overdue Audit'; $overdueTask.Due = (Get-Date).AddDays(-1).Ticks
    $tasks.Add($overdueTask)

    $cronManage = (T 'CronEngine').GetMethod('Manage', $S)
    $created = $cronManage.Invoke($null, @('create', '', 'KPI DryRun Job', 'every:30m', '', '', 'overdue_tasks', '', $true, $false, 15, 'kpi_audit_tool', $null, '', ''))
    $jobId = $created['job']['id']
    $dry = $cronManage.Invoke($null, @('dry_run', $jobId, $null, $null, $null, $null, $null, $null, $null, $null, 15, $null, $null, $null, $null))
    Assert ($dry['dry_run'] -eq $true) 'Dry-run flag missing.'
    Assert ($dry['ready'] -eq $true -and $dry['action_ready'] -eq $true) 'Dry-run should report ready for valid dynamic tool.'
    Assert ($dry['would_trigger'] -eq $true) 'Dry-run should detect overdue task pre-check.'
    Assert ($dry['action_kind'] -eq 'dynamic_tool') 'Dry-run action_kind mismatch.'
    $jobsAfter = Call 'CronEngine' 'LoadJobs' @()
    $storedJob = $jobsAfter | Where-Object { $_.id -eq $jobId } | Select-Object -First 1
    Assert ([string]::IsNullOrEmpty($storedJob.last_run_utc) -and [string]::IsNullOrEmpty($storedJob.run_status)) 'Dry-run mutated job state!'

    # Missing tool dry-run should report not ready
    $createdBad = $cronManage.Invoke($null, @('create', '', 'Broken Tool Job', 'every:30m', '', '', 'none', '', $true, $false, 15, 'missing_tool_xyz', $null, '', ''))
    $dryBad = $cronManage.Invoke($null, @('dry_run', $createdBad['job']['id'], $null, $null, $null, $null, $null, $null, $null, $null, 15, $null, $null, $null, $null))
    Assert ($dryBad['ready'] -eq $false -and $dryBad['action_ready'] -eq $false) 'Dry-run failed to catch missing dynamic tool.'

    $cw = [Activator]::CreateInstance((T 'CronWindow'))
    try {
        Assert ($null -ne $cw.GetType().GetField('dryRun', $I).GetValue($cw)) 'CronWindow missing Dry run button.'
    } finally { $cw.Dispose() }

    # 7) Smart Mail MCP (Knox fixture + SEEG Mail API dry-run & safety rules)
    $mailRoot = Join-Path $fixture 'knox_user'
    $inboxDir = Join-Path $mailRoot 'AUTO_INBOX'
    [IO.Directory]::CreateDirectory($inboxDir) | Out-Null
    [IO.File]::WriteAllText((Join-Path $mailRoot 'UserSavedBoxInfo.xml'), '<boxes/>')
    $eml = "From: Alice <alice@samsung.com>`r`nTo: owner@samsung.com`r`nSubject: Weekly Factory KPI Report`r`nDate: Tue, 01 Dec 2026 09:00:00 +0200`r`nMIME-Version: 1.0`r`nContent-Type: text/plain; charset=utf-8`r`n`r`nYield reached 99.4 percent on Line 1.`r`n"
    $sampleMail = Join-Path $inboxDir 'sample1.mysingle'
    [IO.File]::WriteAllText($sampleMail, $eml)
    (T 'MailBox').GetField('RootOverride', $S).SetValue($null, $mailRoot)
    try {
        $fRes = Call 'MailApi' 'Folders' @($true)
        Assert ($fRes['ok'] -eq $true -and $fRes['total_messages'] -eq 1) 'MailApi.Folders did not detect fixture mailbox.'
        $sRes = Call 'MailApi' 'Search' @('Factory', 'inbox', 10, 5)
        Assert ($sRes['ok'] -eq $true -and $sRes['count'] -eq 1) 'MailApi.Search did not find fixture mail.'
        $rRes = Call 'MailApi' 'Read' @($sampleMail, 5000)
        Assert ($rRes['ok'] -eq $true -and $rRes['subject'] -like '*Weekly Factory KPI*' -and $rRes['body'] -like '*99.4*') 'MailApi.Read failed to parse mail body/headers.'
    } finally {
        (T 'MailBox').GetField('RootOverride', $S).SetValue($null, $null)
    }

    # SEEG Mail dry-run + multi-recipient guard + size guard
    $seegDry = Call 'MailApi' 'SendSeeg' @('me@samsung.com', '', 'Test Report', '<p>Hello KPI</p>', $null, $null, $false, $false, 3.5, $true, '')
    Assert ($seegDry['ok'] -eq $true -and $seegDry['dry_run'] -eq $true -and $seegDry['sent'] -eq $false -and $seegDry['from'] -eq 'SEEG.AX@samsung.com') 'SEEG dry-run failed contract check.'
    $multiBlocked = $false
    try {
        Call 'MailApi' 'SendSeeg' @('a@samsung.com,b@samsung.com', '', 'Test', '<p>Hi</p>', $null, $null, $true, $false, 3.5, $true, 'http://127.0.0.1:1/unused') | Out-Null
    } catch { $multiBlocked = $true }
    Assert $multiBlocked 'SEEG multi-recipient safety guard did not block send without real_recipients=true.'

    # 8) MCP Schema includes all new tools
    $names = (T 'ApiTools').GetProperty('Names', $S).GetValue($null)
    foreach ($tn in @('workspace_mode', 'mail_folders', 'mail_search', 'mail_read', 'mail_send_seeg')) {
        Assert ($names.Contains($tn)) "ApiTools schema missing $tn."
    }

    # 9) SettingsForm & TerminalPage fast construction (cached font families + warmup)
    (T 'Ui').GetMethod('InstalledFontFamilies', $S).Invoke($null, @()) | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $sf = [Activator]::CreateInstance((T 'SettingsForm'), [object[]]@($false))
    $sw.Stop(); $settingsMs = $sw.ElapsedMilliseconds
    $sf.Dispose()
    $sw.Restart()
    $tp = [Activator]::CreateInstance((T 'TerminalPage'))
    $sw.Stop(); $termMs = $sw.ElapsedMilliseconds
    $tp.Dispose()

    Write-Host ("UPGRADES OK: snapshots, shrink-guard, workspaces, ctrl+k vault/memory/tools, brain-ui, cron-dry-run, mail-mcp, seeg-dry-run (Settings=${settingsMs}ms, Terminals=${termMs}ms)")
}
finally {
    (T 'SqliteVault').GetMethod('Close', $S).Invoke($null, @())
    $storeT.GetField('Dir', $S).SetValue($null, $origDir)
    $storeT.GetField('ImgDir', $S).SetValue($null, $origImg)
    try { Remove-Item -Recurse -Force $fixture -ErrorAction SilentlyContinue } catch { }
}
