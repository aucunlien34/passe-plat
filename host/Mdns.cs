// Nom fixe du PC sur le réseau local : « passe-plat.local » (protocole mDNS / Bonjour).
// L'iPhone retrouve ainsi l'application du PC même si la box change l'adresse IP du PC :
// l'icône de l'écran d'accueil pointe vers http://passe-plat.local:47830/ et non vers une adresse IP.
// Si plusieurs PC de la maison ont l'application ouverte, chacun répond : le téléphone utilise le premier
// (chaque PC sait relayer vers les autres).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace PassePlat
{
    class Mdns
    {
        static readonly IPAddress Groupe = IPAddress.Parse("224.0.0.251");
        const int Port = 5353;
        readonly string nom;          // ex. « passe-plat.local »
        UdpClient udp;
        volatile bool arrete;
        public string Erreur;

        readonly Func<IPAddress, bool> autorise;     // réseaux de confiance
        public Mdns(string nom, Func<IPAddress, bool> autorise) { this.nom = nom.ToLowerInvariant().TrimEnd('.'); this.autorise = autorise ?? (a => true); }
        public string Nom { get { return nom; } }

        // Adresses IPv4 locales (carte réelle) avec leur masque
        static List<KeyValuePair<IPAddress, IPAddress>> Locales()
        {
            var res = new List<KeyValuePair<IPAddress, IPAddress>>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string a = ua.Address.ToString();
                        if (a.StartsWith("169.254.") || a.StartsWith("127.")) continue;
                        res.Add(new KeyValuePair<IPAddress, IPAddress>(ua.Address, ua.IPv4Mask ?? IPAddress.Parse("255.255.255.0")));
                    }
                }
            }
            catch { }
            return res;
        }

        static bool MemeReseau(IPAddress a, IPAddress b, IPAddress masque)
        {
            byte[] x = a.GetAddressBytes(), y = b.GetAddressBytes(), m = masque.GetAddressBytes();
            for (int i = 0; i < 4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
            return true;
        }

        public void Start()
        {
            try
            {
                udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
                udp.MulticastLoopback = true;
                foreach (var l in Locales())
                {
                    try { udp.JoinMulticastGroup(Groupe, l.Key); } catch { }
                }
                Task.Run(() => Boucle());
            }
            catch (Exception ex) { Erreur = "Nom « " + nom + " » indisponible : " + ex.Message; }
        }

        public void Stop()
        {
            arrete = true;
            try { if (udp != null) udp.Close(); } catch { }
        }

        async Task Boucle()
        {
            while (!arrete)
            {
                UdpReceiveResult r;
                bool erreur = false;
                try { r = await udp.ReceiveAsync(); }
                catch (ObjectDisposedException) { return; }
                catch { r = default(UdpReceiveResult); erreur = true; }
                if (erreur) { if (arrete) return; await Task.Delay(200); continue; }
                try { Traiter(r.Buffer, r.RemoteEndPoint); } catch { }
            }
        }

        // Lecture d'un nom DNS (avec pointeurs de compression)
        static string LireNom(byte[] b, ref int pos)
        {
            var parts = new List<string>();
            int p = pos, sauts = 0;
            bool saute = false;
            while (p < b.Length)
            {
                int len = b[p];
                if (len == 0) { p++; break; }
                if ((len & 0xC0) == 0xC0)
                {
                    if (p + 1 >= b.Length || ++sauts > 20) throw new Exception("nom");
                    int cible = ((len & 0x3F) << 8) | b[p + 1];
                    if (!saute) { pos = p + 2; saute = true; }
                    p = cible;
                    continue;
                }
                if (p + 1 + len > b.Length) throw new Exception("nom");
                parts.Add(Encoding.UTF8.GetString(b, p + 1, len));
                p += 1 + len;
            }
            if (!saute) pos = p;
            return string.Join(".", parts).ToLowerInvariant();
        }

        void Traiter(byte[] b, IPEndPoint de)
        {
            if (b.Length < 12) return;
            int flags = (b[2] << 8) | b[3];
            if ((flags & 0x8000) != 0) return;                 // réponse d'un autre appareil
            int qd = (b[4] << 8) | b[5];
            int pos = 12;
            bool demande = false, unicast = false;
            for (int i = 0; i < qd && pos < b.Length; i++)
            {
                string n = LireNom(b, ref pos);
                if (pos + 4 > b.Length) return;
                int type = (b[pos] << 8) | b[pos + 1], classe = (b[pos + 2] << 8) | b[pos + 3];
                pos += 4;
                if (n == nom && (type == 1 || type == 255)) { demande = true; if ((classe & 0x8000) != 0) unicast = true; }
            }
            if (!demande) return;
            if (!autorise(de.Address)) return;                    // réseau non approuvé : pas de réponse

            // Adresse(s) du PC sur le réseau de l'appareil qui demande (sinon toutes celles des réseaux approuvés)
            var locales = Locales().Where(l => autorise(l.Key)).ToList();
            var choisies = locales.Where(l => MemeReseau(l.Key, de.Address, l.Value)).Select(l => l.Key).ToList();
            if (choisies.Count == 0) choisies = locales.Select(l => l.Key).ToList();
            if (choisies.Count == 0) return;

            bool ancien = de.Port != Port;                       // requête « classique » (port quelconque) : réponse directe avec la question
            byte[] rep = Reponse(ancien ? (b[0] << 8) | b[1] : 0, choisies, ancien);
            if (ancien || unicast) { try { udp.Send(rep, rep.Length, de); } catch { } }
            if (!ancien)
            {
                foreach (var a in choisies)
                {
                    try
                    {
                        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, a.GetAddressBytes());
                        udp.Send(rep, rep.Length, new IPEndPoint(Groupe, Port));
                    }
                    catch { }
                }
                // Réponse directe en plus : certains téléphones l'acceptent plus vite
                if (!unicast) { try { udp.Send(rep, rep.Length, de); } catch { } }
            }
        }

        byte[] Reponse(int id, List<IPAddress> adresses, bool avecQuestion)
        {
            var o = new List<byte>();
            Action<int> u16 = (v) => { o.Add((byte)(v >> 8)); o.Add((byte)v); };
            Action ecrireNom = () =>
            {
                foreach (var part in nom.Split('.')) { var p = Encoding.UTF8.GetBytes(part); o.Add((byte)p.Length); o.AddRange(p); }
                o.Add(0);
            };
            u16(id); u16(0x8400); u16(avecQuestion ? 1 : 0); u16(adresses.Count); u16(0); u16(0);
            if (avecQuestion) { ecrireNom(); u16(1); u16(1); }
            foreach (var a in adresses)
            {
                ecrireNom();
                u16(1);                                          // A
                u16(avecQuestion ? 1 : 0x8001);                  // IN (+ « cache flush » en mDNS)
                u16(0); u16(120);                                // durée de validité : 120 s
                u16(4); o.AddRange(a.GetAddressBytes());
            }
            return o.ToArray();
        }
    }
}
