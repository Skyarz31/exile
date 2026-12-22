// Exile - logos des programmes. Compatible C# 5.
//
// POURQUOI cette chaîne de recherche : le registre ne contient un logo (DisplayIcon) que pour une
// partie des programmes. Les paquets MSI (Epic, Elgato...), les installeurs Squirrel (Discord...) et
// beaucoup d'autres n'en déclarent aucun. On essaie donc, dans l'ordre, toutes les sources que Windows
// lui-même utilise pour retrouver une icône, et on ne tombe sur la pastille de lettre qu'en dernier recours.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using Microsoft.Win32;

namespace Exile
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

        // Après une installation ou une désinstallation, les raccourcis ont changé.
        public static void Reset() { lock (startLock) startMenu = null; lock (appLock) appPaths = null; }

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
            if (!string.IsNullOrEmpty(p.Folder)) dirs.Add(p.Folder);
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
            // un .ico posé à la racine du programme est presque toujours son logo
            foreach (string dir in dirs.Where(d => !string.IsNullOrEmpty(d) && !Programs.IsBroadDir(d)).Distinct())
            {
                string ico = null;
                try { ico = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.ico").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault() : null; } catch { }
                if (ico != null) yield return ico;
            }
            if (largest != null) yield return largest;   // dernier espoir : le plus gros exécutable du dossier du programme
        }

        // Toutes les sources possibles, de la plus fiable à la moins fiable (évaluées paresseusement).
        public static IEnumerable<KeyValuePair<string, int>> Candidates(Prog p)
        {
            // Une icône prise dans "unins000.exe" est celle de l'outil d'installation, la même pour tous : gardée pour la fin.
            string iconFile = "";
            try { iconFile = Path.GetFileName(p.IconPath ?? ""); } catch { }
            bool generic = Regex.IsMatch(iconFile, @"^(unins\w*|uninst\w*|setup)\.exe$", RegexOptions.IgnoreCase);
            if (iconFile.Length > 0 && !generic) yield return KV(p.IconPath, p.IconIndex);   // 1. DisplayIcon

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

            if (generic) yield return KV(p.IconPath, p.IconIndex);
            string uexe; int ui;                                                              // 6. exe du désinstalleur
            Programs.ParseIcon("", p.Uninstall, out uexe, out ui);
            if (!string.IsNullOrEmpty(uexe)) yield return KV(uexe, 0);
        }
    }

    // ---------------------------------------------------------------- chargement + dessin
    static class ProgIcons
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrivateExtractIconsW")]
        static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, IntPtr ids, uint count, uint flags);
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

        static ImageSource FromHandle(IntPtr h)
        {
            try
            {
                BitmapSource b = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                b.Freeze();   // figée : utilisable depuis n'importe quel thread
                return b;
            }
            finally { DestroyIcon(h); }
        }

        // Image d'un fichier : .ico, .exe/.dll (ressource d'icône) ou tout autre fichier (icône donnée par l'Explorateur).
        public static ImageSource FromFile(string path, int index)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".ico" || ext == ".exe" || ext == ".dll" || ext == ".icl" || ext == ".cpl")
                {
                    foreach (int i in index == 0 ? new[] { 0 } : new[] { index, 0 })
                    {
                        var h = new IntPtr[1];
                        uint n = PrivateExtractIcons(path, i, 48, 48, h, IntPtr.Zero, 1, 0);   // 48 px : net même à 150 %
                        if (n >= 1 && n != 0xFFFFFFFF && h[0] != IntPtr.Zero) return FromHandle(h[0]);
                    }
                    return null;
                }
                return Shell(path);
            }
            catch { return null; }
        }

        public static ImageSource Shell(string path)
        {
            var fi = new SHFILEINFO();
            SHGetFileInfo(path, 0, ref fi, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), 0x100);   // SHGFI_ICON (grande)
            return fi.hIcon == IntPtr.Zero ? null : FromHandle(fi.hIcon);
        }

        // ---- Applis du Store : le logo est référencé dans AppxManifest.xml (plusieurs variantes de taille).
        static ImageSource LoadStoreLogo(Prog p)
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
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;   // tout charger maintenant : le fichier n'est pas verrouillé
                img.DecodePixelWidth = 64;
                img.UriSource = new Uri(best);
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch { return null; }
        }

        static ImageSource Load(Prog p)
        {
            if (p.IsSystem) return Gear();
            if (p.IsStore)
            {
                ImageSource b = LoadStoreLogo(p);
                if (b != null) return b;
            }
            foreach (var c in IconResolver.Candidates(p))
            {
                ImageSource b = FromFile(c.Key, c.Value);
                if (b != null) return b;
            }
            // Pas de logo : Microsoft => logo Microsoft ; sinon une pastille colorée avec l'initiale.
            return p.Publisher.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0 ? MicrosoftLogo() : Letter(p.Name);
        }

        // Charge le logo en arrière-plan (jamais sur le thread d'interface : certaines recherches parcourent des dossiers).
        public static void Request(Prog p, Action done)
        {
            lock (p)
            {
                if (p.Icon != null || p.IconQueued) return;
                p.IconQueued = true;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                ImageSource b = null;
                try { b = Load(p); } catch { }
                if (b == null) b = Letter(p.Name);
                lock (p) { p.Icon = b; p.IconQueued = false; }
                done();
            });
        }

        // ---- Icônes dessinées (vectorielles, donc nettes à toutes les tailles)
        static ImageSource Image(Drawing d) { var i = new DrawingImage(d); i.Freeze(); return i; }
        static Brush Rgb(byte r, byte g, byte b) { return new SolidColorBrush(Color.FromRgb(r, g, b)); }

        static ImageSource gear, ms;
        static ImageSource Gear()
        {
            if (gear != null) return gear;
            var fig = new PathFigure { IsClosed = true };
            double[] da = { -0.24, -0.14, 0.14, 0.24 }, rr = { 0.74, 1, 1, 0.74 };
            for (int i = 0; i < 8; i++)
                for (int k = 0; k < 4; k++)
                {
                    double t = i * Math.PI / 4 + da[k];
                    var pt = new Point(12 + 11 * rr[k] * Math.Cos(t), 12 + 11 * rr[k] * Math.Sin(t));
                    if (i == 0 && k == 0) fig.StartPoint = pt; else fig.Segments.Add(new LineSegment(pt, true));
                }
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            g.Children.Add(new PathGeometry(new[] { fig }));
            g.Children.Add(new EllipseGeometry(new Point(12, 12), 3.6, 3.6));   // trou central
            return gear = Image(new GeometryDrawing(Rgb(142, 150, 170), null, g));
        }

        static ImageSource MicrosoftLogo()
        {
            if (ms != null) return ms;
            var d = new DrawingGroup();
            Brush[] cols = { Rgb(242, 80, 34), Rgb(127, 186, 0), Rgb(0, 164, 239), Rgb(255, 185, 0) };
            for (int i = 0; i < 4; i++) d.Children.Add(new GeometryDrawing(cols[i], null, new RectangleGeometry(new Rect(1 + (i % 2) * 11.5, 1 + (i / 2) * 11.5, 10.5, 10.5))));
            return ms = Image(d);
        }

        public static ImageSource Letter(string name)
        {
            int h = 0;
            foreach (char c in name) h = unchecked(h * 31 + c);
            byte[][] tones = { new byte[]{57,95,206}, new byte[]{196,92,120}, new byte[]{46,138,110}, new byte[]{176,112,40}, new byte[]{124,92,190}, new byte[]{40,132,160}, new byte[]{190,84,70}, new byte[]{96,110,140} };
            byte[] t = tones[(h & 0x7fffffff) % tones.Length];
            char first = name.FirstOrDefault(char.IsLetterOrDigit);
            var text = new FormattedText(first == 0 ? "?" : char.ToUpperInvariant(first).ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 14, Brushes.White, 1.0);
            var d = new DrawingGroup();
            d.Children.Add(new GeometryDrawing(Rgb(t[0], t[1], t[2]), null, new RectangleGeometry(new Rect(0, 0, 24, 24), 6, 6)));
            d.Children.Add(new GeometryDrawing(Brushes.White, null, text.BuildGeometry(new Point(12 - text.Width / 2, 12 - text.Height / 2))));
            return Image(d);
        }
    }
}
