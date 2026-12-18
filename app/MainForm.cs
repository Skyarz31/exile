// SZ Uninstaller - fenêtre principale (thème sombre). Compatible C# 5.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SZ
{
    static class EntryPoint
    {
        [STAThread]
        static void Main()
        {
            L.Apply(Settings.LoadLanguage());
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    // Tri d'une colonne de la liste des programmes.
    class ProgComparer : IComparer
    {
        public int Column; public bool Ascending = true;
        public int Compare(object a, object b)
        {
            Prog x = (Prog)((ListViewItem)a).Tag, y = (Prog)((ListViewItem)b).Tag;
            int c;
            switch (Column)
            {
                case 1: c = string.Compare(x.Publisher, y.Publisher, StringComparison.CurrentCultureIgnoreCase); break;
                case 2: c = string.Compare(x.Version, y.Version, StringComparison.CurrentCultureIgnoreCase); break;
                case 3: c = x.SizeBytes.CompareTo(y.SizeBytes); break;
                case 4: c = string.Compare(x.Drive, y.Drive, StringComparison.Ordinal); break;
                case 5: c = string.Compare(x.SourceKey, y.SourceKey, StringComparison.Ordinal); break;
                default: c = string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase); break;
            }
            if (c == 0) c = string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase);
            return Ascending ? c : -c;
        }
    }

    class MainForm : Form
    {
        // --- structure
        Panel header, sidebar, content, pnlProg, pnlDisk;
        Label lblTitle, lblSub, lblLang;
        ComboBox cmbLang;
        FlowLayoutPanel cardsPanel;
        readonly List<DriveCard> cards = new List<DriveCard>();
        NavItem navProg, navDisk, navQuar;
        QuarantinePanel pnlQuar;
        System.Windows.Forms.Timer timer;
        int page;
        bool applyingLanguage;
        int iconRepaintPending, sizeRepaintPending;
        CancellationTokenSource sizeCts;
        readonly ToolTip tip = new ToolTip();
        Label lblEmpty;

        // --- programmes
        Label lblSearch, lblProgDrive;
        TextBox txtSearch;
        ComboBox cmbProgDrive;
        CheckBox chkUpd, chkSys;
        Button btnRefresh, btnUninstall;
        BufferedListView lvProg;
        Label lblStatus;
        readonly ProgComparer comparer = new ProgComparer();
        List<Prog> all = new List<Prog>();
        bool loading, busy;
        string statusExtra = "";

        // --- disque
        ComboBox cmbDrive;
        Button btnAnalyze, btnUp, btnOpen;
        BufferedListView lvDisk;
        Label lblDisk;
        CancellationTokenSource cts;
        string diskPath;
        List<Entry> diskEntries;

        static readonly Font HeaderFont = new Font("Segoe UI Semibold", 9f);

        public MainForm()
        {
            Text = "SZ Uninstaller";
            ClientSize = new Size(Ui.S(1200), Ui.S(780));
            MinimumSize = new Size(Ui.S(980), Ui.S(620));
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            BackColor = Ui.Bg;
            ForeColor = Ui.Text;
            Icon appIcon = Ui.AppIcon();
            if (appIcon != null) Icon = appIcon;

            BuildHeader();
            BuildCards();
            BuildSidebar();
            BuildProgramsPage();
            BuildDiskPage();
            pnlQuar = new QuarantinePanel(this, delegate { return all; }, delegate { UpdateCards(); });

            // Zone de droite : titre de la page, cartes des disques, puis la page elle-même.
            // Ordre d'ajout : le contrôle "Fill" d'abord, puis les barres du haut (la dernière ajoutée est tout en haut).
            content = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };
            content.Controls.Add(pnlProg);
            content.Controls.Add(pnlDisk);
            content.Controls.Add(pnlQuar);
            content.Controls.Add(cardsPanel);
            content.Controls.Add(header);
            Controls.Add(content);
            Controls.Add(sidebar);   // ajouté après : prend le bord gauche

            ApplyLanguage();
            ShowPage(0);
            UpdateCards();

            // Un logo vient d'être chargé en arrière-plan : on redessine la liste (appels regroupés).
            ProgIcons.Changed += delegate
            {
                if (Interlocked.Exchange(ref iconRepaintPending, 1) == 0)
                    SafeInvoke(delegate { iconRepaintPending = 0; lvProg.Invalidate(); });
            };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 5000;
            timer.Tick += delegate { UpdateCards(); };
            timer.Start();

            Shown += delegate { LoadPrograms(); };   // la fenêtre s'affiche tout de suite, le scan suit
            FormClosing += delegate { if (cts != null) cts.Cancel(); if (sizeCts != null) sizeCts.Cancel(); timer.Stop(); };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitleBar(Handle); }

        // ================================================================ en-tête
        void BuildHeader()
        {
            // En-tête de la page : un grand titre et une phrase qui dit à quoi sert la page.
            header = new Panel { Dock = DockStyle.Top, Height = Ui.S(84), BackColor = Ui.Bg };
            lblTitle = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 20f), ForeColor = Ui.Text, Location = new Point(Ui.S(24), Ui.S(14)) };
            lblSub = new Label { AutoSize = false, ForeColor = Ui.Muted, Location = new Point(Ui.S(26), Ui.S(54)), Height = Ui.S(22), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            header.Controls.Add(lblTitle);
            header.Controls.Add(lblSub);
            header.Resize += delegate { lblSub.Width = header.ClientSize.Width - Ui.S(50); };
        }

        // Langue : en bas du menu latéral.
        void BuildLanguage()
        {
            lblLang = new Label { AutoSize = true, ForeColor = Ui.Muted, Font = new Font("Segoe UI", 8.5f) };
            cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Ui.S(188) };
            Ui.Input(cmbLang);
            cmbLang.SelectedIndexChanged += delegate
            {
                if (applyingLanguage) return;
                string code = cmbLang.SelectedIndex == 1 ? "en" : cmbLang.SelectedIndex == 2 ? "fr" : "auto";
                L.Apply(code);
                Settings.SaveLanguage(code);
                ApplyLanguage();
            };
            sidebar.Controls.Add(lblLang);
            sidebar.Controls.Add(cmbLang);
            sidebar.Resize += delegate { LayoutHeader(); };
        }

        void LayoutHeader()
        {
            if (cmbLang == null) return;
            cmbLang.Location = new Point(Ui.S(18), sidebar.ClientSize.Height - cmbLang.Height - Ui.S(18));
            lblLang.Location = new Point(Ui.S(20), cmbLang.Top - lblLang.Height - Ui.S(4));
        }

        // ================================================================ cartes des disques
        void BuildCards()
        {
            cardsPanel = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(84), WrapContents = false, AutoScroll = false,
                Padding = new Padding(Ui.S(24), 0, 0, Ui.S(10)), BackColor = Ui.Bg };
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                var c = new DriveCard { Letter = d.Name };
                c.Click += delegate { SelectDrive(c.Letter, true); };
                cards.Add(c);
                cardsPanel.Controls.Add(c);
            }
        }

        void UpdateCards()
        {
            foreach (DriveCard c in cards)
            {
                try { var d = new DriveInfo(c.Letter); c.Free = d.AvailableFreeSpace; c.Total = d.TotalSize; c.Invalidate(); }
                catch { }
            }
        }

        // Clic sur une carte : filtre les programmes sur ce disque (re-clic = tous les disques).
        void SelectDrive(string letter, bool toggle)
        {
            int idx = cmbProgDrive.Items.IndexOf(letter);
            if (toggle && idx == cmbProgDrive.SelectedIndex) idx = 0;
            if (idx >= 0) cmbProgDrive.SelectedIndex = idx;
            if (idx > 0) { cmbDrive.Text = letter; if (page == 1) StartScan(letter); }
        }

        void SyncCards()
        {
            string sel = cmbProgDrive.SelectedIndex > 0 ? (string)cmbProgDrive.SelectedItem : null;
            foreach (DriveCard c in cards) { c.Selected = sel != null && c.Letter == sel; c.Invalidate(); }
        }

        // ================================================================ menu latéral
        void BuildSidebar()
        {
            sidebar = new Panel { Dock = DockStyle.Left, Width = Ui.S(232), BackColor = Ui.Panel };

            // logo + nom
            var logo = new PictureBox { Size = new Size(Ui.S(36), Ui.S(36)), Location = new Point(Ui.S(18), Ui.S(22)), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Ui.Panel };
            Icon ic = Ui.AppIcon();
            if (ic != null) logo.Image = ic.ToBitmap();
            var brand = new Label { Text = "SZ Uninstaller", AutoSize = true, Font = new Font("Segoe UI Semibold", 13f), ForeColor = Ui.Text, BackColor = Ui.Panel, Location = new Point(Ui.S(62), Ui.S(27)) };
            sidebar.Controls.Add(logo);
            sidebar.Controls.Add(brand);

            // 3 entrées, une seule action chacune
            Func<string, int, NavItem> make = (glyph, y) =>
            {
                var n = new NavItem { Glyph = glyph, BackColor = Ui.Panel, Location = new Point(Ui.S(12), y), Width = Ui.S(208) };
                n.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                sidebar.Controls.Add(n);
                return n;
            };
            navProg = make("\uE71D", Ui.S(92));
            navDisk = make("\uEDA2", Ui.S(140));
            navQuar = make("\uE74D", Ui.S(188));
            navProg.Click += delegate { ShowPage(0); };
            navDisk.Click += delegate { ShowPage(1); };
            navQuar.Click += delegate { ShowPage(2); };

            BuildLanguage();
        }

        void ShowPage(int p)
        {
            page = p;
            pnlProg.Visible = p == 0;
            pnlDisk.Visible = p == 1;
            pnlQuar.Visible = p == 2;
            cardsPanel.Visible = p != 2;   // les cartes des disques ne servent pas dans l'onglet quarantaine
            navProg.Selected = p == 0; navDisk.Selected = p == 1; navQuar.Selected = p == 2;
            lblTitle.Text = L.Get(p == 0 ? "tabPrograms" : p == 1 ? "tabDisk" : "tabQuarantine");
            lblSub.Text = L.Get(p == 0 ? "subProg" : p == 1 ? "subDisk" : "subQuar");
            if (p == 2) pnlQuar.RefreshList();
            if (p == 1 && diskEntries == null && cmbDrive.Text.Length > 0 && diskPath == null) StartScan(cmbDrive.Text);
        }
        // ================================================================ listes (dessin personnalisé)
        void ThemeList(ListView lv, bool isDisk)
        {
            lv.OwnerDraw = true;
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.HideSelection = false;
            lv.MultiSelect = false;
            lv.BorderStyle = BorderStyle.None;
            lv.BackColor = Ui.Panel;
            lv.ForeColor = Ui.Text;
            lv.GridLines = false;
            lv.SmallImageList = new ImageList { ImageSize = new Size(1, Ui.S(30)) };   // astuce : fixe la hauteur des lignes
            Ui.DarkControl(lv, "DarkMode_Explorer");

            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                using (var br = new SolidBrush(Ui.Panel2)) e.Graphics.FillRectangle(br, e.Bounds);
                string t = e.Header.Text;
                if (!isDisk && e.ColumnIndex == comparer.Column) t += comparer.Ascending ? "  ▲" : "  ▼";
                bool right = isDisk ? (e.ColumnIndex == 1 || e.ColumnIndex == 2) : e.ColumnIndex == 3;
                var r = new Rectangle(e.Bounds.X + Ui.S(8), e.Bounds.Y, e.Bounds.Width - Ui.S(16), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, t, HeaderFont, r, Ui.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
            };
            lv.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = false; };
            lv.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                Rectangle b = e.Bounds;
                if (e.ColumnIndex == 0) b = new Rectangle(b.X, b.Y, lv.Columns[0].Width, b.Height);   // col. 0 : bornes parfois trop larges
                Color back = e.Item.Selected ? Ui.SelBg : (e.ItemIndex % 2 == 0 ? Ui.Panel : Ui.Row2);
                using (var br = new SolidBrush(back)) e.Graphics.FillRectangle(br, b);

                int left = b.X + Ui.S(8);
                bool right = isDisk ? (e.ColumnIndex == 1 || e.ColumnIndex == 2) : e.ColumnIndex == 3;
                Color fore = e.ColumnIndex == 0 || e.Item.Selected ? Ui.Text : Ui.Muted;
                if (isDisk && e.ColumnIndex == 1) fore = Ui.Text;
                if (!isDisk && e.ColumnIndex == 3)
                {
                    // taille : orange au-delà de 10 Go, rouge au-delà de 50 Go (repère les gros mangeurs d'espace)
                    Prog sp = (Prog)e.Item.Tag;
                    fore = sp.SizePending ? Ui.Muted : sp.SizeBytes >= (50L << 30) ? Ui.Danger : sp.SizeBytes >= (10L << 30) ? Ui.Warn : Ui.Text;
                }
                if (!isDisk && e.ColumnIndex == 0 && e.Item.Selected)
                    using (var ab = new SolidBrush(Ui.Accent)) e.Graphics.FillRectangle(ab, b.X, b.Y, Ui.S(3), b.Height);   // barre d'accent de la ligne sélectionnée

                if (!isDisk && e.ColumnIndex == 0)
                {
                    int isz = Ui.S(18);
                    ProgIcons.Draw(e.Graphics, (Prog)e.Item.Tag, new Rectangle(left, b.Y + (b.Height - isz) / 2, isz, isz));
                    left += isz + Ui.S(10);
                }
                if (isDisk)
                {
                    Entry en = (Entry)e.Item.Tag;
                    if (e.ColumnIndex == 0)
                    {
                        int sz = Ui.S(10);
                        Ui.FillRound(e.Graphics, new Rectangle(left, b.Y + (b.Height - sz) / 2, sz, sz), Ui.S(3), en.IsDir ? Ui.Accent : Ui.Muted);
                        left += Ui.S(20);
                    }
                    if (e.ColumnIndex == 3)
                    {
                        var track = new Rectangle(b.X + Ui.S(8), b.Y + (b.Height - Ui.S(10)) / 2, b.Width - Ui.S(20), Ui.S(10));
                        Ui.FillRound(e.Graphics, track, Ui.S(5), Ui.Line);
                        int w = (int)Math.Round(track.Width * Math.Min(100.0, en.Pct) / 100.0);
                        Color c = en.Pct >= 30 ? Ui.Danger : en.Pct >= 10 ? Ui.Warn : Ui.Accent;
                        if (w > 0) Ui.FillRound(e.Graphics, new Rectangle(track.X, track.Y, Math.Max(w, track.Height), track.Height), Ui.S(5), c);
                        return;
                    }
                }
                var tr = new Rectangle(left, b.Y, b.Right - left - Ui.S(8), b.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, lv.Font, tr, fore,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
            };
            lv.Resize += delegate { FitColumns(lv); };
        }

        // La 1re colonne (nom) prend toute la largeur restante.
        void FitColumns(ListView lv)
        {
            if (lv.Columns.Count == 0) return;
            int others = 0;
            for (int i = 1; i < lv.Columns.Count; i++) others += lv.Columns[i].Width;
            int avail = lv.ClientSize.Width - others;
            if (avail > Ui.S(160) && lv.Columns[0].Width != avail) lv.Columns[0].Width = avail;
        }

        // ================================================================ page programmes
        void BuildProgramsPage()
        {
            pnlProg = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(24), Ui.S(4), Ui.S(24), Ui.S(10)), BackColor = Ui.Bg };

            lvProg = new BufferedListView { Dock = DockStyle.Fill };
            ThemeList(lvProg, false);
            lvProg.ListViewItemSorter = comparer;
            int[] w = { 300, 200, 110, 100, 70, 160 };
            for (int i = 0; i < w.Length; i++) lvProg.Columns.Add("", Ui.S(w[i]));
            lvProg.ColumnClick += delegate(object s, ColumnClickEventArgs e)
            {
                if (comparer.Column == e.Column) comparer.Ascending = !comparer.Ascending;
                else { comparer.Column = e.Column; comparer.Ascending = e.Column != 3; }
                lvProg.Sort();
                lvProg.Invalidate();
            };
            lvProg.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right) return;
                ListViewItem hit = lvProg.GetItemAt(e.X, e.Y);
                if (hit == null) return;
                hit.Selected = true;   // le clic droit sélectionne aussi la ligne
                ShowProgMenu((Prog)hit.Tag, e.Location);
            };
            lvProg.SelectedIndexChanged += delegate
            {
                btnUninstall.Enabled = lvProg.SelectedItems.Count > 0 && !loading && !busy;
                bool folder = lvProg.SelectedItems.Count > 0 && ((Prog)lvProg.SelectedItems[0].Tag).IsFolder;
                btnUninstall.Text = L.Get(folder ? "removeFolder" : "uninstall");
            };

            // Barre d'outils : à gauche la recherche et les filtres, à droite les actions.
            var bar = new Panel { Dock = DockStyle.Top, Height = Ui.S(52), BackColor = Ui.Bg };
            var left = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Ui.Bg };
            var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, BackColor = Ui.Bg };
            lblSearch = MakeLabel(); lblProgDrive = MakeLabel();   // (plus affichés : le champ et la liste se décrivent eux-mêmes)
            txtSearch = new TextBox { Width = Ui.S(250), Margin = new Padding(0, Ui.S(10), Ui.S(14), 0) };
            Ui.Input(txtSearch);
            txtSearch.Font = new Font("Segoe UI", 10f);
            txtSearch.TextChanged += delegate { Fill(); };
            cmbProgDrive = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Ui.S(135), Margin = new Padding(0, Ui.S(10), Ui.S(14), 0) };
            Ui.Input(cmbProgDrive);
            cmbProgDrive.SelectedIndexChanged += delegate { SyncCards(); Fill(); };
            chkUpd = new CheckBox { AutoSize = true, Margin = new Padding(0, Ui.S(12), Ui.S(14), 0), ForeColor = Ui.Muted };
            chkSys = new CheckBox { AutoSize = true, Margin = new Padding(0, Ui.S(12), Ui.S(14), 0), ForeColor = Ui.Muted };
            chkUpd.CheckedChanged += delegate { Fill(); };
            chkSys.CheckedChanged += delegate { Fill(); };
            btnRefresh = Ui.Btn("", Ui.Panel2); btnRefresh.Margin = new Padding(0, Ui.S(8), 0, 0);
            btnUninstall = Ui.Btn("", Ui.Danger); btnUninstall.Margin = new Padding(Ui.S(8), Ui.S(8), 0, 0); btnUninstall.Enabled = false;
            btnUninstall.MinimumSize = new Size(Ui.S(150), Ui.S(34)); btnRefresh.MinimumSize = new Size(Ui.S(100), Ui.S(34));
            btnRefresh.Click += delegate { statusExtra = ""; LoadPrograms(); };
            btnUninstall.Click += delegate { DoUninstall(); };
            left.Controls.AddRange(new Control[] { txtSearch, cmbProgDrive, chkUpd, chkSys });
            right.Controls.AddRange(new Control[] { btnUninstall, btnRefresh });   // droite -> gauche : "Désinstaller" tout au bout
            bar.Controls.Add(left);
            bar.Controls.Add(right);
            lblStatus = new Label { Dock = DockStyle.Bottom, Height = Ui.S(28), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted };

            // message affiché au centre quand la recherche ne donne rien
            lblEmpty = new Label { Height = Ui.S(90), TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Muted,
                Font = new Font("Segoe UI", 11f), BackColor = Ui.Panel, Visible = false, Location = new Point(0, Ui.S(40)) };
            lvProg.Controls.Add(lblEmpty);
            lvProg.Resize += delegate { lblEmpty.Width = lvProg.ClientSize.Width; };

            pnlProg.Controls.Add(lvProg);
            pnlProg.Controls.Add(lblStatus);
            pnlProg.Controls.Add(bar);
        }

        Label MakeLabel()
        {
            return new Label { AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(0, Ui.S(12), Ui.S(6), 0) };
        }

        void LoadPrograms()
        {
            if (loading) return;
            loading = true;
            btnRefresh.Enabled = false; btnUninstall.Enabled = false;
            lblStatus.Text = L.Get("loading");
            if (sizeCts != null) sizeCts.Cancel();   // une mesure de tailles précédente n'a plus d'intérêt
            sizeCts = new CancellationTokenSource();
            CancellationToken sizeToken = sizeCts.Token;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Prog> reg = Programs.Registry();                  // phase 1 : quasi instantané
                try { reg.AddRange(Programs.Unregistered(reg)); } catch { }   // + dossiers sans désinstalleur (ex. Star Citizen)
                SafeInvoke(delegate { all = reg; Fill(); });
                List<Prog> store = Programs.Store();                   // phase 2 : plus lent
                var merged = new List<Prog>(reg);
                merged.AddRange(store);
                SafeInvoke(delegate { all = merged; loading = false; btnRefresh.Enabled = true; Fill(); });
                // phase 3 : tailles non déclarées par les programmes, mesurées sur le disque
                Programs.MeasureMissing(merged, sizeToken, delegate
                {
                    if (Interlocked.Exchange(ref sizeRepaintPending, 1) == 0)
                        SafeInvoke(delegate { sizeRepaintPending = 0; RefreshSizes(); });
                });
                SafeInvoke(delegate { RefreshSizes(); });
            });
        }

        void Fill()
        {
            string q = txtSearch.Text.Trim().ToLowerInvariant();
            string drv = cmbProgDrive.SelectedIndex > 0 ? (string)cmbProgDrive.SelectedItem : null;
            lvProg.BeginUpdate();
            lvProg.Items.Clear();
            int shown = 0; long totalSize = 0;
            foreach (Prog p in all)
            {
                if (!chkUpd.Checked && p.IsUpdate) continue;
                if (!chkSys.Checked && p.IsSystem) continue;
                if (drv != null && !string.Equals(p.Drive, drv, StringComparison.OrdinalIgnoreCase)) continue;
                if (q.Length > 0 && (p.Name + "\n" + p.Publisher).ToLowerInvariant().IndexOf(q, StringComparison.Ordinal) < 0) continue;
                var it = new ListViewItem(new[] { p.Name, p.Publisher, p.Version, SizeText(p), p.Drive.TrimEnd('\\'), L.Get(p.SourceKey) });
                it.Tag = p;
                lvProg.Items.Add(it);
                shown++; totalSize += p.SizeBytes;
            }
            lvProg.Sort();
            lvProg.EndUpdate();
            if (lvProg.Items.Count > 0) lvProg.EnsureVisible(0);   // repart du haut de la liste
            FitColumns(lvProg);
            lblEmpty.Visible = lvProg.Items.Count == 0 && !loading;
            UpdateStatus(shown, totalSize);
        }

        static string SizeText(Prog p)
        {
            return p.SizePending ? "…" : L.Size(p.SizeBytes);   // "…" tant que la taille est en cours de mesure
        }

        void UpdateStatus(int shown, long totalSize)
        {
            int pending = 0;
            foreach (Prog p in all) if (p.SizePending) pending++;
            string text = string.Format(L.Get("count"), shown, all.Count, L.Size(totalSize));
            if (loading) text = L.Get("loading") + "   " + text;
            if (pending > 0) text += "  •  " + string.Format(L.Get("measuring"), pending);
            if (statusExtra.Length > 0) text += "   •   " + statusExtra;
            lblStatus.Text = text;
            lblStatus.Tag = L.Get("storeHint");
            tip.SetToolTip(lblStatus, L.Get("storeHint"));
        }

        // Appelé quand des tailles viennent d'être mesurées : met à jour les cellules sans reconstruire la liste
        // (la position de défilement et la sélection restent intactes).
        void RefreshSizes()
        {
            long totalSize = 0;
            foreach (ListViewItem it in lvProg.Items)
            {
                Prog p = (Prog)it.Tag;
                string t = SizeText(p);
                if (it.SubItems[3].Text != t) it.SubItems[3].Text = t;
                totalSize += p.SizeBytes;
            }
            if (comparer.Column == 3) lvProg.Sort();
            lvProg.Invalidate();
            UpdateStatus(lvProg.Items.Count, totalSize);
        }

        // ---- Désinstallation avec estimation de l'espace libéré
        void DoUninstall()
        {
            if (lvProg.SelectedItems.Count == 0 || busy || loading) return;
            Prog p = (Prog)lvProg.SelectedItems[0].Tag;
            if (!p.IsStore && !p.IsFolder && string.IsNullOrEmpty(p.Uninstall)) { MessageBox.Show(L.Get("noUninstaller"), L.Get("title")); return; }

            busy = true; btnUninstall.Enabled = false;
            lblStatus.Text = L.Get("calculating");
            // Si la taille n'est pas déclarée, on la mesure sur le dossier d'installation (hors dossiers trop larges).
            Task.Factory.StartNew(() =>
            {
                if (p.SizeBytes > 0) return p.SizeBytes;
                if (!p.IsStore && !string.IsNullOrEmpty(p.Location) && Directory.Exists(p.Location) && !Programs.IsBroadDir(p.Location))
                    return Disk.DirSize(p.Location, CancellationToken.None);
                return 0L;
            }).ContinueWith(t =>
            {
                long gain = t.IsFaulted ? 0 : t.Result;
                if (t.IsFaulted) { var ignored = t.Exception; }
                SafeInvoke(delegate { busy = false; ConfirmAndRun(p, gain); });
            });
        }

        // ---- Clic droit : ouvrir le dossier / le déplacer
        void OpenFolder(string path)
        {
            try { Process.Start("explorer.exe", "\"" + path + "\""); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, L.Get("title")); }
        }

        void ShowProgMenu(Prog p, Point pt)
        {
            string folder = null;
            try { folder = Mover.FolderOf(p); } catch { }
            ContextMenuStrip m = MenuStyle.Create();
            MenuStyle.Item(m, L.Get("ctxOpen"), folder != null, delegate { OpenFolder(folder); });
            MenuStyle.Item(m, L.Get("ctxMove"), folder != null && !p.IsStore && !busy && !loading, delegate { MoveProgram(p, folder); });
            m.Items.Add(new ToolStripSeparator());
            MenuStyle.Item(m, L.Get(p.IsFolder ? "removeFolder" : "uninstall"), !busy && !loading, delegate { DoUninstall(); });
            m.Show(lvProg, pt);
        }

        void MoveProgram(Prog p, string src)
        {
            if (busy || loading) return;
            string err = Mover.CanMove(src);
            if (err != null) { MessageBox.Show(this, err, L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }

            string parent;
            using (var fb = new FolderBrowserDialog())
            {
                fb.Description = string.Format(L.Get("moveChoose"), p.Name);
                fb.ShowNewFolderButton = true;
                if (fb.ShowDialog(this) != DialogResult.OK) return;
                parent = fb.SelectedPath;
            }
            string dst = Path.Combine(parent, Path.GetFileName(src));
            err = Mover.CheckDestination(src, dst);
            if (err != null) { MessageBox.Show(this, err, L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            busy = true; btnUninstall.Enabled = false;
            lblStatus.Text = L.Get("calculating");
            Task.Factory.StartNew(() => Disk.DirSize(src, CancellationToken.None)).ContinueWith(t => SafeInvoke(delegate
            {
                busy = false;
                long size = t.IsFaulted ? 0 : t.Result;
                if (t.IsFaulted) { var ignored = t.Exception; }
                string srcDrive = Path.GetPathRoot(src), dstDrive = Path.GetPathRoot(dst);
                long dstFree = 0;
                try { dstFree = new DriveInfo(dstDrive).AvailableFreeSpace; } catch { }
                bool same = Mover.SameVolume(src, dst);
                if (!same && size > dstFree)
                {
                    MessageBox.Show(this, string.Format(L.Get("moveNoSpace"), dstDrive.TrimEnd('\\'), L.Size(size), L.Size(dstFree)), L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    Fill(); return;
                }
                long srcFree = 0;
                try { srcFree = new DriveInfo(srcDrive).AvailableFreeSpace; } catch { }
                string after = same ? L.Size(srcFree) : srcDrive.TrimEnd('\\') + " " + L.Size(srcFree + size) + "  /  " + dstDrive.TrimEnd('\\') + " " + L.Size(dstFree - size);
                string txt = string.Format(L.Get("moveConfirm"), src, dst, L.Size(size), same ? srcDrive.TrimEnd('\\') : srcDrive.TrimEnd('\\') + " / " + dstDrive.TrimEnd('\\'), after);
                if (MessageBox.Show(this, txt, L.Get("title"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { Fill(); return; }

                busy = true; btnUninstall.Enabled = false; btnRefresh.Enabled = false;
                lblStatus.Text = string.Format(L.Get("moveBusy"), p.Name);
                long freeBefore = srcFree;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string warn;
                    string e2 = Mover.Move(src, dst, delegate(string s) { SafeInvoke(delegate { lblStatus.Text = string.Format(L.Get("moveBusy"), p.Name) + " " + s; }); }, out warn);
                    long freeNow = freeBefore;
                    try { freeNow = new DriveInfo(srcDrive).AvailableFreeSpace; } catch { }
                    SafeInvoke(delegate
                    {
                        busy = false; loading = false; UpdateCards();
                        if (e2 != null)
                        {
                            statusExtra = "";
                            MessageBox.Show(this, e2, L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        else
                        {
                            statusExtra = string.Format(L.Get("moveDone"), p.Name, dst, srcDrive.TrimEnd('\\'), L.Size(freeNow), L.SizeSigned(freeNow - freeBefore));
                            if (warn != null) MessageBox.Show(this, warn, L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                        LoadPrograms();
                    });
                });
            }));
        }

        // Dossier sans désinstalleur : on le déplace en quarantaine (restaurable), puis on cherche ses restes.
        void RemoveFolder(Prog p, long gain)
        {
            string drive = p.Drive;
            long total = 0, free = 0;
            try { var di = new DriveInfo(drive); total = di.TotalSize; free = di.AvailableFreeSpace; } catch { }
            DialogResult r;
            using (var dlg = new ConfirmForm(p, drive, total, free, gain, L.Get("folderCmd") + "\r\n" + p.Location, L.Get("folderNote"))) r = dlg.ShowDialog(this);
            if (r != DialogResult.Yes) { Fill(); btnUninstall.Enabled = lvProg.SelectedItems.Count > 0; return; }

            busy = true; btnUninstall.Enabled = false; btnRefresh.Enabled = false;
            lblStatus.Text = L.Get("uninstalling");
            List<Prog> snapshot = new List<Prog>(all);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg; List<Residue> leftovers = null;
                try
                {
                    var item = new Residue { Kind = ResKind.Folder, Path = p.Location, Size = gain, Confidence = Conf.Safe, Reason = "rInstallDir", Selected = true };
                    CleanResult cr = Cleaner.Run(new List<Residue> { item }, p.Name, false, false, null);
                    if (cr.Errors.Count > 0) msg = string.Format(L.Get("error"), cr.Errors[0]);
                    else
                    {
                        msg = string.Format(L.Get("folderDone"), p.Name, L.Size(cr.QuarantinedBytes));
                        leftovers = LeftoverScanner.Scan(AppProfile.FromName(p.Name, "", snapshot), CancellationToken.None);
                    }
                }
                catch (Exception ex) { msg = string.Format(L.Get("error"), ex.Message); }
                SafeInvoke(delegate
                {
                    busy = false; loading = false; statusExtra = msg; UpdateCards(); LoadPrograms(); pnlQuar.RefreshList();
                    if (leftovers != null && leftovers.Count > 0)
                    {
                        using (var f = new ResiduesForm(p.Name, leftovers)) f.ShowDialog(this);
                        UpdateCards(); pnlQuar.RefreshList();
                    }
                });
            });
        }

        void ConfirmAndRun(Prog p, long gain)
        {
            if (p.IsFolder) { RemoveFolder(p, gain); return; }
            ProcessStartInfo psi;
            string shown;
            if (p.IsStore)
            {
                shown = "Remove-AppxPackage -Package '" + p.StoreFull.Replace("'", "''") + "'";
                psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"" + shown + "\"");
            }
            else
            {
                shown = p.Uninstall;
                psi = new ProcessStartInfo("cmd.exe", "/s /c \"" + p.Uninstall + "\"");
            }

            string drive = p.Drive;
            long total = 0, free = 0;
            try { var di = new DriveInfo(drive); total = di.TotalSize; free = di.AvailableFreeSpace; } catch { }

            DialogResult r;
            using (var dlg = new ConfirmForm(p, drive, total, free, gain, shown)) r = dlg.ShowDialog(this);
            if (r != DialogResult.Yes) { Fill(); btnUninstall.Enabled = lvProg.SelectedItems.Count > 0; return; }

            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;   // pas de console ; les fenêtres du désinstalleur s'affichent normalement
            busy = true; btnUninstall.Enabled = false; btnRefresh.Enabled = false;
            lblStatus.Text = L.Get("uninstalling");
            long freeBefore = free;
            List<Prog> snapshot = new List<Prog>(all);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg;
                List<Residue> leftovers = null;
                AppProfile prof = null;
                try
                {
                    // Le profil (nom, dossier, clé...) doit être capturé AVANT la désinstallation : après, ces infos ont disparu.
                    try { prof = AppProfile.From(p, snapshot); } catch { }
                    int code;
                    using (Process pr = Process.Start(psi)) { pr.WaitForExit(); code = pr.ExitCode; }   // attend la fin du désinstalleur
                    long freeNow = freeBefore;
                    try { freeNow = new DriveInfo(drive).AvailableFreeSpace; } catch { }
                    msg = string.Format(L.Get("finishedFreed"), code, drive.TrimEnd('\\'), L.Size(freeNow), L.SizeSigned(freeNow - freeBefore));

                    // Recherche des restes, seulement si le programme a bien disparu de la liste.
                    if (prof != null)
                    {
                        if (LeftoverScanner.StillInstalled(prof, snapshot)) msg += "   •   " + string.Format(L.Get("stillInstalled"), p.Name);
                        else
                        {
                            SafeInvoke(delegate { lblStatus.Text = string.Format(L.Get("scanningLeft"), p.Name); });
                            leftovers = LeftoverScanner.Scan(prof, CancellationToken.None);
                            if (leftovers.Count == 0) msg += "   •   " + string.Format(L.Get("noLeftovers"), p.Name);
                        }
                    }
                }
                catch (Exception ex) { msg = string.Format(L.Get("error"), ex.Message); }
                SafeInvoke(delegate
                {
                    busy = false; loading = false; statusExtra = msg; UpdateCards(); LoadPrograms();
                    if (leftovers != null && leftovers.Count > 0)
                    {
                        using (var f = new ResiduesForm(p.Name, leftovers)) f.ShowDialog(this);
                        UpdateCards(); pnlQuar.RefreshList();
                    }
                });
            });
        }

        // ================================================================ page disque
        void BuildDiskPage()
        {
            pnlDisk = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(24), Ui.S(4), Ui.S(24), Ui.S(10)), BackColor = Ui.Bg };

            lvDisk = new BufferedListView { Dock = DockStyle.Fill };
            ThemeList(lvDisk, true);
            lvDisk.Columns.Add("", Ui.S(500));
            lvDisk.Columns.Add("", Ui.S(110));
            lvDisk.Columns.Add("", Ui.S(70));
            lvDisk.Columns.Add("", Ui.S(260));
            lvDisk.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right) return;
                ListViewItem hit = lvDisk.GetItemAt(e.X, e.Y);
                if (hit == null) return;
                hit.Selected = true;
                string path = ((Entry)hit.Tag).Path;
                ContextMenuStrip m = MenuStyle.Create();
                MenuStyle.Item(m, L.Get("ctxOpenItem"), true, delegate
                {
                    try { Process.Start("explorer.exe", (Directory.Exists(path) ? "" : "/select,") + "\"" + path + "\""); } catch { }
                });
                m.Show(lvDisk, e.Location);
            };
            lvDisk.DoubleClick += delegate
            {
                if (lvDisk.SelectedItems.Count == 0) return;
                Entry e = (Entry)lvDisk.SelectedItems[0].Tag;
                if (e.IsDir) StartScan(e.Path);
            };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(48), WrapContents = false, BackColor = Ui.Bg };
            cmbDrive = new ComboBox { Width = Ui.S(260), Margin = new Padding(0, Ui.S(8), Ui.S(10), 0) };
            Ui.Input(cmbDrive);
            foreach (DriveInfo d in DriveInfo.GetDrives())
                if (d.IsReady && d.DriveType == DriveType.Fixed) cmbDrive.Items.Add(d.Name);
            if (cmbDrive.Items.Count > 0) cmbDrive.SelectedIndex = 0;
            cmbDrive.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { StartScan(cmbDrive.Text); e.SuppressKeyPress = true; } };
            btnAnalyze = Ui.Btn("", Ui.Accent); btnAnalyze.Margin = new Padding(0, Ui.S(6), Ui.S(8), 0);
            btnUp = Ui.Btn("", Ui.Panel2); btnUp.Margin = new Padding(0, Ui.S(6), Ui.S(8), 0);
            btnOpen = Ui.Btn("", Ui.Panel2); btnOpen.Margin = new Padding(0, Ui.S(6), 0, 0);
            btnAnalyze.Click += delegate { StartScan(cmbDrive.Text); };
            btnUp.Click += delegate
            {
                if (diskPath == null) return;
                DirectoryInfo parent = Directory.GetParent(diskPath.TrimEnd('\\'));
                if (parent != null) StartScan(parent.FullName);
            };
            btnOpen.Click += delegate
            {
                string target = diskPath;
                if (lvDisk.SelectedItems.Count > 0) target = ((Entry)lvDisk.SelectedItems[0].Tag).Path;
                if (target == null) return;
                Process.Start("explorer.exe", "/select,\"" + target + "\"");
            };
            bar.Controls.AddRange(new Control[] { cmbDrive, btnAnalyze, btnUp, btnOpen });

            lblDisk = new Label { Dock = DockStyle.Bottom, Height = Ui.S(28), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted };

            pnlDisk.Controls.Add(lvDisk);
            pnlDisk.Controls.Add(lblDisk);
            pnlDisk.Controls.Add(bar);
        }

        void StartScan(string path)
        {
            path = (path ?? "").Trim();
            if (path.Length == 0 || !Directory.Exists(path)) return;
            if (cts != null) cts.Cancel();
            cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            diskPath = path; cmbDrive.Text = path;
            lvDisk.Items.Clear();
            lblDisk.Text = string.Format(L.Get("scanning"), path);
            Task.Factory.StartNew(() => Disk.Children(path, token)).ContinueWith(t =>
            {
                if (t.IsFaulted) { var ignored = t.Exception; return; }
                if (token.IsCancellationRequested) return;
                List<Entry> res = t.Result;
                SafeInvoke(delegate { diskEntries = res; ShowDisk(); });
            });
        }

        void ShowDisk()
        {
            lvDisk.BeginUpdate();
            lvDisk.Items.Clear();
            long total = 0;
            if (diskEntries != null) foreach (Entry e in diskEntries) total += e.Size;
            if (diskEntries != null)
            {
                foreach (Entry e in diskEntries.Take(500))
                {
                    e.Pct = total > 0 ? 100.0 * e.Size / total : 0;
                    var it = new ListViewItem(new[] { Path.GetFileName(e.Path), L.Size(e.Size), e.Pct.ToString("0.0"), "" });
                    it.Tag = e;
                    lvDisk.Items.Add(it);
                }
            }
            lvDisk.EndUpdate();
            FitColumns(lvDisk);
            string free = "?", size = "?";
            try { var di = new DriveInfo(Path.GetPathRoot(diskPath)); free = L.Size(di.AvailableFreeSpace); size = L.Size(di.TotalSize); } catch { }
            lblDisk.Text = string.Format(L.Get("diskTotal"), diskPath, L.Size(total), free, size);
        }

        // ================================================================ langue
        void ApplyLanguage()
        {
            applyingLanguage = true;
            Text = L.Get("title");
            lblLang.Text = L.Get("language");
            cmbLang.Items.Clear();
            cmbLang.Items.Add(L.Get("auto")); cmbLang.Items.Add("English"); cmbLang.Items.Add("Français");
            cmbLang.SelectedIndex = L.Setting == "en" ? 1 : L.Setting == "fr" ? 2 : 0;
            LayoutHeader();

            navProg.Text = L.Get("tabPrograms");
            navDisk.Text = L.Get("tabDisk");
            navQuar.Text = L.Get("navCleanup");
            lblTitle.Text = L.Get(page == 0 ? "tabPrograms" : page == 1 ? "tabDisk" : "tabQuarantine");
            lblSub.Text = L.Get(page == 0 ? "subProg" : page == 1 ? "subDisk" : "subQuar");
            Ui.Cue(txtSearch, L.Get("searchHint"));
            if (pnlQuar != null) pnlQuar.ApplyLanguage();

            int keep = cmbProgDrive.SelectedIndex;
            cmbProgDrive.Items.Clear();
            cmbProgDrive.Items.Add(L.Get("allDrives"));
            foreach (DriveCard c in cards) cmbProgDrive.Items.Add(c.Letter);
            cmbProgDrive.SelectedIndex = keep >= 0 && keep < cmbProgDrive.Items.Count ? keep : 0;

            lblEmpty.Text = L.Get("noResults");
            lblSearch.Text = L.Get("search");
            lblProgDrive.Text = L.Get("driveLabel");
            chkUpd.Text = L.Get("showUpdatesShort");
            chkSys.Text = L.Get("showSystemShort");
            btnRefresh.Text = L.Get("refresh");
            btnUninstall.Text = L.Get("uninstall");
            string[] cols = { "colName", "colPublisher", "colVersion", "colSize", "colDrive", "colSource" };
            for (int i = 0; i < cols.Length; i++) lvProg.Columns[i].Text = L.Get(cols[i]);

            btnAnalyze.Text = L.Get("analyze");
            btnUp.Text = L.Get("up");
            btnOpen.Text = L.Get("openExplorer");
            lvDisk.Columns[0].Text = L.Get("colItem");
            lvDisk.Columns[1].Text = L.Get("colSize");
            lvDisk.Columns[2].Text = L.Get("colPct");
            lvDisk.Columns[3].Text = L.Get("colBar");

            applyingLanguage = false;
            SyncCards();
            foreach (DriveCard c in cards) c.Invalidate();
            Fill();
            if (diskEntries != null) ShowDisk();
        }

        void SafeInvoke(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }
    }
}
