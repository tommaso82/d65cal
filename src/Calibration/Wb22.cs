// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace D65Cal {
    internal sealed class Wb2Schedule {
        public SignalStandard Standard;
        public int[] FastLevels;
        public int[] FullLevels;
        public int[] ExtraCheckpoint;
        public int LowLevel;
        public int MidHighLevel;
        public int HighAnchorLevel;
        public string LevelUnit;
        public bool NormalizeToHighAnchor;
        public double DeAtTargetLimit;

        public static Wb2Schedule For(Setup cfg) {
            var fast = Patterns.Wb2FastLevels(cfg);
            var full = Patterns.Wb2CheckpointLevels(cfg);
            return new Wb2Schedule {
                Standard = cfg.Standard,
                FastLevels = fast,
                FullLevels = full,
                ExtraCheckpoint = full.Where(l => !fast.Contains(l)).ToArray(),
                LowLevel = fast[0],
                MidHighLevel = fast[1],
                HighAnchorLevel = fast[2],
                LevelUnit = cfg.IsHdr10 ? " nit" : "%",
                NormalizeToHighAnchor = !cfg.IsHdr10,
                DeAtTargetLimit = cfg.IsSdr ? 1.0 : (cfg.IsHlg ? 1.5 : 1.4)
            };
        }
    }

    public sealed class Wb22Step {
        public string Phase, Warning;
        public int RbLimit, RbIndex, TrustRadius;
        public bool FinalRgb, LockGreenOffset;
        public double Seconds;
        public List<JointTrial> Shortlist = new List<JointTrial>();
        internal bool Restricted { get { return RbIndex > 0 || FinalRgb; } }

        internal bool Allows(int[] delta) {
            // Native order: Gain RGB, Offset RGB. The origin is handled separately.
            if (LockGreenOffset && delta.Length > 4 && delta[4] != 0) return false;
            if (TrustRadius > 0) {
                int cap = FinalRgb ? 1 : TrustRadius;
                for (int i = 0; i < delta.Length; i++)
                    if (Math.Abs(delta[i]) > cap) return false;
                return true;
            }
            if (!Restricted) return true;
            if (RbIndex > 0 && (delta[1] != 0 || delta[4] != 0)) return false;
            int doubles = 0;
            foreach (int d in delta) {
                if (d < -2 || d > 2) return false;
                if (Math.Abs(d) == 2 && (FinalRgb || ++doubles > 1)) return false;
            }
            return true;
        }

        // Permit one moderately displaced Y level across return/validation checks.
        // Never forgive chromatic errors or missing checks.
        internal bool Usable(DisplayResponse m, int[] levels) {
            if (JointWb2.Reliable(m, levels)) return true;
            if (m == null || !m.Complete || m.Scans.Count < 2 ||
                !(m.MaxReturnUvMilli <= 1.5 && m.MaxReturnYPct <= 3)) return false;
            if (m.Validation.Count == 0) {
                var baseScan = m.Scans[0];
                var retScan = m.Scans[m.Scans.Count - 1];
                int displaced = 0;
                int displacedLevel = 0;
                foreach (int l in levels) {
                    double duv = 1000.0 * (Science.UV(retScan.At(l).Vector()) - Science.UV(baseScan.At(l).Vector())).Norm;
                    double dy = Math.Abs(100.0 * (retScan.At(l).Y / baseScan.At(l).Y - 1.0));
                    if (!(duv <= 1.5 && dy <= 3.0)) return false;
                    if (dy > 1.5) { displaced++; displacedLevel = l; }
                }
                if (displaced > 1) return false;
                if (displaced == 1)
                    Warning = "Scostamento Y isolato al " + displacedLevel + "% · solo ricerca locale";
                return true;
            }
            if (m.Validation.Count != levels.Length) return false;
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
        static readonly int[] FastWb2ProbeLevels = { 30, 80, 100 };
        static readonly int[] FullWb2EvalLevels = { 20, 30, 50, 80, 90, 100 };

        void RunWb22(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, string context,
            int limit, int stage, int stages, List<JointRun> history) {
            var sched = Wb2Schedule.For(C);
            int rb = opts.RbIterations.Value;
            int[] initialNative = (int[])state.Take(6).ToArray();
            // Keep enough reserve for local refresh (<= 6 moves) and final +-1 Vernier verification.
            const int reserve = 8;

            // Phase 1: Self-calibrating directional 3-level map + coarse trust-region jump
            var coarseStep = new Wb22Step {
                RbLimit = rb, RbIndex = 0, FinalRgb = false,
                LockGreenOffset = true, Phase = "Avvicinamento rapido " + string.Join("/", sched.FastLevels) + sched.LevelUnit
            };
            ResponseScan initial6Scan;
            var watch1 = Stopwatch.StartNew();
            if (Log != null) Log("ADIO · " + coarseStep.Phase);
            bool moved1;
            try {
                moved1 = RunMultiScaleCoarse(tv, tx, opts, state, initialNative, context,
                    Math.Max(Trials + 8, limit - reserve), stage, stages, history, coarseStep, sched, out initial6Scan);
            } finally { coarseStep.Seconds = watch1.Elapsed.TotalSeconds; }

            // Phase 2: Up to `rb` trust-region recentering jumps on sched.FastLevels reusing Broyden-updated slopes
            if (moved1 && !LastJoint.AtTarget && !LastJoint.Unreliable) {
                for (int i = 1; i <= rb; i++) {
                    if (LastJoint.AtTarget || LastJoint.Baseline == null || limit - Trials < reserve + 1) break;
                    double maxUv3 = sched.FastLevels.Max(l =>
                        1000.0 * (Science.UV(LastJoint.Trials.Last().Measurement.At(l).Vector()) -
                                  Science.UV(Patterns.Gray(C, l).Target)).Norm);
                    if (maxUv3 <= 1.25) break;

                    var recStep = new Wb22Step {
                        RbLimit = rb, RbIndex = i, FinalRgb = false,
                        TrustRadius = Math.Max(3, LastJoint.TrustRadius),
                        LockGreenOffset = true,
                        Phase = "Ricentraggio " + i + "/" + rb
                    };
                    var wRec = Stopwatch.StartNew();
                    if (Log != null) Log("ADIO · " + recStep.Phase);
                    bool recMoved;
                    try {
                        recMoved = RunMultiScaleRecenter(tv, tx, opts, state, initialNative, context,
                            limit - reserve, stage, stages, history, recStep, sched);
                    } finally { recStep.Seconds = wRec.Elapsed.TotalSeconds; }
                    if (!recMoved || LastJoint.Unreliable) break;
                }
            }

            // Phase 3: Full 6-level checkpoint, conditional local refresh, and +-1 Vernier polish
            var finalStep = new Wb22Step {
                RbLimit = rb, RbIndex = 0, FinalRgb = true,
                TrustRadius = 1, LockGreenOffset = false,
                Phase = "Rifinitura 6 livelli ±1"
            };
            var watch3 = Stopwatch.StartNew();
            if (Log != null) Log("ADIO · " + finalStep.Phase);
            try {
                RunMultiScalePolish(tv, tx, opts, state, initialNative, context, limit,
                    stage, stages, history, finalStep, sched, initial6Scan);
            } finally { finalStep.Seconds = watch3.Elapsed.TotalSeconds; }
        }
    }
}
