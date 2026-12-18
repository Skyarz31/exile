// SZ Uninstaller - trouver le dossier d'un programme et le déplacer sans le casser. Compatible C# 5.
//
// Méthode (la même que "Steam Mover" ou "Application Mover") : on COPIE le dossier à son nouvel emplacement, on VÉRIFIE
// que la copie est complète, on met l'ancien dossier de côté, puis on crée une JONCTION (lien) à l'ancien emplacement
// qui pointe vers le nouveau. Le registre, les raccourcis et le programme lui-même continuent donc de fonctionner.
// Si une étape échoue, tout est remis comme avant (seule la copie créée par nous est supprimée).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SZ
{
    static class Mover
    {
        static string WinDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'); } }

        static bool Under(string path, string folder)
        {
            string p = path.TrimEnd('\\'), f = folder.TrimEnd('\\');
            return p.Equals(f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // Dossier "du programme" : InstallLocation, sinon l'emplacement MSI, sinon le dossier de son icône ou de son désinstalleur.
        public static string FolderOf(Prog p)
        {
            if (p.IsFolder) return Directory.Exists(p.Location) ? p.Location.TrimEnd('\\') : null;
            if (p.IsStore) return !string.IsNullOrEmpty(p.Location) && Directory.Exists(p.Location) ? p.Location : null;
            if (!string.IsNullOrEmpty(p.Folder) && Directory.Exists(p.Folder) && !Programs.IsBroadDir(p.Folder) && !Under(p.Folder, WinDir)) return p.Folder.TrimEnd('\\');
            string ue; int ui;
            Programs.ParseIcon("", p.Uninstall, out ue, out ui);
            string msi = "";
            try { msi = IconResolver.MsiLocation(p); } catch { }
            foreach (string c in new[] { p.Location, msi, Programs.DirOf(p.IconPath), Programs.DirOf(ue) })
            {
                string d = (c ?? "").Trim().Trim('"').TrimEnd('\\');
                if (d.Length > 3 && Directory.Exists(d) && !Programs.IsBroadDir(d) && !Under(d, WinDir)) return d;
            }
            return null;
        }

        static bool IsLink(string path)
        {
            try { return (new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0; } catch { return false; }
        }

        // Un lien caché dans le dossier serait perdu par la copie : on refuse plutôt que de risquer de casser le programme.
        static bool HasInnerLink(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                try
                {
                    foreach (string sub in Directory.GetDirectories(d))
                    {
                        if (IsLink(sub)) return true;
                        stack.Push(sub);
                    }
                }
                catch { }
            }
            return false;
        }

        // Retourne null si le dossier peut être déplacé, sinon le message à afficher.
        public static string CanMove(string src)
        {
            if (Programs.IsBroadDir(src) || Under(src, WinDir) || src.IndexOf("\\WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) return L.Get("moveSystem");
            if (IsLink(src)) return string.Format(L.Get("moveAlreadyLink"), src);
            if (HasInnerLink(src)) return L.Get("moveInnerLink");
            return null;
        }

        public static string CheckDestination(string src, string dst)
        {
            if (Under(dst, src)) return L.Get("moveInside");
            try
            {
                if (Directory.Exists(dst) && Directory.EnumerateFileSystemEntries(dst).Any()) return L.Get("moveExists");
                string root = Path.GetPathRoot(dst);
                if (string.IsNullOrEmpty(root) || root.StartsWith("\\\\") || !new DriveInfo(root).IsReady) return L.Get("moveBadDrive");
            }
            catch { return L.Get("moveBadDrive"); }
            return null;
        }

        public static bool SameVolume(string a, string b)
        {
            return string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);
        }

        static void TryDelete(string path)
        {
            try { if (Directory.Exists(path)) Cleaner.DeleteTree(path); } catch { }
        }

        // Déplace src vers dst et laisse une jonction à la place de src. Retourne null si tout s'est bien passé, sinon le message d'erreur.
        // 'warn' reçoit un avertissement non bloquant (ex. ancien dossier impossible à supprimer).
        public static string Move(string src, string dst, Action<string> status, out string warn)
        {
            warn = null;
            src = src.TrimEnd('\\'); dst = dst.TrimEnd('\\');
            string hold = src + ".sz-moving";
            bool same = SameVolume(src, dst);
            Cleaner.Log("MOVE START", src + " -> " + dst);
            try
            {
                if (Directory.Exists(hold)) return string.Format(L.Get("moveHoldExists"), hold);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));

                if (same)
                {
                    // même disque : simple renommage, instantané
                    try { Directory.Move(src, dst); }
                    catch { return L.Get("moveLocked"); }
                }
                else
                {
                    if (status != null) status(L.Get("moveCopying"));
                    // 1re tentative : avec les droits NTFS (DATS). Si la destination les refuse (robocopy peut alors s'arrêter sans erreur
                    // franche), 2e tentative sans les droits (DAT) : les fichiers héritent de ceux du dossier de destination.
                    long a = Disk.DirSize(src, CancellationToken.None);
                    int rc = 0; bool copied = false;
                    foreach (string mode in new[] { "/COPY:DATS", "/COPY:DAT" })
                    {
                        TryDelete(dst);
                        string o;
                        rc = Cleaner.Exec("robocopy.exe", "\"" + src + "\" \"" + dst + "\" /E " + mode + " /DCOPY:DAT /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP", out o);
                        if (rc >= 8) continue;
                        if (status != null) status(L.Get("moveVerifying"));
                        if (Disk.DirSize(dst, CancellationToken.None) == a) { copied = true; break; }   // copie complète : mêmes octets
                    }
                    if (!copied) { TryDelete(dst); return rc >= 8 ? string.Format(L.Get("moveCopyFail"), rc) : L.Get("moveVerify"); }
                    // l'ancien dossier ne peut pas être renommé tant que le programme tourne : on s'arrête là, rien n'a changé
                    try { Directory.Move(src, hold); }
                    catch { TryDelete(dst); return L.Get("moveLocked"); }
                }

                string lo;
                int rl = Cleaner.Exec("cmd.exe", "/c mklink /J \"" + src + "\" \"" + dst + "\"", out lo);
                if (rl != 0 || !Directory.Exists(src))
                {
                    try { if (same) Directory.Move(dst, src); else { Directory.Move(hold, src); TryDelete(dst); } } catch { }
                    return string.Format(L.Get("moveLinkFail"), lo.Trim());
                }
                Cleaner.Log("MOVE OK", src + " => " + dst + " (junction)");

                if (!same)
                {
                    try { Cleaner.DeleteTree(hold); }
                    catch (Exception ex) { warn = string.Format(L.Get("moveLeft"), hold, ex.Message); }
                }
                return null;
            }
            catch (Exception ex)
            {
                Cleaner.Log("MOVE ERROR", ex.Message);
                return ex.Message;
            }
        }
    }
}
