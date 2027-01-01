# Joue les scénarios livrés sur un bureau invisible : jouer.ps1 [-Only editeur/*]. Compile d'abord CROW et le Pilote ; un quart d'heure pour tout.
param([string]$Only = '*')
$ErrorActionPreference = 'Stop'
$work = Join-Path ([IO.Path]::GetTempPath()) "crow-pilote-$PID" # hors du dépôt : un essai écrit à côté de son scénario
Push-Location (Split-Path (Split-Path $PSScriptRoot))
try {
    cargo build --locked -p crow-app
    if ($LASTEXITCODE) { throw 'CROW ne compile pas.' }
    $crow = (cargo metadata --locked --no-deps --format-version 1 | ConvertFrom-Json).target_directory + '\debug\Crow.exe'
} finally { Pop-Location }
dotnet build "$PSScriptRoot\Pilote.csproj" -c Release -o "$work\pilote" "-p:BaseIntermediateOutputPath=$work\obj\" -v q -nologo
if ($LASTEXITCODE) { throw 'Le Pilote ne compile pas.' }

$failed = 0
foreach ($group in Get-ChildItem "$PSScriptRoot\scenarios" -Directory) {
    $all = Get-ChildItem $group.FullName -Filter *.txt | Where-Object { $_.Name -notlike 'mode-*' -and "$($group.Name)/$($_.BaseName)" -like $Only }
    if (-not $all) { continue }
    Copy-Item $group.FullName $work -Recurse
    Copy-Item $crow "$work\$($group.Name)"
    Push-Location "$work\$($group.Name)"
    $server = $null
    try {
        if (Test-Path serveur.py) { Copy-Item mode-absent.txt mode.txt; $server = Start-Process python serveur.py -PassThru -WindowStyle Hidden; while (-not (Test-Path serveur.txt)) { Start-Sleep -Milliseconds 100 } } # une fausse page de GitHub
        foreach ($s in $all) {
            $folder = @()
            if (Test-Path petite) { # une petite bibliothèque, neuve à chaque fois
                if (Test-Path travail) { Remove-Item travail -Recurse }
                Copy-Item petite travail -Recurse
                '{"SchemaVersion":1,"FirstRunDone":true}' | Set-Content travail\settings.json -Encoding ascii
                $folder = @('travail')
            }
            $said = & "$work\pilote\Pilote.exe" Crow.exe $s.Name $folder
            $code = $LASTEXITCODE
            "{0} {1}/{2}" -f $(if ($code) { 'RATÉ ' } else { 'ok   ' }), $group.Name, $s.BaseName
            if ($code) { $failed++; $said | Where-Object { $_ -match 'ÉCHEC' } }
        }
    } finally { Pop-Location; if ($server) { Stop-Process $server } }
}
"$failed échec(s). Images et traces : $work"
exit $failed
