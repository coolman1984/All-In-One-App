param([ValidateSet('A')][string]$Part = 'A')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Web.Extensions
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
Add-Type -ReferencedAssemblies System.Windows.Forms.dll, System.Core.dll -TypeDefinition @'
using System;
using System.Threading;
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
