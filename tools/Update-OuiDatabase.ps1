<#
.SYNOPSIS
    Rebuilds the MAC manufacturer database that is embedded in NetScope.Core.
.DESCRIPTION
    Downloads the public IEEE MA-L, MA-M and MA-S registries and writes them as a gzipped
    "hex-prefix <tab> organisation" list. Rebuild the application afterwards.
.PARAMETER SourceFolder
    Use previously downloaded oui.csv, mam.csv and oui36.csv files instead of downloading.
#>
[CmdletBinding()]
param([string]$SourceFolder)

$ErrorActionPreference = 'Stop'
$output = Join-Path $PSScriptRoot '..\src\NetScope.Core\Data\oui.tsv.gz'

if (-not $SourceFolder) {
    $SourceFolder = Join-Path $env:TEMP 'netscope-oui'
    New-Item -ItemType Directory -Force $SourceFolder | Out-Null
    foreach ($path in 'oui/oui.csv', 'oui28/mam.csv', 'oui36/oui36.csv') {
        # IEEE rejects requests that do not look like they come from a browser.
        curl.exe -sSfL --compressed -A 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)' `
            -H 'Accept-Language: en-GB,en;q=0.9' -H 'Referer: https://standards.ieee.org/' `
            -o (Join-Path $SourceFolder (Split-Path $path -Leaf)) "https://standards-oui.ieee.org/$path"
        if ($LASTEXITCODE -ne 0) { throw "Download of $path failed." }
    }
}

$lines = foreach ($name in 'oui.csv', 'mam.csv', 'oui36.csv') {
    Import-Csv (Join-Path $SourceFolder $name) -Encoding UTF8 | ForEach-Object {
        "{0}`t{1}" -f $_.Assignment.ToUpperInvariant(), ($_.'Organization Name' -replace '\s+', ' ').Trim()
    }
}

$file = [System.IO.File]::Create([System.IO.Path]::GetFullPath($output))
$gzip = [System.IO.Compression.GZipStream]::new($file, [System.IO.Compression.CompressionLevel]::Optimal)
$writer = [System.IO.StreamWriter]::new($gzip, [System.Text.UTF8Encoding]::new($false))
try { $lines | Sort-Object -Unique | ForEach-Object { $writer.Write("$_`n") } }
finally { $writer.Dispose() }

Write-Host "Wrote $($lines.Count) assignments to $output"
