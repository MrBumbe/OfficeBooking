<#
.SYNOPSIS
    Updates OfficeBooking on this IIS server from the repository's GitHub Releases (or a given package), with a
    database backup, health check and automatic rollback.

.DESCRIPTION
    Windows PowerShell 5.1, run as administrator (or as SYSTEM by a scheduled task). ADR-064, docs/DEPLOYMENT.md.

    Once (after Install-OfficeBooking.ps1):
        .\Update-OfficeBooking.ps1 -Configure
      Detects the installation (IIS site, host name, database from the server settings file, PostgreSQL client tools),
      asks for the migration (DDL) account's password once, tests it and stores it encrypted with DPAPI (machine scope).
      Everything lands in <InstallRoot>\updater, which only administrators and SYSTEM can read (not the app pool):
        updater.json              settings (no secrets)          migration.secret   DPAPI-encrypted password
        Update-OfficeBooking.ps1  this script (run it from here) state.json         result of the last run
        logs\  backups\  packages\
    Update (asks before it changes anything; -Yes does not ask):
        C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1
        1. Newest release (or -Version, or -PackagePath for a server without internet). Not newer -> nothing to do.
        2. Download, SHA256 check, unpack into updater\packages\<version>.
        3. Pre-flight: database reachable with the migration account, pg_dump new enough, disk space, schema owner.
        4. Stop the app pool, pg_dump backup (custom format), copy of the current app folder.
        5. The NEW package's Install-OfficeBooking.ps1 (files, migrations, start, health check).
        6. Failure -> restore the database (if the migration history changed; drop + recreate schema "public" and
           restore in one transaction) and the previous app folder, start, health check.
        7. Success -> this script is replaced by the package's copy; old packages/backups/logs are pruned.
      Every run writes a log (updater\logs) and Windows event log entries (Application, "OfficeBooking Updater").
    Status for the app (T35e): after every run and every configuration change the updater writes
        <InstallRoot>\config\update-status.json   installed version, policy, schedule, last result, newest release
      (no secrets; the app pool may read it, only administrators/SYSTEM write it). Global Admins see it on System settings.
    Automatic updates (scheduled task as SYSTEM that runs the updater with -Unattended once a day):
        .\Update-OfficeBooking.ps1 -RegisterSchedule [-At 03:00] [-AutomaticUpdates MinorAndPatch|PatchOnly|CheckOnly|Off]
        .\Update-OfficeBooking.ps1 -UnregisterSchedule
      -Unattended never asks and installs only what the policy allows: minor + patch releases (default), patch releases
      only, or nothing (CheckOnly = report only, Off = not even a check). A new MAJOR version, a pre-release, an
      installation of unknown version and a release whose update was rolled back are never installed unattended - an
      admin runs the updater by hand.
      The policy is the server's ceiling (T35f): a Global Admin can additionally PAUSE automatic installs on the app's
      System settings page (app_settings 'Updates:AutomaticInstalls', read with the migration account before an
      unattended install), but never allow more than the policy here.
    Status:
        .\Update-OfficeBooking.ps1 -Status

    Exit codes: 0 = updated / nothing to do / check done / not allowed unattended, 1 = failed (nothing changed or rolled back),
    2 = failed and the rollback failed too (manual action needed - see the log).

.EXAMPLE
    .\Update-OfficeBooking.ps1 -Configure
    First-time setup on the server (run from the unpacked installation package).

.EXAMPLE
    C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -CheckOnly
    Shows the installed and the newest version.

.EXAMPLE
    C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1
    Updates to the newest release after a confirmation.

.EXAMPLE
    C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -RegisterSchedule -At 03:30
    Installs minor and patch releases automatically every night at 03:30 (server time).

.EXAMPLE
    C:\inetpub\OfficeBooking\updater\Update-OfficeBooking.ps1 -PackagePath D:\OfficeBooking-1.4.0.zip
    Updates from a copied package (checked against OfficeBooking-1.4.0.zip.sha256 when that file lies next to it).
#>
[CmdletBinding(DefaultParameterSetName = 'Update')]
param(
    [Parameter(ParameterSetName = 'Configure', Mandatory)] [switch] $Configure,
    [Parameter(ParameterSetName = 'Status', Mandatory)] [switch] $Status,
    [Parameter(ParameterSetName = 'Schedule', Mandatory)] [switch] $RegisterSchedule,
    [Parameter(ParameterSetName = 'Unschedule', Mandatory)] [switch] $UnregisterSchedule,

    # Daily time (server time, HH:mm) of the scheduled run; default: kept from updater.json, else 03:00.
    [Parameter(ParameterSetName = 'Schedule')] [ValidatePattern('^([01]\d|2[0-3]):[0-5]\d$')] [string] $At,
    # What an unattended run may install (stored in updater.json); default MinorAndPatch.
    [Parameter(ParameterSetName = 'Schedule')] [Parameter(ParameterSetName = 'Configure')]
    [ValidateSet('MinorAndPatch', 'PatchOnly', 'CheckOnly', 'Off')] [string] $AutomaticUpdates,

    # -Configure: values not given are kept from updater.json or detected.
    [Parameter(ParameterSetName = 'Configure')] [string] $HostName,
    [Parameter(ParameterSetName = 'Configure')] [string] $SiteName,
    [Parameter(ParameterSetName = 'Configure')] [ValidateRange(1, 65535)] [int] $Port,
    [Parameter(ParameterSetName = 'Configure')] [string] $MigrationDatabaseUser,
    [Parameter(ParameterSetName = 'Configure')] [securestring] $MigrationDatabasePassword,
    [Parameter(ParameterSetName = 'Configure')] [string] $PgBinDirectory,
    [Parameter(ParameterSetName = 'Configure')] [string] $BackupDirectory,
    [Parameter(ParameterSetName = 'Configure')] [ValidateRange(1, 100)] [int] $BackupRetention,
    # owner/name on GitHub; default: the repository the installed package was built from (app\version.txt).
    [Parameter(ParameterSetName = 'Configure')] [ValidatePattern('^$|^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$')] [string] $Repository,
    # http://proxy.company.example:8080 ('' = none); uses the account's default credentials.
    [Parameter(ParameterSetName = 'Configure')] [AllowEmptyString()] [string] $Proxy,

    # Update
    [Parameter(ParameterSetName = 'Update')] [string] $PackagePath,
    [Parameter(ParameterSetName = 'Update')] [ValidatePattern('^v?\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')] [string] $Version,
    [Parameter(ParameterSetName = 'Update')] [switch] $CheckOnly,
    # Reinstall the installed version (never a downgrade - restore a backup instead).
    [Parameter(ParameterSetName = 'Update')] [switch] $Force,
    [Parameter(ParameterSetName = 'Update')] [switch] $Yes,
    # Scheduled task: never asks and applies the AutomaticUpdates policy (no major versions, no pre-releases).
    [Parameter(ParameterSetName = 'Update')] [switch] $Unattended,

    # Default: the folder above this script when it runs from <InstallRoot>\updater, else C:\inetpub\<SiteName>.
    [string] $InstallRoot,

    # Tests only: define the functions and return (dot-source the script).
    [Parameter(ParameterSetName = 'Functions', Mandatory)] [switch] $LoadFunctionsOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is very slow with the progress bar in 5.1

$script:EventSource = 'OfficeBooking Updater'
$script:SecretEntropy = [Text.Encoding]::UTF8.GetBytes('OfficeBooking.Updater.MigrationPassword.v1')
$script:Administrators = '*S-1-5-32-544'
$script:SystemSid = '*S-1-5-18'
$script:VersionPattern = '^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$'
$script:TaskPath = '\OfficeBooking\'
$script:DefaultPolicy = 'MinorAndPatch'
$script:DefaultScheduleTime = '03:00'
$script:LatestRelease = $null   # newest GitHub release seen by this run (state.json, update-status.json)
# The Global Admin switch in app_settings (T35f) - same key and rule as AutomaticUpdateSetting in the app.
$script:AppSwitchKey = 'UPDATES:AUTOMATICINSTALLS'

# ================================================================================================================
# Pure helpers (unit-tested: deploy/tests/Update-OfficeBooking.Tests.ps1)
# ================================================================================================================

function ConvertTo-SemVer([string] $Text) {
    if ($Text -notmatch $script:VersionPattern) { return $null }
    $pre = if ($Matches[4]) { $Matches[4] } else { '' }
    $core = "$($Matches[1]).$($Matches[2]).$($Matches[3])"
    return [pscustomobject]@{
        Major = [int]$Matches[1]; Minor = [int]$Matches[2]; Patch = [int]$Matches[3]; Pre = $pre
        Text  = $(if ($pre) { "$core-$pre" } else { $core })
    }
}

# -1 / 0 / 1 like semver.org: numbers first, a pre-release is lower than its release, identifiers compared one by one.
function Compare-SemVer([string] $A, [string] $B) {
    $x = ConvertTo-SemVer $A; $y = ConvertTo-SemVer $B
    if (-not $x -or -not $y) { throw "Not a version: '$A' / '$B'." }
    foreach ($part in 'Major', 'Minor', 'Patch') {
        if ($x.$part -ne $y.$part) { return $(if ($x.$part -lt $y.$part) { -1 } else { 1 }) }
    }
    if ($x.Pre -eq $y.Pre) { return 0 }
    if (-not $x.Pre) { return 1 }
    if (-not $y.Pre) { return -1 }
    $xs = $x.Pre.Split('.'); $ys = $y.Pre.Split('.')
    for ($i = 0; $i -lt [Math]::Min($xs.Count, $ys.Count); $i++) {
        $xn = $xs[$i] -match '^\d+$'; $yn = $ys[$i] -match '^\d+$'
        if ($xn -and $yn) {
            if ([long]$xs[$i] -ne [long]$ys[$i]) { return $(if ([long]$xs[$i] -lt [long]$ys[$i]) { -1 } else { 1 }) }
        }
        elseif ($xn -ne $yn) { return $(if ($xn) { -1 } else { 1 }) }
        else {
            $c = [string]::CompareOrdinal($xs[$i], $ys[$i])
            if ($c -ne 0) { return $(if ($c -lt 0) { -1 } else { 1 }) }
        }
    }
    if ($xs.Count -eq $ys.Count) { return 0 }
    return $(if ($xs.Count -lt $ys.Count) { -1 } else { 1 })
}

# version.txt: key=value lines.
function ConvertFrom-KeyValueText([string] $Text) {
    $result = @{}
    foreach ($line in ($Text -split "`r?`n")) {
        if ($line -match '^\s*([A-Za-z0-9_.-]+)\s*=\s*(.*?)\s*$') { $result[$Matches[1].ToLowerInvariant()] = $Matches[2] }
    }
    return $result
}

# Npgsql connection string -> hashtable with lower-case keys without spaces (host, port, database, sslmode, ...).
function ConvertFrom-ConnectionString([string] $Value) {
    $result = @{}
    $pattern = "\s*(?<key>[^=;]+?)\s*=\s*(?:'(?<q>(?:[^']|'')*)'|""(?<d>(?:[^""]|"""")*)""|(?<v>[^;]*))\s*(?:;|$)"
    foreach ($m in [regex]::Matches($Value, $pattern)) {
        $key = ($m.Groups['key'].Value -replace '\s', '').ToLowerInvariant()
        $val = if ($m.Groups['q'].Success) { $m.Groups['q'].Value.Replace("''", "'") }
        elseif ($m.Groups['d'].Success) { $m.Groups['d'].Value.Replace('""', '"') }
        else { $m.Groups['v'].Value.Trim() }
        $result[$key] = $val
    }
    return $result
}

# Npgsql / installer name (Install-OfficeBooking.ps1 -DatabaseSslMode).
function ConvertTo-NpgsqlSslMode([string] $Mode) {
    switch (($Mode -replace '[-_\s]', '').ToLowerInvariant()) {
        'verifyfull' { return 'VerifyFull' }
        'verifyca' { return 'VerifyCA' }
        'require' { return 'Require' }
        'prefer' { return 'Prefer' }
        'allow' { return 'Allow' }
        'disable' { return 'Disable' }
        default { throw "Unknown SSL mode '$Mode'." }
    }
}

function ConvertTo-LibpqSslMode([string] $Mode) {
    switch (($Mode -replace '[-_\s]', '').ToLowerInvariant()) {
        'verifyfull' { return 'verify-full' }
        'verifyca' { return 'verify-ca' }
        'require' { return 'require' }
        'prefer' { return 'prefer' }
        'allow' { return 'allow' }
        'disable' { return 'disable' }
        default { throw "Unknown SSL mode '$Mode'." }
    }
}

# sha256sum format "<hash>  <name>" (also "<hash> *<name>" or a bare hash).
function Get-ExpectedSha256([string] $Text, [string] $FileName) {
    foreach ($line in ($Text -split "`r?`n")) {
        if ($line -match '^\s*([0-9a-fA-F]{64})(?:\s+\*?(.+?))?\s*$') {
            $name = $Matches[2]
            if (-not $name -or -not $FileName -or $name -eq $FileName) { return $Matches[1].ToLowerInvariant() }
        }
    }
    throw "No SHA256 for '$FileName' in the checksum file."
}

# GitHub release (REST API object) -> version + asset URLs.
function Get-ReleasePackageInfo($Release) {
    $ver = ConvertTo-SemVer ([string]$Release.tag_name)
    if (-not $ver) { throw "Release tag '$($Release.tag_name)' is not a version." }
    $zipName = "OfficeBooking-$($ver.Text).zip"
    $zip = @($Release.assets | Where-Object { $_.name -eq $zipName }) | Select-Object -First 1
    $sha = @($Release.assets | Where-Object { $_.name -eq "$zipName.sha256" }) | Select-Object -First 1
    if (-not $zip -or -not $sha) { throw "Release $($Release.tag_name) has no $zipName and $zipName.sha256." }
    return [pscustomobject]@{
        Version    = $ver.Text
        Tag        = [string]$Release.tag_name
        ZipName    = $zipName
        ZipUrl     = [string]$zip.browser_download_url
        ShaUrl     = [string]$sha.browser_download_url
        Page       = [string]$Release.html_url
        Prerelease = [bool]$Release.prerelease
    }
}

# Unattended run (scheduled task): may $Target be installed over $From? $Policy = MinorAndPatch | PatchOnly | CheckOnly | Off.
# $State = the previous state.json (blockedTarget/blockedResult remember a failed update). $AppAllows = the Global Admin
# switch in the app (T35f; $false = paused) - it can only stop an install the policy allows. Returns Install + Reason.
function Get-UnattendedDecision([string] $From, [string] $Target, [string] $Policy, $State, [bool] $AppAllows = $true) {
    $f = ConvertTo-SemVer $From; $t = ConvertTo-SemVer $Target
    if (-not $f -or -not $t) { throw "Not a version: '$From' / '$Target'." }
    $blockedTarget = $null; $blockedResult = $null
    if ($State) {
        if ($State.PSObject.Properties['blockedTarget']) { $blockedTarget = [string]$State.blockedTarget }
        if ($State.PSObject.Properties['blockedResult']) { $blockedResult = [string]$State.blockedResult }
    }
    $reason = $null
    if ($blockedResult -eq 'RollbackFailed') {
        $reason = "the update to $blockedTarget failed and so did its rollback - repair the installation and run the updater by hand"
    }
    elseif ($blockedTarget -and (ConvertTo-SemVer $blockedTarget) -and (Compare-SemVer $Target $blockedTarget) -le 0) {
        $reason = "the update to $blockedTarget failed and was rolled back - fix the cause and run the updater by hand, or wait for a newer release"
    }
    elseif ($t.Pre) { $reason = 'it is a pre-release' }
    elseif ($f.Major -eq 0 -and $f.Minor -eq 0 -and $f.Patch -eq 0) {
        $reason = 'the installed version is unknown (installed before versioned packages) - run the first update by hand'
    }
    elseif ($t.Major -ne $f.Major) { $reason = 'it is a new major version - read the release notes and run the updater by hand' }
    else {
        switch ($Policy) {
            'MinorAndPatch' { }
            'PatchOnly' { if ($t.Minor -ne $f.Minor) { $reason = 'it is a minor release and AutomaticUpdates is PatchOnly' } }
            'CheckOnly' { $reason = 'AutomaticUpdates is CheckOnly' }
            'Off' { $reason = 'AutomaticUpdates is Off' }
            default { throw "Unknown AutomaticUpdates policy '$Policy'." }
        }
        if (-not $reason -and -not $AppAllows) {
            $reason = 'automatic updates are paused by a Global Admin (System settings in the app) - allow them there or run the updater by hand'
        }
    }
    return [pscustomobject]@{ Install = (-not $reason); Reason = $reason }
}

# The Global Admin switch (T35f) from the query "<row count>|<value>": allowed when there is no row or the value is
# 'true' (any case); anything else pauses automatic installs (fail closed). Same rule as AutomaticUpdateSetting.Allows.
function Get-AppSwitchAllows([string] $QueryResult) {
    $count, $value = ([string]$QueryResult).Trim().Split('|', 2)
    if ($count -eq '0') { return $true }
    if ($count -ne '1' -or $null -eq $value) { return $false }
    return $value.Trim() -eq 'true'
}

# state.json content. A rolled-back (or failed rollback) update blocks unattended runs for that release
# (blockedTarget/blockedResult); the block is carried over by later runs and cleared by a successful update.
# $Latest = newest release seen on GitHub in this run (@{ Version; Url }) - else the previous one is carried over.
function New-StateRecord($Previous, [string] $Result, [string] $From, [string] $To, [string] $Message, [string] $LogFile, [datetime] $Time, $Latest) {
    $blockedTarget = $null; $blockedResult = $null
    if ($Previous -and $Previous.PSObject.Properties['blockedTarget']) {
        $blockedTarget = $Previous.blockedTarget; $blockedResult = $Previous.blockedResult
    }
    $latestVersion = Get-OptionalValue $Previous 'latestVersion'
    $latestUrl = Get-OptionalValue $Previous 'latestUrl'
    $latestCheckedAt = Get-OptionalValue $Previous 'latestCheckedAt'
    if ($Latest -and $Latest.Version) {
        $latestVersion = $Latest.Version; $latestUrl = $Latest.Url; $latestCheckedAt = $Time.ToUniversalTime().ToString('o')
    }
    if ($Result -eq 'Updated') { $blockedTarget = $null; $blockedResult = $null }
    elseif ($Result -eq 'RolledBack' -or $Result -eq 'RollbackFailed') { $blockedTarget = $To; $blockedResult = $Result }
    $state = [ordered]@{
        time = $Time.ToUniversalTime().ToString('o'); result = $Result; installedBefore = $From; target = $To
        message = $Message; log = $LogFile
    }
    if ($blockedTarget) { $state['blockedTarget'] = $blockedTarget; $state['blockedResult'] = $blockedResult }
    if ($latestVersion) { $state['latestVersion'] = $latestVersion; $state['latestUrl'] = $latestUrl; $state['latestCheckedAt'] = $latestCheckedAt }
    return $state
}

# A property of a state.json object / key of a config dictionary, or $null (Set-StrictMode safe).
function Get-OptionalValue($Object, [string] $Name) {
    if ($null -eq $Object) { return $null }
    if ($Object -is [Collections.IDictionary]) { if ($Object.Contains($Name)) { return $Object[$Name] }; return $null }
    if ($Object.PSObject.Properties[$Name]) { return $Object.$Name }
    return $null
}

# update-status.json for the app (T35e): what a Global Admin may see - no secrets, no database or backup settings.
# $State = state.json (or $null), $Config = updater.json (or $null = not configured), $TaskRegistered = scheduled task exists.
function New-StatusRecord($State, $Config, [string] $InstalledVersion, [bool] $TaskRegistered, [datetime] $Time) {
    $policy = Get-OptionalValue $Config 'AutomaticUpdates'
    if ($Config -and -not $policy) { $policy = $script:DefaultPolicy }
    $scheduleTime = $null
    if ($TaskRegistered) {
        $scheduleTime = Get-OptionalValue $Config 'ScheduleTime'
        if (-not $scheduleTime) { $scheduleTime = $script:DefaultScheduleTime }
    }
    $status = [ordered]@{
        schemaVersion = 1; written = $Time.ToUniversalTime().ToString('o'); installedVersion = $InstalledVersion
        automaticUpdates = $policy; scheduleTime = $scheduleTime; lastRun = $null; latestRelease = $null; blocked = $null
    }
    if ($State -and (Get-OptionalValue $State 'result')) {
        $status.lastRun = [ordered]@{
            time = Get-OptionalValue $State 'time'; result = $State.result; from = Get-OptionalValue $State 'installedBefore'
            target = Get-OptionalValue $State 'target'; message = Get-OptionalValue $State 'message'; log = Get-OptionalValue $State 'log'
        }
    }
    if (Get-OptionalValue $State 'latestVersion') {
        $status.latestRelease = [ordered]@{ version = $State.latestVersion; checkedAt = Get-OptionalValue $State 'latestCheckedAt'; url = Get-OptionalValue $State 'latestUrl' }
    }
    if (Get-OptionalValue $State 'blockedTarget') {
        $status.blocked = [ordered]@{ target = $State.blockedTarget; result = Get-OptionalValue $State 'blockedResult' }
    }
    return $status
}

# Command line of the scheduled task (Windows PowerShell 5.1, runs the copy in <InstallRoot>\updater).
function Get-ScheduledTaskArguments([string] $ScriptPath, [string] $Root) {
    foreach ($value in $ScriptPath, $Root) { if ($value -match '"' -or $value.EndsWith('\')) { throw "Unsupported path for the scheduled task: $value" } }
    return "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""$ScriptPath"" -Unattended -InstallRoot ""$Root"""
}

# PEM bundle for libpq's sslrootcert (it does not read the Windows certificate store).
function ConvertTo-PemBundle([Security.Cryptography.X509Certificates.X509Certificate2[]] $Certificates) {
    $sb = New-Object Text.StringBuilder
    foreach ($cert in $Certificates) {
        $b64 = [Convert]::ToBase64String($cert.RawData)
        [void]$sb.Append("-----BEGIN CERTIFICATE-----`n")
        for ($i = 0; $i -lt $b64.Length; $i += 64) { [void]$sb.Append($b64.Substring($i, [Math]::Min(64, $b64.Length - $i))).Append("`n") }
        [void]$sb.Append("-----END CERTIFICATE-----`n")
    }
    return $sb.ToString()
}

function ConvertTo-PlainText([securestring] $Secure) {
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

function Protect-MachineSecret([securestring] $Secret) {
    Add-Type -AssemblyName System.Security
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-PlainText $Secret))
    try {
        $encrypted = [Security.Cryptography.ProtectedData]::Protect($bytes, $script:SecretEntropy, [Security.Cryptography.DataProtectionScope]::LocalMachine)
        return [Convert]::ToBase64String($encrypted)
    }
    finally { [Array]::Clear($bytes, 0, $bytes.Length) }
}

function Unprotect-MachineSecret([string] $Protected) {
    Add-Type -AssemblyName System.Security
    $bytes = [Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($Protected.Trim()), $script:SecretEntropy, [Security.Cryptography.DataProtectionScope]::LocalMachine)
    try {
        $secure = New-Object Security.SecureString
        foreach ($ch in [Text.Encoding]::UTF8.GetChars($bytes)) { $secure.AppendChar($ch) }
        $secure.MakeReadOnly()
        return $secure
    }
    finally { [Array]::Clear($bytes, 0, $bytes.Length) }
}

# ================================================================================================================
# Server helpers
# ================================================================================================================

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

function Assert-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this script as administrator.' }
}

function Write-UpdaterEvent([string] $EntryType, [int] $EventId, [string] $Message) {
    try {
        if (-not [Diagnostics.EventLog]::SourceExists($script:EventSource)) { New-EventLog -LogName Application -Source $script:EventSource }
        Write-EventLog -LogName Application -Source $script:EventSource -EntryType $EntryType -EventId $EventId -Message $Message
    }
    catch { Write-Warning "Could not write to the event log: $($_.Exception.Message)" }
}

function Invoke-Icacls([string] $Path, [string[]] $Arguments) {
    $output = & icacls.exe $Path @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "icacls $Path failed: $output" }
}

# Administrators + SYSTEM only (backups contain all data, the secret file the DDL password).
function New-PrivateDirectory([string] $Path) {
    New-Item -ItemType Directory -Force $Path | Out-Null
    Invoke-Icacls $Path @('/inheritance:r', '/grant:r', "$($script:Administrators):(OI)(CI)F", "$($script:SystemSid):(OI)(CI)F")
}

# Runs a native program; stderr does not abort (PostgreSQL tools write notices there). Returns the output lines.
function Invoke-Native([string] $FilePath, [string[]] $Arguments, [switch] $AllowFailure) {
    $ErrorActionPreference = 'Continue'
    $output = @(& $FilePath @Arguments 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    if ($code -ne 0 -and -not $AllowFailure) {
        throw "$([IO.Path]::GetFileName($FilePath)) failed ($code): $(($output | Select-Object -Last 15) -join ' | ')"
    }
    return $output
}

function Get-UpdaterPaths([string] $Root) {
    $dir = Join-Path $Root 'updater'
    return [pscustomobject]@{
        InstallRoot  = $Root
        App          = Join-Path $Root 'app'
        SettingsFile = Join-Path $Root 'config\appsettings.Server.json'
        StatusFile   = Join-Path $Root 'config\update-status.json'
        Updater      = $dir
        Config       = Join-Path $dir 'updater.json'
        Secret       = Join-Path $dir 'migration.secret'
        State        = Join-Path $dir 'state.json'
        Script       = Join-Path $dir 'Update-OfficeBooking.ps1'
        Logs         = Join-Path $dir 'logs'
        Packages     = Join-Path $dir 'packages'
        Downloads    = Join-Path $dir 'downloads'
        Snapshot     = Join-Path $dir 'previous-app'
        Lock         = Join-Path $dir 'update.lock'
        RootCerts    = Join-Path $dir 'trusted-roots.pem'
    }
}

function Resolve-InstallRoot {
    if ($InstallRoot) { return $InstallRoot.TrimEnd('\') }
    if ((Split-Path $PSScriptRoot -Leaf) -eq 'updater' -and (Test-Path (Join-Path $PSScriptRoot 'updater.json'))) {
        return Split-Path $PSScriptRoot -Parent
    }
    $name = if ($SiteName) { $SiteName } else { 'OfficeBooking' }
    return Join-Path $env:SystemDrive "inetpub\$name"
}

function Read-UpdaterConfig([string] $Path) {
    $config = [ordered]@{}
    if (Test-Path $Path) {
        foreach ($p in (Get-Content -Raw $Path | ConvertFrom-Json).PSObject.Properties) { $config[$p.Name] = $p.Value }
    }
    return $config
}

function Get-InstalledVersionInfo($Paths) {
    $file = Join-Path $Paths.App 'version.txt'
    $info = if (Test-Path $file) { ConvertFrom-KeyValueText (Get-Content -Raw $file) } else { @{} }
    # Installations from before versioned packages have no version line: older than every release.
    if (-not $info['version'] -or -not (ConvertTo-SemVer $info['version'])) { $info['version'] = '0.0.0' }
    return $info
}

function Invoke-GitHub($Config, [string] $Uri, [string] $OutFile) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $request = @{
        Uri = $Uri; UseBasicParsing = $true; TimeoutSec = 600
        Headers = @{ 'User-Agent' = 'OfficeBooking-Updater'; 'Accept' = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
    }
    if ($Config['Proxy']) { $request.Proxy = $Config['Proxy']; $request.ProxyUseDefaultCredentials = $true }
    if ($OutFile) {
        $request.Headers['Accept'] = 'application/octet-stream'
        Invoke-WebRequest @request -OutFile $OutFile | Out-Null
        return
    }
    return Invoke-RestMethod @request
}

function Get-Release($Config, [string] $Repo, [string] $WantedVersion) {
    $base = "https://api.github.com/repos/$Repo/releases"
    # "latest" = newest release that is neither a draft nor a pre-release.
    $uri = if ($WantedVersion) { "$base/tags/v$($WantedVersion.TrimStart('v'))" } else { "$base/latest" }
    try { $release = Invoke-GitHub $Config $uri }
    catch {
        $status = $null
        if ($_.Exception.PSObject.Properties['Response'] -and $_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        if ($status -eq 404) { throw "No $(if ($WantedVersion) { "release v$($WantedVersion.TrimStart('v'))" } else { 'release' }) found on github.com/$Repo." }
        throw "GitHub ($uri): $($_.Exception.Message)"
    }
    return Get-ReleasePackageInfo $release
}

# Unpacks a zip into packages\<name> and checks that it is an OfficeBooking package; returns the folder.
function Expand-Package([string] $Zip, $Paths, [string] $Name) {
    $target = Join-Path $Paths.Packages $Name
    if (Test-Path $target) { Remove-Item -Recurse -Force $target }
    New-Item -ItemType Directory -Force $target | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, $target)
    foreach ($required in 'Install-OfficeBooking.ps1', 'version.txt', 'app\OfficeBooking.Web.dll', 'migrations\efbundle.exe') {
        if (-not (Test-Path (Join-Path $target $required))) { throw "The package has no $required - not an OfficeBooking package?" }
    }
    return $target
}

function Get-PackageVersion([string] $Folder) {
    $info = ConvertFrom-KeyValueText (Get-Content -Raw (Join-Path $Folder 'version.txt'))
    $ver = ConvertTo-SemVer $info['version']
    if (-not $ver) { throw "The package has no valid version in version.txt (built before versioned packages?)." }
    return $ver.Text
}

function Get-DatabaseContext($Config, [securestring] $Password) {
    $bin = $Config['PgBinDirectory']
    foreach ($tool in 'pg_dump.exe', 'pg_restore.exe', 'psql.exe') {
        if (-not (Test-Path (Join-Path $bin $tool))) { throw "$tool not found in '$bin' (PostgreSQL client tools, -Configure -PgBinDirectory)." }
    }
    return [pscustomobject]@{
        Bin      = $bin
        Password = $Password
        Env      = [ordered]@{
            PGHOST = $Config['DatabaseHost']; PGPORT = [string]$Config['DatabasePort']; PGDATABASE = $Config['DatabaseName']
            PGUSER = $Config['MigrationDatabaseUser']; PGSSLMODE = (ConvertTo-LibpqSslMode $Config['DatabaseSslMode'])
            PGAPPNAME = 'OfficeBooking updater'; PGCONNECT_TIMEOUT = '15'; PGOPTIONS = '-c client_min_messages=warning'
        }
    }
}

# Runs a PostgreSQL tool with the migration account (password only in this process's environment while it runs).
function Invoke-Pg($Db, [string] $Tool, [string[]] $Arguments, $Paths, [switch] $AllowFailure) {
    $names = @($Db.Env.Keys) + 'PGPASSWORD', 'PGSSLROOTCERT'
    $saved = @{}
    foreach ($n in $names) { $saved[$n] = [Environment]::GetEnvironmentVariable($n, 'Process') }
    try {
        foreach ($n in $Db.Env.Keys) { [Environment]::SetEnvironmentVariable($n, $Db.Env[$n], 'Process') }
        [Environment]::SetEnvironmentVariable('PGPASSWORD', (ConvertTo-PlainText $Db.Password), 'Process')
        if ($Db.Env['PGSSLMODE'] -like 'verify-*') {
            # libpq needs the trusted CAs as a file: the machine's trusted roots + intermediates, refreshed every run.
            $certs = @(Get-ChildItem Cert:\LocalMachine\Root, Cert:\LocalMachine\CA)
            [IO.File]::WriteAllText($Paths.RootCerts, (ConvertTo-PemBundle $certs), (New-Object Text.UTF8Encoding($false)))
            [Environment]::SetEnvironmentVariable('PGSSLROOTCERT', $Paths.RootCerts, 'Process')
        }
        return Invoke-Native (Join-Path $Db.Bin $Tool) $Arguments -AllowFailure:$AllowFailure
    }
    finally {
        foreach ($n in $names) { [Environment]::SetEnvironmentVariable($n, $saved[$n], 'Process') }
    }
}

function Get-PgQueryValue($Db, [string] $Sql, $Paths) {
    return ((Invoke-Pg $Db 'psql.exe' @('-X', '-q', '-t', '-A', '-v', 'ON_ERROR_STOP=1', '-c', $Sql) $Paths) -join "`n").Trim()
}

function Get-MigrationHistory($Db, $Paths) {
    $exists = Get-PgQueryValue $Db "select to_regclass('public.__ef_migrations_history') is not null" $Paths
    if ($exists -ne 't') { return '' }
    return Get-PgQueryValue $Db 'select coalesce(string_agg(migration_id, '','' order by migration_id), '''') from __ef_migrations_history' $Paths
}

# The Global Admin switch in the app's database (T35f), read with the migration account. Throws when it cannot be read.
function Read-AppSwitch($Config, $Paths) {
    try {
        if (-not (Test-Path $Paths.Secret)) { throw 'no stored migration password - run -Configure' }
        $db = Get-DatabaseContext $Config (Unprotect-MachineSecret (Get-Content -Raw $Paths.Secret))
        $result = Get-PgQueryValue $db "select count(*) || '|' || coalesce(max(value), '') from app_settings where normalized_key = '$($script:AppSwitchKey)'" $Paths
    }
    catch { throw "Could not read the Global Admin switch for automatic updates from the database: $($_.Exception.Message.TrimEnd('.'))" }
    $allows = Get-AppSwitchAllows $result
    Write-Host "    Global Admin switch in the app: $(if ($allows) { 'automatic updates allowed' } else { 'PAUSED' })"
    return $allows
}

# Connection, server/tool versions, schema owner, free space. Throws with a clear message - before anything changes.
function Test-DatabasePreconditions($Db, $Config, $Paths) {
    $who = Get-PgQueryValue $Db "select current_user || '|' || current_setting('server_version_num') || '|' || pg_database_size(current_database()) || '|' || (select pg_get_userbyid(nspowner) from pg_namespace where nspname = 'public')" $Paths
    $user, $serverNum, $size, $schemaOwner = $who.Split('|')
    $serverMajor = [int]([int]$serverNum / 10000)
    $dumpVersion = (Invoke-Native (Join-Path $Db.Bin 'pg_dump.exe') @('--version')) -join ' '
    if ($dumpVersion -notmatch '(\d+)\.\d+') { throw "Unknown pg_dump version: $dumpVersion" }
    if ([int]$Matches[1] -lt $serverMajor) { throw "pg_dump $($Matches[1]) is older than the PostgreSQL server ($serverMajor) - install newer client tools." }
    if ($schemaOwner -ne $user) { throw "Schema public is owned by '$schemaOwner', not by the migration account '$user' - the updater could not restore a backup." }
    $backupDir = $Config['BackupDirectory']
    $drive = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot((Resolve-Path $backupDir).Path))
    if ($drive.AvailableFreeSpace -lt [long]$size + 1GB) {
        throw "Not enough free space on $($drive.Name) for the backup (database $([Math]::Round([long]$size / 1MB)) MB)."
    }
    Write-Host "    Database $($Config['DatabaseName']) on $($Config['DatabaseHost']) as $user, PostgreSQL $serverMajor, $([Math]::Round([long]$size / 1MB)) MB; $dumpVersion"
}

function New-DatabaseBackup($Db, $Config, $Paths, [string] $FromVersion) {
    $file = Join-Path $Config['BackupDirectory'] ("officebooking-{0}-{1}.dump" -f $FromVersion, (Get-Date).ToString('yyyyMMdd-HHmmss'))
    Invoke-Pg $Db 'pg_dump.exe' @('--format=custom', '--no-password', "--file=$file") $Paths | Out-Null
    # A readable table of contents = a usable dump.
    Invoke-Pg $Db 'pg_restore.exe' @('--list', $file) $Paths | Out-Null
    Write-Host "    $file ($([Math]::Round((Get-Item $file).Length / 1MB, 1)) MB)"
    $old = @(Get-ChildItem $Config['BackupDirectory'] -Filter 'officebooking-*.dump' | Sort-Object LastWriteTime -Descending | Select-Object -Skip ([int]$Config['BackupRetention']))
    foreach ($f in $old) { Remove-Item $f.FullName -Force; Write-Host "    removed old backup $($f.Name)" }
    return $file
}

# Restores a backup in ONE transaction: drop + recreate schema public (removes what new migrations added), then the
# dump's SQL (objects, data, privileges, default privileges, extension). Any error leaves the database unchanged.
function Restore-DatabaseBackup($Db, [string] $BackupFile, $Paths) {
    $work = Join-Path $Paths.Updater 'restore'
    if (Test-Path $work) { Remove-Item -Recurse -Force $work }
    New-Item -ItemType Directory $work | Out-Null
    try {
        $header = Join-Path $work 'reset-schema.sql'
        $body = Join-Path $work 'restore.sql'
        [IO.File]::WriteAllText($header, "SET lock_timeout = '60s';`nDROP SCHEMA public CASCADE;`nCREATE SCHEMA public;`nCOMMENT ON SCHEMA public IS 'standard public schema';`n", (New-Object Text.UTF8Encoding($false)))
        Invoke-Native (Join-Path $Db.Bin 'pg_restore.exe') @("--file=$body", $BackupFile) | Out-Null
        Invoke-Pg $Db 'psql.exe' @('-X', '-q', '--single-transaction', '-v', 'ON_ERROR_STOP=1', '-f', $header, '-f', $body) $Paths | Out-Null
    }
    finally { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
}

# Mirror a folder, copying every file even when size and time are equal (/IS /IT /IM). /IM is unknown to older robocopy
# versions (exit 16) - then without it.
function Copy-Mirror([string] $Source, [string] $Target, [string] $What) {
    & robocopy.exe $Source $Target /MIR /IS /IT /IM /NFL /NDL /NJH /NJS /NP /R:3 /W:2 | Out-Null
    if ($LASTEXITCODE -eq 16) { & robocopy.exe $Source $Target /MIR /IS /IT /NFL /NDL /NJH /NJS /NP /R:3 /W:2 | Out-Null }
    if ($LASTEXITCODE -ge 8) { throw "robocopy ($What) failed ($LASTEXITCODE)." }
}

# Worker process ids of an app pool (w3wp.exe -ap "<pool>"). Read fresh every time - the IIS: drive caches them.
function Get-PoolWorkerProcessId([string] $Name) {
    $pattern = '-ap "' + [regex]::Escape($Name) + '"'
    return @(Get-CimInstance Win32_Process -Filter "Name='w3wp.exe'" | Where-Object { $_.CommandLine -match $pattern } | ForEach-Object { [int]$_.ProcessId })
}

# Has the ASP.NET Core Module reported "Application 'MACHINE/WEBROOT/APPHOST/<SITE>' has shutdown." (event 1033) for
# the site's root app since $Since, at least $MinAgeSeconds ago? It writes that after the app's Main has returned.
function Test-AppShutdownReported([string] $SiteName, [datetime] $Since, [int] $MinAgeSeconds = 2) {
    $pattern = '/APPHOST/' + [regex]::Escape($SiteName) + "'"
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'IIS AspNetCore Module V2'; Id = 1033; StartTime = $Since } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -match $pattern -and ((Get-Date) - $_.TimeCreated).TotalSeconds -ge $MinAgeSeconds })
    return $events.Count -gt 0
}

# Stops the pool and waits until it is stopped. T35g: an idle keep-alive connection from any client (browser, tunnel,
# a health check of this process) keeps IIS from ending the worker process until the pool's shutdownTimeLimit
# (default 90 s), although the app itself has shut down within seconds. So once the module reports the app's shutdown,
# the lingering worker process is ended. Without that report the wait is shutdownTimeLimit + 30 s as before.
function Stop-AppPoolAndWait([string] $Name, [string] $SiteName) {
    if ((Get-WebAppPoolState -Name $Name).Value -eq 'Stopped') { return }
    $workers = @(Get-PoolWorkerProcessId $Name)
    $since = (Get-Date).AddSeconds(-1)
    # Read before stopping: the IIS: drive item of a stopping pool blocks until its worker process has exited (T35g).
    $limit = [int](Get-Item "IIS:\AppPools\$Name").processModel.shutdownTimeLimit.TotalSeconds
    Stop-WebAppPool -Name $Name
    $deadline = (Get-Date).AddSeconds([Math]::Max(60, $limit + 30))
    $ended = $false
    while ((Get-WebAppPoolState -Name $Name).Value -ne 'Stopped') {
        if ((Get-Date) -gt $deadline) { throw "App pool $Name did not stop." }
        if (-not $ended -and $SiteName -and $workers.Count -gt 0 -and (Test-AppShutdownReported $SiteName $since)) {
            $left = @($workers | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
            if ($left.Count -gt 0) {
                Write-Host "    the app has shut down; ending the lingering worker process $($left -join ', ') (idle client connections)"
                $left | ForEach-Object { Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }
            }
            $ended = $true
        }
        Start-Sleep -Milliseconds 500
    }
}

# Sites other than $SiteName on the same app folder - the demo tunnel's anonymous-only site (DemoTunnel.ps1, ADR-069).
# Their worker processes lock the app files and write to the database like the main pool's.
function Get-SiblingSite([string] $SiteName, [string] $AppDirectory) {
    $target = $AppDirectory.TrimEnd('\')
    return @(Get-Website | Where-Object { $_.Name -ne $SiteName -and [Environment]::ExpandEnvironmentVariables([string]$_.PhysicalPath).TrimEnd('\') -ieq $target })
}

# Main pool + sibling pools stopped together (the main pool first).
function Stop-AllAppPools($Config, [string] $AppDirectory) {
    Stop-AppPoolAndWait $Config['AppPoolName'] $Config['SiteName']
    foreach ($sibling in Get-SiblingSite $Config['SiteName'] $AppDirectory) {
        Write-Host "    also stopping app pool $($sibling.applicationPool) (site $($sibling.Name), same app folder)"
        Stop-AppPoolAndWait $sibling.applicationPool $sibling.Name
    }
}

# Main pool + the pools of sibling sites that are meant to run (site state Started).
function Start-AllAppPools($Config, [string] $AppDirectory) {
    if ((Get-WebAppPoolState -Name $Config['AppPoolName']).Value -ne 'Started') { Start-WebAppPool -Name $Config['AppPoolName'] }
    foreach ($sibling in Get-SiblingSite $Config['SiteName'] $AppDirectory) {
        if ((Get-WebsiteState -Name $sibling.Name).Value -eq 'Started' -and (Get-WebAppPoolState -Name $sibling.applicationPool).Value -ne 'Started') {
            Start-WebAppPool -Name $sibling.applicationPool
        }
    }
}

function Test-Health($Config) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $url = "https://$($Config['HostName']):$($Config['Port'])/health"
    for ($i = 0; $i -lt 10; $i++) {
        # -DisableKeepAlive: an open connection would delay the next pool stop (T35g).
        try { if ((Invoke-WebRequest -Uri $url -UseBasicParsing -DisableKeepAlive -TimeoutSec 30).StatusCode -eq 200) { return $true } }
        catch { Start-Sleep -Seconds 3 }
    }
    return $false
}

function Read-State($Paths) {
    if (-not (Test-Path $Paths.State)) { return $null }
    try { return Get-Content -Raw $Paths.State | ConvertFrom-Json }
    catch { Write-Warning "Unreadable $($Paths.State): $($_.Exception.Message)"; return $null }
}

function Save-State($Paths, [string] $Result, [string] $From, [string] $To, [string] $Message, [string] $LogFile) {
    $state = New-StateRecord (Read-State $Paths) $Result $From $To $Message $LogFile (Get-Date) $script:LatestRelease
    [IO.File]::WriteAllText($Paths.State, (ConvertTo-Json -InputObject $state), (New-Object Text.UTF8Encoding($false)))
    Save-StatusFile $Paths
}

# Writes config\update-status.json (T35e). The config folder's inherited ACL lets the app pool read it; written to a
# temporary file and moved, so the app never reads half a file. Best effort: never fails an update or a configuration.
function Save-StatusFile($Paths) {
    try {
        if (-not (Test-Path (Split-Path $Paths.StatusFile -Parent))) { return }
        $config = $null
        $task = $false
        if (Test-Path $Paths.Config) {
            $config = Read-UpdaterConfig $Paths.Config
            if (-not $config['SiteName']) { $config['SiteName'] = 'OfficeBooking' }
            $task = [bool](Get-UpdaterTask $config)
        }
        $status = New-StatusRecord (Read-State $Paths) $config (Get-InstalledVersionInfo $Paths)['version'] $task (Get-Date)
        $temp = "$($Paths.StatusFile).tmp"
        [IO.File]::WriteAllText($temp, (ConvertTo-Json -InputObject $status -Depth 5), (New-Object Text.UTF8Encoding($false)))
        Move-Item -LiteralPath $temp -Destination $Paths.StatusFile -Force
    }
    catch { Write-Warning "Status file $($Paths.StatusFile) not written: $($_.Exception.Message)" }
}

function Remove-OldItems([string] $Folder, [string] $Filter, [int] $Keep, [string] $Except) {
    if (-not (Test-Path $Folder)) { return }
    $items = @(Get-ChildItem $Folder -Filter $Filter | Where-Object { $_.FullName -ne $Except } | Sort-Object LastWriteTime -Descending | Select-Object -Skip $Keep)
    foreach ($item in $items) { Remove-Item -Recurse -Force $item.FullName -ErrorAction SilentlyContinue }
}

# ================================================================================================================
# -Configure
# ================================================================================================================

function Invoke-Configure {
    Assert-Administrator
    Import-Module WebAdministration
    $paths = Get-UpdaterPaths (Resolve-InstallRoot)
    if (-not (Test-Path $paths.SettingsFile)) {
        throw "No installation found under $($paths.InstallRoot) ($($paths.SettingsFile) is missing). Install with Install-OfficeBooking.ps1 first, or give -InstallRoot."
    }
    $config = Read-UpdaterConfig $paths.Config
    $settings = Get-Content -Raw $paths.SettingsFile | ConvertFrom-Json
    $cs = ConvertFrom-ConnectionString ([string]$settings.ConnectionStrings.OfficeBooking)

    # IIS site, app pool, binding
    if ($SiteName) { $config['SiteName'] = $SiteName }
    if (-not $config['SiteName']) { $config['SiteName'] = 'OfficeBooking' }
    $site = Get-Website | Where-Object { $_.Name -eq $config['SiteName'] }
    if (-not $site) { throw "IIS site '$($config['SiteName'])' not found (-SiteName)." }
    $config['AppPoolName'] = $site.applicationPool
    $https = @(Get-WebBinding -Name $config['SiteName'] -Protocol https)
    if ($HostName) { $config['HostName'] = $HostName }
    if ($Port) { $config['Port'] = $Port }
    if (-not $config['HostName'] -and $https.Count -eq 1) {
        $parts = $https[0].bindingInformation.Split(':')   # *:443:host
        $config['HostName'] = $parts[2]
        if (-not $config['Port']) { $config['Port'] = [int]$parts[1] }
    }
    if (-not $config['HostName']) { throw 'Give -HostName (the site has no single https binding with a host name).' }
    if (-not $config['Port']) { $config['Port'] = 443 }

    # Database: from the app's connection string; the migration account is asked for once.
    $config['DatabaseHost'] = $cs['host']
    $config['DatabasePort'] = $(if ($cs['port']) { [int]$cs['port'] } else { 5432 })
    $config['DatabaseName'] = $cs['database']
    $config['DatabaseSslMode'] = ConvertTo-NpgsqlSslMode $(if ($cs['sslmode']) { $cs['sslmode'] } else { 'Prefer' })
    if (-not $config['DatabaseHost'] -or -not $config['DatabaseName']) { throw "The server settings file has no usable connection string." }
    if ($MigrationDatabaseUser) { $config['MigrationDatabaseUser'] = $MigrationDatabaseUser }
    if (-not $config['MigrationDatabaseUser']) {
        $answer = Read-Host -Prompt 'Migration (database owner) account [officebooking]'
        $config['MigrationDatabaseUser'] = $(if ($answer) { $answer.Trim() } else { 'officebooking' })
    }

    # PostgreSQL client tools
    if ($PgBinDirectory) { $config['PgBinDirectory'] = $PgBinDirectory }
    if (-not $config['PgBinDirectory']) {
        $found = @(Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\pg_dump.exe" -ErrorAction SilentlyContinue |
            Sort-Object { [int]($_.Directory.Parent.Name -replace '\D.*$', '') } -Descending)
        if ($found.Count -gt 0) { $config['PgBinDirectory'] = $found[0].DirectoryName }
        else {
            $cmd = Get-Command pg_dump.exe -ErrorAction SilentlyContinue
            if ($cmd) { $config['PgBinDirectory'] = Split-Path $cmd.Source -Parent }
        }
    }
    if (-not $config['PgBinDirectory']) {
        throw 'PostgreSQL client tools (pg_dump, pg_restore, psql) not found. Install them (same or newer major version as the server, e.g. the "Command Line Tools" of the PostgreSQL installer) or give -PgBinDirectory.'
    }

    # Backups, release source
    if ($BackupDirectory) { $config['BackupDirectory'] = $BackupDirectory }
    if (-not $config['BackupDirectory']) { $config['BackupDirectory'] = Join-Path $paths.Updater 'backups' }
    if ($BackupRetention) { $config['BackupRetention'] = $BackupRetention }
    if (-not $config['BackupRetention']) { $config['BackupRetention'] = 5 }
    if ($PSBoundParameters.ContainsKey('Repository')) { $config['Repository'] = $Repository }
    if (-not $config.Contains('Repository')) { $config['Repository'] = '' }
    if ($PSBoundParameters.ContainsKey('Proxy')) { $config['Proxy'] = $Proxy }
    if (-not $config.Contains('Proxy')) { $config['Proxy'] = '' }
    if ($AutomaticUpdates) { $config['AutomaticUpdates'] = $AutomaticUpdates }
    if (-not $config['AutomaticUpdates']) { $config['AutomaticUpdates'] = $script:DefaultPolicy }

    Write-Step "Updater folder $($paths.Updater) (administrators + SYSTEM only)"
    New-PrivateDirectory $paths.Updater
    foreach ($dir in $paths.Logs, $paths.Packages, $paths.Downloads) { New-Item -ItemType Directory -Force $dir | Out-Null }
    if (-not (Test-Path $config['BackupDirectory'])) { New-PrivateDirectory $config['BackupDirectory'] }

    # Password: kept unless given or not stored yet. Tested before it is stored.
    $password = $MigrationDatabasePassword
    if (-not $password -and -not (Test-Path $paths.Secret)) {
        $password = Read-Host -AsSecureString -Prompt "Password for the migration account $($config['MigrationDatabaseUser'])"
    }
    $testPassword = if ($password) { $password } else { Unprotect-MachineSecret (Get-Content -Raw $paths.Secret) }

    Write-Step 'Database check'
    $db = Get-DatabaseContext $config $testPassword
    Test-DatabasePreconditions $db $config $paths
    if ($password) {
        [IO.File]::WriteAllText($paths.Secret, (Protect-MachineSecret $password))
        Write-Host '    migration password stored (DPAPI, machine scope)'
    }
    else { Write-Host '    stored migration password kept (give -MigrationDatabasePassword to change it)' }

    $json = ConvertTo-Json -InputObject $config
    [IO.File]::WriteAllText($paths.Config, $json, (New-Object Text.UTF8Encoding($false)))
    if ($PSCommandPath -ne $paths.Script) { Copy-Item $PSCommandPath $paths.Script -Force }
    Write-UpdaterEvent Information 1010 "OfficeBooking updater configured for $($config['HostName'])."
    Save-StatusFile $paths

    Write-Host ''
    Write-Host "Configured: $($paths.Config)" -ForegroundColor Green
    $config.GetEnumerator() | ForEach-Object { Write-Host ("    {0,-22} {1}" -f $_.Key, $_.Value) }
    Write-Host ''
    Write-Host "Next: $($paths.Script) -CheckOnly"
    if (-not (Get-UpdaterTask $config)) { Write-Host "      $($paths.Script) -RegisterSchedule   (automatic updates)" }
}

# ================================================================================================================
# -RegisterSchedule / -UnregisterSchedule
# ================================================================================================================

function Get-UpdaterTaskName($Config) { return "Updater ($($Config['SiteName']))" }

function Get-UpdaterTask($Config) {
    return Get-ScheduledTask -TaskPath $script:TaskPath -TaskName (Get-UpdaterTaskName $Config) -ErrorAction SilentlyContinue
}

function Invoke-RegisterSchedule {
    Assert-Administrator
    $paths = Get-UpdaterPaths (Resolve-InstallRoot)
    if (-not (Test-Path $paths.Config) -or -not (Test-Path $paths.Secret)) {
        throw "The updater is not configured for $($paths.InstallRoot) - run Update-OfficeBooking.ps1 -Configure first."
    }
    $config = Read-UpdaterConfig $paths.Config
    if ($AutomaticUpdates) { $config['AutomaticUpdates'] = $AutomaticUpdates }
    if (-not $config['AutomaticUpdates']) { $config['AutomaticUpdates'] = $script:DefaultPolicy }
    if ($At) { $config['ScheduleTime'] = $At }
    if (-not $config['ScheduleTime']) { $config['ScheduleTime'] = $script:DefaultScheduleTime }
    # The task always runs the copy in the updater folder (only administrators/SYSTEM can change it).
    if ($PSCommandPath -ne $paths.Script) { Copy-Item $PSCommandPath $paths.Script -Force }

    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $action = New-ScheduledTaskAction -Execute $powershell -Argument (Get-ScheduledTaskArguments $paths.Script $paths.InstallRoot) -WorkingDirectory $paths.Updater
    $time = [datetime]::ParseExact($config['ScheduleTime'], 'HH:mm', [Globalization.CultureInfo]::InvariantCulture)
    $trigger = New-ScheduledTaskTrigger -Daily -At $time
    $principal = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest
    # Not StartWhenAvailable: a missed night is not caught up during office hours.
    $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Hours 3) -MultipleInstances IgnoreNew `
        -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    $description = "Installs OfficeBooking releases ($($config['AutomaticUpdates'])) for https://$($config['HostName'])/ - Update-OfficeBooking.ps1 -Unattended. Log: $($paths.Logs)"
    Register-ScheduledTask -TaskPath $script:TaskPath -TaskName (Get-UpdaterTaskName $config) -Action $action -Trigger $trigger `
        -Principal $principal -Settings $settings -Description $description -Force | Out-Null

    [IO.File]::WriteAllText($paths.Config, (ConvertTo-Json -InputObject $config), (New-Object Text.UTF8Encoding($false)))
    Write-UpdaterEvent Information 1011 "OfficeBooking automatic updates scheduled daily at $($config['ScheduleTime']) ($($config['AutomaticUpdates']))."
    Save-StatusFile $paths
    Write-Host "Scheduled task $($script:TaskPath)$(Get-UpdaterTaskName $config): daily at $($config['ScheduleTime']) as SYSTEM, policy $($config['AutomaticUpdates'])." -ForegroundColor Green
    Write-Host "    Test it now: Start-ScheduledTask -TaskPath '$($script:TaskPath)' -TaskName '$(Get-UpdaterTaskName $config)'; then -Status"
}

function Invoke-UnregisterSchedule {
    Assert-Administrator
    $paths = Get-UpdaterPaths (Resolve-InstallRoot)
    $config = Read-UpdaterConfig $paths.Config
    if (-not $config['SiteName']) { $config['SiteName'] = $(if ($SiteName) { $SiteName } else { 'OfficeBooking' }) }
    if (-not (Get-UpdaterTask $config)) { Write-Host 'No scheduled task - nothing to remove.'; return }
    Unregister-ScheduledTask -TaskPath $script:TaskPath -TaskName (Get-UpdaterTaskName $config) -Confirm:$false
    Write-UpdaterEvent Information 1012 'OfficeBooking automatic updates removed (scheduled task unregistered).'
    Save-StatusFile $paths
    Write-Host 'Scheduled task removed - updates only when the updater is run by hand.' -ForegroundColor Green
}

# ================================================================================================================
# -Status
# ================================================================================================================

function Invoke-Status {
    $paths = Get-UpdaterPaths (Resolve-InstallRoot)
    $installed = Get-InstalledVersionInfo $paths
    Write-Host "Installation:  $($paths.InstallRoot)"
    Write-Host "Installed:     $($installed['version'])$(if ($installed['commit']) { " ($($installed['commit']), built $($installed['built']))" })"
    if (-not (Test-Path $paths.Config)) { Write-Host 'Updater:       not configured (run -Configure)'; return }
    $config = Read-UpdaterConfig $paths.Config
    Write-Host "Site:          https://$($config['HostName']):$($config['Port'])/ (site $($config['SiteName']), pool $($config['AppPoolName']))"
    Write-Host "Backups:       $($config['BackupDirectory']) (keep $($config['BackupRetention'])): $(@(Get-ChildItem $config['BackupDirectory'] -Filter 'officebooking-*.dump' -ErrorAction SilentlyContinue).Count) file(s)"
    $policy = $(if ($config['AutomaticUpdates']) { $config['AutomaticUpdates'] } else { $script:DefaultPolicy })
    $task = Get-UpdaterTask $config
    if ($task) {
        $info = $task | Get-ScheduledTaskInfo
        $lastRun = if ($info.LastRunTime -and $info.LastRunTime.Year -gt 2000) { "$($info.LastRunTime) (exit code $($info.LastTaskResult))" } else { 'never' }
        Write-Host "Automatic:     $policy, daily at $($config['ScheduleTime']) ($($task.State)); next $($info.NextRunTime), last $lastRun"
    }
    else { Write-Host 'Automatic:     off (no scheduled task; turn on with -RegisterSchedule)' }
    $state = Read-State $paths
    if ($state) {
        Write-Host "Last run:      $($state.time) $($state.result) ($($state.installedBefore) -> $($state.target)) $($state.message)"
        Write-Host "               $($state.log)"
        if ($state.PSObject.Properties['blockedTarget']) {
            Write-Host "Blocked:       $($state.blockedTarget) ($($state.blockedResult)) is not installed automatically until an update succeeds (run the updater by hand)." -ForegroundColor Yellow
        }
        if ($state.PSObject.Properties['latestVersion']) { Write-Host "Newest:        $($state.latestVersion) (checked $($state.latestCheckedAt))" }
    }
    Write-Host "Status file:   $($paths.StatusFile)$(if (-not (Test-Path $paths.StatusFile)) { ' (not written yet)' })"
}

# ================================================================================================================
# Update
# ================================================================================================================

function Invoke-Update {
    Assert-Administrator
    $paths = Get-UpdaterPaths (Resolve-InstallRoot)
    if (-not (Test-Path $paths.Config)) { throw "The updater is not configured for $($paths.InstallRoot) - run Update-OfficeBooking.ps1 -Configure first." }
    if ($Unattended -and ($Version -or $Force)) { throw '-Unattended installs the newest allowed release - it cannot be combined with -Version or -Force.' }
    $config = Read-UpdaterConfig $paths.Config
    New-Item -ItemType Directory -Force $paths.Logs, $paths.Packages, $paths.Downloads | Out-Null

    # One run at a time (manual + scheduled).
    try { $lock = [IO.File]::Open($paths.Lock, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch { throw 'Another update is running (update.lock is in use).' }

    $logFile = Join-Path $paths.Logs ('update-{0}.log' -f (Get-Date).ToString('yyyyMMdd-HHmmss'))
    Start-Transcript -Path $logFile | Out-Null
    $installed = Get-InstalledVersionInfo $paths
    $from = $installed['version']
    $target = $null
    $poolStopped = $false
    $installerStarted = $false
    $script:LatestRelease = $null
    try {
        Import-Module WebAdministration
        Write-Step "Installed version $from"
        $policy = $(if ($config['AutomaticUpdates']) { $config['AutomaticUpdates'] } else { $script:DefaultPolicy })
        if ($Unattended -and $policy -eq 'Off') {
            # Off on the server: no check either (CheckOnly checks and reports). The status file still shows the policy.
            Write-Host 'Automatic updates are turned off on this server (AutomaticUpdates = Off) - nothing checked or installed.'
            Save-StatusFile $paths
            Write-UpdaterEvent Information 1005 "OfficeBooking automatic updates are turned off on this server (AutomaticUpdates = Off) - nothing was checked. Log: $logFile"
            return 0
        }

        # --- 1. What to install -------------------------------------------------------------------------------
        $release = $null
        if ($PackagePath) {
            if (-not (Test-Path $PackagePath)) { throw "Package not found: $PackagePath" }
            $zip = (Resolve-Path $PackagePath).Path
            $shaFile = "$zip.sha256"
            if (Test-Path $shaFile) {
                $expected = Get-ExpectedSha256 (Get-Content -Raw $shaFile) ([IO.Path]::GetFileName($zip))
                if ((Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) { throw "SHA256 of $zip does not match $shaFile." }
                Write-Host '    SHA256 checked'
            }
            else { Write-Warning "No $([IO.Path]::GetFileName($shaFile)) next to the package - integrity not checked." }
            $packageDir = Expand-Package $zip $paths 'local'
            $target = Get-PackageVersion $packageDir
            # packages\<version> like a downloaded release, so the previous package stays for a manual rollback.
            $named = Join-Path $paths.Packages $target
            if (Test-Path $named) { Remove-Item -Recurse -Force $named }
            Rename-Item $packageDir $target
            $packageDir = $named
            Write-Step "Package $zip = version $target"
        }
        else {
            $repo = $config['Repository']
            if (-not $repo) { $repo = $installed['repository'] }
            if (-not $repo) { throw 'Unknown release repository: run -Configure -Repository <owner>/<name>.' }
            Write-Step "Release on github.com/$repo"
            $release = Get-Release $config $repo $Version
            $target = $release.Version
            # Only "latest" is the newest release; -Version asks for a specific one.
            if (-not $Version) { $script:LatestRelease = @{ Version = $release.Version; Url = $release.Page } }
            Write-Host "    $($release.Tag) $($release.Page)"
        }

        $cmp = Compare-SemVer $target $from
        if ($cmp -lt 0) {
            throw "Version $target is older than the installed $from. Downgrades are not supported (restore a backup instead)."
        }
        if ($cmp -eq 0 -and -not $Force) {
            Write-Host "Up to date ($from)." -ForegroundColor Green
            Save-State $paths 'UpToDate' $from $target '' $logFile
            return 0
        }
        $major = (ConvertTo-SemVer $target).Major -ne (ConvertTo-SemVer $from).Major -and $from -ne '0.0.0'
        if ($CheckOnly) {
            Write-Host "Update available: $from -> $target$(if ($major) { ' (new MAJOR version - read the release notes first)' })" -ForegroundColor Yellow
            Save-State $paths 'UpdateAvailable' $from $target '' $logFile
            Write-UpdaterEvent Information 1003 "OfficeBooking $target is available (installed: $from)."
            return 0
        }
        if ($Unattended) {
            $decision = Get-UnattendedDecision $from $target $policy (Read-State $paths)
            if ($decision.Install) {
                # The policy allows it - ask the app's Global Admin switch (T35f). Unreadable = not installed (fails the run).
                $decision = Get-UnattendedDecision $from $target $policy (Read-State $paths) (Read-AppSwitch $config $paths)
            }
            if (-not $decision.Install) {
                Write-Host "Update available: $from -> $target - not installed automatically: $($decision.Reason)." -ForegroundColor Yellow
                Save-State $paths 'UpdateAvailable' $from $target "Not installed automatically: $($decision.Reason)." $logFile
                Write-UpdaterEvent Warning 1004 "OfficeBooking $target is available (installed: $from) but was not installed automatically: $($decision.Reason). Log: $logFile"
                return 0
            }
            Write-Host "    unattended: $from -> $target allowed by AutomaticUpdates = $policy"
        }
        if ($major) { Write-Warning "$target is a new MAJOR version - it may need manual steps. Read the release notes first." }
        if (-not $Yes -and -not $Unattended) {
            $answer = Read-Host -Prompt "Install $target now? The site is down for a few minutes (backup + migrations). [y/N]"
            if ($answer -notmatch '^(y|yes|j|ja)$') { Write-Host 'Cancelled.'; return 0 }
        }

        # --- 2. Download + check --------------------------------------------------------------------------------
        if ($release) {
            Write-Step "Download $($release.ZipName)"
            $zip = Join-Path $paths.Downloads $release.ZipName
            $shaFile = "$zip.sha256"
            Invoke-GitHub $config $release.ShaUrl $shaFile
            Invoke-GitHub $config $release.ZipUrl $zip
            $expected = Get-ExpectedSha256 (Get-Content -Raw $shaFile) $release.ZipName
            if ((Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) { throw "SHA256 of $($release.ZipName) does not match the release's checksum file." }
            Write-Host '    SHA256 checked'
            $packageDir = Expand-Package $zip $paths $target
            Remove-Item $zip, $shaFile -Force
            $packaged = Get-PackageVersion $packageDir
            if ($packaged -ne $target) { throw "The package says version $packaged, the release $target." }
        }

        # --- 3. Pre-flight --------------------------------------------------------------------------------------
        Write-Step 'Pre-flight checks'
        if (-not (Test-Path $paths.Secret)) { throw 'No stored migration password - run -Configure.' }
        $db = Get-DatabaseContext $config (Unprotect-MachineSecret (Get-Content -Raw $paths.Secret))
        Test-DatabasePreconditions $db $config $paths

        Write-UpdaterEvent Information 1000 "OfficeBooking update $from -> $target started. Log: $logFile"

        # --- 4. Stop, backup, snapshot --------------------------------------------------------------------------
        Write-Step "Stop app pool $($config['AppPoolName'])"
        $poolStopped = $true   # before: a failed sibling stop must still start the main pool again
        Stop-AllAppPools $config $paths.App
        Write-Step 'Database backup'
        $backup = New-DatabaseBackup $db $config $paths $from
        $historyBefore = Get-MigrationHistory $db $paths
        Write-Step "Copy of the current app folder -> $($paths.Snapshot)"
        Copy-Mirror $paths.App $paths.Snapshot 'snapshot'

        # --- 5. Install the new package with its own installer -------------------------------------------------
        $installerStarted = $true
        Write-Step "Install $target"
        $installArgs = @{
            HostName = $config['HostName']; SiteName = $config['SiteName']; AppPoolName = $config['AppPoolName']
            InstallRoot = $paths.InstallRoot; Port = [int]$config['Port']; PackagePath = $packageDir
            DatabaseHost = $config['DatabaseHost']; DatabasePort = [int]$config['DatabasePort']
            DatabaseName = $config['DatabaseName']; DatabaseSslMode = $config['DatabaseSslMode']
            MigrationDatabaseUser = $config['MigrationDatabaseUser']; MigrationDatabasePassword = $db.Password
            NonInteractive = $true
        }
        & (Join-Path $packageDir 'Install-OfficeBooking.ps1') @installArgs | Out-Host
        $now = (Get-InstalledVersionInfo $paths)['version']
        if ($now -ne $target) { throw "After the installation app\version.txt says $now, expected $target." }

        # --- 6. Done --------------------------------------------------------------------------------------------
        # The updater replaces itself with the package's copy (PowerShell has already read this file).
        $newScript = Join-Path $packageDir 'Update-OfficeBooking.ps1'
        if (Test-Path $newScript) { Copy-Item $newScript $paths.Script -Force }
        Remove-OldItems $paths.Packages '*' 2 $packageDir
        Remove-OldItems $paths.Logs 'update-*.log' 60 $logFile
        Save-State $paths 'Updated' $from $target "Backup: $backup" $logFile
        Write-UpdaterEvent Information 1001 "OfficeBooking updated $from -> $target. Backup: $backup. Log: $logFile"
        Write-Host "OfficeBooking updated: $from -> $target" -ForegroundColor Green
        return 0
    }
    catch {
        $failure = $_
        $message = $failure.Exception.Message.TrimEnd('.')
        Write-Host "FAILED: $message" -ForegroundColor Red
        if (-not $installerStarted) {
            # Nothing was changed: start the app again if it was stopped.
            if ($poolStopped) { try { Start-AllAppPools $config $paths.App } catch { Write-Warning "Start app pool: $($_.Exception.Message)" } }
            Save-State $paths 'Failed' $from $target $message $logFile
            Write-UpdaterEvent Error 2003 "OfficeBooking update $from -> $target failed before any change: $message. Log: $logFile"
            return 1
        }

        Write-Step 'Rollback'
        try {
            Stop-AllAppPools $config $paths.App
            $historyAfter = Get-MigrationHistory $db $paths
            if ($historyAfter -ne $historyBefore -or $message -like '*Migration bundle failed*') {
                Write-Host "    restoring the database from $backup"
                Restore-DatabaseBackup $db $backup $paths
            }
            else { Write-Host '    database unchanged (same migration history) - not restored' }
            Copy-Mirror $paths.Snapshot $paths.App 'restore app'
            Start-AllAppPools $config $paths.App
            if (-not (Test-Health $config)) { throw 'the previous version does not answer /health either.' }
            Save-State $paths 'RolledBack' $from $target $message $logFile
            Write-UpdaterEvent Error 2001 "OfficeBooking update $from -> $target failed and was rolled back ($from is running): $message. Log: $logFile"
            Write-Host "Rolled back - $from is running again." -ForegroundColor Yellow
            return 1
        }
        catch {
            $rollbackError = $_.Exception.Message.TrimEnd('.')
            Save-State $paths 'RollbackFailed' $from $target "$message / rollback: $rollbackError" $logFile
            Write-UpdaterEvent Error 2002 "OfficeBooking update $from -> $target failed AND the rollback failed: $rollbackError. Manual action needed: restore $backup (docs/DEPLOYMENT.md), previous app files in $($paths.Snapshot). Log: $logFile"
            Write-Host "ROLLBACK FAILED: $rollbackError" -ForegroundColor Red
            Write-Host "Backup: $backup  Previous app: $($paths.Snapshot)  See docs/DEPLOYMENT.md (Rollback)." -ForegroundColor Red
            return 2
        }
    }
    finally {
        Stop-Transcript | Out-Null
        $lock.Dispose()
    }
}

# ================================================================================================================
# Main
# ================================================================================================================

if ($LoadFunctionsOnly) { return }

switch ($PSCmdlet.ParameterSetName) {
    'Configure' { Invoke-Configure; exit 0 }
    'Status' { Invoke-Status; exit 0 }
    'Schedule' { Invoke-RegisterSchedule; exit 0 }
    'Unschedule' { Invoke-UnregisterSchedule; exit 0 }
    default { $code = @(Invoke-Update); exit ([int]$code[-1]) }
}
