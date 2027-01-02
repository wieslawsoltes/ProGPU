#pragma once

#include <stddef.h>
#include <stdint.h>

#if defined(_WIN32)
#  if defined(PROGPU_NATIVE_BUILD)
#    define PROGPU_NATIVE_API __declspec(dllexport)
#  else
#    define PROGPU_NATIVE_API __declspec(dllimport)
#  endif
#else
#  define PROGPU_NATIVE_API __attribute__((visibility("default")))
#endif
#ifdef __cplusplus
extern "C" {
#endif

typedef struct progpu_native_engine progpu_native_engine;
typedef struct progpu_native_text_context progpu_native_text_context;

enum {
    PROGPU_NATIVE_ABI_VERSION = 5U,
    PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05 = 1U,
    PROGPU_NATIVE_BACKEND_ABI_DAWN_WEBSCENE_2026_07 = 2U,
    PROGPU_NATIVE_BACKEND_ABI_BROWSER_WEBGPU_2025_10 = 3U,
    PROGPU_NATIVE_BACKEND_ABI_D3D12_2026_12 = 4U,
    PROGPU_NATIVE_BACKEND_ABI_VULKAN_2026_12 = 5U,
    PROGPU_NATIVE_BACKEND_ABI_METAL_2026_12 = 6U,
    PROGPU_NATIVE_BACKEND_ABI_CUSTOM_SPI_2026_12 = 7U
};

/* Capability masks are explicitly 64-bit C constants. Anonymous enum
 * underlying types are implementation-defined and MSVC rejects bits 32+
 * under /WX even when the initializer uses an unsigned-long-long literal. */
#define PROGPU_NATIVE_CAPABILITY_SOLID_RECT_BATCH (UINT64_C(1) << 0U)
#define PROGPU_NATIVE_CAPABILITY_SHARED_VECTOR_SHADER (UINT64_C(1) << 1U)
#define PROGPU_NATIVE_CAPABILITY_EXTERNAL_TARGET (UINT64_C(1) << 2U)
#define PROGPU_NATIVE_CAPABILITY_INDEXED_ANALYTIC_BATCH (UINT64_C(1) << 3U)
#define PROGPU_NATIVE_CAPABILITY_AFFINE_2D (UINT64_C(1) << 4U)
#define PROGPU_NATIVE_CAPABILITY_INDEXED_GEOMETRY_BATCH (UINT64_C(1) << 5U)
#define PROGPU_NATIVE_CAPABILITY_DEVICE_STROKES (UINT64_C(1) << 6U)
#define PROGPU_NATIVE_CAPABILITY_BEZIER_STROKES (UINT64_C(1) << 7U)
#define PROGPU_NATIVE_CAPABILITY_STROKE_CAPS (UINT64_C(1) << 8U)
#define PROGPU_NATIVE_CAPABILITY_CONNECTED_STROKES (UINT64_C(1) << 9U)
#define PROGPU_NATIVE_CAPABILITY_SPLINE_STROKES (UINT64_C(1) << 10U)
#define PROGPU_NATIVE_CAPABILITY_DASHED_STROKES (UINT64_C(1) << 11U)
#define PROGPU_NATIVE_CAPABILITY_RETAINED_GEOMETRY_REPLAY (UINT64_C(1) << 12U)
#define PROGPU_NATIVE_CAPABILITY_PATH_FILL_ATLAS (UINT64_C(1) << 13U)
#define PROGPU_NATIVE_CAPABILITY_POSITIONED_GLYPH_ATLAS (UINT64_C(1) << 14U)
#define PROGPU_NATIVE_CAPABILITY_RESIZABLE_ATLASES (UINT64_C(1) << 15U)
#define PROGPU_NATIVE_CAPABILITY_RETAINED_RGBA_IMAGE (UINT64_C(1) << 16U)
#define PROGPU_NATIVE_CAPABILITY_EXTERNAL_RGBA_VIEW (UINT64_C(1) << 17U)
#define PROGPU_NATIVE_CAPABILITY_EXTERNAL_IMAGE_MASK (UINT64_C(1) << 18U)
#define PROGPU_NATIVE_CAPABILITY_EXPLICIT_QUEUE_TIMELINE (UINT64_C(1) << 19U)
#define PROGPU_NATIVE_CAPABILITY_FRAME_DRAW_STATE (UINT64_C(1) << 20U)
#define PROGPU_NATIVE_CAPABILITY_GROUP_OPACITY (UINT64_C(1) << 21U)
#define PROGPU_NATIVE_CAPABILITY_COMMON_GROUP_MASK (UINT64_C(1) << 22U)
#define PROGPU_NATIVE_CAPABILITY_ANALYTIC_ROUNDED_GROUP_MASK (UINT64_C(1) << 23U)
#define PROGPU_NATIVE_CAPABILITY_RETAINED_VECTOR_CLIP_CHAIN (UINT64_C(1) << 24U)
#define PROGPU_NATIVE_CAPABILITY_GROUP_GAUSSIAN_BLUR (UINT64_C(1) << 25U)
#define PROGPU_NATIVE_CAPABILITY_GROUP_DROP_SHADOW (UINT64_C(1) << 26U)
#define PROGPU_NATIVE_CAPABILITY_BOUNDED_GROUP_EFFECT_CHAIN (UINT64_C(1) << 27U)
#define PROGPU_NATIVE_CAPABILITY_GROUP_BLEND_MODES (UINT64_C(1) << 28U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_SCENE_SNAPSHOTS (UINT64_C(1) << 29U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_SCENE_RENDERING (UINT64_C(1) << 30U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_RETAINED_BRUSHES (UINT64_C(1) << 31U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_RETAINED_TEXT_STYLES (UINT64_C(1) << 32U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_COLOR_GLYPH_ATLAS (UINT64_C(1) << 33U)
#define PROGPU_NATIVE_CAPABILITY_DEVICE_LOSS_RECREATION (UINT64_C(1) << 34U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_GEOMETRY_BATCH (UINT64_C(1) << 35U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_POINT_BATCH (UINT64_C(1) << 36U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_VERTEX_MESH (UINT64_C(1) << 37U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_STROKE_BATCH (UINT64_C(1) << 38U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_LINE_3D_BATCH (UINT64_C(1) << 39U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_MESH_3D_BATCH (UINT64_C(1) << 40U)
#define PROGPU_NATIVE_CAPABILITY_BULK_TEXT_SHAPING (UINT64_C(1) << 41U)
#define PROGPU_NATIVE_CAPABILITY_BULK_TEXT_LAYOUT (UINT64_C(1) << 42U)
#define PROGPU_NATIVE_CAPABILITY_BULK_TEXT_LINE_BREAKING (UINT64_C(1) << 43U)
#define PROGPU_NATIVE_CAPABILITY_BULK_TEXT_BIDI (UINT64_C(1) << 44U)
#define PROGPU_NATIVE_CAPABILITY_BULK_TEXT_PARAGRAPH (UINT64_C(1) << 45U)
#define PROGPU_NATIVE_CAPABILITY_BULK_TEXT_VERTICAL_LAYOUT (UINT64_C(1) << 46U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_IMAGE_PATCH_BATCH (UINT64_C(1) << 47U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_IMAGE_MIPMAP_SAMPLING (UINT64_C(1) << 48U)
#define PROGPU_NATIVE_CAPABILITY_IMAGE_FRAME_MIPMAP_SAMPLING (UINT64_C(1) << 49U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_VECTOR_CLIP_MASK (UINT64_C(1) << 50U)
#define PROGPU_NATIVE_CAPABILITY_RETAINED_GPU_HIT_TESTING (UINT64_C(1) << 51U)
#define PROGPU_NATIVE_CAPABILITY_WPF_MIL_CHANNEL (UINT64_C(1) << 52U)
#define PROGPU_NATIVE_CAPABILITY_GROUP_BOX_BLUR (UINT64_C(1) << 53U)
#define PROGPU_NATIVE_CAPABILITY_SEMANTIC_MESH_3D_MATERIALS (UINT64_C(1) << 54U)
#define PROGPU_NATIVE_CAPABILITY_D3D12_NATIVE (UINT64_C(1) << 55U)
#define PROGPU_NATIVE_CAPABILITY_EXTERNAL_COMMAND_LIST (UINT64_C(1) << 56U)
#define PROGPU_NATIVE_CAPABILITY_XBOX_GDKX_SHIM (UINT64_C(1) << 57U)
#define PROGPU_NATIVE_CAPABILITY_MEMORY_BUDGET_GOVERNANCE (UINT64_C(1) << 58U)
#define PROGPU_NATIVE_CAPABILITY_ZERO_ALLOC_FRAME_MODE (UINT64_C(1) << 59U)
#define PROGPU_NATIVE_CAPABILITY_CUSTOM_RHI_SPI (UINT64_C(1) << 60U)
#define PROGPU_NATIVE_CAPABILITY_HDR_COMPOSITING (UINT64_C(1) << 61U)
#define PROGPU_NATIVE_CAPABILITY_FSR_UPSCALING_OVERLAY (UINT64_C(1) << 62U)
#define PROGPU_NATIVE_CAPABILITY_NV12_P010_VIDEO_IMPORT (UINT64_C(1) << 63U)

#if defined(__cplusplus)
enum : uint32_t {
#else
enum {
#endif
    PROGPU_NATIVE_SCENE_STREAM_MAGIC = 0x31534750U,
    PROGPU_NATIVE_SCENE_STREAM_VERSION = 1U,
    PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER = 0x01020304U,
    PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH = 64U,
    PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES = 512U * 1024U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_COMMANDS = 1024U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_RESOURCES = 1024U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS = 16U,
    PROGPU_NATIVE_SCENE_MAX_PICTURE_MASK_DEPTH = 16U,
    PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES = 256U * 1024U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_BRUSHES = 1024U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS = 64U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_GUIDELINES_PER_AXIS = 65535U,
    PROGPU_NATIVE_SCENE_MAX_DRAW_BRUSH_INDICES = 1024U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_IMAGE_PATCHES = 64U * 1024U,
    PROGPU_NATIVE_SCENE_MAX_TEXT_STYLES = 1024U * 1024U,
    PROGPU_NATIVE_SCENE_NO_INDEX = 0xffffffffU,
    PROGPU_NATIVE_SCENE_RECORD_REQUIRED = 1U << 0U,
    PROGPU_NATIVE_SCENE_GLYPH_STYLED = 1U << 1U,
    PROGPU_NATIVE_SCENE_COLOR_GLYPH_BITMAPS = 1U << 2U,
    PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE = 1U << 3U,
    /* Upload-backed image payload bytes use BGRA8 rather than RGBA8. */
    PROGPU_NATIVE_SCENE_IMAGE_BGRA8 = 1U << 4U,
    /* Upload-backed single-channel UNORM bytes; sampled red, zero GB, one A. */
    PROGPU_NATIVE_SCENE_IMAGE_R8 = 1U << 5U,
    /* Image payload is a picture descriptor, auxiliary bytes a nested scene. */
    PROGPU_NATIVE_SCENE_IMAGE_PICTURE = 1U << 6U,
    /* Glyph resource whose payload is a table of progpu_native_scene_glyph_key
     * records naming outlines registered with the engine; no auxiliary bytes. */
    PROGPU_NATIVE_SCENE_GLYPH_OUTLINE_KEYS = 1U << 7U,
    /* Styled glyph run whose payload after progpu_native_scene_glyph_draw is
     * glyph_count 12-byte progpu_native_compact_glyph records (upright unit
     * basis, zero bold/italic, atlas_to_logical_scale bits in reserved0). */
    PROGPU_NATIVE_SCENE_GLYPH_COMPACT = 1U << 8U,
    /* Dual-plane 8-bit 4:2:0 hardware video surface (Y=R8_UNORM, UV=RG8_UNORM). */
    PROGPU_NATIVE_SCENE_IMAGE_NV12 = 1U << 9U,
    /* Dual-plane 10-bit HDR10 4:2:0 hardware video surface (Y=R16_UNORM, UV=RG16_UNORM). */
    PROGPU_NATIVE_SCENE_IMAGE_P010 = 1U << 10U,
    /* Exact full-viewport per-axis presentation suffix on a picture payload. */
    PROGPU_NATIVE_SCENE_PICTURE_IMAGE_PRESENTATION = 1U << 0U,
    /* Picture-mask stream renders at the source extent carried in reserved0/1. */
    PROGPU_NATIVE_SCENE_PICTURE_MASK_SOURCE_EXTENT = 1U << 0U,
    PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED = 1U << 0U
};

typedef enum progpu_native_scene_resource_kind {
    PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH = 1,
    PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH = 2,
    PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN = 3,
    PROGPU_NATIVE_SCENE_RESOURCE_IMAGE = 4,
    PROGPU_NATIVE_SCENE_RESOURCE_STATE = 5,
    PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK = 6,
    PROGPU_NATIVE_SCENE_RESOURCE_EFFECT_CHAIN = 7,
    PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE = 8,
    PROGPU_NATIVE_SCENE_RESOURCE_TEXT_STYLE_TABLE = 9,
    PROGPU_NATIVE_SCENE_RESOURCE_GEOMETRY_BATCH = 10,
    PROGPU_NATIVE_SCENE_RESOURCE_POINT_BATCH = 11,
    PROGPU_NATIVE_SCENE_RESOURCE_VERTEX_MESH = 12,
    PROGPU_NATIVE_SCENE_RESOURCE_STROKE_BATCH = 13,
    PROGPU_NATIVE_SCENE_RESOURCE_LINE_3D_BATCH = 14,
    PROGPU_NATIVE_SCENE_RESOURCE_MESH_3D_BATCH = 15,
    PROGPU_NATIVE_SCENE_RESOURCE_HIT_TEST_INDEX = 16,
    /* Device-space WPF/MIL pixel-snapping coordinates referenced by state. */
    PROGPU_NATIVE_SCENE_RESOURCE_GUIDELINE_SET = 17,
    PROGPU_NATIVE_SCENE_RESOURCE_TILE_COMPOSITE = 18,
    /* Versioned validated D3D9 pixel program; older readers reject it as required. */
    PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT = 19,
    /* Pointer-free 3x3 projective homography composite referenced by LAYER_PERSPECTIVE. */
    PROGPU_NATIVE_SCENE_RESOURCE_PERSPECTIVE_COMPOSITE = 20
} progpu_native_scene_resource_kind;

typedef enum progpu_native_scene_text_rendering_mode {
    PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE = 0,
    PROGPU_NATIVE_SCENE_TEXT_ALIASED = 1,
    PROGPU_NATIVE_SCENE_TEXT_CLEARTYPE = 2
} progpu_native_scene_text_rendering_mode;

/* Values intentionally match ProGPU.Scene.GpuBrush and Vector.wgsl. */
typedef enum progpu_native_scene_brush_kind {
    PROGPU_NATIVE_SCENE_BRUSH_SOLID = 0,
    PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT = 1,
    PROGPU_NATIVE_SCENE_BRUSH_RADIAL_GRADIENT = 2,
    PROGPU_NATIVE_SCENE_BRUSH_HATCH_PATTERN = 3,
    PROGPU_NATIVE_SCENE_BRUSH_CROSS_HATCH = 4,
    PROGPU_NATIVE_SCENE_BRUSH_TWO_POINT_CONICAL_GRADIENT = 5,
    PROGPU_NATIVE_SCENE_BRUSH_SWEEP_GRADIENT = 6,
    PROGPU_NATIVE_SCENE_BRUSH_PERLIN_NOISE = 7,
    PROGPU_NATIVE_SCENE_BRUSH_HATCH_PATTERN_SET = 8,
    PROGPU_NATIVE_SCENE_BRUSH_TILE_PATTERN = 9,
    PROGPU_NATIVE_SCENE_BRUSH_PATH_GRADIENT = 10
} progpu_native_scene_brush_kind;

enum {
    PROGPU_NATIVE_SCENE_PERLIN_TABLE_RECORDS = 512U,
    PROGPU_NATIVE_SCENE_MAX_PERLIN_OCTAVES = 255U,
    PROGPU_NATIVE_SCENE_MAX_PATH_GRADIENT_BOUNDARY_POINTS = 128U
};

enum {
    PROGPU_NATIVE_SCENE_HATCH_PATTERN_RECORDS_PER_FAMILY = 4U,
    PROGPU_NATIVE_SCENE_HATCH_PATTERN_MAX_DASHES = 6U
};

typedef enum progpu_native_scene_gradient_spread {
    PROGPU_NATIVE_SCENE_GRADIENT_PAD = 0,
    PROGPU_NATIVE_SCENE_GRADIENT_REFLECT = 1,
    PROGPU_NATIVE_SCENE_GRADIENT_REPEAT = 2,
    PROGPU_NATIVE_SCENE_GRADIENT_DECAL = 3,
    /* Direct2D linear/radial content clamps its parameter, not stop offsets. */
    PROGPU_NATIVE_SCENE_GRADIENT_PAD_UNIT_INTERVAL = 4
} progpu_native_scene_gradient_spread;

enum {
    PROGPU_NATIVE_SCENE_GRADIENT_SPREAD_MASK = 0x3fffffffU,
    /*
     * Colors[0]/Colors[1] contain the distinct start/end colors sampled only
     * outside a Pad gradient. Exact t=0/t=1 coordinates still sample the
     * normalized stop range. This preserves WPF duplicate-endpoint semantics
     * without widening the canonical 256-byte brush ABI.
     */
    PROGPU_NATIVE_SCENE_GRADIENT_PAD_OUTSIDE_COLORS = 0x40000000U,
    /* Colors[0] is returned when a two-point conical solve has no coverage. */
    PROGPU_NATIVE_SCENE_GRADIENT_CONICAL_OUTSIDE_COLOR = 0x80000000U
};

typedef enum progpu_native_scene_gradient_interpolation {
    PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SRGB = 0,
    PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SCRGB = 1
} progpu_native_scene_gradient_interpolation;

typedef enum progpu_native_scene_layer_mask_kind {
    PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE = 1,
    PROGPU_NATIVE_SCENE_LAYER_MASK_COVERAGE_BITMAP = 2,
    PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN = 3,
    PROGPU_NATIVE_SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN = 4,
    PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH = 5,
    PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE = 6,
    PROGPU_NATIVE_SCENE_LAYER_MASK_GEOMETRY = 7,
    PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE = 8
} progpu_native_scene_layer_mask_kind;

enum {
    PROGPU_NATIVE_SCENE_MAX_ANALYTIC_MASKS = 4U,
    /* Rounded-rectangle wire with zero radii, identity source transform and
       opacity one only. Exact target-axis rectangle/pixel overlap, not SDF AA. */
    PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA = 1U
};

typedef enum progpu_native_scene_command_kind {
    PROGPU_NATIVE_SCENE_COMMAND_SAVE = 1,
    PROGPU_NATIVE_SCENE_COMMAND_RESTORE = 2,
    PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER = 3,
    PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER = 4,
    /* Target-storage replacement: one straight progpu_native_color payload,
       no geometry resource/bounds. Only the active binary clip is applied. */
    PROGPU_NATIVE_SCENE_COMMAND_CLEAR_TARGET = 5,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC = 16,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH = 17,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN = 18,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE = 19,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY = 20,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH = 21,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH = 22,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH = 23,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH = 24,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH = 25,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN = 26,
    /* Explicit physical RGB coverage, not an implicit DirectWrite mode. */
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_RGB_GLYPH_RUN = 27,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE = 28,
    PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH = 29
} progpu_native_scene_command_kind;

typedef enum progpu_native_scene_validation_error {
    PROGPU_NATIVE_SCENE_VALIDATION_NONE = 0,
    PROGPU_NATIVE_SCENE_VALIDATION_HEADER = 1,
    PROGPU_NATIVE_SCENE_VALIDATION_RANGE = 2,
    PROGPU_NATIVE_SCENE_VALIDATION_RECORD = 3,
    PROGPU_NATIVE_SCENE_VALIDATION_ID = 4,
    PROGPU_NATIVE_SCENE_VALIDATION_STACK = 5,
    PROGPU_NATIVE_SCENE_VALIDATION_VALUE = 6,
    PROGPU_NATIVE_SCENE_VALIDATION_GENERATION = 7,
    PROGPU_NATIVE_SCENE_VALIDATION_UNSUPPORTED = 8
} progpu_native_scene_validation_error;

enum {
    PROGPU_NATIVE_DRAW_STATE_CLIP_RECT = 1U << 0U
};

enum {
    PROGPU_NATIVE_SCENE_STATE_CLIP_RECT = 1U << 0U,
    PROGPU_NATIVE_SCENE_STATE_MASK = 1U << 1U,
    PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET = 1U << 2U,
    /* With CLIP_RECT, select exact half-open physical pixel centers. */
    PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS = 1U << 3U
};

enum {
    /* Multi-guide point deformation is valid only for local-cache composites. */
    PROGPU_NATIVE_SCENE_GUIDELINE_COMPOSITE_ONLY = 1U << 0U,
    /* Multi-guide point deformation is applied to ordinary draw geometry. */
    PROGPU_NATIVE_SCENE_GUIDELINE_PER_POINT = 1U << 1U,
    /* One device-pixel offset double follows every coordinate double. */
    PROGPU_NATIVE_SCENE_GUIDELINE_EXPLICIT_OFFSETS = 1U << 2U
};

enum {
    PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX = 1U << 0U,
    PROGPU_NATIVE_SCENE_IMAGE_EFFECT = 1U << 1U,
    /* Snap each fully transformed destination corner to the target DPI grid. */
    PROGPU_NATIVE_SCENE_IMAGE_SNAP_TO_PIXELS = 1U << 2U,
    /* Source RGB channels are already multiplied by source alpha. */
    PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED = 1U << 3U,
    /* A bounded patch-batch suffix follows all other image suffixes. */
    PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH = 1U << 4U,
    /* U/V sampler addressing; the value in each two-bit field is the
     * progpu_native_image_address_mode value. */
    PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_SHIFT = 5U,
    PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_MASK = 3U << 5U,
    PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_SHIFT = 7U,
    PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_MASK = 3U << 7U,
    /* Allows finite positive source rectangles outside the image extent. */
    PROGPU_NATIVE_SCENE_IMAGE_EXTENDED_SOURCE_RECT = 1U << 9U,
    /* Ignore sampled source alpha and treat every texel as fully opaque. */
    PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE = 1U << 10U
};

typedef enum progpu_native_image_address_mode {
    PROGPU_NATIVE_IMAGE_ADDRESS_CLAMP = 0,
    PROGPU_NATIVE_IMAGE_ADDRESS_REPEAT = 1,
    PROGPU_NATIVE_IMAGE_ADDRESS_MIRROR_REPEAT = 2
} progpu_native_image_address_mode;

enum {
    /* Apply Skia-compatible luma-to-alpha after the affine transform. */
    PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX_LUMINANCE_TO_ALPHA = 1U << 0U
};

enum {
    PROGPU_NATIVE_POINT_BATCH_EDGE_ALIASED = 1U << 0U,
    PROGPU_NATIVE_POINT_BATCH_ROUND = 1U << 1U,
    PROGPU_NATIVE_POINT_BATCH_HAIRLINE = 1U << 2U,
    PROGPU_NATIVE_POINT_BATCH_FIXED_DEVICE_RADIUS = 1U << 3U
};

typedef enum progpu_native_vertex_mesh_topology {
    PROGPU_NATIVE_VERTEX_MESH_TRIANGLES = 0,
    PROGPU_NATIVE_VERTEX_MESH_TRIANGLE_STRIP = 1,
    PROGPU_NATIVE_VERTEX_MESH_TRIANGLE_FAN = 2
} progpu_native_vertex_mesh_topology;

enum {
    PROGPU_NATIVE_VERTEX_MESH_EDGE_ALIASED = 1U << 0U
};

enum {
    PROGPU_NATIVE_SCENE_LAYER_BOUNDS = 1U << 0U,
    PROGPU_NATIVE_SCENE_LAYER_BACKDROP = 1U << 1U,
    PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION = 1U << 2U,
    PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT = 1U << 3U,
    /*
     * Rasterizes cached content into layer-local coordinates and composites
     * it through the STATE resource referenced by reserved0. Requires
     * CACHE_CONTENT, BOUNDS, a zero bounds origin, and a canonical
     * transform/clip/guideline composite state.
    */
    PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE = 1U << 4U,
    /* Selects nearest-neighbor sampling for a CACHE_LOCAL_SPACE composite. */
    PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST = 1U << 5U,
    /* Selects bounded Fant-style minification for a local cache composite. */
    PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT = 1U << 6U,
    /* Applies the clip-only STATE in reserved0 to a materialized composite. */
    PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE = 1U << 7U,
    /* reserved1 references TILE_COMPOSITE; requires local cache. */
    PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE = 1U << 8U,
    /* Allows sequential consumers of identical local cached content to share
     * one GPU page. Requires CACHE_LOCAL_SPACE. All consumers of the same
     * composite_revision must opt in and have identical content_revision and
     * raster extent. Recursive use of an active cache owner is invalid.
     * The producer must preserve identical source content for that revision;
     * opacity, composite state, sampling and final mask may differ. */
    PROGPU_NATIVE_SCENE_LAYER_CACHE_SHARED = 1U << 9U,
    /* Restricts final replacement to pixel centers in the original BOUNDS,
     * independently of outward-rounded texture allocation. Requires exactly
     * BOUNDS plus this flag, SRC, opacity one, no mask/effect and zero revisions.
     * Original float bounds map through the actual final DPI/viewport. */
    /* PROGPU_CSHARP_ULONG: SceneLayerAliasedCompositeBounds */
    PROGPU_NATIVE_SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS = 1024ULL,
    /* Copies the current parent into transient layer storage. Ordinary pop
     * keeps SRC_OVER; an explicit axis-area source clip replaces its background.
     * This is NOT the existing BACKDROP effect.
     * Requires SRC_OVER, no effects/cache/composite state and zero revisions. */
    PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND = 1U << 11U,
    /* Transient opaque intermediate: clear alpha one, preserve it through
     * nested replacements and treat copied background alpha as one. */
    PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA = 1U << 12U,
    /* Explicit source-layer policy: on linear RGBA8/BGRA8 targets, quantize
     * premultiplied RGBA after group opacity and before geometric coverage.
     * Other formats retain their ordinary arithmetic. Requires transient
     * SRC_OVER with no effects/cache/composite state and zero revisions. */
    PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY = 1U << 13U,
    /* Rasterizes transient local-space content into a zero-origin bounds page
     * and composites it through the 3x3 projective homography referenced by
     * reserved1 (PROGPU_NATIVE_SCENE_RESOURCE_PERSPECTIVE_COMPOSITE). Requires
     * BOUNDS with zero origin and positive size, SRC_OVER, no effects/cache/
     * backdrop, and zero revisions. Optional COMPOSITE_STATE in reserved0
     * clips the projected output. */
    PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE = 1U << 14U
};

typedef enum progpu_native_image_sampling {
    PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST = 0,
    PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR = 1,
    PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC = 2,
    PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR_MIPMAP = 3,
    PROGPU_NATIVE_IMAGE_SAMPLING_MAG_LINEAR_MIN_LINEAR_MIP_NEAREST = 4,
    PROGPU_NATIVE_IMAGE_SAMPLING_MAG_LINEAR_MIN_NEAREST_MIP_LINEAR = 5,
    PROGPU_NATIVE_IMAGE_SAMPLING_MAG_LINEAR_MIN_NEAREST_MIP_NEAREST = 6,
    PROGPU_NATIVE_IMAGE_SAMPLING_MAG_NEAREST_MIN_LINEAR_MIP_LINEAR = 7,
    PROGPU_NATIVE_IMAGE_SAMPLING_MAG_NEAREST_MIN_LINEAR_MIP_NEAREST = 8,
    PROGPU_NATIVE_IMAGE_SAMPLING_MAG_NEAREST_MIN_NEAREST_MIP_LINEAR = 9,
    /* WPF Fant/HighQuality bounded area-prefilter minification. */
    PROGPU_NATIVE_IMAGE_SAMPLING_FANT = 10
} progpu_native_image_sampling;

typedef enum progpu_native_scene_image_patch_kind {
    PROGPU_NATIVE_SCENE_IMAGE_PATCH_TEXTURE = 0,
    PROGPU_NATIVE_SCENE_IMAGE_PATCH_FIXED_COLOR = 1,
    PROGPU_NATIVE_SCENE_IMAGE_PATCH_ATLAS_COLOR = 2
} progpu_native_scene_image_patch_kind;

typedef enum progpu_native_group_mask_kind {
    PROGPU_NATIVE_GROUP_MASK_NONE = 0,
    PROGPU_NATIVE_GROUP_MASK_TEXTURE = 1,
    PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE = 2,
    PROGPU_NATIVE_GROUP_MASK_VECTOR_CLIP_CHAIN = 3
} progpu_native_group_mask_kind;

typedef enum progpu_native_clip_operation {
    PROGPU_NATIVE_CLIP_INTERSECT = 0,
    PROGPU_NATIVE_CLIP_DIFFERENCE = 1
} progpu_native_clip_operation;

typedef enum progpu_native_group_effect_kind {
    PROGPU_NATIVE_GROUP_EFFECT_NONE = 0,
    PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR = 1,
    PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW = 2,
    PROGPU_NATIVE_GROUP_EFFECT_BOX_BLUR = 3,
    /* Diagnostic kind only; supplied through versioned scene resource 19,
       never admitted as a progpu_native_group_effect descriptor. */
    PROGPU_NATIVE_GROUP_EFFECT_WPF_SHADER = 4
} progpu_native_group_effect_kind;

/* Values intentionally match ProGPU.Backend.GpuBlendMode. */
typedef enum progpu_native_blend_mode {
    PROGPU_NATIVE_BLEND_SRC_OVER = 0,
    PROGPU_NATIVE_BLEND_SRC = 1,
    PROGPU_NATIVE_BLEND_DST = 2,
    PROGPU_NATIVE_BLEND_SRC_IN = 3,
    PROGPU_NATIVE_BLEND_DST_IN = 4,
    PROGPU_NATIVE_BLEND_SRC_OUT = 5,
    PROGPU_NATIVE_BLEND_DST_OUT = 6,
    PROGPU_NATIVE_BLEND_SRC_ATOP = 7,
    PROGPU_NATIVE_BLEND_DST_ATOP = 8,
    PROGPU_NATIVE_BLEND_XOR = 9,
    PROGPU_NATIVE_BLEND_DST_OVER = 10,
    PROGPU_NATIVE_BLEND_MULTIPLY = 11,
    PROGPU_NATIVE_BLEND_SCREEN = 12,
    PROGPU_NATIVE_BLEND_DARKEN = 13,
    PROGPU_NATIVE_BLEND_LIGHTEN = 14,
    PROGPU_NATIVE_BLEND_EXCLUSION = 15,
    PROGPU_NATIVE_BLEND_PLUS = 16,
    PROGPU_NATIVE_BLEND_CLEAR = 17,
    PROGPU_NATIVE_BLEND_OVERLAY = 18,
    PROGPU_NATIVE_BLEND_COLOR_DODGE = 19,
    PROGPU_NATIVE_BLEND_COLOR_BURN = 20,
    PROGPU_NATIVE_BLEND_HARD_LIGHT = 21,
    PROGPU_NATIVE_BLEND_SOFT_LIGHT = 22,
    PROGPU_NATIVE_BLEND_DIFFERENCE = 23,
    PROGPU_NATIVE_BLEND_HUE = 24,
    PROGPU_NATIVE_BLEND_SATURATION = 25,
    PROGPU_NATIVE_BLEND_COLOR = 26,
    PROGPU_NATIVE_BLEND_LUMINOSITY = 27,
    PROGPU_NATIVE_BLEND_MODULATE = 28
} progpu_native_blend_mode;

enum {
    PROGPU_NATIVE_MAX_GROUP_EFFECTS = 8U
};

typedef enum progpu_native_mask_texture_format {
    PROGPU_NATIVE_MASK_TEXTURE_R8_UNORM = 1,
    PROGPU_NATIVE_MASK_TEXTURE_RGBA8_UNORM = 2,
    PROGPU_NATIVE_MASK_TEXTURE_BGRA8_UNORM = 3
} progpu_native_mask_texture_format;

typedef enum progpu_native_image_source_flags {
    PROGPU_NATIVE_IMAGE_SOURCE_UPLOAD_RGBA8 = 0,
    PROGPU_NATIVE_IMAGE_SOURCE_EXTERNAL_VIEW = 1U << 0U
} progpu_native_image_source_flags;

enum {
    PROGPU_NATIVE_GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH = 1U << 0U,
    PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD = 1U << 1U,
    /* Path frames only: force the multi-pass signed-winding compatibility
     * pipeline instead of the fastest bounded inline vector evaluator. */
    PROGPU_NATIVE_PATH_FRAME_STAGED_SIGNED_WINDING = 1U << 2U
};

enum {
    /* Clip chains default to the fastest bounded inline vector evaluator. */
    PROGPU_NATIVE_CLIP_CHAIN_STAGED_SIGNED_WINDING = 1U << 0U
};

typedef enum progpu_native_status {
    PROGPU_NATIVE_STATUS_SUCCESS = 0,
    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT = 1,
    PROGPU_NATIVE_STATUS_UNSUPPORTED = 2,
    PROGPU_NATIVE_STATUS_OUT_OF_MEMORY = 3,
    PROGPU_NATIVE_STATUS_WRONG_THREAD = 4,
    PROGPU_NATIVE_STATUS_DEVICE_LOST = 5,
    PROGPU_NATIVE_STATUS_INTERNAL_ERROR = 6
} progpu_native_status;

typedef enum progpu_native_text_direction {
    PROGPU_NATIVE_TEXT_DIRECTION_UNSPECIFIED = 0,
    PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT = 1,
    PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT = 2,
    PROGPU_NATIVE_TEXT_DIRECTION_TOP_TO_BOTTOM = 3,
    PROGPU_NATIVE_TEXT_DIRECTION_BOTTOM_TO_TOP = 4
} progpu_native_text_direction;

typedef enum progpu_native_text_cluster_level {
    PROGPU_NATIVE_TEXT_CLUSTER_MONOTONE_GRAPHEMES = 0,
    PROGPU_NATIVE_TEXT_CLUSTER_MONOTONE_CHARACTERS = 1,
    PROGPU_NATIVE_TEXT_CLUSTER_CHARACTERS = 2,
    PROGPU_NATIVE_TEXT_CLUSTER_GRAPHEMES = 3
} progpu_native_text_cluster_level;

enum {
    PROGPU_NATIVE_TEXT_BUFFER_BEGINNING_OF_TEXT = 1U << 0U,
    PROGPU_NATIVE_TEXT_BUFFER_END_OF_TEXT = 1U << 1U,
    PROGPU_NATIVE_TEXT_BUFFER_PRESERVE_DEFAULT_IGNORABLES = 1U << 2U,
    PROGPU_NATIVE_TEXT_BUFFER_REMOVE_DEFAULT_IGNORABLES = 1U << 3U,
    PROGPU_NATIVE_TEXT_BUFFER_DO_NOT_INSERT_DOTTED_CIRCLE = 1U << 4U,
    PROGPU_NATIVE_TEXT_BUFFER_VERIFY = 1U << 5U,
    PROGPU_NATIVE_TEXT_BUFFER_PRODUCE_UNSAFE_TO_CONCAT = 1U << 6U,
    PROGPU_NATIVE_TEXT_BUFFER_PRODUCE_SAFE_TO_INSERT_TATWEEL = 1U << 7U
};

enum {
    PROGPU_NATIVE_TEXT_SHAPE_ZERO_MARK_ADVANCES = 1U << 0U
};

/* PROGPU_CSHARP_STRUCT: Public.NativeTextScalar */
typedef struct progpu_native_text_scalar {
    uint32_t code_point;
    uint32_t input_index;
    uint16_t input_length;
    uint8_t canonical_combining_class;
    uint8_t reserved;
    uint32_t script;
} progpu_native_text_scalar;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextFeature */
typedef struct progpu_native_text_feature {
    uint32_t tag;
    uint32_t value;
    uint32_t start;
    uint32_t end;
} progpu_native_text_feature;

/* Design-unit glyph metrics in the managed public Y-down convention. */
/* PROGPU_CSHARP_STRUCT: Public.NativeTextShapingGlyph */
typedef struct progpu_native_text_shaping_glyph {
    uint32_t glyph_id;
    uint32_t code_point;
    int32_t cluster;
    uint32_t flags;
    int32_t advance_x;
    int32_t advance_y;
    int32_t offset_x;
    int32_t offset_y;
} progpu_native_text_shaping_glyph;

/*
 * One synchronous, allocation-free shaping request. Every pointer is borrowed
 * only for the duration of get-requirements or shape and may be null only when
 * its paired count is zero. Tags use big-endian OpenType byte order. Input and
 * context records preserve UTF input ranges while native code recomputes their
 * Unicode properties from code_point before use.
 */
/* PROGPU_CSHARP_STRUCT: Public.NativeTextShapeRequest */
typedef struct progpu_native_text_shape_request {
    uint32_t struct_size;
    uint32_t abi_version;
    /* PROGPU_CSHARP_TYPE: nuint */
    const uint8_t* font_data;
    size_t font_size;
    uint32_t face_index;
    uint32_t flags;
    /* PROGPU_CSHARP_TYPE: nuint */
    const progpu_native_text_scalar* input;
    uint32_t input_count;
    /* PROGPU_CSHARP_TYPE: nuint */
    const progpu_native_text_scalar* pre_context;
    uint32_t pre_context_count;
    /* PROGPU_CSHARP_TYPE: nuint */
    const progpu_native_text_scalar* post_context;
    uint32_t post_context_count;
    /* PROGPU_CSHARP_TYPE: nuint */
    const progpu_native_text_feature* features;
    uint32_t feature_count;
    /* PROGPU_CSHARP_TYPE: nuint */
    const int16_t* normalized_coordinates;
    uint32_t normalized_coordinate_count;
    /* PROGPU_CSHARP_TYPE: nuint */
    const uint8_t* normalization_data;
    size_t normalization_data_size;
    uint32_t unicode_script;
    uint32_t language;
    uint32_t direction;
    uint32_t cluster_level;
    uint32_t buffer_flags;
    uint32_t alternate_value;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_text_shape_request;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextShapeRequirements */
typedef struct progpu_native_text_shape_requirements {
    uint32_t struct_size;
    uint32_t glyph_capacity;
    uint32_t scratch_alignment;
    uint32_t error_code;
    uint64_t scratch_bytes;
} progpu_native_text_shape_requirements;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextShapeResult */
typedef struct progpu_native_text_shape_result {
    uint32_t struct_size;
    uint32_t glyph_count;
    uint32_t error_code;
    uint32_t reserved;
    uint64_t scratch_bytes_used;
} progpu_native_text_shape_result;

typedef enum progpu_native_text_trimming {
    PROGPU_NATIVE_TEXT_TRIMMING_NONE = 0,
    PROGPU_NATIVE_TEXT_TRIMMING_CHARACTER_ELLIPSIS = 1,
    PROGPU_NATIVE_TEXT_TRIMMING_WORD_ELLIPSIS = 2
} progpu_native_text_trimming;

typedef enum progpu_native_text_alignment {
    PROGPU_NATIVE_TEXT_ALIGNMENT_LEFT = 0,
    PROGPU_NATIVE_TEXT_ALIGNMENT_CENTER = 1,
    PROGPU_NATIVE_TEXT_ALIGNMENT_RIGHT = 2,
    PROGPU_NATIVE_TEXT_ALIGNMENT_JUSTIFY = 3
} progpu_native_text_alignment;

typedef enum progpu_native_text_line_break_kind {
    PROGPU_NATIVE_TEXT_LINE_BREAK_PROHIBITED = 0,
    PROGPU_NATIVE_TEXT_LINE_BREAK_OPPORTUNITY = 1,
    PROGPU_NATIVE_TEXT_LINE_BREAK_MANDATORY = 2
} progpu_native_text_line_break_kind;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextLayoutRequest */
typedef struct progpu_native_text_layout_request {
    uint32_t struct_size;
    uint32_t abi_version;
    /* PROGPU_CSHARP_TYPE: nuint */
    const progpu_native_text_shaping_glyph* glyphs;
    uint32_t glyph_count;
    /* PROGPU_CSHARP_TYPE: nuint */
    const uint8_t* breaks_after;
    uint32_t break_count;
    float scale;
    float maximum_width;
    float line_height;
    uint32_t maximum_lines;
    uint32_t direction;
    uint32_t trimming;
    uint32_t alignment;
    uint32_t ellipsis_glyph_id;
    float ellipsis_advance;
    uint32_t reserved;
} progpu_native_text_layout_request;

/* PROGPU_CSHARP_STRUCT: Public.NativePositionedTextGlyph */
typedef struct progpu_native_positioned_text_glyph {
    uint32_t glyph_index;
    uint32_t glyph_id;
    uint32_t font_index;
    int32_t cluster;
    float x;
    float y;
    float advance_x;
    float advance_y;
} progpu_native_positioned_text_glyph;

typedef enum progpu_native_positioned_text_line_flags {
    PROGPU_NATIVE_POSITIONED_TEXT_LINE_FLAG_NONE = 0,
    PROGPU_NATIVE_POSITIONED_TEXT_LINE_FLAG_RIGHT_TO_LEFT_JUSTIFIED = 1 << 0
} progpu_native_positioned_text_line_flags;

/* PROGPU_CSHARP_STRUCT: Public.NativePositionedTextLine */
typedef struct progpu_native_positioned_text_line {
    uint32_t glyph_start;
    uint32_t glyph_count;
    int32_t input_start;
    int32_t input_end;
    float width;
    float baseline_y;
    float height;
    uint8_t clipped;
    /* Output flags from progpu_native_positioned_text_line_flags. */
    uint8_t reserved0;
    uint8_t reserved1;
    uint8_t reserved2;
} progpu_native_positioned_text_line;

/* PROGPU_CSHARP_STRUCT: Public.NativePositionedTextColumn */
typedef struct progpu_native_positioned_text_column {
    uint32_t glyph_start;
    uint32_t glyph_count;
    int32_t input_start;
    int32_t input_end;
    float height;
    float x;
    float width;
    uint8_t clipped;
    uint8_t reserved0;
    uint8_t reserved1;
    uint8_t reserved2;
} progpu_native_positioned_text_column;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextLayoutRequirements */
typedef struct progpu_native_text_layout_requirements {
    uint32_t struct_size;
    uint32_t glyph_capacity;
    uint32_t line_capacity;
    uint32_t scratch_alignment;
    uint32_t error_code;
    uint32_t reserved;
    uint64_t scratch_bytes;
} progpu_native_text_layout_requirements;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextLayoutResult */
typedef struct progpu_native_text_layout_result {
    uint32_t struct_size;
    uint32_t glyph_count;
    uint32_t line_count;
    uint32_t error_code;
    float content_width;
    float content_height;
    float measured_width;
    float measured_height;
    uint64_t scratch_bytes_used;
} progpu_native_text_layout_result;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextVerticalLayoutRequirements */
typedef struct progpu_native_text_vertical_layout_requirements {
    uint32_t struct_size;
    uint32_t glyph_capacity;
    uint32_t column_capacity;
    uint32_t scratch_alignment;
    uint32_t error_code;
    uint32_t reserved;
    uint64_t scratch_bytes;
} progpu_native_text_vertical_layout_requirements;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextVerticalLayoutResult */
typedef struct progpu_native_text_vertical_layout_result {
    uint32_t struct_size;
    uint32_t glyph_count;
    uint32_t column_count;
    uint32_t error_code;
    float content_width;
    float content_height;
    float measured_width;
    float measured_height;
    uint64_t scratch_bytes_used;
} progpu_native_text_vertical_layout_result;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextLineBreakRequirements */
typedef struct progpu_native_text_line_break_requirements {
    uint32_t struct_size;
    uint32_t break_capacity;
    uint32_t scratch_alignment;
    uint32_t error_code;
    uint64_t scratch_bytes;
} progpu_native_text_line_break_requirements;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextLineBreakResult */
typedef struct progpu_native_text_line_break_result {
    uint32_t struct_size;
    uint32_t break_count;
    uint32_t error_code;
    uint32_t reserved;
    uint64_t scratch_bytes_used;
} progpu_native_text_line_break_result;

/* Explicit original-source EDIT profile errors, not generic Unicode word stops.
 * Unsupported contexts remain errors; no partial or fallback inventory exists. */
enum {
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryNone */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_NONE = 0ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryInvalidEncoding */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_INVALID_ENCODING = 1ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryInputTooLarge */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_INPUT_TOO_LARGE = 2ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryAllocationFailure */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_ALLOCATION_FAILURE = 3ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryDependencyUnavailable */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_DEPENDENCY_UNAVAILABLE = 4ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryDependencyFailure */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_DEPENDENCY_FAILURE = 5ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryUnqualifiedBmpSymbolPolicy */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_UNQUALIFIED_BMP_SYMBOL_POLICY = 6ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryUnqualifiedJoinerPolicy */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_UNQUALIFIED_JOINER_POLICY = 7ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryUnqualifiedComplexScriptPolicy */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_UNQUALIFIED_COMPLEX_SCRIPT_POLICY = 8ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryUnqualifiedScriptItemTransitionPolicy */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_UNQUALIFIED_SCRIPT_ITEM_TRANSITION_POLICY = 9ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryInvalidParagraphLevel */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_INVALID_PARAGRAPH_LEVEL = 10ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryInvalidBuffer */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_INVALID_BUFFER = 11ULL,
    /* PROGPU_CSHARP_ULONG: EditWordBoundaryOutputTooSmall */
    PROGPU_NATIVE_EDIT_WORD_BOUNDARY_OUTPUT_TOO_SMALL = 12ULL
};

/* PROGPU_CSHARP_STRUCT: Public.NativeEditWordBoundaryResult */
typedef struct progpu_native_edit_word_boundary_result {
    /* PROGPU_CSHARP_TYPE: NativeRendererStatus */
    uint32_t status;
    /* PROGPU_CSHARP_TYPE: NativeEditWordBoundaryError */
    uint32_t error_code;
    uint32_t boundary_count;
    uint32_t leading_content_start;
} progpu_native_edit_word_boundary_result;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextBidiLevel */
typedef struct progpu_native_text_bidi_level {
    uint32_t input_index;
    uint16_t input_length;
    int8_t level;
    uint8_t reserved;
} progpu_native_text_bidi_level;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextBidiRequirements */
typedef struct progpu_native_text_bidi_requirements {
    uint32_t struct_size;
    uint32_t level_capacity;
    uint32_t scratch_alignment;
    uint32_t error_code;
    uint64_t scratch_bytes;
} progpu_native_text_bidi_requirements;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextBidiResult */
typedef struct progpu_native_text_bidi_result {
    uint32_t struct_size;
    uint32_t level_count;
    int32_t paragraph_level;
    uint32_t error_code;
    uint64_t scratch_bytes_used;
} progpu_native_text_bidi_result;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextLayoutOptions */
typedef struct progpu_native_text_layout_options {
    uint32_t struct_size;
    float scale;
    float maximum_width;
    float line_height;
    uint32_t maximum_lines;
    uint32_t direction;
    uint32_t trimming;
    uint32_t alignment;
    uint32_t ellipsis_glyph_id;
    float ellipsis_advance;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_text_layout_options;

typedef enum progpu_native_text_paragraph_stage {
    PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_NONE = 0,
    PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_BIDI = 1,
    PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_LINE_BREAK = 2,
    PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_SHAPING = 3,
    PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_CLUSTER_MAP = 4,
    PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_LAYOUT = 5
} progpu_native_text_paragraph_stage;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextParagraphRequirements */
typedef struct progpu_native_text_paragraph_requirements {
    uint32_t struct_size;
    uint32_t glyph_capacity;
    uint32_t line_capacity;
    uint32_t scratch_alignment;
    uint32_t error_code;
    uint32_t error_stage;
    uint64_t scratch_bytes;
} progpu_native_text_paragraph_requirements;

/* PROGPU_CSHARP_STRUCT: Public.NativeTextParagraphResult */
typedef struct progpu_native_text_paragraph_result {
    uint32_t struct_size;
    uint32_t glyph_count;
    uint32_t line_count;
    uint32_t shaped_glyph_count;
    int32_t paragraph_level;
    uint32_t error_code;
    uint32_t error_stage;
    uint32_t shaping_run_count;
    uint32_t cached_plan_count;
    uint32_t plan_build_count;
    float content_width;
    float content_height;
    float measured_width;
    float measured_height;
    uint64_t scratch_bytes_used;
} progpu_native_text_paragraph_result;

typedef enum progpu_native_texture_format {
    PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM = 1,
    PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM = 2,
    PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM_SRGB = 3,
    PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM_SRGB = 4,
    PROGPU_NATIVE_TEXTURE_FORMAT_RGBA16_FLOAT = 5,
    PROGPU_NATIVE_TEXTURE_FORMAT_RGB10A2_UNORM = 6
} progpu_native_texture_format;

typedef struct progpu_native_engine_info {
    uint32_t struct_size;
    uint32_t abi_version;
    uint32_t backend_abi;
    uint32_t reserved;
    uint64_t capabilities;
    char name[64];
} progpu_native_engine_info;

/*
 * Version-one semantic scene streams are little-endian, pointer-free blobs.
 * Every offset is absolute from the first header byte. Table strides permit
 * append-only record growth while the declared struct_size keeps readers from
 * interpreting a newer record layout as the version-one prefix.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneHeader */
typedef struct progpu_native_scene_header {
    uint32_t struct_size;
    uint32_t magic;
    uint32_t stream_version;
    uint32_t endian_marker;
    uint32_t flags;
    uint32_t total_size;
    uint64_t scene_id;
    uint64_t generation;
    uint32_t command_offset;
    uint32_t command_count;
    uint32_t command_stride;
    uint32_t resource_offset;
    uint32_t resource_count;
    uint32_t resource_stride;
    uint32_t arena_offset;
    uint32_t arena_size;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_header;

/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneResource */
typedef struct progpu_native_scene_resource {
    uint32_t struct_size;
    /* PROGPU_CSHARP_TYPE: NativeSceneResourceKind */
    uint32_t kind;
    /* PROGPU_CSHARP_TYPE: NativeSceneRecordFlags */
    uint32_t flags;
    uint32_t reserved;
    uint64_t resource_id;
    uint64_t generation;
    uint32_t payload_offset;
    uint32_t payload_size;
    uint32_t auxiliary_offset;
    uint32_t auxiliary_size;
} progpu_native_scene_resource;

/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneCommand */
typedef struct progpu_native_scene_command {
    uint32_t struct_size;
    /* PROGPU_CSHARP_TYPE: NativeSceneCommandKind */
    uint32_t kind;
    /* PROGPU_CSHARP_TYPE: NativeSceneRecordFlags */
    uint32_t flags;
    uint32_t reserved;
    uint64_t command_id;
    uint32_t state_index;
    uint32_t resource_index;
    uint32_t payload_offset;
    uint32_t payload_size;
    float bounds_x;
    float bounds_y;
    float bounds_width;
    float bounds_height;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_command;

/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneMetrics */
typedef struct progpu_native_scene_metrics {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t command_count;
    uint32_t resource_count;
    uint32_t draw_count;
    uint32_t maximum_stack_depth;
    /* PROGPU_CSHARP_TYPE: NativeSceneValidationError */
    uint32_t validation_error;
    uint32_t error_offset;
    uint64_t scene_id;
    uint64_t generation;
    uint64_t snapshot_bytes;
    uint64_t payload_bytes;
} progpu_native_scene_metrics;

/*
 * The device and queue are opaque handles from the exact WebGPU C ABI named by
 * backend_abi. The engine retains both handles until it is destroyed. A build
 * must reject any other ABI rather than reinterpret incompatible descriptors.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.EngineOptions */
typedef struct progpu_native_engine_options {
    uint32_t struct_size;
    uint32_t abi_version;
    uint32_t backend_abi;
    /* PROGPU_CSHARP_TYPE: NativeRendererTextureFormat */
    uint32_t target_format;
    uintptr_t device;
    uintptr_t queue;
    uint64_t flags;
} progpu_native_engine_options;

typedef enum progpu_native_engine_flag {
    /*
     * Rasterize cold monochrome glyph coverage with the intrinsic-SIMD CPU
     * implementation and upload it to the retained atlas.
     */
    /* PROGPU_CSHARP_ULONG: EngineGlyphIntrinsicSimdCpuFallback */
    PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK = 1ULL,
    /* Source-compatible name retained for clients built against ABI v3. */
    PROGPU_NATIVE_ENGINE_GLYPH_COMPUTE_FALLBACK =
        PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK,
    /*
     * Run the equivalent fragment shader directly against the retained R8
     * atlas. This is the automatic Parallels D3D12 fallback and stays on GPU.
     */
    /* PROGPU_CSHARP_ULONG: EngineGlyphRasterShaderFallback */
    PROGPU_NATIVE_ENGINE_GLYPH_RASTER_SHADER_FALLBACK = 2ULL,
    /* Explicit scalar CPU reference path for diagnostics and parity tests. */
    /* PROGPU_CSHARP_ULONG: EngineGlyphScalarCpuFallback */
    PROGPU_NATIVE_ENGINE_GLYPH_SCALAR_CPU_FALLBACK = 4ULL,
    /*
     * Reconstruct base-level nearest/linear image samples using 1/4 texel
     * loads in the canonical fragment shader. Fant preserves its bounded
     * 4x4 footprint using explicit bilinear taps (at most 64 texel loads).
     * No readback or extra pass.
     * Independent of glyph flags; immutable for the engine lifetime.
     * Raw C hosts select this after adapter qualification (Parallels D3D12
     * requires it). Zero preserves the native sampler on other adapters.
     * Does not replace cubic, mipmapped, anisotropic or effect samplers.
     */
    /* PROGPU_CSHARP_ULONG: EngineImageExplicitShaderSampling */
    PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING = 8ULL,
    /* Fail instead of using an explicit occupied-tile shader when a host
     * forces hardware sampling. Mutually exclusive with explicit sampling. */
    /* PROGPU_CSHARP_ULONG: EngineImageRequireNativeSampling */
    PROGPU_NATIVE_ENGINE_IMAGE_REQUIRE_NATIVE_SAMPLING = 16ULL,
    /* Explicit ordered collection/clip/family/merge GPU queries. Candidate
     * storage and dispatch limits are checked on the actual device; overflow
     * rejects the query before publishing any result. Zero keeps single-pass
     * queries until full platform/application qualification. No CPU fallback. */
    /* PROGPU_CSHARP_ULONG: EngineOrderedHitQueries */
    PROGPU_NATIVE_ENGINE_ORDERED_HIT_QUERIES = 32ULL,
    /* Renders groups that read nothing of their surroundings before the root pass, one page
     * of the size of the frame for each nesting depth, so that their number does not add
     * render passes. The pixels are those without the flag. */
    /* PROGPU_CSHARP_ULONG: EngineGroupsBeforeRootPass */
    PROGPU_NATIVE_ENGINE_GROUPS_BEFORE_ROOT_PASS = 64ULL,
    /* Skips per-record O(N) stream validation and full-stream content hashing when the host
     * guarantees structurally valid, monotonically advancing streams (e.g., in-process Rust
     * SceneBuilder). Header and table bounds remain checked on every update. */
    /* PROGPU_CSHARP_ULONG: EngineTrustedSceneStream */
    PROGPU_NATIVE_ENGINE_TRUSTED_SCENE_STREAM = 128ULL,
    /* Compact browser memory profile: starts glyph/path/clip atlases at 512x512
     * instead of 1024x1024 and keeps resident allocations tight for WASM/WebGPU. */
    /* PROGPU_CSHARP_ULONG: EngineMemoryProfileBrowser */
    PROGPU_NATIVE_ENGINE_MEMORY_PROFILE_BROWSER = 256ULL,
    /* Run all GPU rasterization and layer-effect passes through render/fragment
     * shaders (no compute passes, storage textures, or read-write storage buffers)
     * so the engine runs at full GPU quality on render-only backends like WebGL 2. */
    /* PROGPU_CSHARP_ULONG: EngineNoComputeRasterFallback */
    PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK = 512ULL
} progpu_native_engine_flag;

/*
 * Same-device image views are bound outside the immutable pointer-free scene
 * stream. Flags carries progpu_native_scene_external_image_role. The engine
 * retains each view until the complete table is replaced.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneExternalImageBinding */
typedef struct progpu_native_scene_external_image_binding {
    uint32_t struct_size;
    uint32_t flags;
    uint64_t resource_id;
    uint64_t generation;
    uintptr_t texture_view;
    uint32_t width;
    uint32_t height;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_external_image_binding;

typedef enum progpu_native_scene_external_image_role {
    PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY = 0,
    PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_CHROMA = 1,
    PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_MASK = 2
} progpu_native_scene_external_image_role;

/* PROGPU_CSHARP_STRUCT: NativeMethods.NativeColor */
typedef struct progpu_native_color {
    float r;
    float g;
    float b;
    float a;
} progpu_native_color;

typedef struct progpu_native_rect {
    float x;
    float y;
    float width;
    float height;
    progpu_native_color color;
} progpu_native_rect;

typedef enum progpu_native_primitive_kind {
    PROGPU_NATIVE_PRIMITIVE_RECTANGLE = 0,
    PROGPU_NATIVE_PRIMITIVE_ELLIPSE = 1,
    PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE = 2,
    /* The Gaussian-blurred coverage of a rounded rectangle (a drop shadow) in
     * closed form, in the analytic batch: x/y/width/height and corner_radius
     * describe the shadow's rounded rectangle (spread and offset applied), and
     * stroke_thickness is the standard deviation of the blur in local units
     * (finite and positive). Flags must be zero; the color is solid (a scene
     * brush must be solid). The quad extends three deviations beyond the
     * rectangle. Clipping the shadow out of its element is the caller's. */
    PROGPU_NATIVE_PRIMITIVE_SHADOW = 3
} progpu_native_primitive_kind;

enum {
    PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED = 1U << 0U,
    PROGPU_NATIVE_PRIMITIVE_FLAG_HAIRLINE = 1U << 1U,
    PROGPU_NATIVE_PRIMITIVE_FLAG_FIXED_DEVICE_STROKE = 1U << 2U,
    PROGPU_NATIVE_PRIMITIVE_START_CAP_SHIFT = 3U,
    PROGPU_NATIVE_PRIMITIVE_START_CAP_MASK = 3U << 3U,
    PROGPU_NATIVE_PRIMITIVE_END_CAP_SHIFT = 5U,
    PROGPU_NATIVE_PRIMITIVE_END_CAP_MASK = 3U << 5U,
    /* PATH_JOIN/MITER only: clip overflow without WPF reversal semantics. */
    PROGPU_NATIVE_PRIMITIVE_FLAG_CLIP_MITER_AT_LIMIT = 1U << 7U,
    /* Normal-width PATH_JOIN, joins 0..2: retain WPF clipping and reversal. */
    PROGPU_NATIVE_PRIMITIVE_FLAG_WPF_JOIN_SEMANTICS = 1U << 8U
};

typedef enum progpu_native_stroke_cap {
    PROGPU_NATIVE_STROKE_CAP_FLAT = 0,
    PROGPU_NATIVE_STROKE_CAP_SQUARE = 1,
    PROGPU_NATIVE_STROKE_CAP_ROUND = 2,
    PROGPU_NATIVE_STROKE_CAP_TRIANGLE = 3
} progpu_native_stroke_cap;

typedef enum progpu_native_stroke_join {
    PROGPU_NATIVE_STROKE_JOIN_MITER = 0,
    PROGPU_NATIVE_STROKE_JOIN_BEVEL = 1,
    PROGPU_NATIVE_STROKE_JOIN_ROUND = 2,
    /* Explicit bevel fallback at the miter limit, independent of WPF policy. */
    PROGPU_NATIVE_STROKE_JOIN_MITER_OR_BEVEL = 3
} progpu_native_stroke_join;

enum {
    PROGPU_NATIVE_POLYLINE_FLAG_EDGE_ALIASED = 1U << 0U,
    PROGPU_NATIVE_POLYLINE_FLAG_HAIRLINE = 1U << 1U,
    PROGPU_NATIVE_POLYLINE_FLAG_FIXED_DEVICE_STROKE = 1U << 2U,
    PROGPU_NATIVE_POLYLINE_START_CAP_SHIFT = 3U,
    PROGPU_NATIVE_POLYLINE_START_CAP_MASK = 3U << 3U,
    PROGPU_NATIVE_POLYLINE_END_CAP_SHIFT = 5U,
    PROGPU_NATIVE_POLYLINE_END_CAP_MASK = 3U << 5U,
    PROGPU_NATIVE_POLYLINE_JOIN_SHIFT = 7U,
    PROGPU_NATIVE_POLYLINE_JOIN_MASK = 3U << 7U,
    PROGPU_NATIVE_POLYLINE_FLAG_CLOSED = 1U << 9U,
    PROGPU_NATIVE_POLYLINE_FLAG_WPF_JOIN_SEMANTICS = 1U << 10U,
    /* MITER only; independent of the source's WPF reversal policy. */
    PROGPU_NATIVE_POLYLINE_FLAG_CLIP_MITER_AT_LIMIT = 1U << 11U
};

typedef enum progpu_native_geometry_primitive_kind {
    PROGPU_NATIVE_GEOMETRY_LINE = 0,
    PROGPU_NATIVE_GEOMETRY_TRIANGLE = 1,
    PROGPU_NATIVE_GEOMETRY_QUADRILATERAL = 2,
    PROGPU_NATIVE_GEOMETRY_QUADRATIC_BEZIER = 3,
    PROGPU_NATIVE_GEOMETRY_CUBIC_BEZIER = 4,
    /*
     * One periodic dot-grid quad. p0 is the local bounds origin and p1 is the
     * bounds extent. A zero stroke_thickness selects the legacy local-radius
     * form where p2 is phase and p3 is {scalar spacing, local radius}. A
     * positive stroke_thickness selects the affine fixed-device form. For a
     * dot grid p2 is zero and stroke_thickness is the physical-pixel radius.
     * For a line grid p2 is {1, major cadence in [1,100]} and
     * stroke_thickness is the minor physical-pixel width; major lines use
     * twice that width. p3 is rectangular local spacing in both forms. The
     * shared vector shader performs constant bounded work per covered fragment.
     */
    PROGPU_NATIVE_GEOMETRY_DOT_GRID = 5,
    /*
     * Exact retained elliptical-arc stroke. p0 is the local center, p1/p2 are
     * the already-resolved local ellipse axes, and p3 is
     * {theta1, delta-theta}. The ordinary conformal lane evaluates one
     * analytic GPU quad;
     * non-conformal local outlines are expanded once when the scene changes.
     */
    PROGPU_NATIVE_GEOMETRY_ARC = 6,
    /*
     * Connected-path adornments. PATH_CAP stores center/direction in p0/p1,
     * p2.x is one for a start cap, and the cap kind uses START_CAP_MASK.
     * PATH_JOIN stores point/incoming/outgoing in p0/p1/p2, p3.x is the miter
     * limit, and the join kind uses START_CAP_MASK (the enum values coincide).
     */
    PROGPU_NATIVE_GEOMETRY_PATH_CAP = 7,
    PROGPU_NATIVE_GEOMETRY_PATH_JOIN = 8,
    /*
     * A filled or centered-stroked rectangle with four independent circular
     * corner radii. p0 is {x, y}, p1 is {width, height}, p2 is
     * {radius_top_left, radius_top_right}, and p3 is
     * {radius_bottom_right, radius_bottom_left}. A zero stroke_thickness
     * selects a fill; a positive value selects a centered local stroke. Only
     * PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED is permitted in flags.
     */
    PROGPU_NATIVE_GEOMETRY_ROUNDED_RECTANGLE = 9
} progpu_native_geometry_primitive_kind;

typedef struct progpu_native_point {
    float x;
    float y;
} progpu_native_point;

/*
 * System.Numerics-compatible row-vector affine transform:
 * x' = x*m11 + y*m21 + m31; y' = x*m12 + y*m22 + m32.
 */
typedef struct progpu_native_affine_2d {
    float m11;
    float m12;
    float m21;
    float m22;
    float m31;
    float m32;
} progpu_native_affine_2d;

typedef struct progpu_native_image_rect {
    float x;
    float y;
    float width;
    float height;
} progpu_native_image_rect;

/*
 * Pointer-free semantic draw state. Transform and opacity are absolute for
 * the state resource: a SAVE command carrying this state makes it current
 * until its matching RESTORE, while a draw command carrying it overrides the
 * current state for that draw only. The clip rectangle is expressed in
 * logical target coordinates and is enabled by
 * PROGPU_NATIVE_SCENE_STATE_CLIP_RECT. When
 * PROGPU_NATIVE_SCENE_STATE_MASK is set, mask_resource_index references a
 * preceding LAYER_MASK resource and coverage is applied independently to each
 * draw. The index must be zero when the flag is absent. Reserved fields must
 * remain zero. When PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET is set,
 * guideline_resource_index references a preceding GUIDELINE_SET resource.
 */
typedef struct progpu_native_scene_state {
    uint32_t struct_size;
    uint32_t flags;
    progpu_native_affine_2d transform;
    float opacity;
    uint32_t reserved;
    progpu_native_image_rect clip_rect;
    uint32_t mask_resource_index;
    uint32_t guideline_resource_index;
} progpu_native_scene_state;

/*
 * Prefix of one immutable static WPF/MIL guideline resource. The prefix is
 * followed by guideline_x_count doubles and then guideline_y_count doubles.
 * With flags zero, version one accepts at most one coordinate on each axis:
 * that exact uniform-offset subset works for every semantic draw family. With
 * GUIDELINE_COMPOSITE_ONLY, at least one axis has multiple sorted coordinates
 * and the State may be referenced only by a CACHE_LOCAL_SPACE composite. The
 * executor applies WPF nearest-guide snapping independently to the retained
 * page's four vertices. With GUIDELINE_PER_POINT, at least one axis has
 * multiple sorted coordinates and ordinary supported draw geometry is first
 * transformed to target space, then each path point/control point is snapped
 * to the nearest guide's WPF pixel offset. The multi-guide flags are mutually
 * exclusive. With GUIDELINE_EXPLICIT_OFFSETS, an equally sized X/Y offset
 * array follows both coordinate arrays and replaces grid-derived offsets;
 * offsets are expressed in physical device pixels.
 */
typedef struct progpu_native_scene_guideline_set {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t guideline_x_count;
    uint32_t guideline_y_count;
} progpu_native_scene_guideline_set;

/*
 * Pointer-free semantic isolated-layer descriptor stored directly in one
 * PUSH_LAYER command payload. Bounds are logical target coordinates and are
 * enabled by PROGPU_NATIVE_SCENE_LAYER_BOUNDS; an absent bound means the full
 * target. Opacity and blend mode are applied once when the layer is restored.
 * Mask/effect indices are optional typed resource-table references. A mask
 * references PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK and an effect references
 * PROGPU_NATIVE_SCENE_RESOURCE_EFFECT_CHAIN; NO_INDEX disables each feature.
 * Revisions are caller-owned retained identities; zero disables reuse hints.
 * With LAYER_CACHE_CONTENT, composite_revision is the stable cache-owner
 * identity and content_revision is the subtree pixel version. Both must be
 * nonzero. With LAYER_CACHE_LOCAL_SPACE, bounds describe the zero-origin
 * raster-page extent and reserved0 is a preceding transform/clip/guideline
 * PROGPU_NATIVE_SCENE_RESOURCE_STATE used to place the cached quad in its
 * parent target. Its optional mask_resource_index is applied to the cached
 * quad during that composite and does not participate in retained content
 * reuse; effects remain unsupported on local cached layers. LAYER_CACHE_NEAREST
 * selects nearest-neighbor sampling for that local cached quad. LAYER_CACHE_FANT
 * selects a bounded area-prefilter reconstruction for WPF Fant/HighQuality
 * minification and normal linear reconstruction otherwise. Both sampling flags
 * are invalid without LAYER_CACHE_LOCAL_SPACE and are mutually exclusive.
 * LAYER_COMPOSITE_STATE applies the identity-transform, clip-only State in
 * reserved0 while restoring any materialized non-local layer. It is used for
 * final-output clipping after effects without clipping their sampled input.
 * The 64-byte version-one record remains unchanged.
 */
/*
 * CACHE_TILE restores the occupied local page over the TILE_COMPOSITE output
 * rectangle in parent logical target coordinates. reserved0 remains the final
 * clip-only composite state; reserved1 is the tile-composite resource index.
 * The tile mapping is output-only state, not captured content identity.
 */
typedef struct progpu_native_scene_layer {
    uint32_t struct_size;
    uint32_t flags;
    progpu_native_image_rect bounds;
    float opacity;
    uint32_t blend_mode;
    uint32_t mask_resource_index;
    uint32_t effect_resource_index;
    uint64_t content_revision;
    uint64_t composite_revision;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_layer;

/* Zero-origin premultiplied page; inverse mapping yields normalized tile UVs.
 * No pointers, texture ownership or source data cross this 64-byte record.
 * Address modes use progpu_native_image_address_mode; the containing layer's
 * CACHE_NEAREST/CACHE_FANT flags select nearest/Fant, otherwise linear. */
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneTileComposite */
typedef struct progpu_native_scene_tile_composite {
    uint32_t struct_size;
    uint32_t address_u;
    uint32_t address_v;
    uint32_t reserved;
    float output_x;
    float output_y;
    float output_width;
    float output_height;
    float m11;
    float m12;
    float m21;
    float m22;
    float m31;
    float m32;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_tile_composite;

/* Zero-origin premultiplied local layer composited through a 3x3 projective
 * homography from local logical coordinates (x, y, 1) to parent logical target
 * coordinates (x'/w, y'/w), where:
 *   x' = x * m11 + y * m21 + m31
 *   y' = x * m12 + y * m22 + m32
 *   w  = x * m13 + y * m23 + m33
 * Clipped against the front half-plane before perspective division; sampling
 * selects NEAREST, LINEAR, or FANT. No pointers or texture ownership cross
 * this 56-byte record. */
typedef struct progpu_native_scene_perspective_composite {
    uint32_t struct_size;
    uint32_t sampling;
    uint32_t flags;
    uint32_t reserved;
    float m11;
    float m12;
    float m13;
    float m21;
    float m22;
    float m23;
    float m31;
    float m32;
    float m33;
    uint32_t reserved0;
} progpu_native_scene_perspective_composite;

/*
 * Pointer-free semantic layer mask. The first additive kind is an analytic
 * rounded rectangle in logical target coordinates. The transform maps mask
 * local coordinates to logical target coordinates; radii are normalized by
 * the executor using the same bounded CSS side-fit rule as common masks.
 * Resource generation is the immutable retained identity. Reserved fields stay
 * zero. Flags zero retains the original SDF coverage. AXIS_CLIP_AREA requires
 * identity source transform, zero radii and unit opacity; actual presentation
 * supplies the physical pixel frame for exact rectangular pixel coverage.
 */
typedef struct progpu_native_scene_layer_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t reserved;
    progpu_native_image_rect bounds;
    progpu_native_affine_2d transform;
    float corner_radii_x[4];
    float corner_radii_y[4];
    float opacity;
    uint32_t reserved0;
    uint32_t reserved1;
    uint32_t reserved2;
} progpu_native_scene_layer_mask;

/*
 * Pointer-free retained R8 coverage mask metadata. The auxiliary resource
 * span owns the row-strided coverage bytes. Bounds are mask-local logical
 * coordinates and transform maps those coordinates into logical target
 * coordinates. The executor inverts that affine once when compiling the
 * immutable replay span; rotation, anisotropic scale, and shear therefore do
 * not require a CPU resample. Sampling accepts nearest or linear only.
 */
typedef struct progpu_native_scene_layer_coverage_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t width;
    uint32_t height;
    uint32_t row_bytes;
    uint32_t sampling;
    uint32_t reserved0;
    progpu_native_image_rect bounds;
    progpu_native_affine_2d transform;
    float opacity;
    uint32_t reserved1;
} progpu_native_scene_layer_coverage_mask;

/*
 * Pointer-free fixed-capacity intersection of two to four analytic masks.
 * Each active entry is a canonical rounded-rectangle record; unused trailing
 * entries are all-zero. The bounded representation keeps validation, upload,
 * shader evaluation, and replay storage O(1) without an auxiliary allocation.
 */
typedef struct progpu_native_scene_layer_mask_chain {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t mask_count;
    progpu_native_scene_layer_mask masks[PROGPU_NATIVE_SCENE_MAX_ANALYTIC_MASKS];
} progpu_native_scene_layer_mask_chain;

/*
 * Pointer-free retained vector-mask prefix. The auxiliary span contains
 * path_count progpu_native_scene_clip_path records followed immediately by
 * segment_count progpu_native_path_segment records and boolean_node_count
 * progpu_native_scene_path_boolean_node records. All counts and referenced
 * ranges are bounded and validated before native GPU allocation. Ordered clip
 * paths are composed from an initially full mask. A path with a boolean
 * program evaluates that canonical postfix program inside the shared
 * PathRasterizer.wgsl pass before ClipCompose.wgsl applies the outer path.
 */
typedef struct progpu_native_scene_layer_vector_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t path_count;
    uint32_t segment_count;
    float opacity;
    uint32_t boolean_node_count;
    uint32_t reserved1;
} progpu_native_scene_layer_vector_mask;

/*
 * Version-one upload-backed or external image command payload. Sampling values
 * cover the complete ProGPU.Scene.TextureSamplingMode contract. max_anisotropy is canonical
 * one except for LINEAR_MIPMAP, where values two through sixteen select the
 * matching WebGPU anisotropic sampler. Legacy zero is accepted as one.
 */
typedef struct progpu_native_scene_image_draw {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t image_width;
    uint32_t image_height;
    uint32_t row_bytes;
    uint32_t sampling;
    progpu_native_image_rect source_rect;
    progpu_native_image_rect destination_rect;
    progpu_native_affine_2d transform;
    float opacity;
    uint32_t max_anisotropy;
} progpu_native_scene_image_draw;

/*
 * Optional bounded patch suffix selected by
 * PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH. The header is followed by exactly
 * patch_count fixed-width records. Each record is compiled to one quad while
 * the complete suffix remains one retained image command and one GPU draw.
 */
typedef struct progpu_native_scene_image_patch_batch {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t patch_count;
    uint32_t reserved;
} progpu_native_scene_image_patch_batch;

typedef struct progpu_native_scene_image_patch {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t color_blend_mode;
    uint32_t flags;
    progpu_native_image_rect source_rect;
    progpu_native_image_rect destination_rect;
    progpu_native_affine_2d transform;
    float color[4];
} progpu_native_scene_image_patch;

/*
 * IMAGE_PICTURE resource payload; auxiliary bytes own a complete nested scene.
 * Width/height are physical pixels, dpi_scale is uniform, clear_color is straight
 * RGBA. Rasterization produces a premultiplied image without CPU pixel readback.
 * With PRESENTATION, exactly one progpu_native_scene_presentation follows this
 * unchanged descriptor. It owns both original DPI scales and the complete pixel
 * viewport (origin zero, extent equal to width/height); neither axis is inferred
 * from dpi_scale. Without it the original uniform payload is unchanged. Unknown
 * flags, extra/missing bytes and nonzero reserved words are invalid.
 * Image draws must match these dimensions
 * and use width * 4 row bytes and premultiplied-alpha sampling.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.ScenePictureImage */
typedef struct progpu_native_scene_picture_image {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uint32_t reserved[3];
    progpu_native_color clear_color;
} progpu_native_scene_picture_image;

/*
 * Optional suffix required by semantic image draws whose sampling mode is
 * CUBIC. The B/C parameters feed the production Texture.wgsl fixed 4x4
 * Mitchell-Netravali kernel. Other sampling modes must not carry this suffix.
 */
typedef struct progpu_native_scene_image_sampling_options {
    uint32_t struct_size;
    uint32_t flags;
    float cubic_b;
    float cubic_c;
} progpu_native_scene_image_sampling_options;

/*
 * Optional exact suffix selected by PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX.
 * Rows and offset form a 4x5 affine transform over straight RGBA. The optional
 * luminance flag converts the transformed straight RGB to transparent black
 * with luminance times source alpha in alpha. The two reserved words preserve
 * 16-byte GPU-uniform alignment.
 */
typedef struct progpu_native_scene_image_color_matrix {
    uint32_t struct_size;
    uint32_t flags;
    float red[4];
    float green[4];
    float blue[4];
    float alpha[4];
    float offset[4];
    uint32_t reserved[2];
} progpu_native_scene_image_color_matrix;

/*
 * Optional exact suffix selected by PROGPU_NATIVE_SCENE_IMAGE_EFFECT. The
 * first 288 bytes match the production ImageEffect.wgsl uniform layout; the
 * trailing 16-byte contract footer keeps validation metadata out of the GPU
 * hot path. This additive version supports one RGB source, fused color
 * operations, luminance-to-alpha, spherical projection, role-keyed planar YUV
 * and texture-mask resources, and shared filterable or Tier-1 unfilterable
 * Gaussian prepasses.
 */
typedef enum progpu_native_scene_image_effect_flags {
    PROGPU_NATIVE_SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR = 1U << 0
} progpu_native_scene_image_effect_flags;

typedef struct progpu_native_scene_image_effect {
    float color_matrix_red[4];
    float color_matrix_green[4];
    float color_matrix_blue[4];
    float color_matrix_alpha[4];
    float color_matrix_offset[4];
    float effects0[4];
    float effects1[4];
    float texture0[4];
    float flags0[4];
    float yuv_range[4];
    float yuv_red[4];
    float yuv_green[4];
    float yuv_blue[4];
    float spherical0[4];
    float spherical_uv_rect[4];
    float spherical_rotation0[4];
    float spherical_rotation1[4];
    float spherical_rotation2[4];
    uint32_t struct_size;
    uint32_t flags;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_image_effect;

/*
 * Exact pointer-free storage layout consumed by production Vector.wgsl.
 * A brush-table resource stores one or more of these records in payload and
 * its optional auxiliary span stores exact gradient-stop records. StopOffset
 * is local to that resource. The semantic compiler packs referenced brushes
 * and stops into one retained scene-wide GPU page and rewrites indices once.
 *
 * The native semantic lane accepts solid, linear, radial, hatch, cross-hatch,
 * two-point conical, sweep, and Perlin-noise brushes. Perlin overloads StartPoint/EndPoint/Center
 * as base frequency, stitch period, and tile size; Radius is the normalized
 * seed, StopCount is the bounded octave count, and SpreadMethod 0/1 selects
 * fractal/turbulence noise. Interpolation 0 selects the bounded hash fallback;
 * interpolation 1 references exactly 512 packed permutation/gradient records
 * at StopOffset. Hatch kinds use Radius as angle and Center as spacing/thickness.
 * Hatch-pattern-set uses Radius as thickness, SpreadMethod as family count,
 * Color[0] as color, and four auxiliary records per family. The records carry
 * base/tangent/spacing, row tangent shift/dash period/dash count, and the six
 * signed PAT dash values. Reserved record fields remain zero.
 */
typedef struct progpu_native_scene_brush {
    uint32_t type;
    float opacity;
    progpu_native_point start_point;
    progpu_native_point end_point;
    progpu_native_point center;
    float radius;
    uint32_t stop_count;
    float radius_y;
    uint32_t spread_method;
    uint32_t color_interpolation_mode;
    uint32_t stop_offset;
    uint32_t reserved0;
    uint32_t reserved1;
    progpu_native_color colors[8];
    float offsets0[4];
    float offsets1[4];
    float coordinate_transform0[4];
    float coordinate_transform1[4];
} progpu_native_scene_brush;

typedef struct progpu_native_scene_gradient_stop {
    progpu_native_color color;
    float offset;
    uint32_t reserved0;
    uint32_t reserved1;
    uint32_t reserved2;
} progpu_native_scene_gradient_stop;

/*
 * Pointer-free retained brush opacity mask. Bounds are mask-local logical
 * coordinates and transform maps them into logical target coordinates. The
 * embedded 256-byte brush is the exact canonical Vector.wgsl material record;
 * StopOffset is resource-local and must be zero. The auxiliary span contains
 * exactly gradient_stop_count progpu_native_scene_gradient_stop records.
 * The executor rasterizes the rectangle into an R8 texture entirely on the
 * GPU through the shared fs_mask_unmasked shader and retains that texture for
 * stable replay. All flags and reserved fields remain zero.
 */
typedef struct progpu_native_scene_layer_brush_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t gradient_stop_count;
    progpu_native_image_rect bounds;
    progpu_native_affine_2d transform;
    float opacity;
    uint32_t reserved0;
    progpu_native_scene_brush brush;
} progpu_native_scene_layer_brush_mask;

/*
 * Pointer-free retained stroked-geometry opacity mask. PrimitiveOffset and
 * PrimitiveCount address progpu_native_geometry_primitive records in the
 * owning resource auxiliary arena. Bounds/transform retain the caller mask
 * storage boundary; the embedded canonical brush and its shared stop range
 * preserve the exact pen material. The executor expands the proven geometry
 * primitives and rasterizes their alpha through production Vector.wgsl.
 */
typedef struct progpu_native_scene_layer_geometry_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t primitive_offset;
    uint32_t primitive_count;
    uint32_t gradient_stop_count;
    uint32_t reserved0;
    uint32_t reserved1;
    progpu_native_image_rect bounds;
    progpu_native_affine_2d transform;
    float opacity;
    uint32_t reserved2;
    progpu_native_scene_brush brush;
} progpu_native_scene_layer_geometry_mask;

/*
 * Pointer-free retained picture opacity mask. The stream range addresses one
 * complete nested semantic scene in the owning resource's picture-stream
 * auxiliary arena. The nested stream is independently versioned, bounded,
 * and validated before any child GPU engine or texture is created. Bounds and
 * transform preserve the managed PushOpacityMask picture provenance. With
 * PROGPU_NATIVE_SCENE_PICTURE_MASK_SOURCE_EXTENT, bounds describe the source
 * scene's logical extent, transform maps that extent into target logical
 * coordinates, and reserved0/reserved1 carry the source pixel width/height.
 * Otherwise the nested scene already carries the composed root transform and
 * bounded clip.
 */
typedef struct progpu_native_scene_layer_picture_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t stream_offset;
    uint32_t stream_size;
    uint32_t reserved0;
    progpu_native_image_rect bounds;
    progpu_native_affine_2d transform;
    float opacity;
    uint32_t reserved1;
} progpu_native_scene_layer_picture_mask;

/*
 * Pointer-free retained intersection of arbitrary GPU-generated masks. The
 * auxiliary span contains brush_mask_count brush-mask records, followed by
 * geometry_mask_count geometry-mask records, geometry_primitive_count
 * geometry primitives, picture_mask_count picture-mask records,
 * picture_stream_bytes bytes of nested semantic streams, path_count clip
 * paths, segment_count path segments, boolean_node_count postfix nodes, and
 * gradient_stop_count shared gradient records. A non-empty vector range
 * contributes one component; each brush, geometry, or picture record
 * contributes one component. Primitive, stream, and stop offsets address
 * their shared resource-local spans.
 * The executor evaluates every component on the GPU and multiplies their R8
 * coverage through the canonical ClipCompose.wgsl program. All fields remain
 * fixed-width on wasm32 and native hosts.
 */
typedef struct progpu_native_scene_layer_composite_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t component_count;
    uint32_t brush_mask_count;
    uint32_t path_count;
    uint32_t segment_count;
    uint32_t boolean_node_count;
    uint32_t gradient_stop_count;
    float opacity;
    uint32_t geometry_mask_count;
    uint32_t geometry_primitive_count;
    uint32_t picture_mask_count;
    uint32_t picture_stream_bytes;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_layer_composite_mask;

/*
 * Optional DRAW_ANALYTIC/DRAW_PATH command payload prefix. Exactly
 * brush_count uint32 indices follow this header in the same payload span.
 * Each index addresses the named brush-table resource and corresponds to one
 * primitive/path record in source order. The compact map permits one retained
 * brush to be reused by an arbitrary number of records without duplicating a
 * 256-byte GPU brush. Reserved fields must remain zero.
 */
typedef struct progpu_native_scene_draw_brushes {
    uint32_t struct_size;
    uint32_t brush_resource_index;
    uint32_t brush_count;
    uint32_t reserved;
} progpu_native_scene_draw_brushes;

/* Exact retained storage layout consumed by production Text.wgsl. */
typedef struct progpu_native_scene_text_style {
    progpu_native_color color;
    uint32_t text_rendering_mode;
    /*
     * 0 legacy; 1..13 explicit GDI+ grayscale contrast 0..12; 14..78 the
     * exponent e = 0.5 + (value - 14) / 32 of alpha = 1 - (1 - coverage)^e,
     * for callers that match a measured text weight.
     */
    uint32_t coverage_transfer;
    uint32_t reserved1;
    uint32_t reserved2;
} progpu_native_scene_text_style;

/*
 * Optional styled DRAW_GLYPH_RUN payload. Exactly glyph_count positioned-glyph
 * records follow this prefix. Legacy glyph commands remain a raw glyph array;
 * this form is selected by PROGPU_NATIVE_SCENE_GLYPH_STYLED.
 */
typedef struct progpu_native_scene_glyph_draw {
    uint32_t struct_size;
    uint32_t style_resource_index;
    uint32_t style_index;
    uint32_t glyph_count;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_glyph_draw;

/* Independent outline integration model. This enum is not interchangeable with
 * DWRITE_RENDERING_MODE or the ordinary semantic text rendering mode. */
typedef enum progpu_native_rgb_glyph_filter {
    PROGPU_NATIVE_RGB_GLYPH_FULL_PIXEL_BOX_8X8 = 1,
    /* The full-pixel box of a channel, 208/256, with those of the subpixels on
     * either side, 24/256 each: over subpixels the five taps of the default LCD
     * filter (8, 77, 86, 77, 8)/256 to within one part in 256. Colour fringes are
     * lower than with the box alone. */
    PROGPU_NATIVE_RGB_GLYPH_FIR5_8X8 = 2
} progpu_native_rgb_glyph_filter;

/* DRAW_RGB_GLYPH_RUN prefix followed by glyph_count scene_rgb_glyph_tile records.
 * The command's existing GLYPH_RUN resource owns original outline/segment bytes.
 * Fixed physical tiles retain their original DPI generation. The renderer must
 * prove the actual target is opaque; this descriptor cannot assert that fact.
 * Initial explicit policy: gamma=1, contrast=0, level=1, flat/RGB/BGR geometry.
 * coverage_transfer is 0, or 14..78: the exponent of a text style's transfer
 * (progpu_native_scene_text_style), applied to each channel's coverage.
 * Reserved values and unknown models reject, never select a scalar fallback. */
typedef struct progpu_native_scene_rgb_glyph_draw {
    uint32_t struct_size;
    uint32_t glyph_count;
    uint32_t filter_model;
    uint32_t pixel_geometry;
    float gamma;
    float enhanced_contrast;
    float cleartype_level;
    float dpi_scale;
    uint32_t coverage_transfer;
    uint32_t reserved1;
} progpu_native_scene_rgb_glyph_draw;

/* Target origin and extent are physical pixels, sampling coordinates are the
 * original outline raster frame. Source order and straight foreground RGBA are
 * independent for every occurrence, including repeated outline indices. The
 * source unit-basis state may add integral physical translation at exactly this
 * DPI; target viewport/layer origin and source opacity/rectangle clip still apply.
 * Original retained per-draw masks multiply each channel's coverage independently.
 * Nonunit/fractional mappings and unknown target opacity reject. */
typedef struct progpu_native_scene_rgb_glyph_tile {
    uint32_t outline_index;
    uint32_t width;
    uint32_t height;
    uint32_t reserved;
    float x_start;
    float y_start;
    float scale;
    float subpixel_x;
    int32_t target_x;
    int32_t target_y;
    progpu_native_color foreground;
} progpu_native_scene_rgb_glyph_tile;

/* DRAW_SOURCE_COVERAGE uses the existing VERTEX_MESH resource with physical
 * positions, independent original target-DIP paint coordinates and binary vertex
 * coverage. Its payload is the usual draw_brushes prefix and exact mesh brush
 * indices followed by this versioned frame. Ordinary meshes remain unchanged.
 * Replay retains this DPI and full source viewport; only integral physical state
 * translation is admitted. Clipped/degenerate triangle admission is explicit.
 * DRAW_SOURCE_PATH uses PATH_BATCH with closed physical line contours, identity
 * path transforms, 8x8 coverage, white color and the same exact frame suffix.
 * It retains independent target-DIP paint and rejects changed presentation. */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneSourceCoverageFrame */
typedef struct progpu_native_scene_source_coverage_frame {
    uint32_t struct_size;
    uint32_t version;
    float dpi_scale_x;
    float dpi_scale_y;
    uint32_t pixel_width;
    uint32_t pixel_height;
    uint32_t flags;
    uint32_t reserved;
} progpu_native_scene_source_coverage_frame;

/* Dedicated direct glyph-paint GPU ABI. Legacy glyph/style records do not
 * consume this record. Texture mode is the original managed texture enum
 * (linear=0, nearest=1, cubic=2, then modes3..9), encoded in flags bits8..15.
 * Every other flag/reserved bit must remain zero. */
enum {
    PROGPU_NATIVE_SCENE_GLYPH_PAINT_MATERIAL = 0U,
    PROGPU_NATIVE_SCENE_GLYPH_PAINT_TEXTURE = 1U,
    PROGPU_NATIVE_SCENE_GLYPH_PAINT_PREMULTIPLIED = 1U,
    PROGPU_NATIVE_SCENE_GLYPH_PAINT_BOUNDED = 2U,
    PROGPU_NATIVE_SCENE_GLYPH_PAINT_CUBIC = 4U,
    PROGPU_NATIVE_SCENE_GLYPH_PAINT_SAMPLING_SHIFT = 8U,
    PROGPU_NATIVE_SCENE_GLYPH_PAINT_SAMPLING_MASK = 0xFF00U
};

typedef struct progpu_native_scene_glyph_paint {
    uint32_t kind;
    uint32_t brush_index;
    uint32_t flags;
    uint32_t coverage_transfer;
    float source_offset_opacity[4];
    float uv_bounds[4];
    float texture_quad01[4];
    float texture_quad23[4];
    float sampling[4];
} progpu_native_scene_glyph_paint;

/* Additive DRAW_PAINTED_GLYPH_RUN only: prefix, one exact glyph-paint record,
 * then glyph_count original positioned records. Material references a brush
 * table/local index; texture references an original external IMAGE/index0.
 * Paint index remapping never changes original occurrence order or geometry. */
typedef struct progpu_native_scene_painted_glyph_draw {
    uint32_t struct_size;
    uint32_t glyph_count;
    uint32_t paint_resource_index;
    uint32_t paint_index;
    uint32_t rendering_mode;
    uint32_t reserved0;
    uint32_t reserved1;
    uint32_t reserved2;
} progpu_native_scene_painted_glyph_draw;

/*
 * Semantic path/glyph resource records use fixed 64-bit arena indices rather
 * than host-sized size_t. Current 64-bit native packages consume these
 * records zero-copy; wasm32 translates the fixed prefix while preserving the
 * same version-one byte stream. Path segment ranges are resource-local and
 * may share or overlap an earlier densely covered range, allowing repeated
 * transformed instances to retain one immutable outline. Boolean-program
 * ranges remain canonical, contiguous, and independently bounded.
 */
typedef struct progpu_native_scene_path_fill {
    uint64_t segment_offset;
    uint64_t segment_count;
    /* Optional resource-local canonical postfix program; zero count means a
       conventional single-path fill and requires a zero offset. */
    uint64_t boolean_node_offset;
    uint64_t boolean_node_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    progpu_native_color color;
    progpu_native_affine_2d transform;
    uint32_t fill_rule;
    /* Low byte: 1/4/8 samples. High bits: 0 legacy, 1..13 grayscale
     * contrast 0..12; explicit transfer requires grid 4/8. Clip fields differ. */
    uint32_t sample_grid;
} progpu_native_scene_path_fill;

typedef struct progpu_native_scene_glyph_outline {
    uint64_t segment_offset;
    uint64_t segment_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    float raster_scale;
    float subpixel_x;
} progpu_native_scene_glyph_outline;

/*
 * The name of one glyph outline registered with an engine. face is chosen by
 * the caller and names one font face with its variation coordinates; a face
 * number released with progpu_native_engine_release_glyph_face is not accepted
 * again by that engine. variant separates outlines of one glyph that differ in
 * content (a weight step, a shear).
 */
typedef struct progpu_native_glyph_outline_key {
    uint64_t face;
    uint32_t glyph;
    uint32_t variant;
} progpu_native_glyph_outline_key;

/*
 * One outline of a registration: its key, its segments in the segment array of
 * the call and its bounds, in the units of progpu_native_scene_glyph_outline.
 * Only vector outlines are registered (every segment has pad0 zero).
 */
typedef struct progpu_native_registered_glyph_outline {
    progpu_native_glyph_outline_key key;
    uint64_t segment_offset;
    uint64_t segment_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
} progpu_native_registered_glyph_outline;

/*
 * One entry of a glyph resource with PROGPU_NATIVE_SCENE_GLYPH_OUTLINE_KEYS:
 * a registered outline at a raster scale and a horizontal subpixel phase
 * (0, 0.25, 0.5 or 0.75). A positioned glyph's outline_index selects an entry
 * of the table. The frame carries no outline bytes for it.
 */
typedef struct progpu_native_scene_glyph_key {
    progpu_native_glyph_outline_key outline;
    float raster_scale;
    float subpixel_x;
} progpu_native_scene_glyph_key;

/*
 * One decoded straight-alpha RGBA8 color-glyph bitmap. pixel_offset is
 * relative to the owning glyph resource's auxiliary byte span. Font parsing,
 * shaping, and image decoding stay outside the native renderer; C++ only
 * validates, packs, uploads, and replays the decoded pixels.
 */
typedef struct progpu_native_scene_color_glyph_bitmap {
    uint64_t pixel_offset;
    uint32_t width;
    uint32_t height;
    uint32_t row_bytes;
    uint32_t reserved0;
    float bear_x;
    float bear_y;
    float render_width;
    float render_height;
    uint32_t reserved1;
    uint32_t reserved2;
} progpu_native_scene_color_glyph_bitmap;

typedef enum progpu_native_scene_frame_flags {
    PROGPU_NATIVE_SCENE_FRAME_NONE = 0,
    /* Load the existing target contents instead of clearing the attachment.
     * Damage replay does not clear the damaged area; callers requesting an
     * incremental repaint must ensure replay overwrites it opaquely before
     * translucent/blended content, or request a full cleared frame. */
    PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET = 1U << 0U,
    /* Restrict flat semantic replay to the logical-coordinate damage rect. */
    PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT = 1U << 1U,
    /* Explicit presentation suffix. Unsupported mappings must fail closed;
     * the legacy dpi_scale field never substitutes for either axis. */
    /* PROGPU_CSHARP_ULONG: SceneFramePresentationFlag */
    PROGPU_NATIVE_SCENE_FRAME_PRESENTATION = 4ULL,
    /* Measure owner-thread CPU work inside native scene rendering. This is
     * opt-in, requires the complete extended metrics structure, and does not
     * claim GPU completion or device residency. */
    /* PROGPU_CSHARP_ULONG: SceneFrameCpuStagesFlag */
    PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES = 8ULL,
    /* Caller has already spatially pre-culled the scene stream to the damage
     * band. The engine still applies exact hardware band scissors while
     * skipping redundant out-of-band command culling. Requires
     * PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT. */
    /* PROGPU_CSHARP_ULONG: SceneFrameBandPreculledFlag */
    PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED = 16ULL
} progpu_native_scene_frame_flags;

#define PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT_AVAILABLE 1
#define PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED_AVAILABLE 1

/* Physical viewport inside the target; scene coordinates remain logical DIPs.
 * Device position = viewport origin + logical position * per-axis scale.
 * Extents are positive, wholly inside the target, with finite positive scales.
 * The viewport clips presentation, not the retained scene's logical geometry.
 * reserved must be zero. This descriptor owns no surface or resource lifetime.
 * Availability of this record does not imply renderer support for every mapping.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.ScenePresentation */
typedef struct progpu_native_scene_presentation {
    uint32_t struct_size;
    uint32_t viewport_x;
    uint32_t viewport_y;
    uint32_t viewport_width;
    uint32_t viewport_height;
    float dpi_scale_x;
    float dpi_scale_y;
    uint32_t reserved;
} progpu_native_scene_presentation;

/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneFrame */
typedef struct progpu_native_scene_frame {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uintptr_t target_view;
    progpu_native_color clear_color;
    uint64_t scene_id;
    uint64_t generation;
    uint32_t flags;
    float damage_x;
    float damage_y;
    float damage_width;
    float damage_height;
    /* Read only with PRESENTATION and a complete extended descriptor. */
    progpu_native_scene_presentation presentation;
} progpu_native_scene_frame;

/* The CPU stage suffix is populated only with CAPTURE_CPU_STAGES. Its total
 * begins after frame identity admission and includes metrics publication.
 * Values are owner-thread CPU durations, never GPU execution or residency. */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneFrameMetrics */
typedef struct progpu_native_scene_frame_metrics {
    uint32_t struct_size;
    uint32_t command_count;
    uint32_t draw_call_count;
    uint32_t family_switch_count;
    uint64_t submission_count;
    uint64_t vertex_upload_bytes;
    uint64_t index_upload_bytes;
    uint64_t texture_upload_bytes;
    uint64_t uniform_upload_bytes;
    uint64_t coverage_staging_bytes;
    uint64_t payload_hash;
    uint64_t brush_upload_bytes;
    uint64_t gradient_stop_upload_bytes;
    uint64_t text_style_upload_bytes;
    uint64_t color_glyph_upload_bytes;
    uint64_t cpu_preflight_nanoseconds;
    uint64_t cpu_resource_nanoseconds;
    uint64_t cpu_encode_nanoseconds;
    uint64_t cpu_flush_nanoseconds;
    uint64_t cpu_finalize_nanoseconds;
    uint64_t cpu_total_nanoseconds;
} progpu_native_scene_frame_metrics;

/*
 * One analytic draw record. A zero stroke_thickness selects a fill; a positive
 * value selects a centered local-coordinate stroke. Each record may carry an
 * independent affine transform while the whole batch remains one indexed draw.
 */
typedef struct progpu_native_analytic_primitive {
    uint32_t kind;
    uint32_t flags;
    float x;
    float y;
    float width;
    float height;
    float corner_radius;
    float stroke_thickness;
    progpu_native_color color;
    progpu_native_affine_2d transform;
} progpu_native_analytic_primitive;

/*
 * A geometry record uses p0/p1 for a flat-cap line, p0..p2 for a filled
 * triangle or quadratic Bezier stroke, and p0..p3 for a filled quadrilateral
 * or cubic Bezier stroke. A normal stroke scales with transform; HAIRLINE
 * selects one framebuffer pixel and
 * FIXED_DEVICE_STROKE keeps stroke_thickness in framebuffer pixels. The two
 * device-stroke flags are mutually exclusive and apply only to stroked lines,
 * curves, arcs, caps, and joins. The start/end cap fields are packed into
 * their documented flag masks and are ignored by filled records.
 */
typedef struct progpu_native_geometry_primitive {
    uint32_t kind;
    uint32_t flags;
    progpu_native_point p0;
    progpu_native_point p1;
    progpu_native_point p2;
    progpu_native_point p3;
    float stroke_thickness;
    float reserved;
    progpu_native_color color;
    progpu_native_affine_2d transform;
} progpu_native_geometry_primitive;

/*
 * Compact pointer-free retained point-batch record. PointOffset/PointCount
 * address the owning POINT_BATCH resource's auxiliary progpu_native_point
 * array. A changed scene expands each point to one vector quad in O(N) time;
 * stable replay retains the packed GPU page and uploads nothing. Radius is
 * local for ordinary points and exactly 0.5 for device-space hairlines.
 */
typedef struct progpu_native_scene_point_batch {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t point_offset;
    uint32_t point_count;
    float radius;
    float reserved;
    progpu_native_color color;
    progpu_native_affine_2d transform;
} progpu_native_scene_point_batch;

/*
 * Compact pointer-free retained vertex-mesh record. VertexOffset/VertexCount
 * address a tightly packed progpu_native_scene_mesh_vertex prefix in the
 * owning resource auxiliary arena. IndexOffset/IndexCount address the uint16
 * suffix that follows the complete vertex prefix. Changed scenes expand the
 * selected topology into the shared vector page; stable replay uploads zero.
 */
typedef struct progpu_native_scene_vertex_mesh {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t topology;
    uint32_t color_blend_mode;
    uint32_t vertex_offset;
    uint32_t vertex_count;
    uint32_t index_offset;
    uint32_t index_count;
    progpu_native_affine_2d transform;
    uint32_t reserved[2];
} progpu_native_scene_vertex_mesh;

typedef struct progpu_native_scene_mesh_vertex {
    progpu_native_point position;
    progpu_native_point texture_coordinate;
    progpu_native_color color;
} progpu_native_scene_mesh_vertex;

/* PROGPU_CSHARP_STRUCT: Public.NativePoint3D */
typedef struct progpu_native_point_3d {
    float x;
    float y;
    float z;
    float reserved;
} progpu_native_point_3d;

/* PROGPU_CSHARP_STRUCT: Public.NativeFloat4 */
typedef struct progpu_native_float_4 {
    float x;
    float y;
    float z;
    float w;
} progpu_native_float_4;

/* Row-major System.Numerics-compatible matrix storage. Shared WGSL reads the
 * uploaded columns after the backend's existing matrix upload conversion. */
/* PROGPU_CSHARP_STRUCT: Public.NativeMatrix4x4 */
typedef struct progpu_native_matrix_4x4 {
    float m11;
    float m12;
    float m13;
    float m14;
    float m21;
    float m22;
    float m23;
    float m24;
    float m31;
    float m32;
    float m33;
    float m34;
    float m41;
    float m42;
    float m43;
    float m44;
} progpu_native_matrix_4x4;

/* One immutable camera payload shared by line/ACIS and mesh commands. */
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneCamera3D */
typedef struct progpu_native_scene_camera_3d {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t reserved0;
    uint32_t reserved1;
    progpu_native_matrix_4x4 projection;
    progpu_native_matrix_4x4 view;
    progpu_native_point_3d camera_position;
} progpu_native_scene_camera_3d;

/* A line/ACIS edge remains in local 3D coordinates. The full affine/projective
 * transform and camera are evaluated by WebGPU; compilation never projects or
 * expands the edge on the CPU. Thickness is in physical framebuffer pixels. */
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneLine3D */
typedef struct progpu_native_scene_line_3d {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t reserved0;
    uint32_t reserved1;
    progpu_native_point_3d start;
    progpu_native_point_3d end;
    /* PROGPU_CSHARP_TYPE: Vector4 */ progpu_native_color color;
    float thickness;
    float opacity;
    uint32_t reserved2;
    uint32_t reserved3;
    progpu_native_matrix_4x4 transform;
} progpu_native_scene_line_3d;

typedef enum progpu_native_mesh_3d_topology {
    PROGPU_NATIVE_MESH_3D_TRIANGLES = 0,
    PROGPU_NATIVE_MESH_3D_TRIANGLE_STRIP = 1,
    /* Paired vertices store start/first normal then end/second normal.
     * The first texture-coordinate x stores progpu_native_mesh_3d_edge_topology.
     * Edge policy is packed in the otherwise mesh-only material fields. */
    PROGPU_NATIVE_MESH_3D_EDGE_LIST = 2
} progpu_native_mesh_3d_topology;

typedef enum progpu_native_mesh_3d_edge_topology {
    PROGPU_NATIVE_MESH_3D_EDGE_MANIFOLD = 0,
    PROGPU_NATIVE_MESH_3D_EDGE_BOUNDARY = 1,
    PROGPU_NATIVE_MESH_3D_EDGE_NON_MANIFOLD = 2
} progpu_native_mesh_3d_edge_topology;

typedef enum progpu_native_mesh_3d_edge_display {
    PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_BOUNDARY = 1U << 8,
    PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_CREASE = 1U << 9,
    PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_SILHOUETTE = 1U << 10,
    PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_OCCLUDED = 1U << 11,
    PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_MASK = 15U << 8
} progpu_native_mesh_3d_edge_display;

typedef enum progpu_native_mesh_3d_render_mode {
    PROGPU_NATIVE_MESH_3D_SOLID = 0,
    PROGPU_NATIVE_MESH_3D_WIREFRAME = 1,
    PROGPU_NATIVE_MESH_3D_SOLID_WIREFRAME = 2
} progpu_native_mesh_3d_render_mode;

typedef enum progpu_native_mesh_3d_shading_mode {
    PROGPU_NATIVE_MESH_3D_REALISTIC = 0,
    PROGPU_NATIVE_MESH_3D_CONCEPTUAL = 1,
    PROGPU_NATIVE_MESH_3D_FLAT = 2,
    PROGPU_NATIVE_MESH_3D_HIDDEN_LINE = 3,
    PROGPU_NATIVE_MESH_3D_SHADES_OF_GRAY = 4,
    PROGPU_NATIVE_MESH_3D_XRAY = 5,
    PROGPU_NATIVE_MESH_3D_NORMALS = 6,
    /* Source lighting, including the legacy uniform-light path when empty. */
    PROGPU_NATIVE_MESH_3D_WPF_LIGHTING = 7
} progpu_native_mesh_3d_shading_mode;

typedef enum progpu_native_mesh_3d_flags {
    PROGPU_NATIVE_MESH_3D_MATERIAL_IMAGE = 1U << 0,
    PROGPU_NATIVE_MESH_3D_TILING_SHIFT = 1,
    PROGPU_NATIVE_MESH_3D_TILING_MASK = 3U <<
        PROGPU_NATIVE_MESH_3D_TILING_SHIFT,
    PROGPU_NATIVE_MESH_3D_TWO_SIDED = 0,
    PROGPU_NATIVE_MESH_3D_FRONT_FACE = 1U << 3,
    PROGPU_NATIVE_MESH_3D_BACK_FACE = 1U << 4,
    /* Apply the optional canonical material brush to specular reflectance
     * instead of diffuse/emissive color. The mesh color remains the alpha
     * carrier for ordered WPF SpecularMaterial passes. */
    PROGPU_NATIVE_MESH_3D_SPECULAR_MATERIAL = 1U << 5
} progpu_native_mesh_3d_flags;

typedef enum progpu_native_mesh_3d_tiling {
    PROGPU_NATIVE_MESH_3D_NO_TILING = 0,
    PROGPU_NATIVE_MESH_3D_TILE = 1,
    PROGPU_NATIVE_MESH_3D_CROP = 2,
    PROGPU_NATIVE_MESH_3D_CLAMP = 3
} progpu_native_mesh_3d_tiling;

typedef enum progpu_native_light_3d_kind {
    PROGPU_NATIVE_LIGHT_3D_AMBIENT = 0,
    PROGPU_NATIVE_LIGHT_3D_DIRECTIONAL = 1,
    PROGPU_NATIVE_LIGHT_3D_POINT = 2,
    PROGPU_NATIVE_LIGHT_3D_SPOT = 3
} progpu_native_light_3d_kind;

enum {
    PROGPU_NATIVE_SCENE_MAX_3D_LIGHTS_PER_MESH = 16
};

/* Pointer-free WPF/MIL light state. position_range.w is range;
 * direction_inner_cos.w is cos(innerConeAngle / 2); and
 * attenuation_outer_cos.xyz stores constant/linear/quadratic attenuation
 * while .w is cos(outerConeAngle / 2). Unused fields must be zero. */
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneLight3D */
typedef struct progpu_native_scene_light_3d {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t reserved0;
    /* PROGPU_CSHARP_TYPE: Vector4 */ progpu_native_color color;
    progpu_native_float_4 position_range;
    progpu_native_float_4 direction_inner_cos;
    progpu_native_float_4 attenuation_outer_cos;
} progpu_native_scene_light_3d;
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneMesh3DVertex */
typedef struct progpu_native_scene_mesh_3d_vertex {
    progpu_native_point_3d position;
    progpu_native_point_3d normal;
    progpu_native_point texture_coordinate;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_mesh_3d_vertex;

/* Retained mesh ranges address the owning resource auxiliary arena: all
 * vertices form its prefix, followed by uint32 indices and typed light records.
 * Edge-list
 * records have an even vertex_count, zero index_count, visible color in color,
 * occluded color in ambient_color, and width/crease cosine/dash/gap in
 * light_direction. Material
 * fields mirror the proven managed GpuMesh3DRecord baseline. An optional
 * scene-local external IMAGE resource supplies a typed same-device diffuse
 * texture; material_factors packs diffuse-map blend in its low unorm16 and
 * self-illumination in its high unorm16. ABI v4 retains those CAD fields and
 * appends light_offset/light_count: the wire record is 264 bytes; GPU upload
 * adds explicit tail padding for a 272-byte, 16-byte-aligned storage record. */
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneMesh3D */
typedef struct progpu_native_scene_mesh_3d {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t topology;
    uint32_t render_mode;
    uint32_t vertex_offset;
    uint32_t vertex_count;
    uint32_t index_offset;
    uint32_t index_count;
    progpu_native_matrix_4x4 model_transform;
    progpu_native_matrix_4x4 normal_transform;
    /* PROGPU_CSHARP_TYPE: Vector4 */ progpu_native_color color;
    progpu_native_float_4 light_direction;
    progpu_native_float_4 ambient_color;
    progpu_native_float_4 specular_color;
    progpu_native_float_4 material_ambient;
    float opacity;
    /* progpu_native_mesh_3d_shading_mode */
    uint32_t shading_mode;
    uint32_t material_image_resource_index;
    uint32_t material_factors;

    uint32_t light_offset;
    uint32_t light_count;
} progpu_native_scene_mesh_3d;

/* Optional DRAW_MESH_3D_BATCH command payload suffix. The camera remains the
 * payload prefix for stream-version compatibility. brush_resource_index names
 * one canonical BRUSH_TABLE resource and exactly brush_count uint32 brush
 * indices follow this header, one per mesh record in source order. */
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneMesh3DMaterials */
typedef struct progpu_native_scene_mesh_3d_materials {
    uint32_t struct_size;
    uint32_t brush_resource_index;
    uint32_t brush_count;
    uint32_t reserved0;
} progpu_native_scene_mesh_3d_materials;

typedef enum progpu_native_scene_stroke_kind {
    PROGPU_NATIVE_SCENE_STROKE_POLYLINE = 0,
    PROGPU_NATIVE_SCENE_STROKE_SPLINE = 1
} progpu_native_scene_stroke_kind;

/*
 * Pointer-free retained connected-stroke descriptor. Points address the
 * resource auxiliary point prefix. Knots, optional rational weights, and dash
 * intervals address its contiguous double suffix in that canonical order.
 */
typedef struct progpu_native_scene_stroke {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t degree;
    uint64_t point_offset;
    uint64_t point_count;
    uint64_t knot_offset;
    uint64_t knot_count;
    uint64_t weight_offset;
    uint64_t weight_count;
    uint64_t dash_interval_offset;
    uint64_t dash_interval_count;
    progpu_native_color color;
    progpu_native_affine_2d transform;
    float stroke_thickness;
    float miter_limit;
    double dash_offset;
    uint32_t start_cap;
    uint32_t end_cap;
    uint32_t line_join;
    uint32_t dash_cap;
    uint32_t reserved[2];
} progpu_native_scene_stroke;

/*
 * A connected stroke borrows a contiguous range from geometry_frame.points.
 * Open records apply their endpoint caps; closed records ignore caps and join
 * the last point back to the first. The point arena remains caller-owned only
 * until progpu_native_engine_render_geometry returns.
 */
typedef struct progpu_native_polyline {
    size_t point_offset;
    size_t point_count;
    progpu_native_color color;
    progpu_native_affine_2d transform;
    float stroke_thickness;
    float miter_limit;
    uint32_t flags;
    /* Zero selects a solid stroke; otherwise this is dash_style index + 1. */
    uint32_t dash_style;
} progpu_native_polyline;

/*
 * A reusable dash style borrows alternating on/off multipliers from
 * geometry_frame.doubles. Values and offset are multiplied by the resolved
 * pen thickness. Odd interval counts repeat logically to an even count.
 */
typedef struct progpu_native_dash_style {
    size_t interval_offset;
    size_t interval_count;
    double offset;
    uint32_t cap;
    uint32_t reserved;
} progpu_native_dash_style;

/*
 * A B-spline/NURBS stroke reuses progpu_native_polyline for its control-point
 * range and stroke state. Knots and optional weights borrow ranges from
 * geometry_frame.doubles. A zero weight_count selects unit weights.
 */
typedef struct progpu_native_spline {
    progpu_native_polyline stroke;
    size_t knot_offset;
    size_t knot_count;
    size_t weight_offset;
    size_t weight_count;
    uint32_t degree;
    uint32_t reserved;
} progpu_native_spline;

typedef enum progpu_native_path_segment_kind {
    PROGPU_NATIVE_PATH_SEGMENT_LINE = 0,
    PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC = 1,
    PROGPU_NATIVE_PATH_SEGMENT_CUBIC = 2,
    PROGPU_NATIVE_PATH_SEGMENT_ARC = 3,
    PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_QUADRATIC = 4,
    PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_CUBIC = 5
} progpu_native_path_segment_kind;

typedef enum progpu_native_fill_rule {
    PROGPU_NATIVE_FILL_RULE_NON_ZERO = 0,
    PROGPU_NATIVE_FILL_RULE_EVEN_ODD = 1
} progpu_native_fill_rule;

/*
 * Exact storage layout consumed by PathRasterizer.wgsl. Arc records store the
 * resolved center in p2, radii in p3, and theta1/delta-theta/rotation radians
 * as float bit patterns in pad0..pad2. Canonical positive-weight rational
 * quadratics store endpoints/control in p0..p2, zero p3, the middle weight as
 * float bits in pad0, and zero pad1/pad2. Callers may therefore transfer arcs
 * and conics as compact immutable segments without flattening. Canonical
 * positive-weight rational cubics store four controls in p0..p3, their two
 * interior weights as float bits in pad0/pad1, and zero pad2.
 */
typedef struct progpu_native_path_segment {
    progpu_native_point p0;
    progpu_native_point p1;
    progpu_native_point p2;
    progpu_native_point p3;
    uint32_t kind;
    uint32_t pad0;
    uint32_t pad1;
    uint32_t pad2;
} progpu_native_path_segment;

typedef struct progpu_native_geometry_outline progpu_native_geometry_outline;

typedef enum progpu_native_geometry_relation {
    /* PROGPU_CSHARP_ULONG: GeometryRelationUnknown */
    PROGPU_NATIVE_GEOMETRY_RELATION_UNKNOWN = 0ULL,
    /* PROGPU_CSHARP_ULONG: GeometryRelationDisjoint */
    PROGPU_NATIVE_GEOMETRY_RELATION_DISJOINT = 1ULL,
    /* PROGPU_CSHARP_ULONG: GeometryRelationIsContained */
    PROGPU_NATIVE_GEOMETRY_RELATION_IS_CONTAINED = 2ULL,
    /* PROGPU_CSHARP_ULONG: GeometryRelationContains */
    PROGPU_NATIVE_GEOMETRY_RELATION_CONTAINS = 3ULL,
    /* PROGPU_CSHARP_ULONG: GeometryRelationOverlap */
    PROGPU_NATIVE_GEOMETRY_RELATION_OVERLAP = 4ULL
} progpu_native_geometry_relation;

/* Filled-area relation of first relative to second, using the same canonical
 * input/fill/tolerance/budget contract as geometry_combine. Empty normalized
 * coverage in either operand is disjoint; equal nonempty coverage is contained.
 * No GPU, COM activation, input retention or output allocation for the caller.
 * A valid caller-owned uint32 output is reset to UNKNOWN before input validation;
 * successful results are DISJOINT, IS_CONTAINED, CONTAINS or OVERLAP.
 * Internal temporary topology storage is bounded by the shared geometry core.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_geometry_compare_fill(
    const progpu_native_path_segment* first, uint32_t first_count, uint32_t first_fill,
    const progpu_native_path_segment* second, uint32_t second_count, uint32_t second_fill,
    float tolerance, uint32_t* relation);

/* Device-independent filled-path boolean utility; no engine/window/GPU required.
 * Input segments use the canonical path layout above, already transformed into
 * one coordinate space. Discontinuous segments begin separate filled contours;
 * contours are implicitly closed. Mode uses canonical MIL values: union=0,
 * intersect=1, xor=2, exclude=3. Tolerance is positive, finite and absolute.
 * On success, result owns immutable point and contour-offset views until destroy.
 * Offsets has contour_count+1 entries, starts at zero and ends at point_count.
 * Each contour has >=3 points, is implicitly closed and uses even-odd fill.
 * Empty success has no points, zero contours and offsets[0]=0.
 * Copy each view at most once if managed ownership is needed; no sizing retry.
 * Valid output addresses are required; after their validation, failures zero all
 * outputs. Input count is limited to 2^20 segments per operand. No input retained.
 * Calls on independent results are concurrent; destroy must not race a view read.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_geometry_combine(
    const progpu_native_path_segment* first, uint32_t first_count, uint32_t first_fill,
    const progpu_native_path_segment* second, uint32_t second_count, uint32_t second_fill,
    uint32_t mode, float tolerance, progpu_native_geometry_outline** result,
    const progpu_native_point** points, uint32_t* point_count,
    const uint32_t** contour_offsets, uint32_t* contour_count);

PROGPU_NATIVE_API void progpu_native_geometry_outline_destroy(
    progpu_native_geometry_outline* result);

/* Synchronous filled-path point query over the same canonical contours as
 * geometry_combine. No engine, GPU or input retention. Tolerance is finite,
 * positive and absolute in the already-transformed input coordinate space.
 * Output is 0 or 1; a valid output address is zeroed before input validation.
 * Input count is bounded to 2^20. Hollow figures must be excluded by the caller.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_geometry_fill_contains(
    const progpu_native_path_segment* segments, uint32_t segment_count,
    uint32_t fill_rule, const progpu_native_point* point, float tolerance,
    uint32_t* contains);

/* Query figures partition the entire segment span in order, including empty
 * figures. Flags: bit 0 closed, bit 1 filled; other bits must be zero.
 * Segment flags: bit 0 stroked, bit 1 forced-round incoming join. The incoming
 * flag of the first segment also describes the closed figure seam. Nonempty
 * closed figures must explicitly return to start, preserving closing-edge flags.
 * Constant edges retain endpoint/gap/join state. All-constant stroked runs use
 * ProGPU's canonical X-axis point-cap pair (round pair for a closed run), with
 * dash visibility resolved at the source phase. Empty figures emit no caps. */
/* PROGPU_CSHARP_STRUCT: Public.NativeGeometryQueryFigure */
typedef struct progpu_native_geometry_query_figure {
    progpu_native_point start;
    uint32_t first_segment;
    uint32_t segment_count;
    uint32_t flags;
} progpu_native_geometry_query_figure;

/* Caps and joins use the existing canonical stroke enums. Thickness is finite
 * and nonnegative; miter_limit >= 1. Dash intervals are finite/nonnegative,
 * in thickness units, and a nonempty pattern must have positive total length. */
/* PROGPU_CSHARP_STRUCT: Public.NativeGeometryQueryPen */
typedef struct progpu_native_geometry_query_pen {
    float thickness;
    float miter_limit;
    float dash_offset;
    uint32_t start_cap;
    uint32_t end_cap;
    uint32_t dash_cap;
    uint32_t line_join;
} progpu_native_geometry_query_pen;

/* Device-independent stroke query. Geometry-local transforms have already been
 * applied to the spine; world_transform is applied AFTER widening (null=identity).
 * Tolerance is positive/finite in pre-world coordinates. Inputs are borrowed for
 * this call, with <=2^20 figures/segments/dashes; segment_flags has segment_count
 * bytes. A null point queries emitted stroke bounds only. A nonnull point queries
 * stroke containment only. All three output addresses are required and zeroed
 * before input validation. Empty coverage is explicit through has_bounds=0.
 * Query status/semantics are shared with the portable Direct2D path core; no
 * engine/device, COM activation, GPU readback or renderer fallback is performed.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_geometry_stroke_query(
    const progpu_native_geometry_query_figure* figures, uint32_t figure_count,
    const progpu_native_path_segment* segments, const uint8_t* segment_flags, uint32_t segment_count,
    const progpu_native_geometry_query_pen* pen, const float* dashes, uint32_t dash_count,
    const progpu_native_affine_2d* world_transform, const progpu_native_point* point, float tolerance,
    progpu_native_image_rect* bounds, uint32_t* has_bounds, uint32_t* contains);

/* Bounds of a query geometry (the figures, segments and segment flags of
 * geometry_stroke_query; every figure, filled or not) after world_transform
 * (null = identity): the tight bounds of its lines, curves and arcs and of the
 * start point of every figure. Inputs are borrowed for the call, <= 2^20
 * figures/segments. Both output addresses are required and zeroed before
 * validation; a geometry without figures has has_bounds = 0. */
PROGPU_NATIVE_API progpu_native_status progpu_native_geometry_bounds(
    const progpu_native_geometry_query_figure* figures, uint32_t figure_count,
    const progpu_native_path_segment* segments, const uint8_t* segment_flags, uint32_t segment_count,
    const progpu_native_affine_2d* world_transform, progpu_native_image_rect* bounds, uint32_t* has_bounds);

/* Owned canonical segments of a geometry result. */
typedef struct progpu_native_geometry_path progpu_native_geometry_path;

/* The outline of a stroke: the area a pen covers along a query geometry, with
 * the transport, pen, dash and world-order rules of geometry_stroke_query, as
 * filled contours of canonical line and cubic segments (curves are kept, not
 * flattened) and their fill rule. Each contour is contiguous and closed, and a
 * discontinuity begins the next: the input layout of geometry_fill_contains and
 * geometry_combine. On success result owns the immutable segment view until
 * geometry_path_destroy; empty coverage has no segments. All output addresses
 * are required and zeroed before validation; inputs are not retained. */
PROGPU_NATIVE_API progpu_native_status progpu_native_geometry_widen(
    const progpu_native_geometry_query_figure* figures, uint32_t figure_count,
    const progpu_native_path_segment* segments, const uint8_t* segment_flags, uint32_t segment_count,
    const progpu_native_geometry_query_pen* pen, const float* dashes, uint32_t dash_count,
    const progpu_native_affine_2d* world_transform, float tolerance,
    progpu_native_geometry_path** result, const progpu_native_path_segment** outline,
    uint32_t* outline_count, uint32_t* fill_rule);

PROGPU_NATIVE_API void progpu_native_geometry_path_destroy(progpu_native_geometry_path* path);

/* Arc-length measure of the contours of a path: the native port of ProGPU's
 * managed SKPathMeasure. Figures use the query-figure layout above and partition
 * the canonical segments in order; flags bit 0 closes a figure, bit 1 is
 * ignored and other bits must be zero. Every figure with a positive length is
 * one contour, in order; force_closed closes every contour. Curves keep their
 * kind and are measured by chords of a subdivision until a chord is within
 * 0.5 / resolution_scale of its curve (finite and positive; 1 for user units),
 * with the curvature tests of Skia's contour measure. Inputs are borrowed for
 * the call, <= 2^20 figures and segments; *measure is zeroed before
 * validation. A measure is immutable: calls on one measure may run
 * concurrently, destroy must not race them. No engine, device or GPU. */
typedef struct progpu_native_path_measure progpu_native_path_measure;

PROGPU_NATIVE_API progpu_native_status progpu_native_path_measure_create(
    const progpu_native_geometry_query_figure* figures, uint32_t figure_count,
    const progpu_native_path_segment* segments, uint32_t segment_count,
    uint32_t force_closed, float resolution_scale, progpu_native_path_measure** measure);

PROGPU_NATIVE_API void progpu_native_path_measure_destroy(progpu_native_path_measure* measure);

/* The number of contours; zero for a null measure. */
PROGPU_NATIVE_API uint32_t progpu_native_path_measure_contour_count(
    const progpu_native_path_measure* measure);

/* Length and closed state (0 or 1) of a contour; either output may be null.
 * INVALID_ARGUMENT for a null measure or a contour index out of range. */
PROGPU_NATIVE_API progpu_native_status progpu_native_path_measure_contour(
    const progpu_native_path_measure* measure, uint32_t contour, float* length, uint32_t* closed);

/* Position and unit tangent at a distance along a contour, pinned to
 * [0, length]; a degenerate tangent is zero. Either output may be null.
 * INVALID_ARGUMENT for a null measure, a contour out of range or a NaN distance. */
PROGPU_NATIVE_API progpu_native_status progpu_native_path_measure_position_tangent(
    const progpu_native_path_measure* measure, uint32_t contour, float distance,
    progpu_native_point* position, progpu_native_point* tangent);

/* The piece of a contour between two distances (start pinned to zero, stop to
 * the length) as canonical segments: the exact pieces of the original curves in
 * their kinds, contiguous, the first starting at the point at start; an empty
 * piece is one zero-length line, which a stroke caps. *count receives the number
 * of segments: zero when the pinned start is after the pinned stop or a distance
 * is NaN. With null segments and zero capacity only the count is written; a
 * smaller nonzero capacity returns INVALID_ARGUMENT with the required count. */
PROGPU_NATIVE_API progpu_native_status progpu_native_path_measure_segment(
    const progpu_native_path_measure* measure, uint32_t contour,
    float start_distance, float stop_distance,
    progpu_native_path_segment* segments, uint32_t capacity, uint32_t* count);

/* Values and storage intentionally match ProGPU.Vector.GpuHitTesting and the
 * canonical GpuHitTesting.wgsl storage-buffer contract. The C declarations
 * are the wire-layout authority for generated managed interop records. */
typedef enum progpu_native_hit_test_primitive_kind {
    PROGPU_NATIVE_HIT_TEST_AXIS_ALIGNED_BOUNDS = 0,
    PROGPU_NATIVE_HIT_TEST_RECTANGLE_FILL = 1,
    PROGPU_NATIVE_HIT_TEST_RECTANGLE_STROKE = 2,
    PROGPU_NATIVE_HIT_TEST_ELLIPSE_FILL = 3,
    PROGPU_NATIVE_HIT_TEST_ELLIPSE_STROKE = 4,
    PROGPU_NATIVE_HIT_TEST_LINE_STROKE = 5,
    PROGPU_NATIVE_HIT_TEST_PATH_FILL = 6,
    PROGPU_NATIVE_HIT_TEST_PATH_STROKE = 7
} progpu_native_hit_test_primitive_kind;

/* Source-owned MIL point input, submitted as one sorted retained snapshot.
 * is_empty: 0 rectangle (including zero extent), 1 no own point coverage.
 * Empty input requires all four coordinates zero. Region drawing is retained. */
/* PROGPU_CSHARP_STRUCT: Public.NativeMilPointHitRectangle */
typedef struct progpu_native_mil_point_hit_rectangle {
    uint32_t handle;
    uint32_t is_empty;
    double x;
    double y;
    double width;
    double height;
} progpu_native_mil_point_hit_rectangle;

/* Local source visibility, independent of attachment and opacity. Ordinary
 * traversal excludes Hidden/Collapsed subtrees. BitmapCacheBrush captures the
 * explicit root's content without its outer state; child visibility still applies. */
enum {
    PROGPU_NATIVE_MIL_VISIBILITY_VISIBLE = 0U,
    PROGPU_NATIVE_MIL_VISIBILITY_HIDDEN = 1U,
    PROGPU_NATIVE_MIL_VISIBILITY_COLLAPSED = 2U
};

/* PROGPU_CSHARP_STRUCT: Public.NativeMilVisualVisibility */
typedef struct progpu_native_mil_visual_visibility {
    uint32_t handle;
    uint32_t visibility;
} progpu_native_mil_visual_visibility;

enum {
    PROGPU_NATIVE_HIT_TEST_VISIBLE = 1U << 0U,
    PROGPU_NATIVE_HIT_TEST_VISIBLE_TO_INPUT = 1U << 1U,
    /* Neither bit means all query kinds. Both bits together are invalid.
     * These affect input only, not raster visibility or source bounds. */
    PROGPU_NATIVE_HIT_TEST_POINT_ONLY = 1U << 2U,
    PROGPU_NATIVE_HIT_TEST_REGION_ONLY = 1U << 3U,
    PROGPU_NATIVE_HIT_TEST_MAX_RESULT_COUNT = 256U,
    PROGPU_NATIVE_HIT_TEST_RESULT_CAPACITY_MASK = 0x0000ffffU,
    PROGPU_NATIVE_HIT_TEST_ELLIPSE_REGION = 0x40000000U,
    PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION = 0x80000000U
};

typedef enum progpu_native_hit_test_intersection_detail {
    PROGPU_NATIVE_HIT_TEST_NOT_CALCULATED = 0,
    PROGPU_NATIVE_HIT_TEST_EMPTY = 1,
    PROGPU_NATIVE_HIT_TEST_FULLY_INSIDE = 2,
    PROGPU_NATIVE_HIT_TEST_FULLY_CONTAINS = 3,
    PROGPU_NATIVE_HIT_TEST_INTERSECTS = 4
} progpu_native_hit_test_intersection_detail;

/* PROGPU_CSHARP_STRUCT: Public.NativeGpuHitTestPrimitive */
typedef struct progpu_native_hit_test_primitive {
    progpu_native_point bounds_min;
    progpu_native_point bounds_max;
    progpu_native_float_4 data0;
    progpu_native_float_4 data1;
    progpu_native_float_4 data2;
    progpu_native_float_4 inverse_transform0;
    progpu_native_float_4 inverse_transform1;
    uint32_t kind;
    uint32_t flags;
    int32_t id;
    float z_index;
    uint32_t clip_start_segment;
    uint32_t clip_segment_count;
    uint32_t clip_fill_rule;
    uint32_t clip_flags;
} progpu_native_hit_test_primitive;

/* PROGPU_CSHARP_STRUCT: Public.NativeGpuHitTestNode */
typedef struct progpu_native_hit_test_node {
    progpu_native_point bounds_min;
    progpu_native_point bounds_max;
    uint32_t first_child;
    uint32_t child_count;
    uint32_t first_primitive;
    uint32_t primitive_count;
} progpu_native_hit_test_node;

/* PROGPU_CSHARP_STRUCT: Public.NativeGpuHitTestQuery */
typedef struct progpu_native_hit_test_query {
    progpu_native_point point;
    progpu_native_point region_max;
    uint32_t root_node_index;
    uint32_t primitive_count;
    uint32_t node_count;
    uint32_t primitive_index_count;
    uint32_t flags;
    uint32_t path_segment_count;
} progpu_native_hit_test_query;

/* PROGPU_CSHARP_STRUCT: Public.NativeGpuHitTestResult */
typedef struct progpu_native_hit_test_result {
    uint32_t hit;
    int32_t id;
    uint32_t primitive_index;
    float z_index;
    uint32_t candidate_count;
    uint32_t nodes_visited;
    uint32_t precise_tests;
    uint32_t intersection_detail;
} progpu_native_hit_test_result;

/* Pointer-free retained hit-test page. All offsets are byte offsets relative
 * to the resource auxiliary page and are 16-byte aligned except for the
 * tightly packed uint32 primitive-index range. */
/* PROGPU_CSHARP_STRUCT: Public.NativeSceneHitTestIndex */
typedef struct progpu_native_scene_hit_test_index {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t primitive_count;
    uint32_t node_count;
    uint32_t primitive_index_count;
    uint32_t path_segment_count;
    uint32_t primitive_offset;
    uint32_t node_offset;
    uint32_t primitive_index_offset;
    uint32_t path_segment_offset;
} progpu_native_scene_hit_test_index;

/*
 * A filled path borrows a contiguous segment range. Bounds are the exact local
 * coverage bounds including analytic curve extrema. The renderer selects a
 * transform-aware atlas resolution, rasterizes with a 1x1, 4x4, or 8x8 sample
 * grid,
 * and draws one affine coverage quad with the supplied solid color.
 */
typedef struct progpu_native_path_fill {
    size_t segment_offset;
    size_t segment_count;
    /* Optional frame-local canonical postfix program; zero count means a
       conventional single-path fill and requires a zero offset. */
    size_t boolean_node_offset;
    size_t boolean_node_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    progpu_native_color color;
    progpu_native_affine_2d transform;
    uint32_t fill_rule;
    /* Low byte: 1/4/8 samples. High bits: 0 legacy, 1..13 grayscale
     * contrast 0..12; explicit transfer requires grid 4/8. Clip fields differ. */
    uint32_t sample_grid;
} progpu_native_path_fill;

/*
 * One ordered clip node borrows a contiguous segment range and an optional
 * canonical postfix boolean program. Bounds are exact local curve-extrema
 * bounds and transform maps local coordinates to logical target coordinates.
 * The existing path compute rasterizer preserves lines, quadratics, cubics,
 * analytic arcs, fill rules, boolean operations, and the 4x4/8x8 AA contract.
 */
typedef struct progpu_native_clip_path {
    size_t segment_offset;
    size_t segment_count;
    size_t boolean_node_offset;
    size_t boolean_node_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    progpu_native_affine_2d transform;
    uint32_t fill_rule;
    uint32_t sample_grid;
    uint32_t operation;
    uint32_t reserved;
} progpu_native_clip_path;

/*
 * Pointer-free semantic-scene equivalent of progpu_native_clip_path. Fixed
 * 64-bit arena indices keep the retained byte stream identical on 32-bit and
 * 64-bit hosts; the C++ consumer translates them once when compiling GPU
 * coverage resources.
 */
typedef struct progpu_native_scene_clip_path {
    uint64_t segment_offset;
    uint64_t segment_count;
    uint64_t boolean_node_offset;
    uint64_t boolean_node_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    progpu_native_affine_2d transform;
    uint32_t fill_rule;
    uint32_t sample_grid;
    uint32_t operation;
    uint32_t reserved;
} progpu_native_scene_clip_path;

/*
 * One postfix/RPN boolean-program instruction. Leaf records borrow a
 * contiguous segment range and carry exact local bounds/fill state. Empty and
 * operation records require every range, bound, fill, and reserved field to be
 * zero. WINDING_LEAF retains the raw signed winding instead of reducing it to
 * an inside predicate; WINDING_ADD and WINDING_NEGATE compose those values for
 * exact Nonzero GeometryGroup semantics. Programs are bounded to 63
 * instructions and a 16-value stack, matching PathRasterizer.wgsl.
 */
typedef enum progpu_native_path_boolean_node_kind {
    PROGPU_NATIVE_PATH_BOOLEAN_LEAF = 0,
    PROGPU_NATIVE_PATH_BOOLEAN_EMPTY = 1,
    PROGPU_NATIVE_PATH_BOOLEAN_DIFFERENCE = 2,
    PROGPU_NATIVE_PATH_BOOLEAN_INTERSECT = 3,
    PROGPU_NATIVE_PATH_BOOLEAN_UNION = 4,
    PROGPU_NATIVE_PATH_BOOLEAN_XOR = 5,
    PROGPU_NATIVE_PATH_BOOLEAN_REVERSE_DIFFERENCE = 6,
    PROGPU_NATIVE_PATH_BOOLEAN_WINDING_LEAF = 7,
    PROGPU_NATIVE_PATH_BOOLEAN_WINDING_ADD = 8,
    PROGPU_NATIVE_PATH_BOOLEAN_WINDING_NEGATE = 9
} progpu_native_path_boolean_node_kind;

typedef struct progpu_native_path_boolean_node {
    size_t segment_offset;
    size_t segment_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    uint32_t fill_rule;
    uint32_t kind;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_path_boolean_node;

typedef struct progpu_native_scene_path_boolean_node {
    uint64_t segment_offset;
    uint64_t segment_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    uint32_t fill_rule;
    uint32_t kind;
    uint32_t reserved0;
    uint32_t reserved1;
} progpu_native_scene_path_boolean_node;

/*
 * Immutable caller-owned clip payload borrowed only for one render call.
 * revision lives on the containing group-mask descriptor and is the retained
 * identity. Paths are evaluated in order from an initially full mask. The
 * optional boolean-node arena is also immutable and caller-owned.
 */
typedef struct progpu_native_clip_chain {
    uint32_t struct_size;
    uint32_t flags;
    const progpu_native_clip_path* paths;
    size_t path_count;
    const progpu_native_path_segment* segments;
    size_t segment_count;
    const progpu_native_path_boolean_node* boolean_nodes;
    size_t boolean_node_count;
} progpu_native_clip_chain;

/*
 * One immutable glyph outline references line, quadratic, or cubic records in
 * the shared segment arena. Bounds are in font design units. raster_scale maps
 * design units to physical atlas pixels; subpixel_x is the quarter-pixel
 * horizontal phase in [0, 0.75]. Shaping and line layout remain caller-owned.
 */
typedef struct progpu_native_glyph_outline {
    size_t segment_offset;
    size_t segment_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    float raster_scale;
    float subpixel_x;
} progpu_native_glyph_outline;

/*
 * A positioned glyph references one outline. position and bases are logical
 * coordinates after shaping. atlas_to_logical_scale preserves transform-aware
 * raster sizing; bold_offset and italic_skew match the production Text.wgsl
 * presentation contract. This baseline lane is solid grayscale text.
 */
typedef struct progpu_native_positioned_glyph {
    uint32_t outline_index;
    uint32_t reserved;
    progpu_native_point position;
    progpu_native_point basis_x;
    progpu_native_point basis_y;
    progpu_native_color color;
    float atlas_to_logical_scale;
    float bold_offset;
    float italic_skew;
    float reserved2;
} progpu_native_positioned_glyph;

/*
 * Compact 12-byte positioned glyph used when PROGPU_NATIVE_SCENE_GLYPH_COMPACT
 * is set on PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN (together with
 * PROGPU_NATIVE_SCENE_GLYPH_STYLED). Implicitly uses unit upright basis
 * ((1,0), (0,1)), zero bold_offset/italic_skew, and the run-wide
 * atlas_to_logical_scale bit-packed in progpu_native_scene_glyph_draw.reserved0.
 */
typedef struct progpu_native_compact_glyph {
    uint32_t outline_index;
    float x;
    float y;
} progpu_native_compact_glyph;

/*
 * Optional mask applied once to the pooled frame-family result. Texture masks
 * borrow a same-device filterable texture view and map its red channel over
 * destination_rect. Rounded-rectangle masks use bounds and corner radii in
 * local coordinates plus a local-to-logical affine transform. The native
 * engine retains a texture view when it becomes the active sampled mask; the
 * producer keeps the underlying texture alive until replacement or engine
 * destruction. Vector clip chains borrow an ordered, versioned retained path
 * payload and are composed into a reusable target-sized R8 mask.
 */
typedef struct progpu_native_group_mask {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t reserved;
    uintptr_t external_view;
    uint32_t width;
    uint32_t height;
    uint32_t sampling;
    uint32_t texture_format;
    uint32_t revision;
    uint32_t reserved2;
    progpu_native_image_rect destination_rect;
    progpu_native_image_rect bounds;
    progpu_native_affine_2d transform;
    float corner_radii_x[4];
    float corner_radii_y[4];
    float opacity;
    uint32_t reserved3;
    const progpu_native_clip_chain* clip_chain;
} progpu_native_group_mask;

/*
 * One retained effect applied to the pooled frame-family result before its
 * final mask/opacity composite. The revision identifies immutable effect
 * parameters independently from group content. Gaussian sigma, box radius,
 * and drop-shadow offset are expressed in logical coordinates and converted
 * to physical pixels with frame DPI. Drop-shadow color is straight-alpha
 * linear RGBA. Box blur stores its logical radii in sigma_x/sigma_y to retain
 * the stable descriptor layout.
 *
 * The original 32-byte Gaussian prefix remains accepted. Drop shadow requires
 * the full descriptor so older callers cannot accidentally select it without
 * supplying offset and color.
 */
typedef struct progpu_native_group_effect {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t flags;
    uint32_t revision;
    float sigma_x;
    float sigma_y;
    uint32_t reserved;
    uint32_t reserved2;
    float offset_x;
    float offset_y;
    float color_r;
    float color_g;
    float color_b;
    float color_a;
} progpu_native_group_effect;

/*
 * Pointer-free semantic effect-chain header. The resource payload contains
 * exactly this header and its auxiliary arena contains effect_count exact
 * progpu_native_group_effect records in caller order. The resource generation
 * and revision together identify the immutable chain without retaining a
 * caller pointer.
 */
typedef struct progpu_native_scene_effect_chain {
    uint32_t struct_size;
    uint32_t effect_count;
    uint32_t revision;
    uint32_t reserved;
} progpu_native_scene_effect_chain;

/* Version 1: bounded ps_2_0/ps_3_0 float program and one implicit-input 2D sampler.
 * Original little-endian bytecode is the resource auxiliary payload. Constants
 * retain c0..c31 component order. Sampling is 0=nearest, 1=linear with clamp.
 * No pointer, WGSL replacement, animation handle or source object crosses here.
 * Unsupported bytecode/resource forms fail complete scene validation.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderEffect */
typedef struct progpu_native_scene_shader_effect {
    uint32_t struct_size;
    uint32_t version;
    uint32_t bytecode_size;
    uint32_t source_sampler;
    uint32_t sampling_mode;
    uint32_t revision;
    uint32_t flags;
    uint32_t reserved;
    float constants[128];
} progpu_native_scene_shader_effect;

/* Version 2 binds an earlier IMAGE with IMAGE_PICTURE in this same immutable scene to the
 * program's original sampler register. The nested program retains the exact
 * version-1 layout and validation. No external GPU address is admitted.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderEffectPicture */
typedef struct progpu_native_scene_shader_effect_picture {
    uint32_t struct_size;
    uint32_t version;
    uint32_t sampler_resource_index;
    uint32_t reserved;
    /* PROGPU_CSHARP_TYPE: SceneShaderEffect */
    progpu_native_scene_shader_effect program;
} progpu_native_scene_shader_effect_picture;

/* Version 3 selects an original UV-derivative float constant register. The
 * native binding writes it after user constants from the actual admitted
 * capture-to-device basis. NO_INDEX sampler selects implicit input; otherwise
 * the same earlier IMAGE/IMAGE_PICTURE ownership contract as version 2 applies.
 * derivative_register is 0..31; flags/reserved must be zero. Versions 1/2 and
 * the nested version-1 program keep their original byte layouts.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderEffectDerivatives */
typedef struct progpu_native_scene_shader_effect_derivatives {
    uint32_t struct_size;
    uint32_t version;
    uint32_t sampler_resource_index;
    uint32_t derivative_register;
    uint32_t flags;
    uint32_t reserved[3];
    /* PROGPU_CSHARP_TYPE: SceneShaderEffect */
    progpu_native_scene_shader_effect program;
} progpu_native_scene_shader_effect_derivatives;

/* Original positive-axis float source frame. Source bounds are local edges
 * AFTER padding. The source-to-device diagonal/translation comes from original
 * per-push float composition, including the original root DPI. Capture origin
 * floors scale-only minima; size outward-integralizes maxima independently.
 * The residual linear mapping must be exactly identity and final origin an
 * exact integer. All fields are independently validated; this is not a flag
 * that permits arbitrary fractional final placement or cropped capture.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderCaptureFrame */
typedef struct progpu_native_scene_shader_capture_frame {
    float local_left;
    float local_top;
    float local_right;
    float local_bottom;
    float source_scale_x;
    float source_scale_y;
    float source_offset_x;
    float source_offset_y;
    double source_dpi_x;
    double source_dpi_y;
    int32_t capture_x;
    int32_t capture_y;
    uint32_t capture_width;
    uint32_t capture_height;
    int32_t final_x;
    int32_t final_y;
} progpu_native_scene_shader_capture_frame;

/* Version 4: explicit retained local capture frame. Existing versions and the
 * nested program are unchanged. Sampler/derivative NO_INDEX select implicit
 * input/no derivative override. Flags and reserved fields must remain zero.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderEffectCapture */
typedef struct progpu_native_scene_shader_effect_capture {
    uint32_t struct_size;
    uint32_t version;
    uint32_t sampler_resource_index;
    uint32_t derivative_register;
    uint32_t flags;
    uint32_t reserved[3];
    /* PROGPU_CSHARP_TYPE: SceneShaderCaptureFrame */
    progpu_native_scene_shader_capture_frame frame;
    /* PROGPU_CSHARP_TYPE: SceneShaderEffect */
    progpu_native_scene_shader_effect program;
} progpu_native_scene_shader_effect_capture;

/* Version-5 source-frame metadata. Capture is scale-space storage; output is
 * the independent final-device lattice. The original unit quad retains its
 * homogeneous coordinate, rather than resampling already evaluated output.
 * Physical integer clip edges are independent of both allocations.
 * clip_antialias records 0=aliased source bounds, 1=original AA bounds inflation;
 * both consume the original aliased integer clip, never fractional AA coverage.
 * All source, derived and reserved fields are validated before publication.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderSampleFrame */
typedef struct progpu_native_scene_shader_sample_frame {
    float local_left;
    float local_top;
    float local_right;
    float local_bottom;
    float source_scale_x;
    float source_scale_y;
    float source_offset_x;
    float source_offset_y;
    double source_dpi_x;
    double source_dpi_y;
    int32_t capture_x;
    int32_t capture_y;
    uint32_t capture_width;
    uint32_t capture_height;
    int32_t output_x;
    int32_t output_y;
    uint32_t output_width;
    uint32_t output_height;
    float quad_x;
    float quad_y;
    float quad_z;
    float quad_w;
    float quad_offset_x;
    float quad_offset_y;
    float clip_left;
    float clip_top;
    float clip_right;
    float clip_bottom;
    uint32_t clip_antialias;
    uint32_t reserved;
} progpu_native_scene_shader_sample_frame;

/* Version 5 owns an earlier complete implicit-input picture, and optionally an
 * earlier complete ImageBrush sampler picture. Both are same-scene IMAGE_PICTURE
 * resources, never external textures or borrowed source handles. NO_INDEX
 * sampler means the input picture; NO_INDEX derivative leaves constants intact.
 * Legacy descriptor versions remain byte-for-byte independent.
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderEffectSamples */
typedef struct progpu_native_scene_shader_effect_samples {
    uint32_t struct_size;
    uint32_t version;
    uint32_t input_resource_index;
    uint32_t sampler_resource_index;
    uint32_t derivative_register;
    uint32_t flags;
    uint32_t reserved[2];
    /* PROGPU_CSHARP_TYPE: SceneShaderSampleFrame */
    progpu_native_scene_shader_sample_frame frame;
    /* PROGPU_CSHARP_TYPE: SceneShaderEffect */
    progpu_native_scene_shader_effect program;
} progpu_native_scene_shader_effect_samples;

/* Version 6 retains all six original float affine components. The placement
 * prefix keeps the source diagonal/translation and lattice/clip fields; its
 * derived quad is completed by the two cross terms below. Version-5 validation
 * is intentionally NOT applicable to this distinct descriptor. */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderAffineFrame */
typedef struct progpu_native_scene_shader_affine_frame {
    /* PROGPU_CSHARP_TYPE: SceneShaderSampleFrame */
    progpu_native_scene_shader_sample_frame placement;
    float source_m12;
    float source_m21;
    float quad_m12;
    float quad_m21;
} progpu_native_scene_shader_affine_frame;

/* Same immutable earlier-picture ownership as version 5; no caller texture,
 * opaque transform witness or evaluated-effect image is admitted. */
/* PROGPU_CSHARP_STRUCT: NativeMethods.SceneShaderEffectAffine */
typedef struct progpu_native_scene_shader_effect_affine {
    uint32_t struct_size;
    uint32_t version;
    uint32_t input_resource_index;
    uint32_t sampler_resource_index;
    uint32_t derivative_register;
    uint32_t flags;
    uint32_t reserved[2];
    /* PROGPU_CSHARP_TYPE: SceneShaderAffineFrame */
    progpu_native_scene_shader_affine_frame frame;
    /* PROGPU_CSHARP_TYPE: SceneShaderEffect */
    progpu_native_scene_shader_effect program;
} progpu_native_scene_shader_effect_affine;

/*
 * A bounded linear retained effect chain. Effects are evaluated in array
 * order, so effects[1] consumes effects[0]'s output. The engine copies all
 * descriptors before returning and never retains caller memory. revision
 * identifies the complete immutable chain independently from group content.
 */
typedef struct progpu_native_group_effect_chain {
    uint32_t struct_size;
    uint32_t effect_count;
    uint32_t revision;
    uint32_t reserved;
    const progpu_native_group_effect* effects;
} progpu_native_group_effect_chain;

/*
 * Optional per-draw state shared by every frame family. opacity multiplies
 * primitive alpha. group_opacity composites the whole frame family through a
 * pooled transparent layer. A nonzero caller-owned group_revision permits the
 * layer pixels to be reused until the caller changes that revision. clip_rect
 * is expressed in logical target coordinates and is applied to the final
 * group composite rather than baked into retained layer pixels.
 *
 * struct_size keeps ABI-v3 append compatibility: the original 32-byte prefix
 * defaults group_opacity to one and group_revision to zero; the 40-byte
 * prefix has group state but no common mask; the 48/44-byte mask prefix has
 * no group effect. The 56/48-byte effect prefix has no effect chain. The
 * 64/52-byte effect-chain prefix defaults group_blend_mode to SrcOver.
 */
typedef struct progpu_native_draw_state {
    uint32_t struct_size;
    uint32_t flags;
    float opacity;
    uint32_t reserved;
    progpu_native_image_rect clip_rect;
    float group_opacity;
    uint32_t group_revision;
    const progpu_native_group_mask* group_mask;
    const progpu_native_group_effect* group_effect;
    const progpu_native_group_effect_chain* group_effect_chain;
    uint32_t group_blend_mode;
    uint32_t reserved2;
} progpu_native_draw_state;

/* Actual initialized device texture limits. Version 1; no GPU submission,
 * adapter/default limit, system-DPI inference or allocation performed. */
/* PROGPU_CSHARP_STRUCT: Public.NativeCacheRasterLimits */
typedef struct progpu_native_cache_raster_limits {
    uint32_t struct_size;
    uint32_t version;
    uint32_t maximum_texture_width;
    uint32_t maximum_texture_height;
} progpu_native_cache_raster_limits;

/* Directly retained engine allocations, not driver residency or whole-device
 * usage. Borrowed views and opaque-format bytes are explicitly separate.
 * All dimensions/mips/samples use the actual live WebGPU resource descriptors. */
/* PROGPU_CSHARP_STRUCT: Public.NativeGpuMemorySnapshot */
typedef struct progpu_native_gpu_memory_snapshot {
    uint32_t struct_size;
    uint32_t unquantified_texture_count;
    uint64_t engine_id;
    uint64_t scene_id;
    uint64_t scene_generation;
    uint64_t submission_index;
    uint64_t owned_buffer_count;
    uint64_t owned_buffer_bytes;
    uint64_t owned_texture_count;
    uint64_t owned_texture_bytes;
    uint64_t borrowed_view_count;
    uint64_t retained_submission_batch_count;
    uint64_t inventory_storage_bytes;
} progpu_native_gpu_memory_snapshot;

typedef struct progpu_native_layer_metrics {
    uint32_t struct_size;
    uint32_t texture_width;
    uint32_t texture_height;
    uint32_t texture_generation;
    uint32_t allocation_count;
    uint32_t content_pass_count;
    uint32_t composite_pass_count;
    uint32_t cache_hit;
    uint64_t texture_bytes;
    uint64_t vertex_upload_bytes;
    uint64_t uniform_upload_bytes;
    uint32_t mask_kind;
    uint32_t mask_revision;
    uint32_t mask_bind_group_generation;
    uint32_t mask_bind_group_cache_hit;
    uint64_t mask_uniform_upload_bytes;
    uint32_t clip_path_count;
    uint32_t clip_rasterized_path_count;
    uint32_t clip_pass_count;
    uint32_t clip_cache_hit;
    uint64_t clip_path_upload_bytes;
    uint64_t clip_coverage_staging_bytes;
    uint64_t clip_texture_bytes;
    uint32_t effect_kind;
    uint32_t effect_revision;
    uint32_t effect_pass_count;
    uint32_t effect_cache_hit;
    uint64_t effect_uniform_upload_bytes;
    uint64_t effect_texture_bytes;
    uint32_t effect_count;
    uint32_t effect_chain_revision;
    uint32_t effect_texture_generation;
    uint32_t effect_allocation_count;
    uint32_t blend_mode;
    uint32_t blend_source_pass_count;
    uint32_t blend_pipeline_cache_hit;
    uint32_t blend_source_texture_generation;
    uint32_t blend_source_allocation_count;
    uint32_t reserved;
    uint64_t blend_source_texture_bytes;
} progpu_native_layer_metrics;

/*
 * width and height are physical target pixels. Rectangle coordinates are
 * logical pixels and dpi_scale maps logical coordinates to physical pixels.
 * target_view is borrowed for the duration of the call.
 */
typedef struct progpu_native_frame {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uintptr_t target_view;
    progpu_native_color clear_color;
    const progpu_native_rect* rects;
    size_t rect_count;
    const progpu_native_draw_state* draw_state;
} progpu_native_frame;

typedef struct progpu_native_frame_metrics {
    uint32_t struct_size;
    uint32_t draw_call_count;
    uint32_t vertex_count;
    uint32_t reserved;
    uint64_t vertex_upload_bytes;
    uint64_t uniform_upload_bytes;
    uint64_t submission_count;
} progpu_native_frame_metrics;

typedef struct progpu_native_analytic_frame {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uintptr_t target_view;
    progpu_native_color clear_color;
    const progpu_native_analytic_primitive* primitives;
    size_t primitive_count;
    const progpu_native_draw_state* draw_state;
} progpu_native_analytic_frame;

typedef struct progpu_native_analytic_frame_metrics {
    uint32_t struct_size;
    uint32_t draw_call_count;
    uint32_t vertex_count;
    uint32_t index_count;
    uint64_t vertex_upload_bytes;
    uint64_t index_upload_bytes;
    uint64_t uniform_upload_bytes;
    uint64_t submission_count;
} progpu_native_analytic_frame_metrics;

typedef struct progpu_native_geometry_frame {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uintptr_t target_view;
    progpu_native_color clear_color;
    const progpu_native_geometry_primitive* primitives;
    size_t primitive_count;
    uint32_t flags;
    /* Nonzero caller-owned content revision when retention is requested. */
    uint32_t reserved;
    const progpu_native_point* points;
    size_t point_count;
    const progpu_native_polyline* polylines;
    size_t polyline_count;
    const double* doubles;
    size_t double_count;
    const progpu_native_dash_style* dash_styles;
    size_t dash_style_count;
    const progpu_native_spline* splines;
    size_t spline_count;
    const progpu_native_draw_state* draw_state;
} progpu_native_geometry_frame;

typedef struct progpu_native_geometry_frame_metrics {
    uint32_t struct_size;
    uint32_t draw_call_count;
    uint32_t vertex_count;
    uint32_t index_count;
    uint64_t vertex_upload_bytes;
    uint64_t index_upload_bytes;
    uint64_t brush_upload_bytes;
    uint64_t uniform_upload_bytes;
    uint64_t submission_count;
    uint64_t payload_hash;
} progpu_native_geometry_frame_metrics;

typedef struct progpu_native_path_frame {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uintptr_t target_view;
    progpu_native_color clear_color;
    const progpu_native_path_fill* paths;
    size_t path_count;
    const progpu_native_path_segment* segments;
    size_t segment_count;
    uint32_t flags;
    /* Nonzero caller-owned content revision when retention is requested. */
    uint32_t content_revision;
    const progpu_native_draw_state* draw_state;
    /* Optional canonical postfix programs referenced by path records. */
    const progpu_native_path_boolean_node* boolean_nodes;
    size_t boolean_node_count;
} progpu_native_path_frame;

typedef struct progpu_native_path_frame_metrics {
    uint32_t struct_size;
    uint32_t draw_call_count;
    uint32_t vertex_count;
    uint32_t index_count;
    uint32_t rasterized_path_count;
    uint32_t atlas_width;
    uint32_t atlas_height;
    uint32_t atlas_generation;
    uint64_t vertex_upload_bytes;
    uint64_t index_upload_bytes;
    uint64_t brush_upload_bytes;
    uint64_t path_upload_bytes;
    uint64_t coverage_staging_bytes;
    uint64_t uniform_upload_bytes;
    uint64_t submission_count;
    uint64_t payload_hash;
} progpu_native_path_frame_metrics;

typedef struct progpu_native_glyph_frame {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uintptr_t target_view;
    progpu_native_color clear_color;
    const progpu_native_glyph_outline* outlines;
    size_t outline_count;
    const progpu_native_path_segment* segments;
    size_t segment_count;
    const progpu_native_positioned_glyph* glyphs;
    size_t glyph_count;
    uint32_t flags;
    uint32_t content_revision;
    const progpu_native_draw_state* draw_state;
} progpu_native_glyph_frame;

typedef struct progpu_native_glyph_frame_metrics {
    uint32_t struct_size;
    uint32_t draw_call_count;
    uint32_t glyph_count;
    uint32_t rasterized_glyph_count;
    uint32_t atlas_width;
    uint32_t atlas_height;
    uint32_t atlas_generation;
    uint32_t atlas_growth_count;
    uint64_t instance_upload_bytes;
    uint64_t outline_upload_bytes;
    uint64_t coverage_staging_bytes;
    uint64_t uniform_upload_bytes;
    uint64_t submission_count;
    uint64_t payload_hash;
} progpu_native_glyph_frame_metrics;

typedef struct progpu_native_image_frame {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    float dpi_scale;
    uintptr_t target_view;
    progpu_native_color clear_color;
    const uint8_t* rgba_pixels;
    size_t pixel_bytes;
    uint32_t image_width;
    uint32_t image_height;
    uint32_t row_bytes;
    uint32_t sampling;
    uint32_t image_revision;
    uint32_t content_revision;
    progpu_native_image_rect source_rect;
    progpu_native_image_rect destination_rect;
    progpu_native_affine_2d transform;
    float opacity;
    uint32_t reserved;
    /*
     * When PROGPU_NATIVE_IMAGE_SOURCE_EXTERNAL_VIEW is set, this is a
     * borrowed same-device WGPUTextureView. The engine retains the view until
     * it is replaced or destroyed. The caller must keep the underlying
     * texture alive and not destroy it during that interval.
     */
    uintptr_t external_source_view;
    uint32_t source_flags;
    uint32_t reserved2;
    /*
     * Optional borrowed same-device filterable mask view. Its red channel is
     * sampled over mask_destination_rect and multiplies source alpha. The
     * engine retains the view under the same lifetime rule as the source.
     */
    uintptr_t external_mask_view;
    uint32_t mask_width;
    uint32_t mask_height;
    progpu_native_image_rect mask_destination_rect;
    uint32_t mask_revision;
    uint32_t mask_sampling;
    const progpu_native_draw_state* draw_state;
    /*
     * Additive full-sampler extension. Older callers ending at draw_state use
     * cubic B=0/C=0.5 and anisotropy one. Zero anisotropy canonicalizes to
     * one; LinearMipmap otherwise accepts one through sixteen and every other
     * mode requires one. Upload-backed images own only
     * the base mip while an external view may expose a producer-owned chain.
     */
    float cubic_b;
    float cubic_c;
    uint32_t max_anisotropy;
    uint32_t reserved3;
} progpu_native_image_frame;

typedef struct progpu_native_image_frame_metrics {
    uint32_t struct_size;
    uint32_t draw_call_count;
    uint32_t vertex_count;
    uint32_t index_count;
    uint32_t texture_generation;
    uint32_t reserved;
    uint64_t vertex_upload_bytes;
    uint64_t index_upload_bytes;
    uint64_t texture_upload_bytes;
    uint64_t uniform_upload_bytes;
    uint64_t submission_count;
    uint64_t payload_hash;
} progpu_native_image_frame_metrics;

/* Canonical adapter classes ranked DiscreteGpu > IntegratedGpu > VirtualGpu > Unknown > Cpu. */
typedef enum progpu_native_adapter_type {
    PROGPU_NATIVE_ADAPTER_DISCRETE_GPU = 0,
    PROGPU_NATIVE_ADAPTER_INTEGRATED_GPU = 1,
    PROGPU_NATIVE_ADAPTER_VIRTUAL_GPU = 2,
    PROGPU_NATIVE_ADAPTER_CPU = 3,
    PROGPU_NATIVE_ADAPTER_UNKNOWN = 4
} progpu_native_adapter_type;

/* Software CPU driver selection preference mirrored with C# WgpuSoftwareDriverPreference and Rust SoftwareDriverPreference. */
typedef enum progpu_native_software_driver_preference {
    PROGPU_NATIVE_SOFTWARE_DRIVER_AUTO = 0,
    PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_VROOOM = 1,
    PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_LAVAPIPE = 2,
    PROGPU_NATIVE_SOFTWARE_DRIVER_DISALLOW = 3
} progpu_native_software_driver_preference;

/* Concrete software CPU driver family identified from adapter metadata and Vulkan VkDriverId. */
typedef enum progpu_native_software_driver_kind {
    PROGPU_NATIVE_SOFTWARE_KIND_NONE = 0,
    PROGPU_NATIVE_SOFTWARE_KIND_GOOGLE_VROOOM = 1,
    PROGPU_NATIVE_SOFTWARE_KIND_MESA_LAVAPIPE = 2,
    PROGPU_NATIVE_SOFTWARE_KIND_MICROSOFT_WARP = 3,
    PROGPU_NATIVE_SOFTWARE_KIND_SWIFTSHADER = 4,
    PROGPU_NATIVE_SOFTWARE_KIND_OTHER = 5
} progpu_native_software_driver_kind;

PROGPU_NATIVE_API uint32_t progpu_native_adapter_identify_software_driver(
    uint32_t adapter_type,
    const char* adapter_name,
    const char* driver_description,
    uint32_t driver_id);
PROGPU_NATIVE_API int32_t progpu_native_adapter_score_candidate(
    uint32_t adapter_type,
    const char* adapter_name,
    const char* driver_description,
    uint32_t driver_id,
    uint8_t force_fallback_adapter,
    uint32_t software_driver_preference);
PROGPU_NATIVE_API size_t progpu_native_adapter_format_software_telemetry(
    uint32_t adapter_type,
    const char* adapter_name,
    const char* driver_description,
    uint32_t driver_id,
    char* destination,
    size_t destination_size);
PROGPU_NATIVE_API uint8_t progpu_native_adapter_is_hardware_qualified(
    uint32_t adapter_type,
    const char* observed_presentation_path);

PROGPU_NATIVE_API uint32_t progpu_native_get_abi_version(void);
PROGPU_NATIVE_API uint8_t progpu_native_get_info(
    progpu_native_engine_info* info);
PROGPU_NATIVE_API progpu_native_status progpu_native_scene_validate(
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_create(
    const progpu_native_engine_options* options,
    progpu_native_engine** engine);
PROGPU_NATIVE_API void progpu_native_engine_destroy(
    progpu_native_engine* engine);
/*
 * Makes the calling thread the owner thread of the engine and of the engines
 * it owns. The engine keeps no thread-local state: owner-thread affinity is
 * its guard against concurrent entry. A host that serializes every engine
 * call under one lock, and renders from more than one thread under it (a
 * render thread and the thread of a synchronous resize), adopts the engine
 * on the thread that enters next. The caller guarantees that no other thread
 * is inside the engine, or enters it, until this thread has left it. Performs
 * no WebGPU call and is valid after a device loss.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_adopt_owner_thread(
    progpu_native_engine* engine);
/*
 * Owner-thread host hook for an asynchronously reported device loss. It is
 * idempotent and performs no WebGPU calls. Every subsequent GPU operation
 * fails with DEVICE_LOST while scene updates may still replace the retained
 * CPU snapshot. Recreate transactionally clones that snapshot into a fresh
 * device-domain engine; the caller destroys the terminal source afterwards.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_mark_device_lost(
    progpu_native_engine* engine);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_recreate(
    const progpu_native_engine* source,
    const progpu_native_engine_options* options,
    progpu_native_engine** replacement);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_update_scene(
    progpu_native_engine* engine,
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* metrics);
/*
 * The next generation of the retained scene as the bytes that differ from it.
 * ranges are ascending and do not overlap; bytes holds their new content in
 * that order. Every byte past the end of the retained stream is in a range.
 * The patched stream goes through the validation of update_scene: a delta
 * that does not follow the retained scene, or a patched stream that does not
 * validate, leaves the retained scene as it was.
 */
typedef struct progpu_native_scene_delta_range {
    uint64_t offset;
    uint64_t size;
} progpu_native_scene_delta_range;

typedef struct progpu_native_scene_delta {
    uint32_t struct_size;
    uint32_t range_count;
    uint64_t scene_id;
    uint64_t base_generation;
    uint64_t stream_size;
    const progpu_native_scene_delta_range* ranges;
    const void* bytes;
    uint64_t byte_count;
} progpu_native_scene_delta;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_update_scene_delta(
    progpu_native_engine* engine,
    const progpu_native_scene_delta* delta,
    progpu_native_scene_metrics* metrics);

/*
 * Scenes kept per target. With a budget above zero an engine keeps the streams of the scenes
 * it is not rendering, up to that many bytes (the scene used longest ago goes first): a frame
 * or an update names a scene by its id and finds it, with its generation rules, as its target
 * left it. An unchanged stream of a kept scene is a snapshot hit. The family buffers, the
 * pipelines, the glyph atlas and the coverage cache stay shared by the scenes. Zero (the
 * default) keeps only the scene last updated. A kept scene does not survive device recovery.
 */
typedef struct progpu_native_scene_store_metrics {
    uint32_t struct_size;
    uint32_t kept_scene_count;
    uint64_t kept_scene_bytes;
    uint64_t budget_bytes;
} progpu_native_scene_store_metrics;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_scene_budget(
    progpu_native_engine* engine,
    uint64_t bytes);
/* Forgets a kept scene; the active scene and an unknown id are left alone. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_release_scene(
    progpu_native_engine* engine,
    uint64_t scene_id);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_scene_store_metrics(
    const progpu_native_engine* engine,
    progpu_native_scene_store_metrics* metrics);

/*
 * What the page uploads of the frames rendered with
 * PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES cost since the last call, for
 * measurements. shifted_bytes are the uploaded bytes whose content was found at
 * another offset of the same page, in windows of 256 bytes: what an insertion or
 * removal earlier in the page moved. shifted_nanoseconds is the time of the writes
 * shared out by bytes, so it is an estimate. counting_nanoseconds is the time spent
 * finding the shifted bytes, which the stage it ran in includes;
 * counting_in_encode_nanoseconds is the part of it inside the encode stage.
 */
typedef struct progpu_native_upload_counters {
    uint32_t struct_size;
    uint32_t reserved;
    uint64_t uploaded_bytes;
    uint64_t shifted_bytes;
    uint64_t upload_nanoseconds;
    uint64_t shifted_nanoseconds;
    uint64_t counting_nanoseconds;
    uint64_t counting_in_encode_nanoseconds;
} progpu_native_upload_counters;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_take_upload_counters(
    progpu_native_engine* engine,
    progpu_native_upload_counters* counters);
/*
 * Registers glyph outlines by key, for glyph resources that name outlines
 * instead of carrying them. The engine copies the segments. A key registered
 * before with the same bounds and segments is left as it is; with other
 * content the call fails with INVALID_ARGUMENT and registers nothing. The
 * call needs no device and is valid after device loss; a replacement engine
 * and the engine's nested picture renderers see the same outlines. A frame
 * that names a key the engine does not hold fails with INVALID_ARGUMENT when
 * it is rendered.
 */
PROGPU_NATIVE_API progpu_native_status
progpu_native_engine_register_glyph_outlines(
    progpu_native_engine* engine,
    const progpu_native_registered_glyph_outline* outlines,
    size_t outline_count,
    const progpu_native_path_segment* segments,
    size_t segment_count);
/*
 * Forgets every outline registered under one face number. The number is not
 * accepted by a later registration on this engine. Coverage already in the
 * glyph atlas is dropped with the atlas, not here.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_release_glyph_face(
    progpu_native_engine* engine,
    uint64_t face);
PROGPU_NATIVE_API progpu_native_status
progpu_native_engine_bind_scene_external_images(
    progpu_native_engine* engine,
    const progpu_native_scene_external_image_binding* bindings,
    size_t binding_count);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_scene(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    progpu_native_scene_frame_metrics* metrics);
/* Descriptor for one pre-culled horizontal render band [y0, y1) in physical
 * target rows. The stream bytes remain caller-owned for the duration of
 * progpu_native_engine_render_scene_bands_borrowed. */
typedef struct progpu_native_scene_band {
    uint32_t struct_size;
    uint32_t flags;
    uint32_t y0;
    uint32_t y1;
    const void* stream;
    size_t stream_size;
    uint64_t scene_id;
    uint64_t generation;
} progpu_native_scene_band;

/* Renders a scene stream directly from caller-owned memory for the duration of the call
 * without copying or retaining the stream bytes inside the engine. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_scene_borrowed(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* frame_metrics);
/* Renders an array of caller-owned pre-culled horizontal band streams into the
 * target using exact band damage scissors without copying or retaining stream
 * bytes. Validates all band descriptors before rendering. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_scene_bands_borrowed(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    const progpu_native_scene_band* bands,
    size_t band_count,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* frame_metrics);
/* Releases retained scene snapshots, compiled staging vectors, upload mirrors, and
 * per-scene GPU buffers while keeping the device, pipelines, and atlases ready for reuse. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_trim_memory(
    progpu_native_engine* engine);
/* Schedules a full-frame texture-to-texture copy on the same command encoder as the next
 * progpu_native_engine_render_scene call (consumed once), eliminating a second queue submit
 * when presenting from a retained backing texture to a swapchain drawable. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_present_copy(
    progpu_native_engine* engine,
    uintptr_t source_texture,
    uintptr_t destination_texture);
/*
 * Retained groups (docs/native/retained-groups.md). A group is a node of a
 * tree the host owns and names by a nonzero id, with its own content: a
 * complete scene stream in the group's coordinates. A frame of such a host is
 * a delta: a scene stream whose header flags hold
 * PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA, no resources, and one command per
 * record. Each command's payload is a progpu_native_scene_group_record in the
 * arena; a GROUP_CONTENT record names its fragment, a scene stream, by an
 * absolute offset and size inside the delta. The records apply in order; the
 * whole delta is checked first, and a delta that fails leaves the tree as it
 * was. Group 0 is the root: it has no content and cannot be removed.
 */
#if defined(__cplusplus)
enum : uint32_t {
#else
enum {
#endif
    PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA = 1U,
    PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD = 64U,
    PROGPU_NATIVE_SCENE_COMMAND_GROUP_REMOVE = 65U,
    PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT = 66U,
    PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES = 67U,
    PROGPU_NATIVE_SCENE_COMMAND_GROUP_MOVE = 68U,
    PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM = 1U,
    PROGPU_NATIVE_GROUP_PROPERTY_CLIP = 2U,
    PROGPU_NATIVE_GROUP_PROPERTY_OPACITY = 4U,
    PROGPU_NATIVE_GROUP_CLIP_NONE = 0U,
    PROGPU_NATIVE_GROUP_CLIP_RECTANGLE = 1U,
    PROGPU_NATIVE_GROUP_CLIP_ROUNDED_RECTANGLE = 2U,
    PROGPU_NATIVE_GROUP_APPEND = 0xFFFFFFFFU
};

/* What GROUP_ADD sets and GROUP_PROPERTIES changes (the fields mask names).
 * The transform maps the group's coordinates to its parent's; the clip is in
 * the group's coordinates; the opacity applies to the group as a whole. */
typedef struct progpu_native_scene_group_properties {
    uint32_t mask;
    uint32_t clip_kind;
    progpu_native_affine_2d transform;
    progpu_native_image_rect clip_rect;
    float clip_radius_x;
    float clip_radius_y;
    float opacity;
    uint32_t reserved;
} progpu_native_scene_group_properties;

/* index: the place among the parent's children for GROUP_ADD and GROUP_MOVE,
 * or PROGPU_NATIVE_GROUP_APPEND for the end. */
typedef struct progpu_native_scene_group_record {
    uint32_t struct_size;
    uint32_t index;
    uint64_t group_id;
    uint64_t parent_id;
    uint32_t fragment_offset;
    uint32_t fragment_size;
    progpu_native_scene_group_properties properties;
} progpu_native_scene_group_record;

typedef struct progpu_native_group_delta_metrics {
    uint32_t struct_size;
    /* PROGPU_CSHARP_TYPE: NativeSceneValidationError */
    uint32_t validation_error;
    uint32_t error_record;
    uint32_t record_count;
    uint64_t group_count;
    uint64_t content_bytes;
    uint64_t contents_replaced;
    uint64_t contents_unchanged;
} progpu_native_group_delta_metrics;

typedef struct progpu_native_group_info {
    uint32_t struct_size;
    uint32_t index;
    uint64_t parent_id;
    uint64_t child_count;
    uint64_t content_size;
    uint64_t content_hash;
    progpu_native_scene_group_properties properties;
} progpu_native_group_info;

/*
 * apply_group_delta: checks a delta and applies it to the tree of its scene
 * (the header's scene_id). Owner-thread affine. metrics may be null; on a
 * refused delta it names the record and the error.
 * get_group: the place, properties and content of one group of a scene;
 * INVALID_ARGUMENT when the scene or the group does not exist.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_apply_group_delta(
    progpu_native_engine* engine,
    const void* delta,
    size_t delta_size,
    progpu_native_group_delta_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_group(
    progpu_native_engine* engine,
    uint64_t scene_id,
    uint64_t group_id,
    progpu_native_group_info* info);

/*
 * The memory of an engine by owner, for measurement and diagnostics
 * (docs/native/retained-groups.md, Memory). GPU owners count the bytes of the
 * buffers and textures the engine holds (as get_gpu_memory_snapshot, each
 * resource under the first owner that names it); CPU owners count the heap
 * bytes the capacity of the engine's containers reserves. objects counts the
 * buffers and textures of a GPU owner, and the containers or entries of a CPU
 * owner. Owner-thread affine; it walks every group, so it is not for frames.
 */
typedef enum progpu_native_memory_owner {
    PROGPU_NATIVE_MEMORY_GPU_GLYPH_ATLAS = 0,
    PROGPU_NATIVE_MEMORY_GPU_COLOR_GLYPH_ATLAS = 1,
    PROGPU_NATIVE_MEMORY_GPU_PATH_ATLAS = 2,
    PROGPU_NATIVE_MEMORY_GPU_CLIP = 3,
    PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES = 4,
    PROGPU_NATIVE_MEMORY_GPU_GROUP_OWN = 5,
    PROGPU_NATIVE_MEMORY_GPU_GROUP_SLOTS = 6,
    PROGPU_NATIVE_MEMORY_GPU_SCENE = 7,
    PROGPU_NATIVE_MEMORY_GPU_LAYERS = 8,
    PROGPU_NATIVE_MEMORY_GPU_RASTER_STAGING = 9,
    PROGPU_NATIVE_MEMORY_GPU_OTHER = 10,
    PROGPU_NATIVE_MEMORY_CPU_GROUP_TREES = 11,
    PROGPU_NATIVE_MEMORY_CPU_GROUP_STREAMS = 12,
    PROGPU_NATIVE_MEMORY_CPU_GROUP_COMPILED = 13,
    PROGPU_NATIVE_MEMORY_CPU_GROUP_MIRRORS = 14,
    PROGPU_NATIVE_MEMORY_CPU_GROUP_PAGES = 15,
    PROGPU_NATIVE_MEMORY_CPU_SCENE = 16,
    PROGPU_NATIVE_MEMORY_CPU_GLYPH_CACHE = 17,
    PROGPU_NATIVE_MEMORY_CPU_PATH_CACHE = 18,
    PROGPU_NATIVE_MEMORY_CPU_PARKED_SCENES = 19,
    PROGPU_NATIVE_MEMORY_OWNER_COUNT = 20
} progpu_native_memory_owner;

typedef struct progpu_native_memory_census {
    uint32_t struct_size;
    uint32_t owner_count;
    uint64_t bytes[PROGPU_NATIVE_MEMORY_OWNER_COUNT];
    uint64_t objects[PROGPU_NATIVE_MEMORY_OWNER_COUNT];
    /* Bind groups and render bundles the compiled scenes and group pages own. */
    uint64_t bind_groups;
    uint64_t render_bundles;
    /* The coverage atlas of glyphs: its edge in texels, the tiles it keeps, the
     * texels those tiles cover with their gutters of two texels, and the texels
     * of the rows its shelf packing has opened (its height in use times its
     * edge). */
    uint64_t glyph_atlas_edge;
    uint64_t glyph_atlas_tiles;
    uint64_t glyph_atlas_tile_texels;
    uint64_t glyph_atlas_row_texels;
    uint64_t glyph_atlas_epoch;
    uint64_t glyph_atlas_growths;
    /* Since the engine was made: tiles rasterized into the atlas, the bytes
     * uploaded for that work (uniforms, records and outline segments), the
     * calls that had raster work, the outlines found in the atlas, and the
     * times the atlas was cleared. */
    uint64_t glyph_tiles_rasterized;
    uint64_t glyph_raster_upload_bytes;
    uint64_t glyph_raster_batches;
    uint64_t glyph_tiles_reused;
    uint64_t glyph_atlas_clears;
    /* The path atlas: its edge and the tiles its cache keeps. */
    uint64_t path_atlas_edge;
    uint64_t path_atlas_tiles;
} progpu_native_memory_census;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_memory_census(
    progpu_native_engine* engine,
    progpu_native_memory_census* census);

/*
 * One call per frame: the scene stream a host wrote on its side (with the
 * builder, or the Rust writer of progpu-native), installed and rendered. The
 * stream is validated once, as progpu_native_engine_update_scene does: a stream
 * equal to the one installed is not validated again, and a stream of a scene
 * another target keeps only becomes active. The frame's scene_id and
 * generation are taken from the stream's header; its other fields are those
 * of progpu_native_engine_render_scene. Resources the stream names by identity
 * (external images, registered glyph outlines) are registered before, with
 * their own calls. scene_metrics may be null. On a failed update nothing is
 * rendered and the scene installed before stays.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_submit_scene_stream(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* frame_metrics);
/*
 * Begins one retained-scene GPU hit test and returns a monotonically
 * increasing request token. The query point, region_max, root_node_index,
 * flags, and low sixteen-bit result capacity are caller-owned. Retained array
 * counts are filled from the immutable scene resource by the engine. At most
 * one request may be in flight per engine. The command submits once and maps
 * readback asynchronously; browser callers must poll from later event-loop
 * turns and must never block the WebGPU callback queue.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_begin_hit_test(
    progpu_native_engine* engine,
    const progpu_native_hit_test_query* query,
    uint64_t* request_token);
/*
 * Polls one request without blocking. When complete is zero no other output
 * is modified. On completion summary receives traversal counters and Hit
 * stores the total hit count when list capacity is nonzero; for a zero-list
 * query summary is instead the topmost hit. result_count receives the number
 * of ordered list records copied, and the request is retired. A null results
 * pointer with zero capacity explicitly discards the ordered list while still
 * retiring the request.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_poll_hit_test(
    progpu_native_engine* engine,
    uint64_t request_token,
    progpu_native_hit_test_result* results,
    uint32_t result_capacity,
    uint32_t* result_count,
    progpu_native_hit_test_result* summary,
    uint8_t* complete);
/*
 * Desktop owner-thread completion of a previously begun query, using the same
 * ordered results, summary and discard contracts as poll_hit_test. SUCCESS
 * means the request has completed and retired. This waits for the map callback,
 * not just submission completion; it never pumps host application callbacks.
 * Browser builds return UNSUPPORTED without consuming the request. Invalid
 * arguments or failure to complete the wait also preserve the pending token so
 * the caller may poll it later or dispose the engine. A terminal map failure
 * retires the request, as in poll_hit_test. No CPU hit-test fallback is used.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_wait_hit_test(
    progpu_native_engine* engine,
    uint64_t request_token,
    progpu_native_hit_test_result* results,
    uint32_t result_capacity,
    uint32_t* result_count,
    progpu_native_hit_test_result* summary);
/* Reads the installed scene's index metadata without uploading or querying it.
 * Absent index: has_index and uploaded are zero and index is zero-initialized.
 * uploaded describes this exact scene's retained GPU index, not pipeline setup.
 * Owner-thread affine; index layout is the existing canonical scene record. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_hit_test_index(
    progpu_native_engine* engine,
    progpu_native_scene_hit_test_index* index,
    uint8_t* has_index,
    uint8_t* uploaded);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render(
    progpu_native_engine* engine,
    const progpu_native_frame* frame,
    progpu_native_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_analytic(
    progpu_native_engine* engine,
    const progpu_native_analytic_frame* frame,
    progpu_native_analytic_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_geometry(
    progpu_native_engine* engine,
    const progpu_native_geometry_frame* frame,
    progpu_native_geometry_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_paths(
    progpu_native_engine* engine,
    const progpu_native_path_frame* frame,
    progpu_native_path_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_glyphs(
    progpu_native_engine* engine,
    const progpu_native_glyph_frame* frame,
    progpu_native_glyph_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_render_image(
    progpu_native_engine* engine,
    const progpu_native_image_frame* frame,
    progpu_native_image_frame_metrics* metrics);
/*
 * Returns the backend submission index of the most recently submitted frame.
 * The zero value means that this engine has not submitted work yet.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_last_submission(
    progpu_native_engine* engine,
    uint64_t* submission_index);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_layer_metrics(
    progpu_native_engine* engine,
    progpu_native_layer_metrics* metrics);

/*
 * What the engine did in its last frame and what it cost, for a host's own
 * measurements. A frame is one outermost render call of the engine
 * (progpu_native_engine_render_scene, or another progpu_native_engine_render
 * call), together with the calls the host made since the frame before it:
 * updates of the scene, registrations, image uploads. What
 * progpu_native_engine_create made is in the totals only, not in the first
 * frame. The engine counts into a
 * frame as it works and publishes the frame when that render call returns; the
 * counters of the next frame start at zero then. Work inside a frame, such as
 * the glyph runs and nested pictures of a scene, is part of that frame. No
 * flag is needed and nothing is logged; counting is an increment where the
 * work happens, and each pipeline or shader module creation is timed.
 *
 * struct_size comes first: a caller passes the size of the structure it knows,
 * at least through glyph_atlas_growths, and the engine fills that much and
 * writes the size it filled. Fields added later go at the end.
 *
 * Pipelines
 *   render_pipelines_created, compute_pipelines_created: pipelines the frame
 *     created, wherever the engine made them (eager resources made on first
 *     use, caches of blend, effect and 3D pipelines).
 *   pipeline_create_nanoseconds: CPU time inside those creations.
 *   shader_modules_created, shader_module_create_nanoseconds: the same for
 *     shader modules, counted apart from the pipelines.
 *   render_pipelines_total, compute_pipelines_total, shader_modules_total:
 *     created since the engine was created, including those of
 *     progpu_native_engine_create. Never reset.
 * Uploads
 *   buffer_upload_bytes, buffer_write_count: bytes and calls of the buffer
 *     writes of the frame (vertices, instances, uniforms, brushes, pages).
 *   texture_upload_bytes, texture_write_count: the same for texture writes.
 *   page_shift_bytes: uploaded bytes that only moved within a retained page;
 *     zero until the retained pages count them.
 * Encoding
 *   render_pass_count, compute_pass_count: passes begun.
 *   draw_call_count: draws recorded on the CPU, into passes and into render
 *     bundles that were encoded.
 *   dispatch_count: compute dispatches.
 *   render_bundles_replayed: bundles executed in passes.
 *   render_bundles_encoded: bundles encoded again (finished) in the frame.
 *   submit_count: queue submissions.
 *   encode_nanoseconds: CPU time from the first command encoder of each
 *     submission to that submission, summed over the frame.
 * Glyphs
 *   glyphs_rasterized: glyph rasters the frame computed into the atlas.
 *   glyph_atlas_pages: glyph atlas textures the engine holds after the frame.
 *   glyph_atlas_evictions: times the atlas was full and its tiles were
 *     forgotten to make room.
 *   glyph_atlas_growths: times the atlas doubled its size.
 * Groups
 *   groups_reencoded, groups_reused, groups_removed: reserved for retained
 *     groups, zero until they exist.
 * Prewarm (progpu_native_engine_prewarm)
 *   prewarm_waits, prewarm_wait_nanoseconds: draws that needed a pipeline the
 *     prewarm was making at that moment, and the time they waited for it. A
 *     pipeline the prewarm already made is counted by neither: it is not
 *     created (render_pipelines_created stays zero for it).
 *
 * frame_index counts the frames published, starting at 1; zero means no frame
 * has been published. Owner-thread affine. Reading does not reset anything.
 */
typedef struct progpu_native_frame_counters {
    uint32_t struct_size;
    uint32_t reserved;
    uint64_t frame_index;
    uint64_t render_pipelines_created;
    uint64_t compute_pipelines_created;
    uint64_t pipeline_create_nanoseconds;
    uint64_t shader_modules_created;
    uint64_t shader_module_create_nanoseconds;
    uint64_t render_pipelines_total;
    uint64_t compute_pipelines_total;
    uint64_t shader_modules_total;
    uint64_t buffer_upload_bytes;
    uint64_t buffer_write_count;
    uint64_t texture_upload_bytes;
    uint64_t texture_write_count;
    uint64_t page_shift_bytes;
    uint64_t render_pass_count;
    uint64_t compute_pass_count;
    uint64_t draw_call_count;
    uint64_t dispatch_count;
    uint64_t render_bundles_replayed;
    uint64_t render_bundles_encoded;
    uint64_t submit_count;
    uint64_t encode_nanoseconds;
    uint64_t glyphs_rasterized;
    uint64_t glyph_atlas_pages;
    uint64_t glyph_atlas_evictions;
    uint64_t glyph_atlas_growths;
    uint64_t groups_reencoded;
    uint64_t groups_reused;
    uint64_t groups_removed;
    uint64_t prewarm_waits;
    uint64_t prewarm_wait_nanoseconds;
} progpu_native_frame_counters;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_read_frame_counters(
    progpu_native_engine* engine,
    progpu_native_frame_counters* counters);

/*
 * The record of the pipelines a host used (docs/native/pipelines.md). Every
 * pipeline the engine creates is named by a key: its family, which pipeline of
 * the family, the colour format it writes and, for pipelines of a program the
 * host supplies, the program's hash. The engine notes each key the first time
 * it is used. The record is those keys in that order, after a header that
 * names the engine's build (a hash of its shader sources and ABI version), the
 * adapter (a hash of the device's limits) and the target format. The engine
 * does no file I/O: the host stores the bytes and gives them back on its next
 * start.
 *
 * write_pipeline_record: *written receives the size of the record. With a
 * null buffer or a capacity smaller than that, nothing is written and the
 * call returns INVALID_ARGUMENT; ask with a null buffer first.
 *
 * read_pipeline_record: stores the keys of a record for the prewarm of the
 * pipelines before their first draw. A record of another build, adapter or
 * target format, or a truncated one, is ignored, which is not an error: it
 * stores no keys and returns SUCCESS. Keys of families this build does not
 * have are skipped. A later call replaces the keys stored before.
 *
 * get_pipeline_record_info: how many keys were noted and stored, how many
 * requests of a key reused a kept pipeline, and key_mismatches, the requests
 * whose key named a pipeline that differs from the one asked for (zero unless
 * the engine has a defect; the pipeline is then made and not reused).
 * All three are owner-thread affine.
 */
typedef struct progpu_native_pipeline_record_info {
    uint32_t struct_size;
    uint32_t reserved;
    uint64_t used_keys;
    uint64_t stored_keys;
    uint64_t reused_pipelines;
    uint64_t key_mismatches;
} progpu_native_pipeline_record_info;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_write_pipeline_record(
    progpu_native_engine* engine,
    void* buffer,
    size_t capacity,
    size_t* written);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_read_pipeline_record(
    progpu_native_engine* engine,
    const void* bytes,
    size_t length);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_pipeline_record_info(
    progpu_native_engine* engine,
    progpu_native_pipeline_record_info* info);

/*
 * Pipelines made before their first draw (docs/native/pipelines.md). The
 * engines of one device share a store of pipelines and shader modules: a
 * pipeline or module one engine made is given to the others, and a draw that
 * needs a pipeline another thread is making waits for that one.
 *
 * prewarm: starts making, on a worker thread with an engine of its own on the
 * same device, the pipelines of the record given to read_pipeline_record, or
 * without a record the common set (the families of ordinary content). It
 * returns at once. Keys whose family the prewarm cannot make from a key (host
 * programs and a few parametric families) are skipped; their first draw makes
 * them. One prewarm runs per device at a time; a call while one runs returns
 * SUCCESS and starts nothing. The engine can render while it runs.
 *
 * get_prewarm_status: running, and the keys queued, made and skipped by the
 * last prewarm of the device, with its duration. wait_prewarm returns when no
 * prewarm runs. Owner-thread affine.
 */
typedef struct progpu_native_prewarm_status {
    uint32_t struct_size;
    uint32_t running;
    uint64_t queued;
    uint64_t made;
    uint64_t skipped;
    uint64_t nanoseconds;
} progpu_native_prewarm_status;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_prewarm(
    progpu_native_engine* engine);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_prewarm_step(
    progpu_native_engine* engine,
    uint32_t max_families,
    uint32_t* remaining_out);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_prewarm_status(
    progpu_native_engine* engine,
    progpu_native_prewarm_status* status);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_wait_prewarm(
    progpu_native_engine* engine);

/* Owner-thread, quiescent API-boundary snapshot. Does not submit, wait, purge,
 * map, or read GPU contents. O(R log R) work and retained O(R) scratch for R
 * resource references; no allocation after the inventory high-water mark. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_gpu_memory_snapshot(
    progpu_native_engine* engine,
    progpu_native_gpu_memory_snapshot* snapshot);

/*
 * VRAM budget governance, Xbox Suspend/Constrained trim, zero-allocation steady-state
 * frame mode, and PIX / RenderDoc / Tracy GPU profiler marker hooks (Epic E1.6).
 */
/* PROGPU_CSHARP_STRUCT: NativeMethods.MemoryBudgetOptions */
typedef struct progpu_native_memory_budget_options {
    uint32_t struct_size;
    uint32_t flags;
    uint64_t max_gpu_bytes;
    uint64_t max_staging_bytes;
    uint64_t suspend_target_bytes;
} progpu_native_memory_budget_options;

/* PROGPU_CSHARP_STRUCT: NativeMethods.FrameAllocStats */
typedef struct progpu_native_frame_alloc_stats {
    uint32_t struct_size;
    uint32_t zero_alloc_enabled;
    uint64_t steady_state_frames;
    uint64_t heap_allocs_last_frame;
    uint64_t heap_allocs_total;
    uint64_t ring_buffer_capacity_bytes;
    uint64_t ring_buffer_peak_bytes;
    uint32_t ring_slot_count;
    uint32_t active_ring_slot;
} progpu_native_frame_alloc_stats;

typedef enum progpu_native_profiler_backend {
    PROGPU_NATIVE_PROFILER_NONE = 0U,
    PROGPU_NATIVE_PROFILER_PIX = 1U,
    PROGPU_NATIVE_PROFILER_RENDERDOC = 2U,
    PROGPU_NATIVE_PROFILER_TRACY = 3U,
    PROGPU_NATIVE_PROFILER_CUSTOM = 4U
} progpu_native_profiler_backend;

typedef struct progpu_native_profiler_hooks {
    uint32_t struct_size;
    uint32_t backend;
    uint32_t flags;
    uint32_t reserved;
    void* user_data;
    void (*begin_event)(void* user_data, uint32_t color_rgba, const char* label);
    void (*end_event)(void* user_data);
    void (*set_marker)(void* user_data, uint32_t color_rgba, const char* label);
} progpu_native_profiler_hooks;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_memory_budget(
    progpu_native_engine* engine,
    const progpu_native_memory_budget_options* options);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_memory_budget(
    const progpu_native_engine* engine,
    progpu_native_memory_budget_options* options);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_trim_for_suspend(
    progpu_native_engine* engine,
    uint64_t* freed_bytes);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_zero_alloc_mode(
    progpu_native_engine* engine,
    uint8_t enabled,
    uint64_t ring_capacity_bytes);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_frame_alloc_stats(
    const progpu_native_engine* engine,
    progpu_native_frame_alloc_stats* stats);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_profiler_hooks(
    progpu_native_engine* engine,
    const progpu_native_profiler_hooks* hooks);

/*
 * HDR compositing (scRGB FP16 & HDR10 ST.2084 PQ BT.2020), AMD FSR 4.1.2 / Lite
 * & Frame-Gen HUD-less overlay, and colorblind Daltonization/Simulation (Epic E3).
 */
typedef enum progpu_native_hdr_color_space {
    PROGPU_NATIVE_HDR_COLOR_SPACE_SDR_SRGB = 0U,
    PROGPU_NATIVE_HDR_COLOR_SPACE_SCRGB_LINEAR = 1U,
    PROGPU_NATIVE_HDR_COLOR_SPACE_HDR10_PQ_BT2020 = 2U
} progpu_native_hdr_color_space;

typedef enum progpu_native_hdr_composite_mode {
    PROGPU_NATIVE_HDR_COMPOSITE_POST_TONEMAP = 0U,
    PROGPU_NATIVE_HDR_COMPOSITE_PRE_TONEMAP_DIEGETIC = 1U
} progpu_native_hdr_composite_mode;

/* PROGPU_CSHARP_STRUCT: NativeMethods.HdrOptions */
typedef struct progpu_native_hdr_options {
    uint32_t struct_size;
    uint32_t color_space;
    uint32_t composite_mode;
    float paper_white_nits;
    float max_luminance_nits;
    float min_luminance_nits;
    float sdr_white_scale_override;
    uint32_t flags;
} progpu_native_hdr_options;

typedef enum progpu_native_fsr_mode {
    PROGPU_NATIVE_FSR_MODE_OFF = 0U,
    PROGPU_NATIVE_FSR_MODE_4_1_2_POST_UPSCALE = 1U,
    PROGPU_NATIVE_FSR_MODE_4_1_2_LITE_HANDHELD = 2U,
    PROGPU_NATIVE_FSR_MODE_FRAME_GEN_HUDLESS = 3U
} progpu_native_fsr_mode;

/* PROGPU_CSHARP_STRUCT: NativeMethods.UpscaleOptions */
typedef struct progpu_native_upscale_options {
    uint32_t struct_size;
    uint32_t mode;
    uint32_t emit_reactive_mask;
    uint32_t skip_clean_frames;
    uint32_t preserve_upscaled_target;
    float reactive_mask_strength;
    uint64_t hud_layer_generation;
    uint64_t reserved;
} progpu_native_upscale_options;

typedef enum progpu_native_color_vision_mode {
    PROGPU_NATIVE_COLOR_VISION_NONE = 0U,
    PROGPU_NATIVE_COLOR_VISION_PROTANOPIA = 1U,
    PROGPU_NATIVE_COLOR_VISION_DEUTERANOPIA = 2U,
    PROGPU_NATIVE_COLOR_VISION_TRITANOPIA = 3U,
    PROGPU_NATIVE_COLOR_VISION_ACHROMATOPSIA = 4U
} progpu_native_color_vision_mode;

/* PROGPU_CSHARP_STRUCT: NativeMethods.ColorVisionOptions */
typedef struct progpu_native_color_vision_options {
    uint32_t struct_size;
    uint32_t mode;
    uint32_t simulate;
    float severity;
    uint32_t flags;
} progpu_native_color_vision_options;

PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_hdr_options(
    progpu_native_engine* engine,
    const progpu_native_hdr_options* options);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_hdr_options(
    const progpu_native_engine* engine,
    progpu_native_hdr_options* options);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_upscale_options(
    progpu_native_engine* engine,
    const progpu_native_upscale_options* options);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_upscale_options(
    const progpu_native_engine* engine,
    progpu_native_upscale_options* options);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_set_color_vision_options(
    progpu_native_engine* engine,
    const progpu_native_color_vision_options* options);
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_color_vision_options(
    const progpu_native_engine* engine,
    progpu_native_color_vision_options* options);

/*
 * Zero-copy dual-plane hardware video import (NV12 8-bit 4:2:0 & P010 10-bit HDR10)
 * for Media Foundation D3D12/D3D11 shared handles, Vulkan DMA-BUF, and Metal IOSurface (Epic E6.3).
 */
typedef enum progpu_native_video_pixel_format {
    PROGPU_NATIVE_VIDEO_FORMAT_NV12 = 1U,
    PROGPU_NATIVE_VIDEO_FORMAT_P010 = 2U
} progpu_native_video_pixel_format;

typedef enum progpu_native_video_color_matrix {
    PROGPU_NATIVE_VIDEO_MATRIX_BT601 = 0U,
    PROGPU_NATIVE_VIDEO_MATRIX_BT709 = 1U,
    PROGPU_NATIVE_VIDEO_MATRIX_BT2020 = 2U
} progpu_native_video_color_matrix;

typedef enum progpu_native_video_transfer {
    PROGPU_NATIVE_VIDEO_TRANSFER_SDR_BT709 = 0U,
    PROGPU_NATIVE_VIDEO_TRANSFER_ST2084_PQ = 1U,
    PROGPU_NATIVE_VIDEO_TRANSFER_HLG = 2U
} progpu_native_video_transfer;

/* PROGPU_CSHARP_STRUCT: NativeMethods.VideoSurfaceDesc */
typedef struct progpu_native_video_surface_desc {
    uint32_t struct_size;
    uint32_t pixel_format;
    uint32_t color_matrix;
    uint32_t transfer_function;
    uint32_t full_range;
    uint32_t width;
    uint32_t height;
    uint32_t flags;
    float max_cll_nits;
    float max_fall_nits;
    uint64_t resource_id;
    uint64_t generation;
    uint64_t shared_handle_or_fd;
    uint64_t y_plane_handle;
    uint64_t uv_plane_handle;
} progpu_native_video_surface_desc;

/* Owner-thread query of this engine's actual live device. Caller initializes
 * exact struct_size and version 1. Failure leaves all output bytes unchanged. */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_get_cache_raster_limits(
    progpu_native_engine* engine,
    progpu_native_cache_raster_limits* limits);
/*
 * Polls or waits for one submission from this engine. This is the consumer
 * fence used by external-image owners before recycling a borrowed texture.
 * Calls are owner-thread affine and perform no allocation.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_engine_poll_submission(
    progpu_native_engine* engine,
    uint64_t submission_index,
    uint8_t wait,
    uint8_t* complete);
PROGPU_NATIVE_API size_t progpu_native_engine_get_last_error(
    const progpu_native_engine* engine,
    char* destination,
    size_t destination_size);

/*
 * Bulk managed/native text boundary. Requirements performs complete request,
 * font, and capacity validation without allocation. Shape performs one run in
 * caller-owned storage and never retains any supplied pointer.
 */
/* Resolves one borrowed UTF-8 BCP-47 language tag to the native OpenType
 * language-system tag used by styled paragraph runs. The input is bounded to
 * 255 bytes and is never retained. Unknown/empty languages resolve to dflt. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_resolve_language_tag(
    const char* language_utf8,
    size_t language_size,
    uint32_t* language_tag);
/* Resolves contextual digit selection over borrowed strict UTF-16 in one batch.
 * Output is the Arabic-strong context after each scalar, replicated over both
 * surrogate units. Hard line breaks reset to initial_arabic_context. Empty input
 * preserves that state. No source mutation, allocation or pointer retention.
 * Invalid input leaves all output unchanged; caller spans must not overlap. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_resolve_digit_context(
    const uint16_t* text,
    uint32_t text_length,
    uint8_t initial_arabic_context,
    uint8_t* substitution_context,
    uint32_t context_capacity,
    uint8_t* final_arabic_context);
/* Adds UAX #29 grapheme-start bytes in the same UTF-16 frame. These boundaries
 * remain separate from the raw digit context, which may change inside a cluster.
 * Every output span must be disjoint from the source and all other outputs. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_resolve_digit_context_with_graphemes(
    const uint16_t* text,
    uint32_t text_length,
    uint8_t initial_arabic_context,
    uint8_t* substitution_context,
    uint32_t context_capacity,
    uint8_t* grapheme_starts,
    uint32_t grapheme_capacity,
    uint8_t* final_arabic_context);
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_get_shape_requirements(
    const progpu_native_text_shape_request* request,
    progpu_native_text_shape_requirements* requirements);
PROGPU_NATIVE_API progpu_native_status progpu_native_text_shape(
    const progpu_native_text_shape_request* request,
    progpu_native_text_shaping_glyph* glyphs,
    uint32_t glyph_capacity,
    void* scratch,
    size_t scratch_size,
    progpu_native_text_shape_result* result);
/*
 * Release callback invoked once when the last native text context, paragraph,
 * hinted font, or glyph resource referencing shared font bytes is destroyed.
 * Never invoked if context creation or fallback registration fails.
 */
typedef void (*progpu_native_text_font_release)(void* font_owner);

/*
 * Retained high-performance path. Creation owns immutable snapshots of the
 * font and optional normalization plan. The context caches one exact shaping
 * plan and is single-thread-affine; stable runs allocate neither natively nor
 * in managed code. Run requests may leave font/normalization fields empty.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_text_context_create(
    uint32_t abi_version,
    const uint8_t* font_data,
    size_t font_size,
    uint32_t face_index,
    const uint8_t* normalization_data,
    size_t normalization_data_size,
    progpu_native_text_context** context);
/*
 * Zero-copy retained context creation over caller-held immutable font bytes.
 * The caller keeps font_data readable and unchanged until release(font_owner)
 * is invoked once after the last context, paragraph, or glyph resource using
 * this font is destroyed. On failure release is not called.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_text_context_create_shared(
    uint32_t abi_version,
    const uint8_t* font_data,
    size_t font_size,
    uint32_t face_index,
    const uint8_t* normalization_data,
    size_t normalization_data_size,
    void* font_owner,
    progpu_native_text_font_release release,
    progpu_native_text_context** context);
PROGPU_NATIVE_API void progpu_native_text_context_destroy(
    progpu_native_text_context* context);

/* Exact font-provided hdmx advances, in device pixels, for primary (zero) or
 * registered fallback font indices. ppem is an integer in [1, 65535]. Missing
 * table/size returns success with available=0 and leaves advances untouched.
 * Success with available=1 writes exactly glyph_count floats in input order.
 * Validate all glyph IDs even when no record exists. Invalid requests never
 * write advances; available is cleared unless aliased/misaligned, in which
 * case no caller memory is modified. All caller spans/status must be disjoint.
 * The context owns a bounded cache over its immutable font bytes. This API
 * performs no hint execution, size interpolation, variable-instance selection,
 * shaping or layout, and does not admit WPF Display mode by itself. */
PROGPU_NATIVE_API progpu_native_status progpu_native_text_context_get_device_advances(
    progpu_native_text_context* context,
    uint32_t font_index,
    uint32_t pixels_per_em,
    const uint32_t* glyph_indices,
    uint32_t glyph_count,
    float* advances,
    uint32_t advance_capacity,
    uint32_t* available);

/* Context plans and fallback-font storage are mutable. C/C++ callers must
 * serialize operations and destruction on the same context. Distinct contexts
 * may execute concurrently. The managed NativeTextShapingContext wrapper owns
 * that per-call synchronization and pointer lifetime; separate requirements and
 * execution calls are not one atomic transaction. */
/* Adds one immutable fallback face snapshot during context initialization.
 * Returned indices start at one; zero always identifies the primary face. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_context_add_fallback_font(
    progpu_native_text_context* context,
    const uint8_t* font_data,
    size_t font_size,
    uint32_t face_index,
    uint64_t identity,
    uint32_t* font_index);
/* Adds one zero-copy shared fallback face without copying font_data.
 * release(font_owner) is invoked once when the last context, paragraph, or
 * glyph resource referencing this face is destroyed; never called on failure. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_context_add_shared_fallback_font(
    progpu_native_text_context* context,
    const uint8_t* font_data,
    size_t font_size,
    uint32_t face_index,
    uint64_t identity,
    void* font_owner,
    progpu_native_text_font_release release,
    uint32_t* font_index);
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_context_get_shape_requirements(
    progpu_native_text_context* context,
    const progpu_native_text_shape_request* request,
    progpu_native_text_shape_requirements* requirements);
PROGPU_NATIVE_API progpu_native_status progpu_native_text_context_shape(
    progpu_native_text_context* context,
    const progpu_native_text_shape_request* request,
    progpu_native_text_shaping_glyph* glyphs,
    uint32_t glyph_capacity,
    void* scratch,
    size_t scratch_size,
    progpu_native_text_shape_result* result);

/* Bulk horizontal layout over a previously shaped run. Break values use
 * progpu_native_text_line_break_kind numeric values (0 prohibited,
 * 1 opportunity, 2 mandatory). Input/output records are fixed-layout and are
 * consumed synchronously without per-glyph marshaling or pointer retention. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_layout_get_requirements(
    const progpu_native_text_layout_request* request,
    progpu_native_text_layout_requirements* requirements);
PROGPU_NATIVE_API progpu_native_status progpu_native_text_layout(
    const progpu_native_text_layout_request* request,
    progpu_native_positioned_text_glyph* glyphs,
    uint32_t glyph_capacity,
    progpu_native_positioned_text_line* lines,
    uint32_t line_capacity,
    void* scratch,
    size_t scratch_size,
    progpu_native_text_layout_result* result);

/* Bulk vertical positioned-column layout over a previously shaped run. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_vertical_layout_get_requirements(
    const progpu_native_text_layout_request* request,
    progpu_native_text_vertical_layout_requirements* requirements);
PROGPU_NATIVE_API progpu_native_status progpu_native_text_vertical_layout(
    const progpu_native_text_layout_request* request,
    progpu_native_positioned_text_glyph* glyphs,
    uint32_t glyph_capacity,
    progpu_native_positioned_text_column* columns,
    uint32_t column_capacity,
    void* scratch,
    size_t scratch_size,
    progpu_native_text_vertical_layout_result* result);

/* Unicode 17 UAX #14 default line-break resolution. The scalar records retain
 * original UTF input ranges; canonical/script metadata is recomputed from the
 * code point. Output bytes use progpu_native_text_line_break_kind values. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_get_line_break_requirements(
    const progpu_native_text_scalar* input,
    uint32_t input_count,
    progpu_native_text_line_break_requirements* requirements);
PROGPU_NATIVE_API progpu_native_status progpu_native_text_resolve_line_breaks(
    const progpu_native_text_scalar* input,
    uint32_t input_count,
    uint8_t* breaks_after,
    uint32_t break_capacity,
    void* scratch,
    size_t scratch_size,
    progpu_native_text_line_break_result* result);

/* Resolve ONE complete original UTF-16 source with exact paragraph level 0/1.
 * No font, device, layout, normalization or grapheme snapping is performed.
 * source_length + 1 positions suffice (one zero for empty source). Classifier
 * policy/dependency failures and all invalid buffers leave the ENTIRE output
 * capacity untouched. Successful calls write only boundary_count positions.
 * Return-by-value metadata cannot alias caller buffers; failure counts are zero.
 * Input/output pointers are borrowed only during this call; overlapping input
 * and output capacities, misalignment and address overflow are invalid.
 * This explicit profile does not declare ordinary Forms provider capability. */
PROGPU_NATIVE_API progpu_native_edit_word_boundary_result
progpu_native_text_resolve_edit_word_boundaries_utf16(
    const uint16_t* source, uint32_t source_length, int32_t paragraph_level,
    uint32_t* positions, uint32_t position_capacity);

/* Unicode 17 UAX #9 paragraph resolution. requested_paragraph_level accepts
 * -1 for first-strong auto resolution, 0 for LTR, or 1 for RTL. */
PROGPU_NATIVE_API progpu_native_status progpu_native_text_get_bidi_requirements(
    const progpu_native_text_scalar* input,
    uint32_t input_count,
    progpu_native_text_bidi_requirements* requirements);
PROGPU_NATIVE_API progpu_native_status progpu_native_text_resolve_bidi(
    const progpu_native_text_scalar* input,
    uint32_t input_count,
    int32_t requested_paragraph_level,
    progpu_native_text_bidi_level* levels,
    uint32_t level_capacity,
    void* scratch,
    size_t scratch_size,
    progpu_native_text_bidi_result* result);

/* One retained paragraph crossing for a single font face: UAX #9 resolution,
 * UAX #14 boundaries, per-bidi-run shaping, cluster-preserving logical
 * assembly, per-line visual reordering, wrapping, and positioned output. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_context_get_paragraph_requirements(
    progpu_native_text_context* context,
    const progpu_native_text_shape_request* shaping,
    const progpu_native_text_layout_options* layout,
    progpu_native_text_paragraph_requirements* requirements);
PROGPU_NATIVE_API progpu_native_status
progpu_native_text_context_layout_paragraph(
    progpu_native_text_context* context,
    const progpu_native_text_shape_request* shaping,
    const progpu_native_text_layout_options* layout,
    progpu_native_positioned_text_glyph* glyphs,
    uint32_t glyph_capacity,
    progpu_native_positioned_text_line* lines,
    uint32_t line_capacity,
    void* scratch,
    size_t scratch_size,
    progpu_native_text_paragraph_result* result);

/*
 * Optional per-device precompiled stage shader module factory (e.g. DX12 SM 5.1
 * DXBC passthrough). When registered for a WGPUDevice, ProGPU.Native defers
 * WGSL shader-module compilation and asks the host callback for a precompiled
 * single-stage WGPUShaderModule when creating render/compute pipelines with an
 * explicit pipeline layout, falling back transparently to embedded WGSL on NULL.
 */
typedef enum progpu_native_shader_stage {
    PROGPU_NATIVE_SHADER_STAGE_VERTEX = 0U,
    PROGPU_NATIVE_SHADER_STAGE_FRAGMENT = 1U,
    PROGPU_NATIVE_SHADER_STAGE_COMPUTE = 2U
} progpu_native_shader_stage;

typedef enum progpu_native_binding_kind {
    PROGPU_NATIVE_BINDING_INVALID = 0U,
    PROGPU_NATIVE_BINDING_UNIFORM_BUFFER = 1U,
    PROGPU_NATIVE_BINDING_UNIFORM_BUFFER_DYNAMIC = 2U,
    PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_ONLY = 3U,
    PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_ONLY_DYNAMIC = 4U,
    PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_WRITE = 5U,
    PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_WRITE_DYNAMIC = 6U,
    PROGPU_NATIVE_BINDING_SAMPLED_TEXTURE = 7U,
    PROGPU_NATIVE_BINDING_STORAGE_TEXTURE_READ_ONLY = 8U,
    PROGPU_NATIVE_BINDING_STORAGE_TEXTURE_READ_WRITE = 9U,
    PROGPU_NATIVE_BINDING_SAMPLER = 10U,
    PROGPU_NATIVE_BINDING_ACCELERATION_STRUCTURE = 11U,
    PROGPU_NATIVE_BINDING_EXTERNAL_TEXTURE = 12U
} progpu_native_binding_kind;

typedef struct progpu_native_bind_group_entry_desc {
    uint32_t group_index;
    uint32_t binding;
    uint32_t kind;
    uint32_t count;
} progpu_native_bind_group_entry_desc;

typedef struct progpu_native_stage_shader_request {
    uint32_t struct_size;
    uint32_t stage;
    uint32_t zero_initialize_workgroup_memory;
    uint32_t bind_group_count;
    void* device;
    const char* wgsl_source;
    size_t wgsl_source_size;
    const char* shader_label;
    size_t shader_label_size;
    const char* entry_point;
    size_t entry_point_size;
    const char* fragment_entry_point;
    size_t fragment_entry_point_size;
    const progpu_native_bind_group_entry_desc* bindings;
    size_t binding_count;
} progpu_native_stage_shader_request;

typedef void* (*progpu_native_stage_shader_factory_fn)(
    void* user_data,
    const progpu_native_stage_shader_request* request);

PROGPU_NATIVE_API progpu_native_status
progpu_native_device_set_stage_shader_factory(
    void* device,
    progpu_native_stage_shader_factory_fn factory,
    void* user_data);

/*
 * GPU-driven Sparse-Strip vector rendering (Vello-style tiled fine rasterizer)
 * and Slug band-accelerated quadratic/cubic curve glyph rendering C ABI.
 * All structures are purely additive and preserve PROGPU_NATIVE_ABI_VERSION.
 */
typedef struct progpu_native_sparse_strip_context progpu_native_sparse_strip_context;
typedef struct progpu_native_slug_context progpu_native_slug_context;

typedef enum progpu_native_compute_execution_preference {
    PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO = 0U,
    PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE = 1U,
    PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_RASTER_SHADER = 2U,
    PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU = 3U,
    PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU = 4U,
    PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_GPU_ONLY = 5U
} progpu_native_compute_execution_preference;

typedef enum progpu_native_compute_execution_path {
    PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE = 0U,
    PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER = 1U,
    PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU = 2U,
    PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU = 3U,
    PROGPU_NATIVE_COMPUTE_PATH_FRAGMENT_SHADER = 4U
} progpu_native_compute_execution_path;

typedef enum progpu_native_sparse_segment_kind {
    PROGPU_NATIVE_SPARSE_SEG_LINE = 0U,
    PROGPU_NATIVE_SPARSE_SEG_QUAD = 1U,
    PROGPU_NATIVE_SPARSE_SEG_CUBIC = 2U
} progpu_native_sparse_segment_kind;

typedef enum progpu_native_sparse_fill_rule {
    PROGPU_NATIVE_SPARSE_FILL_NONZERO = 0U,
    PROGPU_NATIVE_SPARSE_FILL_EVENODD = 1U
} progpu_native_sparse_fill_rule;

typedef enum progpu_native_sparse_paint_kind {
    PROGPU_NATIVE_SPARSE_PAINT_SOLID = 0U,
    PROGPU_NATIVE_SPARSE_PAINT_LINEAR_GRADIENT = 1U,
    PROGPU_NATIVE_SPARSE_PAINT_RADIAL_GRADIENT = 2U
} progpu_native_sparse_paint_kind;

typedef enum progpu_native_slug_curve_kind {
    PROGPU_NATIVE_SLUG_CURVE_LINE = 0U,
    PROGPU_NATIVE_SLUG_CURVE_QUAD = 1U,
    PROGPU_NATIVE_SLUG_CURVE_CUBIC = 2U
} progpu_native_slug_curve_kind;

typedef enum progpu_native_slug_sample_mode {
    PROGPU_NATIVE_SLUG_SAMPLE_ANALYTIC = 0U,
    PROGPU_NATIVE_SLUG_SAMPLE_ALIASED = 1U,
    PROGPU_NATIVE_SLUG_SAMPLE_SUPERSAMPLED_2X2 = 2U
} progpu_native_slug_sample_mode;

/* Exact WGSL SparsePathDescriptor layout (144 bytes). */
/* PROGPU_CSHARP_STRUCT: Public.NativeSparseStripPathDesc */
typedef struct progpu_native_sparse_strip_path_desc {
    float transform[16];
    float color[4];
    float clip_rect[4];
    float paint_params0[4];
    float paint_params1[4];
    uint32_t fill_rule;
    uint32_t paint_type;
    uint32_t stop_offset;
    uint32_t stop_count;
} progpu_native_sparse_strip_path_desc;

/* Exact WGSL SparseCurveSegment layout (48 bytes). */
/* PROGPU_CSHARP_STRUCT: Public.NativeSparseStripSegment */
typedef struct progpu_native_sparse_strip_segment {
    float p0[2];
    float p1[2];
    float p2[2];
    float p3[2];
    uint32_t segment_type;
    uint32_t path_index;
    uint32_t flags;
    uint32_t pad0;
} progpu_native_sparse_strip_segment;

/* Exact WGSL SparseGradientStop layout (32 bytes). */
/* PROGPU_CSHARP_STRUCT: Public.NativeSparseStripGradientStop */
typedef struct progpu_native_sparse_strip_gradient_stop {
    float color[4];
    float offset;
    float pad0;
    float pad1;
    float pad2;
} progpu_native_sparse_strip_gradient_stop;

/* PROGPU_CSHARP_STRUCT: Public.NativeSparseStripCounters */
typedef struct progpu_native_sparse_strip_counters {
    uint32_t struct_size;
    uint32_t resolved_execution_path;
    uint32_t flat_line_count;
    uint32_t tile_seg_count;
    uint32_t active_tile_count;
    uint32_t active_row_count;
    uint32_t strip_count;
    uint32_t alpha_col_count;
    uint32_t overflow_flags;
    uint32_t reserved;
} progpu_native_sparse_strip_counters;

/* Exact WGSL SlugCurve layout (64 bytes). */
/* PROGPU_CSHARP_STRUCT: Public.NativeSlugCurve */
typedef struct progpu_native_slug_curve {
    float p0[2];
    float p1[2];
    float p2[2];
    float p3[2];
    float min_bounds[2];
    float max_bounds[2];
    uint32_t curve_kind;
    uint32_t pad0;
    uint32_t pad1;
    uint32_t pad2;
} progpu_native_slug_curve;

/* Per-instance 2D/3D Slug glyph submission descriptor (128 bytes). */
/* PROGPU_CSHARP_STRUCT: Public.NativeSlugInstanceDesc */
typedef struct progpu_native_slug_instance_desc {
    float transform[16];
    float color[4];
    float clip_rect[4];
    uint32_t glyph_index;
    uint32_t sample_mode;
    uint32_t flags;
    uint32_t clip_enabled;
    float extra[4];
} progpu_native_slug_instance_desc;

/* PROGPU_CSHARP_STRUCT: Public.NativeSlugGlyphCounters */
typedef struct progpu_native_slug_glyph_counters {
    uint32_t struct_size;
    uint32_t resolved_execution_path;
    uint32_t cached_glyph_count;
    uint32_t instance_count;
    uint64_t last_frame_uploaded_cache_bytes;
    uint64_t total_uploaded_cache_bytes;
} progpu_native_slug_glyph_counters;

/* Fail-closed execution policy resolvers shared across C#, Rust, and C++20. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_resolve_execution(
    uint32_t preference,
    uint32_t compute_supported,
    uint32_t* out_execution_path);

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_glyph_resolve_execution(
    uint32_t preference,
    uint32_t compute_supported,
    uint32_t* out_execution_path);

/* Retained GPU/SIMD Sparse-Strip vector engine context lifecycle & rendering. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_context_create(
    void* device,
    void* queue,
    uint32_t preference,
    progpu_native_sparse_strip_context** out_context);

PROGPU_NATIVE_API void
progpu_native_sparse_strip_context_destroy(
    progpu_native_sparse_strip_context* context);

PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_context_get_execution_path(
    const progpu_native_sparse_strip_context* context,
    uint32_t* out_execution_path);

PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_context_render_rgba(
    progpu_native_sparse_strip_context* context,
    const progpu_native_sparse_strip_path_desc* paths,
    uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    uint32_t segment_count,
    const progpu_native_sparse_strip_gradient_stop* stops,
    uint32_t stop_count,
    uint32_t width,
    uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    uint32_t use_pure_compute_composite,
    uint32_t* out_rgba_pixels,
    size_t rgba_pixel_capacity,
    progpu_native_sparse_strip_counters* out_counters);

/* Retained GPU/SIMD Slug curve glyph engine context lifecycle & rendering. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_create(
    void* device,
    void* queue,
    uint32_t preference,
    progpu_native_slug_context** out_context);

PROGPU_NATIVE_API void
progpu_native_slug_context_destroy(
    progpu_native_slug_context* context);

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_get_execution_path(
    const progpu_native_slug_context* context,
    uint32_t* out_execution_path);

/* Compiles and caches a resolution-independent glyph (lines/quadratics/cubics)
 * into horizontal and vertical spatial bands once; subsequent zoom/pan/3D frames
 * reuse the cached GPU curves with zero re-upload. */
PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_add_glyph(
    progpu_native_slug_context* context,
    const progpu_native_slug_curve* curves,
    uint32_t curve_count,
    uint32_t fill_rule,
    uint32_t* out_glyph_index);

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_render_rgba(
    progpu_native_slug_context* context,
    const progpu_native_slug_instance_desc* instances,
    uint32_t instance_count,
    const float view_projection[16],
    uint32_t width,
    uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    uint32_t* out_rgba_pixels,
    size_t rgba_pixel_capacity,
    progpu_native_slug_glyph_counters* out_counters);

#ifdef __cplusplus
}
#endif
