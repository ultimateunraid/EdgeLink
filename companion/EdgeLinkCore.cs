// EdgeLink companion core. Compiled at runtime by Start-EdgeLink.ps1 (Add-Type).
// Kept to C# 5 syntax so Windows PowerShell 5.1 can compile it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace EdgeLink
{
    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT pt);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint mapType);
        const uint KEYUP = 0x0002;
        public const byte VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_F1 = 0x70;

        public static void Key(byte vk, bool down)
        {
            keybd_event(vk, (byte)MapVirtualKey(vk, 0), down ? 0 : KEYUP, UIntPtr.Zero);
        }

        // What MakeDpiAware managed to set, for the log. Wrong DPI awareness makes the capture look in the wrong place.
        public static string DpiResult = "not set";
        static bool dpiDone;

        public static void MakeDpiAware()
        {
            if (dpiDone) return;
            dpiDone = true;
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) { DpiResult = "per-monitor v2 set"; return; }
                DpiResult = "per-monitor v2 refused (error " + Marshal.GetLastWin32Error() + ")";
            }
            catch (Exception ex) { DpiResult = "per-monitor v2 unavailable (" + ex.GetType().Name + ")"; }
            try { DpiResult += SetProcessDPIAware() ? ", system-aware set" : ", system-aware refused"; } catch { DpiResult += ", system-aware unavailable"; }
        }
    }

    public class Page
    {
        public int SnapshotId, Index, Count;
        public byte[] Payload;
        // v2 live position
        public bool HasPos;
        public int MapId, Facing, Flags;
        public double X, Y;
    }

    public static class Protocol
    {
        public const int Magic1 = 0xE7, Magic2 = 0x1D, Version = 1;
        public const int Blocks = 160, BlockPx = 4, Header = 10;

        public static int Fletcher16(byte[] data, int start, int len)
        {
            int s1 = 0, s2 = 0;
            for (int i = start; i < start + len; i++)
            {
                s1 = (s1 + data[i]) % 255;
                s2 = (s2 + s1) % 255;
            }
            return s2 * 256 + s1;
        }

        // Returns null when the strip is absent; sets error on a bad checksum or version.
        public static Page Decode(Bitmap bmp, int ox, int oy, out string error)
        {
            error = null;
            int c = BlockPx / 2;
            byte[] d = new byte[Blocks * 3];
            for (int i = 0; i < Blocks; i++)
            {
                int x = ox + i * BlockPx + c, y = oy + c;
                if (x >= bmp.Width || y >= bmp.Height) return null;
                Color px = bmp.GetPixel(x, y);
                d[i * 3] = px.R; d[i * 3 + 1] = px.G; d[i * 3 + 2] = px.B;
                if (i == 0 && (d[0] != Magic1 || d[1] != Magic2)) return null;
            }
            int ver = d[2];
            if (ver != 1 && ver != 2) { error = "version " + ver; return null; }
            int header = ver == 1 ? 10 : 18;
            int plen = d[6] * 256 + d[7];
            if (plen > Blocks * 3 - header) { error = "length"; return null; }
            int want = d[8] * 256 + d[9];
            // v1: checksum covers the payload; v2: position bytes 10..17 + payload
            int sumStart = ver == 1 ? 10 : 10;
            int sumLen = ver == 1 ? plen : 8 + plen;
            if (Fletcher16(d, sumStart, sumLen) != want) { error = "checksum"; return null; }
            Page p = new Page();
            p.SnapshotId = d[3]; p.Index = d[4]; p.Count = d[5];
            p.Payload = new byte[plen];
            Buffer.BlockCopy(d, header, p.Payload, 0, plen);
            if (ver == 2)
            {
                p.HasPos = true;
                p.MapId = d[10] * 256 + d[11];
                p.X = (d[12] * 256 + d[13]) / 65535.0;
                p.Y = (d[14] * 256 + d[15]) / 65535.0;
                p.Facing = d[16];
                p.Flags = d[17];
            }
            return p;
        }
    }

    public class Assembler
    {
        int currentId = -1, currentCount = 0;
        Dictionary<int, byte[]> pages = new Dictionary<int, byte[]>();

        // Returns the full payload text when a snapshot completes, otherwise null.
        public string Add(Page p)
        {
            if (p.SnapshotId != currentId || p.Count != currentCount)
            {
                currentId = p.SnapshotId; currentCount = p.Count; pages.Clear();
            }
            pages[p.Index] = p.Payload;
            if (pages.Count < currentCount) return null;
            MemoryStream ms = new MemoryStream();
            for (int i = 0; i < currentCount; i++)
            {
                byte[] b;
                if (!pages.TryGetValue(i, out b)) return null;
                ms.Write(b, 0, b.Length);
            }
            pages.Clear();
            currentId = -1;
            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    public static class Json
    {
        public static string Esc(string s)
        {
            if (s == null) return "null";
            StringBuilder sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        public static string Num(string s)
        {
            double v;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                return v.ToString(CultureInfo.InvariantCulture);
            return "null";
        }
    }

    // Converts the addon's tab-separated snapshot into JSON for the widget.
    public static class SnapshotParser
    {
        // "12,34" -> "12,34" as JSON numbers (empty parts dropped)
        static string NumList(string csv)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string v in csv.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(Json.Num(v));
            }
            return sb.ToString();
        }

        static string F(string[] f, int i) { return i < f.Length ? f[i] : ""; }

        public static string ToJson(string text)
        {
            StringBuilder player = new StringBuilder("null"), map = new StringBuilder("null");
            List<string> bags = new List<string>();
            List<string> gear = new List<string>();
            List<string> quests = new List<string>();
            List<string> maps = new List<string>();
            List<string> pins = new List<string>();
            List<string> areas = new List<string>();
            List<string> skills = new List<string>();
            List<string> nodes = new List<string>();
            List<string> stats = new List<string>();
            List<string> nearby = new List<string>();
            List<string> friends = new List<string>();
            string addonVersion = "";
            List<string> reps = new List<string>();
            List<string> bank = new List<string>();
            List<string> recipes = new List<string>();
            List<string> tree = new List<string>();
            string session = "null", charName = null, charRealm = "", navJson = "null", polestarJson = "null", statusJson = "null";
            List<string> services = null;
            string caps = null;
            string error = null;
            StringBuilder bagItems = null; string bagHead = null;
            string group = "";

            foreach (string line in text.Split('\n'))
            {
                if (line.Length == 0) continue;
                string[] f = line.Split('\t');
                switch (f[0])
                {
                    case "P":
                        charName = F(f, 1); charRealm = F(f, 2);
                        player = new StringBuilder();
                        player.Append("{\"name\":").Append(Json.Esc(F(f, 1)))
                              .Append(",\"realm\":").Append(Json.Esc(F(f, 2)))
                              .Append(",\"level\":").Append(Json.Num(F(f, 3)))
                              .Append(",\"class\":").Append(Json.Esc(F(f, 4)))
                              .Append(",\"race\":").Append(Json.Esc(F(f, 5)))
                              .Append(",\"money\":").Append(Json.Num(F(f, 6)))
                              .Append(",\"zone\":").Append(Json.Esc(F(f, 7)))
                              .Append(",\"subzone\":").Append(Json.Esc(F(f, 8)))
                              .Append(",\"faction\":").Append(Json.Esc(F(f, 9))).Append('}');
                        break;
                    case "S":
                        if (bagHead != null) bags.Add(bagHead + bagItems.ToString() + "]}");
                        bagHead = "{\"bag\":" + Json.Num(F(f, 1)) + ",\"slots\":" + Json.Num(F(f, 2)) +
                                  ",\"free\":" + Json.Num(F(f, 3)) + ",\"name\":" + Json.Esc(F(f, 4)) + ",\"items\":[";
                        bagItems = new StringBuilder();
                        break;
                    case "B":
                        if (bagItems == null) break;
                        if (bagItems.Length > 0) bagItems.Append(',');
                        bagItems.Append("{\"slot\":").Append(Json.Num(F(f, 2)))
                                .Append(",\"id\":").Append(Json.Num(F(f, 3)))
                                .Append(",\"count\":").Append(Json.Num(F(f, 4)))
                                .Append(",\"q\":").Append(Json.Num(F(f, 5)))
                                .Append(",\"name\":").Append(Json.Esc(F(f, 6)))
                                .Append(",\"icon\":").Append(Json.Num(F(f, 7)))
                                .Append(",\"cls\":").Append(Json.Num(F(f, 8)))
                                .Append(",\"sub\":").Append(Json.Num(F(f, 9)))
                                .Append(",\"sell\":").Append(Json.Num(F(f, 10)))
                                .Append(",\"ah\":").Append(Json.Num(F(f, 11))).Append('}');
                        break;
                    case "E":
                        gear.Add("{\"slot\":" + Json.Num(F(f, 1)) + ",\"id\":" + Json.Num(F(f, 2)) +
                                 ",\"q\":" + Json.Num(F(f, 3)) + ",\"name\":" + Json.Esc(F(f, 4)) +
                                 ",\"dur\":" + Json.Num(F(f, 5)) + ",\"durMax\":" + Json.Num(F(f, 6)) +
                                 ",\"icon\":" + Json.Num(F(f, 7)) + "}");
                        break;
                    case "G":
                        group = F(f, 1);
                        break;
                    case "Q":
                        StringBuilder objs = new StringBuilder();
                        string raw = F(f, 5);
                        if (raw.Length > 0)
                        {
                            foreach (string o in raw.Split('\u001f'))
                            {
                                if (o.Length == 0) continue;
                                if (objs.Length > 0) objs.Append(',');
                                objs.Append("{\"done\":").Append(o[0] == '1' ? "true" : "false")
                                    .Append(",\"text\":").Append(Json.Esc(o.Substring(1))).Append('}');
                            }
                        }
                        quests.Add("{\"id\":" + Json.Num(F(f, 1)) + ",\"level\":" + Json.Num(F(f, 2)) +
                                   ",\"complete\":" + Json.Num(F(f, 3)) + ",\"title\":" + Json.Esc(F(f, 4)) +
                                   ",\"group\":" + Json.Esc(group) + ",\"tag\":" + Json.Esc(F(f, 6)) + ",\"objectives\":[" + objs + "]}");
                        break;
                    case "M":
                        // v2: M id widthYards heightYards name mapType minX maxX minY maxY (current map first, then parents)
                        string m = "{\"id\":" + Json.Num(F(f, 1)) +
                                   ",\"yw\":" + Json.Num(F(f, 2)) + ",\"yh\":" + Json.Num(F(f, 3)) +
                                   ",\"name\":" + Json.Esc(F(f, 4)) + ",\"type\":" + Json.Num(F(f, 5)) +
                                   ",\"rect\":" + (F(f, 6).Length > 0 && F(f, 9).Length > 0
                                       ? "[" + Json.Num(F(f, 6)) + "," + Json.Num(F(f, 7)) + "," + Json.Num(F(f, 8)) + "," + Json.Num(F(f, 9)) + "]"
                                       : "null") + "}";
                        if (maps.Count == 0) map = new StringBuilder(m);
                        maps.Add(m);
                        int mid;
                        if (MapNames != null && int.TryParse(F(f, 1), out mid))
                            lock (MapNames) { MapNames[mid] = F(f, 4) + "\t" + F(f, 5); }
                        break;
                    case "N":
                        pins.Add("{\"map\":" + Json.Num(F(f, 1)) + ",\"kind\":" + Json.Esc(F(f, 2)) +
                                 ",\"x\":" + Json.Num(F(f, 3)) + ",\"y\":" + Json.Num(F(f, 4)) +
                                 ",\"name\":" + Json.Esc(F(f, 5)) + ",\"state\":" + Json.Num(F(f, 6)) +
                                 ",\"faction\":" + Json.Num(F(f, 7)) + "}");
                        break;
                    case "Z":
                        caps = F(f, 1);
                        break;
                    case "K":
                        skills.Add("{\"name\":" + Json.Esc(F(f, 1)) + ",\"rank\":" + Json.Num(F(f, 2)) +
                                   ",\"max\":" + Json.Num(F(f, 3)) + ",\"id\":" + Json.Num(F(f, 4)) + "}");
                        break;
                    case "W":
                        StringBuilder pts = new StringBuilder();
                        foreach (string pt in F(f, 3).Split(';'))
                        {
                            string[] v = pt.Split(',');
                            if (v.Length < 3) continue;
                            if (pts.Length > 0) pts.Append(',');
                            pts.Append('[').Append(Json.Num(v[0])).Append(',').Append(Json.Num(v[1])).Append(',').Append(Json.Num(v[2])).Append(']');
                        }
                        nodes.Add("{\"kind\":" + Json.Esc(F(f, 1)) + ",\"name\":" + Json.Esc(F(f, 2)) + ",\"item\":" + Json.Num(F(f, 4)) + ",\"pts\":[" + pts + "]}");
                        break;
                    case "R":
                        areas.Add("{\"quest\":" + Json.Num(F(f, 1)) + ",\"map\":" + Json.Num(F(f, 2)) +
                                  ",\"w\":" + Json.Num(F(f, 3)) + ",\"h\":" + Json.Num(F(f, 4)) +
                                  ",\"runs\":" + Json.Esc(F(f, 5)) + "}");
                        break;
                    case "T":
                        stats.Add("{\"group\":" + Json.Esc(F(f, 1)) + ",\"label\":" + Json.Esc(F(f, 2)) +
                                  ",\"value\":" + Json.Esc(F(f, 3)) + ",\"color\":" + Json.Esc(F(f, 4)) + "}");
                        break;

                    case "Y":
                        session = "{\"start\":" + Json.Num(F(f, 1)) + ",\"xp\":" + Json.Num(F(f, 2)) + ",\"xpMax\":" + Json.Num(F(f, 3)) +
                                  ",\"rested\":" + Json.Num(F(f, 4)) + ",\"xpGained\":" + Json.Num(F(f, 5)) + ",\"moneyStart\":" + Json.Num(F(f, 6)) +
                                  ",\"herbs\":" + Json.Num(F(f, 7)) + ",\"ore\":" + Json.Num(F(f, 8)) + ",\"fish\":" + Json.Num(F(f, 9)) +
                                  ",\"chests\":" + Json.Num(F(f, 10)) + ",\"fps\":" + Json.Num(F(f, 11)) + ",\"ms\":" + Json.Num(F(f, 12)) +
                                  ",\"durLow\":" + Json.Num(F(f, 13)) + "}";
                        break;
                    case "V":
                        nearby.Add("{\"name\":" + Json.Esc(F(f, 1)) + ",\"map\":" + Json.Num(F(f, 2)) + ",\"x\":" + Json.Num(F(f, 3)) +
                                   ",\"y\":" + Json.Num(F(f, 4)) + ",\"atlas\":" + Json.Esc(F(f, 5)) + ",\"id\":" + Json.Num(F(f, 6)) + "}");
                        break;
                    case "H":
                        addonVersion = F(f, 2);
                        LastAddonVersion = addonVersion;
                        break;
                    case "F":
                        // F  kind  name  class  level  mapID  x  y  area  flags  tag  (friends and group)
                        friends.Add("{\"kind\":" + Json.Esc(F(f, 1)) + ",\"name\":" + Json.Esc(F(f, 2)) + ",\"cls\":" + Json.Esc(F(f, 3)) +
                                    ",\"level\":" + Json.Num(F(f, 4)) + ",\"map\":" + Json.Num(F(f, 5)) + ",\"x\":" + Json.Num(F(f, 6)) +
                                    ",\"y\":" + Json.Num(F(f, 7)) + ",\"area\":" + Json.Esc(F(f, 8)) + ",\"flags\":" + Json.Esc(F(f, 9)) +
                                    ",\"tag\":" + Json.Esc(F(f, 10)) + "}");
                        break;
                    case "U":
                        reps.Add("{\"name\":" + Json.Esc(F(f, 1)) + ",\"reaction\":" + Json.Num(F(f, 2)) + ",\"min\":" + Json.Num(F(f, 3)) +
                                 ",\"max\":" + Json.Num(F(f, 4)) + ",\"value\":" + Json.Num(F(f, 5)) + "}");
                        break;
                    case "O":
                        bank.Add("{\"id\":" + Json.Num(F(f, 1)) + ",\"count\":" + Json.Num(F(f, 2)) + ",\"q\":" + Json.Num(F(f, 3)) +
                                 ",\"name\":" + Json.Esc(F(f, 4)) + "}");
                        break;
                    case "C":
                        tree.Add("{\"p\":" + Json.Num(F(f, 1)) + ",\"id\":" + Json.Num(F(f, 2)) + ",\"name\":" + Json.Esc(F(f, 3)) +
                                 ",\"type\":" + Json.Num(F(f, 4)) + ",\"rect\":[" + Json.Num(F(f, 5)) + "," + Json.Num(F(f, 6)) + "," +
                                 Json.Num(F(f, 7)) + "," + Json.Num(F(f, 8)) + "]}");
                        int cid;
                        if (MapNames != null && int.TryParse(F(f, 2), out cid))
                            lock (MapNames) { if (!MapNames.ContainsKey(cid)) MapNames[cid] = F(f, 3) + "\t" + F(f, 4); }
                        break;
                    case "L":
                        StringBuilder np = new StringBuilder();
                        foreach (string pt in F(f, 6).Split(';'))
                        {
                            string[] xy = pt.Split(',');
                            if (xy.Length != 2) continue;
                            if (np.Length > 0) np.Append(',');
                            np.Append('[').Append(Json.Num(xy[0])).Append(',').Append(Json.Num(xy[1])).Append(']');
                        }
                        navJson = "{\"status\":" + Json.Esc(F(f, 1)) + ",\"yards\":" + Json.Num(F(f, 2)) + ",\"map\":" + Json.Num(F(f, 3)) +
                                  ",\"x\":" + Json.Num(F(f, 4)) + ",\"y\":" + Json.Num(F(f, 5)) + ",\"pts\":[" + np + "]}";
                        break;
                    case "A":
                        // trainers and services (from Polestar's NPC database): "-" marks the list as read
                        if (services == null) services = new List<string>();
                        if (F(f, 1) == "-") break;
                        services.Add("{\"cat\":" + Json.Esc(F(f, 1)) + ",\"x\":" + Json.Num(F(f, 2)) + ",\"y\":" + Json.Num(F(f, 3)) +
                                     ",\"name\":" + Json.Esc(F(f, 4)) + ",\"title\":" + Json.Esc(F(f, 5)) +
                                     ",\"items\":[" + NumList(F(f, 6)) + "]}");
                        break;
                    case "I":
                        // header status: hearth location, hearth ready-at (epoch, 0 = ready, "" = none), new mail, repair cost
                        statusJson = "{\"home\":" + Json.Esc(F(f, 1)) +
                                     ",\"hearthReadyAt\":" + (F(f, 2).Length > 0 ? Json.Num(F(f, 2)) : "null") +
                                     ",\"mail\":" + (F(f, 3) == "1" ? "true" : "false") +
                                     ",\"repair\":" + (F(f, 4).Length > 0 ? Json.Num(F(f, 4)) : "null") + "}";
                        break;
                    case "D":
                        // Polestar's active route: label, target (zone coords), legs "kind,cur,straight:x,y;x,y|..."
                        StringBuilder legsJ = new StringBuilder();
                        foreach (string leg in F(f, 4).Split('|'))
                        {
                            int colon = leg.IndexOf(':');
                            if (colon < 0) continue;
                            string[] head = leg.Substring(0, colon).Split(',');
                            if (head.Length < 3) continue;
                            StringBuilder lp = new StringBuilder();
                            foreach (string pt in leg.Substring(colon + 1).Split(';'))
                            {
                                string[] xy = pt.Split(',');
                                if (xy.Length != 2) continue;
                                if (lp.Length > 0) lp.Append(',');
                                lp.Append('[').Append(Json.Num(xy[0])).Append(',').Append(Json.Num(xy[1])).Append(']');
                            }
                            if (legsJ.Length > 0) legsJ.Append(',');
                            legsJ.Append("{\"kind\":").Append(Json.Esc(head[0])).Append(",\"current\":").Append(head[1] == "1" ? "true" : "false")
                                 .Append(",\"straight\":").Append(head[2] == "1" ? "true" : "false").Append(",\"pts\":[").Append(lp).Append("]}");
                        }
                        string ptx = F(f, 2), pty = F(f, 3);
                        polestarJson = "{\"label\":" + Json.Esc(F(f, 1)) +
                                       ",\"x\":" + (ptx.Length > 0 ? Json.Num(ptx) : "null") + ",\"y\":" + (pty.Length > 0 ? Json.Num(pty) : "null") +
                                       ",\"legs\":[" + legsJ + "]}";
                        break;
                    case "J":
                        StringBuilder rg = new StringBuilder();
                        foreach (string part in F(f, 6).Split('\u001f'))
                        {
                            string[] v = part.Split(new char[] { ',' }, 3);
                            if (v.Length < 2) continue;
                            if (rg.Length > 0) rg.Append(',');
                            rg.Append("{\"id\":").Append(Json.Num(v[0])).Append(",\"count\":").Append(Json.Num(v[1]))
                              .Append(",\"name\":").Append(Json.Esc(v.Length > 2 ? v[2] : "")).Append('}');
                        }
                        recipes.Add("{\"prof\":" + Json.Esc(F(f, 1)) + ",\"name\":" + Json.Esc(F(f, 2)) + ",\"diff\":" + Json.Num(F(f, 3)) +
                                    ",\"out\":" + Json.Num(F(f, 4)) + ",\"qty\":" + Json.Num(F(f, 5)) + ",\"reagents\":[" + rg + "]}");
                        break;
                    case "X":
                        error = F(f, 1);
                        break;
                }
            }
            if (bagHead != null) bags.Add(bagHead + bagItems.ToString() + "]}");
            if (!string.IsNullOrEmpty(charName))
            {
                LastCharKey = charName + "-" + charRealm;
                LastCharJson = "{\"key\":" + Json.Esc(LastCharKey) + ",\"player\":" + player +
                               ",\"bags\":[" + string.Join(",", bags.ToArray()) + "],\"bank\":[" + string.Join(",", bank.ToArray()) + "]}";
            }
            return "{\"player\":" + player + ",\"bags\":[" + string.Join(",", bags.ToArray()) +
                   "],\"gear\":[" + string.Join(",", gear.ToArray()) +
                   "],\"quests\":[" + string.Join(",", quests.ToArray()) +
                   "],\"map\":" + map + ",\"maps\":[" + string.Join(",", maps.ToArray()) +
                   "],\"pins\":[" + string.Join(",", pins.ToArray()) +
                   "],\"pinCaps\":" + (caps == null ? "null" : "[" + string.Join(",", Array.ConvertAll(caps.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries), new Converter<string, string>(Json.Esc))) + "]") +
                   ",\"areas\":[" + string.Join(",", areas.ToArray()) +
                   "],\"stats\":[" + string.Join(",", stats.ToArray()) +
                   "],\"skills\":[" + string.Join(",", skills.ToArray()) +
                   "],\"nodes\":[" + string.Join(",", nodes.ToArray()) +
                   "],\"nav\":" + navJson + ",\"polestar\":" + polestarJson + ",\"status\":" + statusJson + ",\"services\":" + (services == null ? "null" : "[" + string.Join(",", services.ToArray()) + "]") + ",\"session\":" + session +
                   ",\"nearby\":[" + string.Join(",", nearby.ToArray()) +
                   "],\"friends\":[" + string.Join(",", friends.ToArray()) +
                   "],\"reps\":[" + string.Join(",", reps.ToArray()) +
                   "],\"bank\":[" + string.Join(",", bank.ToArray()) +
                   "],\"recipes\":[" + string.Join(",", recipes.ToArray()) +
                   "],\"tree\":[" + string.Join(",", tree.ToArray()) +
                   "],\"addonVersion\":" + Json.Esc(addonVersion) +
                   ",\"addonError\":" + Json.Esc(error) + "}";
        }

        // The character part of the last parsed snapshot (bags + bank), for the all-characters inventory.
        public static string LastCharKey, LastCharJson;
        public static string LastAddonVersion = "";   // from the H record, for the log

        // uiMapID -> "name\tmapType", filled while parsing; used by the map image cache.
        public static Dictionary<int, string> MapNames = new Dictionary<int, string>();
    }

    // Item icons: itemID -> Wowhead tooltip JSON (icon name) -> zamimg JPEG, cached on disk.
    // Only item IDs leave the PC. A ".none" marker remembers misses for a day.
    // Wowhead data environments, tried in order: 16 = WoW Forever (has Forever-only items and Forever's own icons),
    // 4 = Classic, then retail. The cache is tagged with that order; an older cache is cleared once so its
    // Classic-era icons and misses are fetched again from Forever's data.
    public class IconCache
    {
        readonly string dir;
        readonly Dictionary<string, object> locks = new Dictionary<string, object>();
        static readonly System.Text.RegularExpressions.Regex IconRx =
            new System.Text.RegularExpressions.Regex("\"icon\"\\s*:\\s*\"([A-Za-z0-9_\\-]+)\"");
        public long Fetched, Failed;
        static readonly string[] Envs = new string[] { "?dataEnv=16", "?dataEnv=4", "" };
        const string CacheTag = "envs=16,4,retail";

        public IconCache(string cacheDir)
        {
            dir = cacheDir;
            Directory.CreateDirectory(dir);
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try
            {
                string tagFile = Path.Combine(dir, "cache.tag");
                if (!File.Exists(tagFile) || File.ReadAllText(tagFile).Trim() != CacheTag)
                {
                    foreach (string f in Directory.GetFiles(dir, "*.jpg")) { try { File.Delete(f); } catch { } }
                    foreach (string f in Directory.GetFiles(dir, "*.none")) { try { File.Delete(f); } catch { } }
                    File.WriteAllText(tagFile, CacheTag);
                }
            }
            catch { }
        }

        object LockFor(string id)
        {
            lock (locks)
            {
                object o;
                if (!locks.TryGetValue(id, out o)) { o = new object(); locks[id] = o; }
                return o;
            }
        }

        static string Download(string url, bool binary, out byte[] data)
        {
            data = null;
            using (WebClient wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "EdgeLink/0.2 (personal Xeneon Edge widget)";
                if (binary) { data = wc.DownloadData(url); return null; }
                wc.Encoding = Encoding.UTF8;
                return wc.DownloadString(url);
            }
        }

        public byte[] Get(string id)
        {
            int n;
            if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n <= 0) return null;
            id = n.ToString(CultureInfo.InvariantCulture);
            string jpg = Path.Combine(dir, id + ".jpg"), none = Path.Combine(dir, id + ".none");
            lock (LockFor(id))
            {
                if (File.Exists(jpg)) return File.ReadAllBytes(jpg);
                if (File.Exists(none) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(none)).TotalHours < 24) return null;
                foreach (string env in Envs)
                {
                    try
                    {
                        byte[] unused;
                        string json = Download("https://nether.wowhead.com/tooltip/item/" + id + env, false, out unused);
                        System.Text.RegularExpressions.Match m = IconRx.Match(json ?? "");
                        if (!m.Success) continue;
                        byte[] img;
                        Download("https://wow.zamimg.com/images/wow/icons/large/" + m.Groups[1].Value.ToLowerInvariant() + ".jpg", true, out img);
                        if (img == null || img.Length < 100) continue;
                        File.WriteAllBytes(jpg, img);
                        Interlocked.Increment(ref Fetched);
                        return img;
                    }
                    catch { }
                }
                Interlocked.Increment(ref Failed);
                try { File.WriteAllText(none, DateTime.UtcNow.ToString("o")); } catch { }
                return null;
            }
        }
    }

    // Map art: uiMapID -> map name (from the snapshot) -> Wowhead classic area ID -> parchment map JPEG.
    // The images keep the in-game map's aspect ratio, so map coordinates are plain percentages.
    // Continents/world aren't searchable on Wowhead, so they use fixed IDs.
    public class MapCache
    {
        readonly string dir;
        readonly object gate = new object();
        static readonly System.Text.RegularExpressions.Regex ObjRx =
            new System.Text.RegularExpressions.Regex("\\{[^{}]*\\}");
        static readonly System.Text.RegularExpressions.Regex TypeRx =
            new System.Text.RegularExpressions.Regex("\"type\"\\s*:\\s*7[,}]");
        static readonly System.Text.RegularExpressions.Regex IdRx =
            new System.Text.RegularExpressions.Regex("\"id\"\\s*:\\s*(-?\\d+)");
        static readonly System.Text.RegularExpressions.Regex NameRx =
            new System.Text.RegularExpressions.Regex("\"name\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        static readonly Dictionary<string, int> Fixed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "Azeroth", -1 }, { "Eastern Kingdoms", -3 }, { "Kalimdor", -6 }
        };

        public MapCache(string cacheDir)
        {
            dir = cacheDir;
            Directory.CreateDirectory(dir);
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        static WebClient Client()
        {
            WebClient wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "EdgeLink/0.3 (personal Xeneon Edge widget)";
            wc.Encoding = Encoding.UTF8;
            return wc;
        }

        static byte[] TryImage(int areaId)
        {
            foreach (string kind in new string[] { "original", "zoom" })
            {
                try
                {
                    using (WebClient wc = Client())
                    {
                        byte[] b = wc.DownloadData("https://wow.zamimg.com/images/wow/classic/maps/enus/" + kind + "/" +
                                                   areaId.ToString(CultureInfo.InvariantCulture) + ".jpg");
                        if (b != null && b.Length > 1000) return b;
                    }
                }
                catch { }
            }
            return null;
        }

        static List<int> SearchAreaIds(string name)
        {
            List<int> exact = new List<int>(), other = new List<int>();
            string json;
            using (WebClient wc = Client())
                json = wc.DownloadString("https://www.wowhead.com/classic/search/suggestions-template?q=" + Uri.EscapeDataString(name));
            foreach (System.Text.RegularExpressions.Match o in ObjRx.Matches(json))
            {
                if (!TypeRx.IsMatch(o.Value)) continue;
                System.Text.RegularExpressions.Match id = IdRx.Match(o.Value), nm = NameRx.Match(o.Value);
                if (!id.Success) continue;
                int v = int.Parse(id.Groups[1].Value, CultureInfo.InvariantCulture);
                if (nm.Success && string.Equals(System.Text.RegularExpressions.Regex.Unescape(nm.Groups[1].Value), name, StringComparison.OrdinalIgnoreCase)) exact.Add(v);
                else other.Add(v);
            }
            exact.AddRange(other);
            return exact;
        }

        public byte[] Get(string idText)
        {
            int uiMapId;
            if (!int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out uiMapId) || uiMapId <= 0) return null;
            string jpg = Path.Combine(dir, uiMapId + ".jpg"), none = Path.Combine(dir, uiMapId + ".none");
            lock (gate)
            {
                if (File.Exists(jpg)) return File.ReadAllBytes(jpg);
                if (File.Exists(none) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(none)).TotalHours < 24) return null;
                string entry = null;
                lock (SnapshotParser.MapNames) { SnapshotParser.MapNames.TryGetValue(uiMapId, out entry); }
                if (entry == null) return null; // name not known yet; don't negative-cache
                string name = entry.Split('\t')[0];
                byte[] img = null;
                try
                {
                    int fixedId;
                    if (Fixed.TryGetValue(name, out fixedId)) img = TryImage(fixedId);
                    else
                    {
                        int tries = 0;
                        foreach (int area in SearchAreaIds(name))
                        {
                            if (area <= 0 || ++tries > 4) continue;
                            img = TryImage(area);
                            if (img != null) break;
                        }
                    }
                }
                catch { }
                if (img != null) { File.WriteAllBytes(jpg, img); return img; }
                try { File.WriteAllText(none, name); } catch { }
                return null;
            }
        }
    }

    // Remembers each character's bags and bank (one small JSON file per character) so the widget can show
    // what your other characters are carrying.
    public class CharStore
    {
        readonly string dir;
        readonly object gate = new object();
        readonly Dictionary<string, string> last = new Dictionary<string, string>();
        long lastWriteTicks;

        public CharStore(string directory) { dir = directory; try { Directory.CreateDirectory(dir); } catch { } }

        static string FileName(string key)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in key) sb.Append(char.IsLetterOrDigit(c) || c == '-' ? c : '_');
            return sb.ToString() + ".json";
        }

        public void Save(string key, string json)
        {
            lock (gate)
            {
                string prev;
                if (last.TryGetValue(key, out prev) && prev == json) return;
                if (DateTime.UtcNow.Ticks - lastWriteTicks < 5 * 10000000L) return;   // not more than once every 5 s
                long epoch = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
                try
                {
                    File.WriteAllText(Path.Combine(dir, FileName(key)), "{\"seen\":" + epoch + ",\"char\":" + json + "}", new UTF8Encoding(false));
                    last[key] = json; lastWriteTicks = DateTime.UtcNow.Ticks;
                }
                catch { }
            }
        }

        public string ListJson()
        {
            lock (gate)
            {
                List<string> all = new List<string>();
                try { foreach (string f in Directory.GetFiles(dir, "*.json")) { try { all.Add(File.ReadAllText(f, Encoding.UTF8)); } catch { } } }
                catch { }
                return "[" + string.Join(",", all.ToArray()) + "]";
            }
        }
    }

    // Learned trails: a 256x256 grid per map of the cells the player has walked through. Used by the widget to
    // suggest a path along ground that is known to be walkable. Stored as one small bitmap file per map.
    public class TrailStore
    {
        public const int N = 256;
        readonly string dir;
        readonly object gate = new object();
        readonly Dictionary<int, byte[]> maps = new Dictionary<int, byte[]>();
        readonly HashSet<int> dirty = new HashSet<int>();
        int lastMap = -1, lastX, lastY;
        long lastSaveTicks = DateTime.UtcNow.Ticks;

        public TrailStore(string directory) { dir = directory; try { Directory.CreateDirectory(dir); } catch { } }

        byte[] Load(int map)
        {
            byte[] b;
            if (maps.TryGetValue(map, out b)) return b;
            b = new byte[N * N / 8];
            try
            {
                string f = Path.Combine(dir, map + ".bin");
                if (File.Exists(f)) { byte[] d = File.ReadAllBytes(f); if (d.Length == b.Length) b = d; }
            }
            catch { }
            maps[map] = b;
            return b;
        }

        void Mark(byte[] b, int map, int x, int y)
        {
            int i = y * N + x; byte bit = (byte)(1 << (i & 7));
            if ((b[i >> 3] & bit) == 0) { b[i >> 3] |= bit; dirty.Add(map); }
        }

        public void Add(int map, double x, double y)
        {
            if (map <= 0 || x <= 0 || y <= 0 || x >= 1 || y >= 1) return;
            int cx = (int)(x * N), cy = (int)(y * N);
            lock (gate)
            {
                if (map == lastMap && cx == lastX && cy == lastY) return;
                byte[] b = Load(map);
                // Connect to the previous sample when it is close (normal movement); a big jump is a teleport or hearth.
                if (map == lastMap && Math.Abs(cx - lastX) <= 4 && Math.Abs(cy - lastY) <= 4)
                {
                    int steps = Math.Max(Math.Abs(cx - lastX), Math.Abs(cy - lastY));
                    for (int i = 1; i <= steps; i++)
                        Mark(b, map, lastX + (cx - lastX) * i / steps, lastY + (cy - lastY) * i / steps);
                }
                else Mark(b, map, cx, cy);
                lastMap = map; lastX = cx; lastY = cy;
                if (dirty.Count > 0 && DateTime.UtcNow.Ticks - lastSaveTicks > 30 * 10000000L) SaveLocked();
            }
        }

        void SaveLocked()
        {
            foreach (int m in dirty) { try { File.WriteAllBytes(Path.Combine(dir, m + ".bin"), maps[m]); } catch { } }
            dirty.Clear();
            lastSaveTicks = DateTime.UtcNow.Ticks;
        }

        public void Save() { lock (gate) { SaveLocked(); } }

        public string Json(int map)
        {
            lock (gate)
            {
                byte[] b = Load(map);
                int count = 0;
                foreach (byte v in b) { int t = v; while (t != 0) { count += t & 1; t >>= 1; } }
                return "{\"n\":" + N + ",\"count\":" + count + ",\"cells\":\"" + Convert.ToBase64String(b) + "\"}";
            }
        }
    }

    // Facts about this PC, its displays and the WoW window, for edgelink.log and the diagnostic report.
    // Everything here is best effort: a failed lookup gives "unknown", never an exception.
    public static class SystemInfo
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int cbSize;
            public Native.RECT rcMonitor, rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }
        delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFOEX mi);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr hMon, int type, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out Native.RECT rect);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetThreadDpiAwarenessContext();
        [DllImport("user32.dll")] static extern int GetAwarenessFromDpiAwarenessContext(IntPtr ctx);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int len, out int retLen);

        // Display configuration: monitor names and whether HDR (advanced colour) is on.
        [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct PATH_SOURCE { public LUID adapterId; public uint id, modeInfoIdx, statusFlags; }
        [StructLayout(LayoutKind.Sequential)]
        struct PATH_TARGET
        {
            public LUID adapterId;
            public uint id, modeInfoIdx, outputTechnology, rotation, scaling, refreshNum, refreshDen, scanLineOrdering;
            public int targetAvailable;
            public uint statusFlags;
        }
        [StructLayout(LayoutKind.Sequential)] struct PATH_INFO { public PATH_SOURCE source; public PATH_TARGET target; public uint flags; }
        [StructLayout(LayoutKind.Sequential, Size = 64)] struct MODE_INFO { public uint infoType, id; public LUID adapterId; }
        [StructLayout(LayoutKind.Sequential)] struct INFO_HEADER { public uint type, size; public LUID adapterId; public uint id; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SOURCE_NAME { public INFO_HEADER header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string gdiName; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TARGET_NAME
        {
            public INFO_HEADER header;
            public uint flags, outputTechnology;
            public ushort edidManufactureId, edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string devicePath;
        }
        [StructLayout(LayoutKind.Sequential)] struct ADVANCED_COLOR { public INFO_HEADER header; public uint value, colorEncoding, bitsPerColorChannel; }
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PATH_INFO[] paths, ref uint numModes, [Out] MODE_INFO[] modes, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME info);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TARGET_NAME info);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR info);

        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, TOKEN_QUERY = 0x0008;
        const int TokenElevation = 20, GWL_STYLE = -16;
        const uint WS_CAPTION = 0x00C00000, WS_POPUP = 0x80000000;

        // "\\.\DISPLAY2" -> "\"Xeneon Edge\", HDR off"
        static Dictionary<string, string> DisplayNames()
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                uint np, nm;
                if (GetDisplayConfigBufferSizes(2, out np, out nm) != 0) return result;   // QDC_ONLY_ACTIVE_PATHS
                PATH_INFO[] paths = new PATH_INFO[np];
                MODE_INFO[] modes = new MODE_INFO[nm];
                if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return result;
                for (int i = 0; i < np; i++)
                {
                    SOURCE_NAME sn = new SOURCE_NAME();
                    sn.header.type = 1; sn.header.size = (uint)Marshal.SizeOf(typeof(SOURCE_NAME));
                    sn.header.adapterId = paths[i].source.adapterId; sn.header.id = paths[i].source.id;
                    if (DisplayConfigGetDeviceInfo(ref sn) != 0 || string.IsNullOrEmpty(sn.gdiName)) continue;
                    TARGET_NAME tn = new TARGET_NAME();
                    tn.header.type = 2; tn.header.size = (uint)Marshal.SizeOf(typeof(TARGET_NAME));
                    tn.header.adapterId = paths[i].target.adapterId; tn.header.id = paths[i].target.id;
                    string name = DisplayConfigGetDeviceInfo(ref tn) == 0 && !string.IsNullOrEmpty(tn.friendlyName) ? "\"" + tn.friendlyName + "\", " : "";
                    ADVANCED_COLOR ac = new ADVANCED_COLOR();
                    ac.header.type = 9; ac.header.size = (uint)Marshal.SizeOf(typeof(ADVANCED_COLOR));
                    ac.header.adapterId = paths[i].target.adapterId; ac.header.id = paths[i].target.id;
                    string hdr = "HDR unknown";
                    if (DisplayConfigGetDeviceInfo(ref ac) == 0)
                        hdr = (ac.value & 2) != 0 ? "HDR/advanced colour ON" : (ac.value & 1) != 0 ? "HDR off (supported)" : "no HDR";
                    string text = name + hdr;
                    if (result.ContainsKey(sn.gdiName)) result[sn.gdiName] += "; " + text; else result[sn.gdiName] = text;
                }
            }
            catch (Exception) { }
            return result;
        }

        static string DescribeMonitor(IntPtr hMon, Dictionary<string, string> names, out Native.RECT bounds)
        {
            bounds = new Native.RECT();
            MONITORINFOEX mi = new MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
            if (!GetMonitorInfo(hMon, ref mi)) return "unknown monitor";
            bounds = mi.rcMonitor;
            Native.RECT r = mi.rcMonitor;
            string dpi = "scale unknown";
            try
            {
                uint dx, dy;
                if (GetDpiForMonitor(hMon, 0, out dx, out dy) == 0) dpi = (dx * 100 / 96) + "% (" + dx + " dpi)";
            }
            catch (Exception) { }
            string extra;
            names.TryGetValue(mi.szDevice ?? "", out extra);
            return mi.szDevice + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top) + " at (" + r.Left + "," + r.Top + ") " + dpi +
                   ((mi.dwFlags & 1) != 0 ? " primary" : "") + (string.IsNullOrEmpty(extra) ? "" : " " + extra);
        }

        public static List<string> Monitors()
        {
            List<string> lines = new List<string>();
            try
            {
                Dictionary<string, string> names = DisplayNames();
                MonitorEnumProc cb = delegate (IntPtr h, IntPtr dc, ref Native.RECT rc, IntPtr d)
                {
                    Native.RECT b;
                    lines.Add(DescribeMonitor(h, names, out b));
                    return true;
                };
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
                GC.KeepAlive(cb);
            }
            catch (Exception ex) { lines.Add("monitor list failed: " + ex.Message); }
            return lines;
        }

        static string RegString(string key, string name)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v == null ? "" : v.ToString();
                }
            }
            catch (Exception) { return ""; }
        }

        public static string DpiAwareness()
        {
            try
            {
                switch (GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()))
                {
                    case 0: return "unaware";
                    case 1: return "system";
                    case 2: return "per-monitor";
                }
            }
            catch (Exception) { }
            return "unknown";
        }

        static string Elevation(IntPtr process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, TOKEN_QUERY, out token)) return "unknown";
            try
            {
                int elevated, len;
                return GetTokenInformation(token, TokenElevation, out elevated, 4, out len) ? (elevated != 0 ? "yes" : "no") : "unknown";
            }
            finally { CloseHandle(token); }
        }

        public static string DescribeEnvironment()
        {
            const string nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            string build = RegString(nt, "CurrentBuild"), ubr = RegString(nt, "UBR");
            int b;
            string name = int.TryParse(build, out b) && b >= 22000 ? "Windows 11" : RegString(nt, "ProductName");
            string icue = "unknown";
            try { icue = Process.GetProcessesByName("iCUE").Length > 0 ? "running" : "not running"; } catch (Exception) { }
            return "System: " + name + " " + RegString(nt, "DisplayVersion") + " (build " + build + (ubr.Length > 0 ? "." + ubr : "") + ")" +
                   ", 64-bit OS " + (Environment.Is64BitOperatingSystem ? "yes" : "no") + ", 64-bit process " + (Environment.Is64BitProcess ? "yes" : "no") +
                   ", .NET release " + RegString(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release") +
                   ", DPI awareness " + DpiAwareness() + " (" + Native.DpiResult + ")" +
                   ", EdgeLink elevated " + Elevation(GetCurrentProcess()) + ", iCUE " + icue;
        }

        public class WowWindow
        {
            public uint Pid;
            public string ExePath = "", ExeVersion = "", Title = "", Monitor = "", Mode = "", Elevated = "unknown";
            public DateTime? Started;
            public int ClientW, ClientH, ScreenX, ScreenY;
            public uint Dpi;

            public string Geometry
            {
                get { return "client " + ClientW + "x" + ClientH + " at screen (" + ScreenX + "," + ScreenY + "), " + Mode + ", window DPI " + (Dpi == 0 ? "unknown" : Dpi.ToString()) + ", on " + Monitor; }
            }

            public string Describe()
            {
                return "pid " + Pid + ", \"" + Title + "\", " + (ExePath.Length > 0 ? ExePath : "path unknown") +
                       (ExeVersion.Length > 0 ? " (build " + ExeVersion + ")" : "") +
                       ", started " + (Started.HasValue ? Started.Value.ToString("yyyy-MM-dd HH:mm:ss") : "unknown") +
                       ", elevated " + Elevated + "; " + Geometry;
            }
        }

        public static WowWindow Inspect(IntPtr hwnd)
        {
            WowWindow w = new WowWindow();
            try
            {
                GetWindowThreadProcessId(hwnd, out w.Pid);
                StringBuilder title = new StringBuilder(256);
                GetWindowText(hwnd, title, title.Capacity);
                w.Title = title.ToString();
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, w.Pid);
                if (h != IntPtr.Zero)
                {
                    try
                    {
                        StringBuilder sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref size)) w.ExePath = sb.ToString();
                        long created, exit, kernel, user;
                        if (GetProcessTimes(h, out created, out exit, out kernel, out user) && created > 0) w.Started = DateTime.FromFileTime(created);
                        w.Elevated = Elevation(h);
                    }
                    finally { CloseHandle(h); }
                }
                else w.Elevated = "unknown (process can't be opened - WoW may run as administrator)";
                if (w.ExePath.Length > 0)
                {
                    try { w.ExeVersion = FileVersionInfo.GetVersionInfo(w.ExePath).FileVersion ?? ""; } catch (Exception) { }
                }

                Native.RECT rc;
                Native.GetClientRect(hwnd, out rc);
                w.ClientW = rc.Right - rc.Left; w.ClientH = rc.Bottom - rc.Top;
                Native.POINT pt = new Native.POINT();
                Native.ClientToScreen(hwnd, ref pt);
                w.ScreenX = pt.X; w.ScreenY = pt.Y;
                try { w.Dpi = GetDpiForWindow(hwnd); } catch (Exception) { }

                Native.RECT mon;
                w.Monitor = DescribeMonitor(MonitorFromWindow(hwnd, 2), DisplayNames(), out mon);   // MONITOR_DEFAULTTONEAREST
                Native.RECT wr;
                GetWindowRect(hwnd, out wr);
                uint style = (uint)GetWindowLong(hwnd, GWL_STYLE);
                bool caption = (style & WS_CAPTION) == WS_CAPTION;
                bool coversMonitor = wr.Left <= mon.Left && wr.Top <= mon.Top && wr.Right >= mon.Right && wr.Bottom >= mon.Bottom;
                if (Native.IsIconic(hwnd)) w.Mode = "minimised";
                else if (!caption && coversMonitor) w.Mode = "fullscreen (borderless or exclusive)";
                else if (caption) w.Mode = "windowed";
                else w.Mode = "borderless window" + ((style & WS_POPUP) != 0 ? " (popup)" : "");
            }
            catch (Exception ex) { w.Mode += " [inspect failed: " + ex.Message + "]"; }
            return w;
        }

        // Every running process with one of the names, with its path: two clients at once is a common mix-up.
        public static string ListProcesses(string[] names)
        {
            List<string> parts = new List<string>();
            foreach (string name in names)
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(name); } catch (Exception) { continue; }
                foreach (Process p in ps)
                {
                    string path = "path unknown";
                    IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)p.Id);
                    if (h != IntPtr.Zero)
                    {
                        StringBuilder sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString();
                        CloseHandle(h);
                    }
                    bool window = false;
                    try { window = p.MainWindowHandle != IntPtr.Zero; } catch (Exception) { }
                    parts.Add(name + ".exe pid " + p.Id + " " + path + (window ? "" : " (no window)"));
                }
            }
            return parts.Count == 0 ? "none" : string.Join("; ", parts.ToArray());
        }

        // Full executable paths of every running process with one of the given names (best effort).
        public static List<string> RunningProcessPaths(string[] names)
        {
            List<string> paths = new List<string>();
            foreach (string name in names)
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(name); } catch (Exception) { continue; }
                foreach (Process p in ps)
                {
                    try
                    {
                        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)p.Id);
                        if (h != IntPtr.Zero)
                        {
                            StringBuilder sb = new StringBuilder(1024);
                            int size = sb.Capacity;
                            if (QueryFullProcessImageName(h, 0, sb, ref size)) paths.Add(sb.ToString());
                            CloseHandle(h);
                        }
                    }
                    catch (Exception) { }
                    finally { p.Dispose(); }
                }
            }
            return paths;
        }

        // Version line ("## Version: 1.9.1") and interface line from the addon's .toc files.
        public static string AddonVersionIn(string addonDir, out string iface)
        {
            iface = "";
            string version = "";
            try
            {
                foreach (string toc in Directory.GetFiles(addonDir, "EdgeLink*.toc"))
                {
                    foreach (string line in File.ReadAllLines(toc))
                    {
                        if (line.StartsWith("## Version:")) version = line.Substring(11).Trim();
                        else if (line.StartsWith("## Interface:")) iface += (iface.Length > 0 ? "; " : "") + Path.GetFileName(toc) + " " + line.Substring(13).Trim();
                    }
                }
            }
            catch (Exception) { }
            return version;
        }

        // Is the addon in the client folder WoW actually runs from, which version, and was it added after WoW started?
        public static string AddonCheck(string exePath, DateTime? started, string companionVersion)
        {
            if (string.IsNullOrEmpty(exePath)) return "Addon check: skipped, WoW's folder is unknown";
            string flavor = Path.GetDirectoryName(exePath);
            string dir = Path.Combine(flavor, "Interface", "AddOns", "EdgeLink");
            if (!Directory.Exists(dir))
                return "WARNING: the EdgeLink addon is not installed in the client that is running (" + flavor + "). Use Install / update WoW addon, then restart WoW.";
            string iface;
            string version = AddonVersionIn(dir, out iface);
            string s = "Addon in the running client: " + dir + ", version " + (version.Length > 0 ? version : "unknown") + ", interface " + (iface.Length > 0 ? iface : "unknown");
            string cv = companionVersion ?? "";
            if (cv.EndsWith(".0") && cv.Split('.').Length == 4) cv = cv.Substring(0, cv.Length - 2);
            if (version.Length > 0 && cv.Length > 0 && version != cv) s += ". WARNING: the companion is " + cv + "; reinstall the addon from the tray menu";
            try
            {
                DateTime created = Directory.GetCreationTime(dir);
                if (started.HasValue && created > started.Value)
                    s += ". WARNING: the addon folder was created " + created.ToString("HH:mm:ss") + ", after WoW started - WoW only finds new addons when it starts, so restart WoW";
            }
            catch (Exception) { }
            return s;
        }
    }

    // Looks at what is really on screen where the strip should be. Run when nothing decodes for a while,
    // and for the diagnostic report. Explains *why* the companion is still "waiting for the EdgeLink addon".
    public static class CaptureProbe
    {
        public class Result
        {
            public string Hint;                         // short, for the tray status; null = nothing wrong found
            public string Advice = "";                  // one sentence for the log
            public List<string> Lines = new List<string>();
            public Bitmap[] Corners = new Bitmap[4];    // raw strip captures (only when asked for)
        }

        public static readonly string[] CornerNames = { "top-left", "top-right", "bottom-left", "bottom-right" };
        const int NearTolerance = 40;                   // summed |dR|+|dG| still counted as "the strip, with changed colours"

        static int Diff(Color c) { return Math.Abs(c.R - Protocol.Magic1) + Math.Abs(c.G - Protocol.Magic2); }
        static bool Close(Color a, Color b) { return Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) <= 9; }

        public static Result Run(IntPtr hwnd, bool keepImages)
        {
            Result r = new Result();
            Native.RECT rc;
            Native.GetClientRect(hwnd, out rc);
            int cw = rc.Right - rc.Left, ch = rc.Bottom - rc.Top;
            Native.POINT o = new Native.POINT();
            Native.ClientToScreen(hwnd, ref o);
            if (cw <= 0 || ch <= 0)
            {
                r.Hint = "WoW's window has no size"; r.Advice = "WoW's window reports an empty client area (minimised?).";
                return r;
            }
            int w = Protocol.Blocks * Protocol.BlockPx, h = Protocol.BlockPx, half = Protocol.BlockPx / 2;
            string cornerUnreadable = null, cornerShifted = null, cornerOk = null;
            int shiftedBy = 0;

            for (int c = 0; c < 4; c++)
            {
                int x = (c == 1 || c == 3) ? Math.Max(0, cw - w) : 0, y = (c == 2 || c == 3) ? Math.Max(0, ch - h) : 0;
                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                try
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(o.X + x, o.Y + y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                    Color first = bmp.GetPixel(half, half);
                    int black = 0;
                    HashSet<int> colours = new HashSet<int>();
                    for (int i = 0; i < Protocol.Blocks; i++)
                    {
                        Color px = bmp.GetPixel(i * Protocol.BlockPx + half, half);
                        if (px.R < 8 && px.G < 8 && px.B < 8) black++;
                        colours.Add(px.ToArgb());
                    }
                    string err;
                    Page p = Protocol.Decode(bmp, 0, 0, out err);
                    string verdict;
                    if (p != null) { verdict = "strip OK (page " + (p.Index + 1) + "/" + p.Count + ")"; if (cornerOk == null) cornerOk = CornerNames[c]; }
                    else if (err != null) { verdict = "strip found but unreadable (" + err + ")"; if (cornerUnreadable == null) cornerUnreadable = CornerNames[c] + " (" + err + ")"; }
                    else if (Diff(first) <= NearTolerance && first.B <= 12)
                    {
                        verdict = "looks like the strip with changed colours (expected " + Protocol.Magic1 + "," + Protocol.Magic2 + ")";
                        if (cornerShifted == null) { cornerShifted = CornerNames[c]; shiftedBy = Diff(first); }
                    }
                    else if (black == Protocol.Blocks) verdict = "all black";
                    else verdict = "no strip";
                    r.Lines.Add(CornerNames[c] + " at client (" + x + "," + y + "): first block RGB(" + first.R + "," + first.G + "," + first.B + "), " +
                                colours.Count + " colours, " + black + "/" + Protocol.Blocks + " black - " + verdict);
                    if (keepImages) { r.Corners[c] = bmp; bmp = null; }
                }
                catch (Exception ex) { r.Lines.Add(CornerNames[c] + ": capture failed - " + ex.Message); }
                finally { if (bmp != null) bmp.Dispose(); }
            }

            // Whole client area: is the picture capturable at all, and is the strip anywhere else?
            long blackPx = 0, total = 0;
            int exactX = -1, exactY = -1, nearX = -1, nearY = -1, nearDiff = int.MaxValue;
            bool scanned = false;
            if ((long)cw * ch <= 40000000L)
            {
                try
                {
                    using (Bitmap full = new Bitmap(cw, ch, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(full))
                            g.CopyFromScreen(o.X, o.Y, 0, 0, new Size(cw, ch), CopyPixelOperation.SourceCopy);
                        BitmapData bd = full.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            int[] row = new int[cw], below = new int[cw];
                            for (int yy = 0; yy + 3 < ch; yy++)
                            {
                                Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)yy * bd.Stride), row, 0, cw);
                                bool belowLoaded = false;
                                for (int xx = 0; xx < cw; xx++)
                                {
                                    Color px = Color.FromArgb(row[xx]);
                                    total++;
                                    if (px.R < 8 && px.G < 8 && px.B < 8) blackPx++;
                                    int d = Diff(px);
                                    if (d > NearTolerance || px.B > 12 || xx + 3 >= cw) continue;
                                    // A real block is a 4x4 square of one colour: check the right and lower edges.
                                    if (!Close(px, Color.FromArgb(row[xx + 3]))) continue;
                                    if (!belowLoaded) { Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)(yy + 3) * bd.Stride), below, 0, cw); belowLoaded = true; }
                                    if (!Close(px, Color.FromArgb(below[xx]))) continue;
                                    if (d == 0 && (px.B == 1 || px.B == 2)) { if (exactX < 0) { exactX = xx; exactY = yy; } }
                                    else if (d < nearDiff)
                                    {
                                        // Colour changes don't move the strip, so a look-alike only counts near where block 1 should be
                                        // (reddish 4x4 squares elsewhere are just the game).
                                        bool nearCorner = (xx <= 16 || Math.Abs(xx - (cw - w)) <= 16) && (yy <= 16 || Math.Abs(yy - (ch - h)) <= 16);
                                        if (nearCorner) { nearDiff = d; nearX = xx; nearY = yy; }
                                    }
                                }
                            }
                            scanned = true;
                        }
                        finally { full.UnlockBits(bd); }
                    }
                }
                catch (Exception ex) { r.Lines.Add("whole-window scan failed - " + ex.Message); }
            }
            if (scanned)
            {
                r.Lines.Add("whole window: " + (total == 0 ? 0 : blackPx * 100 / total) + "% black, strip start " +
                            (exactX >= 0 ? "found at client (" + exactX + "," + exactY + ")" : "not found") +
                            (nearX >= 0 ? ", closest look-alike at (" + nearX + "," + nearY + ") off by " + nearDiff : ""));
            }

            // Most specific explanation first.
            if (cornerOk != null) { r.Advice = "The strip reads fine in the " + cornerOk + " corner right now."; return r; }
            if (scanned && total > 0 && blackPx * 100 / total >= 98)
            {
                r.Hint = "WoW's picture can't be captured";
                r.Advice = "Everything EdgeLink captures from WoW's window is black: WoW is probably in exclusive fullscreen or its picture is protected. Set WoW's Display Mode to Windowed (Fullscreen).";
            }
            else if (cornerUnreadable != null)
            {
                r.Hint = "strip unreadable";
                r.Advice = "The strip is in the " + cornerUnreadable + " corner but its data doesn't check out: something changes its colours slightly or draws over part of it (colour filters, HDR, overlays, resolution scaling).";
            }
            else if (cornerShifted != null || (nearX >= 0 && exactX < 0))
            {
                r.Hint = "strip colours changed (WoW gamma?)";
                r.Advice = "Something on screen looks like the strip but its colours are off by " + (cornerShifted != null ? shiftedBy : nearDiff) +
                           ". Something changes the game's picture before it reaches the screen. Most often WoW's own Brightness, Contrast or Gamma is not at its default: type /edgelink picture in game (/edgelink picture reset fixes it). Otherwise an in-game filter or injector: NVIDIA Freestyle / Game Filters (Alt+F3), AMD Radeon filters or ReShade. Windows display settings (HDR, Auto HDR, night light) don't affect EdgeLink.";
            }
            else if (exactX >= 0)
            {
                r.Hint = "strip not in a corner";
                r.Advice = "The strip is on screen at client (" + exactX + "," + exactY + ") of a " + cw + "x" + ch + " window, not in a corner where EdgeLink reads it. Report this (scaling or position bug).";
            }
            else
            {
                r.Hint = "no strip on screen";
                r.Advice = "No strip is visible in WoW's window. In game, type /edgelink to check the addon is on, and make sure no other window covers WoW." +
                           (scanned ? "" : " (The window is too large for the whole-window scan.)");
            }
            return r;
        }
    }

    public class Bridge
    {
        // Version of the program hosting the bridge (EdgeLink.exe sets it; empty for the PowerShell fallback)
        public string AppVersion = "";
        // Updates (EdgeLink.exe only): GET /update -> state JSON; /update/check and /update/install need the command header
        public Func<string> UpdateJson;
        public Func<string, string, string> UpdateAction;   // (action, version) -> JSON
        public string[] ProcessNames = new string[] { "Wow" };
        public int Port = 8787;
        public int IntervalMs = 33;
        public string WidgetDir;
        public bool Verbose;
        public Action<string> Log = delegate { };
        public IconCache Icons;
        public MapCache Maps;

        volatile string snapshotJson = "null";
        volatile bool wowFound;
        long lastSnapshotTicks, framesRead, pagesOk, pagesBad, snapshots;
        string lastError = "";

        // Status for the tray app
        public bool WowFound { get { return wowFound; } }
        public double SnapshotAgeSeconds { get { return lastSnapshotTicks == 0 ? -1 : (DateTime.UtcNow.Ticks - lastSnapshotTicks) / 10000000.0; } }
        public long PagesOk { get { return Interlocked.Read(ref pagesOk); } }
        public long PagesBad { get { return Interlocked.Read(ref pagesBad); } }
        public string LastError { get { return lastError; } }
        int snapshotId = -1;
        Assembler assembler = new Assembler();
        // Optional TLS certificate (with private key). When set, the same port also answers https.
        public X509Certificate2 Certificate;
        public bool HttpsEnabled { get { return Certificate != null; } }
        long requestsHttp, requestsHttps, tlsFailures;
        string lastTlsError = "";

        List<TcpListener> listeners = new List<TcpListener>();
        Thread captureThread;
        volatile bool running;

        // SslProtocols.None (= let Windows choose) needs .NET 4.7+ behavior; fall back to explicit TLS 1.2/1.3 if refused.
        void AuthenticateServer(SslStream ssl)
        {
            try { ssl.AuthenticateAsServer(Certificate, false, SslProtocols.None, false); }
            catch (ArgumentException) { ssl.AuthenticateAsServer(Certificate, false, (SslProtocols)(3072 | 12288), false); }
        }

        public void Start()
        {
            Native.MakeDpiAware();
            running = true;
            // Loopback only: never reachable from the network.
            listeners.Add(new TcpListener(IPAddress.Loopback, Port));
            if (Socket.OSSupportsIPv6) listeners.Add(new TcpListener(IPAddress.IPv6Loopback, Port));
            foreach (TcpListener l in listeners)
            {
                l.Start();
                TcpListener captured = l;
                Thread t = new Thread(delegate() { AcceptLoop(captured); });
                t.IsBackground = true; t.Start();
            }
            captureThread = new Thread(CaptureLoop); captureThread.IsBackground = true; captureThread.Start();
        }

        public void Stop()
        {
            running = false;
            foreach (TcpListener l in listeners) { try { l.Stop(); } catch { } }
            if (Trails != null) Trails.Save();
        }

        // Widget taps -> WoW (off unless the user enables it in the tray). See addon RunCommand for the digit format.
        public TrailStore Trails;
        public CharStore Chars;
        public volatile bool AllowInput;
        readonly object inputLock = new object();

        public string SendCommand(string digits)
        {
            if (!AllowInput) return "{\"ok\":false,\"error\":\"Control is off. Right-click the EdgeLink tray icon and enable 'Let widget taps control WoW'.\"}";
            if (string.IsNullOrEmpty(digits) || digits.Length > 16) return "{\"ok\":false,\"error\":\"bad command\"}";
            foreach (char c in digits) if (c < '0' || c > '9') return "{\"ok\":false,\"error\":\"bad command\"}";
            if (!Monitor.TryEnter(inputLock)) return "{\"ok\":false,\"error\":\"busy\"}";
            try
            {
                IntPtr wow = FindWow();
                if (wow == IntPtr.Zero) return "{\"ok\":false,\"error\":\"WoW is not running\"}";
                if (Native.GetForegroundWindow() != wow)
                {
                    // A tap on the Edge can take focus; hand it back to WoW (the Alt tap lets a background app do that).
                    Native.Key(Native.VK_MENU, true); Native.Key(Native.VK_MENU, false);
                    Native.SetForegroundWindow(wow);
                    for (int i = 0; i < 20 && Native.GetForegroundWindow() != wow; i++) Thread.Sleep(10);
                    if (Native.GetForegroundWindow() != wow) return "{\"ok\":false,\"error\":\"Could not bring WoW to the front\"}";
                    Thread.Sleep(60);
                }
                Native.Key(Native.VK_CONTROL, true); Native.Key(Native.VK_SHIFT, true);
                try
                {
                    Tap((byte)(Native.VK_F1 + 10));                                  // F11 = begin
                    foreach (char c in digits) Tap((byte)(Native.VK_F1 + (c - '0')));  // F1..F10 = 0..9
                    Tap((byte)(Native.VK_F1 + 11));                                  // F12 = end
                }
                finally { Native.Key(Native.VK_SHIFT, false); Native.Key(Native.VK_CONTROL, false); }
                return "{\"ok\":true}";
            }
            finally { Monitor.Exit(inputLock); }
        }

        static void Tap(byte vk)
        {
            Native.Key(vk, true); Thread.Sleep(12);
            Native.Key(vk, false); Thread.Sleep(12);
        }

        // DNS rebinding guard: a browser only sends one of these Host values when it really means this computer.
        // (A rebound attacker domain arrives with its own name in Host, and same-origin GETs carry no Origin.)
        internal static bool AllowedHost(string host, int port)
        {
            if (string.IsNullOrEmpty(host)) return false;
            host = host.Trim().ToLowerInvariant();
            string name = host, p = null;
            if (host.StartsWith("["))
            {
                int close = host.IndexOf(']');
                if (close < 0) return false;
                name = host.Substring(0, close + 1);
                if (close + 1 < host.Length) { if (host[close + 1] != ':') return false; p = host.Substring(close + 2); }
            }
            else
            {
                int c = host.IndexOf(':');
                if (c >= 0) { name = host.Substring(0, c); p = host.Substring(c + 1); }
            }
            if (name != "localhost" && name != "127.0.0.1" && name != "[::1]") return false;
            int n;
            return p == null ? false : int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out n) && n == port;
        }

        // Each distinct Origin is logged once, so the value iCUE really sends can be read from edgelink.log
        readonly HashSet<string> originsSeen = new HashSet<string>();
        void NoteOrigin(string origin, string path)
        {
            string key = origin ?? "(none)";
            lock (originsSeen) { if (originsSeen.Count > 50 || !originsSeen.Add(key)) return; }
            Log("Bridge: first request from Origin " + key + " (" + path + ")" + (TrustedOrigin(origin) ? "" : " - not trusted"));
        }

        // Only the widget may send commands: the companion's own pages, or iCUE (which loads widgets from a non-web origin).
        // TODO(security): "null" is also what a sandboxed iframe on any website sends. Once edgelink.log shows the Origin
        // iCUE uses, trust only that. Until then installs are approved in a native dialog and /cmd stays opt-in.
        static bool TrustedOrigin(string origin)
        {
            if (origin == null || origin == "null") return true;
            Uri u;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out u)) return false;
            if (u.Scheme != "http" && u.Scheme != "https") return true;
            return u.Host == "localhost" || u.Host == "127.0.0.1" || u.Host == "[::1]";
        }

        IntPtr FindWow()
        {
            foreach (string name in ProcessNames)
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try { if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle; } catch { }
                }
            }
            return IntPtr.Zero;
        }

        // Latest live position from a v2 page header.
        volatile string posJson = "null";
        long lastPosTicks;

        static string B(int v) { return v != 0 ? "true" : "false"; }

        public void Feed(Page p)
        {
            Interlocked.Increment(ref pagesOk);
            if (p.HasPos)
            {
                posJson = "{\"mapId\":" + p.MapId +
                          ",\"x\":" + p.X.ToString("0.#####", CultureInfo.InvariantCulture) +
                          ",\"y\":" + p.Y.ToString("0.#####", CultureInfo.InvariantCulture) +
                          ",\"facing\":" + (p.Facing == 255 ? "null" : (p.Facing / 255.0 * 2 * Math.PI).ToString("0.###", CultureInfo.InvariantCulture)) +
                          ",\"valid\":" + ((p.Flags & 1) != 0 ? "true" : "false") +
                          ",\"combat\":" + ((p.Flags & 2) != 0 ? "true" : "false") +
                          ",\"taxi\":" + ((p.Flags & 4) != 0 ? "true" : "false") +
                          ",\"windows\":{\"vendor\":" + B(p.Flags & 8) + ",\"bank\":" + B(p.Flags & 16) + ",\"profession\":" + B(p.Flags & 32) +
                          ",\"mail\":" + B(p.Flags & 64) + ",\"flightMap\":" + B(p.Flags & 128) + "}}";
                lastPosTicks = DateTime.UtcNow.Ticks;
                // Learn where the player walks (not in combat: position is frozen; not on a flight path)
                if (Trails != null && (p.Flags & 7) == 1) Trails.Add(p.MapId, p.X, p.Y);
            }
            string text = assembler.Add(p);
            if (text == null) return;
            snapshotJson = SnapshotParser.ToJson(text);
            if (Chars != null && SnapshotParser.LastCharKey != null) Chars.Save(SnapshotParser.LastCharKey, SnapshotParser.LastCharJson);
            snapshotId = p.SnapshotId;
            Interlocked.Increment(ref snapshots);
            lastSnapshotTicks = DateTime.UtcNow.Ticks;
            if (Verbose) Console.WriteLine("snapshot " + p.SnapshotId + " (" + p.Count + " pages, " + text.Length + " chars)");
        }

        public void FeedError(string err)
        {
            Interlocked.Increment(ref pagesBad);
            lastError = err;
        }

        // 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right
        volatile int corner;
        int misses;
        static readonly string[] CornerNames = CaptureProbe.CornerNames;

        // ---- Diagnostics (edgelink.log). Everything is logged on a change of state or at most once a minute,
        // so a PC that never sees the strip writes a few lines an hour, not thousands.
        volatile string captureHint;
        public string CaptureHint { get { return captureHint; } }   // short reason shown in the tray, null when nothing is known
        IntPtr loggedHwnd;
        string loggedGeometry = "";
        bool loggedIconic, streamLive;
        int lastLoggedCorner = -1, probesRun, probesUnchanged, geometryCounter;
        DateTime wowSeenUtc, lastGoodPageUtc, nextProbeUtc, nextErrorLogUtc;
        string lastProbeText = "";
        long minuteOk;
        readonly Dictionary<string, int> minuteErrors = new Dictionary<string, int>();
        readonly HashSet<string> loggedExceptions = new HashSet<string>();

        void OnWowWindow(IntPtr hwnd)
        {
            DateTime now = DateTime.UtcNow;
            if (hwnd == IntPtr.Zero)
            {
                Log("WoW window gone (WoW closed or restarting)");
                captureHint = null;
            }
            else
            {
                SystemInfo.WowWindow info = SystemInfo.Inspect(hwnd);
                Log("WoW window found: " + info.Describe());
                Log(SystemInfo.AddonCheck(info.ExePath, info.Started, AppVersion));
                string all = SystemInfo.ListProcesses(ProcessNames);
                if (all.Contains(";")) Log("Several WoW processes are running (EdgeLink reads the first with a window): " + all);
                loggedGeometry = info.Geometry;
                loggedIconic = Native.IsIconic(hwnd);
                captureHint = null;
            }
            loggedHwnd = hwnd;
            lastLoggedCorner = -1;
            streamLive = false;
            probesRun = 0;
            probesUnchanged = 0;
            lastProbeText = "";
            wowSeenUtc = now;
            nextProbeUtc = now.AddSeconds(8);
        }

        // Called about once a second from the capture loop.
        void CheckWindowChanges(IntPtr hwnd)
        {
            bool iconic = Native.IsIconic(hwnd);
            if (iconic != loggedIconic)
            {
                loggedIconic = iconic;
                Log(iconic ? "WoW minimised (no capture while minimised)" : "WoW restored");
                if (iconic) return;
            }
            if (iconic) return;
            SystemInfo.WowWindow info = SystemInfo.Inspect(hwnd);
            if (info.Geometry != loggedGeometry)
            {
                loggedGeometry = info.Geometry;
                Log("WoW window changed: " + info.Geometry);
            }
        }

        void OnGoodPage(Page p)
        {
            lastGoodPageUtc = DateTime.UtcNow;
            minuteOk++;
            if (corner != lastLoggedCorner)
            {
                lastLoggedCorner = corner;
                Log("Strip found in the " + CornerNames[corner] + " corner (protocol " + (p.HasPos ? "2" : "1") + ")" +
                    (probesRun > 0 ? " after " + (int)(lastGoodPageUtc - wowSeenUtc).TotalSeconds + " s" : ""));
            }
            captureHint = null;
        }

        void PeriodicDiagnostics(IntPtr hwnd)
        {
            DateTime now = DateTime.UtcNow;

            // Snapshot stream on/off
            double age = SnapshotAgeSeconds;
            bool live = age >= 0 && age < 10;
            if (live != streamLive)
            {
                streamLive = live;
                if (live) Log("Receiving data from the addon (addon version " + (SnapshotParser.LastAddonVersion.Length > 0 ? SnapshotParser.LastAddonVersion : "unknown") +
                              ", " + Interlocked.Read(ref snapshots) + " snapshot(s) so far)");
                else Log("No complete snapshot from the addon for 10 s (pages read in the last second: " + ((now - lastGoodPageUtc).TotalSeconds < 1 ? "yes" : "no") + ")");
            }

            // Read errors, summed per minute
            if (now >= nextErrorLogUtc)
            {
                nextErrorLogUtc = now.AddSeconds(60);
                if (minuteErrors.Count > 0)
                {
                    List<string> parts = new List<string>();
                    foreach (KeyValuePair<string, int> kv in minuteErrors) parts.Add(kv.Key + " x" + kv.Value);
                    Log("Strip read errors in the last minute: " + string.Join(", ", parts.ToArray()) + " (good pages " + minuteOk + ", corner " + CornerNames[corner] + ")");
                    minuteErrors.Clear();
                }
                minuteOk = 0;
            }

            // Nothing readable for a while: look at the screen and say why (8 s after WoW appears, then every minute, then every 5 minutes)
            if (now >= nextProbeUtc && (now - lastGoodPageUtc).TotalSeconds > 5 && !Native.IsIconic(hwnd))
            {
                probesRun++;
                CaptureProbe.Result r = CaptureProbe.Run(hwnd, false);
                // A fading or half-drawn strip (loading screen, UI fade, /reload) looks "off" for a moment:
                // only report changed colours or bad data if it is still like that half a second and a second later.
                for (int i = 0; i < 2 && (r.Hint == "strip unreadable" || (r.Hint != null && r.Hint.StartsWith("strip colours"))); i++)
                {
                    Thread.Sleep(500);
                    CaptureProbe.Result again = CaptureProbe.Run(hwnd, false);
                    if (again.Hint != r.Hint) { r = again; break; }
                }
                captureHint = r.Hint;
                string text = r.Advice + " | " + string.Join(" | ", r.Lines.ToArray());
                string withoutNumbers = System.Text.RegularExpressions.Regex.Replace(text, @"\d+", "#");
                if (withoutNumbers != lastProbeText)
                {
                    lastProbeText = withoutNumbers;
                    probesUnchanged = 0;
                    if (r.Hint == null) Log("Capture check: " + r.Advice);
                    else
                    {
                        // Count from when WoW appeared, not from a page read in an earlier WoW session
                        bool readThisSession = lastGoodPageUtc > wowSeenUtc;
                        int secs = (int)(now - (readThisSession ? lastGoodPageUtc : wowSeenUtc)).TotalSeconds;
                        Log("Capture check: " + (readThisSession ? "no strip read for " + secs + " s" : "no strip read since WoW appeared " + secs + " s ago") + ". " + r.Advice);
                    }
                    foreach (string line in r.Lines) Log("   " + line);
                }
                else
                {
                    probesUnchanged++;
                    if (probesUnchanged <= 3) Log("Capture check: unchanged (" + (r.Hint ?? "ok") + ")" + (probesUnchanged == 3 ? " - checking every 30 minutes until something changes" : ""));
                }
                // 8 s after WoW appears, then every minute, then every 5 minutes; every 30 minutes once nothing changes
                nextProbeUtc = now.AddSeconds(probesRun < 3 ? 60 : probesUnchanged >= 3 ? 1800 : 300);
            }
        }

        void CaptureLoop()
        {
            int w = Protocol.Blocks * Protocol.BlockPx, h = Protocol.BlockPx;
            IntPtr hwnd = IntPtr.Zero;
            int searchCounter = 0;
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                while (running)
                {
                    try
                    {
                        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd))
                        {
                            hwnd = IntPtr.Zero;
                            if (searchCounter-- <= 0) { hwnd = FindWow(); searchCounter = 30; }
                        }
                        wowFound = hwnd != IntPtr.Zero;
                        if (hwnd != loggedHwnd) OnWowWindow(hwnd);
                        if (!wowFound) { Thread.Sleep(250); continue; }
                        if (++geometryCounter >= 30) { geometryCounter = 0; CheckWindowChanges(hwnd); }
                        if (Native.IsIconic(hwnd)) { Thread.Sleep(250); continue; }
                        // The strip can sit in any corner (/edgelink corner in game): look in the last good one,
                        // and after ~1 s without a strip there, try the next corner.
                        Native.RECT rc;
                        Native.GetClientRect(hwnd, out rc);
                        int cw = rc.Right - rc.Left, ch = rc.Bottom - rc.Top;
                        Native.POINT pt = new Native.POINT();
                        pt.X = (corner == 1 || corner == 3) ? Math.Max(0, cw - w) : 0;
                        pt.Y = (corner == 2 || corner == 3) ? Math.Max(0, ch - h) : 0;
                        Native.ClientToScreen(hwnd, ref pt);
                        g.CopyFromScreen(pt.X, pt.Y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                        Interlocked.Increment(ref framesRead);
                        string err;
                        Page p = Protocol.Decode(bmp, 0, 0, out err);
                        if (p != null) { Feed(p); OnGoodPage(p); misses = 0; }
                        else if (err != null)
                        {
                            FeedError(err);
                            int n;
                            minuteErrors.TryGetValue(err, out n);
                            minuteErrors[err] = n + 1;
                        }
                        else if (++misses >= 30) { misses = 0; corner = (corner + 1) % 4; }
                        PeriodicDiagnostics(hwnd);
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                        bool first;
                        lock (loggedExceptions) first = loggedExceptions.Count < 20 && loggedExceptions.Add(ex.GetType().Name + ": " + ex.Message);
                        System.ComponentModel.Win32Exception wex = ex as System.ComponentModel.Win32Exception;
                        if (first) Log(wex != null && wex.NativeErrorCode == 6
                            ? "Screen capture refused by Windows (\"The handle is invalid\"): the screen was locked, a UAC prompt was showing, or WoW was closing. Harmless; EdgeLink keeps retrying. Logged once."
                            : "Capture error (logged once): " + ex);
                        Thread.Sleep(500);
                    }
                    Thread.Sleep(IntervalMs);
                }
            }
        }

        // Plain-text section for the tray's diagnostic report. Saves the four corner captures as PNGs in imageDir (when given).
        public string DiagnosticText(string imageDir)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Settings: ProcessNames=" + string.Join(",", ProcessNames) + ", IntervalMs=" + IntervalMs + ", Port=" + Port + ", HTTPS " + (HttpsEnabled ? "on" : "off"));
            sb.AppendLine("Stats: frames " + Interlocked.Read(ref framesRead) + ", pages ok " + PagesOk + ", pages bad " + PagesBad + ", snapshots " + Interlocked.Read(ref snapshots) +
                          ", last error '" + lastError + "', corner " + CornerNames[corner] + ", snapshot age " + SnapshotAgeSeconds.ToString("0.0", CultureInfo.InvariantCulture) +
                          " s, addon version " + (SnapshotParser.LastAddonVersion.Length > 0 ? SnapshotParser.LastAddonVersion : "not seen") +
                          ", requests http " + requestsHttp + " / https " + requestsHttps + ", TLS failures " + tlsFailures + (lastTlsError.Length > 0 ? " (" + lastTlsError + ")" : ""));
            sb.AppendLine("WoW processes: " + SystemInfo.ListProcesses(ProcessNames));
            IntPtr hwnd = FindWow();
            if (hwnd == IntPtr.Zero) { sb.AppendLine("WoW window: not found"); return sb.ToString(); }
            SystemInfo.WowWindow info = SystemInfo.Inspect(hwnd);
            sb.AppendLine("WoW window: " + info.Describe());
            sb.AppendLine(SystemInfo.AddonCheck(info.ExePath, info.Started, AppVersion));
            if (Native.IsIconic(hwnd)) { sb.AppendLine("WoW is minimised: restore it and save the report again to include the capture check."); return sb.ToString(); }
            CaptureProbe.Result r = CaptureProbe.Run(hwnd, imageDir != null);
            sb.AppendLine("Capture check: " + (r.Advice.Length > 0 ? r.Advice : "nothing wrong found"));
            foreach (string line in r.Lines) sb.AppendLine("   " + line);
            for (int c = 0; c < 4; c++)
            {
                if (r.Corners[c] == null) continue;
                try { if (imageDir != null) r.Corners[c].Save(Path.Combine(imageDir, "strip-" + CornerNames[c] + ".png"), ImageFormat.Png); }
                catch (Exception ex) { sb.AppendLine("   could not save the " + CornerNames[c] + " image: " + ex.Message); }
                finally { r.Corners[c].Dispose(); }
            }
            return sb.ToString();
        }

        string StateJson()
        {
            double age = lastSnapshotTicks == 0 ? -1 : (DateTime.UtcNow.Ticks - lastSnapshotTicks) / 10000000.0;
            return "{\"ok\":true,\"companionVersion\":" + Json.Esc(AppVersion) + ",\"wowFound\":" + (wowFound ? "true" : "false") + ",\"inputAllowed\":" + (AllowInput ? "true" : "false") +
                   ",\"snapshotAgeSec\":" + age.ToString("0.0", CultureInfo.InvariantCulture) +
                   ",\"snapshotId\":" + snapshotId +
                   ",\"stats\":{\"frames\":" + framesRead + ",\"pagesOk\":" + pagesOk + ",\"pagesBad\":" + pagesBad +
                   ",\"snapshots\":" + snapshots + ",\"stripCorner\":" + Json.Esc(CornerNames[corner]) + ",\"captureHint\":" + Json.Esc(captureHint ?? "") + ",\"lastError\":" + Json.Esc(lastError) +
                   ",\"https\":" + (HttpsEnabled ? "true" : "false") + ",\"requestsHttp\":" + requestsHttp +
                   ",\"requestsHttps\":" + requestsHttps + ",\"tlsFailures\":" + tlsFailures +
                   ",\"lastTlsError\":" + Json.Esc(lastTlsError) + "}" +
                   ",\"pos\":" + posJson +
                   ",\"posAgeSec\":" + (lastPosTicks == 0 ? "-1" : ((DateTime.UtcNow.Ticks - lastPosTicks) / 10000000.0).ToString("0.0", CultureInfo.InvariantCulture)) +
                   ",\"data\":" + snapshotJson + "}";
        }

        static string ContentType(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".html": return "text/html; charset=utf-8";
                case ".js": case ".mjs": return "application/javascript; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".json": return "application/json; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".png": return "image/png";
                default: return "application/octet-stream";
            }
        }

        void AcceptLoop(TcpListener l)
        {
            while (running)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); } catch { break; }
                ThreadPool.QueueUserWorkItem(delegate(object o) { HandleClient((TcpClient)o); }, c);
            }
        }

        // One request per connection. A first byte of 0x16 is a TLS ClientHello -> https.
        void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000; client.SendTimeout = 5000;
                    Socket s = client.Client;
                    byte[] peek = new byte[1];
                    if (s.Receive(peek, 0, 1, SocketFlags.Peek) < 1) return;
                    Stream stream = client.GetStream();
                    bool tls = peek[0] == 0x16;
                    if (tls)
                    {
                        if (Certificate == null) { Interlocked.Increment(ref tlsFailures); lastTlsError = "https request but no certificate installed (run Install-EdgeLinkCert.ps1)"; return; }
                        SslStream ssl = new SslStream(stream, false);
                        try { AuthenticateServer(ssl); }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref tlsFailures);
                            lastTlsError = ex.InnerException != null ? ex.Message + " / " + ex.InnerException.Message : ex.Message;
                            return;
                        }
                        stream = ssl;
                        Interlocked.Increment(ref requestsHttps);
                    }
                    else Interlocked.Increment(ref requestsHttp);
                    using (stream) { Serve(stream); }
                }
                catch { }
            }
        }

        static string Header(string head, string name)
        {
            foreach (string line in head.Split(new string[] { "\r\n" }, StringSplitOptions.None))
            {
                int c = line.IndexOf(':');
                if (c > 0 && string.Equals(line.Substring(0, c).Trim(), name, StringComparison.OrdinalIgnoreCase)) return line.Substring(c + 1).Trim();
            }
            return null;
        }

        static string QueryValue(string query, string key)
        {
            foreach (string part in query.Split('&'))
            {
                int e = part.IndexOf('=');
                if (e > 0 && part.Substring(0, e) == key) { try { return Uri.UnescapeDataString(part.Substring(e + 1)); } catch { return null; } }
            }
            return null;
        }

        static string ReadHead(Stream s)
        {
            StringBuilder sb = new StringBuilder();
            int b;
            while (sb.Length < 16384 && (b = s.ReadByte()) >= 0)
            {
                sb.Append((char)b);
                int n = sb.Length;
                if (n >= 4 && sb[n - 4] == '\r' && sb[n - 3] == '\n' && sb[n - 2] == '\r' && sb[n - 1] == '\n') break;
            }
            return sb.ToString();
        }

        void Serve(Stream stream)
        {
            string head = ReadHead(stream);
            int sp1 = head.IndexOf(' '), sp2 = sp1 < 0 ? -1 : head.IndexOf(' ', sp1 + 1);
            if (sp2 < 0) return;
            string method = head.Substring(0, sp1);
            string target = head.Substring(sp1 + 1, sp2 - sp1 - 1);
            string query = "";
            int q = target.IndexOf('?'); if (q >= 0) { query = target.Substring(q + 1); target = target.Substring(0, q); }
            string origin = Header(head, "Origin");
            bool cmdHeader = Header(head, "X-EdgeLink-Cmd") != null;
            string path;
            try { path = Uri.UnescapeDataString(target); } catch { path = "/"; }
            NoteOrigin(origin, path);
            bool trusted = TrustedOrigin(origin);

            byte[] body; int status = 200; string type = "application/json; charset=utf-8";
            string extraHeaders = "";
            if (!AllowedHost(Header(head, "Host"), Port))
            {
                status = 421; body = Encoding.UTF8.GetBytes("{\"error\":\"wrong host\"}");
            }
            else if (method == "OPTIONS")
            {
                body = new byte[0]; status = 204;
                if ((path == "/cmd" || path.StartsWith("/update/")) && TrustedOrigin(origin)) extraHeaders = "Access-Control-Allow-Headers: X-EdgeLink-Cmd\r\n";
            }
            else if (path == "/update/check" || path == "/update/install")
            {
                if (!cmdHeader || !TrustedOrigin(origin)) { status = 403; body = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"forbidden\"}"); }
                else if (UpdateAction == null) body = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Updates need the EdgeLink app (not the PowerShell companion).\"}");
                else body = Encoding.UTF8.GetBytes(UpdateAction(path.Substring(8), QueryValue(query, "v")));
            }
            else if (path == "/update")
            {
                body = Encoding.UTF8.GetBytes(UpdateJson != null ? UpdateJson() : "{\"status\":\"unsupported\"}");
            }
            else if (path == "/cmd")
            {
                // The custom header forces a CORS preflight, which only trusted origins pass; plain links/images can't add it.
                if (!cmdHeader || !TrustedOrigin(origin)) { status = 403; body = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"forbidden\"}"); }
                else body = Encoding.UTF8.GetBytes(SendCommand(QueryValue(query, "d")));
            }
            else if (method != "GET" && method != "HEAD") { status = 405; body = Encoding.UTF8.GetBytes("{\"error\":\"method\"}"); }
            else if (path == "/state" || path == "/health")
            {
                body = Encoding.UTF8.GetBytes(StateJson());
            }
            else if (path == "/chars") body = Encoding.UTF8.GetBytes(Chars != null ? Chars.ListJson() : "[]");
            else if (path.StartsWith("/trail/"))
            {
                int tm;
                if (Trails != null && int.TryParse(path.Substring(7), out tm)) body = Encoding.UTF8.GetBytes(Trails.Json(tm));
                else body = Encoding.UTF8.GetBytes("{\"n\":0,\"count\":0,\"cells\":\"\"}");
            }
            else if (path.StartsWith("/mapimg/"))
            {
                byte[] img = Maps == null ? null : Maps.Get(path.Substring(8));
                if (img != null) { body = img; type = "image/jpeg"; }
                else { status = 404; body = Encoding.UTF8.GetBytes("{\"error\":\"no map art\"}"); }
            }
            else if (path.StartsWith("/icon/"))
            {
                byte[] img = Icons == null ? null : Icons.Get(path.Substring(6));
                if (img != null) { body = img; type = "image/jpeg"; }
                else { status = 404; body = Encoding.UTF8.GetBytes("{\"error\":\"no icon\"}"); }
            }
            else
            {
                string rel = path == "/" ? "index.html" : path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                string full = null;
                try { full = WidgetDir == null ? null : Path.GetFullPath(Path.Combine(WidgetDir, rel)); } catch { }
                string rootDir = WidgetDir == null ? null : Path.GetFullPath(WidgetDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full != null && full.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                {
                    body = File.ReadAllBytes(full); type = ContentType(full);
                }
                else
                {
                    status = 404; body = Encoding.UTF8.GetBytes("{\"error\":\"not found\"}");
                }
            }
            string reason = status == 200 ? "OK" : status == 204 ? "No Content" : status == 404 ? "Not Found" : status == 403 ? "Forbidden" :
                            status == 421 ? "Misdirected Request" : "Method Not Allowed";
            // CORS only for the widget's origins (no "*": other websites must not read player data)
            string cors = origin != null && trusted && status != 421
                ? "Access-Control-Allow-Origin: " + origin + "\r\n" +
                  "Access-Control-Allow-Methods: GET, OPTIONS\r\n" +
                  "Access-Control-Allow-Private-Network: true\r\n"
                : "";
            string hdr = "HTTP/1.1 " + status + " " + reason + "\r\n" +
                         "Content-Type: " + type + "\r\n" +
                         "Content-Length: " + body.Length + "\r\n" +
                         cors + "Vary: Origin\r\n" + extraHeaders +
                         "Cache-Control: no-store\r\n" +
                         "Connection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(hdr);
            stream.Write(h, 0, h.Length);
            if (method != "HEAD") stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        // Offline test: decode strip PNGs (strip at 0,0) and return the state JSON.
        public string DecodeImages(string[] files)
        {
            foreach (string f in files)
            {
                using (Bitmap b = new Bitmap(f))
                {
                    string err;
                    Page p = Protocol.Decode(b, 0, 0, out err);
                    if (p != null) Feed(p); else FeedError(err ?? "no strip");
                }
            }
            return StateJson();
        }
    }
}
