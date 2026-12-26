#requires -Version 5.1
# Removes the installed InputSplit desktop shell, its shortcuts and the per-user uninstall entry.
# Shared data in %APPDATA%\inputsplit (settings, logs, profiles) is intentionally kept.
$ErrorActionPreference = 'SilentlyContinue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$metaPath = Join-Path $dir 'product.json'
if (-not (Test-Path -LiteralPath $metaPath)) { exit 1 }
$meta = Get-Content -LiteralPath $metaPath -Raw -Encoding UTF8 | ConvertFrom-Json
$exeName = $meta.name + '.exe'
$exe = Join-Path $dir $exeName

if (Test-Path -LiteralPath $exe) {
    try {
        $running = Start-Process -FilePath $exe -ArgumentList '--exit' -PassThru -ErrorAction SilentlyContinue
        if ($running -and -not $running.WaitForExit(5000)) { try { $running.Kill() } catch { } }
    } catch { }
    Start-Sleep -Milliseconds 800
}

$processNames = @(
    [System.IO.Path]::GetFileNameWithoutExtension($meta.name + '.exe'),
    [System.IO.Path]::GetFileNameWithoutExtension($meta.helperExe),
    [System.IO.Path]::GetFileNameWithoutExtension($meta.padExe)
)
foreach ($name in ($processNames | Select-Object -Unique)) {
    Get-Process -Name $name -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($dir, 'OrdinalIgnoreCase') } |
        Stop-Process -Force -ErrorAction SilentlyContinue
}

foreach ($link in @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) ($meta.name + '.lnk')),
    (Join-Path ([Environment]::GetFolderPath('Programs')) ($meta.name + '.lnk'))
)) {
    if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link -Force }
}

$run = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $meta.name -ErrorAction SilentlyContinue
$runCommand = if ($run) { "$($run.($meta.name))".Trim() } else { '' }
$runExe = if ($runCommand.StartsWith('"')) { $runCommand -replace '^"([^"]+)".*$', '$1' } else { $runCommand }
if ($runExe -and ((Split-Path -Parent $runExe) -ieq $dir)) {
    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $meta.name -ErrorAction SilentlyContinue
}

if ($meta.uninstallGuid) {
    Remove-Item -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$($meta.uninstallGuid)" -Recurse -Force -ErrorAction SilentlyContinue
}

Set-Location $env:TEMP
Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $dir) {
    Start-Process -FilePath 'cmd.exe' -ArgumentList "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q `"$dir`"" -WindowStyle Hidden
}
