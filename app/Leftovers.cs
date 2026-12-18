// SZ Uninstaller - recherche des restes d'un programme désinstallé + nettoyage sécurisé. Compatible C# 5.
//
// PRINCIPES DE SÉCURITÉ (voir aussi Cleaner) :
//  - Aucun élément n'est proposé tant que le programme est encore installé.
//  - Chaque reste a un score de confiance : Sûr / Probable / Douteux. Seul "Sûr" est pré-coché.
//  - Garde anti faux positifs : un chemin/une clé qui contient un AUTRE programme installé n'est jamais proposé ;
//    les dossiers système et les clés génériques (Microsoft, Windows, Classes...) sont interdits.
//  - Suppression = quarantaine restaurable par défaut ; export .reg avant toute modification du registre ;
//    mode simulation ; journal de chaque action.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SZ
{
    enum ResKind { Folder, File, Shortcut, RegKey, RegValue, Service, Task }
    enum Conf { Safe = 0, Probable = 1, Doubtful = 2 }

    class Residue
    {
        public ResKind Kind;
        public string Path = "";          // fichier/dossier : chemin ; registre : "HKCU\...\clé" ; service : nom ; tâche : "\Dossier\Nom"
        public string ValueName = "";     // RegValue
        public RegistryHive Hive;         // registre : ruche + chemin dans la vue 64 bits (WOW6432Node explicite)
        public string SubPath = "";
        public long Size;
        public Conf Confidence;
        public string Reason = "";        // clé de traduction (rInstallDir, rExactName...)
        public bool Selected;
        public bool IsFile { get { return Kind == ResKind.Folder || Kind == ResKind.File || Kind == ResKind.Shortcut; } }
    }

    // Ce qu'on sait du programme : de quoi reconnaître ses restes.
    class AppProfile
    {
        public string Name = "", Publisher = "", Location = "", KeyName = "", StoreFamily = "";
        public readonly HashSet<string> NameKeys = new HashSet<string>();
        public readonly HashSet<string> PubKeys = new HashSet<string>();
        public readonly List<string> OtherRoots = new List<string>();      // dossiers d'AUTRES programmes installés
        public readonly HashSet<string> OtherNames = new HashSet<string>(); // noms normalisés des autres programmes

        static readonly string[] CorpWords = { "inc", "ltd", "llc", "corp", "corporation", "co", "gmbh", "sa", "limited", "pbc", "ag", "bv", "srl", "the", "company" };

        static string StripNoise(string name)
        {
            string s = Regex.Replace(name ?? "", @"\([^)]*\)", " ");
            s = Regex.Replace(s, @"\b(x64|x86|amd64|64-?bit|32-?bit)\b", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bv?\d+(\.\d+)+\b", " ");
            return s;
        }

        static void AddKey(HashSet<string> set, string s)
        {
            string n = IconResolver.Norm(s);
            // un nom trop générique ("windows", "setup", "driver"...) ferait remonter des éléments qui n'ont rien à voir
            if (n.Length >= 3 && !LeftoverScanner.IsGenericName(n)) set.Add(n);
        }

        void Build(IEnumerable<Prog> all, Prog self)
        {
            AddKey(NameKeys, Name);
            AddKey(NameKeys, StripNoise(Name));
            if (KeyName.Length >= 4 && !Regex.IsMatch(KeyName, @"^\{?[0-9a-fA-F-]{32,36}\}?$")) AddKey(NameKeys, KeyName);
            if (self != null)
            {
                string up; int ui;
                foreach (string f in new[] { self.IconPath })
                    if (!string.IsNullOrEmpty(f)) AddKey(NameKeys, Path.GetFileNameWithoutExtension(f));
                Programs.ParseIcon("", self.Uninstall, out up, out ui);
                if (!string.IsNullOrEmpty(up))
                {
                    string b = Path.GetFileNameWithoutExtension(up).ToLowerInvariant();
                    if (!(b.Contains("unins") || b.Contains("update") || b.Contains("setup") || b.Contains("install"))) AddKey(NameKeys, b);
                }
            }
            string pub = Regex.Replace(Publisher ?? "", @"[^\w\s]", " ");
            foreach (string w in CorpWords) pub = Regex.Replace(pub, @"\b" + w + @"\b", " ", RegexOptions.IgnoreCase);
            AddKey(PubKeys, pub);

            // autres programmes installés : leurs dossiers et leurs noms ne doivent jamais être touchés
            foreach (Prog o in all)
            {
                if (o == self) continue;
                if (o.KeyName.Length > 0 && o.KeyName == KeyName && o.SourceKey == (self == null ? "" : self.SourceKey)) continue;
                string on = IconResolver.Norm(o.Name);
                if (NameKeys.Contains(on)) continue;   // même programme listé deux fois (vues 32/64 bits)
                OtherNames.Add(on);
                if (!string.IsNullOrEmpty(o.Location) && o.Location.Length > 3) OtherRoots.Add(o.Location.TrimEnd('\\'));
                string r = null;
                try { r = Programs.FindRoot(o); } catch { }
                if (r != null) OtherRoots.Add(r.TrimEnd('\\'));
            }
        }

        public static AppProfile From(Prog p, IEnumerable<Prog> all)
        {
            var a = new AppProfile { Name = p.Name, Publisher = p.Publisher, Location = (p.Location ?? "").TrimEnd('\\'), KeyName = p.KeyName, StoreFamily = p.StoreFamily };
            a.Build(all, p);
            return a;
        }

        public static AppProfile FromName(string name, string publisher, IEnumerable<Prog> all)
        {
            var a = new AppProfile { Name = name, Publisher = publisher ?? "" };
            a.Build(all, null);
            return a;
        }
    }

    static class LeftoverScanner
    {
        static readonly HashSet<string> ProtectedNames = new HashSet<string> {
            "microsoft", "windows", "classes", "policies", "wow6432node", "registeredapplications", "clients", "commonfiles",
            "windowsapps", "microsoftshared", "packages", "temp", "programs", "system32", "software", "windowsnt", "internetexplorer",
            "windowspowershell", "dotnet", "referenceassemblies", "modifiablewindowsapps", "windowsdefender" };

        static readonly HashSet<string> GenericWords = new HashSet<string> {
            "app", "apps", "setup", "install", "installer", "update", "updater", "service", "services", "tools", "tool", "driver", "drivers",
            "launcher", "client", "data", "common", "shared", "runtime", "framework", "sdk", "game", "games", "server", "desktop", "program",
            "programs", "files", "system", "user", "users", "office", "player", "browser", "manager" };

        public static bool IsGenericName(string norm) { return ProtectedNames.Contains(norm) || GenericWords.Contains(norm); }

        static string Env(Environment.SpecialFolder f) { return Environment.GetFolderPath(f); }

        static bool UnderWindows(string path)
        {
            string win = Env(Environment.SpecialFolder.Windows).TrimEnd('\\');
            return path.Equals(win, StringComparison.OrdinalIgnoreCase) || path.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsProtectedPath(string path)
        {
            string p = (path ?? "").TrimEnd('\\');
            return p.Length <= 3 || Programs.IsBroadDir(p) || UnderWindows(p);
        }

        // ---- Appartenance du nom d'un élément au programme
        static Conf? MatchName(AppProfile a, string childNorm)
        {
            if (childNorm.Length < 3 || ProtectedNames.Contains(childNorm) || a.OtherNames.Contains(childNorm)) return null;
            if (a.NameKeys.Contains(childNorm)) return Conf.Safe;
            foreach (string key in a.NameKeys)
            {
                if (key.Length >= 5 && childNorm.Length >= 5 && childNorm.Contains(key)) return Conf.Probable;
                if (key.Length >= 6 && childNorm.Length >= 6 && key.Contains(childNorm) && childNorm.Length * 10 >= key.Length * 6) return Conf.Doubtful;
            }
            return null;
        }

        static bool IsSharedPath(AppProfile a, string path)
        {
            string p = path.TrimEnd('\\');
            foreach (string o in a.OtherRoots)
                if (o.Equals(p, StringComparison.OrdinalIgnoreCase) || o.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        static void AddFile(AppProfile a, List<Residue> res, string path, ResKind kind, Conf conf, string reason)
        {
            if (IsProtectedPath(path) || IsSharedPath(a, path)) return;
            res.Add(new Residue { Kind = kind, Path = path.TrimEnd('\\'), Confidence = conf, Reason = reason, Selected = conf == Conf.Safe });
        }

        static void AddReg(AppProfile a, List<Residue> res, RegistryHive hive, string sub, string valueName, Conf conf, string reason)
        {
            string[] seg = sub.Split('\\');
            if (seg.Length < 2) return;
            if (ProtectedNames.Contains(IconResolver.Norm(seg[seg.Length - 1])) && valueName.Length == 0) return;
            if (a.OtherNames.Contains(IconResolver.Norm(seg[seg.Length - 1]))) return;
            string hv = hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
            res.Add(new Residue { Kind = valueName.Length > 0 ? ResKind.RegValue : ResKind.RegKey, Hive = hive, SubPath = sub, ValueName = valueName,
                Path = hv + "\\" + sub, Confidence = conf, Reason = reason, Selected = conf == Conf.Safe });
        }

        // ---- Fichiers et dossiers
        static void ScanFiles(AppProfile a, List<Residue> res, CancellationToken ct)
        {
            if (a.Location.Length > 3 && Directory.Exists(a.Location) && !IsProtectedPath(a.Location))
                AddFile(a, res, a.Location, ResKind.Folder, Conf.Safe, "rInstallDir");

            string local = Env(Environment.SpecialFolder.LocalApplicationData);
            string profile = Env(Environment.SpecialFolder.UserProfile);
            var roots = new List<KeyValuePair<string, Conf>>();   // dossier -> confiance maximale autorisée (les données utilisateur restent "Douteux")
            Action<string, Conf> add = delegate(string p, Conf floor) { if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) roots.Add(new KeyValuePair<string, Conf>(p, floor)); };
            add(Env(Environment.SpecialFolder.ProgramFiles), Conf.Safe);
            add(Env(Environment.SpecialFolder.ProgramFilesX86), Conf.Safe);
            add(Env(Environment.SpecialFolder.CommonApplicationData), Conf.Safe);
            add(local, Conf.Safe);
            add(Path.Combine(local, "Programs"), Conf.Safe);
            add(Env(Environment.SpecialFolder.ApplicationData), Conf.Safe);
            add(Path.Combine(profile, @"AppData\LocalLow"), Conf.Safe);
            add(Path.GetTempPath(), Conf.Probable);
            add(Env(Environment.SpecialFolder.MyDocuments), Conf.Doubtful);                 // sauvegardes de jeux, etc. : jamais "Sûr"
            add(Path.Combine(profile, "Saved Games"), Conf.Doubtful);

            foreach (var root in roots)
            {
                if (ct.IsCancellationRequested) return;
                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFileSystemEntries(root.Key).ToList(); } catch { continue; }
                foreach (string e in entries)
                {
                    string name = Path.GetFileName(e);
                    bool isDir = Directory.Exists(e);
                    string n = IconResolver.Norm(isDir ? name : Path.GetFileNameWithoutExtension(name));
                    Conf? c = MatchName(a, n);
                    if (c.HasValue)
                    {
                        Conf conf = (Conf)Math.Max((int)c.Value, (int)root.Value);
                        AddFile(a, res, e, isDir ? ResKind.Folder : ResKind.File, conf,
                            root.Value == Conf.Doubtful ? "rUserData" : c.Value == Conf.Safe ? "rExactName" : c.Value == Conf.Probable ? "rContainsName" : "rFuzzyName");
                    }
                    else if (isDir && a.PubKeys.Contains(n) && !ProtectedNames.Contains(n))
                    {
                        // Dossier de l'éditeur : on ne le propose JAMAIS entier (il peut servir à d'autres programmes) ;
                        // on regarde dedans, et on ne propose le dossier que s'il est vide.
                        List<string> inner;
                        try { inner = Directory.EnumerateFileSystemEntries(e).ToList(); } catch { continue; }
                        if (inner.Count == 0) AddFile(a, res, e, ResKind.Folder, Conf.Doubtful, "rEmptyPublisher");
                        foreach (string ie in inner)
                        {
                            bool iDir = Directory.Exists(ie);
                            Conf? ic = MatchName(a, IconResolver.Norm(iDir ? Path.GetFileName(ie) : Path.GetFileNameWithoutExtension(ie)));
                            if (ic.HasValue)
                                AddFile(a, res, ie, iDir ? ResKind.Folder : ResKind.File, (Conf)Math.Max((int)ic.Value, (int)root.Value),
                                    ic.Value == Conf.Safe ? "rExactName" : ic.Value == Conf.Probable ? "rContainsName" : "rFuzzyName");
                        }
                    }
                }
            }

            // Applis du Store : dossier de données du paquet
            if (a.StoreFamily.Length > 0)
            {
                string pk = Path.Combine(local, "Packages", a.StoreFamily);
                if (Directory.Exists(pk)) AddFile(a, res, pk, ResKind.Folder, Conf.Safe, "rPackageData");
            }
        }

        // ---- Raccourcis (menu Démarrer, bureau)
        static string LnkTarget(string lnk)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                return Convert.ToString(sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null));
            }
            catch { return ""; }
        }

        static void ScanShortcuts(AppProfile a, List<Residue> res, CancellationToken ct)
        {
            string[] startRoots = {
                Path.Combine(Env(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                Path.Combine(Env(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs") };
            foreach (string root in startRoots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string d in Directory.GetDirectories(root))     // dossiers du menu Démarrer au nom du programme
                    {
                        Conf? c = MatchName(a, IconResolver.Norm(Path.GetFileName(d)));
                        if (c.HasValue && c.Value != Conf.Doubtful) AddFile(a, res, d, ResKind.Folder, c.Value, "rStartFolder");
                    }
                }
                catch { }
                IEnumerable<string> lnks;
                try { lnks = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).ToList(); } catch { continue; }
                foreach (string l in lnks) CheckLnk(a, res, l, ct);
            }
            string[] desktops = { Env(Environment.SpecialFolder.DesktopDirectory), Env(Environment.SpecialFolder.CommonDesktopDirectory) };
            foreach (string dd in desktops)
            {
                if (!Directory.Exists(dd)) continue;
                try { foreach (string l in Directory.GetFiles(dd, "*.lnk")) CheckLnk(a, res, l, ct); } catch { }
            }
        }

        static void CheckLnk(AppProfile a, List<Residue> res, string lnk, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return;
            Conf? c = MatchName(a, IconResolver.Norm(Path.GetFileNameWithoutExtension(lnk)));
            if (c.HasValue && c.Value != Conf.Doubtful) { AddFile(a, res, lnk, ResKind.Shortcut, c.Value, "rShortcutName"); return; }
            if (a.Location.Length > 3)
            {
                string target = LnkTarget(lnk);
                if (target.Length > 0 && target.StartsWith(a.Location + "\\", StringComparison.OrdinalIgnoreCase))
                    AddFile(a, res, lnk, ResKind.Shortcut, Conf.Safe, "rShortcutTarget");
            }
        }

        // ---- Registre
        static List<string> Subkeys(RegistryHive hive, string path)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = bk.OpenSubKey(path))
                    return k == null ? new List<string>() : k.GetSubKeyNames().ToList();
            }
            catch { return new List<string>(); }
        }

        static bool KeyIsEmpty(RegistryHive hive, string path)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = bk.OpenSubKey(path))
                    return k != null && k.SubKeyCount == 0 && k.ValueCount == 0;
            }
            catch { return false; }
        }

        static string ReadStr(RegistryHive hive, string path, string name)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = bk.OpenSubKey(path))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v == null ? "" : Convert.ToString(v);
                }
            }
            catch { return ""; }
        }

        static void ScanRegistry(AppProfile a, List<Residue> res, CancellationToken ct)
        {
            // 1. Entrées "Désinstaller un programme" laissées derrière
            string[][] uninstallRoots = {
                new[] { "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" },
                new[] { "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" },
                new[] { "HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" } };
            foreach (string[] ur in uninstallRoots)
            {
                RegistryHive h = ur[0] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                foreach (string sub in Subkeys(h, ur[1]))
                {
                    string full = ur[1] + "\\" + sub;
                    string dn = ReadStr(h, full, "DisplayName");
                    bool byKey = a.KeyName.Length > 0 && sub.Equals(a.KeyName, StringComparison.OrdinalIgnoreCase);
                    bool byName = dn.Length > 0 && a.NameKeys.Contains(IconResolver.Norm(dn));
                    if (byKey || byName) AddReg(a, res, h, full, "", Conf.Safe, "rUninstallKey");
                }
            }

            // 2. Clés de logiciel : HKCU\SOFTWARE, HKLM\SOFTWARE, HKLM\SOFTWARE\WOW6432Node
            string[][] swRoots = { new[] { "HKCU", "SOFTWARE" }, new[] { "HKLM", "SOFTWARE" }, new[] { "HKLM", @"SOFTWARE\WOW6432Node" } };
            foreach (string[] sr in swRoots)
            {
                if (ct.IsCancellationRequested) return;
                RegistryHive h = sr[0] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                foreach (string child in Subkeys(h, sr[1]))
                {
                    string n = IconResolver.Norm(child);
                    string childPath = sr[1] + "\\" + child;
                    Conf? c = MatchName(a, n);
                    if (c.HasValue) { AddReg(a, res, h, childPath, "", c.Value, c.Value == Conf.Safe ? "rExactName" : c.Value == Conf.Probable ? "rContainsName" : "rFuzzyName"); continue; }
                    if (a.PubKeys.Contains(n) && !ProtectedNames.Contains(n))
                    {
                        // clé de l'éditeur : jamais entière (partagée) ; seulement ce qui porte le nom du programme, ou la clé si elle est vide
                        if (KeyIsEmpty(h, childPath)) AddReg(a, res, h, childPath, "", Conf.Doubtful, "rEmptyPublisher");
                        foreach (string g in Subkeys(h, childPath))
                        {
                            Conf? gc = MatchName(a, IconResolver.Norm(g));
                            if (gc.HasValue) AddReg(a, res, h, childPath + "\\" + g, "", gc.Value, gc.Value == Conf.Safe ? "rExactName" : gc.Value == Conf.Probable ? "rContainsName" : "rFuzzyName");
                        }
                    }
                }
            }

            // 3. Démarrage automatique (Run / RunOnce) : valeurs qui pointent vers le programme
            string[][] runKeys = {
                new[] { "HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run" }, new[] { "HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce" },
                new[] { "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run" }, new[] { "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce" },
                new[] { "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" } };
            foreach (string[] rk in runKeys)
            {
                RegistryHive h = rk[0] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                try
                {
                    using (RegistryKey bk = RegistryKey.OpenBaseKey(h, RegistryView.Registry64))
                    using (RegistryKey k = bk.OpenSubKey(rk[1]))
                    {
                        if (k == null) continue;
                        foreach (string vn in k.GetValueNames())
                        {
                            string data = Convert.ToString(k.GetValue(vn));
                            if (vn.Length == 0) continue;
                            if (a.Location.Length > 3 && data.IndexOf(a.Location, StringComparison.OrdinalIgnoreCase) >= 0)
                                AddReg(a, res, h, rk[1], vn, Conf.Safe, "rRunEntry");
                            else
                            {
                                Conf? c = MatchName(a, IconResolver.Norm(vn));
                                if (c.HasValue && c.Value != Conf.Doubtful) AddReg(a, res, h, rk[1], vn, Conf.Probable, "rRunEntry");
                            }
                        }
                    }
                }
                catch { }
            }

            // 4. App Paths dont l'exécutable est dans le dossier du programme
            if (a.Location.Length > 3)
                foreach (string ap in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths" })
                    foreach (string sub in Subkeys(RegistryHive.LocalMachine, ap))
                    {
                        string def = ReadStr(RegistryHive.LocalMachine, ap + "\\" + sub, "");
                        if (def.IndexOf(a.Location, StringComparison.OrdinalIgnoreCase) >= 0)
                            AddReg(a, res, RegistryHive.LocalMachine, ap + "\\" + sub, "", Conf.Safe, "rAppPath");
                    }
        }

        // ---- Services
        static void ScanServices(AppProfile a, List<Residue> res)
        {
            const string svcRoot = @"SYSTEM\CurrentControlSet\Services";
            foreach (string svc in Subkeys(RegistryHive.LocalMachine, svcRoot))
            {
                string image = ReadStr(RegistryHive.LocalMachine, svcRoot + "\\" + svc, "ImagePath");
                if (image.Length == 0) continue;
                string imgExp = Environment.ExpandEnvironmentVariables(image).Trim('"');
                bool inLoc = a.Location.Length > 3 && imgExp.IndexOf(a.Location, StringComparison.OrdinalIgnoreCase) >= 0;
                Conf? c = null; string reason = "";
                if (inLoc) { c = Conf.Safe; reason = "rService"; }
                else if (!UnderWindows(imgExp.TrimStart('\\', '?')) && imgExp.IndexOf(@"\windows\", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    Conf? nm = MatchName(a, IconResolver.Norm(svc));
                    if (nm.HasValue && nm.Value != Conf.Doubtful) { c = Conf.Probable; reason = "rServiceName"; }
                }
                if (!c.HasValue || svc.Contains("\"")) continue;
                res.Add(new Residue { Kind = ResKind.Service, Path = svc, Hive = RegistryHive.LocalMachine, SubPath = svcRoot + "\\" + svc,
                    Confidence = c.Value, Reason = reason, Selected = c.Value == Conf.Safe });
            }
        }

        // ---- Tâches planifiées
        static void ScanTasks(AppProfile a, List<Residue> res, CancellationToken ct)
        {
            string tasksRoot = Path.Combine(Env(Environment.SpecialFolder.System), "Tasks");
            if (!Directory.Exists(tasksRoot)) return;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(tasksRoot, "*", SearchOption.AllDirectories).ToList(); } catch { return; }
            foreach (string f in files)
            {
                if (ct.IsCancellationRequested) return;
                string rel = f.Substring(tasksRoot.Length);   // "\Dossier\Nom"
                if (rel.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase) || rel.Contains("\"")) continue;
                Conf? c = null; string reason = "";
                try
                {
                    if (a.Location.Length > 3 && File.ReadAllText(f).IndexOf(a.Location, StringComparison.OrdinalIgnoreCase) >= 0) { c = Conf.Safe; reason = "rTask"; }
                }
                catch { }
                if (!c.HasValue)
                {
                    Conf? nm = MatchName(a, IconResolver.Norm(Path.GetFileName(f)));
                    if (nm.HasValue && nm.Value != Conf.Doubtful) { c = Conf.Probable; reason = "rTaskName"; }
                }
                if (c.HasValue)
                    res.Add(new Residue { Kind = ResKind.Task, Path = rel, Confidence = c.Value, Reason = reason, Selected = c.Value == Conf.Safe });
            }
        }

        // ---- Point d'entrée
        public static List<Residue> Scan(AppProfile a, CancellationToken ct)
        {
            var res = new List<Residue>();
            ScanFiles(a, res, ct);
            ScanShortcuts(a, res, ct);
            ScanRegistry(a, res, ct);
            ScanServices(a, res);
            ScanTasks(a, res, ct);

            // doublons, et éléments contenus dans un dossier déjà proposé
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unique = new List<Residue>();
            foreach (Residue r in res.OrderBy(x => (int)x.Confidence).ThenBy(x => x.Path.Length))
                if (seen.Add((int)r.Kind + "|" + r.Path + "|" + r.ValueName)) unique.Add(r);
            var folders = unique.Where(r => r.Kind == ResKind.Folder).Select(r => r.Path).ToList();
            unique = unique.Where(r => !r.IsFile || !folders.Any(f => r.Path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))).ToList();

            // tailles (en parallèle)
            try
            {
                Parallel.ForEach(unique.Where(r => r.IsFile), new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, r =>
                {
                    try { r.Size = r.Kind == ResKind.Folder ? Disk.DirSize(r.Path, ct) : new FileInfo(r.Path).Length; } catch { }
                });
            }
            catch (OperationCanceledException) { }
            return unique.OrderBy(r => (int)r.Confidence).ThenBy(r => (int)r.Kind).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Le programme est-il encore installé ? (si oui, on refuse de chercher des "restes")
        public static bool StillInstalled(AppProfile a, IEnumerable<Prog> currentList)
        {
            foreach (Prog p in Programs.Registry(false))
            {
                if (a.KeyName.Length > 0 && p.KeyName.Equals(a.KeyName, StringComparison.OrdinalIgnoreCase) && IconResolver.Norm(p.Name) == IconResolver.Norm(a.Name)) return true;
                if (a.NameKeys.Contains(IconResolver.Norm(p.Name))) return true;
            }
            foreach (Prog p in currentList)
                if (p.IsStore && a.NameKeys.Contains(IconResolver.Norm(p.Name)) && Directory.Exists(p.Location ?? "")) return true;
            return false;
        }
    }

    // =====================================================================================================
    // Nettoyage : quarantaine, sauvegarde .reg, simulation, journal
    // =====================================================================================================
    class CleanResult
    {
        public int Ok, Simulated;
        public long QuarantinedBytes, DeletedBytes;
        public string BatchId = "";
        public readonly List<string> Errors = new List<string>();
        public readonly List<Residue> Done = new List<Residue>();
    }

    static class Cleaner
    {
        public static string DataDir { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SZ-Data"); } }
        public static string BatchesDir { get { return Path.Combine(DataDir, "batches"); } }

        static readonly object logLock = new object();
        public static void Log(string action, string target)
        {
            try
            {
                lock (logLock)
                {
                    Directory.CreateDirectory(DataDir);
                    File.AppendAllText(Path.Combine(DataDir, "journal.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + action + " | " + target + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }

        public static int Exec(string exe, string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (Process pr = Process.Start(psi))
                {
                    string so = pr.StandardOutput.ReadToEnd(), se = pr.StandardError.ReadToEnd();
                    pr.WaitForExit(60000);
                    output = so + se;
                    return pr.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }

        static void ClearAttributes(string path)
        {
            try
            {
                if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); return; }
                foreach (FileSystemInfo e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                    try { e.Attributes = FileAttributes.Normal; } catch { }
            }
            catch { }
        }

        public static void DeleteTree(string path)
        {
            ClearAttributes(path);
            if (File.Exists(path)) File.Delete(path); else Directory.Delete(path, true);
        }

        static bool RegExport(string fullKey, string file)
        {
            if (fullKey.Contains("\"")) return false;
            string o;
            int rc = Exec("reg.exe", "export \"" + fullKey + "\" \"" + file + "\" /y /reg:64", out o);
            return rc == 0 && File.Exists(file);
        }

        static string HiveName(RegistryHive h) { return h == RegistryHive.LocalMachine ? "HKLM" : "HKCU"; }

        public static CleanResult Run(List<Residue> items, string programName, bool simulate, bool permanent, Action<string> progress)
        {
            var result = new CleanResult();
            result.BatchId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string batchDir = Path.Combine(BatchesDir, result.BatchId);
            var manifest = new List<string>();
            manifest.Add("#" + programName + "|" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if (!simulate) Directory.CreateDirectory(batchDir);
            Log(simulate ? "SIMULATION START" : "CLEAN START", programName + " (" + items.Count + " items, " + (permanent ? "permanent" : "quarantine") + ")");

            int idx = 0;
            foreach (Residue r in items)
            {
                idx++;
                if (progress != null) progress(r.Path);
                try
                {
                    // contrôle de dernière minute : on ne touche jamais aux chemins protégés
                    if (r.IsFile && LeftoverScanner.IsProtectedPath(r.Path)) { result.Errors.Add(r.Path + ": protected path"); continue; }
                    if (simulate) { Log("SIMULATION", r.Kind + " " + r.Path + (r.ValueName.Length > 0 ? " [" + r.ValueName + "]" : "")); result.Simulated++; continue; }

                    switch (r.Kind)
                    {
                        case ResKind.Folder:
                        case ResKind.File:
                        case ResKind.Shortcut:
                            if (!File.Exists(r.Path) && !Directory.Exists(r.Path)) { result.Done.Add(r); result.Ok++; break; }   // déjà parti
                            if (permanent)
                            {
                                DeleteTree(r.Path);
                                result.DeletedBytes += r.Size;
                                Log("DELETE", r.Path);
                            }
                            else
                            {
                                string vol = Path.GetPathRoot(r.Path);
                                string qroot = Path.Combine(vol, "SZ-Quarantine", result.BatchId);   // même volume => simple renommage, aucun espace consommé
                                Directory.CreateDirectory(qroot);
                                try { File.SetAttributes(Path.Combine(vol, "SZ-Quarantine"), FileAttributes.Hidden); } catch { }
                                string dest = Path.Combine(qroot, idx + "_" + Path.GetFileName(r.Path));
                                if (Directory.Exists(r.Path)) Directory.Move(r.Path, dest); else File.Move(r.Path, dest);
                                manifest.Add("F|" + r.Path + "|" + dest);
                                result.QuarantinedBytes += r.Size;
                                Log("QUARANTINE", r.Path + " -> " + dest);
                            }
                            break;

                        case ResKind.RegKey:
                        case ResKind.RegValue:
                        {
                            string full = HiveName(r.Hive) + "\\" + r.SubPath;
                            string rf = Path.Combine(batchDir, "reg_" + idx + ".reg");
                            if (!RegExport(full, rf)) { result.Errors.Add(r.Path + ": backup failed, not deleted"); break; }   // pas de sauvegarde = pas de suppression
                            manifest.Add("R|" + rf);
                            using (RegistryKey bk = RegistryKey.OpenBaseKey(r.Hive, RegistryView.Registry64))
                            {
                                if (r.Kind == ResKind.RegKey) bk.DeleteSubKeyTree(r.SubPath, false);
                                else using (RegistryKey k = bk.OpenSubKey(r.SubPath, true)) { if (k != null) k.DeleteValue(r.ValueName, false); }
                            }
                            Log("REG DELETE", full + (r.ValueName.Length > 0 ? " [" + r.ValueName + "]" : "") + " (backup " + rf + ")");
                            break;
                        }

                        case ResKind.Service:
                        {
                            string o;
                            string rf = Path.Combine(batchDir, "svc_" + idx + ".reg");
                            if (!RegExport("HKLM\\" + r.SubPath, rf)) { result.Errors.Add(r.Path + ": backup failed, not deleted"); break; }
                            manifest.Add("R|" + rf);
                            Exec("sc.exe", "stop \"" + r.Path + "\"", out o);
                            int rc = Exec("sc.exe", "delete \"" + r.Path + "\"", out o);
                            if (rc != 0) { result.Errors.Add(r.Path + ": sc delete -> " + o.Trim()); break; }
                            Log("SERVICE DELETE", r.Path + " (backup " + rf + ")");
                            break;
                        }

                        case ResKind.Task:
                        {
                            string xml;
                            int rq = Exec("schtasks.exe", "/Query /TN \"" + r.Path + "\" /XML", out xml);
                            string xf = Path.Combine(batchDir, "task_" + idx + ".xml");
                            if (rq != 0) { result.Errors.Add(r.Path + ": task export failed, not deleted"); break; }
                            File.WriteAllText(xf, xml, Encoding.Unicode);
                            manifest.Add("T|" + r.Path + "|" + xf);
                            string o;
                            int rc = Exec("schtasks.exe", "/Delete /TN \"" + r.Path + "\" /F", out o);
                            if (rc != 0) { result.Errors.Add(r.Path + ": schtasks -> " + o.Trim()); break; }
                            Log("TASK DELETE", r.Path + " (backup " + xf + ")");
                            break;
                        }
                    }
                    if (result.Errors.Count == 0 || !result.Errors[result.Errors.Count - 1].StartsWith(r.Path)) { result.Done.Add(r); result.Ok++; }
                }
                catch (Exception ex)
                {
                    result.Errors.Add(r.Path + ": " + ex.Message);
                    Log("ERROR", r.Path + ": " + ex.Message);
                }
            }

            if (!simulate)
            {
                try { File.WriteAllLines(Path.Combine(batchDir, "manifest.txt"), manifest.ToArray(), Encoding.UTF8); } catch { }
                Log("CLEAN END", programName + " ok=" + result.Ok + " errors=" + result.Errors.Count);
            }
            return result;
        }
    }

    // =====================================================================================================
    // Quarantaine : liste, restauration, suppression définitive
    // =====================================================================================================
    class QBatch
    {
        public string Id = "", Dir = "", Program = "", Date = "";
        public List<string> Lines = new List<string>();
        public int Count { get { return Lines.Count; } }
        public long Size;   // taille des fichiers en quarantaine
    }

    static class Quarantine
    {
        public static List<QBatch> List()
        {
            var list = new List<QBatch>();
            if (!Directory.Exists(Cleaner.BatchesDir)) return list;
            foreach (string d in Directory.GetDirectories(Cleaner.BatchesDir))
            {
                string mf = Path.Combine(d, "manifest.txt");
                if (!File.Exists(mf)) continue;
                var b = new QBatch { Id = Path.GetFileName(d), Dir = d };
                try
                {
                    foreach (string line in File.ReadAllLines(mf, Encoding.UTF8))
                    {
                        if (line.StartsWith("#")) { string[] h = line.Substring(1).Split('|'); b.Program = h[0]; if (h.Length > 1) b.Date = h[1]; }
                        else if (line.Length > 2) b.Lines.Add(line);
                    }
                }
                catch { continue; }
                foreach (string l in b.Lines)
                {
                    string[] f = l.Split('|');
                    if (f[0] == "F" && f.Length >= 3)
                        try { b.Size += Directory.Exists(f[2]) ? Disk.DirSize(f[2], CancellationToken.None) : new FileInfo(f[2]).Length; } catch { }
                }
                list.Add(b);
            }
            return list.OrderByDescending(b => b.Id).ToList();
        }

        // Remet les éléments à leur place d'origine. Retourne les erreurs (liste vide = tout restauré).
        public static List<string> Restore(QBatch b)
        {
            var errors = new List<string>();
            var remaining = new List<string>();
            foreach (string l in b.Lines)
            {
                string[] f = l.Split('|');
                try
                {
                    if (f[0] == "F")
                    {
                        string orig = f[1], q = f[2];
                        if (File.Exists(orig) || Directory.Exists(orig)) throw new IOException("target already exists");
                        Directory.CreateDirectory(Path.GetDirectoryName(orig));
                        if (Directory.Exists(q)) Directory.Move(q, orig); else File.Move(q, orig);
                        Cleaner.Log("RESTORE", orig);
                    }
                    else if (f[0] == "R")
                    {
                        string o;
                        if (Cleaner.Exec("reg.exe", "import \"" + f[1] + "\" /reg:64", out o) != 0) throw new IOException(o.Trim());
                        Cleaner.Log("REG RESTORE", f[1]);
                    }
                    else if (f[0] == "T")
                    {
                        string o;
                        if (Cleaner.Exec("schtasks.exe", "/Create /TN \"" + f[1] + "\" /XML \"" + f[2] + "\" /F", out o) != 0) throw new IOException(o.Trim());
                        Cleaner.Log("TASK RESTORE", f[1]);
                    }
                }
                catch (Exception ex) { errors.Add(f.Length > 1 ? f[1] + ": " + ex.Message : ex.Message); remaining.Add(l); }
            }
            try
            {
                if (remaining.Count == 0) Directory.Delete(b.Dir, true);
                else File.WriteAllLines(Path.Combine(b.Dir, "manifest.txt"), new[] { "#" + b.Program + "|" + b.Date }.Concat(remaining).ToArray(), Encoding.UTF8);
            }
            catch { }
            CleanEmptyQuarantineDirs(b);
            return errors;
        }

        // Supprime DÉFINITIVEMENT le contenu de la quarantaine (c'est là que l'espace disque est vraiment libéré).
        public static List<string> Purge(QBatch b)
        {
            var errors = new List<string>();
            foreach (string l in b.Lines)
            {
                string[] f = l.Split('|');
                if (f[0] != "F" || f.Length < 3) continue;
                try
                {
                    if (Directory.Exists(f[2]) || File.Exists(f[2]))
                    {
                        // attributs en lecture seule éventuels
                        if (File.Exists(f[2])) { File.SetAttributes(f[2], FileAttributes.Normal); File.Delete(f[2]); }
                        else
                        {
                            foreach (FileSystemInfo e in new DirectoryInfo(f[2]).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)) try { e.Attributes = FileAttributes.Normal; } catch { }
                            Directory.Delete(f[2], true);
                        }
                    }
                    Cleaner.Log("PURGE", f[2]);
                }
                catch (Exception ex) { errors.Add(f[2] + ": " + ex.Message); }
            }
            if (errors.Count == 0) { try { Directory.Delete(b.Dir, true); } catch { } }
            CleanEmptyQuarantineDirs(b);
            return errors;
        }

        static void CleanEmptyQuarantineDirs(QBatch b)
        {
            foreach (string l in b.Lines)
            {
                string[] f = l.Split('|');
                if (f[0] != "F" || f.Length < 3) continue;
                try
                {
                    string batchQ = Path.GetDirectoryName(f[2]);
                    if (Directory.Exists(batchQ) && !Directory.EnumerateFileSystemEntries(batchQ).Any()) Directory.Delete(batchQ);
                    string root = Path.GetDirectoryName(batchQ);
                    if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
                }
                catch { }
            }
        }
    }
}
