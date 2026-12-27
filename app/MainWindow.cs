// Exile - fenêtre principale : rail de navigation, titre, page, barre d'opération en cours. Compatible C# 5.
// Composition reprise de Wander : rail en carte flottante, contenu en cartes arrondies, boutons de fenêtre flottants.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: System.Reflection.AssemblyTitle("Exile")]
[assembly: System.Reflection.AssemblyProduct("Exile")]
[assembly: System.Reflection.AssemblyVersion(Exile.App.Version + ".0")]
[assembly: System.Reflection.AssemblyFileVersion(Exile.App.Version + ".0")]
[assembly: System.Reflection.AssemblyInformationalVersion(Exile.App.Version)]

namespace Exile
{
    static class App
    {
        public const string Version = "0.9.3";   // seule source du numéro : build.ps1, l'exe et le workflow de publication le lisent ici
        public static ImageSource Icon;

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

        [STAThread]
        static void Main(string[] args)
        {
            Admin.Enforce = true;
            Admin.WaitFor(Admin.Argument(args, "--wait-pid"));
            Settings.Load();
            string error;
            if (Settings.On("admin", false) && !Admin.Is && !args.Contains("--resume") && Admin.Restart(new Resume(), out error)) return;
            bool first = false; Mutex single = null;
            try { single = new Mutex(true, "Exile.SingleInstance", out first); } catch (UnauthorizedAccessException) { }   // ouvert en administrateur : on n'a pas le droit de toucher à son verrou
            using (single)
            {
                if (!first)   // déjà ouvert : on montre la fenêtre existante (deux nettoyages en parallèle se marcheraient dessus)
                {
                    foreach (Process p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
                        if (p.Id != Process.GetCurrentProcess().Id && p.MainWindowHandle != IntPtr.Zero) { ShowWindow(p.MainWindowHandle, 9); SetForegroundWindow(p.MainWindowHandle); }
                    return;
                }
                Cleaner.AdoptOldData(AppDomain.CurrentDomain.BaseDirectory);
                Cleaner.ScanDrives = true; Cleaner.AtRestart = true;
                Updates.CleanupOld(Updates.Exe);
                Application app = Create();
                app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                {
                    Cleaner.Log("CRASH", e.Exception.ToString());
                    e.Handled = true;
                    Dlg.Error(L.T("Something went wrong: ", "Un problème est survenu : ") + e.Exception.Message + "\n\n" + L.T("Details are in the journal.", "Les détails sont dans le journal."));
                };
                if (!args.Contains("--resume") && Setup.Offer(app)) return;
                app.Run(new MainWindow { Pending = Resume.Decode(Admin.Argument(args, "--resume")) });
            }
        }

        public static Application Create()
        {
            L.Apply(Settings.Language);
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            Skin.Load();
            Ui.RegisterCaptionCommands();
            Icon = ProgIcons.FromFile(System.Reflection.Assembly.GetExecutingAssembly().Location, 0);
            return app;
        }
    }

    // Une page : son titre, sa phrase d'explication, son contenu.
    abstract class PageBase : Grid
    {
        protected readonly MainWindow Main;
        protected PageBase(MainWindow main) { Main = main; }
        public abstract string Title { get; }
        public abstract string Subtitle { get; }
        public virtual void Shown() { }                        // la page vient d'être affichée
        public virtual void DataChanged() { }                  // la liste des programmes ou l'espace disque a changé
        public virtual bool Key(KeyEventArgs e) { return false; }
    }

    partial class MainWindow : Window
    {
        // ---- État partagé, gardé quand l'interface est reconstruite (changement de langue)
        public List<Prog> All = new List<Prog>();
        public List<QBatch> Batches = new List<QBatch>();
        public bool Loading = true, Busy;
        public string DriveFilter = "";
        CancellationTokenSource sizeCts;
        string page = "programs";

        readonly Dictionary<string, PageBase> pages = new Dictionary<string, PageBase>();
        readonly Dictionary<string, RadioButton> nav = new Dictionary<string, RadioButton>();
        string opString = "", opLabel;   // gardés : l'interface peut être reconstruite pendant une opération
        public readonly string OtherUser = Sys.OtherUser();
        TextBlock title, subtitle, badge, opText;
        Border opCard, badgePill, rail;
        Button opButton, version;
        Grid host;
        Action opAction;

        public MainWindow()
        {
            Style = Ui.Style("SzWindow");
            Title = "Exile";
            Icon = App.Icon;
            FitMinimum();
            double w, h;
            string[] size = Settings.Get("window", "1320x820").Split('x');
            if (size.Length != 2 || !double.TryParse(size[0], NumberStyles.Float, CultureInfo.InvariantCulture, out w) || !double.TryParse(size[1], NumberStyles.Float, CultureInfo.InvariantCulture, out h)) { w = 1320; h = 820; }
            Width = Math.Min(Math.Max(w, MinWidth), SystemParameters.WorkArea.Width); Height = Math.Min(Math.Max(h, MinHeight), SystemParameters.WorkArea.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Settings.On("maximized", false)) WindowState = WindowState.Maximized;
            Ui.RoundCorners(this);
            Build();
            Loaded += delegate { Reload(); if (Admin.Enforce) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate { WhatsNew.ShowIfNeeded(this); Updates.CheckInBackground(this); })); };
            PreviewKeyDown += OnKey;
            Closing += OnClosing;
        }

        void FitMinimum()   // une interface agrandie a besoin d'une fenêtre plus grande
        {
            MinWidth = Math.Min(940 * Settings.Scale, SystemParameters.WorkArea.Width); MinHeight = Math.Min(600 * Settings.Scale, SystemParameters.WorkArea.Height);
        }

        void OnClosing(object s, System.ComponentModel.CancelEventArgs e)
        {
            if (Busy)   // couper une copie ou un nettoyage au milieu serait le seul moyen de laisser un dossier incomplet
            {
                e.Cancel = true;
                Dlg.Show("Exile", L.T("An operation is still running. Wait for it to finish before closing.", "Une opération est encore en cours. Attends qu'elle se termine avant de fermer."), null, null, false);
                return;
            }
            Settings.Set("maximized", WindowState == WindowState.Maximized);
            if (WindowState == WindowState.Normal) Settings.Set("window", ((int)ActualWidth).ToString(CultureInfo.InvariantCulture) + "x" + ((int)ActualHeight).ToString(CultureInfo.InvariantCulture));
        }

        void OnKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.F5) { if (!Busy) Reload(); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D6) { Go(Order[e.Key - Key.D1]); e.Handled = true; return; }
            if (pages[page].Key(e)) e.Handled = true;
        }

        // ================================================================ construction
        static readonly string[] Order = { "programs", "disk", "startup", "cleanup", "monitor", "settings" };

        // Reconstruit toute l'interface (au démarrage, puis à chaque changement de langue ou de taille).
        public void Build()
        {
            FitMinimum();
            Application.Current.Resources["TFont"] = Skin.Font;   // dépend de la langue
            pages.Clear(); nav.Clear();
            Skin.ForgetHandlers();   // ceux de l'interface précédente
            Skin.Applied += SkinRail;
            pages["programs"] = new ProgramsPage(this);
            pages["disk"] = new DiskPage(this);
            pages["startup"] = new StartupPage(this);
            pages["cleanup"] = new CleanupPage(this);
            pages["monitor"] = new MonitorPage(this);
            pages["settings"] = new SettingsPage(this);

            var root = new Grid();
            Grid main = Ui.Cols(244, 0);
            root.Children.Add(main);
            Toast.Host = root;

            // ----- Rail
            rail = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(22), Margin = new Thickness(12) };
            Grid rg = Ui.Rows(62, 0, -1);
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            brand.Children.Add(new Image { Source = App.Icon, Width = 30, Height = 30 });
            TextBlock name = Ui.Text("Exile", 16.5, "TText", true);
            brand.Children.Add(Ui.Margin(name, 11, 0, 0, 0));
            name.VerticalAlignment = VerticalAlignment.Center;
            Ui.At(rg, brand, 0, 0);
            var items = new StackPanel();
            items.Children.Add(Nav("programs", "\uE71D", L.T("Programs", "Programmes")));
            items.Children.Add(Nav("disk", "\uEDA2", L.T("Disk space", "Espace disque")));
            items.Children.Add(Nav("startup", "\uE7E8", L.T("Startup", "Démarrage")));
            items.Children.Add(Nav("cleanup", "\uE7B8", L.T("Quarantine", "Quarantaine")));
            items.Children.Add(Nav("monitor", "\uE7B3", L.T("Install monitor", "Surveillance")));
            Ui.At(rg, items, 1, 0);
            Grid foot = Ui.Cols(0, -1);
            Ui.At(foot, Ui.Margin(Nav("settings", "\uE713", L.T("Settings", "Réglages")), 10, 0, 2, 12), 0, 0);
            version = Ui.Button("", null, "VersionButton", ShowVersions);
            Ui.At(foot, Ui.Margin(version, 0, 0, 10, 12), 0, 1);
            UpdateVersion();
            Ui.At(rg, foot, 2, 0);
            rail.Child = rg;
            Ui.At(main, rail, 0, 0);

            // ----- Contenu
            Grid content = Ui.Rows(-1, 0, -1);
            Ui.At(main, content, 0, 1);
            var head = new StackPanel { Margin = new Thickness(8, 22, 160, 14) };
            title = Ui.Text("", 24, "TText", true);
            subtitle = Ui.Text("", 13.5, "TMuted");
            subtitle.Margin = new Thickness(0, 2, 0, 0);
            head.Children.Add(title); head.Children.Add(subtitle);
            Ui.At(content, head, 0, 0);
            host = new Grid { Margin = new Thickness(0, 0, 12, 12) };
            Ui.At(content, host, 1, 0);

            // ----- Opération en cours
            Grid op = Ui.Cols(0, -1);
            var opLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            opText = Ui.Text("", 13.5);
            AutomationProperties.SetLiveSetting(opText, AutomationLiveSetting.Polite);
            opLeft.Children.Add(opText);
            opLeft.Children.Add(Ui.Margin(Ui.Spinner(), 0, 9, 0, 0));
            Ui.At(op, opLeft, 0, 0);
            opButton = Ui.Button("", null, "SzButton", delegate { if (opAction != null) opAction(); });
            Ui.At(op, Ui.Margin(opButton, 18, 0, 0, 0), 0, 1);
            opCard = Ui.Card(op, 16);
            opCard.Padding = new Thickness(18, 12, 14, 14); opCard.Margin = new Thickness(0, 0, 12, 12);
            opCard.Visibility = Visibility.Collapsed;
            Ui.At(content, opCard, 2, 0);

            root.LayoutTransform = new ScaleTransform(Settings.Scale, Settings.Scale);
            Content = root;
            SkinRail();
            Go(page);
            UpdateBadge();
            if (Busy) Begin(opString, opLabel, opAction);
        }

        RadioButton Nav(string id, string glyph, string text)
        {
            Grid g = Ui.Cols(29, 0, -1);
            Ui.At(g, Ui.Glyph(glyph, 16), 0, 0);
            Ui.At(g, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, 0, 1);
            if (id == "cleanup")
            {
                badge = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold };
                badgePill = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(6, 0, -3, 0), Child = badge, VerticalAlignment = VerticalAlignment.Center };
                Ui.Color(badgePill, Border.BackgroundProperty, "TBadge"); Ui.Color(badge, TextBlock.ForegroundProperty, "TBadgeText");
                Ui.At(g, badgePill, 0, 2);
            }
            var r = new RadioButton { Style = Ui.Style("NavButton"), Content = g, GroupName = "nav", Tag = id };
            AutomationProperties.SetName(r, text);
            r.Checked += delegate { Go(id); };
            nav[id] = r;
            return r;
        }

        void SkinRail()
        {
            rail.Resources = Skin.RailResources();
            bool vice = Skin.Current == Skin.Vice;
            Ui.Color(rail, Border.BackgroundProperty, "TRaised");
            Ui.Color(rail, Border.BorderBrushProperty, "TLine");
            if (vice) { rail.Background = Skin.Freeze(Skin.Vice.Accent); rail.BorderBrush = Brushes.Transparent; }
        }

        // Le numéro de version, à droite de Réglages. Une version plus récente existe : pastille de couleur avec son numéro.
        public void UpdateVersion()
        {
            Version v = Updates.Available;
            version.Content = v == null ? "v" + App.Version : "\u2191 " + v;
            version.Tag = v == null ? null : "new";
            version.ToolTip = v == null ? L.T("Versions and updates", "Versions et mises à jour") : string.Format(L.T("Version {0} is available. Click to see what is new.", "La version {0} est disponible. Clique pour voir les nouveautés."), v);
            AutomationProperties.SetName(version, (string)version.ToolTip + " (" + App.Version + ")");
        }
        public void ShowVersions() { if (!Busy) VersionsWindow.Open(this); }

        public void Go(string id)
        {
            page = id;
            if (nav[id].IsChecked != true) { nav[id].IsChecked = true; return; }   // déclenche Checked, qui rappelle Go
            host.Children.Clear();
            host.Children.Add(pages[id]);
            UpdateTitle();
            pages[id].Shown();
        }

        public PageBase CurrentPage { get { PageBase p; pages.TryGetValue(page, out p); return p; } }   // null pendant la construction
        public T Get<T>() where T : PageBase { return pages.Values.OfType<T>().First(); }

        public void UpdateTitle() { title.Text = pages[page].Title; subtitle.Text = pages[page].Subtitle; }

        void UpdateBadge()
        {
            long q = Batches.Sum(b => b.Size);
            badge.Text = L.Size(q);
            badgePill.Visibility = q > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ================================================================ opération en cours
        public void Begin(string text, string button = null, Action action = null)
        {
            Busy = true;
            opText.Text = opString = text;
            opAction = action; opLabel = button;
            opButton.Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;
            opButton.Content = button;
            opCard.Visibility = Visibility.Visible;
            CurrentPage.DataChanged();
        }

        public void Status(string text) { Dispatcher.BeginInvoke(new Action(delegate { if (Busy) opText.Text = opString = text; })); }
        public void NoButton() { Dispatcher.BeginInvoke(new Action(delegate { opAction = null; opLabel = null; opButton.Visibility = Visibility.Collapsed; })); }

        public void End()
        {
            Busy = false; opAction = null; opLabel = null;
            opCard.Visibility = Visibility.Collapsed;
            foreach (PageBase p in pages.Values) p.DataChanged();
        }

        // ================================================================ chargement des données
        public async void Reload()
        {
            if (sizeCts != null) sizeCts.Cancel();
            var cts = sizeCts = new CancellationTokenSource();
            Loading = true;
            Notify();
            IconResolver.Reset();
            Get<DiskPage>().Forget();   // une désinstallation ou un déplacement a pu changer les tailles déjà lues
            try {
            // le registre répond tout de suite ; les applis du Store demandent plusieurs secondes : on n'attend pas pour afficher
            List<Prog> reg = await Task.Run(() => Programs.Registry());
            List<Prog> orphans = await Task.Run(() => Programs.Unregistered(reg));
            if (cts.IsCancellationRequested) return;
            List<Prog> oldStore = All.Where(p => p.IsStore).ToList();
            Replace(reg.Concat(orphans).Concat(oldStore).ToList());
            RefreshBatches(); RefreshBlocked();
            TryResume(false);
            List<Prog> store = await Task.Run(() => Programs.Store());
            if (cts.IsCancellationRequested) return;
            Loading = false;
            Replace(reg.Concat(orphans).Concat(store).ToList());
            MarkBlocked();
            TryResume(true);
            EdgeStillHere();

            List<Prog> list = All;
            int last = 0;
            await Task.Run(() =>
            {
                try
                {
                    Programs.MeasureMissing(list, cts.Token, delegate
                    {
                        int now = Environment.TickCount;
                        if (now - last < 600) return;   // pas plus d'un rafraîchissement toutes les 0,6 s
                        last = now;
                        Dispatcher.BeginInvoke(new Action(delegate { if (list == All) Get<ProgramsPage>().SizesChanged(false); }));
                    });
                }
                catch (Exception ex) { Cleaner.Log("ERROR", "measure: " + ex.Message); }
            });
            if (!cts.IsCancellationRequested) Get<ProgramsPage>().SizesChanged(true);
            }
            catch (Exception ex)   // quoi qu'il arrive, ne jamais rester bloqué sur "Lecture..."
            {
                Cleaner.Log("ERROR", "reload: " + ex);
                Toast.Show(L.T("The list could not be read completely: ", "La liste n'a pas pu être lue en entier : ") + ex.Message, true);
            }
            finally { if (sizeCts == cts && Loading) { Loading = false; Notify(); } }
        }

        // Garde les logos et les tailles déjà connus : la liste ne clignote pas à chaque actualisation.
        void Replace(List<Prog> next)
        {
            var old = new Dictionary<string, Prog>();
            foreach (Prog p in All) old[Id(p)] = p;
            foreach (Prog p in next)
            {
                Prog o;
                if (!old.TryGetValue(Id(p), out o) || o == p) continue;
                p.Icon = o.Icon;
                p.LastSize = o.Shown; p.Blocked = o.Blocked;
            }
            All = next;
            Notify();
        }

        public static string Id(Prog p) { return p.SourceKey + "|" + p.KeyName + "|" + p.StoreFamily + "|" + (p.IsFolder ? p.Location : p.Name); }

        public void Notify() { foreach (PageBase p in pages.Values) p.DataChanged(); UpdateTitle(); }

        public async void RefreshBatches()
        {
            Batches = await Task.Run(() => Quarantine.List());
            UpdateBadge();
            Notify();
        }

        // Disques fixes, avec leur espace. Une lecture échoue si un disque vient d'être débranché : on l'ignore.
        public static List<DriveInfo> Drives()
        {
            return DriveInfo.GetDrives().Where(d => { try { return d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0; } catch { return false; } }).ToList();
        }
    }
}
