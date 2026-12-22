// Exile - trouver le dossier d'un programme et le déplacer sans le casser. Compatible C# 5.
//
// Méthode (la même que "Steam Mover" ou "Application Mover") : on COPIE le dossier à son nouvel emplacement, on VÉRIFIE
// que la copie est complète, on met l'ancien dossier de côté, puis on crée une JONCTION (lien) à l'ancien emplacement
// qui pointe vers le nouveau. Le registre, les raccourcis et le programme lui-même continuent donc de fonctionner.
// Si une étape échoue, tout est remis comme avant (seule la copie créée par nous est supprimée).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Exile
{
    static class Mover
    {
        static string WinDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'); } }

        static bool Under(string path, string folder)
        {
            string p = path.TrimEnd('\\'), f = folder.TrimEnd('\\');
            return p.Equals(f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // Dossier "du programme" : InstallLocation, sinon l'emplacement MSI, sinon le dossier de son icône ou de son désinstalleur.
        public static string FolderOf(Prog p)
        {
            if (p.IsFolder) return Directory.Exists(p.Location) ? p.Location.TrimEnd('\\') : null;
            if (p.IsStore) return !string.IsNullOrEmpty(p.Location) && Directory.Exists(p.Location) ? p.Location : null;
            if (!string.IsNullOrEmpty(p.Folder) && Directory.Exists(p.Folder) && !Programs.IsBroadDir(p.Folder) && !Under(p.Folder, WinDir)) return p.Folder.TrimEnd('\\');
            string ue; int ui;
            Programs.ParseIcon("", p.Uninstall, out ue, out ui);
            string msi = "";
            try { msi = IconResolver.MsiLocation(p); } catch { }
            foreach (string c in new[] { p.Location, msi, Programs.DirOf(p.IconPath), Programs.DirOf(ue) })
            {
                string d = (c ?? "").Trim().Trim('"').TrimEnd('\\');
                if (d.Length > 3 && Directory.Exists(d) && !Programs.IsBroadDir(d) && !Under(d, WinDir)) return d;
            }
            return null;
        }

        public static bool IsMoved(string path) { return Directory.Exists(path) && Fs.IsLink(path); }

        // Retourne null si le dossier peut être déplacé, sinon le message à afficher.
        public static string CanMove(string src)
        {
            if (Programs.IsBroadDir(src) || Under(src, WinDir) || src.IndexOf("\\WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) return L.Get("moveSystem");
            if (Fs.IsLink(src)) return string.Format(L.Get("moveAlreadyLink"), src);
            try
            {
                bool links;
                Fs.Map(src, CancellationToken.None, out links);
                if (links) return L.Get("moveInnerLink");   // un lien caché dans le dossier serait perdu par la copie
            }
            catch (Exception ex) { return ex.Message; }
            return null;
        }

        public static string CheckDestination(string src, string dst)
        {
            if (Under(dst, src)) return L.Get("moveInside");
            try
            {
                if (Directory.Exists(dst) && Directory.EnumerateFileSystemEntries(dst).Any()) return L.Get("moveExists");
                string root = Path.GetPathRoot(dst);
                if (string.IsNullOrEmpty(root) || root.StartsWith("\\\\") || !new DriveInfo(root).IsReady) return L.Get("moveBadDrive");
            }
            catch { return L.Get("moveBadDrive"); }
            return null;
        }

        public static bool SameVolume(string a, string b)
        {
            return string.Equals(Path.GetPathRoot(Cleaner.Place(a)), Path.GetPathRoot(Cleaner.Place(b)), StringComparison.OrdinalIgnoreCase);   // un dossier parent peut mener à un autre disque
        }

        static void TryDelete(string path)
        {
            try { if (Directory.Exists(path)) Cleaner.DeleteTree(path); } catch { }
        }

        // Copie complète et VÉRIFIÉE : mêmes fichiers, mêmes dossiers, mêmes tailles. Retourne null si tout est là, sinon le message.
        static string CopyVerified(string src, string dst, Action<string> status, CancellationToken ct)
        {
            try { return CopyInner(src, dst, status, ct); }
            catch (OperationCanceledException) { TryDelete(dst); Cleaner.Log("MOVE CANCELLED", src); return L.Get("moveCancelled"); }
        }

        // Même contenu ? Les petits fichiers sont comparés en entier ; les gros au début, au milieu et à la fin : relire 200 Go des deux
        // côtés doublerait la durée, alors que robocopy signale déjà toute erreur de lecture ou d'écriture.
        internal static bool SameContent(string a, string b, long size)
        {
            const int Block = 1 << 18;
            using (var x = new FileStream(Fs.Long(a), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var y = new FileStream(Fs.Long(b), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (x.Length != y.Length) return false;
                var spots = new List<long>();
                if (size <= 4L * Block) for (long p = 0; p < size; p += Block) spots.Add(p); else spots.AddRange(new[] { 0L, size / 2, size - Block });
                byte[] m = new byte[Block], n = new byte[Block];
                foreach (long p in spots)
                {
                    x.Position = y.Position = p;
                    int i = Fill(x, m), j = Fill(y, n);
                    if (i != j) return false;
                    for (int k = 0; k < i; k++) if (m[k] != n[k]) return false;
                }
                return true;
            }
        }
        static int Fill(Stream s, byte[] b) { int n = 0, r; while (n < b.Length && (r = s.Read(b, n, b.Length - n)) > 0) n += r; return n; }

        static string CopyInner(string src, string dst, Action<string> status, CancellationToken ct)
        {
            bool links;
            Dictionary<string, long> want = Fs.Map(src, ct, out links);
            if (links) return L.Get("moveInnerLink");
            long total = want.Values.Sum();
            int rc = 0;
            // 1re tentative : avec les droits NTFS (DATS). Si la destination les refuse (robocopy peut alors s'arrêter sans erreur
            // franche), 2e tentative sans les droits (DAT) : les fichiers héritent de ceux du dossier de destination.
            foreach (string mode in new[] { "/COPY:DATS", "/COPY:DAT" })
            {
                TryDelete(dst);
                long free0 = Free(dst);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using (var timer = new Timer(delegate
                {
                    if (status == null || total <= 0) return;
                    long done = Math.Max(0, Math.Min(total, free0 - Free(dst)));   // estimation : place prise sur le disque d'arrivée
                    double sec = clock.Elapsed.TotalSeconds, speed = sec > 3 ? done / sec : 0;
                    status(string.Format(L.T("{0} of {1} ({2} %)", "{0} sur {1} ({2} %)"), L.Size(done), L.Size(total), 100 * done / total)
                        + (speed > 100000 ? "  •  " + L.Size((long)speed) + "/s  •  " + L.Left((total - done) / speed) : ""));
                }, null, 0, 1000))
                {
                    string o;
                    rc = Cleaner.Exec("robocopy.exe", "\"" + src + "\" \"" + dst + "\" /E " + mode + " /DCOPY:DAT /XJ /R:1 /W:1 /MT:8 /NFL /NDL /NJH /NJS /NP", out o, 0, ct);
                }
                ct.ThrowIfCancellationRequested();
                if (rc >= 8 || rc < 0) continue;
                if (status != null) status(L.Get("moveVerifying"));
                try
                {
                    Dictionary<string, long> got = Fs.Map(dst, ct, out links);
                    long size;
                    if (got.Count == want.Count && want.All(kv => got.TryGetValue(kv.Key, out size) && size == kv.Value))
                    {
                        int bad = 0;
                        System.Threading.Tasks.Parallel.ForEach(want.Where(kv => kv.Value > 0), new System.Threading.Tasks.ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, (kv, loop) =>
                        {
                            if (SameContent(src + kv.Key, dst + kv.Key, kv.Value)) return;
                            Interlocked.Increment(ref bad); Cleaner.Log("MOVE CHECK", "different: " + kv.Key); loop.Stop();
                        });
                        if (bad == 0) return null;
                    }
                }
                catch (IOException) { }
                catch (AggregateException ex) { Cleaner.Log("MOVE CHECK", ex.InnerException.Message); }
            }
            TryDelete(dst);
            return rc >= 8 || rc < 0 ? string.Format(L.Get("moveCopyFail"), rc) : L.Get("moveVerify");
        }

        static long Free(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace; } catch { return 0; }
        }

        static string Junction(string link, string target)
        {
            try { Fs.CreateJunction(link, target); return null; }
            catch (Exception ex) { return string.Format(L.Get("moveLinkFail"), ex.Message); }
        }

        // Déplace src vers dst et laisse une jonction à la place de src. Retourne null si tout s'est bien passé, sinon le message d'erreur.
        // 'warn' reçoit un avertissement non bloquant (ex. ancien dossier impossible à supprimer).
        public static string Move(string src, string dst, Action<string> status, out string warn, CancellationToken ct = default(CancellationToken))
        {
            warn = null;
            src = src.TrimEnd('\\'); dst = dst.TrimEnd('\\');
            string hold = src + ".sz-moving";
            bool same = SameVolume(src, dst);
            Cleaner.Log("MOVE START", src + " -> " + dst);
            try
            {
                if (Directory.Exists(hold)) return string.Format(L.Get("moveHoldExists"), hold);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (same)
                {
                    if (Directory.Exists(dst)) Directory.Delete(dst);   // vide (vérifié par CheckDestination) ; échoue sinon
                    try { Directory.Move(src, dst); }                   // même disque : simple renommage, instantané
                    catch { return L.Get("moveLocked"); }
                }
                else
                {
                    string err = CopyVerified(src, dst, status, ct);
                    if (err != null) return err;
                    if (status != null) status(null);   // à partir d'ici, plus d'annulation possible : le déplacement se termine en quelques instants
                    if (ct.IsCancellationRequested) { TryDelete(dst); return L.Get("moveCancelled"); }
                    // l'ancien dossier ne peut pas être renommé tant que le programme tourne : on s'arrête là, rien n'a changé
                    try { Directory.Move(src, hold); }
                    catch { TryDelete(dst); return L.Get("moveLocked"); }
                }

                string linkError = Junction(src, dst);
                if (linkError != null)
                {
                    if (same) Directory.Move(dst, src); else { Directory.Move(hold, src); TryDelete(dst); }
                    return linkError;
                }
                Cleaner.Log("MOVE OK", src + " => " + dst + " (junction)");
                if (!same)
                {
                    try { Cleaner.DeleteTree(hold); }
                    catch (Exception ex) { warn = string.Format(L.Get("moveLeft"), hold, ex.Message); }
                }
                return null;
            }
            catch (Exception ex)
            {
                Cleaner.Log("MOVE ERROR", ex.Message);
                return ex.Message;
            }
        }

        // Annule un déplacement : ramène les fichiers à l'emplacement du lien, et retire le lien.
        public static string MoveBack(string link, Action<string> status, out string warn, CancellationToken ct = default(CancellationToken))
        {
            warn = null;
            link = link.TrimEnd('\\');
            string real = Locator.RealPath(link).TrimEnd('\\'), incoming = link + ".sz-moving";
            Cleaner.Log("MOVE BACK START", real + " -> " + link);
            try
            {
                if (!Fs.IsLink(link) || real.Equals(link, StringComparison.OrdinalIgnoreCase) || Programs.IsBroadDir(real)) return L.Get("moveSystem");
                if (Directory.Exists(incoming)) return string.Format(L.Get("moveHoldExists"), incoming);
                if (SameVolume(link, real))
                {
                    Directory.Delete(link);   // retire le lien seulement (non récursif)
                    try { Directory.Move(real, link); }
                    catch { Junction(link, real); return L.Get("moveLocked"); }
                }
                else
                {
                    string err = CopyVerified(real, incoming, status, ct);
                    if (err != null) return err;
                    if (status != null) status(null);
                    if (ct.IsCancellationRequested) { TryDelete(incoming); return L.Get("moveCancelled"); }
                    // un fichier ouvert empêche de renommer : c'est le signe que le programme tourne, on s'arrête avant de rien changer
                    string probe = real + ".sz-old";
                    try { Directory.Move(real, probe); }
                    catch { TryDelete(incoming); return L.Get("moveLocked"); }
                    Directory.Delete(link);
                    try { Directory.Move(incoming, link); }
                    catch (Exception ex) { Directory.Move(probe, real); Junction(link, real); TryDelete(incoming); return ex.Message; }
                    try { Cleaner.DeleteTree(probe); }
                    catch (Exception ex) { warn = string.Format(L.Get("moveLeft"), probe, ex.Message); }
                }
                Cleaner.Log("MOVE BACK OK", link);
                return null;
            }
            catch (Exception ex)
            {
                Cleaner.Log("MOVE BACK ERROR", ex.Message);
                return ex.Message;
            }
        }
    }
}
