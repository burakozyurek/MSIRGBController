using System;
using System.IO;
using System.Net;
using System.Text;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Reflection;
using System.Diagnostics;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Security.Principal;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("MSI RGB Controller — Standalone RAM & Case Fan RGB Tool")]
[assembly: AssemblyDescription("Zero-bloatware hardware RGB controller for MSI Mystic Light Motherboards (USB HID) and DDR4 ENE SMBus RAM")]
[assembly: AssemblyCompany("MSIRGBController")]
[assembly: AssemblyProduct("MSIRGBController")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace RgbControl
{
    public static class Win32
    {
        private const int ATTACH_PARENT_PROCESS = -1;
        private const int STD_OUTPUT_HANDLE = -11;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(int dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int nStdHandle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetFileType(IntPtr hFile);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);

        public static void EnsureCliConsole()
        {
            try
            {
                IntPtr hOut = GetStdHandle(STD_OUTPUT_HANDLE);
                bool hasRedirectedOut = (hOut != IntPtr.Zero && hOut != new IntPtr(-1) && GetFileType(hOut) != 0);
                if (!hasRedirectedOut && AttachConsole(ATTACH_PARENT_PROCESS))
                {
                    var conOut = new StreamWriter(new FileStream("CONOUT$", FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                    Console.SetOut(conOut);
                    Console.SetError(conOut);
                }
            }
            catch { }
        }

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        public static bool RunAsAdmin(string args, bool wait = false)
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, args ?? "") { Verb = "runas", UseShellExecute = true };
                var p = Process.Start(psi);
                if (wait && p != null) p.WaitForExit();
                return true;
            }
            catch { return false; }
        }
    }

    // =========================================================================
    // 0. CLEAN APPDATA PATHS & AUTOMATIC LEGACY FILE MIGRATION (ZERO LITTER)
    // =========================================================================
    public static class AppPaths
    {
        public static string DataDir
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MSIRGBController");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string StateIniPath { get { return Path.Combine(DataDir, "rgb_state.ini"); } }
        public static string FanBackupPath { get { return Path.Combine(DataDir, "msi_fans_saved_state.bin"); } }
        public static string CachedPawnDllPath { get { return Path.Combine(DataDir, "PawnIOLib.dll"); } }
        public static string ProgramFilesInstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MSIRGBController"); } }
        public static string InstalledExePath { get { return Path.Combine(ProgramFilesInstallDir, "RgbControlTool.exe"); } }

        public static bool IsRunningFromInstallDir()
        {
            return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExePath), StringComparison.OrdinalIgnoreCase);
        }

        public static void MigrateLegacyFiles()
        {
            try
            {
                string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
                foreach (string name in new[] { "rgb_state.ini", "msi_fans_saved_state.bin" })
                {
                    string legacy = Path.Combine(exeDir, name);
                    string target = Path.Combine(DataDir, name);
                    if (File.Exists(legacy))
                    {
                        if (!File.Exists(target)) File.Copy(legacy, target, true);
                        try { File.Delete(legacy); } catch { }
                    }
                }
            }
            catch { }
        }
    }

    // =========================================================================
    // 1. UNIVERSAL MSI MYSTIC LIGHT 185-BYTE USB HID CONTROLLER (FANS & BOARD)
    //    Auto-detects any MSI Mystic Light 185-byte motherboard (VID 0x1462/0x0DB0)
    //    and reads the real motherboard name from Windows BIOS registry.
    // =========================================================================
    public static class MsiHid
    {
        public const byte REPORT_ID = 0x52;
        public const int PKT_LEN = 185;
        public const int OFF_JRGB1 = 1, OFF_JRAINBOW1 = 31, OFF_JRAINBOW2 = 42, OFF_JCORSAIR = 53, OFF_ONBOARD0 = 74, OFF_ONBOARD6 = 134, OFF_JRGB2 = 174, OFF_SAVE = 184;
        public const byte MODE_OFF = 0x00, MODE_STATIC = 0x01, MODE_BREATH = 0x02, MODE_FLASH = 0x03, MODE_DFLASH = 0x04, MODE_LIGHTNING = 0x05, MODE_RAINBOW = 0x19, MODE_RAINBOW_WAVE = 0x1A;

        private static readonly int[] AllOffsets = { 1, 11, 21, 31, 42, 64, 74, 84, 94, 104, 114, 124, 134, 144, 154, 164, 174 };

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid Guid; public uint Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES attr);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll", SetLastError = true)] static extern int HidP_GetCaps(IntPtr pp, out HIDP_CAPS caps);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr p, uint f);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, uint i, ref SP_DEVICE_INTERFACE_DATA ifd);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr det, uint sz, out uint req, IntPtr d);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] static extern SafeFileHandle CreateFile(string fn, uint acc, uint sh, IntPtr sec, uint disp, uint flg, IntPtr tmp);

        private static string cachedPath;
        private static ushort cachedPid;
        private static int cachedReportLen = 725;
        private static string cachedBoardName;

        public static string GetBoardName()
        {
            if (cachedBoardName != null) return cachedBoardName;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (k != null)
                    {
                        string prod = (k.GetValue("BaseBoardProduct") as string ?? "").Trim();
                        if (!string.IsNullOrEmpty(prod))
                        {
                            cachedBoardName = prod.StartsWith("MSI", StringComparison.OrdinalIgnoreCase) ? prod : "MSI " + prod;
                            return cachedBoardName;
                        }
                    }
                }
            }
            catch { }
            cachedBoardName = cachedPid != 0 ? string.Format("MSI Mystic Light (0x{0:X4})", cachedPid) : "MSI Mystic Light Motherboard";
            return cachedBoardName;
        }

        public static string FindDevice(out ushort pid, out int reportLen)
        {
            if (cachedPath != null) { pid = cachedPid; reportLen = cachedReportLen; return cachedPath; }
            pid = 0; reportLen = 725;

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
                        if (!SetupDiGetDeviceInterfaceDetail(hSet, ref ifd, det, req, out req, IntPtr.Zero)) continue;
                        string p = Marshal.PtrToStringAuto(det + 4);
                        if (p == null) continue;

                        if (p.IndexOf("vid_1462", StringComparison.OrdinalIgnoreCase) < 0 &&
                            p.IndexOf("vid_0db0", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        using (var h = CreateFile(p, 0xC0000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                        {
                            if (h.IsInvalid) continue;
                            var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                            if (!HidD_GetAttributes(h, ref attr)) continue;
                            if (attr.VendorID != 0x1462 && attr.VendorID != 0x0DB0) continue;

                            int rLen = 0;
                            IntPtr pp;
                            if (HidD_GetPreparsedData(h, out pp))
                            {
                                HIDP_CAPS caps;
                                if (HidP_GetCaps(pp, out caps) >= 0) rLen = caps.FeatureReportByteLength;
                                HidD_FreePreparsedData(pp);
                            }

                            // MSI 185-byte Mystic Light boards expose FeatureReportByteLength >= 185 (typically 725 due to Report 0x53)
                            if (rLen < PKT_LEN) continue;

                            byte[] testBuf = new byte[rLen];
                            testBuf[0] = REPORT_ID;
                            if (HidD_GetFeature(h, testBuf, testBuf.Length))
                            {
                                cachedPath = p;
                                cachedPid = attr.ProductID;
                                cachedReportLen = rLen;
                                pid = cachedPid;
                                reportLen = cachedReportLen;
                                return p;
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(det); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(hSet); }
            return null;
        }

        private static int GetJrgb2Offset(ushort pid) { return pid >= 0x7D03 ? OFF_ONBOARD6 : OFF_JRGB2; }

        public static byte[] Read185(out string err)
        {
            err = null;
            ushort pid; int rLen;
            string p = FindDevice(out pid, out rLen);
            if (p == null) { err = "No MSI Mystic Light 185-byte USB HID controller detected."; return null; }

            using (var h = CreateFile(p, 0xC0000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) { cachedPath = null; err = "Cannot open MSI HID device (Error " + Marshal.GetLastWin32Error() + ")."; return null; }
                byte[] buf = new byte[rLen]; buf[0] = REPORT_ID;
                if (!HidD_GetFeature(h, buf, buf.Length)) { err = "HidD_GetFeature(0x52) failed (" + Marshal.GetLastWin32Error() + ")."; return null; }
                byte[] pkt = new byte[PKT_LEN];
                Array.Copy(buf, 0, pkt, 0, PKT_LEN);
                return pkt;
            }
        }

        public static bool Write185(byte[] pkt, bool save, out string err)
        {
            err = null;
            ushort pid; int rLen;
            string p = FindDevice(out pid, out rLen);
            if (p == null) { err = "MSI Mystic Light controller not found."; return false; }

            using (var h = CreateFile(p, 0xC0000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) { cachedPath = null; err = "Cannot open MSI HID device (" + Marshal.GetLastWin32Error() + ")."; return false; }
                byte[] cur = new byte[rLen]; cur[0] = REPORT_ID;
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
                    byte[] pad = new byte[rLen]; Array.Copy(send, 0, pad, 0, PKT_LEN);
                    if (!HidD_SetFeature(h, pad, pad.Length)) { err = "HidD_SetFeature(0x52) failed (" + Marshal.GetLastWin32Error() + ")."; return false; }
                }
                return true;
            }
        }

        public static bool AreFansOn(byte[] pkt)
        {
            return pkt != null && pkt.Length >= PKT_LEN && (pkt[OFF_JRAINBOW1] != 0 || pkt[OFF_JRAINBOW2] != 0 || pkt[OFF_JRGB1] != 0);
        }

        public static string ModeLabel(byte m)
        {
            switch (m)
            {
                case 0x00: return "OFF";
                case 0x01: return "Static";
                case 0x02: return "Breathing";
                case 0x03: return "Flashing";
                case 0x04: return "DoubleFlash";
                case 0x05: return "Lightning";
                case 0x19: return "Rainbow";
                case 0x1A: return "RainbowWave";
                default: return "0x" + m.ToString("X2");
            }
        }

        static string ZoneDesc(byte[] p, int o)
        {
            if (p[o] == 0) return "OFF";
            int br = ((p[o + 4] >> 2) & 0x1F) * 10;
            return string.Format("{0} (#{1:X2}{2:X2}{3:X2}, {4}%)", ModeLabel(p[o]), p[o + 1], p[o + 2], p[o + 3], br);
        }

        public static string GetStatus()
        {
            string err; byte[] p = Read185(out err);
            if (p == null) return "Motherboard/Fans: " + err;
            return string.Format("{0} [Fans: {1}] | JRAINBOW1: {2} | JRAINBOW2: {3} | JRGB1: {4} | Onboard: {5}",
                GetBoardName(), AreFansOn(p) ? "ON" : "OFF", ZoneDesc(p, OFF_JRAINBOW1), ZoneDesc(p, OFF_JRAINBOW2), ZoneDesc(p, OFF_JRGB1), ZoneDesc(p, OFF_ONBOARD0));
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
            int jrgb2 = GetJrgb2Offset(cachedPid);

            if (!on)
            {
                if (AreFansOn(cur)) { try { File.WriteAllBytes(AppPaths.FanBackupPath, cur); } catch { } }
                int[] fanOffs = { OFF_JRGB1, OFF_JRAINBOW1, OFF_JRAINBOW2, jrgb2 };
                foreach (int o in (allBoard ? AllOffsets : fanOffs)) next[o] = MODE_OFF;
                if (allBoard) next[OFF_JCORSAIR] = MODE_OFF;
                if (!Write185(next, save, out msg)) return false;
                msg = "Case Fan RGB headers disabled.";
                return true;
            }

            byte[] bak = null;
            try
            {
                if (File.Exists(AppPaths.FanBackupPath))
                {
                    byte[] b = File.ReadAllBytes(AppPaths.FanBackupPath);
                    if (b.Length == PKT_LEN && AreFansOn(b)) bak = b;
                }
            }
            catch { }

            if (bak != null)
            {
                if (allBoard) Array.Copy(bak, 0, next, 0, PKT_LEN);
                else
                {
                    Array.Copy(bak, OFF_JRGB1, next, OFF_JRGB1, 10);
                    Array.Copy(bak, OFF_JRAINBOW1, next, OFF_JRAINBOW1, 11);
                    Array.Copy(bak, OFF_JRAINBOW2, next, OFF_JRAINBOW2, 11);
                    Array.Copy(bak, jrgb2, next, jrgb2, 10);
                }
                if (!Write185(next, save, out msg)) return false;
                msg = "Case Fan RGB headers enabled (restored previous lighting profile).";
                return true;
            }

            return ApplyEffect(MODE_RAINBOW_WAVE, 255, 0, 0, 10, 1, allBoard, save, out msg);
        }

        public static bool ApplyEffect(byte mode, byte r, byte g, byte b, byte br, byte spd, bool allBoard, bool save, out string msg)
        {
            if (mode == MODE_OFF) return SetPower(false, allBoard, save, out msg);

            byte[] cur = Read185(out msg);
            if (cur == null) return false;
            byte[] next = (byte[])cur.Clone();
            if (br < 1) br = 1; if (br > 10) br = 10;
            if (spd > 2) spd = 2;

            bool custom = (mode != MODE_RAINBOW && mode != MODE_RAINBOW_WAVE);
            int jrgb2 = GetJrgb2Offset(cachedPid);

            // MSI B550 (e.g. MS-7C56) JRAINBOW2 lower-2-bit color flag quirk protection
            byte r2 = custom ? (byte)(r & 0xFC) : r;
            byte g2 = custom ? (byte)(g & 0xFC) : g;
            byte b2 = custom ? (byte)(b & 0xFC) : b;

            SetZone(next, OFF_JRAINBOW1, mode, r, g, b, br, spd, custom, true, cur[OFF_JRAINBOW1 + 10]);
            SetZone(next, OFF_JRAINBOW2, mode, r2, g2, b2, br, spd, custom, true, cur[OFF_JRAINBOW2 + 10]);

            // JRGB 12V 4-pin headers do not support addressable Rainbow Wave (0x1A); map to Breathing/Static cleanly
            byte jrgbMode = (mode == MODE_RAINBOW_WAVE || mode == MODE_RAINBOW) ? MODE_BREATH : mode;
            SetZone(next, OFF_JRGB1, jrgbMode, r, g, b, br, spd, true, false, 0);
            SetZone(next, jrgb2, jrgbMode, r, g, b, br, spd, true, false, 0);

            if (allBoard)
            {
                SetZone(next, OFF_ONBOARD0, mode, r, g, b, br, spd, custom, false, 0);
                if (mode > MODE_LIGHTNING)
                {
                    next[OFF_ONBOARD0 + 4] |= 0x80;
                    next[OFF_ONBOARD0 + 8] |= 0x01;
                }
                else
                {
                    next[OFF_ONBOARD0 + 8] |= 0x01;
                    int subZones = cachedPid >= 0x7D03 ? 5 : 6;
                    for (int i = 1; i <= subZones; i++)
                        SetZone(next, OFF_ONBOARD0 + i * 10, mode, r, g, b, br, spd, custom, false, 0);
                }
            }

            if (mode != MODE_OFF && (!custom || r > 0 || g > 0 || b > 0))
            {
                try { File.WriteAllBytes(AppPaths.FanBackupPath, next); } catch { }
            }

            if (!Write185(next, save, out msg)) return false;
            msg = string.Format("Case Fans set to {0}{1} ({2}%).", ModeLabel(mode),
                custom ? string.Format(" #{0:X2}{1:X2}{2:X2}", r, g, b) : "", br * 10);
            return true;
        }
    }

    // =========================================================================
    // 2. AMD PIIX4 SMBUS + ENE DRAM RGB CONTROLLER (SINGLE-FILE EMBEDDED PAWNIO)
    // =========================================================================
    public class RamStick { public int Port; public byte Addr, Mode; public bool IsXtreem, IsV2; public string Ver; public int Leds; }

    public static class RamSmbus
    {
        public const byte MODE_OFF = 0x00, MODE_STATIC = 0x01, MODE_BREATH = 0x02, MODE_FLASH = 0x03, MODE_CYCLE = 0x04, MODE_RAINBOW = 0x05;
        static readonly byte[] Addrs = { 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x4F, 0x66, 0x67, 0x39, 0x3A, 0x3B, 0x3C, 0x3D };

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr LoadLibrary(string p);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_open(out IntPtr h);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_load(IntPtr h, byte[] b, IntPtr sz);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_execute(IntPtr h, string fn, long[] i, IntPtr isz, long[] o, IntPtr osz, out IntPtr rsz);
        [DllImport("PawnIOLib.dll", PreserveSig = true)] static extern int pawnio_close(IntPtr h);

        public static bool IsPawnIoDriverInstalled()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
                    if (k != null) return true;
            }
            catch { }
            return File.Exists(@"C:\Program Files\PawnIO\PawnIOLib.dll");
        }

        private static byte[] ReadEmbeddedResource(string shortName)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string res in asm.GetManifestResourceNames())
            {
                if (res.EndsWith(shortName, StringComparison.OrdinalIgnoreCase))
                {
                    using (Stream s = asm.GetManifestResourceStream(res))
                    {
                        if (s != null)
                        {
                            byte[] b = new byte[s.Length];
                            s.Read(b, 0, b.Length);
                            return b;
                        }
                    }
                }
            }
            return null;
        }

        private static bool EnsurePawnLibraryLoaded(out string err)
        {
            err = null;
            string sysDll = @"C:\Program Files\PawnIO\PawnIOLib.dll";
            if (File.Exists(sysDll) && LoadLibrary(sysDll) != IntPtr.Zero) return true;

            byte[] dllBytes = ReadEmbeddedResource("PawnIOLib.dll");
            if (dllBytes != null)
            {
                string cached = AppPaths.CachedPawnDllPath;
                try
                {
                    if (!File.Exists(cached) || new FileInfo(cached).Length != dllBytes.Length)
                        File.WriteAllBytes(cached, dllBytes);
                }
                catch { }
                if (File.Exists(cached) && LoadLibrary(cached) != IntPtr.Zero) return true;
            }

            err = "PawnIOLib.dll could not be loaded. Install PawnIO driver first.";
            return false;
        }

        static IntPtr OpenPiix4(out string err)
        {
            err = null;
            if (!IsPawnIoDriverInstalled())
            {
                err = "PawnIO SMBus driver is not installed. Click 'Install Setup' or run 'RgbControlTool.exe install-pawnio'.";
                return IntPtr.Zero;
            }
            if (!Win32.IsAdmin())
            {
                err = "Administrator privileges required for direct SMBus RAM access.";
                return IntPtr.Zero;
            }
            if (!EnsurePawnLibraryLoaded(out err)) return IntPtr.Zero;

            byte[] blob = ReadEmbeddedResource("SmbusPIIX4.bin");
            if (blob == null) { err = "Embedded SmbusPIIX4.bin resource missing."; return IntPtr.Zero; }

            IntPtr h;
            int hr = pawnio_open(out h);
            if (hr < 0)
            {
                err = (uint)hr == 0x80070002
                    ? "PawnIO driver service is not running. Reboot or reinstall PawnIO."
                    : "pawnio_open failed (0x" + hr.ToString("X8") + ").";
                return IntPtr.Zero;
            }
            hr = pawnio_load(h, blob, (IntPtr)blob.Length);
            if (hr < 0)
            {
                pawnio_close(h);
                err = "AMD PIIX4/FCH SMBus controller not supported or busy (0x" + hr.ToString("X8") + ").";
                return IntPtr.Zero;
            }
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
            inBuf[0] = dev; inBuf[1] = 0; inBuf[2] = 0x03; inBuf[3] = 5;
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

        public static string ModeLabel(byte m)
        {
            switch (m)
            {
                case 0x00: return "OFF";
                case 0x01: return "Static";
                case 0x02: return "Breathing";
                case 0x03: return "Flashing";
                case 0x04: return "SpectrumCycle";
                case 0x05: return "Rainbow";
                default: return "0x" + m.ToString("X2");
            }
        }

        public static string GetStatus()
        {
            string err; var mods = Probe(out err);
            if (mods == null) return "RAM RGB (SMBus): " + err;
            if (mods.Count == 0) return "RAM RGB (SMBus): No ENE DRAM RGB modules detected.";
            var sb = new StringBuilder(string.Format("RAM RGB ({0} stick{1}): ", mods.Count, mods.Count == 1 ? "" : "s"));
            for (int i = 0; i < mods.Count; i++)
                sb.AppendFormat("{0}DIMM#{1} [0x{2:X2} {3}, {4} LEDs, {5}]", i > 0 ? " | " : "", i + 1, mods[i].Addr, mods[i].Ver, mods[i].Leds, ModeLabel(mods[i].Mode));
            return sb.ToString();
        }

        public static bool SetLighting(byte mode, byte r, byte g, byte b, byte uiSpeed0To2, bool save, out string msg)
        {
            IntPtr h = OpenPiix4(out msg);
            if (h == IntPtr.Zero) return false;
            // ENE speed register is inverted: 0x04 = Slow, 0x02 = Med, 0x00 = Fast
            byte eneSpeed = uiSpeed0To2 == 0 ? (byte)0x04 : (uiSpeed0To2 == 2 ? (byte)0x00 : (byte)0x02);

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
                        EneWrite(h, s.Addr, spdReg, eneSpeed);
                        EneWrite(h, s.Addr, drcReg, 0x00);
                        EneWrite(h, s.Addr, appReg, 0x01);
                        if (save && !s.IsXtreem) { Thread.Sleep(10); EneWrite(h, s.Addr, appReg, 0xAA); }
                        Thread.Sleep(5);
                    }
                }
                finally { int d; SetPort(h, origPort >= 0 ? origPort : 0, out d); }

                msg = mode == 0
                    ? string.Format("RAM RGB disabled on {0} module(s).", mods.Count)
                    : string.Format("RAM RGB set to {0}{1} on {2} module(s).", ModeLabel(mode),
                        (mode <= MODE_FLASH ? string.Format(" #{0:X2}{1:X2}{2:X2}", r, g, b) : ""), mods.Count);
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
    // 3. PERSISTENT STATE, BOOT TASK, TRAY STARTUP & TURNKEY WINDOWS INSTALLER
    // =========================================================================
    public class RgbState
    {
        public string FansMode = "Restore", FansColor = "00A2FF", RamMode = "Rainbow", RamColor = "00A2FF";
        public int FansBrightness = 10, Speed = 1;
        public bool IncludeOnboard = true;

        public static RgbState Load()
        {
            AppPaths.MigrateLegacyFiles();
            var s = new RgbState();
            string path = AppPaths.StateIniPath;
            if (!File.Exists(path)) return s;
            try
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    int iv;
                    if (k.Equals("FansMode", StringComparison.OrdinalIgnoreCase)) s.FansMode = v;
                    else if (k.Equals("FansColor", StringComparison.OrdinalIgnoreCase)) s.FansColor = v;
                    else if (k.Equals("FansBrightness", StringComparison.OrdinalIgnoreCase) && int.TryParse(v, out iv)) s.FansBrightness = Math.Max(1, Math.Min(10, iv));
                    else if (k.Equals("Speed", StringComparison.OrdinalIgnoreCase) && int.TryParse(v, out iv)) s.Speed = Math.Max(0, Math.Min(2, iv));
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
                File.WriteAllText(AppPaths.StateIniPath, string.Format(
                    "FansMode={0}\r\nFansColor={1}\r\nFansBrightness={2}\r\nSpeed={3}\r\nIncludeOnboard={4}\r\nRamMode={5}\r\nRamColor={6}\r\n",
                    FansMode, FansColor, FansBrightness, Speed, IncludeOnboard ? "true" : "false", RamMode, RamColor), Encoding.UTF8);
            }
            catch { }
        }

        public static byte FanModeToByte(string m)
        {
            switch ((m ?? "").Trim().ToLowerInvariant().Replace(" ", ""))
            {
                case "off": return MsiHid.MODE_OFF;
                case "static": return MsiHid.MODE_STATIC;
                case "breathing": return MsiHid.MODE_BREATH;
                case "flashing": return MsiHid.MODE_FLASH;
                case "doubleflashing": case "doubleflash": return MsiHid.MODE_DFLASH;
                case "lightning": return MsiHid.MODE_LIGHTNING;
                case "rainbow": return MsiHid.MODE_RAINBOW;
                case "rainbowwave": return MsiHid.MODE_RAINBOW_WAVE;
                default: return 0xFF; // "Restore"
            }
        }

        public static byte RamModeToByte(string m)
        {
            switch ((m ?? "").Trim().ToLowerInvariant().Replace(" ", ""))
            {
                case "off": return RamSmbus.MODE_OFF;
                case "static": return RamSmbus.MODE_STATIC;
                case "breathing": return RamSmbus.MODE_BREATH;
                case "flashing": return RamSmbus.MODE_FLASH;
                case "spectrumcycle": return RamSmbus.MODE_CYCLE;
                default: return RamSmbus.MODE_RAINBOW;
            }
        }
    }

    public static class BootTask
    {
        public const string Name = "RgbControlAutoApply";
        private const string TrayRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string TrayRunVal = "MSIRGBController";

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
        public static bool Remove(out string msg) { int c = RunSchtasks("/Delete /TN \"" + Name + "\" /F", out msg); if (c == 0) msg = "Boot/Wake persistence task removed."; return c == 0; }

        public static bool InstallForExe(string targetExePath, out string msg)
        {
            if (!Win32.IsAdmin()) { msg = "Administrator privileges required."; return false; }
            string dir = Path.GetDirectoryName(targetExePath), usr = WindowsIdentity.GetCurrent().Name;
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
</Task>", esc(usr), esc(targetExePath), esc(dir));

            string xmlPath = Path.GetTempFileName();
            try
            {
                File.WriteAllText(xmlPath, xml, Encoding.Unicode);
                int c = RunSchtasks("/Create /TN \"" + Name + "\" /XML \"" + xmlPath + "\" /F", out msg);
                if (c == 0) msg = "Boot/Logon/Wake persistence task active (0 background usage; UAC-free RAM control).";
                return c == 0;
            }
            finally { try { File.Delete(xmlPath); } catch { } }
        }

        public static bool Install(out string msg) { return InstallForExe(Application.ExecutablePath, out msg); }

        public static bool IsTrayAutostartEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(TrayRunKey, false))
                    return k != null && !string.IsNullOrEmpty(k.GetValue(TrayRunVal) as string);
            }
            catch { return false; }
        }

        public static void SetTrayAutostart(bool enable, string exePath = null)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(TrayRunKey, true))
                {
                    if (k == null) return;
                    if (enable) k.SetValue(TrayRunVal, "\"" + (exePath ?? Application.ExecutablePath) + "\" tray");
                    else k.DeleteValue(TrayRunVal, false);
                }
            }
            catch { }
        }
    }

    public static class AppInstaller
    {
        private const string UninstallRegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MSIRGBController";
        private static string StartMenuShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "MSI RGB Controller.lnk"); } }

        public static bool IsAppInstalled() { return File.Exists(AppPaths.InstalledExePath); }

        public static bool InstallPawnIoDriver(out string msg)
        {
            if (RamSmbus.IsPawnIoDriverInstalled()) { msg = "PawnIO driver is already installed."; return true; }
            if (!Win32.IsAdmin()) { msg = "Administrator privileges required to install PawnIO driver."; return false; }

            // 1. Try official Windows Package Manager (winget) first
            try
            {
                var psi = new ProcessStartInfo("winget.exe", "install --id namazso.PawnIO -e --accept-package-agreements --accept-source-agreements --silent")
                {
                    CreateNoWindow = true, UseShellExecute = false
                };
                using (var p = Process.Start(psi)) { p.WaitForExit(60000); }
                if (RamSmbus.IsPawnIoDriverInstalled()) { msg = "PawnIO signed SMBus driver installed via winget."; return true; }
            }
            catch { }

            // 2. Fallback: Download official signed PawnIO_setup.exe directly from GitHub
            string tmpExe = Path.Combine(Path.GetTempPath(), "PawnIO_setup.exe");
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "MSIRGBController-Setup");
                    wc.DownloadFile("https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe", tmpExe);
                }
                using (var p = Process.Start(new ProcessStartInfo(tmpExe, "-install -silent") { UseShellExecute = true }))
                {
                    if (p != null) p.WaitForExit(60000);
                }
                if (!RamSmbus.IsPawnIoDriverInstalled())
                {
                    // Interactive fallback if silent switch differs
                    using (var p = Process.Start(new ProcessStartInfo(tmpExe) { UseShellExecute = true }))
                    {
                        if (p != null) p.WaitForExit(120000);
                    }
                }
                if (RamSmbus.IsPawnIoDriverInstalled()) { msg = "PawnIO signed SMBus driver installed."; return true; }
                msg = "PawnIO installer finished, but driver service was not detected.";
                return false;
            }
            catch (Exception ex)
            {
                msg = "Failed to download/install PawnIO: " + ex.Message;
                return false;
            }
            finally { try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch { } }
        }

        private static void CreateShortcut(string lnkPath, string targetExe, string description)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return;
                object shell = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Type st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { targetExe });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(targetExe) });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { targetExe + ",0" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            catch { }
        }

        public static bool InstallToSystem(bool installPawnIoIfMissing, bool enableTrayStartup, out string msg)
        {
            if (!Win32.IsAdmin()) { msg = "Administrator privileges required for system installation."; return false; }
            try
            {
                AppPaths.MigrateLegacyFiles();
                if (installPawnIoIfMissing && !RamSmbus.IsPawnIoDriverInstalled())
                {
                    string pm; InstallPawnIoDriver(out pm);
                }

                Directory.CreateDirectory(AppPaths.ProgramFilesInstallDir);
                string dstExe = AppPaths.InstalledExePath;
                if (!AppPaths.IsRunningFromInstallDir())
                    File.Copy(Application.ExecutablePath, dstExe, true);

                CreateShortcut(StartMenuShortcut, dstExe, "Standalone RAM & Case Fan RGB Control Tool");

                string tm;
                BootTask.InstallForExe(dstExe, out tm);
                if (enableTrayStartup || BootTask.IsTrayAutostartEnabled())
                    BootTask.SetTrayAutostart(true, dstExe);

                using (var k = Registry.LocalMachine.CreateSubKey(UninstallRegKey))
                {
                    if (k != null)
                    {
                        k.SetValue("DisplayName", "MSI RGB Controller");
                        k.SetValue("DisplayVersion", "1.1.0");
                        k.SetValue("Publisher", "MSIRGBController");
                        k.SetValue("DisplayIcon", dstExe + ",0");
                        k.SetValue("InstallLocation", AppPaths.ProgramFilesInstallDir);
                        k.SetValue("UninstallString", "\"" + dstExe + "\" uninstall");
                        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    }
                }

                msg = "Installed to Program Files + Start Menu + Boot/Wake UAC-free persistence enabled.";
                return true;
            }
            catch (Exception ex)
            {
                msg = "Installation failed: " + ex.Message;
                return false;
            }
        }

        public static bool UninstallFromSystem(out string msg)
        {
            if (!Win32.IsAdmin()) { msg = "Administrator privileges required to uninstall."; return false; }
            try
            {
                string tm; BootTask.Remove(out tm);
                BootTask.SetTrayAutostart(false);
                try { if (File.Exists(StartMenuShortcut)) File.Delete(StartMenuShortcut); } catch { }
                try { Registry.LocalMachine.DeleteSubKeyTree(UninstallRegKey, false); } catch { }

                // Close any other running instances before removing Program Files folder
                int selfPid = Process.GetCurrentProcess().Id;
                foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Application.ExecutablePath)))
                {
                    if (p.Id != selfPid) { try { p.Kill(); p.WaitForExit(1500); } catch { } }
                }

                string dir = AppPaths.ProgramFilesInstallDir;
                if (Directory.Exists(dir))
                {
                    if (AppPaths.IsRunningFromInstallDir())
                    {
                        Process.Start(new ProcessStartInfo("cmd.exe", "/C ping 127.0.0.1 -n 2 > nul & rmdir /S /Q \"" + dir + "\"")
                        {
                            CreateNoWindow = true, UseShellExecute = false
                        });
                    }
                    else
                    {
                        try { Directory.Delete(dir, true); } catch { }
                    }
                }

                msg = "MSI RGB Controller uninstalled cleanly.";
                return true;
            }
            catch (Exception ex)
            {
                msg = "Uninstall failed: " + ex.Message;
                return false;
            }
        }
    }

    // =========================================================================
    // 4. MODERN DARK GUI & SYSTEM TRAY
    // =========================================================================
    public class RgbForm : Form
    {
        Label lblBanner, lblFans, lblRam, lblBrightVal, lblSpeedVal;
        Button btnSetup, btnRamAux;
        Panel pnlPreview;
        TextBox txtHex, txtLog;
        ComboBox cmbFanMode, cmbRamMode;
        TrackBar trkBright, trkSpeed;
        CheckBox chkOnboard, chkSave, chkBoot, chkTrayStart;
        NotifyIcon tray;
        IntPtr hOldIcon = IntPtr.Zero;
        Color selectedColor = Color.FromArgb(0, 162, 255);
        bool allowExit, startMin, suppressCheck;
        EventWaitHandle showEvent;

        static readonly string[] FanModes = { "Off", "Static", "Breathing", "Flashing", "Double Flashing", "Lightning", "Rainbow", "Rainbow Wave" };
        static readonly byte[] FanModeBytes = { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x19, 0x1A };
        static readonly string[] RamModes = { "Off", "Static", "Breathing", "Flashing", "Spectrum Cycle", "Rainbow" };
        static readonly byte[] RamModeBytes = { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05 };

        public RgbForm(bool minimized, EventWaitHandle showEvt)
        {
            startMin = minimized;
            showEvent = showEvt;
            var stInit = RgbState.Load();

            byte ir, ig, ib;
            if (TryHex(stInit.FansColor, out ir, out ig, out ib) && (ir > 0 || ig > 0 || ib > 0))
                selectedColor = Color.FromArgb(ir, ig, ib);
            else if (TryHex(stInit.RamColor, out ir, out ig, out ib) && (ir > 0 || ig > 0 || ib > 0))
                selectedColor = Color.FromArgb(ir, ig, ib);

            Text = "MSI RGB Controller v1.1";
            Size = new Size(580, 650);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 20, 25);
            ForeColor = Color.FromArgb(235, 238, 245);
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            lblBanner = new Label { Location = new Point(16, 12), Size = new Size(414, 28), TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) };
            btnSetup = AddBtn("Setup / Install...", 436, 12, 112, 28, Color.FromArgb(42, 82, 142), OnSetupClicked);
            Controls.AddRange(new Control[] { lblBanner, btnSetup });

            // Master Quick Bar
            var gMaster = AddGroup("Quick Master Control", 16, 48, 532, 68);
            gMaster.Controls.Add(AddBtn("ALL OFF", 12, 22, 120, 34, Color.FromArgb(155, 42, 48), () => Act("All", false, "Off", Color.Black)));
            gMaster.Controls.Add(AddBtn("ALL ON (Restore)", 140, 22, 138, 34, Color.FromArgb(35, 125, 72), () => Act("All", true, "Restore", selectedColor)));
            gMaster.Controls.Add(AddBtn("APPLY TO BOTH", 286, 22, 138, 34, Color.FromArgb(45, 95, 175), ApplyCustomBoth));
            gMaster.Controls.Add(AddBtn("Refresh", 432, 22, 86, 34, Color.FromArgb(52, 57, 68), RefreshStatus));

            // Color Picker & Swatches
            var gColor = AddGroup("Color Selection", 16, 124, 532, 118);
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
            var gTuning = AddGroup("Brightness & Effect Speed", 16, 250, 532, 74);
            gTuning.Controls.Add(new Label { Text = "Brightness:", Location = new Point(14, 26), Size = new Size(78, 22), ForeColor = Color.FromArgb(185, 195, 215) });
            trkBright = new TrackBar { Location = new Point(92, 20), Size = new Size(140, 30), Minimum = 1, Maximum = 10, Value = stInit.FansBrightness, TickStyle = TickStyle.None };
            lblBrightVal = new Label { Text = (stInit.FansBrightness * 10) + "%", Location = new Point(234, 26), Size = new Size(44, 22), ForeColor = Color.White };
            trkBright.ValueChanged += (s, e) => lblBrightVal.Text = (trkBright.Value * 10) + "%";

            gTuning.Controls.Add(new Label { Text = "Speed:", Location = new Point(290, 26), Size = new Size(48, 22), ForeColor = Color.FromArgb(185, 195, 215) });
            trkSpeed = new TrackBar { Location = new Point(340, 20), Size = new Size(118, 30), Minimum = 0, Maximum = 2, Value = stInit.Speed, TickStyle = TickStyle.None };
            lblSpeedVal = new Label { Text = stInit.Speed == 0 ? "Low" : (stInit.Speed == 1 ? "Med" : "High"), Location = new Point(462, 26), Size = new Size(52, 22), ForeColor = Color.White };
            trkSpeed.ValueChanged += (s, e) => lblSpeedVal.Text = trkSpeed.Value == 0 ? "Low" : (trkSpeed.Value == 1 ? "Med" : "High");
            gTuning.Controls.AddRange(new Control[] { trkBright, lblBrightVal, trkSpeed, lblSpeedVal });

            // Case Fans Zone
            var gFans = AddGroup("Case Fans & Motherboard (" + MsiHid.GetBoardName() + ")", 16, 332, 532, 74);
            lblFans = new Label { Location = new Point(14, 18), Size = new Size(504, 18), ForeColor = Color.FromArgb(170, 180, 200), Font = new Font("Segoe UI", 8.25f) };
            cmbFanMode = new ComboBox { Location = new Point(14, 39), Size = new Size(160, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(28, 31, 38), ForeColor = Color.White };
            cmbFanMode.Items.AddRange(FanModes);
            cmbFanMode.SelectedIndex = FindModeIndex(FanModeBytes, RgbState.FanModeToByte(stInit.FansMode), 7);
            gFans.Controls.AddRange(new Control[] {
                lblFans, cmbFanMode,
                AddBtn("Apply Fans", 184, 37, 110, 28, Color.FromArgb(45, 95, 175), ApplyFansCustom),
                AddBtn("Fans OFF", 302, 37, 96, 28, Color.FromArgb(125, 42, 48), () => Act("Fans", false, "Off", Color.Black)),
                AddBtn("Fans ON", 406, 37, 110, 28, Color.FromArgb(40, 110, 68), () => Act("Fans", true, "Restore", selectedColor))
            });

            // RAM Zone
            var gRam = AddGroup("RAM Modules (DDR4 ENE SMBus via Signed PawnIO)", 16, 414, 532, 74);
            lblRam = new Label { Location = new Point(14, 18), Size = new Size(504, 18), ForeColor = Color.FromArgb(170, 180, 200), Font = new Font("Segoe UI", 8.25f) };
            cmbRamMode = new ComboBox { Location = new Point(14, 39), Size = new Size(160, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(28, 31, 38), ForeColor = Color.White };
            cmbRamMode.Items.AddRange(RamModes);
            cmbRamMode.SelectedIndex = FindModeIndex(RamModeBytes, RgbState.RamModeToByte(stInit.RamMode), 5);
            btnRamAux = AddBtn("Rescan", 406, 37, 110, 28, Color.FromArgb(95, 75, 35), OnRamAuxClicked);
            gRam.Controls.AddRange(new Control[] {
                lblRam, cmbRamMode,
                AddBtn("Apply RAM", 184, 37, 110, 28, Color.FromArgb(45, 95, 175), ApplyRamCustom),
                AddBtn("RAM OFF", 302, 37, 96, 28, Color.FromArgb(125, 42, 48), () => Act("RAM", false, "Off", Color.Black)),
                btnRamAux
            });

            // Options
            chkOnboard = new CheckBox { Location = new Point(20, 496), Size = new Size(265, 20), Text = "Include motherboard onboard LEDs", Checked = stInit.IncludeOnboard };
            chkSave = new CheckBox { Location = new Point(296, 496), Size = new Size(245, 20), Text = "Persist state to MCU flash (BIOS)", Checked = true };
            chkBoot = new CheckBox { Location = new Point(20, 519), Size = new Size(525, 20), Font = new Font("Segoe UI", 8.75f, FontStyle.Bold), ForeColor = Color.FromArgb(140, 230, 175), Text = "Keep state across PC restarts/wake (One-shot boot task, 0 background usage)" };
            chkBoot.CheckedChanged += (s, e) => {
                if (suppressCheck) return;
                if (!Win32.IsAdmin()) { Win32.RunAsAdmin(chkBoot.Checked ? "install-startup" : "remove-startup", true); }
                else { string m; Log(chkBoot.Checked ? (BootTask.Install(out m) ? "[OK] " + m : "[ERR] " + m) : (BootTask.Remove(out m) ? "[OK] " + m : "[ERR] " + m)); }
                RefreshStatus();
            };

            chkTrayStart = new CheckBox { Location = new Point(20, 542), Size = new Size(525, 20), ForeColor = Color.FromArgb(195, 205, 222), Text = "Start minimized in System Tray when Windows starts" };
            chkTrayStart.CheckedChanged += (s, e) => {
                if (suppressCheck) return;
                BootTask.SetTrayAutostart(chkTrayStart.Checked);
                Log(chkTrayStart.Checked ? "[OK] System Tray autostart enabled." : "[OK] System Tray autostart disabled.");
            };

            txtLog = new TextBox { Location = new Point(16, 568), Size = new Size(532, 26), ReadOnly = true, BackColor = Color.FromArgb(12, 14, 18), ForeColor = Color.FromArgb(165, 220, 185), BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 8.5f) };
            Controls.AddRange(new Control[] { chkOnboard, chkSave, chkBoot, chkTrayStart, txtLog });

            // System Tray Menu
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open RGB Control Panel", null, (s, e) => ShowWindowFromTray()).Font = new Font(menu.Font, FontStyle.Bold);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Disable All RGB (OFF)", null, (s, e) => Act("All", false, "Off", Color.Black));
            menu.Items.Add("Enable All RGB (ON)", null, (s, e) => Act("All", true, "Restore", selectedColor));
            menu.Items.Add("Rainbow Wave (Both)", null, (s, e) => Act("All", true, "RainbowWave", selectedColor));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Case Fans: OFF", null, (s, e) => Act("Fans", false, "Off", Color.Black));
            menu.Items.Add("Case Fans: ON (Restore)", null, (s, e) => Act("Fans", true, "Restore", selectedColor));
            menu.Items.Add("Case Fans: Rainbow", null, (s, e) => Act("Fans", true, "RainbowWave", selectedColor));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("RAM: OFF", null, (s, e) => Act("RAM", false, "Off", Color.Black));
            menu.Items.Add("RAM: ON (Rainbow)", null, (s, e) => Act("RAM", true, "Rainbow", selectedColor));
            menu.Items.Add(new ToolStripSeparator());

            var colorMenu = new ToolStripMenuItem("Quick Colors (Both)");
            string[] colorNames = { "White", "Red", "Orange", "Yellow", "Green", "Cyan", "Blue", "Purple", "Magenta" };
            for (int i = 0; i < presets.Length; i++)
            {
                Color pc = presets[i];
                var item = new ToolStripMenuItem(colorNames[i], null, (s, e) => { SetSelectedColor(pc); Act("All", true, "Static", pc); });
                var swBmp = new Bitmap(12, 12);
                using (var g = Graphics.FromImage(swBmp)) { g.Clear(pc); g.DrawRectangle(Pens.Gray, 0, 0, 11, 11); }
                item.Image = swBmp;
                colorMenu.DropDownItems.Add(item);
            }
            colorMenu.DropDownItems.Add(new ToolStripSeparator());
            colorMenu.DropDownItems.Add("Custom Color...", null, (s, e) => {
                using (var cd = new ColorDialog { FullOpen = true, Color = selectedColor })
                    if (cd.ShowDialog(this) == DialogResult.OK) { SetSelectedColor(cd.Color); Act("All", true, "Static", cd.Color); }
            });
            menu.Items.Add(colorMenu);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => { allowExit = true; tray.Visible = false; Application.Exit(); });

            tray = new NotifyIcon { Text = "MSI RGB Controller", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => ShowWindowFromTray();

            if (showEvent != null)
            {
                ThreadPool.RegisterWaitForSingleObject(showEvent, (state, timedOut) => {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(ShowWindowFromTray));
                }, null, -1, false);
            }

            RefreshStatus();
        }

        static int FindModeIndex(byte[] arr, byte val, int fallback)
        {
            for (int i = 0; i < arr.Length; i++) if (arr[i] == val) return i;
            return fallback;
        }

        void ShowWindowFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            Win32.SetForegroundWindow(Handle);
            RefreshStatus();
        }

        void OnRamAuxClicked()
        {
            if (!RamSmbus.IsPawnIoDriverInstalled())
            {
                var r = MessageBox.Show(this,
                    "Controlling DDR4 RAM RGB over SMBus requires the Microsoft-signed PawnIO driver.\n\nInstall PawnIO driver automatically now?",
                    "Install PawnIO Driver", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
                Log("[INFO] Installing PawnIO driver...");
                if (!Win32.IsAdmin()) Win32.RunAsAdmin("install-pawnio", true);
                else { string m; Log(AppInstaller.InstallPawnIoDriver(out m) ? "[OK] " + m : "[ERR] " + m); }
                RefreshStatus();
                return;
            }
            if (!Win32.IsAdmin())
            {
                if (Win32.RunAsAdmin("gui")) { allowExit = true; Application.Exit(); }
                return;
            }
            RefreshStatus();
        }

        void OnSetupClicked()
        {
            bool installed = AppInstaller.IsAppInstalled();
            if (installed && AppPaths.IsRunningFromInstallDir())
            {
                var r = MessageBox.Show(this,
                    "MSI RGB Controller is installed in Program Files.\n\nWould you like to UNINSTALL it from Windows (removes Start Menu shortcut, boot task, and Program Files directory)?",
                    "Uninstall MSI RGB Controller", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r == DialogResult.Yes)
                {
                    if (!Win32.IsAdmin()) { if (Win32.RunAsAdmin("uninstall")) { allowExit = true; Application.Exit(); } }
                    else { string m; if (AppInstaller.UninstallFromSystem(out m)) { allowExit = true; Application.Exit(); } else Log("[ERR] " + m); }
                }
                return;
            }

            string pawnNote = RamSmbus.IsPawnIoDriverInstalled()
                ? "- PawnIO SMBus driver: Already installed"
                : "- Automatically install signed PawnIO SMBus driver (for RAM RGB)";

            var res = MessageBox.Show(this,
                "Install MSI RGB Controller to Windows?\n\n" +
                "- Copy single-file executable to C:\\Program Files\\MSIRGBController\n" +
                "- Add 'MSI RGB Controller' to Windows Start Menu\n" +
                "- Enable Boot/Wake RGB persistence & UAC-free RAM control\n" +
                pawnNote + "\n" +
                "- Register clean uninstaller in Windows Installed Apps",
                "MSI RGB Controller Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Information);

            if (res != DialogResult.Yes) return;

            if (!Win32.IsAdmin())
            {
                Log("[INFO] Running system setup as Administrator...");
                Win32.RunAsAdmin("install", true);
            }
            else
            {
                string m;
                bool ok = AppInstaller.InstallToSystem(true, chkTrayStart.Checked, out m);
                Log((ok ? "[OK] " : "[ERR] ") + m);
            }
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
            byte modeByte = FanModeBytes[idx];
            string modeKey = FanModes[idx].Replace(" ", "");
            Act("Fans", modeByte != 0, modeKey, selectedColor);
        }

        void ApplyRamCustom()
        {
            int idx = Math.Max(0, cmbRamMode.SelectedIndex);
            byte modeByte = RamModeBytes[idx];
            string modeKey = RamModes[idx].Replace(" ", "");
            Act("RAM", modeByte != 0, modeKey, selectedColor);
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
            bool adm = Win32.IsAdmin(), task = BootTask.IsInstalled(), pawn = RamSmbus.IsPawnIoDriverInstalled(), trayAuto = BootTask.IsTrayAutostartEnabled();
            var st = RgbState.Load();
            suppressCheck = true;
            chkBoot.Checked = task;
            chkTrayStart.Checked = trayAuto;
            suppressCheck = false;

            btnSetup.Text = AppPaths.IsRunningFromInstallDir() ? "Uninstall..." : (AppInstaller.IsAppInstalled() ? "Update Install" : "Install Setup...");
            btnRamAux.Text = !pawn ? "Install PawnIO" : (adm ? "Rescan" : "Elevate");
            btnRamAux.BackColor = !pawn ? Color.FromArgb(165, 85, 30) : Color.FromArgb(95, 75, 35);

            if (!pawn)
            {
                lblBanner.Text = " [Setup Needed for RAM] Case Fans Ready. Click 'Install Setup...' or 'Install PawnIO'.";
                lblBanner.BackColor = Color.FromArgb(88, 48, 22);
                lblBanner.ForeColor = Color.FromArgb(255, 205, 120);
            }
            else if (adm)
            {
                lblBanner.Text = " [Administrator] Direct USB HID (Fans) + SMBus/PawnIO (RAM) Ready";
                lblBanner.BackColor = Color.FromArgb(24, 64, 42);
                lblBanner.ForeColor = Color.FromArgb(130, 240, 165);
            }
            else if (task)
            {
                lblBanner.Text = " [UAC-Free Mode] Fans (HID) + Elevated Task (RAM & Boot Persistence) Ready";
                lblBanner.BackColor = Color.FromArgb(26, 58, 76);
                lblBanner.ForeColor = Color.FromArgb(135, 225, 255);
            }
            else
            {
                lblBanner.Text = " [Portable Mode] Check 'Keep state across PC restarts' or click 'Install Setup...'.";
                lblBanner.BackColor = Color.FromArgb(78, 56, 20);
                lblBanner.ForeColor = Color.FromArgb(255, 215, 110);
            }

            string err; byte[] pkt = MsiHid.Read185(out err);
            bool fansOn = MsiHid.AreFansOn(pkt);
            lblFans.Text = MsiHid.GetStatus();
            lblRam.Text = !pawn ? "RAM RGB: PawnIO SMBus driver not installed yet."
                : (adm ? RamSmbus.GetStatus() : string.Format("Saved RAM State: {0} (#{1}) | Boot Task: {2}", st.RamMode, st.RamColor, task ? "ACTIVE (UAC-Free)" : "Not Installed"));

            using (var bmp = new Bitmap(16, 16))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                bool anyOn = fansOn || !st.RamMode.Equals("Off", StringComparison.OrdinalIgnoreCase);
                using (var b = new SolidBrush(anyOn ? selectedColor : Color.FromArgb(95, 100, 112)))
                using (var p = new Pen(Color.White, 1.2f))
                {
                    g.FillEllipse(b, 2, 2, 12, 12);
                    g.DrawEllipse(p, 2, 2, 12, 12);
                }
                IntPtr hIco = bmp.GetHicon();
                tray.Icon = Icon.FromHandle(hIco);
                if (hOldIcon != IntPtr.Zero) Win32.DestroyIcon(hOldIcon);
                hOldIcon = hIco;
            }
        }

        void Act(string target, bool on, string mode, Color c)
        {
            bool onb = chkOnboard.Checked, save = chkSave.Checked;
            byte br = (byte)trkBright.Value, spd = (byte)trkSpeed.Value;

            var st = RgbState.Load();
            st.IncludeOnboard = onb;
            st.FansBrightness = br;
            st.Speed = spd;

            if (target != "RAM")
            {
                st.FansMode = !on ? "Off" : mode;
                if (on && mode != "Restore") st.FansColor = ToHex(c);
            }
            if (target != "Fans")
            {
                st.RamMode = !on ? "Off" : (mode == "Restore" || mode == "RainbowWave" ? "Rainbow" : mode);
                if (on) st.RamColor = ToHex(c);
            }
            st.Save();

            if (target != "RAM")
            {
                string m;
                bool ok;
                if (!on) ok = MsiHid.SetPower(false, onb, save, out m);
                else if (mode == "Restore") ok = MsiHid.SetPower(true, onb, save, out m);
                else ok = MsiHid.ApplyEffect(RgbState.FanModeToByte(mode), c.R, c.G, c.B, br, spd, onb, save, out m);
                Log((ok ? "[OK] " : "[ERR] ") + m);
            }

            if (target != "Fans")
            {
                if (!RamSmbus.IsPawnIoDriverInstalled())
                {
                    Log("[WARN] PawnIO driver required for RAM RGB. Click 'Install PawnIO' or 'Install Setup...'.");
                }
                else if (!Win32.IsAdmin())
                {
                    if (BootTask.IsInstalled() && BootTask.TriggerNow())
                        Log("[OK] Applied RAM state (" + st.RamMode + ") via elevated task (UAC-free).");
                    else
                    {
                        Log("[INFO] Elevating for RAM SMBus...");
                        Win32.RunAsAdmin("apply-saved");
                    }
                }
                else
                {
                    string m;
                    byte ramModeByte = !on ? RamSmbus.MODE_OFF : RgbState.RamModeToByte(st.RamMode);
                    bool ok = RamSmbus.SetLighting(ramModeByte, c.R, c.G, c.B, spd, save, out m);
                    Log((ok ? "[OK] " : "[ERR] ") + m);
                }
            }
            RefreshStatus();
        }
    }

    // =========================================================================
    // 5. ENTRY POINT & CLI DISPATCHER
    // =========================================================================
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            AppPaths.MigrateLegacyFiles();

            if (args == null || args.Length == 0 || args[0].Equals("gui", StringComparison.OrdinalIgnoreCase))
            {
                RunGui(false);
                return 0;
            }

            string cmd = args[0].Trim().ToLowerInvariant().TrimStart('-', '/');
            if (cmd == "tray" || cmd == "minimized")
            {
                RunGui(true);
                return 0;
            }
            if (cmd == "apply-saved")
            {
                return ApplySaved();
            }

            Win32.EnsureCliConsole();
            return RunCli(cmd, args);
        }

        static void RunGui(bool minimized)
        {
            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\MSIRGBController_InstanceMutex", out createdNew))
            {
                var showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MSIRGBController_ShowEvent");
                if (!createdNew)
                {
                    if (!minimized) showEvt.Set();
                    return;
                }
                try { Win32.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new RgbForm(minimized, showEvt));
            }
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
            byte fanByte = RgbState.FanModeToByte(st.FansMode);
            if (!ParseHex(st.FansColor, out r, out g, out b)) { r = 255; g = 0; b = 0; }

            if (fanByte == MsiHid.MODE_OFF) MsiHid.SetPower(false, st.IncludeOnboard, true, out m);
            else if (fanByte == 0xFF) MsiHid.SetPower(true, st.IncludeOnboard, true, out m);
            else MsiHid.ApplyEffect(fanByte, r, g, b, (byte)st.FansBrightness, (byte)st.Speed, st.IncludeOnboard, true, out m);

            if (Win32.IsAdmin() && RamSmbus.IsPawnIoDriverInstalled())
            {
                byte ramByte = RgbState.RamModeToByte(st.RamMode);
                if (!ParseHex(st.RamColor, out r, out g, out b)) { r = 255; g = 0; b = 0; }
                for (int i = 0; i < 2; i++)
                {
                    if (RamSmbus.SetLighting(ramByte, r, g, b, (byte)st.Speed, true, out m)) break;
                    Thread.Sleep(500);
                }
            }
            return 0;
        }

        static int RunCli(string cmd, string[] args)
        {
            if (cmd == "help" || cmd == "?")
            {
                Console.WriteLine("");
                Console.WriteLine("MSI RGB Controller v1.1 - Standalone RAM & Case Fan RGB Control Tool");
                Console.WriteLine("Usage:");
                Console.WriteLine("  RgbControlTool.exe                  Open RGB Lighting GUI");
                Console.WriteLine("  RgbControlTool.exe tray             Start minimized in System Tray");
                Console.WriteLine("  RgbControlTool.exe install          Install to Program Files, Start Menu, PawnIO & Boot Task");
                Console.WriteLine("  RgbControlTool.exe uninstall        Uninstall from Windows cleanly");
                Console.WriteLine("  RgbControlTool.exe install-pawnio   Download & install signed PawnIO SMBus driver");
                Console.WriteLine("  RgbControlTool.exe off | on | toggle");
                Console.WriteLine("  RgbControlTool.exe fans-off | fans-on | ram-off | ram-on");
                Console.WriteLine("  RgbControlTool.exe color RRGGBB     Set both RAM & Case Fans to static hex color");
                Console.WriteLine("  RgbControlTool.exe install-startup  Enable Boot/Logon/Wake persistence task");
                Console.WriteLine("  RgbControlTool.exe remove-startup   Remove Boot/Logon/Wake persistence task");
                Console.WriteLine("  RgbControlTool.exe status           Display detected hardware & persistence status");
                return 0;
            }
            if (cmd == "status")
            {
                var s = RgbState.Load();
                Console.WriteLine(MsiHid.GetStatus());
                Console.WriteLine(RamSmbus.GetStatus());
                Console.WriteLine(string.Format("PawnIO Driver: {0} | Installed: {1} | Boot Task: {2} | Saved: Fans={3}, RAM={4}",
                    RamSmbus.IsPawnIoDriverInstalled() ? "INSTALLED" : "MISSING",
                    AppInstaller.IsAppInstalled() ? "YES" : "PORTABLE",
                    BootTask.IsInstalled() ? "ACTIVE" : "NONE",
                    s.FansMode, s.RamMode));
                return 0;
            }
            if (cmd == "install" || cmd == "setup")
            {
                if (!Win32.IsAdmin()) return Win32.RunAsAdmin("install", true) ? 0 : 1;
                string m; bool ok = AppInstaller.InstallToSystem(true, false, out m);
                Console.WriteLine((ok ? "[OK] " : "[ERROR] ") + m);
                return ok ? 0 : 1;
            }
            if (cmd == "uninstall")
            {
                if (!Win32.IsAdmin()) return Win32.RunAsAdmin("uninstall") ? 0 : 1;
                string m; bool ok = AppInstaller.UninstallFromSystem(out m);
                Console.WriteLine((ok ? "[OK] " : "[ERROR] ") + m);
                return ok ? 0 : 1;
            }
            if (cmd == "install-pawnio")
            {
                if (!Win32.IsAdmin()) return Win32.RunAsAdmin("install-pawnio", true) ? 0 : 1;
                string m; bool ok = AppInstaller.InstallPawnIoDriver(out m);
                Console.WriteLine((ok ? "[OK] " : "[ERROR] ") + m);
                return ok ? 0 : 1;
            }
            if (cmd == "install-startup" || cmd == "remove-startup")
            {
                if (!Win32.IsAdmin()) return Win32.RunAsAdmin(cmd, true) ? 0 : 1;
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
            if (doFans) { st.FansMode = (eff == "off" || eff == "disable") ? "Off" : (eff == "color" ? "Static" : (eff == "rainbow" ? "RainbowWave" : "Restore")); if (hex != null) st.FansColor = hex; }
            if (doRam) { st.RamMode = (eff == "off" || eff == "disable") ? "Off" : (eff == "color" ? "Static" : "Rainbow"); if (hex != null) st.RamColor = hex; }
            st.Save();

            bool noElev = Array.Exists(args, x => x.Equals("--no-elevate", StringComparison.OrdinalIgnoreCase));
            if (doRam && !Win32.IsAdmin() && !noElev)
            {
                if (doFans) ExecFans(eff, hex, (byte)st.FansBrightness, (byte)st.Speed, onb, save);
                if (BootTask.IsInstalled() && BootTask.TriggerNow()) { Console.WriteLine("[RAM OK] Applied via elevated task '" + BootTask.Name + "' (UAC-free)."); return 0; }
                Console.WriteLine("[INFO] Requesting Administrator privileges for RAM SMBus control...");
                return Win32.RunAsAdmin("\"" + string.Join("\" \"", args) + "\" --ram --no-elevate --auto-install-task") ? 0 : 1;
            }

            if (Win32.IsAdmin() && Array.Exists(args, x => x.Equals("--auto-install-task", StringComparison.OrdinalIgnoreCase)) && !BootTask.IsInstalled())
            {
                string tm; BootTask.Install(out tm);
            }

            int rc = 0;
            if (doFans && !ExecFans(eff, hex, (byte)st.FansBrightness, (byte)st.Speed, onb, save)) rc = 1;
            if (doRam && !ExecRam(eff, hex, (byte)st.Speed, save)) rc = 1;
            return rc;
        }

        static bool ExecFans(string cmd, string hex, byte br, byte spd, bool onb, bool save)
        {
            string m; byte r, g, b;
            bool ok = (cmd == "off" || cmd == "disable") ? MsiHid.SetPower(false, onb, save, out m)
                : ((cmd == "on" || cmd == "enable") ? MsiHid.SetPower(true, onb, save, out m)
                : (cmd == "rainbow" ? MsiHid.ApplyEffect(MsiHid.MODE_RAINBOW_WAVE, 255, 0, 0, br, spd, onb, save, out m)
                : (cmd == "color" && ParseHex(hex, out r, out g, out b) ? MsiHid.ApplyEffect(MsiHid.MODE_STATIC, r, g, b, br, spd, onb, save, out m) : !(m = "Invalid fan command.").Equals(""))));
            Console.WriteLine((ok ? "[FANS OK] " : "[FANS ERROR] ") + m);
            return ok;
        }

        static bool ExecRam(string cmd, string hex, byte spd, bool save)
        {
            string m; byte r, g, b;
            bool ok = (cmd == "off" || cmd == "disable") ? RamSmbus.SetLighting(RamSmbus.MODE_OFF, 0, 0, 0, spd, save, out m)
                : ((cmd == "on" || cmd == "enable" || cmd == "rainbow") ? RamSmbus.SetLighting(RamSmbus.MODE_RAINBOW, 255, 0, 0, spd, save, out m)
                : (cmd == "color" && ParseHex(hex, out r, out g, out b) ? RamSmbus.SetLighting(RamSmbus.MODE_STATIC, r, g, b, spd, save, out m) : !(m = "Invalid RAM command.").Equals("")));
            Console.WriteLine((ok ? "[RAM OK] " : "[RAM ERROR] ") + m);
            return ok;
        }
    }
}
