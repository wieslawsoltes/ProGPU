//! GPU-free differential validation tests connecting `progpu` directly to the
//! Lean 4 `ProGpuLean` executable oracle (`formal/Oracle.lean`).
//!
//! Run with:
//!   `PROGPU_REQUIRE_LEAN_ORACLE=1 cargo test --locked --features gpu --lib lean_formal_tests`

use crate::geometry::VectorVertex;
use crate::native_scene::execution::NativeScissor;
use crate::text::paint::{
    GlyphCoverageTransfer, GlyphInstance, TextRenderingMode, test_placement_flags,
};
use std::io::Write;
use std::mem::size_of;
use std::path::PathBuf;
use std::process::{Command, Stdio};

fn formal_dir() -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("formal")
}

fn query_lean_oracle(queries: &[String]) -> Option<Vec<String>> {
    let dir = formal_dir();
    if !dir.join("Oracle.lean").is_file() {
        if std::env::var("PROGPU_REQUIRE_LEAN_ORACLE").ok().as_deref() == Some("1") {
            panic!("formal/Oracle.lean not found at {}", dir.display());
        }
        return None;
    }
    let mut child = match Command::new("lake")
        .args(["env", "lean", "--run", "Oracle.lean"])
        .current_dir(&dir)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
    {
        Ok(c) => c,
        Err(err) => {
            if std::env::var("PROGPU_REQUIRE_LEAN_ORACLE").ok().as_deref() == Some("1") {
                panic!("Failed to spawn ProGPU Lean oracle: {err}");
            }
            return None;
        }
    };
    {
        let mut stdin = child.stdin.take().expect("oracle stdin");
        for q in queries {
            writeln!(stdin, "{q}").expect("write oracle query");
        }
    }
    let out = child.wait_with_output().expect("wait oracle");
    assert!(
        out.status.success(),
        "progpu-oracle failed ({:?}): {}",
        out.status,
        String::from_utf8_lossy(&out.stderr)
    );
    let text = String::from_utf8(out.stdout).expect("utf8 oracle output");
    let lines: Vec<String> = text
        .lines()
        .map(|l| l.trim().to_string())
        .filter(|l| !l.is_empty())
        .collect();
    assert_eq!(lines.len(), queries.len(), "oracle response count mismatch");
    Some(lines)
}

/// Cross-checks core Rust `#[repr(C)]` GPU struct byte sizes directly against the
/// kernel-verified WGSL/C layout calculator in `ProGpuLean.Core.AbiLayout`.
#[test]
fn differential_abi_struct_sizes_against_lean_oracle() {
    let queries = vec![
        "struct_size VectorVertex".to_string(),
        "struct_size GpuGlyphInstance".to_string(),
        "dynamic_stride 96 256".to_string(),
        "dynamic_stride 288 256".to_string(),
        "dynamic_stride 48 256".to_string(),
    ];
    assert_eq!(size_of::<VectorVertex>(), 56);
    assert_eq!(size_of::<GlyphInstance>(), 96);

    if let Some(lines) = query_lean_oracle(&queries) {
        assert_eq!(lines[0], size_of::<VectorVertex>().to_string());
        assert_eq!(lines[1], size_of::<GlyphInstance>().to_string());
        assert_eq!(lines[2], "256");
        assert_eq!(lines[3], "512");
        assert_eq!(lines[4], "256");
    }
}

/// Exhaustively validates `text::paint::placement::flags` across ALL
/// `(mvp, mode, color, contrast)` combinations against `ProGpuLean.Text.encodeFlagsGuarded`
/// and `decodeFlagsWgsl`, confirming the Lean-discovered `Aliased + transfer >= 1`
/// collision is permanently prevented.
#[test]
fn differential_placement_flags_codec_against_lean_oracle() {
    let modes = [
        (0u32, TextRenderingMode::Aliased),
        (1u32, TextRenderingMode::Grayscale),
        (2u32, TextRenderingMode::ClearType),
    ];
    let mut transfers = vec![GlyphCoverageTransfer::default()];
    for contrast in 0u8..=12 {
        transfers.push(GlyphCoverageTransfer::grayscale_contrast(contrast).unwrap());
    }

    let mut queries = Vec::new();
    let mut rust_flags = Vec::new();
    for mvp in [false, true] {
        for &(mode_id, mode) in &modes {
            for color in [false, true] {
                for &transfer in &transfers {
                    let encoded = test_placement_flags(mvp, mode, color, transfer);
                    // Verify WGSL decoder recovers exact `(mvp, mode, color)` for EVERY combination!
                    let ct = (encoded.max(0.0) / 16.0).floor() as u32;
                    let rem = encoded - (ct as f32) * 16.0;
                    let dec_color = rem > 5.5;
                    let mf = if dec_color { rem - 8.0 } else { rem };
                    let dec_mode = if mf < 0.0 {
                        TextRenderingMode::Aliased
                    } else if mf >= 2.0 {
                        TextRenderingMode::ClearType
                    } else {
                        TextRenderingMode::Grayscale
                    };
                    let dec_mvp = mf == -2.0 || mf == 1.0 || mf == 3.0;
                    assert_eq!(
                        dec_mvp,
                        mvp,
                        "mvp mismatch for mode={mode:?} color={color} transfer={}",
                        transfer.encoding()
                    );
                    assert_eq!(
                        dec_mode,
                        mode,
                        "mode mismatch for mode={mode:?} color={color} transfer={}",
                        transfer.encoding()
                    );
                    assert_eq!(
                        dec_color,
                        color,
                        "color mismatch for mode={mode:?} color={color} transfer={}",
                        transfer.encoding()
                    );
                    if mode == TextRenderingMode::Grayscale {
                        assert_eq!(ct, transfer.encoding());
                    } else {
                        assert_eq!(ct, 0);
                    }

                    queries.push(format!(
                        "flags_guarded {} {} {} {}",
                        if mvp { 1 } else { 0 },
                        mode_id,
                        if color { 1 } else { 0 },
                        transfer.encoding()
                    ));
                    rust_flags.push((encoded as i32, mvp, mode_id, color, ct));
                }
            }
        }
    }

    if let Some(lines) = query_lean_oracle(&queries) {
        for ((raw, mvp, mode_id, color, ct), line) in rust_flags.iter().zip(lines.iter()) {
            let expected = format!(
                "{raw} {} {mode_id} {} {ct}",
                if *mvp { 1 } else { 0 },
                if *color { 1 } else { 0 }
            );
            assert_eq!(line, &expected);
        }
    }
}

/// Cross-validates `NativeScissor::intersection` across overlapping, touching, nested,
/// and disjoint rectangles directly against `ProGpuLean.Vector.ScissorRect.intersect`.
#[test]
fn differential_native_scissor_intersection_against_lean_oracle() {
    let rects = [
        (0u32, 0u32, 100u32, 100u32),
        (10, 20, 100, 80),
        (50, 40, 100, 100),
        (200, 200, 50, 50),
        (10, 20, 0, 80),
        (95, 95, 20, 20),
        (110, 100, 30, 30),
    ];

    let mut queries = Vec::new();
    let mut rust_results = Vec::new();
    for &(ax, ay, aw, ah) in &rects {
        for &(bx, by, bw, bh) in &rects {
            let a = NativeScissor {
                x: ax,
                y: ay,
                width: aw,
                height: ah,
                drawable: true,
            };
            let b = NativeScissor {
                x: bx,
                y: by,
                width: bw,
                height: bh,
                drawable: true,
            };
            let c = a.intersection(b);
            let c_comm = b.intersection(a);
            assert_eq!(c, c_comm, "NativeScissor::intersection must be commutative");
            queries.push(format!(
                "scissor_intersect {ax} {ay} {aw} {ah} {bx} {by} {bw} {bh}"
            ));
            rust_results.push(c);
        }
    }

    if let Some(lines) = query_lean_oracle(&queries) {
        for (c, line) in rust_results.iter().zip(lines.iter()) {
            let parts: Vec<u32> = line
                .split_whitespace()
                .map(|s| s.parse().unwrap())
                .collect();
            assert_eq!(parts.len(), 4);
            let (ox, oy, ow, oh) = (parts[0], parts[1], parts[2], parts[3]);
            if ow == 0 || oh == 0 {
                assert!(!c.drawable || c.width == 0 || c.height == 0);
            } else {
                assert!(c.drawable);
                assert_eq!((c.x, c.y, c.width, c.height), (ox, oy, ow, oh));
            }
        }
    }
}

/// Cross-validates shader proofs (Schrage 32-bit MINSTD PRNG from `OpenTypeShaping.wgsl`,
/// DirectX binding map injectivity, and 140-shader catalog completeness) against `ProGpuLean` oracle.
#[test]
fn differential_shader_invariants_against_lean_oracle() {
    let seeds: &[u32] = &[
        1,
        42,
        44487,
        44488,
        44489,
        100_000,
        1_000_000,
        1_234_567_890,
        2_147_483_646,
    ];
    let mut queries = Vec::new();
    let mut expected = Vec::new();

    for &s in seeds {
        // Exact 32-bit Schrage MINSTD matching `OpenTypeShaping.wgsl:3252`.
        let t1 = 48271u32.checked_mul(s % 44488).expect("no u32 overflow");
        let t2 = 3399u32.checked_mul(s / 44488).expect("no u32 overflow");
        let schrage = if t1 >= t2 {
            t1 - t2
        } else {
            t1 + 2_147_483_647 - t2
        };
        let exact_u64 = ((s as u64) * 48271u64 % 2_147_483_647u64) as u32;
        assert_eq!(schrage, exact_u64, "Schrage MINSTD mismatch for seed {s}");
        queries.push(format!("minstd_schrage {s}"));
        expected.push(exact_u64.to_string());
    }

    queries.push("shader_count".to_string());
    expected.push("145".to_string());

    if let Some(lines) = query_lean_oracle(&queries) {
        for (exp, got) in expected.iter().zip(lines.iter()) {
            assert_eq!(got, exp);
        }
    }
}

/// Cross-validates full text-stack proofs & regression fixes against the
/// `ProGpuLean` executable Lean 4 oracle:
/// - UAX #9 visual-order level 126 acceptance (`bidi_visual_order_accepts_resolved_level`)
/// - Selection rectangle Pass-1 count == Pass-2 emit IEEE-754 witness (`selection_count_eq_emit_length`)
/// - Hangul bit 28..29 disjointness, `stch` 256 cap, SIMD `i32` overflow, 26.6/16.16 hinting,
///   quarter-pixel phase, SFNT checksum, and 58-unit text-stack catalog completeness.
#[test]
fn differential_full_text_stack_against_lean_oracle() {
    use crate::text::ShapingGlyph;
    use crate::text::native_layout::native_visual_order_requirements;
    use crate::text::native_paragraph::{
        NativeClusterBox, NativeTextRectangle, native_fragment_selection_into,
        native_fragment_selection_requirements,
    };

    let mut queries = Vec::new();
    let mut expected = Vec::new();

    // 1. BiDi visual order level 0..=126 accepted, 127 rejected (matches Lean `bidiVisualLevelValid`).
    let glyph = ShapingGlyph::default();
    for lvl in [0i8, 1, 63, 125, 126, 127] {
        let ok = native_visual_order_requirements(&[glyph], &[lvl]).is_ok();
        assert_eq!(ok, lvl <= 126, "BiDi visual level {lvl} validity mismatch");
        queries.push(format!("bidi_visual_valid {lvl}"));
        expected.push(if ok { "1" } else { "0" }.to_string());
    }

    // 2. IEEE-754 float-rounding witness that previously panicked OOB in selection_into!
    let boxes = [
        NativeClusterBox {
            input_start: 0,
            input_end: 1,
            line_index: 0,
            bidi_level: 0,
            bounds: NativeTextRectangle {
                x: 1000.0001,
                y: 0.0,
                width: 1.0,
                height: 12.0,
            },
        },
        NativeClusterBox {
            input_start: 1,
            input_end: 2,
            line_index: 0,
            bidi_level: 0,
            bounds: NativeTextRectangle {
                x: -100_000.0,
                y: 0.0,
                width: 1.0,
                height: 12.0,
            },
        },
        NativeClusterBox {
            input_start: 2,
            input_end: 3,
            line_index: 0,
            bidi_level: 0,
            bounds: NativeTextRectangle {
                x: 1001.50006,
                y: 0.0,
                width: 1.0,
                height: 12.0,
            },
        },
    ];
    let required = native_fragment_selection_requirements(&boxes, 0, 3).expect("count");
    let mut rects = vec![NativeTextRectangle::default(); required as usize];
    let written = native_fragment_selection_into(&boxes, 0, 3, &mut rects).expect("emit");
    assert_eq!(written, required, "Pass-1 count must equal Pass-2 emit");

    // 3. SIMD i32 signed addition overflow bit-vector predicate (`kern.rs:235`).
    for &(a, b) in &[
        (i32::MAX, 1),
        (i32::MIN, -1),
        (1000, 2000),
        (-1000, 1000),
        (1_500_000_000, 1_500_000_000),
    ] {
        let sum = a.wrapping_add(b);
        let simd_ovf = ((sum ^ a) & !(a ^ b)) < 0;
        let checked_ovf = a.checked_add(b).is_none();
        assert_eq!(simd_ovf, checked_ovf);
        queries.push(format!("simd_add_ovf {a} {b}"));
        expected.push(if simd_ovf { "1" } else { "0" }.to_string());
    }

    // 4. Hangul bit 28..29 disjoint packing + 58-unit text-stack catalog check.
    queries.push("hangul_pack 7 3".to_string());
    expected.push(format!("{} 3 7", 7u32 | (3u32 << 28)));
    queries.push("text_unit_count".to_string());
    expected.push("58".to_string());

    if let Some(lines) = query_lean_oracle(&queries) {
        for (exp, got) in expected.iter().zip(lines.iter()) {
            assert_eq!(got, exp);
        }
    }
}

/// Cross-validates full-codebase proofs & regression fixes against the
/// `ProGpuLean` executable Lean 4 oracle:
/// - 102-unit / 10-domain 100% codebase catalog completeness (`codebase_unit_count`)
/// - Canvas non-perspective axis-aligned clip guard (`canvas_axis_clip_rejects_perspective`)
/// - SIMD/exact premultiply parity (`premul_fast_exact_and_bounded`)
/// - PNG Adam7 partition, Zlib header, GIF LZW, 3-slot effect ping-pong, buffer capacity,
///   MIL framing, hit page layout, wavefront grid, WebGPU alignment/mip, Media PCM, Win2D,
///   Transpiler, Charts safe zoom, and Fenwick highest-power-of-two invariants.
#[test]
fn differential_full_codebase_against_lean_oracle() {
    use crate::canvas::{Canvas, CanvasClipOperation, CanvasMatrix};

    // 1. Live Canvas perspective clip guard: projective matrix with m1=m3=0 must NOT be axis-aligned rect clip.
    let mut canvas = Canvas::new([100.0, 100.0]).expect("canvas");
    let persp: CanvasMatrix =
        crate::vector::EffectMatrix([1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.01, 0.0, 1.0]);
    assert!(persp.has_perspective());
    canvas.concat(persp);
    canvas
        .clip_rect(
            [0.0, 0.0, 50.0, 50.0],
            CanvasClipOperation::Intersect,
            false,
        )
        .expect("clip_rect");
    assert!(
        !canvas.is_clip_rect(),
        "projective matrix must not be classified as axis-aligned rect clip"
    );

    // 2. Live 8-bit premultiply exactness vs Lean `premul_u8`.
    let mut queries = Vec::new();
    let mut expected = Vec::new();
    for &(v, a) in &[(255u8, 128u8), (200, 100), (255, 0), (17, 255), (128, 64)] {
        let exact = ((u32::from(v) * u32::from(a) + 127) / 255) as u8;
        assert!(exact <= a, "premultiplied channel must never exceed alpha");
        queries.push(format!("premul_u8 {v} {a}"));
        expected.push(exact.to_string());
    }

    // 3. Cross-domain Phase 4-6 Lean oracle vectors across all 10 ProGPU domains.
    for &(q, exp) in &[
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
        ("gif_lzw_ok 2", "1"),
        ("gif_lzw_ok 1", "0"),
        ("align_row_256 65 4", "512"),
        ("mip_dim 1024 31", "1"),
        ("media_frame_ts 44101 44100", "1000022"),
        ("win2d_fits_i32 2147483648", "0"),
        ("wgsl_escape ref", "_ref"),
        ("safe_zoom 9900 100", "9800 10000"),
        ("hipow2 1000", "512"),
        ("align8 13", "16"),
        ("win32_len 2147483648", "err"),
        ("dupenv_slice 0 0 5 100", "4"),
        ("browser_grow 256 200 100", "512"),
        ("browser_grow 256 67108860 10", "err"),
        ("dx12_rid win-x64", "1"),
        ("dx12_rid linux-x64", "0"),
    ] {
        queries.push(q.to_string());
        expected.push(exp.to_string());
    }

    if let Some(lines) = query_lean_oracle(&queries) {
        for (exp, got) in expected.iter().zip(lines.iter()) {
            assert_eq!(got, exp);
        }
    }
}

/// Phase 5 live differential tests against `ProGpuLean`'s executable Lean 4 oracle:
/// - Live `GpuTextStyle` (32 B) and `GpuPathRecord` (32 B) ABI sizes vs Lean `struct_size`
/// - Live `image::png::filter::paeth` across 64 byte triples vs Lean `paeth`
/// - Phase 5 Euclidean AA (`euclid_aa_sq`, `linear_aa_cov`), safe corner-radius clamp
///   (`corner_clamp_safe`), and exact outline-bounds glyph pre-cull (`glyph_precull_exact`).
#[test]
fn differential_euclidean_aa_compiler_and_live_abi_against_lean_oracle() {
    let mut queries = Vec::new();
    let mut expected = Vec::new();

    // 1. Live ABI struct sizes vs Lean `struct_size`.
    queries.push("struct_size GpuTextStyle".to_string());
    expected.push(std::mem::size_of::<crate::text::paint::GpuTextStyle>().to_string());
    queries.push("struct_size GpuPathRecord".to_string());
    expected.push(std::mem::size_of::<crate::vector::GpuPathRecord>().to_string());

    // 2. Live PNG Paeth predictor across 64 (a, b, c) byte triples vs Lean `paeth`.
    let samples = [0u8, 17, 128, 255];
    for &a in &samples {
        for &b in &samples {
            for &c in &samples {
                let p = crate::image::test_paeth(a, b, c);
                queries.push(format!("paeth {a} {b} {c}"));
                expected.push(p.to_string());
            }
        }
    }

    // 3. Phase 5 Euclidean AA, compiler safe clamp, and exact glyph pre-cull oracle checks.
    for &(q, exp) in &[
        ("euclid_aa_sq 3 4", "25 7"),
        ("euclid_aa_sq 5 0", "25 5"),
        ("linear_aa_cov -50 100 255", "255"),
        ("linear_aa_cov 100 1 255", "0"),
        ("corner_clamp_safe 12 -1 10", "0"),
        ("corner_clamp_safe 12 20 8", "8"),
        ("glyph_precull_exact -280 50 0 -20 300 40 0 0 100 100", "1"),
        ("glyph_precull_exact -400 50 0 -20 300 40 0 0 100 100", "0"),
    ] {
        queries.push(q.to_string());
        expected.push(exp.to_string());
    }

    if let Some(lines) = query_lean_oracle(&queries) {
        for (exp, got) in expected.iter().zip(lines.iter()) {
            assert_eq!(got, exp);
        }
    }
}

/// Complete differential coverage across the remaining `ProGpuLean` executable Oracle surface:
/// - GPU bit-packers (`pack_solid_box`, `pack_stroke`, `pack_upright_style`, `pack_2x16`)
/// - Compositing & imaging (`pd_src_over`, `unpremul_clamped`, `rop3`, `rgb_fir5`, `d3d9_reg_type`)
/// - Shaders & vector (`round_class8`, `script_range_pack`, `level_cell`, `hmtx_index`, `dx_binding`,
///   `tile_addr`, `shadow_pack`, `halfplane_cross`, `dash_eff`, `wg16`, `rgb8_luma`)
/// - Text & fonts (`grapheme_index`, `utf16_surrogate`, `stch_clamp`, `layout_cap`, `tab_advance`,
///   `tom_track`, `cmap12_valid`, `avar_clamp`, `ft_mul_fix`, `round_half_pos`, `quarter_phase`, `sfnt_checksum`)
/// - Managed/Performance/Interconnected (`adler32_step`, `hex_nibble`, `ui_batch_savings`,
///   `quad_batches`, `doubling_copies`, `mipmap_total_pixels`, `scratch_vram_saved`).
#[test]
fn differential_complete_oracle_surface_against_lean_oracle() {
    let mut queries = Vec::new();
    let mut expected = Vec::new();

    // 1. Live Rust cross-checks for Phase 11–12 Interconnected & Performance models.
    // 2x16 f16 corner-radii packing bijection (`pack_2x16`).
    let (lo, hi) = (123u32, 456u32);
    let packed_2x16 = lo | (hi << 16);
    assert_eq!(packed_2x16 & 0xFFFF, lo);
    assert_eq!(packed_2x16 >> 16, hi);
    queries.push(format!("pack_2x16 {lo} {hi}"));
    expected.push(packed_2x16.to_string());

    // 32B NativeUiBatch vs 64B NativeSolidBox exact 2x bandwidth savings.
    let n_boxes = 4096u64;
    let saved_bytes = n_boxes * 64 - n_boxes * 32;
    assert_eq!(saved_bytes, 131_072);
    queries.push(format!("ui_batch_savings {n_boxes}"));
    expected.push(saved_bytes.to_string());

    // 512-quad image batching (`divCeil q 512`) and geometric doubling copy sum (`2^k - 1`).
    let quad_batches = 1025u64.div_ceil(512);
    let doubling_copies = (1u64 << 10) - 1;
    queries.push("quad_batches 1025".to_string());
    expected.push(quad_batches.to_string());
    queries.push("doubling_copies 10".to_string());
    expected.push(doubling_copies.to_string());

    // Inductive 2D mipmap pyramid <= 4/3 VRAM ceiling (`3 * total <= 4 * base`).
    let base_px = 1_048_576u64;
    let mut mip_total = 0u64;
    let mut cur = base_px;
    for _ in 0..=10 {
        mip_total += cur;
        cur /= 4;
    }
    assert!(3 * mip_total <= 4 * base_px);
    queries.push(format!("mipmap_total_pixels {base_px} 10"));
    expected.push(mip_total.to_string());

    // Active-extent effect scratch VRAM savings (PR #561 `LayerSlot::ensure_effect_scratch`).
    let (lw, lh, tw, th) = (256u64, 256u64, 1920u64, 1080u64);
    let vram_saved = tw * th * 4 - lw.max(1) * lh.max(1) * 4;
    queries.push(format!("scratch_vram_saved {lw} {lh} {tw} {th}"));
    expected.push(vram_saved.to_string());

    // Live UTF-16 surrogate pair encode/decode (`utf16_surrogate`).
    let cp = 0x1F600u32;
    let mut u16_buf = [0u16; 2];
    let enc = char::from_u32(cp).unwrap().encode_utf16(&mut u16_buf);
    queries.push(format!("utf16_surrogate {cp}"));
    expected.push(format!("{} {} {}", enc[0], enc[1], cp));

    // 2. Every remaining ProGpuLean Oracle command for 100% command coverage.
    for &(q, exp) in &[
        ("ping", "pong"),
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
        ("round_class8 13 256", "16"),
        (
            "script_range_pack 2304 2431 7",
            "30791423756544 2304 2431 7",
        ),
        ("level_cell 3 1 1", "3"),
        ("level_cell 3 1 2", "4"),
        ("hmtx_index 50 10", "9"),
        ("dx_binding ps cbv 0", "512"),
        ("dx_binding ps srv 1", "577"),
        ("tile_addr 1 -1 4", "3"),
        ("tile_addr 3 5 4", "none"),
        ("shadow_pack 15", "3 3"),
        ("halfplane_cross -16383 16383 16383", "1073610756"),
        ("grapheme_index 1114111 155", "8703 28671"),
        ("stch_clamp 500 10 2", "123"),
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
        ("d3d9_reg_type 2684356608", "10"),
        ("adler32_step 1 0 65", "4325442"),
        ("hex_nibble 15", "255"),
        ("dash_eff 3", "6"),
        ("wg16 17", "2"),
        ("rgb8_luma 100 200 255", "185"),
    ] {
        queries.push(q.to_string());
        expected.push(exp.to_string());
    }

    if let Some(lines) = query_lean_oracle(&queries) {
        for (exp, got) in expected.iter().zip(lines.iter()) {
            assert_eq!(got, exp);
        }
    }
}

/// Differential validation across engine, atlas, text, WGSL shader, backend readback,
/// IEEE-754 binary16/binary32, and cross-language bridge Lean Oracle commands plus
/// live Rust checks for `pack_f16` (normal, subnormal, `-0.0`, `NaN`, saturation) and `align_up_u64`.
#[test]
fn differential_engine_atlas_sync_backend_and_ieee754_against_lean_oracle() {
    let mut queries = Vec::new();
    let mut expected = Vec::new();

    #[cfg(feature = "gpu")]
    {
        use crate::native_scene::engine::{align_up_u64, align_up_usize, pack_f16};
        // Exact bit-for-bit IEEE-754 f32 -> f16 parity with Lean `ieee_pack_f16` across all branches.
        for val in [
            0.0_f32,
            -0.0_f32,
            1.0_f32,
            -1.0_f32,
            65504.0_f32,
            65520.0_f32,
            -65520.0_f32,
            f32::from_bits(0x3880_0000), // min binary16 normal (2^-14)
            f32::from_bits(0x3380_0000), // min binary16 subnormal (2^-24)
            f32::from_bits(0x3300_0000), // round-to-even subnormal tie
            f32::NAN,
            f32::INFINITY,
            f32::NEG_INFINITY,
        ] {
            let packed = pack_f16(val);
            assert_ne!(
                (packed >> 10) & 0x1F,
                0x1F,
                "pack_f16 must never emit binary16 Inf/NaN for {val:?}"
            );
            queries.push(format!("ieee_pack_f16 {}", val.to_bits()));
            expected.push(packed.to_string());
        }

        // Regression: align_up_u64/usize previously wrapped near MAX or panicked on 0.
        assert_eq!(align_up_u64(u64::MAX, 256), u64::MAX);
        assert_eq!(align_up_u64(u64::MAX - 5, 256), u64::MAX);
        assert_eq!(align_up_u64(257, 256), 512);
        assert_eq!(align_up_u64(123, 0), 123);
        assert_eq!(align_up_usize(usize::MAX, 256), usize::MAX);
        assert_eq!(align_up_usize(123, 0), 123);
    }

    for &(q, exp) in &[
        ("ieee_f32_class 0", "zero"),
        ("ieee_f32_class 2147483648", "zero"),
        ("ieee_f32_class 1", "subnormal"),
        ("ieee_f32_class 1065353216", "normal"),
        ("ieee_f32_class 2139095040", "inf"),
        ("ieee_f32_class 2143289344", "nan"),
        ("ieee_ulp_dist 1065353216 1065353217", "1"),
        ("wgsl_winding_cov 4294967295 4294967295 8", "255"),
        ("wgsl_pcg_next 0", "2891336453 129708002"),
        ("wgsl_blur_taps 500", "257"),
        ("scene_scope_check save,push_layer,pop_layer,restore", "ok"),
        ("scene_scope_check save,push_layer,restore", "err"),
        ("native_abi_const abi_version", "5"),
        ("native_abi_const text_glyph_size", "32"),
    ] {
        queries.push(q.to_string());
        expected.push(exp.to_string());
    }
    for &(q, exp) in &[
        ("draw_sort_key 5 3", "83"),
        ("pack_f16_normal 1199566848", "31743"),
        ("pack_f16_normal 1065353216", "15360"),
        ("align_up_sat 255 16 255", "255"),
        ("align_up_sat 17 16 1024", "32"),
        ("atlas_height_class 0", "8"),
        ("atlas_height_class 13", "16"),
        ("atlas_height_class 508 512", "508"),
        ("subpixel_quarter 1", "0 0"),
        ("subpixel_quarter 3", "0 2"),
        ("subpixel_quarter 5", "0 2"),
        ("subpixel_quarter 7", "1 0"),
        ("subpixel_quarter 11", "1 2"),
        ("clip_pixel_extent -5000", "5000"),
        ("drop_shadow_taps 500", "66049"),
        ("drop_shadow_taps 500 0", "257"),
        ("readback_alloc_cap 1024 512", "1024 0"),
        ("readback_alloc_cap 1024 2048", "2048 1"),
    ] {
        queries.push(q.to_string());
        expected.push(exp.to_string());
    }

    if let Some(lines) = query_lean_oracle(&queries) {
        for (exp, got) in expected.iter().zip(lines.iter()) {
            assert_eq!(got, exp);
        }
    }
}

/// Replays Lean-exported `formal/conformance_vectors.json` directly against live
/// `progpu` scissor & presentation geometry and verifies audit-discovered NaN
/// wraparound regressions.
#[test]
fn replay_lean_conformance_vectors_progpu() {
    use crate::native_scene::execution::{
        resolve_aliased_composite_scissor, resolve_damage_scissor, resolve_scissor,
    };
    use crate::native_scene::wire::{
        self,
        constants::{SCENE_NO_INDEX, SCENE_STATE_CLIP_RECT},
    };

    let json = std::fs::read_to_string(formal_dir().join("conformance_vectors.json"))
        .expect("formal/conformance_vectors.json must exist");
    assert!(json.contains("\"suite\": \"ProGpuLean\""));

    for needle in [
        "\"collapsed9Count\": 1",
        "\"rangeUploadBlock\": 256",
        "\"pageHashChunkBytes\": 2048",
        "\"nanRightFixed\": {\"drawable\": false, \"x\": 0, \"width\": 0}",
        "\"nanLeftFixed\": {\"drawable\": false, \"x\": 0, \"width\": 0}",
        "\"nanRightBuggyWitness\": {\"drawable\": true, \"x\": 50, \"width\": 4294967246}",
        "\"finiteScissor\": {\"drawable\": true, \"x\": 10, \"width\": 40}",
        "\"maxStackDepth\": 64",
        "\"maxMaterializedLayers\": 16",
        "\"groupTreeResetBrushGpu\": 22",
        "\"layerSlotGrowOnlyWidth\": 400",
        "\"abandonPendingCount\": 0",
        "\"monotonicCompletedTicket\": 5",
        "\"staleHitQueryAcceptedValue\": 200",
        "\"terminalDeviceLostGen\": 1",
        "\"pipelinePanicInFlight\": false",
        "\"pipelinePanicNotifyCount\": 1",
        "\"surrogateClusterEnd\": 2",
        "\"bmpClusterEnd\": 6",
    ] {
        assert!(
            json.contains(needle),
            "missing ProGpuLean conformance vector: {needle}"
        );
    }

    let pres = wire::Presentation {
        struct_size: 32,
        viewport_x: 0,
        viewport_y: 0,
        viewport_width: 200,
        viewport_height: 200,
        dpi_scale_x: 1.0,
        dpi_scale_y: 1.0,
        reserved: 0,
    };
    let make_state = |clip_rect: wire::ImageRect| wire::State {
        struct_size: 64,
        flags: SCENE_STATE_CLIP_RECT,
        transform: wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        },
        opacity: 1.0,
        reserved: 0,
        clip_rect,
        mask_resource_index: SCENE_NO_INDEX,
        guideline_resource_index: SCENE_NO_INDEX,
    };

    // 1. Finite scissor matches Lean `finiteScissor`: x=10, width=40, drawable=true
    let good = resolve_scissor(
        &make_state(wire::ImageRect {
            x: 10.0,
            y: 0.0,
            width: 40.0,
            height: 20.0,
        }),
        [200, 200],
        pres,
    );
    assert!(good.drawable);
    assert_eq!(good.x, 10);
    assert_eq!(good.width, 40);

    // 2. NaN right/width (`nanRightFixed`) and NaN left (`nanLeftFixed`) MUST fail closed
    for bad_rect in [
        wire::ImageRect {
            x: 50.0,
            y: 0.0,
            width: f32::NAN,
            height: 20.0,
        },
        wire::ImageRect {
            x: f32::NAN,
            y: 0.0,
            width: 100.0,
            height: 20.0,
        },
        wire::ImageRect {
            x: 10.0,
            y: f32::NAN,
            width: 40.0,
            height: 20.0,
        },
    ] {
        let sc = resolve_scissor(&make_state(bad_rect), [200, 200], pres);
        assert!(!sc.drawable && sc.width == 0 && sc.height == 0);
        let dmg = resolve_damage_scissor(bad_rect, pres);
        assert!(!dmg.drawable && dmg.width == 0 && dmg.height == 0);
        let aliased =
            resolve_aliased_composite_scissor(bad_rect, NativeScissor::full([200, 200]), pres);
        assert!(!aliased.drawable && aliased.width == 0 && aliased.height == 0);
    }

    // 3. Outward floor/ceil snap vectors replayed through `resolve_damage_scissor`
    let shifted_pres = wire::Presentation {
        viewport_x: 10,
        viewport_y: 10,
        viewport_width: 100,
        viewport_height: 100,
        ..pres
    };
    for &(lt, rt, fl, cr) in &[
        (-8i32, -2i32, -1i32, 0i32),
        (-15, 15, -2, 2),
        (0, 10, 0, 1),
        (12, 58, 1, 6),
    ] {
        let needle = format!(
            "\"leftTenths\": {lt}, \"rightTenths\": {rt}, \"floorLeft\": {fl}, \"ceilRight\": {cr}"
        );
        assert!(
            json.contains(&needle),
            "missing outwardSnapCases vector: {needle}"
        );
        let l = (lt as f32) / 10.0 + 10.0;
        let r = (rt as f32) / 10.0 + 10.0;
        let dmg = resolve_damage_scissor(
            wire::ImageRect {
                x: l,
                y: l,
                width: r - l,
                height: r - l,
            },
            shifted_pres,
        );
        assert!(dmg.drawable);
        assert_eq!(dmg.x, (10 + 10 + fl) as u32);
        assert_eq!(dmg.width, (cr - fl) as u32);
    }
}

/// Exhaustively cross-validates `renderer::score_adapter_candidate` and
/// `renderer::is_hardware_qualification_admissible` across all
/// `(DeviceType, SoftwareDriverKind, force_fallback, SoftwareDriverPreference)` tuples
/// against the kernel-proven Lean 4 specification in `ProGpuLean.Src.ProGPUBackend.Root`.
#[cfg(feature = "gpu")]
#[test]
fn differential_adapter_policy_against_lean_oracle() {
    use crate::renderer::{
        AdapterSelectionPolicy, GOOGLE_VROOOM_DRIVER_ID, SoftwareDriverPreference,
        format_software_telemetry_tag, is_hardware_qualification_admissible,
        score_adapter_candidate,
    };

    let device_types = [
        (0u32, wgpu::DeviceType::Cpu),
        (1u32, wgpu::DeviceType::Other),
        (2u32, wgpu::DeviceType::VirtualGpu),
        (3u32, wgpu::DeviceType::IntegratedGpu),
        (4u32, wgpu::DeviceType::DiscreteGpu),
    ];
    let kinds: [(u32, &str, &str, &str, u32); 4] = [
        (0, "Generic GPU", "vendor", "info", 0),
        (
            1,
            "VROOOM (Vulkan Rust Out-of-Order Machine, W=64)",
            "VROOOM",
            "Vulkan Rust Out-of-Order Machine v0.1",
            GOOGLE_VROOOM_DRIVER_ID,
        ),
        (2, "llvmpipe (LLVM 20.1.2)", "llvmpipe", "Mesa 25.2.8", 0),
        (3, "Generic Software Rasterizer", "swrast", "1.0", 0),
    ];
    let prefs = [
        (0u32, SoftwareDriverPreference::Auto),
        (1u32, SoftwareDriverPreference::PreferVrooom),
        (2u32, SoftwareDriverPreference::PreferLavapipe),
        (3u32, SoftwareDriverPreference::DisallowSoftware),
    ];

    let make_info =
        |ty: wgpu::DeviceType, name: &str, driver: &str, driver_info: &str| wgpu::AdapterInfo {
            name: name.to_string(),
            vendor: 0,
            device: 0,
            device_type: ty,
            device_pci_bus_id: String::new(),
            driver: driver.to_string(),
            driver_info: driver_info.to_string(),
            backend: wgpu::Backend::Vulkan,
            subgroup_min_size: 4,
            subgroup_max_size: 4,
            transient_saves_memory: Some(false),
            limit_bucket: None,
        };

    let mut queries = Vec::new();
    let mut expected_scores = Vec::new();
    for &(ty_id, ty) in &device_types {
        for &(kind_id, name, driver, driver_info, driver_id) in &kinds {
            let info = make_info(ty, name, driver, driver_info);
            for fb in [false, true] {
                for &(pref_id, pref) in &prefs {
                    let policy = AdapterSelectionPolicy {
                        force_fallback_adapter: fb,
                        software_driver: pref,
                        ..AdapterSelectionPolicy::default()
                    };
                    let rust_score = score_adapter_candidate(&info, policy, driver_id);
                    queries.push(format!(
                        "adapter_score {ty_id} {kind_id} {} {pref_id}",
                        if fb { 1 } else { 0 }
                    ));
                    expected_scores.push(rust_score);
                }
            }
        }
    }

    let mut hw_queries = Vec::new();
    let mut expected_hw = Vec::new();
    for &(ty_id, ty) in &device_types {
        for &(kind_id, name, driver, driver_info, driver_id) in &kinds {
            let tag = format_software_telemetry_tag(ty, name, driver, driver_info, driver_id);
            let ok = is_hardware_qualification_admissible(tag, ty);
            hw_queries.push(format!("hw_qualified {ty_id} {kind_id}"));
            expected_hw.push(if ok { "1" } else { "0" });
        }
    }

    let all_queries: Vec<String> = queries.into_iter().chain(hw_queries).collect();
    if let Some(lines) = query_lean_oracle(&all_queries) {
        let split = expected_scores.len();
        for (idx, expected) in expected_scores.iter().enumerate() {
            assert_eq!(
                lines[idx],
                expected.to_string(),
                "adapter_score drift at query #{idx}: {}",
                all_queries[idx]
            );
        }
        for (idx, expected) in expected_hw.iter().enumerate() {
            assert_eq!(
                lines[split + idx],
                *expected,
                "hw_qualified drift at query #{idx}: {}",
                all_queries[split + idx]
            );
        }
    }
}

#[test]
fn lean_oracle_frame_capture_profiler_parity() {
    use crate::native_scene::frame_profiler::{
        FrameDeterminismTrailer, FrameGraphCapture, FrameMemoryBudgetPolicy, FrameOverdrawBox,
        FramePassKind, FramePassRecord, OverdrawHeatmapStats, classify_overdraw_bucket,
        compute_timestamp_duration_ns, decode_pgfc, encode_pgfc, evaluate_memory_budget,
        rasterize_overdraw_grid, try_allocate_timestamp_pair, verify_deterministic_replay,
    };

    let mut queries = Vec::new();
    let mut expected = Vec::new();

    // 1. PGFC archive total bytes verified directly against real `encode_pgfc(&capture).len()`
    let draft_cap = FrameGraphCapture {
        frame_index: 7,
        viewport_width: 16,
        viewport_height: 16,
        dpi_scale: 1.0,
        target_format: 22,
        flags: 0x07,
        passes: vec![
            FramePassRecord {
                pass_index: 0,
                kind: FramePassKind::Compute,
                parent_pass_index: u32::MAX,
                draw_calls: 0,
                dispatch_calls: 1,
                primitive_count: 4,
                begin_timestamp_slot: 0,
                end_timestamp_slot: 1,
                gpu_begin_ticks: 100,
                gpu_end_ticks: 200,
                gpu_duration_ns: 1000,
                cpu_encode_ns: 500,
                label: "ProGPU::GlyphRasterCompute".to_string(),
            },
            FramePassRecord {
                pass_index: 1,
                kind: FramePassKind::Render,
                parent_pass_index: u32::MAX,
                draw_calls: 3,
                dispatch_calls: 0,
                primitive_count: 12,
                begin_timestamp_slot: 2,
                end_timestamp_slot: 3,
                gpu_begin_ticks: 300,
                gpu_end_ticks: 450,
                gpu_duration_ns: 1500,
                cpu_encode_ns: 700,
                label: "ProGPU::MainRenderPass".to_string(),
            },
        ],
        memory_budget: evaluate_memory_budget(
            FrameMemoryBudgetPolicy::default(),
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            OverdrawHeatmapStats::default(),
            1.0,
        )
        .expect("default memory budget"),
        command_stream: vec![
            0x50, 0x47, 0x53, 0x31, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12,
        ],
        overdraw_width: 16,
        overdraw_height: 16,
        overdraw_grid: vec![1u8; 256],
        trailer: FrameDeterminismTrailer {
            command_stream_hash: 0,
            pass_graph_hash: 0,
            overdraw_hash: 0,
            framebuffer_hash: 0x1122_3344_5566_7788,
            text_proof_digest: 0xAAAA_BBBB,
            geometry_proof_digest: 0xCCCC_DDDD,
            gate_flags: 0,
            archive_checksum: 0,
        },
    };
    let encoded = encode_pgfc(&draft_cap).expect("encode_pgfc");
    let real_cap = decode_pgfc(&encoded).expect("decode_pgfc");
    let label_bytes: usize = real_cap.passes.iter().map(|p| 2 + p.label.len()).sum();
    queries.push(format!(
        "pgfc_total_bytes {} {} {} {}",
        real_cap.passes.len(),
        label_bytes,
        real_cap.command_stream.len(),
        real_cap.overdraw_grid.len()
    ));
    expected.push(encoded.len().to_string());

    // 2. WebGPU timestamp slot pair allocation (2048-pass = 4096-slot WebGPU limit)
    for &(p, max_p) in &[
        (0u32, 16u32),
        (7, 16),
        (16, 16),
        (2047, 2048),
        (2048, 2048),
        (0, 2049),
    ] {
        queries.push(format!("timestamp_pair {p} {max_p}"));
        match try_allocate_timestamp_pair(p, max_p) {
            Some((b, e)) => expected.push(format!("{b} {e}")),
            None => expected.push("none".to_string()),
        }
    }

    // 3. Timestamp nanosecond duration conversion (integer + fractional 25/2 = 12.5 periods)
    for &(b, e, p_num, p_den) in &[
        (1000u64, 1150u64, 10u64, 1u64),
        (2000, 2420, 10, 1),
        (100, 250, 25, 2),
        (500, 500, 10, 1),
        (600, 500, 10, 1),
    ] {
        queries.push(format!("timestamp_dur_ns {b} {e} {p_num} {p_den}"));
        let period = (p_num as f32) / (p_den as f32);
        let rust_ns = compute_timestamp_duration_ns(b, e, period);
        expected.push(rust_ns.to_string());
    }

    // 4. Overdraw saturating accumulation + OverdrawColorFilter 6-tier bucket parity
    for &(acc, w) in &[(0u8, 0u8), (0, 1), (1, 2), (4, 3), (200, 200)] {
        let boxes = [
            FrameOverdrawBox {
                min_x: 0,
                min_y: 0,
                max_x: 1,
                max_y: 1,
                weight: u32::from(acc),
                pass_index: 0,
                flags: 1,
                reserved: 0,
            },
            FrameOverdrawBox {
                min_x: 0,
                min_y: 0,
                max_x: 1,
                max_y: 1,
                weight: u32::from(w),
                pass_index: 0,
                flags: 1,
                reserved: 0,
            },
        ];
        let depth = rasterize_overdraw_grid(1, 1, &boxes).expect("1x1 grid")[0];
        let bucket = match classify_overdraw_bucket(depth) {
            Some(idx) => idx.to_string(),
            None => "none".to_string(),
        };
        queries.push(format!("overdraw_accum {acc} {w}"));
        expected.push(format!("{depth} {bucket}"));
    }

    // 5. Memory budget utilization + full `budget_within_limits` parity
    for &(owned, max_gpu) in &[
        (86_016u64, 16 * 1024 * 1024),
        (1024, 1024),
        (500, 1000),
        (0, 0),
    ] {
        let policy = FrameMemoryBudgetPolicy {
            max_gpu_bytes: max_gpu,
            ..Default::default()
        };
        let rec = evaluate_memory_budget(
            policy,
            owned,
            0,
            0,
            owned,
            1,
            0,
            0,
            OverdrawHeatmapStats::default(),
            1.0,
        )
        .expect("eval budget");
        queries.push(format!("budget_util_bps {owned} {max_gpu}"));
        expected.push(rec.utilization_bps.to_string());
    }

    let budget_policy = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 16 * 1024 * 1024,
        max_staging_bytes: 4 * 1024 * 1024,
        suspend_target_bytes: 4 * 1024 * 1024,
        max_frame_gpu_duration_ns: 16_000_000,
        max_overdraw_depth: 6,
        max_mean_overdraw_milli: 3500,
    };
    for &(owned, stg, dur, max_od, mean_od) in &[
        (86_016u64, 16_384u64, 5_700u64, 3u32, 1500u32),
        (20_000_000, 16_384, 5_700, 3, 1500),
        (86_016, 16_384, 5_700, 9, 1500),
    ] {
        let rec = evaluate_memory_budget(
            budget_policy,
            owned,
            0,
            stg,
            owned,
            1,
            0,
            dur,
            OverdrawHeatmapStats {
                max_overdraw: max_od,
                mean_overdraw_milli: mean_od,
                ..Default::default()
            },
            1.0,
        )
        .expect("eval budget_within_limits");
        queries.push(format!(
            "budget_within_limits {} {} {} {} {} {} {} {} {} {} {}",
            budget_policy.max_gpu_bytes,
            budget_policy.max_staging_bytes,
            budget_policy.suspend_target_bytes,
            budget_policy.max_frame_gpu_duration_ns,
            budget_policy.max_overdraw_depth,
            budget_policy.max_mean_overdraw_milli,
            owned,
            stg,
            dur,
            max_od,
            mean_od
        ));
        expected.push(if rec.is_within_budget() { "1" } else { "0" }.to_string());
    }

    // 6. Fail-closed `replay_gate_passes` differential check (matching + dropped framebufferHash + dropped proof)
    let mut rep_same = real_cap.clone();
    rep_same.passes[0].gpu_duration_ns = 9999; // timing jitter ignored
    let mut rep_dropped_fb = real_cap.clone();
    rep_dropped_fb.trailer.framebuffer_hash = 0;
    let mut rep_missing_proof = real_cap.clone();
    rep_missing_proof.trailer.text_proof_digest = 0;
    let unbound_policy = FrameMemoryBudgetPolicy::default();
    for (rep, req_formal) in [
        (&rep_same, true),
        (&rep_dropped_fb, false),
        (&rep_missing_proof, true),
    ] {
        let report = verify_deterministic_replay(&real_cap, rep, unbound_policy, req_formal);
        let bt = &real_cap.trailer;
        let rt = &rep.trailer;
        queries.push(format!(
            "replay_gate_passes {} {} {} {} {} {} {} {} {} {} {} {} 1 {}",
            bt.command_stream_hash,
            bt.pass_graph_hash,
            bt.overdraw_hash,
            bt.framebuffer_hash,
            bt.text_proof_digest,
            bt.geometry_proof_digest,
            rt.command_stream_hash,
            rt.pass_graph_hash,
            rt.overdraw_hash,
            rt.framebuffer_hash,
            rt.text_proof_digest,
            rt.geometry_proof_digest,
            if req_formal { 1 } else { 0 }
        ));
        expected.push(if report.passed { "1" } else { "0" }.to_string());
    }

    if let Some(lines) = query_lean_oracle(&queries) {
        for (idx, exp) in expected.iter().enumerate() {
            assert_eq!(
                lines[idx], *exp,
                "frame capture Lean Oracle drift at query #{idx}: {}",
                queries[idx]
            );
        }
    }
}
