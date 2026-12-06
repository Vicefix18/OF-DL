# Builds the ready-to-run Windows package: release\vicefix-<version>-win-x86.zip
# Usage (from the repository root):  powershell -ExecutionPolicy Bypass -File .\empaquetar.ps1
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content 'Directory.Build.props')).Project.PropertyGroup.InformationalVersion
$name = "vicefix-$version-win-x86"
$work = Join-Path $env:TEMP "vicefix-build"
$publishDir = Join-Path $work 'publish'
$pkgDir = Join-Path $work $name

if (Test-Path $work) { Remove-Item $work -Recurse -Force }

dotnet test 'OF DL.Tests/OF DL.Tests.csproj' --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }

dotnet publish 'OF DL.Cli/OF DL.Cli.csproj' -p:WarningLevel=0 -c Release -r win-x86 `
    --self-contained true -p:PublishSingleFile=true -o $publishDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }

New-Item -ItemType Directory $pkgDir | Out-Null
# Program files (.playwright is left out: it is only needed for browser login, ~550 MB)
Copy-Item (Join-Path $publishDir 'OF DL.exe'), (Join-Path $publishDir 'e_sqlite3.dll'), `
    (Join-Path $publishDir 'rules.json') $pkgDir
Copy-Item (Join-Path $publishDir 'chromium-scripts') $pkgDir -Recurse
# Templates and instructions
Copy-Item 'paquete\*' $pkgDir -Recurse

New-Item -ItemType Directory 'release' -Force | Out-Null
$zip = Join-Path 'release' "$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $pkgDir -DestinationPath $zip -CompressionLevel Optimal
Write-Host ("Package created: {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
