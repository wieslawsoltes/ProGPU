#include "progpu_native_spatial_index.h"

#include <array>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

namespace {

void require(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "FAILED: %s\n", message);
        std::abort();
    }
}

progpu_native_spatial_entity make_rect_entity(
    float min_x,
    float min_y,
    float max_x,
    float max_y,
    std::uint32_t entity_id,
    std::uint32_t owner_id,
    std::uint32_t z_order,
    std::uint32_t extra_flags = 0U) {
    progpu_native_spatial_entity e{};
    e.min_x = min_x;
    e.min_y = min_y;
    e.max_x = max_x;
    e.max_y = max_y;
    e.entity_id = entity_id;
    e.owner_id = owner_id;
    e.z_order = z_order;
    e.kind_flags = static_cast<std::uint32_t>(PROGPU_NATIVE_SPATIAL_ENTITY_RECT) | extra_flags;
    return e;
}

progpu_native_spatial_point_query_desc make_point_query(
    float x,
    float y,
    float tolerance = 0.0F,
    std::uint32_t filter_mask = 0U) {
    progpu_native_spatial_point_query_desc q{};
    q.struct_size = sizeof(q);
    q.x = x;
    q.y = y;
    q.pick_tolerance = tolerance;
    q.filter_mask = filter_mask;
    return q;
}

void test_abi_and_validation() {
    progpu_native_spatial_index* index = nullptr;
    progpu_native_spatial_index_create_desc bad_desc{};
    bad_desc.struct_size = 4U;
    require(progpu_native_spatial_index_create(&bad_desc, &index) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "bad struct_size must fail");
    require(index == nullptr, "failed create must leave out_index null");

    progpu_native_spatial_index_create_desc desc{};
    desc.struct_size = sizeof(desc);
    require(progpu_native_spatial_index_create(&desc, &index) == PROGPU_NATIVE_STATUS_SUCCESS,
            "valid create must succeed");
    require(index != nullptr, "created index must be non-null");

    // Verify WGSL entry points match GpuSpatialIndex.wgsl.
    require(progpu_native_spatial_index_get_wgsl_entry_point_count() == 8U, "expected 8 WGSL entry points");
    require(std::strcmp(progpu_native_spatial_index_get_wgsl_entry_point(0U), "cs_compute_morton") == 0,
            "entry 0 must be cs_compute_morton");
    require(progpu_native_spatial_index_get_wgsl_entry_point(99U) == nullptr,
            "out-of-range entry point must return null");

    // Singular TLAS transform must be rejected.
    progpu_native_spatial_group_tlas_desc singular{};
    singular.struct_size = sizeof(singular);
    singular.group_id = 1U;
    singular.world_transform = {0.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    require(progpu_native_spatial_index_upsert_group_tlas(index, &singular) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "singular TLAS transform must fail");

    progpu_native_spatial_index_destroy(index);
}

void test_100k_stress_and_z_order_and_hover_batch() {
    progpu_native_spatial_index* index = nullptr;
    require(progpu_native_spatial_index_create(nullptr, &index) == PROGPU_NATIVE_STATUS_SUCCESS, "create 100k");

    constexpr std::uint32_t kGridCols = 400U;
    constexpr std::uint32_t kGridRows = 250U; // 100,000 distributed entities
    constexpr std::uint32_t kStackedCount = 200U; // > 64 entities in a single cell!
    std::vector<progpu_native_spatial_entity> entities;
    entities.reserve(kGridCols * kGridRows + kStackedCount);

    for (std::uint32_t i = 0U; i < kStackedCount; ++i) {
        entities.push_back(make_rect_entity(
            10.0F, 10.0F, 20.0F, 20.0F,
            500000U + i, 99U, i));
    }
    for (std::uint32_t row = 0U; row < kGridRows; ++row) {
        for (std::uint32_t col = 0U; col < kGridCols; ++col) {
            const float x = 100.0F + static_cast<float>(col) * 12.0F;
            const float y = 100.0F + static_cast<float>(row) * 12.0F;
            const std::uint32_t id = row * kGridCols + col + 1U;
            entities.push_back(make_rect_entity(x, y, x + 8.0F, y + 8.0F, id, 1U, 10U));
        }
    }

    require(progpu_native_spatial_index_upload_entities(
                index, entities.data(), static_cast<std::uint32_t>(entities.size()),
                nullptr, 0U, nullptr, 0U) == PROGPU_NATIVE_STATUS_SUCCESS,
            "upload 100,200 entities");
    require(progpu_native_spatial_index_build_or_refit(
                index, PROGPU_NATIVE_SPATIAL_BUILD_FULL | PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID) == PROGPU_NATIVE_STATUS_SUCCESS,
            "build 100,200 entities");

    progpu_native_spatial_index_stats stats{};
    stats.struct_size = sizeof(stats);
    require(progpu_native_spatial_index_get_stats(index, &stats) == PROGPU_NATIVE_STATUS_SUCCESS, "get stats");
    require(stats.entity_count == kGridCols * kGridRows + kStackedCount, "entity_count mismatch");
    require(stats.bvh_node_count == 2U * stats.entity_count - 1U, "LBVH must have 2N-1 nodes");
    require(stats.grid_width > 0U && stats.grid_height > 0U, "tiled grid must be built");

    // Verify all 200 stacked entities in a single cell are retained (zero 64-item cap) and Z-ordered!
    std::vector<progpu_native_spatial_hit_result> stack_hits(kStackedCount);
    std::uint32_t written = 0U;
    std::uint32_t total = 0U;
    const auto stack_q = make_point_query(15.0F, 15.0F);
    require(progpu_native_spatial_index_query_point(
                index, &stack_q, stack_hits.data(), kStackedCount, &written, &total) == PROGPU_NATIVE_STATUS_SUCCESS,
            "query 200 stacked");
    require(total == kStackedCount && written == kStackedCount, "must return all 200 stacked hits");
    require(stack_hits[0U].entity_id == 500000U + kStackedCount - 1U, "topmost stacked z_order must be first");
    require(stack_hits[kStackedCount - 1U].entity_id == 500000U, "lowest stacked z_order must be last");

    // Batch hover query across 1,000 points in the 100k scene and verify timing & exact IDs.
    std::vector<progpu_native_spatial_point_query_desc> batch_queries;
    batch_queries.reserve(1000U);
    for (std::uint32_t i = 0U; i < 1000U; ++i) {
        const std::uint32_t col = (i * 37U) % kGridCols;
        const std::uint32_t row = (i * 19U) % kGridRows;
        const float x = 100.0F + static_cast<float>(col) * 12.0F + 4.0F;
        const float y = 100.0F + static_cast<float>(row) * 12.0F + 4.0F;
        batch_queries.push_back(make_point_query(x, y));
    }
    std::vector<progpu_native_spatial_hit_result> batch_results(batch_queries.size());
    const auto t0 = std::chrono::steady_clock::now();
    require(progpu_native_spatial_index_query_hover_batch(
                index, batch_queries.data(), static_cast<std::uint32_t>(batch_queries.size()),
                batch_results.data()) == PROGPU_NATIVE_STATUS_SUCCESS,
            "hover batch 1000");
    const auto t1 = std::chrono::steady_clock::now();
    const double batch_ms = std::chrono::duration<double, std::milli>(t1 - t0).count();
    require(batch_ms < 250.0, "1000 hover queries over 100k entities must be fast");

    for (std::uint32_t i = 0U; i < 1000U; ++i) {
        const std::uint32_t col = (i * 37U) % kGridCols;
        const std::uint32_t row = (i * 19U) % kGridRows;
        const std::uint32_t expected_id = row * kGridCols + col + 1U;
        require(batch_results[i].hit == 1U && batch_results[i].entity_id == expected_id,
                "hover batch exact entity match");
    }

    // Marquee selecting > 500 entities (proving zero 256 cap) + partial buffer capacity reporting total!
    progpu_native_spatial_marquee_query_desc mq{};
    mq.struct_size = sizeof(mq);
    mq.min_x = 99.0F;
    mq.min_y = 99.0F;
    mq.max_x = 100.0F + 25.0F * 12.0F; // covers cols 0..24 fully (col 25 starts at 400, max_x=400 touches edge!)
    mq.max_y = 100.0F + 25.0F * 12.0F; // covers rows 0..24 fully
    mq.mode = PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW;
    mq.shape = PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT;

    std::vector<progpu_native_spatial_hit_result> mq_results(1000U);
    require(progpu_native_spatial_index_query_marquee(
                index, &mq, mq_results.data(), static_cast<std::uint32_t>(mq_results.size()),
                &written, &total) == PROGPU_NATIVE_STATUS_SUCCESS,
            "marquee window > 256");
    require(total == 625U && written == 625U, "window marquee must return all 625 interior entities");

    // Partial capacity check: capacity=100 writes 100 and still reports total=625.
    require(progpu_native_spatial_index_query_marquee(
                index, &mq, mq_results.data(), 100U, &written, &total) == PROGPU_NATIVE_STATUS_SUCCESS,
            "marquee partial capacity");
    require(written == 100U && total == 625U, "partial capacity must report exact total_matches");

    // Crossing marquee touches col 25 and row 25 boundaries -> 26 * 26 = 676 entities!
    mq.mode = PROGPU_NATIVE_SPATIAL_MARQUEE_CROSSING;
    require(progpu_native_spatial_index_query_marquee(
                index, &mq, mq_results.data(), static_cast<std::uint32_t>(mq_results.size()),
                &written, &total) == PROGPU_NATIVE_STATUS_SUCCESS,
            "marquee crossing");
    require(total == 676U && written == 676U, "crossing marquee must include boundary-touching entities");

    progpu_native_spatial_index_destroy(index);
}

void test_cubic_bezier_wire_and_radius_snap() {
    progpu_native_spatial_index* index = nullptr;
    require(progpu_native_spatial_index_create(nullptr, &index) == PROGPU_NATIVE_STATUS_SUCCESS, "create bezier");

    progpu_native_spatial_entity wire{};
    wire.min_x = 0.0F;
    wire.min_y = 0.0F;
    wire.max_x = 100.0F;
    wire.max_y = 100.0F;
    wire.entity_id = 777U;
    wire.owner_id = 4U;
    wire.z_order = 20U;
    wire.kind_flags = static_cast<std::uint32_t>(PROGPU_NATIVE_SPATIAL_ENTITY_CUBIC_BEZIER) |
                      PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HAS_SEGMENTS |
                      (1U << PROGPU_NATIVE_SPATIAL_ENTITY_CATEGORY_SHIFT);

    progpu_native_spatial_entity_span span{};
    span.first_segment = 0U;
    span.segment_count = 1U;
    span.group_index = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
    span.stroke_half_width = 2.0F;

    progpu_native_spatial_segment seg{};
    seg.p0_x = 0.0F;   seg.p0_y = 0.0F;
    seg.p1_x = 40.0F;  seg.p1_y = 100.0F;
    seg.p2_x = 60.0F;  seg.p2_y = 100.0F;
    seg.p3_x = 100.0F; seg.p3_y = 0.0F;
    seg.segment_kind = PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER;
    seg.entity_index = 0U;
    seg.half_width = 2.0F;

    require(progpu_native_spatial_index_upload_entities(index, &wire, 1U, &span, 1U, &seg, 1U) == PROGPU_NATIVE_STATUS_SUCCESS,
            "upload bezier");
    require(progpu_native_spatial_index_build_or_refit(index, PROGPU_NATIVE_SPATIAL_BUILD_FULL) == PROGPU_NATIVE_STATUS_SUCCESS,
            "build bezier");

    // Hit apex (50, 75) with tolerance 1.0.
    progpu_native_spatial_hit_result hit{};
    std::uint32_t written = 0U;
    const auto q_hit = make_point_query(50.0F, 75.0F, 1.0F);
    require(progpu_native_spatial_index_query_point(index, &q_hit, &hit, 1U, &written, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS,
            "query bezier apex");
    require(written == 1U && hit.hit == 1U && hit.entity_id == 777U && hit.distance < 0.05F,
            "bezier apex hit exact");

    // Miss inside convex hull away from curve at (50, 20).
    const auto q_miss = make_point_query(50.0F, 20.0F, 1.0F);
    require(progpu_native_spatial_index_query_point(index, &q_miss, &hit, 1U, &written, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS,
            "query bezier miss");
    require(written == 0U && hit.hit == 0U, "bezier interior hollow must miss");

    // Filter mask check: mismatching category must miss, matching category must hit.
    const auto q_wrong_cat = make_point_query(50.0F, 75.0F, 1.0F, 1U << 9U);
    require(progpu_native_spatial_index_query_point(index, &q_wrong_cat, &hit, 1U, &written, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS,
            "query wrong category");
    require(written == 0U, "wrong category filter must reject");

    // Marquee Crossing on apex vs empty hollow, and Window tightly around exact cubic bounds (y <= 76).
    progpu_native_spatial_marquee_query_desc mq{};
    mq.struct_size = sizeof(mq);
    mq.min_x = 45.0F; mq.min_y = 70.0F; mq.max_x = 55.0F; mq.max_y = 80.0F;
    mq.mode = PROGPU_NATIVE_SPATIAL_MARQUEE_CROSSING;
    mq.shape = PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT;
    std::uint32_t total = 0U;
    require(progpu_native_spatial_index_query_marquee(index, &mq, &hit, 1U, &written, &total) == PROGPU_NATIVE_STATUS_SUCCESS,
            "bezier crossing hit");
    require(total == 1U && hit.entity_id == 777U, "bezier crossing at apex must hit");

    mq.min_x = 40.0F; mq.min_y = 10.0F; mq.max_x = 60.0F; mq.max_y = 30.0F;
    require(progpu_native_spatial_index_query_marquee(index, &mq, &hit, 1U, &written, &total) == PROGPU_NATIVE_STATUS_SUCCESS,
            "bezier crossing miss");
    require(total == 0U, "bezier crossing in hollow must miss");

    mq.min_x = -1.0F; mq.min_y = -1.0F; mq.max_x = 101.0F; mq.max_y = 76.0F;
    mq.mode = PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW;
    require(progpu_native_spatial_index_query_marquee(index, &mq, &hit, 1U, &written, &total) == PROGPU_NATIVE_STATUS_SUCCESS,
            "bezier exact window");
    require(total == 1U, "bezier tight window must match exact curve bounds");

    // Radius snap from (50, 85) with radius 15 -> snaps to (50, 75), distance ~10.
    progpu_native_spatial_radius_query_desc rq{};
    rq.struct_size = sizeof(rq);
    rq.x = 50.0F;
    rq.y = 85.0F;
    rq.radius = 15.0F;
    require(progpu_native_spatial_index_query_radius(index, &rq, &hit) == PROGPU_NATIVE_STATUS_SUCCESS,
            "bezier radius snap");
    require(hit.hit == 1U && hit.entity_id == 777U && std::abs(hit.distance - 10.0F) < 0.1F,
            "bezier snap distance must be ~10");

    progpu_native_spatial_index_destroy(index);
}

void test_camera_invariance_and_tlas_group_refit() {
    progpu_native_spatial_index* index = nullptr;
    require(progpu_native_spatial_index_create(nullptr, &index) == PROGPU_NATIVE_STATUS_SUCCESS, "create tlas");

    std::array<progpu_native_spatial_entity, 2U> entities{{
        make_rect_entity(0.0F, 0.0F, 10.0F, 10.0F, 1U, 1U, 1U),
        make_rect_entity(0.0F, 0.0F, 20.0F, 20.0F, 200U, 5U, 10U, PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_GROUP_LOCAL)
    }};
    std::array<progpu_native_spatial_entity_span, 2U> spans{};
    spans[0U].group_index = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
    spans[1U].group_index = 0U;

    require(progpu_native_spatial_index_upload_entities(index, entities.data(), 2U, spans.data(), 2U, nullptr, 0U) == PROGPU_NATIVE_STATUS_SUCCESS,
            "upload tlas entities");

    progpu_native_spatial_group_tlas_desc grp{};
    grp.struct_size = sizeof(grp);
    grp.group_id = 42U;
    grp.owner_id = 5U;
    grp.z_order = 10U;
    grp.flags = PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE;
    grp.first_entity = 1U;
    grp.entity_count = 1U;
    grp.world_transform = {1.0F, 0.0F, 0.0F, 1.0F, 100.0F, 50.0F};
    require(progpu_native_spatial_index_upsert_group_tlas(index, &grp) == PROGPU_NATIVE_STATUS_SUCCESS,
            "upsert group tlas initial");
    require(progpu_native_spatial_index_build_or_refit(index, PROGPU_NATIVE_SPATIAL_BUILD_FULL) == PROGPU_NATIVE_STATUS_SUCCESS,
            "build tlas");

    progpu_native_spatial_index_stats stats_before{};
    stats_before.struct_size = sizeof(stats_before);
    require(progpu_native_spatial_index_get_stats(index, &stats_before) == PROGPU_NATIVE_STATUS_SUCCESS, "stats before");

    // Camera pan/zoom invariance: camera = scale(2, 2) + translate(30, -10); inv_camera = scale(0.5, 0.5) + translate(-15, 5).
    progpu_native_spatial_point_query_desc cq = make_point_query(110.0F * 2.0F + 30.0F, 60.0F * 2.0F - 10.0F);
    cq.use_inv_camera = 1U;
    cq.inv_camera = {0.5F, 0.0F, 0.0F, 0.5F, -15.0F, 5.0F};
    progpu_native_spatial_hit_result hit{};
    std::uint32_t written = 0U;
    require(progpu_native_spatial_index_query_point(index, &cq, &hit, 1U, &written, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS,
            "camera query");
    require(written == 1U && hit.entity_id == 200U, "camera inverse must resolve group entity");

    // Refit TLAS group to (500, 300) scaled 2x WITHOUT rebuilding BLAS!
    grp.world_transform = {2.0F, 0.0F, 0.0F, 2.0F, 500.0F, 300.0F};
    require(progpu_native_spatial_index_upsert_group_tlas(index, &grp) == PROGPU_NATIVE_STATUS_SUCCESS,
            "refit group tlas");

    progpu_native_spatial_index_stats stats_after{};
    stats_after.struct_size = sizeof(stats_after);
    require(progpu_native_spatial_index_get_stats(index, &stats_after) == PROGPU_NATIVE_STATUS_SUCCESS, "stats after");
    require(stats_after.blas_generation == stats_before.blas_generation, "TLAS refit must NOT rebuild BLAS");
    require(stats_after.tlas_generation == stats_before.tlas_generation + 1U, "TLAS generation must increment");

    // Old location misses; new transformed extent [500..540, 300..340] hits!
    const auto old_q = make_point_query(110.0F, 60.0F);
    require(progpu_native_spatial_index_query_point(index, &old_q, &hit, 1U, &written, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS,
            "old location query");
    require(written == 0U, "old group location must miss");

    const auto new_q = make_point_query(535.0F, 335.0F);
    require(progpu_native_spatial_index_query_point(index, &new_q, &hit, 1U, &written, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS,
            "new location query");
    require(written == 1U && hit.entity_id == 200U, "new scaled TLAS group location must hit");

    // Incremental REFIT_ONLY preserves topology and increments blas_generation.
    require(progpu_native_spatial_index_build_or_refit(
                index, PROGPU_NATIVE_SPATIAL_BUILD_REFIT_ONLY | PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID) == PROGPU_NATIVE_STATUS_SUCCESS,
            "incremental refit");
    progpu_native_spatial_index_stats stats_refit{};
    stats_refit.struct_size = sizeof(stats_refit);
    require(progpu_native_spatial_index_get_stats(index, &stats_refit) == PROGPU_NATIVE_STATUS_SUCCESS, "stats refit");
    require(stats_refit.blas_generation == stats_before.blas_generation + 1U, "refit must advance blas_generation");

    progpu_native_spatial_index_destroy(index);
}

} // namespace

int main() {
    test_abi_and_validation();
    test_100k_stress_and_z_order_and_hover_batch();
    test_cubic_bezier_wire_and_radius_snap();
    test_camera_invariance_and_tlas_group_refit();
    std::printf("progpu_native_spatial_index_tests: ALL PASSED\n");
    return 0;
}
