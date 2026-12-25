using System;
using System.IO;
using System.Text;
using System.Drawing;
using System.Threading;
using System.Reflection;
using System.Diagnostics;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Security.Principal;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("Standalone RAM & Case Fan RGB Control Tool")]
[assembly: AssemblyProduct("RgbControlTool")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace RgbControl
{
    public static class Win32
    {
        [DllImport("kernel32.dll")] public static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

        public static void HideConsole()
        {
            IntPtr h = GetConsoleWindow();
            if (h != IntPtr.Zero) ShowWindow(h, 0);
        }

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        public static bool RunAsAdmin(string args)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, args ?? "") { Verb = "runas", UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }
    }

    // =========================================================================
    // 1. MSI MYSTIC LIGHT 185-BYTE USB HID CONTROLLER (CASE FANS & MOTHERBOARD)
    // =========================================================================
    public static class MsiHid
    {
        public const byte REPORT_ID = 0x52;
        public const int PKT_LEN = 185;
        public const int OFF_JRGB1 = 1, OFF_JRAINBOW1 = 31, OFF_JRAINBOW2 = 42, OFF_JCORSAIR = 53, OFF_ONBOARD0 = 74, OFF_JRGB2 = 174, OFF_SAVE = 184;
        public const byte MODE_OFF = 0x00, MODE_STATIC = 0x01, MODE_BREATH = 0x02, MODE_RAINBOW_WAVE = 0x1A;

        private static readonly int[] FanOffsets = { OFF_JRGB1, OFF_JRAINBOW1, OFF_JRAINBOW2, OFF_JRGB2 };
        private static readonly int[] AllOffsets = { 1, 11, 21, 31, 42, 64, 74, 84, 94, 104, 114, 124, 134, 144, 154, 164, 174 };

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid Guid; public uint Flags; public IntPtr Reserved; }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr p, uint f);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, uint i, ref SP_DEVICE_INTERFACE_DATA ifd);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr det, uint sz, out uint req, IntPtr d);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] static extern SafeFileHandle CreateFile(string fn, uint acc, uint sh, IntPtr sec, uint disp, uint flg, IntPtr tmp);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);

        static string BackupPath { get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "msi_fans_saved_state.bin"); } }

        public static string FindPath()
        {
            Guid g; HidD_GetHidGuid(out g);
            IntPtr hSet = SetupDiGetClassDevs(ref g, null, IntPtr.Zero, 0x12);
            if (hSet == IntPtr.Zero || hSet == new IntPtr(-1)) return null;
            try
            {
                var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(hSet, IntPtr.Zero, ref g, i, ref ifd); i++)
                {
                    uint req; SetupDiGetDeviceInterfaceDetail(hSet, ref ifd, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    if (req == 0) continue;
                    IntPtr det = Marshal.AllocHGlobal((int)req);
                    try
                    {
                        Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(hSet, ref ifd, det, req, out req, IntPtr.Zero))
                        {
                            string p = Marshal.PtrToStringAuto(det + 4);
                            if (p != null && p.IndexOf("vid_1462&pid_7c56", StringComparison.OrdinalIgnoreCase) >= 0) return p;
                        }
                    }
                    finally { Marshal.FreeHGlobal(det); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(hSet); }
            return null;
        }

        public static byte[] Read185(out string err)
        {
            err = null;
            string p = FindPath();
            if (p == null) { err = "MSI Mystic Light (VID_1462&PID_7C56) not found."; return null; }
            using (var h = CreateFile(p, 0xC0000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) { err = "Cannot open MSI HID (" + Marshal.GetLastWin32Error() + ")."; return null; }
                byte[] buf = new byte[725]; buf[0] = REPORT_ID;
                if (!HidD_GetFeature(h, buf, buf.Length)) { err = "HidD_GetFeature failed (" + Marshal.GetLastWin32Error() + ")."; return null; }
                byte[] pkt = new byte[PKT_LEN];
                Array.Copy(buf, 0, pkt, 0, PKT_LEN);
                return pkt;
            }
        }

        public static bool Write185(byte[] pkt, bool save, out string err)
        {
            err = null;
            string p = FindPath();
            if (p == null) { err = "MSI Mystic Light not found."; return false; }
            using (var h = CreateFile(p, 0xC0000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) { err = "Cannot open MSI HID (" + Marshal.GetLastWin32Error() + ")."; return false; }
                byte[] cur = new byte[725]; cur[0] = REPORT_ID;
                if (HidD_GetFeature(h, cur, cur.Length))
                {
                    byte[] oldPkt = new byte[PKT_LEN];
                    Array.Copy(cur, 0, oldPkt, 0, PKT_LEN);
                    oldPkt[0] = REPORT_ID; oldPkt[OFF_SAVE] = (byte)(save ? 1 : 0);
                    HidD_SetFeature(h, oldPkt, PKT_LEN);
                    Thread.Sleep(15);
                }
                byte[] send = new byte[PKT_LEN];
                Array.Copy(pkt, 0, send, 0, PKT_LEN);
                send[0] = REPORT_ID; send[OFF_SAVE] = (byte)(save ? 1 : 0);
                if (!HidD_SetFeature(h, send, PKT_LEN))
                {
                    byte[] pad = new byte[725]; Array.Copy(send, 0, pad, 0, PKT_LEN);
                    if (!HidD_SetFeature(h, pad, pad.Length)) { err = "HidD_SetFeature failed (" + Marshal.GetLastWin32Error() + ")."; return false; }
                }
                return true;
            }
        }

        public static bool AreFansOn(byte[] pkt)
        {
            return pkt != null && pkt.Length >= PKT_LEN && (pkt[OFF_JRAINBOW1] != 0 || pkt[OFF_JRAINBOW2] != 0 || pkt[OFF_JRGB1] != 0);
        }

        static string ZoneDesc(byte[] p, int o)
        {
            return p[o] == 0 ? "OFF" : string.Format("Mode 0x{0:X2} (#{1:X2}{2:X2}{3:X2})", p[o], p[o + 1], p[o + 2], p[o + 3]);
        }

        public static string GetStatus()
        {
            string err; byte[] p = Read185(out err);
            if (p == null) return "MSI B550-A PRO: " + err;
            return string.Format("MSI B550-A PRO [Fans: {0}] | JRAINBOW1: {1} | JRAINBOW2: {2} | JRGB1: {3} | Onboard: {4}",
                AreFansOn(p) ? "ON" : "OFF", ZoneDesc(p, OFF_JRAINBOW1), ZoneDesc(p, OFF_JRAINBOW2), ZoneDesc(p, OFF_JRGB1), ZoneDesc(p, OFF_ONBOARD0));
        }

        static void SetZone(byte[] p, int o, byte mode, byte r, byte g, byte b, byte br, byte spd, bool custom, bool rainbow, byte leds)
        {
            p[o] = mode; p[o + 1] = r; p[o + 2] = g; p[o + 3] = b;
            p[o + 4] = (byte)(((br & 0x1F) << 2) | (spd & 0x03));
            p[o + 5] = r; p[o + 6] = g; p[o + 7] = b;
            p[o + 8] = custom ? (byte)0x80 : (byte)0x00; p[o + 9] = 0;
            if (rainbow) p[o + 10] = leds > 0 ? leds : (byte)100;
        }

        public static bool SetPower(bool on, bool allBoard, bool save, out string msg)
        {
            byte[] cur = Read185(out msg);
            if (cur == null) return false;
            byte[] next = (byte[])cur.Clone();

            if (!on)
            {
                if (AreFansOn(cur)) { try { File.WriteAllBytes(BackupPath, cur); } catch { } }
                foreach (int o in (allBoard ? AllOffsets : FanOffsets)) next[o] = MODE_OFF;
                if (allBoard) next[OFF_JCORSAIR] = MODE_OFF;
                if (!Write185(next, save, out msg)) return false;
                msg = "Case Fan RGB headers disabled.";
                return true;
            }

            byte[] bak = null;
            try { if (File.Exists(BackupPath)) { byte[] b = File.ReadAllBytes(BackupPath); if (b.Length == PKT_LEN && AreFansOn(b)) bak = b; } } catch { }
            if (bak != null)
            {
                if (allBoard) Array.Copy(bak, 0, next, 0, PKT_LEN);
                else
                {
                    Array.Copy(bak, OFF_JRGB1, next, OFF_JRGB1, 10);
                    Array.Copy(bak, OFF_JRAINBOW1, next, OFF_JRAINBOW1, 11);
                    Array.Copy(bak, OFF_JRAINBOW2, next, OFF_JRAINBOW2, 11);
                    Array.Copy(bak, OFF_JRGB2, next, OFF_JRGB2, 10);
                }
            }
            else
            {
                return SetRainbow(allBoard, save, out msg);
            }
            if (!Write185(next, save, out msg)) return false;
            msg = "Case Fan RGB headers enabled (restored profile).";
            return true;
        }

        public static bool SetColor(byte r, byte g, byte b, bool allBoard, bool save, out string msg)
        {
            byte[] cur = Read185(out msg);
            if (cur == null) return false;
            byte[] next = (byte[])cur.Clone();
            SetZone(next, OFF_JRAINBOW1, MODE_STATIC, r, g, b, 10, 0, true, true, cur[OFF_JRAINBOW1 + 10]);
            SetZone(next, OFF_JRAINBOW2, MODE_STATIC, (byte)(r & 0xFC), (byte)(g & 0xFC), (byte)(b & 0xFC), 10, 0, true, true, cur[OFF_JRAINBOW2 + 10]);
            SetZone(next, OFF_JRGB1, MODE_STATIC, r, g, b, 10, 0, true, false, 0);
            SetZone(next, OFF_JRGB2, MODE_STATIC, r, g, b, 10, 0, true, false, 0);
            if (allBoard)
            {
                SetZone(next, OFF_ONBOARD0, MODE_STATIC, r, g, b, 10, 0, true, false, 0);
                next[OFF_ONBOARD0 + 8] |= 0x01;
                for (int i = 1; i <= 6; i++) SetZone(next, OFF_ONBOARD0 + i * 10, MODE_STATIC, r, g, b, 10, 0, true, false, 0);
            }
            if (r > 0 || g > 0 || b > 0) { try { File.WriteAllBytes(BackupPath, next); } catch { } }
            if (!Write185(next, save, out msg)) return false;
            msg = string.Format("Case Fan RGB set to Static #{0:X2}{1:X2}{2:X2}.", r, g, b);
            return true;
        }

        public static bool SetRainbow(bool allBoard, bool save, out string msg)
        {
            byte[] cur = Read185(out msg);
            if (cur == null) return false;
            byte[] next = (byte[])cur.Clone();
            SetZone(next, OFF_JRAINBOW1, MODE_RAINBOW_WAVE, 255, 0, 0, 10, 0, false, true, cur[OFF_JRAINBOW1 + 10]);
            SetZone(next, OFF_JRAINBOW2, MODE_RAINBOW_WAVE, 255, 0, 0, 10, 0, false, true, cur[OFF_JRAINBOW2 + 10]);
            SetZone(next, OFF_JRGB1, MODE_BREATH, 255, 0, 0, 10, 1, true, false, 0);
            if (allBoard) { SetZone(next, OFF_ONBOARD0, MODE_RAINBOW_WAVE, 255, 0, 0, 10, 0, false, false, 0); next[OFF_ONBOARD0 + 4] |= 0x80; next[OFF_ONBOARD0 + 8] = 0x01; }
            try { File.WriteAllBytes(BackupPath, next); } catch { }
            if (!Write185(next, save, out msg)) return false;
            msg = "Case Fan RGB set to Rainbow Wave.";
            return true;
        }
    }

    // =========================================================================
    // 2. AMD PIIX4 SMBUS + ENE DRAM RGB CONTROLLER (VIA SIGNED PAWNIO DRIVER)
    // =========================================================================
    public class RamStick { public int Port; public byte Addr, Mode; public bool IsXtreem, IsV2; public string Ver; public int Leds; }

    public static class RamSmbus
    {
        public const byte MODE_OFF = 0x00, MODE_STATIC = 0x01, MODE_RAINBOW = 0x05;
        static readonly byte[] Addrs = { 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x4F, 0x66, 0x67, 0x39, 0x3A, 0x3B, 0x3C, 0x3D };

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr LoadLibrary(string p);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_open(out IntPtr h);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_load(IntPtr h, byte[] b, IntPtr sz);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_execute(IntPtr h, string fn, long[] i, IntPtr isz, long[] o, IntPtr osz, out IntPtr rsz);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_close(IntPtr h);

        static IntPtr OpenPiix4(out string err)
        {
            err = null;
            if (!Win32.IsAdmin()) { err = "Administrator privileges required for SMBus RAM control."; return IntPtr.Zero; }
            string localDll = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "PawnIOLib.dll");
            string sysDll = @"C:\Program Files\PawnIO\PawnIOLib.dll";
            if (LoadLibrary(File.Exists(localDll) ? localDll : sysDll) == IntPtr.Zero) { err = "PawnIOLib.dll not found."; return IntPtr.Zero; }

            byte[] blob = null;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SmbusPIIX4.bin"))
                if (s != null) { blob = new byte[s.Length]; s.Read(blob, 0, blob.Length); }
            if (blob == null)
            {
                string p = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "SmbusPIIX4.bin");
                if (File.Exists(p)) blob = File.ReadAllBytes(p);
            }
            if (blob == null) { err = "SmbusPIIX4.bin not found."; return IntPtr.Zero; }

            IntPtr h;
            int hr = pawnio_open(out h);
            if (hr < 0) { err = "pawnio_open failed (0x" + hr.ToString("X8") + ")."; return IntPtr.Zero; }
            hr = pawnio_load(h, blob, (IntPtr)blob.Length);
            if (hr < 0) { pawnio_close(h); err = "pawnio_load failed (0x" + hr.ToString("X8") + ")."; return IntPtr.Zero; }
            return h;
        }

        static int SetPort(IntPtr h, int port, out int old)
        {
            long[] i = { port }, o = new long[1]; IntPtr r;
            int hr = pawnio_execute(h, "ioctl_piix4_port_sel", i, (IntPtr)1, o, (IntPtr)1, out r);
            old = hr >= 0 ? (int)o[0] : 0;
            return hr;
        }

        static int Xfer(IntPtr h, byte addr, int rw, byte cmd, int proto, int val = 0)
        {
            long[] i = rw == 0 ? new long[] { addr, 0, cmd, proto, val } : new long[] { addr, 1, cmd, proto };
            long[] o = new long[1]; IntPtr r;
            int hr = pawnio_execute(h, "ioctl_smbus_xfer", i, (IntPtr)i.Length, o, (IntPtr)(rw == 1 ? 1 : 0), out r);
            return hr < 0 ? -1 : (int)(o[0] & 0xFF);
        }

        static byte EneRead(IntPtr h, byte dev, ushort reg)
        {
            Xfer(h, dev, 0, 0x00, 3, ((reg << 8) & 0xFF00) | (reg >> 8));
            int v = Xfer(h, dev, 1, 0x81, 2);
            return v >= 0 ? (byte)v : (byte)0;
        }

        static void EneWrite(IntPtr h, byte dev, ushort reg, byte val)
        {
            Xfer(h, dev, 0, 0x00, 3, ((reg << 8) & 0xFF00) | (reg >> 8));
            Xfer(h, dev, 0, 0x01, 2, val);
        }

        static void EneWriteTriplet(IntPtr h, byte dev, ushort reg, byte r, byte b, byte g)
        {
            Xfer(h, dev, 0, 0x00, 3, ((reg << 8) & 0xFF00) | (reg >> 8));
            long[] inBuf = new long[9];
            inBuf[0] = dev; inBuf[1] = 0; inBuf[2] = 0x03; inBuf[3] = 5; // I2C_SMBUS_BLOCK_DATA
            inBuf[4] = 3L | ((long)r << 8) | ((long)b << 16) | ((long)g << 24);
            long[] o = new long[1]; IntPtr ret;
            if (pawnio_execute(h, "ioctl_smbus_xfer", inBuf, (IntPtr)9, o, IntPtr.Zero, out ret) < 0)
            {
                Xfer(h, dev, 0, 0x01, 2, r); Xfer(h, dev, 0, 0x01, 2, b); Xfer(h, dev, 0, 0x01, 2, g);
            }
        }

        static List<RamStick> Scan(IntPtr h)
        {
            var list = new List<RamStick>();
            int origPort; SetPort(h, -1, out origPort);
            try
            {
                foreach (int port in new[] { 0, 1 })
                {
                    int dummy; if (SetPort(h, port, out dummy) < 0) continue;

                    // Remap any unmapped ENE RAM slots from default 0x77
                    int idx = -1;
                    for (byte slot = 0; slot < 8 && Xfer(h, 0x77, 1, 0, 1) >= 0; slot++)
                    {
                        while (++idx < Addrs.Length && Xfer(h, Addrs[idx], 1, 0, 1) >= 0) { }
                        if (idx < Addrs.Length) { EneWrite(h, 0x77, 0x80F8, slot); EneWrite(h, 0x77, 0x80F9, (byte)(Addrs[idx] << 1)); Thread.Sleep(2); }
                    }

                    foreach (byte a in Addrs)
                    {
                        if (Xfer(h, a, 1, 0, 1) < 0 && Xfer(h, a, 1, 0, 2) < 0) continue;
                        bool sigOk = true;
                        for (int k = 0xA0; k < 0xB0; k++) if (Xfer(h, a, 1, (byte)k, 2) != (k - 0xA0)) { sigOk = false; break; }
                        if (!sigOk) continue;

                        var sbMic = new StringBuilder();
                        for (int k = 0; k < 6; k++) sbMic.Append((char)EneRead(h, a, (ushort)(0x1030 + k)));
                        if (sbMic.ToString().StartsWith("Micron", StringComparison.OrdinalIgnoreCase)) continue;

                        var sbVer = new StringBuilder();
                        for (int k = 0; k < 16; k++) { byte c = EneRead(h, a, (ushort)(0x1000 + k)); if (c == 0) break; if (c >= 32 && c <= 126) sbVer.Append((char)c); }
                        string ver = sbVer.ToString().Trim();
                        int leds = EneRead(h, a, 0x1C02);
                        bool xtreem = (string.IsNullOrEmpty(ver) || leds == 0 || leds == 0xFF) && EneRead(h, a, 0x8021) == 0xFF && EneRead(h, a, 0xE021) != 0xFF;
                        if (xtreem) { leds = 15; ver = "ENE-E0xx"; }
                        else if (leds <= 0 || leds > 32) leds = 5;
                        if (string.IsNullOrEmpty(ver)) ver = "ENE-DRAM";

                        list.Add(new RamStick
                        {
                            Port = port, Addr = a, Ver = ver, Leds = leds, IsXtreem = xtreem,
                            IsV2 = ver.StartsWith("AU", StringComparison.OrdinalIgnoreCase) || leds > 5,
                            Mode = EneRead(h, a, (ushort)(xtreem ? 0xE021 : 0x8021))
                        });
                    }
                    if (list.Count > 0) break;
                }
            }
            finally { int d; SetPort(h, origPort >= 0 ? origPort : 0, out d); }
            return list;
        }

        public static List<RamStick> Probe(out string err)
        {
            IntPtr h = OpenPiix4(out err);
            if (h == IntPtr.Zero) return null;
            Mutex m = null;
            try
            {
                try { m = new Mutex(false, @"Global\Access_SMBUS.HTP.Method"); m.WaitOne(2000); } catch { }
                return Scan(h);
            }
            finally
            {
                if (m != null) { try { m.ReleaseMutex(); m.Dispose(); } catch { } }
                pawnio_close(h);
            }
        }

        public static string GetStatus()
        {
            string err; var mods = Probe(out err);
            if (mods == null) return "RAM RGB (SMBus): " + err;
            if (mods.Count == 0) return "RAM RGB (SMBus): No ENE DRAM modules detected.";
            var sb = new StringBuilder(string.Format("RAM RGB ({0} stick{1}): ", mods.Count, mods.Count == 1 ? "" : "s"));
            for (int i = 0; i < mods.Count; i++)
                sb.AppendFormat("{0}DIMM#{1} [0x{2:X2} {3}, {4} LEDs, Mode={5}]", i > 0 ? " | " : "", i + 1, mods[i].Addr, mods[i].Ver, mods[i].Leds, mods[i].Mode == 0 ? "OFF" : "0x" + mods[i].Mode.ToString("X2"));
            return sb.ToString();
        }

        public static bool SetLighting(byte mode, byte r, byte g, byte b, bool save, out string msg)
        {
            IntPtr h = OpenPiix4(out msg);
            if (h == IntPtr.Zero) return false;
            Mutex m = null;
            try
            {
                try { m = new Mutex(false, @"Global\Access_SMBUS.HTP.Method"); m.WaitOne(2000); } catch { }
                var mods = Scan(h);
                if (mods.Count == 0) { msg = "No SMBus RGB RAM modules detected."; return false; }

                int origPort; SetPort(h, -1, out origPort);
                try
                {
                    foreach (var s in mods)
                    {
                        int d; SetPort(h, s.Port, out d);
                        int cnt = Math.Min(15, Math.Max(1, s.Leds));
                        ushort dirReg = (ushort)(s.IsXtreem ? 0xE020 : 0x8020);
                        ushort modReg = (ushort)(s.IsXtreem ? 0xE021 : 0x8021);
                        ushort spdReg = (ushort)(s.IsXtreem ? 0xE022 : 0x8022);
                        ushort drcReg = (ushort)(s.IsXtreem ? 0xE023 : 0x8023);
                        ushort appReg = (ushort)(s.IsXtreem ? 0xE02F : 0x80A0);
                        ushort cDir = (ushort)(s.IsXtreem ? 0xE100 : (s.IsV2 ? 0x8100 : 0x8000));
                        ushort cEff = (ushort)(s.IsXtreem ? 0xE300 : (s.IsV2 ? 0x8160 : 0x8010));

                        byte cr = mode == 0 ? (byte)0 : r, cb = mode == 0 ? (byte)0 : b, cg = mode == 0 ? (byte)0 : g;
                        EneWrite(h, s.Addr, dirReg, 0x00);
                        for (int i = 0; i < cnt; i++)
                        {
                            EneWriteTriplet(h, s.Addr, (ushort)(cEff + i * 3), cr, cb, cg);
                            if (mode == 0 || s.IsXtreem) EneWriteTriplet(h, s.Addr, (ushort)(cDir + i * 3), cr, cb, cg);
                        }
                        EneWrite(h, s.Addr, modReg, mode);
                        EneWrite(h, s.Addr, spdReg, 0x02);
                        EneWrite(h, s.Addr, drcReg, 0x00);
                        EneWrite(h, s.Addr, appReg, 0x01);
                        if (save && !s.IsXtreem) { Thread.Sleep(10); EneWrite(h, s.Addr, appReg, 0xAA); }
                        Thread.Sleep(5);
                    }
                }
                finally { int d; SetPort(h, origPort >= 0 ? origPort : 0, out d); }

                msg = mode == 0 ? string.Format("RAM RGB disabled on {0} module(s).", mods.Count)
                    : string.Format("RAM RGB updated (Mode 0x{0:X2}) on {1} module(s).", mode, mods.Count);
                return true;
            }
            finally
            {
                if (m != null) { try { m.ReleaseMutex(); m.Dispose(); } catch { } }
                pawnio_close(h);
            }
        }
    }

    // =========================================================================
    // 3. PERSISTENT STATE & ONE-SHOT BOOT/WAKE SCHEDULED TASK MANAGER
    // =========================================================================
    public class RgbState
    {
        public string FansMode = "Restore", FansColor = "FF0000", RamMode = "Off", RamColor = "FF0000";
        public bool IncludeOnboard = true;
        static string IniPath { get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "rgb_state.ini"); } }

        public static RgbState Load()
        {
            var s = new RgbState();
            if (!File.Exists(IniPath)) return s;
            try
            {
                foreach (string line in File.ReadAllLines(IniPath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    if (k.Equals("FansMode", StringComparison.OrdinalIgnoreCase)) s.FansMode = v;
                    else if (k.Equals("FansColor", StringComparison.OrdinalIgnoreCase)) s.FansColor = v;
                    else if (k.Equals("IncludeOnboard", StringComparison.OrdinalIgnoreCase)) s.IncludeOnboard = v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1";
                    else if (k.Equals("RamMode", StringComparison.OrdinalIgnoreCase)) s.RamMode = v;
                    else if (k.Equals("RamColor", StringComparison.OrdinalIgnoreCase)) s.RamColor = v;
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(IniPath, string.Format("FansMode={0}\r\nFansColor={1}\r\nIncludeOnboard={2}\r\nRamMode={3}\r\nRamColor={4}\r\n",
                    FansMode, FansColor, IncludeOnboard ? "true" : "false", RamMode, RamColor), Encoding.UTF8);
            }
            catch { }
        }
    }

    public static class BootTask
    {
        public const string Name = "RgbControlAutoApply";

        static int RunSchtasks(string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    output = (p.StandardOutput.ReadToEnd() + " " + p.StandardError.ReadToEnd()).Trim();
                    p.WaitForExit(4000);
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }

        public static bool IsInstalled() { string o; return RunSchtasks("/Query /TN \"" + Name + "\"", out o) == 0; }
        public static bool TriggerNow() { string o; return RunSchtasks("/Run /TN \"" + Name + "\"", out o) == 0; }
        public static bool Remove(out string msg) { int c = RunSchtasks("/Delete /TN \"" + Name + "\" /F", out msg); if (c == 0) msg = "Boot/Wake auto-apply task removed."; return c == 0; }

        public static bool Install(out string msg)
        {
            if (!Win32.IsAdmin()) { msg = "Administrator privileges required."; return false; }
            string exe = Application.ExecutablePath, dir = Path.GetDirectoryName(exe), usr = WindowsIdentity.GetCurrent().Name;
            Func<string, string> esc = s => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
            string xml = string.Format(@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled></LogonTrigger>
    <BootTrigger><Enabled>true</Enabled><Delay>PT5S</Delay></BootTrigger>
    <EventTrigger><Enabled>true</Enabled><Subscription>&lt;QueryList&gt;&lt;Query Id=""0"" Path=""System""&gt;&lt;Select Path=""System""&gt;*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription></EventTrigger>
  </Triggers>
  <Principals><Principal id=""Author""><UserId>{0}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><ExecutionTimeLimit>PT1M</ExecutionTimeLimit></Settings>
  <Actions Context=""Author""><Exec><Command>""{1}""</Command><Arguments>apply-saved</Arguments><WorkingDirectory>{2}</WorkingDirectory></Exec></Actions>
</Task>", esc(usr), esc(exe), esc(dir));

            string xmlPath = Path.Combine(dir, "RgbControlAutoApply.xml");
            try
            {
                File.WriteAllText(xmlPath, xml, Encoding.Unicode);
                int c = RunSchtasks("/Create /TN \"" + Name + "\" /XML \"" + xmlPath + "\" /F", out msg);
                if (c == 0) msg = "Boot/Logon/Wake task installed (0 background processes; UAC-free RAM control active).";
                return c == 0;
            }
            finally { try { File.Delete(xmlPath); } catch { } }
        }
    }

        // =========================================================================
    // 4. MODERN DARK GUI & SYSTEM TRAY + CLI DISPATCHER
    // =========================================================================
    public class RgbForm : Form
    {
        Label lblBanner, lblFans, lblRam, lblBrightVal, lblSpeedVal;
        Panel pnlPreview;
        TextBox txtHex, txtLog;
        ComboBox cmbFanMode, cmbRamMode;
        TrackBar trkBright, trkSpeed;
        CheckBox chkOnboard, chkSave, chkBoot;
        NotifyIcon tray;
        IntPtr hOldIcon = IntPtr.Zero;
        Color selectedColor = Color.FromArgb(0, 162, 255);
        bool allowExit, startMin, suppressCheck;

        static readonly string[] FanModes = { "Off", "Static", "Breathing", "Flashing", "Double Flashing", "Lightning", "Rainbow", "Rainbow Wave" };
        static readonly byte[] FanModeBytes = { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x19, 0x1A };
        static readonly string[] RamModes = { "Off", "Static", "Breathing", "Flashing", "Spectrum Cycle", "Rainbow" };
        static readonly byte[] RamModeBytes = { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05 };

        public RgbForm(bool minimized)
        {
            startMin = minimized;
            Text = "MSIRGBController — RGB Lighting GUI";
            Size = new Size(580, 620);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 20, 25);
            ForeColor = Color.FromArgb(235, 238, 245);
            Font = new Font("Segoe UI", 9.5f);

            lblBanner = new Label { Location = new Point(16, 12), Size = new Size(532, 26), TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 8.75f, FontStyle.Bold) };
            Controls.Add(lblBanner);

            // Master Quick Bar
            var gMaster = AddGroup("Quick Master Control", 16, 46, 532, 68);
            gMaster.Controls.Add(AddBtn("ALL OFF", 12, 22, 120, 34, Color.FromArgb(155, 42, 48), () => Act("All", false, "Off", Color.Black)));
            gMaster.Controls.Add(AddBtn("ALL ON (Restore)", 140, 22, 138, 34, Color.FromArgb(35, 125, 72), () => Act("All", true, "Restore", selectedColor)));
            gMaster.Controls.Add(AddBtn("APPLY TO BOTH", 286, 22, 138, 34, Color.FromArgb(45, 95, 175), ApplyCustomBoth));
            gMaster.Controls.Add(AddBtn("Refresh", 432, 22, 86, 34, Color.FromArgb(52, 57, 68), RefreshStatus));

            // Color Picker & Swatches
            var gColor = AddGroup("Color Selection", 16, 122, 532, 118);
            pnlPreview = new Panel { Location = new Point(14, 24), Size = new Size(56, 42), BackColor = selectedColor, BorderStyle = BorderStyle.FixedSingle };
            var lblHex = new Label { Text = "Hex:", Location = new Point(80, 34), Size = new Size(34, 22), ForeColor = Color.FromArgb(180, 190, 210) };
            txtHex = new TextBox { Text = ToHex(selectedColor), Location = new Point(116, 32), Size = new Size(80, 24), BackColor = Color.FromArgb(28, 31, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9.5f) };
            txtHex.TextChanged += (s, e) => { byte r, g, b; if (TryHex(txtHex.Text, out r, out g, out b)) { selectedColor = Color.FromArgb(r, g, b); pnlPreview.BackColor = selectedColor; } };
            gColor.Controls.AddRange(new Control[] {
                pnlPreview, lblHex, txtHex,
                AddBtn("Pick Custom Color...", 206, 28, 160, 32, Color.FromArgb(62, 68, 82), () => {
                    using (var cd = new ColorDialog { FullOpen = true, Color = selectedColor })
                        if (cd.ShowDialog(this) == DialogResult.OK) SetSelectedColor(cd.Color);
                })
            });

            Color[] presets = {
                Color.White, Color.FromArgb(255, 45, 45), Color.FromArgb(255, 130, 0), Color.FromArgb(255, 220, 0),
                Color.FromArgb(30, 230, 90), Color.FromArgb(0, 215, 255), Color.FromArgb(40, 100, 255),
                Color.FromArgb(165, 55, 255), Color.FromArgb(255, 0, 150)
            };
            for (int i = 0; i < presets.Length; i++)
            {
                Color pc = presets[i];
                var sw = new Button { Location = new Point(14 + i * 56, 74), Size = new Size(48, 30), FlatStyle = FlatStyle.Flat, BackColor = pc, Cursor = Cursors.Hand };
                sw.FlatAppearance.BorderColor = Color.FromArgb(90, 96, 110);
                sw.Click += (s, e) => SetSelectedColor(pc);
                gColor.Controls.Add(sw);
            }

            // Brightness & Speed
            var gTuning = AddGroup("Brightness & Effect Speed (Case Fans)", 16, 248, 532, 82);
            gTuning.Controls.Add(new Label { Text = "Brightness:", Location = new Point(14, 26), Size = new Size(78, 22), ForeColor = Color.FromArgb(185, 195, 215) });
            trkBright = new TrackBar { Location = new Point(92, 20), Size = new Size(140, 30), Minimum = 1, Maximum = 10, Value = 10, TickStyle = TickStyle.None };
            lblBrightVal = new Label { Text = "100%", Location = new Point(234, 26), Size = new Size(44, 22), ForeColor = Color.White };
            trkBright.ValueChanged += (s, e) => lblBrightVal.Text = (trkBright.Value * 10) + "%";

            gTuning.Controls.Add(new Label { Text = "Speed:", Location = new Point(290, 26), Size = new Size(48, 22), ForeColor = Color.FromArgb(185, 195, 215) });
            trkSpeed = new TrackBar { Location = new Point(340, 20), Size = new Size(118, 30), Minimum = 0, Maximum = 2, Value = 1, TickStyle = TickStyle.None };
            lblSpeedVal = new Label { Text = "Med", Location = new Point(462, 26), Size = new Size(52, 22), ForeColor = Color.White };
            trkSpeed.ValueChanged += (s, e) => lblSpeedVal.Text = trkSpeed.Value == 0 ? "Low" : (trkSpeed.Value == 1 ? "Med" : "High");
            gTuning.Controls.AddRange(new Control[] { trkBright, lblBrightVal, trkSpeed, lblSpeedVal });

            // Case Fans Zone
            var gFans = AddGroup("Case Fans & Motherboard (MSI B550-A PRO)", 16, 338, 532, 74);
            lblFans = new Label { Location = new Point(14, 18), Size = new Size(504, 18), ForeColor = Color.FromArgb(170, 180, 200), Font = new Font("Segoe UI", 8.25f) };
            cmbFanMode = new ComboBox { Location = new Point(14, 39), Size = new Size(160, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(28, 31, 38), ForeColor = Color.White };
            cmbFanMode.Items.AddRange(FanModes);
            cmbFanMode.SelectedIndex = 7; // Rainbow Wave
            gFans.Controls.AddRange(new Control[] {
                lblFans, cmbFanMode,
                AddBtn("Apply Fans", 184, 37, 110, 28, Color.FromArgb(45, 95, 175), ApplyFansCustom),
                AddBtn("Fans OFF", 302, 37, 96, 28, Color.FromArgb(125, 42, 48), () => Act("Fans", false, "Off", Color.Black)),
                AddBtn("Fans ON", 406, 37, 110, 28, Color.FromArgb(40, 110, 68), () => Act("Fans", true, "Restore", selectedColor))
            });

            // RAM Zone
            var gRam = AddGroup("RAM Modules (DDR4 ENE SMBus via PawnIO)", 16, 420, 532, 74);
            lblRam = new Label { Location = new Point(14, 18), Size = new Size(504, 18), ForeColor = Color.FromArgb(170, 180, 200), Font = new Font("Segoe UI", 8.25f) };
            cmbRamMode = new ComboBox { Location = new Point(14, 39), Size = new Size(160, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(28, 31, 38), ForeColor = Color.White };
            cmbRamMode.Items.AddRange(RamModes);
            cmbRamMode.SelectedIndex = 0; // Off
            gRam.Controls.AddRange(new Control[] {
                lblRam, cmbRamMode,
                AddBtn("Apply RAM", 184, 37, 110, 28, Color.FromArgb(45, 95, 175), ApplyRamCustom),
                AddBtn("RAM OFF", 302, 37, 96, 28, Color.FromArgb(125, 42, 48), () => Act("RAM", false, "Off", Color.Black)),
                AddBtn(Win32.IsAdmin() ? "Rescan" : "Elevate", 406, 37, 110, 28, Color.FromArgb(95, 75, 35), () => {
                    if (!Win32.IsAdmin() && Win32.RunAsAdmin("")) { allowExit = true; Application.Exit(); } else RefreshStatus();
                })
            });

            // Options
            var stInit = RgbState.Load();
            chkOnboard = new CheckBox { Location = new Point(20, 502), Size = new Size(260, 20), Text = "Include motherboard onboard LEDs", Checked = stInit.IncludeOnboard };
            chkSave = new CheckBox { Location = new Point(296, 502), Size = new Size(245, 20), Text = "Persist state to MCU flash (BIOS)", Checked = true };
            chkBoot = new CheckBox { Location = new Point(20, 524), Size = new Size(525, 20), Font = new Font("Segoe UI", 8.75f, FontStyle.Bold), ForeColor = Color.FromArgb(140, 230, 175), Text = "Keep state across PC restarts/wake (One-shot boot task, 0 background usage)" };
            chkBoot.CheckedChanged += (s, e) => {
                if (suppressCheck) return;
                if (!Win32.IsAdmin()) { Win32.RunAsAdmin(chkBoot.Checked ? "install-startup" : "remove-startup"); Thread.Sleep(1200); }
                else { string m; Log(chkBoot.Checked ? (BootTask.Install(out m) ? "[OK] " + m : "[ERR] " + m) : (BootTask.Remove(out m) ? "[OK] " + m : "[ERR] " + m)); }
                RefreshStatus();
            };

            txtLog = new TextBox { Location = new Point(16, 548), Size = new Size(532, 26), ReadOnly = true, BackColor = Color.FromArgb(12, 14, 18), ForeColor = Color.FromArgb(165, 220, 185), BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 8.5f) };
            Controls.AddRange(new Control[] { chkOnboard, chkSave, chkBoot, txtLog });

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open RGB Control Panel", null, (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); RefreshStatus(); }).Font = new Font(menu.Font, FontStyle.Bold);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Disable All RGB (OFF)", null, (s, e) => Act("All", false, "Off", Color.Black));
            menu.Items.Add("Enable All RGB (ON)", null, (s, e) => Act("All", true, "Restore", selectedColor));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => { allowExit = true; tray.Visible = false; Application.Exit(); });

            tray = new NotifyIcon { Text = "MSIRGBController", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); RefreshStatus(); };
            RefreshStatus();
        }

        static string ToHex(Color c) { return string.Format("{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }
        static bool TryHex(string h, out byte r, out byte g, out byte b)
        {
            r = g = b = 0; h = (h ?? "").Trim().TrimStart('#');
            if (h.Length != 6) return false;
            try { r = Convert.ToByte(h.Substring(0, 2), 16); g = Convert.ToByte(h.Substring(2, 2), 16); b = Convert.ToByte(h.Substring(4, 2), 16); return true; }
            catch { return false; }
        }
        void SetSelectedColor(Color c) { selectedColor = c; pnlPreview.BackColor = c; txtHex.Text = ToHex(c); }
        GroupBox AddGroup(string t, int x, int y, int w, int h) { var g = new GroupBox { Text = t, Location = new Point(x, y), Size = new Size(w, h), ForeColor = Color.FromArgb(215, 222, 235) }; Controls.Add(g); return g; }
        Button AddBtn(string t, int x, int y, int w, int h, Color bg, Action onClick) { var b = new Button { Text = t, Location = new Point(x, y), Size = new Size(w, h), FlatStyle = FlatStyle.Flat, BackColor = bg, ForeColor = Color.White, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand }; b.FlatAppearance.BorderColor = Color.FromArgb(75, 82, 96); b.Click += (s, e) => onClick(); return b; }
        void Log(string m) { if (txtLog != null) txtLog.Text = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + m; }

        void ApplyCustomBoth() { ApplyFansCustom(); ApplyRamCustom(); }

        void ApplyFansCustom()
        {
            int idx = Math.Max(0, cmbFanMode.SelectedIndex);
            string modeName = FanModes[idx];
            if (idx == 0) { Act("Fans", false, "Off", Color.Black); return; }
            if (idx == 7) { Act("Fans", true, "Rainbow", selectedColor); return; }
            if (idx == 1) { Act("Fans", true, "Static", selectedColor); return; }

            // Direct mode byte write with brightness & speed
            string err; byte[] cur = MsiHid.Read185(out err);
            if (cur == null) { Log("[ERR] " + err); return; }
            byte mode = FanModeBytes[idx], br = (byte)trkBright.Value, spd = (byte)trkSpeed.Value;
            byte flags = (byte)(((br & 0x1F) << 2) | (spd & 0x03));
            byte r = selectedColor.R, g = selectedColor.G, b = selectedColor.B;
            bool custom = (idx != 6); // Rainbow uses preset spectrum
            int[] offsets = chkOnboard.Checked
                ? new[] { MsiHid.OFF_JRGB1, MsiHid.OFF_JRAINBOW1, MsiHid.OFF_JRAINBOW2, MsiHid.OFF_JRGB2, MsiHid.OFF_ONBOARD0 }
                : new[] { MsiHid.OFF_JRGB1, MsiHid.OFF_JRAINBOW1, MsiHid.OFF_JRAINBOW2, MsiHid.OFF_JRGB2 };
            foreach (int o in offsets)
            {
                byte rr = (o == MsiHid.OFF_JRAINBOW2) ? (byte)(r & 0xFC) : r;
                byte gg = (o == MsiHid.OFF_JRAINBOW2) ? (byte)(g & 0xFC) : g;
                byte bb = (o == MsiHid.OFF_JRAINBOW2) ? (byte)(b & 0xFC) : b;
                cur[o] = mode; cur[o + 1] = rr; cur[o + 2] = gg; cur[o + 3] = bb; cur[o + 4] = flags;
                cur[o + 5] = rr; cur[o + 6] = gg; cur[o + 7] = bb; cur[o + 8] = custom ? (byte)0x80 : (byte)0x00; cur[o + 9] = 0;
            }
            bool ok = MsiHid.Write185(cur, chkSave.Checked, out err);
            Log(ok ? "[OK] Case Fans set to " + modeName + " (#" + ToHex(selectedColor) + ", " + (br * 10) + "%)." : "[ERR] " + err);
            RefreshStatus();
        }

        void ApplyRamCustom()
        {
            int idx = Math.Max(0, cmbRamMode.SelectedIndex);
            byte modeByte = RamModeBytes[idx];
            string modeName = RamModes[idx];
            var st = RgbState.Load();
            st.RamMode = idx == 0 ? "Off" : (idx == 1 ? "Static" : "Rainbow");
            st.RamColor = ToHex(selectedColor);
            st.Save();

            if (!Win32.IsAdmin())
            {
                if (BootTask.IsInstalled() && BootTask.TriggerNow()) Log("[OK] Triggered elevated task for RAM (" + modeName + ").");
                else { Log("[WARN] Elevating for RAM SMBus..."); Win32.RunAsAdmin(idx == 0 ? "ram-off" : (idx == 1 ? "ram-color " + ToHex(selectedColor) : "ram-on")); }
            }
            else
            {
                string m;
                bool ok = RamSmbus.SetLighting(modeByte, selectedColor.R, selectedColor.G, selectedColor.B, chkSave.Checked, out m);
                Log((ok ? "[OK] " : "[ERR] ") + m);
            }
            RefreshStatus();
        }

        protected override void SetVisibleCore(bool value) { if (startMin) { startMin = false; base.SetVisibleCore(false); return; } base.SetVisibleCore(value); }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowExit && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (hOldIcon != IntPtr.Zero) Win32.DestroyIcon(hOldIcon);
            base.OnFormClosing(e);
        }

        void RefreshStatus()
        {
            bool adm = Win32.IsAdmin(), task = BootTask.IsInstalled();
            var st = RgbState.Load();
            suppressCheck = true; chkBoot.Checked = task; suppressCheck = false;

            lblBanner.Text = adm ? " [Administrator] Direct USB HID (Case Fans) + SMBus/PawnIO (RAM) Ready"
                : (task ? " [UAC-Free Mode] Fans (HID) + Elevated Task (RAM & Boot Persistence) Ready"
                        : " [Standard User] Check 'Keep state across PC restarts' for UAC-free RAM control.");
            lblBanner.BackColor = adm ? Color.FromArgb(24, 64, 42) : (task ? Color.FromArgb(26, 58, 76) : Color.FromArgb(78, 56, 20));
            lblBanner.ForeColor = adm ? Color.FromArgb(130, 240, 165) : (task ? Color.FromArgb(135, 225, 255) : Color.FromArgb(255, 215, 110));

            string err; byte[] pkt = MsiHid.Read185(out err);
            bool fansOn = MsiHid.AreFansOn(pkt);
            lblFans.Text = MsiHid.GetStatus();
            lblRam.Text = adm ? RamSmbus.GetStatus() : string.Format("Saved RAM State: {0} | Boot Task: {1}", st.RamMode.ToUpperInvariant(), task ? "ACTIVE (UAC-Free)" : "Not Installed");

            using (var bmp = new Bitmap(16, 16))
            using (var g = Graphics.FromImage(bmp))
            using (var b = new SolidBrush((fansOn || !st.RamMode.Equals("Off", StringComparison.OrdinalIgnoreCase)) ? selectedColor : Color.FromArgb(110, 115, 125)))
            using (var p = new Pen(Color.White, 1f))
            {
                g.FillEllipse(b, 2, 2, 12, 12); g.DrawEllipse(p, 2, 2, 12, 12);
                IntPtr hIco = bmp.GetHicon();
                tray.Icon = Icon.FromHandle(hIco); Icon = tray.Icon;
                if (hOldIcon != IntPtr.Zero) Win32.DestroyIcon(hOldIcon);
                hOldIcon = hIco;
            }
        }

        void Act(string target, bool on, string mode, Color c)
        {
            bool onb = chkOnboard.Checked, save = chkSave.Checked;
            var st = RgbState.Load(); st.IncludeOnboard = onb;
            if (target != "RAM") { st.FansMode = !on ? "Off" : mode; if (mode == "Static") st.FansColor = ToHex(c); }
            if (target != "Fans") { st.RamMode = !on ? "Off" : (mode == "Static" ? "Static" : "Rainbow"); if (mode == "Static") st.RamColor = ToHex(c); }
            st.Save();

            if (target != "RAM")
            {
                string m;
                bool ok = !on ? MsiHid.SetPower(false, onb, save, out m)
                    : (mode == "Static" ? MsiHid.SetColor(c.R, c.G, c.B, onb, save, out m)
                    : (mode == "Rainbow" ? MsiHid.SetRainbow(onb, save, out m) : MsiHid.SetPower(true, onb, save, out m)));
                Log((ok ? "[OK] " : "[ERR] ") + m);
            }
            if (target != "Fans")
            {
                if (!Win32.IsAdmin())
                {
                    if (BootTask.IsInstalled() && BootTask.TriggerNow()) Log("[OK] Triggered elevated task for RAM (" + st.RamMode + ").");
                    else { Log("[WARN] Elevating for RAM SMBus..."); Win32.RunAsAdmin(!on ? "ram-off" : (mode == "Static" ? "ram-color " + ToHex(c) : "ram-on")); }
                }
                else
                {
                    string m;
                    bool ok = RamSmbus.SetLighting(!on ? RamSmbus.MODE_OFF : (mode == "Static" ? RamSmbus.MODE_STATIC : RamSmbus.MODE_RAINBOW), c.R, c.G, c.B, save, out m);
                    Log((ok ? "[OK] " : "[ERR] ") + m);
                }
            }
            RefreshStatus();
        }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args == null || args.Length == 0 || args[0].Equals("gui", StringComparison.OrdinalIgnoreCase)) { RunGui(false); return 0; }
            string cmd = args[0].Trim().ToLowerInvariant().TrimStart('-', '/');
            if (cmd == "tray" || cmd == "minimized") { RunGui(true); return 0; }
            if (cmd == "apply-saved") { Win32.HideConsole(); return ApplySaved(); }
            try { Win32.AttachConsole(-1); } catch { }
            return RunCli(cmd, args);
        }

        static void RunGui(bool min)
        {
            Win32.HideConsole();
            try { Win32.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new RgbForm(min));
        }

        static bool ParseHex(string h, out byte r, out byte g, out byte b)
        {
            r = g = b = 0; h = (h ?? "").Trim().TrimStart('#');
            if (h.Length != 6) return false;
            try { r = Convert.ToByte(h.Substring(0, 2), 16); g = Convert.ToByte(h.Substring(2, 2), 16); b = Convert.ToByte(h.Substring(4, 2), 16); return true; }
            catch { return false; }
        }

        static int ApplySaved()
        {
            var st = RgbState.Load(); string m; byte r, g, b;
            if (st.FansMode.Equals("Off", StringComparison.OrdinalIgnoreCase)) MsiHid.SetPower(false, st.IncludeOnboard, true, out m);
            else if (st.FansMode.Equals("Static", StringComparison.OrdinalIgnoreCase) && ParseHex(st.FansColor, out r, out g, out b)) MsiHid.SetColor(r, g, b, st.IncludeOnboard, true, out m);
            else if (st.FansMode.Equals("Rainbow", StringComparison.OrdinalIgnoreCase)) MsiHid.SetRainbow(st.IncludeOnboard, true, out m);
            else MsiHid.SetPower(true, st.IncludeOnboard, true, out m);

            if (Win32.IsAdmin())
            {
                for (int i = 0; i < 2; i++)
                {
                    bool ok = st.RamMode.Equals("Off", StringComparison.OrdinalIgnoreCase) ? RamSmbus.SetLighting(RamSmbus.MODE_OFF, 0, 0, 0, true, out m)
                        : (st.RamMode.Equals("Static", StringComparison.OrdinalIgnoreCase) && ParseHex(st.RamColor, out r, out g, out b)
                            ? RamSmbus.SetLighting(RamSmbus.MODE_STATIC, r, g, b, true, out m)
                            : RamSmbus.SetLighting(RamSmbus.MODE_RAINBOW, 255, 0, 0, true, out m));
                    if (ok) break;
                    Thread.Sleep(500);
                }
            }
            return 0;
        }

        static int RunCli(string cmd, string[] args)
        {
            if (cmd == "help" || cmd == "?")
            {
                Console.WriteLine("Usage: RgbControlTool.exe [off | on | toggle | fans-off | fans-on | ram-off | ram-on | color RRGGBB | apply-saved | install-startup | remove-startup | status | tray]");
                return 0;
            }
            if (cmd == "status")
            {
                var s = RgbState.Load();
                Console.WriteLine(MsiHid.GetStatus());
                Console.WriteLine(RamSmbus.GetStatus());
                Console.WriteLine("Saved Boot Profile: Fans=" + s.FansMode + ", RAM=" + s.RamMode + " | Boot Auto-Apply Task: " + (BootTask.IsInstalled() ? "INSTALLED" : "NOT INSTALLED"));
                return 0;
            }
            if (cmd == "install-startup" || cmd == "remove-startup")
            {
                if (!Win32.IsAdmin()) return Win32.RunAsAdmin(cmd) ? 0 : 1;
                string m; bool ok = cmd == "install-startup" ? BootTask.Install(out m) : BootTask.Remove(out m);
                Console.WriteLine((ok ? "[OK] " : "[ERROR] ") + m);
                return ok ? 0 : 1;
            }

            bool save = true, fansOnly = false, ramOnly = false, onb = true; string hex = null;
            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i].Trim().ToLowerInvariant().TrimStart('-', '/');
                if (a == "no-save") save = false;
                else if (a == "fans" || a == "fan") fansOnly = true;
                else if (a == "ram" || a == "rams") ramOnly = true;
                else if (a == "headers-only") onb = false;
                else if (a.TrimStart('#').Length == 6) hex = a.TrimStart('#').ToUpperInvariant();
            }

            if (cmd == "fans-off" || cmd == "fan-off") { cmd = "off"; fansOnly = true; }
            else if (cmd == "fans-on" || cmd == "fan-on") { cmd = "on"; fansOnly = true; }
            else if (cmd == "ram-off" || cmd == "rams-off") { cmd = "off"; ramOnly = true; }
            else if (cmd == "ram-on" || cmd == "rams-on") { cmd = "on"; ramOnly = true; }
            else if (cmd == "ram-color") { cmd = "color"; ramOnly = true; }
            else if (cmd == "fans-color") { cmd = "color"; fansOnly = true; }

            bool doFans = !ramOnly, doRam = !fansOnly;
            var st = RgbState.Load(); st.IncludeOnboard = onb;
            string eff = cmd;
            if (cmd == "toggle")
            {
                string e; byte[] p = MsiHid.Read185(out e);
                eff = (doFans && p != null ? !MsiHid.AreFansOn(p) : st.RamMode.Equals("Off", StringComparison.OrdinalIgnoreCase)) ? "on" : "off";
            }
            if (doFans) { st.FansMode = (eff == "off" || eff == "disable") ? "Off" : (eff == "color" ? "Static" : (eff == "rainbow" ? "Rainbow" : "Restore")); if (hex != null) st.FansColor = hex; }
            if (doRam) { st.RamMode = (eff == "off" || eff == "disable") ? "Off" : (eff == "color" ? "Static" : "Rainbow"); if (hex != null) st.RamColor = hex; }
            st.Save();

            bool noElev = Array.Exists(args, x => x.Equals("--no-elevate", StringComparison.OrdinalIgnoreCase));
            if (doRam && !Win32.IsAdmin() && !noElev)
            {
                if (doFans) ExecFans(eff, hex, onb, save);
                if (BootTask.IsInstalled() && BootTask.TriggerNow()) { Console.WriteLine("[RAM OK] Triggered elevated task '" + BootTask.Name + "' (UAC-free)."); return 0; }
                Console.WriteLine("[INFO] Requesting Administrator privileges for RAM SMBus control (and installing boot persistence task)...");
                return Win32.RunAsAdmin("\"" + string.Join("\" \"", args) + "\" --ram --no-elevate --auto-install-task") ? 0 : 1;
            }

            if (Win32.IsAdmin() && Array.Exists(args, x => x.Equals("--auto-install-task", StringComparison.OrdinalIgnoreCase)) && !BootTask.IsInstalled())
            {
                string tm; BootTask.Install(out tm);
            }

            int rc = 0;
            if (doFans && !ExecFans(eff, hex, onb, save)) rc = 1;
            if (doRam && !ExecRam(eff, hex, save)) rc = 1;
            return rc;
        }

        static bool ExecFans(string cmd, string hex, bool onb, bool save)
        {
            string m; byte r, g, b;
            bool ok = (cmd == "off" || cmd == "disable") ? MsiHid.SetPower(false, onb, save, out m)
                : ((cmd == "on" || cmd == "enable") ? MsiHid.SetPower(true, onb, save, out m)
                : (cmd == "rainbow" ? MsiHid.SetRainbow(onb, save, out m)
                : (cmd == "color" && ParseHex(hex, out r, out g, out b) ? MsiHid.SetColor(r, g, b, onb, save, out m) : !(m = "Invalid fan command.").Equals(""))));
            Console.WriteLine((ok ? "[FANS OK] " : "[FANS ERROR] ") + m);
            return ok;
        }

        static bool ExecRam(string cmd, string hex, bool save)
        {
            string m; byte r, g, b;
            bool ok = (cmd == "off" || cmd == "disable") ? RamSmbus.SetLighting(RamSmbus.MODE_OFF, 0, 0, 0, save, out m)
                : ((cmd == "on" || cmd == "enable" || cmd == "rainbow") ? RamSmbus.SetLighting(RamSmbus.MODE_RAINBOW, 255, 0, 0, save, out m)
                : (cmd == "color" && ParseHex(hex, out r, out g, out b) ? RamSmbus.SetLighting(RamSmbus.MODE_STATIC, r, g, b, save, out m) : !(m = "Invalid RAM command.").Equals("")));
            Console.WriteLine((ok ? "[RAM OK] " : "[RAM ERROR] ") + m);
            return ok;
        }
    }
}
