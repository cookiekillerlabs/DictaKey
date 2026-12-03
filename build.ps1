<#
.SYNOPSIS
    Builds DictaKey as a Native AOT single-file exe.
.DESCRIPTION
    Requires the .NET 10 SDK and the Visual Studio Build Tools with the C++ workload
    (the Native AOT linker). Output goes to %LOCALAPPDATA%\Build\DictaKey\publish (see Directory.Build.props).
#>
param(
    [ValidateSet('Release', 'Debug')]
    [string] $Configuration = 'Release',

    # Optional version override (e.g. from a release tag "v0.1.0" -> "0.1.0").
    [string] $Version
)

$ErrorActionPreference = 'Stop'

# The Native AOT toolchain locates the C++ linker via vswhere.exe, which is not on PATH by default.
$vsInstaller = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
if ((Test-Path $vsInstaller) -and ($env:PATH -notlike "*$vsInstaller*")) {
    $env:PATH = "$vsInstaller;$env:PATH"
}

$publishArgs = @((Join-Path $PSScriptRoot 'src\DictaKey\DictaKey.csproj'), '-c', $Configuration)
if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Invalid version '$Version'" }
    $publishArgs += "-p:Version=$Version"
}

dotnet publish @publishArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Join-Path $env:LOCALAPPDATA "Build\DictaKey\publish\DictaKey\$($Configuration.ToLowerInvariant())_win-x64\DictaKey.exe"
# Copy only the finished exe into the repo's dist\ folder (git-ignored) so it is easy to find.
$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item $exe $dist -Force

Write-Host ""
Write-Host "Built: $exe ($([math]::Round((Get-Item $exe).Length / 1MB, 1)) MB)"
Write-Host "Copied to: $(Join-Path $dist 'DictaKey.exe')"
