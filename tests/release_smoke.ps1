[CmdletBinding()]
param([Parameter(Mandatory)][string]$LauncherPath,[switch]$CheckTrackingChoice)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$ae = [Windows.Automation.AutomationElement]
$invoke = [Windows.Automation.InvokePattern]::Pattern
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('lumine-release-' + [guid]::NewGuid().ToString('N'))
$exe = Join-Path $scratch 'Lumine2Launcher.exe'
$data = Join-Path $scratch 'LumineData'
$config = Join-Path $data 'settings.json'
[void][IO.Directory]::CreateDirectory($scratch)
Copy-Item -LiteralPath $LauncherPath -Destination $exe
function Find-Control($Name) {
    $condition = New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$Name)
    $window.FindFirst('Descendants',$condition)
}
function Await-Control($Name) {
    $end = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $control = Find-Control $Name
        if ($control -and !$control.Current.IsOffscreen) { return $control }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $end)
    throw "Missing visible control $Name"
}
function Open-Page($Nav,$Expected) {
    (Await-Control $Nav).GetCurrentPattern($invoke).Invoke()
    [void](Await-Control $Expected)
}
function Open-Launcher {
    $script:app = Start-Process -FilePath $exe -PassThru -WindowStyle Normal
    $pidCondition = New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,$app.Id)
    $end = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $script:window = $ae::RootElement.FindFirst('Children',$pidCondition)
        if ($window) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $end)
    if (!$window) { throw 'No window appeared' }
    [void](Await-Control 'GoalInput')
}
function Close-Launcher {
    if ($app -and !$app.HasExited) {
        [void]$app.CloseMainWindow()
        if (!$app.WaitForExit(5000)) { $app.Kill(); throw 'Launcher did not close normally' }
    }
}
try {
    Open-Launcher
    Open-Page 'NavHistory' 'TraceList'
    Open-Page 'NavLibrary' 'RuntimePath'
    if ($CheckTrackingChoice) {
        (Await-Control 'Credits').GetCurrentPattern($invoke).Invoke()
        $creditsCondition = [Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,'CreditsWindow')
        $deadline = [DateTime]::UtcNow.AddSeconds(8)
        do {
            $credits = $window.FindFirst('Children',$creditsCondition)
            if (!$credits) { $credits = $ae::RootElement.FindFirst('Children',$creditsCondition) }
            if (!$credits) { Start-Sleep -Milliseconds 100 }
        } while (!$credits -and [DateTime]::UtcNow -lt $deadline)
        if (!$credits -or $credits.Current.ProcessId -ne $app.Id) { throw 'No visible credits window' }
        $credits.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        [void](Await-Control 'RuntimePath')
    }
    $vp = [Windows.Automation.ValuePattern]::Pattern
    (Await-Control 'RuntimePath').GetCurrentPattern($vp).SetValue((Join-Path $data 'engine'))
    (Await-Control 'ModelPath').GetCurrentPattern($vp).SetValue((Join-Path $data 'models'))
    (Await-Control 'RecheckMachine').GetCurrentPattern($invoke).Invoke()
    $details=(Await-Control 'MachineDetails').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $details.Expand()
    $until=[DateTime]::UtcNow.AddSeconds(10)
    do {
        $reading=Find-Control 'MachineReadings'
        $current=if($reading){$reading.Current.Name}else{''}
        if($current.Contains((Join-Path $data 'models')) -and $current.Contains((Join-Path $data 'engine'))) { break }
        Start-Sleep -Milliseconds 100
    } while([DateTime]::UtcNow -lt $until)
    if(!$current.Contains((Join-Path $data 'models')) -or !$current.Contains((Join-Path $data 'engine'))) { throw 'Preflight did not check both selected folders' }
    $details.Collapse()
    Open-Page 'NavConsole' 'GoalInput'
    (Await-Control 'LoadModel').GetCurrentPattern($invoke).Invoke()
    [void](Await-Control 'RuntimePath')
    if ($CheckTrackingChoice) {
        # Give the last foreground screen view its normal batch window before opting out.
        Open-Page 'NavSettings' 'UsageStatistics'
        if ((Await-Control 'AutoRecord').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off') { throw 'Automatic recording must default to off' }
        Start-Sleep -Milliseconds 700
        $toggle=(Await-Control 'UsageStatistics').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if ($toggle.Current.ToggleState -ne 'On') { throw 'Expected configured telemetry to be selectable' }
        $toggle.Toggle()
    }
    Close-Launcher
    $saved = Get-Content -Encoding UTF8 -Raw -LiteralPath $config | ConvertFrom-Json
    if ([IO.Path]::IsPathRooted($saved.runtime) -or [IO.Path]::IsPathRooted($saved.model)) { throw 'Portable paths were saved as absolute' }
    $saved.runtime = 'invalid|folder'
    [IO.File]::WriteAllText($config,($saved | ConvertTo-Json))
    Open-Launcher
    Open-Page 'NavLibrary' 'RuntimePath'
    $runtime=(Await-Control 'RuntimePath').GetCurrentPattern($vp).Current.Value
    if ($runtime.Contains('|')) { throw 'Malformed stored path was not recovered' }
    if ($CheckTrackingChoice) { Open-Page 'NavSettings' 'UsageStatistics' }
    if ($CheckTrackingChoice -and (Await-Control 'UsageStatistics').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off') {
        throw 'Tracking choice did not survive restart'
    }
    Close-Launcher
    'PASS fresh EXE, all pages, missing-model recovery, relative paths, damaged setting and normal exit'
} finally {
    Close-Launcher
    foreach ($file in @($config,$exe)) { if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) } }
    $logDir=Join-Path $data 'logs/launcher'
    if([IO.Directory]::Exists($logDir)){
        foreach($entry in [IO.Directory]::GetFiles($logDir,'*.jsonl')){[IO.File]::Delete($entry)}
        [IO.Directory]::Delete($logDir)
        [IO.Directory]::Delete((Join-Path $data 'logs'))
    }
    if ([IO.Directory]::Exists($data)) { [IO.Directory]::Delete($data) }
    [IO.Directory]::Delete($scratch)
}
