// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace D65Cal {
    public sealed partial class MainWindow {
        ComboBox calProfile, calTool, calLight, calResult, calGrid, calRb;
        CheckBox useTools, hdrTone, hdrFine, sdrWb20, adioWb20Tool, wb20Include5, probeMap, measureBlack, skipPreCalBackup;
        string lastWb20MeterHint;
        TextBox nitWhite, nitLow, nitHigh, nitTol, nitWarn, nitMean, nitMeanWarn, nitMax, nitMaxWarn,
            nitShape, nitShapeWarn, wbMinutes, nitMinutes, calCandidates, calCmsPasses, calRefinements;
        WrapPanel nitLimits, iterationFields;
        TextBlock destination, preview, explanation, hdrScopeNote;
        Button startCal;
        Expander advancedCal, cmsAdvanced;
        CheckBox cmsWarningsOnly;
        ComboBox[] cmsModes;
        TextBox[] cmsThresholds;
        bool updatingPlan;

        static void Visible(UIElement item, bool show) {
            item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        static void Labeled(Panel parent, string name, Control input, double width) {
            var group = new StackPanel { Margin = new Thickness(0, 1, 10, 4) };
            var title = new TextBlock { Text = name, FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            input.Width = width;
            System.Windows.Automation.AutomationProperties.SetName(input, name);
            group.Children.Add(title);
            group.Children.Add(input);
            parent.Children.Add(group);
        }

        static void ShowField(Control field, bool show) { Visible((UIElement)field.Parent, show); }

        ComboBox Choice(Panel parent, string label, int width, params string[] labels) {
            var combo = new ComboBox();
            foreach (var name in labels) combo.Items.Add(new ComboBoxItem { Content = name });
            combo.SelectedIndex = 0;
            Labeled(parent, label, combo, width);
            combo.SelectionChanged += (s,e) => UpdatePlan();
            return combo;
        }

        TextBox NumberField(Panel parent, string label, string initial, int width = 70) {
            var box = new TextBox { Text = initial, MinHeight = 27 };
            Labeled(parent, label, box, width);
            box.TextChanged += (s,e) => UpdatePlan();
            return box;
        }

        CheckBox ToggleField(Panel row, string label, bool initial = false) {
            var check = new CheckBox { Content = label, IsChecked = initial, Margin = new Thickness(0, 5, 14, 5),
                VerticalAlignment = VerticalAlignment.Center };
            check.Checked += (s,e) => UpdatePlan();
            check.Unchecked += (s,e) => UpdatePlan();
            row.Children.Add(check);
            return check;
        }

        static double NitValue(TextBox field) {
            double value;
            if (!double.TryParse(field.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) || !(value > 0) || double.IsInfinity(value))
                throw new FormatException("Controlla il campo «" + System.Windows.Automation.AutomationProperties.GetName(field) + "». Usa un numero positivo.");
            return value;
        }

        NitGoal ReadNitGoal(LightChoice light) {
            var goal = new NitGoal { Warning = NitValue(nitWarn), MeanDe = NitValue(nitMean),
                WarnMeanDe = NitValue(nitMeanWarn), MaxDe = NitValue(nitMax), WarnMaxDe = NitValue(nitMaxWarn),
                Eotf = NitValue(nitShape), WarnEotf = NitValue(nitShapeWarn) };
            if (light == LightChoice.Range) {
                goal.Low = NitValue(nitLow);
                goal.High = NitValue(nitHigh);
                if (goal.Low >= goal.High) throw new FormatException("Il minimo in nit deve essere inferiore al massimo.");
            } else {
                goal.Target = NitValue(nitWhite);
                goal.Tolerance = NitValue(nitTol);
            }
            return goal;
        }

        static int IterationValue(TextBox field, int min, int max) {
            int value;
            if (!int.TryParse(field.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) ||
                value < min || value > max)
                throw new FormatException(System.Windows.Automation.AutomationProperties.GetName(field) +
                    " richiede un intero da " + min + " a " + max + ".");
            return value;
        }

        AutoCalPlan ReadPlan() {
            var selection = useTools.IsChecked == true ? calTool : calProfile;
            var item = selection.SelectedItem as ComboBoxItem;
            var prof = item == null || !(item.Tag is CalProfile) ? (CalProfile)(-1) : (CalProfile)item.Tag;
            bool adio20 = !setup.Hdr && (
                prof == CalProfile.OnlyWb20 || prof == CalProfile.Balance20 || prof == CalProfile.Balance20Cms ||
                (prof == CalProfile.Wb20 && adioWb20Tool != null && adioWb20Tool.IsChecked == true) ||
                ((prof == CalProfile.Balance || prof == CalProfile.BalanceCms) && sdrWb20 != null && sdrWb20.IsChecked == true));
            return new AutoCalPlan {
                Profile = prof,
                Light = (LightChoice)calLight.SelectedIndex, Result = (CalResult)calResult.SelectedIndex,
                HdrTone = hdrTone.IsChecked == true, HdrFine = hdrFine.IsChecked == true,
                AdioWb20 = adio20,
                Wb20Include5Pct = wb20Include5 != null && wb20Include5.IsChecked == true,
                SkipPreCalBackup = skipPreCalBackup != null && skipPreCalBackup.IsChecked == true,
                RbIterations = calRb.SelectedIndex, Extended = calGrid.SelectedIndex == 0,
                PostBlack = measureBlack.IsChecked == true, ProbeMap = probeMap.IsChecked == true
            };
        }

        Expander BuildCmsControls() {
            var body = new StackPanel();
            var actions = new WrapPanel();
            cmsWarningsOnly = ToggleField(actions,"Rendi tutti i veto qualitativi CMS non bloccanti");
            var reset = new Button { Content = "Ripristina valori CMS", Margin = new Thickness(6,0,0,0) };
            actions.Children.Add(reset);
            body.Children.Add(actions);
            var rules = new CmsPolicy().Rules;
            cmsModes = new ComboBox[rules.Length];
            cmsThresholds = new TextBox[rules.Length];
            var fields = new WrapPanel();
            for (int i = 0; i < rules.Length; i++) {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                cmsModes[i] = Choice(row,rules[i].Name,219,"Disattivato","Avviso","Bloccante");
                cmsModes[i].SelectedIndex = (int)rules[i].Mode;
                cmsThresholds[i] = NumberField(row,"Soglia",rules[i].Threshold.ToString("G"),65);
                fields.Children.Add(row);
            }
            reset.Click += (sender,args) => {
                updatingPlan = true;
                try {
                    cmsWarningsOnly.IsChecked = false;
                    for (int i = 0; i < rules.Length; i++) {
                        cmsModes[i].SelectedIndex = (int)rules[i].Mode;
                        cmsThresholds[i].Text = rules[i].Threshold.ToString("G");
                    }
                } finally { updatingPlan = false; }
                UpdatePlan();
            };
            body.Children.Add(fields);
            body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                "Le soglie valgono per la sessione. Il rumore può aumentare il margine. " +
                "Restano attivi i controlli tecnici e la verifica del ripristino." });
            return new Expander { Header = "CMS 2.2 · soglie e veto", Content = body };
        }

        CmsPolicy ReadCmsControls() {
            var policy = new CmsPolicy { WarningsOnly = cmsWarningsOnly.IsChecked == true };
            var rules = policy.Rules;
            for (int i = 0; i < rules.Length; i++) {
                var rule = rules[i];
                rule.Mode = (CmsMode)cmsModes[i].SelectedIndex;
                cmsThresholds[i].IsEnabled = rule.Mode != CmsMode.Off;
                if (rule.Mode == CmsMode.Off) continue;
                if (!double.TryParse(cmsThresholds[i].Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out rule.Threshold) || !(rule.Threshold >= 0) || double.IsInfinity(rule.Threshold))
                    throw new FormatException("Controlla la soglia per " + rule.Name + ".");
            }
            return policy;
        }

        CalibrationOptions OptionsFor(Setup cfg, AutoCalPlan plan) {
            bool adio20 = plan.HasAdioWb20(cfg);
            bool hdrAdioWb2 = cfg.IsHdr && plan.Profile == CalProfile.Balance && !plan.HdrTone && !plan.HdrFine;
            if ((!cfg.Hdr && (plan.HasWb || adio20 || plan.HasCms || plan.UsesGoal(cfg))) || hdrAdioWb2) {
                var it = plan.Iterations = new AdioIterations();
                if (plan.HasWb || plan.HasCms || hdrAdioWb2) it.Candidates = IterationValue(calCandidates,1,20);
                if (plan.HasCms && !cfg.Hdr) {
                    it.CmsPasses = IterationValue(calCmsPasses,1,5);
                    it.Refinements = IterationValue(calRefinements,0,3);
                    plan.CmsSettings = ReadCmsControls();
                }
                it.Minutes = IterationValue((!plan.HasCms && !plan.UsesGoal(cfg)) || hdrAdioWb2 ? wbMinutes : nitMinutes,1,180);
            }
            if (plan.UsesGoal(cfg)) plan.Goal = ReadNitGoal(plan.Light);
            return plan.Build(cfg);
        }

        string CalDestination() {
            if (setup.PatternOnly) return setup.PatternSource == PatternSourceKind.Dlna ? "Solo pattern DLNA" : "Solo pattern HDMI";
            if (!setup.Hardware) return "Simulatore offline · nessuna scrittura sul televisore";
            string tv = tvClient == null || !tvClient.IsPaired ? "TV da associare" : "TV Samsung · " + tvClient.Ip;
            var snap = tvClient == null ? null : tvClient.LastSnapshot;
            if (snap != null) tv += " · ultima lettura " + snap.InputSource + " / " + snap.PictureMode;
            string dlnaTag = setup.PatternSource == PatternSourceKind.Dlna ? " · DLNA" : "";
            return tv + dlnaTag + " · " + (string.IsNullOrEmpty(setup.Meter) ? "Sonda automatica" : setup.Meter) +
                (string.IsNullOrEmpty(setup.DisplayTechnology) ? "" : " · " + setup.DisplayTechnologyLabel) +
                (string.IsNullOrEmpty(setup.Correction) ? "" : " · " + Path.GetFileName(setup.Correction));
        }

        string CalBlock(Setup cfg) {
            return AutoCalPlan.BlockReason(cfg, tvClient != null && tvClient.IsPaired, tvClient != null && tvClient.WriteUnlocked);
        }

        bool ConfirmAutoCal(Setup cfg, AutoCalPlan plan, CalibrationOptions opts, string address, string context) {
            bool isDlna = cfg.PatternSource == PatternSourceKind.Dlna;
            var audit = isDlna ? null : RunSignalAudit(true);
            bool fail = audit != null && audit.HasFail;
            string signal = isDlna
                ? "Sorgente pattern · DLNA Live MPEG-TS (" + address + ":" + cfg.DlnaPort + ")"
                : (audit == null ? "Controllo segnale non disponibile." : audit.SummaryLine);
            if (fail) signal += "\nAttenzione, anomalie del segnale. Le misure potrebbero essere alterate.\n" +
                string.Join("\n", audit.Items.Where(i => i.Severity == "fail").Select(i => i.Check + " · " + i.Value + " · " + i.Detail));
            string srcLine = isDlna ? ("DLNA Live MPEG-TS · " + address + ":" + cfg.DlnaPort) : ("Uscita HDMI · " + cfg.Panel);
            string message = "TV Samsung · " + address + " · " + context.Replace("|", " / ") +
                "\n" + srcLine + "\n" + signal + "\n\n" + plan.Summary(cfg, opts) +
                "\n\n" + (opts.DryRun ? "Modifiche reali e temporanee. Al termine verrà richiesto il ripristino del backup." :
                    "Le modifiche accettate resteranno sul televisore.") +
                "\nVerifica ingresso, modalità immagine e posizione della sonda. Esc interrompe.\n\n" +
                (fail ? "Avviare comunque la prova sulla TV?" : "Avviare i pattern e autorizzare le modifiche sulla TV?");
            return MessageBox.Show(this, message, "AutoCal · conferma TV reale", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        void UpdatePlan() {
            if (startCal == null || updatingPlan || running != null) return;
            updatingPlan = true;
            try {
                bool isHdr = setup.IsHdr;
                for (int i = 0; i < calProfile.Items.Count; i++)
                    ((ComboBoxItem)calProfile.Items[i]).IsEnabled = !isHdr || i == 0;
                useTools.IsEnabled = !isHdr;
                bool forcedHdrReset = false;
                if (isHdr && calProfile.SelectedIndex != 0) {
                    calProfile.SelectedIndex = 0;
                    forcedHdrReset = true;
                }
                if (isHdr && useTools.IsChecked == true) {
                    useTools.IsChecked = false;
                    forcedHdrReset = true;
                }
                if (isHdr) {
                    hdrTone.IsChecked = false;
                    hdrFine.IsChecked = false;
                    if (forcedHdrReset) calResult.SelectedIndex = (int)CalResult.Restore;
                }
                bool tools = useTools.IsChecked == true;
                for (int i = 0; i < calTool.Items.Count; i++)
                    ((ComboBoxItem)calTool.Items[i]).IsEnabled = !isHdr || i == calTool.Items.Count-1;
                if (isHdr && !tools) calTool.SelectedIndex = calTool.Items.Count-1;
                string curMeter = setup.Meter ?? "";
                if (wb20Include5 != null && !string.Equals(lastWb20MeterHint, curMeter, StringComparison.Ordinal)) {
                    lastWb20MeterHint = curMeter;
                    wb20Include5.IsChecked = MeterGuidance.DefaultIncludeWb20Node5Pct(curMeter);
                }
                ShowField(calProfile,!tools);
                ShowField(calTool,tools);
                Visible(hdrScopeNote, isHdr);
                var plan = ReadPlan();
                if (plan.Diagnostic) {
                    calResult.SelectedIndex = (int)CalResult.Restore;
                    plan.Result = CalResult.Restore;
                }
                calResult.IsEnabled = !plan.Diagnostic;
                bool light = plan.UsesGoal(setup);
                bool wb = plan.HasWb && !setup.Hdr, cms = plan.HasCms && !setup.Hdr;
                bool hdrWb2 = isHdr && plan.Profile == CalProfile.Balance;
                bool sdrToolWb20 = !setup.Hdr && plan.Profile == CalProfile.Wb20;
                bool adio20 = plan.HasAdioWb20(setup);
                ShowField(calLight,light);
                ShowField(nitWhite,light && plan.Light == LightChoice.Manual);
                ShowField(nitLow,light && plan.Light == LightChoice.Range);
                ShowField(nitHigh,light && plan.Light == LightChoice.Range);
                Visible(hdrTone, false);
                Visible(hdrFine, false);
                Visible(sdrWb20,wb && !plan.HasProfileWb20);
                Visible(adioWb20Tool,sdrToolWb20);
                Visible(wb20Include5,adio20);
                ShowField(calRb,wb || hdrWb2);
                Visible(cmsAdvanced,cms);
                ShowField(calGrid,plan.Map);
                Visible(probeMap,plan.Map && setup.Hardware);
                Visible(measureBlack,!plan.Diagnostic && ((!setup.Hdr && setup.RelativeSdr && !setup.OverrideSdrBlack) || (setup.IsHlg && !setup.OverrideHlgBlack)));
                Visible(skipPreCalBackup,setup.Hardware && !plan.Diagnostic && !light);
                Visible(iterationFields,wb || hdrWb2 || adio20 || cms || light);
                ShowField(calCandidates,wb || hdrWb2 || cms);
                ShowField(wbMinutes,(wb || hdrWb2 || adio20) && !cms);
                ShowField(nitMinutes,cms || light);
                ShowField(calCmsPasses,cms);
                ShowField(calRefinements,cms);
                Visible(nitLimits,light);
                ShowField(nitTol,plan.Light != LightChoice.Range);
                Visible(advancedCal,wb || hdrWb2 || sdrToolWb20 || adio20 || cms || light || plan.Map ||
                    measureBlack.Visibility == Visibility.Visible || skipPreCalBackup.Visibility == Visibility.Visible);
                destination.Text = CalDestination();
                if (setup.Hardware && !setup.PatternOnly && CalBlock(setup) == null)
                    destination.Text += " · scrittura abilitata";
                destination.Foreground = setup.Hardware ? StudioTheme.Warn : StudioTheme.Accent;
                startCal.Content = plan.Diagnostic ? "Misura e ripristina" : plan.Result == CalResult.Restore
                    ? "Avvia prova e ripristina" : "Avvia calibrazione";
                string block = CalBlock(setup);
                try {
                    var opts = OptionsFor(setup, plan);
                    preview.Text = plan.Summary(setup, opts);
                } catch (FormatException ex) {
                    block = ex.Message;
                    preview.Text = "";
                } catch (InvalidOperationException ex) {
                    block = ex.Message;
                    preview.Text = "";
                }
                preview.Foreground = block == null ? StudioTheme.TextPrimary : StudioTheme.Warn;
                if (block != null) preview.Text = block + (preview.Text.Length == 0 ? "" : "\n" + preview.Text);
                startCal.IsEnabled = block == null;
            } finally { updatingPlan = false; }
        }

        UIElement BuildPage7StagedCal() {
            var dock = new DockPanel();
            var top = new StackPanel();
            var header = new DockPanel();
            var change = new Button { Content = "Cambia in Meter", Margin = new Thickness(10,0,0,0) };
            change.Click += (s,e) => ToggleDrawer(DrawerTab.Meter);
            DockPanel.SetDock(change, Dock.Right);
            header.Children.Add(change);
            destination = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13, FontWeight = FontWeights.SemiBold };
            header.Children.Add(destination);
            top.Children.Add(header);

            var row = new WrapPanel();
            calProfile = Choice(row,"Workflow",202,"Solo WB2","Solo WB20","WB2 + WB20","Solo CMS","WB2 + CMS","WB2 + WB20 + CMS");
            calTool = Choice(row,"Strumento",214,"Solo luminosità","Mappa WB2 SDR","Mappa gamma e ombre","WB20 classico");
            var workflows = new[] { CalProfile.Balance, CalProfile.OnlyWb20, CalProfile.Balance20, CalProfile.OnlyCms, CalProfile.BalanceCms, CalProfile.Balance20Cms };
            var tools = new[] { CalProfile.OnlyLight, CalProfile.Map, CalProfile.Gamma, CalProfile.Wb20 };
            for (int i = 0; i < workflows.Length; i++) ((ComboBoxItem)calProfile.Items[i]).Tag = workflows[i];
            for (int i = 0; i < tools.Length; i++) ((ComboBoxItem)calTool.Items[i]).Tag = tools[i];
            calLight = Choice(row, "Luminanza", 206, "Imposta un valore", "Intervallo");
            nitWhite = NumberField(row, "Bianco (nit)", "120");
            nitLow = NumberField(row, "Min (nit)", "110");
            nitHigh = NumberField(row, "Max (nit)", "130");
            calResult = Choice(row,"Al termine",205,"Ripristina (Dry-Run)","Mantieni se conforme","Chiedi conferma");
            useTools = ToggleField(row,"Strumenti separati");
            useTools.Checked += (s,e) => calResult.SelectedIndex = 0;
            useTools.Unchecked += (s,e) => calResult.SelectedIndex = 0;
            calTool.SelectionChanged += (s,e) => calResult.SelectedIndex = 0;
            top.Children.Add(row);

            hdrScopeNote = new TextBlock {
                Text = "HDR10 / HLG: attivo ADIO 2.2 WB a 2 punti. WB20 e CMS HDR restano fuori perimetro in questa versione.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11.5,
                Foreground = StudioTheme.Warn,
                Margin = new Thickness(0, 2, 0, 4),
                Visibility = Visibility.Collapsed
            };
            top.Children.Add(hdrScopeNote);

            var advanced = new StackPanel();
            var choices = new WrapPanel();
            calRb = Choice(choices,"Ricentraggi WB2",126,"0","1","2","3","4");
            calRb.SelectedIndex = 2;
            sdrWb20 = ToggleField(choices,"WB20 ADIO 2.2 dopo il WB2");
            adioWb20Tool = ToggleField(choices,"Usa solver ADIO 2.2 (Tikhonov a banda)", false);
            wb20Include5 = ToggleField(choices,"Includi nodo 5% IRE nel WB20", MeterGuidance.DefaultIncludeWb20Node5Pct(setup.Meter));
            lastWb20MeterHint = setup.Meter ?? "";
            hdrTone = ToggleField(choices,"Gamma e ombre HDR");
            hdrFine = ToggleField(choices,"WB20 dopo il WB2");
            calGrid = Choice(choices, "Livelli della mappa", 170, "6 · estesa", "3 · base");
            measureBlack = ToggleField(choices, "Rimisura il nero finale");
            probeMap = ToggleField(choices, "Prova luce ±1 se disponibile");
            skipPreCalBackup = ToggleField(choices, "Salta backup integrale pre-AutoCal (veloce)", false);
            skipPreCalBackup.ToolTip = "Salta la lettura iniziale delle griglie WB20 (60 celle) e CMS (18 celle) risparmiando ~3 min.\nMantiene la verifica rapida del contesto TV, usa un eventuale backup SHA-256 recente come riferimento e registra nel journal solo i controlli toccati.";
            advanced.Children.Add(choices);
            nitLimits = new WrapPanel();
            nitTol = NumberField(nitLimits, "Tolleranza ± nit", "2", 92);
            nitWarn = NumberField(nitLimits, "Avviso ± nit", "5", 80);
            nitMean = NumberField(nitLimits, "ΔE medio", "1");
            nitMeanWarn = NumberField(nitLimits, "Avviso medio", "2", 85);
            nitMax = NumberField(nitLimits, "ΔE max", "2");
            nitMaxWarn = NumberField(nitLimits, "Avviso max", "3", 80);
            nitShape = NumberField(nitLimits, "EOTF %", "2");
            nitShapeWarn = NumberField(nitLimits, "Avviso EOTF %", "5", 95);
            advanced.Children.Add(nitLimits);
            iterationFields = new WrapPanel();
            calCandidates = NumberField(iterationFields, "Candidati per mappa", "8", 124);
            calCmsPasses = NumberField(iterationFields,"Passaggi CMS","3",96);
            calRefinements = NumberField(iterationFields,"Rifiniture CMS","1",96);
            wbMinutes = NumberField(iterationFields,"Minuti ricerca WB2","120",110);
            nitMinutes = NumberField(iterationFields,"Minuti ricerca","90",95);
            advanced.Children.Add(iterationFields);
            cmsAdvanced = BuildCmsControls();
            advanced.Children.Add(cmsAdvanced);
            advancedCal = new Expander { Header = "Impostazioni avanzate", Content = advanced, Margin = new Thickness(0,3,0,4) };
            advancedCal.SetResourceReference(Control.ForegroundProperty, "TextSecondary");
            top.Children.Add(advancedCal);

            var footer = new DockPanel { Margin = new Thickness(0,5,0,0) };
            startCal = new Button { Style = (Style)Resources["PrimaryButton"], VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12,0,0,0), MinHeight = 36 };
            startCal.Click += (s,e) => RunStagedCalAsync();
            DockPanel.SetDock(startCal, Dock.Right);
            footer.Children.Add(startCal);
            preview = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            footer.Children.Add(preview);
            top.Children.Add(footer);
            var scroll = new ScrollViewer { Content = StripBox(top), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            dock.SizeChanged += (s,e) => scroll.MaxHeight = Math.Max(135, e.NewSize.Height * 0.62);
            DockPanel.SetDock(scroll, Dock.Top);
            dock.Children.Add(scroll);
            var progress = new StackPanel();
            txtAutoStage = new TextBlock { Text = "Pronto", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
            explanation = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            explanation.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            txtAutoStats = new TextBlock { FontFamily = StudioTheme.MonoFontFamily, FontSize = 11, TextWrapping = TextWrapping.Wrap };
            txtAutoStats.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            pbAuto = new ProgressBar { Height = 5, Margin = new Thickness(0, 5, 0, 0), Minimum = 0, Maximum = 100 };
            progress.Children.Add(txtAutoStage);
            progress.Children.Add(explanation);
            progress.Children.Add(txtAutoStats);
            progress.Children.Add(pbAuto);
            var progressCard = StripBox(progress);
            DockPanel.SetDock(progressCard, Dock.Top);
            dock.Children.Add(progressCard);
            autoCie = new CieChart(); autoRgb = new RgbBalanceChart(); autoGamma = new GammaChart(); autoDe = new DeltaChart();
            dock.Children.Add(Grid2x2(autoCie, autoRgb, autoGamma, autoDe));
            UpdatePlan();
            return dock;
        }
    }
}
