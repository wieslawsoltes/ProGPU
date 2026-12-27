#pragma once

#include <stddef.h>
#include <stdint.h>

#if defined(_WIN32)
#  if defined(PROGPU_NATIVE_DIRECT2D_PORTABLE_STATIC)
#    define PROGPU_NATIVE_DIRECT2D_PORTABLE_API
#  elif defined(PROGPU_NATIVE_DIRECT2D_PORTABLE_BUILD)
#    define PROGPU_NATIVE_DIRECT2D_PORTABLE_API __declspec(dllexport)
#  else
#    define PROGPU_NATIVE_DIRECT2D_PORTABLE_API __declspec(dllimport)
#  endif
#else
#  if defined(__GNUC__) || defined(__clang__)
#    define PROGPU_NATIVE_DIRECT2D_PORTABLE_API \
        __attribute__((visibility("default")))
#  else
#    define PROGPU_NATIVE_DIRECT2D_PORTABLE_API
#  endif
#endif

#define PROGPU_NATIVE_DIRECT2D_PORTABLE_ABI_VERSION 1U

#ifdef __cplusplus
extern "C" {
#endif

typedef struct progpu_native_d2d_portable_factory
    progpu_native_d2d_portable_factory;
typedef struct progpu_native_d2d_portable_device
    progpu_native_d2d_portable_device;
typedef struct progpu_native_d2d_portable_device_context
    progpu_native_d2d_portable_device_context;
typedef struct progpu_native_d2d_portable_brush
    progpu_native_d2d_portable_brush;
typedef struct progpu_native_d2d_portable_bitmap
    progpu_native_d2d_portable_bitmap;
typedef struct progpu_native_d2d_portable_command_list
    progpu_native_d2d_portable_command_list;
typedef struct progpu_native_d2d_portable_effect
    progpu_native_d2d_portable_effect;
typedef struct progpu_native_d2d_portable_path_geometry
    progpu_native_d2d_portable_path_geometry;
typedef struct progpu_native_d2d_portable_stroke_style
    progpu_native_d2d_portable_stroke_style;
typedef struct progpu_native_d2d_portable_layer
    progpu_native_d2d_portable_layer;
typedef struct progpu_native_d2d_portable_font_face
    progpu_native_d2d_portable_font_face;

typedef enum progpu_native_d2d_portable_status {
    PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS = 0,
    PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT = 1,
    PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY = 2,
    PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE = 3,
    PROGPU_NATIVE_D2D_PORTABLE_STATUS_NOT_IMPLEMENTED = 4,
    PROGPU_NATIVE_D2D_PORTABLE_STATUS_INSUFFICIENT_BUFFER = 5,
    PROGPU_NATIVE_D2D_PORTABLE_STATUS_FAILED = 6
} progpu_native_d2d_portable_status;

typedef struct progpu_native_d2d_portable_guid {
    uint32_t data1;
    uint16_t data2;
    uint16_t data3;
    uint8_t data4[8];
} progpu_native_d2d_portable_guid;

typedef struct progpu_native_d2d_portable_color {
    float r;
    float g;
    float b;
    float a;
} progpu_native_d2d_portable_color;

typedef struct progpu_native_d2d_portable_point {
    float x;
    float y;
} progpu_native_d2d_portable_point;

typedef struct progpu_native_d2d_portable_rect {
    float left;
    float top;
    float right;
    float bottom;
} progpu_native_d2d_portable_rect;

typedef struct progpu_native_d2d_portable_matrix_3x2 {
    float m11;
    float m12;
    float m21;
    float m22;
    float m31;
    float m32;
} progpu_native_d2d_portable_matrix_3x2;

typedef struct progpu_native_d2d_portable_gradient_stop {
    float position;
    progpu_native_d2d_portable_color color;
} progpu_native_d2d_portable_gradient_stop;

typedef struct progpu_native_d2d_portable_point_description {
    progpu_native_d2d_portable_point point;
    progpu_native_d2d_portable_point unit_tangent;
    uint32_t end_segment;
    uint32_t end_figure;
    float length_to_end_segment;
} progpu_native_d2d_portable_point_description;

typedef struct progpu_native_d2d_portable_scene_summary {
    uint64_t scene_id;
    uint64_t generation;
    uint32_t draw_count;
    int32_t has_clear;
    progpu_native_d2d_portable_color clear_color;
} progpu_native_d2d_portable_scene_summary;

PROGPU_NATIVE_DIRECT2D_PORTABLE_API uint32_t
progpu_native_direct2d_portable_get_abi_version(void);

/* Factory, Device, and Scene DeviceContext lifecycle */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_factory_create(
    progpu_native_d2d_portable_factory** out_factory,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_factory_destroy(
    progpu_native_d2d_portable_factory* factory);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_device_create(
    progpu_native_d2d_portable_factory* factory,
    progpu_native_d2d_portable_device** out_device,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_device_destroy(
    progpu_native_d2d_portable_device* device);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_for_scene(
    progpu_native_d2d_portable_device* device,
    uint64_t scene_id,
    uint64_t generation,
    uint32_t pixel_width,
    uint32_t pixel_height,
    float dpi_x,
    float dpi_y,
    uint32_t dxgi_format,
    uint32_t alpha_mode,
    progpu_native_d2d_portable_device_context** out_dc,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_dc_destroy(
    progpu_native_d2d_portable_device_context* dc);

/* Drawing session & state */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_begin_draw(
    progpu_native_d2d_portable_device_context* dc);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_end_draw(
    progpu_native_d2d_portable_device_context* dc,
    uint64_t* out_tag1,
    uint64_t* out_tag2,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_clear(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_color* color);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_transform(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_matrix_3x2* transform);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_transform(
    const progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_matrix_3x2* out_transform);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_antialias_mode(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t antialias_mode);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_text_antialias_mode(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t text_antialias_mode);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_unit_mode(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t unit_mode);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_unit_mode(
    const progpu_native_d2d_portable_device_context* dc,
    uint32_t* out_unit_mode);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_primitive_blend(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t primitive_blend);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_primitive_blend(
    const progpu_native_d2d_portable_device_context* dc,
    uint32_t* out_primitive_blend);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_dpi(
    progpu_native_d2d_portable_device_context* dc,
    float dpi_x,
    float dpi_y);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_dpi(
    const progpu_native_d2d_portable_device_context* dc,
    float* out_dpi_x,
    float* out_dpi_y);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_tags(
    progpu_native_d2d_portable_device_context* dc,
    uint64_t tag1,
    uint64_t tag2);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_tags(
    const progpu_native_d2d_portable_device_context* dc,
    uint64_t* out_tag1,
    uint64_t* out_tag2);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_push_axis_aligned_clip(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* clip_rect,
    uint32_t antialias_mode);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_pop_axis_aligned_clip(
    progpu_native_d2d_portable_device_context* dc);

/* Layers */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_layer(
    progpu_native_d2d_portable_device_context* dc,
    float width,
    float height,
    progpu_native_d2d_portable_layer** out_layer,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_layer_destroy(
    progpu_native_d2d_portable_layer* layer);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_push_layer(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* content_bounds,
    progpu_native_d2d_portable_path_geometry* geometric_mask,
    uint32_t mask_antialias_mode,
    const progpu_native_d2d_portable_matrix_3x2* mask_transform,
    float opacity,
    progpu_native_d2d_portable_brush* opacity_brush,
    uint32_t layer_options,
    progpu_native_d2d_portable_layer* layer);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_pop_layer(
    progpu_native_d2d_portable_device_context* dc);

/* Brushes & Stroke styles */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_solid_color_brush(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_color* color,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_linear_gradient_brush(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point start_point,
    progpu_native_d2d_portable_point end_point,
    const progpu_native_d2d_portable_gradient_stop* stops,
    uint32_t stop_count,
    uint32_t gamma_mode,
    uint32_t extend_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_radial_gradient_brush(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point center,
    progpu_native_d2d_portable_point origin_offset,
    float radius_x,
    float radius_y,
    const progpu_native_d2d_portable_gradient_stop* stops,
    uint32_t stop_count,
    uint32_t gamma_mode,
    uint32_t extend_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_bitmap_brush(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_bitmap* bitmap,
    uint32_t extend_mode_x,
    uint32_t extend_mode_y,
    uint32_t interpolation_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_image_brush_from_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list* command_list,
    const progpu_native_d2d_portable_rect* source_rect,
    uint32_t extend_mode_x,
    uint32_t extend_mode_y,
    uint32_t interpolation_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_image_brush_from_effect(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_effect* effect,
    const progpu_native_d2d_portable_rect* source_rect,
    uint32_t extend_mode_x,
    uint32_t extend_mode_y,
    uint32_t interpolation_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_brush_set_opacity(
    progpu_native_d2d_portable_brush* brush,
    float opacity);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_brush_set_transform(
    progpu_native_d2d_portable_brush* brush,
    const progpu_native_d2d_portable_matrix_3x2* transform);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_brush_destroy(
    progpu_native_d2d_portable_brush* brush);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_factory_create_stroke_style(
    progpu_native_d2d_portable_factory* factory,
    uint32_t start_cap,
    uint32_t end_cap,
    uint32_t dash_cap,
    uint32_t line_join,
    float miter_limit,
    uint32_t dash_style,
    float dash_offset,
    uint32_t transform_type,
    const float* dashes,
    uint32_t dash_count,
    progpu_native_d2d_portable_stroke_style** out_style,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_stroke_style_destroy(
    progpu_native_d2d_portable_stroke_style* style);

/* Bitmaps */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_bitmap(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t pixel_width,
    uint32_t pixel_height,
    const void* pixels,
    uint32_t pitch,
    uint32_t dxgi_format,
    uint32_t alpha_mode,
    float dpi_x,
    float dpi_y,
    uint32_t bitmap_options,
    progpu_native_d2d_portable_bitmap** out_bitmap,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_bitmap_from_encoded_image(
    progpu_native_d2d_portable_device_context* dc,
    const uint8_t* encoded_bytes,
    size_t encoded_size,
    progpu_native_d2d_portable_bitmap** out_bitmap,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_bitmap_get_pixel_size(
    const progpu_native_d2d_portable_bitmap* bitmap,
    uint32_t* out_width,
    uint32_t* out_height);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_bitmap_destroy(
    progpu_native_d2d_portable_bitmap* bitmap);

/* Command Lists */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list** out_command_list,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_command_list_close(
    progpu_native_d2d_portable_command_list* command_list,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_command_list_destroy(
    progpu_native_d2d_portable_command_list* command_list);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_target_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list* command_list);

/* Effects */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_effect(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_guid* effect_clsid,
    progpu_native_d2d_portable_effect** out_effect,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_input_bitmap(
    progpu_native_d2d_portable_effect* effect,
    uint32_t index,
    progpu_native_d2d_portable_bitmap* bitmap);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_input_command_list(
    progpu_native_d2d_portable_effect* effect,
    uint32_t index,
    progpu_native_d2d_portable_command_list* command_list);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_input_effect(
    progpu_native_d2d_portable_effect* effect,
    uint32_t index,
    progpu_native_d2d_portable_effect* input_effect);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_float(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    float value,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_uint32(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    uint32_t value,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_int32(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    int32_t value,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_bool(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    int32_t value,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_vector4(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    float x,
    float y,
    float z,
    float w,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_matrix_3x2(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    const progpu_native_d2d_portable_matrix_3x2* matrix,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_effect_destroy(
    progpu_native_d2d_portable_effect* effect);

/* Path Geometry (Direct2D 1.1) */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_factory_create_path_geometry(
    progpu_native_d2d_portable_factory* factory,
    progpu_native_d2d_portable_path_geometry** out_path,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_open(
    progpu_native_d2d_portable_path_geometry* path,
    uint32_t fill_mode,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_begin_figure(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point start_point,
    int32_t filled);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_add_line(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point point);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_add_quadratic_bezier(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point control,
    progpu_native_d2d_portable_point end_point);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_add_cubic_bezier(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point control1,
    progpu_native_d2d_portable_point control2,
    progpu_native_d2d_portable_point end_point);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_end_figure(
    progpu_native_d2d_portable_path_geometry* path,
    int32_t closed);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_close(
    progpu_native_d2d_portable_path_geometry* path,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_compute_length(
    const progpu_native_d2d_portable_path_geometry* path,
    const progpu_native_d2d_portable_matrix_3x2* world_transform,
    float* out_length,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_compute_point_and_segment_at_length(
    const progpu_native_d2d_portable_path_geometry* path,
    float length,
    uint32_t start_segment,
    const progpu_native_d2d_portable_matrix_3x2* world_transform,
    progpu_native_d2d_portable_point_description* out_description,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_path_destroy(
    progpu_native_d2d_portable_path_geometry* path);

/* Portable Fonts & Text */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_font_face_create_from_bytes(
    const uint8_t* font_bytes,
    size_t byte_count,
    uint32_t face_index,
    progpu_native_d2d_portable_font_face** out_font_face,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API void
progpu_native_d2d_portable_font_face_destroy(
    progpu_native_d2d_portable_font_face* font_face);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_text_utf8(
    progpu_native_d2d_portable_device_context* dc,
    const char* utf8_text,
    size_t utf8_byte_length,
    progpu_native_d2d_portable_font_face* font_face,
    float font_size,
    const progpu_native_d2d_portable_rect* layout_rect,
    progpu_native_d2d_portable_brush* brush,
    uint32_t reading_direction,
    uint32_t flow_direction,
    uint32_t text_alignment,
    uint32_t paragraph_alignment,
    int32_t underline,
    int32_t strikethrough,
    uint32_t draw_text_options);

/* Drawing operations */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_line(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point point0,
    progpu_native_d2d_portable_point point1,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    progpu_native_d2d_portable_brush* brush);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_rounded_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_rounded_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_ellipse(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point center,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_ellipse(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point center,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_path_geometry(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_path_geometry(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_brush* brush,
    progpu_native_d2d_portable_brush* opacity_brush);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_bitmap(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_bitmap* bitmap,
    const progpu_native_d2d_portable_rect* destination_rect,
    float opacity,
    uint32_t interpolation_mode,
    const progpu_native_d2d_portable_rect* source_rect);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list* command_list,
    const progpu_native_d2d_portable_point* target_offset,
    const progpu_native_d2d_portable_rect* image_rect,
    uint32_t interpolation_mode,
    uint32_t composite_mode);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_effect(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_effect* effect,
    const progpu_native_d2d_portable_point* target_offset,
    const progpu_native_d2d_portable_rect* image_rect,
    uint32_t interpolation_mode,
    uint32_t composite_mode);

/* Semantic scene wire export */
PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_required_scene_size(
    const progpu_native_d2d_portable_device_context* dc,
    uint64_t* out_required_bytes);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_build_scene(
    const progpu_native_d2d_portable_device_context* dc,
    void* destination,
    uint64_t destination_size,
    uint64_t* out_bytes_written,
    int32_t* out_hresult);

PROGPU_NATIVE_DIRECT2D_PORTABLE_API progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_summary(
    const progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_scene_summary* out_summary);

#ifdef __cplusplus
}
#endif
