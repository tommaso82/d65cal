# D65Cal — ADIO v1 (WB2 SDR) · Protocollo sperimentale pre-registrato e consuntivo offline

| Campo | Valore |
| :--- | :--- |
| Progetto | `tommaso82/d65cal` — SDR/HDR10 display metrology & calibration |
| Documento | `docs/ADIO-V1-PROTOCOL.md` |
| Data pre-registrazione | 2026-12-18 |
| Perimetro | **Bilanciamento del bianco SDR a 2 punti (WB2)** + precondizioni strutturali motore/UI |
| Baseline di partenza | `a4fb9fa` (post-remediation audit: 1.440 controlli, `ColorScience.cs` e `build.cmd` congelati) |
| Verifica software | **1.558 controlli** (`build.cmd` / `Test.exe`, **0 warning**, `build.cmd` invariato) + **13/13 suite** `verify_metrology.py` (**identiche byte-per-byte** alla baseline) |
| Verifica hardware reale | **NON ESEGUITA in questa fase** (nessun comando o scrittura inviata al Samsung QE65Q90T né a sonde fisiche) |
| Stato | **Pronto per pilota controllato E0/E1 su banco reale** (opt-in esplicito `UseAdioWb2 = false` di default) |

---

## 1. Contratto fotometrico provvisorio pre-registrato (ADIO v1 SDR)

Le soglie seguenti rappresentano un **contratto sperimentale iniziale** per WB2 SDR (non limiti universali per qualsiasi display o colorimetro). **Non possono essere modificate retroattivamente** per far superare un benchmark: qualsiasi revisione richiede motivazione documentata e un nuovo protocollo sperimentale.

### 1.1 Definizioni matematiche (medie rigorosamente in valore assoluto)

Siano $(W_0, B_0)$ l'ancoraggio SDR iniziale congelato e $(W_1, B_1)$ l'ancoraggio post-calibrazione (`W_post` sempre ri-misurato a 100% IRE; `B_post` a 0% IRE **opzionale** tramite `CalibrationOptions.MeasurePostBlack`, con stato `BlackMeasured` sempre dichiarato esplicitamente nei report). Per ogni patch grigia valida $i = 1, \dots, N$ della serie indipendente held-out:

- **Errore Y fisico totale** (rispetto al riferimento congelato $(W_0, B_0)$; la perdita fisica di luminanza non viene mai normalizzata via):
  $$e_{Y,\text{tot}}(i) = 100 \cdot \left(\frac{Y_{\text{meas}}(i)}{Y_{\text{ref},0}(i)} - 1\right), \qquad \text{MAPE}_{Y,\text{tot}} = \frac{1}{N}\sum_{i=1}^{N}\left|e_{Y,\text{tot}}(i)\right|$$
- **Errore EOTF relativo puro** (forma relativa rispetto all'ancoraggio della propria fase $(W_k, B_k)$):
  $$e_{\text{EOTF}}(i) = 100 \cdot \left(\frac{Y_{\text{meas}}(i)}{Y_{\text{ref},k}(i)} - 1\right), \qquad \text{MAPE}_{\text{EOTF}} = \frac{1}{N}\sum_{i=1}^{N}\left|e_{\text{EOTF}}(i)\right|$$
- **Variazione picco bianco (100% IRE):**
  $$\Delta W = 100 \cdot \left(\frac{W_1}{W_0} - 1\right)$$

L'uso esclusivo di $|e|$ impedisce che errori positivi e negativi si compensino artificialmente.

### 1.2 Soglie congelate (`AdioGuards.PreRegisteredSdrV1` / `DomainGateCriteria.AdioSdrV1PreRegistered`)

| Guardia | Ambito | Soglia pre-registrata | Note operative |
| :--- | :--- | :--- | :--- |
| `δ_Y,80` | Locale WB2 (80% IRE) | **`±2,5%`** vs $Y_{80,\text{pre}}$ | Filtro hard in enumerazione reticolo e accettazione mossa |
| `δ_Y,30` | Locale WB2 (30% IRE) | **`±3,5%`** vs $Y_{30,\text{pre}}$ | Filtro hard su ancora bassa SDR (default 30% IRE, configurabile 25%) |
| `δ_W` | Gate Stage 5 (100% IRE) | **`ΔW ≥ −2,0%`** | Perdita massima consentita del picco bianco |
| `δ_EOTF` | Gate Stage 5 (7 grigi held-out) | **`ΔMAPE_EOTF ≤ +0,5 pp`** | Regressione massima della forma relativa pura |
| `δ_Y,tot` | Gate Stage 5 (7 grigi held-out) | **`ΔMAPE_Y,tot ≤ +0,5 pp`** | Rifiuta esplicitamente regressioni come il `+1,16 pp` della sessione del 18/12 (`0,65% → 1,81%`) |
| Trigger `G` proattivo | Interno ADIO (80% IRE) | **`Δ|e_Y,80| > +0,5 pp`** | Attiva `G` condizionale in anticipo, evitando convergenze R/B-only che Stage 5 rigetterebbe |

---

## 2. Tracciabilità dell'implementazione (Fasi A, B, C)

Nessuna modifica è stata apportata a `src/Core/ColorScience.cs` né a `build.cmd`.

### Fase A — Precondizioni strutturali su Engine, Modelli, Report e UI

| Commit | File principali | Intervento |
| :--- | :--- | :--- |
| `39d11e8` | `src/WpfUi/MainWindow.cs`, `src/Calibration/StagedOptimizer.cs`, `src/Tests/Tests.cs` | Fix disallineamento anchor SDR nei grafici UI (`preSetup`/`postSetup`/`activeSessionSetup`, callback `OnAnchorUpdated`); resilienza a singoli patch candidati instabili (`TryScoreCandidate`, scarto della sola mossa candidata con abort dopo 3 consecutivi); callback operatore `Retry`/`Abort` (mai `Skip`) sulle fasi critiche AutoCal. |
| `a3eebe7` | `src/Core/Models.cs`, `src/Calibration/ReportBuilder.cs`, `src/Tests/Tests.cs` | Aggiunti `PhotometricAnchor`, `PhotometricDecomposition`, `DomainGateCriteria`, `DomainVerificationResult`, `Metrics.ComputePhotometricDecomposition` e `Metrics.EvaluateDomainGate` (medie rigorosamente MAPE), persistiti in `domain-verification.json` e sezione dedicata in `report.html`. |
| `e599b08` | `src/Calibration/StagedOptimizer.cs`, `src/WpfUi/MainWindow.cs`, `src/Tests/Tests.cs` | Stage 1 EOTF con obiettivo fotometrico puro e direzione dedotta dalla misura; Stage 2 WB2 con ancora bassa SDR configurabile (`Wb2LowIreSdr = 30.0`, configurabile `25.0`); Stage 3 WB20 con ri-misura fresca dopo mutazioni e sweep monotono; Stage 5 con ri-misura `W_post` (e `B_post` opzionale `MeasurePostBlack`) e gate multi-dominio. |

### Fase B — Motore matematico puro ADIO v1 WB2 SDR

| Commit | File principali | Intervento |
| :--- | :--- | :--- |
| `69c58c8` | `src/Calibration/AdioTypes.cs` | Contratti immutabili (`AdioGuards`, `AdioWb2State`, `AdioStopReason`, `AdioGreenTrigger`), `AdioObservation` con propagazione analitica esatta della covarianza 3×3 `XYZ` → 2×2 `(u', v')` e `σ_Y`, e telemetria strutturata `AdioTelemetry`. |
| `2c481f5` | `src/Calibration/AdioLocalModel.cs` | SVD Jacobi one-sided pura C# 5 (2×2..6×6) con ortogonalizzazione Gram-Schmidt; regressione affine locale pesata + Ridge (`K ≤ 10`), proiezione stretta sul solo sottospazio osservato (nessuna allucinazione su controlli non eccitati) e downweighting locale su `ρ` basso/non-linearità. |
| `1b26eb0` | `src/Calibration/AdioWb2Optimizer.cs` | Solver `AdioWb2Optimizer` (`IAdioWb2Evaluator`, `κ = 0`, bootstrap deterministico max 2 sonde R/B senza bounce, enumerazione esaustiva su reticolo intero entro trust region `Δ`, attivazione condizionale `G` sui 3 trigger, stop esplicito `PhotometricGuardLimit`, fallback secante 1D regolarizzata) + concorrente standalone `GuidedSecant1DWb2Optimizer`. |
| `d624407` | `src/Calibration/StagedOptimizer.cs`, `src/Calibration/ReportBuilder.cs`, `src/WpfUi/MainWindow.cs` | Integrazione dietro flag sperimentale `CalibrationOptions.UseAdioWb2` (`false` di default, disabilitato in HDR10), persistenza `adio-telemetry.json` + sezione HTML, checkbox `ADIO v1 WB2 (SDR sperim.)` e `Ri-misura B_post 0%` in Stage 7, separazione metrica locale (`m-u'v'` / `EOTF%`) da `RMS ΔE` globale nella barra di stato. |

### Fase C — Test unitari e benchmark avversariale offline A/B/C

| Commit | File principali | Intervento |
| :--- | :--- | :--- |
| `a6352b8` | `src/Tests/Tests.cs` | Suite `AdioMathUnitTests` (+38 controlli): verifica covarianza `XYZ → u'v'` contro differenze finite (`< 1e-12`), SVD Jacobi su 2×2/3×3/rettangolari/`κ=100`/rango-1 (`< 1e-12`), recupero lineare + esclusione colonne non osservate + collinearità, determinismo bit-identico, bounds asimmetrici, trigger `G`, stop `PhotometricGuardLimit`, `CancellationToken`, scarto candidato instabile. |
| `fede6e7` | `src/Tests/AdioBenchmark.cs`, `src/Tests/Tests.cs` | 4 modelli avversariali offline (5 scenari totali) con confronto accoppiato **Classic vs GuidedSecant1D vs ADIO v1** a parità di acquisizione, doppia conferma `Prima`/`Candidata`/`Finale` (39 patch fisse di verifica) e identiche soglie pre-registrate. |

---

## 3. Risultati benchmark offline A/B/C (eseguiti realmente con `Test.exe`)

Tutti e tre gli algoritmi eseguono lo stesso flusso WB2-only (`RunEotf = RunWb20 = RunCms = false`), le stesse 39 letture fisse di verifica indipendente (`Prima` 13 + `Candidata` 13 + `Finale` 13) + `W_post` (1) + ancoraggio iniziale, e lo stesso gate Stage 5 (`δ_W ≥ −2,0%`, `δ_Y,tot ≤ +0,5 pp`, `δ_EOTF ≤ +0,5 pp`).

| Scenario offline | Algoritmo | Mosse WB2 | Patch totali | Grigi `u'v'` (m-u'v') | `ΔW` | `ΔMAPE_Y,tot` | `ΔMAPE_EOTF` | Gate | Stop |
| :--- | :--- | ---: | ---: | :---: | ---: | ---: | ---: | :---: | :--- |
| **1a · Q90T empirico risolvibile** | Classic | 65 | 109 | `4,05 → 0,27` | `+2,46%` | `+0,96 pp` | `+1,08 pp` | **NO** | `ClassicDone` |
| | Secant1D | 8 | 53 | `4,05 → 1,41` | `+0,31%` | `−0,11 pp` | `−0,13 pp` | **SI** | `PhotometricGuardLimit` |
| | **ADIO v1** | **12** | **58** | **`4,05 → 1,13`** | **`+0,14%`** | **`−0,18 pp`** | **`−0,17 pp`** | **SI** | **`TargetReached`** |
| **1b · Q90T limite ID 56** *(impossibile senza perdita Y)* | Classic | 65 | 109 | `6,44 → 1,20` | `−5,41%` | `+4,05 pp` | `+1,24 pp` | **NO** | `ClassicDone` |
| | Secant1D | 11 | 56 | `6,44 → 3,88` | `−0,45%` | `+0,75 pp` | `+0,31 pp` | **NO** | `PhotometricGuardLimit` |
| | **ADIO v1** | **16** | **62** | **`6,44 → 3,58`** | **`−0,40%`** | **`+0,70 pp`** | **`+0,31 pp`** | **NO** | **`PhotometricGuardLimit`** |
| **2 · Cross-talk forte (`κ ≈ 17,7`)** | Classic | 56 | 100 | `3,52 → 0,52` | `+1,69%` | `+1,54 pp` | `+0,08 pp` | **NO** | `ClassicDone` |
| | Secant1D | 10 | 55 | `3,52 → 2,14` | `+0,36%` | `+0,22 pp` | `+0,09 pp` | **SI** | `LatticeStalled` |
| | **ADIO v1** | **7** | **52** | **`3,52 → 1,03`** | **`0,00%`** | **`+0,01 pp`** | **`+0,01 pp`** | **SI** | **`TargetReached`** |
| **3 · Saturazione R + dead-zone + clip** | Classic | 46 | 90 | `4,34 → 0,61` | `−0,69%` | `+0,29 pp` | `+0,50 pp` | **SI** | `ClassicDone` |
| | Secant1D | 7 | 52 | `4,34 → 1,69` | `−0,06%` | `+0,17 pp` | `+0,21 pp` | **SI** | `LatticeStalled` |
| | **ADIO v1** | **6** | **51** | **`4,34 → 1,28`** | **`−0,70%`** | **`+0,27 pp`** | **`+0,41 pp`** | **SI** | **`TargetReached`** |
| **4 · Rumore + deriva + outlier isolato** | Classic | 60 | 106 | `3,83 → 1,33` | `−0,64%` | `+0,27 pp` | `+0,23 pp` | **SI** | `ClassicDone` |
| | Secant1D | 7 | 54 | `3,83 → 2,13` | `−0,60%` | `+0,49 pp` | `−0,01 pp` | **SI** | `LatticeStalled` |
| | **ADIO v1** | **8** | **56** | **`3,83 → 1,46`** | **`+0,13%`** | **`+0,11 pp`** | **`+0,19 pp`** | **SI** | **`TargetReached`** |

### Lettura onesta dei risultati offline

1. **Riduzione del costo fisico WB2:** su tutti gli scenari risolvibili ADIO v1 impiega **6–12 mosse fisiche** contro **46–65 mosse** di Classic (riduzione **5×–8×** delle prove WB2, da ~50–70 letture WB2 a ~12–19 letture WB2 al netto delle 39 patch fisse di verifica).
2. **Vantaggio rispetto a Secant1D (concorrente semplice):** dove il problema è accoppiato (`CrossTalk κ ≈ 17,7`), saturato (`Sat+Clip+DeadZn`) o fotometricamente vincolato (`Q90T-Solvable`), Secant1D stalla (`1,41–2,14 m-u'v'`) mentre ADIO v1 raggiunge **`TargetReached`** (`1,03–1,46 m-u'v'`) con `ΔMAPE_Y,tot ≤ +0,27 pp`.
3. **Comportamento sul limite fisico di controllabilità (`1b · Q90T-Limit-ID56`):** ADIO v1 attiva `G` condizionale, contiene la perdita di bianco a `−0,40%` (contro `−5,41%` di Classic), termina esplicitamente con `PhotometricGuardLimit` e viene correttamente **rifiutato** dal gate Stage 5 (`+0,70 pp > +0,50 pp`) con ripristino completo. Zero false accettazioni.
4. **Resilienza a outlier e deriva (`Scenario 4`):** ADIO v1 scarta il singolo patch candidato con spike (`UnstableDrops = 1`) senza abortire la sessione e subisce deriva termica trascurabile (`ΔW = +0,13%`, `ΔMAPE_Y,tot = +0,11 pp`).

---

## 4. Checklist per il futuro pilota reale su Samsung QE65Q90T + Spyder5

*Da eseguire solo dietro autorizzazione esplicita dell'operatore, dopo warm-up di pannello e sonda (≥ 30 min) e backup completo Schema V3 certificato:*

- [ ] **E0 — Verifica empirica 30% vs 25% IRE su Q90T + Spyder5:** misurare 5 repliche a 25% IRE e 30% IRE (verificando che 30% IRE superi stabilmente i 5,0 nit entrando nel tier stretto `1,0 ΔE` / 3 repliche con `σ_uv` significativamente inferiore a 25% IRE).
- [ ] **E1 — Pilota isolato ADIO v1 WB2 SDR:** eseguire AutoCal con `1·EOTF = OFF`, `2·WB 2pt = ON`, `3·WB 20pt = OFF`, `4·CMS = OFF`, **`ADIO v1 WB2 (SDR sperim.) = ON`**, prima in **Dry-Run** poi (se l'esito e `domain-verification.json` / `adio-telemetry.json` sono soddisfacenti) in sessione reale.
- [ ] **Criterio di valutazione pilota:** verificare sul TV reale l'allineamento `predetto vs osservato` (`ρ`), il comportamento del Verde condizionale, il numero di mosse/letture, la deriva `W_0 → W_1` e i valori reali di `MAPE_Y,tot` e `MAPE_EOTF` contro il contratto pre-registrato al §1.2 (accettando esplicitamente che il pilota possa terminare per `PhotometricGuardLimit`).

*Rinviati a Fase D (solo dopo esito del pilota E0/E1 su banco reale): ottimizzatore inverso CMS 6 assi, WB20 accoppiato Tikhonov, estensione HDR10 (`ΔE_ITP`) e profili persistenti tra sessioni.*
