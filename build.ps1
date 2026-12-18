<#
  Compile SZUninstaller.exe SANS RIEN INSTALLER : utilise le compilateur C# déjà présent dans Windows.
  Usage :  powershell -ExecutionPolicy Bypass -File build.ps1
  Résultat : SZUninstaller.exe (à la racine du projet)
#>
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe introuvable : $csc" }

$out = Join-Path $root 'SZUninstaller.exe'

# Si l'appli est ouverte, Windows interdit de l'écraser mais autorise à la renommer : on l'écarte, la nouvelle prend sa place.
if (Test-Path $out) {
    try { Remove-Item $out -Force -ErrorAction Stop }
    catch {
        $old = Join-Path $root 'SZUninstaller.old.exe'
        Remove-Item $old -Force -ErrorAction SilentlyContinue
        Rename-Item $out $old -ErrorAction Stop
        Write-Host "Ancienne version (en cours d'utilisation) renommée en SZUninstaller.old.exe : ferme-la quand tu veux."
    }
}

# Icône du fichier .exe : générée une seule fois (carré arrondi bleu avec un "S"), format ICO avec PNG intégré.
$ico = Join-Path $root 'resources\app.ico'
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap 256, 256
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 112; $r = [System.Drawing.Rectangle]::new(8, 8, 240, 240)
    $path.AddArc($r.X, $r.Y, $d, $d, 180, 90); $path.AddArc($r.Right - $d, $r.Y, $d, $d, 270, 90)
    $path.AddArc($r.Right - $d, $r.Bottom - $d, $d, $d, 0, 90); $path.AddArc($r.X, $r.Bottom - $d, $d, $d, 90, 90); $path.CloseFigure()
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.Rectangle]::new(0, 0, 256, 256)), ([System.Drawing.Color]::FromArgb(96, 160, 255)), ([System.Drawing.Color]::FromArgb(52, 98, 220)), 90.0
    $g.FillPath($br, $path)
    $font = New-Object System.Drawing.Font 'Segoe UI', 140, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString('S', $font, [System.Drawing.Brushes]::White, [System.Drawing.RectangleF]::new(0, 6, 256, 256), $sf)
    $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $png = $ms.ToArray()
    $fs = [System.IO.File]::Create($ico); $w = New-Object System.IO.BinaryWriter $fs
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)                 # en-tête ICO : 1 image
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0)     # 256x256, pas de palette
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$png.Length); $w.Write([uint32]22)
    $w.Write($png); $w.Close(); $fs.Close(); $g.Dispose(); $bmp.Dispose()
}

& $csc /nologo /target:winexe /optimize+ "/out:$out" `
    "/win32manifest:$(Join-Path $root 'resources\winforms.manifest')" "/win32icon:$ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll `
    (Get-ChildItem (Join-Path $root 'app') -Filter *.cs | ForEach-Object FullName)
if ($LASTEXITCODE -ne 0) { throw "La compilation a échoué (code $LASTEXITCODE)" }
Write-Host "OK -> $out"
