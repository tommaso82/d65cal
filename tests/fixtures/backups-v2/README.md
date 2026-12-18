# Legacy Backup Fixtures (V1 & V2 — Immutable Baseline)

Fixtures congelate al tag `pre-audit-fixes` (commit `3fc4a12a19f7051490176c6f0310fdc22a172caa`) prima dell'introduzione dello schema di backup V3 (`FIX-05` / `FIX-06` / `FIX-07`).

**Non modificare mai questi file.** Servono a verificare la retrocompatibilità read-only in caricamento (`LoadBackup`), verifica integrità SHA-256, completezza inventario e gate AutoCal / restore per backup V1 e V2.

## Provenienza e limiti dichiarati

Nessuna scrittura è stata effettuata su un televisore reale per generare queste fixture. Nessun identificativo personale, seriale, certificato reale o indirizzo IP della LAN dell'operatore è contenuto nei file.

| File | Schema | Provenienza | Note |
| :--- | :---: | :--- | :--- |
| `synthetic-sdr-complete-v2.json` | V2 | **Sintetica** (generata con `TvBackupRecord.ComputeDigestV2` compilato da `3fc4a12`) | SDR (`BT.1886`), 20 nodi WB20 + 6 assi CMS completi, `IsComplete=true`, 0 controlli mancanti. Identificativi sintetici (`SYNTH-*`, IP RFC 5737 `192.0.2.10`). **Non è un backup acquisito da TV reale.** |
| `synthetic-hdr10-complete-v2.json` | V2 | **Sintetica** (generata con `TvBackupRecord.ComputeDigestV2` compilato da `3fc4a12`) | HDR10 (`ST.2084`), 20 nodi WB20 + 6 assi CMS completi, `IsComplete=true`, 0 controlli mancanti. Identificativi sintetici. **Non è un backup acquisito da TV reale.** |
| `synthetic-sdr-readonly-partial-v2.json` | V2 | **Sintetica** (generata con `TvBackupRecord.ComputeDigestV2` compilato da `3fc4a12`) | SDR (`BT.1886`), `BackupStage="readonly-partial"`, `IsComplete=false`, griglie vuote, `Unreadable` e `NonRestorable` popolati. |
| `anonymized-sdr-legacy-v1.json` | V1 (`0`) | **Cattura SDR V1 anonimizzata** (struttura di backup V1 del 2026-12-17 con `Ip` sostituito da `192.0.2.10`; `Ip` non entra nel digest V1, quindi il digest SHA-256 originale è intatto) | SDR (`BT.1886`), 20 nodi WB20, `CmsGrid` vuoto, nessun campo `DeviceId`/`DeviceModel`/`CertFingerprint`. |
