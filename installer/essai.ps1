# Essaie l'installeur sur une machine jetable de GitHub : mise à jour depuis des versions déjà publiées, un éditeur ouvert, puis désinstallation.
# Il remplace, ferme et retire le vrai CROW, et efface ses données : jamais sur un poste de travail.
param([string[]]$From = @('0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.6.0', '0.6.1', '0.6.2', '0.6.3', '0.6.4', ''))
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Réservé à une machine jetable de GitHub.' }
$out = Join-Path $PSScriptRoot 'out'
$version = ([xml](Get-Content "$PSScriptRoot\..\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$work = (New-Item "$env:RUNNER_TEMP\essai" -ItemType Directory -Force).FullName
$app = "$env:ProgramFiles\CROW"
$data = "$env:LOCALAPPDATA\CROW"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Wait-For([scriptblock]$Test, [int]$Seconds = 30) { for ($i = 0; $i -lt $Seconds * 4; $i++) { if (& $Test) { return $true }; Start-Sleep -Milliseconds 250 }; $false }
function Assert-That($Ok, [string]$What) { if (-not $Ok) { throw "Non : $What" }; Write-Host "  oui : $What" }
function Start-Setup([string]$Exe, [string]$Options) {
    $p = Start-Process $Exe "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART $Options" -PassThru
    $null = $p.Handle # sans quoi le code de sortie est perdu
    if (-not $p.WaitForExit(180000)) { throw "$(Split-Path $Exe -Leaf) ne finit pas." }
    $p.ExitCode
}
function Get-Running { Get-Process Crow -ErrorAction SilentlyContinue }

$expected = @(Get-ChildItem "$out\app" -Recurse -File | ForEach-Object { $_.FullName.Substring("$out\app\".Length) }) + 'THIRD-PARTY-NOTICES.txt', 'Assets\crow-file.ico' | Sort-Object -Unique
try {
    foreach ($old in $From) {
        Write-Host $(if ($old) { "Depuis $old" } else { 'Première installation' })
        $opens = $true
        if ($old) {
            gh release download "v$old" -R $env:GITHUB_REPOSITORY -p "CROW-$old.exe" -p SHA256SUMS.txt -D "$work\$old"
            $line = Select-String "$work\$old\SHA256SUMS.txt" -Pattern "CROW-$([regex]::Escape($old))\.exe"
            if ((Get-FileHash "$work\$old\CROW-$old.exe").Hash -ne ($line.Line -split '\s+')[0]) { throw 'Empreinte inattendue.' }
            New-Item $data -ItemType Directory | Out-Null
            '{ "FormatVersion": 1, "FirstRunDone": true, "JpegQuality": 77 }' | Set-Content "$data\settings.json" # sans la question du premier lancement
            if (-not (Test-Path $run)) { New-Item $run | Out-Null }
            Set-ItemProperty $run CROW "`"$app\Crow.exe`" --startup"
            Assert-That ((Start-Setup "$work\$old\CROW-$old.exe" '/reopen') -eq 0) "$old s'installe"
            $opens = Wait-For { Get-Running } 10
            if (-not $opens) { Write-Host '  cette machine ne laisse pas l''installeur ouvrir CROW : ouvert à la main'; Start-Process "$app\Crow.exe" '--startup' }
            Assert-That (Wait-For { Get-Running }) "$old est ouvert"
            Start-Sleep 5
            Start-Process "$app\Crow.exe" '--capture all --to editor'
            Assert-That (Wait-For { Get-ChildItem "$data\Library" -Filter *.crow -ErrorAction SilentlyContinue }) 'une capture est ouverte dans son éditeur'
            Start-Sleep 5
        }

        Assert-That ((Start-Setup "$out\CROW-$version.exe" "/reopen /LOG=`"$work\$version-depuis-$old.txt`"") -eq 0) "$version s'installe"
        $found = Get-ChildItem $app -Recurse -File | ForEach-Object { $_.FullName.Substring("$app\".Length) } | Where-Object { $_ -notlike 'unins*' } | Sort-Object
        $diff = Compare-Object $expected $found
        $diff | Format-Table | Out-String | Write-Host
        Assert-That (-not $diff) "aucun fichier en trop ni manquant ($(@($found).Count))"
        if ($opens) { Assert-That (Wait-For { Get-Running } 15) 'CROW se rouvre' } else { Start-Process "$app\Crow.exe" '--startup' }
        Assert-That (Wait-For { Select-String "$data\logs\crow.log" -Pattern "Démarrage $([regex]::Escape($version))" -Quiet -ErrorAction SilentlyContinue }) "c'est bien $version"
        Assert-That (Wait-For { Get-Process Crow.Relay -ErrorAction SilentlyContinue }) 'le relais tourne'
        if ($old) {
            Assert-That ((Get-ItemProperty $run).CROW -eq "`"$app\Crow.exe`" --startup") 'le démarrage avec Windows est gardé'
            Assert-That ((Get-Content "$data\settings.json" -Raw | ConvertFrom-Json).JpegQuality -eq 77) 'les réglages sont gardés'
            $kept = Get-ChildItem "$data\Library" -Filter *.crow
            Assert-That (@($kept).Count -eq 1) 'la capture est gardée'
            Start-Process "$app\Crow.exe" "`"$($kept.FullName)`""
            Start-Sleep 5
            Start-Process "$app\Crow.exe" "--capture all --to file --output `"$work\$old.png`""
            Assert-That (Wait-For { (Get-Item "$work\$old.png" -ErrorAction SilentlyContinue).Length -gt 1000 }) "$version capture"
        }
        Start-Sleep 3
        Assert-That (Get-Running) 'CROW tient'
        Assert-That (-not (Select-String "$data\logs\crow.log" -Pattern 'Erreur imprévue' -Quiet)) 'aucune erreur imprévue au journal'

        if ($old -eq '0.5.12') { # retour arrière : la précédente par-dessus
            Assert-That ((Start-Setup "$work\$old\CROW-$old.exe" '') -eq 0) "$old se réinstalle par-dessus"
            Start-Process "$app\Crow.exe" '--startup'
            Assert-That (Wait-For { (Select-String "$data\logs\crow.log" -Pattern 'Démarrage').Line[-1] -like "*$old*" }) "c'est bien $old"
            Assert-That ((Get-Content "$data\settings.json" -Raw | ConvertFrom-Json).JpegQuality -eq 77) 'il relit les réglages'
            Assert-That ((Get-Item $kept.FullName -ErrorAction SilentlyContinue).Length -gt 1000) 'il retrouve la capture'
            Start-Sleep 5
            Assert-That (Get-Running) 'il tient'
        }

        Start-Setup "$app\unins000.exe" '' | Out-Null
        Assert-That (Wait-For { -not (Test-Path $app) } 60) 'le dossier du programme est retiré'
        Assert-That (-not (Get-Process Crow, Crow.Relay -ErrorAction SilentlyContinue)) 'CROW et son relais sont fermés'
        Assert-That (-not (Get-ScheduledTask 'CROW*' -ErrorAction SilentlyContinue)) 'les tâches sont retirées'
        Assert-That (-not (Test-Path 'HKLM:\Software\Classes\.crow', 'HKLM:\Software\Classes\CROW.Project' | Where-Object { $_ })) 'les fichiers .crow ne sont plus associés'
        if ($old) {
            Assert-That (-not (Get-ItemProperty $run).CROW) 'le démarrage avec Windows est retiré'
            Assert-That ((Get-Item $kept.FullName -ErrorAction SilentlyContinue).Length -gt 1000) 'les captures restent'
        }
        Remove-Item $data -Recurse
    }
}
catch {
    Get-Content "$data\logs\crow.log" -ErrorAction SilentlyContinue | Select-Object -Last 40 | Write-Host
    Get-ChildItem $work -Filter "$version-*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1 | Get-Content -Tail 60 | Write-Host
    throw
}
