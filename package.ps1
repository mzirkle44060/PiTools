<#
.SYNOPSIS
Builds a .deb package that includes the .NET runtime.

.DESCRIPTION
Needs the .NET 10 SDK and access to nuget.org.
Creates dist\pitools_<version>_<architecture>.deb.
The version is set in Directory.Build.props, and the dependencies in Packaging\control.

.PARAMETER Runtime
linux-arm64  64-bit Raspberry Pi OS (default)
linux-arm    32-bit Raspberry Pi OS
linux-x64    64-bit PC

.PARAMETER TestBuild
Marks the package as a test build of the version, such as 1.28.0~test202612301045. The real release then counts as newer,
so it replaces the test build with the next updates.

.EXAMPLE
.\package.ps1

.EXAMPLE
.\package.ps1 -Runtime linux-x64
#>
param(
    [ValidateSet('linux-arm64', 'linux-arm', 'linux-x64')]
    [string]$Runtime = 'linux-arm64',
    [switch]$TestBuild
)

$ErrorActionPreference = 'Stop'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue) -or
    -not (dotnet --list-sdks | Where-Object { [int]($_ -split '\.')[0] -ge 10 })) {
    throw 'The .NET 10 SDK is not installed. Get it from https://dotnet.microsoft.com/download'
}

$architecture = @{ 'linux-arm64' = 'arm64'; 'linux-arm' = 'armhf'; 'linux-x64' = 'amd64' }[$Runtime]

Push-Location $PSScriptRoot
try {
    $version = dotnet msbuild DotnetLinuxUtils/DotnetLinuxUtils.csproj -getProperty:Version
    if ($LASTEXITCODE -ne 0 -or -not $version) { throw 'Could not read the version.' }
    if ($TestBuild) { $version = "$version~test$(Get-Date -Format 'yyyyMMddHHmm')" }

    $publish = "dist/publish-$Runtime"
    if (Test-Path $publish) {
        Remove-Item $publish -Recurse -Force
    }

    $projects = [ordered]@{ 'DotnetLinuxUtils' = $publish; 'DotnetLinuxWeb' = "$publish/web" }
    foreach ($project in $projects.Keys) {
        dotnet publish "$project/$project.csproj" `
            -c Release -r $Runtime --self-contained true `
            -p:PublishSingleFile=true -p:DebugType=embedded `
            "-p:RuntimeLicensesDir=$PSScriptRoot/$publish/licenses" `
            -o $projects[$project]
        if ($LASTEXITCODE -ne 0) { throw "Building $project failed. See the errors above." }
    }

    $package = "pitools_${version}_$architecture.deb"
    dotnet run Packaging/make-deb.cs $publish $version $architecture "dist/$package"
    if ($LASTEXITCODE -ne 0) { throw 'Creating the package failed.' }

    Write-Host "Created $(Resolve-Path "dist/$package")"
    Write-Host ''
    Write-Host 'Copy it to the Linux machine, then run there:'
    Write-Host "  sudo apt install ./$package"
}
finally {
    Pop-Location
}
