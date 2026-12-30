# Measure-Laptop.ps1  -  finds out what THIS laptop does at each level and writes it to app\config.json. No admin needed.
# Install.ps1 runs it the first time. Run it again after a BIOS update, or if you installed on battery.
#   1. GPU (10 seconds): sets low, medium and high, and reads the power limit the NVIDIA driver then enforces  -> "gpuWatts"
#   2. CPU boost: does the laptop accept it? If not, the Boost mode is switched off in game-profiles.txt
#   3. CPU (45 seconds, fans will spin up): keeps every core busy on Balanced and reads what Balanced lets it use  -> "workCpuWatts"
# Afterwards the mode from before is back. BladeTune is paused meanwhile. Close games and heavy programs first, and plug the charger in.
#
#   powershell -ExecutionPolicy Bypass -File setup\Measure-Laptop.ps1 [-SkipCpu]
param([switch]$SkipCpu, [ValidateRange(15, 300)][int]$CpuSeconds = 45)
$ErrorActionPreference = 'Stop'
$app = Join-Path (Split-Path -Parent $PSScriptRoot) 'app'; $bhelper = Join-Path $app 'bhelper.exe'; $cfg = Join-Path $app 'config.json'; $list = Join-Path $app 'game-profiles.txt'
$pause = Join-Path $app 'pause'; $inv = [Globalization.CultureInfo]::InvariantCulture

if (-not (Test-Path -LiteralPath $bhelper)) { Write-Host 'app\bhelper.exe is missing.' -ForegroundColor Red; exit 1 }
if (-not (Test-Path -LiteralPath $cfg)) { Write-Host 'app\config.json is missing. Run Install.ps1 first.' -ForegroundColor Red; exit 1 }
Add-Type -AssemblyName System.Windows.Forms
function Test-OnAC { [System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus -eq 'Online' }
if (-not (Test-OnAC)) { Write-Host 'Not measured: the laptop is on battery. Plug the charger in and run setup\Measure-Laptop.ps1.' -ForegroundColor Yellow; exit 2 }
if (Test-Path -LiteralPath (Join-Path $app 'active.txt')) { Write-Host 'Not measured: a game or creative app is running. Close it and run setup\Measure-Laptop.ps1.' -ForegroundColor Yellow; exit 2 }

Add-Type -TypeDefinition @'
using System; using System.Diagnostics; using System.Threading;
namespace BladeTuneMeasure { public static class Cpu {
  static volatile bool on; static double sink;
  public static void Start() { on = true; for (int i = 0; i < Environment.ProcessorCount; i++) { Thread t = new Thread(Work); t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Start(i + 1); } }
  public static void Stop() { on = false; }
  static void Work(object o) { double x = (int)o, y = 1.1; while (on) for (int i = 0; i < 100000; i++) { x = x * 1.0000001 + Math.Sqrt(y); y = y * 0.9999999 + 0.3; if (x > 1e9) x = 1; } sink += x + y; }
  static PerformanceCounter pkg;
  // the processor's average power in watts since the last call; -1 = Windows has no such reading here
  public static double Watts() {
    try { if (pkg != null) return pkg.NextValue() / 1000.0;
      foreach (string n in new PerformanceCounterCategory("Energy Meter").GetInstanceNames()) if (n.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) { pkg = new PerformanceCounter("Energy Meter", "Power", n, true); pkg.NextValue(); return 0; } } catch { pkg = null; }
    return -1; }
} }
'@
# one program at a time talks to the laptop (the app and the recorder use the same lock)
$lock = New-Object System.Threading.Mutex($false, 'Local\BladeTuneDevice')
function Invoke-Bh {
  $a = $args; $own = $false; $ErrorActionPreference = 'Continue'
  try { try { $own = $lock.WaitOne(5000) } catch [System.Threading.AbandonedMutexException] { $own = $true }; (& $bhelper @a 2>&1 | Out-String) } finally { if ($own) { $lock.ReleaseMutex() } }
}
function Read-State {
  for ($i = 0; $i -lt 3; $i++) {
    $s = Invoke-Bh status
    if ($s -match 'Performance:\s*(\w+)') { $r = @{ Mode = $Matches[1]; Cpu = ''; Gpu = ''; Fan = '' }
      if ($s -match 'CPU Boost:\s*(\w+)') { $r.Cpu = $Matches[1] }; if ($s -match 'GPU Boost:\s*(\w+)') { $r.Gpu = $Matches[1] }; if ($s -match 'Max Fan:\s*(\w+)') { $r.Fan = $Matches[1] }; return $r }
    Start-Sleep -Milliseconds 400
  }
  throw 'the laptop did not answer'
}
function Get-GpuLimit {   # the lowest reading of 9 seconds, down to a step of 5 W: NVIDIA's Dynamic Boost adds a changing number of watts to the level's own limit
  $v = @(for ($i = 0; $i -lt 20; $i++) {
    $n = 0.0; $t = "$((& nvidia-smi --query-gpu=enforced.power.limit --format=csv,noheader,nounits 2>$null) | Select-Object -First 1)".Trim()
    if ([double]::TryParse($t, [Globalization.NumberStyles]::Float, $inv, [ref]$n)) { $n }; Start-Sleep -Milliseconds 400 })
  if ($v.Count -lt 10) { return $null }; [math]::Floor([math]::Round(($v | Measure-Object -Minimum).Minimum, 1) / 5) * 5
}

$paused = Test-Path -LiteralPath $pause; $was = $null; $custom = $null; $watts = $null; $boost = $null; $work = $null
try {
  if (-not $paused) { New-Item -ItemType File $pause | Out-Null; Start-Sleep -Seconds 3 }   # the watcher looks every 2 seconds
  $was = Read-State
  Write-Host '   GPU: reading the power limit of each level...'
  [void](Invoke-Bh set perf custom); $custom = Read-State; $got = [ordered]@{}   # $custom: the levels Custom had
  foreach ($l in 'low', 'medium', 'high') {
    [void](Invoke-Bh set gpu $l); Start-Sleep -Milliseconds 1500; $s = Read-State
    if ($s.Gpu -ne $l) { throw "the laptop did not go to GPU $l" }
    $got[$l] = Get-GpuLimit
  }
  if (-not (Test-OnAC)) { throw 'the charger was unplugged' }
  if ($got.Values -contains $null) { Write-Host '   GPU: the NVIDIA driver gives no power limit, so the power check stays off' -ForegroundColor Yellow }
  elseif ($got.low -lt 20 -or $got.high -gt 300 -or $got.low -gt $got.medium -or $got.medium -gt $got.high) { Write-Host "   GPU: these limits make no sense (low $($got.low), medium $($got.medium), high $($got.high) W), so they are not used" -ForegroundColor Yellow }
  else { $watts = $got; Write-Host "   GPU: low $($got.low) W, medium $($got.medium) W, high $($got.high) W" }
  [void](Invoke-Bh set cpu boost); Start-Sleep -Milliseconds 500; $boost = (Read-State).Cpu -eq 'Boost'
  Write-Host "   CPU boost: $(if ($boost) { 'works' } else { 'not on this laptop' })"
  if (-not $SkipCpu) {
    [void](Invoke-Bh set perf balanced)
    if ([BladeTuneMeasure.Cpu]::Watts() -lt 0) { Write-Host '   CPU: Windows gives no power reading here, so "extra power for heavy work" covers the GPU only' -ForegroundColor Yellow }
    else {
      Write-Host "   CPU: keeping it busy for $CpuSeconds seconds. The fans will spin up..."
      $r = New-Object 'Collections.Generic.List[double]'; $t = [Diagnostics.Stopwatch]::StartNew()
      try { [BladeTuneMeasure.Cpu]::Start()   # the first part doesn't count: a cool processor may use more for a while
        while ($t.Elapsed.TotalSeconds -lt $CpuSeconds) { Start-Sleep -Seconds 2; $w = [BladeTuneMeasure.Cpu]::Watts(); if ($t.Elapsed.TotalSeconds -gt $CpuSeconds * 0.45 -and $w -gt 0) { $r.Add($w) } }
      } finally { [BladeTuneMeasure.Cpu]::Stop() }
      if (-not (Test-OnAC)) { throw 'the charger was unplugged' }
      $o = @($r | Sort-Object)
      if ($o.Count -ge 4 -and $o[1] -ge 12) { $work = [int][math]::Floor($o[1]) - 1; Write-Host "   CPU: $([math]::Round($o[1])) to $([math]::Round($o[-1])) W on Balanced, so from $work W it counts as held back" }
      else { Write-Host '   CPU: no usable readings, so "extra power for heavy work" covers the GPU only' -ForegroundColor Yellow }
    }
  }
} catch { Write-Host "   Stopped: $($_.Exception.Message). Try setup\Measure-Laptop.ps1 again later." -ForegroundColor Yellow }
finally {
  if ($was) {
    try {
      if ($was.Mode -eq 'Custom') { [void](Invoke-Bh set perf custom); if ($was.Cpu) { [void](Invoke-Bh set cpu $was.Cpu.ToLower()) }; if ($was.Gpu) { [void](Invoke-Bh set gpu $was.Gpu.ToLower()) }; if ($was.Fan -eq 'Enable') { [void](Invoke-Bh set fan max enable) } }
      else {
        if ($custom.Cpu -and $custom.Gpu) { [void](Invoke-Bh set perf custom); [void](Invoke-Bh set cpu $custom.Cpu.ToLower()); [void](Invoke-Bh set gpu $custom.Gpu.ToLower()) }
        [void](Invoke-Bh set perf $was.Mode.ToLower())
      }
      $now = Read-State; if ($now.Mode -ne $was.Mode) { Write-Host "   The mode is $($now.Mode) now, it was $($was.Mode)." -ForegroundColor Yellow }
    } catch { Write-Host "   Could not put the mode back to $($was.Mode)." -ForegroundColor Yellow }
  }
  if (-not $paused) { Remove-Item -LiteralPath $pause -ErrorAction SilentlyContinue }
}

# only what was really measured is written; everything else in the file stays
if ($watts -or $work) {
  $c = Get-Content -LiteralPath $cfg -Raw -Encoding UTF8 | ConvertFrom-Json
  if ($watts) { $c | Add-Member -NotePropertyName gpuWatts -NotePropertyValue ([pscustomobject]$watts) -Force }
  if ($work) { $c | Add-Member -NotePropertyName workCpuWatts -NotePropertyValue $work -Force }
  [IO.File]::WriteAllText($cfg, ($c | ConvertTo-Json -Depth 5)); Write-Host '   saved in app\config.json'
}
if ($boost -eq $false -and (Test-Path -LiteralPath $list)) {
  $t = [IO.File]::ReadAllText($list); $n = [regex]::Replace($t, '(?m)^(?=[ \t]*Boost[ \t]*=[ \t]*CPU boost)', '# not on this laptop: ')
  if ($n -ne $t) { [IO.File]::WriteAllText($list, $n); Write-Host '   switched the Boost mode off in app\game-profiles.txt' }
}
if (-not $watts) { exit 2 }
