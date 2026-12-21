<#
.SYNOPSIS
    Gets the test projects (samples) in the version that samples.lock.json names.

.DESCRIPTION
    Downloads OpenPEData-samples-<version>.zip from the release v<version> of the repository named in
    samples.lock.json, checks its SHA-256 and unpacks it to samples/ in the repository root. Nothing is
    downloaded if samples/ already holds that version. The folder samples/local_gsd is kept.

    With -Local, samples/ becomes a link to a local working copy of the samples repository instead.

    Private repositories need the GitHub CLI (gh), signed in or with GH_TOKEN set.

.EXAMPLE
    pwsh eng/Get-Samples.ps1        (Windows PowerShell 5.1 works too)
.EXAMPLE
    pwsh eng/Get-Samples.ps1 -Local ../OpenPEData-samples
#>
[CmdletBinding()]
param(
    [string] $Local,
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$lock = Get-Content -LiteralPath (Join-Path $root 'samples.lock.json') -Raw | ConvertFrom-Json
$target = Join-Path $root 'samples'
$item = Get-Item -LiteralPath $target -Force -ErrorAction SilentlyContinue
$isLink = $null -ne $item -and $null -ne $item.LinkType

if ($Local) {
    $source = (Resolve-Path -LiteralPath $Local).Path
    if (-not (Test-Path -LiteralPath (Join-Path $source 'samples.json'))) { throw "Not a samples working copy: $source" }
    if ($isLink) { $item.Delete() }
    elseif ($item) { throw "samples/ exists and is not a link: move or delete it first (keep samples/local_gsd)" }
    if ([Environment]::OSVersion.Platform -eq 'Win32NT') { New-Item -ItemType Junction -Path $target -Target $source | Out-Null }
    else { New-Item -ItemType SymbolicLink -Path $target -Target $source | Out-Null }
    Write-Host "samples -> $source"
    return
}

if ($isLink -and -not $Force) {
    Write-Host "samples/ is a link to $($item.Target): left as it is (use -Force to download $($lock.version) instead)"
    return
}
if ($isLink) { $item.Delete() }

$stamp = Join-Path $target '.version'
$expected = "$($lock.version) $($lock.sha256)"
if (-not $Force -and (Test-Path -LiteralPath $stamp) -and (Get-Content -LiteralPath $stamp -Raw).Trim() -eq $expected) {
    Write-Host "samples $($lock.version) already present"
    return
}

$name = "OpenPEData-samples-$($lock.version).zip"
# next to samples/, so that the unpacked files are moved, not copied
$tmp = Join-Path $root '.samples-download'
Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $zip = Join-Path $tmp $name
    $url = "https://github.com/$($lock.repository)/releases/download/v$($lock.version)/$name"
    Write-Host "Downloading $name from $($lock.repository)"
    try {
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -Uri $url -OutFile $zip
    }
    catch {
        if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "Download failed ($url) and the GitHub CLI is not installed" }
        gh release download "v$($lock.version)" --repo $lock.repository --pattern $name --dir $tmp --clobber
        if ($LASTEXITCODE -ne 0) { throw "gh release download failed for $($lock.repository) v$($lock.version)" }
    }

    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $lock.sha256.ToLowerInvariant()) { throw "SHA-256 of $name is $hash, samples.lock.json expects $($lock.sha256)" }

    $unpacked = Join-Path $tmp 'samples'
    Expand-Archive -LiteralPath $zip -DestinationPath $unpacked

    if (Test-Path -LiteralPath $target) {
        Get-ChildItem -LiteralPath $target -Force | Where-Object Name -ne 'local_gsd' | Remove-Item -Recurse -Force
    }
    else {
        New-Item -ItemType Directory -Path $target | Out-Null
    }
    Get-ChildItem -LiteralPath $unpacked -Force | Move-Item -Destination $target
    [IO.File]::WriteAllText($stamp, $expected)
    Write-Host "samples $($lock.version) unpacked to $target"
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
