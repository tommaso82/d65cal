// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace D65Cal {
    // Separate capability: a reversible one-step probe alone does not authorize a search.
    public interface ITargetPanelLight {
        ResponseAxis BindTargetLight();
    }

    public enum WhiteMode { Manual, Measured, Range }

    public sealed class NitGoal {
        public WhiteMode Mode;
        public double Low = 110, High = 130;

        internal NitGoal Copy() { return (NitGoal)MemberwiseClone(); }

        // Resolve once on a private copy. Never reuse a previous run's measured anchor.
        internal NitGoal Resolve(Setup c, double white) {
            Validate(c);
            if (!(white > 5 && white > c.Floor && white < c.Ceiling))
                throw new InvalidOperationException("Bianco iniziale fuori intervallo.");
            var g = Copy();
            if (Mode == WhiteMode.Measured) g.Target = white;
            if (Mode == WhiteMode.Range) g.Target = g.Nearest(white);
            if (!(g.Warning < g.Target)) throw new InvalidOperationException("Avviso incompatibile con il bianco misurato.");
            return g;
        }

        internal double Nearest(double white) {
            return Mode == WhiteMode.Range ? Math.Max(Low, Math.Min(High, white)) : Target;
        }
        internal double Distance(double white) { return Math.Abs(white - Nearest(white)); }
        internal bool Contains(double white) {
            return Distance(white) <= (Mode == WhiteMode.Range ? 0 : Tolerance) + 1e-8;
        }
        public string Description() {
            if (Mode == WhiteMode.Range)
                return string.Format(CultureInfo.InvariantCulture, "{0:F2}–{1:F2} nit", Low, High);
            return string.Format(CultureInfo.InvariantCulture, "{0:F2} ± {1:F2} nit{2}", Target, Tolerance,
                Mode == WhiteMode.Measured ? " (bianco iniziale)" : "");
        }

        public const int Travel = 6;
        public double Target = 120, Tolerance = 2, Warning = 5;
        public double MeanDe = 1, WarnMeanDe = 2, MaxDe = 2, WarnMaxDe = 3;
        public double Eotf = 2, WarnEotf = 5;
        public int Passes = 3, Minutes = 90;

        static bool Band(double good, double warn) {
            return good > 0 && good <= warn && !double.IsInfinity(warn);
        }
        public void Validate(Setup c) {
            bool valid = Mode == WhiteMode.Measured ||
                (Mode == WhiteMode.Manual && Target > Math.Max(5, c.Floor) && Target < c.Ceiling && Warning < Target) ||
                (Mode == WhiteMode.Range && Low > Math.Max(5, c.Floor) && Low < High && High < c.Ceiling && Warning < Low);
            if (c.Hdr || !c.RelativeSdr || !valid ||
                !Band(Mode == WhiteMode.Range ? Warning : Tolerance, Warning) || !Band(MeanDe, WarnMeanDe) ||
                !Band(MaxDe, WarnMaxDe) || !Band(Eotf, WarnEotf) || MaxDe < MeanDe || WarnMaxDe < WarnMeanDe ||
                Passes < 1 || Passes > 5 || Minutes < 1 || Minutes > 180)
                throw new InvalidOperationException("Target SDR non valido. Usa Relative Y, un bianco entro le soglie della sonda e limiti positivi e ordinati.");
        }
    }

    public sealed class NitCheck {
        public string Phase;
        public int Light;
        public int[] State;
        public double White, RmsDe, MeanDe, MaxDe, MaxUv, Shape;
        public List<ResponsePoint> Points = new List<ResponsePoint>();
        internal int Rank(NitGoal goal) {
            double error = goal.Distance(White);
            if (goal.Contains(White) && MeanDe <= goal.MeanDe && MaxDe <= goal.MaxDe && Shape <= goal.Eotf) return 0;
            if (error <= goal.Warning && MeanDe <= goal.WarnMeanDe && MaxDe <= goal.WarnMaxDe && Shape <= goal.WarnEotf) return 1;
            return 2;
        }
    }

    public sealed class NitRun {
        public NitGoal Goal;
        public int InitialLight, CurrentLight, Moves;
        public double InitialWhite;
        public List<NitCheck> Checks = new List<NitCheck>();
        public List<JointRun> Maps = new List<JointRun>();
        public List<string> Decisions = new List<string>();
        public List<string> Verification = new List<string>();
        public string Best, StopReason;
        public bool Accepted, DryRun, Restored;
    }

    public partial class Engine {
        public NitRun LastNitRun { get; private set; }
        Stopwatch nitClock;
        int searchMinutes;
        void CheckNitTime() {
            if (nitClock != null && nitClock.Elapsed.TotalMinutes >= searchMinutes) {
                if (LastNitRun != null) LastNitRun.StopReason = "Tempo esaurito";
                if (LastCms != null) LastCms.StopReason = "Tempo esaurito";
                else if (LastJoint != null) LastJoint.Reason = LastJoint.StopReason = "Tempo esaurito";
                throw new TimeoutException("Tempo esaurito per la ricerca ADIO v2. Ripristino del backup.");
            }
        }

        void NitNote(string text) {
            LastNitRun.Decisions.Add(text);
            if (Log != null) Log("ADIO · " + text);
            if (Explain != null) Explain(text);
        }

        // All measurements for optimization use the training grid. Holdout patches never
        // enter a checkpoint, a new Jacobian, or the choice of a panel-light setting.
        NitCheck NitMeasure(Transaction tx, int[] state, int[] levels, string phase) {
            Stop.ThrowIfCancellationRequested();
            CheckNitTime();
            tx.VerifyCurrent();
            VerifySignalBetweenStages(phase);
            var result = new NitCheck { Phase = phase, Light = LastNitRun.CurrentLight, State = state.Take(8).ToArray() };
            double sum = 0;
            TotalPatchCount = levels.Length;
            foreach (int l in levels) {
                CurrentPatchIndex = result.Points.Count + 1;
                var r = SampleCore(Patterns.Gray(C, l), phase, true, false, true, false);
                var point = ResponsePoint.From(l, r);
                if (!Reading.ValidXYZ(r.XYZ) || double.IsNaN(r.Delta) || double.IsInfinity(r.Delta))
                    throw new InvalidDataException("Misura non valida durante il ciclo in nit.");
                result.Points.Add(point);
                if (l == 100) result.White = point.Y;
                sum += r.Delta * r.Delta;
                result.MeanDe += r.Delta / levels.Length;
                result.MaxDe = Math.Max(result.MaxDe, r.Delta);
                result.MaxUv = Math.Max(result.MaxUv, 1000 * (r.UV - r.TargetUV).Norm);
            }
            if (!(result.White > 5 && result.White < C.Ceiling)) throw new InvalidDataException("Bianco fuori intervallo.");
            // Compare each in-band configuration at its own white during training.
            if (LastNitRun.Goal.Mode == WhiteMode.Range && levels.Length > 1) {
                var value = C.Clone();
                value.ActiveGoal = null;
                value.MeasuredWhite = LastNitRun.Goal.Nearest(result.White);
                var errors = result.Points.Select(x => value.Delta(x.Vector(), Patterns.Gray(value, x.Level).Target)).ToArray();
                sum = errors.Sum(x => x * x);
                result.MeanDe = errors.Average();
                result.MaxDe = errors.Max();
            }
            result.RmsDe = Math.Sqrt(sum / levels.Length);
            if (levels.Length > 1) {
                var physical = C.Clone();
                physical.ActiveGoal = null;
                physical.MeasuredWhite = result.White;
                result.Shape = result.Points.Where(x => x.Level != 100).Average(x =>
                    100 * Math.Abs(x.Y / Patterns.Gray(physical, x.Level).Target.Y - 1));
            }
            tx.VerifyCurrent();
            LastNitRun.Checks.Add(result);
            if (Log != null) Log(string.Format(CultureInfo.InvariantCulture, "{0} · luce {1} · W100 {2:F2} nit", phase, result.Light, result.White));
            return result;
        }

        void LightStep(Transaction tx, ResponseAxis axis, int next) {
            var run = LastNitRun;
            Stop.ThrowIfCancellationRequested();
            CheckNitTime();
            if (Math.Abs((long)next - run.CurrentLight) != 1 || Math.Abs((long)next - axis.Center) > NitGoal.Travel ||
                next < axis.Min || next > axis.Max) throw new InvalidOperationException("Spostamento luce non consentito.");
            VerifySignalBetweenStages("Regolazione luce");
            AssertLutClean("Regolazione luce");
            tx.VerifyCurrent();
            axis.Set(next);
            run.CurrentLight = next;
            run.Moves++;
            tx.VerifyCurrent();
        }

        // Stop at the first crossing or non-improvement and keep the nearer of the two steps.
        // Reverting a probe or reinstating a checkpoint is recovery, not a new trial.
        void TuneLight(Transaction tx, ResponseAxis axis, int[] state, double white, int limit) {
            var run = LastNitRun;
            var goal = run.Goal;
            int dir = Math.Sign(goal.Nearest(white) - white);
            while (Trials < limit && !goal.Contains(white)) {
                int old = run.CurrentLight;
                int next = old + dir;
                if (next < axis.Min || next > axis.Max || Math.Abs(next - axis.Center) > NitGoal.Travel) {
                    NitNote("Limite della luce raggiunto");
                    break;
                }
                NitNote(string.Format(CultureInfo.InvariantCulture, "Bianco {0:F2} nit fuori obiettivo. Luce {1} → {2}, poi rimisuro il bianco.", white, old, next));
                LightStep(tx, axis, next);
                Trials++;
                double measured = NitMeasure(tx, state, new[] {100}, "Regolazione luce").White;
                if (goal.Distance(measured) >= goal.Distance(white)) {
                    NitNote("La nuova tacca non avvicina il bianco all’obiettivo. Torno al valore precedente.");
                    LightStep(tx, axis, old);
                    NitMeasure(tx, state, new[] {100}, "Ritorno luce");
                    break;
                }
                white = measured;
                if (Math.Sign(goal.Nearest(white) - white) != dir) break;
            }
        }

        static bool BetterNit(NitCheck a, NitCheck b, NitGoal g) {
            if (b == null || a.Rank(g) != b.Rank(g)) return b == null || a.Rank(g) < b.Rank(g);
            return a.RmsDe + 0.05 < b.RmsDe;
        }

        static bool Shifted(NitCheck a, NitCheck b) {
            return a.Points.Any(p => {
                var q = b.Points.Single(x => x.Level == p.Level);
                return 1000 * (Science.UV(p.Vector()) - Science.UV(q.Vector())).Norm > 0.75 ||
                    Math.Abs((q.Y / b.White) / (p.Y / a.White) - 1) > 0.015;
            });
        }

        ResponseAxis StartNitCycle(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, int limit) {
            if (!tv.IsRealHardware && !(tv is ISimulatedPanelLight))
                throw new InvalidOperationException("Simulatore senza ripristino luce.");
            var axis = ((ITargetPanelLight)tv).BindTargetLight();
            if (axis == null) throw new InvalidOperationException("Luce pannello non verificata nel backup.");
            LastNitRun = new NitRun { Goal = opts.Nits, DryRun = opts.DryRun, InitialWhite = PreAnchor.White, CurrentLight = axis.Center, InitialLight = axis.Center };
            NitNote("Obiettivo della sessione · " + opts.Nits.Description());
            EmitProgress("Target SDR", "Regolazione iniziale del bianco", 0, 1, PreAnchor.White, "nit");
            TuneLight(tx, axis, state, PreAnchor.White, limit);
            return axis;
        }

        void RunNitCycle(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, string context,
            ResponseAxis axis, int limit, int stage, int stages) {
            var run = LastNitRun;
            var goal = run.Goal;
            int[] grid = ResponseLevels(opts);
            NitCheck best = NitMeasure(tx, state, grid, "Base ciclo");
            for (int pass = 1; pass <= goal.Passes; pass++) {
                if (limit - Trials < (pass > 1 && LastJoint.Unreliable && !LastJoint.Selected ? RetryCost() : 15)) { NitNote(run.StopReason = AdaptiveSearch.Budget); break; }
                EmitProgress("Target SDR", "Passaggio " + pass + " di " + goal.Passes, stage, stages, best.White, "nit");
                bool selected = RunJoint(tv, tx, opts, state, context, limit, stage, stages, run.Maps);
                if (!selected && RetryModel(opts, run.Maps, limit)) continue;
                if (!selected && LastJoint.Unreliable && !run.Maps.Any(h => h.Selected)) {
                    var current = NitMeasure(tx, state, new[] {100}, "Bianco prima di v1.2");
                    selected = RunAdaptiveWb(tv, tx, opts, state, limit, stage, stages, current.White,
                        run.Maps.Sum(h => h.DecisionReads));
                }
                if (!selected) { NitNote(run.StopReason = LastJoint.Reason); break; }
                var wb = NitMeasure(tx, state, grid, "WB2 " + pass);
                TuneLight(tx, axis, state, wb.White, limit);
                var check = wb.Light == run.CurrentLight ? wb : NitMeasure(tx, state, grid, "Dopo luce " + pass);
                bool shifted = Shifted(wb, check);
                if (shifted) NitNote("Risposta cambiata dopo la regolazione della luce. Mappa precedente invalidata.");
                else if (wb.Light != check.Light) NitNote("Forma della curva e cromaticità stabili dopo la regolazione della luce.");
                bool better = BetterNit(check, best, goal);
                if (better) best = check;
                if (!shifted && (!better || (check.MaxUv <= 1.2 && check.Rank(goal) == 0))) {
                    NitNote(run.StopReason = better ? "Bianco e scala stabili" : AdaptiveSearch.Stalled);
                    break;
                }
                if (LastJoint.Fallback) { NitNote(run.StopReason = "Fine fallback v1.2"); break; }
                if (pass < goal.Passes && shifted && opts.RunEotf && limit - Trials >= 19) {
                    RunEotfStage(tv, tx, state, stage, stages, Math.Min(Trials + 8, limit - 15));
                    var revised = NitMeasure(tx, state, grid, "EOTF " + pass);
                    if (BetterNit(revised, best, goal)) best = revised;
                }
            }
            if (run.StopReason == null) NitNote(run.StopReason = AdaptiveSearch.Passes);
            run.Best = best.Phase;
            if (best.Light != run.CurrentLight || !state.Take(8).SequenceEqual(best.State)) {
                NitNote("Recupero della migliore configurazione misurata · " + best.Phase);
                while (run.CurrentLight != best.Light) LightStep(tx, axis, run.CurrentLight + Math.Sign(best.Light - run.CurrentLight));
                for (int i = 0; i < best.State.Length; i++) {
                    if (state[i] == best.State[i]) continue;
                    Stop.ThrowIfCancellationRequested();
                    tx.Set(i, best.State[i]);
                    state[i] = best.State[i];
                }
                NitMeasure(tx, state, grid, "Riconferma recupero");
            }
        }

        // Choose the working white before the independent series. Keep codes, APL background,
        // replicas and IDs identical when evaluating the original measurements on that reference.
        void FreezeRange(int[] state, Transaction tx, ref List<Patch> patches, ref List<Reading> before) {
            var g = C.ActiveGoal;
            if (g == null || g.Mode != WhiteMode.Range) return;
            var w = NitMeasure(tx, state, new[] {100}, "Bianco scelto").White;
            g.Target = g.Nearest(w);
            var reference = patches.Select(p => p.WithReference(C)).ToList();
            patches = reference;
            before = before.Select((r,i) => new Reading(C, reference[i], r.Raw, r.Phase) { Id = r.Id }).ToList();
            if (before.Any(r => !r.IsAutoCalValid)) throw new InvalidDataException("Serie iniziale non confrontabile.");
            Before = Math.Sqrt(before.Average(r => r.Delta * r.Delta));
            NitNote(string.Format(CultureInfo.InvariantCulture, "Riferimento comune fissato a {0:F2} nit prima della verifica.", g.Target));
            if (OnRebased != null) OnRebased(before);
        }

        // Absolute targets and non-regression checks are both required. Warnings can
        // only be reviewed with two complete independent series and operator consent.
        bool CheckNitGate(DomainVerificationResult gate, List<Reading> rows, int expected, string label) {
            var g = LastNitRun.Goal;
            var p = gate.Photometry;
            var gray = rows.Where(r => r.P.Grey && r.IsAutoCalValid).ToList();
            bool complete = gray.Count > 0 && gate.GrayCount == gray.Count && gate.ColorCount > 0 &&
                gate.GrayCount + gate.ColorCount == expected && p.LevelCount == gray.Count;
            double mean = gray.Count == 0 ? double.NaN : gray.Average(r => r.Delta);
            double peak = gray.Count == 0 ? double.NaN : gray.Max(r => r.Delta);
            double err = g.Distance(p.PostAnchor.White);
            var note = string.Format(CultureInfo.InvariantCulture,
                "{0} · bianco {1:F2} nit (obiettivo {2}) · ΔE00 grigi medio {3:F2}, massimo {4:F2} · EOTF {5:F2}%",
                label, p.PostAnchor.White, g.Description(), mean, peak, p.PostPureEotfMeanAbsYPct);
            LastNitRun.Verification.Add(note);
            if (Log != null) Log(note);
            if (!complete || !(mean <= g.MeanDe && peak <= g.MaxDe && p.PostPureEotfMeanAbsYPct <= g.Eotf)) {
                gate.Passed = false;
                gate.RejectionReasons.Add(complete ? "Soglie SDR superate · " + note : "Verifica SDR incompleta");
            }
            return !gate.Passed && complete && gate.PassGrayDomain && gate.PassColorDomain && gate.PassPureEotf &&
                gate.PostColorRmsDe <= gate.PreColorRmsDe && gate.PostOverallRmsDe < gate.PreOverallRmsDe &&
                err <= g.Warning && mean <= g.WarnMeanDe && peak <= g.WarnMaxDe &&
                p.PostPureEotfMeanAbsYPct <= g.WarnEotf && p.DeltaTotalMeanAbsYPct <= 2 + 100 * err / g.Target;
        }
    }
}
