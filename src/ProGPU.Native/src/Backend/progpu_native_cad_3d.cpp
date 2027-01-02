#include "progpu_native_cad_3d.h"

#include <cmath>
#include <cstring>

static_assert(sizeof(progpu_native_cad_vertex) == 80, "CadVertex stride must be 80 bytes");
static_assert(sizeof(progpu_native_cad_clipping_plane) == 48, "CadClippingPlane stride must be 48 bytes");
static_assert(sizeof(progpu_native_cad_light) == 80, "CadLight stride must be 80 bytes");
static_assert(sizeof(progpu_native_cad_viewport_uniforms) == 1024, "CadViewportUniforms stride must be 1024 bytes");
static_assert(sizeof(progpu_native_cad_pbr_material) == 192, "CadPbrMaterial stride must be 192 bytes");
static_assert(sizeof(progpu_native_cad_mesh_batch) == 64, "CadMeshBatch stride must be 64 bytes");
static_assert(sizeof(progpu_native_cad_instance) == 224, "CadInstance stride must be 224 bytes");
static_assert(sizeof(progpu_native_cad_feature_edge) == 80, "CadFeatureEdge stride must be 80 bytes");
static_assert(sizeof(progpu_native_cad_cull_stats) == 32, "CadCullStats stride must be 32 bytes");

namespace {

void normalize_plane(float p[4]) {
    const float len = std::sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]);
    if (len > 1e-8f) {
        const float inv = 1.0f / len;
        p[0] *= inv;
        p[1] *= inv;
        p[2] *= inv;
        p[3] *= inv;
    }
}

}  // namespace

extern "C" {

PROGPU_NATIVE_API progpu_native_status progpu_native_query_cad_3d_capabilities(
    progpu_native_cad_3d_capabilities* out_capabilities) {
    if (out_capabilities == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (out_capabilities->struct_size != 0 &&
        out_capabilities->struct_size != sizeof(progpu_native_cad_3d_capabilities)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    std::memset(out_capabilities, 0, sizeof(*out_capabilities));
    out_capabilities->struct_size =
        static_cast<uint32_t>(sizeof(progpu_native_cad_3d_capabilities));
    out_capabilities->supports_indirect_instancing = 1u;
    out_capabilities->supports_bindless_texture_array = 1u;
    out_capabilities->supports_compute_frustum_hiz_culling = 1u;
    out_capabilities->supports_analytic_section_planes = 1u;
    out_capabilities->supports_stencil_section_caps = 1u;
    out_capabilities->supports_weighted_blended_oit = 1u;
    out_capabilities->supports_gpu_wireframe_and_edges = 1u;
    out_capabilities->max_clipping_planes = 8u;
    out_capabilities->max_bindless_texture_layers = 128u;
    out_capabilities->max_lights = 16u;
    out_capabilities->gpu_vertex_stride_bytes =
        static_cast<uint32_t>(sizeof(progpu_native_cad_vertex));
    out_capabilities->gpu_material_stride_bytes =
        static_cast<uint32_t>(sizeof(progpu_native_cad_pbr_material));
    out_capabilities->gpu_instance_stride_bytes =
        static_cast<uint32_t>(sizeof(progpu_native_cad_instance));
    out_capabilities->gpu_feature_edge_stride_bytes =
        static_cast<uint32_t>(sizeof(progpu_native_cad_feature_edge));
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

PROGPU_NATIVE_API progpu_native_status progpu_native_cad_3d_extract_frustum_planes(
    const float view_projection_16[16],
    float out_planes_24[24]) {
    if (view_projection_16 == nullptr || out_planes_24 == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const float c0[4] = {
        view_projection_16[0], view_projection_16[4],
        view_projection_16[8], view_projection_16[12]};
    const float c1[4] = {
        view_projection_16[1], view_projection_16[5],
        view_projection_16[9], view_projection_16[13]};
    const float c2[4] = {
        view_projection_16[2], view_projection_16[6],
        view_projection_16[10], view_projection_16[14]};
    const float c3[4] = {
        view_projection_16[3], view_projection_16[7],
        view_projection_16[11], view_projection_16[15]};

    for (int i = 0; i < 4; ++i) {
        out_planes_24[0 + i] = c3[i] + c0[i];   /* Left   */
        out_planes_24[4 + i] = c3[i] - c0[i];   /* Right  */
        out_planes_24[8 + i] = c3[i] + c1[i];   /* Bottom */
        out_planes_24[12 + i] = c3[i] - c1[i];  /* Top    */
        out_planes_24[16 + i] = c2[i];          /* Near (WebGPU [0,1]) */
        out_planes_24[20 + i] = c3[i] - c2[i];  /* Far    */
    }
    for (int p = 0; p < 6; ++p) {
        normalize_plane(&out_planes_24[p * 4]);
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

PROGPU_NATIVE_API progpu_native_status progpu_native_cad_3d_transform_aabb(
    const float local_min_3[3],
    const float local_max_3[3],
    const float model_16[16],
    float out_world_min_3[3],
    float out_world_max_3[3]) {
    if (local_min_3 == nullptr || local_max_3 == nullptr || model_16 == nullptr ||
        out_world_min_3 == nullptr || out_world_max_3 == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    for (int col = 0; col < 3; ++col) {
        float min_v = model_16[12 + col];
        float max_v = min_v;
        for (int row = 0; row < 3; ++row) {
            const float m = model_16[row * 4 + col];
            const float e = m * local_min_3[row];
            const float f = m * local_max_3[row];
            if (e < f) {
                min_v += e;
                max_v += f;
            } else {
                min_v += f;
                max_v += e;
            }
        }
        out_world_min_3[col] = min_v;
        out_world_max_3[col] = max_v;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

}  // extern "C"
