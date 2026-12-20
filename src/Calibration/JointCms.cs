// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace D65Cal {
    public sealed class CmsCandidate {
        public int[] Delta;
        public int ReadingId;
        public double Predicted, Measured, Error;
        public string Outcome, Source;
        public bool PredictionFailed;
    }

    public sealed class CmsAxisFit {
        public List<CmsCandidate> Attempts = new List<CmsCandidate>();
        public int Updates;
        public string Winner;
        public int[] Context;
        public bool Unreliable, Reused, Fallback;
        public string StopReason;
        public V SelectedXYZ;
        public int Pass, Axis;
        public string Name, Decision;
        public int[] Center, Delta;
        public int BaseId, CandidateId;
        public int[] ProbeIds = new int[6], Steps = new int[6];
        public V[] Slopes = new V[3];
        public double Before;
        public double? Predicted, Measured, PredictionError;
        public bool Selected;
    }

    public sealed class CmsRun {
        public List<CmsAxisFit> Fits = new List<CmsAxisFit>();
        public List<string> Decisions = new List<string>();
        public List<string> Verification = new List<string>();
        public int Passes, Trials, SelectedPass;
        public string StopReason = "Interrotta";
        public AdioIterations Limits;
        public int[] Wb, Initial, Selected;
        public double[] InitialErrors, SelectedErrors, AnchorErrors;
        public bool Accepted, Restored, PreCmsRestored;
    }

    // One local XYZ Jacobian per colour. Exhaust the small integer box instead of
    // inverting a potentially singular matrix, including one-sided controls at a stop.
    internal static class JointCms {
        internal const int SweepBudget = 6 * (6 + 1);
        internal const int MinimumTrials = SweepBudget + 30;
        internal static string BudgetMessage(int minimum) {
            return "CMS ADIO v2.1 richiede almeno " + minimum + " prove in Targets per questo profilo.";
        }
        internal const double Target = 1.0;
        internal static int[] Predict(Setup c, V origin, V target, V[] slopes,
            int[] lo, int[] hi, out double error, HashSet<int> seen = null) {
            var best = new int[3];
            error = c.Delta(origin, target);
            double bestCost = error;
            for (int r = lo[0]; r <= hi[0]; r++)
                for (int g = lo[1]; g <= hi[1]; g++)
                    for (int b = lo[2]; b <= hi[2]; b++) {
                        if (seen != null && seen.Contains(25*r + 5*g + b)) continue;
                        V xyz = origin + slopes[0] * r + slopes[1] * g + slopes[2] * b;
                        if (!Reading.ValidXYZ(xyz) || xyz.Y <= 0) continue;
                        double de = c.Delta(xyz, target);
                        double cost = de + 0.005 * (r*r + g*g + b*b);
                        if (!(cost < bestCost)) continue;
                        bestCost = cost;
                        error = de;
                        best[0] = r; best[1] = g; best[2] = b;
                    }
            return best;
        }
    }

    public partial class Engine {
        public CmsRun LastCms { get; private set; }

        void CmsNote(string text) {
            LastCms.Decisions.Add(text);
            if (Log != null) Log("ADIO v2.1 · CMS · " + text);
            if (Explain != null) Explain(text);
        }

        void CmsReady(Transaction tx) {
            Stop.ThrowIfCancellationRequested();
            CheckNitTime();
            VerifySignalBetweenStages("CMS ADIO v2.1");
            AssertLutClean("CMS ADIO v2.1");
            tx.VerifyCurrent();
        }

        void CmsWrite(Transaction tx, int[] state, int index, int value) {
            if (state[index] == value) return;
            CmsReady(tx);
            tx.Set(index, value);
            state[index] = value;
        }

        List<Reading> CmsRead(Transaction tx, List<Patch> patches, string phase) {
            CmsReady(tx);
            List<Reading> rows;
            Score(patches, "CMS " + phase, out rows);
            if (rows.Any(r => !(r.XYZ.Y > 0) || !Reading.ValidXYZ(r.XYZ)))
                throw new InvalidDataException("CMS · misura XYZ non valida");
            tx.VerifyCurrent();
            return rows;
        }

        static bool SameSurround(int[] a, int[] b, int index) {
            return a.Length == b.Length && !a.Where((v,k) => (k < index || k >= index+3) && v != b[k]).Any();
        }

        static int CmsKey(int[] d) { return 25*d[0]+5*d[1]+d[2]; }

        void CmsAxis(IControls tv, Transaction tx, int[] state, Patch patch, int pass, int stage, int stages, int limit) {
            int index = 8 + 3 * patch.Color;
            var one = new List<Patch> { patch };
            var center = CmsRead(tx, one, "base " + pass)[0];
            var fit = new CmsAxisFit { Name = Patterns.Six[patch.Color], Axis = patch.Color,
                Pass = pass, Context = (int[])state.Clone(), Center = state.Skip(index).Take(3).ToArray(), BaseId = center.Id, Before = center.Delta };
            var prior = LastCms.Fits.LastOrDefault(x => x.Axis == patch.Color);
            LastCms.Fits.Add(fit);
            EmitProgress("CMS ADIO v2.1", fit.Name + " · passaggio " + pass, stage, stages, center.Delta, "ΔE00");
            if (center.Delta <= JointCms.Target) { fit.Decision = fit.StopReason = AdaptiveSearch.Target; return; }

            int step = pass == 1 ? 2 : 1;
            var policy = LastCms.Limits;
            // Keep a local slope only when both the registers and a fresh optical
            // measurement agree with the accepted colour from the preceding pass.
            fit.Reused = prior != null && prior.Pass == LastCms.SelectedPass && prior.Selected &&
                !prior.Unreliable && SameSurround(prior.Context, state, index) && prior.Center.Select((v,i) => v + prior.Delta[i]).SequenceEqual(fit.Center) &&
                C.Delta(prior.SelectedXYZ, center.XYZ) <= Math.Max(0.15, center.Noise);
            if (fit.Reused) fit.Slopes = (V[])prior.Slopes.Clone();
            Reading best = center;
            var seen = new HashSet<int>();
            foreach (var old in LastCms.Fits.Where(f => f != fit && f.Axis == fit.Axis && SameSurround(f.Context, state, index)))
                foreach (var a in old.Attempts) {
                    var d = a.Delta.Select((v,i) => v + old.Center[i] - fit.Center[i]).ToArray();
                    if (d.All(v => Math.Abs(v) <= 2)) seen.Add(CmsKey(d));
                }
            var lo = new int[3];
            var hi = new int[3];
            for (int i = 0; i < 3; i++) {
                int k = index + i, v = fit.Center[i];
                lo[i] = Math.Max(-step, tv.MinBound(k) - v);
                hi[i] = Math.Min(step, tv.MaxBound(k) - v);
                if (lo[i] == hi[i]) continue;
                if (fit.Reused) {
                    if (fit.Slopes[i].Norm == 0) lo[i] = hi[i] = 0;
                    continue;
                }
                for (int round = 0; round < 2; round++) {
                    Reading[] samples = { center, center };
                    for (int side = 0; side < 2; side++) {
                        int d = side == 0 ? lo[i] : hi[i];
                        int slot = 2*i + side;
                        fit.Steps[slot] = d;
                        if (d != 0) {
                            CmsWrite(tx, state, k, v + d);
                            Trials++; LastCms.Trials++;
                            samples[side] = CmsRead(tx, one, "mappa " + fit.Name + " " + "RGB"[i] + " " + d)[0];
                            int[] move = new int[3];
                            move[i] = d;
                            seen.Add(CmsKey(move));
                            var sample = samples[side];
                            var probe = new CmsCandidate { ReadingId = sample.Id, Delta = move, Source = "Mappa",
                                Measured = sample.Delta, Outcome = "Sonda" };
                            fit.Attempts.Add(probe);
                            if (sample.Delta < best.Delta && sample.Delta +
                                AdaptiveSearch.Margin(Math.Max(center.Noise, sample.Noise)) < center.Delta) {
                                best = sample;
                                fit.Delta = move;
                                fit.Winner = probe.Source;
                                probe.Outcome = "Miglioramento misurato";
                            }
                            CmsWrite(tx, state, k, v);
                        }
                        fit.ProbeIds[slot] = samples[side].Id;
                    }
                    double signal = C.Delta(samples[1].XYZ, samples[0].XYZ);
                    double threshold = Math.Max(0.03, Math.Sqrt(samples[0].Noise*samples[0].Noise+samples[1].Noise*samples[1].Noise));
                    bool weak = signal <= threshold;
                    bool curved = hi[i] == -lo[i] && C.Delta((samples[1].XYZ+samples[0].XYZ)*0.5,center.XYZ) >
                        Math.Max(0.5,3*Math.Max(threshold,center.Noise));
                    int wider = weak && step == 1 && signal > 0 ? 2 : curved && step == 2 ? 1 : 0;
                    if (round == 0 && wider > 0 && v-wider >= tv.MinBound(k) && v+wider <= tv.MaxBound(k) &&
                        limit - Trials >= 2*(2-i) + 3 && policy.Refinements > 0) {
                        lo[i] = -wider; hi[i] = wider;
                        CmsNote(fit.Name + " " + "RGB"[i] + (weak ? " · segnale debole" : " · curvatura") + " · rimisuro a ±" + wider);
                        continue;
                    }
                    if (weak || curved) {
                        lo[i] = hi[i] = 0;
                        CmsNote(fit.Name + " " + "RGB"[i] + " · pendenza esclusa");
                    } else {
                        fit.Slopes[i] = (samples[1].XYZ - samples[0].XYZ) * (1.0 / (hi[i] - lo[i]));
                    }
                    break;
                }
            }

            int misses = 0;
            fit.StopReason = AdaptiveSearch.Candidates;
            for (int n = 0; n < policy.Candidates; n++) {
                if (best.Delta <= JointCms.Target) { fit.StopReason = AdaptiveSearch.Target; break; }
                if (Trials >= limit - 1) { fit.StopReason = AdaptiveSearch.Budget; break; }
                double predicted = center.Delta;
                var delta = fit.Unreliable ? null : JointCms.Predict(C, center.XYZ, patch.Target, fit.Slopes, lo, hi, out predicted, seen);
                bool empirical = delta == null || predicted + AdaptiveSearch.Margin(best.Noise) >= best.Delta;
                if (empirical) {
                    if (best != center && !fit.Unreliable && fit.Delta.Any(v => Math.Abs(v) >= step)) {
                        fit.StopReason = "Bordo della mappa"; break;
                    }
                    delta = AdaptiveSearch.Neighbor(fit.Delta ?? new int[3], lo, hi, x => seen.Contains(CmsKey(x)));
                    if (delta == null) { fit.StopReason = AdaptiveSearch.Exhausted; break; }
                }
                seen.Add(CmsKey(delta));
                V expected = center.XYZ;
                for (int i = 0; i < 3; i++) {
                    CmsWrite(tx, state, index + i, fit.Center[i] + delta[i]);
                    expected += fit.Slopes[i] * delta[i];
                }
                Trials++; LastCms.Trials++;
                var candidate = CmsRead(tx, one, (empirical ? "vicinato " : "prova ") + fit.Name + " " + (n+1))[0];
                var attempt = new CmsCandidate { ReadingId = candidate.Id, Delta = delta,
                    Source = empirical ? "Vicinato" : "Modello", Predicted = empirical ? 0 : predicted,
                    Measured = candidate.Delta, Error = empirical ? 0 : C.Delta(candidate.XYZ, expected) };
                fit.Attempts.Add(attempt);
                double margin = AdaptiveSearch.Margin(Math.Max(best.Noise, candidate.Noise));
                if (!empirical) {
                    if (!(attempt.Error <= Math.Max(1.0, 3 * margin))) {
                        fit.Unreliable = attempt.PredictionFailed = true;
                        fit.StopReason = AdaptiveSearch.Model;
                    } else {
                        AdaptiveSearch.Update(fit.Slopes, delta, candidate.XYZ - expected);
                        fit.Updates++;
                    }
                }
                if (candidate.Delta + margin < best.Delta) {
                    best = candidate;
                    misses = 0;
                    fit.Delta = delta;
                    fit.Winner = attempt.Source;
                    fit.Predicted = empirical ? (double?)null : predicted;
                    fit.PredictionError = empirical ? (double?)null : attempt.Error;
                    attempt.Outcome = "Miglioramento locale";
                    if (best.Delta <= JointCms.Target) { fit.StopReason = AdaptiveSearch.Target; break; }
                } else {
                    attempt.Outcome = AdaptiveSearch.Noise;
                    if (attempt.PredictionFailed) misses = 0;
                    else if (++misses >= AdaptiveSearch.MaxMisses) { fit.StopReason = AdaptiveSearch.Stalled; break; }
                }
            }
            if (best != center && Trials < limit) {
                for (int i = 0; i < 3; i++) CmsWrite(tx, state, index+i, fit.Center[i]+fit.Delta[i]);
                Trials++; LastCms.Trials++;
                var check = CmsRead(tx, one, "conferma " + fit.Name)[0];
                double drift = C.Delta(best.XYZ, check.XYZ);
                bool ok = check.Delta + AdaptiveSearch.Margin(Math.Max(check.Noise, center.Noise)) < center.Delta &&
                    drift <= Math.Max(0.20, 2 * Math.Max(check.Noise, best.Noise));
                fit.Attempts.Add(new CmsCandidate { ReadingId = check.Id, Source = "Conferma", Delta = fit.Delta,
                    Predicted = best.Delta, Measured = check.Delta, Error = drift, Outcome = ok ? "Confermato" : "Non ripetibile" });
                if (!ok) { fit.Unreliable = true; fit.StopReason = "Conferma insufficiente"; }
                best = ok ? check : center;
            } else best = center;
            fit.Selected = best != center;
            fit.Decision = (fit.Selected ? fit.Winner + " riconfermata · " : "Centro · ") + fit.StopReason;
            fit.SelectedXYZ = best.XYZ;
            fit.Measured = best.Delta;
            fit.CandidateId = best.Id;
            for (int i = 0; i < 3; i++)
                CmsWrite(tx, state, index + i, fit.Center[i] + (fit.Selected ? fit.Delta[i] : 0));
        }

        static double CmsRms(List<Reading> rows) {
            return Math.Sqrt(rows.Average(r => r.Delta * r.Delta));
        }

        // A CMS mode switch may itself change the neutral axis. Never use a map
        // learned before a change of WB or backlight to chase that change.
        static bool CmsNeutral(List<Reading> start, List<Reading> now) {
            for (int i = 0; i < start.Count; i++) {
                if ((now[i].UV - start[i].UV).Norm * 1000 > 0.75 ||
                    Math.Abs(now[i].XYZ.Y / start[i].XYZ.Y - 1) > 0.015) return false;
            }
            return true;
        }

        void RunJointCms(IControls tv, Transaction tx, int[] state, int stage, int stages, AdioIterations limitsPlan) {
            var run = LastCms = new CmsRun { Limits = limitsPlan, Wb = state.Take(6).ToArray() };
            var grays = new[] {30,80,100}.Select(l => Patterns.Gray(C, l)).ToList();
            var colors = Enumerable.Range(0,6).Select(i => Patterns.Colour75(C, i, 0.75)).ToList();
            var neutral = CmsRead(tx, grays, "WB2 fissato");
            var beforeMode = CmsRead(tx, colors, "prima della modalità CMS");
            run.AnchorErrors = neutral.Select(r => r.Delta).ToArray();
            var limits = C.ActiveGoal ?? new NitGoal();
            if (neutral.Take(2).Average(r => r.Delta) > limits.WarnMeanDe ||
                neutral.Take(2).Max(r => r.Delta) > limits.WarnMaxDe ||
                (C.ActiveGoal != null && limits.Distance(neutral[2].XYZ.Y) > limits.Warning)) {
                CmsNote(string.Format(CultureInfo.InvariantCulture,
                    "WB2 oltre la fascia di avviso · ΔE00 30% {0:F2}, 80% {1:F2}, bianco {2:F2} nit.",
                    neutral[0].Delta, neutral[1].Delta, neutral[2].XYZ.Y));
                throw new InvalidOperationException("WB2 fuori tolleranza. CMS non avviato, ripristino del backup.");
            }
            CmsReady(tx);
            tx.PrepareStage(false, true);
            state = tv.Snapshot();
            if (!state.Take(6).SequenceEqual(run.Wb) || !CmsNeutral(neutral, CmsRead(tx, grays, "attivazione")))
                throw new InvalidOperationException("Attivazione CMS altera il WB2. Ripristino del backup.");
            run.Initial = run.Selected = state.Skip(8).Take(18).ToArray();
            var best = CmsRead(tx, colors, "iniziale");
            run.InitialErrors = run.SelectedErrors = best.Select(r => r.Delta).ToArray();
            int refinements = 0;
            run.StopReason = AdaptiveSearch.Passes;
            for (int pass = 1; pass <= limitsPlan.CmsPasses; pass++) {
                if (best.All(r => r.Delta <= JointCms.Target)) {
                    run.StopReason = AdaptiveSearch.Target;
                    break;
                }
                // Once the first sweep has been checked, revisit only axes with residuals.
                // All six colours still participate in the cross-check after every sweep.
                var active = colors.Where(p => pass == 1 || best[p.Color].Delta > JointCms.Target).ToArray();
                if (C.Limit - Trials < active.Length * 7) {
                    if (pass == 1) throw new InvalidOperationException("Prove insufficienti per il CMS ADIO v2.1.");
                    CmsNote("Prove insufficienti per un altro passaggio completo.");
                    run.StopReason = AdaptiveSearch.Budget;
                    break;
                }
                run.Passes = pass;
                for (int i = 0; i < active.Length; i++) {
                    int reserve = (active.Length - 1 - i) * 7;
                    CmsAxis(tv, tx, state, active[i], pass, stage, stages, C.Limit - reserve);
                }
                // Recheck all six, including those optimized earlier in this pass.
                var rows = CmsRead(tx, colors, "controllo " + pass);
                bool stable = CmsNeutral(neutral, CmsRead(tx, grays, "grigi " + pass));
                double before = CmsRms(best), after = CmsRms(rows);
                double margin = Math.Max(0.03, Math.Max(best.Max(r => r.Noise), rows.Max(r => r.Noise)));
                bool cross = rows.Where((r,i) => r.Delta > best[i].Delta + Math.Max(0.15, margin)).Any();
                bool changed = !state.Skip(8).Take(18).SequenceEqual(run.Selected);
                bool keep = changed && stable && !cross && after + margin < before;
                CmsNote(string.Format(CultureInfo.InvariantCulture,
                    "Passaggio {0} · RMS {1:F3} → {2:F3} · {3}", pass, before, after,
                    !stable ? "deriva del WB2" : cross ? "regressione su un colore" :
                    keep ? "mantenuto per la verifica" : "guadagno insufficiente"));
                if (keep) {
                    best = rows;
                    run.SelectedPass = pass;
                    run.Selected = state.Skip(8).Take(18).ToArray();
                    run.SelectedErrors = best.Select(r => r.Delta).ToArray();
                    if (best.All(r => r.Delta <= JointCms.Target)) {
                        run.StopReason = AdaptiveSearch.Target;
                        break;
                    }
                } else {
                    for (int i = 0; i < 18; i++) CmsWrite(tx, state, 8 + i, run.Selected[i]);
                    if (!CmsNeutral(neutral, CmsRead(tx, grays, "rientro WB2")))
                        throw new InvalidOperationException("WB2 instabile dopo il recupero CMS.");
                    var restored = CmsRead(tx, colors, "rientro colori");
                    if (restored.Where((r,i) => r.Delta > best[i].Delta + Math.Max(0.15, margin)).Any())
                        throw new InvalidOperationException("Recupero CMS non riconfermato.");
                    var fits = run.Fits.Where(f => f.Pass == pass).ToList();
                    bool suspect = fits.Any(f => f.Unreliable);
                    if ((!changed && !suspect) || refinements >= limitsPlan.Refinements || pass == limitsPlan.CmsPasses) {
                        run.StopReason = suspect ? AdaptiveSearch.Model : cross ? "Regressione colore" :
                            !stable ? "Deriva WB2" : fits.Any(f => f.StopReason == AdaptiveSearch.Budget) ?
                            AdaptiveSearch.Budget : AdaptiveSearch.Stalled;
                        break;
                    }
                    refinements++;
                    CmsNote("Rifinitura CMS a ±1 · " + refinements);
                }
            }
            CmsReady(tx);
            // The mode switch itself may cost more than the RGB corrections gained.
            double gain = CmsRms(beforeMode) - CmsRms(best);
            if (gain <= AdaptiveSearch.Margin(Math.Max(beforeMode.Max(r => r.Noise),best.Max(r => r.Noise))) ||
                best.Where((r,i) => r.Delta > beforeMode[i].Delta + Math.Max(0.35,2*Math.Max(r.Noise,beforeMode[i].Noise))).Any()) {
                for (int i = 0; i < 18; i++) CmsWrite(tx,state,8+i,run.Initial[i]);
                tx.EndCms();
                var back = CmsRead(tx,colors,"ripristino pre-CMS");
                if (!CmsNeutral(neutral,CmsRead(tx,grays,"ripristino pre-CMS")) ||
                    back.Where((r,i) => C.Delta(r.XYZ,beforeMode[i].XYZ) > Math.Max(0.35,2*Math.Max(r.Noise,beforeMode[i].Noise))).Any())
                    throw new InvalidOperationException("Stato pre-CMS non riconfermato.");
                run.SelectedPass = 0;
                run.Selected = (int[])run.Initial.Clone();
                run.SelectedErrors = back.Select(r => r.Delta).ToArray();
                run.PreCmsRestored = true;
                CmsNote("Recuperato e riconfermato lo stato precedente al CMS");
            }
            CmsNote("Fine CMS · " + run.StopReason);
        }

        // Keep the 56% gamut holdout and the 24 ColorChecker patches separate:
        // the larger group must not hide a regression in the other one.
        void CheckCmsGroups(DomainVerificationResult gate, List<Reading> pre, List<Reading> post,
            DomainGateCriteria criteria, string phase) {
            foreach (bool chart in new[] { false, true }) {
                Func<Reading,bool> filter = r => !r.P.Grey && (r.P.Color < 0) == chart;
                var a = pre.Where(filter).ToList();
                var b = post.Where(filter).ToList();
                if (a.Count != (chart ? 24 : 6) || a.Count != b.Count)
                    throw new InvalidDataException("Verifica CMS incompleta.");
                double start = CmsRms(a), end = CmsRms(b);
                double tol = Math.Max(criteria.MaxColorDeRegression, 0.85 * a.Concat(b).Max(r => r.Noise));
                double peakBefore = a.Max(r => r.Delta), peakAfter = b.Max(r => r.Delta);
                string note = string.Format(CultureInfo.InvariantCulture,
                    "{0} · {1} · RMS {2:F2} → {3:F2} · media {4:F2} · massimo {5:F2} → {6:F2}", phase,
                    chart ? "ColorChecker" : "Gamut 56%", start, end, b.Average(r => r.Delta), peakBefore, peakAfter);
                LastCms.Verification.Add(note);
                if (Log != null) Log(note);
                if (end > start + tol || peakAfter > peakBefore + tol) {
                    gate.Passed = gate.PassColorDomain = false;
                    gate.RejectionReasons.Add("Regressione CMS · " + note);
                }
            }
        }
    }
}
