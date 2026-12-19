// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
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

        bool RunJoint(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, string context,
            AdioGuards guards, int stage, int stages) {
            var run = LastJoint = new JointRun { Profile = NewResponse(tv, tx, context) };
            var axes = BindAxes(tv, tx, opts, state, run.Profile);
            var levels = ResponseLevels(opts);
            run.Controls = axes.Select(a => a.Id).ToArray();
            int initialTrials = Trials;
            Func<string,bool> fallback = reason => {
                guards.MaxPhysicalMoves -= Trials - initialTrials;
                guards.MaxPatchReads -= run.DecisionReads;
                run.Reason = reason;
                tx.VerifyCurrent();
                if (!state.Take(6).SequenceEqual(axes.Take(6).Select(a => a.Center)))
                    throw new IOException("Ritorno WB2 incompleto.");
                if (Log != null) Log("ADIO v2 · " + reason + (opts.Nits == null ? " · ritorno ad ADIO v1.2" : " · mantenimento centro WB2"));
                return false;
            };
            if (guards.MaxPatchReads < 2 * levels.Length + 3 || guards.MaxPhysicalMoves < 2)
                return fallback("Budget insufficiente per prova e riconferma");
            if (axes[2].Radius == 0 || axes[5].Radius == 0)
                return fallback("Prova combinata non disponibile ai limiti");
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
                    EmitProgress("ADIO v2", name + " · " + level + "%", stage, stages, i + 1, "patch");
                    var r = SampleCore(Patterns.Gray(C, level), name, true, false, true, false);
                    scan.Points.Add(ResponsePoint.From(level, r));
                    run.DecisionReads++;
                }
                tx.VerifyCurrent();
                return scan;
            };
            // A preceding EOTF change invalidates the response even if the backup still matches.
            if (opts.Nits == null && state.SequenceEqual(tx.Original) && MatchesProfile(opts.PreviousMap, run.Profile, axes, levels)) {
                var probe = read("Controllo mappa");
                run.ProfileCheck = probe;
                if (JointWb2.Consistent(opts.PreviousMap.Scans.Last(), probe, levels)) {
                    run.Profile = opts.PreviousMap;
                    run.Baseline = probe;
                    run.Reused = true;
                    if (Log != null) Log("ADIO v2 · mappa precedente riconfermata");
                } else if (Log != null) Log("ADIO v2 · deriva eccessiva, nuova caratterizzazione");
            }
            if (!run.Reused) {
                // Charge each non-center configuration once and leave room for a candidate and fallback.
                int count = 2 * axes.Count(a => a.Radius > 0) + 1;
                if (guards.MaxPhysicalMoves < count + 2) return fallback("Budget insufficiente per la mappa");
                AcquireResponse(run.Profile, tx, axes, levels);
                Trials += count;
                run.MappingTrials = count;
                run.Baseline = run.Profile.Scans.Last();
            }
            if (!JointWb2.Reliable(run.Profile, levels)) return fallback("Deriva o errore di previsione eccessivo");
            int cap = Math.Min(3, guards.MaxPhysicalMoves - run.MappingTrials - 1);
            // The mapping scan is explicit and separately counted. Reserve three reads for
            // the two anchors and W100 if v1.2 has to take over.
            cap = Math.Min(cap, (guards.MaxPatchReads - run.DecisionReads - 3) / levels.Length - 1);
            if (cap < 1) return fallback("Budget insufficiente per la conferma");
            var optimizer = new JointWb2(C, guards, PreAnchor.White, axes, levels, run, Stop);
            bool selected = optimizer.Search(cap, name => {
                if (name.StartsWith("Prova", StringComparison.Ordinal)) Trials++;
                var scan = read(name);
                if (Log != null) Log("ADIO v2 · " + name + " · " +
                    string.Join(", ", scan.State.Select(kv => kv.Key + "=" + kv.Value)));
                return scan;
            });
            if (!selected) return fallback(run.Reason);
            if (Log != null) Log("ADIO v2 · " + run.Reason);
            return true;
        }
    }
}
