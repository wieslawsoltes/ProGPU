//! Deterministic Frame Capture & Replay CI Gate CLI (`PGFC` v1).
//!
//! Commands:
//! - `emit-canonical <out.pgfc> [--text-digest 0x...] [--geom-digest 0x...] [--trace <out.json>]`
//!   Builds the canonical cross-language geometry+text `PGFC` v1 fixture and writes it to disk.
//! - `verify-replay <baseline.pgfc> <replay.pgfc> [--max-gpu-bytes N] [--max-overdraw N] [--require-formal]`
//!   Decodes both `PGFC` v1 archives and runs the deterministic replay gate (exit 0 on pass, 1 on fail).
//! - `inspect <capture.pgfc> [--trace <out.json>]`
//!   Validates a `PGFC` v1 archive and prints a machine-readable JSON summary.

use progpu::native_scene::frame_profiler::{
    FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM, FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION,
    FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH, FRAME_CAPTURE_FLAG_HAS_OVERDRAW,
    FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS, FrameDeterminismTrailer, FrameGraphCapture,
    FrameMemoryBudgetPolicy, FrameOverdrawBox, FramePassKind, FramePassRecord, PGFC_NO_PARENT_PASS,
    REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED, REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED,
    REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED, decode_pgfc, encode_pgfc, evaluate_memory_budget,
    export_chrome_trace_json, rasterize_overdraw_grid, summarize_overdraw_grid,
    verify_deterministic_replay,
};
use std::{env, fs, process};

fn parse_u64_auto(s: &str) -> Result<u64, String> {
    if let Some(hex) = s.strip_prefix("0x").or_else(|| s.strip_prefix("0X")) {
        u64::from_str_radix(hex, 16).map_err(|e| format!("invalid hex u64 '{s}': {e}"))
    } else {
        s.parse::<u64>()
            .map_err(|e| format!("invalid decimal u64 '{s}': {e}"))
    }
}

/// Builds the canonical cross-language `PGFC` v1 fixture shared identically by Rust, C#, and C++.
fn build_canonical_cross_lang_fixture(
    text_digest: u64,
    geom_digest: u64,
    gpu_pass0_ns: u64,
    gpu_pass1_ns: u64,
) -> FrameGraphCapture {
    let budget = FrameMemoryBudgetPolicy {
        max_gpu_bytes: 16 * 1024 * 1024,
        max_staging_bytes: 4 * 1024 * 1024,
        suspend_target_bytes: 4 * 1024 * 1024,
        max_frame_gpu_duration_ns: 16_000_000,
        max_overdraw_depth: 6,
        max_mean_overdraw_milli: 4000,
    };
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
    let grid = rasterize_overdraw_grid(16, 16, &boxes).expect("canonical overdraw grid");
    let stats = summarize_overdraw_grid(16, 16, &grid);
    let mem = evaluate_memory_budget(
        budget,
        65_536,
        20_480,
        4_096,
        86_016,
        1,
        1,
        gpu_pass0_ns.saturating_add(gpu_pass1_ns),
        stats,
        10.0,
    )
    .expect("canonical memory budget");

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
            gpu_end_ticks: 1000 + gpu_pass0_ns / 10,
            gpu_duration_ns: gpu_pass0_ns,
            cpu_encode_ns: 0,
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
            gpu_end_ticks: 2000 + gpu_pass1_ns / 10,
            gpu_duration_ns: gpu_pass1_ns,
            cpu_encode_ns: 0,
            label: "ProGPU::MainRenderPass".to_string(),
        },
    ];

    let sample_stream: Vec<u8> = vec![0x50, 0x47, 0x53, 0x31, 1, 0, 0, 0, 4, 3, 2, 1, 42, 0, 0, 0];
    let mut flags = FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS
        | FRAME_CAPTURE_FLAG_HAS_OVERDRAW
        | FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM
        | FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH;
    if text_digest != 0 && geom_digest != 0 {
        flags |= FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION;
    }
    let mut gate_flags = 0u32;
    if mem.is_within_budget() {
        gate_flags |= REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED;
    }
    if text_digest != 0 {
        gate_flags |= REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED;
    }
    if geom_digest != 0 {
        gate_flags |= REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED;
    }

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
            gate_flags,
            archive_checksum: 0,
        },
    };
    let encoded = encode_pgfc(&draft).expect("encode canonical");
    decode_pgfc(&encoded).expect("decode canonical")
}

fn print_summary_json(capture: &FrameGraphCapture, bytes_len: usize) {
    let stats = capture.overdraw_stats();
    println!(
        "{{\"bytes\":{},\"frameIndex\":{},\"viewport\":[{},{}],\"passes\":{},\"totalGpuDurationNs\":{},\"ownedGpuBytes\":{},\"maxGpuBytes\":{},\"utilizationBps\":{},\"budgetFlags\":{},\"coveredPixels\":{},\"maxOverdraw\":{},\"meanOverdrawMilli\":{},\"commandStreamHash\":\"0x{:016x}\",\"passGraphHash\":\"0x{:016x}\",\"overdrawHash\":\"0x{:016x}\",\"framebufferHash\":\"0x{:016x}\",\"textProofDigest\":\"0x{:016x}\",\"geometryProofDigest\":\"0x{:016x}\",\"archiveChecksum\":\"0x{:016x}\"}}",
        bytes_len,
        capture.frame_index,
        capture.viewport_width,
        capture.viewport_height,
        capture.passes.len(),
        capture.total_gpu_duration_ns(),
        capture.memory_budget.total_owned_gpu_bytes(),
        capture.memory_budget.max_gpu_bytes,
        capture.memory_budget.utilization_bps,
        capture.memory_budget.budget_flags,
        stats.covered_pixels,
        stats.max_overdraw,
        stats.mean_overdraw_milli,
        capture.trailer.command_stream_hash,
        capture.trailer.pass_graph_hash,
        capture.trailer.overdraw_hash,
        capture.trailer.framebuffer_hash,
        capture.trailer.text_proof_digest,
        capture.trailer.geometry_proof_digest,
        capture.trailer.archive_checksum,
    );
}

fn main() {
    let args: Vec<String> = env::args().collect();
    if args.len() < 2 {
        eprintln!(
            "Usage:\n  {} emit-canonical <out.pgfc> [--text-digest 0x..] [--geom-digest 0x..] [--gpu0-ns N] [--gpu1-ns N] [--trace <out.json>]\n  {} verify-replay <baseline.pgfc> <replay.pgfc> [--max-gpu-bytes N] [--max-overdraw N] [--require-formal]\n  {} inspect <capture.pgfc> [--trace <out.json>]",
            args[0], args[0], args[0]
        );
        process::exit(2);
    }

    match args[1].as_str() {
        "emit-canonical" => {
            if args.len() < 3 {
                eprintln!("missing <out.pgfc>");
                process::exit(2);
            }
            let out_path = &args[2];
            let mut text_digest = 0xAABB_CCDD_EEFF_0011u64;
            let mut geom_digest = 0x9988_7766_5544_3322u64;
            let mut gpu0_ns = 1500u64;
            let mut gpu1_ns = 4200u64;
            let mut trace_path: Option<String> = None;

            let mut i = 3;
            while i < args.len() {
                match args[i].as_str() {
                    "--text-digest" if i + 1 < args.len() => {
                        text_digest = parse_u64_auto(&args[i + 1]).unwrap_or_else(|e| {
                            eprintln!("{e}");
                            process::exit(2);
                        });
                        i += 2;
                    }
                    "--geom-digest" if i + 1 < args.len() => {
                        geom_digest = parse_u64_auto(&args[i + 1]).unwrap_or_else(|e| {
                            eprintln!("{e}");
                            process::exit(2);
                        });
                        i += 2;
                    }
                    "--gpu0-ns" if i + 1 < args.len() => {
                        gpu0_ns = parse_u64_auto(&args[i + 1]).unwrap_or_else(|e| {
                            eprintln!("{e}");
                            process::exit(2);
                        });
                        i += 2;
                    }
                    "--gpu1-ns" if i + 1 < args.len() => {
                        gpu1_ns = parse_u64_auto(&args[i + 1]).unwrap_or_else(|e| {
                            eprintln!("{e}");
                            process::exit(2);
                        });
                        i += 2;
                    }
                    "--trace" if i + 1 < args.len() => {
                        trace_path = Some(args[i + 1].clone());
                        i += 2;
                    }
                    other => {
                        eprintln!("unknown option: {other}");
                        process::exit(2);
                    }
                }
            }

            let capture =
                build_canonical_cross_lang_fixture(text_digest, geom_digest, gpu0_ns, gpu1_ns);
            let encoded = encode_pgfc(&capture).expect("encode_pgfc");
            fs::write(out_path, &encoded).expect("write pgfc file");
            if let Some(tp) = trace_path {
                fs::write(&tp, export_chrome_trace_json(&capture)).expect("write trace json");
            }
            print_summary_json(&capture, encoded.len());
        }
        "verify-replay" => {
            if args.len() < 4 {
                eprintln!("missing <baseline.pgfc> <replay.pgfc>");
                process::exit(2);
            }
            let base_bytes = fs::read(&args[2]).expect("read baseline");
            let replay_bytes = fs::read(&args[3]).expect("read replay");
            let baseline = decode_pgfc(&base_bytes).unwrap_or_else(|e| {
                eprintln!("baseline decode failed: {e}");
                process::exit(1);
            });
            let replay = decode_pgfc(&replay_bytes).unwrap_or_else(|e| {
                eprintln!("replay decode failed: {e}");
                process::exit(1);
            });

            let mut policy = FrameMemoryBudgetPolicy {
                max_gpu_bytes: baseline.memory_budget.max_gpu_bytes,
                max_staging_bytes: baseline.memory_budget.max_staging_bytes,
                suspend_target_bytes: baseline.memory_budget.suspend_target_bytes,
                max_frame_gpu_duration_ns: 16_000_000,
                max_overdraw_depth: 6,
                max_mean_overdraw_milli: 4000,
            };
            let mut require_formal = false;
            let mut i = 4;
            while i < args.len() {
                match args[i].as_str() {
                    "--max-gpu-bytes" if i + 1 < args.len() => {
                        policy.max_gpu_bytes = parse_u64_auto(&args[i + 1]).unwrap();
                        i += 2;
                    }
                    "--max-overdraw" if i + 1 < args.len() => {
                        policy.max_overdraw_depth = parse_u64_auto(&args[i + 1]).unwrap() as u32;
                        i += 2;
                    }
                    "--require-formal" => {
                        require_formal = true;
                        i += 1;
                    }
                    other => {
                        eprintln!("unknown option: {other}");
                        process::exit(2);
                    }
                }
            }

            let report = verify_deterministic_replay(&baseline, &replay, policy, require_formal);
            println!(
                "{{\"passed\":{},\"gateFlags\":{},\"budgetViolations\":{},\"commandStreamMatched\":{},\"passGraphMatched\":{},\"overdrawMatched\":{},\"framebufferMatched\":{},\"textProofAttested\":{},\"geometryProofAttested\":{},\"baselineGpuDurationNs\":{},\"replayGpuDurationNs\":{},\"replayOwnedGpuBytes\":{},\"replayMaxOverdraw\":{},\"replayMeanOverdrawMilli\":{},\"failureSummary\":\"{}\"}}",
                report.passed,
                report.gate_flags,
                report.budget_violations,
                report.command_stream_matched,
                report.pass_graph_matched,
                report.overdraw_matched,
                report.framebuffer_matched,
                report.text_proof_attested,
                report.geometry_proof_attested,
                report.baseline_gpu_duration_ns,
                report.replay_gpu_duration_ns,
                report.replay_owned_gpu_bytes,
                report.replay_max_overdraw,
                report.replay_mean_overdraw_milli,
                report.failure_summary
            );
            if !report.passed {
                process::exit(1);
            }
        }
        "inspect" => {
            if args.len() < 3 {
                eprintln!("missing <capture.pgfc>");
                process::exit(2);
            }
            let bytes = fs::read(&args[2]).expect("read capture");
            let capture = decode_pgfc(&bytes).unwrap_or_else(|e| {
                eprintln!("decode failed: {e}");
                process::exit(1);
            });
            if args.len() >= 5 && args[3] == "--trace" {
                fs::write(&args[4], export_chrome_trace_json(&capture)).expect("write trace");
            }
            print_summary_json(&capture, bytes.len());
        }
        cmd => {
            eprintln!("unknown subcommand: {cmd}");
            process::exit(2);
        }
    }
}
