<#
  Lance les tests. Aucun droit administrateur, et rien d'existant n'est touché : tout ce qui est créé porte un nom unique ("ExileTest...").
  Usage :  powershell -ExecutionPolicy Bypass -File tests\run.ps1 [-Screens]
  -Screens : photographie en plus chaque page et chaque fenêtre dans les 3 palettes (dossier %TEMP%\exile-tests\shots).
#>
param([switch]$Screens, [switch]$EdgeForce)   # -EdgeForce : seulement la suppression forcée du vrai Edge, sur GitHub
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot
$out = Join-Path $env:TEMP 'exile-tests'
New-Item -ItemType Directory -Force $out | Out-Null
$sources = @{ EngineTests = 'Engine.cs'; Clicks = 'Clicks.cs' }
if ($Screens) { $sources['Screens'] = 'Screens.cs' }
$builds = foreach ($class in $sources.Keys) {   # compilés en même temps
    $log = Join-Path $out "build-$class.txt"
    $p = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $root 'build.ps1')`" -Out `"$(Join-Path $out "$class.exe")`" -Main Exile.$class -Extra `"$(Join-Path $PSScriptRoot $sources[$class])`"" -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $null = $p.Handle
    @{ Process = $p; Log = $log }
}
foreach ($b in $builds) {
    $b.Process.WaitForExit()
    Get-Content $b.Log, "$($b.Log).err" -Encoding UTF8 | Out-Host
    if ($b.Process.ExitCode -ne 0) { throw 'La compilation des tests a échoué' }
}
$engine = Join-Path $out 'EngineTests.exe'; $clicks = Join-Path $out 'Clicks.exe'; $shots = Join-Path $out 'Screens.exe'
$jobs = @()
foreach ($group in 'units', 'flow', 'monitor', 'move', 'safety', 'quarantine', 'extras') { $jobs += , @($engine, "`"$out`" $group", $group) }   # groupes indépendants : en parallèle
if ($env:GITHUB_ACTIONS -eq 'true') { $jobs += , @($engine, "`"$out`" edge", 'edge') }   # désinstalle vraiment Edge : machine jetable seulement
$jobs += , @($clicks, "`"$out`"", 'clicks')
if ($Screens) {
    foreach ($theme in 'dark', 'light', 'vice', 'langs') { $jobs += , @($shots, "`"$out\shots\$theme`" $theme 20000", "screens-$theme") }
}
if ($EdgeForce) { $jobs = @(, @($engine, "`"$out`" edgeforce", 'edgeforce')) }
$running = foreach ($j in $jobs) {
    $p = Start-Process $j[0] $j[1] -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $out "$($j[2]).txt")
    $null = $p.Handle   # sans cela, PowerShell 5.1 ne connaît pas le code de sortie
    @{ Process = $p; Name = $j[2] }
}
$failed = 0
foreach ($r in $running) {
    $r.Process.WaitForExit()
    Get-Content (Join-Path $out "$($r.Name).txt") -Encoding UTF8 | Where-Object { $_ -notmatch '^shot ' }
    if ($r.Process.ExitCode -ne 0) { $failed++ }
}
if ($failed) { Write-Host "$failed groupe(s) en échec"; exit 1 }
Write-Host 'Tous les tests passent.'
