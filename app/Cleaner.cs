// Exile - nettoyage sécurisé : quarantaine, sauvegarde du registre, simulation, journal. Compatible C# 5.
//
// Ordre de traitement : services et tâches d'abord (sinon leurs fichiers sont verrouillés), puis le registre, puis les fichiers.
// Le manifeste est écrit ligne par ligne AVANT de passer à l'élément suivant : même si l'ordinateur s'éteint au milieu
// d'un nettoyage, tout ce qui a été déplacé reste restaurable.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Exile
{
    class CleanResult
    {
        public int Ok, Simulated;
        internal string Header = "";
        public readonly Dictionary<Residue, string> Blocked = new Dictionary<Residue, string>();   // simulation : ce qui échouerait, et pourquoi
        public long QuarantinedBytes, DeletedBytes;
        public string BatchId = "";
        public readonly List<string> Errors = new List<string>();
        public readonly List<Residue> Done = new List<Residue>();
        public readonly List<Residue> Later = new List<Residue>();   // en cours d'utilisation : partiront au prochain redémarrage (comptés aussi dans Done)
    }

    static class Cleaner
    {
        const string Usual = "Exile-Quarantine", Former = "SZ-Quarantine";   // Former : nom utilisé quand l'appli s'appelait SZ Uninstaller
        public static string QuarantineName = Usual;   // les tests en utilisent un autre
        public static string[] QuarantineNames { get { return QuarantineName == Usual ? new[] { Usual, Former } : new[] { QuarantineName }; } }
        public static bool IsQuarantine(string folder) { return QuarantineNames.Any(n => n.Equals(folder, StringComparison.OrdinalIgnoreCase)); }
        // Chercher aussi les lots sur les disques eux-mêmes, et pas seulement dans Exile-Data. Activé par App.Main uniquement : ainsi, un
        // test qui vide "sa" quarantaine ne peut jamais voir la vraie.
        public static bool ScanDrives;
        public static bool AtRestart;   // confier à Windows ce qui est verrouillé. Activé par App.Main uniquement : un test ne laisse rien en attente
        public const string Side = "_sz";   // copie du manifeste et des sauvegardes, dans le dossier de quarantaine lui-même
        // Dossier de données : à côté de l'exe (portable). Les tests le redirigent ailleurs.
        public static string DataDir = Path.Combine(Settings.Home, "Exile-Data");
        // Reprend le dossier de données de l'ancien nom de l'appli : le journal et les lots en quarantaine restent connus.
        public static void AdoptOldData(string home)
        {
            string old = Path.Combine(home, "SZ-Data");
            if (Directory.Exists(DataDir) || !Directory.Exists(old)) return;
            try { Directory.Move(old, DataDir); } catch { DataDir = old; }
        }
        public static string BatchesDir { get { return Path.Combine(DataDir, "batches"); } }
        public static string JournalPath { get { return Path.Combine(DataDir, "journal.log"); } }

        static readonly object logLock = new object();
        public static void Log(string action, string target)
        {
            try
            {
                lock (logLock)
                {
                    Directory.CreateDirectory(DataDir);
                    File.AppendAllText(JournalPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " | " + action + " | " + target + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }

        public static int Exec(string exe, string args, out string output) { return Exec(exe, args, out output, 60000); }

        // Lance un outil en ligne de commande et récupère sa sortie. Les deux flux sont lus en même temps :
        // les lire l'un après l'autre bloque dès que le second est plein.
        public static int Exec(string exe, string args, out string output, int timeoutMs, CancellationToken ct = default(CancellationToken))
        {
            output = "";
            string full = Sys.Find(exe);
            if (full == null) { output = exe + L.T(" was not found in Windows", " est introuvable dans Windows"); return -1; }
            try
            {
                var psi = new ProcessStartInfo(full, args);
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                var sb = new StringBuilder();
                using (Process pr = new Process { StartInfo = psi })
                {
                    DataReceivedEventHandler add = (o, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    pr.OutputDataReceived += add; pr.ErrorDataReceived += add;
                    pr.Start();
                    pr.BeginOutputReadLine(); pr.BeginErrorReadLine();
                    var sw = Stopwatch.StartNew();
                    while (!pr.WaitForExit(200))
                    {
                        bool late = timeoutMs > 0 && sw.ElapsedMilliseconds > timeoutMs;
                        if (!late && !ct.IsCancellationRequested) continue;
                        try { pr.Kill(); pr.WaitForExit(5000); } catch { }
                        output = late ? "timeout" : "cancelled";
                        return -1;
                    }
                    pr.WaitForExit();   // laisse les dernières lignes arriver
                    lock (sb) output = sb.ToString();
                    return pr.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }

        public static void DeleteTree(string path) { Fs.Delete(path, true); }

        static bool RegExport(string fullKey, string file)
        {
            if (fullKey.Contains("\"")) return false;
            string o;
            int rc = Exec("reg.exe", "export \"" + fullKey + "\" \"" + file + "\" /y /reg:64", out o);
            return rc == 0 && File.Exists(file);
        }

        static string HiveName(RegistryHive h) { return h == RegistryHive.LocalMachine ? "HKLM" : "HKCU"; }

        static int Order(ResKind k)
        {
            switch (k)
            {
                case ResKind.Service: return 0;
                case ResKind.Task: return 1;
                case ResKind.RegValue: return 2;
                case ResKind.RegKey: return 3;
                case ResKind.Shortcut: return 4;
                default: return 5;
            }
        }

        static string NewBatchId()
        {
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture), res = id;
            for (int i = 2; Directory.Exists(Path.Combine(BatchesDir, res)); i++) res = id + "-" + i;   // deux nettoyages dans la même seconde
            return res;
        }

        public static CleanResult Run(List<Residue> items, string programName, bool simulate, bool permanent, Action<string> progress)
        {
            var result = new CleanResult();
            result.BatchId = NewBatchId();
            string batchDir = Path.Combine(BatchesDir, result.BatchId), manifest = Path.Combine(batchDir, "manifest.txt");
            int written = 0;
            if (!simulate)
            {
                Directory.CreateDirectory(batchDir);
                result.Header = "#" + System.Text.RegularExpressions.Regex.Replace(programName, @"[|\s]+", " ").Trim() + "|" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                File.WriteAllText(manifest, result.Header + "\r\n", Encoding.UTF8);
            }
            Action<string> note = line => { File.AppendAllText(manifest, line + "\r\n", Encoding.UTF8); written++; };
            Log(simulate ? "SIMULATION START" : "CLEAN START", programName + " (" + items.Count + " items, " + (permanent ? "permanent" : "quarantine") + ")");

            int idx = 0;
            foreach (Residue r in items.OrderBy(x => Order(x.Kind)).ToList())
            {
                idx++;
                if (progress != null) progress(r.Path);
                string label = r.Path + (r.ValueName.Length > 0 ? " [" + r.ValueName + "]" : "");
                try
                {
                    // contrôle de dernière minute : on ne touche jamais aux chemins protégés
                    if (r.IsFile && LeftoverScanner.IsProtectedPath(r.Path)) throw new IOException(L.T("protected path, left alone", "chemin protégé, laissé intact"));
                    if (simulate)
                    {
                        string open = r.IsFile ? Fs.FirstLocked(r.Path, 20000) : null;
                        if (open != null) result.Blocked[r] = L.T("in use: ", "en cours d'utilisation : ") + Sys.NameOf(open);
                        Log("SIMULATION", r.Kind + " " + label + (open == null ? "" : " (in use: " + open + ")"));
                        result.Simulated++;
                        continue;
                    }

                    switch (r.Kind)
                    {
                        case ResKind.Folder: case ResKind.File: case ResKind.Shortcut:
                            CleanFile(r, permanent, result, idx, note); break;
                        case ResKind.RegKey: case ResKind.RegValue:
                            CleanRegistry(r, batchDir, idx, note); break;
                        case ResKind.Service:
                            CleanService(r, batchDir, idx, note); break;
                        case ResKind.Task:
                            CleanTask(r, batchDir, idx, note); break;
                    }
                    result.Done.Add(r); result.Ok++;
                }
                catch (Exception ex)
                {
                    result.Errors.Add(label + " : " + ex.Message);
                    Log("ERROR", label + ": " + ex.Message);
                }
            }

            if (!simulate)
            {
                if (written == 0) try { Directory.Delete(batchDir, true); } catch { }   // rien à restaurer : pas de lot fantôme dans la liste
                else Quarantine.Mirror(result.BatchId, batchDir);
                Log("CLEAN END", programName + " ok=" + result.Ok + " errors=" + result.Errors.Count);
            }
            return result;
        }

        // Chemin d'un élément, avec les liens de son dossier parent suivis.
        public static string Place(string path)
        {
            string parent = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(parent) ? path : Path.Combine(Locator.RealPath(parent), Path.GetFileName(path));
        }

        static void CleanFile(Residue r, bool permanent, CleanResult result, int idx, Action<string> note)
        {
            if (!Fs.Exists(r.Path)) return;   // déjà parti
            if (permanent)
            {
                try { DeleteTree(r.Path); }
                catch (IOException) { if (!AtRestart || !Fs.DeleteAtRestart(r.Path)) throw; result.Later.Add(r); Log("DELETE AT RESTART", r.Path); return; }
                result.DeletedBytes += r.Size;
                Log("DELETE", r.Path);
                return;
            }
            // Un dossier parent peut être un lien vers un autre disque : la quarantaine doit être sur le disque où sont VRAIMENT les fichiers.
            string real = Place(r.Path), vol = Path.GetPathRoot(real);
            string qroot = Path.Combine(vol, QuarantineName, result.BatchId);   // même volume => simple renommage, aucun espace consommé
            Directory.CreateDirectory(qroot);
            try { File.SetAttributes(Path.Combine(vol, QuarantineName), FileAttributes.Hidden | FileAttributes.Directory); } catch { }
            string dest = Path.Combine(qroot, idx + "_" + Path.GetFileName(r.Path));
            Action move = delegate { if (Directory.Exists(real)) Directory.Move(real, dest); else File.Move(real, dest); };
            bool later = false; Exception refused = null;
            try { move(); } catch (IOException ex) { refused = ex; } catch (UnauthorizedAccessException ex) { refused = ex; }
            // Refusé : soit les droits du dossier excluent les administrateurs, soit un de ses fichiers est ouvert.
            if (refused != null && Fs.Denied(real) && Rights.TakeFile(real)) try { move(); refused = null; } catch (IOException ex) { refused = ex; } catch (UnauthorizedAccessException ex) { refused = ex; }
            if (refused != null && AtRestart && Admin.Is && Fs.Exists(real) && !Fs.Exists(dest)) { refused = null; later = true; }
            if (refused != null)
            {
                try { if (!Directory.EnumerateFileSystemEntries(qroot).Any()) Directory.Delete(qroot); } catch { }
                if (Fs.Exists(r.Path) && !Fs.Exists(dest)) throw new IOException(L.T("in use: close the program and try again", "en cours d'utilisation : ferme le programme et réessaie"));
                throw refused;
            }
            string line = "F|" + r.Path + "|" + dest + "|" + r.Size.ToString(CultureInfo.InvariantCulture);
            try { note(line); }
            catch   // impossible de noter où il est : on le remet, sinon il serait introuvable
            {
                if (Directory.Exists(dest)) Directory.Move(dest, real); else if (File.Exists(dest)) File.Move(dest, real);
                throw;
            }
            if (later && !Fs.MoveAtRestart(real, dest)) throw new IOException(L.T("in use: close the program and try again", "en cours d'utilisation : ferme le programme et réessaie"));   // après la note : une fois demandé, cela ne s'annule plus
            try   // noté aussi sur place : même si Exile-Data est perdu, on saura d'où vient ce fichier
            {
                string side = Path.Combine(qroot, Side), copy = Path.Combine(side, "manifest.txt");
                Directory.CreateDirectory(side);
                File.AppendAllText(copy, (File.Exists(copy) ? "" : result.Header + "\r\n") + line + "\r\n", Encoding.UTF8);
            }
            catch { }
            if (later) result.Later.Add(r); else result.QuarantinedBytes += r.Size;
            Log(later ? "QUARANTINE AT RESTART" : "QUARANTINE", r.Path + " -> " + dest);
        }

        static void CleanRegistry(Residue r, string batchDir, int idx, Action<string> note)
        {
            string full = HiveName(r.Hive) + "\\" + r.SubPath;
            using (RegistryKey bk = RegistryKey.OpenBaseKey(r.Hive, RegistryView.Registry64))
            {
                if (r.Kind == ResKind.RegValue)
                {
                    // Une valeur est sauvegardée SEULE : exporter toute la clé (ex. "Run") ferait revenir, à la restauration, d'autres valeurs supprimées depuis.
                    using (RegistryKey k = bk.OpenSubKey(r.SubPath, true))
                    {
                        object v = k == null ? null : k.GetValue(r.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (v == null) return;
                        note("V|" + HiveName(r.Hive) + "|" + r.SubPath + "|" + B64(r.ValueName) + "|" + k.GetValueKind(r.ValueName) + "|" + Encode(v));
                        k.DeleteValue(r.ValueName, false);
                    }
                    Log("REG VALUE DELETE", full + " [" + r.ValueName + "]");
                    return;
                }
                try { using (RegistryKey k = bk.OpenSubKey(r.SubPath)) if (k == null) return; }   // déjà partie
                catch (System.Security.SecurityException) { if (!Rights.TakeKey(r.Hive, r.SubPath)) throw; }
                string rf = Path.Combine(batchDir, "reg_" + idx + ".reg");
                if (!RegExport(full, rf) && !(Rights.TakeKey(r.Hive, r.SubPath) && RegExport(full, rf))) throw new IOException(L.T("backup failed, not deleted", "sauvegarde impossible, non supprimé"));   // pas de sauvegarde = pas de suppression
                note("R|" + rf);
                try { bk.DeleteSubKeyTree(r.SubPath, false); }
                catch (Exception) { if (!Rights.TakeKey(r.Hive, r.SubPath)) throw; bk.DeleteSubKeyTree(r.SubPath, false); }
                Log("REG DELETE", full + " (backup " + rf + ")");
            }
        }

        static void CleanService(Residue r, string batchDir, int idx, Action<string> note)
        {
            string o, rf = Path.Combine(batchDir, "svc_" + idx + ".reg");
            if (!RegExport("HKLM\\" + r.SubPath, rf)) throw new IOException(L.T("backup failed, not deleted", "sauvegarde impossible, non supprimé"));
            note("R|" + rf);
            Exec("sc.exe", "stop \"" + r.Path + "\"", out o);
            for (int i = 0; i < 20; i++)   // l'arrêt est asynchrone : on attend, sinon ses fichiers restent verrouillés
            {
                int q = Exec("sc.exe", "query \"" + r.Path + "\"", out o);
                if (q != 0 || o.IndexOf(": 1 ", StringComparison.Ordinal) >= 0) break;
                Thread.Sleep(500);
            }
            int rc = Exec("sc.exe", "delete \"" + r.Path + "\"", out o);
            if (rc != 0 && rc != 1060 && rc != 1072) throw new IOException("sc delete : " + o.Trim());
            Log("SERVICE DELETE", r.Path + " (backup " + rf + ")");
        }

        static void CleanTask(Residue r, string batchDir, int idx, Action<string> note)
        {
            // On copie le fichier de la tâche tel quel : la sortie de "schtasks /XML" abîme les accents.
            string src = Environment.GetFolderPath(Environment.SpecialFolder.System) + "\\Tasks" + r.Path, xf = Path.Combine(batchDir, "task_" + idx + ".xml");
            if (!File.Exists(src)) return;
            File.Copy(src, xf, true);
            note("T|" + r.Path + "|" + xf);
            string o;
            int rc = Exec("schtasks.exe", "/Delete /TN \"" + r.Path + "\" /F", out o);
            if (rc != 0) throw new IOException("schtasks : " + o.Trim());
            Log("TASK DELETE", r.Path + " (backup " + xf + ")");
        }

        static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }

        static string Encode(object v)
        {
            if (v is byte[]) return Convert.ToBase64String((byte[])v);
            if (v is string[]) return B64(string.Join("\0", (string[])v));
            return B64(Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        public static void RestoreValue(string[] f)
        {
            RegistryHive hive = f[1] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
            string name = Encoding.UTF8.GetString(Convert.FromBase64String(f[3]));
            var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), f[4]);
            byte[] raw = Convert.FromBase64String(f[5]);
            string text = Encoding.UTF8.GetString(raw);
            object v = text;
            if (kind == RegistryValueKind.Binary || kind == RegistryValueKind.None) v = raw;
            else if (kind == RegistryValueKind.DWord) v = int.Parse(text, CultureInfo.InvariantCulture);
            else if (kind == RegistryValueKind.QWord) v = long.Parse(text, CultureInfo.InvariantCulture);
            else if (kind == RegistryValueKind.MultiString) v = text.Split('\0');
            using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
            using (RegistryKey k = bk.CreateSubKey(f[2])) k.SetValue(name, v, kind);
        }
    }

    // =====================================================================================================
    // Quarantaine : liste, restauration, suppression définitive
    // =====================================================================================================
    class QBatch
    {
        public string Id = "", Dir = "", Program = "", Date = "";
        public List<string> Lines = new List<string>();
        public List<string> Unknown = new List<string>();   // lignes illisibles du manifeste : gardées telles quelles, jamais exécutées
        public int Count { get { return Lines.Count; } }
        public long Size;   // taille des fichiers en quarantaine
        public bool Missing;   // des fichiers notés dans le manifeste n'existent plus
        public string Offline = "";   // disque débranché ("E:")
        public bool Waiting;   // des fichiers n'arriveront qu'au prochain démarrage de Windows
        internal bool FromDrive;      // retrouvé sur le disque, sans Exile-Data
    }

    static class Quarantine
    {
        // Champs d'une ligne du manifeste, ou null si elle est abîmée.
        public static string[] Fields(string line)
        {
            string[] f = line.Split('|');
            int n = f.Length;
            switch (f[0])
            {
                case "F": return (n == 3 || n == 4) && f[2].Length > 3 && f[2][1] == ':' ? f : null;
                case "R": return n == 2 && f[1].Length > 0 ? f : null;
                case "T": return n == 3 && f[1].StartsWith("\\") ? f : null;
                case "V":   // le nom d'une clé peut contenir "|" : les trois derniers champs sont fixes, la clé est ce qui reste
                    return n < 6 ? null : new[] { "V", f[1], string.Join("|", f, 2, n - 5), f[n - 3], f[n - 2], f[n - 1] };
            }
            return null;
        }

        static QBatch Read(string id, string dir)
        {
            string mf = Path.Combine(dir, "manifest.txt");
            if (!File.Exists(mf)) return null;
            var b = new QBatch { Id = id, Dir = dir };
            foreach (string line in File.ReadAllLines(mf, Encoding.UTF8))
            {
                if (line.StartsWith("#")) { string[] h = line.Substring(1).Split('|'); b.Program = h[0]; if (h.Length > 1) b.Date = h[1]; }
                else if (line.Trim().Length > 0) (Fields(line) == null ? b.Unknown : b.Lines).Add(line);
            }
            if (b.Program.Trim().Length == 0) b.Program = L.T("Unknown program", "Programme inconnu");
            return b;
        }

        static void Measure(QBatch b)
        {
            foreach (string l in b.Lines)
            {
                string[] f = Fields(l);
                if (f[0] != "F") continue;
                long s = 0;
                bool noted = f.Length > 3 && long.TryParse(f[3], NumberStyles.None, CultureInfo.InvariantCulture, out s);
                if (!Directory.Exists(f[2].Substring(0, 3))) { b.Offline = f[2].Substring(0, 2); b.Size += s; continue; }
                if (!Fs.Exists(f[2])) { if (Fs.ComesAtRestart(f[2])) b.Waiting = true; else b.Missing = true; continue; }
                b.Size += noted ? s : Disk.SizeOf(f[2], CancellationToken.None);   // sans taille : lots créés par une version précédente
            }
        }

        public static List<QBatch> List()
        {
            var list = new List<QBatch>();
            if (Directory.Exists(Cleaner.BatchesDir))
                foreach (string d in Directory.GetDirectories(Cleaner.BatchesDir))
                    try { QBatch b = Read(Path.GetFileName(d), d); if (b != null) list.Add(b); } catch { }
            if (Cleaner.ScanDrives) FromDrives(list);
            list = list.Where(b => b.Lines.Count + b.Unknown.Count > 0).ToList();   // suppression définitive : rien à restaurer ni à vider
            foreach (QBatch b in list) try { Measure(b); } catch { }
            return list.OrderByDescending(b => b.Id, StringComparer.Ordinal).ToList();
        }

        // L'appli a pu être déplacée sans son dossier Exile-Data, ou ce dossier supprimé : les fichiers en quarantaine deviendraient
        // invisibles tout en occupant le disque. On les retrouve donc sur les disques eux-mêmes.
        static void FromDrives(List<QBatch> list)
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
                try
                {
                    if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue;
                    foreach (string dir in Cleaner.QuarantineNames.Select(n => Path.Combine(d.Name, n)).Where(Directory.Exists).SelectMany(r => Directory.GetDirectories(r)))
                    {
                        string id = Path.GetFileName(dir), side = Path.Combine(dir, Cleaner.Side);
                        DateTime when;
                        if (id.Length < 15 || !DateTime.TryParseExact(id.Substring(0, 15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) continue;
                        QBatch known = list.FirstOrDefault(b => b.Id == id), found = Read(id, side);
                        if (known != null)
                        {
                            if (known.FromDrive && found != null) known.Lines.AddRange(found.Lines.Where(l => !known.Lines.Contains(l)));   // lot réparti sur deux disques
                            else if (!known.FromDrive && found == null) Mirror(id, known.Dir);   // lot d'une version précédente : on ajoute la copie
                            continue;
                        }
                        if (found == null)   // aucune note nulle part : on peut au moins montrer ce qui occupe le disque
                        {
                            found = new QBatch { Id = id, Dir = side, Program = L.T("Unknown program", "Programme inconnu"), Date = when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) };
                            foreach (FsItem it in Fs.List(dir)) if (it.Name != Cleaner.Side) found.Lines.Add("F||" + it.Path);
                        }
                        found.FromDrive = true;
                        list.Add(found);
                    }
                }
                catch { }
        }

        // Copie le manifeste et les sauvegardes du registre à côté des fichiers, sur chaque disque concerné.
        internal static void Mirror(string id, string batchDir)
        {
            try
            {
                QBatch b = Read(id, batchDir);
                foreach (string q in Folders(b))
                {
                    if (!Directory.Exists(q)) continue;
                    string side = Path.Combine(q, Cleaner.Side);
                    Directory.CreateDirectory(side);
                    foreach (string f in Directory.GetFiles(batchDir)) File.Copy(f, Path.Combine(side, Path.GetFileName(f)), true);
                }
            }
            catch { }
        }

        // Dossiers de quarantaine de ce lot ("C:\Exile-Quarantine\<lot>", un par disque).
        static List<string> Folders(QBatch b)
        {
            return b.Lines.Select(Fields).Where(f => f[0] == "F" && Inside(b, f[2])).Select(f => f[2].Substring(0, 3) + Top(f[2]) + "\\" + b.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string Top(string path) { return path.Substring(3).Split('\\')[0]; }

        // Garde : on ne déplace et n'efface que ce qui est dans le dossier de CE lot, quoi que dise le manifeste. Une ligne coupée après
        // "C:\Exile-Quarantine\" désignerait sinon tous les lots à la fois.
        static bool Inside(QBatch b, string path)
        {
            if (path.Length < 4 || path[1] != ':' || path.Contains("\\..")) return false;
            string pre = path.Substring(0, 3) + Top(path) + "\\" + b.Id + "\\";
            if (b.Id.Length == 0 || !Cleaner.IsQuarantine(Top(path)) || !path.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) return false;
            string first = path.Substring(pre.Length).Trim('\\', ' ', '.').Split('\\')[0];
            return first.Length > 0 && !first.Equals(Cleaner.Side, StringComparison.OrdinalIgnoreCase);
        }

        static void Check(QBatch b, string path)
        {
            if (!Inside(b, path)) throw new IOException(L.T("not inside this quarantine, left alone", "hors de cette quarantaine, laissé intact") + " (" + path + ")");
            if (!Directory.Exists(path.Substring(0, 3))) throw new IOException(string.Format(L.T("drive {0} is not connected", "le disque {0} n'est pas branché"), path.Substring(0, 2)));
        }

        // Les sauvegardes sont dans le dossier du lot. Si l'appli a été déplacée depuis, le chemin noté n'est plus bon, pas le nom.
        static string Backup(QBatch b, string noted)
        {
            string near = Path.Combine(b.Dir, Path.GetFileName(noted));
            return File.Exists(near) ? near : noted;
        }

        // Des fichiers de ce lot sont encore à leur place, et Windows les amènera ici au prochain démarrage. D'ici là on ne touche pas au lot :
        // le vider ferait échouer ce déplacement sans rien dire, le remettre serait défait au démarrage. Relu à chaque fois, jamais mémorisé.
        static bool Waits(QBatch b) { return b.Lines.Select(Fields).Any(f => f[0] == "F" && !Fs.Exists(f[2]) && Fs.ComesAtRestart(f[2])); }
        static List<string> RestartFirst(QBatch b) { return new List<string> { b.Program + " : " + L.T("Restart the computer to finish", "Redémarre l'ordinateur pour finir") }; }

        // Remet les éléments à leur place d'origine. Retourne les erreurs (liste vide = tout restauré).
        public static List<string> Restore(QBatch b)
        {
            if (Waits(b)) return RestartFirst(b);
            var errors = new List<string>();
            var remaining = new List<string>();
            foreach (string l in Enumerable.Reverse(b.Lines))   // ordre inverse du nettoyage : fichiers d'abord, services à la fin
            {
                string[] f = Fields(l);
                try
                {
                    string o;
                    if (f[0] == "F")
                    {
                        string orig = f[1], q = f[2];
                        Check(b, q);
                        if (orig.Length == 0) throw new IOException(L.T("its original place is unknown: open the quarantine folder to take it back yourself", "sa place d'origine est inconnue : ouvre le dossier de quarantaine pour le reprendre toi-même") + " (" + q + ")");
                        if (!Fs.Exists(q)) throw new IOException(L.T("no longer in quarantine", "n'est plus en quarantaine"));
                        if (Fs.Exists(orig)) throw new IOException(L.T("something already exists at the original place", "un élément existe déjà à l'emplacement d'origine"));
                        Directory.CreateDirectory(Path.GetDirectoryName(orig));
                        string real = Cleaner.Place(orig);
                        if (Directory.Exists(q)) Directory.Move(q, real); else File.Move(q, real);
                        Cleaner.Log("RESTORE", orig);
                    }
                    else if (f[0] == "R")
                    {
                        if (Cleaner.Exec("reg.exe", "import \"" + Backup(b, f[1]) + "\" /reg:64", out o) != 0) throw new IOException(o.Trim());
                        Cleaner.Log("REG RESTORE", f[1]);
                    }
                    else if (f[0] == "V") { Cleaner.RestoreValue(f); Cleaner.Log("REG VALUE RESTORE", f[1] + "\\" + f[2]); }
                    else if (f[0] == "T")
                    {
                        if (Cleaner.Exec("schtasks.exe", "/Create /TN \"" + f[1] + "\" /XML \"" + Backup(b, f[2]) + "\" /F", out o) != 0) throw new IOException(o.Trim());
                        Cleaner.Log("TASK RESTORE", f[1]);
                    }
                }
                catch (Exception ex) { errors.Add((f[1].Length > 0 ? f[1] + " : " : "") + ex.Message); remaining.Insert(0, l); }
            }
            if (b.Unknown.Count > 0) { remaining.AddRange(b.Unknown); errors.Add(Damaged(b)); }
            Finish(b, remaining);
            return errors;
        }

        static string Damaged(QBatch b)
        {
            return L.Count(b.Unknown.Count, "line of its list is damaged and was kept as is", "lines of its list are damaged and were kept as is", "ligne de sa liste est abîmée et a été gardée telle quelle", "lignes de sa liste sont abîmées et ont été gardées telles quelles") + " (" + Path.Combine(b.Dir, "manifest.txt") + ")";
        }

        // Supprime DÉFINITIVEMENT le contenu de la quarantaine (c'est là que l'espace disque est vraiment libéré).
        public static List<string> Purge(QBatch b, Action<string> progress)
        {
            if (Waits(b)) return RestartFirst(b);
            var errors = new List<string>();
            var remaining = new List<string>();
            foreach (string l in b.Lines)
            {
                string[] f = Fields(l);
                if (f[0] != "F") continue;
                try
                {
                    Check(b, f[2]);
                    if (progress != null) progress(f[1].Length > 0 ? f[1] : f[2]);
                    Cleaner.DeleteTree(f[2]);
                    Cleaner.Log("PURGE", f[2]);
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                    bool there = false; try { there = Inside(b, f[2]) && Fs.Exists(f[2]); } catch { }
                    remaining.Add(there ? "F|" + f[1] + "|" + f[2] + "|" + Disk.SizeOf(f[2], CancellationToken.None).ToString(CultureInfo.InvariantCulture) : l);   // vidé en partie : ce qu'il en reste
                }
            }
            // Une ligne abîmée désignait peut-être un fichier : tant que le dossier du lot n'est pas vide, on la garde et on le dit.
            if (b.Unknown.Count > 0 && Drives().SelectMany(d => Cleaner.QuarantineNames.Select(n => d + n + "\\" + b.Id)).Any(q => Others(q, remaining)))
            { errors.Add(Damaged(b)); remaining.AddRange(b.Unknown); }
            if (remaining.Count > 0) remaining.AddRange(b.Lines.Where(l => !l.StartsWith("F|")));   // échec partiel : on garde aussi les sauvegardes
            Finish(b, remaining);
            return errors;
        }

        static IEnumerable<string> Drives() { return DriveInfo.GetDrives().Where(d => { try { return d.IsReady; } catch { return false; } }).Select(d => d.Name); }
        static bool Others(string q, List<string> known) { return Directory.Exists(q) && Fs.List(q).Any(i => i.Name != Cleaner.Side && !known.Any(l => l.Contains(i.Path + "|"))); }

        static void Finish(QBatch b, List<string> remaining)
        {
            List<string> folders = Folders(b);
            string[] text = new[] { "#" + b.Program + "|" + b.Date }.Concat(remaining).ToArray();
            try
            {
                if (remaining.Count == 0) { if (Directory.Exists(b.Dir)) Fs.Delete(b.Dir); }
                else { Directory.CreateDirectory(b.Dir); File.WriteAllLines(Path.Combine(b.Dir, "manifest.txt"), text, Encoding.UTF8); }
            }
            catch (Exception ex) { Cleaner.Log("ERROR", "manifest: " + ex.Message); }
            foreach (string q in folders)   // retire les dossiers de quarantaine devenus vides
                try
                {
                    if (!Directory.Exists(q)) continue;
                    string side = Path.Combine(q, Cleaner.Side), root = Path.GetDirectoryName(q);
                    if (remaining.Any(l => l.IndexOf("|" + q + "\\", StringComparison.OrdinalIgnoreCase) >= 0)) { Directory.CreateDirectory(side); File.WriteAllLines(Path.Combine(side, "manifest.txt"), text, Encoding.UTF8); continue; }
                    if (Fs.List(q).Any(i => i.Name != Cleaner.Side)) continue;
                    if (Directory.Exists(side)) Fs.Delete(side);
                    Directory.Delete(q);
                    if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
                }
                catch { }
        }
    }
}
