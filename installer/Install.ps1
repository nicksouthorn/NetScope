<#
.SYNOPSIS
    Installs or upgrades NetScope.
.DESCRIPTION
    Copies the application from the "app" folder next to this script, creates a Start menu shortcut
    and registers NetScope in "Installed apps" so that it can be removed from Windows Settings.
    The files written are recorded so that uninstalling removes only those.
.PARAMETER InstallDir
    Where to install. Default: %LOCALAPPDATA%\Programs\NetScope, or Program Files\NetScope with -AllUsers.
.PARAMETER AllUsers
    Install for everyone on this computer. Needs an elevated (administrator) prompt.
.PARAMETER DesktopShortcut
    Also create a desktop shortcut.
.EXAMPLE
    .\Install.ps1 -DesktopShortcut
#>
[CmdletBinding()]
param(
    [string]$InstallDir,
    [switch]$AllUsers,
    [switch]$DesktopShortcut
)

$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot 'app'
if (-not (Test-Path (Join-Path $source 'NetScope.exe'))) {
    throw "NetScope.exe was not found in '$source'. Run build.ps1 and install from the package it creates."
}

if ($AllUsers) {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Installing for all users needs an administrator prompt.'
    }
    if (-not $InstallDir) { $InstallDir = Join-Path $env:ProgramFiles 'NetScope' }
    $programs = [Environment]::GetFolderPath('CommonPrograms')
    $desktop = [Environment]::GetFolderPath('CommonDesktopDirectory')
    $hive = 'HKLM:'
}
else {
    if (-not $InstallDir) { $InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\NetScope' }
    $programs = [Environment]::GetFolderPath('Programs')
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    $hive = 'HKCU:'
}

$InstallDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallDir).TrimEnd('\')
$exe = Join-Path $InstallDir 'NetScope.exe'
$manifestPath = Join-Path $InstallDir 'install-manifest.json'
$key = "$hive\Software\Microsoft\Windows\CurrentVersion\Uninstall\NetScope"

# One installation per scope: a second folder would orphan the first.
$previous = (Get-ItemProperty $key -ErrorAction SilentlyContinue).InstallLocation
if ($previous -and $previous -ne $InstallDir -and (Test-Path (Join-Path $previous 'install-manifest.json'))) {
    throw "NetScope is already installed in '$previous'. Uninstall it first, or pass -InstallDir '$previous'."
}

if (Get-Process NetScope -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw 'NetScope is running. Close it and run the installer again.'
}

if (Test-Path $manifestPath) {
    # Upgrade: remove the old version's files so none are left behind.
    $old = Get-Content $manifestPath -Raw | ConvertFrom-Json
    foreach ($file in $old.files) { Remove-Item (Join-Path $InstallDir $file) -Force -ErrorAction SilentlyContinue }
}
elseif ((Test-Path $InstallDir) -and (Get-ChildItem $InstallDir -Force | Select-Object -First 1)) {
    throw "'$InstallDir' is not empty and does not contain NetScope. Choose another folder."
}

New-Item -ItemType Directory -Force $InstallDir | Out-Null
$root = (Get-Item $source).FullName
$files = @(Get-ChildItem $root -Recurse -File | ForEach-Object { $_.FullName.Substring($root.Length + 1) })
foreach ($file in $files) {
    $destination = Join-Path $InstallDir $file
    New-Item -ItemType Directory -Force (Split-Path $destination) | Out-Null
    Copy-Item (Join-Path $root $file) $destination -Force
}
Copy-Item (Join-Path $PSScriptRoot 'Uninstall.ps1') $InstallDir -Force
$files += 'Uninstall.ps1'

$shortcuts = @(Join-Path $programs 'NetScope.lnk')
if ($DesktopShortcut -or ($old -and ($old.shortcuts -contains (Join-Path $desktop 'NetScope.lnk')))) {
    $shortcuts += Join-Path $desktop 'NetScope.lnk'
}
$shell = New-Object -ComObject WScript.Shell
foreach ($path in $shortcuts) {
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $InstallDir
    $link.Description = 'Network and IP scanner'
    $link.Save()
}

@{ files = $files; shortcuts = $shortcuts; registryKey = $key } |
    ConvertTo-Json | Set-Content $manifestPath -Encoding UTF8

$version = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$'
$size = [int](((Get-ChildItem $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum) / 1KB)
New-Item $key -Force | Out-Null
$uninstall = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\Uninstall.ps1`""
$values = @{
    DisplayName = 'NetScope'; DisplayVersion = $version; Publisher = 'NetScope'; DisplayIcon = $exe
    InstallLocation = $InstallDir; UninstallString = $uninstall; QuietUninstallString = $uninstall
}
foreach ($name in $values.Keys) { New-ItemProperty $key -Name $name -Value $values[$name] -Force | Out-Null }
foreach ($name in 'NoModify', 'NoRepair') { New-ItemProperty $key -Name $name -Value 1 -PropertyType DWord -Force | Out-Null }
New-ItemProperty $key -Name EstimatedSize -Value $size -PropertyType DWord -Force | Out-Null

Write-Host "NetScope $version installed in $InstallDir"
