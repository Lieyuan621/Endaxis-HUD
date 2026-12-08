[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z')]
    [string]$Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$packageVersion = $Version -replace '^v', ''
$packageName = "Endaxis-HUD-v$packageVersion-win-x64-portable"
$buildRoot = Join-Path $repositoryRoot 'artifacts/build'
$publishDirectory = Join-Path $buildRoot "portable/$packageName"
$releaseDirectory = Join-Path $repositoryRoot 'artifacts/releases'
$archivePath = Join-Path $releaseDirectory "$packageName.zip"
if (Test-Path -LiteralPath $archivePath) {
    throw "This release already exists: $archivePath"
}

dotnet test (Join-Path $repositoryRoot 'Endaxis-HUD.slnx') -c Release --artifacts-path $buildRoot
if ($LASTEXITCODE -ne 0) { throw 'HUD tests failed.' }

$desktopProject = Join-Path $repositoryRoot 'src/Endaxis.Hud.Desktop/Endaxis.Hud.Desktop.csproj'
dotnet publish $desktopProject -c Release -p:PublishProfile=WindowsPortable "-p:Version=$packageVersion" `
    --artifacts-path $buildRoot -o $publishDirectory
if ($LASTEXITCODE -ne 0) { throw 'HUD publish failed.' }

New-Item -ItemType Directory -Path $releaseDirectory -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$executable = Join-Path $publishDirectory 'Endaxis.Hud.Desktop.exe'
$temporaryPath = Join-Path $releaseDirectory "$packageName.$([Guid]::NewGuid().ToString('N')).tmp"
try {
    $zip = [System.IO.Compression.ZipFile]::Open($temporaryPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $executable, 'Endaxis-HUD.exe', [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }
    finally {
        $zip.Dispose()
    }
    [System.IO.File]::Move($temporaryPath, $archivePath)
}
finally {
    [System.IO.File]::Delete($temporaryPath)
}

Write-Output $archivePath
