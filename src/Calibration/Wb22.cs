// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace D65Cal {
    public sealed class Wb22Step {
        public string Phase, Warning;
        public int RbLimit, RbIndex;
        public bool FinalRgb;
        public double Seconds;
        public List<JointTrial> Shortlist = new List<JointTrial>();
        internal bool Restricted { get { return RbIndex > 0 || FinalRgb; } }

        internal bool Allows(int[] delta) {
            // Native order: Gain RGB, Offset RGB. The origin is handled separately.
            if (!Restricted) return true;
            if (RbIndex > 0 && (delta[1] != 0 || delta[4] != 0)) return false;
            int doubles = 0;
            foreach (int d in delta) {
                if (d < -2 || d > 2) return false;
                if (Math.Abs(d) == 2 && (FinalRgb || ++doubles > 1)) return false;
            }
            return true;
        }

        // Permit one moderately displaced Y level across both centre checks and
        // the combined probe. Never forgive chromatic errors or missing checks.
        internal bool Usable(DisplayResponse m, int[] levels) {
            if (JointWb2.Reliable(m, levels)) return true;
            if (m == null || !m.Complete || m.Scans.Count < 2 || m.Validation.Count != levels.Length ||
                !(m.MaxReturnUvMilli <= 1.5 && m.MaxReturnYPct <= 3)) return false;
            var affected = new HashSet<int>();
            foreach (int l in levels) {
                var checks = m.Validation.Where(p => p.Level == l).ToList();
                if (checks.Count != 1 || !(checks[0].ErrorUvMilli >= 0 && checks[0].ErrorUvMilli <= 1.5)) return false;
                double y = Math.Abs(checks[0].ErrorYPct);
                foreach (var scan in m.Scans.Where(s => s.Name == "Controllo deriva" || s.Name == "Ritorno"))
                    y = Math.Max(y, Math.Abs(100 * (scan.At(l).Y / m.Scans[0].At(l).Y - 1)));
                if (!(y <= 3)) return false;
                if (y > 1.5) affected.Add(l);
            }
            if (affected.Count != 1) return false;
            Warning = "Scostamento Y isolato al " + affected.Single() + "% · solo ricerca locale";
            return true;
        }
    }

    public partial class Engine {
        void RunWb22(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, string context,
            int limit, int stage, int stages, List<JointRun> history) {
            int rb = opts.RbIterations.Value;
            // Keep the second full scan and a confirmed unit-step move in reserve.
            const int reserve = 15;
            Func<int,bool,bool> execute = (index, final) => {
                var step = new Wb22Step { RbLimit = rb, RbIndex = index, FinalRgb = final,
                    Phase = final ? "RGB finale ±1" : index == 0 ? "RGB iniziale" : "RB " + index + "/" + rb };
                var watch = Stopwatch.StartNew();
                if (Log != null) Log("ADIO 2.2 · " + step.Phase);
                try {
                    return RunJoint(tv, tx, opts, state, context, final ? limit : limit - reserve,
                        stage, stages, history, step);
                } finally { step.Seconds = watch.Elapsed.TotalSeconds; }
            };
            execute(0, false);
            for (int i = 1; i <= rb; i++) {
                // A poor RB prediction cannot update the slopes. A repeatable measured
                // improvement can still serve as the next centre on the original fit.
                if ((i == 1 && LastJoint.Unreliable) ||
                    LastJoint.AtTarget || LastJoint.Baseline == null ||
                    limit - Trials < reserve + 2 || DecisionLimit(opts) - history.Sum(h => h.DecisionReads) < 24) break;
                if (!execute(i, false)) break;
            }
            execute(0, true);
        }
    }
}
