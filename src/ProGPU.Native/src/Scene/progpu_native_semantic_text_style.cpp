#include "progpu_native_semantic_text_style.hpp"

#include "progpu_native_semantic_state.hpp"
#include "progpu_native_semantic_validation.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstring>
#include <new>
#include <unordered_map>

namespace progpu::native::semantic {
namespace {

template<typename T>
T read_record(const std::byte* bytes, std::size_t offset) noexcept {
    T value{};
    std::memcpy(&value, bytes + offset, sizeof(value));
    return value;
}

progpu_native_scene_resource read_resource(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    std::uint32_t index) noexcept {
    return read_record<progpu_native_scene_resource>(
        bytes,
        header.resource_offset +
            static_cast<std::size_t>(index) * header.resource_stride);
}

progpu_native_scene_command read_command(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    std::uint32_t index) noexcept {
    return read_record<progpu_native_scene_command>(
        bytes,
        header.command_offset +
            static_cast<std::size_t>(index) * header.command_stride);
}

struct text_style_key final {
    std::uint32_t resource_index = 0U;
    std::uint32_t style_index = 0U;
    std::uint32_t opacity_bits = 0U;

    bool operator==(const text_style_key&) const = default;
};

struct text_style_hash final {
    std::size_t operator()(const text_style_key& key) const noexcept {
        std::uint64_t value = key.resource_index;
        value = (value * 0x9e3779b185ebca87ULL) ^ key.style_index;
        value = (value * 0x9e3779b185ebca87ULL) ^ key.opacity_bits;
        return static_cast<std::size_t>(value ^ (value >> 32U));
    }
};

} // namespace

static_assert(sizeof(progpu_native_scene_text_style) == 32U);
static_assert(offsetof(progpu_native_scene_text_style, color) == 0U);
static_assert(offsetof(
    progpu_native_scene_text_style, text_rendering_mode) == 16U);
static_assert(sizeof(progpu_native_scene_glyph_draw) == 24U);
static_assert(sizeof(progpu_native_scene_painted_glyph_draw) == 32U);
static_assert(sizeof(progpu_native_scene_glyph_paint) == 96U);
static_assert(offsetof(progpu_native_scene_glyph_paint, source_offset_opacity) == 16U);
static_assert(offsetof(progpu_native_scene_glyph_paint, uv_bounds) == 32U);
static_assert(offsetof(progpu_native_scene_glyph_paint, texture_quad01) == 48U);
static_assert(offsetof(progpu_native_scene_glyph_paint, texture_quad23) == 64U);
static_assert(offsetof(progpu_native_scene_glyph_paint, sampling) == 80U);

bool is_valid_glyph_paint(const progpu_native_scene_glyph_paint& paint) noexcept {
    if (paint.kind > PROGPU_NATIVE_SCENE_GLYPH_PAINT_TEXTURE || paint.coverage_transfer > 13U ||
        paint.source_offset_opacity[3] != 0.0F) return false;
    const auto finite4 = [](const float (&values)[4]) noexcept {
        for (const float value : values) if (!std::isfinite(value)) return false;
        return true;
    };
    if (!finite4(paint.source_offset_opacity) || !finite4(paint.uv_bounds) ||
        !finite4(paint.texture_quad01) || !finite4(paint.texture_quad23) ||
        !finite4(paint.sampling)) return false;
    if (paint.kind == PROGPU_NATIVE_SCENE_GLYPH_PAINT_MATERIAL) {
        const auto zero4 = [](const float (&values)[4]) noexcept {
            for (const float value : values) if (value != 0.0F) return false;
            return true;
        };
        return paint.flags == 0U && paint.source_offset_opacity[2] == 0.0F &&
            zero4(paint.uv_bounds) && zero4(paint.texture_quad01) &&
            zero4(paint.texture_quad23) && zero4(paint.sampling);
    }
    constexpr std::uint32_t known = PROGPU_NATIVE_SCENE_GLYPH_PAINT_PREMULTIPLIED |
        PROGPU_NATIVE_SCENE_GLYPH_PAINT_BOUNDED | PROGPU_NATIVE_SCENE_GLYPH_PAINT_CUBIC |
        PROGPU_NATIVE_SCENE_GLYPH_PAINT_SAMPLING_MASK;
    const auto mode = (paint.flags & PROGPU_NATIVE_SCENE_GLYPH_PAINT_SAMPLING_MASK) >>
        PROGPU_NATIVE_SCENE_GLYPH_PAINT_SAMPLING_SHIFT;
    const auto address = [](float value) noexcept {
        return value == 0.0F || value == 1.0F || value == 2.0F;
    };
    const bool coefficients = mode == 2U
        ? std::abs(paint.sampling[0]) <= 16.0F && std::abs(paint.sampling[1]) <= 16.0F
        : paint.sampling[1] == 0.5F && (paint.sampling[0] == 0.0F ||
            (mode == 0U && paint.sampling[0] == -64.0F) ||
            (mode == 1U && paint.sampling[0] == -128.0F));
    return paint.brush_index == 0U && (paint.flags & ~known) == 0U && mode <= 9U &&
        ((paint.flags & PROGPU_NATIVE_SCENE_GLYPH_PAINT_CUBIC) != 0U) == (mode == 2U) &&
        paint.source_offset_opacity[2] >= 0.0F && paint.source_offset_opacity[2] <= 1.0F &&
        paint.uv_bounds[2] >= paint.uv_bounds[0] && paint.uv_bounds[3] >= paint.uv_bounds[1] &&
        coefficients &&
        address(paint.sampling[2]) && address(paint.sampling[3]);
}

bool validate_painted_glyph_draw(const std::byte* bytes,
    const progpu_native_scene_header& header,
    const progpu_native_scene_command& command,
    std::uint32_t& error_offset) noexcept {
    error_offset = command.payload_offset;
    if (bytes == nullptr || command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN ||
        (command.flags & PROGPU_NATIVE_SCENE_GLYPH_STYLED) != 0U ||
        command.payload_size < sizeof(progpu_native_scene_painted_glyph_draw) +
            sizeof(progpu_native_scene_glyph_paint)) return false;
    const auto draw = read_record<progpu_native_scene_painted_glyph_draw>(bytes, command.payload_offset);
    const auto paint = read_record<progpu_native_scene_glyph_paint>(bytes,
        command.payload_offset + sizeof(draw));
    const std::uint64_t expected = sizeof(draw) + sizeof(paint) +
        static_cast<std::uint64_t>(draw.glyph_count) * sizeof(progpu_native_positioned_glyph);
    if (draw.struct_size != sizeof(draw) || draw.glyph_count == 0U || draw.glyph_count > (1U << 24U) ||
        draw.rendering_mode > PROGPU_NATIVE_SCENE_TEXT_ALIASED ||
        draw.reserved0 != 0U || draw.reserved1 != 0U || draw.reserved2 != 0U ||
        expected != command.payload_size || draw.paint_resource_index >= header.resource_count ||
        !is_valid_glyph_paint(paint) ||
        (paint.coverage_transfer != 0U && draw.rendering_mode != PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE)) return false;
    const auto resource = read_resource(bytes, header, draw.paint_resource_index);
    if (paint.kind == PROGPU_NATIVE_SCENE_GLYPH_PAINT_MATERIAL)
        return resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE &&
            resource.payload_size % sizeof(progpu_native_scene_brush) == 0U &&
            draw.paint_index < resource.payload_size / sizeof(progpu_native_scene_brush) &&
            paint.brush_index == draw.paint_index;
    return draw.paint_index == 0U && resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_IMAGE &&
        (resource.flags & PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE) != 0U &&
        resource.payload_size == 0U && resource.auxiliary_size == 0U;
}

bool validate_text_style_table(
    const std::byte* bytes,
    const progpu_native_scene_resource& resource,
    std::uint32_t& error_offset) noexcept {
    error_offset = resource.payload_offset;
    if (bytes == nullptr || resource.payload_size == 0U ||
        resource.auxiliary_size != 0U ||
        resource.payload_size % sizeof(progpu_native_scene_text_style) != 0U) {
        return false;
    }
    const std::uint32_t count = resource.payload_size /
        sizeof(progpu_native_scene_text_style);
    if (count == 0U || count > PROGPU_NATIVE_SCENE_MAX_TEXT_STYLES) {
        return false;
    }
    for (std::uint32_t index = 0U; index < count; ++index) {
        const std::uint32_t offset = resource.payload_offset +
            index * sizeof(progpu_native_scene_text_style);
        if (!is_valid_semantic_text_style(
                read_record<progpu_native_scene_text_style>(
                bytes,
                offset))) {
            error_offset = offset;
            return false;
        }
    }
    return true;
}

bool validate_styled_glyph_draw(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    const progpu_native_scene_command& command,
    std::uint32_t& error_offset) noexcept {
    error_offset = command.payload_offset;
    if (bytes == nullptr ||
        (command.flags & PROGPU_NATIVE_SCENE_GLYPH_STYLED) == 0U ||
        command.payload_size < sizeof(progpu_native_scene_glyph_draw)) {
        return false;
    }
    const auto draw = read_record<progpu_native_scene_glyph_draw>(
        bytes,
        command.payload_offset);
    const bool compact =
        (command.flags & PROGPU_NATIVE_SCENE_GLYPH_COMPACT) != 0U;
    const std::uint64_t glyph_stride = compact
        ? sizeof(progpu_native_compact_glyph)
        : sizeof(progpu_native_positioned_glyph);
    const std::uint64_t expected_size = sizeof(draw) +
        static_cast<std::uint64_t>(draw.glyph_count) * glyph_stride;
    bool valid_reserved0 = draw.reserved0 == 0U;
    if (compact) {
        const float scale = std::bit_cast<float>(draw.reserved0);
        valid_reserved0 = std::isfinite(scale) && scale > 0.0F;
    }
    if (draw.struct_size != sizeof(draw) || draw.glyph_count == 0U ||
        draw.glyph_count > (1U << 24U) || !valid_reserved0 ||
        draw.reserved1 != 0U || expected_size != command.payload_size ||
        draw.style_resource_index >= header.resource_count) {
        return false;
    }
    const auto resource = read_resource(
        bytes,
        header,
        draw.style_resource_index);
    if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_TEXT_STYLE_TABLE ||
        resource.payload_size % sizeof(progpu_native_scene_text_style) != 0U ||
        draw.style_index >= resource.payload_size /
            sizeof(progpu_native_scene_text_style)) {
        return false;
    }
    return true;
}

bool try_get_glyph_payload(
    const std::byte* bytes,
    const progpu_native_scene_command& command,
    std::uint32_t& payload_offset,
    std::uint32_t& glyph_count) noexcept {
    payload_offset = command.payload_offset;
    glyph_count = 0U;
    if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN) {
        if (bytes == nullptr || command.payload_size < sizeof(progpu_native_scene_painted_glyph_draw) +
                sizeof(progpu_native_scene_glyph_paint)) return false;
        const auto draw = read_record<progpu_native_scene_painted_glyph_draw>(bytes, command.payload_offset);
        const std::uint64_t prefix = sizeof(draw) + sizeof(progpu_native_scene_glyph_paint);
        if (draw.struct_size != sizeof(draw) || draw.glyph_count == 0U ||
            prefix + static_cast<std::uint64_t>(draw.glyph_count) *
                sizeof(progpu_native_positioned_glyph) != command.payload_size) return false;
        payload_offset += static_cast<std::uint32_t>(prefix);
        glyph_count = draw.glyph_count;
        return true;
    }
    if ((command.flags & PROGPU_NATIVE_SCENE_GLYPH_STYLED) == 0U) {
        if (command.payload_size == 0U ||
            command.payload_size % sizeof(progpu_native_positioned_glyph) !=
                0U) {
            return false;
        }
        glyph_count = command.payload_size /
            sizeof(progpu_native_positioned_glyph);
        return true;
    }
    if (bytes == nullptr ||
        command.payload_size < sizeof(progpu_native_scene_glyph_draw)) {
        return false;
    }
    const auto draw = read_record<progpu_native_scene_glyph_draw>(
        bytes,
        command.payload_offset);
    const std::uint64_t glyph_stride =
        (command.flags & PROGPU_NATIVE_SCENE_GLYPH_COMPACT) != 0U
        ? sizeof(progpu_native_compact_glyph)
        : sizeof(progpu_native_positioned_glyph);
    const std::uint64_t expected_size = sizeof(draw) +
        static_cast<std::uint64_t>(draw.glyph_count) * glyph_stride;
    if (draw.struct_size != sizeof(draw) || draw.glyph_count == 0U ||
        expected_size != command.payload_size) {
        return false;
    }
    payload_offset += sizeof(draw);
    glyph_count = draw.glyph_count;
    return true;
}

bool compile_text_style_page(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    std::uint64_t scene_hash,
    semantic_text_style_page& page) noexcept {
    try {
        semantic_text_style_page compiled{};
        // As the brush page: no more than its commands.
        const std::size_t expected = std::min<std::size_t>(32U, header.command_count + 1U);
        compiled.styles.reserve(expected);
        compiled.command_style_indices.assign(
            header.command_count,
            PROGPU_NATIVE_SCENE_NO_INDEX);
        compiled.styles.push_back({});
        std::unordered_map<text_style_key, std::uint32_t, text_style_hash>
            variants;
        variants.reserve(expected);
        semantic_state_cursor state_cursor(bytes, header);
        for (std::uint32_t command_index = 0U;
             command_index < header.command_count;
             ++command_index) {
            const auto command = read_command(bytes, header, command_index);
            const auto state = state_cursor.advance(command);
            if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN ||
                (command.flags & PROGPU_NATIVE_SCENE_GLYPH_STYLED) == 0U) {
                continue;
            }
            const auto draw = read_record<progpu_native_scene_glyph_draw>(
                bytes,
                command.payload_offset);
            const text_style_key key{
                draw.style_resource_index,
                draw.style_index,
                std::bit_cast<std::uint32_t>(state.opacity)};
            const auto found = variants.find(key);
            if (found != variants.end()) {
                compiled.command_style_indices[command_index] = found->second;
                continue;
            }
            if (compiled.styles.size() >
                    PROGPU_NATIVE_SCENE_MAX_TEXT_STYLES ||
                compiled.styles.size() >= (1U << 24U)) {
                return false;
            }
            const auto resource = read_resource(
                bytes,
                header,
                draw.style_resource_index);
            auto style = read_record<progpu_native_scene_text_style>(
                bytes,
                resource.payload_offset +
                    static_cast<std::size_t>(draw.style_index) *
                        sizeof(progpu_native_scene_text_style));
            style.color.a *= state.opacity;
            const auto packed_index = static_cast<std::uint32_t>(
                compiled.styles.size());
            compiled.styles.push_back(style);
            variants.emplace(key, packed_index);
            compiled.command_style_indices[command_index] = packed_index;
        }
        compiled.scene_hash = scene_hash;
        compiled.cache_valid = true;
        page = std::move(compiled);
        return true;
    } catch (const std::bad_alloc&) {
        return false;
    } catch (...) {
        return false;
    }
}

bool try_get_command_text_style_index(
    const semantic_text_style_page& page,
    std::uint32_t command_index,
    std::uint32_t& style_index) noexcept {
    style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (command_index >= page.command_style_indices.size()) {
        return false;
    }
    style_index = page.command_style_indices[command_index];
    return style_index == PROGPU_NATIVE_SCENE_NO_INDEX ||
        style_index < page.styles.size();
}

} // namespace progpu::native::semantic
