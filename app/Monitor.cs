// Exile - surveillance d'une installation : photo avant, photo après, la différence est la "trace" du programme.
// Compatible C# 5. Lecture seule : rien n'est modifié dans le système. Les photos et les traces sont dans Exile-Data.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Exile
{
    class Trace
    {
        public string File = "", Name = "", Date = "";
        public List<string> Lines = new List<string>();   // "D|chemin", "K|HKCU\...", "S|service", "T|\tâche", "V|HKCU\...\Run|nom", "L|raccourci"
    }

    static class Monitor
    {
        static string SnapshotFile { get { return Path.Combine(Cleaner.DataDir, "snapshot.txt"); } }
        static string TracesDir { get { return Path.Combine(Cleaner.DataDir, "traces"); } }

        // La photo est sur le disque : une installation qui redémarre l'ordinateur n'interrompt pas la surveillance.
        public static bool Running { get { return File.Exists(SnapshotFile); } }
        public static DateTime StartedAt { get { try { return File.GetLastWriteTime(SnapshotFile); } catch { return DateTime.Now; } } }

        static void Folders(HashSet<string> set, string root, int depth, string pattern)
        {
            foreach (FsItem it in Fs.List(root))
            {
                if (!it.IsDir) continue;
                set.Add("D|" + it.Path);
                if (depth > 1 && !it.IsLink) Folders(set, it.Path, depth - 1, pattern);
            }
        }

        static void Keys(HashSet<string> set, RegistryHive hive, string path, int depth)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = bk.OpenSubKey(path))
                {
                    if (k == null) return;
                    string hv = hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
                    foreach (string n in k.GetSubKeyNames())
                    {
                        if (depth > 1 && (n.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) || n.Equals("Classes", StringComparison.OrdinalIgnoreCase) || n.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase))) continue;
                        set.Add("K|" + hv + "|" + path + "\\" + n);
                        if (depth > 1) Keys(set, hive, path + "\\" + n, depth - 1);
                    }
                }
            }
            catch { }
        }

        static void Values(HashSet<string> set, RegistryHive hive, string path)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = bk.OpenSubKey(path))
                    if (k != null) foreach (string v in k.GetValueNames()) if (v.Length > 0) set.Add("V|" + (hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU") + "|" + path + "|" + v);
            }
            catch { }
        }

        const string Cv = @"SOFTWARE\Microsoft\Windows\CurrentVersion";

        static HashSet<string> Snapshot()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Func<Environment.SpecialFolder, string> sf = Environment.GetFolderPath;
            string local = sf(Environment.SpecialFolder.LocalApplicationData);
            foreach (string r in new[] { sf(Environment.SpecialFolder.ProgramFiles), sf(Environment.SpecialFolder.ProgramFilesX86), sf(Environment.SpecialFolder.CommonApplicationData),
                                         sf(Environment.SpecialFolder.ApplicationData), local, Path.Combine(sf(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow") }.Concat(Locator.Containers()).Distinct(StringComparer.OrdinalIgnoreCase))
                Folders(set, r, 2, null);
            foreach (string r in new[] { sf(Environment.SpecialFolder.CommonStartMenu), sf(Environment.SpecialFolder.StartMenu) })
                try { foreach (string f in Directory.GetFiles(r, "*.lnk", SearchOption.AllDirectories)) set.Add("L|" + f); } catch { }
            foreach (string r in new[] { sf(Environment.SpecialFolder.DesktopDirectory), sf(Environment.SpecialFolder.CommonDesktopDirectory) })
                try { foreach (string f in Directory.GetFiles(r, "*.lnk")) set.Add("L|" + f); } catch { }
            Keys(set, RegistryHive.CurrentUser, "SOFTWARE", 2);
            Keys(set, RegistryHive.LocalMachine, "SOFTWARE", 2);
            Keys(set, RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node", 2);
            foreach (string u in new[] { Cv + @"\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", Cv + @"\App Paths" }) Keys(set, RegistryHive.LocalMachine, u, 1);
            Keys(set, RegistryHive.CurrentUser, Cv + @"\Uninstall", 1);
            foreach (RegistryHive h in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine }) Values(set, h, Cv + @"\Run");
            Values(set, RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run");
            try { using (RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")) foreach (string n in k.GetSubKeyNames()) set.Add("S|" + n); } catch { }
            string tasks = sf(Environment.SpecialFolder.System) + "\\Tasks";
            try { foreach (string f in Directory.GetFiles(tasks, "*", SearchOption.AllDirectories)) set.Add("T|" + f.Substring(tasks.Length)); } catch { }
            return set;
        }

        public static void Start()
        {
            HashSet<string> s = Snapshot();
            Directory.CreateDirectory(Cleaner.DataDir);
            File.WriteAllLines(SnapshotFile, s.ToArray(), Encoding.UTF8);
            Cleaner.Log("MONITOR START", s.Count + " items");
        }

        public static void Cancel() { try { File.Delete(SnapshotFile); } catch { } }

        // Deuxième photo : retourne la trace, pas encore enregistrée (l'interface peut en changer le nom).
        public static Trace Stop()
        {
            var before = new HashSet<string>(File.ReadAllLines(SnapshotFile, Encoding.UTF8), StringComparer.OrdinalIgnoreCase);
            return Diff(before, Snapshot());
        }

        internal static Trace Diff(HashSet<string> before, HashSet<string> after)
        {
            var t = new Trace { Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) };
            List<string> added = after.Where(x => !before.Contains(x)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            var parents = new HashSet<string>(added.Where(x => x[0] == 'D' || x[0] == 'K'), StringComparer.OrdinalIgnoreCase);
            foreach (string l in added)   // un dossier nouveau suffit : inutile de lister ce qu'il contient
            {
                int cut = l.LastIndexOf('\\');
                if ((l[0] == 'D' || l[0] == 'K') && cut > 0 && parents.Contains(l.Substring(0, cut))) continue;
                t.Lines.Add(l);
            }
            foreach (string l in t.Lines)   // nom du programme : celui de la nouvelle entrée de désinstallation
            {
                int u = l.IndexOf(@"\Uninstall\", StringComparison.OrdinalIgnoreCase);
                if (l[0] != 'K' || u < 0) continue;
                string[] f = Fields(l);
                try
                {
                    using (RegistryKey bk = RegistryKey.OpenBaseKey(f[1] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64))
                    using (RegistryKey k = bk.OpenSubKey(f[2]))
                    {
                        string n = Convert.ToString(k.GetValue("DisplayName"));
                        if (n.Length > 0 && Convert.ToString(k.GetValue("SystemComponent")) != "1") { t.Name = n; break; }
                    }
                }
                catch { }
            }
            return t;
        }

        public static void Save(Trace t)
        {
            Directory.CreateDirectory(TracesDir);
            t.File = Path.Combine(TracesDir, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
            File.WriteAllLines(t.File, new[] { "#" + System.Text.RegularExpressions.Regex.Replace(t.Name, @"[|\s]+", " ").Trim() + "|" + t.Date }.Concat(t.Lines).ToArray(), Encoding.UTF8);
            Cancel();
            Cleaner.Log("MONITOR SAVED", t.Name + " (" + t.Lines.Count + " items)");
        }

        public static List<Trace> List()
        {
            var res = new List<Trace>();
            if (!Directory.Exists(TracesDir)) return res;
            foreach (string f in Directory.GetFiles(TracesDir, "*.txt"))
                try
                {
                    var t = new Trace { File = f };
                    foreach (string l in File.ReadAllLines(f, Encoding.UTF8))
                        if (l.StartsWith("#")) { string[] h = l.Substring(1).Split('|'); t.Name = h[0]; t.Date = h.Length > 1 ? h[1] : ""; }
                        else if (l.Length > 2) t.Lines.Add(l);
                    res.Add(t);
                }
                catch { }
            return res.OrderByDescending(t => t.File, StringComparer.Ordinal).ToList();
        }

        public static void Delete(Trace t) { try { File.Delete(t.File); } catch { } }

        // Champs d'une ligne. Une clé ou une valeur du registre peut contenir "|" dans son nom : couper partout désignerait une AUTRE clé.
        internal static string[] Fields(string l)
        {
            if (l.Length < 3 || l[1] != '|') return null;
            string kind = l.Substring(0, 1), rest = l.Substring(2);
            if (kind != "K" && kind != "V") return new[] { kind, rest };
            int p = rest.IndexOf('|');
            if (p < 0) return null;
            string hive = rest.Substring(0, p), path = rest.Substring(p + 1);
            if (kind == "K") return new[] { kind, hive, path };
            int run = path.IndexOf("\\Run|", StringComparison.OrdinalIgnoreCase);   // les seules valeurs relevées sont celles des clés "Run"
            return run < 0 ? null : new[] { kind, hive, path.Substring(0, run + 4), path.Substring(run + 5) };
        }

        static bool Belongs(AppProfile a, Trace t)
        {
            if (a.NameKeys.Contains(IconResolver.Norm(t.Name))) return true;
            return a.KeyName.Length >= 4 && t.Lines.Any(l => l.StartsWith("K|") && l.EndsWith(@"\Uninstall\" + a.KeyName, StringComparison.OrdinalIgnoreCase));
        }

        // Ajoute aux restes ce que l'installation surveillée avait créé et qui existe encore. Les gardes habituelles
        // (chemins protégés, dossiers d'autres programmes) s'appliquent aussi ici.
        public static void AddTraces(AppProfile a, List<Residue> res)
        {
            foreach (Trace t in List())
            {
                if (!Belongs(a, t)) continue;
                foreach (string l in t.Lines)
                {
                    string[] f = Fields(l);
                    if (f == null) continue;
                    if (f[0] == "D" && Directory.Exists(f[1])) LeftoverScanner.AddTrace(a, res, ResKind.Folder, 0, f[1], "");
                    else if (f[0] == "L" && File.Exists(f[1])) LeftoverScanner.AddTrace(a, res, ResKind.Shortcut, 0, f[1], "");
                    else if (f[0] == "S") LeftoverScanner.AddTrace(a, res, ResKind.Service, 0, f[1], "");
                    else if (f[0] == "T") LeftoverScanner.AddTrace(a, res, ResKind.Task, 0, f[1], "");
                    else if (f[0] == "K" || f[0] == "V")
                    {
                        RegistryHive h = f[1] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                        try
                        {
                            using (RegistryKey bk = RegistryKey.OpenBaseKey(h, RegistryView.Registry64))
                            using (RegistryKey k = bk.OpenSubKey(f[2]))
                                if (k != null && (f[0] == "K" || k.GetValue(f[3]) != null)) LeftoverScanner.AddTrace(a, res, f[0] == "K" ? ResKind.RegKey : ResKind.RegValue, h, f[2], f[0] == "K" ? "" : f[3]);
                        }
                        catch { }
                    }
                }
            }
        }
    }
}
