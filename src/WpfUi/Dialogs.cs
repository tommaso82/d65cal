// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace D65Cal {
    public sealed class GuideWindow : Window {
        public GuideWindow(Window owner, ResourceDictionary theme) {
            Owner = owner;
            Resources.MergedDictionaries.Add(theme);
            SetResourceReference(Window.BackgroundProperty, "BgApp");
            SetResourceReference(Window.ForegroundProperty, "TextPrimary");
            FontFamily = StudioTheme.UiFontFamily;
            FontSize = 12.2;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            Title = "D65Cal 0.6.1 · Guida & Riferimenti Metrologici";
            if (StudioTheme.AppIcon != null) Icon = StudioTheme.AppIcon;
            Width = 720;
            Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var root = new DockPanel { Margin = new Thickness(16) };
            var closeBtn = new Button { Content = "Chiudi", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Style = (Style)Resources["PrimaryButton"] };
            closeBtn.Click += (s, e) => Close();
            DockPanel.SetDock(closeBtn, Dock.Bottom);
            root.Children.Add(closeBtn);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var sp = new StackPanel();
            var items = new[] {
                Tuple.Create("Architettura operativa D65Cal",
                    "• Sidebar sinistra: seleziona la pagina di analisi o calibrazione.\n" +
                    "• Barra superiore destra (Meter · Source · Display · DDC · Targets): apre il pannello laterale richiudibile senza coprire i grafici.\n" +
                    "• Barra inferiore fissa: controlli di misura sempre attivi (Singola [Spazio], Continua [C], Serie, AutoCal, Stop [Esc]) e telemetria live."),
                Tuple.Create("Calibrazione automatica",
                    "AutoCal apre il piano. Meter determina la destinazione. Per la TV seleziona la sonda con pattern HDMI e sblocca le scritture in Display.\n" +
                    "Il profilo iniziale in SDR Relative Y misura il bianco al 100% e lo mantiene come obiettivo, con luce regolabile di ±6 tacche. Puoi anche impostare un valore o una fascia.\n" +
                    "WB2 + CMS con ADIO v2.1 regola prima il bianco, poi i sei colori, senza WB20. La verifica comprende ColorChecker 24.\n" +
                    "Solo WB2 e Solo CMS lasciano fissa la luce. Mappa gamma e ombre usa variazioni temporanee e ripristina i registri. ADIO v1.2 è una scelta manuale per il WB2.\n" +
                    "Al termine indica cosa fare del risultato. Anche Ripristina sempre modifica temporaneamente la TV. Controlla la certificazione di ripristino nel report."),
                Tuple.Create("Metrologia SDR (Relative Y) & HDR10 (BT.2408)",
                    "• SDR Relative Y (default): ancora BT.1886 e ΔE2000 al bianco 100% e nero 0% reali misurati sul TV (come HCFR), evitando falsi errori di luminanza se il backlight differisce dal target nominale. In Targets è possibile forzare Absolute Y o misurare subito W/B.\n" +
                    "• HDR10 (ST.2084 PQ): sempre in luminanza assoluta (ΔE ITP BT.2124). Bianco diffuso configurabile tra 100 nit (50.8% PQ, conservativo Spyder5) e 203 nit (58% PQ, ITU-R BT.2408).\n" +
                    "• CMS 75% Stimolo: nella pagina Color Gamut & CMS lo sweep al 75% stimolo (25/50/75/100% sat.) evita compressioni in luminanza su pannelli QLED/LCD."),
                Tuple.Create("Backup Completo Samsung TV (20 punti WB + CMS + Base)",
                    "• Nella pagina 'Q90T · Backup & 20pt' (o dal pannello Display) premi 'Backup Completo (SHA-256)'.\n" +
                    "• Il programma sfoglia la tendina WB20P.Interval (5%→100%) e colorSpace.Color (Red→Yellow) SOLO per leggere tutti i 60+18 valori senza modificare alcun cursore RGB, poi riporta la tendina al valore iniziale.\n" +
                    "• Il ripristino richiede lo sblocco esplicito della scrittura e verifica la rilettura su ogni controllo."),
                Tuple.Create("Impostazioni consigliate su Samsung QLED (es. QE65Q90T)",
                    "• Modalità: Film (Movie) o Filmmaker · Tono colore: Warm2 (vicino a D65 · 6500 K).\n" +
                    "• Ottimizzazione contrasto: Off · Nitidezza: 0 · Riduzione rumore (Digital Clean View): Off.\n" +
                    "• LED Clear Motion (BFI): Off durante le misure · Local Dimming: Standard.\n" +
                    "• Su Samsung 2020: 'backlight' = Luminosità pannello (0–50), 'brightness' = Dettaglio ombre (-5..+5)."),
                Tuple.Create("Signal Integrity Check, Protezione LUT & Strategie di Acquisizione (0.6.1)",
                    "• Signal Integrity Check (pannello Source o pagina 'Segnale 4:4:4 & Clipping'): verifica RGB 4:4:4, 8/10 bpc, HDR/ACM (Win11 V2), Luce Notturna Windows, Gamma Ramp GPU, stato WCS Calibration Management, tag binari ICC (VCGT/MHC2/MS00) e processi potenzialmente interferenti (CPKeeper, DisplayCAL, f.lux — segnalati come sospetti, mai come interferenza accertata finché la LUT non cambia).\n" +
                    "• Protezione LUT per singola replica (solo SDR): con 'LUT GPU 1:1 temporanea' attiva, impone 1:1 fail-closed (interrompe se non verificabile) e verifica la LUT prima e dopo OGNI singola replica della sonda, ripristinando e verificando il readback prima di finalizzare il report. Anche se disattiva, monitora la stabilità della LUT originale di sistema (lineare o non lineare) rispetto alla baseline. In caso di interferenza accertata: invalida la lettura, sospende la sessione e in AutoCal esegue il rollback sicuro del TV.\n" +
                    "• Strategie di acquisizione (Targets): 'Adattiva HCFR+' (default: 1–5 letture guidate dalla Y reale), 'Veloce 1:1' (stile HCFR base) e 'Rigorosa / Laboratorio' (3 chiaro / 5 scuro). AutoCal usa sempre verifica multi-lettura rigorosa.\n" +
                    "• Basse luci (< 0.5 nit): la luminanza è valutata con soglia Max(0.01 nit; 5%) mentre il rumore cromatico al nero è solo diagnostico. Sessione ArgyllCMS persistente nativa ARGYLL_NOT_INTERACTIVE=1 con rilascio USB garantito e telemetria live per replica."),
                Tuple.Create("Soglie Metrologiche di Riferimento",
                    "• ΔE2000 (SDR): < 1.5 eccellente, < 3.0 buono · ΔE ITP (HDR10): < 2.0 eccellente, < 4.0 buono.\n" +
                    "• RGB Balance: 100% ± 2% (fascia verde) · Gamma SDR: BT.1886 (curva 2.4 adattata al nero reale).\n" +
                    "• ColorChecker 24: ogni tassello è diviso diagonalmente (alto-sinistra = Target, basso-destra = Misurato).")
            };
            foreach (var sec in items) {
                var box = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 8) };
                box.SetResourceReference(Border.BackgroundProperty, "BgCard");
                box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                var inner = new StackPanel();
                var h = new TextBlock { Text = sec.Item1, FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 0, 4) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                var b = new TextBlock { Text = sec.Item2, TextWrapping = TextWrapping.Wrap, LineHeight = 18.5 };
                b.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                inner.Children.Add(h); inner.Children.Add(b);
                box.Child = inner;
                sp.Children.Add(box);
            }
            scroll.Content = sp;
            root.Children.Add(scroll);
            Content = root;
        }
    }
}
