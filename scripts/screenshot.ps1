<#
.SYNOPSIS
    Desktop (1440x900) + mobile (390x844) screenshots of app pages for visual review, plus a check for
    browser console errors and failed requests (see docs/TESTING.md).

.DESCRIPTION
    The app must already be running (dotnet run --project src/OfficeBooking.Web). Screenshots go to the
    git-ignored screenshots/ folder as <name>-desktop.png / <name>-mobile.png.
    Uses Playwright (playwright-core, pinned in scripts/screenshot/package.json) with the installed
    Microsoft Edge by default, so no browser download is needed. Exit code 1 on console errors.

.EXAMPLE
    ./scripts/screenshot.ps1
    ./scripts/screenshot.ps1 -Pages 'home=/','styleguide=/Dev/StyleGuide','notfound=/does-not-exist'
    ./scripts/screenshot.ps1 -BaseUrl https://localhost:7296 -Channel chrome -Headed
    ./scripts/screenshot.ps1 -Impersonate 'DOMAIN\test.globaladmin'   # act as a seeded user (Development only)
    ./scripts/screenshot.ps1 -BaseUrl https://officebooking.company.example -Credential (Get-Credential) `
        -HostMap 'officebooking.company.example=127.0.0.1:8443' -Prefix lab-user1 -Pages 'home=/'   # via SSH tunnel

.NOTES
    Without -Impersonate the browser signs in with your Windows account (Negotiate).
#>
[CmdletBinding()]
param(
    [string]   $BaseUrl = 'http://localhost:5094',
    [string[]] $Pages = @('home=/', 'mybookings=/MyBookings', 'occupancy=/Occupancy', 'styleguide=/Dev/StyleGuide',
                          'profile=/Profile', 'switchuser=/Dev/Impersonate',
                          'notfound=/does-not-exist', 'forbidden=/status/403', 'error=/Error'),
    [string]   $OutDir = (Join-Path $PSScriptRoot '..' 'screenshots'),
    [ValidateSet('msedge', 'chrome', 'chromium')]
    [string]   $Channel = 'msedge',
    [switch]   $Headed,
    [string]   $Impersonate,
    # Sign in with explicit Windows credentials (e.g. a lab AD test user); prompts for the password.
    [pscredential] $Credential,
    # 'host=ip:port' - resolve the base URL's host to another address (e.g. an SSH tunnel to a lab server).
    [string]   $HostMap,
    # File name prefix, e.g. 'lab-user1' -> lab-user1-home-desktop.png
    [string]   $Prefix
)

$ErrorActionPreference = 'Stop'
$toolDir = Join-Path $PSScriptRoot 'screenshot'

if (-not (Get-Command node -ErrorAction SilentlyContinue)) {
    throw 'Node.js is required (https://nodejs.org). Install it and re-run.'
}
if (-not (Test-Path (Join-Path $toolDir 'node_modules' 'playwright-core'))) {
    Write-Host 'Installing playwright-core (first run)...'
    Push-Location $toolDir
    try { npm ci --no-fund --no-audit | Out-Host } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
}

$nodeArgs = @((Join-Path $toolDir 'screenshot.mjs'), '--base-url', $BaseUrl, '--out', $OutDir,
              '--pages', ($Pages -join ','), '--channel', $Channel)
if ($Headed) { $nodeArgs += '--headed' }
if ($Impersonate) { $nodeArgs += @('--impersonate', $Impersonate) }
if ($HostMap) { $nodeArgs += @('--host-map', $HostMap) }
if ($Prefix) { $nodeArgs += @('--prefix', $Prefix) }
if ($Credential) {
    $nodeArgs += @('--username', $Credential.UserName)
    $env:OB_SCREENSHOT_PASSWORD = $Credential.GetNetworkCredential().Password
}

try { & node @nodeArgs }
finally { Remove-Item Env:\OB_SCREENSHOT_PASSWORD -ErrorAction SilentlyContinue }
exit $LASTEXITCODE
