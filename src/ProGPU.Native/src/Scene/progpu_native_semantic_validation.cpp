#include "progpu_native_semantic_validation.hpp"
#include "progpu_native_glyph_coverage_transfer.hpp"

#include "progpu_native_geometry.hpp"
#include "progpu_native_path_boolean_validation.hpp"

#include <bit>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <limits>

namespace progpu::native::semantic {

bool resolve_semantic_image_sampler_options(
    std::uint32_t sampling,
    std::uint32_t max_anisotropy,
    semantic_image_sampler_options& options) noexcept {
    options = {};
    const std::uint32_t canonical_anisotropy = max_anisotropy == 0U
        ? 1U
        : max_anisotropy;
    if (canonical_anisotropy > 16U ||
        (sampling != PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR_MIPMAP &&
            canonical_anisotropy != 1U)) {
        return false;
    }
    options.max_anisotropy = static_cast<std::uint16_t>(
        canonical_anisotropy);
    switch (sampling) {
        case PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST:
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR:
        case PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC:
        case PROGPU_NATIVE_IMAGE_SAMPLING_FANT:
            options.mag_linear = true;
            options.min_linear = true;
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR_MIPMAP:
            options.mag_linear = true;
            options.min_linear = true;
            options.mip_linear = true;
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_MAG_LINEAR_MIN_LINEAR_MIP_NEAREST:
            options.mag_linear = true;
            options.min_linear = true;
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_MAG_LINEAR_MIN_NEAREST_MIP_LINEAR:
            options.mag_linear = true;
            options.mip_linear = true;
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_MAG_LINEAR_MIN_NEAREST_MIP_NEAREST:
            options.mag_linear = true;
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_MAG_NEAREST_MIN_LINEAR_MIP_LINEAR:
            options.min_linear = true;
            options.mip_linear = true;
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_MAG_NEAREST_MIN_LINEAR_MIP_NEAREST:
            options.min_linear = true;
            return true;
        case PROGPU_NATIVE_IMAGE_SAMPLING_MAG_NEAREST_MIN_NEAREST_MIP_LINEAR:
            options.mip_linear = true;
            return true;
        default:
            return false;
    }
}

namespace {

constexpr float antialias_padding_pixels = 1.5F;
constexpr std::uint32_t maximum_atlas_size = 4096U;
constexpr std::uint32_t path_padding = 4U;
constexpr std::uint32_t copy_row_alignment = 256U;

constexpr bool binary_flag(float value) noexcept {
    return value == 0.0F || value == 1.0F;
}

std::uint32_t align_up(
    std::uint32_t value,
    std::uint32_t alignment) noexcept {
    return (value + alignment - 1U) / alignment * alignment;
}

} // namespace

bool is_valid_semantic_analytic(
    const progpu_native_analytic_primitive& primitive) noexcept {
    float minimum_scale = 0.0F;
    if (!try_get_minimum_scale(primitive.transform, minimum_scale)) {
        return false;
    }
    return is_valid_analytic_primitive(
        primitive,
        antialias_padding_pixels / minimum_scale);
}

bool is_valid_semantic_segment(
    const progpu_native_path_segment& segment,
    bool allow_arc) noexcept {
    const bool is_arc = segment.kind == PROGPU_NATIVE_PATH_SEGMENT_ARC;
    const bool is_rational_quadratic = segment.kind ==
        PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_QUADRATIC;
    const bool is_rational_cubic = segment.kind ==
        PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_CUBIC;
    const std::uint32_t maximum_kind = static_cast<std::uint32_t>(allow_arc
        ? PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_CUBIC
        : PROGPU_NATIVE_PATH_SEGMENT_CUBIC);
    const float rational_weight1 = std::bit_cast<float>(segment.pad0);
    const float rational_weight2 = std::bit_cast<float>(segment.pad1);
    const double rational_scale = std::fmax(1.0, std::fmax(
        std::fmax(std::abs(segment.p0.x), std::abs(segment.p0.y)),
        std::fmax(
            std::fmax(std::abs(segment.p1.x), std::abs(segment.p1.y)),
            std::fmax(
                std::fmax(std::abs(segment.p2.x), std::abs(segment.p2.y)),
                std::fmax(std::abs(segment.p3.x), std::abs(segment.p3.y))))));
    const double quadratic_weight_limit =
        std::numeric_limits<float>::max() / (4.0 * rational_scale);
    const double cubic_weight_limit =
        std::numeric_limits<float>::max() / (8.0 * rational_scale);
    return segment.kind <= maximum_kind &&
        is_finite(segment.p0) &&
        is_finite(segment.p1) &&
        is_finite(segment.p2) &&
        is_finite(segment.p3) &&
        ((!is_arc && !is_rational_quadratic && !is_rational_cubic &&
             segment.pad0 == 0U &&
             segment.pad1 == 0U && segment.pad2 == 0U) ||
         (allow_arc && is_arc && segment.p3.x > 0.0F &&
             segment.p3.y > 0.0F &&
             std::isfinite(std::bit_cast<float>(segment.pad0)) &&
             std::isfinite(std::bit_cast<float>(segment.pad1)) &&
             std::isfinite(std::bit_cast<float>(segment.pad2))) ||
         (allow_arc && is_rational_quadratic && segment.p3.x == 0.0F &&
             segment.p3.y == 0.0F && std::isfinite(rational_weight1) &&
             rational_weight1 > 0.0F &&
             rational_weight1 <= quadratic_weight_limit &&
             segment.pad1 == 0U && segment.pad2 == 0U) ||
         (allow_arc && is_rational_cubic &&
             std::isfinite(rational_weight1) &&
             std::isfinite(rational_weight2) &&
             rational_weight1 > 0.0F && rational_weight2 > 0.0F &&
             rational_weight1 <= cubic_weight_limit &&
             rational_weight2 <= cubic_weight_limit && segment.pad2 == 0U));
}

bool is_valid_semantic_path(
    const progpu_native_scene_path_fill& path,
    std::uint64_t segment_count,
    const progpu_native_scene_path_boolean_node* boolean_nodes,
    std::uint64_t boolean_node_count,
    std::uint64_t* coverage_bytes) noexcept {
    if (path.segment_count == 0U ||
        path.segment_offset > segment_count ||
        path.segment_count > segment_count - path.segment_offset ||
        !std::isfinite(path.min_x) || !std::isfinite(path.min_y) ||
        !std::isfinite(path.max_x) || !std::isfinite(path.max_y) ||
        path.max_x <= path.min_x || path.max_y <= path.min_y ||
        !is_finite(path.color) || !is_finite(path.transform) ||
        path.fill_rule > PROGPU_NATIVE_FILL_RULE_EVEN_ODD ||
        !valid_glyph_path_sampling(path.sample_grid)) {
        return false;
    }
    if (!path_boolean::validate(
            path,
            boolean_nodes,
            static_cast<std::size_t>(boolean_node_count))) {
        return false;
    }
    float maximum_scale = 0.0F;
    float minimum_scale = 0.0F;
    if (!try_get_stroke_scales(
            path.transform,
            maximum_scale,
            minimum_scale)) {
        return false;
    }
    (void)minimum_scale;
    const double raster_width =
        std::ceil(path.max_x * maximum_scale) + path_padding -
        (std::floor(path.min_x * maximum_scale) - path_padding);
    const double raster_height =
        std::ceil(path.max_y * maximum_scale) + path_padding -
        (std::floor(path.min_y * maximum_scale) - path_padding);
    const bool valid =
        std::isfinite(raster_width) && std::isfinite(raster_height) &&
        raster_width > 0.0 && raster_height > 0.0 &&
        raster_width <= maximum_atlas_size - 4U &&
        raster_height <= maximum_atlas_size - 4U;
    if (valid && coverage_bytes != nullptr) {
        const auto width = static_cast<std::uint32_t>(raster_width);
        const auto height = static_cast<std::uint32_t>(raster_height);
        *coverage_bytes = static_cast<std::uint64_t>(
            align_up(width, copy_row_alignment)) * height;
    }
    return valid;
}

bool is_valid_semantic_path(
    const progpu_native_scene_path_fill& path,
    std::uint64_t segment_count,
    std::uint64_t* coverage_bytes) noexcept {
    return is_valid_semantic_path(
        path,
        segment_count,
        nullptr,
        0U,
        coverage_bytes);
}

bool is_valid_semantic_glyph_outline(
    const progpu_native_scene_glyph_outline& outline,
    std::uint64_t segment_count,
    std::uint64_t* coverage_bytes) noexcept {
    return outline.segment_count != 0U &&
        outline.segment_offset <= segment_count &&
        outline.segment_count <= segment_count - outline.segment_offset &&
        is_valid_semantic_glyph_raster(outline, coverage_bytes);
}

bool is_valid_semantic_glyph_raster(
    const progpu_native_scene_glyph_outline& outline,
    std::uint64_t* coverage_bytes) noexcept {
    if (!std::isfinite(outline.min_x) || !std::isfinite(outline.min_y) ||
        !std::isfinite(outline.max_x) || !std::isfinite(outline.max_y) ||
        outline.max_x <= outline.min_x || outline.max_y <= outline.min_y ||
        !std::isfinite(outline.raster_scale) ||
        outline.raster_scale <= 0.0F ||
        !std::isfinite(outline.subpixel_x) || outline.subpixel_x < 0.0F ||
        outline.subpixel_x > 0.75F ||
        std::abs(outline.subpixel_x * 4.0F -
            std::round(outline.subpixel_x * 4.0F)) > 0.0001F) {
        return false;
    }
    const float scaled_min_x = outline.min_x * outline.raster_scale;
    const float scaled_min_y = -outline.max_y * outline.raster_scale;
    const float scaled_max_x = outline.max_x * outline.raster_scale;
    const float scaled_max_y = -outline.min_y * outline.raster_scale;
    const double width = std::ceil(scaled_max_x) + path_padding -
        (std::floor(scaled_min_x) - path_padding);
    const double height = std::ceil(scaled_max_y) + path_padding -
        (std::floor(scaled_min_y) - path_padding);
    const bool valid = std::isfinite(width) && std::isfinite(height) &&
        width > 0.0 && height > 0.0 &&
        width <= maximum_atlas_size - 4U &&
        height <= maximum_atlas_size - 4U;
    if (valid && coverage_bytes != nullptr) {
        const auto pixel_width = static_cast<std::uint32_t>(width);
        const auto pixel_height = static_cast<std::uint32_t>(height);
        *coverage_bytes = static_cast<std::uint64_t>(
            align_up(pixel_width, copy_row_alignment)) * pixel_height;
    }
    return valid;
}

bool is_valid_semantic_positioned_glyph(
    const progpu_native_positioned_glyph& glyph,
    std::uint64_t outline_count) noexcept {
    return glyph.outline_index < outline_count && glyph.reserved == 0U &&
        glyph.reserved2 == 0.0F &&
        is_finite(glyph.position) &&
        is_finite(glyph.basis_x) &&
        is_finite(glyph.basis_y) &&
        is_finite(glyph.color) &&
        std::isfinite(glyph.atlas_to_logical_scale) &&
        glyph.atlas_to_logical_scale > 0.0F &&
        std::isfinite(glyph.bold_offset) &&
        std::isfinite(glyph.italic_skew);
}

bool is_valid_semantic_color_glyph_bitmap(
    const progpu_native_scene_color_glyph_bitmap& bitmap,
    std::size_t pixel_bytes) noexcept {
    if (bitmap.width == 0U || bitmap.height == 0U ||
        bitmap.width > 16384U || bitmap.height > 16384U ||
        bitmap.width > std::numeric_limits<std::uint32_t>::max() / 4U ||
        bitmap.row_bytes < bitmap.width * 4U || bitmap.reserved0 != 0U ||
        bitmap.reserved1 != 0U || bitmap.reserved2 != 0U ||
        !std::isfinite(bitmap.bear_x) || !std::isfinite(bitmap.bear_y) ||
        !std::isfinite(bitmap.render_width) ||
        !std::isfinite(bitmap.render_height) || bitmap.render_width < 0.0F ||
        bitmap.render_height < 0.0F) {
        return false;
    }
    const std::uint64_t required =
        static_cast<std::uint64_t>(bitmap.row_bytes) *
            (bitmap.height - 1U) +
        static_cast<std::uint64_t>(bitmap.width) * 4U;
    return bitmap.pixel_offset <= pixel_bytes &&
        required <= static_cast<std::uint64_t>(pixel_bytes) -
            bitmap.pixel_offset;
}

bool is_valid_semantic_text_style(
    const progpu_native_scene_text_style& style) noexcept {
    return is_finite(style.color) &&
        style.text_rendering_mode <= PROGPU_NATIVE_SCENE_TEXT_CLEARTYPE &&
        style.coverage_transfer <= 78U &&
        (style.coverage_transfer == 0U || style.text_rendering_mode == PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE) &&
        style.reserved1 == 0U &&
        style.reserved2 == 0U;
}

bool is_valid_semantic_picture_image(const progpu_native_scene_picture_image& picture) noexcept {
    return is_valid_semantic_picture_image(picture, nullptr);
}

bool is_valid_semantic_picture_image(const progpu_native_scene_picture_image& picture,
    const progpu_native_scene_presentation* presentation) noexcept {
    const bool has_presentation = (picture.flags & PROGPU_NATIVE_SCENE_PICTURE_IMAGE_PRESENTATION) != 0U;
    if ((picture.flags & ~PROGPU_NATIVE_SCENE_PICTURE_IMAGE_PRESENTATION) != 0U ||
        has_presentation != (presentation != nullptr)) return false;
    if (presentation != nullptr &&
        (presentation->struct_size != sizeof(*presentation) ||
            presentation->viewport_x != 0U || presentation->viewport_y != 0U ||
            presentation->viewport_width != picture.width || presentation->viewport_height != picture.height ||
            presentation->reserved != 0U ||
            !std::isfinite(presentation->dpi_scale_x) || presentation->dpi_scale_x <= 0.0F ||
            !std::isfinite(presentation->dpi_scale_y) || presentation->dpi_scale_y <= 0.0F ||
            !std::isfinite(static_cast<float>(picture.width) / presentation->dpi_scale_x) ||
            !std::isfinite(static_cast<float>(picture.height) / presentation->dpi_scale_y))) return false;
    return picture.struct_size == sizeof(picture) &&
        picture.width != 0U && picture.height != 0U &&
        picture.width <= 16384U && picture.height <= 16384U &&
        std::isfinite(picture.dpi_scale) && picture.dpi_scale > 0.0F &&
        is_finite(picture.clear_color) &&
        picture.clear_color.r >= 0.0F && picture.clear_color.r <= 1.0F &&
        picture.clear_color.g >= 0.0F && picture.clear_color.g <= 1.0F &&
        picture.clear_color.b >= 0.0F && picture.clear_color.b <= 1.0F &&
        picture.clear_color.a >= 0.0F && picture.clear_color.a <= 1.0F &&
        picture.reserved[0] == 0U && picture.reserved[1] == 0U && picture.reserved[2] == 0U &&
        static_cast<std::uint64_t>(picture.width) * picture.height * 4U <= PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES;
}

bool read_semantic_picture_image(const std::byte* payload, std::size_t payload_size,
    progpu_native_scene_picture_image& picture,
    progpu_native_scene_presentation& presentation) noexcept {
    if (payload == nullptr || payload_size < sizeof(picture)) return false;
    progpu_native_scene_picture_image candidate{};
    std::memcpy(&candidate, payload, sizeof(candidate));
    const bool has_presentation = (candidate.flags & PROGPU_NATIVE_SCENE_PICTURE_IMAGE_PRESENTATION) != 0U;
    if (payload_size != sizeof(candidate) + (has_presentation ? sizeof(presentation) : 0U)) return false;
    progpu_native_scene_presentation axes{sizeof(axes), 0U, 0U,
        candidate.width, candidate.height, candidate.dpi_scale, candidate.dpi_scale, 0U};
    if (has_presentation) std::memcpy(&axes, payload + sizeof(candidate), sizeof(axes));
    if (!is_valid_semantic_picture_image(candidate, has_presentation ? &axes : nullptr)) return false;
    picture = candidate;
    presentation = axes;
    return true;
}

bool is_valid_semantic_image(
    const progpu_native_scene_image_draw& image,
    std::uint64_t pixel_bytes, std::uint32_t bytes_per_pixel) noexcept {
    if (bytes_per_pixel != 1U && bytes_per_pixel != 4U) return false;
    const auto valid_rect = [](const progpu_native_image_rect& rect) noexcept {
        return std::isfinite(rect.x) && std::isfinite(rect.y) &&
            std::isfinite(rect.width) && std::isfinite(rect.height) &&
            rect.width > 0.0F && rect.height > 0.0F;
    };
    const std::uint64_t minimum_row_bytes =
        static_cast<std::uint64_t>(image.image_width) * bytes_per_pixel;
    const std::uint64_t required_pixels = image.image_height == 0U
        ? 0U
        : static_cast<std::uint64_t>(image.row_bytes) *
                (image.image_height - 1U) + minimum_row_bytes;
    const std::uint32_t known_flags =
        PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX |
        PROGPU_NATIVE_SCENE_IMAGE_EFFECT |
        PROGPU_NATIVE_SCENE_IMAGE_SNAP_TO_PIXELS |
        PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED |
        PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH |
        PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_MASK |
        PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_MASK |
        PROGPU_NATIVE_SCENE_IMAGE_EXTENDED_SOURCE_RECT |
        PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE;
    const std::uint32_t address_u =
        (image.flags & PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_MASK) >>
        PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_SHIFT;
    const std::uint32_t address_v =
        (image.flags & PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_MASK) >>
        PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_SHIFT;
    const bool extended_source =
        (image.flags & PROGPU_NATIVE_SCENE_IMAGE_EXTENDED_SOURCE_RECT) != 0U;
    const bool bounded_source = image.source_rect.x >= 0.0F &&
        image.source_rect.y >= 0.0F &&
        image.source_rect.x + image.source_rect.width <=
            static_cast<float>(image.image_width) &&
        image.source_rect.y + image.source_rect.height <=
            static_cast<float>(image.image_height);
    semantic_image_sampler_options sampler{};
    return image.struct_size >= sizeof(image) &&
        (image.flags & ~known_flags) == 0U &&
        (image.flags & known_flags) != known_flags &&
        address_u <= PROGPU_NATIVE_IMAGE_ADDRESS_MIRROR_REPEAT &&
        address_v <= PROGPU_NATIVE_IMAGE_ADDRESS_MIRROR_REPEAT &&
        ((address_u == 0U && address_v == 0U) || extended_source) &&
        (!extended_source ||
            (image.flags & PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH) == 0U) &&
        !((image.flags & PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE) != 0U &&
            (image.flags & PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH) != 0U) &&
        image.image_width != 0U &&
        image.image_height != 0U && image.image_width <= 16384U &&
        image.image_height <= 16384U &&
        image.row_bytes >= minimum_row_bytes &&
        required_pixels <= pixel_bytes &&
        resolve_semantic_image_sampler_options(
            image.sampling, image.max_anisotropy, sampler) &&
        !((image.flags & PROGPU_NATIVE_SCENE_IMAGE_EFFECT) != 0U &&
            image.sampling == PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC) &&
        valid_rect(image.source_rect) && valid_rect(image.destination_rect) &&
        (extended_source || bounded_source) &&
        is_finite(image.transform) &&
        std::isfinite(image.opacity) && image.opacity >= 0.0F &&
        image.opacity <= 1.0F;
}

bool is_valid_semantic_image_sampling_options(
    const progpu_native_scene_image_sampling_options& options) noexcept {
    return options.struct_size == sizeof(options) && options.flags == 0U &&
        std::isfinite(options.cubic_b) && std::isfinite(options.cubic_c) &&
        std::abs(options.cubic_b) <= 16.0F &&
        std::abs(options.cubic_c) <= 16.0F;
}

bool is_valid_semantic_image_color_matrix(
    const progpu_native_scene_image_color_matrix& matrix) noexcept {
    const auto valid_component = [](float value) noexcept {
        return std::isfinite(value) && std::abs(value) <= 1024.0F;
    };
    const auto valid_row = [&valid_component](const float (&row)[4]) noexcept {
        for (float value : row) {
            if (!valid_component(value)) {
                return false;
            }
        }
        return true;
    };
    return matrix.struct_size == sizeof(matrix) &&
        (matrix.flags &
            ~PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX_LUMINANCE_TO_ALPHA) ==
            0U &&
        matrix.reserved[0] == 0U && matrix.reserved[1] == 0U &&
        valid_row(matrix.red) && valid_row(matrix.green) &&
        valid_row(matrix.blue) && valid_row(matrix.alpha) &&
        valid_row(matrix.offset);
}

bool is_valid_semantic_image_effect(
    const progpu_native_scene_image_effect& effect) noexcept {
    const auto finite_row = [](const float (&row)[4]) noexcept {
        return std::isfinite(row[0]) && std::isfinite(row[1]) &&
            std::isfinite(row[2]) && std::isfinite(row[3]);
    };
    constexpr std::uint32_t known_flags =
        PROGPU_NATIVE_SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR;
    return effect.struct_size == sizeof(effect) &&
        (effect.flags & ~known_flags) == 0U &&
        ((effect.flags &
                PROGPU_NATIVE_SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR) == 0U ||
            effect.flags0[0] == 1.0F) &&
        effect.reserved0 == 0U && effect.reserved1 == 0U &&
        finite_row(effect.color_matrix_red) &&
        finite_row(effect.color_matrix_green) &&
        finite_row(effect.color_matrix_blue) &&
        finite_row(effect.color_matrix_alpha) &&
        finite_row(effect.color_matrix_offset) &&
        finite_row(effect.effects0) && finite_row(effect.effects1) &&
        finite_row(effect.texture0) && finite_row(effect.flags0) &&
        finite_row(effect.yuv_range) && finite_row(effect.yuv_red) &&
        finite_row(effect.yuv_green) && finite_row(effect.yuv_blue) &&
        finite_row(effect.spherical0) &&
        finite_row(effect.spherical_uv_rect) &&
        finite_row(effect.spherical_rotation0) &&
        finite_row(effect.spherical_rotation1) &&
        finite_row(effect.spherical_rotation2) &&
        effect.effects1[2] >= 0.0F && effect.effects1[2] <= 32.0F &&
        binary_flag(effect.effects1[3]) &&
        binary_flag(effect.flags0[0]) && binary_flag(effect.flags0[1]) &&
        (effect.flags0[2] == 0.0F || effect.flags0[2] == 1.0F) &&
        (effect.flags0[3] == 0.0F || effect.flags0[3] == 1.0F) &&
        effect.texture0[0] > 0.0F && effect.texture0[1] > 0.0F &&
        effect.texture0[2] == 0.0F && effect.texture0[3] == 0.0F &&
        (effect.spherical0[0] == 0.0F || effect.spherical0[0] == 1.0F);
}

bool is_valid_semantic_tile_composite(
    const progpu_native_scene_tile_composite& tile) noexcept {
    const progpu_native_affine_2d transform{tile.m11, tile.m12, tile.m21,
        tile.m22, tile.m31, tile.m32};
    return tile.struct_size == sizeof(tile) && tile.reserved == 0U &&
        tile.reserved0 == 0U && tile.reserved1 == 0U &&
        tile.address_u <= PROGPU_NATIVE_IMAGE_ADDRESS_MIRROR_REPEAT &&
        tile.address_v <= PROGPU_NATIVE_IMAGE_ADDRESS_MIRROR_REPEAT &&
        is_finite(transform) && std::isfinite(tile.output_x) &&
        std::isfinite(tile.output_y) && std::isfinite(tile.output_width) &&
        std::isfinite(tile.output_height) && tile.output_width > 0.0F &&
        tile.output_height > 0.0F && std::isfinite(tile.output_x + tile.output_width) &&
        std::isfinite(tile.output_y + tile.output_height);
}

bool is_valid_semantic_perspective_composite(
    const progpu_native_scene_perspective_composite& perspective) noexcept {
    return perspective.struct_size == sizeof(perspective) &&
        perspective.flags == 0U &&
        perspective.reserved == 0U &&
        perspective.reserved0 == 0U &&
        (perspective.sampling == PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST ||
            perspective.sampling == PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR ||
            perspective.sampling == PROGPU_NATIVE_IMAGE_SAMPLING_FANT) &&
        std::isfinite(perspective.m11) && std::isfinite(perspective.m12) &&
        std::isfinite(perspective.m13) && std::isfinite(perspective.m21) &&
        std::isfinite(perspective.m22) && std::isfinite(perspective.m23) &&
        std::isfinite(perspective.m31) && std::isfinite(perspective.m32) &&
        std::isfinite(perspective.m33);
}

bool is_valid_semantic_layer(
    const progpu_native_scene_layer& layer) noexcept {
    constexpr std::uint32_t known_flags =
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_BACKDROP |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT |
        PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_SHARED |
        PROGPU_NATIVE_SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND |
        PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA |
        PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY |
        PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE;
    const bool source_layer_policy =
        (layer.flags & (PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND |
            PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA |
            PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY)) != 0U;
    const bool aliased_composite =
        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS) != 0U;
    const bool local_cache =
        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE) != 0U;
    const bool perspective =
        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE) != 0U;
    const bool explicit_composite_state =
        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE) != 0U;
    const bool has_composite_state = local_cache || explicit_composite_state;
    const bool materialized =
        (layer.flags & (PROGPU_NATIVE_SCENE_LAYER_BACKDROP |
                PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
                PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
                PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND |
                PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA |
                PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE)) != 0U ||
        layer.opacity != 1.0F ||
        layer.blend_mode != PROGPU_NATIVE_BLEND_SRC_OVER ||
        layer.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
        layer.effect_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX;
    const bool bounds_are_canonical =
        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_BOUNDS) != 0U ||
        (layer.bounds.x == 0.0F && layer.bounds.y == 0.0F &&
            layer.bounds.width == 0.0F && layer.bounds.height == 0.0F);
    return layer.struct_size == sizeof(layer) &&
        (layer.flags & ~known_flags) == 0U &&
        std::isfinite(layer.bounds.x) &&
        std::isfinite(layer.bounds.y) &&
        std::isfinite(layer.bounds.width) &&
        std::isfinite(layer.bounds.height) &&
        layer.bounds.width >= 0.0F && layer.bounds.height >= 0.0F &&
        bounds_are_canonical && std::isfinite(layer.opacity) &&
        layer.opacity >= 0.0F && layer.opacity <= 1.0F &&
        layer.blend_mode <= PROGPU_NATIVE_BLEND_MODULATE &&
        (!aliased_composite ||
            (layer.flags == (PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
                    PROGPU_NATIVE_SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS) &&
                layer.blend_mode == PROGPU_NATIVE_BLEND_SRC && layer.opacity == 1.0F &&
                layer.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                layer.effect_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                layer.content_revision == 0U && layer.composite_revision == 0U)) &&
        (!source_layer_policy ||
            ((layer.flags & ~(PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
                    PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
                    PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND |
                    PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA |
                    PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY)) == 0U &&
                layer.blend_mode == PROGPU_NATIVE_BLEND_SRC_OVER &&
                layer.effect_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                layer.content_revision == 0U && layer.composite_revision == 0U)) &&
        (!perspective ||
            ((layer.flags & ~(PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
                    PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
                    PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE |
                    PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE)) == 0U &&
                (layer.flags & PROGPU_NATIVE_SCENE_LAYER_BOUNDS) != 0U &&
                layer.bounds.x == 0.0F && layer.bounds.y == 0.0F &&
                layer.bounds.width > 0.0F && layer.bounds.height > 0.0F &&
                layer.blend_mode == PROGPU_NATIVE_BLEND_SRC_OVER &&
                layer.effect_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                layer.content_revision == 0U && layer.composite_revision == 0U)) &&
        (!explicit_composite_state || (!local_cache && materialized)) &&
        ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_SHARED) == 0U || local_cache) &&
        ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT) == 0U ||
            ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_BACKDROP) == 0U &&
                layer.content_revision != 0U &&
                layer.composite_revision != 0U)) &&
        (!local_cache ||
            ((layer.flags & (PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
                    PROGPU_NATIVE_SCENE_LAYER_BOUNDS)) ==
                (PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
                    PROGPU_NATIVE_SCENE_LAYER_BOUNDS) &&
                layer.bounds.x == 0.0F && layer.bounds.y == 0.0F &&
                layer.bounds.width > 0.0F && layer.bounds.height > 0.0F &&
                layer.blend_mode == PROGPU_NATIVE_BLEND_SRC_OVER &&
                layer.effect_resource_index ==
                    PROGPU_NATIVE_SCENE_NO_INDEX)) &&
        (((layer.flags & (PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST |
                PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT)) == 0U) ||
            local_cache) &&
        ((layer.flags & (PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST |
                PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT)) !=
            (PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST |
                PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT)) &&
        (has_composite_state || layer.reserved0 == 0U) &&
        (((layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE) != 0U)
            ? local_cache &&
                layer.reserved1 != PROGPU_NATIVE_SCENE_NO_INDEX
            : (perspective
                ? layer.reserved1 != PROGPU_NATIVE_SCENE_NO_INDEX
                : layer.reserved1 == 0U));
}

bool is_valid_semantic_effect(
    const progpu_native_group_effect& effect) noexcept {
    if (effect.struct_size != sizeof(effect) ||
        (effect.kind != PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR &&
            effect.kind != PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW &&
            effect.kind != PROGPU_NATIVE_GROUP_EFFECT_BOX_BLUR) ||
        effect.flags != 0U || effect.revision == 0U ||
        effect.reserved != 0U || effect.reserved2 != 0U ||
        !std::isfinite(effect.sigma_x) ||
        !std::isfinite(effect.sigma_y) || effect.sigma_x < 0.0F ||
        effect.sigma_y < 0.0F || !std::isfinite(effect.offset_x) ||
        !std::isfinite(effect.offset_y) ||
        !std::isfinite(effect.color_r) ||
        !std::isfinite(effect.color_g) ||
        !std::isfinite(effect.color_b) ||
        !std::isfinite(effect.color_a)) {
        return false;
    }
    if (effect.kind == PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR ||
        effect.kind == PROGPU_NATIVE_GROUP_EFFECT_BOX_BLUR) {
        return effect.sigma_x > 0.01F && effect.sigma_y > 0.01F &&
            effect.offset_x == 0.0F && effect.offset_y == 0.0F &&
            effect.color_r == 0.0F && effect.color_g == 0.0F &&
            effect.color_b == 0.0F && effect.color_a == 0.0F;
    }
    return effect.color_r >= 0.0F && effect.color_r <= 1.0F &&
        effect.color_g >= 0.0F && effect.color_g <= 1.0F &&
        effect.color_b >= 0.0F && effect.color_b <= 1.0F &&
        effect.color_a >= 0.0F && effect.color_a <= 1.0F;
}

namespace {

bool finite_matrix(const progpu_native_matrix_4x4& matrix) noexcept {
    const float* values = &matrix.m11;
    for (std::size_t index = 0U; index < 16U; ++index) {
        if (!std::isfinite(values[index])) {
            return false;
        }
    }
    return true;
}

bool finite_point_3d(const progpu_native_point_3d& point) noexcept {
    return std::isfinite(point.x) && std::isfinite(point.y) &&
        std::isfinite(point.z) && point.reserved == 0.0F;
}

bool finite_float_4(const progpu_native_float_4& value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) &&
        std::isfinite(value.z) && std::isfinite(value.w);
}

} // namespace

bool is_valid_semantic_camera_3d(
    const progpu_native_scene_camera_3d& camera) noexcept {
    return camera.struct_size == sizeof(camera) && camera.flags == 0U &&
        camera.reserved0 == 0U && camera.reserved1 == 0U &&
        finite_matrix(camera.projection) && finite_matrix(camera.view) &&
        finite_point_3d(camera.camera_position);
}

bool is_valid_semantic_line_3d(
    const progpu_native_scene_line_3d& line) noexcept {
    return line.struct_size == sizeof(line) && line.flags == 0U &&
        line.reserved0 == 0U && line.reserved1 == 0U &&
        line.reserved2 == 0U && line.reserved3 == 0U &&
        finite_point_3d(line.start) && finite_point_3d(line.end) &&
        is_finite(line.color) && std::isfinite(line.thickness) &&
        line.thickness > 0.0F && line.thickness <= 16384.0F &&
        std::isfinite(line.opacity) && line.opacity >= 0.0F &&
        line.opacity <= 1.0F && finite_matrix(line.transform);
}

bool is_valid_semantic_mesh_3d_vertex(
    const progpu_native_scene_mesh_3d_vertex& vertex) noexcept {
    return finite_point_3d(vertex.position) &&
        finite_point_3d(vertex.normal) &&
        is_finite(vertex.texture_coordinate) &&
        vertex.reserved0 == 0U && vertex.reserved1 == 0U;
}

bool is_valid_semantic_mesh_3d_edge_pair(
    const progpu_native_scene_mesh_3d_vertex& first,
    const progpu_native_scene_mesh_3d_vertex& second) noexcept {
    return is_valid_semantic_mesh_3d_vertex(first) &&
        is_valid_semantic_mesh_3d_vertex(second) &&
        first.texture_coordinate.x >=
            static_cast<float>(PROGPU_NATIVE_MESH_3D_EDGE_MANIFOLD) &&
        first.texture_coordinate.x <=
            static_cast<float>(PROGPU_NATIVE_MESH_3D_EDGE_NON_MANIFOLD) &&
        std::floor(first.texture_coordinate.x) ==
            first.texture_coordinate.x &&
        first.texture_coordinate.y == 0.0F &&
        second.texture_coordinate.x == 0.0F &&
        second.texture_coordinate.y == 0.0F;
}

bool is_valid_semantic_light_3d(
    const progpu_native_scene_light_3d& light) noexcept {
    const auto is_zero = [](const progpu_native_float_4& value) noexcept {
        return value.x == 0.0F && value.y == 0.0F &&
            value.z == 0.0F && value.w == 0.0F;
    };
    const auto has_direction = [](const progpu_native_float_4& value) noexcept {
        return value.x * value.x + value.y * value.y + value.z * value.z >
            0.000001F;
    };
    if (light.struct_size != sizeof(light) || light.flags != 0U ||
        light.reserved0 != 0U || !is_finite(light.color) ||
        !finite_float_4(light.position_range) ||
        !finite_float_4(light.direction_inner_cos) ||
        !finite_float_4(light.attenuation_outer_cos)) {
        return false;
    }
    switch (light.kind) {
    case PROGPU_NATIVE_LIGHT_3D_AMBIENT:
        return is_zero(light.position_range) &&
            is_zero(light.direction_inner_cos) &&
            is_zero(light.attenuation_outer_cos);
    case PROGPU_NATIVE_LIGHT_3D_DIRECTIONAL:
        return is_zero(light.position_range) &&
            has_direction(light.direction_inner_cos) &&
            light.direction_inner_cos.w == 0.0F &&
            is_zero(light.attenuation_outer_cos);
    case PROGPU_NATIVE_LIGHT_3D_POINT:
        return light.position_range.w > 0.0F &&
            is_zero(light.direction_inner_cos) &&
            light.attenuation_outer_cos.w == 0.0F &&
            light.attenuation_outer_cos.x >= 0.0F &&
            light.attenuation_outer_cos.y >= 0.0F &&
            light.attenuation_outer_cos.z >= 0.0F &&
            (light.attenuation_outer_cos.x > 0.0F ||
                light.attenuation_outer_cos.y > 0.0F ||
                light.attenuation_outer_cos.z > 0.0F);
    case PROGPU_NATIVE_LIGHT_3D_SPOT:
        return light.position_range.w > 0.0F &&
            has_direction(light.direction_inner_cos) &&
            light.direction_inner_cos.w >= -1.0F &&
            light.direction_inner_cos.w <= 1.0F &&
            light.attenuation_outer_cos.w >= -1.0F &&
            light.attenuation_outer_cos.w <= 1.0F &&
            light.direction_inner_cos.w >=
                light.attenuation_outer_cos.w &&
            light.attenuation_outer_cos.x >= 0.0F &&
            light.attenuation_outer_cos.y >= 0.0F &&
            light.attenuation_outer_cos.z >= 0.0F &&
            (light.attenuation_outer_cos.x > 0.0F ||
                light.attenuation_outer_cos.y > 0.0F ||
                light.attenuation_outer_cos.z > 0.0F);
    default:
        return false;
    }
}

bool is_valid_semantic_mesh_3d(
    const progpu_native_scene_mesh_3d& mesh,
    std::size_t vertex_count,
    std::size_t index_count,
    std::size_t light_count) noexcept {
    const std::size_t mesh_light_offset = mesh.light_offset;
    constexpr std::uint32_t material_flags =
        PROGPU_NATIVE_MESH_3D_MATERIAL_IMAGE |
        PROGPU_NATIVE_MESH_3D_TILING_MASK |
        PROGPU_NATIVE_MESH_3D_FRONT_FACE |
        PROGPU_NATIVE_MESH_3D_BACK_FACE |
        PROGPU_NATIVE_MESH_3D_SPECULAR_MATERIAL;
    const bool is_edge_list =
        mesh.topology == PROGPU_NATIVE_MESH_3D_EDGE_LIST;
    const std::uint32_t known_flags = is_edge_list
        ? static_cast<std::uint32_t>(
            PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_MASK)
        : material_flags;
    const bool has_material_image =
        (mesh.flags & PROGPU_NATIVE_MESH_3D_MATERIAL_IMAGE) != 0U;
    const std::size_t mesh_vertex_offset = mesh.vertex_offset;
    const std::size_t mesh_index_offset = mesh.index_offset;
    constexpr std::uint32_t face_mask =
        PROGPU_NATIVE_MESH_3D_FRONT_FACE |
        PROGPU_NATIVE_MESH_3D_BACK_FACE;
    const auto face_flags = mesh.flags & face_mask;
    return mesh.struct_size == sizeof(mesh) &&
        (mesh.flags & ~known_flags) == 0U && face_flags != face_mask &&
        (has_material_image ||
            (mesh.flags & PROGPU_NATIVE_MESH_3D_TILING_MASK) == 0U) &&
        mesh.topology <= PROGPU_NATIVE_MESH_3D_EDGE_LIST &&
        mesh.render_mode <= PROGPU_NATIVE_MESH_3D_SOLID_WIREFRAME &&
        (is_edge_list
            ? mesh.vertex_count >= 2U &&
                (mesh.vertex_count & 1U) == 0U &&
                mesh.index_count == 0U &&
                (mesh.flags &
                    PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_MASK) != 0U
            : mesh.vertex_count >= 3U && mesh.index_count >= 3U) &&
        mesh_vertex_offset <= vertex_count &&
        mesh.vertex_count <= vertex_count - mesh_vertex_offset &&
        mesh_index_offset <= index_count &&
        mesh.index_count <= index_count - mesh_index_offset &&
        mesh.light_count <= PROGPU_NATIVE_SCENE_MAX_3D_LIGHTS_PER_MESH &&
        mesh_light_offset <= light_count &&
        mesh.light_count <= light_count - mesh_light_offset &&
        (mesh.light_count != 0U || mesh.light_offset == 0U) &&
        finite_matrix(mesh.model_transform) &&
        finite_matrix(mesh.normal_transform) && is_finite(mesh.color) &&
        finite_float_4(mesh.light_direction) &&
        mesh.light_direction.w >= 0.0F &&
        finite_float_4(mesh.ambient_color) &&
        mesh.ambient_color.w >= 0.0F &&
        finite_float_4(mesh.specular_color) &&
        (is_edge_list || mesh.specular_color.w > 0.0F) &&
        finite_float_4(mesh.material_ambient) &&
        std::isfinite(mesh.opacity) && mesh.opacity >= 0.0F &&
        mesh.opacity <= 1.0F &&
        mesh.shading_mode <= PROGPU_NATIVE_MESH_3D_WPF_LIGHTING &&
        (has_material_image || mesh.material_image_resource_index == 0U) &&
        (!is_edge_list ||
            (!has_material_image && mesh.light_count == 0U &&
             mesh.light_direction.x > 0.0F &&
             mesh.light_direction.x <= 64.0F &&
             mesh.light_direction.y >= -1.0F &&
             mesh.light_direction.y <= 1.0F &&
             mesh.light_direction.z > 0.0F &&
             mesh.light_direction.w >= 0.0F &&
             mesh.specular_color.x >= 0.0F &&
             mesh.specular_color.x <= 64.0F &&
             mesh.specular_color.y >= 0.0F &&
             mesh.specular_color.y <= 16.0F &&
             mesh.specular_color.z == 0.0F &&
             mesh.specular_color.w == 0.0F));
}

} // namespace progpu::native::semantic
