<#
.SYNOPSIS
    Times the main pages against the perf database (T25, docs/PERFORMANCE.md).

.DESCRIPTION
    The app must run against the perf database with DevImpersonation (Development):
        ./scripts/perf-db.ps1 env | Invoke-Expression
        dotnet run -c Release --project src/OfficeBooking.Web
    Each page is requested once to warm up, then -Runs times as the given perf user (X-Dev-Impersonate header).
    Prints min / median / max server round trip in ms, the HTTP status and the response size.

.EXAMPLE
    ./scripts/perf/measure.ps1
    ./scripts/perf/measure.ps1 -Filter dashboard -Runs 10
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://localhost:5094',
    [string]$Database = 'officebooking_perf',
    [int]$Runs = 5,
    [string]$Filter = '',
    [string]$CsvPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$envFile = Join-Path $repoRoot '.local/dev.env'
$dbUser = ((Get-Content $envFile | Where-Object { $_ -match '^OB_DB_USER=' }) -split '=', 2)[1].Trim()

function Get-Scalar([string]$sql) {
    $value = & docker exec officebooking-dev-db psql -U $dbUser -d $Database -At -c $sql
    if ($LASTEXITCODE -ne 0 -or -not $value) { throw "Query failed: $sql" }
    ($value | Select-Object -First 1).Trim()
}

$site1 = Get-Scalar "select id from sites where code = 'PERF1'"
$floor1 = Get-Scalar "select f.id from floors f join buildings b on b.id = f.building_id where b.site_id = '$site1' order by b.sort_order, f.sort_order limit 1"
$bigTeam = Get-Scalar "select id from teams where name = 'Everyone'"
$siteTz = Get-Scalar "select time_zone_id from sites where id = '$site1'"
$today = Get-Scalar "select (now() at time zone '$siteTz')::date"
$yearAgo = Get-Scalar "select ((now() at time zone '$siteTz')::date - 365)"
$lastMonth = Get-Scalar "select to_char(date_trunc('month', now() at time zone '$siteTz') - interval '1 month', 'YYYY-MM')"

$scenarios = @(
    @('home (default floor)',            'perf.user0001',         '/'),
    @('home (floor, today)',             'perf.user0001',         "/?site=$site1&floor=$floor1&date=$today"),
    @('home as group manager (5k team)', 'perf.groupmanager.p1',  "/?site=$site1&floor=$floor1&date=$today"),
    @('occupancy',                       'perf.user0001',         "/Occupancy?site=$site1&floor=$floor1&date=$today"),
    @('my bookings upcoming',            'perf.user0001',         '/MyBookings'),
    @('my bookings history',             'perf.user0001',         '/MyBookings?tab=history'),
    @('my bookings history p5',          'perf.user0001',         '/MyBookings?tab=history&p=5'),
    @('colleagues "perf user 1"',        'perf.user0001',         '/Colleagues?q=perf+user+1'),
    @('admin start',                     'perf.globaladmin',      '/Admin'),
    @('site bookings (7 days)',          'perf.siteadmin.p1',     "/Admin/Bookings?site=$site1"),
    @('site bookings (366 days)',        'perf.siteadmin.p1',     "/Admin/Bookings?site=$site1&from=$yearAgo&to=$today"),
    @('site bookings (366 d, last page)','perf.siteadmin.p1',     "/Admin/Bookings?site=$site1&from=$yearAgo&to=$today&p=100000"),
    @('site bookings (366 d, q=)',       'perf.siteadmin.p1',     "/Admin/Bookings?site=$site1&from=$yearAgo&to=$today&q=user+01"),
    @('people (Domain Users grant)',     'perf.siteadmin.p1',     "/Admin/Bookings/People?site=$site1"),
    @('people (last page)',              'perf.siteadmin.p1',     "/Admin/Bookings/People?site=$site1&p=1000"),
    @('dashboard (all sites, 30 d)',     'perf.globaladmin',      '/Admin/Dashboard'),
    @('dashboard (1 site, 366 d)',       'perf.globaladmin',      "/Admin/Dashboard?site=$site1&from=$yearAgo&to=$today"),
    @('dashboard (all sites, 366 d)',    'perf.globaladmin',      "/Admin/Dashboard?from=$yearAgo&to=$today"),
    @('attendance (site, month)',        'perf.siteadmin.p1',     "/Admin/Attendance?site=$site1"),
    @('attendance (site, 366 d)',        'perf.siteadmin.p1',     "/Admin/Attendance?site=$site1&from=$yearAgo&to=$today"),
    @('attendance (group manager)',      'perf.groupmanager.p1',  "/Admin/Attendance?site=$site1"),
    @('report view (last month)',        'perf.siteadmin.p1',     "/Admin/Reports/View?site=$site1&month=$lastMonth"),
    @('teams (site)',                    'perf.siteadmin.p1',     "/Admin/Teams?site=$site1"),
    @('team details (Domain Users)',     'perf.siteadmin.p1',     "/Admin/Teams/$bigTeam"),
    @('users',                           'perf.globaladmin',      '/Admin/Users'),
    @('users q=perf',                    'perf.globaladmin',      '/Admin/Users?q=perf'),
    @('users last page',                 'perf.globaladmin',      '/Admin/Users?p=1000'),
    @('audit',                           'perf.globaladmin',      '/Admin/Audit'),
    @('audit page 1000',                 'perf.globaladmin',      '/Admin/Audit?p=1000'),
    @('audit user filter',               'perf.globaladmin',      '/Admin/Audit?user=perf.user0001'),
    @('logs',                            'perf.globaladmin',      '/Admin/Logs'),
    @('logs page 1000',                  'perf.globaladmin',      '/Admin/Logs?p=1000'),
    @('logs text q=rejected',            'perf.globaladmin',      '/Admin/Logs?q=rejected'),
    @('logs level Error',                'perf.globaladmin',      '/Admin/Logs?level=Error')
)

$results = foreach ($s in $scenarios) {
    $name, $user, $path = $s
    if ($Filter -and $name -notlike "*$Filter*") { continue }
    $url = $BaseUrl + $path
    $times = @()
    $status = ''
    $size = 0
    for ($i = 0; $i -le $Runs; $i++) {
        $out = & curl.exe -s -o NUL -H "X-Dev-Impersonate: DOMAIN\$user" -w '%{http_code} %{time_total} %{size_download}' $url
        $status, $seconds, $size = $out -split ' '
        if ($i -gt 0) { $times += [math]::Round([double]::Parse($seconds, [cultureinfo]::InvariantCulture) * 1000) }
    }
    $sorted = $times | Sort-Object
    [pscustomobject]@{
        Page   = $name
        Status = $status
        MinMs  = $sorted[0]
        MedMs  = $sorted[[int][math]::Floor($sorted.Count / 2)]
        MaxMs  = $sorted[-1]
        KB     = [math]::Round([double]$size / 1024)
    }
}

$results | Format-Table -AutoSize
if ($CsvPath) { $results | Export-Csv -Path $CsvPath -NoTypeInformation -Encoding utf8NoBOM }
