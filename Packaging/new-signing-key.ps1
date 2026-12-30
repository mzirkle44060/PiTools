<#
.SYNOPSIS
Makes the key that signs releases, so that apt can tell that a package comes from you. Run it once.

.DESCRIPTION
Uses the gpg that comes with Git for Windows. Writes the private key to a file in your Documents folder. Anybody who has
that file can sign packages in your name, so it must never get into the repository, an email or a chat.
#>
$ErrorActionPreference = 'Stop'

$gpg = 'C:\Program Files\Git\usr\bin\gpg.exe'
if (-not (Test-Path $gpg)) {
    $found = Get-Command gpg -ErrorAction SilentlyContinue
    if (-not $found) { throw 'gpg was not found. It comes with Git for Windows: https://git-scm.com' }
    $gpg = $found.Source
}

$address = 'mike.z@z4labs.tech'
$keyFile = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'pitools-signing-key.asc'
if (Test-Path $keyFile) { throw "There is a key already: $keyFile. With a new one, everybody would have to install the new public key." }

# gpg reports what it does as errors, which PowerShell 5 would stop at.
$ErrorActionPreference = 'Continue'

# A keyring of its own, for this key only. In a new keyring in your own folder, gpg wants a helper program (keyboxd) that
# Git for Windows doesn't have.
$folder = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
New-Item -ItemType Directory $folder | Out-Null
Push-Location $folder
try {
    # No password, because GitHub signs with it while nobody is there to enter one.
    "%no-protection`nKey-Type: eddsa`nKey-Curve: ed25519`nKey-Usage: sign`nName-Real: PiTools`nName-Email: $address`nExpire-Date: 0`n%commit`n" |
        Set-Content -Encoding ascii 'settings.txt'
    & $gpg --homedir . --batch --generate-key 'settings.txt'
    if ($LASTEXITCODE -eq 0) { $key = & $gpg --homedir . --batch --armor --export-secret-keys $address }
}
finally {
    # gpg leaves its agent running, which would keep the folder in use.
    $gpgconf = Join-Path (Split-Path $gpg) ([IO.Path]::GetFileName($gpg) -replace '^gpg', 'gpgconf')
    if (Test-Path $gpgconf) { & $gpgconf --homedir . --kill gpg-agent 2>&1 | Out-Null }
    Pop-Location
    Start-Sleep -Milliseconds 500
    Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue
}
if (-not $key) { Write-Error 'The key could not be made. See the errors above.'; exit 1 }
if (Test-Path $folder) { Write-Warning "Delete this folder, it contains the key too: $folder" }
$key | Set-Content -Encoding ascii $keyFile

Write-Host ''
Write-Host "The private key is in $keyFile"
Write-Host 'Now give it to GitHub:'
Write-Host '  1. Open https://github.com/mzirkle44060/PiTools/settings/secrets/actions/new'
Write-Host '  2. Name: APT_SIGNING_KEY'
Write-Host '  3. Secret: everything in that file. Open it with Notepad, select all and copy.'
Write-Host 'Then store the file in your password manager, and delete it from this folder.'
