# Unit tests for the pure helpers of deploy/Update-OfficeBooking.ps1 (ADR-064).
# Windows PowerShell 5.1 with its built-in Pester 3.4 (syntax also works with Pester 4/5):
#   powershell -NoProfile -Command "Invoke-Pester deploy/tests"
# The server flow (IIS, pg_dump, rollback) is verified in the lab (TODO T35d, T35g).

$scriptPath = Join-Path $PSScriptRoot '..\Update-OfficeBooking.ps1'
. $scriptPath -LoadFunctionsOnly

Describe 'ConvertTo-SemVer' {
    It 'parses a release, a pre-release, a leading v and build metadata' {
        (ConvertTo-SemVer '1.4.0').Text | Should Be '1.4.0'
        (ConvertTo-SemVer 'v2.0.1').Major | Should Be 2
        (ConvertTo-SemVer '1.5.0-rc.1').Pre | Should Be 'rc.1'
        (ConvertTo-SemVer '1.5.0-rc.1+abc123').Text | Should Be '1.5.0-rc.1'
        (ConvertTo-SemVer '0.0.0-dev').Text | Should Be '0.0.0-dev'
    }
    It 'rejects text that is not a version' {
        ConvertTo-SemVer '1.4' | Should BeNullOrEmpty
        ConvertTo-SemVer 'latest' | Should BeNullOrEmpty
        ConvertTo-SemVer '' | Should BeNullOrEmpty
    }
}

Describe 'Compare-SemVer' {
    It 'orders numbers numerically, not as text' {
        Compare-SemVer '1.10.0' '1.9.0' | Should Be 1
        Compare-SemVer '1.9.9' '2.0.0' | Should Be -1
        Compare-SemVer '1.4.0' 'v1.4.0' | Should Be 0
    }
    It 'puts a pre-release below its release and orders pre-releases' {
        Compare-SemVer '1.5.0-rc.1' '1.5.0' | Should Be -1
        Compare-SemVer '1.5.0-rc.2' '1.5.0-rc.10' | Should Be -1
        Compare-SemVer '1.5.0-alpha' '1.5.0-alpha.1' | Should Be -1
        Compare-SemVer '1.5.0-beta' '1.5.0-alpha.9' | Should Be 1
        Compare-SemVer '1.5.0-1' '1.5.0-alpha' | Should Be -1
    }
    It 'treats a local dev build and an old installation as older than every release' {
        Compare-SemVer '0.0.1' '0.0.0-dev' | Should Be 1
        Compare-SemVer '1.0.0' '0.0.0' | Should Be 1
    }
    It 'throws for an invalid version' {
        { Compare-SemVer 'x' '1.0.0' } | Should Throw
    }
}

Describe 'ConvertFrom-KeyValueText' {
    It 'reads version.txt with LF or CRLF and lower-cases keys' {
        $kv = ConvertFrom-KeyValueText "version=1.4.0`r`ncommit=abc1234`nBuilt=2026-12-03T07:27:32Z`nrepository=owner/OfficeBooking`n"
        $kv['version'] | Should Be '1.4.0'
        $kv['commit'] | Should Be 'abc1234'
        $kv['built'] | Should Be '2026-12-03T07:27:32Z'
        $kv['repository'] | Should Be 'owner/OfficeBooking'
    }
    It 'returns no version for a package from before versioning' {
        (ConvertFrom-KeyValueText "commit=abc`nbuilt=x")['version'] | Should BeNullOrEmpty
    }
}

Describe 'ConvertFrom-ConnectionString' {
    It 'reads the installer''s connection string incl. a quoted password with ; and doubled quotes' {
        $cs = ConvertFrom-ConnectionString "Host=db01.company.example;Port=5433;Database=officebooking;Username=officebooking_app;Password='a;b''c=d';SSL Mode=VerifyFull;Application Name=OfficeBooking"
        $cs['host'] | Should Be 'db01.company.example'
        $cs['port'] | Should Be '5433'
        $cs['database'] | Should Be 'officebooking'
        $cs['password'] | Should Be "a;b'c=d"
        $cs['sslmode'] | Should Be 'VerifyFull'
        $cs['applicationname'] | Should Be 'OfficeBooking'
    }
    It 'accepts spaces around keys and values and a missing trailing part' {
        $cs = ConvertFrom-ConnectionString ' Host = db ; Database = ob '
        $cs['host'] | Should Be 'db'
        $cs['database'] | Should Be 'ob'
        $cs.ContainsKey('port') | Should Be $false
    }
}

Describe 'SSL mode names' {
    It 'maps Npgsql names to libpq names' {
        ConvertTo-LibpqSslMode 'VerifyFull' | Should Be 'verify-full'
        ConvertTo-LibpqSslMode 'VerifyCA' | Should Be 'verify-ca'
        ConvertTo-LibpqSslMode 'Require' | Should Be 'require'
        ConvertTo-LibpqSslMode 'disable' | Should Be 'disable'
    }
    It 'maps any spelling to the installer''s names' {
        ConvertTo-NpgsqlSslMode 'verify-full' | Should Be 'VerifyFull'
        ConvertTo-NpgsqlSslMode 'VERIFYCA' | Should Be 'VerifyCA'
        ConvertTo-NpgsqlSslMode 'prefer' | Should Be 'Prefer'
    }
    It 'throws for an unknown mode' {
        { ConvertTo-LibpqSslMode 'sometimes' } | Should Throw
        { ConvertTo-NpgsqlSslMode 'sometimes' } | Should Throw
    }
}

Describe 'Get-ExpectedSha256' {
    $hash = 'A' * 64
    It 'reads the sha256sum format written by the release workflow' {
        Get-ExpectedSha256 "$hash  OfficeBooking-1.4.0.zip`n" 'OfficeBooking-1.4.0.zip' | Should Be ('a' * 64)
    }
    It 'accepts the binary marker and a bare hash' {
        Get-ExpectedSha256 "$hash *OfficeBooking-1.4.0.zip" 'OfficeBooking-1.4.0.zip' | Should Be ('a' * 64)
        Get-ExpectedSha256 $hash 'OfficeBooking-1.4.0.zip' | Should Be ('a' * 64)
    }
    It 'refuses a checksum for another file and a malformed file' {
        { Get-ExpectedSha256 "$hash  OfficeBooking-1.3.0.zip" 'OfficeBooking-1.4.0.zip' } | Should Throw
        { Get-ExpectedSha256 'not a hash' 'OfficeBooking-1.4.0.zip' } | Should Throw
    }
}

Describe 'Get-ReleasePackageInfo' {
    function New-Release([string] $Tag, [string[]] $AssetNames) {
        [pscustomobject]@{
            tag_name = $Tag; html_url = "https://github.com/owner/OfficeBooking/releases/tag/$Tag"; prerelease = $false
            assets = @($AssetNames | ForEach-Object { [pscustomobject]@{ name = $_; browser_download_url = "https://github.com/dl/$_" } })
        }
    }
    It 'finds the zip and its checksum for the tag''s version' {
        $info = Get-ReleasePackageInfo (New-Release 'v1.4.0' @('OfficeBooking-1.4.0.zip', 'OfficeBooking-1.4.0.zip.sha256', 'other.txt'))
        $info.Version | Should Be '1.4.0'
        $info.Tag | Should Be 'v1.4.0'
        $info.ZipUrl | Should Be 'https://github.com/dl/OfficeBooking-1.4.0.zip'
        $info.ShaUrl | Should Be 'https://github.com/dl/OfficeBooking-1.4.0.zip.sha256'
    }
    It 'refuses a release without checksum, with a zip of another version, or with a non-version tag' {
        { Get-ReleasePackageInfo (New-Release 'v1.4.0' @('OfficeBooking-1.4.0.zip')) } | Should Throw
        { Get-ReleasePackageInfo (New-Release 'v1.4.0' @('OfficeBooking-1.3.0.zip', 'OfficeBooking-1.3.0.zip.sha256')) } | Should Throw
        { Get-ReleasePackageInfo (New-Release 'nightly' @('OfficeBooking-1.4.0.zip', 'OfficeBooking-1.4.0.zip.sha256')) } | Should Throw
    }
}

Describe 'Get-UnattendedDecision' {
    It 'installs minor and patch releases with the default policy' {
        (Get-UnattendedDecision '1.4.0' '1.4.1' 'MinorAndPatch' $null).Install | Should Be $true
        (Get-UnattendedDecision '1.4.0' '1.5.0' 'MinorAndPatch' $null).Install | Should Be $true
        (Get-UnattendedDecision '1.4.2' '1.10.0' 'MinorAndPatch' $null).Reason | Should BeNullOrEmpty
    }
    It 'never installs a new major version, a pre-release or over an unknown version' {
        $d = Get-UnattendedDecision '1.9.0' '2.0.0' 'MinorAndPatch' $null
        $d.Install | Should Be $false
        $d.Reason | Should Match 'major'
        (Get-UnattendedDecision '1.4.0' '1.5.0-rc.1' 'MinorAndPatch' $null).Reason | Should Match 'pre-release'
        (Get-UnattendedDecision '0.0.0' '1.0.0' 'MinorAndPatch' $null).Reason | Should Match 'unknown'
        (Get-UnattendedDecision '0.0.0-dev' '0.0.1' 'MinorAndPatch' $null).Install | Should Be $false
    }
    It 'follows PatchOnly and CheckOnly' {
        (Get-UnattendedDecision '1.4.0' '1.4.3' 'PatchOnly' $null).Install | Should Be $true
        (Get-UnattendedDecision '1.4.0' '1.5.0' 'PatchOnly' $null).Reason | Should Match 'PatchOnly'
        (Get-UnattendedDecision '1.4.0' '1.4.1' 'CheckOnly' $null).Reason | Should Match 'CheckOnly'
    }
    It 'skips a release whose update was rolled back, but not a newer one' {
        $state = [pscustomobject]@{ result = 'UpToDate'; blockedTarget = '1.5.0'; blockedResult = 'RolledBack' }
        (Get-UnattendedDecision '1.4.0' '1.5.0' 'MinorAndPatch' $state).Reason | Should Match 'rolled back'
        (Get-UnattendedDecision '1.4.0' '1.5.1' 'MinorAndPatch' $state).Install | Should Be $true
    }
    It 'installs nothing after a failed rollback' {
        $state = [pscustomobject]@{ result = 'RollbackFailed'; blockedTarget = '1.5.0'; blockedResult = 'RollbackFailed' }
        (Get-UnattendedDecision '1.4.0' '1.6.0' 'MinorAndPatch' $state).Reason | Should Match 'rollback'
        (Get-UnattendedDecision '1.4.0' '1.6.0' 'MinorAndPatch' $state).Install | Should Be $false
    }
    It 'installs nothing with Off on the server, whatever the app switch says' {
        (Get-UnattendedDecision '1.4.0' '1.4.1' 'Off' $null).Reason | Should Match 'Off'
        (Get-UnattendedDecision '1.4.0' '1.4.1' 'Off' $null $true).Install | Should Be $false
        (Get-UnattendedDecision '1.4.0' '1.4.1' 'CheckOnly' $null $true).Install | Should Be $false
    }
    It 'lets the Global Admin switch pause an install the policy allows, never allow more (T35f)' {
        $d = Get-UnattendedDecision '1.4.0' '1.4.1' 'MinorAndPatch' $null $false
        $d.Install | Should Be $false
        $d.Reason | Should Match 'paused by a Global Admin'
        (Get-UnattendedDecision '1.4.0' '1.4.1' 'MinorAndPatch' $null $true).Install | Should Be $true
        (Get-UnattendedDecision '1.4.0' '1.5.0' 'PatchOnly' $null $true).Reason | Should Match 'PatchOnly'
        (Get-UnattendedDecision '1.9.0' '2.0.0' 'MinorAndPatch' $null $false).Reason | Should Match 'major'
    }
    It 'accepts an old state file without block fields and throws for an unknown policy' {
        (Get-UnattendedDecision '1.4.0' '1.4.1' 'MinorAndPatch' ([pscustomobject]@{ result = 'Updated' })).Install | Should Be $true
        { Get-UnattendedDecision '1.4.0' '1.4.1' 'Always' $null } | Should Throw
    }
}

Describe 'Get-AppSwitchAllows' {
    It 'allows without a row or with true (any case), pauses for anything else (fail closed)' {
        Get-AppSwitchAllows '0|' | Should Be $true
        Get-AppSwitchAllows "1|true`n" | Should Be $true
        Get-AppSwitchAllows '1|True' | Should Be $true
        Get-AppSwitchAllows '1|false' | Should Be $false
        Get-AppSwitchAllows '1|' | Should Be $false
        Get-AppSwitchAllows '1|yes' | Should Be $false
        Get-AppSwitchAllows '' | Should Be $false
        Get-AppSwitchAllows 'garbage' | Should Be $false
    }
    It 'queries the key the app stores (AutomaticUpdateSetting.NormalizedKey)' {
        $script:AppSwitchKey | Should BeExactly 'UPDATES:AUTOMATICINSTALLS'
    }
}

Describe 'New-StateRecord' {
    $time = [datetime]::new(2026, 12, 3, 3, 0, 0, [DateTimeKind]::Utc)
    It 'records a rollback as a block and carries it over later runs' {
        $s1 = New-StateRecord $null 'RolledBack' '1.4.0' '1.5.0' 'health check failed' 'a.log' $time
        $s1['blockedTarget'] | Should Be '1.5.0'
        $s1['blockedResult'] | Should Be 'RolledBack'
        $s1['time'] | Should Be '2026-12-03T03:00:00.0000000Z'
        $s2 = New-StateRecord ([pscustomobject]$s1) 'UpToDate' '1.4.0' '1.4.0' '' 'b.log' $time
        $s2['result'] | Should Be 'UpToDate'
        $s2['blockedTarget'] | Should Be '1.5.0'
    }
    It 'clears the block after a successful update' {
        $prev = [pscustomobject]@{ result = 'RolledBack'; blockedTarget = '1.5.0'; blockedResult = 'RolledBack' }
        $s = New-StateRecord $prev 'Updated' '1.4.0' '1.5.0' '' 'c.log' $time
        $s.Contains('blockedTarget') | Should Be $false
    }
    It 'writes no block fields without a failed update' {
        (New-StateRecord $null 'UpdateAvailable' '1.4.0' '2.0.0' 'major' 'd.log' $time).Contains('blockedTarget') | Should Be $false
    }
    It 'records the newest release seen and carries it over runs that did not ask GitHub' {
        $s1 = New-StateRecord $null 'UpdateAvailable' '1.4.0' '1.5.0' '' 'e.log' $time @{ Version = '1.5.0'; Url = 'https://github.com/o/r/releases/tag/v1.5.0' }
        $s1['latestVersion'] | Should Be '1.5.0'
        $s1['latestCheckedAt'] | Should Be '2026-12-03T03:00:00.0000000Z'
        $s2 = New-StateRecord ([pscustomobject]$s1) 'Failed' '1.4.0' '' 'GitHub unreachable' 'f.log' $time.AddDays(1) $null
        $s2['latestVersion'] | Should Be '1.5.0'
        $s2['latestCheckedAt'] | Should Be '2026-12-03T03:00:00.0000000Z'
        (New-StateRecord $null 'Updated' '1.4.0' '1.4.1' '' 'g.log' $time $null).Contains('latestVersion') | Should Be $false
    }
}

Describe 'New-StatusRecord' {
    $time = [datetime]::new(2026, 12, 3, 3, 5, 0, [DateTimeKind]::Utc)
    It 'reports policy, schedule, last run, newest release and block - and nothing secret' {
        $state = [pscustomobject]@{
            time = '2026-12-03T03:00:00.0000000Z'; result = 'RolledBack'; installedBefore = '1.4.0'; target = '1.5.0'
            message = 'health check failed'; log = 'C:\x\update.log'; blockedTarget = '1.5.0'; blockedResult = 'RolledBack'
            latestVersion = '1.5.0'; latestUrl = 'https://github.com/o/r/releases/tag/v1.5.0'; latestCheckedAt = '2026-12-03T03:00:00.0000000Z'
        }
        $config = [ordered]@{ AutomaticUpdates = 'PatchOnly'; ScheduleTime = '04:15'; MigrationDatabaseUser = 'officebooking'; DatabaseHost = 'db.company.example' }
        $s = New-StatusRecord $state $config '1.4.0' $true $time
        $s.schemaVersion | Should Be 1
        $s.written | Should Be '2026-12-03T03:05:00.0000000Z'
        $s.installedVersion | Should Be '1.4.0'
        $s.automaticUpdates | Should Be 'PatchOnly'
        $s.scheduleTime | Should Be '04:15'
        $s.lastRun.result | Should Be 'RolledBack'
        $s.lastRun.from | Should Be '1.4.0'
        $s.lastRun.target | Should Be '1.5.0'
        $s.latestRelease.version | Should Be '1.5.0'
        $s.blocked.target | Should Be '1.5.0'
        $json = ConvertTo-Json -InputObject $s -Depth 5
        $json | Should Not Match 'officebooking|db\.company'
    }
    It 'has no schedule without a task, defaults the policy and handles a missing state file' {
        $s = New-StatusRecord $null ([ordered]@{ ScheduleTime = '04:15' }) '1.4.0' $false $time
        $s.scheduleTime | Should Be $null
        $s.automaticUpdates | Should Be 'MinorAndPatch'
        $s.lastRun | Should Be $null
        $s.latestRelease | Should Be $null
        $s.blocked | Should Be $null
        (New-StatusRecord $null ([ordered]@{}) '1.4.0' $true $time).scheduleTime | Should Be '03:00'
    }
    It 'reads an old state file without the newer fields' {
        $s = New-StatusRecord ([pscustomobject]@{ result = 'Updated'; time = 't' }) $null '1.4.1' $false $time
        $s.lastRun.result | Should Be 'Updated'
        $s.lastRun.target | Should Be $null
        $s.automaticUpdates | Should Be $null
    }
}

Describe 'Save-StatusFile' {
    $root = Join-Path $TestDrive 'Installed'
    New-Item -ItemType Directory -Force (Join-Path $root 'config'), (Join-Path $root 'updater'), (Join-Path $root 'app') | Out-Null
    Set-Content (Join-Path $root 'app\version.txt') "version=1.4.0`ncommit=abc`n"
    Set-Content (Join-Path $root 'updater\updater.json') '{ "SiteName": "OfficeBooking", "AutomaticUpdates": "MinorAndPatch", "ScheduleTime": "03:30" }'
    Set-Content (Join-Path $root 'updater\state.json') '{ "time": "2026-12-03T03:00:00Z", "result": "UpToDate", "installedBefore": "1.4.0", "target": "1.4.0", "message": "", "log": "x.log" }'
    Mock Get-UpdaterTask { [pscustomobject]@{ TaskName = 'Updater (OfficeBooking)' } }

    It 'writes config\update-status.json that the app can parse, without a leftover temporary file' {
        $paths = Get-UpdaterPaths $root
        Save-StatusFile $paths
        Test-Path "$($paths.StatusFile).tmp" | Should Be $false
        $status = Get-Content -Raw $paths.StatusFile | ConvertFrom-Json
        $status.schemaVersion | Should Be 1
        $status.installedVersion | Should Be '1.4.0'
        $status.scheduleTime | Should Be '03:30'
        $status.lastRun.result | Should Be 'UpToDate'
        Save-StatusFile $paths   # replaces the existing file
        (Get-Content -Raw $paths.StatusFile | ConvertFrom-Json).lastRun.result | Should Be 'UpToDate'
    }
    It 'does nothing without a config folder and never throws' {
        $paths = Get-UpdaterPaths (Join-Path $TestDrive 'NotInstalled')
        { Save-StatusFile $paths } | Should Not Throw
        Test-Path $paths.StatusFile | Should Be $false
    }
}

Describe 'Get-ScheduledTaskArguments' {
    It 'runs the updater copy unattended with quoted paths' {
        Get-ScheduledTaskArguments 'C:\inetpub\Office Booking\updater\Update-OfficeBooking.ps1' 'C:\inetpub\Office Booking' |
            Should Be '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "C:\inetpub\Office Booking\updater\Update-OfficeBooking.ps1" -Unattended -InstallRoot "C:\inetpub\Office Booking"'
    }
    It 'refuses paths that would break the quoting' {
        { Get-ScheduledTaskArguments 'C:\x".ps1' 'C:\x' } | Should Throw
        { Get-ScheduledTaskArguments 'C:\x\u.ps1' 'C:\x\' } | Should Throw
    }
}

Describe 'Invoke-RegisterSchedule' {
    $root = Join-Path $TestDrive 'OfficeBooking'
    New-Item -ItemType Directory -Force (Join-Path $root 'updater') | Out-Null
    Set-Content (Join-Path $root 'updater\migration.secret') 'x'
    Set-Content (Join-Path $root 'updater\updater.json') '{ "SiteName": "OfficeBooking", "HostName": "booking.company.example", "Port": 443 }'
    Mock Assert-Administrator { }
    Mock Write-UpdaterEvent { }
    Mock Copy-Item { }
    Mock Register-ScheduledTask { $script:registered = @{ Path = $TaskPath; Name = $TaskName; Action = $Action; Trigger = $Trigger; Principal = $Principal; Settings = $Settings } }

    It 'registers a daily SYSTEM task that runs the updater unattended and stores time and policy' {
        $InstallRoot = $root; $At = '04:15'; $AutomaticUpdates = 'PatchOnly'
        Invoke-RegisterSchedule
        $script:registered.Path | Should Be '\OfficeBooking\'
        $script:registered.Name | Should Be 'Updater (OfficeBooking)'
        $script:registered.Action.Execute | Should Match 'WindowsPowerShell\\v1\.0\\powershell\.exe$'
        $script:registered.Action.Arguments | Should Match ([regex]::Escape("-File ""$root\updater\Update-OfficeBooking.ps1"" -Unattended -InstallRoot ""$root"""))
        $script:registered.Principal.UserId | Should Match 'S-1-5-18|SYSTEM'
        $script:registered.Principal.RunLevel | Should Be 'Highest'
        ([datetime]$script:registered.Trigger.StartBoundary).ToString('HH:mm') | Should Be '04:15'
        $script:registered.Trigger.DaysInterval | Should Be 1
        $script:registered.Settings.MultipleInstances | Should Be 'IgnoreNew'
        $script:registered.Settings.StartWhenAvailable | Should Be $false
        $config = Get-Content -Raw (Join-Path $root 'updater\updater.json') | ConvertFrom-Json
        $config.ScheduleTime | Should Be '04:15'
        $config.AutomaticUpdates | Should Be 'PatchOnly'
    }
    It 'keeps the stored time and policy when none is given' {
        $InstallRoot = $root; $At = ''; $AutomaticUpdates = ''
        Invoke-RegisterSchedule
        ([datetime]$script:registered.Trigger.StartBoundary).ToString('HH:mm') | Should Be '04:15'
        (Get-Content -Raw (Join-Path $root 'updater\updater.json') | ConvertFrom-Json).AutomaticUpdates | Should Be 'PatchOnly'
    }
    It 'refuses an updater that is not configured' {
        $InstallRoot = Join-Path $TestDrive 'Missing'; $At = ''; $AutomaticUpdates = ''
        { Invoke-RegisterSchedule } | Should Throw 'not configured'
    }
}

Describe 'Test-AppShutdownReported' {
    $now = Get-Date
    function New-AncmEvent([string] $Site, [int] $AgeSeconds) {
        [pscustomobject]@{ Message = "Application 'MACHINE/WEBROOT/APPHOST/$Site' has shutdown."; TimeCreated = $now.AddSeconds(-$AgeSeconds) }
    }
    It 'finds the module''s shutdown event of the site''s root app once it is a few seconds old' {
        Mock Get-WinEvent { New-AncmEvent 'OFFICEBOOKING' 5 }
        Test-AppShutdownReported 'OfficeBooking' $now.AddMinutes(-1) | Should Be $true
    }
    It 'ignores other sites, child apps and an event that has just been written' {
        Mock Get-WinEvent { New-AncmEvent 'OFFICEBOOKINGTEST' 5; New-AncmEvent 'OFFICEBOOKING/child' 5; New-AncmEvent 'OFFICEBOOKING' 0 }
        Test-AppShutdownReported 'OfficeBooking' $now.AddMinutes(-1) | Should Be $false
    }
    It 'is false without events' {
        Mock Get-WinEvent { }
        Test-AppShutdownReported 'OfficeBooking' $now | Should Be $false
    }
}

Describe 'Stop-AppPoolAndWait' {
    # WebAdministration is not needed here: stubs that the mocks replace.
    foreach ($name in 'Get-WebAppPoolState', 'Stop-WebAppPool') {
        if (-not (Get-Command $name -ErrorAction SilentlyContinue)) { Set-Item "function:global:$name" { param($Name) } }
    }
    Mock Stop-WebAppPool { }
    Mock Get-Item { [pscustomobject]@{ processModel = [pscustomobject]@{ shutdownTimeLimit = [timespan]::FromSeconds(90) } } } -ParameterFilter { $Path -like 'IIS:*' }
    Mock Get-PoolWorkerProcessId { 4242 }   # one id: unrolled to a scalar like the real function
    Mock Get-Process { [pscustomobject]@{ Id = 4242 } } -ParameterFilter { $Id -eq 4242 }
    Mock Stop-Process { $script:stopped = $true }
    Mock Start-Sleep { }

    It 'ends the lingering worker process once the app has reported its shutdown (T35g)' {
        $script:polls = 0; $script:stopped = $false
        Mock Get-WebAppPoolState { $script:polls++; [pscustomobject]@{ Value = $(if ($script:stopped -or $script:polls -gt 50) { 'Stopped' } elseif ($script:polls -eq 1) { 'Started' } else { 'Stopping' }) } }
        Mock Test-AppShutdownReported { $true }
        Stop-AppPoolAndWait 'OfficeBooking' 'OfficeBooking'
        Assert-MockCalled Stop-Process -Times 1 -ParameterFilter { $Id -eq 4242 }
        $script:polls | Should BeLessThan 5
    }
    It 'waits without ending anything while the app has not reported its shutdown' {
        $script:polls = 0; $script:stopped = $false
        Mock Get-WebAppPoolState { $script:polls++; [pscustomobject]@{ Value = $(if ($script:polls -gt 6) { 'Stopped' } elseif ($script:polls -eq 1) { 'Started' } else { 'Stopping' }) } }
        Mock Test-AppShutdownReported { $false }
        Stop-AppPoolAndWait 'OfficeBooking' 'OfficeBooking'
        Assert-MockCalled Stop-Process -Times 0 -Scope It
    }
    It 'does nothing for a stopped pool' {
        Mock Get-WebAppPoolState { [pscustomobject]@{ Value = 'Stopped' } }
        Stop-AppPoolAndWait 'OfficeBooking' 'OfficeBooking'
        Assert-MockCalled Stop-WebAppPool -Times 0 -Scope It
    }
}

Describe 'Copy-Mirror' {
    It 'copies files with equal size and time but other content, and removes extra files (lab finding T35d)' {
        $src = Join-Path $TestDrive 'src'; $dst = Join-Path $TestDrive 'dst'
        [void][IO.Directory]::CreateDirectory($src); [void][IO.Directory]::CreateDirectory($dst)
        $time = Get-Date '2026-12-03T10:46:50'
        [IO.File]::WriteAllText((Join-Path $src 'version.txt'), 'version=1.0.1')
        [IO.File]::WriteAllText((Join-Path $dst 'version.txt'), 'version=1.0.0')
        [IO.File]::WriteAllText((Join-Path $dst 'stale.dll'), 'old')
        foreach ($f in (Join-Path $src 'version.txt'), (Join-Path $dst 'version.txt')) { [IO.File]::SetLastWriteTime($f, $time) }
        Copy-Mirror $src $dst 'test'
        Get-Content (Join-Path $dst 'version.txt') | Should Be 'version=1.0.1'
        Test-Path (Join-Path $dst 'stale.dll') | Should Be $false
    }
}

Describe 'ConvertTo-PemBundle' {
    It 'writes each certificate as a PEM block with 64-character lines' {
        $certs = @(Get-ChildItem Cert:\LocalMachine\Root | Select-Object -First 2)
        $pem = ConvertTo-PemBundle $certs
        ([regex]::Matches($pem, '-----BEGIN CERTIFICATE-----')).Count | Should Be $certs.Count
        ([regex]::Matches($pem, '-----END CERTIFICATE-----')).Count | Should Be $certs.Count
        $longest = ($pem -split "`n" | Where-Object { $_ -notlike '-----*' } | Measure-Object -Property Length -Maximum).Maximum
        $longest | Should Be 64
        $first = [regex]::Match($pem, '(?s)-----BEGIN CERTIFICATE-----\n(.+?)-----END').Groups[1].Value -replace '\s', ''
        [Convert]::ToBase64String($certs[0].RawData) | Should Be $first
    }
}

Describe 'Machine secret (DPAPI)' {
    It 'round-trips a password and does not store it readable' {
        $plain = "p@ss;w'ord-" + [guid]::NewGuid()
        $protected = Protect-MachineSecret (ConvertTo-SecureString $plain -AsPlainText -Force)
        $protected | Should Not Match ([regex]::Escape($plain))
        [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($protected)) | Should Not Match ([regex]::Escape($plain))
        ConvertTo-PlainText (Unprotect-MachineSecret $protected) | Should Be $plain
    }
    It 'fails for a tampered secret' {
        $protected = Protect-MachineSecret (ConvertTo-SecureString 'secret' -AsPlainText -Force)
        $bytes = [Convert]::FromBase64String($protected)
        $bytes[$bytes.Length - 1] = $bytes[$bytes.Length - 1] -bxor 0xFF
        { Unprotect-MachineSecret ([Convert]::ToBase64String($bytes)) } | Should Throw
    }
}

Describe 'Invoke-Native' {
    It 'does not stop on stderr output (PostgreSQL notices) and returns all lines' {
        $out = Invoke-Native "$env:windir\System32\cmd.exe" @('/c', 'echo out & echo notice 1>&2 & exit 0')
        ($out -join '|') | Should Match 'out'
        ($out -join '|') | Should Match 'notice'
    }
    It 'throws with the exit code and the last lines on failure' {
        { Invoke-Native "$env:windir\System32\cmd.exe" @('/c', 'echo boom 1>&2 & exit 3') } | Should Throw 'cmd.exe failed (3): boom'
    }
    It 'returns the output on failure with -AllowFailure' {
        Invoke-Native "$env:windir\System32\cmd.exe" @('/c', 'echo x & exit 1') -AllowFailure | Should Be 'x '
    }
}

Describe 'Invoke-Pg' {
    $paths = [pscustomobject]@{ RootCerts = Join-Path $TestDrive 'roots.pem' }
    function New-Db([string] $SslMode) {
        [pscustomobject]@{
            Bin = 'C:\pg\bin'; Password = (ConvertTo-SecureString "pw'with;chars" -AsPlainText -Force)
            Env = [ordered]@{ PGHOST = 'db01.company.example'; PGPORT = '5432'; PGDATABASE = 'officebooking'; PGUSER = 'officebooking'; PGSSLMODE = $SslMode }
        }
    }

    It 'passes the connection and the password through the environment only while the tool runs' {
        $env:PGPASSWORD = 'outer'
        Mock Invoke-Native {
            $script:seen = @{ File = $FilePath; Args = $Arguments; Host = $env:PGHOST; Password = $env:PGPASSWORD; Root = $env:PGSSLROOTCERT }
            return 'ok'
        }
        Invoke-Pg (New-Db 'require') 'psql.exe' @('-c', 'select 1') $paths | Should Be 'ok'
        $script:seen.File | Should Be 'C:\pg\bin\psql.exe'
        ($script:seen.Args -join ' ') | Should Be '-c select 1'
        $script:seen.Host | Should Be 'db01.company.example'
        $script:seen.Password | Should Be "pw'with;chars"
        $script:seen.Root | Should BeNullOrEmpty
        $env:PGPASSWORD | Should Be 'outer'
        $env:PGHOST | Should BeNullOrEmpty
        Remove-Item Env:\PGPASSWORD
    }
    It 'writes the trusted roots for verify-full and restores the environment after a failure' {
        Mock Invoke-Native { $script:root = $env:PGSSLROOTCERT; throw 'connection refused' }
        { Invoke-Pg (New-Db 'verify-full') 'psql.exe' @('-c', 'select 1') $paths } | Should Throw 'connection refused'
        $script:root | Should Be $paths.RootCerts
        (Get-Content -Raw $paths.RootCerts) | Should Match 'BEGIN CERTIFICATE'
        $env:PGPASSWORD | Should BeNullOrEmpty
        $env:PGSSLROOTCERT | Should BeNullOrEmpty
    }
}

Describe 'Get-SiblingSite' {
    # WebAdministration is not needed here: a stub that the mock replaces.
    if (-not (Get-Command Get-Website -ErrorAction SilentlyContinue)) { Set-Item 'function:global:Get-Website' { } }
    Mock Get-Website {
        [pscustomobject]@{ Name = 'OfficeBooking'; PhysicalPath = 'C:\inetpub\OfficeBooking\app'; applicationPool = 'OfficeBooking' }
        [pscustomobject]@{ Name = 'OfficeBooking-Demo'; PhysicalPath = 'C:\inetpub\OfficeBooking\APP\'; applicationPool = 'OfficeBooking-Demo' }
        [pscustomobject]@{ Name = 'ViaVariable'; PhysicalPath = '%SystemDrive%\inetpub\OfficeBooking\app'; applicationPool = 'X' }
        [pscustomobject]@{ Name = 'OtherApp'; PhysicalPath = 'C:\inetpub\OfficeBooking\app2'; applicationPool = 'Other' }
        [pscustomobject]@{ Name = 'Default Web Site'; PhysicalPath = '%SystemDrive%\inetpub\wwwroot'; applicationPool = 'DefaultAppPool' }
    }
    It 'finds the other sites on the same app folder (case, trailing backslash, environment variables) - the demo site (T36h)' {
        $expected = @('OfficeBooking-Demo')
        if ($env:SystemDrive -eq 'C:') { $expected += 'ViaVariable' }
        (@(Get-SiblingSite 'OfficeBooking' 'C:\inetpub\OfficeBooking\app\') | ForEach-Object { $_.Name }) -join ',' | Should Be ($expected -join ',')
    }
    It 'never returns the site itself or sites on other folders' {
        @(Get-SiblingSite 'OfficeBooking' 'C:\inetpub\Elsewhere\app').Count | Should Be 0
    }
}
