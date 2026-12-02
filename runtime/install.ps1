# Install the pinned Windows-native engine and client in one environment.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination, [Parameter(Mandatory)][string]$Storage)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
$rev = '422444ecce3da764849d7cf6c861535f0f7d9fc5'
$toolsDir = Join-Path $Storage 'tools'
New-Item -Force -ItemType Directory -Path $toolsDir | Out-Null
function Get-VerifiedArchive($Url, $Name, $Sha) {
    $file = Join-Path $toolsDir $Name
    if (!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $Sha) {
        $part = "$file.download"
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $part
        if ((Get-FileHash -LiteralPath $part).Hash -ne $Sha) { throw "SHA-256 verification failed for $Name" }
        Move-Item -LiteralPath $part -Destination $file -Force
    }
    return $file
}
$pendingSource = Join-Path $Destination '.lumine-bootstrap'
$resumeSource = (Test-Path -LiteralPath $pendingSource) -and ((Get-Content -Raw -LiteralPath $pendingSource) -eq $rev)
$hasSource = (Test-Path -LiteralPath (Join-Path $Destination 'server/install.ps1')) -and (Test-Path -LiteralPath (Join-Path $Destination 'client/pyproject.toml'))
if (!$hasSource -or $resumeSource) {
    if (!$resumeSource -and (Test-Path -LiteralPath $Destination) -and (Get-ChildItem -Force -LiteralPath $Destination | Select-Object -First 1)) {
        throw 'Selected runtime folder is not empty and does not contain the native engine. Choose an empty folder.'
    }
    Write-Output 'Downloading the Windows-native Lumine2 runtime'
    $zip = Get-VerifiedArchive "https://codeload.github.com/moonrailgun/Lumine2/zip/$rev" 'Lumine2-native.zip' '583912B535679AC5E8F3BD68BB6CDD0FB3A4CB1887B0E1C30CC3AF446F6B2EB9'
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    [IO.File]::WriteAllText($pendingSource,$rev)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $prefix = "Lumine2-$rev/"
    $root = [IO.Path]::GetFullPath($Destination).TrimEnd('\') + '\'
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($entry in $archive.Entries) {
            if (!$entry.FullName.StartsWith($prefix) -or !$entry.Name) { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $root $entry.FullName.Substring($prefix.Length)))
            if (!$target.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected archive path' }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target,$true)
        }
    } finally { $archive.Dispose() }
    Remove-Item -LiteralPath $pendingSource
}
$uv = Get-Command uv.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$uv) {
    Write-Output 'Preparing portable Python installer'
    $zip = Get-VerifiedArchive 'https://github.com/astral-sh/uv/releases/download/0.9.18/uv-x86_64-pc-windows-msvc.zip' 'uv-0.9.18.zip' '28cbe5d30907a774bfe27a517a39b494ec6f7d3816bda8bbf6f9645490449182'
    $uvDir = Join-Path $toolsDir 'uv-0.9.18'
    Expand-Archive -LiteralPath $zip -DestinationPath $uvDir -Force
    $exe = Get-ChildItem -LiteralPath $uvDir -Recurse -File -Filter uv.exe | Select-Object -First 1
    if (!$exe) { throw 'uv.exe was missing from its distribution' }
    $env:PATH = $exe.DirectoryName + ';' + $env:PATH
}
$env:UV_PYTHON_INSTALL_DIR = Join-Path $toolsDir 'python'
$env:UV_MANAGED_PYTHON = '1'
$env:UV_CACHE_DIR = Join-Path $Storage 'cache/uv'
$env:UV_LINK_MODE = 'hardlink'
Write-Output 'Installing CUDA inference dependencies'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Destination 'server/install.ps1')
if ($LASTEXITCODE) { throw "Native engine installer failed ($LASTEXITCODE)" }
Write-Output 'Installing Windows capture and input dependencies'
$python = Join-Path $Destination 'server/.venv-windows/Scripts/python.exe'
$client = Join-Path $Destination 'client'
& uv.exe pip install --python $python $client
if ($LASTEXITCODE) { throw "Windows client installer failed ($LASTEXITCODE)" }
& $python -X utf8 -c "from lumine2_client.model.action_protocol import parse_output; from windows_capture import WindowsCapture; import cv2, win32gui, gymnasium"
if ($LASTEXITCODE) { throw 'Windows capture and input imports failed' }
[IO.File]::WriteAllText((Join-Path $Destination 'server/.venv-windows/.lumine-client-ready'), '1')
$pythonHome = (& $python -X utf8 -c "import pathlib,sys; print(pathlib.Path(sys._base_executable).resolve().parent)").Trim()
$managedPrefix = [IO.Path]::GetFullPath((Join-Path $toolsDir 'python')) + [IO.Path]::DirectorySeparatorChar
if ($pythonHome.StartsWith($managedPrefix,[StringComparison]::OrdinalIgnoreCase)) {
    [IO.File]::WriteAllText((Join-Path $Destination '.lumine-managed-python'), (Split-Path -Leaf $pythonHome))
}
# Only the launcher's private uv cache is in scope. Keep installed hardlinks
# in place and avoid duplicating downloaded packages when copying the folder.
& uv.exe cache prune --ci
if ($LASTEXITCODE) { Write-Warning 'Runtime installed. Some installer cache files were retained.' }
Write-Output 'Runtime ready'
exit 0

