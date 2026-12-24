// Tests - parcours complets par l'interface : un robot appuie sur les vrais boutons des vraies fenêtres, sur un faux programme
// au nom unique créé pour l'occasion. Rien d'autre n'est touché.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Exile
{
    static class Clicks
    {
        static int fails, passes;
        static readonly string Id = "ExileTest" + Guid.NewGuid().ToString("N").Substring(0, 10);
        static MainWindow w;

        static void Ok(bool c, string what) { if (c) passes++; else { fails++; Console.WriteLine("  FAIL " + what); } }

        static void Pump(int ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); f.Continue = false; };
            t.Start(); Dispatcher.PushFrame(f);
        }
        static bool Until(Func<bool> done, int ms) { for (int i = 0; i < ms / 50; i++) { if (done()) return true; Pump(50); } return done(); }

        static IEnumerable<T> All<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(d, i);
                if (c is T) yield return (T)c;
                foreach (T x in All<T>(c)) yield return x;
            }
        }
        static string Texts(DependencyObject d) { return string.Join(" | ", All<TextBlock>(d).Where(t => t.IsVisible).Select(t => t.Text).ToArray()); }

        // Robot : à chaque fenêtre qui s'ouvre, vérifie son texte et appuie sur le bouton prévu.
        class Step { public string Expect, Press; public Action<Window> Before; }
        static readonly Queue<Step> script = new Queue<Step>();
        static Window last; static int since; static readonly HashSet<Window> seen = new HashSet<Window>();
        static void Expect(string text, string press, Action<Window> before = null) { script.Enqueue(new Step { Expect = text, Press = press, Before = before }); }
        static Button Find(DependencyObject d, string name) { return All<Button>(d).FirstOrDefault(b => b.IsVisible && b.IsEnabled && (AutomationProperties.GetName(b) == name || (b.Content as string) == name)); }
        static void Press(Button b) { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }

        static void Robot(object s, EventArgs e)
        {
            Window d = Application.Current.Windows.Cast<Window>().LastOrDefault(x => x != w && x.IsVisible && x.IsLoaded);
            if (d == null) { last = null; return; }
            if (d != last) { last = d; since = 0; return; }
            if (++since < 3) return;
            if (since > 60) { Console.WriteLine("  bloqué sur : " + d.Title); d.Close(); return; }
            if (since > 3) return;
            if (!seen.Add(d) && !(script.Count > 0 && d.Title.Contains(script.Peek().Expect))) return;   // déjà traitée, revenue au premier plan
            string all = d.Title + " | " + Texts(d);
            if (script.Count == 0) { Ok(false, "fenêtre inattendue : " + all); d.Close(); return; }
            Step st = script.Dequeue();
            Ok(all.Contains(st.Expect), "attendu <" + st.Expect + "> obtenu : " + all);
            if (st.Before != null) st.Before(d);
            Button b = Find(d, st.Press);
            Ok(b != null, "bouton " + st.Press + " dans : " + all);
            if (b == null) { d.Close(); return; }
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(delegate { Press(b); }));
        }

        static Prog Install(string app, bool broken)
        {
            Directory.CreateDirectory(app); File.WriteAllBytes(app + "\\app.exe", new byte[5000]);
            string un = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Id;
            string bat = Path.Combine(Cleaner.DataDir, "un.bat");
            File.WriteAllText(bat, "@reg delete \"HKCU\\" + un + "\" /f >nul\r\n", Encoding.ASCII);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(un)) { k.SetValue("DisplayName", Id); k.SetValue("UninstallString", broken ? @"C:\nexiste pas\unins.exe" : bat); k.SetValue("InstallLocation", app); }
            Registry.CurrentUser.CreateSubKey(@"Software\" + Id).Close();
            w.Reload();
            Ok(Until(() => !w.Loading && w.All.Any(p => p.Name == Id), 20000), "programme installé visible");
            return w.All.First(p => p.Name == Id);
        }

        // Bloquer Edge le désinstalle : tout le parcours, avec un FAUX Edge. Le vrai peut être sur cet ordinateur et dans la même liste :
        // chaque étape vérifie d'abord que l'appli vise le faux, et s'arrête sinon.
        static void Edge(string dir)
        {
            const string key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Microsoft Edge";
            using (RegistryKey there = Registry.CurrentUser.OpenSubKey(key)) if (there != null) { Console.WriteLine("  Edge : une entrée existe déjà pour ce compte, parcours non testé"); return; }
            string root = @"Software\" + Id + "-edge", bat = Path.Combine(Cleaner.DataDir, "setup.bat"), args = Path.Combine(Cleaner.DataDir, "args.txt");
            Blocker.TestRoot = root; Settings.Set("scanAfter", false);
            Ok(Until(() => !w.Loading, 30000) && w.InstalledEdge() == null, "le vrai Edge n'est jamais visé par les tests");
            try
            {
                // un faux Edge complet, et ses voisins qui doivent rester : WebView2, le service de mise à jour, les favoris
                string soft = root + @"\SOFTWARE\", update = soft + @"WOW6432Node\Microsoft\EdgeUpdate\Clients\", ms = Path.GetDirectoryName(Path.GetDirectoryName(dir)), links = Path.Combine(ms, "Liens");
                const string edgeId = "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}", webId = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
                Action<string, string, object> set = delegate(string sub, string name, object v) { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(sub)) k.SetValue(name, v); };
                Func<string, bool> there2 = delegate(string sub) { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(sub)) return k != null; };
                Action install = delegate
                {
                    foreach (string f in new[] { dir + @"\msedge.exe", dir + @"\1.0\msedge.dll", ms + @"\EdgeWebView\Application\msedgewebview2.exe", ms + @"\EdgeCore\1.0\msedge.dll", ms + @"\Edge\User Data\Bookmarks", links + @"\x.txt" }) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "x"); }
                    set(key, "DisplayName", "Microsoft Edge"); set(key, "UninstallString", "\"" + bat + "\" --uninstall --system-level"); set(key, "InstallLocation", dir);
                    set(update + edgeId, "pv", "1.0"); set(update + webId, "pv", "1.0"); set(soft + @"Classes\MSEdgeHTM", "", "x"); set(soft + "RegisteredApplications", "Microsoft Edge", "x"); set(soft + "RegisteredApplications", "Autre", "x");
                    set(root + "\\" + run, "MicrosoftEdgeAutoLaunch_1", "\"" + dir + "\\msedge.exe\" --no-startup-window"); set(root + "\\" + run, "Autre", "\"" + ms + @"\EdgeWebView\Application\msedgewebview2.exe""");
                    Link(Path.Combine(links, "Microsoft Edge.lnk"), dir + @"\msedge.exe"); Link(Path.Combine(links, "Microsoft Edge WebView.lnk"), ms + @"\EdgeWebView\Application\msedgewebview2.exe");
                };
                Func<bool> removed = () => !Directory.Exists(dir) && !Directory.Exists(dir + ".exile") && !there2(key) && !there2(update + edgeId) && !there2(soft + @"Classes\MSEdgeHTM") && Registry.GetValue(@"HKEY_CURRENT_USER\" + soft + "RegisteredApplications", "Microsoft Edge", null) == null
                    && Registry.GetValue(@"HKEY_CURRENT_USER\" + root + "\\" + run, "MicrosoftEdgeAutoLaunch_1", null) == null && !File.Exists(Path.Combine(links, "Microsoft Edge.lnk"));
                Func<bool> kept = () => File.Exists(ms + @"\EdgeWebView\Application\msedgewebview2.exe") && File.Exists(ms + @"\EdgeCore\1.0\msedge.dll") && File.Exists(ms + @"\Edge\User Data\Bookmarks") && there2(update + webId) && Registry.GetValue(@"HKEY_CURRENT_USER\" + soft + "RegisteredApplications", "Autre", null) != null
                    && Registry.GetValue(@"HKEY_CURRENT_USER\" + root + "\\" + run, "Autre", null) != null && File.Exists(Path.Combine(links, "Microsoft Edge WebView.lnk"));
                Blocker.ShortcutRoots = new[] { links }; install();
                Ok(!removed() && kept(), "Edge : faux Edge en place");
                var fake = new Prog { Name = "Microsoft Edge", KeyName = "Microsoft Edge", Hive = RegistryHive.CurrentUser, View = RegistryView.Registry64, Uninstall = "\"" + bat + "\" --uninstall --system-level", Location = dir, Folder = dir, SourceKey = "srcUser" };
                Func<Prog[], bool> only = delegate(Prog[] list)
                {
                    if (!Until(() => !w.Loading && !w.Busy, 30000)) return false;
                    w.All = list.ToList(); w.Blocked = Blocker.List(); w.Notify();   // et non les blocages réels de cet ordinateur
                    return w.InstalledEdge() == list.FirstOrDefault();
                };
                Func<bool> blocked = () => Blocker.List().Any(b => b.Kind == BlockKind.Edge);
                w.Go("settings"); Pump(200);

                // pas installé : simple blocage
                if (!only(new Prog[0])) { Ok(false, "Edge : liste vide"); return; }
                w.All = new List<Prog> { new Prog { Name = "Autre", KeyName = "Autre" } };
                Expect("Rien n'est supprimé", "Annuler"); w.BlockEdge(); Pump(300);
                Ok(!blocked(), "Edge absent : annuler ne bloque rien");

                // annulé
                if (!only(new[] { fake })) { Ok(false, "Edge : pas le faux"); return; }
                File.WriteAllText(bat, "@echo %*> \"" + args + "\"\r\n@exit 93\r\n", Encoding.ASCII);
                Expect("Edge sera désinstallé", "Annuler"); w.BlockEdge(); Pump(500);
                Ok(!blocked() && !File.Exists(args), "Edge : annuler ne fait rien");

                // un fichier d'Edge est retenu : rien n'est supprimé à moitié, l'appli dit lequel, et Edge est bloqué quand même
                if (!only(new[] { fake })) { Ok(false, "Edge : pas le faux"); return; }
                Expect("Bloquer Microsoft Edge ?", "Bloquer et désinstaller"); Expect("msedge.dll", "Fermer");
                using (File.Open(dir + @"\1.0\msedge.dll", FileMode.Open, FileAccess.Read, FileShare.None)) { w.BlockEdge(); Ok(Until(() => script.Count == 0 && !w.Busy, 40000), "Edge retenu : signalé"); }
                Ok(File.Exists(dir + @"\msedge.exe") && there2(key) && there2(update + edgeId) && File.Exists(Path.Combine(links, "Microsoft Edge.lnk")) && kept(), "Edge retenu : rien n'est supprimé à moitié");
                Ok(File.Exists(args) && File.ReadAllText(args).Contains("--uninstall --system-level --force-uninstall"), "Edge : désinstalleur lancé sans questions");
                Ok(blocked() && Programs.EntryExists(fake), "Edge retenu : bloqué quand même");

                // à l'ouverture : une question, une seule fois par version d'Edge
                fake.Version = "1.0"; w.Watching = true;
                if (!only(new[] { fake })) { Ok(false, "Edge : pas le faux"); return; }
                Settings.Set("edgeAsked", ""); File.Delete(args);
                Expect("Edge est bloqué, mais il est encore installé", "Laisser"); w.EdgeStillHere(); Pump(300);
                Ok(script.Count == 0 && !File.Exists(args), "Edge à l'ouverture : laissé");
                w.EdgeStillHere(); Pump(400); Ok(!w.Busy && !File.Exists(args), "Edge à l'ouverture : la question n'insiste pas");
                fake.Version = "2.0"; Expect("Exile le supprime de force", "Désinstaller"); w.EdgeStillHere();
                Ok(Until(() => script.Count == 0 && !w.Busy && File.Exists(args), 40000), "Edge à l'ouverture : son désinstalleur essayé d'abord");
                w.Watching = false; Ok(removed() && kept() && blocked(), "Edge refuse : supprimé de force, WebView2 et favoris gardés, bloqué");

                // déplacé par Exile : le lien et les vrais fichiers partent
                install(); string far = Path.Combine(ms, @"Ailleurs\Application"); Directory.CreateDirectory(Path.GetDirectoryName(far)); Directory.Move(dir, far); Fs.CreateJunction(dir, far);
                List<string> bad = Blocker.ForceEdge(fake); Ok(bad.Count == 0 && removed() && kept() && !Directory.Exists(far), "Edge déplacé : supprimé de force " + string.Join(" / ", bad.ToArray()));

                // jamais autre chose que le dossier d'Edge
                bool refused = false; install(); fake.Location = ms + @"\EdgeWebView\Application";
                try { Blocker.ForceEdge(fake); } catch (InvalidOperationException) { refused = true; }
                fake.Location = dir; Ok(refused && kept() && there2(key), "suppression forcée : un autre dossier est refusé");
                refused = false; try { Blocker.ForceEdge(new Prog { Name = "Microsoft Edge", KeyName = "Microsoft Edge", Hive = RegistryHive.LocalMachine }); } catch (InvalidOperationException) { refused = true; }
                Ok(refused, "suppression forcée : jamais le vrai Edge pendant les tests");

                // bouton Désinstaller d'un Edge bloqué : même parcours, pas la fenêtre d'Edge
                if (!only(new[] { fake })) { Ok(false, "Edge : pas le faux"); return; }
                Expect("Edge sera désinstallé", "Annuler"); w.Uninstall(new List<Prog> { fake }, false); Pump(300); Ok(script.Count == 0, "Edge bloqué : bouton Désinstaller");

                // déjà bloqué, encore installé : proposé dans Réglages, et cette fois ça marche
                if (!only(new[] { fake })) { Ok(false, "Edge : pas le faux"); return; }
                Pump(200); Ok(Texts(w).Contains("Edge est encore installé"), "Edge : encore installé, dit dans Réglages");
                File.WriteAllText(bat, "@reg delete \"HKCU\\" + key + "\" /f >nul\r\n", Encoding.ASCII);
                Expect("Désinstaller ?", "Désinstaller"); w.BlockEdge();
                Ok(Until(() => script.Count == 0 && !w.Busy && !Programs.EntryExists(fake), 20000), "Edge : désinstallé");
                Ok(Until(() => !w.Loading, 30000) && blocked() && Settings.Get("exiled", "").Contains("Microsoft Edge"), "Edge : désinstallé, bloqué et surveillé");
                Blocker.Unblock(Blocker.List().First(b => b.Kind == BlockKind.Edge)); Ok(!blocked(), "Edge : débloqué");
            }
            finally
            {
                w.Watching = false; Blocker.ShortcutRoots = null; Blocker.TestRoot = ""; Settings.Set("scanAfter", true); Settings.Set("exiled", "");
                Registry.CurrentUser.DeleteSubKeyTree(key, false); Registry.CurrentUser.DeleteSubKeyTree(root, false);
                w.Blocked = new List<BlockItem>();
            }
        }

        static void Link(string lnk, string target)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell"); object sh = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { target });
            sc.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
        }

        [STAThread]
        static int Main(string[] a)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            string tmp = Path.Combine(a[0], Id); Directory.CreateDirectory(tmp);
            Cleaner.DataDir = tmp; Settings.FilePath = Path.Combine(tmp, "settings.ini");
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Settings.Load(); Settings.Set("language", "fr"); Settings.Set("theme", "light");
            Application app = App.Create();
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e) { fails++; e.Handled = true; Console.WriteLine("  EXCEPTION " + e.Exception); };
            w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
            app.MainWindow = w; w.Show();
            new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Send, Robot, Dispatcher.CurrentDispatcher).Start();
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Id);
            string soft = @"Software\" + Id;
            try
            {
                // 1. désinstallation normale -> restes -> simulation -> nettoyage -> remise en place
                Prog p = Install(dir, false);
                w.Get<ProgramsPage>().Select(p); Pump(200);
                Ok(Texts(w).Contains(dir), "fiche du programme");
                Expect("Libre sur", "Annuler");
                Press(Find(w, "Désinstaller")); Until(() => script.Count == 0, 5000); Pump(300);
                Ok(!w.Busy && Programs.EntryExists(p), "annuler n'exécute rien");
                Expect("Libre sur", "Désinstaller");
                Expect("Restes de " + Id, "Simuler");
                Expect("Simulation terminée", "Fermer");
                Expect("Restes de " + Id, "Nettoyer", delegate(Window d) { Ok(Texts(d).Contains("Irait en quarantaine") && Texts(d).Contains("Serait sauvegardé"), "simulation : résultat écrit sur les lignes"); Ok(Directory.Exists(dir) && !Programs.EntryExists(p), "simulation : rien n'a bougé"); });
                Press(Find(w, "Désinstaller"));
                Ok(Until(() => script.Count == 0, 20000), "désinstallation, restes, simulation");
                Ok(Until(() => !Directory.Exists(dir), 10000), "restes nettoyés"); Pump(800);
                Ok(Registry.CurrentUser.OpenSubKey(soft) == null, "clé nettoyée");
                w.Go("cleanup"); Ok(Until(() => w.Batches.Count == 1, 5000), "lot visible"); Pump(300);
                Press(Find(w, "Remettre")); Ok(Until(() => Directory.Exists(dir) && !w.Busy, 10000), "remis en place");

                // 2. annulé dans le désinstalleur : l'appli le dit et ne cherche pas de restes
                p = Install(dir, false);
                File.WriteAllText(Path.Combine(tmp, "un.bat"), "@exit 1\r\n");
                Expect("Libre sur", "Désinstaller"); Expect("est encore installé", "Laisser");
                w.Uninstall(new List<Prog> { p }, false);
                Ok(Until(() => script.Count == 0 && !w.Busy, 15000), "désinstallation annulée signalée"); Pump(300);

                // 3. désinstalleur absent -> suppression forcée, en définitif
                p = Install(dir, true);
                Expect("n'existe plus", "Forcer la suppression");
                Expect("Suppression forcée de " + Id, "Supprimer définitivement", delegate(Window d) { var sw = All<ToggleButton>(d).First(t => t.Style == Ui.Style("Switch")); sw.IsChecked = true; sw.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); });
                Expect("ne pourront pas être restaurés", "Supprimer");
                w.Uninstall(new List<Prog> { p }, false);
                Ok(Until(() => script.Count == 0 && !Directory.Exists(dir), 20000), "suppression forcée"); Pump(800);
                Ok(!Programs.EntryExists(p), "entrée de désinstallation retirée");

                // 4. dossier orphelin -> quarantaine -> vidage
                Directory.CreateDirectory(dir); File.WriteAllBytes(dir + "\\x.bin", new byte[3000]);
                w.Reload(); Ok(Until(() => !w.Loading && w.All.Any(x => x.IsFolder && x.Name == Id), 20000), "orphelin listé");
                Prog orphan = w.All.FirstOrDefault(x => x.IsFolder && x.Name == Id);
                Expect("Supprimer ce dossier", "Supprimer");
                if (orphan != null) w.Uninstall(new List<Prog> { orphan }, false);
                Ok(Until(() => script.Count == 0 && !Directory.Exists(dir) && !w.Busy, 15000), "orphelin en quarantaine"); Pump(500);
                w.Go("cleanup"); Ok(Until(() => w.Batches.Count >= 1, 5000), "lots visibles"); Pump(300);
                Expect("supprimés définitivement", "Supprimer définitivement");
                Press(Find(w, "Tout vider"));
                Ok(Until(() => script.Count == 0 && !w.Busy && w.Batches.Count == 0, 10000), "quarantaine vidée");

                Edge(Path.Combine(tmp, @"Microsoft\Edge\Application")); w.Reload(); Ok(Until(() => !w.Loading, 30000), "liste relue");

                // 5. réglages : langue, taille et thèmes à chaud, sans perdre la liste
                int n = w.All.Count;
                w.Go("settings"); Pump(200);
                foreach (string pick in new[] { "English", "한국어", "Русский", "English", "130 %", "100 %", "Vice City", "System", "Dark", "Français" })
                {
                    MenuItem language = pick == "System" ? null : w.Get<SettingsPage>().LanguageMenu().Items.OfType<MenuItem>().FirstOrDefault(x => x.Header is TextBlock && ((TextBlock)x.Header).Text == pick);
                    if (language != null) { language.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump(400); Ok(L.NameOf(L.Lang) == pick && Texts(w).Contains(L.T("Settings", "Réglages")), "langue à chaud " + pick); continue; }
                    ButtonBase b = All<ButtonBase>(w).First(x => (x.Content as string) == pick || AutomationProperties.GetName(x) == pick);
                    if (b is RadioButton) ((RadioButton)b).IsChecked = true;
                    b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(400);
                }
                Ok(L.Size(1536) == "1,5 Ko" && L.Date("2026-01-31").StartsWith("31"), "formats français après changement à chaud");
                Ok(L.Lang == "fr" && Skin.Current == Skin.Dark && Settings.Scale == 1 && w.All.Count == n && Texts(w).Contains("Réglages"), "réglages à chaud");
                foreach (string id in new[] { "programs", "disk", "startup", "cleanup", "monitor", "settings" }) { w.Go(id); Pump(150); }
            }
            catch (Exception ex) { fails++; Console.WriteLine("  EXCEPTION " + ex); }
            finally
            {
                foreach (QBatch b in Quarantine.List()) Quarantine.Purge(b, null);
                try { Fs.Delete(dir); } catch { }
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Id, false); Registry.CurrentUser.DeleteSubKeyTree(soft, false);
                try { Fs.Delete(tmp); } catch { }
            }
            Console.WriteLine("clicks: " + passes + " ok, " + fails + " failed");
            return fails;
        }
    }
}
