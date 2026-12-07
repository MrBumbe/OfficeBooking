# Unit tests for deploy/Get-ReleaseNotes.ps1 (T37, ADR-072) - the changelog check of the release workflow.
#   powershell -NoProfile -Command "Invoke-Pester deploy/tests"

$scriptPath = Join-Path $PSScriptRoot '..\Get-ReleaseNotes.ps1'
. $scriptPath -LoadFunctionsOnly

$ready = @"
# Changelog

## [Unreleased]

### Added

## [1.3.0] - 2026-12-10

### Added

- New thing.

### Fixed

- A fix.

## [1.2.0] - 2026-12-03

- Older.

[Unreleased]: https://example.com/compare/v1.3.0...HEAD
[1.3.0]: https://example.com/compare/v1.2.0...v1.3.0
"@

$pending = @"
## [Unreleased]

### Fixed

- Pending fix.

## [1.2.0] - 2026-12-03

- Older.
"@

Describe 'Get-ReleaseNotes (stable release)' {
    It 'returns the section of the version without the link references' {
        $notes = Get-ReleaseNotes -Version '1.3.0' -Text $ready
        $notes | Should Match '- New thing\.'
        $notes | Should Match '### Fixed'
        $notes | Should Not Match 'Older'
        $notes | Should Not Match 'example\.com'
    }
    It 'refuses a version without a section' {
        { Get-ReleaseNotes -Version '1.4.0' -Text $ready } | Should Throw 'no section'
    }
    It 'refuses a section without a date' {
        { Get-ReleaseNotes -Version '1.3.0' -Text ($ready -replace ' - 2026-12-10', '') } | Should Throw 'no release date'
    }
    It 'refuses a section with headings only' {
        $empty = "## [Unreleased]`n`n## [1.3.0] - 2026-12-10`n`n### Added`n"
        { Get-ReleaseNotes -Version '1.3.0' -Text $empty } | Should Throw 'no entries'
    }
    It 'refuses when [Unreleased] still has entries' {
        $text = $pending -replace '## \[1.2.0\]', "## [1.3.0] - 2026-12-10`n`n- New.`n`n## [1.2.0]"
        { Get-ReleaseNotes -Version '1.3.0' -Text $text } | Should Throw 'Unreleased'
    }
    It 'refuses text that is not a version' {
        { Get-ReleaseNotes -Version 'latest' -Text $ready } | Should Throw 'not X.Y.Z'
    }
}

Describe 'Get-ReleaseNotes (pre-release)' {
    It 'uses the [Unreleased] entries' {
        Get-ReleaseNotes -Version '1.3.0-rc.1' -Text $pending | Should Match 'Pending fix'
    }
    It 'uses its own section when there is one' {
        Get-ReleaseNotes -Version '1.3.0-rc.1' -Text ($ready -replace '\[1\.3\.0\]', '[1.3.0-rc.1]') | Should Match 'New thing'
    }
    It 'does not fail without entries' {
        Get-ReleaseNotes -Version '1.3.0-rc.1' -Text $ready | Should Match 'no changelog entries'
    }
}

Describe 'Repository CHANGELOG.md' {
    It 'has a dated section for every released version' {
        $text = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\CHANGELOG.md'))
        $sections = @(Get-ChangelogSections -Text $text)
        $sections[0].Name | Should Be 'Unreleased'
        foreach ($section in $sections | Select-Object -Skip 1) {
            { Get-ReleaseNotes -Version $section.Name -Text ($text -replace '(?s)## \[Unreleased\].*?(?=## \[\d)', "## [Unreleased]`n`n") } | Should Not Throw
        }
    }
}
