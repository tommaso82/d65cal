// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace D65Cal {
    public sealed class JointTrial {
        public int[] Delta;
        public string Source;
        public bool Empirical, PredictionFailed;
        public double PredictedDe, PredictedUv, RankedCost;
        public double PredictedScore, MeasuredScore, MeasuredDe, MeasuredUv, White, MaxErrorUv, MaxErrorYPct;
        public string Outcome, GuardDetail;
        public ResponseScan Measurement;
        public List<PredictionCheck> Predictions = new List<PredictionCheck>();
    }

    public sealed class JointRun {
        public Wb22Step Experimental;
        internal V[][] FittedSlopes;
        public string[] Controls;
        public DisplayResponse Profile;
        public bool Reused, Selected, Unreliable, Fallback, AtTarget, Refinement;
        public string StopReason = "Interrotta";
        public int CandidateLimit, Updates, LightMoves;
        public AdioIterations Limits;
        public List<JointRun> Earlier;
        public string Reason = "Interrotta";
        public int Evaluated, MappingTrials, DecisionReads;
        public double InitialScore, InitialDe, InitialUv;
        public ResponseScan Baseline, ProfileCheck;
        public List<JointTrial> Probes = new List<JointTrial>();
        public string Winner;
        public List<JointTrial> Trials = new List<JointTrial>();
        public int[] SelectedDelta;
    }

    // One local, discrete search. The supplied response is never modified, including during updates.
    internal sealed class JointWb2 {
        readonly Setup setup;
        readonly AdioGuards guards;
        readonly ResponseAxis[] axes;
        readonly int[] levels;
        readonly V[] targets, origin;
        readonly V[][] slopes;
        readonly double[,] noise;
        readonly double white, margin;
        readonly int whiteIndex;
        readonly JointRun run;
        readonly CancellationToken stop;
        readonly HashSet<int> visited = new HashSet<int>();
        readonly int[] actual, support;
        readonly int combinations;
        readonly Score initial;
        readonly ResponseScan guardOrigin;
        readonly double startingLoss;
        readonly bool restricted;
        struct Score {
            public double Loss, De, Uv;
            public bool Allowed;
            public string Detail;
        }

        internal static bool Reliable(DisplayResponse m, int[] levels) {
            if (m == null || !m.Complete || m.Scans.Count < 2 || m.Validation.Count != levels.Length ||
                !(m.MaxReturnUvMilli <= 1.5 && m.MaxReturnYPct <= 1.5)) return false;
            return levels.All(l => m.Validation.Count(x => x.Level == l && x.ErrorUvMilli >= 0 &&
                x.ErrorUvMilli <= 1.5 && Math.Abs(x.ErrorYPct) <= 1.5) == 1);
        }

        internal static bool Consistent(ResponseScan a, ResponseScan b, int[] levels) {
            return levels.All(l => {
                var x = a.At(l);
                var y = b.At(l);
                return Math.Abs(y.Y / x.Y - 1) <= 0.015 &&
                    1000 * (Science.UV(x.Vector()) - Science.UV(y.Vector())).Norm <= 1.5;
            });
        }

        public JointWb2(Setup cfg, AdioGuards limits, double w0, ResponseAxis[] controls, int[] grid,
            JointRun trace, CancellationToken token, ResponseScan previousBest = null, ResponseScan firstCenter = null,
            V[][] fitted = null) {
            restricted = trace.Experimental != null && trace.Experimental.Restricted;
            guardOrigin = firstCenter;
            setup = cfg; guards = limits; white = w0; axes = controls; levels = grid; run = trace; stop = token;
            whiteIndex = Array.IndexOf(levels, 100);
            actual = new int[axes.Length];
            support = axes.Select(a => a.Radius).ToArray();
            targets = levels.Select(l => Patterns.Gray(cfg, l).Target).ToArray();
            origin = levels.Select(l => run.Baseline.At(l).Vector()).ToArray();
            slopes = levels.Select(l => new V[axes.Length]).ToArray();
            noise = new double[levels.Length, axes.Length];
            combinations = 1;
            for (int j = 0; j < axes.Length; j++) {
                if (axes[j].Radius == 0) continue;
                combinations = checked(combinations * (2 * axes[j].Radius + 1));
                for (int i = 0; i < levels.Length; i++) {
                    var c = run.Profile.Jacobian.Single(x => x.Control == axes[j].Id && x.Level == levels[i]);
                    if (fitted != null) {
                        support[j] = Math.Min(support[j], c.Step);
                        slopes[i][j] = fitted[i][j];
                    } else {
                        if (c.Step != axes[j].Radius) throw new InvalidOperationException("Passo diverso dalla mappa.");
                        slopes[i][j] = c.Unresolved ? new V() : new V(c.DX, c.DY, c.DZ);
                    }
                    // A fitted slope does not extend the measured linear range.
                    if (c.Curved) support[j] = Math.Min(support[j], 1);
                    noise[i,j] = c.SigmaUvMilli * c.SigmaUvMilli;
                }
            }
            if (run.Experimental != null && !restricted) run.FittedSlopes = slopes;
            margin = Math.Max(0.05, 0.5 * Math.Sqrt(run.Baseline.Points.Average(p => p.SigmaUvMilli * p.SigmaUvMilli)));
            initial = Evaluate(origin);
            // Recentring must improve the previous measured checkpoint as well as today's local centre.
            startingLoss = previousBest == null ? initial.Loss :
                Math.Min(initial.Loss, Evaluate(levels.Select(l => previousBest.At(l).Vector()).ToArray()).Loss);
            run.InitialScore = initial.Loss; run.InitialDe = initial.De; run.InitialUv = initial.Uv;
        }

        // SigmaY and Y must refer to the same physical measurement, before W100 scaling.
        internal static double NoisePadPct(ResponsePoint point) {
            return Math.Max(0.08, 50 * point.SigmaY / point.Y);
        }

        // No independent verification samples enter the local objective.
        Score Evaluate(V[] values, ResponseScan scan = null) {
            var s = new Score { Allowed = true };
            double de2 = 0, uv2 = 0;
            // Compare shape at a common W100 for the nit loop and experimental WB2.
            // Raw XYZ still drives prediction residuals and independent verification.
            bool relative = setup.ActiveGoal != null || run.Experimental != null;
            double w = relative ? values[whiteIndex].Y : white;
            double start = relative ? origin[whiteIndex].Y : white;
            double guardWhite = relative && guardOrigin != null ? guardOrigin.At(100).Y : start;
            if (relative && (!(w > 5) || Math.Abs(w / start - 1) > 0.15)) return new Score();
            for (int i = 0; i < levels.Length; i++) {
                V v = values[i];
                if (!Reading.ValidXYZ(v) || !(v.Y > 0) || v.Y >= setup.Ceiling) return new Score();
                V baseline = guardOrigin == null ? origin[i] : guardOrigin.At(levels[i]).Vector();
                if (relative) {
                    v = v * (setup.EffectiveWhite / w);
                    baseline = baseline * (setup.EffectiveWhite / guardWhite);
                }
                double err = 100 * (v.Y / targets[i].Y - 1);
                double pre = 100 * (baseline.Y / targets[i].Y - 1);
                double drift = 100 * (v.Y / baseline.Y - 1);
                bool pass = true;
                if (levels[i] == 100) {
                    pass = relative || 100 * (v.Y / white - 1) >= -guards.MaxWhiteLossPct;
                } else if (levels[i] == 30 || levels[i] == 80) {
                    bool high = levels[i] == 80;
                    double limit = high ? guards.MaxLocalY80DriftPct : guards.MaxLocalY30DriftPct;
                    // Predictions get no tolerance. Measurements use the same noise margin as v1.2.
                    double pad = scan == null ? 0 : NoisePadPct(scan.At(levels[i]));
                    pass = guards.EvaluateLocalPhotometry(err, drift, pre, limit, high, true, pad).StrictAcceptable;
                } else pass = Math.Abs(err) <= Math.Abs(pre) + 1.25;
                if (!pass) {
                    if (!restricted) s.Allowed = false;
                    if (scan != null) s.Detail = (s.Detail == null || !restricted ? "" : s.Detail + " · ") + string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}% · errore Y {1:+0.00;-0.00;0}% → {2:+0.00;-0.00;0}% · deriva {3:+0.00;-0.00;0}%", levels[i], pre, err, drift);
                }
                double de = setup.Delta(v, targets[i]);
                double uv = 1000 * (Science.UV(v) - Science.UV(targets[i])).Norm;
                de2 += de * de; uv2 += uv * uv;
            }
            s.De = Math.Sqrt(de2 / levels.Length);
            s.Uv = Math.Sqrt(uv2 / levels.Length);
            s.Loss = Math.Sqrt((de2 + 0.25 * uv2) / levels.Length);
            return s;
        }

        // Mixed-radix enumeration of native, bounded steps. Noise and write cost break close ties.
        JointTrial Next(double best) {
            int bestCode = -1;
            var delta = new int[axes.Length];
            var pred = new V[levels.Length];
            JointTrial result = null;
            double rank = best - margin;
            for (int code = 0; code < combinations; code++) {
                if ((code & 255) == 0) stop.ThrowIfCancellationRequested();
                if (visited.Contains(code)) continue;
                int value = code, changed = 0;
                for (int j = 0; j < axes.Length; j++) {
                    int r = axes[j].Radius, radix = 2 * r + 1;
                    delta[j] = value % radix - r;
                    value /= radix;
                    if (Math.Abs(delta[j]) > support[j]) { changed = -1; break; }
                    if (delta[j] != 0) changed++;
                }
                if (changed <= 0 || (restricted && !run.Experimental.Allows(delta))) continue;
                run.Evaluated++;
                double variance = 0;
                for (int i = 0; i < levels.Length; i++) {
                    pred[i] = origin[i];
                    for (int j = 0; j < axes.Length; j++) {
                        int d = delta[j];
                        pred[i] = pred[i] + slopes[i][j] * d;
                        variance += noise[i,j] * d * d;
                    }
                }
                var score = Evaluate(pred);
                if (!score.Allowed || !(score.De < initial.De && score.Uv < initial.Uv)) continue;
                double cost = score.Loss + 0.20 * Math.Sqrt(variance / levels.Length) + 0.01 * changed;
                if (restricted && cost < best - margin) {
                    var top = run.Experimental.Shortlist;
                    int pos = top.FindIndex(t => t.RankedCost > cost);
                    if (pos < 0) pos = top.Count;
                    if (pos < 3) {
                        top.Insert(pos, new JointTrial { Source = "Modello", Delta = (int[])delta.Clone(),
                            PredictedDe = score.De, PredictedUv = score.Uv, PredictedScore = score.Loss, RankedCost = cost });
                        if (top.Count > 3) top.RemoveAt(3);
                    }
                }
                if (!(cost < rank)) continue;
                foreach (var link in run.Profile.Links) {
                    if (link.Slopes.Count != axes.Length) continue;
                    V next = link.Origin;
                    for (int j = 0; j < delta.Length; j++) next += link.Slopes[j]*delta[j];
                    // Do not veto WB on an extrapolated colour response.
                    if (Reading.ValidXYZ(next) && next.Y > 0)
                        cost += Math.Min(0.15,0.04*Math.Max(0,setup.Delta(next,link.Target)-link.Baseline));
                }
                if (!(cost < rank)) continue;
                bestCode = code; rank = cost;
                result = new JointTrial { Source = "Modello", Delta = (int[])delta.Clone(), PredictedScore = score.Loss,
                    RankedCost = cost, PredictedDe = score.De, PredictedUv = score.Uv };
                for (int i = 0; i < levels.Length; i++)
                    result.Predictions.Add(new PredictionCheck { Level = levels[i], X = pred[i].X, Y = pred[i].Y, Z = pred[i].Z });
            }
            if (result != null) visited.Add(bestCode);
            return result;
        }

        void Apply(int[] d) {
            for (int j = 0; j < axes.Length; j++) {
                stop.ThrowIfCancellationRequested();
                if (actual[j] == d[j]) continue;
                axes[j].Set(axes[j].Center + d[j]);
                actual[j] = d[j];
            }
        }

        // Damped secant correction on the measured direction, including cross responses.
        // The fit remains local to this run. An outlier never updates the model.
        bool Observe(JointTrial trial, double best, bool update, bool confirming = false) {
            var scan = trial.Measurement;
            stop.ThrowIfCancellationRequested();
            var measured = levels.Select(l => scan.At(l).Vector()).ToArray();
            var score = Evaluate(measured, scan);
            trial.GuardDetail = score.Detail;
            trial.MeasuredScore = score.Loss; trial.MeasuredDe = score.De; trial.MeasuredUv = score.Uv;
            trial.White = scan.At(100).Y;
            var residual = new V[levels.Length];
            for (int i = 0; i < trial.Predictions.Count; i++) {
                var p = trial.Predictions[i];
                V prediction = new V(p.X, p.Y, p.Z);
                residual[i] = measured[i] - prediction;
                p.ResidualX = residual[i].X; p.ResidualY = residual[i].Y; p.ResidualZ = residual[i].Z;
                p.ErrorUvMilli = 1000 * (Science.UV(prediction) - Science.UV(measured[i])).Norm;
                p.ErrorYPct = 100 * (prediction.Y / measured[i].Y - 1);
                trial.MaxErrorUv = Math.Max(trial.MaxErrorUv, p.ErrorUvMilli);
                trial.MaxErrorYPct = Math.Max(trial.MaxErrorYPct, Math.Abs(p.ErrorYPct));
            }
            if (!(trial.MaxErrorUv <= 2 && trial.MaxErrorYPct <= 2)) {
                trial.PredictionFailed = true;
                if (confirming) { trial.Outcome = "Misura non ripetibile"; return false; }
                run.Unreliable = true;
                update = false;
            }
            if (update && !trial.Empirical) {
                for (int i = 0; i < levels.Length; i++)
                    AdaptiveSearch.Update(slopes[i], trial.Delta, residual[i]);
                run.Updates++;
            }
            double minGain = Math.Max(margin, 0.5 * Math.Sqrt(scan.Points.Average(p => p.SigmaUvMilli*p.SigmaUvMilli)));
            if (!score.Allowed) trial.Outcome = "Vincolo fotometrico · " + trial.GuardDetail;
            else if (!(score.De < initial.De && score.Uv < initial.Uv && score.Loss + minGain < best))
                trial.Outcome = "Guadagno insufficiente";
            else { trial.Outcome = "Miglioramento misurato"; return true; }
            return false;
        }

        bool AtTarget(ResponseScan scan) {
            var s = Evaluate(levels.Select(l => scan.At(l).Vector()).ToArray(), scan);
            if (!s.Allowed || s.De > (setup.ActiveGoal == null ? 1 : setup.ActiveGoal.MeanDe)) return false;
            for (int i = 0; i < levels.Length; i++) {
                V v = scan.At(levels[i]).Vector();
                double scale = setup.ActiveGoal == null ? 1 : setup.EffectiveWhite / scan.At(100).Y;
                if (setup.ActiveGoal != null && setup.Delta(v * scale, targets[i]) > setup.ActiveGoal.MaxDe) return false;
                double tolerance = levels[i] == 30 ? guards.TargetUv30Milli : guards.TargetUv80Milli;
                if (1000 * (Science.UV(v) - Science.UV(targets[i])).Norm > tolerance) return false;
            }
            return true;
        }

        int Code(int[] d) {
            int code = 0;
            for (int i = d.Length - 1; i >= 0; i--) {
                int r = axes[i].Radius;
                if (Math.Abs(d[i]) > r) return -1;
                code = code * (2*r + 1) + d[i] + r;
            }
            return code;
        }

        internal void Exclude(int[] native) {
            if (native.Length == axes.Length)
                visited.Add(Code(native.Select((v,i) => v - axes[i].Center).ToArray()));
        }

        JointTrial BestProbe() {
            JointTrial best = null;
            // Reused slopes are a prior. Old readings never compete with live measurements.
            if (run.Reused) return null;
            foreach (var scan in run.Profile.Scans) {
                var d = axes.Select(a => scan.State[a.Id] - a.Center).ToArray();
                if (d.All(v => v == 0)) continue;
                visited.Add(Code(d));
                var probe = new JointTrial { Delta = d, Measurement = scan, Empirical = true, Source = scan.Name };
                run.Probes.Add(probe);
                if (Observe(probe, startingLoss, false) && (best == null || probe.MeasuredScore < best.MeasuredScore)) best = probe;
            }
            return best;
        }

        public bool Search(int limit, Func<string, ResponseScan> read) {
            int misses = 0;
            run.CandidateLimit = limit;
            run.StopReason = limit < run.Limits.Candidates ? AdaptiveSearch.Budget : AdaptiveSearch.Candidates;
            if (restricted) run.StopReason = "Migliore previsione della fase";
            if (AtTarget(run.Baseline)) {
                run.AtTarget = true;
                run.Reason = run.StopReason = AdaptiveSearch.Target;
                return false;
            }
            JointTrial best = restricted ? null : BestProbe();
            int[] hi = support, lo = hi.Select(v => -v).ToArray();
            for (int n = 1; n <= limit; n++) {
                if (best != null && AtTarget(best.Measurement)) { run.StopReason = AdaptiveSearch.Target; break; }
                double threshold = best == null ? startingLoss : best.MeasuredScore;
                var trial = run.Unreliable ? null : Next(threshold);
                if (trial == null) {
                    if (restricted) { run.StopReason = AdaptiveSearch.Exhausted; break; }
                    // Confirm a trusted edge solution before moving the box.
                    if (best != null && !run.Unreliable && best.Delta.Where((v,k) => hi[k] > 0 && Math.Abs(v) == hi[k]).Any()) {
                        run.StopReason = "Bordo della mappa"; break;
                    }
                    int[] d = AdaptiveSearch.Neighbor(best == null ? new int[axes.Length] : best.Delta,
                        lo, hi, x => visited.Contains(Code(x)));
                    if (d == null) { run.StopReason = AdaptiveSearch.Exhausted; break; }
                    visited.Add(Code(d));
                    trial = new JointTrial { Delta = d, Source = "Vicinato", Empirical = true };
                }
                run.Trials.Add(trial);
                Apply(trial.Delta);
                trial.Measurement = read((trial.Empirical ? "Prova empirica " : "Prova congiunta ") + n);
                if (Observe(trial, threshold, !restricted)) {
                    best = trial;
                    misses = 0;
                    if (AtTarget(trial.Measurement)) { run.StopReason = AdaptiveSearch.Target; break; }
                } else if (restricted) {
                    run.StopReason = trial.Outcome;
                    break;
                } else if (trial.PredictionFailed) {
                    misses = 0;
                    run.StopReason = AdaptiveSearch.Model;
                } else if (++misses >= AdaptiveSearch.MaxMisses) {
                    run.StopReason = AdaptiveSearch.Stalled;
                    break;
                }
            }
            if (best != null) {
                Apply(best.Delta);
                var confirm = new JointTrial { Source = "Conferma", Delta = best.Delta, PredictedScore = best.MeasuredScore,
                    PredictedDe = best.MeasuredDe, PredictedUv = best.MeasuredUv,
                    Predictions = best.Measurement.Points.Select(p => new PredictionCheck { Level = p.Level,
                        X = p.X, Y = p.Y, Z = p.Z }).ToList() };
                run.Trials.Add(confirm);
                confirm.Measurement = read("Conferma congiunta");
                if (Observe(confirm, startingLoss, false, true)) {
                    run.Winner = best.Source;
                    run.SelectedDelta = (int[])best.Delta.Clone();
                    run.AtTarget = AtTarget(confirm.Measurement);
                    if (run.AtTarget) run.StopReason = AdaptiveSearch.Target;
                    else if (run.StopReason == AdaptiveSearch.Target) run.StopReason = "Residuo alla conferma";
                    run.Reason = "Configurazione congiunta riconfermata · " + run.StopReason;
                    return run.Selected = true;
                }
                run.Unreliable |= !(confirm.MaxErrorUv <= 2 && confirm.MaxErrorYPct <= 2);
                run.StopReason = run.Unreliable ? AdaptiveSearch.Model : "Conferma insufficiente";
            }
            Apply(new int[axes.Length]);
            run.Reason = run.StopReason;
            return false;
        }
    }
}
