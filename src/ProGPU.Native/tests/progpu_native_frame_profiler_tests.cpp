#include "progpu_native.h"
#include "progpu_native_frame_profiler.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <iostream>
#include <string>
#include <vector>

namespace {

bool fail(const char* expr, int line) {
    std::fprintf(stderr, "FAIL line %d: %s\n", line, expr);
    return false;
}

#define CHECK(expr) do { if (!(expr)) return fail(#expr, __LINE__); } while (false)

bool test_pgfc_roundtrip_and_tamper() {
    const auto cap = progpu::profiler::build_canonical_cross_language_fixture(
        0xAABBCCDDEEFF0011ULL,
        0x9988776655443322ULL,
        1500ULL,
        4200ULL);
    std::vector<std::uint8_t> bytes;
    CHECK(progpu::profiler::encode_pgfc(cap, bytes));
    CHECK((bytes.size() % 8U) == 0U);
    CHECK(bytes.size() >= progpu::profiler::kPgfcHeaderSize +
          progpu::profiler::kPgfcMemoryRecordSize +
          progpu::profiler::kPgfcTrailerSize);

    progpu::profiler::frame_graph_capture decoded{};
    CHECK(progpu::profiler::decode_pgfc(bytes.data(), bytes.size(), decoded));
    CHECK(decoded.frame_index == 7ULL);
    CHECK(decoded.passes.size() == 2U);
    CHECK(decoded.passes[0].label == "ProGPU::GlyphRasterCompute");
    CHECK(decoded.passes[1].label == "ProGPU::MainRenderPass");
    CHECK(decoded.total_gpu_duration_ns() == 5700ULL);

    // Bit-exact idempotence.
    std::vector<std::uint8_t> reencoded;
    CHECK(progpu::profiler::encode_pgfc(decoded, reencoded));
    CHECK(bytes == reencoded);

    // Tamper detection.
    auto tampered = bytes;
    tampered[20] ^= 0x01U;
    progpu::profiler::frame_graph_capture bad{};
    CHECK(!progpu::profiler::decode_pgfc(tampered.data(), tampered.size(), bad));
    CHECK(!progpu::profiler::decode_pgfc(bytes.data(), 32U, bad));
    return true;
}

bool test_timestamps_and_memory_budget() {
    std::uint32_t b = 0U, e = 0U;
    for (std::uint32_t p = 0U; p < 16U; ++p) {
        CHECK(progpu::profiler::try_allocate_timestamp_pair(p, 16U, b, e));
        CHECK(b == 2U * p);
        CHECK(e == 2U * p + 1U);
    }
    CHECK(!progpu::profiler::try_allocate_timestamp_pair(16U, 16U, b, e));
    CHECK(progpu::profiler::compute_timestamp_duration_ns(100ULL, 100ULL, 10.0f) == 0ULL);
    CHECK(progpu::profiler::compute_timestamp_duration_ns(200ULL, 100ULL, 10.0f) == 0ULL);
    CHECK(progpu::profiler::compute_timestamp_duration_ns(100ULL, 250ULL, 12.5f) == 1875ULL);

    std::uint64_t tex_bytes = 0ULL;
    CHECK(progpu::profiler::try_compute_logical_texture_bytes(64U, 64U, 1U, 2U, 1U, 4U, false, tex_bytes));
    CHECK(tex_bytes == 20480ULL);

    progpu::profiler::frame_memory_budget_policy invalid{};
    invalid.max_gpu_bytes = 1024ULL;
    invalid.suspend_target_bytes = 2048ULL;
    progpu::profiler::frame_memory_budget_record rec{};
    CHECK(!progpu::profiler::evaluate_memory_budget(
        invalid, 0ULL, 0ULL, 0ULL, 0ULL, 0U, 0U, 0ULL, {}, 1.0f, rec));
    return true;
}

bool test_overdraw_and_replay_gate() {
    const progpu::profiler::frame_overdraw_box boxes[2] = {
        {0U, 0U, 8U, 8U, 1U, 0U, 1U, 0U},
        {4U, 4U, 12U, 12U, 2U, 0U, 1U, 0U},
    };
    std::vector<std::uint8_t> grid;
    CHECK(progpu::profiler::rasterize_overdraw_grid(16U, 16U, boxes, 2U, grid));
    const auto stats = progpu::profiler::summarize_overdraw_grid(16U, 16U, grid.data(), grid.size());
    CHECK(stats.covered_pixels == 112U);
    CHECK(stats.max_overdraw == 3U);
    CHECK(stats.total_overdraw == 192ULL);
    CHECK(stats.mean_overdraw_milli == 1714U);
    CHECK(progpu::profiler::classify_overdraw_bucket(0U) == -1);
    CHECK(progpu::profiler::classify_overdraw_bucket(1U) == 0);
    CHECK(progpu::profiler::classify_overdraw_bucket(6U) == 5);
    CHECK(progpu::profiler::classify_overdraw_bucket(255U) == 5);

    const auto rgba = progpu::profiler::colorize_overdraw_grid_rgba8(16U, 16U, grid.data(), grid.size());
    CHECK(rgba.size() == 16U * 16U * 4U);
    const std::size_t hot = (5U * 16U + 5U) * 4U;
    CHECK(rgba[hot + 3U] > 150U);
    CHECK(rgba[hot + 0U] <= rgba[hot + 3U]);

    const auto baseline = progpu::profiler::build_canonical_cross_language_fixture(
        0x1111222233334444ULL, 0x5555666677778888ULL, 1500ULL, 4200ULL);
    const auto replay_fast = progpu::profiler::build_canonical_cross_language_fixture(
        0x1111222233334444ULL, 0x5555666677778888ULL, 800ULL, 2100ULL);
    progpu::profiler::frame_memory_budget_policy policy{};
    policy.max_gpu_bytes = 16ULL * 1024ULL * 1024ULL;
    policy.max_staging_bytes = 4ULL * 1024ULL * 1024ULL;
    policy.suspend_target_bytes = 4ULL * 1024ULL * 1024ULL;
    policy.max_frame_gpu_duration_ns = 16000000ULL;
    policy.max_overdraw_depth = 6U;
    policy.max_mean_overdraw_milli = 4000U;

    const auto ok = progpu::profiler::verify_deterministic_replay(baseline, replay_fast, policy, true);
    CHECK(ok.passed);

    const auto drifted = progpu::profiler::build_canonical_cross_language_fixture(
        0xDEADBEEF00000001ULL, 0x5555666677778888ULL, 800ULL, 2100ULL);
    const auto fail_report = progpu::profiler::verify_deterministic_replay(baseline, drifted, policy, true);
    CHECK(!fail_report.passed);
    CHECK(!fail_report.text_proof_attested);

    const std::string trace = progpu::profiler::export_chrome_trace_json(baseline);
    CHECK(trace.find("\"traceEvents\":[") != std::string::npos);
    CHECK(trace.find("ProGPU::MainRenderPass") != std::string::npos);
    CHECK(trace.find("\"name\":\"ProGPU Memory\"") != std::string::npos);
    CHECK(trace.find("\"ph\":\"C\"") != std::string::npos);
    return true;
}

bool test_hardening_and_edge_cases() {
    // 1. WebGPU 4096-query / 2048-pass cap.
    std::uint32_t b = 0U, e = 0U;
    CHECK(progpu::profiler::kPgfcMaxTimestampedPasses == 2048U);
    CHECK(progpu::profiler::try_allocate_timestamp_pair(2047U, 2048U, b, e));
    CHECK(b == 4094U && e == 4095U);
    CHECK(!progpu::profiler::try_allocate_timestamp_pair(2048U, 2048U, b, e));
    CHECK(!progpu::profiler::try_allocate_timestamp_pair(0U, 2049U, b, e));

    // 2. Disabled overdraw box flag skipped cleanly.
    const progpu::profiler::frame_overdraw_box boxes[2] = {
        {0U, 0U, 4U, 4U, 1U, 0U, 1U, 0U},
        {0U, 0U, 4U, 4U, 5U, 0U, progpu::profiler::kOverdrawBoxFlagDisabled, 0U},
    };
    std::vector<std::uint8_t> grid;
    CHECK(progpu::profiler::rasterize_overdraw_grid(4U, 4U, boxes, 2U, grid));
    CHECK(grid.size() == 16U);
    for (const std::uint8_t px : grid) {
        CHECK(px == 1U);
    }

    // 3. Overflow-free portable 128-bit utilization_bps for large byte counts.
    progpu::profiler::frame_memory_budget_policy huge_pol{};
    huge_pol.max_gpu_bytes = (1ULL << 55U);
    progpu::profiler::frame_memory_budget_record huge_rec{};
    CHECK(progpu::profiler::evaluate_memory_budget(
        huge_pol, (1ULL << 54U), 0ULL, 0ULL, (1ULL << 54U), 1U, 0U, 0ULL, {}, 1.0f, huge_rec));
    CHECK(huge_rec.utilization_bps == 5000U);

    progpu::profiler::frame_memory_budget_policy tiny_pol{};
    tiny_pol.max_gpu_bytes = 1ULL;
    progpu::profiler::frame_memory_budget_record sat_rec{};
    CHECK(progpu::profiler::evaluate_memory_budget(
        tiny_pol, (1ULL << 50U), 0ULL, 0ULL, (1ULL << 50U), 1U, 0U, 0ULL, {}, 1.0f, sat_rec));
    CHECK(sat_rec.utilization_bps == 0xFFFFFFFFU);

    // Helper to re-sign whole-archive checksum so structural checks are exercised directly.
    auto resign = [](std::vector<std::uint8_t>& buf) {
        const std::uint64_t csum = progpu::profiler::compute_fnv1a64(buf.data(), buf.size() - 8U);
        for (std::size_t i = 0; i < 8U; ++i) {
            buf[buf.size() - 8U + i] = static_cast<std::uint8_t>((csum >> (i * 8U)) & 0xFFU);
        }
    };

    // 4. Reject non-zero padding, invalid UTF-8 labels, and non-zero reserved words even with valid checksums.
    auto compact = progpu::profiler::build_canonical_cross_language_fixture(
        0x1111ULL, 0x2222ULL, 1500ULL, 4200ULL);
    compact.passes.resize(1U);
    compact.passes[0].label = "A";
    compact.command_stream = {0x50U, 0x47U, 0x53U};
    std::vector<std::uint8_t> encoded;
    CHECK(progpu::profiler::encode_pgfc(compact, encoded));
    progpu::profiler::frame_graph_capture decoded{};
    CHECK(progpu::profiler::decode_pgfc(encoded.data(), encoded.size(), decoded));

    auto bad_pad = encoded;
    bad_pad[208U + 3U] = 0xAAU;
    resign(bad_pad);
    CHECK(!progpu::profiler::decode_pgfc(bad_pad.data(), bad_pad.size(), decoded));

    auto bad_utf8 = encoded;
    bad_utf8[208U + 2U] = 0xFFU;
    resign(bad_utf8);
    CHECK(!progpu::profiler::decode_pgfc(bad_utf8.data(), bad_utf8.size(), decoded));

    auto bad_mem_res = encoded;
    bad_mem_res[204U] = 1U;
    resign(bad_mem_res);
    CHECK(!progpu::profiler::decode_pgfc(bad_mem_res.data(), bad_mem_res.size(), decoded));

    // 5. Fail-closed dropped framebuffer_hash = 0 and live payload tamper detection.
    const auto baseline = progpu::profiler::build_canonical_cross_language_fixture(
        0x1111222233334444ULL, 0x5555666677778888ULL, 1500ULL, 4200ULL);
    progpu::profiler::frame_memory_budget_policy policy{};
    policy.max_gpu_bytes = 16ULL * 1024ULL * 1024ULL;
    policy.max_staging_bytes = 4ULL * 1024ULL * 1024ULL;
    policy.suspend_target_bytes = 4ULL * 1024ULL * 1024ULL;
    policy.max_frame_gpu_duration_ns = 16000000ULL;
    policy.max_overdraw_depth = 6U;
    policy.max_mean_overdraw_milli = 4000U;

    auto dropped_fb = baseline;
    dropped_fb.trailer.framebuffer_hash = 0ULL;
    const auto fb_rep = progpu::profiler::verify_deterministic_replay(baseline, dropped_fb, policy, false);
    CHECK(!fb_rep.passed);
    CHECK(!fb_rep.framebuffer_matched);

    auto tampered_stream = baseline;
    tampered_stream.command_stream[0] ^= 0xFFU;
    const auto stream_rep = progpu::profiler::verify_deterministic_replay(baseline, tampered_stream, policy, true);
    CHECK(!stream_rep.passed);
    CHECK(!stream_rep.command_stream_matched);

    auto tampered_od = baseline;
    tampered_od.overdraw_grid[0] = static_cast<std::uint8_t>(tampered_od.overdraw_grid[0] + 1U);
    const auto od_rep = progpu::profiler::verify_deterministic_replay(baseline, tampered_od, policy, true);
    CHECK(!od_rep.passed);
    CHECK(!od_rep.overdraw_matched);

    // 6. RFC 8259 control character escaping (< 0x20) in Chrome Trace JSON.
    auto ctrl_cap = baseline;
    ctrl_cap.passes[0].label = std::string("Pass\"\x01\x1f\t\n\\End", 13U);
    const std::string ctrl_trace = progpu::profiler::export_chrome_trace_json(ctrl_cap);
    CHECK(ctrl_trace.find("\\u0001") != std::string::npos);
    CHECK(ctrl_trace.find("\\u001f") != std::string::npos);
    CHECK(ctrl_trace.find("\\t\\n\\\\End") != std::string::npos);
    for (const unsigned char ch : ctrl_trace) {
        CHECK(ch >= 0x20U);
    }
    return true;
}

std::uint64_t parse_u64_auto(const char* s) {
    if (s == nullptr) {
        return 0ULL;
    }
    if (s[0] == '0' && (s[1] == 'x' || s[1] == 'X')) {
        return std::strtoull(s + 2, nullptr, 16);
    }
    return std::strtoull(s, nullptr, 10);
}

bool read_file_bytes(const char* path, std::vector<std::uint8_t>& out) {
    std::ifstream in(path, std::ios::binary);
    if (!in) {
        return false;
    }
    out.assign(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
    return true;
}

} // namespace

int main(int argc, char** argv) {
    if (argc >= 3 && std::strcmp(argv[1], "--emit-canonical") == 0) {
        const char* out_path = argv[2];
        std::uint64_t text_digest = 0xAABBCCDDEEFF0011ULL;
        std::uint64_t geom_digest = 0x9988776655443322ULL;
        std::uint64_t gpu0_ns = 1500ULL;
        std::uint64_t gpu1_ns = 4200ULL;
        for (int i = 3; i + 1 < argc; i += 2) {
            if (std::strcmp(argv[i], "--text-digest") == 0) {
                text_digest = parse_u64_auto(argv[i + 1]);
            } else if (std::strcmp(argv[i], "--geom-digest") == 0) {
                geom_digest = parse_u64_auto(argv[i + 1]);
            } else if (std::strcmp(argv[i], "--gpu0-ns") == 0) {
                gpu0_ns = parse_u64_auto(argv[i + 1]);
            } else if (std::strcmp(argv[i], "--gpu1-ns") == 0) {
                gpu1_ns = parse_u64_auto(argv[i + 1]);
            }
        }
        const auto cap = progpu::profiler::build_canonical_cross_language_fixture(
            text_digest, geom_digest, gpu0_ns, gpu1_ns);
        std::vector<std::uint8_t> encoded;
        if (!progpu::profiler::encode_pgfc(cap, encoded)) {
            std::fprintf(stderr, "encode_pgfc failed\n");
            return 1;
        }
        std::ofstream out(out_path, std::ios::binary);
        if (!out) {
            std::fprintf(stderr, "unable to write %s\n", out_path);
            return 1;
        }
        out.write(
            reinterpret_cast<const char*>(encoded.data()),
            static_cast<std::streamsize>(encoded.size()));
        std::printf(
            "{\"bytes\":%zu,\"archiveChecksum\":\"0x%016llx\",\"passGraphHash\":\"0x%016llx\","
            "\"overdrawHash\":\"0x%016llx\",\"commandStreamHash\":\"0x%016llx\"}\n",
            encoded.size(),
            static_cast<unsigned long long>(cap.trailer.archive_checksum),
            static_cast<unsigned long long>(cap.trailer.pass_graph_hash),
            static_cast<unsigned long long>(cap.trailer.overdraw_hash),
            static_cast<unsigned long long>(cap.trailer.command_stream_hash));
        return 0;
    }

    if (argc >= 4 && std::strcmp(argv[1], "--verify") == 0) {
        std::vector<std::uint8_t> base_bytes;
        std::vector<std::uint8_t> replay_bytes;
        progpu::profiler::frame_graph_capture baseline{};
        progpu::profiler::frame_graph_capture replay{};
        if (!read_file_bytes(argv[2], base_bytes) ||
            !read_file_bytes(argv[3], replay_bytes) ||
            !progpu::profiler::decode_pgfc(base_bytes.data(), base_bytes.size(), baseline) ||
            !progpu::profiler::decode_pgfc(replay_bytes.data(), replay_bytes.size(), replay)) {
            std::fprintf(stderr, "failed to decode PGFC input(s)\n");
            return 1;
        }
        const bool require_formal =
            (argc >= 5 && std::strcmp(argv[4], "--require-formal") == 0);
        progpu::profiler::frame_memory_budget_policy policy{};
        policy.max_gpu_bytes = baseline.memory_budget.max_gpu_bytes;
        policy.max_staging_bytes = baseline.memory_budget.max_staging_bytes;
        policy.suspend_target_bytes = baseline.memory_budget.suspend_target_bytes;
        policy.max_frame_gpu_duration_ns = 16000000ULL;
        policy.max_overdraw_depth = 6U;
        policy.max_mean_overdraw_milli = 4000U;
        const auto report = progpu::profiler::verify_deterministic_replay(
            baseline, replay, policy, require_formal);
        std::printf("{\"passed\":%s,\"gateFlags\":%u,\"budgetViolations\":%u}\n",
                    report.passed ? "true" : "false",
                    report.gate_flags,
                    report.budget_violations);
        return report.passed ? 0 : 1;
    }

    // Default CTest unit test suite
    static_assert(sizeof(progpu_native_frame_capture_options) == 72U);
    static_assert(offsetof(progpu_native_frame_capture_options, max_gpu_bytes) == 24U);
    static_assert(offsetof(progpu_native_frame_capture_options, text_proof_digest) == 56U);
    static_assert(offsetof(progpu_native_frame_capture_options, geometry_proof_digest) == 64U);
    static_assert(sizeof(progpu_native_frame_capture_summary) == 136U);
    static_assert(offsetof(progpu_native_frame_capture_summary, total_gpu_duration_ns) == 48U);
    static_assert(offsetof(progpu_native_frame_capture_summary, command_stream_hash) == 80U);
    static_assert(offsetof(progpu_native_frame_capture_summary, archive_checksum) == 128U);
    if (!test_pgfc_roundtrip_and_tamper() ||
        !test_timestamps_and_memory_budget() ||
        !test_overdraw_and_replay_gate() ||
        !test_hardening_and_edge_cases()) {
        return 1;
    }
    std::printf("progpu_native_frame_profiler_tests: ALL PASSED\n");
    return 0;
}
