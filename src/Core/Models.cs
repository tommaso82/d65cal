// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace D65Cal {
    public enum SignalStandard { Sdr = 0, Hdr10 = 1, Hlg = 2 }
    public enum PatternSourceKind { Dx11 = 0, Dlna = 1 }
    public enum HlgSignalingMode { VuiAribStdB67 = 0, DvbCompatAtcSei = 1 }
    public enum PatternBackgroundMode { Black = 0, FixedSurround = 1, ConstantAplSignal = 2, ConstantAplLinear = 3 }

    public enum AcquisitionStrategy {
        AdaptiveHcfr = 0, // Adattiva HCFR+ (1..5 letture guidate dalla Y reale misurata)
        Fast1x = 1,       // Veloce 1:1 (1 lettura per patch, stile HCFR base)
        StrictLab = 2     // Rigorosa / Laboratorio (repliche fisse + controllo stabilità stretto)
    }

    public enum ReadingQuality {
        StableAverage = 0,       // Media multi-lettura stabile (valida in report + AutoCal)
        SingleValid = 1,         // Lettura singola in-range (valida in report/grafici; non usata da sola in AutoCal)
        DarkChromaUncertain = 2, // Sotto 0.5 nit con Y stabile ma cromaticità rumorosa (fotometrica OK, cromatica esclusa)
        Unstable = 3,            // Instabile oltre tolleranza σY o rumore ΔE (esclusa)
        OutOfRange = 4,          // Sopra Ceiling, XYZ negativo o oltre MaxCLL (esclusa)
        BelowMeterFloor = 6,     // Y grezza, solo riferimento nero esplicito, esclusa dalle metriche
        RollOff = 5              // Regione tone mapping HDR > HdrLinearPeak (solo analisi roll-off fotometrica)
    }

    public class Setup {
        public const double MinCustomGamma = 1.60;
        public const double MaxCustomGamma = 3.00;
        public const double DefaultCustomGamma = 2.20;
        public static readonly double[] GammaPresets = { 1.80, 2.00, 2.20, 2.40, 2.60 };

        public static double ClampCustomGamma(double g) {
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.0) return DefaultCustomGamma;
            double clamped = Science.Clamp(g, MinCustomGamma, MaxCustomGamma);
            return Math.Round(clamped * 100.0, MidpointRounding.AwayFromZero) / 100.0;
        }

        // 0.0 (or <=0 / NaN) represents distinct BT.1886 mode; positive values represent pure power-law gamma [1.60..3.00] at 0.01 precision.
        public static double NormalizeGamma(double g) {
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.0) return 0.0;
            return ClampCustomGamma(g);
        }

        public static bool TryParseCustomGamma(string text, out double gamma) {
            gamma = DefaultCustomGamma;
            if (string.IsNullOrWhiteSpace(text)) return false;
            double raw;
            if (!double.TryParse(text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out raw)) {
                return false;
            }
            if (double.IsNaN(raw) || double.IsInfinity(raw) || raw <= 0.0) return false;
            gamma = ClampCustomGamma(raw);
            return true;
        }

        public static int MatchGammaPresetIndex(double gamma) {
            double g = NormalizeGamma(gamma);
            if (g <= 0.0) return -1;
            for (int i = 0; i < GammaPresets.Length; i++) {
                if (Math.Abs(g - GammaPresets[i]) < 0.005) return i;
            }
            return -1;
        }

        SignalStandard signal = SignalStandard.Sdr;
        public SignalStandard Standard {
            get { return signal; }
            set { signal = value; }
        }
        public bool Hdr {
            get { return signal != SignalStandard.Sdr; }
            set { signal = value ? (signal == SignalStandard.Hlg ? SignalStandard.Hlg : SignalStandard.Hdr10) : SignalStandard.Sdr; }
        }
        public bool IsSdr { get { return signal == SignalStandard.Sdr; } }
        public bool IsHdr10 { get { return signal == SignalStandard.Hdr10; } }
        public bool IsHlg { get { return signal == SignalStandard.Hlg; } }
        public bool IsHdr { get { return signal != SignalStandard.Sdr; } }

        public double HlgNominalPeak = 1000.0;
        public double HlgMeasuredWhite = double.NaN;
        public double HlgMeasuredBlack = double.NaN;
        public bool OverrideHlgBlack = false;
        public bool HlgBlackFallback = false;
        public bool HlgBlackBelowFloor = false;
        public bool HlgAutoGamma = true;
        public double HlgGammaOverride = 1.2;

        public bool Limited;
        public bool LimitedPassthrough;
        public bool Hardware;
        public bool PatternOnly;
        public bool PersistentMeter;
        public bool Constant;
        public bool Multipoint;
        public bool RelativeSdr;
        public bool CmsStimulus75;
        public bool RetryOnInstability;
        public bool TempLinearLutSdr;

        public AcquisitionStrategy Strategy;

        public int Area;
        public int Delay;
        public int Repeat;
        public int DarkRepeat;
        public int PatchTimeoutSec;
        public int Master;
        public int Fall;
        public int CLL;
        public int Limit;
        public int MeterPort;

        public double White;
        public double Black;
        public bool OverrideSdrBlack; // Relative Y only. Manual zero is a valid explicit choice.
        public double MeasuredWhite;
        public double MeasuredBlack;
        public const double HcfrFallbackNit = 0.012;
        public bool BlackFallback; // Confirmed by the operator after a failed measurement. Never a probe sample.
        public bool BlackBelowFloor;
        public double HdrDiffuseWhite;
        public double HdrLinearPeak;
        public double DarkThreshold;
        public double Gamma;
        public double Background;
        public double Apl;
        public double Floor;
        double? manualCeiling;
        public double Ceiling {
            get { return manualCeiling ?? (Hardware && !PatternOnly && Hdr && !string.IsNullOrEmpty(DisplayTechnology) ? 3000.0 : 200.0); }
            set { manualCeiling = value; }
        }

        public string Panel;
        public string Notes;
        public string Correction;
        public string Meter;
        internal string SelectedMeterName;
        public string DisplayTechnology = "";
        public string DisplayTechnologyLabel {
            get {
                if (string.IsNullOrEmpty(DisplayTechnology)) return "";
                // The sanitized report copy holds a file name followed by its content hash.
                return string.IsNullOrEmpty(Correction) ? Spyder2024.Label(DisplayTechnology) : "General (CB1) + CCMX";
            }
        }
        public string Mode;
        public string Input;
        public string WorkflowId;

        public V Manual;

        public Setup() {
            PersistentMeter = true;
            LimitedPassthrough = true;
            RelativeSdr = true; // HCFR-style Relative Y default in SDR (PQ HDR10 is always Absolute Y)
            CmsStimulus75 = true; // 75% stimulus CMS sweeps avoid QLED/LCD 100% luminance clipping
            Strategy = AcquisitionStrategy.AdaptiveHcfr; // HCFR+ adaptive averaging on real measured Y
            RetryOnInstability = true;
            TempLinearLutSdr = false; // Opt-in SDR-only crash-safe 1:1 temporary GPU LUT
            Area = 10;
            Delay = 1200;
            Repeat = 3;
            DarkRepeat = 5;          // Low Light Handler (LLH) extra averaging below DarkThreshold (e.g. Spyder5 < 5 nit)
            DarkThreshold = 5.0;     // Luminance threshold in nit below which DarkRepeat applies (0 = off)
            PatchTimeoutSec = 90;    // Overall per-patch timeout across replicas & retries
            Master = 1000;
            Fall = 400;
            CLL = 1000;
            Limit = 180;
            MeterPort = 0;
            White = 100.0;
            Black = 0.01;
            MeasuredWhite = double.NaN;
            MeasuredBlack = double.NaN;
            HdrDiffuseWhite = 100.0; // 100 nit (50.8% PQ Spyder5 conservative) or 203 nit (58% PQ ITU-R BT.2408)
            HdrLinearPeak = 500.0;   // Linear PQ tracking knee before TV tone mapping roll-off (adjustable per TV)
            Gamma = 0.0; // BT.1886 default for modern TV calibration
            Background = 0.0;
            Apl = 20.0;
            Floor = 0.1;
            Panel = "";
            Notes = "";
            Correction = "";
            Meter = "";
            Mode = "Film";
            Input = "HDMI1";
            WorkflowId = "sdr-rec709";
            Manual = V.Grey(128);
        }
        public PatternSourceKind PatternSource = PatternSourceKind.Dx11;
        public string DlnaTvIp = "";
        public int DlnaPort = 8765;
        public int DlnaOsdSettleMs = 4000;
        public int DlnaRelTimeMarginMs = 500;
        public int DlnaFallbackBufferMs = 4000;
        public HlgSignalingMode DlnaHlgSignaling = HlgSignalingMode.VuiAribStdB67;
        public string FfmpegPath = "";
        public PatternBackgroundMode BackgroundMode = PatternBackgroundMode.Black;
        public bool WindowBorderGuard = false;

        public string SignalIdentity = "";
        public string CorrectionIdentity = "";

        internal Setup ReportCopy() {
            var copy = Clone();
            if (!string.IsNullOrEmpty(Correction))
                copy.Correction = string.IsNullOrEmpty(CorrectionIdentity) ? System.IO.Path.GetFileName(Correction) : CorrectionIdentity;
            return copy;
        }

        // Anchor values are deliberately separate. They may change while measuring the white.
        public string AcquisitionKey() {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            object[] fields = { Hdr, Limited, Limited && LimitedPassthrough, Hardware, PatternOnly, Panel,
                Input, Mode, MeterPort, Meter, DisplayTechnology, Correction, CorrectionIdentity, SignalIdentity, PersistentMeter, Strategy,
                Repeat, DarkRepeat, DarkThreshold, Delay, PatchTimeoutSec, RetryOnInstability, Floor, Ceiling,
                Area, Background, Constant, Constant ? Apl : 0, CmsStimulus75,
                Hdr ? Master : 0, Hdr ? CLL : 0, Hdr ? Fall : 0,
                Hdr ? HdrDiffuseWhite : White, Hdr ? HdrLinearPeak : EffectiveGamma,
                !Hdr && TempLinearLutSdr, !Hdr && RelativeSdr, !Hdr && OverrideSdrBlack, Hdr ? 0 : Black };
            string key = string.Join("|", fields.Select(v => v is double ? ((double)v).ToString("R", inv)
                : Uri.EscapeDataString(Convert.ToString(v, inv) ?? "")));
            if (IsHlg) {
                key += "|HLG|" + EffectiveHlgGamma.ToString("R", inv) + "|" + HlgAutoGamma + "|" + HlgNominalPeak.ToString("R", inv);
            }
            return PatternSource == PatternSourceKind.Dlna ? key + "|DLNA" : key;
        }

        public Setup Clone() {
            return (Setup)MemberwiseClone();
        }

        public string Context {
            get { return (IsHlg ? "HLG" : (IsHdr10 ? "HDR10" : "SDR")) + "|" + Input + "|" + Mode; }
        }

        public Matrix RGB {
            get { return Hdr ? Science.R2020 : Science.R709; }
        }

        public Matrix Inverse {
            get { return Hdr ? Science.From2020 : Science.From709; }
        }

        public bool HasSdrAnchor {
            get { return !Hdr && RelativeSdr && !double.IsNaN(MeasuredWhite) && !double.IsInfinity(MeasuredWhite) && MeasuredWhite > 1.0; }
        }

        public bool HasHlgAnchor {
            get { return IsHlg && !double.IsNaN(HlgMeasuredWhite) && !double.IsInfinity(HlgMeasuredWhite) && HlgMeasuredWhite > 1.0; }
        }

        public double EffectiveHlgWhite {
            get { return HasHlgAnchor ? HlgMeasuredWhite : HlgNominalPeak; }
        }

        public double EffectiveHlgBlack {
            get {
                if (IsHlg && !OverrideHlgBlack && HlgBlackFallback) return HcfrFallbackNit;
                if (IsHlg && !OverrideHlgBlack && !double.IsNaN(HlgMeasuredBlack) && HlgMeasuredBlack >= 0.0 && HlgMeasuredBlack < EffectiveHlgWhite * 0.25) {
                    return HlgMeasuredBlack;
                }
                return Black;
            }
        }

        public double EffectiveHlgGamma {
            get { return HlgAutoGamma ? Science.HlgSystemGamma(EffectiveHlgWhite) : Science.Clamp(HlgGammaOverride, 0.80, 2.00); }
        }

        public void CopyHlgAnchor(Setup from) {
            HlgMeasuredWhite = from.HlgMeasuredWhite;
            HlgMeasuredBlack = from.HlgMeasuredBlack;
            HlgBlackFallback = from.HlgBlackFallback;
            HlgBlackBelowFloor = from.HlgBlackBelowFloor;
        }

        public void ClearHlgAnchor() {
            HlgBlackFallback = HlgBlackBelowFloor = false;
            HlgMeasuredWhite = double.NaN;
            HlgMeasuredBlack = double.NaN;
        }

        // Scoped to one AutoCal operation. MeasuredWhite always remains the actual pre-calibration reading.
        internal NitGoal ActiveGoal;
        public double EffectiveWhite {
            get {
                if (IsHlg) return EffectiveHlgWhite;
                return ActiveGoal != null ? ActiveGoal.Target : HasSdrAnchor ? MeasuredWhite : White;
            }
        }

        public string BlackReferenceLabel {
            get {
                if (IsHdr10) return "PQ assoluta";
                if (IsHlg) {
                    if (OverrideHlgBlack) return "impostato dall’utente";
                    if (HlgBlackFallback) return "sostitutivo HCFR 0,012 nit · nero non misurato";
                    if (double.IsNaN(HlgMeasuredBlack)) return "nero HLG da misurare";
                    return HlgBlackBelowFloor || HlgMeasuredBlack < Floor ? "misurato sotto soglia · indicativo" : "misurato";
                }
                if (!RelativeSdr) return "riferimento fisso";
                if (OverrideSdrBlack) return "impostato dall’utente";
                if (BlackFallback) return "sostitutivo HCFR 0,012 nit · nero non misurato";
                if (double.IsNaN(MeasuredBlack)) return "nero da misurare";
                if (MeasuredBlack == 0) return "zero misurato · indicativo";
                return BlackBelowFloor || MeasuredBlack < Floor ? "misurato sotto soglia · indicativo" : "misurato";
            }
        }

        public double EffectiveBlack {
            get {
                if (IsHlg) return EffectiveHlgBlack;
                if (!Hdr && RelativeSdr && !OverrideSdrBlack && BlackFallback) return HcfrFallbackNit;
                if (!Hdr && RelativeSdr && !OverrideSdrBlack && !double.IsNaN(MeasuredBlack) && MeasuredBlack >= 0.0 && MeasuredBlack < EffectiveWhite * 0.25) {
                    return MeasuredBlack;
                }
                return Black;
            }
        }

        public double ColorReferenceLevel {
            get {
                if (IsHdr10) return HdrDiffuseWhite;
                if (IsHlg) return Science.HlgEotf(0.75, EffectiveHlgWhite, EffectiveHlgBlack, EffectiveHlgGamma);
                return EffectiveWhite;
            }
        }

        public double CmsSweepLevel {
            get {
                if (IsHdr10) return CmsStimulus75 ? HdrDiffuseWhite * 0.75 : HdrDiffuseWhite;
                if (IsHlg) return CmsStimulus75 ? ColorReferenceLevel * 0.75 : ColorReferenceLevel;
                return CmsStimulus75 ? Decode(0.75) : EffectiveWhite;
            }
        }

        public void CopySdrAnchor(Setup from) {
            MeasuredWhite = from.MeasuredWhite;
            MeasuredBlack = from.MeasuredBlack;
            BlackFallback = from.BlackFallback;
            BlackBelowFloor = from.BlackBelowFloor;
        }

        public void ClearSdrAnchor() {
            BlackFallback = BlackBelowFloor = false;
            MeasuredWhite = double.NaN;
            MeasuredBlack = double.NaN;
        }

        public bool IsBt1886 {
            get { return NormalizeGamma(Gamma) == 0.0; }
        }

        public double EffectiveGamma {
            get { return NormalizeGamma(Gamma); }
        }

        public string GammaShortLabel {
            get {
                double g = EffectiveGamma;
                return g == 0.0 ? "BT.1886" : "γ " + g.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        public string GammaLabel {
            get {
                double g = EffectiveGamma;
                return g == 0.0 ? "BT.1886" : "Gamma " + g.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        public void ValidateSdrReference() {
            if (Hdr) return;
            double w = EffectiveWhite;
            double bl = EffectiveBlack;
            if (IsBt1886) {
                Science.ValidateBlackWhite(w, bl);
            } else if (double.IsNaN(w) || double.IsInfinity(w) || w <= 0.0) {
                throw new ArgumentOutOfRangeException("White", "Luminanza di bianco non valida: " + w.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        public double Decode(double v) {
            v = Science.Clamp(v, 0.0, 1.0);
            if (IsHdr10) return Science.Nits(v);
            if (IsHlg) return Science.HlgEotf(v, EffectiveHlgWhite, EffectiveHlgBlack, EffectiveHlgGamma);
            double w = EffectiveWhite;
            double bl = EffectiveBlack;
            double g = EffectiveGamma;
            if (g == 0.0) return Science.BT1886(v, w, bl);
            if (double.IsNaN(w) || double.IsInfinity(w) || w <= 0.0) {
                throw new ArgumentOutOfRangeException("White", "Luminanza di bianco non valida: " + w.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
            return w * Math.Pow(v, g);
        }

        public double Encode(double n) {
            if (IsHdr10) return Science.PQ(n);
            if (IsHlg) return Science.HlgEotfInverse(n, EffectiveHlgWhite, EffectiveHlgBlack, EffectiveHlgGamma);
            double w = EffectiveWhite;
            double g = EffectiveGamma;
            if (g > 0.0) {
                if (double.IsNaN(w) || double.IsInfinity(w) || w <= 0.0) {
                    throw new ArgumentOutOfRangeException("White", "Luminanza di bianco non valida: " + w.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                }
                return Math.Pow(Math.Max(0.0, n) / w, 1.0 / g);
            }
            double bl = EffectiveBlack;
            Science.ValidateBlackWhite(w, bl);
            double b = Math.Pow(bl, 1.0 / 2.4);
            double wp = Math.Pow(w, 1.0 / 2.4);
            return (Math.Pow(Math.Max(0.0, n), 1.0 / 2.4) - b) / (wp - b);
        }

        public V DecodeRgb(V sig01) {
            if (IsHlg) return Science.HlgEotf(sig01, EffectiveHlgWhite, EffectiveHlgBlack, EffectiveHlgGamma);
            return sig01.Map(Decode);
        }

        public V EncodeRgb(V linearNits) {
            if (IsHlg) return Science.HlgEotfInverse(linearNits, EffectiveHlgWhite, EffectiveHlgBlack, EffectiveHlgGamma);
            return linearNits.Map(Encode);
        }

        public double Code(double v) { return Science.Code(v, Hdr, Limited); }
        public double Signal(double c) { return Science.Signal(c, Hdr, Limited); }

        public double Delta(V a, V b) {
            double w = EffectiveWhite;
            return Hdr ? Science.ITP(a, b) : Science.DE00(Science.Lab(a, w), Science.Lab(b, w));
        }

        public int RepeatsFor(double expectedY) {
            int baseN = Math.Max(1, Repeat);
            if (DarkThreshold > 0.0 && expectedY < DarkThreshold) {
                return Math.Max(baseN, Math.Max(1, DarkRepeat));
            }
            return baseN;
        }

        // HCFR Simple Low-Light Averager rule driven by REAL measured luminance Y (ArgyllMeterWrapper.cpp:625).
        public static int AdaptiveHcfrTargetCount(double measuredY) {
            if (double.IsNaN(measuredY) || double.IsInfinity(measuredY) || measuredY < 1.0) return 5;
            if (measuredY < 2.0) return 4;
            if (measuredY < 5.0) return 3;
            if (measuredY < 10.0) return 2;
            return 1;
        }

        public string StrategyLabel {
            get {
                if (Strategy == AcquisitionStrategy.Fast1x) return "Veloce 1:1";
                if (Strategy == AcquisitionStrategy.StrictLab) return "Rigorosa / Laboratorio";
                return "Adattiva HCFR+";
            }
        }
    }

    public class Patch {
        public string Name;
        public V Codes;
        public V Target;
        public V Linear;
        public double Area;
        public double Back;
        public double Ire;
        public int Master;
        public int CLL;
        public int Fall;
        public int Color;
        public bool IsHdr;
        public bool IsLimited, Passthrough;
        public double GammaSetting;
        public bool PrimarySweep;
        public bool Grey;
        public bool OutOfGamutClipped;
        public bool BorderGuard;

        public Patch(Setup cfg, string name, V codes, bool grey = false, int color = -1, int area = 0, int master = 0, double ire = double.NaN) {
            double maxCode = cfg.Hdr ? 1023.0 : 255.0;
            if (codes.Min < 0 || codes.Max > maxCode || (codes.Map(Math.Round) - codes).Norm != 0) {
                throw new ArgumentException("Codice RGB fuori scala");
            }
            Name = name;
            Codes = codes;
            Grey = grey;
            Color = color;
            IsHdr = cfg.Hdr;
            IsLimited = cfg.Limited;
            Passthrough = cfg.Limited && cfg.LimitedPassthrough;
            GammaSetting = cfg.IsHdr10 ? -1.0 : (cfg.IsHlg ? -2.0 : cfg.EffectiveGamma);
            Area = area > 0 ? area : cfg.Area;
            Master = master > 0 ? master : cfg.Master;
            CLL = master > 0 ? master : cfg.CLL;
            Fall = cfg.IsHdr10 ? cfg.Fall : 0;
            V signal = codes.Map(cfg.Signal);
            Linear = cfg.DecodeRgb(EffectiveSignal(cfg, codes));
            Target = cfg.RGB.Apply(Linear);
            Ire = double.IsNaN(ire) ? (grey ? Science.Clamp(signal.Y, 0.0, 1.0) * 100.0 : double.NaN) : ire;
            bool isConstantApl = cfg.Constant
                || cfg.BackgroundMode == PatternBackgroundMode.ConstantAplSignal
                || cfg.BackgroundMode == PatternBackgroundMode.ConstantAplLinear;
            if (isConstantApl) {
                if (Area >= 100.0) throw new ArgumentException("APL fisso incompatibile con campo pieno.");
                if (cfg.BackgroundMode == PatternBackgroundMode.ConstantAplSignal) {
                    // IEC 62977-3-4 signal-space Constant APL: realizable across 0..100% whenever APL >= Area.
                    double patchSig = Science.Clamp(signal.Max, 0.0, 1.0);
                    double bgSig = (cfg.Apl / 100.0 - (Area / 100.0) * patchSig) / (1.0 - Area / 100.0);
                    if (bgSig < -1e-6 || bgSig > 1.0 + 1e-6) throw new ArgumentException("APL irrealizzabile per " + Name);
                    Back = cfg.Code(Science.Clamp(bgSig, 0.0, 1.0));
                } else {
                    // Physical linear-luminance constant APL: (Area * Y_patch + (100 - Area) * Y_bg) / 100 = APL% * Y_ref
                    double refY = cfg.IsHdr10 ? cfg.HdrDiffuseWhite : (cfg.IsHlg ? cfg.ColorReferenceLevel : cfg.EffectiveWhite);
                    double desiredMeanY = (cfg.Apl / 100.0) * refY;
                    double bgY = (desiredMeanY * 100.0 - Target.Y * Area) / (100.0 - Area);
                    double maxBgY = cfg.IsHdr10 ? 10000.0 : (cfg.IsHlg ? cfg.EffectiveHlgWhite : cfg.EffectiveWhite);
                    if (bgY < -1e-6 || bgY > maxBgY + 1e-6) throw new ArgumentException("APL irrealizzabile per " + Name);
                    Back = cfg.Code(cfg.Encode(Math.Max(0.0, bgY)));
                }
            } else if (cfg.BackgroundMode == PatternBackgroundMode.FixedSurround) {
                Back = cfg.Code(Science.Clamp(cfg.Background, 0.0, 100.0) / 100.0);
            } else {
                Back = cfg.Code(cfg.Background / 100.0);
            }
            BorderGuard = cfg.WindowBorderGuard && Back > cfg.Code(0);
        }

        internal static V EffectiveSignal(Setup c, V codes) {
            V signal = codes.Map(c.Signal);
            if (c.PatternSource == PatternSourceKind.Dlna) {
                ushort ty, tcb, tcr;
                Bt2020Ycbcr.SignalToYcbcr10(signal, c.IsHdr, out ty, out tcb, out tcr);
                return Bt2020Ycbcr.Ycbcr10ToSignal(ty, tcb, tcr, c.IsHdr);
            }
            return signal;
        }

        internal Patch WithReference(Setup c) {
            var copy = (Patch)MemberwiseClone();
            copy.Linear = c.DecodeRgb(EffectiveSignal(c, Codes));
            copy.Target = c.RGB.Apply(copy.Linear);
            return copy;
        }

        public bool Hot(Setup c) {
            return c.Hdr && Math.Max(Linear.Max, Area < 100 ? c.Decode(c.Signal(Back)) : 0) > 250.0;
        }
    }

    public class Reading {
        public int Id;
        public string Phase;
        public Patch P;
        public V XYZ;
        public V xyY;
        public V UV;
        public V TargetXyY;
        public V TargetUV;
        public V Balance;
        public V Deviation;
        public double RadialError;
        public double Delta;
        public double Noise;
        public double Sigma;
        public double Relative;
        public double Gamma;
        public double Temperature;
        public double Duv;
        public bool RollOff;
        public bool GamutClipped;
        public ReadingQuality Quality;
        public readonly string Conditions, Reference, BlackSource;
        public string Flag;
        public string Advice;
        public V[] Raw;

        // Separated photometric vs chromatic validity:
        // - DarkChromaUncertain contributes to black level & contrast (photometry), NOT to chromatic ΔE averages or AutoCal RGB!
        // - SingleValid is valid in reports & charts, but AutoCal always enforces StableAverage (>=2 samples).
        public bool IsPhotometricValid {
            get {
                return Quality == ReadingQuality.StableAverage
                    || Quality == ReadingQuality.SingleValid
                    || Quality == ReadingQuality.DarkChromaUncertain
                    || Quality == ReadingQuality.RollOff;
            }
        }

        public bool IsChromaticValid {
            get {
                return (Quality == ReadingQuality.StableAverage || Quality == ReadingQuality.SingleValid) && !RollOff;
            }
        }

        public bool IsStatisticValid { get { return IsChromaticValid; } }

        public bool IsAutoCalValid {
            get { return Quality == ReadingQuality.StableAverage && !RollOff && Flag == ""; }
        }

        public bool AboveMaxCLL;

        internal static bool ValidXYZ(V v) {
            return v.Min >= 0 && !double.IsNaN(v.Max) && !double.IsInfinity(v.Max);
        }

        public Reading(Setup c, Patch p, V[] raw, string phase = "") {
            P = p;
            Conditions = c.AcquisitionKey();
            BlackSource = c.BlackReferenceLabel;
            Reference = c.IsHdr10 ? "PQ"
                : (c.IsHlg
                    ? "HLG|" + c.EffectiveHlgWhite.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                        + "|" + c.EffectiveHlgBlack.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                        + "|" + c.EffectiveHlgGamma.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                        + "|" + c.HasHlgAnchor
                    : c.EffectiveWhite.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                        + "|" + c.EffectiveBlack.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                        + "|" + c.BlackReferenceLabel + "|" + c.HasSdrAnchor);
            Raw = raw = raw ?? new V[0];
            Phase = phase;
            RadialError = double.NaN;
            Gamma = double.NaN;
            Temperature = double.NaN;
            Duv = double.NaN;
            RollOff = c.IsHdr10 && p.Linear.Max > c.HdrLinearPeak;
            GamutClipped = p.OutOfGamutClipped;
            Quality = ReadingQuality.StableAverage;
            Flag = "";
            Advice = "";

            TargetXyY = p.Target.XYy();
            TargetUV = Science.UV(p.Target);
            // Compare the quantized stimulus, never the meter reading, with content metadata.
            AboveMaxCLL = c.IsHdr10 && p.CLL > 0 &&
                Math.Max(p.Codes.Max, p.Area < 100 ? p.Back : 0) > c.Code(c.Encode(p.CLL));
            Balance = new V(double.NaN, double.NaN, double.NaN);
            if (!(c.Floor >= 0 && c.Ceiling > c.Floor) || double.IsInfinity(c.Ceiling))
                Flag = "Soglie sonda non valide";
            else if (raw.Length == 0 || raw.Any(v => !ValidXYZ(v))) Flag = "XYZ non valido";
            else if (raw.Any(v => v.Y >= c.Ceiling)) Flag = "Oltre soglia · saturazione possibile";
            if (Flag == "") {
                XYZ = raw.Aggregate(new V(), (a, b) => a + b) * (1.0 / raw.Length);
                if (!ValidXYZ(XYZ)) Flag = "Media XYZ non valida";
            }
            if (Flag != "") {
                Quality = ReadingQuality.OutOfRange;
                XYZ = xyY = UV = Deviation = Balance;
                Noise = Delta = Sigma = Relative = double.NaN;
                Advice = BuildAdvice(c, p);
                return;
            }
            xyY = XYZ.XYy();
            UV = Science.UV(XYZ);
            Delta = c.Delta(XYZ, p.Target);

            var ss = new V();
            foreach (V v in raw) {
                ss += (v - XYZ).Map(x => x * x);
                Noise = Math.Max(Noise, c.Delta(v, XYZ));
            }
            Deviation = ss.Map(x => Math.Sqrt(x / Math.Max(1, raw.Length - 1)));
            Sigma = Deviation.Y;
            Relative = p.Target.Y > 0.0 ? 100.0 * (XYZ.Y / p.Target.Y - 1.0) : double.NaN;

            if (!ValidXYZ(Deviation) || double.IsNaN(Delta + Noise) || double.IsInfinity(Delta + Noise)) {
                Flag = "Calcolo fuori intervallo";
                Quality = ReadingQuality.OutOfRange;
                Noise = double.NaN;
            } else if (raw.Any(v => v.Y < c.Floor)) {
                Quality = ReadingQuality.BelowMeterFloor;
                Flag = "Sotto soglia sonda";
                Advice = "Y indicativa. Esclusa da ΔE, gamma e punteggio AutoCal.";
                Delta = Relative = Noise = double.NaN;
                xyY = UV = Balance;
                return;
            } else if (Flag == "") {
                if (raw.Length < 2) {
                    Quality = RollOff ? ReadingQuality.RollOff : ReadingQuality.SingleValid;
                } else if (XYZ.Y < 0.5) {
                    // Near-black (< 0.5 nit): evaluate luminance stability with absolute + relative floor; chromatic noise is diagnostic only!
                    double lumLimit = Math.Max(0.01, 0.05 * XYZ.Y);
                    if (Sigma > lumLimit) {
                        Flag = "Instabile";
                        Quality = ReadingQuality.Unstable;
                    } else if (Noise > (c.Hdr ? 2.0 : 1.0)) {
                        Quality = RollOff ? ReadingQuality.RollOff : ReadingQuality.DarkChromaUncertain;
                    } else {
                        Quality = RollOff ? ReadingQuality.RollOff : ReadingQuality.StableAverage;
                    }
                } else if (XYZ.Y < 5.0) {
                    // Low-light (0.5 - 5 nit): experimental relaxed tolerances Max(0.01 nit, 4%) and ΔE 2.5 (HDR 3.5)
                    double lumLimit = Math.Max(0.01, 0.04 * XYZ.Y);
                    double chromaLimit = c.Hdr ? 3.5 : 2.5;
                    if (Sigma > lumLimit || Noise > chromaLimit) {
                        Flag = "Instabile";
                        Quality = ReadingQuality.Unstable;
                    } else {
                        Quality = RollOff ? ReadingQuality.RollOff : ReadingQuality.StableAverage;
                    }
                } else {
                    // Bright (>= 5 nit): strict 2% σY and ΔE 1.0 (HDR 2.0)
                    if (Sigma > 0.02 * XYZ.Y || Noise > (c.Hdr ? 2.0 : 1.0)) {
                        Flag = "Instabile";
                        Quality = ReadingQuality.Unstable;
                    } else {
                        Quality = RollOff ? ReadingQuality.RollOff : ReadingQuality.StableAverage;
                    }
                }
            }

            if (!IsChromaticValid) {
                Delta = double.NaN;
                xyY = UV = Balance;
                if (!IsPhotometricValid) Relative = double.NaN;
                Advice = BuildAdvice(c, p);
                return;
            }
            if (!p.Grey && XYZ.Y > 0.0) {
                V center = Science.UV(Science.D65);
                RadialError = (UV - center).Norm - (TargetUV - center).Norm;
            }

            if (p.Grey && XYZ.Y > 0.0) {
                Balance = c.Inverse.Apply(XYZ) * (100.0 / XYZ.Y);
                double cctVal, duvVal;
                Science.CctDuv(xyY, out cctVal, out duvVal);
                if (!double.IsNaN(cctVal) && !double.IsNaN(duvVal) && Math.Abs(duvVal) < 0.05) {
                    Temperature = cctVal;
                    Duv = duvVal;
                }
                double s = c.Signal(p.Codes.Y);
                if (!c.Hdr && s > 0.0 && s < 1.0 && XYZ.Y > 0.0) {
                    Gamma = Math.Log(XYZ.Y / c.EffectiveWhite) / Math.Log(s);
                }
            }

            Advice = (AboveMaxCLL ? "Stimolo oltre MaxCLL · " : "") + BuildAdvice(c, p);
        }

        string BuildAdvice(Setup c, Patch p) {
            if (Flag != "") return "Ripetere e verificare sonda/intervallo";
            if (RollOff) return (AboveMaxCLL ? "Stimolo oltre MaxCLL · " : "") + "Regione tone mapping (>" + c.HdrLinearPeak.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " nit) · solo analisi roll-off";
            if (Quality == ReadingQuality.DarkChromaUncertain) return "Y stabile · cromaticità incerta vicino al nero (solo fotometria)";
            if (Delta <= Math.Max(c.Hdr ? 1.0 : 0.5, 2.0 * Noise)) return Quality == ReadingQuality.SingleValid ? "Ottimo · entro soglia (1x)" : "Ottimo · entro soglia";
            if (!p.Grey) {
                string dir = !double.IsNaN(RadialError) && Math.Abs(RadialError) > 0.004
                    ? (RadialError > 0 ? "sovrasaturo" : "sottosaturo")
                    : "tinta/luminanza fuori target";
                return "CMS " + (p.Color >= 0 && p.Color < 6 ? Patterns.Six[p.Color] : "") + " · " + dir;
            }
            if (Balance.Max - Balance.Min > 2.0) {
                string dom = Balance.X == Balance.Max ? "Rosso" : Balance.Y == Balance.Max ? "Verde" : "Blu";
                string zone = c.Signal(p.Codes.Y) < 0.38 ? "Offset (ombre)" : "Gain (alte luci)";
                return "Riduci " + dom + " " + zone + " (eccesso " + (Balance.Max - 100.0).ToString("+0.0;-0.0", System.Globalization.CultureInfo.InvariantCulture) + "%)";
            }
            return "Luminanza " + (Relative > 0 ? "alta" : "bassa") + (c.IsHlg ? " · verifica HLG" : (c.IsHdr10 ? " · verifica ST.2084" : " · verifica gamma/backlight"));
        }

        static object Clean(double v) {
            return double.IsNaN(v) || double.IsInfinity(v) ? (object)null : Math.Round(v, 5);
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "id", Id },
                { "phase", Phase },
                { "name", P.Name },
                { "grey", P.Grey },
                { "color", P.Color },
                { "primarySweep", P.PrimarySweep },
                { "ire", Clean(P.Ire) },
                { "area", P.Area },
                { "master", P.Master },
                { "codes", new[] { P.Codes.X, P.Codes.Y, P.Codes.Z } },
                { "targetY", Clean(P.Target.Y) },
                { "targetX", Clean(TargetXyY.X) },
                { "targetY_xy", Clean(TargetXyY.Y) },
                { "targetU", Clean(TargetUV.X) },
                { "targetV", Clean(TargetUV.Y) },
                { "X", Clean(XYZ.X) },
                { "Y", Clean(XYZ.Y) },
                { "Z", Clean(XYZ.Z) },
                { "cx", Clean(xyY.X) },
                { "cy", Clean(xyY.Y) },
                { "cu", Clean(UV.X) },
                { "cv", Clean(UV.Y) },
                { "rPct", P.Grey ? Clean(Balance.X) : null },
                { "gPct", P.Grey ? Clean(Balance.Y) : null },
                { "bPct", P.Grey ? Clean(Balance.Z) : null },
                { "delta", Clean(Delta) },
                { "noise", Clean(Noise) },
                { "sigma", Clean(Sigma) },
                { "relPct", Clean(Relative) },
                { "gamma", Clean(Gamma) },
                { "cct", Clean(Temperature) },
                { "duv", Clean(Duv) },
                { "rollOff", RollOff },
                { "aboveMaxCLL", AboveMaxCLL },
                { "gamutClipped", GamutClipped },
                { "quality", Quality.ToString() },
                { "photoValid", IsPhotometricValid },
                { "chromaValid", IsChromaticValid },
                { "valid", IsStatisticValid },
                { "radialUv", Clean(RadialError) },
                { "flag", Flag },
                { "advice", Advice }
            };
        }
    }

    public class StatSummary {
        public int ValidCount;
        public int TotalCount;
        public double Avg;
        public double Max;
        public bool HasData { get { return ValidCount > 0; } }
    }

    public class PairedComparison {
        public int CommonValidCount;
        public int PreValidCount;
        public int PostValidCount;
        public int TotalPre;
        public int TotalPost;
        public double PreAvg;
        public double PreMax;
        public double PostAvg;
        public double PostMax;
        public double ImprovementPct;
        public bool ReferenceShifted;
        public bool Comparable;
        public bool HasCommon { get { return CommonValidCount > 0; } }
    }

    public sealed class PhotometricAnchor {
        public double White;
        public double PeakNit = double.NaN;
        public double Black;
        public bool BlackMeasured;
        public bool BlackBelowFloor;
        public bool BlackFallback;

        public static PhotometricAnchor FromSetup(Setup s, bool blackMeasured) {
            if (s == null) return new PhotometricAnchor { White = double.NaN, Black = double.NaN };
            if (s.IsHlg) {
                return new PhotometricAnchor {
                    White = s.EffectiveHlgWhite,
                    PeakNit = s.EffectiveHlgWhite,
                    Black = s.EffectiveHlgBlack,
                    BlackMeasured = blackMeasured,
                    BlackBelowFloor = s.HlgBlackBelowFloor,
                    BlackFallback = s.HlgBlackFallback
                };
            }
            if (s.IsHdr10) {
                return new PhotometricAnchor {
                    White = s.HdrDiffuseWhite,
                    PeakNit = double.NaN,
                    Black = 0.0,
                    BlackMeasured = false,
                    BlackBelowFloor = false,
                    BlackFallback = false
                };
            }
            return new PhotometricAnchor {
                White = s.EffectiveWhite,
                Black = s.EffectiveBlack,
                BlackMeasured = blackMeasured,
                BlackBelowFloor = s.BlackBelowFloor,
                BlackFallback = s.BlackFallback
            };
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "whiteNit", double.IsNaN(White) || double.IsInfinity(White) ? (object)null : Math.Round(White, 5) },
                { "peakNit", double.IsNaN(PeakNit) || double.IsInfinity(PeakNit) ? (object)null : Math.Round(PeakNit, 5) },
                { "blackNit", double.IsNaN(Black) || double.IsInfinity(Black) ? (object)null : Math.Round(Black, 6) },
                { "blackMeasured", BlackMeasured },
                { "blackBelowFloor", BlackBelowFloor },
                { "blackFallback", BlackFallback }
            };
        }
    }

    public sealed class PhotometricLevelDelta {
        public string Name;
        public double Ire;
        public double TargetY0;
        public double TargetY1;
        public double MeasuredYPre;
        public double MeasuredYPost;
        public double TotalErrPrePct;
        public double TotalErrPostPct;
        public double PureEotfErrPrePct;
        public double PureEotfErrPostPct;

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "name", Name },
                { "ire", Math.Round(Ire, 2) },
                { "targetY0", Math.Round(TargetY0, 5) },
                { "targetY1", Math.Round(TargetY1, 5) },
                { "measuredYPre", Math.Round(MeasuredYPre, 5) },
                { "measuredYPost", Math.Round(MeasuredYPost, 5) },
                { "totalErrPrePct", Math.Round(TotalErrPrePct, 4) },
                { "totalErrPostPct", Math.Round(TotalErrPostPct, 4) },
                { "pureEotfErrPrePct", Math.Round(PureEotfErrPrePct, 4) },
                { "pureEotfErrPostPct", Math.Round(PureEotfErrPostPct, 4) }
            };
        }
    }

    public sealed class PhotometricDecomposition {
        public PhotometricAnchor PreAnchor;
        public PhotometricAnchor PostAnchor;
        public double DeltaWhitePct = double.NaN;
        public int LevelCount;
        public double PreTotalMeanAbsYPct = double.NaN;
        public double PostTotalMeanAbsYPct = double.NaN;
        public double DeltaTotalMeanAbsYPct = double.NaN;
        public double PrePureEotfMeanAbsYPct = double.NaN;
        public double PostPureEotfMeanAbsYPct = double.NaN;
        public double DeltaPureEotfMeanAbsYPct = double.NaN;
        public double MaxAbsTotalYPctPre = double.NaN;
        public double MaxAbsTotalYPctPost = double.NaN;
        public double MaxAbsPureEotfYPctPre = double.NaN;
        public double MaxAbsPureEotfYPctPost = double.NaN;
        public List<PhotometricLevelDelta> Levels = new List<PhotometricLevelDelta>();
        public bool HasData { get { return LevelCount > 0; } }

        static object Clean(double v) {
            return double.IsNaN(v) || double.IsInfinity(v) ? (object)null : Math.Round(v, 5);
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "preAnchor", PreAnchor == null ? null : PreAnchor.ToDto() },
                { "postAnchor", PostAnchor == null ? null : PostAnchor.ToDto() },
                { "deltaWhitePct", Clean(DeltaWhitePct) },
                { "levelCount", LevelCount },
                { "preTotalMeanAbsYPct", Clean(PreTotalMeanAbsYPct) },
                { "postTotalMeanAbsYPct", Clean(PostTotalMeanAbsYPct) },
                { "deltaTotalMeanAbsYPctPp", Clean(DeltaTotalMeanAbsYPct) },
                { "prePureEotfMeanAbsYPct", Clean(PrePureEotfMeanAbsYPct) },
                { "postPureEotfMeanAbsYPct", Clean(PostPureEotfMeanAbsYPct) },
                { "deltaPureEotfMeanAbsYPctPp", Clean(DeltaPureEotfMeanAbsYPct) },
                { "maxAbsTotalYPctPre", Clean(MaxAbsTotalYPctPre) },
                { "maxAbsTotalYPctPost", Clean(MaxAbsTotalYPctPost) },
                { "maxAbsPureEotfYPctPre", Clean(MaxAbsPureEotfYPctPre) },
                { "maxAbsPureEotfYPctPost", Clean(MaxAbsPureEotfYPctPost) },
                { "levels", Levels.Select(l => l.ToDto()).ToArray() }
            };
        }
    }

    public sealed class DomainGateCriteria {
        public double MaxWhiteLossPct = 2.0;
        public double MaxWhiteRisePct = double.NaN;
        public bool AllowPassiveWhiteOffset;
        internal bool SymmetricWhiteLimit;
        public double MaxTotalYRegressionPp = 0.5;
        public double MaxPureEotfRegressionPp = 0.5;
        public double MaxColorDeRegression = 0.35;
        public bool RequireGrayImprovement = true;
        public bool EnforcePhotometricGuards = true;

        public static DomainGateCriteria AdioSdrV1PreRegistered() {
            return new DomainGateCriteria {
                MaxWhiteLossPct = 2.0,
                MaxTotalYRegressionPp = 0.5,
                MaxPureEotfRegressionPp = 0.5,
                MaxColorDeRegression = 0.35,
                RequireGrayImprovement = true,
                EnforcePhotometricGuards = true
            };
        }

        public static DomainGateCriteria AdioHdr10Wb2PreRegistered(bool passiveGain = false) {
            return new DomainGateCriteria {
                MaxWhiteLossPct = passiveGain ? 10.0 : 5.0,
                MaxWhiteRisePct = 4.5,
                AllowPassiveWhiteOffset = passiveGain,
                MaxTotalYRegressionPp = 2.0,
                MaxPureEotfRegressionPp = 1.5,
                MaxColorDeRegression = 0.40,
                RequireGrayImprovement = true,
                EnforcePhotometricGuards = true
            };
        }

        public static DomainGateCriteria AdioHlgWb2PreRegistered(bool passiveGain = false) {
            return new DomainGateCriteria {
                MaxWhiteLossPct = passiveGain ? 10.0 : 5.0,
                MaxWhiteRisePct = 4.5,
                AllowPassiveWhiteOffset = passiveGain,
                MaxTotalYRegressionPp = 2.0,
                MaxPureEotfRegressionPp = 1.5,
                MaxColorDeRegression = 0.40,
                RequireGrayImprovement = true,
                EnforcePhotometricGuards = true
            };
        }
    }

    public sealed class DomainVerificationResult {
        public PhotometricDecomposition Photometry;
        public int GrayCount;
        public int ColorCount;
        public double PreGrayRmsUvMilli = double.NaN;
        public double PostGrayRmsUvMilli = double.NaN;
        public double PreGrayMaxUvMilli = double.NaN;
        public double PostGrayMaxUvMilli = double.NaN;
        public double PreGrayRmsDe = double.NaN;
        public double PostGrayRmsDe = double.NaN;
        public double PreGrayRmsDeChroma = double.NaN;
        public double PostGrayRmsDeChroma = double.NaN;
        public double PostGrayRmsDePassiveScaled = double.NaN;
        public double PostColorRmsDePassiveScaled = double.NaN;
        public double PreGrayNoise = double.NaN;
        public double PostGrayNoise = double.NaN;
        public double PreColorRmsDe = double.NaN;
        public double PostColorRmsDe = double.NaN;
        public double PreColorMaxDe = double.NaN;
        public double PostColorMaxDe = double.NaN;
        public double PreColorNoise = double.NaN;
        public double PostColorNoise = double.NaN;
        public double PreOverallRmsDe = double.NaN;
        public double PostOverallRmsDe = double.NaN;
        public bool PassDeltaWhite;
        public bool PassTotalY;
        public bool PassPureEotf;
        public bool PassGrayDomain;
        public bool PassColorDomain;
        public bool Passed;
        public List<string> RejectionReasons = new List<string>();
        public List<string> Warnings = new List<string>();

        static object Clean(double v) {
            return double.IsNaN(v) || double.IsInfinity(v) ? (object)null : Math.Round(v, 5);
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "passed", Passed },
                { "passDeltaWhite", PassDeltaWhite },
                { "passTotalY", PassTotalY },
                { "passPureEotf", PassPureEotf },
                { "passGrayDomain", PassGrayDomain },
                { "passColorDomain", PassColorDomain },
                { "rejectionReasons", RejectionReasons.ToArray() },
                { "warnings", Warnings.ToArray() },
                { "grayCount", GrayCount },
                { "colorCount", ColorCount },
                { "preGrayRmsUvMilli", Clean(PreGrayRmsUvMilli) },
                { "postGrayRmsUvMilli", Clean(PostGrayRmsUvMilli) },
                { "preGrayMaxUvMilli", Clean(PreGrayMaxUvMilli) },
                { "postGrayMaxUvMilli", Clean(PostGrayMaxUvMilli) },
                { "preGrayRmsDe", Clean(PreGrayRmsDe) },
                { "postGrayRmsDe", Clean(PostGrayRmsDe) },
                { "preColorRmsDe", Clean(PreColorRmsDe) },
                { "postColorRmsDe", Clean(PostColorRmsDe) },
                { "preColorMaxDe", Clean(PreColorMaxDe) },
                { "postColorMaxDe", Clean(PostColorMaxDe) },
                { "preOverallRmsDe", Clean(PreOverallRmsDe) },
                { "postOverallRmsDe", Clean(PostOverallRmsDe) },
                { "photometry", Photometry == null ? null : Photometry.ToDto() }
            };
        }
    }

    public static class Metrics {
        // Computes DeltaE statistics strictly on valid readings. Never falls back to invalid/roll-off readings.
        public static StatSummary Summarize(IEnumerable<Reading> rows) {
            var all = rows == null ? new List<Reading>() : rows.ToList();
            var valid = all.Where(r => r != null && r.IsStatisticValid && !double.IsNaN(r.Delta)).ToList();
            var s = new StatSummary { ValidCount = valid.Count, TotalCount = all.Count, Avg = double.NaN, Max = double.NaN };
            if (valid.Count > 0) {
                s.Avg = valid.Average(r => r.Delta);
                s.Max = valid.Max(r => r.Delta);
            }
            return s;
        }

        // Full physical patch identity: combines stimulus name, SDR/HDR mode, Full/Limited range, transfer curve,
        // quantized RGB codes, window area, background code, Master, MaxCLL, MaxFALL, and Grey flag.
        public static string PatchKey(Patch p) {
            if (p == null) return "";
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0}|hdr={1}|lim={2}|tf={3:0.##}|{4:0},{5:0},{6:0}|a={7:R}|bg={8:0}|m={9}|cll={10}|fall={11}|g={12}|pass={13}",
                p.Name ?? "", p.IsHdr ? 1 : 0, p.IsLimited ? 1 : 0, p.GammaSetting,
                p.Codes.X, p.Codes.Y, p.Codes.Z, p.Area, p.Back, p.IsHdr ? p.Master : 0,
                p.IsHdr ? p.CLL : 0, p.Fall, p.Grey ? 1 : 0, p.Passthrough);
        }

        // Strict Pre vs Post comparison on the exact intersection of physically identical patches valid in BOTH sessions.
        public static PairedComparison ComparePaired(IEnumerable<Reading> preRows, IEnumerable<Reading> postRows) {
            var pre = preRows == null ? new List<Reading>() : preRows.Where(r => r != null).ToList();
            var post = postRows == null ? new List<Reading>() : postRows.Where(r => r != null).ToList();
            var preValid = pre.Where(r => r.IsStatisticValid && !double.IsNaN(r.Delta)).ToList();
            var postValid = post.Where(r => r.IsStatisticValid && !double.IsNaN(r.Delta)).ToList();

            var res = new PairedComparison {
                TotalPre = pre.Count,
                TotalPost = post.Count,
                PreValidCount = preValid.Count,
                PostValidCount = postValid.Count,
                PreAvg = double.NaN,
                PreMax = double.NaN,
                PostAvg = double.NaN,
                PostMax = double.NaN,
                ImprovementPct = double.NaN
            };

            // Group valid post patches by exact physical patch key (preserving order if duplicated)
            var postQueues = new Dictionary<string, Queue<Reading>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in postValid) {
                string key = PatchKey(r.P);
                Queue<Reading> q;
                if (!postQueues.TryGetValue(key, out q)) { q = new Queue<Reading>(); postQueues[key] = q; }
                q.Enqueue(r);
            }

            var commonPre = new List<Reading>();
            var commonPost = new List<Reading>();
            foreach (var r in preValid) {
                string key = PatchKey(r.P);
                Queue<Reading> q;
                if (postQueues.TryGetValue(key, out q) && q.Count > 0) {
                    var pr = q.Dequeue();
                    commonPre.Add(r);
                    commonPost.Add(pr);
                    if (r.P != null && pr.P != null && r.P.Target.Y > 1.0) {
                        double relDiff = Math.Abs(pr.P.Target.Y - r.P.Target.Y) / r.P.Target.Y;
                        if (relDiff > 0.02) res.ReferenceShifted = true;
                    }
                }
            }

            res.CommonValidCount = commonPre.Count;
            // Sequence order matters on displays with thermal memory and local dimming.
            res.Comparable = res.HasCommon && pre.Count == post.Count && pre.Zip(post, (a, b) =>
                PatchKey(a.P) == PatchKey(b.P) && a.Conditions == b.Conditions && a.Reference == b.Reference
                && a.P.Target.X == b.P.Target.X && a.P.Target.Y == b.P.Target.Y && a.P.Target.Z == b.P.Target.Z
                && a.Quality == b.Quality && (a.IsStatisticValid || a.RollOff && a.IsPhotometricValid
                    || a.Quality == ReadingQuality.BelowMeterFloor || a.Quality == ReadingQuality.DarkChromaUncertain))
                .All(match => match);
            if (commonPre.Count > 0) {
                res.PreAvg = commonPre.Average(r => r.Delta);
                res.PreMax = commonPre.Max(r => r.Delta);
                res.PostAvg = commonPost.Average(r => r.Delta);
                res.PostMax = commonPost.Max(r => r.Delta);
                // Kept for consumers of the exploratory intersection. Display only when Comparable.
                if (res.PreAvg > 0) res.ImprovementPct = 100.0 * (res.PreAvg - res.PostAvg) / res.PreAvg;
            }
            return res;
        }

        static double DecodeForAnchor(Setup baseSetup, PhotometricAnchor anchor, double signal) {
            double s = Science.Clamp(signal, 0.0, 1.0);
            if (baseSetup.IsHdr10) return Science.Nits(s);
            double w = anchor != null && !double.IsNaN(anchor.White) && anchor.White > 0.0 ? anchor.White : baseSetup.EffectiveWhite;
            double b = anchor != null && !double.IsNaN(anchor.Black) && anchor.Black >= 0.0 ? anchor.Black : baseSetup.EffectiveBlack;
            if (baseSetup.IsHlg) {
                double gHlg = baseSetup.HlgAutoGamma ? Science.HlgSystemGamma(w) : Science.Clamp(baseSetup.HlgGammaOverride, 0.80, 2.00);
                return Science.HlgEotf(s, w, b, gHlg);
            }
            double g = baseSetup.EffectiveGamma;
            if (g == 0.0) return Science.BT1886(s, w, b);
            return w * Math.Pow(s, g);
        }

        // Exact decomposition of physical luminance error into anchor shift (W_0, B_0 -> W_1, B_1) and pure EOTF shape error.
        // All mean metrics are Mean Absolute Percentage Error (MAPE) so + and - deviations can never cancel out.
        public static PhotometricDecomposition ComputePhotometricDecomposition(
            Setup baseSetup, PhotometricAnchor preAnchor, PhotometricAnchor postAnchor,
            IEnumerable<Reading> preReadings, IEnumerable<Reading> postReadings) {
            var res = new PhotometricDecomposition {
                PreAnchor = preAnchor,
                PostAnchor = postAnchor
            };
            if (baseSetup == null) return res;
            if (preAnchor != null && postAnchor != null && preAnchor.White > 0.0 && !double.IsNaN(preAnchor.White) && !double.IsNaN(postAnchor.White)) {
                res.DeltaWhitePct = 100.0 * (postAnchor.White / preAnchor.White - 1.0);
            }

            var preList = preReadings == null ? new List<Reading>() : preReadings.Where(r => r != null && r.P != null && r.P.Grey && r.IsPhotometricValid && !double.IsNaN(r.XYZ.Y) && r.XYZ.Y > 0.0).ToList();
            var postList = postReadings == null ? new List<Reading>() : postReadings.Where(r => r != null && r.P != null && r.P.Grey && r.IsPhotometricValid && !double.IsNaN(r.XYZ.Y) && r.XYZ.Y > 0.0).ToList();

            var goal = baseSetup.ActiveGoal;
            var targetAnchor = goal == null ? null : new PhotometricAnchor { White = goal.Target, Black = preAnchor.Black };
            var postQueues = new Dictionary<string, Queue<Reading>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in postList) {
                string key = PatchKey(r.P);
                Queue<Reading> q;
                if (!postQueues.TryGetValue(key, out q)) { q = new Queue<Reading>(); postQueues[key] = q; }
                q.Enqueue(r);
            }

            foreach (var preR in preList) {
                if (baseSetup.IsHdr10 && preR.RollOff) continue;
                string key = PatchKey(preR.P);
                Queue<Reading> q;
                if (!postQueues.TryGetValue(key, out q) || q.Count == 0) continue;
                var postR = q.Dequeue();
                if (baseSetup.IsHdr10 && postR.RollOff) continue;
                double sig = Patch.EffectiveSignal(baseSetup, preR.P.Codes).Y;
                if (sig <= 0.0) continue;
                double yRef0, yRef1, purePre, purePost, totPre, totPost;
                if (baseSetup.IsHdr10) {
                    double preScale = (preAnchor != null && preAnchor.White > 0.0 && baseSetup.HdrDiffuseWhite > 0.0)
                        ? (preAnchor.White / baseSetup.HdrDiffuseWhite) : 1.0;
                    double postScale = (postAnchor != null && postAnchor.White > 0.0 && baseSetup.HdrDiffuseWhite > 0.0)
                        ? (postAnchor.White / baseSetup.HdrDiffuseWhite) : preScale;
                    yRef0 = preR.P.Target.Y;
                    yRef1 = yRef0 * postScale;
                    if (yRef0 <= 0.0 || yRef1 <= 0.0 || double.IsNaN(yRef0) || double.IsNaN(yRef1)) continue;
                    purePre = 100.0 * (preR.XYZ.Y / (yRef0 * preScale) - 1.0);
                    purePost = 100.0 * (postR.XYZ.Y / (yRef0 * postScale) - 1.0);
                    totPre = 100.0 * (preR.XYZ.Y / yRef0 - 1.0);
                    totPost = 100.0 * (postR.XYZ.Y / yRef0 - 1.0);
                } else {
                    yRef0 = preAnchor != null ? DecodeForAnchor(baseSetup, preAnchor, sig) : preR.P.Target.Y;
                    yRef1 = postAnchor != null ? DecodeForAnchor(baseSetup, postAnchor, sig) : yRef0;
                    if (yRef0 <= 0.0 || yRef1 <= 0.0 || double.IsNaN(yRef0) || double.IsNaN(yRef1)) continue;
                    purePre = 100.0 * (preR.XYZ.Y / yRef0 - 1.0);
                    if (targetAnchor != null) yRef0 = DecodeForAnchor(baseSetup, targetAnchor, sig);
                    totPre = 100.0 * (preR.XYZ.Y / yRef0 - 1.0);
                    totPost = 100.0 * (postR.XYZ.Y / yRef0 - 1.0);
                    purePost = 100.0 * (postR.XYZ.Y / yRef1 - 1.0);
                }
                res.Levels.Add(new PhotometricLevelDelta {
                    Name = preR.P.Name,
                    Ire = preR.P.Ire,
                    TargetY0 = yRef0,
                    TargetY1 = yRef1,
                    MeasuredYPre = preR.XYZ.Y,
                    MeasuredYPost = postR.XYZ.Y,
                    TotalErrPrePct = totPre,
                    TotalErrPostPct = totPost,
                    PureEotfErrPrePct = purePre,
                    PureEotfErrPostPct = purePost
                });
            }

            res.LevelCount = res.Levels.Count;
            if (res.LevelCount > 0) {
                res.PreTotalMeanAbsYPct = res.Levels.Average(l => Math.Abs(l.TotalErrPrePct));
                res.PostTotalMeanAbsYPct = res.Levels.Average(l => Math.Abs(l.TotalErrPostPct));
                res.DeltaTotalMeanAbsYPct = res.PostTotalMeanAbsYPct - res.PreTotalMeanAbsYPct;

                res.PrePureEotfMeanAbsYPct = res.Levels.Average(l => Math.Abs(l.PureEotfErrPrePct));
                res.PostPureEotfMeanAbsYPct = res.Levels.Average(l => Math.Abs(l.PureEotfErrPostPct));
                res.DeltaPureEotfMeanAbsYPct = res.PostPureEotfMeanAbsYPct - res.PrePureEotfMeanAbsYPct;

                res.MaxAbsTotalYPctPre = res.Levels.Max(l => Math.Abs(l.TotalErrPrePct));
                res.MaxAbsTotalYPctPost = res.Levels.Max(l => Math.Abs(l.TotalErrPostPct));
                res.MaxAbsPureEotfYPctPre = res.Levels.Max(l => Math.Abs(l.PureEotfErrPrePct));
                res.MaxAbsPureEotfYPctPost = res.Levels.Max(l => Math.Abs(l.PureEotfErrPostPct));
            }
            return res;
        }

        internal static DomainVerificationResult MeasureDomains(
            Setup baseSetup, PhotometricAnchor preAnchor, PhotometricAnchor postAnchor,
            IEnumerable<Reading> preReadings, IEnumerable<Reading> postReadings) {
            var res = new DomainVerificationResult {
                Photometry = ComputePhotometricDecomposition(baseSetup, preAnchor, postAnchor, preReadings, postReadings)
            };

            var preAll = preReadings == null ? new List<Reading>() : preReadings.Where(r => r != null && r.P != null && r.IsAutoCalValid && !double.IsNaN(r.Delta)).ToList();
            var postAll = postReadings == null ? new List<Reading>() : postReadings.Where(r => r != null && r.P != null && r.IsAutoCalValid && !double.IsNaN(r.Delta)).ToList();

            var postQueues = new Dictionary<string, Queue<Reading>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in postAll) {
                string key = PatchKey(r.P);
                Queue<Reading> q;
                if (!postQueues.TryGetValue(key, out q)) { q = new Queue<Reading>(); postQueues[key] = q; }
                q.Enqueue(r);
            }

            var preGrays = new List<Reading>();
            var postGrays = new List<Reading>();
            var preColors = new List<Reading>();
            var postColors = new List<Reading>();
            var preCommon = new List<Reading>();
            var postCommon = new List<Reading>();

            foreach (var preR in preAll) {
                string key = PatchKey(preR.P);
                Queue<Reading> q;
                if (!postQueues.TryGetValue(key, out q) || q.Count == 0) continue;
                var postR = q.Dequeue();
                preCommon.Add(preR);
                postCommon.Add(postR);
                if (preR.P.Grey) { preGrays.Add(preR); postGrays.Add(postR); }
                else { preColors.Add(preR); postColors.Add(postR); }
            }

            Setup postHlgSetup = null;
            if (baseSetup != null && baseSetup.IsHlg && postAnchor != null && postAnchor.White > 0.0) {
                postHlgSetup = baseSetup.Clone();
                postHlgSetup.HlgMeasuredWhite = postAnchor.White;
                if (!double.IsNaN(postAnchor.Black) && postAnchor.Black >= 0.0)
                    postHlgSetup.HlgMeasuredBlack = postAnchor.Black;
            }
            Func<Reading, double> evalPostDe = r => postHlgSetup != null
                ? Science.ITP(r.XYZ, r.P.WithReference(postHlgSetup).Target)
                : r.Delta;

            if (preCommon.Count > 0) {
                res.PreOverallRmsDe = Math.Sqrt(preCommon.Average(r => r.Delta * r.Delta));
                res.PostOverallRmsDe = Math.Sqrt(postCommon.Average(r => { double d = evalPostDe(r); return d * d; }));
            }

            res.GrayCount = preGrays.Count;
            if (res.GrayCount > 0) {
                res.PreGrayRmsDe = Math.Sqrt(preGrays.Average(r => r.Delta * r.Delta));
                res.PostGrayRmsDe = Math.Sqrt(postGrays.Average(r => { double d = evalPostDe(r); return d * d; }));
                res.PreGrayNoise = Math.Sqrt(preGrays.Average(r => r.Noise * r.Noise));
                res.PostGrayNoise = Math.Sqrt(postGrays.Average(r => r.Noise * r.Noise));
                var preUvs = preGrays.Select(r => 1000.0 * (r.UV - r.TargetUV).Norm).ToList();
                var postUvs = postGrays.Select(r => 1000.0 * (r.UV - r.TargetUV).Norm).ToList();
                res.PreGrayRmsUvMilli = Math.Sqrt(preUvs.Average(x => x * x));
                res.PostGrayRmsUvMilli = Math.Sqrt(postUvs.Average(x => x * x));
                res.PreGrayMaxUvMilli = preUvs.Max();
                res.PostGrayMaxUvMilli = postUvs.Max();
                if (baseSetup != null && baseSetup.IsHdr10) {
                    res.PreGrayRmsDeChroma = Math.Sqrt(preGrays.Average(r => {
                        double di, dc; Science.ItpComponents(r.XYZ, r.P.Target, out di, out dc); return dc * dc;
                    }));
                    res.PostGrayRmsDeChroma = Math.Sqrt(postGrays.Average(r => {
                        double di, dc; Science.ItpComponents(r.XYZ, r.P.Target, out di, out dc); return dc * dc;
                    }));
                    double pScale = (preAnchor != null && postAnchor != null && postAnchor.White > 0.0 && postAnchor.White < preAnchor.White)
                        ? (preAnchor.White / postAnchor.White) : 1.0;
                    res.PostGrayRmsDePassiveScaled = Math.Sqrt(postGrays.Average(r => {
                        double d = Science.ITP(r.XYZ * pScale, r.P.Target); return d * d;
                    }));
                }
            }

            res.ColorCount = preColors.Count;
            if (res.ColorCount > 0) {
                res.PreColorRmsDe = Math.Sqrt(preColors.Average(r => r.Delta * r.Delta));
                res.PostColorRmsDe = Math.Sqrt(postColors.Average(r => { double d = evalPostDe(r); return d * d; }));
                res.PreColorMaxDe = preColors.Max(r => r.Delta);
                res.PostColorMaxDe = postColors.Max(r => evalPostDe(r));
                res.PreColorNoise = Math.Sqrt(preColors.Average(r => r.Noise * r.Noise));
                res.PostColorNoise = Math.Sqrt(postColors.Average(r => r.Noise * r.Noise));
                if (baseSetup != null && baseSetup.IsHdr10) {
                    double pScale = (preAnchor != null && postAnchor != null && postAnchor.White > 0.0 && postAnchor.White < preAnchor.White)
                        ? (preAnchor.White / postAnchor.White) : 1.0;
                    res.PostColorRmsDePassiveScaled = Math.Sqrt(postColors.Average(r => {
                        double d = Science.ITP(r.XYZ * pScale, r.P.Target); return d * d;
                    }));
                }
            }

            return res;
        }

        public static DomainVerificationResult EvaluateDomainGate(
            Setup baseSetup, PhotometricAnchor preAnchor, PhotometricAnchor postAnchor,
            IEnumerable<Reading> preReadings, IEnumerable<Reading> postReadings,
            DomainGateCriteria criteria) {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var crit = criteria ?? DomainGateCriteria.AdioSdrV1PreRegistered();
            var res = MeasureDomains(baseSetup, preAnchor, postAnchor, preReadings, postReadings);
            // 1. Photometric guards (SDR Relative Y, HLG relative Lw, HDR10 linear anchor)
            bool enforceSdrPhoto = crit.EnforcePhotometricGuards && baseSetup != null &&
                (!baseSetup.Hdr || (preAnchor != null && postAnchor != null && preAnchor.White > 0.0 && postAnchor.White > 0.0));
            if (!enforceSdrPhoto) {
                res.PassDeltaWhite = true;
                res.PassTotalY = true;
                res.PassPureEotf = true;
            } else {
                double riseLimit = !double.IsNaN(crit.MaxWhiteRisePct) ? crit.MaxWhiteRisePct : crit.MaxWhiteLossPct;
                bool checkUpper = crit.SymmetricWhiteLimit || !double.IsNaN(crit.MaxWhiteRisePct);
                res.PassDeltaWhite = !double.IsNaN(res.Photometry.DeltaWhitePct)
                    && res.Photometry.DeltaWhitePct >= -crit.MaxWhiteLossPct - 1e-9
                    && (!checkUpper || res.Photometry.DeltaWhitePct <= riseLimit + 1e-9);
                if (baseSetup.ActiveGoal != null)
                    res.PassDeltaWhite = postAnchor != null && baseSetup.ActiveGoal.Contains(postAnchor.White);
                if (!res.PassDeltaWhite && baseSetup.ActiveGoal != null) {
                    res.RejectionReasons.Add("Bianco fuori obiettivo · " + baseSetup.ActiveGoal.Description());
                } else if (!res.PassDeltaWhite) {
                    res.RejectionReasons.Add(string.Format(inv,
                        !double.IsNaN(crit.MaxWhiteRisePct)
                            ? "ΔW = {0:+0.00;-0.00;0.00}% (intervallo ammesso -{1:0.0}%..+{2:0.0}%)"
                            : crit.SymmetricWhiteLimit ? "ΔW = {0:+0.00;-0.00;0.00}% (limite ±{1:0.0}%)" :
                                "Guardia δ_W violata: ΔW = {0:+0.00;-0.00;0.00}% (limite minimo -{1:0.0}%)",
                        res.Photometry.DeltaWhitePct, crit.MaxWhiteLossPct, riseLimit));
                }

                // Only the measured uniform white offset within the operator's tolerance (or passive
                // RGB Gain attenuation needed to reach D65 without raising panel light) is allowed on
                // top of the original Y budget. Pure EOTF curve shape still has its own strict gate.
                double totalLimit = crit.MaxTotalYRegressionPp;
                if (baseSetup.ActiveGoal != null && postAnchor != null) {
                    var g = baseSetup.ActiveGoal;
                    totalLimit += 100 * Math.Min(g.Tolerance, Math.Abs(postAnchor.White - g.Target)) / g.Target;
                } else if (crit.AllowPassiveWhiteOffset && !double.IsNaN(res.Photometry.DeltaWhitePct) && res.Photometry.DeltaWhitePct < 0.0) {
                    totalLimit += -res.Photometry.DeltaWhitePct;
                }
                res.PassTotalY = res.Photometry.HasData
                    && !double.IsNaN(res.Photometry.DeltaTotalMeanAbsYPct)
                    && res.Photometry.DeltaTotalMeanAbsYPct <= totalLimit + 1e-9;
                if (!res.PassTotalY) {
                    res.RejectionReasons.Add(string.Format(inv,
                        "Guardia δ_Y,tot violata: MAPE Y fisico {0:0.00}% → {1:0.00}% ({2:+0.00;-0.00;0.00} pp > +{3:0.00} pp)",
                        res.Photometry.PreTotalMeanAbsYPct, res.Photometry.PostTotalMeanAbsYPct,
                        res.Photometry.DeltaTotalMeanAbsYPct, totalLimit));
                }

                res.PassPureEotf = res.Photometry.HasData
                    && !double.IsNaN(res.Photometry.DeltaPureEotfMeanAbsYPct)
                    && res.Photometry.DeltaPureEotfMeanAbsYPct <= crit.MaxPureEotfRegressionPp + 1e-9;
                if (!res.PassPureEotf) {
                    res.RejectionReasons.Add(string.Format(inv,
                        "Guardia δ_EOTF violata: MAPE EOTF pura {0:0.00}% → {1:0.00}% ({2:+0.00;-0.00;0.00} pp > +{3:0.00} pp)",
                        res.Photometry.PrePureEotfMeanAbsYPct, res.Photometry.PostPureEotfMeanAbsYPct,
                        res.Photometry.DeltaPureEotfMeanAbsYPct, crit.MaxPureEotfRegressionPp));
                }
            }

            // 2. Gray domain: must improve beyond noise floor (never masked by color domain!)
            if (res.GrayCount == 0) {
                res.PassGrayDomain = !crit.RequireGrayImprovement;
                if (!res.PassGrayDomain) res.RejectionReasons.Add("Dominio grigi assente nella verifica indipendente.");
            } else {
                double gFloor = Math.Max(baseSetup != null && baseSetup.IsHdr ? 0.20 : 0.015, Math.Max(res.PreGrayNoise, res.PostGrayNoise) * 0.55);
                if (crit.RequireGrayImprovement) {
                    bool deImproved = res.PostGrayRmsDe + gFloor < res.PreGrayRmsDe;
                    bool uvImprovedNoDeReg = res.PostGrayRmsUvMilli < res.PreGrayRmsUvMilli * 0.90 && res.PostGrayRmsDe <= res.PreGrayRmsDe + gFloor;
                    bool hdr10ChromaImproved = false;
                    if (baseSetup != null && baseSetup.IsHdr10) {
                        bool chromaOk = !double.IsNaN(res.PostGrayRmsDeChroma)
                            && res.PostGrayRmsDeChroma + gFloor < res.PreGrayRmsDeChroma
                            && res.PostGrayRmsUvMilli < res.PreGrayRmsUvMilli;
                        bool itpSafe = res.PostGrayRmsDe <= res.PreGrayRmsDe + gFloor
                            || (crit.AllowPassiveWhiteOffset && !double.IsNaN(res.PostGrayRmsDePassiveScaled)
                                && res.PostGrayRmsDePassiveScaled + gFloor < res.PreGrayRmsDe);
                        hdr10ChromaImproved = chromaOk && itpSafe;
                    }
                    res.PassGrayDomain = deImproved || uvImprovedNoDeReg || hdr10ChromaImproved;
                    if (!res.PassGrayDomain) {
                        res.RejectionReasons.Add(string.Format(inv,
                            "Dominio grigi non migliorato: RMS ΔE {0:0.00} → {1:0.00} (soglia rumore {2:0.00}), RMS Δu'v' {3:0.00} → {4:0.00} m-u'v'",
                            res.PreGrayRmsDe, res.PostGrayRmsDe, gFloor, res.PreGrayRmsUvMilli, res.PostGrayRmsUvMilli));
                    }
                } else {
                    res.PassGrayDomain = res.PostGrayRmsDe <= res.PreGrayRmsDe + gFloor;
                    if (!res.PassGrayDomain) {
                        res.RejectionReasons.Add(string.Format(inv,
                            "Regressione dominio grigi: RMS ΔE {0:0.00} → {1:0.00}", res.PreGrayRmsDe, res.PostGrayRmsDe));
                    }
                }
            }

            // 3. Color domain: must not regress beyond tolerance + noise
            if (res.ColorCount == 0) {
                res.PassColorDomain = true;
            } else {
                double cTol = Math.Max(crit.MaxColorDeRegression, Math.Max(res.PreColorNoise, res.PostColorNoise) * 0.85);
                double effPostColorDe = (baseSetup != null && baseSetup.IsHdr10 && crit.AllowPassiveWhiteOffset && !double.IsNaN(res.PostColorRmsDePassiveScaled))
                    ? Math.Min(res.PostColorRmsDe, res.PostColorRmsDePassiveScaled)
                    : res.PostColorRmsDe;
                res.PassColorDomain = effPostColorDe <= res.PreColorRmsDe + cTol;
                if (!res.PassColorDomain) {
                    res.RejectionReasons.Add(string.Format(inv,
                        "Regressione dominio colore/gamut: RMS ΔE {0:0.00} → {1:0.00} (tolleranza +{2:0.00})",
                        res.PreColorRmsDe, effPostColorDe, cTol));
                }
            }

            res.Passed = res.PassDeltaWhite && res.PassTotalY && res.PassPureEotf && res.PassGrayDomain && res.PassColorDomain;
            return res;
        }

        // Advisory estimator of the HDR10 tone-mapping roll-off knee (in nit) from measured PQ grayscale.
        // Normalizes against linear mid-luminance tracking (50..220 nit) AND requires local slope < 0.65
        // so a uniform EOTF tracking offset is never misidentified as tone-mapping roll-off.
        public static double EstimateHdrRollOff(IEnumerable<Reading> rows) {
            if (rows == null) return double.NaN;
            var greys = rows
                .Where(r => r != null && r.P != null && r.P.Grey && r.IsPhotometricValid && r.Flag == "" && r.P.Target.Y >= 50.0 && r.XYZ.Y > 0.0)
                .OrderBy(r => r.P.Target.Y)
                .ToList();
            if (greys.Count < 3) return double.NaN;

            var basePts = greys.Where(r => r.P.Target.Y >= 50.0 && r.P.Target.Y <= 220.0).Select(r => r.XYZ.Y / r.P.Target.Y).ToList();
            double baselineRatio = basePts.Count > 0 ? Science.Clamp(basePts.Average(), 0.70, 1.30) : 1.0;

            double prevT = greys[0].P.Target.Y;
            double prevY = greys[0].XYZ.Y;
            double prevRel = (prevY / prevT) / baselineRatio;
            for (int i = 1; i < greys.Count; i++) {
                double curT = greys[i].P.Target.Y;
                double curY = greys[i].XYZ.Y;
                double dT = curT - prevT;
                if (dT < 10.0) continue;
                double curRel = (curY / curT) / baselineRatio;
                double localSlope = ((curY - prevY) / dT) / baselineRatio;
                if (curT >= 200.0 && curRel < 0.90 && localSlope < 0.65) {
                    double knee = curT;
                    if (prevRel > 0.92 && prevRel > curRel) {
                        double frac = (prevRel - 0.92) / (prevRel - curRel);
                        knee = prevT + Science.Clamp(frac, 0.0, 1.0) * dT;
                    }
                    knee = Math.Round(Science.Clamp(knee, 200.0, 4000.0) / 10.0) * 10.0;
                    return knee;
                }
                prevT = curT;
                prevY = curY;
                prevRel = curRel;
            }
            return double.NaN;
        }
    }

    public class TvAuditItem {
        public string Field;
        public string Value;
        public string Severity; // "ok", "warn", "info"
        public string Message;
    }
}
