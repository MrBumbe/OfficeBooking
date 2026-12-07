<#
.SYNOPSIS
    Cloudflare quick tunnel (cloudflared) to a separate, anonymous-only OfficeBooking IIS site for the external PoC
    test (ADR-044, ADR-069).

.DESCRIPTION
    -Action Install   copies cloudflared.exe to <ToolDirectory> and sets up the demo site:
                      * IIS site <DemoSiteName> with its own app pool: same app folder and server settings as the
                        intranet site <SiteName>, ONE binding http 127.0.0.1:<Port> (loopback - nothing else on the
                        network can use it), anonymous authentication only (Windows/Basic off - the server never
                        answers an NTLM/Kerberos handshake from the internet), custom IIS error pages (tunnel
                        requests come from 127.0.0.1, so "detailed local only" would show detailed errors).
                      * app pool environment: DemoLogin__DedicatedSite=true (no Windows authentication in the app,
                        other hosts 404), background jobs off (the intranet pool runs them), own log folder
                        <log folder>\demo.
                      * read access for the demo pool identity to the app/config folders, write access to its log
                        folder only.
                      * removes a loopback binding the older version of this script added to <SiteName>.
                      * outbound firewall rules that block cloudflared from every private/link-local network (it may
                        only talk to the Cloudflare edge on the internet, to 127.0.0.1 and to the server's configured
                        DNS servers on port 53 - cloudflared resolves names itself), and a scheduled task that runs
                        cloudflared as NT AUTHORITY\LOCAL SERVICE (no admin rights, no network credentials) - not
                        started automatically.
                      Ends with a self-check (health 200, no Windows authentication challenge on the demo site).
    -Action Start     starts the demo site and the tunnel, prints the public https://<random>.trycloudflare.com address.
    -Action Status    prints task, site and self-check state + current public address.
    -Action Stop      stops the tunnel (the demo site stays; it is reachable from the server itself only).
    -Action Uninstall stops the tunnel and removes task, firewall rules, demo site + app pool, its folder permissions
                      and the tool folder (the demo log folder is kept).

    The only ingress is http://127.0.0.1:<Port> (quick tunnels have exactly one origin); no private-network/WARP
    routing, no config file, no account credentials on the server. A quick tunnel gets a new random address on every
    start - the demo login therefore matches '*.trycloudflare.com'.

    Install-OfficeBooking.ps1 / Update-OfficeBooking.ps1 stop and start the demo app pool together with the intranet
    pool (both run the same app folder). Set-DemoLogin.ps1 gives the demo pool read access and recycles it.

    Windows PowerShell 5.1, run as administrator. ASCII only. Never touches other IIS sites than <SiteName> (read,
    legacy binding) and <DemoSiteName>.

.EXAMPLE
    ./DemoTunnel.ps1 -Action Install -CloudflaredExe C:\OfficeBookingStage\cloudflared.exe
    ./DemoTunnel.ps1 -Action Start
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Start', 'Status', 'Stop', 'Uninstall')][string]$Action,
    [string]$CloudflaredExe,
    # The intranet site (Windows authentication): its app folder and server settings are shared.
    [string]$SiteName = 'OfficeBooking',
    # The tunnel's own site and app pool (anonymous only).
    [string]$DemoSiteName = 'OfficeBooking-Demo',
    [ValidateRange(1024, 65535)][int]$Port = 8081,
    [ValidateRange(1024, 65535)][int]$MetricsPort = 20241,
    [string]$ToolDirectory = 'C:\OfficeBookingTunnel'
)

$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run as administrator.' }
if ($DemoSiteName -eq $SiteName) { throw '-DemoSiteName must differ from -SiteName.' }
Import-Module WebAdministration

$appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
$taskName = 'OfficeBooking demo tunnel'
$ruleGroup = 'OfficeBooking demo tunnel'
$exe = Join-Path $ToolDirectory 'cloudflared.exe'
$logDirectory = Join-Path $ToolDirectory 'logs'
$binding = "127.0.0.1:${Port}:"
$demoPool = $DemoSiteName
$demoIdentity = "IIS AppPool\$demoPool"
$settingsVariable = 'OFFICEBOOKING_SETTINGS_FILE'
# NTLM NEGOTIATE_MESSAGE without credentials: a server with Windows authentication answers it with a challenge that
# names the computer and the domain (pentest PT-015) - the demo site must not.
$ntlmProbe = 'TlRMTVNTUAABAAAAB4IIogAAAAAAAAAAAAAAAAAAAAAKAGFKAAAADw=='
# Everything that is not the public internet: RFC 1918, CGNAT, link-local, multicast, IPv6 ULA/link-local.
# Loopback (127.0.0.1) is not filtered by Windows Firewall, so the origin stays reachable.
$blockedRanges = @('10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16', '100.64.0.0/10', '169.254.0.0/16', '224.0.0.0/4', 'fc00::/7', 'fe80::/10')

function ConvertTo-UInt32([string]$ip) { $b = ([Net.IPAddress]::Parse($ip)).GetAddressBytes(); [Array]::Reverse($b); [BitConverter]::ToUInt32($b, 0) }
function ConvertTo-IPv4([uint32]$value) { $b = [BitConverter]::GetBytes($value); [Array]::Reverse($b); (New-Object Net.IPAddress (, $b)).ToString() }

# Blocked IPv4 ranges ("a-b") minus the excluded addresses (the DNS servers, reachable on port 53 only).
function Get-BlockedRemoteAddresses([string[]]$ranges, [string[]]$exclude) {
    $result = @()
    $excluded = @($exclude | ForEach-Object { ConvertTo-UInt32 $_ } | Sort-Object)
    foreach ($range in $ranges) {
        if ($range -match ':') { $result += $range; continue } # IPv6: blocked as a whole
        $ip, $bits = $range -split '/'
        $start = ConvertTo-UInt32 $ip
        $end = [uint32]($start + [math]::Pow(2, 32 - [int]$bits) - 1)
        foreach ($x in $excluded) {
            if ($x -lt $start -or $x -gt $end) { continue }
            if ($x -gt $start) { $result += "$(ConvertTo-IPv4 $start)-$(ConvertTo-IPv4 ($x - 1))" }
            $start = [uint32]($x + 1)
        }
        if ($start -le $end) { $result += "$(ConvertTo-IPv4 $start)-$(ConvertTo-IPv4 $end)" }
    }
    return $result
}

function Get-QuickTunnelHost {
    try {
        $r = Invoke-RestMethod -UseBasicParsing -TimeoutSec 5 "http://127.0.0.1:$MetricsPort/quicktunnel"
        if ($r.hostname) { return [string]$r.hostname }
    }
    catch { }
    return $null
}

function Invoke-Icacls([string]$Path, [string[]]$Arguments) {
    $output = & icacls.exe $Path @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "icacls $Path failed: $output" }
}

function Get-Site([string]$Name) { Get-Website | Where-Object { $_.Name -eq $Name } }

# App folder, settings file and log folder of the intranet site - the demo site uses the same.
function Get-MainSiteInfo {
    $site = Get-Site $SiteName
    if (-not $site) { throw "IIS site '$SiteName' not found - install OfficeBooking first." }
    $appDirectory = [Environment]::ExpandEnvironmentVariables($site.PhysicalPath).TrimEnd('\')
    $settingsFile = (Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Name value `
            -Filter "system.applicationHost/applicationPools/add[@name='$($site.applicationPool)']/environmentVariables/add[@name='$settingsVariable']").Value
    if (-not $settingsFile -or -not (Test-Path $settingsFile)) { throw "App pool '$($site.applicationPool)' has no usable $settingsVariable." }
    $installRoot = Split-Path $appDirectory -Parent
    $logFile = $null
    try { $logFile = (Get-Content -Raw $settingsFile | ConvertFrom-Json).Serilog.WriteTo.File.Args.path } catch { }
    $logs = if ($logFile) { Split-Path $logFile -Parent } else { Join-Path $installRoot 'data\logs' }
    [pscustomobject]@{
        AppDirectory = $appDirectory
        InstallRoot  = $installRoot
        Config       = Split-Path $settingsFile -Parent
        SettingsFile = $settingsFile
        Data         = Join-Path $installRoot 'data'
        DemoLogs     = Join-Path $logs 'demo'
    }
}

# The binding the previous version of this script put on the intranet site (Windows authentication - PT-015).
function Remove-LegacyBinding {
    if (Get-WebBinding -Name $SiteName -Protocol http | Where-Object { $_.bindingInformation -eq $binding }) {
        & $appcmd set site "/site.name:$SiteName" "/-bindings.[protocol='http',bindingInformation='$binding']" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Could not remove the old binding http $binding from $SiteName." }
        Write-Host "Removed the old loopback binding http $binding from '$SiteName' (Windows authentication site)."
    }
}

# Plain HTTP request to the demo site: status code and WWW-Authenticate, no redirects, no keep-alive (T35g).
function Invoke-DemoRequest([string]$Path, [string]$Authorization, [string]$HostHeader) {
    $request = [Net.HttpWebRequest]::Create("http://127.0.0.1:$Port$Path")
    $request.AllowAutoRedirect = $false
    $request.KeepAlive = $false
    $request.Timeout = 30000
    if ($HostHeader) { $request.Host = $HostHeader }
    if ($Authorization) { $request.Headers['Authorization'] = $Authorization }
    try { $response = $request.GetResponse() }
    catch [Net.WebException] { $response = $_.Exception.Response; if (-not $response) { throw } }
    try { [pscustomobject]@{ Status = [int]$response.StatusCode; Challenge = [string]$response.Headers['WWW-Authenticate']; Location = [string]$response.Headers['Location'] } }
    finally { $response.Close() }
}

# A host name the demo login answers on (first configured pattern; '*.x' -> 'selfcheck.x'), or $null.
function Get-DemoProbeHost($info) {
    $file = Join-Path $info.Config 'appsettings.DemoLogin.json'
    if (-not (Test-Path $file)) { return $null }
    try {
        $section = (Get-Content -Raw $file | ConvertFrom-Json).DemoLogin
        if (-not $section.Enabled) { return $null }
        $pattern = @($section.Hosts)[0]
        if ($pattern.StartsWith('*.')) { return 'selfcheck' + $pattern.Substring(1) }
        return $pattern
    }
    catch { return $null }
}

# Self-check: the demo site answers, and never with a Windows authentication challenge (PT-015). Returns the problems.
function Test-DemoSite($info) {
    $problems = @()
    $health = $null
    for ($i = 0; $i -lt 10 -and $health -ne 200; $i++) {
        try { $health = (Invoke-DemoRequest '/health').Status } catch { $health = $null }
        if ($health -ne 200) { Start-Sleep -Seconds 3 }
    }
    if ($health -ne 200) { $problems += "GET /health answered '$health' (see $($info.DemoLogs) and the Application event log)" }

    $hosts = @($null)
    $demoHost = Get-DemoProbeHost $info
    if ($demoHost) { $hosts += $demoHost }
    foreach ($h in $hosts) {
        foreach ($scheme in 'Negotiate', 'NTLM') {
            $r = Invoke-DemoRequest '/' "$scheme $ntlmProbe" $h
            if ($r.Status -eq 401 -or $r.Challenge) { $problems += "Windows authentication handshake answered ($scheme, host $(if ($h) { $h } else { '127.0.0.1' }): $($r.Status) $($r.Challenge))" }
        }
    }
    if ($demoHost) {
        $r = Invoke-DemoRequest '/' $null $demoHost
        if ($r.Status -ne 302 -or $r.Location -notlike '*/templogin*') { $problems += "Demo host $demoHost did not redirect to /templogin ($($r.Status) $($r.Location))" }
    }
    return $problems
}

function Write-SelfCheck($info) {
    $problems = @(Test-DemoSite $info)
    if ($problems.Count -eq 0) { Write-Host "Self-check OK: http://127.0.0.1:$Port health 200, no Windows authentication challenge." -ForegroundColor Green }
    else { $problems | ForEach-Object { Write-Warning $_ } }
    return $problems.Count -eq 0
}

function Set-PoolVariable([string]$Name, [string]$Value) {
    & $appcmd set config -section:system.applicationHost/applicationPools "/-[name='$demoPool'].environmentVariables.[name='$Name']" /commit:apphost 2>&1 | Out-Null
    & $appcmd set config -section:system.applicationHost/applicationPools "/+[name='$demoPool'].environmentVariables.[name='$Name',value='$Value']" /commit:apphost | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Setting $Name on app pool $demoPool failed." }
}

# Folders/files the demo pool reads (or writes: its log folder). Files with their own ACL (no inheritance) are listed.
function Get-DemoAccessList($info) {
    $list = @(
        @{ Path = $info.InstallRoot; Grant = '(RX)' }
        @{ Path = $info.AppDirectory; Grant = '(OI)(CI)RX' }
        @{ Path = $info.Config; Grant = '(OI)(CI)R' }
        @{ Path = $info.Data; Grant = '(RX)' }
        @{ Path = $info.DemoLogs; Grant = '(OI)(CI)M' }
    )
    foreach ($name in (Split-Path $info.SettingsFile -Leaf), 'appsettings.DemoLogin.json', 'appsettings.Email.json') {
        $file = Join-Path $info.Config $name
        if (Test-Path $file) { $list += @{ Path = $file; Grant = 'R' } }
    }
    return $list
}

switch ($Action) {
    'Install' {
        if (-not $CloudflaredExe -or -not (Test-Path $CloudflaredExe)) { throw 'Give -CloudflaredExe (path of a downloaded cloudflared-windows-amd64.exe).' }
        $signature = Get-AuthenticodeSignature $CloudflaredExe
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Cloudflare') {
            throw "cloudflared.exe is not validly signed by Cloudflare (status $($signature.Status))."
        }
        $info = Get-MainSiteInfo
        $demoSite = Get-Site $DemoSiteName
        if ($demoSite -and [Environment]::ExpandEnvironmentVariables($demoSite.PhysicalPath).TrimEnd('\') -ne $info.AppDirectory) {
            throw "IIS site '$DemoSiteName' exists with another physical path ($($demoSite.PhysicalPath)). Refusing to change it."
        }

        # Port must be free on every address (another site's *:<Port> binding would also answer); the old binding on
        # the intranet site is replaced.
        Remove-LegacyBinding
        $other = Get-WebBinding | Where-Object { $_.bindingInformation -match ":${Port}:" -and $_.ItemXPath -notlike "*@name='$DemoSiteName'*" }
        if ($other) { throw "Port $Port is already used by an IIS binding ($($other[0].ItemXPath)) - choose another -Port." }

        # --- Tool folder ---
        New-Item -ItemType Directory -Force $ToolDirectory, $logDirectory | Out-Null
        # Re-run with the tunnel running: the exe is locked - an identical copy is kept, so the tunnel (and its address) survives.
        if (-not (Test-Path $exe) -or (Get-FileHash $exe).Hash -ne (Get-FileHash $CloudflaredExe).Hash) { Copy-Item $CloudflaredExe $exe -Force }
        $administrators = (New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([Security.Principal.NTAccount]).Value
        $system = (New-Object Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([Security.Principal.NTAccount]).Value
        $localService = (New-Object Security.Principal.SecurityIdentifier('S-1-5-19')).Translate([Security.Principal.NTAccount]).Value
        & icacls.exe $ToolDirectory /inheritance:r /grant:r "${administrators}:(OI)(CI)F" "${system}:(OI)(CI)F" "${localService}:(OI)(CI)RX" | Out-Null
        & icacls.exe $logDirectory /grant:r "${localService}:(OI)(CI)M" | Out-Null

        # --- Demo app pool: own process, no Windows authentication, no background jobs ---
        if (-not (Test-Path "IIS:\AppPools\$demoPool")) { New-WebAppPool -Name $demoPool | Out-Null }
        $poolPath = "IIS:\AppPools\$demoPool"
        Set-ItemProperty $poolPath -Name managedRuntimeVersion -Value ''
        Set-ItemProperty $poolPath -Name processModel.identityType -Value ApplicationPoolIdentity
        Set-ItemProperty $poolPath -Name processModel.loadUserProfile -Value $true
        New-Item -ItemType Directory -Force $info.DemoLogs | Out-Null
        Set-PoolVariable $settingsVariable $info.SettingsFile
        Set-PoolVariable 'DemoLogin__DedicatedSite' 'true'
        Set-PoolVariable 'Retention__Enabled' 'false'
        Set-PoolVariable 'ReportMail__Enabled' 'false'
        Set-PoolVariable 'Database__EnsureReferenceData' 'false'
        Set-PoolVariable 'Serilog__WriteTo__File__Args__path' (Join-Path $info.DemoLogs 'officebooking-demo-.log')

        # --- Permissions of the demo pool identity (explicit entries survive Install-OfficeBooking's /grant:r) ---
        foreach ($item in Get-DemoAccessList $info) { Invoke-Icacls $item.Path @('/grant', "${demoIdentity}:$($item.Grant)") }

        # --- Demo site: one loopback binding, anonymous only, custom errors ---
        if (-not $demoSite) {
            New-Website -Name $DemoSiteName -PhysicalPath $info.AppDirectory -ApplicationPool $demoPool -IPAddress '127.0.0.1' -Port $Port | Out-Null
        }
        else {
            Set-ItemProperty "IIS:\Sites\$DemoSiteName" -Name applicationPool -Value $demoPool
        }
        Set-ItemProperty "IIS:\Sites\$DemoSiteName" -Name bindings -Value @{ protocol = 'http'; bindingInformation = $binding }
        Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $DemoSiteName -Filter 'system.webServer/security/authentication/anonymousAuthentication' -Name enabled -Value $true
        foreach ($section in 'windowsAuthentication', 'basicAuthentication', 'digestAuthentication') {
            Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $DemoSiteName -Filter "system.webServer/security/authentication/$section" -Name enabled -Value $false
        }
        Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $DemoSiteName -Filter 'system.webServer/httpErrors' -Name errorMode -Value 'Custom'

        if ((Get-WebAppPoolState -Name $demoPool).Value -ne 'Started') { Start-WebAppPool -Name $demoPool } else { Restart-WebAppPool -Name $demoPool }
        if ((Get-WebsiteState -Name $DemoSiteName).Value -ne 'Started') { Start-Website -Name $DemoSiteName }

        # --- Firewall: cloudflared may only reach the internet, loopback and the DNS servers on port 53 ---
        $dnsServers = @(Get-DnsClientServerAddress -AddressFamily IPv4 | ForEach-Object { $_.ServerAddresses } | Where-Object { $_ } | Sort-Object -Unique)
        # The old rules go only after the new ones exist (a running tunnel is never unfiltered).
        $oldRules = @(Get-NetFirewallRule -Group $ruleGroup -ErrorAction SilentlyContinue)
        New-NetFirewallRule -DisplayName 'OfficeBooking demo tunnel - block private networks' -Group $ruleGroup -Direction Outbound `
            -Program $exe -RemoteAddress (Get-BlockedRemoteAddresses $blockedRanges $dnsServers) -Action Block -Profile Any | Out-Null
        if ($dnsServers.Count -gt 0) {
            foreach ($protocol in 'TCP', 'UDP') {
                New-NetFirewallRule -DisplayName "OfficeBooking demo tunnel - DNS servers: port 53 only ($protocol)" -Group $ruleGroup -Direction Outbound `
                    -Program $exe -RemoteAddress $dnsServers -Protocol $protocol -RemotePort '1-52', '54-65535' -Action Block -Profile Any | Out-Null
            }
            New-NetFirewallRule -DisplayName 'OfficeBooking demo tunnel - DNS servers: no ICMP/other' -Group $ruleGroup -Direction Outbound `
                -Program $exe -RemoteAddress $dnsServers -Protocol ICMPv4 -Action Block -Profile Any | Out-Null
        }
        New-NetFirewallRule -DisplayName 'OfficeBooking demo tunnel - no inbound' -Group $ruleGroup -Direction Inbound `
            -Program $exe -Action Block -Profile Any | Out-Null
        $oldRules | Remove-NetFirewallRule

        # cmd wrapper: fatal start errors (e.g. "429" when Cloudflare rate-limits new quick tunnels) go to stderr only.
        $arguments = "/d /c `"`"$exe`" tunnel --no-autoupdate --metrics 127.0.0.1:$MetricsPort --logfile `"$logDirectory\cloudflared.log`" --url http://127.0.0.1:$Port 2>>`"$logDirectory\cloudflared-stderr.log`"`""
        $existingTask = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if ($existingTask -and @($existingTask.Actions)[0].Arguments -eq $arguments -and $existingTask.Principal.UserId -match 'LOCAL ?SERVICE') {
            Write-Host "Task '$taskName' unchanged$(if ($existingTask.State -eq 'Running') { ' (running - left alone)' })."
        }
        else {
            $taskAction = New-ScheduledTaskAction -Execute "$env:windir\system32\cmd.exe" -Argument $arguments -WorkingDirectory $ToolDirectory
            $taskPrincipal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCALSERVICE' -LogonType ServiceAccount
            $taskSettings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries
            Register-ScheduledTask -TaskName $taskName -Action $taskAction -Principal $taskPrincipal -Settings $taskSettings -Force | Out-Null
        }
        Write-Host "Installed: $exe, site '$DemoSiteName' (pool $demoPool, http $binding, anonymous only), firewall group '$ruleGroup', task '$taskName'."
        if (-not (Write-SelfCheck $info)) { throw 'Self-check failed - do not start the tunnel.' }
    }
    'Start' {
        if (-not (Test-Path $exe)) { throw "$exe is missing - run -Action Install again." }
        if (-not (Get-Site $DemoSiteName)) { throw "IIS site '$DemoSiteName' is missing - run -Action Install again." }
        $info = Get-MainSiteInfo
        if ((Get-WebAppPoolState -Name $demoPool).Value -ne 'Started') { Start-WebAppPool -Name $demoPool }
        if ((Get-WebsiteState -Name $DemoSiteName).Value -ne 'Started') { Start-Website -Name $DemoSiteName }
        if (-not (Write-SelfCheck $info)) { throw 'Self-check failed - tunnel not started.' }
        $running = Get-QuickTunnelHost
        if ($running) { Write-Host "Tunnel already running: https://$running"; return }
        # A task whose process was killed outside the scheduler may still be 'Running' - reset it.
        Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        Start-ScheduledTask -TaskName $taskName
        $hostName = $null
        for ($i = 0; $i -lt 30 -and -not $hostName; $i++) {
            Start-Sleep -Seconds 2
            $hostName = Get-QuickTunnelHost
            if (-not $hostName -and -not (Get-Process cloudflared -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) { if ($i -ge 3) { break } }
        }
        if (-not $hostName) {
            $lastError = Get-Content "$logDirectory\cloudflared-stderr.log" -Tail 1 -ErrorAction SilentlyContinue
            throw "Tunnel did not report an address ($lastError) - see $logDirectory\cloudflared*.log"
        }
        Write-Host "Tunnel running: https://$hostName"
    }
    'Status' {
        $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if (-not $task) { Write-Host 'Not installed.'; return }
        $hostName = Get-QuickTunnelHost
        $legacy = [bool](Get-WebBinding -Name $SiteName -Protocol http | Where-Object { $_.bindingInformation -eq $binding })
        $siteState = if (Get-Site $DemoSiteName) { "$((Get-WebsiteState -Name $DemoSiteName).Value), pool $((Get-WebAppPoolState -Name $demoPool).Value)" } else { 'MISSING' }
        Write-Host "Task: $($task.State); site '$DemoSiteName': $siteState; old binding on '$SiteName': $legacy; address: $(if ($hostName) { "https://$hostName" } else { '(none)' })"
        if ($legacy) { Write-Warning "The intranet site still has the loopback binding http $binding - run -Action Install." }
        if (Get-Site $DemoSiteName) { Write-SelfCheck (Get-MainSiteInfo) | Out-Null }
    }
    'Stop' {
        Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        Get-Process cloudflared -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
        Write-Host 'Tunnel stopped.'
    }
    'Uninstall' {
        Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        Get-Process cloudflared -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
        Get-NetFirewallRule -Group $ruleGroup -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        Remove-LegacyBinding
        if (Get-Site $DemoSiteName) { Remove-Website -Name $DemoSiteName }
        if (Test-Path "IIS:\AppPools\$demoPool") {
            if ((Get-WebAppPoolState -Name $demoPool).Value -ne 'Stopped') { Stop-WebAppPool -Name $demoPool }
            # Permissions first: the pool identity no longer resolves once the pool is gone.
            $info = $null
            try { $info = Get-MainSiteInfo } catch { Write-Warning "Folder permissions of $demoIdentity not removed: $($_.Exception.Message)" }
            if ($info) {
                foreach ($item in Get-DemoAccessList $info) { if (Test-Path $item.Path) { & icacls.exe $item.Path /remove:g $demoIdentity 2>&1 | Out-Null } }
            }
            Remove-WebAppPool -Name $demoPool
        }
        Start-Sleep -Seconds 1
        Remove-Item -Recurse -Force $ToolDirectory -ErrorAction SilentlyContinue
        Write-Host 'Demo tunnel removed (task, firewall rules, demo site + app pool, permissions, tool folder; demo logs kept).'
    }
}
