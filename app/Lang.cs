// Exile - langue et réglages. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Exile
{
    static class L
    {
        public static string Lang = "en";      // langue effective : un des codes de Languages

        // Code, puis nom écrit dans sa propre langue. L'ordre est celui du menu.
        public static readonly string[] Languages = { "fr", "Français", "en", "English", "es", "Español", "pt-BR", "Português (Brasil)", "de", "Deutsch", "it", "Italiano",
            "ru", "Русский", "pl", "Polski", "tr", "Türkçe", "ko", "한국어", "zh-Hans", "简体中文", "zh-Hant", "繁體中文" };
        public static string NameOf(string code) { int i = Array.IndexOf(Languages, code); return i >= 0 && i % 2 == 0 ? Languages[i + 1] : code; }

        // L'anglais et le français sont dans le code, côte à côte. Les autres langues sont des fichiers embarqués (lang\<code>.txt) :
        // "texte anglais<TAB>traduction". Un texte qui manque reste en anglais.
        static Dictionary<string, string> words = new Dictionary<string, string>();
        internal static Dictionary<string, string> Read(string code)
        {
            var d = new Dictionary<string, string>();
            using (Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Lang." + code + ".txt"))
                if (s != null) using (var r = new StreamReader(s, Encoding.UTF8))
                    for (string line; (line = r.ReadLine()) != null;)
                    {
                        int tab = line.IndexOf('\t');
                        if (tab > 0 && tab < line.Length - 1) d[line.Substring(0, tab).Replace("\\n", "\n")] = line.Substring(tab + 1).Replace("\\n", "\n");
                    }
            return d;
        }
        static string Word(string en) { string v; return words.TryGetValue(en, out v) ? v : en; }
        internal static IEnumerable<string[]> EngineTexts { get { return Keys.Values; } }   // tests

        // Textes du moteur, désignés par une clé (les restes gardent la clé : ils se retraduisent si la langue change).
        static readonly Dictionary<string, string[]> Keys = new Dictionary<string, string[]>
        {
            {"srcMachine", new[]{"For every account", "Pour tous les comptes"}},
            {"srcMachine32", new[]{"For every account", "Pour tous les comptes"}},
            {"srcUser", new[]{"For this account only", "Pour ce compte seulement"}},
            {"srcStore", new[]{"Microsoft Store", "Microsoft Store"}},
            {"cSafe", new[]{"Safe", "Sûr"}},
            {"cProbable", new[]{"Probable", "Probable"}},
            {"cDoubtful", new[]{"Doubtful", "Douteux"}},
            {"kFolder", new[]{"Folder", "Dossier"}},
            {"kFile", new[]{"File", "Fichier"}},
            {"kShortcut", new[]{"Shortcut", "Raccourci"}},
            {"kRegKey", new[]{"Registry key", "Clé de registre"}},
            {"kRegValue", new[]{"Registry value", "Valeur de registre"}},
            {"kService", new[]{"Service", "Service"}},
            {"kTask", new[]{"Scheduled task", "Tâche planifiée"}},
            {"rInstallDir", new[]{"Install folder still present", "Dossier d'installation toujours présent"}},
            {"rExactName", new[]{"Name matches the program", "Nom identique au programme"}},
            {"rContainsName", new[]{"Name contains the program name", "Le nom contient celui du programme"}},
            {"rFuzzyName", new[]{"Name looks similar", "Nom ressemblant"}},
            {"rUserData", new[]{"Your data (saves, documents)", "Tes données (sauvegardes, documents)"}},
            {"rEmptyPublisher", new[]{"Empty publisher folder/key", "Dossier/clé d'éditeur vide"}},
            {"rPackageData", new[]{"Store app data", "Données de l'appli du Store"}},
            {"rStartFolder", new[]{"Start menu folder", "Dossier du menu Démarrer"}},
            {"rShortcutName", new[]{"Shortcut named after the program", "Raccourci au nom du programme"}},
            {"rShortcutTarget", new[]{"Shortcut points into the install folder", "Raccourci vers le dossier d'installation"}},
            {"rUninstallKey", new[]{"Uninstall entry left behind", "Entrée de désinstallation restante"}},
            {"rRunEntry", new[]{"Starts with Windows", "Démarre avec Windows"}},
            {"rAppPath", new[]{"App Paths entry to the install folder", "Entrée App Paths vers le dossier d'installation"}},
            {"rService", new[]{"Service runs from the install folder", "Service lancé depuis le dossier d'installation"}},
            {"rServiceName", new[]{"Service named after the program", "Service au nom du programme"}},
            {"rTask", new[]{"Task runs from the install folder", "Tâche lancée depuis le dossier d'installation"}},
            {"rTaskName", new[]{"Task named after the program", "Tâche au nom du programme"}},
            {"srcEpic", new[]{"Epic Games", "Epic Games"}},
            {"srcFolder", new[]{"Orphan folder", "Dossier orphelin"}},
            {"moveCopying", new[]{"Copying files...", "Copie des fichiers..."}},
            {"moveVerifying", new[]{"Checking the copy...", "Vérification de la copie..."}},
            {"moveCancelled", new[]{"Cancelled. The copy was removed, the original did not move.", "Annulé. La copie a été retirée, l'original n'a pas bougé."}},
            {"rGuessedDir", new[]{"Folder found by its name: check that it is the right one", "Dossier trouvé d'après son nom : vérifie que c'est le bon"}},
            {"rOddDir", new[]{"Declared as its folder, but its name is unrelated: check what is inside", "Déclaré comme son dossier, mais son nom n'a aucun rapport : vérifie ce qu'il contient"}},
            {"moveSystem", new[]{"This folder is a system or shared folder: it can't be moved safely.", "Ce dossier est un dossier système ou partagé : il ne peut pas être déplacé sans risque."}},
            {"moveAlreadyLink", new[]{"{0} is already a link (already moved). Nothing to do.", "{0} est déjà un lien (déjà déplacé). Rien à faire."}},
            {"moveInnerLink", new[]{"This folder contains links to other folders: moving it could break them. Cancelled.", "Ce dossier contient des liens vers d'autres dossiers : le déplacer pourrait les casser. Annulé."}},
            {"moveInside", new[]{"The destination can't be inside the folder being moved.", "La destination ne peut pas être à l'intérieur du dossier déplacé."}},
            {"moveExists", new[]{"The destination already exists and is not empty.", "La destination existe déjà et n'est pas vide."}},
            {"moveBadDrive", new[]{"The destination drive is not available (network drives are not supported).", "Le disque de destination n'est pas disponible (les lecteurs réseau ne sont pas pris en charge)."}},
            {"moveHoldExists", new[]{"{0} already exists (left by an earlier move). Remove it first.", "{0} existe déjà (reste d'un déplacement précédent). Supprime-le d'abord."}},
            {"moveLocked", new[]{"Could not take over the old folder: is the program running? Close it and try again. Nothing was changed.", "Impossible de prendre la main sur l'ancien dossier : le programme est-il lancé ? Ferme-le et réessaie. Rien n'a été modifié."}},
            {"moveCopyFail", new[]{"The copy failed (code {0}). Nothing was changed.", "La copie a échoué (code {0}). Rien n'a été modifié."}},
            {"moveVerify", new[]{"The copy is not identical to the original. Cancelled, nothing was changed.", "La copie n'est pas identique à l'original. Annulé, rien n'a été modifié."}},
            {"moveLinkFail", new[]{"Could not create the link ({0}). Everything was put back.", "Impossible de créer le lien ({0}). Tout a été remis en place."}},
            {"moveLeft", new[]{"Moved, but the old copy could not be deleted ({0}: {1}). You can delete it yourself.", "Déplacé, mais l'ancienne copie n'a pas pu être supprimée ({0} : {1}). Tu peux la supprimer toi-même."}},
            {"rMovedDir", new[]{"Files of a program you moved to another folder", "Fichiers d'un programme que tu avais déplacé"}},
            {"rTrace", new[]{"Created during the monitored installation", "Créé pendant l'installation surveillée"}},
        };

        public static string Get(string key)
        {
            string[] v;
            return Keys.TryGetValue(key, out v) ? T(v[0], v[1]) : key;
        }

        // Textes de l'interface : anglais et français côte à côte, là où ils sont utilisés.
        public static string T(string en, string fr) { return Lang == "fr" ? fr : Lang == "en" ? en : Word(en); }

        static readonly CultureInfo Windows = CultureInfo.CurrentUICulture, Regional = CultureInfo.CurrentCulture;
        public static CultureInfo Culture = Regional;   // format des nombres et des dates (la culture du fil d'exécution est rétablie par .NET après chaque clic)

        // La langue de l'appli qui correspond à une culture de Windows, anglais si aucune.
        internal static string Detect(CultureInfo c)
        {
            string two = c.TwoLetterISOLanguageName;
            if (two == "zh") return c.Name.IndexOf("Hant", StringComparison.OrdinalIgnoreCase) >= 0 || new[] { "-TW", "-HK", "-MO" }.Any(x => c.Name.EndsWith(x, StringComparison.OrdinalIgnoreCase)) ? "zh-Hant" : "zh-Hans";
            if (two == "pt") return "pt-BR";
            int i = Array.IndexOf(Languages, two);
            return i >= 0 && i % 2 == 0 ? two : "en";
        }

        static readonly string[] Cultures = { "fr", "fr-FR", "en", "en-US", "es", "es-ES", "pt-BR", "pt-BR", "de", "de-DE", "it", "it-IT", "ru", "ru-RU", "pl", "pl-PL", "tr", "tr-TR", "ko", "ko-KR", "zh-Hans", "zh-CN", "zh-Hant", "zh-TW" };

        // setting : "auto" (langue de Windows, anglais si l'appli ne la parle pas) ou un code de Languages.
        public static void Apply(string setting)
        {
            int at = Array.IndexOf(Languages, setting);
            Lang = at >= 0 && at % 2 == 0 ? setting : Detect(Windows);
            words = Lang == "en" || Lang == "fr" ? new Dictionary<string, string>() : Read(Lang);
            // nombres et dates suivent la langue choisie, sauf si Windows est déjà dans cette langue (on garde alors ses préférences)
            CultureInfo c = Culture = Detect(Regional) == Lang && (Lang != "en" || Regional.TwoLetterISOLanguageName == "en") ? Regional : CultureInfo.GetCultureInfo(Cultures[Array.IndexOf(Cultures, Lang) + 1]);
            Thread.CurrentThread.CurrentCulture = c;
            CultureInfo.DefaultThreadCurrentCulture = c;
        }

        public static string Size(long bytes)
        {
            if (bytes < 0) return "-" + Size(-bytes);
            string[] u = Lang == "fr" ? new[]{"o", "Ko", "Mo", "Go", "To"} : Lang == "ru" ? new[]{"Б", "КБ", "МБ", "ГБ", "ТБ"} : new[]{"B", "KB", "MB", "GB", "TB"};
            double v = bytes; int i = 0;
            while (v >= 1024 && i < 4) { v /= 1024; i++; }
            string f = i == 0 ? "0" : v >= 100 ? "0" : v >= 10 ? "0.#" : "0.##";   // 3 chiffres utiles : "146 Go", "16,1 Go", "2,62 Go"
            return v.ToString(f, Culture) + " " + u[i];
        }

        // Durée restante, volontairement arrondie : "environ 6 min".
        public static string Left(double seconds)
        {
            if (seconds < 50) return T("less than a minute left", "moins d'une minute");
            double m = Math.Ceiling(seconds / 60);
            return m < 60 ? string.Format(T("about {0} min left", "environ {0} min"), m) : string.Format(T("about {0} h {1:00} left", "environ {0} h {1:00}"), (int)m / 60, (int)m % 60);
        }

        public static string Date(DateTime d) { return d == DateTime.MinValue ? "" : d.ToString("d", Culture); }
        public static string Date(string iso)
        {
            DateTime d;
            return DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.ToString(iso.Length > 10 ? "g" : "d", Culture) : iso;
        }

        public static string Count(int n, string enOne, string enMany, string frOne, string frMany)
        {
            string v;
            string word = Lang == "fr" ? (n < 2 ? frOne : frMany) : (n == 1 ? enOne : enMany);
            if (words.TryGetValue(enOne + "|" + enMany, out v)) { string[] f = v.Split('|'); word = f[Math.Min(f.Length - 1, Form(Lang, n))]; }
            return n.ToString("N0", Culture) + (Lang == "ko" ? "" : " ") + word;   // "3개 항목"
        }

        // Quelle forme pour ce nombre ? Le russe et le polonais en ont trois (1, 2 à 4, 5 et plus), le coréen et le chinois une seule.
        internal static int Form(string lang, int n)
        {
            if (lang == "pt-BR") return n < 2 ? 0 : 1;
            if (lang != "ru" && lang != "pl") return n == 1 ? 0 : 1;
            int d = n % 10, h = n % 100;
            if (lang == "ru" ? d == 1 && h != 11 : n == 1) return 0;
            return d >= 2 && d <= 4 && (h < 12 || h > 14) ? 1 : 2;
        }
    }

    // Réglages, dans settings.ini à côté de l'exe : une ligne "nom=valeur" par réglage. Enregistrés à chaque changement.
    static class Settings
    {
        // À côté de l'exe (portable), sauf si l'exe est dans Program Files, où un programme sans droits ne peut pas écrire.
        public static readonly string Home = FindHome();
        static string FindHome()
        {
            string here = AppDomain.CurrentDomain.BaseDirectory, home = HomeOf(here);
            if (home != here) try { Directory.CreateDirectory(home); } catch { }
            return home;
        }
        // Où un Exile.exe placé dans ce dossier garde ses réglages et ses données. Ne crée rien.
        public static string HomeOf(string folder)
        {
            string here = folder.TrimEnd('\\') + "\\";
            foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows })
            {
                string d = Environment.GetFolderPath(f);
                if (d.Length == 0 || !here.StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Exile");
            }
            return folder;
        }
        public static string FilePath = Path.Combine(Home, "settings.ini");
        static readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static void Load()
        {
            values.Clear();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch { /* premier lancement */ }
        }

        public static string Get(string name, string def) { string v; return values.TryGetValue(name, out v) && v.Length > 0 ? v : def; }
        public static bool On(string name, bool def) { return Get(name, def ? "1" : "0") == "1"; }

        public static void Set(string name, string value)
        {
            values[name] = value;
            try
            {
                string tmp = FilePath + ".tmp";   // écrit à côté puis remplace : jamais de fichier à moitié écrit
                File.WriteAllLines(tmp, values.OrderBy(v => v.Key).Select(v => v.Key + "=" + v.Value).ToArray(), Encoding.UTF8);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch { /* dossier protégé : le choix reste valable pour cette session */ }
        }
        public static void Set(string name, bool on) { Set(name, on ? "1" : "0"); }

        public static string Theme { get { return Get("theme", "system"); } }
        public static string Language { get { return Get("language", "auto"); } }
        public static double Scale { get { double s; return double.TryParse(Get("scale", "100"), NumberStyles.Integer, CultureInfo.InvariantCulture, out s) ? Math.Max(80, Math.Min(150, s)) / 100 : 1; } }
        public static bool RestorePoint { get { return On("restorePoint", false); } }
        public static bool ScanAfter { get { return On("scanAfter", true); } }
        public static bool Quiet { get { return On("quiet", false); } }
    }
}
