<#
.SYNOPSIS
    Large fictional data set for the scale & performance check (T25, docs/PERFORMANCE.md).

.DESCRIPTION
    Uses a SEPARATE database (default "officebooking_perf") in the local dev PostgreSQL container
    (scripts/dev-db.ps1) - the dev database is never touched.

    reset   Drop and recreate the perf database, apply all migrations (dotnet ef) and run
            scripts/perf/seed-large.sql (5 sites, 2,000 desks, 5,000 users, ~1 year of bookings,
            audit rows and 1,000,000 system log rows). Takes a few minutes.
    drop    Drop the perf database.
    env     Print the environment variables that point "dotnet run" at the perf database
            (connection string, no dev seed, generated fake directory accounts).
    psql    Open psql on the perf database.

.EXAMPLE
    ./scripts/perf-db.ps1 reset
    ./scripts/perf-db.ps1 env | Invoke-Expression; dotnet run --project src/OfficeBooking.Web
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('reset', 'drop', 'env', 'psql')]
    [string]$Command = 'reset',

    [string]$Database = 'officebooking_perf'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot  = Split-Path -Parent $PSScriptRoot
$envFile   = Join-Path $repoRoot '.local/dev.env'
$seedFile  = Join-Path $PSScriptRoot 'perf/seed-large.sql'
$container = 'officebooking-dev-db'

if ($Database -notmatch '^[a-z_][a-z0-9_]*$' -or $Database -notmatch 'perf') {
    throw "Database name '$Database' must be a plain lower-case identifier containing 'perf'."
}

if (-not (Test-Path $envFile)) { throw "$envFile not found. Run './scripts/dev-db.ps1 up' first." }
$v = @{}
foreach ($line in Get-Content $envFile) {
    if ($line -match '^\s*#' -or $line -notmatch '=') { continue }
    $key, $value = $line -split '=', 2
    $v[$key.Trim()] = $value.Trim()
}
if ($Database -eq $v.OB_DB_NAME) { throw 'Refusing to use the dev database.' }

$connectionString = "Host=127.0.0.1;Port=$($v.OB_DB_PORT);Database=$Database;Username=$($v.OB_DB_USER);Password=$($v.OB_DB_PASSWORD)"

function Invoke-Psql {
    param([string]$TargetDatabase, [Parameter(ValueFromRemainingArguments)][string[]]$Arguments)
    & docker exec -i $container psql -U $v.OB_DB_USER -d $TargetDatabase -v ON_ERROR_STOP=1 @Arguments
    if ($LASTEXITCODE -ne 0) { throw "psql failed (exit $LASTEXITCODE)." }
}

switch ($Command) {
    'reset' {
        Invoke-Psql $v.OB_DB_NAME -c "DROP DATABASE IF EXISTS $Database WITH (FORCE);" -c "CREATE DATABASE $Database;"
        Push-Location $repoRoot
        try {
            & dotnet tool restore | Out-Null
            & dotnet ef database update -p src/OfficeBooking.Migrations.PostgreSql -s src/OfficeBooking.Web --connection $connectionString
            if ($LASTEXITCODE -ne 0) { throw 'dotnet ef database update failed.' }
        }
        finally { Pop-Location }

        Get-Content $seedFile -Raw | & docker exec -i $container psql -U $v.OB_DB_USER -d $Database -v ON_ERROR_STOP=1
        if ($LASTEXITCODE -ne 0) { throw 'Seeding failed.' }

        # Log statements slower than 100 ms to the container log (docker logs officebooking-dev-db).
        Invoke-Psql $v.OB_DB_NAME -c "ALTER DATABASE $Database SET log_min_duration_statement = 100;"
        Write-Host "Perf database '$Database' is ready. Point the app at it: ./scripts/perf-db.ps1 env | Invoke-Expression"
    }
    'drop' {
        Invoke-Psql $v.OB_DB_NAME -c "DROP DATABASE IF EXISTS $Database WITH (FORCE);"
    }
    'env' {
        "`$env:ConnectionStrings__OfficeBooking = '$connectionString'"
        "`$env:Database__SeedDevData = 'false'"
        "`$env:Database__MigrateAtStartup = 'false'"
        "`$env:Directory__Provider = 'Fake'"
        "`$env:Directory__FakeGeneratedUsers = '5000'"
        "`$env:DevImpersonation__DefaultUser = 'DOMAIN\perf.user0001'"
    }
    'psql' {
        & docker exec -it $container psql -U $v.OB_DB_USER -d $Database
    }
}
