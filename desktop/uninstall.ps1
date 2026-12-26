# Removes the installed InputSplit desktop shell, its shortcuts and the per-user uninstall entry.
# Shared data in %APPDATA%\inputsplit (settings, logs, profiles) is intentionally kept.
$ErrorActionPreference = 'SilentlyContinue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $dir 'InputSplit.exe'

if (Test-Path -LiteralPath $exe) {
    Start-Process -FilePath $exe -ArgumentList '--exit' -Wait
    Start-Sleep -Milliseconds 800
    Get-Process -Name 'InputSplit' | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
}
Get-Process -Name 'inputsplit-helper' | Where-Object { $_.Path -and $_.Path.StartsWith($dir, 'OrdinalIgnoreCase') } | Stop-Process -Force

foreach ($link in @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'InputSplit.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'InputSplit.lnk')
)) {
    if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link -Force }
}

$run = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'InputSplit'
$runCommand = if ($run) { "$($run.InputSplit)".Trim() } else { '' }
$runExe = if ($runCommand.StartsWith('"')) { $runCommand -replace '^"([^"]+)".*$', '$1' } else { $runCommand }
if ($runExe -and ((Split-Path -Parent $runExe) -ieq $dir)) {
    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'InputSplit'
}

Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\28759db0-9ceb-5f80-8350-72a7dec98576' -Recurse -Force

Set-Location $env:TEMP
Remove-Item -LiteralPath $dir -Recurse -Force
