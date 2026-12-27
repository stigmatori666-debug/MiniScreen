# Собирает папку out\app со всем, что нужно программе без установленного .NET.
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$app = Join-Path $root 'out\app'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish (Join-Path $root 'MiniScreen.csproj') -c Release -r win-x64 --self-contained true -p:Version=$Version -o $app --nologo
if ($LASTEXITCODE) { throw 'Сборка не удалась' }
Copy-Item (Join-Path $root 'web') $app -Recurse -Force
New-Item -ItemType Directory -Force (Join-Path $app 'device'), (Join-Path $app 'themes\layouts') | Out-Null
Copy-Item (Join-Path $root 'device\cast') (Join-Path $app 'device')
Copy-Item (Join-Path $root 'themes\layouts\*.json') (Join-Path $app 'themes\layouts')
Set-Content (Join-Path $app 'installed.txt') $Version
