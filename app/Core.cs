// Exile - inventaire des programmes (sans interface). Compatible C# 5 (compilateur intégré à Windows).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Xml;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Exile
{
    // ---------------------------------------------------------------- Modèles
    class Prog
    {
        public string Name = "", Publisher = "", Version = "", Location = "", Uninstall = "";
        public string SourceKey = "srcMachine";
        public string StoreFull = "", StoreFamily = "";
        public string Drive = "";   // ex. "C:\" : disque où le programme est installé (estimé)
        public string IconPath = "";      // fichier contenant le logo (exe, dll ou ico) ; vide = pas de logo connu
        public int IconIndex;
        public System.Windows.Media.ImageSource Icon;   // logo chargé à la demande (null = pas encore cherché)
        public bool IconQueued;
        public bool SizePending;      // taille en cours de mesure sur le disque
        public string MeasureRoot = "";   // dossier mesuré quand la taille n'est pas déclarée
        public string QuietUninstall = "";   // désinstallation silencieuse déclarée par le programme
        public string InstallDate = "";      // "aaaa-mm-jj" ou vide
        public bool FolderGuessed;           // Folder trouvé par ressemblance de nom : à confirmer par l'utilisateur
        public bool IsProtected;             // appli du Store que Windows refuse de désinstaller
        public RegistryHive Hive;            // où se trouve l'entrée de désinstallation
        public RegistryView View;
        public bool IsMsi;
        public string KeyName = "";   // nom de la sous-clé du registre (souvent le code produit MSI {GUID})
        public long SizeBytes;
        public long LastSize;         // taille connue avant la dernière actualisation, montrée en attendant la nouvelle
        public bool Measured;
        public long Shown { get { return Measured ? SizeBytes : Math.Max(SizeBytes, LastSize); } }
        public List<Prog> Contains = new List<Prog>();   // autres programmes rangés DANS son dossier (ex. les jeux dans celui de Steam)
        public string Manifest = "";  // jeu Epic : sa fiche ; elle disparaît quand Epic le désinstalle
        public bool IsUpdate, IsSystem, IsStore;
        public string Folder = "";    // dossier réel du programme, déduit par Locator (peut rester vide)
        public bool Broken;           // désinstalleur disparu : Windows garde une entrée qui ne mène plus à rien
        public string Service = "";   // dossier orphelin utilisé par un service Windows (anti-triche...) : ne pas supprimer à la légère
        public string PartOf = "";    // dossier orphelin rangé chez un éditeur dont des programmes sont installés
        public DateTime LastUsed;     // dernier lancement connu de Windows, de Steam (MinValue = inconnu)
        public bool Blocked;          // empêché de s'ouvrir ou de revenir (page Réglages)
        public bool IsFolder;         // dossier trouvé dans Program Files mais absent du registre (pas de désinstalleur)
    }

    class Entry
    {
        public string Path;
        public long Size;
        public bool IsDir;
        public double Pct;   // part du total affiché, en %
    }

    // ---------------------------------------------------------------- Scan des programmes
    static class Programs
    {
        const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        static string Str(RegistryKey k, string name)
        {
            object o = k.GetValue(name);   // REG_EXPAND_SZ est déjà développé par .NET
            return o == null ? "" : Convert.ToString(o);
        }

        static long Dword(RegistryKey k, string name)
        {
            object o = k.GetValue(name);
            if (o is int) return unchecked((uint)(int)o);
            return 0;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegQueryInfoKey(SafeRegistryHandle key, IntPtr cls, IntPtr clsLen, IntPtr reserved, IntPtr subKeys, IntPtr maxSub, IntPtr maxCls,
            IntPtr values, IntPtr maxName, IntPtr maxValue, IntPtr security, out long lastWrite);

        // Date d'installation : celle que le programme déclare (AAAAMMJJ), sinon la dernière écriture de son entrée dans le registre.
        static string DateOf(RegistryKey k, string declared)
        {
            DateTime d;
            if (DateTime.TryParseExact(declared, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && d.Year > 1995 && d <= DateTime.Now.AddDays(1))
                return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            long t;
            try { if (RegQueryInfoKey(k.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out t) == 0)
                return DateTime.FromFileTime(t).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            catch { }
            return "";
        }

        // Chemin exact de son entrée dans le registre ("HKLM\SOFTWARE\WOW6432Node\..."), vide s'il n'en a pas (Store, Epic, dossier).
        public static string EntryPath(Prog p)
        {
            if (p.IsStore || p.IsFolder || p.Manifest.Length > 0 || p.KeyName.Length == 0) return "";
            bool lm = p.Hive == RegistryHive.LocalMachine;
            return (lm ? "HKLM\\" : "HKCU\\") + (lm && p.View == RegistryView.Registry32 ? UninstallPath.Replace("SOFTWARE\\", "SOFTWARE\\WOW6432Node\\") : UninstallPath) + "\\" + p.KeyName;
        }

        // L'entrée de désinstallation existe-t-elle encore ? (vérification directe, sans tout relire)
        public static bool EntryExists(Prog p)
        {
            if (p.IsStore) return Directory.Exists(p.Location ?? "");
            if (p.IsFolder) return Directory.Exists(p.Location ?? "");
            if (p.Manifest.Length > 0) return File.Exists(p.Manifest);
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(p.Hive, p.View))
                using (RegistryKey k = bk.OpenSubKey(UninstallPath + "\\" + p.KeyName))
                    return k != null && Str(k, "DisplayName").Trim().Length > 0;
            }
            catch { return true; }   // dans le doute, on le considère comme installé
        }

        public static List<Prog> Registry(bool resolve = true)
        {
            var list = new List<Prog>();
            var seen = new HashSet<string>();
            ScanHive(RegistryHive.LocalMachine, RegistryView.Registry64, "srcMachine", list, seen);
            ScanHive(RegistryHive.LocalMachine, RegistryView.Registry32, "srcMachine32", list, seen);
            ScanHive(RegistryHive.CurrentUser, RegistryView.Default, "srcUser", list, seen);
            Epic(list);
            if (resolve) { FixSteamLocations(list); Locator.Resolve(list); MarkBroken(list); }
            return list;
        }

        static void MarkBroken(List<Prog> list)
        {
            foreach (Prog p in list)
                try
                {
                    if (p.IsSystem || p.IsUpdate || p.Manifest.Length > 0 || !Directory.Exists(p.Drive)) continue;   // disque débranché : ce n'est pas cassé
                    if (!UninstallCommand.For(p, false).Missing) continue;
                    p.Broken = true;
                    // Plus aucun fichier ? La taille déclarée à l'installation n'existe plus : ne pas promettre des Go qui ne sont pas là.
                    string exe; string args; bool denied;
                    UninstallCommand.Split(p.Uninstall, out exe, out args);
                    string dir = p.Folder.Length > 0 ? p.Folder : p.Location.Length > 0 ? p.Location : exe.LastIndexOf('\\') > 2 ? exe.Substring(0, exe.LastIndexOf('\\')) : "";
                    if (dir.Length > 3 && (!Directory.Exists(dir) || (Fs.List(dir, out denied).Count == 0 && !denied))) p.SizeBytes = 0;
                }
                catch { }
        }

        // Jeux Epic Games : Epic ne les déclare pas à Windows, ils manquent donc dans la plupart des désinstalleurs alors qu'ils pèsent
        // des dizaines de Go. Sa liste est dans ProgramData, une fiche JSON par jeu.
        static void Epic(List<Prog> list)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(dir)) return;
            string[] files;
            try { files = Directory.GetFiles(dir, "*.item"); } catch { return; }
            foreach (string f in files)
                try { Prog p = EpicItem(f, File.ReadAllText(f, Encoding.UTF8)); if (p != null && !list.Any(o => o.Location.TrimEnd('\\').Equals(p.Location, StringComparison.OrdinalIgnoreCase))) list.Add(p); } catch { }
        }

        internal static Prog EpicItem(string file, string json)
        {
            Func<string, string> val = k => { Match m = Regex.Match(json, "\"" + k + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""); return m.Success ? Regex.Unescape(m.Groups[1].Value.Replace("\\/", "/")) : ""; };
            string name = val("DisplayName"), loc = val("InstallLocation").Replace('/', '\\').TrimEnd('\\'), main = val("MainGameAppName");
            if (name.Length == 0 || loc.Length < 4 || !Directory.Exists(loc)) return null;
            if (main.Length > 0 && main != val("AppName")) return null;   // extension d'un jeu, rangée dans son dossier
            var p = new Prog { Name = name, Publisher = "Epic Games Launcher", Location = loc, Manifest = file, KeyName = Path.GetFileNameWithoutExtension(file), SourceKey = "srcEpic", Drive = DriveOf(loc) };
            // Via l'Explorateur : le lanceur démarre avec les droits normaux de l'utilisateur, pas en administrateur.
            p.Uninstall = "explorer.exe \"com.epicgames.launcher://store/library\"";
            Match size = Regex.Match(json, "\"InstallSize\"\\s*:\\s*(\\d+)");
            if (size.Success) p.SizeBytes = long.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
            string exe = Path.Combine(loc, val("LaunchExecutable").Replace('/', '\\'));
            if (File.Exists(exe)) p.IconPath = exe;
            try { p.InstallDate = Directory.GetCreationTime(loc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } catch { }
            return p;
        }

        static void ScanHive(RegistryHive hive, RegistryView view, string srcKey, List<Prog> list, HashSet<string> seen)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey root = bk.OpenSubKey(UninstallPath))   // lecture seule
                {
                    if (root == null) return;
                    foreach (string name in root.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(name))
                            {
                                if (k == null) continue;
                                string dn = Regex.Replace(Str(k, "DisplayName"), @"\s+", " ").Trim();   // un retour à la ligne dans un nom couperait nos listes
                                if (dn.Length == 0) continue;
                                var p = new Prog();
                                p.Name = dn;
                                p.Publisher = Str(k, "Publisher").Trim();
                                p.Version = Str(k, "DisplayVersion").Trim();
                                p.Location = Str(k, "InstallLocation").Trim();
                                p.Uninstall = Str(k, "UninstallString").Trim();
                                p.SizeBytes = Dword(k, "EstimatedSize") * 1024;
                                p.SourceKey = srcKey;
                                p.Drive = DriveOf(p.Location, p.Uninstall, Str(k, "DisplayIcon"));
                                p.KeyName = name; p.Hive = hive; p.View = view;
                                p.QuietUninstall = Str(k, "QuietUninstallString").Trim();
                                p.IsMsi = Dword(k, "WindowsInstaller") == 1;
                                p.InstallDate = DateOf(k, Str(k, "InstallDate").Trim());
                                // DisplayIcon seul : les autres sources (MSI, menu Démarrer...) sont gérées par IconResolver.
                                ParseIcon(Str(k, "DisplayIcon"), "", out p.IconPath, out p.IconIndex);
                                p.IsSystem = Dword(k, "SystemComponent") == 1;
                                string rel = Str(k, "ReleaseType").ToLowerInvariant();
                                p.IsUpdate = k.GetValue("ParentKeyName") != null || k.GetValue("ParentDisplayName") != null
                                    || rel.Contains("update") || rel.Contains("hotfix") || rel.Contains("service pack");
                                string dedupe = dn.ToLowerInvariant() + "|" + p.Version + "|" + p.Uninstall.ToLowerInvariant();
                                if (!seen.Add(dedupe)) continue;
                                list.Add(p);
                            }
                        }
                        catch { /* sous-clé illisible : on l'ignore */ }
                    }
                }
            }
            catch { }
        }

        // Applications du Store : via PowerShell (Get-AppxPackage), sans dépendance à WinRT.
        public static List<Prog> Store()
        {
            var list = new List<Prog>();
            try
            {
                string script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
                    "Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage -and $_.SignatureKind -ne 'System' } | " +
                    "Select-Object Name,PackageFullName,PackageFamilyName,Version,Publisher,InstallLocation,NonRemovable | ConvertTo-Csv -NoTypeInformation";
                var psi = new ProcessStartInfo(Sys.Find("powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"");
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                string output;
                using (Process pr = Process.Start(psi))
                {
                    output = pr.StandardOutput.ReadToEnd();
                    pr.WaitForExit(60000);
                }
                string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                string[] lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 1; i < lines.Length; i++)   // ligne 0 = en-têtes
                {
                    List<string> f = SplitCsv(lines[i]);
                    if (f.Count < 6) continue;
                    var p = new Prog();
                    p.IsStore = true;
                    p.SourceKey = "srcStore";
                    p.Name = f[0];
                    p.StoreFull = f[1];
                    p.Version = f[3];
                    p.Publisher = CommonName(f[4]);
                    p.Location = f[5];
                    p.StoreFamily = f[2];
                    p.IsProtected = f.Count > 6 && f[6].Equals("True", StringComparison.OrdinalIgnoreCase);
                    try { p.InstallDate = Directory.GetCreationTime(p.Location).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } catch { }
                    ReadableStoreName(p);
                    p.Drive = DriveOf(p.Location);
                    list.Add(p);
                }
                // Taille = application + dossier de données (là où se cachent les gros caches).
                Parallel.ForEach(list, p =>
                {
                    long data = Disk.DirSize(Path.Combine(packages, p.StoreFamily), CancellationToken.None);
                    long app = string.IsNullOrEmpty(p.Location) ? 0 : Disk.DirSize(p.Location, CancellationToken.None);
                    p.SizeBytes = data + app;
                });
            }
            catch { }
            return list;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder buffer, int size, IntPtr reserved);

        // Get-AppxPackage donne un nom technique ("5319275A.WhatsAppDesktop"). Le vrai nom est dans le manifeste, souvent sous
        // forme de ressource traduite ("ms-resource:AppName") que Windows sait résoudre.
        static void ReadableStoreName(Prog p)
        {
            try
            {
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(Path.Combine(p.Location, "AppxManifest.xml"));
                string name = Resource(p, Inner(doc, "DisplayName")), pub = Resource(p, Inner(doc, "PublisherDisplayName"));
                if (name.Length > 0) p.Name = name;
                if (pub.Length > 0) p.Publisher = pub;
            }
            catch { /* manifeste illisible : on garde le nom technique */ }
        }

        static string Inner(XmlDocument doc, string tag)
        {
            XmlNode n = doc.SelectSingleNode("//*[local-name()='Properties']/*[local-name()='" + tag + "']");
            return n == null ? "" : n.InnerText.Trim();
        }

        static string Resource(Prog p, string value)
        {
            if (!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value;
            string package = p.StoreFull.Split('_')[0], res = value.Substring("ms-resource:".Length);
            string[] tries = res.StartsWith("//") ? new[] { value } : new[] {
                "ms-resource://" + package + "/" + (res.StartsWith("/") ? res.Substring(1) : "resources/" + res),
                "ms-resource://" + package + "/" + res.TrimStart('/') };
            foreach (string t in tries)
            {
                var sb = new StringBuilder(512);
                if (SHLoadIndirectString("@{" + p.StoreFull + "?" + t + "}", sb, 512, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString().Trim();
            }
            return "";
        }

        // ---- Dossiers "orphelins" : présents dans Program Files / AppData\Local\Programs mais sans entrée de désinstallation
        // (jeux gérés par un lanceur comme Star Citizen, anti-triche, restes d'anciens programmes...).
        static readonly HashSet<string> IgnoredFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Common Files", "WindowsApps", "ModifiableWindowsApps", "dotnet", "Internet Explorer", "Reference Assemblies", "MSBuild",
            "Application Verifier", "Uninstall Information", "InstallShield Installation Information", "WindowsPowerShell", "Windows NT", "Microsoft.NET" };

        static bool IgnoredFolderName(string n)
        {
            return IgnoredFolders.Contains(n) || n.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
        }

        public static List<Prog> Unregistered(List<Prog> registered)
        {
            var result = new List<Prog>();
            var known = new List<string>();   // dossiers connus d'un programme enregistré
            foreach (Prog p in registered)
            {
                try
                {
                    string ue; int ui;
                    ParseIcon("", p.Uninstall, out ue, out ui);
                    foreach (string c in new[] { p.Folder, p.Location, IconResolver.MsiLocation(p), DirOf(p.IconPath), DirOf(ue) })
                    {
                        string d = (c ?? "").Trim().Trim('"').TrimEnd('\\');
                        if (d.Length <= 3 || IsBroadDir(d)) continue;
                        known.Add(d);
                        string real = Locator.RealPath(d);   // programme déplacé : son vrai dossier (sur l'autre disque) n'est pas orphelin
                        if (!real.Equals(d, StringComparison.OrdinalIgnoreCase)) known.Add(real.TrimEnd('\\'));
                    }
                }
                catch { }
            }
            Func<string, bool> inside = f => known.Any(k => k.Equals(f, StringComparison.OrdinalIgnoreCase) || k.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase));
            Func<string, bool> above = f => known.Any(k => f.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase));
            Func<string, bool> nonEmpty = f => { try { return Directory.EnumerateFileSystemEntries(f).Any(); } catch { return false; } };
            // Un dossier dont le nom ressemble au nom ou à l'éditeur d'un programme enregistré (ex. "Epic Games", "Google", "nodejs")
            // appartient très probablement à ce programme, même si son entrée ne dit pas où il est installé : on ne le propose pas.
            var regNames = new List<string>();
            foreach (Prog p in registered) { regNames.Add(IconResolver.Norm(p.Name)); regNames.Add(IconResolver.Norm(p.Publisher)); }
            Func<string, bool> looksRegistered = f =>
            {
                string n = IconResolver.Norm(Path.GetFileName(f));
                return n.Length >= 4 && regNames.Any(r => r.Length > 0 && r.Contains(n));
            };

            foreach (string container in Locator.Containers())
            {
                if (!Directory.Exists(container)) continue;
                string[] tops;
                try { tops = Directory.GetDirectories(container); } catch { continue; }
                foreach (string top in tops)
                {
                    string tn = Path.GetFileName(top);
                    if (IgnoredFolderName(tn) || above(top)) continue;
                    if (!inside(top)) { if (!looksRegistered(top) && nonEmpty(top)) result.Add(MakeFolderProg(top, "")); continue; }
                    if (known.Any(k => k.Equals(top, StringComparison.OrdinalIgnoreCase))) continue;   // c'est la racine d'un programme enregistré
                    // dossier d'éditeur qui contient des programmes enregistrés : on regarde ce qu'il contient d'autre (ex. StarCitizen)
                    string[] kids;
                    try { kids = Directory.GetDirectories(top); } catch { continue; }
                    foreach (string kid in kids)
                    {
                        if (IgnoredFolderName(Path.GetFileName(kid)) || inside(kid) || above(kid)) continue;
                        if (nonEmpty(kid)) { Prog piece = MakeFolderProg(kid, tn); piece.PartOf = tn; result.Add(piece); }
                    }
                }
            }
            // Un orphelin déplacé apparaît deux fois (le lien et sa destination) : on garde le lien, qui porte l'emplacement d'origine.
            foreach (Prog p in result.Where(x => Fs.IsLink(x.Location)).ToList())
            {
                string real = Locator.RealPath(p.Location).TrimEnd('\\');
                result.RemoveAll(x => x != p && x.Location.Equals(real, StringComparison.OrdinalIgnoreCase));
            }
            if (result.Count > 0)
                foreach (string svc in LeftoverScanner.Services())
                {
                    string image = LeftoverScanner.ImageOf(svc);
                    if (image.Length < 4 || LeftoverScanner.InWindows(image)) continue;
                    foreach (Prog p in result) if (p.Service.Length == 0 && LeftoverScanner.Mentions(image, p.Location)) p.Service = svc;
                }
            return result;
        }

        static Prog MakeFolderProg(string path, string publisher)
        {
            var p = new Prog();
            p.Name = Path.GetFileName(path); p.Publisher = publisher; p.Location = path; p.IsFolder = true;
            p.SourceKey = "srcFolder"; p.Drive = DriveOf(Locator.RealPath(path)); p.Folder = path;
            try { p.InstallDate = Directory.GetCreationTime(path).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } catch { }
            return p;
        }

        // ---- Tailles manquantes : beaucoup d'installeurs (jeux, MSI, Squirrel...) ne déclarent pas EstimatedSize.
        // On mesure alors le dossier d'installation sur le disque (en arrière-plan, en parallèle).
        public static string DirOf(string file)
        {
            try { return string.IsNullOrEmpty(file) ? "" : Path.GetDirectoryName(file); } catch { return ""; }
        }

        static readonly string[] DeniedRoots = { "common files", "windowsapps", "microsoft", "microsoft shared", "packages", "temp", "programs" };

        // Dossier "racine" d'un programme : sous Program Files / AppData..., c'est le 1er dossier sous le conteneur
        // (ex. C:\Program Files\Roberts Space Industries\StarCitizen\LIVE -> C:\Program Files\Roberts Space Industries).
        static string RootOf(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            string d = dir.TrimEnd('\\');
            if (d.Length <= 2 || !Directory.Exists(d) || IsBroadDir(d)) return null;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (d.Equals(win, StringComparison.OrdinalIgnoreCase) || d.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] containers = {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(local, "Programs"), local,
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) };
            foreach (string c in containers)
            {
                string pre = c.TrimEnd('\\') + "\\";
                if (!d.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) continue;
                string first = d.Substring(pre.Length).Split('\\')[0];
                if (first.Length == 0 || DeniedRoots.Contains(first.ToLowerInvariant())) return null;
                return pre + first;
            }
            return d;   // hors des dossiers habituels (ex. D:\Jeux\GTAVI) : on mesure le dossier tel quel
        }

        public static string FindRoot(Prog p)
        {
            string ue; int ui;
            ParseIcon("", p.Uninstall, out ue, out ui);
            foreach (string c in new[] { p.Folder, p.Location, IconResolver.MsiLocation(p), DirOf(p.IconPath), DirOf(ue) })
            {
                string r = RootOf(c);
                if (r != null) return r;
            }
            return null;
        }

        // Jeux Steam : l'entrée de désinstallation est "steam.exe steam://uninstall/<appid>". Son dossier est donc celui de Steam
        // (souvent sur C:), alors que le jeu peut être dans une autre bibliothèque (ex. D:\SteamLibrary). Le vrai emplacement et la
        // vraie taille sont dans <bibliothèque>\steamapps\appmanifest_<appid>.acf ("installdir" et "SizeOnDisk").
        // Retourne false si ce n'est pas un jeu Steam ; true sinon (library/installDir/size peuvent rester vides si introuvables).
        static bool SteamApp(Prog p, Dictionary<string, List<string>> libCache, out string gameDir, out long size)
        {
            gameDir = ""; size = 0;
            Match m = Regex.Match(p.Uninstall ?? "", @"steam://uninstall/(\d+)", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            try
            {
                string ue; int ui;
                ParseIcon("", p.Uninstall, out ue, out ui);
                string steamDir = DirOf(ue);
                if (string.IsNullOrEmpty(steamDir) || !Directory.Exists(steamDir)) return true;
                List<string> libs;
                if (libCache == null || !libCache.TryGetValue(steamDir, out libs))
                {
                    libs = new List<string> { Path.Combine(steamDir, "steamapps") };
                    string vdf = Path.Combine(steamDir, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdf))
                        foreach (Match pm in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                            libs.Add(Path.Combine(pm.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));
                    if (libCache != null) libCache[steamDir] = libs;
                }
                foreach (string lib in libs)
                {
                    string acf = Path.Combine(lib, "appmanifest_" + m.Groups[1].Value + ".acf");
                    if (!File.Exists(acf)) continue;
                    string txt = File.ReadAllText(acf);
                    Match sm = Regex.Match(txt, "\"SizeOnDisk\"\\s+\"(\\d+)\"");
                    if (sm.Success) size = long.Parse(sm.Groups[1].Value);
                    Match lp = Regex.Match(txt, "\"LastPlayed\"\\s+\"(\\d{9,11})\"");
                    if (lp.Success) p.LastUsed = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(long.Parse(lp.Groups[1].Value)).ToLocalTime();
                    Match im = Regex.Match(txt, "\"installdir\"\\s+\"([^\"]+)\"");
                    if (im.Success)
                    {
                        string dir = Path.Combine(lib, "common", im.Groups[1].Value.Replace(@"\\", @"\"));
                        if (Directory.Exists(dir)) gameDir = dir;
                    }
                    return true;
                }
            }
            catch { }
            return true;
        }

        // Donne à chaque jeu Steam son vrai dossier, son vrai disque et sa vraie taille.
        static void FixSteamLocations(List<Prog> list)
        {
            var cache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (Prog p in list)
            {
                string dir; long size;
                if (!SteamApp(p, cache, out dir, out size)) continue;
                if (dir.Length > 0) { p.Location = dir; p.Drive = DriveOf(dir); }
                if (p.SizeBytes == 0 && size > 0) p.SizeBytes = size;
            }
        }

        // Retourne -1 si ce n'est pas un jeu Steam, 0 si Steam mais taille introuvable, sinon la taille en octets.
        static long SteamSize(Prog p)
        {
            string dir; long size;
            if (!SteamApp(p, null, out dir, out size)) return -1;
            return size;
        }

        static bool Overlap(string a, string b)
        {
            string x = a.TrimEnd('\\') + "\\", y = b.TrimEnd('\\') + "\\";
            return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
        }

        // Mesure les tailles manquantes. onProgress est appelé (depuis un thread de fond) à chaque résultat.
        public static void MeasureMissing(List<Prog> list, CancellationToken ct, Action onProgress)
        {
            var todo = new List<Prog>();
            var folders = new List<Prog>();
            var declared = list.ToDictionary(p => p, p => p.SizeBytes);
            LastUse(list);
            foreach (Prog p in list)
            {
                if (p.IsStore || p.SizeBytes > 0) continue;
                if (p.Broken && p.Folder.Length == 0) continue;   // plus rien sur le disque : mesurer un dossier voisin donnerait une taille fantôme
                if (p.IsFolder) { p.MeasureRoot = p.Location; p.SizePending = true; folders.Add(p); continue; }   // le dossier lui-même
                long steam = SteamSize(p);
                if (steam > 0) { p.SizeBytes = steam; continue; }
                if (steam == 0) continue;   // jeu Steam dont la taille est introuvable : ne surtout pas mesurer le dossier de Steam
                // dossier racine introuvable (ex. rangé sous "Common Files") : son propre dossier suffit
                string r = FindRoot(p) ?? (p.Folder.Length > 3 && !IsBroadDir(p.Folder) && Directory.Exists(p.Folder) ? p.Folder : null);
                if (r == null) continue;
                p.MeasureRoot = r; todo.Add(p);
            }
            // Un dossier partagé par plusieurs programmes (ex. "NVIDIA Corporation") ne donne pas la taille de chacun.
            // On se rabat alors sur le dossier propre au programme (son InstallLocation), s'il est plus précis.
            foreach (var grp in todo.GroupBy(x => x.MeasureRoot, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= 2).ToList())
                foreach (Prog p in grp)
                {
                    string own = (p.Location ?? "").Trim().TrimEnd('\\');
                    if (own.Length > 3 && !own.Equals(p.MeasureRoot, StringComparison.OrdinalIgnoreCase) && !IsBroadDir(own) && Directory.Exists(own)) p.MeasureRoot = own;
                    else if (grp.Count() >= 3) { p.MeasureRoot = ""; todo.Remove(p); }   // à deux (versions 32/64 bits...), mieux vaut la taille commune que rien
                }
            todo.AddRange(folders);
            // Taille déclarée souvent fausse (un lanceur annonce 200 Mo et occupe 80 Go) : quand le dossier du programme n'appartient
            // qu'à lui, on le mesure aussi et on garde la plus grande des deux valeurs.
            var owned = list.Where(p => !p.IsStore && !p.IsFolder && p.Folder.Length > 3 && !p.FolderGuessed).ToList();
            var check = owned.Where(p => p.SizeBytes > 0 && SteamSize(p) < 0 && !owned.Any(o => o != p && Overlap(o.Folder, p.Folder))).ToList();
            foreach (Prog p in check) p.MeasureRoot = p.Folder;
            foreach (Prog p in todo) p.SizePending = true;
            todo.AddRange(check);
            onProgress();
            var cache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);   // plusieurs programmes peuvent partager un dossier
            try
            {
                Parallel.ForEach(todo, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, p =>
                {
                    long s; bool have;
                    lock (cache) have = cache.TryGetValue(p.MeasureRoot, out s);
                    if (!have) { s = Disk.DirSize(p.MeasureRoot, ct); lock (cache) cache[p.MeasureRoot] = s; }
                    if (!ct.IsCancellationRequested) p.SizeBytes = Math.Max(p.SizeBytes, s);
                    p.SizePending = false;
                    onProgress();
                });
            }
            catch (OperationCanceledException) { return; }
            Untangle(list, todo, declared);
        }

        // Le dossier de Steam contient les jeux Steam : sans correction, chaque jeu serait compté deux fois. On retire donc de la taille
        // d'un programme celle des autres programmes rangés dans son dossier.
        static void Untangle(List<Prog> list, List<Prog> measured, Dictionary<Prog, long> declared)
        {
            var full = list.ToDictionary(p => p, p => p.SizeBytes);
            var located = list.Where(p => !p.IsStore && !p.IsFolder && p.Folder.Length > 3).ToList();
            var roots = new HashSet<Prog>(measured);
            foreach (Prog p in list)
            {
                if (p.IsStore) continue;
                string root = roots.Contains(p) && p.MeasureRoot.Length > 3 ? p.MeasureRoot : p.Folder;
                if (root.Length <= 3) continue;
                string pre = root.TrimEnd('\\') + "\\";
                p.Contains = located.Where(o => o != p && (o.Folder.TrimEnd('\\') + "\\").StartsWith(pre, StringComparison.OrdinalIgnoreCase) && o.Folder.TrimEnd('\\').Length > pre.Length && !Fs.IsLink(o.Folder)).ToList();
                if (!roots.Contains(p) || p.Contains.Count == 0) continue;
                // imbriqués : on ne retire que le niveau le plus haut, qui compte déjà les autres
                long inner = p.Contains.Where(o => !p.Contains.Any(u => u != o && o.Folder.StartsWith(u.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    .GroupBy(o => o.Folder.TrimEnd('\\').ToLowerInvariant()).Sum(g => g.Max(o => full[o]));
                p.SizeBytes = Math.Max(declared[p], Math.Max(0, full[p] - inner));
            }
            foreach (Prog p in list) p.Measured = true;
        }

        // Dernier lancement : l'Explorateur note chaque programme ouvert depuis le menu Démarrer, le bureau ou un dossier ("UserAssist",
        // chemins écrits en ROT13). Un programme lancé autrement n'y est pas : l'absence de date ne prouve donc rien.
        static void LastUse(List<Prog> list)
        {
            try
            {
                var runs = new List<KeyValuePair<string, DateTime>>();
                using (RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count"))
                {
                    if (k == null) return;
                    string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                    foreach (string n in k.GetValueNames())
                    {
                        byte[] b = k.GetValue(n) as byte[];
                        if (b == null || b.Length < 68) continue;
                        long t = BitConverter.ToInt64(b, 60);
                        if (t <= 0) continue;
                        string path = new string(n.Select(c => c >= 'a' && c <= 'z' ? (char)((c - 'a' + 13) % 26 + 'a') : c >= 'A' && c <= 'Z' ? (char)((c - 'A' + 13) % 26 + 'A') : c).ToArray());
                        path = path.Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", pf).Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", pf86);
                        if (Regex.IsMatch(Sys.NameOf(path), "unins|setup|install", RegexOptions.IgnoreCase)) continue;
                        try { runs.Add(new KeyValuePair<string, DateTime>(path, DateTime.FromFileTime(t))); } catch { }
                    }
                }
                List<Prog> located = list.Where(p => !p.IsStore && p.Folder.Length > 3).OrderByDescending(p => p.Folder.Length).ToList();
                foreach (var run in runs)
                {
                    int bang = run.Key.IndexOf('!');   // appli du Store : "Famille!Appli"
                    Prog owner = bang > 0 ? list.FirstOrDefault(p => p.IsStore && run.Key.StartsWith(p.StoreFamily + "!", StringComparison.OrdinalIgnoreCase))
                        : located.FirstOrDefault(p => run.Key.StartsWith(p.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));   // le dossier le plus précis d'abord
                    if (owner != null && run.Value > owner.LastUsed) owner.LastUsed = run.Value;
                }
            }
            catch { }
        }

        // DisplayIcon vaut "C:\app\app.exe,0" ou "\"C:\app\app.exe\",2" ou un .ico. Sans DisplayIcon, on
        // essaie l'exécutable du désinstalleur (sauf outils génériques comme msiexec).
        public static void ParseIcon(string displayIcon, string uninstall, out string path, out int index)
        {
            path = ""; index = 0;
            string s = (displayIcon ?? "").Trim();
            if (s.Length > 0)
            {
                int idx;
                int comma = s.LastIndexOf(',');
                if (comma > 0 && int.TryParse(s.Substring(comma + 1).Trim(), out idx)) { s = s.Substring(0, comma); index = idx; }
                path = Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
                return;
            }
            s = (uninstall ?? "").Trim();
            string exe = "";
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end > 0) exe = s.Substring(1, end - 1);
            }
            else exe = Regex.Match(s, @"^\S+?\.exe", RegexOptions.IgnoreCase).Value;
            string fn = Sys.NameOf(exe).ToLowerInvariant();   // Path.GetFileName échoue sur un chemin mal formé, et la liste entière avec lui
            if (exe.Length > 0 && fn != "msiexec.exe" && fn != "cmd.exe" && fn != "rundll32.exe") path = exe;
        }

        static readonly string SystemDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)).ToUpperInvariant();

        // Devine le disque d'un programme : première lettre de lecteur trouvée dans les chemins
        // fournis, sinon le disque système (cas des MSI sans dossier déclaré).
        public static string DriveOf(params string[] candidates)
        {
            foreach (string c in candidates)
            {
                if (string.IsNullOrEmpty(c)) continue;
                Match m = Regex.Match(c, @"([A-Za-z]):\\");
                if (m.Success) return m.Groups[1].Value.ToUpperInvariant() + @":\";
            }
            return SystemDrive;
        }

        // Dossiers trop larges pour être "le dossier d'un programme" : ni mesure, ni déplacement, ni suppression.
        // Un installeur mal fait peut déclarer C:\Program Files, D:\Games ou "Documents" comme dossier d'installation.
        static HashSet<string> broad;
        static readonly string[] BroadNames = {
            "program files", "program files (x86)", "programdata", "users", "windows", "games", "game", "jeux", "jeu", "applications", "apps",
            "programs", "programmes", "steamlibrary", "steamlibrary\\steamapps", "steamlibrary\\steamapps\\common", "epic games", "xboxgames",
            "gog games", "riot games", "origin games", "ea games", "sz-quarantine", "$recycle.bin", "system volume information", "recovery" };

        static HashSet<string> BroadDirs()
        {
            if (broad != null) return broad;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = s => { if (!string.IsNullOrEmpty(s)) set.Add(s.TrimEnd('\\')); };
            foreach (Environment.SpecialFolder f in Enum.GetValues(typeof(Environment.SpecialFolder)))
                try { add(Environment.GetFolderPath(f)); } catch { }
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string n in new[] { "Downloads", "Saved Games", "Contacts", "Links", "Searches", "Favorites", "OneDrive", "AppData", "AppData\\LocalLow", "3D Objects", @"Documents\My Games" })
                add(Path.Combine(profile, n));
            foreach (string n in new[] { "Programs", "Packages", "Temp", "Microsoft", "VirtualStore" }) add(Path.Combine(local, n));
            foreach (string v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial", "PUBLIC", "ProgramW6432", "TEMP", "TMP" }) add(Environment.GetEnvironmentVariable(v));
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            foreach (string n in new[] { "Microsoft", "Package Cache", "Packages" }) add(Path.Combine(pd, n));
            foreach (DriveInfo d in DriveInfo.GetDrives()) foreach (string n in BroadNames) add(d.Name + n);
            add(AppDomain.CurrentDomain.BaseDirectory);   // nous-mêmes
            broad = set;
            return set;
        }

        public static bool IsBroadDir(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            string p = path.Trim().TrimEnd('\\');
            if (p.Length <= 3 || p.StartsWith("\\\\")) return true;   // racine d'un disque, partage réseau
            HashSet<string> set = BroadDirs();
            if (set.Contains(p)) return true;
            if (p.EndsWith("\\steamapps", StringComparison.OrdinalIgnoreCase) || p.EndsWith("\\steamapps\\common", StringComparison.OrdinalIgnoreCase)) return true;
            string pre = p + "\\";
            return set.Any(b => b.StartsWith(pre, StringComparison.OrdinalIgnoreCase));   // un dossier qui CONTIENT un dossier protégé l'est aussi
        }

        static string CommonName(string dn)
        {
            int i = dn.IndexOf("CN=", StringComparison.Ordinal);
            if (i < 0) return dn;
            string rest = dn.Substring(i + 3);
            if (rest.StartsWith("\"")) { int e = rest.IndexOf('"', 1); return e > 0 ? rest.Substring(1, e - 1) : rest.Trim('"'); }
            int c = rest.IndexOf(',');
            return c >= 0 ? rest.Substring(0, c) : rest;
        }

        static List<string> SplitCsv(string line)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (q)
                {
                    if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; }
                    else sb.Append(c);
                }
                else if (c == '"') q = true;
                else if (c == ',') { res.Add(sb.ToString()); sb.Length = 0; }
                else sb.Append(c);
            }
            res.Add(sb.ToString());
            return res;
        }
    }
}
