[Console]::OutputEncoding = [Text.Encoding]::UTF8
$out = 'f:\CROW\spikes\Encode\out'; $exe = 'f:\CROW\spikes\Encode\bin\Release\net10.0-windows10.0.26100.0\Encode.exe'
New-Item $out -ItemType Directory -Force | Out-Null
function Run-Record($file, $sec, $enc, $fmt, $min = 0) { & $exe enregistre $file $sec $enc $fmt $min | Where-Object { $_ -notmatch '^t=' } }
function Run-Killed($file, $sec, $fmt) {
  $p = Start-Process $exe -ArgumentList "enregistre $file 900 materiel $fmt" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$out\tue.log"
  while (-not (Select-String -Path "$out\tue.log" -Pattern "^t=$sec " -Quiet) -and -not $p.HasExited) { Start-Sleep -Milliseconds 200 }
  $p.Kill(); $p.WaitForExit(); "tué à : $(Get-Content "$out\tue.log" -Tail 1)"; Start-Sleep 1
  & $exe verifie $file
}
"=== Disque plein"
$used = (Get-PSDrive -PSProvider FileSystem).Name; $L = 'R','S','T','U','V','W' | Where-Object { $_ -notin $used } | Select-Object -First 1
try {
  Start-Process powershell -Verb RunAs -WindowStyle Hidden -ErrorAction Stop -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"f:\CROW\spikes\Encode\disque.ps1`" -Dir `"$out`" -Letter $L"
  for ($i = 0; $i -lt 60 -and -not (Test-Path "$out\disque.pret"); $i++) { Start-Sleep 1 }
  if (Test-Path "$out\disque.pret") {
    "disque virtuel ${L}: prêt"
    foreach ($t in @(@('fmp4', 0), @('mp4', 0), @('fmp4', 100))) {
      "--- $($t[0]), seuil $($t[1]) Mo"; $f = "${L}:\plein.mp4"
      Run-Record $f 240 materiel $t[0] $t[1]; & $exe verifie $f; Remove-Item $f -Force
    }
  } else { "disque virtuel non créé"; Get-Content "$out\disque.log" -ErrorAction SilentlyContinue }
} catch { "disque virtuel refusé : $($_.Exception.Message)" } finally { New-Item "$out\disque.fin" -ItemType File -Force | Out-Null }
"=== Arrêt brutal à 5 min, fragmenté"; Run-Killed "$out\tue-fmp4.mp4" 300 fmp4
"=== Arrêt brutal à 1 min, MP4 classique (témoin)"; Run-Killed "$out\tue-mp4.mp4" 60 mp4
foreach ($e in 'materiel', 'logiciel') { "=== 10 minutes, $e"; $f = "$out\long-$e.mp4"; Run-Record $f 600 $e fmp4; & $exe verifie $f }
"=== Terminé"
exit 0
