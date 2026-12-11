# Publie une nouvelle version sur GitHub (les applications installées la proposeront au démarrage)
#   1. Changer le numéro dans host\VERSION
#   2. Décrire les nouveautés dans CHANGELOG.md, sous « ## <version> » (texte affiché aux utilisateurs)
#   3. Commiter, puis lancer :  powershell -ExecutionPolicy Bypass -File host\release.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$version = (Get-Content (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()

$changelog = [IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'), [Text.Encoding]::UTF8)
$m = [regex]::Match($changelog, "(?ms)^## $([regex]::Escape($version))[^\n]*\n(.*?)(?=^## |\z)")
if (-not $m.Success -or -not $m.Groups[1].Value.Trim()) { throw "Ajoutez une section « ## $version » dans CHANGELOG.md" }
$notes = $m.Groups[1].Value.Trim()

if (git status --porcelain) { throw 'Des modifications ne sont pas commitées : commitez-les avant de publier.' }
git fetch --tags --quiet
if (git tag --list "v$version") { throw "La version $version existe déjà : changez host\VERSION." }

# La construction et la publication se font sur GitHub (.github\workflows\release.yml) :
# rien n'est compilé sur ce PC (l'antivirus local bloquait l'installateur fraîchement compilé).
git tag "v$version"
git push origin HEAD --tags --quiet
if ($LASTEXITCODE -ne 0) { throw 'Échec de l''envoi vers GitHub' }
"Tag v$version envoyé : GitHub construit et publie la version (quelques minutes)."
"Suivi : gh run watch   ou   https://github.com/aucunlien34/passe-plat/actions"
