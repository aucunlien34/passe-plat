// Passe-Plat — réseaux de confiance.
// Passe-Plat ne répond (téléphones, autres PC, nom passe-plat.local, annonces) que sur les réseaux
// approuvés par l'utilisateur. Un réseau est reconnu à l'adresse matérielle (MAC) de sa box :
// le Wi-Fi d'un hôtel qui utilise les mêmes adresses IP que la maison reste donc un réseau inconnu.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace PassePlat
{
    class ReseauActuel
    {
        public string Cle, Nom;
        public List<KeyValuePair<IPAddress, IPAddress>> Adresses = new List<KeyValuePair<IPAddress, IPAddress>>();  // adresse locale, masque
    }

    static class Confiance
    {
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        static extern int SendARP(uint destIp, uint srcIp, byte[] mac, ref uint len);

        static readonly object gate = new object();
        static readonly Dictionary<string, KeyValuePair<DateTime, string>> macs = new Dictionary<string, KeyValuePair<DateTime, string>>();
        static DateTime ssidLe = DateTime.MinValue;
        static Dictionary<string, string> ssids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static Confiance()
        {
            // Changement de réseau : on oublie tout (la box de l'hôtel peut avoir la même adresse IP que celle de la maison)
            try { NetworkChange.NetworkAddressChanged += (s, e) => Oublier(); } catch { }
        }

        public static void Oublier()
        {
            lock (gate) { macs.Clear(); ssidLe = DateTime.MinValue; }
        }

        public static bool MemeReseau(IPAddress a, IPAddress b, IPAddress masque)
        {
            byte[] x = a.GetAddressBytes(), y = b.GetAddressBytes(), m = masque.GetAddressBytes();
            if (x.Length != 4 || y.Length != 4 || m.Length != 4) return false;
            for (int i = 0; i < 4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
            return true;
        }

        static string Mac(IPAddress ip)
        {
            string k = ip.ToString();
            lock (gate)
            {
                KeyValuePair<DateTime, string> c;
                if (macs.TryGetValue(k, out c) && (DateTime.UtcNow - c.Key).TotalSeconds < 60) return c.Value;
            }
            string res = null;
            try
            {
                var mac = new byte[6];
                uint len = 6;
                if (SendARP(BitConverter.ToUInt32(ip.GetAddressBytes(), 0), 0, mac, ref len) == 0 && len >= 6 && mac.Any(b => b != 0))
                    res = string.Join("-", mac.Take(6).Select(b => b.ToString("x2")));
            }
            catch { }
            lock (gate) macs[k] = new KeyValuePair<DateTime, string>(DateTime.UtcNow, res);
            return res;
        }

        // Nom du Wi-Fi (SSID) de chaque carte sans fil, d'après « netsh wlan show interfaces »
        static string Ssid(string carte)
        {
            lock (gate)
            {
                if ((DateTime.UtcNow - ssidLe).TotalSeconds > 30)
                {
                    ssidLe = DateTime.UtcNow;
                    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        var psi = new ProcessStartInfo("netsh", "wlan show interfaces") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                        try { psi.StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); } catch { }
                        using (var p = Process.Start(psi))
                        {
                            string sortie = p.StandardOutput.ReadToEnd();
                            p.WaitForExit(3000);
                            string courant = null;
                            foreach (var l in sortie.Split('\n'))
                            {
                                int i = l.IndexOf(':');
                                if (i < 0) continue;
                                string cle = l.Substring(0, i).Trim(), val = l.Substring(i + 1).Trim();
                                if (cle == "Nom" || cle == "Name") courant = val;
                                else if (cle == "SSID" && courant != null && val != "") d[courant] = val;
                            }
                        }
                    }
                    catch { }
                    ssids = d;
                }
                string s;
                return ssids.TryGetValue(carte, out s) ? s : null;
            }
        }

        // Réseaux auxquels le PC est connecté (cartes ayant une passerelle, c'est-à-dire une box)
        public static List<ReseauActuel> Actuels()
        {
            string fictifs = Environment.GetEnvironmentVariable("PP_RESEAUX_TEST");   // tests : « clé|nom|192.168.1.5/24;… »
            if (fictifs != null) return Fictifs(fictifs);
            var res = new List<ReseauActuel>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var props = ni.GetIPProperties();
                    var gw = props.GatewayAddresses.Select(g => g.Address)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                    if (gw == null) continue;
                    var r = new ReseauActuel();
                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.Address.ToString().StartsWith("169.254.")) continue;
                        r.Adresses.Add(new KeyValuePair<IPAddress, IPAddress>(ua.Address, ua.IPv4Mask ?? IPAddress.Parse("255.255.255.0")));
                    }
                    if (r.Adresses.Count == 0) continue;
                    string mac = Mac(gw);
                    if (mac != null) r.Cle = "mac:" + mac;
                    else
                    {
                        var a = r.Adresses[0];
                        byte[] b = a.Key.GetAddressBytes(), m = a.Value.GetAddressBytes();
                        for (int i = 0; i < 4; i++) b[i] &= m[i];
                        r.Cle = "gw:" + gw + "/" + new IPAddress(b);
                    }
                    string ssid = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? Ssid(ni.Name) : null;
                    r.Nom = ssid != null ? "Wi-Fi « " + ssid + " »" : ni.Name + " (box " + gw + ")";
                    if (!res.Any(x => x.Cle == r.Cle)) res.Add(r);
                    else res.First(x => x.Cle == r.Cle).Adresses.AddRange(r.Adresses);
                }
            }
            catch { }
            return res;
        }

        static List<ReseauActuel> Fictifs(string s)
        {
            var res = new List<ReseauActuel>();
            foreach (var part in s.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Split('|');
                if (p.Length < 3) continue;
                var r = new ReseauActuel { Cle = p[0], Nom = p[1] };
                var a = p[2].Split('/');
                int bits = a.Length > 1 ? int.Parse(a[1]) : 24;
                uint m = bits == 0 ? 0 : 0xFFFFFFFFu << (32 - bits);
                r.Adresses.Add(new KeyValuePair<IPAddress, IPAddress>(IPAddress.Parse(a[0]), new IPAddress(new[] { (byte)(m >> 24), (byte)(m >> 16), (byte)(m >> 8), (byte)m })));
                res.Add(r);
            }
            return res;
        }
    }
}
