<#
.SYNOPSIS
    Creates a local demo account for the temporary demo login (ADR-023, ADR-044): random password + PBKDF2 hash.

.DESCRIPTION
    Prints the generated password ONCE (hand it to the tester over a separate channel) and returns the account entry
    for the "DemoLogin:Accounts" list - it contains only the hash, never the password. Collect the entries in a JSON
    array file and pass it to Set-DemoLogin.ps1.

    The SID is fictional (default domain part S-1-5-21-4000000000-4000000000-4000000000) and must be unique per
    account; it is the stable user key in the application, so keep it when you re-create an account's password.

    Runs on Windows PowerShell 5.1 and PowerShell 7. ASCII only (5.1 reads BOM-less files as ANSI).

.EXAMPLE
    $accounts = @(
        ./New-DemoLoginAccount.ps1 -Username demo.user1 -DisplayName 'Demo User 1' -Rid 1001
        ./New-DemoLoginAccount.ps1 -Username demo.siteadmin -DisplayName 'Demo Site Admin' -Rid 1002
    )
    ConvertTo-Json -InputObject @($accounts | Select-Object Username, DisplayName, PasswordHash, Sid) | Set-Content accounts.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9][a-z0-9._-]{1,31}$')][string]$Username,
    [Parameter(Mandatory)][ValidateLength(1, 100)][string]$DisplayName,
    [Parameter(Mandatory)][ValidateRange(1000, 999999)][int]$Rid,
    [ValidatePattern('^S-1-5-21-\d{1,10}-\d{1,10}-\d{1,10}$')][string]$DomainSid = 'S-1-5-21-4000000000-4000000000-4000000000',
    [ValidateRange(16, 64)][int]$PasswordLength = 24,
    [ValidateRange(100000, 10000000)][int]$Iterations = 600000
)

$ErrorActionPreference = 'Stop'

# Unambiguous characters only (no 0/O, 1/l/I) - easy to type from a message.
$alphabet = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $chars = New-Object char[] $PasswordLength
    $buffer = New-Object byte[] 4
    for ($i = 0; $i -lt $PasswordLength; $i++) {
        # Rejection sampling: no modulo bias.
        do {
            $rng.GetBytes($buffer)
            $value = [BitConverter]::ToUInt32($buffer, 0)
        } while ($value -ge ([uint32]::MaxValue - ([uint32]::MaxValue % $alphabet.Length)))
        $chars[$i] = $alphabet[[int]($value % $alphabet.Length)]
    }
    $password = -join $chars

    $salt = New-Object byte[] 16
    $rng.GetBytes($salt)
}
finally {
    $rng.Dispose()
}

$kdf = New-Object Security.Cryptography.Rfc2898DeriveBytes(([Text.Encoding]::UTF8.GetBytes($password)), $salt, $Iterations, [Security.Cryptography.HashAlgorithmName]::SHA256)
try { $hash = $kdf.GetBytes(32) } finally { $kdf.Dispose() }

[pscustomobject]@{
    Username     = $Username
    DisplayName  = $DisplayName
    Password     = $password
    PasswordHash = 'PBKDF2-SHA256$' + $Iterations + '$' + [Convert]::ToBase64String($salt) + '$' + [Convert]::ToBase64String($hash)
    Sid          = "$DomainSid-$Rid"
}
