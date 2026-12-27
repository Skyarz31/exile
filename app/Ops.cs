// Exile - enchaînement des opérations : désinstaller, forcer, déplacer, chercher les restes. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Exile
{
    // Choix faits dans la fenêtre de confirmation.
    class UninstallOptions { public bool RestorePoint, Quiet, Permanent, Block; }

    partial class MainWindow
    {
        public static long FreeOn(string root) { try { return new DriveInfo(root).AvailableFreeSpace; } catch { return 0; } }

        // Les applis du Store et les dossiers orphelins n'ont pas de désinstalleur à contourner.
        public static bool CanForce(Prog p) { return !p.IsStore && !p.IsFolder && !p.IsProtected; }

        // Éléments utilisés en ce moment : Windows les retirera au prochain démarrage.
        public static void TellLater(CleanResult r)
        {
            if (r != null && r.Later.Count > 0) Dlg.Show(L.T("Restart the computer to finish", "Redémarre l'ordinateur pour finir"), L.T("These items are in use. Windows will remove them at the next restart. Restart before you install this program again.", "Ces éléments sont en cours d'utilisation. Windows les retirera au prochain redémarrage. Redémarre avant de réinstaller ce programme."), r.Later.Select(x => "•  " + x.Path), null, false);
        }

        // Désinstalle un ou plusieurs programmes, à la suite. forced : on n'exécute pas le désinstalleur (cassé ou absent),
        // on propose directement de retirer ce qui appartient au programme.
        // decided : les choix sont déjà faits et confirmés (bloquer Edge le désinstalle) : aucune autre question, et le blocage est posé même si
        // Windows refuse la désinstallation.
        public async void Uninstall(List<Prog> list, bool forced, UninstallOptions decided = null)
        {
            if (Busy || list.Count == 0) return;
            list = list.Where(p => !p.IsProtected).ToList();
            if (list.Count == 0) { Dlg.Show("Exile", L.T("Windows does not allow this app to be uninstalled.", "Windows ne permet pas de désinstaller cette appli."), null, null, false); return; }
            if (decided == null && !forced && list.Count == 1 && Blocker.IsEdge(list[0]) && IsBlocked(list[0])) { Block(Blocker.For(list[0]), "edge", "programs", ""); return; }   // déjà bloqué : sans la fenêtre de Windows
            if (NeedAdmin(forced ? "force" : "uninstall", list)) return;

            Prog used = list.FirstOrDefault(p => p.Service.Length > 0);
            if (used != null && !Dlg.Show(used.Name, string.Format(L.T("A Windows service runs from this folder ({0}): it belongs to a program that is still in use, often the anti-cheat of a game. Removing it can stop that game from starting.",
                "Un service Windows tourne depuis ce dossier ({0}) : il sert à un programme encore utilisé, souvent l'anti-triche d'un jeu. Le supprimer peut empêcher ce jeu de démarrer."), used.Service), null, L.T("Continue anyway", "Continuer quand même"), true)) return;

            // désinstalleur introuvable : inutile de le lancer pour échouer, on propose la suppression forcée
            if (decided == null && !forced && list.Count == 1 && !list[0].IsStore && !list[0].IsFolder && UninstallCommand.For(list[0], false).Missing)
            {
                if (!Dlg.Show(list[0].Name, L.T("Its uninstaller no longer exists on this computer. You can still remove the program by force: its files, shortcuts and registry entries are listed, and you choose what goes.",
                    "Son désinstalleur n'existe plus sur cet ordinateur. Tu peux quand même retirer le programme de force : ses fichiers, raccourcis et entrées du registre sont listés, et tu choisis ce qui part."), null, L.T("Force removal", "Forcer la suppression"), false)) return;
                forced = true;
            }
            else if (forced)
            {
                if (list.Count > 1)
                {
                    if (!Dlg.Show(L.Count(list.Count, "program", "programs", "programme", "programmes"), L.T("Use this only if their own uninstallers are missing or broken. They will not be run: the app lists what belongs to these programs and you choose what goes. Nothing is removed before you confirm that list.",
                        "À utiliser seulement si leurs désinstalleurs sont absents ou cassés. Ils ne seront pas lancés : l'appli liste ce qui appartient à ces programmes et tu choisis ce qui part. Rien n'est retiré avant que tu confirmes cette liste."), list.Select(p => "•  " + p.Name), L.T("List its files", "Lister ses éléments"), false)) return;
                }
                else if (!Dlg.Show(list[0].Name, L.T("Use this only if its own uninstaller is missing or broken. It will not be run: the app lists what belongs to the program and you choose what goes. Nothing is removed before you confirm that list.",
                    "À utiliser seulement si son désinstalleur est absent ou cassé. Il ne sera pas lancé : l'appli liste ce qui appartient au programme et tu choisis ce qui part. Rien n'est retiré avant que tu confirmes cette liste."), null, L.T("List its files", "Lister ses éléments"), false)) return;
            }
            var opt = decided ?? new UninstallOptions { RestorePoint = Settings.RestorePoint, Quiet = Settings.Quiet };
            if (decided == null && !forced && !ConfirmUninstall.Ask(list, opt)) return;
            BlockItem ban = opt.Block ? Blocker.For(list[0]) : null;   // lu maintenant : après, ses fichiers n'existeront plus
            if (ban != null && !BlockAllowed(ban)) ban = null;

            List<string> folders = list.Where(p => p.IsFolder).Select(p => p.Location).ToList();
            if (folders.Count > 0 && !await CloseRunning(folders)) return;

            var before = new Dictionary<string, long>();
            foreach (string d in list.Select(p => p.Drive).Distinct()) before[d] = FreeOn(d);
            List<Prog> snapshot = All.ToList();
            var leftovers = new List<Residue>();
            var byForce = new HashSet<Prog>(); CleanResult folderResult = null;
            var stuck = new List<Prog>(); var gone = new List<Prog>(); var errors = new List<string>();
            var profiles = new Dictionary<Prog, AppProfile>();
            int done = 0;
            Begin(L.T("Preparing...", "Préparation..."));
            try
            {
                if (opt.RestorePoint)
                {
                    Status(L.T("Creating a restore point (up to a minute)...", "Création d'un point de restauration (jusqu'à une minute)..."));
                    string why = await Task.Run(() => Runner.CreateRestorePoint(list.Count == 1 ? list[0].Name : list.Count + " programs"));
                    if (why != null && !Dlg.Show(L.T("No restore point was created", "Aucun point de restauration créé"), why, null, L.T("Continue without it", "Continuer sans"), false)) return;
                }
                foreach (Prog each in list)
                {
                    Prog p = each;
                    string count = list.Count > 1 ? "(" + (list.IndexOf(p) + 1) + "/" + list.Count + ")  " : "";
                    // Capturé AVANT : si le programme a été déplacé, le lien vers ses vrais fichiers aura disparu après.
                    profiles[p] = await Task.Run(() => AppProfile.From(p, snapshot));
                    bool removed;
                    if (p.IsFolder)
                    {
                        Status(count + string.Format(L.T("Removing {0}...", "Suppression de {0}..."), p.Name));
                        var item = new Residue { Kind = ResKind.Folder, Path = p.Location.TrimEnd('\\'), AsLink = Fs.IsLink(p.Location), Size = p.SizeBytes, Confidence = Conf.Safe, Reason = "rInstallDir" };
                        var items = new List<Residue> { item };
                        if (item.AsLink) items.Add(new Residue { Kind = ResKind.Folder, Path = Locator.RealPath(p.Location).TrimEnd('\\'), Size = p.SizeBytes, Reason = "rMovedDir" });
                        CleanResult cr = await Task.Run(() => Cleaner.Run(items, p.Name, false, opt.Permanent, null));
                        errors.AddRange(cr.Errors);
                        if (folderResult == null) folderResult = cr; else folderResult.Later.AddRange(cr.Later);
                        removed = cr.Errors.Count == 0;
                    }
                    else if (forced || (decided == null && list.Count > 1 && !p.IsStore && UninstallCommand.For(p, false).Missing)) { byForce.Add(p); removed = true; }   // désinstalleur absent, dans un lot : on passe directement à la liste de ce qui lui appartient
                    else
                    {
                        UninstallCommand cmd = UninstallCommand.For(p, opt.Quiet);
                        if (decided != null)   // annoncé dans la confirmation
                        {
                            Status(string.Format(L.T("Closing {0}...", "Fermeture de {0}..."), p.Name));
                            await Task.Run(() => Procs.Close(Procs.Under(new[] { Blocker.EdgeFolder(p) })));
                        }
                        bool finished = false;
                        Begin(count + string.Format(L.T("Uninstalling {0}. Follow its own window if one opens.", "Désinstallation de {0}. Suis sa propre fenêtre si elle s'ouvre."), p.Name),
                              L.T("I am done, continue", "J'ai fini, continuer"), delegate { finished = true; });
                        if (p.Manifest.Length > 0) Status(count + string.Format(L.T("In the Epic library that opens, click the three dots of {0}, then Uninstall. This page continues by itself.", "Dans la bibliothèque Epic qui s'ouvre, clique sur les trois points de {0}, puis Désinstaller. La suite se fait toute seule."), p.Name));
                        string output = ""; int code = 0;
                        try { code = await Task.Run(() => { string o; int c = Runner.Run(p, cmd, () => finished, out o); output = o; return c; }); }
                        catch (Exception ex) { if (decided == null) errors.Add(p.Name + " : " + ex.Message); else Cleaner.Log("ERROR", p.Name + ": " + ex.Message); code = -1; }
                        Begin(count + string.Format(L.T("Checking {0}...", "Vérification de {0}..."), p.Name));
                        Cleaner.Log("UNINSTALL", p.Name + " | " + cmd.Shown + " | code " + code);
                        if (p.IsStore)
                        {
                            removed = code == 0;
                            if (!removed && output.Length > 0) errors.Add(p.Name + " : " + output);
                        }
                        else removed = !await Task.Run(() => Programs.EntryExists(p));   // sa propre entrée fait foi : une autre version peut porter le même nom
                        if (!removed && decided != null && !finished && !p.IsMsi && Blocker.IsEdge(p))   // il refuse : Exile le retire lui-même
                        {
                            Begin(L.T("Edge refuses to be uninstalled. Removing it by force...", "Edge refuse d'être désinstallé. Suppression forcée..."));
                            errors.AddRange(await Task.Run(() => Blocker.ForceEdge(p)));
                            removed = !await Task.Run(() => Programs.EntryExists(p));
                            Cleaner.Log("UNINSTALL", p.Name + " | force | " + (removed ? "removed" : "still installed"));
                        }
                        if (removed && Blocker.IsEdge(p)) await Task.Run(() => Blocker.DropEdgeStore());
                    }
                    if (removed) { gone.Add(p); done++; } else stuck.Add(p);
                }
                // Les restes sont cherchés quand TOUS les désinstalleurs ont fini, et comparés à ce qui est encore vraiment installé : sinon un
                // programme du lot, annulé ou pas encore désinstallé, passerait pour un reste d'un autre.
                if ((byForce.Count > 0 || Settings.ScanAfter) && gone.Count > 0)
                {
                    List<Prog> live = await Task.Run(() => snapshot.Where(o => !gone.Contains(o) && Programs.EntryExists(o)).ToList());
                    foreach (Prog each in gone.Where(g => Settings.ScanAfter || byForce.Contains(g)))
                    {
                        Prog p = each;
                        Begin((gone.Count > 1 ? "(" + (gone.IndexOf(p) + 1) + "/" + gone.Count + ")  " : "") + string.Format(L.T("Looking for what {0} left behind...", "Recherche des restes de {0}..."), p.Name));
                        List<Residue> found = await Task.Run(() => LeftoverScanner.Scan(AppProfile.From(p, live, profiles[p]), CancellationToken.None));
                        leftovers.AddRange(Blocker.IsEdge(p) ? found.Where(r => !Blocker.ForWebView(r)) : found);   // WebView2 sert à d'autres applis
                    }
                }
            }
            catch (Exception ex) { errors.Add(ex.Message); Cleaner.Log("ERROR", ex.ToString()); }
            finally { End(); }

            bool banned = ban != null && (gone.Count > 0 || decided != null) && SetBlocked(ban, true);
            if (banned && gone.Count > 0) Remember(ban.Name);
            Reload();
            TellLater(folderResult);
            List<Prog> hard = forced || decided != null ? new List<Prog>() : stuck.Where(p => CanForce(p) && !Blocker.IsEdge(p)).ToList();
            bool force = false;   // proposé dès qu'un désinstalleur refuse ou échoue, même pour un seul programme du lot
            if (errors.Count > 0) force = Dlg.Show(L.T("Not everything went well", "Tout n'a pas marché"), L.T("Here is what failed. Everything else was done normally.", "Voici ce qui a échoué. Tout le reste s'est déroulé normalement."), errors, hard.Count > 0 ? L.T("Force removal...", "Forcer la suppression...") : null, false, hard.Count > 0 ? L.T("Leave it", "Laisser") : null);
            if (stuck.Count > 0 && errors.Count == 0)
            {
                string msg = stuck.Count == 1 ? string.Format(L.T("{0} is still installed: its uninstaller was cancelled or did not finish. Its leftovers were not searched.", "{0} est encore installé : son désinstalleur a été annulé ou n'a pas fini. Ses restes n'ont pas été cherchés."), stuck[0].Name)
                                              : L.T("These programs are still installed (cancelled or unfinished):", "Ces programmes sont encore installés (annulés ou inachevés) :");
                if (banned) Dlg.Show(L.T("Still installed", "Toujours installé"), L.T("Edge is blocked: it can no longer open. But it is still installed. Restart the computer, then try again in Settings.", "Edge est bloqué : il ne peut plus s'ouvrir. Mais il est encore installé. Redémarre l'ordinateur, puis réessaie dans Réglages."), null, null, false);
                else if (stuck.Count == 1 && Blocker.IsEdge(stuck[0]))   // il refuse souvent : le bloquer le retire de force
                {
                    if (Dlg.Show(L.T("Still installed", "Toujours installé"), msg + " " + L.T("You can block it: Exile then removes it by force, and it can no longer open.", "Tu peux le bloquer : Exile le supprime alors de force, et il ne peut plus s'ouvrir."), null, L.T("Block...", "Bloquer..."), false, L.T("Leave it", "Laisser"))) Block(stuck[0]);
                }
                else if (hard.Count > 0) force = Dlg.Show(L.T("Still installed", "Toujours installé"), msg, stuck.Count > 1 ? stuck.Select(p => "•  " + p.Name) : null, L.T("Force removal...", "Forcer la suppression..."), false, L.T("Leave it", "Laisser"));
                else Dlg.Show(L.T("Still installed", "Toujours installé"), msg, stuck.Count > 1 ? stuck.Select(p => "•  " + p.Name) : null, null, false);
            }
            string title = list.Count == 1 ? list[0].Name : L.Count(list.Count, "program", "programs", "programme", "programmes");
            List<Residue> unique = leftovers.GroupBy(r => (int)r.Kind + "|" + r.Path.ToLowerInvariant() + "|" + r.ValueName).Select(g => g.First()).Where(r => !r.IsFile || Fs.Exists(r.Path)).ToList();
            if (unique.Count > 0) ResiduesWindow.Open(this, title, unique, forced);
            else if (done > 0)
            {
                string gain = string.Join("   ", before.Select(kv => { long n = FreeOn(kv.Key); return kv.Key.TrimEnd('\\') + " " + L.Size(n) + L.T(" free", " libres") + (n > kv.Value ? " (+" + L.Size(n - kv.Value) + ")" : ""); }).ToArray());
                bool quarantined = folders.Count > 0 && !opt.Permanent;
                Toast.Show(string.Format(quarantined ? L.T("{0}: moved to quarantine. Empty it to free the space.", "{0} : mis en quarantaine. Vide-la pour libérer la place.") : L.T("{0}: removed, nothing left behind.", "{0} : supprimé, aucun reste."), title) + "   " + gain);
            }
            else if (forced && !force) Toast.Show(L.T("Nothing found that clearly belongs to this program.", "Rien trouvé qui appartienne clairement à ce programme."));
            if (force) Uninstall(hard, true);
        }

        // Des programmes tournent-ils depuis ces dossiers ? Si oui, demande avant de les fermer. Retourne false si l'utilisateur renonce.
        public static async Task<bool> CloseRunning(List<string> paths)
        {
            List<Process> run = await Task.Run(() => Procs.Under(paths));
            if (run.Count == 0) return true;
            List<string> names = run.Select(p => { try { return "•  " + p.ProcessName; } catch { return ""; } }).Where(n => n.Length > 0).Distinct().ToList();
            if (!Dlg.Show(L.T("Programs are running", "Des programmes sont ouverts"), L.T("These programs are running from the files to handle. Save your work in them, then close them to continue.", "Ces programmes tournent depuis les fichiers à traiter. Enregistre ton travail dedans, puis ferme-les pour continuer."),
                names, L.T("Close them", "Les fermer"), true)) return false;
            await Task.Run(() => Procs.Close(run));
            return true;
        }

        // ================================================================ déplacer
        class Trip { public Prog P; public string Src, Dst; public long Size; }

        // Déplace un ou plusieurs programmes dans un même dossier.
        public async void Move(List<Prog> list)
        {
            if (Busy || list.Count == 0 || NeedAdmin("move", list)) return;
            string title = list.Count == 1 ? list[0].Name : L.Count(list.Count, "program", "programs", "programme", "programmes");
            Func<Prog, string> who = q => list.Count == 1 ? "" : q.Name + " : ";
            var trips = new List<Trip>(); var no = new List<string>();
            Begin(L.T("Checking the folder...", "Vérification du dossier..."));   // occupé dès maintenant : un double-clic ne lance pas deux déplacements
            try
            {
                foreach (Prog each in list)
                {
                    Prog p = each; string src = Mover.FolderOf(p);
                    string why = src == null ? L.T("its folder is unknown", "son dossier est inconnu") : p.IsStore ? L.Get("moveSystem") : await Task.Run(() => Mover.CanMove(src));
                    if (why == null && trips.Any(t => (src + "\\").StartsWith(t.Src + "\\", StringComparison.OrdinalIgnoreCase) || (t.Src + "\\").StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase))) why = L.T("shares its folder with another program of the selection", "partage son dossier avec un autre programme de la sélection");
                    if (why != null) no.Add(who(p) + why); else trips.Add(new Trip { P = p, Src = src });
                }
            }
            catch (Exception ex) { no.Add(ex.Message); trips.Clear(); }
            End();
            if (no.Count > 0 && (trips.Count == 0 || !Dlg.Show(title, L.T("Some cannot be moved:", "Certains ne peuvent pas être déplacés :"), no, L.T("Move the others", "Déplacer les autres"), false)))
            {
                if (trips.Count == 0) Dlg.Show(title, list.Count == 1 ? no[0] : L.T("None can be moved:", "Aucun ne peut être déplacé :"), list.Count == 1 ? null : no, null, false);
                return;
            }
            string parent = FolderPicker.Pick(string.Format(L.T("Choose the folder that will contain {0}", "Choisis le dossier qui contiendra {0}"), title));
            if (parent == null) return;
            foreach (Trip t in trips)
            {
                t.Dst = Path.Combine(parent, Path.GetFileName(t.Src));
                string err = Mover.CheckDestination(t.Src, t.Dst) ?? (trips.Any(o => o != t && o.Dst != null && o.Dst.Equals(t.Dst, StringComparison.OrdinalIgnoreCase)) ? L.Get("moveExists") : null);
                if (err != null) { Dlg.Show(title, who(t.P) + err, null, null, false); return; }
            }
            Begin(L.T("Measuring the folder...", "Mesure du dossier..."));
            foreach (Trip each in trips) { Trip t = each; t.Size = await Task.Run(() => Disk.DirSize(t.Src, CancellationToken.None)); }
            End();
            string to = Path.GetPathRoot(Cleaner.Place(trips[0].Dst));
            long copied = trips.Where(t => !Mover.SameVolume(t.Src, t.Dst)).Sum(t => t.Size), freeTo = FreeOn(to);
            if (copied > 0 && copied > freeTo - (200L << 20))   // garde 200 Mo : un disque plein fait planter Windows et les programmes
            {
                Dlg.Show(title, string.Format(L.T("Not enough room on {0}: {1} needed, {2} free.", "Pas assez de place sur {0} : {1} nécessaires, {2} libres."), to.TrimEnd('\\'), L.Size(copied), L.Size(freeTo)), null, null, false);
                return;
            }
            var facts = new List<string>();
            if (trips.Count == 1) { facts.Add(L.T("From:  ", "De :  ") + trips[0].Src); facts.Add(L.T("To:  ", "Vers :  ") + trips[0].Dst); }
            else { facts.AddRange(trips.Take(5).Select(t => "•  " + t.P.Name + "  " + L.Size(t.Size))); if (trips.Count > 5) facts.Add("..."); facts.Add(L.T("To:  ", "Vers :  ") + parent); }
            facts.Add(L.T("Size:  ", "Taille :  ") + L.Size(trips.Sum(t => t.Size)));
            if (copied > 0) facts.Add(L.T("Free afterwards:  ", "Libre ensuite :  ") + string.Join("   ", trips.Where(t => !Mover.SameVolume(t.Src, t.Dst)).GroupBy(t => Path.GetPathRoot(Cleaner.Place(t.Src))).Select(g => g.Key.TrimEnd('\\') + " " + L.Size(FreeOn(g.Key) + g.Sum(t => t.Size))).ToArray()) + "   " + to.TrimEnd('\\') + " " + L.Size(freeTo - copied));
            if (!Dlg.Show(string.Format(L.T("Move {0}?", "Déplacer {0} ?"), title), L.T("The program keeps working: a link stays at the old place, so Windows and the shortcuts still find it. The original is only deleted once the copy has been checked, and you can cancel during the copy.",
                "Le programme continue de fonctionner : un lien reste à l'ancien emplacement, Windows et les raccourcis le retrouvent. L'original n'est supprimé qu'une fois la copie vérifiée, et tu peux annuler pendant la copie."), facts, L.T("Move", "Déplacer"), false)) return;
            await Transfer(trips.Select(t => new Job { Name = t.P.Name, Folder = t.Src, Success = string.Format(L.T("{0} moved to {1}.", "{0} déplacé vers {1}."), t.P.Name, t.Dst),
                Work = delegate(Action<string> status, CancellationToken ct) { string w; string e = Mover.Move(t.Src, t.Dst, status, out w, ct); return new[] { e, w }; } }).ToList());
        }

        public async void MoveBack(Prog p, string link)
        {
            if (Busy || NeedAdmin("back", new List<Prog> { p })) return;
            string real = Locator.RealPath(link);
            Begin(L.T("Measuring the folder...", "Mesure du dossier..."));
            long size = await Task.Run(() => Disk.DirSize(real, CancellationToken.None));
            End();
            string home = Path.GetPathRoot(Cleaner.Place(link));
            if (!Mover.SameVolume(link, real) && size > FreeOn(home) - (200L << 20))
            {
                Dlg.Show(p.Name, string.Format(L.T("Not enough room on {0}: {1} needed, {2} free.", "Pas assez de place sur {0} : {1} nécessaires, {2} libres."), home.TrimEnd('\\'), L.Size(size), L.Size(FreeOn(home))), null, null, false);
                return;
            }
            if (!Dlg.Show(string.Format(L.T("Move {0} back?", "Ramener {0} ?"), p.Name), L.T("Its files return to their original place and the link is removed.", "Ses fichiers reviennent à leur emplacement d'origine et le lien est retiré."),
                new[] { L.T("From:  ", "De :  ") + real, L.T("To:  ", "Vers :  ") + link, L.T("Size:  ", "Taille :  ") + L.Size(size) }, L.T("Move back", "Ramener"), false)) return;
            await Transfer(new List<Job> { new Job { Name = p.Name, Folder = link, Success = string.Format(L.T("{0} is back in {1}.", "{0} est revenu dans {1}."), p.Name, link),
                Work = delegate(Action<string> status, CancellationToken ct) { string w; string e = Mover.MoveBack(link, status, out w, ct); return new[] { e, w }; } } });
        }

        class Job { public string Name, Folder, Success; public Func<Action<string>, CancellationToken, string[]> Work; }

        async Task Transfer(List<Job> jobs)
        {
            if (!await CloseRunning(jobs.Select(j => j.Folder).ToList())) return;
            var cts = new CancellationTokenSource();
            var failed = new List<string>(); var warned = new List<string>(); string success = "";
            foreach (Job each in jobs)
            {
                Job j = each;
                string busy = (jobs.Count > 1 ? "(" + (jobs.IndexOf(j) + 1) + "/" + jobs.Count + ")  " : "") + string.Format(L.T("Moving {0}. ", "Déplacement de {0}. "), j.Name);
                Begin(busy, L.T("Cancel", "Annuler"), delegate { cts.Cancel(); NoButton(); Status(L.T("Cancelling, the copy is being removed...", "Annulation, la copie est retirée...")); });
                string[] r;
                try { r = await Task.Run(() => j.Work(delegate(string s) { if (s == null) { NoButton(); s = L.T("Finishing...", "Finalisation..."); } if (!cts.IsCancellationRequested) Status(busy + s); }, cts.Token)); }
                catch (Exception ex) { r = new[] { ex.Message, null }; }
                if (r[0] != null) failed.Add((jobs.Count > 1 ? j.Name + " : " : "") + r[0]); else success = j.Success;
                if (r[1] != null) warned.Add(r[1]);
                if (cts.IsCancellationRequested) break;
            }
            End();
            int ok = jobs.Count - failed.Count;
            if (cts.IsCancellationRequested) Toast.Show(L.Get("moveCancelled"));
            else if (failed.Count > 0) Dlg.Show(L.T("Not moved", "Non déplacé"), failed.Count == 1 ? failed[0] : L.T("These could not be moved:", "Ceux-ci n'ont pas pu être déplacés :"), failed.Count == 1 ? null : failed, null, false);
            if (success.Length > 0) Toast.Show(jobs.Count == 1 ? success : L.Count(ok, "program moved.", "programs moved.", "programme déplacé.", "programmes déplacés."));
            if (warned.Count > 0) Dlg.Show(L.T("Moved, with a remark", "Déplacé, avec une remarque"), string.Join("\n", warned.ToArray()), null, null, false);
            Reload();
        }

        // Met en quarantaine un fichier ou un dossier choisi dans la page Espace disque. Refuse ce qui appartient à Windows ou à un programme.
        public async void Discard(string path)
        {
            if (Busy) return;
            string name = Path.GetFileName(path);
            Prog owner;
            string why = WhyKeep(path, All, out owner);
            if (why != null)
            {
                if (owner == null) Dlg.Show(name, why, null, null, false);
                else if (Dlg.Show(name, why, null, L.T("See this program", "Voir ce programme"), false)) { Go("programs"); Get<ProgramsPage>().Select(owner); }
                return;
            }
            if (NeedAdmin("discard", "disk", new[] { path })) return;
            Begin(L.T("Measuring...", "Mesure..."));
            long size = await Task.Run(() => Disk.SizeOf(path, CancellationToken.None));
            End();
            if (!Dlg.Show(L.T("Move to quarantine?", "Mettre en quarantaine ?"), L.T("It leaves its folder but can be put back from the Quarantine page. Its space is only freed when you empty the quarantine.", "Il quitte son dossier mais peut être remis depuis la page Quarantaine. Sa place n'est libérée que quand tu vides la quarantaine."),
                new[] { path, L.Size(size) }, L.T("Move to quarantine", "Mettre en quarantaine"), true)) return;
            if (!await CloseRunning(new List<string> { path })) return;
            Begin(name);
            CleanResult r = null; string fail = null;
            try { r = await Task.Run(() => Cleaner.Run(new List<Residue> { new Residue { Kind = Directory.Exists(path) ? ResKind.Folder : ResKind.File, Path = path, Size = size, AsLink = Fs.IsLink(path) } }, name, false, false, null)); }
            catch (Exception ex) { fail = ex.Message; }
            End();
            if (r != null && r.Errors.Count > 0) fail = r.Errors[0];
            if (fail != null) Dlg.Show(name, fail, null, null, false);
            else if (r.Later.Count > 0) TellLater(r);
            else Toast.Show(string.Format(L.T("{0} is in quarantine: empty it to free {1}.", "{0} est en quarantaine : vide-la pour libérer {1}."), name, L.Size(size)));
            if (fail == null) Get<DiskPage>().Gone(path, size);
            RefreshBatches();
        }

        // Pourquoi il ne faut pas toucher à ce chemin, ou null si rien ne s'y oppose.
        public static string WhyKeep(string path, List<Prog> all, out Prog owner)
        {
            owner = null;
            string p = path.TrimEnd('\\'), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string system = L.T("Windows needs this. The app does not touch it.", "Windows en a besoin. L'appli n'y touche pas.");
            Func<string, bool> under = d => (p + "\\").StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
            if (LeftoverScanner.IsProtectedPath(p)) return system;
            foreach (string d in new[] { pd + "\\Microsoft", pd + "\\Package Cache", pd + "\\Packages", local + "\\Microsoft", local + "\\Packages", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\WindowsApps", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles) }) if (under(d)) return system;
            string top = p.Substring(3).Split('\\')[0];
            if (top.StartsWith("$") || Cleaner.IsQuarantine(top) || top.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) || top.Equals("Recovery", StringComparison.OrdinalIgnoreCase)) return Cleaner.IsQuarantine(top) ? L.T("This is the quarantine: empty it from its own page.", "C'est la quarantaine : vide-la depuis sa page.") : system;
            if (new[] { "pagefile.sys", "hiberfil.sys", "swapfile.sys" }.Contains(p.Substring(3).ToLowerInvariant())) return system;   // par leur nom : Windows peut refuser d'en lire les attributs
            try { if (!Directory.Exists(p) && (File.GetAttributes(p) & FileAttributes.System) != 0) return system; } catch { }
            owner = all.Where(x => !x.IsFolder && !string.IsNullOrEmpty(x.Folder) && x.Folder.Length > 3 && (under(x.Folder) || (x.Folder + "\\").StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))).OrderByDescending(x => x.Folder.Length).FirstOrDefault();
            return owner == null ? null : string.Format(L.T("This belongs to {0}, which is installed. Uninstall or move the program instead: removing its files by hand would break it.", "Cela appartient à {0}, qui est installé. Désinstalle ou déplace plutôt le programme : lui retirer des fichiers à la main le casserait."), owner.Name);
        }

        // Restes d'un programme déjà désinstallé, retrouvé par son nom.
        public async void ScanByName()
        {
            if (Busy || NeedAdmin("name", "programs", null)) return;
            string name = Dlg.Prompt(L.T("Find leftovers", "Chercher des restes"), L.T("Name of the program you already uninstalled, as it was shown in the list:", "Nom du programme déjà désinstallé, tel qu'il apparaissait dans la liste :"), "", L.T("Search", "Chercher"));
            if (string.IsNullOrEmpty(name)) return;
            List<Prog> snapshot = All.ToList();
            AppProfile prof = AppProfile.FromName(name, "", snapshot);
            if (prof.NameKeys.Count == 0) { Dlg.Show(name, L.T("This name is too short or too common to search safely.", "Ce nom est trop court ou trop courant pour une recherche sûre."), null, null, false); return; }
            Begin(string.Format(L.T("Looking for what {0} left behind...", "Recherche des restes de {0}..."), name));
            bool still = false; List<Residue> res = null;
            try
            {
                still = await Task.Run(() => LeftoverScanner.StillInstalled(prof, snapshot));
                if (!still) res = await Task.Run(() => LeftoverScanner.Scan(prof, CancellationToken.None));
            }
            catch (Exception ex) { Toast.Show(ex.Message, true); }
            finally { End(); }
            if (still) Dlg.Show(name, L.T("This program is still installed. Uninstall it from the Programs page first.", "Ce programme est encore installé. Désinstalle-le d'abord depuis la page Programmes."), null, null, false);
            else if (res != null && res.Count == 0) Toast.Show(string.Format(L.T("Nothing found for {0}.", "Rien trouvé pour {0}."), name));
            else if (res != null) ResiduesWindow.Open(this, name, res, false);
        }
    }

    // ================================================================ confirmation avant désinstallation
    static class ConfirmUninstall
    {
        // Jauge du disque : occupé, ce qui va partir, libre.
        static Grid Bar(long total, long free, long gain)
        {
            double used = Math.Max(0, total - free - gain);
            var g = new Grid { Height = 10 };
            string[] keys = { "TAccent", "TWarn", "THover" };
            double[] parts = { used, Math.Min(gain, total - free), free };
            for (int i = 0; i < 3; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, parts[i]), GridUnitType.Star), MinWidth = i == 1 && gain > 0 ? 5 : 0 });
                Ui.At(g, Ui.Color(new Border(), Border.BackgroundProperty, keys[i]), 0, i);
            }
            g.SizeChanged += delegate { g.Clip = new RectangleGeometry(new Rect(0, 0, g.ActualWidth, g.ActualHeight), 5, 5); };
            return g;
        }

        public static FrameworkElement Build(List<Prog> list, UninstallOptions opt, Action<bool> close)
        {
            var s = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            bool one = list.Count == 1; Prog p = list[0];
            bool allFolders = list.All(x => x.IsFolder), anyFolder = list.Any(x => x.IsFolder);

            Grid head = Ui.Cols(-1, 0);
            if (one && p.Icon != null) Ui.At(head, new Image { Source = p.Icon, Width = 40, Height = 40, Margin = new Thickness(0, 0, 14, 0) }, 0, 0);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Ui.Text(one ? p.Name : L.Count(list.Count, "program", "programs", "programme", "programmes"), 16, "TText", true));
            names.Children.Add(Ui.Text(one ? string.Join("  •  ", new[] { p.Publisher, p.Shown > 0 ? L.Size(p.Shown) : L.T("size unknown", "taille inconnue") }.Where(x => x.Length > 0).ToArray())
                : string.Join(", ", list.Take(6).Select(x => x.Name).ToArray()) + (list.Count > 6 ? "..." : ""), 13, "TMuted"));
            Ui.At(head, names, 0, 1);
            s.Children.Add(head);

            // ----- Place libre avant / après
            var drives = new StackPanel();
            Action fill = delegate
            {
                drives.Children.Clear();
                foreach (var d in list.GroupBy(x => x.Drive))
                {
                    long total, free;
                    try { var di = new DriveInfo(d.Key); total = di.TotalSize; free = di.AvailableFreeSpace; } catch { continue; }
                    long gain = d.Where(x => !x.IsFolder || opt.Permanent).Sum(x => x.Shown);
                    Grid row = Ui.Cols(0, -1);
                    Ui.At(row, Ui.Text(string.Format(L.T("Free on {0}", "Libre sur {0}"), d.Key.TrimEnd('\\')), 13, "TMuted"), 0, 0);
                    Ui.At(row, Ui.Text(L.Size(free) + (gain > 0 ? "   →   " + L.Size(Math.Min(total, free + gain)) : ""), 14, "TText", true), 0, 1);
                    drives.Children.Add(Ui.Margin(row, 0, 18, 0, 8));
                    drives.Children.Add(Bar(total, free, gain));
                    string note = d.Any(x => x.IsFolder) && !opt.Permanent ? L.T("Quarantined folders keep using space until you empty the quarantine.", "Un dossier en quarantaine occupe toujours de la place, jusqu'à ce que tu la vides.")
                        : gain > 0 ? string.Format(L.T("About {0} will be freed (estimate).", "Environ {0} seront libérés (estimation)."), L.Size(gain)) : L.T("Size unknown: the space gained cannot be estimated.", "Taille inconnue : impossible d'estimer la place gagnée.");
                    drives.Children.Add(Ui.Margin(Ui.Text(note, 12.5, "TMuted"), 0, 7, 0, 0));
                }
            };
            fill();
            s.Children.Add(drives);

            List<Prog> inside = list.SelectMany(x => x.Contains).Where(x => !list.Contains(x)).Distinct().ToList();
            if (inside.Count > 0)
                s.Children.Add(Ui.Margin(Ui.Notice(Ui.Text(string.Format(L.T("Other programs are stored in its folder and may be removed with it: {0}.", "D'autres programmes sont rangés dans son dossier et peuvent disparaître avec lui : {0}."), ProgramsPage.Names(inside)), 13), "TWarn"), 0, 16, 0, 0));

            // ----- Options
            var options = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            if (anyFolder)
            {
                options.Children.Add(Ui.Row(L.T("Delete for good", "Supprimer définitivement"), L.T("Frees the space at once, but the folder cannot be restored. Otherwise it goes to quarantine.", "Libère la place tout de suite, mais le dossier ne pourra pas être restauré. Sinon il va en quarantaine."),
                    Ui.Switch(false, delegate(bool on) { opt.Permanent = on; fill(); }), allFolders));
            }
            if (!allFolders)
            {
                options.Children.Add(Ui.Row(L.T("Create a restore point first", "Créer d'abord un point de restauration"), L.T("Lets you bring Windows settings back if something goes wrong. Takes up to a minute.", "Permet de revenir en arrière sur les réglages de Windows en cas de problème. Prend jusqu'à une minute."), Ui.Switch(opt.RestorePoint, delegate(bool on) { opt.RestorePoint = on; })));
                if (list.Any(x => UninstallCommand.For(x, true).Quiet && !x.IsStore))
                    options.Children.Add(Ui.Row(L.T("Without questions, when possible", "Sans questions, quand c'est possible"), L.T("Uses the silent mode the program declares. You will not be asked whether to keep your settings.", "Utilise le mode silencieux prévu par le programme. Il ne te demandera pas si tu veux garder tes réglages."), Ui.Switch(opt.Quiet, delegate(bool on) { opt.Quiet = on; })));
            }
            BlockItem ban = one ? Blocker.For(p) : null;
            if (ban != null && ban.Kind != BlockKind.Program)
            {
                opt.Block = ban.Kind == BlockKind.Edge && Blocker.OtherBrowser();
                options.Children.Add(Ui.Row(L.T("Keep it from coming back", "L'empêcher de revenir"), MainWindow.BlockText(ban), Ui.Switch(opt.Block, delegate(bool on) { opt.Block = on; })));
            }
            s.Children.Add(options);
            if (one)
            {
                TextBlock cmd = Ui.Text(p.IsFolder ? p.Location : L.T("Command: ", "Commande : ") + (p.IsStore ? "Remove-AppxPackage " + p.StoreFull : UninstallCommand.For(p, false).Shown), 12, "TMuted");
                cmd.Margin = new Thickness(0, 14, 0, 0); cmd.MaxHeight = 50; cmd.TextTrimming = TextTrimming.CharacterEllipsis;
                s.Children.Add(cmd);
            }
            Button no = Ui.Button(L.T("Cancel", "Annuler"), null, "SzButton", delegate { close(false); });
            Button yes = Ui.Button(allFolders ? L.T("Remove", "Supprimer") : L.T("Uninstall", "Désinstaller"), null, "DangerButton", delegate { close(true); });
            no.IsCancel = true; no.IsDefault = true;
            s.Margin = new Thickness(24, 20, 24, 0);
            StackPanel buttons = Dlg.Buttons(no, yes);
            buttons.Margin = new Thickness(24, 16, 24, 20);
            return Ui.Scrolled(s, buttons);
        }

        public static bool Ask(List<Prog> list, UninstallOptions opt)
        {
            bool ok = false; Window w = null;
            w = Dlg.Create(list.All(p => p.IsFolder) ? L.T("Remove this folder?", "Supprimer ce dossier ?") : L.T("Uninstall?", "Désinstaller ?"), 520, Build(list, opt, delegate(bool y) { ok = y; w.Close(); }));
            w.ShowDialog();
            return ok;
        }
    }

    // ================================================================ liste des restes
    class ResidueRow : INotifyPropertyChanged
    {
        public readonly Residue R;
        readonly Action changed;
        public ResidueRow(Residue r, Action onChange) { R = r; changed = onChange; }
        public event PropertyChangedEventHandler PropertyChanged;
        public bool Checked
        {
            get { return R.Selected; }
            set { R.Selected = value; if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Checked")); changed(); }
        }
        public string Path { get { return R.Path + (R.ValueName.Length > 0 ? "  [" + R.ValueName + "]" : ""); } }
        public string Reason { get { return L.Get(R.Reason) + (R.Note.Length > 0 ? " - " + R.Note : ""); } }
        string status = "";   // résultat d'une simulation
        public string Status { get { return status; } set { status = value; if (PropertyChanged != null) { PropertyChanged(this, new PropertyChangedEventArgs("Status")); PropertyChanged(this, new PropertyChangedEventArgs("StatusVisible")); } } }
        public Visibility StatusVisible { get { return status.Length > 0 ? Visibility.Visible : Visibility.Collapsed; } }
        public bool ByProgram;   // plusieurs programmes dans la liste : chacun a ses groupes
        public override string ToString() { return Path + ", " + Reason; }   // lu par les lecteurs d'écran
        public string Kind { get { return L.Get("k" + R.Kind); } }
        public string Size { get { return R.IsFile && !R.AsLink ? L.Size(R.Size) : ""; } }
        public string Group
        {
            get
            {
                return (ByProgram && R.Program.Length > 0 ? R.Program + "  •  " : "") + (R.Confidence == Conf.Safe ? L.T("Safe: clearly belongs to this program", "Sûr : appartient clairement à ce programme")
                    : R.Confidence == Conf.Probable ? L.T("Probable: check before ticking", "Probable : vérifie avant de cocher") : L.T("Doubtful: may be your own files or another program", "Douteux : peut être tes propres fichiers ou un autre programme"));
            }
        }
    }

    class ResiduesWindow : Grid
    {
        readonly MainWindow main; readonly string program;
        List<ResidueRow> rows;
        readonly ListBox list; readonly TextBlock summary; readonly Button clean, simulate;
        readonly ProgressBar spin = Ui.Spinner();
        bool permanent, busy;
        public Window Win;

        public static void Open(MainWindow main, string program, List<Residue> items, bool forced)
        {
            var g = new ResiduesWindow(main, program, items, forced);
            g.Win = Dlg.Create(forced ? string.Format(L.T("Force removal of {0}", "Suppression forcée de {0}"), program) : string.Format(L.T("Leftovers of {0}", "Restes de {0}"), program), 900, g);
            g.Height = Math.Min(items.Count > 6 ? 700 : 620, SystemParameters.WorkArea.Height / Settings.Scale - 80);
            g.Win.Closing += delegate(object s, CancelEventArgs e) { e.Cancel = g.busy; };
            g.Win.ShowDialog();
            main.Reload();
        }

        public ResiduesWindow(MainWindow m, string name, List<Residue> items, bool forced)
        {
            main = m; program = name;
            foreach (double h in new double[] { -1, 0, -1 }) RowDefinitions.Add(new RowDefinition { Height = h < 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            var top = new StackPanel { Margin = new Thickness(24, 18, 24, 12) };
            top.Children.Add(Ui.Text(forced ? L.T("This is what belongs to the program. Ticked items will be removed.", "Voici ce qui appartient au programme. Les éléments cochés seront retirés.")
                : L.T("The program left these items behind. Only the safe ones are ticked: check the others yourself.", "Le programme a laissé ces éléments. Seuls les plus sûrs sont cochés : vérifie toi-même les autres.")));
            var pick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-10, 8, 0, 0) };
            pick.Children.Add(Ui.Button(L.T("Tick only the safe ones", "Cocher seulement les sûrs"), null, "QuietButton", delegate { Tick(r => r.R.Confidence == Conf.Safe); }));
            pick.Children.Add(Ui.Button(L.T("Tick all", "Tout cocher"), null, "QuietButton", delegate { Tick(r => true); }));
            pick.Children.Add(Ui.Button(L.T("Untick all", "Tout décocher"), null, "QuietButton", delegate { Tick(r => false); }));
            top.Children.Add(pick);
            Ui.At(this, top, 0, 0);

            list = Ui.List("ResidueRow", SelectionMode.Single);
            VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);
            list.GroupStyle.Add(new GroupStyle { ContainerStyle = Ui.Style("ResidueGroupItem"), HeaderTemplate = Ui.Res<DataTemplate>("ResidueGroup") });
            list.MouseDoubleClick += delegate { var r = list.SelectedItem as ResidueRow; if (r != null && r.R.IsFile) Ui.Open(r.R.Path, true); };
            Ui.RowMenu(list, delegate(object row)
            {
                var r = (ResidueRow)row;
                var menu = new ContextMenu();
                Ui.Item(menu, L.T("Show in Explorer", "Afficher dans l'Explorateur"), "\uE838", r.R.IsFile, delegate { Ui.Open(r.R.Path, true); });
                Ui.Item(menu, L.T("Copy path", "Copier le chemin"), "\uE8C8", true, delegate { try { Clipboard.SetText(r.R.Path); } catch { } });
                return menu;
            });
            Border card = Ui.ListCard(list, 14);
            card.Margin = new Thickness(24, 0, 24, 0);
            Ui.At(this, card, 1, 0);

            var bottom = new StackPanel { Margin = new Thickness(24, 12, 24, 20) };
            summary = Ui.Text("", 13, "TMuted");
            bottom.Children.Add(Ui.Row(L.T("Delete files for good", "Supprimer les fichiers définitivement"), L.T("Frees the space at once, no way back. Otherwise files go to quarantine. Registry entries are always backed up.", "Libère la place tout de suite, sans retour possible. Sinon les fichiers vont en quarantaine. Le registre est toujours sauvegardé."),
                Ui.Switch(false, delegate(bool on) { permanent = on; Refresh(); }), true));
            Grid foot = Ui.Cols(0, -1);
            summary.VerticalAlignment = VerticalAlignment.Center;
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(summary);
            spin.Visibility = Visibility.Collapsed; spin.Margin = new Thickness(0, 8, 24, 0);
            left.Children.Add(spin);
            Ui.At(foot, left, 0, 0);
            Button close = Ui.Button(L.T("Close", "Fermer"), null, "SzButton", delegate { Win.Close(); });
            simulate = Ui.Button(L.T("Simulate", "Simuler"), null, "SzButton", delegate { Run(true); });
            simulate.ToolTip = L.T("Shows on each line what would happen, without changing anything.", "Montre sur chaque ligne ce qui se passerait, sans rien modifier.");
            clean = Ui.Button("", null, "AccentButton", delegate { Run(false); });
            StackPanel b = Dlg.Buttons(close, simulate, clean);
            b.Margin = new Thickness(0, 6, 0, 0);
            Ui.At(foot, b, 0, 1);
            bottom.Children.Add(foot);
            Ui.At(this, bottom, 2, 0);
            Load(items);
        }

        void Load(List<Residue> items)
        {
            bool many = items.Select(r => r.Program).Distinct().Count() > 1;
            rows = items.OrderBy(r => many ? r.Program : "", StringComparer.CurrentCultureIgnoreCase).ThenBy(r => (int)r.Confidence).ThenByDescending(r => r.Size).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).Select(r => new ResidueRow(r, Refresh) { ByProgram = many }).ToList();
            var view = new ListCollectionView(rows);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            list.ItemsSource = view;
            Refresh();
        }

        void Tick(Func<ResidueRow, bool> which) { foreach (ResidueRow r in rows) r.Checked = which(r); }

        void Refresh()
        {
            if (rows == null || busy) return;
            int n = rows.Count(r => r.Checked);
            summary.Text = string.Format(L.T("{0} of {1} ticked  •  {2}", "{0} cochés sur {1}  •  {2}"), n, rows.Count, L.Size(rows.Where(r => r.Checked).Sum(r => r.R.Size)));
            clean.Content = permanent ? L.T("Delete for good", "Supprimer définitivement") : L.T("Clean", "Nettoyer");
            clean.Style = Ui.Style(permanent ? "DangerButton" : "AccentButton");
            clean.IsEnabled = simulate.IsEnabled = n > 0;
        }

        async void Run(bool sim)
        {
            List<Residue> items = rows.Where(r => r.Checked).Select(r => r.R).ToList();
            if (items.Count == 0 || busy) return;
            if (!sim && permanent && !Dlg.Show(L.T("Delete for good?", "Supprimer définitivement ?"), L.T("These files cannot be restored afterwards.", "Ces fichiers ne pourront pas être restaurés ensuite."), items.Where(r => r.IsFile).Select(r => r.Path), L.T("Delete", "Supprimer"), true)) return;
            if (!sim && !await MainWindow.CloseRunning(items.Where(r => r.IsFile).Select(r => r.Path).ToList())) return;
            busy = true; clean.IsEnabled = simulate.IsEnabled = false; list.IsEnabled = false; spin.Visibility = Visibility.Visible;
            CleanResult res = null; string fail = null;
            try { res = await Task.Run(() => Cleaner.Run(items, program, sim, permanent, delegate(string s) { Dispatcher.BeginInvoke(new Action(delegate { if (busy) summary.Text = s; })); })); }
            catch (Exception ex) { fail = ex.Message; }
            busy = false; list.IsEnabled = true; spin.Visibility = Visibility.Collapsed;
            if (fail != null) { Refresh(); Dlg.Error(fail); return; }
            if (sim)
            {
                Refresh();
                foreach (ResidueRow r in rows)
                {
                    string why;
                    r.Status = !items.Contains(r.R) ? "" : res.Blocked.TryGetValue(r.R, out why) ? L.T("Would fail, ", "Échouerait, ") + why : !r.R.IsFile ? L.T("Would be backed up, then removed", "Serait sauvegardé, puis retiré") : permanent ? L.T("Would be deleted for good", "Serait supprimé définitivement") : L.T("Would go to quarantine", "Irait en quarantaine");
                }
                Dlg.Show(L.T("Simulation finished", "Simulation terminée"), string.Format(L.T("Nothing was changed. {0} would be removed: the result is now written on each line.", "Rien n'a été modifié. {0} seraient retirés : le résultat est maintenant écrit sur chaque ligne."), L.Count(res.Simulated - res.Blocked.Count, "item", "items", "élément", "éléments")),
                    res.Blocked.Count > 0 ? new[] { L.T("Would fail, because a program is using them:", "Échoueraient, parce qu'un programme les utilise :") }.Concat(res.Blocked.Keys.Select(k => "•  " + k.Path)) : res.Errors, null, false);
                return;
            }
            Load(rows.Select(r => r.R).Where(r => !res.Done.Contains(r)).ToList());
            MainWindow.TellLater(res);
            if (res.Errors.Count > 0) Dlg.Show(L.T("Some items stayed in place", "Certains éléments sont restés"), string.Format(L.T("{0} handled. These could not be:", "{0} traités. Ceux-ci n'ont pas pu l'être :"), L.Count(res.Ok, "item", "items", "élément", "éléments")), res.Errors, null, false);
            else
            {
                Toast.Show(L.Count(res.Ok, "item handled. ", "items handled. ", "élément traité. ", "éléments traités. ") + (permanent ? string.Format(L.T("{0} freed.", "{0} libérés."), L.Size(res.DeletedBytes)) :
                    res.QuarantinedBytes > 0 ? string.Format(L.T("{0} in quarantine: empty it to free the space.", "{0} en quarantaine : vide-la pour libérer la place."), L.Size(res.QuarantinedBytes)) : ""));
                Win.Close();
            }
        }
    }
}
