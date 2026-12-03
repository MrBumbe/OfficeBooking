<#
.SYNOPSIS
    Builds a deployment package for OfficeBooking (published app + EF migration bundle + install script).

.DESCRIPTION
    Output folder (default: artifacts/package, git-ignored):
        app/                       framework-dependent publish output (win-x64, Release)
        migrations/efbundle.exe    EF Core migration bundle (ADR-014) - run by Install-OfficeBooking.ps1
        Install-OfficeBooking.ps1  installer (run on the IIS server as administrator)
        Update-OfficeBooking.ps1   updater: release download, backup, install, rollback (ADR-064)
        Set-DemoLogin.ps1, DemoTunnel.ps1, New-DemoLoginAccount.ps1   temporary PoC demo login + tunnel (ADR-044)
        appsettings.Email.example.json   template for the report e-mail / SMTP settings (docs/DEPLOYMENT.md)
        New-OfficeBookingDatabase.sql    creates the database roles + database (run once by the DBA, docs/DEPLOYMENT.md)
        version.txt                version, git commit, build time (also in app\ so the server knows what is installed)
    and a zip of that folder next to it.

    Version: -Version, else the HEAD tag vX.Y.Z, else 0.0.0-dev. Release packages are built by
    .github/workflows/release.yml when a tag vX.Y.Z is pushed (ADR-064).

.EXAMPLE
    ./deploy/New-OfficeBookingPackage.ps1

.EXAMPLE
    ./deploy/New-OfficeBookingPackage.ps1 -Version 1.4.0
#>
[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\package'),
    [string] $Configuration = 'Release',
    [string] $Runtime = 'win-x64',
    # Semantic version without the leading 'v' (1.4.0, 1.5.0-rc.1).
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string] $Version
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$web = Join-Path $root 'src\OfficeBooking.Web'
$migrations = Join-Path $root 'src\OfficeBooking.Migrations.PostgreSql'

Push-Location $root
try {
    $commit = (git rev-parse --short HEAD).Trim()
    $dirty = if (git status --porcelain) { '-dirty' } else { '' }
    if (-not $Version) {
        $tag = git describe --tags --exact-match HEAD 2>$null
        $Version = if ($tag -match '^v(\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?)$') { $Matches[1] } else { '0.0.0-dev' }
    }
    # GitHub repository the updater fetches releases from (owner/name): the workflow's, else the origin remote's.
    $repository = $env:GITHUB_REPOSITORY
    if (-not $repository) {
        $origin = git remote get-url origin 2>$null
        if ($origin -match 'github\.com[:/]([^/]+/[^/]+?)(\.git)?$') { $repository = $Matches[1] }
    }
}
finally { Pop-Location }

if (Test-Path $OutputDirectory) { Remove-Item -Recurse -Force $OutputDirectory }
New-Item -ItemType Directory -Force (Join-Path $OutputDirectory 'migrations') | Out-Null
$OutputDirectory = (Resolve-Path $OutputDirectory).Path

Write-Host "Publishing web app $Version (profile IIS, $Configuration, $Runtime)..."
# Properties/PublishProfiles/IIS.pubxml: framework-dependent, in-process hosting; -o overrides its PublishDir.
# Version -> assembly informational version (shown by the app later, T35e).
dotnet publish $web -p:PublishProfile=IIS -c $Configuration -r $Runtime --self-contained false -o (Join-Path $OutputDirectory 'app') --nologo `
    "-p:Version=$Version" "-p:SourceRevisionId=$commit$dirty"
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Write-Host 'Building migration bundle...'
Push-Location $root
# Building the bundle creates the app's host (to find the DbContext), which requires a connection string - none
# exists on a build machine (CI). Placeholder only: nothing connects; the installer passes the real one at run time.
$savedConnection = $env:ConnectionStrings__OfficeBooking
$savedSystemLogs = $env:SystemLogs__Enabled
try {
    $env:ConnectionStrings__OfficeBooking = 'Host=localhost;Database=officebooking_design_time'
    $env:SystemLogs__Enabled = 'false'
    dotnet tool restore | Out-Null
    dotnet ef migrations bundle -p $migrations -s $web --configuration $Configuration -r $Runtime `
        -o (Join-Path $OutputDirectory 'migrations\efbundle.exe') --force --no-color
    if ($LASTEXITCODE -ne 0) { throw "dotnet ef migrations bundle failed ($LASTEXITCODE)" }
}
finally {
    $env:ConnectionStrings__OfficeBooking = $savedConnection
    $env:SystemLogs__Enabled = $savedSystemLogs
    Pop-Location
}

# Development-only files must not reach a server.
Remove-Item (Join-Path $OutputDirectory 'app\appsettings.Development.json') -ErrorAction SilentlyContinue

Copy-Item (Join-Path $PSScriptRoot 'Install-OfficeBooking.ps1') $OutputDirectory
foreach ($script in 'Update-OfficeBooking.ps1', 'Set-DemoLogin.ps1', 'DemoTunnel.ps1', 'New-DemoLoginAccount.ps1', 'appsettings.Email.example.json', 'New-OfficeBookingDatabase.sql') { Copy-Item (Join-Path $PSScriptRoot $script) $OutputDirectory }
# key=value lines, read by Update-OfficeBooking.ps1 (installed version = <InstallRoot>\app\version.txt).
$versionText = "version=$Version`ncommit=$commit$dirty`nbuilt=$((Get-Date).ToUniversalTime().ToString('o'))`n"
if ($repository) { $versionText += "repository=$repository`n" }
foreach ($target in (Join-Path $OutputDirectory 'version.txt'), (Join-Path $OutputDirectory 'app\version.txt')) {
    [IO.File]::WriteAllText($target, $versionText, (New-Object Text.UTF8Encoding($false)))
}

$zip = "$OutputDirectory.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $OutputDirectory '*') -DestinationPath $zip
Write-Host "Package: $zip ($Version, $commit$dirty)"
