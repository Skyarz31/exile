<#
  Prépare les fichiers à publier à côté d'Exile.exe (repris de Terminus).
  Usage :  powershell -ExecutionPolicy Bypass -File tools\release-files.ps1 -Folder dist -Version 0.9.0
  Écrit dans ce dossier :
    SHA256SUMS.txt      "<sha256>  Exile.exe" : l'appli vérifie le fichier avec cette somme avant de l'installer
    release-notes.json  {"en": "...", "fr": "..."}, lu depuis release-notes\<version>\<langue>.md
#>
param([Parameter(Mandatory)][string]$Folder, [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$Folder = (Resolve-Path $Folder).Path
$exe = Join-Path $Folder 'Exile.exe'
$utf8 = New-Object System.Text.UTF8Encoding $false

$inside = (Get-Item $exe).VersionInfo.ProductVersion
if ($inside -ne $Version) { throw "Exile.exe annonce la version $inside, pas $Version : change App.Version dans app\MainWindow.cs" }

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $Folder 'SHA256SUMS.txt'), "$hash  Exile.exe`n", $utf8)

$notes = [ordered]@{}
Get-ChildItem (Join-Path $root "release-notes\$Version") -Filter *.md | Sort-Object Name | ForEach-Object { $notes[$_.BaseName] = [IO.File]::ReadAllText($_.FullName).Trim() }
if (-not $notes.Contains('en')) { throw "release-notes\$Version\en.md est obligatoire : c'est le texte de la version sur GitHub, et celui des langues sans traduction" }
[IO.File]::WriteAllText((Join-Path $Folder 'release-notes.json'), ($notes | ConvertTo-Json), $utf8)
Write-Host "Exile.exe $Version $hash ; notes : $($notes.Keys -join ', ')"
