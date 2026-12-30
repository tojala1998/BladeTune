# Patch-Bhelper.ps1  -  makes bhelper v0.8.2 accept a 2023 Blade 14 or Blade 16 with another letter at the end of its model number.
# bhelper knows each of them by one letter only: RZ09-0482X (Blade 14) and RZ09-0483T (Blade 16). The letter stands for the color or
# version, so yours can differ (such as RZ09-0483U), and then bhelper says the model is not supported. This changes that one letter
# in a COPY of the file; your download stays as it is.
#
#   powershell -ExecutionPolicy Bypass -File setup\Patch-Bhelper.ps1 -Source "C:\path\to\bhelper.exe"
#
# It reads your model number from Windows, and stops if this is another laptop. Only for these two: another Blade needs real support in
# razer-laptop-tools (see its README), because the wrong model definition could send the wrong commands to your laptop.
param([Parameter(Mandatory)][string]$Source, [string]$Model = '')
$ErrorActionPreference = 'Stop'
$known  = 'C7B888EED0967671C02B53E9FD72846F6B4A1EA6E4AB4666E507EDAB16D9FFA5'   # bhelper.exe v0.8.2 for Windows
# per model: the letter bhelper knows, where it is in the file (the model check, and the model name), and the laptop's USB id
$models = @{ 'RZ09-0482' = @{ Name = 'Blade 14 (2023)'; Letter = 'X'; Places = 493851, 2133585; Usb = '029D' }
             'RZ09-0483' = @{ Name = 'Blade 16 (2023)'; Letter = 'T'; Places = 493828, 2133393; Usb = '029F' } }
$out    = Join-Path (Split-Path -Parent $PSScriptRoot) 'app\bhelper.exe'

$sku = "$((Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS' -ErrorAction SilentlyContinue).SystemSKU)"
$mine = if ($sku.Length -ge 10) { $sku.Substring(0, 10).ToUpper() } else { '' }
if (-not $Model) { $Model = $mine }
$Model = $Model.ToUpper()
if ($Model -notmatch '^RZ09-048[23][A-Z]$') { throw "This is for the 2023 Blade 14 (RZ09-0482) and Blade 16 (RZ09-0483) only. This laptop says '$sku', so nothing was changed." }
if ($Model -ne $mine) { throw "This laptop is '$mine', not $Model, so nothing was changed." }
$m = $models[$Model.Substring(0, 9)]; $letter = $Model.Substring(9)
if (-not (Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object InstanceId -match "VID_1532&PID_$($m.Usb)")) { throw "The $($m.Name)'s own USB device (1532:$($m.Usb)) was not found, so nothing was changed." }
if ($letter -eq $m.Letter) { Write-Host "bhelper already knows $Model. Copy your download to app\bhelper.exe as it is." -ForegroundColor Green; exit }

if ((Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash -ne $known) { throw 'This is not the original bhelper.exe v0.8.2 for Windows, so nothing was changed.' }
if (Test-Path -LiteralPath $out) { throw "$out is already there. Remove it first if you want to make a new one." }
$b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Source).ProviderPath)
foreach ($p in $m.Places) { if ($b[$p] -ne [byte][char]$m.Letter) { throw "Unexpected contents at $p, so nothing was changed." } }
foreach ($p in $m.Places) { $b[$p] = [byte][char]$letter }
[IO.File]::WriteAllBytes($out, $b)
Write-Host "Made $out for $Model ($($m.Name)). Check it with:  app\bhelper.exe status" -ForegroundColor Green
