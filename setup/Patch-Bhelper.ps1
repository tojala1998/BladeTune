# Patch-Bhelper.ps1  -  makes bhelper v0.8.2 accept a Blade 16 (2023) with another colour/region letter.
# bhelper knows the 2023 Blade 16 only as RZ09-0483T. Same laptop, other letter (such as RZ09-0483U)? Then it says the model
# is not supported. This changes that one letter in a COPY of the file; your download stays as it is.
#
#   powershell -ExecutionPolicy Bypass -File setup\Patch-Bhelper.ps1 -Source "C:\path\to\bhelper.exe" -Model RZ09-0483U
#
# Only for the RZ09-0483 family. Another Blade generation needs real support in razer-laptop-tools (see its README):
# the wrong model definition could send the wrong commands to your laptop.
param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][ValidatePattern('^RZ09-0483[A-Z]$')][string]$Model)
$ErrorActionPreference = 'Stop'
$known  = 'C7B888EED0967671C02B53E9FD72846F6B4A1EA6E4AB4666E507EDAB16D9FFA5'   # bhelper.exe v0.8.2 for Windows
$places = 493828, 2133393                                                     # the letter in the model check, and in the model name
$out    = Join-Path (Split-Path -Parent $PSScriptRoot) 'app\bhelper.exe'

if ((Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash -ne $known) { throw 'This is not the original bhelper.exe v0.8.2 for Windows, so nothing was changed.' }
if (Test-Path -LiteralPath $out) { throw "$out is already there. Remove it first if you want to make a new one." }
$b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Source).ProviderPath)
foreach ($p in $places) { if ($b[$p] -ne [byte][char]'T') { throw "Unexpected contents at $p, so nothing was changed." } }
foreach ($p in $places) { $b[$p] = [byte][char]$Model[-1] }
[IO.File]::WriteAllBytes($out, $b)
Write-Host "Made $out for $Model. Check it with:  app\bhelper.exe status" -ForegroundColor Green
