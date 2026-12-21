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
        public int[] Support = new int[3];
        public double SelectedNoise;
        public bool DirectSelection;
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
        public int Passes, Trials, SelectedPass, Writes, ProbeReads, ProbeWrites;
        public CmsPolicy Policy;
        internal List<Reading> BeforeMode, Neutral;
        internal List<string> Notices = new List<string>();
        public string Version { get { return Policy == null ? "v2.1" : "2.2"; } }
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
            return "CMS ADIO richiede almeno " + minimum + " prove in Targets per questo profilo.";
        }
        internal const double Target = 1.0;
        // Signed offsets on a 0..100 slider. No aliasing even across recentered passes.
        internal static int Key(int r, int g, int b) { return ((r + 100)*201 + g + 100)*201 + b + 100; }

        internal static int[] Predict(Setup c, V origin, V target, V[] slopes,
            int[] lo, int[] hi, out double error, HashSet<int> seen = null) {
            var best = new int[3];
            error = c.Delta(origin, target);
            double bestCost = error;
            for (int r = lo[0]; r <= hi[0]; r++)
                for (int g = lo[1]; g <= hi[1]; g++)
                    for (int b = lo[2]; b <= hi[2]; b++) {
                        if (seen != null && seen.Contains(Key(r,g,b))) continue;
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
            if (Log != null) Log("ADIO " + LastCms.Version + " · CMS · " + text);
            if (Explain != null) Explain(text);
        }

        void CmsReady(Transaction tx) {
            Stop.ThrowIfCancellationRequested();
            CheckNitTime();
            VerifySignalBetweenStages("CMS ADIO " + LastCms.Version);
            AssertLutClean("CMS ADIO " + LastCms.Version);
            tx.VerifyCurrent();
        }

        void CmsWrite(Transaction tx, int[] state, int index, int value) {
            if (state[index] == value) return;
            CmsReady(tx);
            tx.Set(index, value);
            LastCms.Writes++;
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

        static bool SameCmsContext(int[] a, int[] b) {
            return a.Length == b.Length && !a.Where((v,k) => (k < 8 || k >= 26) && v != b[k]).Any();
        }

        bool ReusableAxis(CmsAxisFit prior, int[] state, int index) {
            if (prior == null || prior.Pass != LastCms.SelectedPass || prior.Unreliable) return false;
            if (LastCms.Policy == null) {
                if (!prior.Selected || !SameSurround(prior.Context,state,index)) return false;
            } else if (!prior.Measured.HasValue || !prior.Slopes.Any(v => v.Norm > 0) ||
                !SameCmsContext(prior.Context,state)) return false;
            // An accepted pass can leave one axis at its measured centre.
            return prior.Center.Select((v,i) => v + (prior.Selected ? prior.Delta[i] : 0))
                .SequenceEqual(state.Skip(index).Take(3));
        }

        static int CmsKey(int[] d) { return JointCms.Key(d[0],d[1],d[2]); }

        void CmsAxis(IControls tv, Transaction tx, int[] state, Patch patch, int pass, int stage, int stages, int limit, Reading previousBest = null, int[] previousDelta = null, int tried = 0) {
            int index = 8 + 3 * patch.Color;
            var one = new List<Patch> { patch };
            var center = CmsRead(tx, one, "base " + pass)[0];
            var fit = new CmsAxisFit { Name = Patterns.Six[patch.Color], Axis = patch.Color,
                Pass = pass, Context = (int[])state.Clone(), Center = state.Skip(index).Take(3).ToArray(), BaseId = center.Id, Before = center.Delta };
            var prior = LastCms.Fits.LastOrDefault(x => x.Axis == patch.Color);
            LastCms.Fits.Add(fit);
            EmitProgress("CMS ADIO " + LastCms.Version, fit.Name + " · passaggio " + pass, stage, stages, center.Delta, "ΔE00");
            if (center.Delta <= JointCms.Target) { fit.Decision = fit.StopReason = AdaptiveSearch.Target; return; }

            bool adaptive = LastCms.Policy != null;
            int step = adaptive ? (pass == 1 ? 3 : pass == 2 ? 2 : 1) : (pass == 1 ? 2 : 1);
            var policy = LastCms.Limits;
            // Keep the accepted axis and all non-CMS controls fixed. Other CMS axes
            // may have moved. A fresh optical centre anchors the previous derivatives.
            fit.Reused = tried == 0 && ReusableAxis(prior,state,index) &&
                C.Delta(prior.SelectedXYZ, center.XYZ) <= Math.Max(0.15, adaptive ?
                    Math.Sqrt(center.Noise*center.Noise + prior.SelectedNoise*prior.SelectedNoise) : center.Noise);
            if (fit.Reused) {
                fit.Slopes = (V[])prior.Slopes.Clone();
                fit.Support = (int[])prior.Support.Clone();
                CmsNote(fit.Name + " · pendenze riancorate");
            }
            if (adaptive && !fit.Reused && limit - Trials < 7) {
                fit.Decision = fit.StopReason = AdaptiveSearch.Budget;
                return;
            }
            Reading best = center;
            // A bad prediction invalidates the slopes, not a measured improvement.
            // A winning trial carried into a new fit still needs a fresh confirmation.
            if (previousBest != null && previousDelta != null && previousBest.Delta +
                AdaptiveSearch.Margin(Math.Max(center.Noise,previousBest.Noise)) < center.Delta) {
                best = previousBest;
                fit.Delta = previousDelta;
                fit.Winner = "Prova prima della rimappatura";
            }
            var seen = new HashSet<int>();
            foreach (var old in LastCms.Fits.Where(f => f != fit && f.Axis == fit.Axis && SameSurround(f.Context, state, index)))
                foreach (var a in old.Attempts) {
                    var d = a.Delta.Select((v,i) => v + old.Center[i] - fit.Center[i]).ToArray();
                    if (adaptive || d.All(v => Math.Abs(v) <= 2)) seen.Add(CmsKey(d));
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
                    else if (adaptive) {
                        lo[i] = Math.Max(lo[i], -fit.Support[i]);
                        hi[i] = Math.Min(hi[i], fit.Support[i]);
                    }
                    continue;
                }
                int radius = adaptive ? 3 : step;
                var probes = new Dictionary<int,Reading>();
                for (int round = 0; ; round++) {
                    int low = Math.Max(-radius, tv.MinBound(k) - v);
                    int high = Math.Min(radius, tv.MaxBound(k) - v);
                    int initialWrites = LastCms.Writes;
                    Reading[] samples = { center, center };
                    for (int side = 0; side < 2; side++) {
                        int d = side == 0 ? low : high;
                        int slot = 2*i + side;
                        fit.Steps[slot] = d;
                        if (d != 0 && adaptive && probes.ContainsKey(d)) {
                            samples[side] = probes[d];
                        } else if (d != 0) {
                            CmsWrite(tx, state, k, v + d);
                            Trials++; LastCms.Trials++;
                            LastCms.ProbeReads++;
                            samples[side] = CmsRead(tx, one, "mappa " + fit.Name + " " + "RGB"[i] + " " + d)[0];
                            int[] move = new int[3];
                            move[i] = d;
                            seen.Add(CmsKey(move));
                            var sample = probes[d] = samples[side];
                            var probe = new CmsCandidate { ReadingId = sample.Id, Delta = move, Source = "Mappa",
                                Measured = sample.Delta, Outcome = "Sonda" };
                            fit.Attempts.Add(probe);
                            if ((!adaptive || Math.Abs(d) <= step) && sample.Delta < best.Delta && sample.Delta +
                                AdaptiveSearch.Margin(Math.Max(center.Noise, sample.Noise)) < center.Delta) {
                                best = sample;
                                fit.Delta = move;
                                fit.Winner = probe.Source;
                                probe.Outcome = "Miglioramento misurato";
                            }
                            if (!adaptive) CmsWrite(tx, state, k, v);
                        }
                        fit.ProbeIds[slot] = samples[side].Id;
                    }
                    CmsWrite(tx, state, k, v);
                    LastCms.ProbeWrites += LastCms.Writes - initialWrites;
                    double signal = C.Delta(samples[1].XYZ, samples[0].XYZ);
                    double threshold = Math.Max(0.03, Math.Sqrt(samples[0].Noise*samples[0].Noise+samples[1].Noise*samples[1].Noise));
                    bool weak = signal <= threshold;
                    bool curved = high == -low && C.Delta((samples[1].XYZ+samples[0].XYZ)*0.5,center.XYZ) >
                        Math.Max(0.5,3*Math.Max(threshold,center.Noise));
                    int next = adaptive ? (curved && radius > 1 ? (radius >= 3 ? 2 : 1) :
                        weak && !curved && radius == 3 ? 5 : 0) :
                        (weak && step == 1 && signal > 0 ? 2 : curved && step == 2 ? 1 : 0);
                    bool room = next > 0 && (adaptive ?
                        Math.Min(next,v-tv.MinBound(k)) != -low || Math.Min(next,tv.MaxBound(k)-v) != high :
                        v-next >= tv.MinBound(k) && v+next <= tv.MaxBound(k));
                    if (room && limit - Trials >= 2*(2-i) + 3 &&
                        (adaptive ? round < 2 : round == 0 && policy.Refinements > 0)) {
                        radius = next;
                        if (!adaptive) { lo[i] = -next; hi[i] = next; }
                        CmsNote(fit.Name + " " + "RGB"[i] + (curved ? " · curvatura" : " · segnale debole") + " · rimisuro a ±" + next);
                        continue;
                    }
                    if (weak || curved) {
                        lo[i] = hi[i] = 0;
                        CmsNote(fit.Name + " " + "RGB"[i] + " · pendenza esclusa");
                    } else {
                        fit.Support[i] = radius;
                        lo[i] = Math.Max(lo[i], low);
                        hi[i] = Math.Min(hi[i], high);
                        fit.Slopes[i] = (samples[1].XYZ - samples[0].XYZ) * (1.0 / (high - low));
                    }
                    break;
                }
            }

            Reading lastCandidate = null;
            int misses = 0;
            fit.StopReason = AdaptiveSearch.Candidates;
            for (int n = tried; n < policy.Candidates; n++) {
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
                lastCandidate = candidate;
                var attempt = new CmsCandidate { ReadingId = candidate.Id, Delta = delta,
                    Source = empirical ? "Vicinato" : "Modello", Predicted = empirical ? 0 : predicted,
                    Measured = candidate.Delta, Error = empirical ? 0 : C.Delta(candidate.XYZ, expected) };
                fit.Attempts.Add(attempt);
                double margin = AdaptiveSearch.Margin(Math.Max(best.Noise, candidate.Noise));
                if (!empirical) {
                    if (!(attempt.Error <= Math.Max(1.0, 3 * margin))) {
                        fit.Unreliable = attempt.PredictionFailed = true;
                        fit.StopReason = AdaptiveSearch.Model;
                        if (adaptive && fit.Reused && limit - Trials >= 7) {
                            fit.Decision = "Riutilizzo inattendibile · nuova mappa locale";
                            attempt.Outcome = fit.Decision;
                            for (int j = 0; j < 3; j++) CmsWrite(tx,state,index+j,fit.Center[j]);
                            bool improved = candidate.Delta + margin < best.Delta;
                            CmsAxis(tv,tx,state,patch,pass,stage,stages,limit,
                                improved ? candidate : best,improved ? delta : fit.Delta,n+1);
                            return;
                        }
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
            fit.DirectSelection = adaptive && best == lastCandidate && !fit.Unreliable &&
                fit.Center.Select((v,i) => v + fit.Delta[i]).SequenceEqual(state.Skip(index).Take(3));
            if (fit.DirectSelection) {
                tx.VerifyCurrent();
            } else if (best != center && Trials < limit) {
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
            fit.Decision = (fit.DirectSelection ? "Ultima misura · " : fit.Selected ? fit.Winner + " riconfermata · " : "Centro · ") + fit.StopReason;
            fit.SelectedXYZ = best.XYZ;
            fit.SelectedNoise = best.Noise;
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

        void RestorePreCms(Transaction tx, int[] state, string reason) {
            var run = LastCms;
            for (int i = 0; i < 18; i++) CmsWrite(tx,state,8+i,run.Initial[i]);
            tx.EndCms();
            var colors = run.BeforeMode.Select(r => r.P).ToList();
            var grays = run.Neutral.Select(r => r.P).ToList();
            var back = CmsRead(tx,colors,"ripristino pre-CMS");
            if (!CmsNeutral(run.Neutral,CmsRead(tx,grays,"ripristino pre-CMS")) ||
                back.Where((r,i) => C.Delta(r.XYZ,run.BeforeMode[i].XYZ) >
                    Math.Max(0.35,2*Math.Max(r.Noise,run.BeforeMode[i].Noise))).Any())
                throw new InvalidOperationException("Stato pre-CMS non riconfermato.");
            run.SelectedPass = 0;
            run.Selected = (int[])run.Initial.Clone();
            run.SelectedErrors = back.Select(r => r.Delta).ToArray();
            run.PreCmsRestored = true;
            run.StopReason = reason;
            CmsNote(reason + " · recuperato e riconfermato lo stato precedente al CMS");
        }

        int CmsReserve(int axis, int[] state) {
            if (LastCms.Policy == null) return 7;
            var prior = LastCms.Fits.LastOrDefault(f => f.Axis == axis);
            return ReusableAxis(prior,state,8+3*axis) ? 2 : 7;
        }

        void RunJointCms(IControls tv, Transaction tx, int[] state, int stage, int stages, AdioIterations limitsPlan, CmsPolicy policy) {
            var run = LastCms = new CmsRun { Policy = policy, Limits = limitsPlan, Wb = state.Take(6).ToArray() };
            var grays = new[] {30,80,100}.Select(l => Patterns.Gray(C, l)).ToList();
            var colors = Enumerable.Range(0,6).Select(i => Patterns.Colour75(C, i, 0.75)).ToList();
            var neutral = CmsRead(tx, grays, "WB2 fissato");
            run.Neutral = neutral;
            run.AnchorErrors = neutral.Select(r => r.Delta).ToArray();
            var limits = C.ActiveGoal ?? new NitGoal();
            if (policy != null) {
                double mean = run.AnchorErrors.Take(2).Average(), peak = run.AnchorErrors.Take(2).Max();
                bool blocked = CmsIssue(policy.InitialMean,mean > policy.InitialMean.Threshold,mean.ToString("F2"));
                blocked |= CmsIssue(policy.InitialMax,peak > policy.InitialMax.Threshold,peak.ToString("F2"));
                if (blocked) {
                    run.PreCmsRestored = true;
                    run.StopReason = "WB2 fuori fascia · CMS non avviato";
                    CmsNote(run.StopReason);
                    return;
                }
            } else if (neutral.Take(2).Average(r => r.Delta) > limits.WarnMeanDe ||
                neutral.Take(2).Max(r => r.Delta) > limits.WarnMaxDe ||
                (C.ActiveGoal != null && limits.Distance(neutral[2].XYZ.Y) > limits.Warning)) {
                CmsNote(string.Format(CultureInfo.InvariantCulture,
                    "WB2 oltre la fascia di avviso · ΔE00 30% {0:F2}, 80% {1:F2}, bianco {2:F2} nit.",
                    neutral[0].Delta, neutral[1].Delta, neutral[2].XYZ.Y));
                throw new InvalidOperationException("WB2 fuori tolleranza. CMS non avviato, ripristino del backup.");
            }
            var beforeMode = run.BeforeMode = CmsRead(tx, colors, "prima della modalità CMS");
            CmsReady(tx);
            tx.PrepareStage(false, true);
            var snapshot = tv.Snapshot();
            if (snapshot.Length != state.Length || !SameCmsContext(snapshot,state))
                throw new InvalidOperationException("Registri esterni al CMS cambiati durante l’attivazione.");
            Array.Copy(snapshot,state,state.Length);
            run.Initial = run.Selected = state.Skip(8).Take(18).ToArray();
            var activated = CmsRead(tx,grays,"attivazione");
            if (CmsNeutralVeto(neutral,activated,"Attivazione Custom")) {
                if (policy == null) throw new InvalidOperationException("Attivazione CMS altera il WB2. Ripristino del backup.");
                RestorePreCms(tx,state,"Custom altera i grigi");
                return;
            }
            var best = CmsRead(tx, colors, "iniziale");
            run.InitialErrors = run.SelectedErrors = best.Select(r => r.Delta).ToArray();
            var selectedNeutral = activated;
            int refinements = 0;
            run.StopReason = AdaptiveSearch.Passes;
            for (int pass = 1; pass <= limitsPlan.CmsPasses; pass++) {
                if (best.All(r => r.Delta <= JointCms.Target)) {
                    run.StopReason = AdaptiveSearch.Target;
                    break;
                }
                // Once the first sweep has been checked, revisit only axes with residuals.
                // All six colours still participate in the cross-check after every sweep.
                var active = colors.Where(p => (policy == null && pass == 1) || best[p.Color].Delta > JointCms.Target).ToArray();
                int reserve = active.Sum(p => CmsReserve(p.Color,state));
                if (C.Limit - Trials < reserve) {
                    if (pass == 1) throw new InvalidOperationException("Prove insufficienti per il CMS ADIO.");
                    CmsNote("Prove insufficienti per un altro passaggio completo.");
                    run.StopReason = AdaptiveSearch.Budget;
                    break;
                }
                run.Passes = pass;
                for (int i = 0; i < active.Length; i++) {
                    reserve -= CmsReserve(active[i].Color,state);
                    CmsAxis(tv, tx, state, active[i], pass, stage, stages, C.Limit - reserve);
                }
                // Recheck all six, including those optimized earlier in this pass.
                var rows = CmsRead(tx, colors, "controllo " + pass);
                var passNeutral = CmsRead(tx, grays, "grigi " + pass);
                bool stable = !CmsNeutralVeto(neutral,passNeutral,"Passaggio " + pass);
                double before = CmsRms(best), after = CmsRms(rows);
                double margin = Math.Max(0.03, Math.Max(best.Max(r => r.Noise), rows.Max(r => r.Noise)));
                bool cross = policy != null ? CmsColorVeto(best,rows,"Passaggio " + pass) : rows.Where((r,i) => r.Delta > best[i].Delta + Math.Max(0.15, margin)).Any();
                bool changed = !state.Skip(8).Take(18).SequenceEqual(run.Selected);
                bool keep = changed && stable && !cross && after + margin < before;
                CmsNote(string.Format(CultureInfo.InvariantCulture,
                    "Passaggio {0} · RMS {1:F3} → {2:F3} · {3}", pass, before, after,
                    !stable ? "deriva del WB2" : cross ? "regressione su un colore" :
                    keep ? "mantenuto per la verifica" : "guadagno insufficiente"));
                if (keep) {
                    selectedNeutral = passNeutral;
                    best = rows;
                    run.SelectedPass = pass;
                    run.Selected = state.Skip(8).Take(18).ToArray();
                    run.SelectedErrors = best.Select(r => r.Delta).ToArray();
                    if (best.All(r => r.Delta <= JointCms.Target)) {
                        run.StopReason = AdaptiveSearch.Target;
                        break;
                    }
                } else {
                    if (policy != null && !stable) {
                        RestorePreCms(tx,state,"Deriva dei grigi");
                        return;
                    }
                    if (changed || policy == null) {
                        for (int i = 0; i < 18; i++) CmsWrite(tx,state,8+i,run.Selected[i]);
                        if (!CmsNeutral(policy == null ? neutral : selectedNeutral,CmsRead(tx,grays,"rientro WB2"))) {
                            if (policy == null) throw new InvalidOperationException("WB2 instabile dopo il recupero CMS.");
                            RestorePreCms(tx,state,"WB2 instabile al rientro");
                            return;
                        }
                        var restored = CmsRead(tx,colors,"rientro colori");
                        if (restored.Where((r,i) => (policy == null || r.Delta > JointCms.Target) &&
                            r.Delta > best[i].Delta + Math.Max(0.15,margin)).Any()) {
                            if (policy == null) throw new InvalidOperationException("Recupero CMS non riconfermato.");
                            RestorePreCms(tx,state,"Colori instabili al rientro");
                            return;
                        }
                    }
                    var fits = run.Fits.Where(f => f.Pass == pass).ToList();
                    bool suspect = fits.Any(f => f.Unreliable);
                    if ((!changed && !suspect) || refinements >= limitsPlan.Refinements || pass == limitsPlan.CmsPasses) {
                        run.StopReason = suspect ? AdaptiveSearch.Model : cross ? "Regressione colore" :
                            !stable ? "Deriva WB2" : fits.Any(f => f.StopReason == AdaptiveSearch.Budget) ?
                            AdaptiveSearch.Budget : AdaptiveSearch.Stalled;
                        break;
                    }
                    refinements++;
                    CmsNote("Rifinitura CMS a ±" + (policy != null && pass == 1 ? 2 : 1) + " · " + refinements);
                }
            }
            CmsReady(tx);
            // The mode switch itself may cost more than the RGB corrections gained.
            double gain = CmsRms(beforeMode) - CmsRms(best);
            double noise = Math.Max(beforeMode.Max(r => r.Noise),best.Max(r => r.Noise));
            bool reject = policy == null ? gain <= AdaptiveSearch.Margin(noise) ||
                best.Where((r,i) => r.Delta > beforeMode[i].Delta + Math.Max(0.35,2*Math.Max(r.Noise,beforeMode[i].Noise))).Any() :
                CmsGainVeto(gain,noise,"Rispetto a prima del CMS") || CmsColorVeto(beforeMode,best,"Rispetto a prima del CMS");
            if (reject) RestorePreCms(tx,state,"CMS senza vantaggio confermato");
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
