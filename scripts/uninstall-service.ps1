<#
.SYNOPSIS
    Arrête et supprime le service Windows TeamsVoiceBot.

.EXAMPLE
    .\scripts\uninstall-service.ps1

.EXAMPLE
    .\scripts\uninstall-service.ps1 -RemoveFiles -InstallDir 'C:\Program Files\TeamsVoiceBot'
#>
[CmdletBinding()]
param(
    [string]$ServiceName = 'TeamsVoiceBot',
    [string]$InstallDir = 'C:\Program Files\TeamsVoiceBot',
    [switch]$RemoveFiles
)

$ErrorActionPreference = 'Stop'

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $service) {
    Write-Host "Le service $ServiceName n'existe pas."
}
else {
    if ($service.Status -ne 'Stopped') {
        Write-Host "Arrêt du service $ServiceName ..."
        Stop-Service -Name $ServiceName -Force
        Start-Sleep -Seconds 2
    }

    & sc.exe delete $ServiceName | Out-Null
    Write-Host "Service $ServiceName supprimé." -ForegroundColor Green
}

if ($RemoveFiles) {
    if (Test-Path $InstallDir) {
        Remove-Item -Path $InstallDir -Recurse -Force
        Write-Host "Dossier $InstallDir supprimé."
    }
    Write-Host "Pensez à supprimer les variables machine AppSettings__* si vous ne les utilisez plus :"
    Write-Host '  reg query "HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment" /f AppSettings__'
}
