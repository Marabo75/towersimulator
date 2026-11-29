# Builds the release files into dist\:
#   TowerSim-win-x64.zip  portable, framework-dependent (needs the .NET 10 runtime)
#   TowerSim-Setup.exe    installer, self-contained (no runtime needed), per-user install
# Usage: powershell -ExecutionPolicy Bypass -File installer\build-release.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml]$proj = Get-Content (Join-Path $root 'TowerSim.csproj')
$ver = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$dist = Join-Path $root 'dist'
$tmp = Join-Path $dist 'tmp'
if (Test-Path $tmp) { Remove-Item -Recurse -Force $tmp }
New-Item -ItemType Directory -Force $tmp | Out-Null

Write-Host "TowerSim $ver"
dotnet publish (Join-Path $root 'TowerSim.csproj') -c Release -r win-x64 --self-contained false -o (Join-Path $tmp 'portable') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'publish (portable) failed' }
dotnet publish (Join-Path $root 'TowerSim.csproj') -c Release -r win-x64 --self-contained true -o (Join-Path $tmp 'full') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'publish (self-contained) failed' }

$zip = Join-Path $dist 'TowerSim-win-x64.zip'
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $tmp 'portable\*') -DestinationPath $zip

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found' }
& $iscc "/DAppVer=$ver" "/DSrcDir=$(Join-Path $tmp 'full')" "/O$dist" (Join-Path $PSScriptRoot 'TowerSim.iss') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }

Remove-Item -Recurse -Force $tmp
Get-ChildItem $dist | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
