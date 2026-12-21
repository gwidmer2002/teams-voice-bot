<#
.SYNOPSIS
    Lance TeamsVoiceBot en console (développement), avec la sortie dupliquée dans bot-console.log.

.DESCRIPTION
    - Charge le .env (ASPNETCORE_ENVIRONMENT=Development) en se plaçant dans le dossier du projet.
    - -VerboseLogging active les journaux détaillés de TeamsVoiceBot (Trace) et du Media Platform (Information).

.EXAMPLE
    .\scripts\run-console.ps1 -VerboseLogging
#>
[CmdletBinding()]
param(
    [switch]$VerboseLogging
)

$ErrorActionPreference = 'Stop'
$projectDir = Join-Path $PSScriptRoot '..\src\TeamsVoiceBot'
$exe = Join-Path $projectDir 'bin\Debug\net10.0\TeamsVoiceBot.exe'
$logFile = Join-Path $PSScriptRoot '..\bot-console.log'

if (-not (Test-Path $exe)) {
    throw "Exécutable introuvable : $exe. Compilez d'abord : dotnet build `"$projectDir`""
}

Set-Location $projectDir
$env:ASPNETCORE_ENVIRONMENT = 'Development'

if ($VerboseLogging) {
    $env:Logging__LogLevel__TeamsVoiceBot = 'Trace'
    $env:Logging__LogLevel__TeamsVoiceBot.Bot.BotMediaLogger = 'Information'
    Write-Host "Journaux détaillés activés (TeamsVoiceBot=Trace, Media Platform=Information)." -ForegroundColor Yellow
}

$resolvedLog = Resolve-Path $logFile -ErrorAction SilentlyContinue
$displayLog = if ($resolvedLog) { $resolvedLog.Path } else { $logFile }
Write-Host "Log : $displayLog" -ForegroundColor Cyan
& $exe 2>&1 | Tee-Object -FilePath $logFile
