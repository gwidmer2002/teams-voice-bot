<#
.SYNOPSIS
    Publie TeamsVoiceBot et l'installe comme service Windows.

.DESCRIPTION
    À exécuter dans une console PowerShell administrateur, depuis le dépôt.
    Le script :
      1. (optionnel) publie l'application en Release dans le dossier d'installation ;
      2. crée (ou met à jour) le service Windows « TeamsVoiceBot » (démarrage automatique) ;
      3. configure la relance automatique en cas d'arrêt anormal.

    La configuration (AppSettings__*) doit être fournie via les variables d'environnement
    machine ou via le fichier appsettings.json du dossier d'installation.
    Le service n'est démarré que si -StartService est précisé (pour laisser le temps de configurer).

.EXAMPLE
    .\scripts\install-service.ps1 -StartService

.EXAMPLE
    .\scripts\install-service.ps1 -InstallDir 'D:\Apps\TeamsVoiceBot' -SkipPublish -StartService
#>
[CmdletBinding()]
param(
    [string]$InstallDir = 'C:\Program Files\TeamsVoiceBot',
    [string]$ServiceName = 'TeamsVoiceBot',
    [string]$Configuration = 'Release',
    [switch]$SkipPublish,
    [switch]$StartService
)

$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Ce script doit être exécuté dans une console PowerShell administrateur."
}

$project = Join-Path $PSScriptRoot '..\src\TeamsVoiceBot\TeamsVoiceBot.csproj'
$project = (Resolve-Path $project).Path

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne 'Stopped') {
    Write-Host "Arrêt du service $ServiceName en cours..."
    Stop-Service -Name $ServiceName -Force
}

# Attend la sortie complète du processus (la plateforme média native peut mettre du temps à se libérer)
# puis force le nettoyage d'un éventuel processus résiduel ou de Piper avant de republier/démarrer.
$deadline = (Get-Date).AddSeconds(120)
while ((Get-Process -Name 'TeamsVoiceBot' -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 1
}
Get-Process -Name 'TeamsVoiceBot', 'piper' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

if (-not $SkipPublish) {
    Write-Host "Publication de TeamsVoiceBot ($Configuration) vers $InstallDir ..."
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    # -r win-x64 --self-contained false : ne publie que les binaires natifs Windows x64 (~120 Mo au lieu de ~340 Mo).
    & dotnet publish $project -c $Configuration -r win-x64 --self-contained false -o $InstallDir --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "La publication a échoué (code $LASTEXITCODE)."
    }
}

$exePath = Join-Path $InstallDir 'TeamsVoiceBot.exe'
if (-not (Test-Path $exePath)) {
    throw "Exécutable introuvable : $exePath. Lancez le script sans -SkipPublish ou vérifiez -InstallDir."
}

# Dossiers de travail attendus par la plateforme média (cache ECS) : le compte du service doit pouvoir y écrire.
# Le service tourne par défaut en LocalSystem, qui dispose de tous les droits sur le dossier d'installation.

if ($existing) {
    Write-Host "Mise à jour de la description du service $ServiceName."
    & sc.exe config $ServiceName binPath= "`"$exePath`"" start= auto DisplayName= "Teams Voice Bot (Microsoft Graph Real-Time Media)" | Out-Null
} else {
    Write-Host "Création du service $ServiceName ..."
    & sc.exe create $ServiceName binPath= "`"$exePath`"" start= auto DisplayName= "Teams Voice Bot (Microsoft Graph Real-Time Media)" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Création du service impossible (code $LASTEXITCODE)."
    }
}

& sc.exe description $ServiceName "Bot vocal Microsoft Teams (Microsoft Graph Real-Time Media). Mode, clés et certificats via AppSettings__* (variables machine) ou appsettings.json." | Out-Null
# Relance automatique en cas d'arrêt anormal : 5 s, 15 s, puis 60 s.
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
# Ne pas s'arrêter lors d'un arrêt « propre » de Windows (laisse le temps de terminer les appels).
& sc.exe failureflag $ServiceName 1 | Out-Null

Write-Host ""
Write-Host "Service '$ServiceName' installé (démarrage automatique)." -ForegroundColor Green
Write-Host "Exécutable : $exePath"
Write-Host ""
Write-Host "Configuration :" -ForegroundColor Cyan
Write-Host "  - Variables d'environnement MACHINE (recommandé) :"
Write-Host '      setx /M AppSettings__AadAppId "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx"'
Write-Host '      setx /M AppSettings__AadAppSecret "..."'
Write-Host '      ... (voir README.md pour la liste complète)'
Write-Host "  - ou section AppSettings de $InstallDir\appsettings.json"
Write-Host "  Les variables machine ne sont visibles par le service qu'après redémarrage de celui-ci."
Write-Host ""
Write-Host "Pensez à autoriser les ports entrants : TCP 443 (signalisation) et TCP/UDP 8445 (média)."

if ($StartService) {
    Write-Host ""
    Write-Host "Démarrage du service $ServiceName ..."
    Start-Service -Name $ServiceName
    Start-Sleep -Seconds 3
    Get-Service -Name $ServiceName | Format-Table Name, Status, StartType -AutoSize
    Write-Host "Vérifiez les journaux (Observateur d'événements > Journaux Windows > Application, source '$ServiceName') et https://<ServiceDnsName>/health."
}
else {
    Write-Host ""
    Write-Host "Une fois la configuration renseignée, démarrez le service : Start-Service $ServiceName"
}
