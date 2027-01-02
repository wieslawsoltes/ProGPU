//! Integration tests for ProGPU's Deterministic Frame Capture, GPU Profiler & Replay Suite
//! (`PGFC` v1) in pure safe Rust (`#![forbid(unsafe_code)]`).

use progpu::native_scene::{
    NativeSceneBuilder,
    frame_profiler::{
        DEFAULT_OVERDRAW_PALETTE, FNV1A_OFFSET_BASIS, FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM,
        FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION, FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH,
        FRAME_CAPTURE_FLAG_HAS_OVERDRAW, FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS, FrameCaptureError,
        FrameDeterminismTrailer, FrameGraphCapture, FrameMemoryBudgetPolicy, FrameOverdrawBox,
        FramePassKind, FramePassRecord, MEMORY_BUDGET_FLAG_GPU_EXCEEDED,
        MEMORY_BUDGET_FLAG_OVERDRAW_EXCEEDED, MEMORY_BUDGET_FLAG_PASS_TIME_EXCEEDED,
        MEMORY_BUDGET_FLAG_STAGING_EXCEEDED, PGFC_ENDIAN_MARKER, PGFC_MAGIC, PGFC_NO_PARENT_PASS,
        PGFC_VERSION, REPLAY_GATE_FLAG_COMMAND_STREAM_MATCHED,
        REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED, REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED,
        REPLAY_GATE_FLAG_OVERDRAW_MATCHED, REPLAY_GATE_FLAG_PASS_GRAPH_MATCHED,
        REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED, align_up_8, capture_pgs1_stream_deterministic,
        classify_overdraw_bucket, colorize_overdraw_grid_rgba8, compute_fnv1a64,
        compute_logical_texture_bytes, compute_overdraw_hash, compute_pass_graph_hash,
        compute_timestamp_duration_ns, decode_pgfc, encode_pgfc, evaluate_memory_budget,
        export_chrome_trace_json, rasterize_overdraw_grid, summarize_overdraw_grid,
        try_allocate_timestamp_pair, verify_deterministic_replay,
    },
};

fn build_canonical_capture(
    gpu_dur0: u64,
    gpu_dur1: u64,
    text_digest: u64,
    geom_digest: u64,
    overdraw_boxes: &[FrameOverdrawBox],
    owned_buf_bytes: u64,
    staging_bytes: u64,
) -> FrameGraphCapture {
    let budget = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 16 * 1024 * 1024,
        max_staging_bytes: 4 * 1024 * 1024,
        suspend_target_bytes: 4 * 1024 * 1024,
        max_frame_gpu_duration_ns: 16_000_000,
        max_overdraw_depth: 6,
        max_mean_overdraw_milli: 4000,
    };
    let grid = rasterize_overdraw_grid(16, 16, overdraw_boxes).expect("rasterize overdraw");
    let stats = summarize_overdraw_grid(16, 16, &grid);
    let total_gpu = gpu_dur0.saturating_add(gpu_dur1);
    let mem = evaluate_memory_budget(
        budget,
        owned_buf_bytes,
        20_480,
        staging_bytes,
        owned_buf_bytes + 20_480,
        2,
        1,
        total_gpu,
        stats,
        10.0,
    )
    .expect("evaluate budget");

    let passes = vec![
        FramePassRecord {
            pass_index: 0,
            kind: FramePassKind::Compute,
            parent_pass_index: PGFC_NO_PARENT_PASS,
            draw_calls: 0,
            dispatch_calls: 1,
            primitive_count: 32,
            begin_timestamp_slot: 0,
            end_timestamp_slot: 1,
            gpu_begin_ticks: 1000,
            gpu_end_ticks: 1000 + gpu_dur0 / 10,
            gpu_duration_ns: gpu_dur0,
            cpu_encode_ns: 1200,
            label: "ProGPU::GlyphRasterCompute".to_string(),
        },
        FramePassRecord {
            pass_index: 1,
            kind: FramePassKind::Render,
            parent_pass_index: PGFC_NO_PARENT_PASS,
            draw_calls: 1,
            dispatch_calls: 0,
            primitive_count: 24,
            begin_timestamp_slot: 2,
            end_timestamp_slot: 3,
            gpu_begin_ticks: 2000,
            gpu_end_ticks: 2000 + gpu_dur1 / 10,
            gpu_duration_ns: gpu_dur1,
            cpu_encode_ns: 2400,
            label: "ProGPU::MainRenderPass".to_string(),
        },
    ];

    let sample_stream: Vec<u8> = vec![0x50, 0x47, 0x53, 0x31, 1, 0, 0, 0, 4, 3, 2, 1, 42, 0, 0, 0];
    let flags = FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS
        | FRAME_CAPTURE_FLAG_HAS_OVERDRAW
        | FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM
        | FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH
        | FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION;
    let draft = FrameGraphCapture {
        frame_index: 7,
        viewport_width: 16,
        viewport_height: 16,
        dpi_scale: 2.0,
        target_format: 1,
        flags,
        passes,
        memory_budget: mem,
        command_stream: sample_stream,
        overdraw_width: 16,
        overdraw_height: 16,
        overdraw_grid: grid,
        trailer: FrameDeterminismTrailer {
            command_stream_hash: 0,
            pass_graph_hash: 0,
            overdraw_hash: 0,
            framebuffer_hash: 0x1122_3344_5566_7788,
            text_proof_digest: text_digest,
            geometry_proof_digest: geom_digest,
            gate_flags: REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED
                | REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED
                | REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED,
            archive_checksum: 0,
        },
    };
    let bytes = encode_pgfc(&draft).expect("encode_pgfc");
    decode_pgfc(&bytes).expect("decode_pgfc")
}

#[test]
fn pgfc_v1_round_trip_and_tamper_detection() {
    let boxes = [
        FrameOverdrawBox {
            min_x: 0,
            min_y: 0,
            max_x: 8,
            max_y: 8,
            weight: 1,
            pass_index: 1,
            flags: 1,
            reserved: 0,
        },
        FrameOverdrawBox {
            min_x: 4,
            min_y: 4,
            max_x: 12,
            max_y: 12,
            weight: 2,
            pass_index: 1,
            flags: 1,
            reserved: 0,
        },
    ];
    let capture = build_canonical_capture(
        1500,
        4200,
        0xAABB_CCDD_EEFF_0011,
        0x9988_7766_5544_3322,
        &boxes,
        65_536,
        4_096,
    );
    let encoded = encode_pgfc(&capture).expect("encode_pgfc");

    // Verify wire header invariants (matching C# and C++).
    assert_eq!(
        u32::from_le_bytes(encoded[0..4].try_into().unwrap()),
        PGFC_MAGIC
    );
    assert_eq!(
        u32::from_le_bytes(encoded[4..8].try_into().unwrap()),
        PGFC_VERSION
    );
    assert_eq!(
        u32::from_le_bytes(encoded[8..12].try_into().unwrap()),
        PGFC_ENDIAN_MARKER
    );
    assert_eq!(encoded.len() % 8, 0);

    let decoded = decode_pgfc(&encoded).expect("decode_pgfc");
    assert_eq!(decoded.frame_index, 7);
    assert_eq!(decoded.passes.len(), 2);
    assert_eq!(decoded.passes[0].label, "ProGPU::GlyphRasterCompute");
    assert_eq!(decoded.passes[1].label, "ProGPU::MainRenderPass");
    assert_eq!(decoded.total_gpu_duration_ns(), 5_700);
    assert_eq!(
        decoded.trailer.command_stream_hash,
        compute_fnv1a64(&decoded.command_stream, FNV1A_OFFSET_BASIS)
    );
    assert_eq!(
        decoded.trailer.pass_graph_hash,
        compute_pass_graph_hash(&decoded.passes)
    );
    assert_eq!(
        decoded.trailer.overdraw_hash,
        compute_overdraw_hash(16, 16, &decoded.overdraw_grid)
    );

    // Bit-exact idempotence on re-encode.
    let reencoded = encode_pgfc(&decoded).expect("re-encode");
    assert_eq!(encoded, reencoded);

    // Tamper detection: flipping any payload byte breaks archive checksum.
    let mut tampered = encoded.clone();
    tampered[20] ^= 0x01;
    assert_eq!(
        decode_pgfc(&tampered),
        Err(FrameCaptureError::ChecksumMismatch)
    );

    // Truncated archive rejected cleanly.
    assert_eq!(
        decode_pgfc(&encoded[..32]),
        Err(FrameCaptureError::Truncated)
    );

    // Bad magic rejected cleanly.
    let mut bad_magic = encoded.clone();
    bad_magic[0] = b'X';
    assert!(matches!(
        decode_pgfc(&bad_magic),
        Err(FrameCaptureError::InvalidMagic(_))
    ));
}

#[test]
fn timestamp_slot_allocation_and_duration_invariants() {
    let mut used = std::collections::HashSet::new();
    for p in 0..16u32 {
        let (begin, end) = try_allocate_timestamp_pair(p, 16).expect("allocate pair");
        assert_eq!(begin, 2 * p);
        assert_eq!(end, 2 * p + 1);
        assert!(end < 32);
        assert!(used.insert(begin));
        assert!(used.insert(end));
    }
    assert_eq!(try_allocate_timestamp_pair(16, 16), None);
    assert_eq!(compute_timestamp_duration_ns(100, 100, 10.0), 0);
    assert_eq!(compute_timestamp_duration_ns(200, 100, 10.0), 0);
    assert_eq!(compute_timestamp_duration_ns(100, 250, 0.0), 0);
    assert_eq!(compute_timestamp_duration_ns(100, 250, f32::NAN), 0);
    assert_eq!(compute_timestamp_duration_ns(100, 250, 12.5), 1875);
    assert_eq!(compute_timestamp_duration_ns(0, u64::MAX, 2.0), u64::MAX);
}

#[test]
fn overdraw_rasterizer_buckets_saturation_and_colorization() {
    // Disjoint + overlapping boxes:
    // [0..8, 0..8] weight 1 -> 64 px
    // [4..12, 4..12] weight 2 -> 64 px, overlapping 16 px -> depth 3
    let boxes = [
        FrameOverdrawBox {
            min_x: 0,
            min_y: 0,
            max_x: 8,
            max_y: 8,
            weight: 1,
            pass_index: 0,
            flags: 1,
            reserved: 0,
        },
        FrameOverdrawBox {
            min_x: 4,
            min_y: 4,
            max_x: 12,
            max_y: 12,
            weight: 2,
            pass_index: 0,
            flags: 1,
            reserved: 0,
        },
    ];
    let grid = rasterize_overdraw_grid(16, 16, &boxes).expect("rasterize");
    let stats = summarize_overdraw_grid(16, 16, &grid);
    assert_eq!(stats.covered_pixels, 112); // 48 (depth 1) + 48 (depth 2) + 16 (depth 3)
    assert_eq!(stats.max_overdraw, 3);
    assert_eq!(stats.total_overdraw, 48 + 48 * 2 + 16 * 3); // 192
    assert_eq!(stats.mean_overdraw_milli, (192 * 1000) / 112);
    assert_eq!(stats.buckets[0], 256 - 112);
    assert_eq!(stats.buckets[1], 48);
    assert_eq!(stats.buckets[2], 48);
    assert_eq!(stats.buckets[3], 16);

    // Saturation at 255
    let sat_boxes = [
        FrameOverdrawBox {
            min_x: 0,
            min_y: 0,
            max_x: 2,
            max_y: 2,
            weight: 200,
            pass_index: 0,
            flags: 1,
            reserved: 0,
        },
        FrameOverdrawBox {
            min_x: 0,
            min_y: 0,
            max_x: 2,
            max_y: 2,
            weight: 200,
            pass_index: 0,
            flags: 1,
            reserved: 0,
        },
    ];
    let sat_grid = rasterize_overdraw_grid(2, 2, &sat_boxes).expect("sat");
    assert_eq!(sat_grid, vec![255, 255, 255, 255]);

    // Bucket classification matches OverdrawColorFilter.wgsl & Lean overdrawBucket
    assert_eq!(classify_overdraw_bucket(0), None);
    assert_eq!(classify_overdraw_bucket(1), Some(0));
    assert_eq!(classify_overdraw_bucket(2), Some(1));
    assert_eq!(classify_overdraw_bucket(5), Some(4));
    assert_eq!(classify_overdraw_bucket(6), Some(5));
    assert_eq!(classify_overdraw_bucket(255), Some(5));

    let rgba = colorize_overdraw_grid_rgba8(16, 16, &grid, Some(&DEFAULT_OVERDRAW_PALETTE));
    assert_eq!(rgba.len(), 16 * 16 * 4);
    // Uncovered pixel (15, 15) must stay transparent zero.
    let uncovered = (15 * 16 + 15) * 4;
    assert_eq!(&rgba[uncovered..uncovered + 4], &[0, 0, 0, 0]);
    // Covered pixel (5, 5) has depth 3 -> bucket 2 (greenish premul), non-zero alpha.
    let hot = (5 * 16 + 5) * 4;
    assert!(rgba[hot + 3] > 150);
    // Premultiplied invariant: r,g,b <= a
    assert!(rgba[hot] <= rgba[hot + 3]);
    assert!(rgba[hot + 1] <= rgba[hot + 3]);
    assert!(rgba[hot + 2] <= rgba[hot + 3]);
}

#[test]
fn memory_budget_and_logical_texture_bytes() {
    // 64x64 RGBA8 with 2 mip levels: (64*64 + 32*32) * 4 = 20480
    assert_eq!(
        compute_logical_texture_bytes(64, 64, 1, 2, 1, 4, false),
        Some(20_480)
    );
    assert_eq!(
        compute_logical_texture_bytes(0, 64, 1, 1, 1, 4, false),
        None
    );

    // Invalid budget policy: suspend_target_bytes > max_gpu_bytes
    let invalid = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 1024,
        suspend_target_bytes: 2048,
        ..Default::default()
    };
    assert!(!invalid.is_valid());
    assert_eq!(
        evaluate_memory_budget(invalid, 0, 0, 0, 0, 0, 0, 0, Default::default(), 1.0),
        Err(FrameCaptureError::InvalidBudgetPolicy)
    );

    // Trigger all 4 violation flags simultaneously
    let tight = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 1000,
        max_staging_bytes: 500,
        suspend_target_bytes: 500,
        max_frame_gpu_duration_ns: 10_000,
        max_overdraw_depth: 2,
        max_mean_overdraw_milli: 1500,
    };
    let stats = summarize_overdraw_grid(2, 2, &[3, 3, 3, 3]);
    let rec =
        evaluate_memory_budget(tight, 800, 400, 600, 1200, 1, 1, 15_000, stats, 1.0).expect("eval");
    assert_eq!(rec.utilization_bps, 12_000);
    assert_ne!(rec.budget_flags & MEMORY_BUDGET_FLAG_GPU_EXCEEDED, 0);
    assert_ne!(rec.budget_flags & MEMORY_BUDGET_FLAG_STAGING_EXCEEDED, 0);
    assert_ne!(rec.budget_flags & MEMORY_BUDGET_FLAG_PASS_TIME_EXCEEDED, 0);
    assert_ne!(rec.budget_flags & MEMORY_BUDGET_FLAG_OVERDRAW_EXCEEDED, 0);
    assert!(!rec.is_within_budget());
}

#[test]
fn deterministic_replay_ignores_timing_jitter_and_fails_closed_on_regressions() {
    let boxes = [FrameOverdrawBox {
        min_x: 0,
        min_y: 0,
        max_x: 8,
        max_y: 8,
        weight: 1,
        pass_index: 1,
        flags: 1,
        reserved: 0,
    }];
    let baseline = build_canonical_capture(
        1500,
        4200,
        0x1111_2222_3333_4444,
        0x5555_6666_7777_8888,
        &boxes,
        65_536,
        4_096,
    );
    // Different hardware GPU durations, identical topology/overdraw/stream/proofs -> PASS!
    let replay_fast = build_canonical_capture(
        900,
        2800,
        0x1111_2222_3333_4444,
        0x5555_6666_7777_8888,
        &boxes,
        65_536,
        4_096,
    );
    let policy = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 16 * 1024 * 1024,
        max_staging_bytes: 4 * 1024 * 1024,
        suspend_target_bytes: 4 * 1024 * 1024,
        max_frame_gpu_duration_ns: 16_000_000,
        max_overdraw_depth: 6,
        max_mean_overdraw_milli: 4000,
    };
    let ok = verify_deterministic_replay(&baseline, &replay_fast, policy, true);
    assert!(ok.passed, "expected pass, got: {}", ok.failure_summary);
    assert_ne!(ok.gate_flags & REPLAY_GATE_FLAG_COMMAND_STREAM_MATCHED, 0);
    assert_ne!(ok.gate_flags & REPLAY_GATE_FLAG_PASS_GRAPH_MATCHED, 0);
    assert_ne!(ok.gate_flags & REPLAY_GATE_FLAG_OVERDRAW_MATCHED, 0);
    assert_ne!(ok.gate_flags & REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED, 0);
    assert_ne!(ok.gate_flags & REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED, 0);
    assert_ne!(ok.gate_flags & REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED, 0);

    // Proof digest drift MUST fail closed when require_formal_attestation = true!
    let replay_drifted_proof = build_canonical_capture(
        900,
        2800,
        0xDEAD_BEEF_0000_0001,
        0x5555_6666_7777_8888,
        &boxes,
        65_536,
        4_096,
    );
    let failed_proof = verify_deterministic_replay(&baseline, &replay_drifted_proof, policy, true);
    assert!(!failed_proof.passed);
    assert!(!failed_proof.text_proof_attested);
    assert!(failed_proof.failure_summary.contains("text_proof"));

    // Overdraw regression MUST fail closed!
    let heavier_boxes = [
        boxes[0],
        FrameOverdrawBox {
            min_x: 0,
            min_y: 0,
            max_x: 8,
            max_y: 8,
            weight: 4,
            pass_index: 1,
            flags: 1,
            reserved: 0,
        },
    ];
    let replay_overdraw = build_canonical_capture(
        900,
        2800,
        0x1111_2222_3333_4444,
        0x5555_6666_7777_8888,
        &heavier_boxes,
        65_536,
        4_096,
    );
    let failed_od = verify_deterministic_replay(&baseline, &replay_overdraw, policy, true);
    assert!(!failed_od.passed);
    assert!(!failed_od.overdraw_matched);
}

#[test]
fn pgs1_deterministic_stream_capture_and_chrome_trace() {
    use progpu::native_scene::wire;
    let mut builder = NativeSceneBuilder::new(42, 1).expect("new builder");
    let state_idx = builder
        .add_state(NativeSceneBuilder::identity_state())
        .expect("add identity state");
    let prims = [
        wire::AnalyticPrimitive {
            kind: 0,
            flags: 0,
            x: 8.0,
            y: 8.0,
            width: 40.0,
            height: 24.0,
            corner_radius: 0.0,
            stroke_thickness: 0.0,
            color: wire::Color {
                r: 0.2,
                g: 0.5,
                b: 0.9,
                a: 1.0,
            },
            transform: NativeSceneBuilder::identity_transform(),
        },
        wire::AnalyticPrimitive {
            kind: 0,
            flags: 0,
            x: 16.0,
            y: 12.0,
            width: 44.0,
            height: 28.0,
            corner_radius: 4.0,
            stroke_thickness: 0.0,
            color: wire::Color {
                r: 0.9,
                g: 0.3,
                b: 0.2,
                a: 0.8,
            },
            transform: NativeSceneBuilder::identity_transform(),
        },
    ];
    builder
        .draw_analytic(
            &prims,
            &[],
            wire::ImageRect {
                x: 8.0,
                y: 8.0,
                width: 52.0,
                height: 32.0,
            },
            state_idx,
        )
        .expect("draw_analytic");
    let (stream, _metrics) = builder.build().expect("build PGS1 stream");

    let boxes = [
        FrameOverdrawBox {
            min_x: 8,
            min_y: 8,
            max_x: 48,
            max_y: 32,
            weight: 1,
            pass_index: 0,
            flags: 1,
            reserved: 0,
        },
        FrameOverdrawBox {
            min_x: 16,
            min_y: 12,
            max_x: 60,
            max_y: 40,
            weight: 1,
            pass_index: 0,
            flags: 1,
            reserved: 0,
        },
    ];
    let policy = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 16 * 1024 * 1024,
        max_staging_bytes: 4 * 1024 * 1024,
        suspend_target_bytes: 4 * 1024 * 1024,
        max_frame_gpu_duration_ns: 16_000_000,
        max_overdraw_depth: 4,
        max_mean_overdraw_milli: 2500,
    };

    let c1 = capture_pgs1_stream_deterministic(
        &stream,
        1,
        64,
        64,
        1.0,
        22,
        policy,
        &boxes,
        0,
        0xCAFE_0001,
        0xBEEF_0002,
    )
    .expect("capture 1");
    let c2 = capture_pgs1_stream_deterministic(
        &stream,
        1,
        64,
        64,
        1.0,
        22,
        policy,
        &boxes,
        0,
        0xCAFE_0001,
        0xBEEF_0002,
    )
    .expect("capture 2");

    // Bit-exact serialized PGFC archive across deterministic runs.
    let b1 = encode_pgfc(&c1).expect("encode 1");
    let b2 = encode_pgfc(&c2).expect("encode 2");
    assert_eq!(b1, b2);

    let report = verify_deterministic_replay(&c1, &c2, policy, true);
    assert!(report.passed, "replay failed: {}", report.failure_summary);

    let trace = export_chrome_trace_json(&c1);
    assert!(trace.contains("\"traceEvents\":["));
    assert!(trace.contains("ProGPU::MainRenderPass"));
    assert!(trace.contains("\"ProGPU Memory\""));
    assert!(trace.contains("\"ph\":\"C\""));
    assert!(trace.contains("\"progpuFrameSummary\""));
    assert_eq!(align_up_8(13), Some(16));

    // Automatic PGS1 overdraw extraction (empty explicit box list) must detect overlapping draws.
    let auto_cap = capture_pgs1_stream_deterministic(
        &stream,
        2,
        64,
        64,
        1.0,
        22,
        policy,
        &[],
        0xCAFE_1234,
        0xCAFE_0001,
        0xBEEF_0002,
    )
    .expect("auto PGS1 capture");
    let auto_stats = auto_cap.overdraw_stats();
    assert!(auto_stats.covered_pixels > 0);
    assert!(auto_stats.max_overdraw >= 1);
}

#[test]
fn hardening_enforces_2048_cap_rejects_corrupt_wire_and_detects_live_tamper() {
    use progpu::native_scene::frame_profiler::{
        OVERDRAW_BOX_FLAG_DISABLED, PGFC_MAX_TIMESTAMPED_PASSES,
    };

    // 1. WebGPU 4096-query / 2048-pass cap
    assert_eq!(PGFC_MAX_TIMESTAMPED_PASSES, 2048);
    assert_eq!(try_allocate_timestamp_pair(2047, 2048), Some((4094, 4095)));
    assert_eq!(try_allocate_timestamp_pair(2048, 2048), None);
    assert_eq!(try_allocate_timestamp_pair(0, 2049), None);

    // 2. Disabled overdraw box flag is skipped cleanly.
    let boxes = [
        FrameOverdrawBox {
            min_x: 0,
            min_y: 0,
            max_x: 4,
            max_y: 4,
            weight: 1,
            pass_index: 0,
            flags: 1,
            reserved: 0,
        },
        FrameOverdrawBox {
            min_x: 0,
            min_y: 0,
            max_x: 4,
            max_y: 4,
            weight: 5,
            pass_index: 0,
            flags: OVERDRAW_BOX_FLAG_DISABLED,
            reserved: 0,
        },
    ];
    let grid = rasterize_overdraw_grid(4, 4, &boxes).expect("rasterize");
    assert_eq!(grid, vec![1u8; 16]);

    // Helper to re-sign whole-archive checksum after mutating raw wire bytes so decoder checks
    // exercise structural validation rather than checksum rejection.
    let resign = |buf: &mut [u8]| {
        let len = buf.len();
        let csum = compute_fnv1a64(&buf[..len - 8], FNV1A_OFFSET_BASIS);
        buf[len - 8..].copy_from_slice(&csum.to_le_bytes());
    };

    // 3. Build an archive with non-8-aligned label length ("A" -> 3 bytes -> 5 padding bytes)
    //    and non-8-aligned command stream (3 bytes -> 5 padding bytes) and verify non-zero padding
    //    and invalid UTF-8 are rejected even with valid checksums!
    let mut cap = build_canonical_capture(1500, 4200, 0x1111, 0x2222, &boxes[..1], 65_536, 4_096);
    cap.passes.truncate(1);
    cap.passes[0].label = "A".to_string();
    cap.command_stream = vec![0x50, 0x47, 0x53];
    let encoded = encode_pgfc(&cap).expect("encode compact");
    assert!(decode_pgfc(&encoded).is_ok());

    // Header(64) + 1*Pass(64) + Mem(80) = 208 -> label table: [1, 0, 'A', pad, pad, pad, pad, pad]
    let mut bad_pad = encoded.clone();
    bad_pad[208 + 3] = 0xAA;
    resign(&mut bad_pad);
    assert!(decode_pgfc(&bad_pad).is_err());

    // Invalid UTF-8 in label byte (0xFF) with valid checksum -> must reject.
    let mut bad_utf8 = encoded.clone();
    bad_utf8[208 + 2] = 0xFF;
    resign(&mut bad_utf8);
    assert!(decode_pgfc(&bad_utf8).is_err());

    // Non-zero reserved dword in memory record (offset 64 + 64 + 76 = 204) -> must reject.
    let mut bad_mem_res = encoded.clone();
    bad_mem_res[204] = 1;
    resign(&mut bad_mem_res);
    assert!(decode_pgfc(&bad_mem_res).is_err());

    // 4. Fail-closed dropped framebuffer_hash = 0 (even without require_formal_attestation)
    let policy = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 16 * 1024 * 1024,
        max_staging_bytes: 4 * 1024 * 1024,
        suspend_target_bytes: 4 * 1024 * 1024,
        max_frame_gpu_duration_ns: 16_000_000,
        max_overdraw_depth: 6,
        max_mean_overdraw_milli: 4000,
    };
    let baseline = build_canonical_capture(1500, 4200, 0x1111, 0x2222, &boxes[..1], 65_536, 4_096);
    let mut dropped_fb = baseline.clone();
    dropped_fb.trailer.framebuffer_hash = 0;
    let fb_rep = verify_deterministic_replay(&baseline, &dropped_fb, policy, false);
    assert!(!fb_rep.passed);
    assert!(!fb_rep.framebuffer_matched);

    // 5. Live payload tamper detection: mutating command_stream or overdraw_grid in memory
    //    WITHOUT changing trailer must STILL fail closed!
    let mut tampered_stream = baseline.clone();
    tampered_stream.command_stream[0] ^= 0xFF;
    let stream_rep = verify_deterministic_replay(&baseline, &tampered_stream, policy, true);
    assert!(!stream_rep.passed);
    assert!(!stream_rep.command_stream_matched);

    let mut tampered_od = baseline.clone();
    tampered_od.overdraw_grid[0] = tampered_od.overdraw_grid[0].wrapping_add(1);
    let od_rep = verify_deterministic_replay(&baseline, &tampered_od, policy, true);
    assert!(!od_rep.passed);
    assert!(!od_rep.overdraw_matched);

    // 6. RFC 8259 control character escaping (< 0x20) + ProGPU Memory counter in Chrome Trace JSON.
    let mut ctrl_cap = baseline.clone();
    ctrl_cap.passes[0].label = "Pass\"\x01\x1f\t\n\\End".to_string();
    let trace = export_chrome_trace_json(&ctrl_cap);
    assert!(trace.contains("\\u0001"));
    assert!(trace.contains("\\u001f"));
    assert!(trace.contains("\\t\\n\\\\End"));
    assert!(trace.contains("\"name\":\"ProGPU Memory\""));
    assert!(trace.contains("\"ph\":\"C\""));
    assert!(!trace.bytes().any(|b| b < 0x20));
}
