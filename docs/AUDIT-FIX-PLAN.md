# D65Cal — Piano di remediation post-audit (baseline `3fc4a12`)

| Campo | Valore |
| :--- | :--- |
| Progetto | `tommaso82/d65cal` — SDR/HDR10 display metrology & calibration |
| Documento | `docs/AUDIT-FIX-PLAN.md` |
| Baseline di partenza | `3fc4a12a19f7051490176c6f0310fdc22a172caa` (tag `pre-audit-fixes`, allineato a `origin/main`) |
| Integrazione documentale | Complementare e allineato a [AUDIT-2026-12-18.md](AUDIT-2026-12-18.md) |
| Suite baseline rilevata | **1.220 controlli** (`build.cmd` / `Test.exe`, 0 warning) + **13/13 suite** `verify_metrology.py` (`colour-science 0.4.7`) |
| Interventi | 9 (`FIX-01` … `FIX-09`) |
| Rischio massimo | `FIX-05` / `FIX-06` / `FIX-07` (schema backup V3 + journal + provenienza identità) |
| Stato | **In corso (Wave 0 completata)** |

---

## 0. Contesto e allineamento con `AUDIT-2026-12-18.md`

L'audit di consolidamento del 18 dicembre 2026 ([AUDIT-2026-12-18.md](AUDIT-2026-12-18.md)) ha portato la baseline software a **1.220 controlli superati** e **13/13 suite numeriche PASS** contro `colour-science 0.4.7`, chiudendo tra l'altro la separazione tra `Setup.Correction` e `Setup.CorrectionIdentity` (commit `f0e00f9`), la serializzazione delle operazioni Samsung (`0ab5ef1`), la protezione dei backup completi e selettori (`b71997f`, `37cc056`) e il watchdog HDR su STA dedicato (`575770a`).

Questo piano affronta **9 interventi residui di consolidamento** su contratti numerici, driver Argyll, integrità/canonicalizzazione backup, stato del journal, modello di fiducia dell'identità TV, rollback hardware e persistenza del pin TLS — senza modificare il motore colorimetrico validato e senza introdurre ADIO in questa fase.

> **Nota sul perimetro hardware:** tutte le verifiche di questa remediation sono offline (test C# con mock e suite Python `colour-science`). Nessuna scrittura è stata inviata al TV Q90T reale né a sonde fisiche; restano invariati i vincoli di collaudo su banco reale documentati in [AUDIT-2026-12-18.md](AUDIT-2026-12-18.md).

---

## 1. Scope e verifica statica (W0.6 / W0.7)

| ID | Area | File confermato (W0.6) | Stato in `3fc4a12` | Esito |
| :--- | :--- | :--- | :--- | :--- |
| **FIX-01** | `Science.CctDuv` — criterio geometrico unico per segno Duv | `src/Core/ColorScience.cs` | Ramo morto `cross` con segno invertito (sovrascritto solo da residuo verticale); commento accuracy da allineare (`0.41 K` / `1.00 K`) | In programma |
| **FIX-02** | `Matrix.Invert()` — guard numerici (singolarità, scala, overflow/underflow, condizionamento, residuo `M·M⁻¹`) | `src/Core/ColorScience.cs` | Nessun controllo su singolarità/condizionamento/finitudine | In programma |
| **FIX-03** | `Science.BT1886` & chiamanti (`Setup.Decode`, `Setup.Encode`, `VirtualTv`, pre-flight) | `src/Core/ColorScience.cs`, `src/Core/Models.cs`, `src/Calibration/StagedOptimizer.cs`, `src/WpfUi/MainWindow.cs` | Nessuna validazione `white > black >= 0` (`black == 0` lecito); nessun warning arbitrario su contrasto `< 100` | In programma |
| **FIX-04** | `Argyll` — eliminazione fallback implicito `Q90T.ccss` e doppia lettura file | `src/Hardware/ArgyllMeter.cs` | **Già risolto in `f0e00f9`:** `Setup.Correction` non viene più sovrascritta (usa `CorrectionIdentity`). **Residuo:** fallback implicito `Q90T.ccss` a riga 242 e doppia lettura (`ReadAllText`+`ReadAllBytes`) | In programma |
| **FIX-05** | `TvBackupRecord` — canonicalizzazione digest V3 non ambigua, `LoadBackup` read-only | `src/Hardware/SamsungClient.cs` | `ComputeDigestV2` concatena con `;`/`=` senza escaping; `SchemaVersion > 2` ricade su V2 invece di fallire esplicitamente | In programma (blocco V3) |
| **FIX-06** | `SamsungTvControls` — coerenza operativa journal vs completezza inventario | `src/Hardware/SamsungClient.cs` | `PrepareStageCore`/`Ensure*` passano `stage="complete"` anche se `backupIsComplete == false` | In programma (blocco V3) |
| **FIX-07** | `SamsungClient` — provenienza esplicita identità (`Tls` vs `Http8001` vs `Unknown`) | `src/Hardware/SamsungClient.cs` | Fallback HTTP `:8001` mescolato con TLS `:1516` nel gate bloccante | In programma (blocco V3) |
| **FIX-08** | `SamsungTvControls.RestoreState` — cancellazione reale, budget sequenziali, fonte unica | `src/Hardware/SamsungClient.cs` | `safeStep` inghiotte `OperationCanceledException`; unico CTS condiviso; doppia fonte `targetValues` vs `initialOnActivate` | In programma |
| **FIX-09** | `SamsungClient` — pin TLS persistente locale (senza DPAPI), no ri-TOFU, rotazione esplicita | `src/Hardware/SamsungClient.cs`, `src/WpfUi/MainWindow.cs`, `.gitignore` | Pin solo in memoria (`pin` perso a ogni riavvio → ri-TOFU continuo) | In programma |

---

## 2. Decisioni progettuali concordate

1. **FIX-01 (`CctDuv`)**: criterio geometrico unico orientato dalla normale al locus in CIE 1960 UCS, senza divisioni per `duL` vicino a zero, gestione esplicita di tangente degenere, verifica incrociata contro oracle indipendente (`colour-science`) su tutto l'intervallo supportato.
2. **FIX-02 (`Matrix.Invert`)**: normalizzazione per scala prima del calcolo di cofattori/determinante (prevenzione overflow/underflow e invarianza di scala), verifica di finitudine, numero di condizionamento `cond_inf` **e** errore residuo `||M·M⁻¹ - I||_∞`. Test con matrici singolari e quasi singolari a condizionamento realmente oltre soglia (non Hilbert 3×3, che ha `cond_inf ≈ 748`).
3. **FIX-03 (`BT1886`)**: `ValidateBlackWhite(white, black)` con `white > 0`, `black >= 0`, `black < white` (`black == 0` valido); allineamento di `Setup.Decode`, `Setup.Encode`, `VirtualTv` e pre-flight prima di serie/calibrazione. Nessun warning arbitrario per contrasto `< 100`.
4. **FIX-04 (`Argyll`)**: preservare `Setup.Correction` (path) e `Setup.CorrectionIdentity` (etichetta + hash 12 hex), rimuovere il fallback silenzioso `Q90T.ccss`, singola lettura `ReadAllBytes`, errore esplicito su correzione non `.ccss` o assente, coerenza hash in report/cache/sessioni/riconnessioni.
5. **FIX-05 (`Digest V3`)**: `LoadBackup()` **strettamente read-only** (nessuna migrazione automatica su disco); V1 e V2 intatti in lettura; write path sempre V3; rifiuto esplicito di `SchemaVersion` sconosciute (`> 3` o `< 0`); serializzazione length-prefixed iniettiva che distingue esplicitamente `null`, stringa vuota e collezioni vuote. Nessun HMAC: documentato che SHA-256 protegge da corruzione accidentale, non da manomissione locale.
6. **FIX-06 (`Journal`)**: stato operativo del journal distinto dalla completezza effettiva del backup (`IsComplete` resta sempre validato dall'inventario controlli/griglie/valori di `ComputeMissingExpectedControls`, mai dedotto dal solo nome di stage); coerenza strutturale tra `BackupStage` e `IsComplete` senza possibilità di falsa certificazione.
7. **FIX-07 (`Identità Samsung`)**: opzione 1 — provenienza esplicita (`None`, `Tls`, `Http8001`, `Unknown` per legacy V2) tracciata per `DeviceId`, `DeviceModel`, `FirmwareVersion`; dati `:8001` esclusivamente informativi (esclusi dal gate bloccante); gate bloccante su certificato TLS autenticato (`CertFingerprint`), eventuali campi verificati via TLS (sia nel backup sia live), contesto e segnale; nessun popup aggiuntivo se `CertFingerprint` TLS è già verificato; nessun downgrade silenzioso se manca qualsiasi identità TLS valida; piena compatibilità con firmware Q90T privi di `getDeviceInformation` su `:1516`.
8. **FIX-08 (`Rollback`)**: rispetto reale di `OperationCanceledException` nei loop, distinzione esplicita tra controlli mai tentati (`NotAttempted`) e interrotti dopo possibile scrittura (`Interrupted`), budget **sequenziali** (il timer di verifica parte solo all'inizio della verifica, dimensionati su base/WB20/CMS reali), ripristino selettori e toggle preservato, backup verificato come fonte autoritativa con verifica preventiva di coerenza e percorso di recupero esplicito da file verificato su disco in caso di discordanza; mai `Certified` con verifiche mancanti o esiti incerti.
9. **FIX-09 (`Pin TLS persistente`)**: storage locale semplice in formato testo/INI (`certs/tv-pins.ini`, escluso da Git via `.gitignore`), scritture atomiche tramite `Local.VerifiedOverwrite`, senza DPAPI e senza aggiungere `System.Security.dll` a `build.cmd` (preserva portabilità tra macchine Windows e zero nuove dipendenze; il fingerprint SHA-256 del certificato è pubblico, non un segreto). Fail-closed su file corrotto o certificato diverso, nessun ri-TOFU automatico, riassociazione esplicita con confronto vecchio/nuovo fingerprint, corretta inizializzazione di `pin` in memoria al caricamento, documentazione esplicita dei limiti del modello di fiducia.

---

## 3. Wave 0 — Risultati baseline (completata)

- [x] **W0.1** Tag Git `pre-audit-fixes` creato su `3fc4a12a19f7051490176c6f0310fdc22a172caa` (verificato allineamento con `origin/main`).
- [x] **W0.2** `build.cmd`: 0 warning, **1.220 controlli superati** → salvato in [validation/baseline/assertions-pre.txt](../validation/baseline/assertions-pre.txt).
- [x] **W0.3** `verify_metrology.py`: **13/13 PASS** → salvato in [validation/baseline/METROLOGY-REPORT-pre.md](../validation/baseline/METROLOGY-REPORT-pre.md).
- [x] **W0.4** Fixture immutabili congelate in [tests/fixtures/backups-v2/](../tests/fixtures/backups-v2/README.md) (3 fixture V2 sintetiche fedeli — SDR completo, HDR10 completo, SDR readonly-partial — + 1 cattura SDR V1 anonimizzata; nessuna credenziale o identificativo reale).
- [x] **W0.5** Golden vector congelati da `3fc4a12` in formato `"R"`:
  - `validation/baseline/golden-cct-duv-200x200.tsv` (40.000 punti `x ∈ [0.15, 0.70]`, `y ∈ [0.05, 0.60]`)
  - `validation/baseline/golden-bt1886.tsv` (256 livelli × 7 coppie `(white, black)` inclusa `black = 0`)
  - `validation/baseline/golden-matrices.json` (tutte le 9 matrici reali in `ColorScience.cs`, inverse e indici di condizionamento: `cond_inf ∈ [1.53, 5.75]`, `relDet ∈ [0.142, 0.581]`, `||M·M⁻¹ - I||_∞ ≤ 3.33e-16`)
- [x] **W0.6** Attribuzione file confermata (`SamsungTvControls` in `src/Hardware/SamsungClient.cs`).
- [x] **W0.7** Censimento completo chiamanti `Setup.Correction` / `CorrectionIdentity` e `BT1886` completato.

---

## 4. Stato di avanzamento interventi

| Fix | Commit | Nuovi controlli | Stato | Note |
| :--- | :--- | ---: | :--- | :--- |
| FIX-01 (`CctDuv`) | — | — | In attesa | |
| FIX-02 (`Matrix.Invert`) | — | — | In attesa | |
| FIX-03 (`BT1886`) | — | — | In attesa | |
| FIX-04 (`Argyll`) | — | — | In attesa | |
| FIX-05 (`Digest V3`) | — | — | In attesa | Blocco V3 |
| FIX-06 (`Journal`) | — | — | In attesa | Blocco V3 |
| FIX-07 (`Identity`) | — | — | In attesa | Blocco V3 |
| FIX-08 (`Rollback`) | — | — | In attesa | |
| FIX-09 (`TLS Pin`) | — | — | In attesa | |
