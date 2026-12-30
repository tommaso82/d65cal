// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Threading;

namespace D65Cal {
    public interface IControls {
        string Context { get; }
        bool IsRealHardware { get; }
        int[] Snapshot();
        void Change(int index, int value);
        void SetJournalPath(string path);
        void PrepareForCalibration(CalibrationOptions opts, string journalPath, Action<string> log);
        void PrepareStage(bool enableWb20, bool enableCms, Action<string> log);
        void RestoreState(int[] targetValues, Action<string> log);
        int MinBound(int index);
        int MaxBound(int index);
        int Bound(int index);
    }

    internal interface ISimulatedPanelLight : ITargetPanelLight { void RestoreLight(); }

    public sealed class VirtualTv : IControls, IMeter, ISimulatedPanelLight {
        public readonly Setup C;
        public string Context { get; set; }
        public bool IsRealHardware { get { return false; } }
        public bool Connected = true;
        public bool Flat = false;
        public double Noise = 0.00045;
        public double SensorLimit = 5000.0;
        public double PanelWhite;
        public double PanelBlack;
        // The simulated panel never follows a later change to the requested target.
        public double PanelGamma, DriftPerRead, DarkNoise, Coupling = 0.0004, LightTint;
        public double HdrRollOffStart = 350.0;
        public double HdrRollOffSpan = 550.0;
        public double HlgPanelGammaOffset = 0.0;
        public int DeadControl = -1;
        public double ResponseLimit = 12;
        int reads;

        readonly Random rand = new Random(90);
        // 0..2 Gain RGB, 3..5 Offset RGB, 6 EOTF, 7 Shadows, 8..25 CMS 6xRGB, 26..85 WB 20pt RGB
        readonly int[] values;

        public VirtualTv(Setup c) {
            C = c;
            Context = c.Context;
            PanelGamma = 0;
            PanelWhite = c.IsHlg ? c.EffectiveHlgWhite : c.White;
            PanelBlack = c.IsHlg ? c.EffectiveHlgBlack : c.Black;
            values = new int[c.Multipoint ? 86 : 26];
        }

        public int MinBound(int i) { return -Bound(i); }
        public int MaxBound(int i) { return Bound(i); }
        public int Bound(int i) { return i == 6 ? 3 : i == 7 ? 5 : 12; }

        public int[] Snapshot() {
            if (!Connected) throw new IOException("TV simulato disconnesso");
            return (int[])values.Clone();
        }

        public void Change(int index, int value) {
            if (!Connected) throw new IOException("Connessione persa");
            if (value < MinBound(index) || value > MaxBound(index)) throw new ArgumentOutOfRangeException("value");
            values[index] = value;
        }

        public void SetJournalPath(string path) { }
        double initialWhite;
        int lightStep;
        bool targeting;
        public void PrepareForCalibration(CalibrationOptions opts, string journalPath, Action<string> log) {
            targeting = opts != null && opts.Nits != null;
            initialWhite = PanelWhite;
            lightStep = 0;
        }
        public ResponseAxis BindTargetLight() {
            if (!targeting) throw new InvalidOperationException("Luce simulata non abilitata.");
            return new ResponseAxis("PanelLight", 0, -NitGoal.Travel, NitGoal.Travel, NitGoal.Travel, v => {
                if (Math.Abs(v - lightStep) != 1 || Math.Abs(v) > NitGoal.Travel) throw new ArgumentOutOfRangeException("v");
                lightStep = v;
                PanelWhite = initialWhite * (1 + 0.04 * v);
            });
        }
        void ISimulatedPanelLight.RestoreLight() {
            if (targeting) { PanelWhite = initialWhite; lightStep = 0; }
        }
        public void PrepareStage(bool enableWb20, bool enableCms, Action<string> log) { }

        public void RestoreState(int[] targetValues, Action<string> log) {
            if (!Connected) throw new IOException("Connessione persa");
            if (targetValues == null || targetValues.Length != values.Length) throw new InvalidDataException("Backup incompatibile");
            for (int i = 0; i < values.Length; i++) {
                if (values[i] != targetValues[i]) {
                    if (log != null) log("SIM · ripristino " + Label(i) + " " + values[i] + " → " + targetValues[i]);
                    Change(i, targetValues[i]);
                }
            }
        }

        public static string Label(int i) {
            if (i == 6) return "EOTF";
            if (i == 7) return "Ombre";
            if (i < 3) return "Gain " + "RGB"[i];
            if (i < 6) return "Offset " + "RGB"[i - 3];
            if (i < 26) return "CMS " + Patterns.Six[(i - 8) / 3] + " " + "RGB"[(i - 8) % 3];
            return "WB " + ((1 + (i - 26) / 3) * 5) + "% " + "RGB"[(i - 26) % 3];
        }

        double Normal() {
            return (rand.NextDouble() + rand.NextDouble() + rand.NextDouble() - 1.5) * 2.0;
        }

        double PanelDecode(double v) {
            v = Science.Clamp(v, 0.0, 1.0);
            if (C.Hdr) return Science.Nits(v);
            double g = PanelGamma;
            if (g == 0.0) return Science.BT1886(v, PanelWhite, PanelBlack);
            if (double.IsNaN(PanelWhite) || double.IsInfinity(PanelWhite) || PanelWhite <= 0.0)
                throw new ArgumentOutOfRangeException("PanelWhite", "Luminanza di bianco pannello non valida.");
            return PanelWhite * Math.Pow(v, g);
        }

        public V Read(Patch p, CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            if (!Connected) throw new IOException("Sonda simulata scollegata");
            V sig = Patch.EffectiveSignal(C, p.Codes);
            V physLinear = C.IsHlg
                ? Science.HlgEotf(sig, PanelWhite, PanelBlack, Science.HlgSystemGamma(PanelWhite) + HlgPanelGammaOffset)
                : sig.Map(PanelDecode);
            double s = Science.Clamp(sig.Max, 0.0, 1.0);
            double level = C.IsHdr10 ? Math.Min(1.0, s / 0.58) : s;
            double[] rgb = { physLinear.X, physLinear.Y, physLinear.Z };
            double[] bias = { 0.05, -0.012, -0.041 };
            double[] low = { -0.02, 0.022, 0.04 };
            Func<int, double> v = idx => Flat || DeadControl == idx ? 0.0 :
                Science.Clamp(values[idx],-ResponseLimit,ResponseLimit);
            double drift = DriftPerRead * reads++;
            // Hue interpolation uses only the emitted stimulus, including arbitrary
            // chart patches. RGB primaries and CMY secondaries share sector boundaries.
            double span = sig.Max - sig.Min;
            double[] weights = new double[6];
            if (C.Hdr && p.Color >= 0) weights[p.Color] = 1;
            else if (!C.Hdr && span > 1e-8) {
                double hue = sig.Max == sig.X ? (sig.Y-sig.Z)/span :
                    sig.Max == sig.Y ? 2+(sig.Z-sig.X)/span : 4+(sig.X-sig.Y)/span;
                if (hue < 0) hue += 6;
                int[] sectors = {0,5,1,3,2,4,0};
                int h = Math.Min(5,(int)hue);
                double strength = span / sig.Max;
                weights[sectors[h]] = strength * (1-(hue-h));
                weights[sectors[h+1]] = strength * (hue-h);
            }
            double gamma = (C.IsHdr10 ? 0.09 : 0.075) + 0.035 * v(6);

            for (int i = 0; i < 3; i++) {
                double gain = bias[i] + 0.012 * v(i) + 0.001 * v((i + 1) % 3);
                double off = low[i] + 0.012 * v(i + 3);
                double f = level * gain + (1.0 - level) * off;
                // Add subtle midtone ripple so 20-point WB has real residual nonlinearity to correct!
                f += 0.018 * Math.Sin(s * Math.PI * 3.0 + i * 1.1);
                if (values.Length > 26) {
                    for (int j = 0; j < 20; j++) {
                        f += 0.007 * v(26 + 3 * j + i) * Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                    }
                }
                if (!C.Hdr) f += drift + (i-1)*LightTint*lightStep + Coupling * v(i) * v((i+1)%3) * level;
                for (int axis = 0; axis < weights.Length; axis++) {
                    int j = 8 + axis * 3 + i;
                    f += weights[axis] * (0.035 * Math.Cos(j) + 0.013 * v(j) + 0.002 * v(8 + ((j - 7) % 18)));
                }
                double a = rgb[i] * Math.Exp(f + gamma * Math.Log(Math.Max(0.02, level)) + 0.05 * (v(7) + 1.0) * Math.Exp(-level * 7.0));
                if (C.IsHdr10 && a > HdrRollOffStart) {
                    double k = p.Master == 4000 ? HdrRollOffSpan : (HdrRollOffSpan * 400.0 / 550.0);
                    a = HdrRollOffStart + HdrRollOffSpan * (1.0 - Math.Exp(-(a - HdrRollOffStart) / k));
                }
                double zone = 1.0 - 0.001 * (p.Area - 10.0) * Math.Min(1.0, a / 400.0) + C.Signal(p.Back) * 0.012;
                rgb[i] = Math.Max(0.0, Math.Min(a * zone, SensorLimit) * (1.0 + (Noise+DarkNoise*Math.Exp(-10*s)) * Normal()) + 0.00004 * Normal());
            }
            return C.RGB.Apply(new V(rgb[0], rgb[1], rgb[2]));
        }

        public void Dispose() { }
    }
}
