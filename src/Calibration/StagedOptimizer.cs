// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace D65Cal {
    public class CalibrationOptions {
        public bool RunEotf;
        public bool RunWb2;
        public bool RunWb20;
        public bool RunCms;
        public CmsPolicy Cms22;
        public bool JointCmsOnly, LightOnly, ProbeCurve;
        internal bool JointColor { get { return (UseJointWb2 || UseJointWb20 || JointCmsOnly) && RunCms; } }
        internal bool JointSession { get { return UseJointWb2 || UseJointWb20 || JointCmsOnly || LightOnly || ProbeCurve; } }
        internal bool FixedWbPolicy { get { return ((RunWb2 && UseJointWb2) || (RunWb20 && UseJointWb20)) && Nits == null && !MapPanelLight &&
            DomainGate == null && AdioGuards == null && !EnforceDomainGate; } }
        internal bool CurveOnly { get { return ProbeCurve && !RunWb2 && !RunCms && !RunWb20; } }
        internal int MinimumCmsTrials { get {
            if (UseJointWb2 && UseJointWb20) return JointCms.MinimumTrials + 8;
            if (UseJointWb20) return JointCms.SweepBudget + 12;
            return UseJointWb2 ? JointCms.MinimumTrials : JointCms.SweepBudget;
        } }
        public bool DryRun;
        public bool MapResponse, MapExtended, MapPanelLight, UseJointWb2, UseJointWb20, Wb20Include5Pct, SkipPreCalBackup;
        // Only WB2 uses RB. Zero requests both maps without RB.
        public int? RbIterations;
        internal void ValidateWb22(Setup cfg) {
            if (UseJointWb20) {
                if (!RunWb20 || !cfg.RelativeSdr || cfg.Hdr || Nits != null || MapPanelLight || RunEotf ||
                    (RunWb2 && !UseJointWb2) || (RunCms && Cms22 == null) || LightOnly || JointCmsOnly || ProbeCurve || MapResponse)
                    throw new InvalidOperationException("WB20 ADIO 2.2 richiede SDR Relative Y a luce fissa.");
                int minWb20 = (UseJointWb2 ? 30 : 0) + 12 + (RunCms ? JointCms.SweepBudget : 0);
                if (cfg.Limit < minWb20)
                    throw new InvalidOperationException("WB20 ADIO 2.2 richiede almeno " + minWb20 + " prove in Targets.");
            }
            if (!UseJointWb2 && !RbIterations.HasValue) return;
            bool hdrWb2Only = cfg.IsHdr && UseJointWb2 && RunWb2 && !RunEotf && !RunWb20 && !UseJointWb20 && !RunCms &&
                Cms22 == null && Nits == null && !MapPanelLight && !LightOnly && !JointCmsOnly && !ProbeCurve && !MapResponse;
            if (!RbIterations.HasValue || RbIterations < 0 || RbIterations > 4 || !UseJointWb2 || !MapExtended ||
                (!cfg.IsHdr && !cfg.RelativeSdr) ||
                (cfg.IsHdr && !hdrWb2Only) ||
                Nits != null || MapPanelLight || RunEotf || (RunWb20 && !UseJointWb20) || (RunCms && Cms22 == null) || LightOnly || JointCmsOnly || ProbeCurve)
                throw new InvalidOperationException(cfg.IsHdr
                    ? "ADIO 2.2 HDR richiede WB2pt puro, luce fissa, mappa estesa e 0–4 iterazioni RB."
                    : "ADIO 2.2 richiede WB2 SDR Relative Y, luce fissa, mappa estesa e 0–4 iterazioni RB.");
            if (cfg.Limit < 30) throw new InvalidOperationException("ADIO 2.2 richiede almeno 30 prove per due mappe WB2.");
        }
        public NitGoal Nits;
        public AdioIterations Iterations;
        public bool AskBeforeKeep;
        internal Func<string,bool> ConfirmBaseline;
        internal CalibrationOptions Copy() { return (CalibrationOptions)MemberwiseClone(); }
        public double Wb2HighIreSdr;
        public double Wb2LowIreSdr;
        public bool MeasurePostBlack;
        public bool EnforceDomainGate;
        public DomainGateCriteria DomainGate;
        public AdioGuards AdioGuards;

        public CalibrationOptions() {
            RunEotf = true;
            RunWb2 = true;
            RunWb20 = false;
            RunCms = true;
            DryRun = false;
            Wb2HighIreSdr = 80.0;
            Wb2LowIreSdr = 30.0;
            MeasurePostBlack = false;
            EnforceDomainGate = false;
            DomainGate = null;
            AdioGuards = null;
        }
    }

    public enum InstabilityAction { Retry, Skip, Abort }

    public class ReplicaProgress {
        public string Phase;
        public string PatchName;
        public int PatchIndex;
        public int PatchTotal;
        public int ReplicaIndex;
        public int ReplicaTarget;
        public double ElapsedSec;
        public double ProvisionalY;
        public double ProvisionalSigmaY;
        public int RetryIndex;
        public int RetryMax;
        public string Backend;
        public bool FromAnchorCache;
    }

    public class CalibrationProgress {
        public string Stage;
        public string Detail;
        public int StageIndex;
        public int StageCount;
        public int Trials;
        public int Limit;
        public int PatchReads;
        public double BeforeRms;
        public double CurrentRms;
        public string CurrentMetricLabel;
    }

    public enum BlackFailureAction { Abort, Retry, UseReference }

    public partial class Engine {
        public Setup C;
        public IMeter Meter;
        public Action<Patch> Display;
        public Action CoolDown;
        public Action<string, Reading> Record;
        public Action<string> Log;
        public Action<CalibrationProgress> Progress;
        public Action<ReplicaProgress> OnReplicaProgress;
        public Func<Patch, Reading, InstabilityAction> OnPersistentInstability;
        public Func<string, BlackFailureAction> OnMissingBlack;
        public Func<string> CheckSignalHealth;
        public Func<string, string> CheckLutIntegrity;
        public Action<Setup> OnAnchorUpdated;
        public Action<string> Explain;
        public Func<string, bool> ConfirmKeep;
        internal Action<List<Reading>> OnRebased;
        public Action OnEnterTvIoStandby;
        public int MaxInstabilityRetries = 2;
        public int MaxConsecutiveCandidateDrops = 3;
        public bool AbortOnInstability;
        public CancellationToken Stop;
        public int CurrentPatchIndex;
        public int TotalPatchCount;
        public string BackendLabel = "Simulatore";
        public string SignalAuditFingerprint = "";

        public int Trials;
        public int PatchReads;
        public int InstabilityRetries;
        public int UnstableCandidateDrops;
        public int AnchorCacheHits;
        public double Before;
        public double After;
        public bool Accepted;
        public bool NoChangesApplied { get; private set; }
        public PhotometricAnchor PreAnchor { get; private set; }
        public PhotometricAnchor PostAnchor { get; private set; }
        public PhotometricDecomposition LastPhotometricDecomposition { get; private set; }
        public DomainVerificationResult LastDomainVerification { get; private set; }
        public Func<string, bool> ReviewWarning;
        public string ReviewDecision { get; private set; }
        public DomainVerificationResult CandidateGate { get; private set; }
        public DisplayResponse LastResponse { get; private set; }

        double floor;
        int consecutiveCandidateDrops;
        double anchorCacheGamma = double.NaN;
        readonly Dictionary<string, V[]> anchorRawCache = new Dictionary<string, V[]>(StringComparer.OrdinalIgnoreCase);

        public void ClearAnchorCache() {
            anchorRawCache.Clear();
            anchorCacheGamma = double.NaN;
        }

        void EnsureAnchorCacheGammaValid() {
            double cur = C != null ? (C.Hdr ? -1.0 : C.EffectiveGamma) : double.NaN;
            if (!double.IsNaN(anchorCacheGamma) && Math.Abs(anchorCacheGamma - cur) > 1e-6) {
                anchorRawCache.Clear();
                anchorCacheGamma = double.NaN;
            }
        }

        string AnchorCacheKey(Patch p) {
            if (p == null) return "";
            return Metrics.PatchKey(p) + "|" + C.AcquisitionKey() + "|" + SignalAuditFingerprint;
        }

        void EmitReplica(string phase, string patchName, int patchIdx, int patchTot, int repIdx, int repTot,
            double elapsedSec, double provY, double provSigmaY, int retryIdx, int retryMax, bool fromCache = false) {
            if (OnReplicaProgress == null) return;
            OnReplicaProgress(new ReplicaProgress {
                Phase = phase,
                PatchName = patchName,
                PatchIndex = patchIdx,
                PatchTotal = patchTot,
                ReplicaIndex = repIdx,
                ReplicaTarget = repTot,
                ElapsedSec = elapsedSec,
                ProvisionalY = provY,
                ProvisionalSigmaY = provSigmaY,
                RetryIndex = retryIdx,
                RetryMax = retryMax,
                Backend = BackendLabel,
                FromAnchorCache = fromCache
            });
        }

        static void ComputeRunningYStats(List<V> list, out double meanY, out double sigmaY) {
            meanY = double.NaN;
            sigmaY = double.NaN;
            if (list == null || list.Count == 0) return;
            double sum = 0.0;
            for (int i = 0; i < list.Count; i++) sum += list[i].Y;
            meanY = sum / list.Count;
            if (list.Count >= 2) {
                double ss = 0.0;
                for (int i = 0; i < list.Count; i++) {
                    double d = list[i].Y - meanY;
                    ss += d * d;
                }
                sigmaY = Math.Sqrt(ss / (list.Count - 1));
            }
        }

        void AssertLutClean(string stageContext) {
            if (CheckLutIntegrity == null) return;
            string issue = CheckLutIntegrity(stageContext);
            if (!string.IsNullOrEmpty(issue)) {
                if (Log != null) Log(issue);
                throw new InvalidOperationException(issue);
            }
        }

        V ReadWithPatchBudget(Patch p, Stopwatch patchWatch, int patchLimitMs, string replicaLabel) {
            Stop.ThrowIfCancellationRequested();
            int remaining = patchLimitMs - (int)patchWatch.ElapsedMilliseconds;
            if (remaining <= 0) {
                throw new TimeoutException("Timeout complessivo patch " + p.Name + " (" + (patchLimitMs / 1000) + " s)");
            }
            // Verify GPU LUT integrity immediately BEFORE every single probe replica
            AssertLutClean("prima di " + replicaLabel);
            V result;
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(Stop)) {
                budget.CancelAfter(remaining);
                try {
                    result = Meter.Read(p, budget.Token);
                } catch (OperationCanceledException) {
                    if (Stop.IsCancellationRequested) throw;
                    throw new TimeoutException("Timeout complessivo patch " + p.Name + " (" + (patchLimitMs / 1000) + " s)");
                }
            }
            // Verify GPU LUT integrity immediately AFTER every single probe replica (invalidates sample if LUT changed during integration!)
            AssertLutClean("dopo " + replicaLabel);
            return result;
        }

        V[] CaptureAdaptiveOrFixed(Patch p, string phase, AcquisitionStrategy strat, bool forceStrict,
            Stopwatch patchWatch, int patchLimitMs, int retryIdx, int retryMax, bool fastBrightProbe = false) {
            var samples = new List<V>();
            int targetN = strat == AcquisitionStrategy.Fast1x ? 1
                : (strat == AcquisitionStrategy.AdaptiveHcfr ? 1 : C.RepeatsFor(p.Target.Y));
            if (forceStrict) {
                targetN = (fastBrightProbe && p != null && p.Grey && p.Ire >= 80.0 && p.Target.Y >= 20.0)
                    ? 2
                    : Math.Max(2, C.RepeatsFor(p.Target.Y));
            }

            int patchIdx = CurrentPatchIndex > 0 ? CurrentPatchIndex : 1;
            int patchTot = TotalPatchCount > 0 ? TotalPatchCount : 1;

            for (int i = 0; i < targetN; i++) {
                Stop.ThrowIfCancellationRequested();
                if (patchWatch.ElapsedMilliseconds >= patchLimitMs) {
                    throw new TimeoutException("Timeout complessivo patch " + p.Name + " (" + (patchLimitMs / 1000) + " s)");
                }
                if (i > 0 && p.Hot(C) && CoolDown != null) {
                    CoolDown();
                    if (Display != null) Display(p);
                }
                double preMean, preSig;
                ComputeRunningYStats(samples, out preMean, out preSig);
                EmitReplica(phase, p.Name, patchIdx, patchTot, i + 1, targetN,
                    patchWatch.Elapsed.TotalSeconds, preMean, preSig, retryIdx, retryMax);

                string repLbl = string.Format(CultureInfo.InvariantCulture, "replica {0}/{1} su {2}", i + 1, targetN, p.Name);
                V sample = ReadWithPatchBudget(p, patchWatch, patchLimitMs, repLbl);
                samples.Add(sample);

                // In AdaptiveHcfr (non-strict), sample #1's REAL measured Y decides total count (HCFR Low-Light Averager rule).
                if (i == 0 && strat == AcquisitionStrategy.AdaptiveHcfr && !forceStrict) {
                    targetN = Setup.AdaptiveHcfrTargetCount(sample.Y);
                }

                double curMean, curSig;
                ComputeRunningYStats(samples, out curMean, out curSig);
                EmitReplica(phase, p.Name, patchIdx, patchTot, i + 1, targetN,
                    patchWatch.Elapsed.TotalSeconds, curMean, curSig, retryIdx, retryMax);
            }
            return samples.ToArray();
        }

        public Reading Sample(Patch p, string phase) {
            return Sample(p, phase, false, false);
        }

        public Reading Sample(Patch p, string phase, bool forceStrict, bool allowAnchorReuse) {
            return SampleCore(p, phase, forceStrict, allowAnchorReuse, false, false);
        }

        internal Reading SampleCore(Patch p, string phase, bool forceStrict, bool allowAnchorReuse,
            bool allowOperatorPromptInStrict, bool allowCandidateDrop, bool fastBrightProbe = false) {
            Stop.ThrowIfCancellationRequested();

            CheckNitTime();
            // Safe anchor reuse: ONLY in non-AutoCal series when physical PatchKey + gamma + context + meter + CCSS + signal fingerprint match!
            EnsureAnchorCacheGammaValid();
            if (allowAnchorReuse && !forceStrict) {
                string key = AnchorCacheKey(p);
                V[] cachedRaw;
                if (anchorRawCache.TryGetValue(key, out cachedRaw) && cachedRaw != null && cachedRaw.Length > 0) {
                    var reused = new Reading(C, p, cachedRaw, phase);
                    if (reused.IsPhotometricValid || reused.Quality == ReadingQuality.BelowMeterFloor) {
                        AnchorCacheHits++;
                        PatchReads++;
                        int patchIdx = CurrentPatchIndex > 0 ? CurrentPatchIndex : 1;
                        int patchTot = TotalPatchCount > 0 ? TotalPatchCount : 1;
                        EmitReplica(phase, p.Name, patchIdx, patchTot, cachedRaw.Length, cachedRaw.Length,
                            0.0, reused.XYZ.Y, reused.Sigma, 0, 0, true);
                        if (Log != null) {
                            Log(string.Format(CultureInfo.InvariantCulture,
                                "Ancoraggio riutilizzato per {0} (Y={1:F4} nit · {2}x · PatchKey identica)",
                                p.Name, reused.XYZ.Y, cachedRaw.Length));
                        }
                        if (Record != null) Record(phase, reused);
                        return reused;
                    }
                }
            }

            var strat = forceStrict ? AcquisitionStrategy.StrictLab : C.Strategy;
            bool allowRetry = forceStrict || (strat != AcquisitionStrategy.Fast1x && C.RetryOnInstability);
            int retryLimit = allowRetry ? MaxInstabilityRetries : 0;
            int patchLimitMs = Math.Max(15, C.PatchTimeoutSec) * 1000;
            var patchWatch = Stopwatch.StartNew();

            int autoRetries = 0;
            Reading r = null;

            while (true) {
                if (patchWatch.ElapsedMilliseconds >= patchLimitMs) {
                    throw new TimeoutException("Timeout complessivo patch " + p.Name + " (" + C.PatchTimeoutSec + " s)");
                }
                if (Display != null) Display(p);
                var raw = CaptureAdaptiveOrFixed(p, phase, strat, forceStrict, patchWatch, patchLimitMs, autoRetries, retryLimit, fastBrightProbe);
                Stop.ThrowIfCancellationRequested();
                PatchReads++;
                r = new Reading(C, p, raw, phase);

                // Never retry on DarkChromaUncertain, SingleValid, StableAverage, RollOff, or OutOfRange!
                if (r.Quality != ReadingQuality.Unstable) break;

                if (autoRetries < retryLimit) {
                    autoRetries++;
                    InstabilityRetries++;
                    if (Log != null) {
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "Patch {0} instabile (σ={1:F3} nit, noise={2:F2} ΔE) · nuovo tentativo {3}/{4} dopo assestamento…",
                            p.Name, r.Sigma, r.Noise, autoRetries, retryLimit));
                    }
                    if (C.Hardware) {
                        if (Stop.WaitHandle.WaitOne(Math.Max(600, C.Delay))) Stop.ThrowIfCancellationRequested();
                    }
                    continue;
                }

                if ((!forceStrict || allowOperatorPromptInStrict) && !allowCandidateDrop && allowRetry && OnPersistentInstability != null) {
                    var action = OnPersistentInstability(p, r);
                    if (action == InstabilityAction.Retry) {
                        InstabilityRetries++;
                        patchWatch.Restart(); // Fresh timeout budget for user-requested retry
                        if (C.Hardware) {
                            if (Stop.WaitHandle.WaitOne(Math.Max(600, C.Delay))) Stop.ThrowIfCancellationRequested();
                        }
                        continue;
                    }
                    if (action == InstabilityAction.Abort || (forceStrict && action == InstabilityAction.Skip)) {
                        throw new InvalidOperationException("Serie interrotta per letture instabili su " + p.Name +
                            " (σ=" + r.Sigma.ToString("F3", CultureInfo.InvariantCulture) + " nit, ΔE noise=" + r.Noise.ToString("F2", CultureInfo.InvariantCulture) + ").");
                    }
                    break; // Skip (non-strict series only): keep flagged reading for diagnostic transparency, excluded from stats
                }

                if (allowCandidateDrop) {
                    break; // Caller discards only this candidate probe and tracks consecutive drops.
                }

                if (AbortOnInstability) {
                    throw new InvalidOperationException("Letture persistentemente instabili su " + p.Name +
                        " dopo " + retryLimit + " tentativi (σ=" + r.Sigma.ToString("F3", CultureInfo.InvariantCulture) + " nit, ΔE noise=" + r.Noise.ToString("F2", CultureInfo.InvariantCulture) + ").");
                }
                break;
            }

            if (Record != null) Record(phase, r);
            if (training != null && phase != "Prima" && r.IsAutoCalValid)
                Learning.Add(training, r, phase, LastNitRun == null ? probeLight : (int?)LastNitRun.CurrentLight, patchWatch.Elapsed.TotalSeconds);
            return r;
        }

        public List<Reading> Measure(IEnumerable<Patch> seq, string phase) {
            C.ValidateSdrReference();
            var patches = seq.ToList();
            TotalPatchCount = patches.Count;
            var list = new List<Reading>();
            for (int i = 0; i < patches.Count; i++) {
                CurrentPatchIndex = i + 1;
                list.Add(Sample(patches[i], phase, false, true));
            }
            return list;
        }

        public void AnchorSdr(bool includeBlack = true) {
            AnchorSdr(includeBlack, false);
        }

        public void AnchorSdr(bool includeBlack, bool forceStrict) {
            if (C.Hdr || !C.RelativeSdr || Meter == null) return;
            Stop.ThrowIfCancellationRequested();
            ClearAnchorCache();
            if (includeBlack) {
                C.BlackBelowFloor = false;
                C.MeasuredBlack = double.NaN;
                C.BlackFallback = false;
                includeBlack = !C.OverrideSdrBlack;
            }

            bool fast1x = !forceStrict && C.Strategy == AcquisitionStrategy.Fast1x;
            int nW = fast1x ? 1 : Math.Max(2, C.RepeatsFor(C.EffectiveWhite));
            int patchLimitMs = Math.Max(15, C.PatchTimeoutSec) * 1000;
            Patch whitePatch = Patterns.Gray(C, 100);
            Reading wRead = null;
            V[] wRaw = null;
            int wRetries = 0;
            var wWatch = Stopwatch.StartNew();
            int prevIdx = CurrentPatchIndex;
            int prevTot = TotalPatchCount;
            CurrentPatchIndex = 1;
            TotalPatchCount = includeBlack ? 2 : 1;

            try {
                while (true) {
                    if (Display != null) Display(whitePatch);
                    wRaw = CaptureAdaptiveOrFixed(whitePatch, "Ancoraggio",
                        fast1x ? AcquisitionStrategy.Fast1x : AcquisitionStrategy.StrictLab,
                        forceStrict, wWatch, patchLimitMs, wRetries, MaxInstabilityRetries);
                    Stop.ThrowIfCancellationRequested();
                    wRead = new Reading(C, whitePatch, wRaw, "Ancoraggio");
                    if (wRead.Quality != ReadingQuality.Unstable) break;
                    if (wRetries < MaxInstabilityRetries) {
                        wRetries++;
                        InstabilityRetries++;
                        if (Log != null) {
                            Log(string.Format(CultureInfo.InvariantCulture,
                                "Ancoraggio Bianco 100% instabile (σ={0:F3} nit, noise={1:F2} ΔE) · nuovo tentativo {2}/{3}…",
                                wRead.Sigma, wRead.Noise, wRetries, MaxInstabilityRetries));
                        }
                        if (C.Hardware && Stop.WaitHandle.WaitOne(Math.Max(600, C.Delay))) Stop.ThrowIfCancellationRequested();
                        continue;
                    }
                    throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                        "Ancoraggio SDR fallito: Bianco 100% persistentemente instabile dopo {0} tentativi (σ={1:F3} nit, noise={2:F2} ΔE). Verifica sonda/FALD o aumenta Attesa (ms).",
                        MaxInstabilityRetries, wRead.Sigma, wRead.Noise));
                }
                // Reject ANY out-of-range / non-valid probe flag on White 100% (saturation above Ceiling or low light below Floor)
                if (wRead.Flag != "") {
                    throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                        "Ancoraggio SDR rifiutato su Bianco 100%: {0} ({1:F2} nit · soglie {2}–{3} nit). Abbassa Backlight o verifica Soglia alta.",
                        wRead.Flag, wRead.XYZ.Y, C.Floor, C.Ceiling));
                }
                if (wRead.XYZ.Y > 5.0 && !double.IsNaN(wRead.XYZ.Y) && !double.IsInfinity(wRead.XYZ.Y)) {
                    C.MeasuredWhite = wRead.XYZ.Y;
                    if (!forceStrict && wRaw != null && wRead.IsPhotometricValid) {
                        anchorCacheGamma = C.EffectiveGamma;
                        anchorRawCache[AnchorCacheKey(whitePatch)] = wRaw;
                    }
                } else {
                    throw new InvalidDataException("Ancoraggio SDR fallito: luminanza Bianco 100% non valida (" + wRead.XYZ.Y.ToString("F3", CultureInfo.InvariantCulture) + " nit).");
                }

                int nB = 0;
                double bSigma = double.NaN;
                if (includeBlack) {
                    CurrentPatchIndex = 2;
                    int targetNB = fast1x ? 1 : C.RepeatsFor(0.0);
                    Patch blackPatch = Patterns.Gray(C, 0);
                    var bSamples = new List<V>();
                    while (true) {
                        string failure = "XYZ non validi o luminanza del nero fuori intervallo.";
                        if (Display != null) Display(blackPatch);
                        var bWatch = Stopwatch.StartNew();
                        for (int i = 0; i < targetNB; i++) {
                            Stop.ThrowIfCancellationRequested();
                            double preMean, preSig;
                            ComputeRunningYStats(bSamples, out preMean, out preSig);
                            EmitReplica("Ancoraggio", "Nero 0%", 2, 2, i + 1, targetNB,
                                bWatch.Elapsed.TotalSeconds, preMean, preSig, 0, 0);
                            try {
                                string bLbl = string.Format(CultureInfo.InvariantCulture, "replica {0}/{1} su Ancoraggio Nero 0%", i + 1, targetNB);
                                V bx = ReadWithPatchBudget(blackPatch, bWatch, patchLimitMs, bLbl);
                            if (Reading.ValidXYZ(bx) && bx.Y < C.Ceiling && bx.Y < C.EffectiveWhite * 0.15) {
                                    bSamples.Add(bx);
                                    if (Log != null) Log(string.Format(CultureInfo.InvariantCulture,
                                        "Nero 0% · replica {0} · XYZ {1:R} {2:R} {3:R}", i + 1, bx.X, bx.Y, bx.Z));
                                }
                            } catch (OperationCanceledException) {
                                throw;
                            } catch (InvalidOperationException) {
                                // Never swallow confirmed LUT interference or hard safety abort!
                                throw;
                            } catch (TimeoutException ex) {
                                failure = ex.Message;
                                break;
                            } catch (IOException ex) {
                                failure = ex.Message;
                            } catch (InvalidDataException ex) {
                                failure = ex.Message;
                            }
                            double curMean, curSig;
                            ComputeRunningYStats(bSamples, out curMean, out curSig);
                            EmitReplica("Ancoraggio", "Nero 0%", 2, 2, i + 1, targetNB,
                                bWatch.Elapsed.TotalSeconds, curMean, curSig, 0, 0);
                        }
                        Stop.ThrowIfCancellationRequested();
                    if (bSamples.Count == targetNB) {
                        var check = new Reading(C, blackPatch, bSamples.ToArray(), "Ancoraggio");
                        if (check.IsPhotometricValid || check.Quality == ReadingQuality.BelowMeterFloor) {
                            C.BlackBelowFloor = check.Quality == ReadingQuality.BelowMeterFloor;
                            break;
                        }
                        failure = check.Flag;
                    }
                    bSamples.Clear(); // Never mix attempts or accept a partial set after timeout.
                        var choice = OnMissingBlack == null ? BlackFailureAction.Abort : OnMissingBlack(failure);
                        Stop.ThrowIfCancellationRequested();
                        if (choice == BlackFailureAction.Retry) continue;
                        if (choice == BlackFailureAction.UseReference) {
                            C.BlackFallback = true;
                            if (Log != null) Log("Nero non acquisito. Sostituzione autorizzata · " + failure);
                            break;
                        }
                        C.ClearSdrAnchor();
                        ClearAnchorCache();
                        throw new InvalidDataException("Nessuna lettura valida del nero. " + failure);
                    }
                    nB = bSamples.Count;
                    if (bSamples.Count > 0) {
                        V bAvg = bSamples.Aggregate(new V(), (a, b) => a + b) * (1.0 / bSamples.Count);
                        C.MeasuredBlack = bAvg.Y;
                        if (bSamples.Count >= 2) {
                            double ss = 0.0;
                            foreach (var bx in bSamples) { double d = bx.Y - bAvg.Y; ss += d * d; }
                            bSigma = Math.Sqrt(ss / (bSamples.Count - 1));
                            if (bSigma > Math.Max(0.02, 0.25 * bAvg.Y) && Log != null) {
                                Log(string.Format(CultureInfo.InvariantCulture,
                                    "ATTENZIONE · Nero 0% rumoroso (media={0:F4} nit, σ={1:F4} nit su {2} letture)", bAvg.Y, bSigma, nB));
                            }
                        }
                        if (!forceStrict) {
                            var bCheck = new Reading(C, blackPatch, bSamples.ToArray(), "Ancoraggio");
                            if (bCheck.IsPhotometricValid || bCheck.Quality == ReadingQuality.BelowMeterFloor) {
                                anchorCacheGamma = C.EffectiveGamma;
                                anchorRawCache[AnchorCacheKey(blackPatch)] = bSamples.ToArray();
                            }
                        }
                    }
                }
                if (Log != null) {
                    Log("Riferimento nero SDR · " + C.BlackReferenceLabel +
                        (C.MeasuredBlack < C.Floor ? " · Y misurata sotto soglia. Contrasto indicativo, dipendente dal pattern e dal FALD." : ""));
                    string bSigTxt = double.IsNaN(bSigma) ? "" : (", σ=" + bSigma.ToString("F4", CultureInfo.InvariantCulture));
                    Log(string.Format(CultureInfo.InvariantCulture,
                        "Ancoraggio SDR Relative Y · Bianco = {0:F2} nit ({1}x, σ={2:F3}) · Nero = {3:F4} nit ({4}x{5})",
                        C.EffectiveWhite, wRaw != null ? wRaw.Length : nW, wRead.Sigma, C.EffectiveBlack, nB, bSigTxt));
                }
            } catch {
                ClearAnchorCache();
                C.ClearSdrAnchor();
                throw;
            } finally {
                CurrentPatchIndex = prevIdx;
                TotalPatchCount = prevTot;
            }
        }

        void VerifySignalBetweenStages(string stageLabel) {
            if (CheckSignalHealth == null) return;
            string issue = CheckSignalHealth();
            if (!string.IsNullOrEmpty(issue)) {
                if (Log != null) Log("Controllo segnale (" + stageLabel + "): " + issue);
                throw new InvalidOperationException("Segnale video alterato durante " + stageLabel + ": " + issue);
            }
        }

        double Score(List<Patch> seq, string phase, out List<Reading> readings) {
            readings = new List<Reading>(seq.Count);
            double cost = 0.0;
            double noise = 0.0;
            double hdrMaxOp = Math.Max(205.0, Math.Min(C.Ceiling * 1.05, Math.Max(C.HdrLinearPeak, C.HdrDiffuseWhite * 1.05)));
            TotalPatchCount = seq.Count;
            for (int i = 0; i < seq.Count; i++) {
                Patch p = seq[i];
                CurrentPatchIndex = i + 1;
                if (C.IsHdr10 && p.Linear.Max > hdrMaxOp) {
                    throw new InvalidOperationException("Fuori regione PQ operativa (>" + hdrMaxOp.ToString("0", CultureInfo.InvariantCulture) + " nit)");
                }
                // AutoCal ALWAYS forces strict multi-sample verification (never Fast1x, never anchor cache reuse!)
                var r = SampleCore(p, phase, true, false, true, false);
                if (!r.IsAutoCalValid) {
                    string reason = !string.IsNullOrEmpty(r.Flag) ? r.Flag : r.Quality.ToString();
                    throw new InvalidDataException(reason + " · correzione annullata");
                }
                readings.Add(r);
                cost += r.Delta * r.Delta;
                noise += r.Noise * r.Noise;
            }
            floor = Math.Max(C.Hdr ? 0.04 : 0.015, Math.Sqrt(noise / seq.Count) * 0.55);
            return Math.Sqrt(cost / seq.Count);
        }

        internal bool TryScoreCandidate(List<Patch> seq, string phase, out double score, out List<Reading> readings) {
            score = double.NaN;
            readings = new List<Reading>(seq.Count);
            double cost = 0.0;
            double noise = 0.0;
            double hdrMaxOp = Math.Max(205.0, Math.Min(C.Ceiling * 1.05, Math.Max(C.HdrLinearPeak, C.HdrDiffuseWhite * 1.05)));
            TotalPatchCount = seq.Count;
            for (int i = 0; i < seq.Count; i++) {
                Patch p = seq[i];
                CurrentPatchIndex = i + 1;
                if (C.IsHdr10 && p.Linear.Max > hdrMaxOp) {
                    throw new InvalidOperationException("Fuori regione PQ operativa (>" + hdrMaxOp.ToString("0", CultureInfo.InvariantCulture) + " nit)");
                }
                var r = SampleCore(p, phase, true, false, false, true);
                if (r.Quality == ReadingQuality.Unstable) {
                    UnstableCandidateDrops++;
                    consecutiveCandidateDrops++;
                    if (Log != null) {
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "Prova candidata scartata per lettura instabile su {0} (σ={1:F3} nit, noise={2:F2} ΔE · scarto consecutivo {3}/{4})",
                            p.Name, r.Sigma, r.Noise, consecutiveCandidateDrops, Math.Max(1, MaxConsecutiveCandidateDrops)));
                    }
                    if (consecutiveCandidateDrops >= Math.Max(1, MaxConsecutiveCandidateDrops)) {
                        throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                            "Troppi patch candidati consecutivamente instabili ({0}) su {1} (σ={2:F3} nit, noise={3:F2} ΔE). Verifica sonda/FALD o Attesa (ms).",
                            consecutiveCandidateDrops, p.Name, r.Sigma, r.Noise));
                    }
                    return false;
                }
                if (!r.IsAutoCalValid) {
                    string reason = !string.IsNullOrEmpty(r.Flag) ? r.Flag : r.Quality.ToString();
                    throw new InvalidDataException(reason + " · correzione annullata");
                }
                readings.Add(r);
                cost += r.Delta * r.Delta;
                noise += r.Noise * r.Noise;
            }
            consecutiveCandidateDrops = 0;
            floor = Math.Max(C.Hdr ? 0.04 : 0.015, Math.Sqrt(noise / seq.Count) * 0.55);
            score = Math.Sqrt(cost / seq.Count);
            return true;
        }

        double Score(List<Patch> seq, string phase) {
            List<Reading> unused;
            return Score(seq, phase, out unused);
        }

        void EmitProgress(string stage, string detail, int sIdx, int sCount, double currentRms, string metricLabel = "RMS") {
            if (Progress == null) return;
            Progress(new CalibrationProgress {
                Stage = stage,
                Detail = detail,
                StageIndex = sIdx,
                StageCount = sCount,
                Trials = Trials,
                Limit = C.Limit,
                PatchReads = PatchReads,
                BeforeRms = Before,
                CurrentRms = currentRms,
                CurrentMetricLabel = metricLabel
            });
        }

        // Fast 1D stepped/bisection search on ONLY the local anchor patches relevant to control `idx`.
        // Respects per-stage trial cap (`stageLimit`) so no single stage can starve subsequent stages.
        internal static bool Improves(double baseline, double baseNoise, double trial, double trialNoise) {
            return trial + Math.Max(baseNoise, trialNoise) < baseline;
        }

        double OptimizeControl(
            Transaction tx, IControls tv, int[] state, int idx,
            List<Patch> anchors, int initialStep, int preferredSign,
            string stageName, int stageIdx, int stageCount, double currentScore, int stageLimit) {

            int step = Math.Min(initialStep, Math.Max(1, (tv.MaxBound(idx) - tv.MinBound(idx)) / 2));
            double best = currentScore;
            int minB = tv.MinBound(idx);
            int maxB = tv.MaxBound(idx);
            int lastDir = 0;
            double stopTol = C.Hdr ? 0.35 : 0.15;

            while (step >= 1 && Trials < stageLimit && Trials < C.Limit && best > stopTol) {
                Stop.ThrowIfCancellationRequested();
                int start = state[idx];
                double baseline = best;
                double baseFloor = floor, bestFloor = floor;
                int bestVal = start;
                double bestTrialScore = baseline;
                int applied = start;
                int[] signs = preferredSign < 0 ? new[] { -1, 1 } : new[] { 1, -1 };

                foreach (int sign in signs) {
                    if (Trials >= stageLimit || Trials >= C.Limit) break;
                    int trial = (int)Science.Clamp(start + sign * step, minB, maxB);
                    if (trial == start) continue;
                    tx.Set(idx, trial);
                    applied = trial;
                    double sc;
                    List<Reading> unusedCand;
                    if (!TryScoreCandidate(anchors, "Prova " + (++Trials), out sc, out unusedCand)) {
                        tx.Set(idx, start);
                        applied = start;
                        continue;
                    }
                    if (Improves(baseline, baseFloor, sc, floor) && sc < bestTrialScore) {
                        bestTrialScore = sc;
                        bestFloor = floor;
                        bestVal = trial;
                    }
                    // Restore before testing another direction, but do not bounce a clear winner.
                    if (bestVal == trial && bestTrialScore < baseline * 0.92) break;
                    tx.Set(idx, start);
                    applied = start;
                }

                floor = bestFloor; // A rejected probe must not set the noise of the retained score.
                int move = Math.Sign(bestVal - start);
                if (move != 0) {
                    if (applied != bestVal) tx.Set(idx, bestVal);
                    state[idx] = bestVal;
                    best = bestTrialScore;
                    preferredSign = move;
                    EmitProgress(stageName, VirtualTv.Label(idx) + " = " + bestVal, stageIdx, stageCount, best);
                    if (lastDir != 0 && move * lastDir < 0) step = Math.Max(1, step / 2);
                    lastDir = move;
                } else {
                    if (step == 1) break;
                    step = Math.Max(1, step / 2);
                }
            }
            return best;
        }

        double OptimizeControlPhotometric(
            Transaction tx, IControls tv, int[] state, int idx,
            List<Patch> anchors, int initialStep, int preferredSign,
            string stageName, int stageIdx, int stageCount, double currentPhotoPct, double currentPhotoFloor,
            double baselineMaxUvMilli, int stageLimit) {

            int step = Math.Min(initialStep, Math.Max(1, (tv.MaxBound(idx) - tv.MinBound(idx)) / 2));
            double best = currentPhotoPct;
            double curFloor = currentPhotoFloor;
            int minB = tv.MinBound(idx);
            int maxB = tv.MaxBound(idx);
            int lastDir = 0;
            double stopTol = C.Hdr ? 1.0 : 0.45; // % RMS luminance error

            while (step >= 1 && Trials < stageLimit && Trials < C.Limit && best > stopTol) {
                Stop.ThrowIfCancellationRequested();
                int start = state[idx];
                double baseline = best;
                double baseFloor = curFloor, bestFloor = curFloor;
                int bestVal = start;
                double bestTrialScore = baseline;
                int applied = start;
                int[] signs = preferredSign < 0 ? new[] { -1, 1 } : new[] { 1, -1 };

                foreach (int sign in signs) {
                    if (Trials >= stageLimit || Trials >= C.Limit) break;
                    int trial = (int)Science.Clamp(start + sign * step, minB, maxB);
                    if (trial == start) continue;
                    tx.Set(idx, trial);
                    applied = trial;
                    double unusedDe;
                    List<Reading> candReads;
                    if (!TryScoreCandidate(anchors, "Prova " + (++Trials), out unusedDe, out candReads)) {
                        tx.Set(idx, start);
                        applied = start;
                        continue;
                    }
                    double trialPhotoFloor;
                    double trialMaxUv;
                    double trialPhoto = EvaluatePhotometricScore(candReads, out trialPhotoFloor, out trialMaxUv);
                    // Pure photometric EOTF objective with chromaticity sanity veto (never trade tint for Y)
                    bool chromaSafe = double.IsNaN(trialMaxUv) || double.IsNaN(baselineMaxUvMilli) || trialMaxUv <= Math.Max(baselineMaxUvMilli + 3.0, 5.0);
                    if (chromaSafe && Improves(baseline, baseFloor, trialPhoto, trialPhotoFloor) && trialPhoto < bestTrialScore) {
                        bestTrialScore = trialPhoto;
                        bestFloor = trialPhotoFloor;
                        bestVal = trial;
                    }
                    if (bestVal == trial && bestTrialScore < baseline * 0.90) break;
                    tx.Set(idx, start);
                    applied = start;
                }

                curFloor = bestFloor;
                int move = Math.Sign(bestVal - start);
                if (move != 0) {
                    if (applied != bestVal) tx.Set(idx, bestVal);
                    state[idx] = bestVal;
                    best = bestTrialScore;
                    preferredSign = move;
                    EmitProgress(stageName, VirtualTv.Label(idx) + " = " + bestVal + " (EOTF " + best.ToString("F2", CultureInfo.InvariantCulture) + "%)", stageIdx, stageCount, best, "EOTF%");
                    if (lastDir != 0 && move * lastDir < 0) step = Math.Max(1, step / 2);
                    lastDir = move;
                } else {
                    if (step == 1) break;
                    step = Math.Max(1, step / 2);
                }
            }
            return best;
        }

        static double EvaluatePhotometricScore(List<Reading> reads, out double photoFloorPct, out double maxUvMilli) {
            double sqErr = 0.0;
            double sqNoise = 0.0;
            maxUvMilli = 0.0;
            int n = 0;
            foreach (var r in reads) {
                if (r == null || double.IsNaN(r.Relative)) continue;
                sqErr += r.Relative * r.Relative;
                double relSig = r.P.Target.Y > 0.0 ? 100.0 * r.Sigma / r.P.Target.Y : 0.0;
                sqNoise += relSig * relSig;
                if (!double.IsNaN(r.UV.X) && !double.IsNaN(r.TargetUV.X)) {
                    double uv = 1000.0 * (r.UV - r.TargetUV).Norm;
                    if (uv > maxUvMilli) maxUvMilli = uv;
                }
                n++;
            }
            if (n == 0) {
                photoFloorPct = 0.5;
                maxUvMilli = double.NaN;
                return double.NaN;
            }
            photoFloorPct = Math.Max(0.25, Math.Sqrt(sqNoise / n) * 1.15);
            return Math.Sqrt(sqErr / n);
        }

        public void AnchorHlg(bool includeBlack = true, bool forceStrict = false) {
            if (!C.IsHlg || Meter == null) return;
            EnsureAnchorCacheGammaValid();
            int prevIdx = CurrentPatchIndex, prevTot = TotalPatchCount;
            TotalPatchCount = includeBlack && !C.OverrideHlgBlack ? 2 : 1;
            try {
                Stop.ThrowIfCancellationRequested();
                CurrentPatchIndex = 1;
                var whitePatch = Patterns.GrayHlg(C, 100);
                var wRead = SampleCore(whitePatch, "Ancoraggio HLG", forceStrict, false, true, false);
                if (whitePatch.Hot(C) && CoolDown != null) CoolDown();
                if (!wRead.IsPhotometricValid || wRead.XYZ.Y <= 5.0 || double.IsNaN(wRead.XYZ.Y) || double.IsInfinity(wRead.XYZ.Y)) {
                    throw new InvalidDataException("Ancoraggio HLG fallito: picco 100% non valido (" + wRead.Flag + ").");
                }
                C.HlgMeasuredWhite = wRead.XYZ.Y;
                C.HlgBlackFallback = false;
                C.HlgBlackBelowFloor = false;

                if (includeBlack && !C.OverrideHlgBlack) {
                    CurrentPatchIndex = 2;
                    var blackPatch = Patterns.GrayHlg(C, 0);
                    int targetNB = C.Strategy == AcquisitionStrategy.Fast1x ? 1 : C.RepeatsFor(0.0);
                    int patchLimitMs = Math.Max(30, C.PatchTimeoutSec) * 1000;
                    while (true) {
                        string failure = "XYZ non validi o luminanza del nero HLG fuori intervallo.";
                        if (Display != null) Display(blackPatch);
                        var bWatch = Stopwatch.StartNew();
                        var bSamples = new List<V>();
                        for (int i = 0; i < targetNB; i++) {
                            Stop.ThrowIfCancellationRequested();
                            try {
                                V bx = ReadWithPatchBudget(blackPatch, bWatch, patchLimitMs, "nero HLG");
                                if (Reading.ValidXYZ(bx) && bx.Y < C.Ceiling && bx.Y < C.EffectiveHlgWhite * 0.15) {
                                    bSamples.Add(bx);
                                }
                            } catch (OperationCanceledException) { throw; }
                            catch (InvalidOperationException) { throw; }
                            catch (Exception ex) { failure = ex.Message; break; }
                        }
                        if (bSamples.Count == targetNB) {
                            var check = new Reading(C, blackPatch, bSamples.ToArray(), "Ancoraggio HLG");
                            if (check.IsPhotometricValid || check.Quality == ReadingQuality.BelowMeterFloor) {
                                C.HlgMeasuredBlack = bSamples.Average(v => v.Y);
                                C.HlgBlackBelowFloor = check.Quality == ReadingQuality.BelowMeterFloor;
                                break;
                            }
                            failure = check.Flag;
                        }
                        var choice = OnMissingBlack == null ? BlackFailureAction.Abort : OnMissingBlack(failure);
                        Stop.ThrowIfCancellationRequested();
                        if (choice == BlackFailureAction.Retry) continue;
                        if (choice == BlackFailureAction.UseReference) {
                            C.HlgBlackFallback = true;
                            C.HlgMeasuredBlack = double.NaN;
                            break;
                        }
                        C.ClearHlgAnchor();
                        throw new InvalidDataException("Nessuna lettura valida del nero HLG. " + failure);
                    }
                }
                if (Log != null) {
                    Log(string.Format(CultureInfo.InvariantCulture,
                        "Ancoraggio HLG · Lw = {0:F2} nit · Lb = {1:F4} nit · γ = {2:F3}",
                        C.EffectiveHlgWhite, C.EffectiveHlgBlack, C.EffectiveHlgGamma));
                }
            } catch {
                C.ClearHlgAnchor();
                throw;
            } finally {
                CurrentPatchIndex = prevIdx;
                TotalPatchCount = prevTot;
            }
        }

        public PhotometricAnchor MeasureHdr10Anchor(bool includePeak = true, bool includeBlack = false) {
            if (!C.IsHdr10 || Meter == null) return PhotometricAnchor.FromSetup(C, false);
            var refPatch = Patterns.Gray(C, C.HdrDiffuseWhite);
            var refRead = SampleCore(refPatch, "Ancoraggio HDR10", true, false, true, false);
            if (!refRead.IsPhotometricValid || refRead.XYZ.Y <= 5.0 || double.IsNaN(refRead.XYZ.Y)) {
                throw new InvalidDataException("Ancoraggio HDR10 non valido su diffuso " + C.HdrDiffuseWhite + " nit (" + refRead.Flag + ").");
            }
            double peakY = double.NaN;
            if (includePeak) {
                double peakTarget = Math.Min(1000.0, Math.Max(C.HdrDiffuseWhite, C.Ceiling * 0.85));
                var peakPatch = Patterns.Gray(C, peakTarget);
                var peakRead = SampleCore(peakPatch, "Ancoraggio HDR10 Picco", true, false, true, false);
                if (peakPatch.Hot(C) && CoolDown != null) CoolDown();
                if (peakRead.IsPhotometricValid && peakRead.XYZ.Y > 5.0) peakY = peakRead.XYZ.Y;
            }
            double blackY = 0.0;
            bool blackMeasured = false;
            bool blackBelow = false;
            if (includeBlack) {
                var bRead = SampleCore(Patterns.Gray(C, 0), "Ancoraggio HDR10 Nero", true, false, true, false);
                if ((bRead.IsPhotometricValid || bRead.Quality == ReadingQuality.BelowMeterFloor) && bRead.XYZ.Y >= 0.0 && bRead.XYZ.Y < refRead.XYZ.Y * 0.15) {
                    blackY = bRead.XYZ.Y;
                    blackMeasured = true;
                    blackBelow = bRead.Quality == ReadingQuality.BelowMeterFloor;
                }
            }
            return new PhotometricAnchor {
                White = refRead.XYZ.Y,
                PeakNit = peakY,
                Black = blackY,
                BlackMeasured = blackMeasured,
                BlackBelowFloor = blackBelow,
                BlackFallback = false
            };
        }

        internal PhotometricAnchor MeasurePostAnchor(PhotometricAnchor preAnchor, bool measurePostBlack) {
            if (C.IsHlg && Meter != null) {
                var wPatch = Patterns.GrayHlg(C, 100);
                var hRead = SampleCore(wPatch, "Ancoraggio Post HLG", true, false, true, false);
                if (wPatch.Hot(C) && CoolDown != null) CoolDown();
                if (!hRead.IsPhotometricValid || hRead.XYZ.Y <= 5.0 || double.IsNaN(hRead.XYZ.Y)) {
                    throw new InvalidDataException("Ri-ancoraggio HLG Lw post-calibrazione non valido (" + hRead.Flag + ").");
                }
                double hPostWhite = hRead.XYZ.Y;
                double hPostBlack = preAnchor != null ? preAnchor.Black : C.EffectiveHlgBlack;
                bool hBlackMeasured = false;
                bool hBlackBelow = preAnchor != null && preAnchor.BlackBelowFloor;
                bool hBlackFallback = preAnchor != null && preAnchor.BlackFallback;
                if (measurePostBlack && !C.OverrideHlgBlack && !C.HlgBlackFallback) {
                    var bRead = SampleCore(Patterns.GrayHlg(C, 0), "Ancoraggio Post HLG", true, false, true, false);
                    if ((bRead.IsPhotometricValid || bRead.Quality == ReadingQuality.BelowMeterFloor)
                        && bRead.XYZ.Y >= 0.0 && bRead.XYZ.Y < hPostWhite * 0.15) {
                        hPostBlack = bRead.XYZ.Y;
                        hBlackMeasured = true;
                        hBlackBelow = bRead.Quality == ReadingQuality.BelowMeterFloor;
                        hBlackFallback = false;
                    }
                }
                return new PhotometricAnchor {
                    White = hPostWhite,
                    PeakNit = hPostWhite,
                    Black = hPostBlack,
                    BlackMeasured = hBlackMeasured,
                    BlackBelowFloor = hBlackBelow,
                    BlackFallback = hBlackFallback
                };
            }
            if (C.IsHdr10 && Meter != null) {
                return MeasureHdr10Anchor(preAnchor != null && !double.IsNaN(preAnchor.PeakNit), measurePostBlack);
            }
            if (C.Hdr || !C.RelativeSdr || Meter == null) {
                return PhotometricAnchor.FromSetup(C, false);
            }
            // Measure W_post (100% IRE) strictly WITHOUT mutating frozen C.MeasuredWhite (W_0)!
            var whitePatch = Patterns.Gray(C, 100);
            var wRead = SampleCore(whitePatch, "Ancoraggio Post", true, false, true, false);
            if (!wRead.IsPhotometricValid || wRead.XYZ.Y <= 5.0 || double.IsNaN(wRead.XYZ.Y)) {
                throw new InvalidDataException("Ri-ancoraggio Bianco 100% post-calibrazione non valido (" + wRead.Flag + ").");
            }
            double postWhite = wRead.XYZ.Y;
            double postBlack = preAnchor != null ? preAnchor.Black : C.EffectiveBlack;
            bool blackMeasured = false;
            bool blackBelow = preAnchor != null && preAnchor.BlackBelowFloor;
            bool blackFallback = preAnchor != null && preAnchor.BlackFallback;

            if (measurePostBlack && !C.OverrideSdrBlack && !C.BlackFallback) {
                var blackPatch = Patterns.Gray(C, 0);
                var bRead = SampleCore(blackPatch, "Ancoraggio Post", true, false, true, false);
                if ((bRead.IsPhotometricValid || bRead.Quality == ReadingQuality.BelowMeterFloor)
                    && bRead.XYZ.Y >= 0.0 && bRead.XYZ.Y < postWhite * 0.15) {
                    postBlack = bRead.XYZ.Y;
                    blackMeasured = true;
                    blackBelow = bRead.Quality == ReadingQuality.BelowMeterFloor;
                    blackFallback = false;
                }
            }
            return new PhotometricAnchor {
                White = postWhite,
                Black = postBlack,
                BlackMeasured = blackMeasured,
                BlackBelowFloor = blackBelow,
                BlackFallback = blackFallback
            };
        }

        // Convenience overload for simulator tests
        public void Auto(VirtualTv tv, string file, bool dry) {
            var opts = new CalibrationOptions {
                RunEotf = true,
                RunWb2 = true,
                RunWb20 = C.Multipoint,
                RunCms = true,
                DryRun = dry
            };
            Auto((IControls)tv, file, opts);
        }

        // Staged Automatic Calibration Engine with balanced per-stage budgets:
        // Stage 1: EOTF / Gamma & Shadow Detail (4 gray anchors)
        // Stage 2: 2-Point White Balance (High/Low anchors with RGB balance direction hint)
        // Stage 3 (optional): 20-Point White Balance (single-patch per node, BEFORE CMS!)
        // Stage 4: 6-Axis CMS (75% stimulus / 75% saturation single-patch per axis)
        // Stage 5: Independent Pre/Post Verification + Automatic Rollback Gate
        public void Auto(IControls tv, string file, CalibrationOptions opts) {
            var session = tv as IVerifiedControlSession;
            if (tv != null && tv.IsRealHardware && session == null)
                throw new InvalidOperationException("Adattatore hardware privo di ripristino certificato.");
            try {
                using (session == null ? null : session.Operation()) {
                    AutoCore(tv, file, opts.Copy());
                    var continuity = tv as ICalibrationContinuity;
                    if (continuity != null) continuity.FinishSession();
                }
            } finally {
                nitClock = null;
                training = null;
                if (C != null) C.ActiveGoal = null;
            }
        }

        DisplayResponse NewResponse(IControls tv, Transaction tx, string context) {
            return new DisplayResponse {
                Hardware = tv.IsRealHardware, Context = context,
                BackupHash = tv is IVerifiedControlSession ? ((IVerifiedControlSession)tv).BackupIdentity : Backup.Fingerprint(context, tx.Original),
                ConditionsHash = Local.Hash(System.Text.Encoding.UTF8.GetBytes(C.AcquisitionKey()))
            };
        }

        static int[] ResponseLevels(CalibrationOptions opts) {
            return opts.MapExtended ? new[] {20, 30, 50, 80, 90, 100} : new[] {30, 80, 100};
        }

        ResponseAxis[] BindAxes(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, DisplayResponse map) {
            var axes = new List<ResponseAxis>();
            for (int i = 0; i < 6; i++) {
                int j = i;
                axes.Add(new ResponseAxis(VirtualTv.Label(j), state[j], tv.MinBound(j), tv.MaxBound(j),
                    2, value => { tx.Set(j, value); state[j] = value; }));
            }
            if (opts.MapPanelLight) {
                var provider = tv as IPanelLightProbe;
                var light = provider == null ? null : provider.BindPanelLight();
                if (light != null) {
                    probeLight = light.Center;
                    axes.Add(new ResponseAxis(light.Id, light.Center, light.Min, light.Max, 1,
                        v => { light.Set(v); probeLight = v; }));
                }
                else map.Skipped.Add("Backlight");
            }
            return axes.ToArray();
        }

        void AcquireResponse(DisplayResponse map, Transaction tx, ResponseAxis[] axes, int[] levels) {
            try {
                string[] pair = new[] {2,5,0,3,1,4}.Where(i => axes[i].Radius > 0).Take(2).Select(i => axes[i].Id).ToArray();
                map.Acquire(axes, levels, pair,
                    (name, level) => {
                        if (level == levels[0]) {
                            VerifySignalBetweenStages("Mappa " + name);
                            if (Log != null) Log("Mappa · " + name);
                        }
                        var r = SampleCore(Patterns.Gray(C, level), "Mappa " + name, true, false, true, false);
                        return ResponsePoint.From(level, r);
                    }, (n, count, label) => {
                        CurrentPatchIndex = n;
                        TotalPatchCount = count;
                        EmitProgress("Mappa SDR", label, n, count, n, "patch");
                    }, Stop, Learning != null && levels.Length > 3 && axes.Count(a => a.Radius > 0) >= 4);
                if (Learning != null) {
                    var readings = Learning.Samples.Where(x => x.Phase.StartsWith("Mappa ")).ToList();
                    if (readings.Count > 0) SessionNote(string.Format(CultureInfo.InvariantCulture,
                        "Mappe WB2 · {0} patch in {1:F0} s di acquisizione. Stima prossima mappa simile {2:F1} min più comandi TV.",
                        readings.Count,readings.Sum(x => x.Seconds),readings.Average(x => x.Seconds) *
                        (map.Scans.Count*levels.Length)/60));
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

        void MapDisplay(IControls tv, Transaction tx, CalibrationOptions opts, string context) {
            var map = LastResponse = NewResponse(tv, tx, context);
            try {
                var axes = BindAxes(tv, tx, opts, (int[])tx.Original.Clone(), map);
                AcquireResponse(map, tx, axes, ResponseLevels(opts));
            } finally {
                try {
                    if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
                    EmitProgress("Ripristino TV", "Verifica dello stato originale", 1, 1, 0);
                } finally {
                    tx.TryRestoreSafe(tx.Original);
                    map.Restored = tx.LastRestoreCertified;
                    if (!map.Restored)
                        throw new IOException("Rollback NON certificato. Verificare il registro e il backup della sessione.");
                }
            }
        }

        void RunEotfStage(IControls tv, Transaction tx, int[] state, int stage, int stages, int lim) {
            var eotfAnchors = C.Hdr
                ? new List<Patch> { Patterns.Gray(C, 2), Patterns.Gray(C, 15), Patterns.Gray(C, 60), Patterns.Gray(C, 160) }
                : new List<Patch> { Patterns.Gray(C, 10), Patterns.Gray(C, 30), Patterns.Gray(C, 60), Patterns.Gray(C, 90) };
            List<Reading> eotfBase;
            Score(eotfAnchors, "Base", out eotfBase);
            double eotfFloor, eotfBaseUv;
            double eotfScore = EvaluatePhotometricScore(eotfBase, out eotfFloor, out eotfBaseUv);
            double meanRel = eotfBase.Average(r => r.Relative);
            double lowRel = eotfBase.Take(2).Average(r => r.Relative);
            // Positive meanRel (too bright) -> increase gamma (+1), decrease shadow detail (-1); negative (too dark) -> opposite
            int gammaHint = meanRel >= 0.0 ? 1 : -1;
            int shadowHint = lowRel >= 0.0 ? -1 : 1;
            EmitProgress("Fase · EOTF e Ombre", "Calibrazione fotometrica EOTF", stage, stages, eotfScore, "EOTF%");
            eotfScore = OptimizeControlPhotometric(tx, tv, state, 6, eotfAnchors, 2, gammaHint,
                "Fase · EOTF e Ombre", stage, stages, eotfScore, eotfFloor, eotfBaseUv, lim);
            // Refresh photometric baseline before shadow detail control
            Score(eotfAnchors, "Base", out eotfBase);
            eotfScore = EvaluatePhotometricScore(eotfBase, out eotfFloor, out eotfBaseUv);
            lowRel = eotfBase.Take(2).Average(r => r.Relative);
            shadowHint = lowRel >= 0.0 ? -1 : 1;
            OptimizeControlPhotometric(tx, tv, state, 7, eotfAnchors, 2, shadowHint,
                "Fase · EOTF e Ombre", stage, stages, eotfScore, eotfFloor, eotfBaseUv, lim);
        }

        void AutoCore(IControls tv, string file, CalibrationOptions opts) {
            if (C.Repeat < 2) throw new InvalidOperationException("La calibrazione automatica richiede almeno 2 repliche per stimare il rumore.");
            if (tv == null) throw new ArgumentNullException("tv");
            if (C.Hardware != tv.IsRealHardware || (tv.IsRealHardware && (C.PatternOnly || Meter == null || Meter is VirtualTv))) throw new InvalidOperationException("Controllore non corrispondente all'hardware.");
            C.ValidateSdrReference();

            Trials = 0;
            PatchReads = 0;
            UnstableCandidateDrops = 0;
            consecutiveCandidateDrops = 0;
            Accepted = false;
            NoChangesApplied = false;
            PreAnchor = null;
            PostAnchor = null;
            LastPhotometricDecomposition = null;
            LastDomainVerification = null;
            LastResponse = null;
            LastJoint = null;
            LastWb20 = null;
            LastNitRun = null;
            LastCms = null;
            Learning = null;
            if (opts.JointSession) {
                if (opts.Iterations == null) {
                    opts.Iterations = new AdioIterations();
                    if (opts.Nits != null) {
                        opts.Iterations.Minutes = opts.Nits.Minutes;
                    }
                }
                opts.Iterations = opts.Iterations.Snapshot();
                if (opts.Nits != null) {
                    opts.Nits = opts.Nits.Copy();
                    opts.Nits.Minutes = opts.Iterations.Minutes;
                }
            }
            if (opts.JointColor && opts.Cms22 == null) opts.Cms22 = new CmsPolicy();
            if (opts.Cms22 != null) {
                if (!opts.JointColor || opts.Nits != null || opts.DomainGate != null || opts.AdioGuards != null || opts.EnforceDomainGate)
                    throw new InvalidOperationException("CMS 2.2 richiede la propria politica di verifica e luce fissa.");
                opts.Cms22 = opts.Cms22.Snapshot();
            }
            opts.ValidateWb22(C);
            bool hdrJointWb2Only = C.IsHdr && opts.UseJointWb2 && opts.RunWb2 && !opts.RunCms && !opts.RunWb20 &&
                !opts.UseJointWb20 && !opts.RunEotf && !opts.MapResponse && !opts.LightOnly && !opts.JointCmsOnly && !opts.ProbeCurve;
            if ((opts.JointSession && (opts.MapResponse || (C.Hdr && !hdrJointWb2Only))) ||
                (opts.LightOnly && (opts.RunWb2 || opts.RunCms || opts.RunEotf || opts.RunWb20 || opts.Nits == null)) ||
                (opts.JointCmsOnly && (opts.RunWb2 || !opts.RunCms || opts.UseJointWb2 || opts.UseJointWb20 || opts.RunWb20 || opts.RunEotf)) ||
                (opts.ProbeCurve && (!opts.RunEotf || !opts.CurveOnly || !opts.DryRun)) ||
                (opts.MapPanelLight && !opts.MapResponse) || (opts.Nits != null && !opts.LightOnly))
                throw new InvalidOperationException("Combinazione di stadi ADIO non valida.");
            if (opts.JointColor && C.Limit < opts.MinimumCmsTrials)
                throw new InvalidOperationException(JointCms.BudgetMessage(opts.MinimumCmsTrials));
            if (opts.AskBeforeKeep && (ConfirmKeep == null || opts.DryRun || opts.MapResponse))
                throw new InvalidOperationException("Conferma finale non disponibile.");
            if (opts.Nits != null) {
                opts.Nits.Validate(C);
                if (!opts.LightOnly || opts.MapPanelLight || !(tv is ITargetPanelLight) || opts.AdioGuards != null ||
                    opts.DomainGate != null || C.Limit < 15)
                    throw new InvalidOperationException("Il target in nit richiede ADIO 2.2 SDR, controllo luce dedicato, almeno 15 prove e guardie standard.");
            }
            if (opts.UseJointWb2 && (opts.MapResponse || !opts.RunWb2 || (C.IsSdr && (opts.Wb2HighIreSdr != 80 || opts.Wb2LowIreSdr != 30))))
                throw new InvalidOperationException("ADIO 2.2 richiede WB2 SDR 30/80 o HDR10/HLG WB2pt.");
            CandidateGate = null;
            ReviewDecision = null;
            if (opts.MapResponse && (C.Hdr || !opts.DryRun || !opts.RunWb2 || opts.RunCms || opts.RunEotf || opts.RunWb20))
                throw new InvalidOperationException("Mappa disponibile solo come sessione SDR WB2 separata con ripristino.");
            ClearAnchorCache(); // Never reuse pre-DDC cached readings during AutoCal!

            string expectedContext = tv.IsRealHardware ? tv.Context : C.Context;
            if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
            var tx = new Transaction(tv, expectedContext, file, Log, opts);
            if (opts.MapResponse) {
                MapDisplay(tv, tx, opts, expectedContext);
                return;
            }
            if (C.IsHlg && opts.JointSession) {
                EmitProgress("Ancoraggio HLG", "Misura picco Lw 100% e nero 0% HLG", 0, 5, 0);
                AnchorHlg(true, true);
                if (OnAnchorUpdated != null) OnAnchorUpdated(C.Clone());
                PreAnchor = PhotometricAnchor.FromSetup(C, !C.OverrideHlgBlack && !C.HlgBlackFallback && !double.IsNaN(C.HlgMeasuredBlack));
            } else if (C.IsHdr10 && opts.JointSession) {
                EmitProgress("Ancoraggio HDR10", "Misura ancora lineare BT.2408 e picco", 0, 5, 0);
                PreAnchor = MeasureHdr10Anchor(true, false);
            } else {
                if (!C.Hdr && C.RelativeSdr) {
                    EmitProgress("Ancoraggio SDR", "Misura bianco 100% e nero 0% reali (Relative Y)", 0, 5, 0);
                    AnchorSdr(true, true); // AutoCal always uses strict multi-sample anchor
                    C.ValidateSdrReference();
                    if (OnAnchorUpdated != null) OnAnchorUpdated(C.Clone());
                }
                PreAnchor = PhotometricAnchor.FromSetup(C, !C.Hdr && C.RelativeSdr && !C.OverrideSdrBlack && !C.BlackFallback && !double.IsNaN(C.MeasuredBlack));
            }
            if (opts.Nits != null) opts.Nits = opts.Nits.Resolve(C, PreAnchor.White);
            C.ActiveGoal = opts.Nits;
            C.ValidateSdrReference();
            if (opts.JointSession) StartLearning(tx, opts, expectedContext);
            var independent = (opts.UseJointWb2 && C.IsHdr)
                ? Patterns.Wb2BlindSeries(C, false)
                : Patterns.Fit(C, true, opts.UseJointWb20);
            if (opts.JointColor)
                for (int i = 0; i < 24; i++) independent.Add(Patterns.ColorCheckerPatch(C, i, C.ColorReferenceLevel));
            int[] state = tv.Snapshot();
            if (opts.UseJointWb20 && state.Length <= 26)
                throw new InvalidOperationException("WB20 ADIO 2.2 richiede Multipoint attivo (86 controlli).");
            bool doWb20 = opts.RunWb20 && state.Length > 26;
            int totalStages = (opts.RunEotf ? 1 : 0) + (opts.RunWb2 ? 1 : 0) +
                              (opts.RunCms ? 1 : 0) + (doWb20 ? 1 : 0) + 1;
            int currentStage = 0;

            // Reserve fair trial budgets per stage (EOTF -> WB 2pt -> WB 20pt -> CMS)
            // so WB 20pt finalizes grayscale BEFORE CMS without ever starving CMS!
            int capEotf = Math.Min(C.Limit, Math.Max(12, (int)(C.Limit * 0.14)));
            int capWb2  = Math.Min(C.Limit, capEotf + Math.Max(22, (int)(C.Limit * (doWb20 ? 0.22 : 0.34))));
            int capWb20 = doWb20 ? Math.Min(C.Limit, capWb2 + Math.Max(30, (int)(C.Limit * 0.30))) : capWb2;

            if (opts.JointColor) {
                int beforeCms = C.Limit - JointCms.SweepBudget;
                capWb2 = (doWb20 && opts.UseJointWb20 && opts.RunWb2) ? Math.Max(0, beforeCms - 8) : beforeCms;
                capWb20 = doWb20 && opts.UseJointWb20 ? beforeCms : Math.Min(capWb20, beforeCms);
            } else if (doWb20 && opts.UseJointWb20 && opts.RunWb2) {
                capWb2 = Math.Max(22, C.Limit - 8);
                capWb20 = C.Limit;
            }
            bool restoreFailedInTry = false;
            try {
                EmitProgress("Pre-Calibrazione", "Misura serie indipendente iniziale", 0, totalStages, 0);
                List<Reading> preIndep;
                Before = Score(independent, "Prima", out preIndep);
                double preFloor = floor;
                if (Log != null) Log(string.Format(CultureInfo.InvariantCulture, "Calibrazione a stadi avviata · RMS iniziale = {0:F4}", Before));

                if (opts.JointSession) {
                    searchMinutes = opts.Iterations.Minutes;
                    nitClock = Stopwatch.StartNew();
                }
                if (opts.LightOnly) StartNitCycle(tv, tx, opts, state, C.Limit);
                // ── STAGE 1: EOTF / Gamma & Shadow Detail (pure photometric objective + measured direction hint) ──
                if (opts.ProbeCurve) {
                    ProbeTone(tv, tx, state, ++currentStage, totalStages, capWb2);
                } else if (opts.RunEotf && Trials < C.Limit) {
                    VerifySignalBetweenStages("EOTF e Ombre");
                    currentStage++;
                    int lim = (!opts.RunWb2 && !opts.RunCms && !doWb20) ? C.Limit : capEotf;
                    RunEotfStage(tv, tx, state, currentStage, totalStages, lim);
                }

                // ── STAGE 2: 2-Point White Balance (High Gain / Low Offset) ──
                if (opts.RunWb2 && Trials < C.Limit) {
                    VerifySignalBetweenStages("WB 2 Punti");
                    currentStage++;
                    int lim = (!opts.RunCms && !doWb20) ? C.Limit : capWb2;
                    double hiIre = opts.Wb2HighIreSdr > 0.0 ? opts.Wb2HighIreSdr : 80.0;
                    double loIre = opts.Wb2LowIreSdr > 0.0 ? opts.Wb2LowIreSdr : 30.0;

                    if (opts.UseJointWb2) {
                        if (opts.AdioGuards != null) lim = Trials + Math.Min(lim - Trials, opts.AdioGuards.MaxPhysicalMoves);
                        RunWb22(tv, tx, opts, state, expectedContext, lim, currentStage, totalStages, new List<JointRun>());
                    } else {
                        var highPatch = new List<Patch> { C.Hdr ? Patterns.Gray(C, 100) : Patterns.Gray(C, hiIre) };
                        var lowPatch = new List<Patch> { C.Hdr ? Patterns.Gray(C, 10) : Patterns.Gray(C, loIre) };

                        for (int pass = 0; pass < 2 && Trials < lim; pass++) {
                            List<Reading> hiRead;
                            double hiScore = Score(highPatch, "Base", out hiRead);
                            EmitProgress("Fase · WB 2 Punti (Gain)", "Passata " + (pass + 1), currentStage, totalStages, hiScore);
                            V hiBal = hiRead[0].Balance;
                            int[] gainHints = { hiBal.X > 100 ? -1 : 1, hiBal.Y > 100 ? -1 : 1, hiBal.Z > 100 ? -1 : 1 };
                            for (int ch = 0; ch < 3 && Trials < lim; ch++) {
                                hiScore = OptimizeControl(tx, tv, state, ch, highPatch, pass == 0 ? 4 : 1, gainHints[ch],
                                    "Fase · WB 2 Punti (Gain)", currentStage, totalStages, hiScore, lim);
                            }

                            List<Reading> loRead;
                            double loScore = Score(lowPatch, "Base", out loRead);
                            EmitProgress("Fase · WB 2 Punti (Offset)", "Passata " + (pass + 1), currentStage, totalStages, loScore);
                            V loBal = loRead[0].Balance;
                            int[] offHints = { loBal.X > 100 ? -1 : 1, loBal.Y > 100 ? -1 : 1, loBal.Z > 100 ? -1 : 1 };
                            for (int ch = 0; ch < 3 && Trials < lim; ch++) {
                                loScore = OptimizeControl(tx, tv, state, 3 + ch, lowPatch, pass == 0 ? 4 : 1, offHints[ch],
                                    "Fase · WB 2 Punti (Offset)", currentStage, totalStages, loScore, lim);
                            }
                        }
                    }
                }

                // ── STAGE 3: 20-Point White Balance (Monotonic Sweep with Fresh Baseline, BEFORE CMS!) ──
                if (doWb20 && Trials < C.Limit) {
                    if (opts.UseJointWb20) {
                        VerifySignalBetweenStages("WB 20 Punti ADIO 2.2");
                        int lim = opts.RunCms ? capWb20 : C.Limit;
                        RunJointWb20(tv, tx, opts, state, ++currentStage, totalStages, lim);
                    } else {
                    VerifySignalBetweenStages("WB 20 Punti");
                    if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
                    tx.PrepareStage(true, false);
                    state = tv.Snapshot();
                    currentStage++;
                    int lim = opts.RunCms ? capWb20 : C.Limit;
                    double tol = C.Hdr ? 0.55 : 0.25;
                    var activeNodes = new List<Tuple<int, Patch, Reading>>();
                    // Dynamic HDR WB20 ceiling: bounded by probe Ceiling AND TV linear PQ knee (not hardcoded to 195 nit!)
                    double hdrWb20Cap = Math.Min(C.Ceiling * 0.92, C.HdrLinearPeak);
                    for (int node = 0; node < 20; node++) {
                        double ire = (node + 1) * 5.0;
                        Patch p = C.Hdr ? Patterns.GrayIre(C, ire) : Patterns.Gray(C, ire);
                        if (p.Target.Y < Math.Max(C.Floor * 1.5, 0.2)) continue;
                        if (p.Target.Y >= C.Ceiling * 0.92) continue;
                        if (C.Hdr && p.Linear.Max > hdrWb20Cap) continue;
                        List<Reading> rd;
                        Score(new List<Patch> { p }, "Base", out rd);
                        if (rd[0].Delta > tol) activeNodes.Add(Tuple.Create(node, p, rd[0]));
                    }
                    bool stateMutatedSinceSurvey = false;
                    foreach (var item in activeNodes.OrderBy(x => x.Item1)) {
                        if (Trials >= lim) break;
                        int node = item.Item1;
                        var single = new List<Patch> { item.Item2 };
                        Reading baseReading = item.Item3;
                        double sc = baseReading.Delta;
                        if (stateMutatedSinceSurvey) {
                            List<Reading> freshRd;
                            sc = Score(single, "Base", out freshRd);
                            baseReading = freshRd[0];
                            if (sc <= tol) continue;
                        } else {
                            floor = Math.Max(C.Hdr ? 0.04 : 0.015, baseReading.Noise * 0.55);
                        }
                        EmitProgress("Fase · WB 20 Punti", "Nodo " + ((node + 1) * 5) + "%", currentStage, totalStages, sc);
                        V bal = baseReading.Balance;
                        int[] hints = { bal.X > 100 ? -1 : 1, bal.Y > 100 ? -1 : 1, bal.Z > 100 ? -1 : 1 };
                        for (int ch = 0; ch < 3 && Trials < lim; ch++) {
                            int prevVal = state[26 + node * 3 + ch];
                            sc = OptimizeControl(tx, tv, state, 26 + node * 3 + ch, single, 2, hints[ch],
                                "Fase · WB 20 Punti", currentStage, totalStages, sc, lim);
                            if (state[26 + node * 3 + ch] != prevVal) stateMutatedSinceSurvey = true;
                        }
                    }
                    }
                }

                int cmsLimit = C.Limit;
                // ── STAGE 4: 6-Axis CMS (75% Stimulus / 75% Saturation, Single-Patch Per Axis!) ──
                if (opts.JointColor) {
                    RunJointCms(tv, tx, state, ++currentStage, totalStages, opts.Iterations, opts.Cms22);
                } else if (opts.RunCms && Trials < cmsLimit) {
                    VerifySignalBetweenStages("CMS 6 Assi");
                    if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
                    tx.PrepareStage(false, true);
                    state = tv.Snapshot();
                    currentStage++;
                    double tol = C.Hdr ? 0.50 : 0.22;
                    for (int pass = 0; pass < 2 && Trials < cmsLimit; pass++) {
                        for (int axis = 0; axis < 6 && Trials < cmsLimit; axis++) {
                            var patchList = new List<Patch> { Patterns.Colour75(C, axis, 0.75) };
                            double sc = Score(patchList, "Base");
                            if (sc <= tol) continue;
                            EmitProgress("Fase · CMS 6 Assi", "Asse " + Patterns.Six[axis] + " (passata " + (pass + 1) + ")", currentStage, totalStages, sc);
                            for (int ch = 0; ch < 3 && Trials < cmsLimit; ch++) {
                                sc = OptimizeControl(tx, tv, state, 8 + axis * 3 + ch, patchList, pass == 0 ? 3 : 1, -1,
                                    "Fase · CMS 6 Assi", currentStage, totalStages, sc, cmsLimit);
                            }
                        }
                    }
                }

                if (opts.Nits != null) {
                    FreezeRange(state, tx, ref independent, ref preIndep);
                }
                if (opts.JointSession) {
                    CheckNitTime();
                    nitClock = null; // Independent confirmation and recovery are outside the search budget.
                }
                // ── STAGE 5: Independent Verification, Post-Anchor Decomposition & Rollback Gate ──
                training = null;
                bool noNetChanges = state != null && tx.Original != null &&
                    state.SequenceEqual(tx.Original) &&
                    opts.Nits == null &&
                    !opts.CurveOnly &&
                    LastCms == null &&
                    (tx.Epoch == 0 || (!opts.DryRun && !opts.RunWb2 && LastWb20 != null && LastWb20.PreWb20Restored));
                if (noNetChanges) {
                    VerifySignalBetweenStages("Verifica Post-Calibrazione");
                    AssertLutClean("Verifica Post-Calibrazione");
                    currentStage++;
                    if (opts.DryRun) {
                        EmitProgress("Ripristino TV", "Ripristino e verifica integrale dei parametri originali…", currentStage, totalStages, Before);
                        if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
                        try { tx.Restore(tx.Original); }
                        catch { restoreFailedInTry = true; throw; }
                    } else {
                        EmitProgress("Verifica Post-Calibrazione", "Verifica diretta stato originale invariato sul TV…", currentStage, totalStages, Before);
                        tx.VerifyCurrent();
                        AssertLutClean("Fine ADIO");
                    }
                    PostAnchor = PreAnchor == null ? null : new PhotometricAnchor {
                        White = PreAnchor.White,
                        PeakNit = PreAnchor.PeakNit,
                        Black = PreAnchor.Black,
                        BlackMeasured = false,
                        BlackBelowFloor = PreAnchor.BlackBelowFloor,
                        BlackFallback = PreAnchor.BlackFallback
                    };
                    bool useDomainGate = opts.EnforceDomainGate || opts.DomainGate != null || opts.JointSession;
                    var gateCriteria = opts.DomainGate ?? (opts.AdioGuards != null ? opts.AdioGuards.ToDomainGateCriteria() : DomainGateCriteria.AdioSdrV1PreRegistered());
                    if (opts.FixedWbPolicy) gateCriteria = PhotometricReview.FixedWbCriteria(C, false);
                    LastDomainVerification = Metrics.EvaluateDomainGate(C, PreAnchor, PostAnchor, preIndep, preIndep, gateCriteria);
                    LastDomainVerification.RejectionReasons.Clear();
                    LastDomainVerification.Warnings.Add("Nessuna modifica applicata · i controlli ottimali coincidono già con lo stato iniziale verificato.");
                    if (useDomainGate) CandidateGate = LastDomainVerification;
                    LastPhotometricDecomposition = LastDomainVerification.Photometry;
                    After = Before;
                    Accepted = false;
                    NoChangesApplied = true;
                    if (LastWb20 != null) {
                        LastWb20.Accepted = false;
                        LastWb20.Restored = opts.DryRun && tx.LastRestoreCertified;
                    }
                    if (!opts.DryRun) {
                        ReviewDecision = "Nessuna modifica necessaria · stato originale verificato";
                    }
                    if (Log != null) {
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "RMS indipendente {0:F4} → {1:F4} · {2} prove ({3} letture patch) · {4}",
                            Before, After, Trials, PatchReads,
                            opts.DryRun
                                ? "dry-run ripristinato (nessun parametro variato, skip serie post-cal)"
                                : "nessuna modifica necessaria · stato TV originale verificato in lettura diretta (skip serie Candidata/Ripristino)"));
                    }
                    EmitProgress("Completata", opts.DryRun ? "Stato originale ripristinato" : "Nessuna modifica necessaria", totalStages, totalStages, Before);
                } else {
                VerifySignalBetweenStages("Verifica Post-Calibrazione");
                currentStage++;
                EmitProgress("Verifica Post-Calibrazione", "Misura serie indipendente finale e bianco post-cal", currentStage, totalStages, 0);
                // A failed CMS quality check can be retried once with the verified
                // pre-CMS settings. Reacquire both series before retaining WB alone.
                while (true) {
                    bool cms22 = opts.Cms22 != null && LastCms != null && !LastCms.PreCmsRestored;
                    bool wb20Active = opts.UseJointWb20 && LastWb20 != null && !LastWb20.PreWb20Restored;
                    bool recoverWb = cms22 && (opts.RunWb2 || wb20Active) && !opts.DryRun;
                    bool recoverWb20 = !cms22 && wb20Active && opts.RunWb2 && !opts.DryRun;
                    List<Reading> candIndep;
                    After = Score(independent, "Candidata", out candIndep);
                    double candFloor = floor;
                    Stop.ThrowIfCancellationRequested();

                    PostAnchor = MeasurePostAnchor(PreAnchor, opts.MeasurePostBlack);
                    bool passiveGain = opts.FixedWbPolicy &&
                        PhotometricReview.IsPassiveWhiteAttenuation(tx.Original, state, PreAnchor, PostAnchor, LastJoint);
                    bool useDomainGate = opts.EnforceDomainGate || opts.DomainGate != null || opts.JointSession;
                    var gateCriteria = opts.DomainGate ?? (opts.AdioGuards != null ? opts.AdioGuards.ToDomainGateCriteria() : DomainGateCriteria.AdioSdrV1PreRegistered());
                    if (opts.FixedWbPolicy) gateCriteria = PhotometricReview.FixedWbCriteria(C, passiveGain);
                    if ((opts.JointCmsOnly || opts.LightOnly) && opts.DomainGate == null && opts.AdioGuards == null)
                        gateCriteria.RequireGrayImprovement = false;
                    LastDomainVerification = cms22 ? Metrics.MeasureDomains(C,PreAnchor,PostAnchor,preIndep,candIndep) :
                        Metrics.EvaluateDomainGate(C, PreAnchor, PostAnchor, preIndep, candIndep, gateCriteria);
                    if (useDomainGate) CandidateGate = LastDomainVerification;
                    LastPhotometricDecomposition = LastDomainVerification.Photometry;

                    if (Log != null && LastPhotometricDecomposition != null && LastPhotometricDecomposition.HasData && !C.Hdr) {
                        var pd = LastPhotometricDecomposition;
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "Decomposizione fotometrica SDR · W {0:F2} → {1:F2} nit (ΔW {2:+0.00;-0.00;0.00}%) · MAPE Y fisico {3:F2}% → {4:F2}% ({5:+0.00;-0.00;0.00} pp) · MAPE EOTF pura {6:F2}% → {7:F2}% ({8:+0.00;-0.00;0.00} pp) · B_post {9}",
                            PreAnchor.White, PostAnchor.White, pd.DeltaWhitePct,
                            pd.PreTotalMeanAbsYPct, pd.PostTotalMeanAbsYPct, pd.DeltaTotalMeanAbsYPct,
                            pd.PrePureEotfMeanAbsYPct, pd.PostPureEotfMeanAbsYPct, pd.DeltaPureEotfMeanAbsYPct,
                            PostAnchor.BlackMeasured ? "misurato" : "ereditato da B0"));
                    }

                    bool review = !opts.DryRun && ((!C.Hdr && C.RelativeSdr) || (C.IsHdr && opts.UseJointWb2)) && opts.JointSession &&
                        ReviewWarning != null && opts.DomainGate == null && opts.AdioGuards == null;
                    bool candidateWarning = opts.Nits == null ? PhotometricReview.Eligible(CandidateGate, independent.Count, passiveGain)
                        : CheckNitGate(CandidateGate, candIndep, independent.Count, "Candidata");
                    candidateWarning = cms22 ? CheckCms22(CandidateGate,preIndep,candIndep,"Candidata") :
                        CheckSessionQuality(opts,CandidateGate,preIndep,candIndep,"Candidata",candidateWarning,passiveGain);
                    if (recoverWb && !CandidateGate.Passed) {
                        RestorePreCms(tx,state,"Veto CMS sulla candidata");
                        continue;
                    }
                    if (recoverWb20 && !CandidateGate.Passed) {
                        RestorePreWb20(tx, state, "Veto WB20 sulla candidata");
                        continue;
                    }
                    bool pending = review && candidateWarning;
                    bool keep = pending || !opts.DryRun && (useDomainGate
                        ? LastDomainVerification.Passed
                        : Improves(Before, preFloor, After, candFloor));
                    if (!keep) {
                        if (Log != null && useDomainGate && !LastDomainVerification.Passed)
                            Log("Esito candidata prima del ripristino · " + string.Join(" | ", LastDomainVerification.RejectionReasons));
                        EmitProgress("Ripristino TV", "Ripristino e verifica integrale dei parametri originali…", currentStage, totalStages, After);
                        if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
                        try { tx.Restore(tx.Original); }
                        catch { restoreFailedInTry = true; throw; }
                    }
                    if (Log != null) {
                        string gateMsg = pending ? "avviso · in attesa di conferma" : keep
                            ? "candidata ammessa alla conferma"
                            : (opts.DryRun ? "dry-run ripristinato"
                               : (useDomainGate && LastDomainVerification.RejectionReasons.Count > 0
                                  ? "rifiutata da gate multi-dominio (" + string.Join("; ", LastDomainVerification.RejectionReasons) + "), ripristino"
                                  : "miglioramento insufficiente, ripristino"));
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "RMS indipendente {0:F4} → {1:F4} · {2} prove ({3} letture patch) · {4}",
                            Before, After, Trials, PatchReads, gateMsg));
                    }

                    List<Reading> finalIndep;
                    double finalScore = Score(independent, "Finale", out finalIndep);
                    double finalFloor = floor;
                    Stop.ThrowIfCancellationRequested();
                    bool confirmOk = true;
                    if (keep) {
                        if (useDomainGate) {
                            if (review || opts.JointSession) {
                                VerifySignalBetweenStages(C.IsHlg ? "Conferma ADIO HLG" : (C.IsHdr10 ? "Conferma ADIO HDR10" : "Conferma ADIO SDR"));
                                tx.VerifyCurrent();
                                PostAnchor = MeasurePostAnchor(PreAnchor, opts.MeasurePostBlack);
                            }
                            bool finalPassiveGain = opts.FixedWbPolicy &&
                                PhotometricReview.IsPassiveWhiteAttenuation(tx.Original, state, PreAnchor, PostAnchor, LastJoint);
                            var finalCriteria = opts.FixedWbPolicy ? PhotometricReview.FixedWbCriteria(C, finalPassiveGain) : gateCriteria;
                            var finalGate = cms22 ? Metrics.MeasureDomains(C,PreAnchor,PostAnchor,preIndep,finalIndep) :
                                Metrics.EvaluateDomainGate(C, PreAnchor, PostAnchor, preIndep, finalIndep, finalCriteria);
                            LastDomainVerification = finalGate;
                            LastPhotometricDecomposition = finalGate.Photometry;
                            bool finalWarning = opts.Nits == null ? PhotometricReview.Eligible(finalGate, independent.Count, finalPassiveGain)
                                : CheckNitGate(finalGate, finalIndep, independent.Count, "Conferma");
                            finalWarning = cms22 ? CheckCms22(finalGate,preIndep,finalIndep,"Conferma") :
                                CheckSessionQuality(opts,finalGate,preIndep,finalIndep,"Conferma",finalWarning,finalPassiveGain);
                            if (recoverWb && !finalGate.Passed) {
                                RestorePreCms(tx,state,"Veto CMS alla conferma");
                                continue;
                            }
                            if (recoverWb20 && !finalGate.Passed) {
                                RestorePreWb20(tx, state, "Veto WB20 alla conferma");
                                continue;
                            }
                            confirmOk = finalGate.Passed;
                            if (review && (finalWarning || (pending && confirmOk))) {
                                Stop.ThrowIfCancellationRequested();
                                confirmOk = ReviewWarning(opts.Nits == null ? PhotometricReview.Prompt(CandidateGate, finalGate) :
                                    string.Join("\n", LastNitRun.Verification) + "\n\n" +
                                    PhotometricReview.Prompt(CandidateGate, finalGate).Replace("riferimento iniziale", "target in nit"));
                                Stop.ThrowIfCancellationRequested();
                                if (confirmOk) {
                                    VerifySignalBetweenStages("Conferma operatore");
                                    if (CheckLutIntegrity != null) {
                                        string issue = CheckLutIntegrity("Conferma operatore");
                                        if (!string.IsNullOrEmpty(issue)) throw new InvalidOperationException(issue);
                                    }
                                    tx.VerifyCurrent();
                                }
                                Stop.ThrowIfCancellationRequested();
                                ReviewDecision = confirmOk ? "Compromesso accettato dall’operatore" : "Ripristino richiesto dall’operatore";
                                if (Log != null) Log(ReviewDecision);
                            }
                            if (!confirmOk && Log != null)
                                Log("Conferma finale · " + string.Join(" | ", finalGate.RejectionReasons));
                        } else {
                            confirmOk = Improves(Before, preFloor, finalScore, finalFloor);
                        }
                    }
                    // An eligible warning already required a decision. A hard failure can never be overridden.
                    if (keep && confirmOk && opts.AskBeforeKeep && ReviewDecision == null) {
                        Stop.ThrowIfCancellationRequested();
                        tx.VerifyCurrent();
                        string details = LastNitRun != null ? string.Join("\n", LastNitRun.Verification) :
                            string.Format(CultureInfo.InvariantCulture, "Errore RMS indipendente {0:F3} → {1:F3}", Before, finalScore);
                        confirmOk = ConfirmKeep(details + "\n\nMantenere le modifiche? Con No viene ripristinato il backup.");
                        Stop.ThrowIfCancellationRequested();
                        if (confirmOk) {
                            VerifySignalBetweenStages("Conferma finale operatore");
                            AssertLutClean("Conferma finale operatore");
                            tx.VerifyCurrent();
                        }
                        ReviewDecision = confirmOk ? "Risultato confermato dall’operatore" : "Ripristino richiesto dall’operatore";
                        if (Log != null) Log(ReviewDecision);
                    }
                    if (keep && !confirmOk) {
                        EmitProgress("Ripristino TV", ReviewDecision ?? "Conferma finale insufficiente · ripristino stato originale…", currentStage, totalStages, finalScore);
                        if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
                        try { tx.Restore(tx.Original); }
                        catch { restoreFailedInTry = true; throw; }
                        keep = false;
                        if (Log != null) Log("Ripristino finale eseguito");
                        finalScore = Score(independent, "Ripristino");
                    }
                    if (keep && opts.JointSession) {
                        Stop.ThrowIfCancellationRequested();
                        VerifySignalBetweenStages("Fine ADIO");
                        AssertLutClean("Fine ADIO");
                        tx.VerifyCurrent();
                    }
                    After = finalScore;
                    Accepted = keep;
                    if (LastWb20 != null) {
                        LastWb20.Accepted = keep && !LastWb20.PreWb20Restored;
                        LastWb20.Restored = !keep && tx.LastRestoreCertified;
                    }
                    if (LastCms != null) {
                        LastCms.Accepted = keep && !LastCms.PreCmsRestored;
                        LastCms.Restored = !keep && tx.LastRestoreCertified;
                    }
                    if (LastNitRun != null) {
                        LastNitRun.Accepted = keep;
                        LastNitRun.Restored = !keep && tx.LastRestoreCertified;
                    }
                    string outcome = keep && LastWb20 != null && LastWb20.PreWb20Restored && (LastCms == null || LastCms.PreCmsRestored)
                        ? "WB2 mantenuto · WB20 non applicato"
                        : keep && LastCms != null && LastCms.PreCmsRestored
                            ? "WB mantenuto · CMS non applicato"
                            : keep ? "Calibrazione accettata" : "Stato originale ripristinato";
                    EmitProgress("Completata", outcome, totalStages, totalStages, keep ? finalScore : Before);
                    break;
                }
                }
            } catch (Exception failure) {
                if (Log != null) {
                    try { Log("AutoCal interrotta · " + failure.Message); } catch (IOException) { }
                }
                if (!restoreFailedInTry) {
                    if (OnEnterTvIoStandby != null) {
                        try { OnEnterTvIoStandby(); } catch { }
                    }
                    tx.TryRestoreSafe(tx.Original);
                }
                if (LastNitRun != null) {
                    Accepted = LastNitRun.Accepted = false;
                    LastNitRun.Restored = tx.LastRestoreCertified;
                }
                if (LastWb20 != null) {
                    LastWb20.Accepted = false;
                    LastWb20.Restored = tx.LastRestoreCertified;
                }
                if (LastCms != null) {
                    LastCms.Accepted = false;
                    LastCms.Restored = tx.LastRestoreCertified;
                }
                if (tv.IsRealHardware && !tx.LastRestoreCertified)
                    throw new IOException("Rollback NON certificato. Verificare contesto, registro e tv-journal.json prima di continuare.");
                throw;
            }
        }
    }
}
