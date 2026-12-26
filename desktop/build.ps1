#requires -Version 5.1
<#
.SYNOPSIS
    Builds the native InputSplit desktop shell and stages a runnable folder.

.DESCRIPTION
    Builds desktop\InputSplit.sln, runs the headless smoke harness against the real
    native helper, publishes the WPF app and copies the helper executable and hook
    DLLs next to it:

        artifacts\desktop\InputSplit.exe
        artifacts\desktop\native\inputsplit-helper.exe
        artifacts\desktop\native\inputsplit-pad.exe
        artifacts\desktop\native\InputSplitHook64.dll
        artifacts\desktop\native\InputSplitHook32.dll

    The native binaries are taken from InputSplit\resources\native, which is produced
    by `npm run build:native` in the InputSplit repository root.

.PARAMETER Configuration
    Build configuration. Defaults to Release.

.PARAMETER SelfContained
    Publish with the .NET runtime bundled (win-x64). The default framework-dependent
    publish needs the .NET 9 Desktop Runtime on the target PC.

.PARAMETER SkipTests
    Skip the smoke harness.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File desktop\build.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File desktop\build.ps1 -SelfContained
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SelfContained,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

$desktopDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoDir = Split-Path -Parent $desktopDir
$artifactDir = Join-Path $repoDir 'artifacts\desktop'
$nativeSource = Join-Path $repoDir 'resources\native'
$nativeFiles = @('inputsplit-helper.exe', 'inputsplit-pad.exe', 'InputSplitHook64.dll', 'InputSplitHook32.dll')

$dotnet = (Get-Command dotnet -ErrorAction Stop).Source

# Builds here should not leave MSBuild node-reuse workers, the MSBuild server or the
# Roslyn compiler server running after the script exits.
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = '1'
$env:UseSharedCompilation = 'false'

Push-Location $desktopDir
try {
    Write-Host "==> Building InputSplit.sln ($Configuration)" -ForegroundColor Cyan
    & $dotnet build InputSplit.sln -c $Configuration --nologo --disable-build-servers
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }

    if (-not $SkipTests) {
        Write-Host '==> Running smoke harness against the native helper' -ForegroundColor Cyan
        & $dotnet run --project 'src\InputSplit.Smoke\InputSplit.Smoke.csproj' -c $Configuration --no-build --nologo --disable-build-servers
        if ($LASTEXITCODE -ne 0) {
            throw "Smoke harness failed with exit code $LASTEXITCODE"
        }
    }

    foreach ($name in $nativeFiles) {
        $source = Join-Path $nativeSource $name
        if (-not (Test-Path -LiteralPath $source)) {
            throw "Missing native artifact: $source. Build the native components first (npm run build:native in the InputSplit repository)."
        }
    }

    if (Test-Path -LiteralPath $artifactDir) {
        Remove-Item -LiteralPath $artifactDir -Recurse -Force
    }

    Write-Host "==> Publishing InputSplit to $artifactDir" -ForegroundColor Cyan
    $publishArgs = @(
        'publish', 'src\InputSplit.App\InputSplit.App.csproj',
        '-c', $Configuration,
        '--nologo',
        '--disable-build-servers',
        '-o', $artifactDir
    )
    if ($SelfContained) {
        $publishArgs += @('-r', 'win-x64', '--self-contained', 'true')
    }
    & $dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    $nativeDest = Join-Path $artifactDir 'native'
    New-Item -ItemType Directory -Path $nativeDest -Force | Out-Null
    foreach ($name in $nativeFiles) {
        Copy-Item -LiteralPath (Join-Path $nativeSource $name) -Destination (Join-Path $nativeDest $name) -Force
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination (Join-Path $artifactDir 'uninstall.ps1') -Force

    $exe = Join-Path $artifactDir 'InputSplit.exe'
    $sizeMb = [Math]::Round(((Get-ChildItem -LiteralPath $artifactDir -Recurse -File | Measure-Object -Property Length -Sum).Sum / 1MB), 1)
    Write-Host ''
    Write-Host "Staged: $exe ($sizeMb MB total)" -ForegroundColor Green
    Write-Host 'Run it, or tell a running copy to show or exit:'
    Write-Host '    InputSplit.exe --hidden   start in the tray'
    Write-Host '    InputSplit.exe            bring the running window to the front'
    Write-Host '    InputSplit.exe --exit     stop isolation, stop the helper and exit'
}
finally {
    Pop-Location
}
