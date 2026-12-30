// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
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
        internal V[][] FittedSlopes, MinusSlopes, PlusSlopes;
        internal bool[] PositiveVerified;
        internal int[] PositiveCeiling;
        public string[] Controls;
        public DisplayResponse Profile;
        public bool Reused, Selected, Unreliable, AtTarget, DirectSelection;
        public int TrustRadius;
        public string StopReason = "Interrotta";
        public int CandidateLimit, Updates;
        public AdioIterations Limits;
        public List<JointRun> Earlier;
        public string Reason = "Interrotta";
        public int Evaluated, MappingTrials, DecisionReads;
        public double InitialScore, InitialDe, InitialUv;
        public ResponseScan Baseline;
        public List<JointTrial> Probes = new List<JointTrial>();
        public string Winner;
        public List<JointTrial> Trials = new List<JointTrial>();
        public int[] SelectedDelta;
    }

    // One local, discrete search. Supports both exact small-box enumeration and
    // multi-scale trust-region Gauss-Newton with directional slopes.
    internal sealed class JointWb2 {
        internal const int MaxPositiveGainAllowance = 6;

        readonly Setup setup;
        readonly Wb2Schedule sched;
        readonly AdioGuards guards;
        readonly ResponseAxis[] axes;
        readonly int[] levels;
        readonly V[] targets, origin;
        readonly V[][] slopes, minusSlopes, plusSlopes;
        readonly double[,] noise;
        readonly double margin;
        readonly int whiteIndex;
        readonly JointRun run;
        readonly CancellationToken stop;
        readonly HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
        readonly int[] actual, lo, hi, initialNative;
        readonly bool[] positiveVerified = new bool[3];
        readonly int[] positiveCeiling = { int.MaxValue, int.MaxValue, int.MaxValue };
        readonly long combinations;
        readonly Score initial;
        readonly double startingLoss;
        readonly bool restricted, multiScale, allowDirect, finalRgb;
        readonly Action<int?[]> applyWb2Batch;

        struct Score {
            public double Loss, De, Uv;
            public bool Allowed;
            public string Detail;
        }

        internal static bool Reliable(DisplayResponse m, int[] levels) {
            if (m == null || !m.Complete || m.Scans.Count < 2 ||
                !(m.MaxReturnUvMilli <= 1.5 && m.MaxReturnYPct <= 1.5)) return false;
            if (m.Validation.Count == 0) return true;
            if (m.Validation.Count != levels.Length) return false;
            return levels.All(l => m.Validation.Count(x => x.Level == l && x.ErrorUvMilli >= 0 &&
                x.ErrorUvMilli <= 1.5 && Math.Abs(x.ErrorYPct) <= 1.5) == 1);
        }

        static string Key(int[] d) {
            return string.Join(",", d);
        }

        public JointWb2(Setup cfg, AdioGuards limits, ResponseAxis[] controls, int[] grid,
            JointRun trace, CancellationToken token, ResponseScan previousBest = null,
            V[][] fitted = null, V[][] fittedMinus = null, V[][] fittedPlus = null,
            int[] initialState = null, bool allowDirectSelection = false,
            bool[] priorPositiveVerified = null, int[] priorPositiveCeiling = null,
            Action<int?[]> batchApply = null) {
            restricted = trace.Experimental != null && trace.Experimental.Restricted;
            finalRgb = trace.Experimental != null && trace.Experimental.FinalRgb;
            applyWb2Batch = batchApply;
            int trust = trace.Experimental != null ? trace.Experimental.TrustRadius : 0;
            multiScale = trust > 0;
            allowDirect = allowDirectSelection;
            setup = cfg; sched = Wb2Schedule.For(cfg); guards = limits; axes = controls; levels = grid; run = trace; stop = token;
            run.TrustRadius = trust;
            initialNative = initialState;
            for (int k = 0; k < 3; k++) {
                if (priorPositiveVerified != null && k < priorPositiveVerified.Length && priorPositiveVerified[k])
                    positiveVerified[k] = true;
                if (priorPositiveCeiling != null && k < priorPositiveCeiling.Length)
                    positiveCeiling[k] = Math.Min(positiveCeiling[k], priorPositiveCeiling[k]);
            }
            if (run.Profile != null && run.Profile.Jacobian != null) {
                var baseScan = run.Profile.Scans != null && run.Profile.Scans.Count > 0 ? run.Profile.Scans[0] : null;
                for (int k = 0; k < 3 && k < axes.Length; k++) {
                    int probedCenter = axes[k].Center;
                    if (baseScan != null && baseScan.State != null && baseScan.State.ContainsKey(axes[k].Id))
                        probedCenter = baseScan.State[axes[k].Id];
                    bool sawPosVerified = false, sawPosClipped = false;
                    foreach (var sl in run.Profile.Jacobian) {
                        if (sl.Control != axes[k].Id) continue;
                        sawPosVerified |= sl.PositiveVerified;
                        sawPosClipped |= sl.PositiveClipped;
                    }
                    if (sawPosClipped) {
                        positiveCeiling[k] = Math.Min(positiveCeiling[k], probedCenter);
                        int baseCap = initialNative != null && k < initialNative.Length ? Math.Max(0, initialNative[k]) : 0;
                        if (positiveCeiling[k] <= baseCap) positiveVerified[k] = false;
                    } else if (sawPosVerified) {
                        positiveVerified[k] = true;
                    }
                }
            }
            run.PositiveVerified = (bool[])positiveVerified.Clone();
            run.PositiveCeiling = (int[])positiveCeiling.Clone();
            whiteIndex = Array.IndexOf(levels, sched.HighAnchorLevel);
            if (whiteIndex < 0) whiteIndex = levels.Length - 1;
            actual = new int[axes.Length];
            lo = new int[axes.Length];
            hi = new int[axes.Length];
            targets = levels.Select(l => Patterns.Gray(cfg, l).Target).ToArray();
            origin = levels.Select(l => run.Baseline.At(l).Vector()).ToArray();
            slopes = levels.Select(l => new V[axes.Length]).ToArray();
            minusSlopes = levels.Select(l => new V[axes.Length]).ToArray();
            plusSlopes = levels.Select(l => new V[axes.Length]).ToArray();
            noise = new double[levels.Length, axes.Length];
            combinations = 1;

            for (int j = 0; j < axes.Length; j++) {
                bool anyResolved = false;
                bool anyCurved = false;
                int minStep = int.MaxValue;
                for (int i = 0; i < levels.Length; i++) {
                    var c = run.Profile.Jacobian.SingleOrDefault(x => x.Control == axes[j].Id && x.Level == levels[i]);
                    if (fitted != null) {
                        slopes[i][j] = fitted[i][j];
                        minusSlopes[i][j] = fittedMinus != null ? fittedMinus[i][j] : fitted[i][j];
                        plusSlopes[i][j] = fittedPlus != null ? fittedPlus[i][j] : fitted[i][j];
                        if (c != null) {
                            minStep = Math.Min(minStep, c.Step);
                            anyCurved |= c.Curved;
                            noise[i, j] = c.SigmaUvMilli * c.SigmaUvMilli;
                            anyResolved |= !c.Unresolved || slopes[i][j].Norm > 0;
                        } else {
                            anyResolved |= slopes[i][j].Norm > 0 || minusSlopes[i][j].Norm > 0 || plusSlopes[i][j].Norm > 0;
                        }
                    } else {
                        if (c == null) throw new InvalidOperationException("Colonna Jacobiana mancante per " + axes[j].Id);
                        if (!multiScale && axes[j].Radius > 0 && c.Step != axes[j].Radius)
                            throw new InvalidOperationException("Passo diverso dalla mappa.");
                        V sym = c.Unresolved ? new V() : new V(c.DX, c.DY, c.DZ);
                        slopes[i][j] = sym;
                        minusSlopes[i][j] = c.ForDelta(-1);
                        plusSlopes[i][j] = c.ForDelta(1);
                        minStep = Math.Min(minStep, c.Step);
                        anyCurved |= c.Curved;
                        anyResolved |= !c.Unresolved;
                        noise[i, j] = c.SigmaUvMilli * c.SigmaUvMilli;
                    }
                }
                if (multiScale) {
                    int box = (trace.Experimental != null && trace.Experimental.FinalRgb) ? 1 : trust;
                    if (anyCurved && box > 2) box = Math.Max(2, box / 2);
                    if (!anyResolved && fitted == null) {
                        lo[j] = 0; hi[j] = 0;
                    } else {
                        lo[j] = Math.Max(axes[j].Min - axes[j].Center, -box);
                        int maxHi = axes[j].Max - axes[j].Center;
                        if (setup.Hardware && initialNative != null && j < 3 && j < initialNative.Length) {
                            int baseCap = Math.Max(0, initialNative[j]);
                            int allowedTop = positiveVerified[j]
                                ? Math.Min(baseCap + MaxPositiveGainAllowance, positiveCeiling[j])
                                : baseCap;
                            if (allowedTop < axes[j].Center) allowedTop = axes[j].Center;
                            maxHi = Math.Min(maxHi, allowedTop - axes[j].Center);
                        }
                        hi[j] = Math.Min(maxHi, box);
                    }
                } else {
                    int sup = axes[j].Radius;
                    if (fitted != null && minStep < int.MaxValue) sup = Math.Min(sup, minStep);
                    if (anyCurved) sup = Math.Min(sup, 1);
                    lo[j] = -sup;
                    hi[j] = sup;
                }
                long span = (long)hi[j] - lo[j] + 1;
                combinations = combinations > 1000000 ? combinations : combinations * Math.Max(1L, span);
            }

            run.FittedSlopes = slopes;
            run.MinusSlopes = minusSlopes;
            run.PlusSlopes = plusSlopes;
            margin = Math.Max(0.05, 0.5 * Math.Sqrt(run.Baseline.Points.Average(p => p.SigmaUvMilli * p.SigmaUvMilli)));
            initial = Evaluate(origin, null);
            startingLoss = previousBest == null || previousBest.Points.Count < levels.Length
                ? initial.Loss
                : Math.Min(initial.Loss, Evaluate(levels.Select(l => previousBest.At(l).Vector()).ToArray(), null).Loss);
            run.InitialScore = initial.Loss; run.InitialDe = initial.De; run.InitialUv = initial.Uv;
        }

        // SigmaY and Y must refer to the same physical measurement, before W100 scaling.
        internal static double NoisePadPct(ResponsePoint point) {
            return Math.Max(0.08, 50 * point.SigmaY / point.Y);
        }

        bool IsPassiveGain(int[] delta, double dwW0Pct, ResponseScan scan = null) {
            if (initialNative == null || axes.Length < 3 || dwW0Pct > 1e-6) return false;
            bool anyReduced = false;
            for (int k = 0; k < 3 && k < initialNative.Length; k++) {
                int v;
                if (delta != null) v = axes[k].Center + delta[k];
                else if (scan != null && scan.State != null && scan.State.TryGetValue(axes[k].Id, out v)) { }
                else v = axes[k].Center;
                int cap = Math.Max(0, initialNative[k]);
                if (v > cap) {
                    bool nonBoostingWhite = plusSlopes[whiteIndex][k].Norm > 0 && plusSlopes[whiteIndex][k].Y <= 0.0;
                    bool allowedPos = v <= cap + MaxPositiveGainAllowance &&
                        v <= positiveCeiling[k] &&
                        (positiveVerified[k] || nonBoostingWhite);
                    if (!allowedPos) return false;
                }
                if (v < initialNative[k]) anyReduced = true;
            }
            return anyReduced;
        }

        bool IsDegenerateCommonModeGain(int[] delta, Score score) {
            if (!finalRgb || axes.Length < 3 || delta == null || delta.Length < 3) return false;
            if (delta[0] == 0 || delta[0] != delta[1] || delta[1] != delta[2]) return false;
            Score refScore;
            bool anyOther = false;
            for (int j = 3; j < delta.Length; j++) if (delta[j] != 0) { anyOther = true; break; }
            if (!anyOther) {
                refScore = initial;
            } else {
                var noCm = (int[])delta.Clone();
                noCm[0] = 0; noCm[1] = 0; noCm[2] = 0;
                var noCmPred = new V[levels.Length];
                for (int i = 0; i < levels.Length; i++) {
                    double unusedVar;
                    noCmPred[i] = PredictPoint(i, noCm, out unusedVar);
                }
                refScore = Evaluate(noCmPred, noCm);
                if (!refScore.Allowed) return false;
            }
            double deMin = Math.Max(0.10, margin);
            double uvMin = Math.Max(0.25, 2.0 * margin);
            return (refScore.De - score.De) < deMin || (refScore.Uv - score.Uv) < uvMin;
        }

        V PredictPoint(int levelIdx, int[] delta, out double stepVariance) {
            V p = origin[levelIdx];
            stepVariance = 0.0;
            for (int j = 0; j < axes.Length; j++) {
                int d = delta[j];
                if (d == 0) continue;
                V sl = d < 0 ? minusSlopes[levelIdx][j] : plusSlopes[levelIdx][j];
                p = p + sl * d;
                stepVariance += noise[levelIdx, j] * d * d;
            }
            return p;
        }

        // No independent verification samples enter the local objective.
        Score Evaluate(V[] values, int[] delta, ResponseScan scan = null) {
            var s = new Score { Allowed = true };
            if (setup.IsHlg) {
                double wh = values[whiteIndex].Y, startH = origin[whiteIndex].Y;
                if (!(wh > 5) || Math.Abs(wh / startH - 1) > 0.15) return new Score();
                double dwH = 100.0 * (wh / setup.EffectiveHlgWhite - 1.0);
                if (multiScale) {
                    bool passiveH = IsPassiveGain(delta, dwH, scan);
                    double minWH = passiveH ? -9.8 : -4.8;
                    if (dwH < minWH || dwH > 4.5) return new Score();
                }
                double gPost = setup.HlgAutoGamma ? Science.HlgSystemGamma(wh) : setup.EffectiveHlgGamma;
                double gStart = setup.HlgAutoGamma ? Science.HlgSystemGamma(startH) : setup.EffectiveHlgGamma;
                double lb = setup.EffectiveHlgBlack;
                double de2H = 0.0, uv2H = 0.0;
                for (int i = 0; i < levels.Length; i++) {
                    V v = values[i];
                    if (!Reading.ValidXYZ(v) || !(v.Y > 0) || v.Y >= setup.Ceiling) return new Score();
                    double sig = Patch.EffectiveSignal(setup, Patterns.GrayHlg(setup, levels[i]).Codes).Y;
                    double yTgtPost = Science.HlgEotf(sig, wh, lb, gPost);
                    double yTgtStart = Science.HlgEotf(sig, startH, lb, gStart);
                    V tgtPost = Science.D65 * yTgtPost;
                    double err = 100.0 * (v.Y / yTgtPost - 1.0);
                    double pre = 100.0 * (origin[i].Y / yTgtStart - 1.0);
                    double drift = 100.0 * ((v.Y / yTgtPost) / (origin[i].Y / yTgtStart) - 1.0);
                    bool pass = true;
                    if (levels[i] == sched.LowLevel || levels[i] == sched.MidHighLevel) {
                        bool high = levels[i] == sched.MidHighLevel;
                        double limit = high ? guards.MaxLocalY80DriftPct : guards.MaxLocalY30DriftPct;
                        double pad = scan == null ? 0 : NoisePadPct(scan.At(levels[i]));
                        pass = guards.EvaluateLocalPhotometry(err, drift, pre, limit, high, true, pad).StrictAcceptable;
                    } else if (levels[i] != sched.HighAnchorLevel) {
                        pass = Math.Abs(err) <= Math.Abs(pre) + 1.5;
                    }
                    if (!pass) {
                        if (!restricted || multiScale) s.Allowed = false;
                        if (scan != null) s.Detail = (s.Detail == null || (!restricted && !multiScale) ? "" : s.Detail + " · ") +
                            string.Format(CultureInfo.InvariantCulture,
                                "{0}% · errore Y {1:+0.00;-0.00;0}% → {2:+0.00;-0.00;0}% · deriva {3:+0.00;-0.00;0}%",
                                levels[i], pre, err, drift);
                    }
                    double de = Science.ITP(v, tgtPost);
                    double uv = 1000.0 * (Science.UV(v) - Science.UV(tgtPost)).Norm;
                    double uvWeight = (multiScale && levels[i] <= 20) ? 0.12 : 0.25;
                    de2H += de * de;
                    uv2H += (uvWeight / 0.25) * uv * uv;
                }
                s.De = Math.Sqrt(de2H / levels.Length);
                s.Uv = Math.Sqrt(uv2H / levels.Length);
                double whiteRegH = multiScale ? (0.020 * Math.Abs(dwH) + 0.035 * Math.Max(0.0, dwH)) : 0.0;
                s.Loss = Math.Sqrt((de2H / (1.3 * 1.3) + 0.25 * uv2H) / levels.Length) + whiteRegH;
                return s;
            }
            if (setup.IsHdr10) {
                double wP = values[whiteIndex].Y, startP = origin[whiteIndex].Y, tAnchor = targets[whiteIndex].Y;
                if (!(wP > 5) || Math.Abs(wP / startP - 1) > 0.15) return new Score();
                double dwP = 100.0 * (wP / startP - 1.0);
                if (multiScale) {
                    bool passiveP = IsPassiveGain(delta, dwP, scan);
                    double minWP = passiveP ? -9.8 : -4.8;
                    if (dwP < minWP || dwP > 4.5) return new Score();
                }
                double deC2 = 0.0, deIShape2 = 0.0, uv2P = 0.0;
                for (int i = 0; i < levels.Length; i++) {
                    V v = values[i];
                    if (!Reading.ValidXYZ(v) || !(v.Y > 0) || v.Y >= setup.Ceiling) return new Score();
                    V vShape = v * (tAnchor / wP);
                    V bShape = origin[i] * (tAnchor / startP);
                    double err = 100.0 * (vShape.Y / targets[i].Y - 1.0);
                    double pre = 100.0 * (bShape.Y / targets[i].Y - 1.0);
                    double drift = 100.0 * (vShape.Y / bShape.Y - 1.0);
                    bool pass = true;
                    if (levels[i] == sched.LowLevel || levels[i] == sched.MidHighLevel) {
                        bool high = levels[i] == sched.MidHighLevel;
                        double limit = high ? guards.MaxLocalY80DriftPct : guards.MaxLocalY30DriftPct;
                        double pad = scan == null ? 0 : NoisePadPct(scan.At(levels[i]));
                        pass = guards.EvaluateLocalPhotometry(err, drift, pre, limit, high, true, pad).StrictAcceptable;
                    } else if (levels[i] != sched.HighAnchorLevel) {
                        pass = Math.Abs(err) <= Math.Abs(pre) + 1.5;
                    }
                    if (!pass) {
                        if (!restricted || multiScale) s.Allowed = false;
                        if (scan != null) s.Detail = (s.Detail == null || (!restricted && !multiScale) ? "" : s.Detail + " · ") +
                            string.Format(CultureInfo.InvariantCulture,
                                "{0} nit · errore Y {1:+0.00;-0.00;0}% → {2:+0.00;-0.00;0}% · deriva {3:+0.00;-0.00;0}%",
                                levels[i], pre, err, drift);
                    }
                    double deI, deC, deIShape, unusedC;
                    Science.ItpComponents(v, targets[i], out deI, out deC);
                    Science.ItpComponents(vShape, targets[i], out deIShape, out unusedC);
                    double uv = 1000.0 * (Science.UV(v) - Science.UV(targets[i])).Norm;
                    double uvWeight = (multiScale && levels[i] < sched.LowLevel) ? 0.12 : 0.25;
                    deC2 += deC * deC;
                    deIShape2 += deIShape * deIShape;
                    uv2P += (uvWeight / 0.25) * uv * uv;
                }
                s.De = Math.Sqrt(deC2 / levels.Length);
                s.Uv = Math.Sqrt(uv2P / levels.Length);
                double rmsDiShape = Math.Sqrt(deIShape2 / levels.Length);
                double effDe = Math.Sqrt(s.De * s.De + 0.25 * rmsDiShape * rmsDiShape);
                double absAnchorErrPct = Math.Abs(100.0 * (wP / tAnchor - 1.0));
                double lumPen = multiScale ? (0.04 * absAnchorErrPct + 0.08 * Math.Max(0.0, -dwP) + 0.12 * Math.Max(0.0, dwP)) : 0.0;
                s.Loss = Math.Sqrt((effDe * effDe / (1.25 * 1.25)) + (0.25 * uv2P) / levels.Length) + lumPen;
                return s;
            }
            double de2 = 0, uv2 = 0;
            double w = values[whiteIndex].Y, start = origin[whiteIndex].Y;
            if (!(w > 5) || Math.Abs(w / start - 1) > 0.15) return new Score();
            double dwW0Pct = 100.0 * (w / setup.EffectiveWhite - 1.0);
            if (multiScale) {
                bool passive = IsPassiveGain(delta, dwW0Pct, scan);
                double minW = passive ? -9.8 : -4.8;
                if (dwW0Pct < minW || dwW0Pct > 4.5) return new Score();
            }
            for (int i = 0; i < levels.Length; i++) {
                V v = values[i];
                if (!Reading.ValidXYZ(v) || !(v.Y > 0) || v.Y >= setup.Ceiling) return new Score();
                V baseline = origin[i];
                v = v * (setup.EffectiveWhite / w);
                baseline = baseline * (setup.EffectiveWhite / start);
                double err = 100 * (v.Y / targets[i].Y - 1);
                double pre = 100 * (baseline.Y / targets[i].Y - 1);
                double drift = 100 * (v.Y / baseline.Y - 1);
                bool pass = true;
                if (levels[i] == 30 || levels[i] == 80) {
                    bool high = levels[i] == 80;
                    double limit = high ? guards.MaxLocalY80DriftPct : guards.MaxLocalY30DriftPct;
                    double pad = scan == null ? 0 : NoisePadPct(scan.At(levels[i]));
                    pass = guards.EvaluateLocalPhotometry(err, drift, pre, limit, high, true, pad).StrictAcceptable;
                } else if (levels[i] != 100) {
                    pass = Math.Abs(err) <= Math.Abs(pre) + 1.25;
                }
                if (!pass) {
                    if (!restricted || multiScale) s.Allowed = false;
                    if (scan != null) s.Detail = (s.Detail == null || (!restricted && !multiScale) ? "" : s.Detail + " · ") +
                        string.Format(CultureInfo.InvariantCulture,
                            "{0}% · errore Y {1:+0.00;-0.00;0}% → {2:+0.00;-0.00;0}% · deriva {3:+0.00;-0.00;0}%",
                            levels[i], pre, err, drift);
                }
                double de = setup.Delta(v, targets[i]);
                double uv = 1000 * (Science.UV(v) - Science.UV(targets[i])).Norm;
                double uvWeight = (multiScale && levels[i] <= 20) ? 0.12 : 0.25;
                de2 += de * de;
                uv2 += (uvWeight / 0.25) * uv * uv;
            }
            s.De = Math.Sqrt(de2 / levels.Length);
            s.Uv = Math.Sqrt(uv2 / levels.Length);
            double whiteReg = multiScale ? (0.020 * Math.Abs(dwW0Pct) + 0.035 * Math.Max(0.0, dwW0Pct)) : 0.0;
            s.Loss = Math.Sqrt((de2 + 0.25 * uv2) / levels.Length) + whiteReg;
            return s;
        }

        double CandidateCost(Score score, int[] delta, double variance, int changed) {
            double reg = 0.20 * Math.Sqrt(variance / levels.Length) + 0.01 * changed;
            if (multiScale && initialNative != null) {
                int posGain = 0, l1 = 0;
                for (int j = 0; j < axes.Length; j++) {
                    int tot = axes[j].Center + delta[j];
                    l1 += Math.Abs(tot - initialNative[j]);
                    if (j < 3) {
                        int cap = Math.Max(0, initialNative[j]);
                        if (tot > cap) {
                            bool nonBoostingWhite = plusSlopes[whiteIndex][j].Norm > 0 && plusSlopes[whiteIndex][j].Y <= 0.0;
                            if (!nonBoostingWhite) posGain += (tot - cap);
                        }
                    }
                }
                reg += 0.012 * posGain + 0.0012 * l1;
            }
            return score.Loss + reg;
        }

        void ConsiderCandidate(int[] delta, V[] pred, Score score, double cost, double best,
            ref double rank, ref JointTrial winner) {
            if (restricted && cost < best - margin && run.Experimental != null) {
                var top = run.Experimental.Shortlist;
                string k = Key(delta);
                if (!top.Any(t => Key(t.Delta) == k)) {
                    int pos = top.FindIndex(t => t.RankedCost > cost);
                    if (pos < 0) pos = top.Count;
                    if (pos < 3) {
                        top.Insert(pos, new JointTrial { Source = "Modello", Delta = (int[])delta.Clone(),
                            PredictedDe = score.De, PredictedUv = score.Uv, PredictedScore = score.Loss, RankedCost = cost });
                        if (top.Count > 3) top.RemoveAt(3);
                    }
                }
            }
            if (!(cost < rank)) return;
            rank = cost;
            winner = new JointTrial { Source = "Modello", Delta = (int[])delta.Clone(), PredictedScore = score.Loss,
                RankedCost = cost, PredictedDe = score.De, PredictedUv = score.Uv };
            for (int i = 0; i < levels.Length; i++)
                winner.Predictions.Add(new PredictionCheck { Level = levels[i], X = pred[i].X, Y = pred[i].Y, Z = pred[i].Z });
        }

        static double[] SolveLinear6(double[,] A, double[] b, int n) {
            var M = new double[n, n + 1];
            for (int i = 0; i < n; i++) {
                for (int j = 0; j < n; j++) M[i, j] = A[i, j];
                M[i, n] = b[i];
            }
            for (int i = 0; i < n; i++) {
                int piv = i;
                for (int r = i + 1; r < n; r++)
                    if (Math.Abs(M[r, i]) > Math.Abs(M[piv, i])) piv = r;
                if (Math.Abs(M[piv, i]) < 1e-12) continue;
                if (piv != i) {
                    for (int c = i; c <= n; c++) {
                        double tmp = M[i, c]; M[i, c] = M[piv, c]; M[piv, c] = tmp;
                    }
                }
                for (int r = i + 1; r < n; r++) {
                    double f = M[r, i] / M[i, i];
                    for (int c = i; c <= n; c++) M[r, c] -= f * M[i, c];
                }
            }
            var x = new double[n];
            for (int i = n - 1; i >= 0; i--) {
                if (Math.Abs(M[i, i]) < 1e-12) { x[i] = 0.0; continue; }
                double s = M[i, n];
                for (int c = i + 1; c < n; c++) s -= M[i, c] * x[c];
                x[i] = s / M[i, i];
            }
            return x;
        }

        List<int[]> BuildTrustRegionSeeds() {
            int n = axes.Length;
            var seeds = new List<int[]> { new int[n] };
            var seen = new HashSet<string>(StringComparer.Ordinal) { Key(new int[n]) };
            Action<int[]> addSeed = s => {
                var cl = new int[n];
                for (int j = 0; j < n; j++) cl[j] = (int)Science.Clamp(s[j], lo[j], hi[j]);
                if (seen.Add(Key(cl))) seeds.Add(cl);
            };

            double wRatio = setup.IsHdr10
                ? (origin[whiteIndex].Y / targets[whiteIndex].Y)
                : (origin[whiteIndex].Y / setup.EffectiveWhite);
            var scaleList = new List<double> { 1.00, 0.98, 0.96, 0.94, 0.92, 0.905 };
            if (setup.IsHdr10 && wRatio > 1.02) scaleList.Insert(0, 1.0 / wRatio);
            foreach (double cScale in scaleList) {
                foreach (double damp in new[] { 0.015, 0.20 }) {
                    var ATA = new double[n, n];
                    var ATb = new double[n];
                    for (int j = 0; j < n; j++) ATA[j, j] = damp;
                    for (int i = 0; i < levels.Length; i++) {
                        V tgt;
                        if (setup.IsHlg) {
                            double wSeed = origin[whiteIndex].Y * cScale;
                            double gSeed = setup.HlgAutoGamma ? Science.HlgSystemGamma(wSeed) : setup.EffectiveHlgGamma;
                            double sigSeed = Patch.EffectiveSignal(setup, Patterns.GrayHlg(setup, levels[i]).Codes).Y;
                            tgt = Science.D65 * Science.HlgEotf(sigSeed, wSeed, setup.EffectiveHlgBlack, gSeed);
                        } else {
                            tgt = targets[i] * (wRatio * cScale);
                        }
                        double ws = (levels[i] == sched.HighAnchorLevel ? 1.5 : 1.0) / Math.Max(0.5, tgt.Y);
                        double[] diff = { (tgt.X - origin[i].X) * ws, (tgt.Y - origin[i].Y) * ws, (tgt.Z - origin[i].Z) * ws };
                        for (int c = 0; c < 3; c++) {
                            for (int j = 0; j < n; j++) {
                                V sj = hi[j] <= 0 ? minusSlopes[i][j]
                                     : lo[j] >= 0 ? plusSlopes[i][j]
                                     : (minusSlopes[i][j] + plusSlopes[i][j]) * 0.5;
                                double aij = (c == 0 ? sj.X : c == 1 ? sj.Y : sj.Z) * ws;
                                ATb[j] += aij * diff[c];
                                for (int k = 0; k < n; k++) {
                                    V sk = hi[k] <= 0 ? minusSlopes[i][k]
                                         : lo[k] >= 0 ? plusSlopes[i][k]
                                         : (minusSlopes[i][k] + plusSlopes[i][k]) * 0.5;
                                    double aik = (c == 0 ? sk.X : c == 1 ? sk.Y : sk.Z) * ws;
                                    ATA[j, k] += aij * aik;
                                }
                            }
                        }
                    }
                    var sol = SolveLinear6(ATA, ATb, n);
                    var raw = sol.Select(v => (int)Math.Round(Science.Clamp(v, -50, 50))).ToArray();
                    addSeed(raw);
                    if (initialNative != null && n >= 3) {
                        var passive = (int[])raw.Clone();
                        int maxExcess = 0;
                        for (int k = 0; k < 3; k++)
                            maxExcess = Math.Max(maxExcess, axes[k].Center + passive[k] - Math.Max(0, initialNative[k]));
                        if (maxExcess > 0) {
                            for (int k = 0; k < 3; k++) passive[k] -= maxExcess;
                            addSeed(passive);
                        }
                        var zeroClamped = (int[])raw.Clone();
                        for (int k = 0; k < 3; k++) {
                            int cap = Math.Max(0, initialNative[k]) - axes[k].Center;
                            if (zeroClamped[k] > cap) zeroClamped[k] = cap;
                        }
                        addSeed(zeroClamped);
                    }
                }
            }
            for (int j = 0; j < n; j++) {
                if (lo[j] < 0) { var s = new int[n]; s[j] = Math.Max(lo[j], -2); addSeed(s); }
                if (hi[j] > 0) { var s = new int[n]; s[j] = Math.Min(hi[j], 2); addSeed(s); }
            }
            return seeds;
        }

        JointTrial SearchTrustRegion(double best) {
            int n = axes.Length;
            var pred = new V[levels.Length];
            var evalCache = new Dictionary<string, Tuple<Score, double, V[]>>(StringComparer.Ordinal);
            double rank = best - margin;
            JointTrial result = null;

            Func<int[], double> evalPoint = d => {
                if (restricted && run.Experimental != null && !run.Experimental.Allows(d)) return 1e9;
                int changed = 0;
                for (int j = 0; j < n; j++) {
                    if (d[j] < lo[j] || d[j] > hi[j]) return 1e9;
                    if (d[j] != 0) changed++;
                }
                if (changed <= 0) return 1e9;
                string key = Key(d);
                Tuple<Score, double, V[]> cached;
                if (!evalCache.TryGetValue(key, out cached)) {
                    run.Evaluated++;
                    double variance = 0.0;
                    var pArr = new V[levels.Length];
                    for (int i = 0; i < levels.Length; i++) {
                        double sv;
                        pArr[i] = PredictPoint(i, d, out sv);
                        variance += sv;
                    }
                    var sc = Evaluate(pArr, d);
                    double c = (!sc.Allowed || !(sc.De < initial.De && sc.Uv < initial.Uv) || IsDegenerateCommonModeGain(d, sc))
                        ? 1e9
                        : CandidateCost(sc, d, variance, changed);
                    cached = Tuple.Create(sc, c, pArr);
                    evalCache[key] = cached;
                }
                if (cached.Item2 < 1e8 && !visited.Contains(key)) {
                    ConsiderCandidate(d, cached.Item3, cached.Item1, cached.Item2, best, ref rank, ref result);
                }
                return cached.Item2;
            };

            var seeds = BuildTrustRegionSeeds();
            int[] steps1D = { -4, -2, -1, 1, 2, 4 };
            int[] steps2D = { -2, -1, 1, 2 };

            foreach (var seed in seeds) {
                stop.ThrowIfCancellationRequested();
                var cur = (int[])seed.Clone();
                double curCost = cur.All(v => v == 0) ? initial.Loss : evalPoint(cur);
                for (int iter = 0; iter < 8; iter++) {
                    bool moved = false;
                    int[] bestNext = null;
                    double bestNextCost = curCost;
                    for (int j = 0; j < n; j++) {
                        foreach (int st in steps1D) {
                            int nv = cur[j] + st;
                            if (nv < lo[j] || nv > hi[j]) continue;
                            var cand = (int[])cur.Clone();
                            cand[j] = nv;
                            double cc = evalPoint(cand);
                            if (cc + 1e-6 < bestNextCost) {
                                bestNextCost = cc;
                                bestNext = cand;
                                moved = true;
                            }
                        }
                    }
                    for (int j = 0; j < n; j++) {
                        for (int k = j + 1; k < n; k++) {
                            foreach (int sj in steps2D) {
                                int vj = cur[j] + sj;
                                if (vj < lo[j] || vj > hi[j]) continue;
                                foreach (int sk in steps2D) {
                                    int vk = cur[k] + sk;
                                    if (vk < lo[k] || vk > hi[k]) continue;
                                    var cand = (int[])cur.Clone();
                                    cand[j] = vj; cand[k] = vk;
                                    double cc = evalPoint(cand);
                                    if (cc + 1e-6 < bestNextCost) {
                                        bestNextCost = cc;
                                        bestNext = cand;
                                        moved = true;
                                    }
                                }
                            }
                        }
                    }
                    if (!moved) break;
                    cur = bestNext;
                    curCost = bestNextCost;
                }
            }
            if (result != null) visited.Add(Key(result.Delta));
            return result;
        }

        // Exact mixed-radix enumeration for local boxes (<= 15,625 points), switching
        // automatically to Gauss-Newton + discrete lattice polish on wide trust regions.
        JointTrial Next(double best) {
            if (combinations > 20000) return SearchTrustRegion(best);

            var delta = new int[axes.Length];
            var pred = new V[levels.Length];
            JointTrial result = null;
            double rank = best - margin;
            int total = (int)combinations;
            for (int code = 0; code < total; code++) {
                if ((code & 255) == 0) stop.ThrowIfCancellationRequested();
                int value = code, changed = 0;
                for (int j = 0; j < axes.Length; j++) {
                    int span = hi[j] - lo[j] + 1;
                    if (span <= 1) { delta[j] = lo[j]; }
                    else { delta[j] = (value % span) + lo[j]; value /= span; }
                    if (delta[j] != 0) changed++;
                }
                if (changed <= 0 || (restricted && run.Experimental != null && !run.Experimental.Allows(delta))) continue;
                string key = Key(delta);
                if (visited.Contains(key)) continue;
                run.Evaluated++;
                double variance = 0;
                for (int i = 0; i < levels.Length; i++) {
                    double sv;
                    pred[i] = PredictPoint(i, delta, out sv);
                    variance += sv;
                }
                var score = Evaluate(pred, delta);
                if (!score.Allowed || !(score.De < initial.De && score.Uv < initial.Uv) || IsDegenerateCommonModeGain(delta, score)) continue;
                double cost = CandidateCost(score, delta, variance, changed);
                ConsiderCandidate(delta, pred, score, cost, best, ref rank, ref result);
            }
            if (result != null) visited.Add(Key(result.Delta));
            return result;
        }

        void Apply(int[] d) {
            if (applyWb2Batch != null && axes.Length == 6) {
                var targets6 = new int?[6];
                bool any = false;
                for (int j = 0; j < 6; j++) {
                    stop.ThrowIfCancellationRequested();
                    if (actual[j] == d[j]) continue;
                    targets6[j] = axes[j].Center + d[j];
                    any = true;
                }
                if (!any) return;
                applyWb2Batch(targets6);
                for (int j = 0; j < 6; j++) actual[j] = d[j];
                return;
            }
            for (int j = 0; j < axes.Length; j++) {
                stop.ThrowIfCancellationRequested();
                if (actual[j] == d[j]) continue;
                axes[j].Set(axes[j].Center + d[j]);
                actual[j] = d[j];
            }
        }

        // Damped secant correction on the measured direction, including directional slopes.
        // The fit remains local to this run. An outlier never updates the model.
        bool Observe(JointTrial trial, double best, bool update, bool confirming = false) {
            var scan = trial.Measurement;
            stop.ThrowIfCancellationRequested();
            var measured = levels.Select(l => scan.At(l).Vector()).ToArray();
            var score = Evaluate(measured, trial.Delta, scan);
            trial.GuardDetail = score.Detail;
            trial.MeasuredScore = score.Loss; trial.MeasuredDe = score.De; trial.MeasuredUv = score.Uv;
            trial.White = scan.At(levels[whiteIndex]).Y;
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
            double tol = multiScale && run.TrustRadius > 3 ? 2.8 : 2.0;
            if (!(trial.MaxErrorUv <= tol && trial.MaxErrorYPct <= tol)) {
                trial.PredictionFailed = true;
                if (confirming) { trial.Outcome = "Misura non ripetibile"; return false; }
                run.Unreliable = true;
                update = false;
            }
            if (update && !trial.Empirical) {
                int norm2 = trial.Delta.Sum(v => v * v);
                for (int i = 0; i < levels.Length; i++) {
                    AdaptiveSearch.Update(slopes[i], trial.Delta, residual[i]);
                    if (norm2 > 0) {
                        for (int j = 0; j < trial.Delta.Length; j++) {
                            if (trial.Delta[j] == 0) continue;
                            V corr = residual[i] * (0.5 * trial.Delta[j] / norm2);
                            if (trial.Delta[j] < 0) minusSlopes[i][j] = minusSlopes[i][j] + corr;
                            else plusSlopes[i][j] = plusSlopes[i][j] + corr;
                        }
                    }
                }
                run.Updates++;
            }
            double minGain = Math.Max(margin, 0.5 * Math.Sqrt(scan.Points.Average(p => p.SigmaUvMilli * p.SigmaUvMilli)));
            if (!score.Allowed) trial.Outcome = "Vincolo fotometrico · " + trial.GuardDetail;
            else if (!(score.De < initial.De && score.Uv < initial.Uv && score.Loss + minGain < best))
                trial.Outcome = "Guadagno insufficiente";
            else { trial.Outcome = "Miglioramento misurato"; return true; }
            return false;
        }

        internal bool AtTarget(ResponseScan scan) {
            var s = Evaluate(levels.Select(l => scan.At(l).Vector()).ToArray(), null, scan);
            if (!s.Allowed || s.De > sched.DeAtTargetLimit) return false;
            for (int i = 0; i < levels.Length; i++) {
                V v = scan.At(levels[i]).Vector();
                V tgt = targets[i];
                if (setup.IsHlg) {
                    double wh = scan.At(sched.HighAnchorLevel).Y;
                    double gPost = setup.HlgAutoGamma ? Science.HlgSystemGamma(wh) : setup.EffectiveHlgGamma;
                    double sig = Patch.EffectiveSignal(setup, Patterns.GrayHlg(setup, levels[i]).Codes).Y;
                    tgt = Science.D65 * Science.HlgEotf(sig, wh, setup.EffectiveHlgBlack, gPost);
                }
                double tolerance = levels[i] <= sched.LowLevel ? guards.TargetUv30Milli : guards.TargetUv80Milli;
                if (1000 * (Science.UV(v) - Science.UV(tgt)).Norm > tolerance) return false;
            }
            return true;
        }

        internal void Exclude(int[] native) {
            if (native != null && native.Length == axes.Length)
                visited.Add(Key(native.Select((v, i) => v - axes[i].Center).ToArray()));
        }

        JointTrial BestProbe() {
            JointTrial best = null;
            if (run.Reused) return null;
            foreach (var scan in run.Profile.Scans) {
                if (scan.Points.Count < levels.Length || !levels.All(l => scan.Points.Any(p => p.Level == l))) continue;
                var d = axes.Select(a => scan.State[a.Id] - a.Center).ToArray();
                if (d.All(v => v == 0)) continue;
                visited.Add(Key(d));
                bool inBounds = true;
                for (int j = 0; j < axes.Length; j++) {
                    if (d[j] < lo[j] || d[j] > hi[j]) { inBounds = false; break; }
                }
                if (!inBounds) continue;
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
            JointTrial lastMeasured = null;
            for (int n = 1; n <= limit; n++) {
                if (best != null && AtTarget(best.Measurement)) { run.StopReason = AdaptiveSearch.Target; break; }
                double threshold = best == null ? startingLoss : best.MeasuredScore;
                var trial = run.Unreliable ? null : Next(threshold);
                if (trial == null) {
                    if (restricted) { run.StopReason = AdaptiveSearch.Exhausted; break; }
                    if (best != null && !run.Unreliable && best.Delta.Where((v, k) => (v == hi[k] && hi[k] > 0) || (v == lo[k] && lo[k] < 0)).Any()) {
                        run.StopReason = "Bordo della mappa"; break;
                    }
                    int[] d = AdaptiveSearch.Neighbor(best == null ? new int[axes.Length] : best.Delta,
                        lo, hi, x => visited.Contains(Key(x)));
                    if (d == null) { run.StopReason = AdaptiveSearch.Exhausted; break; }
                    visited.Add(Key(d));
                    trial = new JointTrial { Delta = d, Source = "Vicinato", Empirical = true };
                }
                run.Trials.Add(trial);
                Apply(trial.Delta);
                trial.Measurement = read((trial.Empirical ? "Prova empirica " : "Prova congiunta ") + n);
                lastMeasured = trial;
                if (Observe(trial, threshold, !restricted || multiScale)) {
                    best = trial;
                    misses = 0;
                    if (AtTarget(trial.Measurement)) { run.StopReason = AdaptiveSearch.Target; break; }
                } else if (restricted && !multiScale) {
                    run.StopReason = trial.Outcome;
                    break;
                } else if (trial.PredictionFailed) {
                    misses = 0;
                    run.StopReason = AdaptiveSearch.Model;
                    if (multiScale && restricted) break;
                } else if (++misses >= AdaptiveSearch.MaxMisses) {
                    run.StopReason = AdaptiveSearch.Stalled;
                    break;
                }
            }
            if (best != null) {
                // Model-consistent DirectSelection: when the winner is the currently applied
                // live trial and matched the independent model prediction within <= 1.2 m-u'v'
                // and <= 1.2% Y, skip a duplicate local re-read (Stage 5 remains strict & blind).
                if (allowDirect && ReferenceEquals(best, lastMeasured) && !best.Empirical &&
                    !best.PredictionFailed && best.Predictions.Count == levels.Length &&
                    best.MaxErrorUv <= 1.2 && best.MaxErrorYPct <= 1.2 && actual.SequenceEqual(best.Delta)) {
                    run.DirectSelection = true;
                    run.Winner = best.Source;
                    run.SelectedDelta = (int[])best.Delta.Clone();
                    run.AtTarget = AtTarget(best.Measurement);
                    if (run.AtTarget) run.StopReason = AdaptiveSearch.Target;
                    run.Reason = "Selezione diretta (concordanza modello-misura) · " + run.StopReason;
                    return run.Selected = true;
                }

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
