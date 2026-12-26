#requires -Version 5.1
<#
.SYNOPSIS
    Builds the native InputSplit desktop shell and stages a runnable folder.

.DESCRIPTION
    Builds desktop\InputSplit.sln, runs the headless smoke harness against the real
    native helper, publishes one self-contained single-file WPF executable with the
    helper, pad CLI and hook DLLs embedded as resources, and stages the release files:

        artifacts\desktop\InputSplit.exe
        artifacts\desktop\install.ps1, install.cmd, uninstall.ps1
        artifacts\desktop\product.json

    The native binaries that get embedded are taken from InputSplit\resources\native,
    which is produced by `npm run build:native` in the InputSplit repository root. At
    first launch the app extracts them to %LOCALAPPDATA%\InputSplit\native\<version>.

.PARAMETER Configuration
    Build configuration. Defaults to Release.

.PARAMETER SelfContained
    Publish with the .NET runtime bundled. The default framework-dependent publish
    needs the .NET 9 Desktop Runtime on the target PC.

.PARAMETER Runtime
    Runtime identifier for the publish and package name. Defaults to "runtime" in product.json.

.PARAMETER SkipTests
    Skip the smoke harness.

.PARAMETER Package
    Also create the release zip and its .sha256 file under artifacts\.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File desktop\build.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File desktop\build.ps1 -SelfContained -Package
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SelfContained,
    [string]$Runtime = '',
    [switch]$SkipTests,
    [switch]$Package
)

$ErrorActionPreference = 'Stop'

$desktopDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoDir = Split-Path -Parent $desktopDir
$productPath = Join-Path $repoDir 'product.json'
$product = Get-Content -LiteralPath $productPath -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $Runtime) { $Runtime = $product.runtime }
$artifactDir = Join-Path $repoDir 'artifacts\desktop'
$nativeSource = Join-Path $repoDir 'resources\native'
$nativeFiles = @($product.nativeFiles)
$exeName = $product.name + '.exe'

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

    Write-Host "==> Publishing single-file InputSplit to $artifactDir" -ForegroundColor Cyan
    $publishArgs = @(
        'publish', 'src\InputSplit.App\InputSplit.App.csproj',
        '-c', $Configuration,
        '--nologo',
        '--disable-build-servers',
        '-r', $Runtime,
        '-o', $artifactDir,
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=None',
        '-p:DebugSymbols=false'
    )
    if ($SelfContained) {
        $publishArgs += @('--self-contained', 'true')
    } else {
        $publishArgs += @('--self-contained', 'false')
    }
    & $dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    $unexpected = @(Get-ChildItem -LiteralPath $artifactDir -Recurse -File | Where-Object { $_.Name -ne $exeName })
    if ($unexpected.Count -gt 0) {
        throw "Single-file publish left extra files next to ${exeName}: $(($unexpected | ForEach-Object { $_.Name }) -join ', ')"
    }
    foreach ($file in @('install.ps1', 'install.cmd', 'uninstall.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $artifactDir $file) -Force
    }
    Copy-Item -LiteralPath $productPath -Destination (Join-Path $artifactDir 'product.json') -Force
    foreach ($file in @('LICENSE', 'THIRD_PARTY_NOTICES.md')) {
        $source = Join-Path $repoDir $file
        if (Test-Path -LiteralPath $source) {
            Copy-Item -LiteralPath $source -Destination (Join-Path $artifactDir $file) -Force
        }
    }

    $exe = Join-Path $artifactDir $exeName
    $sizeMb = [Math]::Round(((Get-ChildItem -LiteralPath $artifactDir -Recurse -File | Measure-Object -Property Length -Sum).Sum / 1MB), 1)
    Write-Host ''
    Write-Host "Staged: $exe ($sizeMb MB total)" -ForegroundColor Green
    Write-Host 'Run it, install it, or tell a running copy to show or exit:'
    Write-Host "    install.cmd              install for the current user with shortcuts"
    Write-Host "    $exeName --hidden   start in the tray"
    Write-Host "    $exeName            bring the running window to the front"
    Write-Host "    $exeName --exit     stop isolation, stop the helper and exit"

    if ($Package) {
        $assetName = "$($product.name)-Desktop-$($product.version)-$Runtime.zip"
        $zipPath = Join-Path (Join-Path $repoDir 'artifacts') $assetName
        $sumPath = "$zipPath.sha256"
        if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($artifactDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        [System.IO.File]::WriteAllText($sumPath, "$hash  $assetName`n", (New-Object System.Text.UTF8Encoding($false)))
        Write-Host "Packaged: $zipPath" -ForegroundColor Green
        Write-Host "SHA-256:  $hash"
    }
}
finally {
    Pop-Location
}
