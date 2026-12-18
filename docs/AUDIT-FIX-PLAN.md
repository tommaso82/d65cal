# D65Cal — Piano e consuntivo di remediation post-audit

| Campo | Valore |
| :--- | :--- |
| Progetto | `tommaso82/d65cal` — SDR/HDR10 display metrology & calibration |
| Documento | `docs/AUDIT-FIX-PLAN.md` |
| Baseline di partenza | `3fc4a12a19f7051490176c6f0310fdc22a172caa` (tag `pre-audit-fixes`, allineato a `origin/main`) |
| Integrazione documentale | Complementare e allineato a [AUDIT-2026-12-18.md](AUDIT-2026-12-18.md) |
| Suite baseline | **1.220 controlli** (`build.cmd` / `Test.exe`, 0 warning) + **13/13 suite** `verify_metrology.py` (`colour-science 0.4.7`) |
| Suite finale | **1.440 controlli** (**+220 nuovi controlli**, 0 warning, `build.cmd` invariato) + **13/13 suite** `verify_metrology.py` (**identiche byte-per-byte** alla baseline) |
| Interventi completati | **9 / 9** (`FIX-01` … `FIX-09`) |
| Stato | **Completato (verifiche software/offline verdi; collaudo su hardware Q90T/Spyder5 non eseguito in questa fase)** |

---

## 0. Sintesi esecutiva e integrazione con `AUDIT-2026-12-18.md`

L'audit di consolidamento del 18 dicembre 2026 ([AUDIT-2026-12-18.md](AUDIT-2026-12-18.md)) ha chiuso i rilievi di primo livello (letture, nero/MaxCLL, serializzazione RPC, protezione backup/selettori, watchdog HDR su STA e separazione `Setup.Correction` / `Setup.CorrectionIdentity`), portando la baseline a **1.220 controlli**.

Questo ciclo ha consolidato **9 interventi residui** su contratti numerici, driver Argyll, integrità/canonicalizzazione del backup (Schema V3), separazione tra stato operativo del journal e completezza d'inventario, provenienza TLS dell'identità Samsung, rollback hardware (cancellazione, budget sequenziali, fonte unica) e persistenza locale del pin TLS — **senza modificare il motore colorimetrico validato**, **senza aggiungere dipendenze a `build.cmd`** e **senza introdurre ADIO**.

> **Limiti di verifica dichiarati:** tutte le verifiche di questa remediation sono offline (test C# con mock `FaultableMockQ90T` / `VirtualTv`, fixture V1/V2 e suite Python `colour-science 0.4.7`). Nessun comando o scrittura è stato inviato al TV Samsung Q90T reale né a sonde fisiche; restano invariate le procedure di collaudo su banco reale in [AUDIT-2026-12-18.md](AUDIT-2026-12-18.md).

---

## 1. Wave 0 — Baseline, fixture e golden vector (`bb4e2e4`)

- [x] **W0.1** Tag Git `pre-audit-fixes` creato su `3fc4a12a19f7051490176c6f0310fdc22a172caa` (verificato allineamento locale/remoto `origin/main`).
- [x] **W0.2** `build.cmd` baseline: 0 warning, **1.220 controlli superati** → [validation/baseline/assertions-pre.txt](../validation/baseline/assertions-pre.txt).
- [x] **W0.3** `verify_metrology.py` baseline: **13/13 PASS** → [validation/baseline/METROLOGY-REPORT-pre.md](../validation/baseline/METROLOGY-REPORT-pre.md).
- [x] **W0.4** Fixture legacy immutabili congelate in [tests/fixtures/backups-v2/](../tests/fixtures/backups-v2/README.md):
  - `synthetic-sdr-complete-v2.json` e `synthetic-hdr10-complete-v2.json`: **sintetiche fedeli** generate dal codice V2 compilato di `3fc4a12` (non catture da TV reale; nessun identificativo personale/dispositivo reale).
  - `synthetic-sdr-readonly-partial-v2.json`: sintetica parziale sola lettura V2.
  - `anonymized-sdr-legacy-v1.json`: cattura SDR V1 anonimizzata (`Ip` sostituito da `192.0.2.10`, digest V1 originale intatto).
- [x] **W0.5** Golden vector congelati da `3fc4a12` in formato `"R"`:
  - `validation/baseline/golden-cct-duv-200x200.tsv` (40.000 punti `x ∈ [0.15, 0.70]`, `y ∈ [0.05, 0.60]`).
  - `validation/baseline/golden-bt1886.tsv` (256 livelli × 7 coppie `(white, black)` inclusa `black = 0`).
  - `validation/baseline/golden-matrices.json` (tutte le 9 matrici reali in `ColorScience.cs`, inverse e indici misurati).
- [x] **W0.6 / W0.7** Confermata attribuzione file (`SamsungTvControls` in `src/Hardware/SamsungClient.cs`) e censimento chiamanti `Setup.Correction`/`CorrectionIdentity` e `BT1886`/`Decode`/`Encode`.

---

## 2. Consuntivo dei 9 interventi

| ID | Commit | File principali | Nuovi controlli | Esito | Sintesi verifica |
| :--- | :--- | :--- | ---: | :---: | :--- |
| **FIX-01** | `e384286` | `src/Core/ColorScience.cs` | +33 | **PASS** | Rimosso ramo morto invertito in `CctDuv`; criterio geometrico unico tramite normale orientata `n = (-dvL, duL) / tScale` in `TryDuvSign` senza divisioni per `duL`, gestione esplicita tangenti degeneri/verticali, commento accuratezza allineato (`0.41 K` / `1.00 K`). 40.000/40.000 punti golden W0.5 **bit-identici**; verifica indipendente `colour-science` Ohno 2013 su 700 punti (`1050–25000 K`, `Duv ∈ [-0.03, +0.03]`): **0 errori di segno**, `max_duv_err = 2.49e-6`. |
| **FIX-02** | `49210c5` | `src/Core/ColorScience.cs` | +37 | **PASS** | Guard in `Matrix.Invert()` con normalizzazione di scala preliminare (invarianza di scala `1e±150`, `1e308*I` senza overflow di `det`/cofattori), controllo finitudine su input e inversa, `cond_inf ≤ 1e10` e residuo `||M·M⁻¹ - I||_∞ ≤ 1e-6` (non basato sul solo `relDet`). Confermate tutte le 9 matrici reali (`cond_inf ∈ [1.53, 5.75]`, residuo `≤ 3.33e-16`), Hilbert 3×3 (`cond_inf = 748`) e `diag(1, 1e-6, 1e-6)` (`relDet = 1e-12`, `cond_inf = 1e6`) accettate; matrici singolari, quasi singolari (`cond_inf ≥ 1e11`) e overflow scala (`1e-309*I`) rifiutate con `ArgumentException`. |
| **FIX-03** | `0951eb2` | `src/Core/ColorScience.cs`, `src/Core/Models.cs`, `src/Core/Patterns.cs`, `src/Calibration/StagedOptimizer.cs`, `src/Calibration/Simulator.cs` | +25 | **PASS** | Aggiunto `Science.ValidateBlackWhite(white, black)` (`white > 0`, `black >= 0`, `black < white`; `black == 0` lecito) in `BT1886`, allineati `Setup.Decode`, `Setup.Encode` e `VirtualTv.PanelDecode`, e aggiunto pre-flight `Setup.ValidateSdrReference()` in `Patterns.Series`, `Patterns.Fit`, `Engine.Measure` e `Engine.AutoCore` (nessun warning arbitrario per contrasto `< 100`). 1.792/1.792 punti golden BT.1886 **bit-identici**. |
| **FIX-04** | `cc32a3f` | `src/Hardware/ArgyllMeter.cs`, `src/WpfUi/MainWindow.cs` | +12 | **PASS** | Preservata la separazione `Setup.Correction` / `Setup.CorrectionIdentity` già introdotta in `f0e00f9`; eliminato il fallback implicito `"Q90T.ccss"`, lettura singola `File.ReadAllBytes` con decodifica UTF-8 BOM-safe (zero TOCTOU), azzeramento di `CorrectionIdentity` su cambio/rimozione profilo in UI e driver, errore esplicito su correzioni non-`.ccss` o invalide. |
| **FIX-05** | `20f25c3` *(merge `b316678`)* | `src/Hardware/SamsungClient.cs` | +33 | **PASS** | Introdotto `SchemaVersion = 3` con `CanonicalPayloadV3` / `ComputeDigestV3` length-prefixed su byte UTF-8 rigorosi (`UTF8Encoding(false, true)`), disgiunzione strutturale tra `null`, stringa vuota, mappa `null`/vuota e array `null`/vuoto. V1 e V2 intatti in lettura; `LoadBackup()` **strettamente read-only** (nessuna riscrittura automatica su disco); versioni sconosciute (`< 0` o `> 3`) rifiutate esplicitamente con `InvalidDataException`. Eliminata collisione Appendice B; 10.000 record random con delimitatori e Unicode: 0 collisioni; fixture W0.4 V1/V2 verificate e ripristinate (`FullCertified`) senza modifica ai file su disco. |
| **FIX-06** | `7575332` *(merge `b316678`)* | `src/Hardware/SamsungClient.cs` | +14 | **PASS** | Separato lo stato operativo del journal (`JournalStage` → `JournalState`: `pre-grid-probe`, `backup-complete`, `wb20-activating`, `wb20-active`, `cms-activating`, `cms-active`, `restoring`) dalla completezza effettiva del backup (`IsComplete` / `BackupStage`), sempre derivata dall'inventario controlli/griglie (`ComputeMissingExpectedControls`). Aggiunto assert di coerenza in `PersistVerifiedBackupCore` (`IsComplete == (BackupStage == "complete")`). |
| **FIX-07** | `2a109a2` *(merge `b316678`)* | `src/Hardware/SamsungClient.cs` | +19 | **PASS** | Introdotto `IdentitySource` (`Unknown`, `None`, `Tls`, `Http8001`) per `DeviceId`, `DeviceModel`, `FirmwareVersion` sia live (`TvDeviceIdentity`) sia nel record V3 (sigillati nel digest). Dati HTTP `:8001` strettamente informativi e marcati `unverified`; gate bloccante su certificato TLS (`CertFingerprint`), campi verificati via TLS (sia nel backup sia live), contesto e segnale. Nessun popup extra quando `CertFingerprint` garantisce l'identità sul Q90T senza `getDeviceInformation` su `:1516`; nessun downgrade silenzioso se manca ogni identità TLS; campi legacy V2 classificati `Unknown` (mai auto-promossi a `Tls`). |
| **FIX-08** | `a476db7` | `src/Hardware/SamsungClient.cs` | +16 | **PASS** | `RestoreState` ora rispetta `OperationCanceledException` distinguendo `Interrupted` (operazione già avviata, possibile scrittura sul TV) da `NotAttempted` (mai tentata), usa budget **sequenziali** dimensionati per fase (`ComputeRestorePhaseTimeoutMs` e `ComputeVerifyPhaseTimeoutMs`, con timer di verifica avviato solo all'inizio della verifica), preserva sempre il ripristino di selettori e toggle (inclusa correzione del bug preesistente su drop pre-attivazione WB20/CMS), impone `verifiedPreCalBackup` come fonte autoritativa unica con verifica preventiva a 0 scritture e percorso di recupero esplicito (`RecoverFromVerifiedBackup` + `RecoveryGuidance` in `restore-verification.json`). Mai `Certified` in presenza di cancellazione, errori o verifiche mancanti. |
| **FIX-09** | `7d6eef6` | `src/Hardware/SamsungClient.cs`, `src/WpfUi/MainWindow.cs`, `.gitignore` | +31 | **PASS** | Persistenza del pin TLS in archivio locale atomico `.ini` (`certs/tv-pins.ini`, escluso da Git via `.gitignore`), **senza DPAPI** e **senza nuove dipendenze in `build.cmd`**, con ACL NTFS restrittive best-effort per l'utente corrente. Nessun ri-TOFU automatico; certificato diverso → `TlsCertificateMismatchException` (hard fail); rotazione solo tramite procedura esplicita (`RotatePinnedCertificate` + dialogo di conferma vecchio/nuovo fingerprint in `MainWindow.cs`); archivio corrotto → fail-closed (`InvalidDataException`, mai fallback TOFU); corretta inizializzazione del pin in memoria (`CertFingerprint`) al caricamento dallo storage persistente. |

---

## 3. Modifiche intenzionali alle asserzioni preesistenti e variazioni di comportamento

### 3.1 Asserzioni esistenti modificate intenzionalmente (2)
Nel commit `20f25c3` (`FIX-05`), due asserzioni in `src/Tests/Tests.cs` (`RealTvSafetyHardeningTests`, prove 0C e S7) che verificavano `SchemaVersion == 2` su backup **appena scritti** da `SaveBackup` / `CaptureFullWithGrids` sono state aggiornate a `SchemaVersion == TvBackupRecord.CurrentSchemaVersion` (`3`), poiché il write path produce ora sempre V3. La verifica dello schema V2 rimane integralmente coperta sulle fixture immutabili W0.4 in `tests/fixtures/backups-v2/`.

### 3.2 Variazioni intenzionali del comportamento runtime
- **`Matrix.Invert()` (`FIX-02`)**: matrici singolari, non finite, malcondizionate (`cond_inf > 1e10`) o con overflow/underflow dell'inversa ora lanciano `ArgumentException` invece di propagare `NaN`/`Infinity`.
- **`BT.1886` / `Setup.Decode` / `Setup.Encode` (`FIX-03`)**: coppie invalide (`white <= 0`, `black < 0`, `black >= white`, non finite) lanciano eccezione invece di produrre curve piatte/decrescenti o ritornare `0.0`; `Patterns.Series`, `Patterns.Fit`, `Engine.Measure`, `Engine.Auto` eseguono validazione pre-flight.
- **`Argyll` (`FIX-04`)**: un valore non-`.ccss` in `Setup.Correction` lancia `IOException` invece di ricadere silenziosamente su `Q90T.ccss`.
- **`TvBackupRecord` (`FIX-05`)**: `SchemaVersion > 3` o `< 0` è rifiutata esplicitamente (`InvalidDataException`) invece di essere trattata come V2/V3.
- **`ValidateBackupIdentityAndContext` (`FIX-07`)**: i campi da HTTP `:8001` non partecipano più al gate bloccante; un backup V3 privo di qualsiasi identità TLS è bloccato.
- **`RestoreState` (`FIX-08`)**: una discordanza tra `targetValues`/`initialOnActivate` e `verifiedPreCalBackup` blocca il rollback con 0 scritture e indica il file verificato su disco per il recupero.
- **Pairing TLS Samsung (`FIX-09`)**: dopo la prima conferma TOFU il pin è salvato in `certs/tv-pins.ini`; i riavvii successivi non mostrano prompt TOFU se il certificato coincide, mentre una sostituzione del certificato viene rifiutata finché l'operatore non approva esplicitamente la rotazione confrontando vecchio e nuovo fingerprint.

### 3.3 Variazioni numeriche colorimetriche
**Nessuna.** Il confronto tra [validation/METROLOGY-REPORT.md](../validation/METROLOGY-REPORT.md) e [validation/baseline/METROLOGY-REPORT-pre.md](../validation/baseline/METROLOGY-REPORT-pre.md) è **identico byte-per-byte** su tutte le 13 suite (`colour-science 0.4.7`), e tutti i 40.000 punti CCT/Duv e i 1.792 punti BT.1886 dei golden vector W0.5 risultano **bit-identici**.

---

## 4. Limiti del modello di fiducia documentati

1. **Digest SHA-256 dei backup (Schema V3, senza HMAC):** la canonicalizzazione V3 chiude le collisioni strutturali e rileva corruzione accidentale, troncamento o modifiche involontarie del file JSON. **Non** costituisce autenticazione crittografica né protezione anti-manomissione contro chi ha accesso in scrittura al filesystem locale (che può ricalcolare il digest).
2. **Archivio pin TLS (`certs/tv-pins.ini`, senza DPAPI):** il fingerprint SHA-256 del certificato TV è un dato pubblico (non un segreto). La persistenza atomica in `.ini` (con ACL NTFS restrittive best-effort per l'utente corrente e `.gitignore` su `certs/`) elimina il ri-TOFU a ogni riavvio, blocca attacchi MITM in LAN e preserva la piena portabilità della cartella tra PC Windows senza aggiungere `System.Security.dll` a `build.cmd`. **Non** protegge da un processo malevolo locale già eseguito con i privilegi dello stesso utente Windows.

---

## 5. Verifica criteri di accettazione globali

- [x] `build.cmd`: **0 warning**, invariato rispetto a `pre-audit-fixes` (`0` righe di diff)
- [x] **1.220 controlli baseline + 220 nuovi controlli = 1.440 controlli verdi** (2 asserzioni `SchemaVersion` aggiornate intenzionalmente e documentate sopra)
- [x] `verify_metrology.py`: **13/13 PASS**, identico byte-per-byte alla baseline
- [x] Fixture legacy V1/V2: caricamento read-only verificato (0 byte modificati su disco) e restore V2 `FullCertified`
- [x] Nessun `NaN`/`Infinity` propagato silenziosamente da `Matrix.Invert()` o `BT1886()`
- [x] Nessun fallback silenzioso su correzione spettrale (`Q90T.ccss`) o su pin TLS (`tv-pins.ini`)
- [x] Nessun pin, grant o identificativo reale del televisore tracciato in Git
- [x] `docs/AUDIT-FIX-PLAN.md` e `README.md` aggiornati e coerenti con `docs/AUDIT-2026-12-18.md`
