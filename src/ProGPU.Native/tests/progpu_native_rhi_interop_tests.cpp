#include "progpu_native_dx12.h"
#include "progpu_native_rhi_interop.h"
#include "progpu_native_rhi.hpp"

#include <atomic>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

namespace {

void require(bool condition) {
    if (!condition) {
        std::abort();
    }
}

std::vector<std::byte> make_minimal_pgs1_stream(std::uint64_t scene_id, std::uint64_t generation, std::uint32_t command_count) {
    const std::uint32_t header_size = static_cast<std::uint32_t>(sizeof(progpu_native_scene_header));
    const std::uint32_t cmd_stride = static_cast<std::uint32_t>(sizeof(progpu_native_scene_command));
    const std::uint32_t cmd_offset = header_size;
    const std::uint32_t res_offset = cmd_offset + command_count * cmd_stride;
    const std::uint32_t arena_offset = res_offset;
    const std::uint32_t arena_size = 64U;
    const std::uint32_t total_size = arena_offset + arena_size;

    std::vector<std::byte> bytes(total_size, std::byte{0});
    progpu_native_scene_header hdr{};
    hdr.struct_size = header_size;
    hdr.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    hdr.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    hdr.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    hdr.total_size = total_size;
    hdr.scene_id = scene_id;
    hdr.generation = generation;
    hdr.command_offset = cmd_offset;
    hdr.command_count = command_count;
    hdr.command_stride = cmd_stride;
    hdr.resource_offset = res_offset;
    hdr.resource_count = 0U;
    hdr.resource_stride = static_cast<std::uint32_t>(sizeof(progpu_native_scene_resource));
    hdr.arena_offset = arena_offset;
    hdr.arena_size = arena_size;
    std::memcpy(bytes.data(), &hdr, sizeof(hdr));

    for (std::uint32_t i = 0U; i < command_count; ++i) {
        progpu_native_scene_command cmd{};
        cmd.struct_size = cmd_stride;
        cmd.kind = 1U;
        cmd.command_id = i + 1U;
        cmd.bounds_x = static_cast<float>(i * 10U);
        cmd.bounds_y = 0.0F;
        cmd.bounds_width = 120.0F;
        cmd.bounds_height = 40.0F;
        std::memcpy(bytes.data() + cmd_offset + static_cast<std::size_t>(i) * cmd_stride, &cmd, sizeof(cmd));
    }
    return bytes;
}

struct profiler_log final {
    std::vector<std::string> events;
    std::uint32_t begin_count = 0U;
    std::uint32_t end_count = 0U;
    std::uint32_t marker_count = 0U;
};

void on_begin_event(void* user_data, uint32_t, const char* label) {
    auto* log = static_cast<profiler_log*>(user_data);
    ++log->begin_count;
    log->events.emplace_back(std::string("BEGIN:") + (label != nullptr ? label : ""));
}

void on_end_event(void* user_data) {
    auto* log = static_cast<profiler_log*>(user_data);
    ++log->end_count;
    log->events.emplace_back("END");
}

void on_set_marker(void* user_data, uint32_t, const char* label) {
    auto* log = static_cast<profiler_log*>(user_data);
    ++log->marker_count;
    log->events.emplace_back(std::string("MARKER:") + (label != nullptr ? label : ""));
}

struct mock_partner_state final {
    std::uint64_t barrier_calls = 0U;
    std::uint64_t pass_begins = 0U;
    std::uint64_t pass_ends = 0U;
    std::uint64_t draw_packets = 0U;
    std::uint64_t marker_begins = 0U;
    std::uint64_t marker_ends = 0U;
    std::uint64_t suspend_trims = 0U;
};

progpu_native_status mock_query_info(void*, progpu_rhi_custom_backend_info* info) {
    info->spi_version = PROGPU_RHI_CUSTOM_SPI_VERSION;
    info->supports_hdr10 = 1U;
    info->supports_scrgb = 1U;
    info->supports_inline_command_buffer = 1U;
    info->max_frames_in_flight = 3U;
    constexpr char kName[] = "MockConsolePartnerRHI";
    std::memcpy(info->backend_name, kName, sizeof(kName));
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status mock_transition_barriers(
    void* ud, uintptr_t, const progpu_rhi_custom_barrier*, size_t count) {
    auto* st = static_cast<mock_partner_state*>(ud);
    st->barrier_calls += count;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status mock_begin_pass(void* ud, const progpu_rhi_custom_pass_desc*) {
    auto* st = static_cast<mock_partner_state*>(ud);
    ++st->pass_begins;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status mock_draw_packet(void* ud, uintptr_t, const progpu_rhi_custom_draw_packet*) {
    auto* st = static_cast<mock_partner_state*>(ud);
    ++st->draw_packets;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status mock_end_pass(void* ud, uintptr_t) {
    auto* st = static_cast<mock_partner_state*>(ud);
    ++st->pass_ends;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

void mock_begin_marker(void* ud, uintptr_t, const char*) {
    auto* st = static_cast<mock_partner_state*>(ud);
    ++st->marker_begins;
}

void mock_end_marker(void* ud, uintptr_t) {
    auto* st = static_cast<mock_partner_state*>(ud);
    ++st->marker_ends;
}

progpu_native_status mock_trim_suspend(void* ud, uint64_t* freed_bytes) {
    auto* st = static_cast<mock_partner_state*>(ud);
    ++st->suspend_trims;
    if (freed_bytes != nullptr) {
        *freed_bytes = 65536U;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

void test_upload_ring_zero_alloc_steady_state() {
    progpu::rhi::upload_ring_arena ring;
    require(ring.configure(3U, 65536U));
    require(ring.total_capacity_bytes() == 3U * 65536U);
    const std::uint64_t initial_allocs = ring.heap_allocs_total();
    for (std::uint64_t f = 0U; f < 120U; ++f) {
        ring.begin_frame(f);
        require(ring.active_slot() == static_cast<std::uint32_t>(f % 3U));
        auto a1 = ring.allocate(512U, 256U);
        auto a2 = ring.allocate(1024U, 256U);
        require(a1.valid && a2.valid);
        require((a1.offset % 256U) == 0U && (a2.offset % 256U) == 0U);
        require(a2.offset >= a1.offset + a1.size);
        require(ring.heap_allocs_last_frame() == 0U);
    }
    require(ring.heap_allocs_total() == initial_allocs);
    require(ring.steady_state_frames() == 120U);
    require(ring.trim_keep_slots() >= 3U * 65536U);
}

void test_dx12_external_and_xbox_gdkx() {
    require(progpu_native_dx12_get_adapter_abi_version() == PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION);

    // Reject missing device/queue in external mode.
    progpu_native_dx12_engine_options bad_opts{};
    bad_opts.struct_size = sizeof(bad_opts);
    bad_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    bad_opts.adapter_abi_version = PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION;
    bad_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    progpu_native_dx12_engine* eng = nullptr;
    require(progpu_native_dx12_engine_create_external(&bad_opts, &eng) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(eng == nullptr);

    // Valid external DX12 command-list engine with Enhanced Barriers + Xbox GDKX PresentX feature flag.
    progpu_native_dx12_engine_options opts = bad_opts;
    opts.d3d12_device = 0x1000U;
    opts.d3d12_command_queue = 0x2000U;
    opts.descriptor_heap = 0x3000U;
    opts.descriptor_heap_offset = 64U;
    opts.descriptor_heap_count = 1536U;
    opts.frames_in_flight = 3U;
    opts.upload_ring_bytes_per_frame = 256U * 1024U;
    opts.feature_flags = PROGPU_NATIVE_DX12_FEATURE_AGILITY_SDK |
        PROGPU_NATIVE_DX12_FEATURE_ENHANCED_BARRIERS |
        PROGPU_NATIVE_DX12_FEATURE_EXTERNAL_DESCRIPTOR_HEAP;
    require(progpu_native_dx12_engine_create_external(&opts, &eng) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(eng != nullptr);

    profiler_log plog{};
    progpu_native_profiler_hooks hooks{};
    hooks.struct_size = sizeof(hooks);
    hooks.backend = PROGPU_NATIVE_PROFILER_PIX;
    hooks.user_data = &plog;
    hooks.begin_event = on_begin_event;
    hooks.end_event = on_end_event;
    hooks.set_marker = on_set_marker;
    require(progpu_native_dx12_set_profiler_hooks(eng, &hooks) == PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_native_dx12_external_resource ext{};
    ext.struct_size = sizeof(ext);
    ext.role = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY;
    ext.resource_id = 42U;
    ext.generation = 1U;
    ext.d3d12_resource = 0x5000U;
    ext.srv_cpu_descriptor = 0x6000U;
    ext.width = 1920U;
    ext.height = 1080U;
    ext.current_state = PROGPU_NATIVE_DX12_STATE_COMMON;
    require(progpu_native_dx12_bind_external_resource(eng, &ext) == PROGPU_NATIVE_STATUS_SUCCESS);

    const auto stream = make_minimal_pgs1_stream(7U, 1U, 4U);
    progpu_native_dx12_command_list_params params{};
    params.struct_size = sizeof(params);
    params.command_list = 0x7000U;
    params.rtv_cpu_descriptor = 0x8000U;
    params.target_resource = 0x9000U;
    params.initial_resource_state = PROGPU_NATIVE_DX12_STATE_PRESENT;
    params.final_resource_state = PROGPU_NATIVE_DX12_STATE_PRESENT;
    params.viewport_width = 3840U;
    params.viewport_height = 2160U;
    params.dpi_scale = 2.0F;
    params.preserve_target = 1U;
    params.frame_index = 1U;

    progpu_native_scene_frame_metrics metrics{};
    metrics.struct_size = sizeof(metrics);
    require(progpu_native_dx12_render_into_command_list(eng, &params, stream.data(), stream.size(), &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(metrics.submission_count == 0U); // Zero extra ExecuteCommandLists in injected mode!
    require(metrics.draw_call_count == 4U);
    require(plog.begin_count == 2U && plog.end_count == 2U);

    progpu_native_dx12_rhi_diagnostics diag{};
    diag.struct_size = sizeof(diag);
    require(progpu_native_dx12_get_rhi_diagnostics(eng, &diag) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(diag.is_external_device == 1U);
    require(diag.enhanced_barriers_active == 1U);
    require(diag.execute_command_lists_count == 0U);
    require(diag.recorded_barrier_count >= 3U); // target PRESENT->RT, ext COMMON->SRV, target RT->PRESENT
    require(diag.bound_external_resources == 1U);
    require(diag.descriptor_watermark == 4U);

    // Suspend trim must complete well under 50 ms.
    const auto t0 = std::chrono::steady_clock::now();
    std::uint64_t freed = 0U;
    require(progpu_native_dx12_trim_for_suspend(eng, &freed) == PROGPU_NATIVE_STATUS_SUCCESS);
    const auto elapsed_ms = std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::steady_clock::now() - t0).count();
    require(freed >= 3U * 256U * 1024U);
    require(elapsed_ms < 50);

    progpu_native_dx12_engine_destroy(eng);

    // Standalone Xbox GDKX PresentX pacing test.
    progpu_native_dx12_engine_options xbox_opts = bad_opts;
    xbox_opts.feature_flags = PROGPU_NATIVE_DX12_FEATURE_XBOX_GDKX_PRESENTX | PROGPU_NATIVE_DX12_FEATURE_UNIFIED_MEMORY;
    xbox_opts.frames_in_flight = 3U;
    xbox_opts.upload_ring_bytes_per_frame = 128U * 1024U;
    progpu_native_dx12_swapchain_options sc{};
    sc.struct_size = sizeof(sc);
    sc.width = 3840U;
    sc.height = 2160U;
    sc.buffer_count = 3U;
    sc.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    sc.allow_tearing = 1U;
    sc.refresh_rate_hz = 120U;
    sc.enable_presentx = 1U;
    sc.frame_pipeline_token = 99U;

    progpu_native_dx12_engine* xbox_eng = nullptr;
    require(progpu_native_dx12_engine_create(&xbox_opts, &sc, &xbox_eng) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(progpu_native_dx12_render_into_command_list(xbox_eng, &params, stream.data(), stream.size(), &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(metrics.submission_count == 1U);
    require(progpu_native_dx12_get_rhi_diagnostics(xbox_eng, &diag) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(diag.is_xbox_gdkx == 1U);
    require(diag.presentx_tokens_submitted == 1U);
    progpu_native_dx12_engine_destroy(xbox_eng);
}

void test_vulkan_metal_and_custom_partner_spi() {
    require(progpu_native_rhi_interop_get_abi_version() == PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION);
    const auto stream = make_minimal_pgs1_stream(11U, 1U, 3U);

    // Vulkan external command-buffer injection (E1.5)
    progpu_native_vk_external_options vk_opts{};
    vk_opts.struct_size = sizeof(vk_opts);
    vk_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    vk_opts.interop_abi_version = PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION;
    vk_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    vk_opts.vk_device = 0xAA01U;
    vk_opts.vk_queue = 0xAA02U;
    vk_opts.frames_in_flight = 3U;
    vk_opts.upload_ring_bytes_per_frame = 128U * 1024U;
    progpu_native_vk_engine* vk_eng = nullptr;
    require(progpu_native_vk_engine_create_external(&vk_opts, &vk_eng) == PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_native_vk_external_image vk_img{};
    vk_img.struct_size = sizeof(vk_img);
    vk_img.resource_id = 100U;
    vk_img.vk_image = 0xBB01U;
    vk_img.vk_image_view = 0xBB02U;
    vk_img.width = 1280U;
    vk_img.height = 800U;
    require(progpu_native_vk_bind_external_image(vk_eng, &vk_img) == PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_native_vk_command_buffer_params vk_params{};
    vk_params.struct_size = sizeof(vk_params);
    vk_params.vk_command_buffer = 0xCC01U;
    vk_params.vk_image = 0xCC02U;
    vk_params.vk_image_view = 0xCC03U;
    vk_params.initial_layout = PROGPU_NATIVE_VK_LAYOUT_UNDEFINED;
    vk_params.final_layout = PROGPU_NATIVE_VK_LAYOUT_PRESENT_SRC_KHR;
    vk_params.viewport_width = 1280U;
    vk_params.viewport_height = 800U;
    vk_params.dpi_scale = 1.0F;
    vk_params.frame_index = 2U;
    progpu_native_scene_frame_metrics metrics{};
    metrics.struct_size = sizeof(metrics);
    require(progpu_native_vk_render_into_command_buffer(vk_eng, &vk_params, stream.data(), stream.size(), &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(metrics.submission_count == 0U && metrics.draw_call_count == 3U);

    progpu_native_rhi_interop_stats stats{};
    stats.struct_size = sizeof(stats);
    require(progpu_native_vk_get_stats(vk_eng, &stats) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(stats.backend_abi == PROGPU_NATIVE_BACKEND_ABI_VULKAN_2026_12);
    require(stats.extra_queue_submissions == 0U && stats.recorded_barriers == 2U && stats.bound_external_images == 1U);
    progpu_native_vk_engine_destroy(vk_eng);

    // Metal external command-buffer injection (E1.5)
    progpu_native_mtl_external_options mtl_opts{};
    mtl_opts.struct_size = sizeof(mtl_opts);
    mtl_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    mtl_opts.interop_abi_version = PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION;
    mtl_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    mtl_opts.mtl_device = 0xDD01U;
    mtl_opts.mtl_command_queue = 0xDD02U;
    mtl_opts.frames_in_flight = 3U;
    mtl_opts.upload_ring_bytes_per_frame = 128U * 1024U;
    progpu_native_mtl_engine* mtl_eng = nullptr;
    require(progpu_native_mtl_engine_create_external(&mtl_opts, &mtl_eng) == PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_native_mtl_command_buffer_params mtl_params{};
    mtl_params.struct_size = sizeof(mtl_params);
    mtl_params.mtl_command_buffer = 0xEE01U;
    mtl_params.mtl_texture = 0xEE02U;
    mtl_params.load_action = PROGPU_NATIVE_MTL_LOAD_LOAD;
    mtl_params.viewport_width = 2560U;
    mtl_params.viewport_height = 1440U;
    mtl_params.dpi_scale = 2.0F;
    mtl_params.frame_index = 4U;
    require(progpu_native_mtl_render_into_command_buffer(mtl_eng, &mtl_params, stream.data(), stream.size(), &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(metrics.submission_count == 0U && metrics.draw_call_count == 3U);
    require(progpu_native_mtl_get_stats(mtl_eng, &stats) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(stats.backend_abi == PROGPU_NATIVE_BACKEND_ABI_METAL_2026_12 && stats.extra_queue_submissions == 0U);
    progpu_native_mtl_engine_destroy(mtl_eng);

    // Closed-console Partner Custom RHI SPI conformance test (E9.3)
    mock_partner_state partner{};
    progpu_rhi_custom_vtable vtable{};
    vtable.struct_size = sizeof(vtable);
    vtable.spi_version = PROGPU_RHI_CUSTOM_SPI_VERSION;
    vtable.user_data = &partner;
    vtable.query_info = mock_query_info;
    vtable.transition_barriers = mock_transition_barriers;
    vtable.begin_render_pass = mock_begin_pass;
    vtable.draw_packet = mock_draw_packet;
    vtable.end_render_pass = mock_end_pass;
    vtable.begin_marker = mock_begin_marker;
    vtable.end_marker = mock_end_marker;
    vtable.trim_for_suspend = mock_trim_suspend;

    progpu_native_custom_rhi_engine* custom_eng = nullptr;
    require(progpu_native_custom_rhi_engine_create(
        &vtable, PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM, 128U * 1024U, &custom_eng) ==
        PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_rhi_custom_pass_desc pass{};
    pass.struct_size = sizeof(pass);
    pass.width = 1920U;
    pass.height = 1080U;
    pass.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
    pass.preserve_target = 1U;
    pass.dpi_scale = 1.0F;
    pass.command_buffer_handle = 0xF001U;
    pass.target_handle = 0xF002U;
    pass.frame_index = 1U;
    require(progpu_native_custom_rhi_render(custom_eng, &pass, stream.data(), stream.size(), &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(partner.barrier_calls == 1U && partner.pass_begins == 1U && partner.pass_ends == 1U);
    require(partner.draw_packets == 3U && partner.marker_begins == 1U && partner.marker_ends == 1U);

    std::uint64_t freed = 0U;
    require(progpu_native_custom_rhi_trim_for_suspend(custom_eng, &freed) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(partner.suspend_trims == 1U && freed >= 65536U);
    require(progpu_native_custom_rhi_get_stats(custom_eng, &stats) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(stats.backend_abi == PROGPU_NATIVE_BACKEND_ABI_CUSTOM_SPI_2026_12 && stats.recorded_frames == 1U);
    progpu_native_custom_rhi_engine_destroy(custom_eng);
}

void test_dx12_cooked_pack_sodb_and_pipeline_library() {
    progpu_native_dx12_engine_options opts{};
    opts.struct_size = sizeof(opts);
    opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    opts.adapter_abi_version = PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION;
    opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    opts.frames_in_flight = 3U;
    opts.upload_ring_bytes_per_frame = 128U * 1024U;
    opts.feature_flags = PROGPU_NATIVE_DX12_FEATURE_AGILITY_SDK | PROGPU_NATIVE_DX12_FEATURE_ENHANCED_BARRIERS;

    progpu_native_dx12_engine* eng = nullptr;
    require(progpu_native_dx12_engine_create(&opts, nullptr, &eng) == PROGPU_NATIVE_STATUS_SUCCESS);

    // Build a valid SCPK cooked shader pack header + payload.
    struct pack_hdr {
        std::uint32_t magic;
        std::uint32_t version;
        std::uint32_t count;
        std::uint32_t format;
        std::uint64_t payload_hash;
    };
    std::vector<std::byte> pack(sizeof(pack_hdr) + 16U, std::byte{0x5A});
    pack_hdr hdr{
        PROGPU_NATIVE_COOKED_PACK_MAGIC,
        PROGPU_NATIVE_ASD_SCHEMA_VERSION,
        136U,
        PROGPU_NATIVE_COOKED_FORMAT_DXIL_SM66,
        0x1122334455667788ULL,
    };
    std::memcpy(pack.data(), &hdr, sizeof(hdr));
    std::uint32_t loaded_shaders = 0U;
    require(progpu_native_dx12_load_cooked_shader_pack(eng, pack.data(), pack.size(), &loaded_shaders) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(loaded_shaders == 136U);

    // Enumerate deterministic 32-family closed PSO matrix.
    std::size_t total_count = 0U;
    require(progpu_native_dx12_enumerate_closed_pso_set(
        eng, PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM, nullptr, 0U, &total_count) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(total_count == PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT);

    std::vector<progpu_native_sodb_entry> entries(total_count);
    require(progpu_native_dx12_enumerate_closed_pso_set(
        eng, PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM, entries.data(), entries.size(), &total_count) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    for (const auto& e : entries) {
        require(e.aco_vgpr_estimate <= 32U);
        require(e.vs_dxil_hash != 0U && e.ps_dxil_hash != 0U);
        require((e.aco_flags & PROGPU_NATIVE_ACO_FP16_MATH) != 0U);
    }

    // Export ASD SODB binary archive + summary.
    std::size_t sodb_bytes = 0U;
    progpu_native_sodb_summary summary{};
    summary.struct_size = sizeof(summary);
    require(progpu_native_dx12_export_sodb(
        eng, PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM, nullptr, 0U, &sodb_bytes, &summary) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(sodb_bytes > 24U && summary.entry_count == PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT &&
        summary.closed_set_complete == 1U);
    std::vector<std::byte> sodb(sodb_bytes);
    require(progpu_native_dx12_export_sodb(
        eng, PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM, sodb.data(), sodb.size(), &sodb_bytes, &summary) ==
        PROGPU_NATIVE_STATUS_SUCCESS);

    // Export + import ID3D12PipelineLibrary1 cache (and reject corrupted bytes).
    std::size_t plib_bytes = 0U;
    require(progpu_native_dx12_export_pipeline_library(eng, nullptr, 0U, &plib_bytes) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    std::vector<std::byte> plib(plib_bytes);
    require(progpu_native_dx12_export_pipeline_library(eng, plib.data(), plib.size(), &plib_bytes) ==
        PROGPU_NATIVE_STATUS_SUCCESS);

    std::uint32_t imported = 0U;
    require(progpu_native_dx12_import_pipeline_library(eng, plib.data(), plib.size(), &imported) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(imported == PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT);

    // Corrupted byte must fail closed.
    plib[25] ^= std::byte{0xFF};
    require(progpu_native_dx12_import_pipeline_library(eng, plib.data(), plib.size(), &imported) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    progpu_native_asd_stats asd_stats{};
    asd_stats.struct_size = sizeof(asd_stats);
    require(progpu_native_dx12_get_asd_stats(eng, &asd_stats) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(asd_stats.cooked_pack_loaded == 1U && asd_stats.pipeline_library_loaded == 1U);
    require(asd_stats.zero_runtime_wgsl_translation == 1U && asd_stats.cold_pso_stalls == 0U);
    require(asd_stats.cooked_shader_count == 136U && asd_stats.cached_pso_count == PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT);

    progpu_native_dx12_engine_destroy(eng);
}

void test_hdr_fsr_and_color_vision_accessibility() {
    require(progpu::rhi::is_valid_rhi_texture_format(PROGPU_NATIVE_TEXTURE_FORMAT_RGBA16_FLOAT));
    require(progpu::rhi::is_valid_rhi_texture_format(PROGPU_NATIVE_TEXTURE_FORMAT_RGB10A2_UNORM));
    require(!progpu::rhi::is_valid_rhi_texture_format(7U));

    // Create HDR10 PQ BT.2020 (RGB10A2_UNORM) DX12 engine.
    progpu_native_dx12_engine_options opts{};
    opts.struct_size = sizeof(opts);
    opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    opts.adapter_abi_version = PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION;
    opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGB10A2_UNORM;
    opts.frames_in_flight = 3U;
    opts.upload_ring_bytes_per_frame = 128U * 1024U;
    opts.feature_flags = PROGPU_NATIVE_DX12_FEATURE_AGILITY_SDK | PROGPU_NATIVE_DX12_FEATURE_ENHANCED_BARRIERS;

    progpu_native_dx12_engine* eng = nullptr;
    require(progpu_native_dx12_engine_create(&opts, nullptr, &eng) == PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_native_hdr_options hdr{};
    hdr.struct_size = sizeof(hdr);
    hdr.color_space = PROGPU_NATIVE_HDR_COLOR_SPACE_HDR10_PQ_BT2020;
    hdr.composite_mode = PROGPU_NATIVE_HDR_COMPOSITE_POST_TONEMAP;
    hdr.paper_white_nits = 250.0F;
    hdr.max_luminance_nits = 1000.0F;
    hdr.min_luminance_nits = 0.005F;
    require(progpu_native_dx12_set_hdr_options(eng, &hdr) == PROGPU_NATIVE_STATUS_SUCCESS);

    // Reject out-of-range paper white.
    hdr.paper_white_nits = 50.0F;
    require(progpu_native_dx12_set_hdr_options(eng, &hdr) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // AMD FSR 4.1.2 Frame-Gen HUD-less overlay skips unchanged generation cleanly.
    progpu_native_upscale_options up{};
    up.struct_size = sizeof(up);
    up.mode = PROGPU_NATIVE_FSR_MODE_FRAME_GEN_HUDLESS;
    up.emit_reactive_mask = 1U;
    up.skip_clean_frames = 1U;
    up.preserve_upscaled_target = 1U;
    up.reactive_mask_strength = 0.85F;
    up.hud_layer_generation = 77U;
    require(progpu_native_dx12_set_upscale_options(eng, &up) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(progpu_native_dx12_should_skip_hudless_frame(eng, 77U) == 1U);
    require(progpu_native_dx12_should_skip_hudless_frame(eng, 78U) == 0U);
    require(progpu_native_dx12_should_skip_hudless_frame(eng, 0U) == 0U);

    // Accessibility colorblind Daltonization & Simulation bounds check.
    progpu_native_color_vision_options cv{};
    cv.struct_size = sizeof(cv);
    cv.mode = PROGPU_NATIVE_COLOR_VISION_DEUTERANOPIA;
    cv.simulate = 0U;
    cv.severity = 0.75F;
    require(progpu_native_dx12_set_color_vision_options(eng, &cv) == PROGPU_NATIVE_STATUS_SUCCESS);
    cv.severity = 1.5F;
    require(progpu_native_dx12_set_color_vision_options(eng, &cv) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    progpu_native_dx12_engine_destroy(eng);
}

void test_zero_copy_nv12_p010_video_import() {
    progpu_native_dx12_engine_options dx_opts{};
    dx_opts.struct_size = sizeof(dx_opts);
    dx_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    dx_opts.adapter_abi_version = PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION;
    dx_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA16_FLOAT;
    dx_opts.frames_in_flight = 3U;
    dx_opts.upload_ring_bytes_per_frame = 128U * 1024U;
    progpu_native_dx12_engine* dx_eng = nullptr;
    require(progpu_native_dx12_engine_create(&dx_opts, nullptr, &dx_eng) == PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_native_video_surface_desc p010{};
    p010.struct_size = sizeof(p010);
    p010.pixel_format = PROGPU_NATIVE_VIDEO_FORMAT_P010;
    p010.color_matrix = PROGPU_NATIVE_VIDEO_MATRIX_BT2020;
    p010.transfer_function = PROGPU_NATIVE_VIDEO_TRANSFER_ST2084_PQ;
    p010.full_range = 0U;
    p010.width = 3840U;
    p010.height = 2160U;
    p010.max_cll_nits = 1000.0F;
    p010.max_fall_nits = 400.0F;
    p010.resource_id = 9001U;
    p010.generation = 1U;
    p010.shared_handle_or_fd = 0xCAFE0001ULL;
    require(progpu_native_dx12_import_shared_video_surface(dx_eng, &p010) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(progpu_native_dx12_unbind_video_surface(dx_eng, 9001U) == PROGPU_NATIVE_STATUS_SUCCESS);

    // Odd 4:2:0 width must fail closed.
    p010.width = 3841U;
    require(progpu_native_dx12_import_shared_video_surface(dx_eng, &p010) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    p010.width = 3840U;
    progpu_native_dx12_engine_destroy(dx_eng);

    // Vulkan DMA-BUF NV12 & Metal IOSurface P010 import tests.
    progpu_native_vk_external_options vk_opts{};
    vk_opts.struct_size = sizeof(vk_opts);
    vk_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    vk_opts.interop_abi_version = PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION;
    vk_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    vk_opts.vk_device = 0xAA01U;
    vk_opts.vk_queue = 0xAA02U;
    vk_opts.frames_in_flight = 3U;
    vk_opts.upload_ring_bytes_per_frame = 64U * 1024U;
    progpu_native_vk_engine* vk_eng = nullptr;
    require(progpu_native_vk_engine_create_external(&vk_opts, &vk_eng) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(progpu_native_vk_import_external_video_surface(vk_eng, &p010) == PROGPU_NATIVE_STATUS_SUCCESS);
    progpu_native_vk_engine_destroy(vk_eng);

    progpu_native_mtl_external_options mtl_opts{};
    mtl_opts.struct_size = sizeof(mtl_opts);
    mtl_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    mtl_opts.interop_abi_version = PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION;
    mtl_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA16_FLOAT;
    mtl_opts.mtl_device = 0xDD01U;
    mtl_opts.mtl_command_queue = 0xDD02U;
    mtl_opts.frames_in_flight = 3U;
    mtl_opts.upload_ring_bytes_per_frame = 64U * 1024U;
    progpu_native_mtl_engine* mtl_eng = nullptr;
    require(progpu_native_mtl_engine_create_external(&mtl_opts, &mtl_eng) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(progpu_native_mtl_import_iosurface_video(mtl_eng, &p010) == PROGPU_NATIVE_STATUS_SUCCESS);
    progpu_native_mtl_engine_destroy(mtl_eng);
}

} // namespace

int main() {
    test_upload_ring_zero_alloc_steady_state();
    test_dx12_external_and_xbox_gdkx();
    test_vulkan_metal_and_custom_partner_spi();
    test_dx12_cooked_pack_sodb_and_pipeline_library();
    test_hdr_fsr_and_color_vision_accessibility();
    test_zero_copy_nv12_p010_video_import();
    return 0;
}
