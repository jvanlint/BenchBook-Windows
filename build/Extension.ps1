<#
.SYNOPSIS
    Packages the Firefox extension in extension\ as an unsigned .xpi in artifacts\.

.DESCRIPTION
    Firefox only installs extensions Mozilla has signed. Upload the .xpi to
    addons.mozilla.org as an unlisted add-on, with your own developer account,
    and download the signed copy it gives back (CLAUDE.md, "Browser extension").
    The tests and the read-me aren't included. Raise the version in
    extension\manifest.json first: Mozilla takes each version once. Then put
    the signed copy in build\BenchBook-Firefox.xpi, which every release attaches.

.EXAMPLE
    .\build\Extension.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$root = Split-Path $PSScriptRoot -Parent
$source = Join-Path $root 'extension'
$version = (Get-Content (Join-Path $source 'manifest.json') -Raw | ConvertFrom-Json).version
$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force $artifacts | Out-Null
$xpi = Join-Path $artifacts "BenchBook-Firefox-$version.xpi"
if (Test-Path $xpi) { Remove-Item $xpi }

# Entries named with "/", as Firefox expects; Compress-Archive in Windows PowerShell uses "\".
$zip = [System.IO.Compression.ZipFile]::Open($xpi, 'Create')
try {
    Get-ChildItem $source -Recurse -File |
        Where-Object { $_.FullName.Substring($source.Length + 1) -notmatch '^(tests[\\/]|README\.md$)' } |
        ForEach-Object {
            $name = $_.FullName.Substring($source.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $name, 'Optimal') | Out-Null
        }
}
finally {
    $zip.Dispose()
}
Write-Host "Made $xpi"
