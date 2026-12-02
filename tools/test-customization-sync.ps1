param([ValidateSet('A','B','All')][string]$Part = 'All')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Web.Extensions
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
Add-Type -ReferencedAssemblies System.Windows.Forms.dll, System.Core.dll -TypeDefinition @'
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
public static class WorkspaceStudioFixture
{
    public static void Click(Button button)
    {
        button.BeginInvoke(new Action(() =>
        {
            var previous = SynchronizationContext.Current;
            try
            {
                if (!(previous is WindowsFormsSynchronizationContext))
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                button.PerformClick();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        }));
    }

    public static Task<object> Invoke(Control owner, MethodInfo method, object[] args)
    {
        var done = new TaskCompletionSource<object>();
        owner.BeginInvoke(new Action(async () =>
        {
            try
            {
                object result;
                var previous = SynchronizationContext.Current;
                try
                {
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    result = method.Invoke(owner, args);
                }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                var pending = result as Task;
                if (pending != null) await pending.ConfigureAwait(false);
                done.SetResult(result);
            }
            catch (Exception ex) { done.SetException(ex); }
        }));
        return done.Task;
    }
}
'@
$root = Split-Path -Parent $PSScriptRoot
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $root 'build-test\StickyNotesPro.test.exe'))
$flags = [Reflection.BindingFlags]'Static,Public,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('all-in-one-studio-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
$serializer = New-Object Web.Script.Serialization.JavaScriptSerializer

function Assert($value, [string]$message) { if (-not $value) { throw $message } }
function Type-Of([string]$name) { $assembly.GetType("StickyPro.$name", $true) }
function Call([string]$type, [string]$method, [object[]]$values = @()) {
    $argsArray = New-Object object[] $values.Length
    for ($index = 0; $index -lt $values.Length; $index++) {
        if ($values[$index] -is [Management.Automation.PSObject]) { $argsArray[$index] = $values[$index].PSObject.BaseObject }
        else { $argsArray[$index] = $values[$index] }
    }
    return ,((Type-Of $type).GetMethod($method, $flags).Invoke($null, $argsArray))
}
function Wait-For([scriptblock]$predicate, [string]$label) {
    $deadline = [datetime]::UtcNow.AddSeconds(12)
    while (-not (& $predicate)) {
        if ([datetime]::UtcNow -ge $deadline) { throw "Timed out waiting for $label" }
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 12
    }
}
function Await($pending) { Wait-For { $pending.IsCompleted } 'background work'; return ,$pending.GetAwaiter().GetResult() }
function Tool([string]$tool, [hashtable]$inputValues) {
    $map = $serializer.DeserializeObject(($inputValues | ConvertTo-Json -Depth 16 -Compress))
    $result = Call 'ApiTools' 'Run' @($tool, $map)
    [Windows.Forms.Application]::DoEvents()
    return ,$serializer.DeserializeObject($result)
}
function Child-Field($target, [string]$name) { return ,$target.GetType().GetField($name, $instance).GetValue($target) }
function Find-Button($parent, [string]$text) {
    foreach ($child in $parent.Controls) {
        if ($child -is [Windows.Forms.Button] -and $child.Text -eq $text) { return $child }
        $inside = Find-Button $child $text
        if ($inside) { return $inside }
    }
}

if ($Part -ne 'B') {
$store = Type-Of 'Store'
$store.GetField('DirOverride', $flags).SetValue($null, $fixture)
[void](Call 'Store' 'Load')
$settings = $store.GetField('Settings', $flags).GetValue($null)
$settings.Design = 'flow'; $settings.Dark = $false; $settings.AccentColor = ''; $settings.Theme = 9; $settings.MonoFontSize = 10
[void](Call 'Ui' 'ApplyProjectLook' @($null))

foreach ($id in 'studio','plain') {
    $path = Join-Path $fixture $id
    [void][IO.Directory]::CreateDirectory($path)
    $saved = Tool 'project_save' @{id=$id;name="$id workspace";folder=$path}
    Assert $saved.ok "Could not create $id"
}
Assert ((Tool 'project_switch' @{id='studio'}).ok) 'Could not select studio project.'
$layout = @{Id='studio-seed';Name='Studio seed';ProjectId='studio';GridMode='2col';Slots=@(@{Kind='tasks'},@{Kind='notes'})}
Assert ((Tool 'ui_reshape' @{action='set_layout';layout=$layout}).ok) 'Could not seed workspace layout.'

$form = [Activator]::CreateInstance((Type-Of 'MainForm'), $true)
$studio = $null
try {
    $form.ShowInTaskbar = $false; $form.StartPosition = 'Manual'; $form.Location = [Drawing.Point]::new(-10000,-10000)
    $form.Size = [Drawing.Size]::new(760,650)
    $form.Show(); $form.ShowPage('project')
    $studio = [Activator]::CreateInstance((Type-Of 'CustomStudio'), $instance, $null, [object[]]@($form), $null)
    $studio.StartPosition = 'Manual'; $studio.Location = $form.Location
    $studio.Show($form)
    [Windows.Forms.Application]::DoEvents()
    $tabs = Child-Field $studio 'tabs'
    $move = $studio.GetType().GetMethod('MoveSlot', $instance)
    [void]$move.Invoke($studio, [object[]]@(1,0))
    (Child-Field $studio 'weight').Value = 205
    (Child-Field $studio 'layoutName').Text = 'Release workspace preset'
    $save = Find-Button $studio 'Save preset'
    Assert ($save.Visible -and $save.Width -gt 0) 'The Save preset entry point was missing.'
    [WorkspaceStudioFixture]::Click($save)
    Wait-For { (Child-Field $studio 'status').Text -eq 'Preset saved.' } 'preset save'
    $preset = (Call 'UiReshape' 'Snapshot').Layouts | Where-Object Name -eq 'Release workspace preset'
    Assert ($preset.Slots[0].Kind -eq 'notes' -and $preset.Slots[0].Weight -eq 205) 'The slot order or weight did not persist.'
    $apply = Find-Button $studio 'Apply layout'
    [WorkspaceStudioFixture]::Click($apply)
    Wait-For { $form.PageContext().workspace_layout -eq $preset.Id } 'preset application'

    $tabs.SelectedIndex = 1
    (Child-Field $studio 'overrideLook').Checked = $true
    (Child-Field $studio 'design').SelectedItem = 'atelier'
    (Child-Field $studio 'dark').Checked = $true
    (Child-Field $studio 'accent').Text = '#7391C2'
    (Child-Field $studio 'codeSize').Value = 13.5
    (Child-Field $studio 'density').SelectedItem = 'compact'
    [WorkspaceStudioFixture]::Click((Find-Button $studio 'Save look'))
    $ui = Type-Of 'Ui'
    Wait-For { $ui.GetField('Dark', $flags).GetValue($null) -and $ui.GetProperty('Look', $flags).GetValue($null) -eq 'atelier' } 'per-project look'
    Assert ($ui.GetProperty('WorkspaceCodeSize', $flags).GetValue($null) -eq 13.5 -and $ui.GetProperty('WorkspaceDensity', $flags).GetValue($null) -eq 'compact') 'Code font and density did not apply.'
    Assert ($settings.Design -eq 'flow' -and -not $settings.Dark -and $settings.MonoFontSize -eq 10) 'Project look changed the saved global preferences.'
    Assert ($form.SwitchProject('plain')) 'Could not switch to the unthemed project.'
    Wait-For { -not $ui.GetField('Dark', $flags).GetValue($null) -and $ui.GetProperty('Look', $flags).GetValue($null) -eq 'flow' } 'global look fallback'
    Assert ($ui.GetProperty('WorkspaceCodeSize', $flags).GetValue($null) -eq 10) 'The global code font did not return.'
    Assert ($form.SwitchProject('studio')) 'Could not return to the customized project.'
    Wait-For { $ui.GetField('Dark', $flags).GetValue($null) } 'restored project look'

    $tabs.SelectedIndex = 2
    $checklist = Child-Field $studio 'chips'
    $checklist.SetItemChecked(1, $false)
    Assert ($settings.TopBarHiddenChips -contains 'cpu') 'The top bar checkbox did not persist the chip preference.'
    $top = Child-Field $form 'topBar'
    $topChips = Child-Field $top 'chips'
    $cpu = $topChips | Where-Object Key -eq 'cpu'
    Assert ($null -ne $cpu -and -not $cpu.Visible) 'The CPU chip stayed visible after being hidden.'

    $export = Join-Path $fixture 'studio.aio-profile.json'
    $current = Call 'ProjectStore' 'Find' @('studio')
    [void](Await (Call 'CustomStudio' 'ExportProfile' @($export, $current)))
    Assert (Test-Path -LiteralPath $export) 'Profile export did not write a bundle.'
    Assert ((Tool 'project_save' @{id='studio';name='Temporary name'}).ok) 'Could not change the profile before restoring it.'
    $loaded = Await (Call 'CustomStudio' 'ImportProfile' @($export))
    $restored = Call 'ProjectStore' 'Find' @('studio')
    Assert ($restored.Name -eq $current.Name -and $restored.ThemeOverrideJson -eq $current.ThemeOverrideJson) 'Profile import did not restore the project look and name.'
    Assert ($loaded.HiddenChips -contains 'cpu' -and $loaded.Workspace.Layouts.Id -contains $preset.Id) 'The profile omitted the selected preset or chip preferences.'

    $malformed = Join-Path $fixture 'malformed.aio-profile.json'
    [IO.File]::WriteAllText($malformed, '{"SchemaVersion":1,"Project":{"Id":"wrong","Name":"Must not be added"},"Workspace":{"Layouts":[{"Id":"broken","Name":"Bad","Slots":[]}]}}')
    $before = $serializer.Serialize((Call 'UiReshape' 'Canonical' @((Call 'UiReshape' 'Snapshot'))))
    $rejected = $false
    try { [void](Await (Call 'CustomStudio' 'ImportProfile' @($malformed))) } catch { $rejected = $true }
    Assert ($rejected -and $null -eq (Call 'ProjectStore' 'Find' @('wrong'))) 'A malformed bundle changed project data.'
    $after = $serializer.Serialize((Call 'UiReshape' 'Canonical' @((Call 'UiReshape' 'Snapshot'))))
    Assert ($after -ceq $before) 'A malformed bundle changed workspace data.'
}
finally { if ($studio) { $studio.Dispose() }; $form.Dispose() }
Write-Host 'CUSTOMIZATION PART A OK: preset authoring, per-project appearance and fallback, chip visibility, profile round-trip and invalid input'
}

if ($Part -eq 'A') { return }

function New-Record([string]$type, [hashtable]$properties) {
    $item = [Activator]::CreateInstance((Type-Of $type))
    foreach ($name in $properties.Keys) { $item.$name = $properties[$name] }
    return $item
}
function Read-Bundle([string]$path) {
    return $serializer.Deserialize([IO.File]::ReadAllText($path), (Type-Of 'SyncBundle'))
}
function Outbox([string]$data) { return Join-Path $data 'sync\workspace-outbox.json' }
function Exchange([string]$share, [string]$data, $sample, $team = $null, [bool]$expected = $true, $beforeCommit = $null) {
    $script:mergeReached = $false
    $script:backupDirectory = Join-Path $data 'snapshots'
    $apply = [Action[StickyPro.SyncBundle,StickyPro.SyncBundle]]{
        param($before, $after)
        $script:mergeReached = $true
        Assert (@(Get-ChildItem -LiteralPath $script:backupDirectory -Filter 'pre-sync-*.json').Count -gt 0) 'No rollback copy existed before apply.'
    }
    if ($beforeCommit) { $apply = $beforeCommit }
    $reachable = Call 'ProjectSync' 'Exchange' @($share, $data, $sample, $team, $apply, $null, $null)
    Assert ($reachable -eq $expected) "Unexpected transport result for $($sample.DeviceId)"
    return Read-Bundle (Outbox $data)
}

$share = Join-Path $fixture 'workspace-share'
$aData = Join-Path $fixture 'device-a'
$bData = Join-Path $fixture 'device-b'
[void][IO.Directory]::CreateDirectory($share)
$now = [datetime]::UtcNow.Ticks
$a = New-Record 'SyncBundle' @{DeviceId='dev-A';Machine='Fixture A'}
$b = New-Record 'SyncBundle' @{DeviceId='dev-B';Machine='Fixture B'}
$a.Projects.Add((New-Record 'ProjectProfile' @{Id='tie';Name='A tie';Updated=$now}))
$a.Projects.Add((New-Record 'ProjectProfile' @{Id='newer';Name='Newer A';Updated=$now}))
$a.Projects.Add((New-Record 'ProjectProfile' @{Id='delete-me';Name='From A';Updated=$now}))
$b.Projects.Add((New-Record 'ProjectProfile' @{Id='tie';Name='B tie';Updated=$now}))
$b.Projects.Add((New-Record 'ProjectProfile' @{Id='newer';Name='Older B';Updated=$now - 60000000}))
$b.Projects.Add((New-Record 'ProjectProfile' @{Id='only-b';Name='Independent B';Updated=$now}))
$layout = New-Record 'WorkspaceLayoutSpec' @{Id='synced-layout';Name='Shared layout';GridMode='focus';Updated=$now}
$layout.Slots.Add((New-Record 'SlotSpec' @{Kind='workbench'}))
$a.Layouts.Add($layout)
$a.Actions.Add((New-Record 'CustomActionDef' @{Id='synced-action';Label='Review';Target='Fixture prompt'}))
$a.Pages.Add((New-Record 'CustomPageDef' @{Slug='synced-page';Title='Shared page';LayoutId='synced-layout';Updated=$now}))
$a.SelectedLayouts['only-b'] = 'synced-layout'
$a.VisualSettings['HeadingFont'] = 'Segoe UI'
$a.DeletedIds['project:old-deletion'] = [datetime]::UtcNow.AddDays(-31).Ticks

$a = Exchange $share $aData $a
Assert (-not $a.DeletedIds.ContainsKey('project:old-deletion')) 'A tombstone more than 30 days old survived.'
$b = Exchange $share $bData $b
Assert ($script:mergeReached) 'First incoming merge was skipped.'
Assert (($b.Projects | Where-Object Id -eq 'tie').Name -ceq 'B tie') 'Equal UTC ticks did not choose dev-B.'
Assert (($b.Projects | Where-Object Id -eq 'newer').Name -ceq 'Newer A') 'Newer UTC ticks lost to a larger device ID.'
Assert ($b.Layouts[0].Id -eq 'synced-layout' -and $b.Actions[0].Id -eq 'synced-action' -and
    $b.Pages[0].Slug -eq 'synced-page' -and $b.SelectedLayouts['only-b'] -eq 'synced-layout' -and
    $b.VisualSettings['HeadingFont'] -eq 'Segoe UI') 'Some workspace item types were missing from the merge.'
$bBackup = Read-Bundle ((Get-ChildItem -LiteralPath (Join-Path $bData 'snapshots') -Filter 'pre-sync-*.json')[0].FullName)
Assert (($bBackup.Projects | Where-Object Id -eq 'newer').Name -eq 'Older B') 'The rollback snapshot omitted the values before merge.'
$a = Exchange $share $aData $a
Assert ($a.Projects.Id -contains 'only-b' -and $a.Versions['project:tie'].DeviceId -ceq 'dev-B') 'Relay failed to preserve the winning device.'

$a.Projects.Remove(($a.Projects | Where-Object Id -eq 'delete-me')) | Out-Null
$a = Exchange $share $aData $a
$b = Exchange $share $bData $b
Assert ($b.Projects.Id -notcontains 'delete-me' -and $b.DeletedIds.ContainsKey('project:delete-me')) 'A stale profile resurrected after deletion.'
$a = Exchange $share $aData $a
Assert ($a.DeletedIds['project:delete-me'] -eq $b.DeletedIds['project:delete-me']) 'A relay changed the deletion revision.'

$offline = Join-Path $fixture 'workspace-share-away'
$fixturePath = [IO.Path]::GetFullPath($fixture).TrimEnd('\') + '\'
foreach ($path in $share,$offline) {
    Assert ([IO.Path]::GetFullPath($path).StartsWith($fixturePath, [StringComparison]::OrdinalIgnoreCase)) 'Share fixture escaped its temporary root.'
}
$script:shareToMove = $share
$script:offlineDestination = $offline
$offlineApply = [Action[StickyPro.SyncBundle,StickyPro.SyncBundle]]{
    param($before, $after)
    [IO.Directory]::Move($script:shareToMove, $script:offlineDestination)
}
($b.Projects | Where-Object Id -eq 'tie').Name = 'B while offline'
($b.Projects | Where-Object Id -eq 'tie').Updated = $now + 30000000
$b = Exchange $share $bData $b
$a = Exchange $share $aData $a $null $false $offlineApply
Assert (-not [IO.Directory]::Exists($share)) 'The exchange recreated the missing transport root.'
($a.Projects | Where-Object Id -eq 'newer').Name = 'Local change queued'
($a.Projects | Where-Object Id -eq 'newer').Updated = $now + 45000000
$a = Exchange $share $aData $a $null $false
Assert (($a.Projects | Where-Object Id -eq 'newer').Name -eq 'Local change queued') 'The offline outbox lost a local edit.'
[IO.Directory]::Move($offline, $share)
$a = Exchange $share $aData $a
$b = Exchange $share $bData $b
Assert (($b.Projects | Where-Object Id -eq 'newer').Name -eq 'Local change queued' -and
    ($a.Projects | Where-Object Id -eq 'tie').Name -eq 'B while offline') 'The devices did not converge after the folder returned.'

$teamShare = Join-Path $fixture 'team-share'
$clients = @()
try {
    foreach ($name in 'team-a','team-b') {
        $client = [Activator]::CreateInstance((Type-Of 'TeamClient'), @([string](Join-Path $fixture $name)))
        $client.Local.Name = $name
        $client.Local.KeyContainer = 'AIO-SyncRelease-' + [guid]::NewGuid().ToString('N')
        $client.Local.DeviceKeyContainer = 'AIO-SyncDevice-' + [guid]::NewGuid().ToString('N')
        $client.SaveLocal()
        $clients += $client
    }
    $admin,$member = $clients
    $admin.Create($teamShare, 'Workspace sync fixture', 'fixture passphrase')
    Assert (Call 'TeamSecurity' 'Unlock' @($admin,'fixture passphrase')) 'Fixture team administrator could not unlock.'
    $member.Join($teamShare)
    $teamA = New-Record 'SyncBundle' @{DeviceId=$admin.Me}
    $teamB = New-Record 'SyncBundle' @{DeviceId=$member.Me}
    $teamA.Projects.Add((New-Record 'ProjectProfile' @{Id='encrypted';Name='Fixture confidential project';Updated=$now}))
    [void](Exchange $teamShare $admin.LocalDir $teamA $admin)
    $encrypted = Join-Path $teamShare ('sync\' + $admin.Me + '\bundle.enc')
    $raw = [IO.File]::ReadAllText($encrypted)
    Assert (-not $raw.Contains('Fixture confidential project') -and ([IO.Path]::GetExtension($encrypted) -eq '.enc')) 'A Team bundle was readable at rest.'
    [void](Exchange $teamShare $member.LocalDir $teamB $member $false)
    [void](Call 'TeamSecurity' 'Approve' @($admin,$member.Me))
    $member.RefreshPolicy()
    $signed = $raw | ConvertFrom-Json
    $signed.Signature = 'AAAA'
    $tampered = $signed | ConvertTo-Json -Compress
    Assert ($null -eq (Call 'ProjectSync' 'OpenTeamBundle' @($member,$admin.Me,$tampered))) 'A forged Team bundle passed verification.'
    $teamB = Exchange $teamShare $member.LocalDir $teamB $member
    Assert ($teamB.Projects[0].Name -eq 'Fixture confidential project') 'Approved member failed to decrypt and merge the bundle.'
}
finally {
    foreach ($client in $clients) {
        try { [void](Call 'Releases' 'DeleteKey' @($client)) } catch {}
        try { [void](Call 'TeamSecurity' 'DeleteDeviceKey' @($client)) } catch {}
    }
}

$store = Type-Of 'Store'
$live = Join-Path $fixture 'live-app'
$code = Join-Path $fixture 'watched-project'
[void][IO.Directory]::CreateDirectory($live)
[void][IO.Directory]::CreateDirectory($code)
$store.GetField('DirOverride', $flags).SetValue($null, $live)
[void](Call 'Store' 'Load')
$settings = $store.GetField('Settings', $flags).GetValue($null)
$settings.SyncEnabled = $false
$codeFile = Join-Path $code 'watch.txt'
[IO.File]::WriteAllText($codeFile, 'first version')
[void](Call 'ProjectSync' 'Start')
$watchForm = $null
try {
    Assert ((Tool 'project_save' @{id='watched';name='Watched workspace';folder=$code}).ok) 'Could not create watcher project.'
    Assert ((Tool 'project_switch' @{id='watched'}).ok) 'Could not select watcher project.'
    $watchForm = [Activator]::CreateInstance((Type-Of 'MainForm'), $true)
    $watchForm.ShowInTaskbar = $false; $watchForm.StartPosition = 'Manual'; $watchForm.Location = [Drawing.Point]::new(-10000,-10000)
    $watchForm.Show(); $watchForm.ShowPage('workbench')
    $editorHost = $watchForm.ProjectWorkbench()
    $openFile = $editorHost.GetType().GetMethod('OpenAsync', $instance)
    [void](Await ([WorkspaceStudioFixture]::Invoke($editorHost, $openFile, [object[]]@($codeFile.PSObject.BaseObject, 0))))
    $document = (Child-Field $editorHost 'tabs').SelectedTab.Tag
    $watcherField = (Type-Of 'ProjectSync').GetField('watcher', $flags)
    Wait-For { $null -ne $watcherField.GetValue($null) } 'active project watcher'
    [IO.File]::WriteAllText($codeFile, 'external clean update')
    Wait-For { $document.Editor.Text -eq 'external clean update' } 'clean editor reload'
    Assert (-not $document.DiskAlert.Visible) 'Clean tab showed an unnecessary conflict banner.'
    $document.Editor.Text = 'unsaved editor content'
    [IO.File]::WriteAllText($codeFile, 'external dirty update')
    Wait-For { $document.DiskAlert.Visible } 'dirty editor warning'
    Assert ($document.Editor.Text -eq 'unsaved editor content' -and $document.Dirty) 'The watcher replaced unsaved editor content.'
    $reload = Find-Button $document.DiskAlert 'Reload'
    Assert ($reload.Visible -and (Find-Button $document.DiskAlert 'Diff').Visible) 'The file changed banner had no Reload or Diff actions.'
    [WorkspaceStudioFixture]::Click($reload)
    Wait-For { $document.Editor.Text -eq 'external dirty update' } 'explicit reload'
    $draft = Get-ChildItem -LiteralPath (Join-Path $live 'snapshots') -Filter 'workbench-reload-*' | Select-Object -First 1
    Assert ($draft -and [IO.File]::ReadAllText($draft.FullName) -eq 'unsaved editor content') 'Explicit reload discarded the editor draft.'
    foreach ($path in '.git\objects\ab','build-test\out.txt','nested\node_modules\a.js') {
        Assert (Call 'ProjectSync' 'IgnorePath' @($path)) "Watcher did not ignore $path"
    }
    Assert (-not (Call 'ProjectSync' 'IgnorePath' @('.git\index'))) 'Watcher ignored Git index changes.'
    $settings.SyncFolder = $share
    $settings.SyncEnabled = $true
    [void](Await (Call 'ProjectSync' 'SyncNow'))
    Assert ((Type-Of 'ProjectSync').GetProperty('Status', $flags).GetValue($null) -eq 'synced') 'The running app did not reach Synced.'
    $workspace = Call 'UiReshape' 'Snapshot'
    Assert ((Call 'ProjectStore' 'Find' @('newer')).Name -eq 'Local change queued' -and
        $workspace.Pages.Slug -contains 'synced-page') 'The running app did not persist incoming projects and workspace pages together.'
    $liveBackup = Get-ChildItem -LiteralPath (Join-Path $live 'snapshots') -Filter 'pre-sync-*.json' | Select-Object -First 1
    $restorable = Get-Content -LiteralPath $liveBackup.FullName -Raw | ConvertFrom-Json
    Assert ($restorable.Projects.Id -contains 'watched' -and $null -ne $restorable.Workspace) 'The running app failed to save the full local rollback state.'
}
finally {
    [void](Call 'ProjectSync' 'Stop')
    if ($watchForm) { $watchForm.Dispose() }
}
Write-Host 'CUSTOMIZATION PART B OK: folder LWW and device tie, tombstones, rollback, outage and retry, authenticated Team sync, live editor reload and preserved draft'
