// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace D65Cal {
    public sealed class SessionObservation {
        public int Id, Epoch;
        public int? Light;
        public int[] State;
        public string Phase, Patch, Key;
        public double X, Y, Z, Noise, De, Seconds;
        internal V Vector() { return new V(X,Y,Z); }
    }

    public sealed class LocalEffect {
        public int From, To, Steps;
        public string Control, Patch;
        public double DX, DY, DZ;
        public bool Resolved;
    }

    // One session, one acquisition context. A missing effect is unknown, never a zero.
    // The full state is retained so slopes can be replayed without using validation patches.
    public sealed class AdioSession {
        public string Context, Conditions, Black, Backup;
        public bool UncertainBlack;
        public List<SessionObservation> Samples = new List<SessionObservation>();
        public List<LocalEffect> Effects = new List<LocalEffect>();
        public List<string> Notes = new List<string>();
        public List<string> Checks = new List<string>();
        public DisplayResponse Tone;
        public double? LowTargetMin, LowTargetMax;
        public int ValidationReads;
        internal double? PreviousY;
        internal int SettleMs(Setup cfg, Patch patch) {
            double y = patch.Target.Y;
            double prior = PreviousY ?? y;
            PreviousY = y;
            double extra = y < cfg.DarkThreshold ? 0.5 : 0;
            if (prior > 4*Math.Max(y,cfg.Floor) && y < cfg.EffectiveWhite*0.1) extra += 0.5;
            return cfg.Delay + (int)Math.Min(1500,cfg.Delay*extra);
        }
        internal Setup Setup;
        internal int? FixedLight;

        internal void Add(Transaction tx, Reading r, string phase, int? light, double seconds) {
            var b = new SessionObservation { Id = r.Id, State = tx.Current, Epoch = tx.Epoch, Light = light ?? FixedLight,
                Patch = r.P.Name, Key = Metrics.PatchKey(r.P), Phase = phase, Seconds = seconds,
                X = r.XYZ.X, Y = r.XYZ.Y, Z = r.XYZ.Z, Noise = r.Noise, De = r.Delta };
            // Only compare physically identical patches within one control mode.
            // Retain a single nearest secant per varying coordinate and observation.
            var used = new HashSet<int>();
            for (int n = Samples.Count-1; n >= 0; n--) {
                var a = Samples[n];
                if (a.Epoch != b.Epoch) break;
                if (a.Key != b.Key || a.State.Length != b.State.Length) continue;
                int index = -1;
                if (a.Light != b.Light) {
                    if (!a.Light.HasValue || !b.Light.HasValue) continue;
                    index = b.State.Length;
                }
                for (int i = 0; i < b.State.Length; i++) {
                    if (a.State[i] == b.State[i]) continue;
                    if (index >= 0) { index = -2; break; }
                    index = i;
                }
                if (index < 0 || !used.Add(index)) continue;
                bool panel = index == b.State.Length;
                int steps = panel ? b.Light.Value-a.Light.Value : b.State[index]-a.State[index];
                V d = (b.Vector()-a.Vector()) * (1.0/steps);
                Effects.Add(new LocalEffect { From = a.Id, To = b.Id, Steps = steps, Patch = b.Patch,
                    Control = panel ? "Backlight" : VirtualTv.Label(index), DX = d.X, DY = d.Y, DZ = d.Z,
                    Resolved = Setup.Delta(a.Vector(),b.Vector()) > AdaptiveSearch.Margin(Math.Sqrt(a.Noise*a.Noise + b.Noise*b.Noise)) });
            }
            Samples.Add(b);
        }
    }

    public partial class Engine {
        public AdioSession Learning { get; private set; }
        Transaction training;
        int? probeLight;

        void SessionNote(string text) {
            Learning.Notes.Add(text);
            if (Log != null) Log("ADIO 2.2 · " + text);
            if (Explain != null) Explain(text);
        }

        void StartLearning(Transaction tx, CalibrationOptions opts, string context) {
            training = tx;
            probeLight = null;
            Learning = new AdioSession { Context = context, Conditions = C.AcquisitionKey(), Setup = C,
                Backup = tx.Identity, Black = C.BlackReferenceLabel, FixedLight = tx.InitialLight,
                UncertainBlack = C.IsBt1886 && (C.BlackFallback || C.BlackBelowFloor ||
                    (C.RelativeSdr && !C.OverrideSdrBlack && C.EffectiveBlack < C.Floor)) };
            if (Learning.UncertainBlack) {
                double code = C.Signal(C.Code(0.10));
                Learning.LowTargetMin = Science.BT1886(code, C.EffectiveWhite, 0);
                Learning.LowTargetMax = Science.BT1886(code, C.EffectiveWhite, Math.Max(C.EffectiveBlack, Setup.HcfrFallbackNit));
                SessionNote(string.Format(CultureInfo.InvariantCulture,
                    "Nero indicativo · scenari al 10% {0:F3}–{1:F3} nit. Ombre escluse dalle correzioni automatiche.",
                    Learning.LowTargetMin, Learning.LowTargetMax));
            }
        }

        // Separate absolute quality from regression. A warning cannot waive a
        // signal, restoration, incomplete series, or cross-domain failure.
        bool CheckSessionQuality(CalibrationOptions opts, DomainVerificationResult gate, List<Reading> before,
            List<Reading> after, string phase, bool previousWarning, bool passiveGain = false) {
            if (!opts.JointSession) return previousWarning;
            Learning.ValidationReads += after.Count;
            bool fixedWb = opts.FixedWbPolicy;
            bool hard = false, warning = false;
            Action<string,bool> report = (message,fatal) => {
                if (fatal) hard = true; else warning = true;
                string detail = phase + (fatal ? " · limite · " : " · avviso · ") + message;
                if (fixedWb && !fatal) gate.Warnings.Add(detail);
                else gate.RejectionReasons.Add(detail);
                Learning.Checks.Add(detail);
                if (Log != null) Log(detail);
            };
            if (before.Count == 0 || before.Count != after.Count || gate.GrayCount + gate.ColorCount != after.Count ||
                !before.Select(r => Metrics.PatchKey(r.P)).SequenceEqual(after.Select(r => Metrics.PatchKey(r.P)))) {
                report("Serie non confrontabili",true);
            } else {
                double passiveScale = 1.0;
                string deLbl = C.IsHdr ? "ΔE ITP" : "ΔE00";
                Setup postHlgSetup = null;
                if (C.IsHlg && gate.Photometry != null && gate.Photometry.PostAnchor != null && gate.Photometry.PostAnchor.White > 0.0) {
                    postHlgSetup = C.Clone();
                    postHlgSetup.HlgMeasuredWhite = gate.Photometry.PostAnchor.White;
                    if (!double.IsNaN(gate.Photometry.PostAnchor.Black) && gate.Photometry.PostAnchor.Black >= 0.0)
                        postHlgSetup.HlgMeasuredBlack = gate.Photometry.PostAnchor.Black;
                }
                if (fixedWb) {
                    var p = gate.Photometry;
                    if (p == null || !p.HasData || p.LevelCount != gate.GrayCount || p.Levels.Count != gate.GrayCount ||
                        gate.GrayCount == 0 || gate.ColorCount == 0) {
                        report("Verifica indipendente incompleta", true);
                    } else {
                        var strict = C.IsHlg ? DomainGateCriteria.AdioHlgWb2PreRegistered(false)
                            : (C.IsHdr10 ? DomainGateCriteria.AdioHdr10Wb2PreRegistered(false)
                                : DomainGateCriteria.AdioSdrV1PreRegistered());
                        if (passiveGain && p.PreAnchor != null && p.PostAnchor != null && p.PostAnchor.White > 0 && p.DeltaWhitePct < -strict.MaxWhiteLossPct)
                            passiveScale = p.PreAnchor.White / p.PostAnchor.White;
                        if (gate.PassDeltaWhite && Math.Abs(p.DeltaWhitePct) > strict.MaxWhiteLossPct)
                            report(string.Format(CultureInfo.InvariantCulture,
                                passiveGain && p.DeltaWhitePct < 0
                                    ? "Bianco {0:+0.00;-0.00;0}% (attenuazione passiva verso D65 a luce fissa)"
                                    : "Bianco {0:+0.00;-0.00;0}%", p.DeltaWhitePct), false);
                        if (gate.PassTotalY && p.DeltaTotalMeanAbsYPct > strict.MaxTotalYRegressionPp)
                            report(string.Format(CultureInfo.InvariantCulture, "MAPE Y +{0:F2} pp", p.DeltaTotalMeanAbsYPct), false);
                        if (gate.PassPureEotf && p.DeltaPureEotfMeanAbsYPct > strict.MaxPureEotfRegressionPp)
                            report(string.Format(CultureInfo.InvariantCulture, "MAPE EOTF +{0:F2} pp", p.DeltaPureEotfMeanAbsYPct), false);
                    }
                    double noise = Math.Sqrt(before.Zip(after, (a,b) => a.Noise*a.Noise + b.Noise*b.Noise).Average());
                    double overallAfter = gate.PostOverallRmsDe;
                    if (C.IsHdr10 && passiveGain && passiveScale > 1.0) {
                        double sumSq = 0.0;
                        for (int i = 0; i < after.Count; i++) {
                            double dScaled = C.Delta(after[i].XYZ * passiveScale, after[i].P.Target);
                            sumSq += dScaled * dScaled;
                        }
                        overallAfter = Math.Min(overallAfter, Math.Sqrt(sumSq / after.Count));
                    }
                    if (!(overallAfter <= gate.PreOverallRmsDe + AdaptiveSearch.Margin(noise)))
                        report("Regressione del " + deLbl + " RMS complessivo oltre il rumore", true);
                }
                for (int i = 0; i < before.Count; i++) {
                    var a = before[i]; var b = after[i];
                    double uncertainty = Math.Sqrt(a.Noise*a.Noise + b.Noise*b.Noise);
                    double bDelta = postHlgSetup != null
                        ? Science.ITP(b.XYZ, b.P.WithReference(postHlgSetup).Target)
                        : b.Delta;
                    double loss = bDelta - a.Delta;
                    double warnThr = fixedWb ? Math.Max(C.IsHdr ? 0.80 : 0.50, 3*uncertainty) : Math.Max(0.20, 2*uncertainty);
                    double vetoThr = Math.Max(fixedWb ? (C.IsHdr ? 2.5 : 2.0) : 0.50, 3*uncertainty);
                    if (loss > warnThr) {
                        double effectiveLoss = loss;
                        if (fixedWb && passiveScale > 1.0 && Reading.ValidXYZ(b.XYZ) && b.XYZ.Y > 0)
                            effectiveLoss = Math.Min(loss, C.Delta(b.XYZ * passiveScale, b.P.Target) - a.Delta);
                        report(string.Format(CultureInfo.InvariantCulture,"{0} · {4} {1:F2} → {2:F2} (rumore {3:F2})",
                            a.P.Name,a.Delta,bDelta,uncertainty,deLbl), effectiveLoss > vetoThr);
                    }
                }
                var bands = opts.Nits ?? new NitGoal();
                var gray = after.Where(r => r.P.Grey).ToList();
                if ((opts.RunWb2 || opts.UseJointWb20) && opts.Nits == null && gray.Count > 0) {
                    double mean = postHlgSetup != null ? gray.Average(r => Science.ITP(r.XYZ, r.P.WithReference(postHlgSetup).Target)) : gray.Average(r => r.Delta);
                    double max = postHlgSetup != null ? gray.Max(r => Science.ITP(r.XYZ, r.P.WithReference(postHlgSetup).Target)) : gray.Max(r => r.Delta);
                    bool exceeds = C.IsHdr ? (mean > 3.5 || max > 6.0) : (mean > bands.WarnMeanDe || max > bands.WarnMaxDe);
                    if (fixedWb ? exceeds : mean > bands.MeanDe || max > bands.MaxDe)
                        report(string.Format(CultureInfo.InvariantCulture,"Grigi {2} medio {0:F2}, massimo {1:F2}",mean,max,deLbl),
                            !fixedWb && exceeds);
                }
                if (opts.UseJointWb20 && LastWb20 != null && LastWb20.PreWb20Restored) {
                    if (!opts.RunWb2 && !opts.RunCms) report("WB20 non applicato · " + LastWb20.StopReason, true);
                    else report("WB20 scartato · " + LastWb20.StopReason, false);
                }
                if (opts.Cms22 != null && LastCms.PreCmsRestored) {
                    if (opts.JointCmsOnly) report("CMS non applicato · " + LastCms.StopReason,true);
                    else report("Solo WB · " + LastCms.StopReason,false);
                }
            }
            // Both independent series must pass. Review is optional and cannot override a veto.
            if (fixedWb) {
                if (hard) gate.Passed = false;
                return gate.Passed && warning;
            }
            bool eligible = gate.Passed || previousWarning;
            if (hard || warning) gate.Passed = false;
            return !hard && eligible && (warning || previousWarning);
        }

        // The standalone tone probe is always reversible.
        // 15/27/42/58/74/89/97 and the ColorChecker stay blind.
        void ProbeTone(IControls tv, Transaction tx, int[] state, int stage, int stages, int limit) {
            var axes = new List<ResponseAxis>();
            for (int i = 6; i <= 7; i++) {
                int k = i;
                axes.Add(new ResponseAxis(VirtualTv.Label(k), state[k], tv.MinBound(k), tv.MaxBound(k), 1,
                    v => { tx.Set(k,v); state[k] = v; }));
            }
            var m = Learning.Tone = NewResponse(tv,tx,Learning.Context);
            int count = axes.Count(a => a.Radius > 0);
            int moves = count*2 + (count == 2 ? 1 : 0);
            if (count == 0 || Trials + moves > limit)
                throw new InvalidOperationException("Mappa gamma e ombre non disponibile entro i limiti.");
            var levels = new List<int> { 10,20,30,50,80,90,100 };
            if (!Learning.UncertainBlack && Patterns.Gray(C,5).Target.Y >= Math.Max(0.2,2*C.Floor)) levels.Insert(0,5);
            SessionNote("Gamma e ombre · " + ((2+moves)*levels.Count) + " patch, rientro obbligatorio");
            m.Acquire(axes, levels.ToArray(), axes.Select(a => a.Id), (name,l) => {
                if (l == levels[0]) { VerifySignalBetweenStages("Gamma " + name); tx.VerifyCurrent(); }
                return ResponsePoint.From(l,SampleCore(Patterns.Gray(C,l),"Curva " + name,true,false,true,false));
            }, (n,total,label) => {
                CurrentPatchIndex = n; TotalPatchCount = total;
                EmitProgress("Mappa gamma e ombre",label,stage,stages,n,"patch");
            },Stop);
            Trials += moves;
            tx.VerifyCurrent();
            m.Restored = state[6] == axes[0].Center && state[7] == axes[1].Center;
            if (!m.Restored || !(m.MaxReturnYPct <= 1.5 && m.MaxReturnUvMilli <= 1.5))
                throw new IOException("Ritorno gamma e ombre instabile. Mappa esclusa.");
            SessionNote("Gamma e ombre · registri ripristinati e ritorno ottico verificato");
        }
    }
}
