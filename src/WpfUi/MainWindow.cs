// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace D65Cal {
    // At most one command can wait. The drawer stays locked until readback and settling finish.
    internal sealed class DdcQueue {
        Action<CancellationToken> pending;

        internal bool TryQueue(Action<CancellationToken> command) {
            return Interlocked.CompareExchange(ref pending, command, null) == null;
        }

        internal void Clear() { Interlocked.Exchange(ref pending, null); }

        internal bool ApplyBetweenReadings(CancellationToken token, int delay) {
            var command = Interlocked.Exchange(ref pending, null);
            if (command == null) return false;
            token.ThrowIfCancellationRequested();
            command(token);
            if (token.WaitHandle.WaitOne(delay)) token.ThrowIfCancellationRequested();
            return true;
        }
    }

    public class ReadingRow {
        public string Stimolo { get; set; }
        public string Fase { get; set; }
        public string YRif { get; set; }
        public string YNit { get; set; }
        public string DeltaE { get; set; }
        public string Gamma { get; set; }
        public string RPct { get; set; }
        public string GPct { get; set; }
        public string BPct { get; set; }
        public string Cct { get; set; }
        public string Duv { get; set; }
        public string Cx { get; set; }
        public string Cy { get; set; }
        public string Esito { get; set; }

        public static ReadingRow From(Reading r) {
            var inv = CultureInfo.InvariantCulture;
            return new ReadingRow {
                Stimolo = r.P.Name,
                Fase = r.Phase,
                YRif = r.P.Target.Y.ToString("F2", inv),
                YNit = double.IsNaN(r.XYZ.Y) ? "—" : r.XYZ.Y.ToString(r.Quality == ReadingQuality.BelowMeterFloor ? "F5" : "F3", inv),
                DeltaE = double.IsNaN(r.Delta) ? "—" : r.Delta.ToString("F2", inv),
                Gamma = double.IsNaN(r.Gamma) ? "—" : r.Gamma.ToString("F2", inv),
                RPct = r.P.Grey && !double.IsNaN(r.Delta) && r.XYZ.Y > 0 ? r.Balance.X.ToString("F1", inv) : "—",
                GPct = r.P.Grey && !double.IsNaN(r.Delta) && r.XYZ.Y > 0 ? r.Balance.Y.ToString("F1", inv) : "—",
                BPct = r.P.Grey && !double.IsNaN(r.Delta) && r.XYZ.Y > 0 ? r.Balance.Z.ToString("F1", inv) : "—",
                Cct = double.IsNaN(r.Temperature) ? "—" : r.Temperature.ToString("F0", inv),
                Duv = double.IsNaN(r.Duv) ? "—" : r.Duv.ToString("+0.0000;-0.0000", inv),
                Cx = double.IsNaN(r.xyY.X) ? "—" : r.xyY.X.ToString("F4", inv),
                Cy = double.IsNaN(r.xyY.Y) ? "—" : r.xyY.Y.ToString("F4", inv),
                Esito = (r.Flag != "" ? "[" + r.Flag + "] " : "")
                    + (r.Quality == ReadingQuality.DarkChromaUncertain ? "[Croma nero incerta] " : "")
                    + (r.Quality == ReadingQuality.SingleValid ? "[1x] " : "")
                    + (r.RollOff ? "[Roll-Off] " : "")
                    + (r.GamutClipped ? "[Gamut clip] " : "") + r.Advice
            };
        }
    }

    public class GridTripleRow {
        public string Slot { get; set; }
        public string R { get; set; }
        public string G { get; set; }
        public string B { get; set; }
    }

    public class KeyValRow {
        public string Campo { get; set; }
        public string Valore { get; set; }
    }

    public sealed class MainWindow : Window {
        readonly ResourceDictionary theme;
        readonly Setup setup = new Setup();
        VirtualTv sim;
        SamsungClient tvClient;
        string lastTvBackupPath = "";
        string lastReportPath = "";
        double preRefWhite = double.NaN;
        double postRefWhite = double.NaN;
        double preRefBlack = double.NaN;
        bool preBlackFallback, preBlackManual, preBelow;
        string preConditions, setupConditions;
        Setup preSetup, postSetup, activeSessionSetup;
        bool lastHdr, lastMultipoint;

        void ClearPair() {
            preConditions = null;
            preSetup = postSetup = activeSessionSetup = null;
            preRefWhite = postRefWhite = preRefBlack = postRefBlack = double.NaN;
            preReadings.Clear(); postReadings.Clear();
        }

        void CheckConditions() {
            string key = setup.AcquisitionKey();
            if (drawer == null || setupConditions == key && lastMultipoint == setup.Multipoint) return;
            setupConditions = key;
            if (lastHdr != setup.Hdr || lastMultipoint != setup.Multipoint) {
                lastHdr = setup.Hdr; lastMultipoint = setup.Multipoint;
                sim = new VirtualTv(setup);
                activePatch = null;
                suppressingWorkflowEvent = true;
                try { cbWorkflow.SelectedIndex = setup.Hdr ? 1 : 0; }
                finally { suppressingWorkflowEvent = false; }
            } else if (sim != null) {
                sim.Context = setup.Context;
            }
            setup.ClearSdrAnchor();
            drawer.UpdateAnchorLabel();
            ClearPair();
            liveReadings.Clear(); ccReadings.Clear();
            allRows.Clear(); greyRows.Clear(); colorRows.Clear();
            RebuildActivePatch();
        }
        double postRefBlack = double.NaN;
        SignalAuditResult lastSignalAudit;
        string lastLutSessionSummary = "";
        double lastEffectiveGamma = 0.0;
        bool suppressingWorkflowEvent = false;

        readonly List<Reading> preReadings = new List<Reading>();
        readonly List<Reading> postReadings = new List<Reading>();
        readonly List<Reading> liveReadings = new List<Reading>();
        readonly List<Reading> ccReadings = new List<Reading>();
        readonly ObservableCollection<ReadingRow> allRows = new ObservableCollection<ReadingRow>();
        readonly ObservableCollection<ReadingRow> greyRows = new ObservableCollection<ReadingRow>();
        readonly ObservableCollection<ReadingRow> colorRows = new ObservableCollection<ReadingRow>();
        readonly ObservableCollection<GridTripleRow> wb20Rows = new ObservableCollection<GridTripleRow>();
        readonly ObservableCollection<GridTripleRow> cmsGridRows = new ObservableCollection<GridTripleRow>();
        readonly ObservableCollection<KeyValRow> baseTvRows = new ObservableCollection<KeyValRow>();
        readonly List<string> logs = new List<string>();

        CancellationTokenSource running;
        PatternWindow surface;
        volatile bool continuousActive;
        bool closeAfterRun;
        bool patternExpired;
        readonly DdcQueue ddc = new DdcQueue();
        volatile Patch activePatch;
        int currentPage = 1; // Default landing: Pre-Calibration

        // 4-Zone Shell Controls
        ComboBox cbWorkflow;
        TextBlock txtPageTitle, txtModePill, txtLivePatch, txtLiveMetrics, txtLiveDelta, txtLiveAdvice;
        Border patchSwatch, liveDeltaBadge, modePill, sidebarContainer;
        RgbBalanceBar liveBarR, liveBarG, liveBarB;
        RightDrawer drawer;
        Button btnMeter, btnSource, btnDisplay, btnDdc, btnTargets, btnTheme;
        Border ledMeter, ledSource, ledDisplay;
        Button btnReadSingle, btnReadCont, btnReadSeries, btnBottomAuto, btnStop;

        readonly Border[] navIndicators = new Border[10];
        readonly Button[] navButtons = new Button[10];
        readonly UIElement[] pages = new UIElement[10];

        // Page 0: Q90T Backup & 20pt Grid
        TextBlock txtQ90Status, txtQ90Progress;
        ProgressBar pbQ90;
        TextBox tbSessionLog;

        // Page 1: Pre-Cal
        TextBlock kpiPreAvg, kpiPreMax, kpiPrePeak, kpiPreGamut;
        CieChart preCie; RgbBalanceChart preRgb; GammaChart preGamma; DeltaChart preDe;

        // Page 2 & 3: Toolkit Dynamic Range / FALD
        TextBlock kpiDynBlack, kpiDynWhite, kpiDynContrast, txtSignalSummary;
        GammaChart dynGamma; DeltaChart dynDe;
        GammaChart faldEotf; DeltaChart faldDe;

        // Page 4: Luminance & Black
        TextBlock kpiLumY, kpiLumTarget, kpiLumErr, kpiLumGamma;
        GammaChart lumGamma; RgbBalanceChart lumRgb;

        // Page 5: Grayscale (2pt & 20pt) — 4-up metrology layout
        RgbBalanceChart gsRgb; GammaChart gsGamma; DeltaChart gsDe;

        // Page 6: Color Gamut & CMS
        CieChart cmsCie; SaturationErrorChart cmsSat;
        CheckBox chkCmsStim75, chkCmsUv, chkCmsZoom;

        // Page 7: Staged Automatic Calibration
        CheckBox chkStageEotf, chkStageWb2, chkStageWb20, chkStageCms, chkAutoRealTv, chkAdioWb2, chkMeasurePostBlack;
        CheckBox chkMapExtended, chkMapLight, chkReviewAdio, chkJoint, chkNitGoal;
        TextBox nitWhite, nitTol, nitWarn, nitMean, nitMeanWarn, nitMax, nitMaxWarn, nitShape, nitShapeWarn;
        TextBox nitPasses, nitMinutes;
        DisplayResponse previousMap;
        TextBlock txtAutoStage, txtAutoStats;
        ProgressBar pbAuto;
        CieChart autoCie; RgbBalanceChart autoRgb; GammaChart autoGamma; DeltaChart autoDe;

        // Page 8: ColorChecker 24
        ColorCheckerChart ccGrid; DeltaChart ccDe; CieChart ccCie;

        // Page 9: Post-Cal & Report
        TextBlock kpiPostAvg, kpiPostMax, kpiPostImp, kpiPostGamut, txtPostWhiteRef;
        CheckBox chkPostOverlay, chkPostUv, chkPostZoom, chkLockPreWhite;
        CieChart postCie; RgbBalanceChart postRgb; GammaChart postGamma; DeltaChart postDe;

        static readonly string[] PageNames = {
            "Q90T · Backup & 20pt",
            "Pre-Calibration",
            "Segnale 4:4:4 & Clipping",
            "FALD & Stability Toolkit",
            "Luminance & Black Level",
            "Grayscale (2pt & 20pt)",
            "Color Gamut & CMS",
            "Calibrazione Automatica",
            "ColorChecker 24",
            "Post-Cal & Report"
        };

        public MainWindow() {
            theme = StudioTheme.BuildStyles();
            Resources.MergedDictionaries.Add(theme);
            SetResourceReference(Window.BackgroundProperty, "BgApp");
            SetResourceReference(Window.ForegroundProperty, "TextPrimary");
            FontFamily = StudioTheme.UiFontFamily;
            FontSize = 12.2;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            var initPrefs = LocalPrefs.Load();
            setup.Gamma = initPrefs.ResolveSdrGamma();
            lastEffectiveGamma = setup.EffectiveGamma;

            sim = new VirtualTv(setup);
            activePatch = Patterns.Gray(setup, 80);

            Title = "D65Cal 0.6.1";
            if (StudioTheme.AppIcon != null) Icon = StudioTheme.AppIcon;
            Width = 1420;
            Height = 880;
            MinWidth = 1080;
            MinHeight = 680;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            BuildShell();
            drawer.LastCustomGamma = initPrefs.ResolveCustomGammaValue();
            drawer.SyncFromSetup();
            UpdateWorkflowSdrLabel();
            WireDrawer();
            RefreshDisplays();
            RefreshCcssList();
            CheckConditions();
            RefreshOemStatus();
            UpdateHardwareLeds();
            RunSignalAudit(false);
            SelectPage(1);

            PreviewKeyDown += OnKeyShortcut;
            Loaded += (s, e) => CheckPendingGpuLutRecovery();
            Closing += (s, e) => {
                if (running != null) { e.Cancel = true; closeAfterRun = true; CancelRun(); }
            };
        }

        void AddLog(string msg) {
            string line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " · " + msg;
            lock (logs) {
                logs.Add(line);
                if (logs.Count > 400) logs.RemoveAt(0);
            }
            Dispatcher.BeginInvoke(new Action(() => {
                if (tbSessionLog != null) {
                    tbSessionLog.AppendText(line + Environment.NewLine);
                    tbSessionLog.ScrollToEnd();
                }
            }));
        }

        void OnKeyShortcut(object sender, KeyEventArgs e) {
            if (e.Key == Key.Escape && running != null) { CancelRun(); e.Handled = true; return; }
            if (Keyboard.FocusedElement is TextBox) return;
            if (e.Key == Key.Space && running == null) { e.Handled = true; RunSinglePatchAsync(activePatch); }
            else if (e.Key == Key.C) { e.Handled = true; ToggleContinuous(); }
        }

        // ═══════════════════════════════════════════════════════════════
        // 4-ZONE INDUSTRIAL METROLOGY SHELL
        // ═══════════════════════════════════════════════════════════════
        void BuildShell() {
            var root = new DockPanel();
            root.SetResourceReference(Panel.BackgroundProperty, "BgApp");

            // 1) TOP COMPACT HARDWARE & WORKFLOW BAR (38px)
            var topBar = new Border { Height = 38, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 0, 10, 0) };
            topBar.SetResourceReference(Border.BackgroundProperty, "BgSurface");
            topBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var topDock = new DockPanel();

            // Left: Sidebar toggle + Workflow selector + active page title
            var topLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var btnToggleSide = new Button { Content = "☰", Style = (Style)Resources["ToolButton"], Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Mostra/Nascondi sidebar workflow" };
            btnToggleSide.Click += (s, e) => { sidebarContainer.Visibility = sidebarContainer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; };
            cbWorkflow = new ComboBox { Width = 200, MinHeight = 25, Margin = new Thickness(0, 0, 10, 0) };
            cbWorkflow.Items.Add("SDR · Rec.709 / BT.1886");
            cbWorkflow.Items.Add("HDR10 · ST.2084 / BT.2020");
            cbWorkflow.Items.Add("Toolkit Avanzato");
            cbWorkflow.SelectedIndex = 0;
            cbWorkflow.SelectionChanged += (s, e) => OnWorkflowChanged();

            txtPageTitle = new TextBlock { Text = "Pre-Calibration", FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            modePill = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            txtModePill = new TextBlock { Text = "SIMULATORE OFFLINE", FontFamily = StudioTheme.MonoFontFamily, FontSize = 10, FontWeight = FontWeights.Bold };
            modePill.Child = txtModePill;
            topLeft.Children.Add(btnToggleSide);
            topLeft.Children.Add(cbWorkflow);
            topLeft.Children.Add(txtPageTitle);
            topLeft.Children.Add(modePill);
            DockPanel.SetDock(topLeft, Dock.Left);
            topDock.Children.Add(topLeft);

            // Right: Hardware Status Drawer buttons (Meter · Source · Display · DDC · Targets)
            var topRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            btnMeter = MakeHwButton("Meter", out ledMeter, DrawerTab.Meter);
            btnSource = MakeHwButton("Source", out ledSource, DrawerTab.Source);
            btnDisplay = MakeHwButton("Display", out ledDisplay, DrawerTab.Display);
            btnDdc = new Button { Content = "⊞ DDC", Style = (Style)Resources["ToolButton"], Margin = new Thickness(2, 0, 2, 0) };
            btnDdc.Click += (s, e) => ToggleDrawer(DrawerTab.Ddc);
            btnTargets = new Button { Content = "⚙ Targets", Style = (Style)Resources["ToolButton"], Margin = new Thickness(2, 0, 6, 0) };
            btnTargets.Click += (s, e) => ToggleDrawer(DrawerTab.Targets);

            var sep = new Border { Width = 1, Height = 18, Margin = new Thickness(4, 0, 6, 0) };
            sep.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
            var btnGuide = new Button { Content = "Guida", Style = (Style)Resources["ToolButton"], Margin = new Thickness(0, 0, 2, 0) };
            btnGuide.Click += (s, e) => new GuideWindow(this, theme).ShowDialog();
            btnTheme = new Button { Content = "Chiaro", Style = (Style)Resources["ToolButton"] };
            btnTheme.Click += (s, e) => ToggleTheme();

            topRight.Children.Add(btnMeter);
            topRight.Children.Add(btnSource);
            topRight.Children.Add(btnDisplay);
            topRight.Children.Add(btnDdc);
            topRight.Children.Add(btnTargets);
            topRight.Children.Add(sep);
            topRight.Children.Add(btnGuide);
            topRight.Children.Add(btnTheme);
            DockPanel.SetDock(topRight, Dock.Right);
            topDock.Children.Add(topRight);

            topBar.Child = topDock;
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            // 2) BOTTOM PERSISTENT MEASUREMENT & TELEMETRY STRIP (52px)
            var botBar = BuildBottomStrip();
            DockPanel.SetDock(botBar, Dock.Bottom);
            root.Children.Add(botBar);

            // 3) LEFT COLLAPSIBLE WORKFLOW SIDEBAR (208px)
            sidebarContainer = BuildLeftSidebar();
            DockPanel.SetDock(sidebarContainer, Dock.Left);
            root.Children.Add(sidebarContainer);

            // 4) RIGHT DOCKED COLLAPSIBLE HARDWARE / DDC DRAWER (316px)
            drawer = new RightDrawer(setup, theme);
            DockPanel.SetDock(drawer, Dock.Right);
            root.Children.Add(drawer);

            // 5) CENTER METROLOGY CANVAS
            var center = new Grid { Margin = new Thickness(8) };
            pages[0] = BuildPage0Q90Backup();
            pages[1] = BuildPage1PreCal();
            pages[2] = BuildPage2DynamicRange();
            pages[3] = BuildPage3FaldToolkit();
            pages[4] = BuildPage4Luminance();
            pages[5] = BuildPage5Grayscale();
            pages[6] = BuildPage6ColorCms();
            pages[7] = BuildPage7StagedCal();
            pages[8] = BuildPage8ColorChecker();
            pages[9] = BuildPage9PostReport();
            foreach (var p in pages) center.Children.Add(p);
            root.Children.Add(center);

            Content = root;
        }

        Button MakeHwButton(string label, out Border led, DrawerTab tab) {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            led = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0), Background = StudioTheme.TextMuted };
            sp.Children.Add(led);
            sp.Children.Add(new TextBlock { Text = label, FontSize = 12 });
            var b = new Button { Content = sp, Style = (Style)Resources["ToolButton"], Margin = new Thickness(2, 0, 2, 0) };
            b.Click += (s, e) => ToggleDrawer(tab);
            return b;
        }

        void ToggleDrawer(DrawerTab tab) {
            if (drawer.ActiveTab == tab) drawer.ShowTab(DrawerTab.None);
            else drawer.ShowTab(tab);
            UpdateDrawerButtons();
        }

        void UpdateDrawerButtons() {
            var act = drawer.ActiveTab;
            btnMeter.Style = (Style)Resources[act == DrawerTab.Meter ? "ToolButtonActive" : "ToolButton"];
            btnSource.Style = (Style)Resources[act == DrawerTab.Source ? "ToolButtonActive" : "ToolButton"];
            btnDisplay.Style = (Style)Resources[act == DrawerTab.Display ? "ToolButtonActive" : "ToolButton"];
            btnDdc.Style = (Style)Resources[act == DrawerTab.Ddc ? "ToolButtonActive" : "ToolButton"];
            btnTargets.Style = (Style)Resources[act == DrawerTab.Targets ? "ToolButtonActive" : "ToolButton"];
        }

        Border BuildLeftSidebar() {
            var outer = new Border { Width = 206, BorderThickness = new Thickness(0, 0, 1, 0) };
            outer.SetResourceReference(Border.BackgroundProperty, "BgSurface");
            outer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

            var sp = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
            Action<string> addGroup = title => {
                var g = new TextBlock { Text = title, FontSize = 10, FontWeight = FontWeights.Bold, Margin = new Thickness(12, 10, 8, 4) };
                g.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                sp.Children.Add(g);
            };
            Action<int> addItem = idx => {
                var row = new Grid();
                var ind = new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent };
                var b = new Button {
                    Content = PageNames[idx],
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(14, 6, 8, 6),
                    FontSize = 12,
                    Cursor = Cursors.Hand
                };
                b.Template = BuildSideNavTemplate();
                b.Click += (s, e) => SelectPage(idx);
                row.Children.Add(b);
                row.Children.Add(ind);
                navIndicators[idx] = ind;
                navButtons[idx] = b;
                sp.Children.Add(row);
            };

            addGroup("SETUP");
            addItem(0);
            addGroup("VALUTAZIONE");
            addItem(1); addItem(2); addItem(3);
            addGroup("CALIBRAZIONE");
            addItem(4); addItem(5); addItem(6); addItem(7);
            addGroup("VERIFICA & REPORT");
            addItem(8); addItem(9);

            outer.Child = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            return outer;
        }

        ControlTemplate BuildSideNavTemplate() {
            const string x = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
  <Border x:Name='bd' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
    <ContentPresenter HorizontalAlignment='Left' VerticalAlignment='Center'/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'>
      <Setter TargetName='bd' Property='Background' Value='{DynamicResource BgHover}'/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(x);
        }

        Border BuildBottomStrip() {
            var bar = new Border { Height = 52, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
            bar.SetResourceReference(Border.BackgroundProperty, "BgSurface");
            bar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var dock = new DockPanel();

            // Right: Measurement action strip
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btnReadSingle = new Button { Content = "▶ Singola", Margin = new Thickness(0, 0, 5, 0), Padding = new Thickness(10, 6, 10, 6), ToolTip = "Lettura singola patch attivo (Spazio)" };
            btnReadSingle.Click += (s, e) => RunSinglePatchAsync(activePatch);
            btnReadCont = new Button { Content = "⟳ Continua", Margin = new Thickness(0, 0, 5, 0), Padding = new Thickness(10, 6, 10, 6), ToolTip = "Lettura Continua in tempo reale (C)" };
            btnReadCont.Click += (s, e) => ToggleContinuous();
            btnReadSeries = new Button { Content = "▦ Leggi Serie", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 0, 5, 0), Padding = new Thickness(12, 6, 12, 6), ToolTip = "Esegue la serie di misura della pagina corrente" };
            btnReadSeries.Click += (s, e) => RunActivePageSeries();
            btnBottomAuto = new Button { Content = "⚡ Auto-Calibra", Margin = new Thickness(0, 0, 5, 0), Padding = new Thickness(10, 6, 10, 6) };
            btnBottomAuto.Click += (s, e) => { SelectPage(7); RunStagedCalAsync(false); };
            btnStop = new Button { Content = "■ Stop", Style = (Style)Resources["DangerButton"], IsEnabled = false, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 6, 10, 6), ToolTip = "Interrompi subito (Esc)" };
            btnStop.Click += (s, e) => CancelRun();

            var bPrev = new Button { Content = "◀", Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 3, 0), ToolTip = "Pagina precedente" };
            bPrev.Click += (s, e) => { if (currentPage > 0) SelectPage(currentPage - 1); };
            var bNext = new Button { Content = "▶", Padding = new Thickness(8, 6, 8, 6), ToolTip = "Pagina successiva" };
            bNext.Click += (s, e) => { if (currentPage < pages.Length - 1) SelectPage(currentPage + 1); };

            actions.Children.Add(btnReadSingle); actions.Children.Add(btnReadCont); actions.Children.Add(btnReadSeries);
            actions.Children.Add(btnBottomAuto); actions.Children.Add(btnStop); actions.Children.Add(bPrev); actions.Children.Add(bNext);
            DockPanel.SetDock(actions, Dock.Right);
            dock.Children.Add(actions);

            // Left: Live Telemetry Swatch + Numeric Readout + Compact R/G/B Bars
            var tele = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            patchSwatch = new Border { Width = 30, Height = 30, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 9, 0), Background = StudioTheme.B("#808080") };
            patchSwatch.SetResourceReference(Border.BorderBrushProperty, "BorderStrong");
            tele.Children.Add(patchSwatch);

            var numStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            txtLivePatch = new TextBlock { Text = "Patch: 80%", FontWeight = FontWeights.SemiBold, FontSize = 11.5 };
            txtLiveMetrics = new TextBlock { Text = "Y: — nit  ·  CCT: — K  ·  xy: —", FontFamily = StudioTheme.MonoFontFamily, FontSize = 11 };
            txtLiveMetrics.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            numStack.Children.Add(txtLivePatch);
            numStack.Children.Add(txtLiveMetrics);
            tele.Children.Add(numStack);

            liveDeltaBadge = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            liveDeltaBadge.SetResourceReference(Border.BackgroundProperty, "BgInput");
            liveDeltaBadge.SetResourceReference(Border.BorderBrushProperty, "BorderStrong");
            txtLiveDelta = new TextBlock { Text = "ΔE —", FontFamily = StudioTheme.MonoFontFamily, FontWeight = FontWeights.Bold, FontSize = 12.5 };
            liveDeltaBadge.Child = txtLiveDelta;
            tele.Children.Add(liveDeltaBadge);

            // Compact live RGB balance bars right in the bottom bar!
            var rgbMini = new StackPanel { Width = 118, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            liveBarR = new RgbBalanceBar(StudioTheme.B("#EF5350")) { Height = 9, Margin = new Thickness(0, 0, 0, 2) };
            liveBarG = new RgbBalanceBar(StudioTheme.B("#2ECC71")) { Height = 9, Margin = new Thickness(0, 0, 0, 2) };
            liveBarB = new RgbBalanceBar(StudioTheme.B("#42A5F5")) { Height = 9 };
            rgbMini.Children.Add(liveBarR); rgbMini.Children.Add(liveBarG); rgbMini.Children.Add(liveBarB);
            tele.Children.Add(rgbMini);
            DockPanel.SetDock(tele, Dock.Left);
            dock.Children.Add(tele);

            txtLiveAdvice = new TextBlock { Text = "Pronto · premi Serie o Continua", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
            txtLiveAdvice.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            dock.Children.Add(txtLiveAdvice);

            bar.Child = dock;
            return bar;
        }

        // ═══════════════════════════════════════════════════════════════
        // PAGES (10 METROLOGY & CALIBRATION VIEWS)
        // ═══════════════════════════════════════════════════════════════
        static Border StripBox(UIElement child) {
            var b = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6), Child = child };
            b.SetResourceReference(Border.BackgroundProperty, "BgCard");
            b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            return b;
        }

        static Grid KpiStrip(params Tuple<string, Action<TextBlock>>[] items) {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            for (int i = 0; i < items.Length; i++) {
                if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var sp = new StackPanel();
                var l = new TextBlock { Text = items[i].Item1.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeights.SemiBold };
                l.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                var v = new TextBlock { Text = "—", FontFamily = StudioTheme.MonoFontFamily, FontSize = 17, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 0) };
                items[i].Item2(v);
                sp.Children.Add(l); sp.Children.Add(v);
                var b = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 6), Child = sp };
                b.SetResourceReference(Border.BackgroundProperty, "BgCard");
                b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                Grid.SetColumn(b, i * 2);
                g.Children.Add(b);
            }
            return g;
        }

        static Grid Grid2x2(UIElement a, UIElement b, UIElement c, UIElement d) {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(a, 0); Grid.SetColumn(a, 0);
            Grid.SetRow(b, 0); Grid.SetColumn(b, 2);
            Grid.SetRow(c, 2); Grid.SetColumn(c, 0);
            Grid.SetRow(d, 2); Grid.SetColumn(d, 2);
            g.Children.Add(a); g.Children.Add(b); g.Children.Add(c); g.Children.Add(d);
            return g;
        }

        static DataGrid MakeReadingGrid(ObservableCollection<ReadingRow> src, bool compactGrey) {
            var dg = new DataGrid { ItemsSource = src };
            Action<string, string, double> col = (h, b, w) => dg.Columns.Add(new DataGridTextColumn { Header = h, Binding = new Binding(b), Width = new DataGridLength(w) });
            col("Stimolo", "Stimolo", compactGrey ? 60 : 146);
            if (!compactGrey) col("Fase", "Fase", 56);
            col("Y rif", "YRif", 58);
            col("Y nit", "YNit", 64);
            col("ΔE", "DeltaE", 48);
            if (compactGrey) {
                col("γ", "Gamma", 46);
                col("R%", "RPct", 54);
                col("G%", "GPct", 54);
                col("B%", "BPct", 54);
                col("CCT", "Cct", 52);
                col("Duv", "Duv", 66);
            } else {
                col("x", "Cx", 62);
                col("y", "Cy", 62);
                col("Esito", "Esito", 230);
            }
            return dg;
        }

        // PAGE 0: Q90T Full 20-Point WB (60 values), CMS (18 values) & Verified Backup
        UIElement BuildPage0Q90Backup() {
            var dock = new DockPanel();
            // Top strip: row 1 = status text (never clipped), row 2 = action buttons
            var topBarStack = new StackPanel();
            txtQ90Status = new TextBlock { Text = "Samsung TV non associato · apri Display in alto per inserire l'IP LAN e associare.", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            txtQ90Progress = new TextBlock { Text = "Il Backup Completo legge tutti i 20 punti WB (60 valori) e 6 assi CMS (18 valori) scorrendo i soli selettori menu senza modificare alcun valore RGB/immagine (ripristina selettori e toggle originali).", FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
            txtQ90Progress.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            var btns = new WrapPanel();
            var bOpenDisp = new Button { Content = "Connetti Q90T…", Margin = new Thickness(0, 0, 6, 2) };
            bOpenDisp.Click += (s, e) => { drawer.ShowTab(DrawerTab.Display); UpdateDrawerButtons(); };
            var bReadAll = new Button { Content = "Leggi Tutti i 20 Punti & CMS", Margin = new Thickness(0, 0, 6, 2) };
            bReadAll.Click += (s, e) => TvReadFullGridsAsync();
            var bBackup = new Button { Content = "Backup Completo (SHA-256)", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 0, 6, 2) };
            bBackup.Click += (s, e) => TvBackupAsync();
            var bRestoreFile = new Button { Content = "Ripristina da File Backup…", Style = (Style)Resources["DangerButton"], Margin = new Thickness(0, 0, 0, 2) };
            bRestoreFile.Click += (s, e) => TvRestoreFromFileAsync();
            btns.Children.Add(bOpenDisp); btns.Children.Add(bReadAll); btns.Children.Add(bBackup); btns.Children.Add(bRestoreFile);
            topBarStack.Children.Add(txtQ90Status);
            topBarStack.Children.Add(txtQ90Progress);
            topBarStack.Children.Add(btns);

            var topStack = new StackPanel();
            topStack.Children.Add(StripBox(topBarStack));
            pbQ90 = new ProgressBar { Height = 4, Margin = new Thickness(0, 0, 0, 6), Minimum = 0, Maximum = 100, Value = 0 };
            topStack.Children.Add(pbQ90);
            DockPanel.SetDock(topStack, Dock.Top);
            dock.Children.Add(topStack);

            var split = new Grid();
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

            // Col 0: Full 20-Point WB Grid (5%..100%)
            var dgWb20 = new DataGrid { ItemsSource = wb20Rows };
            dgWb20.Columns.Add(new DataGridTextColumn { Header = "WB 20pt", Binding = new Binding("Slot"), Width = 72 });
            dgWb20.Columns.Add(new DataGridTextColumn { Header = "Rosso", Binding = new Binding("R"), Width = 64 });
            dgWb20.Columns.Add(new DataGridTextColumn { Header = "Verde", Binding = new Binding("G"), Width = 64 });
            dgWb20.Columns.Add(new DataGridTextColumn { Header = "Blu", Binding = new Binding("B"), Width = 64 });
            Grid.SetColumn(dgWb20, 0);
            split.Children.Add(dgWb20);

            // Col 2: Base Picture Settings + CMS 6-Axis Grid
            var mid = new Grid();
            mid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.4, GridUnitType.Star) });
            mid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            mid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var dgBase = new DataGrid { ItemsSource = baseTvRows };
            dgBase.Columns.Add(new DataGridTextColumn { Header = "Parametro Q90T", Binding = new Binding("Campo"), Width = 148 });
            dgBase.Columns.Add(new DataGridTextColumn { Header = "Valore", Binding = new Binding("Valore"), Width = 96 });
            var dgCms = new DataGrid { ItemsSource = cmsGridRows };
            dgCms.Columns.Add(new DataGridTextColumn { Header = "CMS Asse", Binding = new Binding("Slot"), Width = 80 });
            dgCms.Columns.Add(new DataGridTextColumn { Header = "R", Binding = new Binding("R"), Width = 54 });
            dgCms.Columns.Add(new DataGridTextColumn { Header = "G", Binding = new Binding("G"), Width = 54 });
            dgCms.Columns.Add(new DataGridTextColumn { Header = "B", Binding = new Binding("B"), Width = 54 });
            Grid.SetRow(dgBase, 0); Grid.SetRow(dgCms, 2);
            mid.Children.Add(dgBase); mid.Children.Add(dgCms);
            Grid.SetColumn(mid, 2);
            split.Children.Add(mid);

            // Col 4: Live Event & Protocol Log
            var logDock = new DockPanel();
            var logHdr = new Border { BorderThickness = new Thickness(1, 1, 1, 0), Padding = new Thickness(8, 4, 8, 4) };
            logHdr.SetResourceReference(Border.BackgroundProperty, "BgSurface");
            logHdr.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            logHdr.Child = new TextBlock { Text = "Registro Sessione & Protocollo", FontWeight = FontWeights.SemiBold, FontSize = 11.5 };
            DockPanel.SetDock(logHdr, Dock.Top);
            logDock.Children.Add(logHdr);
            tbSessionLog = new TextBox {
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Top, FontFamily = StudioTheme.MonoFontFamily, FontSize = 10.8
            };
            logDock.Children.Add(tbSessionLog);
            Grid.SetColumn(logDock, 4);
            split.Children.Add(logDock);

            dock.Children.Add(split);
            return dock;
        }

        // PAGE 1: Pre-Calibration (4-up)
        UIElement BuildPage1PreCal() {
            var dock = new DockPanel();
            var kpis = KpiStrip(
                Tuple.Create<string, Action<TextBlock>>("Pre-Cal ΔE Medio", v => kpiPreAvg = v),
                Tuple.Create<string, Action<TextBlock>>("Pre-Cal ΔE Max", v => kpiPreMax = v),
                Tuple.Create<string, Action<TextBlock>>("Luminanza Picco (nit)", v => kpiPrePeak = v),
                Tuple.Create<string, Action<TextBlock>>("Copertura Gamut (CIE xy)", v => kpiPreGamut = v)
            );
            DockPanel.SetDock(kpis, Dock.Top);
            dock.Children.Add(kpis);
            preCie = new CieChart(); preRgb = new RgbBalanceChart(); preGamma = new GammaChart(); preDe = new DeltaChart();
            dock.Children.Add(Grid2x2(preCie, preRgb, preGamma, preDe));
            return dock;
        }

        // PAGE 2: Toolkit · Dynamic Range, Clipping & Signal Integrity
        UIElement BuildPage2DynamicRange() {
            var dock = new DockPanel();
            var barWrap = new StackPanel();
            var bar = new WrapPanel();
            var bClip = new Button { Content = "Serie Clipping Nero/Bianco", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 0, 6, 2) };
            bClip.Click += (s, e) => RunSeriesAsync(5, "Clipping");
            var bGray = new Button { Content = "Scala Grigi 0–100%", Margin = new Thickness(0, 0, 6, 2) };
            bGray.Click += (s, e) => RunSeriesAsync(1, "DynamicRange");
            var bAudit = new Button { Content = "Verifica Segnale (4:4:4 / LUT / ICC)", Margin = new Thickness(0, 0, 6, 2) };
            bAudit.Click += (s, e) => { RunSignalAudit(true); drawer.ShowTab(DrawerTab.Source); UpdateDrawerButtons(); };
            var b444 = new Button { Content = "Pattern 4:4:4 (1px)", Margin = new Thickness(0, 0, 6, 2) };
            b444.Click += (s, e) => RunVisualPatternAsync(true);
            var bClipVis = new Button { Content = "Pattern Clipping (0–255)", Margin = new Thickness(0, 0, 0, 2) };
            bClipVis.Click += (s, e) => RunVisualPatternAsync(false);
            bar.Children.Add(bClip); bar.Children.Add(bGray); bar.Children.Add(bAudit); bar.Children.Add(b444); bar.Children.Add(bClipVis);
            txtSignalSummary = new TextBlock { Text = "Signal Integrity: premi 'Verifica Segnale' per controllare RGB 4:4:4, LUT GPU/VCGT e ICC.", FontFamily = StudioTheme.MonoFontFamily, FontSize = 11, Margin = new Thickness(0, 5, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            txtSignalSummary.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            barWrap.Children.Add(bar);
            barWrap.Children.Add(txtSignalSummary);

            var top = new StackPanel();
            top.Children.Add(StripBox(barWrap));
            top.Children.Add(KpiStrip(
                Tuple.Create<string, Action<TextBlock>>("Nero Misurato (nit)", v => kpiDynBlack = v),
                Tuple.Create<string, Action<TextBlock>>("Bianco Picco (nit)", v => kpiDynWhite = v),
                Tuple.Create<string, Action<TextBlock>>("Contrasto Nativo / FALD", v => kpiDynContrast = v)
            ));
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dynGamma = new GammaChart(); dynDe = new DeltaChart { GreyOnly = true };
            Grid.SetColumn(dynGamma, 0); Grid.SetColumn(dynDe, 2);
            g.Children.Add(dynGamma); g.Children.Add(dynDe);
            dock.Children.Add(g);
            return dock;
        }

        // PAGE 3: Toolkit · FALD Windows, Mastering 1000/4000 & Sensor Stability
        UIElement BuildPage3FaldToolkit() {
            var dock = new DockPanel();
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            var bFald = new Button { Content = "Finestre FALD (1–100%)", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 0, 6, 0) };
            bFald.Click += (s, e) => RunSeriesAsync(6, "FALD");
            var bRep = new Button { Content = "Ripetibilità / Stabilità Sonda", Margin = new Thickness(0, 0, 6, 0) };
            bRep.Click += (s, e) => RunSeriesAsync(9, "Stabilità");
            var bMast = new Button { Content = "Mastering HDR 1000 / 4000", Margin = new Thickness(0, 0, 6, 0) };
            bMast.Click += (s, e) => RunSeriesAsync(7, "Mastering");
            var bPrec = new Button { Content = "Precondizionamento" };
            bPrec.Click += (s, e) => RunSeriesAsync(10, "Precondizionamento");
            bar.Children.Add(bFald); bar.Children.Add(bRep); bar.Children.Add(bMast); bar.Children.Add(bPrec);
            var top = StripBox(bar);
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            faldEotf = new GammaChart(); faldDe = new DeltaChart();
            Grid.SetRow(faldEotf, 0); Grid.SetRow(faldDe, 2);
            g.Children.Add(faldEotf); g.Children.Add(faldDe);
            dock.Children.Add(g);
            return dock;
        }

        // PAGE 4: Luminance & Black Level
        UIElement BuildPage4Luminance() {
            var dock = new DockPanel();
            var bar = new DockPanel();
            var pBtns = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (int ire in new[] { 100, 75, 50, 10, 5, 0 }) {
                int v = ire;
                var b = new Button { Content = v == 100 ? "Bianco 100%" : v == 0 ? "Nero 0%" : v + "% IRE", Margin = new Thickness(0, 0, 5, 0) };
                b.Click += (s, e) => SelectPatch(setup.Hdr ? Patterns.GrayIre(setup, v) : Patterns.Gray(setup, v));
                pBtns.Children.Add(b);
            }
            var bDdc = new Button { Content = "Apri Controlli DDC (Backlight / Ombre) →", Style = (Style)Resources["PrimaryButton"] };
            bDdc.Click += (s, e) => { drawer.ShowTab(DrawerTab.Ddc); UpdateDrawerButtons(); };
            DockPanel.SetDock(bDdc, Dock.Right);
            bar.Children.Add(bDdc); bar.Children.Add(pBtns);

            var top = new StackPanel();
            top.Children.Add(StripBox(bar));
            top.Children.Add(KpiStrip(
                Tuple.Create<string, Action<TextBlock>>("Luminanza Misurata", v => kpiLumY = v),
                Tuple.Create<string, Action<TextBlock>>("Target Luminanza", v => kpiLumTarget = v),
                Tuple.Create<string, Action<TextBlock>>("Scostamento %", v => kpiLumErr = v),
                Tuple.Create<string, Action<TextBlock>>("Gamma Puntuale", v => kpiLumGamma = v)
            ));
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lumGamma = new GammaChart(); lumRgb = new RgbBalanceChart();
            Grid.SetColumn(lumGamma, 0); Grid.SetColumn(lumRgb, 2);
            g.Children.Add(lumGamma); g.Children.Add(lumRgb);
            dock.Children.Add(g);
            return dock;
        }

        // PAGE 5: Grayscale 2pt & 20pt (4-up)
        UIElement BuildPage5Grayscale() {
            var dock = new DockPanel();
            var strip = new DockPanel();
            var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var b80 = new Button { Content = "80% Gain", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 0, 4, 0) };
            b80.Click += (s, e) => SelectPatch(setup.Hdr ? Patterns.Gray(setup, 100) : Patterns.Gray(setup, 80));
            var b25 = new Button { Content = "25% Offset", Margin = new Thickness(0, 0, 8, 0) };
            b25.Click += (s, e) => SelectPatch(setup.Hdr ? Patterns.Gray(setup, 10) : Patterns.Gray(setup, 25));
            leftBtns.Children.Add(b80); leftBtns.Children.Add(b25);
            for (int ire = 10; ire <= 100; ire += 10) {
                int v = ire;
                var b = new Button { Content = v + "%", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 3, 0), FontSize = 11 };
                b.Click += (s, e) => SelectPatch(setup.Hdr ? Patterns.GrayIre(setup, v) : Patterns.Gray(setup, v));
                leftBtns.Children.Add(b);
            }
            var bDdc = new Button { Content = "⊞ Controlli WB 2pt", Margin = new Thickness(8, 0, 0, 0) };
            bDdc.Click += (s, e) => { drawer.ShowTab(DrawerTab.Ddc); UpdateDrawerButtons(); };
            DockPanel.SetDock(bDdc, Dock.Right);
            strip.Children.Add(bDdc); strip.Children.Add(leftBtns);
            var top = StripBox(strip);
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            gsRgb = new RgbBalanceChart();
            gsGamma = new GammaChart();
            gsDe = new DeltaChart { GreyOnly = true };
            var dgGrey = MakeReadingGrid(greyRows, true);
            dock.Children.Add(Grid2x2(gsRgb, gsGamma, gsDe, dgGrey));
            return dock;
        }

        // PAGE 6: Color Gamut & CMS (75% stimulus default + 100% option)
        UIElement BuildPage6ColorCms() {
            var dock = new DockPanel();
            var strip = new DockPanel();
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            string[] axLbl = { "Red", "Green", "Blue", "Cyan", "Magenta", "Yellow" };
            for (int i = 0; i < 6; i++) {
                int ax = i;
                var b = new Button { Content = axLbl[i] + " 75%", Margin = new Thickness(0, 0, 5, 0) };
                b.Click += (s, e) => SelectPatch(setup.CmsStimulus75
                    ? Patterns.Colour75(setup, ax, 0.75)
                    : Patterns.Colour(setup, ax, 0.75, setup.ColorReferenceLevel));
                left.Children.Add(b);
            }
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            chkCmsStim75 = new CheckBox { Content = "Stimolo 75% (CMS)", IsChecked = true, Margin = new Thickness(0, 0, 10, 0), ToolTip = "Sweep 25/50/75/100% saturazione al 75% di stimolo (codice 191 Full / 180 Limited) per evitare clipping su QLED/LCD." };
            chkCmsStim75.Checked += (s, e) => { setup.CmsStimulus75 = true; CheckConditions(); RefreshAllCharts(); };
            chkCmsStim75.Unchecked += (s, e) => { setup.CmsStimulus75 = false; CheckConditions(); RefreshAllCharts(); };
            chkCmsUv = new CheckBox { Content = "CIE 1976 u'v'", Margin = new Thickness(0, 0, 10, 0) };
            chkCmsZoom = new CheckBox { Content = "Zoom D65", Margin = new Thickness(0, 0, 10, 0) };
            RoutedEventHandler chg = (s, e) => RefreshAllCharts();
            chkCmsUv.Checked += chg; chkCmsUv.Unchecked += chg;
            chkCmsZoom.Checked += chg; chkCmsZoom.Unchecked += chg;
            var bDdc = new Button { Content = "⊞ Controlli CMS" };
            bDdc.Click += (s, e) => { drawer.ShowTab(DrawerTab.Ddc); UpdateDrawerButtons(); };
            right.Children.Add(chkCmsStim75); right.Children.Add(chkCmsUv); right.Children.Add(chkCmsZoom); right.Children.Add(bDdc);
            DockPanel.SetDock(right, Dock.Right);
            strip.Children.Add(right); strip.Children.Add(left);
            var top = StripBox(strip);
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            var split = new Grid();
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            cmsCie = new CieChart();
            Grid.SetColumn(cmsCie, 0);
            split.Children.Add(cmsCie);

            var rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            cmsSat = new SaturationErrorChart();
            var dgCol = MakeReadingGrid(colorRows, false);
            Grid.SetRow(cmsSat, 0); Grid.SetRow(dgCol, 2);
            rightGrid.Children.Add(cmsSat); rightGrid.Children.Add(dgCol);
            Grid.SetColumn(rightGrid, 2);
            split.Children.Add(rightGrid);

            dock.Children.Add(split);
            return dock;
        }

        static TextBox NitField(WrapPanel row, string label, string initial) {
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var box = new TextBox { Text = initial, Width = 45, Margin = new Thickness(5, 2, 10, 2) };
            row.Children.Add(box);
            return box;
        }

        static double NitValue(TextBox field) {
            double value;
            if (!double.TryParse(field.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) || !(value > 0) || double.IsInfinity(value))
                throw new FormatException("Controlla i valori del target SDR. Usa numeri positivi.");
            return value;
        }

        NitGoal ReadNitGoal(Setup cfg) {
            double rounds = NitValue(nitPasses), minutes = NitValue(nitMinutes);
            if (rounds != Math.Truncate(rounds) || rounds > 3 || minutes != Math.Truncate(minutes) || minutes > 120)
                throw new FormatException("Usa da 1 a 3 passaggi e da 1 a 120 minuti interi.");
            var goal = new NitGoal { Target = NitValue(nitWhite), Tolerance = NitValue(nitTol), Warning = NitValue(nitWarn),
                MeanDe = NitValue(nitMean), WarnMeanDe = NitValue(nitMeanWarn), MaxDe = NitValue(nitMax),
                WarnMaxDe = NitValue(nitMaxWarn), Eotf = NitValue(nitShape), WarnEotf = NitValue(nitShapeWarn),
                Passes = (int)rounds, Minutes = (int)minutes };
            goal.Validate(cfg);
            return goal;
        }

        // PAGE 7: Staged Automatic Calibration
        UIElement BuildPage7StagedCal() {
            var dock = new DockPanel();
            var ctrl = new DockPanel();
            var checks = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            chkStageEotf = new CheckBox { Content = "1 · EOTF/Ombre", IsChecked = true, Margin = new Thickness(0, 0, 12, 2) };
            chkStageWb2 = new CheckBox { Content = "2 · WB 2pt", IsChecked = true, Margin = new Thickness(0, 0, 12, 2) };
            chkStageWb20 = new CheckBox { Content = "3 · WB 20pt", IsChecked = false, Margin = new Thickness(0, 0, 12, 2) };
            chkStageCms = new CheckBox { Content = "4 · CMS 6 Assi", IsChecked = true, Margin = new Thickness(0, 0, 14, 2) };
            chkAdioWb2 = new CheckBox {
                Content = "ADIO WB2 (SDR)",
                IsChecked = false,
                Margin = new Thickness(0, 0, 14, 2),
                ToolTip = "Cicli adattivi Gain/Offset, recupero del miglior stato verificato e guardie fotometriche pre-registrate (δ_Y,tot +0,5 pp, δ_W -2,0%). Seleziona automaticamente 2 · WB 2pt."
            };
            chkAdioWb2.Checked += (s, e) => { if (chkStageWb2 != null) chkStageWb2.IsChecked = true; };
            chkStageWb2.Unchecked += (s, e) => { if (chkAdioWb2 != null) chkAdioWb2.IsChecked = false; };
            chkMeasurePostBlack = new CheckBox {
                Content = "Ri-misura B_post 0%",
                IsChecked = false,
                Margin = new Thickness(0, 0, 14, 2),
                ToolTip = "Opzionale: ri-misura il nero 0% IRE a fine calibrazione SDR per la decomposizione fotometrica (altrimenti eredita B_0 e lo dichiara)."
            };
            chkAutoRealTv = new CheckBox { Content = "Samsung TV Reale", IsEnabled = false, Margin = new Thickness(0, 0, 8, 2) };
            checks.Children.Add(chkStageEotf); checks.Children.Add(chkStageWb2); checks.Children.Add(chkStageWb20);
            checks.Children.Add(chkStageCms); checks.Children.Add(chkAdioWb2); checks.Children.Add(chkMeasurePostBlack);
            checks.Children.Add(chkAutoRealTv);

            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var bDry = new Button { Content = "Dry-Run (ripristina)", Margin = new Thickness(0, 0, 6, 0) };
            bDry.Click += (s, e) => RunStagedCalAsync(true);
            var bRun = new Button { Content = "⚡ Avvia Calibrazione a Stadi", Style = (Style)Resources["PrimaryButton"] };
            bRun.Click += (s, e) => RunStagedCalAsync(false);
            btns.Children.Add(bDry); btns.Children.Add(bRun);
            DockPanel.SetDock(btns, Dock.Right);
            ctrl.Children.Add(btns); ctrl.Children.Add(checks);

            var topStack = new StackPanel();
            topStack.Children.Add(StripBox(ctrl));
            var mapRow = new WrapPanel();
            var mapButton = new Button { Content = "Mappa SDR · misura e ripristina", Margin = new Thickness(0, 0, 12, 0),
                ToolTip = "Sessione separata. Gain e Offset RGB ±2, verifica combinata e ritorno al punto iniziale. Ignora gli stadi di AutoCal." };
            mapButton.Click += (s, e) => RunStagedCalAsync(true, true);
            chkMapExtended = new CheckBox { Content = "Aggiungi 20, 50 e 90%", Margin = new Thickness(0, 4, 12, 0) };
            chkMapLight = new CheckBox { Content = "Backlight ±1 se disponibile", Margin = new Thickness(0, 4, 12, 0) };
            chkReviewAdio = new CheckBox { Content = "ADIO · chiedi sui compromessi SDR", Margin = new Thickness(0, 4, 0, 0),
                ToolTip = "Solo AutoCal ADIO SDR. Mostra una scelta per regressioni fotometriche limitate, dopo una seconda misura. Disattivato = guardie originali." };
            chkJoint = new CheckBox { Content = "ADIO v2 · scelta congiunta", Margin = new Thickness(0, 4, 12, 0),
                ToolTip = "AutoCal SDR · usa la mappa verificata o la misura durante WB2. Prova fino a tre configurazioni e riconferma la migliore. Seleziona Backlight solo per consentirne la regolazione." };
            chkJoint.Checked += (s, e) => { chkAdioWb2.IsChecked = true; };
            chkAdioWb2.Unchecked += (s, e) => { chkJoint.IsChecked = false; };
            mapRow.Children.Add(chkJoint);
            mapRow.Children.Add(mapButton); mapRow.Children.Add(chkMapExtended); mapRow.Children.Add(chkMapLight); mapRow.Children.Add(chkReviewAdio);
            chkNitGoal = new CheckBox { Content = "Target SDR in nit · luce ±6", Margin = new Thickness(12, 4, 0, 0),
                ToolTip = "Sperimentale. Regola la luce pannello di una tacca alla volta e ripete WB2 se serve. Richiede Relative Y. La mappa separata ignora questo ciclo." };
            mapRow.Children.Add(chkNitGoal);
            topStack.Children.Add(StripBox(mapRow));
            var nitRow = new WrapPanel();
            nitWhite = NitField(nitRow, "Bianco (nit)", "120");
            nitTol = NitField(nitRow, "±", "2");
            nitWarn = NitField(nitRow, "Avviso ±", "5");
            nitMean = NitField(nitRow, "Grigi ΔE00 medio", "1");
            nitMeanWarn = NitField(nitRow, "Avviso", "2");
            nitMax = NitField(nitRow, "ΔE00 max", "2");
            nitMaxWarn = NitField(nitRow, "Avviso", "3");
            nitShape = NitField(nitRow, "EOTF %", "2");
            nitShapeWarn = NitField(nitRow, "Avviso", "5");
            nitPasses = NitField(nitRow, "Passaggi WB2", "3");
            nitMinutes = NitField(nitRow, "Minuti ricerca", "45");
            var nitBox = StripBox(nitRow);
            nitBox.Visibility = Visibility.Collapsed;
            topStack.Children.Add(nitBox);
            chkNitGoal.Checked += (s, e) => {
                chkJoint.IsChecked = true;
                chkMapLight.IsChecked = false;
                chkMapLight.IsEnabled = false;
                nitBox.Visibility = Visibility.Visible;
            };
            chkNitGoal.Unchecked += (s, e) => { chkMapLight.IsEnabled = true; nitBox.Visibility = Visibility.Collapsed; };
            chkJoint.Unchecked += (s, e) => { chkNitGoal.IsChecked = false; };

            var progBox = new DockPanel();
            txtAutoStage = new TextBlock { Text = "Pronto · Backup SHA-256 automatico prima della prima modifica.", FontWeight = FontWeights.SemiBold, FontSize = 12 };
            txtAutoStats = new TextBlock { Text = "", FontFamily = StudioTheme.MonoFontFamily, FontSize = 11 };
            txtAutoStats.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            DockPanel.SetDock(txtAutoStats, Dock.Right);
            progBox.Children.Add(txtAutoStats); progBox.Children.Add(txtAutoStage);
            var progWrap = new StackPanel();
            progWrap.Children.Add(progBox);
            pbAuto = new ProgressBar { Height = 5, Margin = new Thickness(0, 5, 0, 0), Minimum = 0, Maximum = 100 };
            progWrap.Children.Add(pbAuto);
            topStack.Children.Add(StripBox(progWrap));
            DockPanel.SetDock(topStack, Dock.Top);
            dock.Children.Add(topStack);

            autoCie = new CieChart(); autoRgb = new RgbBalanceChart(); autoGamma = new GammaChart(); autoDe = new DeltaChart();
            dock.Children.Add(Grid2x2(autoCie, autoRgb, autoGamma, autoDe));
            return dock;
        }

        // PAGE 8: 24-Patch ColorChecker Validation
        UIElement BuildPage8ColorChecker() {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            ccGrid = new ColorCheckerChart();
            Grid.SetColumn(ccGrid, 0);
            g.Children.Add(ccGrid);

            var right = new Grid();
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            ccCie = new CieChart();
            ccDe = new DeltaChart();
            Grid.SetRow(ccCie, 0); Grid.SetRow(ccDe, 2);
            right.Children.Add(ccCie); right.Children.Add(ccDe);
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            return g;
        }

        // PAGE 9: Post-Calibration & Pre/Post Report
        UIElement BuildPage9PostReport() {
            var dock = new DockPanel();
            var bar = new DockPanel();
            var opts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            chkPostOverlay = new CheckBox { Content = "Sovrapponi Prima/Dopo", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
            chkPostUv = new CheckBox { Content = "CIE 1976 u'v'", Margin = new Thickness(0, 0, 12, 0) };
            chkPostZoom = new CheckBox { Content = "Zoom D65", Margin = new Thickness(0, 0, 12, 0) };
            chkLockPreWhite = new CheckBox { Content = "Blocca W/B Pre su Post-Cal", IsChecked = false, ToolTip = "Se attivo, la serie Post-Cal congela sia il bianco W_pre sia il nero B_pre della Pre-Cal per un confronto BT.1886 sullo stesso identico target." };
            RoutedEventHandler chg = (s, e) => RefreshAllCharts();
            chkPostOverlay.Checked += chg; chkPostOverlay.Unchecked += chg;
            chkPostUv.Checked += chg; chkPostUv.Unchecked += chg;
            chkPostZoom.Checked += chg; chkPostZoom.Unchecked += chg;
            opts.Children.Add(chkPostOverlay); opts.Children.Add(chkPostUv); opts.Children.Add(chkPostZoom); opts.Children.Add(chkLockPreWhite);

            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var bPost = new Button { Content = "Acquisisci Post-Cal (Dopo)", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 0, 6, 0) };
            bPost.Click += (s, e) => RunSeriesAsync(11, "Dopo");
            var bRep = new Button { Content = "Esporta Report HTML / PDF" };
            bRep.Click += (s, e) => ExportPrePostReport();
            btns.Children.Add(bPost); btns.Children.Add(bRep);
            DockPanel.SetDock(btns, Dock.Right);
            bar.Children.Add(btns); bar.Children.Add(opts);

            var barWrap = new StackPanel();
            barWrap.Children.Add(bar);
            txtPostWhiteRef = new TextBlock { Text = "Riferimento Bianco SDR: —", FontFamily = StudioTheme.MonoFontFamily, FontSize = 10.8, Margin = new Thickness(0, 4, 0, 0) };
            txtPostWhiteRef.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            barWrap.Children.Add(txtPostWhiteRef);

            var top = new StackPanel();
            top.Children.Add(StripBox(barWrap));
            top.Children.Add(KpiStrip(
                Tuple.Create<string, Action<TextBlock>>("ΔE Medio (Prima → Dopo)", v => kpiPostAvg = v),
                Tuple.Create<string, Action<TextBlock>>("ΔE Max (Prima → Dopo)", v => kpiPostMax = v),
                Tuple.Create<string, Action<TextBlock>>("Riduzione Errore", v => kpiPostImp = v),
                Tuple.Create<string, Action<TextBlock>>("Copertura Gamut", v => kpiPostGamut = v)
            ));
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            var tabs = new TabControl { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            postCie = new CieChart(); postRgb = new RgbBalanceChart(); postGamma = new GammaChart(); postDe = new DeltaChart();
            tabs.Items.Add(new TabItem { Header = "Confronto Grafico (4-Up)", Content = Grid2x2(postCie, postRgb, postGamma, postDe) });
            tabs.Items.Add(new TabItem { Header = "Tabella Completa", Content = MakeReadingGrid(allRows, false) });
            dock.Children.Add(tabs);
            return dock;
        }

        // ═══════════════════════════════════════════════════════════════
        // WIRING, NAVIGATION & HARDWARE ACTIONS
        // ═══════════════════════════════════════════════════════════════
        void UpdateWorkflowSdrLabel() {
            if (cbWorkflow == null || cbWorkflow.Items.Count == 0) return;
            string label = "SDR · Rec.709 / " + setup.GammaShortLabel;
            if (string.Equals(cbWorkflow.Items[0] as string, label, StringComparison.Ordinal)) return;
            suppressingWorkflowEvent = true;
            try {
                int sel = cbWorkflow.SelectedIndex;
                cbWorkflow.Items[0] = label;
                cbWorkflow.SelectedIndex = sel;
            } finally {
                suppressingWorkflowEvent = false;
            }
        }

        void RebuildActivePatch() {
            if (activePatch == null) {
                activePatch = setup.Hdr ? Patterns.Gray(setup, 100) : Patterns.Gray(setup, 80);
                return;
            }
            if (activePatch.Grey && !double.IsNaN(activePatch.Ire)) {
                activePatch = setup.Hdr ? Patterns.Gray(setup, 100) : Patterns.Gray(setup, activePatch.Ire);
            } else if (activePatch.Color >= 0 && activePatch.Color < 6) {
                activePatch = setup.CmsStimulus75
                    ? Patterns.Colour75(setup, activePatch.Color, 0.75)
                    : Patterns.Colour(setup, activePatch.Color, 0.75, setup.ColorReferenceLevel);
            } else {
                activePatch = setup.Hdr ? Patterns.Gray(setup, 100) : Patterns.Gray(setup, 80);
            }
            UpdatePatchSwatch(activePatch);
        }

        void InvalidateGammaDependentState(bool persistGamma, double customVal) {
            double curG = setup.EffectiveGamma;
            bool changed = Math.Abs(lastEffectiveGamma - curG) > 1e-6;
            UpdateWorkflowSdrLabel();
            if (persistGamma) {
                LocalPrefs.SaveSdrGamma(curG, customVal);
            }
            if (changed) {
                lastEffectiveGamma = curG;
                setup.ClearSdrAnchor();
                drawer.UpdateAnchorLabel();
                sim = new VirtualTv(setup);
                preReadings.Clear(); postReadings.Clear(); liveReadings.Clear(); ccReadings.Clear();
                allRows.Clear(); greyRows.Clear(); colorRows.Clear();
                preRefWhite = double.NaN; postRefWhite = double.NaN;
                preRefBlack = double.NaN; postRefBlack = double.NaN;
                RebuildActivePatch();
                AddLog("Target SDR aggiornato → " + setup.GammaLabel + " (cache misure e ancoraggio invalidate).");
            }
        }

        void WireDrawer() {
            drawer.OnCloseRequested = UpdateDrawerButtons;
            drawer.OnSdrGammaChanged = (g, cust) => {
                if (running != null) {
                    setup.Gamma = lastEffectiveGamma;
                    drawer.SyncFromSetup();
                    return;
                }
                InvalidateGammaDependentState(true, cust);
                UpdateHardwareLeds();
                RefreshAllCharts();
            };
            drawer.OnSetupChanged = () => {
                if (running != null) {
                    setup.Gamma = lastEffectiveGamma;
                    drawer.SyncFromSetup();
                    return;
                }
                CheckConditions();
                if (Math.Abs(lastEffectiveGamma - setup.EffectiveGamma) > 1e-6) {
                    InvalidateGammaDependentState(true, drawer.LastCustomGamma);
                } else {
                    RebuildActivePatch();
                }
                UpdateWorkflowSdrLabel();
                UpdateHardwareLeds();
                RunSignalAudit(false);
                RefreshAllCharts();
            };
            drawer.OnProbeMeter = ProbeMetersAsync;
            drawer.OnBrowseCcss = BrowseSpectralFile;
            drawer.OnSelectSpectral = path => ActivateSpectralProfile(path, true);
            drawer.OnAnchorReset = () => { ClearPair(); RebuildActivePatch(); RefreshAllCharts(); };
            drawer.OnRefreshDisplays = RefreshDisplays;
            drawer.OnManualRgb = rgb => RunSinglePatchAsync(new Patch(setup, "RGB " + rgb.X + "/" + rgb.Y + "/" + rgb.Z, rgb, rgb.Min == rgb.Max));
            drawer.OnResetSim = ResetSimulator;
            drawer.OnTvVerify = TvVerifyAsync;
            drawer.OnTvPair = TvPairAndReadAsync;
            drawer.OnTvRead = TvReadAsync;
            drawer.OnTvReadFullGrids = TvReadFullGridsAsync;
            drawer.OnTvBackup = TvBackupAsync;
            drawer.OnTvToggleUnlock = TvToggleUnlock;
            drawer.OnTvTestWrite = TvTestWriteAsync;
            drawer.OnTvRestore = TvRestoreLastAsync;
            drawer.OnMeasureSdrAnchor = MeasureSdrAnchorAsync;
            drawer.OnSignalAudit = () => RunSignalAudit(true);
            drawer.OnTestChroma444 = () => RunVisualPatternAsync(true);
            drawer.OnTestClipping = () => RunVisualPatternAsync(false);
            drawer.OnDdcTvWrite = (axis, key, value, before) => {
                var client = tvClient;
                if (client == null || !client.WriteUnlocked || !setup.Hardware || client.LastSnapshot == null) return;
                string context = client.LastSnapshot.Context;
                DispatchDdc(ct => client.Ddc(context, axis, key, value, before, ct),
                    key == null ? "Asse CMS " + axis : key + " = " + value);
            };
            drawer.OnDdcSimWrite = (idx, v) => DispatchDdc(ct => sim.Change(idx, v), "SIM " + idx + " = " + v);
            drawer.GetSimValues = () => sim.Snapshot();
            drawer.GetTvClient = () => tvClient;
        }

        void OnWorkflowChanged() {
            if (suppressingWorkflowEvent || running != null) return;
            int i = cbWorkflow.SelectedIndex;
            if (i == 0) { setup.Hdr = false; }
            else if (i == 1) { setup.Hdr = true; }
            else if (i == 2) { SelectPage(2); return; }
            CheckConditions();
            sim = new VirtualTv(setup);
            preReadings.Clear(); postReadings.Clear(); liveReadings.Clear(); ccReadings.Clear();
            allRows.Clear(); greyRows.Clear(); colorRows.Clear();
            activePatch = setup.Hdr ? Patterns.Gray(setup, 100) : Patterns.Gray(setup, 80);
            drawer.SyncFromSetup();
            UpdateWorkflowSdrLabel();
            UpdateHardwareLeds();
            RunSignalAudit(false);
            RefreshAllCharts();
        }

        public void SelectPage(int idx) {
            currentPage = Math.Max(0, Math.Min(pages.Length - 1, idx));
            txtPageTitle.Text = PageNames[currentPage];
            for (int i = 0; i < pages.Length; i++) {
                bool on = i == currentPage;
                pages[i].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                navIndicators[i].Background = on ? StudioTheme.Accent : Brushes.Transparent;
                navButtons[i].Background = on ? StudioTheme.AccentSubtle : Brushes.Transparent;
                navButtons[i].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            RefreshAllCharts();
        }

        public void ToggleTheme() {
            StudioTheme.Apply(theme, !StudioTheme.IsDark);
            btnTheme.Content = StudioTheme.IsDark ? "Chiaro" : "Scuro";
            SelectPage(currentPage);
            UpdateHardwareLeds();
            RefreshAllCharts();
        }

        void UpdateHardwareLeds() {
            ledMeter.Background = !setup.Hardware ? StudioTheme.Accent : (setup.PatternOnly ? StudioTheme.TextMuted : StudioTheme.Good);
            ledSource.Background = !setup.Hardware ? StudioTheme.Accent : StudioTheme.Good;
            bool paired = tvClient != null && tvClient.IsPaired;
            bool unlocked = paired && tvClient.WriteUnlocked;
            ledDisplay.Background = !paired ? StudioTheme.TextMuted : (unlocked ? StudioTheme.Warn : StudioTheme.Good);

            bool hasBkp = !string.IsNullOrEmpty(lastTvBackupPath) && File.Exists(lastTvBackupPath);
            drawer.BtnTvRead.IsEnabled = paired && running == null;
            drawer.BtnTvFullGrids.IsEnabled = paired && running == null;
            drawer.BtnTvBackup.IsEnabled = paired && running == null;
            drawer.BtnTvUnlock.IsEnabled = paired && running == null;
            drawer.BtnTvTestWrite.IsEnabled = unlocked && running == null;
            drawer.BtnTvRestore.IsEnabled = unlocked && hasBkp && running == null;
            drawer.BtnTvUnlock.Content = unlocked ? "Blocca Scrittura" : "Sblocca Scrittura";

            bool canRealAuto = setup.Hardware && !setup.PatternOnly && unlocked;
            chkAutoRealTv.IsEnabled = canRealAuto;
            if (!canRealAuto) chkAutoRealTv.IsChecked = false;
            if (chkAdioWb2 != null) {
                chkAdioWb2.IsEnabled = !setup.Hdr;
                if (chkJoint != null) chkJoint.IsEnabled = !setup.Hdr;
                if (chkNitGoal != null) {
                    chkNitGoal.IsEnabled = !setup.Hdr && setup.RelativeSdr;
                    if (!chkNitGoal.IsEnabled) chkNitGoal.IsChecked = false;
                }
                if (setup.Hdr) chkAdioWb2.IsChecked = false;
            }
            if (chkMeasurePostBlack != null) {
                chkMeasurePostBlack.IsEnabled = !setup.Hdr && setup.RelativeSdr;
                if (setup.Hdr || !setup.RelativeSdr) chkMeasurePostBlack.IsChecked = false;
            }

            if (modePill != null && txtModePill != null) {
                if (!setup.Hardware) {
                    txtModePill.Text = "SIMULATORE OFFLINE";
                    txtModePill.Foreground = StudioTheme.Accent;
                    modePill.BorderBrush = StudioTheme.Accent;
                    modePill.Background = StudioTheme.AccentSubtle;
                } else if (unlocked) {
                    txtModePill.Text = "TV REALE · SCRITTURA ATTIVA";
                    txtModePill.Foreground = StudioTheme.Warn;
                    modePill.BorderBrush = StudioTheme.Warn;
                    modePill.Background = StudioTheme.BgInput;
                } else if (setup.PatternOnly) {
                    txtModePill.Text = "SOLO PATTERN HDMI";
                    txtModePill.Foreground = StudioTheme.TextSecondary;
                    modePill.BorderBrush = StudioTheme.BorderStrong;
                    modePill.Background = StudioTheme.BgInput;
                } else {
                    txtModePill.Text = "HARDWARE REALE · LETTURA";
                    txtModePill.Foreground = StudioTheme.Good;
                    modePill.BorderBrush = StudioTheme.Good;
                    modePill.Background = StudioTheme.BgInput;
                }
            }
        }

        SignalAuditResult RunSignalAudit(bool logResult) {
            try {
                var res = SignalAudit.Inspect(setup.Panel, setup.Hdr);
                lastSignalAudit = res;
                drawer.ShowSignalAudit(res);
                if (txtSignalSummary != null) {
                    string badge = res.AllOk ? "✓ OK · " : (res.HasFail ? "✕ AVVISO CRITICO · " : "⚠ ATTENZIONE · ");
                    txtSignalSummary.Text = badge + res.SummaryLine;
                    txtSignalSummary.Foreground = res.AllOk ? StudioTheme.Good : (res.HasFail ? StudioTheme.Bad : StudioTheme.Warn);
                }
                if (logResult) AddLog("Signal Integrity · " + res.SummaryLine);
                return res;
            } catch (Exception ex) {
                if (logResult) AddLog("Signal Integrity errore: " + ex.Message);
                return null;
            }
        }

        async void RunVisualPatternAsync(bool isChroma444) {
            if (running != null) return;
            var cfg = setup.Clone();
            cfg.Hardware = true;
            cfg.PatternOnly = true;
            string title = isChroma444 ? "Test Chroma RGB 4:4:4 (1px)" : "Test Clipping Nero/Bianco (0–255)";
            if (MessageBox.Show(this,
                title + " su " + (string.IsNullOrEmpty(cfg.Panel) ? "Display selezionato" : cfg.Panel) +
                " (" + (cfg.Hdr ? "HDR10 10-bit" : "SDR 8-bit") + ").\n\nPremi ESC oppure fai click sullo schermo per chiudere il pattern.",
                title, MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;

            running = new CancellationTokenSource();
            var ct = running.Token;
            SetBusy(true, title + " · premi ESC o click per chiudere");
            try {
                await Task.Run(() => {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    OpenSurface(cfg, running);
                    Dispatcher.Invoke(() => {
                        if (isChroma444) surface.PaintChroma444Test();
                        else surface.PaintClippingTest();
                    });
                    while (!ct.IsCancellationRequested) {
                        if (ct.WaitHandle.WaitOne(120)) break;
                    }
                });
            } catch (Exception ex) {
                CloseSurface();
                if (!ct.IsCancellationRequested) MessageBox.Show(this, ex.GetBaseException().Message, title);
            } finally {
                CloseSurface();
                running.Dispose(); running = null;
                SetBusy(false, title + " chiuso.");
            }
        }

        void SelectPatch(Patch p) {
            activePatch = p;
            txtLivePatch.Text = "Patch: " + p.Name;
            UpdatePatchSwatch(p);
            if (!continuousActive && running == null) RunSinglePatchAsync(p);
        }

        void UpdatePatchSwatch(Patch p) {
            double maxC = setup.Hdr ? 1023.0 : 255.0;
            byte r = (byte)Science.Clamp(p.Codes.X / maxC * 255.0, 0, 255);
            byte g = (byte)Science.Clamp(p.Codes.Y / maxC * 255.0, 0, 255);
            byte b = (byte)Science.Clamp(p.Codes.Z / maxC * 255.0, 0, 255);
            patchSwatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        void RunActivePageSeries() {
            switch (currentPage) {
                case 1: RunSeriesAsync(11, "Prima"); break;
                case 2: RunSeriesAsync(5, "Clipping"); break;
                case 3: RunSeriesAsync(6, "FALD"); break;
                case 4:
                case 5: RunSeriesAsync(1, "Grayscale"); break;
                case 6: RunSeriesAsync(setup.CmsStimulus75 ? 12 : 3, "CMS"); break;
                case 7: RunStagedCalAsync(false); break;
                case 8: RunSeriesAsync(4, "ColorChecker"); break;
                case 9: RunSeriesAsync(11, "Dopo"); break;
                default: RunSeriesAsync(11, "Misura"); break;
            }
        }

        void RefreshDisplays() {
            drawer.CbDisplay.Items.Clear();
            var list = DisplayInfo.Enumerate();
            int sel = 0;
            for (int i = 0; i < list.Count; i++) {
                drawer.CbDisplay.Items.Add(new ComboBoxItem { Content = list[i].Label, Tag = list[i].DeviceName });
                if (!list[i].Primary) sel = i;
            }
            if (drawer.CbDisplay.Items.Count > 0) drawer.CbDisplay.SelectedIndex = sel;
        }

        void UpdateSpectralStatus() {
            if (drawer.TxtCcssStatus == null) return;
            if (string.IsNullOrEmpty(setup.Correction)) {
                drawer.TxtCcssStatus.Text = "Nessuna correzione (matrice interna sonda)";
                drawer.TxtCcssStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            } else {
                drawer.TxtCcssStatus.Text = "✓ Attiva: " + Spectrum.DescribeCcss(setup.Correction);
                drawer.TxtCcssStatus.Foreground = StudioTheme.Good;
            }
        }

        void RefreshCcssList(string preferPath = null) {
            string target = preferPath != null ? preferPath : LocalPrefs.Load().CorrectionPath;
            bool explicitNone = LocalPrefs.IsExplicitNoneCorrection(target);
            var prevHandler = drawer.OnSelectSpectral;
            drawer.OnSelectSpectral = null;
            try {
                drawer.CbCcss.Items.Clear();
                drawer.CbCcss.Items.Add(new ComboBoxItem { Content = "Nessuna correzione (matrice interna)", Tag = "" });
                var discovered = Spectrum.DiscoverCcssFiles();
                foreach (string f in discovered) {
                    bool isCsv = string.Equals(Path.GetExtension(f), ".csv", StringComparison.OrdinalIgnoreCase);
                    string label = Path.GetFileNameWithoutExtension(f) + (isCsv ? "  [CSV → auto CCSS]" : "  [.ccss]");
                    drawer.CbCcss.Items.Add(new ComboBoxItem { Content = label, Tag = f, ToolTip = f });
                }
                int sel = LocalPrefs.ResolveInitialCorrectionIndex(target, discovered, preferPath == null);
                if (sel == 0 && !explicitNone && !string.IsNullOrEmpty(target) && File.Exists(target)) {
                    drawer.CbCcss.Items.Add(new ComboBoxItem { Content = Path.GetFileNameWithoutExtension(target) + "  [.ccss]", Tag = target, ToolTip = target });
                    sel = drawer.CbCcss.Items.Count - 1;
                }
                drawer.CbCcss.SelectedIndex = sel;
                var selItem = drawer.CbCcss.SelectedItem as ComboBoxItem;
                string selPath = selItem != null && selItem.Tag is string ? (string)selItem.Tag : "";
                if (!string.IsNullOrEmpty(selPath)) {
                    try {
                        setup.Correction = Spectrum.EnsureCcss(selPath);
                        setup.CorrectionIdentity = "";
                        if (selItem != null) selItem.Tag = setup.Correction;
                    } catch { setup.Correction = ""; setup.CorrectionIdentity = ""; }
                } else {
                    setup.Correction = "";
                    setup.CorrectionIdentity = "";
                }
                UpdateSpectralStatus();
            } finally {
                drawer.OnSelectSpectral = prevHandler;
            }
        }

        void RefreshOemStatus() {
            var oem = Argyll.CheckOemData();
            drawer.TxtOem.Text = (oem.Found ? "✓ " : "⚠ ") + oem.Note;
            drawer.TxtOem.Foreground = oem.Found ? StudioTheme.Good : StudioTheme.Warn;
        }

        void ActivateSpectralProfile(string path, bool persist) {
            try {
                if (string.IsNullOrWhiteSpace(path)) {
                    setup.Correction = "";
                    setup.CorrectionIdentity = "";
                    CheckConditions();
                    if (persist) LocalPrefs.SaveCorrection("");
                    UpdateSpectralStatus();
                    AddLog("Correzione spettrale disattivata (matrice interna sonda).");
                    return;
                }
                bool wasCsv = string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase);
                string activeCcss = Spectrum.EnsureCcss(path);
                setup.Correction = activeCcss;
                setup.CorrectionIdentity = "";
                CheckConditions();
                if (persist) LocalPrefs.SaveCorrection(activeCcss);
                UpdateSpectralStatus();
                if (wasCsv) {
                    RefreshCcssList(activeCcss);
                    AddLog("CSV spettrale convertito e attivato automaticamente: " + Path.GetFileName(activeCcss));
                } else {
                    AddLog("Correzione spettrale attiva: " + Path.GetFileName(activeCcss));
                }
            } catch (Exception ex) {
                MessageBox.Show(this, ex.Message, "Profilo Spettrale");
                RefreshCcssList(setup.Correction);
            }
        }

        void BrowseSpectralFile() {
            string initDir = Directory.Exists(Path.Combine(Local.Root, "spectral-csv"))
                ? Path.Combine(Local.Root, "spectral-csv") : Local.Root;
            var dlg = new OpenFileDialog {
                Filter = "Profili spettrali (*.ccss;*.csv)|*.ccss;*.csv|ArgyllCMS CCSS (*.ccss)|*.ccss|CSV 401 bande (*.csv)|*.csv|Tutti (*.*)|*.*",
                Title = "Seleziona profilo spettrale (.ccss o .csv 401 bande)",
                InitialDirectory = initDir
            };
            if (dlg.ShowDialog(this) != true) return;
            ActivateSpectralProfile(dlg.FileName, true);
            RefreshCcssList(setup.Correction);
        }

        void ResetSimulator() {
            ClearPair(); setup.ClearSdrAnchor(); drawer.UpdateAnchorLabel(); RebuildActivePatch();
            sim = new VirtualTv(setup);
            preReadings.Clear(); postReadings.Clear(); liveReadings.Clear(); ccReadings.Clear();
            allRows.Clear(); greyRows.Clear(); colorRows.Clear();
            RefreshAllCharts();
            AddLog("Simulatore ripristinato allo stato iniziale.");
        }

        // ── Argyll Meter Probe ──
        CancellationToken BeginOperation(string status) {
            running = new CancellationTokenSource();
            SetBusy(true, status);
            return running.Token;
        }

        void EndOperation() {
            bool cancelled = running.IsCancellationRequested;
            running.Dispose();
            running = null;
            SetBusy(false, cancelled ? "Operazione interrotta." : "Pronto");
        }

        async void DispatchDdc(Action<CancellationToken> command, string description) {
            if (running != null && (!continuousActive || running.IsCancellationRequested)) return;
            // Keep the explicit Pre reference, invalidate the reusable live anchor even on lost ACK.
            setup.ClearSdrAnchor();
            drawer.UpdateAnchorLabel();
            if (!continuousActive) RebuildActivePatch();
            if (continuousActive) {
                if (ddc.TryQueue(ct => { command(ct); AddLog("DDC · " + description); })) {
                    drawer.SetSessionLocked(true);
                    txtLiveAdvice.Text = "DDC in attesa della fine della lettura…";
                }
                return;
            }
            var token = BeginOperation("DDC · " + description);
            try {
                await Task.Run(() => command(token), token);
                AddLog("DDC · " + description);
            } catch (Exception ex) {
                if (!token.IsCancellationRequested) MessageBox.Show(this, ex.Message, "DDC");
            } finally { EndOperation(); }
        }

        async void ProbeMetersAsync() {
            if (running != null) return;
            var ct = BeginOperation("Ricerca sonde ArgyllCMS…");
            try {
                var devices = await Task.Run(() => Argyll.ProbeDevices(ct));
                drawer.CbMeter.Items.Clear();
                drawer.CbMeter.Items.Add(new ComboBoxItem { Content = "Auto (prima sonda)", Tag = 0 });
                foreach (var d in devices) drawer.CbMeter.Items.Add(new ComboBoxItem { Content = "Porta " + d.Port + " · " + d.Name, Tag = d.Port });
                drawer.CbMeter.SelectedIndex = devices.Count > 0 ? 1 : 0;
                setup.MeterPort = 0;
                if (devices.Count > 0) {
                    setup.MeterPort = devices[0].Port;
                    setup.HdrDiffuseWhite = devices[0].IsSpyder5 ? 100.0 : 203.0;
                    drawer.SyncFromSetup();
                }
                CheckConditions();
                RefreshOemStatus();
                AddLog("Sonde Argyll rilevate: " + devices.Count + (devices.Count > 0 ? " · HDR diffuso = " + setup.HdrDiffuseWhite + " nit" : ""));
            } catch (OperationCanceledException) { }
            catch (Exception ex) { if (ct.IsCancellationRequested) return; MessageBox.Show(this, ex.GetBaseException().Message, "Meter"); }
            finally { EndOperation(); }
        }

        // ── Samsung Q90T Direct TLS + Full 20pt/CMS Grids + Verified Backup ──
        async void TvVerifyAsync() {
            if (running != null) return;
            string ip = drawer.TbTvIp.Text.Trim();
            var ct = BeginOperation("Verifica Samsung " + ip + "…");
            try {
                var client = new SamsungClient(ip);
                LocalPrefs.SaveTvIp(ip);
                var res = await Task.Run(() => client.Verify(ct));
                drawer.TxtTvStatus.Text = Convert.ToString(res["message"]);
                AddLog("Verifica Samsung " + ip + ": " + res["model"]);
            } catch (OperationCanceledException) { }
            catch (Exception ex) { if (ct.IsCancellationRequested) return; drawer.TxtTvStatus.Text = SamsungClient.ConnectionError(ex); }
            finally { EndOperation(); }
        }

        async void TvPairAndReadAsync() {
            if (running != null) return;
            string ip = drawer.TbTvIp.Text.Trim();
            var ct = BeginOperation("Associazione Samsung " + ip + " · conferma sul TV…");
            try {
                var client = new SamsungClient(ip);
                LocalPrefs.SaveTvIp(ip);
                // Direct TLS pairing with persistent certificate pin (TOFU only on first pairing; explicit rotation dialog on mismatch)
                Func<string, bool> confirmFirstPin = hash => (bool)Dispatcher.Invoke(new Func<bool>(() =>
                    MessageBox.Show(this,
                        "Prima associazione TV · verificare l'impronta SHA-256 del certificato TLS:\n\n" + hash +
                        "\n\nSalvare il pin locale e autorizzare l'associazione? (Poi accetta il popup sul TV)",
                        "Samsung IP Remote (1516)", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes));
                TlsCertificateMismatchException certMismatch = null;
                try {
                    await Task.Run(() => client.Pair(confirmFirstPin, ct));
                } catch (TlsCertificateMismatchException mm) {
                    certMismatch = mm;
                }
                if (certMismatch != null) {
                    bool approveRotation = MessageBox.Show(this,
                        "ATTENZIONE · Il certificato TLS del TV " + certMismatch.Host + " è DIVERSO da quello registrato!\n\n" +
                        "Impronta salvata in precedenza:\n" + certMismatch.ExpectedFingerprint + "\n\n" +
                        "Nuova impronta ricevuta dal TV:\n" + certMismatch.ObservedFingerprint + "\n\n" +
                        "Possibile reset/aggiornamento firmware del TV oppure intercettazione di rete (MITM).\n" +
                        "Sovrascrivere il pin registrato e procedere con la riassociazione esplicita SOLO se si è certi dell'identità del TV?",
                        "Rotazione certificato TLS Samsung (1516)", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
                    if (!approveRotation) throw certMismatch;
                    client.RotatePinnedCertificate(certMismatch.ExpectedFingerprint, certMismatch.ObservedFingerprint);
                    AddLog("Rotazione certificato TLS confermata esplicitamente per " + certMismatch.Host + " (nuovo pin " + certMismatch.ObservedFingerprint.Substring(0, 12) + "…).");
                    await Task.Run(() => client.Pair(confirmFirstPin, ct));
                }
                ct.ThrowIfCancellationRequested();
                var snap = await Task.Run(() => client.CaptureStructured(false, ct, m => Dispatcher.BeginInvoke(new Action(() => txtLiveAdvice.Text = "TV · " + m))));
                ct.ThrowIfCancellationRequested();
                tvClient = client;
                lastTvBackupPath = null;
                SaveTvExtract(snap, "base");
                ApplyTvSnapshot(snap);
                AddLog("Samsung Q90T associato (" + snap.Context + " · " + snap.Values.Count + " parametri).");
            } catch (OperationCanceledException) { }
            catch (Exception ex) { if (ct.IsCancellationRequested) return;
                string err = SamsungClient.ConnectionError(ex);
                drawer.TxtTvStatus.Text = err;
                AddLog("Errore Samsung: " + err);
            } finally { EndOperation(); }
        }

        async void TvReadAsync() {
            if (running != null || tvClient == null || !tvClient.IsPaired) return;
            var ct = BeginOperation("Rilettura Samsung Q90T…");
            try {
                var snap = await Task.Run(() => tvClient.CaptureStructured(false, ct, null));
                SaveTvExtract(snap, "base");
                ApplyTvSnapshot(snap);
                AddLog("Lettura base Q90T aggiornata.");
            } catch (OperationCanceledException) { }
            catch (Exception ex) { if (ct.IsCancellationRequested) return; MessageBox.Show(this, SamsungClient.ConnectionError(ex), "Samsung"); }
            finally { EndOperation(); }
        }

        async void TvReadFullGridsAsync() {
            if (running != null || tvClient == null || !tvClient.IsPaired) return;
            running = new CancellationTokenSource();
            var ct = running.Token;
            SelectPage(0);
            SetBusy(true, "Lettura completa 20 punti WB & 6 assi CMS…");
            pbQ90.IsIndeterminate = true;
            try {
                var snap = await Task.Run(() => tvClient.CaptureFullWithGrids(false, ct, m => Dispatcher.BeginInvoke(new Action(() => {
                    txtQ90Progress.Text = m;
                    txtLiveAdvice.Text = m;
                }))));
                SaveTvExtract(snap, "completo-20pt");
                ApplyTvSnapshot(snap);
                AddLog(string.Format("Griglia completa letta: {0} nodi WB 20pt ({1} valori), {2} assi CMS{3}.",
                    snap.Wb20Grid.Count, snap.Wb20Grid.Count * 3, snap.CmsGrid.Count,
                    tvClient.WriteUnlocked ? "" : " (TV rimasto in Sola Lettura)"));
                txtQ90Progress.Text = "Lettura completa riuscita · selettori e toggle originali ripristinati" +
                    (tvClient.WriteUnlocked ? "." : " · TV in Sola Lettura.");
            } catch (Exception ex) {
                if (!ct.IsCancellationRequested) MessageBox.Show(this, ex.GetBaseException().Message, "Lettura Griglia 20pt");
            } finally {
                pbQ90.IsIndeterminate = false;
                pbQ90.Value = 100;
                running.Dispose(); running = null;
                SetBusy(false);
            }
        }

        async void TvBackupAsync() {
            if (running != null || tvClient == null || !tvClient.IsPaired) return;
            running = new CancellationTokenSource();
            var ct = running.Token;
            SelectPage(0);
            SetBusy(true, "Creazione Backup Completo Verificato (SHA-256)…");
            pbQ90.IsIndeterminate = true;
            try {
                string path = "";
                var b = await Task.Run(() => {
                    string liveCtx = tvClient.ReadActiveContext(ct);
                    string[] p = (liveCtx ?? "").Split('|');
                    string inp = p.Length >= 1 ? p[0] : "UnknownInput";
                    string mod = p.Length >= 2 ? p[1] : "UnknownMode";
                    string gm = p.Length >= 3 ? p[2] : "";
                    string sig = SamsungClient.ClassifySignalMode(gm);
                    string ctxDir = SamsungClient.BuildContextBackupFolder(sig, inp, mod);
                    path = Path.Combine(ctxDir, "tv-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
                    var saved = tvClient.SaveBackup(path, ct, m => Dispatcher.BeginInvoke(new Action(() => txtQ90Progress.Text = m)));
                    if (saved.IsComplete) {
                        try { tvClient.PersistVerifiedBackup(saved, Path.Combine(ctxDir, "latest.json")); }
                        catch (Exception ex) { AddLog("Ultimo backup non aggiornato · " + ex.Message); }
                    }
                    return saved;
                });
                if (b.IsComplete) lastTvBackupPath = path;
                if (tvClient.LastSnapshot != null) ApplyTvSnapshot(tvClient.LastSnapshot);
                int unrCnt = b.Unreadable != null ? b.Unreadable.Count : 0;
                int nrCnt = b.NonRestorable != null ? b.NonRestorable.Count : 0;
                string summary = string.Format(
                    "Backup v{0} ({1} · {2}) verificato: {3} parametri + {4} WB 20pt ({5} val.) + {6} CMS · Non leggibili: {7} · Sola lettura: {8} · SHA-256 {9}…",
                    b.SchemaVersion, b.SignalMode ?? "?", b.Context ?? "?",
                    b.Values.Count, b.Wb20Grid.Count, b.Wb20Grid.Count * 3, b.CmsGrid.Count,
                    unrCnt, nrCnt, b.Digest.Substring(0, 12));
                if (!b.IsComplete) summary = "PARZIALE · " + summary;
                AddLog(summary + " → " + path);
                if (unrCnt > 0) AddLog("Non leggibili: " + string.Join(", ", b.Unreadable.Keys.OrderBy(k => k)));
                if (nrCnt > 0) AddLog("Non ripristinabili (sola lettura): " + string.Join(", ", b.NonRestorable.Keys.OrderBy(k => k)));
                txtQ90Progress.Text = summary;
                string extraMsg = "";
                if (!b.IsComplete) extraMsg += "\n\nBackup parziale. Controlli assenti o non validi: " +
                    string.Join(", ", SamsungClient.ComputeMissingExpectedControls(b));
                if (unrCnt > 0) extraMsg += "\n\nNon leggibili (" + unrCnt + "): " + string.Join(", ", b.Unreadable.Keys.OrderBy(k => k));
                if (nrCnt > 0) extraMsg += "\nSola lettura / non ripristinabili (" + nrCnt + "): " + string.Join(", ", b.NonRestorable.Keys.OrderBy(k => k));
                MessageBox.Show(this, summary + extraMsg + "\n\nFile: " + path, b.IsComplete ? "Backup completo verificato" : "Backup parziale", MessageBoxButton.OK, b.IsComplete ? MessageBoxImage.Information : MessageBoxImage.Warning);
            } catch (Exception ex) {
                if (!ct.IsCancellationRequested) MessageBox.Show(this, ex.GetBaseException().Message, "Backup TV");
            } finally {
                pbQ90.IsIndeterminate = false;
                pbQ90.Value = 100;
                running.Dispose(); running = null;
                SetBusy(false);
            }
        }

        void TvToggleUnlock() {
            if (running != null || tvClient == null || !tvClient.IsPaired) return;
            if (!tvClient.WriteUnlocked) {
                if (MessageBox.Show(this,
                    "Sbloccare la scrittura dei parametri immagine sul Samsung Q90T per questa sessione?\n\n" +
                    "• Consigliato fare prima 'Backup Completo (SHA-256)' (funziona già in Sola Lettura) e dopo lo sblocco 'Test ±1 Backlight'.\n" +
                    "• Ogni scrittura verifica contesto e rilettura immediata.",
                    "Sblocco Scrittura Samsung TV", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                tvClient.SetWriteUnlocked(true);
                AddLog("Scrittura Samsung TV sbloccata per la sessione.");
            } else {
                tvClient.SetWriteUnlocked(false);
                AddLog("Scrittura Samsung TV bloccata (sola lettura).");
            }
            drawer.TxtTvSafety.Text = tvClient.WriteUnlocked ? "SCRITTURA SBLOCCATA · contesto e readback verificati." : "Sola lettura · nessuna modifica ai parametri immagine (il Backup Completo naviga e ripristina i soli selettori WB20/CMS).";
            UpdateHardwareLeds();
            if (drawer.ActiveTab == DrawerTab.Ddc) drawer.RebuildDdcControls();
        }

        async void TvTestWriteAsync() {
            if (running != null || tvClient == null) return;
            var ct = BeginOperation("Test reversibile backlight (±1 → rilettura → ripristino)…");
            try {
                var res = await Task.Run(() => tvClient.TestReversibleWrite(ct, AddLog));
                AddLog(Convert.ToString(res["message"]));
                MessageBox.Show(this, Convert.ToString(res["message"]), "Test Scrittura OK", MessageBoxButton.OK, MessageBoxImage.Information);
            } catch (OperationCanceledException) { }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Test Scrittura"); }
            finally { EndOperation(); }
        }

        void TvRestoreLastAsync() {
            if (string.IsNullOrEmpty(lastTvBackupPath) || !File.Exists(lastTvBackupPath)) { TvRestoreFromFileAsync(); return; }
            ExecuteRestoreAsync(lastTvBackupPath);
        }

        void TvRestoreFromFileAsync() {
            string bkpRoot = Local.PathOf(@"sessioni\tv-backups");
            var dlg = new OpenFileDialog {
                InitialDirectory = Directory.Exists(bkpRoot) ? bkpRoot : Local.Folder("sessioni"),
                Filter = "Backup TV JSON (*.json)|*.json",
                Title = "Seleziona file backup TV JSON da ripristinare"
            };
            if (dlg.ShowDialog(this) == true) ExecuteRestoreAsync(dlg.FileName);
        }

        async void ExecuteRestoreAsync(string path) {
            if (running != null || tvClient == null || !tvClient.IsPaired) {
                MessageBox.Show(this, "Associare prima il Samsung Q90T e sbloccare la scrittura.", "Ripristino");
                return;
            }
            if (!tvClient.WriteUnlocked) {
                MessageBox.Show(this, "Sbloccare prima la modalità Scrittura dal pannello Display.", "Ripristino");
                return;
            }
            if (MessageBox.Show(this, "Ripristinare integralmente tutti i parametri immagine, WB 2pt, WB 20pt e CMS da:\n" + path + "?",
                "Conferma Ripristino TV", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            running = new CancellationTokenSource();
            var ct = running.Token;
            SetBusy(true, "Ripristino integrale backup Q90T…");
            pbQ90.IsIndeterminate = true;
            try {
                int count = await Task.Run(() => tvClient.RestoreBackup(path, ct, AddLog, m => Dispatcher.BeginInvoke(new Action(() => txtQ90Progress.Text = m))));
                var cert = tvClient.LastRestoreVerification;
                // Verification has already traversed the grids. Refresh only read-only controls.
                var snap = await Task.Run(() => tvClient.CaptureStructured(true, ct, null));
                setup.ClearSdrAnchor(); ClearPair(); RebuildActivePatch(); drawer.UpdateAnchorLabel();
                ApplyTvSnapshot(snap);
                bool isFull = cert != null && cert.FullCertified;
                string certMsg = cert != null ? ("\n" + cert.Summary) : "";
                if (cert != null && cert.MissingFromBackup != null && cert.MissingFromBackup.Count > 0) {
                    certMsg += "\n\nAssenti nel backup (" + cert.MissingFromBackup.Count + "): " + string.Join(", ", cert.MissingFromBackup);
                }
                AddLog("Ripristino completato (" + count + " controlli riscritti)." + (cert != null ? " " + cert.Summary : ""));
                MessageBox.Show(this,
                    "Ripristino completato: " + count + " valori riportati allo stato originale." + certMsg,
                    isFull ? "Ripristino Integrale Certificato" : "Ripristino Parziale Certificato",
                    MessageBoxButton.OK,
                    isFull ? MessageBoxImage.Information : MessageBoxImage.Warning);
            } catch (Exception ex) {
                MessageBox.Show(this, ex.GetBaseException().Message, "Ripristino Fallito");
            } finally {
                pbQ90.IsIndeterminate = false; pbQ90.Value = 100;
                running.Dispose(); running = null;
                SetBusy(false);
            }
        }

        void SaveTvExtract(SamsungSnapshot snap, string tag) {
            Local.Folder("letture");
            string file = @"letture\" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + tag + ".txt";
            Local.Verified(Local.PathOf(file), "Contesto · " + setup.Context + "\r\n" + snap.ReportText.Replace("\r", "").Replace("\n", "\r\n"));
        }

        void ApplyTvSnapshot(SamsungSnapshot snap) {
            if (!string.IsNullOrEmpty(snap.InputSource)) setup.Input = snap.InputSource;
            if (!string.IsNullOrEmpty(snap.PictureMode)) setup.Mode = snap.PictureMode;
            CheckConditions();
            drawer.TbInput.Text = setup.Input;
            drawer.TbMode.Text = setup.Mode;
            string hdr = string.Format("✓ {0} ({1}) · {2} · {3} · {4} · {5} param. (non legg.: {6}) · WB20: {7}/20 · CMS: {8}/6",
                !string.IsNullOrEmpty(snap.Device != null ? snap.Device.DeviceModel : "") ? snap.Device.DeviceModel : "Q90T",
                tvClient.Ip, snap.SignalMode ?? "?", snap.InputSource ?? "?", snap.PictureMode ?? "?",
                snap.Values.Count, snap.Missing.Count, snap.Wb20Grid.Count, snap.CmsGrid.Count);
            drawer.TxtTvStatus.Text = hdr;
            drawer.TxtTvStatus.Foreground = StudioTheme.Good;
            txtQ90Status.Text = hdr;

            // Populate tables on Page 0
            wb20Rows.Clear();
            foreach (var kv in snap.Wb20Grid.OrderBy(x => int.Parse(x.Key.TrimEnd('%'), CultureInfo.InvariantCulture))) {
                wb20Rows.Add(new GridTripleRow { Slot = kv.Key, R = kv.Value[0].ToString(), G = kv.Value[1].ToString(), B = kv.Value[2].ToString() });
            }
            if (wb20Rows.Count == 0 && snap.Values.ContainsKey("WB20P.Interval")) {
                string iv, r, g, b;
                snap.Values.TryGetValue("WB20P.Interval", out iv);
                snap.Values.TryGetValue("WB20P.Red", out r); snap.Values.TryGetValue("WB20P.Green", out g); snap.Values.TryGetValue("WB20P.Blue", out b);
                wb20Rows.Add(new GridTripleRow { Slot = iv + " (attivo)", R = r ?? "—", G = g ?? "—", B = b ?? "—" });
            }

            cmsGridRows.Clear();
            foreach (var kv in snap.CmsGrid) {
                cmsGridRows.Add(new GridTripleRow { Slot = kv.Key, R = kv.Value[0].ToString(), G = kv.Value[1].ToString(), B = kv.Value[2].ToString() });
            }

            baseTvRows.Clear();
            foreach (var kv in snap.Values.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)) {
                baseTvRows.Add(new KeyValRow { Campo = kv.Key, Valore = kv.Value });
            }

            drawer.SpTvAudit.Children.Clear();
            foreach (var a in snap.Audit) {
                var tb = new TextBlock {
                    Text = (a.Severity == "warn" ? "⚠ " : a.Severity == "ok" ? "✓ " : "· ") + a.Field + "=" + a.Value + ": " + a.Message,
                    TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 2, 0, 3),
                    Foreground = a.Severity == "warn" ? StudioTheme.Warn : a.Severity == "ok" ? StudioTheme.Good : StudioTheme.TextMuted
                };
                drawer.SpTvAudit.Children.Add(tb);
            }
            UpdateHardwareLeds();
        }

        void CheckPendingGpuLutRecovery() {
            var pending = GpuLutGuard.LoadPendingRecovery();
            if (pending == null) return;
            var res = MessageBox.Show(this,
                "È stato rilevato un backup LUT GPU non chiuso da una sessione precedente (" + pending.DisplayName + ", " + pending.TimestampUtc + ").\n\n" +
                "Vuoi ripristinare subito la LUT GPU originale salvata prima della chiusura anomala?\n" +
                "• Sì = Ripristina LUT originale ora\n" +
                "• No = Elimina il file di ripristino e mantieni lo stato attuale",
                "Ripristino LUT GPU dopo chiusura anomala", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes);
            if (res == MessageBoxResult.Yes) {
                string msg;
                GpuLutGuard.RestorePendingRecovery(out msg);
                AddLog(msg);
                RunSignalAudit(false);
                MessageBox.Show(this, msg, "Ripristino LUT GPU", MessageBoxButton.OK, MessageBoxImage.Information);
            } else {
                GpuLutGuard.DiscardPendingRecovery();
                AddLog("File di ripristino LUT GPU eliminato su richiesta utente.");
            }
        }

        GpuLutGuard TryCreateLutGuard(Setup cfg) {
            if (!cfg.Hardware || cfg.Hdr || cfg.PatternOnly) return null;
            return new GpuLutGuard(cfg.Panel, cfg.Hdr, AddLog, null, cfg.TempLinearLutSdr);
        }

        static void VerifyLutOrThrow(GpuLutGuard guard, string stageContext) {
            if (guard == null) return;
            string err = guard.VerifyStillLinear(stageContext);
            if (!string.IsNullOrEmpty(err)) throw new InvalidOperationException(err);
        }

        T ShowSafeDialog<T>(Func<T> show) {
            return (T)Dispatcher.Invoke(new Func<T>(() => {
                bool hadSurface = surface != null;
                if (hadSurface) surface.SuspendForDialog();
                try {
                    Activate();
                    return show();
                } finally {
                    if (hadSurface && surface != null && running != null && !running.IsCancellationRequested) {
                        surface.ResumeAfterDialog();
                    }
                }
            }));
        }

        // ── Measurements, Continuous Read & Staged Calibration ──
        async void MeasureSdrAnchorAsync() {
            if (running != null) return;
            if (setup.Hdr) {
                MessageBox.Show(this, "In HDR10 (ST.2084 PQ) la luminanza è sempre in modalità assoluta (Absolute Y).", "Ancoraggio SDR");
                return;
            }
            bool anchorSuccess = false;
            if (setup.PatternOnly) { MessageBox.Show(this, "Selezionare una sonda per misurare W/B."); return; }
            if (!setup.RelativeSdr) { MessageBox.Show(this, "Attiva Relative Y per misurare il riferimento SDR."); return; }
            var cfg = setup.Clone();
            if (!ConfirmHardware(cfg)) return;
            running = new CancellationTokenSource();
            var ct = running.Token;
            SetBusy(true, cfg.OverrideSdrBlack ? "Misura bianco 100% · nero manuale…" : "Misura bianco 100% e nero 0% (Relative Y)…");
            IMeter meter = null; bool owns = false; GpuLutGuard lutGuard = null;
            try {
                await Task.Run(() => {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    meter = AcquireMeter(cfg, ct, out owns);
                    OpenSurface(cfg, running);
                    lutGuard = TryCreateLutGuard(cfg);
                    if (meter != null) {
                        var eng = new Engine {
                            C = cfg,
                            Meter = meter,
                            Stop = ct,
                            Log = AddLog,
                            OnMissingBlack = PromptMissingBlack,
                            BackendLabel = (meter is Argyll) ? ((Argyll)meter).BackendLabel : "VirtualTv",
                            SignalAuditFingerprint = lastSignalAudit != null ? lastSignalAudit.SummaryLine : "",
                            CheckLutIntegrity = stage => lutGuard != null ? lutGuard.VerifyStillLinear(stage) : "",
                            OnReplicaProgress = prog => Dispatcher.BeginInvoke(new Action(() => UpdateReplicaTelemetry(prog)))
                        };
                        if (cfg.Hardware) {
                            eng.Display = p => {
                                Dispatcher.Invoke(() => surface.PaintPatch(p));
                                if (ct.WaitHandle.WaitOne(cfg.Delay)) ct.ThrowIfCancellationRequested();
                            };
                        }
                        eng.AnchorSdr(true);
                    }
                });
                setup.CopySdrAnchor(cfg);
                RebuildActivePatch();
                anchorSuccess = cfg.HasSdrAnchor;
                drawer.UpdateAnchorLabel();
                RefreshAllCharts();
            } catch (Exception ex) {
                CloseSurface();
                if (!ct.IsCancellationRequested) MessageBox.Show(this, ex.GetBaseException().Message, "Misura W/B");
            } finally {
                if (owns && meter != null) try { meter.Dispose(); } catch { }
                if (lutGuard != null) try { lutGuard.Dispose(); } catch { }
                CloseSurface(); running.Dispose(); running = null;
                if (!anchorSuccess) {
                    setup.ClearSdrAnchor();
                    drawer.UpdateAnchorLabel();
                }
                SetBusy(false, anchorSuccess ? "Ancoraggio SDR aggiornato · " + cfg.BlackReferenceLabel : "Ancoraggio SDR non acquisito.");
            }
        }
        void SetBusy(bool isBusy, string status = null) {
            btnStop.IsEnabled = isBusy;
            btnReadCont.IsEnabled = !isBusy || continuousActive;
            for (int i = 0; i < pages.Length; i++)
                pages[i].IsEnabled = !isBusy || (continuousActive && (i == 5 || i == 6));
            if (!isBusy && closeAfterRun) Dispatcher.BeginInvoke(new Action(Close));
            btnReadSingle.IsEnabled = !isBusy;
            btnReadSeries.IsEnabled = !isBusy;
            btnBottomAuto.IsEnabled = !isBusy;
            if (cbWorkflow != null) cbWorkflow.IsEnabled = !isBusy;
            chkCmsStim75.IsEnabled = !isBusy;
            if (drawer != null) drawer.SetSessionLocked(isBusy, continuousActive);
            drawer.BtnTvVerify.IsEnabled = !isBusy;
            drawer.BtnTvPair.IsEnabled = !isBusy;
            UpdateHardwareLeds();
            if (!isBusy && patternExpired) {
                patternExpired = false;
                status = setup.Hdr
                    ? "Watchdog scaduto. Pattern HDR spento per timeout o limite di esposizione (45 s)."
                    : "Watchdog scaduto. Pattern SDR spento per timeout di inattività.";
                if (!closeAfterRun) MessageBox.Show(this, status, "Protezione pattern", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if (status != null) txtLiveAdvice.Text = status;
        }

        void CancelRun() {
            continuousActive = false;
            if (running != null) try { running.Cancel(); } catch { }
            if (surface != null) try { surface.Abort(); } catch { }
        }

        bool ConfirmHardware(Setup cfg) {
            if (!cfg.Hardware) return true;
            var audit = RunSignalAudit(true);
            if (!cfg.PatternOnly && audit != null && audit.HasFail) {
                var fails = audit.Items.Where(i => i.Severity == "fail")
                    .Select(i => "• " + i.Check + ": " + i.Value + "\n  " + i.Detail);
                string msg = "ATTENZIONE — Signal Integrity Check ha rilevato anomalie critiche:\n\n" +
                    string.Join("\n", fails) +
                    "\n\nI risultati di misura/calibrazione potrebbero risultare alterati.\n\n" +
                    "Vuoi PROCEDERE COMUNQUE a tuo rischio (Sì) oppure ANNULLARE per correggere prima Windows/TV (No)?";
                return MessageBox.Show(this, msg, "Signal Integrity Check · Soft Gate",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            string summary = audit != null ? ("\nSegnale rilevato: " + audit.SummaryLine) : "";
            return MessageBox.Show(this,
                "Uscita " + (string.IsNullOrEmpty(cfg.Panel) ? "Display esterno" : cfg.Panel) + " · " + cfg.Context + summary +
                "\nVerificare modalità SDR/HDR Windows e posizione sonda. ESC interrompe.\n\nAvviare i pattern?",
                "Conferma Pattern HDMI", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes;
        }

        BlackFailureAction PromptMissingBlack(string reason) {
            return ShowSafeDialog(() => {
                if (running == null || running.IsCancellationRequested) return BlackFailureAction.Abort;
                var answer = MessageBox.Show(this, "Nessuna misura valida del nero. " + reason +
                    "\n\nSì · Ripeti la misura del nero.\nNo · Prosegui con 0,012 nit come riferimento sostitutivo HCFR." +
                    "\nAnnulla · Interrompi. Puoi scegliere il nero manuale in Targets.",
                    "Nero SDR non acquisito", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (answer == MessageBoxResult.Yes) return BlackFailureAction.Retry;
                return answer == MessageBoxResult.No ? BlackFailureAction.UseReference : BlackFailureAction.Abort;
            });
        }

        InstabilityAction PromptOnInstability(Patch p, Reading r) {
            return ShowSafeDialog(() => {
                string msg = string.Format(CultureInfo.InvariantCulture,
                    "Il patch \"{0}\" è rimasto INSTABILE anche dopo 2 tentativi automatici.\n" +
                    "Deviazione Y: σ = {1:F4} nit · Rumore ΔE = {2:F2}\n\n" +
                    "Possibili cause: Attesa (ms) troppo bassa per il Local Dimming/FALD, luce ambiente o sonda non ben appoggiata.\n\n" +
                    "• Sì = Riprova questo patch ora\n" +
                    "• No = Interrompi la serie (consigliato)\n" +
                    "• Annulla = Salta questo patch (escluso dalle medie) e continua",
                    p.Name, r.Sigma, r.Noise);
                var ans = MessageBox.Show(this, msg, "Letture Instabili Rilevate",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No);
                if (ans == MessageBoxResult.Yes) return InstabilityAction.Retry;
                if (ans == MessageBoxResult.No) return InstabilityAction.Abort;
                return InstabilityAction.Skip;
            });
        }

        InstabilityAction PromptOnAutoCalInstability(Patch p, Reading r) {
            return ShowSafeDialog(() => {
                string msg = string.Format(CultureInfo.InvariantCulture,
                    "Il patch critico di AutoCal \"{0}\" è rimasto INSTABILE dopo i tentativi automatici.\n" +
                    "Deviazione Y: σ = {1:F4} nit · Rumore ΔE = {2:F2}\n\n" +
                    "• Sì = Riprova questo patch ora (mantiene la sessione)\n" +
                    "• No = Interrompi AutoCal e ripristina lo stato TV originale (fail-closed)",
                    p.Name, r.Sigma, r.Noise);
                var ans = MessageBox.Show(this, msg, "Letture Instabili · AutoCal",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes);
                return ans == MessageBoxResult.Yes ? InstabilityAction.Retry : InstabilityAction.Abort;
            });
        }

        IMeter AcquireMeter(Setup cfg, CancellationToken ct, out bool owns) {
            if (!cfg.Hardware) { cfg.Meter = "VirtualTv"; owns = false; return sim; }
            if (cfg.PatternOnly) { cfg.Meter = "Solo Pattern"; owns = false; return null; }
            owns = true;
            return new Argyll(cfg, ct);
        }

        void OpenSurface(Setup cfg, CancellationTokenSource cts) {
            if (!cfg.Hardware) return;
            var scr = DisplayInfo.FindScreen(cfg.Panel);
            cfg.Panel = scr.DeviceName;
            Dispatcher.Invoke(() => {
                cts.Token.ThrowIfCancellationRequested();
                surface = new PatternWindow(cfg, scr, cts);
                surface.OnExpired = () => {
                    patternExpired = true;
                    txtLiveAdvice.Text = "Watchdog scaduto. Pattern spento, operazione interrotta.";
                    AddLog(txtLiveAdvice.Text);
                };
                surface.Open();
                if (cfg.Hdr) {
                    var black = cfg.Clone();
                    black.Constant = false;
                    black.Area = 100;
                    black.Background = 0;
                    surface.PaintPatch(new Patch(black, "Pausa iniziale", V.Grey(black.Code(0))));
                }
            });
            // Every new HDR surface starts with a full black dwell, even after a rapid restart.
            if (cfg.Hdr && cts.Token.WaitHandle.WaitOne(ExposureBudget.BlackDwellMs + 100))
                cts.Token.ThrowIfCancellationRequested();
        }

        void CloseSurface() {
            var s = surface; surface = null;
            if (s != null) Dispatcher.Invoke(() => { try { s.Finish(); } catch { } });
        }

        async void RunSinglePatchAsync(Patch p) {
            if (running != null) return;
            var cfg = setup.Clone(); cfg.Repeat = 1;
            if (!ConfirmHardware(cfg)) return;
            running = new CancellationTokenSource();
            var ct = running.Token;
            SetBusy(true, "Lettura singola · " + p.Name);
            IMeter meter = null; bool owns = false; GpuLutGuard lutGuard = null;
            try {
                await Task.Run(() => {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    meter = AcquireMeter(cfg, ct, out owns);
                    OpenSurface(cfg, running);
                    lutGuard = TryCreateLutGuard(cfg);
                    if (cfg.Hardware && surface != null) {
                        Dispatcher.Invoke(() => surface.PaintPatch(p));
                        if (ct.WaitHandle.WaitOne(cfg.Delay)) ct.ThrowIfCancellationRequested();
                    }
                    if (meter != null) {
                        VerifyLutOrThrow(lutGuard, "prima di Singola (" + p.Name + ")");
                        V xyz = meter.Read(p, ct);
                        VerifyLutOrThrow(lutGuard, "dopo Singola (" + p.Name + ")");
                        var r = new Reading(cfg, p, new[] { xyz }, "Singola");
                        Dispatcher.Invoke(() => UpdateLiveTelemetry(r));
                    }
                });
            } catch (Exception ex) {
                CloseSurface();
                if (!ct.IsCancellationRequested) MessageBox.Show(this, ex.GetBaseException().Message, "Lettura Singola");
            } finally {
                if (owns && meter != null) try { meter.Dispose(); } catch { }
                if (lutGuard != null) try { lutGuard.Dispose(); } catch { }
                CloseSurface(); running.Dispose(); running = null; SetBusy(false);
            }
        }

        async void ToggleContinuous() {
            if (continuousActive) { CancelRun(); return; }
            if (running != null) return;
            var cfg = setup.Clone(); cfg.Repeat = 1;
            if (!ConfirmHardware(cfg)) return;
            running = new CancellationTokenSource();
            var ct = running.Token;
            ddc.Clear();
            continuousActive = true;
            btnReadCont.Content = "■ Ferma Continua";
            btnReadCont.Style = (Style)Resources["DangerButton"];
            SetBusy(true, "Lettura Continua attiva…");
            IMeter meter = null; bool owns = false; GpuLutGuard lutGuard = null;
            try {
                await Task.Run(() => {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    meter = AcquireMeter(cfg, ct, out owns);
                    OpenSurface(cfg, running);
                    lutGuard = TryCreateLutGuard(cfg);
                    Patch last = null;
                    while (!ct.IsCancellationRequested && continuousActive) {
                        // Only the acquisition worker consumes the command, never during a probe read.
                        if (ddc.ApplyBetweenReadings(ct, cfg.Delay)) {
                            Dispatcher.Invoke(() => { if (continuousActive) drawer.SetSessionLocked(true, true); });
                        }
                        Patch cur = activePatch;
                        if (cfg.Hardware && surface != null && cur != last) {
                            Dispatcher.Invoke(() => surface.PaintPatch(cur));
                            last = cur;
                            if (ct.WaitHandle.WaitOne(cfg.Delay)) break;
                        }
                        if (meter == null) { if (ct.WaitHandle.WaitOne(250)) break; continue; }
                        VerifyLutOrThrow(lutGuard, "prima di Continua (" + cur.Name + ")");
                        V xyz = meter.Read(cur, ct);
                        ct.ThrowIfCancellationRequested();
                        if (cfg.Hardware) Dispatcher.Invoke(() => surface.RearmAfterRead());
                        VerifyLutOrThrow(lutGuard, "dopo Continua (" + cur.Name + ")");
                        var r = new Reading(cfg, cur, new[] { xyz }, "Continua");
                        Dispatcher.Invoke(() => UpdateLiveTelemetry(r));
                        if (!cfg.Hardware && ct.WaitHandle.WaitOne(280)) break;
                    }
                });
            } catch (Exception ex) {
                CloseSurface();
                if (!ct.IsCancellationRequested) MessageBox.Show(this, ex.GetBaseException().Message, "Lettura Continua");
            } finally {
                if (owns && meter != null) try { meter.Dispose(); } catch { }
                if (lutGuard != null) try { lutGuard.Dispose(); } catch { }
                CloseSurface();
                continuousActive = false;
                RebuildActivePatch();
                ddc.Clear();
                btnReadCont.Content = "⟳ Continua";
                btnReadCont.Style = (Style)Resources["BaseButton"];
                running.Dispose(); running = null;
                SetBusy(false, "Lettura Continua terminata.");
            }
        }

        async void RunSeriesAsync(int kind, string phase) {
            if (running != null) return;
            var cfg = setup.Clone();
            if (!ConfirmHardware(cfg)) return;
            List<Patch> preSeq;
            try {
                preSeq = Patterns.Series(cfg, kind);
                if (cfg.Hdr) foreach (var p in preSeq) Metadata.Make(p.Master, p.CLL, p.Fall);
            } catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "Serie"); return; }

            running = new CancellationTokenSource();
            var ct = running.Token;
            bool seriesCompleted = false;
            if (phase == "Prima") {
                ClearPair();
            } else if (phase == "Dopo") {
                postSetup = null;
                postRefWhite = postRefBlack = double.NaN;
                postReadings.Clear();
            }
            else if (kind == 4) ccReadings.Clear();
            liveReadings.Clear(); allRows.Clear(); greyRows.Clear(); colorRows.Clear();
            SetBusy(true, phase + " · " + Patterns.Names[kind] + "…");
            IMeter meter = null; bool owns = false; GpuLutGuard lutGuard = null;
            int totalPatches = preSeq.Count;
            try {
                await Task.Run(() => {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    var sessionAudit = cfg.Hardware ? SignalAudit.Inspect(cfg.Panel, cfg.Hdr) : lastSignalAudit;
                    meter = AcquireMeter(cfg, ct, out owns);
                    OpenSurface(cfg, running);
                    if (cfg.Hardware && sessionAudit != null)
                        cfg.SignalIdentity = sessionAudit.SummaryLine + "|" + sessionAudit.IccProfile + "|" + sessionAudit.GammaRampMaxDeviation;
                    lutGuard = TryCreateLutGuard(cfg);
                    using (var report = new Report(cfg, phase + " · " + Patterns.Names[kind])) {
                        report.SignalCheck = sessionAudit;
                        var engine = BuildEngine(cfg, meter, report, ct, lutGuard);
                        engine.OnPersistentInstability = PromptOnInstability;
                        string finalStatus = "Completata";
                        try {
                            string conditions = cfg.AcquisitionKey() + "|" + kind;
                            bool lockToPre = phase == "Dopo" && !cfg.Hdr && cfg.RelativeSdr && !cfg.PatternOnly
                                && (bool)Dispatcher.Invoke(new Func<bool>(() => chkLockPreWhite.IsChecked == true));
                            if (lockToPre && (preConditions != conditions || double.IsNaN(preRefWhite)))
                                throw new InvalidOperationException("Blocco W/B richiesto. Ripetere Prima con la stessa serie e configurazione o disattivare il blocco.");
                            if (lockToPre) {
                                cfg.MeasuredWhite = preRefWhite;
                                cfg.BlackFallback = preBlackFallback;
                                cfg.BlackBelowFloor = preBelow;
                                cfg.OverrideSdrBlack = preBlackManual;
                                if (preBlackManual) cfg.Black = preRefBlack;
                                cfg.MeasuredBlack = preBlackManual || preBlackFallback ? double.NaN : preRefBlack;
                            } else if (!cfg.Hdr && cfg.RelativeSdr && !cfg.PatternOnly && (phase == "Prima" || phase == "Dopo" || kind == 1 || kind == 11 || !cfg.HasSdrAnchor)) {
                                engine.AnchorSdr(true);
                                Dispatcher.Invoke(() => {
                                    activeSessionSetup = cfg.Clone();
                                    if (phase == "Prima") preSetup = cfg.Clone();
                                    else if (phase == "Dopo") postSetup = cfg.Clone();
                                    setup.CopySdrAnchor(cfg);
                                    RebuildActivePatch();
                                    drawer.UpdateAnchorLabel();
                                });
                            } else {
                                Dispatcher.Invoke(() => { activeSessionSetup = cfg.Clone(); });
                            }
                            if (phase == "Prima") {
                                preRefWhite = cfg.EffectiveWhite; preRefBlack = cfg.EffectiveBlack;
                                preBelow = cfg.BlackBelowFloor;
                                preBlackFallback = cfg.BlackFallback; preBlackManual = cfg.OverrideSdrBlack || !cfg.RelativeSdr;
                            }
                            else if (phase == "Dopo") { postRefWhite = cfg.EffectiveWhite; postRefBlack = cfg.EffectiveBlack; }
                            report.PreRefWhite = preRefWhite;
                            report.PostRefWhite = postRefWhite;
                            report.PreRefBlack = preRefBlack;
                            report.PostRefBlack = postRefBlack;
                            var seq = Patterns.Series(cfg, kind);
                            totalPatches = seq.Count;
                            engine.TotalPatchCount = seq.Count;
                            int n = 0;
                            report.Notify = (ph, r) => {
                                n++;
                                Dispatcher.Invoke(() => {
                                    liveReadings.Add(r);
                                    if (phase == "Prima") preReadings.Add(r);
                                    else if (phase == "Dopo") postReadings.Add(r);
                                    if (r.P.Name.StartsWith("CC ", StringComparison.OrdinalIgnoreCase)) ccReadings.Add(r);
                                    var row = ReadingRow.From(r);
                                    allRows.Add(row);
                                    if (r.P.Grey) greyRows.Add(row); else colorRows.Add(row);
                                    UpdateLiveTelemetry(r);
                                    RefreshAllCharts();
                                    txtLiveAdvice.Text = string.Format("{0} {1}/{2} · {3} · {4}", phase, n, seq.Count, r.P.Name, engine.BackendLabel);
                                });
                            };
                            for (int i = 0; i < seq.Count; i++) {
                                var p = seq[i];
                                ct.ThrowIfCancellationRequested();
                                engine.CurrentPatchIndex = i + 1;
                                if (cfg.Hardware && cfg.PatternOnly) engine.Display(p);
                                else engine.Sample(p, phase, false, true);
                                if (cfg.Hardware && p.Hot(cfg)) engine.CoolDown();
                            }
                            ct.ThrowIfCancellationRequested();
                            if (phase == "Prima" && !cfg.PatternOnly) {
                                preConditions = conditions;
                                preSetup = cfg.Clone();
                            } else if (phase == "Dopo" && !cfg.PatternOnly) postSetup = cfg.Clone();
                        } catch (Exception ex) {
                            finalStatus = ct.IsCancellationRequested && !ex.Message.Contains("NON certificato") ? "Interrotta" : "Errore · " + ex.GetBaseException().Message;
                            throw;
                        } finally {
                            CloseSurface();
                            if (lutGuard != null) try { lutGuard.Dispose(); } catch { }
                            report.LutSessionSummary = lutGuard != null
                                ? lutGuard.BuildSessionSummary()
                                : GpuLutGuard.BuildAuditOnlySummary(report.SignalCheck, cfg.Hdr);
                            lastLutSessionSummary = report.LutSessionSummary;
                            try {
                                report.Complete(finalStatus);
                                lastReportPath = report.FileName("report.html");
                            } catch { }
                        }
                    }
                });
                seriesCompleted = true;
                AddLog("Serie completata: " + phase + " (" + totalPatches + " patch) → " + lastReportPath);
            } catch (Exception ex) {
                if (phase == "Prima") { ClearPair(); setup.ClearSdrAnchor(); drawer.UpdateAnchorLabel(); RebuildActivePatch(); }
                if (phase == "Dopo") { postSetup = null; postReadings.Clear(); postRefWhite = postRefBlack = double.NaN; }
                CloseSurface();
                if (!ct.IsCancellationRequested) MessageBox.Show(this, ex.GetBaseException().Message, "Misura");
            } finally {
                if (owns && meter != null) try { meter.Dispose(); } catch { }
                if (lutGuard != null) try { lutGuard.Dispose(); } catch { }
                CloseSurface(); running.Dispose(); running = null;
                SetBusy(false, (seriesCompleted ? "Completata · " : "Interrotta · ") + phase);
                RefreshAllCharts();
            }
        }

        async void RunStagedCalAsync(bool dryRun, bool map = false) {
            if (running != null) return;
            var cfg = setup.Clone();
            bool realTv = chkAutoRealTv.IsChecked == true;
            if (realTv && (!cfg.Hardware || cfg.PatternOnly || tvClient == null || !tvClient.WriteUnlocked)) {
                MessageBox.Show(this, "Per AutoCal reale servono sonda, segnale e TV sbloccato.", "Calibrazione");
                return;
            }
            if (!realTv) { cfg.Hardware = cfg.PatternOnly = false; cfg.Correction = ""; cfg.CorrectionIdentity = ""; }
            cfg.Strategy = AcquisitionStrategy.StrictLab;
            cfg.RetryOnInstability = true;
            var opts = new CalibrationOptions {
                RunEotf = chkStageEotf.IsChecked == true,
                RunWb2 = chkStageWb2.IsChecked == true || (!cfg.Hdr && chkAdioWb2 != null && chkAdioWb2.IsChecked == true),
                RunWb20 = chkStageWb20.IsChecked == true,
                RunCms = chkStageCms.IsChecked == true,
                UseAdioWb2 = !cfg.Hdr && chkAdioWb2 != null && chkAdioWb2.IsChecked == true,
                MeasurePostBlack = !cfg.Hdr && cfg.RelativeSdr && chkMeasurePostBlack != null && chkMeasurePostBlack.IsChecked == true,
                DryRun = dryRun
            };
            if (!map && opts.UseAdioWb2 && chkJoint.IsChecked == true) {
                opts.UseJointWb2 = true;
                opts.MapPanelLight = chkMapLight.IsChecked == true;
                opts.MapExtended = chkMapExtended.IsChecked == true;
                opts.PreviousMap = previousMap;
                if (chkNitGoal.IsChecked == true) {
                    try { opts.Nits = ReadNitGoal(cfg); }
                    catch (FormatException ex) { MessageBox.Show(this, ex.Message); return; }
                    catch (InvalidOperationException ex) { MessageBox.Show(this, ex.Message); return; }
                    opts.PreviousMap = null;
                    opts.MapPanelLight = false;
                    if (realTv && MessageBox.Show(this, string.Format(CultureInfo.InvariantCulture,
                        "Target SDR {0:F2} ± {1:F2} nit. La retroilluminazione può spostarsi fino a ±{2} tacche rispetto al backup, una alla volta.\n" +
                        "Fino a {3} passaggi WB2 con nuove mappe da {4} patch. Ricerca limitata a {5} minuti, escluse verifiche e ripristino.\n{6} Avviare?",
                        opts.Nits.Target, opts.Nits.Tolerance, NitGoal.Travel, opts.Nits.Passes, opts.MapExtended ? 90 : 45, opts.Nits.Minutes,
                        dryRun ? "Dry-run con modifiche temporanee e ripristino." : "Le modifiche accettate restano sulla TV."),
                        "Target SDR · TV reale", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                } else if (realTv && MessageBox.Show(this,
                    "ADIO v2 verifica la mappa disponibile o la misura da zero. Prova combinazioni di Gain e Offset RGB" +
                    (opts.MapPanelLight ? " e può modificare anche la retroilluminazione di una tacca" : "") +
                    ". Oltre alle misure AutoCal, la mappa può richiedere fino a " +
                    ((opts.MapPanelLight ? 51 : 45) * (opts.MapExtended ? 2 : 1)) + " patch.\n" +
                    (dryRun ? "Dry-run con ripristino." : "Una calibrazione accettata rimane sul TV.") + " Avviare?",
                    "ADIO v2 · TV reale", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            bool review = !dryRun && opts.UseAdioWb2 && chkReviewAdio.IsChecked == true;
            if (map) {
                previousMap = null;
                if (cfg.Hdr) { MessageBox.Show(this, "La mappa richiede SDR.", "Mappa display"); return; }
                opts = new CalibrationOptions { DryRun = true, RunWb2 = true, RunEotf = false, RunCms = false,
                    MapResponse = true, MapExtended = chkMapExtended.IsChecked == true, MapPanelLight = chkMapLight.IsChecked == true };
                if (realTv && MessageBox.Show(this,
                    "La mappa modifica temporaneamente Gain e Offset RGB (±2), prova Gain B +1 con Offset B −1" +
                    (opts.MapPanelLight ? " e la retroilluminazione (±1 se disponibile)" : "") +
                    ".\nLivelli " + (opts.MapExtended ? "20, 30, 50, 80, 90, 100%" : "30, 80, 100%") +
                    ". Al termine ripristina e verifica il backup. Avviare?", "Mappa SDR · TV reale",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            if (!opts.RunEotf && !opts.RunWb2 && !opts.RunWb20 && !opts.RunCms) {
                MessageBox.Show(this, "Selezionare almeno uno stadio di calibrazione (EOTF, WB 2pt, WB 20pt o CMS) prima di avviare.", "Calibrazione");
                return;
            }
            if (opts.RunWb20) {
                cfg.Multipoint = true;
                if (!realTv && sim.Snapshot().Length <= 26) sim = new VirtualTv(cfg);
            }
            if (!realTv && sim != null) sim.Context = cfg.Context;
            if (realTv && !ConfirmHardware(cfg)) return;

            running = new CancellationTokenSource();
            var ct = running.Token;
            ClearPair(); liveReadings.Clear(); ccReadings.Clear(); allRows.Clear(); greyRows.Clear(); colorRows.Clear();
            pbAuto.Value = 0;
            txtAutoStage.ToolTip = null;
            SetBusy(true, (map ? "Mappa SDR" : dryRun ? "Dry-Run Calibrazione" : "Calibrazione a Stadi") + "…");
            txtAutoStage.Text = realTv
                ? "Preparazione Q90T · acquisizione backup integrale pre-AutoCal (base + WB20 + CMS, ~2–3 min)…"
                : "Avvio calibrazione simulata…";
            IMeter meter = null; bool owns = false; GpuLutGuard lutGuard = null;
            try {
                await Task.Run(() => {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    var baselineAudit = realTv ? SignalAudit.Inspect(cfg.Panel, cfg.Hdr) : lastSignalAudit;
                    IControls controls;
                    if (realTv) {
                        meter = AcquireMeter(cfg, ct, out owns);
                        OpenSurface(cfg, running);
                        lutGuard = TryCreateLutGuard(cfg);
                        controls = new SamsungTvControls(tvClient, cfg, ct);
                    } else {
                        cfg.Meter = "VirtualTv";
                        meter = sim; controls = sim;
                    }
                    using (var report = new Report(cfg, map ? "Mappa SDR" : dryRun ? "Dry-Run Calibrazione" : "Calibrazione a Stadi")) {
                        report.SignalCheck = baselineAudit;
                        report.Notify = (ph, r) => Dispatcher.Invoke(() => {
                            if (ph == "Prima") preReadings.Add(r);
                            else if (ph == "Finale") postReadings.Add(r);
                            else if (ph == "Ripristino") {
                                if (postReadings.Count > 0 && postReadings[0].Phase != ph) postReadings.Clear();
                                postReadings.Add(r);
                            }
                            liveReadings.Add(r);
                            var row = ReadingRow.From(r);
                            allRows.Add(row);
                            if (r.P.Grey) greyRows.Add(row); else colorRows.Add(row);
                            UpdateLiveTelemetry(r);
                            RefreshAllCharts();
                        });
                        var engine = BuildEngine(cfg, meter, report, ct, lutGuard);
                        engine.AbortOnInstability = true;
                        engine.OnPersistentInstability = PromptOnAutoCalInstability;
                        if (review) engine.ReviewWarning = message => ShowSafeDialog(() =>
                            MessageBox.Show(this, message, "ADIO · compromesso fotometrico", MessageBoxButton.YesNo,
                                MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
                        engine.OnEnterTvIoStandby = () => {
                            if (!cfg.Hardware) return;
                            Dispatcher.Invoke(() => { if (surface != null) surface.EnterTvIoStandby(); });
                        };
                        engine.OnAnchorUpdated = anchored => Dispatcher.Invoke(() => {
                            activeSessionSetup = anchored.Clone();
                            preSetup = anchored.Clone();
                            preRefWhite = anchored.EffectiveWhite;
                            preRefBlack = anchored.EffectiveBlack;
                            if (anchored.Hardware == setup.Hardware && !setup.PatternOnly) {
                                setup.CopySdrAnchor(anchored);
                                RebuildActivePatch();
                            }
                            drawer.UpdateAnchorLabel();
                        });
                        Dispatcher.Invoke(() => { activeSessionSetup = cfg.Clone(); });
                        if (realTv && baselineAudit != null) {
                            engine.CheckSignalHealth = () => SignalAudit.DetectDrift(baselineAudit, SignalAudit.Inspect(cfg.Panel, cfg.Hdr));
                        }
                        engine.Progress = prog => Dispatcher.BeginInvoke(new Action(() => {
                            txtAutoStage.Text = prog.Stage + " · " + prog.Detail;
                            if (map || prog.Stage == "Mappa SDR") {
                                txtAutoStats.Text = prog.Stage == "Mappa SDR" ? prog.StageIndex + " / " + prog.StageCount + " patch" : "";
                                pbAuto.Value = 100.0 * prog.StageIndex / Math.Max(1, prog.StageCount);
                                return;
                            }
                            string mLbl = string.IsNullOrEmpty(prog.CurrentMetricLabel) ? "RMS" : prog.CurrentMetricLabel;
                            txtAutoStats.Text = mLbl == "RMS"
                                ? string.Format(CultureInfo.InvariantCulture, "Fase {0}/{1} · {2} prove ({3} patch) · RMS {4:F3} → {5:F3}",
                                    prog.StageIndex, prog.StageCount, prog.Trials, prog.PatchReads, prog.BeforeRms, prog.CurrentRms)
                                : string.Format(CultureInfo.InvariantCulture, "Fase {0}/{1} · {2} mosse ({3} patch) · Pre RMS {4:F3} · Locale {5:F2} {6}",
                                    prog.StageIndex, prog.StageCount, prog.Trials, prog.PatchReads, prog.BeforeRms, prog.CurrentRms, mLbl);
                            pbAuto.Value = prog.StageCount > 0 ? Math.Min(100, 100.0 * prog.StageIndex / prog.StageCount) : 0;
                        }));
                        string finalStatus = "Ripristinato";
                        try {
                            engine.Auto(controls, report.FileName("backup.json"), opts);
                            if (map) {
                                finalStatus = "Mappa SDR completata · ripristino verificato";
                                Dispatcher.Invoke(() => {
                                    previousMap = engine.LastResponse;
                                    txtAutoStage.Text = finalStatus;
                                    txtAutoStats.Text = engine.PatchReads + " patch · " + engine.LastResponse.Jacobian.Count + " sensibilità";
                                    pbAuto.Value = 100;
                                });
                                return;
                            }
                            preRefWhite = engine.PreAnchor != null ? engine.PreAnchor.White : cfg.EffectiveWhite;
                            postRefWhite = engine.PostAnchor != null ? engine.PostAnchor.White : cfg.EffectiveWhite;
                            preRefBlack = engine.PreAnchor != null ? engine.PreAnchor.Black : cfg.EffectiveBlack;
                            preBlackFallback = cfg.BlackFallback; preBlackManual = cfg.OverrideSdrBlack || !cfg.RelativeSdr;
                            postRefBlack = engine.PostAnchor != null ? engine.PostAnchor.Black : cfg.EffectiveBlack;
                            if (opts.Nits != null && engine.Accepted && engine.PostAnchor != null) {
                                cfg.MeasuredWhite = engine.PostAnchor.White;
                                if (engine.PostAnchor.BlackMeasured) {
                                    cfg.MeasuredBlack = engine.PostAnchor.Black;
                                    cfg.BlackBelowFloor = engine.PostAnchor.BlackBelowFloor;
                                }
                            }
                            finalStatus = engine.Accepted ? "Completata · accettata" : (dryRun ? "Dry-run · ripristinato" : "Ripristinato");
                            Dispatcher.Invoke(() => {
                                preSetup = postSetup = activeSessionSetup = cfg.Clone();
                                if (opts.Nits != null) {
                                    preSetup = cfg.Clone();
                                    postSetup = cfg.Clone();
                                    preSetup.ActiveGoal = postSetup.ActiveGoal = opts.Nits;
                                }
                                if (cfg.Hardware == setup.Hardware && !setup.PatternOnly) {
                                    setup.CopySdrAnchor(cfg);
                                    RebuildActivePatch();
                                }
                                drawer.UpdateAnchorLabel();
                                txtAutoStage.Text = engine.ReviewDecision ?? (engine.Accepted ? "Calibrazione completata e accettata" : (dryRun ? "Dry-run completato · ripristinato" : "Ripristinato · miglioramento insufficiente"));
                                if (!engine.Accepted && !dryRun && opts.UseAdioWb2 && engine.LastDomainVerification != null) {
                                    string reasons = string.Join(" · ", engine.LastDomainVerification.RejectionReasons);
                                    txtAutoStage.ToolTip = reasons;
                                    if (reasons.Length > 0) AddLog("Ripristino · " + reasons);
                                } else txtAutoStage.ToolTip = null;
                                txtAutoStats.Text = string.Format(CultureInfo.InvariantCulture, "RMS {0:F4} → {1:F4} · {2} prove ({3} patch)", engine.Before, engine.After, engine.Trials, engine.PatchReads);
                                pbAuto.Value = 100;
                            });
                        } catch (Exception ex) {
                            finalStatus = ct.IsCancellationRequested && !ex.Message.Contains("NON certificato") ? "Interrotta" : "Errore · " + ex.GetBaseException().Message;
                            Dispatcher.Invoke(() => { txtAutoStage.Text = finalStatus; });
                            throw;
                        } finally {
                            report.Response = engine.LastResponse;
                            report.Joint = engine.LastJoint;
                            report.NitRun = engine.LastNitRun;
                            if (engine.PreAnchor != null) {
                                report.PreRefWhite = engine.PreAnchor.White;
                                report.PreRefBlack = engine.PreAnchor.Black;
                            }
                            if (engine.PostAnchor != null) {
                                report.PostRefWhite = engine.PostAnchor.White;
                                report.PostRefBlack = engine.PostAnchor.Black;
                            }
                            report.Wb2Samples = engine.Wb2Samples;
                            report.DomainVerification = engine.LastDomainVerification;
                            report.CandidateGate = engine.CandidateGate;
                            report.ReviewDecision = engine.ReviewDecision;
                            report.AdioTelemetry = engine.LastAdioTelemetry;
                            CloseSurface();
                            if (lutGuard != null) try { lutGuard.Dispose(); } catch { }
                            report.LutSessionSummary = lutGuard != null
                                ? lutGuard.BuildSessionSummary()
                                : GpuLutGuard.BuildAuditOnlySummary(report.SignalCheck, cfg.Hdr);
                            lastLutSessionSummary = report.LutSessionSummary;
                            try {
                                report.Complete(finalStatus);
                                lastReportPath = report.FileName("report.html");
                            } catch (Exception saveError) {
                                AddLog("Errore di salvataggio del report · " + saveError.Message);
                                if (map && finalStatus.StartsWith("Mappa SDR completata", StringComparison.Ordinal)) throw;
                            }
                        }
                    }
                });
            } catch (Exception ex) {
                ClearPair();
                CloseSurface();
                if (!ct.IsCancellationRequested || ex.Message.Contains("NON certificato"))
                    MessageBox.Show(this, ex.GetBaseException().Message, "Calibrazione");
            } finally {
                if (owns && meter != null) try { meter.Dispose(); } catch { }
                if (lutGuard != null) try { lutGuard.Dispose(); } catch { }
                CloseSurface(); running.Dispose(); running = null;
                SetBusy(false, "Calibrazione conclusa.");
                RefreshAllCharts();
            }
        }

        Engine BuildEngine(Setup cfg, IMeter meter, Report report, CancellationToken ct, GpuLutGuard lutGuard = null) {
            string backend = (meter is Argyll) ? ((Argyll)meter).BackendLabel : (cfg.PatternOnly ? "Solo Pattern" : "VirtualTv");
            var engine = new Engine {
                C = cfg,
                Meter = meter,
                Record = report.Record,
                OnMissingBlack = PromptMissingBlack,
                Log = m => { report.Log(m); AddLog(m); },
                Stop = ct,
                BackendLabel = backend,
                SignalAuditFingerprint = lastSignalAudit != null ? lastSignalAudit.SummaryLine : "",
                CheckLutIntegrity = stage => lutGuard != null ? lutGuard.VerifyStillLinear(stage) : "",
                OnReplicaProgress = prog => Dispatcher.BeginInvoke(new Action(() => UpdateReplicaTelemetry(prog)))
            };
            if (cfg.Hardware) {
                engine.Display = p => {
                    Dispatcher.Invoke(() => surface.PaintPatch(p));
                    report.Log("DXGI " + p.Name + " · RGB " + p.Codes);
                    if (ct.WaitHandle.WaitOne(cfg.Delay)) ct.ThrowIfCancellationRequested();
                };
                engine.CoolDown = () => {
                    var black = cfg.Clone();
                    black.Constant = false; black.Area = 100; black.Background = 0;
                    Dispatcher.Invoke(() => surface.PaintPatch(new Patch(black, "Pausa", V.Grey(cfg.Code(0)))));
                    if (ct.WaitHandle.WaitOne(1200)) ct.ThrowIfCancellationRequested();
                };
            }
            return engine;
        }

        void UpdateReplicaTelemetry(ReplicaProgress p) {
            var inv = CultureInfo.InvariantCulture;
            string patchPos = p.PatchTotal > 1 ? string.Format(inv, "{0}/{1} · ", p.PatchIndex, p.PatchTotal) : "";
            if (p.FromAnchorCache) {
                txtLivePatch.Text = patchPos + p.PatchName + " · Ancoraggio";
                txtLiveMetrics.Text = string.Format(inv, "Y: {0:F4} nit  ·  σY: {1:F4}  ·  cache valida ({2}x)",
                    p.ProvisionalY, double.IsNaN(p.ProvisionalSigmaY) ? 0.0 : p.ProvisionalSigmaY, p.ReplicaTarget);
                txtLiveAdvice.Text = p.Phase + " · Ancoraggio riutilizzato · " + p.Backend;
                return;
            }
            txtLivePatch.Text = string.Format(inv, "{0}{1} · Lettura {2}/{3}", patchPos, p.PatchName, p.ReplicaIndex, p.ReplicaTarget);
            string yTxt = double.IsNaN(p.ProvisionalY) ? "—" : (p.ProvisionalY < 1.0 ? p.ProvisionalY.ToString("F4", inv) : p.ProvisionalY.ToString("F2", inv)) + " nit";
            string sTxt = double.IsNaN(p.ProvisionalSigmaY) ? "—" : p.ProvisionalSigmaY.ToString("F4", inv);
            string rTxt = p.RetryMax > 0 ? string.Format(inv, "  ·  Retry {0}/{1}", p.RetryIndex, p.RetryMax) : "";
            txtLiveMetrics.Text = string.Format(inv, "Y provv: {0}  ·  σY: {1}  ·  {2:0} s{3}", yTxt, sTxt, p.ElapsedSec, rTxt);
            txtLiveAdvice.Text = string.Format(inv, "{0} · Acquisizione in corso · {1}", p.Phase, p.Backend);
        }

        void ExportPrePostReport() {
            if (preReadings.Count == 0 && postReadings.Count == 0) {
                MessageBox.Show(this, "Eseguire almeno una misura Pre-Cal o Post-Cal prima di esportare il report.", "Report");
                return;
            }
            using (var rep = new Report((postSetup ?? preSetup ?? setup).Clone(), "Report Comparativo Pre / Post")) {
                rep.SignalCheck = lastSignalAudit;
                rep.LutSessionSummary = !string.IsNullOrWhiteSpace(lastLutSessionSummary)
                    ? lastLutSessionSummary
                    : GpuLutGuard.BuildAuditOnlySummary(lastSignalAudit, setup.Hdr);
                rep.PreRefWhite = preRefWhite;
                rep.PostRefWhite = postRefWhite;
                rep.PreRefBlack = preRefBlack;
                rep.PostRefBlack = postRefBlack;
                foreach (var r in preReadings) rep.Record("Prima", r);
                foreach (var r in postReadings) rep.Record("Dopo", r);
                rep.Complete("Report Comparativo Completo");
                lastReportPath = rep.FileName("report.html");
            }
            Process.Start(new ProcessStartInfo(lastReportPath) { UseShellExecute = true });
        }

        // ── Live Telemetry & Chart Updates ──
        void UpdateLiveTelemetry(Reading r) {
            var inv = CultureInfo.InvariantCulture;
            UpdatePatchSwatch(r.P);
            txtLivePatch.Text = r.P.Name;
            string cctTxt = double.IsNaN(r.Temperature) ? "—"
                : r.Temperature.ToString("F0", inv) + " K" + (double.IsNaN(r.Duv) ? "" : " (" + r.Duv.ToString("+0.0000;-0.0000", inv) + ")");
            txtLiveMetrics.Text = string.Format(inv, "Y: {0:F4} nit ({1:F2})  ·  CCT: {2}  ·  xy: {3}",
                double.IsNaN(r.XYZ.Y) ? "—" : r.XYZ.Y.ToString("F4", inv), r.P.Target.Y, cctTxt,
                double.IsNaN(r.xyY.X) ? "—" : r.xyY.X.ToString("F4", inv) + "/" + r.xyY.Y.ToString("F4", inv));
            txtLiveDelta.Text = double.IsNaN(r.Delta) ? "ΔE —" : "ΔE " + r.Delta.ToString("F2", inv);
            var dBrush = double.IsNaN(r.Delta) ? StudioTheme.Warn : r.Delta <= (setup.Hdr ? 2.0 : 1.5) ? StudioTheme.Good : r.Delta <= (setup.Hdr ? 4.0 : 3.0) ? StudioTheme.Warn : StudioTheme.Bad;
            txtLiveDelta.Foreground = dBrush;
            liveDeltaBadge.BorderBrush = dBrush;
            txtLiveAdvice.Text = (r.Flag != "" ? "[" + r.Flag + "] " : "") + r.Advice;

            if (r.P.Grey && !double.IsNaN(r.Delta) && r.XYZ.Y > 0.02) {
                liveBarR.SetPercent(r.Balance.X);
                liveBarG.SetPercent(r.Balance.Y);
                liveBarB.SetPercent(r.Balance.Z);
            } else {
                liveBarR.SetPercent(null); liveBarG.SetPercent(null); liveBarB.SetPercent(null);
            }

            // Update Page 4 Luminance KPIs
            kpiLumY.Text = double.IsNaN(r.XYZ.Y) ? "—" : r.XYZ.Y.ToString("F2", inv) + " nit";
            kpiLumTarget.Text = r.P.Target.Y.ToString("F2", inv) + " nit";
            kpiLumErr.Text = double.IsNaN(r.Relative) ? "—" : r.Relative.ToString("+0.0;-0.0", inv) + "%";
            kpiLumGamma.Text = double.IsNaN(r.Gamma) ? "—" : r.Gamma.ToString("F2", inv);

            if (continuousActive) {
                cmsCie.SetData(new[] { r }, null, setup);
                gsRgb.SetData(new[] { r }, null, setup);
            }
        }

        void RefreshAllCharts() {
            var inv = CultureInfo.InvariantCulture;
            var active = liveReadings.Count > 0 ? liveReadings : (postReadings.Count > 0 ? postReadings : preReadings);
            var preChartSetup = preSetup ?? activeSessionSetup ?? setup;
            var liveChartSetup = postSetup ?? activeSessionSetup ?? preSetup ?? setup;

            // Page 1: Pre-Cal
            preCie.SetData(preReadings, null, preChartSetup);
            preRgb.SetData(preReadings, null, preChartSetup);
            preGamma.SetData(preReadings, null, preChartSetup);
            preDe.SetData(preReadings, null, preChartSetup);
            if (preReadings.Count > 0) {
                var ps = Metrics.Summarize(preReadings);
                if (ps.HasData) {
                    string suf = ps.ValidCount < ps.TotalCount ? string.Format(inv, " ({0}/{1})", ps.ValidCount, ps.TotalCount) : "";
                    kpiPreAvg.Text = ps.Avg.ToString("F2", inv) + suf;
                    kpiPreMax.Text = ps.Max.ToString("F2", inv);
                } else {
                    kpiPreAvg.Text = string.Format(inv, "N/D (0/{0})", ps.TotalCount);
                    kpiPreMax.Text = "N/D";
                }
                var photo = preReadings.Where(r => r.IsPhotometricValid).ToList();
                kpiPrePeak.Text = photo.Count == 0 ? "—" : photo.Max(r => r.XYZ.Y).ToString("F1", inv);
                kpiPreGamut.Text = FormatGamut(preReadings);
            }

            // Page 2 & 3: Dynamic Range & FALD (photometric black/white/contrast includes DarkChromaUncertain!)
            dynGamma.SetData(active, null, liveChartSetup);
            dynDe.SetData(active, null, liveChartSetup);
            var greys = active.Where(r => r.P.Grey && r.XYZ.Y >= 0 && (r.IsPhotometricValid || r.Quality == ReadingQuality.BelowMeterFloor)).ToList();
            kpiDynBlack.Text = kpiDynWhite.Text = kpiDynContrast.Text = "—";
            kpiDynContrast.ToolTip = null;
            var dark = greys.LastOrDefault(r => r.P.Codes.Max == liveChartSetup.Code(0));
            var white = greys.LastOrDefault(r => r.IsPhotometricValid && r.P.Codes.Min == liveChartSetup.Code(1));
            if (dark != null && white != null && dark.P.Area == white.P.Area && dark.P.Back == white.P.Back) {
                double minY = dark.XYZ.Y, maxY = white.XYZ.Y;
                kpiDynBlack.Text = minY.ToString("F4", inv);
                kpiDynWhite.Text = maxY.ToString("F1", inv);
                bool indicative = dark.Quality == ReadingQuality.BelowMeterFloor;
                kpiDynContrast.Text = minY > 0 ? string.Format(inv, "{0}{1:N0} : 1", indicative ? "≈ " : "", maxY / minY) : "N/D";
                if (indicative) kpiDynContrast.ToolTip = "Contrasto indicativo. Nero sotto soglia, dipendente dal pattern e dal local dimming (FALD).";
            }
            faldEotf.SetData(active, null, liveChartSetup);
            faldDe.SetData(active, null, liveChartSetup);

            // Page 4 & 5: Luminance & Grayscale
            lumGamma.SetData(active, null, liveChartSetup);
            lumRgb.SetData(active, null, liveChartSetup);
            gsRgb.SetData(active, null, liveChartSetup);
            gsGamma.SetData(active, null, liveChartSetup);
            gsDe.SetData(active, null, liveChartSetup);

            // Page 6: Color & CMS
            cmsCie.UseUv = chkCmsUv.IsChecked == true;
            cmsCie.ZoomD65 = chkCmsZoom.IsChecked == true;
            cmsCie.SetData(active, null, liveChartSetup);
            cmsSat.SetData(active, null, liveChartSetup);

            // Page 7: Staged Calibration
            var autoMain = postReadings.Count > 0 ? postReadings : active;
            var autoPre = preReadings.Count > 0 && autoMain != preReadings ? preReadings : null;
            autoCie.SetData(autoMain, autoPre, liveChartSetup);
            autoRgb.SetData(autoMain, autoPre, liveChartSetup);
            autoGamma.SetData(autoMain, autoPre, liveChartSetup);
            autoDe.SetData(autoMain, autoPre, liveChartSetup);

            // Page 8: ColorChecker 24
            var ccSrc = ccReadings.Count > 0 ? ccReadings : active.Where(r => r.P.Name.StartsWith("CC ", StringComparison.OrdinalIgnoreCase)).ToList();
            ccGrid.SetData(ccSrc, null, liveChartSetup);
            ccCie.SetData(ccSrc, null, liveChartSetup);
            ccDe.SetData(ccSrc, null, liveChartSetup);

            // Page 9: Post-Cal & Pre/Post Report
            var resData = postReadings.Count > 0 ? postReadings : active;
            var overlay = chkPostOverlay.IsChecked == true && preReadings.Count > 0 && resData != preReadings && Metrics.ComparePaired(preReadings, resData).Comparable ? preReadings : null;
            postCie.UseUv = chkPostUv.IsChecked == true;
            postCie.ZoomD65 = chkPostZoom.IsChecked == true;
            postCie.SetData(resData, overlay, liveChartSetup);
            postRgb.SetData(resData, overlay, liveChartSetup);
            postGamma.SetData(resData, overlay, liveChartSetup);
            postDe.SetData(resData, overlay, liveChartSetup);

            if (postReadings.Count > 0) {
                PairedComparison postCmp = null;
                if (preReadings.Count > 0) {
                    postCmp = Metrics.ComparePaired(preReadings, postReadings);
                    if (postCmp.HasCommon) {
                        string suf = postCmp.CommonValidCount < Math.Max(postCmp.TotalPre, postCmp.TotalPost)
                            ? string.Format(inv, " ({0} com.)", postCmp.CommonValidCount) : "";
                        kpiPostAvg.Text = string.Format(inv, "{0:F2} → {1:F2}{2}", postCmp.PreAvg, postCmp.PostAvg, suf);
                        kpiPostMax.Text = string.Format(inv, "{0:F2} → {1:F2}", postCmp.PreMax, postCmp.PostMax);
                        kpiPostImp.Text = postCmp.Comparable && !double.IsNaN(postCmp.ImprovementPct)
                            ? string.Format(inv, "{0:+0.0;-0.0;0.0}%", postCmp.ImprovementPct) : "Solo descrittivo";
                        kpiPostImp.Foreground = postCmp.ImprovementPct > 0 ? StudioTheme.Good : StudioTheme.Warn;
                    } else {
                        kpiPostAvg.Text = "N/D (0 comuni)";
                        kpiPostMax.Text = "N/D";
                        kpiPostImp.Text = "—";
                    }
                } else {
                    var postS = Metrics.Summarize(postReadings);
                    kpiPostAvg.Text = postS.HasData ? postS.Avg.ToString("F2", inv) : string.Format(inv, "N/D (0/{0})", postS.TotalCount);
                    kpiPostMax.Text = postS.HasData ? postS.Max.ToString("F2", inv) : "N/D";
                    kpiPostImp.Text = "—";
                }
                kpiPostGamut.Text = FormatGamut(postReadings);
                if (txtPostWhiteRef != null && postCmp != null && postCmp.ReferenceShifted && !setup.Hdr) {
                    txtPostWhiteRef.Foreground = StudioTheme.Warn;
                }
            }
            if (txtPostWhiteRef != null) {
                bool refShifted = preReadings.Count > 0 && postReadings.Count > 0 && Metrics.ComparePaired(preReadings, postReadings).ReferenceShifted;
                if (setup.Hdr) {
                    double estKnee = Metrics.EstimateHdrRollOff(resData);
                    string kneeHint = double.IsNaN(estKnee) ? "" : string.Format(inv, " · Roll-Off stimato ~{0:0} nit", estKnee);
                    txtPostWhiteRef.Text = string.Format(inv, "HDR10 PQ (Absolute Y) · Bianco diffuso {0:0} nit · Ginocchio Roll-Off {1:0} nit{2}", setup.HdrDiffuseWhite, setup.HdrLinearPeak, kneeHint);
                    txtPostWhiteRef.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                } else if (!double.IsNaN(preRefWhite) || !double.IsNaN(postRefWhite)) {
                    double wp = double.IsNaN(preRefWhite) ? setup.EffectiveWhite : preRefWhite;
                    double wa = double.IsNaN(postRefWhite) ? setup.EffectiveWhite : postRefWhite;
                    double bp = double.IsNaN(preRefBlack) ? setup.EffectiveBlack : preRefBlack;
                    double ba = double.IsNaN(postRefBlack) ? setup.EffectiveBlack : postRefBlack;
                    double diff = Math.Abs(wa - wp) / Math.Max(1.0, wp) * 100.0;
                    string shiftNote = (diff > 2.0 || refShifted)
                        ? string.Format(inv, "  ⚠ target cambiato ({0:F1}% · usa 'Blocca W/B Pre' per stesso target)", diff)
                        : "  (coerente)";
                    txtPostWhiteRef.Text = string.Format(inv, "Ancoraggio SDR ({0} · {1}): W {2:F2} → {3:F2} nit · B {4:F4} → {5:F4} nit{6}",
                        setup.RelativeSdr ? "Relative Y" : "Absolute Y", setup.GammaShortLabel, wp, wa, bp, ba, shiftNote);
                    if (diff > 2.0 || refShifted) txtPostWhiteRef.Foreground = StudioTheme.Warn;
                    else txtPostWhiteRef.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                }
            }
        }

        static string FormatGamut(List<Reading> list) {
            var g = list.Where(r => r.P.PrimarySweep && r.IsChromaticValid).GroupBy(r => r.P.Name.Split('·').Last()).FirstOrDefault();
            if (g == null) return "—";
            var prim = g.OrderBy(r => r.P.Color).ToArray();
            if (prim.Length != 3) return "—";
            var xyz = prim.Select(r => r.XYZ).ToArray();
            return string.Format(CultureInfo.InvariantCulture, "709 {0:F0}% · P3 {1:F0}%",
                Gamut.Coverage(xyz, Science.R709), Gamut.Coverage(xyz, Science.P3));
        }

        // Visual regression preview generator for Test.exe --render
        internal void RenderPreviews(string outDir) {
            Directory.CreateDirectory(outDir);
            if (drawer != null && drawer.TbTvIp != null) drawer.TbTvIp.Text = "192.168.1.100"; // Never embed local LAN IP in screenshots!
            // Populate realistic Pre-Cal, Grayscale 21pt, ColorChecker 24 & sample 20pt Q90T grid
            foreach (var p in Patterns.Series(setup, 11)) {
                var r = new Reading(setup, p, new[] { sim.Read(p, CancellationToken.None), sim.Read(p, CancellationToken.None) }, "Prima");
                preReadings.Add(r); liveReadings.Add(r);
                var row = ReadingRow.From(r); allRows.Add(row);
                if (r.P.Grey) greyRows.Add(row); else colorRows.Add(row);
            }
            foreach (var p in Patterns.Series(setup, 4)) {
                ccReadings.Add(new Reading(setup, p, new[] { sim.Read(p, CancellationToken.None), sim.Read(p, CancellationToken.None) }, "CC"));
            }
            for (int step = 5; step <= 100; step += 5) {
                wb20Rows.Add(new GridTripleRow { Slot = step + "%", R = step == 5 ? "45" : "0", G = "0", B = step == 5 ? "-3" : "0" });
            }
            foreach (string ax in new[] { "Red", "Green", "Blue", "Cyan", "Magenta", "Yellow" }) {
                cmsGridRows.Add(new GridTripleRow { Slot = ax, R = "50", G = "50", B = "50" });
            }
            baseTvRows.Add(new KeyValRow { Campo = "inputSource", Valore = "HDMI1" });
            baseTvRows.Add(new KeyValRow { Campo = "pictureMode", Valore = "Movie" });
            baseTvRows.Add(new KeyValRow { Campo = "backlight", Valore = "13" });
            baseTvRows.Add(new KeyValRow { Campo = "WB20PointMode", Valore = "On" });

            UpdateLiveTelemetry(preReadings[8]);
            RefreshAllCharts();

            Action<string, int, DrawerTab> snap = (name, pageIdx, dTab) => {
                SelectPage(pageIdx);
                drawer.ShowTab(dTab);
                UpdateDrawerButtons();
                Measure(new Size(1420, 880));
                Arrange(new Rect(0, 0, 1420, 880));
                UpdateLayout();
                var rtb = new RenderTargetBitmap(1420, 880, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(this);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(Path.Combine(outDir, name + ".png"))) enc.Save(fs);
            };

            Show();
            snap("d65-dark-grayscale-ddc", 5, DrawerTab.Ddc);
            snap("d65-dark-source-audit", 2, DrawerTab.Source);
            snap("d65-dark-cms-cie", 6, DrawerTab.None);
            snap("d65-dark-targets", 5, DrawerTab.Targets);
            snap("d65-dark-colorchecker", 8, DrawerTab.None);
            snap("d65-dark-q90t-backup", 0, DrawerTab.Display);
            ToggleTheme();
            snap("d65-light-grayscale", 5, DrawerTab.None);
            Hide();
        }
    }

    public static class AppMain {
        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [STAThread]
        public static void Main() {
            try {
                try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
                Directory.SetCurrentDirectory(Local.Root);
                Environment.SetEnvironmentVariable("TEMP", Local.Folder(".temp"));
                Environment.SetEnvironmentVariable("TMP", Local.Folder(".temp"));
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                new Application().Run(new MainWindow());
            } catch (Exception ex) {
                MessageBox.Show(ex.Message, "D65Cal", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
