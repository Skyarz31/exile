// Exile - "Faire de la place" : de combien as-tu besoin, et par quoi commencer. Compatible C# 5.
//
// Rien n'est retiré automatiquement. La vue classe : d'abord ce que Windows recrée tout seul (caches), puis la quarantaine, puis les
// gros programmes, ceux dont tu ne te sers plus en tête. Chaque bouton passe par les confirmations habituelles.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Exile
{
    class RoomView : ScrollViewer
    {
        readonly MainWindow main;
        readonly StackPanel stack = new StackPanel();
        readonly List<CacheGroup> groups = Caches.Groups();
        string drive = "";
        bool measured, measuring;
        public bool Busy { get { return measuring; } }

        public RoomView(MainWindow m) { main = m; Content = stack; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; Focusable = false; }

        static int Want { get { int n; return int.TryParse(Settings.Get("want", "30"), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0 ? n : 30; } }
        static string SystemDrive { get { return Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); } }

        public void Open(string d)
        {
            drive = d.Length == 3 ? d : SystemDrive;
            Fill();
            if (!measured) Measure();
        }

        public async void Measure()
        {
            if (measuring) return;
            measuring = true; Fill();
            foreach (CacheGroup each in groups) { CacheGroup g = each; try { await Task.Run(() => Caches.Measure(g, Caches.Days, CancellationToken.None)); } catch { } }
            measuring = false; measured = true;
            Fill();
        }

        // Plus un programme est gros et oublié, plus il est utile de s'en séparer. Une date inconnue ne prouve pas qu'il ne sert pas :
        // elle compte comme trois mois.
        internal static double Score(Prog p, DateTime now)
        {
            double months = p.LastUsed == DateTime.MinValue ? 3 : Math.Max(0, Math.Min(24, (now - p.LastUsed).TotalDays / 30));
            return p.Shown * (0.05 + months / 6);
        }

        internal static List<Prog> Suggest(List<Prog> all, string drive, DateTime now)
        {
            return all.Where(p => p.Drive == drive && p.Shown >= 1L << 30 && !p.IsSystem && !p.IsUpdate && !p.IsProtected && p.Service.Length == 0 && p.PartOf.Length == 0)
                .OrderByDescending(p => Score(p, now)).Take(12).ToList();
        }

        static Border Line(Grid g, bool last) { return Ui.Color(new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1) }, Border.BorderBrushProperty, "TLine"); }

        public void Fill()
        {
            if (drive.Length == 0) return;
            stack.Children.Clear();
            long free = MainWindow.FreeOn(drive), missing = Math.Max(0, ((long)Want << 30) - free);
            string d = drive.TrimEnd('\\');

            // ----- Ce que Windows recrée tout seul, et la quarantaine
            List<CacheGroup> mine = groups.Where(g => g.Drive == drive).ToList();
            long inQuarantine = main.Batches.Sum(b => b.Lines.Select(Quarantine.Fields).Where(f => f != null && f[0] == "F" && f[2].StartsWith(drive, StringComparison.OrdinalIgnoreCase)).Sum(f => { long n; return f.Length > 3 && long.TryParse(f[3], out n) ? n : 0; }));
            long easy = inQuarantine + (measured ? mine.Sum(g => g.Old) : 0);

            Grid top = Ui.Cols(0, -1);
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            left.Children.Add(Ui.Text(missing > 0 ? string.Format(L.T("{0} to find on {1}", "Il manque {0} sur {1}"), L.Size(missing), d) : string.Format(L.T("There is already enough room on {0}", "Il y a déjà assez de place sur {0}"), d), 20, "TText", true));
            left.Children.Add(Ui.Margin(Ui.Text(string.Format(L.T("{0} free now. How much do you need?", "{0} libres en ce moment. De combien as-tu besoin ?"), L.Size(free)) + (missing > 0 && easy >= missing ? " " + L.T("The first list below is enough.", "La première liste ci-dessous suffit.") : ""), 13, "TMuted"), 0, 2, 0, 0));
            Ui.At(top, left, 0, 0);
            Border seg = Ui.Segmented(Want.ToString(CultureInfo.InvariantCulture), delegate(string v) { Settings.Set("want", v); Dispatcher.BeginInvoke(new Action(Fill)); },
                new[] { "10", "30", "60", "100", "200" }.SelectMany(v => new[] { v, L.Size(long.Parse(v) << 30) }).ToArray());
            seg.VerticalAlignment = VerticalAlignment.Center;
            Ui.At(top, seg, 0, 1);
            Border card = Ui.Card(top); card.Padding = new Thickness(20, 16, 18, 16);
            stack.Children.Add(card);

            if (mine.Count > 0 || inQuarantine > 0)
            {
                stack.Children.Add(Ui.Section(L.T("Start here: what Windows recreates, and what you already set aside", "Commence par là : ce que Windows recrée, et ce que tu as déjà mis de côté")));
                var rows = new StackPanel();
                foreach (CacheGroup each in mine)
                {
                    CacheGroup g = each;
                    string amount = measuring || !measured ? L.T("measuring...", "calcul...") : g.Old > 0 ? L.Size(g.Old) : L.T("nothing to clean", "rien à nettoyer");
                    string why = g.Why + (measured && !measuring && g.Size > g.Old ? " " + string.Format(L.T("{0} from the last {1} days stay.", "{0} des {1} derniers jours restent."), L.Size(g.Size - g.Old), Caches.Days) : "");
                    rows.Children.Add(Item(Ui.Glyph(g.Glyph, 18, "TAccent"), g.Title, why, amount, L.T("Clean...", "Nettoyer..."), measured && !measuring && g.Old > 0 && !main.Busy, delegate { Clean(g); }, g == mine[mine.Count - 1] && inQuarantine == 0));
                }
                if (inQuarantine > 0) rows.Children.Add(Item(Ui.Glyph("\uE7B8", 18, "TAccent"), L.T("Quarantine", "Quarantaine"), L.T("What you already cleaned. Emptying it is final.", "Ce que tu as déjà nettoyé. La vider est définitif."), L.Size(inQuarantine), L.T("See", "Voir"), true, delegate { main.Go("cleanup"); }, true));
                stack.Children.Add(Ui.Card(rows));
            }

            // ----- Programmes
            List<Prog> list = Suggest(main.All, drive, DateTime.Now);
            if (list.Count == 0) return;
            stack.Children.Add(Ui.Section(L.T("Then the big programs, starting with those you use the least", "Ensuite les gros programmes, en commençant par ceux que tu utilises le moins")));
            var ps = new StackPanel();
            long sum = easy; bool reached = missing > 0 && sum >= missing;
            var enough = new List<Prog>();
            DriveInfo other = MainWindow.Drives().Where(x => x.Name != drive).OrderByDescending(x => MainWindow.FreeOn(x.Name)).FirstOrDefault();
            foreach (Prog each in list)
            {
                Prog p = each;
                var icon = new Image { Width = 26, Height = 26 };
                RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
                icon.SetBinding(Image.SourceProperty, new Binding("Icon") { Source = new ProgRow(p) });
                string used = p.LastUsed == DateTime.MinValue ? L.T("Last use unknown", "Dernière utilisation inconnue") : L.T("Last used on ", "Utilisé pour la dernière fois le ") + L.Date(p.LastUsed);
                ps.Children.Add(Item(icon, p.Name, used, L.Size(p.Shown), L.T("See", "Voir"), true, delegate { main.Go("programs"); main.Get<ProgramsPage>().Select(p); }, p == list[list.Count - 1]));
                sum += p.Shown;
                if (missing > 0 && !reached)
                {
                    enough.Add(p);
                    if (sum < missing) continue;
                    reached = true;
                    TextBlock t = Ui.Text(string.Format(L.T("With the first list and the programs down to here, you would get the missing {0}.", "Avec la première liste et les programmes jusqu'ici, tu aurais les {0} qui manquent."), L.Size(missing)), 12.5, "TLink", true);
                    Grid tg = Ui.Cols(0, -1);
                    t.VerticalAlignment = VerticalAlignment.Center;
                    tg.Margin = new Thickness(20, 8, 14, 8);
                    Ui.At(tg, t, 0, 0);
                    Ui.At(tg, Ui.Button(L.T("Tick these programs", "Cocher ces programmes"), null, "SzButton", delegate { main.Go("programs"); main.Get<ProgramsPage>().Tick(enough); }), 0, 1);
                    ps.Children.Add(Ui.Color(Line(tg, p == list[list.Count - 1]), Border.BackgroundProperty, "TSection"));
                }
            }
            stack.Children.Add(Ui.Card(ps));
            string move = other == null ? "" : string.Format(L.T(" You can also move a program to {0} ({1} free) and keep using it.", " Tu peux aussi déplacer un programme sur {0} ({1} libres) et continuer à t'en servir."), other.Name.TrimEnd('\\'), L.Size(MainWindow.FreeOn(other.Name)));
            stack.Children.Add(Ui.Margin(Ui.Text(L.T("Windows only knows the last use of programs opened from the desktop, the Start menu or Steam.", "Windows ne connaît la dernière utilisation que des programmes ouverts depuis le bureau, le menu Démarrer ou Steam.") + move, 12.5, "TMuted"), 6, 10, 6, 14));
        }

        static Border Item(FrameworkElement icon, string title, string sub, string amount, string button, bool enabled, Action click, bool last)
        {
            Grid g = Ui.Cols(48, 0, 116, -1);
            g.MinHeight = 58; g.Margin = new Thickness(18, 0, 14, 0);
            icon.HorizontalAlignment = HorizontalAlignment.Left; icon.VerticalAlignment = VerticalAlignment.Center;
            Ui.At(g, icon, 0, 0);
            var n = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 16, 9) };
            n.Children.Add(Ui.Text(title, 14));
            n.Children.Add(Ui.Text(sub, 12, "TMuted"));
            Ui.At(g, n, 0, 1);
            TextBlock a = Ui.Text(amount, 14, "TText", true); a.VerticalAlignment = VerticalAlignment.Center;
            Ui.At(g, a, 0, 2);
            Button b = Ui.Button(button, null, "SzButton", click);
            b.MinWidth = 104; b.IsEnabled = enabled; b.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(b, button + " " + title);
            Ui.At(g, b, 0, 3);
            return Line(g, last);
        }

        async void Clean(CacheGroup g)
        {
            if (main.Busy) return;
            string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\') + "\\";
            if (g.Roots.Any(r => !r.StartsWith(me, StringComparison.OrdinalIgnoreCase)) && main.NeedAdmin("room", "disk", null)) return;   // les dossiers de Windows
            if (!Dlg.Show(string.Format(L.T("Clean: {0}?", "Nettoyer : {0} ?"), g.Title), g.Why + "\n\n" + string.Format(L.T("{0} untouched for {1} days will be deleted for good, without going through quarantine. Files in use stay.", "{0} sans changement depuis {1} jours seront supprimés définitivement, sans passer par la quarantaine. Les fichiers en cours d'utilisation restent."), L.Size(g.Old), Caches.Days),
                g.Roots, L.T("Delete for good", "Supprimer définitivement"), true)) return;
            var cts = new CancellationTokenSource();
            string busy = g.Title + "... ";
            main.Begin(busy, L.T("Stop", "Arrêter"), delegate { cts.Cancel(); main.NoButton(); });
            long freed = 0; int inUse = 0, tick = 0; string fail = null;
            try { freed = await Task.Run(() => Caches.Clean(g, Caches.Days, cts.Token, delegate(long n) { int now = Environment.TickCount; if (now - tick < 200) return; tick = now; main.Status(busy + L.Size(n)); }, out inUse)); }
            catch (Exception ex) { fail = ex.Message; }
            main.End();
            if (fail != null) Toast.Show(fail, true);
            else Toast.Show(string.Format(L.T("{0} freed.", "{0} libérés."), L.Size(freed)) + (inUse > 0 ? " " + L.Count(inUse, "item in use was left.", "items in use were left.", "élément en cours d'utilisation est resté.", "éléments en cours d'utilisation sont restés.") : ""));
            main.Get<DiskPage>().Forget();
            Measure();
        }
    }
}
