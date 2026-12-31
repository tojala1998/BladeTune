# Install.ps1  -  sets BladeTune up in the folder it is in. No admin needed. Safe to run again (for example after an update).
#   1. checks that app\bhelper.exe is there and can read this laptop
#   2. makes app\config.json and app\game-profiles.txt if you don't have them yet (never overwrites yours)
#   3. builds app\BladeTune.exe and "app\BladeTune Menu.exe" from src with the C# compiler that comes with Windows
#   4. the first time: measures this laptop's own GPU and CPU power limits (setup\Measure-Laptop.ps1, about a minute and a half, fans spin up)
#   5. adds BladeTune to your Start menu and Startup folder, and starts it
#
# After an update it also stops the old version first. Close your games before that.
#
#   powershell -ExecutionPolicy Bypass -File Install.ps1 [-NoStartup] [-NoStart] [-NoMeasure]
#   -NoStartup: don't start it at sign-in     -NoStart: don't start it now     -NoMeasure: skip step 4
param([switch]$NoStartup, [switch]$NoStart, [switch]$NoMeasure)
$ErrorActionPreference = 'Stop'
$app = Join-Path $PSScriptRoot 'app'; $src = Join-Path $PSScriptRoot 'src'
$exe = Join-Path $app 'BladeTune.exe'; $bhelper = Join-Path $app 'bhelper.exe'

# the background scripts of this copy
function Get-Scripts { Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -and ($_.CommandLine.Contains("-File `"$app\Watcher.ps1`"") -or $_.CommandLine.Contains("-File `"$app\Recorder.ps1`"")) } }
if ((Test-Path -LiteralPath (Join-Path $app 'active.txt')) -and (Get-Scripts)) { Write-Host 'A game or creative app is running. Close it, then run this again.' -ForegroundColor Red; exit 1 }

# 1. bhelper
if (-not (Test-Path -LiteralPath $bhelper)) { Write-Host 'app\bhelper.exe is missing. See "Install" in the README for where to get it.' -ForegroundColor Red; exit 1 }
$status = & $bhelper status 2>&1 | Out-String
if ($status -notmatch 'Performance:\s*(\w+)') {
  Write-Host 'bhelper cannot read this laptop, so BladeTune cannot work here:' -ForegroundColor Red; Write-Host $status.Trim()
  $sku = "$((Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS' -ErrorAction SilentlyContinue).SystemSKU)"
  if ($sku -match '^RZ09-048[23]') { Write-Host "This is a supported model ($($sku.Substring(0, 10))), but bhelper may not know its last letter: see setup\Patch-Bhelper.ps1." -ForegroundColor Yellow }
  else { Write-Host "This laptop's model number is '$sku'. BladeTune works with what bhelper supports: the 2023 Blade 14 (RZ09-0482) and Blade 16 (RZ09-0483)." -ForegroundColor Yellow }
  exit 1 }
Write-Host "1. bhelper works (mode now: $($Matches[1]))"

# 2. settings
$cfg = Join-Path $app 'config.json'
if (-not (Test-Path -LiteralPath $cfg)) {
  $c = Get-Content -LiteralPath (Join-Path $app 'config.example.json') -Raw -Encoding UTF8 | ConvertFrom-Json
  $pc = Get-CimInstance Win32_ComputerSystem; $cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim()
  $gpu = ((& nvidia-smi --query-gpu=name,memory.total --format=csv,noheader 2>$null | Select-Object -First 1) -as [string]) -replace ',\s*', ', '
  $c.laptop = "$($pc.Manufacturer) $($pc.Model), $cpu, $gpu, $([math]::Round($pc.TotalPhysicalMemory / 1GB)) GB RAM"
  $v = Get-CimInstance Win32_VideoController | Where-Object CurrentHorizontalResolution | Select-Object -First 1
  if ($v) { $c.screens = "$($v.CurrentHorizontalResolution)x$($v.CurrentVerticalResolution) at $($v.CurrentRefreshRate) Hz" }
  [IO.File]::WriteAllText($cfg, ($c | ConvertTo-Json -Depth 5))
  Write-Host '2. made app\config.json'
} else { Write-Host '2. kept your app\config.json' }
$list = Join-Path $app 'game-profiles.txt'
if (-not (Test-Path -LiteralPath $list)) { Copy-Item -LiteralPath (Join-Path $app 'game-profiles.example.txt') $list; Write-Host '   made app\game-profiles.txt from the example' }

# 3. build
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path "$fw\csc.exe")) { throw "The .NET Framework 4 C# compiler was not found in $fw" }
$new = Join-Path ([IO.Path]::GetTempPath()) ("BladeTune-{0}.exe" -f [guid]::NewGuid().ToString('N'))
& "$fw\csc.exe" /nologo /target:winexe /optimize "/win32icon:$src\BladeTune.ico" "/lib:$fw\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll "/r:$fw\System.Xaml.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Management.dll /r:System.Web.Extensions.dll /r:UIAutomationTypes.dll "/out:$new" (Get-ChildItem "$src\*.cs").FullName
if ($LASTEXITCODE) { throw 'The build failed.' }
Get-Process BladeTune -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | Stop-Process -Force
Get-Scripts | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }   # the old ones would keep the new ones from starting
Start-Sleep -Milliseconds 500
# if the old one ran the fans, it gives them back to the laptop's own curve first
$held = Join-Path $app 'fans-held'
if (Test-Path -LiteralPath $held) { $p = Start-Process -FilePath $exe -ArgumentList '-fans-back' -PassThru; if (-not $p.WaitForExit(8000)) { $p.Kill(); [void]$p.WaitForExit(2000) }; if (Test-Path -LiteralPath $held) { Write-Host 'The fans could not be given back to the laptop. Pick another performance mode in Synapse to do that.' -ForegroundColor Yellow } }
Move-Item -LiteralPath $new $exe -Force
& "$fw\csc.exe" /nologo /target:winexe /optimize "/win32icon:$src\BladeTune.ico" "/out:$(Join-Path $app 'BladeTune Menu.exe')" "$src\menu\BladeTuneMenu.cs"
if ($LASTEXITCODE) { throw 'Building BladeTune Menu.exe failed.' }
Write-Host '3. built app\BladeTune.exe and app\BladeTune Menu.exe'

# 4. measure, once. Older versions filled in the numbers of the laptop BladeTune was written on, so those are measured again too
$c = try { Get-Content -LiteralPath $cfg -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $null }; $w = $c.gpuWatts
$known = ($w.low -as [double]) -gt 0 -and ($w.medium -as [double]) -gt 0 -and ($w.high -as [double]) -gt 0
$old = "$($w.low)/$($w.medium)/$($w.high)/$($c.workCpuWatts)" -eq '110/130/145/46'
if ($known -and -not $old) { Write-Host "4. kept the measured power limits (GPU low $($w.low), medium $($w.medium), high $($w.high) W)" }
elseif ($NoMeasure) { Write-Host '4. not measured: run setup\Measure-Laptop.ps1 once, plugged in' -ForegroundColor Yellow }
else {
  Write-Host "4. measuring this laptop's power limits, about a minute and a half. The fans will spin up."
  if ($old) { $c.gpuWatts = [pscustomobject]@{ low = $null; medium = $null; high = $null }; $c.workCpuWatts = $null; [IO.File]::WriteAllText($cfg, ($c | ConvertTo-Json -Depth 5)) }
  & (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'setup\Measure-Laptop.ps1')
}

# 5. start
$vbs = Join-Path $app 'Start-BladeTune.vbs'
$sh = New-Object -ComObject WScript.Shell
$m = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'BladeTune.lnk'))
$m.TargetPath = $exe; $m.Arguments = '-open'; $m.WorkingDirectory = $app; $m.Description = 'Performance modes for games'; $m.Save()
if (-not $NoStartup) {
  $l = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Startup')) 'BladeTune.lnk'))
  $l.TargetPath = Join-Path $env:WINDIR 'System32\wscript.exe'; $l.Arguments = "`"$vbs`""; $l.WorkingDirectory = $app; $l.Description = 'BladeTune (Ctrl+Alt+Shift+P)'; $l.Save()
  Write-Host '5. in the Start menu, and starts at sign-in (Settings page: "Start with Windows")'
} else { Write-Host '5. in the Start menu' }
if (-not $NoStart) { Start-Process (Join-Path $env:WINDIR 'System32\wscript.exe') "`"$vbs`""; Write-Host '   started. Open BladeTune from the Start menu; Ctrl+Alt+Shift+P opens the mode menu in a game.' }
if (-not (Get-ScheduledTask -TaskPath '\BladeTune\' -TaskName 'Start Sensors' -ErrorAction SilentlyContinue)) {
  Write-Host 'Next: run setup\Setup-Sensors-Admin.ps1 once as admin. Without it there is no FPS recording and no autotune.' -ForegroundColor Yellow }
elseif ((Get-Content "$env:ProgramFiles\BladeTune\sensors.ps1" -Raw -ErrorAction SilentlyContinue) -notmatch 'PSModulePath') {
  Write-Host 'Next: run setup\Setup-Sensors-Admin.ps1 again as admin. This version makes the sensor tasks safer.' -ForegroundColor Yellow }
