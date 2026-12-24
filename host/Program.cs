// Passe-Plat — hôte Windows léger (WinForms + Microsoft Edge WebView2), modèle « Les Baux Kinés ».
// Compilé avec le compilateur C# 5 fourni par Windows (.NET Framework 4.8) : voir build.ps1
// L'application reste active dans la zone de notification quand on ferme la fenêtre : elle doit
// pouvoir recevoir des fichiers et servir l'appli des téléphones.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("Passe-Plat")]
[assembly: AssemblyProduct("Passe-Plat")]
[assembly: AssemblyDescription("Transferts de fichiers entre les PC et les téléphones de la maison")]
[assembly: AssemblyCopyright("Passe-Plat")]

namespace PassePlat
{
    static class Program
    {
        public static string Verrou()
        {
            string testDir = Environment.GetEnvironmentVariable("PP_DATA_DIR");
            return "PassePlat-instance" + (testDir != null ? "-test-" + ((uint)testDir.ToLowerInvariant().GetHashCode()).ToString("x") : "");
        }

        [STAThread]
        static void Main(string[] args)
        {
            // Lancé depuis l'intérieur du zip : Windows n'extrait que le .exe, sans ses bibliothèques
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            if (!File.Exists(Path.Combine(dir, "Microsoft.Web.WebView2.WinForms.dll")) || !File.Exists(Path.Combine(dir, "Microsoft.Web.WebView2.Core.dll")) || !Directory.Exists(Path.Combine(dir, "renderer")))
            {
                Application.EnableVisualStyles();
                MessageBox.Show(
                    "Passe-Plat a été ouvert directement depuis l'archive .zip : il ne peut pas fonctionner ainsi.\n\n" +
                    "1. Faites un clic droit sur « PassePlat-portable….zip » › « Extraire tout… » (par exemple dans Documents).\n" +
                    "2. Ouvrez le dossier extrait › « Passe-Plat » › « Passe-Plat.exe ».\n\n" +
                    "Si des fichiers manquent encore après l'extraction, votre antivirus les a peut-être retirés : " +
                    "ajoutez le dossier extrait à ses exceptions, puis extrayez à nouveau.",
                    "Passe-Plat", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Lancer(args);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Lancer(string[] args)
        {
            bool created;
            string relaunch = null;
            int browserPid = 0;
            using (var mutex = new Mutex(true, Verrou(), out created))
            {
                if (!created)
                {
                    // Déjà ouvert (peut-être caché dans la zone de notification) : on lui demande de s'afficher
                    try { using (var ev = EventWaitHandle.OpenExisting(Verrou() + "-afficher")) ev.Set(); } catch { }
                    return;
                }
                try { Directory.SetCurrentDirectory(Path.GetTempPath()); } catch { }
                MainForm.CleanupOldFiles();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(args.Contains("/fond")));
                relaunch = MainForm.RelaunchExe;
                browserPid = MainForm.BrowserPid;
                mutex.ReleaseMutex();
            }
            if (relaunch != null)
            {
                if (browserPid > 0) { try { Process.GetProcessById(browserPid).WaitForExit(10000); } catch { } }
                Thread.Sleep(300);
                try { Process.Start(new ProcessStartInfo(relaunch, MainForm.RelaunchArgs ?? "") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(relaunch) }); } catch { }
            }
        }
    }

    class MainForm : Form
    {
        const string AppHost = "app.passeplat";
        const string AppName = "Passe-Plat";
        readonly WebView2 web;
        readonly NotifyIcon tray;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        readonly string appDir = AppDomain.CurrentDomain.BaseDirectory;
        readonly Coeur coeur;
        readonly Reseau net;
        readonly Serveur serveur;
        Mdns mdns;
        bool fond, quitter;
        string dernierRecu;
        bool bulleReseau;
        EventWaitHandle afficher;

        public MainForm(bool fond)
        {
            this.fond = fond;
            Text = AppName;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(0xf4, 0xf6, 0xf8);
            Icon appIcon = null;
            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = appIcon; } catch { }
            web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
            Controls.Add(web);

            // Zone de notification
            var menu = new ContextMenuStrip();
            menu.Items.Add("Ouvrir Passe-Plat", null, (s, e) => Afficher());
            menu.Items.Add("Ouvrir le dossier des fichiers reçus", null, (s, e) => OuvrirDossier(coeur.DossierReception));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quitter Passe-Plat", null, (s, e) => { quitter = true; Close(); });
            tray = new NotifyIcon { Icon = appIcon ?? SystemIcons.Application, Text = AppName, Visible = true, ContextMenuStrip = menu };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Afficher(); };
            tray.BalloonTipClicked += (s, e) => { if (!bulleReseau && dernierRecu != null && File.Exists(dernierRecu)) MontrerFichier(dernierRecu); else Afficher(); };

            // Cœur : réseau + serveur démarrés tout de suite (même si l'interface n'est pas encore chargée)
            coeur = new Coeur();
            net = new Reseau(coeur);
            coeur.Net = net;
            coeur.Emit = Evenement;
            net.Apparition = p => { ThreadPool.QueueUserWorkItem(_ => coeur.Livrer()); PostEvent("etat", null); };
            coeur.SurveillerReseaux();   // avant tout : Passe-Plat ne répond que sur les réseaux approuvés
            serveur = new Serveur(coeur, Path.Combine(appDir, "mobile")) { Version = AppVersion.Value };
            net.Start();
            serveur.Start();
            coeur.Start();
            string nomMdns = Environment.GetEnvironmentVariable("PP_MDNS_NAME") ?? (coeur.Test ? null : "passe-plat");
            if (!string.IsNullOrEmpty(nomMdns)) { mdns = new Mdns(nomMdns + ".local", coeur.Autorise); mdns.Start(); }

            // Deuxième lancement : afficher cette fenêtre
            afficher = new EventWaitHandle(false, EventResetMode.AutoReset, Program.Verrou() + "-afficher");
            new Thread(() => { while (true) { try { afficher.WaitOne(); BeginInvoke((Action)Afficher); } catch { return; } } }) { IsBackground = true }.Start();

            if (fond) { WindowState = FormWindowState.Minimized; ShowInTaskbar = false; }
            // Tests : fenêtre affichée hors de l'écran (captures d'écran possibles, rien de visible)
            bool horsEcran = coeur.Test && Environment.GetEnvironmentVariable("PP_TEST_HORS_ECRAN") == "1";
            if (horsEcran) { this.fond = false; WindowState = FormWindowState.Normal; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; }
            Load += async (s, e) =>
            {
                if (horsEcran) { Size = new Size(1100, 760); Location = new Point(-4000, -4000); }
                else if (!this.fond) SizeForScreen();
                await InitAsync();
                MajAutoDemarrer();
                // Lancé sur un réseau inconnu (Passe-Plat caché au démarrage de Windows) : on prévient
                try
                {
                    var lr = coeur.ListeReseaux();
                    if ((bool)lr["connecteAttente"] && !(Visible && ContainsFocus))
                    {
                        bulleReseau = true;
                        tray.ShowBalloonTip(8000, "Réseau inconnu", "Passe-Plat reste invisible sur ce réseau tant que vous ne l'avez pas autorisé. Cliquez pour choisir.", ToolTipIcon.Info);
                    }
                }
                catch { }
            };
            Shown += (s, e) => { if (this.fond) Hide(); };
        }

        void SizeForScreen()
        {
            float k = DeviceDpi / 96f;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min((int)(720 * k), wa.Width), Math.Min((int)(500 * k), wa.Height));
            Size = new Size(Math.Min((int)(1100 * k), wa.Width), Math.Min((int)(780 * k), wa.Height));
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
        }

        void Afficher()
        {
            if (fond)
            {
                fond = false;
                ShowInTaskbar = true;
                WindowState = FormWindowState.Normal;
                SizeForScreen();
            }
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            PostEvent("etat", null);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Fermer la fenêtre = rester actif dans la zone de notification (pour recevoir les fichiers)
            if (!quitter && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!coeur.Cfg.AvertiFond)
                {
                    coeur.Cfg.AvertiFond = true;
                    coeur.SauverConfig();
                    tray.ShowBalloonTip(6000, AppName, "Passe-Plat reste actif ici pour recevoir vos fichiers. Clic droit sur l'icône › Quitter pour l'arrêter.", ToolTipIcon.Info);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { tray.Visible = false; tray.Dispose(); } catch { }
            try { serveur.Stop(); } catch { }
            try { net.Stop(); } catch { }
            try { if (mdns != null) mdns.Stop(); } catch { }
            try { coeur.Stop(); } catch { }
            base.OnFormClosed(e);
        }

        async Task InitAsync()
        {
            string udf = coeur.Test ? Path.Combine(coeur.DataDir, "WebView2") : Path.Combine(coeur.LocalDir, "WebView2");
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, udf, null);
                await web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                Afficher();
                var r = MessageBox.Show(this,
                    "Le composant Microsoft Edge WebView2 est nécessaire et n'a pas été trouvé sur cet ordinateur.\n\n" +
                    "Voulez-vous ouvrir la page de téléchargement de Microsoft ?\n(installation gratuite, une seule fois)\n\nDétail : " + ex.Message,
                    AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r == DialogResult.Yes) OpenExternal("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
                quitter = true;
                Close();
                return;
            }
            CoreWebView2 cw = web.CoreWebView2;
            cw.SetVirtualHostNameToFolderMapping(AppHost, Path.Combine(appDir, "renderer"), CoreWebView2HostResourceAccessKind.Deny);
            cw.Settings.IsStatusBarEnabled = false;
            cw.Settings.IsGeneralAutofillEnabled = false;
            cw.Settings.IsPasswordAutosaveEnabled = false;
            cw.WebMessageReceived += OnWebMessage;
            cw.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };
            cw.NavigationStarting += (s, e) =>
            {
                if (!e.Uri.StartsWith("https://" + AppHost + "/", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("about:") && !e.Uri.StartsWith("data:"))
                {
                    e.Cancel = true;
                    if (!e.Uri.StartsWith("file:")) OpenExternal(e.Uri);
                }
            };
            cw.DocumentTitleChanged += (s, e) => { Text = AppName; };
            web.Source = new Uri("https://" + AppHost + "/index.html");
        }

        // ---------------- Évènements du cœur ----------------
        void Evenement(string ev, object data)
        {
            PostEvent(ev, data);
            var d = data as Dictionary<string, object>;
            if (ev == "reseau" && d != null)
            {
                // Nouveau réseau : Passe-Plat y reste invisible tant qu'on ne l'a pas autorisé
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (Visible && ContainsFocus) return;
                        bulleReseau = true;
                        tray.ShowBalloonTip(8000, "Nouveau réseau : " + (d["nom"] as string ?? "?"),
                            "Passe-Plat reste invisible sur ce réseau tant que vous ne l'avez pas autorisé. Cliquez pour choisir.", ToolTipIcon.Info);
                    }));
                }
                catch { }
                return;
            }
            if (ev != "recu") return;
            if (d == null) return;
            string chemin = d["chemin"] as string;
            bool demande = d.ContainsKey("demande") && d["demande"] is bool && (bool)d["demande"];
            try
            {
                BeginInvoke((Action)(() =>
                {
                    dernierRecu = chemin;
                    bulleReseau = false;
                    // Scan demandé depuis ce PC : le PDF s'ouvre tout de suite (jamais autre chose qu'un vrai PDF)
                    if (demande && chemin != null && Fichiers.EstPdf(chemin)) { if (coeur.Test && Environment.GetEnvironmentVariable("PP_NE_PAS_OUVRIR") == "1") return; try { Process.Start(new ProcessStartInfo(chemin) { UseShellExecute = true }); } catch { } return; }
                    if (!Visible || !ContainsFocus)
                        tray.ShowBalloonTip(5000, "Reçu de " + (d["de"] as string ?? "?"), (d["nom"] as string ?? "") + "\nCliquez pour l'afficher dans son dossier.", ToolTipIcon.Info);
                }));
            }
            catch { }
        }

        void PostEvent(string ev, object data)
        {
            if (!IsHandleCreated || IsDisposed) return;
            string msg = json.Serialize(new Dictionary<string, object> { { "event", ev }, { "data", data } });
            try { BeginInvoke((Action)(() => { if (web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsString(msg); })); } catch { }
        }

        // ---------------- Pont JavaScript <-> hôte ----------------
        async void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            var resp = new Dictionary<string, object>();
            try
            {
                var msg = json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                resp["id"] = msg["id"];
                object args;
                msg.TryGetValue("args", out args);
                // Fichiers glissés depuis l'Explorateur : leurs vrais chemins arrivent en objets joints
                var chemins = new List<string>();
                try
                {
                    if (e.AdditionalObjects != null)
                        foreach (object o in e.AdditionalObjects)
                        {
                            var f = o as CoreWebView2File;
                            if (f != null && !string.IsNullOrEmpty(f.Path)) chemins.Add(f.Path);
                        }
                }
                catch { }
                try
                {
                    resp["result"] = await HandleCommand((string)msg["cmd"], args, chemins);
                    resp["ok"] = true;
                }
                catch (Exception ex)
                {
                    resp["ok"] = false;
                    resp["error"] = ex.Message;
                }
            }
            catch (Exception ex)
            {
                resp["ok"] = false;
                resp["error"] = "Message invalide : " + ex.Message;
            }
            web.CoreWebView2.PostWebMessageAsString(json.Serialize(resp));
        }

        static string Str(object args, string key)
        {
            var d = args as Dictionary<string, object>;
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            return Convert.ToString(v);
        }

        static bool Bool(object args, string key)
        {
            var d = args as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        object Info()
        {
            string nom = mdns != null && mdns.Erreur == null ? mdns.Nom : null;
            var adresses = coeur.Test ? new List<string> { "127.0.0.1" } : Reseau.Adresses().Where(a => coeur.Autorise(IPAddress.Parse(a))).ToList();
            // Le QR code contient le code famille : le téléphone le retient en l'ouvrant
            string q = coeur.Cle == "" ? "" : "?k=" + Uri.EscapeDataString(coeur.Cle);
            var urls = new List<string>();
            if (nom != null) urls.Add("http://" + nom + ":" + net.TcpPort + "/" + q);
            urls.AddRange(adresses.Select(a => "http://" + a + ":" + net.TcpPort + "/" + q));
            var erreurs = new List<string>();
            if (serveur.Erreur != null) erreurs.Add(serveur.Erreur);
            if (net.Erreur != null) erreurs.Add(net.Erreur);
            if (mdns != null && mdns.Erreur != null) erreurs.Add(mdns.Erreur);
            return new Dictionary<string, object> {
                { "version", AppVersion.Value }, { "machine", Environment.MachineName }, { "pcId", coeur.PcId },
                { "configure", coeur.Cfg.Configure || !string.IsNullOrEmpty(coeur.Cfg.Identifiant) }, { "nomPc", coeur.NomPc }, { "nomPcSaisi", coeur.Cfg.NomPc ?? "" },
                { "dossierReception", coeur.DossierReception }, { "dossierScans", coeur.DossierScans },
                { "dossierReceptionSaisi", coeur.Cfg.DossierReception ?? "" }, { "dossierScansSaisi", coeur.Cfg.DossierScans ?? "" },
                { "demarrageAuto", coeur.Cfg.DemarrageAuto }, { "port", net.TcpPort }, { "nomReseau", nom ?? "" },
                { "urls", urls }, { "erreurs", erreurs }, { "installee", IsInstalledCopy() }, { "scanActif", coeur.ScanActif },
                { "code", coeur.Cle },
            };
        }

        async Task<object> HandleCommand(string cmd, object args, List<string> chemins)
        {
            switch (cmd)
            {
                case "app:info": return Info();
                case "config:save":
                {
                    coeur.Cfg.Configure = true;
                    string nomPc = Coeur.NomPropre(Str(args, "nomPc"));
                    coeur.Cfg.NomPc = nomPc == "" || nomPc == Environment.MachineName ? null : nomPc;
                    if (Str(args, "dossierReception") != null) coeur.Cfg.DossierReception = Str(args, "dossierReception") == "" ? null : Str(args, "dossierReception");
                    if (Str(args, "dossierScans") != null) coeur.Cfg.DossierScans = Str(args, "dossierScans") == "" ? null : Str(args, "dossierScans");
                    coeur.Cfg.DemarrageAuto = Bool(args, "demarrageAuto");
                    coeur.SauverConfig();
                    Demarrage(coeur.Cfg.DemarrageAuto);
                    net.Announce(true);
                    return Info();
                }
                case "appareils": return await Task.Run(() => coeur.Annuaire(coeur.MonUser, coeur.PcId));
                case "envois": return coeur.EnvoisPc();
                case "fichiers:choisir":
                {
                    using (var dlg = new OpenFileDialog())
                    {
                        dlg.Title = "Fichiers à envoyer à " + (Str(args, "destNom") ?? "");
                        dlg.Multiselect = true;
                        dlg.Filter = "Tous les fichiers (*.*)|*.*";
                        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileNames : new string[0];
                    }
                }
                case "dossier:choisir": return FolderPicker.Pick(Handle, Str(args, "titre") ?? "Choisir un dossier", Str(args, "defaut"));
                case "reseaux": return coeur.ListeReseaux();
                case "reseau:choisir": coeur.ChoisirReseau(Str(args, "cle"), Bool(args, "ok")); return coeur.ListeReseaux();
                case "reseau:oublier": coeur.OublierReseau(Str(args, "cle")); return coeur.ListeReseaux();
                case "code:save":
                {
                    coeur.DefinirCode(Str(args, "code") ?? "");
                    net.Announce(true);
                    return Info();
                }
                case "cache:inventaire": return await Task.Run(() => coeur.InventaireCache());
                case "cache:vider":
                {
                    var liste = new List<string>();
                    var en = (args is Dictionary<string, object>) && ((Dictionary<string, object>)args).ContainsKey("chemins") ? ((Dictionary<string, object>)args)["chemins"] as System.Collections.IEnumerable : null;
                    if (en != null) foreach (object o in en) { string p = o as string; if (!string.IsNullOrEmpty(p)) liste.Add(p); }
                    return await Task.Run(() => coeur.EffacerCache(liste));
                }
                case "envoyer":
                {
                    var liste = new List<string>(chemins);
                    var en = (args is Dictionary<string, object>) ? ((Dictionary<string, object>)args)["chemins"] as System.Collections.IEnumerable : null;
                    if (en != null) foreach (object o in en) { string p = o as string; if (!string.IsNullOrEmpty(p)) liste.Add(p); }
                    string dest = Str(args, "dest"), destType = Str(args, "destType"), destNom = Str(args, "destNom");
                    return await Task.Run(() => coeur.CreerEnvois(dest, destType, destNom, liste));
                }
                case "envoi:annuler": return coeur.Retirer(coeur.MonUser, coeur.PcId, Str(args, "id"));
                case "envoi:reessayer": coeur.Reessayer(Str(args, "id")); return true;
                case "historique:effacer": coeur.EffacerHistorique(); return true;
                case "scan:demander": coeur.DemanderScan(Bool(args, "oui")); return coeur.ScanActif;
                case "appareil:renommer":
                {
                    string id = Str(args, "id"), type = Str(args, "type"), nom = Coeur.NomPropre(Str(args, "nom"));
                    if (nom == "") throw new Exception("Donnez un nom.");
                    string q = "/pc/renommer?u=" + Uri.EscapeDataString(coeur.MonUser) + "&type=" + Uri.EscapeDataString(type ?? "") + "&id=" + Uri.EscapeDataString(id ?? "") + "&nom=" + Uri.EscapeDataString(nom);
                    if (type == "pc")
                    {
                        if (id == coeur.PcId) { coeur.RenommerCePc(nom); return Info(); }
                        var p = net.Trouver(id);
                        if (p == null) throw new Exception("Ce PC est éteint ou hors réseau : renommez-le quand il sera allumé.");
                        await Task.Run(() => net.PostJson(p, q, 5000));
                        coeur.RenommerPcConnu(id, nom);
                        return true;
                    }
                    string le = DateTime.UtcNow.ToString("o");
                    coeur.RenommerTel(coeur.MonUser, id, nom, le);
                    net.Diffuser(q + "&le=" + Uri.EscapeDataString(le));
                    return true;
                }
                case "tel:oublier":
                {
                    string id = Str(args, "id");
                    coeur.OublierTelephone(coeur.MonUser, id);
                    net.Diffuser("/pc/oublier?u=" + Uri.EscapeDataString(coeur.MonUser) + "&d=" + Uri.EscapeDataString(id));
                    return true;
                }
                case "shell:ouvrir":
                {
                    string p = Str(args, "path");
                    if (string.IsNullOrEmpty(p) || (!File.Exists(p) && !Directory.Exists(p))) return false;
                    Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
                    return true;
                }
                case "shell:montrer": MontrerFichier(Str(args, "path")); return true;
                case "dossier:ouvrir": OuvrirDossier(Str(args, "path")); return true;
                case "app:copier": Clipboard.SetText(string.IsNullOrEmpty(Str(args, "texte")) ? " " : Str(args, "texte")); return true;
                case "app:url": OpenExternal(Str(args, "url")); return true;
                case "parefeu": return await ReparerPareFeu();
                case "app:raccourcis": return Raccourcis();
                case "update:check": return await CheckUpdate();
                case "update:install": return await InstallUpdate(args as Dictionary<string, object>);
                case "app:quitter": quitter = true; BeginInvoke((Action)Close); return true;
                default: throw new Exception("Commande inconnue : " + cmd);
            }
        }

        static void MontrerFichier(string p)
        {
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) { Process.Start("explorer.exe", "/select,\"" + p + "\""); return; }
            string dir = string.IsNullOrEmpty(p) ? null : Path.GetDirectoryName(p);
            if (dir != null && Directory.Exists(dir)) Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }

        static void OuvrirDossier(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }

        // Raccourcis Bureau et menu Démarrer vers ce Passe-Plat.exe (utile pour la version portable)
        object Raccourcis()
        {
            if (coeur.Test) return true;
            string exe = Application.ExecutablePath;
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                foreach (string dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
                {
                    object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Path.Combine(dir, AppName + ".lnk") });
                    Type lt = lnk.GetType();
                    lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { exe });
                    lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { appDir });
                    lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { exe + ",0" });
                    lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "Transferts de fichiers" });
                    lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                    Marshal.ReleaseComObject(lnk);
                }
            }
            finally { Marshal.ReleaseComObject(shell); }
            return true;
        }

        // Lancement avec Windows (caché dans la zone de notification)
        void Demarrage(bool oui)
        {
            if (coeur.Test) return;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (oui) k.SetValue(AppName, "\"" + Application.ExecutablePath + "\" /fond");
                    else if (k.GetValue(AppName) != null) k.DeleteValue(AppName);
                }
            }
            catch { }
        }

        // Pare-feu Windows : autorise l'appli et ses ports sur tous les profils réseau (accord administrateur demandé)
        async Task<object> ReparerPareFeu()
        {
            // netsh (outil standard de Windows) plutôt qu'un script PowerShell : rien de caché pour l'antivirus
            string exe = Application.ExecutablePath;
            Func<string, string> regle = (r) => "netsh advfirewall firewall " + r;
            var cmds = new List<string> {
                regle("delete rule name=\"Passe-Plat\""),
                regle("add rule name=\"Passe-Plat\" dir=in action=allow program=\"" + exe + "\" profile=any"),
                regle("add rule name=\"Passe-Plat\" dir=in action=allow protocol=TCP localport=" + net.TcpPort + " profile=any"),
                regle("add rule name=\"Passe-Plat\" dir=in action=allow protocol=UDP localport=" + net.UdpPort + "," + 5353 + " profile=any"),
            };
            // Règle « Bloquer » créée par Windows si on a refusé sa question au premier lancement
            cmds.Insert(1, regle("delete rule name=\"passe-plat.exe\""));
            string ligne = "/c " + string.Join(" & ", cmds.Take(2)) + " & " + string.Join(" && ", cmds.Skip(2));
            if (Environment.GetEnvironmentVariable("PP_FIREWALL_DRYRUN") == "1") return ligne;
            var psi = new ProcessStartInfo("cmd.exe", ligne) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Minimized };
            return await Task.Run(() =>
            {
                try
                {
                    using (var p = Process.Start(psi))
                    {
                        if (!p.WaitForExit(120000)) return (object)"délai dépassé";
                        return p.ExitCode == 0 ? (object)true : (object)("code " + p.ExitCode);
                    }
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    if (ex.NativeErrorCode == 1223) return (object)"annule";
                    return (object)ex.Message;
                }
            });
        }

        // ---------------- Mise à jour automatique ----------------
        // Vérifiée 2 min après le démarrage puis toutes les 6 h ; installée seule dès qu'aucun transfert n'est
        // en cours et que la fenêtre n'est pas en cours d'utilisation. L'appli redémarre (cachée si elle l'était).
        System.Windows.Forms.Timer majTimer;
        bool majEnCours;

        void MajAutoDemarrer()
        {
            if (coeur.Cfg.DerniereVersion != null && coeur.Cfg.DerniereVersion != AppVersion.Value)
                tray.ShowBalloonTip(5000, AppName, "Passe-Plat a été mis à jour (version " + AppVersion.Value + ").", ToolTipIcon.Info);
            if (coeur.Cfg.DerniereVersion != AppVersion.Value) { coeur.Cfg.DerniereVersion = AppVersion.Value; coeur.SauverConfig(); }
            if (coeur.Test && Environment.GetEnvironmentVariable("PP_UPDATE_URL") == null) return;
            int premier = coeur.Test ? 5000 : 120000;
            majTimer = new System.Windows.Forms.Timer { Interval = premier };
            majTimer.Tick += async (s, e) =>
            {
                majTimer.Interval = 6 * 3600 * 1000;
                await MajAuto();
            };
            majTimer.Start();
        }

        async Task MajAuto()
        {
            if (majEnCours) return;
            majEnCours = true;
            try
            {
                var u = await CheckUpdate() as Dictionary<string, object>;
                if (u == null || !(u["available"] is bool) || !(bool)u["available"] || !u.ContainsKey("zipUrl") || !IsInstalledCopy()) return;
                // Attend la fin des transferts et que personne ne se serve de la fenêtre (jusqu'à 6 h)
                for (int i = 0; i < 720; i++)
                {
                    if (coeur.Actifs == 0 && !(Visible && ContainsFocus && WindowState != FormWindowState.Minimized)) break;
                    await Task.Delay(30000);
                }
                if (coeur.Actifs != 0) return;
                await InstallUpdate(u);
            }
            catch { }
            finally { majEnCours = false; }
        }

        // ---------------- Mises à jour (GitHub Releases) ----------------
        const string UpdateRepo = "aucunlien34/passe-plat";

        static WebClient NewClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            var wc = new WebClient { Encoding = Encoding.UTF8 };
            wc.Headers[HttpRequestHeader.UserAgent] = "PassePlat-Updater";
            wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            return wc;
        }

        // Mise à jour automatique possible si l'appli peut écrire dans son dossier (installée ou version portable extraite)
        bool IsInstalledCopy()
        {
            if (Environment.GetEnvironmentVariable("PP_SETUP_TEST") != null) return true;
            if (appDir.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                string t = Path.Combine(appDir, ".test-ecriture-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                File.WriteAllText(t, "");
                File.Delete(t);
                return true;
            }
            catch { return false; }
        }

        static int CompareVersions(string a, string b)
        {
            Version va, vb;
            if (!Version.TryParse(a, out va) || !Version.TryParse(b, out vb)) return 0;
            return va.CompareTo(vb);
        }

        async Task<object> CheckUpdate()
        {
            string api = Environment.GetEnvironmentVariable("PP_UPDATE_URL") ?? ("https://api.github.com/repos/" + UpdateRepo + "/releases/latest");
            string body;
            using (var wc = NewClient()) body = await wc.DownloadStringTaskAsync(api);
            var rel = json.Deserialize<Dictionary<string, object>>(body);
            string latest = Convert.ToString(rel["tag_name"]).TrimStart('v', 'V');
            var result = new Dictionary<string, object> {
                { "current", AppVersion.Value }, { "latest", latest },
                { "available", CompareVersions(latest, AppVersion.Value) > 0 },
                { "notes", rel.ContainsKey("body") ? Convert.ToString(rel["body"]) : "" },
                { "pageUrl", Convert.ToString(rel["html_url"]) },
                { "installed", IsInstalledCopy() },
            };
            var assets = rel["assets"] as System.Collections.ArrayList;
            if (assets != null)
                foreach (Dictionary<string, object> a in assets)
                {
                    string name = Convert.ToString(a["name"]);
                    string digest = a.ContainsKey("digest") && a["digest"] != null ? Convert.ToString(a["digest"]) : null;
                    if (name.StartsWith("PassePlat-portable-") && name.EndsWith(".zip"))
                    {
                        result["zipUrl"] = Convert.ToString(a["browser_download_url"]);
                        result["zipSize"] = a["size"];
                        if (digest != null) result["zipDigest"] = digest;
                    }
                }
            return result;
        }

        static string UpdateDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Passe-Plat", "MisesAJour"); } }

        public static string RelaunchExe;
        public static string RelaunchArgs;
        public static int BrowserPid;

        async Task<string> Download(string url, string file, string expectedSize, string digest)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://github.com/" + UpdateRepo + "/releases/download/"))
                throw new Exception("Adresse de mise à jour invalide.");
            using (var wc = NewClient())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/octet-stream";
                await wc.DownloadFileTaskAsync(url, file);
            }
            long size = new FileInfo(file).Length;
            if (expectedSize != null && size.ToString() != expectedSize) { File.Delete(file); throw new Exception("Téléchargement incomplet, réessayez."); }
            if (digest != null && digest.StartsWith("sha256:"))
            {
                string actual;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var fs = File.OpenRead(file))
                    actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                if (actual != digest.Substring(7).ToLowerInvariant()) { File.Delete(file); throw new Exception("Le fichier téléchargé est altéré : mise à jour annulée."); }
            }
            return file;
        }

        // Mise à jour sans installateur (les antivirus bloquent volontiers les installateurs) :
        // l'application remplace elle-même ses fichiers puis redémarre.
        async Task<object> InstallUpdate(Dictionary<string, object> a)
        {
            if (Str(a, "zipUrl") == null) throw new Exception("Archive de mise à jour introuvable.");
            string updDir = UpdateDir;
            Directory.CreateDirectory(updDir);
            foreach (string old in Directory.GetFiles(updDir)) { try { File.Delete(old); } catch { } }
            string zip = Path.Combine(updDir, "PassePlat-" + (Str(a, "latest") ?? "nouvelle") + ".zip");
            await Download(Str(a, "zipUrl"), zip, Str(a, "zipSize"), Str(a, "zipDigest"));
            await Task.Run(() => ApplyZip(zip));
            try { File.Delete(zip); } catch { }
            try { BrowserPid = (int)web.CoreWebView2.BrowserProcessId; } catch { }
            RelaunchExe = Application.ExecutablePath;
            RelaunchArgs = Visible ? null : "/fond";   // caché avant la mise à jour : reste caché
            quitter = true;
            BeginInvoke((Action)(async () => { await Task.Delay(300); Close(); }));
            return true;
        }

        void ApplyZip(string zip)
        {
            string root = appDir.TrimEnd('\\');
            string exeName = Path.GetFileName(Application.ExecutablePath);
            var files = new List<KeyValuePair<string, byte[]>>();
            using (var arc = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                var entries = arc.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                string prefix = null;
                var firsts = entries.Select(e => e.FullName.Replace('/', '\\')).Select(n => n.IndexOf('\\') > 0 ? n.Substring(0, n.IndexOf('\\') + 1) : "").Distinct().ToList();
                if (firsts.Count == 1 && firsts[0] != "") prefix = firsts[0];
                foreach (var e in entries)
                {
                    string rel = e.FullName.Replace('/', '\\');
                    if (prefix != null) rel = rel.Substring(prefix.Length);
                    if (rel.Contains("..") || Path.IsPathRooted(rel)) throw new Exception("Archive de mise à jour invalide.");
                    using (var s = e.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        files.Add(new KeyValuePair<string, byte[]>(rel, ms.ToArray()));
                    }
                }
            }
            if (!files.Any(f => f.Key.Equals(exeName, StringComparison.OrdinalIgnoreCase)) || !files.Any(f => f.Key.StartsWith("renderer\\", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("Archive de mise à jour incomplète : mise à jour annulée.");

            var done = new List<string[]>();
            try
            {
                foreach (var f in files)
                {
                    string target = Path.Combine(root, f.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    string tmp = target + ".new";
                    File.WriteAllBytes(tmp, f.Value);
                    string moved = null;
                    if (File.Exists(target))
                    {
                        moved = target + ".old";
                        if (File.Exists(moved)) { try { File.Delete(moved); } catch { moved = target + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".old"; } }
                        File.Move(target, moved);
                    }
                    done.Add(new[] { target, moved });
                    File.Move(tmp, target);
                }
            }
            catch
            {
                for (int i = done.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        string target = done[i][0], moved = done[i][1];
                        if (File.Exists(target)) File.Delete(target);
                        if (moved != null) File.Move(moved, target);
                    }
                    catch { }
                }
                foreach (var f in files) { try { File.Delete(Path.Combine(root, f.Key) + ".new"); } catch { } }
                throw;
            }
            try
            {
                string key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PassePlat" + (Environment.GetEnvironmentVariable("PP_SETUP_TEST") != null ? "_TEST" : "");
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key, true))
                {
                    if (k != null)
                    {
                        var v = FileVersionInfo.GetVersionInfo(Path.Combine(root, exeName));
                        k.SetValue("DisplayVersion", v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart);
                    }
                }
            }
            catch { }
        }

        public static void CleanupOldFiles()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    foreach (string f in Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "*.old", SearchOption.AllDirectories)) { try { File.Delete(f); } catch { } }
                    foreach (string f in Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "*.new", SearchOption.AllDirectories)) { try { File.Delete(f); } catch { } }
                }
                catch { }
            });
        }

        static void OpenExternal(string url)
        {
            if (url != null && (url.StartsWith("https://") || url.StartsWith("http://")))
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    // ---------------- Sélecteur de dossier moderne (IFileOpenDialog) ----------------
    static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogCom { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem ppv);

        public static string Pick(IntPtr owner, string title, string initial)
        {
            var dlg = (IFileDialog)new FileOpenDialogCom();
            try
            {
                dlg.SetOptions(0x20 | 0x40 | 0x800);
                dlg.SetTitle(title);
                if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
                {
                    try
                    {
                        IShellItem folder;
                        SHCreateItemFromParsingName(initial, IntPtr.Zero, typeof(IShellItem).GUID, out folder);
                        dlg.SetFolder(folder);
                    }
                    catch { }
                }
                if (dlg.Show(owner) != 0) return null;
                IShellItem item;
                dlg.GetResult(out item);
                string path;
                item.GetDisplayName(0x80058000, out path);
                return path;
            }
            finally { Marshal.ReleaseComObject(dlg); }
        }
    }
}
