// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace D65Cal {
    public enum CmsMode { Off, Warn, Block }

    public sealed class CmsRule {
        public string Name;
        public CmsMode Mode;
        public double Threshold;
        internal CmsRule(string name, double value, CmsMode mode = CmsMode.Warn) {
            Name = name; Threshold = value; Mode = mode;
        }
        public CmsRule() {}
    }

    // Only quality decisions are configurable. Acquisition, state checks and
    // certification of a restore are always enforced by the transaction.
    public sealed class CmsPolicy {
        public bool WarningsOnly;
        public CmsRule Gain = new CmsRule("Guadagno RMS colori (ΔE00)",0.05,CmsMode.Block);
        public CmsRule Color = new CmsRule("Regressione colore (ΔE00)",0.35);
        public CmsRule Chart = new CmsRule("Regressione RMS ColorChecker (ΔE00)",0.35);
        public CmsRule Clipped = new CmsRule("Regressione fuori gamut (ΔE00)",0.50);
        public CmsRule Gray = new CmsRule("Regressione RMS grigi (ΔE00)",0.35);
        public CmsRule White = new CmsRule("Variazione W100 (%)",2);
        public CmsRule TotalY = new CmsRule("Regressione MAPE Y (pp)",0.5);
        public CmsRule Eotf = new CmsRule("Regressione EOTF (pp)",0.5);
        public CmsRule NeutralUv = new CmsRule("Deriva Custom (m-u′v′)",0.75);
        public CmsRule NeutralY = new CmsRule("Deriva Custom Y (%)",1.5);
        public CmsRule InitialMean = new CmsRule("WB iniziale medio (ΔE00)",2);
        public CmsRule InitialMax = new CmsRule("WB iniziale massimo (ΔE00)",3);

        internal CmsRule[] Rules {
            get { return new[] { Gain, Color, Chart, Clipped, Gray, White, TotalY, Eotf,
                NeutralUv, NeutralY, InitialMean, InitialMax }; }
        }

        internal CmsPolicy Snapshot() {
            var copy = new CmsPolicy { WarningsOnly = WarningsOnly };
            var dest = copy.Rules;
            int i = 0;
            foreach (var rule in Rules) {
                if (rule == null || !Enum.IsDefined(typeof(CmsMode),rule.Mode) ||
                    !(rule.Threshold >= 0) || double.IsInfinity(rule.Threshold))
                    throw new InvalidOperationException("Controllo CMS non valido.");
                dest[i].Threshold = rule.Threshold;
                dest[i++].Mode = rule.Mode;
            }
            return copy;
        }

        internal bool Blocks(CmsRule rule) { return !WarningsOnly && rule.Mode == CmsMode.Block; }

        internal bool Regression(Reading a, Reading b, out CmsRule rule) {
            rule = a.GamutClipped || b.GamutClipped ? Clipped : Color;
            double noise = Math.Sqrt(a.Noise*a.Noise + b.Noise*b.Noise);
            return b.Delta > JointCms.Target && b.Delta - a.Delta > Math.Max(rule.Threshold,2*noise);
        }
    }

    public partial class Engine {
        bool CmsIssue(CmsRule rule, bool failed, string detail, DomainVerificationResult gate = null) {
            if (!failed || rule.Mode == CmsMode.Off) return false;
            bool veto = LastCms.Policy.Blocks(rule);
            string line = (veto ? "Limite · " : "Avviso · ") + rule.Name + " · " + detail;
            if (gate != null) {
                (veto ? gate.RejectionReasons : gate.Warnings).Add(line);
                LastCms.Verification.Add(line);
                Learning.Checks.Add(line);
                if (Log != null) Log(line);
            } else {
                if (!veto) LastCms.Notices.Add(line);
                CmsNote(line);
            }
            return veto;
        }

        bool CmsNeutralVeto(List<Reading> start, List<Reading> now, string phase) {
            var p = LastCms.Policy;
            if (p == null) return !CmsNeutral(start,now);
            double uv = start.Zip(now,(a,b) => (a.UV-b.UV).Norm*1000).Max();
            double y = start.Zip(now,(a,b) => Math.Abs(b.XYZ.Y/a.XYZ.Y-1)*100).Max();
            bool blocked = CmsIssue(p.NeutralUv,uv > p.NeutralUv.Threshold,phase + " · " + uv.ToString("F2"));
            return CmsIssue(p.NeutralY,y > p.NeutralY.Threshold,phase + " · " + y.ToString("F2")) || blocked;
        }

        bool CmsColorVeto(List<Reading> a, List<Reading> b, string phase, DomainVerificationResult gate = null) {
            bool veto = false;
            for (int i = 0; i < a.Count; i++) {
                if (a[i].P.Grey) continue;
                CmsRule rule;
                if (LastCms.Policy.Regression(a[i],b[i],out rule))
                    veto |= CmsIssue(rule,true,string.Format(CultureInfo.InvariantCulture,
                        "{0} · {1} {2:F2} → {3:F2}", phase,a[i].P.Name,a[i].Delta,b[i].Delta),gate);
            }
            return veto;
        }

        bool CmsGainVeto(double gain, double noise, string phase, DomainVerificationResult gate = null) {
            var rule = LastCms.Policy.Gain;
            return CmsIssue(rule,gain <= Math.Max(rule.Threshold,noise),phase + " · " + gain.ToString("F3"),gate);
        }

        // Consume the same paired measurements as the standard domain gate,
        // with one shared policy for candidate and independent confirmation.
        bool CheckCms22(DomainVerificationResult gate, List<Reading> a, List<Reading> b, string phase) {
            var p = LastCms.Policy;
            var photo = gate.Photometry;
            if (a.Count != b.Count || gate.ColorCount != 30 || gate.GrayCount != 7 ||
                gate.GrayCount + gate.ColorCount != b.Count || photo == null ||
                photo.LevelCount != gate.GrayCount || photo.Levels.Count != gate.GrayCount ||
                a.Count(r => !r.P.Grey && r.P.Color < 0) != 24 ||
                !a.Select(r => Metrics.PatchKey(r.P)).SequenceEqual(b.Select(r => Metrics.PatchKey(r.P))) ||
                a.Concat(b).Any(r => !r.IsAutoCalValid || !Reading.ValidXYZ(r.XYZ) || !(r.XYZ.Y > 0) ||
                    !(r.Delta >= 0) || double.IsInfinity(r.Delta) || !(r.Noise >= 0) || double.IsInfinity(r.Noise)) ||
                new[] { photo.DeltaWhitePct,photo.DeltaTotalMeanAbsYPct,photo.DeltaPureEotfMeanAbsYPct }
                    .Any(x => double.IsNaN(x) || double.IsInfinity(x)))
                throw new InvalidDataException("Serie CMS indipendente incompleta o non valida.");
            Learning.ValidationReads += b.Count;
            gate.Warnings.AddRange(LastCms.Notices.Distinct());
            gate.PassDeltaWhite = !CmsIssue(p.White,Math.Abs(photo.DeltaWhitePct) > p.White.Threshold,
                phase + " · " + photo.DeltaWhitePct.ToString("F2"),gate);
            gate.PassTotalY = !CmsIssue(p.TotalY,photo.DeltaTotalMeanAbsYPct > p.TotalY.Threshold,
                phase + " · " + photo.DeltaTotalMeanAbsYPct.ToString("F2"),gate);
            gate.PassPureEotf = !CmsIssue(p.Eotf,photo.DeltaPureEotfMeanAbsYPct > p.Eotf.Threshold,
                phase + " · " + photo.DeltaPureEotfMeanAbsYPct.ToString("F2"),gate);
            double grayLoss = gate.PostGrayRmsDe - gate.PreGrayRmsDe;
            gate.PassGrayDomain = !CmsIssue(p.Gray,grayLoss > Math.Max(p.Gray.Threshold,
                Math.Max(gate.PreGrayNoise,gate.PostGrayNoise)),phase + " · " + grayLoss.ToString("F2"),gate);
            bool veto = CmsGainVeto(gate.PreColorRmsDe-gate.PostColorRmsDe,
                Math.Max(gate.PreColorNoise,gate.PostColorNoise),phase,gate);
            veto |= CmsColorVeto(a,b,phase,gate);
            foreach (bool chart in new[] { false,true }) {
                Func<Reading,bool> filter = r => !r.P.Grey && (r.P.Color < 0) == chart;
                var pre = a.Where(filter).ToList();
                var post = b.Where(filter).ToList();
                double start = CmsRms(pre), end = CmsRms(post);
                string note = string.Format(CultureInfo.InvariantCulture,"{0} · {1} · RMS {2:F2} → {3:F2}",
                    phase,chart ? "ColorChecker" : "Gamut 56%",start,end);
                LastCms.Verification.Add(note);
                if (Log != null) Log(note);
                if (chart) veto |= CmsIssue(p.Chart,end-start > Math.Max(p.Chart.Threshold,
                    pre.Concat(post).Max(r => r.Noise)),note,gate);
            }
            gate.PassColorDomain = !veto;
            gate.Passed = gate.PassColorDomain && gate.PassGrayDomain && gate.PassDeltaWhite &&
                gate.PassTotalY && gate.PassPureEotf;
            return gate.Passed && gate.Warnings.Count != 0;
        }
    }
}
