<#
.SYNOPSIS
    Installs or updates OfficeBooking on an IIS server (run as administrator on the server).

.DESCRIPTION
    Idempotent: creates what is missing, updates the app, never touches IIS sites, app pools, certificate
    bindings or folders other than the ones named by the parameters.

      1. Certificate     imports -PfxPath into LocalMachine\My (or uses -CertificateThumbprint; neither = keep the
                         certificate already bound to <HostName>:<Port>)
      2. Folders         <InstallRoot>\app (binaries), \config (server settings), \data\logs (log files)
      3. App pool        No Managed Code, ApplicationPoolIdentity or a gMSA (-AppPoolIdentity),
                         OFFICEBOOKING_SETTINGS_FILE environment variable. Without -AppPoolIdentity an existing gMSA
                         is kept (-AppPoolIdentity ApplicationPoolIdentity switches back).
      4. Settings        <InstallRoot>\config\appsettings.Server.json - connection string, Global Admin AD groups,
                         bootstrap admins, log path (ADR-025, ADR-028; without -LogDirectory the configured path is
                         kept). Asks for the Global Admin group(s) when they
                         are neither given nor already configured. Values not given are kept from the existing file.
      5. ACLs            app: administrators/SYSTEM full, app pool read; config: same (read only for the app pool);
                         logs: administrators/SYSTEM full, app pool modify (nobody else can read the logs)
      6. Deploy          stops the app pool, mirrors <package>\app into <InstallRoot>\app
      7. Migrations      <package>\migrations\efbundle.exe with the migration (DDL) account - ADR-014
      8. IIS site        https binding <HostName>:<Port> with SNI (own hostname:port certificate binding, the
                         server's IP-based 0.0.0.0:443 binding is left alone), Windows + anonymous authentication
                         (anonymous is needed for /health; every other endpoint requires Windows sign-in in the app);
                         with a gMSA, Kerberos tickets are decrypted with the gMSA (useAppPoolCredentials).
                         Hardening of this binding and site only (T36j, ADR-073): TLS 1.0/1.1 refused (-LegacyTls),
                         Extended Protection for Windows authentication (-ExtendedProtection). Server-wide Schannel
                         and NTLM settings are never changed.
      9. Start + check   starts app pool and site, GET https://<HostName>/health must return 200

    The migration password is only used for step 7 and is not stored by this script. The app connects with the
    DML-only account. Updates: Update-OfficeBooking.ps1 runs this script from each new package (ADR-064).

.EXAMPLE
    .\Install-OfficeBooking.ps1 -HostName officebooking.company.example -PfxPath .\officebooking.pfx `
        -DatabaseHost db01.company.example -DatabaseName officebooking `
        -AppDatabaseUser officebooking_app -MigrationDatabaseUser officebooking `
        -GlobalAdminGroups 'OB-GlobalAdmins'
    Prompts for the PFX password and both database passwords.

.EXAMPLE
    .\Install-OfficeBooking.ps1 -HostName officebooking.company.example -CertificateThumbprint <thumbprint> `
        -AppPoolIdentity 'DOMAIN\svc-officebook$' -SkipMigrations
    Update with a group Managed Service Account as app pool identity (installed on this server beforehand with
    Install-ADServiceAccount; the HTTP/<host> SPN belongs on the gMSA). Keeps the existing database settings.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $HostName,
    [string] $SiteName = 'OfficeBooking',
    [string] $AppPoolName,
    [string] $InstallRoot,
    [int] $Port = 443,
    # Not given = keep the current identity (new pool: ApplicationPoolIdentity). A gMSA 'DOMAIN\name$', or
    # 'ApplicationPoolIdentity' (IIS AppPool\<pool>, the computer account on the network).
    [ValidatePattern('^$|^ApplicationPoolIdentity$|^[^\\]+\\[^\\]+\$$')]
    [string] $AppPoolIdentity,
    [string] $PackagePath = $PSScriptRoot,

    # Certificate: either an existing certificate in LocalMachine\My or a PFX file to import.
    [string] $CertificateThumbprint,
    [string] $PfxPath,
    [securestring] $PfxPassword,

    # Database (PostgreSQL). Passwords are prompted for when needed and not given.
    [string] $DatabaseHost,
    [int] $DatabasePort = 5432,
    [string] $DatabaseName = 'officebooking',
    [string] $AppDatabaseUser,
    [securestring] $AppDatabasePassword,
    [string] $MigrationDatabaseUser,
    [securestring] $MigrationDatabasePassword,
    [ValidateSet('Disable', 'Allow', 'Prefer', 'Require', 'VerifyCA', 'VerifyFull')]
    [string] $DatabaseSslMode = 'VerifyFull',

    # Root of trust for Global Admin (ADR-025). Asked for when not given and not configured yet.
    [string[]] $GlobalAdminGroups,
    # Optional DOMAIN\user entries, effective only until a Global Admin exists in the database (ADR-024).
    [string[]] $BootstrapGlobalAdmins,
    [string] $LogDirectory,
    # AD domain for directory lookups; empty = the server's own domain.
    [string] $DirectoryDomain,

    # Hardening of this site (T36j, ADR-073). Not given = keep what was chosen at installation (stored in the settings
    # file), else the hardened default. Disable: the binding refuses TLS 1.0/1.1 (Windows Server 2022 / IIS 10.0.20348+).
    [ValidateSet('Disable', 'Allow')]
    [string] $LegacyTls,
    # Channel binding for Windows authentication: Allow = checked when the client sends it, Require = refuse clients
    # without it, None = off (for clients that send a wrong one, e.g. Windows curl.exe --negotiate).
    [ValidateSet('Allow', 'Require', 'None')]
    [string] $ExtendedProtection,

    [switch] $SkipMigrations,
    [switch] $NonInteractive
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $AppPoolName) { $AppPoolName = $SiteName }
if (-not $InstallRoot) { $InstallRoot = Join-Path $env:SystemDrive "inetpub\$SiteName" }

$AppDirectory = Join-Path $InstallRoot 'app'
$ConfigDirectory = Join-Path $InstallRoot 'config'
$DataDirectory = Join-Path $InstallRoot 'data'
$SettingsFile = Join-Path $ConfigDirectory 'appsettings.Server.json'
$Administrators = '*S-1-5-32-544'
$System = '*S-1-5-18'

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

function ConvertTo-PlainText([securestring] $Secure) {
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Secure)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

function Get-Secret([securestring] $Value, [string] $Prompt) {
    if ($Value) { return $Value }
    if ($NonInteractive) { throw "$Prompt is required (-NonInteractive)." }
    return Read-Host -AsSecureString -Prompt $Prompt
}

function Get-ListAnswer([string] $Prompt) {
    if ($NonInteractive) { return @() }
    $answer = Read-Host -Prompt $Prompt
    return @($answer -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

function New-ConnectionString([string] $User, [securestring] $Password, [string] $ApplicationName) {
    # Npgsql keywords; values are quoted so passwords may contain ';' or '='.
    $plain = (ConvertTo-PlainText $Password).Replace("'", "''")
    return "Host=$DatabaseHost;Port=$DatabasePort;Database=$DatabaseName;Username=$User;Password='$plain';" +
        "SSL Mode=$DatabaseSslMode;Application Name=$ApplicationName"
}

function Invoke-Icacls([string] $Path, [string[]] $Arguments) {
    $output = & icacls.exe $Path @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "icacls $Path failed: $output" }
}

# Sites other than $Name whose physical path is $Directory (they run the same app files).
function Get-SiblingSite([string] $Name, [string] $Directory) {
    $target = $Directory.TrimEnd('\')
    @(Get-Website | Where-Object { $_.Name -ne $Name -and [Environment]::ExpandEnvironmentVariables($_.PhysicalPath).TrimEnd('\') -ieq $target })
}

# Stops the pool and waits until it is stopped. Same as Stop-AppPoolAndWait in Update-OfficeBooking.ps1 (T35g): an
# idle keep-alive connection keeps IIS from ending the worker process until shutdownTimeLimit (default 90 s) although
# the app has shut down in seconds - so once the ASP.NET Core Module reports the shutdown (event 1033, after Main has
# returned) the process is ended.
function Stop-PoolAndWait([string] $Pool, [string] $Site) {
    if ((Get-WebAppPoolState -Name $Pool).Value -eq 'Stopped') { return }
    $apPattern = '-ap "' + [regex]::Escape($Pool) + '"'
    $workers = @(Get-CimInstance Win32_Process -Filter "Name='w3wp.exe'" | Where-Object { $_.CommandLine -match $apPattern } | ForEach-Object { [int]$_.ProcessId })
    $since = (Get-Date).AddSeconds(-1)
    $shutdownPattern = '/APPHOST/' + [regex]::Escape($Site) + "'"
    # Read before stopping: the IIS: drive item of a stopping pool blocks until its worker process has exited (T35g).
    $limit = [int](Get-Item "IIS:\AppPools\$Pool").processModel.shutdownTimeLimit.TotalSeconds
    Stop-WebAppPool -Name $Pool
    $deadline = (Get-Date).AddSeconds([Math]::Max(60, $limit + 30))
    $ended = $false
    while ((Get-WebAppPoolState -Name $Pool).Value -ne 'Stopped') {
        if ((Get-Date) -gt $deadline) { throw "App pool $Pool did not stop." }
        if (-not $ended -and $workers.Count -gt 0) {
            $reported = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'IIS AspNetCore Module V2'; Id = 1033; StartTime = $since } -ErrorAction SilentlyContinue |
                Where-Object { $_.Message -match $shutdownPattern -and ((Get-Date) - $_.TimeCreated).TotalSeconds -ge 2 })
            if ($reported.Count -gt 0) {
                $left = @($workers | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
                if ($left.Count -gt 0) {
                    Write-Host "    the app has shut down; ending the lingering worker process $($left -join ', ') (idle client connections)"
                    $left | ForEach-Object { Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }
                }
                $ended = $true
            }
        }
        Start-Sleep -Milliseconds 500
    }
}

function Get-JsonValue($Object, [string[]] $Path) {
    $current = $Object
    foreach ($name in $Path) {
        if ($null -eq $current -or -not ($current.PSObject.Properties.Name -contains $name)) { return $null }
        $current = $current.$name
    }
    return $current
}

# --- 0. Preconditions -------------------------------------------------------------------------------------------
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script as administrator.'
}
Import-Module WebAdministration
$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'

$packageApp = Join-Path $PackagePath 'app'
$bundle = Join-Path $PackagePath 'migrations\efbundle.exe'
if (-not (Test-Path (Join-Path $packageApp 'OfficeBooking.Web.dll'))) { throw "No app found in package '$packageApp'." }
if (-not $SkipMigrations -and -not (Test-Path $bundle)) { throw "Migration bundle not found: $bundle" }

$existingSite = Get-Website | Where-Object { $_.Name -eq $SiteName }
if ($existingSite -and ($existingSite.PhysicalPath.TrimEnd('\') -ne $AppDirectory.TrimEnd('\'))) {
    throw "IIS site '$SiteName' exists with a different physical path ($($existingSite.PhysicalPath)). Refusing to change it."
}
$conflict = Get-WebBinding | Where-Object {
    $_.protocol -eq 'https' -and $_.bindingInformation -eq "*:${Port}:$HostName" -and $_.ItemXPath -notlike "*@name='$SiteName'*"
}
if ($conflict) { throw "Binding https *:${Port}:$HostName belongs to another site ($($conflict.ItemXPath))." }

$existing = $null
if (Test-Path $SettingsFile) { $existing = Get-Content -Raw $SettingsFile | ConvertFrom-Json }
if (-not $LogDirectory) {
    # Keep a log path chosen at installation; default <InstallRoot>\data\logs.
    $existingLogFile = [string](Get-JsonValue $existing 'Serilog', 'WriteTo', 'File', 'Args', 'path')
    $LogDirectory = if ($existingLogFile) { Split-Path $existingLogFile -Parent } else { Join-Path $InstallRoot 'data\logs' }
}

# --- 1. Certificate -----------------------------------------------------------------------------------------------
Write-Step 'Certificate'
if ($PfxPath) {
    $pfxSecret = Get-Secret $PfxPassword 'PFX password'
    $imported = Import-PfxCertificate -FilePath $PfxPath -CertStoreLocation Cert:\LocalMachine\My -Password $pfxSecret
    $CertificateThumbprint = ($imported | Where-Object { $_.HasPrivateKey } | Select-Object -First 1).Thumbprint
}
if (-not $CertificateThumbprint) {
    # Update: keep the certificate already bound to hostname:port (e.g. renewed and re-bound by the admin).
    $bound = & netsh.exe http show sslcert hostnameport="${HostName}:$Port" 2>&1 | Out-String
    if ($bound -match 'Certificate Hash\s+:\s+([0-9a-fA-F]+)') { $CertificateThumbprint = $Matches[1].ToUpperInvariant() }
}
if (-not $CertificateThumbprint) { throw 'Give -CertificateThumbprint or -PfxPath (no certificate is bound to this host name yet).' }
$certificate = Get-Item "Cert:\LocalMachine\My\$CertificateThumbprint" -ErrorAction SilentlyContinue
if (-not $certificate -or -not $certificate.HasPrivateKey) { throw "Certificate $CertificateThumbprint with private key not found in LocalMachine\My." }
$dnsNames = @($certificate.DnsNameList | ForEach-Object { $_.Unicode })
if ($dnsNames -notcontains $HostName) { throw "Certificate $CertificateThumbprint does not cover '$HostName' (SAN: $($dnsNames -join ', '))." }
Write-Host "    $CertificateThumbprint, valid until $($certificate.NotAfter.ToString('yyyy-MM-dd'))"

# --- 2. Folders ---------------------------------------------------------------------------------------------------
Write-Step "Folders under $InstallRoot"
foreach ($dir in $InstallRoot, $AppDirectory, $ConfigDirectory, $DataDirectory, $LogDirectory) {
    New-Item -ItemType Directory -Force $dir | Out-Null
}

# --- 3. App pool --------------------------------------------------------------------------------------------------
Write-Step "App pool $AppPoolName"
if (-not (Test-Path "IIS:\AppPools\$AppPoolName")) {
    New-WebAppPool -Name $AppPoolName | Out-Null
}
$poolPath = "IIS:\AppPools\$AppPoolName"
$previousModel = Get-ItemProperty $poolPath -Name processModel
$previousIdentity = if ($previousModel.identityType -eq 'SpecificUser') { $previousModel.userName } else { "IIS AppPool\$AppPoolName" }
if (-not $PSBoundParameters.ContainsKey('AppPoolIdentity') -and $previousModel.identityType -eq 'SpecificUser' -and $previousModel.userName -like '*$') {
    $AppPoolIdentity = $previousModel.userName   # an update keeps the gMSA
}
if ($AppPoolIdentity -eq 'ApplicationPoolIdentity') { $AppPoolIdentity = '' }
$PoolIdentity = if ($AppPoolIdentity) { $AppPoolIdentity } else { "IIS AppPool\$AppPoolName" }
Set-ItemProperty $poolPath -Name managedRuntimeVersion -Value ''
if ($AppPoolIdentity) {
    # gMSA: no password is stored; Windows fetches it from AD. The account must be installed on this server.
    if (Get-Command Test-ADServiceAccount -ErrorAction SilentlyContinue) {
        if (-not (Test-ADServiceAccount -Identity ($AppPoolIdentity.Split('\')[1].TrimEnd('$')))) {
            throw "gMSA $AppPoolIdentity is not usable on this server (Test-ADServiceAccount failed) - run Install-ADServiceAccount first."
        }
    }
    else { Write-Warning 'ActiveDirectory PowerShell module not found - cannot check the gMSA with Test-ADServiceAccount.' }
    Set-ItemProperty $poolPath -Name processModel -Value @{ identityType = 'SpecificUser'; userName = $AppPoolIdentity; password = '' }
}
else {
    Set-ItemProperty $poolPath -Name processModel.identityType -Value ApplicationPoolIdentity
}
Write-Host "    Identity: $PoolIdentity"
Set-ItemProperty $poolPath -Name processModel.loadUserProfile -Value $true
& $appcmd set config -section:system.applicationHost/applicationPools "/-[name='$AppPoolName'].environmentVariables.[name='OFFICEBOOKING_SETTINGS_FILE']" /commit:apphost 2>&1 | Out-Null
& $appcmd set config -section:system.applicationHost/applicationPools "/+[name='$AppPoolName'].environmentVariables.[name='OFFICEBOOKING_SETTINGS_FILE',value='$SettingsFile']" /commit:apphost | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Setting the app pool environment variable failed.' }

# --- 4. Server settings -------------------------------------------------------------------------------------------
Write-Step "Server settings $SettingsFile"

$connectionString = Get-JsonValue $existing 'ConnectionStrings', 'OfficeBooking'
if ($DatabaseHost -and $AppDatabaseUser) {
    $connectionString = New-ConnectionString $AppDatabaseUser (Get-Secret $AppDatabasePassword "Password for database user $AppDatabaseUser") 'OfficeBooking'
}
elseif (-not $connectionString) { throw 'No connection string configured yet: give -DatabaseHost and -AppDatabaseUser.' }

if (-not $PSBoundParameters.ContainsKey('GlobalAdminGroups')) {
    $GlobalAdminGroups = @(Get-JsonValue $existing 'Authorization', 'GlobalAdminGroups' | Where-Object { $_ })
    if ($GlobalAdminGroups.Count -eq 0) {
        $GlobalAdminGroups = Get-ListAnswer 'AD group(s) whose members are Global Admin (comma separated, e.g. OB-GlobalAdmins)'
    }
}
if (-not $PSBoundParameters.ContainsKey('BootstrapGlobalAdmins')) {
    $BootstrapGlobalAdmins = @(Get-JsonValue $existing 'Authorization', 'BootstrapGlobalAdmins' | Where-Object { $_ })
    if (-not $existing -and $BootstrapGlobalAdmins.Count -eq 0) {
        $BootstrapGlobalAdmins = Get-ListAnswer 'Optional bootstrap Global Admin user(s) DOMAIN\user (Enter = none)'
    }
}
$GlobalAdminGroups = @($GlobalAdminGroups | Where-Object { $_ })
$BootstrapGlobalAdmins = @($BootstrapGlobalAdmins | Where-Object { $_ })
if ($GlobalAdminGroups.Count -eq 0 -and $BootstrapGlobalAdmins.Count -eq 0) {
    Write-Warning 'No Global Admin group or bootstrap admin configured: nobody can administer the application yet.'
}
if (-not $PSBoundParameters.ContainsKey('DirectoryDomain')) {
    $DirectoryDomain = [string](Get-JsonValue $existing 'Directory', 'Domain')
}
# Site hardening: given > stored at installation > hardened default (an update hardens older installations).
# (New variables: the parameters' ValidateSet would also check every later assignment.)
function Resolve-InstallerOption([string] $Given, [string] $Name, [string[]] $Allowed, [string] $Default) {
    if ($Given) { return $Given }
    $stored = [string](Get-JsonValue $existing 'Installer', $Name)
    if ($stored -and $Allowed -contains $stored) { return $stored }
    return $Default
}
$legacyTlsChoice = Resolve-InstallerOption $LegacyTls 'LegacyTls' @('Disable', 'Allow') 'Disable'
$extendedProtectionChoice = Resolve-InstallerOption $ExtendedProtection 'ExtendedProtection' @('Allow', 'Require', 'None') 'Allow'

$settings = [ordered]@{
    '_comment'          = 'Written by Install-OfficeBooking.ps1 - change it by running the script again (ADR-025, ADR-028).'
    'ConnectionStrings' = [ordered]@{ 'OfficeBooking' = $connectionString }
    'Authorization'     = [ordered]@{ 'GlobalAdminGroups' = $GlobalAdminGroups; 'BootstrapGlobalAdmins' = $BootstrapGlobalAdmins }
    'Directory'         = [ordered]@{ 'Provider' = 'ActiveDirectory'; 'Domain' = $DirectoryDomain }
    'Serilog'           = [ordered]@{ 'WriteTo' = [ordered]@{ 'File' = [ordered]@{ 'Args' = [ordered]@{
        'path' = (Join-Path $LogDirectory 'officebooking-.log') } } } }
    # Read by this script only (the app ignores the section): the choices an update keeps.
    'Installer'         = [ordered]@{ 'LegacyTls' = $legacyTlsChoice; 'ExtendedProtection' = $extendedProtectionChoice }
}
# ConvertTo-Json (5.1) turns 1-element arrays into arrays correctly only with -InputObject on the whole object.
$json = ConvertTo-Json -InputObject $settings -Depth 10
[IO.File]::WriteAllText($SettingsFile, $json, (New-Object Text.UTF8Encoding($false)))
Write-Host "    Global Admin groups: $(if ($GlobalAdminGroups.Count) { $GlobalAdminGroups -join ', ' } else { '(none)' })"
Write-Host "    Bootstrap admins:    $(if ($BootstrapGlobalAdmins.Count) { $BootstrapGlobalAdmins -join ', ' } else { '(none)' })"

# --- 5. ACLs ------------------------------------------------------------------------------------------------------
Write-Step 'ACLs'
Invoke-Icacls $InstallRoot @('/inheritance:r', '/grant:r', "${Administrators}:(OI)(CI)F", "${System}:(OI)(CI)F", "${PoolIdentity}:(RX)")
Invoke-Icacls $AppDirectory @('/inheritance:r', '/grant:r', "${Administrators}:(OI)(CI)F", "${System}:(OI)(CI)F", "${PoolIdentity}:(OI)(CI)RX")
Invoke-Icacls $ConfigDirectory @('/inheritance:r', '/grant:r', "${Administrators}:(OI)(CI)F", "${System}:(OI)(CI)F", "${PoolIdentity}:(OI)(CI)R")
Invoke-Icacls $SettingsFile @('/inheritance:r', '/grant:r', "${Administrators}:F", "${System}:F", "${PoolIdentity}:R")
Invoke-Icacls $DataDirectory @('/inheritance:r', '/grant:r', "${Administrators}:(OI)(CI)F", "${System}:(OI)(CI)F", "${PoolIdentity}:(RX)")
Invoke-Icacls $LogDirectory @('/inheritance:r', '/grant:r', "${Administrators}:(OI)(CI)F", "${System}:(OI)(CI)F", "${PoolIdentity}:(OI)(CI)M")
if ($previousIdentity -ne $PoolIdentity) {
    # Identity changed: the old one must not keep its access (best effort - the account may no longer resolve).
    Write-Host "    Removing access of the previous identity $previousIdentity"
    foreach ($path in $InstallRoot, $AppDirectory, $ConfigDirectory, $SettingsFile, $DataDirectory, $LogDirectory) {
        & icacls.exe $path /remove:g $previousIdentity 2>&1 | Out-Null
    }
}

# --- 6. Deploy binaries -------------------------------------------------------------------------------------------
Write-Step "Deploy app to $AppDirectory"
# Other sites on the same app folder (the demo tunnel's anonymous-only site, DemoTunnel.ps1 - ADR-069) lock the files
# too: their pools are stopped as well and started again in step 9.
$siblingSites = @(Get-SiblingSite $SiteName $AppDirectory)
Stop-PoolAndWait $AppPoolName $SiteName
foreach ($sibling in $siblingSites) {
    Write-Host "    also stopping app pool $($sibling.applicationPool) (site $($sibling.Name), same app folder)"
    Stop-PoolAndWait $sibling.applicationPool $sibling.Name
}
# /IS /IT /IM: copy every file, also when size and time are equal (the package's files are always what gets
# installed). /IM is unknown to older robocopy versions (exit 16) - then without it.
& robocopy.exe $packageApp $AppDirectory /MIR /IS /IT /IM /NFL /NDL /NJH /NP /R:3 /W:2 | Out-Host
if ($LASTEXITCODE -eq 16) { & robocopy.exe $packageApp $AppDirectory /MIR /IS /IT /NFL /NDL /NJH /NP /R:3 /W:2 | Out-Host }
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
Remove-Item (Join-Path $AppDirectory 'appsettings.Development.json') -ErrorAction SilentlyContinue

# --- 7. Migrations ------------------------------------------------------------------------------------------------
if ($SkipMigrations) {
    Write-Step 'Migrations skipped (-SkipMigrations)'
}
else {
    Write-Step 'Database migrations'
    if (-not $DatabaseHost -or -not $MigrationDatabaseUser) { throw 'Migrations need -DatabaseHost and -MigrationDatabaseUser (or use -SkipMigrations).' }
    $migrationConnection = New-ConnectionString $MigrationDatabaseUser (Get-Secret $MigrationDatabasePassword "Password for migration user $MigrationDatabaseUser") 'OfficeBooking migrations'
    $work = Join-Path $env:TEMP ("officebooking-migrate-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $work | Out-Null
    Push-Location $work
    try {
        # The bundle builds the app's host to create the DbContext, which requires a connection string before
        # --connection is applied; the database log sink is not wanted for this short-lived process.
        $env:ConnectionStrings__OfficeBooking = $migrationConnection
        $env:SystemLogs__Enabled = 'false'
        & $bundle --connection $migrationConnection --no-color 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Migration bundle failed ($LASTEXITCODE)." }
    }
    finally {
        Remove-Item Env:\ConnectionStrings__OfficeBooking, Env:\SystemLogs__Enabled -ErrorAction SilentlyContinue
        Pop-Location
        Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
        $migrationConnection = $null
    }
}

# --- 8. IIS site, binding, authentication -------------------------------------------------------------------------
Write-Step "IIS site $SiteName (https://${HostName}:$Port)"
if (-not $existingSite) {
    New-Website -Name $SiteName -PhysicalPath $AppDirectory -ApplicationPool $AppPoolName -HostHeader $HostName `
        -Port $Port -Ssl -SslFlags 1 | Out-Null
    # New-Website also creates no http binding; nothing else to remove.
}
else {
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name applicationPool -Value $AppPoolName
    if (-not (Get-WebBinding -Name $SiteName -Protocol https -HostHeader $HostName -Port $Port)) {
        New-WebBinding -Name $SiteName -Protocol https -HostHeader $HostName -Port $Port -SslFlags 1
    }
}
# sslFlags: 1 = SNI, 64 = Disable Legacy TLS (PT-019; IIS on Windows Server 2022 or later). Older IIS refuses 64.
$bindingFilter = "system.applicationHost/sites/site[@name='$SiteName']/bindings/binding[@protocol='https' and @bindingInformation='*:${Port}:$HostName']"
$legacyTlsOff = $legacyTlsChoice -eq 'Disable'
try {
    Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter $bindingFilter -Name sslFlags -Value $(if ($legacyTlsOff) { 65 } else { 1 })
}
catch {
    if (-not $legacyTlsOff) { throw }
    Write-Warning "This IIS version cannot refuse TLS 1.0/1.1 per binding (needs Windows Server 2022 or later): $($_.Exception.Message). Disable TLS 1.0/1.1 server-wide instead (docs/DEPLOYMENT.md, TLS)."
    Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter $bindingFilter -Name sslFlags -Value 1
    $legacyTlsOff = $false
}

# SNI certificate binding hostname:port - leaves IP-based bindings (0.0.0.0:443) alone. HTTP.sys holds the legacy TLS
# flag of the binding too: kept in step with sslFlags (an update without the flag would turn it off again).
$hostPort = "${HostName}:$Port"
$appId = '{4dc3e181-e14b-4a21-b022-59fc669b0914}' # IIS
# Without the argument the flag is off; older netsh versions do not know it at all (Windows Server 2019).
$legacyArgument = @(if ($legacyTlsOff) { 'disablelegacytls=enable' })
$current = & netsh.exe http show sslcert hostnameport=$hostPort 2>&1 | Out-String
if ($current -match 'Certificate Hash\s+:\s+([0-9a-fA-F]+)') {
    $boundHash = $Matches[1]
    $flagSet = $current -match 'Disable Legacy TLS Versions\s+:\s+Set'
    if ($boundHash -ne $CertificateThumbprint.ToLowerInvariant() -or $flagSet -ne $legacyTlsOff) {
        & netsh.exe http update sslcert hostnameport=$hostPort certhash=$CertificateThumbprint appid=$appId certstorename=MY @legacyArgument | Out-Host
    }
}
else {
    & netsh.exe http add sslcert hostnameport=$hostPort certhash=$CertificateThumbprint appid=$appId certstorename=MY @legacyArgument | Out-Host
}
if ($LASTEXITCODE -ne 0) { throw "netsh http sslcert for $hostPort failed." }
Write-Host "    TLS 1.0/1.1: $(if ($legacyTlsOff) { 'refused on this binding' } else { 'server default' })"

foreach ($section in 'windowsAuthentication', 'anonymousAuthentication') {
    Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $SiteName `
        -Filter "system.webServer/security/authentication/$section" -Name enabled -Value $true
}
# Kernel-mode Kerberos decrypts tickets with the computer account unless told to use the app pool's (gMSA + its SPN).
Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $SiteName `
    -Filter 'system.webServer/security/authentication/windowsAuthentication' -Name useAppPoolCredentials -Value ([bool]$AppPoolIdentity)
# Extended Protection (channel binding) against relayed Windows authentication (PT-020).
Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $SiteName `
    -Filter 'system.webServer/security/authentication/windowsAuthentication/extendedProtection' -Name tokenChecking -Value $extendedProtectionChoice
Write-Host "    Windows authentication: Extended Protection $extendedProtectionChoice"

# --- 9. Start + smoke test ----------------------------------------------------------------------------------------
Write-Step 'Start'
Start-WebAppPool -Name $AppPoolName
if ((Get-WebsiteState -Name $SiteName).Value -ne 'Started') { Start-Website -Name $SiteName }
foreach ($sibling in @(Get-SiblingSite $SiteName $AppDirectory)) {
    # A sibling site that is meant to run (site state Started) gets its pool back - also when the updater stopped it.
    if ((Get-WebsiteState -Name $sibling.Name).Value -eq 'Started' -and (Get-WebAppPoolState -Name $sibling.applicationPool).Value -ne 'Started') {
        Write-Host "    starting app pool $($sibling.applicationPool) (site $($sibling.Name))"
        Start-WebAppPool -Name $sibling.applicationPool
    }
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$healthUrl = "https://${HostName}:$Port/health"
$status = $null
for ($i = 0; $i -lt 10 -and $status -ne 200; $i++) {
    # -DisableKeepAlive: an open connection would delay the next pool stop (T35g; the updater runs this script in-process).
    try { $status = (Invoke-WebRequest -Uri $healthUrl -UseBasicParsing -DisableKeepAlive -TimeoutSec 30).StatusCode }
    catch {
        $status = $null
        if ($_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        Start-Sleep -Seconds 3
    }
}
if ($status -ne 200) { throw "Health check $healthUrl returned '$status' (see $LogDirectory and the Windows Application event log)." }
Write-Host "OfficeBooking is running: https://${HostName}$(if ($Port -ne 443) { ":$Port" })/ (health 200)" -ForegroundColor Green
