// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace D65Cal {
    public class LocalPrefs {
        public const string NoneCorrectionSentinel = "NONE";
        public const string GammaModeBt1886 = "BT1886";
        public const string GammaModePower = "Power";
        public string TvIp = "192.168.1.100";
        public string CorrectionPath = "";
        public string Spyder2024CorrectionPath = "";
        public string Spyder2024Technology = "l";
        public string SdrGammaMode = "";
        public double SdrGammaValue = Setup.DefaultCustomGamma;
        public string PatternSource = "Dx11";
        public int DlnaPort = 8765;
        public int DlnaOsdSettleMs = 4000;
        public int DlnaRelTimeMarginMs = 500;
        public int DlnaFallbackBufferMs = 4000;
        public string DlnaHlgSignaling = "VuiAribStdB67";
        public string FfmpegPath = "";
        public string BackgroundMode = "Black";
        public bool WindowBorderGuard = false;
        public double HlgNominalPeak = 1000.0;
        public bool HlgAutoGamma = true;
        public double HlgGammaOverride = 1.2;

        public PatternSourceKind ResolvePatternSource() {
            return string.Equals((PatternSource ?? "").Trim(), "Dlna", StringComparison.OrdinalIgnoreCase)
                ? PatternSourceKind.Dlna : PatternSourceKind.Dx11;
        }

        public HlgSignalingMode ResolveHlgSignaling() {
            return string.Equals((DlnaHlgSignaling ?? "").Trim(), "DvbCompatAtcSei", StringComparison.OrdinalIgnoreCase)
                ? HlgSignalingMode.DvbCompatAtcSei : HlgSignalingMode.VuiAribStdB67;
        }

        public PatternBackgroundMode ResolveBackgroundMode() {
            PatternBackgroundMode mode;
            if (!string.IsNullOrWhiteSpace(BackgroundMode) && Enum.TryParse(BackgroundMode.Trim(), true, out mode)
                && Enum.IsDefined(typeof(PatternBackgroundMode), mode)) {
                return mode;
            }
            return PatternBackgroundMode.Black;
        }

        public void ApplyTo(Setup s) {
            if (s == null) return;
            s.PatternSource = ResolvePatternSource();
            s.DlnaPort = (DlnaPort >= 1024 && DlnaPort <= 65535) ? DlnaPort : 8765;
            s.DlnaOsdSettleMs = Math.Max(0, Math.Min(30000, DlnaOsdSettleMs));
            s.DlnaRelTimeMarginMs = Math.Max(0, Math.Min(10000, DlnaRelTimeMarginMs));
            s.DlnaFallbackBufferMs = Math.Max(500, Math.Min(20000, DlnaFallbackBufferMs));
            s.DlnaHlgSignaling = ResolveHlgSignaling();
            s.FfmpegPath = FfmpegPath ?? "";
            s.BackgroundMode = ResolveBackgroundMode();
            s.Constant = s.BackgroundMode == PatternBackgroundMode.ConstantAplSignal
                || s.BackgroundMode == PatternBackgroundMode.ConstantAplLinear;
            s.WindowBorderGuard = WindowBorderGuard;
            s.HlgNominalPeak = (HlgNominalPeak >= 100.0 && HlgNominalPeak <= 10000.0 && !double.IsNaN(HlgNominalPeak) && !double.IsInfinity(HlgNominalPeak))
                ? HlgNominalPeak : 1000.0;
            s.HlgAutoGamma = HlgAutoGamma;
            s.HlgGammaOverride = (double.IsNaN(HlgGammaOverride) || double.IsInfinity(HlgGammaOverride) || HlgGammaOverride <= 0.0)
                ? 1.2 : Science.Clamp(HlgGammaOverride, 0.80, 2.00);
            if (string.IsNullOrWhiteSpace(s.DlnaTvIp) && !string.IsNullOrWhiteSpace(TvIp)) {
                s.DlnaTvIp = TvIp.Trim();
            }
        }

        public double ResolveSdrGamma() {
            if (string.Equals((SdrGammaMode ?? "").Trim(), GammaModePower, StringComparison.OrdinalIgnoreCase)) {
                return Setup.ClampCustomGamma(SdrGammaValue);
            }
            return 0.0; // BT.1886 default (also preserves backward compatibility with legacy config-local.json)
        }

        public double ResolveCustomGammaValue() {
            return Setup.ClampCustomGamma(SdrGammaValue);
        }

        public static bool IsExplicitNoneCorrection(string value) {
            return string.Equals((value ?? "").Trim(), NoneCorrectionSentinel, StringComparison.OrdinalIgnoreCase);
        }

        // Pure helper: resolves initial CCSS selection index (0 = None, 1..N = discovered files).
        // Respects explicit "NONE" sentinel so user choice never reverts to Q90T.ccss on restart.
        public static int ResolveInitialCorrectionIndex(string storedPref, IList<string> discovered, bool allowFallbackQ90) {
            if (IsExplicitNoneCorrection(storedPref)) return 0;
            int q90Fallback = -1;
            if (discovered != null) {
                for (int i = 0; i < discovered.Count; i++) {
                    string f = discovered[i] ?? "";
                    if (!string.IsNullOrEmpty(storedPref) && string.Equals(f, storedPref, StringComparison.OrdinalIgnoreCase)) {
                        return i + 1;
                    }
                    if (q90Fallback < 0 && !Ccmx.IsMatrix(f) && Path.GetFileName(f).IndexOf("Q90T", StringComparison.OrdinalIgnoreCase) >= 0) {
                        q90Fallback = i + 1;
                    }
                }
            }
            if (string.IsNullOrEmpty(storedPref) && allowFallbackQ90 && q90Fallback > 0) return q90Fallback;
            return 0;
        }

        public static LocalPrefs Load(string customPath = null) {
            try {
                string path = string.IsNullOrEmpty(customPath) ? Local.PathOf("config-local.json") : customPath;
                if (File.Exists(path)) {
                    var p = new JavaScriptSerializer().Deserialize<LocalPrefs>(File.ReadAllText(path));
                    if (p != null) {
                        if (string.IsNullOrWhiteSpace(p.TvIp)) p.TvIp = "192.168.1.100";
                        if (p.CorrectionPath == null) p.CorrectionPath = "";
                        if (p.SdrGammaMode == null) p.SdrGammaMode = "";
                        p.SdrGammaValue = Setup.ClampCustomGamma(p.SdrGammaValue);
                        if (p.PatternSource == null) p.PatternSource = "Dx11";
                        p.DlnaPort = (p.DlnaPort >= 1024 && p.DlnaPort <= 65535) ? p.DlnaPort : 8765;
                        p.DlnaOsdSettleMs = Math.Max(0, Math.Min(30000, p.DlnaOsdSettleMs));
                        p.DlnaRelTimeMarginMs = Math.Max(0, Math.Min(10000, p.DlnaRelTimeMarginMs));
                        p.DlnaFallbackBufferMs = Math.Max(500, Math.Min(20000, p.DlnaFallbackBufferMs));
                        if (p.DlnaHlgSignaling == null) p.DlnaHlgSignaling = "VuiAribStdB67";
                        if (p.FfmpegPath == null) p.FfmpegPath = "";
                        if (p.BackgroundMode == null) p.BackgroundMode = "Black";
                        if (double.IsNaN(p.HlgNominalPeak) || double.IsInfinity(p.HlgNominalPeak) || p.HlgNominalPeak < 100.0 || p.HlgNominalPeak > 10000.0)
                            p.HlgNominalPeak = 1000.0;
                        if (double.IsNaN(p.HlgGammaOverride) || double.IsInfinity(p.HlgGammaOverride) || p.HlgGammaOverride <= 0.0)
                            p.HlgGammaOverride = 1.2;
                        else
                            p.HlgGammaOverride = Science.Clamp(p.HlgGammaOverride, 0.80, 2.00);
                        return p;
                    }
                }
            } catch { }
            return new LocalPrefs();
        }

        public static void SaveTvIp(string ip, string customPath = null) {
            var p = Load(customPath);
            if (!string.IsNullOrWhiteSpace(ip)) p.TvIp = ip.Trim();
            p.Save(customPath);
        }

        public static void SaveCorrection(string path, string customPath = null) {
            var p = Load(customPath);
            p.CorrectionPath = string.IsNullOrWhiteSpace(path) ? NoneCorrectionSentinel : path.Trim();
            p.Save(customPath);
        }

        internal static void SaveSpyder2024(string technology, string path, string customPath = null) {
            var p = Load(customPath);
            p.Spyder2024Technology = technology;
            p.Spyder2024CorrectionPath = path ?? "";
            p.Save(customPath);
        }

        public static void SaveSdrGamma(double gamma, double customValue, string customPath = null) {
            var p = Load(customPath);
            double norm = Setup.NormalizeGamma(gamma);
            p.SdrGammaMode = norm > 0.0 ? GammaModePower : GammaModeBt1886;
            p.SdrGammaValue = norm > 0.0 ? norm : Setup.ClampCustomGamma(customValue);
            p.Save(customPath);
        }

        public static void SaveExtendedFromSetup(Setup s, string customPath = null) {
            if (s == null) return;
            var p = Load(customPath);
            p.PatternSource = s.PatternSource == PatternSourceKind.Dlna ? "Dlna" : "Dx11";
            p.DlnaPort = (s.DlnaPort >= 1024 && s.DlnaPort <= 65535) ? s.DlnaPort : 8765;
            p.DlnaOsdSettleMs = Math.Max(0, Math.Min(30000, s.DlnaOsdSettleMs));
            p.DlnaRelTimeMarginMs = Math.Max(0, Math.Min(10000, s.DlnaRelTimeMarginMs));
            p.DlnaFallbackBufferMs = Math.Max(500, Math.Min(20000, s.DlnaFallbackBufferMs));
            p.DlnaHlgSignaling = s.DlnaHlgSignaling == HlgSignalingMode.DvbCompatAtcSei ? "DvbCompatAtcSei" : "VuiAribStdB67";
            p.FfmpegPath = s.FfmpegPath ?? "";
            p.BackgroundMode = s.BackgroundMode.ToString();
            p.WindowBorderGuard = s.WindowBorderGuard;
            p.HlgNominalPeak = (s.HlgNominalPeak >= 100.0 && s.HlgNominalPeak <= 10000.0 && !double.IsNaN(s.HlgNominalPeak) && !double.IsInfinity(s.HlgNominalPeak))
                ? s.HlgNominalPeak : 1000.0;
            p.HlgAutoGamma = s.HlgAutoGamma;
            p.HlgGammaOverride = (double.IsNaN(s.HlgGammaOverride) || double.IsInfinity(s.HlgGammaOverride) || s.HlgGammaOverride <= 0.0)
                ? 1.2 : Science.Clamp(s.HlgGammaOverride, 0.80, 2.00);
            p.Save(customPath);
        }

        public void Save(string customPath = null) {
            try {
                string path = string.IsNullOrEmpty(customPath) ? Local.PathOf("config-local.json") : customPath;
                Local.VerifiedOverwrite(path, new JavaScriptSerializer().Serialize(this));
            } catch { }
        }
    }
    public static class Local {
        public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;

        public static string PathOf(string name) {
            if (string.IsNullOrEmpty(name) || name.Contains("..") || name.Contains(":") || Path.IsPathRooted(name)) {
                throw new IOException("Percorso non locale");
            }
            string path = Root;
            foreach (string part in name.Split('\\', '/')) {
                if (part.Length == 0) continue;
                path = Path.Combine(path, part);
                if ((File.Exists(path) || Directory.Exists(path)) &&
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) {
                    throw new IOException("Collegamento simbolico non ammesso");
                }
            }
            return path;
        }

        public static string Folder(string name) {
            string path = PathOf(name);
            Directory.CreateDirectory(path);
            return path;
        }

        public static string Hash(byte[] bytes) {
            using (var h = SHA256.Create()) {
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "");
            }
        }

        public static void Verified(string path, string content) {
            byte[] bytes = new UTF8Encoding(false).GetBytes(content);
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            if (!bytes.SequenceEqual(File.ReadAllBytes(path))) {
                throw new IOException("Verifica su disco non riuscita");
            }
        }

        public static void VerifiedOverwrite(string path, string content) {
            byte[] bytes = new UTF8Encoding(false).GetBytes(content);
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            try {
                using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    f.Write(bytes, 0, bytes.Length);
                    f.Flush(true);
                }
                if (!bytes.SequenceEqual(File.ReadAllBytes(tmp))) {
                    throw new IOException("Verifica temporaneo su disco non riuscita");
                }
                if (File.Exists(path)) {
                    // Atomic file swap (Win32 ReplaceFileW): never deletes target before replacement and keeps previous valid copy in .prev
                    File.Replace(tmp, path, path + ".prev", true);
                } else {
                    File.Move(tmp, path);
                }
            } catch {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }
    }

    public static class Spectrum {
        static void CheckRow(IEnumerable<string> row) {
            var a = row.ToArray();
            if (a.Length != 401) throw new FormatException("Servono 401 bande 380–780 nm.");
            bool hasLight = false;
            foreach (string s in a) {
                double x;
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out x) || !(x >= 0.0) || double.IsInfinity(x)) {
                    throw new FormatException("Campione spettrale non valido");
                }
                if (x > 0.0) hasLight = true;
            }
            if (!hasLight) throw new FormatException("Spettro nullo");
        }

        static string Fields {
            get { return "SAMPLE_ID " + string.Join(" ", Enumerable.Range(380, 401).Select(n => "SPEC_" + n)); }
        }

        public static string ConvertCsv(string input, string displayName = "Samsung Q90T") {
            var rows = input.Trim()
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split(',').Select(s => s.Trim()).ToArray())
                .ToArray();
            if (rows.Length < 3) throw new FormatException("Servono almeno 3 spettri");
            string safeDisp = string.IsNullOrWhiteSpace(displayName) ? "Display" : displayName.Replace("\"", "'").Trim();
            var b = new StringBuilder();
            b.AppendLine("CCSS");
            b.AppendLine("DESCRIPTOR \"" + safeDisp + " - CSV locale 380-780\"");
            b.AppendLine("ORIGINATOR \"D65Cal\"");
            b.AppendLine("DISPLAY \"" + safeDisp + "\"");
            b.AppendLine("TECHNOLOGY \"LCD\"");
            b.AppendLine("SPECTRAL_BANDS 401");
            b.AppendLine("SPECTRAL_START_NM 380");
            b.AppendLine("SPECTRAL_END_NM 780");
            b.AppendLine("SPECTRAL_NORM 1.0");
            b.AppendLine("NUMBER_OF_FIELDS 402");
            b.AppendLine("BEGIN_DATA_FORMAT");
            b.AppendLine(Fields);
            b.AppendLine("END_DATA_FORMAT");
            b.AppendLine("NUMBER_OF_SETS " + rows.Length);
            b.AppendLine("BEGIN_DATA");
            int id = 0;
            foreach (var r in rows) {
                CheckRow(r);
                b.Append(++id).Append(' ').AppendLine(string.Join(" ", r));
            }
            string result = b.AppendLine("END_DATA").ToString();
            if (!Validate(result).SequenceEqual(rows.SelectMany(r => r))) {
                throw new FormatException("Conversione non fedele");
            }
            return result;
        }

        public static string[] Validate(string text) {
            var lines = text.Split('\n').Select(x => x.Trim()).Where(x => x != "" && !x.StartsWith("#")).ToArray();
            if (lines.Length < 10 || lines[0] != "CCSS" ||
                !lines.Contains("SPECTRAL_BANDS 401") ||
                !lines.Contains("SPECTRAL_START_NM 380") ||
                !lines.Contains("SPECTRAL_END_NM 780") ||
                !lines.Contains("NUMBER_OF_FIELDS 402") ||
                !lines.Contains(Fields)) {
                throw new FormatException("Previsto CCSS nel formato locale a 401 bande.");
            }
            int begin = Array.IndexOf(lines, "BEGIN_DATA");
            int end = Array.IndexOf(lines, "END_DATA");
            if (begin < 1 || end - begin < 4 || !lines.Contains("NUMBER_OF_SETS " + (end - begin - 1))) {
                throw new FormatException("Tabella CCSS incompleta");
            }
            var data = new List<string>();
            for (int i = begin + 1; i < end; i++) {
                var row = Regex.Split(lines[i], @"\s+").Skip(1).ToArray();
                CheckRow(row);
                data.AddRange(row);
            }
            return data.ToArray();
        }

        // Accepts both the strict 401-band Q90T.ccss format and any valid standard ArgyllCMS / DisplayCAL CGATS CCSS file.
        public static void ValidateAnyCcss(string text) {
            if (string.IsNullOrWhiteSpace(text)) throw new FormatException("File CCSS vuoto");
            var lines = text.Split('\n').Select(x => x.Trim()).Where(x => x != "" && !x.StartsWith("#")).ToArray();
            if (lines.Length < 6 || !string.Equals(lines[0], "CCSS", StringComparison.OrdinalIgnoreCase)) {
                throw new FormatException("Intestazione CCSS mancante");
            }
            int begin = Array.IndexOf(lines, "BEGIN_DATA");
            int end = Array.IndexOf(lines, "END_DATA");
            if (begin < 1 || end - begin < 2) throw new FormatException("Sezione BEGIN_DATA / END_DATA incompleta");
        }

        // Transparent loader: accepts either a ready .ccss file OR a 401-band Light Illusion .csv file
        // (automatically converted & verified into local ccss\<ModelName>.ccss without overwriting other displays).
        public static string EnsureCcss(string path) {
            if (string.IsNullOrWhiteSpace(path)) return "";
            if (!File.Exists(path)) throw new FileNotFoundException("Profilo spettrale non trovato: " + path, path);
            string ext = Path.GetExtension(path);
            if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase)) {
                string baseName = Path.GetFileNameWithoutExtension(path);
                string safeName = Regex.Replace(baseName, @"[<>:""/\\|?*]+", "_").Trim();
                if (string.IsNullOrEmpty(safeName)) safeName = "display-spectral";
                string outDir = Local.Folder("ccss");
                string outPath = Path.Combine(outDir, safeName + ".ccss");
                string ccssText = ConvertCsv(File.ReadAllText(path), baseName);
                Local.VerifiedOverwrite(outPath, ccssText);
                Validate(File.ReadAllText(outPath));
                return outPath;
            }
            ValidateAnyCcss(File.ReadAllText(path));
            return path;
        }

        public static string DescribeCcss(string path) {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "";
            string name = Path.GetFileNameWithoutExtension(path);
            try {
                foreach (string raw in File.ReadLines(path)) {
                    string line = raw.Trim();
                    if (line.StartsWith("SPECTRAL_BANDS ", StringComparison.OrdinalIgnoreCase)) {
                        string bands = line.Substring(15).Trim();
                        return name + " · " + bands + " bande";
                    }
                    if (line == "BEGIN_DATA") break;
                }
            } catch { }
            return name;
        }

        public static List<string> DiscoverCorrectionFiles() {
            var found = new List<string>();
            var dirs = new List<string> {
                Local.Root,
                Path.Combine(Local.Root, "ccss"),
                Path.Combine(Local.Root, "ccmx"),
                Path.Combine(Local.Root, @"argyll\data")
            };
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData)) {
                dirs.Add(Path.Combine(appData, "ArgyllCMS"));
                dirs.Add(Path.Combine(appData, @"DisplayCAL\storage"));
            }
            foreach (string d in dirs) {
                try {
                    if (!Directory.Exists(d)) continue;
                    var opt = string.Equals(d, Local.Root, StringComparison.OrdinalIgnoreCase)
                        ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;
                    foreach (string f in Directory.GetFiles(d, "*.ccss", opt).Concat(Directory.GetFiles(d, "*.ccmx", opt))) {
                        if (!found.Contains(f, StringComparer.OrdinalIgnoreCase)) found.Add(f);
                    }
                } catch { }
            }
            // Also expose any local 401-band CSV profiles in spectral-csv\ (skipping names already converted in ccss\)
            string csvDir = Path.Combine(Local.Root, "spectral-csv");
            try {
                if (Directory.Exists(csvDir)) {
                    var existingNames = new HashSet<string>(found.Where(f => !Ccmx.IsMatrix(f)).Select(p => Path.GetFileNameWithoutExtension(p)), StringComparer.OrdinalIgnoreCase);
                    foreach (string f in Directory.GetFiles(csvDir, "*.csv", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) {
                        if (!existingNames.Contains(Path.GetFileNameWithoutExtension(f))) {
                            found.Add(f);
                        }
                    }
                }
            } catch { }
            return found;
        }
    }
}
