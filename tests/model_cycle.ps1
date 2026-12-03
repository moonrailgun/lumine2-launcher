[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$LauncherPath,
    [Parameter(Mandatory)][string]$ClientPython,
    [Parameter(Mandatory)][string]$Frame,
    [string]$ArenaPython
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -AssemblyName System.Net.Http
$element = [System.Windows.Automation.AutomationElement]
$invoke = [System.Windows.Automation.InvokePattern]::Pattern
function Find-Control($Id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($element::AutomationIdProperty,$Id)
    $window.FindFirst('Descendants',$condition)
}
function Click-Control($Id) {
    $control = Find-Control $Id
    if (!$control -or !$control.Current.IsEnabled) { throw "Cannot invoke $Id" }
    $control.GetCurrentPattern($invoke).Invoke()
}
function Wait-Until([scriptblock]$Check,[int]$Seconds,[string]$Description) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        if (& $Check) { return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline -and !$app.HasExited)
    throw "Timed out waiting for $Description"
}
$env:FORCE_THINKING_STEPS = '1'
$app = Start-Process -FilePath (Resolve-Path $LauncherPath).Path -PassThru -WindowStyle Normal
$connection = $null
$arena = $null
$arenaEvents = Join-Path ([IO.Path]::GetTempPath()) ('lumine-arena-' + [guid]::NewGuid().ToString('N') + '.jsonl')
try {
    $condition = New-Object System.Windows.Automation.PropertyCondition($element::ProcessIdProperty,$app.Id)
    Wait-Until { $element::RootElement.FindFirst('Children',$condition) } 15 'main window'
    $window = $element::RootElement.FindFirst('Children',$condition)
    Wait-Until { Find-Control 'LoadModel' } 10 'model controls'
    if ($ArenaPython) {
        Click-Control 'NavLibrary'
        Click-Control 'DownloadModel'
        Wait-Until { (Find-Control 'DownloadStatus').Current.Name -match 'SHA-256' } 420 'verification of installed model weights'
        Click-Control 'NavConsole'
    }
    Click-Control 'LoadModel'
    Wait-Until { (Find-Control 'UnloadModel').Current.IsEnabled } 10 'initial engine startup'
    Click-Control 'UnloadModel'
    Wait-Until { (Find-Control 'LoadModel').Current.IsEnabled } 30 'cancelled load and child cleanup'
    Click-Control 'LoadModel'
    Wait-Until {
        $state=(Find-Control 'StatusText').Current.Name
        if ($state -match 'Error|Exception|已退出|超时') { throw $state }
        (Find-Control 'RunGame').Current.IsEnabled
    } 910 'real model readiness'
    Wait-Until { (Find-Control 'LiveMemory').Current.Name -match '可用显存.+GiB' } 10 'live GPU memory reading'
    Write-Output ('PASS live GPU memory: ' + (Find-Control 'LiveMemory').Current.Name)
    Click-Control 'NavHistory'
    $items = (Find-Control 'TraceList').FindAll('Children',[System.Windows.Automation.Condition]::TrueCondition)
    $line = $items | ForEach-Object { $_.Current.Name } | Where-Object { $_ -match '本机端口 (\d+)' } | Select-Object -First 1
    if ($line -notmatch '本机端口 (\d+)') { throw 'Could not find the engine port' }
    $portNumber = [int]$Matches[1]
    $address = "http://127.0.0.1:$portNumber/health"
    $handler = New-Object Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $connection = New-Object Net.Http.HttpClient($handler)
    $health = $connection.GetStringAsync($address).Result | ConvertFrom-Json
    if ($health.status -ne 'ok' -or !$health.reasoning) { throw 'Unexpected server capabilities' }
    $windowId = $window.Current.NativeWindowHandle
    # The upstream client writes ordinary progress to stderr. Windows
    # PowerShell 5 wraps it in ErrorRecord objects when output is redirected.
    $ErrorActionPreference = 'Continue'
    & $ClientPython -X utf8 (Join-Path $PSScriptRoot 'model_session.py') $portNumber $windowId $Frame 2>&1 | ForEach-Object { $_.ToString() }
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE) { throw 'GPU session test failed' }
    Click-Control 'NavConsole'
    if ($ArenaPython) {
        $arenaArgs = '-X utf8 "' + (Join-Path $PSScriptRoot 'arena.py') + '" --events "' + $arenaEvents + '"'
        $arena = Start-Process -FilePath $ArenaPython -ArgumentList $arenaArgs -WindowStyle Normal -PassThru
        Wait-Until { $arena.Refresh(); $arena.MainWindowTitle -eq ('Lumine Launcher QA Arena ' + $arena.Id) } 15 'private practice window'
        Click-Control 'RefreshWindows'
        $targetControl=Find-Control 'TargetWindow'
        $targetControl.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $practice = $targetControl.FindAll('Descendants',[Windows.Automation.Condition]::TrueCondition) |
            Where-Object { $_.Current.Name -like ("Lumine Launcher QA Arena " + $arena.Id + "  ·  *") } | Select-Object -First 1
        if (!$practice) { throw 'Practice window missing from the target list' }
        $practice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $targetControl.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        (Find-Control 'GoalInput').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('保持原地，观察练习窗口。')
        $previewControl=Find-Control 'PreviewFrame'
        $stopControl=Find-Control 'StopGame'
        Click-Control 'RunGame'
        Wait-Until { $previewControl.Current.IsEnabled } 45 'first real GPU reply to the captured practice window'
        $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState('Normal')
        Wait-Until { (Find-Control 'LiveLatency').Current.Name -match 'P95.+ms' } 8 'rolling latency in the console'
        $previewControl.GetCurrentPattern($invoke).Invoke()
        $viewCondition=[Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty,'PreviewWindow')
        Wait-Until {
            $script:frameView=$window.FindFirst('Children',$viewCondition)
            if (!$frameView) { $script:frameView=$element::RootElement.FindFirst('Children',$viewCondition) }
            $frameView -and $frameView.Current.ProcessId -eq $app.Id
        } 10 'captured frame preview window'
        $frameView.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        $stopControl.GetCurrentPattern($invoke).Invoke()
        Wait-Until { (Find-Control 'RunGame').Current.IsEnabled } 15 'session stop and input cleanup'
        'PASS full launcher start/stop, real practice HWND capture and real GPU reply'
    }
    Click-Control 'UnloadModel'
    Wait-Until { (Find-Control 'LoadModel').Current.IsEnabled } 25 'engine unload'
    $tcp = New-Object Net.Sockets.TcpClient
    try { $tcp.Connect('127.0.0.1',$portNumber) } catch [Net.Sockets.SocketException] { }
    if ($tcp.Connected) { throw 'Model listener is still open after unload' }
    $tcp.Close()
    'PASS cancelled startup, real GPU load, health, changed goal, model unload and closed port'
} finally {
    if ($arena) { if (!$arena.HasExited) { $arena.Kill() }; $arena.WaitForExit(); $arena.Dispose() }
    if ([IO.File]::Exists($arenaEvents)) { [IO.File]::Delete($arenaEvents) }
    if ($connection) { $connection.Dispose() }
    if (!$app.HasExited) { [void]$app.CloseMainWindow(); if (!$app.WaitForExit(7000)) { $app.Kill() } }
    $app.Dispose()
}
