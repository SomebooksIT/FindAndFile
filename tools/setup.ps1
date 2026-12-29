# Crea dist\FindAndFile-Setup.exe. Serve Inno Setup 7: winget install --id JRSoftware.InnoSetup.7 --exact
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$app = "$root\dist\app"
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Manca Inno Setup 7: winget install --id JRSoftware.InnoSetup.7 --exact' }

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish "$root\src\Scatto" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:DebugType=none -o $app
if ($LASTEXITCODE) { throw 'La pubblicazione è fallita' }

# l'app contiene .NET: vanno distribuite anche le sue licenze
$dotnet = Split-Path (Get-Command dotnet).Source
New-Item -ItemType Directory -Force "$app\licenze\dotnet" | Out-Null
Copy-Item "$dotnet\LICENSE.txt", "$dotnet\ThirdPartyNotices.txt" "$app\licenze\dotnet"

& $iscc /Q "$root\setup\FindAndFile.iss"
if ($LASTEXITCODE) { throw 'La creazione del file di installazione è fallita' }
Get-Item "$root\dist\FindAndFile-Setup.exe" | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
