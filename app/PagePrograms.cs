// Exile - page "Programmes" : disques, recherche, liste et fiche du programme choisi. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Exile
{
    // Ce que la liste affiche pour un programme.
    class ProgRow : INotifyPropertyChanged
    {
        public readonly Prog P;
        public ProgRow(Prog p) { P = p; }
        public event PropertyChangedEventHandler PropertyChanged;
        public void Changed(string name) { PropertyChangedEventHandler h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(name)); }

        public string Name { get { return P.Name; } }
        public string Sub { get { return string.Join("  •  ", new[] { P.Publisher, P.Version }.Where(s => !string.IsNullOrEmpty(s)).ToArray()); } }
        public Visibility SubVisible { get { return Sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed; } }
        public string Size { get { return P.Shown > 0 ? L.Size(P.Shown) : P.SizePending ? "..." : "-"; } }
        public FontWeight SizeWeight { get { return P.Shown >= 1L << 30 ? FontWeights.SemiBold : FontWeights.Normal; } }
        public string Date { get { return L.Date(P.InstallDate); } }
        public string Used { get { return L.Date(P.LastUsed); } }
        public override string ToString() { return P.Name + ", " + Size + (Badge.Length > 0 ? ", " + Badge : ""); }   // lu par les lecteurs d'écran
        public string Drive { get { return P.Drive.TrimEnd('\\'); } }
        public string Badge { get { return P.Blocked ? L.T("Blocked", "Bloqué") : P.Broken ? L.T("Broken", "Cassé") : P.Service.Length > 0 ? L.T("Service", "Service") : P.PartOf.Length > 0 ? L.T("Component?", "Composant ?") : P.IsFolder ? L.T("Orphan", "Orphelin") : P.IsUpdate ? L.T("Update", "Mise à jour") : P.IsSystem ? L.T("System", "Système") : P.IsStore ? "Store" : ""; } }
        public Visibility BadgeVisible { get { return Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed; } }
        public ImageSource Icon
        {
            get
            {
                // demandé seulement quand la ligne devient visible (la liste est virtualisée)
                if (P.Icon == null) ProgIcons.Request(P, delegate { Changed("Icon"); });
                return P.Icon;
            }
        }
    }

    // Une carte par disque : place libre et jauge. Sert de filtre (Programmes) ou de point de départ (Espace disque).
    class DriveTiles : UniformGrid
    {
        readonly Action<string> click;
        public DriveTiles(Action<string> onClick) { click = onClick; }

        public bool Compact;   // fenêtre basse : une seule ligne par disque, pour laisser la place à la liste
        string last = "";
        public void Shrink(bool on) { if (on != Compact) { Compact = on; Fill(last); } }

        public void Fill(string selected)
        {
            last = selected;
            Children.Clear();
            List<DriveInfo> drives = MainWindow.Drives();
            Columns = Math.Max(2, Math.Min(4, drives.Count));
            Margin = new Thickness(0, 0, -10, 0);
            foreach (DriveInfo d in drives)
            {
                long total, free; string label;
                try { total = d.TotalSize; free = d.AvailableFreeSpace; label = d.VolumeLabel; } catch { continue; }
                double used = 100.0 * (total - free) / total;
                bool low = free < total / 10;
                var s = new StackPanel();
                Grid top = Ui.Cols(-1, 0, -1);
                Ui.At(top, Ui.Margin(Ui.Glyph("\uEDA2", 15, "TAccent"), 0, 0, 9, 0), 0, 0);
                TextBlock name = Ui.Text(d.Name.TrimEnd('\\') + (label.Length > 0 ? "  " + label : ""), 14, "TText", true);
                name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
                Ui.At(top, name, 0, 1);
                TextBlock pct = Ui.Text(used.ToString("0", L.Culture) + " %", 12.5, low ? "TDanger" : "TMuted", low);
                pct.VerticalAlignment = VerticalAlignment.Center;
                Ui.At(top, pct, 0, 2);
                s.Children.Add(top);
                if (Compact) pct.Text = L.Size(free) + L.T(" free", " libres");
                ProgressBar g = Ui.Gauge(used);
                if (low) g.SetResourceReference(FrameworkElement.StyleProperty, "Gauge");
                if (low) g.Resources["TAccentGradBrush"] = Skin.Freeze(Skin.Current.Danger);
                if (!Compact) s.Children.Add(Ui.Margin(g, 0, 10, 0, 8));
                if (!Compact) s.Children.Add(Ui.Text(string.Format(L.T("{0} free of {1}", "{0} libres sur {1}"), L.Size(free), L.Size(total)), 12.5, "TMuted"));
                string root = d.Name;
                var t = new ToggleButton { Style = Ui.Style("DriveTile"), Content = s, IsChecked = root == selected, Margin = new Thickness(0, 0, 10, 10) };
                AutomationProperties.SetName(t, d.Name + " " + L.Size(free) + L.T(" free", " libres"));
                t.Click += delegate { t.IsChecked = root == selected; click(root); };
                Children.Add(t);
            }
        }
    }

    class ProgramsPage : PageBase
    {
        readonly DriveTiles tiles;
        readonly Border bar = new Border { Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
        readonly HashSet<string> hidden = new HashSet<string>();   // programmes cochés que la recherche ou un filtre cache
        bool viewing;                                              // simple clic pour lire une fiche : ce n'est pas une coche à garder
        Border kinds; Button aim; object aimFull;
        readonly Border notice = new Border { Margin = new Thickness(0, 0, 0, 10) };
        readonly ListBox list;
        readonly Border details;
        readonly TextBox search;
        readonly TextBlock empty;
        readonly Dictionary<Prog, ProgRow> rows = new Dictionary<Prog, ProgRow>();
        readonly Dictionary<string, Button> headers = new Dictionary<string, Button>();
        string kind = "all", sort = Settings.Get("sort", "size");
        bool ascending = Settings.On("ascending", false), filling;
        List<ProgRow> shown = new List<ProgRow>();

        public override string Title { get { return L.T("Programs", "Programmes"); } }
        public override string Subtitle
        {
            get
            {
                if (Main.All.Count == 0) return !Main.Loading ? L.T("No installed program was found.", "Aucun programme installé n'a été trouvé.") : L.T("Reading the list of installed programs...", "Lecture des programmes installés...");
                string s = L.Count(shown.Count, "program", "programs", "programme", "programmes") + "  •  " + L.Size(shown.Sum(r => r.P.Shown));
                if (Main.Loading) return s + "  •  " + L.T("looking for Store apps...", "recherche des applis du Store...");
                int left = Main.All.Count(p => p.SizePending);
                return left > 0 ? s + "  •  " + string.Format(L.T("measuring {0} sizes...", "calcul de {0} tailles..."), left) : s;
            }
        }

        public ProgramsPage(MainWindow main) : base(main)
        {
            foreach (double h in new double[] { -1, -1, -1, -1, 0 }) RowDefinitions.Add(new RowDefinition { Height = h < 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            tiles = new DriveTiles(delegate(string d) { Main.DriveFilter = Main.DriveFilter == d ? "" : d; DataChanged(); });
            Ui.At(this, tiles, 0, 0);
            Ui.At(this, notice, 1, 0);

            // ----- Outils
            Grid tools = Ui.Cols(-1, 0, -1);
            tools.Margin = new Thickness(10, 9, 10, 9);
            Ui.At(tools, Ui.Search(L.T("Search (Ctrl+F)", "Rechercher (Ctrl+F)"), 260, out search), 0, 0);
            search.TextChanged += delegate { Fill(); };
            kinds = new Border { VerticalAlignment = VerticalAlignment.Center };
            Ui.At(tools, Ui.Margin(kinds, 12, 0, 0, 0), 0, 1);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(HunterButton());
            Button more = null;
            more = Ui.Button(L.T("More", "Plus"), "\uE712", "SzButton", delegate { ContextMenu m = MoreMenu(); m.PlacementTarget = more; m.Placement = PlacementMode.Bottom; m.IsOpen = true; });
            right.Children.Add(Ui.Margin(more, 6, 0, 0, 0));
            Ui.At(tools, right, 0, 2);
            Action skin = delegate { tools.Resources = Skin.FieldResources(); };
            skin();
            Skin.Applied += skin;
            Ui.At(this, Ui.Margin(Ui.Card(tools), 0, 0, 0, 10), 2, 0);

            // ----- Liste + fiche
            Ui.At(this, bar, 3, 0);
            Grid body = Ui.Cols(0, 330);
            Ui.At(this, body, 4, 0);
            Grid table = Ui.Rows(-1, 0);
            Grid head = Ui.Cols(46, 42, 0, 98, 104, 104, 62);
            head.ColumnDefinitions[4].SetResourceReference(ColumnDefinition.WidthProperty, "ColDate"); head.ColumnDefinitions[5].SetResourceReference(ColumnDefinition.WidthProperty, "ColUsed"); head.ColumnDefinitions[6].SetResourceReference(ColumnDefinition.WidthProperty, "ColDrive");
            int level = -1;
            Action<double> fit = delegate(double width)   // fenêtre étroite : le nom passe avant les dates et le disque
            {
                int now = width < 940 ? 0 : width < 1220 ? 1 : 2;
                if (now == level) return;
                level = now;
                table.Resources["ColDate"] = new GridLength(now == 2 ? 104 : 0); table.Resources["ColUsed"] = new GridLength(now > 0 ? 104 : 0); table.Resources["ColDrive"] = new GridLength(now > 0 ? 62 : 0);
                body.ColumnDefinitions[1].Width = new GridLength(now == 0 ? 290 : 330);
                ((FrameworkElement)search.Parent).Width = now == 0 ? 160 : 250; aim.Content = now == 0 ? Ui.Glyph("\uE8B0") : (object)aimFull;
            };
            fit(1000);
            SizeChanged += delegate(object s, SizeChangedEventArgs e) { fit(e.NewSize.Width); tiles.Shrink(e.NewSize.Height < 600); };
            Header(head, 2, "name", L.T("Name", "Nom")); Header(head, 3, "size", L.T("Size", "Taille")); Header(head, 4, "date", L.T("Installed", "Installé le")); Header(head, 5, "used", L.T("Last used", "Utilisé le")); Header(head, 6, "drive", L.T("Drive", "Disque"));
            var hb = new Border { Child = head, Padding = new Thickness(0, 6, 0, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
            Ui.Color(hb, Border.BackgroundProperty, "TPanel"); Ui.Color(hb, Border.BorderBrushProperty, "TLine");
            Ui.At(table, hb, 0, 0);
            list = Ui.List("ProgramRow", SelectionMode.Extended);
            AutomationProperties.SetName(list, Title);
            list.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)   // clic simple sur une ligne : on choisit celle-là, et elle seule
            {
                var at = e.OriginalSource as DependencyObject;
                if (ItemsControl.ContainerFromElement(list, at) == null) return;
                viewing = Keyboard.Modifiers == ModifierKeys.None && FindParent<CheckBox>(at) == null;
                if (viewing && hidden.Count > 0) { hidden.Clear(); ShowDetails(); }
            };
            list.SelectionChanged += delegate(object s, SelectionChangedEventArgs e)
            {
                if (filling) return;
                if (e.AddedItems.Count > 0 && e.RemovedItems.Count > 0) hidden.Clear();
                ShowDetails();
            };
            list.MouseDoubleClick += delegate(object s, MouseButtonEventArgs e)
            {
                if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) != null && FindParent<CheckBox>(e.OriginalSource as DependencyObject) == null) Main.Uninstall(Selected, false);
            };
            Ui.RowMenu(list, delegate { return BuildMenu(); });
            Ui.At(table, list, 1, 0);
            empty = Ui.Text("", 14, "TMuted");
            empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center; empty.TextAlignment = TextAlignment.Center; empty.Margin = new Thickness(30);
            Ui.At(table, empty, 1, 0);
            Ui.At(body, Ui.ListCard(table), 0, 0);
            details = Ui.Card(null);
            details.Margin = new Thickness(12, 0, 0, 0);
            Ui.At(body, details, 0, 1);
            DataChanged();
        }

        public static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T)) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return (T)d;
        }

        void Header(Grid g, int col, string id, string text)
        {
            Button b = Ui.Button(text, null, "HeaderButton", delegate
            {
                if (sort == id) ascending = !ascending; else { sort = id; ascending = id == "name" || id == "drive" || id == "used"; }
                Settings.Set("sort", sort); Settings.Set("ascending", ascending);
                Fill();
            });
            b.Tag = text;
            headers[id] = b;
            Ui.At(g, b, 0, col);
        }

        // Tout ce qui est coché, y compris ce que la recherche cache en ce moment.
        public List<Prog> Selected { get { return list.SelectedItems.Cast<ProgRow>().Select(r => r.P).Concat(hidden.Count == 0 ? new List<Prog>() : Main.All.Where(p => hidden.Contains(MainWindow.Id(p)))).ToList(); } }

        public void Tick(List<Prog> ps)
        {
            ShowAll();
            list.SelectedItems.Clear();
            foreach (ProgRow r in shown) if (ps.Contains(r.P)) list.SelectedItems.Add(r);
            viewing = false;
        }

        void ShowAll() { Main.DriveFilter = ""; search.Text = ""; kind = "all"; DataChanged(); }

        void FillKinds()
        {
            var o = new List<string> { "all", L.T("All", "Tous"), "desktop", L.T("Desktop", "Bureau"), "store", "Store", "orphan", L.T("Orphans", "Orphelins") };
            if (kind == "broken" || Main.All.Any(p => p.Broken)) o.AddRange(new[] { "broken", L.T("Broken", "Cassés") });
            string id = kind + o.Count;
            if (kinds.Tag as string == id) return;
            kinds.Tag = id;
            kinds.Child = Ui.Segmented(kind, delegate(string v) { kind = v; kinds.Tag = v + o.Count; Fill(); }, o.ToArray());
        }

        public ContextMenu MoreMenu()
        {
            var m = new ContextMenu();
            foreach (string k in new[] { "showUpdates", "showSystem" })
            {
                string key = k; bool on = Settings.On(key, false);
                Ui.Item(m, k == "showUpdates" ? L.T("Show updates", "Afficher les mises à jour") : L.T("Show system components", "Afficher les composants système"), on ? "\uE73E" : null, true, delegate { Settings.Set(key, !on); Fill(); });
            }
            m.Items.Add(new Separator());
            Ui.Item(m, L.T("Find leftovers of a program by its name...", "Chercher les restes d'un programme par son nom..."), "\uE721", !Main.Busy, delegate { Main.ScanByName(); });
            Ui.Item(m, L.T("Export the list (CSV)...", "Exporter la liste (CSV)..."), "\uEDE1", true, Export);
            Ui.Item(m, L.T("Refresh (F5)", "Actualiser (F5)"), "\uE72C", !Main.Busy, delegate { Main.Reload(); });
            return m;
        }

        public void Select(Prog p)
        {
            if (p.IsUpdate && !Settings.On("showUpdates", false)) Settings.Set("showUpdates", true);
            if (p.IsSystem && !Settings.On("showSystem", false)) Settings.Set("showSystem", true);
            hidden.Clear(); viewing = false;
            ShowAll();
            ProgRow r = shown.FirstOrDefault(x => x.P == p);
            if (r == null) return;
            list.SelectedItem = r;
            list.ScrollIntoView(r);
        }

        public override void DataChanged()
        {
            tiles.Fill(Main.DriveFilter);
            foreach (ProgRow r in shown) { r.Changed("Badge"); r.Changed("BadgeVisible"); }
            long q = Main.Batches.Sum(b => b.Size);
            notice.Child = null;
            QBatch oldest = Main.Batches.Where(b => b.Size > 0).OrderBy(b => b.Date, StringComparer.Ordinal).FirstOrDefault();
            int days = oldest == null ? 0 : AgeOf(oldest.Date);
            if (Main.OtherUser.Length > 0) notice.Child = Ui.Notice(Ui.Text(string.Format(L.T("The app runs with another account than yours ({0}). Store apps, startup entries and personal settings shown here are those of the administrator account.",
                "L'appli tourne avec un autre compte que le tien ({0}). Les applis du Store, le démarrage et les réglages personnels affichés ici sont ceux du compte administrateur."), Main.OtherUser), 13), "TWarn");
            else if (Main.CameBack() != null)
            {
                Prog back = Main.CameBack();
                Grid g = Ui.Cols(0, -1);
                TextBlock t = Ui.Text(string.Format(L.T("{0} is back on this computer. It is still blocked: it cannot open.", "{0} est revenu sur cet ordinateur. Il est toujours bloqué : il ne peut pas s'ouvrir."), back.Name), 13);
                t.VerticalAlignment = VerticalAlignment.Center;
                Ui.At(g, t, 0, 0);
                Ui.At(g, Ui.Margin(Ui.Button(L.T("Uninstall again", "Désinstaller à nouveau"), null, "SzButton", delegate { if (Blocker.IsEdge(back)) Main.BlockEdge(); else Main.Uninstall(new List<Prog> { back }, false); }), 16, 0, 0, 0), 0, 1);
                notice.Child = Ui.Notice(g, "TWarn");
            }
            else if (q > 0)   // l'erreur la plus facile à faire : croire que la quarantaine a libéré de la place
            {
                Grid g = Ui.Cols(0, -1);
                TextBlock t = Ui.Text(string.Format(L.T("{0} are waiting in quarantine. That space is not free yet: empty the quarantine when you are sure you no longer need these files.",
                    "{0} attendent en quarantaine. Cette place n'est pas encore libérée : vide la quarantaine quand tu es sûr de ne plus avoir besoin de ces fichiers."), L.Size(q)) + (days >= 30 ? " " + string.Format(L.T("The oldest has been there for {0} days.", "Le plus ancien y est depuis {0} jours."), days) : ""), 13);
                t.VerticalAlignment = VerticalAlignment.Center;
                Ui.At(g, t, 0, 0);
                Ui.At(g, Ui.Margin(Ui.Button(L.T("See", "Voir"), null, "SzButton", delegate { Main.Go("cleanup"); }), 16, 0, 0, 0), 0, 1);
                notice.Child = Ui.Notice(g, "TWarn");
            }
            notice.Visibility = notice.Child == null ? Visibility.Collapsed : Visibility.Visible;
            Fill();
        }

        // Âge en jours d'une date de manifeste ("2026-12-09 21:59").
        internal static int AgeOf(string date)
        {
            DateTime d;
            return date.Length >= 10 && DateTime.TryParseExact(date.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? Math.Max(0, (int)(DateTime.Now - d).TotalDays) : 0;
        }

        public void SizesChanged(bool finished)
        {
            foreach (ProgRow r in shown) { r.Changed("Size"); r.Changed("SizeWeight"); r.Changed("Used"); }
            if (finished) Fill();   // retrie une seule fois à la fin, pour que les lignes ne bougent pas sous la souris
            if (Main.CurrentPage == this) Main.UpdateTitle();
        }

        bool Keep(Prog p, string[] words)
        {
            if (p.IsUpdate && !Settings.On("showUpdates", false)) return false;
            if (p.IsSystem && !Settings.On("showSystem", false)) return false;
            if (Main.DriveFilter.Length > 0 && p.Drive != Main.DriveFilter) return false;
            if (kind == "store" ? !p.IsStore : kind == "orphan" ? !p.IsFolder : kind == "broken" ? !p.Broken : kind == "desktop" && (p.IsStore || p.IsFolder)) return false;
            string hay = p.Name + " " + p.Publisher;
            return words.All(w => L.Culture.CompareInfo.IndexOf(hay, w, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
        }

        void Fill()
        {
            if (list == null) return;
            string[] words = search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var keep = new HashSet<string>(Selected.Select(MainWindow.Id));
            FillKinds();
            Comparison<Prog> by;
            StringComparer cc = StringComparer.CurrentCultureIgnoreCase;
            if (sort == "size") by = (a, b) => a.Shown.CompareTo(b.Shown);
            else if (sort == "date") by = (a, b) => string.CompareOrdinal(a.InstallDate, b.InstallDate);
            else if (sort == "used") by = (a, b) => a.LastUsed.CompareTo(b.LastUsed);
            else if (sort == "drive") by = (a, b) => string.CompareOrdinal(a.Drive, b.Drive);
            else by = (a, b) => cc.Compare(a.Name, b.Name);
            List<Prog> ps = Main.All.Where(p => Keep(p, words)).ToList();
            ps.Sort((a, b) => { if (sort == "used" && (a.LastUsed == DateTime.MinValue) != (b.LastUsed == DateTime.MinValue)) return a.LastUsed == DateTime.MinValue ? 1 : -1;   // date inconnue : toujours en bas
                int c = ascending ? by(a, b) : by(b, a); if (c == 0) c = cc.Compare(a.Name, b.Name); return c != 0 ? c : string.CompareOrdinal(MainWindow.Id(a), MainWindow.Id(b)); });
            shown = ps.Select(p => { ProgRow r; if (!rows.TryGetValue(p, out r)) rows[p] = r = new ProgRow(p); return r; }).ToList();
            foreach (Prog gone in rows.Keys.Except(Main.All).ToList()) rows.Remove(gone);

            filling = true;
            var sv = list.Template == null ? null : FindChild<ScrollViewer>(list);
            double offset = sv == null ? 0 : sv.VerticalOffset;
            list.ItemsSource = shown;
            foreach (ProgRow r in shown) if (keep.Contains(MainWindow.Id(r.P))) list.SelectedItems.Add(r);
            var visible = new HashSet<string>(shown.Select(r => MainWindow.Id(r.P)));
            hidden.Clear();
            if (!viewing) foreach (Prog p in Main.All) { string id = MainWindow.Id(p); if (keep.Contains(id) && !visible.Contains(id)) hidden.Add(id); }
            if (sv != null && offset > 0) sv.ScrollToVerticalOffset(offset);
            filling = false;

            foreach (var h in headers)
            {
                bool on = h.Key == sort;
                h.Value.Content = h.Value.Tag + (on ? ascending ? "  ▲" : "  ▼" : "");
                Ui.Color(h.Value, Control.ForegroundProperty, on ? "TLink" : "TMuted");
            }
            empty.Text = shown.Count > 0 ? "" : Main.Loading && Main.All.Count == 0 ? L.T("Reading...", "Lecture...") :
                kind == "orphan" ? L.T("No orphan folder: every program folder has its uninstaller.", "Aucun dossier orphelin : chaque dossier de programme a son désinstalleur.") : kind == "broken" ? L.T("No broken entry.", "Aucune entrée cassée.") : L.T("No program matches these filters.", "Aucun programme ne correspond à ces filtres.");
            ShowDetails();
            if (Main.CurrentPage == this) Main.UpdateTitle();
        }

        static T FindChild<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(d, i);
                T hit = c as T ?? FindChild<T>(c);
                if (hit != null) return hit;
            }
            return null;
        }

        // ================================================================ fiche
        static void Fact(StackPanel s, string label, string value, bool path = false)
        {
            if (string.IsNullOrEmpty(value)) return;
            TextBlock l = Ui.Text(label, 11.5, "TMuted");
            l.Margin = new Thickness(0, 11, 0, 1);
            s.Children.Add(l);
            TextBlock v = Ui.Text(value, 13);
            if (path) { v.TextWrapping = TextWrapping.Wrap; v.MaxHeight = 54; v.TextTrimming = TextTrimming.CharacterEllipsis; v.ToolTip = value; }
            s.Children.Add(v);
        }

        public static string Names(List<Prog> l) { return string.Join(", ", l.Take(5).Select(o => o.Name).ToArray()) + (l.Count > 5 ? " +" + (l.Count - 5) : ""); }

        void ShowDetails()
        {
            List<Prog> sel = Selected;
            List<Prog> away = hidden.Count == 0 ? new List<Prog>() : sel.Where(p => hidden.Contains(MainWindow.Id(p))).ToList();
            bar.Visibility = away.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (away.Count > 0)
            {
                Grid b = Ui.Cols(0, -1, -1);
                TextBlock bt = Ui.Text(L.Count(away.Count, "ticked program is hidden by the search or a filter: ", "ticked programs are hidden by the search or a filter: ", "programme coché est caché par la recherche ou un filtre : ", "programmes cochés sont cachés par la recherche ou un filtre : ") + Names(away), 13);
                bt.VerticalAlignment = VerticalAlignment.Center;
                Ui.At(b, bt, 0, 0);
                Ui.At(b, Ui.Margin(Ui.Button(L.T("Show them", "Les voir"), null, "SzButton", ShowAll), 14, 0, 0, 0), 0, 1);
                Ui.At(b, Ui.Margin(Ui.Button(L.T("Untick them", "Les décocher"), null, "QuietButton", delegate { hidden.Clear(); ShowDetails(); }), 6, 0, 0, 0), 0, 2);
                bar.Child = Ui.Notice(b, "TAccent");
            }
            Grid g = Ui.Rows(0, -1);
            var s = new StackPanel { Margin = new Thickness(18, 18, 18, 8) };
            Ui.At(g, new ScrollViewer { Content = s, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }, 0, 0);
            var actions = new StackPanel { Margin = new Thickness(18, 8, 18, 18) };
            Ui.At(g, actions, 1, 0);
            if (sel.Count == 0)
            {
                TextBlock ic = Ui.Glyph("\uE71D", 34, "TFaint");
                ic.HorizontalAlignment = HorizontalAlignment.Center; ic.Margin = new Thickness(0, 60, 0, 16);
                s.Children.Add(ic);
                TextBlock t = Ui.Text(L.T("Choose a program to see its details.\n\nTick several to uninstall them one after the other.", "Choisis un programme pour voir sa fiche.\n\nCoches-en plusieurs pour les désinstaller à la suite."), 13, "TMuted");
                t.TextAlignment = TextAlignment.Center;
                s.Children.Add(t);
            }
            else if (sel.Count > 1)
            {
                s.Children.Add(Ui.Text(L.Count(sel.Count, "program selected", "programs selected", "programme choisi", "programmes choisis"), 16, "TText", true));
                TextBlock total = Ui.Text(L.Size(sel.Sum(p => p.Shown)), 27, "TText", true);
                total.Margin = new Thickness(0, 4, 0, 12);
                s.Children.Add(total);
                foreach (Prog p in sel.Take(14)) s.Children.Add(Ui.Margin(Ui.Text("•  " + p.Name, 13, "TMuted"), 0, 2, 0, 2));
                if (sel.Count > 14) s.Children.Add(Ui.Text("...", 13, "TMuted"));
                Add(actions, string.Format(L.T("Uninstall all {0}", "Désinstaller les {0}"), sel.Count), "\uE74D", "AccentButton", !Main.Busy, delegate { Main.Uninstall(sel, false); });
                Add(actions, L.T("Move them...", "Les déplacer..."), "\uE8DE", "SzButton", !Main.Busy && sel.All(p => !p.IsStore), delegate { Main.Move(sel); });
                List<Prog> hard = sel.Where(MainWindow.CanForce).ToList();
                if (hard.Count > 0) Add(actions, L.T("Stuck? Force the removal", "Ça bloque ? Forcer la suppression"), null, "QuietButton", !Main.Busy, delegate { Main.Uninstall(hard, true); });
                Add(actions, L.T("Clear selection", "Annuler la sélection"), null, "QuietButton", true, delegate { hidden.Clear(); list.SelectedItems.Clear(); ShowDetails(); });
            }
            else
            {
                Prog p = sel[0];
                Grid id = Ui.Cols(-1, 0);
                var im = new Image { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 13, 0) };
                RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
                im.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Icon") { Source = rows.ContainsKey(p) ? rows[p] : new ProgRow(p) });
                Ui.At(id, im, 0, 0);
                var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                who.Children.Add(Ui.Text(p.Name, 16, "TText", true));
                if (p.Publisher.Length > 0) who.Children.Add(Ui.Margin(Ui.Text(p.Publisher, 13, "TMuted"), 0, 2, 0, 0));
                Ui.At(id, who, 0, 1);
                s.Children.Add(id);
                string note = p.Blocked && p.IsStore ? L.T("Blocked: once uninstalled, Windows will not install it again by itself.", "Bloqué : une fois désinstallé, Windows ne le réinstallera pas tout seul.")
                    : p.Blocked ? L.T("Blocked: this program can no longer open. You can unblock it by right-clicking it, or in Settings.", "Bloqué : ce programme ne peut plus s'ouvrir. Tu peux le débloquer par un clic droit, ou dans Réglages.")
                    : p.Broken ? L.T("Its uninstaller is gone: Windows only kept this entry. You can remove it, with whatever is left of the program.", "Son désinstalleur a disparu : Windows n'a gardé que cette entrée. Tu peux la retirer, avec ce qui reste du programme.")
                    : p.Service.Length > 0 ? string.Format(L.T("A Windows service runs from this folder ({0}). It is probably still useful, often the anti-cheat of a game: do not remove it.", "Un service Windows tourne depuis ce dossier ({0}). Il sert sans doute encore, souvent à l'anti-triche d'un jeu : ne le supprime pas."), p.Service)
                    : p.PartOf.Length > 0 ? string.Format(L.T("This folder sits with the installed programs of {0}: it may be one of their parts.", "Ce dossier est rangé avec les programmes installés de {0} : c'est peut-être l'un de leurs composants."), p.PartOf)
                    : p.IsFolder ? L.T("This folder has no uninstaller. It may be a leftover, or a game managed by its own launcher.", "Ce dossier n'a pas de désinstalleur. C'est peut-être un reste, ou un jeu géré par son propre lanceur.")
                    : p.IsProtected ? L.T("Windows does not allow this app to be uninstalled.", "Windows ne permet pas de désinstaller cette appli.") : "";
                if (note.Length > 0) s.Children.Add(Ui.Margin(Ui.Notice(Ui.Text(note, 12.5), "TWarn"), 0, 14, 0, 2));
                string folder = Mover.FolderOf(p);
                bool moved = folder != null && Mover.IsMoved(folder);
                Fact(s, L.T("Size", "Taille"), p.Shown > 0 ? L.Size(p.Shown) : p.SizePending ? L.T("measuring...", "calcul...") : p.Broken ? L.T("no file left", "plus aucun fichier") : L.T("unknown", "inconnue"));
                Fact(s, L.T("Version", "Version"), p.Version);
                Fact(s, L.T("Installed", "Installé le"), L.Date(p.InstallDate));
                Fact(s, L.T("Last used", "Dernière utilisation"), L.Date(p.LastUsed));
                Fact(s, L.T("Folder", "Dossier") + (p.FolderGuessed ? L.T(" (found by its name)", " (trouvé d'après son nom)") : ""), folder ?? L.T("unknown", "inconnu"), true);
                if (p.Contains.Count > 0) Fact(s, L.T("Other programs in its folder (not counted)", "Autres programmes dans son dossier (non comptés)"), Names(p.Contains));
                if (moved) Fact(s, L.T("Moved to", "Déplacé vers"), Locator.RealPath(folder), true);
                Fact(s, p.IsFolder || p.IsStore ? L.T("Source", "Source") : L.T("Installed for", "Installé pour"), L.Get(p.SourceKey));

                Add(actions, p.IsFolder ? L.T("Remove the folder", "Supprimer le dossier") : p.Broken ? L.T("Remove this entry", "Retirer cette entrée") : L.T("Uninstall", "Désinstaller"), "\uE74D", "AccentButton", !Main.Busy && !p.IsProtected, delegate { Main.Uninstall(sel, p.Broken); });
                Grid two = Ui.Cols(0, 0);
                Button open = Ui.Button(L.T("Open folder", "Ouvrir"), "\uE838", "SzButton", delegate { Ui.Open(folder, false); });
                open.IsEnabled = folder != null;
                Button move = moved ? Ui.Button(L.T("Move back", "Ramener"), "\uE7A7", "SzButton", delegate { Main.MoveBack(p, folder); }) : Ui.Button(L.T("Move", "Déplacer"), "\uE8DE", "SzButton", delegate { Main.Move(sel); });
                move.IsEnabled = folder != null && !p.IsStore && !Main.Busy;
                open.Padding = move.Padding = new Thickness(8, 6, 8, 6);
                Ui.At(two, Ui.Margin(open, 0, 0, 4, 0), 0, 0); Ui.At(two, Ui.Margin(move, 4, 0, 0, 0), 0, 1);
                actions.Children.Add(Ui.Margin(two, 0, 8, 0, 0));
                if (!p.IsFolder && !p.IsStore && !p.Broken) Add(actions, L.T("Stuck? Force the removal", "Ça bloque ? Forcer la suppression"), null, "QuietButton", !Main.Busy, delegate { Main.Uninstall(sel, true); });
            }
            details.Child = g;
        }

        static void Add(StackPanel s, string text, string glyph, string style, bool enabled, Action click)
        {
            Button b = Ui.Button(text, glyph, style, click);
            b.IsEnabled = enabled;
            if (style == "AccentButton") b.MinHeight = 38;
            b.Margin = new Thickness(0, s.Children.Count == 0 ? 0 : 8, 0, 0);
            s.Children.Add(b);
        }

        // ================================================================ menu, clavier, export
        public ContextMenu BuildMenu()
        {
            List<Prog> sel = Selected;
            var m = new ContextMenu();
            if (sel.Count == 1)
            {
                Prog p = sel[0];
                string folder = Mover.FolderOf(p);
                bool moved = folder != null && Mover.IsMoved(folder);
                Ui.Item(m, L.T("Open its folder", "Ouvrir son dossier"), "\uE838", folder != null, delegate { Ui.Open(folder, false); });
                if (moved) Ui.Item(m, L.T("Move back to its original place", "Ramener à son emplacement d'origine"), "\uE7A7", !Main.Busy, delegate { Main.MoveBack(p, folder); });
                else Ui.Item(m, L.T("Move to another folder or drive...", "Déplacer vers un autre dossier ou disque..."), "\uE8DE", folder != null && !p.IsStore && !Main.Busy, delegate { Main.Move(sel); });
                Ui.Item(m, L.T("Analyze its folder", "Analyser son dossier"), "\uEDA2", folder != null, delegate { Main.Go("disk"); Main.Get<DiskPage>().Scan(folder, false); });
                Ui.Item(m, L.T("Copy name", "Copier le nom"), "\uE8C8", true, delegate { try { Clipboard.SetText(p.Name); } catch { } });
                m.Items.Add(new Separator());
                Ui.Item(m, p.IsFolder ? L.T("Remove the folder...", "Supprimer le dossier...") : L.T("Uninstall...", "Désinstaller..."), "\uE74D", !Main.Busy && !p.IsProtected, delegate { Main.Uninstall(sel, false); });
                if (!p.IsFolder && !p.IsStore) Ui.Item(m, L.T("Force removal...", "Forcer la suppression..."), "\uE75C", !Main.Busy, delegate { Main.Uninstall(sel, true); });
                BlockItem ban = Blocker.For(p);
                if (p.Blocked) Ui.Item(m, L.T("Unblock", "Débloquer"), "\uE785", !Main.Busy, delegate { Main.Unblock(ban, "programs"); });
                else if (ban != null) Ui.Item(m, p.IsStore ? L.T("Keep it from coming back...", "L'empêcher de revenir...") : L.T("Block...", "Bloquer..."), "\uE72E", !Main.Busy, delegate { Main.Block(p); });
            }
            else
            {
                Ui.Item(m, string.Format(L.T("Move {0} programs to another drive...", "Déplacer {0} programmes vers un autre disque..."), sel.Count), "\uE8DE", !Main.Busy && sel.All(p => !p.IsStore), delegate { Main.Move(sel); });
                Ui.Item(m, string.Format(L.T("Uninstall {0} programs...", "Désinstaller {0} programmes..."), sel.Count), "\uE74D", !Main.Busy, delegate { Main.Uninstall(sel, false); });
                List<Prog> hard = sel.Where(MainWindow.CanForce).ToList();
                if (hard.Count > 0) Ui.Item(m, L.T("Force removal...", "Forcer la suppression..."), "\uE75C", !Main.Busy, delegate { Main.Uninstall(hard, true); });
            }
            return m;
        }

        public override bool Key(KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); search.SelectAll(); return true; }
            if (e.Key == System.Windows.Input.Key.Escape && search.IsKeyboardFocused && search.Text.Length > 0) { search.Text = ""; return true; }
            if (e.Key == System.Windows.Input.Key.Delete && !search.IsKeyboardFocused && Selected.Count > 0) { Main.Uninstall(Selected, false); return true; }
            return false;
        }

        static string Csv(string s)
        {
            s = s ?? "";
            if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s;   // un tableur exécuterait la cellule comme une formule
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        public string ToCsv()
        {
            string sep = L.Culture.TextInfo.ListSeparator;
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(sep, new[] { L.T("Name", "Nom"), L.T("Publisher", "Éditeur"), L.T("Version", "Version"), L.T("Size (bytes)", "Taille (octets)"), L.T("Installed", "Installé le"), L.T("Last used", "Utilisé le"), L.T("Drive", "Disque"), L.T("Folder", "Dossier"), L.T("Source", "Source") }.Select(Csv).ToArray()));
            foreach (ProgRow r in shown)
                sb.AppendLine(string.Join(sep, new[] { Csv(r.P.Name), Csv(r.P.Publisher), Csv(r.P.Version), r.P.Shown.ToString(CultureInfo.InvariantCulture), Csv(r.P.InstallDate), Csv(r.P.LastUsed == DateTime.MinValue ? "" : r.P.LastUsed.ToString("yyyyMMdd", CultureInfo.InvariantCulture)), Csv(r.Drive), Csv(r.P.Folder), Csv(L.Get(r.P.SourceKey)) }));
            return sb.ToString();
        }

        void Export()
        {
            var d = new Microsoft.Win32.SaveFileDialog { FileName = L.T("programs", "programmes") + "-" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv", Filter = "CSV|*.csv" };
            if (d.ShowDialog(Main) != true) return;
            try { File.WriteAllText(d.FileName, ToCsv(), new UTF8Encoding(true)); Toast.Show(L.T("List exported: ", "Liste exportée : ") + d.FileName); }
            catch (Exception ex) { Toast.Show(ex.Message, true); }
        }

        // ================================================================ mode chasseur : glisser la cible sur une fenêtre
        Button HunterButton()
        {
            Button b = Ui.Button(L.T("Point at a window", "Viser une fenêtre"), "\uE8B0", "SzButton", delegate { });
            b.ToolTip = L.T("Find a program by its window: hold this button, drag it onto the window, release", "Trouver un programme par sa fenêtre : maintiens ce bouton, glisse jusqu'à la fenêtre, relâche");
            aim = b; aimFull = b.Content;
            b.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { b.CaptureMouse(); Mouse.OverrideCursor = Cursors.Cross; e.Handled = true; };
            b.LostMouseCapture += delegate { Mouse.OverrideCursor = null; };
            b.PreviewMouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (!b.IsMouseCaptured) return;
                e.Handled = true;
                string exe = Hunter.ExeUnderCursor();
                b.ReleaseMouseCapture();
                if (exe.Length == 0) { Toast.Show((string)b.ToolTip); return; }
                Prog p = Hunter.Match(exe, Main.All);
                if (p == null) { Toast.Show(string.Format(L.T("No installed program found for {0}", "Aucun programme installé trouvé pour {0}"), exe), true); return; }
                Select(p);
                Main.Activate();
            };
            return b;
        }
    }
}
