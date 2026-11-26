<#
.SYNOPSIS
    Cloudflare quick tunnel (cloudflared) to the OfficeBooking IIS site ONLY, for the external PoC test (ADR-044).

.DESCRIPTION
    -Action Install   copies cloudflared.exe to <ToolDirectory>, adds a loopback-only IIS binding
                      http 127.0.0.1:<Port> to the OfficeBooking site (nothing else on the network can use it),
                      adds outbound firewall rules that block cloudflared from every private/link-local network
                      (it may only talk to the Cloudflare edge on the internet, to 127.0.0.1 and to the server's
                      configured DNS servers on port 53 - cloudflared resolves names itself) and registers a
                      scheduled task that runs cloudflared as NT AUTHORITY\LOCAL SERVICE (no admin rights, no
                      network credentials) - not started automatically.
    -Action Start     starts the task and prints the public https://<random>.trycloudflare.com address.
    -Action Status    prints task state + current public address.
    -Action Stop      stops the tunnel.
    -Action Uninstall stops the tunnel and removes task, firewall rules, binding and tool folder.

    The only ingress is http://127.0.0.1:<Port> (quick tunnels have exactly one origin); no private-network/WARP
    routing, no config file, no account credentials on the server. A quick tunnel gets a new random address on every
    start - the demo login therefore matches '*.trycloudflare.com'.

    Windows PowerShell 5.1, run as administrator. ASCII only. Never touches other IIS sites or their bindings.

.EXAMPLE
    ./DemoTunnel.ps1 -Action Install -CloudflaredExe C:\OfficeBookingStage\cloudflared.exe
    ./DemoTunnel.ps1 -Action Start
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Start', 'Status', 'Stop', 'Uninstall')][string]$Action,
    [string]$CloudflaredExe,
    [string]$SiteName = 'OfficeBooking',
    [ValidateRange(1024, 65535)][int]$Port = 8081,
    [ValidateRange(1024, 65535)][int]$MetricsPort = 20241,
    [string]$ToolDirectory = 'C:\OfficeBookingTunnel'
)

$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run as administrator.' }

$appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
$taskName = 'OfficeBooking demo tunnel'
$ruleGroup = 'OfficeBooking demo tunnel'
$exe = Join-Path $ToolDirectory 'cloudflared.exe'
$logDirectory = Join-Path $ToolDirectory 'logs'
$binding = "127.0.0.1:${Port}:"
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

function Test-SiteBinding {
    $xml = [xml](& $appcmd list site "/site.name:$SiteName" /config /xml)
    $site = $xml.appcmd.SITE.site
    if (-not $site) { throw "IIS site '$SiteName' not found." }
    return @($site.bindings.binding | Where-Object { $_.protocol -eq 'http' -and $_.bindingInformation -eq $binding }).Count -gt 0
}

switch ($Action) {
    'Install' {
        if (-not $CloudflaredExe -or -not (Test-Path $CloudflaredExe)) { throw 'Give -CloudflaredExe (path of a downloaded cloudflared-windows-amd64.exe).' }
        $signature = Get-AuthenticodeSignature $CloudflaredExe
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Cloudflare') {
            throw "cloudflared.exe is not validly signed by Cloudflare (status $($signature.Status))."
        }

        # Port must be free on every address (another site's *:<Port> binding would also answer).
        $other = & $appcmd list site /xml | Select-String -SimpleMatch ":${Port}:"
        if ($other -and -not (Test-SiteBinding)) { throw "Port $Port is already used by an IIS binding - choose another -Port." }

        New-Item -ItemType Directory -Force $ToolDirectory, $logDirectory | Out-Null
        Copy-Item $CloudflaredExe $exe -Force
        $administrators = (New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([Security.Principal.NTAccount]).Value
        $system = (New-Object Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([Security.Principal.NTAccount]).Value
        $localService = (New-Object Security.Principal.SecurityIdentifier('S-1-5-19')).Translate([Security.Principal.NTAccount]).Value
        & icacls.exe $ToolDirectory /inheritance:r /grant:r "${administrators}:(OI)(CI)F" "${system}:(OI)(CI)F" "${localService}:(OI)(CI)RX" | Out-Null
        & icacls.exe $logDirectory /grant:r "${localService}:(OI)(CI)M" | Out-Null

        if (-not (Test-SiteBinding)) {
            & $appcmd set site "/site.name:$SiteName" "/+bindings.[protocol='http',bindingInformation='$binding']" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Could not add binding http $binding to $SiteName." }
        }

        # cloudflared resolves names itself: the configured DNS servers stay reachable on port 53 - and only there.
        $dnsServers = @(Get-DnsClientServerAddress -AddressFamily IPv4 | ForEach-Object { $_.ServerAddresses } | Where-Object { $_ } | Sort-Object -Unique)
        Get-NetFirewallRule -Group $ruleGroup -ErrorAction SilentlyContinue | Remove-NetFirewallRule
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

        # cmd wrapper: fatal start errors (e.g. "429" when Cloudflare rate-limits new quick tunnels) go to stderr only.
        $arguments = "/d /c `"`"$exe`" tunnel --no-autoupdate --metrics 127.0.0.1:$MetricsPort --logfile `"$logDirectory\cloudflared.log`" --url http://127.0.0.1:$Port 2>>`"$logDirectory\cloudflared-stderr.log`"`""
        $taskAction = New-ScheduledTaskAction -Execute "$env:windir\system32\cmd.exe" -Argument $arguments -WorkingDirectory $ToolDirectory
        $taskPrincipal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCALSERVICE' -LogonType ServiceAccount
        $taskSettings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries
        Register-ScheduledTask -TaskName $taskName -Action $taskAction -Principal $taskPrincipal -Settings $taskSettings -Force | Out-Null
        Write-Host "Installed: $exe, binding http $binding on '$SiteName', firewall group '$ruleGroup', task '$taskName' (not started)."
    }
    'Start' {
        if (-not (Test-Path $exe)) { throw "$exe is missing - run -Action Install again." }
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
        Write-Host "Task: $($task.State); binding http ${binding}: $(Test-SiteBinding); address: $(if ($hostName) { "https://$hostName" } else { '(none)' })"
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
        if (Test-SiteBinding) { & $appcmd set site "/site.name:$SiteName" "/-bindings.[protocol='http',bindingInformation='$binding']" | Out-Null }
        Start-Sleep -Seconds 1
        Remove-Item -Recurse -Force $ToolDirectory -ErrorAction SilentlyContinue
        Write-Host 'Demo tunnel removed (task, firewall rules, binding, tool folder).'
    }
}
