// Passe-Plat — cœur de l'application (sans interface) :
//  - compte (identifiant) : chaque appareil s'annonce avec une empreinte de l'identifiant ;
//    un appareil ne voit que les appareils du même identifiant ;
//  - boîte d'envoi : fichiers en attente pour un téléphone (récupérés par le téléphone) ou pour un PC éteint
//    (poussés dès qu'il réapparaît) ;
//  - réception : fichiers écrits EN FLUX sur le disque (aucune limite de taille, jamais chargés en mémoire) ;
//  - scans : pages photographiées par le téléphone → PDF assemblé ici.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PassePlat
{
    class Config
    {
        public string PcId { get; set; }
        public string Identifiant { get; set; }   // ancien compte (avant 0.2.0) : ne sert plus
        public bool Configure { get; set; }
        public string NomPc { get; set; }
        public string DossierReception { get; set; }
        public string DossierScans { get; set; }
        public bool DemarrageAuto { get; set; }
        public bool AvertiFond { get; set; }
        public string DerniereVersion { get; set; }
        public string CodeFamille { get; set; }          // vide : pas de code
        public bool ReseauxInit { get; set; }            // réseaux du moment approuvés au premier lancement de la 0.3.0
        public List<ReseauConnu> Reseaux { get; set; }
    }

    class ReseauConnu
    {
        public string Cle { get; set; }
        public string Nom { get; set; }
        public bool Ok { get; set; }
        public string Vu { get; set; }
    }

    class TelConnu
    {
        public string Id { get; set; }
        public string Nom { get; set; }
        public string User { get; set; }
        public string Vu { get; set; }
        // Renommé depuis un autre appareil : nom à faire adopter par le téléphone, et quand (gardé 30 jours)
        public string NomImpose { get; set; }
        public string ImposeLe { get; set; }
    }

    class PcConnu
    {
        public string Id { get; set; }
        public string Nom { get; set; }
        public string User { get; set; }
        public string Addr { get; set; }
        public int Port { get; set; }
        public string Vu { get; set; }
    }

    class Envoi
    {
        public string Id { get; set; }
        public string User { get; set; }       // empreinte de l'identifiant
        public string Dest { get; set; }       // id de l'appareil destinataire
        public string DestNom { get; set; }
        public string DestType { get; set; }   // « pc » ou « tel »
        public string De { get; set; }
        public string DeNom { get; set; }
        public string DeType { get; set; }
        public string Nom { get; set; }        // nom du fichier (peut contenir « dossier/sous-dossier/… » vers un PC)
        public long Taille { get; set; }
        public string Chemin { get; set; }     // fichier sur ce PC (original, ou copie de transit)
        public bool Temporaire { get; set; }   // copie de transit à supprimer après livraison
        public bool Scan { get; set; }
        public string Cree { get; set; }
        public string Statut { get; set; }     // attente, livre, erreur
        public string Erreur { get; set; }
        public string LivreLe { get; set; }
        public long Fait { get; set; }
        public int Essais { get; set; }
        // Plages déjà servies au téléphone (non enregistré) : « récupéré » seulement quand tout le fichier a été lu
        [ScriptIgnore] public List<long[]> Servi = new List<long[]>();
    }

    class Histo
    {
        public string Id { get; set; }
        public string Sens { get; set; }       // recu, envoye
        public string Nom { get; set; }
        public long Taille { get; set; }
        public string Chemin { get; set; }
        public string Autre { get; set; }
        public string Quand { get; set; }
        public bool Scan { get; set; }
    }

    class Stock
    {
        public List<TelConnu> Telephones { get; set; }
        public List<PcConnu> Pcs { get; set; }
        public List<Envoi> Boite { get; set; }
        public List<Histo> Historique { get; set; }
    }

    static class Ident
    {
        // « Matthieu », « matthieu » et « MATTHIEU » sont le même compte (accents et espaces ignorés)
        public static string Normaliser(string s)
        {
            s = (s ?? "").Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            bool espace = false;
            foreach (char ch in s)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsWhiteSpace(ch)) { if (!espace && sb.Length > 0) sb.Append(' '); espace = true; continue; }
                espace = false;
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        public static string Hash(string identifiant)
        {
            string n = Normaliser(identifiant);
            if (n == "") return "";
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes("passe-plat|" + n))).Replace("-", "").Substring(0, 20).ToLowerInvariant();
        }

        // Depuis 0.2.0 : un seul groupe, tous les appareils Passe-Plat du réseau se voient
        public static readonly string Commun = Hash("tous les appareils du reseau");

        // Code famille : sans espaces, sans accents, en minuscules (« Les Martin » = « lesmartin »)
        public static string NormCode(string s) { return Normaliser(s).Replace(" ", ""); }
        // Groupe des appareils qui partagent un code (annoncé sur le réseau : ce n'est pas le code lui-même)
        public static string Groupe(string code) { code = NormCode(code); return code == "" ? Commun : Hash("groupe famille|" + code); }

        public static string NouvelId() { return Guid.NewGuid().ToString("N").Substring(0, 16); }

        public static bool IdValide(string id)
        {
            return !string.IsNullOrEmpty(id) && id.Length >= 6 && id.Length <= 40 && id.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-');
        }
    }

    static class Dossiers
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out string path);

        public static string Telechargements()
        {
            string t = Environment.GetEnvironmentVariable("PP_DOWNLOADS");
            if (t != null) return t;
            try
            {
                string p;
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0 && !string.IsNullOrEmpty(p)) return p;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public static string Bureau()
        {
            return Environment.GetEnvironmentVariable("PP_DESKTOP") ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }
    }

    static class Fichiers
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        public const int Tampon = 256 * 1024;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string nom, uint acces, uint partage, IntPtr secu, uint creation, uint attributs, IntPtr modele);

        // « Marque du Web » (flux Zone.Identifier, zone Internet) : comme pour un fichier téléchargé, Windows
        // (SmartScreen) avertit avant de lancer un programme reçu, et Office ouvre le document en mode protégé.
        public static void MarquerInternet(string chemin)
        {
            try
            {
                using (var h = CreateFileW(chemin + ":Zone.Identifier", 0x40000000, 0, IntPtr.Zero, 2, 0x80, IntPtr.Zero))
                {
                    if (h.IsInvalid) return;
                    using (var fs = new FileStream(h, FileAccess.Write))
                    {
                        var b = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                        fs.Write(b, 0, b.Length);
                    }
                }
            }
            catch { }
        }

        // Vrai PDF : extension .pdf ET contenu commençant par « %PDF- »
        public static bool EstPdf(string chemin)
        {
            try
            {
                if (!string.Equals(Path.GetExtension(chemin), ".pdf", StringComparison.OrdinalIgnoreCase)) return false;
                var b = new byte[5];
                using (var fs = File.OpenRead(chemin)) if (fs.Read(b, 0, 5) != 5) return false;
                return Encoding.ASCII.GetString(b) == "%PDF-";
            }
            catch { return false; }
        }

        // Écriture sûre d'un petit fichier (configuration) : fichier temporaire puis remplacement
        public static void Ecrire(string file, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, content, Utf8);
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(file)) File.Replace(tmp, file, null, true); else File.Move(tmp, file);
                    return;
                }
                catch (IOException) { if (i >= 5) { File.Copy(tmp, file, true); try { File.Delete(tmp); } catch { } return; } }
                catch (UnauthorizedAccessException) { if (i >= 5) throw; }
                Thread.Sleep(150 * (i + 1));
            }
        }

        static readonly string[] Reserves = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        public static string Segment(string s)
        {
            s = s ?? "";
            foreach (char ch in Path.GetInvalidFileNameChars()) s = s.Replace(ch.ToString(), "_");
            s = s.Trim().TrimEnd('.', ' ');
            if (s == "" || s == "." || s == "..") s = "fichier";
            string bas = Path.GetFileNameWithoutExtension(s).ToUpperInvariant();
            if (Reserves.Contains(bas)) s = "_" + s;
            if (s.Length > 150)
            {
                string ext = Path.GetExtension(s);
                if (ext.Length > 20) ext = "";
                s = s.Substring(0, 150 - ext.Length) + ext;
            }
            return s;
        }

        // « Vacances/Jour 1/photo.jpg » → chemin relatif sûr (aucune sortie du dossier possible)
        public static string CheminRelatif(string nom)
        {
            var parts = (nom ?? "").Replace('\\', '/').Split('/')
                .Where(p => p.Trim() != "" && p.Trim() != "." && p.Trim() != "..")
                .Select(Segment).ToList();
            if (parts.Count == 0) parts.Add("fichier");
            if (parts.Count > 12) parts = parts.Skip(parts.Count - 12).ToList();
            return string.Join("\\", parts);
        }

        // Nom libre : « photo.jpg », sinon « photo (2).jpg »…
        public static string Libre(string chemin)
        {
            if (!File.Exists(chemin) && !Directory.Exists(chemin)) return chemin;
            string dir = Path.GetDirectoryName(chemin), bas = Path.GetFileNameWithoutExtension(chemin), ext = Path.GetExtension(chemin);
            for (int i = 2; ; i++)
            {
                string f = Path.Combine(dir, bas + " (" + i + ")" + ext);
                if (!File.Exists(f) && !Directory.Exists(f)) return f;
            }
        }

        public static string Taille(long n)
        {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            if (n < 1024) return n + " o";
            if (n < 1024L * 1024) return (n / 1024.0).ToString("0", fr) + " Ko";
            if (n < 1024L * 1024 * 1024) return (n / 1048576.0).ToString(n < 10L * 1048576 ? "0.0" : "0", fr) + " Mo";
            return (n / 1073741824.0).ToString("0.0", fr) + " Go";
        }

        public static void VerifierEspace(string dir, long taille)
        {
            long libre = -1;
            try { libre = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))).AvailableFreeSpace; } catch { }
            if (libre >= 0 && libre < taille + 64L * 1024 * 1024)
                throw new Exception("Espace disque insuffisant sur le PC « " + Environment.MachineName + " » : " + Taille(taille) + " à recevoir, " + Taille(Math.Max(0, libre)) + " libres.");
        }

        // Réception en flux : écrit exactement « taille » octets dans un fichier partiel caché, puis le renomme.
        // Si la connexion est coupée, le fichier partiel est supprimé (jamais de fichier tronqué).
        public static string RecevoirFlux(string dossier, string nomRel, Stream src, long taille, Action<long> progres)
        {
            string cible = Path.Combine(dossier, CheminRelatif(nomRel));
            string dir = Path.GetDirectoryName(cible);
            Directory.CreateDirectory(dir);
            VerifierEspace(dir, taille);
            string part = Path.Combine(dir, "~" + Path.GetFileName(cible) + "." + Ident.NouvelId().Substring(0, 6) + ".partiel");
            try
            {
                using (var fs = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, Tampon))
                {
                    try { File.SetAttributes(part, FileAttributes.Hidden); } catch { }
                    if (taille > 0) { try { fs.SetLength(taille); fs.Position = 0; } catch { } } // réserve la place d'un coup
                    Copier(src, fs, taille, progres);
                }
                try { File.SetAttributes(part, FileAttributes.Normal); } catch { }
                string fin = Libre(cible);
                File.Move(part, fin);
                return fin;
            }
            catch
            {
                try { File.Delete(part); } catch { }
                throw;
            }
        }

        // Copie exactement « taille » octets (erreur si la source s'arrête avant)
        public static void Copier(Stream src, Stream dst, long taille, Action<long> progres)
        {
            var buf = new byte[Tampon];
            long fait = 0;
            while (fait < taille)
            {
                int n = src.Read(buf, 0, (int)Math.Min(buf.Length, taille - fait));
                if (n <= 0) throw new IOException("Transfert interrompu (" + Taille(fait) + " sur " + Taille(taille) + ").");
                dst.Write(buf, 0, n);
                fait += n;
                if (progres != null) progres(fait);
            }
        }
    }

    // ---------------------------------------------------------------- PDF (scans)
    static class Pdf
    {
        static void TailleJpeg(byte[] j, out int w, out int h, out int comp)
        {
            w = h = 0; comp = 3;
            if (j.Length < 4 || j[0] != 0xFF || j[1] != 0xD8) throw new Exception("Image non JPEG.");
            int i = 2;
            while (i + 9 < j.Length)
            {
                if (j[i] != 0xFF) { i++; continue; }
                byte m = j[i + 1];
                if (m == 0xFF) { i++; continue; }
                if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
                int len = (j[i + 2] << 8) | j[i + 3];
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                {
                    h = (j[i + 5] << 8) | j[i + 6];
                    w = (j[i + 7] << 8) | j[i + 8];
                    comp = j[i + 9];
                    return;
                }
                i += 2 + len;
            }
            throw new Exception("Image JPEG illisible.");
        }

        // Une page par photo (JPEG intégré tel quel), largeur A4
        public static byte[] DepuisJpegs(List<byte[]> jpegs)
        {
            var ms = new MemoryStream();
            var offsets = new List<long>();
            Action<string> w = (t) => { var b = Encoding.ASCII.GetBytes(t); ms.Write(b, 0, b.Length); };
            Func<string> obj = () => { offsets.Add(ms.Position); return offsets.Count + " 0 obj\n"; };
            var inv = CultureInfo.InvariantCulture;
            w("%PDF-1.4\n%âã\n");
            int n = jpegs.Count;
            w(obj() + "<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            w(obj() + "<< /Type /Pages /Count " + n + " /Kids [" + string.Join(" ", Enumerable.Range(0, n).Select(k => (3 + 3 * k) + " 0 R")) + "] >>\nendobj\n");
            for (int k = 0; k < n; k++)
            {
                int iw, ih, comp;
                TailleJpeg(jpegs[k], out iw, out ih, out comp);
                double W = iw > ih ? 842 : 595, H = Math.Round(W * ih / iw, 2);
                string ws = W.ToString(inv), hs = H.ToString(inv);
                int page = 3 + 3 * k;
                w(obj() + "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + ws + " " + hs + "] /Resources << /XObject << /Im0 " + (page + 2) + " 0 R >> >> /Contents " + (page + 1) + " 0 R >>\nendobj\n");
                string cont = "q " + ws + " 0 0 " + hs + " 0 0 cm /Im0 Do Q";
                w(obj() + "<< /Length " + cont.Length + " >>\nstream\n" + cont + "\nendstream\nendobj\n");
                w(obj() + "<< /Type /XObject /Subtype /Image /Width " + iw + " /Height " + ih + " /ColorSpace " + (comp == 1 ? "/DeviceGray" : comp == 4 ? "/DeviceCMYK" : "/DeviceRGB") +
                  " /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpegs[k].Length + " >>\nstream\n");
                ms.Write(jpegs[k], 0, jpegs[k].Length);
                w("\nendstream\nendobj\n");
            }
            long xref = ms.Position;
            w("xref\n0 " + (offsets.Count + 1) + "\n0000000000 65535 f \n");
            foreach (long o in offsets) w(o.ToString("D10") + " 00000 n \n");
            w("trailer\n<< /Size " + (offsets.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            return ms.ToArray();
        }
    }

    // ---------------------------------------------------------------- Cœur
    class Coeur
    {
        public readonly string DataDir, LocalDir, TransitDir;
        public readonly bool Test;
        readonly object gate = new object();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        public Config Cfg;
        Stock stock;
        public Reseau Net;
        int actifs;
        public int Actifs { get { return actifs; } }                // transferts en cours (mise à jour automatique reportée)
        public void Debut() { Interlocked.Increment(ref actifs); }
        public void Fin() { Interlocked.Decrement(ref actifs); }
        public Action<string, object> Emit = delegate { };
        DateTime scanJusqua = DateTime.MinValue;
        volatile bool sale;
        DateTime dernierVuSauve = DateTime.MinValue;
        Timer saveTimer, menageTimer, livraisonTimer;
        readonly HashSet<string> enCours = new HashSet<string>();
        DateTime dernierMenagePartiels = DateTime.MinValue;
        readonly Dictionary<string, DateTime> dernierProgres = new Dictionary<string, DateTime>();

        public Coeur()
        {
            string test = Environment.GetEnvironmentVariable("PP_DATA_DIR");
            Test = test != null;
            DataDir = test ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Passe-Plat");
            LocalDir = test ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Passe-Plat");
            TransitDir = Path.Combine(LocalDir, "Transit");
            Charger();
        }

        public void Start()
        {
            saveTimer = new Timer(_ => { if (sale) SauverStock(); }, null, 2000, 2000);
            menageTimer = new Timer(_ => Menage(), null, 30000, 10 * 60000);
            livraisonTimer = new Timer(_ => Livrer(), null, 5000, 20000);
        }

        public void Stop()
        {
            try { saveTimer.Dispose(); menageTimer.Dispose(); livraisonTimer.Dispose(); if (reseauxTimer != null) reseauxTimer.Dispose(); } catch { }
            if (sale) SauverStock();
        }

        string ConfigFile { get { return Path.Combine(DataDir, "config.json"); } }
        string StockFile { get { return Path.Combine(DataDir, "etat.json"); } }

        void Charger()
        {
            try { if (File.Exists(ConfigFile)) Cfg = json.Deserialize<Config>(File.ReadAllText(ConfigFile, Encoding.UTF8)); } catch { Cfg = null; }
            if (Cfg == null) Cfg = new Config { DemarrageAuto = true };
            if (string.IsNullOrEmpty(Cfg.PcId)) { Cfg.PcId = Ident.NouvelId(); SauverConfig(); }
            try { if (File.Exists(StockFile)) stock = json.Deserialize<Stock>(File.ReadAllText(StockFile, Encoding.UTF8)); } catch { stock = null; }
            if (stock == null) stock = new Stock();
            if (stock.Telephones == null) stock.Telephones = new List<TelConnu>();
            if (stock.Pcs == null) stock.Pcs = new List<PcConnu>();
            if (stock.Boite == null) stock.Boite = new List<Envoi>();
            if (stock.Historique == null) stock.Historique = new List<Histo>();
            // Envoi interrompu par la fermeture : repart au début
            foreach (var e in stock.Boite) if (e.Statut == "attente") e.Fait = 0;
            if (Cfg.Reseaux == null) Cfg.Reseaux = new List<ReseauConnu>();
            Cfg.CodeFamille = Ident.NormCode(Cfg.CodeFamille);
            monUser = Ident.Groupe(Cfg.CodeFamille);
            // Avant 0.2.0, chaque identifiant formait un groupe à part : tout rejoint le groupe (code famille)
            foreach (var e in stock.Boite) e.User = monUser;
            foreach (var t in stock.Telephones) t.User = monUser;
        }

        // ---------------------------------------------------------------- code famille
        string monUser;
        public string Cle { get { return Cfg.CodeFamille ?? ""; } }
        public bool CleOk(string fournie) { return Cle == "" || Ident.NormCode(fournie) == Cle; }

        public void DefinirCode(string code)
        {
            code = Ident.NormCode(code);
            if (code.Length > 40) throw new Exception("Code famille trop long (40 caractères au plus).");
            lock (gate)
            {
                Cfg.CodeFamille = code;
                monUser = Ident.Groupe(code);
                foreach (var e in stock.Boite) e.User = monUser;
                foreach (var t in stock.Telephones) t.User = monUser;
            }
            SauverConfig();
            Modifie();
            lock (cacheAnnuaire) cacheAnnuaire.Clear();
        }

        // ---------------------------------------------------------------- réseaux de confiance
        volatile List<KeyValuePair<IPAddress, IPAddress>> autorisees = new List<KeyValuePair<IPAddress, IPAddress>>();
        List<ReseauActuel> actuels = new List<ReseauActuel>();
        readonly HashSet<string> signales = new HashSet<string>();
        Timer reseauxTimer;

        public bool Autorise(IPAddress a)
        {
            if (a == null) return false;
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (IPAddress.IsLoopback(a)) return true;
            if (a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
            foreach (var l in autorisees) if (Confiance.MemeReseau(l.Key, a, l.Value)) return true;
            return false;
        }

        public List<KeyValuePair<IPAddress, IPAddress>> Autorisees() { return autorisees; }

        public void SurveillerReseaux()
        {
            VerifierReseaux();
            reseauxTimer = new Timer(_ => VerifierReseaux(), null, 10000, 10000);
            try { System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (s, e) => { try { reseauxTimer.Change(1500, 10000); } catch { } }; } catch { }
        }

        readonly object verifGate = new object();
        public void VerifierReseaux()
        {
            if (!Monitor.TryEnter(verifGate)) return;
            try
            {
                var act = Confiance.Actuels();
                var nouveaux = new List<ReseauActuel>();
                bool sauver = false;
                lock (gate)
                {
                    if (!Cfg.ReseauxInit)
                    {
                        // Mise à jour vers la 0.3.0 ou première installation : les réseaux du moment sont approuvés
                        foreach (var r in act) if (!Cfg.Reseaux.Any(x => x.Cle == r.Cle)) Cfg.Reseaux.Add(new ReseauConnu { Cle = r.Cle, Nom = r.Nom, Ok = true, Vu = Maintenant() });
                        Cfg.ReseauxInit = true;
                        sauver = true;
                    }
                    foreach (var r in act)
                    {
                        var k = Cfg.Reseaux.FirstOrDefault(x => x.Cle == r.Cle);
                        if (k == null) { if (signales.Add(r.Cle)) nouveaux.Add(r); continue; }
                        if (k.Nom != r.Nom || IlYa(k.Vu) > 86400) { k.Nom = r.Nom; k.Vu = Maintenant(); sauver = true; }
                    }
                    actuels = act;
                }
                if (sauver) SauverConfig();
                MajAutorisees();
                foreach (var r in nouveaux) Emit("reseau", new Dictionary<string, object> { { "cle", r.Cle }, { "nom", r.Nom } });
            }
            catch { }
            finally { Monitor.Exit(verifGate); }
        }

        void MajAutorisees()
        {
            List<KeyValuePair<IPAddress, IPAddress>> l;
            lock (gate) l = actuels.Where(r => Cfg.Reseaux.Any(x => x.Cle == r.Cle && x.Ok)).SelectMany(r => r.Adresses).ToList();
            var avant = autorisees;
            autorisees = l;
            bool change = avant.Count != l.Count || avant.Zip(l, (a, b) => !a.Key.Equals(b.Key) || !a.Value.Equals(b.Value)).Any(x => x);
            if (change)
            {
                if (l.Count > 0 && Net != null) { try { Net.Announce(true); } catch { } }
                Emit("reseaux", null);
            }
        }

        public Dictionary<string, object> ListeReseaux()
        {
            var res = new List<object>();
            bool connecteOk = false, connecteAttente = false;
            lock (gate)
            {
                foreach (var r in actuels)
                {
                    var k = Cfg.Reseaux.FirstOrDefault(x => x.Cle == r.Cle);
                    string etat = k == null ? "attente" : k.Ok ? "ok" : "non";
                    if (etat == "ok") connecteOk = true;
                    if (etat == "attente") connecteAttente = true;
                    res.Add(new Dictionary<string, object> { { "cle", r.Cle }, { "nom", r.Nom }, { "etat", etat }, { "connecte", true } });
                }
                foreach (var k in Cfg.Reseaux.Where(x => !actuels.Any(r => r.Cle == x.Cle)).OrderByDescending(x => x.Vu))
                    res.Add(new Dictionary<string, object> { { "cle", k.Cle }, { "nom", k.Nom }, { "etat", k.Ok ? "ok" : "non" }, { "connecte", false } });
            }
            return new Dictionary<string, object> {
                { "reseaux", res }, { "connecteOk", connecteOk }, { "connecteAttente", connecteAttente },
                { "code", Cle }, { "autresCode", Net == null ? new List<string>() : Net.AutresGroupes() },
            };
        }

        public void ChoisirReseau(string cle, bool ok)
        {
            lock (gate)
            {
                var k = Cfg.Reseaux.FirstOrDefault(x => x.Cle == cle);
                if (k == null)
                {
                    var r = actuels.FirstOrDefault(x => x.Cle == cle);
                    if (r == null) throw new Exception("Ce réseau n'est plus connecté.");
                    k = new ReseauConnu { Cle = cle, Nom = r.Nom };
                    Cfg.Reseaux.Add(k);
                }
                k.Ok = ok;
                k.Vu = Maintenant();
            }
            SauverConfig();
            MajAutorisees();
            Emit("reseaux", null);
        }

        public void OublierReseau(string cle)
        {
            lock (gate) { Cfg.Reseaux.RemoveAll(x => x.Cle == cle); signales.Remove(cle); }
            SauverConfig();
            MajAutorisees();
            VerifierReseaux();
            Emit("reseaux", null);
        }

        public void SauverConfig()
        {
            lock (gate) { try { Fichiers.Ecrire(ConfigFile, json.Serialize(Cfg)); } catch { } }
        }

        void SauverStock()
        {
            string s;
            lock (gate) { sale = false; s = json.Serialize(stock); }
            try { Fichiers.Ecrire(StockFile, s); } catch { sale = true; }
        }

        void Modifie() { sale = true; }

        public string PcId { get { return Cfg.PcId; } }
        public string MonUser { get { return monUser; } }
        public string NomPc { get { return string.IsNullOrWhiteSpace(Cfg.NomPc) ? Environment.MachineName : Cfg.NomPc.Trim(); } }
        public string DossierReception { get { return string.IsNullOrWhiteSpace(Cfg.DossierReception) ? Dossiers.Telechargements() : Cfg.DossierReception; } }
        public string DossierScans { get { return string.IsNullOrWhiteSpace(Cfg.DossierScans) ? Dossiers.Bureau() : Cfg.DossierScans; } }

        static string Maintenant() { return DateTime.UtcNow.ToString("o"); }
        static double IlYa(string iso)
        {
            DateTime d;
            if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d)) return 1e9;
            return (DateTime.UtcNow - d.ToUniversalTime()).TotalSeconds;
        }

        // ---------------------------------------------------------------- appareils
        public void NoterPc(string id, string nom, string user, string addr, int port)
        {
            lock (gate)
            {
                var p = stock.Pcs.FirstOrDefault(x => x.Id == id);
                if (p == null) { p = new PcConnu { Id = id }; stock.Pcs.Add(p); Modifie(); }
                if (p.Nom != nom || p.User != user || p.Addr != addr || p.Port != port) { p.Nom = nom; p.User = user; p.Addr = addr; p.Port = port; Modifie(); }
                p.Vu = Maintenant();
            }
        }

        public List<PcConnu> PcsConnus()
        {
            lock (gate) return stock.Pcs.ToList();
        }

        public void NoterTelephone(string u, string d, string nom)
        {
            if (string.IsNullOrWhiteSpace(nom)) nom = "Téléphone";
            if (nom.Length > 60) nom = nom.Substring(0, 60);
            lock (gate)
            {
                var t = stock.Telephones.FirstOrDefault(x => x.Id == d);
                bool nouveau = t == null;
                if (nouveau) { t = new TelConnu { Id = d }; stock.Telephones.Add(t); }
                if (nouveau || t.Nom != nom || t.User != u) { t.Nom = nom; t.User = u; Modifie(); }
                t.Vu = Maintenant();
                if ((DateTime.UtcNow - dernierVuSauve).TotalMinutes > 5) { dernierVuSauve = DateTime.UtcNow; Modifie(); }
                if (nouveau && u == MonUser) Emit("etat", null);
            }
        }

        // ---------------------------------------------------------------- renommage
        public static string NomPropre(string nom)
        {
            nom = System.Text.RegularExpressions.Regex.Replace(nom ?? "", @"\s+", " ").Trim();
            if (nom.Length > 40) nom = nom.Substring(0, 40).Trim();
            return nom;
        }

        // Nouveau nom de ce PC (depuis ses Paramètres ou depuis un autre appareil)
        public void RenommerCePc(string nom)
        {
            nom = NomPropre(nom);
            Cfg.NomPc = nom == "" || nom == Environment.MachineName ? null : nom;
            SauverConfig();
            ViderCache();
            if (Net != null) Net.Announce(true);
            Emit("nom", null);
            Emit("etat", null);
        }

        // Nom d'un autre PC, mis à jour ici tout de suite (son annonce suivra)
        public void RenommerPcConnu(string id, string nom)
        {
            lock (gate)
            {
                var p = stock.Pcs.FirstOrDefault(x => x.Id == id);
                if (p != null && p.Nom != nom) { p.Nom = nom; Modifie(); }
            }
            ViderCache();
            Emit("etat", null);
        }

        // Téléphone renommé depuis un autre appareil : le nom lui sera donné à sa prochaine connexion
        public void RenommerTel(string u, string d, string nom, string le)
        {
            nom = NomPropre(nom);
            if (nom == "") return;
            DateTime t0;
            if (!DateTime.TryParse(le, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t0)) le = Maintenant();
            lock (gate)
            {
                var t = stock.Telephones.FirstOrDefault(x => x.Id == d && x.User == u);
                if (t == null) return;
                t.Nom = nom; t.NomImpose = nom; t.ImposeLe = le;
                Modifie();
            }
            ViderCache();
            Emit("etat", null);
        }

        public void OublierTelephone(string u, string d)
        {
            lock (gate) stock.Telephones.RemoveAll(t => t.Id == d && t.User == u);
            Modifie();
        }

        public bool ScanActif { get { return DateTime.UtcNow < scanJusqua; } }
        public void DemanderScan(bool oui) { scanJusqua = oui ? DateTime.UtcNow.AddMinutes(10) : DateTime.MinValue; }

        Dictionary<string, object> EnvoiDict(Envoi e)
        {
            return new Dictionary<string, object> {
                { "id", e.Id }, { "pc", PcId }, { "pcNom", NomPc }, { "nom", e.Nom }, { "taille", e.Taille }, { "fait", e.Fait },
                { "de", e.De }, { "deNom", e.DeNom }, { "deType", e.DeType }, { "dest", e.Dest }, { "destNom", e.DestNom }, { "destType", e.DestType },
                { "cree", e.Cree }, { "statut", e.Statut }, { "erreur", e.Erreur ?? "" }, { "livreLe", e.LivreLe ?? "" }, { "scan", e.Scan },
                { "temporaire", e.Temporaire },
            };
        }

        // Ce que ce PC sait pour un appareil donné (réponse à /pc/presence et partie locale de l'annuaire)
        public Dictionary<string, object> Presence(string u, string d)
        {
            var r = new Dictionary<string, object>();
            r["pc"] = new Dictionary<string, object> { { "id", PcId }, { "nom", NomPc }, { "user", MonUser } };
            lock (gate)
            {
                r["tels"] = stock.Telephones.Where(t => t.User == u).Select(t => {
                    var x = new Dictionary<string, object> { { "id", t.Id }, { "nom", t.Nom }, { "ilya", IlYa(t.Vu) } };
                    if (!string.IsNullOrEmpty(t.NomImpose)) { x["impose"] = t.NomImpose; x["imposeLe"] = t.ImposeLe ?? ""; x["imposeIlya"] = IlYa(t.ImposeLe); }
                    return (object)x;
                }).ToList();
                r["recus"] = stock.Boite.Where(e => e.User == u && e.Dest == d && e.DestType == "tel").Select(e => (object)EnvoiDict(e)).ToList();
                r["envoyes"] = stock.Boite.Where(e => e.User == u && e.De == d && e.Statut != "livre").Select(e => (object)EnvoiDict(e)).ToList();
            }
            r["scan"] = u == MonUser && ScanActif;
            return r;
        }

        readonly Dictionary<string, KeyValuePair<DateTime, Dictionary<string, object>>> cacheAnnuaire = new Dictionary<string, KeyValuePair<DateTime, Dictionary<string, object>>>();

        static IEnumerable<Dictionary<string, object>> Liste(Dictionary<string, object> d, string k)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) yield break;
            var en = v as System.Collections.IEnumerable;
            if (en == null) yield break;
            foreach (object o in en) { var x = o as Dictionary<string, object>; if (x != null) yield return x; }
        }
        static string S(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; }

        // Tous les appareils d'un compte, vus depuis ce PC : PC du compte (annonces réseau) et téléphones
        // (connus de n'importe quel PC de la maison), plus les fichiers en attente pour / depuis l'appareil « d ».
        public Dictionary<string, object> Annuaire(string u, string d)
        {
            string cle = u + "|" + d;
            lock (cacheAnnuaire)
            {
                KeyValuePair<DateTime, Dictionary<string, object>> c;
                if (cacheAnnuaire.TryGetValue(cle, out c) && (DateTime.UtcNow - c.Key).TotalMilliseconds < 1200) return c.Value;
            }
            var presences = new List<Dictionary<string, object>> { Presence(u, d) };
            presences.AddRange(Net.Interroger(u, d));

            var enLigne = new HashSet<string>(Net.EnLigne().Select(p => p.Id));
            var appareils = new List<object>();
            var pcsVus = new HashSet<string>();
            if (MonUser == u)
            {
                appareils.Add(new Dictionary<string, object> { { "id", PcId }, { "nom", NomPc }, { "type", "pc" }, { "enLigne", true }, { "moi", PcId == d } });
                pcsVus.Add(PcId);
            }
            foreach (var p in PcsConnus().Where(x => x.User == u && x.Id != PcId).OrderBy(x => x.Nom))
            {
                pcsVus.Add(p.Id);
                appareils.Add(new Dictionary<string, object> { { "id", p.Id }, { "nom", p.Nom }, { "type", "pc" }, { "enLigne", enLigne.Contains(p.Id) }, { "moi", p.Id == d } });
            }
            var tels = new Dictionary<string, KeyValuePair<string, double>>();
            // Renommage le plus récent de chaque téléphone : [nom, date, âge en secondes]
            var imposes = new Dictionary<string, Tuple<string, string, double>>();
            foreach (var pr in presences)
                foreach (var t in Liste(pr, "tels"))
                {
                    string id = S(t, "id");
                    double ilya;
                    if (!double.TryParse(S(t, "ilya"), NumberStyles.Float, CultureInfo.InvariantCulture, out ilya)) ilya = 1e9;
                    KeyValuePair<string, double> deja;
                    if (!tels.TryGetValue(id, out deja) || ilya < deja.Value) tels[id] = new KeyValuePair<string, double>(S(t, "nom"), ilya);
                    double iIlya;
                    if (S(t, "impose") != "" && double.TryParse(S(t, "imposeIlya"), NumberStyles.Float, CultureInfo.InvariantCulture, out iIlya))
                    {
                        Tuple<string, string, double> di;
                        if (!imposes.TryGetValue(id, out di) || iIlya < di.Item3) imposes[id] = Tuple.Create(S(t, "impose"), S(t, "imposeLe"), iIlya);
                    }
                }
            // Renommé après sa dernière connexion : on affiche déjà le nouveau nom
            foreach (var kv in imposes)
            {
                KeyValuePair<string, double> t;
                if (tels.TryGetValue(kv.Key, out t) && kv.Value.Item3 < t.Value) tels[kv.Key] = new KeyValuePair<string, double>(kv.Value.Item1, t.Value);
            }
            foreach (var t in tels.OrderBy(x => x.Value.Key))
                appareils.Add(new Dictionary<string, object> { { "id", t.Key }, { "nom", t.Value.Key }, { "type", "tel" }, { "enLigne", t.Value.Value < 25 }, { "moi", t.Key == d } });

            var recus = new List<object>();
            var envoyes = new List<object>();
            var scans = new List<object>();
            foreach (var pr in presences)
            {
                recus.AddRange(Liste(pr, "recus").Cast<object>());
                envoyes.AddRange(Liste(pr, "envoyes").Cast<object>());
                object sc;
                var pc = pr.ContainsKey("pc") ? pr["pc"] as Dictionary<string, object> : null;
                if (pr.TryGetValue("scan", out sc) && sc is bool && (bool)sc && pc != null && S(pc, "user") == u)
                    scans.Add(new Dictionary<string, object> { { "pc", S(pc, "id") }, { "pcNom", S(pc, "nom") } });
            }
            var res = new Dictionary<string, object> {
                { "appareils", appareils }, { "recus", recus }, { "envoyes", envoyes }, { "scans", scans },
            };
            Tuple<string, string, double> ren;
            if (imposes.TryGetValue(d, out ren)) res["renomme"] = new Dictionary<string, object> { { "nom", ren.Item1 }, { "le", ren.Item2 } };
            lock (cacheAnnuaire) cacheAnnuaire[cle] = new KeyValuePair<DateTime, Dictionary<string, object>>(DateTime.UtcNow, res);
            return res;
        }

        void ViderCache() { lock (cacheAnnuaire) cacheAnnuaire.Clear(); }

        // ---------------------------------------------------------------- envois depuis ce PC
        public List<string> CreerEnvois(string dest, string destType, string destNom, IEnumerable<string> chemins)
        {
            if (MonUser == "") throw new Exception("Choisissez d'abord votre identifiant.");
            if (dest == PcId) throw new Exception("C'est ce PC.");
            var ids = new List<string>();
            var nouveaux = new List<Envoi>();
            foreach (string c in chemins)
            {
                if (string.IsNullOrEmpty(c)) continue;
                if (Directory.Exists(c))
                {
                    // Dossier : tous ses fichiers ; vers un PC la structure est conservée
                    string racine = Path.GetFullPath(c).TrimEnd('\\');
                    string nomDossier = Path.GetFileName(racine);
                    foreach (string f in Directory.EnumerateFiles(racine, "*", SearchOption.AllDirectories))
                    {
                        FileInfo fi;
                        try { fi = new FileInfo(f); if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; } catch { continue; }
                        string rel = nomDossier + "/" + f.Substring(racine.Length + 1).Replace('\\', '/');
                        nouveaux.Add(NouvelEnvoi(dest, destType, destNom, destType == "pc" ? rel : fi.Name, fi));
                    }
                }
                else if (File.Exists(c)) nouveaux.Add(NouvelEnvoi(dest, destType, destNom, Path.GetFileName(c), new FileInfo(c)));
            }
            if (nouveaux.Count == 0) throw new Exception("Aucun fichier à envoyer.");
            lock (gate) stock.Boite.AddRange(nouveaux);
            Modifie();
            ViderCache();
            Emit("etat", null);
            ThreadPool.QueueUserWorkItem(_ => Livrer());
            return nouveaux.Select(e => e.Id).ToList();
        }

        Envoi NouvelEnvoi(string dest, string destType, string destNom, string nom, FileInfo fi)
        {
            return new Envoi {
                Id = Ident.NouvelId(), User = MonUser, Dest = dest, DestType = destType == "tel" ? "tel" : "pc", DestNom = destNom ?? "",
                De = PcId, DeNom = NomPc, DeType = "pc", Nom = nom, Taille = fi.Length, Chemin = fi.FullName, Temporaire = false,
                Cree = Maintenant(), Statut = "attente",
            };
        }

        public Dictionary<string, object> EnvoisPc()
        {
            lock (gate)
            {
                return new Dictionary<string, object> {
                    { "boite", stock.Boite.Where(e => e.De == PcId && e.User == MonUser && e.Statut != "livre").OrderBy(e => e.Cree).Select(e => (object)EnvoiDict(e)).ToList() },
                    { "historique", stock.Historique.AsEnumerable().Reverse().Take(200).Select(h => (object)new Dictionary<string, object> {
                        { "id", h.Id }, { "sens", h.Sens }, { "nom", h.Nom }, { "taille", h.Taille }, { "chemin", h.Chemin ?? "" }, { "autre", h.Autre ?? "" }, { "quand", h.Quand }, { "scan", h.Scan },
                        { "existe", h.Chemin != null && File.Exists(h.Chemin) } }).ToList() },
                };
            }
        }

        public void EffacerHistorique() { lock (gate) stock.Historique.Clear(); Modifie(); Emit("etat", null); }

        public void Reessayer(string id)
        {
            lock (gate) { var e = stock.Boite.FirstOrDefault(x => x.Id == id); if (e != null && e.Statut == "erreur") { e.Statut = "attente"; e.Erreur = null; } }
            Modifie();
            ThreadPool.QueueUserWorkItem(_ => Livrer());
        }

        void AjouterHisto(string sens, string nom, long taille, string chemin, string autre, bool scan)
        {
            lock (gate)
            {
                stock.Historique.Add(new Histo { Id = Ident.NouvelId(), Sens = sens, Nom = nom, Taille = taille, Chemin = chemin, Autre = autre, Quand = Maintenant(), Scan = scan });
                if (stock.Historique.Count > 300) stock.Historique.RemoveRange(0, stock.Historique.Count - 300);
            }
            Modifie();
        }

        void Progres(Envoi e, bool force)
        {
            lock (dernierProgres)
            {
                DateTime t;
                if (!force && dernierProgres.TryGetValue(e.Id, out t) && (DateTime.UtcNow - t).TotalMilliseconds < 300) return;
                dernierProgres[e.Id] = DateTime.UtcNow;
            }
            Emit("progres", new Dictionary<string, object> { { "id", e.Id }, { "fait", e.Fait }, { "taille", e.Taille } });
        }

        // ---------------------------------------------------------------- livraison vers les PC (poussée)
        public void Livrer()
        {
            List<Envoi> a;
            lock (gate) a = stock.Boite.Where(e => e.DestType == "pc" && e.Statut == "attente").ToList();
            foreach (var e in a)
            {
                var p = Net.Trouver(e.Dest);
                if (p == null) continue;
                lock (enCours) { if (enCours.Count >= 2 || enCours.Contains(e.Id)) continue; enCours.Add(e.Id); }
                var env = e;
                var th = new Thread(() => Pousser(env, p)) { IsBackground = true };
                th.Start();
            }
        }

        void Pousser(Envoi e, Pair p)
        {
            Debut();
            try
            {
                if (!File.Exists(e.Chemin)) throw new Exception("Le fichier n'existe plus : " + e.Chemin);
                long len = new FileInfo(e.Chemin).Length;
                e.Taille = len;
                using (var fs = new FileStream(e.Chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Fichiers.Tampon))
                {
                    Net.PostFluxJson(p, "/pc/depot?" + Reseau.Query(ArgsDe(e)), fs, len, n => { e.Fait = n; Progres(e, false); });
                }
                e.Fait = len;
                Progres(e, true);
                Livre(e);
            }
            catch (Exception ex)
            {
                e.Fait = 0;
                e.Essais++;
                e.Erreur = ex.Message;
                // Fichier disparu : inutile de réessayer
                if (!File.Exists(e.Chemin)) e.Statut = "erreur";
                Modifie();
                Emit("etat", null);
            }
            finally
            {
                Fin();
                lock (enCours) enCours.Remove(e.Id);
                // Fichier suivant
                ThreadPool.QueueUserWorkItem(_ => Livrer());
            }
        }

        static Dictionary<string, string> ArgsDe(Envoi e)
        {
            return new Dictionary<string, string> {
                { "u", e.User }, { "dest", e.Dest }, { "destType", e.DestType }, { "destNom", e.DestNom }, { "de", e.De }, { "deNom", e.DeNom },
                { "deType", e.DeType }, { "nom", e.Nom }, { "scan", e.Scan ? "1" : "0" },
            };
        }

        void Livre(Envoi e)
        {
            if (e.User == MonUser && e.De == PcId) AjouterHisto("envoye", e.Nom, e.Taille, e.Temporaire ? null : e.Chemin, e.DestNom, e.Scan);
            if (e.DestType == "pc")
            {
                lock (gate) stock.Boite.Remove(e);
                if (e.Temporaire) { try { File.Delete(e.Chemin); } catch { } }
            }
            else { e.Statut = "livre"; e.LivreLe = Maintenant(); e.Erreur = null; }
            Modifie();
            ViderCache();
            Emit("etat", null);
        }

        // ---------------------------------------------------------------- réception (/pc/depot)
        // a : u, dest, destType, destNom, de, deNom, deType, nom, scan
        public Dictionary<string, object> Deposer(Dictionary<string, string> a, Stream corps, long len)
        {
            string u = Get(a, "u"), dest = Get(a, "dest");
            if (u == "" || dest == "") throw new Exception("Requête incomplète.");
            bool scan = Get(a, "scan") == "1";
            if (dest == PcId)
            {
                if (u != MonUser) throw new Exception("Ce PC utilise un autre code famille.");
                string nom = Get(a, "nom"), deNom = Get(a, "deNom");
                string dossier = scan ? DossierScans : DossierReception;
                var suivi = new Envoi { Id = "r" + Ident.NouvelId(), Nom = nom, Taille = len };
                Emit("reception", new Dictionary<string, object> { { "id", suivi.Id }, { "nom", nom }, { "de", deNom }, { "fait", 0L }, { "taille", len } });
                string f;
                try
                {
                    f = Fichiers.RecevoirFlux(dossier, nom, corps, len, n => {
                        suivi.Fait = n;
                        lock (dernierProgres)
                        {
                            DateTime t;
                            if (n < len && dernierProgres.TryGetValue(suivi.Id, out t) && (DateTime.UtcNow - t).TotalMilliseconds < 300) return;
                            dernierProgres[suivi.Id] = DateTime.UtcNow;
                        }
                        Emit("reception", new Dictionary<string, object> { { "id", suivi.Id }, { "nom", nom }, { "de", deNom }, { "fait", n }, { "taille", len } });
                    });
                }
                catch (Exception ex)
                {
                    Emit("reception", new Dictionary<string, object> { { "id", suivi.Id }, { "nom", nom }, { "de", deNom }, { "erreur", ex.Message } });
                    throw;
                }
                Fichiers.MarquerInternet(f);   // Windows avertira avant d'ouvrir un programme reçu
                AjouterHisto("recu", Path.GetFileName(f), len, f, deNom, scan);
                // Ouverture automatique : seulement un VRAI PDF, attendu (scan demandé depuis ce PC)
                bool demande = scan && ScanActif && Fichiers.EstPdf(f);
                if (scan) DemanderScan(false);
                Emit("recu", new Dictionary<string, object> { { "id", suivi.Id }, { "nom", Path.GetFileName(f) }, { "chemin", f }, { "de", deNom }, { "scan", scan }, { "demande", demande }, { "taille", len } });
                return new Dictionary<string, object> { { "ok", true }, { "fichier", Path.GetFileName(f) }, { "pc", NomPc } };
            }
            // Pour un autre appareil : gardé ici (dossier de transit) jusqu'à ce qu'il le récupère
            string id = Ident.NouvelId();
            Directory.CreateDirectory(TransitDir);
            string chemin = Fichiers.RecevoirFlux(TransitDir, id + ".bin", corps, len, null);
            var e = new Envoi {
                Id = id, User = u, Dest = dest, DestType = Get(a, "destType") == "pc" ? "pc" : "tel", DestNom = Get(a, "destNom"),
                De = Get(a, "de"), DeNom = Get(a, "deNom"), DeType = Get(a, "deType"), Nom = Fichiers.Segment(Path.GetFileName(Get(a, "nom").Replace('/', '\\'))),
                Taille = len, Chemin = chemin, Temporaire = true, Scan = scan, Cree = Maintenant(), Statut = "attente",
            };
            if (e.DestType == "pc") e.Nom = Get(a, "nom");
            lock (gate) stock.Boite.Add(e);
            Modifie();
            ViderCache();
            if (e.DestType == "pc") ThreadPool.QueueUserWorkItem(_ => Livrer());
            return new Dictionary<string, object> { { "ok", true }, { "attente", true }, { "pc", NomPc } };
        }

        static string Get(Dictionary<string, string> a, string k) { string v; return a.TryGetValue(k, out v) && v != null ? v : ""; }

        // Fichier envoyé par un téléphone (passerelle = ce PC) : directement au PC visé s'il est allumé,
        // sinon gardé par un PC du même compte (ou par celui-ci) jusqu'à ce que le destinataire le récupère.
        public Dictionary<string, object> Router(Dictionary<string, string> a, Stream corps, long len)
        {
            string dest = Get(a, "dest"), u = Get(a, "u");
            if (dest == PcId) return Deposer(a, corps, len);
            var p = Net.Trouver(dest);
            if (Get(a, "destType") == "pc" && p != null)
            {
                try { return Net.PostFluxJson(p, "/pc/depot?" + Reseau.Query(a), corps, len, null); }
                catch (Injoignable) { }   // vient de s'éteindre : gardé pour plus tard
            }
            if (MonUser == u) return Deposer(a, corps, len);
            foreach (var garde in Net.EnLigne().Where(x => x.User == u && x.Id != dest))
            {
                try { return Net.PostFluxJson(garde, "/pc/depot?" + Reseau.Query(a), corps, len, null); }
                catch (Injoignable) { }
            }
            return Deposer(a, corps, len);
        }

        public Dictionary<string, object> Scanner(string u, string d, string dNom, string dest, string nom, List<byte[]> pages)
        {
            if (pages.Count == 0) throw new Exception("Aucune page reçue.");
            byte[] pdf = Pdf.DepuisJpegs(pages);
            nom = (nom ?? "").Trim();
            if (nom == "") nom = "Scan du " + DateTime.Now.ToString("yyyy-MM-dd HH'h'mm");
            if (!nom.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) nom += ".pdf";
            var a = new Dictionary<string, string> {
                { "u", u }, { "dest", dest }, { "destType", "pc" }, { "de", d }, { "deNom", dNom }, { "deType", "tel" }, { "nom", Path.GetFileName(nom.Replace('/', '_')) }, { "scan", "1" },
            };
            using (var ms = new MemoryStream(pdf))
            {
                if (dest == PcId) return Deposer(a, ms, pdf.Length);
                var p = Net.Trouver(dest);
                if (p == null) throw new Exception("Ce PC n'est pas allumé (ou Passe-Plat n'y est pas ouvert).");
                return Net.PostFluxJson(p, "/pc/depot?" + Reseau.Query(a), ms, pdf.Length, null);
            }
        }

        // ---------------------------------------------------------------- récupération par un téléphone
        public Envoi PourTelechargement(string u, string d, string id)
        {
            lock (gate) return stock.Boite.FirstOrDefault(x => x.Id == id && x.User == u && (x.Dest == d || x.De == d));
        }

        // Plage [debut, fin] entièrement servie : le fichier n'est « récupéré » que lorsque toutes ses plages l'ont été
        // (Safari et les lecteurs vidéo lisent d'abord la fin du fichier : le dernier octet ne suffit pas)
        public bool ToutServi(Envoi e, long debut, long fin, long len)
        {
            lock (e.Servi)
            {
                if (len <= 0) return true;
                e.Servi.Add(new[] { debut, fin });
                var t = e.Servi.OrderBy(p => p[0]).ToList();
                var fus = new List<long[]>();
                foreach (var p in t)
                {
                    if (fus.Count > 0 && p[0] <= fus[fus.Count - 1][1] + 1) fus[fus.Count - 1][1] = Math.Max(fus[fus.Count - 1][1], p[1]);
                    else fus.Add(new[] { p[0], p[1] });
                }
                e.Servi = fus;
                return fus.Count == 1 && fus[0][0] == 0 && fus[0][1] >= len - 1;
            }
        }

        public void Telechargement(Envoi e, long fait, bool fin, string d)
        {
            e.Fait = fait;
            Progres(e, fin);
            if (fin && e.Dest == d && e.Statut != "livre") Livre(e);
        }

        public bool Retirer(string u, string d, string id)
        {
            Envoi e;
            lock (gate)
            {
                e = stock.Boite.FirstOrDefault(x => x.Id == id && x.User == u && (x.Dest == d || x.De == d));
                if (e == null) return false;
                stock.Boite.Remove(e);
            }
            if (e.Temporaire) { try { File.Delete(e.Chemin); } catch { } }
            Modifie();
            ViderCache();
            Emit("etat", null);
            return true;
        }

        // ---------------------------------------------------------------- ménage
        void Menage()
        {
            var aSupprimer = new List<Envoi>();
            lock (gate)
            {
                foreach (var e in stock.Boite)
                {
                    double age = IlYa(e.Cree) / 86400;
                    if (e.Statut == "livre" && IlYa(e.LivreLe) > 86400) aSupprimer.Add(e);          // récupéré il y a plus d'un jour
                    else if (e.Statut != "livre" && age > 7) aSupprimer.Add(e);                     // jamais récupéré : 7 jours
                }
                foreach (var e in aSupprimer) stock.Boite.Remove(e);
                // Téléphones non revus depuis 6 mois
                stock.Telephones.RemoveAll(t => IlYa(t.Vu) > 180 * 86400.0);
                // Renommages à distance : oubliés après 30 jours
                foreach (var t in stock.Telephones)
                    if (!string.IsNullOrEmpty(t.NomImpose) && IlYa(t.ImposeLe) > 30 * 86400.0) { t.NomImpose = null; t.ImposeLe = null; Modifie(); }
            }
            foreach (var e in aSupprimer) if (e.Temporaire) { try { File.Delete(e.Chemin); } catch { } }
            if (aSupprimer.Count > 0) { Modifie(); Emit("etat", null); }
            // Réceptions interrompues (PC éteint ou appli fermée en plein transfert) : fichiers partiels cachés abandonnés
            if ((DateTime.UtcNow - dernierMenagePartiels).TotalHours > 6)
            {
                dernierMenagePartiels = DateTime.UtcNow;
                try
                {
                    foreach (string f in Partiels())
                        if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalHours > 24 && !Verrouille(f)) { try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { } }
                }
                catch { }
            }
            // Fichiers de transit orphelins
            try
            {
                if (Directory.Exists(TransitDir))
                {
                    HashSet<string> utiles;
                    lock (gate) utiles = new HashSet<string>(stock.Boite.Where(x => x.Temporaire).Select(x => Path.GetFullPath(x.Chemin)), StringComparer.OrdinalIgnoreCase);
                    foreach (string f in Directory.GetFiles(TransitDir))
                        if (!utiles.Contains(Path.GetFullPath(f)) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalHours > 12) { try { File.Delete(f); } catch { } }
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- cache (fichiers gardés sur ce PC)
        // Copies de transit (fichiers d'un téléphone gardés pour un autre appareil), réceptions interrompues
        // (« ~nom.xxxxxx.partiel », cachés, de la taille du fichier entier) et téléchargements de mise à jour.
        // Les fichiers d'origine (envoyés depuis ce PC) et les fichiers reçus ne sont jamais concernés.
        class ElementCache
        {
            public string Chemin, Nom, Type, Detail;
            public long Taille;
            public Envoi Envoi;
        }

        public string DossierMisesAJour { get { return Path.Combine(LocalDir, "MisesAJour"); } }

        static bool Verrouille(string f)
        {
            try { using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)) return false; }
            catch (IOException) { return true; }
            catch { return false; }
        }

        // Réceptions interrompues (fichiers partiels cachés) dans les dossiers où ce PC reçoit
        List<string> Partiels()
        {
            var res = new List<string>();
            var vus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string racine in new[] { DossierReception, DossierScans, TransitDir })
            {
                if (string.IsNullOrEmpty(racine) || !Directory.Exists(racine)) continue;
                var pile = new Stack<KeyValuePair<string, int>>();
                pile.Push(new KeyValuePair<string, int>(racine, 0));
                while (pile.Count > 0)
                {
                    var d = pile.Pop();
                    try
                    {
                        foreach (string f in Directory.GetFiles(d.Key, "~*.partiel"))
                            if (vus.Add(Path.GetFullPath(f))) res.Add(f);
                        if (d.Value < 8)
                            foreach (string s in Directory.GetDirectories(d.Key))
                            {
                                try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                                pile.Push(new KeyValuePair<string, int>(s, d.Value + 1));
                            }
                    }
                    catch { }
                }
            }
            return res;
        }

        List<ElementCache> ElementsCache()
        {
            var res = new List<ElementCache>();
            var connus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Envoi> temp;
            lock (gate) temp = stock.Boite.Where(e => e.Temporaire).ToList();
            HashSet<string> livraisons;
            lock (enCours) livraisons = new HashSet<string>(enCours);
            foreach (var e in temp)
            {
                FileInfo fi;
                try { fi = new FileInfo(e.Chemin); } catch { continue; }
                connus.Add(fi.FullName);
                if (!fi.Exists || livraisons.Contains(e.Id)) continue;
                string detail = "De « " + e.DeNom + " » pour « " + e.DestNom + " » : "
                    + (e.Statut == "livre" ? "déjà récupéré" : "pas encore récupéré (ne pourra plus l'être)");
                res.Add(new ElementCache { Chemin = fi.FullName, Nom = e.Nom, Taille = fi.Length, Type = "transit", Detail = detail, Envoi = e });
            }
            if (Directory.Exists(TransitDir))
                foreach (string f in Directory.GetFiles(TransitDir))
                {
                    var fi = new FileInfo(f);
                    if (connus.Contains(fi.FullName) || fi.Name.StartsWith("~")) continue;
                    if ((DateTime.UtcNow - fi.LastWriteTimeUtc).TotalMinutes < 10) continue; // peut-être en cours d'arrivée
                    res.Add(new ElementCache { Chemin = fi.FullName, Nom = fi.Name, Taille = fi.Length, Type = "orphelin", Detail = "Copie de transit sans envoi associé" });
                }
            foreach (string f in Partiels())
            {
                var fi = new FileInfo(f);
                if (Verrouille(f)) continue; // réception en cours
                string nom = fi.Name.Substring(1);
                int k = nom.LastIndexOf('.', nom.Length - ".partiel".Length - 1);
                if (k > 0) nom = nom.Substring(0, k);
                res.Add(new ElementCache { Chemin = fi.FullName, Nom = nom, Taille = fi.Length, Type = "partiel", Detail = "fichier incomplet et caché, dans " + fi.DirectoryName });
            }
            if (Directory.Exists(DossierMisesAJour))
                foreach (string f in Directory.GetFiles(DossierMisesAJour))
                {
                    var fi = new FileInfo(f);
                    res.Add(new ElementCache { Chemin = fi.FullName, Nom = fi.Name, Taille = fi.Length, Type = "maj", Detail = "Téléchargement de mise à jour" });
                }
            return res;
        }

        static Dictionary<string, object> CacheDict(ElementCache x)
        {
            return new Dictionary<string, object> { { "chemin", x.Chemin }, { "nom", x.Nom }, { "taille", x.Taille }, { "type", x.Type }, { "detail", x.Detail } };
        }

        public Dictionary<string, object> InventaireCache()
        {
            var l = ElementsCache();
            return new Dictionary<string, object> {
                { "elements", l.Select(x => (object)CacheDict(x)).ToList() }, { "total", l.Sum(x => x.Taille) },
                { "transfertsEnCours", Actifs },
            };
        }

        public Dictionary<string, object> EffacerCache(List<string> chemins)
        {
            var choisis = chemins == null ? null : new HashSet<string>(chemins, StringComparer.OrdinalIgnoreCase);
            long libere = 0; int n = 0;
            var echecs = new List<object>();
            foreach (var x in ElementsCache())
            {
                if (choisis != null && !choisis.Contains(x.Chemin)) continue;
                try
                {
                    try { File.SetAttributes(x.Chemin, FileAttributes.Normal); } catch { }
                    File.Delete(x.Chemin);
                    libere += x.Taille; n++;
                    if (x.Envoi != null) lock (gate) stock.Boite.Remove(x.Envoi);
                }
                catch (Exception ex) { echecs.Add(new Dictionary<string, object> { { "nom", x.Nom }, { "erreur", ex.Message } }); }
            }
            Modifie();
            ViderCache();
            Emit("etat", null);
            return new Dictionary<string, object> { { "supprimes", n }, { "libere", libere }, { "echecs", echecs } };
        }
    }
}
