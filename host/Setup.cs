// Passe-Plat — installateur / mise à jour / désinstallation (par utilisateur, sans droits administrateur)
// Les fichiers de l'application sont embarqués (ressource payload.zip). Les données de l'utilisateur
// (%APPDATA%\Passe-Plat) ne sont JAMAIS écrasées : elles sont sauvegardées avant chaque mise à jour.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using PassePlat;

[assembly: AssemblyTitle("Installation de Passe-Plat")]
[assembly: AssemblyProduct("Passe-Plat")]
[assembly: AssemblyDescription("Installation de Passe-Plat")]
[assembly: AssemblyCopyright("Passe-Plat")]

namespace PassePlatSetup
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                if (args.Length > 0 && args[0] == "/uninstall") return Uninstaller.Start();
                if (args.Length > 1 && args[0] == "/uninstall-run") return Uninstaller.Run(args[1], args.Contains("/silent"));
                if (args.Contains("/silent"))
                {
                    bool desktop = !Setup.IsInstalled() || File.Exists(Setup.DesktopLink);
                    Setup.Install(desktop, null);
                    if (args.Contains("/relaunch")) // mise à jour automatique lancée depuis l'application
                        Process.Start(new ProcessStartInfo(Path.Combine(Setup.InstallDir, Setup.ExeName)) { UseShellExecute = true, WorkingDirectory = Setup.InstallDir });
                    return 0;
                }
                Application.Run(new SetupForm());
                return 0;
            }
            catch (Exception ex)
            {
                bool relaunch = args.Contains("/relaunch");
                if (!args.Contains("/silent") || relaunch)
                    MessageBox.Show((relaunch ? "La mise à jour a échoué : la version actuelle est conservée.\n\n" : "") + ex.Message, Setup.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                string exe = Path.Combine(Setup.InstallDir, Setup.ExeName);
                if (relaunch && File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Setup.InstallDir });
                return 1;
            }
        }
    }

    // ---------------------------------------------------------------- logique d'installation
    static class Setup
    {
        public const string AppName = "Passe-Plat";
        public const string ExeName = "Passe-Plat.exe";
        public const string UninstallExe = "Désinstaller Passe-Plat.exe";

        // PP_SETUP_TEST=<dossier> : tout est redirigé dans ce dossier (tests sans toucher au système)
        static readonly string TestRoot = Environment.GetEnvironmentVariable("PP_SETUP_TEST");
        static string Root(Environment.SpecialFolder f, string testSub)
        {
            return TestRoot != null ? Path.Combine(TestRoot, testSub) : Environment.GetFolderPath(f);
        }
        public static string InstallDir { get { return Path.Combine(Root(Environment.SpecialFolder.LocalApplicationData, "LocalAppData"), "Programs", AppName); } }
        public static string DataDir { get { return Path.Combine(Root(Environment.SpecialFolder.ApplicationData, "AppData"), AppName); } }
        public static string DataFile { get { return Path.Combine(DataDir, "config.json"); } }
        public static string BackupDir { get { return Path.Combine(DataDir, "Sauvegardes"); } }
        public static string DesktopLink { get { return Path.Combine(Root(Environment.SpecialFolder.DesktopDirectory, "Bureau"), AppName + ".lnk"); } }
        public static string StartLink { get { return Path.Combine(Root(Environment.SpecialFolder.Programs, "MenuDemarrer"), AppName + ".lnk"); } }
        static string RegKey { get { return @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PassePlat" + (TestRoot != null ? "_TEST" : ""); } }

        public static bool IsInstalled() { return File.Exists(Path.Combine(InstallDir, ExeName)); }

        public static string InstalledVersion()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RegKey))
            {
                if (k != null && k.GetValue("DisplayVersion") != null) return k.GetValue("DisplayVersion").ToString();
            }
            string exe = Path.Combine(InstallDir, ExeName);
            if (File.Exists(exe))
            {
                var v = FileVersionInfo.GetVersionInfo(exe);
                return v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart;
            }
            return null;
        }

        public static int CompareVersions(string a, string b)
        {
            Version va, vb;
            if (!Version.TryParse(a ?? "0.0", out va) || !Version.TryParse(b ?? "0.0", out vb)) return 0;
            return va.CompareTo(vb);
        }

        public static bool WebView2Present()
        {
            const string id = @"\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            foreach (var key in new[] { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node" + id), Registry.LocalMachine.OpenSubKey(@"SOFTWARE" + id), Registry.CurrentUser.OpenSubKey(@"Software" + id) })
            {
                if (key == null) continue;
                using (key)
                {
                    object pv = key.GetValue("pv");
                    if (pv != null && pv.ToString() != "" && pv.ToString() != "0.0.0.0") return true;
                }
            }
            return false;
        }

        // Ferme proprement l'application si elle est ouverte (ses données sont enregistrées en continu)
        public static void CloseRunningApp()
        {
            string name = Path.GetFileNameWithoutExtension(ExeName);
            string installedExe = Path.GetFullPath(Path.Combine(InstallDir, ExeName));
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    // Seule la copie installée bloque la mise à jour : on ne ferme pas une copie portable lancée ailleurs
                    if (!string.Equals(Path.GetFullPath(p.MainModule.FileName), installedExe, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!p.CloseMainWindow() || !p.WaitForExit(8000))
                    {
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                }
                catch { }
            }
            WaitWebView2Processes();
        }

        // Les processus WebView2 de l'application (msedgewebview2.exe) survivent quelques secondes à sa fermeture
        // et peuvent garder le dossier d'installation occupé : on attend leur fin, sinon on les arrête.
        static void WaitWebView2Processes()
        {
            string marker = @"Passe-Plat\WebView2";
            if (TestRoot != null) marker = Path.Combine(TestRoot, "AppData");
            for (int i = 0; i < 40; i++)
            {
                var ids = WebView2Ids(marker);
                if (ids.Count == 0) return;
                if (i >= 20) // toujours là après 5 s : arrêt forcé
                {
                    foreach (int id in ids) { try { Process.GetProcessById(id).Kill(); } catch { } }
                }
                Thread.Sleep(250);
            }
        }

        static List<int> WebView2Ids(string marker)
        {
            var ids = new List<int>();
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedgewebview2.exe'"))
                using (var res = q.Get())
                {
                    foreach (System.Management.ManagementObject o in res)
                    {
                        string cmd = o["CommandLine"] as string;
                        if (cmd != null && cmd.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) ids.Add(Convert.ToInt32(o["ProcessId"]));
                    }
                }
            }
            catch { }
            return ids;
        }

        // Copie de sécurité des données avant mise à jour (10 dernières conservées)
        public static string BackupData(string oldVersion)
        {
            if (!File.Exists(DataFile)) return null;
            Directory.CreateDirectory(BackupDir);
            string name = "avant mise à jour " + (oldVersion ?? "inconnue") + " - " + DateTime.Now.ToString("yyyy-MM-dd HH'h'mm'm'ss") + ".json";
            string target = Path.Combine(BackupDir, name);
            File.Copy(DataFile, target, true);
            foreach (var old in new DirectoryInfo(BackupDir).GetFiles("avant mise à jour *.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(10))
            {
                try { old.Delete(); } catch { }
            }
            return target;
        }

        // Réessaie pendant ~30 s : un fichier peut rester occupé un moment (antivirus, processus qui se termine)
        static void Retry(Action a) { Retry(a, 120); }
        static void Retry(Action a, int tries)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (IOException) { if (i >= tries) throw; Thread.Sleep(250); }
                catch (UnauthorizedAccessException) { if (i >= tries) throw; Thread.Sleep(250); }
            }
        }

        // Solution de secours si le dossier ne peut pas être renommé : remplacement fichier par fichier
        static void CopyOver(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
            {
                string target = Path.Combine(to, Path.GetFileName(f));
                Retry(() => File.Copy(f, target, true), 40);
            }
            foreach (string d in Directory.GetDirectories(from)) CopyOver(d, Path.Combine(to, Path.GetFileName(d)));
        }

        public static void Install(bool desktopShortcut, Action<int, string> progress)
        {
            Action<int, string> step = progress ?? ((p, s) => { });
            string oldVersion = InstalledVersion();

            step(10, "Fermeture de l'application si elle est ouverte…");
            CloseRunningApp();

            step(25, "Sauvegarde de vos données…");
            BackupData(oldVersion);

            step(40, "Copie des fichiers de l'application…");
            string dir = InstallDir;
            string fresh = dir + ".nouveau", previous = dir + ".ancien";
            Directory.CreateDirectory(Path.GetDirectoryName(dir));
            if (Directory.Exists(fresh)) Retry(() => Directory.Delete(fresh, true));
            if (Directory.Exists(previous)) Retry(() => Directory.Delete(previous, true));
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
            {
                zip.ExtractToDirectory(fresh);
            }
            File.Copy(Application.ExecutablePath, Path.Combine(fresh, UninstallExe), true);

            step(70, "Remplacement de l'ancienne version…");
            // Échange de dossiers : en cas d'échec, l'ancienne version est remise en place
            bool hadOld = Directory.Exists(dir);
            bool moved = true;
            if (hadOld)
            {
                try { Retry(() => Directory.Move(dir, previous)); }
                catch (IOException) { moved = false; }
                catch (UnauthorizedAccessException) { moved = false; }
            }
            if (!moved)
            {
                // Dossier encore occupé (ex. fenêtre de l'Explorateur ouverte dessus) : on remplace les fichiers en place
                step(75, "Remplacement des fichiers…");
                CopyOver(fresh, dir);
                try { Directory.Delete(fresh, true); } catch { }
            }
            else
            {
                try { Retry(() => Directory.Move(fresh, dir)); }
                catch
                {
                    if (hadOld && !Directory.Exists(dir)) Directory.Move(previous, dir);
                    throw;
                }
                if (hadOld) { try { Directory.Delete(previous, true); } catch { } }
            }

            step(85, "Raccourcis…");
            string exe = Path.Combine(dir, ExeName);
            Shortcut(StartLink, exe, dir);
            if (desktopShortcut) Shortcut(DesktopLink, exe, dir);
            else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);

            step(95, "Inscription dans les applications Windows…");
            using (var k = Registry.CurrentUser.CreateSubKey(RegKey))
            {
                long kb = new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024;
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", AppVersion.Value);
                k.SetValue("Publisher", AppName);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + Path.Combine(dir, UninstallExe) + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + Path.Combine(dir, UninstallExe) + "\" /uninstall /silent");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            step(100, "Terminé");
        }

        public static void Shortcut(string link, string target, string workDir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link));
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                Type lt = lnk.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workDir });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { target + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "Transferts de fichiers" });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                Marshal.ReleaseComObject(lnk);
            }
            finally { Marshal.ReleaseComObject(shell); }
        }

        public static void RemoveInstall(string dir)
        {
            CloseRunningApp();
            foreach (string l in new[] { DesktopLink, StartLink }) { try { if (File.Exists(l)) File.Delete(l); } catch { } }
            if (Directory.Exists(dir)) Retry(() => Directory.Delete(dir, true));
            Registry.CurrentUser.DeleteSubKeyTree(RegKey, false);
            // Lancement avec Windows
            if (TestRoot == null)
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)) if (k != null && k.GetValue(AppName) != null) k.DeleteValue(AppName); } catch { }
            }
        }

        public static Image LoadLogo()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png"))
            {
                return s == null ? null : new Bitmap(s);
            }
        }
    }

    // ---------------------------------------------------------------- désinstallation
    static class Uninstaller
    {
        // Lancé depuis le dossier installé : on se copie dans %TEMP% pour pouvoir supprimer ce dossier
        public static int Start()
        {
            string tmp = Path.Combine(Path.GetTempPath(), "pp-desinstallation-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
            File.Copy(Application.ExecutablePath, tmp, true);
            bool silent = Environment.GetCommandLineArgs().Contains("/silent");
            Process.Start(tmp, "/uninstall-run \"" + Setup.InstallDir + "\"" + (silent ? " /silent" : ""));
            return 0;
        }

        public static int Run(string dir, bool silent)
        {
            if (!silent && MessageBox.Show(
                    "Désinstaller « Passe-Plat » de cet ordinateur ?\n\nLes fichiers reçus ne sont pas supprimés.",
                    Setup.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return 0;
            Thread.Sleep(500);
            Setup.RemoveInstall(dir);

            if (!silent && Directory.Exists(Setup.DataDir) &&
                MessageBox.Show(
                    "Supprimer aussi vos données (annuaire, historique, conditions mémorisées, paramètres) ?\n\n" +
                    "Répondez NON si vous comptez réinstaller l'application : vous les retrouverez telles quelles.",
                    Setup.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                try { Directory.Delete(Setup.DataDir, true); } catch { }
            }
            if (!silent) MessageBox.Show("« Passe-Plat » a été désinstallé.", Setup.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);

            // Suppression différée de cette copie temporaire
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & del /f /q \"" + Application.ExecutablePath + "\"")
            { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
            return 0;
        }
    }

    // ---------------------------------------------------------------- fenêtre d'installation
    class SetupForm : Form
    {
        static readonly Color Accent = Color.FromArgb(0x2f, 0x6f, 0x73);
        readonly Label body = new Label();
        readonly LinkLabel wvLink = new LinkLabel();
        readonly CheckBox chkDesktop = new CheckBox();
        readonly CheckBox chkLaunch = new CheckBox();
        readonly ProgressBar bar = new ProgressBar();
        readonly Label status = new Label();
        readonly Button btnOk = new Button();
        readonly Button btnCancel = new Button();
        bool done;

        public SetupForm()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            Font = new Font("Segoe UI", 9.5f);
            Text = "Installation — " + Setup.AppName;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(580, 420);
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var header = new Panel { Location = new Point(0, 0), Size = new Size(580, 96), BackColor = Accent };
            var logo = new PictureBox { Location = new Point(24, 16), Size = new Size(64, 64), SizeMode = PictureBoxSizeMode.Zoom, Image = Setup.LoadLogo(), BackColor = Color.Transparent };
            var title = new Label { Text = Setup.AppName, ForeColor = Color.White, Font = new Font("Georgia", 18f, FontStyle.Bold), Location = new Point(102, 18), AutoSize = true, BackColor = Color.Transparent };
            var sub = new Label { Text = "Transferts de fichiers à la maison — version " + AppVersion.Value, ForeColor = Color.FromArgb(0xdd, 0xec, 0xec), Location = new Point(105, 56), AutoSize = true, BackColor = Color.Transparent };
            header.Controls.AddRange(new Control[] { logo, title, sub });

            body.Location = new Point(26, 114);
            body.Size = new Size(530, 150);
            wvLink.Location = new Point(26, 262);
            wvLink.Size = new Size(530, 40);
            wvLink.Visible = false;
            wvLink.Text = "⚠ Le composant Microsoft Edge WebView2 est introuvable : l'application ne pourra pas s'ouvrir sans lui. Télécharger WebView2 (gratuit, Microsoft)";
            wvLink.LinkArea = new LinkArea(wvLink.Text.IndexOf("Télécharger"), wvLink.Text.Length - wvLink.Text.IndexOf("Télécharger"));
            wvLink.LinkClicked += (s, e) => Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true });

            chkDesktop.Text = "Créer un raccourci sur le Bureau";
            chkDesktop.Location = new Point(28, 306);
            chkDesktop.AutoSize = true;
            chkLaunch.Text = "Lancer Passe-Plat à la fin";
            chkLaunch.Location = new Point(28, 332);
            chkLaunch.AutoSize = true;
            chkLaunch.Checked = true;

            bar.Location = new Point(26, 310);
            bar.Size = new Size(528, 18);
            bar.Visible = false;
            status.Location = new Point(26, 334);
            status.Size = new Size(528, 22);
            status.ForeColor = Color.DimGray;
            status.Visible = false;

            var footer = new Panel { Location = new Point(0, 364), Size = new Size(580, 56), BackColor = Color.FromArgb(0xf6, 0xf3, 0xee) };
            btnCancel.Text = "Annuler";
            btnCancel.Size = new Size(110, 32);
            btnCancel.Location = new Point(316, 12);
            btnCancel.Click += (s, e) => Close();
            btnOk.Size = new Size(140, 32);
            btnOk.Location = new Point(436, 12);
            btnOk.Left = 580 - 24 - 140;
            btnCancel.Left = btnOk.Left - 10 - 110;
            btnOk.BackColor = Accent;
            btnOk.ForeColor = Color.White;
            btnOk.FlatStyle = FlatStyle.Flat;
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btnOk.Click += OnOk;
            footer.Controls.AddRange(new Control[] { btnCancel, btnOk });
            AcceptButton = btnOk;
            CancelButton = btnCancel;

            Controls.AddRange(new Control[] { header, body, wvLink, chkDesktop, chkLaunch, bar, status, footer });
            Describe();
        }

        void Describe()
        {
            string installed = Setup.InstalledVersion();
            bool hasData = File.Exists(Setup.DataFile);
            string dataLine = hasData
                ? "Vos réglages sont conservés (identifiant, dossiers). Les fichiers reçus ne sont jamais touchés."
                : "";
            if (installed == null)
            {
                body.Text = "Passe-Plat va être installé pour votre compte Windows (aucun droit administrateur nécessaire), dans :\n\n" +
                            Setup.InstallDir + "\n\n" + (hasData ? dataLine : "Il apparaîtra dans le menu Démarrer.");
                btnOk.Text = "Installer";
                chkDesktop.Checked = true;
            }
            else
            {
                int c = Setup.CompareVersions(AppVersion.Value, installed);
                string head = c > 0 ? "La version " + installed + " est installée. Elle va être mise à jour vers la version " + AppVersion.Value + "."
                            : c == 0 ? "La version " + installed + " est déjà installée. Vous pouvez la réinstaller."
                            : "Attention : une version plus récente (" + installed + ") est installée. Elle sera remplacée par la version " + AppVersion.Value + ".";
                body.Text = head + "\n\n" + dataLine + (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Setup.ExeName)).Length > 0 ? "\n\nL'application est ouverte : elle sera fermée automatiquement." : "");
                btnOk.Text = c > 0 ? "Mettre à jour" : "Réinstaller";
                chkDesktop.Checked = File.Exists(Setup.DesktopLink);
            }
            wvLink.Visible = !Setup.WebView2Present();
        }

        async void OnOk(object sender, EventArgs e)
        {
            if (done)
            {
                if (chkLaunch.Checked)
                    Process.Start(new ProcessStartInfo(Path.Combine(Setup.InstallDir, Setup.ExeName)) { UseShellExecute = true, WorkingDirectory = Setup.InstallDir });
                Close();
                return;
            }
            btnOk.Enabled = btnCancel.Enabled = false;
            chkDesktop.Visible = chkLaunch.Visible = false;
            bar.Visible = status.Visible = true;
            bool desktop = chkDesktop.Checked;
            try
            {
                await Task.Run(() => Setup.Install(desktop, (p, s) => BeginInvoke((Action)(() => { bar.Value = p; status.Text = s; }))));
                done = true;
                body.Text = "Passe-Plat " + AppVersion.Value + " est installé.\n\nVous le trouverez dans le menu Démarrer" + (desktop ? " et sur le Bureau" : "") + ".\n" +
                            "Pour une prochaine version, il suffira de lancer le nouvel installateur : vos données seront conservées.";
                status.Text = "Installation terminée.";
                chkLaunch.Location = new Point(28, 334);
                status.Visible = false;
                chkLaunch.Visible = true;
                btnOk.Text = "Terminer";
                btnOk.Enabled = true;
                btnCancel.Visible = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "L'installation a échoué :\n\n" + ex.Message + "\n\nL'ancienne version (si présente) a été conservée.", Setup.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                btnOk.Enabled = btnCancel.Enabled = true;
                bar.Visible = status.Visible = false;
                chkDesktop.Visible = chkLaunch.Visible = true;
            }
        }
    }
}
