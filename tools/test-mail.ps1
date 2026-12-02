# Exercises the Mail page against an isolated, plaintext Knox-style export.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$root = Split-Path -Parent $PSScriptRoot
foreach ($name in 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $root "lib\webview2\$name"))
}
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $root 'build-test\StickyNotesPro.test.exe'))
$flags = [Reflection.BindingFlags]'Public,NonPublic,Static'
$instance = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$fixture = Join-Path $root ('build-test\mail-' + [Guid]::NewGuid().ToString('N'))
$data = Join-Path $fixture 'data'
$mailbox = Join-Path $fixture 'test_reader'
$inbox = Join-Path $mailbox 'AUTO_INBOX'
$sent = Join-Path $mailbox 'AUTO_OUTBOX'
$cache = Join-Path $data 'mail\index.tsv'
foreach ($directory in $inbox, $sent, (Split-Path -Parent $cache)) { [void][IO.Directory]::CreateDirectory($directory) }

function Assert($condition, [string]$message) { if (-not $condition) { throw $message } }
function Has-Header([string]$text) {
    try { return [IO.File]::ReadAllText($cache).Contains($text) }
    catch [IO.IOException] { return $false }
}
function Wait-For([scriptblock]$condition, [string]$message) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        [Windows.Forms.Application]::DoEvents()
        if (& $condition) { return }
        Start-Sleep -Milliseconds 15
    } while ($timer.ElapsedMilliseconds -lt 8000)
    throw $message
}
function New-Mail([string]$directory, [string]$name, [string]$subject, [datetime]$stamp) {
    $path = Join-Path $directory "$name.mysingle"
    [IO.File]::WriteAllText($path, "From: sender@example.test`r`nTo: reader@example.test`r`nSubject: $subject`r`nContent-Type: text/plain`r`n`r`nSynthetic mail body.")
    [IO.File]::SetLastWriteTimeUtc($path, $stamp)
    return (Get-Item -LiteralPath $path)
}

$stamp = [datetime]::UtcNow
foreach ($n in 1..150) { [void](New-Mail $inbox "inbox-$n" "Inbox fixture $n" $stamp.AddMinutes(-$n)) }
foreach ($n in 1..45) { [void](New-Mail $sent "sent-$n" "Sent fixture $n" $stamp.AddMinutes(-$n)) }
$cached = New-Mail $inbox 'legacy' 'Source subject' $stamp.AddDays(-7)
$large = New-Mail $inbox 'large' 'Selected large message' $stamp
$stream = [IO.File]::OpenWrite($large.FullName)
try { $stream.SetLength(2MB) } finally { $stream.Dispose() }
$row = @($cached.FullName, $cached.Length, $cached.LastWriteTimeUtc.Ticks, $cached.LastWriteTime.Ticks, 'Cache Sender', 'sender@example.test', 'reader@example.test', '', 'Legacy cached subject', 'r-') -join "`t"
[IO.File]::WriteAllText($cache, "malformed cache row`r`n$row`r`n")

$store = $assembly.GetType('StickyPro.Store')
$store.GetField('Dir', $flags).SetValue($null, $data)
$store.GetField('ImgDir', $flags).SetValue($null, $data)
$box = $assembly.GetType('StickyPro.MailBox')
$box.GetField('RootOverride', $flags).SetValue($null, $mailbox)
$all = $box.GetField('All', $flags)
$indexedCount = $box.GetProperty('IndexedCount', $flags)
$page = [Activator]::CreateInstance($assembly.GetType('StickyPro.MailPage'), $true)
try {
    $null = $page.Handle
    $page.Visible = $true
    Wait-For { $all.GetValue($null).Count -eq 197 -and $indexedCount.GetValue($null, $null) -gt 1 } 'Mail did not load the inbox and its initial headers.'
    $rows = $all.GetValue($null)
    $legacy = $rows | Where-Object Path -EQ $cached.FullName
    Assert ($legacy.Indexed -and $legacy.Subject -eq 'Legacy cached subject') 'The existing 10-column cache row was ignored.'
    $indexing = $box.GetProperty('Indexing', $flags)
    Wait-For { -not $indexing.GetValue($null, $null) -and (Has-Header 'Inbox fixture') -and $page.ShownCount -eq 152 } 'The initial batch did not finish and flush its headers.'
    $count = $indexedCount.GetValue($null, $null)
    $expected = 1 + $box.GetField('RecentBatch', $flags).GetRawConstantValue()
    Assert ($count -eq $expected) "The automatic pass indexed $count headers, expected $expected."
    Assert (-not ($rows | Where-Object { $_.Folder -eq 'sent' -and $_.Indexed })) 'Opening Inbox also indexed Sent.'
    Assert ($page.ShownCount -eq 152) 'The bounded pass hid older, unindexed messages.'
    $largeRow = $rows | Where-Object Path -EQ $large.FullName
    $skipped = $rows | Where-Object { [IO.Path]::GetFileName($_.Path) -eq 'inbox-140.mysingle' }
    Assert (-not $largeRow.Indexed) 'The automatic batch opened a large message.'

    $list = $page.GetType().GetField('list', $instance).GetValue($page)
    $view = $page.GetType().GetField('view', $instance).GetValue($page)
    [void]$list.SelectedIndices.Add($view.IndexOf($skipped))
    $list.SelectedIndices.Clear()
    [void]$list.SelectedIndices.Add($view.IndexOf($largeRow))
    Wait-For { $largeRow.Indexed } 'The latest selection did not open and index a large deferred message.'
    Assert (-not $skipped.Indexed) 'Rapid selection started an obsolete message read.'

    $more = $page.GetType().GetField('moreHeaders', $instance).GetValue($page)
    Wait-For { $more.Enabled } 'Load more headers stayed disabled after the initial batch.'
    $more.PerformClick()
    $expectedMore = $count + 1 + $box.GetField('MoreBatch', $flags).GetRawConstantValue()
    Wait-For { $indexedCount.GetValue($null, $null) -eq $expectedMore } 'Load more headers did not add one bounded batch.'
    Assert (-not ($rows | Where-Object { $_.Folder -eq 'sent' -and $_.Indexed })) 'Load more indexed mail outside the active folder.'

    [void]$page.GetType().GetMethod('Reload', $instance).Invoke($page, $null)
    Wait-For { -not [object]::ReferenceEquals($all.GetValue($null), $rows) } 'Mail refresh did not rescan the archive.'
    $after = $all.GetValue($null) | Where-Object Path -EQ $large.FullName
    Assert ($after.Indexed -and $after.Subject -eq 'Selected large message') 'Refresh discarded the previewed message header.'
    Write-Host "MAIL CHECKS PASSED: $count initial headers among 152 inbox messages, latest selection, load more, and cache reload."
} finally { $page.Dispose() }
