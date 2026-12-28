// EdgeLink companion: Windows tray app. Built with the .NET Framework compiler (see build.cmd);
// C# 5 syntax so the compiler that ships with Windows can build it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace EdgeLink
{
    static class App
    {
        public static string ExeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EdgeLink");
        static readonly object logLock = new object();

        public static void Log(string msg)
        {
            try
            {
                lock (logLock)
                {
                    Directory.CreateDirectory(DataDir);
                    string path = Path.Combine(DataDir, "edgelink.log");
                    // Keep one older file instead of throwing history away (support needs what happened before)
                    if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                    {
                        string old = Path.Combine(DataDir, "edgelink.old.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }

        [STAThread]
        static int Main(string[] args)
        {
            // Setup helpers: run by the installer and uninstaller, no tray icon and no single-instance check.
            if (args.Length > 0)
            {
                string a = args[0].ToLowerInvariant();
                if (a == "--find-wow" && args.Length > 1) return FindWow(args[1], args.Length > 2 ? args[2] : null);
                if (a == "--install-addon" || a == "--uninstall-addon")
                {
                    StringBuilder report = new StringBuilder();
                    int done = 0, failed = 0;
                    int at = Array.FindIndex(args, x => x.Equals("--wow", StringComparison.OrdinalIgnoreCase));
                    string chosen = at > 0 && at + 1 < args.Length ? args[at + 1] : null;
                    if (a == "--uninstall-addon") done = TrayContext.RemoveAddonFiles(report);
                    else if (chosen != null && !TrayContext.UseWowFolder(chosen)) report.AppendLine("No World of Warcraft in " + chosen);
                    else done = TrayContext.InstallAddonFiles(report, out failed);
                    Log(a + ": " + report.ToString().Replace(Environment.NewLine, " | ").TrimEnd(' ', '|'));
                    Log(TrayContext.DescribeWowSearch(true));
                    // 0 = done, 2 = nothing found or copied, 3 = some game folders failed (setup tells the user)
                    return done <= 0 ? 2 : failed > 0 ? 3 : 0;
                }
            }
            RunTray();
            return 0;
        }

        // Setup's WoW folder page. Without a folder: writes every WoW found, best first. With one: writes the WoW folder
        // it belongs to. One path per line, UTF-8. Returns 0 when there is at least one, 2 when there is none.
        static int FindWow(string outFile, string folder)
        {
            List<string> roots = new List<string>();
            if (folder == null) roots.AddRange(WowFinder.Find().Select(f => f.Root));
            else if (WowFinder.ToRoot(folder) != null) roots.Add(WowFinder.ToRoot(folder));
            try { File.WriteAllLines(outFile, roots.ToArray(), new UTF8Encoding(true)); }
            catch (Exception ex) { Log("--find-wow: " + ex.Message); return 1; }
            return roots.Count > 0 ? 0 : 2;
        }

        static void RunTray()
        {
            bool created;
            using (Mutex m = new Mutex(true, "Local\\EdgeLinkCompanion", out created))
            {
                if (!created)
                {
                    MessageBox.Show("EdgeLink is already running. Look for its icon in the system tray.", "EdgeLink",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Native.MakeDpiAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log("UI error: " + e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log("Fatal: " + e.ExceptionObject); };
                TrayContext ctx;
                try { ctx = new TrayContext(); }
                catch (Exception ex)
                {
                    Log("Startup failed: " + ex);
                    MessageBox.Show("EdgeLink could not start:\n\n" + ex.Message, "EdgeLink", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                Application.Run(ctx);
            }
        }
    }

    // EdgeLink.ini next to the exe:  Port=8787  ProcessNames=Wow  Icons=true  IntervalMs=33
    class Settings
    {
        public int Port = 8787;
        public string[] ProcessNames = new string[] { "Wow" };
        public bool Icons = true;
        public bool CheckUpdates = true;
        public int IntervalMs = 33;
        public string UpdateFeed;                // testing / mirror only (https); normally empty

        public static Settings Load()
        {
            Settings s = new Settings();
            string path = Path.Combine(App.ExeDir, "EdgeLink.ini");
            if (!File.Exists(path)) return s;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                int n;
                if (k == "port" && int.TryParse(v, out n) && n > 0 && n < 65536) s.Port = n;
                else if (k == "processnames" && v.Length > 0) s.ProcessNames = v.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
                else if (k == "icons") s.Icons = !(v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0");
                else if (k == "checkupdates") s.CheckUpdates = !(v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0");
                else if (k == "intervalms" && int.TryParse(v, out n) && n >= 10 && n <= 1000) s.IntervalMs = n;
                else if (k == "updatefeed" && v.Length > 0) s.UpdateFeed = v;
            }
            return s;
        }
    }

    class TrayContext : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly Settings settings;
        readonly Bridge bridge;
        readonly NotifyIcon tray;
        readonly ToolStripMenuItem statusItem, startupItem, inputItem, updateItem, checkItem;
        readonly ToolStripSeparator updateSep;
        readonly System.Windows.Forms.Timer timer;
        System.Threading.Timer updateTimer;
        SynchronizationContext ui;
        readonly Updater updater;
        Updater.Release updateRelease;

        public TrayContext()
        {
            settings = Settings.Load();
            Directory.CreateDirectory(App.DataDir);
            App.Log("Starting EdgeLink " + Application.ProductVersion + " from " + App.ExeDir + " on port " + settings.Port);
            LogEnvironment();

            bridge = new Bridge();
            bridge.AppVersion = Application.ProductVersion;
            bridge.Log = App.Log;
            bridge.Port = settings.Port;
            bridge.ProcessNames = settings.ProcessNames;
            bridge.IntervalMs = settings.IntervalMs;
            bridge.WidgetDir = Path.Combine(App.ExeDir, "widget");
            if (settings.Icons)
            {
                bridge.Icons = new IconCache(Path.Combine(App.DataDir, "cache", "icons"));
                bridge.Maps = new MapCache(Path.Combine(App.DataDir, "cache", "maps"));
            }
            bridge.Trails = new TrailStore(Path.Combine(App.DataDir, "trails"));
            bridge.Chars = new CharStore(Path.Combine(App.DataDir, "chars"));
            bridge.Certificate = FindCertificate();
            bridge.AllowInput = ReadAllowInput();
            updater = new Updater
            {
                Current = new Version(Application.ProductVersion), ExeDir = App.ExeDir, DataDir = App.DataDir,
                Feed = settings.UpdateFeed ?? Updater.DefaultFeed, Log = App.Log,
                ConfirmInstall = ConfirmUpdate
            };
            bridge.UpdateJson = updater.StateJson;
            bridge.UpdateAction = delegate (string action, string version)
            {
                if (action == "install") return updater.StartInstall(version);
                ThreadPool.QueueUserWorkItem(delegate { updater.Check(); });
                return "{\"ok\":true,\"status\":\"checking\"}";
            };
            try { bridge.Start(); }
            catch (System.Net.Sockets.SocketException ex)
            {
                throw new Exception("Port " + settings.Port + " is already in use (" + ex.Message + "). Close the other EdgeLink (for example the old PowerShell window) or set Port= in EdgeLink.ini.");
            }

            statusItem = new ToolStripMenuItem("Starting...") { Enabled = false };
            startupItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
            inputItem = new ToolStripMenuItem("Let widget taps control WoW", null, delegate { ToggleInput(); });
            inputItem.Checked = bridge.AllowInput;
            inputItem.ToolTipText = "Taps on the Edge can track quests and set map waypoints in WoW (one tap = one action).";
            startupItem.Checked = IsStartupEnabled();

            updateItem = new ToolStripMenuItem("Update available") { Visible = false };
            updateItem.Font = new Font(updateItem.Font, FontStyle.Bold);
            updateItem.Click += delegate { OfferUpdate(); };
            updateSep = new ToolStripSeparator { Visible = false };
            checkItem = new ToolStripMenuItem("Check for updates", null, delegate { CheckForUpdatesNow(); });

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(updateItem);
            menu.Items.Add(updateSep);
            menu.Items.Add(statusItem);
            menu.Items.Add(checkItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Open widget in browser", null, delegate { OpenUrl("http://localhost:" + settings.Port + "/"); }));
            menu.Items.Add(new ToolStripMenuItem("Install widget in iCUE", null, delegate { InstallWidget(); }));
            menu.Items.Add(new ToolStripMenuItem("Install / update WoW addon", null, delegate { InstallAddon(); }));
            menu.Items.Add(new ToolStripMenuItem("Choose WoW folder...", null, delegate { if (ChooseWowFolder()) InstallAddon(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(inputItem);
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripMenuItem("Open log folder", null, delegate { OpenUrl(App.DataDir); }));
            menu.Items.Add(new ToolStripMenuItem("Save diagnostic report", null, delegate { SaveDiagnostics(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { ExitThread(); }));

            Icon icon;
            try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { icon = SystemIcons.Application; }
            tray = new NotifyIcon { Icon = icon, Text = "EdgeLink", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += delegate { OpenUrl("http://localhost:" + settings.Port + "/"); };

            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += delegate { UpdateStatus(); };
            timer.Start();
            UpdateStatus();

            // Update check: GitHub's latest release, a minute after start and then twice a day (CheckUpdates=false turns it off)
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            updater.OnAvailable = delegate (Updater.Release r)
            {
                ui.Post(delegate
                {
                    updateRelease = r;
                    updateItem.Text = "Update available: " + r.Tag;
                    updateItem.Visible = updateSep.Visible = true;
                    tray.ShowBalloonTip(8000, "EdgeLink " + r.Tag + " is available",
                        "See what's new and upgrade from the version tag on the Edge, or right-click this icon.", ToolTipIcon.Info);
                }, null);
            };
            updater.BeforeInstall = delegate { ui.Post(delegate { ExitThread(); }, null); };
            if (settings.CheckUpdates)
                updateTimer = new System.Threading.Timer(delegate { updater.Check(); }, null, TimeSpan.FromSeconds(20), TimeSpan.FromHours(6));

            string firstRun = Path.Combine(App.DataDir, "firstrun.done");
            if (!File.Exists(firstRun))
            {
                tray.ShowBalloonTip(6000, "EdgeLink is running",
                    "It lives here in the system tray. Right-click for options, such as installing the WoW addon and the iCUE widget.", ToolTipIcon.Info);
                try { File.WriteAllText(firstRun, DateTime.Now.ToString("o")); } catch { }
            }
            ThreadPool.QueueUserWorkItem(delegate { NoticeIfNoWow(); });
        }

        // A silent update cannot show setup's message, so say it here, once per version, when there is no WoW folder.
        void NoticeIfNoWow()
        {
            try
            {
                if (WowFinder.Find().Count > 0) return;
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                {
                    if (k.GetValue("NoWowNotice") as string == Application.ProductVersion) return;
                    k.SetValue("NoWowNotice", Application.ProductVersion);
                }
                App.Log(DescribeWowSearch(false));
                ui.Post(delegate
                {
                    tray.ShowBalloonTip(10000, "EdgeLink can't find World of Warcraft",
                        "The WoW addon isn't installed. Right-click this icon and pick \"Choose WoW folder...\".", ToolTipIcon.Warning);
                }, null);
            }
            catch (Exception ex) { App.Log("WoW folder check failed: " + ex.Message); }
        }

        // Kept for the existing test: "v1.7.0" newer than the running 1.6.0.0?
        internal static bool IsNewer(string tag, Version current) { return Updater.IsNewer(tag, current); }

        // Every install, whether started from the widget or the tray, is approved here on the desktop.
        // (Web pages can reach the local bridge, so a request from the widget is never enough by itself.)
        static bool ConfirmUpdate(Updater.Release r)
        {
            string notes = (r.Body ?? "").Trim();
            if (notes.Length > 1500) notes = notes.Substring(0, 1500) + "...";
            return MessageBox.Show("Install EdgeLink " + r.Tag + "?\n\n" + notes +
                "\n\nEdgeLink downloads the setup program from GitHub, checks its checksum and code signature, then installs it and restarts. /reload in WoW afterwards.",
                "EdgeLink update", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2,
                MessageBoxOptions.DefaultDesktopOnly) == DialogResult.Yes;
        }

        // Tray menu: install (the updater asks for confirmation), or open the download page for a copy that cannot self-update
        void OfferUpdate()
        {
            Updater.Release r = updateRelease;
            if (r == null) { OpenUrl(Updater.ReleasesPage); return; }
            string notes = (r.Body ?? "").Trim();
            if (notes.Length > 1500) notes = notes.Substring(0, 1500) + "...";
            if (!updater.CanInstall())
            {
                if (MessageBox.Show("EdgeLink " + r.Tag + " is available.\n\n" + notes + "\n\nOpen the download page?", "EdgeLink update",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) OpenUrl(r.HtmlUrl);
                return;
            }
            App.Log("Update from tray: " + updater.StartInstall(r.Version));
        }

        // Tray "Check for updates": ask GitHub now (even with CheckUpdates=false) and always answer.
        void CheckForUpdatesNow()
        {
            checkItem.Enabled = false;
            checkItem.Text = "Checking for updates...";
            ThreadPool.QueueUserWorkItem(delegate
            {
                Updater.CheckResult r;
                try { r = updater.CheckNow(); }
                catch (Exception ex) { r = new Updater.CheckResult { Status = "error", Error = ex.Message, CheckedAt = DateTime.Now }; }
                ui.Post(delegate { ShowCheckResult(r); }, null);
            });
        }

        void ShowCheckResult(Updater.CheckResult r)
        {
            checkItem.Enabled = true;
            checkItem.Text = "Check for updates";
            App.Log("Manual update check: " + r.Status + (r.Newest != null ? ", newest " + r.Newest.Tag : "") + (r.Error != null ? " - " + r.Error : ""));
            string mine = updater.Current.ToString(3);
            if (r.Status == "available" && r.Newest != null)
            {
                // Same path as the "Update available" item (the automatic check announces each version only once)
                updateRelease = r.Newest;
                updateItem.Text = "Update available: " + r.Newest.Tag;
                updateItem.Visible = updateSep.Visible = true;
                OfferUpdate();
            }
            else if (r.Status == "uptodate")
                MessageBox.Show("You're running the latest version of EdgeLink (" + mine + ").\n\nChecked at " + r.CheckedAt.ToString("t") + ".",
                    "EdgeLink update", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (r.Status == "error")
            {
                if (MessageBox.Show("EdgeLink couldn't check for updates.\n\n" + (r.Error ?? "Unknown error") + "\n\nOpen the releases page instead?",
                    "EdgeLink update", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) OpenUrl(Updater.ReleasesPage);
            }
            else
                MessageBox.Show("An update is already being installed (" + r.Status + ").", "EdgeLink update", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        static X509Certificate2 FindCertificate()
        {
            try
            {
                X509Store store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadOnly);
                X509Certificate2 best = null;
                foreach (X509Certificate2 c in store.Certificates)
                {
                    if (c.FriendlyName == "EdgeLink localhost" && c.HasPrivateKey && c.NotAfter > DateTime.Now && (best == null || c.NotAfter > best.NotAfter))
                        best = c;
                }
                store.Close();
                return best;
            }
            catch (Exception ex) { App.Log("Certificate lookup failed: " + ex.Message); return null; }
        }

        void UpdateStatus()
        {
            string s;
            double age = bridge.SnapshotAgeSeconds;
            if (!bridge.WowFound) s = "WoW not running";
            else if (age < 0) s = bridge.CaptureHint != null ? "WoW found - " + bridge.CaptureHint + " (see log)" : "WoW found - waiting for the EdgeLink addon";
            else if (age > 10) s = "Paused (no update for " + (int)age + " s)";
            else s = "Live";
            statusItem.Text = "Status: " + s;
            string tip = "EdgeLink - " + s;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        static void OpenUrl(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("Open failed for " + target + ": " + ex.Message); }
        }

        void InstallWidget()
        {
            string pkg = Directory.GetFiles(App.ExeDir, "*.icuewidget").FirstOrDefault();
            if (pkg == null)
            {
                MessageBox.Show("No .icuewidget file was found next to EdgeLink.exe.", "EdgeLink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            OpenUrl(pkg); // iCUE handles .icuewidget files
        }

        // Every game client in every WoW folder found (see WowFinder).
        static List<string> FindWowFlavors()
        {
            return WowFinder.Find().SelectMany(f => WowFinder.Flavors(f.Root)).ToList();
        }

        // Remembers the WoW folder the user picked; false when there is no WoW in it.
        internal static bool UseWowFolder(string path)
        {
            string root = WowFinder.ToRoot(path);
            if (root == null) return false;
            WowFinder.Remember(root);
            App.Log("WoW folder chosen: " + root);
            return true;
        }

        // Asks for the WoW folder until it gets one with WoW in it, or the user cancels.
        static bool ChooseWowFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Choose your World of Warcraft folder (the one with _forever_ or _retail_ inside).";
                dlg.ShowNewFolderButton = false;
                WowFinder.Found best = WowFinder.Find().FirstOrDefault();
                if (best != null) dlg.SelectedPath = best.Root;
                while (dlg.ShowDialog() == DialogResult.OK)
                {
                    if (UseWowFolder(dlg.SelectedPath)) return true;
                    if (MessageBox.Show("There is no World of Warcraft in:\n" + dlg.SelectedPath + "\n\nChoose another folder?", "EdgeLink",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return false;
                }
            }
            return false;
        }

        static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        // Copies addon\EdgeLink into the WoW clients (WowFinder.InstallTargets). Returns how many copies succeeded; -1 = addon files missing.
        internal static int InstallAddonFiles(StringBuilder report, out int failed)
        {
            failed = 0;
            string src = Path.Combine(App.ExeDir, "addon", "EdgeLink");
            if (!Directory.Exists(src)) { report.AppendLine("Addon files not found next to EdgeLink.exe"); return -1; }
            int ok = 0;
            foreach (string flavor in WowFinder.InstallTargets(WowFinder.Find()))
            {
                string dst = Path.Combine(flavor, "Interface", "AddOns", "EdgeLink");
                try { CopyDir(src, dst); ok++; report.AppendLine("Installed:  " + dst); }
                catch (Exception ex) { failed++; report.AppendLine("Failed:  " + dst + "\n   " + ex.Message); }
            }
            return ok;
        }

        // Removes Interface\AddOns\EdgeLink from every WoW flavor found (saved variables are left alone).
        internal static int RemoveAddonFiles(StringBuilder report)
        {
            int ok = 0;
            foreach (string flavor in FindWowFlavors())
            {
                string dst = Path.Combine(flavor, "Interface", "AddOns", "EdgeLink");
                if (!Directory.Exists(dst)) continue;
                try { Directory.Delete(dst, true); ok++; report.AppendLine("Removed:  " + dst); }
                catch (Exception ex) { report.AppendLine("Failed:  " + dst + "\n   " + ex.Message); }
            }
            return ok;
        }

        void InstallAddon()
        {
            StringBuilder report = new StringBuilder();
            int failed, n = InstallAddonFiles(report, out failed);
            App.Log("Addon install: " + report.ToString().Replace(Environment.NewLine, " | ").TrimEnd(' ', '|'));
            App.Log(DescribeWowSearch(true));
            if (n < 0)
            {
                MessageBox.Show("The addon files were not found next to EdgeLink.exe (expected addon\\EdgeLink).", "EdgeLink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (report.Length == 0)
            {
                if (MessageBox.Show("EdgeLink couldn't find World of Warcraft, so the addon isn't installed.\n\nChoose your WoW folder now?", "EdgeLink",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes && ChooseWowFolder()) InstallAddon();
                return;
            }
            report.AppendLine();
            report.AppendLine("Type /reload in game (or restart WoW) to load it.");
            MessageBox.Show(report.ToString(), "EdgeLink addon", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Where the addon installer looked, what it found, and whether the WoW that is running is one of those clients.
        internal static string DescribeWowSearch(bool afterInstall)
        {
            List<WowFinder.Found> roots = WowFinder.Find();
            List<string> flavors = roots.SelectMany(f => WowFinder.Flavors(f.Root)).ToList();
            List<string> found = new List<string>();
            foreach (string f in flavors)
            {
                string dir = Path.Combine(f, "Interface", "AddOns", "EdgeLink"), iface;
                string v = Directory.Exists(dir) ? SystemInfo.AddonVersionIn(dir, out iface) : null;
                found.Add(Path.GetFileName(f) + (v == null ? " (no addon)" : " (addon " + (v.Length > 0 ? v : "?") + ")"));
            }
            string s = "WoW folders found: " + WowFinder.Describe(roots) + ". Clients: " + (found.Count > 0 ? string.Join(", ", found.ToArray()) : "none");
            string running = SystemInfo.ListProcesses(new string[] { "Wow", "WowClassic", "WowB", "WowT" });
            if (running != "none")
            {
                s += ". Running: " + running;
                foreach (string f in flavors)
                    if (running.IndexOf(f + "\\", StringComparison.OrdinalIgnoreCase) >= 0)
                        return s + ". WoW is running from " + Path.GetFileName(f) + (afterInstall ? ": restart WoW to load a newly installed addon (/reload is enough for an update)" : "");
                if (running.Contains(":\\")) s += ". WARNING: the running WoW is not in any folder EdgeLink installs to - copy addon\\EdgeLink into its Interface\\AddOns by hand";
            }
            return s;
        }

        void LogEnvironment()
        {
            try
            {
                App.Log(SystemInfo.DescribeEnvironment());
                foreach (string m in SystemInfo.Monitors()) App.Log("Monitor: " + m);
                App.Log("Settings: ProcessNames=" + string.Join(",", settings.ProcessNames) + ", IntervalMs=" + settings.IntervalMs + ", Icons=" + settings.Icons +
                        ", CheckUpdates=" + settings.CheckUpdates + (settings.UpdateFeed != null ? ", custom UpdateFeed" : "") +
                        ", control of WoW " + (ReadAllowInput() ? "on" : "off"));
            }
            catch (Exception ex) { App.Log("Environment check failed: " + ex.Message); }
        }

        // Tray -> "Save diagnostic report": one folder with report.txt and the four corner captures, ready to send.
        void SaveDiagnostics()
        {
            string dir = null;
            try
            {
                dir = Path.Combine(App.DataDir, "diagnostics", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("EdgeLink diagnostic report, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
                sb.AppendLine("Companion " + Application.ProductVersion + " from " + App.ExeDir);
                sb.AppendLine(statusItem.Text);
                sb.AppendLine(SystemInfo.DescribeEnvironment());
                foreach (string m in SystemInfo.Monitors()) sb.AppendLine("Monitor: " + m);
                sb.AppendLine(DescribeWowSearch(false));
                sb.Append(bridge.DiagnosticText(dir));
                sb.AppendLine();
                sb.AppendLine("---- edgelink.log (last 400 lines) ----");
                foreach (string line in LogTail(400)) sb.AppendLine(line);
                File.WriteAllText(Path.Combine(dir, "report.txt"), sb.ToString());
                App.Log("Diagnostic report saved to " + dir);
                OpenUrl(dir);
                MessageBox.Show("Saved to:\n" + dir + "\n\nSend report.txt and the strip-*.png images to the EdgeLink developer. " +
                                "The images are only the thin strips at the corners of WoW's window.", "EdgeLink diagnostic report",
                                MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                App.Log("Diagnostic report failed: " + ex);
                MessageBox.Show("Could not save the diagnostic report:\n\n" + ex.Message, "EdgeLink", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        static List<string> LogTail(int count)
        {
            List<string> lines = new List<string>();
            foreach (string name in new string[] { "edgelink.old.log", "edgelink.log" })
            {
                string path = Path.Combine(App.DataDir, name);
                if (!File.Exists(path)) continue;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader r = new StreamReader(fs))
                {
                    string line;
                    while ((line = r.ReadLine()) != null) lines.Add(line);
                }
            }
            return lines.Count > count ? lines.GetRange(lines.Count - count, count) : lines;
        }

        const string SettingsKey = @"Software\EdgeLink";
        static bool ReadAllowInput()
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey)) return k != null && Convert.ToInt32(k.GetValue("AllowInput", 0)) == 1; }
            catch { return false; }
        }

        void ToggleInput()
        {
            bridge.AllowInput = !bridge.AllowInput;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue("AllowInput", bridge.AllowInput ? 1 : 0, RegistryValueKind.DWord);
            inputItem.Checked = bridge.AllowInput;
            App.Log("Widget control of WoW " + (bridge.AllowInput ? "enabled" : "disabled"));
        }

        static bool IsStartupEnabled()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue("EdgeLink") != null;
        }

        void ToggleStartup()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (IsStartupEnabled()) k.DeleteValue("EdgeLink", false);
                else k.SetValue("EdgeLink", "\"" + Application.ExecutablePath + "\"");
            }
            startupItem.Checked = IsStartupEnabled();
        }

        protected override void ExitThreadCore()
        {
            App.Log("Exiting");
            timer.Stop();
            if (updateTimer != null) updateTimer.Dispose();
            tray.Visible = false;
            tray.Dispose();
            bridge.Stop();
            base.ExitThreadCore();
        }
    }
}
