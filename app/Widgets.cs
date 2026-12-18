// SZ Uninstaller - thème sombre et composants visuels. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SZ
{
    static class Ui
    {
        public static readonly Color Bg = Color.FromArgb(22, 24, 30);
        public static readonly Color Panel = Color.FromArgb(32, 35, 44);
        public static readonly Color Row2 = Color.FromArgb(37, 40, 50);
        public static readonly Color Panel2 = Color.FromArgb(44, 48, 60);
        public static readonly Color Line = Color.FromArgb(58, 63, 78);
        public static readonly Color Text = Color.FromArgb(230, 233, 240);
        public static readonly Color Muted = Color.FromArgb(150, 157, 174);
        public static readonly Color Accent = Color.FromArgb(76, 141, 255);
        public static readonly Color SelBg = Color.FromArgb(46, 78, 140);
        public static readonly Color Danger = Color.FromArgb(226, 78, 78);
        public static readonly Color Warn = Color.FromArgb(240, 168, 58);
        public static readonly Color Ok = Color.FromArgb(62, 207, 142);

        // Facteur d'échelle de l'écran (125 % => 1.25). Toutes les tailles en pixels passent par S().
        public static readonly float Scale = ComputeScale();
        static float ComputeScale()
        {
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
            catch { return 1f; }
        }
        public static int S(int v) { return (int)Math.Round(v * Scale); }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string subApp, string subIdList);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);

        // Barres de défilement / listes déroulantes sombres (Windows 10 1809+ ; sans effet sinon).
        public static void DarkControl(Control c, string theme)
        {
            Action apply = delegate { try { SetWindowTheme(c.Handle, theme, null); } catch { } };
            if (c.IsHandleCreated) apply(); else c.HandleCreated += delegate { apply(); };
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        // Liste standard (dessin natif, cases à cocher possibles) : thème sombre pour la liste ET son en-tête de colonnes.
        public static void DarkList(ListView lv)
        {
            DarkControl(lv, "DarkMode_Explorer");
            // En-tête dessiné à la main ; lignes et cases à cocher gardent le dessin natif (DrawDefault).
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                using (var b = new SolidBrush(Panel2)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var p = new Pen(Line)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                HorizontalAlignment al = e.Header.TextAlign;
                TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding |
                    (al == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                Rectangle r = Rectangle.Inflate(e.Bounds, -S(8), 0);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, new Font("Segoe UI Semibold", 9f), r, Muted, f);
            };
            lv.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = true; };
            lv.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e) { e.DrawDefault = true; };
            // la dernière colonne remplit la largeur restante (sinon une bande blanche apparaît à droite de l'en-tête)
            Action fill = delegate
            {
                int n = lv.Columns.Count; if (n == 0) return;
                int used = 0; for (int i = 0; i < n - 1; i++) used += lv.Columns[i].Width;
                int rest = lv.ClientSize.Width - used;
                if (rest > S(60) && lv.Columns[n - 1].Width != rest) lv.Columns[n - 1].Width = rest;
            };
            lv.Resize += delegate { fill(); };
            lv.HandleCreated += delegate { fill(); };
        }

        // Icône de l'application (fenêtre + barre des tâches), dessinée en code : carré arrondi bleu avec un "S".
        public static Icon AppIcon()
        {
            try
            {
                using (var bmp = new Bitmap(64, 64))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        using (GraphicsPath p = Round(new Rectangle(2, 2, 60, 60), 14))
                        using (var br = new LinearGradientBrush(new Rectangle(0, 0, 64, 64), Color.FromArgb(96, 160, 255), Color.FromArgb(52, 98, 220), 90f))
                            g.FillPath(br, p);
                        using (var f = new Font("Segoe UI", 34f, FontStyle.Bold, GraphicsUnit.Pixel))
                            TextRenderer.DrawText(g, "S", f, new Rectangle(0, 0, 64, 64), Color.White,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                    return Icon.FromHandle(bmp.GetHicon());
                }
            }
            catch { return null; }
        }

        public static void DarkTitleBar(IntPtr handle)
        {
            try { int v = 1; DwmSetWindowAttribute(handle, 20, ref v, 4); } catch { }
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Rectangle r, int radius, Color c)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath p = Round(r, radius))
            using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        static Color Shift(Color c, int d)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, c.R + d)), Math.Max(0, Math.Min(255, c.G + d)), Math.Max(0, Math.Min(255, c.B + d)));
        }

        public static Button Btn(string text, Color back)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.UseVisualStyleBackColor = false;
            b.BackColor = back;
            b.ForeColor = Color.White;
            b.Cursor = Cursors.Hand;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.MinimumSize = new Size(0, S(32));
            b.Padding = new Padding(S(8), 0, S(8), 0);
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Shift(back, 20);
            b.FlatAppearance.MouseDownBackColor = Shift(back, -18);
            b.EnabledChanged += delegate
            {
                b.BackColor = b.Enabled ? back : Panel2;
                b.ForeColor = b.Enabled ? Color.White : Muted;
            };
            return b;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessage")]
        static extern IntPtr SendMessageStr(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        // Texte grisé dans un champ vide (EM_SETCUEBANNER).
        public static void Cue(TextBox tb, string text)
        {
            Action apply = delegate { try { SendMessageStr(tb.Handle, 0x1501, new IntPtr(1), text); } catch { } };
            if (tb.IsHandleCreated) apply(); else tb.HandleCreated += delegate { apply(); };
        }

        public static void Input(Control c)
        {
            c.BackColor = Panel2;
            c.ForeColor = Text;
            var cb = c as ComboBox;
            if (cb != null) { cb.FlatStyle = FlatStyle.Flat; DarkControl(cb, "DarkMode_CFD"); }
            var tb = c as TextBox;
            if (tb != null) tb.BorderStyle = BorderStyle.FixedSingle;
        }

        // Barre d'occupation d'un disque : utilisé (accent), + éventuellement la part libérée (vert).
        public static void DrawSpaceBar(Graphics g, Rectangle r, long total, long used, long gain)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int rad = r.Height / 2;
            FillRound(g, r, rad, Line);
            if (total <= 0) return;
            long usedAfter = Math.Max(0, used - gain);
            double freeFrac = 1.0 - (double)usedAfter / total;
            Color col = freeFrac < 0.10 ? Danger : freeFrac < 0.20 ? Warn : Accent;
            int wUsedAfter = (int)Math.Round(r.Width * (double)usedAfter / total);
            int wUsed = (int)Math.Round(r.Width * (double)used / total);
            if (gain > 0 && wUsed > wUsedAfter)
            {
                // part libérée : vert, de usedAfter à used
                FillRound(g, new Rectangle(r.X, r.Y, Math.Max(wUsed, r.Height), r.Height), rad, Ok);
            }
            if (wUsedAfter > 0) FillRound(g, new Rectangle(r.X, r.Y, Math.Max(wUsedAfter, r.Height), r.Height), rad, col);
        }
    }

    // ListView sans scintillement.
    class BufferedListView : ListView
    {
        public BufferedListView()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }

    // Carte d'un disque : lettre, espace libre, barre d'occupation. Cliquable.
    class DriveCard : Control
    {
        public string Letter = "";
        public long Free, Total;
        public bool Selected;
        bool hover;
        static readonly Font BigFont = new Font("Segoe UI Semibold", 12f);
        static readonly Font SmallFont = new Font("Segoe UI", 9f);

        public DriveCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(Ui.S(250), Ui.S(72));
            Margin = new Padding(0, 0, Ui.S(12), 0);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Ui.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Ui.FillRound(g, r, Ui.S(10), hover ? Ui.Panel2 : Ui.Panel);
            if (Selected) using (GraphicsPath p = Ui.Round(r, Ui.S(10))) using (var pen = new Pen(Ui.Accent, 2f)) g.DrawPath(pen, p);

            TextRenderer.DrawText(g, Letter.TrimEnd('\\'), BigFont, new Point(Ui.S(14), Ui.S(8)), Ui.Text);
            double freePct = Total > 0 ? 100.0 * Free / Total : 0;
            // pourcentage utilisé, aligné à droite sur la 1re ligne
            TextRenderer.DrawText(g, string.Format("{0:0}%", 100.0 - freePct), SmallFont,
                new Rectangle(Width - Ui.S(70), Ui.S(10), Ui.S(56), Ui.S(20)), Ui.Muted, TextFormatFlags.Right | TextFormatFlags.NoPadding);
            Color c = freePct < 10 ? Ui.Danger : freePct < 20 ? Ui.Warn : Ui.Muted;
            TextRenderer.DrawText(g, string.Format(L.Get("driveFree"), L.Size(Free), L.Size(Total)), SmallFont,
                new Point(Ui.S(14), Ui.S(32)), c);
            Ui.DrawSpaceBar(g, new Rectangle(Ui.S(14), Height - Ui.S(18), Width - Ui.S(30), Ui.S(8)), Total, Total - Free, 0);
        }
    }

    // Couleurs sombres pour les menus contextuels (clic droit).
    class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Ui.Panel; } }
        public override Color ImageMarginGradientBegin { get { return Ui.Panel; } }
        public override Color ImageMarginGradientMiddle { get { return Ui.Panel; } }
        public override Color ImageMarginGradientEnd { get { return Ui.Panel; } }
        public override Color MenuBorder { get { return Ui.Line; } }
        public override Color MenuItemBorder { get { return Ui.SelBg; } }
        public override Color MenuItemSelected { get { return Ui.SelBg; } }
        public override Color MenuItemSelectedGradientBegin { get { return Ui.SelBg; } }
        public override Color MenuItemSelectedGradientEnd { get { return Ui.SelBg; } }
        public override Color SeparatorDark { get { return Ui.Line; } }
        public override Color SeparatorLight { get { return Ui.Line; } }
    }

    static class MenuStyle
    {
        public static ContextMenuStrip Create()
        {
            var m = new ContextMenuStrip();
            m.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
            m.BackColor = Ui.Panel; m.ForeColor = Ui.Text;
            m.Font = new Font("Segoe UI", 9.5f);
            m.ShowImageMargin = false;
            return m;
        }

        public static ToolStripMenuItem Item(ContextMenuStrip m, string text, bool enabled, EventHandler click)
        {
            var it = new ToolStripMenuItem(text);
            it.Enabled = enabled;
            it.ForeColor = enabled ? Ui.Text : Ui.Muted;
            it.Padding = new Padding(0, Ui.S(4), 0, Ui.S(4));
            if (click != null) it.Click += click;
            m.Items.Add(it);
            return it;
        }
    }

    // Élément du menu latéral : pictogramme + texte, survol et état sélectionné.
    class NavItem : Control
    {
        static readonly Font IconFont = new Font("Segoe MDL2 Assets", 13f);
        static readonly Font TextFont = new Font("Segoe UI Semibold", 10f);
        public string Glyph = "";
        bool hot, sel;
        public bool Selected { get { return sel; } set { sel = value; Invalidate(); } }

        public NavItem()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, false);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Height = Ui.S(44);
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (sel) Ui.FillRound(g, r, Ui.S(8), Ui.SelBg);
            else if (hot) Ui.FillRound(g, r, Ui.S(8), Ui.Panel2);
            if (sel) Ui.FillRound(g, new Rectangle(0, Ui.S(11), Ui.S(4), Height - Ui.S(22)), Ui.S(2), Ui.Accent);
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, Glyph, IconFont, new Rectangle(Ui.S(16), 0, Ui.S(30), Height), sel ? Color.White : Ui.Muted, f);
            TextRenderer.DrawText(g, Text, TextFont, new Rectangle(Ui.S(52), 0, Width - Ui.S(60), Height), sel ? Color.White : Ui.Text, f);
        }
    }

    // Fenêtre de confirmation : montre l'espace libre sur le disque avant / après la désinstallation.
    class ConfirmForm : Form
    {
        readonly string drive;
        readonly long total, free, gain;
        readonly bool known;

        public ConfirmForm(Prog p, string driveName, long total, long free, long gain, string command, string noteText = null)
        {
            this.drive = driveName; this.total = total; this.free = free;
            this.gain = Math.Min(gain, Math.Max(0, total - free));   // on ne peut pas libérer plus que l'espace utilisé
            this.known = gain > 0;

            Text = L.Get("title");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Ui.Bg; ForeColor = Ui.Text;
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(Ui.S(600), Ui.S(470));

            var lblTitle = new Label();
            lblTitle.Text = string.Format(L.Get("confTitle"), p.Name);
            lblTitle.Font = new Font("Segoe UI Semibold", 15f);
            lblTitle.SetBounds(Ui.S(24), Ui.S(18), Ui.S(552), Ui.S(36));
            lblTitle.AutoEllipsis = true;

            var lblCmd = new Label();
            lblCmd.Text = L.Get("confCmd");
            lblCmd.ForeColor = Ui.Muted;
            lblCmd.SetBounds(Ui.S(24), Ui.S(62), Ui.S(552), Ui.S(20));

            var txtCmd = new TextBox();
            txtCmd.Text = command;
            txtCmd.ReadOnly = true; txtCmd.Multiline = true; txtCmd.ScrollBars = ScrollBars.Vertical;
            txtCmd.Font = new Font("Consolas", 9f);
            Ui.Input(txtCmd);
            txtCmd.SetBounds(Ui.S(24), Ui.S(84), Ui.S(552), Ui.S(58));

            var space = new Panel();
            space.SetBounds(Ui.S(24), Ui.S(156), Ui.S(552), Ui.S(190));
            space.BackColor = Ui.Panel;
            space.Paint += PaintSpace;

            var note = new Label();
            note.Text = noteText ?? L.Get("confNote");
            note.ForeColor = Ui.Muted;
            note.SetBounds(Ui.S(24), Ui.S(358), Ui.S(552), Ui.S(52));

            var btnCancel = Ui.Btn(L.Get("btnCancel"), Ui.Panel2);
            var btnOk = Ui.Btn(L.Get("btnUninstallNow"), Ui.Danger);
            btnCancel.MinimumSize = new Size(Ui.S(110), Ui.S(36));
            btnOk.MinimumSize = new Size(Ui.S(130), Ui.S(36));
            btnOk.Location = new Point(Ui.S(576) - Ui.S(130), Ui.S(420));
            btnCancel.Location = new Point(btnOk.Left - Ui.S(120), Ui.S(420));
            btnOk.DialogResult = DialogResult.Yes;
            btnCancel.DialogResult = DialogResult.No;
            AcceptButton = btnCancel;   // Entrée = Annuler : on ne désinstalle jamais par accident
            CancelButton = btnCancel;

            Controls.AddRange(new Control[] { lblTitle, lblCmd, txtCmd, space, note, btnCancel, btnOk });
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitleBar(Handle); }

        void PaintSpace(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = ((Control)sender).Width;
            int pad = Ui.S(18);
            Font bold = new Font("Segoe UI Semibold", 11f);
            Font small = new Font("Segoe UI", 9f);
            Font big = new Font("Segoe UI Semibold", 12f);

            TextRenderer.DrawText(g, string.Format(L.Get("confDrive"), drive), bold, new Point(pad, Ui.S(12)), Ui.Text);

            long used = Math.Max(0, total - free);
            int labelW = Ui.S(120), rightW = Ui.S(130);
            Rectangle bar1 = new Rectangle(pad + labelW, Ui.S(58), w - 2 * pad - labelW - rightW, Ui.S(14));
            Rectangle bar2 = new Rectangle(pad + labelW, Ui.S(92), bar1.Width, Ui.S(14));

            TextRenderer.DrawText(g, L.Get("confNow"), small, new Point(pad, Ui.S(56)), Ui.Muted);
            Ui.DrawSpaceBar(g, bar1, total, used, 0);
            TextRenderer.DrawText(g, string.Format(L.Get("confFree"), L.Size(free)), small, new Point(bar1.Right + Ui.S(10), Ui.S(56)), Ui.Text);

            TextRenderer.DrawText(g, L.Get("confAfter"), small, new Point(pad, Ui.S(90)), Ui.Muted);
            Ui.DrawSpaceBar(g, bar2, total, used, gain);
            TextRenderer.DrawText(g, string.Format(L.Get("confFree"), L.Size(free + gain)), small, new Point(bar2.Right + Ui.S(10), Ui.S(90)),
                known ? Ui.Ok : Ui.Text);

            if (known)
                TextRenderer.DrawText(g, string.Format(L.Get("confResult"), L.Size(gain), L.Size(free + gain), drive.TrimEnd('\\')),
                    big, new Point(pad, Ui.S(130)), Ui.Ok);
            else
            {
                var r = new Rectangle(pad, Ui.S(126), w - 2 * pad, Ui.S(50));
                TextRenderer.DrawText(g, string.Format(L.Get("confUnknown"), L.Size(free)), small, r, Ui.Warn,
                    TextFormatFlags.WordBreak | TextFormatFlags.Left);
            }
        }
    }
}
