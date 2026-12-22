// Exile - nouvelles versions publiées sur GitHub : les chercher, les vérifier, les installer. Compatible C# 5.
// Repris de Terminus et de Wander (MIT, même auteur).
//
// SÉCURITÉ
//  - seul le dépôt d'Exile est interrogé, en https, et chaque adresse (redirections comprises) doit être chez GitHub ;
//  - le fichier téléchargé doit avoir la taille et le SHA-256 publiés, être un programme Windows et annoncer la bonne version ;
//  - rien n'est téléchargé ni installé sans un clic ; aucune élévation de droits ;
//  - l'ancien exe reste à côté (Exile.exe.old) jusqu'au démarrage suivant, et revient si le remplacement échoue.
// Aucun identifiant n'est envoyé : la requête est la même pour tout le monde.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Exile
{
    class Release
    {
        public Version Version;
        public DateTime Published;
        public string Tag = "", Body = "";
        public string AssetUrl = "", Digest = "", SumsUrl = "", NotesUrl = "";
        public long Size;
        public bool HasAsset { get { return AssetUrl.Length > 0 && Size > 0; } }
    }

    static class Updates
    {
        public const string Repo = "Skyarz31/exile", Asset = "Exile.exe", Page = "https://github.com/" + Repo;
        const string Api = "https://api.github.com/repos/" + Repo + "/releases?per_page=100";
        const int MaxList = 4 << 20, MaxNotes = 256 << 10;

        internal static Func<string, byte[]> Fake = null;   // tests uniquement : remplace le réseau
        public static readonly string Exe = Assembly.GetExecutingAssembly().Location;
        public static readonly Version Current = new Version(App.Version);

        // ================================================================ réseau
        public static bool Allowed(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo.Length == 0
                && (u.Host == "github.com" || u.Host == "api.github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal) || u.Host.EndsWith(".github.com", StringComparison.Ordinal));
        }

        static Exception Bad(string message) { return new InvalidDataException(message); }

        // Ouvre une adresse en suivant les redirections une à une : aucune ne doit sortir de chez GitHub. length = -1 si inconnue.
        static Stream Open(string url, CancellationToken ct, out long length)
        {
            for (int hop = 0; hop < 6; hop++)
            {
                if (!Allowed(url)) throw Bad(L.T("the address is not on GitHub", "l'adresse n'est pas chez GitHub"));
                if (Fake != null) { byte[] b = Fake(url); length = b.Length; return new MemoryStream(b); }
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var r = (HttpWebRequest)WebRequest.Create(url);
                r.UserAgent = "Exile/" + App.Version; r.Accept = "application/vnd.github+json, */*";
                r.AllowAutoRedirect = false; r.Timeout = 20000; r.ReadWriteTimeout = 30000;
                HttpWebResponse a;
                using (ct.Register(r.Abort))
                    try { a = (HttpWebResponse)r.GetResponse(); }
                    catch (WebException ex)
                    {
                        ct.ThrowIfCancellationRequested();
                        var h = ex.Response as HttpWebResponse;
                        if (h == null) throw Bad(L.T("no connection to GitHub", "pas de connexion à GitHub"));
                        int code = (int)h.StatusCode; h.Close();
                        throw Bad(code == 404 ? L.T("nothing is published yet", "rien n'est encore publié") : code == 403 || code == 429 ? L.T("GitHub asks to wait a little: try again in an hour", "GitHub demande de patienter : réessaie dans une heure") : string.Format(L.T("GitHub answered with error {0}", "GitHub a répondu par l'erreur {0}"), code));
                    }
                int status = (int)a.StatusCode;
                if (status < 300 || status >= 400) { length = a.ContentLength; return a.GetResponseStream(); }
                string next = a.Headers["Location"] ?? ""; a.Close();
                Uri to;
                url = Uri.TryCreate(new Uri(url), next, out to) ? to.AbsoluteUri : "";
            }
            throw Bad(L.T("too many redirections", "trop de redirections"));
        }

        static string Text(string url, int max, CancellationToken ct)
        {
            long length;
            using (Stream s = Open(url, ct, out length))
            using (var m = new MemoryStream())
            {
                var buf = new byte[16384]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    m.Write(buf, 0, n);
                    if (m.Length > max) throw Bad(L.T("the answer is too big", "la réponse est trop grosse"));
                }
                return Encoding.UTF8.GetString(m.ToArray()).TrimStart('\uFEFF');
            }
        }

        // ================================================================ versions publiées
        static string Str(Dictionary<string, object> o, string name) { object v; return o.TryGetValue(name, out v) && v is string ? (string)v : ""; }
        static bool Yes(Dictionary<string, object> o, string name) { object v; return o.TryGetValue(name, out v) && v is bool && (bool)v; }

        // Versions stables, la plus récente d'abord. Une version sans son fichier est gardée, mais ne peut pas être installée.
        public static List<Release> Parse(string json)
        {
            var list = new List<Release>();
            var all = new JavaScriptSerializer { MaxJsonLength = MaxList }.DeserializeObject(json) as object[];
            if (all == null) throw Bad(L.T("the answer cannot be read", "la réponse est illisible"));
            foreach (var r in all.OfType<Dictionary<string, object>>())
            {
                Match m = Regex.Match(Str(r, "tag_name"), @"^v?(\d{1,5}\.\d{1,5}\.\d{1,5})$");
                if (!m.Success || Yes(r, "draft") || Yes(r, "prerelease")) continue;
                var x = new Release { Version = new Version(m.Groups[1].Value), Tag = m.Value, Body = Str(r, "body") };
                DateTime when;
                if (DateTime.TryParse(Str(r, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) x.Published = when;
                object assets; r.TryGetValue("assets", out assets);
                foreach (var a in (assets as object[] ?? new object[0]).OfType<Dictionary<string, object>>())
                {
                    string name = Str(a, "name"), url = Str(a, "browser_download_url");
                    if (!Allowed(url)) continue;
                    if (name.Equals(Asset, StringComparison.OrdinalIgnoreCase))
                    {
                        object size; a.TryGetValue("size", out size);
                        x.AssetUrl = url; x.Size = size is int ? (int)size : size is long ? (long)size : 0;
                        string d = Str(a, "digest");
                        if (Regex.IsMatch(d, "^sha256:[0-9a-fA-F]{64}$")) x.Digest = d.Substring(7).ToLowerInvariant();
                    }
                    else if (name == "SHA256SUMS.txt") x.SumsUrl = url;
                    else if (name == "release-notes.json") x.NotesUrl = url;
                }
                list.Add(x);
            }
            return list.OrderByDescending(x => x.Version).ToList();
        }

        public static List<Release> List(CancellationToken ct) { return Parse(Text(Api, MaxList, ct)); }

        // Notes dans la langue de l'interface si elles existent, sinon le texte anglais de la version.
        public static string Notes(Release r, string lang, CancellationToken ct)
        {
            if (r.NotesUrl.Length > 0 && lang != "en")
                try
                {
                    var d = new JavaScriptSerializer().DeserializeObject(Text(r.NotesUrl, MaxNotes, ct)) as Dictionary<string, object>;
                    string t = d == null ? "" : Str(d, lang);
                    if (t.Trim().Length > 0) return t;
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            return r.Body;
        }

        // ================================================================ télécharger et vérifier
        // Retourne le chemin du fichier vérifié, à côté de 'target'. Le moindre écart arrête tout et supprime le fichier.
        public static string Download(Release r, string target, Action<long> progress, CancellationToken ct)
        {
            if (!r.HasAsset) throw Bad(L.T("this version has no file to download", "cette version n'a pas de fichier à télécharger"));
            string expected = r.Digest.Length > 0 ? r.Digest : r.SumsUrl.Length > 0 ? Sum(Text(r.SumsUrl, 65536, ct)) : "";
            if (expected.Length == 0) throw Bad(L.T("this version has no checksum: it cannot be verified", "cette version n'a pas de somme de contrôle : impossible de la vérifier"));
            string tmp = target + ".download";
            try
            {
                long length, done = 0;
                using (SHA256 sha = SHA256.Create())
                {
                    using (Stream s = Open(r.AssetUrl, ct, out length))
                    using (FileStream f = File.Create(tmp))
                    {
                        if (length >= 0 && length != r.Size) throw Bad(WrongSize);
                        var buf = new byte[65536]; int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            done += n;
                            if (done > r.Size) throw Bad(WrongSize);
                            sha.TransformBlock(buf, 0, n, null, 0);
                            f.Write(buf, 0, n);
                            if (progress != null) progress(done);
                        }
                    }
                    if (done != r.Size) throw Bad(WrongSize);
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    if (BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant() != expected) throw Bad(L.T("the file is not the one that was published", "le fichier n'est pas celui qui a été publié"));
                }
                using (FileStream f = File.OpenRead(tmp)) if (f.ReadByte() != 'M' || f.ReadByte() != 'Z') throw Bad(L.T("the file is not a program", "le fichier n'est pas un programme"));
                string v = (FileVersionInfo.GetVersionInfo(tmp).ProductVersion ?? "").Split('+')[0].Trim();
                if (v != r.Version.ToString()) throw Bad(L.T("the file announces another version", "le fichier annonce une autre version") + " (" + v + ")");
                return tmp;
            }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }
        static string WrongSize { get { return L.T("the file does not have the published size", "le fichier n'a pas la taille publiée"); } }

        static string Sum(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                Match m = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})[ \t*]+(\S+)$");
                if (m.Success && m.Groups[2].Value.Equals(Asset, StringComparison.OrdinalIgnoreCase)) return m.Groups[1].Value.ToLowerInvariant();
            }
            return "";
        }

        // ================================================================ installer
        public static bool CanReplace(string exe)
        {
            try { string p = exe + ".probe"; File.WriteAllText(p, ""); File.Delete(p); return true; } catch { return false; }
        }

        // Windows interdit d'écraser un programme ouvert, mais autorise à le renommer.
        public static void Install(string verified, string exe)
        {
            string old = exe + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Move(verified, exe); } catch { File.Move(old, exe); throw; }
            Cleaner.Log("UPDATE", App.Version + " -> " + (FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "?"));
        }

        public static void CleanupOld(string exe) { foreach (string s in new[] { ".old", ".download" }) try { File.Delete(exe + s); } catch { } }

        public static void Relaunch(string exe) { using (Process.Start(new ProcessStartInfo(exe, "--wait-pid " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)) { UseShellExecute = false })) { } }

        public static void OpenPage(string url)
        {
            try { Process.Start(Sys.Find("explorer.exe"), "\"" + url + "\""); } catch (Exception ex) { Toast.Show(ex.Message, true); }   // par l'Explorateur : le navigateur ne démarre pas en administrateur
        }

        // ================================================================ vérification automatique
        public static Version Available;   // plus récente que celle-ci, sinon null
        public static bool Auto { get { return Settings.On("updates", true); } }

        // Au démarrage, une fois toutes les 12 heures au plus. Hors ligne : on réessaiera la prochaine fois, sans rien dire.
        public static async void CheckInBackground(MainWindow w)
        {
            if (!Auto) return;
            Version known;
            if (Version.TryParse(Settings.Get("latest", ""), out known) && known > Current) { Available = known; w.UpdateVersion(); }
            DateTime last;
            if (DateTime.TryParse(Settings.Get("lastCheck", ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out last) && Math.Abs((DateTime.UtcNow - last.ToUniversalTime()).TotalHours) < 12) return;
            Version before = Available;
            try { Record(await Task.Run(() => List(CancellationToken.None)), w); } catch { return; }
            if (Available != null && Available != before) Toast.Show(string.Format(L.T("Version {0} of Exile is available: click its number at the bottom left.", "La version {0} d'Exile est disponible : clique sur son numéro en bas à gauche."), Available));
        }

        public static void Record(List<Release> list, MainWindow w)
        {
            Release top = list.FirstOrDefault(r => r.HasAsset);
            Available = top != null && top.Version > Current ? top.Version : null;
            Settings.Set("lastCheck", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            Settings.Set("latest", top == null ? "" : top.Version.ToString());
            w.UpdateVersion();
        }
    }
}
