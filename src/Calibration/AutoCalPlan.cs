// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace D65Cal {
    internal enum CalProfile { Balance, OnlyWb20, Balance20, OnlyCms, BalanceCms, Balance20Cms, OnlyLight, Map, Gamma, Wb20 }
    internal enum CalResult { Restore, Keep, Ask }
    internal enum LightChoice { Manual, Range }

    // One source of truth for the preview, the confirmation and the actual session.
    internal sealed class AutoCalPlan {
        internal CalProfile Profile;
        internal LightChoice Light;
        internal CalResult Result;
        internal bool Extended, ProbeMap, PostBlack, HdrTone, HdrFine, AdioWb20, Wb20Include5Pct, SkipPreCalBackup;
        internal NitGoal Goal;
        internal AdioIterations Iterations;
        internal CmsPolicy CmsSettings = new CmsPolicy();
        internal int RbIterations = 2;
        internal bool Map { get { return Profile == CalProfile.Map; } }
        internal bool HasCms { get { return Profile == CalProfile.OnlyCms || Profile == CalProfile.BalanceCms || Profile == CalProfile.Balance20Cms; } }
        internal bool HasWb { get { return Profile == CalProfile.Balance || Profile == CalProfile.Balance20 || Profile == CalProfile.BalanceCms || Profile == CalProfile.Balance20Cms; } }
        internal bool HasProfileWb20 { get { return Profile == CalProfile.OnlyWb20 || Profile == CalProfile.Balance20 || Profile == CalProfile.Balance20Cms; } }
        internal bool HasAdioWb20(Setup cfg) { return !cfg.Hdr && (HasProfileWb20 || (AdioWb20 && (HasWb || Profile == CalProfile.Wb20))); }
        internal bool Diagnostic { get { return Map || Profile == CalProfile.Gamma; } }
        internal bool UsesGoal(Setup cfg) { return Profile == CalProfile.OnlyLight && cfg.RelativeSdr && !cfg.Hdr; }
        internal bool CanReview(Setup cfg) {
            return (!cfg.Hdr && cfg.RelativeSdr && (HasWb || HasAdioWb20(cfg) || HasCms || UsesGoal(cfg)))
                || (cfg.IsHdr && Profile == CalProfile.Balance && !HdrTone && !HdrFine);
        }

        internal static string BlockReason(Setup cfg, bool paired, bool unlocked) {
            if (cfg.PatternOnly) return "Solo pattern. In Meter seleziona la sonda oppure il simulatore.";
            if (!cfg.Hardware) return null;
            if (cfg.IsHlg && cfg.PatternSource != PatternSourceKind.Dlna)
                return "HLG richiede sorgente DLNA Live MPEG-TS in Source (DX11 HDMI non supporta HLG).";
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
            if (!cfg.Hdr && !cfg.RelativeSdr && (HasWb || HasAdioWb20(cfg) || Profile == CalProfile.OnlyLight))
                throw new InvalidOperationException("Seleziona SDR Relative Y per WB2, WB20 ADIO e regolazione della luminosità.");
            bool tone = Profile == CalProfile.Gamma;
            bool useAdioWb20 = HasAdioWb20(cfg);
            bool hdrAdioWb2 = cfg.IsHdr && Profile == CalProfile.Balance && !HdrTone && !HdrFine;
            bool runWb20 = Profile == CalProfile.Wb20 || HasProfileWb20 || useAdioWb20 || (cfg.Hdr && HasWb && HdrFine);
            if (runWb20) cfg.Multipoint = true;
            var o = new CalibrationOptions {
                RunWb2 = HasWb || Map, RunCms = HasCms,
                RunWb20 = runWb20,
                UseJointWb20 = useAdioWb20,
                Wb20Include5Pct = useAdioWb20 && Wb20Include5Pct,
                RunEotf = tone || (cfg.Hdr && HasWb && HdrTone), ProbeCurve = tone,
                MapResponse = Map, MapExtended = Map ? Extended : (HasWb && !cfg.Hdr) || hdrAdioWb2,
                MapPanelLight = Map && ProbeMap && cfg.Hardware,
                UseJointWb2 = (HasWb && !cfg.Hdr) || hdrAdioWb2,
                JointCmsOnly = !cfg.Hdr && Profile == CalProfile.OnlyCms,
                LightOnly = Profile == CalProfile.OnlyLight,
                MeasurePostBlack = !Diagnostic && ((!cfg.Hdr && cfg.RelativeSdr && !cfg.OverrideSdrBlack) || (cfg.IsHlg && !cfg.OverrideHlgBlack)) && PostBlack,
                DryRun = Diagnostic || Result == CalResult.Restore,
                AskBeforeKeep = !Diagnostic && Result == CalResult.Ask,
                SkipPreCalBackup = !Diagnostic && !UsesGoal(cfg) && cfg.Hardware && SkipPreCalBackup
            };
            if (o.JointSession) {
                var limits = Iterations ?? new AdioIterations { Minutes = (HasWb || useAdioWb20) && !HasCms ? 120 : 90 };
                o.Iterations = limits.Snapshot();
                if (!HasCms) o.Iterations.Refinements = 0;
                if (o.JointColor) o.Cms22 = CmsSettings.Snapshot();
                if (o.UseJointWb2) {
                    o.RbIterations = RbIterations;
                }
                if (o.UseJointWb2 || o.UseJointWb20) {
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
            var steps = new List<string> { o.SkipPreCalBackup ? "Backup veloce (griglie saltate)" : "Backup" };
            if (!Map) steps.Add("misure iniziali");
            var g = o.Nits;
            if (g != null) steps.Add("luce ±" + NitGoal.Travel + " tacche");
            if (o.RunEotf) steps.Add(o.ProbeCurve ? "mappa gamma e ombre con rientro" : "gamma e ombre");
            var sched = Wb2Schedule.For(cfg);
            string fastTxt = string.Join("/", sched.FastLevels) + sched.LevelUnit;
            string fullTxt = string.Join("/", sched.FullLevels) + sched.LevelUnit;
            if (o.MapResponse) {
                steps.Add("mappa " + (o.MapExtended ? fullTxt : fastTxt));
                if (o.MapPanelLight) steps.Add("luce ±1 se disponibile");
            } else if (o.UseJointWb2) {
                steps.Add("mappa direzionale rapida " + fastTxt);
            }
            if (o.RbIterations.HasValue) {
                steps.Add("ADIO Multi-Scala · avvicinamento rapido WB2");
                if (o.RbIterations > 0) steps.Add("fino a " + o.RbIterations + " ricentraggi con Broyden");
                steps.Add("checkpoint 6 livelli e rifinitura RGB ±1");
            } else if (!Map && o.RunWb2) steps.Add("WB2 classico");
            if (o.UseJointWb2 || o.UseJointWb20) steps.Add("retroilluminazione fissa");
            if (o.RunWb20) steps.Add(o.UseJointWb20
                ? ("WB20 ADIO 2.2 Tikhonov (" + (o.Wb20Include5Pct ? "5–95%" : "10–95%") + " + riga 100%)")
                : "WB20");
            if (o.RunCms) steps.Add(o.JointColor ? "CMS ADIO 2.2 (max " + o.Iterations.CmsPasses + " passaggi)" : "CMS classico");
            if (!Map) steps.Add((o.MeasurePostBlack ? "verifica e nero" : "verifica") +
                (o.UseJointWb20 ? " inter-nodo x2.5%" : "") +
                (o.JointColor ? " con ColorChecker 24" : ""));
            steps.Add(o.DryRun ? "ripristino" : o.AskBeforeKeep ? "conferma manuale" : "mantieni solo se conforme");
            var details = new List<string>();
            if (g != null) details.Add(g.Description());
            if (Map) details.Add("Fino a " + (15 + (o.MapPanelLight ? 2 : 0)) * (o.MapExtended ? 6 : 3) + " patch");
            if (o.UseJointWb2) details.Add("Sonde direzionali " + fastTxt + " · checkpoint " + fullTxt);
            if (o.UseJointWb20) details.Add("Pettine 25/55/85% · Tikhonov a banda ΔE00");
            if (o.Cms22 != null) {
                details.Add("CMS OFAT ±3");
                if (!o.Cms22.Rules.Any(o.Cms22.Blocks)) details.Add("veto CMS non bloccanti");
            }
            if (o.JointSession && !Diagnostic) {
                if (HasWb || HasCms) details.Add("max " + o.Iterations.Candidates + " candidati");
                details.Add("ricerca max " + o.Iterations.Minutes + " min");
            }
            string target = cfg.IsHlg ? "HLG · BT.2100" : (cfg.IsHdr10 ? "HDR10 · PQ" : "SDR · D65 · " + cfg.GammaShortLabel);
            string warn5 = (o.UseJointWb20 && o.Wb20Include5Pct) ? MeterGuidance.Wb20Node5PctWarning(cfg.Meter) : null;
            string warnFast = o.SkipPreCalBackup
                ? "Backup integrale pre-AutoCal saltato (modalità veloce): nessuna scansione 60+18 celle; rollback locale sui soli controlli modificati."
                : null;
            return target + (details.Count == 0 ? "" : " · " + string.Join(" · ",details)) + "\n" + string.Join(" → ", steps) +
                (string.IsNullOrEmpty(warn5) ? "" : "\n⚠ " + warn5) +
                (string.IsNullOrEmpty(warnFast) ? "" : "\n⚠ " + warnFast);
        }
    }
}
