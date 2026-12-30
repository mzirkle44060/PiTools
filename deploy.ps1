<#
.SYNOPSIS
Builds the package, copies it to a Linux machine over SSH and installs it there.

.DESCRIPTION
For trying out what you are working on, without a release. Uses your SSH key, and asks for your sudo password if the
machine wants one. The next release replaces this test build, if it has the same version or a later one.
Doesn't install FreeRADIUS. Any other missing dependency is installed.

.PARAMETER Target
The machine to install on, as user@host or a name from your SSH config.

.EXAMPLE
.\deploy.ps1 user@raspberrypi.local
#>
param(
    [Parameter(Mandatory)]
    [string]$Target
)

$ErrorActionPreference = 'Stop'

Push-Location $PSScriptRoot
try {
    # Check the connection before spending time on a build, and find out what to build for.
    $architecture = ssh $Target 'dpkg --print-architecture'
    if ($LASTEXITCODE -ne 0) { throw "Could not connect to $Target, or it is not a Debian-based system." }

    $runtime = @{ 'arm64' = 'linux-arm64'; 'armhf' = 'linux-arm'; 'amd64' = 'linux-x64' }["$architecture".Trim()]
    if (-not $runtime) { throw "$Target has an unsupported architecture: $architecture" }

    if (git status --porcelain) {
        Write-Warning 'There are uncommitted changes. The commit shown by -v will not include them.'
    }

    & ./package.ps1 -Runtime $runtime -TestBuild
    $package = (Get-ChildItem "dist/*_$("$architecture".Trim()).deb" | Sort-Object LastWriteTime | Select-Object -Last 1).Name

    Write-Host "Installing on $Target..."
    scp "dist/$package" "${Target}:"
    if ($LASTEXITCODE -ne 0) { throw 'Copying the package failed.' }

    # Until version 1.25, the package had another name. Removing that one would also turn off the router, the web app and
    # the firewall, so its script for that is replaced by one that does nothing.
    $old = '/var/lib/dpkg/info/dotnet-linux-utils.prerm'
    $keep = "if [ -e $old ]; then printf '#!/bin/sh\n' | sudo tee $old >/dev/null; fi"

    # A new system has no package lists yet, so apt can't find the dependencies without an update.
    # Carry on if the update fails: one broken source shouldn't block an install that doesn't need it.
    # --reinstall: apt otherwise skips a rebuilt package whose version has not changed.
    # --allow-downgrades: a test build of a version that is released already counts as older.
    # -t: lets sudo ask for a password.
    ssh -t $Target "$keep; sudo apt-get update; sudo apt-get install -y --reinstall --allow-downgrades --no-install-recommends ./$package && rm ./$package && wifi -v"
    if ($LASTEXITCODE -ne 0) { throw 'The installation failed. See the errors above.' }

    Write-Host "Deployed to $Target."
}
finally {
    Pop-Location
}
