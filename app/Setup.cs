// Exile - première ouverture : ranger l'exe téléchargé dans un vrai dossier. Compatible C# 5.
//
// Lancé depuis Téléchargements, Exile disparaîtrait le jour où ce dossier est vidé. Il propose donc de se copier ailleurs, avec ses réglages et
// ses données, puis continue depuis là. Par défaut dans le dossier du compte (sur C:) : ni l'installation ni les mises à jour n'exigent de droits.
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Exile
{
    static class Setup
    {
        public static string DefaultFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Exile"); } }

        // Vrai si Exile vient d'être installé et redémarre depuis son nouveau dossier : ce processus doit se fermer.
        public static bool Offer(Application app)
        {
            if (Settings.On("installed", false) || Settings.On("portable", false)) return false;
            string here = Path.GetDirectoryName(Updates.Exe), target = null;
            if (here.Equals(DefaultFolder, StringComparison.OrdinalIgnoreCase)) { Settings.Set("installed", true); return false; }
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;   // fermer cette fenêtre ne doit pas fermer l'appli
            Window w = null;
            var s = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            s.Children.Add(Ui.Text(L.T("Exile copies itself to this folder, with a shortcut on the desktop and in the Start menu. You can then delete the downloaded file.", "Exile se copie dans ce dossier, avec un raccourci sur le bureau et dans le menu Démarrer. Tu pourras ensuite supprimer le fichier téléchargé.")));
            Grid row = Ui.Cols(0, -1);
            var box = new TextBox { Text = DefaultFolder, Height = 36 };
            AutomationProperties.SetName(box, L.T("Folder", "Dossier"));
            Ui.At(row, box, 0, 0);
            Ui.At(row, Ui.Margin(Ui.Button(L.T("Browse...", "Parcourir..."), null, "SzButton", delegate
            {
                string p = FolderPicker.Pick(L.T("Install Exile", "Installer Exile"));
                if (p != null) box.Text = Path.GetFileName(p).Equals("Exile", StringComparison.OrdinalIgnoreCase) ? p : Path.Combine(p, "Exile");
            }), 8, 0, 0, 0), 0, 1);
            s.Children.Add(Ui.Margin(row, 0, 16, 0, 0));
            Button no = Ui.Button(L.T("Use without installing", "Utiliser sans installer"), null, "SzButton", delegate { Settings.Set("portable", true); w.Close(); });
            Button yes = Ui.Button(L.T("Install", "Installer"), null, "AccentButton", delegate
            {
                try { target = Install(box.Text, true); w.Close(); }
                catch (Exception ex) { Cleaner.Log("ERROR", "setup: " + ex); Dlg.Show(L.T("Install Exile", "Installer Exile"), L.T("Exile could not be installed in this folder. Choose another one.", "Exile n'a pas pu être installé dans ce dossier. Choisis-en un autre."), new[] { ex.Message }, null, false); }
            });
            yes.IsDefault = true;
            s.Children.Add(Dlg.Buttons(no, yes));
            w = Dlg.Create(L.T("Install Exile", "Installer Exile"), 560, s);
            w.ShowDialog();
            app.MainWindow = null; app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (target == null) return false;
            Updates.Relaunch(target);
            return true;
        }

        // Copie l'exe, les réglages et les données. L'original reste en place. Retourne le chemin du nouvel exe.
        public static string Install(string folder, bool shortcuts)
        {
            folder = Environment.ExpandEnvironmentVariables((folder ?? "").Trim().Trim('"'));
            if (folder.Length < 4 || folder[1] != ':' || folder[2] != '\\') throw new IOException(L.T("the full path of a folder is needed, such as C:\\Exile", "il faut le chemin complet d'un dossier, comme C:\\Exile"));
            folder = Path.GetFullPath(folder).TrimEnd('\\');
            string home = Settings.HomeOf(folder);   // dans Program Files, l'exe installé cherchera ses réglages et ses données ailleurs que chez lui
            Directory.CreateDirectory(folder); Directory.CreateDirectory(home);
            string exe = Path.Combine(folder, "Exile.exe"), data = Path.Combine(home, "Exile-Data"), ini = Path.Combine(home, "settings.ini");
            // Relu puis réécrit, et non copié : la marque "vient d'Internet" ferait réapparaître l'avertissement de Windows à chaque raccourci.
            if (!exe.Equals(Updates.Exe, StringComparison.OrdinalIgnoreCase)) File.WriteAllBytes(exe, File.ReadAllBytes(Updates.Exe));
            if (Directory.Exists(Cleaner.DataDir) && !Directory.Exists(data)) CopyTree(Cleaner.DataDir, data);   // sauvegardes du registre : sans elles, la quarantaine ne pourrait plus tout remettre
            if (File.Exists(ini)) { Settings.FilePath = ini; Settings.Load(); }   // déjà installé ici : ses réglages comptent plus que ceux du téléchargement
            Settings.FilePath = ini;
            Settings.Set("installed", true);
            if (shortcuts)
                foreach (var place in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
                    try { Shortcut(Path.Combine(Environment.GetFolderPath(place), "Exile.lnk"), exe); } catch (Exception ex) { Cleaner.Log("ERROR", "shortcut: " + ex.Message); }
            Cleaner.Log("INSTALL", exe);
            return exe;
        }

        static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (string d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
        }

        static void Shortcut(string lnk, string exe)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, Activator.CreateInstance(t), new object[] { lnk });
            foreach (var p in new[] { new[] { "TargetPath", exe }, new[] { "WorkingDirectory", Path.GetDirectoryName(exe) } })
                link.GetType().InvokeMember(p[0], BindingFlags.SetProperty, null, link, new object[] { p[1] });
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
    }
}
