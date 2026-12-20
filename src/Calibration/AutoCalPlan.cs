// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;

namespace D65Cal {
    internal enum CalProfile { Balance, Quick, Grayscale, Full, Custom, Map, BalanceCms, OnlyWb, OnlyCms, OnlyLight, Gamma, GammaWb, FixedWbCms, ExperimentalWb }
    internal enum CalEngine { Joint, Adaptive, Legacy }
    internal enum CalResult { Restore, Keep, Review, Ask }
    internal enum LightChoice { Measured, Manual, Range, Fixed, Probe }

    // One source of truth for the preview, the confirmation and the actual session.
    internal sealed class AutoCalPlan {
        internal CalProfile Profile;
        internal CalEngine Solver;
        internal LightChoice Light;
        internal CalResult Result;
        internal bool Eotf, Wb2 = true, Wb20, Cms, Extended, ProbeMap, PostBlack;
        internal NitGoal Goal;
        internal AdioIterations Iterations = AdioIterations.Preset(1);
        internal int RbIterations = 2;
        internal bool Experimental { get { return Profile == CalProfile.ExperimentalWb; } }
        internal bool Map { get { return Profile == CalProfile.Map; } }
        internal bool HasCms { get { return Profile == CalProfile.Custom ? Cms : Profile == CalProfile.Full || Profile == CalProfile.BalanceCms || Profile == CalProfile.OnlyCms || Profile == CalProfile.FixedWbCms; } }
        internal bool HasWb { get { return !Map && Profile != CalProfile.OnlyLight && Profile != CalProfile.Gamma && Profile != CalProfile.OnlyCms && (Profile != CalProfile.Custom || Wb2); } }
        internal CalEngine Motor(Setup cfg) {
            if (cfg.Hdr || Map) return CalEngine.Legacy;
            if (Experimental || Profile == CalProfile.OnlyLight || Profile == CalProfile.Gamma || Profile == CalProfile.GammaWb) return CalEngine.Joint;
            if (Profile == CalProfile.Custom && !HasWb && !HasCms && !Eotf) return CalEngine.Legacy;
            if (!HasWb && Solver == CalEngine.Adaptive) return CalEngine.Legacy;
            return Profile == CalProfile.Quick ? CalEngine.Adaptive : Solver;
        }
        internal bool AllowLight { get { return Profile == CalProfile.OnlyLight ||
            (HasWb && !Experimental && Profile != CalProfile.OnlyWb && Profile != CalProfile.GammaWb && Profile != CalProfile.FixedWbCms); } }
        internal bool CanTarget(Setup cfg) { return AllowLight && cfg.RelativeSdr && Motor(cfg) == CalEngine.Joint; }
        internal bool UsesGoal(Setup cfg) {
            return CanTarget(cfg) && (Light == LightChoice.Measured || Light == LightChoice.Manual || Light == LightChoice.Range);
        }
        internal bool CanReview(Setup cfg) { return cfg.RelativeSdr && Motor(cfg) != CalEngine.Legacy; }

        internal static string BlockReason(Setup cfg, bool paired, bool unlocked) {
            if (cfg.PatternOnly) return "Solo pattern. In Meter seleziona la sonda oppure il simulatore.";
            if (!cfg.Hardware) return null;
            if (!paired) return "Associa il televisore in Display.";
            if (!unlocked) return "Abilita la scrittura in Display per usare il televisore.";
            return null;
        }

        internal CalibrationOptions Build(Setup cfg) {
            if (!Enum.IsDefined(typeof(CalProfile), Profile) || !Enum.IsDefined(typeof(CalEngine), Solver) ||
                !Enum.IsDefined(typeof(CalResult), Result) || !Enum.IsDefined(typeof(LightChoice), Light))
                throw new InvalidOperationException("Completa la selezione del profilo e del risultato.");
            if (Profile >= CalProfile.OnlyWb && cfg.Hdr) throw new InvalidOperationException("Profilo disponibile in SDR.");
            if (Profile == CalProfile.OnlyLight && !UsesGoal(cfg))
                throw new InvalidOperationException("Scegli un obiettivo di luminanza SDR relativa.");
            if (Map) {
                if (cfg.Hdr) throw new InvalidOperationException("La caratterizzazione richiede SDR.");
                return new CalibrationOptions { MapResponse = true, MapExtended = Extended, MapPanelLight = ProbeMap && cfg.Hardware,
                    RunEotf = false, RunWb2 = true, RunCms = false, DryRun = true };
            }
            bool custom = Profile == CalProfile.Custom;
            bool gray = Profile == CalProfile.Full || Profile == CalProfile.Grayscale;
            var motor = Motor(cfg);
            bool joint = motor == CalEngine.Joint;
            bool curve = custom ? Eotf : gray || Profile == CalProfile.Gamma || Profile == CalProfile.GammaWb;
            var o = new CalibrationOptions {
                RunEotf = curve, RunWb2 = HasWb, RunWb20 = custom ? Wb20 : (gray && !joint),
                JointCmsOnly = joint && HasCms && !HasWb, LightOnly = Profile == CalProfile.OnlyLight,
                ProbeCurve = joint && curve,
                RunCms = HasCms, UseAdioWb2 = HasWb && motor != CalEngine.Legacy,
                UseJointWb2 = HasWb && joint, MapExtended = motor == CalEngine.Joint && Extended,
                MeasurePostBlack = !cfg.Hdr && cfg.RelativeSdr && !cfg.OverrideSdrBlack && PostBlack,
                MapPanelLight = AllowLight && HasWb && joint && Light == LightChoice.Probe && cfg.Hardware,
                DryRun = Result == CalResult.Restore, AskBeforeKeep = Result == CalResult.Ask
            };
            if (o.CurveOnly) { o.DryRun = true; o.AskBeforeKeep = false; }
            if (!o.LightOnly && !o.RunEotf && !o.RunWb2 && !o.RunWb20 && !o.RunCms)
                throw new InvalidOperationException("Scegli almeno uno stadio nel profilo personalizzato.");
            if (Result == CalResult.Review && !CanReview(cfg))
                throw new InvalidOperationException("La richiesta sui compromessi richiede ADIO e SDR Relative Y.");
            if (Experimental) {
                o.RbIterations = RbIterations;
                o.MapExtended = true;
                o.Iterations = AdioIterations.Preset(1);
                o.Iterations.Minutes = 120;
                o.Iterations.Refinements = 0;
                o.ValidateExperimental(cfg);
            } else if (o.JointSession) o.Iterations = Iterations.Snapshot();
            if (o.JointColor && cfg.Limit < o.MinimumCmsTrials)
                throw new InvalidOperationException(JointCms.BudgetMessage(o.MinimumCmsTrials));
            if (UsesGoal(cfg)) {
                if (cfg.Limit < 15) throw new InvalidOperationException("Servono almeno 15 prove per il ciclo di luminanza.");
                o.Nits = Goal == null ? new NitGoal() : Goal.Copy();
                o.Nits.Mode = Light == LightChoice.Measured ? WhiteMode.Measured :
                    Light == LightChoice.Range ? WhiteMode.Range : WhiteMode.Manual;
                o.Nits.Passes = o.Iterations.WbPasses;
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
            if (o.MapResponse || o.UseJointWb2) {
                steps.Add("mappa " + (o.MapExtended ? "20/30/50/80/90/100%" : "30/80/100%"));
                if (o.MapPanelLight) steps.Add("luce ±1 se disponibile");
            }
            if (Experimental) {
                steps.Add("ADIO 2.2 · WB2 RGB");
                if (o.RbIterations > 0) steps.Add("fino a " + o.RbIterations + " iterazioni RB a verde fisso");
                steps.Add("nuova mappa RGB ±2");
                steps.Add("rifinitura RGB ±1");
            } else if (!Map && o.RunWb2) steps.Add("WB2 " + (o.UseJointWb2 ? "ADIO v2.1" : o.UseAdioWb2 ? "ADIO v1.2" : "classico"));
            if (g != null && o.RunWb2) steps.Add("ricontrollo luce");
            if (o.RunWb20) steps.Add("WB20");
            if (o.RunCms) steps.Add(o.JointColor ? "CMS ADIO v2.1 (max " + o.Iterations.CmsPasses + " passaggi)" : "CMS classico");
            if (!Map) steps.Add((o.MeasurePostBlack ? "verifica e nero" : "verifica") + (o.JointColor ? " con ColorChecker 24" : ""));
            steps.Add(o.DryRun ? "ripristino" : o.AskBeforeKeep ? "conferma manuale" :
                Result == CalResult.Review ? "chiedi sui compromessi" : "mantieni solo se conforme");
            int axes = o.MapPanelLight ? 7 : 6;
            int patches = (3 + 2*axes + (o.UseJointWb2 && o.MapExtended ? 1 : 0)) * (o.MapExtended ? 6 : 3);
            if (o.UseJointWb2 && o.JointColor) patches += (2 + 2*axes) * (o.MapExtended ? 3 : 1);
            string detail = "";
            if (g != null) {
                string white = g.Mode == WhiteMode.Measured ? "bianco iniziale ±" + g.Tolerance.ToString("0.##", CultureInfo.InvariantCulture) + " nit" : g.Description();
                detail = string.Format(CultureInfo.InvariantCulture,
                    o.LightOnly ? "{0}" : "{0} · {1} patch per mappa completa", white, patches);
            } else if (Map || o.UseJointWb2) {
                detail = "Fino a " + patches + " patch per mappa · Gain e Offset RGB ±2";
            }
            if (o.ProbeCurve) detail += " · gamma e ombre temporanei";
            if (o.JointColor && o.UseJointWb2) detail += " · sonde colore incrociate";
            if (Experimental) detail += " · luce fissa · ricerca max " + o.Iterations.Minutes + " min";
            else if (o.UseJointWb2) {
                var it = o.Iterations;
                detail += " · max " + it.Candidates + " candidati per mappa" + (o.RunCms ? " e per colore" : "") +
                    " · WB2 fino a " + it.WbPasses + " passaggi · " + it.Refinements + " rifiniture · " + it.Minutes + " min";
            }
            string target = cfg.Hdr ? "HDR10 · PQ" : "SDR · D65 · " + cfg.GammaShortLabel;
            return target + (detail == "" ? "" : " · " + detail) + "\n" + string.Join(" → ", steps);
        }
    }
}
