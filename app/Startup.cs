// Exile - programmes lancés au démarrage de Windows. Compatible C# 5.
//
// Désactiver ne supprime rien : on écrit le même indicateur que le Gestionnaire des tâches (clé "StartupApproved"), que
// Windows consulte avant de lancer chaque entrée. Les deux outils restent donc d'accord, et tout est réversible.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Exile
{
    enum StartKind { Registry, Folder, Task, Store, Service }

    class StartItem
    {
        public StartKind Kind;
        public string Name = "", Command = "", Exe = "", Publisher = "";
        public string Title = "";            // nom lisible ("EA Launcher" au lieu de "EADM"), sinon Name
        public string Family = "";           // appli du Store : son paquet
        public Prog App;                     // appli du Store : pour son logo
        public bool Missing { get { return Kind != StartKind.Store && Exe.IndexOf('\\') > 0 && !File.Exists(Exe) && Directory.Exists(Path.GetPathRoot(Exe)); } }
        public bool Removable { get { return Kind != StartKind.Store && Kind != StartKind.Service; } }
        public RegistryHive Hive;            // Registre et Dossier : où est l'indicateur d'activation
        public string SubPath = "", ApprovedPath = "", ApprovedName = "";
        public string FilePath = "";         // raccourci (Dossier) ou "\Dossier\Nom" (Tâche)
        public bool Enabled = true;

        public bool AllUsers { get { return Kind == StartKind.Task || Kind == StartKind.Service || (Kind != StartKind.Store && Hive == RegistryHive.LocalMachine); } }

        public Residue ToResidue()   // pour retirer l'entrée via le nettoyeur : elle est donc restaurable
        {
            if (Kind == StartKind.Task) return new Residue { Kind = ResKind.Task, Path = FilePath };
            if (Kind == StartKind.Folder) return new Residue { Kind = ResKind.Shortcut, Path = FilePath, Size = Disk.SizeOf(FilePath, System.Threading.CancellationToken.None) };
            return new Residue { Kind = ResKind.RegValue, Hive = Hive, SubPath = SubPath, ValueName = Name, Path = (Hive == RegistryHive.LocalMachine ? "HKLM\\" : "HKCU\\") + SubPath };
        }
    }

    static class Startup
    {
        const string Cv = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
        const string Approved = Cv + @"\Explorer\StartupApproved\";

        static bool IsEnabled(RegistryHive hive, string path, string name)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = bk.OpenSubKey(path))
                {
                    byte[] b = k == null ? null : k.GetValue(name) as byte[];
                    return b == null || b.Length == 0 || (b[0] & 1) == 0;   // 02 = activé, 03 = désactivé ; absent = activé
                }
            }
            catch { return true; }
        }

        static void Describe(StartItem s)
        {
            string args;
            UninstallCommand.Split(s.Command, out s.Exe, out args);
            if (s.Exe.IndexOf('\\') < 0) s.Exe = Sys.Find(s.Exe) ?? s.Exe;
            s.Title = s.Name;
            try
            {
                if (!File.Exists(s.Exe)) return;
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(s.Exe);
                s.Publisher = (v.CompanyName ?? "").Trim();
                // Les noms bruts ("EADM", "GoogleChromeAutoLaunch_8F2...") ne disent rien : on prend la description du fichier, sauf si c'est
                // un outil de Windows qui lance autre chose, ou une description passe-partout.
                string d = (v.FileDescription ?? "").Trim();
                if (d.Length == 2 && d == d.ToUpperInvariant()) d += " (" + Sys.BaseOf(s.Exe) + ")";   // "EA" seul est trop court pour être compris
                if (d.Length >= 3 && d.Length <= 60 && !Regex.IsMatch(Sys.BaseOf(s.Exe), "^(rundll32|cmd|powershell|pwsh|wscript|cscript|mshta|conhost|explorer|regsvr32|msiexec|schtasks|sc)$", RegexOptions.IgnoreCase) && !LeftoverScanner.IsGenericName(IconResolver.Norm(d)) && !Regex.IsMatch(d, @"^(setup|install|update|squirrel)", RegexOptions.IgnoreCase)) s.Title = d;
            }
            catch { }
        }

        static void FromRegistry(List<StartItem> list, RegistryHive hive, string path, string approved)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = bk.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string n in k.GetValueNames())
                    {
                        string cmd = Convert.ToString(k.GetValue(n));
                        if (n.Length == 0 || cmd.Length == 0) continue;
                        var s = new StartItem { Kind = StartKind.Registry, Name = n, Command = cmd, Hive = hive, SubPath = path, ApprovedPath = Approved + approved, ApprovedName = n };
                        s.Enabled = IsEnabled(hive, s.ApprovedPath, n);
                        Describe(s);
                        list.Add(s);
                    }
                }
            }
            catch { }
        }

        static void FromFolder(List<StartItem> list, RegistryHive hive, Environment.SpecialFolder folder)
        {
            string dir = Environment.GetFolderPath(folder);
            string[] files;
            try { files = Directory.GetFiles(dir); } catch { return; }
            foreach (string f in files)
            {
                string fn = Path.GetFileName(f);
                if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var s = new StartItem { Kind = StartKind.Folder, Name = Path.GetFileNameWithoutExtension(f), FilePath = f, Hive = hive, ApprovedPath = Approved + "StartupFolder", ApprovedName = fn };
                string target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? LeftoverScanner.LnkTarget(f) : f;
                s.Command = target.Length > 0 ? "\"" + target + "\"" : f;
                s.Enabled = IsEnabled(hive, s.ApprovedPath, fn);
                Describe(s);
                list.Add(s);
            }
        }

        static object Com(object o, string name, System.Reflection.BindingFlags how, params object[] args) { return o.GetType().InvokeMember(name, how, null, o, args); }

        // Toutes les tâches que Windows accepte de montrer : chemin -> description XML. On les demande au Planificateur lui-même : son dossier
        // System32\Tasks est illisible sans droits administrateur, et l'appli s'ouvre sans ces droits.
        static Dictionary<string, string> Tasks()
        {
            const System.Reflection.BindingFlags call = System.Reflection.BindingFlags.InvokeMethod, get = System.Reflection.BindingFlags.GetProperty;
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                Com(service, "Connect", call);
                var folders = new Stack<object>();
                folders.Push(Com(service, "GetFolder", call, "\\"));
                while (folders.Count > 0)
                {
                    object folder = folders.Pop();
                    try
                    {
                        object tasks = Com(folder, "GetTasks", call, 1);   // 1 : les tâches cachées aussi
                        for (int i = 1, n = (int)Com(tasks, "Count", get); i <= n; i++)
                            try { object t = Com(tasks, "Item", get, i); found[(string)Com(t, "Path", get)] = (string)Com(t, "Xml", get); } catch { }
                    }
                    catch { }
                    try
                    {
                        object subs = Com(folder, "GetFolders", call, 0);
                        for (int i = 1, n = (int)Com(subs, "Count", get); i <= n; i++) folders.Push(Com(subs, "Item", get, i));
                    }
                    catch { }   // un dossier refusé n'empêche pas de lire les autres
                }
            }
            catch (Exception ex) { Cleaner.Log("ERROR", "tasks: " + ex.Message); }
            return found;
        }

        // Tâches planifiées déclenchées à l'ouverture de session, hors tâches de Windows.
        static void FromTasks(List<StartItem> list)
        {
            foreach (var task in Tasks())
            {
                string rel = task.Key, xml = task.Value;
                if (rel.StartsWith("\\Microsoft\\Windows\\", StringComparison.OrdinalIgnoreCase)) continue;
                if (xml.IndexOf("<LogonTrigger", StringComparison.OrdinalIgnoreCase) < 0 && xml.IndexOf("<BootTrigger", StringComparison.OrdinalIgnoreCase) < 0) continue;
                Match cmd = Regex.Match(xml, @"<Command>(.*?)</Command>", RegexOptions.Singleline), args = Regex.Match(xml, @"<Arguments>(.*?)</Arguments>", RegexOptions.Singleline);
                Match settings = Regex.Match(xml, @"<Settings>.*?</Settings>", RegexOptions.Singleline);
                var s = new StartItem { Kind = StartKind.Task, Name = Sys.NameOf(rel), FilePath = rel };
                string exe = System.Net.WebUtility.HtmlDecode(cmd.Groups[1].Value).Trim().Trim('"');
                s.Command = (exe.Contains(" ") ? "\"" + exe + "\"" : exe) + (args.Success ? " " + System.Net.WebUtility.HtmlDecode(args.Groups[1].Value) : "");
                s.Enabled = !Regex.IsMatch(settings.Value, @"<Enabled>\s*false\s*</Enabled>", RegexOptions.IgnoreCase);
                Describe(s);
                if (rel.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase) && (s.Exe.Length == 0 || LeftoverScanner.InWindows(s.Exe))) continue;   // rangée hors de "Windows" (Xbox...), mais à lui
                list.Add(s);
            }
        }

        const string StorePath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        // Applis du Store : Windows garde leur état ici (1 = désactivée par l'utilisateur, 2 = activée, 0 = jamais activée, 3 et 4 = imposé).
        static void FromStore(List<StartItem> list, List<Prog> all)
        {
            try
            {
                using (RegistryKey root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StorePath))
                {
                    if (root == null) return;
                    foreach (string family in root.GetSubKeyNames())
                        using (RegistryKey fk = root.OpenSubKey(family))
                            foreach (string id in fk == null ? new string[0] : fk.GetSubKeyNames())
                                using (RegistryKey k = fk.OpenSubKey(id))
                                {
                                    object st = k == null ? null : k.GetValue("State");
                                    if (!(st is int) || !Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family))) continue;
                                    Prog app = all == null ? null : all.FirstOrDefault(p => p.IsStore && p.StoreFamily.Equals(family, StringComparison.OrdinalIgnoreCase));
                                    string title = app != null ? app.Name : Regex.Replace(family.Split('_')[0], @"^(Microsoft(Windows)?|\d+\w*)\.", "");
                                    list.Add(new StartItem { Kind = StartKind.Store, Name = id, Title = title, Family = family, App = app, Publisher = app == null ? "" : app.Publisher, Command = family + "  (" + id + ")",
                                        Hive = RegistryHive.CurrentUser, SubPath = StorePath + "\\" + family + "\\" + id, Enabled = (int)st == 2 || (int)st == 4 });
                                }
                }
            }
            catch { }
        }

        // Services d'autres éditeurs que Windows qui démarrent tout seuls. "Désactivé" veut dire "manuel" : le programme peut encore
        // démarrer le sien quand il en a besoin. On se souvient de ceux qu'on a changés, sinon ils sortiraient de la liste.
        public static List<StartItem> Services()
        {
            var list = new List<StartItem>();
            string[] changed = Settings.Get("manualServices", "").Split('|');
            foreach (string svc in LeftoverScanner.Services())
                try
                {
                    using (RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(LeftoverScanner.SvcRoot + "\\" + svc))
                    {
                        object start = k.GetValue("Start"), type = k.GetValue("Type");
                        if (!(start is int) || !(type is int) || ((int)type & 0x30) == 0) continue;   // programme, pas pilote
                        bool auto = (int)start == 2;
                        if (!auto && !changed.Contains(svc)) continue;
                        string image = LeftoverScanner.ImageOf(svc);
                        // Ceux de Windows et son antivirus ne sont pas proposés : les éteindre rendrait le PC instable ou sans protection.
                        if (image.Length == 0 || LeftoverScanner.InWindows(image) || image.IndexOf("\\Windows Defender", StringComparison.OrdinalIgnoreCase) > 0 || image.IndexOf("\\Windows Security", StringComparison.OrdinalIgnoreCase) > 0) continue;
                        var s = new StartItem { Kind = StartKind.Service, Name = svc, Command = Convert.ToString(k.GetValue("ImagePath")), Hive = RegistryHive.LocalMachine, Enabled = auto };
                        Describe(s);
                        string shown = Convert.ToString(k.GetValue("DisplayName"));
                        s.Title = shown.Length > 0 && !shown.StartsWith("@") ? shown : s.Title.Length > 0 ? s.Title : svc;
                        list.Add(s);
                    }
                }
                catch { }
            return list.OrderByDescending(s => s.Enabled).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static List<StartItem> List(List<Prog> all = null)
        {
            var list = new List<StartItem>();
            FromStore(list, all);
            FromRegistry(list, RegistryHive.CurrentUser, Cv + @"\Run", "Run");
            FromRegistry(list, RegistryHive.CurrentUser, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32");
            FromRegistry(list, RegistryHive.LocalMachine, Cv + @"\Run", "Run");
            FromRegistry(list, RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32");
            FromFolder(list, RegistryHive.CurrentUser, Environment.SpecialFolder.Startup);
            FromFolder(list, RegistryHive.LocalMachine, Environment.SpecialFolder.CommonStartup);
            FromTasks(list);
            return list.OrderByDescending(s => s.Enabled).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // Lève une exception avec un message clair si le changement n'a pas pu se faire.
        public static void Set(StartItem s, bool on)
        {
            if (s.Kind == StartKind.Task)
            {
                string o;
                if (Cleaner.Exec("schtasks.exe", "/Change /TN \"" + s.FilePath + "\" " + (on ? "/ENABLE" : "/DISABLE"), out o) != 0) throw new IOException(o.Trim());
            }
            else if (s.Kind == StartKind.Store)
            {
                using (RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(s.SubPath, true))
                {
                    if (k == null) throw new IOException(L.T("this app no longer declares it", "cette appli ne le déclare plus"));
                    int now = k.GetValue("State") is int ? (int)k.GetValue("State") : 0;
                    if (now == 3 || now == 4) throw new IOException(L.T("set by your organization", "imposé par ton organisation"));
                    k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord);
                    if (on) k.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord);
                    else k.SetValue("LastDisabledTime", (int)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds, RegistryValueKind.DWord);
                }
            }
            else if (s.Kind == StartKind.Service)
            {
                string o, mode = "demand";
                if (on)
                    using (RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(LeftoverScanner.SvcRoot + "\\" + s.Name))
                        mode = k != null && k.GetValue("DelayedAutostart") is int && (int)k.GetValue("DelayedAutostart") == 1 ? "delayed-auto" : "auto";
                if (Cleaner.Exec("sc.exe", "config \"" + s.Name + "\" start= " + mode, out o) != 0) throw new IOException(o.Trim());
                Settings.Set("manualServices", string.Join("|", Settings.Get("manualServices", "").Split('|').Where(x => x.Length > 0 && x != s.Name).Concat(on ? new string[0] : new[] { s.Name }).ToArray()));
            }
            else
            {
                var b = new byte[12];
                b[0] = (byte)(on ? 2 : 3);
                if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(b, 4);   // date de désactivation, comme le fait Windows
                using (RegistryKey bk = RegistryKey.OpenBaseKey(s.Hive, RegistryView.Registry64))
                using (RegistryKey k = bk.CreateSubKey(s.ApprovedPath)) k.SetValue(s.ApprovedName, b, RegistryValueKind.Binary);
            }
            s.Enabled = on;
            Cleaner.Log(on ? "STARTUP ON" : "STARTUP OFF", s.Name + " | " + s.Command);
        }
    }
}
