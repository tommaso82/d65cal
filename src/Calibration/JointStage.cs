// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace D65Cal {
    public partial class Engine {
        public JointRun LastJoint { get; private set; }

        static int DecisionLimit(CalibrationOptions opts) {
            if (opts.AdioGuards != null) return opts.AdioGuards.MaxPatchReads;
            return (opts.Iterations.Candidates + 8 + 3 * (opts.RbIterations.Value + 1)) * FullWb2EvalLevels.Length;
        }

        ResponseScan ReadWb2Levels(string label, string name, ResponseAxis[] axes, int[] delta,
            int[] levels, int stage, int stages, JointRun run, Transaction tx) {
            Stop.ThrowIfCancellationRequested();
            tx.VerifyCurrent();
            VerifySignalBetweenStages(name);
            var scan = new ResponseScan { Name = name, State = axes.ToDictionary(a => a.Id, a => a.Center) };
            if (delta != null) {
                for (int i = 0; i < axes.Length && i < delta.Length; i++)
                    scan.State[axes[i].Id] += delta[i];
            }
            TotalPatchCount = levels.Length;
            for (int i = 0; i < levels.Length; i++) {
                int level = levels[i];
                CurrentPatchIndex = i + 1;
                EmitProgress(label, name + " · " + level + "%", stage, stages, i + 1, "patch");
                var r = SampleCore(Patterns.Gray(C, level), name, true, false, true, false, false);
                scan.Points.Add(ResponsePoint.From(level, r));
                if (run != null) run.DecisionReads++;
            }
            tx.VerifyCurrent();
            return scan;
        }

        void AcquireDirectionalResponse(DisplayResponse map, Transaction tx, ResponseAxis[] axes,
            Func<int, ResponseSlope[], int> chooseStep, int[] levels, ResponseScan existingBase) {
            try {
                map.AcquireDirectional(axes, chooseStep, levels, existingBase,
                    (name, level) => {
                        if (level == levels[0]) {
                            VerifySignalBetweenStages("Mappa " + name);
                            if (Log != null) Log("Mappa · " + name);
                        }
                        bool isOffCenterProbe = name != "Base" && name != "Ritorno";
                        var r = SampleCore(Patterns.Gray(C, level), "Mappa " + name, true, false, true, false, isOffCenterProbe);
                        return ResponsePoint.From(level, r);
                    }, (n, count, label) => {
                        CurrentPatchIndex = n;
                        TotalPatchCount = count;
                        EmitProgress("Mappa rapida SDR", label, n, count, n, "patch");
                    }, Stop);
                if (Learning != null) {
                    var readings = Learning.Samples.Where(x => x.Phase.StartsWith("Mappa ")).ToList();
                    if (readings.Count > 0) SessionNote(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "Mappe WB2 rapide · {0} patch in {1:F0} s di acquisizione.",
                        readings.Count, readings.Sum(x => x.Seconds)));
                }
                VerifySignalBetweenStages("Fine mappa");
                tx.VerifyCurrent();
                Stop.ThrowIfCancellationRequested();
            } catch (Exception ex) {
                map.Complete = false;
                if (Log != null) Log("Mappa interrotta · " + ex.Message);
                throw;
            }
        }

        static int[] PreferredProbeSigns(Setup cfg, ResponseScan baseScan, int[] state, bool realHardware,
            int[] initialNative = null, int[] positiveCeiling = null) {
            V rgb100 = cfg.Inverse.Apply(baseScan.At(100).Vector());
            V rgb30 = cfg.Inverse.Apply(baseScan.At(30).Vector());
            double y100 = baseScan.At(100).Y;
            double mean100 = (rgb100.X + rgb100.Y + rgb100.Z) / 3.0;
            double mean30 = (rgb30.X + rgb30.Y + rgb30.Z) / 3.0;
            double[] hi = { rgb100.X, rgb100.Y, rgb100.Z };
            double[] lo = { rgb30.X, rgb30.Y, rgb30.Z };
            var signs = new int[6];
            for (int c = 0; c < 3; c++) {
                if (realHardware && state[c] >= 0) {
                    double ref100 = y100 > 0 ? y100 : mean100;
                    bool clearlyDeficient = hi[c] < ref100 * 0.990 && hi[c] < mean100 * 0.995;
                    int baseCap = initialNative != null && c < initialNative.Length ? Math.Max(0, initialNative[c]) : 0;
                    int topCap = baseCap + JointWb2.MaxPositiveGainAllowance;
                    if (positiveCeiling != null && c < positiveCeiling.Length) topCap = Math.Min(topCap, positiveCeiling[c]);
                    signs[c] = (clearlyDeficient && state[c] < topCap) ? 1 : -1;
                } else {
                    signs[c] = (hi[c] >= mean100 * 0.998) ? -1 : 1;
                }

                double relLo = mean30 > 0 ? lo[c] / mean30 : 1.0;
                double relHi = mean100 > 0 ? hi[c] / mean100 : 1.0;
                signs[3 + c] = (relLo >= relHi) ? -1 : 1;
            }
            return signs;
        }

        static void MergePositiveGainEvidence(IEnumerable<JointRun> priorRuns,
            out bool[] positiveVerified, out int[] positiveCeiling) {
            positiveVerified = new bool[3];
            positiveCeiling = new[] { int.MaxValue, int.MaxValue, int.MaxValue };
            if (priorRuns == null) return;
            foreach (var h in priorRuns) {
                if (h == null) continue;
                for (int k = 0; k < 3; k++) {
                    if (h.PositiveVerified != null && k < h.PositiveVerified.Length && h.PositiveVerified[k])
                        positiveVerified[k] = true;
                    if (h.PositiveCeiling != null && k < h.PositiveCeiling.Length)
                        positiveCeiling[k] = Math.Min(positiveCeiling[k], h.PositiveCeiling[k]);
                }
            }
        }

        static void ProjectSlopesTo6Levels(ResponseScan chk6, V[][] sym3, V[][] min3, V[][] plus3,
            int axisCount, out V[][] sym6, out V[][] min6, out V[][] plus6) {
            sym6 = FullWb2EvalLevels.Select(l => new V[axisCount]).ToArray();
            min6 = FullWb2EvalLevels.Select(l => new V[axisCount]).ToArray();
            plus6 = FullWb2EvalLevels.Select(l => new V[axisCount]).ToArray();
            double y20 = chk6.At(20).Y, y30 = chk6.At(30).Y, y50 = chk6.At(50).Y;
            double y80 = chk6.At(80).Y, y90 = chk6.At(90).Y, y100 = chk6.At(100).Y;

            Func<V[][], int, int, V> interp = (src3, lvl, j) => {
                if (lvl == 30) return src3[0][j];
                if (lvl == 80) return src3[1][j];
                if (lvl == 100) return src3[2][j];
                if (lvl == 20) {
                    double r20 = (y30 > 0 ? y20 / y30 : 0.4) * (j < 3 ? 1.0 : 1.35);
                    return src3[0][j] * r20;
                }
                if (lvl == 50) {
                    const double t = 0.4; // (50 - 30) / (80 - 30)
                    return (src3[0][j] * ((1.0 - t) / Math.Max(0.1, y30)) +
                            src3[1][j] * (t / Math.Max(0.1, y80))) * y50;
                }
                const double t90 = 0.5; // (90 - 80) / (100 - 80)
                return (src3[1][j] * ((1.0 - t90) / Math.Max(0.1, y80)) +
                        src3[2][j] * (t90 / Math.Max(0.1, y100))) * y90;
            };

            for (int i = 0; i < FullWb2EvalLevels.Length; i++) {
                int lvl = FullWb2EvalLevels[i];
                for (int j = 0; j < axisCount; j++) {
                    sym6[i][j] = interp(sym3, lvl, j);
                    min6[i][j] = interp(min3, lvl, j);
                    plus6[i][j] = interp(plus3, lvl, j);
                }
            }
        }

        bool Is6LevelAtTarget(ResponseScan scan6, AdioGuards guards) {
            if (scan6 == null || scan6.Points.Count < FullWb2EvalLevels.Length) return false;
            double w = scan6.At(100).Y;
            if (!(w > 5)) return false;
            double de2 = 0.0;
            for (int i = 0; i < FullWb2EvalLevels.Length; i++) {
                int lvl = FullWb2EvalLevels[i];
                V v = scan6.At(lvl).Vector();
                V tgt = Patterns.Gray(C, lvl).Target;
                double tol = lvl <= 30 ? guards.TargetUv30Milli : guards.TargetUv80Milli;
                if (1000.0 * (Science.UV(v) - Science.UV(tgt)).Norm > tol) return false;
                double de = C.Delta(v * (C.EffectiveWhite / w), tgt);
                de2 += de * de;
            }
            return Math.Sqrt(de2 / FullWb2EvalLevels.Length) <= 1.0;
        }

        bool RunMultiScaleCoarse(IControls tv, Transaction tx, CalibrationOptions opts, int[] state,
            int[] initialNative, string context, int limit, int stage, int stages, List<JointRun> history,
            Wb22Step step, out ResponseScan initial6Scan) {
            initial6Scan = null;
            string label = "ADIO · " + step.Phase;
            var guards = (opts.AdioGuards ?? AdioGuards.PreRegisteredSdrV1()).Copy();
            guards.MaxPhysicalMoves = limit - Trials;
            guards.MaxPatchReads = DecisionLimit(opts) - history.Sum(h => h.DecisionReads);

            var run = LastJoint = new JointRun {
                Profile = NewResponse(tv, tx, context), Limits = opts.Iterations, Experimental = step
            };
            history.Add(run);
            var axes = BindAxes(tv, tx, opts, state, run.Profile);
            run.Controls = axes.Select(a => a.Id).ToArray();

            Func<string, bool, bool> stop = (reason, unreliable) => {
                run.Unreliable = unreliable;
                run.Reason = run.StopReason = reason;
                tx.VerifyCurrent();
                if (!state.Take(6).SequenceEqual(axes.Take(6).Select(a => a.Center)))
                    throw new IOException("Ritorno WB2 incompleto.");
                if (Log != null) Log(label + " · " + reason);
                return false;
            };

            if (guards.MaxPatchReads < FullWb2EvalLevels.Length + 2 * FastWb2ProbeLevels.Length || guards.MaxPhysicalMoves < 2)
                return stop(AdaptiveSearch.Budget, false);
            if (axes.Take(6).All(a => a.Min >= a.Max))
                return stop("Prova combinata non disponibile ai limiti", false);

            // 1. Acquire initial 6-level strict baseline once (reused for 3-level map origin)
            var base6 = ReadWb2Levels(label, "Mappa Base", axes, null, FullWb2EvalLevels, stage, stages, null, tx);
            initial6Scan = base6;
            if (Is6LevelAtTarget(base6, guards)) {
                run.Baseline = base6;
                run.AtTarget = true;
                return stop(AdaptiveSearch.Target, false);
            }

            if (guards.MaxPhysicalMoves < axes.Count(a => a.Min < a.Max) + 1)
                return stop(AdaptiveSearch.Budget, false);

            double maxUv0 = FastWb2ProbeLevels.Max(l =>
                1000.0 * (Science.UV(base6.At(l).Vector()) - Science.UV(Patterns.Gray(C, l).Target)).Norm);
            int[] signs = PreferredProbeSigns(C, base6, state, tv.IsRealHardware, initialNative, null);

            // 2. Self-calibrating directional Jacobian on {30, 80, 100%}
            AcquireDirectionalResponse(run.Profile, tx, axes, (idx, prior) => {
                int s = signs[idx < signs.Length ? idx : 0];
                if (idx == 0) return 2 * s;
                if (tv.IsRealHardware && idx < 3 && s > 0 && state[idx] >= 0) return 2;
                double g0 = prior == null || prior.Length == 0 ? 0.0
                    : prior.Where(p => !p.Unresolved).Select(p => Math.Sqrt(p.DuMilli * p.DuMilli + p.DvMilli * p.DvMilli)).DefaultIfEmpty(0.0).Max();
                if (maxUv0 > 4.0 && g0 > 0.05 && maxUv0 / g0 > 8.0) {
                    int rGain = (int)Science.Clamp(Math.Round(0.38 * maxUv0 / g0), 3, 8);
                    int rOff = 3;
                    return (idx < 3 ? rGain : rOff) * s;
                }
                return 2 * s;
            }, FastWb2ProbeLevels, base6);

            int probeMoves = Math.Max(1, run.Profile.Scans.Count - 2);
            Trials += probeMoves;
            run.MappingTrials = probeMoves;
            run.Baseline = run.Profile.Scans.Last();

            if (!step.Usable(run.Profile, FastWb2ProbeLevels)) return stop("Mappa non affidabile", true);
            if (step.Warning != null && Log != null) Log(label + " · " + step.Warning);

            int maxProbedStep = run.Profile.Jacobian.Count == 0 ? 2 : run.Profile.Jacobian.Max(x => x.Step);
            double gMax = run.Profile.Jacobian.Where(x => !x.Unresolved)
                .Select(x => Math.Sqrt(x.DuMilli * x.DuMilli + x.DvMilli * x.DvMilli)).DefaultIfEmpty(0.0).Max();
            if (maxUv0 > 4.0 && gMax > 0.05 && maxUv0 / gMax > 4.0) {
                step.TrustRadius = (int)Science.Clamp(
                    Math.Max(Math.Round(1.8 * maxProbedStep), Math.Round(0.65 * maxUv0 / gMax)), 2, 14);
            } else {
                step.TrustRadius = Math.Max(2, maxProbedStep);
            }

            int remainingMoves = Math.Max(0, limit - Trials);
            int cap = Math.Min(opts.Iterations.Candidates, remainingMoves);
            cap = Math.Min(cap, (guards.MaxPatchReads - run.DecisionReads) / FastWb2ProbeLevels.Length);
            if (cap < 1) return stop(AdaptiveSearch.Budget, false);

            Action<int?[]> applyBatch = targets6 => {
                tx.SetWb2Batch(targets6);
                for (int k = 0; k < 6; k++) if (targets6[k].HasValue) state[k] = targets6[k].Value;
            };
            var optimizer = new JointWb2(C, guards, axes, FastWb2ProbeLevels, run, Stop,
                null, null, null, null, initialNative, true, null, null, applyBatch);
            bool selected = optimizer.Search(cap, name => {
                if (name.StartsWith("Prova", StringComparison.Ordinal)) Trials++;
                var delta = run.Trials.Count > 0 ? run.Trials.Last().Delta : null;
                var scan = ReadWb2Levels(label, name, axes, delta, FastWb2ProbeLevels, stage, stages, run, tx);
                if (Log != null) Log(label + " · " + name + " · " +
                    string.Join(", ", scan.State.Select(kv => kv.Key + "=" + kv.Value)));
                return scan;
            });
            LogTrialWarnings(label, run);
            if (!selected) return stop(run.Reason, run.Unreliable);
            if (Log != null) Log(label + " · " + run.Reason);
            return true;
        }

        bool RunMultiScaleRecenter(IControls tv, Transaction tx, CalibrationOptions opts, int[] state,
            int[] initialNative, string context, int limit, int stage, int stages, List<JointRun> history,
            Wb22Step step) {
            string label = "ADIO · " + step.Phase;
            var guards = (opts.AdioGuards ?? AdioGuards.PreRegisteredSdrV1()).Copy();
            guards.MaxPhysicalMoves = limit - Trials;
            guards.MaxPatchReads = DecisionLimit(opts) - history.Sum(h => h.DecisionReads);

            var previous = history.Last();
            var run = LastJoint = new JointRun {
                Profile = history[0].Profile, Limits = opts.Iterations, Experimental = step, Reused = true
            };
            previous.Earlier = null;
            run.Earlier = history.ToList();
            history.Add(run);

            var axes = BindAxes(tv, tx, opts, state, run.Profile);
            run.Controls = axes.Select(a => a.Id).ToArray();
            run.Baseline = previous.Selected ? previous.Trials.Last().Measurement : previous.Baseline;
            bool[] priorPosVerified;
            int[] priorPosCeiling;
            MergePositiveGainEvidence(history.Take(history.Count - 1), out priorPosVerified, out priorPosCeiling);
            run.PositiveVerified = (bool[])priorPosVerified.Clone();
            run.PositiveCeiling = (int[])priorPosCeiling.Clone();

            Func<string, bool, bool> stop = (reason, unreliable) => {
                run.Unreliable = unreliable;
                run.Reason = run.StopReason = reason;
                tx.VerifyCurrent();
                if (!state.Take(6).SequenceEqual(axes.Take(6).Select(a => a.Center)))
                    throw new IOException("Ritorno WB2 incompleto.");
                if (Log != null) Log(label + " · " + reason);
                return false;
            };

            tx.VerifyCurrent();
            if (axes.Any(a => a.Center != run.Baseline.State[a.Id]))
                throw new IOException("Centro di ricentraggio diverso dalla misura confermata.");
            if (guards.MaxPhysicalMoves < 1 || guards.MaxPatchReads < FastWb2ProbeLevels.Length)
                return stop(AdaptiveSearch.Budget, false);

            var slopeSrc = history.Last(h => h.FittedSlopes != null && h.FittedSlopes.Length == FastWb2ProbeLevels.Length);
            var priorBest = history.LastOrDefault(h => h.Selected);
            Action<int?[]> applyBatch = targets6 => {
                tx.SetWb2Batch(targets6);
                for (int k = 0; k < 6; k++) if (targets6[k].HasValue) state[k] = targets6[k].Value;
            };
            var optimizer = new JointWb2(C, guards, axes, FastWb2ProbeLevels, run, Stop,
                priorBest == null ? null : priorBest.Trials.Last().Measurement,
                slopeSrc.FittedSlopes, slopeSrc.MinusSlopes, slopeSrc.PlusSlopes,
                initialNative, true, priorPosVerified, priorPosCeiling, applyBatch);
            foreach (var earlier in history.Take(history.Count - 1))
                if (earlier.Baseline != null && earlier.Baseline.State != null)
                    optimizer.Exclude(axes.Select(a => earlier.Baseline.State[a.Id]).ToArray());

            int cap = Math.Min(2, Math.Min(opts.Iterations.Candidates, limit - Trials));
            cap = Math.Min(cap, (guards.MaxPatchReads - run.DecisionReads) / FastWb2ProbeLevels.Length);
            if (cap < 1) return stop(AdaptiveSearch.Budget, false);

            bool selected = optimizer.Search(cap, name => {
                if (name.StartsWith("Prova", StringComparison.Ordinal)) Trials++;
                var delta = run.Trials.Count > 0 ? run.Trials.Last().Delta : null;
                var scan = ReadWb2Levels(label, name, axes, delta, FastWb2ProbeLevels, stage, stages, run, tx);
                if (Log != null) Log(label + " · " + name + " · " +
                    string.Join(", ", scan.State.Select(kv => kv.Key + "=" + kv.Value)));
                return scan;
            });
            LogTrialWarnings(label, run);
            if (!selected) return stop(run.Reason, run.Unreliable);
            if (Log != null) Log(label + " · " + run.Reason);
            return true;
        }

        bool RunMultiScalePolish(IControls tv, Transaction tx, CalibrationOptions opts, int[] state,
            int[] initialNative, string context, int limit, int stage, int stages, List<JointRun> history,
            Wb22Step step, ResponseScan initial6Scan) {
            string label = "ADIO · " + step.Phase;
            var guards = (opts.AdioGuards ?? AdioGuards.PreRegisteredSdrV1()).Copy();
            guards.MaxPhysicalMoves = limit - Trials;
            guards.MaxPatchReads = DecisionLimit(opts) - history.Sum(h => h.DecisionReads);

            var previous = history.Last();
            var run = LastJoint = new JointRun {
                Profile = NewResponse(tv, tx, context), Limits = opts.Iterations, Experimental = step
            };
            previous.Earlier = null;
            run.Earlier = history.ToList();
            history.Add(run);

            var axes = BindAxes(tv, tx, opts, state, run.Profile);
            run.Controls = axes.Select(a => a.Id).ToArray();
            bool[] priorPosVerified;
            int[] priorPosCeiling;
            MergePositiveGainEvidence(history.Take(history.Count - 1), out priorPosVerified, out priorPosCeiling);
            run.PositiveVerified = (bool[])priorPosVerified.Clone();
            run.PositiveCeiling = (int[])priorPosCeiling.Clone();

            Func<string, bool, bool> stop = (reason, unreliable) => {
                run.Unreliable = unreliable;
                run.Reason = run.StopReason = reason;
                tx.VerifyCurrent();
                if (!state.Take(6).SequenceEqual(axes.Take(6).Select(a => a.Center)))
                    throw new IOException("Ritorno WB2 incompleto.");
                if (Log != null) Log(label + " · " + reason);
                return false;
            };

            // 1. Assemble 6-level strict checkpoint at current center without duplicate reads
            ResponseScan chk6;
            var latestSelected = history.Take(history.Count - 1).LastOrDefault(h => h.Selected);
            if (latestSelected == null && initial6Scan != null &&
                state.Take(6).SequenceEqual(initialNative)) {
                chk6 = initial6Scan;
            } else if (latestSelected != null &&
                       latestSelected.Trials.Last().Measurement.Points.Count == FastWb2ProbeLevels.Length &&
                       axes.All(a => latestSelected.Trials.Last().Measurement.State[a.Id] == a.Center)) {
                var known3 = latestSelected.Trials.Last().Measurement;
                var extra3 = ReadWb2Levels(label, "Checkpoint 6 livelli", axes, null, new[] { 20, 50, 90 }, stage, stages, run, tx);
                chk6 = new ResponseScan { Name = "Checkpoint 6 livelli", State = axes.ToDictionary(a => a.Id, a => a.Center) };
                foreach (int lvl in FullWb2EvalLevels) {
                    var pt = known3.Points.FirstOrDefault(p => p.Level == lvl) ?? extra3.At(lvl);
                    chk6.Points.Add(pt);
                }
            } else {
                chk6 = ReadWb2Levels(label, "Checkpoint 6 livelli", axes, null, FullWb2EvalLevels, stage, stages, run, tx);
            }
            run.Baseline = chk6;

            if (Is6LevelAtTarget(chk6, guards)) {
                run.AtTarget = true;
                return stop(AdaptiveSearch.Target, false);
            }
            if (limit - Trials < 1 || guards.MaxPatchReads - run.DecisionReads < FullWb2EvalLevels.Length)
                return stop(AdaptiveSearch.Budget, false);

            // 2. Conditional local refresh on {30, 80, 100%} ONLY if coarse moved > 3 ticks or model drifted
            int maxTravel = Enumerable.Range(0, 6).Max(k => Math.Abs(state[k] - initialNative[k]));
            var slopeSrc = history.Take(history.Count - 1)
                .LastOrDefault(h => h.FittedSlopes != null && h.FittedSlopes.Length == FastWb2ProbeLevels.Length);
            bool needRefresh = slopeSrc == null || maxTravel > 3 || history.Take(history.Count - 1).Any(h => h.Unreliable);

            V[][] sym3, min3, plus3;
            if (needRefresh && limit - Trials >= axes.Count(a => a.Min < a.Max) + 2) {
                int[] signs = PreferredProbeSigns(C, chk6, state, tv.IsRealHardware, initialNative, priorPosCeiling);
                AcquireDirectionalResponse(run.Profile, tx, axes,
                    (idx, prior) => {
                        int s = signs[idx < signs.Length ? idx : 0];
                        if (tv.IsRealHardware && idx < 3 && s > 0 && state[idx] >= 0) {
                            int baseCap = initialNative != null && idx < initialNative.Length ? Math.Max(0, initialNative[idx]) : 0;
                            int topCap = Math.Min(baseCap + JointWb2.MaxPositiveGainAllowance, priorPosCeiling[idx]);
                            return Math.Min(2, Math.Max(1, topCap - state[idx]));
                        }
                        return (idx < 3 ? 2 : 3) * s;
                    },
                    FastWb2ProbeLevels, chk6);
                int probeMoves = Math.Max(1, run.Profile.Scans.Count - 2);
                Trials += probeMoves;
                run.MappingTrials = probeMoves;
                if (!step.Usable(run.Profile, FastWb2ProbeLevels)) return stop("Mappa di rifinitura non affidabile", true);
                if (step.Warning != null && Log != null) Log(label + " · " + step.Warning);

                // Merge refreshed {30, 80, 100%} return points into chk6
                var ret3 = run.Profile.Scans.Last();
                var merged = new ResponseScan { Name = chk6.Name, State = chk6.State };
                foreach (int lvl in FullWb2EvalLevels) {
                    var fresh = ret3.Points.FirstOrDefault(p => p.Level == lvl);
                    merged.Points.Add(fresh ?? chk6.At(lvl));
                }
                run.Baseline = chk6 = merged;

                sym3 = FastWb2ProbeLevels.Select(l => new V[axes.Length]).ToArray();
                min3 = FastWb2ProbeLevels.Select(l => new V[axes.Length]).ToArray();
                plus3 = FastWb2ProbeLevels.Select(l => new V[axes.Length]).ToArray();
                for (int i = 0; i < FastWb2ProbeLevels.Length; i++) {
                    for (int j = 0; j < axes.Length; j++) {
                        var col = run.Profile.Jacobian.Single(x => x.Control == axes[j].Id && x.Level == FastWb2ProbeLevels[i]);
                        sym3[i][j] = col.Unresolved ? new V() : new V(col.DX, col.DY, col.DZ);
                        min3[i][j] = col.ForDelta(-1);
                        plus3[i][j] = col.ForDelta(1);
                    }
                }
            } else {
                if (slopeSrc == null) return stop(AdaptiveSearch.Budget, false);
                run.Profile = history[0].Profile;
                run.Reused = true;
                sym3 = slopeSrc.FittedSlopes;
                min3 = slopeSrc.MinusSlopes;
                plus3 = slopeSrc.PlusSlopes;
            }

            V[][] sym6, min6, plus6;
            ProjectSlopesTo6Levels(chk6, sym3, min3, plus3, axes.Length, out sym6, out min6, out plus6);

            int cap = Math.Min(2, Math.Min(opts.Iterations.Candidates, limit - Trials));
            cap = Math.Min(cap, (guards.MaxPatchReads - run.DecisionReads) / FullWb2EvalLevels.Length);
            if (cap < 1) return stop(AdaptiveSearch.Budget, false);

            Action<int?[]> applyBatch = targets6 => {
                tx.SetWb2Batch(targets6);
                for (int k = 0; k < 6; k++) if (targets6[k].HasValue) state[k] = targets6[k].Value;
            };
            var optimizer = new JointWb2(C, guards, axes, FullWb2EvalLevels, run, Stop,
                null, sym6, min6, plus6, initialNative, true, priorPosVerified, priorPosCeiling, applyBatch);
            bool selected = optimizer.Search(cap, name => {
                if (name.StartsWith("Prova", StringComparison.Ordinal)) Trials++;
                var delta = run.Trials.Count > 0 ? run.Trials.Last().Delta : null;
                var scan = ReadWb2Levels(label, name, axes, delta, FullWb2EvalLevels, stage, stages, run, tx);
                if (Log != null) Log(label + " · " + name + " · " +
                    string.Join(", ", scan.State.Select(kv => kv.Key + "=" + kv.Value)));
                return scan;
            });
            LogTrialWarnings(label, run);
            if (!selected) return stop(run.Reason, run.Unreliable);
            if (Log != null) Log(label + " · " + run.Reason);
            return true;
        }

        void LogTrialWarnings(string label, JointRun run) {
            if (Log == null || run == null) return;
            foreach (var trial in run.Trials) {
                if (trial.PredictionFailed) Log(label + " · previsione fuori tolleranza · " + trial.Source);
                if (trial.GuardDetail != null) Log(label + " · " + trial.GuardDetail);
            }
        }
    }
}
