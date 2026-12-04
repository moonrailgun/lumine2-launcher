[CmdletBinding()]
param(
    [string]$Output = (Join-Path $PSScriptRoot 'dist/Lumine2Launcher.exe'),
    [switch]$TestHarness,
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version = '1.0.0',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$')][string]$UpdateRepository = 'moonrailgun/Lumine2Launcher',
    [string]$TianjiApplicationId = $env:LUMINE_TIANJI_APPLICATION_ID,
    [string]$TianjiUrl = $env:LUMINE_TIANJI_URL
)
$ErrorActionPreference = 'Stop'
if (!$TianjiApplicationId -and !$TianjiUrl -and !$PSBoundParameters.ContainsKey('TianjiApplicationId') -and !$PSBoundParameters.ContainsKey('TianjiUrl')) {
    $TianjiApplicationId = 'cmx6yd0y0i4uj12b9gyrf2a7t'
    $TianjiUrl = 'https://app.tianji.dev'
}
if (($Version.Split('.') | Where-Object { [long]$_ -gt 65534 }) -or ($Version -as [version]) -eq $null) { throw 'Invalid release version' }
if ([bool]$TianjiApplicationId -ne [bool]$TianjiUrl) { throw 'Provide both the Tianji application ID and server URL' }
if ($TianjiUrl) {
    [uri]$url=$TianjiUrl
    if (!$url.IsAbsoluteUri -or ($url.Scheme -ne 'https' -and !($url.IsLoopback -and $url.Scheme -eq 'http')) -or $url.UserInfo -or $url.Query -or $url.Fragment) { throw 'Invalid Tianji server URL' }
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$common = @('System','System.Core','System.Xaml','System.Web.Extensions','System.Windows.Forms','System.Drawing','System.Net.Http','System.IO.Compression')
$wpf = @('WindowsBase','PresentationCore','PresentationFramework')
$refs = @($common | ForEach-Object { '/reference:' + (Join-Path $framework ($_ + '.dll')) })
$refs += @($wpf | ForEach-Object { '/reference:' + (Join-Path $framework ('WPF/' + $_ + '.dll')) })
$resources = @('assets/Main.xaml','assets/lumine-cover.jpg','assets/lumine-brand.png','assets/model.json','assets/credits.txt','assets/Lumine-Apache-2.0.txt','assets/PresentMon-LICENSE.txt','assets/presentmon-2.3.1-x64.gz','assets/ScreenRecorderLib-LICENSE.txt','assets/screenrecorderlib-7.0.1-x64.gz','runtime/install.ps1','runtime/session.py') | ForEach-Object {
    '/resource:' + (Join-Path $PSScriptRoot $_) + ',' + [IO.Path]::GetFileName($_)
}
$files = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object { $_.FullName })
$Output = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Output) | Out-Null
$entry = @('/target:winexe','/main:Lumine.Program')
if ($TestHarness) {
    $files += Join-Path $PSScriptRoot 'tests/Checks.cs'
    $files += Join-Path $PSScriptRoot 'tests/ServicesChecks.cs'
    $entry = @('/target:exe','/main:Lumine.Checks')
}
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('lumine-build-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($scratch)
$versionSource=Join-Path $scratch 'Version.cs'
$releaseConfig=Join-Path $scratch 'services.json'
$recorderDll=Join-Path $scratch 'ScreenRecorderLib.dll'
try {
    $packed=[IO.File]::OpenRead((Join-Path $PSScriptRoot 'assets/screenrecorderlib-7.0.1-x64.gz'))
    try {
        $gz=[IO.Compression.GZipStream]::new($packed,[IO.Compression.CompressionMode]::Decompress)
        try { $dll=[IO.File]::Create($recorderDll);try {$gz.CopyTo($dll)} finally {$dll.Dispose()} } finally {$gz.Dispose()}
    } finally {$packed.Dispose()}
    if ((Get-FileHash -LiteralPath $recorderDll).Hash -ne 'D660E624125E065C652EF606D3AAE731A2AB4FF09EABAAD040BBEB629AB0DB58') {throw 'Recording library checksum mismatch'}
    $refs += '/reference:'+$recorderDll
    [IO.File]::WriteAllText($versionSource, ('using System.Reflection; [assembly: AssemblyVersion("{0}.0")] [assembly: AssemblyFileVersion("{0}.0")] [assembly: AssemblyInformationalVersion("{0}")]' -f $Version))
    $services=@{ repository=$UpdateRepository; applicationId=$TianjiApplicationId; serverUrl=$TianjiUrl }
    [IO.File]::WriteAllText($releaseConfig,($services | ConvertTo-Json -Compress))
    & $csc /nologo /utf8output /codepage:65001 /langversion:5 /optimize+ /platform:x64 @entry "/out:$Output" ("/win32icon:" + (Join-Path $PSScriptRoot 'assets/launcher.ico')) @refs @resources "/resource:$releaseConfig,services.json" @files $versionSource
    if ($LASTEXITCODE) { throw "C# build failed ($LASTEXITCODE)" }
} finally {
    [IO.File]::Delete($recorderDll)
    [IO.File]::Delete($versionSource)
    [IO.File]::Delete($releaseConfig)
    [IO.Directory]::Delete($scratch)
}
Get-Item -LiteralPath $Output | Select-Object FullName,Length

