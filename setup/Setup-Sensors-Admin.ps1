# Setup-Sensors-Admin.ps1  -  run ONCE in an ADMIN PowerShell. Lets the recorder read FPS, CPU temperature and voltages
# without an admin prompt each time a game starts. Install these two first:
#   winget install Intel.PresentMon.Console        winget install REALiX.HWiNFO
#
#   1. C:\Program Files\BladeTune (only admins can change it): sensors.ps1, a launcher without a window, a copy of presentmon.exe,
#      and a "live" folder where PresentMon writes its frame data (everyone may read it, only admins may write)
#   2. HWiNFO64.INI: sensors only, no welcome screen, minimised, shared memory on, 1 s polling (yours is kept as HWiNFO64.INI.before-bladetune)
#   3. Scheduled tasks \BladeTune\Start Sensors, Stop Sensors and Restart PresentMon, which you may start without elevation
#   4. A short test
# Run it again after an update if Install.ps1 asks for it.
#
# Undo everything:  Setup-Sensors-Admin.ps1 -Undo
param([switch]$Undo, [string]$PresentMon = '', [string]$HWiNFO = "$env:ProgramFiles\HWiNFO64\HWiNFO64.EXE")
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  Write-Host 'Run this from an ADMIN PowerShell.' -ForegroundColor Red; exit 1 }
$dir = Join-Path $env:ProgramFiles 'BladeTune'; $live = Join-Path $dir 'live'; $tp = '\BladeTune\'
$ini = Join-Path (Split-Path -Parent $HWiNFO) 'HWiNFO64.INI'; $iniOld = "$ini.before-bladetune"

if ($Undo) {
  foreach ($t in 'Start Sensors', 'Stop Sensors', 'Restart PresentMon') { Unregister-ScheduledTask -TaskPath $tp -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue }
  Get-Process presentmon -ErrorAction SilentlyContinue | Where-Object Path -eq "$dir\presentmon.exe" | Stop-Process -Force; Start-Sleep 1
  foreach ($f in 'sensors.ps1', 'run-hidden.vbs', 'presentmon.exe', 'live\presentmon-live.csv', 'live\sensors.log') { if (Test-Path "$dir\$f") { Remove-Item "$dir\$f" -Force } }
  foreach ($d in $live, $dir) { if ((Test-Path $d) -and -not (Get-ChildItem $d -Force)) { Remove-Item $d } }
  if (Test-Path $iniOld) { Move-Item $iniOld $ini -Force; Write-Host 'Your old HWiNFO settings are back.' }
  Write-Host 'Sensor tasks removed.' -ForegroundColor Green; exit
}

if (-not (Test-Path $HWiNFO)) { throw "HWiNFO was not found at $HWiNFO. Install it, or pass its path with -HWiNFO." }
# it will run as admin, so it has to be where only admins can change it
$HWiNFO = [IO.Path]::GetFullPath($HWiNFO)
if (-not (@($env:ProgramFiles, ${env:ProgramFiles(x86)}) | Where-Object { $_ -and $HWiNFO.StartsWith("$_\", 'OrdinalIgnoreCase') })) { throw "HWiNFO has to be installed in Program Files (found: $HWiNFO)." }
if (-not $PresentMon) {
  $PresentMon = @("$env:LOCALAPPDATA\Microsoft\WinGet\Packages", "$env:ProgramFiles\WinGet\Packages") | Where-Object { Test-Path $_ } |
    ForEach-Object { Get-ChildItem $_ -Recurse -Filter presentmon.exe -ErrorAction SilentlyContinue } | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $PresentMon -or -not (Test-Path $PresentMon)) { throw 'presentmon.exe was not found. Install it with winget, or pass its path with -PresentMon.' }

# 1. admin-only folder. Its rights are set before anything goes in.
New-Item -ItemType Directory -Force $dir | Out-Null
& icacls.exe $dir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
if ($LASTEXITCODE) { throw "Could not set the rights on $dir" }
New-Item -ItemType Directory -Force $live | Out-Null
Copy-Item $PresentMon "$dir\presentmon.exe" -Force
$sig = Get-AuthenticodeSignature "$dir\presentmon.exe"   # checked on the copy that will run as admin
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Intel') { Remove-Item "$dir\presentmon.exe" -Force; throw 'presentmon.exe is not signed by Intel, so it is not used.' }
Set-Content -Path "$dir\sensors.ps1" -Encoding UTF8 -Value (@'
param([ValidateSet('Start','Stop','PresentMon')][string]$Action)
$env:PSModulePath = "$PSHOME\Modules"   # Windows' own commands only: a module planted in your Documents folder would run as admin
# Started by the \BladeTune\ scheduled tasks (admin) for BladeTune's Recorder.ps1.
$hw = '@HWINFO@'; $live = Join-Path $PSScriptRoot 'live'; $csv = Join-Path $live 'presentmon-live.csv'
function Write-Line($m) { try { $l = Join-Path $live 'sensors.log'; if ((Test-Path $l) -and (Get-Item $l).Length -gt 256KB) { Remove-Item $l }; Add-Content $l ("{0:yyyy-MM-dd HH:mm:ss}  {1}" -f (Get-Date), $m) } catch {} }
function Start-PM {
  Remove-Item $csv -ErrorAction SilentlyContinue
  # through a cmd redirect, not --output_file: PresentMon locks its own output file, so the recorder couldn't read it live
  $a = '--output_stdout --session_name BladeTune --stop_existing_session --no_console_stats --v1_metrics --exclude dwm.exe --exclude explorer.exe'
  Start-Process ([Environment]::SystemDirectory + '\cmd.exe') -WindowStyle Hidden -ArgumentList '/c', "`"`"$PSScriptRoot\presentmon.exe`" $a > `"$csv`"`""
}
Get-Process presentmon -ErrorAction SilentlyContinue | Where-Object Path -eq "$PSScriptRoot\presentmon.exe" | Stop-Process -Force
switch ($Action) {
  'Start' {   # HWiNFO is restarted so the free version's 12 h of shared memory starts fresh
    Get-Process HWiNFO64 -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 500
    Start-Process $hw -WindowStyle Minimized; Start-PM; Write-Line 'started HWiNFO and PresentMon' }
  'PresentMon' { Start-Sleep -Milliseconds 500; Start-PM; Write-Line 'restarted PresentMon (no frame data)' }
  'Stop' { Get-Process HWiNFO64 -ErrorAction SilentlyContinue | Stop-Process -Force
    for ($i = 0; $i -lt 10 -and (Test-Path $csv); $i++) { Start-Sleep -Milliseconds 300; Remove-Item $csv -ErrorAction SilentlyContinue }   # about 100 MB an hour
    Write-Line 'stopped HWiNFO and PresentMon' }
}
'@).Replace('@HWINFO@', $HWiNFO.Replace("'", "''"))
Set-Content -Path "$dir\run-hidden.vbs" -Encoding ASCII -Value @(
  'Set sh = CreateObject("WScript.Shell")'
  'here = CreateObject("Scripting.FileSystemObject").GetParentFolderName(WScript.ScriptFullName)'
  'sh.Run "powershell.exe -NoProfile -ExecutionPolicy Bypass -File """ & here & "\sensors.ps1"" -Action " & WScript.Arguments(0), 0, True')
Write-Host "1. $dir is ready (users: read only)"

# 2. HWiNFO settings
if ((Test-Path $ini) -and -not (Test-Path $iniOld)) { Copy-Item $ini $iniOld }
$want = [ordered]@{ SensorsOnly = '1'; ShowWelcomeAndProgress = '0'; SensorsSM = '1'; MinimalizeSensors = '1'; MinimalizeMainWnd = '1'; SensorInterval = '1000'; AutoUpdate = '0' }
$keep = @(if (Test-Path $ini) { Get-Content $ini | Where-Object { $_ -notmatch '^\s*\[Settings\]\s*$' -and $_ -notmatch ('^\s*(' + ($want.Keys -join '|') + ')\s*=') } })
Set-Content -Path $ini -Encoding ASCII -Value (@('[Settings]') + @($want.Keys | ForEach-Object { "$_=$($want[$_])" }) + $keep)
Write-Host '2. HWiNFO settings done'

# 3. tasks
$user = [Security.Principal.WindowsIdentity]::GetCurrent(); $sid = $user.User.Value
$principal = New-ScheduledTaskPrincipal -UserId $user.Name -LogonType Interactive -RunLevel Highest
$settings  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -MultipleInstances IgnoreNew
$tasks = [ordered]@{ 'Start Sensors' = 'Start'; 'Stop Sensors' = 'Stop'; 'Restart PresentMon' = 'PresentMon' }
$svc = New-Object -ComObject Schedule.Service; $svc.Connect()
foreach ($t in $tasks.Keys) {
  $act = New-ScheduledTaskAction -Execute "$env:WINDIR\System32\wscript.exe" -Argument "`"$dir\run-hidden.vbs`" $($tasks[$t])"
  Register-ScheduledTask -TaskPath $tp -TaskName $t -Action $act -Principal $principal -Settings $settings -Description "BladeTune: $($tasks[$t])" -Force | Out-Null
  $o = $svc.GetFolder('\BladeTune').GetTask($t); $sd = $o.GetSecurityDescriptor(0xF)      # you may read and run it without elevation
  if ($sd -notmatch [regex]::Escape($sid)) { $o.SetSecurityDescriptor(($sd -replace '(D:[^(]*)', "`$1(A;;GRGX;;;$sid)"), 0) }
}
Write-Host '3. tasks made'

# 4. test
Start-ScheduledTask -TaskPath $tp -TaskName 'Start Sensors'; $ok = $false
for ($i = 0; $i -lt 20 -and -not $ok; $i++) { Start-Sleep 1; try { [IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting('Global\HWiNFO_SENS_SM2', 'Read').Dispose(); $ok = $true } catch {} }
Start-Sleep 2; $pm = [bool](Get-Process presentmon -ErrorAction SilentlyContinue)
Start-ScheduledTask -TaskPath $tp -TaskName 'Stop Sensors'
Write-Host ("4. test: HWiNFO readings {0}, PresentMon {1}" -f $(if ($ok) { 'OK' } else { 'NOT FOUND (is an HWiNFO window asking something?)' }), $(if ($pm) { 'OK' } else { 'NOT running' })) -ForegroundColor $(if ($ok -and $pm) { 'Green' } else { 'Red' })
