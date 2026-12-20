<#
.SYNOPSIS
    Packages the browser extension in extension\ for Firefox, Edge and Chrome, in artifacts\.

.DESCRIPTION
    Makes three things from the same code:

    BenchBook-Firefox-<version>.xpi
        Unsigned. Firefox only installs extensions Mozilla has signed. Upload
        it to addons.mozilla.org as an unlisted add-on, with your own developer
        account, and download the signed copy it gives back. Put that in
        build\BenchBook-Firefox.xpi, which every release attaches.

    BenchBook-Chromium-<version>.zip
        For the Edge Add-ons store and the Chrome Web Store: the same zip goes
        to both. Its background part is a service worker (extension\chromium\
        service-worker.js) and it has no Firefox settings.

    BenchBook-Chromium-test\
        The same, unpacked, with the public key in extension\chromium\
        test-key.txt, which gives it a fixed id that BenchBook allows. Load it
        in Edge or Chrome with developer mode on, before the stores have it.

    The tests, the read-me and extension\chromium\ itself aren't included.
    Raise the version in extension\manifest.json first: each store takes each
    version once. See CLAUDE.md, "Browser extension".

.EXAMPLE
    .\build\Extension.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$root = Split-Path $PSScriptRoot -Parent
$source = Join-Path $root 'extension'
$manifestText = Get-Content (Join-Path $source 'manifest.json') -Raw -Encoding UTF8
$version = ($manifestText | ConvertFrom-Json).version
$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force $artifacts | Out-Null

# Every file the extension needs, by its name in the package, with "/" as browsers expect.
$files = [ordered]@{}
Get-ChildItem $source -Recurse -File |
    Where-Object { $_.FullName.Substring($source.Length + 1) -notmatch '^(tests[\\/]|chromium[\\/]|README\.md$)' } |
    ForEach-Object { $files[$_.FullName.Substring($source.Length + 1).Replace('\', '/')] = $_.FullName }

function Write-Package([string]$path, [System.Collections.IDictionary]$entries, [string]$manifest) {
    if (Test-Path $path) { Remove-Item $path }
    # Compress-Archive in Windows PowerShell names entries with "\", which browsers refuse.
    $zip = [System.IO.Compression.ZipFile]::Open($path, 'Create')
    try {
        foreach ($name in $entries.Keys) {
            if ($name -eq 'manifest.json' -and $manifest) {
                $writer = New-Object System.IO.StreamWriter(($zip.CreateEntry($name, 'Optimal')).Open(), (New-Object System.Text.UTF8Encoding($false)))
                try { $writer.Write($manifest) } finally { $writer.Dispose() }
            }
            else {
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entries[$name], $name, 'Optimal') | Out-Null
            }
        }
    }
    finally {
        $zip.Dispose()
    }
}

# The manifest Edge and Chrome want, from Firefox's: optionally with the test key.
function Get-ChromiumManifest([string]$key) {
    $manifest = $manifestText | ConvertFrom-Json
    $manifest.PSObject.Properties.Remove('browser_specific_settings')
    $manifest.background = [pscustomobject]@{ service_worker = 'service-worker.js' }
    $manifest | Add-Member minimum_chrome_version '116'
    if ($key) { $manifest | Add-Member key $key }
    # Windows PowerShell writes <, > and ' as \u escapes; the browsers read either, but this is easier to check.
    ($manifest | ConvertTo-Json -Depth 10).Replace('\u003c', '<').Replace('\u003e', '>').Replace('\u0027', "'")
}

$xpi = Join-Path $artifacts "BenchBook-Firefox-$version.xpi"
Write-Package $xpi $files $null
Write-Host "Made $xpi"

$chromiumFiles = [ordered]@{}
foreach ($name in $files.Keys) { $chromiumFiles[$name] = $files[$name] }
$chromiumFiles['service-worker.js'] = Join-Path $source 'chromium\service-worker.js'

$store = Join-Path $artifacts "BenchBook-Chromium-$version.zip"
Write-Package $store $chromiumFiles (Get-ChromiumManifest $null)
Write-Host "Made $store"

$test = Join-Path $artifacts 'BenchBook-Chromium-test'
if (Test-Path $test) { Remove-Item $test -Recurse }
foreach ($name in $chromiumFiles.Keys) {
    $target = Join-Path $test $name
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item $chromiumFiles[$name] $target
}
$key = (Get-Content (Join-Path $source 'chromium\test-key.txt') -Raw).Trim()
[System.IO.File]::WriteAllText((Join-Path $test 'manifest.json'), (Get-ChromiumManifest $key), (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Made $test"
