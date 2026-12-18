# Installe ou retire le relais administrateur de CROW (ARCH § 5). À lancer en administrateur.
# Avant l'installation, compiler le relais sans droits particuliers :
#   dotnet publish src/Crow.Relay -c Release   (vswhere.exe doit être dans le PATH)
# Usage : relay.ps1 [-Remove]
param([switch]$Remove)
$ErrorActionPreference = 'Stop'

$me = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$me).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'À lancer en administrateur.' }

$dir = Join-Path $env:ProgramFiles 'CROW'
$exe = Join-Path $dir 'Crow.Relay.exe'
$task = 'CROW relais'

# Arrêt et retrait de l'installation précédente, s'il y en a une.
Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
$running = Get-Process Crow.Relay -ErrorAction SilentlyContinue | Where-Object Path -eq $exe
$running | Stop-Process -Force
$running | Wait-Process -Timeout 10 # sinon le fichier est encore verrouillé
if (Test-Path $exe) { Remove-Item $exe }
if ($Remove) {
    if ((Test-Path $dir) -and -not (Get-ChildItem $dir)) { Remove-Item $dir }
    Write-Output 'Relais retiré.'
    return
}

$source = Join-Path $PSScriptRoot '..\src\Crow.Relay\bin\Release\net10.0-windows\win-x64\publish\Crow.Relay.exe'
if (-not (Test-Path $source)) { throw "Relais non compilé : $source" }
# Program Files n'est modifiable qu'en administrateur : un programme ordinaire ne peut pas remplacer le relais.
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item $source $exe

# À l'ouverture de session de cet utilisateur, avec ses droits administrateur, sans limite de durée et à priorité normale.
$action = New-ScheduledTaskAction -Execute $exe
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $me.Name
$principal = New-ScheduledTaskPrincipal -UserId $me.Name -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -Priority 4 -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Principal $principal -Settings $settings | Out-Null
Start-ScheduledTask -TaskName $task
Write-Output "Relais installé : $exe"
