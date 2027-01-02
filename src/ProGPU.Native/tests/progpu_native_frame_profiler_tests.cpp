#include "progpu_native.h"
#include "progpu_native_frame_profiler.hpp"

#include <cmath>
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
    static_assert(sizeof(progpu_native_frame_capture_summary) == 136U);
    if (!test_pgfc_roundtrip_and_tamper() ||
        !test_timestamps_and_memory_budget() ||
        !test_overdraw_and_replay_gate()) {
        return 1;
    }
    std::printf("progpu_native_frame_profiler_tests: ALL PASSED\n");
    return 0;
}
