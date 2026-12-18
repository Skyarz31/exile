// SZ Uninstaller - logos des programmes. Compatible C# 5.
//
// POURQUOI cette chaîne de recherche : le registre ne contient un logo (DisplayIcon) que pour une
// partie des programmes. Les paquets MSI (Epic, Elgato...), les installeurs Squirrel (Discord...) et
// beaucoup d'autres n'en déclarent aucun. On essaie donc, dans l'ordre, toutes les sources que Windows
// lui-même utilise pour retrouver une icône, et on ne tombe sur la pastille de lettre qu'en dernier recours.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

namespace SZ
{
    // ---------------------------------------------------------------- où chercher un logo
    static class IconResolver
    {
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        static extern uint MsiGetProductInfoW(string product, string property, StringBuilder value, ref uint len);

        static readonly string[] BadExeWords = { "unins", "uninstall", "setup", "update", "updater", "crash", "helper", "install", "redist", "vcredist", "dotnet", "bootstrap" };

        static KeyValuePair<string, int> KV(string path, int index) { return new KeyValuePair<string, int>(path, index); }

        // Normalise un nom : lettres/chiffres en minuscules ("Elgato Stream Deck" -> "elgatostreamdeck").
        public static string Norm(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        // ---- MSI : Windows Installer garde lui-même l'icône du produit (propriété "ProductIcon").
        static string MsiInfo(string guid, string prop)
        {
            try
            {
                uint len = 1024;
                var sb = new StringBuilder((int)len);
                uint rc = MsiGetProductInfoW(guid, prop, sb, ref len);
                if (rc == 234)   // ERROR_MORE_DATA
                {
                    len++; sb = new StringBuilder((int)len);
                    rc = MsiGetProductInfoW(guid, prop, sb, ref len);
                }
                return rc == 0 ? sb.ToString() : "";
            }
            catch { return ""; }
        }

        public static string MsiLocation(Prog p)
        {
            string code = ProductCode(p);
            return code.Length == 0 ? "" : MsiInfo(code, "InstallLocation").Trim();
        }

        static string ProductCode(Prog p)
        {
            Match m = Regex.Match(p.Uninstall + " " + p.KeyName, @"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}");
            return m.Success ? m.Value : "";
        }

        // ---- Raccourcis du menu Démarrer (presque toute application en a un)
        static Dictionary<string, string> startMenu;
        static readonly object startLock = new object();

        static Dictionary<string, string> StartMenu()
        {
            lock (startLock)
            {
                if (startMenu != null) return startMenu;
                var d = new Dictionary<string, string>();
                string[] roots = {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs") };
                string[] skip = { "uninstall", "désinstall", "desinstall", "readme", "manual", "help", "documentation", "website", "licen", "support", "release", "notes" };
                foreach (string root in roots)
                {
                    try
                    {
                        foreach (string f in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                        {
                            string name = Path.GetFileNameWithoutExtension(f);
                            string low = name.ToLowerInvariant();
                            if (skip.Any(s => low.Contains(s))) continue;
                            string n = Norm(name);
                            if (n.Length >= 3 && !d.ContainsKey(n)) d[n] = f;
                        }
                    }
                    catch { }
                }
                startMenu = d;
                return d;
            }
        }

        static string FindShortcut(string progName)
        {
            string key = Norm(progName);
            if (key.Length < 3) return null;
            var d = StartMenu();
            string v;
            if (d.TryGetValue(key, out v)) return v;
            string best = null; int bestLen = 0;
            foreach (var kv in d)
            {
                int n = kv.Key.Length;
                if (n < 5) continue;
                // "Stream Deck" est contenu dans "Elgato Stream Deck" (ou l'inverse)
                if ((key.Contains(kv.Key) || kv.Key.Contains(key)) && n > bestLen) { best = kv.Value; bestLen = n; }
            }
            return best;
        }

        // ---- App Paths : le registre associe chaque exécutable déclaré à son chemin complet
        static Dictionary<string, string> appPaths;
        static readonly object appLock = new object();

        static Dictionary<string, string> AppPaths()
        {
            lock (appLock)
            {
                if (appPaths != null) return appPaths;
                var d = new Dictionary<string, string>();
                foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                    foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    {
                        try
                        {
                            using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, view))
                            using (RegistryKey root = bk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
                            {
                                if (root == null) continue;
                                foreach (string name in root.GetSubKeyNames())
                                    using (RegistryKey k = root.OpenSubKey(name))
                                    {
                                        object v = k == null ? null : k.GetValue("");
                                        if (v == null) continue;
                                        string path = Convert.ToString(v).Trim().Trim('"');
                                        string n = Norm(Path.GetFileNameWithoutExtension(name));
                                        if (n.Length >= 4 && path.Length > 0 && !d.ContainsKey(n)) d[n] = path;
                                    }
                            }
                        }
                        catch { }
                    }
                appPaths = d;
                return d;
            }
        }

        static string FindAppPath(string progName)
        {
            string key = Norm(progName);
            string best = null; int bestLen = 0;
            foreach (var kv in AppPaths())
                if (key.StartsWith(kv.Key, StringComparison.Ordinal) && kv.Key.Length > bestLen) { best = kv.Value; bestLen = kv.Key.Length; }
            return best;
        }

        // ---- Exécutables dans les dossiers connus du programme (profondeur 2, dossiers "app-x.y.z" inclus)
        static bool GoodExe(string n)
        {
            return n.Length >= 3 && !BadExeWords.Any(w => n.Contains(w));
        }

        static IEnumerable<string> FindExes(Prog p, string extraLocation)
        {
            var dirs = new List<string>();
            if (!string.IsNullOrEmpty(p.Location)) dirs.Add(p.Location);
            if (!string.IsNullOrEmpty(extraLocation)) dirs.Add(extraLocation);
            string up; int idx;
            Programs.ParseIcon("", p.Uninstall, out up, out idx);
            try { if (!string.IsNullOrEmpty(up)) dirs.Add(Path.GetDirectoryName(up)); } catch { }
            try { if (!string.IsNullOrEmpty(p.IconPath)) dirs.Add(Path.GetDirectoryName(p.IconPath)); } catch { }

            string key = Norm(p.Name);
            var named = new List<KeyValuePair<int, string>>();
            string largest = null; long largestSize = 0;
            foreach (string dir in dirs.Where(d => !string.IsNullOrEmpty(d) && !Programs.IsBroadDir(d)).Distinct())
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    var exes = new List<string>(Directory.GetFiles(dir, "*.exe"));
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        try { exes.AddRange(Directory.GetFiles(sub, "*.exe")); } catch { }
                        try { foreach (string sub2 in Directory.GetDirectories(sub, "app-*")) exes.AddRange(Directory.GetFiles(sub2, "*.exe")); } catch { }
                    }
                    foreach (string f in exes)
                    {
                        string n = Norm(Path.GetFileNameWithoutExtension(f));
                        if (!GoodExe(n)) continue;
                        if (n.Length >= 4 && (key.StartsWith(n, StringComparison.Ordinal) || n.StartsWith(key, StringComparison.Ordinal)))
                            named.Add(new KeyValuePair<int, string>(n.Length, f));
                        try { long len = new FileInfo(f).Length; if (len > largestSize) { largestSize = len; largest = f; } } catch { }
                    }
                }
                catch { }
            }
            foreach (var kv in named.OrderByDescending(x => x.Key).Take(3)) yield return kv.Value;
            if (largest != null) yield return largest;   // dernier espoir : le plus gros exécutable du dossier du programme
        }

        // Toutes les sources possibles, de la plus fiable à la moins fiable (évaluées paresseusement).
        public static IEnumerable<KeyValuePair<string, int>> Candidates(Prog p)
        {
            if (!string.IsNullOrEmpty(p.IconPath)) yield return KV(p.IconPath, p.IconIndex);   // 1. DisplayIcon

            string msiLocation = "";
            string code = ProductCode(p);
            if (code.Length > 0)                                                              // 2. icône du paquet MSI
            {
                string icon = MsiInfo(code, "ProductIcon").Trim().Trim('"');
                if (icon.Length > 0) yield return KV(icon, 0);
                msiLocation = MsiInfo(code, "InstallLocation");
            }

            string lnk = FindShortcut(p.Name);                                                // 3. menu Démarrer
            if (lnk != null) yield return KV(lnk, 0);

            string ap = FindAppPath(p.Name);                                                  // 4. App Paths
            if (ap != null) yield return KV(ap, 0);

            foreach (string f in FindExes(p, msiLocation)) yield return KV(f, 0);             // 5. exécutable du dossier

            string uexe; int ui;                                                              // 6. exe du désinstalleur
            Programs.ParseIcon("", p.Uninstall, out uexe, out ui);
            if (!string.IsNullOrEmpty(uexe)) yield return KV(uexe, 0);
        }
    }

    // ---------------------------------------------------------------- chargement + dessin
    static class ProgIcons
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon; public int iIcon; public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO fi, uint size, uint flags);

        // Appelé (depuis un thread de fond) quand un logo vient d'être chargé : l'interface se redessine.
        public static event Action Changed;

        static Bitmap FromHandle(IntPtr h)
        {
            try { using (Icon ic = Icon.FromHandle(h)) return ic.ToBitmap(); }
            finally { DestroyIcon(h); }
        }

        // Image d'un fichier : .ico, .exe/.dll (ressource d'icône) ou raccourci .lnk (icône résolue par l'Explorateur).
        static Bitmap BitmapFromFile(string path, int index)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".ico") using (var ic = new Icon(path, 32, 32)) return ic.ToBitmap();
                if (ext == ".lnk")
                {
                    var fi = new SHFILEINFO();
                    SHGetFileInfo(path, 0, ref fi, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), 0x100);   // SHGFI_ICON (grande)
                    return fi.hIcon == IntPtr.Zero ? null : FromHandle(fi.hIcon);
                }
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var large = new IntPtr[1]; var small = new IntPtr[1];
                    uint n = ExtractIconEx(path, attempt == 0 ? index : 0, large, small, 1);
                    if (n >= 1 && (large[0] != IntPtr.Zero || small[0] != IntPtr.Zero))
                    {
                        IntPtr keep = large[0] != IntPtr.Zero ? large[0] : small[0];
                        IntPtr drop = large[0] != IntPtr.Zero ? small[0] : IntPtr.Zero;
                        if (drop != IntPtr.Zero) DestroyIcon(drop);
                        return FromHandle(keep);
                    }
                    if (index == 0) break;   // inutile de réessayer avec le même index
                }
            }
            catch { }
            return null;
        }

        // ---- Applis du Store : le logo est référencé dans AppxManifest.xml (plusieurs variantes de taille).
        static Bitmap LoadStoreLogo(Prog p)
        {
            try
            {
                if (string.IsNullOrEmpty(p.Location) || !Directory.Exists(p.Location)) return null;
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(Path.Combine(p.Location, "AppxManifest.xml"));
                string rel = null;
                XmlNode ve = doc.SelectSingleNode("//*[local-name()='VisualElements']");
                if (ve != null)
                    foreach (string a in new[] { "Square44x44Logo", "Square150x150Logo", "Logo" })
                    {
                        XmlAttribute at = ve.Attributes[a];
                        if (at != null && at.Value.Length > 0) { rel = at.Value; break; }
                    }
                if (rel == null)
                {
                    XmlNode lg = doc.SelectSingleNode("//*[local-name()='Properties']/*[local-name()='Logo']");
                    if (lg != null) rel = lg.InnerText;
                }
                if (string.IsNullOrEmpty(rel)) return null;
                string full = Path.Combine(p.Location, rel.Replace('/', '\\'));
                string folder = Path.GetDirectoryName(full);
                if (!Directory.Exists(folder)) return null;
                string stem = Path.GetFileNameWithoutExtension(full), ext = Path.GetExtension(full);
                string best = null; int bestScore = int.MinValue;
                foreach (string f in Directory.GetFiles(folder, stem + "*" + ext))
                {
                    string n = Path.GetFileName(f).ToLowerInvariant();
                    int s = 0;
                    if (n.Contains("contrast") || n.Contains("lightunplated")) s -= 200;
                    if (n.Contains("targetsize-48")) s += 100; else if (n.Contains("targetsize-44") || n.Contains("targetsize-64")) s += 90;
                    else if (n.Contains("targetsize-32") || n.Contains("targetsize-256")) s += 80;
                    else if (n.Contains("scale-200")) s += 85; else if (n.Contains("scale-100")) s += 70; else if (n.Contains("scale-400")) s += 60;
                    if (n.Contains("altform-unplated")) s += 10;
                    if (s > bestScore) { bestScore = s; best = f; }
                }
                if (best == null) return null;
                using (var img = Image.FromFile(best)) return new Bitmap(img);   // copie : libère le fichier
            }
            catch { return null; }
        }

        static Bitmap Load(Prog p)
        {
            if (p.IsStore)
            {
                Bitmap b = LoadStoreLogo(p);
                if (b != null) return b;
            }
            foreach (var c in IconResolver.Candidates(p))
            {
                Bitmap b = BitmapFromFile(c.Key, c.Value);
                if (b != null) return b;
            }
            return null;
        }

        // Charge le logo en arrière-plan (jamais sur le thread d'interface : certaines recherches parcourent des dossiers).
        static void Request(Prog p)
        {
            lock (p)
            {
                if (p.IconTried || p.IconQueued) return;
                p.IconQueued = true;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                Bitmap b = null;
                try { b = Load(p); } catch { }
                lock (p) { p.IconImage = b; p.IconTried = true; p.IconQueued = false; }
                Action h = Changed;
                if (h != null) h();
            });
        }

        // ---- Icônes dessinées : roue crantée (composants système), logo Microsoft, pastille de repli.
        static void DrawGear(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            float ro = r.Width / 2f, ri = ro * 0.74f, hole = ro * 0.32f;
            var pts = new List<PointF>();
            double[] da = { -0.24, -0.14, 0.14, 0.24 };
            float[] rr = { ri, ro, ro, ri };
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI * 2 / 8;
                for (int k = 0; k < 4; k++)
                    pts.Add(new PointF(cx + (float)(rr[k] * Math.Cos(a + da[k])), cy + (float)(rr[k] * Math.Sin(a + da[k]))));
            }
            using (var path = new GraphicsPath(FillMode.Alternate))
            using (var br = new SolidBrush(Color.FromArgb(170, 178, 196)))
            {
                path.AddPolygon(pts.ToArray());
                path.AddEllipse(cx - hole, cy - hole, hole * 2, hole * 2);   // trou central
                g.FillPath(br, path);
            }
        }

        static void DrawMicrosoft(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.None;
            int gap = Math.Max(1, r.Width / 10);
            int s = (r.Width - gap) / 2;
            Color[] cols = { Color.FromArgb(242, 80, 34), Color.FromArgb(127, 186, 0), Color.FromArgb(0, 164, 239), Color.FromArgb(255, 185, 0) };
            for (int i = 0; i < 4; i++)
                using (var br = new SolidBrush(cols[i]))
                    g.FillRectangle(br, r.X + (i % 2) * (s + gap), r.Y + (i / 2) * (s + gap), s, s);
        }

        static readonly Font LetterFont = new Font("Segoe UI Semibold", 8.5f);

        static Color ColorFromHue(int hue)
        {
            double h = hue / 60.0, s = 0.45, v = 0.62;
            int i = (int)Math.Floor(h) % 6; double f = h - Math.Floor(h);
            double pp = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            double r, gg, b;
            switch (i) { case 0: r = v; gg = t; b = pp; break; case 1: r = q; gg = v; b = pp; break; case 2: r = pp; gg = v; b = t; break;
                         case 3: r = pp; gg = q; b = v; break; case 4: r = t; gg = pp; b = v; break; default: r = v; gg = pp; b = q; break; }
            return Color.FromArgb((int)(r * 255), (int)(gg * 255), (int)(b * 255));
        }

        static void DrawTile(Graphics g, Prog p, Rectangle r)
        {
            int h = 0;
            foreach (char c in p.Name) h = unchecked(h * 31 + c);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.FillRound(g, r, Ui.S(5), ColorFromHue(Math.Abs(h) % 360));
            string letter = p.Name.Length > 0 ? char.ToUpperInvariant(p.Name[0]).ToString() : "?";
            TextRenderer.DrawText(g, letter, LetterFont, r, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        public static void Draw(Graphics g, Prog p, Rectangle r)
        {
            if (p.IsSystem) { DrawGear(g, r); return; }
            Request(p);   // sans effet si déjà chargé / en cours
            Bitmap img;
            bool tried;
            lock (p) { img = p.IconImage; tried = p.IconTried; }
            if (img != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, r);
                return;
            }
            // Pas (encore) de logo : Microsoft => logo Microsoft ; sinon pastille. Pendant le chargement, pastille neutre.
            if (tried && p.Publisher.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0) { DrawMicrosoft(g, r); return; }
            DrawTile(g, p, r);
        }
    }
}
