[CmdletBinding()]
param(
    [string]$Version='1.0.0',
    [string]$UpdateRepository='moonrailgun/lumine2-launcher'
)
$ErrorActionPreference='Stop'
$dist=Join-Path $PSScriptRoot 'dist'
$folder=Join-Path $dist 'Lumine2Launcher'
$exe=Join-Path $folder 'Lumine2Launcher.exe'
& (Join-Path $PSScriptRoot 'build.ps1') -Output $exe -Version $Version -UpdateRepository $UpdateRepository
$directories=@('LumineData/logs/launcher','LumineData/logs/server','LumineData/logs/sessions','LumineData/models/Lumine2','LumineData/recordings')
$documents=@('README.md','README.zh-CN.md','docs/launcher.png','assets/credits.txt')
foreach($dir in $directories){[void][IO.Directory]::CreateDirectory((Join-Path $folder $dir))}
foreach($file in $documents){
    $dest=Join-Path $folder $file
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dest))
    [IO.File]::Copy((Join-Path $PSScriptRoot $file),$dest,$true)
}
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$zip=Join-Path $dist 'Lumine2Launcher-Windows-x64.zip'
$tmp=$zip+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
try{
    $archive=[IO.Compression.ZipFile]::Open($tmp,[IO.Compression.ZipArchiveMode]::Create)
    try{
        # Only package shipping files, even if this portable folder was previously run.
        foreach($dir in $directories){[void]$archive.CreateEntry("Lumine2Launcher/$dir/")}
        foreach($file in @('Lumine2Launcher.exe')+$documents){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $folder $file),"Lumine2Launcher/$file")
        }
    }finally{$archive.Dispose()}
    if([IO.File]::Exists($zip)){[IO.File]::Replace($tmp,$zip,[Management.Automation.Language.NullString]::Value)}else{[IO.File]::Move($tmp,$zip)}
}finally{if([IO.File]::Exists($tmp)){[IO.File]::Delete($tmp)}}
Get-Item -LiteralPath $zip
