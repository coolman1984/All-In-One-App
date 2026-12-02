$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Web.Extensions
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
$root = Split-Path -Parent $PSScriptRoot
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $root 'build-test\StickyNotesPro.test.exe'))
$flags = [Reflection.BindingFlags]'Public,NonPublic,Static'
$instance = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$fixture = Join-Path $root ('build-test\project-workspace-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
$json = New-Object Web.Script.Serialization.JavaScriptSerializer

function Assert($condition, [string]$message) { if (-not $condition) { throw $message } }
function Type-Of([string]$name) { $assembly.GetType("StickyPro.$name", $true) }
function Call([string]$type, [string]$method, [object[]]$argv = @()) {
    $target = (Type-Of $type).GetMethod($method, $flags)
    $fixed = New-Object object[] $argv.Length
    for ($i = 0; $i -lt $argv.Length; $i++) {
        if ($argv[$i] -is [Management.Automation.PSObject]) { $fixed[$i] = $argv[$i].PSObject.BaseObject }
        else { $fixed[$i] = $argv[$i] }
    }
    return ,$target.Invoke($null, $fixed)
}
function Tool([string]$name, [hashtable]$values = @{}) {
    $argsMap = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    foreach ($key in $values.Keys) { $argsMap.Add($key, $values[$key]) }
    return ,$json.DeserializeObject((Call 'ApiTools' 'Run' @($name, $argsMap)))
}
function New-Record([string]$type, [hashtable]$values) {
    $item = [Activator]::CreateInstance((Type-Of $type))
    foreach ($key in $values.Keys) { $item.$key = $values[$key] }
    return $item
}
function Await($pending) { return ,$pending.GetAwaiter().GetResult() }
function Expect-Ids($items, [string]$expected, [string]$label) {
    $actual = @($items | ForEach-Object { $_.Id } | Sort-Object) -join ','
    Assert ($actual -ceq $expected) "$label expected '$expected', got '$actual'"
}

$store = Type-Of 'Store'
$profiles = Type-Of 'ProjectStore'
$store.GetField('DirOverride', $flags).SetValue($null, $fixture)
[void](Call 'Store' 'Load')
$settings = $store.GetField('Settings', $flags).GetValue($null)
$paths = @{}
foreach ($id in 'code','factory','strategy','code-other','extra') {
    $paths[$id] = Join-Path $fixture $id
    [void][IO.Directory]::CreateDirectory($paths[$id])
    [IO.File]::WriteAllText((Join-Path $paths[$id] "$id.txt"), "$id fixture")
}
$pin = Join-Path $paths['code-other'] 'code-other.txt'
foreach ($id in 'code','factory','strategy') {
    $payload = @{ id=$id; name="$id workspace"; kind=$id; folder=$paths[$id]; tags=[string[]]@($id); last_chat_id="chat-$id"; last_workbench_file=(Join-Path $paths[$id] "$id.txt") }
    if ($id -eq 'code') { $payload.extra_folders = [string[]]@($paths['extra']); $payload.pinned_files = [string[]]@($pin); $payload.task_list = 'Code inbox' }
    $saved = Tool 'project_save' $payload
    Assert ($saved.ok -and $saved.project.Id -eq $id) "MCP project_save failed: $($saved.error)"
}
$list = Tool 'project_list'
Expect-Ids $list.projects 'code,factory,strategy' 'MCP project_list'
$profilePath = Join-Path $fixture 'projects\profiles.json'
Assert ((Test-Path -LiteralPath $profilePath) -and (Test-Path -LiteralPath "$profilePath.bak")) 'Project profiles or atomic backup missing.'
Assert (-not (Test-Path -LiteralPath "$profilePath.tmp")) 'Temporary profile file was left behind.'

$profiles.GetField('loaded', $flags).SetValue($null, $null)
[void](Await (Call 'ProjectStore' 'LoadAsync'))
$reloaded = Call 'ProjectStore' 'All'
Expect-Ids $reloaded 'code,factory,strategy' 'Reloaded profiles'
Assert (($reloaded | Where-Object Id -eq 'code').PinnedFiles[0] -eq $pin) 'Pinned file did not reload.'

$tasks = @(
    (New-Record 'TaskItem' @{ Id='explicit'; ProjectId='code'; Title='Write tests' }),
    (New-Record 'TaskItem' @{ Id='tag'; Title='Ship #code.' }),
    (New-Record 'TaskItem' @{ Id='list'; List='Code inbox' }),
    (New-Record 'TaskItem' @{ Id='factory-task'; Notes='Review #factory' }),
    (New-Record 'TaskItem' @{ Id='strategy-task'; ProjectId='strategy' }),
    (New-Record 'TaskItem' @{ Id='wrong-prefix'; Title='#code-other; no project' })
)
$notes = @(
    (New-Record 'Note' @{ Id='code-tag'; Tags='other; code' }),
    (New-Record 'Note' @{ Id='code-id'; ProjectId='code' }),
    (New-Record 'Note' @{ Id='factory-note'; Tags='factory' }),
    (New-Record 'Note' @{ Id='strategy-note'; ProjectId='strategy' }),
    (New-Record 'Note' @{ Id='unscoped'; Tags='code-other' })
)
$chats = @(
    (New-Record 'AgentChat' @{ Id='chat-code'; Folder=$paths['code']; Title='Code chat' }),
    (New-Record 'AgentChat' @{ Id='chat-extra'; Folder=(Join-Path $paths['extra'] 'sub'); Title='Extra chat' }),
    (New-Record 'AgentChat' @{ Id='chat-factory'; Folder=$paths['factory'] }),
    (New-Record 'AgentChat' @{ Id='chat-strategy'; Folder=$paths['strategy'] }),
    (New-Record 'AgentChat' @{ Id='assistant'; Folder=$paths['code']; Collection='Assistant' }),
    (New-Record 'AgentChat' @{ Id='sibling'; Folder=$paths['code-other'] })
)
foreach ($p in $reloaded) {
    $taskMatches = @($tasks | Where-Object { Call 'ProjectStore' 'IncludesTask' @($p, $_) })
    $noteMatches = @($notes | Where-Object { Call 'ProjectStore' 'IncludesNote' @($p, $_) })
    $chatMatches = @($chats | Where-Object { Call 'ProjectStore' 'IncludesChat' @($p, $_) })
    $filePaths = [string[]]@($paths.Keys | ForEach-Object { Join-Path $paths[$_] "$_.txt" })
    $fileMatches = Call 'ProjectPage' 'ScanFiles' @($p, $filePaths, [Func[bool]]{ $false })
    $actualFiles = @($fileMatches | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) } | Sort-Object) -join ','
    if ($p.Id -eq 'code') {
        Expect-Ids $taskMatches 'explicit,list,tag' 'Code task scope'
        Expect-Ids $noteMatches 'code-id,code-tag' 'Code note scope'
        Expect-Ids $chatMatches 'chat-code,chat-extra' 'Code chat scope'
        Assert ($actualFiles -eq 'code,code-other,extra') "Code file scope: $actualFiles"
    } else {
        Expect-Ids $taskMatches "$($p.Id)-task" "$($p.Id) task scope"
        Expect-Ids $noteMatches "$($p.Id)-note" "$($p.Id) note scope"
        Expect-Ids $chatMatches "chat-$($p.Id)" "$($p.Id) chat scope"
        Assert ($actualFiles -eq $p.Id) "File scope for $($p.Id): $actualFiles"
    }
}

$switched = Tool 'project_switch' @{id='code'}
Assert ($switched.ok -and $switched.project_id -eq 'code') 'MCP project_switch did not activate code.'
Assert ((Tool 'page_context').project_chat_id -eq 'chat-code') 'MCP page_context did not report the restored chat.'
$rejected = Tool 'project_save' @{id='code'; kind='unknown'}
Assert (-not $rejected.ok) 'Project save accepted an unknown kind.'
Assert (-not (Tool 'project_switch' @{id='absent'}).ok) 'Switch accepted an unknown project.'

$agentStore = Type-Of 'AgentStore'
$agentStore.GetField('Loaded', $flags).SetValue($null, $true)
$liveChats = $agentStore.GetField('Chats', $flags).GetValue($null)
foreach ($chat in $chats) { $liveChats.Add($chat) }
$form = [Activator]::CreateInstance((Type-Of 'MainForm'), $true)
try {
    $form.ShowInTaskbar = $false
    $form.StartPosition = 'Manual'
    $form.Location = [Drawing.Point]::new(-10000, -10000)
    $form.Size = [Drawing.Size]::new(1300, 800)
    $form.Show()
    $form.ShowPage('project')
    [Windows.Forms.Application]::DoEvents()
    $page = $form.GetType().GetField('projectPage', $instance).GetValue($form)
    $quickCommand = $page.GetType().GetField('command', $instance).GetValue($page)
    $quickCommand.Text = 'echo project draft'
    $times = @()
    for ($i = 0; $i -lt 10; $i++) {
        $id = @('factory','strategy','code')[$i % 3]
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $ok = $form.SwitchProject($id)
        $timer.Stop()
        Assert $ok "MainForm could not switch to $id."
        $times += $timer.Elapsed.TotalMilliseconds
        [Windows.Forms.Application]::DoEvents()
        $context = $form.PageContext()
        Assert ($context.project_id -eq $id -and $context.project_chat_id -eq "chat-$id") "Wrong project or chat after switching to $id."
        Assert ($context.project_workbench_file -eq (Join-Path $paths[$id] "$id.txt")) "LastWorkbenchFile lost after switching to $id."
        $pane = $page.GetType().GetField('chatPane', $instance).GetValue($page)
        Assert ($pane.Chat.Id -eq "chat-$id") "Live agent pane did not restore chat-$id."
        if ($id -eq 'code') { Assert ($quickCommand.Text -eq 'echo project draft') 'Terminal draft was lost switching projects.' }
    }
    $sorted = @($times | Sort-Object)
    $median = ($sorted[4] + $sorted[5]) / 2
    Assert ($median -lt 80) "Median project switch was ${median}ms."
    Write-Host ('Project switch median of 10: {0:N2} ms' -f $median)
}
finally { $form.Dispose() }

[void](Await ($profiles.GetField('tail', $flags).GetValue($null)))
[void](Call 'Store' 'SaveNow')
[void](Call 'Store' 'Load')
Assert ($store.GetField('Settings', $flags).GetValue($null).ActiveProjectId -eq 'factory') 'Active project was not persisted.'
$deadline = [datetime]::UtcNow.AddSeconds(5)
while ($profiles.GetProperty('PendingDrafts', $flags).GetValue($null) -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 50 }
Assert ((Call 'ProjectStore' 'Find' @('code')).LastTerminalCmd -eq 'echo project draft') 'Terminal draft did not persist.'

$repo = Join-Path $fixture 'discovered-repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo '.git'))
$store.GetField('Settings', $flags).GetValue($null).TermRecent.Add($repo)
[void](Call 'Projects' 'Invalidate')
[void](Await (Call 'ProjectStore' 'DiscoverAsync'))
$catalog = Call 'ProjectStore' 'All'
$virtual = $catalog | Where-Object Folder -eq $repo
Assert ($null -ne $virtual -and $virtual.Id -match '^proj-[a-f0-9]{8}$') 'Discovered project is missing its stable ID.'
Assert ((Tool 'project_switch' @{id=$virtual.Id}).ok) 'Could not select the discovered project.'
[void](Await ($profiles.GetField('tail', $flags).GetValue($null)))
Assert ([IO.File]::ReadAllText($profilePath).Contains($virtual.Id)) 'Opening a discovered project did not persist it.'
Write-Host 'PROJECT WORKSPACE OK'
