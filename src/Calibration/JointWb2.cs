// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace D65Cal {
    public sealed class JointTrial {
        public int[] Delta;
        public double PredictedScore, MeasuredScore, MeasuredDe, MeasuredUv, White, MaxErrorUv, MaxErrorYPct;
        public string Outcome, GuardDetail;
        public ResponseScan Measurement;
        public List<PredictionCheck> Predictions = new List<PredictionCheck>();
    }

    public sealed class JointRun {
        public string[] Controls;
        public DisplayResponse Profile;
        public bool Reused, Selected;
        public string Reason = "Interrotta";
        public int Evaluated, MappingTrials, DecisionReads;
        public double InitialScore, InitialDe, InitialUv;
        public ResponseScan Baseline, ProfileCheck;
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
        readonly V[,] slopes;
        readonly double[,] noise;
        readonly double white, margin;
        readonly int whiteIndex;
        readonly JointRun run;
        readonly CancellationToken stop;
        readonly HashSet<int> visited = new HashSet<int>();
        readonly int[] actual;
        readonly int combinations;
        readonly Score initial;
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
            JointRun trace, CancellationToken token) {
            setup = cfg; guards = limits; white = w0; axes = controls; levels = grid; run = trace; stop = token;
            whiteIndex = Array.IndexOf(levels, 100);
            actual = new int[axes.Length];
            targets = levels.Select(l => Patterns.Gray(cfg, l).Target).ToArray();
            origin = levels.Select(l => run.Baseline.At(l).Vector()).ToArray();
            slopes = new V[levels.Length, axes.Length];
            noise = new double[levels.Length, axes.Length];
            combinations = 1;
            for (int j = 0; j < axes.Length; j++) {
                if (axes[j].Radius == 0) continue;
                combinations = checked(combinations * (2 * axes[j].Radius + 1));
                for (int i = 0; i < levels.Length; i++) {
                    var c = run.Profile.Jacobian.Single(x => x.Control == axes[j].Id && x.Level == levels[i]);
                    if (c.Step != axes[j].Radius) throw new InvalidOperationException("Passo diverso dalla mappa.");
                    slopes[i,j] = new V(c.DX, c.DY, c.DZ);
                    noise[i,j] = c.SigmaUvMilli * c.SigmaUvMilli;
                }
            }
            margin = Math.Max(0.05, 0.5 * Math.Sqrt(run.Baseline.Points.Average(p => p.SigmaUvMilli * p.SigmaUvMilli)));
            initial = Evaluate(origin);
            run.InitialScore = initial.Loss; run.InitialDe = initial.De; run.InitialUv = initial.Uv;
        }

        // All metrics use the frozen pre-calibration reference. Neither the independent series
        // nor any post-calibration anchor enters this objective.
        Score Evaluate(V[] values, ResponseScan scan = null) {
            var s = new Score { Allowed = true };
            double de2 = 0, uv2 = 0;
            // In target mode only, compare curve shape at a common W100 while the outer
            // loop controls absolute light. Prediction residuals always use raw XYZ.
            bool relative = setup.ActiveGoal != null;
            double w = relative ? values[whiteIndex].Y : white;
            double start = relative ? origin[whiteIndex].Y : white;
            if (relative && (!(w > 5) || Math.Abs(w / start - 1) > 0.15)) return new Score();
            for (int i = 0; i < levels.Length; i++) {
                V v = values[i];
                if (!Reading.ValidXYZ(v) || !(v.Y > 0) || v.Y >= setup.Ceiling) return new Score();
                V baseline = origin[i];
                if (relative) {
                    v = v * (setup.EffectiveWhite / w);
                    baseline = baseline * (setup.EffectiveWhite / start);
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
                    double pad = scan == null ? 0 : Math.Max(0.08, 50 * scan.At(levels[i]).SigmaY / v.Y);
                    pass = guards.EvaluateLocalPhotometry(err, drift, pre, limit, high, true, pad).StrictAcceptable;
                } else pass = Math.Abs(err) <= Math.Abs(pre) + 1.25;
                if (!pass) {
                    s.Allowed = false;
                    if (scan != null) s.Detail = string.Format(System.Globalization.CultureInfo.InvariantCulture,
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
                    if (delta[j] != 0) changed++;
                }
                if (changed == 0) continue;
                run.Evaluated++;
                double variance = 0;
                for (int i = 0; i < levels.Length; i++) {
                    pred[i] = origin[i];
                    for (int j = 0; j < axes.Length; j++) {
                        int d = delta[j];
                        pred[i] = pred[i] + slopes[i,j] * d;
                        variance += noise[i,j] * d * d;
                    }
                }
                var score = Evaluate(pred);
                if (!score.Allowed || !(score.De < initial.De && score.Uv < initial.Uv)) continue;
                double cost = score.Loss + 0.20 * Math.Sqrt(variance / levels.Length) + 0.01 * changed;
                if (!(cost < rank)) continue;
                bestCode = code; rank = cost;
                result = new JointTrial { Delta = (int[])delta.Clone(), PredictedScore = score.Loss };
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
        bool Observe(JointTrial trial, double best, bool update) {
            var scan = trial.Measurement;
            stop.ThrowIfCancellationRequested();
            var measured = levels.Select(l => scan.At(l).Vector()).ToArray();
            var score = Evaluate(measured, scan);
            trial.GuardDetail = score.Detail;
            trial.MeasuredScore = score.Loss; trial.MeasuredDe = score.De; trial.MeasuredUv = score.Uv;
            trial.White = scan.At(100).Y;
            var residual = new V[levels.Length];
            for (int i = 0; i < levels.Length; i++) {
                var p = trial.Predictions[i];
                V prediction = new V(p.X, p.Y, p.Z);
                residual[i] = measured[i] - prediction;
                p.ErrorUvMilli = 1000 * (Science.UV(prediction) - Science.UV(measured[i])).Norm;
                p.ErrorYPct = 100 * (prediction.Y / measured[i].Y - 1);
                trial.MaxErrorUv = Math.Max(trial.MaxErrorUv, p.ErrorUvMilli);
                trial.MaxErrorYPct = Math.Max(trial.MaxErrorYPct, Math.Abs(p.ErrorYPct));
            }
            if (!(trial.MaxErrorUv <= 2 && trial.MaxErrorYPct <= 2)) {
                trial.Outcome = "Previsione inattendibile"; return false;
            }
            if (update) {
                int norm2 = trial.Delta.Sum(v => v*v);
                for (int i = 0; i < levels.Length; i++)
                    for (int j = 0; j < axes.Length; j++)
                        slopes[i,j] = slopes[i,j] + residual[i] * (0.5 * trial.Delta[j] / norm2);
            }
            double minGain = Math.Max(margin, 0.5 * Math.Sqrt(scan.Points.Average(p => p.SigmaUvMilli*p.SigmaUvMilli)));
            if (!score.Allowed) trial.Outcome = "Vincolo fotometrico · " + trial.GuardDetail;
            else if (!(score.De < initial.De && score.Uv < initial.Uv && score.Loss + minGain < best))
                trial.Outcome = "Guadagno insufficiente";
            else { trial.Outcome = "Miglioramento misurato"; return true; }
            return false;
        }

        public bool Search(int limit, Func<string, ResponseScan> read) {
            JointTrial best = null;
            for (int n = 1; n <= limit; n++) {
                double threshold = best == null ? initial.Loss : best.MeasuredScore;
                var trial = Next(threshold);
                if (trial == null) break;
                run.Trials.Add(trial);
                Apply(trial.Delta);
                trial.Measurement = read("Prova congiunta " + n);
                if (Observe(trial, threshold, true)) best = trial;
                if (trial.MaxErrorUv > 2 || trial.MaxErrorYPct > 2) break;
            }
            if (best != null) {
                Apply(best.Delta);
                var confirm = new JointTrial { Delta = best.Delta, PredictedScore = best.MeasuredScore,
                    Predictions = best.Measurement.Points.Select(p => new PredictionCheck { Level = p.Level,
                        X = p.X, Y = p.Y, Z = p.Z }).ToList() };
                run.Trials.Add(confirm);
                confirm.Measurement = read("Conferma congiunta");
                if (Observe(confirm, initial.Loss, false)) {
                    run.SelectedDelta = (int[])best.Delta.Clone();
                    run.Reason = "Configurazione congiunta riconfermata";
                    return run.Selected = true;
                }
            }
            Apply(new int[axes.Length]);
            run.Reason = best != null ? "Conferma insufficiente" : run.Trials.Count > 0 ?
                "Nessuna mossa confermata" : "Nessuna previsione vantaggiosa";
            return false;
        }
    }
}
