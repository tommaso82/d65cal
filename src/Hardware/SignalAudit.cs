// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace D65Cal {
    public class SignalAuditItem {
        public string Check;
        public string Value;
        public string Severity; // "ok", "warn", "fail"
        public string Detail;
    }

    public class SignalAuditResult {
        public string DisplayName = "";
        public int Width;
        public int Height;
        public int RefreshHz;
        public string OutputTech = "Sconosciuta";
        public int ColorEncoding = -1; // 0=RGB, 1=YCbCr444, 2=YCbCr422, 3=YCbCr420, 4=Intensity
        public int BitsPerChannel;
        public bool HdrSupported;
        public bool HdrEnabled;
        public bool WcgEnforced;
        public bool GammaRampReadable;
        public bool GammaRampLinear = true;
        public int GammaRampMaxDeviation;
        public string IccProfile = "";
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

        public string SummaryLine {
            get {
                return string.Format(CultureInfo.InvariantCulture,
                    "{0} · {1}×{2}@{3}Hz · {4} · {5} bpc · HDR {6} · LUT {7}",
                    string.IsNullOrEmpty(DisplayName) ? "Display" : DisplayName.Replace(@"\\.\DISPLAY", "Display "),
                    Width, Height, RefreshHz, ColorEncodingName, BitsPerChannel,
                    HdrEnabled ? "ON" : "OFF",
                    !GammaRampReadable ? "n/d" : (GammaRampLinear ? "1:1" : "ALTERATA"));
            }
        }
    }

    public static class SignalAudit {
        const uint QDC_ONLY_ACTIVE_PATHS = 2;
        const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
        const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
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
        struct RAMP {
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

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettingsEx(string deviceName, int modeNum, ref DEVMODE devMode, int flags);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateDC(string driver, string device, string output, IntPtr initData);

        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern bool GetDeviceGammaRamp(IntPtr hdc, ref RAMP lpRamp);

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

            // 2) Live encoding (RGB 4:4:4 vs YCbCr), bpc, HDR & ACM via DisplayConfigGetDeviceInfo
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
                        break;
                    }
                }
            }

            // 3) GPU Hardware Gamma Ramp (VCGT / Night Light check) + Active ICC Profile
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
                        res.IccProfile = sb.ToString().Trim();
                    }
                } finally {
                    DeleteDC(hdc);
                }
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
                    Detail = "Conversione RGB→YCbCr lato GPU. Per RGB 4:4:4 puro usa 4K 24/30 Hz (o 1080p 60 Hz) e 'Segnale di ingresso Plus' sul TV."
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

            // 2. HDR / bpc compatibility with active session
            if (sessionHdr) {
                if (r.HdrEnabled && r.BitsPerChannel >= 10) {
                    r.Items.Add(new SignalAuditItem {
                        Check = "HDR10 & Profondità",
                        Value = "HDR ON · " + r.BitsPerChannel + " bpc",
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
                        Value = "SDR · " + r.BitsPerChannel + " bpc",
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
                        Value = "ACM Windows attivo",
                        Severity = "warn",
                        Detail = "Gestione colore automatica (ACM) attiva in Windows: può alterare il gamut SDR."
                    });
                }
            }

            // 3. GPU LUT / VCGT / Night Light
            if (!r.GammaRampReadable) {
                r.Items.Add(new SignalAuditItem {
                    Check = "LUT GPU / VCGT",
                    Value = "Non leggibile",
                    Severity = "warn",
                    Detail = "Driver non espone GetDeviceGammaRamp: verifica manualmente che Luce Notturna e profili VCGT (DisplayCAL) siano spenti."
                });
            } else if (r.GammaRampLinear) {
                r.Items.Add(new SignalAuditItem {
                    Check = "LUT GPU / VCGT",
                    Value = "Lineare 1:1 (dev " + r.GammaRampMaxDeviation + ")",
                    Severity = "ok",
                    Detail = "Nessuna LUT VCGT, Luce Notturna o curva gamma software rilevata sulla GPU."
                });
            } else {
                r.Items.Add(new SignalAuditItem {
                    Check = "LUT GPU / VCGT",
                    Value = "NON LINEARE (dev " + r.GammaRampMaxDeviation + ")",
                    Severity = "fail",
                    Detail = "Rilevata alterazione sulla Gamma Ramp GPU (profilo VCGT/DisplayCAL, Luce Notturna o f.lux). Disattiva prima di calibrare il TV!"
                });
            }

            // 4. ICC Profile
            string iccFile = string.IsNullOrEmpty(r.IccProfile) ? "" : Path.GetFileName(r.IccProfile);
            bool isNeutralIcc = string.IsNullOrEmpty(iccFile) ||
                iccFile.IndexOf("sRGB", StringComparison.OrdinalIgnoreCase) >= 0;
            if (isNeutralIcc) {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = string.IsNullOrEmpty(iccFile) ? "Default sistema" : iccFile,
                    Severity = "ok",
                    Detail = "Profilo colore neutro (nessun profilo ICC personalizzato attivo)."
                });
            } else {
                r.Items.Add(new SignalAuditItem {
                    Check = "Profilo ICC",
                    Value = iccFile,
                    Severity = "warn",
                    Detail = "Profilo ICC personalizzato associato allo schermo: su Windows (specie se contiene tag MHC2/VCGT) può alterare i colori."
                });
            }

            // 5. Physical Resolution & Refresh
            r.Items.Add(new SignalAuditItem {
                Check = "Uscita Fisica",
                Value = string.Format(CultureInfo.InvariantCulture, "{0}×{1} @ {2} Hz", r.Width, r.Height, r.RefreshHz),
                Severity = "ok",
                Detail = "Usa i test visivi '4:4:4 (1px)' e 'Clipping (0–255)' per confermare 1:1 pixel mapping e allineamento Full/Limited sul TV."
            });
        }
    }
}
