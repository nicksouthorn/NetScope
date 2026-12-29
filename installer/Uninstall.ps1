<#
.SYNOPSIS
    Removes an installed copy of NetScope.
.DESCRIPTION
    Removes the files, shortcuts and registry entry that Install.ps1 created. Settings, notes and
    saved scans are kept unless -RemoveData is given (saved scans are always kept).
.PARAMETER RemoveData
    Also delete settings and host notes (%APPDATA%\NetScope).
#>
[CmdletBinding()]
param([switch]$RemoveData)

$ErrorActionPreference = 'Stop'
$installDir = $PSScriptRoot
$manifestPath = Join-Path $installDir 'install-manifest.json'
if (-not (Test-Path $manifestPath)) { throw "Run the copy of Uninstall.ps1 in the folder where NetScope is installed." }
$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json

$exe = Join-Path $installDir 'NetScope.exe'
if (Get-Process NetScope -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw 'NetScope is running. Close it and try again.'
}

if ($manifest.registryKey -like 'HKLM:*') {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        # Windows Settings starts this script unelevated, so ask for elevation.
        $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
        if ($RemoveData) { $arguments += ' -RemoveData' }
        Start-Process powershell.exe -ArgumentList $arguments -Verb RunAs
        return
    }
}

Set-Location $env:TEMP
foreach ($path in $manifest.shortcuts) { Remove-Item $path -Force -ErrorAction SilentlyContinue }
foreach ($file in $manifest.files) { Remove-Item (Join-Path $installDir $file) -Force -ErrorAction SilentlyContinue }
Remove-Item $manifestPath -Force

# Remove folders only if nothing else was put in them.
$folders = @(Get-ChildItem $installDir -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending) + (Get-Item $installDir)
foreach ($folder in $folders) {
    if (-not (Get-ChildItem $folder.FullName -Force | Select-Object -First 1)) { Remove-Item $folder.FullName -Force }
}

Remove-Item $manifest.registryKey -Recurse -Force -ErrorAction SilentlyContinue

if ($RemoveData) { Remove-Item (Join-Path $env:APPDATA 'NetScope') -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host 'NetScope has been removed.'
