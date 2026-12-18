// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace D65Cal {
    // Offline adversarial display simulators and paired A/B/C benchmark:
    //   A: Classic (Engine OptimizeControl)
    //   B: GuidedSecant1D (honest lightweight 1D secant competitor under identical guards)
    //   C: ADIO v1.2 (Adaptive Discrete Inverse Optimizer)
    // Compiled ONLY into Test.exe (never bloats production D65Cal.exe).
    static class AdioBenchmark {
        public enum ModelKind {
            Q90tEmpiricalSolvable = 0,
            Q90tEmpiricalLimitId56 = 1,
            IllConditionedCrossTalk = 2,
            SaturatedClipping = 3,
            NoisyDriftingOutlier = 4
        }

        sealed class AdversarialTv : IControls, IMeter {
            readonly Setup c;
            readonly ModelKind kind;
            readonly int[] vals = new int[26];
            readonly int[] minB = new int[26];
            readonly int[] maxB = new int[26];
            readonly Random rng;
            int totalReads;
            int candidate80Reads;
            public bool InjectOutlierSpike;

            public string Context { get; set; }
            public bool IsRealHardware { get { return false; } }

            public AdversarialTv(Setup setup, ModelKind modelKind, int seed) {
                c = setup;
                kind = modelKind;
                Context = setup.Context;
                rng = new Random(seed);
                for (int i = 0; i < 26; i++) {
                    minB[i] = i == 6 ? -3 : i == 7 ? -5 : (i < 6 ? -50 : -12);
                    maxB[i] = i == 6 ? 3 : i == 7 ? 5 : (i < 6 ? 50 : 12);
                }
                if (kind == ModelKind.SaturatedClipping) {
                    // Asymmetric tight hardware ceiling on R-Gain (+10) with R starting at +9!
                    minB[0] = -20; maxB[0] = 10; vals[0] = 9;
                    minB[1] = -20; maxB[1] = 20; vals[1] = 0;
                    minB[2] = -20; maxB[2] = 20; vals[2] = 0;
                    for (int i = 3; i < 6; i++) { minB[i] = -20; maxB[i] = 20; vals[i] = 0; }
                }
                if (kind == ModelKind.NoisyDriftingOutlier) {
                    InjectOutlierSpike = true;
                }
            }

            public int MinBound(int i) { return minB[i]; }
            public int MaxBound(int i) { return maxB[i]; }
            public int Bound(int i) { return Math.Max(Math.Abs(minB[i]), Math.Abs(maxB[i])); }
            public int[] Snapshot() { return (int[])vals.Clone(); }

            public void Change(int index, int value) {
                if (value < minB[index] || value > maxB[index]) throw new ArgumentOutOfRangeException("value");
                vals[index] = value;
            }

            public void SetJournalPath(string path) { }
            public void PrepareForCalibration(CalibrationOptions opts, string journalPath, Action<string> log) { }
            public void PrepareStage(bool enableWb20, bool enableCms, Action<string> log) { }

            public void RestoreState(int[] targetValues, Action<string> log) {
                for (int i = 0; i < vals.Length; i++) vals[i] = targetValues[i];
            }

            double PanelDecode(double s) {
                s = Science.Clamp(s, 0.0, 1.0);
                double g = c.EffectiveGamma;
                return g == 0.0 ? Science.BT1886(s, c.White, c.Black) : c.White * Math.Pow(s, g);
            }

            double GaussNoise() {
                // Box-Muller deterministic Gaussian
                double u1 = Math.Max(1e-12, rng.NextDouble());
                double u2 = rng.NextDouble();
                return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            }

            // Computes (dU_milli, dV_milli, dY_pct) at gray signal s in [0..1]
            void EvalGrayShift(double s, out double duM, out double dvM, out double dyPct) {
                double rG = vals[0], gG = vals[1], bG = vals[2];
                double rO = vals[3], gO = vals[4], bO = vals[5];

                // Smooth physical blending between High (Gain) and Low (Offset) across IRE
                double wHi = Math.Pow(Math.Max(0.0, s), 0.85) / Math.Pow(0.80, 0.85);       // = 1.0 at 80%, 1.21 at 100%, 0.43 at 30%
                double wLo = Math.Pow(Math.Max(0.0, 1.0 - s), 1.45) / Math.Pow(0.70, 1.45); // = 1.0 at 30%, 0.16 at 80%, 0.0 at 100%

                if (kind == ModelKind.Q90tEmpiricalSolvable || kind == ModelKind.Q90tEmpiricalLimitId56) {
                    // Exact empirical Q90T Jacobian measured 2026-12-18 at 80% IRE (Y = 71.08 nit):
                    //   R-Gain: (+0.495939, -0.014747, -0.6514% Y)
                    //   G-Gain: (-0.549022, +0.649958, +0.7909% Y)
                    //   B-Gain: (-0.044168, -0.843516, +0.0670% Y) + observed piecewise nonlinearity below -10
                    double bEff = bG >= -10.0 ? bG : (-10.0 + (bG + 10.0) * 1.22);
                    double hiU = 0.495939 * rG - 0.549022 * gG - 0.044168 * bEff;
                    double hiV = -0.014747 * rG + 0.649958 * gG - 0.843516 * bEff;
                    double hiY = -0.65138 * rG + 0.79087 * gG + 0.06700 * bEff;

                    double loU = 0.42 * rO - 0.46 * gO - 0.05 * bO;
                    double loV = -0.02 * rO + 0.55 * gO - 0.74 * bO;
                    double loY = -0.35 * rO + 0.50 * gO + 0.04 * bO;

                    if (kind == ModelKind.Q90tEmpiricalSolvable) {
                        // Solvable Q90T state: slightly positive R tint & low B at 80% (R moves negative/slight G compensation;
                        // initial Y slightly -0.4% so negative R-Gain brings Y cleanly toward 0.0%!)
                        double baseHiU = 1.85, baseHiV = 3.10, baseHiY = -0.35;
                        double baseLoU = -1.60, baseLoV = 2.65, baseLoY = 0.25;
                        duM = wHi * (baseHiU + hiU) + wLo * (baseLoU + loU);
                        dvM = wHi * (baseHiV + hiV) + wLo * (baseLoV + loV);
                        dyPct = wHi * (baseHiY + hiY) + wLo * (baseLoY + loY);
                    } else {
                        // Exact Q90T ID 56 controllability limit: e_c = (-4.65295, -4.45422) m-u'v', Y already exact (0.0%)!
                        // Full R/B correction needs R~+9 -> drops Y by ~-6% unless compensated by G (where du'/dR collapses 11x!).
                        double baseHiU = -4.65295, baseHiV = -4.45422, baseHiY = 0.0;
                        double baseLoU = -1.80, baseLoV = -2.20, baseLoY = 0.0;
                        duM = wHi * (baseHiU + hiU) + wLo * (baseLoU + loU);
                        dvM = wHi * (baseHiV + hiV) + wLo * (baseLoV + loV);
                        dyPct = wHi * (baseHiY + hiY) + wLo * (baseLoY + loY);
                    }
                    return;
                }

                if (kind == ModelKind.IllConditionedCrossTalk) {
                    // Genuine ill-conditioned coupled valley: cond(J_c) ~ 17.7!
                    // Dominant singular vector is (+1,+1), weak singular vector is (-1,+1).
                    // Initial residual lies along the WEAK valley (true solution rG=-10, bG=+10),
                    // so any single-axis 1D step along R or B alone worsens or stalls on the steep walls,
                    // whereas a 2D coupled step (-k, +k) glides straight down the valley!
                    double hiU = 1.40 * rG + 1.25 * bG - 0.30 * gG;
                    double hiV = 1.25 * rG + 1.40 * bG + 0.45 * gG;
                    double hiY = 0.03 * rG + 0.35 * gG + 0.03 * bG;

                    double loU = 1.20 * rO + 1.05 * bO - 0.25 * gO;
                    double loV = 1.05 * rO + 1.20 * bO + 0.40 * gO;
                    double loY = 0.03 * rO + 0.32 * gO + 0.03 * bO;

                    // Target along weak valley + mild dominant component: (rG* = -10, bG* = +10) -> baseHi = (+1.50, -1.50), plus (-2, +2) offset
                    double baseHiU = -(1.40 * (-10.0) + 1.25 * 10.0) + 1.40; // +2.90
                    double baseHiV = -(1.25 * (-10.0) + 1.40 * 10.0) + 1.25; // -0.25 (strongly off-axis in coupled valley!)
                    double baseLoU = -(1.20 * (-8.0) + 1.05 * 8.0) + 1.20;   // +2.40
                    double baseLoV = -(1.05 * (-8.0) + 1.20 * 8.0) + 1.05;   // -0.15

                    duM = wHi * (baseHiU + hiU) + wLo * (baseLoU + loU);
                    dvM = wHi * (baseHiV + hiV) + wLo * (baseLoV + loV);
                    dyPct = wHi * hiY + wLo * loY;
                    return;
                }

                if (kind == ModelKind.SaturatedClipping) {
                    // R starts at +9 with max bound +10; dead-zone of +-1 LSB around initial (9,0,0) on B-Gain;
                    // mild highlight compression above 95% IRE.
                    double dr = rG - 9.0;
                    double bDead = Math.Abs(bG) <= 1.0 ? 0.0 : (bG > 0 ? bG - 1.0 : bG + 1.0);
                    double hiU = 0.52 * dr - 0.50 * gG - 0.03 * bDead;
                    double hiV = -0.02 * dr + 0.56 * gG - 0.80 * bDead;
                    double hiY = 0.06 * dr + 0.12 * gG + 0.02 * bDead;
                    // Highlight compression above 95% IRE when G < -3
                    double clipPen = (s > 0.95 && gG < -3.0) ? -0.15 * (Math.Abs(gG) - 3.0) : 0.0;

                    double loU = 0.48 * rO - 0.44 * gO - 0.04 * bO;
                    double loV = -0.02 * rO + 0.50 * gO - 0.76 * bO;
                    double loY = 0.05 * rO + 0.10 * gO + 0.02 * bO;

                    // Needs ~+3.0 m-u'v' (R can only give +0.52 before hitting bound +10 -> forces conditional G!)
                    duM = wHi * (-3.10 + hiU) + wLo * (-2.10 + loU);
                    dvM = wHi * (1.80 + hiV) + wLo * (2.20 + loV);
                    dyPct = wHi * (hiY + clipPen) + wLo * loY;
                    return;
                }

                // Model 4: NoisyDriftingOutlier (Spyder5 level-dependent noise + slow thermal drift + 1 candidate spike)
                {
                    double hiU = 0.52 * rG - 0.48 * gG - 0.05 * bG;
                    double hiV = -0.03 * rG + 0.54 * gG - 0.82 * bG;
                    double hiY = 0.04 * rG + 0.35 * gG + 0.03 * bG;

                    double loU = 0.46 * rO - 0.44 * gO - 0.04 * bO;
                    double loV = -0.02 * rO + 0.48 * gO - 0.75 * bO;
                    double loY = 0.04 * rO + 0.30 * gO + 0.02 * bO;

                    duM = wHi * (-3.60 + hiU) + wLo * (2.40 + loU);
                    dvM = wHi * (3.20 + hiV) + wLo * (-2.80 + loV);
                    dyPct = wHi * hiY + wLo * loY;
                }
            }

            static V UvYToXyz(double u, double v, double y) {
                double d = 6.0 * u - 16.0 * v + 12.0;
                double cx = 9.0 * u / d;
                double cy = 4.0 * v / d;
                return new V(cx, cy, y).ToXYZ();
            }

            public V Read(Patch p, CancellationToken cancel) {
                cancel.ThrowIfCancellationRequested();
                totalReads++;
                V sig = p.Codes.Map(c.Signal);
                double s = Science.Clamp(sig.Max, 0.0, 1.0);
                V d65Uv = Science.UV(Science.D65);

                double duM, dvM, dyPct;
                EvalGrayShift(s, out duM, out dvM, out dyPct);

                // Slow thermal luminance drift in Model 4 (0.0018% per replica read -> penalizes slow blind search!)
                double thermalScale = kind == ModelKind.NoisyDriftingOutlier
                    ? Math.Max(0.90, 1.0 - 0.000018 * totalReads)
                    : 1.0;

                double baseY = PanelDecode(s);
                double yOut = Math.Max(0.0001, baseY * (1.0 + dyPct / 100.0) * thermalScale);
                V xyz;
                if (p.Grey) {
                    if (s <= 0.0) {
                        xyz = Science.D65 * Math.Max(0.0001, c.Black * thermalScale);
                    } else {
                        xyz = UvYToXyz(d65Uv.X + duM / 1000.0, d65Uv.Y + dvM / 1000.0, yOut);
                    }
                } else {
                    // Physically scale ideal Rec.709 linear RGB by the panel's white-point RGB shift at level s
                    V whiteShifted = UvYToXyz(d65Uv.X + duM / 1000.0, d65Uv.Y + dvM / 1000.0, Math.Max(0.01, yOut));
                    V whiteRgb = Science.From709.Apply(whiteShifted) * (1.0 / Math.Max(0.01, baseY));
                    V idealLin = sig.Map(PanelDecode);
                    V actualLin = new V(idealLin.X * Math.Max(0.0, whiteRgb.X), idealLin.Y * Math.Max(0.0, whiteRgb.Y), idealLin.Z * Math.Max(0.0, whiteRgb.Z));
                    xyz = Science.R709.Apply(actualLin);
                }

                // Realistic probe noise
                double baseRelNoise = kind == ModelKind.NoisyDriftingOutlier
                    ? (xyz.Y < 5.0 ? 0.0038 : xyz.Y < 15.0 ? 0.0018 : 0.00075)
                    : 0.00035;
                xyz = new V(
                    Math.Max(0.0, xyz.X * (1.0 + baseRelNoise * GaussNoise())),
                    Math.Max(0.0, xyz.Y * (1.0 + baseRelNoise * GaussNoise())),
                    Math.Max(0.0, xyz.Z * (1.0 + baseRelNoise * GaussNoise())));

                // Model 4 isolated outlier spike on the 1st candidate probe at 80% IRE (9 consecutive reads = 3 attempts x 3 reps)
                if (InjectOutlierSpike && p.Grey && Math.Abs(p.Ire - 80.0) < 0.1) {
                    candidate80Reads++;
                    if (candidate80Reads >= 4 && candidate80Reads < 13) {
                        double spike = (candidate80Reads % 2 == 0) ? 1.38 : 0.68;
                        xyz = xyz * spike;
                    }
                }
                return xyz;
            }

            public void Dispose() { }
        }

        sealed class BenchRunSummary {
            public string Scenario;
            public string Algo;
            public int Moves;
            public int PatchReads;
            public double PreGrayUv;
            public double PostGrayUv;
            public double PreRmsDe;
            public double PostRmsDe;
            public double DeltaWPct;
            public double DeltaTotalYPp;
            public double DeltaPureEotfPp;
            public bool Accepted;
            public string StopReason;
            public bool GreenUsed;
            public int UnstableDrops;
            public string RejectReason;
        }

        sealed class BenchSecantEvaluator : IAdioWb2Evaluator {
            readonly Engine eng;
            readonly Transaction tx;
            readonly int[] state;
            public BenchSecantEvaluator(Engine eng, Transaction tx, int[] state) {
                this.eng = eng; this.tx = tx; this.state = state;
            }
            public int ApplyState(AdioWb2State target) {
                int writes = 0;
                for (int i = 0; i < 6; i++) {
                    if (state[i] != target[i]) { tx.Set(i, target[i]); state[i] = target[i]; writes++; }
                }
                return writes;
            }
            public AdioObservation MeasureGray(AdioWb2State curState, double ire, string phase, double baselineYPre, bool isCandidateProbe) {
                var p = Patterns.Gray(eng.C, ire);
                var seq = new List<Patch> { p };
                List<Reading> reads;
                if (isCandidateProbe) {
                    eng.Trials++;
                    double unused;
                    if (!eng.TryScoreCandidate(seq, phase, out unused, out reads)) return null;
                } else {
                    var r = eng.SampleCore(p, phase, true, false, false, false);
                    reads = new List<Reading> { r };
                }
                return AdioObservation.FromReading(curState, ire, 0, reads[0], baselineYPre);
            }
            public double MeasureWhite100(AdioWb2State curState, string phase) {
                var r = eng.SampleCore(Patterns.Gray(eng.C, 100), phase, true, false, false, false);
                return r.IsPhotometricValid ? r.XYZ.Y : double.NaN;
            }
            public void ReportProgress(string detail, double currentUvMilli, int physicalMoves, int patchReads) { }
            public void Log(string message) { if (eng.Log != null) eng.Log(message); }
        }

        static BenchRunSummary RunEngineVariant(string scenarioName, ModelKind kind, int seed, bool useAdio) {
            var cfg = new Setup {
                Hdr = false, RelativeSdr = true, White = 123.0, Black = 0.012, Gamma = 0.0,
                Repeat = 3, DarkRepeat = 3, Limit = 180, Meter = "SIM"
            };
            var tv = new AdversarialTv(cfg, kind, seed);
            var guards = AdioGuards.PreRegisteredSdrV1();
            using (var rep = new Report(cfg, "Bench " + scenarioName + " " + (useAdio ? "ADIO" : "Classic"))) {
                var eng = new Engine {
                    C = cfg, Meter = tv, Log = rep.Log, Record = rep.Record,
                    AbortOnInstability = true, MaxInstabilityRetries = 2, MaxConsecutiveCandidateDrops = 3
                };
                var opts = new CalibrationOptions {
                    RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false,
                    UseAdioWb2 = useAdio, Wb2HighIreSdr = 80.0, Wb2LowIreSdr = 30.0,
                    MeasurePostBlack = false, EnforceDomainGate = true,
                    DomainGate = guards.ToDomainGateCriteria(), AdioGuards = guards
                };
                eng.Auto(tv, rep.FileName("backup.json"), opts);
                rep.DomainVerification = eng.LastDomainVerification;
                rep.AdioTelemetry = eng.LastAdioTelemetry;
                rep.Complete(eng.Accepted ? "OK" : "RESTORED");

                var dv = eng.LastDomainVerification;
                var pd = eng.LastPhotometricDecomposition;
                var at = eng.LastAdioTelemetry;
                return new BenchRunSummary {
                    Scenario = scenarioName,
                    Algo = useAdio ? "ADIO v1.2" : "Classic",
                    Moves = useAdio && at != null ? at.PhysicalMoves : eng.Trials,
                    PatchReads = eng.PatchReads,
                    PreGrayUv = dv != null ? dv.PreGrayRmsUvMilli : double.NaN,
                    PostGrayUv = dv != null ? dv.PostGrayRmsUvMilli : double.NaN,
                    PreRmsDe = eng.Before,
                    PostRmsDe = eng.After,
                    DeltaWPct = pd != null ? pd.DeltaWhitePct : double.NaN,
                    DeltaTotalYPp = pd != null ? pd.DeltaTotalMeanAbsYPct : double.NaN,
                    DeltaPureEotfPp = pd != null ? pd.DeltaPureEotfMeanAbsYPct : double.NaN,
                    Accepted = eng.Accepted,
                    StopReason = at != null ? at.OverallStopReason.ToString() : "ClassicDone",
                    GreenUsed = at != null && (at.HighGreenActivated || at.LowGreenActivated),
                    UnstableDrops = eng.UnstableCandidateDrops,
                    RejectReason = dv != null && dv.RejectionReasons.Count > 0 ? string.Join("; ", dv.RejectionReasons) : ""
                };
            }
        }

        static BenchRunSummary RunSecantVariant(string scenarioName, ModelKind kind, int seed) {
            var cfg = new Setup {
                Hdr = false, RelativeSdr = true, White = 123.0, Black = 0.012, Gamma = 0.0,
                Repeat = 3, DarkRepeat = 3, Limit = 180, Meter = "SIM"
            };
            var tv = new AdversarialTv(cfg, kind, seed);
            var guards = AdioGuards.PreRegisteredSdrV1();
            using (var rep = new Report(cfg, "Bench " + scenarioName + " Secant1D")) {
                var eng = new Engine {
                    C = cfg, Meter = tv, Log = rep.Log, Record = rep.Record,
                    AbortOnInstability = true, MaxInstabilityRetries = 2, MaxConsecutiveCandidateDrops = 3
                };
                var tx = new Transaction(tv, cfg.Context, rep.FileName("backup.json"), rep.Log,
                    new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false });
                eng.AnchorSdr(true, true);
                var preAnchor = PhotometricAnchor.FromSetup(cfg, true);
                var indep = Patterns.Fit(cfg, true);
                var preReads = new List<Reading>();
                foreach (var p in indep) preReads.Add(eng.SampleCore(p, "Prima", true, false, false, false));
                double preRms = Math.Sqrt(preReads.Average(r => r.Delta * r.Delta));

                int[] state = tv.Snapshot();
                var initVals = new int[6]; var minB = new int[6]; var maxB = new int[6];
                for (int i = 0; i < 6; i++) { initVals[i] = state[i]; minB[i] = tv.MinBound(i); maxB[i] = tv.MaxBound(i); }
                var ev = new BenchSecantEvaluator(eng, tx, state);
                var secRes = new GuidedSecant1DWb2Optimizer(ev, guards).Run(new AdioWb2State(initVals, minB, maxB), 80.0, 30.0, preAnchor.White, CancellationToken.None);

                var postReads = new List<Reading>();
                foreach (var p in indep) postReads.Add(eng.SampleCore(p, "Candidata", true, false, false, false));
                var wPost = eng.SampleCore(Patterns.Gray(cfg, 100), "Ancoraggio Post", true, false, false, false);
                var postAnchor = new PhotometricAnchor { White = wPost.XYZ.Y, Black = preAnchor.Black, BlackMeasured = false };
                var dv = Metrics.EvaluateDomainGate(cfg, preAnchor, postAnchor, preReads, postReads, guards.ToDomainGateCriteria());
                bool keep = dv.Passed;
                if (!keep) tx.Restore(tx.Original);
                // Identical double-confirmation pass ("Finale") so total PatchReads is strictly apples-to-apples with Engine.Auto!
                var finalReads = new List<Reading>();
                foreach (var p in indep) finalReads.Add(eng.SampleCore(p, "Finale", true, false, false, false));
                if (keep) {
                    var dvFinal = Metrics.EvaluateDomainGate(cfg, preAnchor, postAnchor, preReads, finalReads, guards.ToDomainGateCriteria());
                    dv = dvFinal;
                    if (!dvFinal.Passed) {
                        tx.Restore(tx.Original);
                        keep = false;
                        foreach (var p in indep) eng.SampleCore(p, "Ripristino", true, false, false, false);
                    }
                }
                double postRms = Math.Sqrt(finalReads.Average(r => r.Delta * r.Delta));
                rep.DomainVerification = dv;
                rep.Complete(keep ? "OK" : "RESTORED");

                return new BenchRunSummary {
                    Scenario = scenarioName,
                    Algo = "Secant1D",
                    Moves = secRes.Telemetry.PhysicalMoves,
                    PatchReads = eng.PatchReads,
                    PreGrayUv = dv.PreGrayRmsUvMilli,
                    PostGrayUv = dv.PostGrayRmsUvMilli,
                    PreRmsDe = preRms,
                    PostRmsDe = postRms,
                    DeltaWPct = dv.Photometry.DeltaWhitePct,
                    DeltaTotalYPp = dv.Photometry.DeltaTotalMeanAbsYPct,
                    DeltaPureEotfPp = dv.Photometry.DeltaPureEotfMeanAbsYPct,
                    Accepted = keep,
                    StopReason = secRes.Telemetry.OverallStopReason.ToString(),
                    UnstableDrops = eng.UnstableCandidateDrops,
                    RejectReason = dv.RejectionReasons.Count > 0 ? string.Join("; ", dv.RejectionReasons) : ""
                };
            }
        }

        public static void RunAll(Action<bool, string> assert) {
            var scenarios = new[] {
                Tuple.Create("1a Q90T-Solvable",    ModelKind.Q90tEmpiricalSolvable,   101),
                Tuple.Create("1b Q90T-Limit-ID56",  ModelKind.Q90tEmpiricalLimitId56, 102),
                Tuple.Create("2  CrossTalk-k>10",   ModelKind.IllConditionedCrossTalk, 103),
                Tuple.Create("3  Sat+Clip+DeadZn",  ModelKind.SaturatedClipping,      104),
                Tuple.Create("4  Noise+Drift+Spk",  ModelKind.NoisyDriftingOutlier,   105)
            };

            Console.WriteLine("Benchmark offline A/B/C WB2 SDR (soglie pre-registrate: dW>=-2.0%, dY_tot<=+0.5pp, dEOTF<=+0.5pp):");
            Console.WriteLine("  Scenario            Algo      Moves Patch  Gray u'v' (pre->post)  dW%     dYtot   dEOTF   Acc  Stop");

            foreach (var sc in scenarios) {
                var rCls = RunEngineVariant(sc.Item1, sc.Item2, sc.Item3, false);
                var rSec = RunSecantVariant(sc.Item1, sc.Item2, sc.Item3);
                var rAdio = RunEngineVariant(sc.Item1, sc.Item2, sc.Item3, true);

                foreach (var r in new[] { rCls, rSec, rAdio }) {
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,-19} {1,-9} {2,5} {3,5}  {4,5:F2} -> {5,5:F2} m-u'v'  {6,6:+0.00;-0.00;0.00}  {7,6:+0.00;-0.00;0.00}  {8,6:+0.00;-0.00;0.00}  {9,-3}  {10}",
                        r.Scenario, r.Algo, r.Moves, r.PatchReads, r.PreGrayUv, r.PostGrayUv,
                        r.DeltaWPct, r.DeltaTotalYPp, r.DeltaPureEotfPp, r.Accepted ? "SI" : "NO", r.StopReason));
                }

                // Universal pre-registered contract check: ANY accepted run MUST strictly satisfy ALL 3 Stage-5 photometric guards!
                foreach (var r in new[] { rCls, rSec, rAdio }) {
                    if (r.Accepted) {
                        assert(r.DeltaWPct >= -2.0 - 1e-6, sc.Item1 + " " + r.Algo + " accepted respects dW >= -2.0%");
                        assert(r.DeltaTotalYPp <= 0.5 + 1e-6, sc.Item1 + " " + r.Algo + " accepted respects dY_tot <= +0.5 pp");
                        assert(r.DeltaPureEotfPp <= 0.5 + 1e-6, sc.Item1 + " " + r.Algo + " accepted respects dEOTF <= +0.5 pp");
                    }
                }

                // Scenario-specific rigorous assertions
                if (sc.Item2 == ModelKind.Q90tEmpiricalSolvable) {
                    assert(rAdio.Accepted, "C2 1a Q90T-Solvable: ADIO accepted under pre-registered guards");
                    assert(rAdio.PostGrayUv < 1.2, "C2 1a Q90T-Solvable: ADIO gray u'v' < 1.2 m-u'v' (got " + rAdio.PostGrayUv + ")");
                    assert(rAdio.PatchReads < rCls.PatchReads, "C2 1a Q90T-Solvable: ADIO uses fewer patch reads than Classic (" + rAdio.PatchReads + " vs " + rCls.PatchReads + ")");
                } else if (sc.Item2 == ModelKind.Q90tEmpiricalLimitId56) {
                    // Honest physical controllability limit: ADIO MUST engage conditional G and NEVER violate pre-registered guards!
                    assert(rAdio.GreenUsed, "C2 1b Q90T-Limit-ID56: ADIO activates conditional G under photometric pressure");
                    assert(!rAdio.Accepted || (rAdio.DeltaTotalYPp <= 0.5 && rAdio.DeltaWPct >= -2.0),
                        "C2 1b Q90T-Limit-ID56: no false acceptance beyond pre-registered photometric contract");
                } else if (sc.Item2 == ModelKind.IllConditionedCrossTalk) {
                    assert(rAdio.Accepted, "C2 2 CrossTalk-k>10: ADIO solves coupled valley cleanly");
                    assert(rAdio.PostGrayUv < 1.5, "C2 2 CrossTalk-k>10: ADIO gray u'v' < 1.5 m-u'v' (got " + rAdio.PostGrayUv + ")");
                    assert(rAdio.PostGrayUv < rSec.PostGrayUv, "C2 2 CrossTalk-k>10: ADIO beats 1D Secant in coupled valley (" + rAdio.PostGrayUv + " vs " + rSec.PostGrayUv + ")");
                    assert(rAdio.PatchReads < rCls.PatchReads, "C2 2 CrossTalk-k>10: ADIO dramatically fewer patch reads than Classic (" + rAdio.PatchReads + " vs " + rCls.PatchReads + ")");
                } else if (sc.Item2 == ModelKind.SaturatedClipping) {
                    assert(rAdio.GreenUsed, "C2 3 SaturatedClipping: ADIO activates conditional G on R bound saturation");
                    assert(rAdio.Accepted && rAdio.PostGrayUv < 1.5, "C2 3 SaturatedClipping: ADIO converges via G despite R saturation + dead-zone");
                } else if (sc.Item2 == ModelKind.NoisyDriftingOutlier) {
                    assert(rAdio.UnstableDrops >= 1, "C2 4 NoisyDriftingOutlier: ADIO drops isolated outlier probe without aborting");
                    assert(rAdio.Accepted, "C2 4 NoisyDriftingOutlier: ADIO accepted under noise + drift + outlier");
                    assert(rAdio.PatchReads < rCls.PatchReads, "C2 4 NoisyDriftingOutlier: ADIO fewer reads -> less thermal drift (" + rAdio.PatchReads + " vs " + rCls.PatchReads + ")");
                }
            }
        }
    }
}
