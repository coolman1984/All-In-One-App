$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Web.Extensions
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
Add-Type -ReferencedAssemblies System.Windows.Forms.dll, System.Core.dll -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
public static class WorkbenchToolTest
{
    public static Task<string> Run(MethodInfo method, string tool, Dictionary<string, object> args)
    {
        return Task.Run(() => (string)method.Invoke(null, new object[] { tool, args }));
    }

    public static Task<object> OnUi(Control owner, object target, MethodInfo method, object[] args)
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
                    if (!(previous is WindowsFormsSynchronizationContext))
                        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    result = method.Invoke(target, args);
                }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                var pending = result as Task;
                if (pending != null)
                {
                    await pending.ConfigureAwait(false);
                    var property = pending.GetType().GetProperty("Result");
                    result = property == null ? null : property.GetValue(pending, null);
                }
                done.SetResult(result);
            }
            catch (Exception ex) { done.SetException(ex); }
        }));
        return done.Task;
    }
}
'@
$root = Split-Path -Parent $PSScriptRoot
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'build-test\StickyNotesPro.test.exe'))
$flags = [Reflection.BindingFlags]'Static,Public,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$data = Join-Path ([IO.Path]::GetTempPath()) ('all-in-one-workbench-' + [Guid]::NewGuid().ToString('N'))
$repo = Join-Path $data 'test repository'
$plain = Join-Path $data 'plain folder'
[void][IO.Directory]::CreateDirectory($repo)
[void][IO.Directory]::CreateDirectory($plain)
$json = New-Object Web.Script.Serialization.JavaScriptSerializer
$utf8 = [Text.UTF8Encoding]::new($false)
$bomUtf8 = [Text.UTF8Encoding]::new($true)

function Assert($condition, [string]$detail) { if (-not $condition) { throw $detail } }
function Type-Of([string]$name) { $asm.GetType("StickyPro.$name", $true) }
function Call([string]$type, [string]$method, [object[]]$argv = @()) {
    $fixed = New-Object object[] $argv.Length
    for ($i = 0; $i -lt $argv.Length; $i++) {
        if ($argv[$i] -is [Management.Automation.PSObject]) { $fixed[$i] = $argv[$i].PSObject.BaseObject }
        else { $fixed[$i] = $argv[$i] }
    }
    return ,((Type-Of $type).GetMethod($method, $flags).Invoke($null, $fixed))
}
function Pump-Until([scriptblock]$finished, [string]$description) {
    $stop = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $finished)) {
        if ($stop.ElapsedMilliseconds -gt 15000) { throw "Timed out waiting for $description" }
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 15
    }
}
function Await($pending) {
    Pump-Until { $pending.IsCompleted } 'background work'
    try { return ,$pending.GetAwaiter().GetResult() }
    catch { throw ($_.Exception.ToString() + [Environment]::NewLine + $_.ScriptStackTrace) }
}
function Tool([string]$name, [hashtable]$values) {
    $map = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    foreach ($key in $values.Keys) { $map.Add($key, $values[$key]) }
    $method = (Type-Of 'ApiTools').GetMethod('Run', $flags)
    if ((Type-Of 'App').GetField('I', $flags).GetValue($null)) { $answer = Await ([WorkbenchToolTest]::Run($method, $name, $map)) }
    else { $answer = Call 'ApiTools' 'Run' @($name, $map) }
    return ,$json.DeserializeObject($answer)
}
function Git([string[]]$arguments) {
    $output = & git.exe -C $repo @arguments
    if ($LASTEXITCODE -ne 0) { throw "Fixture git $($arguments[0]) failed" }
    return $output
}
function Editor($workbench) {
    $tabs = $workbench.GetType().GetField('tabs', $instance).GetValue($workbench)
    return $tabs.SelectedTab.Controls | Where-Object { $_ -is [Windows.Forms.RichTextBox] }
}
function Editor-Call($target, [string]$method, [object[]]$argv = @()) {
    $call = $target.GetType().GetMethod($method, $instance)
    $fixed = New-Object object[] $argv.Length
    for ($i = 0; $i -lt $argv.Length; $i++) {
        if ($argv[$i] -is [Management.Automation.PSObject]) { $fixed[$i] = $argv[$i].PSObject.BaseObject }
        else { $fixed[$i] = $argv[$i] }
    }
    return ,(Await ([WorkbenchToolTest]::OnUi($target, $target, $call, $fixed)))
}

$lf = Join-Path $repo 'LF file.txt'
$crlf = Join-Path $repo 'CRLF file.txt'
$deleted = Join-Path $repo 'deleted.txt'
$newFile = Join-Path $repo 'added file.txt'
[IO.File]::WriteAllText($lf, "Line one`nLine two`n", $utf8)
[IO.File]::WriteAllText($crlf, "First`r`nSecond`r`n", $bomUtf8)
[IO.File]::WriteAllText($deleted, "Delete me`n", $utf8)
[void](Git @('init','--quiet'))
[void](Git @('config','user.name','Workbench Fixture'))
[void](Git @('config','user.email','fixture@example.invalid'))
[void](Git @('config','core.autocrlf','false'))
[void](Git @('add','--','.'))
[void](Git @('commit','--quiet','-m','Fixture baseline'))
[IO.File]::Delete($deleted)
[IO.File]::WriteAllText($newFile, "New project file`n", $utf8)
$excluded = Join-Path $repo 'node_modules'
[void][IO.Directory]::CreateDirectory($excluded)
[IO.File]::WriteAllText((Join-Path $excluded 'ignored.txt'), 'workbench-needle', $utf8)
[IO.File]::WriteAllText((Join-Path $repo 'large.txt'), 'workbench-needle' + ('x' * 2000000), $utf8)

$store = Type-Of 'Store'
$store.GetField('DirOverride', $flags).SetValue($null, $data)
[void](Call 'Store' 'Load')
Assert ((Tool 'project_save' @{ name='Code workspace'; id='code'; folder=$repo; kind='code' }).ok) 'Could not save workspace fixture.'
Assert ((Tool 'project_save' @{ name='Plain workspace'; id='plain'; folder=$plain; kind='general' }).ok) 'Could not save non-repository fixture.'
Assert ((Tool 'project_switch' @{ id='code' }).ok) 'Could not activate code workspace.'

$appType = Type-Of 'App'
$appField = $appType.GetField('I', $flags)
$app = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($appType)
$form = [Activator]::CreateInstance((Type-Of 'MainForm'), $true)
try {
    $form.ShowInTaskbar = $false
    $form.StartPosition = 'Manual'
    $form.Location = [Drawing.Point]::new(-10000, -10000)
    $form.Size = [Drawing.Size]::new(1200, 780)
    $form.Show()
    $form.ShowPage('project')
    $appType.GetField('Sync', $instance).SetValue($app, $form)
    $appType.GetField('main', $instance).SetValue($app, $form)
    $appField.SetValue($null, $app)
    $opened = Tool 'workbench_open' @{ path=$lf; line=2 }
    Assert ($opened.ok -and $opened.path -eq $lf) "MCP workbench_open failed: $($opened.error)"
    $workbench = $form.ProjectWorkbench()
    $code = Editor $workbench
    Assert ($code.SelectionStart -eq $code.GetFirstCharIndexFromLine(1)) 'workbench_open did not jump to line 2.'
    $code.Text = "Line one`nworkbench-needle`n"
    $keys = [Windows.Forms.Keys]::Control -bor [Windows.Forms.Keys]::S
    Assert (Editor-Call $workbench 'ProcessCmdKey' @([Windows.Forms.Message]::new(), $keys)) 'Workbench did not handle Ctrl+S.'
    Pump-Until { -not $workbench.HasUnsaved } 'atomic LF save'
    Assert ([IO.File]::ReadAllText($lf) -ceq "Line one`nworkbench-needle`n") 'LF save changed the line endings.'
    Assert ([IO.File]::ReadAllBytes($lf)[0] -eq 76) 'LF save added an unexpected BOM.'

    [void](Editor-Call $workbench 'OpenAsync' @($crlf, 0))
    $code = Editor $workbench
    $code.Text = "First`nSecond changed`n"
    Assert (Editor-Call $workbench 'SaveActiveAsync') 'Could not save the CRLF file.'
    Assert ([IO.File]::ReadAllText($crlf) -ceq "First`r`nSecond changed`r`n") 'CRLF save changed the line endings.'
    $bytes = [IO.File]::ReadAllBytes($crlf)
    Assert ($bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) 'CRLF save dropped the UTF-8 BOM.'
    $code.Text = "Keep this unsaved edit`n"
    $lock = [IO.File]::Open($crlf, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        Assert (-not (Editor-Call $workbench 'SaveActiveAsync')) 'Replacing a locked file should fail.'
        Assert ($workbench.HasUnsaved -and $code.Text.Contains('Keep this unsaved edit')) 'The failed save lost the editor text or dirty flag.'
        Assert ([IO.File]::ReadAllText($crlf) -ceq "First`r`nSecond changed`r`n") 'The failed save changed the original file.'
        Assert (-not $workbench.CloseActive()) 'An unsaved editor tab closed.'
        Assert (-not $form.SwitchProject('plain')) 'A project switch discarded an unsaved editor tab.'
        Assert (-not $form.ConfirmDocumentClose()) 'App close did not veto for the unsaved editor tab.'
        Assert (-not $workbench.CanRevert($crlf)) 'The revert guard did not reject the dirty editor.'
    }
    finally { $lock.Dispose() }
    Assert (Editor-Call $workbench 'SaveActiveAsync') 'Retrying save after the lock was released failed.'
    Assert ($workbench.CloseActive()) 'A saved editor tab could not close.'

    $changes = Tool 'workbench_diff' @{ project_id='code' }
    Assert ($changes.ok -and $changes.diff.Git -and $changes.diff.Text.Contains('@@')) ('MCP workbench_diff did not return Git hunks. ' + $json.Serialize($changes))
    $status = @{}
    foreach ($change in $changes.diff.Files) { $status[[IO.Path]::GetFileName($change.Path)] = $change.Status }
    Assert ($status['LF file.txt'] -eq ' M' -and $status['deleted.txt'] -eq ' D' -and $status['added file.txt'] -eq '??') 'Git status missed modified, deleted or added files.'
    $newDiff = Tool 'workbench_diff' @{ project_id='code'; path=$newFile }
    Assert ($newDiff.diff.Text.Contains('+New project file')) 'The untracked file diff did not show its added line.'
    [void](Call 'GitDiff' 'Stage' @($repo, $lf))
    $staged = @(Git @('diff','--cached','--name-only'))
    Assert ($staged -contains 'LF file.txt') 'Stage file did not update the index.'
    $backup = Call 'GitDiff' 'Revert' @($repo, $crlf)
    Assert ((Test-Path -LiteralPath $backup) -and ([IO.Path]::GetDirectoryName($backup) -eq (Join-Path $data 'snapshots'))) 'Revert did not create a pre-revert backup.'
    Assert ([IO.File]::ReadAllText($backup) -ceq "Keep this unsaved edit`r`n") 'The revert backup did not preserve the exact outgoing text.'
    Assert ([IO.File]::ReadAllText($crlf) -ceq "First`r`nSecond`r`n") 'Revert did not restore the index contents.'
    [void](Call 'GitDiff' 'Commit' @($repo, 'Workbench quick commit'))
    Assert ((Git @('log','-1','--format=%s')) -eq 'Workbench quick commit') 'Quick commit did not create a commit.'

    $file = Join-Path $plain 'baseline.txt'
    [IO.File]::WriteAllText($file, "after`n", $utf8)
    [void](Call 'GitDiff' 'CaptureSnapshot' @($file, "before`n"))
    $fallback = Tool 'workbench_diff' @{ project_id='plain'; path=$file }
    Assert ($fallback.ok -and -not $fallback.diff.Git -and $fallback.diff.Text.Contains('-before') -and $fallback.diff.Text.Contains('+after')) 'Non-Git snapshot diff did not compare the two states.'

    $keys = [Windows.Forms.Keys]::Control -bor [Windows.Forms.Keys]::Shift -bor [Windows.Forms.Keys]::F
    Assert (Editor-Call $workbench 'ProcessCmdKey' @([Windows.Forms.Message]::new(), $keys)) 'Workbench did not handle Ctrl+Shift+F.'
    $wt = $workbench.GetType()
    $wt.GetField('query', $instance).GetValue($workbench).Text = 'workbench-needle'
    [void](Editor-Call $workbench 'SearchAsync')
    $hits = $wt.GetField('searchResults', $instance).GetValue($workbench)
    Pump-Until { $hits.Items.Count -gt 0 } 'project search results'
    Assert ($hits.Items.Count -eq 1 -and $hits.Items[0].Path -eq $lf -and $hits.Items[0].Line -eq 2) 'Project search included large or excluded files, or returned a wrong line.'
    $hits.SelectedIndex = 0
    [void](Editor-Call $workbench 'OpenHit')
    Assert ($workbench.ActiveFile -eq $lf) 'Clicking a search hit did not open the expected file.'
    Assert ((Editor $workbench).SelectionStart -eq (Editor $workbench).GetFirstCharIndexFromLine(1)) 'The selected search hit did not jump to line 2.'
    Assert ($form.SwitchProject('plain')) 'The project switch remained blocked after saving clean tabs.'
}
finally { $appField.SetValue($null, $null); $form.Dispose() }
Write-Host 'CODE WORKBENCH OK: LF, CRLF, BOM, locked save, dirty veto, Git status/diff/stage/revert/commit, search, snapshot fallback and MCP'
