// Exile - fenêtre "Versions", nouveautés après une mise à jour, affichage des notes. Compatible C# 5.
// Repris de Terminus et de Wander (MIT, même auteur). N'importe quelle version peut être installée : revenir en arrière est aussi
// simple que mettre à jour.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Exile
{
    class VersionsWindow : Grid
    {
        readonly MainWindow main;
        readonly StackPanel list = new StackPanel { Margin = new Thickness(24, 0, 16, 0) };
        readonly TextBlock status = Ui.Text("", 13, "TMuted");
        readonly Button check;
        readonly CancellationTokenSource closing = new CancellationTokenSource();
        CancellationTokenSource download;
        bool installing, restart;
        public Window Win;

        public static void Open(MainWindow main)
        {
            var g = new VersionsWindow(main);
            g.Win = Dlg.Create(L.T("Versions", "Versions"), 700, g);
            g.Height = Math.Min(600, SystemParameters.WorkArea.Height / Settings.Scale - 80);
            g.Win.Closing += delegate { g.closing.Cancel(); if (g.download != null) g.download.Cancel(); };
            g.Win.Loaded += delegate { g.Check(); };
            g.Win.ShowDialog();
            if (g.restart) main.Close();
        }

        public VersionsWindow(MainWindow m)
        {
            main = m;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); RowDefinitions.Add(new RowDefinition());
            Grid head = Ui.Cols(0, -1);
            head.Margin = new Thickness(24, 20, 24, 14);
            var t = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            t.Children.Add(Ui.Text("Exile " + App.Version, 19, "TText", true));
            t.Children.Add(Ui.Margin(status, 0, 3, 0, 0));
            Ui.At(head, t, 0, 0);
            check = Ui.Button(L.T("Check now", "Vérifier maintenant"), null, "SzButton", Check);
            check.VerticalAlignment = VerticalAlignment.Center;
            Ui.At(head, check, 0, 1);
            Ui.At(this, head, 0, 0);
            Ui.At(this, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 0, 4, 18) }, 1, 0);
        }

        async void Check()
        {
            if (installing) return;
            check.IsEnabled = false;
            status.Text = L.T("Asking GitHub...", "Demande à GitHub...");
            try
            {
                List<Release> all = await Task.Run(() => Updates.List(closing.Token));
                if (closing.IsCancellationRequested) return;
                Updates.Record(all, main);
                status.Text = Updates.Available != null ? string.Format(L.T("Version {0} is available.", "La version {0} est disponible."), Updates.Available) : L.T("You have the latest version.", "Tu as la dernière version.");
                Fill(all);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { status.Text = L.T("Could not look for versions: ", "Impossible de chercher les versions : ") + ex.Message + "."; }
            check.IsEnabled = true;
        }

        internal void Fill(List<Release> all)
        {
            list.Children.Clear();
            Release top = all.FirstOrDefault(r => r.HasAsset);
            foreach (Release r in all) list.Children.Add(new Card(this, r, r == top));
        }

        async void Install(Release r, Card card)
        {
            if (installing) return;
            string exe = Updates.Exe;
            if (!Updates.CanReplace(exe))
            {
                Dlg.Show(L.T("Versions", "Versions"), string.Format(L.T("Exile cannot be replaced in {0}. Move Exile.exe to a folder of yours, such as Documents, then try again.", "Exile ne peut pas être remplacé dans {0}. Déplace Exile.exe dans un dossier à toi, comme Documents, puis réessaie."), Path.GetDirectoryName(exe)), null, null, false);
                return;
            }
            bool same = r.Version == Updates.Current, newer = r.Version > Updates.Current;
            string what = same ? L.T("This version will be downloaded again and will replace the current one.", "Cette version sera téléchargée à nouveau et remplacera l'actuelle.")
                : newer ? L.T("Exile downloads it, checks it, then restarts. Your settings and the quarantine are kept.", "Exile la télécharge, la vérifie, puis redémarre. Tes réglages et la quarantaine sont gardés.")
                : L.T("Exile will go back to this older version, then restart. Your settings and the quarantine are kept.", "Exile reviendra à cette version plus ancienne, puis redémarrera. Tes réglages et la quarantaine sont gardés.");
            if (!Dlg.Show("Exile " + r.Version, what, null, Label(r), false)) return;
            installing = true; check.IsEnabled = false;
            CancellationTokenSource cts = download = new CancellationTokenSource();
            card.Downloading(cts.Cancel);
            string fail = null;
            try
            {
                int last = 0;
                string file = await Task.Run(() => Updates.Download(r, exe, delegate(long done)
                {
                    int now = Environment.TickCount;
                    if (now - last < 80 && done < r.Size) return;
                    last = now;
                    Dispatcher.BeginInvoke(new Action(delegate { card.Progress(done); }));
                }, cts.Token));
                cts.Token.ThrowIfCancellationRequested();
                Updates.Install(file, exe);
                Updates.Relaunch(exe);
                restart = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { fail = ex.Message; Cleaner.Log("ERROR", "update: " + ex); }
            installing = false; check.IsEnabled = true;
            if (restart) { Win.Close(); return; }
            card.Reset();
            if (fail != null) Dlg.Show(L.T("Not installed", "Non installée"), L.T("Your current version was not changed: ", "Ta version actuelle n'a pas changé : ") + fail + ".", null, null, false);
        }

        static string Label(Release r) { return r.Version == Updates.Current ? L.T("Reinstall", "Réinstaller") : r.Version > Updates.Current ? L.T("Update now", "Mettre à jour") : L.T("Go back to it", "Y revenir"); }

        // Une version publiée : numéro, date, taille, bouton, et ses notes dépliables.
        class Card : Border
        {
            readonly VersionsWindow owner; readonly Release r;
            readonly ContentControl action = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            readonly Border notes = new Border { Visibility = Visibility.Collapsed, Margin = new Thickness(6, 12, 6, 2) };
            readonly Button arrow;
            ProgressBar bar; TextBlock text; Stopwatch clock;

            public Card(VersionsWindow w, Release release, bool latest)
            {
                owner = w; r = release;
                Style = Ui.Style("Card"); CornerRadius = new CornerRadius(14); Padding = new Thickness(12, 11, 14, 11); Margin = new Thickness(0, 0, 0, 8);
                Grid g = Ui.Cols(42, 0, -1);
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                arrow = Ui.IconButton("\uE70D", L.T("What is new", "Nouveautés"), Toggle);
                arrow.HorizontalAlignment = HorizontalAlignment.Left; arrow.FontSize = 11;
                Ui.At(g, arrow, 0, 0);
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(Ui.Text(r.Version.ToString(), 15, "TText", true));
                if (r.Version == Updates.Current) line.Children.Add(Pill(L.T("Current version", "Version actuelle")));
                if (latest) line.Children.Add(Pill(L.T("Latest", "Dernière")));
                info.Children.Add(line);
                info.Children.Add(Ui.Margin(Ui.Text(string.Join("  •  ", new[] { L.Date(r.Published), r.HasAsset ? L.Size(r.Size) : L.T("no file", "aucun fichier") }.Where(s => s.Length > 0).ToArray()), 12.5, "TMuted"), 0, 2, 0, 0));
                Ui.At(g, info, 0, 1);
                Ui.At(g, action, 0, 2);
                Ui.At(g, notes, 1, 0); Grid.SetColumnSpan(notes, 3);
                Child = g;
                Reset();
                if (latest) Toggle();
            }

            static Border Pill(string s)
            {
                TextBlock t = Ui.Text(s, 11, "TLink", true);
                return Ui.Color(new Border { Child = t, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center }, Border.BackgroundProperty, "TSection");
            }

            public void Reset()
            {
                Button b = Ui.Button(Label(r), null, r.Version > Updates.Current ? "AccentButton" : "SzButton", delegate { owner.Install(r, this); });
                b.MinWidth = 120; b.IsEnabled = r.HasAsset;
                action.Content = b;
            }

            public void Downloading(Action cancel)
            {
                clock = Stopwatch.StartNew();
                bar = Ui.Gauge(0, 6); bar.Width = 170;
                text = Ui.Text("", 12, "TMuted");
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(bar); left.Children.Add(Ui.Margin(text, 0, 4, 0, 0));
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(left);
                row.Children.Add(Ui.Margin(Ui.Button(L.T("Cancel", "Annuler"), null, "SzButton", cancel), 12, 0, 0, 0));
                action.Content = row;
            }

            public void Progress(long done)
            {
                if (bar == null) return;
                bar.Value = 100.0 * done / r.Size;
                double s = clock.Elapsed.TotalSeconds;
                text.Text = L.Size(done) + " / " + L.Size(r.Size) + (s > 0.5 ? "  •  " + L.Size((long)(done / s)) + "/s" : "");
            }

            async void Toggle()
            {
                bool show = notes.Visibility != Visibility.Visible;
                notes.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                arrow.Content = show ? "\uE70E" : "\uE70D";
                if (!show || notes.Child != null) return;
                notes.Child = Ui.Text(L.T("Reading...", "Lecture..."), 13, "TMuted");
                string md, lang = L.Lang;
                try { md = await Task.Run(() => Updates.Notes(r, lang, owner.closing.Token)); } catch { return; }
                notes.Child = md.Trim().Length > 0 ? (UIElement)NotesView.Build(md) : Ui.Text(L.T("No notes for this version.", "Pas de notes pour cette version."), 13, "TMuted");
            }
        }
    }

    // Le petit sous-ensemble de Markdown des notes : titres, puces, **gras**, `code`.
    static class NotesView
    {
        public static StackPanel Build(string markdown)
        {
            var p = new StackPanel();
            foreach (string raw in markdown.Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line[0] == '#') { p.Children.Add(Ui.Margin(Ui.Text(line.TrimStart('#').Trim(), 14, "TLink", true), 0, p.Children.Count == 0 ? 0 : 12, 0, 3)); continue; }
                bool dot = line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal);
                Grid row = Ui.Cols(dot ? 16 : 0.01, 0);
                if (dot) Ui.At(row, Ui.Text("•", 13, "TMuted"), 0, 0);
                Ui.At(row, Rich(dot ? line.Substring(2) : line), 0, 1);
                p.Children.Add(Ui.Margin(row, 0, 2, 0, 2));
            }
            return p;
        }

        static TextBlock Rich(string s)
        {
            TextBlock t = Ui.Text("", 13);
            foreach (string part in Regex.Split(s, @"(\*\*.+?\*\*|`.+?`)"))
            {
                if (part.Length == 0) continue;
                if (part.Length > 4 && part.StartsWith("**", StringComparison.Ordinal)) t.Inlines.Add(new Run(part.Substring(2, part.Length - 4)) { FontWeight = FontWeights.SemiBold });
                else if (part.Length > 2 && part[0] == '`') t.Inlines.Add(new Run(part.Substring(1, part.Length - 2)) { FontFamily = new FontFamily("Cascadia Mono, Consolas") });
                else t.Inlines.Add(new Run(part));
            }
            return t;
        }
    }

    // Montré une seule fois après une mise à jour, avec les notes embarquées dans l'exe (aucun réseau). Une première installation reste silencieuse.
    static class WhatsNew
    {
        internal static string Embedded(string lang)
        {
            foreach (string l in new[] { lang, "en" })
                using (Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Notes." + l + ".md"))
                    if (s != null) using (var r = new StreamReader(s)) return r.ReadToEnd();
            return "";
        }

        public static void ShowIfNeeded(MainWindow main)
        {
            string last = Settings.Get("lastVersion", "");
            if (last == App.Version) return;
            Settings.Set("lastVersion", App.Version);
            if (last.Length > 0) Show(main);
        }

        public static void Show(MainWindow main)
        {
            string md = Embedded(L.Lang);
            if (md.Length == 0) return;
            StackPanel body = NotesView.Build(md);
            body.Margin = new Thickness(24, 18, 24, 0);
            bool all = false; Window w = null;
            Button more = Ui.Button(L.T("All versions", "Toutes les versions"), null, "SzButton", delegate { all = true; w.Close(); });
            Button ok = Ui.Button(L.T("Close", "Fermer"), null, "AccentButton", delegate { w.Close(); });
            ok.IsDefault = ok.IsCancel = true;
            StackPanel b = Dlg.Buttons(more, ok); b.Margin = new Thickness(24, 16, 24, 20);
            w = Dlg.Create(string.Format(L.T("What is new in Exile {0}", "Nouveautés d'Exile {0}"), App.Version), 560, Ui.Scrolled(body, b));
            w.ShowDialog();
            if (all) main.ShowVersions();
        }
    }
}
