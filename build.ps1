<#
  Compile Exile.exe SANS RIEN INSTALLER : utilise le compilateur C# déjà présent dans Windows.
  Usage :  powershell -ExecutionPolicy Bypass -File build.ps1
  Résultat : Exile.exe (à la racine du projet)
  -Out, -Main et -Extra servent aux tests : autre fichier de sortie, autre point d'entrée, fichier de test en plus.
#>
param([string]$Out, [string]$Main, [string[]]$Extra = @())
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8   # accents corrects dans la console
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe introuvable : $csc" }
$test = [bool]$Main
if (-not $Out) { $Out = Join-Path $root 'Exile.exe' }

# Si l'appli est ouverte, Windows interdit de l'écraser mais autorise à la renommer : on l'écarte, la nouvelle prend sa place.
if (Test-Path $Out) {
    try { Remove-Item $Out -Force -ErrorAction Stop }
    catch {
        $old = "$Out.old"
        Remove-Item $old -Force -ErrorAction SilentlyContinue
        Move-Item $Out $old -ErrorAction Stop
        Write-Host "Ancienne version (en cours d'utilisation) renommée en $(Split-Path $old -Leaf) : ferme-la quand tu veux."
    }
}

# Tout est embarqué dans l'exe, pour n'avoir qu'un seul fichier à distribuer : les styles, les langues, les notes de cette version.
$version = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'app\MainWindow.cs')), 'const string Version = "(\d+\.\d+\.\d+)"').Groups[1].Value
if (-not $version) { throw 'Numéro de version introuvable dans app\MainWindow.cs' }
$embed = @("/resource:$root\app\Skin.xaml,Skin.xaml")
Get-ChildItem (Join-Path $root 'lang') -Filter *.txt | ForEach-Object { $embed += "/resource:$($_.FullName),Lang.$($_.Name)" }
Get-ChildItem (Join-Path $root "release-notes\$version") -Filter *.md | ForEach-Object { $embed += "/resource:$($_.FullName),Notes.$($_.Name)" }

$kind = 'winexe'; $entry = 'Exile.App'
if ($test) { $kind = 'exe'; $entry = $Main }
# L'interface est en WPF, livré avec Windows.
& $csc /nologo /utf8output "/target:$kind" /optimize+ "/out:$Out" "/main:$entry" `
    "/win32manifest:$root\resources\app-wpf.manifest" "/win32icon:$root\resources\app.ico" $embed `
    "/lib:$(Join-Path (Split-Path $csc) 'WPF')" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:UIAutomationTypes.dll /r:System.Xaml.dll `
    /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Web.Extensions.dll `
    (Get-ChildItem (Join-Path $root 'app') -Filter *.cs | ForEach-Object FullName) $Extra
if ($LASTEXITCODE -ne 0) { throw "La compilation a échoué (code $LASTEXITCODE)" }
if (-not $test) { Write-Host "OK -> $Out ($version)" }
