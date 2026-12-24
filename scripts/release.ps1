<#
.SYNOPSIS
    Publie une nouvelle version de TeamsVoiceBot (SemVer) : csproj, tests, commit, tag, push et release GitHub.

.DESCRIPTION
    Prérequis :
      - être sur la branche main, avec git et gh authentifié (gh auth login) ;
      - avoir rédigé la section « ## [X.Y.Z] - AAAA-MM-JJ » dans CHANGELOG.md.

    Le script :
      1. vérifie le format de version et la présence de la section dans CHANGELOG.md ;
      2. met à jour Version / AssemblyVersion / FileVersion / InformationalVersion dans le csproj ;
      3. exécute les tests (sauf -SkipTests) ;
      4. crée le commit « chore(release): vX.Y.Z », le tag annoté vX.Y.Z, pousse main et le tag ;
      5. crée la release GitHub avec les notes extraites de CHANGELOG.md.

.EXAMPLE
    .\scripts\release.ps1 -Version 1.1.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version invalide '$Version' : format attendu MAJOR.MINEUR.CORRECTIF (ex. 1.1.0)."
}

$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

# Chemins des outils (git / gh installés via winget, dotnet dans Program Files)
foreach ($dir in 'C:\Program Files\Git\cmd', 'C:\Program Files\GitHub CLI', 'C:\Program Files\dotnet') {
    if ((Test-Path $dir) -and ($env:Path -notlike "*$dir*")) { $env:Path = "$dir;$env:Path" }
}

$changelog = Join-Path $root 'CHANGELOG.md'
$csproj = Join-Path $root 'src\TeamsVoiceBot\TeamsVoiceBot.csproj'
$tag = "v$Version"

if (-not (Select-String -Path $changelog -Pattern "^## \[$([regex]::Escape($Version))\]" -Quiet)) {
    throw "Aucune section '## [$Version]' dans CHANGELOG.md : rédigez les notes de version avant de publier."
}

$branch = (& git rev-parse --abbrev-ref HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $branch -ne 'main') {
    throw "Branche courante '$branch' : placez-vous sur 'main' avant de publier une version."
}

if ((& git tag --list $tag)) {
    throw "Le tag $tag existe déjà : choisissez un nouveau numéro de version."
}

# 1) Mise à jour du csproj
$content = [IO.File]::ReadAllText($csproj)
$parts = $Version -split '\.'
$fourParts = "$($parts[0]).$($parts[1]).$($parts[2]).0"
$content = [regex]::Replace($content, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
$content = [regex]::Replace($content, '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$fourParts</AssemblyVersion>")
$content = [regex]::Replace($content, '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$fourParts</FileVersion>")
$content = [regex]::Replace($content, '<InformationalVersion>[^<]+</InformationalVersion>', "<InformationalVersion>$Version</InformationalVersion>")
[IO.File]::WriteAllText($csproj, $content, (New-Object Text.UTF8Encoding($false)))
Write-Host "csproj mis à jour : version $Version" -ForegroundColor Cyan

# 2) Tests
if (-not $SkipTests) {
    Write-Host "Exécution des tests..."
    & dotnet test (Join-Path $root 'tests\TeamsVoiceBot.Tests\TeamsVoiceBot.Tests.csproj') --nologo -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "Les tests ont échoué : publication annulée (csproj modifié, rien n'a été commité)."
    }
}

# 3) Commit + tag + push
& git add -A
& git commit -m "chore(release): $tag"
if ($LASTEXITCODE -ne 0) {
    throw "Échec du commit (rien à commiter ?)."
}

& git tag -a $tag -m "TeamsVoiceBot $tag"
if ($LASTEXITCODE -ne 0) { throw "Échec de la création du tag $tag." }

& git push origin main
if ($LASTEXITCODE -ne 0) { throw "Échec du push de main." }
& git push origin $tag
if ($LASTEXITCODE -ne 0) { throw "Échec du push du tag $tag." }

# 4) Notes de version extraites de CHANGELOG.md
$lines = Get-Content $changelog -Encoding UTF8
$start = -1
$end = $lines.Count
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match "^## \[$([regex]::Escape($Version))\]") {
        $start = $i + 1
        continue
    }
    if ($start -ge 0 -and $lines[$i] -match '^## \[') {
        $end = $i
        break
    }
}
$notes = ($lines[$start..($end - 1)] -join "`n").Trim()
$notesFile = Join-Path $env:TEMP "teamsvoicebot-release-$Version.md"
[IO.File]::WriteAllText($notesFile, $notes, (New-Object Text.UTF8Encoding($false)))

# 5) Release GitHub
& gh release create $tag --title "TeamsVoiceBot $tag" --notes-file $notesFile
if ($LASTEXITCODE -ne 0) {
    throw "Tag poussé, mais création de la release GitHub impossible (vérifiez gh auth status)."
}
Remove-Item $notesFile -Force -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "Release $tag publiée sur GitHub." -ForegroundColor Green
Write-Host "Déployez sur le serveur : .\scripts\install-service.ps1 -StartService"
