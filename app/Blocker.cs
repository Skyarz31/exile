// Exile - empêcher un programme de revenir (Edge, applis de Windows...). Compatible C# 5.
//
// Trois moyens, tous prévus par Windows et tous annulables :
//  - programme de bureau : "Image File Execution Options". Windows lance un petit outil qui se ferme aussitôt à la place du programme,
//    même s'il a été réinstallé. Seul ce programme est visé, par son nom s'il est unique, sinon par son chemin exact.
//    L'outil est dans System32, et surtout pas dans le dossier de l'appli : un programme lancé par le système exécuterait sinon un fichier
//    que n'importe qui peut remplacer.
//  - appli du Store : la liste "Deprovisioned", que Windows consulte avant de remettre ses applis lors d'une grande mise à jour.
//  - Edge : la règle d'installation d'EdgeUpdate en plus. WebView2 (msedgewebview2.exe) et son service de mise à jour ne sont pas touchés :
//    beaucoup d'autres applis en ont besoin.
// L'état est lu dans le registre lui-même : la liste reste juste même si l'appli est déplacée ou supprimée.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Exile
{
    enum BlockKind { Program, Store, Edge }

    class BlockItem
    {
        public BlockKind Kind;
        public string Name = "";
        public string Target = "";   // nom de l'exe, chemin complet, ou famille du paquet
    }

    static class Blocker
    {
        const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        const string Gone = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Deprovisioned";
        const string EdgeRule = @"SOFTWARE\Policies\Microsoft\EdgeUpdate", EdgeStable = "Install{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";
        const string Mark = "ExileBlock";        // notre signature : on ne retire jamais un réglage posé par quelqu'un d'autre
        const string OwnFilter = "ExileFilter";
        public const string EdgeExe = "msedge.exe";
        public static string TestRoot = "";      // les tests écrivent sous HKCU\<TestRoot> au lieu de HKLM

        // Noms trop répandus : bloqués par leur chemin seulement, sinon d'autres programmes seraient touchés.
        static readonly HashSet<string> Common = new HashSet<string> { "setup", "install", "installer", "uninstall", "update", "updater", "launcher", "start", "client", "service", "helper", "manager", "player",
            "editor", "viewer", "server", "console", "application", "python", "pythonw", "javaw", "electron", "explorer", "browser", "agent", "tray", "main", "game", "node", "nwjs", "unity", "crashhandler" };

        static RegistryKey Base() { return TestRoot.Length > 0 ? Registry.CurrentUser.CreateSubKey(TestRoot) : RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); }
        static string Stopper { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "systray.exe"); } }

        // La coquille d'Edge dans les applis du Store : elle porte le même nom, et la bloquer veut dire bloquer Edge.
        const string EdgeStore = "Microsoft.MicrosoftEdge.Stable";
        public static bool IsEdgeStore(Prog p) { return p.IsStore && p.StoreFamily.StartsWith(EdgeStore + "_", StringComparison.OrdinalIgnoreCase); }

        // Le désinstalleur d'Edge laisse parfois cette coquille : sans elle, Edge ne figure plus nulle part. Un échec est sans gravité.
        public static void DropEdgeStore()
        {
            if (TestRoot.Length > 0) return;
            string o; int code = Cleaner.Exec("powershell.exe", "-NoProfile -NonInteractive -Command \"Get-AppxPackage -Name " + EdgeStore + " | Remove-AppxPackage\"", out o, 60000);
            if (code != 0) Cleaner.Log("ERROR", "edge store: " + o.Trim());
        }

        // Installé normalement, sa clé porte son nom ; par le paquet MSI des entreprises, elle porte un code et seul le nom affiché le désigne.
        public static bool IsEdge(Prog p) { return !p.IsStore && !p.IsFolder && (p.KeyName.Equals("Microsoft Edge", StringComparison.OrdinalIgnoreCase) || p.IsMsi && p.Name.Equals("Microsoft Edge", StringComparison.OrdinalIgnoreCase)); }

        // Le paquet MSI ne déclare pas de dossier : c'est toujours le même.
        public static string EdgeFolder(Prog p) { return p.Location.Length > 0 ? p.Location : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + @"\Microsoft\Edge\Application"; }

        // L'exe à bloquer : celui dont l'icône représente le programme, à condition qu'il soit bien dans son dossier.
        internal static string ExeOf(Prog p)
        {
            string icon = p.IconPath ?? "", folder = (p.Folder.Length > 0 ? p.Folder : p.Location).TrimEnd('\\');
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
            string name = IconResolver.Norm(Path.GetFileNameWithoutExtension(Sys.NameOf(icon)));
            if (!icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(icon) || icon.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return null;
            if (folder.Length < 4 || !icon.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            return name.StartsWith("unins") || name == "setup" || name.EndsWith("uninstall") ? null : icon;
        }

        // Le nom de l'exe suffit-il à désigner ce programme ? ("Discord.exe" pour Discord : oui. "Launcher.exe" : non.)
        internal static bool Unique(string exe, Prog p)
        {
            string file = Path.GetFileName(exe), n = IconResolver.Norm(Path.GetFileNameWithoutExtension(file));
            if (n.Length < 5 || Common.Contains(n) || !IconResolver.Norm(p.Name).Contains(n)) return false;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return !File.Exists(Path.Combine(win, file)) && !File.Exists(Path.Combine(win, "System32", file));
        }

        public static BlockItem For(Prog p)
        {
            if (IsEdge(p) || IsEdgeStore(p)) return new BlockItem { Kind = BlockKind.Edge, Name = p.Name, Target = EdgeExe };
            if (p.IsStore) return p.StoreFamily.Length == 0 || p.IsProtected || p.IsSystem ? null : new BlockItem { Kind = BlockKind.Store, Name = p.Name, Target = p.StoreFamily };
            if (p.IsFolder || p.IsUpdate || p.IsSystem || p.Broken) return null;
            string exe = ExeOf(p);
            if (exe == null || exe.Equals(System.Reflection.Assembly.GetExecutingAssembly().Location, StringComparison.OrdinalIgnoreCase)) return null;
            return new BlockItem { Kind = BlockKind.Program, Name = p.Name, Target = Unique(exe, p) ? Path.GetFileName(exe) : exe };
        }

        public static List<BlockItem> List()
        {
            var list = new List<BlockItem>();
            using (RegistryKey root = Base())
            {
                Each(root, Ifeo, delegate(string name, RegistryKey k)
                {
                    string mark = k.GetValue(Mark) as string;
                    if (mark != null) list.Add(new BlockItem { Kind = name.Equals(EdgeExe, StringComparison.OrdinalIgnoreCase) ? BlockKind.Edge : BlockKind.Program, Name = mark, Target = name });
                    foreach (string sub in k.GetSubKeyNames())
                        using (RegistryKey f = k.OpenSubKey(sub))
                        {
                            string m = f == null ? null : f.GetValue(Mark) as string, path = f == null ? null : f.GetValue("FilterFullPath") as string;
                            if (m != null && path != null) list.Add(new BlockItem { Name = m, Target = path });
                        }
                });
                Each(root, Gone, delegate(string name, RegistryKey k)
                {
                    string mark = k.GetValue(Mark) as string;
                    if (mark != null) list.Add(new BlockItem { Kind = BlockKind.Store, Name = mark, Target = name });
                });
            }
            return list.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static void Each(RegistryKey root, string path, Action<string, RegistryKey> act)
        {
            using (RegistryKey k = root.OpenSubKey(path))
            {
                if (k == null) return;
                foreach (string n in k.GetSubKeyNames())
                    try { using (RegistryKey s = k.OpenSubKey(n)) if (s != null) act(n, s); }
                    catch (System.Security.SecurityException) { }        // clé réservée à un antivirus : ce n'est pas une des nôtres
                    catch (UnauthorizedAccessException) { }
            }
        }

        public static void Block(BlockItem b)
        {
            using (RegistryKey root = Base())
            {
                if (b.Kind == BlockKind.Store)
                    using (RegistryKey k = root.CreateSubKey(Gone + "\\" + b.Target)) k.SetValue(Mark, b.Name);
                else if (b.Target.IndexOf('\\') < 0)
                    using (RegistryKey k = root.CreateSubKey(Ifeo + "\\" + b.Target))
                    {
                        if (k.GetValue("Debugger") != null && k.GetValue(Mark) == null) throw new InvalidOperationException(L.T("another tool already controls how this program starts", "un autre outil contrôle déjà le lancement de ce programme"));
                        k.SetValue("Debugger", Stopper); k.SetValue(Mark, b.Name);
                    }
                else
                    using (RegistryKey k = root.CreateSubKey(Ifeo + "\\" + Path.GetFileName(b.Target)))
                    {
                        string free = Enumerable.Range(1, 999).Select(i => "Exile" + i).First(n => { using (RegistryKey x = k.OpenSubKey(n)) return x == null || b.Target.Equals(x.GetValue("FilterFullPath") as string, StringComparison.OrdinalIgnoreCase); });
                        if (k.GetValue("UseFilter") == null) { k.SetValue("UseFilter", 1, RegistryValueKind.DWord); k.SetValue(OwnFilter, 1, RegistryValueKind.DWord); }
                        using (RegistryKey f = k.CreateSubKey(free)) { f.SetValue("FilterFullPath", b.Target); f.SetValue("Debugger", Stopper); f.SetValue(Mark, b.Name); }
                    }
                if (b.Kind == BlockKind.Edge) using (RegistryKey k = root.CreateSubKey(EdgeRule)) if (k.GetValue(EdgeStable) == null) { k.SetValue(EdgeStable, 0, RegistryValueKind.DWord); k.SetValue(Mark, 1, RegistryValueKind.DWord); }
            }
            Cleaner.Log("BLOCK", b.Name + " | " + b.Target);
        }

        public static void Unblock(BlockItem b)
        {
            using (RegistryKey root = Base())
            {
                if (b.Kind == BlockKind.Store) DropIfOurs(root, Gone, b.Target);
                else
                {
                    string file = Path.GetFileName(b.Target); bool empty;
                    using (RegistryKey k = root.OpenSubKey(Ifeo + "\\" + file, true))
                    {
                        if (k == null) return;
                        if (b.Target.IndexOf('\\') < 0) { if (k.GetValue(Mark) != null) { k.DeleteValue("Debugger", false); k.DeleteValue(Mark, false); } }
                        else foreach (string sub in k.GetSubKeyNames())
                        {
                            bool mine; using (RegistryKey f = k.OpenSubKey(sub)) mine = f.GetValue(Mark) != null && b.Target.Equals(f.GetValue("FilterFullPath") as string, StringComparison.OrdinalIgnoreCase);
                            if (mine) k.DeleteSubKeyTree(sub);
                        }
                        if (k.SubKeyCount == 0 && k.GetValue(OwnFilter) != null) { k.DeleteValue("UseFilter", false); k.DeleteValue(OwnFilter, false); }
                        empty = k.SubKeyCount == 0 && k.ValueCount == 0;
                    }
                    if (empty) root.DeleteSubKey(Ifeo + "\\" + file, false);
                }
                if (b.Kind == BlockKind.Edge) using (RegistryKey k = root.OpenSubKey(EdgeRule, true)) if (k != null && k.GetValue(Mark) != null) { k.DeleteValue(EdgeStable, false); k.DeleteValue(Mark, false); }
            }
            Cleaner.Log("UNBLOCK", b.Name + " | " + b.Target);
        }

        // La clé "Deprovisioned" d'une appli peut exister avant nous (Windows l'écrit lui-même) : on n'enlève alors que notre marque.
        static void DropIfOurs(RegistryKey root, string parent, string name)
        {
            using (RegistryKey k = root.OpenSubKey(parent + "\\" + name, true)) { if (k == null || k.GetValue(Mark) == null) return; k.DeleteValue(Mark, false); if (k.ValueCount + k.SubKeyCount > 0) return; }
            root.DeleteSubKey(parent + "\\" + name, false);
        }

        // ---- Ce qu'il faut savoir avant de bloquer Edge
        public static bool OtherBrowser()
        {
            foreach (RegistryHive h in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (RegistryView v in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    try
                    {
                        using (RegistryKey b = RegistryKey.OpenBaseKey(h, v)) using (RegistryKey k = b.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet"))
                            if (k != null && k.GetSubKeyNames().Any(n => !n.StartsWith("Microsoft Edge", StringComparison.OrdinalIgnoreCase) && !n.Equals("IEXPLORE.EXE", StringComparison.OrdinalIgnoreCase))) return true;
                    }
                    catch { }
            return false;
        }

        public static bool EdgeIsDefault()
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice")) return k != null && (k.GetValue("ProgId") as string ?? "").StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // ---- Applis "suggérées" que Windows installe tout seul (réglage du compte, sans droits administrateur)
        const string Content = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
        static readonly string[] Suggested = { "SilentInstalledAppsEnabled", "PreInstalledAppsEnabled", "OemPreInstalledAppsEnabled" };
        static RegistryKey User(bool write) { string p = (TestRoot.Length > 0 ? TestRoot + "\\" : "") + Content; return write ? Registry.CurrentUser.CreateSubKey(p) : Registry.CurrentUser.OpenSubKey(p); }
        public static bool NoSuggestions
        {
            get { try { using (RegistryKey k = User(false)) return k != null && Equals(k.GetValue(Suggested[0]), 0); } catch { return false; } }
            set { using (RegistryKey k = User(true)) foreach (string n in Suggested) k.SetValue(n, value ? 0 : 1, RegistryValueKind.DWord); }
        }
    }

    partial class MainWindow
    {
        public List<BlockItem> Blocked = new List<BlockItem>();
        public bool IsBlocked(Prog p) { BlockItem b = Blocked.Count == 0 ? null : Blocker.For(p); return b != null && Blocked.Any(x => x.Target.Equals(b.Target, StringComparison.OrdinalIgnoreCase)); }

        async void RefreshBlocked()
        {
            try { Blocked = await Task.Run(() => Blocker.List()); } catch (Exception ex) { Cleaner.Log("ERROR", "blocked: " + ex.Message); }
            MarkBlocked();
        }
        void MarkBlocked()
        {
            bool any = false;
            foreach (Prog p in All) { bool b = IsBlocked(p); any |= b != p.Blocked; p.Blocked = b; }
            if (any || Blocked.Count > 0) Notify();
        }

        // Explique ce que le blocage fait et ne fait pas. null : rien ne s'y oppose.
        internal static string BlockText(BlockItem b)
        {
            return b.Kind == BlockKind.Edge ? L.T("Edge will no longer open, even if Windows installs it again. Links that Windows forces into Edge, and web apps installed with Edge, will do nothing. WebView2, which many other apps need, is left alone.",
                    "Edge ne s'ouvrira plus, même si Windows le réinstalle. Les liens que Windows force à ouvrir dans Edge, et les applis web installées avec Edge, ne feront plus rien. WebView2, dont beaucoup d'autres applis ont besoin, n'est pas touché.")
                : b.Kind == BlockKind.Store ? L.T("Windows will no longer put this app back by itself during a big update. You can still get it from the Microsoft Store.", "Windows ne remettra plus cette appli tout seul lors d'une grande mise à jour. Tu pourras toujours la reprendre dans le Microsoft Store.")
                : b.Target.IndexOf('\\') < 0 ? L.T("This program will no longer open, even if it is installed again.", "Ce programme ne s'ouvrira plus, même s'il est réinstallé.")
                : L.T("This program will no longer open, even if it is installed again in the same folder.", "Ce programme ne s'ouvrira plus, même s'il est réinstallé dans le même dossier.");
        }

        public bool BlockAllowed(BlockItem b)
        {
            if (b.Kind != BlockKind.Edge || Blocker.OtherBrowser()) return true;
            Dlg.Show(b.Name, L.T("Edge is the only browser on this computer. Install another one first, otherwise you could no longer open any web page.", "Edge est le seul navigateur de cet ordinateur. Installe d'abord un autre navigateur, sinon tu ne pourrais plus ouvrir aucune page web."), null, null, false);
            return false;
        }

        public void Block(Prog p) { BlockItem b = Blocker.For(p); if (b != null) Block(b, "block", "programs", Id(p)); }
        public void BlockEdge() { Block(new BlockItem { Kind = BlockKind.Edge, Name = "Microsoft Edge", Target = Blocker.EdgeExe }, "edge", "settings", ""); }

        // Edge tel qu'il est installé maintenant, ou null.
        public Prog InstalledEdge() { return All.FirstOrDefault(p => Blocker.IsEdge(p) && Programs.EntryExists(p)); }

        void Block(BlockItem b, string verb, string onPage, string id)
        {
            if (Busy || !BlockAllowed(b) || NeedAdmin(verb, onPage, new[] { id })) return;
            if (b.Kind == BlockKind.Edge && All.Count == 0) { pending = new Resume { Verb = "edge", Page = onPage }; return; }   // liste pas encore lue : on ne sait pas s'il est installé
            var more = new List<string>();
            if (b.Kind == BlockKind.Edge && Blocker.EdgeIsDefault()) more.Add(L.T("Edge is your default browser: choose another one in the Windows settings, otherwise links will no longer open.", "Edge est ton navigateur par défaut : choisis-en un autre dans les paramètres de Windows, sinon les liens ne s'ouvriront plus."));
            Prog edge = b.Kind == BlockKind.Edge ? InstalledEdge() : null;
            if (edge != null)   // installé : bloquer Edge le désinstalle aussi, après cette seule question
            {
                bool already = Blocked.Any(x => x.Kind == BlockKind.Edge);
                if (Procs.HasWindow(Blocker.EdgeFolder(edge))) more.Add(L.T("Edge is open: it will be closed. Finish what you are doing in it first.", "Edge est ouvert : il sera fermé. Termine d'abord ce que tu y fais."));
                if (!Dlg.Show(already ? L.T("Uninstall?", "Désinstaller ?") : string.Format(L.T("Block {0}?", "Bloquer {0} ?"), b.Name),
                    L.T("Edge will be uninstalled.", "Edge sera désinstallé.") + " " + BlockText(b) + "\n\n"
                    + L.T("Export the favorites and passwords that you only have in Edge first. You can unblock it at any time in Settings, but you will have to install it again yourself.", "Exporte d'abord les favoris et mots de passe que tu n'as que dans Edge. Tu peux le débloquer quand tu veux dans Réglages, mais il faudra le réinstaller toi-même."),
                    more, already ? L.T("Uninstall", "Désinstaller") : L.T("Block and uninstall", "Bloquer et désinstaller"), true)) return;
                Uninstall(new List<Prog> { edge }, false, new UninstallOptions { RestorePoint = Settings.RestorePoint, Quiet = true, Block = true });
                return;
            }
            if (!Dlg.Show(string.Format(L.T("Block {0}?", "Bloquer {0} ?"), b.Name), BlockText(b) + "\n\n" + L.T("Nothing is deleted, and you can unblock it at any time in Settings.", "Rien n'est supprimé, et tu peux le débloquer quand tu veux dans Réglages."), more, L.T("Block", "Bloquer"), false)) return;
            SetBlocked(b, true);
        }

        // Bloque ou débloque. Retourne false en cas d'échec (déjà signalé).
        public bool SetBlocked(BlockItem b, bool on)
        {
            try { if (on) Blocker.Block(b); else Blocker.Unblock(b); }
            catch (Exception ex) { Toast.Show(L.T("Not changed: ", "Non modifié : ") + ex.Message, true); return false; }
            try { Blocked = Blocker.List(); } catch { }
            foreach (Prog p in All) p.Blocked = IsBlocked(p);
            if (!on) Forgotten(b.Name);
            Toast.Show(string.Format(on ? L.T("{0} is blocked.", "{0} est bloqué.") : L.T("{0} is no longer blocked.", "{0} n'est plus bloqué."), b.Name));
            Notify();
            return true;
        }

        // Programmes bloqués ET désinstallés d'ici : s'ils réapparaissent dans la liste, on le dit.
        static List<string> Exiled { get { return Settings.Get("exiled", "").Split('|').Where(s => s.Length > 0).ToList(); } }
        public void Unblock(BlockItem b, string onPage) { if (!Busy && !NeedAdmin("", onPage, null)) SetBlocked(b, false); }
        public static void Remember(string name) { Settings.Set("exiled", string.Join("|", Exiled.Concat(new[] { name.Replace("|", " ") }).Distinct().ToArray())); }
        static void Forgotten(string name) { Settings.Set("exiled", string.Join("|", Exiled.Where(s => s != name.Replace("|", " ")).ToArray())); }
        public Prog CameBack() { List<string> l = Exiled; return l.Count == 0 ? null : All.FirstOrDefault(p => l.Contains(p.Name.Replace("|", " ")) && IsBlocked(p) && !Blocker.IsEdgeStore(p)); }
    }
}
