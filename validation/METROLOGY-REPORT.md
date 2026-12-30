# D65Cal — Independent Numerical Validation Report

- **Independent Oracle:** [`colour-science`](https://github.com/colour-science/colour) `0.4.7` (Python 3.13.18, zero shared code with D65Cal C#)
- **Target Binary Verified:** `Test.exe --oracle` (same compiled `ColorScience.cs` / `Models.cs` / `Patterns.cs` used in `D65Cal.exe`)
- **Overall Verdict:** **PASS (ALL 18 NUMERICAL SUITES PASSED)**
- **Scope Note:** Independent numerical verification of colorimetric transforms and target generators (not a formal accredited ISO/NIST laboratory certification).

| Suite di Validazione | Campioni | Scarto Massimo Misurato | Tolleranza | Esito |
| :--- | ---: | :--- | :--- | :---: |
| RGB → XYZ (Rec.709 / P3-D65 / BT.2020) | 10,000 | `9.74e-11` | `< 1e-6` | **PASS** |
| XYZ → CIE L*a*b* (D65) | 10,000 | `3.21e-08` | `< 1e-4` | **PASS** |
| CIEDE2000 (campioni casuali Lab) | 2,000 | `9.76e-10` | `< 1e-6` | **PASS** |
| SMPTE ST.2084 PQ EOTF + Inv (1024 livelli 10-bit) | 1,024 | `0.00e+00 nit · inv 0.00e+00` | `< 1e-5 nit & < 1e-12` | **PASS** |
| SDR EOTF + Inv (BT.1886 / 1.60–3.00 incl. 1.95, 2.15 · 256×10) | 2,560 | `2.84e-14 nit · inv 1.11e-16` | `< 1e-8 nit & < 1e-12` | **PASS** |
| CIEDE2000 · 34 coppie Sharma, Wu & Dalal (2005) | 34 | `0.000049` | `< 0.0001` | **PASS** |
| ITU-R BT.2100 ICtCp (PQ 0.01–4000 nit) | 500 | `1.44e-10` | `< 1e-5` | **PASS** |
| ITU-R BT.2124 ΔE ITP | 500 | `3.28e-08` | `< 1e-3` | **PASS** |
| Ohno (2013) CCT (4000–10000 K / 2000–20000 K) | 200 | `0.41 K (full 1.00 K)` | `< 3 K (mid)` | **PASS** |
| Ohno (2013) Duv (CIE 1960 UCS) | 200 | `0.000000 (full 0.000002)` | `< 0.0002` | **PASS** |
| BabelColor 24 (Bradford D50→D65 · SDR & HDR10) | 48 | `max ΔE 0.0000 (grey=0)` | `< 0.02 & grey=0` | **PASS** |
| Saturazioni CIE xy (distanza + tinta + Y) | 96 | `r ±0.87% · ⊥ 0.0010 (1.33°) · Y ±1.11%` | `< 1.5% / < 1.5° (8-bit)` | **PASS** |
| Gamma SDR custom 1.95 & 2.15 (CC24 + CMS 75%/100%) | 144 | `CC24 ΔE 0.0000 · CMS r ±0.61% · 0.00° · Y ±1.37%` | `ΔE < 0.02 · r/° < 1.5` | **PASS** |
| ITU-R BT.2100-2 HLG EOTF + Inv (1024×3) | 3,072 | `4.55e-13 nit · inv 2.22e-16` | `< 1e-8 nit & < 1e-11` | **PASS** |
| ITU-R BT.2100-2 HLG 3D RGB OOTF + Inv | 100 | `1.14e-13 nit · inv 2.22e-16` | `< 1e-8 nit & < 1e-11` | **PASS** |
| Decomposizione ortogonale ΔE ITP (ΔE_I²+ΔE_C²) | 200 | `self 0.00e+00 · ref 3.24e-09 · dC@Y 5.92e-11` | `self<1e-12 · ref<1e-5 · dC@Y<1e-9` | **PASS** |
| HLG System Gamma Note 5f (200–10000 nit) | 8 | `2.22e-16` | `< 1e-12` | **PASS** |
| DLNA E2E FFmpeg HEVC → decode → colour-science | 98 | `0 LSB · ΔE00 1.62e-08 · ΔE_ITP 8.09e-08` | `0 LSB · ΔE < 1e-3` | **PASS** |

## Reproducibility (Pinned Dependencies)

```cmd
build.cmd
uv run --with-requirements validation/requirements.txt python validation/verify_metrology.py
```
