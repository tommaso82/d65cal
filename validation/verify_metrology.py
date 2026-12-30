# D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
"""
Independent Mathematical & Metrological Validation Suite for D65Cal.

Uses colour-science for Python (zero shared code with D65Cal C#) as an independent
scientific oracle to cross-verify:
  1. 10,000 deterministic RGB -> XYZ -> CIE Lab -> CIEDE2000 triplets (Rec.709, P3-D65, BT.2020)
  2. All 1,024 10-bit SMPTE ST.2084 PQ levels (forward + round-trip)
  3. All 256 8-bit SDR levels (ITU-R BT.1886, Gamma 2.2, Gamma 2.4)
  4. All 34 official Sharma, Wu & Dalal (2005) CIEDE2000 test pairs
  5. ITU-R BT.2100 ICtCp & BT.2124 Delta E ITP reference vectors
  6. Ohno (2013) Planckian CCT & Duv across 200 chromaticity points (2000 K .. 20000 K)
  7. All 24 BabelColor Average ColorChecker patches (Bradford D50 -> D65 -> Rec.709 & BT.2020)
  8. All CIE 1931 xy Constant-Luminance saturation sweep targets (Rec.709, P3-D65, BT.2020)

Run from repository root (after `build.cmd`):
    uv run --with colour-science --with scipy python validation/verify_metrology.py
"""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
import tempfile
import warnings
from pathlib import Path

warnings.filterwarnings("ignore")

import colour
import numpy as np

ROOT = Path(__file__).resolve().parent.parent
TEST_EXE = ROOT / "Test.exe"
REPORT_MD = ROOT / "validation" / "METROLOGY-REPORT.md"

# All 34 official Sharma, Wu & Dalal (2005) Table 1 CIEDE2000 test pairs (kL=kC=kH=1)
SHARMA_34 = [
    (50.0000,  2.6772, -79.7751, 50.0000,  0.0000, -82.7485,  2.0425),
    (50.0000,  3.1571, -77.2803, 50.0000,  0.0000, -82.7485,  2.8615),
    (50.0000,  2.8361, -74.0200, 50.0000,  0.0000, -82.7485,  3.4412),
    (50.0000, -1.3802, -84.2814, 50.0000,  0.0000, -82.7485,  1.0000),
    (50.0000, -1.1848, -84.8006, 50.0000,  0.0000, -82.7485,  1.0000),
    (50.0000, -0.9009, -85.5211, 50.0000,  0.0000, -82.7485,  1.0000),
    (50.0000,  0.0000,   0.0000, 50.0000, -1.0000,   2.0000,  2.3669),
    (50.0000, -1.0000,   2.0000, 50.0000,  0.0000,   0.0000,  2.3669),
    (50.0000,  2.4900,  -0.0010, 50.0000, -2.4900,   0.0009,  7.1792),
    (50.0000,  2.4900,  -0.0010, 50.0000, -2.4900,   0.0010,  7.1792),
    (50.0000,  2.4900,  -0.0010, 50.0000, -2.4900,   0.0011,  7.2195),
    (50.0000,  2.4900,  -0.0010, 50.0000, -2.4900,   0.0012,  7.2195),
    (50.0000, -0.0010,   2.4900, 50.0000,  0.0009,  -2.4900,  4.8045),
    (50.0000, -0.0010,   2.4900, 50.0000,  0.0011,  -2.4900,  4.7461),
    (50.0000,  2.5000,   0.0000, 50.0000,  0.0000,  -2.5000,  4.3065),
    (50.0000,  2.5000,   0.0000, 73.0000, 25.0000, -18.0000, 27.1492),
    (50.0000,  2.5000,   0.0000, 61.0000, -5.0000,  29.0000, 22.8977),
    (50.0000,  2.5000,   0.0000, 56.0000,-27.0000,  -3.0000, 31.9030),
    (50.0000,  2.5000,   0.0000, 58.0000, 24.0000,  15.0000, 19.4535),
    (50.0000,  2.5000,   0.0000, 50.0000,  3.1736,   0.5854,  1.0000),
    (50.0000,  2.5000,   0.0000, 50.0000,  3.2972,   0.0000,  1.0000),
    (50.0000,  2.5000,   0.0000, 50.0000,  1.8634,   0.5757,  1.0000),
    (50.0000,  2.5000,   0.0000, 50.0000,  3.2592,   0.3350,  1.0000),
    (60.2574,-34.0099,  36.2677, 60.4626,-34.1751,  39.4387,  1.2644),
    (63.0109,-31.0961,  -5.8663, 62.8187,-29.7946,  -4.0864,  1.2630),
    (61.2901,  3.7196,  -5.3901, 61.4292,  2.2480,  -4.9620,  1.8731),
    (35.0831,-44.1164,   3.7933, 35.0232,-40.0716,   1.5901,  1.8645),
    (22.7233, 20.0904, -46.6940, 23.0331, 14.9730, -42.5619,  2.0373),
    (36.4612, 47.8580,  18.3852, 36.2715, 50.5065,  21.2231,  1.4146),
    (90.8027, -2.0831,   1.4410, 91.1528, -1.6435,   0.0447,  1.4441),
    (90.9257, -0.5406,  -0.9208, 88.6381, -0.8985,  -0.7239,  1.5381),
    ( 6.7747, -0.2908,  -2.4247,  5.8714, -0.0985,  -2.2286,  0.6377),
    ( 2.0776,  0.0795,  -1.1350,  0.9033, -0.0636,  -0.5514,  0.9082),
    (50.0000,  0.0000,   0.0000, 50.0000,  0.0000,   0.0000,  0.0000),
]


def run_oracle(lines: list[str]) -> list[str]:
    if not TEST_EXE.exists():
        raise FileNotFoundError(f"Compile Test.exe first via build.cmd ({TEST_EXE})")
    proc = subprocess.run(
        [str(TEST_EXE), "--oracle"],
        input="\n".join(lines) + "\n",
        capture_output=True,
        text=True,
        check=True,
        cwd=str(ROOT),
    )
    out = [l.strip() for l in proc.stdout.splitlines() if l.strip()]
    if len(out) != len(lines):
        raise RuntimeError(f"Oracle line count mismatch: sent {len(lines)}, got {len(out)}")
    return out


def main() -> int:
    rng = np.random.default_rng(6504)
    d65_xy = np.array([0.3127, 0.3290])
    d65_xyz = colour.xy_to_XYZ(d65_xy)

    queries: list[str] = []
    slices: dict[str, tuple[int, int]] = {}

    def add_block(name: str, block: list[str]) -> None:
        start = len(queries)
        queries.extend(block)
        slices[name] = (start, len(queries))

    # 1. 10,000 RGB -> XYZ -> Lab triplets across Rec.709 (4000), P3-D65 (3000), BT.2020 (3000)
    rgb_specs = [("709", "ITU-R BT.709", 4000), ("P3", "Display P3", 3000), ("2020", "ITU-R BT.2020", 3000)]
    rgb_data: list[tuple[str, str, np.ndarray]] = []
    q_rgb: list[str] = []
    for tag, cname, count in rgb_specs:
        pts = rng.uniform(0.0, 1.0, size=(count, 3))
        rgb_data.append((tag, cname, pts))
        for r, g, b in pts:
            q_rgb.append(f"RGB2LAB\t{tag}\t{r:.12f}\t{g:.12f}\t{b:.12f}")
    add_block("rgb2lab", q_rgb)

    # 1b. 2,000 random Lab pairs for CIEDE2000 cross-check against colour-science
    lab_a = np.column_stack([rng.uniform(2.0, 98.0, 2000), rng.uniform(-90.0, 90.0, 2000), rng.uniform(-90.0, 90.0, 2000)])
    lab_b = lab_a + rng.normal(0.0, 8.0, size=(2000, 3))
    lab_b[:, 0] = np.clip(lab_b[:, 0], 0.5, 100.0)
    add_block("de00_rand", [f"DE00\t{a[0]:.9f}\t{a[1]:.9f}\t{a[2]:.9f}\t{b[0]:.9f}\t{b[1]:.9f}\t{b[2]:.9f}" for a, b in zip(lab_a, lab_b)])

    # 2. All 1,024 10-bit PQ levels
    add_block("pq1024", [f"PQ\t{c}" for c in range(1024)])

    # 3. All 256 8-bit SDR levels (forward + inverse EOTF) across BT.1886, all presets (1.8/2.0/2.2/2.4/2.6), bounds (1.60/3.00), and non-standard custom exponents (1.95/2.15)
    sdr_gammas = (0.0, 1.60, 1.80, 1.95, 2.00, 2.15, 2.20, 2.40, 2.60, 3.00)
    q_sdr: list[str] = []
    for gamma in sdr_gammas:
        for c in range(256):
            q_sdr.append(f"SDREOTF\t{c}\t{gamma}\t100.0\t0.01")
    add_block("sdr256", q_sdr)

    # 4. All 34 official Sharma (2005) CIEDE2000 pairs
    add_block("sharma34", [f"DE00\t{r[0]}\t{r[1]}\t{r[2]}\t{r[3]}\t{r[4]}\t{r[5]}" for r in SHARMA_34])

    # 5. ITU-R BT.2100 ICtCp & BT.2124 Delta E ITP (500 HDR XYZ pairs from 0.01 to 4000 nit)
    hdr_rgb1 = np.power(10.0, rng.uniform(-2.0, 3.6, size=(500, 3)))
    hdr_rgb2 = hdr_rgb1 * rng.uniform(0.85, 1.15, size=(500, 3))
    m2020 = colour.RGB_COLOURSPACES["ITU-R BT.2020"].matrix_RGB_to_XYZ
    hdr_xyz1 = hdr_rgb1 @ m2020.T
    hdr_xyz2 = hdr_rgb2 @ m2020.T
    add_block("ictcp", [f"ICTCP\t{x[0]:.10f}\t{x[1]:.10f}\t{x[2]:.10f}" for x in hdr_xyz1])
    add_block("itp", [f"ITP\t{a[0]:.10f}\t{a[1]:.10f}\t{a[2]:.10f}\t{b[0]:.10f}\t{b[1]:.10f}\t{b[2]:.10f}" for a, b in zip(hdr_xyz1, hdr_xyz2)])

    # 6. Ohno (2013) CCT + Duv across 200 points (2000 K .. 20000 K, Duv -0.015 .. +0.015)
    cct_targets = np.geomspace(2000.0, 20000.0, 40)
    duv_offsets = [-0.015, -0.005, 0.0, 0.0032, 0.012]
    cct_xy_pts: list[tuple[float, float, float, float]] = []
    q_cct: list[str] = []
    for T in cct_targets:
        for d in duv_offsets:
            uv = colour.temperature.CCT_to_uv(np.array([T, d]), method="Ohno 2013")
            xy = colour.UCS_uv_to_xy(uv)
            ref_cct, ref_duv = colour.temperature.uv_to_CCT(uv, method="Ohno 2013")
            cct_xy_pts.append((float(xy[0]), float(xy[1]), float(ref_cct), float(ref_duv)))
            q_cct.append(f"CCT\t{xy[0]:.10f}\t{xy[1]:.10f}")
    add_block("cct_duv", q_cct)

    # 7. All 24 BabelColor Average patches (SDR Rec.709 & HDR10 BT.2020 203 nit)
    q_cc: list[str] = []
    for hdr in (0, 1):
        for idx in range(24):
            q_cc.append(f"CC24\t{hdr}\t{idx}")
    add_block("cc24", q_cc)

    # 8. CIE 1931 xy Constant-Luminance Saturation Sweeps (Rec.709 75% & 100%, P3-D65 HDR, BT.2020 HDR)
    sat_cases: list[tuple[int, int, float, int, int]] = []
    for hdr, wide, stim75 in [(0, 0, 0), (0, 0, 1), (1, 0, 0), (1, 1, 0)]:
        for ax in range(6):
            for s in (0.25, 0.50, 0.75, 1.00):
                sat_cases.append((hdr, ax, s, stim75, wide))
    add_block("sat_xy", [f"SAT\t{h}\t{ax}\t{s}\t{s75}\t{w}" for h, ax, s, s75, w in sat_cases])

    # 9. Custom non-standard SDR gamma propagation (1.95 & 2.15) across BabelColor 24 & CMS 75%/100% saturations
    custom_gammas = (1.95, 2.15)
    q_cc_custom: list[str] = []
    for cg in custom_gammas:
        for idx in range(24):
            q_cc_custom.append(f"CC24\t0\t{idx}\t{cg}")
    add_block("cc24_custom_gamma", q_cc_custom)

    sat_custom_cases: list[tuple[float, int, float, int]] = []
    for cg in custom_gammas:
        for stim75 in (0, 1):
            for ax in range(6):
                for s in (0.25, 0.50, 0.75, 1.00):
                    sat_custom_cases.append((cg, ax, s, stim75))
    add_block("sat_custom_gamma", [f"SAT\t0\t{ax}\t{s}\t{s75}\t0\t{cg}" for cg, ax, s, s75 in sat_custom_cases])

    # 10. ITU-R BT.2100-2 HLG EOTF + Inv (1024 gray levels × 3 (Lw, Lb) pairs = 3072 samples)
    hlg_gray_envs = [(400.0, 0.0), (1000.0, 0.044), (2000.0, 0.01)]
    q_hlg_gray: list[str] = []
    for lw, lb in hlg_gray_envs:
        for code in range(1024):
            q_hlg_gray.append(f"HLG\t{code}\t{lw}\t{lb}\t0")
    add_block("hlg_gray", q_hlg_gray)

    # 11. ITU-R BT.2100-2 HLG 3D RGB coupled OOTF + Inv (100 chromatic RGB triplets)
    hlg_rgb_pts = rng.uniform(0.05, 1.0, size=(100, 3))
    add_block("hlg_rgb", [f"HLGRGB\t{p[0]:.17g}\t{p[1]:.17g}\t{p[2]:.17g}\t1000\t0.044\t0" for p in hlg_rgb_pts])

    # 12. Orthogonal ΔE_ITP decomposition (ΔE_I² + ΔE_C² = ΔE_ITP², 200 pairs incl. pure-Y D65)
    itp_a = hdr_xyz1[:200].copy()
    itp_b = hdr_xyz2[:200].copy()
    d65_xyz_vec = colour.xyY_to_XYZ([0.3127, 0.3290, 1.0])
    for k in range(20):
        itp_a[k] = d65_xyz_vec * (50.0 + k * 25.0)
        itp_b[k] = d65_xyz_vec * (55.0 + k * 25.0)
    add_block("itp_parts", [f"ITPPARTS\t{a[0]:.17g}\t{a[1]:.17g}\t{a[2]:.17g}\t{b[0]:.17g}\t{b[1]:.17g}\t{b[2]:.17g}" for a, b in zip(itp_a, itp_b)])

    # 13. ITU-R BT.2100-2 / BT.2100-3 Note 5f piecewise HLG system gamma (standard [400,2000] + extended <400 / >2000)
    hlg_gamma_lws = [200.0, 300.0, 400.0, 1000.0, 2000.0, 3000.0, 4000.0, 10000.0]
    add_block("hlg_gamma", [f"HLGGAMMA\t{lw}" for lw in hlg_gamma_lws])

    # 14. End-to-end DLNA HEVC MPEG-TS (generate -> YCbCr10 -> real FFmpeg encode -> decode -> independent colour-science XYZ/ΔE)
    ffmpeg_exe = shutil.which("ffmpeg")
    if ffmpeg_exe is None and Path(r"C:\Windows\system32\ffmpeg.exe").exists():
        ffmpeg_exe = r"C:\Windows\system32\ffmpeg.exe"
    dlna_tmp = Path(tempfile.mkdtemp(prefix="d65cal-metrology-dlna-")) if ffmpeg_exe else None
    dlna_meta: list[tuple[str, int, str, float, float, Path]] = []
    if dlna_tmp is not None:
        cache_dir = dlna_tmp / "cache"
        cache_dir.mkdir(parents=True, exist_ok=True)
        q_dlna: list[str] = []
        idx_ts = 0
        for std, grays in [
            ("SDR", [0.0, 50.0, 100.0]),
            ("HDR10", [0.0, 5.0, 203.0, 1000.0]),
            ("HLG", [5.0, 50.0, 75.0, 100.0]),
        ]:
            for lim in (0, 1):
                items: list[tuple[str, float, float]] = [("GRAY", g, 0.0) for g in grays]
                for ax in range(6):
                    items.append(("COL", float(ax), 1.0))
                if std == "SDR":
                    items.append(("COL75", 0.0, 1.0))
                elif std == "HDR10":
                    items.append(("COL", 0.0, 0.56))  # Red P3 56%
                for bi in range(6):
                    items.append(("BLIND", float(bi), 0.0))
                for kind, a1, a2 in items:
                    out_ts = dlna_tmp / f"p_{idx_ts}.ts"
                    idx_ts += 1
                    dlna_meta.append((std, lim, kind, a1, a2, out_ts))
                    q_dlna.append(f"DLNAPATCH\t{std}\t{lim}\t{kind}\t{a1}\t{a2}\t{cache_dir}\t{out_ts}")
        add_block("dlna_e2e", q_dlna)

    # Run D65Cal oracle in a single subprocess batch
    out = run_oracle(queries)

    def block(name: str) -> list[str]:
        s, e = slices[name]
        return out[s:e]

    results: list[tuple[str, int, str, str, bool]] = []

    # Verify 1) 10,000 RGB -> XYZ -> Lab
    max_xyz_err = 0.0
    max_lab_err = 0.0
    cursor = 0
    rgb_out = block("rgb2lab")
    for tag, cname, pts in rgb_data:
        cs = colour.RGB_COLOURSPACES[cname]
        ref_xyz = pts @ cs.matrix_RGB_to_XYZ.T
        ref_lab = colour.XYZ_to_Lab(ref_xyz, illuminant=d65_xy)
        parsed = np.array([[float(v) for v in rgb_out[cursor + i].split("\t")] for i in range(len(pts))])
        cursor += len(pts)
        max_xyz_err = max(max_xyz_err, float(np.max(np.abs(parsed[:, :3] - ref_xyz))))
        max_lab_err = max(max_lab_err, float(np.max(np.abs(parsed[:, 3:] - ref_lab))))
    results.append(("RGB → XYZ (Rec.709 / P3-D65 / BT.2020)", 10000, f"{max_xyz_err:.2e}", "< 1e-6", max_xyz_err < 1e-6))
    results.append(("XYZ → CIE L*a*b* (D65)", 10000, f"{max_lab_err:.2e}", "< 1e-4", max_lab_err < 1e-4))

    # Verify 1b) 2,000 random CIEDE2000
    de_out = np.array([float(v) for v in block("de00_rand")])
    de_ref = colour.difference.delta_E_CIE2000(lab_a, lab_b)
    max_de_rand = float(np.max(np.abs(de_out - de_ref)))
    results.append(("CIEDE2000 (campioni casuali Lab)", 2000, f"{max_de_rand:.2e}", "< 1e-6", max_de_rand < 1e-6))

    # Verify 2) All 1,024 10-bit PQ levels (forward EOTF + inverse EOTF vs colour-science)
    pq_out = np.array([[float(v) for v in line.split("\t")] for line in block("pq1024")])
    codes10 = np.arange(1024, dtype=float) / 1023.0
    ref_nits = colour.models.eotf_ST2084(codes10)
    ref_inv = colour.models.eotf_inverse_ST2084(ref_nits)
    max_pq_nits = float(np.max(np.abs(pq_out[:, 0] - ref_nits)))
    max_pq_inv = float(np.max(np.abs(pq_out[:, 1] - ref_inv)))
    results.append(("SMPTE ST.2084 PQ EOTF + Inv (1024 livelli 10-bit)", 1024, f"{max_pq_nits:.2e} nit · inv {max_pq_inv:.2e}", "< 1e-5 nit & < 1e-12", max_pq_nits < 1e-5 and max_pq_inv < 1e-12))

    # Verify 3) All 256 8-bit SDR levels across BT.1886, presets (1.8/2.0/2.2/2.4/2.6), bounds (1.60/3.00), and custom (1.95/2.15)
    sdr_out = np.array([[float(v) for v in line.split("\t")] for line in block("sdr256")])
    c8 = np.arange(256, dtype=float) / 255.0
    ref_sdr_list = []
    ref_inv_list = []
    for gamma in sdr_gammas:
        if gamma == 0.0:
            ref_y = colour.models.eotf_BT1886(c8, L_B=0.01, L_W=100.0)
        else:
            ref_y = 100.0 * np.power(c8, gamma)
        ref_sdr_list.append(ref_y)
        ref_inv_list.append(c8)
    ref_sdr = np.concatenate(ref_sdr_list)
    ref_sdr_inv = np.concatenate(ref_inv_list)
    max_sdr_err = float(np.max(np.abs(sdr_out[:, 0] - ref_sdr)))
    max_sdr_inv = float(np.max(np.abs(sdr_out[:, 1] - ref_sdr_inv)))
    results.append((
        "SDR EOTF + Inv (BT.1886 / 1.60–3.00 incl. 1.95, 2.15 · 256×10)",
        len(sdr_gammas) * 256,
        f"{max_sdr_err:.2e} nit · inv {max_sdr_inv:.2e}",
        "< 1e-8 nit & < 1e-12",
        max_sdr_err < 1e-8 and max_sdr_inv < 1e-12,
    ))

    # Verify 4) All 34 official Sharma (2005) CIEDE2000 pairs
    sh_out = np.array([float(v) for v in block("sharma34")])
    sh_ref = np.array([r[6] for r in SHARMA_34])
    max_sharma = float(np.max(np.abs(sh_out - sh_ref)))
    results.append(("CIEDE2000 · 34 coppie Sharma, Wu & Dalal (2005)", 34, f"{max_sharma:.6f}", "< 0.0001", max_sharma < 1e-4))

    # Verify 5) ITU-R BT.2100 ICtCp & BT.2124 Delta E ITP
    ic_out = np.array([[float(v) for v in line.split("\t")] for line in block("ictcp")])
    ic_ref1 = colour.models.RGB_to_ICtCp(hdr_rgb1, method="ITU-R BT.2100-2 PQ")
    ic_ref2 = colour.models.RGB_to_ICtCp(hdr_rgb2, method="ITU-R BT.2100-2 PQ")
    max_ictcp = float(np.max(np.abs(ic_out - ic_ref1)))
    itp_out = np.array([float(v) for v in block("itp")])
    itp_ref = colour.difference.delta_E_ITP(ic_ref1, ic_ref2)
    max_itp = float(np.max(np.abs(itp_out - itp_ref)))
    results.append(("ITU-R BT.2100 ICtCp (PQ 0.01–4000 nit)", 500, f"{max_ictcp:.2e}", "< 1e-5", max_ictcp < 1e-5))
    results.append(("ITU-R BT.2124 ΔE ITP", 500, f"{max_itp:.2e}", "< 1e-3", max_itp < 1e-3))

    # Verify 6) Ohno (2013) CCT + Duv across 200 points (2000K..20000K)
    cct_out = np.array([[float(v) for v in line.split("\t")] for line in block("cct_duv")])
    cct_ref = np.array([[p[2], p[3]] for p in cct_xy_pts])
    max_cct_err = float(np.max(np.abs(cct_out[:, 0] - cct_ref[:, 0])))
    max_duv_err = float(np.max(np.abs(cct_out[:, 1] - cct_ref[:, 1])))
    # Check tighter accuracy near display white (4000K..10000K)
    mid_mask = (cct_ref[:, 0] >= 4000.0) & (cct_ref[:, 0] <= 10000.0)
    mid_cct_err = float(np.max(np.abs(cct_out[mid_mask, 0] - cct_ref[mid_mask, 0])))
    mid_duv_err = float(np.max(np.abs(cct_out[mid_mask, 1] - cct_ref[mid_mask, 1])))
    results.append(("Ohno (2013) CCT (4000–10000 K / 2000–20000 K)", 200, f"{mid_cct_err:.2f} K (full {max_cct_err:.2f} K)", "< 3 K (mid)", mid_cct_err < 3.0 and max_cct_err < 25.0))
    results.append(("Ohno (2013) Duv (CIE 1960 UCS)", 200, f"{mid_duv_err:.6f} (full {max_duv_err:.6f})", "< 0.0002", mid_duv_err < 2e-4 and max_duv_err < 5e-4))

    # Verify 7) All 24 BabelColor Average patches (Bradford D50->D65 -> Rec.709 & BT.2020)
    cc_out = block("cc24")
    babel = colour.CCS_COLOURCHECKERS["BabelColor Average"]
    m_brad = colour.adaptation.matrix_chromatic_adaptation_VonKries(colour.xy_to_XYZ(babel.illuminant), d65_xyz, transform="Bradford")
    max_cc_de = 0.0
    any_cc_grey = False
    for hdr_idx, hdr in enumerate((0, 1)):
        ref_w = 203.0 if hdr else 100.0
        cname = "ITU-R BT.2020" if hdr else "ITU-R BT.709"
        cs = colour.RGB_COLOURSPACES[cname]
        for idx, (_, xyY_d50) in enumerate(babel.data.items()):
            vals = cc_out[hdr_idx * 24 + idx].split("\t")
            tx, ty, tY, is_grey = float(vals[3]), float(vals[4]), float(vals[5]), int(vals[6])
            if is_grey != 0:
                any_cc_grey = True
            xyz_ref = (m_brad @ colour.xyY_to_XYZ(xyY_d50)) * ref_w
            rgb_ref = np.maximum(0.0, cs.matrix_XYZ_to_RGB @ xyz_ref)
            # Quantize identically to 8-bit BT.1886 or 10-bit PQ to compare target fidelity
            if hdr:
                e_ref = colour.models.eotf_inverse_ST2084(rgb_ref)
                q_ref = np.round(np.clip(e_ref, 0.0, 1.0) * 1023.0) / 1023.0
                xyz_q = cs.matrix_RGB_to_XYZ @ colour.models.eotf_ST2084(q_ref)
                de = float(colour.difference.delta_E_ITP(
                    colour.models.RGB_to_ICtCp(cs.matrix_XYZ_to_RGB @ colour.xyY_to_XYZ([tx, ty, tY]), method="ITU-R BT.2100-2 PQ"),
                    colour.models.RGB_to_ICtCp(cs.matrix_XYZ_to_RGB @ xyz_q, method="ITU-R BT.2100-2 PQ"),
                ))
            else:
                b_p = 0.01 ** (1.0 / 2.4); w_p = 100.0 ** (1.0 / 2.4)
                e_ref = (np.power(rgb_ref, 1.0 / 2.4) - b_p) / (w_p - b_p)
                q_ref = np.round(np.clip(e_ref, 0.0, 1.0) * 255.0) / 255.0
                xyz_q = cs.matrix_RGB_to_XYZ @ colour.models.eotf_BT1886(q_ref, L_B=0.01, L_W=100.0)
                de = float(colour.difference.delta_E_CIE2000(
                    colour.XYZ_to_Lab(colour.xyY_to_XYZ([tx, ty, tY]) / ref_w, illuminant=d65_xy),
                    colour.XYZ_to_Lab(xyz_q / ref_w, illuminant=d65_xy),
                ))
            max_cc_de = max(max_cc_de, de)
    results.append(("BabelColor 24 (Bradford D50→D65 · SDR & HDR10)", 48, f"max ΔE {max_cc_de:.4f} (grey=0)", "< 0.02 & grey=0", max_cc_de < 0.02 and not any_cc_grey))

    # Verify 8) CIE 1931 xy Constant-Luminance Saturation Sweeps (Rec.709, P3-D65, BT.2020)
    # Checks BOTH radial distance along D65->Primary AND independent hue collinearity (perpendicular xy + hue angle error)
    sat_out = block("sat_xy")
    axes = np.array([[1,0,0],[0,1,0],[0,0,1],[0,1,1],[1,0,1],[1,1,0]], dtype=float)
    max_sat_frac_err = 0.0
    max_sat_perp_err = 0.0
    max_sat_hue_deg = 0.0
    max_sat_lum_err = 0.0
    for row_idx, (hdr, ax, s, stim75, wide) in enumerate(sat_cases):
        vals = sat_out[row_idx].split("\t")
        tx, ty, tY = float(vals[3]), float(vals[4]), float(vals[5])
        gamut_name = "ITU-R BT.2020" if wide else ("Display P3" if hdr else "ITU-R BT.709")
        cs = colour.RGB_COLOURSPACES[gamut_name]
        level = (203.0 * (0.75 if stim75 else 1.0)) if hdr else (colour.models.eotf_BT1886(0.75, L_B=0.01, L_W=100.0) if stim75 else 100.0)
        xyz100 = cs.matrix_RGB_to_XYZ @ (axes[ax] * level)
        xp, yp, Yref = colour.XYZ_to_xyY(xyz100)
        vx, vy = float(xp - d65_xy[0]), float(yp - d65_xy[1])
        mx, my = float(tx - d65_xy[0]), float(ty - d65_xy[1])
        dist_full = float(np.hypot(vx, vy))
        dist_meas = float(np.hypot(mx, my))
        frac_err = abs(dist_meas / dist_full - s) * 100.0 # percentage points (quantized 8/10-bit)
        # Independent hue check: perpendicular distance to D65->Primary line + angular deviation (deg)
        perp_err = abs(vx * my - vy * mx) / max(1e-12, dist_full)
        cos_ang = np.clip((vx * mx + vy * my) / max(1e-12, dist_full * dist_meas), -1.0, 1.0)
        hue_deg = float(np.degrees(np.arccos(cos_ang)))
        lum_err = abs(tY - Yref) / max(1e-6, Yref) * 100.0
        max_sat_frac_err = max(max_sat_frac_err, frac_err)
        max_sat_perp_err = max(max_sat_perp_err, perp_err)
        max_sat_hue_deg = max(max_sat_hue_deg, hue_deg)
        max_sat_lum_err = max(max_sat_lum_err, lum_err)
    results.append(("Saturazioni CIE xy (distanza + tinta + Y)", len(sat_cases), f"r ±{max_sat_frac_err:.2f}% · ⊥ {max_sat_perp_err:.4f} ({max_sat_hue_deg:.2f}°) · Y ±{max_sat_lum_err:.2f}%", "< 1.5% / < 1.5° (8-bit)", max_sat_frac_err < 1.5 and max_sat_perp_err < 0.0025 and max_sat_hue_deg < 1.5 and max_sat_lum_err < 2.5))

    # Verify 9) Non-standard custom SDR gamma (1.95 & 2.15) propagation in ColorChecker 24 & CMS Saturations
    cs709 = colour.RGB_COLOURSPACES["ITU-R BT.709"]
    cc_cust_out = block("cc24_custom_gamma")
    max_cc_cust_de = 0.0
    for g_idx, cg in enumerate(custom_gammas):
        for idx, (_, xyY_d50) in enumerate(babel.data.items()):
            vals = cc_cust_out[g_idx * 24 + idx].split("\t")
            tx, ty, tY = float(vals[3]), float(vals[4]), float(vals[5])
            xyz_ref = (m_brad @ colour.xyY_to_XYZ(xyY_d50)) * 100.0
            rgb_ref = np.maximum(0.0, cs709.matrix_XYZ_to_RGB @ xyz_ref)
            e_ref = np.power(rgb_ref / 100.0, 1.0 / cg)
            q_ref = np.round(np.clip(e_ref, 0.0, 1.0) * 255.0) / 255.0
            xyz_q = cs709.matrix_RGB_to_XYZ @ (100.0 * np.power(q_ref, cg))
            de = float(colour.difference.delta_E_CIE2000(
                colour.XYZ_to_Lab(colour.xyY_to_XYZ([tx, ty, tY]) / 100.0, illuminant=d65_xy),
                colour.XYZ_to_Lab(xyz_q / 100.0, illuminant=d65_xy),
            ))
            max_cc_cust_de = max(max_cc_cust_de, de)

    sat_cust_out = block("sat_custom_gamma")
    max_cs_r = 0.0
    max_cs_hue = 0.0
    max_cs_y = 0.0
    for row_idx, (cg, ax, s, stim75) in enumerate(sat_custom_cases):
        vals = sat_cust_out[row_idx].split("\t")
        tx, ty, tY = float(vals[3]), float(vals[4]), float(vals[5])
        level = (100.0 * (0.75 ** cg)) if stim75 else 100.0
        xyz100 = cs709.matrix_RGB_to_XYZ @ (axes[ax] * level)
        xp, yp, Yref = colour.XYZ_to_xyY(xyz100)
        vx, vy = float(xp - d65_xy[0]), float(yp - d65_xy[1])
        mx, my = float(tx - d65_xy[0]), float(ty - d65_xy[1])
        dist_full = float(np.hypot(vx, vy))
        dist_meas = float(np.hypot(mx, my))
        max_cs_r = max(max_cs_r, abs(dist_meas / dist_full - s) * 100.0)
        cos_ang = np.clip((vx * mx + vy * my) / max(1e-12, dist_full * dist_meas), -1.0, 1.0)
        max_cs_hue = max(max_cs_hue, float(np.degrees(np.arccos(cos_ang))))
        max_cs_y = max(max_cs_y, abs(tY - Yref) / max(1e-6, Yref) * 100.0)
    results.append((
        "Gamma SDR custom 1.95 & 2.15 (CC24 + CMS 75%/100%)",
        len(cc_cust_out) + len(sat_custom_cases),
        f"CC24 ΔE {max_cc_cust_de:.4f} · CMS r ±{max_cs_r:.2f}% · {max_cs_hue:.2f}° · Y ±{max_cs_y:.2f}%",
        "ΔE < 0.02 · r/° < 1.5",
        max_cc_cust_de < 0.02 and max_cs_r < 1.5 and max_cs_hue < 1.5 and max_cs_y < 2.5,
    ))

    # Verify 10) ITU-R BT.2100-2 HLG EOTF + Inv (grays 10-bit × 3 (Lw, Lb))
    from colour.models.rgb.transfer_functions import itur_bt_2100 as bt2100
    hlg_g_out = np.array([[float(v) for v in line.split("\t")] for line in block("hlg_gray")])
    c10 = np.arange(1024, dtype=float) / 1023.0
    max_hlg_g_nits = 0.0
    max_hlg_g_inv = 0.0
    cursor = 0
    for lw, lb in hlg_gray_envs:
        ref_fd = bt2100.eotf_BT2100_HLG(c10, L_B=lb, L_W=lw, method="ITU-R BT.2100-2")
        ref_ep = bt2100.eotf_inverse_BT2100_HLG(ref_fd, L_B=lb, L_W=lw, method="ITU-R BT.2100-2")
        chunk = hlg_g_out[cursor:cursor + 1024]
        cursor += 1024
        max_hlg_g_nits = max(max_hlg_g_nits, float(np.max(np.abs(chunk[:, 0] - ref_fd))))
        max_hlg_g_inv = max(max_hlg_g_inv, float(np.max(np.abs(chunk[:, 1] - ref_ep))))
    results.append((
        "ITU-R BT.2100-2 HLG EOTF + Inv (1024×3)",
        len(hlg_g_out),
        f"{max_hlg_g_nits:.2e} nit · inv {max_hlg_g_inv:.2e}",
        "< 1e-8 nit & < 1e-11",
        max_hlg_g_nits < 1e-8 and max_hlg_g_inv < 1e-11,
    ))

    # Verify 11) ITU-R BT.2100-2 HLG 3D RGB coupled OOTF + Inv
    hlg_rgb_out = np.array([[float(v) for v in line.split("\t")] for line in block("hlg_rgb")])
    ref_rgb_fd = bt2100.eotf_BT2100_HLG(hlg_rgb_pts, L_B=0.044, L_W=1000.0, method="ITU-R BT.2100-2")
    ref_rgb_ep = bt2100.eotf_inverse_BT2100_HLG(ref_rgb_fd, L_B=0.044, L_W=1000.0, method="ITU-R BT.2100-2")
    max_hlg_rgb_nits = float(np.max(np.abs(hlg_rgb_out[:, :3] - ref_rgb_fd)))
    max_hlg_rgb_inv = float(np.max(np.abs(hlg_rgb_out[:, 3:] - ref_rgb_ep)))
    results.append((
        "ITU-R BT.2100-2 HLG 3D RGB OOTF + Inv",
        len(hlg_rgb_out),
        f"{max_hlg_rgb_nits:.2e} nit · inv {max_hlg_rgb_inv:.2e}",
        "< 1e-8 nit & < 1e-11",
        max_hlg_rgb_nits < 1e-8 and max_hlg_rgb_inv < 1e-11,
    ))

    # Verify 12) Orthogonal ΔE_ITP decomposition
    itp_p_out = np.array([[float(v) for v in line.split("\t")] for line in block("itp_parts")])
    ref_ic_a = colour.XYZ_to_ICtCp(itp_a)
    ref_ic_b = colour.XYZ_to_ICtCp(itp_b)
    ref_itp_vals = colour.difference.delta_E_ITP(ref_ic_a, ref_ic_b)
    pyth = np.hypot(itp_p_out[:, 1], itp_p_out[:, 2])
    max_pyth_self = float(np.max(np.abs(pyth - itp_p_out[:, 0])))
    max_itp_tot = float(np.max(np.abs(itp_p_out[:, 0] - ref_itp_vals)))
    max_pure_y_dc = float(np.max(itp_p_out[:20, 2]))
    results.append((
        "Decomposizione ortogonale ΔE ITP (ΔE_I²+ΔE_C²)",
        len(itp_p_out),
        f"self {max_pyth_self:.2e} · ref {max_itp_tot:.2e} · dC@Y {max_pure_y_dc:.2e}",
        "self<1e-12 · ref<1e-5 · dC@Y<1e-9",
        max_pyth_self < 1e-12 and max_itp_tot < 1e-5 and max_pure_y_dc < 1e-9,
    ))

    # Verify 13) ITU-R BT.2100-2 / BT.2100-3 Note 5f piecewise HLG system gamma
    hlg_g_vals = [float(v) for v in block("hlg_gamma")]
    max_note5f_err = 0.0
    for lw, got in zip(hlg_gamma_lws, hlg_g_vals):
        if 400.0 <= lw <= 2000.0:
            ref_g = 1.2 + 0.42 * np.log10(lw / 1000.0)
        else:
            ref_g = 1.2 * (1.111 ** np.log2(lw / 1000.0))
        max_note5f_err = max(max_note5f_err, abs(got - ref_g))
    results.append((
        "HLG System Gamma Note 5f (200–10000 nit)",
        len(hlg_gamma_lws),
        f"{max_note5f_err:.2e}",
        "< 1e-12",
        max_note5f_err < 1e-12,
    ))

    # Verify 14) End-to-end DLNA HEVC MPEG-TS (FFmpeg decode -> colour-science YCbCr→RGB→EOTF→XYZ→ΔE)
    if dlna_tmp is not None:
        try:
            dlna_out = block("dlna_e2e")
            w_f, h_f = 1920, 1080
            cw_f, ch_f = w_f // 2, h_f // 2
            y_bytes = w_f * h_f * 2
            c_bytes = cw_f * ch_f * 2
            max_lsb = 0
            max_sdr_de = 0.0
            max_hdr_de = 0.0
            k709 = colour.WEIGHTS_YCBCR["ITU-R BT.709"]
            k2020 = colour.WEIGHTS_YCBCR["ITU-R BT.2020"]
            cs709 = colour.RGB_COLOURSPACES["ITU-R BT.709"]
            cs2020 = colour.RGB_COLOURSPACES["ITU-R BT.2020"]
            for (std, lim, kind, a1, a2, out_ts), line in zip(dlna_meta, dlna_out):
                vals = line.split("\t")
                tgt_xyz = np.array([float(vals[0]), float(vals[1]), float(vals[2])])
                y_exp, cb_exp, cr_exp = int(vals[3]), int(vals[4]), int(vals[5])
                dec = subprocess.run(
                    [ffmpeg_exe, "-hide_banner", "-loglevel", "error", "-i", str(out_ts),
                     "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "yuv420p10le", "pipe:1"],
                    capture_output=True, check=True,
                )
                buf = dec.stdout
                if len(buf) != y_bytes + 2 * c_bytes:
                    raise RuntimeError(f"Decoded frame size mismatch: {len(buf)}")
                y_plane = np.frombuffer(buf, dtype="<u2", count=w_f * h_f, offset=0).reshape((h_f, w_f))
                cb_plane = np.frombuffer(buf, dtype="<u2", count=cw_f * ch_f, offset=y_bytes).reshape((ch_f, cw_f))
                cr_plane = np.frombuffer(buf, dtype="<u2", count=cw_f * ch_f, offset=y_bytes + c_bytes).reshape((ch_f, cw_f))
                y_dec = int(y_plane[h_f // 2, w_f // 2])
                cb_dec = int(cb_plane[ch_f // 2, cw_f // 2])
                cr_dec = int(cr_plane[ch_f // 2, cw_f // 2])
                max_lsb = max(max_lsb, abs(y_dec - y_exp), abs(cb_dec - cb_exp), abs(cr_dec - cr_exp))
                k_mat = k709 if std == "SDR" else k2020
                rgb_sig = np.clip(
                    colour.YCbCr_to_RGB(np.array([y_dec, cb_dec, cr_dec], dtype=float),
                                        K=k_mat, in_bits=10, in_legal=True, in_int=True),
                    0.0, 1.0,
                )
                if std == "SDR":
                    rgb_lin = colour.models.eotf_BT1886(rgb_sig, L_B=0.01, L_W=100.0)
                    dec_xyz = cs709.matrix_RGB_to_XYZ @ rgb_lin
                    de = float(colour.difference.delta_E_CIE2000(
                        colour.XYZ_to_Lab(dec_xyz / 100.0, illuminant=d65_xy),
                        colour.XYZ_to_Lab(tgt_xyz / 100.0, illuminant=d65_xy),
                    ))
                    max_sdr_de = max(max_sdr_de, de)
                elif std == "HDR10":
                    rgb_lin = colour.models.eotf_ST2084(rgb_sig)
                    dec_xyz = cs2020.matrix_RGB_to_XYZ @ rgb_lin
                    de = float(colour.difference.delta_E_ITP(
                        colour.models.RGB_to_ICtCp(cs2020.matrix_XYZ_to_RGB @ dec_xyz, method="ITU-R BT.2100-2 PQ"),
                        colour.models.RGB_to_ICtCp(cs2020.matrix_XYZ_to_RGB @ tgt_xyz, method="ITU-R BT.2100-2 PQ"),
                    ))
                    max_hdr_de = max(max_hdr_de, de)
                else:
                    rgb_lin = bt2100.eotf_BT2100_HLG(rgb_sig, L_B=0.044, L_W=1000.0, method="ITU-R BT.2100-2")
                    dec_xyz = cs2020.matrix_RGB_to_XYZ @ rgb_lin
                    de = float(colour.difference.delta_E_ITP(
                        colour.models.RGB_to_ICtCp(cs2020.matrix_XYZ_to_RGB @ dec_xyz, method="ITU-R BT.2100-2 PQ"),
                        colour.models.RGB_to_ICtCp(cs2020.matrix_XYZ_to_RGB @ tgt_xyz, method="ITU-R BT.2100-2 PQ"),
                    ))
                    max_hdr_de = max(max_hdr_de, de)
            results.append((
                "DLNA E2E FFmpeg HEVC → decode → colour-science",
                len(dlna_meta),
                f"{max_lsb} LSB · ΔE00 {max_sdr_de:.2e} · ΔE_ITP {max_hdr_de:.2e}",
                "0 LSB · ΔE < 1e-3",
                max_lsb == 0 and max_sdr_de < 1e-3 and max_hdr_de < 1e-3,
            ))
        finally:
            shutil.rmtree(dlna_tmp, ignore_errors=True)

    # Print console table and save Markdown independent numerical validation report
    all_pass = all(r[4] for r in results)
    md = [
        "# D65Cal — Independent Numerical Validation Report",
        "",
        f"- **Independent Oracle:** [`colour-science`](https://github.com/colour-science/colour) `{colour.__version__}` (Python {sys.version.split()[0]}, zero shared code with D65Cal C#)",
        f"- **Target Binary Verified:** `Test.exe --oracle` (same compiled `ColorScience.cs` / `Models.cs` / `Patterns.cs` used in `D65Cal.exe`)",
        f"- **Overall Verdict:** **{'PASS (ALL ' + str(len(results)) + ' NUMERICAL SUITES PASSED)' if all_pass else 'FAIL'}**",
        f"- **Scope Note:** Independent numerical verification of colorimetric transforms and target generators (not a formal accredited ISO/NIST laboratory certification).",
        "",
        "| Suite di Validazione | Campioni | Scarto Massimo Misurato | Tolleranza | Esito |",
        "| :--- | ---: | :--- | :--- | :---: |",
    ]
    print("\nD65Cal Independent Numerical Validation vs colour-science " + colour.__version__)
    print("=" * 88)
    for name, n, err, tol, ok in results:
        tag = "PASS" if ok else "FAIL"
        print(f"[{tag}] {name:<50s} n={n:<5d} max={err:<26s} (tol {tol})")
        md.append(f"| {name} | {n:,} | `{err}` | `{tol}` | **{'PASS' if ok else 'FAIL'}** |")
    md.extend([
        "",
        "## Reproducibility (Pinned Dependencies)",
        "",
        "```cmd",
        "build.cmd",
        "uv run --with-requirements validation/requirements.txt python validation/verify_metrology.py",
        "```",
        "",
    ])
    REPORT_MD.write_text("\n".join(md), encoding="utf-8")
    print("=" * 88)
    print(f"Report written to {REPORT_MD} | Overall: {'PASS' if all_pass else 'FAIL'}")
    return 0 if all_pass else 1


if __name__ == "__main__":
    raise SystemExit(main())
