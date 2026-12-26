#requires -Version 5.1
<#
.SYNOPSIS
    Installs the InputSplit desktop shell for the current user.

.DESCRIPTION
    Copies the app, product.json, uninstall.ps1, LICENSE and THIRD_PARTY_NOTICES.md to
    %LOCALAPPDATA%\Programs\<installDirName>, creates Desktop and Start Menu shortcuts
    and writes the per-user uninstall entry. The installer scripts themselves stay only
    in the extracted release folder.

    Run from the extracted release zip:
        powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1
    or double-click install.cmd.

.PARAMETER InstallDir
    Target folder. Defaults to %LOCALAPPDATA%\Programs\<product.installDirName>.

.PARAMETER NoShortcuts
    Skip Desktop and Start Menu shortcuts.

.PARAMETER NoLaunch
    Do not start InputSplit after installing.
#>
[CmdletBinding()]
param(
    [string]$InstallDir,
    [switch]$NoShortcuts,
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'
$source = Split-Path -Parent $MyInvocation.MyCommand.Path
$metaPath = Join-Path $source 'product.json'
if (-not (Test-Path -LiteralPath $metaPath)) { throw "Missing product.json next to install.ps1." }
$meta = Get-Content -LiteralPath $metaPath -Raw -Encoding UTF8 | ConvertFrom-Json
$exeName = $meta.name + '.exe'
if (-not (Test-Path -LiteralPath (Join-Path $source $exeName))) { throw "Missing $exeName next to install.ps1." }
if (-not $InstallDir) { $InstallDir = Join-Path (Join-Path $env:LOCALAPPDATA 'Programs') $meta.installDirName }
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)

if (-not ($source.TrimEnd('\') -ieq $InstallDir.TrimEnd('\'))) {
    $existingExe = Join-Path $InstallDir $exeName
    if (Test-Path -LiteralPath $existingExe) {
        try {
            $running = Start-Process -FilePath $existingExe -ArgumentList '--exit' -PassThru -ErrorAction SilentlyContinue
            if ($running -and -not $running.WaitForExit(5000)) { try { $running.Kill() } catch { } }
        } catch { }
        Start-Sleep -Milliseconds 600
    }
    $processNames = @(
        [System.IO.Path]::GetFileNameWithoutExtension($meta.name + '.exe'),
        [System.IO.Path]::GetFileNameWithoutExtension($meta.helperExe),
        [System.IO.Path]::GetFileNameWithoutExtension($meta.padExe)
    )
    foreach ($name in $processNames) {
        Get-Process -Name $name -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, 'OrdinalIgnoreCase') } |
            Stop-Process -Force -ErrorAction SilentlyContinue
    }

    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    Write-Host "==> Copying $($meta.name) to $InstallDir" -ForegroundColor Cyan
    $installFiles = @($exeName, 'product.json', 'uninstall.ps1', 'LICENSE', 'THIRD_PARTY_NOTICES.md')
    foreach ($name in $installFiles) {
        $src = Join-Path $source $name
        if (-not (Test-Path -LiteralPath $src)) {
            if ($name -in @('LICENSE', 'THIRD_PARTY_NOTICES.md')) { continue }
            throw "Missing $name next to install.ps1."
        }
        Copy-Item -LiteralPath $src -Destination (Join-Path $InstallDir $name) -Force
    }
    # Older installers copied the installer itself into the install folder.
    foreach ($obsolete in @('install.ps1', 'install.cmd')) {
        $path = Join-Path $InstallDir $obsolete
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
}

$exe = Join-Path $InstallDir $exeName

if (-not $NoShortcuts) {
    $shell = New-Object -ComObject WScript.Shell
    foreach ($folder in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))) {
        if (-not $folder) { continue }
        $linkPath = Join-Path $folder ($meta.name + '.lnk')
        $link = $shell.CreateShortcut($linkPath)
        $link.TargetPath = $exe
        $link.WorkingDirectory = $InstallDir
        $link.IconLocation = "$exe,0"
        $link.Description = $meta.description
        $link.Save()
    }
}

$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$($meta.uninstallGuid)"
New-Item -Path $uninstallKey -Force | Out-Null
$sizeKb = 0
try {
    $sizeKb = [int][Math]::Ceiling(((Get-ChildItem -LiteralPath $InstallDir -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum) / 1KB)
} catch { }
$uninstallString = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $InstallDir 'uninstall.ps1') + '"'
$properties = @{
    DisplayName = "$($meta.name) Desktop"
    DisplayVersion = [string]$meta.version
    Publisher = [string]$meta.author
    InstallLocation = $InstallDir
    DisplayIcon = "$exe,0"
    UninstallString = $uninstallString
    NoModify = 1
    NoRepair = 1
    EstimatedSize = $sizeKb
}
foreach ($entry in $properties.GetEnumerator()) {
    New-ItemProperty -Path $uninstallKey -Name $entry.Key -Value $entry.Value -PropertyType $(if ($entry.Value -is [int]) { 'DWord' } else { 'String' }) -Force | Out-Null
}

Write-Host "Installed $($meta.name) $($meta.version) to $InstallDir" -ForegroundColor Green
if (-not $NoLaunch) { Start-Process -FilePath $exe }

