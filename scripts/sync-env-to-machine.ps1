<#
.SYNOPSIS
    Recopie les variables AppSettings__* du fichier .env vers les variables d'environnement MACHINE.

.DESCRIPTION
    Le service Windows TeamsVoiceBot ne lit pas le fichier .env (réservé au développement) :
    il utilise les variables d'environnement machine. Ce script synchronise le .env vers ces
    variables, puis redémarre éventuellement le service pour appliquer la configuration.

.EXAMPLE
    .\scripts\sync-env-to-machine.ps1 -RestartService

.EXAMPLE
    .\scripts\sync-env-to-machine.ps1 -EnvFile 'C:\chemin\vers\.env' -ServiceName 'TeamsVoiceBot'
#>
[CmdletBinding()]
param(
    [string]$EnvFile = '',
    [string]$ServiceName = 'TeamsVoiceBot',
    [switch]$RestartService
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($EnvFile)) {
    $EnvFile = Join-Path $PSScriptRoot '..\src\TeamsVoiceBot\.env'
}

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Ce script doit être exécuté dans une console PowerShell administrateur."
}

$envFile = (Resolve-Path $EnvFile).Path
$count = 0
foreach ($rawLine in Get-Content $envFile -Encoding UTF8) {
    $line = $rawLine.Trim()
    if ($line.Length -eq 0 -or $line.StartsWith('#')) {
        continue
    }

    $separator = $line.IndexOf('=')
    if ($separator -lt 1) {
        continue
    }

    $name = $line.Substring(0, $separator).Trim()
    if (-not $name.StartsWith('AppSettings__')) {
        continue
    }

    $value = $line.Substring($separator + 1).Trim()
    if ($value.Length -ge 2 -and $value.StartsWith('"') -and $value.EndsWith('"')) {
        $value = $value.Substring(1, $value.Length - 2)
    }

    [Environment]::SetEnvironmentVariable($name, $value, 'Machine')
    $count++
}

Write-Host "$count variable(s) machine AppSettings__* mises à jour depuis $envFile." -ForegroundColor Green

if ($RestartService) {
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $service) {
        Write-Host "Service $ServiceName non installé : lancez d'abord .\scripts\install-service.ps1 -StartService."
        return
    }

    if ($service.Status -ne 'Stopped') {
        Write-Host "Redémarrage du service $ServiceName pour appliquer la configuration..."
        Stop-Service -Name $ServiceName -Force

        # Attend la libération complète des ports/ressources natives avant de redémarrer.
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Process -Name 'TeamsVoiceBot' -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 1
        }
        Get-Process -Name 'TeamsVoiceBot', 'piper' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    }

    Write-Host "Démarrage du service $ServiceName..."
    Start-Service -Name $ServiceName
    Start-Sleep -Seconds 3
    Get-Service -Name $ServiceName | Format-Table Name, Status, StartType -AutoSize
    Write-Host "Le préchauffage vocal (chargement du modèle Vosk + accueil) prend environ 2 à 3 minutes"
    Write-Host "après le démarrage : consultez C:\ProgramData\TeamsVoiceBot\logs\bot-AAAAMMJJ.log."
}
else {
    Write-Host "Redémarrez le service pour appliquer : Restart-Service $ServiceName"
}
