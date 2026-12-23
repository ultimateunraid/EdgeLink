// WoW install detection and addon install/remove tests: path normalization, EdgeLink.ini WowPath,
// Battle.net Uninstall registry lookup, flavor folder discovery, and addon copy/remove.
// Built and run by tests\wow_install_test.ps1 (with ..\companion\EdgeLinkApp.cs, Updater.cs and EdgeLinkCore.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using EdgeLink;

static class WowInstallTest
{
    static int fails;
    static void Ok(bool cond, string what) { Console.WriteLine((cond ? "  ok   " : "  FAIL ") + what); if (!cond) fails++; }

    static int Main()
    {
        Console.WriteLine("path normalization");
        Ok(TrayContext.NormalizeWowRoot(@"C:\Games\World of Warcraft") == @"C:\Games\World of Warcraft", "root path preserved");
        Ok(TrayContext.NormalizeWowRoot(@"C:\Games\World of Warcraft\") == @"C:\Games\World of Warcraft", "trailing backslash trimmed");
        Ok(TrayContext.NormalizeWowRoot(@"C:\Games\World of Warcraft\_forever_\") == @"C:\Games\World of Warcraft", "flavor folder resolves to parent root");
        Ok(TrayContext.NormalizeWowRoot(@"C:\Games\World of Warcraft\_retail_\WoW.exe") == @"C:\Games\World of Warcraft", "exe path resolves to parent root");
        Ok(TrayContext.NormalizeWowRoot("\"C:\\Games\\World of Warcraft\\_classic_era_\\WoWClassic.exe\",0") == @"C:\Games\World of Warcraft", "quoted DisplayIcon with index resolves to parent root");
        Ok(TrayContext.NormalizeWowRoot(@"  ""C:\Games\World of Warcraft\""  ") == @"C:\Games\World of Warcraft", "whitespace and quotes trimmed");
        Ok(TrayContext.NormalizeWowRoot("") == null && TrayContext.NormalizeWowRoot(null) == null, "empty and null return null");

        Console.WriteLine("EdgeLink.ini WowPath");
        string work = Path.Combine(Path.GetTempPath(), "edgelink-wow-install-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(work);
            string iniPath = Path.Combine(work, "EdgeLink.ini");
            File.WriteAllText(iniPath, "# comment\r\nPort=8787\r\nWowPath=C:\\Games\\World of Warcraft\\_forever_; D:\\Games\\WoW; c:\\games\\world of warcraft\r\n");
            Settings s = Settings.Load(iniPath);
            List<string> parsed = TrayContext.ParseWowPaths(s.WowPath);
            Ok(parsed.Count == 2, "semicolon-separated WowPath parsed and deduplicated (got " + parsed.Count + ")");
            Ok(parsed.Contains(@"C:\Games\World of Warcraft", StringComparer.OrdinalIgnoreCase), "flavor entry normalized to root");
            Ok(parsed.Contains(@"D:\Games\WoW", StringComparer.OrdinalIgnoreCase), "second custom root preserved");

            Console.WriteLine("Uninstall registry lookup");
            string regRoot = @"Software\EdgeLinkTest_" + Guid.NewGuid().ToString("N");
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(regRoot + @"\World of Warcraft"))
                    k.SetValue("InstallLocation", @"C:\Games\World of Warcraft");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(regRoot + @"\World of Warcraft Classic Era"))
                    k.SetValue("DisplayIcon", "\"D:\\Blizzard\\World of Warcraft\\_classic_era_\\WoWClassic.exe\",0");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(regRoot + @"\Warcraft III"))
                    k.SetValue("InstallLocation", @"C:\Games\Warcraft III");

                List<string> regRoots = new List<string>();
                TrayContext.AddUninstallRoots(regRoots, Registry.CurrentUser, regRoot);
                Ok(regRoots.Contains(@"C:\Games\World of Warcraft", StringComparer.OrdinalIgnoreCase), "reads InstallLocation from World of Warcraft Uninstall key");
                Ok(regRoots.Contains(@"D:\Blizzard\World of Warcraft", StringComparer.OrdinalIgnoreCase), "falls back to DisplayIcon when InstallLocation is absent");
                Ok(!regRoots.Contains(@"C:\Games\Warcraft III", StringComparer.OrdinalIgnoreCase), "ignores unrelated Warcraft III Uninstall key");
            }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(regRoot, false); } catch { }
            }

            Console.WriteLine("flavor discovery and addon install/remove");
            string fakeWow = Path.Combine(work, "World of Warcraft");
            string forever = Path.Combine(fakeWow, "_forever_");
            string retail = Path.Combine(fakeWow, "_retail_");
            string emptyFlavor = Path.Combine(fakeWow, "_empty_");
            string dataDir = Path.Combine(fakeWow, "Data");
            Directory.CreateDirectory(Path.Combine(forever, "Interface"));
            Directory.CreateDirectory(Path.Combine(forever, "WTF", "Account", "TEST", "SavedVariables"));
            string savedVars = Path.Combine(forever, "WTF", "Account", "TEST", "SavedVariables", "EdgeLink.lua");
            File.WriteAllText(savedVars, "EdgeLinkDB = {}");
            Directory.CreateDirectory(retail);
            File.WriteAllText(Path.Combine(retail, "Wow.exe"), "stub");
            Directory.CreateDirectory(emptyFlavor);
            Directory.CreateDirectory(dataDir);

            List<string> flavors = TrayContext.FindWowFlavors(new string[] { fakeWow, fakeWow.ToUpperInvariant(), Path.Combine(work, "missing") });
            Ok(flavors.Count == 2, "finds only valid _*_ flavor folders and deduplicates (got " + flavors.Count + ")");
            Ok(flavors.Contains(forever, StringComparer.OrdinalIgnoreCase), "finds flavor with Interface folder (_forever_)");
            Ok(flavors.Contains(retail, StringComparer.OrdinalIgnoreCase), "finds flavor with Wow*.exe (_retail_)");
            Ok(!flavors.Contains(emptyFlavor, StringComparer.OrdinalIgnoreCase) && !flavors.Contains(dataDir, StringComparer.OrdinalIgnoreCase), "skips empty _*_ and non-flavor folders");

            string fakeApp = Path.Combine(work, "EdgeLinkApp");
            string srcAddon = Path.Combine(fakeApp, "addon", "EdgeLink");
            Directory.CreateDirectory(srcAddon);
            File.WriteAllText(Path.Combine(srcAddon, "EdgeLink.toc"), "## Version: 1.9.2\r\n");
            File.WriteAllText(Path.Combine(srcAddon, "EdgeLink.lua"), "-- test\r\n");

            StringBuilder report = new StringBuilder();
            int installed = TrayContext.InstallAddonFiles(report, fakeApp, flavors);
            Ok(installed == 2, "installed addon into both flavors (got " + installed + ")");
            Ok(File.Exists(Path.Combine(forever, "Interface", "AddOns", "EdgeLink", "EdgeLink.toc")), "addon copied into _forever_");
            Ok(File.Exists(Path.Combine(retail, "Interface", "AddOns", "EdgeLink", "EdgeLink.toc")), "addon copied into _retail_");

            StringBuilder rmReport = new StringBuilder();
            int removed = TrayContext.RemoveAddonFiles(rmReport, flavors);
            Ok(removed == 2, "removed addon from both flavors (got " + removed + ")");
            Ok(!Directory.Exists(Path.Combine(forever, "Interface", "AddOns", "EdgeLink")), "addon folder removed from _forever_");
            Ok(File.Exists(savedVars), "SavedVariables left untouched on remove");

            Console.WriteLine("default roots");
            List<string> defaults = TrayContext.FindWowRoots();
            Ok(defaults.Count >= 2, "FindWowRoots returns at least the default Program Files paths");
            Ok(defaults.Count == defaults.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "FindWowRoots has no case-insensitive duplicates");
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }

        Console.WriteLine(fails == 0 ? "WOW INSTALL OK" : fails + " FAILED");
        return fails == 0 ? 0 : 1;
    }
}
