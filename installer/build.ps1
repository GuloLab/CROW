# Compile l'installeur de CROW : installer/out/CROW-<version>.exe
# Il faut Inno Setup 6, et vswhere.exe pour le relais en code natif.
# -Rust : avec le programme de rust/, qui n'est pas encore publié (docs/PLAN-RUST.md).
param([switch]$Rust)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $PSScriptRoot 'out'
$app = Join-Path $out 'app'
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 est absent.' }
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

$version = ([xml](Get-Content "$root\Directory.Build.props" -Raw -Encoding utf8)).Project.PropertyGroup.Version
if (-not (Select-String "$root\CHANGELOG.md" -Pattern "^## $([regex]::Escape($version)) " -Quiet)) { throw "CHANGELOG.md ne dit rien de la version $version." }
$tagged = git -C $root tag --list "v$version" --format '%(if)%(*objectname)%(then)%(*objectname)%(else)%(objectname)%(end)'
if ($tagged -and $tagged -ne (git -C $root rev-parse HEAD)) { throw "La version $version est déjà sortie : augmenter le numéro dans Directory.Build.props." }

if (Test-Path $app) { Remove-Item $app -Recurse } # aucun reste d'une compilation précédente dans l'installeur
if ($Rust) {
    if (Select-String "$root\rust\app\src\names.rs" -Pattern 'TRIAL: bool = true' -Quiet) { throw "La version d'essai ne remplace pas CROW : passer names::TRIAL à false (docs/PLAN-RUST.md, L10)." }
    Push-Location "$root\rust" # rust-toolchain.toml y choisit le compilateur
    $target = (cargo metadata --locked --no-deps --format-version 1 | ConvertFrom-Json).target_directory
    cargo build --locked --release -p crow-app
    Pop-Location
    if ($LASTEXITCODE) { throw 'CROW ne compile pas.' }
    New-Item $app -ItemType Directory | Out-Null
    Copy-Item "$target\release\Crow.exe" $app
    # Skia n'existe pas déjà compilé avec cette bibliothèque incluse : elle est livrée à côté, comme Microsoft l'autorise.
    $vs = & vswhere.exe -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    $crt = Get-ChildItem "$vs\VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT" | Select-Object -Last 1
    Copy-Item "$crt\msvcp140.dll", "$crt\vcruntime140.dll", "$crt\vcruntime140_1.dll" $app
    & "$root\rust\tools\notices.ps1" "$app\RUST-THIRD-PARTY-NOTICES.txt"
    Copy-Item "$root\rust\notices\SKIA-THIRD-PARTY-NOTICES.txt" $app
}
else {
    dotnet publish "$root\src\Crow" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o $app -v q -nologo
    if ($LASTEXITCODE) { throw 'CROW ne compile pas.' }
}
dotnet publish "$root\src\Crow.Relay" -c Release -o "$out\relay" -v q -nologo
if ($LASTEXITCODE) { throw 'Le relais ne compile pas.' }
Copy-Item "$out\relay\Crow.Relay.exe" $app
if (-not $Rust) {
$net = ((Get-Content "$app\Crow.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
Copy-Item "$env:USERPROFILE\.nuget\packages\microsoft.netcore.app.runtime.win-x64\$net\THIRD-PARTY-NOTICES.TXT" "$app\DOTNET-THIRD-PARTY-NOTICES.txt"
$skia = ([xml](Get-Content "$root\src\Crow\Crow.csproj" -Raw -Encoding utf8)).SelectSingleNode("//PackageReference[@Include='SkiaSharp']").Version
Copy-Item "$env:USERPROFILE\.nuget\packages\skiasharp.nativeassets.win32\$skia\THIRD-PARTY-NOTICES.txt" "$app\SKIA-THIRD-PARTY-NOTICES.txt"
Remove-Item "$app\libSkiaSharp.pdb" # 97 Mo, pour les seuls auteurs de Skia
}

$options = @("/DVersion=$version") + $(if ($Rust) { '/DRust' })
& $iscc /Q $options "$PSScriptRoot\crow.iss"
if ($LASTEXITCODE) { throw 'Inno Setup a échoué.' }
Get-Item "$out\CROW-$version.exe"
