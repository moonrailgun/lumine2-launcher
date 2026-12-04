[CmdletBinding()]
param(
    [string]$Version='1.0.0',
    [string]$UpdateRepository='moonrailgun/lumine2-launcher'
)
$ErrorActionPreference='Stop'
$dist=Join-Path $PSScriptRoot 'dist'
[void][IO.Directory]::CreateDirectory($dist)
$directories=@('LumineData/logs/launcher','LumineData/logs/server','LumineData/logs/sessions','LumineData/models/Lumine2','LumineData/recordings')
$documents=@('README.md','README.zh-CN.md','docs/launcher.png','assets/credits.txt')
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$scratch=Join-Path ([IO.Path]::GetTempPath()) ('lumine-package-'+[guid]::NewGuid().ToString('N'))
$exe=Join-Path $scratch 'Lumine2Launcher.exe'
$zip=Join-Path $dist 'Lumine2Launcher-Windows-x64.zip'
$tmp=$zip+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
try{
    & (Join-Path $PSScriptRoot 'build.ps1') -Output $exe -Version $Version -UpdateRepository $UpdateRepository | Out-Null
    $archive=[IO.Compression.ZipFile]::Open($tmp,[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($dir in $directories){[void]$archive.CreateEntry("Lumine2Launcher/$dir/")}
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$exe,'Lumine2Launcher/Lumine2Launcher.exe')
        foreach($file in $documents){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $PSScriptRoot $file),"Lumine2Launcher/$file")
        }
    }finally{$archive.Dispose()}
    if([IO.File]::Exists($zip)){[IO.File]::Replace($tmp,$zip,[Management.Automation.Language.NullString]::Value)}else{[IO.File]::Move($tmp,$zip)}
}finally{
    [IO.File]::Delete($tmp)
    [IO.File]::Delete($exe)
    if([IO.Directory]::Exists($scratch)){[IO.Directory]::Delete($scratch)}
}
Get-Item -LiteralPath $zip
