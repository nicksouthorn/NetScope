<#
.SYNOPSIS
    Tests NetScope and builds the portable program and the installer package.
.DESCRIPTION
    Produces, under dist\:
      portable\NetScope.exe          one self-contained file; runs without installation
      NetScope-Setup-<version>\      install package (Install.cmd) - and the same as a .zip
    Neither needs .NET on the target computer.
.PARAMETER SkipTests
    Do not run the unit tests first.
.PARAMETER Runtime
    win-x64 (default) or win-arm64.
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'

# Prefer a per-user SDK: the "dotnet" on PATH may be a runtime-only installation.
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

function Invoke-Dotnet {
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed." }
}

$project = Join-Path $PSScriptRoot 'src\NetScope\NetScope.csproj'
$dist = Join-Path $PSScriptRoot 'dist'
$version = ([xml](Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$suffix = if ($Runtime -eq 'win-x64') { '' } else { '-arm64' }
$portable = Join-Path $dist "portable$suffix"
$setup = Join-Path $dist "NetScope-Setup-$version$suffix"

if (-not $SkipTests) { Invoke-Dotnet test (Join-Path $PSScriptRoot 'tests\NetScope.Tests') --nologo }

foreach ($path in $portable, $setup, "$setup.zip") {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}

$common = @($project, '-c', 'Release', '-r', $Runtime, '--self-contained', 'true', '-p:DebugType=none', '--nologo')

Write-Host "`nBuilding the portable program..."
Invoke-Dotnet publish @common -o $portable -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true

# The installed copy is an ordinary folder build, which starts faster than the single file.
Write-Host "`nBuilding the installer package..."
Invoke-Dotnet publish @common -o (Join-Path $setup 'app')
foreach ($file in 'Install.cmd', 'Install.ps1', 'Uninstall.ps1') {
    Copy-Item (Join-Path $PSScriptRoot "installer\$file") $setup
}
Copy-Item (Join-Path $PSScriptRoot 'README.md') $setup
Compress-Archive -Path "$setup\*" -DestinationPath "$setup.zip"

Write-Host "`nPortable:  $portable\NetScope.exe"
Write-Host "Installer: $setup\Install.cmd"
Write-Host "Archive:   $setup.zip"
