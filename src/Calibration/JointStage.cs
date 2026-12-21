// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace D65Cal {
    public partial class Engine {
        public JointRun LastJoint { get; private set; }

        // Only accept a profile from this application instance, acquired in standalone mode.
        // Match all controls, including settings outside WB2, before the live optical check.
        internal static bool MatchesProfile(DisplayResponse old, DisplayResponse now, ResponseAxis[] axes, int[] grid) {
            if (old == null || !old.Restored || old.Schema != now.Schema || old.Hardware != now.Hardware ||
                string.IsNullOrEmpty(now.BackupHash) || old.BackupHash != now.BackupHash || old.Context != now.Context ||
                old.ConditionsHash != now.ConditionsHash || !JointWb2.Reliable(old, grid)) return false;
            var center = old.Scans[0];
            if (!center.Points.Select(p => p.Level).SequenceEqual(grid) || center.State.Count != axes.Length) return false;
            foreach (var a in axes) {
                int value;
                if (!center.State.TryGetValue(a.Id, out value) || value != a.Center) return false;
                if (a.Radius > 0 && !grid.All(l => old.Jacobian.Count(c =>
                    c.Level == l && c.Control == a.Id && c.Step == a.Radius) == 1)) return false;
            }
            return true;
        }

        bool RunAdaptiveWb(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, int limit,
            int stage, int stages, double white, int spentReads) {
            var guards = (opts.AdioGuards ?? AdioGuards.PreRegisteredSdrV1()).Copy();
            guards.MaxPhysicalMoves = Math.Min(guards.MaxPhysicalMoves, Math.Max(0, limit - Trials));
            // An explicit guard contract is shared with v2. Otherwise v1.2 retains its own
            // conservative read ceiling within the remaining decision budget.
            guards.MaxPatchReads = Math.Min(guards.MaxPatchReads, DecisionLimit(opts) - spentReads);
            var initial = new AdioWb2State(state.Take(6).ToArray(), Enumerable.Range(0,6).Select(tv.MinBound).ToArray(),
                Enumerable.Range(0,6).Select(tv.MaxBound).ToArray());
            EmitProgress("Fase · WB 2 Punti (ADIO v1.2)", "Ottimizzazione inversa discreta SDR", stage, stages, 0, "m-u'v'");
            var eval = new EngineAdioEvaluator(this, tx, state, stage, stages);
            var solver = new AdioWb2Optimizer(eval, guards);
            LastAdioTelemetry = solver.Run(initial, opts.Wb2HighIreSdr, opts.Wb2LowIreSdr, white, Stop).Telemetry;
            return !state.Take(6).SequenceEqual(initial.ToArray());
        }

        static int DecisionLimit(CalibrationOptions opts) {
            if (opts.AdioGuards != null) return opts.AdioGuards.MaxPatchReads;
            if (!opts.UseJointWb2) return 36;
            if (opts.RbIterations.HasValue)
                return (opts.Iterations.Candidates + 1 + 2 * (opts.RbIterations.Value + 1)) * ResponseLevels(opts).Length;
            // Each map can require an optical check, the candidates and a confirmation.
            return Math.Max(36, (opts.Iterations.Candidates + 2) * ResponseLevels(opts).Length * opts.Iterations.WbPasses + 9);
        }

        void RunFixedJoint(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, string context,
            int limit, int stage, int stages) {
            var history = new List<JointRun>();
            if (opts.AdioGuards != null) limit = Trials + Math.Min(limit - Trials, opts.AdioGuards.MaxPhysicalMoves);
            if (opts.RbIterations.HasValue) {
                RunWb22(tv, tx, opts, state, context, limit, stage, stages, history);
                return;
            }
            for (int pass = 1; pass <= opts.Iterations.WbPasses; pass++) {
                if (pass > 1 && (LastJoint.Selected || !LastJoint.Unreliable) && limit - Trials < 15) break;
                bool selected = RunJoint(tv, tx, opts, state, context, limit, stage, stages, history);
                var run = LastJoint;
                if (!selected) {
                    if (RetryModel(opts, history, limit)) continue;
                    break;
                }
                // Confirmed gains can also be interior or empirical.
                if (run.AtTarget) break;
            }
            if (LastJoint.Selected && !LastJoint.AtTarget)
                LastJoint.Reason += " · " + (history.Count >= opts.Iterations.WbPasses ? AdaptiveSearch.Passes : AdaptiveSearch.Budget);
            if (Log != null) Log("Fine WB2 · " + LastJoint.Reason);
        }

        int RetryCost() {
            var suspect = LastJoint.Trials.LastOrDefault();
            int controls = suspect == null ? 6 : Enumerable.Range(0,6).Count(i => i == 2 || i == 5 || suspect.Delta[i] != 0);
            return 2 * controls + 3;
        }

        bool RetryModel(CalibrationOptions opts, List<JointRun> history, int limit) {
            if (!LastJoint.Unreliable || history.Count >= opts.Iterations.WbPasses ||
                history.Count(h => h.Refinement) >= opts.Iterations.Refinements || limit - Trials < RetryCost() ||
                DecisionLimit(opts) - history.Sum(h => h.DecisionReads) < 2 * ResponseLevels(opts).Length) return false;
            if (Log != null) Log("ADIO v2.1 · rifinitura WB2 a ±1 sugli assi incerti");
            return true;
        }

        bool RunJoint(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, string context,
            int limit, int stage, int stages, List<JointRun> history, Wb22Step step = null) {
            bool rb = step != null && step.RbIndex > 0;
            string label = step == null ? "ADIO v2.1" : "ADIO 2.2 · " + step.Phase;
            var guards = (opts.AdioGuards ?? AdioGuards.PreRegisteredSdrV1()).Copy();
            if (opts.FixedWbPolicy) guards.MaxWhiteLossPct = PhotometricReview.WhiteLimit;
            guards.MaxPhysicalMoves = limit - Trials;
            guards.MaxPatchReads = DecisionLimit(opts) - history.Sum(h => h.DecisionReads);
            var previous = history.LastOrDefault();
            var run = LastJoint = new JointRun { Profile = NewResponse(tv, tx, context), Limits = opts.Iterations,
                Experimental = step, Refinement = step == null && previous != null && previous.Unreliable && !previous.Selected };
            if (history.Count > 0 && opts.Nits == null) {
                previous.Earlier = null;
                run.Earlier = history.ToList();
            }
            history.Add(run);
            // The optional light binding is single-use. Subsequent maps keep the verified light fixed.
            var binding = opts.Copy();
            if (previous != null) binding.MapPanelLight = false;
            var axes = BindAxes(tv, tx, binding, state, run.Profile);
            if (run.Refinement) {
                var suspect = previous.Trials.LastOrDefault();
                for (int j = 0; j < axes.Length; j++) {
                    var a = axes[j];
                    // Remeasure only involved RGB controls plus the independent B pair.
                    bool active = j == 2 || j == 5 || suspect == null || suspect.Delta[j] != 0;
                    axes[j] = new ResponseAxis(a.Id, a.Center, active ? a.Min : a.Center, active ? a.Max : a.Center, 1, a.Set);
                }
            }
            var levels = ResponseLevels(opts);
            run.Controls = axes.Select(a => a.Id).ToArray();
            Func<string,bool,bool> stop = (reason,unreliable) => {
                run.Unreliable = unreliable;
                run.Reason = run.StopReason = reason;
                tx.VerifyCurrent();
                if (!state.Take(6).SequenceEqual(axes.Take(6).Select(a => a.Center)))
                    throw new IOException("Ritorno WB2 incompleto.");
                if (Log != null) Log(label + " · " + reason);
                return false;
            };
            if (guards.MaxPatchReads < 2 * levels.Length || guards.MaxPhysicalMoves < 2)
                return stop(AdaptiveSearch.Budget, false);
            if (axes.Take(6).All(a => a.Radius == 0))
                return stop("Prova combinata non disponibile ai limiti", false);
            Func<string,ResponseScan> read = name => {
                Stop.ThrowIfCancellationRequested();
                tx.VerifyCurrent();
                VerifySignalBetweenStages(name);
                var scan = new ResponseScan { Name = name, State = axes.ToDictionary(a => a.Id, a => a.Center) };
                if (run.Trials.Count > 0) {
                    var delta = run.Trials.Last().Delta;
                    for (int i = 0; i < axes.Length; i++) scan.State[axes[i].Id] += delta[i];
                }
                TotalPatchCount = levels.Length;
                for (int i = 0; i < levels.Length; i++) {
                    int level = levels[i];
                    CurrentPatchIndex = i + 1;
                    EmitProgress(label, name + " · " + level + "%", stage, stages, i + 1, "patch");
                    var r = SampleCore(Patterns.Gray(C, level), name, true, false, true, false);
                    scan.Points.Add(ResponsePoint.From(level, r));
                    run.DecisionReads++;
                }
                tx.VerifyCurrent();
                return scan;
            };
            if (rb) {
                tx.VerifyCurrent();
                run.Profile = history[0].Profile;
                run.Baseline = previous.Selected ? previous.Trials.Last().Measurement : previous.Baseline;
                if (axes.Any(a => a.Center != run.Baseline.State[a.Id]))
                    throw new IOException("Centro RB diverso dalla misura confermata.");
                run.Reused = true;
            }
            // A preceding EOTF change invalidates the response even if the backup still matches.
            if (step == null && previous == null && !opts.JointColor && opts.Nits == null && guards.MaxPatchReads >= 3 * levels.Length && state.SequenceEqual(tx.Original) && MatchesProfile(opts.PreviousMap, run.Profile, axes, levels)) {
                var probe = read("Controllo mappa");
                run.ProfileCheck = probe;
                if (JointWb2.Consistent(opts.PreviousMap.Scans.Last(), probe, levels)) {
                    run.Profile = opts.PreviousMap;
                    run.Baseline = probe;
                    run.Reused = true;
                    if (Log != null) Log("ADIO v2.1 · mappa precedente riconfermata");
                } else if (Log != null) Log("ADIO v2.1 · deriva eccessiva, nuova caratterizzazione");
            }
            if (!run.Reused) {
                // Charge each non-center configuration once and reserve a candidate and its confirmation.
                int count = 2 * axes.Count(a => a.Radius > 0) + (axes.Take(6).Count(a => a.Radius > 0) >= 2 ? 1 : 0);
                if (guards.MaxPhysicalMoves < count + 2) return stop(AdaptiveSearch.Budget, false);
                AcquireResponse(run.Profile, tx, axes, levels);
                Trials += count;
                run.MappingTrials = count;
                run.Baseline = run.Profile.Scans.Last();
            }
            if (step != null) {
                if (!step.Usable(run.Profile, levels)) return stop("Mappa non affidabile", true);
                if (step.Warning != null && Log != null) Log(label + " · " + step.Warning);
            } else if (!(run.Profile.MaxReturnUvMilli <= 1.5 && run.Profile.MaxReturnYPct <= 1.5))
                return stop("Deriva al ritorno · mappa esclusa", true);
            else run.Unreliable = !JointWb2.Reliable(run.Profile, levels);
            int cap = Math.Min(opts.Iterations.Candidates, guards.MaxPhysicalMoves - run.MappingTrials - 1);
            cap = Math.Min(cap, (guards.MaxPatchReads - run.DecisionReads) / levels.Length - 1);
            if (cap < 1) return stop(AdaptiveSearch.Budget, false);
            if (step != null && step.Restricted) cap = 1;
            var priorBest = opts.Nits == null ? history.LastOrDefault(h => h.Selected) : null;
            var optimizer = new JointWb2(C, guards, PreAnchor.White, axes, levels, run, Stop,
                priorBest == null ? null : priorBest.Trials.Last().Measurement,
                priorBest == null || step != null ? null : history.First(h => h.Selected).Baseline,
                rb ? history[0].FittedSlopes : null);
            if (rb) {
                // Do not walk back to a previously measured centre on the same fit.
                foreach (var earlier in history.Take(history.Count - 1))
                    optimizer.Exclude(axes.Select(a => earlier.Baseline.State[a.Id]).ToArray());
            }
            if (step == null && axes.Length == 6 && !opts.MapPanelLight) {
                foreach (var earlier in history.Take(history.Count - 1)) {
                    if (earlier.Profile.MaxReturnYPct > 1.5 || earlier.Profile.MaxReturnUvMilli > 1.5 ||
                        earlier.Controls.Length != 6 || (LastNitRun != null && LastNitRun.Moves != earlier.LightMoves)) continue;
                    foreach (var row in earlier.Probes.Concat(earlier.Trials).Where(t => t.Measurement != null))
                        optimizer.Exclude(axes.Select(a => row.Measurement.State[a.Id]).ToArray());
                }
            }
            run.LightMoves = LastNitRun == null ? 0 : LastNitRun.Moves;
            bool selected = optimizer.Search(cap, name => {
                if (name.StartsWith("Prova", StringComparison.Ordinal)) Trials++;
                var scan = read(name);
                if (Log != null) Log(label + " · " + name + " · " +
                    string.Join(", ", scan.State.Select(kv => kv.Key + "=" + kv.Value)));
                return scan;
            });
            if (step != null && Log != null) {
                foreach (var trial in run.Trials) {
                    if (trial.PredictionFailed) Log(label + " · previsione fuori tolleranza · " + trial.Source);
                    if (trial.GuardDetail != null) Log(label + " · " + trial.GuardDetail);
                }
            }
            if (!selected) return stop(run.Reason, run.Unreliable);
            if (Log != null) Log(label + " · " + run.Reason);
            return true;
        }
    }
}
