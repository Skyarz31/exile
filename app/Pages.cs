// Exile - pages Espace disque, Démarrage, Quarantaine, Surveillance et Réglages. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Exile
{
    // ================================================================ Espace disque
    class DiskRow
    {
        public readonly Entry E; readonly bool file, note;
        public DiskRow(Entry e, bool asFile, bool asNote = false) { E = e; file = asFile; note = asNote; }
        public string Path { get { return E.Path; } }
        public string Name { get { return note ? E.Path : System.IO.Path.GetFileName(E.Path); } }
        public string Sub { get { return file ? System.IO.Path.GetDirectoryName(E.Path) : ""; } }
        public Visibility SubVisible { get { return file ? Visibility.Visible : Visibility.Collapsed; } }
        public string Glyph { get { return note ? "\uE72E" : E.IsDir ? "\uE8B7" : "\uE8A5"; } }
        public string Arrow { get { return E.IsDir ? "\uE76C" : ""; } }
        public double Pct { get { return E.Pct; } }
        public string PctText { get { return E.Pct.ToString(E.Pct >= 10 ? "0" : "0.0", L.Culture) + " %"; } }
        public string Size { get { return L.Size(E.Size); } }
        public Visibility MoreVisible { get { return note ? Visibility.Collapsed : Visibility.Visible; } }
        public string MoreText { get { return L.T("More actions", "Autres actions"); } }
        public string MoreName { get { return MoreText + " " + Name; } }
        public override string ToString() { return Name + ", " + Size + ", " + PctText; }
    }

    class DiskPage : PageBase
    {
        class Result { public List<Entry> Entries, Big; public bool Old; }   // Old : une opération a eu lieu depuis
        readonly Dictionary<string, Result> cache = new Dictionary<string, Result>(StringComparer.OrdinalIgnoreCase);   // revenir en arrière est immédiat
        readonly DriveTiles tiles; readonly ListBox list; readonly StackPanel crumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock empty; readonly ProgressBar spin = Ui.Spinner();
        CancellationTokenSource cts;
        string path = ""; string view = "folders"; bool scanning;
        readonly RoomView room; readonly Border results, views; readonly Button another, explore;
        public bool Busy { get { return scanning || room.Busy; } }

        public override string Title { get { return L.T("Disk space", "Espace disque"); } }
        public override string Subtitle { get { return L.T("What takes room, and where to start when a drive is full. Nothing is removed without asking you.", "Ce qui prend de la place, et par où commencer quand un disque est plein. Rien n'est retiré sans te demander."); } }

        public DiskPage(MainWindow m) : base(m)
        {
            foreach (double h in new double[] { -1, -1, 0 }) RowDefinitions.Add(new RowDefinition { Height = h < 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            tiles = new DriveTiles(delegate(string d) { if (view == "room") { room.Open(d); tiles.Fill(d); } else Scan(d, false); });
            Ui.At(this, tiles, 0, 0);
            Grid tools = Ui.Cols(0, -1, -1);
            tools.Margin = new Thickness(10, 9, 10, 9); tools.MinHeight = 34;
            Ui.At(tools, new ScrollViewer { Content = crumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }, 0, 0);
            Ui.At(tools, Ui.Margin(views = Ui.Segmented(view, OnView, "folders", L.T("Folders", "Dossiers"), "files", L.T("Biggest files", "Plus gros fichiers"), "room", L.T("Make room", "Faire de la place")), 10, 0, 6, 0), 0, 1);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(another = Ui.IconButton("\uE8DA", L.T("Analyze another folder...", "Analyser un autre dossier..."), delegate { string p = FolderPicker.Pick(L.T("Folder to analyze", "Dossier à analyser")); if (p != null) Scan(p, false); }));
            right.Children.Add(explore = Ui.IconButton("\uE838", L.T("Open in Explorer", "Ouvrir dans l'Explorateur"), delegate { if (path.Length > 0) Ui.Open(path, false); }));
            right.Children.Add(Ui.IconButton("\uE72C", L.T("Analyze again", "Analyser à nouveau"), delegate { if (view == "room") room.Measure(); else if (path.Length > 0) Scan(path, true); }));
            Ui.At(tools, right, 0, 2);
            Ui.At(this, Ui.Margin(Ui.Card(tools), 0, 0, 0, 10), 1, 0);

            var body = new Grid();
            list = Ui.List("DiskRow", SelectionMode.Single);
            list.MouseDoubleClick += delegate { Enter(); };
            list.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) { Enter(); e.Handled = true; } };
            Ui.RowMenu(list, delegate(object row)
            {
                var r = (DiskRow)row;
                if (!Fs.Exists(r.Path)) return null;
                var menu = new ContextMenu();
                if (r.E.IsDir) Ui.Item(menu, L.T("Look inside", "Voir l'intérieur"), "\uE8B7", true, delegate { Scan(r.Path, false); });
                Ui.Item(menu, L.T("Show in Explorer", "Afficher dans l'Explorateur"), "\uE838", true, delegate { Ui.Open(r.Path, true); });
                Ui.Item(menu, L.T("Copy path", "Copier le chemin"), "\uE8C8", true, delegate { try { Clipboard.SetText(r.Path); } catch { } });
                menu.Items.Add(new Separator());
                Ui.Item(menu, L.T("Move to quarantine...", "Mettre en quarantaine..."), "\uE7B8", !Main.Busy, delegate { Main.Discard(r.Path); });
                return menu;
            });
            body.Children.Add(list);
            var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 420 };
            empty = Ui.Text("", 14, "TMuted"); empty.TextAlignment = TextAlignment.Center;
            center.Children.Add(empty);
            center.Children.Add(Ui.Margin(spin, 60, 16, 60, 0));
            body.Children.Add(center);
            results = Ui.ListCard(body);
            Ui.At(this, results, 2, 0);
            room = Ui.At(this, new RoomView(Main) { Visibility = Visibility.Collapsed }, 2, 0);
            SizeChanged += delegate(object s, SizeChangedEventArgs e) { tiles.Shrink(e.NewSize.Height < 600); };
            Show();
        }

        void OnView(string v)
        {
            view = v;
            bool r = v == "room";
            room.Visibility = r ? Visibility.Visible : Visibility.Collapsed; if (r) crumbs.Children.Clear();
            results.Visibility = another.Visibility = explore.Visibility = r ? Visibility.Collapsed : Visibility.Visible;
            if (r) { string d = path.Length >= 3 && path[1] == ':' ? path.Substring(0, 3) : Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); room.Open(d); tiles.Fill(d); }
            else { DataChanged(); Show(); }
        }
        public void OpenRoom()
        {
            RadioButton b = ((StackPanel)views.Child).Children.OfType<RadioButton>().First(x => (string)x.Tag == "room");
            b.IsChecked = true; OnView("room");
        }

        public override void Shown() { if (view != "room" && path.Length > 0 && !scanning) { Result r; if (cache.TryGetValue(path, out r) && r.Old) Scan(path, false); } }

        // Une opération a pu changer les tailles : les dossiers déjà analysés seront relus au prochain affichage.
        public void Forget()
        {
            foreach (Result r in cache.Values) r.Old = true;
            if (Main.CurrentPage == this) Shown();
        }

        // Un élément vient de partir : on corrige les chiffres affichés au lieu de tout relire (un disque entier prend une minute).
        public void Gone(string gone, long size)
        {
            Func<string, string, bool> under = (p, d) => (p.TrimEnd('\\') + "\\").StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
            foreach (string k in cache.Keys.ToList())
            {
                if (under(k, gone)) { cache.Remove(k); continue; }
                if (!under(gone, k)) continue;
                Result r = cache[k];
                r.Entries.RemoveAll(e => under(e.Path, gone)); r.Big.RemoveAll(e => under(e.Path, gone));
                foreach (Entry e in r.Entries) if (under(gone, e.Path)) e.Size = Math.Max(0, e.Size - size);
            }
            Show();
        }

        public override void DataChanged()
        {
            if (view == "room") { room.Fill(); return; }
            tiles.Fill(path.Length > 0 ? Path.GetPathRoot(path) : "");
        }

        void Enter()
        {
            var r = list.SelectedItem as DiskRow;
            if (r == null) return;
            if (r.E.IsDir) Scan(r.Path, false); else if (Fs.Exists(r.Path)) Ui.Open(r.Path, true);
        }

        public override bool Key(KeyEventArgs e)
        {
            if (view == "room") return false;
            var r = list.SelectedItem as DiskRow;
            if (e.Key == System.Windows.Input.Key.Delete && r != null && Fs.Exists(r.Path)) { Main.Discard(r.Path); return true; }
            string up = path.Length <= 3 ? null : Path.GetDirectoryName(path.TrimEnd('\\'));   // null à la racine d'un partage réseau
            if (e.Key != System.Windows.Input.Key.Back || up == null) return false;
            Scan(up, false);
            return true;
        }

        public async void Scan(string target, bool again)
        {
            if (target.Length == 2) target += "\\";
            if (cts != null) cts.Cancel();
            var mine = cts = new CancellationTokenSource();
            path = target;
            DataChanged();
            if (again) foreach (string k in cache.Keys.Where(k => k.StartsWith(target, StringComparison.OrdinalIgnoreCase)).ToList()) cache.Remove(k);
            Result known;
            if (!cache.TryGetValue(target, out known) || known.Old)
            {
                scanning = true; Show();
                var r = new Result { Big = new List<Entry>() };
                r.Entries = await Task.Run(() => Disk.Children(target, mine.Token, r.Big));
                if (mine.IsCancellationRequested) return;
                cache[target] = r;
            }
            scanning = false;
            Show();
        }

        void Show()
        {
            crumbs.Children.Clear();
            if (view == "room") return;
            string share = path.StartsWith("\\\\") ? Path.GetPathRoot(path) : "", acc = "";   // un partage réseau (\\serveur\partage) forme un seul maillon
            foreach (string part in (share.Length > 0 ? new[] { share } : new string[0]).Concat(path.Substring(share.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)))
            {
                acc = part == share ? share : acc.Length == 0 ? part + "\\" : Path.Combine(acc, part);
                string go = acc;
                if (crumbs.Children.Count > 0) crumbs.Children.Add(Ui.Glyph("\uE76C", 9, "TFaint"));
                crumbs.Children.Add(Ui.Button(part, null, "QuietButton", delegate { Scan(go, false); }));
            }
            Result r;
            cache.TryGetValue(path, out r);
            bool ready = r != null && !scanning;   // d'anciens chiffres restent affichés plutôt que rien
            list.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            spin.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
            empty.Visibility = ready && r.Entries.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            empty.Text = scanning ? string.Format(L.T("Analyzing {0}\nA whole drive can take a minute.", "Analyse de {0}\nUn disque entier peut prendre une minute."), path) : ready ? L.T("This folder is empty, or Windows does not allow reading it.", "Ce dossier est vide, ou Windows interdit de le lire.") : L.T("Click a drive to see what fills it.", "Clique sur un disque pour voir ce qui le remplit.");
            if (!ready) return;
            var rows = new List<DiskRow>();
            List<Entry> src = view == "files" ? r.Big : r.Entries;
            long total = r.Entries.Sum(e => e.Size), hidden = 0;
            if (view == "folders" && path.Length == 3)
                try { var d = new DriveInfo(path); hidden = d.TotalSize - d.TotalFreeSpace - total; } catch { }
            if (hidden < 512L << 20) hidden = 0;   // petit écart normal (clusters, tables du système de fichiers)
            total += hidden;
            foreach (Entry e in src) { e.Pct = total > 0 ? 100.0 * e.Size / total : 0; rows.Add(new DiskRow(e, view == "files")); }
            if (hidden > 0)
            {
                var row = new DiskRow(new Entry { Path = L.T("Reserved by Windows or not readable (restore points, protected folders...)", "Réservé par Windows ou illisible (points de restauration, dossiers protégés...)"), Size = hidden, Pct = 100.0 * hidden / total }, false, true);
                int at = rows.FindIndex(x => x.E.Size < hidden);
                rows.Insert(at < 0 ? rows.Count : at, row);
            }
            list.ItemsSource = rows;
        }
    }

    // ================================================================ Démarrage
    class StartRow : INotifyPropertyChanged
    {
        public readonly StartItem S; readonly StartupPage page; ImageSource icon; bool asked;
        public StartRow(StartItem s, StartupPage p) { S = s; page = p; }
        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) { PropertyChangedEventHandler h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(n)); }
        public string Name { get { return S.Title.Length > 0 ? S.Title : S.Name; } }
        public string Raw { get { return S.Name; } }
        public string MissingText { get { return L.T("Program not found", "Programme introuvable"); } }
        public string RemoveText { get { return L.T("Remove this entry", "Retirer cette entrée"); } }
        public string RemoveName { get { return RemoveText + " " + Name; } }
        public Visibility MissingVisible { get { return S.Missing && S.Removable ? Visibility.Visible : Visibility.Collapsed; } }
        public string MoreText { get { return L.T("More actions", "Autres actions"); } }
        public string MoreName { get { return MoreText + " " + Name; } }
        public override string ToString() { return Name + ", " + (S.Enabled ? L.T("on", "activé") : L.T("off", "désactivé")); }
        public string Command { get { return S.Command; } }
        public string Publisher { get { return !S.Missing ? S.Publisher : S.Removable ? "" : MissingText; } }
        public string Source
        {
            get
            {
                return S.Kind == StartKind.Store ? "Microsoft Store" : S.Kind == StartKind.Service ? L.T("Service", "Service") : S.Kind == StartKind.Task ? L.T("Scheduled task", "Tâche planifiée") : S.Kind == StartKind.Folder ? L.T("Startup folder", "Dossier Démarrage") : S.AllUsers ? L.T("Every account", "Tous les comptes") : L.T("This account", "Ce compte");
            }
        }
        public bool Enabled
        {
            get { return S.Enabled; }
            set
            {
                if (busy || value == S.Enabled) return;
                if (page.Denied(S)) { page.Dispatcher.BeginInvoke(new Action(delegate { Raise("Enabled"); })); return; }
                if (S.Kind == StartKind.Service && !value && !Dlg.Show(Name, L.T("Stop starting this service with Windows? Its program can still start it when needed. Leave it on if it belongs to an antivirus, a driver or a device you use.", "Ne plus lancer ce service avec Windows ? Son programme pourra encore le démarrer au besoin. Laisse-le activé s'il appartient à un antivirus, un pilote ou un appareil dont tu te sers."), new[] { S.Name, S.Command }, L.T("Turn off", "Désactiver"), false)) { page.Dispatcher.BeginInvoke(new Action(delegate { Raise("Enabled"); })); return; }
                // Les tâches et les services passent par un outil de Windows qui peut prendre une seconde : pas dans le fil de l'interface.
                if (S.Kind != StartKind.Task && S.Kind != StartKind.Service)
                {
                    try { Startup.Set(S, value); } catch (Exception ex) { Refused(ex); }
                    Raise("Enabled"); page.Updated();
                    return;
                }
                busy = true;
                Task.Run(() => { Exception fail = null; try { Startup.Set(S, value); } catch (Exception ex) { fail = ex; }
                    page.Dispatcher.BeginInvoke(new Action(delegate { busy = false; if (fail != null) Refused(fail); Raise("Enabled"); page.Updated(); })); });
            }
        }
        bool busy;
        static void Refused(Exception ex) { Toast.Show(L.T("Not changed: ", "Non modifié : ") + ex.Message, true); }
        public ImageSource Icon
        {
            get
            {
                if (S.App != null) { if (S.App.Icon == null && !asked) { asked = true; ProgIcons.Request(S.App, delegate { Raise("Icon"); }); } return S.App.Icon; }
                if (!asked) { asked = true; Task.Run(() => { icon = ProgIcons.FromFile(S.Exe, 0) ?? (File.Exists(S.FilePath) ? ProgIcons.Shell(S.FilePath) : null) ?? ProgIcons.Letter(Name); Raise("Icon"); }); }
                return icon;
            }
        }
    }

    class StartupPage : PageBase
    {
        readonly ListBox list; readonly TextBlock empty; List<StartRow> rows = new List<StartRow>(); bool loaded; string view = "programs";
        public override string Title { get { return L.T("Startup", "Démarrage"); } }
        public override string Subtitle
        {
            get
            {
                if (!loaded) return L.T("Programs that start with Windows.", "Les programmes qui se lancent avec Windows.");
                return string.Format(view == "services" ? L.T("{0} of {1} services start with Windows and run in the background. Those of Windows itself are not shown.", "{0} services sur {1} démarrent avec Windows et tournent en arrière-plan. Ceux de Windows lui-même ne sont pas montrés.") : L.T("{0} of {1} start with Windows. Turning one off deletes nothing: you can turn it back on at any time.", "{0} sur {1} se lancent avec Windows. En désactiver un ne supprime rien : tu peux le réactiver quand tu veux."), rows.Count(r => r.S.Enabled), rows.Count);
            }
        }

        public StartupPage(MainWindow m) : base(m)
        {
            Grid table = Ui.Rows(-1, 0);
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); RowDefinitions.Add(new RowDefinition());
            Border seg = Ui.Segmented(view, delegate(string v) { view = v; loaded = false; list.ItemsSource = null; Shown(); }, "programs", L.T("Programs", "Programmes"), "services", L.T("Services", "Services"));
            seg.HorizontalAlignment = HorizontalAlignment.Left;
            Grid bar = Ui.Cols(-1, 0, -1);
            Ui.At(bar, seg, 0, 0);
            if (Admin.Missing)
            {
                TextBlock hint = Ui.Text(L.T("Windows hides some scheduled tasks from ordinary programs.", "Windows cache certaines tâches planifiées aux programmes ordinaires."), 12.5, "TMuted");
                hint.VerticalAlignment = VerticalAlignment.Center;
                Ui.At(bar, Ui.Margin(hint, 14, 0, 14, 0), 0, 1);
                Ui.At(bar, Ui.Button(L.T("Restart as administrator now", "Redémarrer en administrateur maintenant"), null, "SzButton", delegate { if (!Main.Busy) Main.NeedAdmin("", "startup", null); }), 0, 2);
            }
            Ui.At(this, Ui.Margin(bar, 0, 0, 0, 10), 0, 0);
            Grid head = Ui.Cols(58, 0, 190, 150, 108);
            string[] names = { L.T("Name", "Nom"), L.T("Publisher", "Éditeur"), L.T("Source", "Source"), L.T("Starts", "Lancé") };
            for (int i = 0; i < 4; i++) { TextBlock t = Ui.Text(names[i], 12, "TMuted", true); t.VerticalAlignment = VerticalAlignment.Center; Ui.At(head, t, 0, i + 1); }
            var hb = new Border { Child = head, Padding = new Thickness(0, 9, 0, 9), BorderThickness = new Thickness(0, 0, 0, 1) };
            Ui.Color(hb, Border.BackgroundProperty, "TPanel"); Ui.Color(hb, Border.BorderBrushProperty, "TLine");
            Ui.At(table, hb, 0, 0);
            list = Ui.List("StartupRow", SelectionMode.Single);
            Ui.RowMenu(list, delegate(object row)
            {
                StartItem x = ((StartRow)row).S;
                var menu = new ContextMenu();
                Ui.Item(menu, L.T("Show the file", "Afficher le fichier"), "\uE838", File.Exists(x.Exe), delegate { Ui.Open(x.Exe, true); });
                Ui.Item(menu, L.T("Copy command", "Copier la commande"), "\uE8C8", true, delegate { try { Clipboard.SetText(x.Command); } catch { } });
                if (!x.Removable) return menu;
                menu.Items.Add(new Separator());
                Ui.Item(menu, L.T("Remove this entry...", "Retirer cette entrée..."), "\uE74D", !Main.Busy, delegate { Remove(x); });
                return menu;
            });
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(delegate(object s, RoutedEventArgs e)
            {
                var b = e.OriginalSource as Button;
                if (b != null && b.Tag as string == "remove" && !Main.Busy) Remove(((StartRow)b.DataContext).S);
            }));
            Ui.At(table, list, 1, 0);
            empty = Ui.Text("", 14, "TMuted"); empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center;
            Ui.At(table, empty, 1, 0);
            Ui.At(this, Ui.ListCard(table), 1, 0);
        }

        public void Updated() { if (Main.CurrentPage == this) Main.UpdateTitle(); }
        public bool Denied(StartItem s) { return s.AllUsers && Main.NeedAdmin("", "startup", null); }   // ce qui vaut pour tous les comptes demande des droits

        public override async void Shown()
        {
            if (!loaded) empty.Text = L.T("Reading...", "Lecture...");
            string asked = view; List<Prog> all = Main.All;
            List<StartItem> l = await Task.Run(() => asked == "services" ? Startup.Services() : Startup.List(all));
            if (asked != view) return;   // l'onglet a changé entre-temps
            loaded = true;
            rows = l.Select(s => new StartRow(s, this)).ToList();
            list.ItemsSource = rows;
            empty.Text = rows.Count == 0 ? L.T("Nothing starts with Windows.", "Rien ne se lance avec Windows.") : "";
            Updated();
        }

        async void Remove(StartItem x)
        {
            if (Denied(x)) return;
            if (!Dlg.Show(x.Title.Length > 0 ? x.Title : x.Name, L.T("Remove this startup entry? The program itself stays installed, and you can bring the entry back from the Quarantine page.", "Retirer cette entrée du démarrage ? Le programme reste installé, et tu peux remettre l'entrée depuis la page Quarantaine."), null, L.T("Remove", "Retirer"), false)) return;
            Main.Begin(x.Name);
            CleanResult r = null;
            try { r = await Task.Run(() => Cleaner.Run(new List<Residue> { x.ToResidue() }, x.Name + L.T(" (startup)", " (démarrage)"), false, false, null)); }
            catch (Exception ex) { Toast.Show(ex.Message, true); }
            Main.End();
            if (r != null && r.Errors.Count > 0) Toast.Show(r.Errors[0], true);
            Shown();
            Main.RefreshBatches();
        }
    }

    // ================================================================ Quarantaine
    class CleanupPage : PageBase
    {
        readonly StackPanel stack = new StackPanel();
        public override string Title { get { return L.T("Quarantine", "Quarantaine"); } }
        public override string Subtitle { get { return L.T("What you cleaned waits here and can be put back. Its space is only freed when you empty it.", "Ce que tu as nettoyé attend ici et peut être remis en place. Sa place n'est libérée que quand tu la vides."); } }

        public CleanupPage(MainWindow m) : base(m)
        {
            Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            DataChanged();
        }
        public override void Shown() { Main.RefreshBatches(); }

        public override void DataChanged()
        {
            stack.Children.Clear();
            List<QBatch> all = Main.Batches;
            long total = all.Sum(b => b.Size);
            Grid g = Ui.Cols(0, -1);
            var left = new StackPanel();
            left.Children.Add(Ui.Text(L.T("Space used by the quarantine", "Place occupée par la quarantaine"), 12.5, "TMuted"));
            left.Children.Add(Ui.Text(L.Size(total), 27, "TText", true));
            Ui.At(g, left, 0, 0);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(Ui.Margin(Ui.Button(L.T("Journal", "Journal"), "\uE7C3", "SzButton", OpenJournal), 8, 0, 0, 0));
            if (all.Count > 0)
            {
                List<QBatch> here = all.Where(b => b.Offline.Length == 0 && !b.Waiting).ToList();
                Button purge = Ui.Button(L.T("Empty all", "Tout vider"), "\uE74D", "DangerButton", delegate { Purge(here); });
                purge.IsEnabled = !Main.Busy && here.Count > 0;
                right.Children.Add(Ui.Margin(purge, 8, 0, 0, 0));
            }
            Ui.At(g, right, 0, 1);
            Border top = Ui.Card(g); top.Padding = new Thickness(20, 15, 18, 17); top.Margin = new Thickness(0, 0, 0, 10);
            stack.Children.Add(top);

            if (all.Count == 0)
            {
                TextBlock t = Ui.Text(L.T("The quarantine is empty.\n\nAfter each uninstall, the app looks for leftovers. Those you clean come here first, in case one was still useful.", "La quarantaine est vide.\n\nAprès chaque désinstallation, l'appli cherche les restes. Ceux que tu nettoies passent d'abord ici, au cas où l'un d'eux servait encore."), 14, "TMuted");
                t.TextAlignment = TextAlignment.Center; t.Margin = new Thickness(80, 70, 80, 70);
                stack.Children.Add(Ui.Card(t));
                return;
            }
            var rows = new StackPanel();
            foreach (QBatch each in all)
            {
                QBatch b = each;
                try {   // un lot abîmé ne doit pas cacher les autres
                int age = ProgramsPage.AgeOf(b.Date);
                bool off = b.Offline.Length > 0;
                Grid r = Ui.Cols(0, 110, -1);
                r.MinHeight = 62; r.Margin = new Thickness(20, 0, 14, 0);
                var n = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 10, 16, 10) };
                n.Children.Add(Ui.Text(b.Program, 14, "TText", true));
                n.Children.Add(Ui.Text(L.Date(b.Date) + "  •  " + L.Count(b.Count, "item", "items", "élément", "éléments") + (age >= 30 ? "  •  " + string.Format(L.T("for {0} days", "depuis {0} jours"), age) : "") + (off ? "  •  " + string.Format(L.T("on drive {0}, which is not connected", "sur le disque {0}, qui n'est pas branché"), b.Offline) : b.Waiting ? "  •  " + L.T("Restart the computer to finish", "Redémarre l'ordinateur pour finir") : b.Missing ? "  •  " + L.T("some files are gone", "des fichiers ont disparu") : "") + (b.Unknown.Count > 0 ? "  •  " + L.Count(b.Unknown.Count, "unreadable line", "unreadable lines", "ligne illisible", "lignes illisibles") : ""), 12.5, off || b.Waiting ? "TWarn" : b.Missing || b.Unknown.Count > 0 ? "TDanger" : "TMuted"));
                n.ToolTip = string.Join("\n", b.Lines.Take(12).Select(l => { string[] f = Quarantine.Fields(l); return f == null ? l : f[0] == "R" ? L.T("Registry backup", "Sauvegarde du registre") : f[0] == "V" ? f[1] + "\\" + f[2] : f[1]; }).ToArray());
                Ui.At(r, n, 0, 0);
                TextBlock size = Ui.Text(b.Size > 0 ? L.Size(b.Size) : "", 14, "TText", true); size.VerticalAlignment = VerticalAlignment.Center;
                Ui.At(r, size, 0, 1);
                var act = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                Button back = Ui.Button(L.T("Put back", "Remettre"), "\uE7A7", "SzButton", delegate { Restore(b); }), del = Ui.Button(L.T("Empty", "Vider"), null, "QuietButton", delegate { Purge(new List<QBatch> { b }); });
                back.IsEnabled = del.IsEnabled = !Main.Busy && !off && !b.Waiting;
                AutomationProperties.SetName(back, L.T("Put back", "Remettre")); AutomationProperties.SetHelpText(back, b.Program);
                act.Children.Add(back); act.Children.Add(Ui.Margin(del, 6, 0, 0, 0));
                Ui.At(r, act, 0, 2);
                rows.Children.Add(Ui.Color(new Border { Child = r, BorderThickness = new Thickness(0, 0, 0, each == all[all.Count - 1] ? 0 : 1) }, Border.BorderBrushProperty, "TLine"));
                }
                catch (Exception ex) { rows.Children.Add(Ui.Margin(Ui.Text(b.Id + " : " + ex.Message, 13, "TDanger"), 20, 12, 14, 12)); }
            }
            stack.Children.Add(Ui.Card(rows));
        }

        void OpenJournal()
        {
            if (!File.Exists(Cleaner.JournalPath)) { Toast.Show(L.T("The journal is empty.", "Le journal est vide.")); return; }
            try { System.Diagnostics.Process.Start(Sys.Find("notepad.exe"), "\"" + Cleaner.JournalPath + "\""); } catch (Exception ex) { Toast.Show(ex.Message, true); }
        }

        // Après un redémarrage avec les droits : on redemande la confirmation pour les mêmes lots.
        public async void Resume(List<string> ids)
        {
            List<QBatch> all = await Task.Run(() => Quarantine.List());
            List<QBatch> same = all.Where(b => ids.Contains(b.Id) && b.Offline.Length == 0 && !b.Waiting).ToList();
            if (same.Count > 0) Purge(same);
        }

        async void Restore(QBatch b)
        {
            if (Main.Busy || Main.NeedAdmin("", "cleanup", null)) return;
            Main.Begin(string.Format(L.T("Putting {0} back...", "Remise en place de {0}..."), b.Program));
            List<string> err;
            try { err = await Task.Run(() => Quarantine.Restore(b)); } catch (Exception ex) { err = new List<string> { ex.Message }; }
            Main.End();
            if (err.Count == 0) Toast.Show(string.Format(L.T("{0} is back in place.", "{0} est de retour à sa place."), b.Program));
            else Dlg.Show(L.T("Not everything was put back", "Tout n'a pas été remis"), L.T("These items stay in quarantine:", "Ces éléments restent en quarantaine :"), err, null, false);
            Main.RefreshBatches(); Main.Reload();
        }

        async void Purge(List<QBatch> list)
        {
            if (Main.Busy || Main.NeedAdmin("purge", "cleanup", list.Select(b => b.Id))) return;
            long size = list.Sum(b => b.Size);
            if (!Dlg.Show(L.T("Empty the quarantine?", "Vider la quarantaine ?"), string.Format(L.T("{0} will be deleted for good, along with the registry backups. This cannot be undone.", "{0} seront supprimés définitivement, ainsi que les sauvegardes du registre. Impossible de revenir en arrière."), L.Size(size)),
                list.Select(b => "•  " + b.Program + "  " + L.Date(b.Date) + (b.Size > 0 ? "  " + L.Size(b.Size) : "")), L.T("Delete for good", "Supprimer définitivement"), true)) return;
            string busy = L.T("Emptying the quarantine... ", "Vidage de la quarantaine... ");
            Main.Begin(busy);
            var err = new List<string>();
            try { await Task.Run(() => { foreach (QBatch b in list) err.AddRange(Quarantine.Purge(b, delegate(string s) { Main.Status(busy + Path.GetFileName(s)); })); }); } catch (Exception ex) { err.Add(ex.Message); }
            Main.End();
            if (err.Count == 0) Toast.Show(string.Format(L.T("{0} freed.", "{0} libérés."), L.Size(size)));
            else Dlg.Show(L.T("Some files could not be deleted", "Certains fichiers n'ont pas pu être supprimés"), L.T("They stay in quarantine:", "Ils restent en quarantaine :"), err, null, false);
            Main.Get<DiskPage>().Forget();
            Main.RefreshBatches();
        }
    }

    // ================================================================ Surveillance d'une installation
    class MonitorPage : PageBase
    {
        readonly StackPanel stack = new StackPanel();
        public override string Title { get { return L.T("Install monitor", "Surveillance d'installation"); } }
        public override string Subtitle { get { return L.T("Notes what an installer adds, so that it can all be found again on the day you uninstall.", "Note ce qu'un installeur ajoute, pour tout retrouver le jour où tu désinstalles."); } }

        public MonitorPage(MainWindow m) : base(m)
        {
            Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            DataChanged();
        }
        public override void Shown() { DataChanged(); }

        public override void DataChanged()
        {
            stack.Children.Clear();
            bool on = Monitor.Running;
            Grid g = Ui.Cols(0, -1);
            var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            s.Children.Add(Ui.Text(on ? string.Format(L.T("Watching since {0}", "Surveillance en cours depuis {0}"), Monitor.StartedAt.ToString("t", L.Culture)) : L.T("Before you install a program", "Avant d'installer un programme"), 16, "TText", true));
            s.Children.Add(Ui.Margin(Ui.Text(on ? L.T("Install your program now, start it once if you can, then come back and click Finish. You may close this app or restart the computer meanwhile.", "Installe ton programme, lance-le une fois si possible, puis reviens cliquer sur Terminer. Tu peux fermer l'appli ou redémarrer l'ordinateur entre-temps.")
                : L.T("Click Start watching, install the program, then click Finish. The app compares folders, registry, services, tasks and shortcuts before and after.", "Clique sur Commencer, installe le programme, puis clique sur Terminer. L'appli compare dossiers, registre, services, tâches et raccourcis avant et après."), 13, "TMuted"), 0, 4, 24, 0));
            Ui.At(g, s, 0, 0);
            var act = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (on)
            {
                act.Children.Add(Ui.Button(L.T("Cancel", "Annuler"), null, "QuietButton", delegate { Monitor.Cancel(); DataChanged(); }));
                act.Children.Add(Ui.Margin(Ui.Button(L.T("Finish", "Terminer"), "\uE73E", "AccentButton", Stop), 8, 0, 0, 0));
            }
            else act.Children.Add(Ui.Button(L.T("Start watching", "Commencer"), "\uE7B3", "AccentButton", Start));
            act.IsEnabled = !Main.Busy;
            Ui.At(g, act, 0, 1);
            Border top = Ui.Card(g); top.Padding = new Thickness(20, 18, 18, 18);
            stack.Children.Add(top);

            List<Trace> list = Monitor.List();
            if (list.Count == 0)
            {
                TextBlock none = Ui.Text(L.T("No monitored program yet.\n\nPrograms already installed do not need this: their leftovers are searched anyway. Monitoring only makes the search more precise.", "Aucun programme surveillé pour l'instant.\n\nPas besoin pour les programmes déjà installés : leurs restes sont cherchés de toute façon. La surveillance rend seulement la recherche plus précise."), 14, "TMuted");
                none.TextAlignment = TextAlignment.Center; none.Margin = new Thickness(80, 60, 80, 60);
                stack.Children.Add(Ui.Margin(Ui.Card(none), 0, 10, 0, 0));
                return;
            }
            stack.Children.Add(Ui.Section(L.T("Monitored programs", "Programmes surveillés")));
            var rows = new StackPanel();
            foreach (Trace each in list)
            {
                Trace t = each;
                Grid r = Ui.Cols(0, -1); r.MinHeight = 58; r.Margin = new Thickness(20, 0, 14, 0);
                var n = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                n.Children.Add(Ui.Text(t.Name, 14, "TText", true));
                n.Children.Add(Ui.Text(L.Date(t.Date) + "  •  " + L.Count(t.Lines.Count, "item added", "items added", "élément ajouté", "éléments ajoutés"), 12.5, "TMuted"));
                Ui.At(r, n, 0, 0);
                var a = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                a.Children.Add(Ui.Button(L.T("Details", "Détails"), null, "SzButton", delegate { try { System.Diagnostics.Process.Start(Sys.Find("notepad.exe"), "\"" + t.File + "\""); } catch { } }));
                a.Children.Add(Ui.Margin(Ui.Button(L.T("Forget", "Oublier"), null, "QuietButton", delegate { if (Dlg.Show(string.Format(L.T("Forget {0}?", "Oublier {0} ?"), t.Name), L.T("The program stays installed, but the list of what it added is lost: its leftovers will be found less precisely. This cannot be undone.", "Le programme reste installé, mais la liste de ce qu'il a ajouté est perdue : ses restes seront trouvés moins précisément. Impossible de revenir en arrière."), null, L.T("Forget", "Oublier"), true)) { Monitor.Delete(t); DataChanged(); } }), 6, 0, 0, 0));
                Ui.At(r, a, 0, 1);
                rows.Children.Add(Ui.Color(new Border { Child = r, BorderThickness = new Thickness(0, 0, 0, each == list[list.Count - 1] ? 0 : 1) }, Border.BorderBrushProperty, "TLine"));
            }
            stack.Children.Add(Ui.Card(rows));
        }

        async void Start()
        {
            if (Main.NeedAdmin("", "monitor", null)) return;
            Main.Begin(L.T("Taking note of the current state...", "Relevé de l'état actuel..."));
            try { await Task.Run(() => Monitor.Start()); } catch (Exception ex) { Toast.Show(ex.Message, true); }
            Main.End();
        }

        async void Stop()
        {
            if (Main.NeedAdmin("", "monitor", null)) return;
            Main.Begin(L.T("Comparing...", "Comparaison..."));
            Trace t = null;
            try { t = await Task.Run(() => Monitor.Stop()); } catch (Exception ex) { Toast.Show(ex.Message, true); }
            Main.End();
            if (t == null) return;
            if (t.Lines.Count == 0) { if (Dlg.Show(Title, L.T("Nothing new was found since the start.", "Rien de nouveau n'a été trouvé depuis le début."), null, L.T("Stop watching", "Arrêter"), false, L.T("Keep watching", "Continuer"))) Monitor.Cancel(); DataChanged(); return; }
            string name = Dlg.Prompt(Title, L.Count(t.Lines.Count, "new item found.", "new items found.", "nouvel élément trouvé.", "nouveaux éléments trouvés.") + " " + L.T("Name of the installed program:", "Nom du programme installé :"), t.Name, L.T("Save", "Enregistrer"));
            if (string.IsNullOrEmpty(name)) return;   // la surveillance continue
            t.Name = name;
            try { Monitor.Save(t); } catch (Exception ex) { Toast.Show(ex.Message, true); }
            DataChanged();
            Main.Reload();
        }
    }

    // ================================================================ Réglages
    class SettingsPage : PageBase
    {
        public override string Title { get { return L.T("Settings", "Réglages"); } }
        public override string Subtitle { get { return L.T("Every change applies and is saved at once.", "Chaque changement s'applique et s'enregistre tout de suite."); } }
        readonly StackPanel blocked = new StackPanel();
        readonly UniformGrid themes = new UniformGrid { Rows = 1, Margin = new Thickness(0, 12, -10, 14) };

        public SettingsPage(MainWindow m) : base(m)
        {
            var s = new StackPanel { Margin = new Thickness(0, 0, 14, 10) };
            Grid column = Ui.Cols(0);   // largeur limitée, mais calée à gauche comme le titre
            column.ColumnDefinitions[0].MaxWidth = 900;
            column.Children.Add(s);
            Children.Add(new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });

            var look = new StackPanel();
            TextBlock tl = Ui.Text(L.T("Theme", "Thème")); tl.Margin = new Thickness(0, 14, 0, 0);
            look.Children.Add(tl);
            look.Children.Add(themes);
            FillThemes();
            Skin.Applied += FillThemes;
            look.Children.Add(Ui.Color(new Border { Height = 1 }, Border.BackgroundProperty, "TLine"));
            look.Children.Add(Ui.Row(L.T("Language", "Langue"), L.T("System follows the language of Windows (English if it is not available).", "Système suit la langue de Windows (anglais si elle n'est pas disponible)."),
                LanguageButton()));
            look.Children.Add(Ui.Row(L.T("Interface size", "Taille de l'interface"), null,
                Ui.Segmented(((int)Math.Round(Settings.Scale * 100)).ToString(CultureInfo.InvariantCulture), delegate(string v) { Settings.Set("scale", v); Rebuild(); }, "90", "90 %", "100", "100 %", "115", "115 %", "130", "130 %"), true));
            Group(s, L.T("Appearance", "Apparence"), look, true);

            var un = new StackPanel();
            un.Children.Add(Ui.Row(L.T("Look for leftovers after each uninstall", "Chercher les restes après chaque désinstallation"), L.T("Folders, shortcuts, registry, services and tasks. You always choose what is removed.", "Dossiers, raccourcis, registre, services et tâches. Tu choisis toujours ce qui est retiré."), Ui.Switch(Settings.ScanAfter, delegate(bool on) { Settings.Set("scanAfter", on); })));
            un.Children.Add(Ui.Row(L.T("Create a restore point before uninstalling", "Créer un point de restauration avant de désinstaller"), L.T("Needs System Protection to be on in Windows, which allows one point per 24 hours.", "Demande que la Protection du système soit activée dans Windows, qui autorise un point par 24 heures."), Ui.Switch(Settings.RestorePoint, delegate(bool on) { Settings.Set("restorePoint", on); })));
            un.Children.Add(Ui.Row(L.T("Uninstall without questions when possible", "Désinstaller sans questions quand c'est possible"), L.T("Handy for several programs at once. They will not ask whether to keep your settings.", "Pratique pour plusieurs programmes à la fois. Ils ne demanderont pas si tu veux garder tes réglages."), Ui.Switch(Settings.Quiet, delegate(bool on) { Settings.Set("quiet", on); }), true));
            Group(s, L.T("Uninstalling", "Désinstallation"), un, false);

            Group(s, L.T("Blocked programs", "Programmes bloqués"), blocked, false);
            FillBlocked();

            var rights = new StackPanel();
            rights.Children.Add(Ui.Row(L.T("Always start as administrator", "Toujours démarrer en administrateur"), L.T("Off: the app opens without asking anything, and Windows asks for your permission the first time an action needs it.", "Désactivé : l'appli s'ouvre sans rien demander, et Windows demande ton accord la première fois qu'une action en a besoin."), Ui.Switch(Settings.On("admin", false), delegate(bool on) { Settings.Set("admin", on); }), Admin.Is));
            if (!Admin.Is) rights.Children.Add(Ui.Row(L.T("Restart as administrator now", "Redémarrer en administrateur maintenant"), L.T("Also shows the size of folders that Windows hides from ordinary programs.", "Montre aussi la taille des dossiers que Windows cache aux programmes ordinaires."), Ui.Button(L.T("Restart", "Redémarrer"), null, "SzButton", delegate { if (!Main.Busy) Main.NeedAdmin("", "settings", null); }), true));
            Group(s, L.T("Administrator rights", "Droits administrateur"), rights, false);

            var data = new StackPanel();
            data.Children.Add(Ui.Row(L.T("Check for new versions automatically", "Chercher les nouvelles versions automatiquement"), L.T("An anonymous request to GitHub, twice a day at most. Nothing is installed without your click.", "Une requête anonyme à GitHub, deux fois par jour au plus. Rien n'est installé sans ton clic."), Ui.Switch(Updates.Auto, delegate(bool on) { Settings.Set("updates", on); if (on) Updates.CheckInBackground(Main); })));
            data.Children.Add(Ui.Row(L.T("Versions", "Versions"), L.T("See what is new, update, or go back to an earlier version.", "Voir les nouveautés, mettre à jour, ou revenir à une version précédente."), Ui.Button(L.T("Open", "Ouvrir"), null, "SzButton", delegate { Main.ShowVersions(); })));
            data.Children.Add(Ui.Row(L.T("Journal and backups", "Journal et sauvegardes"), Cleaner.DataDir, Ui.Button(L.T("Open folder", "Ouvrir le dossier"), null, "SzButton", delegate
            {
                try { Directory.CreateDirectory(Cleaner.DataDir); } catch { }
                Ui.Open(Cleaner.DataDir, false);
            })));
            data.Children.Add(Ui.Row("Exile " + App.Version, L.T("Free and open source (MIT). No ads, no telemetry. The Internet is only used to look for new versions.", "Gratuit et open source (MIT). Aucune publicité, aucune télémétrie. Internet ne sert qu'à chercher les nouvelles versions."), Ui.Button("GitHub", null, "SzButton", delegate { Updates.OpenPage(Updates.Page); }), true));
            Group(s, L.T("About", "À propos"), data, false);
        }

        public override void DataChanged() { if (blocked != null) FillBlocked(); }

        // Edge est toujours proposé : c'est le programme que Windows remet le plus souvent. Les autres se bloquent depuis la page Programmes.
        void FillBlocked()
        {
            blocked.Children.Clear();
            BlockItem edge = Main.Blocked.FirstOrDefault(b => b.Kind == BlockKind.Edge);
            blocked.Children.Add(Ui.Row(L.T("Block Microsoft Edge", "Bloquer Microsoft Edge"), L.T("Edge is uninstalled, and can no longer open or come back with an update of Windows. WebView2, which other apps need, is left alone.", "Edge est désinstallé, et ne peut plus s'ouvrir ni revenir avec une mise à jour de Windows. WebView2, dont d'autres applis ont besoin, n'est pas touché."),
                Ui.Switch(edge != null, delegate(bool on) { if (on) Main.BlockEdge(); else Main.Unblock(edge, "settings"); Dispatcher.BeginInvoke(new Action(FillBlocked)); })));   // refusé ou annulé : l'interrupteur revient à l'état réel
            if (edge != null && Main.InstalledEdge() != null)   // bloqué avant cette version, remis par Windows, ou désinstallation refusée
                blocked.Children.Add(Ui.Row(L.T("Edge is still installed", "Edge est encore installé"), L.T("It is blocked and cannot open, but it still takes up space.", "Il est bloqué et ne peut pas s'ouvrir, mais il prend encore de la place."), Ui.Button(L.T("Uninstall", "Désinstaller"), null, "SzButton", delegate { Main.BlockEdge(); })));
            foreach (BlockItem each in Main.Blocked.Where(b => b.Kind != BlockKind.Edge))
            {
                BlockItem b = each;
                blocked.Children.Add(Ui.Row(b.Name, b.Kind == BlockKind.Store ? L.T("Windows will not install it again by itself.", "Windows ne la réinstallera pas tout seul.") : b.Target, Ui.Button(L.T("Unblock", "Débloquer"), null, "SzButton", delegate { Main.Unblock(b, "settings"); })));
            }
            blocked.Children.Add(Ui.Row(L.T("Stop Windows from adding suggested apps", "Empêcher Windows d'ajouter des applis suggérées"), L.T("Games and apps that Windows installs without asking, for this account.", "Les jeux et applis que Windows installe sans demander, pour ce compte."), Ui.Switch(Blocker.NoSuggestions, delegate(bool on)
            {
                try { Blocker.NoSuggestions = on; } catch (Exception ex) { Toast.Show(L.T("Not changed: ", "Non modifié : ") + ex.Message, true); Dispatcher.BeginInvoke(new Action(FillBlocked)); }
            })));
            blocked.Children.Add(Ui.Row(L.T("Block another program", "Bloquer un autre programme"), L.T("Right-click it in the list of programs, then Block.", "Clic droit dessus dans la liste des programmes, puis Bloquer."), Ui.Button(L.T("See the list", "Voir la liste"), null, "SzButton", delegate { Main.Go("programs"); }), true));
        }

        Button LanguageButton()
        {
            string now = Settings.Language;
            Button b = null;
            b = Ui.Button((now == "auto" ? L.T("System", "Système") + " (" + L.NameOf(L.Lang) + ")" : L.NameOf(now)) + "  \u25BE", null, "SzButton", delegate { ContextMenu m = LanguageMenu(); m.PlacementTarget = b; m.Placement = PlacementMode.Bottom; m.IsOpen = true; });
            b.MinWidth = 150;
            return b;
        }

        internal ContextMenu LanguageMenu()
        {
            var m = new ContextMenu();
            Action<string, string> add = (code, name) => Ui.Item(m, name, Settings.Language == code ? "\uE73E" : null, true, delegate { Settings.Set("language", code); L.Apply(code); Rebuild(); });
            add("auto", L.T("System", "Système"));
            m.Items.Add(new Separator());
            for (int i = 0; i < L.Languages.Length; i += 2) add(L.Languages[i], L.Languages[i + 1]);
            return m;
        }

        static void Group(StackPanel s, string title, UIElement content, bool first)
        {
            TextBlock t = Ui.Section(title);
            if (first) t.Margin = new Thickness(4, 0, 0, 8);
            s.Children.Add(t);
            Border c = Ui.Card(content);
            c.Padding = new Thickness(20, 0, 18, 0);
            s.Children.Add(c);
        }

        // Reconstruit après la fin du clic : on ne détruit pas un bouton pendant qu'il traite son propre événement.
        void Rebuild() { Dispatcher.BeginInvoke(new Action(delegate { Main.Build(); })); }

        // Aperçu d'un thème : une fenêtre miniature dessinée avec ses vraies couleurs.
        static FrameworkElement Preview(Palette p)
        {
            Grid g = Ui.Cols(26, 0);
            g.Background = Skin.Freeze(p.Bg);
            var rail = new Border { CornerRadius = new CornerRadius(5), Margin = new Thickness(5, 5, 0, 5), Background = Skin.Freeze(p == Skin.Vice ? p.Accent : p.Raised) };
            var bars = new StackPanel { Margin = new Thickness(3, 6, 3, 0) };
            for (int i = 0; i < 3; i++) bars.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 3), Background = Skin.Freeze(i == 0 ? p.Accent2 : p == Skin.Vice ? Color.FromArgb(110, 255, 255, 255) : p.LineStrong) });
            rail.Child = bars;
            Ui.At(g, rail, 0, 0);
            var card = new Border { CornerRadius = new CornerRadius(5), Margin = new Thickness(5), Background = Skin.Freeze(p.Raised) };
            var lines = new StackPanel { Margin = new Thickness(7, 8, 7, 0) };
            foreach (int w in new[] { 34, 60, 48 }) lines.Children.Add(new Border { Height = 4, Width = w, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6), Background = Skin.Freeze(w == 34 ? p.Text : p.Muted) });
            lines.Children.Add(new Border { Height = 8, Width = 30, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Background = Skin.Freeze(p.Accent) });
            card.Child = lines;
            Ui.At(g, card, 0, 1);
            return g;
        }

        void FillThemes()
        {
            themes.Children.Clear();
            foreach (string id in new[] { "system", "light", "dark", "vice" })
            {
                string v = id;
                var art = new Grid { Height = 74 };
                if (v == "system")
                {
                    art.Children.Add(Preview(Skin.Light));
                    FrameworkElement dark = Preview(Skin.Dark);
                    art.Children.Add(dark);
                    art.SizeChanged += delegate { var t = new StreamGeometry(); using (StreamGeometryContext c = t.Open()) { double w = art.ActualWidth, h = art.ActualHeight; c.BeginFigure(new Point(w * 0.62, 0), true, true); c.LineTo(new Point(w, 0), false, false); c.LineTo(new Point(w, h), false, false); c.LineTo(new Point(w * 0.38, h), false, false); } dark.Clip = t; };
                }
                else art.Children.Add(Preview(Skin.For(v)));
                var box = new Border { Child = art, CornerRadius = new CornerRadius(8) };
                art.SizeChanged += delegate { art.Clip = new RectangleGeometry(new Rect(0, 0, art.ActualWidth, art.ActualHeight), 8, 8); };
                var s = new StackPanel();
                s.Children.Add(box);
                string name = v == "system" ? L.T("System", "Système") : v == "light" ? L.T("Light", "Clair") : v == "dark" ? L.T("Dark", "Sombre") : "Vice City";
                TextBlock t2 = Ui.Text(name, 13, "TText", Settings.Theme == v); t2.HorizontalAlignment = HorizontalAlignment.Center; t2.Margin = new Thickness(0, 9, 0, 0);
                s.Children.Add(t2);
                var b = new ToggleButton { Style = Ui.Style("DriveTile"), Content = s, IsChecked = Settings.Theme == v, Margin = new Thickness(0, 0, 10, 0) };
                AutomationProperties.SetName(b, name);
                b.Click += delegate { b.IsChecked = true; Settings.Set("theme", v); Dispatcher.BeginInvoke(new Action(delegate { Skin.Apply(Skin.For(v)); })); };
                themes.Children.Add(b);
            }
        }
    }
}
