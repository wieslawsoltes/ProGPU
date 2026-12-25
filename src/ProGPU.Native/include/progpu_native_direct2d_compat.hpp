#pragma once

#include "progpu_native_com.hpp"
#include "progpu_native_direct2d_core.hpp"

#include <cstdint>

namespace progpu::native::direct2d::compat {

using point_2f = progpu_native_direct2d_point_2f;
using matrix_3x2_f = progpu_native_direct2d_matrix_3x2_f;
using triangle = progpu_native_direct2d_triangle;
using rectangle_f = core::rectangle_edges_f;
using bezier_segment = core::cubic_bezier_segment_f;
using size_f = core::size_f;
using sweep_direction = core::arc_sweep_direction;
using arc_size = core::arc_size_kind;
using arc_segment = core::arc_segment_f;
using ellipse = core::ellipse_f;
using rounded_rectangle = core::rounded_rectangle_f;
using cap_style = core::cap_style;
using line_join = core::line_join;
using dash_style = core::dash_style;
using stroke_style_properties = core::stroke_style_properties_f;

enum class stroke_transform_type : std::uint32_t {
    normal = 0U,
    fixed = 1U,
    hairline = 2U
};

struct color_f final {
    float red;
    float green;
    float blue;
    float alpha;
};

struct brush_properties final {
    float opacity;
    matrix_3x2_f transform;
};

struct gradient_stop final {
    float position;
    color_f color;
};

struct linear_gradient_brush_properties final {
    point_2f start_point;
    point_2f end_point;
};

struct radial_gradient_brush_properties final {
    point_2f center;
    point_2f gradient_origin_offset;
    float radius_x;
    float radius_y;
};

struct point_2u final {
    std::uint32_t x;
    std::uint32_t y;
};

struct rectangle_u final {
    std::uint32_t left;
    std::uint32_t top;
    std::uint32_t right;
    std::uint32_t bottom;
};

/* Canonical WIC ABI shapes used by ID2D1RenderTarget bitmap creation and
 * sharing. Keeping these interfaces in the portable header lets the same
 * Direct2D implementation consume native WIC objects on Windows and compatible
 * decoder/source or locked-memory providers elsewhere. */
struct wic_rectangle final {
    std::int32_t x;
    std::int32_t y;
    std::int32_t width;
    std::int32_t height;
};

inline constexpr com::result not_implemented = -2147467263;
inline constexpr com::result failure = -2147467259;
inline constexpr com::result wrong_factory = -2003238894;
inline constexpr com::result wrong_state = -2003238911;
inline constexpr com::result render_target_has_layer_or_cliprect = -2003238889; // 0x88990017

/* The neutral Geometry status values equal these results; the Direct2D layer
 * converts geometry::status to com::result by value. */
static_assert(com::ok == ::progpu::native::geometry::status_code::ok);
static_assert(com::invalid_argument ==
    ::progpu::native::geometry::status_code::invalid_argument);
static_assert(com::out_of_memory ==
    ::progpu::native::geometry::status_code::out_of_memory);
static_assert(com::pointer_error ==
    ::progpu::native::geometry::status_code::pointer_error);
static_assert(not_implemented ==
    ::progpu::native::geometry::status_code::not_implemented);
static_assert(failure == ::progpu::native::geometry::status_code::failure);
static_assert(wrong_state ==
    ::progpu::native::geometry::status_code::wrong_state);
static_assert(wrong_factory ==
    ::progpu::native::geometry::status_code::wrong_factory);

inline constexpr com::guid resource_interface_id{
    0x2CD90691U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid bitmap_render_target_interface_id{
    0x2CD90695U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid geometry_interface_id{
    0x2CD906A1U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid rectangle_geometry_interface_id{
    0x2CD906A2U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid ellipse_geometry_interface_id{
    0x2CD906A4U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid rounded_rectangle_geometry_interface_id{
    0x2CD906A3U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid geometry_group_interface_id{
    0x2CD906A6U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid transformed_geometry_interface_id{
    0x2CD906BBU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid path_geometry_interface_id{
    0x2CD906A5U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid simplified_geometry_sink_interface_id{
    0x2CD9069EU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid geometry_sink_interface_id{
    0x2CD9069FU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid tessellation_sink_interface_id{
    0x2CD906C1U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid mesh_interface_id{
    0x2CD906C2U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid stroke_style_interface_id{
    0x2CD9069DU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid stroke_style1_interface_id{
    0x10A72A66U,
    0xE91CU,
    0x43F4U,
    {0x99U, 0x3FU, 0xDDU, 0xF4U, 0xB8U, 0x2BU, 0x0BU, 0x4AU}};
inline constexpr com::guid drawing_state_block_interface_id{
    0x28506E39U,
    0xEBF6U,
    0x46A1U,
    {0xBBU, 0x47U, 0xFDU, 0x85U, 0x56U, 0x5AU, 0xB9U, 0x57U}};
inline constexpr com::guid drawing_state_block1_interface_id{
    0x689F1F85U,
    0xC72EU,
    0x4E33U,
    {0x8FU, 0x19U, 0x85U, 0x75U, 0x4EU, 0xFDU, 0x5AU, 0xCEU}};
inline constexpr com::guid layer_interface_id{
    0x2CD9069BU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid brush_interface_id{
    0x2CD906A8U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid solid_color_brush_interface_id{
    0x2CD906A9U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid bitmap_interface_id{
    0xA2296057U,
    0xEA42U,
    0x4099U,
    {0x98U, 0x3BU, 0x53U, 0x9FU, 0xB6U, 0x50U, 0x54U, 0x26U}};
inline constexpr com::guid font_face_interface_id{
    0x5F49804DU,
    0x7024U,
    0x4D43U,
    {0xBFU, 0xA9U, 0xD2U, 0x59U, 0x84U, 0xF5U, 0x38U, 0x49U}};
inline constexpr com::guid rendering_parameters_interface_id{
    0x2F0DA53AU,
    0x2ADDU,
    0x47CDU,
    {0x82U, 0xEEU, 0xD9U, 0xECU, 0x34U, 0x68U, 0x8EU, 0x75U}};
inline constexpr com::guid pixel_snapping_interface_id{
    0xEAF3A2DAU,
    0xECF4U,
    0x4D24U,
    {0xB6U, 0x44U, 0xB3U, 0x4FU, 0x68U, 0x42U, 0x02U, 0x4BU}};
inline constexpr com::guid text_renderer_interface_id{
    0xEF8A8135U,
    0x5CC6U,
    0x45FEU,
    {0x88U, 0x25U, 0xC5U, 0xA0U, 0x72U, 0x4EU, 0xB8U, 0x19U}};
inline constexpr com::guid text_format_interface_id{
    0x9C906818U,
    0x31D7U,
    0x4FD3U,
    {0xA1U, 0x51U, 0x7CU, 0x5EU, 0x22U, 0x5DU, 0xB5U, 0x5AU}};
inline constexpr com::guid text_layout_interface_id{
    0x53737037U,
    0x6D14U,
    0x410BU,
    {0x9BU, 0xFEU, 0x0BU, 0x18U, 0x2BU, 0xB7U, 0x09U, 0x61U}};
inline constexpr com::guid portable_text_layout_factory_interface_id{
    0x425E876DU,
    0xCE4AU,
    0x49EEU,
    {0xAAU, 0x49U, 0xCEU, 0x74U, 0x91U, 0xD0U, 0xF7U, 0x0EU}};
inline constexpr com::guid wic_bitmap_source_interface_id{
    0x00000120U,
    0xA8F2U,
    0x4877U,
    {0xBAU, 0x0AU, 0xFDU, 0x2BU, 0x66U, 0x45U, 0xFBU, 0x94U}};
inline constexpr com::guid wic_bitmap_lock_interface_id{
    0x00000123U,
    0xA8F2U,
    0x4877U,
    {0xBAU, 0x0AU, 0xFDU, 0x2BU, 0x66U, 0x45U, 0xFBU, 0x94U}};
inline constexpr com::guid wic_pixel_format_8bpp_alpha{
    0xE6CD0116U,
    0xEEBAU,
    0x4161U,
    {0xAAU, 0x85U, 0x27U, 0xDDU, 0x9FU, 0xB3U, 0xA8U, 0x95U}};
inline constexpr com::guid wic_pixel_format_32bpp_pbgra{
    0x6FDDC324U,
    0x4E03U,
    0x4BFEU,
    {0xB1U, 0x85U, 0x3DU, 0x77U, 0x76U, 0x8DU, 0xC9U, 0x10U}};
inline constexpr com::guid wic_pixel_format_32bpp_bgra{
    0x6FDDC324U,
    0x4E03U,
    0x4BFEU,
    {0xB1U, 0x85U, 0x3DU, 0x77U, 0x76U, 0x8DU, 0xC9U, 0x0FU}};
inline constexpr com::guid wic_pixel_format_32bpp_prgba{
    0x3CC4A650U,
    0xA527U,
    0x4D37U,
    {0xA9U, 0x16U, 0x31U, 0x42U, 0xC7U, 0xEBU, 0xEDU, 0xBAU}};
inline constexpr com::guid wic_pixel_format_32bpp_rgba{
    0xF5C7AD2DU,
    0x6A8DU,
    0x43DDU,
    {0xA7U, 0xA8U, 0xA2U, 0x99U, 0x35U, 0x26U, 0x1AU, 0xE9U}};
inline constexpr com::guid bitmap_brush_interface_id{
    0x2CD906AAU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid gradient_stop_collection_interface_id{
    0x2CD906A7U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid linear_gradient_brush_interface_id{
    0x2CD906ABU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid radial_gradient_brush_interface_id{
    0x2CD906ACU,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid render_target_interface_id{
    0x2CD90694U,
    0x12E2U,
    0x11DCU,
    {0x9FU, 0xEDU, 0x00U, 0x11U, 0x43U, 0xA0U, 0x55U, 0xF9U}};
inline constexpr com::guid factory_interface_id{
    0x06152247U,
    0x6F50U,
    0x465AU,
    {0x92U, 0x45U, 0x11U, 0x8BU, 0xFDU, 0x3BU, 0x60U, 0x07U}};
inline constexpr com::guid factory_native_interface_id{
    0x19967CEEU,
    0xEA52U,
    0x45DDU,
    {0x9FU, 0xDAU, 0xD9U, 0x70U, 0x3AU, 0x9FU, 0xD1U, 0x50U}};
inline constexpr com::guid scene_factory_native_interface_id{
    0x46B5C76BU,
    0xC27CU,
    0x4364U,
    {0x94U, 0x6BU, 0x89U, 0x84U, 0x41U, 0x48U, 0x98U, 0x65U}};
inline constexpr com::guid formatted_scene_factory_native_interface_id{
    0xD75D0696U,
    0xD65DU,
    0x4743U,
    {0xB8U, 0x27U, 0xC9U, 0xD4U, 0x55U, 0xAFU, 0x17U, 0x30U}};
inline constexpr com::guid scene_render_target_native_interface_id{
    0x170588C0U,
    0x12A5U,
    0x4200U,
    {0x93U, 0x4CU, 0x34U, 0x56U, 0x8FU, 0xF9U, 0xD8U, 0xE8U}};
inline constexpr com::guid scene_layer_options_native_interface_id{
    0x658A462DU, 0x6C6CU, 0x4771U,
    {0xB4U, 0x9DU, 0x93U, 0xC8U, 0x6FU, 0x04U, 0x6DU, 0xC2U}};

/* Canonical Direct2D 1.1 COM interface IDs (d2d1_1.h). */
inline constexpr com::guid multithread_interface_id{
    0x31E6E7BCU, 0xE0FFU, 0x4D46U,
    {0x8CU, 0x64U, 0xA0U, 0xA8U, 0xC4U, 0x1CU, 0x15U, 0xD3U}};
inline constexpr com::guid image_interface_id{
    0x65019F75U, 0x8DA2U, 0x497CU,
    {0xB3U, 0x2CU, 0xDFU, 0xA3U, 0x4EU, 0x48U, 0xEDU, 0xE6U}};
inline constexpr com::guid color_context_interface_id{
    0x1C4820BBU, 0x5771U, 0x4518U,
    {0xA5U, 0x81U, 0x2FU, 0xE4U, 0xDDU, 0x0EU, 0xC6U, 0x57U}};
inline constexpr com::guid bitmap1_interface_id{
    0xA898A84CU, 0x3873U, 0x4588U,
    {0xB0U, 0x8BU, 0xEBU, 0xBFU, 0x97U, 0x8DU, 0xF0U, 0x41U}};
inline constexpr com::guid bitmap_brush1_interface_id{
    0x41343A53U, 0xE41AU, 0x49A2U,
    {0x91U, 0xCDU, 0x21U, 0x79U, 0x3BU, 0xBBU, 0x62U, 0xE5U}};
inline constexpr com::guid image_brush_interface_id{
    0xFE9E984DU, 0x3F95U, 0x407CU,
    {0xB5U, 0xDBU, 0xCBU, 0x94U, 0xD4U, 0xE8U, 0xF8U, 0x7CU}};
inline constexpr com::guid gradient_stop_collection1_interface_id{
    0xAE1572F4U, 0x5DD0U, 0x4777U,
    {0x99U, 0x8BU, 0x92U, 0x79U, 0x47U, 0x2AU, 0xE6U, 0x3BU}};
inline constexpr com::guid path_geometry1_interface_id{
    0x62BAA2D2U, 0xAB54U, 0x41B7U,
    {0xB8U, 0x72U, 0x78U, 0x7EU, 0x01U, 0x06U, 0xA4U, 0x21U}};
inline constexpr com::guid properties_interface_id{
    0x483473D7U, 0xCD46U, 0x4F9DU,
    {0x9DU, 0x3AU, 0x31U, 0x12U, 0xAAU, 0x80U, 0x15U, 0x9DU}};
inline constexpr com::guid effect_interface_id{
    0x28211A43U, 0x7D89U, 0x476FU,
    {0x81U, 0x81U, 0x2DU, 0x61U, 0x59U, 0xB2U, 0x20U, 0xADU}};
inline constexpr com::guid command_sink_interface_id{
    0x54D7898AU, 0xA061U, 0x40A7U,
    {0xBEU, 0xC7U, 0xE4U, 0x65U, 0xBCU, 0xBAU, 0x2CU, 0x4FU}};
inline constexpr com::guid command_list_interface_id{
    0xB4F34A19U, 0x2383U, 0x4D76U,
    {0x94U, 0xF6U, 0xECU, 0x34U, 0x36U, 0x57U, 0xC3U, 0xDCU}};
inline constexpr com::guid device_context_interface_id{
    0xE8F7FE7AU, 0x191CU, 0x466DU,
    {0xADU, 0x95U, 0x97U, 0x56U, 0x78U, 0xBDU, 0xA9U, 0x98U}};
inline constexpr com::guid device_interface_id{
    0x47DD575DU, 0xAC05U, 0x4CDDU,
    {0x80U, 0x49U, 0x9BU, 0x02U, 0xCDU, 0x16U, 0xF4U, 0x4CU}};
inline constexpr com::guid factory1_interface_id{
    0xBB12D362U, 0xDAEEU, 0x4B9AU,
    {0xAAU, 0x1DU, 0x14U, 0xBAU, 0x40U, 0x1CU, 0xFAU, 0x1FU}};

/* Canonical Direct2D built-in effect CLSIDs (d2d1effects.h / d2d1effects_2.h). */
inline constexpr com::guid clsid_d2d1_gaussian_blur{
    0x1FEB6D69U, 0x2FE6U, 0x4AC9U,
    {0x8CU, 0x58U, 0x1DU, 0x7FU, 0x93U, 0xE7U, 0xA6U, 0xA5U}};
inline constexpr com::guid clsid_d2d1_directional_blur{
    0x174319A6U, 0x58E9U, 0x49B2U,
    {0xBBU, 0x63U, 0xCAU, 0xF2U, 0xC8U, 0x11U, 0xA3U, 0xDBU}};
inline constexpr com::guid clsid_d2d1_color_matrix{
    0x921F03D6U, 0x641CU, 0x47DFU,
    {0x85U, 0x2DU, 0xB4U, 0xBBU, 0x61U, 0x53U, 0xAEU, 0x11U}};
inline constexpr com::guid clsid_d2d1_affine_transform_2d{
    0x6AA97485U, 0x6354U, 0x4CFCU,
    {0x90U, 0x8CU, 0xE4U, 0xA7U, 0x4FU, 0x62U, 0xC9U, 0x6CU}};
inline constexpr com::guid clsid_d2d1_crop{
    0xE23F7110U, 0x0E9AU, 0x4324U,
    {0xAFU, 0x47U, 0x6AU, 0x2CU, 0x0CU, 0x46U, 0xF3U, 0x5BU}};
inline constexpr com::guid clsid_d2d1_border{
    0x2A2D49C0U, 0x4ACFU, 0x43C7U,
    {0x8CU, 0x6AU, 0x7CU, 0x4AU, 0x27U, 0x87U, 0x4DU, 0x27U}};
inline constexpr com::guid clsid_d2d1_flood{
    0x61C23C20U, 0xAE69U, 0x4D8EU,
    {0x94U, 0xCFU, 0x50U, 0x07U, 0x8DU, 0xF6U, 0x38U, 0xF2U}};
inline constexpr com::guid clsid_d2d1_composite{
    0x48FC9F51U, 0xF6ACU, 0x48F1U,
    {0x8BU, 0x58U, 0x3BU, 0x28U, 0xACU, 0x46U, 0xF7U, 0x6DU}};
inline constexpr com::guid clsid_d2d1_blend{
    0x81C5B77BU, 0x13F8U, 0x4CDDU,
    {0xADU, 0x20U, 0xC8U, 0x90U, 0x54U, 0x7AU, 0xC6U, 0x5DU}};
inline constexpr com::guid clsid_d2d1_shadow{
    0xC67EA361U, 0x1863U, 0x4E69U,
    {0x89U, 0xDBU, 0x69U, 0x5DU, 0x3EU, 0x9AU, 0x5BU, 0x6BU}};
inline constexpr com::guid clsid_d2d1_opacity{
    0x811D79A4U, 0xDE28U, 0x4454U,
    {0x80U, 0x94U, 0xC6U, 0x46U, 0x85U, 0xF8U, 0xBDU, 0x4CU}};
inline constexpr com::guid clsid_d2d1_saturation{
    0x5CB2D9CFU, 0x327DU, 0x459FU,
    {0xA0U, 0xCEU, 0x40U, 0xC0U, 0xB2U, 0x08U, 0x6BU, 0xF7U}};
inline constexpr com::guid clsid_d2d1_hue_rotation{
    0x0F4458ECU, 0x4B32U, 0x491BU,
    {0x9EU, 0x85U, 0xBDU, 0x73U, 0xF4U, 0xD3U, 0xEBU, 0x60U}};
inline constexpr com::guid clsid_d2d1_scale{
    0x9DAF9369U, 0x3846U, 0x4D0EU,
    {0xA4U, 0x4EU, 0x0CU, 0x60U, 0x79U, 0x34U, 0xA5U, 0xD7U}};
inline constexpr com::guid clsid_d2d1_tile{
    0xB0784138U, 0x3B76U, 0x4BC5U,
    {0xB1U, 0x3BU, 0x0FU, 0xA2U, 0xADU, 0x02U, 0x65U, 0x9FU}};
inline constexpr com::guid clsid_d2d1_convolve_matrix{
    0x407F8C08U, 0x5533U, 0x4331U,
    {0xA3U, 0x41U, 0x23U, 0xCCU, 0x38U, 0x77U, 0x84U, 0x3EU}};
inline constexpr com::guid clsid_d2d1_brightness{
    0x8CEA8D1EU, 0x77B0U, 0x4986U,
    {0xB3U, 0xB9U, 0x2FU, 0x0CU, 0x0EU, 0xAEU, 0x78U, 0x87U}};
inline constexpr com::guid clsid_d2d1_contrast{
    0xB648A78AU, 0x0ED5U, 0x4F80U,
    {0xA9U, 0x4AU, 0x8EU, 0x82U, 0x5AU, 0xCAU, 0x6BU, 0x77U}};
inline constexpr com::guid clsid_d2d1_exposure{
    0xB56C8CFAU, 0xF634U, 0x41EEU,
    {0xBEU, 0xE0U, 0xFFU, 0xA6U, 0x17U, 0x10U, 0x60U, 0x04U}};
inline constexpr com::guid clsid_d2d1_tint{
    0x36312B17U, 0xF7DDU, 0x4014U,
    {0x91U, 0x5DU, 0xFFU, 0xCAU, 0x76U, 0x8CU, 0xF2U, 0x11U}};
inline constexpr com::guid clsid_d2d1_grayscale{
    0x36DDE0EBU, 0x3725U, 0x42E0U,
    {0x83U, 0x6DU, 0x52U, 0xFBU, 0x20U, 0xAEU, 0xE6U, 0x44U}};
inline constexpr com::guid clsid_d2d1_invert{
    0xE0C3784DU, 0xCB39U, 0x4E84U,
    {0xB6U, 0xFDU, 0x6BU, 0x72U, 0xF0U, 0x81U, 0x02U, 0x63U}};
inline constexpr com::guid clsid_d2d1_sepia{
    0x3A1AF410U, 0x5F1DU, 0x4DBEU,
    {0x84U, 0xDFU, 0x91U, 0x5DU, 0xA7U, 0x9BU, 0x71U, 0x53U}};
inline constexpr com::guid clsid_d2d1_vignette{
    0xC00C40BEU, 0x5E67U, 0x4CA3U,
    {0x95U, 0xB4U, 0xF4U, 0xB0U, 0x2CU, 0x11U, 0x51U, 0x35U}};
inline constexpr com::guid clsid_d2d1_opacity_metadata{
    0x6C53006AU, 0x4450U, 0x4199U,
    {0xAAU, 0x5BU, 0xADU, 0x16U, 0x56U, 0xFEU, 0xCEU, 0x5EU}};

/* The path enums are the neutral Geometry module's types (same values). */
using fill_mode = ::progpu::native::geometry::fill_mode;
using path_segment = ::progpu::native::geometry::path_segment;
using figure_begin = ::progpu::native::geometry::figure_begin;
using figure_end = ::progpu::native::geometry::figure_end;
using geometry_relation = ::progpu::native::geometry::geometry_relation;

enum class geometry_simplification_option : std::uint32_t {
    cubics_and_lines = 0U,
    lines = 1U
};

using combine_mode = ::progpu::native::geometry::combine_mode;

enum class antialias_mode : std::uint32_t {
    per_primitive = 0U,
    aliased = 1U
};

enum class text_antialias_mode : std::uint32_t {
    default_value = 0U,
    cleartype = 1U,
    grayscale = 2U,
    aliased = 3U
};

enum class primitive_blend : std::uint32_t {
    source_over = 0U,
    copy = 1U,
    minimum = 2U,
    add = 3U,
    maximum = 4U
};

enum class unit_mode : std::uint32_t {
    dips = 0U,
    pixels = 1U
};

enum class pixel_geometry : std::uint32_t {
    flat = 0U,
    rgb = 1U,
    bgr = 2U
};

enum class rendering_mode : std::uint32_t {
    default_value = 0U,
    aliased = 1U,
    gdi_classic = 2U,
    gdi_natural = 3U,
    natural = 4U,
    natural_symmetric = 5U,
    outline = 6U
};

enum class alpha_mode : std::uint32_t {
    unknown = 0U,
    premultiplied = 1U,
    straight = 2U,
    ignore = 3U
};

enum class bitmap_interpolation_mode : std::uint32_t {
    nearest_neighbor = 0U,
    linear = 1U
};

enum class opacity_mask_content : std::uint32_t {
    graphics = 0U,
    text_natural = 1U,
    text_gdi_compatible = 2U
};

enum class measuring_mode : std::uint32_t {
    natural = 0U,
    gdi_classic = 1U,
    gdi_natural = 2U
};

enum class draw_text_options : std::uint32_t {
    none = 0U,
    no_snap = 1U,
    clip = 2U,
    enable_color_font = 4U,
    disable_color_bitmap_snapping = 8U
};

enum class compatible_render_target_options : std::uint32_t {
    none = 0U,
    gdi_compatible = 1U
};

enum class layer_options : std::uint32_t {
    none = 0U,
    initialize_for_cleartype = 1U
};

// D2D1_LAYER_OPTIONS1 is a different contract, not an alias of legacy OPTIONS.
enum class layer_options1 : std::uint32_t {
    none = 0U,
    initialize_from_background = 1U,
    ignore_alpha = 2U
};

enum class gamma : std::uint32_t {
    gamma_2_2 = 0U,
    gamma_1_0 = 1U
};

enum class extend_mode : std::uint32_t {
    clamp = 0U,
    wrap = 1U,
    mirror = 2U
};

struct pixel_format final {
    std::uint32_t format;
    alpha_mode alpha;
};

struct bitmap_properties final {
    pixel_format pixel_format_value;
    float dpi_x;
    float dpi_y;
};

struct bitmap_brush_properties final {
    extend_mode extend_mode_x;
    extend_mode extend_mode_y;
    bitmap_interpolation_mode interpolation_mode;
};

struct size_u final {
    std::uint32_t width;
    std::uint32_t height;
};

struct scene_render_target_properties final {
    std::uint32_t pixel_width;
    std::uint32_t pixel_height;
    float dpi_x;
    float dpi_y;
    std::uint64_t scene_id;
    std::uint64_t generation;
};

struct scene_render_target_summary final {
    std::uint64_t scene_id;
    std::uint64_t generation;
    std::uint32_t draw_count;
    std::int32_t has_clear;
    color_f clear_color;
};

struct drawing_state_description final {
    antialias_mode antialias;
    text_antialias_mode text_antialias;
    std::uint64_t tag1;
    std::uint64_t tag2;
    matrix_3x2_f transform;
};

struct drawing_state_description1 final {
    antialias_mode antialias;
    text_antialias_mode text_antialias;
    std::uint64_t tag1;
    std::uint64_t tag2;
    matrix_3x2_f transform;
    primitive_blend blend;
    unit_mode units;
};

struct quadratic_bezier_segment final {
    point_2f point1;
    point_2f point2;
};

enum class render_target_type : std::uint32_t {
    default_value = 0U,
    software = 1U,
    hardware = 2U
};

enum class render_target_usage : std::uint32_t {
    none = 0U,
    force_bitmap_remoting = 1U,
    gdi_compatible = 2U
};

enum class feature_level : std::uint32_t {
    default_value = 0U,
    level_9 = 0x9100U,
    level_10 = 0xA000U
};

struct render_target_properties final {
    render_target_type type;
    pixel_format pixel_format_value;
    float dpi_x;
    float dpi_y;
    render_target_usage usage;
    feature_level minimum_level;
};
struct hwnd_render_target_properties;

struct factory;
struct geometry;
struct geometry_group;
struct path_geometry;
struct ellipse_geometry;
struct rounded_rectangle_geometry;
struct geometry_sink;
struct stroke_style;
struct drawing_state_block;
struct brush;
struct solid_color_brush;
struct render_target;
struct hwnd_render_target;
struct dc_render_target;
struct bitmap;
struct bitmap_brush;
struct gradient_stop_collection;
struct linear_gradient_brush;
struct radial_gradient_brush;
struct bitmap_render_target;
struct layer;
struct mesh;
struct text_format;
struct text_layout;
struct rendering_parameters;
struct font_face;

/* Direct2D 1.1 forward declarations and value types. */
struct multithread;
struct image;
struct color_context;
struct bitmap1;
struct bitmap_brush1;
struct image_brush;
struct gradient_stop_collection1;
struct path_geometry1;
struct properties;
struct effect;
struct command_sink;
struct command_list;
struct device_context;
struct device;
struct factory1;

enum class interpolation_mode : std::uint32_t {
    nearest_neighbor = 0U,
    linear = 1U,
    cubic = 2U,
    multi_sample_linear = 3U,
    anisotropic = 4U,
    high_quality_cubic = 5U
};

enum class composite_mode : std::uint32_t {
    source_over = 0U,
    destination_over = 1U,
    source_in = 2U,
    destination_in = 3U,
    source_out = 4U,
    destination_out = 5U,
    source_atop = 6U,
    destination_atop = 7U,
    xor_mode = 8U,
    plus = 9U,
    source_copy = 10U,
    bounded_source_copy = 11U,
    mask_invert = 12U
};

enum class blend_mode : std::uint32_t {
    multiply = 0U,
    screen = 1U,
    darken = 2U,
    lighten = 3U,
    dissolve = 4U,
    color_burn = 5U,
    linear_burn = 6U,
    darker_color = 7U,
    lighter_color = 8U,
    color_dodge = 9U,
    linear_dodge = 10U,
    overlay = 11U,
    soft_light = 12U,
    hard_light = 13U,
    vivid_light = 14U,
    linear_light = 15U,
    pin_light = 16U,
    hard_mix = 17U,
    difference = 18U,
    exclusion = 19U,
    hue = 20U,
    saturation = 21U,
    color = 22U,
    luminosity = 23U,
    subtract = 24U,
    division = 25U
};

enum class bitmap_options : std::uint32_t {
    none = 0U,
    target = 1U,
    cannot_draw = 2U,
    cpu_read = 4U,
    gdi_compatible = 8U
};

enum class map_options : std::uint32_t {
    none = 0U,
    read = 1U,
    write = 2U,
    discard = 4U
};

enum class color_space : std::uint32_t {
    custom = 0U,
    srgb = 1U,
    scrgb = 2U
};

enum class buffer_precision : std::uint32_t {
    unknown = 0U,
    precision_8bpc_unorm = 1U,
    precision_8bpc_unorm_srgb = 2U,
    precision_16bpc_unorm = 3U,
    precision_16bpc_float = 4U,
    precision_32bpc_float = 5U
};

enum class color_interpolation_mode : std::uint32_t {
    straight = 0U,
    premultiplied = 1U
};

enum class property_type : std::uint32_t {
    unknown = 0U,
    string = 1U,
    boolean = 2U,
    uint32 = 3U,
    int32 = 4U,
    float_value = 5U,
    vector2 = 6U,
    vector3 = 7U,
    vector4 = 8U,
    blob = 9U,
    iunknown = 10U,
    enum_value = 11U,
    array = 12U,
    clsid = 13U,
    matrix_3x2 = 14U,
    matrix_4x3 = 15U,
    matrix_4x4 = 16U,
    matrix_5x4 = 17U,
    color_context = 18U
};

inline constexpr std::uint32_t invalid_property_index = 0xFFFFFFFFU;

enum class device_context_options : std::uint32_t {
    none = 0U,
    enable_multithreaded_optimizations = 1U
};

struct vector_2f final {
    float x;
    float y;
};

struct vector_3f final {
    float x;
    float y;
    float z;
};

struct vector_4f final {
    float x;
    float y;
    float z;
    float w;
};

struct matrix_4x3_f final {
    float m[4][3];
};

struct matrix_4x4_f final {
    float m[4][4];
};

struct matrix_5x4_f final {
    float m[5][4];
};

struct mapped_rect final {
    std::uint32_t pitch;
    std::uint8_t* bits;
};

struct bitmap_properties1 final {
    pixel_format pixel_format_value;
    float dpi_x;
    float dpi_y;
    bitmap_options options;
    color_context* color_context_value;
};

struct bitmap_brush_properties1 final {
    extend_mode extend_mode_x;
    extend_mode extend_mode_y;
    interpolation_mode interpolation;
};

struct image_brush_properties final {
    rectangle_f source_rectangle;
    extend_mode extend_mode_x;
    extend_mode extend_mode_y;
    interpolation_mode interpolation;
};

struct stroke_style_properties1 final {
    cap_style start_cap;
    cap_style end_cap;
    cap_style dash_cap;
    line_join line_join_value;
    float miter_limit;
    dash_style dash_style_value;
    float dash_offset;
    stroke_transform_type transform_type;
};

struct rendering_controls final {
    buffer_precision precision;
    size_u tile_size;
};

struct point_description final {
    point_2f point;
    point_2f unit_tangent_vector;
    std::uint32_t end_segment;
    std::uint32_t end_figure;
    float length_to_end_segment;
};

struct glyph_run_description final {
    const wchar_t* locale_name;
    const wchar_t* string;
    std::uint32_t string_length;
    const std::uint16_t* cluster_map;
    std::uint32_t text_position;
};

struct effect_input_description final {
    effect* effect_value;
    std::uint32_t input_index;
    rectangle_f input_rectangle;
};

using property_set_function = com::result (PROGPU_NATIVE_COM_CALL*)(
    com::unknown* effect,
    const std::uint8_t* data,
    std::uint32_t data_size) noexcept;
using property_get_function = com::result (PROGPU_NATIVE_COM_CALL*)(
    const com::unknown* effect,
    std::uint8_t* data,
    std::uint32_t data_size,
    std::uint32_t* actual_size) noexcept;

struct property_binding final {
    const wchar_t* property_name;
    property_set_function set_function;
    property_get_function get_function;
};

using effect_factory_callback = com::result (PROGPU_NATIVE_COM_CALL*)(
    com::unknown** effect_impl) noexcept;

/* Canonical DirectWrite glyph ABI used by ID2D1RenderTarget::DrawGlyphRun.
 * These shapes intentionally stop at the already-shaped glyph boundary: the
 * render target consumes an IDWriteFontFace-compatible outline provider and
 * never remaps characters or owns paragraph layout. */
struct glyph_offset final {
    float advance_offset;
    float ascender_offset;
};

struct glyph_run final {
    font_face* font_face_value;
    float font_em_size;
    std::uint32_t glyph_count;
    const std::uint16_t* glyph_indices;
    const float* glyph_advances;
    const glyph_offset* glyph_offsets;
    std::int32_t is_sideways;
    std::uint32_t bidi_level;
};

struct underline final {
    float width;
    float thickness;
    float offset;
    float run_height;
    std::uint32_t reading_direction;
    std::uint32_t flow_direction;
    const wchar_t* locale_name;
    measuring_mode measuring;
};

struct strikethrough final {
    float width;
    float thickness;
    float offset;
    std::uint32_t reading_direction;
    std::uint32_t flow_direction;
    const wchar_t* locale_name;
    measuring_mode measuring;
};

struct layer_parameters final {
    rectangle_f content_bounds;
    geometry* geometric_mask;
    antialias_mode mask_antialias_mode;
    matrix_3x2_f mask_transform;
    float opacity;
    brush* opacity_brush;
    layer_options options;
};

struct layer_parameters1 final {
    rectangle_f content_bounds;
    geometry* geometric_mask;
    antialias_mode mask_antialias_mode;
    matrix_3x2_f mask_transform;
    float opacity;
    brush* opacity_brush;
    layer_options1 options;
};

struct simplified_geometry_sink : com::unknown {
    virtual void PROGPU_NATIVE_COM_CALL SetFillMode(fill_mode value)
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetSegmentFlags(path_segment value)
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL BeginFigure(
        point_2f start,
        figure_begin begin) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL AddLines(
        const point_2f* points,
        std::uint32_t point_count) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL AddBeziers(
        const bezier_segment* beziers,
        std::uint32_t bezier_count) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL EndFigure(figure_end end)
        noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Close() noexcept = 0;
};

/* IDWriteFontFace's canonical vtable prefix through GetGlyphRunOutline. The
 * trailing DirectWrite methods are not needed to consume already-shaped runs,
 * so portable providers only need this stable prefix while native Windows
 * IDWriteFontFace objects remain ABI-compatible. */
struct font_face : com::unknown {
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetType() noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetFiles(
        std::uint32_t* file_count,
        com::unknown** font_files) noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetIndex() noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetSimulations() noexcept = 0;
    virtual std::int32_t PROGPU_NATIVE_COM_CALL IsSymbolFont() noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetMetrics(void* metrics) noexcept = 0;
    virtual std::uint16_t PROGPU_NATIVE_COM_CALL GetGlyphCount() noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetDesignGlyphMetrics(
        const std::uint16_t* glyph_indices,
        std::uint32_t glyph_count,
        void* glyph_metrics,
        std::int32_t is_sideways) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetGlyphIndices(
        const std::uint32_t* code_points,
        std::uint32_t code_point_count,
        std::uint16_t* glyph_indices) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL TryGetFontTable(
        std::uint32_t open_type_table_tag,
        const void** table_data,
        std::uint32_t* table_size,
        void** table_context,
        std::int32_t* exists) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL ReleaseFontTable(
        void* table_context) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetGlyphRunOutline(
        float em_size,
        const std::uint16_t* glyph_indices,
        const float* glyph_advances,
        const glyph_offset* glyph_offsets,
        std::uint32_t glyph_count,
        std::int32_t is_sideways,
        std::int32_t is_right_to_left,
        simplified_geometry_sink* geometry_sink_value) noexcept = 0;
};

/* Canonical IDWriteRenderingParams vtable. Render targets retain this typed
 * state exactly; vector-outline drawing remains GPU-native and does not
 * rasterize glyphs on the CPU to apply it. */
struct rendering_parameters : com::unknown {
    virtual float PROGPU_NATIVE_COM_CALL GetGamma() noexcept = 0;
    virtual float PROGPU_NATIVE_COM_CALL GetEnhancedContrast() noexcept = 0;
    virtual float PROGPU_NATIVE_COM_CALL GetClearTypeLevel() noexcept = 0;
    virtual pixel_geometry PROGPU_NATIVE_COM_CALL GetPixelGeometry()
        noexcept = 0;
    virtual rendering_mode PROGPU_NATIVE_COM_CALL GetRenderingMode()
        noexcept = 0;
};

/* Canonical IDWritePixelSnapping/IDWriteTextRenderer callback vtable. A
 * portable text layout can call this interface exactly as system DirectWrite
 * does; the renderer converts callbacks into the same target scene. */
struct text_renderer : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL IsPixelSnappingDisabled(
        void* client_drawing_context,
        std::int32_t* is_disabled) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetCurrentTransform(
        void* client_drawing_context,
        matrix_3x2_f* transform) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetPixelsPerDip(
        void* client_drawing_context,
        float* pixels_per_dip) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawGlyphRun(
        void* client_drawing_context,
        float baseline_origin_x,
        float baseline_origin_y,
        measuring_mode measuring,
        const glyph_run* glyphs,
        const void* glyph_run_description,
        com::unknown* client_drawing_effect) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawUnderline(
        void* client_drawing_context,
        float baseline_origin_x,
        float baseline_origin_y,
        const underline* underline_value,
        com::unknown* client_drawing_effect) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawStrikethrough(
        void* client_drawing_context,
        float baseline_origin_x,
        float baseline_origin_y,
        const strikethrough* strikethrough_value,
        com::unknown* client_drawing_effect) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawInlineObject(
        void* client_drawing_context,
        float origin_x,
        float origin_y,
        com::unknown* inline_object,
        std::int32_t is_sideways,
        std::int32_t is_right_to_left,
        com::unknown* client_drawing_effect) noexcept = 0;
};

/* A typed portable extension implemented by ProGPU-owned text formats. The
 * original IDWriteTextFormat has no GetFactory method, so DrawText cannot
 * construct a layout cross-platform without this explicit seam. */
struct portable_text_layout_factory : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateTextLayout(
        const wchar_t* text,
        std::uint32_t text_length,
        float maximum_width,
        float maximum_height,
        measuring_mode measuring,
        text_layout** layout) noexcept = 0;
};

struct geometry_sink : simplified_geometry_sink {
    virtual void PROGPU_NATIVE_COM_CALL AddLine(point_2f point) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL AddBezier(
        const bezier_segment* bezier) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL AddQuadraticBezier(
        const quadratic_bezier_segment* bezier) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL AddQuadraticBeziers(
        const quadratic_bezier_segment* beziers,
        std::uint32_t bezier_count) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL AddArc(
        const arc_segment* arc) noexcept = 0;
};

struct tessellation_sink : com::unknown {
    virtual void PROGPU_NATIVE_COM_CALL AddTriangles(
        const triangle* triangles,
        std::uint32_t triangle_count) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Close() noexcept = 0;
};

struct wic_bitmap_source : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL GetSize(
        std::uint32_t* width,
        std::uint32_t* height) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetPixelFormat(
        com::guid* pixel_format) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetResolution(
        double* dpi_x,
        double* dpi_y) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CopyPalette(
        com::unknown* palette) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const wic_rectangle* rectangle,
        std::uint32_t stride,
        std::uint32_t buffer_size,
        std::uint8_t* buffer) noexcept = 0;
};

struct wic_bitmap_lock : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL GetSize(
        std::uint32_t* width,
        std::uint32_t* height) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetStride(
        std::uint32_t* stride) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetDataPointer(
        std::uint32_t* buffer_size,
        std::uint8_t** data) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetPixelFormat(
        com::guid* pixel_format) noexcept = 0;
};

struct resource : com::unknown {
    virtual void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept = 0;
};

struct mesh : resource {
    virtual com::result PROGPU_NATIVE_COM_CALL Open(
        tessellation_sink** sink) noexcept = 0;
};

struct geometry : resource {
    virtual com::result PROGPU_NATIVE_COM_CALL GetBounds(
        const matrix_3x2_f* world_transform,
        rectangle_f* bounds) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetWidenedBounds(
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        rectangle_f* bounds) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL StrokeContainsPoint(
        point_2f point,
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        std::int32_t* contains) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL FillContainsPoint(
        point_2f point,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        std::int32_t* contains) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CompareWithGeometry(
        geometry* input_geometry,
        const matrix_3x2_f* input_geometry_transform,
        float flattening_tolerance,
        geometry_relation* relation) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Simplify(
        geometry_simplification_option simplification_option,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* geometry_sink) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Tessellate(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        tessellation_sink* sink) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CombineWithGeometry(
        geometry* input_geometry,
        combine_mode mode,
        const matrix_3x2_f* input_geometry_transform,
        float flattening_tolerance,
        simplified_geometry_sink* geometry_sink) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Outline(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* geometry_sink) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL ComputeArea(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        float* area) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL ComputeLength(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        float* length) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL ComputePointAtLength(
        float length,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        point_2f* point,
        point_2f* unit_tangent) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Widen(
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* geometry_sink) const noexcept = 0;
};

struct rectangle_geometry : geometry {
    virtual void PROGPU_NATIVE_COM_CALL GetRect(rectangle_f* rectangle) const
        noexcept = 0;
};

struct transformed_geometry : geometry {
    virtual void PROGPU_NATIVE_COM_CALL GetSourceGeometry(
        geometry** source) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept = 0;
};

struct ellipse_geometry : geometry {
    virtual void PROGPU_NATIVE_COM_CALL GetEllipse(ellipse* value) const
        noexcept = 0;
};

struct rounded_rectangle_geometry : geometry {
    virtual void PROGPU_NATIVE_COM_CALL GetRoundedRect(
        rounded_rectangle* value) const noexcept = 0;
};

struct geometry_group : geometry {
    virtual fill_mode PROGPU_NATIVE_COM_CALL GetFillMode() const
        noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetSourceGeometryCount()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetSourceGeometries(
        geometry** geometries,
        std::uint32_t geometry_count) const noexcept = 0;
};

struct stroke_style : resource {
    virtual cap_style PROGPU_NATIVE_COM_CALL GetStartCap() const
        noexcept = 0;
    virtual cap_style PROGPU_NATIVE_COM_CALL GetEndCap() const
        noexcept = 0;
    virtual cap_style PROGPU_NATIVE_COM_CALL GetDashCap() const
        noexcept = 0;
    virtual float PROGPU_NATIVE_COM_CALL GetMiterLimit() const
        noexcept = 0;
    virtual line_join PROGPU_NATIVE_COM_CALL GetLineJoin() const
        noexcept = 0;
    virtual float PROGPU_NATIVE_COM_CALL GetDashOffset() const
        noexcept = 0;
    virtual dash_style PROGPU_NATIVE_COM_CALL GetDashStyle() const
        noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetDashesCount() const
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetDashes(
        float* dashes,
        std::uint32_t dash_count) const noexcept = 0;
};

struct stroke_style1 : stroke_style {
    virtual stroke_transform_type PROGPU_NATIVE_COM_CALL
        GetStrokeTransformType() const noexcept = 0;
};

struct drawing_state_block : resource {
    virtual void PROGPU_NATIVE_COM_CALL GetDescription(
        drawing_state_description* description) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetDescription(
        const drawing_state_description* description) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetTextRenderingParams(
        rendering_parameters* parameters) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetTextRenderingParams(
        rendering_parameters** parameters) const noexcept = 0;
};

struct drawing_state_block1 : drawing_state_block {
    virtual void PROGPU_NATIVE_COM_CALL GetDescription1(
        drawing_state_description1* description) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetDescription1(
        const drawing_state_description1* description) noexcept = 0;
};

struct layer : resource {
    virtual size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept = 0;
};

struct brush : resource {
    virtual void PROGPU_NATIVE_COM_CALL SetOpacity(float opacity)
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept = 0;
    virtual float PROGPU_NATIVE_COM_CALL GetOpacity() const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept = 0;
};

struct solid_color_brush : brush {
    virtual void PROGPU_NATIVE_COM_CALL SetColor(
        const color_f* color) noexcept = 0;
    virtual color_f PROGPU_NATIVE_COM_CALL GetColor() const noexcept = 0;
};

struct image : resource {};

struct bitmap : image {
    virtual size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept = 0;
    virtual size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept = 0;
    virtual pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u* destination_point,
        bitmap* source,
        const rectangle_u* source_rectangle) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u* destination_point,
        render_target* source,
        const rectangle_u* source_rectangle) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u* destination_rectangle,
        const void* source_data,
        std::uint32_t pitch) noexcept = 0;
};

struct bitmap_brush : brush {
    virtual void PROGPU_NATIVE_COM_CALL SetExtendModeX(
        extend_mode extend) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetExtendModeY(
        extend_mode extend) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetInterpolationMode(
        bitmap_interpolation_mode interpolation) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetBitmap(bitmap* value) noexcept = 0;
    virtual extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeX()
        const noexcept = 0;
    virtual extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeY()
        const noexcept = 0;
    virtual bitmap_interpolation_mode PROGPU_NATIVE_COM_CALL
        GetInterpolationMode() const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetBitmap(bitmap** value)
        const noexcept = 0;
};

struct gradient_stop_collection : resource {
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetGradientStopCount()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetGradientStops(
        gradient_stop* gradient_stops,
        std::uint32_t gradient_stop_count) const noexcept = 0;
    virtual gamma PROGPU_NATIVE_COM_CALL GetColorInterpolationGamma()
        const noexcept = 0;
    virtual extend_mode PROGPU_NATIVE_COM_CALL GetExtendMode()
        const noexcept = 0;
};

struct linear_gradient_brush : brush {
    virtual void PROGPU_NATIVE_COM_CALL SetStartPoint(point_2f start_point)
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetEndPoint(point_2f end_point)
        noexcept = 0;
    virtual point_2f PROGPU_NATIVE_COM_CALL GetStartPoint()
        const noexcept = 0;
    virtual point_2f PROGPU_NATIVE_COM_CALL GetEndPoint()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetGradientStopCollection(
        gradient_stop_collection** collection) const noexcept = 0;
};

struct radial_gradient_brush : brush {
    virtual void PROGPU_NATIVE_COM_CALL SetCenter(point_2f center)
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetGradientOriginOffset(
        point_2f gradient_origin_offset) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetRadiusX(float radius_x)
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetRadiusY(float radius_y)
        noexcept = 0;
    virtual point_2f PROGPU_NATIVE_COM_CALL GetCenter() const noexcept = 0;
    virtual point_2f PROGPU_NATIVE_COM_CALL GetGradientOriginOffset()
        const noexcept = 0;
    virtual float PROGPU_NATIVE_COM_CALL GetRadiusX() const noexcept = 0;
    virtual float PROGPU_NATIVE_COM_CALL GetRadiusY() const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetGradientStopCollection(
        gradient_stop_collection** collection) const noexcept = 0;
};

/* ProGPU's stable activation seam for resources that the original factory
 * cannot create. Its IID and method order match the Windows provider's
 * IProGpuD2DCompatFactoryNative contract. */
struct factory_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateSolidColorBrush(
        const color_f* color,
        const brush_properties* properties,
        solid_color_brush** value) noexcept = 0;
};

/* A separate IID keeps the established Windows factory extension immutable. */
struct scene_factory_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateSceneRenderTarget(
        const scene_render_target_properties* properties,
        render_target** value) noexcept = 0;
};

/* Explicit storage semantics for ordinary scene targets. A separate IID keeps
 * formatless scene creation and both established factory vtables unchanged.
 * Formats must be concrete; this does not select or create a GPU device. */
struct formatted_scene_factory_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateFormattedSceneRenderTarget(
        const scene_render_target_properties* properties,
        const pixel_format* format,
        render_target** value) noexcept = 0;
};

struct scene_render_target_native : com::unknown {
    virtual std::uint64_t PROGPU_NATIVE_COM_CALL GetRequiredSceneSize()
        const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL BuildScene(
        void* destination,
        std::uint64_t destination_size,
        std::uint64_t* bytes_written) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetSummary(
        scene_render_target_summary* summary) const noexcept = 0;
};

// Optional portable OPTIONS1 entrypoint, leaving ID2D1RenderTarget's original
// vtable and legacy INITIALIZE_FOR_CLEARTYPE identity untouched. PopLayer and
// EndDraw/error tags remain those of the owning render_target.
struct scene_layer_options_native : com::unknown {
    virtual void PROGPU_NATIVE_COM_CALL PushLayer1(
        const layer_parameters1* parameters,
        layer* layer_value) noexcept = 0;
};

struct path_geometry : geometry {
    virtual com::result PROGPU_NATIVE_COM_CALL Open(
        geometry_sink** sink) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Stream(
        geometry_sink* sink) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetSegmentCount(
        std::uint32_t* count) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetFigureCount(
        std::uint32_t* count) const noexcept = 0;
};

/* The method order is the original ID2D1RenderTarget vtable. Resource families
 * not yet represented by portable descriptors retain their slots and fail
 * closed in the scene target implementation. */
struct render_target : resource {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateBitmap(
        size_u size,
        const void* source_data,
        std::uint32_t pitch,
        const bitmap_properties* properties,
        bitmap** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateBitmapFromWicBitmap(
        com::unknown* source,
        const bitmap_properties* properties,
        bitmap** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateSharedBitmap(
        com::guid_ref interface_id,
        void* data,
        const bitmap_properties* properties,
        bitmap** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateBitmapBrush(
        bitmap* source,
        const bitmap_brush_properties* bitmap_properties_value,
        const brush_properties* properties,
        bitmap_brush** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateSolidColorBrush(
        const color_f* color,
        const brush_properties* properties,
        solid_color_brush** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateGradientStopCollection(
        const gradient_stop* gradient_stops,
        std::uint32_t gradient_stop_count,
        gamma color_interpolation_gamma,
        extend_mode extend_mode_value,
        gradient_stop_collection** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateLinearGradientBrush(
        const linear_gradient_brush_properties* gradient_properties,
        const brush_properties* properties,
        gradient_stop_collection* stops,
        linear_gradient_brush** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateRadialGradientBrush(
        const radial_gradient_brush_properties* gradient_properties,
        const brush_properties* properties,
        gradient_stop_collection* stops,
        radial_gradient_brush** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateCompatibleRenderTarget(
        const size_f* desired_size,
        const size_u* desired_pixel_size,
        const pixel_format* desired_format,
        compatible_render_target_options options,
        bitmap_render_target** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateLayer(
        const size_f* size,
        layer** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateMesh(
        mesh** value) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawLine(
        point_2f point0,
        point_2f point1,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawRectangle(
        const rectangle_f* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL FillRectangle(
        const rectangle_f* rectangle,
        brush* brush_value) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawRoundedRectangle(
        const rounded_rectangle* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL FillRoundedRectangle(
        const rounded_rectangle* rectangle,
        brush* brush_value) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawEllipse(
        const ellipse* ellipse_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL FillEllipse(
        const ellipse* ellipse_value,
        brush* brush_value) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawGeometry(
        geometry* geometry_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL FillGeometry(
        geometry* geometry_value,
        brush* brush_value,
        brush* opacity_brush) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL FillMesh(
        mesh* mesh_value,
        brush* brush_value) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL FillOpacityMask(
        bitmap* mask,
        brush* brush_value,
        opacity_mask_content content,
        const rectangle_f* destination,
        const rectangle_f* source) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawBitmap(
        bitmap* bitmap_value,
        const rectangle_f* destination,
        float opacity,
        bitmap_interpolation_mode interpolation,
        const rectangle_f* source) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawText(
        const wchar_t* text,
        std::uint32_t text_length,
        text_format* format,
        const rectangle_f* layout_rectangle,
        brush* default_brush,
        draw_text_options options,
        measuring_mode measuring) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawTextLayout(
        point_2f origin,
        text_layout* layout,
        brush* default_brush,
        draw_text_options options) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawGlyphRun(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        brush* foreground,
        measuring_mode measuring) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetAntialiasMode(
        antialias_mode mode) noexcept = 0;
    virtual antialias_mode PROGPU_NATIVE_COM_CALL GetAntialiasMode()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetTextAntialiasMode(
        text_antialias_mode mode) noexcept = 0;
    virtual text_antialias_mode PROGPU_NATIVE_COM_CALL GetTextAntialiasMode()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetTextRenderingParams(
        rendering_parameters* parameters) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetTextRenderingParams(
        rendering_parameters** parameters) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetTags(
        std::uint64_t tag1,
        std::uint64_t tag2) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetTags(
        std::uint64_t* tag1,
        std::uint64_t* tag2) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL PushLayer(
        const layer_parameters* parameters,
        layer* layer_value) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL PopLayer() noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Flush(
        std::uint64_t* tag1,
        std::uint64_t* tag2) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SaveDrawingState(
        drawing_state_block* state) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL RestoreDrawingState(
        drawing_state_block* state) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL PushAxisAlignedClip(
        const rectangle_f* rectangle,
        antialias_mode mode) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL PopAxisAlignedClip() noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL Clear(
        const color_f* clear_color) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL BeginDraw() noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL EndDraw(
        std::uint64_t* tag1,
        std::uint64_t* tag2) noexcept = 0;
    virtual pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetDpi(
        float dpi_x,
        float dpi_y) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept = 0;
    virtual size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept = 0;
    virtual size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetMaximumBitmapSize()
        const noexcept = 0;
    virtual std::int32_t PROGPU_NATIVE_COM_CALL IsSupported(
        const render_target_properties* properties) const noexcept = 0;
};

struct bitmap_render_target : render_target {
    virtual com::result PROGPU_NATIVE_COM_CALL GetBitmap(
        bitmap** value) noexcept = 0;
};

/* The method order matches the original ID2D1Factory vtable. Unsupported
 * resource families are deliberately present and return not_implemented so
 * adding resource support cannot shift later ABI slots. Opaque descriptor
 * declarations are expanded only as their resource families become portable. */
struct factory : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL ReloadSystemMetrics()
        noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetDesktopDpi(
        float* dpi_x,
        float* dpi_y) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateRectangleGeometry(
        const rectangle_f* rectangle,
        rectangle_geometry** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateRoundedRectangleGeometry(
        const rounded_rectangle* rectangle,
        rounded_rectangle_geometry** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateEllipseGeometry(
        const ellipse* ellipse_value,
        ellipse_geometry** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateGeometryGroup(
        fill_mode mode,
        geometry** geometries,
        std::uint32_t geometry_count,
        geometry_group** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateTransformedGeometry(
        geometry* source,
        const matrix_3x2_f* transform,
        transformed_geometry** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreatePathGeometry(
        path_geometry** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateStrokeStyle(
        const stroke_style_properties* properties,
        const float* dashes,
        std::uint32_t dash_count,
        stroke_style** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateDrawingStateBlock(
        const drawing_state_description* description,
        rendering_parameters* text_rendering_parameters,
        drawing_state_block** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateWicBitmapRenderTarget(
        com::unknown* target,
        const render_target_properties* properties,
        render_target** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateHwndRenderTarget(
        const render_target_properties* properties,
        const hwnd_render_target_properties* hwnd_properties,
        hwnd_render_target** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateDxgiSurfaceRenderTarget(
        com::unknown* surface,
        const render_target_properties* properties,
        render_target** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateDCRenderTarget(
        const render_target_properties* properties,
        dc_render_target** value) noexcept = 0;
};

/* Canonical Direct2D 1.1 COM interfaces matching d2d1_1.h vtable layouts. */
struct multithread : com::unknown {
    virtual std::int32_t PROGPU_NATIVE_COM_CALL GetMultithreadProtected()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL Enter() noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL Leave() noexcept = 0;
};

struct color_context : resource {
    virtual color_space PROGPU_NATIVE_COM_CALL GetColorSpace()
        const noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetProfileSize()
        const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetProfile(
        std::uint8_t* profile,
        std::uint32_t profile_size) const noexcept = 0;
};

struct bitmap1 : bitmap {
    virtual void PROGPU_NATIVE_COM_CALL GetColorContext(
        color_context** value) const noexcept = 0;
    virtual bitmap_options PROGPU_NATIVE_COM_CALL GetOptions()
        const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetSurface(
        com::unknown** dxgi_surface) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Map(
        map_options options,
        mapped_rect* mapped_rect_value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Unmap() noexcept = 0;
};

struct bitmap_brush1 : bitmap_brush {
    virtual void PROGPU_NATIVE_COM_CALL SetInterpolationMode1(
        interpolation_mode interpolation) noexcept = 0;
    virtual interpolation_mode PROGPU_NATIVE_COM_CALL GetInterpolationMode1()
        const noexcept = 0;
};

struct image_brush : brush {
    virtual void PROGPU_NATIVE_COM_CALL SetImage(image* value) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetExtendModeX(
        extend_mode extend) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetExtendModeY(
        extend_mode extend) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetInterpolationMode(
        interpolation_mode interpolation) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetSourceRectangle(
        const rectangle_f* source_rectangle) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetImage(image** value)
        const noexcept = 0;
    virtual extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeX()
        const noexcept = 0;
    virtual extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeY()
        const noexcept = 0;
    virtual interpolation_mode PROGPU_NATIVE_COM_CALL GetInterpolationMode()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetSourceRectangle(
        rectangle_f* source_rectangle) const noexcept = 0;
};

struct gradient_stop_collection1 : gradient_stop_collection {
    virtual void PROGPU_NATIVE_COM_CALL GetGradientStops1(
        gradient_stop* gradient_stops,
        std::uint32_t gradient_stop_count) const noexcept = 0;
    virtual color_space PROGPU_NATIVE_COM_CALL GetPreInterpolationSpace()
        const noexcept = 0;
    virtual color_space PROGPU_NATIVE_COM_CALL GetPostInterpolationSpace()
        const noexcept = 0;
    virtual buffer_precision PROGPU_NATIVE_COM_CALL GetBufferPrecision()
        const noexcept = 0;
    virtual color_interpolation_mode PROGPU_NATIVE_COM_CALL
        GetColorInterpolationMode() const noexcept = 0;
};

struct path_geometry1 : path_geometry {
    virtual com::result PROGPU_NATIVE_COM_CALL ComputePointAndSegmentAtLength(
        float length,
        std::uint32_t start_segment,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        point_description* point_description_value) const noexcept = 0;
};

struct properties : com::unknown {
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyCount()
        const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetPropertyName(
        std::uint32_t index,
        wchar_t* name,
        std::uint32_t name_count) const noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyNameLength(
        std::uint32_t index) const noexcept = 0;
    virtual property_type PROGPU_NATIVE_COM_CALL GetType(
        std::uint32_t index) const noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyIndex(
        const wchar_t* name) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetValueByName(
        const wchar_t* name,
        property_type type,
        const std::uint8_t* data,
        std::uint32_t data_size) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetValue(
        std::uint32_t index,
        property_type type,
        const std::uint8_t* data,
        std::uint32_t data_size) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetValueByName(
        const wchar_t* name,
        property_type type,
        std::uint8_t* data,
        std::uint32_t data_size) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetValue(
        std::uint32_t index,
        property_type type,
        std::uint8_t* data,
        std::uint32_t data_size) const noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetValueSize(
        std::uint32_t index) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetSubProperties(
        std::uint32_t index,
        properties** sub_properties) const noexcept = 0;
};

struct effect : properties {
    virtual void PROGPU_NATIVE_COM_CALL SetInput(
        std::uint32_t index,
        image* input,
        std::int32_t invalidate) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetInputCount(
        std::uint32_t input_count) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetInput(
        std::uint32_t index,
        image** input) const noexcept = 0;
    virtual std::uint32_t PROGPU_NATIVE_COM_CALL GetInputCount()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetOutput(
        image** output_image) const noexcept = 0;
};

struct command_sink : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL BeginDraw() noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL EndDraw() noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetAntialiasMode(
        antialias_mode mode) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetTags(
        std::uint64_t tag1,
        std::uint64_t tag2) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetTextAntialiasMode(
        text_antialias_mode mode) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetTextRenderingParams(
        rendering_parameters* parameters) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetPrimitiveBlend(
        primitive_blend blend) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL SetUnitMode(
        unit_mode mode) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Clear(
        const color_f* color) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawGlyphRun(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        const glyph_run_description* description,
        brush* foreground_brush,
        measuring_mode measuring) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawLine(
        point_2f point0,
        point_2f point1,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawGeometry(
        geometry* geometry_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawRectangle(
        const rectangle_f* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawBitmap(
        bitmap* bitmap_value,
        const rectangle_f* destination_rectangle,
        float opacity,
        interpolation_mode interpolation,
        const rectangle_f* source_rectangle,
        const matrix_4x4_f* perspective_transform) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawImage(
        image* image_value,
        const point_2f* target_offset,
        const rectangle_f* image_rectangle,
        interpolation_mode interpolation,
        composite_mode composite) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL DrawGdiMetafile(
        com::unknown* gdi_metafile,
        const point_2f* target_offset) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL FillMesh(
        mesh* mesh_value,
        brush* brush_value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL FillOpacityMask(
        bitmap* opacity_mask,
        brush* brush_value,
        const rectangle_f* destination_rectangle,
        const rectangle_f* source_rectangle) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL FillGeometry(
        geometry* geometry_value,
        brush* brush_value,
        brush* opacity_brush) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL FillRectangle(
        const rectangle_f* rectangle,
        brush* brush_value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL PushAxisAlignedClip(
        const rectangle_f* clip_rectangle,
        antialias_mode mode) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL PushLayer(
        const layer_parameters1* parameters,
        layer* layer_value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL PopAxisAlignedClip() noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL PopLayer() noexcept = 0;
};

struct command_list : image {
    virtual com::result PROGPU_NATIVE_COM_CALL Stream(
        command_sink* sink) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL Close() noexcept = 0;
};

/* Method suffixes distinguish overloaded ID2D1RenderTarget slots while
 * preserving the exact ID2D1DeviceContext binary COM vtable layout. */
struct device_context : render_target {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateBitmap1(
        size_u size,
        const void* source_data,
        std::uint32_t pitch,
        const bitmap_properties1* properties,
        bitmap1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateBitmapFromWicBitmap1(
        com::unknown* wic_source,
        const bitmap_properties1* properties,
        bitmap1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateColorContext(
        color_space space,
        const std::uint8_t* profile,
        std::uint32_t profile_size,
        color_context** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateColorContextFromFilename(
        const wchar_t* filename,
        color_context** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL
        CreateColorContextFromWicColorContext(
            com::unknown* wic_color_context,
            color_context** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateBitmapFromDxgiSurface(
        com::unknown* surface,
        const bitmap_properties1* properties,
        bitmap1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateEffect(
        com::guid_ref effect_id,
        effect** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateGradientStopCollection1(
        const gradient_stop* straight_alpha_gradient_stops,
        std::uint32_t straight_alpha_gradient_stops_count,
        color_space pre_interpolation_space,
        color_space post_interpolation_space,
        buffer_precision precision,
        extend_mode extend_mode_value,
        color_interpolation_mode interpolation_mode_value,
        gradient_stop_collection1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateImageBrush(
        image* image_value,
        const image_brush_properties* image_brush_properties_value,
        const brush_properties* brush_properties_value,
        image_brush** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateBitmapBrush1(
        bitmap* bitmap_value,
        const bitmap_brush_properties1* bitmap_brush_properties_value,
        const brush_properties* brush_properties_value,
        bitmap_brush1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateCommandList(
        command_list** value) noexcept = 0;
    virtual std::int32_t PROGPU_NATIVE_COM_CALL IsDxgiFormatSupported(
        std::uint32_t format) const noexcept = 0;
    virtual std::int32_t PROGPU_NATIVE_COM_CALL IsBufferPrecisionSupported(
        buffer_precision precision) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetImageLocalBounds(
        image* image_value,
        rectangle_f* local_bounds) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetImageWorldBounds(
        image* image_value,
        rectangle_f* world_bounds) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetGlyphRunWorldBounds(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        measuring_mode measuring,
        rectangle_f* bounds) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetDevice(
        device** value) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetTarget(
        image* target_image) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetTarget(
        image** target_image) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetRenderingControls(
        const rendering_controls* controls) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetRenderingControls(
        rendering_controls* controls) const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetPrimitiveBlend(
        primitive_blend blend) noexcept = 0;
    virtual primitive_blend PROGPU_NATIVE_COM_CALL GetPrimitiveBlend()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetUnitMode(
        unit_mode mode) noexcept = 0;
    virtual unit_mode PROGPU_NATIVE_COM_CALL GetUnitMode()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawGlyphRun1(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        const glyph_run_description* description,
        brush* foreground_brush,
        measuring_mode measuring) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawImage(
        image* image_value,
        const point_2f* target_offset,
        const rectangle_f* image_rectangle,
        interpolation_mode interpolation,
        composite_mode composite) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawGdiMetafile(
        com::unknown* gdi_metafile,
        const point_2f* target_offset) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL DrawBitmap1(
        bitmap* bitmap_value,
        const rectangle_f* destination_rectangle,
        float opacity,
        interpolation_mode interpolation,
        const rectangle_f* source_rectangle,
        const matrix_4x4_f* perspective_transform) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL PushLayer1(
        const layer_parameters1* parameters,
        layer* layer_value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL InvalidateEffectInputRectangle(
        effect* effect_value,
        std::uint32_t input,
        const rectangle_f* input_rectangle) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetEffectInvalidRectangleCount(
        effect* effect_value,
        std::uint32_t* rectangle_count) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetEffectInvalidRectangles(
        effect* effect_value,
        rectangle_f* rectangles,
        std::uint32_t rectangles_count) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetEffectRequiredInputRectangles(
        effect* render_effect,
        const rectangle_f* render_image_rectangle,
        const effect_input_description* input_descriptions,
        rectangle_f* required_input_rects,
        std::uint32_t input_count) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL FillOpacityMask1(
        bitmap* opacity_mask,
        brush* brush_value,
        const rectangle_f* destination_rectangle,
        const rectangle_f* source_rectangle) noexcept = 0;
};

struct device : resource {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateDeviceContext(
        device_context_options options,
        device_context** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreatePrintControl(
        com::unknown* wic_factory,
        com::unknown* document_target,
        const void* print_control_properties,
        com::unknown** print_control) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL SetMaximumTextureMemory(
        std::uint64_t maximum_in_bytes) noexcept = 0;
    virtual std::uint64_t PROGPU_NATIVE_COM_CALL GetMaximumTextureMemory()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL ClearResources(
        std::uint32_t milliseconds_since_use) noexcept = 0;
};

struct factory1 : factory {
    virtual com::result PROGPU_NATIVE_COM_CALL CreateDevice(
        com::unknown* dxgi_device,
        device** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateStrokeStyle1(
        const stroke_style_properties1* properties,
        const float* dashes,
        std::uint32_t dash_count,
        stroke_style1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreatePathGeometry1(
        path_geometry1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateDrawingStateBlock1(
        const drawing_state_description1* description,
        rendering_parameters* text_rendering_parameters,
        drawing_state_block1** value) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CreateGdiMetafile(
        com::unknown* metafile_stream,
        com::unknown** metafile) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL RegisterEffectFromStream(
        com::guid_ref class_id,
        com::unknown* property_xml,
        const property_binding* bindings,
        std::uint32_t bindings_count,
        effect_factory_callback effect_factory) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL RegisterEffectFromString(
        com::guid_ref class_id,
        const wchar_t* property_xml,
        const property_binding* bindings,
        std::uint32_t bindings_count,
        effect_factory_callback effect_factory) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL UnregisterEffect(
        com::guid_ref class_id) noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetRegisteredEffects(
        com::guid* effects,
        std::uint32_t effects_count,
        std::uint32_t* effects_returned,
        std::uint32_t* effects_registered) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetEffectProperties(
        com::guid_ref effect_id,
        properties** value) const noexcept = 0;
};

[[nodiscard]] com::result create_factory(factory** value) noexcept;

[[nodiscard]] com::result create_factory1(factory1** value) noexcept;

[[nodiscard]] com::result create_scene_device_context(
    device* owner,
    const scene_render_target_properties* properties,
    const pixel_format* format,
    device_context** value) noexcept;

[[nodiscard]] com::result create_stroke_style1(
    factory* owner,
    const stroke_style_properties* properties,
    stroke_transform_type transform_type,
    const float* dashes,
    std::uint32_t dash_count,
    stroke_style1** value) noexcept;

} // namespace progpu::native::direct2d::compat
