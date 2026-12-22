# D65Cal

**D65Cal** is a source-available, native Windows x64 desktop application for **SDR and HDR10 display metrology and calibration**, built with pure WPF (.NET Framework 4.8), DirectX 11 / DXGI 10-bit pattern generation, ArgyllCMS meter integration, and direct LAN TV control (starting with Samsung IP Remote on port 1516, targeting QE65Q90T, hardware validation pending for this revision).

No browser wrapper, no local web server, no external installer dependencies — compiles directly to a single portable executable (`D65Cal.exe`) using the stock Windows `.NET Framework 4.8` compiler (`csc.exe`).

---

## Baseline review · December 2026

Read the [consolidation audit and Q90T test procedure](docs/AUDIT-2026-12-18.md), the [post-audit remediation report](docs/AUDIT-FIX-PLAN.md), the [historical ADIO v1 protocol and benchmark](docs/ADIO-V1-PROTOCOL.md), and the [updated operator manual](docs/manuale.html). The 0.6.1 PDF is historical. These reviews used simulations and software tests only.

- The meter interval is inclusive at the floor and exclusive at the ceiling. HDR10 PQ stays absolute. MaxCLL is metadata. Invalid XYZ batches and roll-off data cannot drive calibration.
- A percentage reduction requires matching evaluation sequences, conditions, references and validity. AutoCal uses a separate evaluation suite with strict acquisition and fixed references.
- The HDR software deadline runs independently of the main UI. Neither the compositor nor the physical display has been timed. Supervise real tests.
- Recovery attempts use a separate cancellation budget. Keep the journal and check the reported verification level before making further changes.

### AutoCal · ADIO 2.2

In SDR choose **Solo WB2**, **Solo WB20**, **WB2 + WB20**, **Solo CMS**, **WB2 + CMS**, or **WB2 + WB20 + CMS**. All keep panel light fixed. Start with **Ripristina (Dry-Run)** and check the independent verification and certified restore before keeping changes.

WB2 requires SDR Relative Y and uses a Multi-Scale Coarse-to-Fine solver: self-calibrating directional probes on fast bright anchors (`30/80/100%`), up to 0–4 Broyden trust-region recentering jumps (default 2, reaching ±30+ ticks in one session with passive `Gains ≤ 0` headroom tracking), a six-level checkpoint (`20/30/50/80/90/100%`), conditional local refresh and ±1 RGB Vernier refinement with model-consistent direct confirmation. See `adio-2.2.json`.

WB20 ADIO 2.2 uses a two-pass Latin-Square Comb Probe on fast levels (`25/55/85%`) to decouple the panel's 3×3 primaries, signal scaling law, and tridiagonal neighbor bleed, then solves an active-set banded Tikhonov system in local first-order `ΔE00` space (with `100%` white-peak bleed protection, meter-aware optional `5%` IRE policy, differential `RestorePreWb20` partial rollback, and strictly inter-knot `12.5/22.5/37.5/52.5/67.5/82.5/97%` out-of-sample verification). See `adio-wb20.json`.

**Strumenti separati** offers a manual or range luminance target, two diagnostics with mandatory restore (WB2 map and gamma/shadow map), and WB20. Only the standalone WB2 map offers an optional ±1 panel-light probe. HDR10 automatically uses the classic path with optional tone and WB20 stages.

### ADIO 2.2 · SDR CMS

Select **Solo CMS** or **WB2 + CMS**. In SDR Relative Y the latter runs Multi-Scale WB2 before the six-axis CMS. The CMS measures one RGB control at a time at ±3, widens weak probes to ±5 and narrows curved ones to ±2 or ±1. It reuses reliable slopes at a freshly measured centre across passes. Each pass checks all six colours and three grays. Independent verification includes 24 ColorChecker patches.

**Impostazioni avanzate → CMS 2.2 · soglie e veto** sets thresholds and chooses off, warning or blocking for each quality check. Only the colour RMS gain blocks by default. Technical checks remain mandatory. A rejected CMS can leave independently verified WB settings in place. Start with **Ripristina (Dry-Run)**. See [the operator guide](docs/MAPPA-SDR.md#cms-22-in-sdr) and `adio-cms.json` for measurements, policy and recovery. Hardware validation is pending.

Advanced settings expose RB iterations, candidate limits, CMS passes and refinements, search time and the final black measurement where applicable. Independent verification patches stay outside model fitting. The session record in `adio-session.json` includes local sensitivities, measurement conditions and per-patch warnings.

## Key Features

### Metrology & Color Science (`src/Core/ColorScience.cs`)
- **Color Spaces & Matrices (SMPTE RP-177 / D65):** Rec.709, Display P3-D65, ITU-R BT.2020 with exact D65 white point (`0.3127, 0.3290`).
- **Transfer Functions (EOTF):**
  - **SDR:** ITU-R **BT.1886** (default, adapting gamma 2.4 to real measured black/white), plus pure power-law `2.4` and `2.2`.
  - **SDR Relative Y** uses measured white by default. BT.1886 also uses measured or explicitly configured black. A failed black measurement requires a decision before using 0.012 nit. A valid zero remains zero. SDR Absolute Y uses fixed references.
  - **HDR10:** **SMPTE ST.2084 (PQ)** always evaluated in strict Absolute Y, with selectable HDR diffuse white: **`100 nit` (50.8% PQ, Spyder5-conservative)** or **`203 nit` (58.0% PQ, ITU-R BT.2408)**.
- **Perceptual Metrics:**
  - **CIEDE2000** (validated in unit tests against Sharma, Wu & Dalal 2005 reference pairs within `≤ 0.00006`).
  - **ITU-R BT.2100 ICtCp** & **BT.2124 ΔE ITP** for HDR10.
  - **Ohno (2013/2014) Planckian CCT & Duv** (CIE 1960 UCS), **CIE 1976 u'v'**, **Bradford D50 → D65** chromatic adaptation, and **Sutherland–Hodgman Gamut Coverage %**.
  - **CIE 1931 xy Constant-Luminance Saturation Sweeps** (`25/50/75/100%` linear distance along D65 → Primary/Secondary at `75%` or `100%` stimulus, matching HCFR/Calman conventions).
  - **Documented BabelColor Average ColorChecker 24** (D50 `xyY` → Bradford D50→D65 → target space, strictly separated from grayscale statistics).
  - **HDR10 Linear PQ vs Roll-Off Separation:** Configurable TV linear knee (`Roll-Off (nit)`) excludes tone-mapped highlights and flagged readings from ΔE averages while preserving full roll-off analysis.

### Guided Desktop UI (`src/WpfUi/`)
- **4-Zone Studio Layout (Dark & Light Themes):**
  - Compact top hardware/workflow bar (`Meter · Source · Display · DDC · Targets`).
  - Collapsible left workflow sidebar (10 pages: *Q90T Backup & 20pt*, *Pre-Calibration*, *Dynamic Range & Clipping*, *FALD & Stability*, *Luminance & Black Level*, *Grayscale 2pt/20pt*, *Color Gamut & CMS*, *Calibrazione Automatica*, *ColorChecker 24*, *Post-Cal & Report*).
  - Docked collapsible right-hand inspector & live DDC control drawer (never obscures central charts).
  - Persistent bottom measurement & live telemetry bar (`Single [Space]`, `Continuous [C]`, `Series`, `Auto`, `Stop [Esc]`).
- **Native Vector Charts:** Full-color CIE 1931 xy / CIE 1976 u'v' chromaticity diagram with D65 zoom, RGB Balance % synchronized with ΔE bar chart, explicit Gamma / PQ EOTF tracking, 6-axis Saturation Error chart, and 24-patch diagonal-split Target vs Measured ColorChecker grid.
- **CMS 75% Stimulus Sweep:** Dedicated 75% stimulus (`191` Full / `180` Limited) × `25/50/75/100%` saturation sweep to tune 6-axis CMS accurately without high-luminance clipping on QLED/LCD panels.
- **Offline HTML + Vector SVG Reports:** Self-contained Pre/Post comparison reports with 4 vector SVGs, print/PDF stylesheet, and raw CSV logs.

### Hardware Integration (`src/Hardware/`)
- **DirectX 11 / DXGI Pattern Generator (`VideoDx11.cs` & `SignalAudit.cs`):** True 8-bit SDR and 10-bit HDR10 (`R10G10B10A2_UNORM`) output with SMPTE ST.2086 metadata, RGB Full / Limited Passthrough / Limited Studio range modes, multi-monitor targeting, DPI-locked physical bounds, TopMost dialog safety (`SuspendForDialog`/`ResumeAfterDialog`), built-in **Windows Signal Integrity Check** (RGB 4:4:4 vs YCbCr, bpc, HDR/ACM Win11 V2, Windows Night Light, GPU LUT/VCGT linearity via `GetDeviceGammaRamp`, Windows WCS Calibration Management state, binary ICC `vcgt`/`MHC2`/`MS00`/`cicp` tag parser, and suspect background LUT-tool detection cleanly separated from confirmed runtime interference), crash-safe SDR **per-replica GPU LUT protection** (fail-closed temporary 1:1 enforcement OR baseline stability monitoring of non-linear system LUTs before/after every single probe replica, invalidating corrupted readings, triggering safe TV rollback on mid-AutoCal interference, and finalizing reports only after verified LUT readback restoration), and bit-exact 1-pixel **Chroma 4:4:4** & **Clipping (0–255)** DX11 visual patterns.
- **ArgyllCMS Meter Driver (`ArgyllMeter.cs`):** Native `ARGYLL_NOT_INTERACTIVE=1` persistent `spotread.exe` session with raw byte-stream IPC, atomic triggers, stale-result protection, USB shutdown sequence (`Q\r\n`), automatic multi-meter detection (Spyder 2024, Spyder5, i1Display Pro, ColorMunki, etc.), transparent `.ccss`/401-band `.csv` spectral correction handling, CCMX matrix import, and Spyder4/5 OEM `spyd4cal.bin` verification.
- **Acquisition Strategies & Low-Light Metrology (`StagedOptimizer.cs` & `Models.cs`):** Selectable **Adaptive HCFR+** (default, 1–5 reads driven by real measured `Y`), **Fast 1:1**, and **Strict / Lab** strategies, separated photometric vs chromatic validity (`StableAverage`, `SingleValid`, `DarkChromaUncertain`), experimental 3-tier low-light thresholds, safe physical-`PatchKey` SDR anchor reuse, live per-replica telemetry, overall per-patch timeout, and strictly enforced multi-sample AutoCal verification.
- **Samsung IP Remote (`SamsungClient.cs` & `SamsungProtocol.cs`):**
  - Direct TLS pairing on LAN port `1516` with explicit first-time SHA-256 certificate verification and persistent local certificate pinning (`certs\tv-pins.ini`, excluded from Git, atomic writes, fail-closed on corruption or certificate mismatch, explicit rotation dialog showing old vs new fingerprint). *Trust model note:* certificate fingerprints are public metadata, not secrets; local pinning eliminates repeated TOFU across restarts and blocks LAN MITM substitution, but does not defend against a compromised process already running under the same Windows user account.
  - Explicit TV identity provenance (`TLS :1516` vs informational `HTTP :8001` marked `unverified`); safety gates rely exclusively on TLS-authenticated certificate/fields, context, and signal mode (compatible with Q90T firmwares without `getDeviceInformation` on port `1516`).
  - Read/write picture-only whitelists, Q90T picture-processing audit, and live context verification.
  - **Samsung backup and restore** uses Schema V3 length-prefixed canonical SHA-256 digests (with strictly read-only V1/V2 compatibility and explicit rejection of unknown schema versions), validates base controls, 20 WB20 triplets and six CMS triplets, separates operational journal state from inventory-verified completeness, and uses sequential operation-sized restore/verify budgets with explicit cancellation reporting (`Interrupted` vs `NotAttempted`). *Integrity note:* SHA-256 protects against accidental corruption/truncation, not cryptographic authentication/anti-tampering by a local user with write access. Grid inspection may temporarily change modes and cursors even when calibration writes are locked. Check the recovery result and keep the original file. Only a complete, verified backup authorizes AutoCal.
  - **Staged Automatic Calibration (`StagedOptimizer.cs`):** Runs the selected stages in order (white balance before CMS) with reserved per-stage trial budgets, independent verification, and automatic rollback if error does not improve beyond probe noise.

---

## Requirements & Setup

- **OS:** Windows 10 / 11 x64 with `.NET Framework 4.8` (built into Windows).
- **Colorimeter / Spectrophotometer (for real hardware):** Download [ArgyllCMS](https://www.argyllcms.com/) Windows x64 binaries and place `spotread.exe` at `argyll\bin\spotread.exe` under the application folder.
  - **Datacolor Spyder (2024)** requires ArgyllCMS 3.4.0 or later. We recommend 3.5.0 or newer for its Spyder 2024 driver fix. Open **Meter → Find Meter** and select the port if multiple meters are connected. Choose a built-in display technology (default **General**). D65Cal stores this selection separately from Spyder5 preferences. The automatic upper measurement limit is 3000 nits in HDR and 200 in SDR. A manual override persists across mode changes. Physical validation is pending.
  - **Optional external correction for Spyder 2024** — import a `.ccmx` made for your meter and display via **Carica matrice CCMX** or place it in `ccmx` and select it. Argyll uses General (CB1) as the base. D65Cal checks the instrument and base ID. Verify the display match yourself. CCSS and spectral CSV are unavailable for this meter.
  - *Datacolor Spyder4/5 users:* Install OEM calibration data (`spyd4cal.bin`) into `%APPDATA%\ArgyllCMS\` or `argyll\data\ArgyllCMS\`.
  - *Spectral corrections (`.ccss`):* Place any `.ccss` file in the project root, `argyll\data\`, `%APPDATA%\ArgyllCMS\`, or `%APPDATA%\DisplayCAL\storage\`.
- **Offline Mode:** Works out-of-the-box with no probe or TV attached via the built-in `VirtualTv` simulator.

---

## Build & Test

No Visual Studio or NuGet packages required. Run:

```cmd
build.cmd
```

This compiles D65Cal.exe and Test.exe and runs the offline assertions, including Q90RegressionTests and BlackReferenceTests. For the independent numerical checks see [validation](validation/METROLOGY-REPORT.md).

### Independent Numerical Validation (`colour-science 0.4.7`)

D65Cal's colorimetry and target generators are independently cross-verified (zero shared code) against [`colour-science`](https://github.com/colour-science/colour) (`0.4.7`, pinned in `validation/requirements.txt`) across `10,000` RGB→XYZ→Lab triplets, all `1,024` 10-bit PQ levels, all `256` 8-bit SDR levels, all `34` official Sharma (2005) CIEDE2000 pairs, ITU-R BT.2100/2124 ICtCp & ΔE ITP, Ohno (2013) CCT + Duv, BabelColor 24, and CIE xy saturation sweeps (distance + hue collinearity).

See [`validation/METROLOGY-REPORT.md`](validation/METROLOGY-REPORT.md), or reproduce locally:

```cmd
uv run --with-requirements validation/requirements.txt python validation/verify_metrology.py
```

To regenerate offline WPF UI snapshots into `.temp\d65-*.png`:

```cmd
Test.exe --render
```

---

## Roadmap

- External network pattern generators (`madTPG` / `PGenerator`)
- Customizable black frame insertion (BFI) for OLED ABL stabilization
- Additional TV / display DDC backends (LG, Sony, DDC/CI monitors)

---

## License & Attribution

Copyright (C) 2026 **tommaso82** — `SPDX-License-Identifier: PolyForm-Strict-1.0.0`

D65Cal is released under the **[PolyForm Strict License 1.0.0](https://polyformproject.org/licenses/strict/1.0.0)** — free for personal and noncommercial use (enthusiasts, research, study, and noncommercial organizations). Commercial use, redistribution, and derivative works are not permitted under this license without explicit written permission from the author.

See [LICENSE](LICENSE) for the full license text. Optional external tools downloaded separately by the user (such as ArgyllCMS `spotread.exe`, neither bundled nor linked) remain governed by their respective licenses.
