<#
.SYNOPSIS
    Checks CHANGELOG.md for a release and writes the release's section as GitHub release notes (T37, ADR-072).

.DESCRIPTION
    Used by .github/workflows/release.yml before a release is created. For a stable version X.Y.Z the changelog must
    have a section "## [X.Y.Z] - YYYY-MM-DD" with at least one entry, and [Unreleased] must be empty (everything in the
    tagged commit is part of the release). A pre-release (X.Y.Z-rc.1) needs no section of its own: its notes are the
    [Unreleased] entries.

.EXAMPLE
    ./deploy/Get-ReleaseNotes.ps1 -Version 1.3.0 -OutFile artifacts/release-notes.md
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $Path = (Join-Path $PSScriptRoot '..\CHANGELOG.md'),
    [string] $OutFile,
    [switch] $LoadFunctionsOnly
)

$ErrorActionPreference = 'Stop'

function Get-ChangelogSections {
    <# Splits the changelog into its "## " sections: @{ Name; Date; Body } in file order. Text above the first section is skipped. #>
    param([Parameter(Mandatory)][AllowEmptyString()][string] $Text)

    $sections = New-Object System.Collections.Generic.List[object]
    $current = $null
    foreach ($line in ($Text -replace "`r`n", "`n") -split "`n") {
        if ($line -match '^## \[?([^\]\s]+)\]?(?:\s+-\s+(\d{4}-\d{2}-\d{2}))?') {
            $current = [pscustomobject]@{ Name = $Matches[1]; Date = $Matches[2]; Lines = New-Object System.Collections.Generic.List[string] }
            $sections.Add($current)
            continue
        }
        if ($null -eq $current) { continue }
        # Link reference definitions ("[1.2.0]: https://...") belong to the whole file, not to the last section.
        if ($line -match '^\[[^\]]+\]:\s*\S') { continue }
        $current.Lines.Add($line)
    }

    foreach ($section in $sections) {
        [pscustomobject]@{ Name = $section.Name; Date = $section.Date; Body = ($section.Lines -join "`n").Trim() }
    }
}

function Test-ChangelogHasEntries {
    <# True when a section body has a bullet or a paragraph - group headings alone ("### Added") do not count. #>
    param([AllowEmptyString()][string] $Body)
    foreach ($line in $Body -split "`n") {
        $trimmed = $line.Trim()
        if ($trimmed -and -not $trimmed.StartsWith('#')) { return $true }
    }
    return $false
}

function Get-ReleaseNotes {
    <# Returns the release notes for $Version, or throws when the changelog is not ready for that release. #>
    param([Parameter(Mandatory)][string] $Version, [Parameter(Mandatory)][AllowEmptyString()][string] $Text)

    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "'$Version' is not X.Y.Z[-prerelease]." }
    $sections = @(Get-ChangelogSections -Text $Text)
    $unreleased = $sections | Where-Object { $_.Name -eq 'Unreleased' } | Select-Object -First 1
    $release = $sections | Where-Object { $_.Name -eq $Version } | Select-Object -First 1

    if ($Version.Contains('-')) {
        if ($release -and (Test-ChangelogHasEntries $release.Body)) { return $release.Body }
        if ($unreleased -and (Test-ChangelogHasEntries $unreleased.Body)) { return $unreleased.Body }
        return 'Pre-release - no changelog entries yet.'
    }

    if (-not $release) { throw "CHANGELOG.md has no section '## [$Version] - YYYY-MM-DD'. Move the [Unreleased] entries there before tagging." }
    if (-not $release.Date) { throw "CHANGELOG.md section [$Version] has no release date ('## [$Version] - YYYY-MM-DD')." }
    if (-not (Test-ChangelogHasEntries $release.Body)) { throw "CHANGELOG.md section [$Version] has no entries." }
    if ($unreleased -and (Test-ChangelogHasEntries $unreleased.Body)) {
        throw "CHANGELOG.md still has entries under [Unreleased]; they are part of the tagged commit - move them to [$Version]."
    }
    return $release.Body
}

if ($LoadFunctionsOnly) { return }

if (-not $Version) { throw '-Version is required.' }
$notes = Get-ReleaseNotes -Version $Version -Text ([IO.File]::ReadAllText((Resolve-Path $Path)))
if ($OutFile) {
    [IO.File]::WriteAllText([IO.Path]::GetFullPath($OutFile), $notes + "`n")
}
else {
    $notes
}
