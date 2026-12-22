// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace D65Cal {
    internal enum CalProfile { Balance, OnlyCms, BalanceCms, OnlyLight, Map, Gamma, Wb20 }
    internal enum CalResult { Restore, Keep, Ask }
    internal enum LightChoice { Manual, Range }

    // One source of truth for the preview, the confirmation and the actual session.
    internal sealed class AutoCalPlan {
        internal CalProfile Profile;
        internal LightChoice Light;
        internal CalResult Result;
        internal bool Extended, ProbeMap, PostBlack, HdrTone, HdrFine;
        internal NitGoal Goal;
        internal AdioIterations Iterations;
        internal CmsPolicy CmsSettings = new CmsPolicy();
        internal int RbIterations = 2;
        internal bool Map { get { return Profile == CalProfile.Map; } }
        internal bool HasCms { get { return Profile == CalProfile.OnlyCms || Profile == CalProfile.BalanceCms; } }
        internal bool HasWb { get { return Profile == CalProfile.Balance || Profile == CalProfile.BalanceCms; } }
        internal bool Diagnostic { get { return Map || Profile == CalProfile.Gamma; } }
        internal bool UsesGoal(Setup cfg) { return Profile == CalProfile.OnlyLight && cfg.RelativeSdr && !cfg.Hdr; }
        internal bool CanReview(Setup cfg) { return cfg.RelativeSdr && !cfg.Hdr && (HasWb || HasCms || UsesGoal(cfg)); }

        internal static string BlockReason(Setup cfg, bool paired, bool unlocked) {
            if (cfg.PatternOnly) return "Solo pattern. In Meter seleziona la sonda oppure il simulatore.";
            if (!cfg.Hardware) return null;
            if (!paired) return "Associa il televisore in Display.";
            if (!unlocked) return "Abilita la scrittura in Display per usare il televisore.";
            return null;
        }

        internal CalibrationOptions Build(Setup cfg) {
            if (!Enum.IsDefined(typeof(CalProfile), Profile) || !Enum.IsDefined(typeof(CalResult), Result) ||
                !Enum.IsDefined(typeof(LightChoice), Light))
                throw new InvalidOperationException("Completa la selezione del workflow e del risultato.");
            if (cfg.Hdr && (Diagnostic || Profile == CalProfile.OnlyLight))
                throw new InvalidOperationException("Strumento disponibile solo in SDR.");
            if (!cfg.Hdr && !cfg.RelativeSdr && (HasWb || Profile == CalProfile.OnlyLight))
                throw new InvalidOperationException("Seleziona SDR Relative Y per WB2 e regolazione della luminosità.");
            bool tone = Profile == CalProfile.Gamma;
            var o = new CalibrationOptions {
                RunWb2 = HasWb || Map, RunCms = HasCms,
                RunWb20 = Profile == CalProfile.Wb20 || (cfg.Hdr && HasWb && HdrFine),
                RunEotf = tone || (cfg.Hdr && HasWb && HdrTone), ProbeCurve = tone,
                MapResponse = Map, MapExtended = Map ? Extended : HasWb && !cfg.Hdr,
                MapPanelLight = Map && ProbeMap && cfg.Hardware,
                UseJointWb2 = HasWb && !cfg.Hdr,
                JointCmsOnly = !cfg.Hdr && Profile == CalProfile.OnlyCms,
                LightOnly = Profile == CalProfile.OnlyLight,
                MeasurePostBlack = !Diagnostic && !cfg.Hdr && cfg.RelativeSdr && !cfg.OverrideSdrBlack && PostBlack,
                DryRun = Diagnostic || Result == CalResult.Restore,
                AskBeforeKeep = !Diagnostic && Result == CalResult.Ask
            };
            if (o.JointSession) {
                var limits = Iterations ?? new AdioIterations { Minutes = HasWb && !HasCms ? 120 : 90 };
                o.Iterations = limits.Snapshot();
                if (!HasCms) o.Iterations.Refinements = 0;
                if (o.JointColor) o.Cms22 = CmsSettings.Snapshot();
                if (o.UseJointWb2) {
                    o.RbIterations = RbIterations;
                    o.ValidateWb22(cfg);
                }
                if (o.JointColor && cfg.Limit < o.MinimumCmsTrials)
                    throw new InvalidOperationException(JointCms.BudgetMessage(o.MinimumCmsTrials));
            }
            if (o.LightOnly) {
                if (cfg.Limit < 15) throw new InvalidOperationException("Servono almeno 15 prove per la luminosità.");
                o.Nits = Goal == null ? new NitGoal() : Goal.Copy();
                o.Nits.Mode = Light == LightChoice.Range ? WhiteMode.Range : WhiteMode.Manual;
                o.Nits.Minutes = o.Iterations.Minutes;
                o.Nits.Validate(cfg);
            }
            return o;
        }

        internal string Summary(Setup cfg, CalibrationOptions o) {
            var steps = new List<string> { "Backup" };
            if (!Map) steps.Add("misure iniziali");
            var g = o.Nits;
            if (g != null) steps.Add("luce ±" + NitGoal.Travel + " tacche");
            if (o.RunEotf) steps.Add(o.ProbeCurve ? "mappa gamma e ombre con rientro" : "gamma e ombre");
            if (o.MapResponse) {
                steps.Add("mappa " + (o.MapExtended ? "20/30/50/80/90/100%" : "30/80/100%"));
                if (o.MapPanelLight) steps.Add("luce ±1 se disponibile");
            } else if (o.UseJointWb2) {
                steps.Add("mappa direzionale rapida 30/80/100%");
            }
            if (o.RbIterations.HasValue) {
                steps.Add("ADIO Multi-Scala · avvicinamento rapido WB2");
                if (o.RbIterations > 0) steps.Add("fino a " + o.RbIterations + " ricentraggi con Broyden");
                steps.Add("checkpoint 6 livelli e rifinitura RGB ±1");
            } else if (!Map && o.RunWb2) steps.Add("WB2 classico");
            if (o.UseJointWb2) steps.Add("retroilluminazione fissa");
            if (o.RunWb20) steps.Add("WB20");
            if (o.RunCms) steps.Add(o.JointColor ? "CMS ADIO 2.2 (max " + o.Iterations.CmsPasses + " passaggi)" : "CMS classico");
            if (!Map) steps.Add((o.MeasurePostBlack ? "verifica e nero" : "verifica") + (o.JointColor ? " con ColorChecker 24" : ""));
            steps.Add(o.DryRun ? "ripristino" : o.AskBeforeKeep ? "conferma manuale" : "mantieni solo se conforme");
            var details = new List<string>();
            if (g != null) details.Add(g.Description());
            if (Map) details.Add("Fino a " + (15 + (o.MapPanelLight ? 2 : 0)) * (o.MapExtended ? 6 : 3) + " patch");
            if (o.UseJointWb2) details.Add("Sonde direzionali 30/80/100% · checkpoint 20/30/50/80/90/100%");
            if (o.Cms22 != null) {
                details.Add("CMS OFAT ±3");
                if (!o.Cms22.Rules.Any(o.Cms22.Blocks)) details.Add("veto CMS non bloccanti");
            }
            if (o.JointSession && !Diagnostic) {
                if (HasWb || HasCms) details.Add("max " + o.Iterations.Candidates + " candidati");
                details.Add("ricerca max " + o.Iterations.Minutes + " min");
            }
            string target = cfg.Hdr ? "HDR10 · PQ" : "SDR · D65 · " + cfg.GammaShortLabel;
            return target + (details.Count == 0 ? "" : " · " + string.Join(" · ",details)) + "\n" + string.Join(" → ", steps);
        }
    }
}
