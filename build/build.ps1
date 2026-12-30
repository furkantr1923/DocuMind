<#
.SYNOPSIS
  Builds DocuMind on Windows: tests, self-contained win-x64 publish, portable ZIP and DocuMind-Setup.exe.
.NOTES
  Needs the .NET 10 SDK and NSIS 3 (winget install NSIS.NSIS).
  Usage: powershell -ExecutionPolicy Bypass -File build\build.ps1 [-SkipTests]
#>
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
function Run([scriptblock]$command) { & $command; if ($LASTEXITCODE -ne 0) { throw "Command failed: $command" } }

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$out = Join-Path (Get-Location) 'artifacts'; $app = Join-Path $out 'DocuMind'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item $app -ItemType Directory | Out-Null

if (-not $SkipTests) { Run { dotnet test tests/DocuMind.Tests -c Release } }
Run { dotnet publish src/DocuMind.App -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $app }

# Explicit install and uninstall commands for every published file
$dirs = @('') + (Get-ChildItem $app -Recurse -Directory | ForEach-Object { $_.FullName.Substring($app.Length + 1) } | Sort-Object)
$install = @('!macro InstallFiles'); $remove = @('!macro UninstallFiles')
foreach ($d in $dirs) {
  $target = if ($d) { "`$INSTDIR\$d" } else { '$INSTDIR' }
  $install += "  SetOutPath `"$target`""
  Get-ChildItem (Join-Path $app $d) -File | ForEach-Object { $install += "  File `"$($_.FullName)`"" }
}
[array]::Reverse($dirs)
foreach ($d in $dirs) {
  $target = if ($d) { "`$INSTDIR\$d" } else { '$INSTDIR' }
  Get-ChildItem (Join-Path $app $d) -File | ForEach-Object { $remove += "  Delete `"$target\$($_.Name)`"" }
  if ($d) { $remove += "  RMDir `"$target`"" }
}
[IO.File]::WriteAllLines("$out\install-files.nsh", ($install + '!macroend' + $remove + '!macroend'), (New-Object Text.UTF8Encoding $true))

$nsis = @("${env:ProgramFiles(x86)}\NSIS\makensis.exe", "$env:ProgramFiles\NSIS\makensis.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $nsis) { $nsis = (Get-Command makensis -ErrorAction Stop).Source }
Push-Location installer
try { Run { & $nsis /V2 /INPUTCHARSET UTF8 "/DVERSION=$version" "/DSOURCE=$app" "/DFILELIST=$out\install-files.nsh" "/DOUTPUT=$out\DocuMind-Setup.exe" DocuMind.nsi } } finally { Pop-Location }
Compress-Archive $app "$out\DocuMind-$version-portable-win-x64.zip"
Remove-Item "$out\install-files.nsh"
Get-ChildItem $out -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object { "$((Get-FileHash $_.FullName).Hash.ToLower())  $($_.Name)" } | Set-Content "$out\SHA256SUMS.txt"
Get-ChildItem $out
