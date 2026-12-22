// Exile - fichiers que Windows et les jeux recréent tout seuls : caches de shaders, temporaires, rapports de plantage.
// Compatible C# 5.
//
// SÉCURITÉ. Ces fichiers sont supprimés pour de bon (les mettre en quarantaine ne libérerait rien), donc :
//  - la liste des dossiers est fermée et écrite ici, rien n'est deviné ;
//  - rien de récent n'est touché : un élément n'est retiré que si AUCUN de ses fichiers n'a changé depuis N jours ;
//  - dans les temporaires, chaque dossier est pris ou laissé en entier : un logiciel qui y travaille ne perd pas la moitié de ses fichiers ;
//  - les liens ne sont jamais suivis, et un fichier ouvert est simplement laissé en place.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Exile
{
    class CacheGroup
    {
        public string Id = "", Title = "", Why = "";
        public string Glyph = "";
        public List<string> Roots = new List<string>();
        public bool Whole;            // chaque élément de premier niveau est pris ou laissé en entier
        public long Size, Old;        // taille totale, et part retirable
        public int OldCount;
        public string Drive { get { return Roots.Count == 0 ? "" : Programs.DriveOf(Locator.RealPath(Roots[0])); } }
    }

    static class Caches
    {
        public const int Days = 7;

        static string Env(Environment.SpecialFolder f) { return Environment.GetFolderPath(f); }

        public static List<CacheGroup> Groups()
        {
            string local = Env(Environment.SpecialFolder.LocalApplicationData), low = Path.Combine(Env(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow");
            string win = Env(Environment.SpecialFolder.Windows), pd = Env(Environment.SpecialFolder.CommonApplicationData);
            var l = new List<CacheGroup>();
            l.Add(Make("shaders", "\uE7FC", L.T("Graphics cache of games", "Cache graphique des jeux"),
                L.T("Shaders prepared by the graphics driver. A game rebuilds what it needs: its next start may just take longer.", "Des shaders préparés par le pilote graphique. Un jeu recrée ce qu'il lui faut : son prochain lancement peut juste être plus long."), false,
                local + @"\NVIDIA\DXCache", local + @"\NVIDIA\GLCache", low + @"\NVIDIA\PerDriverVersion\DXCache", low + @"\NVIDIA\PerDriverVersion\GLCache", local + @"\D3DSCache",
                local + @"\AMD\DxCache", local + @"\AMD\DxcCache", local + @"\AMD\VkCache", local + @"\AMD\GLCache", low + @"\Intel\ShaderCache"));
            l.Add(Make("temp", "\uE823", L.T("Temporary files", "Fichiers temporaires"),
                L.T("Left by installers and programs. Anything a program is still working on is recent, and stays.", "Laissés par les installeurs et les programmes. Ce sur quoi un programme travaille encore est récent, et reste."), true,
                local + @"\Temp", win + @"\Temp"));
            l.Add(Make("dumps", "\uE9D9", L.T("Crash reports", "Rapports de plantage"),
                L.T("Only useful to a developer looking into a crash.", "Utiles seulement à un développeur qui étudie un plantage."), false,
                local + @"\CrashDumps", win + @"\Minidump", win + @"\LiveKernelReports", pd + @"\Microsoft\Windows\WER\ReportArchive", pd + @"\Microsoft\Windows\WER\ReportQueue", local + @"\Microsoft\Windows\WER\ReportArchive"));
            return l;
        }

        static CacheGroup Make(string id, string glyph, string title, string why, bool whole, params string[] roots)
        {
            return new CacheGroup { Id = id, Glyph = glyph, Title = title, Why = why, Whole = whole, Roots = roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
        }

        // Taille et date du fichier le plus récent. Un dossier vide porte sa propre date.
        // Un dossier illisible passe pour récent : on ne supprime pas ce qu'on n'a pas pu dater.
        static void Weigh(FsItem it, CancellationToken ct, out long size, out long newest)
        {
            size = it.Size; newest = it.Time;
            if (!it.IsDir || it.IsLink) return;
            var stack = new Stack<string>();
            stack.Push(it.Path);
            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                bool denied;
                List<FsItem> inside = Fs.List(stack.Pop(), out denied);
                if (denied) newest = long.MaxValue;
                foreach (FsItem x in inside)
                {
                    newest = Math.Max(newest, x.Time);
                    if (x.IsLink) continue;
                    if (x.IsDir) stack.Push(x.Path); else size += x.Size;
                }
            }
        }

        // Parcourt ce qui est assez vieux. visit reçoit l'élément et sa taille ; total reçoit la taille de tout.
        static void Walk(CacheGroup g, int days, CancellationToken ct, out long total, Action<FsItem, long> visit)
        {
            total = 0;
            long limit = DateTime.UtcNow.AddDays(-days).ToFileTimeUtc();
            foreach (string root in g.Roots)
            {
                bool whole = g.Whole || root.EndsWith("\\D3DSCache", StringComparison.OrdinalIgnoreCase);   // chaque dossier y forme une seule base : index et données vont ensemble
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                    foreach (FsItem it in Fs.List(stack.Pop()))
                    {
                        if (ct.IsCancellationRequested) return;
                        if (it.IsLink) continue;
                        if (it.IsDir && !whole) { stack.Push(it.Path); continue; }
                        long size, newest;
                        Weigh(it, ct, out size, out newest);
                        total += size;
                        if (newest < limit) visit(it, size);
                    }
            }
        }

        public static void Measure(CacheGroup g, int days, CancellationToken ct)
        {
            long old = 0, total; int n = 0;
            Walk(g, days, ct, out total, (it, size) => { if (size == 0) return; old += size; n++; });
            g.Size = total; g.Old = old; g.OldCount = n;
        }

        // Supprime ce qui est assez vieux. Retourne les octets libérés ; 'busy' compte les éléments laissés parce qu'un programme s'en sert.
        public static long Clean(CacheGroup g, int days, CancellationToken ct, Action<long> progress, out int busy)
        {
            var todo = new List<KeyValuePair<FsItem, long>>();
            long total, freed = 0; int skipped = 0;
            Walk(g, days, ct, out total, (it, size) => todo.Add(new KeyValuePair<FsItem, long>(it, size)));
            foreach (var x in todo)
            {
                if (ct.IsCancellationRequested) break;
                if (x.Key.IsDir && Fs.FirstLocked(x.Key.Path, 5000) != null) { skipped++; continue; }   // un fichier ouvert : on laisse tout le dossier
                try { Fs.Delete(x.Key.Path); freed += x.Value; }
                catch { skipped++; }
                if (progress != null) progress(freed);
            }
            busy = skipped;
            Cleaner.Log("CACHE", g.Id + ": " + todo.Count + " items older than " + days + " days, " + freed + " bytes freed, " + skipped + " in use");
            return freed;
        }
    }
}
