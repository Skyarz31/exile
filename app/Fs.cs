// Exile - accès aux fichiers "bas niveau" : chemins longs, liens, fichiers OneDrive. Compatible C# 5.
//
// POURQUOI ne pas se contenter de System.IO :
//  - les chemins de plus de 260 caractères y échouent (tailles sous-estimées, dossiers impossibles à supprimer) ;
//  - EnumerateFileSystemInfos(AllDirectories) TRAVERSE les jonctions : une suppression ou un changement d'attributs
//    pouvait donc toucher des fichiers situés ailleurs ;
//  - tout point d'analyse était ignoré, or les dossiers OneDrive en sont aussi : ils manquaient dans l'analyse du disque.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Exile
{
    struct FsItem
    {
        public string Name, Path;
        public bool IsDir;
        public bool IsLink;     // jonction ou lien symbolique : on ne le suit jamais
        public long Time;       // création ou dernière écriture, la plus récente (FILETIME UTC)
        public long Size;       // octets réellement sur ce disque (0 pour un fichier resté "en ligne" dans OneDrive)
    }

    static class Fs
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FindData
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alternate;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "FindFirstFileExW")]
        static extern IntPtr FindFirstFileEx(string name, int infoLevel, out FindData data, int searchOp, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "FindNextFileW")]
        static extern bool FindNextFile(IntPtr h, out FindData data);
        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "DeleteFileW")]
        static extern bool DeleteFileNative(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RemoveDirectoryW")]
        static extern bool RemoveDirectoryNative(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetFileAttributesW")]
        static extern bool SetAttributesNative(string path, uint attributes);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
        static extern uint GetAttributesNative(string path);

        const uint AttrDirectory = 0x10, AttrReparse = 0x400, AttrOffline = 0x1000, AttrRecall = 0x400000, AttrNormal = 0x80;
        static readonly IntPtr Invalid = new IntPtr(-1);

        // Forme "\\?\" : lève la limite des 260 caractères.
        public static string Long(string path)
        {
            if (path.StartsWith(@"\\?\")) return path;
            if (path.StartsWith(@"\\")) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        public static bool Exists(string path)
        {
            return !string.IsNullOrEmpty(path) && GetAttributesNative(Long(path)) != 0xFFFFFFFF;
        }

        // Un lien (jonction, lien symbolique) est un point d'analyse dont l'étiquette a le bit "remplace un nom".
        // Les fichiers OneDrive, compressés ou dédupliqués ont une étiquette sans ce bit : ce sont de vrais fichiers.
        static bool TagIsLink(uint attributes, uint tag) { return (attributes & AttrReparse) != 0 && (tag & 0x20000000) != 0; }

        public static bool IsLink(string path)
        {
            FindData d;
            IntPtr h = FindFirstFileEx(Long(path.TrimEnd('\\')), 1, out d, 0, IntPtr.Zero, 0);
            if (h == Invalid) return false;
            FindClose(h);
            return TagIsLink(d.Attributes, d.Reserved0);
        }

        static long Ft(System.Runtime.InteropServices.ComTypes.FILETIME t) { return ((long)t.dwHighDateTime << 32) | (uint)t.dwLowDateTime; }

        // Contenu direct d'un dossier. 'denied' vaut true si Windows a refusé l'accès.
        public static List<FsItem> List(string dir, out bool denied)
        {
            denied = false;
            var res = new List<FsItem>();
            string baseDir = dir.TrimEnd('\\');
            FindData d;
            IntPtr h = FindFirstFileEx(Long(baseDir) + @"\*", 1, out d, 0, IntPtr.Zero, 2);
            if (h == Invalid) { denied = Marshal.GetLastWin32Error() == 5; return res; }
            try
            {
                do
                {
                    if (d.Name == "." || d.Name == "..") continue;
                    var it = new FsItem { Name = d.Name, Path = baseDir + "\\" + d.Name };
                    it.IsDir = (d.Attributes & AttrDirectory) != 0;
                    it.Time = Math.Max(Ft(d.Created), Ft(d.Written));
                    it.IsLink = TagIsLink(d.Attributes, d.Reserved0);
                    if (!it.IsDir && !it.IsLink && (d.Attributes & (AttrOffline | AttrRecall)) == 0)
                        it.Size = ((long)d.SizeHigh << 32) | d.SizeLow;
                    res.Add(it);
                } while (FindNextFile(h, out d));
            }
            finally { FindClose(h); }
            return res;
        }

        public static List<FsItem> List(string dir) { bool ignored; return List(dir, out ignored); }

        // Supprime un fichier ou un dossier entier. Un lien est retiré SANS toucher à ce qu'il désigne.
        // Continue malgré les échecs, puis signale le premier : on ne laisse pas un dossier à moitié traité sans le dire.
        // force : reprend les droits de ce que Windows refuse de supprimer, si l'appli est en administrateur.
        public static void Delete(string path, bool force = false)
        {
            string error = null;
            DeleteInner(path.TrimEnd('\\'), force, ref error);
            if (error != null) throw new IOException(error);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
        static extern bool MoveFileEx(string from, string to, uint flags);

        // Refusé à cause des droits, et non parce qu'un programme l'utilise ?
        public static bool Denied(string path)
        {
            IntPtr h = CreateFile(Long(path), 0x10000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);   // droit de supprimer, sans rien faire
            if (h == Invalid) return Marshal.GetLastWin32Error() == 5;
            CloseHandle(h);
            return false;
        }

        // Demande à Windows de faire le déplacement ou la suppression au prochain démarrage, avant que quoi que ce soit n'ouvre ces fichiers.
        public static bool MoveAtRestart(string from, string to) { return MoveFileEx(Long(from), Long(to), 4); }

        // Ce que Windows fera au prochain démarrage. Remplaçable par les tests, qui ne laissent rien en attente.
        public static Func<string[]> AtRestartList = delegate
        {
            try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager")) return k == null ? null : k.GetValue("PendingFileRenameOperations") as string[]; }
            catch { return null; }
        };
        // Un déplacement vers ce chemin attend-il le prochain démarrage ?
        public static bool ComesAtRestart(string to)
        {
            string name = @"\??\" + to.TrimEnd('\\');   // précédé de "!" si la destination peut être remplacée
            foreach (string s in AtRestartList() ?? new string[0]) if (s.TrimStart('!').Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static bool DeleteAtRestart(string path)   // le contenu d'abord : Windows ne retire que des dossiers vides
        {
            path = path.TrimEnd('\\');
            uint a = GetAttributesNative(Long(path));
            if (a == 0xFFFFFFFF) return true;
            if (IsLink(path)) return false;
            if ((a & AttrDirectory) != 0)
            {
                bool denied;
                List<FsItem> items = List(path, out denied);
                if (denied) return false;
                foreach (FsItem it in items) if (!DeleteAtRestart(it.Path)) return false;
            }
            return MoveFileEx(Long(path), null, 4);
        }

        static void DeleteInner(string path, bool force, ref string error)
        {
            uint a = GetAttributesNative(Long(path));
            if (a == 0xFFFFFFFF)
            {
                int code = Marshal.GetLastWin32Error();
                if (code != 2 && code != 3 && error == null) error = path + " : " + new Win32Exception(code).Message;   // 2, 3 = déjà parti ; le reste est un vrai échec
                return;
            }
            bool dir = (a & AttrDirectory) != 0;
            if (dir && !IsLink(path))
            {
                bool denied;
                List<FsItem> items = List(path, out denied);
                if (denied && force && Rights.TakeFile(path)) items = List(path);
                foreach (FsItem it in items) DeleteInner(it.Path, force, ref error);
            }
            if ((a & 0x7) != 0) SetAttributesNative(Long(path), dir ? AttrDirectory : AttrNormal);   // lecture seule, caché, système
            bool ok = dir ? RemoveDirectoryNative(Long(path)) : DeleteFileNative(Long(path));
            int why = ok ? 0 : Marshal.GetLastWin32Error();
            if (why == 5 && force && Denied(path) && Rights.TakeFile(path))
            {
                ok = dir ? RemoveDirectoryNative(Long(path)) : DeleteFileNative(Long(path));
                why = ok ? 0 : Marshal.GetLastWin32Error();
            }
            if (!ok && error == null) error = path + " : " + new Win32Exception(why).Message;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        // Crée une jonction. Sans passer par "cmd /c mklink", qui remplacerait un "%TEMP%" présent dans le nom d'un dossier.
        public static void CreateJunction(string link, string target)
        {
            byte[] sub = System.Text.Encoding.Unicode.GetBytes(@"\??\" + target), print = System.Text.Encoding.Unicode.GetBytes(target);
            var data = new byte[16 + sub.Length + 2 + print.Length + 2];
            BitConverter.GetBytes(0xA0000003u).CopyTo(data, 0);   // IO_REPARSE_TAG_MOUNT_POINT
            BitConverter.GetBytes((ushort)(data.Length - 8)).CopyTo(data, 4);
            BitConverter.GetBytes((ushort)sub.Length).CopyTo(data, 10);
            BitConverter.GetBytes((ushort)(sub.Length + 2)).CopyTo(data, 12);
            BitConverter.GetBytes((ushort)print.Length).CopyTo(data, 14);
            sub.CopyTo(data, 16); print.CopyTo(data, 16 + sub.Length + 2);
            Directory.CreateDirectory(link);
            int error = 0;
            IntPtr h = CreateFile(Long(link), 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);   // écriture ; dossier, sans suivre un lien
            if (h == Invalid) error = Marshal.GetLastWin32Error();
            else
            {
                int n;
                if (!DeviceIoControl(h, 0x900A4, data, data.Length, IntPtr.Zero, 0, out n, IntPtr.Zero)) error = Marshal.GetLastWin32Error();   // FSCTL_SET_REPARSE_POINT
                CloseHandle(h);
            }
            if (error == 0) return;
            RemoveDirectoryNative(Long(link));
            throw new Win32Exception(error);
        }

        // Premier fichier ouvert par un programme dans ce dossier (ou ce fichier lui-même), sinon null. Ne regarde que les 'max' premiers.
        public static string FirstLocked(string path, int max)
        {
            var stack = new Stack<string>();
            if (!Directory.Exists(path)) return InUse(path) ? path : null;
            if (IsLink(path)) return null;
            stack.Push(path);
            while (stack.Count > 0)
                foreach (FsItem it in List(stack.Pop()))
                {
                    if (it.IsLink) continue;
                    if (it.IsDir) { stack.Push(it.Path); continue; }
                    if (max-- <= 0) return null;
                    if (InUse(it.Path)) return it.Path;
                }
            return null;
        }
        static bool InUse(string file)
        {
            IntPtr h = CreateFile(Long(file), 0x80000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);   // lecture seule, sans partage : refusé si quelqu'un l'a ouvert
            if (h == Invalid) return Marshal.GetLastWin32Error() == 32;
            CloseHandle(h);
            return false;
        }

        // Tous les fichiers d'un dossier : chemin relatif -> taille. Sert à comparer une copie à son original.
        public static Dictionary<string, long> Map(string root, CancellationToken ct, out bool hasLinks)
        {
            hasLinks = false;
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            string r = root.TrimEnd('\\');
            stack.Push(r);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                bool denied;
                List<FsItem> items = List(dir, out denied);
                if (denied) throw new IOException(dir + " : " + new Win32Exception(5).Message);   // comparer à l'aveugle serait dangereux
                foreach (FsItem it in items)
                {
                    if (it.IsLink) { hasLinks = true; continue; }
                    if (it.IsDir) { stack.Push(it.Path); map[it.Path.Substring(r.Length) + "\\"] = 0; }
                    else map[it.Path.Substring(r.Length)] = it.Size;
                }
            }
            return map;
        }
    }

    // ---------------------------------------------------------------- Outils de Windows et noms de fichiers
    static class Sys
    {
        // Nom d'un fichier, sans jamais échouer : le registre contient parfois des chemins invalides (guillemets au milieu...), sur
        // lesquels Path.GetFileName lève une exception.
        public static string NameOf(string path)
        {
            string p = path ?? "";
            return p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        }
        public static string BaseOf(string path) { string n = NameOf(path); int d = n.LastIndexOf('.'); return d > 0 ? n.Substring(0, d) : n; }
        public static string ExtOf(string path) { string n = NameOf(path); int d = n.LastIndexOf('.'); return d > 0 ? n.Substring(d).ToLowerInvariant() : ""; }

        static string[] dirs;

        // Chemin complet d'un outil de Windows ("reg.exe", "MsiExec.exe"...). Lancé par son seul nom, Windows chercherait d'abord à côté
        // de notre exe : un faux "reg.exe" posé dans Téléchargements serait alors exécuté en administrateur. Retourne null si introuvable.
        public static string Find(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return null;
            if (exe.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return exe;
            if (dirs == null)
            {
                string sys = Environment.SystemDirectory, win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var d = new List<string> { sys, sys + "\\WindowsPowerShell\\v1.0", win };
                try { foreach (string p in (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) ?? "").Split(';')) if (p.Length > 3 && p[1] == ':') d.Add(p.TrimEnd('\\')); } catch { }
                dirs = d.ToArray();
            }
            string name = ExtOf(exe).Length == 0 ? exe + ".exe" : exe;
            foreach (string d in dirs) if (File.Exists(d + "\\" + name)) return d + "\\" + name;
            return null;
        }

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "WTSQuerySessionInformationW")]
        static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);

        // Compte qui a ouvert la session Windows, s'il n'est pas celui de l'appli (l'accord administrateur a été donné avec un autre
        // compte) ; sinon "". Les programmes, réglages et applis du Store vus sont alors ceux de l'autre compte.
        public static string OtherUser()
        {
            try
            {
                IntPtr b; int n;
                if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 5, out b, out n)) return "";
                string user = Marshal.PtrToStringUni(b);
                WTSFreeMemory(b);
                return string.IsNullOrEmpty(user) || user.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase) ? "" : user;
            }
            catch { return ""; }
        }
    }

    // ---------------------------------------------------------------- Scan du disque (lecture seule)
    static class Disk
    {
        // Taille totale d'un dossier, liens non suivis (évite doubles comptages et boucles).
        public static long DirSize(string root, CancellationToken ct)
        {
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) return total;
                foreach (FsItem it in Fs.List(stack.Pop()))
                {
                    if (it.IsLink) continue;
                    if (it.IsDir) stack.Push(it.Path); else total += it.Size;
                }
            }
            return total;
        }

        // Taille d'un élément tel qu'il est stocké : un lien ne pèse rien.
        public static long SizeOf(string path, CancellationToken ct)
        {
            if (Directory.Exists(path)) return Fs.IsLink(path) ? 0 : DirSize(path, ct);
            try { return new FileInfo(path).Length; } catch { return 0; }
        }

        // Taille de chaque enfant direct de 'path', calculée en parallèle.
        // 'biggest' (facultatif) reçoit les plus gros fichiers de toute l'arborescence.
        public static List<Entry> Children(string path, CancellationToken ct, List<Entry> biggest)
        {
            var result = new List<Entry>();
            var dirs = new List<string>();
            var top = new TopFiles(200);
            foreach (FsItem it in Fs.List(path))
            {
                if (it.IsLink) continue;
                if (it.IsDir) dirs.Add(it.Path);
                else { result.Add(new Entry { Path = it.Path, Size = it.Size }); top.Add(it.Path, it.Size); }
            }
            try
            {
                var opts = new System.Threading.Tasks.ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount };
                System.Threading.Tasks.Parallel.ForEach(dirs, opts, d =>
                {
                    long s = 0;
                    var stack = new Stack<string>();
                    stack.Push(d);
                    while (stack.Count > 0 && !ct.IsCancellationRequested)
                        foreach (FsItem it in Fs.List(stack.Pop()))
                        {
                            if (it.IsLink) continue;
                            if (it.IsDir) stack.Push(it.Path);
                            else { s += it.Size; top.Add(it.Path, it.Size); }
                        }
                    lock (result) result.Add(new Entry { Path = d, Size = s, IsDir = true });
                });
            }
            catch (OperationCanceledException) { }
            result.Sort((a, b) => b.Size.CompareTo(a.Size));
            if (biggest != null) biggest.AddRange(top.Sorted());
            return result;
        }

        // Garde seulement les N plus gros fichiers, sans stocker les centaines de milliers d'autres.
        class TopFiles
        {
            readonly int max; readonly List<Entry> items = new List<Entry>(); long floor;
            public TopFiles(int n) { max = n; }
            public void Add(string path, long size)
            {
                if (size <= Interlocked.Read(ref floor)) return;
                lock (items)
                {
                    items.Add(new Entry { Path = path, Size = size });
                    if (items.Count < max * 2) return;
                    items.Sort((a, b) => b.Size.CompareTo(a.Size));
                    items.RemoveRange(max, items.Count - max);
                    Interlocked.Exchange(ref floor, items[max - 1].Size);
                }
            }
            public List<Entry> Sorted() { items.Sort((a, b) => b.Size.CompareTo(a.Size)); if (items.Count > max) items.RemoveRange(max, items.Count - max); return items; }
        }
    }
}
