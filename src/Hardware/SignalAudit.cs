// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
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
                string iccTag = IccInfo != null && IccInfo.HasMhc2 ? "MHC2!" : (IccInfo != null && IccInfo.HasVcgt ? "VCGT!" : (IccQuerySucceeded ? "OK" : "n/d"));
                return string.Format(CultureInfo.InvariantCulture,
                    "{0} · {1}×{2}@{3}Hz · {4} · {5} bpc · HDR {6} · LUT {7} · NL {8} · ICC {9}",
                    string.IsNullOrEmpty(DisplayName) ? "Display" : DisplayName.Replace(@"\\.\DISPLAY", "Display "),
                    Width, Height, RefreshHz, ColorEncodingName, BitsPerChannel,
                    HdrEnabled ? "ON" : (WcgEnforced ? "ACM" : "OFF"),
                    !GammaRampReadable ? "n/d" : (GammaRampLinear ? "1:1" : "ALTERATA"),
                    nl, iccTag);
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
                { "iccQuerySucceeded", IccQuerySucceeded },
                { "iccProfile", string.IsNullOrEmpty(IccProfile) ? "" : Path.GetFileName(IccProfile) },
                { "iccHasVcgt", IccInfo != null && IccInfo.HasVcgt },
                { "iccHasMhc2", IccInfo != null && IccInfo.HasMhc2 },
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

        // Pure binary ICC tag parser (ICC.1): verifies 'acsp' header and scans tag table for vcgt, MHC2, cicp.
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
                } else if (string.Equals(sig, "cicp", StringComparison.OrdinalIgnoreCase)) {
                    info.HasCicp = true;
                    if (!info.NotableTags.Contains("cicp")) info.NotableTags.Add("cicp");
                }
            }
            return info;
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
                            res.HdrSupported = (ac2.value & 16) != 0 || (ac2.value & 1) != 0;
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
            } else if (icc.FileReadable && icc.ValidHeader) {
                bool stdName = iccFile.IndexOf("sRGB", StringComparison.OrdinalIgnoreCase) >= 0;
                string extra = icc.HasCicp ? " [cicp]" : "";
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile + extra + " (no VCGT/MHC2)",
                    Severity = (stdName && !icc.HasCicp) ? "ok" : "warn",
                    Detail = (stdName && !icc.HasCicp)
                        ? "Profilo standard verificato a livello binario: nessun tag VCGT o MHC2 presente."
                        : "Profilo ICC personalizzato (nessun tag VCGT/MHC2 rilevato, ma app color-managed/ACM potrebbero usarlo)."
                });
            } else {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile + " (non ispezionato)",
                    Severity = "warn",
                    Detail = "Impossibile leggere i tag binari del profilo ICC: verifica manualmente in colorcpl."
                });
            }

            // 6. Physical Resolution & Refresh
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

    // Opt-in SDR-only crash-safe temporary 1:1 GPU Gamma Ramp guard:
    // 1) Refuses HDR sessions completely (Windows HDR uses DWM/MHC2, GDI gamma ramp is undefined in HDR).
    // 2) Persists original ramp + monitor identity atomically to gpu-lut-recovery.json BEFORE calling SetDeviceGammaRamp.
    // 3) Verifies via immediate GetDeviceGammaRamp readback that the driver actually accepted the 1:1 ramp.
    // 4) Restores original ramp in Dispose() and detects crash leftovers on next app startup.
    public sealed class GpuLutGuard : IDisposable {
        public const string RecoveryFileName = "gpu-lut-recovery.json";

        readonly string displayName;
        readonly string recoveryPath;
        readonly Action<string> log;
        SignalAudit.RAMP originalRamp;
        bool hasBackup;
        bool disposed;

        public bool Active { get; private set; }
        public bool VerifiedLinear { get; private set; }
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

        public static bool RestorePendingRecovery(out string message, string customPath = null) {
            string path = string.IsNullOrEmpty(customPath) ? Local.PathOf(RecoveryFileName) : customPath;
            var data = LoadPendingRecovery(path);
            if (data == null) {
                message = "Nessun file di ripristino LUT GPU valido trovato.";
                return false;
            }
            var ramp = FromRecoveryData(data);
            IntPtr hdc = SignalAudit.CreateDC(data.DisplayName, null, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) {
                message = "Impossibile aprire il contesto grafico per " + data.DisplayName + ".";
                return false;
            }
            try {
                if (!SignalAudit.SetDeviceGammaRamp(hdc, ref ramp)) {
                    message = "Il driver GPU ha rifiutato SetDeviceGammaRamp su " + data.DisplayName + ".";
                    return false;
                }
                var check = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                int diff = 0;
                bool readOk = SignalAudit.GetDeviceGammaRamp(hdc, ref check) && RampEquals(ramp, check, out diff);
                DiscardPendingRecovery(path);
                message = readOk
                    ? "LUT GPU originale ripristinata e verificata su " + data.DisplayName + " (diff " + diff + ")."
                    : "LUT GPU originale inviata a " + data.DisplayName + " (readback non confermato dal driver).";
                return true;
            } finally {
                SignalAudit.DeleteDC(hdc);
            }
        }

        public GpuLutGuard(string deviceName, bool sessionHdr, Action<string> logger = null, string customRecoveryPath = null) {
            log = logger;
            recoveryPath = string.IsNullOrEmpty(customRecoveryPath) ? Local.PathOf(RecoveryFileName) : customRecoveryPath;
            if (sessionHdr) {
                throw new InvalidOperationException("LUT GPU 1:1 temporanea non consentita in HDR (usare solo in SDR).");
            }
            var scr = DisplayInfo.FindScreen(deviceName);
            displayName = scr.DeviceName;

            IntPtr hdc = SignalAudit.CreateDC(displayName, null, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) {
                StatusMessage = "Impossibile accedere a GDI per " + displayName + ": LUT non modificata.";
                if (log != null) log(StatusMessage);
                return;
            }
            try {
                originalRamp = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                if (!SignalAudit.GetDeviceGammaRamp(hdc, ref originalRamp)) {
                    StatusMessage = "Driver non espone GetDeviceGammaRamp su " + displayName + ": LUT non modificata.";
                    if (log != null) log(StatusMessage);
                    return;
                }
                int origDev;
                if (SignalAudit.AnalyzeRamp(originalRamp.Red, originalRamp.Green, originalRamp.Blue, out origDev)) {
                    VerifiedLinear = true;
                    StatusMessage = "LUT GPU già lineare 1:1 (dev " + origDev + "): nessuna modifica necessaria.";
                    if (log != null) log(StatusMessage);
                    return;
                }

                // Persist original ramp BEFORE writing linear ramp so even a hard crash/power loss can recover!
                Local.VerifiedOverwrite(recoveryPath, SerializeRecovery(ToRecoveryData(displayName, originalRamp)));
                hasBackup = true;

                var lin257 = BuildLinearRamp(true);
                bool applied = SignalAudit.SetDeviceGammaRamp(hdc, ref lin257);
                if (!applied) {
                    var lin256 = BuildLinearRamp(false);
                    applied = SignalAudit.SetDeviceGammaRamp(hdc, ref lin256);
                }
                if (!applied) {
                    DiscardPendingRecovery(recoveryPath);
                    hasBackup = false;
                    StatusMessage = "ATTENZIONE: il driver GPU ha rifiutato SetDeviceGammaRamp su " + displayName + " (LUT non modificata).";
                    if (log != null) log(StatusMessage);
                    return;
                }

                // Immediate readback verification: confirm driver truly applied the linear LUT
                var check = new SignalAudit.RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                int checkDev = 9999;
                bool readOk = SignalAudit.GetDeviceGammaRamp(hdc, ref check);
                bool isLin = readOk && SignalAudit.AnalyzeRamp(check.Red, check.Green, check.Blue, out checkDev);
                if (!isLin) {
                    // Driver accepted call but ignored/overrode ramp -> restore original cleanly & warn
                    try { SignalAudit.SetDeviceGammaRamp(hdc, ref originalRamp); } catch { }
                    DiscardPendingRecovery(recoveryPath);
                    hasBackup = false;
                    StatusMessage = "ATTENZIONE: readback LUT fallito (dev " + checkDev + ") — il driver/Windows blocca la LUT temporanea.";
                    if (log != null) log(StatusMessage);
                    return;
                }

                Active = true;
                VerifiedLinear = true;
                StatusMessage = string.Format(CultureInfo.InvariantCulture,
                    "LUT GPU 1:1 temporanea attiva e verificata su {0} (dev {1}→{2}; backup crash-safe salvato).",
                    displayName, origDev, checkDev);
                if (log != null) log(StatusMessage);
            } finally {
                SignalAudit.DeleteDC(hdc);
            }
        }

        public void Dispose() {
            if (disposed) return;
            disposed = true;
            if (!Active || !hasBackup) return;
            IntPtr hdc = SignalAudit.CreateDC(displayName, null, null, IntPtr.Zero);
            if (hdc != IntPtr.Zero) {
                try {
                    if (SignalAudit.SetDeviceGammaRamp(hdc, ref originalRamp)) {
                        DiscardPendingRecovery(recoveryPath);
                        if (log != null) log("LUT GPU originale ripristinata su " + displayName + ".");
                    } else if (log != null) {
                        log("ATTENZIONE: ripristino LUT GPU rifiutato dal driver; file di ripristino mantenuto (" + RecoveryFileName + ").");
                    }
                } finally {
                    SignalAudit.DeleteDC(hdc);
                }
            }
            Active = false;
        }
    }
}
