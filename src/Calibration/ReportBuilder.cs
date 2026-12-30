// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace D65Cal {
    public sealed class Report : IDisposable {
        readonly Setup c;
        internal static string Archive = "sessioni";
        readonly StreamWriter log;
        readonly StreamWriter raw;
        readonly StreamWriter table;
        readonly Dictionary<string, List<Reading>> series = new Dictionary<string, List<Reading>>();
        public readonly string Name;
        readonly string folder;
        public Action<string, Reading> Notify;
        public double PreRefWhite = double.NaN;
        public double PostRefWhite = double.NaN;
        public double PreRefBlack = double.NaN;
        public double PostRefBlack = double.NaN;
        public SignalAuditResult SignalCheck;
        public DomainVerificationResult DomainVerification;
        public DisplayResponse Response;
        public AdioSession Learning;
        public JointRun Joint;
        public Wb20Run Wb20;
        public CmsRun Cms;
        public NitRun NitRun;
        public DomainVerificationResult CandidateGate;
        public DiscoveryReport Discovery;
        public string ReviewDecision;
        internal void RebasePre(List<Reading> rows) { series["Prima"] = new List<Reading>(rows); }
        public string LutSessionSummary = "";
        int id;

        // Approximate CIE 1931 2-deg spectral locus horseshoe (380nm..700nm) for offline SVG diagram
        static readonly double[,] SpectralLocus = {
            {0.1741,0.0050},{0.1733,0.0048},{0.1714,0.0051},{0.1669,0.0065},{0.1566,0.0177},{0.1440,0.0297},
            {0.1241,0.0578},{0.0913,0.1327},{0.0454,0.2950},{0.0082,0.5384},{0.0139,0.7502},{0.0743,0.8338},
            {0.1547,0.8059},{0.2296,0.7543},{0.3016,0.6923},{0.3731,0.6245},{0.4441,0.5547},{0.5125,0.4866},
            {0.5752,0.4242},{0.6270,0.3725},{0.6658,0.3340},{0.6915,0.3083},{0.7079,0.2920},{0.7219,0.2781},
            {0.7347,0.2653}
        };

        public Report(Setup setup, string job) {
            c = setup;
            Name = (c.Hardware ? "MISURA-" : "SIM-") + (c.IsHlg ? "HLG-" : (c.IsHdr10 ? "HDR10-" : "SDR-"))
                + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-"
                + Guid.NewGuid().ToString("N").Substring(0, 5);
            folder = Local.Folder(Archive + "\\" + Name);
            Local.Verified(FileName("condizioni.json"), new JavaScriptSerializer().Serialize(c.ReportCopy()));
            log = Writer("registro.txt");
            table = Writer("risultati.csv");
            raw = Writer("campioni.csv");
            raw.WriteLine("id,replica,X,Y,Z");
            table.WriteLine("id,fase,stimolo,R,G,B,area_pct,sfondo,master_nit,MaxCLL,MaxFALL,Xrif,Yrif,Zrif,X,Y,Z,x,y,sdX,sdY,sdZ,deltaE,rumoreDE,errore_nit,errore_pct,gamma,CCT_K,Duv,roll_off,gamut_clip,valido,R_pct,G_pct,B_pct,delta_raggio_uv,stato,consiglio,qualita,foto_valido,croma_valido,gamma_target,oltre_MaxCLL,origine_nero");
            Log(job + " | " + c.Context + (c.IsHlg ? " | HLG γ=" + c.EffectiveHlgGamma.ToString("F2", CultureInfo.InvariantCulture) : (c.IsHdr10 ? "" : " | " + c.GammaShortLabel)) + " | " + Name);
        }

        StreamWriter Writer(string name) {
            return new StreamWriter(FileName(name), false, Encoding.UTF8) { AutoFlush = true };
        }

        public string FileName(string s) { return Path.Combine(folder, s); }
        public string RelativeReportPath { get { return Archive + "\\" + Name + "\\report.html"; } }

        public void Log(string text) {
            log.WriteLine(DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture) + "  " + text);
        }

        static string Csv(params object[] fields) {
            return string.Join(",", fields.Select(f =>
                f is string
                    ? "\"" + f.ToString().Replace("\"", "\"\"") + "\""
                    : Convert.ToString(f, CultureInfo.InvariantCulture)));
        }

        static string ResultCsv(params object[] fields) {
            for (int i = 0; i < fields.Length; i++)
                if (fields[i] is double && (double.IsNaN((double)fields[i]) || double.IsInfinity((double)fields[i])))
                    fields[i] = null;
            return Csv(fields);
        }

        public void Record(string phase, Reading r) {
            Patch p = r.P;
            id++;
            if (r.Id == 0) r.Id = id;
            for (int i = 0; i < r.Raw.Length; i++) {
                var v = r.Raw[i];
                raw.WriteLine(Csv(id, i + 1, v.X, v.Y, v.Z));
            }
            table.WriteLine(ResultCsv(
                id, phase, p.Name, p.Codes.X, p.Codes.Y, p.Codes.Z, p.Area, p.Back,
                c.IsHdr10 ? p.Master : 0, c.IsHdr10 ? p.CLL : 0, c.IsHdr10 ? p.Fall : 0,
                p.Target.X, p.Target.Y, p.Target.Z, r.XYZ.X, r.XYZ.Y, r.XYZ.Z, r.xyY.X, r.xyY.Y,
                r.Deviation.X, r.Sigma, r.Deviation.Z, double.IsNaN(r.Delta) ? null : (object)r.Delta, r.Noise, r.XYZ.Y - p.Target.Y,
                r.Relative, double.IsNaN(r.Gamma) ? null : (object)r.Gamma, r.Temperature, r.Duv, r.RollOff ? 1 : 0, r.GamutClipped ? 1 : 0, r.IsStatisticValid ? 1 : 0,
                r.Balance.X, r.Balance.Y, r.Balance.Z,
                r.RadialError, r.Flag, r.Advice,
                r.Quality.ToString(), r.IsPhotometricValid ? 1 : 0, r.IsChromaticValid ? 1 : 0,
                c.IsHlg ? ("HLG(" + c.EffectiveHlgGamma.ToString("F2", CultureInfo.InvariantCulture) + ")") : (c.IsHdr10 ? "PQ" : (c.IsBt1886 ? "BT.1886" : c.EffectiveGamma.ToString("F2", CultureInfo.InvariantCulture))), r.AboveMaxCLL, r.BlackSource));

            if (phase.StartsWith("Prova") || phase == "Base" || phase == "Conferma" || phase.StartsWith("ADIO ") || phase == "Ancoraggio Post") return;
            // Preserve a rejected CMS series separately when the WB-only fallback
            // is measured again. The final paired report must use the retained state.
            if (phase == "CMS ripristino pre-CMS" && series.ContainsKey("Candidata")) {
                foreach (string key in new[]{"Candidata","Finale"}) {
                    if (!series.ContainsKey(key)) continue;
                    series[key + " · CMS scartato"] = series[key];
                    series.Remove(key);
                }
            }
            if (phase == "WB20 ripristino pre-WB20" && series.ContainsKey("Candidata")) {
                foreach (string key in new[]{"Candidata","Finale"}) {
                    if (!series.ContainsKey(key)) continue;
                    series[key + " · WB20 scartato"] = series[key];
                    series.Remove(key);
                }
            }
            if (!series.ContainsKey(phase)) series[phase] = new List<Reading>();
            series[phase].Add(r);
            if (Notify != null) Notify(phase, r);
        }

        static string Html(string s) { return WebUtility.HtmlEncode(s ?? ""); }

        static string LutSummaryClass(string s) {
            if (string.IsNullOrWhiteSpace(s)) return "";
            if (s.IndexOf("INTERFERENZA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("VARIAZIONE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("NON confermato", StringComparison.OrdinalIgnoreCase) >= 0) return "bad";
            if (s.IndexOf("NON LINEARE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("non leggibile", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("non monitorabile", StringComparison.OrdinalIgnoreCase) >= 0) return "warn";
            return "good";
        }

        public void Complete(string status) {
            Local.VerifiedOverwrite(FileName("condizioni.json"), new JavaScriptSerializer().Serialize(c.ReportCopy()));
            if (!string.IsNullOrWhiteSpace(LutSessionSummary)) Log(LutSessionSummary);
            Log(status);
            if (SignalCheck != null || !string.IsNullOrWhiteSpace(LutSessionSummary)) {
                try {
                    var dto = SignalCheck != null ? SignalCheck.ToDto() : new Dictionary<string, object>();
                    if (!string.IsNullOrWhiteSpace(LutSessionSummary)) dto["lutSessionSummary"] = LutSessionSummary;
                    Local.VerifiedOverwrite(FileName("signal-audit.json"), new JavaScriptSerializer().Serialize(dto));
                } catch { }
            }
            if (Learning != null) {
                try { Local.VerifiedOverwrite(FileName("adio-session.json"),
                    new JavaScriptSerializer { MaxJsonLength = 32000000 }.Serialize(Learning)); }
                catch (Exception ex) { Log("Esportazione sessione ADIO fallita · " + ex.Message); }
            }
            if (Cms != null) {
                try { Local.VerifiedOverwrite(FileName("adio-cms.json"), new JavaScriptSerializer().Serialize(Cms)); }
                catch (Exception ex) { Log("Esportazione CMS fallita · " + ex.Message); }
            }
            if (Wb20 != null) {
                try { Local.VerifiedOverwrite(FileName("adio-wb20.json"), new JavaScriptSerializer { MaxJsonLength = 8388608 }.Serialize(Wb20)); }
                catch (Exception ex) { Log("Esportazione WB20 fallita · " + ex.Message); }
            }
            if (NitRun != null) {
                try { Local.VerifiedOverwrite(FileName("adio-nits.json"), new JavaScriptSerializer().Serialize(NitRun)); }
                catch (Exception ex) { Log("Esportazione ciclo in nit fallita · " + ex.Message); }
            }
            if (Joint != null) {
                try {
                    var json = new JavaScriptSerializer { MaxJsonLength = 8388608 }.Serialize(Joint);
                    Local.VerifiedOverwrite(FileName("adio-2.2.json"), json);
                }
                catch (Exception ex) { Log("Esportazione ADIO WB2 fallita · " + ex.Message); }
            }
            if (Response != null)
                Local.VerifiedOverwrite(FileName("display-response.json"), new JavaScriptSerializer().Serialize(Response));
            if (CandidateGate != null) {
                try { Local.VerifiedOverwrite(FileName("candidate-verification.json"), new JavaScriptSerializer().Serialize(CandidateGate.ToDto())); }
                catch (Exception ex) { Log("Esportazione candidata fallita · " + ex.Message); }
            }
            if (DomainVerification != null) {
                try {
                    Local.VerifiedOverwrite(FileName("domain-verification.json"),
                        new JavaScriptSerializer().Serialize(DomainVerification.ToDto()));
                } catch { }
            }
            if (Discovery != null) {
                try {
                    Local.VerifiedOverwrite(FileName("discovery.json"),
                        new JavaScriptSerializer().Serialize(Discovery.ToDto()));
                } catch (Exception ex) { Log("Esportazione Discovery fallita · " + ex.Message); }
            }
            var inv = CultureInfo.InvariantCulture;
            var b = new StringBuilder();
            b.Append("<!doctype html><html lang='it'><head><meta charset='utf-8'><title>D65Cal · " + Html(Name) + "</title><style>");
            b.Append("body{font:14px 'Segoe UI',system-ui,sans-serif;background:#0e1218;color:#dce5ef;max-width:1240px;margin:28px auto;padding:0 24px}");
            b.Append(".card{background:#161c26;border:1px solid #263142;border-radius:10px;padding:18px 20px;margin:16px 0}");
            b.Append("h1{margin:0 0 6px;font-size:24px;color:#fff}h2{margin:0 0 10px;font-size:17px;color:#38d9c0}h3{margin:12px 0 6px;font-size:14px;color:#9eb3c8}");
            b.Append(".kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(190px,1fr));gap:12px;margin:14px 0}");
            b.Append(".kpi{background:#10151d;border:1px solid #232d3d;border-radius:8px;padding:12px 14px}");
            b.Append(".kpi .lbl{font-size:11px;text-transform:uppercase;letter-spacing:.06em;color:#7f95ac}.kpi .val{font-size:22px;font-weight:700;margin-top:4px;color:#fff}");
            b.Append(".good{color:#34d399!important}.warn{color:#f59e0b!important}.bad{color:#f87171!important}");
            b.Append(".charts{display:grid;grid-template-columns:1fr 1fr;gap:14px;margin:14px 0}");
            b.Append("svg{width:100%;height:auto;background:#10151d;border:1px solid #232d3d;border-radius:8px;display:block}");
            b.Append("table{border-collapse:collapse;width:100%;font-size:12.5px;margin-top:10px}th,td{padding:6px 8px;text-align:right;border-bottom:1px solid #232d3d}th{color:#8fa4ba;font-weight:600}td:first-child,th:first-child{text-align:left}");
            b.Append(".badge{display:inline-block;padding:3px 9px;border-radius:999px;font-size:12px;font-weight:600;background:#1e293b;color:#38d9c0}");
            b.Append("@media print{body{background:#fff;color:#111}svg,.card,.kpi{background:#fff!important;border-color:#ccc!important;color:#111!important}h1,h2,.kpi .val{color:#111!important}.charts{grid-template-columns:1fr 1fr}}");
            b.Append("</style></head><body>");

            b.Append("<div class='card'><span class='badge'>" + Html(status) + "</span><h1>D65Cal · " + Html(Name) + "</h1>");
            b.Append("<p style='color:#95aac0;margin:6px 0'>" + Html(c.Context + " · " + (c.Panel == "" ? "Simulatore" : c.Panel) + " · " + c.Meter + (string.IsNullOrWhiteSpace(c.Notes) ? "" : " · " + c.Notes)) + "</p>");
            string modeSummary = c.IsHlg
                ? string.Format(inv, "BT.2020 HLG (ITU-R BT.2100-2) · ΔE ITP · Lw={0:0.#} nit · Lb={1:F4} nit · γ={2:F2} ({3})",
                    c.EffectiveHlgWhite, c.EffectiveHlgBlack, c.EffectiveHlgGamma, c.HlgAutoGamma ? "auto" : "manuale")
                : (c.IsHdr10
                    ? string.Format(inv, "BT.2020 PQ (Absolute Y) · ΔE ITP · Bianco diffuso {0:0} nit ({1}) · Ginocchio lineare {2:0} nit",
                        c.HdrDiffuseWhite, Math.Abs(c.HdrDiffuseWhite - 203.0) < 1.0 ? "BT.2408" : "conservativo", c.HdrLinearPeak)
                    : string.Format(inv, "Rec.709 · ΔE2000 · {0} · {1} (W={2:F1} nit, B={3:F4} nit)",
                        c.GammaShortLabel,
                        NitRun != null ? "Target SDR" : c.RelativeSdr ? "Relative Y" : "Absolute Y", NitRun != null ? NitRun.Goal.Target : c.EffectiveWhite, c.EffectiveBlack));
            string srcSummary = c.PatternSource == PatternSourceKind.Dlna
                ? string.Format(inv, "DLNA Live MPEG-TS ({0}:{1}{2})",
                    string.IsNullOrWhiteSpace(c.DlnaTvIp) ? "auto" : c.DlnaTvIp.Trim(),
                    c.DlnaPort,
                    c.IsHlg ? " · " + c.DlnaHlgSignaling : "")
                : "HDMI DirectX 11";
            string bgSummary = c.BackgroundMode.ToString() + (c.WindowBorderGuard ? " + bordo nero 16px" : "");
            b.AppendFormat(inv, "<p style='color:#7d93aa;font-size:12.5px;margin:0'>{0} · sorgente {1} · sfondo {2} · {3} · strategia {4} · repliche {5} chiaro / {6} scuro (&lt;{7:0.#} nit) · attesa {8} ms · timeout patch {9} s · intervallo prudenziale {10}–{11} cd/m² · correzione {12}</p>",
                modeSummary,
                Html(srcSummary),
                Html(bgSummary),
                c.Limited ? (c.LimitedPassthrough ? "Limited (passthrough)" : "Limited (Studio)") : "Full",
                Html(c.StrategyLabel),
                c.Repeat, c.DarkRepeat, c.DarkThreshold, c.Delay, c.PatchTimeoutSec, c.Floor, c.Ceiling, string.IsNullOrEmpty(c.Correction) ? "assente" : Html(c.ReportCopy().Correction));
            if (!string.IsNullOrEmpty(c.DisplayTechnology))
                b.Append("<p>Tecnologia display · " + Html(c.DisplayTechnologyLabel) + "</p>");
            if (c.IsHlg) {
                b.AppendFormat(inv, "<p>Ancora HLG · Lw {0:0.#} nit ({1}) · Lb {2:F4} nit</p>",
                    c.EffectiveHlgWhite, c.HasHlgAnchor ? "misurato" : "nominale", c.EffectiveHlgBlack);
            } else if (!c.Hdr && c.RelativeSdr) {
                b.Append("<p>Riferimento nero SDR · " + Html(c.BlackReferenceLabel) + "</p>");
            }
            if ((!c.Hdr && c.RelativeSdr && (c.BlackBelowFloor || c.MeasuredBlack < c.Floor)) || series.Values.Any(group => group.Any(r => r.Quality == ReadingQuality.BelowMeterFloor))) {
                b.Append("<p>Misure sotto soglia · Y grezza conservata, esclusa da ΔE, gamma e punteggio AutoCal. Contrasto indicativo, dipendente dal pattern e dal local dimming (FALD).</p>");
            }
            if (!string.IsNullOrWhiteSpace(LutSessionSummary)) {
                b.Append("<p class='" + LutSummaryClass(LutSessionSummary) + "' style='font-size:12.5px;margin:6px 0 0;font-weight:600'>" + Html(LutSessionSummary) + "</p>");
            }
            b.Append("</div>");

            if (Discovery != null) {
                var disc = Discovery;
                b.Append("<div class='card'><h2>Discovery (0 scritture)</h2>");
                b.Append("<p>" + Html(disc.Summary) + "</p><div class='kpis'>");
                b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Picco Misurato</div><div class='val'>{0}</div></div>",
                    double.IsNaN(disc.MeasuredPeakNit) ? "—" : disc.MeasuredPeakNit.ToString("0.#", inv) + " nit");
                b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Nero Misurato</div><div class='val'>{0}</div></div>",
                    double.IsNaN(disc.MeasuredBlackNit) ? "—" : disc.MeasuredBlackNit.ToString("F4", inv) + " nit" + (disc.BlackBelowFloor ? " (sotto soglia)" : ""));
                if (disc.Standard == SignalStandard.Hdr10) {
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Ginocchio Roll-Off</div><div class='val'>{0}</div></div>",
                        double.IsNaN(disc.EstimatedRollOffKneeNit) ? "—" : "~" + disc.EstimatedRollOffKneeNit.ToString("0", inv) + " nit");
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>HdrLinearPeak Consigliato</div><div class='val good'>{0}</div></div>",
                        double.IsNaN(disc.RecommendedLinearPeakNit) ? "—" : disc.RecommendedLinearPeakNit.ToString("0", inv) + " nit");
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>MAPE Zona Lineare</div><div class='val'>{0}</div></div>",
                        double.IsNaN(disc.LinearZoneMapePct) ? "—" : disc.LinearZoneMapePct.ToString("F2", inv) + "%");
                } else if (disc.Standard == SignalStandard.Hlg) {
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>γ Target (BT.2100-2)</div><div class='val'>{0}</div></div>",
                        double.IsNaN(disc.HlgTargetGamma) ? "—" : disc.HlgTargetGamma.ToString("F2", inv));
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>γ Empirico Rilevato</div><div class='val'>{0}</div></div>",
                        double.IsNaN(disc.HlgEmpiricalGamma) ? "—" : disc.HlgEmpiricalGamma.ToString("F2", inv));
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Diffuso 75% HLG</div><div class='val'>{0}</div></div>",
                        double.IsNaN(disc.HlgDiffuse75Nit) ? "—" : string.Format(inv, "{0:0.#} nit ({1:F1}%)", disc.HlgDiffuse75Nit, disc.HlgDiffuse75PctOfPeak));
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Compressione 95%</div><div class='val'>{0}</div></div>",
                        double.IsNaN(disc.HlgHighlightCompressionPct) ? "—" : disc.HlgHighlightCompressionPct.ToString("+0.0;-0.0;0.0", inv) + "%");
                }
                b.Append("</div></div>");
            }

            if (!string.IsNullOrEmpty(ReviewDecision))
                b.Append("<div class='card'><h2>Decisione operatore</h2>" + Html(ReviewDecision) + "</div>");
            if (Response != null) {
                var m = Response;
                b.Append("<div class='card'><h2>Risposta del display · SDR</h2>");
                b.Append("<p>" + (m.Complete ? "Misure complete" : "Misure parziali") + " · " +
                    (m.Restored ? "ripristino verificato" : "ripristino NON certificato") + "</p>");
                if (m.Skipped.Count > 0) b.Append("<p>Controlli esclusi per limiti o indisponibilità · " + Html(string.Join(", ", m.Skipped)) + "</p>");
                if (m.Complete) b.AppendFormat(inv, "<p>Scostamento massimo al ritorno · {0:F3} m-u′v′ · {1:F2}% Y</p>", m.MaxReturnUvMilli, m.MaxReturnYPct);
                b.Append("<p>Variazioni per tacca. σ stima il rumore delle repliche. Un effetto vicino a σ richiede conferma.</p>");
                b.Append("<table><tr><th>Controllo</th><th>Passo</th><th>Stimolo</th><th>Δu′ ×1000</th><th>Δv′ ×1000</th><th>σ uv ×1000</th><th>ΔY nit</th><th>σ Y nit</th><th>ΔY %</th></tr>");
                foreach (var col in m.Jacobian)
                    b.AppendFormat(inv, "<tr><td>{0}</td><td>±{1}</td><td>{2}%</td><td>{3:F3}</td><td>{4:F3}</td><td>{5:F3}</td><td>{6:F4}</td><td>{7:F4}</td><td>{8:F3}</td></tr>",
                        Html(col.Control), col.Step, col.Level, col.DuMilli, col.DvMilli, col.SigmaUvMilli, col.DY, col.SigmaY, col.DYPercent);
                b.Append("</table>");
                if (m.Validation.Count > 0) {
                    b.Append("<h3>Verifica indipendente · Gain B +1 e Offset B −1</h3><table><tr><th>Stimolo</th><th>Errore previsione m-u′v′</th><th>Errore previsione Y %</th></tr>");
                    foreach (var v in m.Validation)
                        b.AppendFormat(inv, "<tr><td>{0}%</td><td>{1:F3}</td><td>{2:F3}</td></tr>", v.Level, v.ErrorUvMilli, v.ErrorYPct);
                    b.Append("</table>");
                }
                b.Append("</div>");
            }

            if (Learning != null) {
                b.Append("<div class='card'><h2>ADIO · Misure e decisioni</h2><p>" + Learning.Samples.Count +
                    " misure di lavoro · " + Learning.Effects.Count + " differenze locali · nero " + Html(Learning.Black) + "</p>");
                foreach (string line in Learning.Notes.Concat(Learning.Checks)) b.Append("<p>" + Html(line) + "</p>");
                b.Append("</div>");
            }
            if (NitRun != null) {
                var goal = NitRun.Goal;
                b.Append("<div class='card'><h2>Target SDR · ricerca della luminanza</h2>");
                b.AppendFormat(inv, "<p>Bianco iniziale {0:F2} nit · obiettivo {1} · avviso fino a {3:F2} nit di scarto · riferimento {2:F2} nit</p>",
                    NitRun.InitialWhite, Html(goal.Description()), goal.Target, goal.Warning);
                b.AppendFormat(inv, "<p>Obiettivo / avviso per i grigi · ΔE00 medio {0:F2} / {1:F2} · massimo {2:F2} / {3:F2} · errore EOTF {4:F2}% / {5:F2}%</p>",
                    goal.MeanDe, goal.WarnMeanDe, goal.MaxDe, goal.WarnMaxDe, goal.Eotf, goal.WarnEotf);
                if (goal.Mode == WhiteMode.Range)
                    b.Append("<p>Il confronto usa lo stesso bianco per entrambe le serie. Il CSV iniziale conserva il riferimento di acquisizione.</p>");
                b.Append("<table><tr><th>Fase</th><th>Luce</th><th>Bianco in nit</th><th>Scarto in nit</th></tr>");
                foreach (var x in NitRun.Checks)
                    b.AppendFormat(inv, "<tr><td>{0}</td><td>{1}</td><td>{2:F2}</td><td>{3:+0.00;-0.00;0}</td></tr>",
                        Html(x.Phase), x.Light, x.White, x.White - goal.Nearest(x.White));
                b.Append("</table><p>" +
                    (NitRun.Accepted ? "Configurazione mantenuta." : NitRun.Restored ? "Backup ripristinato." : "Ripristino non certificato.") + "</p>");
                foreach (string line in NitRun.Decisions.Concat(NitRun.Verification)) b.Append("<p>" + Html(line) + "</p>");
                b.Append("</div>");
            }
            if (Wb20 != null) {
                b.Append("<div class='card'><h2>ADIO " + Html(Wb20.Version) + " · WB20 (Tikhonov a banda)</h2>");
                b.AppendFormat(inv, "<p>{0} prove · {1} letture pettine · {2} scritture · esponente scala q = {3:+0.00;-0.00;0.00} · bleed = ({4:F3}, {5:F3}) · {6}</p>",
                    Wb20.Trials, Wb20.ProbeReads, Wb20.Writes, Wb20.ScalingExponentQ, Wb20.BleedToLower, Wb20.BleedToUpper,
                    Wb20.Accepted ? "mantenuto" : Wb20.Restored ? "backup ripristinato" : Wb20.PreWb20Restored ? "WB20 non applicato" : "esito non certificato");
                b.AppendFormat(inv, "<p>Arresto WB20 · {0} · ΔE00 RMS nodi {1:F3} → {2:F3} (previsto {3:F3}) · nodo 5% {4}</p>",
                    Html(Wb20.StopReason), Wb20.InitialRmsDe, Wb20.SelectedRmsDe, Wb20.PredictedRmsDe,
                    Wb20.Include5Pct ? "incluso" : "disattivato");
                if (Wb20.Knots != null && Wb20.Knots.Count > 0) {
                    b.Append("<table><tr><th>Nodo</th><th>Stato</th><th>Iniziale RGB</th><th>Δ RGB</th><th>Finale RGB</th><th>Peso w</th><th>ΔE00 Pre</th><th>Previsto</th><th>Post</th></tr>");
                    foreach (var kd in Wb20.Knots) {
                        string st = kd.Free ? "Libero" : ("Bloccato" + (string.IsNullOrEmpty(kd.LockReason) ? "" : " (" + kd.LockReason + ")"));
                        b.AppendFormat(inv, "<tr><td>{0}%</td><td style='text-align:left'>{1}</td><td>{2}</td><td>{3}</td><td>{4}</td><td>{5:F2}</td><td>{6}</td><td>{7}</td><td>{8}</td></tr>",
                            kd.Ire, Html(st),
                            kd.Initial == null ? "" : string.Join("/", kd.Initial),
                            kd.Delta == null ? "" : string.Join("/", kd.Delta),
                            kd.Final == null ? "" : string.Join("/", kd.Final),
                            kd.Weight,
                            double.IsNaN(kd.PreDe) ? "—" : kd.PreDe.ToString("F2", inv),
                            double.IsNaN(kd.PredictedDe) ? "—" : kd.PredictedDe.ToString("F2", inv),
                            double.IsNaN(kd.PostDe) ? "—" : kd.PostDe.ToString("F2", inv));
                    }
                    b.Append("</table>");
                }
                foreach (string wLine in Wb20.Warnings) b.Append("<p class='warn'>" + Html(wLine) + "</p>");
                foreach (string dLine in Wb20.Decisions) b.Append("<p>" + Html(dLine) + "</p>");
                b.Append("</div>");
            }
            if (Cms != null) {
                b.Append("<div class='card'><h2>ADIO " + Html(Cms.Version) + " · CMS</h2>");
                b.AppendFormat(inv, "<p>{0} prove · passaggio scelto {1} (0 = base) · {2}</p>", Cms.Trials,
                    Cms.SelectedPass, Cms.Accepted ? "mantenuto" : Cms.Restored ? "backup ripristinato" : Cms.PreCmsRestored ? "CMS non applicato" : "esito non certificato");
                if (Cms.Policy != null) b.AppendFormat(inv,
                    "<p>OFAT · {0} letture · {1} scritture di mappa · {2} scritture CMS totali · {3} riusi · {4} conferme locali risparmiate</p>",
                    Cms.ProbeReads,Cms.ProbeWrites,Cms.Writes,Cms.Fits.Count(f => f.Reused),Cms.Fits.Count(f => f.DirectSelection));
                b.Append("<p>Arresto CMS · " + Html(Cms.StopReason) + "</p>");
                b.Append("<table><tr><th>Passaggio</th><th>Asse</th><th>Tentativi</th><th>Δ RGB</th><th>ΔE00 base</th><th>Previsto</th><th>Misurato</th><th>Esito locale</th></tr>");
                foreach (var fit in Cms.Fits)
                    b.AppendFormat(inv, "<tr><td>{0}</td><td>{1}</td><td>{7}</td><td>{2}</td><td>{3:F2}</td><td>{4:F2}</td><td>{5:F2}</td><td>{6}</td></tr>",
                        fit.Pass, Html(fit.Name), fit.Delta == null ? "" : string.Join(", ", fit.Delta),
                        fit.Before, fit.Predicted, fit.Measured, Html(fit.Decision ?? "interrotto"), fit.Attempts.Count);
                b.Append("</table>");
                foreach (string line in Cms.Decisions.Concat(Cms.Verification)) b.Append("<p>" + Html(line) + "</p>");
                b.Append("</div>");
            }
            if (Joint != null) {
                var j = Joint;
                var history = (j.Earlier ?? new List<JointRun>()).Concat(new[] {j}).ToList();
                string probeLevelsLbl = c.IsHlg ? "30/75/100% HLG" : (c.IsHdr10 ? "10/100/hi nit" : "30/80/100%");
                string deRmsLbl = c.IsHlg ? "ΔE ITP RMS" : (c.IsHdr10 ? "ΔE_C ITP RMS" : "ΔE00 RMS");
                string hiAnchorLbl = c.IsHlg ? "Lw 100% nit" : (c.IsHdr10 ? "Y_hi nit" : "W100 nit");
                b.Append("<div class='card'><h2>ADIO · selezione WB2 Multi-Scala</h2>");
                b.Append("<p>Valori assoluti in ordine Gain R/G/B e Offset R/G/B. Sonde direzionali su " + probeLevelsLbl + " e verifica di curva sui 6 livelli.</p>");
                b.AppendFormat(inv, "<p>Luce fissa · ricentraggi eseguiti {0}/{1} · conferme dirette {2}</p>",
                    history.Count(h => h.Experimental != null && h.Experimental.RbIndex > 0),
                    j.Experimental != null ? j.Experimental.RbLimit : 0,
                    history.Count(h => h.DirectSelection));
                foreach (var h in history) {
                    string phaseLbl = h.Experimental != null ? h.Experimental.Phase : "WB2";
                    double sec = h.Experimental != null ? h.Experimental.Seconds : 0.0;
                    string warnLbl = h.Experimental != null ? (h.Experimental.Warning ?? "") : "";
                    string trLbl = h.TrustRadius > 0 ? (" · raggio ±" + h.TrustRadius) : "";
                    b.AppendFormat(inv, "<p>{0}{1} · {2:F0} s · {3} combinazioni · {4} · {5}</p>",
                        Html(phaseLbl), Html(trLbl), sec, h.Evaluated, Html(h.Reason), Html(warnLbl));
                    foreach (var t in h.Trials.Where(x => x.Measurement != null))
                        b.AppendFormat(inv, "<p>{0} · {1} · {6} previsto {2}, misurato {3:F2} · {4} · {5}</p>",
                            Html(t.Source), string.Join(", ", h.Controls.Select(k => t.Measurement.State[k])),
                            t.Empirical ? "—" : t.PredictedDe.ToString("F2", inv), t.MeasuredDe,
                            Html(t.Outcome) + (t.PredictionFailed ? " · previsione fuori tolleranza" : ""), Html(t.GuardDetail), deRmsLbl);
                }
                b.Append("<h3>Ultima mappa WB2</h3>");
                b.AppendFormat(inv, "<p>{0} · {1} configurazioni di mappatura · {2} combinazioni esaminate, incluse le rivalutazioni.</p>",
                    j.Reused ? "Pendenze della prima mappa" : "Mappa della sessione", j.MappingTrials, j.Evaluated);
                if (j.Controls != null) b.Append("<p>Ordine delle variazioni in tacche · " + Html(string.Join(", ", j.Controls)) + "</p>");
                if (j.Trials.Count > 0) {
                    b.AppendFormat(inv, "<p>Stato iniziale · {3} {0:F2} · errore cromatico {1:F2} m-u′v′ · punteggio {2:F2}. Punteggi più bassi indicano errori minori.</p>", j.InitialDe, j.InitialUv, j.InitialScore, deRmsLbl);
                    b.Append("<table><tr><th>Prova</th><th>Tacche</th><th>Previsto</th><th>Misurato</th><th>" + deRmsLbl + "</th><th>" + hiAnchorLbl + "</th><th>Esito locale</th></tr>");
                    foreach (var t in j.Trials.Where(x => x.Measurement != null))
                        b.AppendFormat(inv, "<tr><td>{0}</td><td>{1}</td><td>{2:F3}</td><td>{3:F3}</td><td>{4:F2}</td><td>{5:F2}</td><td>{6}</td></tr>",
                            Html(t.Measurement.Name), string.Join(", ", t.Delta), t.PredictedScore, t.MeasuredScore, t.MeasuredDe, t.White, Html(t.Outcome));
                    b.Append("</table><p>La verifica indipendente decide se mantenere la calibrazione.</p>");
                }
                b.Append("</div>");
            }

            // Recorded Signal Integrity Audit snapshot
            if (SignalCheck != null && SignalCheck.Items.Count > 0) {
                string sigCls = SignalCheck.AllOk ? "good" : (SignalCheck.HasFail ? "bad" : "warn");
                string sigHdr = SignalCheck.AllOk ? "OK · Pipeline pulita" : (SignalCheck.HasFail ? "AVVISO CRITICO RILEVATO" : "ATTENZIONE · Verificare note");
                b.Append("<div class='card'><h2>Integrità Segnale PC → TV · <span class='" + sigCls + "'>" + Html(sigHdr) + "</span></h2>");
                b.Append("<p style='color:#95aac0;font-size:12.5px;margin:0 0 8px'>" + Html(SignalCheck.SummaryLine) + "</p>");
                if (!string.IsNullOrWhiteSpace(LutSessionSummary)) {
                    b.Append("<p class='" + LutSummaryClass(LutSessionSummary) + "' style='font-size:12.5px;margin:0 0 8px;font-weight:600'>" + Html(LutSessionSummary) + "</p>");
                }
                b.Append("<table><tr><th>Controllo</th><th>Stato</th><th>Dettaglio</th></tr>");
                foreach (var it in SignalCheck.Items) {
                    string cls = it.Severity == "ok" ? "good" : (it.Severity == "fail" ? "bad" : "warn");
                    string ico = it.Severity == "ok" ? "✓ " : (it.Severity == "fail" ? "✕ " : "⚠ ");
                    b.AppendFormat(inv, "<tr><td>{0}</td><td style='text-align:left' class='{1}'>{2}{3}</td><td style='text-align:left'>{4}</td></tr>",
                        Html(it.Check), cls, ico, Html(it.Value), Html(it.Detail));
                }
                b.Append("</table></div>");
            }

            // Pre vs Post comparison summary (strictly on the exact intersection of patches valid in BOTH sessions!)
            List<Reading> pre = series.ContainsKey("Prima") ? series["Prima"] : null;
            List<Reading> post = series.ContainsKey("Ripristino") ? series["Ripristino"] :
                series.ContainsKey("Finale") ? series["Finale"] : (series.ContainsKey("Dopo") ? series["Dopo"] : null);
            if (pre != null && post != null && pre.Count > 0 && post.Count > 0) {
                var cmp = Metrics.ComparePaired(pre, post);
                b.Append("<div class='card'><h2>Confronto Pre vs Post Calibrazione (intersezione patch comuni valide)</h2>");
                if (cmp.HasCommon) {
                    b.Append("<div class='kpis'>");
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>ΔE Medio Prima ({0} comuni)</div><div class='val'>{1:F2}</div></div>", cmp.CommonValidCount, cmp.PreAvg);
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>ΔE Medio Dopo ({0} comuni)</div><div class='val {2}'>{1:F2}</div></div>", cmp.CommonValidCount, cmp.PostAvg, cmp.PostAvg <= (c.Hdr ? 2.0 : 1.5) ? "good" : cmp.PostAvg <= (c.Hdr ? 4.0 : 3.0) ? "warn" : "bad");
                    if (cmp.Comparable && !status.StartsWith("Errore") && !status.StartsWith("Interrotta") && !double.IsNaN(cmp.ImprovementPct))
                        b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Riduzione Errore</div><div class='val {1}'>{0:+0.0;-0.0}%</div></div>", cmp.ImprovementPct, cmp.ImprovementPct > 0 ? "good" : "warn");
                    else b.Append("<p class='warn'>Solo descrittivo · serie, condizioni, validità o riferimenti differenti, oppure errore iniziale nullo.</p>");
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>ΔE Massimo (comuni)</div><div class='val'>{0:F2} → {1:F2}</div></div>", cmp.PreMax, cmp.PostMax);
                    b.Append("</div>");
                    b.AppendFormat(inv, "<p style='color:#7d93aa;font-size:12px;margin:0'>Confronto accoppiato su <strong>{0}</strong> patch fisicamente identiche valide in entrambe le sessioni (Prima valide {1}/{2}, Dopo valide {3}/{4}).</p>",
                        cmp.CommonValidCount, cmp.PreValidCount, cmp.TotalPre, cmp.PostValidCount, cmp.TotalPost);
                    if (cmp.ReferenceShifted) {
                        b.Append("<p class='warn' style='font-size:12.5px;margin:4px 0 0'>⚠ Attenzione: i target colorimetrici (luminanza di riferimento) differiscono di oltre il 2% tra Prima e Dopo. Per un confronto sullo stesso target assoluto, usa l'opzione 'Blocca W/B Pre su Post-Cal'.</p>");
                    }
                } else {
                    b.AppendFormat(inv, "<p class='warn'>Nessuna patch comune valida tra Prima ({0}/{1}) e Dopo ({2}/{3}): confronto ΔE non calcolabile.</p>",
                        cmp.PreValidCount, cmp.TotalPre, cmp.PostValidCount, cmp.TotalPost);
                }
                if (c.IsHlg && (!double.IsNaN(PreRefWhite) || !double.IsNaN(PostRefWhite))) {
                    string blkInfo = (!double.IsNaN(PreRefBlack) && !double.IsNaN(PostRefBlack))
                        ? string.Format(inv, " · Nero Lb: <strong>{0:F4} nit</strong> → <strong>{1:F4} nit</strong>", PreRefBlack, PostRefBlack)
                        : "";
                    b.AppendFormat(inv, "<p style='color:#95aac0;font-size:12.5px;margin:4px 0 0'>Ancoraggio HLG (BT.2100-2): Lw_pre = <strong>{0:F2} nit</strong> → Lw_post = <strong>{1:F2} nit</strong>{2}</p>",
                        PreRefWhite, PostRefWhite, blkInfo);
                } else if (c.IsHdr10 && !double.IsNaN(PreRefWhite) && !double.IsNaN(PostRefWhite)) {
                    b.AppendFormat(inv, "<p style='color:#95aac0;font-size:12.5px;margin:4px 0 0'>Ancoraggio HDR10 (PQ diffuso {0:0} nit): Y_pre = <strong>{1:F2} nit</strong> → Y_post = <strong>{2:F2} nit</strong></p>",
                        c.HdrDiffuseWhite, PreRefWhite, PostRefWhite);
                } else if (!c.Hdr && !double.IsNaN(PreRefWhite) && !double.IsNaN(PostRefWhite)) {
                    double wDiff = Math.Abs(PostRefWhite - PreRefWhite) / Math.Max(1.0, PreRefWhite) * 100.0;
                    string wNote = NitRun != null ? " (bianco fisico della candidata, target fisso)" : wDiff > 2.0 ? " ⚠ (riferimenti bianco diversi del " + wDiff.ToString("F1", inv) + "%)" : " (riferimento coerente)";
                    string blkInfo = (!double.IsNaN(PreRefBlack) && !double.IsNaN(PostRefBlack))
                        ? string.Format(inv, " · Nero: B_pre = <strong>{0:F4} nit</strong> → B_post = <strong>{1:F4} nit</strong>", PreRefBlack, PostRefBlack)
                        : "";
                    b.AppendFormat(inv, "<p style='color:#95aac0;font-size:12.5px;margin:4px 0 0'>Ancoraggio SDR ({0}): W_pre = <strong>{1:F2} nit</strong> → W_post = <strong>{2:F2} nit</strong>{3}{4}</p>",
                        c.RelativeSdr ? "Relative Y" : "Absolute Y", PreRefWhite, PostRefWhite, blkInfo, Html(wNote));
                }
                b.Append("</div>");
            }

            if (DomainVerification != null) {
                var dv = DomainVerification;
                var ph = dv.Photometry;
                string gateCls = dv.Passed ? "good" : "bad";
                string gateLbl = dv.Passed ? "GATE MULTI-DOMINIO SUPERATO" : "GATE MULTI-DOMINIO NON SUPERATO";
                b.Append("<div class='card'><h2>Decomposizione Fotometrica &amp; Verifica per Dominio · <span class='" + gateCls + "'>" + gateLbl + "</span></h2>");
                b.Append("<div class='kpis'>");
                if (ph != null && !double.IsNaN(ph.DeltaWhitePct)) {
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Picco Bianco 100% (ΔW)</div><div class='val {3}'>{0:F2} → {1:F2} nit ({2:+0.00;-0.00;0.00}%)</div></div>",
                        ph.PreAnchor != null ? ph.PreAnchor.White : double.NaN,
                        ph.PostAnchor != null ? ph.PostAnchor.White : double.NaN,
                        ph.DeltaWhitePct, dv.PassDeltaWhite ? "good" : "bad");
                }
                if (ph != null && ph.HasData) {
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>MAPE Y Fisico Totale (vs " + (NitRun == null ? "W0,B0" : "target,B0") + ")</div><div class='val {3}'>{0:F2}% → {1:F2}% ({2:+0.00;-0.00;0.00} pp)</div></div>",
                        ph.PreTotalMeanAbsYPct, ph.PostTotalMeanAbsYPct, ph.DeltaTotalMeanAbsYPct, dv.PassTotalY ? "good" : "bad");
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>MAPE EOTF Relativa Pura (vs W1,B1)</div><div class='val {3}'>{0:F2}% → {1:F2}% ({2:+0.00;-0.00;0.00} pp)</div></div>",
                        ph.PrePureEotfMeanAbsYPct, ph.PostPureEotfMeanAbsYPct, ph.DeltaPureEotfMeanAbsYPct, dv.PassPureEotf ? "good" : "bad");
                }
                if (dv.GrayCount > 0) {
                    string deLbl = c.IsHdr ? "ΔE ITP" : "ΔE";
                    string chromaNote = (c.IsHdr10 && !double.IsNaN(dv.PostGrayRmsDeChroma))
                        ? string.Format(inv, " · ΔE_C {0:F2} → {1:F2}", dv.PreGrayRmsDeChroma, dv.PostGrayRmsDeChroma)
                        : "";
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Grigi · RMS Δu'v' (m-u'v') / {5}</div><div class='val {4}'>{0:F2} → {1:F2} · {5} {2:F2} → {3:F2}{6}</div></div>",
                        dv.PreGrayRmsUvMilli, dv.PostGrayRmsUvMilli, dv.PreGrayRmsDe, dv.PostGrayRmsDe, dv.PassGrayDomain ? "good" : "bad", deLbl, chromaNote);
                }
                if (dv.ColorCount > 0) {
                    b.AppendFormat(inv, "<div class='kpi'><div class='lbl'>Colori · RMS ΔE (max)</div><div class='val {4}'>{0:F2} → {1:F2} (max {2:F2} → {3:F2})</div></div>",
                        dv.PreColorRmsDe, dv.PostColorRmsDe, dv.PreColorMaxDe, dv.PostColorMaxDe, dv.PassColorDomain ? "good" : "bad");
                }
                b.Append("</div>");
                if (ph != null && ph.PostAnchor != null) {
                    string bNote = ph.PostAnchor.BlackMeasured
                        ? string.Format(inv, "Nero post-calibrazione B_1 = {0:F4} nit (ri-misurato).", ph.PostAnchor.Black)
                        : string.Format(inv, "Nero post-calibrazione B_1 = {0:F4} nit (ereditato da B_0 · ri-misura 0% non richiesta).", ph.PostAnchor.Black);
                    b.Append("<p style='color:#95aac0;font-size:12px;margin:4px 0 8px'>" + Html(bNote) + " La variazione fisica di Y non è mai normalizzata via.</p>");
                }
                if (dv.Warnings.Count > 0) {
                    b.Append("<h3>Avvisi</h3><ul>");
                    foreach (var warning in dv.Warnings) b.Append("<li>" + Html(warning) + "</li>");
                    b.Append("</ul>");
                }
                if (dv.RejectionReasons != null && dv.RejectionReasons.Count > 0) {
                    b.Append("<ul style='color:#f87171;font-size:12.5px;margin:4px 0 8px;padding-left:20px'>");
                    foreach (var reason in dv.RejectionReasons) b.Append("<li>" + Html(reason) + "</li>");
                    b.Append("</ul>");
                }
                if (ph != null && ph.Levels != null && ph.Levels.Count > 0) {
                    b.Append("<table><tr><th>Livello Grigio</th><th>Y rif0 (W0,B0)</th><th>Y Pre</th><th>Y Post</th><th>e_Y,tot Pre</th><th>e_Y,tot Post</th><th>e_EOTF Post (W1,B1)</th></tr>");
                    foreach (var lv in ph.Levels) {
                        b.AppendFormat(inv, "<tr><td>{0}</td><td>{1:F3}</td><td>{2:F3}</td><td>{3:F3}</td><td>{4:+0.00;-0.00;0.00}%</td><td>{5:+0.00;-0.00;0.00}%</td><td>{6:+0.00;-0.00;0.00}%</td></tr>",
                            Html(lv.Name), lv.TargetY0, lv.MeasuredYPre, lv.MeasuredYPost, lv.TotalErrPrePct, lv.TotalErrPostPct, lv.PureEotfErrPostPct);
                    }
                    b.Append("</table>");
                }
                b.Append("</div>");
            }

            foreach (var pair in series) {
                var rows = pair.Value;
                if (rows.Count == 0) continue;
                var st = Metrics.Summarize(rows);
                int rollCnt = rows.Count(r => r.RollOff);
                int darkPhotoCnt = rows.Count(r => r.Quality == ReadingQuality.DarkChromaUncertain);
                int flagCnt = rows.Count(r => r.Flag != "");
                int clipCnt = rows.Count(r => r.GamutClipped);
                string extraStat = (darkPhotoCnt > 0 ? string.Format(inv, " · {0} nero fotometrico", darkPhotoCnt) : "")
                    + (rollCnt > 0 ? string.Format(inv, " · {0} roll-off HDR", rollCnt) : "")
                    + (clipCnt > 0 ? string.Format(inv, " · {0} gamut clip", clipCnt) : "");
                string statText = st.HasData
                    ? string.Format(inv, "ΔE medio {0:F2} · massimo {1:F2}", st.Avg, st.Max)
                    : "ΔE medio N/D (nessuna patch valida)";
                b.Append("<div class='card'>");
                b.AppendFormat(inv, "<h2>{0} · {1} · {2}/{3} validi ({4} avvisi{5})</h2>",
                    Html(pair.Key), statText, st.ValidCount, rows.Count, flagCnt, extraStat);
                if (c.IsHdr10) {
                    double estKnee = Metrics.EstimateHdrRollOff(rows);
                    if (!double.IsNaN(estKnee)) {
                        b.AppendFormat(inv, "<p style='color:#f59e0b;font-size:12.5px;margin:0 0 8px'>Ginocchio Roll-Off HDR stimato dalla curva misurata: <strong>~{0:0} nit</strong> (soglia attiva: {1:0} nit).</p>", estKnee, c.HdrLinearPeak);
                    }
                }
                b.Append("<div class='charts'>");
                var chartRows = rows.Where(r => !double.IsNaN(r.Delta)).ToList();
                if (chartRows.Count > 0) {
                    AppendDeltaSvg(b, chartRows, inv);
                    AppendCieSvg(b, chartRows, inv);
                }
                if (chartRows.Count(r => r.P.Grey && r.XYZ.Y > 0) >= 2) {
                    AppendRgbBalanceSvg(b, chartRows, inv);
            }
            var photoRows = rows.Where(r => r.IsPhotometricValid).ToList();
            if (photoRows.Count(r => r.P.Grey && r.XYZ.Y > 0) >= 2) {
                AppendLuminanceSvg(b, photoRows, inv);
                }
                b.Append("</div>");

                foreach (var g in rows.Where(r => r.P.PrimarySweep).GroupBy(r => r.P.Name.Split('·').Last())) {
                    var prim = g.OrderBy(r => r.P.Color).ToArray();
                    if (prim.Length == 3 && prim.All(r => r.IsChromaticValid)) {
                        var xyz = prim.Select(r => r.XYZ);
                        b.AppendFormat(inv, "<p>Copertura gamut CIE 1931 xy ({0}) · Rec.709: <strong>{1:F1}%</strong> · P3-D65: <strong>{2:F1}%</strong> · BT.2020: <strong>{3:F1}%</strong></p>",
                            Html(g.Key.Trim()), Gamut.Coverage(xyz, Science.R709), Gamut.Coverage(xyz, Science.P3), Gamut.Coverage(xyz, Science.R2020));
                    }
                }

                b.Append("<table><tr><th>Stimolo</th><th>Y rif.</th><th>Y nit</th><th>ΔE</th><th>σ Y</th><th>x</th><th>y</th><th>R/G/B %</th><th>CCT K</th><th>Duv</th><th>Gamma</th><th>Note</th></tr>");
                foreach (var r in rows) {
                    string rgbCol = r.P.Grey && !double.IsNaN(r.Delta) && r.XYZ.Y > 0
                        ? string.Format(inv, "{0:F1}/{1:F1}/{2:F1}", r.Balance.X, r.Balance.Y, r.Balance.Z)
                        : "—";
                    b.AppendFormat(inv, "<tr><td>{0}</td><td>{1:F3}</td><td>{2:F3}</td><td>{3:F2}</td><td>{4:F4}</td><td>{5:F4}</td><td>{6:F4}</td><td>{7}</td><td>{8}</td><td>{9}</td><td>{10}</td><td style='text-align:left'>{11}</td></tr>",
                    Html(r.P.Name), r.P.Target.Y, double.IsNaN(r.XYZ.Y) ? "—" : r.XYZ.Y.ToString("F5", inv),
                    double.IsNaN(r.Delta) ? "—" : r.Delta.ToString("F2", inv), double.IsNaN(r.Sigma) ? "—" : r.Sigma.ToString("F4", inv),
                        double.IsNaN(r.xyY.X) ? "—" : r.xyY.X.ToString("F4", inv), double.IsNaN(r.xyY.Y) ? "—" : r.xyY.Y.ToString("F4", inv), rgbCol,
                        double.IsNaN(r.Temperature) ? "—" : r.Temperature.ToString("F0", inv),
                        double.IsNaN(r.Duv) ? "—" : r.Duv.ToString("+0.0000;-0.0000", inv),
                        double.IsNaN(r.Gamma) ? "—" : r.Gamma.ToString("F2", inv),
                        Html((r.Flag == "" ? "" : "[" + r.Flag + "] ") +
                             (r.Quality == ReadingQuality.DarkChromaUncertain ? "[Croma nero incerta] " : "") +
                             (r.Quality == ReadingQuality.SingleValid ? "[1x] " : "") +
                             (r.RollOff ? "[Roll-Off] " : "") +
                             (r.GamutClipped ? "[Gamut clip] " : "") + r.Advice));
                }
                b.Append("</table></div>");
            }
            b.Append("</body></html>");
            Local.VerifiedOverwrite(FileName("report.html"), b.ToString());
        }

        void AppendDeltaSvg(StringBuilder b, List<Reading> rows, CultureInfo inv) {
            double maxVal = Math.Max(4.0, Math.Ceiling(rows.Max(r => r.Delta)));
            double w = 520.0 / rows.Count;
            b.Append("<svg viewBox='0 0 580 240'><text x='14' y='20' fill='#9eb3c8' font-size='12'>Errore ΔE (" + (c.IsHlg ? "ITP · HLG" : (c.IsHdr10 ? "ITP · HDR10" : "2000")) + ")</text>");
            double y15 = 210.0 - (1.5 / maxVal) * 170.0;
            double y30 = 210.0 - (3.0 / maxVal) * 170.0;
            b.AppendFormat(inv, "<line x1='42' y1='{0:F1}' x2='565' y2='{0:F1}' stroke='#34d399' stroke-dasharray='4 4' opacity='.5'/>", y15);
            b.AppendFormat(inv, "<line x1='42' y1='{0:F1}' x2='565' y2='{0:F1}' stroke='#f59e0b' stroke-dasharray='4 4' opacity='.5'/>", y30);
            for (int i = 0; i < rows.Count; i++) {
                double h = Math.Min(170.0, (rows[i].Delta / maxVal) * 170.0);
                string col = rows[i].Delta <= 1.5 ? "#34d399" : rows[i].Delta <= 3.0 ? "#f59e0b" : "#f87171";
                b.AppendFormat(inv, "<rect x='{0:F1}' y='{1:F1}' width='{2:F1}' height='{3:F1}' fill='{4}' rx='2'><title>{5} · ΔE {6:F2}</title></rect>",
                    44 + i * w, 210 - h, Math.Max(2, w * 0.78), h, col, Html(rows[i].P.Name), rows[i].Delta);
            }
            b.AppendFormat(inv, "<text x='36' y='214' fill='#7f95ac' font-size='10' text-anchor='end'>0</text><text x='36' y='46' fill='#7f95ac' font-size='10' text-anchor='end'>{0:F0}</text></svg>", maxVal);
        }

        void AppendCieSvg(StringBuilder b, List<Reading> rows, CultureInfo inv) {
            Func<double, double> sx = x => 54.0 + (x / 0.80) * 480.0;
            Func<double, double> sy = y => 216.0 - (y / 0.90) * 184.0;
            b.Append("<svg viewBox='0 0 580 240'><text x='14' y='20' fill='#9eb3c8' font-size='12'>Diagramma CIE 1931 xy</text>");
            // Horseshoe outline
            var pts = new StringBuilder();
            for (int i = 0; i < SpectralLocus.GetLength(0); i++) {
                pts.AppendFormat(inv, "{0:F1},{1:F1} ", sx(SpectralLocus[i, 0]), sy(SpectralLocus[i, 1]));
            }
            b.Append("<polygon points='" + pts + "' fill='#182230' stroke='#3d526b' stroke-width='1.2'/>");
            // Gamut triangles
            Action<Matrix, string, string> drawTri = (m, color, dash) => {
                var p = Patterns.Axes.Take(3).Select(v => m.Apply(v).XYy()).ToArray();
                b.AppendFormat(inv, "<polygon points='{0:F1},{1:F1} {2:F1},{3:F1} {4:F1},{5:F1}' fill='none' stroke='{6}' stroke-width='1.3' stroke-dasharray='{7}'/>",
                    sx(p[0].X), sy(p[0].Y), sx(p[1].X), sy(p[1].Y), sx(p[2].X), sy(p[2].Y), color, dash);
            };
            drawTri(Science.R2020, "#6366f1", "4 3");
            drawTri(Science.P3, "#38bdf8", "3 2");
            drawTri(Science.R709, "#34d399", "");
            // D65 marker
            b.AppendFormat(inv, "<circle cx='{0:F1}' cy='{1:F1}' r='4' fill='none' stroke='#fff' stroke-width='1.2'/>", sx(0.3127), sy(0.3290));
            foreach (var r in rows) {
                if (double.IsNaN(r.xyY.X) || double.IsNaN(r.TargetXyY.X)) continue;
                b.AppendFormat(inv, "<line x1='{0:F1}' y1='{1:F1}' x2='{2:F1}' y2='{3:F1}' stroke='#64748b' stroke-width='0.9'/>",
                    sx(r.TargetXyY.X), sy(r.TargetXyY.Y), sx(r.xyY.X), sy(r.xyY.Y));
                b.AppendFormat(inv, "<rect x='{0:F1}' y='{1:F1}' width='5' height='5' fill='none' stroke='#cbd5e1' stroke-width='1'/>",
                    sx(r.TargetXyY.X) - 2.5, sy(r.TargetXyY.Y) - 2.5);
                b.AppendFormat(inv, "<circle cx='{0:F1}' cy='{1:F1}' r='3' fill='{2}'><title>{3} · ΔE {4:F2}</title></circle>",
                    sx(r.xyY.X), sy(r.xyY.Y), r.Delta <= 1.5 ? "#34d399" : r.Delta <= 3.0 ? "#f59e0b" : "#f87171", Html(r.P.Name), r.Delta);
            }
            b.Append("</svg>");
        }

        void AppendRgbBalanceSvg(StringBuilder b, List<Reading> rows, CultureInfo inv) {
            var greys = rows.Where(r => r.P.Grey && r.XYZ.Y > 0.05).OrderBy(r => r.P.Target.Y).ToList();
            b.Append("<svg viewBox='0 0 580 240'><text x='14' y='20' fill='#9eb3c8' font-size='12'>Bilanciamento RGB % (target 100% ±3%)</text>");
            // Band 97..103% around 100% (range 85..115%)
            Func<double, double> sy = pct => 210.0 - (Science.Clamp(pct, 85.0, 115.0) - 85.0) / 30.0 * 165.0;
            b.AppendFormat(inv, "<rect x='44' y='{0:F1}' width='520' height='{1:F1}' fill='#34d399' opacity='.09'/>", sy(103), sy(97) - sy(103));
            b.AppendFormat(inv, "<line x1='44' y1='{0:F1}' x2='564' y2='{0:F1}' stroke='#64748b' stroke-dasharray='4 4'/>", sy(100));
            if (greys.Count >= 2) {
                string[] cols = { "#f87171", "#34d399", "#60a5fa" };
                for (int ch = 0; ch < 3; ch++) {
                    var pts = new StringBuilder();
                    for (int i = 0; i < greys.Count; i++) {
                        double x = 44.0 + 520.0 * i / (greys.Count - 1);
                        double val = ch == 0 ? greys[i].Balance.X : ch == 1 ? greys[i].Balance.Y : greys[i].Balance.Z;
                        pts.AppendFormat(inv, "{0:F1},{1:F1} ", x, sy(val));
                    }
                    b.Append("<polyline fill='none' stroke='" + cols[ch] + "' stroke-width='2' points='" + pts + "'/>");
                }
            }
            b.AppendFormat(inv, "<text x='38' y='{0:F1}' fill='#7f95ac' font-size='10' text-anchor='end'>115%</text><text x='38' y='{1:F1}' fill='#7f95ac' font-size='10' text-anchor='end'>100%</text><text x='38' y='{2:F1}' fill='#7f95ac' font-size='10' text-anchor='end'>85%</text></svg>", sy(115), sy(100), sy(85));
        }

        void AppendLuminanceSvg(StringBuilder b, List<Reading> rows, CultureInfo inv) {
            var points = rows.Where(r => r.P.Grey && r.P.Target.Y > 0 && r.XYZ.Y > 0).ToList();
            b.Append("<svg viewBox='0 0 580 240'><text x='14' y='20' fill='#9eb3c8' font-size='12'>Curva Luminanza / EOTF (log cd/m²)</text>");
            if (points.Count >= 2) {
                double min = Math.Floor(Math.Log10(points.Min(r => Math.Min(r.P.Target.Y, r.XYZ.Y))));
                double max = Math.Ceiling(Math.Log10(points.Max(r => Math.Max(r.P.Target.Y, r.XYZ.Y))));
                if (max > min) {
                    Func<double, double> unit = n => (Math.Log10(n) - min) / (max - min);
                    b.Append("<line x1='52' y1='210' x2='556' y2='38' stroke='#64748b' stroke-dasharray='5 4'/>");
                    foreach (var r in points) {
                        double cx = 52.0 + 504.0 * unit(r.P.Target.Y);
                        double cy = 210.0 - 172.0 * unit(r.XYZ.Y);
                        b.AppendFormat(inv, "<circle cx='{0:F1}' cy='{1:F1}' r='4' fill='{2}'><title>{3} · {4:F3} nit</title></circle>",
                            cx, cy, r.Flag != "" ? "#f59e0b" : "#38d9c0", Html(r.P.Name), r.XYZ.Y);
                    }
                }
            }
            b.Append("</svg>");
        }

        public void Dispose() {
            log.Dispose();
            raw.Dispose();
            table.Dispose();
        }
    }
}
