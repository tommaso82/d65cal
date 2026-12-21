// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace D65Cal {
    public sealed partial class MainWindow {
        ComboBox calProfile, calLight, calResult, calSolver, calGrid, calDepth, calRb;
        CheckBox stageEotf, stageWb, stageFine, stageCms, probeMap, measureBlack;
        TextBox nitWhite, nitLow, nitHigh, nitTol, nitWarn, nitMean, nitMeanWarn, nitMax, nitMaxWarn,
            nitShape, nitShapeWarn, nitPasses, nitMinutes, calCandidates, calCmsPasses, calRefinements;
        WrapPanel customStages, nitLimits, iterationFields;
        TextBlock destination, preview, explanation;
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
                if (light == LightChoice.Manual) goal.Target = NitValue(nitWhite);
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

        void SetDepth() {
            if (calDepth.SelectedIndex < 0 || calDepth.SelectedIndex == 3) return;
            var it = AdioIterations.Preset(calDepth.SelectedIndex);
            updatingPlan = true;
            try {
                nitPasses.Text = it.WbPasses.ToString();
                nitMinutes.Text = it.Minutes.ToString();
                calCandidates.Text = it.Candidates.ToString();
                calCmsPasses.Text = it.CmsPasses.ToString();
                calRefinements.Text = it.Refinements.ToString();
            } finally { updatingPlan = false; }
            UpdatePlan();
        }

        AutoCalPlan ReadPlan() {
            return new AutoCalPlan {
                Profile = (CalProfile)calProfile.SelectedIndex, Solver = (CalEngine)calSolver.SelectedIndex,
                Light = (LightChoice)calLight.SelectedIndex, Result = (CalResult)calResult.SelectedIndex,
                Eotf = stageEotf.IsChecked == true, Wb2 = stageWb.IsChecked == true,
                Wb20 = stageFine.IsChecked == true, Cms = stageCms.IsChecked == true,
                RbIterations = calRb.SelectedIndex,
                Extended = calGrid.SelectedIndex == 0, PostBlack = measureBlack.IsChecked == true,
                ProbeMap = probeMap.IsChecked == true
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
            if (!plan.Experimental && plan.Motor(cfg) == CalEngine.Joint && (plan.HasWb || plan.HasCms)) {
                plan.Iterations = new AdioIterations {
                    Candidates = IterationValue(calCandidates, 1, 20), WbPasses = plan.HasWb && !plan.Combined22(cfg) ? IterationValue(nitPasses, 1, 5) : 1,
                    CmsPasses = plan.HasCms ? IterationValue(calCmsPasses, 1, 5) : 1,
                    Refinements = IterationValue(calRefinements, 0, 3), Minutes = IterationValue(nitMinutes, 1, 180)
                };
            }
            if (plan.HasCms && plan.Motor(cfg) == CalEngine.Joint) plan.CmsSettings = ReadCmsControls();
            if (plan.UsesGoal(cfg)) plan.Goal = ReadNitGoal(plan.Light);
            var opts = plan.Build(cfg);
            if (!plan.Experimental && opts.UseJointWb2 && opts.Nits == null) opts.PreviousMap = previousMap;
            return opts;
        }

        string CalDestination() {
            if (setup.PatternOnly) return "Solo pattern HDMI";
            if (!setup.Hardware) return "Simulatore offline · nessuna scrittura sul televisore";
            string tv = tvClient == null || !tvClient.IsPaired ? "TV da associare" : "TV Samsung · " + tvClient.Ip;
            var snap = tvClient == null ? null : tvClient.LastSnapshot;
            if (snap != null) tv += " · ultima lettura " + snap.InputSource + " / " + snap.PictureMode;
            return tv + " · " + (string.IsNullOrEmpty(setup.Meter) ? "Sonda automatica" : setup.Meter) +
                (string.IsNullOrEmpty(setup.Correction) ? "" : " · " + Path.GetFileName(setup.Correction));
        }

        string CalBlock(Setup cfg) {
            return AutoCalPlan.BlockReason(cfg, tvClient != null && tvClient.IsPaired, tvClient != null && tvClient.WriteUnlocked);
        }

        bool ConfirmAutoCal(Setup cfg, AutoCalPlan plan, CalibrationOptions opts, string address, string context) {
            var audit = RunSignalAudit(true);
            bool fail = audit != null && audit.HasFail;
            string signal = audit == null ? "Controllo segnale non disponibile." : audit.SummaryLine;
            if (fail) signal += "\nAttenzione, anomalie del segnale. Le misure potrebbero essere alterate.\n" +
                string.Join("\n", audit.Items.Where(i => i.Severity == "fail").Select(i => i.Check + " · " + i.Value + " · " + i.Detail));
            string message = "TV Samsung · " + address + " · " + context.Replace("|", " / ") +
                "\nUscita HDMI · " + cfg.Panel + "\n" + signal + "\n\n" + plan.Summary(cfg, opts) +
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
                ((ComboBoxItem)calProfile.Items[(int)CalProfile.Map]).IsEnabled = !setup.Hdr;
                if (setup.Hdr && calProfile.SelectedIndex == (int)CalProfile.Map) calProfile.SelectedIndex = (int)CalProfile.Balance;
                for (int i = (int)CalProfile.OnlyCms; i < calProfile.Items.Count; i++)
                    ((ComboBoxItem)calProfile.Items[i]).IsEnabled = !setup.Hdr;
                if (setup.Hdr && calProfile.SelectedIndex >= (int)CalProfile.OnlyCms) calProfile.SelectedIndex = 0;
                var plan = ReadPlan();
                if (!plan.HasWb && plan.Solver == CalEngine.Adaptive) { calSolver.SelectedIndex = 0; plan = ReadPlan(); }
                bool joint = plan.Motor(setup) == CalEngine.Joint;
                bool canTarget = plan.UsesGoal(setup);
                bool lightOnly = plan.Profile == CalProfile.OnlyLight;
                bool probeOnly = plan.Profile == CalProfile.Gamma || (joint && !plan.HasWb && !plan.HasCms && plan.Eotf && !plan.Wb20 && !lightOnly);
                ((ComboBoxItem)calResult.Items[(int)CalResult.Review]).IsEnabled = plan.CanReview(setup);
                if (plan.Map || probeOnly || (plan.Result == CalResult.Review && !plan.CanReview(setup)))
                    calResult.SelectedIndex = (int)CalResult.Restore;
                plan = ReadPlan();
                calResult.IsEnabled = !plan.Map && !probeOnly;
                Visible(customStages, plan.Profile == CalProfile.Custom);
                ShowField(calLight, canTarget);
                ShowField(nitWhite, canTarget && plan.Light == LightChoice.Manual);
                ShowField(nitLow, canTarget && plan.Light == LightChoice.Range);
                ShowField(nitHigh, canTarget && plan.Light == LightChoice.Range);
                bool motor = plan.Profile == CalProfile.Custom || plan.Profile == CalProfile.OnlyCms || plan.HasWb;
                ((ComboBoxItem)calSolver.Items[(int)CalEngine.Adaptive]).IsEnabled = plan.HasWb;
                bool combined = plan.Combined22(setup);
                ShowField(calRb, plan.Experimental || combined);
                Visible(cmsAdvanced,joint && plan.HasCms);
                ShowField(calSolver, !plan.Experimental && motor && !setup.Hdr && plan.Profile != CalProfile.Quick && plan.Profile != CalProfile.GammaWb);
                ShowField(calGrid, (!plan.Experimental && !combined && joint && plan.HasWb) || plan.Map);
                Visible(probeMap, plan.Map && setup.Hardware);
                Visible(measureBlack, !plan.Map && !setup.Hdr && setup.RelativeSdr && !setup.OverrideSdrBlack);
                ShowField(calDepth, !plan.Experimental && joint && (plan.HasWb || plan.HasCms));
                ShowField(nitPasses, joint && plan.HasWb && !combined);
                Visible(iterationFields, !plan.Experimental && joint && (plan.HasWb || plan.HasCms));
                ShowField(calCmsPasses, joint && plan.HasCms);
                Visible(nitLimits, plan.UsesGoal(setup));
                ShowField(nitTol, plan.Light != LightChoice.Range);
                Visible(advancedCal, !setup.Hdr && (plan.Map || joint || (plan.HasWb && plan.Profile != CalProfile.Quick) ||
                    measureBlack.Visibility == Visibility.Visible));
                destination.Text = CalDestination();
                if (setup.Hardware && !setup.PatternOnly && CalBlock(setup) == null)
                    destination.Text += " · scrittura abilitata";
                destination.Foreground = setup.Hardware ? StudioTheme.Warn : StudioTheme.Accent;
                startCal.Content = plan.Map ? "Misura e ripristina" : plan.Result == CalResult.Restore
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
            calProfile = Choice(row, "Profilo", 224, "Solo WB2", "Rapida · WB2 v1.2", "Scala di grigi",
                "Completa", "Personalizzata", "Mappa WB2 SDR", "WB2 + CMS",
                "Solo CMS", "Solo luminosità", "Mappa gamma e ombre", "Mappa gamma + WB2", "ADIO 2.2 · WB2 sperimentale");
            calRb = Choice(row, "Iterazioni RB intermedie", 156, "0", "1", "2", "3", "4");
            calRb.SelectedIndex = 2;
            calLight = Choice(row, "Luminanza", 206, "Imposta un valore", "Intervallo");
            nitWhite = NumberField(row, "Bianco (nit)", "120");
            nitLow = NumberField(row, "Min (nit)", "110");
            nitHigh = NumberField(row, "Max (nit)", "130");
            calResult = Choice(row, "Al termine", 209, "Ripristina sempre (Dry-Run)", "Mantieni se conforme",
                "Chiedi sui compromessi", "Chiedi sempre");
            top.Children.Add(row);
            customStages = new WrapPanel();
            stageEotf = ToggleField(customStages, "Gamma e ombre");
            stageWb = ToggleField(customStages, "WB 2 punti", true);
            stageFine = ToggleField(customStages, "WB 20 punti");
            stageCms = ToggleField(customStages, "CMS 6 assi");
            top.Children.Add(customStages);

            var advanced = new StackPanel();
            var choices = new WrapPanel();
            calSolver = Choice(choices, "Motore", 165, "ADIO · congiunto", "ADIO v1.2", "Classico");
            calGrid = Choice(choices, "Livelli della mappa", 170, "6 · estesa", "3 · base");
            measureBlack = ToggleField(choices, "Rimisura il nero finale");
            probeMap = ToggleField(choices, "Prova luce ±1 se disponibile");
            calDepth = Choice(choices, "Ricerca ADIO", 140, "Rapida", "Bilanciata", "Approfondita", "Personalizzata");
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
            nitPasses = NumberField(iterationFields, "Passaggi WB2", "3", 92);
            calCmsPasses = NumberField(iterationFields, "Passaggi CMS", "3", 92);
            calRefinements = NumberField(iterationFields, "Rifiniture", "1", 78);
            nitMinutes = NumberField(iterationFields, "Minuti ricerca", "90", 90);
            foreach (var field in new[] {calCandidates, nitPasses, calCmsPasses, calRefinements, nitMinutes})
                field.TextChanged += (s,e) => { if (!updatingPlan) calDepth.SelectedIndex = 3; };
            calDepth.SelectionChanged += (s,e) => SetDepth();
            calDepth.SelectedIndex = 1;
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
