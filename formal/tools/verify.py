#!/usr/bin/env python3
"""ProGPU-Lean Production Verification CLI."""

from __future__ import annotations

import argparse
import shutil
import subprocess
import sys
import time
from pathlib import Path


ORACLE_VECTORS: list[tuple[str, str]] = [
    ("ping", "pong"),
    ("struct_size GpuUniforms", "224"),
    ("struct_size GpuMaskSamplingUniforms", "96"),
    ("struct_size GpuMaskChainUniforms", "288"),
    ("struct_size VectorVertex", "56"),
    ("struct_size Brush", "256"),
    ("struct_size GradientStop", "32"),
    ("struct_size GpuSolidBoxInstance", "64"),
    ("struct_size GpuStrokeInstance", "32"),
    ("struct_size GpuMonotoneAreaInstance", "48"),
    ("struct_size GpuGlyphInstance", "96"),
    ("struct_size GpuUprightGlyphInstance", "32"),
    ("struct_size BlurEffects", "912"),
    ("struct_size WpfEffectUniforms", "560"),
    ("struct_size HitTestPrimitive", "128"),
    ("dynamic_stride 96 256", "256"),
    ("dynamic_stride 288 256", "512"),
    ("dynamic_stride 48 256", "256"),
    ("pack_solid_box 12345 7 1 0 1", "1459630137 12345 7 1 0 1"),
    ("pack_stroke 2 3 1 1", "62 2 3 1 1"),
    ("pack_upright_style 500 42", "44040692 500 42"),
    ("pd_src_over 0 0 120 200", "120 200"),
    ("pd_src_over 100 255 120 200", "100 255"),
    ("unpremul_clamped 200 100", "255"),
    ("unpremul_clamped 100 200", "127"),
    ("rop3 204 17 170 85", "170"),
    ("rop3 102 0 170 85", "255"),
    ("rgb_fir5 200 200 200", "200"),
    ("rgb_fir5 255 255 255", "255"),
    ("rgb_fir5 0 0 0", "0"),
    ("flags_guarded 0 0 0 5", "-1 0 0 0 0"),
    ("flags_guarded 1 1 0 14", "225 1 1 0 14"),
    ("flags_guarded 0 2 1 3", "10 0 2 1 0"),
    ("round_class8 13 256", "16"),
    ("round_class8 3 256", "8"),
    ("script_range_pack 2304 2431 7", "30791423756544 2304 2431 7"),
    ("scissor_intersect 10 20 100 80 50 40 100 100", "50 40 60 60"),
    ("level_cell 3 1 1", "3"),
    ("level_cell 3 1 2", "4"),
    ("hmtx_index 50 10", "9"),
    ("minstd_schrage 1", "48271"),
    ("minstd_schrage 100000", "532132706"),
    ("dx_binding ps cbv 0", "512"),
    ("dx_binding ps srv 1", "577"),
    ("dx_binding ps sampler 0", "768"),
    ("tile_addr 1 -1 4", "3"),
    ("tile_addr 2 -1 4", "0"),
    ("tile_addr 3 5 4", "none"),
    ("shadow_pack 15", "3 3"),
    ("halfplane_cross -16383 16383 16383", "1073610756"),
    ("shader_count", "145"),
    ("text_unit_count", "58"),
    ("bidi_visual_valid 126", "1"),
    ("bidi_visual_valid 127", "0"),
    ("grapheme_index 1114111 155", "8703 28671"),
    ("utf16_surrogate 128512", "55357 56832 128512"),
    ("hangul_pack 5 3", "805306373 3 5"),
    ("stch_clamp 500 10 2", "123"),
    ("simd_add_ovf 2147483647 1", "1"),
    ("simd_add_ovf 1000 2000", "0"),
    ("layout_cap 12 1", "13"),
    ("tab_advance 40 40", "40"),
    ("tom_track 5 3 4 2 0", "3"),
    ("tom_track 5 3 4 2 1", "5"),
    ("cmap12_valid 10 136", "1"),
    ("avar_clamp 20000", "16384"),
    ("ft_mul_fix -100 65536", "-100"),
    ("round_half_pos -32", "0"),
    ("quarter_phase -1", "-1 3"),
    ("sfnt_checksum 0", "2981146554"),
    ("codebase_unit_count", "108"),
    ("effect_ping_pong 3 0", "3 0 1 1"),
    ("effect_ping_pong 1 1", "1 0 2 0"),
    ("buffer_capacity 512 900 256 1000", "1000"),
    ("buffer_capacity 0 1025 256 1024", "err"),
    ("mil_valid 8 8", "1"),
    ("mil_valid 10 20", "0"),
    ("hit_page_layout 1 1 1 2", "112 144 160 256"),
    ("wavefront_grid 1920 1080", "120 68 8160"),
    ("canvas_axis 0 0 0 0 1", "1"),
    ("canvas_axis 0 0 1 0 1", "0"),
    ("zlib_valid 120 156", "1"),
    ("zlib_valid 120 187", "0"),
    ("adam7_total 13 17", "221"),
    ("paeth 10 20 15", "15"),
    ("gif_lzw_ok 2", "1"),
    ("gif_lzw_ok 1", "0"),
    ("premul_u8 200 100", "78"),
    ("d3d9_reg_type 2684356608", "10"),
    ("align_row_256 65 4", "512"),
    ("mip_dim 1024 31", "1"),
    ("media_frame_ts 44101 44100", "1000022"),
    ("win2d_fits_i32 2147483648", "0"),
    ("wgsl_escape ref", "_ref"),
    ("safe_zoom 9900 100", "9800 10000"),
    ("hipow2 1000", "512"),
    ("euclid_aa_sq 3 4", "25 7"),
    ("euclid_aa_sq 5 0", "25 5"),
    ("linear_aa_cov -50 100 255", "255"),
    ("linear_aa_cov 100 1 255", "0"),
    ("corner_clamp_safe 12 -1 10", "0"),
    ("corner_clamp_safe 12 20 8", "8"),
    ("glyph_precull_exact -280 50 0 -20 300 40 0 0 100 100", "1"),
    ("glyph_precull_exact -400 50 0 -20 300 40 0 0 100 100", "0"),
    ("align8 13", "16"),
    ("align8 16", "16"),
    ("win32_len 2147483647", "2147483647"),
    ("win32_len 2147483648", "err"),
    ("dupenv_slice 0 0 5 100", "4"),
    ("dupenv_slice 0 0 1 100", "none"),
    ("browser_grow 256 200 100", "512"),
    ("browser_grow 256 67108860 10", "err"),
    ("dx12_rid win-x64", "1"),
    ("dx12_rid linux-x64", "0"),
    ("adler32_step 1 0 65", "4325442"),
    ("hex_nibble 15", "255"),
    ("dash_eff 3", "6"),
    ("wg16 17", "2"),
    ("rgb8_luma 100 200 255", "185"),
    ("ui_batch_savings 4096", "131072"),
    ("quad_batches 1025", "3"),
    ("doubling_copies 10", "1023"),
    ("pack_2x16 123 456", "29884539"),
    ("mipmap_total_pixels 1048576 10", "1398101"),
    ("scratch_vram_saved 256 256 1920 1080", "8032256"),
    ("draw_sort_key 5 13", "93"),
    ("pack_f16_normal 1199566848", "31743"),
    ("align_up_sat 100 256 1000", "256"),
    ("align_up_sat 999 256 1000", "1000"),
    ("atlas_height_class 13", "16"),
    ("atlas_height_class 508 512", "508"),
    ("subpixel_quarter 1", "0 0"),
    ("subpixel_quarter 3", "0 2"),
    ("subpixel_quarter 19", "2 2"),
    ("clip_pixel_extent -10", "10"),
    ("drop_shadow_taps 500", "66049"),
    ("drop_shadow_taps 500 0", "257"),
    ("readback_alloc_cap 4096 1024", "4096 0"),
    ("readback_alloc_cap 1024 4096", "4096 1"),
    ("ieee_f32_class 0", "zero"),
    ("ieee_f32_class 2147483648", "zero"),
    ("ieee_f32_class 1", "subnormal"),
    ("ieee_f32_class 1065353216", "normal"),
    ("ieee_f32_class 2139095040", "inf"),
    ("ieee_f32_class 2143289344", "nan"),
    ("ieee_pack_f16 1065353216", "15360"),
    ("ieee_pack_f16 2147483648", "32768"),
    ("ieee_pack_f16 1199566848", "31743"),
    ("ieee_pack_f16 3347050496", "64511"),
    ("ieee_pack_f16 2143289344", "0"),
    ("ieee_pack_f16 864026624", "1"),
    ("ieee_ulp_dist 1065353216 1065353217", "1"),
    ("wgsl_winding_cov 4294967295 4294967295 8", "255"),
    ("wgsl_winding_cov 1 0 1", "255"),
    ("wgsl_winding_cov 0 0 0", "0"),
    ("wgsl_pcg_next 0", "2891336453 129708002"),
    ("wgsl_blur_taps 0", "1"),
    ("wgsl_blur_taps 500", "257"),
    ("scene_scope_check save,push_layer,pop_layer,restore", "ok"),
    ("scene_scope_check save,push_layer,restore", "err"),
    ("scene_scope_check save", "unclosed"),
    ("native_abi_const abi_version", "5"),
    ("native_abi_const stream_magic", "827541328"),
    ("native_abi_const max_stack", "64"),
    ("native_abi_const max_layers", "16"),
    ("native_abi_const text_scalar_size", "16"),
    ("native_abi_const text_feature_size", "16"),
    ("native_abi_const text_glyph_size", "32"),
    ("native_abi_const engine_flags_mask", "1023"),
    ("struct_size FrameCaptureOptions", "72"),
    ("struct_size FrameCaptureSummary", "136"),
    ("pgfc_total_bytes 2 52 16 256", "664"),
    ("timestamp_pair 7 16", "14 15"),
    ("timestamp_pair 16 16", "none"),
    ("timestamp_pair 2047 2048", "4094 4095"),
    ("timestamp_pair 0 2049", "none"),
    ("timestamp_dur_ns 1000 1150 10 1", "1500"),
    ("timestamp_dur_ns 100 250 25 2", "1875"),
    ("timestamp_dur_ns 2000 1000 10 1", "0"),
    ("overdraw_accum 0 0", "0 none"),
    ("overdraw_accum 1 2", "3 2"),
    ("overdraw_accum 200 200", "255 5"),
    ("budget_util_bps 86016 16777216", "51"),
    ("budget_within_limits 16777216 4194304 4194304 16000000 6 3500 86016 16384 5700 3 1500", "1"),
    ("budget_within_limits 16777216 4194304 4194304 16000000 6 3500 20000000 16384 5700 3 1500", "0"),
    ("budget_within_limits 1000 0 2000 0 0 0 500 0 0 0 0", "0"),
    ("replay_gate_passes 11 22 33 44 55 66 11 22 33 44 55 66 1 1", "1"),
    ("replay_gate_passes 11 22 33 44 55 66 11 22 33 0 55 66 1 0", "0"),
    ("replay_gate_passes 11 22 33 44 55 66 11 22 33 44 0 66 1 1", "0"),
]


def run_step(label: str, cmd: list[str], cwd: Path) -> float:
    t0 = time.monotonic()
    print(f"[progpu-verify] >> {label}: {' '.join(cmd)}")
    res = subprocess.run(cmd, cwd=str(cwd))
    dt = time.monotonic() - t0
    if res.returncode != 0:
        raise RuntimeError(f"{label} failed with exit code {res.returncode} ({dt:.2f}s)")
    print(f"[progpu-verify] OK {label} ({dt:.2f}s)")
    return dt


def run_oracle_tests(formal_dir: Path) -> float:
    t0 = time.monotonic()
    stdin_payload = "\n".join(q for q, _ in ORACLE_VECTORS) + "\n"
    proc = subprocess.run(
        ["lake", "env", "lean", "--run", "Oracle.lean"],
        input=stdin_payload,
        text=True,
        capture_output=True,
        cwd=str(formal_dir),
    )
    if proc.returncode != 0:
        raise RuntimeError(f"Oracle.lean exited with {proc.returncode}: {proc.stderr}")
    lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
    if len(lines) != len(ORACLE_VECTORS):
        raise RuntimeError(f"Expected {len(ORACLE_VECTORS)} oracle responses, got {len(lines)}")
    for (query, expected), actual in zip(ORACLE_VECTORS, lines):
        if actual != expected:
            raise RuntimeError(f"Oracle mismatch for {query!r}: expected {expected!r}, got {actual!r}")
    dt = time.monotonic() - t0
    print(f"[progpu-verify] OK oracle-test ({len(ORACLE_VECTORS)}/{len(ORACLE_VECTORS)} vectors verified in {dt:.3f}s)")
    return dt


def run_conformance_check(formal_dir: Path) -> float:
    t0 = time.monotonic()
    run_step("build export_conformance", ["lake", "build", "--wfail", "export_conformance"], formal_dir)
    proc = subprocess.run(
        ["lake", "exe", "export_conformance"],
        text=True,
        capture_output=True,
        cwd=str(formal_dir),
    )
    if proc.returncode != 0:
        raise RuntimeError(f"export_conformance exited with {proc.returncode}: {proc.stderr}")
    committed = formal_dir / "conformance_vectors.json"
    if not committed.is_file():
        raise RuntimeError(f"Missing committed conformance fixture: {committed}")
    expected = committed.read_text(encoding="utf-8")
    if proc.stdout != expected:
        raise RuntimeError(
            "conformance_vectors.json drift detected! Re-run: lake exe export_conformance --write conformance_vectors.json"
        )
    dt = time.monotonic() - t0
    print(f"[progpu-verify] OK conformance-vectors (zero drift vs {committed.name} in {dt:.2f}s)")
    return dt


def main() -> int:
    parser = argparse.ArgumentParser(description="ProGPU-Lean formal verification runner")
    parser.add_argument("--build", action="store_true", help="Build Lean 4 proofs (--wfail)")
    parser.add_argument("--audit", action="store_true", help="Run kernel axiom audit (0 sorry, 0 custom axioms)")
    parser.add_argument("--kernel-check", action="store_true", help="Run independent kernel replay (`lake env leanchecker --fresh ProGpuLean`)")
    parser.add_argument("--conformance", action="store_true", help="Run `lake exe export_conformance` and assert zero drift vs conformance_vectors.json")
    parser.add_argument("--write-laws", action="store_true", help="Write generated manifests/reports into formal/build/")
    parser.add_argument("--contracts", action="store_true", help="Run source-contract drift check")
    parser.add_argument("--shader-coverage", action="store_true", help="Run 100%% shader coverage & drift gate")
    parser.add_argument("--text-coverage", action="store_true", help="Run 100%% full text stack coverage & drift gate")
    parser.add_argument("--codebase-coverage", action="store_true", help="Run 100%% full codebase coverage & drift gate")
    parser.add_argument("--proof-coverage", action="store_true", help="Run detailed proof coverage & file-hygiene gate (100%% submodules, <=300L, aligned)")
    parser.add_argument("--api-coverage", action="store_true", help="Run 100%% public API surface proof coverage gate")
    parser.add_argument("--change-gate", action="store_true", help="Run shipped-code change-proof gate and gate unit tests")
    parser.add_argument("--naming", action="store_true", help="Run formal proof naming & organization gate and unit tests")
    parser.add_argument("--base-ref", default=None, help="Git base ref for shipped-code change-proof diff gate")
    parser.add_argument("--head-ref", default="HEAD", help="Git head ref for shipped-code change-proof diff gate")
    parser.add_argument("--oracle-test", action="store_true", help="Run Lean oracle self-tests")
    parser.add_argument("--ast-constants", action="store_true", help="Run AST/header/WGSL constant parity gate against Lean Oracle")
    parser.add_argument("--cross-lang-oracle", action="store_true", help="Run live C++20 and Browser/JS differential oracle tests")
    parser.add_argument("--clean", action="store_true", help="Remove formal/.lake and formal/build caches")
    parser.add_argument("--all", action="store_true", help="Run full verification pipeline")
    args = parser.parse_args()

    formal_dir = Path(__file__).resolve().parent.parent

    if not any([args.build, args.audit, args.kernel_check, args.conformance, args.write_laws, args.contracts, args.shader_coverage, args.text_coverage, args.codebase_coverage, args.proof_coverage, args.api_coverage, args.change_gate, args.naming, args.oracle_test, args.ast_constants, args.cross_lang_oracle, args.clean, args.all]):
        args.all = True

    timings: list[tuple[str, float]] = []
    try:
        if args.all or args.build:
            timings.append(("lake build --wfail", run_step("lake build --wfail", ["lake", "build", "--wfail"], formal_dir)))
        if args.kernel_check:
            try:
                import resource
                soft, hard = resource.getrlimit(resource.RLIMIT_NOFILE)
                if soft < 8192:
                    resource.setrlimit(resource.RLIMIT_NOFILE, (min(8192, hard), hard))
            except Exception:
                pass
            timings.append(("leanchecker replay", run_step("leanchecker replay", ["lake", "env", "leanchecker", "--fresh", "ProGpuLean"], formal_dir)))
        if args.all or args.audit or args.write_laws:
            cmd = ["lake", "env", "lean", "--run", "Audit.lean", "write"]
            timings.append(("kernel axiom audit", run_step("kernel axiom audit", cmd, formal_dir)))
        if args.all or args.conformance:
            timings.append(("conformance export", run_conformance_check(formal_dir)))
        if args.all or args.contracts:
            timings.append((
                "source contracts",
                run_step("source contracts", [sys.executable, str(formal_dir / "tools" / "check_contracts.py")], formal_dir),
            ))
        if args.all or args.shader_coverage:
            timings.append((
                "100% shader coverage",
                run_step("100% shader coverage", [sys.executable, str(formal_dir / "tools" / "check_shader_coverage.py")], formal_dir),
            ))
        if args.all or args.text_coverage:
            timings.append((
                "100% text stack coverage",
                run_step("100% text stack coverage", [sys.executable, str(formal_dir / "tools" / "check_text_stack_coverage.py"), "--strict-file-counts"], formal_dir),
            ))
        if args.all or args.codebase_coverage:
            timings.append((
                "100% codebase coverage",
                run_step("100% codebase coverage", [sys.executable, str(formal_dir / "tools" / "check_codebase_coverage.py"), "--strict-file-counts"], formal_dir),
            ))
        if args.all or args.proof_coverage or args.write_laws:
            pc_cmd = [
                sys.executable,
                str(formal_dir / "tools" / "proof_coverage.py"),
                "--summary",
                "--check",
                "--require-submodules-100",
                "--require-files-100",
                "--require-all-units-100",
                "--require-aligned",
                "--write",
            ]
            timings.append((
                "proof coverage & hygiene",
                run_step("proof coverage & hygiene", pc_cmd, formal_dir),
            ))
        if args.all or args.api_coverage or args.write_laws:
            api_cmd = [
                sys.executable,
                str(formal_dir / "tools" / "api_coverage.py"),
                "--summary",
                "--check",
                "--require-api-100",
                "--write",
            ]
            timings.append((
                "100% public API coverage",
                run_step("100% public API coverage", api_cmd, formal_dir),
            ))
        if args.all or args.change_gate:
            gate_cmd = [sys.executable, str(formal_dir / "tools" / "check_change_proof_gate.py")]
            if args.base_ref:
                gate_cmd.extend(["--base-ref", args.base_ref, "--head-ref", args.head_ref])
            timings.append((
                "shipped-code proof gate",
                run_step("shipped-code proof gate", gate_cmd, formal_dir),
            ))
            gate_tests = formal_dir / "tools" / "test_change_proof_gate.py"
            if gate_tests.is_file():
                timings.append((
                    "proof gate unit tests",
                    run_step("proof gate unit tests", [sys.executable, "-m", "unittest", str(gate_tests)], formal_dir),
                ))
        if args.all or args.naming:
            timings.append((
                "naming & org gate",
                run_step(
                    "naming & org gate",
                    [sys.executable, str(formal_dir / "tools" / "check_naming_and_organization.py"), "--require-laws-manifest"],
                    formal_dir,
                ),
            ))
            naming_tests = formal_dir / "tools" / "test_naming_and_organization.py"
            if naming_tests.is_file():
                timings.append((
                    "naming gate unit tests",
                    run_step("naming gate unit tests", [sys.executable, "-m", "unittest", str(naming_tests)], formal_dir),
                ))
        if args.all or args.oracle_test:
            timings.append(("oracle self-test", run_oracle_tests(formal_dir)))
        if args.all or args.ast_constants:
            timings.append((
                "AST constant parity",
                run_step("AST constant parity", [sys.executable, str(formal_dir / "tools" / "check_ast_constants.py")], formal_dir),
            ))
        if args.all or args.cross_lang_oracle:
            timings.append((
                "cross-lang live oracle",
                run_step("cross-lang live oracle", [sys.executable, str(formal_dir / "tools" / "run_cross_lang_oracles.py")], formal_dir),
            ))
        if args.clean:
            timings.append(("lake clean", run_step("lake clean", ["lake", "clean"], formal_dir)))
            build_dir = formal_dir / "build"
            if build_dir.exists():
                shutil.rmtree(build_dir)
    except RuntimeError as exc:
        print(f"[progpu-verify] ERROR: {exc}", file=sys.stderr)
        return 1

    total = sum(dt for _, dt in timings)
    print("\n=== ProGPU-Lean Verification Profile ===")
    for name, dt in timings:
        print(f"  {name:<24} {dt:>6.2f}s")
    print(f"  {'TOTAL':<24} {total:>6.2f}s")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
