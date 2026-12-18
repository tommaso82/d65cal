// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace D65Cal {
    public interface IAdioWb2Evaluator {
        // Applies target 6-register WB2 state and returns exact number of individual register writes sent.
        int ApplyState(AdioWb2State state);
        // Returns null when a single candidate probe is persistently unstable and discarded.
        AdioObservation MeasureGray(AdioWb2State currentState, double ire, string phase, double baselineYPre, bool isCandidateProbe);
        double MeasureWhite100(AdioWb2State currentState, string phase);
        void ReportProgress(string detail, double currentUvMilli, int physicalMoves, int patchReads);
        void Log(string message);
    }

    public sealed class AdioWb2Result {
        public AdioWb2State FinalState;
        public AdioTelemetry Telemetry;
    }

    // ADIO v1 (Adaptive Discrete Inverse Optimizer) for SDR 2-Point White Balance (WB2).
    // Pure C# 5 deterministic optimizer with zero hardware/UI dependencies:
    //   1. Deterministic corrective bootstrap (kappa = 0, max 2 probes on R and B, keep valid moves).
    //   2. Local weighted affine Jacobian fit + Jacobi SVD rank/conditioning check.
    //   3. Exhaustive integer lattice enumeration inside adaptive trust region Delta under hard
    //      photometric guards (delta_Y,80, delta_Y,30, delta_W, proactive +0.5 pp G-activation).
    //   4. Conditional G activation on the 3 objective triggers (saturation, photometric pressure, stall).
    //   5. Explicit PhotometricGuardLimit termination when hardware controllability prevents compliance.
    //   6. Regularized 1D secant fallback when local conditioning or trust ratio degrades.
    public sealed class AdioWb2Optimizer {
        readonly IAdioWb2Evaluator eval;
        readonly AdioGuards guards;
        readonly AdioLocalModel highModel = new AdioLocalModel();
        readonly AdioLocalModel lowModel = new AdioLocalModel();

        AdioTelemetry telemetry;
        int seqCounter;
        int physicalMoves;
        int patchReads;
        int candidateProbes;
        int baselineAndCrossReads;
        int white100Reads;
        int actualRegisterWrites;
        AdioWb2State currentState;
        double initialWhiteNit;
        double highIre;
        double lowIre;
        double baseHighYPre;
        double baseLowYPre;
        double initHighErrYRefPct;
        double initLowErrYRefPct;

        public AdioWb2Optimizer(IAdioWb2Evaluator evaluator, AdioGuards guardContract = null) {
            if (evaluator == null) throw new ArgumentNullException("evaluator");
            eval = evaluator;
            guards = guardContract ?? AdioGuards.PreRegisteredSdrV1();
        }

        public AdioWb2Result Run(
            AdioWb2State initialState, double highIrePct, double lowIrePct,
            double initWhiteNit, CancellationToken ct) {
            if (initialState == null) throw new ArgumentNullException("initialState");
            highModel.Clear();
            lowModel.Clear();
            seqCounter = 0;
            physicalMoves = 0;
            patchReads = 0;
            candidateProbes = 0;
            baselineAndCrossReads = 0;
            white100Reads = 0;
            actualRegisterWrites = 0;
            currentState = initialState;
            highIre = highIrePct > 0.0 ? highIrePct : 80.0;
            lowIre = lowIrePct > 0.0 ? lowIrePct : 30.0;
            initialWhiteNit = initWhiteNit;

            telemetry = new AdioTelemetry {
                HighIre = highIre,
                LowIre = lowIre,
                Guards = guards,
                InitialState = initialState.ToArray(),
                InitialWhiteNit = initWhiteNit
            };

            try {
                // Initial baseline measurements at High (80% IRE) and Low (30% IRE)
                var baseHigh = MeasureAndRecord(highModel, highIre, "ADIO Base High", double.NaN, false);
                baseHighYPre = baseHigh.MeanXyz.Y;
                initHighErrYRefPct = baseHigh.ErrYRefPct;
                telemetry.InitialUv80Milli = baseHigh.ResUvNorm_Milli;
                telemetry.InitialErrYRef80Pct = baseHigh.ErrYRefPct;
                telemetry.HighLocalGuardMode = AdioGuards.DetermineLocalGuardMode(initHighErrYRefPct, guards.MaxLocalY80DriftPct);

                var baseLow = MeasureAndRecord(lowModel, lowIre, "ADIO Base Low", double.NaN, false);
                baseLowYPre = baseLow.MeanXyz.Y;
                initLowErrYRefPct = baseLow.ErrYRefPct;
                telemetry.InitialUv30Milli = baseLow.ResUvNorm_Milli;
                telemetry.InitialErrYRef30Pct = baseLow.ErrYRefPct;
                telemetry.LowLocalGuardMode = AdioGuards.DetermineLocalGuardMode(initLowErrYRefPct, guards.MaxLocalY30DriftPct);

                eval.Log(string.Format(CultureInfo.InvariantCulture,
                    "ADIO v1.1 WB2 SDR avviato · {0:0}%={1:F2} m-u'v' (Y={2:F2} nit, eY_ref={3:+0.00;-0.00;0.00}%, {4}) · {5:0}%={6:F2} m-u'v' (Y={7:F2} nit, eY_ref={8:+0.00;-0.00;0.00}%, {9})",
                    highIre, baseHigh.ResUvNorm_Milli, baseHigh.MeanXyz.Y, baseHigh.ErrYRefPct, telemetry.HighLocalGuardMode,
                    lowIre, baseLow.ResUvNorm_Milli, baseLow.MeanXyz.Y, baseLow.ErrYRefPct, telemetry.LowLocalGuardMode));

                // ── Phase 1: High-level Gain optimization (80% IRE) ──
                int highMoveCap = Math.Max(4, (int)Math.Round(guards.MaxPhysicalMoves * 0.55));
                bool highGreen;
                AdioGreenTrigger highTrigger;
                AdioObservation highObs = baseHigh;
                telemetry.HighStopReason = OptimizeLevel(
                    "Gain", highModel, 0, 1, 2, highIre, true,
                    guards.MaxLocalY80DriftPct, guards.TargetUv80Milli,
                    baseHighYPre, initHighErrYRefPct, highMoveCap,
                    ref highObs, out highGreen, out highTrigger, ct);
                telemetry.HighGreenActivated = highGreen;
                telemetry.HighGreenTrigger = highTrigger;

                // ── Cross-check Low (30% IRE) after Gain before starting Offset ──
                AdioObservation lowObs = baseLow;
                if (!currentState.SameAs(initialState) && patchReads < guards.MaxPatchReads) {
                    ct.ThrowIfCancellationRequested();
                    lowObs = MeasureAndRecord(lowModel, lowIre, "ADIO Cross Low", baseLowYPre, false);
                }

                // ── Phase 2: Low-level Offset optimization (30% IRE) ──
                int lowMoveCap = Math.Max(highMoveCap + 2, guards.MaxPhysicalMoves - guards.MaxRefinementMoves);
                bool lowGreen;
                AdioGreenTrigger lowTrigger;
                telemetry.LowStopReason = OptimizeLevel(
                    "Offset", lowModel, 3, 4, 5, lowIre, false,
                    guards.MaxLocalY30DriftPct, guards.TargetUv30Milli,
                    baseLowYPre, initLowErrYRefPct, lowMoveCap,
                    ref lowObs, out lowGreen, out lowTrigger, ct);
                telemetry.LowGreenActivated = lowGreen;
                telemetry.LowGreenTrigger = lowTrigger;

                // ── Cross-check High (80% IRE) & optional 1-pass warm refinement ──
                bool offsetMoved = false;
                for (int c = 3; c < 6; c++) if (currentState[c] != initialState[c]) offsetMoved = true;

                if (offsetMoved && patchReads < guards.MaxPatchReads) {
                    ct.ThrowIfCancellationRequested();
                    highObs = MeasureAndRecord(highModel, highIre, "ADIO Cross High", baseHighYPre, false);
                    double hiStopTol = StopTolerance(highObs, guards.TargetUv80Milli);
                    if (highObs.ResUvNorm_Milli > hiStopTol && physicalMoves < guards.MaxPhysicalMoves && patchReads < guards.MaxPatchReads) {
                        bool refGreen = highGreen;
                        AdioGreenTrigger refTrig = highTrigger;
                        var refStop = OptimizeLevel(
                            "Gain-Refine", highModel, 0, 1, 2, highIre, true,
                            guards.MaxLocalY80DriftPct, guards.TargetUv80Milli,
                            baseHighYPre, initHighErrYRefPct, guards.MaxPhysicalMoves,
                            ref highObs, out refGreen, out refTrig, ct);
                        if (refGreen && !telemetry.HighGreenActivated) {
                            telemetry.HighGreenActivated = true;
                            telemetry.HighGreenTrigger = refTrig;
                        }
                        if (refStop == AdioStopReason.TargetReached || refStop == AdioStopReason.PhotometricGuardLimit) {
                            telemetry.HighStopReason = refStop;
                        }
                        if (patchReads < guards.MaxPatchReads) {
                            lowObs = MeasureAndRecord(lowModel, lowIre, "ADIO Cross Low Final", baseLowYPre, false);
                        }
                    }
                }

                // ── Cross-check Peak White (100% IRE) vs delta_W ──
                if (initialWhiteNit > 5.0 && !double.IsNaN(initialWhiteNit)) {
                    ct.ThrowIfCancellationRequested();
                    double finalW = eval.MeasureWhite100(currentState, "ADIO Check W100");
                    white100Reads++;
                    patchReads++;
                    telemetry.FinalWhiteNit = finalW;
                    if (!double.IsNaN(finalW) && finalW > 0.0) {
                        telemetry.DeltaWhitePct = 100.0 * (finalW / initialWhiteNit - 1.0);
                        if (telemetry.DeltaWhitePct < -guards.MaxWhiteLossPct - 1e-9) {
                            eval.Log(string.Format(CultureInfo.InvariantCulture,
                                "ADIO v1.1 · guardia δ_W superata a fine WB2 (ΔW = {0:+0.00;-0.00;0.00}% < -{1:0.0}%): segnalato PhotometricGuardLimit.",
                                telemetry.DeltaWhitePct, guards.MaxWhiteLossPct));
                            telemetry.OverallStopReason = AdioStopReason.PhotometricGuardLimit;
                        }
                    }
                }

                telemetry.FinalState = currentState.ToArray();
                telemetry.PhysicalMoves = physicalMoves;
                telemetry.PatchReads = patchReads;
                telemetry.CandidateProbes = candidateProbes;
                telemetry.BaselineAndCrossReads = baselineAndCrossReads;
                telemetry.White100Reads = white100Reads;
                telemetry.ActualRegisterWrites = actualRegisterWrites;
                telemetry.FinalUv80Milli = highObs != null ? highObs.ResUvNorm_Milli : double.NaN;
                telemetry.FinalUv30Milli = lowObs != null ? lowObs.ResUvNorm_Milli : double.NaN;
                telemetry.FinalErrYRef80Pct = highObs != null ? highObs.ErrYRefPct : double.NaN;
                telemetry.FinalErrYRef30Pct = lowObs != null ? lowObs.ErrYRefPct : double.NaN;
                telemetry.FinalDriftY80Pct = highObs != null ? highObs.DriftYPrePct : double.NaN;
                telemetry.FinalDriftY30Pct = lowObs != null ? lowObs.DriftYPrePct : double.NaN;

                if (telemetry.OverallStopReason == AdioStopReason.None) {
                    if (telemetry.HighStopReason == AdioStopReason.PhotometricGuardLimit ||
                        telemetry.LowStopReason == AdioStopReason.PhotometricGuardLimit) {
                        telemetry.OverallStopReason = AdioStopReason.PhotometricGuardLimit;
                    } else if ((telemetry.HighStopReason == AdioStopReason.TargetReached || telemetry.HighStopReason == AdioStopReason.NoiseLimited) &&
                               (telemetry.LowStopReason == AdioStopReason.TargetReached || telemetry.LowStopReason == AdioStopReason.NoiseLimited)) {
                        telemetry.OverallStopReason = (telemetry.HighStopReason == AdioStopReason.TargetReached && telemetry.LowStopReason == AdioStopReason.TargetReached)
                            ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
                    } else if (telemetry.HighStopReason == AdioStopReason.BudgetExhausted || telemetry.LowStopReason == AdioStopReason.BudgetExhausted) {
                        telemetry.OverallStopReason = AdioStopReason.BudgetExhausted;
                    } else {
                        telemetry.OverallStopReason = telemetry.HighStopReason != AdioStopReason.None ? telemetry.HighStopReason : telemetry.LowStopReason;
                    }
                }

                eval.Log(string.Format(CultureInfo.InvariantCulture,
                    "ADIO v1.1 completato · stop={0} · {1} prove ({2} acc., {3} rif.), {4} W100, {5} scritture, {6} patch · {7:0}% {8:F2}→{9:F2} m-u'v' (ΔY_pre {10:+0.00;-0.00;0.00}%, eY_ref {11:+0.00;-0.00;0.00}%) · {12:0}% {13:F2}→{14:F2} m-u'v' (ΔY_pre {15:+0.00;-0.00;0.00}%, eY_ref {16:+0.00;-0.00;0.00}%)",
                    telemetry.OverallStopReason, telemetry.CandidateProbes, telemetry.AcceptedMoves, telemetry.RejectedMoves,
                    telemetry.White100Reads, telemetry.ActualRegisterWrites, telemetry.PatchReads,
                    highIre, telemetry.InitialUv80Milli, telemetry.FinalUv80Milli, telemetry.FinalDriftY80Pct, telemetry.FinalErrYRef80Pct,
                    lowIre, telemetry.InitialUv30Milli, telemetry.FinalUv30Milli, telemetry.FinalDriftY30Pct, telemetry.FinalErrYRef30Pct));
            } catch (OperationCanceledException) {
                telemetry.OverallStopReason = AdioStopReason.Cancelled;
                telemetry.FinalState = currentState.ToArray();
                telemetry.PhysicalMoves = physicalMoves;
                telemetry.PatchReads = patchReads;
                telemetry.CandidateProbes = candidateProbes;
                telemetry.BaselineAndCrossReads = baselineAndCrossReads;
                telemetry.White100Reads = white100Reads;
                telemetry.ActualRegisterWrites = actualRegisterWrites;
                throw;
            }

            return new AdioWb2Result { FinalState = currentState, Telemetry = telemetry };
        }

        double StopTolerance(AdioObservation obs, double targetUvMilli) {
            if (obs == null) return targetUvMilli;
            return Math.Max(targetUvMilli, guards.NoiseStopMultiplier * obs.SigmaUvMilli);
        }

        void ApplyStateTracked(AdioWb2State target) {
            int writes = eval.ApplyState(target);
            if (writes > 0) actualRegisterWrites += writes;
            currentState = target;
        }

        AdioLocalGuardEval EvaluateMeasuredPhotometry(
            AdioObservation obs, double initErrYRefPct, double localYGuardPct, bool isHigh, bool enforceStrictTotalY) {
            if (obs == null) {
                return new AdioLocalGuardEval {
                    Mode = AdioGuards.DetermineLocalGuardMode(initErrYRefPct, localYGuardPct),
                    HardAcceptable = false,
                    StrictAcceptable = false
                };
            }
            double noisePad = Math.Max(0.08, 0.5 * obs.SigmaYPct);
            return guards.EvaluateLocalPhotometry(
                obs.ErrYRefPct, obs.DriftYPrePct, initErrYRefPct, localYGuardPct, isHigh, enforceStrictTotalY, noisePad);
        }

        bool IsMeasuredPhotometricallyAcceptable(
            AdioObservation obs, double initErrYRefPct, double localYGuardPct, bool isHigh, bool enforceStrictTotalY) {
            return EvaluateMeasuredPhotometry(obs, initErrYRefPct, localYGuardPct, isHigh, enforceStrictTotalY).StrictAcceptable;
        }

        AdioObservation MeasureAndRecord(AdioLocalModel model, double ire, string phase, double baselineYPre, bool isCandidate) {
            var obs = eval.MeasureGray(currentState, ire, phase, baselineYPre, isCandidate);
            patchReads++;
            if (isCandidate) candidateProbes++;
            else baselineAndCrossReads++;
            if (obs == null) {
                telemetry.UnstableDrops++;
                return null;
            }
            obs.SequenceIndex = ++seqCounter;
            model.AddObservation(obs);
            return obs;
        }

        AdioStopReason OptimizeLevel(
            string phaseTag, AdioLocalModel model, int rIdx, int gIdx, int bIdx,
            double ire, bool isHigh, double localYGuardPct, double targetUvMilli,
            double baselineYPre, double initErrYRefPct, int moveCap,
            ref AdioObservation curObs, out bool greenActive, out AdioGreenTrigger greenTrigger,
            CancellationToken ct) {

            greenActive = false;
            greenTrigger = AdioGreenTrigger.None;

            double initTol = StopTolerance(curObs, targetUvMilli);
            if (curObs.ResUvNorm_Milli <= initTol) {
                return curObs.ResUvNorm_Milli <= targetUvMilli ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
            }

            // ── 1. Deterministic corrective bootstrap on R and B (kappa = 0, max 2 probes) ──
            var visited = new HashSet<string>();
            visited.Add(StateKey(currentState));

            int[] bootCtrls = { rIdx, bIdx };
            for (int bi = 0; bi < bootCtrls.Length; bi++) {
                ct.ThrowIfCancellationRequested();
                if (physicalMoves >= moveCap || patchReads >= guards.MaxPatchReads) return AdioStopReason.BudgetExhausted;
                double curTol = StopTolerance(curObs, targetUvMilli);
                if (curObs.ResUvNorm_Milli <= curTol) {
                    return curObs.ResUvNorm_Milli <= targetUvMilli ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
                }

                int ctrl = bootCtrls[bi];
                // Skip bootstrap for a control already observed in model (e.g. during warm refinement)
                var probeCheck = model.FitBlock(curObs, new[] { rIdx, bIdx });
                if (probeCheck.IsControlObserved(ctrl)) continue;

                int sign = CorrectiveSignHint(curObs, ctrl == rIdx);
                int step = Math.Max(1, guards.BootstrapStep);
                AdioWb2State cand = currentState.WithSingle(ctrl, currentState[ctrl] + sign * step);
                if (cand.SameAs(currentState)) {
                    // Already saturated in corrective direction -> try 1-step in opposite direction only to sense slope,
                    // and mark bound saturation for conditional G.
                    cand = currentState.WithSingle(ctrl, currentState[ctrl] - sign * 1);
                    if (cand.SameAs(currentState)) continue;
                }

                AdioObservation obsCand = ExecuteCandidateProbe(
                    phaseTag, "Bootstrap", model, ire, baselineYPre, cand, curObs,
                    null, 0, double.PositiveInfinity, 0,
                    false, AdioGreenTrigger.None, localYGuardPct, initErrYRefPct, isHigh, true, visited);

                if (obsCand != null && currentState.SameAs(cand)) {
                    curObs = obsCand;
                }
            }

            // ── 2. Closed-loop ADIO discrete lattice optimization with adaptive trust region Delta ──
            int trustRadius = Math.Max(1, guards.InitialTrustRadius);
            int consecutiveBadModel = 0;
            AdioJacobianFit priorFit = null;

            while (physicalMoves < moveCap && patchReads < guards.MaxPatchReads) {
                ct.ThrowIfCancellationRequested();
                double stopTol = StopTolerance(curObs, targetUvMilli);
                if (curObs.ResUvNorm_Milli <= stopTol) {
                    return curObs.ResUvNorm_Milli <= targetUvMilli ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
                }

                int[] activeCols = greenActive ? new[] { rIdx, gIdx, bIdx } : new[] { rIdx, bIdx };
                var fit = model.FitBlock(curObs, activeCols, priorFit);

                // Verify full rank and safe conditioning on active controls
                bool modelReady = fit.HasFullChromaticRank(activeCols) && fit.ChromaticCond <= guards.MaxConditionNumber;
                if (!modelReady) {
                    // If R or B is at hardware bound and we haven't activated G yet, activate G immediately!
                    if (!greenActive && (currentState.IsAtBound(rIdx) || currentState.IsAtBound(bIdx))) {
                        greenActive = true;
                        greenTrigger = AdioGreenTrigger.RegisterBoundSaturation;
                        ProbeGreenControl(phaseTag, model, gIdx, ire, baselineYPre, initErrYRefPct,
                            localYGuardPct, isHigh, +1, ref curObs, visited, ct);
                        continue;
                    }
                    // Otherwise delegate to regularized 1D secant fallback
                    telemetry.UsedSecantFallback = true;
                    return RunSecantFallback(phaseTag, model, rIdx, gIdx, bIdx, greenActive, ire, isHigh,
                        localYGuardPct, targetUvMilli, baselineYPre, initErrYRefPct, moveCap, ref curObs, visited, ct);
                }

                // Exhaustive integer lattice enumeration inside trust region Delta
                int enumRadius = greenActive ? Math.Min(trustRadius, 5) : trustRadius;
                LatticeCandidate bestStrict, bestUnconstrained;
                bool bestHitBound;
                EnumerateLattice(fit, activeCols, enumRadius, visited, localYGuardPct, isHigh, initErrYRefPct,
                    curObs.SigmaUvMilli, out bestStrict, out bestUnconstrained, out bestHitBound);

                // Check conditional G activation on the 3 objective triggers
                if (!greenActive) {
                    bool strictProgress = bestStrict != null && bestStrict.PredUvMilli < curObs.ResUvNorm_Milli - 0.12;
                    bool unconstrainedProgress = bestUnconstrained != null && bestUnconstrained.PredUvMilli < curObs.ResUvNorm_Milli - 0.20;
                    AdioGreenTrigger trig = AdioGreenTrigger.None;
                    if (!strictProgress && unconstrainedProgress) {
                        trig = AdioGreenTrigger.PhotometricGuardPressure;
                    } else if (bestHitBound && (bestStrict == null || bestStrict.PredUvMilli > stopTol)) {
                        trig = AdioGreenTrigger.RegisterBoundSaturation;
                    } else if (!strictProgress && curObs.ResUvNorm_Milli > stopTol) {
                        trig = AdioGreenTrigger.LatticeStallAboveTarget;
                    }

                    if (trig != AdioGreenTrigger.None) {
                        greenActive = true;
                        greenTrigger = trig;
                        // Orient G probe to counter the luminance drift that R/B would have caused
                        int gSign = 1;
                        if (bestUnconstrained != null && bestUnconstrained.PredDriftYPct > curObs.DriftYPrePct + 0.15) gSign = -1;
                        else if (bestUnconstrained == null && curObs.DriftYPrePct > 0.25) gSign = -1;
                        eval.Log(string.Format(CultureInfo.InvariantCulture,
                            "ADIO v1.1 ({0}) · attivazione condizionale Verde (trigger={1}, dir={2:+0;-0})",
                            phaseTag, trig, gSign));
                        ProbeGreenControl(phaseTag, model, gIdx, ire, baselineYPre, initErrYRefPct,
                            localYGuardPct, isHigh, gSign, ref curObs, visited, ct);
                        continue;
                    }
                }

                // Evaluate best strict candidate
                if (bestStrict == null || bestStrict.PredUvMilli >= curObs.ResUvNorm_Milli - 0.05) {
                    if (trustRadius > 1 && bestStrict == null) {
                        trustRadius = Math.Max(1, trustRadius / 2);
                        continue;
                    }
                    bool blockedByPhotometry = bestUnconstrained != null && bestUnconstrained.PredUvMilli < curObs.ResUvNorm_Milli - 0.15;
                    return blockedByPhotometry ? AdioStopReason.PhotometricGuardLimit : AdioStopReason.LatticeStalled;
                }

                // Physically apply and verify the selected discrete integer candidate
                double beforeUv = curObs.ResUvNorm_Milli;
                double predDrop = beforeUv - bestStrict.PredUvMilli;
                AdioWb2State prevState = currentState;

                AdioObservation obsCand = ExecuteCandidateProbe(
                    phaseTag, "AdioLattice", model, ire, baselineYPre, bestStrict.State, curObs,
                    bestStrict, trustRadius,
                    fit.ChromaticCond, fit.ChromaticRank, greenActive, greenTrigger,
                    localYGuardPct, initErrYRefPct, isHigh, true, visited);

                if (obsCand == null) {
                    // Single unstable probe discarded without aborting
                    continue;
                }

                double actualDrop = beforeUv - obsCand.ResUvNorm_Milli;
                double rho = predDrop > 1e-6 ? actualDrop / predDrop : (actualDrop > 0.0 ? 1.0 : -1.0);
                // Patch rho onto the last telemetry record
                if (telemetry.Moves.Count > 0) telemetry.Moves[telemetry.Moves.Count - 1].TrustRatioRho = rho;

                bool accepted = currentState.SameAs(bestStrict.State) && !currentState.SameAs(prevState);
                if (accepted) {
                    curObs = obsCand;
                    priorFit = fit;
                    if (rho >= 0.75) {
                        trustRadius = Math.Min(guards.MaxTrustRadius, trustRadius + 1);
                        consecutiveBadModel = 0;
                    } else if (rho >= 0.25) {
                        consecutiveBadModel = 0;
                    } else {
                        trustRadius = Math.Max(1, trustRadius / 2);
                        model.DownweightOlderThan(obsCand.SequenceIndex - 2, 0.5);
                    }
                } else {
                    trustRadius = Math.Max(1, trustRadius / 2);
                    model.DownweightOlderThan(obsCand.SequenceIndex - 2, 0.4);
                    bool photoFailed = !IsMeasuredPhotometricallyAcceptable(obsCand, initErrYRefPct, localYGuardPct, isHigh, true);
                    if (photoFailed && !greenActive) {
                        greenActive = true;
                        greenTrigger = AdioGreenTrigger.PhotometricGuardPressure;
                        int gSign = obsCand.DriftYPrePct < curObs.DriftYPrePct ? 1 : -1;
                        eval.Log(string.Format(CultureInfo.InvariantCulture,
                            "ADIO v1.1 ({0}) · mossa rifiutata per guardia fotometrica (ΔY_pre={1:+0.00;-0.00;0.00}%, eY_ref={2:+0.00;-0.00;0.00}%) → attivazione Verde (dir={3:+0;-0})",
                            phaseTag, obsCand.DriftYPrePct, obsCand.ErrYRefPct, gSign));
                        ProbeGreenControl(phaseTag, model, gIdx, ire, baselineYPre, initErrYRefPct,
                            localYGuardPct, isHigh, gSign, ref curObs, visited, ct);
                        continue;
                    }
                    if (rho < 0.15) consecutiveBadModel++;
                    if (consecutiveBadModel >= 2) {
                        telemetry.UsedSecantFallback = true;
                        return RunSecantFallback(phaseTag, model, rIdx, gIdx, bIdx, greenActive, ire, isHigh,
                            localYGuardPct, targetUvMilli, baselineYPre, initErrYRefPct, moveCap, ref curObs, visited, ct);
                    }
                }
            }

            return AdioStopReason.BudgetExhausted;
        }

        void ProbeGreenControl(
            string phaseTag, AdioLocalModel model, int gIdx, double ire,
            double baselineYPre, double initErrYRefPct, double localYGuardPct, bool isHigh,
            int preferredSign, ref AdioObservation curObs, HashSet<string> visited, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if (physicalMoves >= guards.MaxPhysicalMoves || patchReads >= guards.MaxPatchReads) return;
            var check = model.FitBlock(curObs, new[] { gIdx });
            if (check.IsControlObserved(gIdx)) return;

            int step = 1;
            AdioWb2State cand = currentState.WithSingle(gIdx, currentState[gIdx] + preferredSign * step);
            if (cand.SameAs(currentState)) cand = currentState.WithSingle(gIdx, currentState[gIdx] - preferredSign * step);
            if (cand.SameAs(currentState)) return;

            AdioObservation obsG = ExecuteCandidateProbe(
                phaseTag, "GreenProbe", model, ire, baselineYPre, cand, curObs,
                null, 1, double.PositiveInfinity, 0,
                true, AdioGreenTrigger.PhotometricGuardPressure,
                localYGuardPct, initErrYRefPct, isHigh, true, visited);

            if (obsG != null && currentState.SameAs(cand)) {
                curObs = obsG;
            }
        }

        AdioObservation ExecuteCandidateProbe(
            string phaseTag, string kind, AdioLocalModel model, double ire, double baselineYPre,
            AdioWb2State candidate, AdioObservation curObs,
            LatticeCandidate prediction, int trustRadius, double condNum, int modelRank,
            bool greenActive, AdioGreenTrigger greenTrigger,
            double localYGuardPct, double initErrYRefPct, bool isHigh, bool enforceStrictTotalY,
            HashSet<string> visited) {

            double predUvMilli = prediction == null ? double.NaN : prediction.PredUvMilli;
            double predDriftYPct = prediction == null ? double.NaN : prediction.PredDriftYPct;
            double predErrYRefPct = prediction == null ? double.NaN : prediction.PredErrYRefPct;
            AdioWb2State beforeState = currentState;
            visited.Add(StateKey(candidate));
            physicalMoves++;
            ApplyStateTracked(candidate);
            var guardModeStr = AdioGuards.DetermineLocalGuardMode(initErrYRefPct, localYGuardPct).ToString();

            var obsCand = MeasureAndRecord(model, ire, "Prova " + physicalMoves, baselineYPre, true);
            if (obsCand == null) {
                ApplyStateTracked(beforeState);
                telemetry.RejectedMoves++;
                telemetry.Moves.Add(new AdioMoveRecord {
                    MoveIndex = physicalMoves,
                    Phase = phaseTag,
                    Ire = ire,
                    Kind = kind,
                    StateBefore = beforeState.ToArray(),
                    StateCandidate = candidate.ToArray(),
                    Accepted = false,
                    Reason = "UnstableProbeDropped",
                    BeforeUvMilli = curObs.ResUvNorm_Milli,
                    PredictedUvMilli = predUvMilli,
                    ObservedUvMilli = double.NaN,
                    BeforeDriftYPct = curObs.DriftYPrePct,
                    PredictedDriftYPct = predDriftYPct,
                    ObservedDriftYPct = double.NaN,
                    BeforeErrYRefPct = curObs.ErrYRefPct,
                    PredictedErrYRefPct = predErrYRefPct,
                    ObservedErrYRefPct = double.NaN,
                    ObservedDeltaAbsErrYRefPp = double.NaN,
                    LocalGuardMode = guardModeStr,
                    TrustRatioRho = double.NaN,
                    TrustRadiusDelta = trustRadius,
                    ConditionNumber = condNum,
                    ModelRank = modelRank,
                    GreenActive = greenActive,
                    GreenTrigger = greenTrigger.ToString()
                });
                return null;
            }

            var photoEval = EvaluateMeasuredPhotometry(obsCand, initErrYRefPct, localYGuardPct, isHigh, enforceStrictTotalY);
            bool photoOk = photoEval.StrictAcceptable;
            double noiseMargin = 0.25 * Math.Max(curObs.SigmaUvMilli, obsCand.SigmaUvMilli);
            bool chromaImproved = obsCand.ResUvNorm_Milli + noiseMargin < curObs.ResUvNorm_Milli;
            bool accepted = photoOk && chromaImproved;
            string reason = accepted ? "Accepted"
                : (!photoOk ? "RejectedPhotometricGuard" : "RejectedNoChromaGain");

            if (accepted) {
                telemetry.AcceptedMoves++;
                eval.ReportProgress(
                    string.Format(CultureInfo.InvariantCulture, "ADIO {0} · {1} · {2:F2} m-u'v' (ΔY_pre {3:+0.00;-0.00;0.00}%, eY_ref {4:+0.00;-0.00;0.00}%)",
                        phaseTag, candidate.ToString(), obsCand.ResUvNorm_Milli, obsCand.DriftYPrePct, obsCand.ErrYRefPct),
                    obsCand.ResUvNorm_Milli, physicalMoves, patchReads);
            } else {
                telemetry.RejectedMoves++;
                ApplyStateTracked(beforeState);
            }

            var move = new AdioMoveRecord {
                MoveIndex = physicalMoves,
                Phase = phaseTag,
                Ire = ire,
                Kind = kind,
                StateBefore = beforeState.ToArray(),
                StateCandidate = candidate.ToArray(),
                Accepted = accepted,
                Reason = reason,
                BeforeUvMilli = curObs.ResUvNorm_Milli,
                PredictedUvMilli = predUvMilli,
                ObservedUvMilli = obsCand.ResUvNorm_Milli,
                BeforeDriftYPct = curObs.DriftYPrePct,
                PredictedDriftYPct = predDriftYPct,
                ObservedDriftYPct = obsCand.DriftYPrePct,
                BeforeErrYRefPct = curObs.ErrYRefPct,
                PredictedErrYRefPct = predErrYRefPct,
                ObservedErrYRefPct = obsCand.ErrYRefPct,
                ObservedDeltaAbsErrYRefPp = photoEval.DeltaAbsErrYRefPp,
                LocalGuardMode = photoEval.Mode.ToString(),
                TrustRatioRho = double.NaN,
                TrustRadiusDelta = trustRadius,
                ConditionNumber = condNum,
                ModelRank = modelRank,
                GreenActive = greenActive,
                GreenTrigger = greenTrigger.ToString()
            };
            if (prediction != null)
                move.SetVectorDiagnostics(curObs, prediction.PredU, prediction.PredV, obsCand);
            telemetry.Moves.Add(move);
            return obsCand;
        }

        sealed class LatticeCandidate {
            public AdioWb2State State;
            public double PredU;
            public double PredV;
            public double PredUvMilli;
            public double PredDriftYPct;
            public double PredErrYRefPct;
            public double PredDeltaAbsYRef;
            public int L1Steps;
            public int RegistersChanged;
        }

        void EnumerateLattice(
            AdioJacobianFit fit, int[] activeCols, int radius, HashSet<string> visited,
            double localYGuardPct, bool isHigh, double initErrYRefPct, double sigmaUvMilli,
            out LatticeCandidate bestStrict, out LatticeCandidate bestUnconstrained, out bool bestHitBound) {

            LatticeCandidate localBestStrict = null;
            LatticeCandidate localBestUnconstrained = null;
            bestHitBound = false;

            int d = activeCols.Length;
            var delta = new int[6];
            var cur = fit.AnchorState;
            double tieTolUv = Math.Max(0.15, 0.25 * sigmaUvMilli);

            Action<int> recurse = null;
            recurse = depth => {
                if (depth == d) {
                    int l1 = 0;
                    int changed = 0;
                    for (int k = 0; k < d; k++) {
                        int c = activeCols[k];
                        if (delta[c] != 0) { l1 += Math.Abs(delta[c]); changed++; }
                    }
                    if (l1 == 0) return;

                    var candState = cur.WithDelta(delta);
                    if (candState.SameAs(cur)) return;
                    if (visited.Contains(StateKey(candState))) return;

                    double pu, pv, pdy, pref;
                    fit.Predict(candState, out pu, out pv, out pdy, out pref);
                    double pUv = Math.Sqrt(pu * pu + pv * pv);
                    var photoEval = guards.EvaluateLocalPhotometry(pref, pdy, initErrYRefPct, localYGuardPct, isHigh, true, 0.0);
                    double pDeltaAbsY = double.IsNaN(photoEval.DeltaAbsErrYRefPp) ? 0.0 : photoEval.DeltaAbsErrYRefPp;

                    var lc = new LatticeCandidate {
                        State = candState,
                        PredU = pu,
                        PredV = pv,
                        PredUvMilli = pUv,
                        PredDriftYPct = pdy,
                        PredErrYRefPct = pref,
                        PredDeltaAbsYRef = pDeltaAbsY,
                        L1Steps = l1,
                        RegistersChanged = changed
                    };

                    if (IsBetterCandidate(lc, localBestUnconstrained, tieTolUv)) {
                        localBestUnconstrained = lc;
                    }

                    if (photoEval.StrictAcceptable && IsBetterCandidate(lc, localBestStrict, tieTolUv)) {
                        localBestStrict = lc;
                    }
                    return;
                }

                int ctrl = activeCols[depth];
                int minD = Math.Max(-radius, cur.MinBound(ctrl) - cur[ctrl]);
                int maxD = Math.Min(radius, cur.MaxBound(ctrl) - cur[ctrl]);
                for (int step = minD; step <= maxD; step++) {
                    delta[ctrl] = step;
                    recurse(depth + 1);
                }
                delta[ctrl] = 0;
            };

            recurse(0);
            bestStrict = localBestStrict;
            bestUnconstrained = localBestUnconstrained;

            var checkBound = bestStrict ?? bestUnconstrained;
            if (checkBound != null) {
                for (int k = 0; k < d; k++) {
                    if (checkBound.State.IsAtBound(activeCols[k])) { bestHitBound = true; break; }
                }
            }
        }

        // Deterministic tie-breaking within noise tolerance:
        //   1. Lower predicted chromatic residual ||r_c||_2 (outside tieTolUv)
        //   2. Smaller positive worsening of |e_Y,ref|
        //   3. Smaller |DriftYPrePct|
        //   4. Smaller L1 step size
        //   5. Fewer registers written
        static bool IsBetterCandidate(LatticeCandidate cand, LatticeCandidate incumbent, double tieTolUv) {
            if (cand == null) return false;
            if (incumbent == null) return true;
            double uvDiff = cand.PredUvMilli - incumbent.PredUvMilli;
            if (uvDiff < -tieTolUv) return true;
            if (uvDiff > tieTolUv) return false;

            double yWorseCand = Math.Max(0.0, cand.PredDeltaAbsYRef);
            double yWorseInc = Math.Max(0.0, incumbent.PredDeltaAbsYRef);
            if (Math.Abs(yWorseCand - yWorseInc) > 0.05) return yWorseCand < yWorseInc;

            double absDyDiff = Math.Abs(cand.PredDriftYPct) - Math.Abs(incumbent.PredDriftYPct);
            if (Math.Abs(absDyDiff) > 0.05) return absDyDiff < 0.0;

            if (cand.L1Steps != incumbent.L1Steps) return cand.L1Steps < incumbent.L1Steps;
            if (cand.RegistersChanged != incumbent.RegistersChanged) return cand.RegistersChanged < incumbent.RegistersChanged;
            return cand.PredUvMilli < incumbent.PredUvMilli;
        }

        // Regularized 1D Secant fallback: adjusts one channel at a time using its observed 1D slope,
        // respecting the exact same photometric guards and avoiding blind bouncing.
        AdioStopReason RunSecantFallback(
            string phaseTag, AdioLocalModel model, int rIdx, int gIdx, int bIdx, bool allowGreen,
            double ire, bool isHigh, double localYGuardPct, double targetUvMilli,
            double baselineYPre, double initErrYRefPct, int moveCap,
            ref AdioObservation curObs, HashSet<string> visited, CancellationToken ct) {

            int[] channels = allowGreen ? new[] { rIdx, bIdx, gIdx } : new[] { rIdx, bIdx };
            bool anyProgress = true;
            bool hitPhotometricLimit = false;

            while (anyProgress && physicalMoves < moveCap && patchReads < guards.MaxPatchReads) {
                anyProgress = false;
                for (int ci = 0; ci < channels.Length; ci++) {
                    ct.ThrowIfCancellationRequested();
                    if (physicalMoves >= moveCap || patchReads >= guards.MaxPatchReads) return AdioStopReason.BudgetExhausted;
                    double stopTol = StopTolerance(curObs, targetUvMilli);
                    if (curObs.ResUvNorm_Milli <= stopTol) {
                        return curObs.ResUvNorm_Milli <= targetUvMilli ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
                    }

                    int ctrl = channels[ci];
                    var fit1D = model.FitBlock(curObs, new[] { ctrl });
                    LatticeCandidate prediction = null;
                    int step;
                    if (fit1D.IsControlObserved(ctrl)) {
                        double ju = fit1D.J[0, ctrl];
                        double jv = fit1D.J[1, ctrl];
                        double denom = ju * ju + jv * jv;
                        if (denom < 1e-6) continue;
                        // 1D Gauss-Newton step minimizing ||r_cur + j * dp||^2
                        double rawStep = -(curObs.ResU_Milli * ju + curObs.ResV_Milli * jv) / denom;
                        int clamped = (int)Math.Round(Science.Clamp(rawStep, -guards.InitialTrustRadius, guards.InitialTrustRadius));
                        if (clamped == 0) clamped = Math.Sign(rawStep);
                        if (clamped == 0) continue;
                        // Back off step if predicted luminance violates strict photometric guard
                        step = clamped;
                        while (step != 0) {
                            var test = currentState.WithSingle(ctrl, currentState[ctrl] + step);
                            double pu, pv, pdy, pref;
                            fit1D.Predict(test, out pu, out pv, out pdy, out pref);
                            if (guards.EvaluateLocalPhotometry(pref, pdy, initErrYRefPct, localYGuardPct, isHigh, true, 0.0).StrictAcceptable) {
                                prediction = new LatticeCandidate {
                                    State = test, PredU = pu, PredV = pv, PredUvMilli = Math.Sqrt(pu * pu + pv * pv),
                                    PredDriftYPct = pdy, PredErrYRefPct = pref
                                };
                                break;
                            }
                            hitPhotometricLimit = true;
                            step = step > 0 ? step - 1 : step + 1;
                        }
                        if (step == 0) continue;
                    } else {
                        step = CorrectiveSignHint(curObs, ctrl == rIdx) * 1;
                    }

                    var cand = currentState.WithSingle(ctrl, currentState[ctrl] + step);
                    if (cand.SameAs(currentState) || visited.Contains(StateKey(cand))) continue;

                    var obsCand = ExecuteCandidateProbe(
                        phaseTag, "SecantFallback", model, ire, baselineYPre, cand, curObs,
                        prediction, Math.Abs(step), 1.0, 1,
                        allowGreen, AdioGreenTrigger.None, localYGuardPct, initErrYRefPct, isHigh, true, visited);

                    if (obsCand != null && currentState.SameAs(cand)) {
                        curObs = obsCand;
                        anyProgress = true;
                    }
                }
            }

            double endTol = StopTolerance(curObs, targetUvMilli);
            if (curObs.ResUvNorm_Milli <= endTol) {
                return curObs.ResUvNorm_Milli <= targetUvMilli ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
            }
            return hitPhotometricLimit ? AdioStopReason.PhotometricGuardLimit : AdioStopReason.FallbackCompleted;
        }

        static int CorrectiveSignHint(AdioObservation obs, bool isRed) {
            if (obs != null && !double.IsNaN(obs.BalanceRgbPct.X) && obs.BalanceRgbPct.X > 1.0) {
                double pct = isRed ? obs.BalanceRgbPct.X : obs.BalanceRgbPct.Z;
                if (Math.Abs(pct - 100.0) > 0.2) return pct > 100.0 ? -1 : 1;
            }
            if (obs != null) {
                // In CIE 1976 u'v': increasing R increases u'; increasing B decreases v'
                if (isRed) return obs.ResU_Milli > 0.0 ? -1 : 1;
                return obs.ResV_Milli < 0.0 ? -1 : 1;
            }
            return -1;
        }

        static string StateKey(AdioWb2State s) {
            return string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5}",
                s[0], s[1], s[2], s[3], s[4], s[5]);
        }
    }

    // Standalone Guided 1D Secant competitor under the EXACT same IAdioWb2Evaluator and AdioGuards.
    // Used as an honest lightweight baseline in A/B/C offline benchmarking against Classic and ADIO v1.
    public sealed class GuidedSecant1DWb2Optimizer {
        readonly IAdioWb2Evaluator eval;
        readonly AdioGuards guards;

        public GuidedSecant1DWb2Optimizer(IAdioWb2Evaluator evaluator, AdioGuards guardContract = null) {
            if (evaluator == null) throw new ArgumentNullException("evaluator");
            eval = evaluator;
            guards = guardContract ?? AdioGuards.PreRegisteredSdrV1();
        }

        public AdioWb2Result Run(
            AdioWb2State initialState, double highIrePct, double lowIrePct,
            double initWhiteNit, CancellationToken ct) {
            var state = initialState;
            int moves = 0;
            int reads = 0;
            int accepted = 0;
            int rejected = 0;
            var tel = new AdioTelemetry {
                Algorithm = "GuidedSecant1D-WB2-SDR",
                HighIre = highIrePct,
                LowIre = lowIrePct,
                Guards = guards,
                InitialState = initialState.ToArray(),
                InitialWhiteNit = initWhiteNit
            };

            var baseHi = eval.MeasureGray(state, highIrePct, "Secant Base High", double.NaN, false); reads++;
            double baseHiY = baseHi.MeanXyz.Y;
            double initHiErrY = baseHi.ErrYRefPct;
            tel.InitialUv80Milli = baseHi.ResUvNorm_Milli;
            tel.InitialErrYRef80Pct = baseHi.ErrYRefPct;
            tel.HighLocalGuardMode = AdioGuards.DetermineLocalGuardMode(initHiErrY, guards.MaxLocalY80DriftPct);

            var baseLo = eval.MeasureGray(state, lowIrePct, "Secant Base Low", double.NaN, false); reads++;
            double baseLoY = baseLo.MeanXyz.Y;
            double initLoErrY = baseLo.ErrYRefPct;
            tel.InitialUv30Milli = baseLo.ResUvNorm_Milli;
            tel.InitialErrYRef30Pct = baseLo.ErrYRefPct;
            tel.LowLocalGuardMode = AdioGuards.DetermineLocalGuardMode(initLoErrY, guards.MaxLocalY30DriftPct);

            int regWrites = 0;
            int candProbes = 0;
            int w100Reads = 0;
            int baseCrossReads = 2;

            var hiObs = baseHi;
            int hiCap = Math.Max(4, (int)Math.Round(guards.MaxPhysicalMoves * 0.55));
            tel.HighStopReason = SolveAxisSecant(ref state, ref hiObs, new[] { 0, 2, 1 }, highIrePct, true,
                guards.MaxLocalY80DriftPct, guards.TargetUv80Milli, baseHiY, initHiErrY, hiCap,
                ref moves, ref reads, ref candProbes, ref regWrites, ref accepted, ref rejected, ct);

            var loObs = eval.MeasureGray(state, lowIrePct, "Secant Cross Low", baseLoY, false); reads++; baseCrossReads++;
            tel.LowStopReason = SolveAxisSecant(ref state, ref loObs, new[] { 3, 5, 4 }, lowIrePct, false,
                guards.MaxLocalY30DriftPct, guards.TargetUv30Milli, baseLoY, initLoErrY, guards.MaxPhysicalMoves,
                ref moves, ref reads, ref candProbes, ref regWrites, ref accepted, ref rejected, ct);

            if (initWhiteNit > 5.0 && !double.IsNaN(initWhiteNit)) {
                double fw = eval.MeasureWhite100(state, "Secant W100"); reads++; w100Reads++;
                tel.FinalWhiteNit = fw;
                tel.DeltaWhitePct = 100.0 * (fw / initWhiteNit - 1.0);
            }
            hiObs = eval.MeasureGray(state, highIrePct, "Secant Final High", baseHiY, false); reads++; baseCrossReads++;

            tel.FinalState = state.ToArray();
            tel.PhysicalMoves = moves;
            tel.PatchReads = reads;
            tel.CandidateProbes = candProbes;
            tel.BaselineAndCrossReads = baseCrossReads;
            tel.White100Reads = w100Reads;
            tel.ActualRegisterWrites = regWrites;
            tel.AcceptedMoves = accepted;
            tel.RejectedMoves = rejected;
            tel.FinalUv80Milli = hiObs.ResUvNorm_Milli;
            tel.FinalUv30Milli = loObs.ResUvNorm_Milli;
            tel.FinalErrYRef80Pct = hiObs.ErrYRefPct;
            tel.FinalErrYRef30Pct = loObs.ErrYRefPct;
            tel.FinalDriftY80Pct = hiObs.DriftYPrePct;
            tel.FinalDriftY30Pct = loObs.DriftYPrePct;
            tel.OverallStopReason = (tel.HighStopReason == AdioStopReason.PhotometricGuardLimit || tel.LowStopReason == AdioStopReason.PhotometricGuardLimit)
                ? AdioStopReason.PhotometricGuardLimit : tel.HighStopReason;
            return new AdioWb2Result { FinalState = state, Telemetry = tel };
        }

        AdioStopReason SolveAxisSecant(
            ref AdioWb2State state, ref AdioObservation curObs, int[] channels, double ire, bool isHigh,
            double localYGuardPct, double targetUvMilli, double baseYPre, double initErrYRefPct, int moveCap,
            ref int moves, ref int reads, ref int candProbes, ref int regWrites, ref int accepted, ref int rejected, CancellationToken ct) {

            var slopesU = new double[6];
            var slopesV = new double[6];
            var hasSlope = new bool[6];
            bool hitPhoto = false;

            for (int pass = 0; pass < 2 && moves < moveCap && reads < guards.MaxPatchReads; pass++) {
                bool progress = false;
                for (int ci = 0; ci < channels.Length && moves < moveCap && reads < guards.MaxPatchReads; ci++) {
                    ct.ThrowIfCancellationRequested();
                    double stopTol = Math.Max(targetUvMilli, guards.NoiseStopMultiplier * curObs.SigmaUvMilli);
                    if (curObs.ResUvNorm_Milli <= stopTol) {
                        return curObs.ResUvNorm_Milli <= targetUvMilli ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
                    }
                    int ctrl = channels[ci];
                    // Only touch G on second pass or if photometric guard blocked R/B
                    if ((ctrl == 1 || ctrl == 4) && !hitPhoto && pass == 0) continue;

                    int step;
                    if (hasSlope[ctrl]) {
                        double den = slopesU[ctrl] * slopesU[ctrl] + slopesV[ctrl] * slopesV[ctrl];
                        if (den < 1e-6) continue;
                        double raw = -(curObs.ResU_Milli * slopesU[ctrl] + curObs.ResV_Milli * slopesV[ctrl]) / den;
                        step = (int)Math.Round(Science.Clamp(raw, -guards.InitialTrustRadius, guards.InitialTrustRadius));
                        if (step == 0) step = Math.Sign(raw);
                        if (step == 0) continue;
                    } else {
                        bool isRed = (ctrl == 0 || ctrl == 3);
                        int hint = (ctrl == 1 || ctrl == 4)
                            ? (curObs.DriftYPrePct < 0.0 ? 1 : -1)
                            : (isRed ? (curObs.ResU_Milli > 0 ? -1 : 1) : (curObs.ResV_Milli < 0 ? -1 : 1));
                        step = hint * (pass == 0 ? guards.BootstrapStep : 1);
                    }

                    var cand = state.WithSingle(ctrl, state[ctrl] + step);
                    if (cand.SameAs(state)) continue;
                    int actualDp = cand[ctrl] - state[ctrl];

                    var prevState = state;
                    moves++;
                    regWrites += eval.ApplyState(cand);
                    state = cand;
                    var obs = eval.MeasureGray(state, ire, "Secant " + moves, baseYPre, true); reads++; candProbes++;
                    if (obs == null) {
                        regWrites += eval.ApplyState(prevState); state = prevState; rejected++; continue;
                    }
                    slopesU[ctrl] = (obs.ResU_Milli - curObs.ResU_Milli) / actualDp;
                    slopesV[ctrl] = (obs.ResV_Milli - curObs.ResV_Milli) / actualDp;
                    hasSlope[ctrl] = true;

                    double pad = Math.Max(0.08, 0.5 * obs.SigmaYPct);
                    bool photoOk = guards.EvaluateLocalPhotometry(obs.ErrYRefPct, obs.DriftYPrePct, initErrYRefPct, localYGuardPct, isHigh, true, pad).StrictAcceptable;
                    if (!photoOk) hitPhoto = true;
                    bool chromaOk = obs.ResUvNorm_Milli + 0.25 * Math.Max(curObs.SigmaUvMilli, obs.SigmaUvMilli) < curObs.ResUvNorm_Milli;
                    if (photoOk && chromaOk) {
                        curObs = obs; accepted++; progress = true;
                    } else {
                        regWrites += eval.ApplyState(prevState); state = prevState; rejected++;
                    }
                }
                if (!progress) break;
            }
            double finalTol = Math.Max(targetUvMilli, guards.NoiseStopMultiplier * curObs.SigmaUvMilli);
            if (curObs.ResUvNorm_Milli <= finalTol) return curObs.ResUvNorm_Milli <= targetUvMilli ? AdioStopReason.TargetReached : AdioStopReason.NoiseLimited;
            return hitPhoto ? AdioStopReason.PhotometricGuardLimit : AdioStopReason.LatticeStalled;
        }
    }
}
