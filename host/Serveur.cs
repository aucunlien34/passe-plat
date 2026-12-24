// Passe-Plat — petit serveur HTTP (port 47830) :
//  - appli mobile (fichiers du dossier mobile/) et son API /api/… (le téléphone s'identifie par son identifiant
//    et l'id de l'appareil, en en-têtes X-PP-… ou dans l'adresse) ;
//  - échanges entre PC /pc/…
// Une connexion = un fil d'exécution = une requête : les longs transferts ne bloquent rien.
// Les corps de requête et de réponse sont transmis en flux (taille illimitée).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PassePlat
{
    // Corps de requête : octets déjà lus avec les en-têtes, puis la suite de la connexion, limité à Content-Length
    class CorpsStream : Stream
    {
        readonly Stream inner;
        readonly byte[] debut;
        int posDebut;
        long reste;
        public CorpsStream(Stream inner, byte[] debut, long longueur) { this.inner = inner; this.debut = debut ?? new byte[0]; reste = longueur; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (reste <= 0) return 0;
            count = (int)Math.Min(count, reste);
            int n;
            if (posDebut < debut.Length)
            {
                n = Math.Min(count, debut.Length - posDebut);
                Buffer.BlockCopy(debut, posDebut, buffer, offset, n);
                posDebut += n;
            }
            else n = inner.Read(buffer, offset, count);
            if (n > 0) reste -= n;
            return n;
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
        public override void SetLength(long v) { throw new NotSupportedException(); }
        public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); }
    }

    class Requete
    {
        public string Methode, Chemin, Distant;
        public Dictionary<string, string> Q = new Dictionary<string, string>();
        public Dictionary<string, string> H = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public long Longueur;
        public Stream Corps, Sortie;
        public string P(string k) { string v; return Q.TryGetValue(k, out v) && v != null ? v : ""; }
        public string En(string k) { string v; return H.TryGetValue(k, out v) && v != null ? v : ""; }
    }

    class HttpErreur : Exception
    {
        public int Code;
        public HttpErreur(int code, string msg) : base(msg) { Code = code; }
    }

    class Serveur
    {
        readonly Coeur c;
        readonly string webDir;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        TcpListener tcp;
        Timer reessai;
        volatile bool arrete;
        public string Erreur;
        public string Version = "0";

        public Serveur(Coeur c, string webDir) { this.c = c; this.webDir = webDir; }

        public void Start()
        {
            if (!Ecouter())
                reessai = new Timer(_ => { if (!arrete && tcp == null && Ecouter()) { reessai.Dispose(); c.Net.Announce(true); } }, null, 5000, 5000);
        }

        bool Ecouter()
        {
            try
            {
                var l = new TcpListener(c.Net.BindAddr, c.Net.TcpPort);
                l.ExclusiveAddressUse = true;
                Reseau.NonHeritable(l.Server);
                l.Start(64);
                tcp = l;
                Erreur = null;
                new Thread(Accepter) { IsBackground = true, Name = "http" }.Start();
                return true;
            }
            catch (Exception ex)
            {
                Erreur = "Port " + c.Net.TcpPort + " indisponible (Passe-Plat déjà ouvert ?) : " + ex.Message;
                return false;
            }
        }

        public void Stop()
        {
            arrete = true;
            try { if (reessai != null) reessai.Dispose(); } catch { }
            try { if (tcp != null) tcp.Stop(); } catch { }
        }

        void Accepter()
        {
            while (!arrete)
            {
                TcpClient cl;
                try { cl = tcp.AcceptTcpClient(); }
                catch { if (arrete) return; Thread.Sleep(200); continue; }
                var client = cl;
                new Thread(() => Servir(client)) { IsBackground = true }.Start();
            }
        }

        // ---------------------------------------------------------------- lecture de la requête
        void Servir(TcpClient cl)
        {
            using (cl)
            {
                Requete r = null;
                try
                {
                    // Réseau non approuvé (hôtel, gare…) : connexion fermée sans réponse
                    if (!c.Autorise(((IPEndPoint)cl.Client.RemoteEndPoint).Address)) return;
                    cl.NoDelay = true;
                    cl.SendBufferSize = 256 * 1024;
                    cl.ReceiveBufferSize = 256 * 1024;
                    var s = cl.GetStream();
                    s.ReadTimeout = 120000;
                    s.WriteTimeout = 120000;
                    r = Lire(s);
                    if (r == null) return;
                    r.Distant = ((IPEndPoint)cl.Client.RemoteEndPoint).Address.ToString();
                    bool transfert = r.Chemin == "/pc/depot" || r.Chemin == "/pc/fichier" || r.Chemin == "/api/envoyer" || r.Chemin == "/api/fichier" || r.Chemin == "/api/scan";
                    if (transfert) c.Debut();
                    try { Router(r); }
                    finally { if (transfert) c.Fin(); }
                }
                catch (HttpErreur ex) { if (r != null) { try { Json(r, ex.Code, new Dictionary<string, object> { { "err", ex.Message } }); } catch { } } }
                catch (IOException) { }
                catch (Exception ex) { if (r != null) { try { Json(r, 500, new Dictionary<string, object> { { "err", ex.Message } }); } catch { } } }
            }
        }

        static Requete Lire(Stream s)
        {
            var buf = new byte[16384];
            int n = 0, fin = -1;
            while (fin < 0)
            {
                if (n >= buf.Length) return null;
                int k = s.Read(buf, n, buf.Length - n);
                if (k <= 0) return null;
                n += k;
                for (int i = Math.Max(0, n - k - 3); i + 3 < n; i++)
                    if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10) { fin = i; break; }
            }
            var lignes = Encoding.UTF8.GetString(buf, 0, fin).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var premiere = lignes[0].Split(' ');
            if (premiere.Length < 2) return null;
            var r = new Requete { Methode = premiere[0].ToUpperInvariant(), Sortie = s };
            string cible = premiere[1];
            int q = cible.IndexOf('?');
            r.Chemin = Uri.UnescapeDataString(q >= 0 ? cible.Substring(0, q) : cible);
            if (q >= 0)
                foreach (string part in cible.Substring(q + 1).Split('&'))
                {
                    if (part == "") continue;
                    int e = part.IndexOf('=');
                    string k = e >= 0 ? part.Substring(0, e) : part, v = e >= 0 ? part.Substring(e + 1) : "";
                    try { r.Q[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' ')); } catch { }
                }
            foreach (var l in lignes.Skip(1)) { int i = l.IndexOf(':'); if (i > 0) r.H[l.Substring(0, i).Trim()] = l.Substring(i + 1).Trim(); }
            long len = 0;
            string cl;
            if (r.H.TryGetValue("Content-Length", out cl) && !long.TryParse(cl, out len)) len = 0;
            if (len < 0) len = 0;
            var reste = new byte[n - fin - 4];
            Buffer.BlockCopy(buf, fin + 4, reste, 0, reste.Length);
            r.Longueur = len;
            r.Corps = new CorpsStream(s, reste, len);
            return r;
        }

        // ---------------------------------------------------------------- réponses
        static string Texte(int code)
        {
            switch (code)
            {
                case 200: return "OK"; case 204: return "No Content"; case 206: return "Partial Content"; case 400: return "Bad Request";
                case 401: return "Unauthorized"; case 403: return "Forbidden"; case 404: return "Not Found"; case 410: return "Gone";
                case 416: return "Range Not Satisfiable"; case 503: return "Service Unavailable"; default: return "Error";
            }
        }

        static void Entetes(Requete r, int code, IEnumerable<KeyValuePair<string, string>> h)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(Texte(code)).Append("\r\n");
            foreach (var kv in h) sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
            sb.Append("Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
            var b = Encoding.UTF8.GetBytes(sb.ToString());
            r.Sortie.Write(b, 0, b.Length);
        }

        void Json(Requete r, int code, object o)
        {
            var b = Encoding.UTF8.GetBytes(json.Serialize(o));
            Entetes(r, code, new Dictionary<string, string> { { "Content-Type", "application/json; charset=utf-8" }, { "Content-Length", b.Length.ToString() } });
            r.Sortie.Write(b, 0, b.Length);
            r.Sortie.Flush();
        }

        static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { ".html", "text/html; charset=utf-8" }, { ".js", "text/javascript; charset=utf-8" }, { ".css", "text/css; charset=utf-8" },
            { ".png", "image/png" }, { ".svg", "image/svg+xml" }, { ".webmanifest", "application/manifest+json" }, { ".json", "application/json" },
            { ".jpg", "image/jpeg" }, { ".jpeg", "image/jpeg" }, { ".gif", "image/gif" }, { ".webp", "image/webp" }, { ".heic", "image/heic" }, { ".heif", "image/heif" },
            { ".mp4", "video/mp4" }, { ".m4v", "video/x-m4v" }, { ".mov", "video/quicktime" }, { ".webm", "video/webm" }, { ".avi", "video/x-msvideo" },
            { ".mp3", "audio/mpeg" }, { ".m4a", "audio/mp4" }, { ".wav", "audio/wav" }, { ".pdf", "application/pdf" }, { ".txt", "text/plain; charset=utf-8" },
            { ".zip", "application/zip" }, { ".doc", "application/msword" }, { ".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document" },
            { ".xls", "application/vnd.ms-excel" }, { ".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
            { ".ppt", "application/vnd.ms-powerpoint" }, { ".pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation" },
        };
        static string TypeDe(string nom) { string t; return Types.TryGetValue(Path.GetExtension(nom ?? ""), out t) ? t : "application/octet-stream"; }

        static string Disposition(string nom, bool telecharger)
        {
            nom = Path.GetFileName((nom ?? "fichier").Replace('/', '\\'));
            string ascii = new string(nom.Normalize(NormalizationForm.FormD).Where(ch => ch >= 32 && ch < 127 && ch != '"' && ch != '\\').ToArray());
            if (ascii.Trim() == "") ascii = "fichier" + Path.GetExtension(nom);
            return (telecharger ? "attachment" : "inline") + "; filename=\"" + ascii + "\"; filename*=UTF-8''" + Uri.EscapeDataString(nom);
        }

        // ---------------------------------------------------------------- routes
        void Router(Requete r)
        {
            if (r.Methode == "OPTIONS") { Entetes(r, 204, new Dictionary<string, string>()); return; }
            if (r.Chemin.StartsWith("/pc/") || r.Chemin.StartsWith("/api/"))
            {
                // Code famille : demandé à tout appareil (téléphone ou PC) ; l'appli web elle-même reste servie
                string cle = r.En("X-PP-Cle");
                try { cle = Uri.UnescapeDataString(cle); } catch { }
                if (cle == "") cle = r.P("k");
                if (!c.CleOk(cle))
                {
                    Json(r, 401, new Dictionary<string, object> { { "err", cle == "" ? "Code famille demandé." : "Code famille incorrect." }, { "cle", true } });
                    return;
                }
            }
            if (r.Chemin.StartsWith("/pc/")) { RouterPc(r); return; }
            if (r.Chemin.StartsWith("/api/")) { RouterTel(r); return; }
            if (r.Methode == "GET" || r.Methode == "HEAD") { Statique(r); return; }
            throw new HttpErreur(404, "Introuvable.");
        }

        void Statique(Requete r)
        {
            string nom = r.Chemin.TrimStart('/');
            if (nom == "") nom = "index.html";
            if (nom.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == '_')) || nom.Contains("..") || !Types.ContainsKey(Path.GetExtension(nom)))
                throw new HttpErreur(404, "Introuvable.");
            string f = Path.Combine(webDir, nom);
            if (!File.Exists(f)) throw new HttpErreur(404, "Introuvable.");
            byte[] b = File.ReadAllBytes(f);
            Entetes(r, 200, new Dictionary<string, string> { { "Content-Type", TypeDe(nom) }, { "Content-Length", b.Length.ToString() } });
            if (r.Methode != "HEAD") r.Sortie.Write(b, 0, b.Length);
            r.Sortie.Flush();
        }

        static Dictionary<string, string> Args(Requete r, params string[] cles)
        {
            var a = new Dictionary<string, string>();
            foreach (string k in cles) a[k] = r.P(k);
            return a;
        }

        void RouterPc(Requete r)
        {
            string u = r.P("u");
            switch (r.Chemin)
            {
                case "/pc/presence":
                    Json(r, 200, c.Presence(u, r.P("d")));
                    return;
                case "/pc/depot":
                    if (r.Methode != "POST") throw new HttpErreur(400, "POST attendu.");
                    Json(r, 200, c.Deposer(Args(r, "u", "dest", "destType", "destNom", "de", "deNom", "deType", "nom", "scan"), r.Corps, r.Longueur));
                    return;
                case "/pc/fichier":
                    ServirEnvoi(r, u, r.P("d"), r.P("id"), r.P("dl") == "1");
                    return;
                case "/pc/retirer":
                    Json(r, 200, new Dictionary<string, object> { { "ok", c.Retirer(u, r.P("d"), r.P("id")) } });
                    return;
                case "/pc/oublier":
                    c.OublierTelephone(u, r.P("d"));
                    Json(r, 200, new Dictionary<string, object> { { "ok", true } });
                    return;
                case "/pc/renommer":
                {
                    // Renommage demandé par un autre appareil de la maison (même code famille)
                    string type = r.P("type"), id = r.P("id"), nom = Coeur.NomPropre(r.P("nom"));
                    if (nom == "") throw new HttpErreur(400, "Nom vide.");
                    if (type == "pc") { if (id == c.PcId) c.RenommerCePc(nom); else c.RenommerPcConnu(id, nom); }
                    else if (type == "tel") c.RenommerTel(u, id, nom, r.P("le"));
                    Json(r, 200, new Dictionary<string, object> { { "ok", true } });
                    return;
                }
            }
            throw new HttpErreur(404, "Requête inconnue.");
        }

        // ---------------------------------------------------------------- appli mobile
        void RouterTel(Requete r)
        {
            string ident = r.En("X-PP-User"), d = r.En("X-PP-Device"), nom = r.En("X-PP-Nom");
            try { ident = Uri.UnescapeDataString(ident); nom = Uri.UnescapeDataString(nom); } catch { }
            if (ident == "") ident = r.P("u");
            if (d == "") d = r.P("d");
            if (nom == "") nom = r.P("n");
            string u = c.MonUser; // tous les appareils du réseau (et du même code famille) se voient ; l'identifiant des anciennes versions est ignoré
            if (!Ident.IdValide(d)) throw new HttpErreur(401, "Appareil non reconnu.");
            c.NoterTelephone(u, d, nom);

            switch (r.Chemin)
            {
                case "/api/etat":
                {
                    var a = c.Annuaire(u, d);
                    var res = new Dictionary<string, object>(a);
                    res["version"] = Version;
                    res["passerelle"] = c.NomPc;
                    res["identifiant"] = Ident.Normaliser(ident);
                    Json(r, 200, res);
                    return;
                }
                case "/api/envoyer":
                {
                    if (r.Methode != "POST") throw new HttpErreur(400, "POST attendu.");
                    string fichier = r.P("nom");
                    // Un téléphone n'envoie pas de dossiers : seul le nom du fichier compte
                    fichier = fichier.Replace('\\', '/');
                    if (fichier.Contains("/")) fichier = fichier.Substring(fichier.LastIndexOf('/') + 1);
                    if (fichier.Trim() == "") fichier = "fichier";
                    var a = new Dictionary<string, string> {
                        { "u", u }, { "dest", r.P("dest") }, { "destType", r.P("destType") == "pc" ? "pc" : "tel" }, { "destNom", r.P("destNom") },
                        { "de", d }, { "deNom", nom }, { "deType", "tel" }, { "nom", fichier }, { "scan", "0" },
                    };
                    if (a["dest"] == "" || a["dest"] == d) throw new HttpErreur(400, "Destinataire invalide.");
                    Json(r, 200, c.Router(a, r.Corps, r.Longueur));
                    return;
                }
                case "/api/scan":
                {
                    if (r.Methode != "POST") throw new HttpErreur(400, "POST attendu.");
                    if (r.Longueur > 400L * 1024 * 1024) throw new HttpErreur(400, "Scan trop volumineux.");
                    var ms = new MemoryStream();
                    Fichiers.Copier(r.Corps, ms, r.Longueur, null);
                    var req = json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(ms.ToArray()));
                    var pages = new List<byte[]>();
                    var en = req.ContainsKey("pages") ? req["pages"] as System.Collections.IEnumerable : null;
                    if (en != null) foreach (object o in en) { string b64 = o as string; if (!string.IsNullOrEmpty(b64)) pages.Add(Convert.FromBase64String(b64.Substring(b64.IndexOf(',') + 1))); }
                    Json(r, 200, c.Scanner(u, d, nom, req.ContainsKey("dest") ? Convert.ToString(req["dest"]) : "", req.ContainsKey("nom") ? Convert.ToString(req["nom"]) : "", pages));
                    return;
                }
                case "/api/fichier":
                {
                    string pc = r.P("pc"), id = r.P("id");
                    bool dl = r.P("dl") == "1";
                    if (pc == c.PcId) { ServirEnvoi(r, u, d, id, dl); return; }
                    var p = c.Net.Trouver(pc);
                    if (p == null) throw new HttpErreur(404, "Le PC qui garde ce fichier n'est plus allumé.");
                    Relayer(r, p, "/pc/fichier?u=" + Uri.EscapeDataString(u) + "&d=" + Uri.EscapeDataString(d) + "&id=" + Uri.EscapeDataString(id) + (dl ? "&dl=1" : ""));
                    return;
                }
                case "/api/retirer":
                {
                    string pc = r.P("pc"), id = r.P("id");
                    bool ok;
                    if (pc == c.PcId) ok = c.Retirer(u, d, id);
                    else
                    {
                        var p = c.Net.Trouver(pc);
                        if (p == null) throw new HttpErreur(404, "Le PC qui garde ce fichier n'est plus allumé.");
                        c.Net.PostJson(p, "/pc/retirer?u=" + Uri.EscapeDataString(u) + "&d=" + Uri.EscapeDataString(d) + "&id=" + Uri.EscapeDataString(id), 5000);
                        ok = true;
                    }
                    Json(r, 200, new Dictionary<string, object> { { "ok", ok } });
                    return;
                }
            }
            throw new HttpErreur(404, "Requête inconnue.");
        }

        // Fichier gardé par ce PC, envoyé au téléphone (avec reprise par plages : vidéos, gros fichiers)
        void ServirEnvoi(Requete r, string u, string d, string id, bool dl)
        {
            var e = c.PourTelechargement(u, d, id);
            if (e == null) throw new HttpErreur(404, "Ce fichier n'est plus disponible.");
            if (!File.Exists(e.Chemin)) throw new HttpErreur(410, "Le fichier n'existe plus sur le PC « " + c.NomPc + " ».");
            using (var fs = new FileStream(e.Chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Fichiers.Tampon))
            {
                long len = fs.Length, debut = 0, fin = len - 1;
                int code = 200;
                string range = r.En("Range");
                if (range != "" && len > 0)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(range, @"^bytes=(\d*)-(\d*)$");
                    if (m.Success && (m.Groups[1].Value != "" || m.Groups[2].Value != ""))
                    {
                        if (m.Groups[1].Value == "") { debut = Math.Max(0, len - long.Parse(m.Groups[2].Value)); }
                        else { debut = long.Parse(m.Groups[1].Value); if (m.Groups[2].Value != "") fin = Math.Min(len - 1, long.Parse(m.Groups[2].Value)); }
                        if (debut > fin || debut >= len)
                        {
                            Entetes(r, 416, new Dictionary<string, string> { { "Content-Range", "bytes */" + len }, { "Content-Length", "0" } });
                            return;
                        }
                        code = 206;
                    }
                }
                long n = len == 0 ? 0 : fin - debut + 1;
                var h = new Dictionary<string, string> {
                    { "Content-Type", TypeDe(e.Nom) }, { "Content-Length", n.ToString() }, { "Accept-Ranges", "bytes" },
                    { "Content-Disposition", Disposition(e.Nom, dl) },
                };
                if (code == 206) h["Content-Range"] = "bytes " + debut + "-" + fin + "/" + len;
                Entetes(r, code, h);
                if (r.Methode == "HEAD") { r.Sortie.Flush(); return; }
                fs.Position = debut;
                Fichiers.Copier(fs, r.Sortie, n, k => c.Telechargement(e, debut + k, false, d));
                r.Sortie.Flush();
                // Récupéré seulement quand toutes les plages du fichier ont été transmises
                if (c.ToutServi(e, debut, len == 0 ? 0 : fin, len)) c.Telechargement(e, len, true, d);
            }
        }

        // Retransmet la réponse d'un autre PC (en flux)
        void Relayer(Requete r, Pair p, string chemin)
        {
            using (var resp = c.Net.GetFlux(p, chemin, r.En("Range"), r.Methode == "HEAD" ? "HEAD" : "GET"))
            {
                var h = new Dictionary<string, string>();
                foreach (string k in new[] { "Content-Type", "Content-Length", "Content-Range", "Accept-Ranges", "Content-Disposition" })
                {
                    string v = resp.Headers[k];
                    if (!string.IsNullOrEmpty(v)) h[k] = v;
                }
                Entetes(r, (int)resp.StatusCode, h);
                if (r.Methode == "HEAD") { r.Sortie.Flush(); return; }
                using (var s = resp.GetResponseStream())
                {
                    var buf = new byte[Fichiers.Tampon];
                    int k;
                    while ((k = s.Read(buf, 0, buf.Length)) > 0) r.Sortie.Write(buf, 0, k);
                }
                r.Sortie.Flush();
            }
        }
    }
}
