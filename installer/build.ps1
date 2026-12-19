# Compile l'installeur de CROW : installer/out/CROW-<version>.exe
# Il faut Inno Setup 6, et vswhere.exe pour le relais en code natif.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $PSScriptRoot 'out'
$app = Join-Path $out 'app'
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 est absent.' }
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

if (Test-Path $app) { Remove-Item $app -Recurse } # aucun reste d'une compilation précédente dans l'installeur
dotnet publish "$root\src\Crow" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o $app -v q -nologo
if ($LASTEXITCODE) { throw 'CROW ne compile pas.' }
dotnet publish "$root\src\Crow.Relay" -c Release -o "$out\relay" -v q -nologo
if ($LASTEXITCODE) { throw 'Le relais ne compile pas.' }
Copy-Item "$out\relay\Crow.Relay.exe" $app
$net = ((Get-Content "$app\Crow.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
Copy-Item "$env:USERPROFILE\.nuget\packages\microsoft.netcore.app.runtime.win-x64\$net\THIRD-PARTY-NOTICES.TXT" "$app\DOTNET-THIRD-PARTY-NOTICES.txt"

$version = (Get-Item "$app\Crow.exe").VersionInfo.FileVersion -replace '\.0$'
& $iscc /Q "/DVersion=$version" "$PSScriptRoot\crow.iss"
if ($LASTEXITCODE) { throw 'Inno Setup a échoué.' }
Get-Item "$out\CROW-$version.exe"
