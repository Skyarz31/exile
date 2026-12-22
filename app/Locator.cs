// Exile - trouver OÙ un programme est réellement installé (dossier + disque), quel que soit l'installeur ou le lanceur.
// Compatible C# 5.
//
// Problème : le registre dit rarement où est le programme. On le devine alors à partir du désinstalleur ou de l'icône, et c'est
// faux dès que cet exécutable est PARTAGÉ : steam.exe (tous les jeux Steam), NVI2.dll (tous les composants NVIDIA), Update.exe...
//
// Règle générale, sans cas particulier :
//   1. un indice (icône / désinstalleur) utilisé par 2 programmes ou plus n'est PAS l'emplacement de l'un d'eux : on l'ignore ;
//   2. on prend le premier indice fiable : InstallLocation > emplacement MSI > dossier de l'icône > dossier du désinstalleur ;
//   3. les dossiers "de service" (cache d'installeur, Windows, Temp) ne sont jamais un emplacement ;
//   4. sinon, on cherche un dossier au nom du programme dans les endroits où l'on installe d'habitude (tous les disques) ;
//   5. sinon l'emplacement reste inconnu (et le disque retombe sur le disque système, seule hypothèse raisonnable).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Exile
{
    static class Locator
    {
        static readonly string[] ContainerNames = {
            "Program Files", "Program Files (x86)", "Games", "Game", "Jeux", "Jeu", "Applications", "Apps", "Programs", "Programmes",
            "Epic Games", "XboxGames", "GOG Games", "GOG Galaxy\\Games", "Riot Games", "Ubisoft\\Ubisoft Game Launcher\\games",
            "Ubisoft Game Launcher\\games", "Origin Games", "EA Games", "Electronic Arts" };

        static readonly string[] RootIgnore = { "windows", "system volume information", "recovery", "perflogs", "config.msi", "documents and settings", "programdata", "users" };

        static string WinDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'); } }

        static IEnumerable<DriveInfo> FixedDrives()
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                bool ok = false;
                try { ok = d.IsReady && d.DriveType == DriveType.Fixed; } catch { }
                if (ok) yield return d;
            }
        }

        // Dossiers où l'on installe habituellement des programmes / des jeux, sur TOUS les disques fixes.
        public static List<string> Containers()
        {
            var res = new List<string>();
            foreach (DriveInfo d in FixedDrives())
                foreach (string n in ContainerNames)
                {
                    string p = Path.Combine(d.Name, n);
                    if (Directory.Exists(p)) res.Add(p);
                }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string lp = Path.Combine(local, "Programs");
            if (Directory.Exists(lp)) res.Add(lp);
            return res.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static bool Under(string path, string folder)
        {
            string p = path.TrimEnd('\\'), f = folder.TrimEnd('\\');
            return p.Equals(f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // Dossiers qui ne sont jamais l'emplacement d'un programme (simple cache de l'installeur, système, temporaire).
        static bool IsJunkDir(string d)
        {
            if (Under(d, WinDir)) return true;
            string[] junk = { "\\Package Cache", "\\$PatchCache$", "\\InstallShield Installation Information", "\\Installer\\$PatchCache$", "\\AppData\\Local\\Temp", "\\Windows\\Temp" };
            foreach (string j in junk) if (d.IndexOf(j, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static string CleanDir(string c)
        {
            return (c ?? "").Trim().Trim('"').TrimEnd('\\');
        }

        static bool Usable(string d, bool trusted)
        {
            if (d.Length <= 3 || !Directory.Exists(d) || Programs.IsBroadDir(d)) return false;
            return trusted ? !Under(d, WinDir) : !IsJunkDir(d);
        }

        static string FileOf(string path) { return CleanDir(path); }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandle(IntPtr h, StringBuilder sb, uint len, uint flags);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        // Chemin RÉEL d'un dossier, liens suivis : une jonction ou un lien symbolique (ex. laissé par "Déplacer") peut
        // être sur C: alors que les données sont sur D:. Windows donne lui-même la destination finale.
        public static string RealPath(string path)
        {
            try
            {
                IntPtr h = CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);   // OPEN_EXISTING + FILE_FLAG_BACKUP_SEMANTICS
                if (h == new IntPtr(-1)) return path;
                try
                {
                    var sb = new StringBuilder(1024);
                    uint n = GetFinalPathNameByHandle(h, sb, 1024, 0);
                    if (n == 0 || n > 1024) return path;
                    string s = sb.ToString();
                    if (s.StartsWith(@"\\?\")) s = s.Substring(4);
                    return s.Length > 2 && s[1] == ':' ? s : path;   // partage réseau, volume sans lettre : on garde le chemin de départ
                }
                finally { CloseHandle(h); }
            }
            catch { return path; }
        }

        public static void Resolve(List<Prog> list)
        {
            // 1) combien de programmes s'appuient sur le même exécutable (icône ou désinstalleur) ?
            var uses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var exes = new Dictionary<Prog, List<string>>();
            foreach (Prog p in list)
            {
                var mine = new List<string>();
                if (!string.IsNullOrEmpty(p.IconPath)) mine.Add(FileOf(p.IconPath));
                string ue; int ui;
                Programs.ParseIcon("", p.Uninstall, out ue, out ui);
                if (!string.IsNullOrEmpty(ue)) mine.Add(FileOf(ue));
                exes[p] = mine;
                foreach (string e in mine.Distinct(StringComparer.OrdinalIgnoreCase))
                { int n; uses.TryGetValue(e, out n); uses[e] = n + 1; }
            }
            Func<string, bool> shared = e => { int n; return uses.TryGetValue(e, out n) && n >= 2; };

            // 2) le premier indice fiable
            var unresolved = new List<Prog>();
            foreach (Prog p in list)
            {
                if (p.IsStore) { p.Folder = Directory.Exists(p.Location ?? "") ? p.Location : ""; continue; }
                try {   // une entrée illisible ne doit pas empêcher d'afficher les autres
                string folder = "";
                string loc = CleanDir(p.Location);
                if (Usable(loc, true)) folder = loc;
                if (folder.Length == 0)
                {
                    string msi = "";
                    try { msi = CleanDir(IconResolver.MsiLocation(p)); } catch { }
                    if (Usable(msi, true)) folder = msi;
                }
                if (folder.Length == 0)
                    foreach (string e in exes[p])
                    {
                        if (shared(e)) continue;                       // exécutable partagé : ce n'est pas "chez" ce programme
                        string d = CleanDir(Programs.DirOf(e));
                        // le désinstalleur est souvent rangé dans un sous-dossier ("...\Foo\uninstall") : le programme est au-dessus
                        if (Regex.IsMatch(Sys.NameOf(d), @"^_?(un)?install(er|ation)?$|^unins\d*$|^setup$", RegexOptions.IgnoreCase))
                        {
                            string up = CleanDir(Programs.DirOf(d));
                            if (Usable(up, false)) d = up;
                        }
                        if (Usable(d, false)) { folder = d; break; }
                    }
                p.Folder = folder;
                if (folder.Length == 0) unresolved.Add(p);
                } catch (Exception ex) { Cleaner.Log("ERROR", "locate " + p.Name + ": " + ex.Message); }
            }

            // 3) pas d'indice fiable : on cherche un dossier au nom du programme là où l'on installe d'habitude
            if (unresolved.Count > 0) FindByName(list, unresolved);

            // 4) le disque se déduit du dossier trouvé ; à défaut, des seuls indices non partagés
            foreach (Prog p in list)
            {
                if (p.IsStore) continue;
                if (p.Folder.Length > 0) { p.Drive = Programs.DriveOf(RealPath(p.Folder)); continue; }
                var hints = new List<string> { p.Location };
                foreach (string e in exes[p]) if (!shared(e)) hints.Add(e);
                p.Drive = Programs.DriveOf(hints.ToArray());
            }
        }

        // ---- Recherche par nom
        class Cand { public string Path, Norm; }

        static string Strip(string name)
        {
            string s = Regex.Replace(name ?? "", @"\([^)]*\)", " ");
            s = Regex.Replace(s, @"\b(x64|x86|amd64|64-?bit|32-?bit)\b", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bv?\d+(\.\d+)+\b", " ");
            return IconResolver.Norm(s);
        }

        static void FindByName(List<Prog> all, List<Prog> unresolved)
        {
            var cands = new List<Cand>();
            Action<string> addChildren = delegate(string dir)
            {
                try
                {
                    foreach (string c in Directory.GetDirectories(dir))
                    {
                        string n = IconResolver.Norm(System.IO.Path.GetFileName(c));
                        if (n.Length >= 4 && !Programs.IsBroadDir(c)) cands.Add(new Cand { Path = c, Norm = n });
                    }
                }
                catch { }
            };
            foreach (string c in Containers()) addChildren(c);
            // racine des disques de données (ex. D:\Phasmophobia) : les dossiers système sont ignorés
            string sys = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
            foreach (DriveInfo d in FixedDrives())
            {
                if (string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    foreach (string c in Directory.GetDirectories(d.Name))
                    {
                        string fn = System.IO.Path.GetFileName(c);
                        if (fn.StartsWith("$") || RootIgnore.Contains(fn.ToLowerInvariant())) continue;
                        string n = IconResolver.Norm(fn);
                        if (n.Length >= 4) cands.Add(new Cand { Path = c, Norm = n });
                    }
                }
                catch { }
            }
            if (cands.Count == 0) return;

            var taken = new HashSet<string>(all.Where(p => p.Folder.Length > 0).Select(p => p.Folder), StringComparer.OrdinalIgnoreCase);
            foreach (Prog p in unresolved)
            {
                string k1 = IconResolver.Norm(p.Name), k2 = Strip(p.Name);
                if (k2.Length < 4) continue;
                var exact = cands.Where(c => (c.Norm == k1 || c.Norm == k2) && !taken.Contains(c.Path)).ToList();
                Cand hit = null;
                if (exact.Count == 1) hit = exact[0];
                else if (exact.Count == 0 && k2.Length >= 6)
                {
                    // nom approchant, accepté seulement s'il est sans ambiguïté
                    var near = cands.Where(c => !taken.Contains(c.Path) && c.Norm.Length >= 6 &&
                        (c.Norm.Contains(k2) || k2.Contains(c.Norm)) &&
                        Math.Min(c.Norm.Length, k2.Length) * 10 >= Math.Max(c.Norm.Length, k2.Length) * 6).ToList();
                    if (near.Count == 1) hit = near[0];
                }
                if (hit != null) { p.Folder = hit.Path; p.FolderGuessed = true; taken.Add(hit.Path); }
            }
        }
    }
}
