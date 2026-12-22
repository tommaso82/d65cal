// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace D65Cal {
    public partial class Engine {
        public JointRun LastJoint { get; private set; }

        static int DecisionLimit(CalibrationOptions opts) {
            if (opts.AdioGuards != null) return opts.AdioGuards.MaxPatchReads;
            return (opts.Iterations.Candidates + 1 + 2 * (opts.RbIterations.Value + 1)) * ResponseLevels(opts).Length;
        }

        bool RunJoint(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, string context,
            int limit, int stage, int stages, List<JointRun> history, Wb22Step step) {
            bool rb = step.RbIndex > 0;
            string label = "ADIO 2.2 · " + step.Phase;
            var guards = (opts.AdioGuards ?? AdioGuards.PreRegisteredSdrV1()).Copy();
            guards.MaxPhysicalMoves = limit - Trials;
            guards.MaxPatchReads = DecisionLimit(opts) - history.Sum(h => h.DecisionReads);
            var previous = history.LastOrDefault();
            var run = LastJoint = new JointRun { Profile = NewResponse(tv, tx, context), Limits = opts.Iterations,
                Experimental = step };
            if (history.Count > 0) {
                previous.Earlier = null;
                run.Earlier = history.ToList();
            }
            history.Add(run);
            var axes = BindAxes(tv, tx, opts, state, run.Profile);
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
            if (!run.Reused) {
                // Charge each non-center configuration once and reserve a candidate and its confirmation.
                int count = 2 * axes.Count(a => a.Radius > 0) + (axes.Take(6).Count(a => a.Radius > 0) >= 2 ? 1 : 0);
                if (guards.MaxPhysicalMoves < count + 2) return stop(AdaptiveSearch.Budget, false);
                AcquireResponse(run.Profile, tx, axes, levels);
                Trials += count;
                run.MappingTrials = count;
                run.Baseline = run.Profile.Scans.Last();
            }
            if (!step.Usable(run.Profile, levels)) return stop("Mappa non affidabile", true);
            if (step.Warning != null && Log != null) Log(label + " · " + step.Warning);
            int cap = Math.Min(opts.Iterations.Candidates, guards.MaxPhysicalMoves - run.MappingTrials - 1);
            cap = Math.Min(cap, (guards.MaxPatchReads - run.DecisionReads) / levels.Length - 1);
            if (cap < 1) return stop(AdaptiveSearch.Budget, false);
            if (step.Restricted) cap = 1;
            var priorBest = history.LastOrDefault(h => h.Selected);
            var optimizer = new JointWb2(C, guards, axes, levels, run, Stop,
                priorBest == null ? null : priorBest.Trials.Last().Measurement,
                rb ? history[0].FittedSlopes : null);
            if (rb) {
                // Do not walk back to a previously measured centre on the same fit.
                foreach (var earlier in history.Take(history.Count - 1))
                    optimizer.Exclude(axes.Select(a => earlier.Baseline.State[a.Id]).ToArray());
            }
            bool selected = optimizer.Search(cap, name => {
                if (name.StartsWith("Prova", StringComparison.Ordinal)) Trials++;
                var scan = read(name);
                if (Log != null) Log(label + " · " + name + " · " +
                    string.Join(", ", scan.State.Select(kv => kv.Key + "=" + kv.Value)));
                return scan;
            });
            if (Log != null) {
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
