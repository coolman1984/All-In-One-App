$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Web.Extensions
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
Add-Type -ReferencedAssemblies System.Core.dll -TypeDefinition @'
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
public static class ReshapeToolFixture
{
    public static Task<string> Run(MethodInfo method, string tool, Dictionary<string, object> args)
    {
        return Task.Run(() => (string)method.Invoke(null, new object[] { tool, args }));
    }
}
'@
$root = Split-Path -Parent $PSScriptRoot
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $root 'build-test\StickyNotesPro.test.exe'))
$flags = [Reflection.BindingFlags]'Static,Public,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$data = Join-Path ([IO.Path]::GetTempPath()) ('all-in-one-reshape-' + [Guid]::NewGuid().ToString('N'))
$folder = Join-Path $data 'project'
[void][IO.Directory]::CreateDirectory($folder)
$serializer = New-Object Web.Script.Serialization.JavaScriptSerializer

function Assert($condition, [string]$message) { if (-not $condition) { throw $message } }
function Type-Of([string]$name) { $assembly.GetType("StickyPro.$name", $true) }
function Await($task) {
    $timeout = [Diagnostics.Stopwatch]::StartNew()
    while (-not $task.IsCompleted) {
        if ($timeout.ElapsedMilliseconds -gt 20000) { throw 'Layout worker did not finish.' }
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 10
    }
    return ,$task.GetAwaiter().GetResult()
}
function Tool([string]$name, [hashtable]$values) {
    $method = (Type-Of 'ApiTools').GetMethod('Run', $flags)
    $argsMap = $serializer.DeserializeObject(($values | ConvertTo-Json -Depth 16 -Compress))
    $answer = Await ([ReshapeToolFixture]::Run($method, $name, $argsMap))
    [Windows.Forms.Application]::DoEvents()
    return ,$serializer.DeserializeObject($answer)
}
function Expect-Ok($reply, [string]$label) {
    Assert $reply.ok ($label + ': ' + $reply.error)
    return $reply.state
}
function State-Json($state) { $serializer.Serialize($state) }

$store = Type-Of 'Store'
$store.GetField('DirOverride', $flags).SetValue($null, $data)
[void]$store.GetMethod('Load', $flags).Invoke($null, $null)
$preferences = $store.GetField('Settings', $flags).GetValue($null)
$engine = Type-Of 'UiReshape'
[void](Await ($engine.GetMethod('LoadAsync', $flags).Invoke($null, $null)))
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
    $appType.GetField('Sync', $instance).SetValue($app, $form)
    $appType.GetField('main', $instance).SetValue($app, $form)
    $appField.SetValue($null, $app)
    Assert ((Tool 'project_save' @{id='fixture'; name='Reshape fixture'; folder=$folder}).ok) 'Could not save project.'
    Assert ((Tool 'project_switch' @{id='fixture'}).ok) 'Could not activate project.'
    $form.ShowPage('project')
    [Windows.Forms.Application]::DoEvents()

    $initial = Tool 'ui_reshape' @{action='list'}
    Assert ($initial.presets.Count -eq 4 -and -not $initial.can_undo) 'Expected four curated presets and an empty undo stack.'
    $states = New-Object 'System.Collections.Generic.List[string]'
    $states.Add((State-Json $initial.state))
    $layout = @{Id='release-view';Name='Release review';ProjectId='fixture';GridMode='2col';Slots=@(@{Kind='tasks'},@{Kind='notes'})}
    $one = Tool 'ui_reshape' @{action='set_layout';layout=$layout}
    $states.Add((State-Json (Expect-Ok $one 'Set layout')))
    $view = $form.GetType().GetField('projectPage', $instance).GetValue($form)
    $grid = $view.GetType().GetField('workspaceGrid', $instance).GetValue($view)
    Assert ($null -ne $grid -and $grid.ColumnCount -eq 2 -and $grid.Controls.Count -eq 2) 'Project grid did not show two live slots.'
    Assert ($form.PageContext().workspace_layout -eq 'release-view') 'Page context did not change with the layout.'

    $two = Tool 'ui_reshape' @{action='add_slot';slot=@{Kind='terminal';Weight=700}}
    $states.Add((State-Json (Expect-Ok $two 'Add slot')))
    Assert ($two.state.Layouts[0].Slots[2].Weight -eq 500) 'Slot weights were not clamped.'
    $three = Tool 'ui_reshape' @{action='set_theme';design='atelier';dark=$true;accent_hex='#4466AA'}
    $states.Add((State-Json (Expect-Ok $three 'Set theme')))
    Assert ($preferences.Design -eq 'atelier' -and $preferences.Dark -and $preferences.AccentColor -eq '#4466AA') 'The live appearance did not update.'

    $button = @{Id='read-workspace';Label='Read workspace';Kind='mcp';Target='workspace_mode';ArgsJson='{}'}
    $four = Tool 'ui_action_manage' @{action='add';definition=$button}
    $states.Add((State-Json (Expect-Ok $four 'Add action')))
    $bar = $view.GetType().GetField('actionsBar', $instance).GetValue($view)
    $undo = $view.GetType().GetField('undoLayout', $instance).GetValue($view)
    Assert ($bar.Controls[0].Text -eq 'Read workspace' -and $undo.Visible) 'The action or Undo layout control did not appear.'
    $ran = Tool 'ui_action_manage' @{action='run';id='read-workspace'}
    Assert ($ran.ok -and $ran.result.mode -eq $preferences.WorkspaceMode) 'The MCP custom action did not run.'

    $five = Tool 'ui_page_manage' @{action='create';definition=@{Slug='release-review';Title='Release review';Kind='layout';LayoutId='release-view';ProjectId='fixture'}}
    $states.Add((State-Json (Expect-Ok $five 'Create custom page')))
    Assert ($form.NavPages.Key -contains 'custom:release-review') 'The custom page did not appear in the live sidebar.'
    $form.ShowPage('custom:release-review')
    Assert ($form.Page -eq 'custom:release-review') 'The custom native page did not open.'

    $engine.GetField('loadedDir', $flags).SetValue($null, $null)
    [void](Await ($engine.GetMethod('LoadAsync', $flags).Invoke($null, $null)))
    Assert ((State-Json (Tool 'ui_reshape' @{action='list'}).state) -ceq $states[5]) 'Layout state did not reload exactly.'
    $directory = Join-Path $data 'layouts'
    $files = @('layouts.json','actions.json','pages.json','history.json') | ForEach-Object { Join-Path $directory $_ }
    foreach ($file in $files) { Assert (Test-Path -LiteralPath $file) "Missing layout store: $file" }

    for ($index=4; $index -ge 0; $index--) {
        $back = Tool 'ui_reshape' @{action='undo'}
        $state = Expect-Ok $back 'Undo'
        Assert ((State-Json $state) -ceq $states[$index]) "Undo did not exactly restore state $index."
    }
    Assert ($form.NavPages.Key -notcontains 'custom:release-review') 'Undo did not remove the custom page from the sidebar.'
    for ($index=1; $index -le 2; $index++) {
        $forward = Tool 'ui_reshape' @{action='redo'}
        $state = Expect-Ok $forward 'Redo'
        Assert ((State-Json $state) -ceq $states[$index]) "Redo did not exactly restore state $index."
    }

    $priorHashes = @($files | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash }) -join ','
    $invalid = @(
        (Tool 'ui_reshape' @{action='add_slot';slot=@{Kind='unknown'}}),
        (Tool 'ui_reshape' @{action='set_layout';layout=@{Id='zero';Name='Zero';Slots=@()}}),
        (Tool 'ui_page_manage' @{action='create';definition=@{Slug='../evil';Title='Bad';Kind='layout';LayoutId='release-view'}}),
        (Tool 'ui_reshape' @{action='set_theme';accent_hex='purple'})
    )
    Assert (@($invalid | Where-Object ok).Count -eq 0) 'An invalid reshape was accepted.'
    Assert ((@($files | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash }) -join ',') -ceq $priorHashes) 'Invalid payload changed layout files.'

    $layoutAction = @{Id='focus';Label='Focus';Kind='layout';Target='focus-2col';Scope='project:fixture'}
    Assert ((Tool 'ui_action_manage' @{action='add';definition=$layoutAction}).ok) 'Could not add the layout action.'
    Assert ((Tool 'ui_action_manage' @{action='run';id='focus'}).ok) 'Custom layout action failed.'
    Assert ($form.PageContext().workspace_layout -eq 'focus-2col') 'The layout action did not change the workspace.'

    for ($index=1; $index -le 21; $index++) {
        Assert ((Tool 'ui_reshape' @{action='set_theme';accent_hex=('#44{0:X2}AA' -f $index)}).ok) 'Could not fill the undo ring.'
    }
    $history = $serializer.DeserializeObject([IO.File]::ReadAllText((Join-Path $directory 'history.json')))
    Assert ($history.Undo.Count -eq 20 -and $history.Redo.Count -eq 0) 'The persistent undo ring did not enforce its 20-step limit.'
}
finally { $appField.SetValue($null, $null); $form.Dispose() }
Write-Host 'AGENT RESHAPE OK: live grid, custom page/action, exact reload and undo/redo, invalid payloads, 20-step ring'
