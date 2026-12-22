// Exile - les 4 thèmes : Système, Clair, Sombre, Vice City. Compatible C# 5.
// Palettes et méthode reprises de Wander (MIT, même auteur) : src/Wander/Views/Skin.cs. Aucune couleur n'est écrite en dur
// dans une page : tout passe par les ressources "T...Brush", remplacées d'un coup quand le thème change (rien à redémarrer).
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace Exile
{
    class Palette
    {
        public string Name;
        public bool Dark;
        public Color Bg, Panel, Raised, Hover, Line, LineStrong, Text, Muted, Faint, Accent, OnAccent, Danger, Warn, Ok, Thumb, Accent2;
        public Color? Select;

        public Palette(string name, bool dark, string colors)
        {
            Name = name; Dark = dark;
            string[] c = colors.Split(' ');
            Func<int, Color> at = i => (Color)ColorConverter.ConvertFromString("#" + c[i]);
            Bg = at(0); Panel = at(1); Raised = at(2); Hover = at(3); Line = at(4); LineStrong = at(5); Text = at(6); Muted = at(7);
            Faint = at(8); Accent = at(9); OnAccent = at(10); Danger = at(11); Warn = at(12); Ok = at(13); Thumb = at(14); Accent2 = at(15);
        }
    }

    static class Skin
    {
        // Le chinois traditionnel, le simplifié et le coréen dessinent certains caractères autrement : la police de la langue choisie passe avant.
        public static FontFamily Font { get { return new FontFamily("Segoe UI Variable Text, Segoe UI, " + (L.Lang == "zh-Hant" ? "Microsoft JhengHei UI, " : L.Lang == "ko" ? "Malgun Gothic, " : "") + "Microsoft YaHei UI, Malgun Gothic"); } }
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        //                                                            fond   panneau relief survol  filet  filet+  texte  gris   pâle   accent surAcc danger alerte ok     curseur accent2
        public static readonly Palette Light = new Palette("light", false, "F6F6F9 ECECF1 FFFFFF E5E5EB E0E0E7 C6C6CE 1D1D1F 66666C 8E8E96 0071E3 FFFFFF E5372E 946F00 248A3D FFFFFF 0071E3");
        public static readonly Palette Dark = new Palette("dark", true, "1C1C1E 252527 2C2C2E 3A3A3C 38383B 545458 F5F5F7 A2A2A9 77777E 0A84FF FFFFFF FF453A FFD60A 30D158 636366 0A84FF");
        // Vice City : le bleu et le rose du logo de GTA VI. Clair et plat : fenêtre bleu pâle, cartes blanches, rail bleu, sélection rose.
        public static readonly Palette Vice = new Palette("vice", false, "E4EBFF D3DEFC FFFFFF D9E3FF C3D1F5 97ACE6 101B45 45558F 7A89BA 395FCE FFFFFF C23A2E A86200 1E8A6E 395FCE FF8395") { Select = Color.FromArgb(66, 0xFF, 0x83, 0x95) };

        public static Palette Current = Dark;
        public static event Action Applied;
        public static void ForgetHandlers() { Applied = null; }

        static Color Hex(string c) { return (Color)ColorConverter.ConvertFromString("#" + c); }
        static Color A(Color c, byte alpha) { return Color.FromArgb(alpha, c.R, c.G, c.B); }
        public static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static bool SystemIsDark()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return true; }
        }

        public static Palette For(string theme)
        {
            switch (theme)
            {
                case "vice": return Vice;
                case "light": return Light;
                case "dark": return Dark;
                default: return SystemIsDark() ? Dark : Light;
            }
        }

        // À appeler une fois, avant toute fenêtre : charge les styles (Skin.xaml est embarqué dans l'exe).
        public static void Load()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Skin.xaml"))
                Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
            Apply(For(Settings.Theme));
            SystemEvents.UserPreferenceChanged += delegate   // thème "Système" : suit Windows en direct
            {
                if (Settings.Theme == "system" && Application.Current != null)
                    Application.Current.Dispatcher.BeginInvoke(new Action(delegate { Palette p = For("system"); if (Settings.Theme == "system" && p != Current) Apply(p); }));
            };
        }

        public static void Apply(Palette p)
        {
            bool dark = p.Dark;
            Current = p;
            ResourceDictionary res = Application.Current.Resources;
            Action<string, Color> set = (key, c) => { res[key + "Brush"] = Freeze(c); res[key + "Color"] = c; };
            set("TBg", p.Bg); set("TPanel", p.Panel); set("TRaised", p.Raised); set("THover", p.Hover);
            set("TLine", p.Line); set("TLineStrong", p.LineStrong);
            set("TText", p.Text); set("TMuted", p.Muted); set("TFaint", p.Faint);
            set("TAccent", p.Accent); set("TOnAccent", p.OnAccent); set("TAccent2", p.Accent2);
            // Texte blanc sur un bouton plein, ou texte coloré sur une carte : il faut un contraste d'au moins 4,5. Les teintes vives du thème
            // sombre n'y suffisent pas, d'où ces variantes plus foncées (fonds) ou plus claires (textes).
            bool vice = p == Vice;
            set("TFill", dark ? Hex("0868D2") : p.Accent); set("TDangerFill", vice ? p.Danger : Hex("D32F26"));
            set("TLink", dark ? Hex("6CB4FF") : vice ? p.Accent : Hex("0060C2"));
            set("TBadge", p.Hover); set("TBadgeText", p.Text); set("TNew", dark ? Hex("0868D2") : p.Accent); set("TNewText", p.OnAccent);
            set("TDanger", dark ? Hex("FF6961") : vice ? p.Danger : Hex("D32F26")); set("TWarn", p.Warn); set("TOk", p.Ok); set("TThumb", p.Thumb);
            var grad = new LinearGradientBrush(p.Accent, p.Accent2, 0);
            grad.Freeze();
            res["TAccentGradBrush"] = grad;
            set("TSelect", p.Select ?? A(p.Accent, dark ? (byte)46 : (byte)26));
            set("TSection", A(p.Accent, dark ? (byte)26 : (byte)16));
            set("TOverlay", A(p.Text, dark ? (byte)14 : (byte)9));
            set("TWarnSoft", A(p.Warn, 40)); set("TOkSoft", A(p.Ok, 40)); set("TDangerSoft", A(p.Danger, 30));
            set("TSmoke", A(Colors.Black, dark ? (byte)160 : (byte)90));
            set("TSelection", p.Select != null ? A(p.Accent2, 110) : A(p.Accent, 120));
            set("TBandFg", p.Muted); set("TBandHoverBg", A(p.Accent, dark ? (byte)46 : (byte)26)); set("TBandHoverFg", p.Accent);
            set("TThumbFg", p == Vice ? Colors.White : p.Text);
            res["TFont"] = Font;
            res["TIcons"] = Icons;
            Action h = Applied;
            if (h != null) h();
        }

        // Vice City met le bleu sur le rail lui-même : texte blanc et sélection rose, seulement à l'intérieur du rail.
        public static ResourceDictionary RailResources()
        {
            var d = new ResourceDictionary();
            if (Current != Vice) return d;
            Action<string, Color> set = (key, c) => { d[key + "Brush"] = Freeze(c); d[key + "Color"] = c; };
            Color w = Colors.White;
            set("TText", w); set("TMuted", A(w, 230)); set("TFaint", A(w, 180)); set("TSelect", Vice.Accent2); set("TOverlay", A(w, 40));
            set("TLine", A(w, 60)); set("TLineStrong", A(w, 90)); set("TAccent", Vice.Text); set("THover", A(w, 60));
            set("TWarn", Vice.Accent2); set("TOnAccent", Vice.Text); set("TLink", Vice.Text); set("TBadge", w); set("TBadgeText", Vice.Text); set("TNew", Vice.Accent2); set("TNewText", Vice.Text);
            return d;
        }

        // Champs posés dans une carte blanche : ils prennent le ton de la fenêtre et paraissent creusés, au lieu d'une boîte de plus.
        public static ResourceDictionary FieldResources()
        {
            var d = new ResourceDictionary();
            Action<string, Color> set = (key, c) => { d[key + "Brush"] = Freeze(c); d[key + "Color"] = c; };
            set("TRaised", Current.Bg); set("TLine", Colors.Transparent);
            return d;
        }
    }
}
