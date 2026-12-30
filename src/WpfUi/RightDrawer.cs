// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace D65Cal {
    public enum DrawerTab { None, Meter, Source, Display, Ddc, Targets }

    // Docked collapsible right-hand inspector drawer (Meter · Source · Display · DDC · Targets).
    // Never blocks the central charts with modal dialogs!
    public sealed class RightDrawer : Border {
        readonly TextBlock txtTitle;
        readonly UIElement[] panels = new UIElement[5];
        public DrawerTab ActiveTab { get; private set; }

        // Callbacks into MainWindow
        public Action OnCloseRequested;
        public Action OnSetupChanged, OnAnchorReset;
        public Action<double, double> OnSdrGammaChanged;
        public Action OnProbeMeter;
        public Action<MeterDevice> OnMeterSelected;
        public Action<string> OnTechnologySelected;
        public Action OnBrowseCcss;
        public Action<string> OnSelectSpectral;
        public Action OnRefreshDisplays;
        public Action<V> OnManualRgb;
        public Action OnResetSim;
        public Action OnTvVerify;
        public Action OnTvPair;
        public Action OnTvRead;
        public Action OnTvReadFullGrids;
        public Action OnTvBackup;
        public Action OnTvToggleUnlock;
        public Action OnTvTestWrite;
        public Action OnTvRestore;
        public Action OnMeasureSdrAnchor;
        public Action OnMeasureHlgAnchor;
        public Action OnRunDiscovery;
        public Action OnTestDlnaPattern;
        public Action OnDlnaOrTargetPrefsChanged;
        public Action OnSignalAudit;
        public Action OnTestChroma444;
        public Action OnTestClipping;
        public Action<string, string, int, int> OnDdcTvWrite;
        public Action<int, int> OnDdcSimWrite;
        public Func<int[]> GetSimValues;
        public Func<SamsungClient> GetTvClient;

        // Bound controls
        public RadioButton RbSim, RbHw, RbPattern;
        public ComboBox CbTechnology;
        public StackPanel TechnologyPanel;
        public TextBlock OemTitle;
        public Button BrowseCorrection;
        public ComboBox CbMeter, CbCcss, CbSignal, CbPatternSource, CbDlnaHlgSignaling, CbWindowSize, CbBgMode, CbDisplay, CbRange, CbGamma, CbHdrDiffuse, CbStrategy;
        public ComboBox CbDdcWb20Interval, CbDdcCmsAxis;
        public CheckBox ChkPersistent, ChkConstApl, ChkWindowBorderGuard, ChkHlgAutoGamma, ChkRelativeSdr, ChkManualBlack, ChkRetryInstable, ChkTempLinearLut;
        public TextBlock TxtOem, TxtCcssStatus, TxtSourceWarning, TxtTvStatus, TxtTvSafety, TxtDdcMode, TxtSdrAnchor, TxtHlgAnchor;
        public TextBox TbTvIp, TbDlnaIp, TbDlnaPort, TbDlnaOsdSettle, TbDlnaRelTimeMargin, TbDlnaFallbackBuffer, TbFfmpegPath;
        public TextBox TbArea, TbDelay, TbRepeat, TbDarkRepeat, TbDarkThreshold, TbPatchTimeout, TbWhite, TbBlack, TbCustomGamma, TbMaster, TbCll, TbFall, TbHdrKnee, TbHlgNominalPeak, TbHlgGammaOverride;
        public TextBox TbFloor, TbCeiling, TbBg, TbApl, TbLimit, TbInput, TbMode, TbNotes;
        public TextBox TbManR, TbManG, TbManB;
        public Button BtnTvVerify, BtnTvPair, BtnTvRead, BtnTvFullGrids, BtnTvBackup, BtnTvUnlock, BtnTvTestWrite, BtnTvRestore, BtnApplyTargets;
        public Button BtnTestDlna, BtnHdrPreset1000, BtnHdrPreset4000, BtnHdrPreset10000, BtnDiscoveryHdr10, BtnDiscoveryHlg, BtnMeasureHlgAnchor, BtnClearHlgAnchor;
        public StackPanel SpTvAudit, SpDdcBody, SpSignalAudit, SpCustomGamma, SpDx11Section, SpDlnaSection;
        public double LastCustomGamma = Setup.DefaultCustomGamma;
        static readonly int[] WindowSizePresets = { 2, 5, 10, 18, 25, 50, 100 };

        readonly Setup cfg;
        bool suppressingEvents;

        public RightDrawer(Setup setup, ResourceDictionary res) {
            cfg = setup;
            Resources.MergedDictionaries.Add(res);
            Width = 316;
            BorderThickness = new Thickness(1, 0, 0, 0);
            SetResourceReference(Border.BackgroundProperty, "BgSurface");
            SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            Visibility = Visibility.Collapsed;

            var dock = new DockPanel();
            // Drawer Header
            var hdr = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 7, 8, 7) };
            hdr.SetResourceReference(Border.BackgroundProperty, "BgCard");
            hdr.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var hDock = new DockPanel();
            var btnX = new Button { Content = "✕", Style = (Style)Resources["ToolButton"], Padding = new Thickness(7, 2, 7, 2) };
            btnX.Click += (s, e) => { ShowTab(DrawerTab.None); if (OnCloseRequested != null) OnCloseRequested(); };
            DockPanel.SetDock(btnX, Dock.Right);
            hDock.Children.Add(btnX);
            txtTitle = new TextBlock { Text = "Inspector", FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            hDock.Children.Add(txtTitle);
            hdr.Child = hDock;
            DockPanel.SetDock(hdr, Dock.Top);
            dock.Children.Add(hdr);

            var host = new Grid();
            panels[0] = WrapScroll(BuildMeterPanel());
            panels[1] = WrapScroll(BuildSourcePanel());
            panels[2] = WrapScroll(BuildDisplayPanel());
            panels[3] = WrapScroll(BuildDdcPanel());
            panels[4] = WrapScroll(BuildTargetsPanel());
            foreach (var p in panels) host.Children.Add(p);
            dock.Children.Add(host);
            Child = dock;
        }

        static ScrollViewer WrapScroll(UIElement inner) {
            return new ScrollViewer {
                Content = inner,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12, 10, 12, 14),
                Visibility = Visibility.Collapsed
            };
        }

        public void ShowTab(DrawerTab tab) {
            ActiveTab = tab;
            if (tab == DrawerTab.None) {
                Visibility = Visibility.Collapsed;
                return;
            }
            Visibility = Visibility.Visible;
            string[] titles = { "", "Meter · Sonda & Spettro", "Source · Generatore & HDMI", "Display · Samsung Q90T (1516)", "DDC · Controlli Diretti Live", "Targets · Riferimenti & Soglie" };
            txtTitle.Text = titles[(int)tab];
            for (int i = 0; i < panels.Length; i++) {
                panels[i].Visibility = (i == (int)tab - 1) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (tab == DrawerTab.Ddc) RebuildDdcControls();
            if (tab == DrawerTab.Targets || tab == DrawerTab.Source) SyncFromSetup();
            if (tab == DrawerTab.Source && OnSignalAudit != null) OnSignalAudit();
        }

        static TextBlock Sec(string text) {
            var tb = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 5) };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            return tb;
        }

        static TextBlock Lbl(string text) {
            var tb = new TextBlock { Text = text, FontSize = 11.5, Margin = new Thickness(0, 5, 0, 2) };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            return tb;
        }

        UIElement BuildMeterPanel() {
            var sp = new StackPanel();
            sp.Children.Add(Sec("Modalità Sonda"));
            RbSim = new RadioButton { Content = "Simulatore offline (VirtualTv)", IsChecked = true, GroupName = "meterMode" };
            RbHw = new RadioButton { Content = "Sonda ArgyllCMS + Pattern HDMI", GroupName = "meterMode" };
            RbPattern = new RadioButton { Content = "Solo Pattern HDMI (senza sonda)", GroupName = "meterMode" };
            RoutedEventHandler chg = (s, e) => {
                if (suppressingEvents) return;
                cfg.Hardware = RbSim.IsChecked != true;
                cfg.PatternOnly = RbPattern.IsChecked == true;
                if (OnSetupChanged != null) OnSetupChanged();
            };
            RbSim.Checked += chg; RbHw.Checked += chg; RbPattern.Checked += chg;
            sp.Children.Add(RbSim); sp.Children.Add(RbHw); sp.Children.Add(RbPattern);

            sp.Children.Add(Sec("Dispositivo ArgyllCMS"));
            var row = new DockPanel();
            var bProbe = new Button { Content = "Find Meter", Margin = new Thickness(6, 0, 0, 0) };
            bProbe.Click += (s, e) => { if (OnProbeMeter != null) OnProbeMeter(); };
            DockPanel.SetDock(bProbe, Dock.Right);
            row.Children.Add(bProbe);
            CbMeter = new ComboBox();
            CbMeter.Items.Add(new ComboBoxItem { Content = "Auto (una sola sonda)" });
            CbMeter.SelectedIndex = 0;
            CbMeter.SelectionChanged += (s, e) => {
                var item = CbMeter.SelectedItem as ComboBoxItem;
                if (suppressingEvents || !CbMeter.IsEnabled || item == null) return;
                if (OnMeterSelected != null) OnMeterSelected(item.Tag as MeterDevice);
            };
            row.Children.Add(CbMeter);
            sp.Children.Add(row);

            TechnologyPanel = new StackPanel { Visibility = Visibility.Collapsed };
            TechnologyPanel.Children.Add(Sec("Tecnologia display · Spyder 2024"));
            CbTechnology = new ComboBox();
            CbTechnology.SelectionChanged += (s,e) => {
                var item = CbTechnology.SelectedItem as ComboBoxItem;
                if (suppressingEvents || !CbTechnology.IsEnabled || item == null) return;
                if (OnTechnologySelected != null) OnTechnologySelected((string)item.Tag);
            };
            TechnologyPanel.Children.Add(CbTechnology);
            sp.Children.Add(TechnologyPanel);

            ChkPersistent = new CheckBox { Content = "spotread persistente (veloce / Lettura Continua)", IsChecked = true, Margin = new Thickness(0, 8, 0, 4) };
            ChkPersistent.Checked += (s, e) => { cfg.PersistentMeter = true; };
            ChkPersistent.Unchecked += (s, e) => { cfg.PersistentMeter = false; };
            sp.Children.Add(ChkPersistent);

            sp.Children.Add(Sec("Correzione display"));
            CbCcss = new ComboBox();
            CbCcss.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                var it = CbCcss.SelectedItem as ComboBoxItem;
                string selected = it != null && it.Tag is string ? (string)it.Tag : "";
                if (OnSelectSpectral != null) OnSelectSpectral(selected);
            };
            sp.Children.Add(CbCcss);

            TxtCcssStatus = new TextBlock { Text = "Nessuna correzione (matrice interna sonda)", TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
            TxtCcssStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            sp.Children.Add(TxtCcssStatus);

            BrowseCorrection = new Button { Content = "Carica CCSS, CSV o CCMX…", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            BrowseCorrection.Click += (s, e) => { if (OnBrowseCcss != null) OnBrowseCcss(); };
            sp.Children.Add(BrowseCorrection);

            OemTitle = Sec("Dati OEM Spyder4/5");
            sp.Children.Add(OemTitle);
            TxtOem = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11.5 };
            sp.Children.Add(TxtOem);

            var bReset = new Button { Content = "Reset Simulatore (fabbrica)", Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            bReset.Click += (s, e) => { if (OnResetSim != null) OnResetSim(); };
            sp.Children.Add(bReset);
            return sp;
        }

        internal void ShowTechnology(MeterDevice device, string code, bool matrix) {
            bool spyder = device != null && device.IsSpyder2024;
            suppressingEvents = true;
            try {
                OemTitle.Visibility = TxtOem.Visibility = spyder ? Visibility.Collapsed : Visibility.Visible;
                BrowseCorrection.Content = spyder ? "Carica matrice CCMX…" : "Carica CCSS, CSV o CCMX…";
                TechnologyPanel.Visibility = spyder ? Visibility.Visible : Visibility.Collapsed;
                CbTechnology.Items.Clear();
                if (!spyder) return;
                CbTechnology.IsEnabled = !matrix;
                if (matrix) {
                    CbTechnology.Items.Add("General (CB1) + CCMX");
                    CbTechnology.SelectedIndex = 0;
                    return;
                }
                foreach (char selector in device.TechnologyCodes) {
                    var item = new ComboBoxItem { Content = Spyder2024.Label(selector.ToString()), Tag = selector.ToString() };
                    CbTechnology.Items.Add(item);
                    if (code == selector.ToString()) CbTechnology.SelectedItem = item;
                }
            } finally { suppressingEvents = false; }
        }

        UIElement BuildSourcePanel() {
            var sp = new StackPanel();
            sp.Children.Add(Sec("Standard Segnale"));
            CbSignal = new ComboBox();
            CbSignal.Items.Add("SDR · Rec.709 (8 bit)");
            CbSignal.Items.Add("HDR10 · PQ ST.2084 / BT.2020 (10 bit)");
            CbSignal.Items.Add("HLG · ITU-R BT.2100-2 / BT.2020 (10 bit)");
            CbSignal.SelectedIndex = 0;
            CbSignal.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                SignalStandard std = (SignalStandard)Math.Max(0, Math.Min(2, CbSignal.SelectedIndex));
                if (cfg.Standard != std) {
                    cfg.Standard = std;
                    UpdateSourceVisibility();
                    if (OnSetupChanged != null) OnSetupChanged();
                }
            };
            sp.Children.Add(CbSignal);

            sp.Children.Add(Sec("Generatore Pattern"));
            CbPatternSource = new ComboBox();
            CbPatternSource.Items.Add("HDMI DirectX 11 (GPU locale)");
            CbPatternSource.Items.Add("DLNA Live MPEG-TS (LAN · HEVC 10-bit)");
            CbPatternSource.SelectedIndex = 0;
            CbPatternSource.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                PatternSourceKind src = CbPatternSource.SelectedIndex == 1 ? PatternSourceKind.Dlna : PatternSourceKind.Dx11;
                if (cfg.PatternSource != src) {
                    cfg.PatternSource = src;
                    UpdateSourceVisibility();
                    if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
                    if (OnSetupChanged != null) OnSetupChanged();
                }
            };
            sp.Children.Add(CbPatternSource);

            TxtSourceWarning = new TextBlock {
                Text = "⚠ HLG non è supportato su HDMI DX11 locale: selezionare DLNA Live MPEG-TS per misure o AutoCal su TV reale.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Foreground = StudioTheme.Warn,
                Margin = new Thickness(0, 4, 0, 2),
                Visibility = Visibility.Collapsed
            };
            sp.Children.Add(TxtSourceWarning);

            SpDx11Section = new StackPanel();
            SpDx11Section.Children.Add(Sec("Uscita HDMI (DirectX 11)"));
            var dRow = new DockPanel();
            var bRef = new Button { Content = "↻", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Aggiorna schermi" };
            bRef.Click += (s, e) => { if (OnRefreshDisplays != null) OnRefreshDisplays(); };
            DockPanel.SetDock(bRef, Dock.Right);
            dRow.Children.Add(bRef);
            CbDisplay = new ComboBox();
            CbDisplay.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                var it = CbDisplay.SelectedItem as ComboBoxItem;
                if (it != null && it.Tag is string && cfg.Panel != (string)it.Tag) {
                    cfg.Panel = (string)it.Tag;
                    if (OnSetupChanged != null) OnSetupChanged();
                }
            };
            dRow.Children.Add(CbDisplay);
            SpDx11Section.Children.Add(dRow);

            SpDx11Section.Children.Add(Lbl("Range Livelli Buffer"));
            CbRange = new ComboBox();
            CbRange.Items.Add("RGB Full (0–255 / 0–1023)");
            CbRange.Items.Add("RGB Limited Passthrough (16–235 / 64–940)");
            CbRange.Items.Add("RGB Limited DXGI Studio");
            CbRange.SelectedIndex = 0;
            CbRange.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                cfg.Limited = CbRange.SelectedIndex != 0;
                cfg.LimitedPassthrough = CbRange.SelectedIndex == 1;
                if (OnSetupChanged != null) OnSetupChanged();
            };
            SpDx11Section.Children.Add(CbRange);

            SpDx11Section.Children.Add(Sec("Integrità Segnale (API Windows)"));
            var bAudit = new Button { Content = "Verifica RGB 4:4:4 / LUT / ICC", Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Stretch };
            bAudit.Click += (s, e) => { if (OnSignalAudit != null) OnSignalAudit(); };
            SpDx11Section.Children.Add(bAudit);

            SpSignalAudit = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            SpDx11Section.Children.Add(SpSignalAudit);

            ChkTempLinearLut = new CheckBox {
                Content = "LUT GPU 1:1 temporanea (solo SDR)",
                IsChecked = false,
                Margin = new Thickness(0, 2, 0, 6),
                ToolTip = "Opzionale (solo SDR, mai in HDR): salva la LUT GPU corrente su disco (gpu-lut-recovery.json), imposta una ramp 1:1 fail-closed con verifica prima e dopo ogni singola replica e ripristino verificato via readback. Se disattiva, D65Cal monitora comunque la stabilità della LUT di sistema rispetto alla baseline di sessione."
            };
            ChkTempLinearLut.Checked += (s, e) => { if (!suppressingEvents) cfg.TempLinearLutSdr = true; };
            ChkTempLinearLut.Unchecked += (s, e) => { if (!suppressingEvents) cfg.TempLinearLutSdr = false; };
            SpDx11Section.Children.Add(ChkTempLinearLut);

            var visRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            var b444 = new Button { Content = "Test 4:4:4 (1px)", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Pattern DirectX 11 bit-exact a 1 pixel per verificare RGB 4:4:4 e Nitidezza=0 (ESC o click chiude)" };
            b444.Click += (s, e) => { if (OnTestChroma444 != null) OnTestChroma444(); };
            var bClip = new Button { Content = "Test Clipping (0–255)", ToolTip = "Barre near-black (0..32) e near-white (224..255) per verificare Full vs Limited (ESC o click chiude)" };
            bClip.Click += (s, e) => { if (OnTestClipping != null) OnTestClipping(); };
            visRow.Children.Add(b444); visRow.Children.Add(bClip);
            SpDx11Section.Children.Add(visRow);
            sp.Children.Add(SpDx11Section);

            SpDlnaSection = new StackPanel { Visibility = Visibility.Collapsed };
            SpDlnaSection.Children.Add(Sec("DLNA Live MPEG-TS (LAN · HEVC Main10)"));
            SpDlnaSection.Children.Add(Lbl("IP TV DLNA (vuoto = usa IP Samsung Remote)"));
            TbDlnaIp = new TextBox { Text = "", FontFamily = StudioTheme.MonoFontFamily, FontSize = 12 };
            SpDlnaSection.Children.Add(TbDlnaIp);

            var dg = TwoCol(2);
            TbDlnaPort = AddNum(dg, 0, 0, "Porta HTTP", "8765");
            TbDlnaOsdSettle = AddNum(dg, 0, 1, "Settle OSD (ms)", "4000");
            TbDlnaRelTimeMargin = AddNum(dg, 1, 0, "Margine RelTime (ms)", "500");
            TbDlnaFallbackBuffer = AddNum(dg, 1, 1, "Buffer fallback (ms)", "4000");
            SpDlnaSection.Children.Add(dg);

            SpDlnaSection.Children.Add(Lbl("Segnalazione HLG HEVC"));
            CbDlnaHlgSignaling = new ComboBox();
            CbDlnaHlgSignaling.Items.Add("VUI ARIB STD-B67 (BT.2100 standard)");
            CbDlnaHlgSignaling.Items.Add("DVB Compat + ATC SEI 18");
            CbDlnaHlgSignaling.SelectedIndex = 0;
            CbDlnaHlgSignaling.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                cfg.DlnaHlgSignaling = CbDlnaHlgSignaling.SelectedIndex == 1
                    ? HlgSignalingMode.DvbCompatAtcSei : HlgSignalingMode.VuiAribStdB67;
                if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
            };
            SpDlnaSection.Children.Add(CbDlnaHlgSignaling);

            SpDlnaSection.Children.Add(Lbl("Percorso ffmpeg (vuoto = auto)"));
            TbFfmpegPath = new TextBox { Text = "", FontFamily = StudioTheme.MonoFontFamily, FontSize = 11.5 };
            SpDlnaSection.Children.Add(TbFfmpegPath);

            BtnTestDlna = new Button {
                Content = "Test DLNA (solo pattern)",
                Margin = new Thickness(0, 7, 0, 2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ToolTip = "Invia un pattern di riferimento al TV via DLNA per ~10 s senza usare la sonda né scrivere controlli immagine."
            };
            BtnTestDlna.Click += (s, e) => { if (OnTestDlnaPattern != null) OnTestDlnaPattern(); };
            SpDlnaSection.Children.Add(BtnTestDlna);
            sp.Children.Add(SpDlnaSection);

            sp.Children.Add(Sec("Geometria Finestra & Sfondo"));
            sp.Children.Add(Lbl("Dimensione finestra"));
            CbWindowSize = new ComboBox();
            CbWindowSize.Items.Add("2%");
            CbWindowSize.Items.Add("5%");
            CbWindowSize.Items.Add("10% (std)");
            CbWindowSize.Items.Add("18%");
            CbWindowSize.Items.Add("25%");
            CbWindowSize.Items.Add("50%");
            CbWindowSize.Items.Add("100%");
            CbWindowSize.Items.Add("Personalizzata");
            CbWindowSize.SelectedIndex = 2;
            CbWindowSize.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                if (CbWindowSize.SelectedIndex >= 0 && CbWindowSize.SelectedIndex < WindowSizePresets.Length) {
                    int area = WindowSizePresets[CbWindowSize.SelectedIndex];
                    suppressingEvents = true;
                    try { TbArea.Text = area.ToString(CultureInfo.InvariantCulture); }
                    finally { suppressingEvents = false; }
                    cfg.Area = area;
                    if (OnSetupChanged != null) OnSetupChanged();
                }
            };
            sp.Children.Add(CbWindowSize);

            sp.Children.Add(Lbl("Modalità sfondo"));
            CbBgMode = new ComboBox();
            CbBgMode.Items.Add("Nero (Black)");
            CbBgMode.Items.Add("Sfondo fisso (FixedSurround)");
            CbBgMode.Items.Add("APL segnale costante (IEC 62977)");
            CbBgMode.Items.Add("APL lineare costante (fisico)");
            CbBgMode.SelectedIndex = 0;
            CbBgMode.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                cfg.BackgroundMode = (PatternBackgroundMode)Math.Max(0, Math.Min(3, CbBgMode.SelectedIndex));
                cfg.Constant = cfg.BackgroundMode == PatternBackgroundMode.ConstantAplSignal
                    || cfg.BackgroundMode == PatternBackgroundMode.ConstantAplLinear;
                if (ChkConstApl != null) ChkConstApl.IsChecked = cfg.Constant;
                if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
                if (OnSetupChanged != null) OnSetupChanged();
            };
            sp.Children.Add(CbBgMode);

            var g = TwoCol(2);
            TbArea = AddNum(g, 0, 0, "Finestra (%)", "10");
            TbBg = AddNum(g, 0, 1, "Sfondo (%)", "0");
            TbApl = AddNum(g, 1, 0, "APL (%)", "20");
            sp.Children.Add(g);
            ChkConstApl = new CheckBox { Content = "APL di segnale costante", Visibility = Visibility.Collapsed };
            sp.Children.Add(ChkConstApl);
            ChkWindowBorderGuard = new CheckBox {
                Content = "Bordo nero guardia 16 px (su sfondo > 0)",
                IsChecked = false,
                Margin = new Thickness(0, 2, 0, 2),
                ToolTip = "Disegna un bordo nero di 16 px attorno alla finestra di misura quando lo sfondo è > 0 per ridurre flare/halo ottico."
            };
            ChkWindowBorderGuard.Checked += (s, e) => {
                if (suppressingEvents) return;
                cfg.WindowBorderGuard = true;
                if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
                if (OnSetupChanged != null) OnSetupChanged();
            };
            ChkWindowBorderGuard.Unchecked += (s, e) => {
                if (suppressingEvents) return;
                cfg.WindowBorderGuard = false;
                if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
                if (OnSetupChanged != null) OnSetupChanged();
            };
            sp.Children.Add(ChkWindowBorderGuard);

            var bApplySrc = new Button { Content = "Applica Sorgente", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            bApplySrc.Click += (s, e) => ApplyNumericFields();
            sp.Children.Add(bApplySrc);

            sp.Children.Add(Sec("Generatore Manuale RGB"));
            var mRow = new StackPanel { Orientation = Orientation.Horizontal };
            TbManR = new TextBox { Text = "128", Width = 54, Margin = new Thickness(0, 0, 5, 0) };
            TbManG = new TextBox { Text = "128", Width = 54, Margin = new Thickness(0, 0, 5, 0) };
            TbManB = new TextBox { Text = "128", Width = 54, Margin = new Thickness(0, 0, 6, 0) };
            var bMan = new Button { Content = "Misura" };
            bMan.Click += (s, e) => {
                int r, gv, b;
                int max = cfg.Hdr ? 1023 : 255;
                if (!int.TryParse(TbManR.Text, out r) || !int.TryParse(TbManG.Text, out gv) || !int.TryParse(TbManB.Text, out b)
                    || r < 0 || gv < 0 || b < 0 || r > max || gv > max || b > max) {
                    MessageBox.Show("Servono tre codici interi tra 0 e " + max + ".", "RGB");
                    return;
                }
                if (OnManualRgb != null) OnManualRgb(new V(r, gv, b));
            };
            mRow.Children.Add(TbManR); mRow.Children.Add(TbManG); mRow.Children.Add(TbManB); mRow.Children.Add(bMan);
            sp.Children.Add(mRow);
            return sp;
        }

        UIElement BuildDisplayPanel() {
            var sp = new StackPanel();
            sp.Children.Add(Sec("Samsung IP Remote (Porta 1516)"));
            sp.Children.Add(Lbl("Indirizzo IPv4 LAN del TV"));
            TbTvIp = new TextBox { Text = LocalPrefs.Load().TvIp, FontFamily = StudioTheme.MonoFontFamily, FontSize = 12.5 };
            sp.Children.Add(TbTvIp);

            var r1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
            BtnTvVerify = new Button { Content = "Verifica", Margin = new Thickness(0, 0, 6, 0) };
            BtnTvVerify.Click += (s, e) => { if (OnTvVerify != null) OnTvVerify(); };
            BtnTvPair = new Button { Content = "Associa e Leggi", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 0, 6, 0) };
            BtnTvPair.Click += (s, e) => { if (OnTvPair != null) OnTvPair(); };
            BtnTvRead = new Button { Content = "Rileggi", IsEnabled = false };
            BtnTvRead.Click += (s, e) => { if (OnTvRead != null) OnTvRead(); };
            r1.Children.Add(BtnTvVerify); r1.Children.Add(BtnTvPair); r1.Children.Add(BtnTvRead);
            sp.Children.Add(r1);

            TxtTvStatus = new TextBlock { Text = "Non associato.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 6) };
            TxtTvStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            sp.Children.Add(TxtTvStatus);

            sp.Children.Add(Sec("Griglia 20pt / CMS & Backup Integrale"));
            BtnTvFullGrids = new Button { Content = "Leggi tutti i 20 punti WB & CMS", IsEnabled = false, Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Stretch };
            BtnTvFullGrids.Click += (s, e) => { if (OnTvReadFullGrids != null) OnTvReadFullGrids(); };
            BtnTvBackup = new Button { Content = "Crea Backup Completo (SHA-256)", Style = (Style)Resources["PrimaryButton"], IsEnabled = false, Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Stretch };
            BtnTvBackup.Click += (s, e) => { if (OnTvBackup != null) OnTvBackup(); };
            sp.Children.Add(BtnTvFullGrids);
            sp.Children.Add(BtnTvBackup);

            sp.Children.Add(Sec("Scrittura Verificata & Ripristino"));
            var r2 = new WrapPanel();
            BtnTvUnlock = new Button { Content = "Sblocca Scrittura", Style = (Style)Resources["WarnButton"], IsEnabled = false, Margin = new Thickness(0, 0, 6, 6) };
            BtnTvUnlock.Click += (s, e) => { if (OnTvToggleUnlock != null) OnTvToggleUnlock(); };
            BtnTvTestWrite = new Button { Content = "Test ±1 Backlight", IsEnabled = false, Margin = new Thickness(0, 0, 6, 6) };
            BtnTvTestWrite.Click += (s, e) => { if (OnTvTestWrite != null) OnTvTestWrite(); };
            BtnTvRestore = new Button { Content = "Ripristina Backup", Style = (Style)Resources["DangerButton"], IsEnabled = false, Margin = new Thickness(0, 0, 6, 6) };
            BtnTvRestore.Click += (s, e) => { if (OnTvRestore != null) OnTvRestore(); };
            r2.Children.Add(BtnTvUnlock); r2.Children.Add(BtnTvTestWrite); r2.Children.Add(BtnTvRestore);
            sp.Children.Add(r2);

            TxtTvSafety = new TextBlock { Text = "Sola lettura · nessuna modifica ai parametri immagine (il Backup Completo naviga e ripristina i soli selettori WB20/CMS).", TextWrapping = TextWrapping.Wrap, FontSize = 11.5 };
            TxtTvSafety.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            sp.Children.Add(TxtTvSafety);

            sp.Children.Add(Sec("Audit Impostazioni Q90T"));
            SpTvAudit = new StackPanel();
            sp.Children.Add(SpTvAudit);
            return sp;
        }

        UIElement BuildDdcPanel() {
            var sp = new StackPanel();
            TxtDdcMode = new TextBlock { Text = "Destinazione: Simulatore VirtualTv", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
            TxtDdcMode.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            sp.Children.Add(TxtDdcMode);

            SpDdcBody = new StackPanel();
            sp.Children.Add(SpDdcBody);
            return sp;
        }

        public void RebuildDdcControls() {
            if (!panels[3].IsEnabled) return;
            SpDdcBody.Children.Clear();
            var tv = GetTvClient != null ? GetTvClient() : null;
            bool real = tv != null && tv.IsPaired && tv.WriteUnlocked && cfg.Hardware && !cfg.PatternOnly;
            string expectedSig = cfg.IsHlg ? "HLG" : (cfg.IsHdr10 ? "HDR10" : "SDR");
            if (cfg.Hardware && (!real || tv.LastSnapshot == null || tv.LastSnapshot.SignalMode != expectedSig)) {
                TxtDdcMode.Text = "DDC bloccato · verificare sonda, sblocco e segnale TV.";
                return;
            }
            TxtDdcMode.Text = real ? "DDC Attivo: Samsung Q90T (" + tv.Ip + ")" : "DDC Attivo: Simulatore VirtualTv";
            var simVals = GetSimValues != null ? GetSimValues() : new int[26];
            var tvVals = (tv != null && tv.LastSnapshot != null) ? tv.LastSnapshot.Values : new Dictionary<string, string>();
            if (real && (tv.LastSnapshot == null || !tv.LastSnapshot.ContextVerified)) {
                SpDdcBody.Children.Add(Sec("Rileggere il TV prima di regolare i controlli."));
                return;
            }

            Action<string, int, int, int, Action<int>> addRow = (name, cur, min, max, onSet) => {
                var g = new Grid { Margin = new Thickness(0, 2, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock { Text = name, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                var val = new TextBlock { Text = cur.ToString(CultureInfo.InvariantCulture), FontFamily = StudioTheme.MonoFontFamily, FontWeight = FontWeights.Bold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (int d in new[] { -3, -1, 1, 3 }) {
                    int delta = d;
                    var b = new Button { Content = delta > 0 ? "+" + delta : delta.ToString(CultureInfo.InvariantCulture), Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(1, 0, 1, 0) };
                    b.Click += (s, e) => {
                        int nxt = Math.Max(min, Math.Min(max, cur + delta));
                        if (nxt != cur) onSet(nxt);
                    };
                    btns.Children.Add(b);
                }
                Grid.SetColumn(lbl, 0); Grid.SetColumn(val, 1); Grid.SetColumn(btns, 2);
                g.Children.Add(lbl); g.Children.Add(val); g.Children.Add(btns);
                SpDdcBody.Children.Add(g);
            };

            Action<string, string> addTv = (label, key) => {
                string raw;
                int current;
                var spec = SamsungProtocol.FindSpec(key);
                if (tvVals.TryGetValue(key, out raw) && int.TryParse(raw, out current) && current >= spec.Min && current <= spec.Max)
                    addRow(label, current, spec.Min, spec.Max, v => OnDdcTvWrite(null, key, v, current));
                else SpDdcBody.Children.Add(Sec(label + " · non disponibile"));
            };
            SpDdcBody.Children.Add(Sec("Luminanza & EOTF"));
            if (real) {
                addTv("Backlight", "backlight");
                addTv("Shadow Detail", "brightness");
                string gk = cfg.IsHlg ? "gamma.HLG" : (cfg.IsHdr10 ? "gamma.ST2084" : "gamma.BT1886");
                addTv(cfg.IsHlg ? "HLG" : (cfg.IsHdr10 ? "ST.2084" : "BT.1886"), gk);
            } else {
                addRow("EOTF / Gamma", simVals[6], -3, 3, v => OnDdcSimWrite(6, v));
                addRow("Shadow Detail", simVals[7], -5, 5, v => OnDdcSimWrite(7, v));
            }

            SpDdcBody.Children.Add(Sec("White Balance · 2 Punti"));
            string[] wb2 = { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset" };
            for (int i = 0; i < 6; i++) {
                int idx = i; string k = wb2[i];
                if (real) addTv(k, k);
                else addRow(k, simVals[idx], -12, 12, v => OnDdcSimWrite(idx, v));
            }

            SpDdcBody.Children.Add(Sec("CMS · 6 Assi"));
            string mode, axis;
            if (real && (!tvVals.TryGetValue("colorSpace", out mode) || !string.Equals(mode, "Custom", StringComparison.OrdinalIgnoreCase))) {
                SpDdcBody.Children.Add(Sec("CMS inattivo. Selezionare Custom sul TV e rileggere."));
                return;
            }
            int selected = CbDdcCmsAxis != null ? CbDdcCmsAxis.SelectedIndex : 0;
            var axes = SamsungProtocol.FindSpec("colorSpace.Color").AllowedValues;
            if (real) selected = tvVals.TryGetValue("colorSpace.Color", out axis) ?
                Array.FindIndex(axes, a => string.Equals(a, axis, StringComparison.OrdinalIgnoreCase)) : -1;
            var combo = CbDdcCmsAxis = new ComboBox { ItemsSource = axes, SelectedIndex = selected };
            combo.SelectionChanged += (s, e) => {
                if (combo.SelectedIndex < 0) return;
                if (real) OnDdcTvWrite((string)combo.SelectedItem, null, 0, 0);
                else RebuildDdcControls();
            };
            SpDdcBody.Children.Add(combo);
            if (selected < 0) return;
            string selectedAxis = axes[selected];
            int[] rgb = null;
            if (real && (!tv.LastSnapshot.CmsGrid.TryGetValue(selectedAxis, out rgb) || rgb == null ||
                rgb.Length != 3 || rgb.Any(v => v < 0 || v > 100))) {
                SpDdcBody.Children.Add(Sec("RGB non disponibili. Rileggere il TV."));
                return;
            }
            string[] cmsCh = { "Red", "Green", "Blue" };
            for (int c = 0; c < 3; c++) {
                int ch = c; int sIdx = 8 + selected * 3 + ch;
                if (real) addRow("CMS " + cmsCh[ch], rgb[ch], 0, 100,
                    v => OnDdcTvWrite(selectedAxis, "colorSpace." + cmsCh[ch], v, rgb[ch]));
                else addRow("CMS " + cmsCh[ch], simVals[sIdx], -12, 12, v => OnDdcSimWrite(sIdx, v));
            }
        }

        UIElement BuildTargetsPanel() {
            var sp = new StackPanel();
            sp.Children.Add(Sec("Target SDR & Gamma"));
            CbGamma = new ComboBox();
            CbGamma.Items.Add("BT.1886 (Riferimento TV)");
            CbGamma.Items.Add("Gamma 1.8");
            CbGamma.Items.Add("Gamma 2.0");
            CbGamma.Items.Add("Gamma 2.2 (Stanza luminosa)");
            CbGamma.Items.Add("Gamma 2.4 (Stanza buia)");
            CbGamma.Items.Add("Gamma 2.6");
            CbGamma.Items.Add("Personalizzato (1.60–3.00)");
            CbGamma.SelectedIndex = 0;
            CbGamma.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                UpdateCustomGammaVisibility();
                CommitGammaSelection();
            };
            sp.Children.Add(CbGamma);

            SpCustomGamma = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 2), Visibility = Visibility.Collapsed };
            var lCust = new TextBlock { Text = "Esponente", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            lCust.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            var bStepDown = new Button { Content = "−0.01", Padding = new Thickness(6, 2, 6, 2), FontSize = 10.5, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Riduci gamma di 0.01" };
            TbCustomGamma = new TextBox {
                Text = LastCustomGamma.ToString("F2", CultureInfo.InvariantCulture),
                Width = 64,
                FontFamily = StudioTheme.MonoFontFamily,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = "Gamma potenza SDR personalizzato tra 1.60 e 3.00 (precisione 0.01, es. 1.95 o 2.15). Premi Invio o Applica Target."
            };
            var bStepUp = new Button { Content = "+0.01", Padding = new Thickness(6, 2, 6, 2), FontSize = 10.5, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Aumenta gamma di 0.01" };
            bStepDown.Click += (s, e) => StepCustomGamma(-0.01);
            bStepUp.Click += (s, e) => StepCustomGamma(0.01);
            TbCustomGamma.KeyDown += (s, e) => {
                if (e.Key == System.Windows.Input.Key.Enter) {
                    e.Handled = true;
                    CommitGammaSelection();
                }
            };
            TbCustomGamma.LostFocus += (s, e) => {
                if (!suppressingEvents && CbGamma.SelectedIndex == 6) CommitGammaSelection();
            };
            SpCustomGamma.Children.Add(lCust);
            SpCustomGamma.Children.Add(bStepDown);
            SpCustomGamma.Children.Add(TbCustomGamma);
            SpCustomGamma.Children.Add(bStepUp);
            sp.Children.Add(SpCustomGamma);

            var g1 = TwoCol();
            TbWhite = AddNum(g1, 0, 0, "Bianco SDR (nit)", "100");
            TbBlack = AddNum(g1, 0, 1, "Nero BT.1886", "0.01");
            TbBlack.ToolTip = "Riferimento in Absolute Y e con nero manuale. In gamma potenza pura vale Y = W · V^γ.";
            sp.Children.Add(g1);

            ChkRelativeSdr = new CheckBox { Content = "SDR Relative Y (ancora W/B reali)", IsChecked = true, Margin = new Thickness(0, 2, 0, 3), ToolTip = "Scala BT.1886 e ΔE2000 al bianco 100% e nero 0% misurati sul TV (come HCFR). In HDR10 il PQ è sempre Absolute Y." };
            ChkRelativeSdr.Checked += (s, e) => { if (!suppressingEvents) { cfg.RelativeSdr = true; UpdateAnchorLabel(); if (OnSetupChanged != null) OnSetupChanged(); } };
            ChkRelativeSdr.Unchecked += (s, e) => { if (!suppressingEvents) { cfg.RelativeSdr = false; UpdateAnchorLabel(); if (OnSetupChanged != null) OnSetupChanged(); } };
            sp.Children.Add(ChkRelativeSdr);
            ChkManualBlack = new CheckBox {
                Content = "Nero manuale in Relative Y (0 ammesso)",
                ToolTip = "Disattivato: BT.1886 usa il nero misurato anche sotto soglia. Attivato: usa il campo Nero BT.1886. Confermare con Applica.",
                Margin = new Thickness(0, 0, 0, 5)
            };
            sp.Children.Add(ChkManualBlack);

            TxtSdrAnchor = new TextBlock { Text = "Ancoraggio W/B: automatico alla prima serie", FontSize = 10.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
            TxtSdrAnchor.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            sp.Children.Add(TxtSdrAnchor);

            var wbRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            var bAnchor = new Button { Content = "Misura W/B", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            bAnchor.Click += (s, e) => { if (OnMeasureSdrAnchor != null) OnMeasureSdrAnchor(); };
            var bClrAnchor = new Button { Content = "Reset W/B", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            bClrAnchor.Click += (s, e) => { cfg.ClearSdrAnchor(); UpdateAnchorLabel(); if (OnAnchorReset != null) OnAnchorReset(); };
            wbRow.Children.Add(bAnchor); wbRow.Children.Add(bClrAnchor);
            sp.Children.Add(wbRow);

            sp.Children.Add(Sec("HDR10 · Bianco Diffuso & Metadati"));
            CbHdrDiffuse = new ComboBox { Margin = new Thickness(0, 0, 0, 4) };
            CbHdrDiffuse.Items.Add("100 nit · 50.8% PQ (Conservativo Spyder5)");
            CbHdrDiffuse.Items.Add("203 nit · 58.0% PQ (Standard ITU-R BT.2408)");
            CbHdrDiffuse.SelectedIndex = 0;
            CbHdrDiffuse.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                cfg.HdrDiffuseWhite = CbHdrDiffuse.SelectedIndex == 1 ? 203.0 : 100.0;
                if (OnSetupChanged != null) OnSetupChanged();
            };
            sp.Children.Add(CbHdrDiffuse);

            var g2 = TwoCol(2);
            TbMaster = AddNum(g2, 0, 0, "Master (nit)", "1000");
            TbCll = AddNum(g2, 0, 1, "MaxCLL", "1000");
            TbFall = AddNum(g2, 1, 0, "MaxFALL", "400");
            TbHdrKnee = AddNum(g2, 1, 1, "Roll-Off (nit)", "500");
            sp.Children.Add(g2);

            var pRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            Action<int, int, int, Button> applyPreset = (m, cll, fall, btn) => {
                btn.Click += (s, e) => {
                    cfg.Master = m; cfg.CLL = cll; cfg.Fall = fall;
                    TbMaster.Text = m.ToString(CultureInfo.InvariantCulture);
                    TbCll.Text = cll.ToString(CultureInfo.InvariantCulture);
                    TbFall.Text = fall.ToString(CultureInfo.InvariantCulture);
                    if (OnSetupChanged != null) OnSetupChanged();
                };
            };
            BtnHdrPreset1000 = new Button { Content = "1000n", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) };
            BtnHdrPreset4000 = new Button { Content = "4000n", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) };
            BtnHdrPreset10000 = new Button { Content = "10000n", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) };
            applyPreset(1000, 1000, 400, BtnHdrPreset1000);
            applyPreset(4000, 4000, 400, BtnHdrPreset4000);
            applyPreset(10000, 10000, 400, BtnHdrPreset10000);
            pRow.Children.Add(BtnHdrPreset1000);
            pRow.Children.Add(BtnHdrPreset4000);
            pRow.Children.Add(BtnHdrPreset10000);
            sp.Children.Add(pRow);

            BtnDiscoveryHdr10 = new Button {
                Content = "Discovery HDR10 (0 scritture)",
                Margin = new Thickness(0, 2, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ToolTip = "Rileva picco reale e ginocchio di roll-off PQ senza modificare controlli sul TV."
            };
            BtnDiscoveryHdr10.Click += (s, e) => {
                if (cfg.Standard != SignalStandard.Hdr10) {
                    MessageBox.Show("Selezionare HDR10 in Source prima di avviare Discovery HDR10.", "Discovery HDR10");
                    return;
                }
                if (OnRunDiscovery != null) OnRunDiscovery();
            };
            sp.Children.Add(BtnDiscoveryHdr10);

            sp.Children.Add(Sec("HLG · ITU-R BT.2100-2"));
            var gh = TwoCol(1);
            TbHlgNominalPeak = AddNum(gh, 0, 0, "Lw nominale (nit)", "1000");
            TbHlgGammaOverride = AddNum(gh, 0, 1, "γ manuale (0.8–2.0)", "1.20");
            sp.Children.Add(gh);

            ChkHlgAutoGamma = new CheckBox {
                Content = "γ sistema automatico da Lw (BT.2100-2)",
                IsChecked = true,
                Margin = new Thickness(0, 2, 0, 4)
            };
            ChkHlgAutoGamma.Checked += (s, e) => {
                if (suppressingEvents) return;
                cfg.HlgAutoGamma = true;
                if (TbHlgGammaOverride != null) TbHlgGammaOverride.IsEnabled = false;
                UpdateAnchorLabel();
                if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
                if (OnSetupChanged != null) OnSetupChanged();
            };
            ChkHlgAutoGamma.Unchecked += (s, e) => {
                if (suppressingEvents) return;
                cfg.HlgAutoGamma = false;
                if (TbHlgGammaOverride != null) TbHlgGammaOverride.IsEnabled = true;
                UpdateAnchorLabel();
                if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
                if (OnSetupChanged != null) OnSetupChanged();
            };
            sp.Children.Add(ChkHlgAutoGamma);

            TxtHlgAnchor = new TextBlock {
                Text = "Ancora HLG: usa Lw nominale fino a misura",
                FontSize = 10.8,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            TxtHlgAnchor.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            sp.Children.Add(TxtHlgAnchor);

            BtnDiscoveryHlg = new Button {
                Content = "Discovery HLG (0 scritture)",
                Margin = new Thickness(0, 2, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ToolTip = "Rileva picco Lw, nero Lb, γ empirico e diffuso 75% HLG senza modificare controlli sul TV."
            };
            BtnDiscoveryHlg.Click += (s, e) => {
                if (cfg.Standard != SignalStandard.Hlg) {
                    MessageBox.Show("Selezionare HLG in Source prima di avviare Discovery HLG.", "Discovery HLG");
                    return;
                }
                if (OnRunDiscovery != null) OnRunDiscovery();
            };
            sp.Children.Add(BtnDiscoveryHlg);

            var hlgRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            BtnMeasureHlgAnchor = new Button { Content = "Misura Lw/Lb", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            BtnMeasureHlgAnchor.Click += (s, e) => { if (OnMeasureHlgAnchor != null) OnMeasureHlgAnchor(); };
            BtnClearHlgAnchor = new Button { Content = "Reset Lw/Lb", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            BtnClearHlgAnchor.Click += (s, e) => { cfg.ClearHlgAnchor(); UpdateAnchorLabel(); if (OnAnchorReset != null) OnAnchorReset(); };
            hlgRow.Children.Add(BtnMeasureHlgAnchor);
            hlgRow.Children.Add(BtnClearHlgAnchor);
            sp.Children.Add(hlgRow);

            sp.Children.Add(Sec("Acquisizione, Basse Luci (LLH) & Soglie"));
            sp.Children.Add(Lbl("Strategia di acquisizione serie"));
            CbStrategy = new ComboBox {
                Margin = new Thickness(0, 0, 0, 4),
                ToolTip = "Adattiva HCFR+ (consigliata): 1–5 letture guidate dalla luminanza Y reale.\nVeloce 1:1: 1 lettura per patch senza retry.\nRigorosa/Laboratorio: repliche fisse + controllo stabilità stretto.\nNota: AutoCal usa sempre verifica multi-lettura rigorosa."
            };
            CbStrategy.Items.Add("Adattiva HCFR+ (Consigliata)");
            CbStrategy.Items.Add("Veloce 1:1 (HCFR base)");
            CbStrategy.Items.Add("Rigorosa / Laboratorio");
            CbStrategy.SelectedIndex = 0;
            CbStrategy.SelectionChanged += (s, e) => {
                if (suppressingEvents) return;
                cfg.Strategy = CbStrategy.SelectedIndex == 1 ? AcquisitionStrategy.Fast1x
                    : (CbStrategy.SelectedIndex == 2 ? AcquisitionStrategy.StrictLab : AcquisitionStrategy.AdaptiveHcfr);
                if (OnSetupChanged != null) OnSetupChanged();
            };
            sp.Children.Add(CbStrategy);

            ChkRetryInstable = new CheckBox {
                Content = "Retry automatico su instabilità (serie)",
                IsChecked = true,
                Margin = new Thickness(0, 2, 0, 4),
                ToolTip = "Se attivo, ripete fino a 2 volte i patch con σY o rumore cromatico fuori soglia (non ripete su Nero < 0.5 nit con Y stabile)."
            };
            ChkRetryInstable.Checked += (s, e) => { if (!suppressingEvents) cfg.RetryOnInstability = true; };
            ChkRetryInstable.Unchecked += (s, e) => { if (!suppressingEvents) cfg.RetryOnInstability = false; };
            sp.Children.Add(ChkRetryInstable);

            var g3 = TwoCol(4);
            TbDelay = AddNum(g3, 0, 0, "Attesa (ms)", "1200");
            TbRepeat = AddNum(g3, 0, 1, "Repliche chiaro", "3");
            TbDarkRepeat = AddNum(g3, 1, 0, "Repliche scuro (LLH)", "5");
            TbDarkThreshold = AddNum(g3, 1, 1, "Soglia scuro (nit)", "5");
            TbFloor = AddNum(g3, 2, 0, "Soglia bassa", "0.1");
            TbCeiling = AddNum(g3, 2, 1, "Soglia alta", "200");
            TbCeiling.ToolTip = "Limite esclusivo per replica in nit. Con Spyder 2024 in HDR il valore automatico è 3000. Una modifica manuale vale anche cambiando modalità.";
            TbLimit = AddNum(g3, 3, 0, "Max prove Auto", "180");
            TbPatchTimeout = AddNum(g3, 3, 1, "Timeout patch (s)", "90");
            TbDarkRepeat.ToolTip = "Low Light Handler: numero di repliche mediate automaticamente in XYZ sui patch scuri in modalità Rigorosa e nell'ancoraggio Nero 0%.";
            TbDarkThreshold.ToolTip = "Soglia in nit sotto la quale si attiva il Low Light Handler in modalità Rigorosa (default 5 nit per Spyder5; 1–2 nit per i1Display Pro; 0 = disattivo).";
            TbPatchTimeout.ToolTip = "Limite temporale complessivo (in secondi) per singolo patch incluse repliche e retry (default 90 s).";
            sp.Children.Add(g3);

            sp.Children.Add(Sec("Contesto & Note Sessione"));
            var g4 = TwoCol();
            TbInput = AddNum(g4, 0, 0, "Ingresso", "HDMI1");
            TbMode = AddNum(g4, 0, 1, "Modalità", "Film");
            sp.Children.Add(g4);
            sp.Children.Add(Lbl("Note"));
            TbNotes = new TextBox { Text = "" };
            sp.Children.Add(TbNotes);

            BtnApplyTargets = new Button { Content = "Applica Target", Style = (Style)Resources["PrimaryButton"], Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            BtnApplyTargets.Click += (s, e) => ApplyNumericFields();
            sp.Children.Add(BtnApplyTargets);
            return sp;
        }

        public void SetSessionLocked(bool locked, bool allowDdc = false) {
            for (int i = 0; i < panels.Length; i++)
                panels[i].IsEnabled = !locked || (i == 3 && allowDdc);
            SpDdcBody.IsEnabled = !locked || allowDdc;
            if (ActiveTab == DrawerTab.Ddc && panels[3].IsEnabled) RebuildDdcControls();
            bool en = !locked;
            if (CbGamma != null) CbGamma.IsEnabled = en;
            if (SpCustomGamma != null) SpCustomGamma.IsEnabled = en;
            if (BtnApplyTargets != null) BtnApplyTargets.IsEnabled = en;
            if (BtnTestDlna != null) BtnTestDlna.IsEnabled = en;
            if (BtnDiscoveryHdr10 != null) BtnDiscoveryHdr10.IsEnabled = en;
            if (BtnDiscoveryHlg != null) BtnDiscoveryHlg.IsEnabled = en;
            if (BtnMeasureHlgAnchor != null) BtnMeasureHlgAnchor.IsEnabled = en;
            if (BtnClearHlgAnchor != null) BtnClearHlgAnchor.IsEnabled = en;
        }

        void UpdateSourceVisibility() {
            bool isDlna = cfg.PatternSource == PatternSourceKind.Dlna;
            if (SpDx11Section != null) SpDx11Section.Visibility = isDlna ? Visibility.Collapsed : Visibility.Visible;
            if (SpDlnaSection != null) SpDlnaSection.Visibility = isDlna ? Visibility.Visible : Visibility.Collapsed;
            if (TxtSourceWarning != null) {
                TxtSourceWarning.Visibility = (cfg.IsHlg && !isDlna) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        static Grid TwoCol(int rowCount = 3) {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < rowCount; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            return g;
        }

        static TextBox AddNum(Grid g, int row, int col, string label, string val) {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            var l = new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 0, 0, 2) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            var tb = new TextBox { Text = val };
            sp.Children.Add(l); sp.Children.Add(tb);
            Grid.SetRow(sp, row); Grid.SetColumn(sp, col == 0 ? 0 : 2);
            g.Children.Add(sp);
            return tb;
        }

        public void ShowSignalAudit(SignalAuditResult res) {
            if (SpSignalAudit == null) return;
            SpSignalAudit.Children.Clear();
            if (res == null) return;
            foreach (var item in res.Items) {
                var box = new Border { BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(7, 3, 4, 3), Margin = new Thickness(0, 0, 0, 4) };
                box.SetResourceReference(Border.BackgroundProperty, "BgCard");
                var col = item.Severity == "ok" ? StudioTheme.Good : (item.Severity == "fail" ? StudioTheme.Bad : StudioTheme.Warn);
                box.BorderBrush = col;
                var inner = new StackPanel();
                string ico = item.Severity == "ok" ? "✓ " : (item.Severity == "fail" ? "✕ " : "⚠ ");
                var hdr = new TextBlock { Text = ico + item.Check + ": " + item.Value, FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = col, TextWrapping = TextWrapping.Wrap };
                var det = new TextBlock { Text = item.Detail, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
                det.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                inner.Children.Add(hdr); inner.Children.Add(det);
                box.Child = inner;
                SpSignalAudit.Children.Add(box);
            }
        }

        void UpdateCustomGammaVisibility() {
            if (SpCustomGamma != null) {
                SpCustomGamma.Visibility = CbGamma != null && CbGamma.SelectedIndex == 6 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        double ReadGammaFromUi() {
            int idx = CbGamma != null ? CbGamma.SelectedIndex : 0;
            if (idx <= 0) return 0.0; // Distinct BT.1886 mode
            if (idx >= 1 && idx <= Setup.GammaPresets.Length) {
                return Setup.GammaPresets[idx - 1];
            }
            double parsed;
            if (TbCustomGamma != null && Setup.TryParseCustomGamma(TbCustomGamma.Text, out parsed)) {
                LastCustomGamma = parsed;
            } else {
                LastCustomGamma = Setup.ClampCustomGamma(LastCustomGamma);
            }
            if (TbCustomGamma != null) {
                TbCustomGamma.Text = LastCustomGamma.ToString("F2", CultureInfo.InvariantCulture);
            }
            return LastCustomGamma;
        }

        void StepCustomGamma(double delta) {
            double cur;
            if (TbCustomGamma == null || !Setup.TryParseCustomGamma(TbCustomGamma.Text, out cur)) cur = LastCustomGamma;
            LastCustomGamma = Setup.ClampCustomGamma(cur + delta);
            if (TbCustomGamma != null) TbCustomGamma.Text = LastCustomGamma.ToString("F2", CultureInfo.InvariantCulture);
            CommitGammaSelection();
        }

        void CommitGammaSelection() {
            double g = ReadGammaFromUi();
            cfg.Gamma = g;
            if (OnSdrGammaChanged != null) OnSdrGammaChanged(g, LastCustomGamma);
            else if (OnSetupChanged != null) OnSetupChanged();
        }

        public void SyncFromSetup() {
            suppressingEvents = true;
            try {
                RbSim.IsChecked = !cfg.Hardware;
                RbHw.IsChecked = cfg.Hardware && !cfg.PatternOnly;
                RbPattern.IsChecked = cfg.Hardware && cfg.PatternOnly;
                ChkPersistent.IsChecked = cfg.PersistentMeter;
                CbSignal.SelectedIndex = (int)cfg.Standard;
                if (CbPatternSource != null) CbPatternSource.SelectedIndex = cfg.PatternSource == PatternSourceKind.Dlna ? 1 : 0;
                if (TbDlnaIp != null) TbDlnaIp.Text = cfg.DlnaTvIp ?? "";
                if (TbDlnaPort != null) TbDlnaPort.Text = cfg.DlnaPort.ToString(CultureInfo.InvariantCulture);
                if (TbDlnaOsdSettle != null) TbDlnaOsdSettle.Text = cfg.DlnaOsdSettleMs.ToString(CultureInfo.InvariantCulture);
                if (TbDlnaRelTimeMargin != null) TbDlnaRelTimeMargin.Text = cfg.DlnaRelTimeMarginMs.ToString(CultureInfo.InvariantCulture);
                if (TbDlnaFallbackBuffer != null) TbDlnaFallbackBuffer.Text = cfg.DlnaFallbackBufferMs.ToString(CultureInfo.InvariantCulture);
                if (CbDlnaHlgSignaling != null) CbDlnaHlgSignaling.SelectedIndex = cfg.DlnaHlgSignaling == HlgSignalingMode.DvbCompatAtcSei ? 1 : 0;
                if (TbFfmpegPath != null) TbFfmpegPath.Text = cfg.FfmpegPath ?? "";
                if (CbWindowSize != null) {
                    int wIdx = Array.IndexOf(WindowSizePresets, cfg.Area);
                    CbWindowSize.SelectedIndex = wIdx >= 0 ? wIdx : WindowSizePresets.Length;
                }
                if (CbBgMode != null) CbBgMode.SelectedIndex = (int)cfg.BackgroundMode;
                if (ChkWindowBorderGuard != null) ChkWindowBorderGuard.IsChecked = cfg.WindowBorderGuard;
                UpdateSourceVisibility();
                CbRange.SelectedIndex = !cfg.Limited ? 0 : (cfg.LimitedPassthrough ? 1 : 2);
                double effG = cfg.EffectiveGamma;
                if (effG <= 0.0) {
                    CbGamma.SelectedIndex = 0;
                } else {
                    int pIdx = Setup.MatchGammaPresetIndex(effG);
                    if (pIdx >= 0) {
                        CbGamma.SelectedIndex = pIdx + 1;
                    } else {
                        LastCustomGamma = effG;
                        CbGamma.SelectedIndex = 6;
                    }
                }
                if (TbCustomGamma != null) {
                    TbCustomGamma.Text = Setup.ClampCustomGamma(LastCustomGamma).ToString("F2", CultureInfo.InvariantCulture);
                }
                UpdateCustomGammaVisibility();
                TbArea.Text = cfg.Area.ToString(CultureInfo.InvariantCulture);
                TbBg.Text = cfg.Background.ToString(CultureInfo.InvariantCulture);
                TbApl.Text = cfg.Apl.ToString(CultureInfo.InvariantCulture);
                ChkConstApl.IsChecked = cfg.Constant;
                ChkTempLinearLut.IsChecked = cfg.TempLinearLutSdr;
                ChkTempLinearLut.IsEnabled = !cfg.Hdr;
                if (cfg.Hdr && cfg.TempLinearLutSdr) { cfg.TempLinearLutSdr = false; ChkTempLinearLut.IsChecked = false; }
                TbWhite.Text = cfg.White.ToString(CultureInfo.InvariantCulture);
                TbBlack.Text = cfg.Black.ToString(CultureInfo.InvariantCulture);
                ChkRelativeSdr.IsChecked = cfg.RelativeSdr;
                ChkManualBlack.IsChecked = cfg.OverrideSdrBlack;
                CbHdrDiffuse.SelectedIndex = Math.Abs(cfg.HdrDiffuseWhite - 203.0) < 1.0 ? 1 : 0;
                UpdateAnchorLabel();
                TbMaster.Text = cfg.Master.ToString(CultureInfo.InvariantCulture);
                TbCll.Text = cfg.CLL.ToString(CultureInfo.InvariantCulture);
                TbFall.Text = cfg.Fall.ToString(CultureInfo.InvariantCulture);
                TbHdrKnee.Text = cfg.HdrLinearPeak.ToString(CultureInfo.InvariantCulture);
                if (TbHlgNominalPeak != null) TbHlgNominalPeak.Text = cfg.HlgNominalPeak.ToString(CultureInfo.InvariantCulture);
                if (ChkHlgAutoGamma != null) ChkHlgAutoGamma.IsChecked = cfg.HlgAutoGamma;
                if (TbHlgGammaOverride != null) {
                    TbHlgGammaOverride.Text = cfg.HlgGammaOverride.ToString("F2", CultureInfo.InvariantCulture);
                    TbHlgGammaOverride.IsEnabled = !cfg.HlgAutoGamma;
                }
                CbStrategy.SelectedIndex = cfg.Strategy == AcquisitionStrategy.Fast1x ? 1 : (cfg.Strategy == AcquisitionStrategy.StrictLab ? 2 : 0);
                ChkRetryInstable.IsChecked = cfg.RetryOnInstability;
                TbDelay.Text = cfg.Delay.ToString(CultureInfo.InvariantCulture);
                TbRepeat.Text = cfg.Repeat.ToString(CultureInfo.InvariantCulture);
                TbDarkRepeat.Text = cfg.DarkRepeat.ToString(CultureInfo.InvariantCulture);
                TbDarkThreshold.Text = cfg.DarkThreshold.ToString(CultureInfo.InvariantCulture);
                TbFloor.Text = cfg.Floor.ToString(CultureInfo.InvariantCulture);
                TbCeiling.Text = cfg.Ceiling.ToString(CultureInfo.InvariantCulture);
                TbLimit.Text = cfg.Limit.ToString(CultureInfo.InvariantCulture);
                TbPatchTimeout.Text = cfg.PatchTimeoutSec.ToString(CultureInfo.InvariantCulture);
                TbInput.Text = cfg.Input;
                TbMode.Text = cfg.Mode;
                TbNotes.Text = cfg.Notes;
            } finally { suppressingEvents = false; }
        }

        static double PD(string s, double f, double lo, double hi) {
            double v;
            return double.TryParse((s ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? Science.Clamp(v, lo, hi) : f;
        }
        static int PI(string s, int f, int lo, int hi) {
            int v;
            return int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? Math.Max(lo, Math.Min(hi, v)) : f;
        }

        public void UpdateAnchorLabel() {
            if (TxtSdrAnchor != null) {
                ChkRelativeSdr.IsEnabled = !cfg.Hdr;
                ChkManualBlack.IsEnabled = !cfg.Hdr && cfg.RelativeSdr;
                if (cfg.IsHlg) {
                    TxtSdrAnchor.Text = "HLG attivo · usa ancoraggio relativo BT.2100-2 qui sotto.";
                } else if (cfg.IsHdr10) {
                    TxtSdrAnchor.Text = "HDR10 attivo · PQ ST.2084 sempre in Absolute Y.";
                } else if (!cfg.RelativeSdr) {
                    TxtSdrAnchor.Text = "Modalità Absolute Y · usa Bianco/Nero fissi sopra.";
                } else if (cfg.HasSdrAnchor) {
                    TxtSdrAnchor.Text = string.Format(CultureInfo.InvariantCulture,
                        "Ancorato (Rel Y): W = {0:F2} nit · B = {1:F4} nit", cfg.EffectiveWhite, cfg.EffectiveBlack) + " · " + cfg.BlackReferenceLabel;
                } else {
                    TxtSdrAnchor.Text = cfg.OverrideSdrBlack ? "Rel Y · bianco da misurare, nero impostato dall’utente." :
                        "Rel Y · nero misurato, anche sotto soglia (indicativo).";
                }
            }
            if (TxtHlgAnchor != null) {
                if (cfg.HasHlgAnchor) {
                    TxtHlgAnchor.Text = string.Format(CultureInfo.InvariantCulture,
                        "Ancorato HLG: Lw = {0:F1} nit · Lb = {1:F4} nit · γ = {2:F2} ({3})",
                        cfg.EffectiveHlgWhite, cfg.EffectiveHlgBlack, cfg.EffectiveHlgGamma, cfg.HlgAutoGamma ? "auto" : "man");
                } else {
                    TxtHlgAnchor.Text = string.Format(CultureInfo.InvariantCulture,
                        "HLG nominale: Lw = {0:0} nit · γ = {1:F2} ({2})",
                        cfg.HlgNominalPeak, cfg.EffectiveHlgGamma, cfg.HlgAutoGamma ? "auto" : "man");
                }
            }
        }

        void ApplyNumericFields() {
            double black;
            if (!double.TryParse((TbBlack.Text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out black) ||
                double.IsNaN(black) || black < 0 || black > 5) {
                MessageBox.Show("Il nero BT.1886 deve essere compreso tra 0 e 5 nit.", "Nero manuale");
                return;
            }
            cfg.Area = PI(TbArea.Text, cfg.Area, 1, 100);
            cfg.Background = PD(TbBg.Text, cfg.Background, 0, 100);
            cfg.Apl = PD(TbApl.Text, cfg.Apl, 1, 99);
            if (CbBgMode != null) {
                cfg.BackgroundMode = (PatternBackgroundMode)Math.Max(0, Math.Min(3, CbBgMode.SelectedIndex));
            }
            cfg.Constant = cfg.BackgroundMode == PatternBackgroundMode.ConstantAplSignal
                || cfg.BackgroundMode == PatternBackgroundMode.ConstantAplLinear;
            if (ChkConstApl != null) ChkConstApl.IsChecked = cfg.Constant;
            if (ChkWindowBorderGuard != null) cfg.WindowBorderGuard = ChkWindowBorderGuard.IsChecked == true;
            if (CbPatternSource != null) cfg.PatternSource = CbPatternSource.SelectedIndex == 1 ? PatternSourceKind.Dlna : PatternSourceKind.Dx11;
            if (TbDlnaIp != null) cfg.DlnaTvIp = (TbDlnaIp.Text ?? "").Trim();
            if (TbDlnaPort != null) cfg.DlnaPort = PI(TbDlnaPort.Text, cfg.DlnaPort, 1024, 65535);
            if (TbDlnaOsdSettle != null) cfg.DlnaOsdSettleMs = PI(TbDlnaOsdSettle.Text, cfg.DlnaOsdSettleMs, 0, 30000);
            if (TbDlnaRelTimeMargin != null) cfg.DlnaRelTimeMarginMs = PI(TbDlnaRelTimeMargin.Text, cfg.DlnaRelTimeMarginMs, 0, 10000);
            if (TbDlnaFallbackBuffer != null) cfg.DlnaFallbackBufferMs = PI(TbDlnaFallbackBuffer.Text, cfg.DlnaFallbackBufferMs, 500, 20000);
            if (CbDlnaHlgSignaling != null) cfg.DlnaHlgSignaling = CbDlnaHlgSignaling.SelectedIndex == 1 ? HlgSignalingMode.DvbCompatAtcSei : HlgSignalingMode.VuiAribStdB67;
            if (TbFfmpegPath != null) cfg.FfmpegPath = (TbFfmpegPath.Text ?? "").Trim();
            double prevGamma = cfg.EffectiveGamma;
            cfg.Gamma = ReadGammaFromUi();
            cfg.White = PD(TbWhite.Text, cfg.White, 40, 1000);
            double previousBlack = cfg.Black;
            cfg.Black = black;
            bool manual = ChkManualBlack.IsChecked == true;
            if (manual != cfg.OverrideSdrBlack || (manual && cfg.Black != previousBlack)) cfg.ClearSdrAnchor();
            cfg.OverrideSdrBlack = manual;
            cfg.RelativeSdr = ChkRelativeSdr.IsChecked == true;
            cfg.HdrDiffuseWhite = CbHdrDiffuse.SelectedIndex == 1 ? 203.0 : 100.0;
            cfg.Master = PI(TbMaster.Text, cfg.Master, 100, 10000);
            cfg.CLL = PI(TbCll.Text, cfg.CLL, 1, 10000);
            cfg.Fall = PI(TbFall.Text, cfg.Fall, 1, cfg.CLL);
            cfg.HdrLinearPeak = PD(TbHdrKnee.Text, cfg.HdrLinearPeak, 100, 10000);
            if (TbHlgNominalPeak != null) cfg.HlgNominalPeak = PD(TbHlgNominalPeak.Text, cfg.HlgNominalPeak, 100.0, 10000.0);
            if (ChkHlgAutoGamma != null) cfg.HlgAutoGamma = ChkHlgAutoGamma.IsChecked == true;
            if (TbHlgGammaOverride != null) cfg.HlgGammaOverride = PD(TbHlgGammaOverride.Text, cfg.HlgGammaOverride, 0.80, 2.00);
            if (CbWindowSize != null) {
                int wIdx = Array.IndexOf(WindowSizePresets, cfg.Area);
                suppressingEvents = true;
                try { CbWindowSize.SelectedIndex = wIdx >= 0 ? wIdx : WindowSizePresets.Length; }
                finally { suppressingEvents = false; }
            }
            UpdateSourceVisibility();
            cfg.Delay = PI(TbDelay.Text, cfg.Delay, 100, 10000);
            cfg.Repeat = PI(TbRepeat.Text, cfg.Repeat, 1, 10);
            cfg.DarkRepeat = PI(TbDarkRepeat.Text, cfg.DarkRepeat, 1, 15);
            cfg.DarkThreshold = PD(TbDarkThreshold.Text, cfg.DarkThreshold, 0, 20);
            cfg.Floor = PD(TbFloor.Text, cfg.Floor, 0.001, 20);
            UpdateAnchorLabel();
            double ceiling = PD(TbCeiling.Text, cfg.Ceiling, 10, 10000);
            if (ceiling != cfg.Ceiling) cfg.Ceiling = ceiling;
            cfg.Limit = PI(TbLimit.Text, cfg.Limit, 20, 600);
            cfg.PatchTimeoutSec = PI(TbPatchTimeout.Text, cfg.PatchTimeoutSec, 15, 600);
            cfg.RetryOnInstability = ChkRetryInstable.IsChecked == true;
            cfg.TempLinearLutSdr = !cfg.Hdr && ChkTempLinearLut.IsChecked == true;
            cfg.Input = (TbInput.Text ?? "").Trim();
            cfg.Mode = (TbMode.Text ?? "").Trim();
            cfg.Notes = (TbNotes.Text ?? "").Trim();
            if (Math.Abs(prevGamma - cfg.EffectiveGamma) > 1e-6 && OnSdrGammaChanged != null) {
                OnSdrGammaChanged(cfg.EffectiveGamma, LastCustomGamma);
            }
            if (OnDlnaOrTargetPrefsChanged != null) OnDlnaOrTargetPrefsChanged();
            if (OnSetupChanged != null) OnSetupChanged();
        }
    }
}
