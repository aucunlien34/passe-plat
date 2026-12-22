// Passe-Plat — découverte des PC sur le réseau de la maison et échanges entre PC.
//  - Annonce UDP (diffusion) toutes les 30 s, port 47829 : « PP1|HELLO|idPC|empreinteCompte|portTCP|nom ».
//    Seuls les PC du même groupe (code famille) sont pris en compte ; rien n'est émis ni accepté hors des
//    réseaux de confiance (voir Confiance.cs).
//  - Échanges en HTTP sur le port TCP 47830 (le même que celui de l'appli mobile), fichiers transmis en flux :
//    aucune limite de taille, rien n'est chargé en mémoire.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PassePlat
{
    class Pair
    {
        public string Id, Nom, User, Addr;
        public int Port;
        public DateTime Vu;
    }

    // PC injoignable avant tout envoi de données
    class Injoignable : Exception { public Injoignable(string m) : base(m) { } }

    class Reseau
    {
        const string Proto = "PP1";
        readonly Coeur c;
        public readonly bool Test;
        public readonly int TcpPort, UdpPort;
        readonly List<IPEndPoint> testAnnounce = new List<IPEndPoint>();
        readonly Dictionary<string, Pair> vus = new Dictionary<string, Pair>();
        readonly Dictionary<string, Pair> autres = new Dictionary<string, Pair>();   // PC d'un autre code famille
        readonly object gate = new object();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        UdpClient udp;
        Timer timer;
        volatile bool arrete;
        public string Erreur;
        public Action<Pair> Apparition = delegate { };

        public Reseau(Coeur c)
        {
            this.c = c;
            Test = c.Test;
            TcpPort = EnvInt("PP_TCP", 47830);
            UdpPort = EnvInt("PP_UDP", 47829);
            string ann = Environment.GetEnvironmentVariable("PP_ANNOUNCE"); // tests : « 127.0.0.1:47929,… »
            if (ann != null)
                foreach (string s in ann.Split(','))
                {
                    var p = s.Trim().Split(':');
                    if (p.Length == 2) testAnnounce.Add(new IPEndPoint(IPAddress.Parse(p[0]), int.Parse(p[1])));
                }
            ServicePointManager.DefaultConnectionLimit = 64;
            ServicePointManager.Expect100Continue = false;
        }

        static int EnvInt(string name, int def)
        {
            int v;
            return int.TryParse(Environment.GetEnvironmentVariable(name), out v) ? v : def;
        }

        public IPAddress BindAddr { get { return Test && Environment.GetEnvironmentVariable("PP_BIND_ANY") != "1" ? IPAddress.Loopback : IPAddress.Any; } }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);
        // Sockets non hérités par les programmes lancés par l'appli (sinon le port reste pris après une mise à jour)
        public static void NonHeritable(Socket s) { try { SetHandleInformation(s.Handle, 1, 0); } catch { } }

        public void Start()
        {
            try
            {
                udp = new UdpClient();
                NonHeritable(udp.Client);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.EnableBroadcast = true;
                udp.Client.Bind(new IPEndPoint(BindAddr, UdpPort));
                new Thread(Boucle) { IsBackground = true, Name = "udp" }.Start();
            }
            catch (Exception ex) { Erreur = "Découverte réseau impossible : " + ex.Message; }
            timer = new Timer(_ => Announce(false), null, 30000, 30000);
            Announce(true);
        }

        public void Stop()
        {
            arrete = true;
            try { if (timer != null) timer.Dispose(); } catch { }
            try { if (udp != null) udp.Close(); } catch { }
        }

        public void Announce(bool query)
        {
            if (udp == null) return;
            byte[] msg = Encoding.UTF8.GetBytes(Proto + "|" + (query ? "QUERY" : "HELLO") + "|" + c.PcId + "|" + c.MonUser + "|" + TcpPort + "|" + Uri.EscapeDataString(c.NomPc));
            foreach (var ep in Cibles())
            {
                try { udp.Send(msg, msg.Length, ep); } catch { }
            }
        }

        IEnumerable<IPEndPoint> Cibles()
        {
            if (testAnnounce.Count > 0) return testAnnounce.ToList();
            var list = new List<IPEndPoint>();
            // Uniquement sur les réseaux de confiance : sur un réseau inconnu (hôtel, gare…), Passe-Plat reste muet
            var ok = c.Autorisees();
            if (ok.Count == 0) return list;
            list.Add(new IPEndPoint(IPAddress.Broadcast, UdpPort));
            // Diffusion dirigée sur chaque réseau local (certaines box ignorent 255.255.255.255)
            foreach (var l in ok)
            {
                byte[] a = l.Key.GetAddressBytes(), m = l.Value.GetAddressBytes(), b = new byte[4];
                for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
                list.Add(new IPEndPoint(new IPAddress(b), UdpPort));
            }
            // Envoi direct aux PC déjà connus (si les diffusions sont filtrées par la box)
            foreach (var p in c.PcsConnus())
            {
                IPAddress ip;
                if (!string.IsNullOrEmpty(p.Addr) && IPAddress.TryParse(p.Addr, out ip) && c.Autorise(ip)) list.Add(new IPEndPoint(ip, UdpPort));
            }
            return list;
        }

        void Boucle()
        {
            while (!arrete)
            {
                IPEndPoint de = new IPEndPoint(IPAddress.Any, 0);
                byte[] buf;
                try { buf = udp.Receive(ref de); }
                catch (ObjectDisposedException) { return; }
                catch { if (arrete) return; Thread.Sleep(500); continue; }
                try
                {
                    var p = Encoding.UTF8.GetString(buf).Split('|');
                    if (p.Length < 6 || p[0] != Proto || p[2] == c.PcId) continue;
                    if (!c.Autorise(de.Address)) continue;          // réseau non approuvé : ignoré
                    string addr = de.Address.ToString();
                    var pair = new Pair { Id = p[2], User = p[3], Port = int.Parse(p[4]), Nom = Uri.UnescapeDataString(p[5]), Addr = addr, Vu = DateTime.UtcNow };
                    if (pair.User != c.MonUser)
                    {
                        // Autre code famille : ni affiché ni contacté (signalé dans les paramètres)
                        lock (gate) { autres[pair.Id] = pair; vus.Remove(pair.Id); }
                        c.NoterPc(pair.Id, pair.Nom, pair.User, addr, pair.Port);   // n'apparaît plus, même « éteint »
                        continue;
                    }
                    lock (gate) autres.Remove(pair.Id);
                    bool nouveau;
                    lock (gate)
                    {
                        Pair ancien;
                        nouveau = !vus.TryGetValue(pair.Id, out ancien) || (DateTime.UtcNow - ancien.Vu).TotalSeconds > 75 || ancien.User != pair.User || ancien.Nom != pair.Nom;
                        vus[pair.Id] = pair;
                    }
                    c.NoterPc(pair.Id, pair.Nom, pair.User, addr, pair.Port);
                    if (p[1] == "QUERY") Announce(false);
                    if (nouveau) Apparition(pair);
                }
                catch { }
            }
        }

        public List<Pair> EnLigne()
        {
            lock (gate) return vus.Values.Where(p => (DateTime.UtcNow - p.Vu).TotalSeconds < 75 && p.User == c.MonUser).ToList();
        }

        public List<string> AutresGroupes()
        {
            lock (gate) return autres.Values.Where(p => (DateTime.UtcNow - p.Vu).TotalSeconds < 75 && !vus.ContainsKey(p.Id)).Select(p => p.Nom).OrderBy(n => n).ToList();
        }

        public Pair Trouver(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return EnLigne().FirstOrDefault(p => p.Id == id);
        }

        // Un PC qui ne répond plus est retiré tout de suite (sans attendre l'expiration de son annonce)
        void Perdu(Pair p)
        {
            lock (gate) { Pair x; if (vus.TryGetValue(p.Id, out x) && x == p) x.Vu = DateTime.UtcNow.AddMinutes(-5); }
        }

        // ---------------------------------------------------------------- HTTP vers un autre PC
        public static string Query(Dictionary<string, string> a)
        {
            return string.Join("&", a.Where(kv => kv.Value != null).Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
        }

        HttpWebRequest Req(Pair p, string chemin, string methode, int timeout)
        {
            var r = (HttpWebRequest)WebRequest.Create("http://" + p.Addr + ":" + p.Port + chemin);
            if (c.Cle != "") r.Headers["X-PP-Cle"] = Uri.EscapeDataString(c.Cle);
            r.Method = methode;
            r.Proxy = null;                // jamais de proxy système sur le réseau local
            r.Timeout = timeout;
            r.ReadWriteTimeout = 120000;
            r.KeepAlive = false;
            r.AllowAutoRedirect = false;
            return r;
        }

        Dictionary<string, object> LireJson(HttpWebResponse resp)
        {
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                var d = json.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                object err;
                if (d != null && d.TryGetValue("err", out err) && err != null) throw new Exception(Convert.ToString(err));
                return d;
            }
        }

        Exception ErreurHttp(Pair p, WebException ex)
        {
            var resp = ex.Response as HttpWebResponse;
            if (resp != null)
            {
                try { using (resp) LireJson(resp); }
                catch (Exception e2) { return new Exception(e2.Message); }
            }
            if (ex.Status == WebExceptionStatus.ConnectFailure || ex.Status == WebExceptionStatus.Timeout || ex.Status == WebExceptionStatus.NameResolutionFailure) Perdu(p);
            return new Exception("« " + p.Nom + " » ne répond pas (" + ex.Message + ")");
        }

        public Dictionary<string, object> GetJson(Pair p, string chemin, int timeout)
        {
            var r = Req(p, chemin, "GET", timeout);
            try { using (var resp = (HttpWebResponse)r.GetResponse()) return LireJson(resp); }
            catch (WebException ex) { throw ErreurHttp(p, ex); }
        }

        public Dictionary<string, object> PostJson(Pair p, string chemin, int timeout)
        {
            var r = Req(p, chemin, "POST", timeout);
            r.ContentLength = 0;
            try { using (var resp = (HttpWebResponse)r.GetResponse()) return LireJson(resp); }
            catch (WebException ex) { throw ErreurHttp(p, ex); }
        }

        // Envoi d'un fichier en flux (taille quelconque, y compris > 4 Go)
        public Dictionary<string, object> PostFluxJson(Pair p, string chemin, Stream src, long len, Action<long> progres)
        {
            var r = Req(p, chemin, "POST", 120000);
            r.ContentType = "application/octet-stream";
            r.ContentLength = len;
            r.AllowWriteStreamBuffering = false;
            r.SendChunked = false;
            Stream rs;
            try { rs = r.GetRequestStream(); }
            catch (WebException ex)
            {
                // Rien n'a encore été lu dans « src » : l'appelant peut garder le fichier pour plus tard
                if (ex.Response == null) { Perdu(p); throw new Injoignable("« " + p.Nom + " » ne répond pas."); }
                throw ErreurHttp(p, ex);
            }
            try
            {
                using (rs) Fichiers.Copier(src, rs, len, progres);
                using (var resp = (HttpWebResponse)r.GetResponse()) return LireJson(resp);
            }
            catch (WebException ex) { throw ErreurHttp(p, ex); }
        }

        // Téléchargement relayé (téléphone → ce PC → PC qui détient le fichier) : la réponse est retransmise telle quelle
        public HttpWebResponse GetFlux(Pair p, string chemin, string range, string methode)
        {
            var r = Req(p, chemin, methode, 30000);
            if (!string.IsNullOrEmpty(range))
            {
                try
                {
                    var m = System.Text.RegularExpressions.Regex.Match(range, @"^bytes=(\d+)-(\d*)$");
                    if (m.Success)
                    {
                        long a = long.Parse(m.Groups[1].Value);
                        if (m.Groups[2].Value == "") r.AddRange(a); else r.AddRange(a, long.Parse(m.Groups[2].Value));
                    }
                }
                catch { }
            }
            try { return (HttpWebResponse)r.GetResponse(); }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp != null) return resp;          // 404, 410… : retransmis au téléphone
                throw ErreurHttp(p, ex);
            }
        }

        // Interroge tous les PC allumés (tous comptes : chacun peut garder des fichiers pour le téléphone)
        public List<Dictionary<string, object>> Interroger(string u, string d)
        {
            var pcs = EnLigne();
            var res = new List<Dictionary<string, object>>();
            if (pcs.Count == 0) return res;
            string chemin = "/pc/presence?u=" + Uri.EscapeDataString(u) + "&d=" + Uri.EscapeDataString(d);
            var taches = pcs.Select(p => Task.Run(() => { try { return GetJson(p, chemin, 2000); } catch { return null; } })).ToArray();
            try { Task.WaitAll(taches, 2500); } catch { }
            foreach (var t in taches) if (t.Status == TaskStatus.RanToCompletion && t.Result != null) res.Add(t.Result);
            return res;
        }

        public void Diffuser(string chemin)
        {
            foreach (var p in EnLigne()) { var x = p; Task.Run(() => { try { PostJson(x, chemin, 3000); } catch { } }); }
        }

        public static List<string> Adresses()
        {
            var res = new List<KeyValuePair<string, bool>>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    string d = (ni.Description + " " + ni.Name).ToLowerInvariant();
                    bool virtuelle = d.Contains("virtual") || d.Contains("vmware") || d.Contains("hyper-v") || d.Contains("vethernet") || d.Contains("bluetooth") || d.Contains("vpn") || d.Contains("nordlynx") || d.Contains("tap-");
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string a = ua.Address.ToString();
                        if (a.StartsWith("169.254.") || a.StartsWith("127.")) continue;
                        res.Add(new KeyValuePair<string, bool>(a, virtuelle));
                    }
                }
            }
            catch { }
            return res.OrderBy(x => x.Value ? 1 : 0)
                .ThenBy(x => x.Key.StartsWith("192.168.") ? 0 : x.Key.StartsWith("10.") ? 1 : x.Key.StartsWith("172.") ? 2 : 3)
                .Select(x => x.Key).Distinct().ToList();
        }
    }
}
