// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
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
    public sealed class ColourLink {
        public string Name;
        public List<V> Slopes = new List<V>();
        public V Origin, Target;
        public double Baseline, Drift;
    }

    public sealed class AdioSession {
        public string Context, Conditions, Black, Backup;
        public bool UncertainBlack, CrossChecks;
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

        void Note21(string text) {
            Learning.Notes.Add(text);
            if (Log != null) Log("ADIO 2.1 · " + text);
            if (Explain != null) Explain(text);
        }

        void StartLearning(Transaction tx, CalibrationOptions opts, string context) {
            training = tx;
            probeLight = null;
            Learning = new AdioSession { Context = context, Conditions = C.AcquisitionKey(), Setup = C,
                Backup = tx.Identity, Black = C.BlackReferenceLabel, FixedLight = tx.InitialLight,
                CrossChecks = opts.JointColor && !opts.RbIterations.HasValue && opts.UseJointWb2 && opts.AdioGuards == null,
                UncertainBlack = C.IsBt1886 && (C.BlackFallback || C.BlackBelowFloor ||
                    (C.RelativeSdr && !C.OverrideSdrBlack && C.EffectiveBlack < C.Floor)) };
            if (Learning.UncertainBlack) {
                double code = C.Signal(C.Code(0.10));
                Learning.LowTargetMin = Science.BT1886(code, C.EffectiveWhite, 0);
                Learning.LowTargetMax = Science.BT1886(code, C.EffectiveWhite, Math.Max(C.EffectiveBlack, Setup.HcfrFallbackNit));
                Note21(string.Format(CultureInfo.InvariantCulture,
                    "Nero indicativo · scenari al 10% {0:F3}–{1:F3} nit. Ombre escluse dalle correzioni automatiche.",
                    Learning.LowTargetMin, Learning.LowTargetMax));
            }
        }

        // Separate absolute quality from regression. A warning cannot waive a
        // signal, restoration, incomplete series, or cross-domain failure.
        bool Quality21(CalibrationOptions opts, DomainVerificationResult gate, List<Reading> before,
            List<Reading> after, string phase, bool previousWarning) {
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
                if (fixedWb) {
                    var p = gate.Photometry;
                    if (p == null || !p.HasData || p.LevelCount != gate.GrayCount || p.Levels.Count != gate.GrayCount ||
                        gate.GrayCount == 0 || gate.ColorCount == 0) {
                        report("Verifica indipendente incompleta", true);
                    } else {
                        var strict = DomainGateCriteria.AdioSdrV1PreRegistered();
                        if (gate.PassDeltaWhite && Math.Abs(p.DeltaWhitePct) > strict.MaxWhiteLossPct)
                            report(string.Format(CultureInfo.InvariantCulture, "Bianco {0:+0.00;-0.00;0}%", p.DeltaWhitePct), false);
                        if (gate.PassTotalY && p.DeltaTotalMeanAbsYPct > strict.MaxTotalYRegressionPp)
                            report(string.Format(CultureInfo.InvariantCulture, "MAPE Y +{0:F2} pp", p.DeltaTotalMeanAbsYPct), false);
                        if (gate.PassPureEotf && p.DeltaPureEotfMeanAbsYPct > strict.MaxPureEotfRegressionPp)
                            report(string.Format(CultureInfo.InvariantCulture, "MAPE EOTF +{0:F2} pp", p.DeltaPureEotfMeanAbsYPct), false);
                    }
                    double noise = Math.Sqrt(before.Zip(after, (a,b) => a.Noise*a.Noise + b.Noise*b.Noise).Average());
                    if (!(gate.PostOverallRmsDe <= gate.PreOverallRmsDe + AdaptiveSearch.Margin(noise)))
                        report("Regressione del ΔE00 RMS complessivo oltre il rumore", true);
                }
                for (int i = 0; i < before.Count; i++) {
                    var a = before[i]; var b = after[i];
                    double uncertainty = Math.Sqrt(a.Noise*a.Noise + b.Noise*b.Noise);
                    double loss = b.Delta-a.Delta;
                    if (loss > (fixedWb ? Math.Max(0.50,3*uncertainty) : Math.Max(0.20,2*uncertainty)))
                        report(string.Format(CultureInfo.InvariantCulture,"{0} · ΔE00 {1:F2} → {2:F2} (rumore {3:F2})",
                            a.P.Name,a.Delta,b.Delta,uncertainty), loss > Math.Max(fixedWb ? 2.0 : 0.50,3*uncertainty));
                }
                var bands = opts.Nits ?? new NitGoal();
                var gray = after.Where(r => r.P.Grey).ToList();
                var gamut = after.Where(r => !r.P.Grey && r.P.Color >= 0).ToList();
                if (opts.RunWb2 && opts.Nits == null && gray.Count > 0) {
                    double mean = gray.Average(r => r.Delta), max = gray.Max(r => r.Delta);
                    bool exceeds = mean > bands.WarnMeanDe || max > bands.WarnMaxDe;
                    if (fixedWb ? exceeds : mean > bands.MeanDe || max > bands.MaxDe)
                        report(string.Format(CultureInfo.InvariantCulture,"Grigi ΔE00 medio {0:F2}, massimo {1:F2}",mean,max),
                            !fixedWb && exceeds);
                }
                if (opts.Cms22 != null && LastCms.PreCmsRestored) {
                    if (opts.JointCmsOnly) report("CMS non applicato · " + LastCms.StopReason,true);
                    else report("Solo WB · " + LastCms.StopReason,false);
                } else if (opts.JointColor && gamut.Count == 6) {
                    double mean = gamut.Average(r => r.Delta), max = gamut.Max(r => r.Delta);
                    if (mean > 1.5 || max > 3)
                        report(string.Format(CultureInfo.InvariantCulture,"Gamut ΔE00 medio {0:F2}, massimo {1:F2}",mean,max),
                            mean > 2.5 || max > 4);
                    if (opts.JointCmsOnly && (LastCms.PreCmsRestored || gate.PostColorRmsDe +
                        AdaptiveSearch.Margin(Math.Max(gate.PreColorNoise,gate.PostColorNoise)) >= gate.PreColorRmsDe))
                        report("Solo CMS · vantaggio non confermato",true);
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

        // Couple the WB model to a small, independent selection of 75/75 training
        // colours. Recheck the centre before admitting these columns as a tie breaker.
        void AddColourLinks(DisplayResponse m, Dictionary<string,List<Reading>> samples, ResponseAxis[] axes) {
            var origin = samples["Base"];
            for (int i = 0; i < origin.Count; i++) {
                var a = origin[i];
                var b = samples["Ritorno"][i];
                var link = new ColourLink { Name = a.P.Name, Origin = b.XYZ, Target = b.P.Target,
                    Baseline = b.Delta, Drift = C.Delta(a.XYZ,b.XYZ) };
                if (link.Drift > Math.Max(0.35,2*Math.Max(a.Noise,b.Noise))) {
                    Note21("Deriva colore · esclusa sensibilità " + link.Name); continue;
                }
                foreach (var axis in axes) {
                    int r = axis.Radius;
                    if (r == 0) { link.Slopes.Add(new V()); continue; }
                    var lo = samples[axis.Id + " -" + r][i];
                    var hi = samples[axis.Id + " +" + r][i];
                    link.Slopes.Add((hi.XYZ-lo.XYZ)*(0.5/r));
                }
                m.Links.Add(link);
            }
        }

        // Experimental photometry is always reversible, even inside a combined workflow.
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
            Note21("Gamma e ombre · " + ((2+moves)*levels.Count) + " patch, rientro obbligatorio");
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
            Note21("Gamma e ombre · registri ripristinati e ritorno ottico verificato");
        }
    }
}
