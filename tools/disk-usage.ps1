<#
  SZ Uninstaller - analyse de l'espace disque (LECTURE SEULE, aucune installation requise).
  Affiche les plus gros éléments directement sous -Path. Relance-le sur un sous-dossier pour descendre.

  Exemples :
    powershell -ExecutionPolicy Bypass -File tools\disk-usage.ps1
    powershell -ExecutionPolicy Bypass -File tools\disk-usage.ps1 -Path C:\Users\toi\AppData
  Lance-le en administrateur pour ne rien rater (sinon certains dossiers système sont illisibles).
#>
param(
    [string]$Path = 'C:\',
    [int]$Top = 25
)

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;

public static class SzDiskScan {
    // Taille totale d'un dossier. Ignore les liens/jonctions (évite les doubles comptages et les boucles).
    public static long DirSize(string root) {
        long total = 0;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0) {
            string dir = stack.Pop();
            try {
                var di = new DirectoryInfo(dir);
                foreach (var e in di.EnumerateFileSystemInfos()) {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((e.Attributes & FileAttributes.Directory) != 0) stack.Push(e.FullName);
                    else total += ((FileInfo)e).Length;
                }
            } catch { /* accès refusé : on passe */ }
        }
        return total;
    }

    // Taille de chaque enfant direct de 'path' (calculs en parallèle).
    public static List<KeyValuePair<string, long>> Children(string path) {
        var result = new List<KeyValuePair<string, long>>();
        var dirs = new List<string>();
        try {
            foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos()) {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((e.Attributes & FileAttributes.Directory) != 0) dirs.Add(e.FullName);
                else {
                    long len = ((FileInfo)e).Length;
                    lock (result) result.Add(new KeyValuePair<string, long>(e.FullName, len));
                }
            }
        } catch { }
        Parallel.ForEach(dirs, d => {
            long s = DirSize(d);
            lock (result) result.Add(new KeyValuePair<string, long>(d, s));
        });
        return result;
    }
}
'@

[Console]::OutputEncoding = [Text.Encoding]::UTF8

function Format-Size([long]$b) {
    if ($b -ge 1GB) { '{0,8:N2} Go' -f ($b / 1GB) }
    elseif ($b -ge 1MB) { '{0,8:N1} Mo' -f ($b / 1MB) }
    else { '{0,8:N0} Ko' -f ($b / 1KB) }
}

$root = (Resolve-Path $Path).Path
$drive = Get-PSDrive -Name $root.Substring(0, 1) -ErrorAction SilentlyContinue
if ($drive) {
    Write-Host ("Disque {0}: utilisé {1}, libre {2}" -f $drive.Name, (Format-Size $drive.Used), (Format-Size $drive.Free))
}
Write-Host "Analyse de $root ... (peut prendre quelques minutes)"

$sw = [Diagnostics.Stopwatch]::StartNew()
$items = [SzDiskScan]::Children($root) | Sort-Object Value -Descending
$sum = ($items | Measure-Object Value -Sum).Sum
Write-Host ("Total lisible : {0}  ({1:N0}s)" -f (Format-Size $sum), $sw.Elapsed.TotalSeconds)
Write-Host ''
$items | Select-Object -First $Top | ForEach-Object {
    '{0}  {1}' -f (Format-Size $_.Value), $_.Key
}
