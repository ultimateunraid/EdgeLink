// Folder rules of WowFinder, on throw-away folders. Run with tests\wowfinder_test.ps1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EdgeLink;

class WowFinderTest
{
    static int failed;
    static void Check(string what, bool ok) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }
    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    static string Client(string root, string flavor, bool exe, bool addon)
    {
        string dir = Path.Combine(root, flavor);
        Directory.CreateDirectory(Path.Combine(dir, "Interface", "AddOns"));
        if (exe) File.WriteAllText(Path.Combine(dir, "Wow.exe"), "");
        if (addon) Directory.CreateDirectory(Path.Combine(dir, "Interface", "AddOns", "EdgeLink"));
        return dir;
    }

    static int Main()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "edgelink-wowfinder-" + Guid.NewGuid().ToString("N"));
        try
        {
            string games = Path.Combine(tmp, "My Games"), wow = Path.Combine(games, "World of Warcraft");
            string old = Path.Combine(tmp, "Old", "World of Warcraft"), odd = Path.Combine(tmp, "Spiele \u00fc", "WoW");
            string forever = Client(wow, "_forever_", true, false), left = Client(old, "_retail_", false, false);
            string retail = Client(odd, "_retail_", true, true);
            Directory.CreateDirectory(Path.Combine(tmp, "Empty"));

            Check("WoW folder itself", Same(WowFinder.ToRoot(wow), wow));
            Check("trailing slash and quotes", Same(WowFinder.ToRoot("\"" + wow + "\\\""), wow));
            Check("forward slashes", Same(WowFinder.ToRoot(wow.Replace('\\', '/')), wow));
            Check("client folder", Same(WowFinder.ToRoot(forever), wow));
            Check("AddOns folder", Same(WowFinder.ToRoot(Path.Combine(forever, "Interface", "AddOns")), wow));
            Check("Wow.exe", Same(WowFinder.ToRoot(Path.Combine(forever, "Wow.exe")), wow));
            Check("folder that holds WoW", Same(WowFinder.ToRoot(games), wow));
            Check("renamed folder with an umlaut", Same(WowFinder.ToRoot(odd), odd));
            Check("empty folder is refused", WowFinder.ToRoot(Path.Combine(tmp, "Empty")) == null);
            Check("missing folder is refused", WowFinder.ToRoot(Path.Combine(tmp, "Nope")) == null);
            Check("nothing, relative and nonsense are refused", WowFinder.ToRoot(null) == null && WowFinder.ToRoot("") == null &&
                  WowFinder.ToRoot("World of Warcraft") == null && WowFinder.ToRoot("C:\\a|b<>") == null);

            // Same shape as Battle.net's product.db: tag, length, text, next tag
            byte[] path = Encoding.UTF8.GetBytes(odd.Replace('\\', '/'));
            byte[] db = new byte[] { 0x0A, 0x03 }.Concat(Encoding.ASCII.GetBytes("wow")).Concat(new byte[] { 0x1A, 0x40, 0x0A, (byte)path.Length })
                .Concat(path).Concat(new byte[] { 0x12, 0x02, 0x75, 0x73, 0xFF, 0x00 }).ToArray();
            List<string> inDb = WowFinder.PathsIn(db);
            Check("folder read from product.db", inDb.Count == 1 && Same(WowFinder.ToRoot(inDb[0]), odd));

            List<WowFinder.Found> f = new List<WowFinder.Found>();
            WowFinder.Add(f, "registry", new string[] { old, null });
            WowFinder.Add(f, "common folder", new string[] { wow, wow.ToUpperInvariant(), odd });
            f = WowFinder.Order(f);
            Check("no duplicates", f.Count == 3);
            Check("a real game comes before leftovers", Same(f[0].Root, wow) && Same(f[2].Root, old));
            Check("no choice: every client", WowFinder.InstallTargets(f).Count == 3);

            f = new List<WowFinder.Found>();
            WowFinder.Add(f, "remembered", new string[] { wow });
            WowFinder.Add(f, "common folder", new string[] { old, odd });
            List<string> t = WowFinder.InstallTargets(f);
            Check("choice: chosen folder, and the client that already has the addon", t.Count == 2 && t.Contains(forever) && t.Contains(retail) && !t.Contains(left));
        }
        finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
        Console.WriteLine(failed == 0 ? "All passed" : failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
