// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace D65Cal {
    public class SignalAuditItem {
        public string Check;
        public string Value;
        public string Severity; // "ok", "warn", "fail"
        public string Detail;
    }

    public class IccInspection {
        public bool FileReadable;
        public bool ValidHeader;
        public bool HasVcgt;
        public bool HasMhc2;
        public bool HasMs00;
        public bool Ms00HasCalibration;
        public bool HasCicp;
        public List<string> NotableTags = new List<string>();
    }

    public class SignalAuditResult {
        public string DisplayName = "";
        public int Width;
        public int Height;
        public int RefreshHz;
        public string OutputTech = "Sconosciuta";
        public int ColorEncoding = -1; // 0=RGB, 1=YCbCr444, 2=YCbCr422, 3=YCbCr420, 4=Intensity
        public int BitsPerChannel;
        public bool UsedColorInfoV2;
        public int ActiveColorMode = -1; // V2: 0=SDR, 1=WCG/ACM, 2=HDR
        public bool HdrSupported;
        public bool HdrEnabled;
        public bool WcgEnforced;
        public bool GammaRampReadable;
        public bool GammaRampLinear = true;
        public int GammaRampMaxDeviation;
        public bool IccQuerySucceeded;
        public string IccProfile = "";
        public IccInspection IccInfo = new IccInspection();
        public bool NightLightKnown;
        public bool NightLightEnabled;
        public bool WcsCalibrationKnown;
        public bool WcsCalibrationEnabled;
        public List<string> ActiveLutLockers = new List<string>();
        public List<SignalAuditItem> Items = new List<SignalAuditItem>();

        public string ColorEncodingName {
            get {
                switch (ColorEncoding) {
                    case 0: return "RGB 4:4:4";
                    case 1: return "YCbCr 4:4:4";
                    case 2: return "YCbCr 4:2:2";
                    case 3: return "YCbCr 4:2:0";
                    case 4: return "Intensity";
                    default: return "Sconosciuto";
                }
            }
        }

        public bool IsRgb444 { get { return ColorEncoding == 0; } }
        public bool AllOk { get { return Items.Count > 0 && Items.All(i => i.Severity == "ok"); } }
        public bool HasFail { get { return Items.Any(i => i.Severity == "fail"); } }
        public bool HasWarn { get { return Items.Any(i => i.Severity == "warn"); } }

        public string SummaryLine {
            get {
                string nl = !NightLightKnown ? "n/d" : (NightLightEnabled ? "ON!" : "OFF");
                string iccTag = IccInfo != null && IccInfo.HasMhc2 ? "MHC2!"
                    : (IccInfo != null && IccInfo.HasVcgt ? "VCGT!"
                    : (IccInfo != null && IccInfo.HasMs00 && IccInfo.Ms00HasCalibration ? "MS00!"
                    : (IccQuerySucceeded ? "OK" : "n/d")));
                string wcs = !WcsCalibrationKnown ? "" : (WcsCalibrationEnabled ? " · WCS ON" : "");
                string lck = ActiveLutLockers != null && ActiveLutLockers.Count > 0 ? (" · Sospetti:" + string.Join(",", ActiveLutLockers)) : "";
                return string.Format(CultureInfo.InvariantCulture,
                    "{0} · {1}×{2}@{3}Hz · {4} · {5} bpc · HDR {6} · LUT {7} · NL {8} · ICC {9}{10}{11}",
                    string.IsNullOrEmpty(DisplayName) ? "Display" : DisplayName.Replace(@"\\.\DISPLAY", "Display "),
                    Width, Height, RefreshHz, ColorEncodingName, BitsPerChannel,
                    HdrEnabled ? "ON" : (WcgEnforced ? "ACM" : "OFF"),
                    !GammaRampReadable ? "n/d" : (GammaRampLinear ? "1:1" : "ALTERATA"),
                    nl, iccTag, wcs, lck);
            }
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "display", DisplayName },
                { "width", Width },
                { "height", Height },
                { "refreshHz", RefreshHz },
                { "outputTech", OutputTech },
                { "colorEncoding", ColorEncodingName },
                { "bitsPerChannel", BitsPerChannel },
                { "colorInfoApi", UsedColorInfoV2 ? "ADVANCED_COLOR_INFO_2" : "ADVANCED_COLOR_INFO" },
                { "hdrEnabled", HdrEnabled },
                { "wcgEnforced", WcgEnforced },
                { "gammaRampReadable", GammaRampReadable },
                { "gammaRampLinear", GammaRampLinear },
                { "gammaRampMaxDev", GammaRampMaxDeviation },
                { "nightLightKnown", NightLightKnown },
                { "nightLightEnabled", NightLightEnabled },
                { "wcsCalibrationKnown", WcsCalibrationKnown },
                { "wcsCalibrationEnabled", WcsCalibrationEnabled },
                { "activeLutLockers", ActiveLutLockers != null ? ActiveLutLockers.ToArray() : new string[0] },
                { "iccQuerySucceeded", IccQuerySucceeded },
                { "iccProfile", string.IsNullOrEmpty(IccProfile) ? "" : Path.GetFileName(IccProfile) },
                { "iccHasVcgt", IccInfo != null && IccInfo.HasVcgt },
                { "iccHasMhc2", IccInfo != null && IccInfo.HasMhc2 },
                { "iccHasMs00", IccInfo != null && IccInfo.HasMs00 },
                { "iccMs00HasCalibration", IccInfo != null && IccInfo.Ms00HasCalibration },
                { "iccHasCicp", IccInfo != null && IccInfo.HasCicp },
                { "allOk", AllOk },
                { "hasFail", HasFail },
                { "summary", SummaryLine },
                { "items", Items.Select(i => new Dictionary<string, object> {
                    { "check", i.Check }, { "value", i.Value }, { "severity", i.Severity }, { "detail", i.Detail }
                }).ToList() }
            };
        }
    }

    public static class SignalAudit {
        internal static bool SupportsHdrV2(uint flags) { return (flags & (1u << 4)) != 0; }
        const uint QDC_ONLY_ACTIVE_PATHS = 2;
        const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
        const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
        const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2 = 15;
        const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential)]
        struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        struct PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

        [StructLayout(LayoutKind.Sequential)]
        struct PATH_TARGET_INFO {
            public LUID adapterId; public uint id; public uint modeInfoIdx;
            public uint outputTechnology; public uint rotation; public uint scaling;
            public uint rNum; public uint rDen; public uint scanLineOrdering;
            public int targetAvailable; public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PATH_INFO { public PATH_SOURCE_INFO sourceInfo; public PATH_TARGET_INFO targetInfo; public uint flags; }

        [StructLayout(LayoutKind.Sequential)]
        struct MODE_INFO {
            public uint infoType; public uint id; public LUID adapterId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 12)] public uint[] data;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DEVICE_INFO_HEADER { public int type; public uint size; public LUID adapterId; public uint id; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SOURCE_DEVICE_NAME {
            public DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ADVANCED_COLOR_INFO {
            public DEVICE_INFO_HEADER header;
            public uint value;
            public int colorEncoding;
            public uint bitsPerColorChannel;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ADVANCED_COLOR_INFO_2 {
            public DEVICE_INFO_HEADER header;
            public uint value;
            public int colorEncoding;
            public uint bitsPerColorChannel;
            public int activeColorMode; // 0=SDR, 1=WCG/ACM, 2=HDR
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RAMP {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Red;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Green;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Blue;
        }

        [DllImport("user32.dll")]
        static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] PATH_INFO[] pathArray,
            ref uint numModeInfoArrayElements, [Out] MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        static extern int DisplayConfigGetDeviceInfo(ref SOURCE_DEVICE_NAME requestPacket);

        [DllImport("user32.dll")]
        static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR_INFO requestPacket);

        [DllImport("user32.dll")]
        static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR_INFO_2 requestPacket);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettingsEx(string deviceName, int modeNum, ref DEVMODE devMode, int flags);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr CreateDC(string driver, string device, string output, IntPtr initData);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        internal static extern bool GetDeviceGammaRamp(IntPtr hdc, ref RAMP lpRamp);

        [DllImport("gdi32.dll")]
        internal static extern bool SetDeviceGammaRamp(IntPtr hdc, ref RAMP lpRamp);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetICMProfile(IntPtr hdc, ref uint lpcbName, StringBuilder lpszFilename);

        [DllImport("mscms.dll", SetLastError = true)]
        static extern bool WcsGetCalibrationManagementState(out bool isEnabled);

        static string OutputTechName(uint tech) {
            switch (tech) {
                case 5: return "HDMI";
                case 10: return "DisplayPort";
                case 11: return "DisplayPort (Embedded)";
                case 4: return "DVI";
                case 0: return "VGA";
                case 15: return "Internal";
                default: return "Uscita #" + tech;
            }
        }

        static uint ReadBE32(byte[] b, int off) {
            return ((uint)b[off] << 24) | ((uint)b[off + 1] << 16) | ((uint)b[off + 2] << 8) | b[off + 3];
        }

        // Pure binary ICC tag parser (ICC.1): verifies 'acsp' header and scans tag table for vcgt, MHC2, MS00 (Microsoft WCS), cicp.
        public static IccInspection ParseIccBytes(byte[] data) {
            var info = new IccInspection();
            if (data == null || data.Length < 132) return info;
            info.FileReadable = true;
            if (data[36] != 'a' || data[37] != 'c' || data[38] != 's' || data[39] != 'p') {
                return info;
            }
            info.ValidHeader = true;
            uint tagCount = ReadBE32(data, 128);
            if (tagCount > 1024) tagCount = 1024;
            int maxEntries = Math.Min((int)tagCount, (data.Length - 132) / 12);
            for (int i = 0; i < maxEntries; i++) {
                int off = 132 + i * 12;
                string sig = Encoding.ASCII.GetString(data, off, 4);
                if (string.Equals(sig, "vcgt", StringComparison.OrdinalIgnoreCase)) {
                    info.HasVcgt = true;
                    if (!info.NotableTags.Contains("vcgt")) info.NotableTags.Add("vcgt");
                } else if (string.Equals(sig, "MHC2", StringComparison.OrdinalIgnoreCase)) {
                    info.HasMhc2 = true;
                    if (!info.NotableTags.Contains("MHC2")) info.NotableTags.Add("MHC2");
                } else if (string.Equals(sig, "MS00", StringComparison.OrdinalIgnoreCase)) {
                    info.HasMs00 = true;
                    if (!info.NotableTags.Contains("MS00")) info.NotableTags.Add("MS00");
                    uint tOff = ReadBE32(data, off + 4);
                    uint tLen = ReadBE32(data, off + 8);
                    if (tOff >= 132 && tLen >= 32 && tOff + tLen <= (uint)data.Length) {
                        int scanStart = (int)tOff;
                        int scanLen = (int)Math.Min(tLen, 65536u);
                        // Microsoft WCS MS00 embeds UTF-16LE XML (ColorDeviceModel / Calibration / OneDimensionLut)
                        string xml = Encoding.Unicode.GetString(data, scanStart, scanLen - (scanLen & 1));
                        if (xml.IndexOf("OneDimensionLut", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            xml.IndexOf("Calibration", StringComparison.OrdinalIgnoreCase) >= 0) {
                            info.Ms00HasCalibration = true;
                        }
                    }
                } else if (string.Equals(sig, "cicp", StringComparison.OrdinalIgnoreCase)) {
                    info.HasCicp = true;
                    if (!info.NotableTags.Contains("cicp")) info.NotableTags.Add("cicp");
                }
            }
            return info;
        }

        static readonly string[] KnownLutLockerNames = {
            "CPKeeper",
            "ColorProfileKeeper",
            "DisplayCAL-apply-profiles",
            "dispcalGUI-apply-profiles",
            "flux",
            "lutmanager",
            "GammaPanel",
            "novideo_srgb",
            "MonitorCalibrationWizard"
        };

        // Pure helper: identifies known background LUT-enforcement tools from a list of running process names.
        // Presence is treated as a SUSPECT (potential interference), never proof of active LUT modification by itself.
        public static List<string> DetectLutLockers(IEnumerable<string> processNames) {
            var found = new List<string>();
            if (processNames == null) return found;
            foreach (string raw in processNames) {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string name = raw.Trim();
                foreach (string known in KnownLutLockerNames) {
                    if (string.Equals(name, known, StringComparison.OrdinalIgnoreCase)) {
                        if (!found.Contains(known, StringComparer.OrdinalIgnoreCase)) found.Add(known);
                    }
                }
            }
            return found;
        }

        public static List<string> FindActiveLutLockers() {
            try {
                var names = Process.GetProcesses().Select(p => {
                    try { return p.ProcessName; } catch { return ""; }
                }).ToList();
                return DetectLutLockers(names);
            } catch {
                return new List<string>();
            }
        }

        static bool? ReadWcsCalibrationState() {
            try {
                bool enabled;
                if (WcsGetCalibrationManagementState(out enabled)) return enabled;
            } catch { }
            return null;
        }

        public static IccInspection InspectIccFile(string path) {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new IccInspection();
            try {
                byte[] bytes = File.ReadAllBytes(path);
                return ParseIccBytes(bytes);
            } catch {
                return new IccInspection();
            }
        }

        // Pure parser for Windows 10/11 CloudStore bluelightreductionstate binary blob (read-only).
        // Looks for the second CloudStore header (43 42 01 00): enabled state carries 0x10 0x00 immediately after it.
        public static bool? ParseNightLightBytes(byte[] data) {
            if (data == null || data.Length < 25) return null;
            int secondHdr = -1;
            for (int i = 4; i <= data.Length - 6; i++) {
                if (data[i] == 0x43 && data[i + 1] == 0x42 && data[i + 2] == 0x01 && data[i + 3] == 0x00) {
                    secondHdr = i;
                    break;
                }
            }
            if (secondHdr < 0 || secondHdr + 5 >= data.Length) return null;
            // In Windows 10/11 CloudStore schema: enabled inserts the 2-byte boolean marker [0x10, 0x00] right after the second 43 42 01 00 header.
            if (data[secondHdr + 4] == 0x10 && data[secondHdr + 5] == 0x00) return true;
            return false;
        }

        static bool? ReadNightLightState() {
            string[] paths = {
                @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate",
                @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\Cache\DefaultAccount\$$windows.data.bluelightreduction.bluelightreductionstate\Current"
            };
            foreach (string path in paths) {
                try {
                    using (var key = Registry.CurrentUser.OpenSubKey(path, false)) {
                        if (key == null) continue;
                        var data = key.GetValue("Data") as byte[];
                        var parsed = ParseNightLightBytes(data);
                        if (parsed.HasValue) return parsed;
                    }
                } catch { }
            }
            return null;
        }

        // Pure helper: checks whether a 3x256 GPU gamma ramp matches linear identity (zero VCGT / Night Light alteration).
        // Windows drivers represent identity either as i*257 (0..65535) or i*256 (0..65280).
        public static bool AnalyzeRamp(ushort[] red, ushort[] green, ushort[] blue, out int maxDeviation) {
            maxDeviation = 0;
            if (red == null || green == null || blue == null || red.Length != 256 || green.Length != 256 || blue.Length != 256) {
                return false;
            }
            int dev257 = 0;
            int dev256 = 0;
            for (int i = 0; i < 256; i++) {
                int id257 = i * 257;
                int id256 = i << 8;
                dev257 = Math.Max(dev257, Math.Abs(red[i] - id257));
                dev257 = Math.Max(dev257, Math.Abs(green[i] - id257));
                dev257 = Math.Max(dev257, Math.Abs(blue[i] - id257));
                dev256 = Math.Max(dev256, Math.Abs(red[i] - id256));
                dev256 = Math.Max(dev256, Math.Abs(green[i] - id256));
                dev256 = Math.Max(dev256, Math.Abs(blue[i] - id256));
            }
            maxDeviation = Math.Min(dev257, dev256);
            return maxDeviation <= 128;
        }

        // Compares an active audit against a session baseline to detect mid-calibration pipeline drift.
        public static string DetectDrift(SignalAuditResult baseline, SignalAuditResult current) {
            if (baseline == null || current == null) return "";
            if (current.HdrEnabled != baseline.HdrEnabled) {
                return "Stato HDR Windows cambiato (" + (baseline.HdrEnabled ? "ON→OFF" : "OFF→ON") + ")";
            }
            if (current.Width != baseline.Width || current.Height != baseline.Height || current.RefreshHz != baseline.RefreshHz) {
                return string.Format(CultureInfo.InvariantCulture, "Modalità video cambiata ({0}×{1}@{2}Hz → {3}×{4}@{5}Hz)",
                    baseline.Width, baseline.Height, baseline.RefreshHz, current.Width, current.Height, current.RefreshHz);
            }
            if (current.ColorEncoding != baseline.ColorEncoding || current.BitsPerChannel != baseline.BitsPerChannel) {
                return "Formato pixel/bpc cambiato (" + baseline.ColorEncodingName + " " + baseline.BitsPerChannel + "bpc → " +
                    current.ColorEncodingName + " " + current.BitsPerChannel + "bpc)";
            }
            if (!baseline.NightLightEnabled && current.NightLightKnown && current.NightLightEnabled) {
                return "Luce Notturna Windows si è attivata durante la sessione";
            }
            if (baseline.GammaRampLinear && current.GammaRampReadable && !current.GammaRampLinear && !current.HdrEnabled) {
                return "LUT GPU / VCGT alterata durante la sessione (dev " + current.GammaRampMaxDeviation + ")";
            }
            if (!(baseline.IccInfo != null && baseline.IccInfo.HasMhc2) && current.IccInfo != null && current.IccInfo.HasMhc2) {
                return "Profilo ICC con tag MHC2 attivato durante la sessione";
            }
            return "";
        }

        public static SignalAuditResult Inspect(string deviceName, bool sessionHdr) {
            var res = new SignalAuditResult();
            var screen = DisplayInfo.FindScreen(deviceName);
            res.DisplayName = screen.DeviceName;
            res.Width = screen.Bounds.Width;
            res.Height = screen.Bounds.Height;

            // 1) Physical mode & refresh rate via EnumDisplaySettingsEx
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
            if (EnumDisplaySettingsEx(res.DisplayName, ENUM_CURRENT_SETTINGS, ref dm, 0)) {
                res.Width = dm.dmPelsWidth;
                res.Height = dm.dmPelsHeight;
                res.RefreshHz = dm.dmDisplayFrequency;
            }

            // 2) Live encoding (RGB 4:4:4 vs YCbCr), bpc, HDR & ACM via DisplayConfigGetDeviceInfo (V2 on Win11 24H2+ with Win10 fallback)
            uint np, nm;
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm) == 0 && np > 0) {
                var paths = new PATH_INFO[np];
                var modes = new MODE_INFO[nm];
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) == 0) {
                    for (int i = 0; i < np; i++) {
                        var srcName = new SOURCE_DEVICE_NAME();
                        srcName.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                        srcName.header.size = (uint)Marshal.SizeOf(typeof(SOURCE_DEVICE_NAME));
                        srcName.header.adapterId = paths[i].sourceInfo.adapterId;
                        srcName.header.id = paths[i].sourceInfo.id;
                        if (DisplayConfigGetDeviceInfo(ref srcName) != 0) continue;
                        if (!string.Equals(srcName.viewGdiDeviceName, res.DisplayName, StringComparison.OrdinalIgnoreCase)) continue;

                        res.OutputTech = OutputTechName(paths[i].targetInfo.outputTechnology);

                        bool gotV2 = false;
                        var ac2 = new ADVANCED_COLOR_INFO_2();
                        ac2.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2;
                        ac2.header.size = (uint)Marshal.SizeOf(typeof(ADVANCED_COLOR_INFO_2));
                        ac2.header.adapterId = paths[i].targetInfo.adapterId;
                        ac2.header.id = paths[i].targetInfo.id;
                        if (DisplayConfigGetDeviceInfo(ref ac2) == 0 && ac2.bitsPerColorChannel >= 6 && ac2.bitsPerColorChannel <= 16 && ac2.activeColorMode >= 0 && ac2.activeColorMode <= 2) {
                            gotV2 = true;
                            res.UsedColorInfoV2 = true;
                            res.ActiveColorMode = ac2.activeColorMode;
                            res.HdrSupported = SupportsHdrV2(ac2.value);
                            res.HdrEnabled = ac2.activeColorMode == 2;
                            res.WcgEnforced = ac2.activeColorMode == 1;
                            res.ColorEncoding = ac2.colorEncoding;
                            res.BitsPerChannel = (int)ac2.bitsPerColorChannel;
                        }

                        if (!gotV2) {
                            var ac = new ADVANCED_COLOR_INFO();
                            ac.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
                            ac.header.size = (uint)Marshal.SizeOf(typeof(ADVANCED_COLOR_INFO));
                            ac.header.adapterId = paths[i].targetInfo.adapterId;
                            ac.header.id = paths[i].targetInfo.id;
                            if (DisplayConfigGetDeviceInfo(ref ac) == 0) {
                                res.HdrSupported = (ac.value & 1) != 0;
                                res.HdrEnabled = (ac.value & 2) != 0;
                                res.WcgEnforced = (ac.value & 4) != 0;
                                res.ColorEncoding = ac.colorEncoding;
                                res.BitsPerChannel = (int)ac.bitsPerColorChannel;
                            }
                        }
                        break;
                    }
                }
            }

            // 3) GPU Hardware Gamma Ramp + Active ICC Profile (binary VCGT / MHC2 / CICP tag scan)
            IntPtr hdc = CreateDC(res.DisplayName, null, null, IntPtr.Zero);
            if (hdc != IntPtr.Zero) {
                try {
                    var ramp = new RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                    if (GetDeviceGammaRamp(hdc, ref ramp)) {
                        res.GammaRampReadable = true;
                        int dev;
                        res.GammaRampLinear = AnalyzeRamp(ramp.Red, ramp.Green, ramp.Blue, out dev);
                        res.GammaRampMaxDeviation = dev;
                    }
                    uint bufLen = 512;
                    var sb = new StringBuilder((int)bufLen);
                    if (GetICMProfile(hdc, ref bufLen, sb)) {
                        res.IccQuerySucceeded = true;
                        res.IccProfile = sb.ToString().Trim();
                        if (!string.IsNullOrEmpty(res.IccProfile)) {
                            res.IccInfo = InspectIccFile(res.IccProfile);
                        }
                    }
                } finally {
                    DeleteDC(hdc);
                }
            }

            // 4) Windows Night Light state (read-only CloudStore registry inspection)
            var nl = ReadNightLightState();
            if (nl.HasValue) {
                res.NightLightKnown = true;
                res.NightLightEnabled = nl.Value;
            }

            // 5) Windows WCS Calibration Management state (read-only mscms.dll)
            var wcs = ReadWcsCalibrationState();
            if (wcs.HasValue) {
                res.WcsCalibrationKnown = true;
                res.WcsCalibrationEnabled = wcs.Value;
            }

            // 6) Suspect background LUT-management processes (read-only process list; suspect only, not proof of interference)
            res.ActiveLutLockers = FindActiveLutLockers();

            Evaluate(res, sessionHdr);
            return res;
        }

        // Pure evaluator: turns raw hardware diagnostics into actionable OK / WARN / FAIL items.
        public static void Evaluate(SignalAuditResult r, bool sessionHdr) {
            r.Items.Clear();

            // 1. Chroma / Color Encoding
            if (r.ColorEncoding == 0) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Formato Pixel",
                    Value = "RGB 4:4:4 (" + r.OutputTech + ")",
                    Severity = "ok",
                    Detail = "Uscita RGB 4:4:4 pura, nessun sottocampionamento cromatico."
                });
            } else if (r.ColorEncoding == 1 || r.ColorEncoding == 2) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Formato Pixel",
                    Value = r.ColorEncodingName + " (" + r.OutputTech + ")",
                    Severity = "warn",
                    Detail = "Conversione RGB→YCbCr lato GPU. Accettabile in HDR10 su HDMI 2.0 (4:2:2 10bpc), ma per RGB 4:4:4 puro usa 4K 24/30 Hz o 1080p 60 Hz."
                });
            } else if (r.ColorEncoding == 3) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Formato Pixel",
                    Value = "YCbCr 4:2:0 (" + r.OutputTech + ")",
                    Severity = "fail",
                    Detail = "Sottocampionamento 4:2:0 attivo (spesso indica HDMI 1.4 / 'Segnale di ingresso Plus' spento sul TV)."
                });
            } else {
                r.Items.Add(new SignalAuditItem {
                    Check = "Formato Pixel",
                    Value = r.ColorEncodingName,
                    Severity = "warn",
                    Detail = "Impossibile determinare l'encoding colore dal driver."
                });
            }

            // 2. HDR / ACM / bpc compatibility with active session
            string apiNote = r.UsedColorInfoV2 ? " (API Win11 V2)" : "";
            if (sessionHdr) {
                if (r.HdrEnabled && r.BitsPerChannel >= 10) {
                    r.Items.Add(new SignalAuditItem {
                        Check = "HDR10 & Profondità",
                        Value = "HDR ON · " + r.BitsPerChannel + " bpc" + apiNote,
                        Severity = "ok",
                        Detail = "Pipeline HDR10 10-bit pronta per misure PQ ST.2084."
                    });
                } else if (r.HdrEnabled && r.BitsPerChannel < 10) {
                    r.Items.Add(new SignalAuditItem {
                        Check = "HDR10 & Profondità",
                        Value = "HDR ON · " + r.BitsPerChannel + " bpc (dithering!)",
                        Severity = "fail",
                        Detail = "HDR attivo ma uscita a " + r.BitsPerChannel + " bpc (banda HDMI 2.0 satura a 4K 60 Hz 4:4:4). Imposta 30/24 Hz (RGB 10 bpc) o YCbCr 4:2:2 10 bpc."
                    });
                } else {
                    r.Items.Add(new SignalAuditItem {
                        Check = "HDR10 & Profondità",
                        Value = "HDR OFF · " + r.BitsPerChannel + " bpc",
                        Severity = "fail",
                        Detail = r.HdrSupported
                            ? "Attiva 'Usa HDR' in Impostazioni Schermo Windows per la sessione HDR10."
                            : "HDR non esposto dal TV/EDID: attiva 'Segnale di ingresso Plus' / HDMI UHD Color sulla porta HDMI del TV."
                    });
                }
            } else {
                if (!r.HdrEnabled && !r.WcgEnforced) {
                    r.Items.Add(new SignalAuditItem {
                        Check = "SDR & Profondità",
                        Value = "SDR · " + r.BitsPerChannel + " bpc" + apiNote,
                        Severity = "ok",
                        Detail = "Windows in SDR puro senza rimappatura ACM/HDR."
                    });
                } else if (r.HdrEnabled) {
                    r.Items.Add(new SignalAuditItem {
                        Check = "SDR & Profondità",
                        Value = "HDR ON (conflitto SDR!)",
                        Severity = "fail",
                        Detail = "Disattiva 'Usa HDR' in Windows prima di misurare o calibrare in SDR."
                    });
                } else {
                    r.Items.Add(new SignalAuditItem {
                        Check = "SDR & Profondità",
                        Value = "ACM / WCG Windows attivo",
                        Severity = "warn",
                        Detail = "Gestione colore automatica (ACM/WCG) attiva in Windows: può rimappare il gamut SDR."
                    });
                }
            }

            // 3. Windows Night Light (explicit check — catches DWM pipeline even in HDR!)
            if (r.NightLightKnown && r.NightLightEnabled) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Luce Notturna",
                    Value = "ATTIVA (Windows)",
                    Severity = "fail",
                    Detail = "Luce Notturna Windows attiva: altera la temperatura colore via DWM (anche in HDR senza toccare la Gamma Ramp). Spegnila prima di calibrare!"
                });
            } else if (r.NightLightKnown) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Luce Notturna",
                    Value = "Spenta",
                    Severity = "ok",
                    Detail = "Luce Notturna Windows disattivata."
                });
            } else {
                r.Items.Add(new SignalAuditItem {
                    Check = "Luce Notturna",
                    Value = "Non verificabile",
                    Severity = "warn",
                    Detail = "Chiave stato Luce Notturna non presente: verifica manualmente che Luce Notturna e f.lux siano spenti."
                });
            }

            // 4. GPU LUT / VCGT Gamma Ramp (with explicit HDR pipeline caveat)
            if (r.HdrEnabled) {
                r.Items.Add(new SignalAuditItem {
                    Check = "LUT GPU (GDI)",
                    Value = !r.GammaRampReadable ? "N/A in HDR" : (r.GammaRampLinear ? "Lineare (GDI · HDR attivo)" : "NON LINEARE (dev " + r.GammaRampMaxDeviation + ")"),
                    Severity = (!r.GammaRampReadable || r.GammaRampLinear) ? "ok" : "warn",
                    Detail = "In HDR Windows usa la pipeline moderna (MHC2/DWM) invece della Gamma Ramp GDI. Verifica i semafori Profilo ICC (MHC2) e Luce Notturna."
                });
            } else if (!r.GammaRampReadable) {
                r.Items.Add(new SignalAuditItem {
                    Check = "LUT GPU / VCGT",
                    Value = "Non leggibile",
                    Severity = "warn",
                    Detail = "Driver non espone GetDeviceGammaRamp: verifica manualmente che profili VCGT (DisplayCAL) e f.lux siano spenti."
                });
            } else if (r.GammaRampLinear) {
                r.Items.Add(new SignalAuditItem {
                    Check = "LUT GPU / VCGT",
                    Value = "Lineare 1:1 (dev " + r.GammaRampMaxDeviation + ")",
                    Severity = "ok",
                    Detail = "Nessuna curva gamma software (VCGT/dccw/f.lux) rilevata sulla Gamma Ramp GPU."
                });
            } else {
                r.Items.Add(new SignalAuditItem {
                    Check = "LUT GPU / VCGT",
                    Value = "NON LINEARE (dev " + r.GammaRampMaxDeviation + ")",
                    Severity = "fail",
                    Detail = "Rilevata alterazione sulla Gamma Ramp GPU (profilo VCGT/DisplayCAL, dccw o f.lux). Disattiva 'Usa calibrazione schermo di Windows' in colorcpl!"
                });
            }

            // 5. Binary ICC Profile Tag Inspection (VCGT / MHC2 / CICP)
            string iccFile = string.IsNullOrEmpty(r.IccProfile) ? "" : Path.GetFileName(r.IccProfile);
            var icc = r.IccInfo ?? new IccInspection();
            if (!r.IccQuerySucceeded) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = "Non verificabile (GDI)",
                    Severity = "warn",
                    Detail = "GetICMProfile non ha risposto per questo schermo: controlla manualmente colorcpl."
                });
            } else if (string.IsNullOrEmpty(iccFile)) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = "Nessuno (default)",
                    Severity = "ok",
                    Detail = "Nessun profilo ICC associato allo schermo."
                });
            } else if (icc.HasMhc2) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile + " [MHC2]",
                    Severity = "fail",
                    Detail = "Il profilo contiene il tag MHC2 (calibrazione hardware Windows/HDR): altera attivamente i colori in uscita! Rimuovilo in colorcpl prima di calibrare il TV."
                });
            } else if (icc.HasVcgt) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile + " [vcgt]",
                    Severity = "fail",
                    Detail = "Il profilo contiene il tag VCGT (LUT gamma software): può alterare bilanciamento RGB e gamma! Rimuovilo in colorcpl prima di calibrare."
                });
            } else if (icc.HasMs00 && icc.Ms00HasCalibration) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile + " [MS00 · WCS]",
                    Severity = "fail",
                    Detail = "Il profilo contiene il tag Microsoft WCS MS00 con curva di calibrazione (es. dccw.exe): può alterare la LUT di Windows! Rimuovilo in colorcpl o disattiva la calibrazione Windows."
                });
            } else if (icc.FileReadable && icc.ValidHeader) {
                bool stdName = iccFile.IndexOf("sRGB", StringComparison.OrdinalIgnoreCase) >= 0;
                string extra = (icc.HasMs00 ? " [MS00]" : "") + (icc.HasCicp ? " [cicp]" : "");
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile + extra + " (no VCGT/MHC2)",
                    Severity = (stdName && !icc.HasCicp && !icc.HasMs00) ? "ok" : "warn",
                    Detail = (stdName && !icc.HasCicp && !icc.HasMs00)
                        ? "Profilo standard verificato a livello binario: nessun tag VCGT, MHC2 o MS00 presente."
                        : "Profilo ICC personalizzato (nessun tag VCGT/MHC2/MS00-cal rilevato, ma app color-managed/ACM potrebbero usarlo)."
                });
            } else {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile + " (non ispezionato)",
                    Severity = "warn",
                    Detail = "Impossibile leggere i tag binari del profilo ICC: verifica manualmente in colorcpl."
                });
            }

            // 6. Windows WCS Calibration Management state
            if (r.WcsCalibrationKnown && r.WcsCalibrationEnabled) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Calibrazione WCS",
                    Value = "ATTIVA (Windows)",
                    Severity = "warn",
                    Detail = "'Usa calibrazione schermo di Windows' è attivo in colorcpl (Avanzate): Windows può applicare curve VCGT/MS00 sulla LUT."
                });
            } else if (r.WcsCalibrationKnown) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Calibrazione WCS",
                    Value = "Disattivata",
                    Severity = "ok",
                    Detail = "Gestione calibrazione schermo di Windows (WCS) disattivata."
                });
            }

            // 7. Suspect background LUT tools (distinguish SUSPECT from confirmed runtime interference!)
            if (r.ActiveLutLockers != null && r.ActiveLutLockers.Count > 0) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Software LUT (sospetti)",
                    Value = "Rilevati: " + string.Join(", ", r.ActiveLutLockers),
                    Severity = "warn",
                    Detail = "Processo noto in esecuzione (sospetto, non prova di interferenza attiva). Se blocca la LUT (es. Lock profile), disattivalo prima di misurare: D65Cal verificherà la stabilità della LUT prima e dopo ogni singola replica."
                });
            }

            // 8. Physical Resolution & Refresh
            r.Items.Add(new SignalAuditItem {
                Check = "Uscita Fisica",
                Value = string.Format(CultureInfo.InvariantCulture, "{0}×{1} @ {2} Hz", r.Width, r.Height, r.RefreshHz),
                Severity = "ok",
                Detail = "Usa i test visivi '4:4:4 (1px)' e 'Clipping (0–255)' per confermare 1:1 pixel mapping e allineamento Full/Limited sul TV."
            });
        }
    }

    public class GpuLutRecoveryData {
        public string DisplayName = "";
        public string TimestampUtc = "";
        public int[] Red;
        public int[] Green;
        public int[] Blue;

        public bool IsValid {
            get {
                return !string.IsNullOrWhiteSpace(DisplayName) &&
                    Red != null && Green != null && Blue != null &&
                    Red.Length == 256 && Green.Length == 256 && Blue.Length == 256;
            }
        }
    }

    // Opt-in SDR-only crash-safe temporary 1:1 GPU Gamma Ramp guard (fail-closed):
    // 1) Refuses HDR sessions completely (Windows HDR uses DWM/MHC2, GDI gamma ramp is undefined in HDR).
    // 2) Persists original ramp + monitor identity atomically to gpu-lut-recovery.json BEFORE calling SetDeviceGammaRamp.
    // 3) Fail-closed on init: if linearization cannot be applied or verified via readback, restores & verifies original
    //    (keeping gpu-lut-recovery.json if restore cannot be verified!) and throws so measurement never proceeds silently.
    // 4) Provides VerifyStillLinear() before and after EVERY probe replica to catch external interference (e.g. CPKeeper).
    // 5) Verifies original ramp restoration via readback in Dispose() before deleting gpu-lut-recovery.json.
    public sealed class GpuLutGuard : IDisposable {
        public const string RecoveryFileName = "gpu-lut-recovery.json";

        readonly string displayName;
        readonly string recoveryPath;
        readonly Action<string> log;
        readonly bool enforceLinear;
        SignalAudit.RAMP originalRamp;
        bool hasBaseline;
        bool hasBackup;
        bool disposed;

        public bool EnforceLinear { get { return enforceLinear; } }
        public bool HasBaseline { get { return hasBaseline; } }
        public bool Active { get; private set; }
        public bool VerifiedLinear { get; private set; }
        public bool WasAlreadyLinear { get; private set; }
        public int InitialDeviation { get; private set; }
        public int VerifiedLinearDeviation { get; private set; }
        public bool InterferenceDetected { get; private set; }
        public string InterferenceDetail { get; private set; }
        public bool RestoreAttempted { get; private set; }
        public bool RestoreVerified { get; private set; }
        public int RestoreDiff { get; private set; }
        public string StatusMessage { get; private set; }

        public static string SerializeRecovery(GpuLutRecoveryData data) {
            return new JavaScriptSerializer().Serialize(data);
        }

        public static GpuLutRecoveryData ParseRecovery(string json) {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try {
                var d = new JavaScriptSerializer().Deserialize<GpuLutRecoveryData>(json);
                return d != null && d.IsValid ? d : null;
            } catch {
                return null;
            }
        }

        public static GpuLutRecoveryData LoadPendingRecovery(string customPath = null) {
            string path = string.IsNullOrEmpty(customPath) ? Local.PathOf(RecoveryFileName) : customPath;
            if (!File.Exists(path)) return null;
            try {
                return ParseRecovery(File.ReadAllText(path));
            } catch {
                return null;
            }
        }

        public static void DiscardPendingRecovery(string customPath = null) {
            string path = string.IsNullOrEmpty(customPath) ? Local.PathOf(RecoveryFileName) : customPath;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            try { if (File.Exists(path + ".prev")) File.Delete(path + ".prev"); } catch { }
        }

        static IntPtr OpenDisplayDc(string devName) {
            IntPtr hdc = SignalAudit.CreateDC("DISPLAY", devName, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) hdc = SignalAudit.CreateDC(devName, null, null, IntPtr.Zero);
            return hdc;
        }

        static SignalAudit.RAMP BuildLinearRamp(bool mult257) {
            var r = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
            for (int i = 0; i < 256; i++) {
                ushort v = (ushort)(mult257 ? i * 257 : (i << 8));
                r.Red[i] = v;
                r.Green[i] = v;
                r.Blue[i] = v;
            }
            return r;
        }

        static SignalAudit.RAMP FromRecoveryData(GpuLutRecoveryData d) {
            var r = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
            for (int i = 0; i < 256; i++) {
                r.Red[i] = (ushort)Math.Max(0, Math.Min(65535, d.Red[i]));
                r.Green[i] = (ushort)Math.Max(0, Math.Min(65535, d.Green[i]));
                r.Blue[i] = (ushort)Math.Max(0, Math.Min(65535, d.Blue[i]));
            }
            return r;
        }

        static GpuLutRecoveryData ToRecoveryData(string displayName, SignalAudit.RAMP r) {
            var d = new GpuLutRecoveryData {
                DisplayName = displayName,
                TimestampUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Red = new int[256],
                Green = new int[256],
                Blue = new int[256]
            };
            for (int i = 0; i < 256; i++) {
                d.Red[i] = r.Red[i];
                d.Green[i] = r.Green[i];
                d.Blue[i] = r.Blue[i];
            }
            return d;
        }

        static bool RampEquals(SignalAudit.RAMP a, SignalAudit.RAMP b, out int maxDiff) {
            maxDiff = 0;
            for (int i = 0; i < 256; i++) {
                maxDiff = Math.Max(maxDiff, Math.Abs(a.Red[i] - b.Red[i]));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.Green[i] - b.Green[i]));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.Blue[i] - b.Blue[i]));
            }
            return maxDiff <= 256;
        }

        static bool TryRestoreAndVerify(IntPtr hdc, SignalAudit.RAMP target, out int diff) {
            diff = 9999;
            if (!SignalAudit.SetDeviceGammaRamp(hdc, ref target)) return false;
            var check = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
            if (!SignalAudit.GetDeviceGammaRamp(hdc, ref check)) return false;
            return RampEquals(target, check, out diff);
        }

        public static bool RestorePendingRecovery(out string message, string customPath = null) {
            string path = string.IsNullOrEmpty(customPath) ? Local.PathOf(RecoveryFileName) : customPath;
            var data = LoadPendingRecovery(path);
            if (data == null) {
                message = "Nessun file di ripristino LUT GPU valido trovato.";
                return false;
            }
            var ramp = FromRecoveryData(data);
            IntPtr hdc = OpenDisplayDc(data.DisplayName);
            if (hdc == IntPtr.Zero) {
                message = "Impossibile aprire il contesto grafico per " + data.DisplayName + ".";
                return false;
            }
            try {
                int diff;
                bool verified = TryRestoreAndVerify(hdc, ramp, out diff);
                if (verified) {
                    DiscardPendingRecovery(path);
                    message = "LUT GPU originale ripristinata e verificata su " + data.DisplayName + " (diff " + diff + ").";
                    return true;
                }
                message = "ATTENZIONE: ripristino LUT GPU su " + data.DisplayName + " non confermato dal readback (diff " + diff + "). Il file " + RecoveryFileName + " è stato conservato.";
                return false;
            } finally {
                SignalAudit.DeleteDC(hdc);
            }
        }

        public static string BuildAuditOnlySummary(SignalAuditResult audit, bool sessionHdr) {
            if (sessionHdr) return "LUT GPU (GDI): non gestita in HDR10 (pipeline DWM/MHC2).";
            if (audit == null || !audit.GammaRampReadable) return "LUT GPU: originale di sistema non leggibile (LUT 1:1 temporanea disattiva).";
            return audit.GammaRampLinear
                ? string.Format(CultureInfo.InvariantCulture, "LUT GPU: originale di sistema già lineare 1:1 (dev {0}).", audit.GammaRampMaxDeviation)
                : string.Format(CultureInfo.InvariantCulture, "LUT GPU: originale di sistema NON LINEARE (dev {0} · LUT 1:1 temporanea disattiva).", audit.GammaRampMaxDeviation);
        }

        public GpuLutGuard(string deviceName, bool sessionHdr, Action<string> logger = null, string customRecoveryPath = null, bool enforceLinearMode = true) {
            log = logger;
            enforceLinear = enforceLinearMode;
            recoveryPath = string.IsNullOrEmpty(customRecoveryPath) ? Local.PathOf(RecoveryFileName) : customRecoveryPath;
            InterferenceDetail = "";
            if (sessionHdr) {
                if (enforceLinear) {
                    throw new InvalidOperationException("LUT GPU 1:1 temporanea non consentita in HDR (usare solo in SDR).");
                }
                StatusMessage = "LUT GPU (GDI): non applicabile in HDR10 (pipeline DWM/MHC2).";
                return;
            }
            var scr = DisplayInfo.FindScreen(deviceName);
            displayName = scr.DeviceName;

            IntPtr hdc = OpenDisplayDc(displayName);
            if (hdc == IntPtr.Zero) {
                if (enforceLinear) {
                    throw new InvalidOperationException("LUT GPU 1:1 richiesta ma impossibile aprire il contesto GDI per " + displayName + ".");
                }
                StatusMessage = "LUT GPU: contesto GDI non disponibile per baseline su " + displayName + ".";
                if (log != null) log(StatusMessage);
                return;
            }
            try {
                originalRamp = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                if (!SignalAudit.GetDeviceGammaRamp(hdc, ref originalRamp)) {
                    if (enforceLinear) {
                        throw new InvalidOperationException("LUT GPU 1:1 richiesta ma il driver non espone GetDeviceGammaRamp su " + displayName + ". Sessione interrotta per evitare misure con LUT ignota.");
                    }
                    StatusMessage = "LUT GPU: GetDeviceGammaRamp non esposto dal driver su " + displayName + " (baseline non monitorabile).";
                    if (log != null) log(StatusMessage);
                    return;
                }
                hasBaseline = true;
                int origDev;
                bool origIsLinear = SignalAudit.AnalyzeRamp(originalRamp.Red, originalRamp.Green, originalRamp.Blue, out origDev);
                InitialDeviation = origDev;
                WasAlreadyLinear = origIsLinear;

                if (!enforceLinear) {
                    VerifiedLinear = origIsLinear;
                    VerifiedLinearDeviation = origDev;
                    StatusMessage = origIsLinear
                        ? string.Format(CultureInfo.InvariantCulture, "LUT GPU: baseline di sistema lineare 1:1 su {0} (dev {1}) · monitorata prima/dopo ogni replica.", displayName, origDev)
                        : string.Format(CultureInfo.InvariantCulture, "LUT GPU: baseline di sistema NON LINEARE su {0} (dev {1}) · stabilità monitorata prima/dopo ogni replica.", displayName, origDev);
                    if (log != null) log(StatusMessage);
                    return;
                }

                if (origIsLinear) {
                    VerifiedLinearDeviation = origDev;
                    VerifiedLinear = true;
                    StatusMessage = "LUT GPU già lineare 1:1 (dev " + origDev + "): nessuna modifica necessaria (monitorata prima/dopo ogni replica).";
                    if (log != null) log(StatusMessage);
                    return;
                }

                // Persist original ramp BEFORE writing linear ramp so even a hard crash/init failure can recover!
                Local.VerifiedOverwrite(recoveryPath, SerializeRecovery(ToRecoveryData(displayName, originalRamp)));
                hasBackup = true;

                var lin257 = BuildLinearRamp(true);
                bool applied = SignalAudit.SetDeviceGammaRamp(hdc, ref lin257);
                if (!applied) {
                    var lin256 = BuildLinearRamp(false);
                    applied = SignalAudit.SetDeviceGammaRamp(hdc, ref lin256);
                }
                if (!applied) {
                    // Keep backup unless readback proves the ramp remained untouched!
                    var cur = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                    int unchangedDiff = 9999;
                    bool untouched = SignalAudit.GetDeviceGammaRamp(hdc, ref cur) && RampEquals(originalRamp, cur, out unchangedDiff);
                    if (untouched) { DiscardPendingRecovery(recoveryPath); hasBackup = false; }
                    string err = "LUT GPU 1:1 richiesta ma SetDeviceGammaRamp è stato rifiutato dal driver su " + displayName +
                        (untouched ? "." : " (backup " + RecoveryFileName + " conservato per sicurezza).");
                    if (log != null) log("ERRORE · " + err);
                    throw new InvalidOperationException(err);
                }

                // Immediate readback verification: confirm driver truly applied the linear LUT (fail-closed!)
                var check = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                int checkDev = 9999;
                bool readOk = SignalAudit.GetDeviceGammaRamp(hdc, ref check);
                bool isLin = readOk && SignalAudit.AnalyzeRamp(check.Red, check.Green, check.Blue, out checkDev);
                if (!isLin) {
                    int rDiff;
                    bool restored = TryRestoreAndVerify(hdc, originalRamp, out rDiff);
                    if (restored) { DiscardPendingRecovery(recoveryPath); hasBackup = false; }
                    string err = string.Format(CultureInfo.InvariantCulture,
                        "LUT GPU 1:1 richiesta ma non confermata dal readback su {0} (dev {1}). Sessione interrotta per evitare misure falsate{2}",
                        displayName, checkDev,
                        restored ? " (LUT originale ripristinata e verificata)." : " (ATTENZIONE: backup " + RecoveryFileName + " conservato!).");
                    if (log != null) log("ERRORE · " + err);
                    throw new InvalidOperationException(err);
                }

                Active = true;
                VerifiedLinear = true;
                VerifiedLinearDeviation = checkDev;
                StatusMessage = string.Format(CultureInfo.InvariantCulture,
                    "LUT GPU 1:1 temporanea attiva e verificata su {0} (dev {1}→{2}; backup crash-safe salvato).",
                    displayName, origDev, checkDev);
                if (log != null) log(StatusMessage);
            } finally {
                SignalAudit.DeleteDC(hdc);
            }
        }

        // Pure helper: evaluates whether a live gamma ramp matches expected state (linear 1:1 OR unchanged baseline).
        public static bool CheckRampMatchesExpected(bool enforceLinearMode, ushort[] baselineR, ushort[] baselineG, ushort[] baselineB,
            ushort[] currentR, ushort[] currentG, ushort[] currentB, out int measuredDeviation) {
            if (enforceLinearMode) {
                return SignalAudit.AnalyzeRamp(currentR, currentG, currentB, out measuredDeviation);
            }
            measuredDeviation = 0;
            if (baselineR == null || baselineG == null || baselineB == null ||
                currentR == null || currentG == null || currentB == null ||
                baselineR.Length != 256 || currentR.Length != 256) {
                return false;
            }
            for (int i = 0; i < 256; i++) {
                measuredDeviation = Math.Max(measuredDeviation, Math.Abs(baselineR[i] - currentR[i]));
                measuredDeviation = Math.Max(measuredDeviation, Math.Abs(baselineG[i] - currentG[i]));
                measuredDeviation = Math.Max(measuredDeviation, Math.Abs(baselineB[i] - currentB[i]));
            }
            return measuredDeviation <= 256;
        }

        // Checks live Gamma Ramp immediately before/after every single probe replica (both 1:1 enforced AND baseline modes).
        // Never tries to fight external tools by rewriting the ramp; instead flags confirmed interference to halt cleanly.
        public string VerifyStillLinear(string stageContext) {
            if (!hasBaseline || disposed) return "";
            if (enforceLinear && !VerifiedLinear) return "";
            IntPtr hdc = OpenDisplayDc(displayName);
            if (hdc == IntPtr.Zero) {
                return RecordInterference("Impossibile verificare la LUT GPU (" + stageContext + "): contesto GDI non disponibile.");
            }
            try {
                var cur = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                if (!SignalAudit.GetDeviceGammaRamp(hdc, ref cur)) {
                    return RecordInterference("Impossibile leggere la LUT GPU (" + stageContext + "): misura invalidata.");
                }
                int drift;
                bool ok = CheckRampMatchesExpected(enforceLinear,
                    originalRamp.Red, originalRamp.Green, originalRamp.Blue,
                    cur.Red, cur.Green, cur.Blue, out drift);
                if (!ok) {
                    var suspects = SignalAudit.FindActiveLutLockers();
                    string suspectNote = suspects.Count > 0
                        ? " Possibile responsabile rilevato in esecuzione: " + string.Join(", ", suspects) + " — disattivalo o mettilo in pausa prima di ripetere."
                        : " Verifica che nessun gestore profili (es. CPKeeper, DisplayCAL, f.lux o Windows Calibration Loader) stia modificando la LUT.";
                    string detail = enforceLinear
                        ? string.Format(CultureInfo.InvariantCulture,
                            "INTERFERENZA LUT ACCERTATA ({0}): la Gamma Ramp di {1} è stata modificata esternamente durante la sessione (dev 0→{2}). Misura invalidata e sessione sospesa.{3}",
                            stageContext, displayName, drift, suspectNote)
                        : string.Format(CultureInfo.InvariantCulture,
                            "VARIAZIONE LUT ACCERTATA ({0}): la Gamma Ramp di {1} è cambiata rispetto alla baseline di sessione (diff {2}). Misura invalidata e sessione sospesa.{3}",
                            stageContext, displayName, drift, suspectNote);
                    return RecordInterference(detail);
                }
                return "";
            } finally {
                SignalAudit.DeleteDC(hdc);
            }
        }

        string RecordInterference(string msg) {
            InterferenceDetected = true;
            InterferenceDetail = msg;
            if (log != null) log(msg);
            return msg;
        }

        public string BuildSessionSummary() {
            if (InterferenceDetected) {
                string rest = !RestoreAttempted ? "nessun ripristino necessario"
                    : (RestoreVerified ? string.Format(CultureInfo.InvariantCulture, "ripristino originale VERIFICATO (diff {0})", RestoreDiff)
                    : string.Format(CultureInfo.InvariantCulture, "ripristino NON confermato (diff {0}; {1} conservato)", RestoreDiff, RecoveryFileName));
                return "LUT GPU: INTERFERENZA ACCERTATA — " + InterferenceDetail + " · " + rest;
            }
            if (!hasBaseline) {
                return StatusMessage ?? "LUT GPU: non monitorabile via GDI.";
            }
            if (!enforceLinear) {
                return WasAlreadyLinear
                    ? string.Format(CultureInfo.InvariantCulture, "LUT GPU: originale di sistema lineare 1:1 (dev {0}) · stabilità verificata prima e dopo ogni replica.", InitialDeviation)
                    : string.Format(CultureInfo.InvariantCulture, "LUT GPU: originale di sistema NON LINEARE (dev {0} · LUT 1:1 temporanea disattiva) · stabilità rispetto alla baseline verificata prima e dopo ogni replica.", InitialDeviation);
            }
            if (WasAlreadyLinear) {
                return string.Format(CultureInfo.InvariantCulture,
                    "LUT GPU: 1:1 nativa di sistema (dev {0}) · verificata prima e dopo ogni replica.", InitialDeviation);
            }
            string restoreState = !RestoreAttempted
                ? "ripristino in attesa"
                : (RestoreVerified
                    ? string.Format(CultureInfo.InvariantCulture, "ripristino originale VERIFICATO (diff {0})", RestoreDiff)
                    : string.Format(CultureInfo.InvariantCulture, "ripristino NON confermato (diff {0}; file {1} conservato)", RestoreDiff, RecoveryFileName));
            return string.Format(CultureInfo.InvariantCulture,
                "LUT GPU: 1:1 temporanea applicata e verificata prima e dopo ogni replica (dev {0}→{1}) · {2}.",
                InitialDeviation, VerifiedLinearDeviation, restoreState);
        }

        public void Dispose() {
            if (disposed) return;
            disposed = true;
            if (!Active || !hasBackup) return;
            RestoreAttempted = true;
            IntPtr hdc = OpenDisplayDc(displayName);
            if (hdc != IntPtr.Zero) {
                try {
                    int diff;
                    bool verified = TryRestoreAndVerify(hdc, originalRamp, out diff);
                    RestoreVerified = verified;
                    RestoreDiff = diff;
                    if (verified) {
                        DiscardPendingRecovery(recoveryPath);
                        if (log != null) log(string.Format(CultureInfo.InvariantCulture,
                            "LUT GPU originale ripristinata e verificata su {0} (diff {1}).", displayName, diff));
                    } else if (log != null) {
                        log(string.Format(CultureInfo.InvariantCulture,
                            "ATTENZIONE: ripristino LUT GPU NON verificato su {0} (diff {1}); file di ripristino mantenuto ({2}).",
                            displayName, diff, RecoveryFileName));
                    }
                } finally {
                    SignalAudit.DeleteDC(hdc);
                }
            } else if (log != null) {
                log("ATTENZIONE: impossibile aprire GDI per ripristinare la LUT GPU su " + displayName + "; file di ripristino mantenuto (" + RecoveryFileName + ").");
            }
            Active = false;
        }
    }
}
