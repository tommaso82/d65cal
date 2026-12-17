// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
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
        public bool DryRun;

        public CalibrationOptions() {
            RunEotf = true;
            RunWb2 = true;
            RunWb20 = false;
            RunCms = true;
            DryRun = false;
        }
    }

    public enum InstabilityAction { Retry, Skip, Abort }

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
    }

    public class Engine {
        public Setup C;
        public IMeter Meter;
        public Action<Patch> Display;
        public Action CoolDown;
        public Action<string, Reading> Record;
        public Action<string> Log;
        public Action<CalibrationProgress> Progress;
        public Func<Patch, Reading, InstabilityAction> OnPersistentInstability;
        public Func<string> CheckSignalHealth;
        public int MaxInstabilityRetries = 2;
        public bool AbortOnInstability;
        public CancellationToken Stop;

        public int Trials;
        public int PatchReads;
        public int InstabilityRetries;
        public double Before;
        public double After;
        public bool Accepted;

        double floor;

        V[] CaptureRaw(Patch p, int count) {
            var raw = new V[Math.Max(1, count)];
            for (int i = 0; i < raw.Length; i++) {
                Stop.ThrowIfCancellationRequested();
                if (i > 0 && p.Hot(C) && CoolDown != null) {
                    CoolDown();
                    if (Display != null) Display(p);
                }
                raw[i] = Meter.Read(p, Stop);
            }
            return raw;
        }

        public Reading Sample(Patch p, string phase) {
            Stop.ThrowIfCancellationRequested();
            int n = C.RepeatsFor(p.Target.Y);
            int autoRetries = 0;
            Reading r = null;

            while (true) {
                if (Display != null) Display(p);
                var raw = CaptureRaw(p, n);
                Stop.ThrowIfCancellationRequested();
                PatchReads++;
                r = new Reading(C, p, raw, phase);

                if (r.Flag != "Instabile") break;

                if (autoRetries < MaxInstabilityRetries) {
                    autoRetries++;
                    InstabilityRetries++;
                    if (Log != null) {
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "Patch {0} instabile (σ={1:F3} nit, noise={2:F2} ΔE) · nuovo tentativo {3}/{4} dopo assestamento…",
                            p.Name, r.Sigma, r.Noise, autoRetries, MaxInstabilityRetries));
                    }
                    if (C.Hardware) {
                        if (Stop.WaitHandle.WaitOne(Math.Max(600, C.Delay))) Stop.ThrowIfCancellationRequested();
                    }
                    continue;
                }

                if (OnPersistentInstability != null) {
                    var action = OnPersistentInstability(p, r);
                    if (action == InstabilityAction.Retry) {
                        InstabilityRetries++;
                        if (C.Hardware) {
                            if (Stop.WaitHandle.WaitOne(Math.Max(600, C.Delay))) Stop.ThrowIfCancellationRequested();
                        }
                        continue;
                    }
                    if (action == InstabilityAction.Abort) {
                        throw new InvalidOperationException("Serie interrotta per letture instabili su " + p.Name +
                            " (σ=" + r.Sigma.ToString("F3", CultureInfo.InvariantCulture) + " nit, ΔE noise=" + r.Noise.ToString("F2", CultureInfo.InvariantCulture) + ").");
                    }
                    break; // Skip: keep flagged reading for diagnostic transparency, excluded from stats
                }

                if (AbortOnInstability) {
                    throw new InvalidOperationException("Letture persistentemente instabili su " + p.Name +
                        " dopo " + MaxInstabilityRetries + " tentativi (σ=" + r.Sigma.ToString("F3", CultureInfo.InvariantCulture) + " nit, ΔE noise=" + r.Noise.ToString("F2", CultureInfo.InvariantCulture) + ").");
                }
                break;
            }

            if (Record != null) Record(phase, r);
            return r;
        }

        public List<Reading> Measure(IEnumerable<Patch> seq, string phase) {
            var list = new List<Reading>();
            foreach (Patch p in seq) list.Add(Sample(p, phase));
            return list;
        }

        public void AnchorSdr(bool includeBlack = true) {
            if (C.Hdr || !C.RelativeSdr || Meter == null) return;
            Stop.ThrowIfCancellationRequested();

            int nW = C.RepeatsFor(C.EffectiveWhite);
            Patch whitePatch = Patterns.Gray(C, 100);
            Reading wRead = null;
            int wRetries = 0;
            while (true) {
                if (Display != null) Display(whitePatch);
                var wRaw = CaptureRaw(whitePatch, nW);
                Stop.ThrowIfCancellationRequested();
                wRead = new Reading(C, whitePatch, wRaw, "Ancoraggio");
                if (wRead.Flag != "Instabile") break;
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
            // Reject ANY non-trivial probe flag on White 100% (e.g. saturation above Ceiling or low light below Floor!)
            if (wRead.Flag != "" && wRead.Flag != "Lettura singola") {
                throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                    "Ancoraggio SDR rifiutato su Bianco 100%: {0} ({1:F2} nit · soglie {2}–{3} nit). Abbassa Backlight o verifica Soglia alta.",
                    wRead.Flag, wRead.XYZ.Y, C.Floor, C.Ceiling));
            }
            if (wRead.XYZ.Y > 5.0 && !double.IsNaN(wRead.XYZ.Y) && !double.IsInfinity(wRead.XYZ.Y)) {
                C.MeasuredWhite = wRead.XYZ.Y;
            } else {
                throw new InvalidDataException("Ancoraggio SDR fallito: luminanza Bianco 100% non valida (" + wRead.XYZ.Y.ToString("F3", CultureInfo.InvariantCulture) + " nit).");
            }

            int nB = 0;
            double bSigma = double.NaN;
            if (includeBlack) {
                int targetNB = C.RepeatsFor(0.0);
                Patch blackPatch = Patterns.Gray(C, 0);
                if (Display != null) Display(blackPatch);
                var bSamples = new List<V>();
                for (int i = 0; i < targetNB; i++) {
                    Stop.ThrowIfCancellationRequested();
                    try {
                        V bx = Meter.Read(blackPatch, Stop);
                        if (!double.IsNaN(bx.Y) && !double.IsInfinity(bx.Y) && bx.Y >= 0.0 && bx.Y < C.EffectiveWhite * 0.15) {
                            bSamples.Add(bx);
                        }
                    } catch { /* Keep remaining valid black samples */ }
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
                } else {
                    // Never silently retain a stale MeasuredBlack from a previous session if all new reads failed!
                    C.MeasuredBlack = double.NaN;
                    if (Log != null) {
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "ATTENZIONE · tutte le {0} letture Nero 0% non valide: ripristino nero nominale {1:F4} nit", targetNB, C.Black));
                    }
                }
            }
            if (Log != null) {
                string bSigTxt = double.IsNaN(bSigma) ? "" : (", σ=" + bSigma.ToString("F4", CultureInfo.InvariantCulture));
                Log(string.Format(CultureInfo.InvariantCulture,
                    "Ancoraggio SDR Relative Y · Bianco = {0:F2} nit ({1}x, σ={2:F3}) · Nero = {3:F4} nit ({4}x{5})",
                    C.EffectiveWhite, nW, wRead.Sigma, C.EffectiveBlack, nB, bSigTxt));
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
            foreach (Patch p in seq) {
                if (C.Hdr && p.Linear.Max > hdrMaxOp) {
                    throw new InvalidOperationException("Fuori regione PQ operativa (>" + hdrMaxOp.ToString("0", CultureInfo.InvariantCulture) + " nit)");
                }
                var r = Sample(p, phase);
                if (r.Flag != "") throw new InvalidDataException(r.Flag + " · correzione annullata");
                readings.Add(r);
                cost += r.Delta * r.Delta;
                noise += r.Noise * r.Noise;
            }
            floor = Math.Max(C.Hdr ? 0.04 : 0.015, Math.Sqrt(noise / seq.Count) * 0.55);
            return Math.Sqrt(cost / seq.Count);
        }

        double Score(List<Patch> seq, string phase) {
            List<Reading> unused;
            return Score(seq, phase, out unused);
        }

        void EmitProgress(string stage, string detail, int sIdx, int sCount, double currentRms) {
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
                CurrentRms = currentRms
            });
        }

        // Fast 1D stepped/bisection search on ONLY the local anchor patches relevant to control `idx`.
        // Respects per-stage trial cap (`stageLimit`) so no single stage can starve subsequent stages.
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
                double baseFloor = floor;
                int bestVal = start;
                double bestTrialScore = baseline;
                int[] signs = preferredSign < 0 ? new[] { -1, 1 } : new[] { 1, -1 };

                foreach (int sign in signs) {
                    if (Trials >= stageLimit || Trials >= C.Limit) break;
                    int trial = (int)Science.Clamp(start + sign * step, minB, maxB);
                    if (trial == start) continue;
                    tx.Set(idx, trial);
                    double sc = Score(anchors, "Prova " + (++Trials));
                    double margin = Math.Max(baseFloor, floor);
                    if (sc + margin < baseline && sc < bestTrialScore) {
                        bestTrialScore = sc;
                        bestVal = trial;
                    }
                    tx.Set(idx, start);
                    // If the physics-hinted direction improved clearly, skip probing the opposite sign!
                    if (bestVal != start && bestTrialScore < baseline * 0.92) {
                        break;
                    }
                }

                int move = Math.Sign(bestVal - start);
                if (move != 0) {
                    tx.Set(idx, bestVal);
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
            if (C.Repeat < 2) throw new InvalidOperationException("La calibrazione automatica richiede almeno 2 repliche per stimare il rumore.");
            if (tv == null) throw new ArgumentNullException("tv");
            if (C.Hardware && !tv.IsRealHardware) throw new InvalidOperationException("Controllore non corrispondente all'hardware.");

            Trials = 0;
            PatchReads = 0;
            Accepted = false;

            string expectedContext = tv.IsRealHardware ? tv.Context : C.Context;
            var tx = new Transaction(tv, expectedContext, file, Log);
            if (!C.Hdr && C.RelativeSdr) {
                EmitProgress("Ancoraggio SDR", "Misura bianco 100% e nero 0% reali (Relative Y)", 0, 5, 0);
                AnchorSdr(true);
            }
            var independent = Patterns.Fit(C, true);
            int[] state = tv.Snapshot();
            bool doWb20 = opts.RunWb20 && state.Length > 26;
            int totalStages = (opts.RunEotf ? 1 : 0) + (opts.RunWb2 ? 1 : 0) +
                              (opts.RunCms ? 1 : 0) + (doWb20 ? 1 : 0) + 1;
            int currentStage = 0;

            // Reserve fair trial budgets per stage (EOTF -> WB 2pt -> WB 20pt -> CMS)
            // so WB 20pt finalizes grayscale BEFORE CMS without ever starving CMS!
            int capEotf = Math.Min(C.Limit, Math.Max(12, (int)(C.Limit * 0.14)));
            int capWb2  = Math.Min(C.Limit, capEotf + Math.Max(22, (int)(C.Limit * (doWb20 ? 0.22 : 0.34))));
            int capWb20 = doWb20 ? Math.Min(C.Limit, capWb2 + Math.Max(30, (int)(C.Limit * 0.30))) : capWb2;

            try {
                EmitProgress("Pre-Calibrazione", "Misura serie indipendente iniziale", 0, totalStages, 0);
                Before = Score(independent, "Prima");
                if (Log != null) Log(string.Format(CultureInfo.InvariantCulture, "Calibrazione a stadi avviata · RMS iniziale = {0:F4}", Before));

                // ── STAGE 1: EOTF / Gamma & Shadow Detail ──
                if (opts.RunEotf && Trials < C.Limit) {
                    VerifySignalBetweenStages("EOTF e Ombre");
                    currentStage++;
                    int lim = (!opts.RunWb2 && !opts.RunCms && !doWb20) ? C.Limit : capEotf;
                    var eotfAnchors = C.Hdr
                        ? new List<Patch> { Patterns.Gray(C, 2), Patterns.Gray(C, 15), Patterns.Gray(C, 60), Patterns.Gray(C, 160) }
                        : new List<Patch> { Patterns.Gray(C, 10), Patterns.Gray(C, 30), Patterns.Gray(C, 60), Patterns.Gray(C, 90) };
                    double sc = Score(eotfAnchors, "Base");
                    EmitProgress("Fase · EOTF e Ombre", "Calibrazione curva di luminanza", currentStage, totalStages, sc);
                    sc = OptimizeControl(tx, tv, state, 6, eotfAnchors, 2, -1, "Fase · EOTF e Ombre", currentStage, totalStages, sc, lim);
                    sc = OptimizeControl(tx, tv, state, 7, eotfAnchors, 2, -1, "Fase · EOTF e Ombre", currentStage, totalStages, sc, lim);
                }

                // ── STAGE 2: 2-Point White Balance (High Gain / Low Offset) ──
                if (opts.RunWb2 && Trials < C.Limit) {
                    VerifySignalBetweenStages("WB 2 Punti");
                    currentStage++;
                    int lim = (!opts.RunCms && !doWb20) ? C.Limit : capWb2;
                    var highPatch = new List<Patch> { C.Hdr ? Patterns.Gray(C, 100) : Patterns.Gray(C, 80) };
                    var lowPatch = new List<Patch> { C.Hdr ? Patterns.Gray(C, 10) : Patterns.Gray(C, 25) };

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

                // ── STAGE 3: 20-Point White Balance (Node-by-Node Single-Patch, BEFORE CMS!) ──
                if (doWb20 && Trials < C.Limit) {
                    VerifySignalBetweenStages("WB 20 Punti");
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
                    foreach (var item in activeNodes.OrderByDescending(x => x.Item3.Delta)) {
                        if (Trials >= lim) break;
                        int node = item.Item1;
                        var single = new List<Patch> { item.Item2 };
                        double sc = item.Item3.Delta;
                        EmitProgress("Fase · WB 20 Punti", "Nodo " + ((node + 1) * 5) + "%", currentStage, totalStages, sc);
                        V bal = item.Item3.Balance;
                        int[] hints = { bal.X > 100 ? -1 : 1, bal.Y > 100 ? -1 : 1, bal.Z > 100 ? -1 : 1 };
                        for (int ch = 0; ch < 3 && Trials < lim; ch++) {
                            sc = OptimizeControl(tx, tv, state, 26 + node * 3 + ch, single, 2, hints[ch],
                                "Fase · WB 20 Punti", currentStage, totalStages, sc, lim);
                        }
                    }
                }

                // ── STAGE 4: 6-Axis CMS (75% Stimulus / 75% Saturation, Single-Patch Per Axis!) ──
                if (opts.RunCms && Trials < C.Limit) {
                    VerifySignalBetweenStages("CMS 6 Assi");
                    tx.PrepareStage(false, true);
                    state = tv.Snapshot();
                    currentStage++;
                    double tol = C.Hdr ? 0.50 : 0.22;
                    for (int pass = 0; pass < 2 && Trials < C.Limit; pass++) {
                        for (int axis = 0; axis < 6 && Trials < C.Limit; axis++) {
                            var patchList = new List<Patch> { Patterns.Colour75(C, axis, 0.75) };
                            double sc = Score(patchList, "Base");
                            if (sc <= tol) continue;
                            EmitProgress("Fase · CMS 6 Assi", "Asse " + Patterns.Six[axis] + " (passata " + (pass + 1) + ")", currentStage, totalStages, sc);
                            for (int ch = 0; ch < 3 && Trials < C.Limit; ch++) {
                                sc = OptimizeControl(tx, tv, state, 8 + axis * 3 + ch, patchList, pass == 0 ? 3 : 1, -1,
                                    "Fase · CMS 6 Assi", currentStage, totalStages, sc, C.Limit);
                            }
                        }
                    }
                }

                // ── STAGE 5: Independent Verification & Rollback Gate ──
                VerifySignalBetweenStages("Verifica Post-Calibrazione");
                currentStage++;
                EmitProgress("Verifica Post-Calibrazione", "Misura serie indipendente finale", currentStage, totalStages, 0);
                After = Score(independent, "Candidata");
                Stop.ThrowIfCancellationRequested();

                bool keep = !opts.DryRun && After + floor < Before;
                if (!keep) tx.Restore(tx.Original);
                if (Log != null) {
                    Log(string.Format(CultureInfo.InvariantCulture,
                        "RMS indipendente {0:F4} → {1:F4} · {2} prove ({3} letture patch) · {4}",
                        Before, After, Trials, PatchReads,
                        keep ? (tv.IsRealHardware ? "accettata su TV" : "accettata SIM")
                             : (opts.DryRun ? "dry-run ripristinato" : "miglioramento insufficiente, ripristino")));
                }

                double finalScore = Score(independent, "Finale");
                Stop.ThrowIfCancellationRequested();
                if (keep && finalScore + floor >= Before) {
                    tx.Restore(tx.Original);
                    keep = false;
                    if (Log != null) Log("Conferma finale insufficiente · ripristino eseguito");
                    Score(independent, "Ripristino");
                }
                Accepted = keep;
                EmitProgress("Completata", keep ? "Calibrazione accettata" : "Stato originale ripristinato", totalStages, totalStages, keep ? finalScore : Before);
            } catch {
                tx.TryRestoreSafe(tx.Original);
                throw;
            }
        }
    }
}
