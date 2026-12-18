// SZ Uninstaller - interface de la recherche des restes et de la quarantaine. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SZ
{
    // Petite fenêtre de saisie d'un texte.
    class PromptForm : Form
    {
        readonly TextBox box = new TextBox();
        public string Value { get { return box.Text.Trim(); } }

        public PromptForm(string label)
        {
            Text = L.Get("title");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Ui.Bg; ForeColor = Ui.Text; Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(Ui.S(520), Ui.S(150));
            var lbl = new Label { Text = label, AutoSize = false };
            lbl.SetBounds(Ui.S(20), Ui.S(18), Ui.S(480), Ui.S(40));
            Ui.Input(box);
            box.SetBounds(Ui.S(20), Ui.S(62), Ui.S(480), Ui.S(26));
            var ok = Ui.Btn(L.Get("btnOk"), Ui.Accent); var cancel = Ui.Btn(L.Get("btnCancel"), Ui.Panel2);
            ok.MinimumSize = new Size(Ui.S(100), Ui.S(34)); cancel.MinimumSize = new Size(Ui.S(100), Ui.S(34));
            ok.Location = new Point(Ui.S(500) - Ui.S(100), Ui.S(100)); cancel.Location = new Point(ok.Left - Ui.S(110), Ui.S(100));
            ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
            AcceptButton = ok; CancelButton = cancel;
            Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitleBar(Handle); }
    }

    // Fenêtre qui liste les restes trouvés : cases à cocher, score de confiance, simulation, nettoyage.
    class ResiduesForm : Form
    {
        readonly string program;
        readonly List<Residue> items;
        readonly BufferedListView lv = new BufferedListView();
        readonly Label lblSum = new Label(), lblStatus = new Label();
        readonly CheckBox chkPerm = new CheckBox();
        readonly Button btnSim, btnClean, btnSafe, btnNone, btnClose;
        bool busy, updating;

        public bool Changed;   // vrai si au moins un élément a été traité

        static string KindName(ResKind k)
        {
            switch (k)
            {
                case ResKind.Folder: return L.Get("kFolder");
                case ResKind.File: return L.Get("kFile");
                case ResKind.Shortcut: return L.Get("kShortcut");
                case ResKind.RegKey: return L.Get("kRegKey");
                case ResKind.RegValue: return L.Get("kRegValue");
                case ResKind.Service: return L.Get("kService");
                default: return L.Get("kTask");
            }
        }
        static string ConfName(Conf c) { return c == Conf.Safe ? L.Get("cSafe") : c == Conf.Probable ? L.Get("cProbable") : L.Get("cDoubtful"); }
        static Color ConfColor(Conf c) { return c == Conf.Safe ? Ui.Ok : c == Conf.Probable ? Ui.Warn : Ui.Danger; }

        public ResiduesForm(string program, List<Residue> items)
        {
            this.program = program; this.items = items;
            Text = L.Get("title");
            MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Ui.Bg; ForeColor = Ui.Text; Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(Ui.S(1040), Ui.S(640));
            MinimumSize = new Size(Ui.S(800), Ui.S(480));

            var top = new Panel { Dock = DockStyle.Top, Height = Ui.S(92), BackColor = Ui.Bg, Padding = new Padding(Ui.S(22), Ui.S(14), Ui.S(22), 0) };
            var title = new Label { Text = string.Format(L.Get("leftTitle"), program), Font = new Font("Segoe UI Semibold", 15f), Dock = DockStyle.Top, Height = Ui.S(34), AutoEllipsis = true };
            var intro = new Label { Text = L.Get("leftIntro"), ForeColor = Ui.Muted, Dock = DockStyle.Fill };
            top.Controls.Add(intro); top.Controls.Add(title);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(128), BackColor = Ui.Bg, Padding = new Padding(Ui.S(22), Ui.S(8), Ui.S(22), Ui.S(10)) };
            lblSum.SetBounds(Ui.S(22), Ui.S(8), Ui.S(600), Ui.S(20));
            lblStatus.SetBounds(Ui.S(22), Ui.S(30), Ui.S(960), Ui.S(20)); lblStatus.ForeColor = Ui.Muted; lblStatus.AutoEllipsis = true;
            lblStatus.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            chkPerm.Text = L.Get("chkPermanent"); chkPerm.ForeColor = Ui.Danger; chkPerm.AutoSize = true; chkPerm.Location = new Point(Ui.S(22), Ui.S(54));

            btnSafe = Ui.Btn(L.Get("btnSelSafe"), Ui.Panel2); btnNone = Ui.Btn(L.Get("btnSelNone"), Ui.Panel2);
            btnSim = Ui.Btn(L.Get("btnSimulate"), Ui.Panel2); btnClean = Ui.Btn(L.Get("btnClean"), Ui.Accent); btnClose = Ui.Btn(L.Get("btnClose"), Ui.Panel2);
            var flowL = new FlowLayoutPanel { Left = Ui.S(22), Top = Ui.S(82), Height = Ui.S(40), Width = Ui.S(420), WrapContents = false, BackColor = Ui.Bg, Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            flowL.Controls.AddRange(new Control[] { btnSafe, btnNone });
            var flowR = new FlowLayoutPanel { Top = Ui.S(82), Height = Ui.S(40), Width = Ui.S(560), WrapContents = false, FlowDirection = FlowDirection.RightToLeft, BackColor = Ui.Bg, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            flowR.Left = bottom.Width - Ui.S(22) - flowR.Width;
            flowR.Controls.AddRange(new Control[] { btnClose, btnClean, btnSim });
            bottom.Controls.AddRange(new Control[] { lblSum, lblStatus, chkPerm, flowL, flowR });
            bottom.Resize += delegate { flowR.Left = bottom.ClientSize.Width - Ui.S(22) - flowR.Width; };

            lv.Dock = DockStyle.Fill;
            lv.View = View.Details; lv.FullRowSelect = true; lv.CheckBoxes = true; lv.HideSelection = false; lv.ShowGroups = false;
            lv.BorderStyle = BorderStyle.None; lv.BackColor = Ui.Panel; lv.ForeColor = Ui.Text;
            lv.Columns.Add(L.Get("colType"), Ui.S(120)); lv.Columns.Add(L.Get("colItem"), Ui.S(470)); lv.Columns.Add(L.Get("colSize"), Ui.S(90));
            lv.Columns.Add(L.Get("colConf"), Ui.S(90)); lv.Columns.Add(L.Get("colReason"), Ui.S(240));
            lv.Columns[2].TextAlign = HorizontalAlignment.Right;
            Ui.DarkList(lv);
            lv.ItemChecked += delegate { if (!updating) UpdateSummary(); };
            lv.Resize += delegate { if (lv.Columns.Count == 5) lv.Columns[1].Width = Math.Max(Ui.S(200), lv.ClientSize.Width - Ui.S(120 + 90 + 90 + 240) - Ui.S(4)); };

            Controls.Add(lv); Controls.Add(bottom); Controls.Add(top);

            updating = true;
            foreach (Residue r in items)
            {
                string shown = r.Path + (r.ValueName.Length > 0 ? "  [" + r.ValueName + "]" : "");
                var it = new ListViewItem(new[] { KindName(r.Kind), shown, r.IsFile ? L.Size(r.Size) : "", ConfName(r.Confidence), L.Get(r.Reason) });
                it.Tag = r; it.Checked = r.Selected; it.UseItemStyleForSubItems = false;
                it.SubItems[3].ForeColor = ConfColor(r.Confidence);
                it.SubItems[4].ForeColor = Ui.Muted;
                lv.Items.Add(it);
            }
            updating = false;
            UpdateSummary();

            btnSafe.Click += delegate { SetChecks(true); };
            btnNone.Click += delegate { updating = true; foreach (ListViewItem it in lv.Items) it.Checked = false; updating = false; UpdateSummary(); };
            btnSim.Click += delegate { Run(true); };
            btnClean.Click += delegate { Run(false); };
            btnClose.Click += delegate { Close(); };
            CancelButton = btnClose;
            FormClosing += delegate(object s, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitleBar(Handle); }

        void SetChecks(bool onlySafe)
        {
            updating = true;
            foreach (ListViewItem it in lv.Items) it.Checked = ((Residue)it.Tag).Confidence == Conf.Safe;
            updating = false; UpdateSummary();
        }

        List<Residue> Checked()
        {
            var l = new List<Residue>();
            foreach (ListViewItem it in lv.Items) if (it.Checked) l.Add((Residue)it.Tag);
            return l;
        }

        void UpdateSummary()
        {
            var sel = Checked();
            lblSum.Text = string.Format(L.Get("selSummary"), sel.Count, lv.Items.Count, L.Size(sel.Where(r => r.IsFile).Sum(r => r.Size)));
            btnClean.Enabled = btnSim.Enabled = !busy && sel.Count > 0;
        }

        void SetBusy(bool b)
        {
            busy = b;
            btnSim.Enabled = btnClean.Enabled = btnSafe.Enabled = btnNone.Enabled = btnClose.Enabled = chkPerm.Enabled = lv.Enabled = !b;
            if (!b) UpdateSummary();
            UseWaitCursor = b;
        }

        void Run(bool simulate)
        {
            List<Residue> sel = Checked();
            if (sel.Count == 0 || busy) return;
            bool permanent = chkPerm.Checked && !simulate;
            if (permanent && MessageBox.Show(this, L.Get("permConfirm"), L.Get("title"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            SetBusy(true);
            ThreadPool.QueueUserWorkItem(delegate
            {
                CleanResult cr = null; string fatal = null;
                try
                {
                    cr = Cleaner.Run(sel, program, simulate, permanent, delegate(string path)
                    {
                        Post(delegate { lblStatus.Text = string.Format(L.Get("working"), path); });
                    });
                }
                catch (Exception ex) { fatal = ex.Message; }
                Post(delegate { Finish(cr, fatal, simulate, permanent); });
            });
        }

        void Post(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void Finish(CleanResult cr, string fatal, bool simulate, bool permanent)
        {
            SetBusy(false);
            if (cr == null) { lblStatus.Text = string.Format(L.Get("error"), fatal); return; }
            if (simulate) { lblStatus.ForeColor = Ui.Ok; lblStatus.Text = string.Format(L.Get("simDone"), cr.Simulated); return; }

            // retire de la liste ce qui a été traité
            updating = true;
            var done = new HashSet<Residue>(cr.Done);
            foreach (ListViewItem it in lv.Items.Cast<ListViewItem>().ToList()) if (done.Contains((Residue)it.Tag)) lv.Items.Remove(it);
            updating = false;
            if (cr.Ok > 0) Changed = true;
            UpdateSummary();

            lblStatus.ForeColor = cr.Errors.Count == 0 ? Ui.Ok : Ui.Warn;
            lblStatus.Text = permanent ? string.Format(L.Get("cleanDoneP"), cr.Ok, L.Size(cr.DeletedBytes))
                                       : string.Format(L.Get("cleanDoneQ"), cr.Ok, L.Size(cr.QuarantinedBytes));
            if (cr.Errors.Count > 0)
            {
                var sb = new StringBuilder(string.Format(L.Get("cleanErrors"), cr.Errors.Count));
                foreach (string e in cr.Errors.Take(10)) sb.Append("\r\n - " + e);
                MessageBox.Show(this, sb.ToString(), L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    // Onglet "Restes & quarantaine" : contenu de la quarantaine (restaurer / purger), journal, recherche manuelle.
    class QuarantinePanel : Panel
    {
        readonly Form owner;
        readonly Func<List<Prog>> getAll;
        readonly Action afterChange;     // rafraîchit les cartes de disque
        readonly BufferedListView lv = new BufferedListView();
        readonly Label lblHint = new Label(), lblEmpty = new Label(), lblStatus = new Label();
        readonly Button btnRestore, btnPurge, btnJournal, btnScan;
        bool busy;

        public QuarantinePanel(Form owner, Func<List<Prog>> getAll, Action afterChange)
        {
            this.owner = owner; this.getAll = getAll; this.afterChange = afterChange;
            Dock = DockStyle.Fill; BackColor = Ui.Bg; Padding = new Padding(Ui.S(24), Ui.S(4), Ui.S(24), Ui.S(10)); Visible = false;

            lblHint.Dock = DockStyle.Top; lblHint.Height = Ui.S(44); lblHint.ForeColor = Ui.Muted;
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(48), WrapContents = false, BackColor = Ui.Bg };
            btnRestore = Ui.Btn("", Ui.Accent); btnPurge = Ui.Btn("", Ui.Danger); btnJournal = Ui.Btn("", Ui.Panel2); btnScan = Ui.Btn("", Ui.Panel2);
            foreach (Button b in new[] { btnRestore, btnPurge, btnJournal, btnScan }) b.Margin = new Padding(0, Ui.S(6), Ui.S(8), 0);
            bar.Controls.AddRange(new Control[] { btnRestore, btnPurge, btnJournal, btnScan });
            btnRestore.Enabled = btnPurge.Enabled = false;

            lblStatus.Dock = DockStyle.Bottom; lblStatus.Height = Ui.S(26); lblStatus.ForeColor = Ui.Muted; lblStatus.TextAlign = ContentAlignment.MiddleLeft;

            lv.Dock = DockStyle.Fill; lv.View = View.Details; lv.FullRowSelect = true; lv.HideSelection = false; lv.MultiSelect = false;
            lv.BorderStyle = BorderStyle.None; lv.BackColor = Ui.Panel; lv.ForeColor = Ui.Text;
            lv.Columns.Add("", Ui.S(300)); lv.Columns.Add("", Ui.S(170)); lv.Columns.Add("", Ui.S(90)); lv.Columns.Add("", Ui.S(110));
            lv.Columns[2].TextAlign = HorizontalAlignment.Right; lv.Columns[3].TextAlign = HorizontalAlignment.Right;
            Ui.DarkList(lv);
            lv.SelectedIndexChanged += delegate { btnRestore.Enabled = btnPurge.Enabled = !busy && lv.SelectedItems.Count > 0; };
            lblEmpty.AutoSize = false; lblEmpty.ForeColor = Ui.Muted; lblEmpty.BackColor = Ui.Panel; lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
            lblEmpty.Font = new Font("Segoe UI", 11f); lblEmpty.Height = Ui.S(80); lblEmpty.Location = new Point(0, Ui.S(40)); lblEmpty.Visible = false;
            lv.Controls.Add(lblEmpty);
            lv.Resize += delegate { lblEmpty.Width = lv.ClientSize.Width; };

            Controls.Add(lv); Controls.Add(lblStatus); Controls.Add(bar);   // (le texte d'aide est maintenant le sous-titre de la page)

            btnRestore.Click += delegate { DoRestore(); };
            btnPurge.Click += delegate { DoPurge(); };
            btnJournal.Click += delegate
            {
                string f = Path.Combine(Cleaner.DataDir, "journal.log");
                try { if (File.Exists(f)) Process.Start("notepad.exe", "\"" + f + "\""); else { Directory.CreateDirectory(Cleaner.DataDir); Process.Start("explorer.exe", "\"" + Cleaner.DataDir + "\""); } } catch { }
            };
            btnScan.Click += delegate { ManualScan(); };
            ApplyLanguage();
        }

        public void ApplyLanguage()
        {
            lblHint.Text = L.Get("qHint");
            btnRestore.Text = L.Get("btnRestore"); btnPurge.Text = L.Get("btnPurge"); btnJournal.Text = L.Get("btnJournal"); btnScan.Text = L.Get("btnScanName");
            lv.Columns[0].Text = L.Get("colProgram"); lv.Columns[1].Text = L.Get("colDate"); lv.Columns[2].Text = L.Get("colItems"); lv.Columns[3].Text = L.Get("colSize");
            lblEmpty.Text = L.Get("qEmpty");
            RefreshList();
        }

        public void RefreshList()
        {
            Task.Factory.StartNew(() => Quarantine.List()).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated || t.IsFaulted) { if (t.IsFaulted) { var ig = t.Exception; } return; }
                List<QBatch> list = t.Result;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        lv.BeginUpdate(); lv.Items.Clear();
                        foreach (QBatch b in list)
                        {
                            var it = new ListViewItem(new[] { b.Program, b.Date, b.Count.ToString(), L.Size(b.Size) }); it.Tag = b; lv.Items.Add(it);
                        }
                        lv.EndUpdate();
                        lblEmpty.Visible = list.Count == 0;
                        btnRestore.Enabled = btnPurge.Enabled = false;
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        QBatch Selected() { return lv.SelectedItems.Count == 0 ? null : (QBatch)lv.SelectedItems[0].Tag; }

        void SetBusy(bool b) { busy = b; UseWaitCursor = b; btnRestore.Enabled = btnPurge.Enabled = !b && lv.SelectedItems.Count > 0; btnScan.Enabled = !b; }

        void DoRestore()
        {
            QBatch b = Selected(); if (b == null || busy) return;
            SetBusy(true);
            Task.Factory.StartNew(() => Quarantine.Restore(b)).ContinueWith(t => owner.BeginInvoke((Action)delegate
            {
                SetBusy(false);
                List<string> errs = t.IsFaulted ? new List<string> { t.Exception.GetBaseException().Message } : t.Result;
                if (errs.Count == 0) { lblStatus.ForeColor = Ui.Ok; lblStatus.Text = L.Get("restoreDone"); }
                else
                {
                    lblStatus.ForeColor = Ui.Warn; lblStatus.Text = "";
                    MessageBox.Show(owner, L.Get("restoreErrors") + "\r\n - " + string.Join("\r\n - ", errs.Take(10).ToArray()), L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                RefreshList(); if (afterChange != null) afterChange();
            }));
        }

        void DoPurge()
        {
            QBatch b = Selected(); if (b == null || busy) return;
            if (MessageBox.Show(owner, string.Format(L.Get("purgeConfirm"), b.Program, L.Size(b.Size)), L.Get("title"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            SetBusy(true);
            long size = b.Size;
            Task.Factory.StartNew(() => Quarantine.Purge(b)).ContinueWith(t => owner.BeginInvoke((Action)delegate
            {
                SetBusy(false);
                List<string> errs = t.IsFaulted ? new List<string> { t.Exception.GetBaseException().Message } : t.Result;
                lblStatus.ForeColor = errs.Count == 0 ? Ui.Ok : Ui.Warn;
                lblStatus.Text = string.Format(L.Get("purgeDone"), L.Size(errs.Count == 0 ? size : 0));
                if (errs.Count > 0) MessageBox.Show(owner, string.Join("\r\n", errs.Take(10).ToArray()), L.Get("title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                RefreshList(); if (afterChange != null) afterChange();
            }));
        }

        // Recherche des restes d'un programme déjà désinstallé (à partir de son nom).
        void ManualScan()
        {
            if (busy) return;
            string name;
            using (var dlg = new PromptForm(L.Get("askName")))
            {
                if (dlg.ShowDialog(owner) != DialogResult.OK || dlg.Value.Length < 3) return;
                name = dlg.Value;
            }
            SetBusy(true);
            lblStatus.ForeColor = Ui.Muted; lblStatus.Text = string.Format(L.Get("scanningLeft"), name);
            List<Prog> snapshot = new List<Prog>(getAll());
            Task.Factory.StartNew(() =>
            {
                AppProfile prof = AppProfile.FromName(name, "", snapshot);
                if (LeftoverScanner.StillInstalled(prof, snapshot)) return null;
                return LeftoverScanner.Scan(prof, CancellationToken.None);
            }).ContinueWith(t => owner.BeginInvoke((Action)delegate
            {
                SetBusy(false);
                if (t.IsFaulted) { lblStatus.Text = string.Format(L.Get("error"), t.Exception.GetBaseException().Message); return; }
                if (t.Result == null) { lblStatus.ForeColor = Ui.Warn; lblStatus.Text = string.Format(L.Get("stillInstalled"), name); return; }
                if (t.Result.Count == 0) { lblStatus.ForeColor = Ui.Ok; lblStatus.Text = string.Format(L.Get("noLeftovers"), name); return; }
                lblStatus.Text = "";
                using (var f = new ResiduesForm(name, t.Result)) f.ShowDialog(owner);
                RefreshList(); if (afterChange != null) afterChange();
            }));
        }
    }
}
