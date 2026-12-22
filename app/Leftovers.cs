// Exile - recherche des restes d'un programme désinstallé + nettoyage sécurisé. Compatible C# 5.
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

namespace Exile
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
        public bool AsLink;               // le dossier est un lien : il ne pèse rien, sa destination n'est pas concernée
        public string Reason = "";        // clé de traduction (rInstallDir, rExactName...)
        public string Note = "";          // précision affichée après la raison (contenu du dossier, autre version installée...)
        public string Program = "";       // désinstallation de plusieurs programmes : à qui appartient ce reste
        public bool Selected;
        public bool IsFile { get { return Kind == ResKind.Folder || Kind == ResKind.File || Kind == ResKind.Shortcut; } }
    }

    // Ce qu'on sait du programme : de quoi reconnaître ses restes.
    class AppProfile
    {
        public string Name = "", Publisher = "", Location = "", RealLocation = "", KeyName = "", StoreFamily = "";
        public bool LocationGuessed;      // emplacement deviné d'après le nom : jamais "Sûr"
        public bool LocationOdd;          // le nom du dossier n'a rien à voir avec le programme ("Mes jeux") : jamais "Sûr" non plus
        public Conf LocConf { get { return LocationGuessed || LocationOdd ? Conf.Probable : Conf.Safe; } }   // vaut aussi pour ce qui pointe vers ce dossier
        public string Nested = "";        // jeu Steam rangé dans le dossier de Steam lui-même
        public string OwnEntry = "";      // sa propre entrée de désinstallation ("HKLM\SOFTWARE\...")
        public bool Twin;                 // une autre entrée au même nom est encore installée, au même endroit ou à un endroit inconnu : rien n'est pré-coché
        public readonly HashSet<string> Shared = new HashSet<string>();     // noms qui sont AUSSI ceux de l'éditeur d'un autre programme installé
        public readonly HashSet<string> OtherEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // entrées de désinstallation des autres programmes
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

        public static string PubKey(string publisher)
        {
            string pub = Regex.Replace(publisher ?? "", @"[^\w\s]", " ");
            foreach (string w in CorpWords) pub = Regex.Replace(pub, @"\b" + w + @"\b", " ", RegexOptions.IgnoreCase);
            return IconResolver.Norm(pub);
        }

        static string FolderOf(Prog o) { return (!string.IsNullOrEmpty(o.Folder) ? o.Folder : o.Location ?? "").Trim().Trim('"').TrimEnd('\\'); }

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
            // Vrais noms du programme, avant d'y ajouter ceux de ses exécutables : eux seuls disent si une autre entrée est le MÊME programme.
            var ownNames = new HashSet<string>(NameKeys);
            List<Prog> everyone = all.ToList();
            var othersNames = new HashSet<string>(everyone.Where(o => o != self && !ownNames.Contains(IconResolver.Norm(o.Name))).SelectMany(o => new[] { IconResolver.Norm(o.Name), IconResolver.Norm(StripNoise(o.Name)) }));
            // Le nom d'un exécutable n'identifie le programme que s'il est rangé chez lui et ne porte pas le nom d'un autre : un jeu Steam
            // se désinstalle avec "steam.exe", et sans ce contrôle Steam lui-même passerait pour un reste du jeu.
            Action<string> addExe = f =>
            {
                string n = Sys.BaseOf(f);
                if (Regex.IsMatch(n, "unins|update|setup|install", RegexOptions.IgnoreCase)) return;   // outil d'installation : le même nom partout
                if (Location.Length > 3 && !f.StartsWith(Location + "\\", StringComparison.OrdinalIgnoreCase)) return;
                if (!othersNames.Contains(IconResolver.Norm(n))) AddKey(NameKeys, n);
            };
            if (self != null)
            {
                string up; int ui;
                if (!string.IsNullOrEmpty(self.IconPath)) addExe(self.IconPath);
                Programs.ParseIcon("", self.Uninstall, out up, out ui);
                if (!string.IsNullOrEmpty(up))
                    addExe(up);
            }
            AddKey(PubKeys, PubKey(Publisher));

            // autres programmes installés : leurs dossiers et leurs noms ne doivent jamais être touchés
            var stripped = new List<string>();
            bool twin = false;
            foreach (Prog o in everyone)
            {
                if (o == self) continue;
                string on = IconResolver.Norm(o.Name), his = FolderOf(o);
                bool apart = Location.Length > 3 && his.Length > 3 && !his.Equals(Location, StringComparison.OrdinalIgnoreCase);
                if (ownNames.Contains(on))
                {
                    // Le même nom ne suffit pas à dire que c'est le même programme : deux versions s'appellent souvent pareil.
                    if (self == null || o.IsFolder || (o.KeyName.Length > 0 && o.KeyName == KeyName && !apart)) continue;   // même programme listé deux fois (vues 32/64 bits)
                    if (self.IsStore != o.IsStore)
                    {
                        // La même appli existe en deux versions, Store et classique. Celle du Store n'a que son paquet : tout ce qui porte
                        // le nom (raccourcis, registre, démarrage) sert encore à la version classique.
                        if (self.IsStore) twin = true;
                        else { if (his.Length > 3) OtherRoots.Add(his); continue; }
                    }
                    else if (apart) twin = true;   // deux installations distinctes : seuls son dossier et sa propre entrée sont à elle
                    else { Twin = true; OtherEntries.Add(Programs.EntryPath(o)); continue; }
                }
                OtherEntries.Add(Programs.EntryPath(o));
                string op = PubKey(o.Publisher);
                if (o.Manifest.Length == 0 && NameKeys.Contains(op)) Shared.Add(op);   // "Foo" de l'éditeur "Foo" : le dossier "Foo" sert aussi à ses autres programmes
                OtherNames.Add(on);
                stripped.Add(IconResolver.Norm(StripNoise(o.Name)));
                if (!string.IsNullOrEmpty(o.Folder) && o.Folder.Length > 3) OtherRoots.Add(o.Folder.TrimEnd('\\'));
                if (!string.IsNullOrEmpty(o.Location) && o.Location.Length > 3) OtherRoots.Add(o.Location.TrimEnd('\\'));
                // Dossier exact inconnu : on protège alors tout son dossier racine (plus large, donc plus prudent).
                string r = null;
                if (string.IsNullOrEmpty(o.Folder)) try { r = Programs.FindRoot(o); } catch { }
                if (r != null) OtherRoots.Add(r.TrimEnd('\\'));
            }
            // "Python 3.11" et "Python 3.12" se réduisent tous deux à "python" : ce nom est PARTAGÉ, le dossier et la clé "Python"
            // servent encore à l'autre version. Il ne peut donc pas identifier les restes de celle qu'on retire.
            foreach (string s in stripped)
                if (s.Length >= 3) { OtherNames.Add(s); if (NameKeys.Count > 1) NameKeys.Remove(s); }
            var known = new HashSet<string>(NameKeys.Concat(ownNames).Concat(PubKeys)) { IconResolver.Norm(KeyName), PubKey(Publisher) };
            if (twin) NameKeys.Clear();

            if (Location.IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) > 0) Nested = Location;   // rangé DANS le dossier de Steam, mais bien à lui
            // L'emplacement ne vaut que s'il est propre à ce programme (ni "C:\Program Files", ni un dossier qui en contient d'autres).
            if (LeftoverScanner.IsProtectedPath(Location) || LeftoverScanner.IsSharedPath(this, Location)) Location = "";
            if (Location.Length > 0)
            {
                string real = Locator.RealPath(Location).TrimEnd('\\');
                if (!real.Equals(Location, StringComparison.OrdinalIgnoreCase)) RealLocation = real;   // programme déplacé : lien + vraies données
                LocationOdd = !(self != null && (self.Manifest.Length > 0 || self.IsStore)) && Nested.Length == 0 && !Fits(known);   // Store, Epic, Steam : le lanceur connaît le dossier exact
            }
        }

        // Le dossier (ou l'un de ses deux parents) porte-t-il le nom du programme, de son éditeur ou de son entrée ? Un petit jeu peut
        // déclarer "D:\Mes jeux" : ce dossier contient peut-être tout autre chose, il ne doit pas être coché d'avance.
        bool Fits(HashSet<string> known)
        {
            foreach (string seg in Location.Substring(3).Split('\\').Reverse().Take(3))
            {
                string n = IconResolver.Norm(seg);
                if (n.Length < 2 || LeftoverScanner.IsGenericName(n)) continue;
                if (known.Any(k => k.Length >= 3 && (n.Contains(k) || k.StartsWith(n, StringComparison.Ordinal) || (n.Length >= 4 && k.Contains(n))))) return true;
            }
            return false;
        }

        // 'all' : les programmes encore installés. 'before' : le profil pris avant la désinstallation, quand le lien d'un programme
        // déplacé existait encore (après, on ne saurait plus où étaient ses vrais fichiers).
        public static AppProfile From(Prog p, IEnumerable<Prog> all, AppProfile before = null)
        {
            var a = new AppProfile { Name = p.Name, Publisher = p.Publisher, KeyName = p.KeyName, StoreFamily = p.StoreFamily };
            // Folder est l'emplacement vérifié par Locator ; Location n'est que ce que le programme déclare.
            a.Location = (!string.IsNullOrEmpty(p.Folder) ? p.Folder : p.Location ?? "").Trim().Trim('"').TrimEnd('\\');
            a.LocationGuessed = p.FolderGuessed;
            a.OwnEntry = Programs.EntryPath(p);
            a.Build(all, p);
            if (before != null && a.RealLocation.Length == 0 && before.RealLocation.Length > 3 && !LeftoverScanner.IsProtectedPath(before.RealLocation) && !LeftoverScanner.IsSharedPath(a, before.RealLocation)) a.RealLocation = before.RealLocation;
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
            "programs", "files", "uninstall", "uninstaller", "system", "user", "users", "office", "player", "browser", "manager" };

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

        // Le texte (ligne de commande, tâche...) désigne-t-il un fichier DANS ce dossier ? Une simple recherche de texte
        // confondrait "C:\Program Files\Foo" avec "C:\Program Files\FooBar\x.exe".
        public static bool Mentions(string text, string folder)
        {
            if (string.IsNullOrEmpty(text) || folder.Length <= 3) return false;
            int i = 0;
            while ((i = text.IndexOf(folder, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = i + folder.Length;
                if (end >= text.Length || text[end] == '\\' || text[end] == '"' || text[end] == '<') return true;
                i = end;
            }
            return false;
        }

        static bool InLocation(AppProfile a, string text) { return Mentions(text, a.Location) || Mentions(text, a.RealLocation); }

        // ---- Appartenance du nom d'un élément au programme
        static Conf? MatchName(AppProfile a, string childNorm)
        {
            if (childNorm.Length < 3 || ProtectedNames.Contains(childNorm) || a.OtherNames.Contains(childNorm)) return null;
            if (a.NameKeys.Contains(childNorm)) return Conf.Safe;
            // ressemble autant ou plus à un AUTRE programme installé : on ne le propose pas
            if (a.OtherNames.Any(o => o.Length >= 5 && childNorm.Length >= 5 && (childNorm.Contains(o) || o.StartsWith(childNorm, StringComparison.Ordinal)))) return null;
            foreach (string key in a.NameKeys)
            {
                if (key.Length >= 5 && childNorm.Length >= 5 && childNorm.Contains(key)) return Conf.Probable;
                if (key.Length >= 6 && childNorm.Length >= 6 && key.Contains(childNorm) && childNorm.Length * 10 >= key.Length * 6) return Conf.Doubtful;
            }
            return null;
        }

        public static bool IsSharedPath(AppProfile a, string path)
        {
            string p = path.TrimEnd('\\');
            bool own = a.Nested.Length > 0 && (p + "\\").StartsWith(a.Nested + "\\", StringComparison.OrdinalIgnoreCase);
            foreach (string o in a.OtherRoots)
                if (o.Equals(p, StringComparison.OrdinalIgnoreCase) || o.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase) || (!own && p.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase)))
                    return true;
            return false;
        }

        // Les premiers éléments d'un dossier, pour juger sans avoir à l'ouvrir.
        static string Preview(string dir)
        {
            List<FsItem> l = Fs.List(dir);
            return l.Count == 0 ? L.T("empty", "vide") : L.T("contains ", "contient ") + string.Join(", ", l.OrderByDescending(i => i.IsDir).Take(6).Select(i => i.Name).ToArray()) + (l.Count > 6 ? "... (" + l.Count + ")" : "");
        }

        static void AddFile(AppProfile a, List<Residue> res, string path, ResKind kind, Conf conf, string reason, string note = "")
        {
            if (IsProtectedPath(path) || IsSharedPath(a, path)) return;
            bool link = kind == ResKind.Folder && Fs.IsLink(path);
            res.Add(new Residue { Kind = kind, Path = path.TrimEnd('\\'), Confidence = conf, Reason = reason, Note = note, Selected = conf == Conf.Safe, AsLink = link });
        }

        public static void AddTrace(AppProfile a, List<Residue> res, ResKind kind, RegistryHive hive, string path, string valueName)
        {
            string last = path.Substring(path.LastIndexOf('\\') + 1);
            string norm = IconResolver.Norm(kind == ResKind.Shortcut ? Path.GetFileNameWithoutExtension(last) : last);
            Conf? c = a.Shared.Contains(norm) ? null : MatchName(a, norm);
            Conf conf = c.HasValue && c.Value == Conf.Safe ? Conf.Safe : Conf.Probable;   // un autre logiciel a pu écrire pendant la surveillance
            if (kind == ResKind.RegKey || kind == ResKind.RegValue) AddReg(a, res, hive, path, valueName, conf, "rTrace");
            else if (kind == ResKind.Folder || kind == ResKind.File || kind == ResKind.Shortcut) AddFile(a, res, path, kind, conf, "rTrace");
            else if (kind == ResKind.Service)
            {
                string image = ImageOf(path);
                if (image.Length > 0 && !InWindows(image) && !InOther(a, image)) AddService(res, path, conf, "rTrace");
            }
            else if (kind == ResKind.Task && !path.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase) && !path.Contains("\"") && !a.OtherNames.Contains(IconResolver.Norm(last)) && File.Exists(Env(Environment.SpecialFolder.System) + "\\Tasks" + path))
                res.Add(new Residue { Kind = ResKind.Task, Path = path, Confidence = conf, Reason = "rTrace", Selected = conf == Conf.Safe });
        }

        // Programme lancé par un service, sans guillemets ni préfixe "\??\".
        internal static string ImageOf(string service)
        {
            string s = Environment.ExpandEnvironmentVariables(ReadStr(RegistryHive.LocalMachine, SvcRoot + "\\" + service, "ImagePath")).Trim().TrimStart('"');
            return s.StartsWith(@"\??\") ? s.Substring(4) : s;
        }
        internal static bool InWindows(string image) { return UnderWindows(image) || image.IndexOf(@"\windows\", StringComparison.OrdinalIgnoreCase) >= 0 || image.StartsWith("\\SystemRoot", StringComparison.OrdinalIgnoreCase) || image.StartsWith("system32", StringComparison.OrdinalIgnoreCase); }
        static bool InOther(AppProfile a, string text) { return a.OtherRoots.Any(o => o.Length > 3 && Mentions(text, o)); }
        static void AddService(List<Residue> res, string svc, Conf conf, string reason)
        {
            if (svc.Contains("\"")) return;
            res.Add(new Residue { Kind = ResKind.Service, Path = svc, Hive = RegistryHive.LocalMachine, SubPath = SvcRoot + "\\" + svc, Confidence = conf, Reason = reason, Selected = conf == Conf.Safe });
        }

        static void AddReg(AppProfile a, List<Residue> res, RegistryHive hive, string sub, string valueName, Conf conf, string reason)
        {
            string[] seg = sub.Split('\\');
            if (seg.Length < 2) return;
            if (ProtectedNames.Contains(IconResolver.Norm(seg[seg.Length - 1])) && valueName.Length == 0) return;
            string hv = hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
            if (a.OtherEntries.Contains(hv + "\\" + sub)) return;   // entrée d'un autre programme installé
            if (reason != "rUninstallKey" && a.OtherNames.Contains(IconResolver.Norm(seg[seg.Length - 1]))) return;
            res.Add(new Residue { Kind = valueName.Length > 0 ? ResKind.RegValue : ResKind.RegKey, Hive = hive, SubPath = sub, ValueName = valueName,
                Path = hv + "\\" + sub, Confidence = conf, Reason = reason, Selected = conf == Conf.Safe });
        }

        // ---- Fichiers et dossiers
        static void ScanFiles(AppProfile a, List<Residue> res, CancellationToken ct)
        {
            if (a.Location.Length > 3 && Directory.Exists(a.Location) && !IsProtectedPath(a.Location))
                AddFile(a, res, a.Location, ResKind.Folder, a.LocConf, a.LocationGuessed ? "rGuessedDir" : a.LocationOdd ? "rOddDir" : "rInstallDir", a.LocConf == Conf.Safe ? "" : Preview(a.Location));
            if (a.RealLocation.Length > 3 && Directory.Exists(a.RealLocation) && !IsProtectedPath(a.RealLocation))
                AddFile(a, res, a.RealLocation, ResKind.Folder, a.LocConf, "rMovedDir", a.LocConf == Conf.Safe ? "" : Preview(a.RealLocation));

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
            add(Path.Combine(Env(Environment.SpecialFolder.MyDocuments), "My Games"), Conf.Doubtful);
            add(Path.Combine(profile, "Saved Games"), Conf.Doubtful);
            add(Env(Environment.SpecialFolder.CommonDocuments), Conf.Doubtful);
            foreach (string pf in new[] { "Program Files", "Program Files (x86)", "ProgramData" }) add(Path.Combine(local, "VirtualStore", pf), Conf.Safe);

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
                    Conf? c = a.Shared.Contains(n) ? null : MatchName(a, n);
                    if (c.HasValue)
                    {
                        Conf conf = (Conf)Math.Max((int)c.Value, (int)root.Value);
                        AddFile(a, res, e, isDir ? ResKind.Folder : ResKind.File, conf,
                            root.Value == Conf.Doubtful ? "rUserData" : c.Value == Conf.Safe ? "rExactName" : c.Value == Conf.Probable ? "rContainsName" : "rFuzzyName");
                    }
                    else if (isDir && (a.PubKeys.Contains(n) || a.Shared.Contains(n)) && !ProtectedNames.Contains(n))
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
        public static string LnkTarget(string lnk)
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
                        string dn = IconResolver.Norm(Path.GetFileName(d));
                        Conf? c = a.Shared.Contains(dn) ? null : MatchName(a, dn);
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
                if (InLocation(a, target))
                    AddFile(a, res, lnk, ResKind.Shortcut, a.LocConf, "rShortcutTarget");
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
                    // Sa propre entrée, reconnue à son chemin exact ; ou une autre qui porte son nom et n'est à aucun programme installé.
                    bool own = a.OwnEntry.Equals(ur[0] + "\\" + full, StringComparison.OrdinalIgnoreCase);
                    if (own || (dn.Length > 0 && a.NameKeys.Contains(IconResolver.Norm(dn)))) AddReg(a, res, h, full, "", Conf.Safe, "rUninstallKey");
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
                    Conf? c = a.Shared.Contains(n) ? null : MatchName(a, n);
                    if (c.HasValue) { AddReg(a, res, h, childPath, "", c.Value, c.Value == Conf.Safe ? "rExactName" : c.Value == Conf.Probable ? "rContainsName" : "rFuzzyName"); continue; }
                    if ((a.PubKeys.Contains(n) || a.Shared.Contains(n)) && !ProtectedNames.Contains(n))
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
                            if (InLocation(a, data))
                                AddReg(a, res, h, rk[1], vn, a.LocConf, "rRunEntry");
                            else if (!InOther(a, data))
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
                foreach (RegistryHive h in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                    foreach (string ap in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths" })
                        foreach (string sub in Subkeys(h, ap))
                            if (InLocation(a, ReadStr(h, ap + "\\" + sub, "")))
                                AddReg(a, res, h, ap + "\\" + sub, "", a.LocConf, "rAppPath");
        }

        // ---- Services
        internal const string SvcRoot = @"SYSTEM\CurrentControlSet\Services";
        internal static List<string> Services() { return Subkeys(RegistryHive.LocalMachine, SvcRoot); }

        static void ScanServices(AppProfile a, List<Residue> res)
        {
            foreach (string svc in Services())
            {
                string image = ImageOf(svc);
                if (image.Length == 0) continue;
                if (InLocation(a, image)) { AddService(res, svc, a.LocConf, "rService"); continue; }
                if (InWindows(image) || InOther(a, image)) continue;
                Conf? nm = MatchName(a, IconResolver.Norm(svc));
                if (nm.HasValue && nm.Value != Conf.Doubtful) AddService(res, svc, Conf.Probable, "rServiceName");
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
                    if (a.Location.Length > 3 && InLocation(a, File.ReadAllText(f))) { c = a.LocConf; reason = "rTask"; }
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
            Monitor.AddTraces(a, res);   // ce qu'une installation surveillée avait créé

            // doublons, et éléments contenus dans un dossier déjà proposé
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unique = new List<Residue>();
            foreach (Residue r in res.OrderBy(x => (int)x.Confidence).ThenBy(x => x.Path.Length))
                if (seen.Add((int)r.Kind + "|" + r.Path + "|" + r.ValueName)) unique.Add(r);
            var folders = unique.Where(r => r.Kind == ResKind.Folder).Select(r => r.Path).ToList();
            unique = unique.Where(r => !r.IsFile || !folders.Any(f => r.Path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))).ToList();

            // une clé contenue dans une autre déjà proposée partira avec elle
            var keys = unique.Where(r => r.Kind == ResKind.RegKey).Select(r => r.Path).ToList();
            unique = unique.Where(r => (r.Kind != ResKind.RegKey && r.Kind != ResKind.RegValue) || !keys.Any(k => (r.Kind == ResKind.RegValue && r.Path.Equals(k, StringComparison.OrdinalIgnoreCase)) || r.Path.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))).ToList();

            foreach (Residue r in unique)
            {
                r.Program = a.Name;
                if (!a.Twin || r.Reason == "rUninstallKey" || r.Confidence != Conf.Safe) continue;
                r.Confidence = Conf.Probable; r.Selected = false;
                r.Note = (r.Note.Length > 0 ? r.Note + " - " : "") + L.T("another entry with the same name is still installed", "une autre entrée au même nom est encore installée");
            }

            // tailles (en parallèle)
            try
            {
                Parallel.ForEach(unique.Where(r => r.IsFile), new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, r =>
                {
                    r.Size = r.AsLink ? 0 : Disk.SizeOf(r.Path, ct);
                });
            }
            catch (OperationCanceledException) { }
            return unique.OrderBy(r => (int)r.Confidence).ThenBy(r => (int)r.Kind).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Le programme est-il encore installé ? (si oui, on refuse de chercher des "restes")
        public static bool StillInstalled(AppProfile a, IEnumerable<Prog> currentList)
        {
            foreach (Prog p in Programs.Registry(false))
                if (a.OwnEntry.Length > 0 ? Programs.EntryPath(p).Equals(a.OwnEntry, StringComparison.OrdinalIgnoreCase) : a.NameKeys.Contains(IconResolver.Norm(p.Name))) return true;
            if (a.OwnEntry.Length > 0) return false;
            foreach (Prog p in currentList)
                if (p.IsStore && a.NameKeys.Contains(IconResolver.Norm(p.Name)) && Directory.Exists(p.Location ?? "")) return true;
            return false;
        }
    }
}
