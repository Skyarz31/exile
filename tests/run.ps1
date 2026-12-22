<#
  Lance les tests. Aucun droit administrateur, et rien d'existant n'est touché : tout ce qui est créé porte un nom unique ("ExileTest...").
  Usage :  powershell -ExecutionPolicy Bypass -File tests\run.ps1 [-Screens]
  -Screens : photographie en plus chaque page et chaque fenêtre dans les 3 palettes (dossier %TEMP%\exile-tests\shots).
#>
param([switch]$Screens)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot
$out = Join-Path $env:TEMP 'exile-tests'
New-Item -ItemType Directory -Force $out | Out-Null
function Build-Test([string]$file, [string]$class) {
    $exe = Join-Path $out "$class.exe"
    & (Join-Path $root 'build.ps1') -Out $exe -Main "Exile.$class" -Extra (Join-Path $PSScriptRoot $file) | Out-Host
    return $exe
}

$engine = Build-Test 'Engine.cs' 'EngineTests'
$clicks = Build-Test 'Clicks.cs' 'Clicks'
$jobs = @()
foreach ($group in 'units', 'flow', 'monitor', 'move', 'safety', 'quarantine', 'extras') { $jobs += , @($engine, "`"$out`" $group", $group) }   # groupes indépendants : en parallèle
$jobs += , @($clicks, "`"$out`"", 'clicks')
if ($Screens) {
    $shots = Build-Test 'Screens.cs' 'Screens'
    foreach ($theme in 'dark', 'light', 'vice', 'langs') { $jobs += , @($shots, "`"$out\shots\$theme`" $theme 20000", "screens-$theme") }
}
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
