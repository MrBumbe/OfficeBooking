<#
.SYNOPSIS
    Switches the temporary demo login (ADR-023, ADR-044) on or off on an installed OfficeBooking server.

.DESCRIPTION
    Writes <InstallRoot>\config\appsettings.DemoLogin.json (next to the server settings file, which the installer owns)
    with the same ACL as the settings file (administrators + SYSTEM full, app pool identity read) and recycles the
    app pool. -Disable writes "Enabled": false and drops the accounts - deleting the file has the same effect.
    When the demo tunnel's own site exists (DemoTunnel.ps1, ADR-069), its app pool gets read access too and is
    recycled as well - that is the pool that serves the demo login.

    The accounts file is a JSON array of entries from New-DemoLoginAccount.ps1 (Username, DisplayName, PasswordHash,
    Sid) - hashes only, never passwords.

    Windows PowerShell 5.1, run as administrator. ASCII only.

.EXAMPLE
    ./Set-DemoLogin.ps1 -AccountsFile C:\OfficeBookingStage\demo-accounts.json -ExpiresAt '2026-12-20T18:00:00Z' -Hosts '*.trycloudflare.com'

.EXAMPLE
    ./Set-DemoLogin.ps1 -Disable
#>
[CmdletBinding(DefaultParameterSetName = 'Enable')]
param(
    [string]$InstallRoot = 'C:\inetpub\OfficeBooking',
    [string]$AppPoolName = 'OfficeBooking',
    [string]$DemoAppPoolName = 'OfficeBooking-Demo',
    [Parameter(Mandatory, ParameterSetName = 'Enable')][string]$AccountsFile,
    [Parameter(Mandatory, ParameterSetName = 'Enable')][DateTimeOffset]$ExpiresAt,
    [Parameter(Mandatory, ParameterSetName = 'Enable')][string[]]$Hosts,
    [Parameter(ParameterSetName = 'Enable')][ValidateRange(1, 90)][int]$MaxDays = 45,
    [Parameter(Mandatory, ParameterSetName = 'Disable')][switch]$Disable
)

$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run as administrator.' }

$configDirectory = Join-Path $InstallRoot 'config'
if (-not (Test-Path (Join-Path $configDirectory 'appsettings.Server.json'))) { throw "No OfficeBooking installation found under $InstallRoot." }
$file = Join-Path $configDirectory 'appsettings.DemoLogin.json'

if ($Disable) {
    $section = [ordered]@{ 'Enabled' = $false }
}
else {
    $now = [DateTimeOffset]::UtcNow
    if ($ExpiresAt -le $now) { throw "ExpiresAt $ExpiresAt is in the past." }
    if ($ExpiresAt -gt $now.AddDays($MaxDays)) { throw "ExpiresAt is more than $MaxDays days ahead - the demo login is temporary." }

    # 5.1: ConvertFrom-Json emits a JSON array as ONE object - unroll it through the pipeline.
    $parsed = Get-Content -Raw $AccountsFile | ConvertFrom-Json
    $accounts = @($parsed | ForEach-Object { $_ })
    if ($accounts.Count -eq 0) { throw 'The accounts file has no accounts.' }
    foreach ($a in $accounts) {
        if ($a.PSObject.Properties.Name -contains 'Password') { throw "The accounts file contains a plain password (account $($a.Username)) - keep only the hash." }
        foreach ($field in 'Username', 'DisplayName', 'PasswordHash', 'Sid') {
            if (-not $a.$field) { throw "Account entry without $field." }
        }
    }

    $section = [ordered]@{
        'Enabled'   = $true
        'ExpiresAt' = $ExpiresAt.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
        'Hosts'     = @($Hosts)
        'Accounts'  = @($accounts | ForEach-Object { [ordered]@{ 'Username' = $_.Username; 'DisplayName' = $_.DisplayName; 'PasswordHash' = $_.PasswordHash; 'Sid' = $_.Sid } })
    }
}

$settings = [ordered]@{
    '_comment'  = 'Temporary demo login (ADR-044) - written by Set-DemoLogin.ps1. Delete this file or run Set-DemoLogin.ps1 -Disable to switch it off.'
    'DemoLogin' = $section
}
$json = ConvertTo-Json -InputObject $settings -Depth 10
[IO.File]::WriteAllText($file, $json, (New-Object Text.UTF8Encoding($false)))

$administrators = (New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([Security.Principal.NTAccount]).Value
$system = (New-Object Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([Security.Principal.NTAccount]).Value
$appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
$pools = @($AppPoolName)
$demoPool = @(& $appcmd list apppool /xml | Select-String -SimpleMatch "APPPOOL.NAME=`"$DemoAppPoolName`"")
if ($demoPool.Count -gt 0) { $pools += $DemoAppPoolName }
$readers = @($pools | ForEach-Object { "IIS AppPool\${_}:R" })
& icacls.exe $file /inheritance:r /grant:r "${administrators}:F" "${system}:F" @readers | Out-Null
if ($LASTEXITCODE -ne 0) { throw "icacls failed for $file" }

foreach ($pool in $pools) {
    & $appcmd recycle apppool "/apppool.name:$pool" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not recycle app pool $pool" }
}
$AppPoolName = $pools -join ' + '

if ($Disable) { Write-Host "Demo login DISABLED ($file). App pool $AppPoolName recycled." }
else { Write-Host "Demo login ENABLED until $($section.ExpiresAt) for host(s) $($Hosts -join ', ') with $($accounts.Count) account(s). App pool $AppPoolName recycled." }
