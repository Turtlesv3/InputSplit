<#
.SYNOPSIS
  Non-interactive smoke test for the native helper + hook DLL against InputSplitProbe.

.DESCRIPTION
  Starts InputSplitProbe.exe, drives the native helper over stdin/stdout the same way the
  desktop app does, isolates the probe, checks that every feature reports
  active and the activation shield subclassed at least one window, stops isolation
  cleanly, and checks that the helper exits within five seconds when stdin closes.

  A second pass restarts the helper, isolates the same probe again (the hook DLL is
  already loaded), then kills the helper and confirms the probe keeps running.

  Needs an interactive Windows desktop session. Exit code 0 means every check passed.

.EXAMPLE
  pwsh -File scripts/poc/smoke.ps1
#>
param(
  [string]$Helper = '',
  [string]$Probe = '',
  [int]$Slot = 0,
  [int]$TimeoutSec = 20
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$product = Get-Content -LiteralPath (Join-Path $repoRoot 'product.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $Helper) { $Helper = Join-Path $repoRoot (Join-Path 'native\build\bin' $product.helperExe) }
if (-not $Probe) { $Probe = Join-Path $repoRoot 'native\build\bin\InputSplitProbe.exe' }
$helperPath = [System.IO.Path]::GetFullPath($Helper)
$probePath = [System.IO.Path]::GetFullPath($Probe)
if (-not (Test-Path -LiteralPath $helperPath -PathType Leaf)) { throw "Helper not found: $helperPath" }
if (-not (Test-Path -LiteralPath $probePath -PathType Leaf)) { throw "Probe not found: $probePath" }

$script:helperProc = $null
$script:stderrTask = $null
$script:pendingRead = $null
$script:stdoutClosed = $false
$script:events = New-Object System.Collections.ArrayList
$script:nextId = 1

function Has-Prop {
  param($Object, [string]$Name)
  return ($null -ne $Object) -and ($null -ne $Object.PSObject.Properties[$Name])
}

function Get-HelperStderr {
  if ($null -eq $script:stderrTask) { return '' }
  try {
    if ($script:stderrTask.Wait(500)) { return $script:stderrTask.Result.Trim() }
  } catch { }
  return ''
}

function Start-HelperProcess {
  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = $helperPath
  $psi.UseShellExecute = $false
  $psi.RedirectStandardInput = $true
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError = $true
  $psi.CreateNoWindow = $true
  $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
  $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
  $proc = [System.Diagnostics.Process]::Start($psi)
  $script:helperProc = $proc
  $script:stderrTask = $proc.StandardError.ReadToEndAsync()
  $script:pendingRead = $null
  $script:stdoutClosed = $false
  $script:events = New-Object System.Collections.ArrayList
  $script:nextId = 1
  return $proc
}

function Show-HelperEvent {
  param($Msg)
  switch ($Msg.event) {
    'sessionStatus' {
      $d = $Msg.data
      Write-Host ("[status] session={0} active=[{1}] failed=[{2}] subclassedWindows={3} xinputReads={4}" -f `
        $d.sessionId, (@($d.active) -join ','), (@($d.failed) -join ','), $d.subclassedWindows, $d.counters.xinputReads) -ForegroundColor DarkGray
    }
    'log' {
      Write-Host ("[{0}/{1}] {2}" -f $Msg.data.source, $Msg.data.level, $Msg.data.message) -ForegroundColor DarkCyan
    }
    default {
      Write-Host ("[{0}] {1}" -f $Msg.event, ($Msg.data | ConvertTo-Json -Compress -Depth 6)) -ForegroundColor Yellow
    }
  }
}

function Read-RawMessage {
  param([int]$TimeoutMs)
  $deadline = [DateTime]::UtcNow.AddMilliseconds([Math]::Max(1, $TimeoutMs))
  while ($true) {
    if ($script:stdoutClosed) { return $null }
    if ($null -eq $script:pendingRead) {
      $script:pendingRead = $script:helperProc.StandardOutput.ReadLineAsync()
    }
    $remaining = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds
    if ($remaining -lt 0) { $remaining = 0 }
    if (-not $script:pendingRead.Wait($remaining)) { return $null }
    $line = $script:pendingRead.Result
    $script:pendingRead = $null
    if ($null -eq $line) {
      $script:stdoutClosed = $true
      return $null
    }
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    try {
      return ($line | ConvertFrom-Json)
    } catch {
      Write-Host "Ignoring non-JSON helper output: $line" -ForegroundColor DarkYellow
      if ([DateTime]::UtcNow -ge $deadline) { return $null }
    }
  }
}

function Invoke-Helper {
  param([string]$Method, $Params = @{}, [int]$TimeoutMs = ($TimeoutSec * 1000))
  $id = $script:nextId
  $script:nextId = $id + 1
  $payload = @{ id = $id; method = $Method; params = $Params } | ConvertTo-Json -Compress -Depth 8
  $script:helperProc.StandardInput.WriteLine($payload)
  $script:helperProc.StandardInput.Flush()
  $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
  while ($true) {
    if ([DateTime]::UtcNow -ge $deadline) { throw "Timed out waiting for helper response to '$Method'" }
    $remaining = [int][Math]::Max(1, ($deadline - [DateTime]::UtcNow).TotalMilliseconds)
    $msg = Read-RawMessage $remaining
    if ($null -eq $msg) {
      if ($script:stdoutClosed -or $script:helperProc.HasExited) {
        $code = 'unknown'
        if ($script:helperProc.HasExited) { $code = $script:helperProc.ExitCode }
        $stderr = Get-HelperStderr
        $detail = ''
        if ($stderr) { $detail = " stderr: $stderr" }
        throw "Helper exited (code $code) while waiting for '$Method'.$detail"
      }
      continue
    }
    if ((Has-Prop $msg 'id') -and $msg.id -eq $id) { return $msg }
    if (Has-Prop $msg 'event') {
      $script:events.Add($msg) | Out-Null
      Show-HelperEvent $msg
    }
  }
}

function Wait-SmokeEvent {
  param([string]$Name, [scriptblock]$Predicate = { $true }, [int]$TimeoutMs = ($TimeoutSec * 1000))
  $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
  while ($true) {
    for ($i = 0; $i -lt $script:events.Count; $i++) {
      $candidate = $script:events[$i]
      if ($candidate.event -eq $Name -and (& $Predicate $candidate.data)) {
        $script:events.RemoveAt($i)
        return $candidate
      }
    }
    if ([DateTime]::UtcNow -ge $deadline) { throw "Timed out waiting for helper event '$Name'" }
    $remaining = [int][Math]::Max(1, ($deadline - [DateTime]::UtcNow).TotalMilliseconds)
    $msg = Read-RawMessage $remaining
    if ($null -eq $msg) {
      if ($script:stdoutClosed -or $script:helperProc.HasExited) {
        throw "Helper exited while waiting for event '$Name'"
      }
      continue
    }
    if (Has-Prop $msg 'event') {
      $script:events.Add($msg) | Out-Null
      Show-HelperEvent $msg
    }
  }
}

function Start-HelperAndCheck {
  $null = Start-HelperProcess
  $ready = Wait-SmokeEvent 'ready' { param($d) $true } 15000
  $hello = Invoke-Helper 'hello'
  if ((Has-Prop $hello 'error') -and $null -ne $hello.error) {
    throw "hello failed: $($hello.error.code) - $($hello.error.message)"
  }
  if (-not $hello.result.hookDllFound) {
    throw "$($product.hookDll64) was not found next to $helperPath"
  }
  Write-Host ("Helper {0} ({1}), hook protocol {2}, pid {3}" -f `
    $hello.result.helperVersion, $hello.result.architecture, $hello.result.hookProtocolVersion, $ready.data.pid)
  $null = Invoke-Helper 'setEmergencyHotkey' @{ enabled = $true }
}

if (-not ('InputSplitSmoke.Native' -as [type])) {
  Add-Type -Namespace InputSplitSmoke -Name Native -MemberDefinition @'
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern System.IntPtr GetWindowLongPtr64(System.IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(System.IntPtr hWnd, int nIndex);
    public static long GetExStyle(long hwnd) {
      return System.IntPtr.Size == 8
        ? GetWindowLongPtr64(new System.IntPtr(hwnd), -20).ToInt64()
        : GetWindowLong32(new System.IntPtr(hwnd), -20);
    }
'@
}

function Test-NoActivate {
  param([object]$Window)
  # WS_EX_NOACTIVATE (0x08000000): the click-isolation style added while blockMouse is on.
  return (([InputSplitSmoke.Native]::GetExStyle([long]$Window.hwnd) -band 0x08000000) -ne 0)
}

function Find-ProbeWindow {
  param([int]$ProbePid, [int]$TimeoutMs = 15000)
  $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
  while ($true) {
    $list = Invoke-Helper 'listWindows'
    if ((Has-Prop $list 'error') -and $null -ne $list.error) {
      throw "listWindows failed: $($list.error.code) - $($list.error.message)"
    }
    $match = @($list.result.windows) | Where-Object {
      $_.pid -eq $ProbePid -and $_.exeName -ieq 'InputSplitProbe.exe' -and $_.hwnd
    } | Select-Object -First 1
    if ($null -ne $match) { return $match }
    if ([DateTime]::UtcNow -ge $deadline) { throw "No visible InputSplitProbe.exe window appeared" }
    Start-Sleep -Milliseconds 200
  }
}

function Start-Isolation {
  param([object]$Window, [string[]]$Expected)
  $features = @{
    activationShield = $true
    focusSpoof = $true
    xinputBackground = $true
    xinputSlotLock = ($Slot -ge 0)
    blockKeyboard = $true
    blockMouse = $true
    cursorGuard = $true
  }
  $params = @{ pid = $Window.pid; hwnd = $Window.hwnd; features = $features }
  if ($Slot -ge 0) { $params.xinputSlot = $Slot }
  $start = Invoke-Helper 'startIsolation' $params 30000
  if ((Has-Prop $start 'error') -and $null -ne $start.error) {
    throw "startIsolation failed: $($start.error.code) - $($start.error.message)"
  }
  $result = $start.result
  $active = @($result.active | Where-Object { $null -ne $_ })
  $failed = @($result.failed | Where-Object { $null -ne $_ })
  $missing = @($Expected | Where-Object { $active -notcontains $_ })
  if ($missing.Count -gt 0) {
    throw "Features not active: $($missing -join ', ') (active: $($active -join ', '); failed: $($failed -join ', '))"
  }
  if ($failed.Count -gt 0) { throw "Features failed: $($failed -join ', ')" }
  Write-Host ("Isolation started: session {0}, active [{1}]" -f $result.sessionId, ($active -join ', ')) -ForegroundColor Green
  return $result.sessionId
}

$expectedFeatures = @('activationShield', 'focusSpoof', 'xinputBackground', 'blockKeyboard', 'blockMouse', 'cursorGuard')
if ($Slot -ge 0) { $expectedFeatures += 'xinputSlotLock' }

$probeProcess = $null
$passed = $false

try {
  Write-Host "Starting probe: $probePath"
  $probeProcess = Start-Process -FilePath $probePath -ArgumentList '--always-poll' -PassThru
  Start-Sleep -Milliseconds 300
  if ($probeProcess.HasExited) { throw "Probe exited immediately (code $($probeProcess.ExitCode))" }

  # Pass 1: full isolate/stop cycle, then stdin-close shutdown.
  Start-HelperAndCheck
  $window = Find-ProbeWindow -ProbePid $probeProcess.Id
  Write-Host ("Target window: '{0}' class '{1}' hwnd {2} pid {3}" -f $window.title, $window.className, $window.hwnd, $window.pid)

  $check = Invoke-Helper 'checkTarget' @{ pid = $window.pid }
  if ((Has-Prop $check 'error') -and $null -ne $check.error) {
    throw "checkTarget failed: $($check.error.code) - $($check.error.message)"
  }
  foreach ($w in @($check.result.warnings | Where-Object { $null -ne $_ })) {
    Write-Host ("Warning [{0}]: {1}" -f $w.code, $w.message) -ForegroundColor Yellow
  }
  $blockers = @($check.result.blockers | Where-Object { $null -ne $_ })
  if ($blockers.Count -gt 0) {
    $text = ($blockers | ForEach-Object { "$($_.code): $($_.message)" }) -join '; '
    throw "checkTarget refused the probe: $text"
  }

  $sessionId = Start-Isolation -Window $window -Expected $expectedFeatures
  $status = Wait-SmokeEvent 'sessionStatus' { param($d) $d.sessionId -eq $sessionId -and $d.subclassedWindows -gt 0 } 15000
  $statusActive = @($status.data.active | Where-Object { $null -ne $_ })
  $missingActive = @($expectedFeatures | Where-Object { $statusActive -notcontains $_ })
  if ($missingActive.Count -gt 0) { throw "sessionStatus is missing active features: $($missingActive -join ', ')" }
  $statusFailed = @($status.data.failed | Where-Object { $null -ne $_ })
  if ($statusFailed.Count -gt 0) { throw "sessionStatus reported failed features: $($statusFailed -join ', ')" }
  Write-Host ("Activation shield subclassed {0} window(s) in pid {1}" -f $status.data.subclassedWindows, $status.data.pid) -ForegroundColor Green
  if (-not (Test-NoActivate -Window $window)) {
    throw "The game window did not get WS_EX_NOACTIVATE while blockMouse is active"
  }
  Write-Host "Click isolation active: WS_EX_NOACTIVATE is set on the game window." -ForegroundColor Green

  $stop = Invoke-Helper 'stopIsolation' @{ sessionId = $sessionId }
  if ((Has-Prop $stop 'error') -and $null -ne $stop.error) {
    throw "stopIsolation failed: $($stop.error.code) - $($stop.error.message)"
  }
  $ended = Wait-SmokeEvent 'sessionEnded' { param($d) $d.sessionId -eq $sessionId } 10000
  if ($ended.data.reason -ne 'stopped') {
    throw "Session ended with unexpected reason '$($ended.data.reason)'"
  }
  Write-Host "Isolation stopped cleanly." -ForegroundColor Green
  if (Test-NoActivate -Window $window) {
    throw "WS_EX_NOACTIVATE was not removed when isolation stopped"
  }
  Write-Host "Click isolation cleared: WS_EX_NOACTIVATE is gone after stop." -ForegroundColor Green

  $timer = [System.Diagnostics.Stopwatch]::StartNew()
  $script:helperProc.StandardInput.Close()
  if (-not $script:helperProc.WaitForExit(5000)) {
    throw "Helper did not exit within 5 seconds after stdin closed"
  }
  $timer.Stop()
  $exitCode = $script:helperProc.ExitCode
  Write-Host ("Helper exited after stdin closed in {0} ms (code {1})" -f $timer.ElapsedMilliseconds, $exitCode)
  if ($exitCode -ne 0) { throw "Helper exit code was $exitCode" }
  $script:helperProc.Dispose()
  $script:helperProc = $null

  $probeProcess.Refresh()
  if ($probeProcess.HasExited) { throw "Probe exited during isolation" }

  # Pass 2: re-attach to the running probe, then kill the helper and confirm the probe survives.
  Start-HelperAndCheck
  $window = Find-ProbeWindow -ProbePid $probeProcess.Id
  $sessionId = Start-Isolation -Window $window -Expected $expectedFeatures
  $null = Wait-SmokeEvent 'sessionStatus' { param($d) $d.sessionId -eq $sessionId -and $d.subclassedWindows -gt 0 } 15000

  Write-Host "Killing helper to exercise the in-game fail-safe..." -ForegroundColor Yellow
  $script:helperProc.Kill()
  if (-not $script:helperProc.WaitForExit(5000)) { throw "Helper did not exit after Kill()" }
  Start-Sleep -Milliseconds 1500
  $probeProcess.Refresh()
  if ($probeProcess.HasExited) { throw "Probe exited after the helper was killed" }
  Write-Host "Probe is still running after the helper was killed." -ForegroundColor Green
  if (Test-NoActivate -Window $window) {
    throw "WS_EX_NOACTIVATE was not removed after the helper was killed"
  }
  Write-Host "Click isolation cleared by the fail-safe after the helper was killed." -ForegroundColor Green

  $passed = $true
}
catch {
  Write-Host ("SMOKE TEST FAILED: {0}" -f $_.Exception.Message) -ForegroundColor Red
  if ($_.ScriptStackTrace) { Write-Host $_.ScriptStackTrace -ForegroundColor DarkRed }
}
finally {
  if ($null -ne $script:helperProc) {
    try {
      if (-not $script:helperProc.HasExited) {
        try { $script:helperProc.StandardInput.Close() } catch { }
        if (-not $script:helperProc.WaitForExit(3000)) {
          try { $script:helperProc.Kill() } catch { }
          $null = $script:helperProc.WaitForExit(3000)
        }
      }
      $script:helperProc.Dispose()
    } catch { }
  }
  if ($null -ne $probeProcess) {
    try {
      $probeProcess.Refresh()
      if (-not $probeProcess.HasExited) {
        $probeProcess.Kill()
        $null = $probeProcess.WaitForExit(5000)
      }
      $probeProcess.Dispose()
    } catch { }
  }
}

if (-not $passed) { exit 1 }
Write-Host "SMOKE TEST PASSED" -ForegroundColor Green
exit 0
