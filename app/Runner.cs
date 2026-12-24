// Exile - lancer un désinstalleur et savoir quand il a VRAIMENT fini. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Exile
{
    class UninstallCommand
    {
        public string Exe = "", Args = "";
        public bool Quiet;        // ne posera pas de question
        public bool ViaLauncher;  // "steam://...", "com.epicgames.launcher://..." : le lanceur s'en occupe, l'exe rend la main aussitôt
        public string Shown { get { return (Exe.Contains(" ") ? "\"" + Exe + "\"" : Exe) + (Args.Length > 0 ? " " + Args : ""); } }

        // Le registre contient souvent un chemin avec espaces SANS guillemets : C:\Program Files\Foo\unins.exe /x
        // cmd.exe chercherait alors "C:\Program". On allonge le chemin espace par espace jusqu'à tomber sur un fichier qui existe,
        // comme le fait Windows lui-même.
        public static void Split(string raw, out string exe, out string args)
        {
            string s = Environment.ExpandEnvironmentVariables((raw ?? "").Trim());
            exe = s; args = "";
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end > 0) { exe = s.Substring(1, end - 1); args = s.Substring(end + 1).Trim(); }
                return;
            }
            for (int i = s.IndexOf(' '); ; i = s.IndexOf(' ', i + 1))
            {
                string part = i < 0 ? s : s.Substring(0, i);
                string hit = File.Exists(part) ? part : File.Exists(part + ".exe") ? part + ".exe" : null;
                if (hit != null) { exe = hit; args = i < 0 ? "" : s.Substring(i + 1).Trim(); return; }
                if (i < 0) break;
            }
            // fichier introuvable tel quel (ex. "MsiExec.exe /X{...}", résolu par le PATH) : le premier mot, ou jusqu'à ".exe"
            Match m = Regex.Match(s, @"^(.*?\.(exe|bat|cmd|com))(\s+(.*))?$", RegexOptions.IgnoreCase);
            if (m.Success) { exe = m.Groups[1].Value; args = m.Groups[4].Value.Trim(); return; }
            int sp = s.IndexOf(' ');
            if (sp > 0) { exe = s.Substring(0, sp); args = s.Substring(sp + 1).Trim(); }
        }

        public static UninstallCommand For(Prog p, bool quiet)
        {
            var c = new UninstallCommand();
            if (p.IsStore)
            {
                c.Exe = "powershell.exe"; c.Quiet = true;
                c.Args = "-NoProfile -NonInteractive -Command \"try { Remove-AppxPackage -Package '" + p.StoreFull.Replace("'", "''") +
                         "' -ErrorAction Stop } catch { Write-Output $_.Exception.Message; exit 1 }\"";
                return c;
            }
            string raw = quiet && p.QuietUninstall.Length > 0 ? p.QuietUninstall : p.Uninstall.Length > 0 ? p.Uninstall : p.QuietUninstall;
            c.Quiet = raw == p.QuietUninstall && raw.Length > 0;
            Split(raw, out c.Exe, out c.Args);
            if (Sys.BaseOf(c.Exe).Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            {
                // Beaucoup de MSI déclarent "/I{code}", qui ouvre "Modifier / Réparer" au lieu de désinstaller.
                c.Args = Regex.Replace(c.Args, @"/I\s*(?=\{)", "/X", RegexOptions.IgnoreCase);
                if (quiet && !Regex.IsMatch(c.Args, @"/(q|passive)", RegexOptions.IgnoreCase)) { c.Args += " /passive /norestart"; c.Quiet = true; }
            }
            else if (quiet && !c.Quiet && Blocker.IsEdge(p))   // Edge ne déclare pas son mode silencieux ; ses favoris et mots de passe ne sont effacés que par "--delete-profile"
            {
                if (c.Args.IndexOf("--force-uninstall", StringComparison.OrdinalIgnoreCase) < 0) c.Args = (c.Args + " --force-uninstall").Trim();
                c.Quiet = true;
            }
            else if (quiet && !c.Quiet && !raw.Contains("://"))
            {
                string sw = SilentSwitch(c.Exe);
                if (sw.Length > 0) { c.Args = (c.Args + " " + sw).Trim(); c.Quiet = true; }
            }
            c.ViaLauncher = raw.Contains("://");
            return c;
        }

        static readonly Dictionary<string, string> silent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Beaucoup de programmes ne déclarent pas de mode silencieux alors que leur désinstalleur en a un. On ne s'en sert que pour les deux
        // outils les plus répandus, reconnus à coup sûr : Inno Setup (unins000.exe et son unins000.dat) et NSIS (signature dans le fichier).
        static string SilentSwitch(string exe)
        {
            lock (silent)
            {
                string found;
                if (silent.TryGetValue(exe, out found)) return found;
                found = "";
                try
                {
                    if (Regex.IsMatch(Sys.NameOf(exe), @"^unins\d{3}\.exe$", RegexOptions.IgnoreCase) && File.Exists(exe.Substring(0, exe.Length - 4) + ".dat")) found = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
                    else if (Sys.ExtOf(exe) == ".exe" && File.Exists(exe))
                        using (FileStream f = File.OpenRead(exe))
                        {
                            var b = new byte[1 << 19];
                            int n = f.Read(b, 0, b.Length);
                            if (Encoding.ASCII.GetString(b, 0, n).Contains("NullsoftInst")) found = "/S";
                        }
                }
                catch { }
                silent[exe] = found;
                return found;
            }
        }

        // Le désinstalleur existe-t-il ? (sinon : proposer la suppression forcée au lieu d'échouer)
        public bool Missing { get { return Exe.Length == 0 || (Exe.Contains("\\") ? !File.Exists(Exe) : Sys.Find(Exe) == null); } }
    }

    static class Runner
    {
        // Un désinstalleur NSIS se copie dans Temp, relance cette copie et se termine aussitôt : attendre le premier processus
        // ferait croire que c'est fini. On range donc le désinstalleur dans un "job" Windows, qui contient aussi tous ses descendants.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(IntPtr job, int cls, out JobInfo info, int len, IntPtr ret);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [StructLayout(LayoutKind.Sequential)]
        struct JobInfo { public long UserTime, KernelTime, PeriodUser, PeriodKernel; public uint PageFaults, Total, Active, Terminated; }

        static int Active(IntPtr job)
        {
            JobInfo i;
            return QueryInformationJobObject(job, 1, out i, Marshal.SizeOf(typeof(JobInfo)), IntPtr.Zero) ? (int)i.Active : 0;
        }

        // Bloque jusqu'à la fin de la désinstallation. 'finished' passe à true quand l'utilisateur dit lui-même que c'est terminé.
        public static int Run(Prog p, UninstallCommand c, Func<bool> finished, out string output)
        {
            output = "";
            if (Blocker.TestRoot.Length > 0 && Blocker.IsEdge(p) && p.Hive != Microsoft.Win32.RegistryHive.CurrentUser) throw new InvalidOperationException("test : le vrai Edge ne se touche pas");
            string full = Sys.Find(c.Exe);
            if (full == null) throw new FileNotFoundException(string.Format(L.T("{0} was not found", "{0} est introuvable"), c.Exe));
            var psi = new ProcessStartInfo(full, c.Args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;   // pas de console noire ; les fenêtres du désinstalleur s'affichent normalement
            psi.WorkingDirectory = Environment.SystemDirectory;   // surtout pas le dossier du programme : il serait verrouillé
            psi.RedirectStandardOutput = p.IsStore;
            string ext = Sys.ExtOf(full);
            Match url = Regex.Match(c.Args, @"[A-Za-z][\w.+-]*://[^\s""]+");
            // Lanceur (Steam...) : ouvert par l'Explorateur, il démarre avec les droits normaux de l'utilisateur et non en administrateur.
            if (c.ViaLauncher && url.Success) { psi.FileName = Sys.Find("explorer.exe"); psi.Arguments = "\"" + url.Value + "\""; }
            else if (ext == ".msi") { psi.FileName = Sys.Find("msiexec.exe"); psi.Arguments = "/x \"" + full + "\" " + c.Args; }
            else if (ext == ".vbs" || ext == ".js" || ext == ".wsf") { psi.FileName = Sys.Find("wscript.exe"); psi.Arguments = "\"" + full + "\" " + c.Args; }
            else if (ext == ".ps1") { psi.FileName = Sys.Find("powershell.exe"); psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + full + "\" " + c.Args; }
            else if (ext == ".bat" || ext == ".cmd") { psi.FileName = Sys.Find("cmd.exe"); psi.Arguments = "/s /c \"\"" + full + "\" " + c.Args + "\""; }

            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            try
            {
                using (Process pr = Process.Start(psi))
                {
                    try { AssignProcessToJobObject(job, pr.Handle); } catch { }
                    if (p.IsStore) output = pr.StandardOutput.ReadToEnd().Trim();
                    DateTime? gone = null, idle = null;
                    while (true)
                    {
                        if (finished()) return pr.HasExited ? pr.ExitCode : 0;
                        bool busy = !pr.HasExited || Active(job) > 0;
                        if (!Programs.EntryExists(p)) { if (gone == null) gone = DateTime.Now; } else gone = null;
                        if (!busy && idle == null) idle = DateTime.Now;
                        // tout est fermé : fini, sauf si un lanceur (Steam, Epic...) travaille encore de son côté
                        if (!busy && (gone != null || !c.ViaLauncher)) return pr.ExitCode;
                        // l'entrée a disparu mais un processus reste (page web "au revoir", mise à jour...) : on n'attend pas indéfiniment
                        if (gone != null && c.ViaLauncher && (DateTime.Now - gone.Value).TotalSeconds > 5) return 0;   // un lanceur, lui, reste ouvert : c'est normal
                        if (gone != null && (DateTime.Now - gone.Value).TotalSeconds > 25 && pr.HasExited) return pr.ExitCode;
                        Thread.Sleep(400);
                    }
                }
            }
            finally { CloseHandle(job); }   // sans limite posée sur le job, fermer la poignée ne tue rien
        }

        // Point de restauration Windows. Retourne null si créé, sinon la raison (protection désactivée, moins de 24 h depuis le dernier...).
        public static string CreateRestorePoint(string name)
        {
            string safe = Regex.Replace(name, "[^\\w .-]", " ");
            string script = "$ErrorActionPreference='Stop'; try { Checkpoint-Computer -Description 'Exile - " + safe +
                "' -RestorePointType APPLICATION_UNINSTALL -WarningVariable w -WarningAction SilentlyContinue; if ($w) { 'EX-LIMIT' } else { 'EX-OK' } } catch { 'EX-ERR ' + $_.Exception.Message }";
            string o;
            Cleaner.Exec("powershell.exe", "-NoProfile -NonInteractive -Command \"" + script + "\"", out o, 180000);
            if (o.Contains("EX-OK")) { Cleaner.Log("RESTORE POINT", name); return null; }
            if (o.Contains("EX-LIMIT")) return L.T("Windows only makes one restore point per 24 hours, and there is already a recent one.", "Windows ne crée qu'un point de restauration par 24 heures, et il y en a déjà un récent.");
            int i = o.IndexOf("EX-ERR", StringComparison.Ordinal);
            return (i >= 0 ? o.Substring(i + 6) : o).Trim();
        }
    }

    // ---------------------------------------------------------------- Programmes en cours d'exécution
    static class Procs
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref uint size);

        public static string PathOf(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION : marche aussi entre 32 et 64 bits
            if (h == IntPtr.Zero) return "";
            try { var sb = new StringBuilder(2048); uint n = 2048; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : ""; }
            finally { CloseHandle(h); }
        }

        // Processus dont l'exécutable est dans l'un de ces dossiers (ou est l'un de ces fichiers).
        public static List<Process> Under(IEnumerable<string> paths)
        {
            var roots = new List<string>();
            foreach (string f in paths)
            {
                if (string.IsNullOrEmpty(f)) continue;
                roots.Add(f.TrimEnd('\\'));
                string real = Locator.RealPath(f).TrimEnd('\\');
                if (!roots.Contains(real)) roots.Add(real);
            }
            var res = new List<Process>();
            int me = Process.GetCurrentProcess().Id;
            foreach (Process pr in Process.GetProcesses())
            {
                string exe = pr.Id == me || pr.Id <= 4 ? "" : PathOf(pr.Id);
                if (exe.Length > 0 && roots.Any(r => exe.Equals(r, StringComparison.OrdinalIgnoreCase) || exe.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))) res.Add(pr);
                else pr.Dispose();
            }
            return res;
        }

        // Un programme de ce dossier a-t-il une fenêtre ouverte ? (Edge garde des processus invisibles même fermé)
        public static bool HasWindow(string folder)
        {
            bool any = false;
            foreach (Process p in Under(new[] { folder })) { try { any |= p.MainWindowHandle != IntPtr.Zero; } catch { } p.Dispose(); }
            return any;
        }

        // Demande poliment la fermeture, puis force au bout de 4 secondes.
        public static void Close(List<Process> list)
        {
            foreach (Process p in list) try { p.CloseMainWindow(); } catch { }
            DateTime end = DateTime.Now.AddSeconds(4);
            foreach (Process p in list)
                try { int ms = (int)Math.Max(0, (end - DateTime.Now).TotalMilliseconds); if (!p.WaitForExit(ms)) { p.Kill(); p.WaitForExit(3000); } } catch { }
        }
    }

    // ---------------------------------------------------------------- Mode chasseur : quel programme possède cette fenêtre ?
    static class Hunter
    {
        [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);

        public static string ExeUnderCursor()
        {
            Point p;
            if (!GetCursorPos(out p)) return "";
            IntPtr root = GetAncestor(WindowFromPoint(p), 2);
            int pid;
            GetWindowThreadProcessId(root, out pid);
            if (pid == 0 || pid == Process.GetCurrentProcess().Id) return "";
            string exe = Procs.PathOf(pid);
            if (Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                // appli du Store : la fenêtre appartient à un hôte de Windows, l'appli est dans une fenêtre enfant
                int inner = 0;
                EnumChildWindows(root, delegate(IntPtr h, IntPtr l) { int q; GetWindowThreadProcessId(h, out q); if (q != pid) { inner = q; return false; } return true; }, IntPtr.Zero);
                if (inner != 0) exe = Procs.PathOf(inner);
            }
            return exe;
        }

        public static Prog Match(string exe, IEnumerable<Prog> all)
        {
            if (exe.Length == 0) return null;
            Prog best = null; int len = 0;
            foreach (Prog p in all)
                foreach (string f in new[] { p.Folder, p.Location })
                {
                    string d = (f ?? "").Trim('"', ' ').TrimEnd('\\');
                    if (d.Length <= len || Programs.IsBroadDir(d)) continue;
                    string real = Locator.RealPath(d).TrimEnd('\\');
                    if (exe.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase) || exe.StartsWith(real + "\\", StringComparison.OrdinalIgnoreCase)) { best = p; len = d.Length; }
                }
            if (best != null) return best;
            string n = IconResolver.Norm(Sys.BaseOf(exe));   // dossier inconnu : l'icône ou le nom peuvent suffire
            return all.FirstOrDefault(p => p.IconPath.Equals(exe, StringComparison.OrdinalIgnoreCase)) ?? (n.Length >= 4 ? all.FirstOrDefault(p => IconResolver.Norm(p.Name) == n) : null);
        }
    }
}
