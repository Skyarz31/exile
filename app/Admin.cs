// Exile - droits administrateur, seulement quand il en faut. Compatible C# 5.
//
// L'appli s'ouvre sans rien demander : lire la liste, mesurer les disques ou changer un réglage n'exige aucun droit. Dès qu'une action
// touche au système, l'appli se relance avec l'accord de Windows (une seule fenêtre UAC) et reprend là où elle en était.
// Ce qui est transmis au nouveau processus ne fait qu'ouvrir la bonne page et la bonne confirmation : rien n'est retiré sans ton clic.
// Seule exception, "edgeout" : la question a été posée juste avant, et ne vaut que pour un Edge déjà bloqué.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Windows.Threading;

namespace Exile
{
    // Ce qu'il faut reprendre après le redémarrage : une action, sa page, et ce sur quoi elle porte (programmes, chemin, lots).
    class Resume
    {
        public string Verb = "", Page = "programs";
        public List<string> Ids = new List<string>();

        const int MaxLength = 20000;   // une ligne de commande est limitée à 32 000 caractères

        public string Encode()
        {
            string s = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", new[] { Verb, Page }.Concat(Ids).ToArray())));
            return s.Length <= MaxLength ? s : new Resume { Page = Page }.Encode();   // sélection énorme : on rouvre au moins la bonne page
        }

        // null si le texte est absent ou abîmé.
        public static Resume Decode(string text)
        {
            try
            {
                string[] l = Encoding.UTF8.GetString(Convert.FromBase64String(text)).Split('\n');
                return l.Length < 2 ? null : new Resume { Verb = l[0], Page = l[1], Ids = l.Skip(2).ToList() };
            }
            catch { return null; }
        }
    }

    static class Admin
    {
        public static bool Enforce;   // activé par App.Main uniquement : les tests tournent sans droits, sur leurs propres fichiers
        public static readonly bool Is = Check();

        static bool Check()
        {
            try { using (WindowsIdentity me = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        public static bool Missing { get { return Enforce && !Is; } }

        // Relance l'appli avec les droits. false : l'utilisateur a refusé, ou Windows n'a pas pu.
        public static bool Restart(Resume r, out string error)
        {
            error = null;
            try
            {
                var psi = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--wait-pid " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + " --resume " + r.Encode());
                psi.UseShellExecute = true; psi.Verb = "runas";
                using (Process.Start(psi)) { }
                return true;
            }
            catch (Win32Exception ex) { if (ex.NativeErrorCode != 1223) error = ex.Message; return false; }   // 1223 : "Non" dans la fenêtre de Windows
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static string Argument(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : "";
        }

        // Attend la fin de l'ancien processus (redémarrage avec les droits, ou après une mise à jour).
        public static void WaitFor(string pid)
        {
            int id;
            if (!int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out id)) return;
            try { using (Process old = Process.GetProcessById(id)) old.WaitForExit(15000); } catch { }
        }
    }

    partial class MainWindow
    {
        Resume pending;   // à reprendre dès que la liste est lue
        public Resume Pending { set { pending = value; if (value != null && Array.IndexOf(Order, value.Page) >= 0) Go(value.Page); } }

        // Vrai si l'action doit s'arrêter ici : il manquait les droits, l'appli redémarre (ou l'utilisateur a refusé).
        // verb : "" pour simplement rouvrir la page.
        public bool NeedAdmin(string verb, string onPage, IEnumerable<string> ids)
        {
            if (!Admin.Missing) return false;
            string error;
            if (Admin.Restart(new Resume { Verb = verb, Page = onPage, Ids = ids == null ? new List<string>() : ids.ToList() }, out error)) { Close(); return true; }
            Toast.Show(error ?? L.T("Nothing was done: Windows needs your permission for this.", "Rien n'a été fait : Windows a besoin de ton accord pour ça."), error != null);
            return true;
        }
        bool NeedAdmin(string verb, List<Prog> list) { return NeedAdmin(verb, "programs", list.Select(Id)); }

        // Appelé quand la liste des programmes arrive, puis une dernière fois quand elle est complète (applis du Store comprises).
        void TryResume(bool complete)
        {
            Resume r = pending;
            if (r == null || Busy) return;
            bool programs = r.Verb == "uninstall" || r.Verb == "force" || r.Verb == "move" || r.Verb == "back" || r.Verb == "block";
            List<Prog> found = programs ? All.Where(p => r.Ids.Contains(Id(p))).ToList() : new List<Prog>();
            if (!complete && (programs ? found.Count < r.Ids.Count : r.Verb == "discard" || r.Verb == "name")) return;   // ces actions ont besoin de la liste
            pending = null;
            if (programs)
            {
                if (found.Count == 0) return;
                if (found.Count == 1) Get<ProgramsPage>().Select(found[0]); else Get<ProgramsPage>().Tick(found);
            }
            string first = r.Ids.Count > 0 ? r.Ids[0] : "";
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                switch (r.Verb)
                {
                    case "uninstall": Uninstall(found, false); break;
                    case "force": Uninstall(found, true); break;
                    case "move": Move(found); break;
                    case "back": { string link = Mover.FolderOf(found[0]); if (link != null && Mover.IsMoved(link)) MoveBack(found[0], link); break; }
                    case "block": Block(found[0]); break;
                    case "edge": BlockEdge(); break;
                    case "edgeout": ResumeEdgeOut(); break;
                    case "room": Get<DiskPage>().OpenRoom(); break;
                    case "discard": if (Fs.Exists(first)) Discard(first); break;
                    case "name": ScanByName(); break;
                    case "purge": Get<CleanupPage>().Resume(r.Ids); break;
                    default: Toast.Show(L.T("Windows gave its permission: you can go on.", "Windows a donné son accord : tu peux continuer.")); break;
                }
            }));
        }
    }
}
