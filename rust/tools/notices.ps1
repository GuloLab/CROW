# Écrit les licences des crates livrées dans le programme : notices.ps1 <fichier de sortie> [système visé]
param([Parameter(Mandatory)][string]$To, [string]$Target = 'x86_64-pc-windows-msvc')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    $all = (cargo metadata --locked --format-version 1 --filter-platform $Target | ConvertFrom-Json).packages
    $used = cargo tree --locked -p crow-app --target $Target -e normal --prefix none -f '{p}' | ForEach-Object { ($_ -split ' ')[0..1] -join ' ' } | Sort-Object -Unique
    if ($LASTEXITCODE) { throw 'Dépendances illisibles.' }
} finally { Pop-Location }
$text = New-Object Text.StringBuilder
[void]$text.AppendLine("Bibliothèques Rust livrées avec CROW.`r`n")
$seen = @{} # un même texte sert à beaucoup de crates
foreach ($p in $all | Where-Object { "$($_.name) v$($_.version)" -in $used -and $_.source } | Sort-Object name, version) {
    $files = Get-ChildItem (Split-Path $p.manifest_path) -File | Where-Object { $_.Name -match '^(LICEN[CS]E|COPYING|NOTICE|COPYRIGHT)' }
    [void]$text.AppendLine("=== $($p.name) $($p.version) — $($p.license)`r`n$($p.repository)")
    foreach ($f in $files) {
        $words = (Get-Content $f.FullName -Raw -Encoding utf8).Trim()
        if ($seen[$words]) { [void]$text.AppendLine("$($f.Name) : même texte que pour $($seen[$words])."); continue }
        $seen[$words] = "$($p.name) $($p.version)"
        [void]$text.AppendLine("`r`n$words")
    }
    [void]$text.AppendLine('')
}
[IO.File]::WriteAllText($To, $text.ToString(), (New-Object Text.UTF8Encoding $true))
