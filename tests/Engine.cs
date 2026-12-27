// Tests du moteur, sans droits administrateur. Tout ce qui est créé ou supprimé porte un nom unique ("ExileTest<guid>") :
// aucun fichier, aucune clé ni aucun programme existant n'est touché.
// Groupes indépendants (à lancer en parallèle) : units, flow, monitor, move, safety, quarantine, extras.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Exile
{
    static class EngineTests
    {
        static int fails, passes;
        static readonly string Id = "ExileTest" + Guid.NewGuid().ToString("N").Substring(0, 10);
        static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static string work;

        static void Ok(bool cond, string what, object detail = null)
        {
            if (cond) passes++; else { fails++; Console.WriteLine("  FAIL " + what + (detail == null ? "" : " | " + detail)); }
        }
        static void Eq(object got, object want, string what) { Ok(Equals(got, want), what, "got <" + got + "> want <" + want + ">"); }

        static string Make(string dir, params string[] files)
        {
            Directory.CreateDirectory(dir);
            foreach (string f in files) { string p = Path.Combine(dir, f); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[1000]); }
            return dir;
        }
        static string Cmd(string args) { string o; Cleaner.Exec("cmd.exe", "/c " + args, out o); return o; }
        static bool KeyExists(string path) { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(path)) return k != null; }

        static int Main(string[] a)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            work = Path.Combine(a[0], Id);
            Directory.CreateDirectory(work);
            Cleaner.DataDir = Path.Combine(work, "data");
            Settings.FilePath = Path.Combine(work, "settings.ini");
            L.Apply("fr");
            var sw = Stopwatch.StartNew();
            try
            {
                if (a[1] == "edgeforce") ForcedEdge(); else if (a[1] == "units") Units(); else if (a[1] == "flow") Flow(); else if (a[1] == "monitor") Watch(); else if (a[1] == "move") Move(); else if (a[1] == "safety") Safety(); else if (a[1] == "quarantine") Batches(); else if (a[1] == "extras") Extras(); else if (a[1] == "edge") RealEdge();
            }
            catch (Exception ex) { fails++; Console.WriteLine("  EXCEPTION " + ex); }
            finally { try { Fs.Delete(work); } catch (Exception ex) { Console.WriteLine("  cleanup: " + ex.Message); } }
            Console.WriteLine(a[1] + ": " + passes + " ok, " + fails + " failed, " + sw.ElapsedMilliseconds + " ms");
            return fails;
        }

        // ================================================================ langues, blocage, mises à jour, reprise avec les droits
        static string Fails(Action act) { try { act(); return ""; } catch (Exception ex) { return ex.Message; } }

        static void Extras()
        {
            // --- langues
            L.Apply("en"); var english = new HashSet<string>(L.EngineTexts.Select(t => t[0]));
            Eq(L.Languages.Length / 2, 12, "12 langues");
            for (int i = 0; i < L.Languages.Length; i += 2)
            {
                string code = L.Languages[i];
                if (code == "en" || code == "fr") continue;
                Dictionary<string, string> d = L.Read(code);
                Ok(d.Count > 480, "fichier de langue " + code, d.Count);
                Ok(english.All(d.ContainsKey), "textes du moteur en " + code, string.Join(", ", english.Where(t => !d.ContainsKey(t)).ToArray()));
                L.Apply(code);
                Ok(L.Lang == code && L.T("Uninstall", "?") != "Uninstall" && L.Get("cSafe") != "Safe", "langue appliquée " + code);
                Ok(L.Size(5L << 30).StartsWith("5"), "taille en " + code, L.Size(5L << 30));
                Ok(L.Left(3000).Contains("50") && L.Left(5400).Contains("30"), "durée en " + code, L.Left(5400));
            }
            L.Apply("ru"); Eq(string.Join(" ", new[] { 1, 2, 5, 11, 21, 22, 112 }.Select(n => L.Form("ru", n).ToString()).ToArray()), "0 1 2 2 0 1 2", "pluriels russes");
            Eq(string.Join(" ", new[] { 1, 2, 5, 12, 21, 22 }.Select(n => L.Form("pl", n).ToString()).ToArray()), "0 1 2 2 2 1", "pluriels polonais");
            Eq(L.Count(22, "program", "programs", "programme", "programmes"), "22 программы", "russe, 22");
            L.Apply("ko"); Eq(L.Count(3, "item", "items", "élément", "éléments"), "3개 항목", "coréen");
            L.Apply("de"); Eq(L.Count(1, "item", "items", "élément", "éléments") + L.Count(2, "item", "items", "élément", "éléments"), "1 Element2 Elemente", "allemand");
            Eq(L.T("A text nobody translated", "x"), "A text nobody translated", "texte manquant : anglais");
            foreach (string pair in new[] { "fr-BE fr", "en-GB en", "pt-PT pt-BR", "zh-TW zh-Hant", "zh-HK zh-Hant", "zh-CN zh-Hans", "ko-KR ko", "nl-BE en", "de-AT de" })
                Eq(L.Detect(System.Globalization.CultureInfo.GetCultureInfo(pair.Split(' ')[0])), pair.Split(' ')[1], "langue de " + pair);
            L.Apply("n'importe quoi"); Ok(L.Languages.Contains(L.Lang), "réglage de langue abîmé");
            L.Apply("fr");

            // --- reprise avec les droits
            var r = new Resume { Verb = "uninstall", Page = "programs", Ids = new List<string> { "a|é \" & 1", "" } };
            Resume back = Resume.Decode(r.Encode());
            Ok(back.Verb == "uninstall" && back.Page == "programs" && back.Ids.SequenceEqual(r.Ids), "aller-retour de la reprise");
            Ok(!r.Encode().Any(c => c == ' ' || c == '"'), "reprise sûre en ligne de commande");
            Ok(Resume.Decode("pas du base64 !") == null && Resume.Decode("") == null, "reprise abîmée ignorée");
            Resume huge = Resume.Decode(new Resume { Verb = "uninstall", Page = "disk", Ids = Enumerable.Range(0, 5000).Select(i => "programme numéro " + i).ToList() }.Encode());
            Ok(huge.Verb == "" && huge.Page == "disk" && huge.Ids.Count == 0, "sélection énorme : page seule");

            // --- ancien nom de l'appli
            string home = Path.Combine(work, "ancien"), keep = Cleaner.DataDir;
            Make(Path.Combine(home, "SZ-Data"), "journal.log"); Cleaner.DataDir = Path.Combine(home, "Exile-Data");
            Cleaner.AdoptOldData(home);
            Ok(File.Exists(Path.Combine(home, "Exile-Data", "journal.log")) && !Directory.Exists(Path.Combine(home, "SZ-Data")), "anciennes données reprises");
            Make(Path.Combine(home, "SZ-Data"), "autre.log"); Cleaner.AdoptOldData(home);
            Ok(File.Exists(Path.Combine(home, "SZ-Data", "autre.log")), "données déjà là : l'ancien dossier n'est pas touché");
            Cleaner.DataDir = keep;
            Ok(Cleaner.IsQuarantine("SZ-Quarantine") && Cleaner.IsQuarantine(Cleaner.QuarantineName) && !Cleaner.IsQuarantine("Documents"), "anciens et nouveaux noms de quarantaine");

            // --- installation : l'exe, les réglages et les données suivent, l'original reste
            string ini = Settings.FilePath, place = Path.Combine(work, "installé"); Make(Cleaner.DataDir, @"batches\1\manifest.txt"); Settings.Set("theme", "dark");
            try
            {
                string exe = Setup.Install("\"" + place + "\\\"", false);
                Eq(exe, Path.Combine(Path.GetFullPath(place), "Exile.exe"), "installation : chemin du nouvel exe");   // GetFullPath : le dossier temporaire de GitHub est donné par son nom court (RUNNER~1)
                Eq(new FileInfo(exe).Length, new FileInfo(Updates.Exe).Length, "installation : exe copié");
                Ok(File.Exists(Path.Combine(place, @"Exile-Data\batches\1\manifest.txt")), "installation : données copiées");
                Settings.Load(); Ok(Settings.On("installed", false) && Settings.Get("theme", "") == "dark", "installation : réglages repris");
                Settings.Set("theme", "light"); Settings.FilePath = ini; Settings.Load(); Ok(!Settings.On("installed", false), "installation : l'original n'est pas marqué");
                Setup.Install(place, false); Eq(Settings.Get("theme", ""), "light", "réinstallation : réglages gardés");
                Ok(Fails(delegate { Setup.Install("Exile", false); }).Length > 0, "installation : chemin incomplet refusé");
                string own = Path.Combine(Local, "Exile");
                foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }) Eq(Settings.HomeOf(Path.Combine(Environment.GetFolderPath(pf), "Exile")), own, "installation : données hors de " + pf);
                Eq(Settings.HomeOf(place), place, "installation : données à côté de l'exe");
                Eq(Settings.HomeOf(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + " Exile"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + " Exile", "installation : nom voisin de Program Files");
            }
            finally { Settings.FilePath = ini; Settings.Load(); }

            Blocking();
            Publishing();
        }

        static object Value(string key, string name) { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) return k == null ? null : k.GetValue(name); }

        // Le vrai désinstalleur d'Edge, sur une machine jetable de GitHub et nulle part ailleurs. Selon la région, Windows accepte ou refuse :
        // les deux sont normaux. Ce qui compte : l'appli sait lequel, WebView2 reste, et les données de l'utilisateur aussi.
        static void RealEdge()
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") { Console.WriteLine("  seulement sur GitHub"); return; }
            Func<string, bool> has = name => Programs.Registry(false).Any(p => p.KeyName.Equals(name, StringComparison.OrdinalIgnoreCase));
            Prog edge = Programs.Registry(false).FirstOrDefault(Blocker.IsEdge);
            if (edge == null)
            {
                Console.WriteLine("  Edge n'est pas reconnu ici. msedge.exe présent : " + File.Exists(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + @"\Microsoft\Edge\Application\msedge.exe"));
                foreach (Prog p in Programs.Registry(false).Where(p => p.Name.Contains("Edge") || p.KeyName.Contains("Edge"))) Console.WriteLine("  " + p.Name + " | " + p.KeyName + " | " + p.View + " | msi " + p.IsMsi + " | système " + p.IsSystem + " | " + p.Uninstall + " | " + p.Location);
                return;
            }
            bool web = has("Microsoft EdgeWebView");
            string mine = Make(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\User Data\ExileTest"), "favoris.txt");
            string folder = Blocker.EdgeFolder(edge); Procs.Close(Procs.Under(new[] { folder }));
            UninstallCommand cmd = UninstallCommand.For(edge, true); var sw = Stopwatch.StartNew(); string o;
            int code = Runner.Run(edge, cmd, () => sw.ElapsedMilliseconds > 180000, out o);
            bool gone = !Programs.EntryExists(edge);
            Console.WriteLine("  Edge " + edge.Version + " : " + (gone ? "désinstallé" : "refusé") + ", code " + code + ", " + sw.ElapsedMilliseconds + " ms, " + cmd.Shown);
            Ok(sw.ElapsedMilliseconds < 180000, "le désinstalleur d'Edge rend la main");
            Ok(gone || code != 0, "Edge désinstallé, ou refus annoncé", code);
            Ok(gone == !File.Exists(Path.Combine(folder, "msedge.exe")), "l'entrée d'Edge dit vrai");
            Eq(has("Microsoft EdgeWebView"), web, "WebView2 intact");
            Ok(File.Exists(Path.Combine(mine, "favoris.txt")), "données de l'utilisateur gardées");
        }

        // La suppression forcée, sur le vrai Edge d'une machine jetable de GitHub. Il y est installé par MSI : on le décrit comme un Edge
        // classique, car ses fichiers, son service et ses inscriptions sont les mêmes. Son entrée est créée si elle manque.
        static void ForcedEdge()
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") { Console.WriteLine("  seulement sur GitHub"); return; }
            string ms = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + @"\Microsoft", folder = ms + @"\Edge\Application", web = ms + @"\EdgeWebView\Application";
            const string soft = @"HKEY_LOCAL_MACHINE\SOFTWARE\", clients = soft + @"WOW6432Node\Microsoft\EdgeUpdate\Clients\", entry = soft + @"WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Microsoft Edge";
            if (!File.Exists(folder + @"\msedge.exe")) { Ok(false, "pas d'Edge sur cette machine : suppression forcée non vérifiée"); return; }
            Func<string> webFiles = () => !Directory.Exists(web) ? "absent" : Directory.GetFiles(web, "*", SearchOption.AllDirectories).Length + " fichiers";
            Func<List<string>> services = () => LeftoverScanner.Services().Where(s => LeftoverScanner.Mentions(LeftoverScanner.ImageOf(s), folder)).ToList();
            string webBefore = webFiles(); object webKey = Registry.GetValue(clients + "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", "pv", null);
            bool updater = Directory.Exists(ms + @"\EdgeUpdate"), core = Directory.Exists(ms + @"\EdgeCore");
            string mine = Make(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\User Data\ExileTest"), "favoris.txt");
            Registry.SetValue(entry, "DisplayName", "Microsoft Edge"); Registry.SetValue(entry, "InstallLocation", folder);
            Console.WriteLine("  avant : services " + string.Join(", ", services().ToArray()) + " ; WebView2 " + webBefore + " ; EdgeUpdate " + updater + " ; EdgeCore " + core);
            Process.Start(new ProcessStartInfo(folder + @"\msedge.exe", "--no-first-run about:blank") { UseShellExecute = false }); System.Threading.Thread.Sleep(4000);
            Console.WriteLine("  Edge ouvert : " + Procs.Under(new[] { folder }).Count + " processus");

            var edge = new Prog { Name = "Microsoft Edge", KeyName = "Microsoft Edge", Hive = RegistryHive.LocalMachine, View = RegistryView.Registry32, Location = folder, Folder = folder };
            var sw = Stopwatch.StartNew(); List<string> errors = Blocker.ForceEdge(edge);
            Console.WriteLine("  suppression forcée : " + sw.ElapsedMilliseconds + " ms, " + errors.Count + " erreur(s) " + string.Join(" / ", errors.ToArray()));
            Eq(errors.Count, 0, "suppression forcée sans erreur");
            Ok(!Directory.Exists(folder) && !Directory.Exists(folder + ".exile"), "dossier d'Edge supprimé, même ouvert");
            Ok(!Programs.EntryExists(edge), "entrée d'Edge retirée");
            Eq(services().Count, 0, "service d'Edge retiré");
            Ok(Registry.GetValue(clients + "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}", "pv", null) == null && Registry.GetValue(soft + @"Classes\MSEdgeHTM", "", null) == null && Registry.GetValue(soft + "RegisteredApplications", "Microsoft Edge", null) == null, "inscriptions d'Edge retirées");
            Ok(webFiles() == webBefore && Equals(Registry.GetValue(clients + "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", "pv", null), webKey), "WebView2 intact " + webFiles());
            Ok(Directory.Exists(ms + @"\EdgeUpdate") == updater && Directory.Exists(ms + @"\EdgeCore") == core, "EdgeUpdate et EdgeCore intacts");
            Ok(File.Exists(Path.Combine(mine, "favoris.txt")), "données de l'utilisateur gardées");
        }

        static void Blocking()
        {
            string root = @"Software\" + Id + "-block"; Blocker.TestRoot = root;
            string ifeo = root + @"\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\", gone = root + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Deprovisioned\", rule = root + @"\SOFTWARE\Policies\Microsoft\EdgeUpdate";
            const string stable = "Install{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";
            try
            {
                Eq(Blocker.List().Count, 0, "rien de bloqué au départ");
                // Edge
                var edgeProg = new Prog { Name = "Microsoft Edge", KeyName = "Microsoft Edge" };
                BlockItem edge = Blocker.For(edgeProg);
                Ok(edge.Kind == BlockKind.Edge && edge.Target == "msedge.exe", "Edge reconnu");
                Ok(!Blocker.IsEdge(new Prog { Name = "Microsoft Edge WebView2 Runtime", KeyName = "Microsoft EdgeWebView" }) && !Blocker.IsEdge(new Prog { Name = "Microsoft Edge Update", KeyName = "Microsoft Edge Update" }), "WebView2 et Edge Update ne sont pas Edge");
                Ok(Blocker.For(new Prog { Name = "Microsoft Edge", IsStore = true, StoreFamily = "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe" }).Kind == BlockKind.Edge, "la coquille d'Edge du Store, c'est Edge");
                edgeProg.Uninstall = "\"C:\\nexiste pas\\setup.exe\" --uninstall --msedge --system-level";
                UninstallCommand ask = UninstallCommand.For(edgeProg, false), quiet = UninstallCommand.For(edgeProg, true);
                Ok(!ask.Quiet && !ask.Args.Contains("--force-uninstall") && quiet.Quiet && quiet.Args.EndsWith("--system-level --force-uninstall") && !quiet.Args.Contains("--delete-profile"), "Edge : désinstallation sans questions, données gardées", quiet.Args);
                Ok(!UninstallCommand.For(new Prog { Name = "WebView2", KeyName = "Microsoft EdgeWebView", Uninstall = edgeProg.Uninstall }, true).Args.Contains("--force-uninstall"), "WebView2 : jamais forcé");
                var msi = new Prog { Name = "Microsoft Edge", KeyName = "{4548FEBB-FD78-3DE7-8183-817A095E9DB7}", IsMsi = true, Uninstall = "MsiExec.exe /X{4548FEBB-FD78-3DE7-8183-817A095E9DB7}" };
                Ok(Blocker.IsEdge(msi) && Blocker.For(msi).Kind == BlockKind.Edge && Blocker.EdgeFolder(msi).EndsWith(@"\Microsoft\Edge\Application"), "Edge installé par MSI reconnu");
                Ok(!Blocker.IsEdge(new Prog { Name = "Microsoft Edge", KeyName = "Faux" }) && !Blocker.IsEdge(new Prog { Name = "Microsoft Edge WebView2 Runtime", KeyName = "{1}", IsMsi = true }), "un autre programme n'est pas Edge");
                quiet = UninstallCommand.For(msi, true); Ok(quiet.Quiet && quiet.Args.Contains("/passive") && !quiet.Args.Contains("--force"), "Edge par MSI : sans questions", quiet.Args);
                Blocker.Block(edge); Blocker.Block(edge);
                string tool = Value(ifeo + "msedge.exe", "Debugger") as string;
                Ok(tool != null && File.Exists(tool) && tool.StartsWith(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase), "Edge détourné vers un outil de System32", tool);
                Eq(Value(rule, stable), 0, "règle d'installation d'Edge");
                Ok(!KeyExists(ifeo + "msedgewebview2.exe"), "WebView2 intact");
                Ok(Blocker.List().Count == 1 && Blocker.List()[0].Kind == BlockKind.Edge, "Edge listé une fois");
                Blocker.Unblock(edge);
                Ok(!KeyExists(ifeo + "msedge.exe") && Value(rule, stable) == null && Blocker.List().Count == 0, "Edge débloqué, rien ne reste");

                // un réglage posé par quelqu'un d'autre n'est ni remplacé ni retiré
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(ifeo + "msedge.exe")) k.SetValue("Debugger", "autre.exe");
                Ok(Fails(delegate { Blocker.Block(edge); }).Length > 0, "réglage d'un autre outil : refus");
                Blocker.Unblock(edge);
                Eq(Value(ifeo + "msedge.exe", "Debugger"), "autre.exe", "réglage d'un autre outil : gardé");
                Registry.CurrentUser.DeleteSubKeyTree(ifeo + "msedge.exe");

                // programmes : par nom s'il est unique, sinon par chemin
                string dir = Make(Path.Combine(work, "Zorglub"), "Zorglub.exe", "Launcher.exe");
                Func<string, Prog> prog = exe => new Prog { Name = "Zorglub", KeyName = "Zorglub", Location = dir, Folder = dir, IconPath = Path.Combine(dir, exe) };
                BlockItem byName = Blocker.For(prog("Zorglub.exe")), byPath = Blocker.For(prog("Launcher.exe"));
                Ok(byName.Target == "Zorglub.exe" && byPath.Target == Path.Combine(dir, "Launcher.exe"), "nom unique ou chemin", byName.Target + " / " + byPath.Target);
                Ok(Blocker.For(new Prog { Name = "Truc", Location = dir, Folder = dir, IconPath = Path.Combine(Environment.SystemDirectory, "notepad.exe") }) == null, "jamais un exe de Windows");
                BlockItem second = new BlockItem { Name = "Autre jeu", Target = @"D:\Autre\Launcher.exe" };
                Blocker.Block(byName); Blocker.Block(byPath); Blocker.Block(second); Blocker.Block(second);
                Eq(Blocker.List().Count, 3, "trois blocages");
                Eq(Value(ifeo + "Launcher.exe", "UseFilter"), 1, "filtre par chemin");
                Ok(Value(ifeo + "Launcher.exe", "Debugger") == null, "les autres Launcher.exe restent libres");
                Blocker.Unblock(byPath);
                Ok(Blocker.List().Count == 2 && Equals(Value(ifeo + "Launcher.exe", "UseFilter"), 1), "l'autre chemin reste bloqué");
                Blocker.Unblock(second); Blocker.Unblock(byName);
                Ok(!KeyExists(ifeo + "Launcher.exe") && !KeyExists(ifeo + "Zorglub.exe"), "clés vides retirées");

                // Store
                BlockItem store = Blocker.For(new Prog { Name = "Solitaire", IsStore = true, StoreFamily = "Exemple.Solitaire_abc" });
                Blocker.Block(store); Ok(KeyExists(gone + "Exemple.Solitaire_abc") && Blocker.List().Single().Kind == BlockKind.Store, "appli du Store bloquée");
                Blocker.Unblock(store); Ok(!KeyExists(gone + "Exemple.Solitaire_abc"), "appli du Store débloquée");
                Registry.CurrentUser.CreateSubKey(gone + "Exemple.Solitaire_abc").Dispose(); Blocker.Block(store); Blocker.Unblock(store);
                Ok(!KeyExists(gone + "Exemple.Solitaire_abc") || Value(gone + "Exemple.Solitaire_abc", "ExileBlock") == null, "marque retirée");
                Ok(Blocker.For(new Prog { Name = "Sys", IsStore = true, StoreFamily = "x", IsProtected = true }) == null, "appli protégée : pas de blocage");

                Blocker.NoSuggestions = true; Ok(Blocker.NoSuggestions, "suggestions coupées"); Blocker.NoSuggestions = false; Ok(!Blocker.NoSuggestions, "suggestions remises");
            }
            finally { Blocker.TestRoot = ""; Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }

        static string Sha(byte[] b) { using (var h = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }

        // Fausses versions, faux réseau : aucun accès à Internet.
        static void Publishing()
        {
            foreach (string bad in new[] { "http://github.com/a", "https://github.com.evil.com/a", "https://evil.com/github.com", "https://user@github.com/a", "https://github.com:444/a", "file:///C:/a", "", "https://evilgithub.com/a", "https://evilgithubusercontent.com/a" }) Ok(!Updates.Allowed(bad), "adresse refusée " + bad);
            foreach (string good in new[] { "https://github.com/a", "https://api.github.com/a", "https://objects.githubusercontent.com/a", "https://release-assets.githubusercontent.com/a" }) Ok(Updates.Allowed(good), "adresse acceptée " + good);

            byte[] exe = File.ReadAllBytes(System.Reflection.Assembly.GetExecutingAssembly().Location);   // un vrai programme, qui annonce App.Version
            const string at = "https://github.com/Skyarz31/exile/releases/download/";
            Func<string, string, string, string> asset = (name, extra, url) => "{\"name\":\"" + name + "\",\"browser_download_url\":\"" + url + "\"" + extra + "}";
            string size = ",\"size\":" + exe.Length, digest = ",\"digest\":\"sha256:" + Sha(exe) + "\"";
            string json = "[" + string.Join(",", new[] {
                "{\"tag_name\":\"v" + App.Version + "\",\"body\":\"Bonjour\",\"published_at\":\"2026-12-22T10:00:00Z\",\"draft\":false,\"prerelease\":false,\"assets\":[" + asset("Exile.exe", size + digest, at + "v1/Exile.exe") + "," + asset("release-notes.json", "", at + "v1/release-notes.json") + "]}",
                "{\"tag_name\":\"v9.10.0\",\"body\":null,\"assets\":[" + asset("Exile.exe", size, at + "v9/Exile.exe") + "," + asset("SHA256SUMS.txt", "", at + "v9/SHA256SUMS.txt") + "]}",
                "{\"tag_name\":\"v9.9.0\",\"assets\":[" + asset("Exile.exe", size + digest, "https://evil.com/Exile.exe") + "]}",
                "{\"tag_name\":\"v10.0.0\",\"prerelease\":true,\"assets\":[]}", "{\"tag_name\":\"v11.0.0\",\"draft\":true}", "{\"tag_name\":\"nightly\"}" }) + "]";
            List<Release> list = Updates.Parse(json);
            Eq(string.Join(" ", list.Select(x => x.Version.ToString()).ToArray()), "9.10.0 9.9.0 " + App.Version, "versions stables triées");
            Ok(list[0].HasAsset && !list[1].HasAsset && list[2].HasAsset && list[2].Digest.Length == 64, "fichiers reconnus, adresse étrangère ignorée");
            Ok(Fails(delegate { Updates.Parse("{\"message\":\"Not Found\"}"); }).Length > 0 && Fails(delegate { Updates.Parse("<html>"); }).Length > 0, "réponse illisible signalée");

            string home = Make(Path.Combine(work, "maj")), target = Path.Combine(home, "Exile.exe"), tmp = target + ".download";
            CancellationToken no = CancellationToken.None;
            byte[] served = exe; string sums = Sha(exe) + "  Exile.exe\n";
            Updates.Fake = url => url.EndsWith("SHA256SUMS.txt") ? Encoding.UTF8.GetBytes(sums) : url.EndsWith(".json") ? Encoding.UTF8.GetBytes("{\"fr\":\"Salut\",\"de\":\"\"}") : served;
            try
            {
                Eq(Updates.Notes(list[2], "fr", no) + Updates.Notes(list[2], "de", no) + Updates.Notes(list[2], "en", no), "SalutBonjourBonjour", "notes par langue, sinon anglais");
                File.WriteAllText(target, "ancien");
                long seen = 0;
                string file = Updates.Download(list[2], target, n => seen = n, no);
                Ok(file == tmp && seen == exe.Length && File.ReadAllBytes(file).SequenceEqual(exe), "téléchargement vérifié");
                Updates.Install(file, target);
                Ok(File.ReadAllBytes(target).Length == exe.Length && File.ReadAllText(target + ".old") == "ancien" && !File.Exists(tmp), "remplacé, ancien gardé à côté");
                Updates.CleanupOld(target); Ok(!File.Exists(target + ".old") && File.Exists(target), "ancien retiré au démarrage suivant");
                Fails(delegate { Updates.Install(tmp, target); }); Ok(File.Exists(target), "remplacement raté : l'appli revient à sa place");
                Ok(Updates.CanReplace(target) && !Updates.CanReplace(Path.Combine(home, "nexiste", "Exile.exe")), "dossier modifiable ou non");

                Action<string, Release> refuse = delegate(string what, Release x) { string why = Fails(delegate { Updates.Download(x, target, null, no); }); Ok(why.Length > 0 && !File.Exists(tmp), "refus : " + what, why); };
                refuse("autre version annoncée", list[0]);
                Ok(Fails(delegate { Updates.Download(list[0], target, null, no); }).Contains(App.Version), "la somme de SHA256SUMS.txt est acceptée, la version non");
                sums = new string('0', 64) + "  Exile.exe\n"; refuse("somme de SHA256SUMS.txt différente", list[0]);
                sums = Sha(exe) + "  Autre.exe\n"; refuse("aucune somme pour ce fichier", list[0]);
                served = (byte[])exe.Clone(); served[served.Length / 2] ^= 1; refuse("un octet changé", list[2]);
                served = exe.Take(exe.Length - 1).ToArray(); refuse("fichier coupé", list[2]);
                served = exe.Concat(new byte[1]).ToArray(); refuse("fichier trop long", list[2]);
                served = Encoding.UTF8.GetBytes("bonjour"); refuse("pas un programme", new Release { Version = Updates.Current, AssetUrl = at + "x", Size = served.Length, Digest = Sha(served) });
                refuse("adresse étrangère", new Release { Version = Updates.Current, AssetUrl = "https://evil.com/x", Size = served.Length, Digest = Sha(served) });
                refuse("sans fichier", list[1]);
                var stop = new CancellationTokenSource(); stop.Cancel(); served = exe;
                Ok(Fails(delegate { Updates.Download(list[2], target, null, stop.Token); }).Length > 0 && !File.Exists(tmp), "annulation");
            }
            finally { Updates.Fake = null; }
            Ok(WhatsNew.Embedded("en").Length > 40 && WhatsNew.Embedded("fr").Length > 40 && WhatsNew.Embedded("fr") != WhatsNew.Embedded("en") && WhatsNew.Embedded("en") == WhatsNew.Embedded("ko"), "notes embarquées dans l'exe");
        }

        // ================================================================ petites fonctions
        static void Split(string raw, string exe, string args) { string e, r; UninstallCommand.Split(raw, out e, out r); Eq(e + "|" + r, exe + "|" + args, "Split " + raw); }

        static void Units()
        {
            // --- lignes de commande
            string sp = Make(Path.Combine(work, "Dossier avec espaces"), "unins000.exe") + "\\unins000.exe";
            Split("\"" + sp + "\" /SILENT", sp, "/SILENT");
            Split(sp + " /SILENT", sp, "/SILENT");
            Split(sp, sp, "");
            Split("MsiExec.exe /X{ABC}", "MsiExec.exe", "/X{ABC}");
            Split(@"C:\Pas La\un ins.exe /x", @"C:\Pas La\un ins.exe", "/x");
            Eq(UninstallCommand.For(new Prog { Uninstall = "MsiExec.exe /I{12345678-0000-0000-0000-000000000000}" }, false).Args, "/X{12345678-0000-0000-0000-000000000000}", "MSI /I devient /X");
            Ok(UninstallCommand.For(new Prog { Uninstall = "MsiExec.exe /X{1}" }, true).Args.Contains("/passive"), "MSI silencieux");
            Ok(UninstallCommand.For(new Prog { Uninstall = @"C:\nexiste\pas.exe" }, false).Missing, "désinstalleur absent");
            Ok(!UninstallCommand.For(new Prog { Uninstall = "MsiExec.exe /X{1}" }, false).Missing, "msiexec présent");
            Ok(UninstallCommand.For(new Prog { Uninstall = "" }, false).Missing, "commande vide");

            // --- chemins
            Ok(LeftoverScanner.Mentions("\"C:\\A\\Foo\\x.exe\" /s", @"C:\A\Foo"), "Mentions dedans");
            Ok(!LeftoverScanner.Mentions(@"C:\A\FooBar\x.exe", @"C:\A\Foo"), "Mentions voisin");
            foreach (string p in new[] { @"C:\", @"C:\Windows\System32", @"C:\Program Files", @"C:\Program Files\", @"C:\Program Files (x86)", @"C:\Users", @"D:\Games", @"C:\ProgramData", Local, Path.Combine(Local, "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), @"C:\Program Files\Common Files", "", @"C:\Program Files (x86)\Steam\steamapps\common" })
                Ok(LeftoverScanner.IsProtectedPath(p), "protégé " + p);
            Ok(!LeftoverScanner.IsProtectedPath(@"C:\Program Files\Exemple"), "non protégé");

            // --- fichiers : taille, liens, chemins longs
            string d = Make(Path.Combine(work, "size"), "a.bin", @"s\b.bin", @"s\t\c.bin");
            string target = Make(Path.Combine(work, "target"), "keep.bin");
            Cmd("mklink /J \"" + d + "\\link\" \"" + target + "\"");
            Ok(Fs.IsLink(d + "\\link"), "jonction reconnue");
            Eq(Disk.DirSize(d, CancellationToken.None), 3000L, "taille sans suivre les liens");
            var big = new List<Entry>();
            List<Entry> kids = Disk.Children(d, CancellationToken.None, big);
            Eq(kids.Sum(k => k.Size), 3000L, "analyse disque"); Eq(big.Count, 3, "plus gros fichiers");
            string deep = d; for (int i = 0; i < 12; i++) deep += "\\" + new string('x', 40);
            Cmd("mkdir \"\\\\?\\" + deep + "\" & echo abc> \"\\\\?\\" + deep + "\\f.txt\"");
            Ok(Disk.DirSize(d, CancellationToken.None) > 3000, "chemin long mesuré");
            File.SetAttributes(d + "\\a.bin", FileAttributes.ReadOnly);
            Fs.Delete(d);
            Ok(!Directory.Exists(d), "suppression (lecture seule, chemin long)");
            Ok(File.Exists(target + "\\keep.bin"), "la cible du lien est intacte");

            // --- jeux Epic
            string game = Make(Path.Combine(work, "Epic", "Jeu"), "run.exe").Replace("\\", "\\\\");
            string json = "{ \"DisplayName\": \"Jeu \\u00e9pique \\\"2\\\"\", \"InstallLocation\": \"" + game + "\", \"LaunchExecutable\": \"run.exe\", \"InstallSize\": 5000, \"AppName\": \"Jeu\", \"MainGameAppName\": \"\" }";
            Prog ep = Programs.EpicItem("x.item", json);
            Ok(ep != null && ep.Name == "Jeu épique \"2\"" && ep.SizeBytes == 5000 && ep.IconPath.EndsWith("run.exe"), "jeu Epic lu", ep == null ? "null" : ep.Name);
            Ok(Programs.EpicItem("x.item", json.Replace("\"MainGameAppName\": \"\"", "\"MainGameAppName\": \"Autre\"")) == null, "extension Epic ignorée");

            // --- textes : chaque clé existe dans les deux langues, chaque motif de reste a son texte
            foreach (string lang in new[] { "en", "fr" })
            {
                L.Apply(lang);
                foreach (ResKind k in Enum.GetValues(typeof(ResKind))) Ok(L.Get("k" + k) != "k" + k, "texte k" + k);
                foreach (string k in new[] { "srcMachine", "srcMachine32", "srcUser", "srcStore", "srcFolder", "srcEpic", "rInstallDir", "rMovedDir", "rTrace", "moveSystem", "moveLocked" }) Ok(L.Get(k) != k, "texte " + k);
            }
            L.Apply("en"); Eq(L.Size(1536), "1.5 KB", "taille en"); L.Apply("fr"); Eq(L.Size(1536), "1,5 Ko", "taille fr"); Eq(L.Size(0), "0 o", "zéro");

            // --- programmes imbriqués (Steam et ses jeux)
            string st = Make(Path.Combine(work, "Lanceur"), "l.exe", @"jeux\A\a.bin", @"jeux\B\b.bin");
            var launcher = new Prog { Name = "Lanceur", Location = st, Folder = st };
            var g1 = new Prog { Name = "A", Location = st + "\\jeux\\A", Folder = st + "\\jeux\\A" }; var g2 = new Prog { Name = "B", Location = st + "\\jeux\\B", Folder = st + "\\jeux\\B" };
            Programs.MeasureMissing(new List<Prog> { launcher, g1, g2 }, CancellationToken.None, delegate { });
            Eq(g1.SizeBytes, 1000L, "taille du jeu"); Eq(launcher.SizeBytes, 1000L, "lanceur sans ses jeux"); Eq(launcher.Contains.Count, 2, "programmes contenus");
            AppProfile prof = AppProfile.From(launcher, new[] { launcher, g1, g2 });
            Eq(prof.Location, "", "un dossier qui contient d'autres programmes n'est jamais proposé");

            // --- un jeu Steam ne doit jamais entraîner Steam
            var steam = new Prog { Name = "Steam", Folder = @"C:\Zz\Steam", Location = @"C:\Zz\Steam", KeyName = "Steam", Uninstall = @"C:\Zz\Steam\uninstall.exe" };
            var jeu = new Prog { Name = "Mon Jeu Rare", Folder = @"D:\Zz\common\Mon Jeu Rare", Location = @"D:\Zz\common\Mon Jeu Rare", KeyName = "Steam App 42", Uninstall = "\"C:\\Zz\\Steam\\steam.exe\" steam://uninstall/42", IconPath = @"C:\Zz\Steam\steam.exe" };
            prof = AppProfile.From(jeu, new[] { steam, jeu });
            Ok(!prof.NameKeys.Contains("steam") && prof.OtherNames.Contains("steam") && prof.OtherRoots.Contains(@"C:\Zz\Steam"), "un jeu Steam n'entraîne pas Steam");

            // --- même appli en version Store et classique : retirer l'une ne touche pas à l'autre
            var classic = new Prog { Name = "Zorglub", Folder = @"C:\Zz\Zorglub", KeyName = "Zorglub", IconPath = @"C:\Zz\Zorglub\uninstall.exe" };
            var store = new Prog { Name = "Zorglub", IsStore = true, StoreFamily = "Zorglub_abc", Location = @"C:\Zz\WindowsApps\Zorglub_abc", Folder = @"C:\Zz\WindowsApps\Zorglub_abc", SourceKey = "srcStore" };
            prof = AppProfile.From(store, new[] { classic, store });
            Ok(prof.NameKeys.Count == 0 && prof.OtherRoots.Contains(@"C:\Zz\Zorglub"), "version Store : la version classique est protégée");
            prof = AppProfile.From(classic, new[] { classic, store });
            Ok(prof.NameKeys.SetEquals(new[] { "zorglub" }) && prof.OtherRoots.Contains(@"C:\Zz\WindowsApps\Zorglub_abc"), "version classique : garde son nom, protège celle du Store");

            // --- réglages
            Settings.Load(); Settings.Set("theme", "vice"); Settings.Set("quiet", true); Settings.Load();
            Eq(Settings.Theme + Settings.Quiet, "viceTrue", "réglages relus");
        }

        // ================================================================ désinstallation complète d'un faux programme
        static void Flow()
        {
            string app = Make(Path.Combine(Local, "Programs", Id), "app.exe", @"data\x.bin"), data = Make(Path.Combine(Local, Id), "cache.bin");
            string near = Make(Path.Combine(Local, Id + "Autre"), "ne pas toucher.bin");
            string un = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Id, soft = @"Software\" + Id, run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            string bat = Path.Combine(work, "un ins.bat");
            string task = "\\" + Id + " é";
            QBatch left = null;
            try
            {
                // le désinstalleur lance un autre processus qui finit le travail plus tard, comme NSIS
                File.WriteAllText(Path.Combine(work, "later.bat"), "@ping -n 3 127.0.0.1 >nul\r\n@reg delete \"HKCU\\" + un + "\" /f >nul\r\n", Encoding.ASCII);
                File.WriteAllText(bat, "@start \"\" /b cmd /c \"" + Path.Combine(work, "later.bat") + "\"\r\n", Encoding.ASCII);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(un)) { k.SetValue("DisplayName", Id); k.SetValue("DisplayVersion", "1.2"); k.SetValue("UninstallString", bat); k.SetValue("InstallLocation", app); k.SetValue("InstallDate", "20260102"); }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(soft))
                {
                    k.SetValue("dw", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord); k.SetValue("bin", new byte[] { 1, 2, 255 }, RegistryValueKind.Binary);
                    k.SetValue("multi", new[] { "é", "b" }, RegistryValueKind.MultiString); k.SetValue("exp", "%TEMP%\\x", RegistryValueKind.ExpandString);
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(run)) k.SetValue(Id, "\"" + app + "\\app.exe\" -é");
                Cmd("schtasks /Create /TN \"" + task + "\" /SC ONCE /ST 00:00 /SD 01/01/2099 /TR \"" + app + "\\app.exe\" /F");
                bool hasTask = File.Exists(Environment.SystemDirectory + "\\Tasks" + task);

                List<Prog> all = Programs.Registry();
                Prog p = all.FirstOrDefault(x => x.Name == Id);
                Ok(p != null, "programme listé"); if (p == null) return;
                Eq(p.Folder, app, "dossier"); Eq(p.InstallDate, "2026-01-02", "date"); Ok(!p.FolderGuessed, "dossier déclaré");
                Ok(!Programs.Unregistered(all).Any(x => x.Location.StartsWith(app, StringComparison.OrdinalIgnoreCase)), "pas un orphelin");
                AppProfile prof = AppProfile.From(p, all);
                string o; var sw = Stopwatch.StartNew();
                Runner.Run(p, UninstallCommand.For(p, false), () => sw.ElapsedMilliseconds > 15000, out o);
                Ok(!Programs.EntryExists(p), "désinstalleur attendu jusqu'au bout (" + sw.ElapsedMilliseconds + " ms)");
                Ok(!LeftoverScanner.StillInstalled(prof, new List<Prog>()), "considéré comme désinstallé");

                List<Residue> res = LeftoverScanner.Scan(prof, CancellationToken.None);
                Func<string, Residue> at = path => res.FirstOrDefault(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                Ok(at(app) != null && at(app).Confidence == Conf.Safe, "reste : dossier");
                Ok(at(data) != null, "reste : données"); Ok(at("HKCU\\" + soft) != null, "reste : registre");
                Ok(res.Any(r => r.Kind == ResKind.RegValue && r.ValueName == Id), "reste : démarrage");
                bool readable = true;
                try { Directory.GetFiles(Environment.SystemDirectory + "\\Tasks"); } catch { readable = false; }
                if (hasTask && !readable) { Console.WriteLine("  (liste des tâches illisible sans droits administrateur : la tâche est ajoutée à la main)"); res.Add(new Residue { Kind = ResKind.Task, Path = task }); }
                else if (hasTask) Ok(res.Any(r => r.Kind == ResKind.Task && r.Path == task), "reste : tâche planifiée"); else Console.WriteLine("  (tâche planifiée non créée : refusé sans droits administrateur)");
                Ok(at(near) == null || at(near).Confidence != Conf.Safe, "voisin au nom proche jamais coché");
                res.RemoveAll(r => r.Path.Equals(near, StringComparison.OrdinalIgnoreCase));
                Ok(res.All(r => (r.Path + r.ValueName).IndexOf(Id, StringComparison.OrdinalIgnoreCase) >= 0), "rien d'étranger dans la liste", string.Join(", ", res.Where(r => (r.Path + r.ValueName).IndexOf(Id, StringComparison.OrdinalIgnoreCase) < 0).Select(r => r.Path).ToArray()));
                if (fails > 0) { foreach (Residue r in res) Console.WriteLine("    " + r.Kind + " " + r.Path + " " + r.ValueName + " " + r.Confidence); }
                res = res.Where(r => (r.Path + r.ValueName).IndexOf(Id, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

                // simulation : rien ne bouge
                CleanResult c = Cleaner.Run(res, Id, true, false, null);
                Ok(c.Simulated == res.Count && Directory.Exists(app) && KeyExists(soft) && Quarantine.List().Count == 0, "simulation sans effet");

                // fichier ouvert : erreur claire, le reste continue
                using (File.Open(data + "\\cache.bin", FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    c = Cleaner.Run(res.Where(r => r.Path == data).ToList(), Id, false, false, null);
                    Ok(c.Errors.Count == 1 && Directory.Exists(data) && Quarantine.List().Count == 0, "dossier verrouillé laissé en place, sans lot fantôme", string.Join(";", c.Errors.ToArray()));
                }

                // nettoyage, puis l'appli change de dossier, puis restauration
                c = Cleaner.Run(res, Id, false, false, null);
                Eq(c.Errors.Count, 0, "nettoyage sans erreur " + string.Join(";", c.Errors.ToArray()));
                Ok(!Directory.Exists(app) && !Directory.Exists(data) && !KeyExists(soft), "restes partis"); Ok(Directory.Exists(near), "voisin intact");
                string moved = Path.Combine(work, "data déplacé"); Directory.Move(Cleaner.DataDir, moved); Cleaner.DataDir = moved;
                QBatch b = Quarantine.List().Single(); left = b;
                Ok(!b.Missing && b.Size >= 3000 && b.Program == Id, "lot en quarantaine", b.Size);
                List<string> err = Quarantine.Restore(b);
                Eq(err.Count, 0, "restauration " + string.Join(";", err.ToArray()));
                Ok(File.Exists(app + "\\data\\x.bin") && File.Exists(data + "\\cache.bin"), "fichiers revenus");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(soft))
                    Ok(k != null && (int)k.GetValue("dw") == -1 && ((byte[])k.GetValue("bin"))[2] == 255 && ((string[])k.GetValue("multi"))[0] == "é" && (string)k.GetValue("exp", "", RegistryValueOptions.DoNotExpandEnvironmentNames) == "%TEMP%\\x", "registre revenu à l'identique");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(run)) Eq(k.GetValue(Id), "\"" + app + "\\app.exe\" -é", "démarrage revenu");
                if (hasTask) Ok(File.Exists(Environment.SystemDirectory + "\\Tasks" + task), "tâche revenue");
                Eq(Quarantine.List().Count, 0, "lot terminé");

                // démarrage : désactiver, réactiver
                StartItem s = Startup.List().FirstOrDefault(x => x.Name == Id && x.Kind != StartKind.Task);
                Ok(s != null && s.Enabled, "élément de démarrage listé");
                if (s != null)
                {
                    Startup.Set(s, false); Ok(!Startup.List().First(x => x.Name == Id && x.Kind != StartKind.Task).Enabled, "désactivé");
                    Startup.Set(s, true); Ok(Startup.List().First(x => x.Name == Id && x.Kind != StartKind.Task).Enabled, "réactivé");
                }

                // nettoyage puis vidage définitif
                c = Cleaner.Run(res, Id, false, false, null);
                b = Quarantine.List().Single(); left = b;
                string q = b.Lines.First(l => l.StartsWith("F|")).Split('|')[2];
                Ok(Fs.Exists(q), "en quarantaine");
                err = Quarantine.Purge(b, null);
                Ok(err.Count == 0 && !Fs.Exists(q) && !Directory.Exists(Path.GetDirectoryName(q)) && Quarantine.List().Count == 0, "quarantaine vidée");
                Ok(!Directory.Exists(app), "rien n'est revenu"); left = null;

                // suppression définitive : ne laisse aucun lot
                Make(app, "app.exe");
                c = Cleaner.Run(new List<Residue> { new Residue { Kind = ResKind.Folder, Path = app, Size = 1000 } }, Id, false, true, null);
                Ok(c.DeletedBytes == 1000 && !Directory.Exists(app) && Quarantine.List().Count == 0, "suppression définitive");
            }
            finally
            {
                if (left != null) Quarantine.Purge(left, null);
                foreach (string d in new[] { app, data, near }) try { Fs.Delete(d); } catch { }
                Registry.CurrentUser.DeleteSubKeyTree(un, false); Registry.CurrentUser.DeleteSubKeyTree(soft, false);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(run)) k.DeleteValue(Id, false);
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true)) if (k != null) k.DeleteValue(Id, false);
                Cmd("schtasks /Delete /TN \"" + task + "\" /F");
            }
        }

        // ================================================================ surveillance d'installation
        static void Watch()
        {
            string dir = Path.Combine(Local, Id + "Mystere"), key = @"Software\" + Id + "Mystere";
            try
            {
                var sw = Stopwatch.StartNew();
                Monitor.Start(); long t = sw.ElapsedMilliseconds;
                Ok(Monitor.Running, "surveillance en cours");
                Make(dir, "x.bin"); Registry.CurrentUser.CreateSubKey(key).Close();
                Trace tr = Monitor.Stop();
                Console.WriteLine("  relevé " + t + " ms, " + tr.Lines.Count + " nouveautés");
                Ok(tr.Lines.Any(l => l.StartsWith("D|") && l.EndsWith(dir, StringComparison.OrdinalIgnoreCase)), "dossier vu"); Ok(tr.Lines.Any(l => l.StartsWith("K|") && l.EndsWith(key, StringComparison.OrdinalIgnoreCase)), "clé vue");
                tr.Lines.RemoveAll(l => l.IndexOf(Id, StringComparison.OrdinalIgnoreCase) < 0);   // un autre programme a pu écrire entre-temps
                tr.Name = "Zorglub Studio";
                Monitor.Save(tr);
                Ok(!Monitor.Running && Monitor.List().Count == 1, "trace enregistrée");
                // une clé dont le nom contient "|" reste une seule clé, et une valeur du démarrage garde sa clé entière
                Eq(string.Join("~", Monitor.Fields(@"K|HKCU\Software\A|B".Replace("HKCU\\", "HKCU|"))), @"K~HKCU~Software\A|B", "trace : clé avec |");
                Eq(string.Join("~", Monitor.Fields(@"V|HKCU|SOFTWARE\X\Run|nom|é")), @"V~HKCU~SOFTWARE\X\Run~nom|é", "trace : valeur avec |");
                Ok(Monitor.Fields("garbage") == null && Monitor.Fields("V|HKCU|sans run") == null, "trace abîmée ignorée");
                // le nom du programme n'a aucun rapport avec ce dossier : seule la trace permet de le retrouver
                List<Residue> res = LeftoverScanner.Scan(AppProfile.FromName("Zorglub Studio", "", new List<Prog>()), CancellationToken.None);
                Ok(res.Any(r => r.Path.Equals(dir, StringComparison.OrdinalIgnoreCase)), "dossier retrouvé grâce à la trace"); Ok(res.Any(r => r.SubPath.Equals(key, StringComparison.OrdinalIgnoreCase)), "clé retrouvée grâce à la trace");
                Monitor.Delete(Monitor.List()[0]); Eq(Monitor.List().Count, 0, "trace oubliée");
            }
            finally { try { Fs.Delete(dir); } catch { } Registry.CurrentUser.DeleteSubKeyTree(key, false); }
        }

        // ================================================================ déplacement d'un disque à l'autre et retour
        static void Move()
        {
            string src = Make(Path.Combine(work, "Programme"), "p.exe", @"sous dossier\é.bin"), warn;
            Directory.CreateDirectory(src + "\\vide");
            string other = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && !Mover.SameVolume(d.Name, work)).Select(d => d.Name).FirstOrDefault();
            var dests = new List<string> { Path.Combine(work, "Ailleurs", "Programme") };
            string away = other == null ? null : Path.Combine(other, Id);
            if (away != null) dests.Add(Path.Combine(away, "Programme")); else Console.WriteLine("  (un seul disque : déplacement entre disques non testé)");
            try
            {
                foreach (string dst in dests)
                {
                    Eq(Mover.CanMove(src), null, "déplaçable"); Eq(Mover.CheckDestination(src, dst), null, "destination");
                    Eq(Mover.Move(src, dst, null, out warn), null, "déplacement " + dst); Eq(warn, null, "sans avertissement");
                    Ok(Fs.IsLink(src) && File.Exists(src + "\\p.exe") && File.Exists(dst + "\\sous dossier\\é.bin") && Directory.Exists(dst + "\\vide"), "lien et fichiers");
                    Ok(Mover.IsMoved(src) && Mover.CanMove(src) != null, "reconnu comme déplacé");
                    Eq(Mover.MoveBack(src, null, out warn), null, "retour"); Eq(warn, null, "retour sans avertissement");
                    Ok(!Fs.IsLink(src) && File.Exists(src + "\\sous dossier\\é.bin") && Directory.Exists(src + "\\vide") && !Directory.Exists(dst), "revenu à l'identique");
                    // programme ouvert : rien ne doit changer
                    using (File.Open(src + "\\p.exe", FileMode.Open, FileAccess.Read, FileShare.Read))
                        Ok(Mover.Move(src, dst, null, out warn) != null && !Fs.IsLink(src) && File.Exists(src + "\\p.exe") && !Directory.Exists(dst), "programme ouvert : rien ne change");
                }
                Ok(Mover.CheckDestination(src, src + "\\dedans") != null, "refus : dans lui-même");
                Ok(Mover.CanMove(@"C:\Windows\System32") != null && Mover.CanMove(@"C:\Program Files") != null, "refus : système");
            }
            finally { if (away != null) try { Fs.Delete(away); } catch { } }

            // annulation pendant la copie : rien n'a bougé, la copie partielle est retirée
            string to = Path.Combine(work, "Annulé");
            var cts = new CancellationTokenSource(); cts.Cancel();
            if (away != null)
            {
                string far = Path.Combine(other, Id + "b", "Programme");
                try
                {
                    Eq(Mover.Move(src, far, null, out warn, cts.Token), L.Get("moveCancelled"), "déplacement annulé");
                    Ok(!Fs.IsLink(src) && File.Exists(src + "\\p.exe") && !Directory.Exists(far), "annulé : l'original n'a pas bougé");
                }
                finally { try { Fs.Delete(Path.Combine(other, Id + "b")); } catch { } }
            }
            // une copie de même taille mais au contenu différent est refusée
            File.WriteAllBytes(to + "1", new byte[3000000]); var bytes = new byte[3000000]; File.WriteAllBytes(to + "2", bytes);
            Ok(Mover.SameContent(to + "1", to + "2", 3000000), "contenus identiques");
            bytes[2999999] = 1; File.WriteAllBytes(to + "2", bytes);
            Ok(!Mover.SameContent(to + "1", to + "2", 3000000), "contenus différents, même taille");
        }

        // ================================================================ ce qui ne doit jamais être coché
        static readonly string UnRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
        static Prog Entry(string key, string name, string version, string folder, string publisher = "")
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UnRoot + key)) { k.SetValue("DisplayName", name); k.SetValue("DisplayVersion", version); k.SetValue("Publisher", publisher); k.SetValue("UninstallString", @"C:\nexiste\pas.exe"); if (folder != null) k.SetValue("InstallLocation", folder); }
            return new Prog { Name = name, Version = version, Publisher = publisher, KeyName = key, Hive = RegistryHive.CurrentUser, View = RegistryView.Default, Folder = folder ?? "", Location = folder ?? "" };
        }
        static List<Residue> Left(Prog p, params Prog[] live) { return LeftoverScanner.Scan(AppProfile.From(p, live), CancellationToken.None); }
        static string Ticked(List<Residue> l) { return string.Join(" ; ", l.Where(r => r.Selected).Select(r => r.Path + (r.ValueName.Length > 0 ? " [" + r.ValueName + "]" : "")).ToArray()); }

        static void Safety()
        {
            string programs = Path.Combine(Local, "Programs");
            var made = new List<string>();
            Func<string, string> app = n => { string d = Make(Path.Combine(programs, n), "app.exe"); made.Add(d); return d; };
            string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            try
            {
                // un lot de deux versions, la seconde annulée dans son désinstalleur : elle est encore installée, rien d'elle n'est coché
                string a1 = app(Id + "Old"), b1 = app(Id);
                Prog v1 = Entry(Id + "_1", Id + " 1.0.0", "1.0.0", a1), v2 = Entry(Id + "_2", Id + " 2.0.0", "2.0.0", b1);
                Registry.CurrentUser.DeleteSubKeyTree(UnRoot + Id + "_1");
                List<Residue> l = Left(v1, v2);
                Ok(l.Any(r => r.Path == a1 && r.Selected), "lot : le dossier de la version retirée est proposé");
                Ok(!l.Any(r => r.Path == b1 || r.SubPath.EndsWith(Id + "_2")), "lot : la version encore installée n'est pas proposée", Ticked(l));

                // deux entrées au même nom exact, dans deux dossiers
                string c1 = app(Id + "N 41"), c2 = app(Id + "N 42"), shared = Make(Path.Combine(Local, Id + "N"), "réglages.bin"); made.Add(shared);
                Prog n1 = Entry(Id + "N1", Id + "N", "4.1", c1), n2 = Entry(Id + "N2", Id + "N", "4.2", c2);
                Ok(LeftoverScanner.StillInstalled(AppProfile.From(n1, new[] { n1, n2 }), new List<Prog>()), "même nom : encore installé tant que SA clé existe");
                Registry.CurrentUser.DeleteSubKeyTree(UnRoot + Id + "N1");
                Ok(!LeftoverScanner.StillInstalled(AppProfile.From(n1, new[] { n2 }), new List<Prog>()), "même nom : désinstallé dès que SA clé a disparu");
                l = Left(n1, n2);
                Ok(l.Any(r => r.Path == c1 && r.Selected), "même nom : son dossier est proposé");
                Ok(!l.Any(r => r.Path == c2 || r.SubPath.EndsWith(Id + "N2")), "même nom : ni le dossier ni la clé de l'autre", Ticked(l));
                Ok(!l.Any(r => r.Path == shared && r.Selected), "même nom : les réglages communs ne sont pas cochés", Ticked(l));

                // même nom, dossier de l'autre inconnu : rien n'est coché
                string e1 = app(Id + "U"); Prog u1 = Entry(Id + "U1", Id + "U", "1", e1), u2 = Entry(Id + "U2", Id + "U", "2", null);
                Registry.CurrentUser.DeleteSubKeyTree(UnRoot + Id + "U1");
                l = Left(u1, u2);
                Ok(l.Any(r => r.Path == e1 && !r.Selected && r.Note.Length > 0), "même nom, dossier inconnu : montré, pas coché", Ticked(l));

                // programme nommé comme son éditeur, qui a un autre programme installé
                string pub = Path.Combine(Local, Id + "P"); Make(pub, @"Autre Outil\données.bin", @"" + Id + @"P\cache.bin"); made.Add(pub);
                Prog p1 = Entry(Id + "P1", Id + "P", "1", app(Id + "P"), Id + "P"), p2 = Entry(Id + "P2", "Autre Outil", "1", null, Id + "P");
                Registry.CurrentUser.CreateSubKey(@"Software\" + Id + @"P\Autre Outil").Close();
                Registry.CurrentUser.DeleteSubKeyTree(UnRoot + Id + "P1");
                l = Left(p1, p2);
                Ok(!l.Any(r => r.Path == pub || r.SubPath.Equals(@"Software\" + Id + "P", StringComparison.OrdinalIgnoreCase)), "éditeur commun : jamais le dossier ni la clé entiers", Ticked(l));
                Ok(!l.Any(r => r.Path.IndexOf("Autre Outil", StringComparison.OrdinalIgnoreCase) >= 0), "éditeur commun : rien de l'autre programme");
                l = Left(p1);
                Ok(l.Any(r => r.Path == pub), "éditeur seul : son dossier est proposé");

                // dossier déclaré sans rapport avec le programme : montré avec son contenu, jamais coché, et ce qui y pointe non plus
                string odd = Make(Path.Combine(Path.GetDirectoryName(work), "Mes jeux " + Id.Substring(12)), "photos.bin", @"Autre jeu\x.exe"); made.Add(odd);   // hors du dossier de travail, qui porte le nom du test
                Prog o1 = Entry(Id + "O", "Zorglub Rare", "1", odd);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(run)) k.SetValue(Id + "Qq", "\"" + odd + "\\x.exe\"");
                l = Left(o1);
                Residue d = l.FirstOrDefault(r => r.Path == odd);
                Ok(d != null && !d.Selected && d.Reason == "rOddDir" && d.Note.Contains("photos.bin"), "dossier sans rapport : contenu montré, pas coché", d == null ? "absent" : d.Reason + " " + d.Note);
                Ok(l.Any(r => r.ValueName == Id + "Qq" && !r.Selected), "ce qui pointe vers lui n'est pas coché non plus", Ticked(l));

                // commande de désinstallation mal formée : la liste se lit quand même en entier
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UnRoot + Id + "M")) { k.SetValue("DisplayName", Id + "Mal"); k.SetValue("UninstallString", "C:\\Apps\\\"unins000.exe\" /x"); k.SetValue("DisplayIcon", "\"<>|?*\",0"); }
                List<Prog> all = Programs.Registry();
                Ok(all.Count > 5 && all.Any(x => x.KeyName == Id + "M"), "entrée mal formée : liste complète", all.Count);
                Ok(all.Any(x => x.KeyName == Id + "O" && x.Broken) && all.Any(x => x.KeyName == Id + "N2" && x.Broken), "désinstalleur absent : entrée cassée");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UnRoot + Id + "G")) { k.SetValue("DisplayName", Id + "Ghost"); k.SetValue("UninstallString", @"C:\nexiste\pas\u.exe"); k.SetValue("EstimatedSize", 2771170, RegistryValueKind.DWord); }
                Eq(Programs.Registry().First(x => x.KeyName == Id + "G").Shown, 0L, "taille fantôme non comptée");

                // désinstalleurs silencieux et scripts
                string inno = Make(Path.Combine(work, "inno"), "unins000.exe", "unins000.dat") + "\\unins000.exe", nsis = Path.Combine(work, "uninst.exe"), plain = Path.Combine(work, "autre.exe");
                File.WriteAllText(nsis, "MZ....NullsoftInst...."); File.WriteAllText(plain, "MZ rien de connu");
                Ok(UninstallCommand.For(new Prog { Uninstall = "\"" + inno + "\"" }, true).Args.Contains("/VERYSILENT"), "Inno silencieux"); Eq(UninstallCommand.For(new Prog { Uninstall = "\"" + nsis + "\"" }, true).Args, "/S", "NSIS silencieux");
                Ok(!UninstallCommand.For(new Prog { Uninstall = "\"" + plain + "\"" }, true).Quiet, "inconnu : pas d'option inventée"); Eq(UninstallCommand.For(new Prog { Uninstall = "\"" + inno + "\"" }, false).Args, "", "pas silencieux si non demandé");
                string vbs = Path.Combine(work, "u.vbs"), text; File.WriteAllText(vbs, "CreateObject(\"Scripting.FileSystemObject\").CreateTextFile(\"" + vbs + ".ok\").Close");
                Runner.Run(v1, UninstallCommand.For(new Prog { Uninstall = vbs }, false), () => true, out text);
                for (int i = 0; i < 50 && !File.Exists(vbs + ".ok"); i++) Thread.Sleep(100);
                Ok(File.Exists(vbs + ".ok"), "désinstalleur .vbs lancé");

                // outils de Windows trouvés par leur chemin complet, jamais à côté de l'appli
                Ok(Sys.Find("reg.exe").StartsWith(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase) && Sys.Find(Id + ".exe") == null, "outils de Windows");

                // caches : seul ce qui est vieux part, un dossier vivant reste entier
                string cache = Make(Path.Combine(work, "cache"), "vieux.bin", "neuf.bin", @"mort\a.bin", @"vivant\a.bin", @"vivant\b.bin", @"ouvert\a.bin");
                DateTime old = DateTime.UtcNow.AddDays(-30);
                foreach (string f in new[] { "vieux.bin", @"mort\a.bin", @"vivant\a.bin", @"ouvert\a.bin" }) { File.SetCreationTimeUtc(cache + "\\" + f, old); File.SetLastWriteTimeUtc(cache + "\\" + f, old); }
                foreach (string f in new[] { "mort", "vivant", "ouvert" }) { Directory.SetCreationTimeUtc(cache + "\\" + f, old); Directory.SetLastWriteTimeUtc(cache + "\\" + f, old); }
                Cmd("mklink /J \"" + cache + "\\lien\" \"" + b1 + "\"");
                var g = new CacheGroup { Id = "test", Whole = true, Roots = new List<string> { cache } };
                Caches.Measure(g, 7, CancellationToken.None);
                Eq(g.Size + "/" + g.Old, "6000/3000", "cache mesuré"); int busy; long freed;
                using (File.Open(cache + "\\ouvert\\a.bin", FileMode.Open, FileAccess.Read, FileShare.Read)) freed = Caches.Clean(g, 7, CancellationToken.None, null, out busy);
                Eq(freed + "/" + busy, "2000/1", "cache nettoyé, fichier ouvert laissé");
                Ok(!File.Exists(cache + "\\vieux.bin") && !Directory.Exists(cache + "\\mort") && File.Exists(cache + "\\neuf.bin") && File.Exists(cache + "\\vivant\\a.bin") && File.Exists(cache + "\\ouvert\\a.bin") && File.Exists(b1 + "\\app.exe"), "le récent, l'ouvert et la cible des liens restent");

                // page Espace disque : ce qui est à Windows ou à un programme installé ne se met pas en quarantaine
                Prog owner; var known = new List<Prog> { v2 };
                foreach (string s in new[] { @"C:\Windows\Temp", @"C:\pagefile.sys", @"C:\ProgramData\Microsoft\x", @"C:\$Recycle.Bin", @"C:\Program Files", Local })
                    Ok(MainWindow.WhyKeep(s, known, out owner) != null && owner == null, "refusé : " + s);
                Ok(MainWindow.WhyKeep(b1 + "\\app.exe", known, out owner) != null && owner == v2, "refusé : fichier d'un programme installé"); Ok(MainWindow.WhyKeep(programs, known, out owner) != null, "refusé : dossier qui en contient un");
                Eq(MainWindow.WhyKeep(a1, known, out owner), null, "accepté : dossier libre");
            }
            finally
            {
                foreach (string x in made) try { Fs.Delete(x); } catch { }
                foreach (string root in new[] { "Software", UnRoot.TrimEnd('\\') }) using (RegistryKey k = Registry.CurrentUser.OpenSubKey(root, true)) foreach (string s in k.GetSubKeyNames().Where(x => x.StartsWith(Id))) k.DeleteSubKeyTree(s, false);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(run)) k.DeleteValue(Id + "Qq", false);
            }
        }

        // ================================================================ quarantaine : listes abîmées, disque débranché, appli déplacée
        static CleanResult Clean(string path, string name) { return Cleaner.Run(new List<Residue> { new Residue { Kind = ResKind.Folder, Path = path, Size = 1000 } }, name, false, false, null); }

        static void Batches()
        {
            Cleaner.QuarantineName = Id + "Q";   // jamais la vraie quarantaine, même en cherchant sur les disques
            Cleaner.ScanDrives = true;
            string vol = Path.GetPathRoot(work), root = Path.Combine(vol, Cleaner.QuarantineName), drive = null;
            try
            {
                // noms difficiles, dont une variable d'environnement
                foreach (string n in new[] { "a & b 100% %TEMP%", "l'été d'Éric (x) [1];,=+!^", "emoji 🎮" })
                {
                    string d = Make(Path.Combine(work, "noms", n), "f ü.bin");
                    CleanResult c = Clean(d, "nom | \"q\"\r\nligne"); Eq(c.Errors.Count, 0, "quarantaine de " + n + string.Join(";", c.Errors.ToArray()));
                    QBatch b = Quarantine.List().Single();
                    string list = string.Join(" // ", b.Lines.Concat(b.Unknown.Select(u => "?" + u)).ToArray()); List<string> err = Quarantine.Restore(b);
                    Ok(b.Unknown.Count == 0 && err.Count == 0 && File.Exists(d + "\\f ü.bin"), "revenu : " + n, string.Join(";", err.ToArray()) + " | " + list);
                }

                // l'appli est déplacée sans Exile-Data : le lot est retrouvé sur le disque et se remet en place
                string lost = Make(Path.Combine(work, "perdu"), "a.bin"); Clean(lost, "Perdu");
                string first = Cleaner.DataDir; Cleaner.DataDir = Path.Combine(work, "data2");
                List<QBatch> seen = Quarantine.List();
                Ok(seen.Count == 1 && seen[0].Program == "Perdu" && !seen[0].Missing, "lot retrouvé sans Exile-Data");
                if (seen.Count == 1) Eq(Quarantine.Restore(seen[0]).Count, 0, "remis en place sans Exile-Data");
                Ok(File.Exists(lost + "\\a.bin") && !Directory.Exists(root), "dossier de quarantaine retiré une fois vide");
                Cleaner.DataDir = first; foreach (QBatch b in Quarantine.List()) Quarantine.Purge(b, null);

                // ligne illisible : le lot s'affiche, ce qui est lisible se remet, le reste est gardé et signalé
                string half = Make(Path.Combine(work, "moitié"), "a.bin"); Clean(half, "Moitié");
                QBatch m = Quarantine.List().Single();
                File.AppendAllText(Path.Combine(m.Dir, "manifest.txt"), "n'importe quoi\r\nF|x\r\n", Encoding.UTF8);
                m = Quarantine.List().Single();
                Eq(m.Lines.Count + "/" + m.Unknown.Count, "1/2", "lignes illisibles comptées");
                Eq(Quarantine.Restore(m).Count, 1, "lignes illisibles signalées"); Ok(File.Exists(half + "\\a.bin"), "le reste est remis");
                foreach (QBatch b in Quarantine.List()) Quarantine.Purge(b, null);
                Eq(Quarantine.List().Count, 0, "lot abîmé vidé");

                // ligne coupée juste après la racine : elle désignerait tous les lots, elle ne doit rien effacer
                string keep = Make(Path.Combine(work, "précieux"), "a.bin"); Clean(keep, "Précieux");
                string bad = Path.Combine(Cleaner.BatchesDir, "20260101-000000"); Directory.CreateDirectory(bad);
                foreach (string cut in new[] { root + "\\", root, root + "\\20260101-000000\\", root + "\\20260101-000000\\..\\" })
                {
                    File.WriteAllText(bad + "\\manifest.txt", "#coupé|2026-01-01\r\nF|C:\\x|" + cut + "\r\n", Encoding.UTF8);
                    Ok(Quarantine.Purge(Quarantine.List().Single(b => b.Program == "coupé"), null).Count > 0, "ligne coupée refusée : " + cut.Substring(root.Length));
                }
                Fs.Delete(bad);
                QBatch good = Quarantine.List().Single();
                Ok(!good.Missing && Quarantine.Restore(good).Count == 0 && File.Exists(keep + "\\a.bin"), "l'autre lot est intact");

                // dossier derrière un lien vers un autre disque : la quarantaine va sur le vrai disque
                string other = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && !Mover.SameVolume(d.Name, work)).Select(d => d.Name).FirstOrDefault();
                if (other != null)
                {
                    string real = Path.Combine(other, Id + "J"), link = Path.Combine(work, "lien");
                    try
                    {
                        Make(real, @"app\x.bin"); Fs.CreateJunction(link, real);
                        CleanResult c = Clean(link + "\\app", "Jonction");
                        QBatch b = Quarantine.List().SingleOrDefault();
                        Ok(c.Errors.Count == 0 && b != null && b.Lines[0].Contains("|" + other + Cleaner.QuarantineName), "quarantaine sur le vrai disque", string.Join(";", c.Errors.ToArray()));
                        if (b != null) Ok(Quarantine.Restore(b).Count == 0 && File.Exists(real + "\\app\\x.bin"), "remis à travers le lien");
                    }
                    finally { try { Directory.Delete(link); } catch { } try { Fs.Delete(real); } catch { } }
                }

                // fichier utilisé, que Windows n'amènera qu'au prochain démarrage (attente simulée)
                {
                    string id = "20260103-000000", bd = Make(Path.Combine(Cleaner.BatchesDir, id)), qdir = Path.Combine(root, id), q = qdir + "\\1_app", orig = Make(Path.Combine(work, "utilisé"), "a.bin");
                    Directory.CreateDirectory(qdir);
                    File.WriteAllText(bd + "\\manifest.txt", "#Utilisé|2026-01-03 00:00:00\r\nF|" + orig + "|" + q + "|1000\r\n", Encoding.UTF8);
                    Func<string[]> real = Fs.AtRestartList;
                    try
                    {
                        Fs.AtRestartList = () => new[] { @"\??\" + orig, @"!\??\" + q.ToUpperInvariant(), @"\??\C:\autre", "" };
                        QBatch b = Quarantine.List().Single();
                        Ok(b.Waiting && !b.Missing, "attente du redémarrage reconnue");
                        Eq(Quarantine.Purge(b, null).Count, 1, "vider avant le redémarrage : refusé"); Eq(Quarantine.Restore(b).Count, 1, "remettre avant le redémarrage : refusé");
                        Ok(Quarantine.List().Count == 1 && Directory.Exists(qdir) && File.Exists(orig + "\\a.bin"), "avant le redémarrage : lot, dossier d'arrivée et original gardés");
                        Fs.AtRestartList = () => null; Directory.Move(orig, q);   // Windows a redémarré
                        b = Quarantine.List().Single(); Ok(!b.Waiting && !b.Missing && b.Size == 1000, "après le redémarrage : lot normal");
                        Ok(Quarantine.Purge(b, null).Count == 0 && !Directory.Exists(qdir) && Quarantine.List().Count == 0, "après le redémarrage : se vide");
                    }
                    finally { Fs.AtRestartList = real; }
                }

                // disque débranché (simulé par un disque virtuel qu'on retire)
                drive = Enumerable.Range('M', 11).Select(i => (char)i + ":").FirstOrDefault(x => !DriveInfo.GetDrives().Any(d => d.Name.StartsWith(x, StringComparison.OrdinalIgnoreCase)));
                string disk = Make(Path.Combine(work, "disque"), "marque.txt");
                Cmd("subst " + drive + " \"" + disk + "\"");
                if (!File.Exists(drive + "\\marque.txt")) Console.WriteLine("  (disque virtuel refusé : débranchement non testé)");
                else
                {
                    // liste écrite à la main : un disque virtuel est vu, avec raison, comme un dossier de C:
                    string id = "20260102-000000", bd = Path.Combine(Cleaner.BatchesDir, id), q = "\\" + Cleaner.QuarantineName + "\\" + id + "\\1_app";
                    Make(disk + q, "gros.bin"); Directory.CreateDirectory(bd);
                    File.WriteAllText(bd + "\\manifest.txt", "#Débranché|2026-01-02 00:00:00\r\nF|" + drive + "\\app|" + drive + q + "|1000\r\n", Encoding.UTF8);
                    Ok(Quarantine.List().Single().Offline.Length == 0, "disque branché");
                    Cmd("subst " + drive + " /D");
                    QBatch b = Quarantine.List().Single();
                    Ok(b.Offline == drive && !b.Missing && b.Size == 1000, "disque débranché reconnu", b.Offline);
                    Ok(Quarantine.Purge(b, null).Count > 0 && Quarantine.List().Count == 1 && File.Exists(disk + q + "\\gros.bin"), "vider sans le disque : refusé, le lot reste connu");
                    Ok(Quarantine.Restore(Quarantine.List().Single()).Count > 0 && Quarantine.List().Count == 1, "remettre sans le disque : refusé, le lot reste connu");
                    Cmd("subst " + drive + " \"" + disk + "\"");
                    Eq(Quarantine.Purge(Quarantine.List().Single(), null).Count, 0, "rebranché : se vide"); Ok(!Directory.Exists(disk + q) && Quarantine.List().Count == 0, "rebranché : vidé pour de bon");
                }
            }
            finally
            {
                try { foreach (QBatch b in Quarantine.List()) Quarantine.Purge(b, null); } catch { }
                if (drive != null) Cmd("subst " + drive + " /D");
                foreach (DriveInfo d in DriveInfo.GetDrives()) try { string q = Path.Combine(d.Name, Id + "Q"); if (Directory.Exists(q)) Fs.Delete(q); } catch { }
            }
        }
    }
}
