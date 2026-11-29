<#
.SYNOPSIS
    Publishes a draft release, then puts its update feeds on the website, so
    copies of BenchBook are offered the update.

.DESCRIPTION
    The release workflow makes a draft release with the zips and the signed
    update feeds attached (CLAUDE.md, "Releasing"). This script:

    1. checks the draft has both feeds, for this version;
    2. publishes the draft;
    3. checks both zips download;
    4. copies the feeds into the website repository and pushes them;
    5. removes the feeds from the release, so its page lists only the
       downloads. The website's history keeps every feed.

    Copies are offered the update only after step 4. Needs gh, signed in, and
    git with permission to push to the website repository.

.EXAMPLE
    .\build\GoLive.ps1 -Version 1.4.0
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    # The website's repository; GitHub Pages serves its main branch.
    [string] $Site = "jvanlint/BenchBook-Site"
)

$ErrorActionPreference = "Stop"
$Version = $Version.TrimStart("v")
$tag = "v$Version"
$runtimes = @("x64", "arm64")
$feeds = $runtimes | ForEach-Object { "appcast-windows-$_.xml"; "appcast-windows-$_.xml.signature" }

$release = gh release view $tag --json isDraft,assets,url | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw "There's no release for $tag." }
$names = $release.assets | ForEach-Object { $_.name }
$missing = $feeds | Where-Object { $names -notcontains $_ }
if (-not $release.isDraft -and $missing.Count -eq $feeds.Count) {
    Write-Host "$tag is already live: it's published, and its feeds have moved to $Site."
    exit 0
}
if ($missing) { throw "The $tag release has no update feeds ($($missing -join ', ')). Was the BENCHBOOK_UPDATE_PRIVATE_KEY secret set when it was built?" }

$work = Join-Path ([IO.Path]::GetTempPath()) ("BenchBook Go Live " + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
try {
    $downloaded = Join-Path $work "feeds"
    gh release download $tag --dir $downloaded @($feeds | ForEach-Object { "--pattern"; $_ })
    if ($LASTEXITCODE -ne 0) { throw "The feeds couldn't be downloaded from the release." }
    foreach ($runtime in $runtimes) {
        $text = Get-Content (Join-Path $downloaded "appcast-windows-$runtime.xml") -Raw
        if ($text -notmatch "<sparkle:version>$([regex]::Escape($Version))</sparkle:version>") {
            throw "appcast-windows-$runtime.xml isn't for $Version."
        }
    }

    if ($release.isDraft) {
        Write-Host "Publishing $tag"
        gh release edit $tag --draft=false | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "The release couldn't be published." }
    }

    $repository = gh repo view --json nameWithOwner --jq .nameWithOwner
    foreach ($runtime in $runtimes) {
        $url = "https://github.com/$repository/releases/download/$tag/BenchBook-$Version-win-$runtime.zip"
        $response = Invoke-WebRequest -Uri $url -Method Head -UseBasicParsing
        if ($response.StatusCode -ne 200) { throw "$url doesn't download ($($response.StatusCode))." }
        Write-Host "Downloads: $url"
    }

    $checkout = Join-Path $work "site"
    gh repo clone $Site $checkout -- --depth 1
    if ($LASTEXITCODE -ne 0) { throw "The website repository couldn't be cloned." }
    Copy-Item (Join-Path $downloaded "*") $checkout
    # The feeds are signed byte for byte, so git mustn't change their line endings.
    git -C $checkout -c core.autocrlf=false -c core.safecrlf=false add -- $feeds
    foreach ($feed in $feeds) {
        $blob = git -C $checkout hash-object --no-filters -- $feed
        $index = git -C $checkout rev-parse ":$feed"
        if ($blob -ne $index) { throw "git would change $feed on the way to the website, so its signature wouldn't match." }
    }
    git -C $checkout diff --cached --quiet
    if ($LASTEXITCODE -eq 0) {
        Write-Host "The website already has these feeds."
    }
    else {
        git -C $checkout commit -m "BenchBook for Windows $Version" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "The feeds couldn't be committed." }
        git -C $checkout push
        if ($LASTEXITCODE -ne 0) { throw "The feeds couldn't be pushed to $Site." }
        Write-Host "The feeds are on $Site. Copies of BenchBook are offered $Version once GitHub Pages updates, usually within a few minutes."
    }

    # The website now has the same bytes, so the release doesn't need them.
    foreach ($feed in $feeds) {
        gh release delete-asset $tag $feed --yes | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning "$feed couldn't be removed from the $tag release. It's harmless; delete it on GitHub if you like." }
    }
    Write-Host "Removed the feeds from the $tag release."
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
