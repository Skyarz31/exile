// Tests - photographie chaque page et chaque fenêtre, dans chaque thème, sans droits administrateur et sans rien modifier.
// Les réglages et la quarantaine sont redirigés vers un dossier temporaire ; la quarantaine montrée est fabriquée.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Exile
{
    static class Screens
    {
        static string outDir;
        static int errors;

        static void Pump(int ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); f.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(f);
        }

        static void Shot(FrameworkElement w, string name)
        {
            w.UpdateLayout();
            var r = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            r.Render(w);
            var e = new PngBitmapEncoder();
            e.Frames.Add(BitmapFrame.Create(r));
            using (FileStream s = File.Create(Path.Combine(outDir, name + ".png"))) e.Save(s);
            Console.WriteLine("shot " + name + " " + (int)w.ActualWidth + "x" + (int)w.ActualHeight);
        }

        static IEnumerable<T> All<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(d, i);
                if (c is T) yield return (T)c;
                foreach (T x in All<T>(c)) yield return x;
            }
        }
        static void Press(DependencyObject d, string segment)
        {
            RadioButton b = All<RadioButton>(d).First(x => (x.Content as string) == segment);
            b.IsChecked = true; b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

        // Ouvre une fenêtre modale, la photographie puis la ferme (sans jamais cliquer sur un bouton d'action).
        static void Modal(string name, Action open)
        {
            var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(500) };
            t.Tick += delegate
            {
                t.Stop();
                Window d = Application.Current.Windows.Cast<Window>().LastOrDefault(x => x != Application.Current.MainWindow && x.IsVisible);
                if (d == null) { Console.WriteLine("FAIL no dialog " + name); errors++; return; }
                Shot(d, name);
                d.Close();
            };
            t.Start();
            open();
        }

        [STAThread]
        static int Main(string[] a)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            outDir = a[0];
            Directory.CreateDirectory(outDir);
            string tmp = Path.Combine(outDir, "data");
            Directory.CreateDirectory(tmp);
            Cleaner.DataDir = tmp;
            Settings.FilePath = Path.Combine(tmp, "settings.ini");
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());   // comme dans un vrai clic
            File.Delete(Settings.FilePath);   // sinon l'échelle de la fois précédente resterait
            Settings.Load();
            Settings.Set("language", "fr"); Settings.Set("theme", "dark");
            Application app = App.Create();
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e) { errors++; e.Handled = true; Console.WriteLine("EXCEPTION " + e.Exception); };
            var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, Width = 1320, Height = 820, ShowActivated = false, ShowInTaskbar = false };
            app.MainWindow = w;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            w.Show();
            while (w.All.Count == 0) Pump(50);
            Console.WriteLine("list visible after " + clock.ElapsedMilliseconds + " ms, " + w.All.Count);
            while (w.Loading) Pump(100);
            Console.WriteLine("store loaded after " + clock.ElapsedMilliseconds + " ms, " + w.All.Count);
            while (w.All.Any(p => p.SizePending) && clock.ElapsedMilliseconds < int.Parse(a[2])) Pump(200);
            Console.WriteLine("sizes still pending: " + w.All.Count(p => p.SizePending) + " after " + clock.ElapsedMilliseconds + " ms");

            if (a[1] == "langs") { Languages(w); Console.WriteLine("errors: " + errors); return errors; }
            string[] themes = { a[1] };   // un thème par processus : ils tournent en parallèle
            foreach (string t in themes)
            {
                Settings.Set("theme", t); Skin.Apply(Skin.For(t)); Settings.Set("want", t == "light" ? "100" : t == "vice" ? "60" : "200");
                string lang = t == "light" ? "en" : "fr";
                if (L.Lang != lang) { L.Apply(lang); Settings.Set("language", lang); w.Build(); }
                w.Go("programs");
                Prog pick = w.All.Where(p => !p.IsStore && !p.IsFolder && Mover.FolderOf(p) != null && p.SizeBytes > 0).OrderByDescending(p => p.SizeBytes).First();
                w.Get<ProgramsPage>().Select(pick);
                Pump(900); Shot(w, t + "-1-programs");
                foreach (string id in new[] { "startup", "monitor", "settings" }) { w.Go(id); Pump(id == "startup" ? 2500 : 400); Shot(w, t + "-" + id); }
                w.Go("startup"); Press(w, L.T("Services", "Services")); Pump(1500); Shot(w, t + "-startup-services");
                Fake();
                w.Go("cleanup"); Pump(500); Shot(w, t + "-cleanup");
                w.Go("programs"); Pump(300); Shot(w, t + "-1b-programs-quarantine");
                w.Go("programs"); List<Prog> two = w.All.Where(p => !p.IsStore && !p.IsFolder && p.SizeBytes > 0).OrderByDescending(p => p.SizeBytes).Skip(1).Take(3).ToList();
                w.Get<ProgramsPage>().Tick(two); All<TextBox>(w).First().Text = two[0].Name; Pump(400); Shot(w, t + "-1c-ticked-hidden"); All<TextBox>(w).First().Text = "";
                if (w.All.Any(p => p.Broken)) { w.Get<ProgramsPage>().Select(w.All.First(p => p.Broken)); Press(w, L.T("Broken", "Cassés")); Pump(400); Shot(w, t + "-1d-broken"); w.Get<ProgramsPage>().Select(pick); }
                Prog svc = w.All.FirstOrDefault(p => p.Service.Length > 0); if (svc != null && t == "dark") { w.Get<ProgramsPage>().Select(svc); Pump(400); Shot(w, t + "-1e-service"); w.Get<ProgramsPage>().Select(pick); }
                w.Go("disk"); Press(w, L.T("Make room", "Faire de la place")); for (int i = 0; i < 150 && w.Get<DiskPage>().Busy; i++) Pump(200); Pump(300); Shot(w, t + "-room"); Press(w, L.T("Folders", "Dossiers"));
                w.Get<DiskPage>().Scan(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), false);
                Pump(200); Shot(w, t + "-disk-busy"); for (int i = 0; i < 100 && w.Get<DiskPage>().Busy; i++) Pump(200); Pump(200); Shot(w, t + "-disk");
                w.Begin("Déplacement de Test. 12,4 Go sur 60 Go", "J'ai fini, continuer", delegate { }); Pump(100); Shot(w, t + "-busy"); w.End();
                Toast.Show(L.T("Toast: an example of a short message.", "Exemple de message bref en bas de la fenêtre.")); Pump(200); Shot(w, t + "-toast");
                Modal(t + "-dlg-confirm", delegate { ConfirmUninstall.Ask(new List<Prog> { pick }, new UninstallOptions { RestorePoint = true }); });
                Modal(t + "-dlg-message", delegate { Dlg.Show(L.T("Move it?", "Déplacer ?"), "Message d'exemple avec une phrase assez longue pour passer à la ligne dans la fenêtre.", new[] { "De :  C:\\Exemple", "Vers :  D:\\Exemple" }, L.T("Move", "Déplacer"), t == "dark"); });
                Modal(t + "-dlg-edge", w.BlockEdge);   // la photo ferme la fenêtre : jamais confirmé
                Updates.Fake = Published;
                Modal(t + "-versions", delegate { VersionsWindow.Open(w); }); Pump(200); Shot(w, t + "-update-badge");
                Modal(t + "-whatsnew", delegate { WhatsNew.Show(w); });
                Updates.Fake = null; Updates.Available = null; w.UpdateVersion();
                Modal(t + "-dlg-prompt", delegate { Dlg.Prompt("Titre", "Nom du programme :", "Exemple", "Chercher"); });
                Modal(t + "-dlg-residues", delegate { ResiduesWindow.Open(w, "Exemple", Items(), false); });
                List<Prog> three = w.All.Where(p => p.SizeBytes > 0).Take(3).ToList();
                if (t == "dark") Modal(t + "-dlg-confirm-many", delegate { ConfirmUninstall.Ask(three, new UninstallOptions()); });
                Prog orphan = new Prog { Name = "Vieux dossier", Location = @"C:\Vieux dossier", IsFolder = true, SizeBytes = 9L << 30 };
                if (t == "vice") Modal(t + "-dlg-orphan", delegate { ConfirmUninstall.Ask(new List<Prog> { orphan }, new UninstallOptions()); });
            }
            if (a[1] != "light") { Console.WriteLine("errors: " + errors); return errors; }
            w.Width = 940; w.Height = 580; w.Go("programs"); Pump(500); Shot(w, "small-programs");
            Settings.Set("scale", "130"); w.Build(); w.Width = 1320; w.Height = 820; Pump(700); Shot(w, "scale130-programs");
            w.Go("disk"); Press(w, L.T("Make room", "Faire de la place")); Pump(1500); Shot(w, "scale130-room"); w.Go("programs");
            Modal("scale130-dlg-confirm", delegate { ConfirmUninstall.Ask(w.All.Where(p => p.SizeBytes > 0).Take(7).ToList(), new UninstallOptions { RestorePoint = true }); });
            File.WriteAllText(Path.Combine(outDir, "list.csv"), w.Get<ProgramsPage>().ToCsv());
            Console.WriteLine("errors: " + errors);
            return errors;
        }

        // Chaque langue, sur les pages où les textes sont les plus serrés.
        static void Languages(MainWindow w)
        {
            Fake();
            Prog pick = w.All.Where(p => !p.IsStore && !p.IsFolder && Mover.FolderOf(p) != null && p.SizeBytes > 0).OrderByDescending(p => p.SizeBytes).First();
            for (int i = 0; i < L.Languages.Length; i += 2)
            {
                string code = L.Languages[i];
                if (code == "fr" || code == "en") continue;
                Settings.Set("language", code); L.Apply(code); w.Build();
                w.Go("programs"); w.Get<ProgramsPage>().Select(pick); Pump(700); Shot(w, code + "-programs");
                w.Go("settings"); Pump(400); Shot(w, code + "-settings");
                if (code == "de" || code == "ru" || code == "ko")
                {
                    foreach (string id in new[] { "startup", "cleanup", "monitor" }) { w.Go(id); Pump(id == "startup" ? 1500 : 400); Shot(w, code + "-" + id); }
                    w.Go("disk"); Press(w, L.T("Make room", "Faire de la place")); for (int n = 0; n < 150 && w.Get<DiskPage>().Busy; n++) Pump(200); Pump(300); Shot(w, code + "-room"); Press(w, L.T("Folders", "Dossiers"));
                    Modal(code + "-dlg-confirm", delegate { ConfirmUninstall.Ask(new List<Prog> { pick }, new UninstallOptions { RestorePoint = true }); });
                    Modal(code + "-dlg-edge", w.BlockEdge);
                    Modal(code + "-dlg-residues", delegate { ResiduesWindow.Open(w, "Exemple", Items(), false); });
                }
            }
        }

        // Des versions inventées, sans réseau.
        static byte[] Published(string url)
        {
            Func<string, string, string> one = (v, body) => "{\"tag_name\":\"v" + v + "\",\"published_at\":\"2026-12-2" + v[0] + "T10:00:00Z\",\"body\":\"" + body + "\",\"assets\":[{\"name\":\"Exile.exe\",\"size\":812345,\"browser_download_url\":\"https://github.com/Skyarz31/exile/x\",\"digest\":\"sha256:" + new string('a', 64) + "\"}]}";
            return Encoding.UTF8.GetBytes("[" + one("2.0.0", "### Example\\n- **Something new**: a sentence long enough to wrap on a second line of the window, to see how it looks.\\n- A second point with `code`.") + "," + one(App.Version, "First version.") + "," + one("0.8.0", "Old.") + "]");
        }

        // Deux lots fabriqués : un petit fichier chacun, avec une grande taille notée dans le manifeste.
        static void Fake()
        {
            string[] names = { "Star Exemple", "Vieux lecteur" }; long[] sizes = { 146L << 30, 82L << 20 };
            for (int i = 0; i < 2; i++)
            {
                string d = Path.Combine(Cleaner.BatchesDir, "2026120" + (9 - i) + "-215900");
                Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(d, "f.bin"), "x");
                File.WriteAllLines(Path.Combine(d, "manifest.txt"), new[] { "#" + names[i] + "|2026-12-0" + (9 - i) + " 21:59", @"F|C:\Exemple|" + Path.Combine(d, "f.bin") + "|" + sizes[i] });
            }
        }

        static List<Residue> Items()
        {
            var l = new List<Residue>();
            l.Add(new Residue { Kind = ResKind.Folder, Path = @"C:\Program Files\Exemple", Size = 3L << 30, Confidence = Conf.Safe, Reason = "rInstallDir", Selected = true });
            l.Add(new Residue { Kind = ResKind.RegKey, Path = @"HKEY_CURRENT_USER\Software\Exemple", Confidence = Conf.Safe, Reason = "rTrace", Selected = true });
            l.Add(new Residue { Kind = ResKind.Folder, Path = @"D:\Mes jeux", Size = 40L << 20, Confidence = Conf.Probable, Reason = "rOddDir", Note = "contient Sauvegardes, Photos, Autre jeu" });
            l.Add(new Residue { Kind = ResKind.Folder, Path = @"C:\Users\Public\Documents\Exemple Studio\Un chemin vraiment très long pour vérifier la coupure du texte dans la ligne", Size = 4L << 20, Confidence = Conf.Doubtful, Reason = "rTrace" });
            return l;
        }
    }
}
