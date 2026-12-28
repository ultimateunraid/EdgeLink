// Finds World of Warcraft wherever it is installed. Used by the tray app and, through "EdgeLink.exe --find-wow",
// by the setup program, so both always agree. C# 5 syntax (see build.cmd).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace EdgeLink
{
    // A "root" is the World of Warcraft folder; a "flavor" is a game client inside it (_forever_, _retail_, ...).
    public static class WowFinder
    {
        public class Found
        {
            public string Root, Source;
            public bool Playable;      // has a Wow*.exe, not just folders left behind after a move or uninstall
        }

        const string SettingsKey = @"Software\EdgeLink", FolderValue = "WowFolder";
        static readonly string[] ProcessNames = new string[] { "Wow", "WowClassic", "WowB", "WowT" };

        // ---- the remembered choice (setup's WoW folder page, or the tray's "Choose WoW folder") ----
        public static string Remembered()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                    return k == null ? null : k.GetValue(FolderValue) as string;
            }
            catch (Exception) { return null; }
        }

        public static void Remember(string root)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue(FolderValue, root);
        }

        // ---- folder rules ----
        static bool HasGame(string flavor)
        {
            try { return Directory.GetFiles(flavor, "Wow*.exe").Length > 0; } catch (Exception) { return false; }
        }

        public static List<string> Flavors(string root)
        {
            List<string> flavors = new List<string>();
            try
            {
                foreach (string dir in Directory.GetDirectories(root, "_*_"))
                    if (Directory.Exists(Path.Combine(dir, "Interface")) || HasGame(dir)) flavors.Add(dir);
            }
            catch (Exception) { }
            return flavors;
        }

        // Accepts the WoW folder, anything inside it (_forever_, Interface\AddOns, Wow.exe), or the folder that holds it.
        // Returns the WoW folder, or null when there is no WoW there.
        public static string ToRoot(string path)
        {
            try
            {
                if (path == null) return null;
                path = path.Trim().Trim('"').Trim();
                if (path.Length < 3 || !Path.IsPathRooted(path)) return null;
                DirectoryInfo start = new DirectoryInfo(Path.GetFullPath(path));
                DirectoryInfo d = start;
                for (int up = 0; d != null && up < 6; up++, d = d.Parent)
                    if (Flavors(d.FullName).Count > 0) return Clean(d.FullName);
                string child = Path.Combine(start.FullName, "World of Warcraft");
                return Flavors(child).Count > 0 ? Clean(child) : null;
            }
            catch (Exception) { return null; }
        }

        static string Clean(string dir) { return dir.Length > 3 ? dir.TrimEnd('\\') : dir; }

        // ---- where to look ----
        // Every WoW found, best first: the remembered folder, then folders with a game in them, then leftovers.
        public static List<Found> Find()
        {
            List<Found> all = new List<Found>();
            Try(all, "remembered", delegate { return new string[] { Remembered() }; });
            Try(all, "running", RunningPaths);
            Try(all, "registry", RegistryPaths);
            Try(all, "Battle.net", BattleNetPaths);
            Try(all, "installed apps", UninstallPaths);
            Try(all, "common folder", CommonPaths);
            return Order(all);
        }

        public static List<Found> Order(List<Found> all)
        {
            return all.OrderBy(f => f.Source == "remembered" ? 0 : f.Playable ? 1 : 2).ToList();   // OrderBy is stable
        }

        static void Try(List<Found> all, string source, Func<IEnumerable<string>> paths)
        {
            try { Add(all, source, paths()); } catch (Exception) { }
        }

        public static void Add(List<Found> all, string source, IEnumerable<string> paths)
        {
            foreach (string p in paths)
            {
                string root = ToRoot(p);
                if (root == null || all.Any(f => f.Root.Equals(root, StringComparison.OrdinalIgnoreCase))) continue;
                all.Add(new Found { Root = root, Source = source, Playable = Flavors(root).Any(HasGame) });
            }
        }

        static IEnumerable<string> RunningPaths()
        {
            List<string> paths = new List<string>();
            foreach (string name in ProcessNames)
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    IntPtr h = OpenProcess(0x1000 /* query limited information */, false, (uint)p.Id);
                    if (h == IntPtr.Zero) continue;
                    StringBuilder sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref size)) paths.Add(Path.GetDirectoryName(sb.ToString()));
                    CloseHandle(h);
                }
            }
            return paths;
        }

        static IEnumerable<string> RegistryPaths()
        {
            List<string> paths = new List<string>();
            foreach (RegistryView view in new RegistryView[] { RegistryView.Registry32, RegistryView.Registry64 })
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey k = hklm.OpenSubKey(@"SOFTWARE\Blizzard Entertainment\World of Warcraft"))
                    if (k != null) paths.Add(k.GetValue("InstallPath") as string);
            return paths;
        }

        static IEnumerable<string> UninstallPaths()
        {
            List<string> paths = new List<string>();
            foreach (RegistryHive hive in new RegistryHive[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (RegistryView view in new RegistryView[] { RegistryView.Registry32, RegistryView.Registry64 })
                    using (RegistryKey hk = RegistryKey.OpenBaseKey(hive, view))
                    using (RegistryKey list = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (list == null) continue;
                        foreach (string name in list.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey k = list.OpenSubKey(name))
                                {
                                    string title = k == null ? null : k.GetValue("DisplayName") as string;
                                    if (title != null && title.IndexOf("World of Warcraft", StringComparison.OrdinalIgnoreCase) >= 0)
                                        paths.Add(k.GetValue("InstallLocation") as string);
                                }
                            }
                            catch (Exception) { }
                        }
                    }
            return paths;
        }

        // Battle.net's own records: product.db lists the folder of every installed game, and its settings hold the
        // default folder for new games. Only folder names are read from either.
        static IEnumerable<string> BattleNetPaths()
        {
            List<string> paths = new List<string>();
            string db = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Battle.net", "Agent", "product.db");
            byte[] data = ReadShared(db);
            if (data != null) paths.AddRange(PathsIn(data));
            string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Battle.net", "Battle.net.config");
            data = ReadShared(cfg);
            if (data != null)
            {
                Match m = Regex.Match(Encoding.UTF8.GetString(data), "\"DefaultInstallPath\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success) paths.Add(m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\/", "/"));
            }
            return paths;
        }

        static byte[] ReadShared(string file)
        {
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length > 8 * 1024 * 1024) return null;
                using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (MemoryStream ms = new MemoryStream()) { fs.CopyTo(ms); return ms.ToArray(); }
            }
            catch (Exception) { return null; }
        }

        // product.db is a protobuf file: strings end at a control byte, so the folder names can be picked out directly.
        public static List<string> PathsIn(byte[] data)
        {
            List<string> paths = new List<string>();
            foreach (Match m in Regex.Matches(Encoding.UTF8.GetString(data), "[A-Za-z]:[\\\\/][^\\x00-\\x1F\"*?<>|:]{1,250}"))
                if (!paths.Contains(m.Value)) paths.Add(m.Value);
            return paths;
        }

        static IEnumerable<string> CommonPaths()
        {
            List<string> paths = new List<string>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try { if (d.DriveType != DriveType.Fixed || !d.IsReady) continue; } catch (Exception) { continue; }
                foreach (string dir in new string[] { "", "Program Files (x86)", "Program Files", "Games", "Game", "Battle.net", "Battlenet",
                                                      "Blizzard", "Blizzard Games", "Blizzard Entertainment", @"Games\Battle.net", @"Games\Blizzard" })
                    paths.Add(Path.Combine(d.RootDirectory.FullName, dir, "World of Warcraft"));
            }
            return paths;
        }

        // ---- which clients get the addon ----
        static bool HasAddon(string flavor) { return Directory.Exists(Path.Combine(flavor, "Interface", "AddOns", "EdgeLink")); }

        // Nothing remembered (or that folder is gone): every client found. Otherwise the remembered folder's clients,
        // plus the running one and any other that already has the addon, so an update never leaves an old copy behind.
        public static List<string> InstallTargets(List<Found> found)
        {
            bool chosen = found.Any(f => f.Source == "remembered");
            List<string> targets = new List<string>();
            foreach (Found f in found)
                foreach (string flavor in Flavors(f.Root))
                    if (!chosen || f.Source == "remembered" || f.Source == "running" || HasAddon(flavor)) targets.Add(flavor);
            return targets;
        }

        public static string Describe(List<Found> found)
        {
            string remembered = Remembered();
            string s = found.Count == 0
                ? "none (looked at the running game, the registry, Battle.net, installed apps and common folders on every fixed drive)"
                : string.Join(", ", found.Select(f => f.Root + " (" + f.Source + (f.Playable ? "" : ", no game in it") + ")").ToArray());
            if (!string.IsNullOrEmpty(remembered) && !found.Any(f => f.Source == "remembered")) s += ". The chosen folder is gone: " + remembered;
            return s;
        }

        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    }
}
