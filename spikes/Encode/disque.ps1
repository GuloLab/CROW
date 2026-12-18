# Exécuté en administrateur : crée un disque virtuel de 300 Mo, attend le signal de fin, puis le supprime.
param([string]$Dir, [string]$Letter)
$vhd = Join-Path $Dir 'plein.vhdx'; $log = Join-Path $Dir 'disque.log'
try {
  "create vdisk file=`"$vhd`" maximum=300 type=fixed`nattach vdisk`ncreate partition primary`nformat fs=ntfs quick label=CROWTEST`nassign letter=$Letter" | Set-Content "$Dir\creer.txt" -Encoding ascii
  diskpart /s "$Dir\creer.txt" | Out-File $log -Encoding utf8
  if ($LASTEXITCODE -eq 0) { New-Item "$Dir\disque.pret" -ItemType File -Force | Out-Null }
  $limit = (Get-Date).AddMinutes(15)
  while (-not (Test-Path "$Dir\disque.fin") -and (Get-Date) -lt $limit) { Start-Sleep 1 }
} finally {
  "select vdisk file=`"$vhd`"`ndetach vdisk" | Set-Content "$Dir\retirer.txt" -Encoding ascii
  diskpart /s "$Dir\retirer.txt" | Out-File $log -Append -Encoding utf8
  Remove-Item $vhd -Force
}
