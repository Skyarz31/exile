// SZ Uninstaller - logique (sans interface). Compatible C# 5 (compilateur intégré à Windows).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SZ
{
    // ---------------------------------------------------------------- Langue
    static class L
    {
        public static string Lang = "en";      // langue effective : "en" ou "fr"
        public static string Setting = "auto"; // choix de l'utilisateur : "auto", "en", "fr"

        static readonly Dictionary<string, string[]> T = new Dictionary<string, string[]>
        {
            {"title", new[]{"SZ Uninstaller", "SZ Uninstaller"}},
            {"tabPrograms", new[]{"Installed programs", "Programmes installés"}},
            {"tabDisk", new[]{"Disk space", "Espace disque"}},
            {"language", new[]{"Language:", "Langue :"}},
            {"auto", new[]{"Automatic (system)", "Automatique (système)"}},
            {"search", new[]{"Search:", "Rechercher :"}},
            {"showUpdates", new[]{"Show updates", "Afficher les mises à jour"}},
            {"showSystem", new[]{"Show system components", "Afficher les composants système"}},
            {"refresh", new[]{"Refresh", "Actualiser"}},
            {"uninstall", new[]{"Uninstall...", "Désinstaller..."}},
            {"loading", new[]{"Loading...", "Chargement..."}},
            {"count", new[]{"{0} of {1} programs  •  total size {2}", "{0} sur {1} programmes  •  taille totale {2}"}},
            {"storeHint", new[]{"Size = declared by the program, else measured on disk (Store apps: app + data)", "Taille = déclarée par le programme, sinon mesurée sur le disque (applis du Store : appli + données)"}},
            {"measuring", new[]{"measuring sizes ({0} left)...", "calcul des tailles ({0} restantes)..."}},
            {"noResults", new[]{"No program matches.", "Aucun programme ne correspond."}},
            {"allDrives", new[]{"All drives", "Tous les disques"}},
            {"driveLabel", new[]{"Drive:", "Disque :"}},
            {"colDrive", new[]{"Drive", "Disque"}},
            {"driveFree", new[]{"{0} free of {1}", "{0} libres sur {1}"}},
            {"confTitle", new[]{"Uninstall {0}?", "Désinstaller {0} ?"}},
            {"confCmd", new[]{"Command that will run", "Commande qui sera exécutée"}},
            {"confDrive", new[]{"Drive {0}", "Disque {0}"}},
            {"confNow", new[]{"Now", "Maintenant"}},
            {"confAfter", new[]{"After (estimate)", "Après (estimation)"}},
            {"confFree", new[]{"{0} free", "{0} libres"}},
            {"confResult", new[]{"About {0} will be freed  →  {1} free on {2}", "Environ {0} seront libérés  →  {1} libres sur {2}"}},
            {"confUnknown", new[]{"Size unknown: the space gained can't be estimated. Free space stays at {0}.", "Taille inconnue : l'espace gagné ne peut pas être estimé. L'espace libre reste à {0}."}},
            {"confNote", new[]{"Estimate based on the size the program declares. Leftovers, caches or backups may change the result. No backup is made: for important programs, create a restore point first.",
                               "Estimation basée sur la taille déclarée par le programme. Résidus, caches ou sauvegardes peuvent changer le résultat. Aucune sauvegarde n'est faite : pour un programme important, crée d'abord un point de restauration."}},
            {"btnUninstallNow", new[]{"Uninstall", "Désinstaller"}},
            {"btnCancel", new[]{"Cancel", "Annuler"}},
            {"calculating", new[]{"Calculating size...", "Calcul de la taille..."}},
            {"colName", new[]{"Name", "Nom"}},
            {"colPublisher", new[]{"Publisher", "Éditeur"}},
            {"colVersion", new[]{"Version", "Version"}},
            {"colSize", new[]{"Size", "Taille"}},
            {"colSource", new[]{"Source", "Source"}},
            {"srcMachine", new[]{"Registry (64-bit)", "Registre (64 bits)"}},
            {"srcMachine32", new[]{"Registry (32-bit)", "Registre (32 bits)"}},
            {"srcUser", new[]{"Registry (user)", "Registre (utilisateur)"}},
            {"srcStore", new[]{"Microsoft Store", "Microsoft Store"}},
            {"noUninstaller", new[]{"This program has no uninstall command.", "Ce programme n'a pas de commande de désinstallation."}},
            {"uninstalling", new[]{"Uninstalling... wait for the uninstaller to finish.", "Désinstallation en cours... attends la fin du désinstalleur."}},
            {"finishedFreed", new[]{"Finished (exit code {0}). Free space on {1}: {2} (change: {3}).", "Terminé (code de sortie {0}). Espace libre sur {1} : {2} (variation : {3})."}},
            {"error", new[]{"Error: {0}", "Erreur : {0}"}},
            {"analyze", new[]{"Analyze", "Analyser"}},
            {"up", new[]{"Parent folder", "Dossier parent"}},
            {"openExplorer", new[]{"Show in Explorer", "Afficher dans l'Explorateur"}},
            {"scanning", new[]{"Analyzing {0} ... (can take a minute)", "Analyse de {0} ... (peut prendre une minute)"}},
            {"diskTotal", new[]{"{0}: {1} shown. Drive: {2} free of {3}. Double-click a folder to open it. Nothing is ever deleted by this tab.",
                                "{0} : {1} affichés. Disque : {2} libres sur {3}. Double-clique un dossier pour l'ouvrir. Cet onglet ne supprime jamais rien."}},
            {"colItem", new[]{"Folder / file", "Dossier / fichier"}},
            {"colPct", new[]{"%", "%"}},
            {"colBar", new[]{"Share", "Part"}},

            // ---- Recherche des restes / quarantaine
            {"tabQuarantine", new[]{"Leftovers and quarantine", "Restes et quarantaine"}},
            {"navCleanup", new[]{"Cleanup", "Nettoyage"}},
            {"scanningLeft", new[]{"Searching for leftovers of {0}...", "Recherche des restes de {0}..."}},
            {"noLeftovers", new[]{"No leftovers found: {0} looks fully removed.", "Aucun reste trouvé : {0} semble entièrement supprimé."}},
            {"stillInstalled", new[]{"{0} still seems to be installed (uninstall cancelled or unfinished): leftover search skipped.", "{0} semble encore installé (désinstallation annulée ou inachevée) : recherche des restes ignorée."}},
            {"leftTitle", new[]{"Leftovers of {0}", "Restes de {0}"}},
            {"leftIntro", new[]{"Checked items will be handled. \"Safe\" is pre-checked; review \"Probable\" and \"Doubtful\" yourself. By default nothing is erased: files go to quarantine (restorable) and registry keys are exported to a .reg file first.",
                                "Les éléments cochés seront traités. « Sûr » est pré-coché ; vérifie toi-même « Probable » et « Douteux ». Par défaut rien n'est effacé : les fichiers vont en quarantaine (restaurables) et les clés du registre sont d'abord exportées en .reg."}},
            {"colType", new[]{"Type", "Type"}},
            {"colConf", new[]{"Confidence", "Confiance"}},
            {"colReason", new[]{"Why it was found", "Pourquoi trouvé"}},
            {"grpSafe", new[]{"Safe  ({0})", "Sûr  ({0})"}},
            {"grpProbable", new[]{"Probable  ({0})", "Probable  ({0})"}},
            {"grpDoubtful", new[]{"Doubtful - check carefully  ({0})", "Douteux - vérifie bien  ({0})"}},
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
            {"btnSelSafe", new[]{"Check only \"Safe\"", "Cocher seulement « Sûr »"}},
            {"btnSelNone", new[]{"Uncheck all", "Tout décocher"}},
            {"btnSimulate", new[]{"Simulate", "Simuler"}},
            {"btnClean", new[]{"Clean checked", "Nettoyer les éléments cochés"}},
            {"btnClose", new[]{"Close", "Fermer"}},
            {"chkPermanent", new[]{"Delete permanently (no quarantine, no undo for files)", "Supprimer définitivement (pas de quarantaine, irréversible pour les fichiers)"}},
            {"selSummary", new[]{"{0} checked of {1}  •  {2} of files", "{0} cochés sur {1}  •  {2} de fichiers"}},
            {"permConfirm", new[]{"Files will be DELETED for good (they cannot be restored). Registry keys are still backed up as .reg files.\r\n\r\nContinue?", "Les fichiers seront SUPPRIMÉS définitivement (impossible de les restaurer). Les clés du registre restent sauvegardées en .reg.\r\n\r\nContinuer ?"}},
            {"working", new[]{"Working... {0}", "En cours... {0}"}},
            {"simDone", new[]{"Simulation finished: {0} item(s) would be handled. NOTHING was changed. Details in the journal.", "Simulation terminée : {0} élément(s) seraient traités. RIEN n'a été modifié. Détails dans le journal."}},
            {"cleanDoneQ", new[]{"{0} item(s) handled. {1} moved to quarantine: that space is only freed when you purge the quarantine (tab \"Leftovers and quarantine\").", "{0} élément(s) traités. {1} déplacés en quarantaine : cet espace n'est libéré qu'en vidant la quarantaine (onglet « Restes et quarantaine »)."}},
            {"cleanDoneP", new[]{"{0} item(s) handled. {1} deleted for good.", "{0} élément(s) traités. {1} supprimés définitivement."}},
            {"cleanErrors", new[]{"{0} item(s) could not be handled:", "{0} élément(s) n'ont pas pu être traités :"}},
            {"qHint", new[]{"Everything removed by the cleaner is kept here until you purge it. Restoring puts files, registry keys and tasks back where they were.",
                            "Tout ce que le nettoyeur retire est gardé ici jusqu'à ce que tu le purges. Restaurer remet fichiers, clés de registre et tâches à leur place."}},
            {"qEmpty", new[]{"Quarantine is empty.", "La quarantaine est vide."}},
            {"colProgram", new[]{"Program", "Programme"}},
            {"colDate", new[]{"Date", "Date"}},
            {"colItems", new[]{"Items", "Éléments"}},
            {"btnRestore", new[]{"Restore", "Restaurer"}},
            {"btnPurge", new[]{"Purge (delete for good)", "Purger (supprimer définitivement)"}},
            {"btnJournal", new[]{"Open journal", "Ouvrir le journal"}},
            {"btnScanName", new[]{"Search leftovers of a removed program...", "Chercher les restes d'un programme supprimé..."}},
            {"purgeConfirm", new[]{"Permanently delete the quarantined files of \"{0}\" ({1})? This cannot be undone.", "Supprimer définitivement les fichiers en quarantaine de « {0} » ({1}) ? Impossible d'annuler."}},
            {"purgeDone", new[]{"Quarantine purged: {0} freed.", "Quarantaine purgée : {0} libérés."}},
            {"restoreDone", new[]{"Everything was restored.", "Tout a été restauré."}},
            {"restoreErrors", new[]{"Some items could not be restored:", "Certains éléments n'ont pas pu être restaurés :"}},
            {"askName", new[]{"Name of the program that was uninstalled (as it appeared in the list):", "Nom du programme désinstallé (tel qu'il apparaissait dans la liste) :"}},
            {"btnOk", new[]{"OK", "OK"}},

            // ---- Dossiers non enregistrés, nouvelle navigation
            {"srcFolder", new[]{"Orphan folder", "Dossier orphelin"}},
            {"removeFolder", new[]{"Remove folder...", "Supprimer le dossier..."}},
            {"folderCmd", new[]{"This folder will be moved to quarantine (restorable):", "Ce dossier sera déplacé en quarantaine (restaurable) :"}},
            {"folderNote", new[]{"This program has no uninstaller. Its folder is moved to quarantine, not deleted: you can restore it from the \"Leftovers and quarantine\" tab, and the space is only freed when you purge the quarantine there. Close the program first if it is running.",
                                 "Ce programme n'a pas de désinstalleur. Son dossier est déplacé en quarantaine, pas supprimé : tu peux le restaurer depuis l'onglet « Restes et quarantaine », et l'espace n'est libéré qu'en purgeant la quarantaine. Ferme d'abord le programme s'il est lancé."}},
            {"folderDone", new[]{"{0}: folder moved to quarantine ({1}).", "{0} : dossier déplacé en quarantaine ({1})."}},
            {"subProg", new[]{"Uninstall a program, then clean what it leaves behind. Click a drive to filter.", "Désinstalle un programme, puis nettoie ce qu'il laisse derrière lui. Clique sur un disque pour filtrer."}},
            {"subDisk", new[]{"See which folders take the most space. Read-only: nothing is deleted here.", "Vois quels dossiers prennent le plus de place. Lecture seule : rien n'est supprimé ici."}},
            {"subQuar", new[]{"Everything the cleaner removed is kept here until you purge it.", "Tout ce que le nettoyeur a retiré est gardé ici jusqu'à ce que tu le purges."}},
            {"searchHint", new[]{"Search a program or publisher...", "Rechercher un programme ou un éditeur..."}},
            {"showUpdatesShort", new[]{"Updates", "Mises à jour"}},
            {"showSystemShort", new[]{"System", "Système"}},

            // ---- Clic droit : ouvrir / déplacer
            {"ctxOpen", new[]{"Open install folder", "Ouvrir le dossier d'installation"}},
            {"ctxMove", new[]{"Move to another folder / drive...", "Déplacer vers un autre dossier / disque..."}},
            {"ctxOpenItem", new[]{"Show in Explorer", "Afficher dans l'Explorateur"}},
            {"noFolder", new[]{"No folder is known for this program.", "Aucun dossier connu pour ce programme."}},
            {"moveChoose", new[]{"Choose the folder that will contain \"{0}\":", "Choisis le dossier qui contiendra « {0} » :"}},
            {"moveConfirm", new[]{"Move this program?\r\n\r\nFrom:  {0}\r\nTo:  {1}\r\nSize:  {2}\r\nFree on {3}  after:  {4}\r\n\r\nThe program keeps working: a link is left at the old place, so Windows and shortcuts still find it. Close the program first. A move between drives can take several minutes.",
                                  "Déplacer ce programme ?\r\n\r\nDe :  {0}\r\nVers :  {1}\r\nTaille :  {2}\r\nLibre sur {3}  après :  {4}\r\n\r\nLe programme continue de fonctionner : un lien est laissé à l'ancien emplacement, Windows et les raccourcis le retrouvent. Ferme d'abord le programme. Un déplacement entre deux disques peut prendre plusieurs minutes."}},
            {"moveBusy", new[]{"Moving {0}... don't close this window.", "Déplacement de {0}... ne ferme pas la fenêtre."}},
            {"moveCopying", new[]{"Copying files...", "Copie des fichiers..."}},
            {"moveVerifying", new[]{"Checking the copy...", "Vérification de la copie..."}},
            {"moveDone", new[]{"{0} moved to {1}. Free space on {2}: {3} (change: {4}).", "{0} déplacé vers {1}. Espace libre sur {2} : {3} (variation : {4})."}},
            {"moveSystem", new[]{"This folder is a system or shared folder: it can't be moved safely.", "Ce dossier est un dossier système ou partagé : il ne peut pas être déplacé sans risque."}},
            {"moveAlreadyLink", new[]{"{0} is already a link (already moved). Nothing to do.", "{0} est déjà un lien (déjà déplacé). Rien à faire."}},
            {"moveInnerLink", new[]{"This folder contains links to other folders: moving it could break them. Cancelled.", "Ce dossier contient des liens vers d'autres dossiers : le déplacer pourrait les casser. Annulé."}},
            {"moveInside", new[]{"The destination can't be inside the folder being moved.", "La destination ne peut pas être à l'intérieur du dossier déplacé."}},
            {"moveExists", new[]{"The destination already exists and is not empty.", "La destination existe déjà et n'est pas vide."}},
            {"moveBadDrive", new[]{"The destination drive is not available (network drives are not supported).", "Le disque de destination n'est pas disponible (les lecteurs réseau ne sont pas pris en charge)."}},
            {"moveNoSpace", new[]{"Not enough free space on {0}: {1} needed, {2} available.", "Pas assez de place sur {0} : {1} nécessaires, {2} disponibles."}},
            {"moveHoldExists", new[]{"{0} already exists (left by an earlier move). Remove it first.", "{0} existe déjà (reste d'un déplacement précédent). Supprime-le d'abord."}},
            {"moveLocked", new[]{"Could not take over the old folder: is the program running? Close it and try again. Nothing was changed.", "Impossible de prendre la main sur l'ancien dossier : le programme est-il lancé ? Ferme-le et réessaie. Rien n'a été modifié."}},
            {"moveCopyFail", new[]{"The copy failed (code {0}). Nothing was changed.", "La copie a échoué (code {0}). Rien n'a été modifié."}},
            {"moveVerify", new[]{"The copy is not identical to the original. Cancelled, nothing was changed.", "La copie n'est pas identique à l'original. Annulé, rien n'a été modifié."}},
            {"moveLinkFail", new[]{"Could not create the link ({0}). Everything was put back.", "Impossible de créer le lien ({0}). Tout a été remis en place."}},
            {"moveLeft", new[]{"Moved, but the old copy could not be deleted ({0}: {1}). You can delete it yourself.", "Déplacé, mais l'ancienne copie n'a pas pu être supprimée ({0} : {1}). Tu peux la supprimer toi-même."}},
        };

        public static string Get(string key)
        {
            string[] v;
            if (!T.TryGetValue(key, out v)) return key;
            return v[Lang == "fr" ? 1 : 0];
        }

        // setting : "auto" (langue de Windows, anglais par défaut), "en" ou "fr".
        public static void Apply(string setting)
        {
            if (setting == "en" || setting == "fr") { Setting = setting; Lang = setting; return; }
            Setting = "auto";
            Lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr" ? "fr" : "en";
        }

        public static string Size(long bytes)
        {
            if (bytes <= 0) return "-";
            string[] u = Lang == "fr" ? new[]{"o", "Ko", "Mo", "Go", "To"} : new[]{"B", "KB", "MB", "GB", "TB"};
            double v = bytes; int i = 0;
            while (v >= 1024 && i < 4) { v /= 1024; i++; }
            return v.ToString(i >= 3 ? "0.00" : "0.#", CultureInfo.CurrentCulture) + " " + u[i];
        }

        // Taille avec signe, pour les variations d'espace libre ("+1,2 Go" / "-300 Mo").
        public static string SizeSigned(long delta)
        {
            if (delta == 0) return "0";
            return (delta > 0 ? "+" : "-") + Size(Math.Abs(delta));
        }
    }

    // ---------------------------------------------------------------- Réglages (portables)
    static class Settings
    {
        static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini"); } }

        public static string LoadLanguage()
        {
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && line.Substring(0, eq).Trim() == "language") return line.Substring(eq + 1).Trim();
                }
            }
            catch { }
            return "auto";
        }

        public static void SaveLanguage(string value)
        {
            try { File.WriteAllText(FilePath, "language=" + value + "\r\n"); }
            catch { /* dossier protégé : le choix reste valable pour cette session */ }
        }
    }

    // ---------------------------------------------------------------- Modèles
    class Prog
    {
        public string Name = "", Publisher = "", Version = "", Location = "", Uninstall = "";
        public string SourceKey = "srcMachine";
        public string StoreFull = "", StoreFamily = "";
        public string Drive = "";   // ex. "C:\" : disque où le programme est installé (estimé)
        public string IconPath = "";      // fichier contenant le logo (exe, dll ou ico) ; vide = pas de logo connu
        public int IconIndex;
        public System.Drawing.Bitmap IconImage;   // logo chargé à la demande (null = pas de logo : pastille de repli)
        public bool IconTried, IconQueued;
        public bool SizePending;      // taille en cours de mesure sur le disque
        public string MeasureRoot = "";   // dossier mesuré quand la taille n'est pas déclarée
        public string KeyName = "";   // nom de la sous-clé du registre (souvent le code produit MSI {GUID})
        public long SizeBytes;
        public bool IsUpdate, IsSystem, IsStore;
        public string Folder = "";    // dossier réel du programme, déduit par Locator (peut rester vide)
        public bool IsFolder;         // dossier trouvé dans Program Files mais absent du registre (pas de désinstalleur)
    }

    class Entry
    {
        public string Path;
        public long Size;
        public bool IsDir;
        public double Pct;   // part du total affiché, en %
    }

    // ---------------------------------------------------------------- Scan des programmes
    static class Programs
    {
        const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        static string Str(RegistryKey k, string name)
        {
            object o = k.GetValue(name);   // REG_EXPAND_SZ est déjà développé par .NET
            return o == null ? "" : Convert.ToString(o);
        }

        static long Dword(RegistryKey k, string name)
        {
            object o = k.GetValue(name);
            if (o is int) return unchecked((uint)(int)o);
            return 0;
        }

        public static List<Prog> Registry(bool resolve = true)
        {
            var list = new List<Prog>();
            var seen = new HashSet<string>();
            ScanHive(RegistryHive.LocalMachine, RegistryView.Registry64, "srcMachine", list, seen);
            ScanHive(RegistryHive.LocalMachine, RegistryView.Registry32, "srcMachine32", list, seen);
            ScanHive(RegistryHive.CurrentUser, RegistryView.Default, "srcUser", list, seen);
            if (resolve) { FixSteamLocations(list); Locator.Resolve(list); }
            return list;
        }

        static void ScanHive(RegistryHive hive, RegistryView view, string srcKey, List<Prog> list, HashSet<string> seen)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey root = bk.OpenSubKey(UninstallPath))   // lecture seule
                {
                    if (root == null) return;
                    foreach (string name in root.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(name))
                            {
                                if (k == null) continue;
                                string dn = Str(k, "DisplayName").Trim();
                                if (dn.Length == 0) continue;
                                var p = new Prog();
                                p.Name = dn;
                                p.Publisher = Str(k, "Publisher").Trim();
                                p.Version = Str(k, "DisplayVersion").Trim();
                                p.Location = Str(k, "InstallLocation").Trim();
                                p.Uninstall = Str(k, "UninstallString").Trim();
                                p.SizeBytes = Dword(k, "EstimatedSize") * 1024;
                                p.SourceKey = srcKey;
                                p.Drive = DriveOf(p.Location, p.Uninstall, Str(k, "DisplayIcon"));
                                p.KeyName = name;
                                // DisplayIcon seul : les autres sources (MSI, menu Démarrer...) sont gérées par IconResolver.
                                ParseIcon(Str(k, "DisplayIcon"), "", out p.IconPath, out p.IconIndex);
                                p.IsSystem = Dword(k, "SystemComponent") == 1;
                                string rel = Str(k, "ReleaseType").ToLowerInvariant();
                                p.IsUpdate = k.GetValue("ParentKeyName") != null || k.GetValue("ParentDisplayName") != null
                                    || rel.Contains("update") || rel.Contains("hotfix") || rel.Contains("service pack");
                                string dedupe = dn.ToLowerInvariant() + "|" + p.Version + "|" + p.Uninstall.ToLowerInvariant();
                                if (!seen.Add(dedupe)) continue;
                                list.Add(p);
                            }
                        }
                        catch { /* sous-clé illisible : on l'ignore */ }
                    }
                }
            }
            catch { }
        }

        // Applications du Store : via PowerShell (Get-AppxPackage), sans dépendance à WinRT.
        public static List<Prog> Store()
        {
            var list = new List<Prog>();
            try
            {
                string script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
                    "Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage -and $_.SignatureKind -ne 'System' } | " +
                    "Select-Object Name,PackageFullName,PackageFamilyName,Version,Publisher,InstallLocation | ConvertTo-Csv -NoTypeInformation";
                var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"");
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                string output;
                using (Process pr = Process.Start(psi))
                {
                    output = pr.StandardOutput.ReadToEnd();
                    pr.WaitForExit(60000);
                }
                string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                string[] lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 1; i < lines.Length; i++)   // ligne 0 = en-têtes
                {
                    List<string> f = SplitCsv(lines[i]);
                    if (f.Count < 6) continue;
                    var p = new Prog();
                    p.IsStore = true;
                    p.SourceKey = "srcStore";
                    p.Name = f[0];
                    p.StoreFull = f[1];
                    p.Version = f[3];
                    p.Publisher = CommonName(f[4]);
                    p.Location = f[5];
                    p.StoreFamily = f[2];
                    p.Drive = DriveOf(p.Location);
                    list.Add(p);
                }
                // Taille = application + dossier de données (là où se cachent les gros caches).
                Parallel.ForEach(list, p =>
                {
                    long data = Disk.DirSize(Path.Combine(packages, p.StoreFamily), CancellationToken.None);
                    long app = string.IsNullOrEmpty(p.Location) ? 0 : Disk.DirSize(p.Location, CancellationToken.None);
                    p.SizeBytes = data + app;
                });
            }
            catch { }
            return list;
        }

        // ---- Dossiers "orphelins" : présents dans Program Files / AppData\Local\Programs mais sans entrée de désinstallation
        // (jeux gérés par un lanceur comme Star Citizen, anti-triche, restes d'anciens programmes...).
        static readonly HashSet<string> IgnoredFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Common Files", "WindowsApps", "ModifiableWindowsApps", "dotnet", "Internet Explorer", "Reference Assemblies", "MSBuild",
            "Application Verifier", "Uninstall Information", "InstallShield Installation Information", "WindowsPowerShell", "Windows NT", "Microsoft.NET" };

        static bool IgnoredFolderName(string n)
        {
            return IgnoredFolders.Contains(n) || n.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
        }

        public static List<Prog> Unregistered(List<Prog> registered)
        {
            var result = new List<Prog>();
            var known = new List<string>();   // dossiers connus d'un programme enregistré
            foreach (Prog p in registered)
            {
                try
                {
                    string ue; int ui;
                    ParseIcon("", p.Uninstall, out ue, out ui);
                    foreach (string c in new[] { p.Folder, p.Location, IconResolver.MsiLocation(p), DirOf(p.IconPath), DirOf(ue) })
                    {
                        string d = (c ?? "").Trim().Trim('"').TrimEnd('\\');
                        if (d.Length > 3 && !IsBroadDir(d)) known.Add(d);
                    }
                }
                catch { }
            }
            Func<string, bool> inside = f => known.Any(k => k.Equals(f, StringComparison.OrdinalIgnoreCase) || k.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase));
            Func<string, bool> above = f => known.Any(k => f.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase));
            Func<string, bool> nonEmpty = f => { try { return Directory.EnumerateFileSystemEntries(f).Any(); } catch { return false; } };
            // Un dossier dont le nom ressemble au nom ou à l'éditeur d'un programme enregistré (ex. "Epic Games", "Google", "nodejs")
            // appartient très probablement à ce programme, même si son entrée ne dit pas où il est installé : on ne le propose pas.
            var regNames = new List<string>();
            foreach (Prog p in registered) { regNames.Add(IconResolver.Norm(p.Name)); regNames.Add(IconResolver.Norm(p.Publisher)); }
            Func<string, bool> looksRegistered = f =>
            {
                string n = IconResolver.Norm(Path.GetFileName(f));
                return n.Length >= 4 && regNames.Any(r => r.Length > 0 && r.Contains(n));
            };

            foreach (string container in Locator.Containers())
            {
                if (!Directory.Exists(container)) continue;
                string[] tops;
                try { tops = Directory.GetDirectories(container); } catch { continue; }
                foreach (string top in tops)
                {
                    string tn = Path.GetFileName(top);
                    if (IgnoredFolderName(tn) || above(top)) continue;
                    if (!inside(top)) { if (!looksRegistered(top) && nonEmpty(top)) result.Add(MakeFolderProg(top, "")); continue; }
                    if (known.Any(k => k.Equals(top, StringComparison.OrdinalIgnoreCase))) continue;   // c'est la racine d'un programme enregistré
                    // dossier d'éditeur qui contient des programmes enregistrés : on regarde ce qu'il contient d'autre (ex. StarCitizen)
                    string[] kids;
                    try { kids = Directory.GetDirectories(top); } catch { continue; }
                    foreach (string kid in kids)
                    {
                        if (IgnoredFolderName(Path.GetFileName(kid)) || inside(kid) || above(kid)) continue;
                        if (nonEmpty(kid)) result.Add(MakeFolderProg(kid, tn));
                    }
                }
            }
            return result;
        }

        static Prog MakeFolderProg(string path, string publisher)
        {
            var p = new Prog();
            p.Name = Path.GetFileName(path); p.Publisher = publisher; p.Location = path; p.IsFolder = true;
            p.SourceKey = "srcFolder"; p.Drive = DriveOf(Locator.RealPath(path)); p.Folder = path;
            return p;
        }

        // ---- Tailles manquantes : beaucoup d'installeurs (jeux, MSI, Squirrel...) ne déclarent pas EstimatedSize.
        // On mesure alors le dossier d'installation sur le disque (en arrière-plan, en parallèle).
        public static string DirOf(string file)
        {
            try { return string.IsNullOrEmpty(file) ? "" : Path.GetDirectoryName(file); } catch { return ""; }
        }

        static readonly string[] DeniedRoots = { "common files", "windowsapps", "microsoft", "microsoft shared", "packages", "temp", "programs" };

        // Dossier "racine" d'un programme : sous Program Files / AppData..., c'est le 1er dossier sous le conteneur
        // (ex. C:\Program Files\Roberts Space Industries\StarCitizen\LIVE -> C:\Program Files\Roberts Space Industries).
        static string RootOf(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            string d = dir.TrimEnd('\\');
            if (d.Length <= 2 || !Directory.Exists(d) || IsBroadDir(d)) return null;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (d.Equals(win, StringComparison.OrdinalIgnoreCase) || d.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] containers = {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(local, "Programs"), local,
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) };
            foreach (string c in containers)
            {
                string pre = c.TrimEnd('\\') + "\\";
                if (!d.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) continue;
                string first = d.Substring(pre.Length).Split('\\')[0];
                if (first.Length == 0 || DeniedRoots.Contains(first.ToLowerInvariant())) return null;
                return pre + first;
            }
            return d;   // hors des dossiers habituels (ex. D:\Jeux\GTAVI) : on mesure le dossier tel quel
        }

        public static string FindRoot(Prog p)
        {
            string ue; int ui;
            ParseIcon("", p.Uninstall, out ue, out ui);
            foreach (string c in new[] { p.Folder, p.Location, IconResolver.MsiLocation(p), DirOf(p.IconPath), DirOf(ue) })
            {
                string r = RootOf(c);
                if (r != null) return r;
            }
            return null;
        }

        // Jeux Steam : l'entrée de désinstallation est "steam.exe steam://uninstall/<appid>". Son dossier est donc celui de Steam
        // (souvent sur C:), alors que le jeu peut être dans une autre bibliothèque (ex. D:\SteamLibrary). Le vrai emplacement et la
        // vraie taille sont dans <bibliothèque>\steamapps\appmanifest_<appid>.acf ("installdir" et "SizeOnDisk").
        // Retourne false si ce n'est pas un jeu Steam ; true sinon (library/installDir/size peuvent rester vides si introuvables).
        static bool SteamApp(Prog p, Dictionary<string, List<string>> libCache, out string gameDir, out long size)
        {
            gameDir = ""; size = 0;
            Match m = Regex.Match(p.Uninstall ?? "", @"steam://uninstall/(\d+)", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            try
            {
                string ue; int ui;
                ParseIcon("", p.Uninstall, out ue, out ui);
                string steamDir = DirOf(ue);
                if (string.IsNullOrEmpty(steamDir) || !Directory.Exists(steamDir)) return true;
                List<string> libs;
                if (libCache == null || !libCache.TryGetValue(steamDir, out libs))
                {
                    libs = new List<string> { Path.Combine(steamDir, "steamapps") };
                    string vdf = Path.Combine(steamDir, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdf))
                        foreach (Match pm in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                            libs.Add(Path.Combine(pm.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));
                    if (libCache != null) libCache[steamDir] = libs;
                }
                foreach (string lib in libs)
                {
                    string acf = Path.Combine(lib, "appmanifest_" + m.Groups[1].Value + ".acf");
                    if (!File.Exists(acf)) continue;
                    string txt = File.ReadAllText(acf);
                    Match sm = Regex.Match(txt, "\"SizeOnDisk\"\\s+\"(\\d+)\"");
                    if (sm.Success) size = long.Parse(sm.Groups[1].Value);
                    Match im = Regex.Match(txt, "\"installdir\"\\s+\"([^\"]+)\"");
                    if (im.Success)
                    {
                        string dir = Path.Combine(lib, "common", im.Groups[1].Value.Replace(@"\\", @"\"));
                        if (Directory.Exists(dir)) gameDir = dir;
                    }
                    return true;
                }
            }
            catch { }
            return true;
        }

        // Donne à chaque jeu Steam son vrai dossier, son vrai disque et sa vraie taille.
        static void FixSteamLocations(List<Prog> list)
        {
            var cache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (Prog p in list)
            {
                string dir; long size;
                if (!SteamApp(p, cache, out dir, out size)) continue;
                if (dir.Length > 0) { p.Location = dir; p.Drive = DriveOf(dir); }
                if (p.SizeBytes == 0 && size > 0) p.SizeBytes = size;
            }
        }

        // Retourne -1 si ce n'est pas un jeu Steam, 0 si Steam mais taille introuvable, sinon la taille en octets.
        static long SteamSize(Prog p)
        {
            string dir; long size;
            if (!SteamApp(p, null, out dir, out size)) return -1;
            return size;
        }
        // Mesure les tailles manquantes. onProgress est appelé (depuis un thread de fond) à chaque résultat.
        public static void MeasureMissing(List<Prog> list, CancellationToken ct, Action onProgress)
        {
            var todo = new List<Prog>();
            var folders = new List<Prog>();
            foreach (Prog p in list)
            {
                if (p.IsStore || p.SizeBytes > 0) continue;
                if (p.IsFolder) { p.MeasureRoot = p.Location; p.SizePending = true; folders.Add(p); continue; }   // le dossier lui-même
                long steam = SteamSize(p);
                if (steam > 0) { p.SizeBytes = steam; continue; }
                if (steam == 0) continue;   // jeu Steam dont la taille est introuvable : ne surtout pas mesurer le dossier de Steam
                string r = FindRoot(p);
                if (r == null) continue;
                p.MeasureRoot = r; todo.Add(p);
            }
            // Un dossier partagé par 3 programmes ou plus (ex. "NVIDIA Corporation") ne donne pas la taille de chacun.
            // On se rabat alors sur le dossier propre au programme (son InstallLocation), s'il est plus précis.
            foreach (var grp in todo.GroupBy(x => x.MeasureRoot, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= 3).ToList())
                foreach (Prog p in grp)
                {
                    string own = (p.Location ?? "").Trim().TrimEnd('\\');
                    if (own.Length > 3 && !own.Equals(p.MeasureRoot, StringComparison.OrdinalIgnoreCase) && !IsBroadDir(own) && Directory.Exists(own)) p.MeasureRoot = own;
                    else { p.MeasureRoot = ""; todo.Remove(p); }
                }
            todo.AddRange(folders);
            foreach (Prog p in todo) p.SizePending = true;
            if (todo.Count == 0) return;
            onProgress();
            var cache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);   // plusieurs programmes peuvent partager un dossier
            try
            {
                Parallel.ForEach(todo, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, p =>
                {
                    long s; bool have;
                    lock (cache) have = cache.TryGetValue(p.MeasureRoot, out s);
                    if (!have) { s = Disk.DirSize(p.MeasureRoot, ct); lock (cache) cache[p.MeasureRoot] = s; }
                    p.SizeBytes = s; p.SizePending = false;
                    onProgress();
                });
            }
            catch (OperationCanceledException) { }
        }

        // DisplayIcon vaut "C:\app\app.exe,0" ou "\"C:\app\app.exe\",2" ou un .ico. Sans DisplayIcon, on
        // essaie l'exécutable du désinstalleur (sauf outils génériques comme msiexec).
        public static void ParseIcon(string displayIcon, string uninstall, out string path, out int index)
        {
            path = ""; index = 0;
            string s = (displayIcon ?? "").Trim();
            if (s.Length > 0)
            {
                int idx;
                int comma = s.LastIndexOf(',');
                if (comma > 0 && int.TryParse(s.Substring(comma + 1).Trim(), out idx)) { s = s.Substring(0, comma); index = idx; }
                path = s.Trim().Trim('"');
                return;
            }
            s = (uninstall ?? "").Trim();
            string exe = "";
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end > 0) exe = s.Substring(1, end - 1);
            }
            else exe = Regex.Match(s, @"^\S+?\.exe", RegexOptions.IgnoreCase).Value;
            string fn = Path.GetFileName(exe).ToLowerInvariant();
            if (exe.Length > 0 && fn != "msiexec.exe" && fn != "cmd.exe" && fn != "rundll32.exe") path = exe;
        }

        static readonly string SystemDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)).ToUpperInvariant();

        // Devine le disque d'un programme : première lettre de lecteur trouvée dans les chemins
        // fournis, sinon le disque système (cas des MSI sans dossier déclaré).
        public static string DriveOf(params string[] candidates)
        {
            foreach (string c in candidates)
            {
                if (string.IsNullOrEmpty(c)) continue;
                Match m = Regex.Match(c, @"([A-Za-z]):\\");
                if (m.Success) return m.Groups[1].Value.ToUpperInvariant() + @":\";
            }
            return SystemDrive;
        }

        // Dossiers trop larges pour estimer la taille d'un programme (un installeur mal fait peut
        // déclarer "C:\Program Files" comme dossier d'installation).
        public static bool IsBroadDir(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            string p = path.TrimEnd('\\');
            if (p.Length <= 2) return true;
            Environment.SpecialFolder[] broad = {
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.Windows, Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.Desktop };
            foreach (var f in broad)
                if (string.Equals(p, Environment.GetFolderPath(f).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string CommonName(string dn)
        {
            int i = dn.IndexOf("CN=", StringComparison.Ordinal);
            if (i < 0) return dn;
            string rest = dn.Substring(i + 3);
            if (rest.StartsWith("\"")) { int e = rest.IndexOf('"', 1); return e > 0 ? rest.Substring(1, e - 1) : rest.Trim('"'); }
            int c = rest.IndexOf(',');
            return c >= 0 ? rest.Substring(0, c) : rest;
        }

        static List<string> SplitCsv(string line)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (q)
                {
                    if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; }
                    else sb.Append(c);
                }
                else if (c == '"') q = true;
                else if (c == ',') { res.Add(sb.ToString()); sb.Length = 0; }
                else sb.Append(c);
            }
            res.Add(sb.ToString());
            return res;
        }
    }

    // ---------------------------------------------------------------- Scan du disque (lecture seule)
    static class Disk
    {
        // Taille totale d'un dossier. Ignore les liens/jonctions (évite doubles comptages et boucles).
        public static long DirSize(string root, CancellationToken ct)
        {
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) return total;
                string dir = stack.Pop();
                try
                {
                    foreach (FileSystemInfo e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if ((e.Attributes & FileAttributes.Directory) != 0) stack.Push(e.FullName);
                        else total += ((FileInfo)e).Length;
                    }
                }
                catch { /* accès refusé : on passe */ }
            }
            return total;
        }

        // Taille de chaque enfant direct de 'path', calculée en parallèle.
        public static List<Entry> Children(string path, CancellationToken ct)
        {
            var result = new List<Entry>();
            var dirs = new List<string>();
            try
            {
                foreach (FileSystemInfo e in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((e.Attributes & FileAttributes.Directory) != 0) dirs.Add(e.FullName);
                    else result.Add(new Entry { Path = e.FullName, Size = ((FileInfo)e).Length, IsDir = false });
                }
            }
            catch { }
            try
            {
                var opts = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount };
                Parallel.ForEach(dirs, opts, d =>
                {
                    long s = DirSize(d, ct);
                    lock (result) result.Add(new Entry { Path = d, Size = s, IsDir = true });
                });
            }
            catch (OperationCanceledException) { }
            result.Sort((a, b) => b.Size.CompareTo(a.Size));
            return result;
        }
    }
}
