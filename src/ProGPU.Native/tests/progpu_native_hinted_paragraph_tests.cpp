#include "../src/Text/Interop/progpu_native_hinted_paragraph_internal.hpp"
#include "../src/Text/Interop/progpu_native_hinted_paragraph_interaction.hpp"
#include "../src/Text/Interop/progpu_native_hinted_paragraph_glyph_frame.hpp"
#include "../src/Text/Interop/progpu_native_hinted_source_fitting.hpp"
#include "../src/Text/Interop/progpu_native_text_font_source.hpp"
#include "progpu_native_hinted_shape_fixture.hpp"
#include "../src/Text/progpu_native_text_layout_retained_internal.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <iostream>
#include <limits>
#include <numeric>
#include <source_location>
#include <stdexcept>
#include <string>
#include <type_traits>

// Actual context/interpreter controls over the repository's authored font.
// Independent reference producers below are test-only: the retained production
// paragraph may not shape or resolve bidi a second time. These controls admit
// neither source Display, empty-hard-row carets nor GPU/package/UI parity.
namespace {
using namespace progpu::native::text;
static_assert(!std::is_copy_constructible_v<hinted_paragraph_generation> &&
    !std::is_move_constructible_v<hinted_paragraph_generation>);

void require(bool value, std::source_location at = std::source_location::current()) {
    if (!value) throw std::runtime_error("hinted paragraph control at " + std::to_string(at.line()));
}

#if defined(PROGPU_NATIVE_FONT_HINTING)
struct context_owner final {
    progpu_native_text_context* value = nullptr;
    context_owner() = default;
    context_owner(const context_owner&) = delete;
    context_owner& operator=(const context_owner&) = delete;
    ~context_owner() { progpu_native_text_context_destroy(value); }
};

struct fixture final {
    std::vector<std::byte> bytes = progpu::native::tests::make_hinted_shape_font();
    context_owner context{};
    std::uint32_t second_font = UINT32_MAX;
    explicit fixture(bool pair_positioning = false, bool include_mark = false) {
        if (pair_positioning) bytes = progpu::native::tests::make_hinted_fixture_font(true, true, include_mark);
        require(progpu_native_text_context_create(PROGPU_NATIVE_ABI_VERSION,
            reinterpret_cast<const std::uint8_t*>(bytes.data()), bytes.size(), 0U,
            nullptr, 0U, &context.value) == PROGPU_NATIVE_STATUS_SUCCESS);
        require(progpu_native_text_context_add_fallback_font(context.value,
            reinterpret_cast<const std::uint8_t*>(bytes.data()), bytes.size(), 0U,
            0x7711U, &second_font) == PROGPU_NATIVE_STATUS_SUCCESS && second_font == 1U);
        require(select_context_font_source(context.value, 0U) != select_context_font_source(context.value, second_font));
    }
};

std::vector<progpu_native_text_scalar> scalars(std::span<const std::uint32_t> values,
    std::uint32_t first = 9U) {
    std::vector<progpu_native_text_scalar> result;
    for (const auto value : values) {
        const auto length = value == 'A' ? std::uint16_t{2U} : std::uint16_t{1U};
        result.push_back({value, first, length, 0U, 0U, 0U});
        first += length;
    }
    return result;
}

progpu_native_text_shape_request shape_request(std::span<const progpu_native_text_scalar> input,
    std::span<const progpu_native_text_feature> features = {}) {
    progpu_native_text_shape_request result{};
    result.struct_size = sizeof(result); result.abi_version = PROGPU_NATIVE_ABI_VERSION;
    result.input = input.data(); result.input_count = static_cast<std::uint32_t>(input.size());
    result.features = features.data(); result.feature_count = static_cast<std::uint32_t>(features.size());
    result.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
    return result;
}

progpu_native_text_layout_options layout_options() {
    progpu_native_text_layout_options result{};
    result.struct_size = sizeof(result); result.scale = 1.0F;
    result.maximum_width = 200.0F; result.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
    return result;
}

struct bidi_reference final {
    std::vector<progpu_native_text_bidi_level> levels{};
    std::int32_t paragraph_level = -1;
};

bidi_reference resolve_reference_bidi(std::span<const progpu_native_text_scalar> input,
    std::span<const progpu_native_text_style_run> styles, std::int32_t requested_level) {
    progpu_native_text_bidi_requirements required{}; required.struct_size = sizeof(required);
    require(progpu_native_text_get_bidi_requirements(input.data(), static_cast<std::uint32_t>(input.size()),
        &required) == PROGPU_NATIVE_STATUS_SUCCESS);
    bidi_reference result;
    result.levels.resize(required.level_capacity + 1U);
    result.levels.back() = {0xFFFFU, 17U, -77, 91U};
    const auto tail = result.levels.back();
    std::vector<std::byte> scratch(required.scratch_bytes + 1U, std::byte{0x71U});
    progpu_native_text_bidi_result diagnostic{}; diagnostic.struct_size = sizeof(diagnostic);
    require(progpu_native_text_resolve_styled_bidi(input.data(), static_cast<std::uint32_t>(input.size()),
        requested_level, styles.data(), static_cast<std::uint32_t>(styles.size()), result.levels.data(),
        required.level_capacity, scratch.data(), required.scratch_bytes, &diagnostic) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(diagnostic.level_count == input.size() && scratch.back() == std::byte{0x71U} &&
        std::memcmp(&result.levels.back(), &tail, sizeof(tail)) == 0);
    result.levels.resize(diagnostic.level_count); result.paragraph_level = diagnostic.paragraph_level;
    return result;
}

struct paragraph_request final {
    std::vector<progpu_native_text_scalar> input{};
    std::vector<progpu_native_text_feature> features{{0x6C696761U, 1U, 0U, UINT32_MAX},
        {0x6B65726EU, 1U, 0U, UINT32_MAX}};
    std::vector<progpu_native_text_style_run> styles{};
    std::vector<progpu_native_text_style_metrics> metrics{};
    std::vector<hinted_paragraph_style_configuration> configurations{};
    progpu_native_text_shape_request shaping{};
    progpu_native_text_layout_options layout = layout_options();

    paragraph_request(font_hint_policy policy, bool source_bidi) {
        const std::array<std::uint32_t, 9U> values{'A', 'B', ' ', '1', '2', 0x0627U, 'A', 0x03A9U, 'B'};
        input = scalars(values);
        const auto digits = 0x0660U | (source_bidi ? PROGPU_NATIVE_TEXT_DIGIT_SUBSTITUTION_SOURCE_BIDI : 0U);
        styles = {{0U, 5U, 0U, 0.0066328125F, 0U, 2U, 0U, digits, 0U, 0U, 0U},
            {5U, 4U, 1U, 0.0138875F, 0U, 2U, 0U, digits, 0U, 0U, 0U}};
        metrics = {{5.5F, 1.75F}, {9.25F, 2.5F}}; // Explicit source values, never driver ascent/descent.
        configurations = {{0U, styles[0].scale,
            {13U * 64U + 17U, 13U * 64U + 17U, policy, 7U, 11U, {}}, 0.5F},
            {1U, styles[1].scale,
            {17U * 64U + 23U, 17U * 64U + 23U, policy, 19U, 23U, {}}, 0.8F}};
        refresh();
    }

    void refresh() { shaping = shape_request(input, features); }
};

std::shared_ptr<const hinted_paragraph_generation> produce(fixture& font, const paragraph_request& request) {
    std::shared_ptr<const hinted_paragraph_generation> result;
    progpu_native_text_paragraph_result diagnostic{}; diagnostic.struct_size = sizeof(diagnostic);
    const auto status = try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
        request.styles, request.metrics, request.configurations, result, diagnostic);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS)
        std::cerr << "hinted paragraph status=" << static_cast<unsigned int>(status) << " stage=" << diagnostic.error_stage
            << " error=" << diagnostic.error_code << '\n';
    require(status == PROGPU_NATIVE_STATUS_SUCCESS && result != nullptr && diagnostic.error_code == 0U);
    return result;
}

bool equal_glyph(const shaping_glyph& a, const shaping_glyph& b) {
    return a.glyph_id == b.glyph_id && a.code_point == b.code_point && a.cluster == b.cluster && a.flags == b.flags &&
        a.advance_x == b.advance_x && a.advance_y == b.advance_y && a.offset_x == b.offset_x && a.offset_y == b.offset_y;
}

void verify_raw_runs(fixture& font, const paragraph_request& request, const hinted_paragraph_generation& retained) {
    require(retained.runs.size() > 2U && retained.source_input.size() == request.input.size() &&
        retained.shaping_input.size() == request.input.size() && retained.scalar_levels.size() == request.input.size());
    require(std::memcmp(retained.source_input.data(), request.input.data(), request.input.size() * sizeof(request.input[0])) == 0 &&
        retained.shaping.input == retained.source_input.data() && retained.shaping.features == retained.features.data());
    const auto bidi = resolve_reference_bidi(request.input, request.styles,
        request.layout.direction == PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT ? 1 : 0);
    require(retained.paragraph_level == bidi.paragraph_level);
    for (std::size_t index = 0U; index < request.input.size(); ++index) {
        require(retained.scalar_levels[index].level == bidi.levels[index].level &&
            retained.scalar_levels[index].input_index == request.input[index].input_index &&
            retained.scalar_levels[index].input_length == request.input[index].input_length &&
            retained.shaping_input[index].input_index == request.input[index].input_index &&
            retained.shaping_input[index].input_length == request.input[index].input_length);
        const auto rendered = index == 3U ? 0x0661U : index == 4U ? 0x0662U : request.input[index].code_point;
        require(retained.shaping_input[index].code_point == rendered);
    }
    std::vector<unicode_script_run> script_reference(retained.shaping_input.size());
    std::uint32_t scripts = 0U;
    require(try_itemize_unicode_scripts(retained.shaping_input, script_reference, scripts) && scripts == retained.script_runs.size());
    for (std::size_t index = 0U; index < scripts; ++index) {
        const auto& a = script_reference[index]; const auto& b = retained.script_runs[index];
        require(a.scalar_start == b.scalar_start && a.scalar_count == b.scalar_count &&
            a.input_start == b.input_start && a.input_length == b.input_length && a.script == b.script);
    }
    std::size_t logical = 0U, covered = 0U;
    std::array<bool, 2U> fonts{};
    for (std::size_t run_index = 0U; run_index < retained.runs.size(); ++run_index) {
        const auto& run = retained.runs[run_index];
        require(run.generation != nullptr && run.scalar_start == covered && run.scalar_count != 0U &&
            run.scalar_count <= retained.shaping_input.size() - covered && run.style_index < request.styles.size() &&
            run.logical_start == logical && run.logical_count == run.generation->glyphs.size() &&
            run.font_index < fonts.size() && run.generation->batch != nullptr && run.generation->batch->identity != nullptr);
        const auto& configuration = request.configurations[run.style_index];
        const auto& source_style = request.styles[run.style_index];
        const auto& identity = *run.generation->batch->identity;
        const auto& owned = retained.device_styles[run.style_index];
        fonts[run.font_index] = true;
        require(run.font_index == source_style.font_index && run.source_scale == source_style.scale &&
            run.logical_units_per_physical_pixel == configuration.logical_units_per_physical_pixel &&
            owned.font_index == configuration.font_index && owned.source_scale == configuration.source_scale &&
            owned.x_pixels_per_em_26_6 == configuration.hinting.x_pixels_per_em_26_6 &&
            owned.y_pixels_per_em_26_6 == configuration.hinting.y_pixels_per_em_26_6 && owned.policy == configuration.hinting.policy &&
            owned.x_phase_26_6 == configuration.hinting.x_phase_26_6 && owned.y_phase_26_6 == configuration.hinting.y_phase_26_6 &&
            owned.logical_units_per_physical_pixel == configuration.logical_units_per_physical_pixel &&
            owned.variation_coordinates_16_16.empty() && identity.variation_coordinates_16_16.empty() &&
            identity.source == select_context_font_source(font.context.value, run.font_index) &&
            identity.source == retained.font_sources[run.font_index] && identity.policy == configuration.hinting.policy &&
            identity.x_pixels_per_em_26_6 == configuration.hinting.x_pixels_per_em_26_6 &&
            identity.y_pixels_per_em_26_6 == configuration.hinting.y_pixels_per_em_26_6 &&
            identity.x_phase_26_6 == configuration.hinting.x_phase_26_6 && identity.y_phase_26_6 == configuration.hinting.y_phase_26_6);
        const auto input = std::span<const unicode_scalar>(retained.shaping_input).subspan(run.scalar_start, run.scalar_count);
        require(run.generation->shaping_input.size() == input.size());
        for (std::size_t index = 0U; index < input.size(); ++index) {
            const auto& a = run.generation->shaping_input[index]; const auto& b = input[index];
            require(a.code_point == b.code_point && a.input_index == b.input_index && a.input_length == b.input_length);
        }
        // Separate test-only producer, not a second production shape. Resolve
        // original feature/script policy from the owned source and request.
        const auto script = std::find_if(script_reference.begin(), script_reference.begin() + scripts,
            [&](const auto& value) { return run.scalar_start >= value.scalar_start &&
                run.scalar_start < value.scalar_start + value.scalar_count; });
        require(script != script_reference.begin() + scripts);
        std::vector<shaping_feature> features;
        for (std::size_t index = source_style.feature_start; index < source_style.feature_start + source_style.feature_count; ++index) {
            const auto& feature = request.features[index];
            features.push_back({open_type_tag{feature.tag}, feature.value, feature.start, feature.end});
        }
        const auto context_input = std::span<const unicode_scalar>(retained.shaping_input);
        const open_type_shape_configuration_request configuration_request{script->script, {},
            (run.bidi_level & 1) == 0 ? shaping_direction::left_to_right : shaping_direction::right_to_left,
            features, retained.normalized_coordinates, request.shaping.alternate_value,
            (request.shaping.flags & PROGPU_NATIVE_TEXT_SHAPE_ZERO_MARK_ADVANCES) != 0U,
            static_cast<shaping_cluster_level>(request.shaping.cluster_level),
            static_cast<shaping_buffer_flags>(request.shaping.buffer_flags), nullptr,
            context_input.first(run.scalar_start), context_input.subspan(run.scalar_start + run.scalar_count),
            open_type_tag{source_style.language}};
        sfnt_font_view selected_font{};
        require(sfnt_font_view::try_create(identity.source->bytes, identity.source->face_index, selected_font));
        open_type_shape_configuration_requirements planning{};
        require(try_get_open_type_shape_configuration_requirements(selected_font, input, configuration_request, planning));
        std::vector<open_type_feature_setting> base_features(planning.base_feature_capacity);
        std::vector<open_type_tag> explicit_features(planning.explicit_feature_capacity), requested_features(planning.requested_feature_capacity);
        std::vector<shaping_feature> feature_settings(planning.feature_setting_capacity);
        open_type_shape_configuration reference_configuration{};
        require(try_prepare_open_type_shape_configuration(selected_font, input, configuration_request,
            base_features, explicit_features, requested_features, feature_settings, reference_configuration));
        const auto& options = reference_configuration.options;
        std::shared_ptr<const hinted_shaped_run> reference;
        hinted_shape_error error{};
        require(try_shape_context_hinted(font.context.value, run.font_index, configuration.hinting, input,
            options, reference, error, hinted_projection_policy::scalar_reference));
        require(reference->descriptor_indices == run.generation->descriptor_indices &&
            reference->batch->glyphs == run.generation->batch->glyphs && reference->glyphs.size() == run.generation->glyphs.size());
        require(reference->source_descriptor_count == reference->glyphs.size()); // authored fixture has only single-glyph substitution
        std::vector<std::uint32_t> original(reference->glyphs.size());
        std::iota(original.begin(), original.end(), 0U);
        std::stable_sort(original.begin(), original.end(), [&](auto a, auto b) {
            return reference->glyphs[a].cluster < reference->glyphs[b].cluster;
        });
        for (const auto original_index : original) {
            auto expected = reference->glyphs[original_index];
            require(equal_glyph(expected, run.generation->glyphs[original_index]));
            const auto descriptor = reference->descriptor_indices[original_index];
            require(descriptor == logical - run.logical_start && descriptor < reference->source_descriptor_count &&
                reference->batch->glyphs[descriptor].glyph_index == expected.glyph_id);
            // Actual hinted advance, plus the fixture's original projected
            // 12-design-unit GPOS advance; never a design-width approximation.
            const auto& raw = reference->batch->glyphs[descriptor];
            if (expected.glyph_id == 1U && options.script == open_type_tag{0x6C61746EU}) {
                const std::array<hinted_design_vector, 2U> design{{{3, 0}, {12, 0}}};
                std::array<hinted_outline_point, 2U> device{};
                require(project_hinted_design_vectors(*reference->batch, design, device,
                    hinted_projection_policy::scalar_reference).error == hinted_projection_error::none);
                require(expected.advance_x == raw.advance_x_26_6 + device[1].x_26_6 && expected.offset_x == device[0].x_26_6);
            }
            expected.advance_y = -expected.advance_y; expected.offset_y = -expected.offset_y;
            require(equal_glyph(retained.logical_glyphs[logical], expected) &&
                retained.logical_owners[logical] == hinted_paragraph_glyph_owner{
                    static_cast<std::uint32_t>(run_index), original_index, descriptor} &&
                retained.logical_font_indices[logical] == run.font_index && retained.logical_bidi_levels[logical] == run.bidi_level &&
                retained.logical_source_scales[logical] == source_style.scale &&
                retained.glyph_scales[logical] == configuration.logical_units_per_physical_pixel / 64.0F &&
                retained.item_metrics[logical].ascent == request.metrics[run.style_index].ascent &&
                retained.item_metrics[logical].descent == request.metrics[run.style_index].descent);
            ++logical;
        }
        covered += run.scalar_count;
    }
    require(covered == retained.shaping_input.size() && logical == retained.logical_glyphs.size() && fonts[0] && fonts[1]);
}

text_layout_options writer_options(const progpu_native_text_layout_options& wire) {
    text_layout_options result{};
    result.scale = wire.scale; result.maximum_width = wire.maximum_width; result.line_height = wire.line_height;
    result.maximum_lines = wire.maximum_lines; result.direction = static_cast<shaping_direction>(wire.direction);
    result.trimming = static_cast<text_trimming>(wire.trimming); result.alignment = static_cast<text_alignment>(wire.alignment);
    result.ellipsis_glyph_id = wire.ellipsis_glyph_id; result.ellipsis_advance = wire.ellipsis_advance;
    return result;
}

void verify_writer(const hinted_paragraph_generation& retained) {
    const auto options = writer_options(retained.layout);
    text_layout_requirements required{};
    require(try_get_scaled_text_layout_requirements(retained.logical_glyphs, retained.breaks_after,
        retained.glyph_scales, options, required));
    std::vector<positioned_text_glyph> glyphs(required.glyph_capacity + 1U);
    glyphs.back() = {0xFFFFU, 0xFFFEU, -71, 73.0F, 79.0F, 83.0F, 89.0F};
    const auto glyph_tail = glyphs.back();
    std::vector<positioned_text_line> lines(required.line_capacity + 1U);
    lines.back().glyph_start = 997U; lines.back().width = -991.0F;
    const auto line_tail = lines.back();
    std::vector<text_visual_cluster_group> groups(required.glyph_capacity);
    std::vector<std::uint32_t> indices(required.glyph_capacity);
    std::uint32_t glyph_count = 0U, line_count = 0U;
    require(try_layout_measured_logical_shaped_text(retained.logical_glyphs, retained.breaks_after,
        retained.logical_bidi_levels, retained.glyph_scales, retained.paragraph_level, options, {}, {}, {groups, indices},
        std::span(glyphs).first(required.glyph_capacity), std::span(lines).first(required.line_capacity), glyph_count, line_count,
        retained.justification_classes, retained.item_metrics));
    require(glyph_count == retained.glyphs.size() && line_count == retained.lines.size() &&
        std::memcmp(&glyphs.back(), &glyph_tail, sizeof(glyph_tail)) == 0 && lines.back().glyph_start == line_tail.glyph_start &&
        lines.back().width == line_tail.width);
    for (std::size_t index = 0U; index < glyph_count; ++index) {
        const auto& a = glyphs[index]; const auto& b = retained.glyphs[index];
        require(a.glyph_index == b.glyph_index && a.glyph_id == b.glyph_id && a.cluster == b.cluster && a.x == b.x && a.y == b.y &&
            a.advance_x == b.advance_x && a.advance_y == b.advance_y &&
            retained.positioned_owners[index] == retained.logical_owners[a.glyph_index] &&
            retained.cluster_ends[index] == retained.logical_cluster_ends[a.glyph_index]);
    }
    require(retained.line_frames.size() == line_count);
    double expected_top = 0.0;
    for (std::size_t index = 0U; index < line_count; ++index) {
        const auto& a = lines[index]; const auto& b = retained.lines[index];
        require(a.glyph_start == b.glyph_start && a.glyph_count == b.glyph_count && a.input_start == b.input_start &&
            a.input_end == b.input_end && a.width == b.width && a.baseline_y == b.baseline_y && a.height == b.height &&
            a.clipped == b.clipped && a.flags == b.flags);
        std::size_t first = retained.logical_glyphs.size(), last = 0U;
        for (std::size_t offset = 0U; offset < a.glyph_count; ++offset) {
            const auto logical = glyphs[a.glyph_start + offset].glyph_index;
            first = std::min(first, static_cast<std::size_t>(logical)); last = std::max(last, static_cast<std::size_t>(logical) + 1U);
        }
        require(last - first == a.glyph_count);
        float expected_ascent = 0.0F;
        for (std::size_t item = first; item < last; ++item)
            expected_ascent = std::max(expected_ascent, retained.item_metrics[item].ascent);
        require(retained.line_frames[index].measured && retained.line_frames[index].top == expected_top &&
            retained.line_frames[index].baseline_offset == expected_ascent &&
            a.baseline_y == static_cast<float>(expected_top + expected_ascent));
        expected_top += a.height;
        const auto logical_line = std::span(retained.logical_glyphs).subspan(first, last - first);
        std::vector<text_visual_cluster_group> visual_groups(a.glyph_count);
        std::vector<std::uint32_t> visual_indices(a.glyph_count);
        std::uint32_t visual_count = 0U;
        require(try_get_text_line_visual_indices(logical_line,
            std::span(retained.logical_bidi_levels).subspan(first, last - first), retained.paragraph_level,
            visual_groups, visual_indices, visual_count) && visual_count == a.glyph_count);
        // Separate original visual groups expose L1's actual trailing-space
        // levels before L2; never re-resolve bidi or copy pre-L1 logical levels.
        std::size_t visual = 0U;
        for (const auto& group : visual_groups) {
            if (visual == visual_count) break;
            require(group.glyph_count != 0U && group.glyph_count <= visual_count - visual);
            for (std::uint32_t inside = 0U; inside < group.glyph_count; ++inside, ++visual) {
                require(visual_indices[visual] == group.glyph_start + inside &&
                    retained.glyphs[a.glyph_start + visual].glyph_index == first + visual_indices[visual] &&
                    retained.bidi_levels[a.glyph_start + visual] == group.bidi_level);
            }
        }
        require(visual == visual_count);
        const auto excess = std::max(0.0F, options.maximum_width - a.width);
        auto origin = options.alignment == text_alignment::center ? excess * 0.5F :
            options.alignment == text_alignment::right ? excess : 0.0F;
        if ((a.flags & static_cast<std::uint8_t>(positioned_text_line_flags::right_to_left_justified)) != 0U) {
            std::size_t content_end = last;
            while (content_end > first && retained.justification_classes[content_end - 1U] != text_justification_class::content) --content_end;
            float trailing = 0.0F;
            for (std::size_t logical = content_end; logical < last; ++logical)
                trailing += static_cast<float>(retained.logical_glyphs[logical].advance_x) * retained.glyph_scales[logical];
            origin -= trailing;
        }
        require(retained.line_origins[index] == origin);
    }
    text_layout_metrics measured{};
    require(try_measure_measured_text_lines(std::span(lines).first(line_count), options.maximum_width, measured));
    require(retained.metrics.content_width == measured.content_width && retained.metrics.content_height == measured.content_height &&
        retained.metrics.measured_width == measured.measured_width && retained.metrics.measured_height == measured.measured_height);
    std::vector<std::int8_t> used_levels(required.glyph_capacity + 2U, -77);
    std::vector<float> used_origins(required.line_capacity + 2U, -717.0F);
    const text_layout_line_frame frame_tail{-717.0, -713.0F, false};
    std::vector<text_layout_line_frame> used_frames(required.line_capacity + 2U, frame_tail);
    font_error sink_error = font_error::verification_failed;
    require(try_layout_measured_logical_shaped_text_retained(retained.logical_glyphs, retained.breaks_after,
        retained.logical_bidi_levels, retained.glyph_scales, retained.paragraph_level, options, {}, {}, {groups, indices},
        std::span(glyphs).first(required.glyph_capacity), std::span(lines).first(required.line_capacity), glyph_count, line_count,
        retained.justification_classes, retained.item_metrics, {used_levels, used_origins, used_frames}, &sink_error) && sink_error == font_error::none);
    require(std::equal(retained.bidi_levels.begin(), retained.bidi_levels.end(), used_levels.begin()) &&
        std::equal(retained.line_origins.begin(), retained.line_origins.end(), used_origins.begin()));
    require(std::equal(retained.line_frames.begin(), retained.line_frames.end(), used_frames.begin()) &&
        std::all_of(used_frames.begin() + line_count, used_frames.end(), [&](const auto& frame) { return frame == frame_tail; }));
    require(std::all_of(used_levels.begin() + glyph_count, used_levels.end(), [](auto value) { return value == -77; }) &&
        std::all_of(used_origins.begin() + line_count, used_origins.end(), [](auto value) { return value == -717.0F; }));
    const auto saved_glyphs = glyphs; const auto saved_lines = lines; const auto saved_groups = groups; const auto saved_indices = indices;
    const auto saved_levels = used_levels; const auto saved_origins = used_origins;
    const auto saved_frames = used_frames;
    if (required.line_capacity > 1U) {
        require(!try_layout_measured_logical_shaped_text_retained(retained.logical_glyphs, retained.breaks_after,
            retained.logical_bidi_levels, retained.glyph_scales, retained.paragraph_level, options, {}, {}, {groups, indices},
            std::span(glyphs).first(required.glyph_capacity), std::span(lines).first(required.line_capacity), glyph_count, line_count,
            retained.justification_classes, retained.item_metrics,
            {used_levels, used_origins, std::span(used_frames).first(required.line_capacity - 1U)}, &sink_error) &&
            sink_error == font_error::insufficient_buffer && glyph_count == 0U && line_count == 0U &&
            used_frames == saved_frames && used_levels == saved_levels && used_origins == saved_origins &&
            std::memcmp(glyphs.data(), saved_glyphs.data(), glyphs.size() * sizeof(glyphs[0])) == 0 &&
            std::memcmp(lines.data(), saved_lines.data(), lines.size() * sizeof(lines[0])) == 0);
    }
    for (const bool short_levels : {false, true}) {
        require(required.glyph_capacity != 0U && required.line_capacity != 0U);
        glyph_count = 71U; line_count = 73U;
        const text_layout_retained_metadata short_sink{
            std::span(used_levels).first(short_levels ? required.glyph_capacity - 1U : required.glyph_capacity),
            std::span(used_origins).first(short_levels ? required.line_capacity : required.line_capacity - 1U)};
        require(!try_layout_measured_logical_shaped_text_retained(retained.logical_glyphs, retained.breaks_after,
            retained.logical_bidi_levels, retained.glyph_scales, retained.paragraph_level, options, {}, {}, {groups, indices},
            std::span(glyphs).first(required.glyph_capacity), std::span(lines).first(required.line_capacity), glyph_count, line_count,
            retained.justification_classes, retained.item_metrics, short_sink, &sink_error) &&
            sink_error == font_error::insufficient_buffer && glyph_count == 0U && line_count == 0U &&
            std::memcmp(glyphs.data(), saved_glyphs.data(), glyphs.size() * sizeof(glyphs[0])) == 0 &&
            std::memcmp(lines.data(), saved_lines.data(), lines.size() * sizeof(lines[0])) == 0 &&
            std::memcmp(groups.data(), saved_groups.data(), groups.size() * sizeof(groups[0])) == 0 && indices == saved_indices &&
            used_levels == saved_levels && used_origins == saved_origins);
    }
}

void verify_source_ends(const hinted_paragraph_generation& retained) {
    const auto hard_boundary = [](std::uint32_t code_point) {
        const auto kind = get_unicode_line_break_class(code_point);
        return kind == unicode_line_break_class::mandatory || kind == unicode_line_break_class::next_line ||
            kind == unicode_line_break_class::carriage_return || kind == unicode_line_break_class::line_feed;
    };
    for (std::size_t first = 0U; first < retained.logical_glyphs.size();) {
        std::size_t last = first + 1U;
        while (last < retained.logical_glyphs.size() && retained.logical_glyphs[last].cluster == retained.logical_glyphs[first].cluster) ++last;
        const auto cluster = retained.logical_glyphs[first].cluster;
        const auto start = std::find_if(retained.source_input.begin(), retained.source_input.end(),
            [&](const auto& scalar) { return scalar.input_index == static_cast<std::uint32_t>(cluster); });
        require(start != retained.source_input.end());
        const auto next = last == retained.logical_glyphs.size() ? std::uint64_t{UINT32_MAX} :
            static_cast<std::uint64_t>(retained.logical_glyphs[last].cluster);
        std::uint64_t end = 0U;
        const auto source_offset = static_cast<std::size_t>(start - retained.source_input.begin());
        const auto first_code_point = retained.shaping_input[source_offset].code_point;
        if (hard_boundary(first_code_point)) {
            end = static_cast<std::uint64_t>(start->input_index) + start->input_length;
            const auto lf = start + 1;
            if (first_code_point == '\r' && lf != retained.source_input.end() &&
                retained.shaping_input[source_offset + 1U].code_point == '\n' && lf->input_index < next)
                end = static_cast<std::uint64_t>(lf->input_index) + lf->input_length;
        } else {
            for (auto scalar = start; scalar != retained.source_input.end() && scalar->input_index < next; ++scalar) {
                const auto code_point = retained.shaping_input[static_cast<std::size_t>(scalar - retained.source_input.begin())].code_point;
                if (hard_boundary(code_point)) break;
                end = static_cast<std::uint64_t>(scalar->input_index) + scalar->input_length;
            }
        }
        require(end > static_cast<std::uint32_t>(cluster) && end <= INT32_MAX);
        for (auto index = first; index < last; ++index) require(retained.logical_cluster_ends[index] == static_cast<std::int32_t>(end));
        first = last;
    }
}

std::shared_ptr<hinted_paragraph_generation> unpack_interaction_fixture(const hinted_paragraph_generation& paragraph) {
    // Raw interaction-only fixture, NOT a copied/produced source generation.
    // Its shaping request stays default: never copy self-referential pointers.
    auto result = std::make_shared<hinted_paragraph_generation>();
    result->layout = paragraph.layout;
    result->logical_glyphs = paragraph.logical_glyphs; result->logical_owners = paragraph.logical_owners;
    result->logical_bidi_levels = paragraph.logical_bidi_levels; result->logical_cluster_ends = paragraph.logical_cluster_ends;
    result->logical_font_indices = paragraph.logical_font_indices; result->runs = paragraph.runs;
    result->glyphs = paragraph.glyphs; result->lines = paragraph.lines; result->positioned_owners = paragraph.positioned_owners;
    result->bidi_levels = paragraph.bidi_levels; result->cluster_ends = paragraph.cluster_ends; result->line_origins = paragraph.line_origins;
    return result;
}

void verify_interaction(std::shared_ptr<const hinted_paragraph_generation> paragraph) {
    const auto result = create_hinted_paragraph_interaction(paragraph);
    require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.error == font_error::none &&
        result.generation != nullptr && result.generation->paragraph() == paragraph);
    std::vector<text_cluster_box> expected;
    double top = 0.0;
    for (std::size_t line_index = 0U; line_index < paragraph->lines.size(); ++line_index) {
        const auto& line = paragraph->lines[line_index];
        // A separately unpacked visual advance prefix owns interaction; ink
        // X/Y and baseline are not pen origins or measured row tops.
        std::vector<float> pen{paragraph->line_origins[line_index]};
        for (std::size_t offset = 0U; offset < line.glyph_count; ++offset)
            pen.push_back(pen.back() + paragraph->glyphs[line.glyph_start + offset].advance_x);
        for (std::size_t offset = 0U; offset < line.glyph_count;) {
            const auto first = offset;
            const auto cluster = paragraph->glyphs[line.glyph_start + offset].cluster;
            auto source_end = paragraph->cluster_ends[line.glyph_start + offset];
            do {
                source_end = std::max(source_end, paragraph->cluster_ends[line.glyph_start + offset]);
                ++offset;
            } while (offset < line.glyph_count && paragraph->glyphs[line.glyph_start + offset].cluster == cluster);
            const auto extrema = std::minmax_element(pen.begin() + static_cast<std::ptrdiff_t>(first),
                pen.begin() + static_cast<std::ptrdiff_t>(offset + 1U));
            expected.push_back({cluster, source_end, static_cast<std::uint32_t>(line_index),
                paragraph->bidi_levels[line.glyph_start + first], 0U, 0U, 0U,
                *extrema.first, static_cast<float>(top), *extrema.second - *extrema.first, line.height});
        }
        top += static_cast<double>(line.height);
    }
    require(expected.size() == result.generation->boxes().size() && result.generation->carets().size() <= expected.size() * 2U);
    std::vector<text_caret_stop> expected_carets;
    for (std::size_t index = 0U; index < expected.size(); ++index) {
        const auto& a = expected[index]; const auto& b = result.generation->boxes()[index];
        require(a.input_start == b.input_start && a.input_end == b.input_end && a.line_index == b.line_index &&
            a.bidi_level == b.bidi_level && a.x == b.x && a.y == b.y && a.width == b.width && a.height == b.height &&
            b.reserved0 == 0U && b.reserved1 == 0U && b.reserved2 == 0U);
        const bool rtl = (a.bidi_level & 1) != 0;
        for (const bool visual_right : {false, true}) {
            const text_caret_stop caret{(visual_right != rtl) ? a.input_end : a.input_start, a.line_index,
                visual_right ? a.x + a.width : a.x, a.y, a.height, a.bidi_level, visual_right != rtl, 0U, 0U};
            // Preserve the original adjacent-caret identity convention; this
            // is not a tolerance on independently unpacked geometry.
            if (!expected_carets.empty()) {
                const auto& previous = expected_carets.back();
                if (previous.input_position == caret.input_position && previous.trailing == caret.trailing &&
                    std::abs(previous.x - caret.x) < 0.0001F && std::abs(previous.y - caret.y) < 0.0001F) continue;
            }
            expected_carets.push_back(caret);
        }
    }
    require(expected_carets.size() == result.generation->carets().size());
    for (std::size_t index = 0U; index < expected_carets.size(); ++index) {
        const auto& a = expected_carets[index]; const auto& b = result.generation->carets()[index];
        require(a.input_position == b.input_position && a.line_index == b.line_index && a.x == b.x && a.y == b.y &&
            a.height == b.height && a.bidi_level == b.bidi_level && a.trailing == b.trailing && b.reserved0 == 0U && b.reserved1 == 0U);
    }
    // Test-only draw perturbation retains every source/run/descriptor and
    // advance. It is not a source factory, reshaping or font metric substitute.
    auto displaced = unpack_interaction_fixture(*paragraph);
    for (auto& glyph : displaced->glyphs) { glyph.x += 4096.0F; glyph.y -= 8192.0F; }
    const auto shifted = create_hinted_paragraph_interaction(displaced);
    require(shifted.status == PROGPU_NATIVE_STATUS_SUCCESS && shifted.generation->boxes().size() == expected.size() &&
        shifted.generation->carets().size() == result.generation->carets().size() &&
        std::memcmp(shifted.generation->boxes().data(), result.generation->boxes().data(), result.generation->boxes().size_bytes()) == 0 &&
        std::memcmp(shifted.generation->carets().data(), result.generation->carets().data(), result.generation->carets().size_bytes()) == 0);
    auto wrong = unpack_interaction_fixture(*paragraph);
    wrong->positioned_owners.front().descriptor_index = UINT32_MAX;
    require(create_hinted_paragraph_interaction(wrong).status == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(create_hinted_paragraph_interaction({}).status == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
}

void actual_paragraph_controls() {
    for (const auto policy : {font_hint_policy::truetype_35, font_hint_policy::truetype_40}) {
        fixture font;
        std::array<std::shared_ptr<const hinted_paragraph_generation>, 2U> generations;
        for (std::size_t source_bidi = 0U; source_bidi < generations.size(); ++source_bidi) {
            paragraph_request request(policy, source_bidi != 0U);
            generations[source_bidi] = produce(font, request);
            const auto& retained = *generations[source_bidi];
            require(retained.source_digit_bidi == (source_bidi != 0U));
            verify_raw_runs(font, request, retained); verify_source_ends(retained); verify_writer(retained);
            verify_interaction(generations[source_bidi]);
            for (const auto alignment : {1U, 2U, 3U}) {
                request.layout.alignment = alignment;
                request.layout.maximum_width = 7.0F;
                const auto aligned = produce(font, request);
                verify_writer(*aligned); verify_source_ends(*aligned); verify_interaction(aligned);
                require(alignment != 3U || aligned->justification_classes.size() == aligned->logical_glyphs.size());
            }
        }
        // Same substituted glyph scalars; the selected original-source versus
        // substituted-scalar bidi policies are genuinely distinct.
        require(generations[0]->scalar_levels[3].level == 2 && generations[0]->scalar_levels[4].level == 2 &&
            generations[1]->scalar_levels[3].level == 0 && generations[1]->scalar_levels[4].level == 0);
        for (std::size_t index = 0U; index < generations[0]->shaping_input.size(); ++index)
            require(generations[0]->shaping_input[index].code_point == generations[1]->shaping_input[index].code_point);

        paragraph_request hard(policy, true);
        const std::array<std::uint32_t, 8U> hard_values{'A', '\n', 'B', '\r', 'A', '\r', '\n', 'B'};
        hard.input = scalars(hard_values);
        for (std::size_t index = 1U; index < hard.input.size(); ++index) hard.input[index].input_index += 3U;
        hard.styles[0].scalar_count = 2U; hard.styles[1].scalar_start = 2U; hard.styles[1].scalar_count = 6U;
        hard.refresh();
        const auto complete = produce(font, hard);
        verify_source_ends(*complete); verify_writer(*complete); verify_interaction(complete);
        require(complete->logical_cluster_ends.front() == static_cast<std::int32_t>(hard.input.front().input_index + hard.input.front().input_length));
        for (const auto& glyph : complete->logical_glyphs)
            require(glyph.glyph_id != UINT32_MAX && glyph.glyph_id != UINT32_MAX - 1U); // no synthetic tab/object/caret glyph
        hard.layout.maximum_lines = 1U;
        const auto limited = produce(font, hard);
        verify_writer(*limited); verify_source_ends(*limited);
        require(limited->lines.size() == 1U && limited->glyphs.size() < complete->glyphs.size() &&
            limited->source_input.size() == complete->source_input.size() && limited->runs.size() == complete->runs.size() &&
            limited->logical_glyphs.size() == complete->logical_glyphs.size() && limited->logical_owners == complete->logical_owners);
        for (std::size_t index = 0U; index < limited->runs.size(); ++index)
            require(limited->runs[index].generation->source_descriptor_count == complete->runs[index].generation->source_descriptor_count);

        paragraph_request separator(policy, true);
        const std::array<std::uint32_t, 3U> separator_values{'A', 0x2028U, 'B'};
        separator.input = scalars(separator_values);
        separator.styles[0].scalar_count = 1U; separator.styles[1].scalar_start = 1U; separator.styles[1].scalar_count = 2U;
        separator.refresh();
        const auto separated = produce(font, separator);
        require(get_unicode_line_break_class(0x2028U) == unicode_line_break_class::mandatory &&
            separated->source_input[1].input_index == 11U && separated->source_input[1].input_length == 1U &&
            separated->logical_cluster_ends.front() == 11);
        verify_source_ends(*separated); verify_writer(*separated);

        paragraph_request contextual(policy, true);
        const std::array<std::uint32_t, 7U> context_values{'A', '0', 0x0627U, '0', 'A', '\n', '0'};
        contextual.input = scalars(context_values);
        contextual.styles[0].scalar_count = 3U; contextual.styles[1].scalar_start = 3U; contextual.styles[1].scalar_count = 4U;
        for (auto& style : contextual.styles) style.digit_substitution |= PROGPU_NATIVE_TEXT_DIGIT_SUBSTITUTION_CONTEXTUAL;
        contextual.refresh(); contextual.shaping.direction = PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT;
        contextual.layout.direction = PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT;
        const auto carried = produce(font, contextual);
        require(carried->shaping_input[1].code_point == '0' && carried->shaping_input[3].code_point == 0x0660U &&
            carried->shaping_input[6].code_point == 0x0660U);
        const auto reference = resolve_reference_bidi(contextual.input, contextual.styles, 1);
        for (std::size_t index = 0U; index < contextual.input.size(); ++index)
            require(carried->scalar_levels[index].level == reference.levels[index].level);
        verify_source_ends(*carried); verify_writer(*carried); verify_interaction(carried);
    }
}

void original_source_policy_controls() {
    for (const auto interpreter : {font_hint_policy::truetype_35, font_hint_policy::truetype_40}) {
        for (const auto direction : {PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT, PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT}) {
            fixture font;
            paragraph_request request(interpreter, true);
            request.shaping.direction = direction;
            request.layout.direction = direction;
            std::array<hinted_source_style, 2U> source{{
                {13.25, 1.5, hinted_source_em_policy::nearest_half_up, hinted_source_advance_policy::physical_ties_to_even},
                {std::nextafter(17.0, 18.0), 1.5, hinted_source_em_policy::nearest_half_up, hinted_source_advance_policy::physical_ties_to_even}}};
            const auto original_source = source;
            for (std::size_t i = 0U; i < source.size(); ++i) {
                auto& configuration = request.configurations[i];
                hinted_source_device_selection selected{};
                require(resolve_hinted_source_device(source[i], selected));
                require(selected.pixels_per_em_26_6 == (i == 0U ? 20U : 26U) * 64U);
                configuration.hinting.x_pixels_per_em_26_6 = selected.pixels_per_em_26_6;
                configuration.hinting.y_pixels_per_em_26_6 = selected.pixels_per_em_26_6;
                configuration.logical_units_per_physical_pixel = selected.logical_units_per_physical_pixel;
                request.styles[i].scale = static_cast<float>(source[i].em_size) / 1000.0F;
                configuration.source_scale = request.styles[i].scale;
            }
            // The independent raw producer has identical effective capture,
            // original text/font/features and no additional fitting policy.
            const auto raw = produce(font, request);
            verify_raw_runs(font, request, *raw);
            std::shared_ptr<const hinted_paragraph_generation> rounded;
            progpu_native_text_paragraph_result diagnostic{};
            require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
                request.styles, request.metrics, request.configurations, rounded, diagnostic, source) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(raw->source_styles.empty() && rounded->source_styles.size() == 2U &&
                rounded->source_styles[1].em_size == original_source[1].em_size &&
                rounded->source_styles[1].em_size != static_cast<double>(static_cast<float>(original_source[1].em_size)));
            require(rounded->logical_owners == raw->logical_owners && rounded->logical_bidi_levels == raw->logical_bidi_levels &&
                rounded->logical_cluster_ends == raw->logical_cluster_ends && rounded->breaks_after == raw->breaks_after &&
                rounded->runs.size() == raw->runs.size() && rounded->logical_glyphs.size() == raw->logical_glyphs.size());
            bool changed = false;
            for (std::size_t i = 0U; i < raw->logical_glyphs.size(); ++i) {
                auto expected = raw->logical_glyphs[i];
                const double pixels = static_cast<double>(expected.advance_x) / 64.0;
                double whole = std::floor(pixels);
                if (pixels - whole > 0.5 || (pixels - whole == 0.5 && std::fmod(whole, 2.0) != 0.0)) whole += 1.0;
                expected.advance_x = static_cast<std::int32_t>(whole * 64.0);
                require(equal_glyph(rounded->logical_glyphs[i], expected));
                changed |= expected.advance_x != raw->logical_glyphs[i].advance_x;
            }
            require(changed); // A real authored GPOS delta, not an integer-only no-op fixture.
            for (std::size_t i = 0U; i < rounded->runs.size(); ++i) {
                const auto& a = *raw->runs[i].generation;
                const auto& b = *rounded->runs[i].generation;
                require(a.batch->identity->source == b.batch->identity->source && a.batch->glyphs == b.batch->glyphs &&
                    a.descriptor_indices == b.descriptor_indices && a.glyphs.size() == b.glyphs.size());
                for (std::size_t j = 0U; j < a.glyphs.size(); ++j) require(equal_glyph(a.glyphs[j], b.glyphs[j]));
            }
            verify_writer(*rounded); verify_source_ends(*rounded); verify_interaction(rounded);
            const auto geometry = create_hinted_paragraph_glyph_resource(rounded, 1.5F,
                hinted_projection_policy::scalar_reference, hinted_outline_coverage::nonzero_vector);
            require(geometry.status == PROGPU_NATIVE_STATUS_SUCCESS && geometry.generation != nullptr);
            // Same original paragraph/capture with a genuine double source
            // frame. These values deliberately do not round-trip through float.
            std::array<text_source_item_metrics, 2U> source_metrics{{
                {std::nextafter(static_cast<double>(request.metrics[0].ascent), 100.0),
                    std::nextafter(static_cast<double>(request.metrics[0].descent), 100.0)},
                {std::nextafter(static_cast<double>(request.metrics[1].ascent), 100.0),
                    std::nextafter(static_cast<double>(request.metrics[1].descent), 100.0)}}};
            const auto original_metrics = source_metrics;
            hinted_source_paragraph_layout source_layout{
                std::nextafter(static_cast<double>(request.layout.maximum_width), 10000.0),
                std::nextafter(static_cast<double>(request.layout.line_height), 10000.0), source_metrics, true};
            std::shared_ptr<const hinted_paragraph_generation> precise;
            require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
                request.styles, request.metrics, request.configurations, precise, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS);
            const auto verify_precise = [&](const std::shared_ptr<const hinted_paragraph_generation>& owner) {
                const auto& value = *owner;
                require(value.has_source_geometry && value.source_glyphs.size() == value.glyphs.size() &&
                    value.source_lines.size() == value.lines.size() && value.logical_owners == rounded->logical_owners);
                bool non_float_metric = false;
                for (std::size_t i = 0U; i < value.logical_glyphs.size(); ++i) {
                    require(equal_glyph(value.logical_glyphs[i], rounded->logical_glyphs[i]));
                    const auto& logical = value.logical_glyphs[i];
                    const auto& actual = value.source_logical_metrics[i];
                    const auto style = value.runs[value.logical_owners[i].run_index].style_index;
                    const double dpi = original_source[style].pixels_per_dip;
                    require(actual.advance_x == (static_cast<double>(logical.advance_x) / 64.0) / dpi &&
                        actual.advance_y == (static_cast<double>(logical.advance_y) / 64.0) / dpi &&
                        actual.offset_x == (static_cast<double>(logical.offset_x) / 64.0) / dpi &&
                        actual.offset_y == (static_cast<double>(logical.offset_y) / 64.0) / dpi &&
                        value.source_item_metrics[i].ascent == original_metrics[style].ascent &&
                        value.source_item_metrics[i].descent == original_metrics[style].descent);
                    non_float_metric |= actual.advance_x != static_cast<double>(static_cast<float>(actual.advance_x));
                }
                require(non_float_metric);
                double top = 0.0;
                for (std::size_t line_index = 0U; line_index < value.lines.size(); ++line_index) {
                    const auto& line = value.lines[line_index];
                    const auto& frame = value.source_lines[line_index];
                    double ascent = 0.0, descent = 0.0, cursor = frame.origin_x;
                    for (std::size_t i = line.glyph_start; i < line.glyph_start + line.glyph_count; ++i) {
                        const auto& positioned = value.source_glyphs[i];
                        const auto logical = value.glyphs[i].glyph_index;
                        const auto metric = value.source_logical_metrics[logical];
                        ascent = std::max(ascent, value.source_item_metrics[logical].ascent);
                        descent = std::max(descent, value.source_item_metrics[logical].descent);
                        require(positioned.x == cursor + metric.offset_x && positioned.y == frame.baseline_y + metric.offset_y &&
                            positioned.advance_x == metric.advance_x && positioned.advance_y == metric.advance_y &&
                            value.glyphs[i].x == static_cast<float>(positioned.x) && value.glyphs[i].y == static_cast<float>(positioned.y) &&
                            value.glyphs[i].advance_x == static_cast<float>(positioned.advance_x));
                        cursor += metric.advance_x;
                    }
                    require(frame.top == top && frame.baseline_offset == ascent && frame.baseline_y == top + ascent &&
                        frame.height == std::max(value.source_line_height, ascent + descent) &&
                        line.baseline_y == static_cast<float>(frame.baseline_y) && line.width == static_cast<float>(frame.width));
                    top += frame.height;
                }
                const auto interaction = create_hinted_paragraph_interaction(owner);
                require(interaction.status == PROGPU_NATIVE_STATUS_SUCCESS && interaction.generation != nullptr &&
                    interaction.generation->paragraph() == owner && interaction.generation->boxes().empty() &&
                    interaction.generation->carets().empty() && !interaction.generation->source_boxes().empty() &&
                    !interaction.generation->source_carets().empty());
                const auto boxes = interaction.generation->source_boxes();
                std::size_t box_index = 0U;
                for (std::size_t row = 0U; row < value.source_lines.size(); ++row) {
                    const auto& line = value.source_lines[row];
                    double pen = line.origin_x;
                    for (std::size_t i = line.glyph_start; i < line.glyph_start + line.glyph_count;) {
                        const auto cluster = value.source_glyphs[i].cluster;
                        const auto level = value.bidi_levels[i];
                        double left = pen, right = pen;
                        std::int32_t end = value.cluster_ends[i];
                        do {
                            const double next = pen + value.source_glyphs[i].advance_x;
                            left = std::min(left, std::min(pen, next)); right = std::max(right, std::max(pen, next));
                            pen = next; end = std::max(end, value.cluster_ends[i]); ++i;
                        } while (i < line.glyph_start + line.glyph_count && value.source_glyphs[i].cluster == cluster);
                        require(box_index < boxes.size());
                        const auto& box = boxes[box_index++];
                        require(box.input_start == cluster && box.input_end == end && box.line_index == row &&
                            box.bidi_level == level && box.x == left && box.y == line.top &&
                            box.width == std::max(0.0, right - left) && box.height == line.height);
                    }
                }
                require(box_index == boxes.size());
                const auto first = interaction.generation->source_carets().front();
                hinted_source_caret_stop caret{};
                require(interaction.generation->source_caret(first.input_position, first.trailing, caret) &&
                    caret.x == first.x && caret.y == first.y && caret.height == first.height &&
                    caret.input_position == first.input_position && caret.line_index == first.line_index);
                const auto positive = std::find_if(boxes.begin(), boxes.end(), [](const auto& box) {
                    return box.width > 0.0 && box.height > 0.0;
                });
                require(positive != boxes.end());
                hinted_source_hit hit{};
                require(interaction.generation->hit_test_source(positive->x + positive->width * 0.25,
                    positive->y + positive->height * 0.5, hit) && hit.inside &&
                    hit.bounds.x == positive->x && hit.bounds.width == positive->width && hit.line_index == positive->line_index);
                std::vector<hinted_source_rectangle> rectangles(boxes.size() + 1U);
                rectangles.back() = {101.25, 102.5, 103.75, 104.0};
                std::uint32_t written = UINT32_MAX;
                require(interaction.generation->source_selection(positive->input_start, positive->input_end,
                    std::span(rectangles).first(boxes.size()), written) && written != 0U &&
                    rectangles.back().x == 101.25 && rectangles.back().height == 104.0);
            };
            verify_precise(precise);
            require(create_hinted_paragraph_glyph_resource(precise, 1.5F,
                hinted_projection_policy::scalar_reference, hinted_outline_coverage::nonzero_vector).status == PROGPU_NATIVE_STATUS_SUCCESS);
            require(reflow_hinted_paragraph(*precise, precise->lines.front().input_start, 80.0F).status == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            const auto stable_precise = precise;
            source_metrics[1].ascent = std::numeric_limits<double>::quiet_NaN();
            require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
                request.styles, request.metrics, request.configurations, precise, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                precise == stable_precise);
            source_metrics = original_metrics;
            source_layout.maximum_width = -1.0;
            require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
                request.styles, request.metrics, request.configurations, precise, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                precise == stable_precise);
            source_metrics.fill({});
            const auto previous = rounded;
            source[1].em_size = 19.0;
            require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
                request.styles, request.metrics, request.configurations, rounded, diagnostic, source) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                rounded == previous);
            source = original_source;
            source[1].advance_policy = static_cast<hinted_source_advance_policy>(99U);
            require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
                request.styles, request.metrics, request.configurations, rounded, diagnostic, source) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                rounded == previous);
            source = original_source;
            require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout,
                request.styles, request.metrics, request.configurations, rounded, diagnostic, std::span(source).first(1U)) ==
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && rounded == previous);
            source.fill({});
            request.configurations.clear();
            progpu_native_text_context_destroy(font.context.value); font.context.value = nullptr;
            const auto reflow = reflow_hinted_paragraph(*rounded, rounded->lines.front().input_start, 80.0F);
            require(reflow.status == PROGPU_NATIVE_STATUS_SUCCESS && reflow.generation != nullptr &&
                reflow.generation->source_styles.size() == original_source.size());
            for (std::size_t i = 0U; i < original_source.size(); ++i) {
                const auto& retained = reflow.generation->source_styles[i];
                require(retained.em_size == original_source[i].em_size && retained.pixels_per_dip == original_source[i].pixels_per_dip &&
                    retained.em_policy == original_source[i].em_policy && retained.advance_policy == original_source[i].advance_policy);
            }
            require(reflow.generation->logical_owners == rounded->logical_owners);
            for (std::size_t i = 0U; i < rounded->runs.size(); ++i)
                require(reflow.generation->runs[i].generation == rounded->runs[i].generation);
            verify_writer(*reflow.generation); verify_interaction(reflow.generation);
            const double new_width = std::nextafter(80.0, 81.0);
            const auto precise_reflow = reflow_hinted_source_paragraph(*precise, precise->lines.front().input_start, new_width);
            require(precise_reflow.status == PROGPU_NATIVE_STATUS_SUCCESS && precise_reflow.generation != nullptr &&
                precise_reflow.generation->source_maximum_width == new_width &&
                precise_reflow.generation->source_maximum_width != static_cast<double>(precise_reflow.generation->layout.maximum_width));
            for (std::size_t i = 0U; i < precise->runs.size(); ++i)
                require(precise_reflow.generation->runs[i].generation == precise->runs[i].generation);
            verify_precise(precise_reflow.generation);
            require(create_hinted_paragraph_glyph_resource(precise_reflow.generation, 1.5F,
                hinted_projection_policy::scalar_reference, hinted_outline_coverage::nonzero_vector).status == PROGPU_NATIVE_STATUS_SUCCESS);
        }
    }
}

void original_pair_boundary_controls() {
    for (const auto interpreter : {font_hint_policy::truetype_35, font_hint_policy::truetype_40}) {
        for (const bool rtl : {false, true}) for (const bool source_ideal : {false, true}) {
            fixture font(true);
            const auto code_point = rtl ? 0x05D0U : static_cast<std::uint32_t>('A');
            const std::array values{code_point, code_point, code_point, code_point};
            const auto input = scalars(values);
            const std::array features{progpu_native_text_feature{0x6B65726EU, 1U, 0U, UINT32_MAX}};
            auto shaping = shape_request(input, features);
            shaping.direction = rtl ? PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT : PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
            auto layout = layout_options(); layout.direction = shaping.direction;
            const std::array styles{progpu_native_text_style_run{0U, 4U, 0U, 0.01325F, 0U, 0U, 0U, 0U, 0U, 0U, 0U}};
            const std::array metrics{progpu_native_text_style_metrics{9.25F, 2.5F}};
            const std::array source_metrics{text_source_item_metrics{std::nextafter(9.25, 10.0), 2.5}};
            const std::array source{hinted_source_style{13.25, 1.5,
                source_ideal ? hinted_source_em_policy::float_capture_nearest_half_up : hinted_source_em_policy::nearest_half_up,
                source_ideal ? hinted_source_advance_policy::source_ideal_units : hinted_source_advance_policy::physical_ties_to_even,
                source_ideal ? hinted_source_offset_policy::source_ideal_units : hinted_source_offset_policy::unchanged}};
            const std::array configurations{hinted_paragraph_style_configuration{0U, styles[0].scale,
                {20U * 64U, 20U * 64U, interpreter, 0U, 0U, {}}, 1.0F / 1.5F}};
            hinted_source_paragraph_layout source_layout{200.0, 0.0, source_metrics, true, true};
            std::shared_ptr<const hinted_paragraph_generation> original;
            progpu_native_text_paragraph_result diagnostic{};
            require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
                original, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(original->runs.size() == 1U && original->lines.size() == 1U && original->logical_glyphs.size() == 4U &&
                original->runs[0].generation->positioning != nullptr && (original->runs[0].bidi_level & 1) == (rtl ? 1 : 0));
            const auto raw = original->runs[0].generation;
            const auto& prepared = raw->positioning->prepared_glyphs;
            require(prepared.size() == 4U);
            const auto advance = prepared[0].advance_x;
            require(advance > 128 && advance % 64 == 0);
            const double single = (static_cast<double>(advance) / 64.0) / 1.5;
            const double paired = (static_cast<double>(advance - 128) / 64.0) / 1.5;
            if (source_ideal) {
                // Original source line metrics retain integral 1/300-DIP units
                // independently of the public per-glyph double advances.
                const double physical_width = static_cast<double>(3 * (advance - 128) + advance) / 64.0;
                require(original->source_lines[0].width == physical_width / 1.5);
            }
            require(original->has_source_intrinsic_widths &&
                original->source_minimum_intrinsic_width == original->source_lines[0].width &&
                original->source_maximum_intrinsic_width == original->source_lines[0].width);
            for (std::size_t i = 0U; i < 4U; ++i) {
                require(prepared[i].advance_x == advance && prepared[i].offset_x == 0 &&
                    (static_cast<std::uint32_t>(prepared[i].flags) & 1U) == 0U);
                require(original->logical_glyphs[i].advance_x == (i == 3U ? advance : advance - 128) &&
                    original->source_logical_metrics[i].advance_x == (i == 3U ? single : paired));
                if (i != 0U) require((static_cast<std::uint32_t>(original->logical_glyphs[i].flags) & 1U) != 0U);
            }
            const auto original_wire = original->logical_glyphs;
            const auto original_raw = raw->glyphs;
            source_layout.maximum_width = paired + single;
            layout.maximum_width = static_cast<float>(source_layout.maximum_width);
            std::shared_ptr<const hinted_paragraph_generation> fitted;
            require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
                fitted, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS && fitted->lines.size() == 2U);
            require(fitted->source_fitting != nullptr && fitted->source_fitting->slices.size() == 2U &&
                validate_hinted_source_fitting(*fitted, *fitted->source_fitting));
            const auto verify = [&](const std::shared_ptr<const hinted_paragraph_generation>& owner, std::uint32_t per_line) {
                require(owner->source_fitting != nullptr && validate_hinted_source_fitting(*owner, *owner->source_fitting) &&
                    owner->logical_owners == original->logical_owners && owner->source_styles[0].em_size == 13.25 &&
                    owner->source_styles[0].pixels_per_dip == 1.5 && owner->has_source_intrinsic_widths &&
                    owner->source_minimum_intrinsic_width == original->source_minimum_intrinsic_width &&
                    owner->source_maximum_intrinsic_width == original->source_maximum_intrinsic_width);
                for (std::size_t i = 0U; i < 4U; ++i) require(equal_glyph(owner->logical_glyphs[i], original_wire[i]));
                for (const auto& line : owner->source_lines) {
                    require(line.glyph_count == per_line && line.width == (per_line == 1U ? single : paired + single));
                    double pen = line.origin_x;
                    for (std::size_t p = line.glyph_start; p < line.glyph_start + line.glyph_count; ++p) {
                        const auto logical = owner->glyphs[p].glyph_index;
                        const auto& metric = owner->source_logical_metrics[logical];
                        const bool pair_first = per_line == 2U && logical % 2U == 0U;
                        require(metric.advance_x == (pair_first ? paired : single) &&
                            metric.offset_x == (pair_first ? original->source_logical_metrics[0].offset_x : 0.0) &&
                            owner->source_glyphs[p].x == pen + metric.offset_x && owner->source_glyphs[p].advance_x == metric.advance_x);
                        pen += metric.advance_x;
                    }
                }
                require(create_hinted_paragraph_interaction(owner).status == PROGPU_NATIVE_STATUS_SUCCESS &&
                    create_hinted_paragraph_glyph_resource(owner, 1.5F, hinted_projection_policy::scalar_reference,
                        hinted_outline_coverage::nonzero_vector).status == PROGPU_NATIVE_STATUS_SUCCESS);
            };
            verify(fitted, 2U);
            require(fitted->source_logical_metrics[1].advance_x != original->source_logical_metrics[1].advance_x &&
                fitted->source_logical_metrics[1].offset_x == 0.0 && original->source_logical_metrics[1].offset_x != 0.0);
            for (std::size_t i = 0U; i < raw->glyphs.size(); ++i) require(equal_glyph(raw->glyphs[i], original_raw[i]));
            hinted_source_fitting corrupt = *fitted->source_fitting;
            corrupt.metrics[1].advance_x += 1.0;
            require(!validate_hinted_source_fitting(*fitted, corrupt));
            corrupt = *fitted->source_fitting; corrupt.slice_glyph_indices[1] = UINT32_MAX;
            require(!validate_hinted_source_fitting(*fitted, corrupt));
            corrupt = *fitted->source_fitting; corrupt.lines[0].glyph_count = 3U;
            require(!validate_hinted_source_fitting(*fitted, corrupt));
            auto unsafe_recipe = std::make_shared<hinted_positioning_recipe>(*raw->positioning);
            unsafe_recipe->prepared_glyphs[1].flags = static_cast<shaping_glyph_flags>(
                static_cast<std::uint32_t>(unsafe_recipe->prepared_glyphs[1].flags) | 1U);
            auto unsafe_run = std::make_shared<hinted_shaped_run>(*raw); unsafe_run->positioning = unsafe_recipe;
            auto untouched_slice = fitted->source_fitting->slices.front().placement;
            const auto stable_slice = untouched_slice;
            require(!try_recompose_hinted_positioning(unsafe_run, 0U, 1U, untouched_slice) && untouched_slice == stable_slice);
            source_layout.allow_emergency_break = false;
            std::shared_ptr<const hinted_paragraph_generation> whole_word;
            require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
                whole_word, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS && whole_word->lines.size() == 1U &&
                whole_word->source_lines[0].width == original->source_lines[0].width);
            const std::array spaced_values{code_point, static_cast<std::uint32_t>(' '), code_point, static_cast<std::uint32_t>(' ')};
            const auto spaced_input = scalars(spaced_values);
            auto spaced_shaping = shape_request(spaced_input, features); spaced_shaping.direction = shaping.direction;
            std::shared_ptr<const hinted_paragraph_generation> spaced;
            require(try_layout_context_hinted_paragraph(font.context.value, spaced_shaping, layout, styles, metrics, configurations,
                spaced, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS && spaced->has_source_intrinsic_widths);
            require(spaced->source_minimum_intrinsic_width == paired &&
                spaced->source_maximum_intrinsic_width == paired + paired + paired &&
                spaced->source_maximum_intrinsic_width < paired + paired + paired + single);
            hinted_source_intrinsic_widths untouched_widths{123.0, 456.0};
            hinted_paragraph_generation invalid_measurement;
            invalid_measurement.has_source_geometry = true;
            invalid_measurement.styles = original->styles; invalid_measurement.source_styles = original->source_styles;
            invalid_measurement.runs = original->runs; invalid_measurement.logical_glyphs = original->logical_glyphs;
            invalid_measurement.logical_owners = original->logical_owners; invalid_measurement.breaks_after = original->breaks_after;
            invalid_measurement.source_input = original->source_input;
            invalid_measurement.source_input.back().input_index += 1U;
            require(measure_hinted_source_intrinsic_widths(invalid_measurement, untouched_widths) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                untouched_widths.minimum == 123.0 && untouched_widths.maximum == 456.0);
            auto retained_layout = source_layout;
            retained_layout.allow_emergency_break = true;
            retained_layout.preserve_whole_run_placement = true;
            std::shared_ptr<const hinted_paragraph_generation> retained;
            require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
                retained, diagnostic, source, &retained_layout) == PROGPU_NATIVE_STATUS_SUCCESS && retained->lines.size() == 2U);
            const auto verify_retained = [&](const std::shared_ptr<const hinted_paragraph_generation>& owner) {
                require(owner->source_preserve_whole_run_placement && owner->source_fitting != nullptr &&
                    owner->source_fitting->slices.empty() && validate_hinted_source_fitting(*owner, *owner->source_fitting) &&
                    owner->logical_owners == original->logical_owners && owner->has_source_intrinsic_widths &&
                    owner->source_minimum_intrinsic_width == original->source_minimum_intrinsic_width &&
                    owner->source_maximum_intrinsic_width == original->source_maximum_intrinsic_width);
                for (std::size_t i = 0U; i < 4U; ++i) {
                    const auto& m = owner->source_logical_metrics[i];
                    require(equal_glyph(owner->logical_glyphs[i], original_wire[i]) &&
                        m.advance_x == (i == 3U ? single : paired) &&
                        m.offset_x == original->source_logical_metrics[i].offset_x &&
                        owner->source_fitting->slice_indices[i] == UINT32_MAX);
                }
                for (const auto& line : owner->source_lines) {
                    double pen = line.origin_x;
                    double width = 0.0;
                    for (std::size_t i = line.glyph_start; i < line.glyph_start + line.glyph_count; ++i) {
                        const auto& m = owner->source_logical_metrics[owner->glyphs[i].glyph_index];
                        require(owner->source_glyphs[i].x == pen + m.offset_x && owner->source_glyphs[i].advance_x == m.advance_x);
                        pen += m.advance_x;
                        width += m.advance_x;
                    }
                    require(line.width == width);
                }
                require(create_hinted_paragraph_interaction(owner).status == PROGPU_NATIVE_STATUS_SUCCESS &&
                    create_hinted_paragraph_glyph_resource(owner, 1.5F, hinted_projection_policy::scalar_reference,
                        hinted_outline_coverage::nonzero_vector).status == PROGPU_NATIVE_STATUS_SUCCESS);
            };
            verify_retained(retained);
            require(retained->source_lines[0].width == paired + paired &&
                retained->source_lines[1].width == paired + single &&
                retained->source_logical_metrics[1].advance_x != fitted->source_logical_metrics[1].advance_x);
            auto contradictory = *retained->source_fitting;
            contradictory.slices = fitted->source_fitting->slices;
            require(!validate_hinted_source_fitting(*retained, contradictory));
            hinted_paragraph_generation unsafe_retained;
            unsafe_retained.has_source_geometry = true;
            unsafe_retained.source_preserve_whole_run_placement = true;
            unsafe_retained.styles = retained->styles;
            unsafe_retained.source_styles = retained->source_styles;
            unsafe_retained.runs = retained->runs;
            unsafe_retained.runs[0].generation = unsafe_run;
            unsafe_retained.logical_glyphs = retained->logical_glyphs;
            unsafe_retained.logical_owners = retained->logical_owners;
            unsafe_retained.breaks_after = retained->breaks_after;
            unsafe_retained.breaks_after[0] = text_line_break_kind::mandatory;
            const auto unsafe_fit = fit_hinted_source_paragraph(unsafe_retained, 0U, 200.0);
            require(unsafe_fit.status == PROGPU_NATIVE_STATUS_UNSUPPORTED && unsafe_fit.generation == nullptr);
            progpu_native_text_context_destroy(font.context.value); font.context.value = nullptr;
            const auto retained_narrow = reflow_hinted_source_paragraph(*retained, retained->lines.front().input_start, single);
            require(retained_narrow.status == PROGPU_NATIVE_STATUS_SUCCESS && retained_narrow.generation->lines.size() == 4U &&
                retained_narrow.generation->runs[0].generation == retained->runs[0].generation);
            verify_retained(retained_narrow.generation);
            const auto retained_suffix = reflow_hinted_source_paragraph(*retained, retained->lines[1].input_start, paired + single);
            require(retained_suffix.status == PROGPU_NATIVE_STATUS_SUCCESS && retained_suffix.generation->lines.size() == 1U &&
                retained_suffix.generation->source_fitting->first_logical_glyph == 2U &&
                retained_suffix.generation->runs[0].generation == retained->runs[0].generation);
            verify_retained(retained_suffix.generation);
            const auto narrow = reflow_hinted_source_paragraph(*fitted, fitted->lines.front().input_start, single);
            require(narrow.status == PROGPU_NATIVE_STATUS_SUCCESS && narrow.generation->lines.size() == 4U &&
                narrow.generation->runs[0].generation == fitted->runs[0].generation);
            verify(narrow.generation, 1U);
            const auto suffix = reflow_hinted_source_paragraph(*fitted, fitted->lines[1].input_start, paired + single);
            require(suffix.status == PROGPU_NATIVE_STATUS_SUCCESS && suffix.generation->lines.size() == 1U &&
                suffix.generation->source_fitting->first_logical_glyph == 2U && suffix.generation->runs[0].generation == fitted->runs[0].generation);
            verify(suffix.generation, 2U);
        }
    }
}

void source_soft_wrap_writer_controls() {
    // Original independent AB/CD observations: the opposed first run retains
    // its space, but public content width is 18 rather than the 22 advance sum.
    // The last row is a separate hard/final contract and still includes space.
    const std::array<std::uint32_t, 6U> code_points{'A', 'B', ' ', 'C', 'D', ' '};
    std::array<shaping_glyph, 6U> glyphs{};
    for (std::size_t i = 0U; i < glyphs.size(); ++i) {
        glyphs[i].glyph_id = static_cast<std::uint32_t>(i + 1U);
        glyphs[i].code_point = code_points[i]; glyphs[i].cluster = static_cast<std::int32_t>(i);
    }
    const std::array<text_source_glyph_metrics, 6U> metrics{{{9.0}, {9.0}, {4.0}, {10.0}, {9.0}, {4.0}}};
    std::array<text_source_item_metrics, 6U> items{}; items.fill({13.0, 3.0});
    const std::array<text_source_fitted_line, 2U> fitted{{{0U, 3U, 22.0, false}, {3U, 3U, 23.0, false}}};
    for (const auto paragraph : {std::int8_t{0}, std::int8_t{1}}) {
        for (const bool opposed : {false, true}) {
            const auto run_level = static_cast<std::int8_t>(opposed ? paragraph + 1 : paragraph);
            std::array<std::int8_t, 6U> levels{}; levels.fill(run_level); levels.back() = paragraph;
            for (const bool hard : {false, true}) {
                for (const bool preserve : {false, true}) {
                    std::array<text_line_break_kind, 6U> breaks{};
                    breaks[2U] = hard ? text_line_break_kind::mandatory : text_line_break_kind::opportunity;
                    std::array<positioned_text_glyph, 6U> positioned{};
                    std::array<positioned_text_line, 2U> lines{};
                    std::array<text_source_glyph_position, 6U> precise{};
                    std::array<text_source_line_metrics, 2U> line_metrics{};
                    std::array<text_visual_cluster_group, 6U> groups{};
                    std::array<std::uint32_t, 6U> indices{};
                    std::array<std::int8_t, 6U> used_levels{};
                    std::array<float, 2U> origins{};
                    text_layout_options options{}; options.scale = 1.0F; options.maximum_width = 25.0F;
                    std::uint32_t glyph_count{}, line_count{};
                    require(try_layout_source_measured_logical_shaped_text_retained(glyphs, breaks, levels, {}, paragraph,
                        options, {}, {groups, indices}, positioned, lines, glyph_count, line_count,
                        {used_levels, origins, {}}, {25.0, 0.0, metrics, items, precise, line_metrics, fitted, {}, preserve}));
                    const bool hanging = preserve && opposed && !hard;
                    require(glyph_count == 6U && line_count == 2U && line_metrics[0U].width == (hanging ? 18.0 : 22.0) &&
                        line_metrics[0U].origin_x == 0.0 && origins[0U] == 0.0F && line_metrics[1U].width == 23.0 &&
                        line_metrics[1U].top == 16.0 && line_metrics[1U].baseline_y == 29.0);
                    const auto find = [&](std::int32_t cluster) {
                        return static_cast<std::size_t>(std::find_if(precise.begin(), precise.end(),
                            [cluster](const auto& g) { return g.cluster == cluster; }) - precise.begin());
                    };
                    const auto tail = find(2), final_tail = find(5);
                    require(tail < 3U && final_tail >= 3U && final_tail < 6U && precise[tail].advance_x == 4.0 &&
                        used_levels[tail] == (preserve && !hard ? run_level : paragraph) && used_levels[final_tail] == paragraph);
                    if (hanging) {
                        require(precise[tail].x == (paragraph == 0 ? -4.0 : 18.0));
                        require(precise[find(0)].x == (paragraph == 0 ? 9.0 : 0.0) &&
                            precise[find(1)].x == (paragraph == 0 ? 0.0 : 9.0));
                    }
                    for (std::size_t i = 0U; i < precise.size(); ++i)
                        require(positioned[i].x == static_cast<float>(precise[i].x) &&
                            positioned[i].advance_x == static_cast<float>(precise[i].advance_x));
                    if (hanging && paragraph == 0) {
                        auto mixed = glyphs; mixed[1U].code_point = ' ';
                        auto mixed_levels = levels; mixed_levels[1U] = 3;
                        require(!try_layout_source_measured_logical_shaped_text_retained(mixed, breaks, mixed_levels, {}, paragraph,
                            options, {}, {groups, indices}, positioned, lines, glyph_count, line_count,
                            {used_levels, origins, {}}, {25.0, 0.0, metrics, items, precise, line_metrics, fitted, {}, true}) &&
                            glyph_count == 0U && line_count == 0U); // Equal parity is not one original run.
                        auto negative = metrics; negative[2U].advance_x = -4.0;
                        auto negative_fit = fitted; negative_fit[0U].width = 14.0;
                        require(!try_layout_source_measured_logical_shaped_text_retained(glyphs, breaks, levels, {}, paragraph,
                            options, {}, {groups, indices}, positioned, lines, glyph_count, line_count,
                            {used_levels, origins, {}}, {25.0, 0.0, negative, items, precise, line_metrics, negative_fit, {}, true}) &&
                            glyph_count == 0U && line_count == 0U);
                    }
                }
            }
        }
    }
    require(source_soft_wrap_space_start(glyphs) == 5U);
    auto mixed_cluster = glyphs; mixed_cluster[5U].cluster = mixed_cluster[4U].cluster;
    require(source_soft_wrap_space_start(mixed_cluster) == mixed_cluster.size());
    auto other_space = glyphs; other_space.back().code_point = 0xA0U;
    require(source_soft_wrap_space_start(other_space) == other_space.size());
    other_space.back().code_point = 0x2002U;
    require(source_soft_wrap_space_start(other_space) == other_space.size());
}

void source_soft_wrap_fitting_controls() {
    for (const auto interpreter : {font_hint_policy::truetype_35, font_hint_policy::truetype_40}) {
        for (const bool hebrew : {false, true}) {
            fixture font(true);
            const std::uint32_t letter = hebrew ? 0x05D0U : std::uint32_t{'A'};
            const std::array<std::uint32_t, 9U> values{letter, letter, ' ', letter, letter, ' ', ' ', ' ', letter};
            const auto input = scalars(values);
            auto shaping = shape_request(input);
            shaping.direction = hebrew ? PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT : PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT;
            auto layout = layout_options(); layout.direction = shaping.direction;
            const std::array styles{progpu_native_text_style_run{0U, 9U, 0U, 0.013F, 0U, 0U, 0U, 0U, 0U, 0U, 0U}};
            const std::array metrics{progpu_native_text_style_metrics{10.0F, 3.0F}};
            const std::array source_metrics{text_source_item_metrics{10.0, 3.0}};
            const std::array source{hinted_source_style{13.0, 1.0, hinted_source_em_policy::exact_26_6,
                hinted_source_advance_policy::unchanged, hinted_source_offset_policy::unchanged}};
            const std::array configurations{hinted_paragraph_style_configuration{0U, styles[0].scale,
                {832U, 832U, interpreter, 0U, 0U, {}}, 1.0F}};
            hinted_source_paragraph_layout source_layout{200.0, 0.0, source_metrics, true, true, true, true};
            std::shared_ptr<const hinted_paragraph_generation> wide;
            progpu_native_text_paragraph_result diagnostic{};
            require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
                wide, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS && wide->logical_glyphs.size() == 9U);
            // Original Microsoft lines retain the first separator even when its
            // advance exceeds the available width (for example TAR at width 25:
            // content 24, separator 4). Later separators still require a fit.
            const double first_content = wide->source_logical_metrics[0U].advance_x +
                wide->source_logical_metrics[1U].advance_x;
            const double first_extent = first_content + wide->source_logical_metrics[2U].advance_x;
            require(first_extent > first_content);
            const auto hanging = reflow_hinted_source_paragraph(*wide, wide->lines[0U].input_start, first_content);
            require(hanging.status == PROGPU_NATIVE_STATUS_SUCCESS && hanging.generation->lines.size() >= 2U &&
                hanging.generation->lines[0U].glyph_count == 3U && hanging.generation->lines[1U].glyph_count == 3U &&
                hanging.generation->source_lines[0U].width == first_content &&
                hanging.generation->source_fitting->lines[0U].width == first_extent &&
                validate_hinted_source_fitting(*hanging.generation, *hanging.generation->source_fitting));
            double width = 0.0, content = 0.0;
            for (std::size_t i = 0U; i < 7U; ++i) {
                width += wide->source_logical_metrics[i].advance_x;
                if (i < 5U) content += wide->source_logical_metrics[i].advance_x;
            }
            require(wide->source_logical_metrics[7U].advance_x > 0.0);
            source_layout.maximum_width = width;
            layout.maximum_width = static_cast<float>(width);
            std::shared_ptr<const hinted_paragraph_generation> narrow, canonical;
            require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
                narrow, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(narrow->lines.size() == 2U && narrow->lines[0U].glyph_count == 7U &&
                narrow->source_lines[0U].width == content && narrow->source_fitting->lines[0U].width == width &&
                narrow->source_preserve_soft_wrap_space_geometry && validate_hinted_source_fitting(*narrow, *narrow->source_fitting));
            source_layout.preserve_soft_wrap_space_geometry = false;
            require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
                canonical, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS && canonical->lines[0U].glyph_count == 8U);
            progpu_native_text_context_destroy(font.context.value); font.context.value = nullptr;
            const auto reflow = reflow_hinted_source_paragraph(*wide, wide->lines[0U].input_start, width);
            require(reflow.status == PROGPU_NATIVE_STATUS_SUCCESS && reflow.generation->source_preserve_soft_wrap_space_geometry &&
                reflow.generation->lines[0U].glyph_count == 7U && reflow.generation->source_lines[0U].width == content &&
                reflow.generation->runs[0U].generation == wide->runs[0U].generation);
            for (std::size_t i = 0U; i < wide->logical_glyphs.size(); ++i)
                require(equal_glyph(reflow.generation->logical_glyphs[i], wide->logical_glyphs[i]) &&
                    reflow.generation->logical_owners[i] == wide->logical_owners[i]);
            require(create_hinted_paragraph_interaction(reflow.generation).status == PROGPU_NATIVE_STATUS_SUCCESS &&
                create_hinted_paragraph_glyph_resource(reflow.generation, 1.0F, hinted_projection_policy::scalar_reference,
                    hinted_outline_coverage::nonzero_vector).status == PROGPU_NATIVE_STATUS_SUCCESS);
        }
    }
}

void original_source_line_width_controls() {
    for (const auto interpreter : {font_hint_policy::truetype_35, font_hint_policy::truetype_40}) {
        fixture font(true);
        const std::array<std::uint32_t, 6U> values{'A', 'A', 'A', 'A', 'A', 'A'};
        const auto input = scalars(values);
        const std::array features{progpu_native_text_feature{0x6B65726EU, 1U, 0U, UINT32_MAX}};
        auto shaping = shape_request(input, features);
        auto layout = layout_options();
        const std::array styles{progpu_native_text_style_run{0U, 6U, 0U, 0.01325F, 0U, 0U, 0U, 0U, 0U, 0U, 0U}};
        const std::array metrics{progpu_native_text_style_metrics{9.25F, 2.5F}};
        const std::array source_metrics{text_source_item_metrics{9.25, 2.5}};
        const std::array source{hinted_source_style{13.25, 1.5, hinted_source_em_policy::float_capture_nearest_half_up,
            hinted_source_advance_policy::source_ideal_units, hinted_source_offset_policy::source_ideal_units}};
        const std::array configurations{hinted_paragraph_style_configuration{0U, styles[0].scale,
            {20U * 64U, 20U * 64U, interpreter, 0U, 0U, {}}, 1.0F / 1.5F}};
        hinted_source_paragraph_layout source_layout{200.0, 0.0, source_metrics, true, true, true};
        std::shared_ptr<const hinted_paragraph_generation> original;
        progpu_native_text_paragraph_result diagnostic{};
        require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
            original, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS);
        require(original->lines.size() == 1U && original->logical_glyphs.size() == values.size());
        // Six original fixture advances are 8,8,8,8,8,10 physical pixels.
        // The independently observed source line metric converts its integer
        // extent once; sequential public-double summation loses one ULP here.
        require(original->runs[0].generation->positioning->prepared_glyphs[0].advance_x == 640);
        require(original->source_lines[0].width == 50.0 / 1.5);
        require(original->source_minimum_intrinsic_width == 50.0 / 1.5 &&
            original->source_maximum_intrinsic_width == 50.0 / 1.5);
        const auto measured = original->source_lines[0].width;
        const auto equal_width = reflow_hinted_source_paragraph(*original, 9, measured);
        require(equal_width.status == PROGPU_NATIVE_STATUS_SUCCESS && equal_width.generation->lines.size() == 1U &&
            equal_width.generation->source_lines[0].width == measured);
        const auto below_width = reflow_hinted_source_paragraph(*original, 9, std::nextafter(measured, 0.0));
        require(below_width.status == PROGPU_NATIVE_STATUS_SUCCESS && below_width.generation->lines.size() == 2U &&
            below_width.generation->lines[0].glyph_count == 5U && below_width.generation->lines[1].glyph_count == 1U &&
            below_width.generation->source_lines[0].width == 40.0 / 1.5 &&
            below_width.generation->source_lines[1].width == 10.0 / 1.5);
        for (const auto& generation : {equal_width.generation, below_width.generation}) {
            require(generation->runs[0].generation == original->runs[0].generation &&
                generation->source_fitting->slices.empty() &&
                generation->source_minimum_intrinsic_width == measured && generation->source_maximum_intrinsic_width == measured);
            for (std::size_t i = 0U; i < values.size(); ++i) {
                require(equal_glyph(generation->logical_glyphs[i], original->logical_glyphs[i]) &&
                    generation->source_logical_metrics[i].advance_x == original->source_logical_metrics[i].advance_x);
            }
        }
        auto invalid = *original->source_fitting;
        invalid.width_policy.pixels_per_dip = std::nextafter(1.5, 2.0);
        require(!validate_hinted_source_fitting(*original, invalid));
        invalid = *original->source_fitting;
        invalid.lines[0].width = std::nextafter(measured, 0.0);
        require(!validate_hinted_source_fitting(*original, invalid));
    }
}

void original_mark_boundary_controls() {
    for (const auto interpreter : {font_hint_policy::truetype_35, font_hint_policy::truetype_40}) {
        fixture font(true, true);
        const std::array<std::uint32_t, 8U> values{0x05D0U, 0x05B0U, 0x05D0U, 0x05D0U,
            0x05D0U, 0x05D0U, 0x05D0U, 0x05B0U};
        const auto input = scalars(values);
        const std::array features{progpu_native_text_feature{0x6B65726EU, 1U, 0U, UINT32_MAX}};
        auto shaping = shape_request(input, features);
        shaping.direction = PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT;
        auto layout = layout_options(); layout.direction = shaping.direction;
        const std::array styles{progpu_native_text_style_run{0U, 8U, 0U, 0.02F, 0U, 0U, 0U, 0U, 0U, 0U, 0U}};
        const std::array metrics{progpu_native_text_style_metrics{15.0F, 5.0F}};
        const std::array source_metrics{text_source_item_metrics{15.0, 5.0}};
        const std::array source{hinted_source_style{20.0, 1.0,
            hinted_source_em_policy::exact_26_6, hinted_source_advance_policy::unchanged}};
        const std::array configurations{hinted_paragraph_style_configuration{0U, styles[0].scale,
            {20U * 64U, 20U * 64U, interpreter, 0U, 0U, {}}, 1.0F}};
        hinted_source_paragraph_layout source_layout{200.0, 0.0, source_metrics, true, true, true};
        progpu_native_text_paragraph_result diagnostic{};
        std::shared_ptr<const hinted_paragraph_generation> original;
        require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
            original, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS);
        require(original->runs.size() == 1U && original->lines.size() == 1U && original->logical_glyphs.size() == 8U &&
            original->runs[0].generation->positioning == nullptr);
        const auto raw = original->runs[0].generation;
        const auto original_raw = raw->glyphs;
        const auto original_wire = original->logical_glyphs;
        require(original_wire[3].cluster != original_wire[4].cluster &&
            (static_cast<std::uint32_t>(original_wire[4].flags) & 1U) != 0U);
        source_layout.maximum_width = 0.0;
        for (std::size_t i = 0U; i < 4U; ++i) source_layout.maximum_width += original->source_logical_metrics[i].advance_x;
        double tail_width = 0.0;
        for (std::size_t i = 4U; i < 8U; ++i) tail_width += original->source_logical_metrics[i].advance_x;
        source_layout.maximum_width = std::max(source_layout.maximum_width, tail_width);
        require(source_layout.maximum_width > 0.0);
        layout.maximum_width = static_cast<float>(source_layout.maximum_width);
        std::shared_ptr<const hinted_paragraph_generation> fitted;
        require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
            fitted, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_SUCCESS);
        require(fitted->source_fitting != nullptr && fitted->source_fitting->slices.empty() &&
            fitted->lines.size() == 2U && fitted->lines[0].glyph_count == 4U && fitted->lines[1].glyph_count == 4U &&
            validate_hinted_source_fitting(*fitted, *fitted->source_fitting));
        for (std::size_t i = 0U; i < original_wire.size(); ++i) {
            require(equal_glyph(fitted->logical_glyphs[i], original_wire[i]) && equal_glyph(raw->glyphs[i], original_raw[i]));
            require(fitted->source_logical_metrics[i].advance_x == original->source_logical_metrics[i].advance_x &&
                fitted->source_logical_metrics[i].offset_x == original->source_logical_metrics[i].offset_x &&
                fitted->source_logical_metrics[i].offset_y == original->source_logical_metrics[i].offset_y);
        }
        // A retained boundary does not grant independent mark recomposition.
        std::shared_ptr<const hinted_positioned_slice> slice;
        require(!try_recompose_hinted_positioning(raw, 0U, 4U, slice) && slice == nullptr);
        source_layout.preserve_whole_run_placement = false;
        auto untouched = original;
        require(try_layout_context_hinted_paragraph(font.context.value, shaping, layout, styles, metrics, configurations,
            untouched, diagnostic, source, &source_layout) == PROGPU_NATIVE_STATUS_UNSUPPORTED && untouched == original);
        progpu_native_text_context_destroy(font.context.value); font.context.value = nullptr;
        const auto suffix = reflow_hinted_source_paragraph(*fitted, fitted->lines[1].input_start, source_layout.maximum_width);
        require(suffix.status == PROGPU_NATIVE_STATUS_SUCCESS && suffix.generation->lines.size() == 1U &&
            suffix.generation->runs[0].generation == fitted->runs[0].generation &&
            suffix.generation->source_fitting->slices.empty());
    }
}

void l1_and_rtl_origin_controls() {
    fixture font;
    for (const bool source_bidi : {false, true}) {
        for (const bool rtl : {false, true}) {
            paragraph_request request(font_hint_policy::truetype_40, source_bidi);
            const std::array<std::uint32_t, 6U> values{'A', 0x0627U, ' ', '1', ' ', 0x0627U};
            request.input = scalars(values); request.styles[0].scalar_count = 1U;
            request.styles[1].scalar_start = 1U; request.styles[1].scalar_count = 5U; request.refresh();
            request.shaping.direction = request.layout.direction = rtl ? PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT :
                PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
            const auto unwrapped = produce(font, request);
            require(unwrapped->logical_glyphs.size() == values.size());
            float prefix = 0.0F;
            for (std::size_t index = 0U; index < 5U; ++index)
                prefix += static_cast<float>(unwrapped->logical_glyphs[index].advance_x) * unwrapped->glyph_scales[index];
            const float last = static_cast<float>(unwrapped->logical_glyphs.back().advance_x) * unwrapped->glyph_scales.back();
            require(last > 0.0F && unwrapped->logical_glyphs[4].code_point == ' ' && unwrapped->logical_bidi_levels[4] == 1);
            request.layout.maximum_width = prefix + last * 0.5F;
            request.layout.alignment = rtl ? PROGPU_NATIVE_TEXT_ALIGNMENT_JUSTIFY : PROGPU_NATIVE_TEXT_ALIGNMENT_LEFT;
            const auto wrapped = produce(font, request);
            require(wrapped->lines.size() == 2U && wrapped->lines[0].glyph_count == 5U);
            verify_writer(*wrapped); verify_interaction(wrapped);
            const auto space = std::find_if(wrapped->glyphs.begin(), wrapped->glyphs.end(),
                [](const auto& glyph) { return glyph.glyph_index == 4U; });
            require(space != wrapped->glyphs.end());
            const auto position = static_cast<std::size_t>(space - wrapped->glyphs.begin());
            require(wrapped->logical_bidi_levels[4] == 1 && wrapped->bidi_levels[position] == (rtl ? 1 : 0));
            if (rtl) {
                const float trailing = static_cast<float>(wrapped->logical_glyphs[4].advance_x) * wrapped->glyph_scales[4];
                require(trailing > 0.0F && wrapped->line_origins[0] == -trailing &&
                    (wrapped->lines[0].flags & static_cast<std::uint8_t>(positioned_text_line_flags::right_to_left_justified)) != 0U);
            } else require(wrapped->line_origins[0] == 0.0F);
        }
    }
}

void mutation_and_retirement_controls() {
    std::shared_ptr<const hinted_paragraph_generation> paragraph;
    hinted_paragraph_interaction_result interaction;
    std::weak_ptr<const hinted_paragraph_generation> weak_paragraph;
    std::weak_ptr<const hinted_shaped_run> weak_run;
    std::weak_ptr<const owned_font_source> weak_font;
    {
        fixture font;
        paragraph_request request(font_hint_policy::truetype_35, true);
        std::array<progpu_native_text_scalar, 1U> pre{{{'A', 2U, 2U, 0U, 0U, 0U}}}, post{{{'A', 101U, 2U, 0U, 0U, 0U}}};
        request.shaping.pre_context = pre.data(); request.shaping.pre_context_count = 1U;
        request.shaping.post_context = post.data(); request.shaping.post_context_count = 1U;
        paragraph = produce(font, request);
        interaction = create_hinted_paragraph_interaction(paragraph);
        require(interaction.status == PROGPU_NATIVE_STATUS_SUCCESS);
        weak_paragraph = paragraph; weak_run = paragraph->runs.front().generation; weak_font = paragraph->font_sources.front();
        const auto source_before = paragraph->source_input;
        const auto glyphs_before = paragraph->glyphs;
        const auto styles_before = paragraph->styles;
        require(paragraph->shaping.pre_context == paragraph->pre_context.data() && paragraph->shaping.post_context == paragraph->post_context.data() &&
            paragraph->source_input.data() != request.input.data() && paragraph->features.data() != request.features.data());
        std::fill(request.input.begin(), request.input.end(), progpu_native_text_scalar{});
        std::fill(request.features.begin(), request.features.end(), progpu_native_text_feature{});
        std::fill(request.styles.begin(), request.styles.end(), progpu_native_text_style_run{});
        std::fill(request.metrics.begin(), request.metrics.end(), progpu_native_text_style_metrics{});
        std::fill(request.configurations.begin(), request.configurations.end(), hinted_paragraph_style_configuration{});
        request.layout.maximum_width = -1.0F; pre.fill({}); post.fill({});
        std::fill(font.bytes.begin(), font.bytes.end(), std::byte{});
        progpu_native_text_context_destroy(font.context.value); font.context.value = nullptr;
        require(std::memcmp(paragraph->source_input.data(), source_before.data(), source_before.size() * sizeof(source_before[0])) == 0 &&
            std::memcmp(paragraph->glyphs.data(), glyphs_before.data(), glyphs_before.size() * sizeof(glyphs_before[0])) == 0 &&
            std::memcmp(paragraph->styles.data(), styles_before.data(), styles_before.size() * sizeof(styles_before[0])) == 0 &&
            paragraph->source_metrics[0].ascent == 5.5F && paragraph->source_metrics[1].descent == 2.5F &&
            paragraph->device_styles[0].policy == font_hint_policy::truetype_35 && paragraph->pre_context[0].code_point == 'A' &&
            paragraph->post_context[0].input_index == 101U &&
            std::ranges::equal(paragraph->font_sources.front()->bytes, progpu::native::tests::make_hinted_shape_font()));
        verify_writer(*paragraph); verify_interaction(paragraph);
    }
    paragraph.reset();
    require(!weak_paragraph.expired() && !weak_run.expired() && !weak_font.expired() && !interaction.generation->carets().empty());
    interaction.generation.reset();
    require(weak_paragraph.expired() && weak_run.expired() && weak_font.expired());
}

void atomic_failure_and_alias_controls() {
    fixture font;
    paragraph_request valid(font_hint_policy::truetype_40, true);
    auto result = produce(font, valid);
    const auto previous = result;
    const auto old_positions = result->glyphs;
    const auto reject = [&](paragraph_request& request) {
        progpu_native_text_paragraph_result diagnostic{}; diagnostic.struct_size = sizeof(diagnostic);
        require(try_layout_context_hinted_paragraph(font.context.value, request.shaping, request.layout, request.styles,
            request.metrics, request.configurations, result, diagnostic) != PROGPU_NATIVE_STATUS_SUCCESS && result == previous &&
            std::memcmp(result->glyphs.data(), old_positions.data(), old_positions.size() * sizeof(old_positions[0])) == 0);
    };
    for (unsigned int invalid = 0U; invalid < 15U; ++invalid) {
        paragraph_request request(font_hint_policy::truetype_40, true);
        if (invalid == 0U) request.configurations[1].font_index = 0U;
        if (invalid == 1U) request.configurations[1].source_scale = std::nextafter(request.styles[1].scale, 1.0F);
        if (invalid == 2U) request.configurations[1].logical_units_per_physical_pixel = 0.0F;
        if (invalid == 3U) request.configurations[1].logical_units_per_physical_pixel = std::numeric_limits<float>::denorm_min();
        if (invalid == 4U) request.configurations[1].hinting.x_phase_26_6 = 64U;
        if (invalid == 5U) request.configurations[1].hinting.policy = static_cast<font_hint_policy>(99U);
        if (invalid == 6U) request.metrics[1].ascent = std::numeric_limits<float>::quiet_NaN();
        if (invalid == 7U) request.metrics.pop_back();
        if (invalid == 8U) request.input[1].input_index = request.input[0].input_index;
        if (invalid == 9U) request.input.back().input_index = INT32_MAX;
        if (invalid == 10U) request.layout.trimming = PROGPU_NATIVE_TEXT_TRIMMING_CHARACTER_ELLIPSIS;
        if (invalid == 11U) request.shaping.direction = PROGPU_NATIVE_TEXT_DIRECTION_TOP_TO_BOTTOM;
        if (invalid == 12U) request.input[3].code_point = 9U;
        if (invalid == 13U) request.input[3].code_point = 0xFFFCU;
        if (invalid == 14U) request.layout.direction = PROGPU_NATIVE_TEXT_DIRECTION_TOP_TO_BOTTOM;
        // Mutating records does not invalidate their stable vector pointers.
        reject(request);
    }
    // The original styled entrypoint still admits its own synthetic trimming
    // and tab/object scalar input; this new seam adds no default policy change.
    for (const auto value : {std::uint32_t{9U}, std::uint32_t{0xFFFCU}}) {
        paragraph_request request(font_hint_policy::truetype_40, false);
        request.input[3].code_point = value;
        request.layout.trimming = PROGPU_NATIVE_TEXT_TRIMMING_CHARACTER_ELLIPSIS;
        progpu_native_text_paragraph_requirements required{}; required.struct_size = sizeof(required);
        require(progpu_native_text_context_get_styled_paragraph_requirements(font.context.value, &request.shaping,
            &request.layout, request.styles.data(), static_cast<std::uint32_t>(request.styles.size()), &required) == PROGPU_NATIVE_STATUS_SUCCESS);
    }
    for (const bool source_bidi : {false, true}) {
        for (const auto symbol : {std::uint32_t{'\n'}, std::uint32_t{'\r'}, std::uint32_t{9U}, std::uint32_t{0xFFFCU}}) {
            paragraph_request request(font_hint_policy::truetype_40, source_bidi);
            const std::array<std::uint32_t, 3U> values{'A', '%', 'B'};
            request.input = scalars(values); request.styles[0].scalar_count = 1U;
            request.styles[1].scalar_start = 1U; request.styles[1].scalar_count = 2U;
            for (auto& style : request.styles) style.percent = symbol;
            request.refresh();
            if (symbol == 9U || symbol == 0xFFFCU) { reject(request); continue; }
            const auto mapped = produce(font, request);
            require(mapped->source_input[1].code_point == '%' && mapped->shaping_input[1].code_point == symbol &&
                mapped->source_input[1].input_index == mapped->shaping_input[1].input_index &&
                mapped->source_input[1].input_length == mapped->shaping_input[1].input_length);
            verify_source_ends(*mapped); verify_writer(*mapped);
        }
    }
    const auto alias_reject = [&](progpu_native_text_paragraph_result* diagnostic) {
        std::array<std::byte, sizeof(progpu_native_text_paragraph_result)> saved{};
        std::memcpy(saved.data(), diagnostic, saved.size());
        require(try_layout_context_hinted_paragraph(font.context.value, valid.shaping, valid.layout, valid.styles,
            valid.metrics, valid.configurations, result, *diagnostic) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && result == previous &&
            std::memcmp(saved.data(), diagnostic, saved.size()) == 0);
    };
    alias_reject(reinterpret_cast<progpu_native_text_paragraph_result*>(valid.input.data()));
    alias_reject(reinterpret_cast<progpu_native_text_paragraph_result*>(valid.styles.data()));
    alias_reject(reinterpret_cast<progpu_native_text_paragraph_result*>(valid.configurations.data()));
    alias_reject(const_cast<progpu_native_text_paragraph_result*>(&previous->paragraph_result));
    alias_reject(reinterpret_cast<progpu_native_text_paragraph_result*>(const_cast<shaping_glyph*>(previous->logical_glyphs.data())));
    alias_reject(reinterpret_cast<progpu_native_text_paragraph_result*>(const_cast<std::byte*>(previous->font_sources[0]->bytes.data())));
    progpu_native_text_paragraph_result separate_diagnostic{};
    require(hinted_paragraph_publication_disjoint(&result, &separate_diagnostic));
    // The diagnostic object is larger than shared_ptr. Check the same actual
    // publication guard with pointers: binding such a reference already fails
    // UBSan in the caller, before the callee can reject the overlap.
    require(!hinted_paragraph_publication_disjoint(&result,
        reinterpret_cast<const progpu_native_text_paragraph_result*>(&result)) && result == previous);

    // Raw old-output capacity fixture owns actual shared runs, but does not
    // pretend its default shaping request is a copied source generation.
    auto capacity = unpack_interaction_fixture(*previous);
    capacity->shaping_input = previous->shaping_input;
    const auto used = capacity->shaping_input.size();
    capacity->shaping_input.resize(used + 16U);
    capacity->shaping_input.resize(capacity->shaping_input.capacity());
    for (std::size_t index = used; index < capacity->shaping_input.size(); ++index)
        capacity->shaping_input[index] = {static_cast<std::uint32_t>(sizeof(progpu_native_text_paragraph_result)), 71U, 1U};
    capacity->shaping_input.resize(used);
    std::shared_ptr<const hinted_paragraph_generation> capacity_result = capacity;
    auto* spare = reinterpret_cast<progpu_native_text_paragraph_result*>(capacity->shaping_input.data() + used);
    std::vector<std::byte> live_before(used * sizeof(unicode_scalar));
    std::memcpy(live_before.data(), capacity->shaping_input.data(), live_before.size());
    // The spare range is address-only: shrinking the vector ends those object
    // lifetimes and ASan poisons it. A fixture memcpy would itself be invalid.
    // The production guard must reject before touching any of that range.
    require(try_layout_context_hinted_paragraph(font.context.value, valid.shaping, valid.layout, valid.styles, valid.metrics,
        valid.configurations, capacity_result, *spare) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && capacity_result == capacity &&
        capacity->shaping_input.size() == used &&
        std::memcmp(live_before.data(), capacity->shaping_input.data(), live_before.size()) == 0);
    std::array<std::int32_t, 32U> axes{};
    axes[0] = static_cast<std::int32_t>(sizeof(progpu_native_text_paragraph_result));
    valid.configurations[1].hinting.variation_coordinates_16_16 = axes;
    alias_reject(reinterpret_cast<progpu_native_text_paragraph_result*>(axes.data()));
    valid.configurations[1].hinting.variation_coordinates_16_16 = {};

    struct diagnostic_tail final {
        progpu_native_text_paragraph_result value{};
        std::array<std::uint32_t, 4U> tail{71U, 73U, 79U, 83U};
    } diagnostic;
    diagnostic.value.struct_size = sizeof(diagnostic.value);
    const auto saved_tail = diagnostic.tail;
    valid.input.push_back({UINT32_MAX, UINT32_MAX, 0U, 0U, 0U, UINT32_MAX});
    valid.refresh(); --valid.shaping.input_count; // Declared used input, with an invalid untouched caller tail.
    const auto input_tail = valid.input.back();
    require(try_layout_context_hinted_paragraph(font.context.value, valid.shaping, valid.layout, valid.styles, valid.metrics,
        valid.configurations, result, diagnostic.value) == PROGPU_NATIVE_STATUS_SUCCESS && diagnostic.tail == saved_tail &&
        std::memcmp(&valid.input.back(), &input_tail, sizeof(input_tail)) == 0 && result->source_input.size() + 1U == valid.input.size());
    const auto tail_success = result;
    valid.configurations[1].font_index = 0U;
    require(try_layout_context_hinted_paragraph(font.context.value, valid.shaping, valid.layout, valid.styles, valid.metrics,
        valid.configurations, result, diagnostic.value) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && result == tail_success && diagnostic.tail == saved_tail &&
        std::memcmp(&valid.input.back(), &input_tail, sizeof(input_tail)) == 0);
    const auto empty_shape = shape_request({});
    const auto empty_layout = layout_options();
    std::shared_ptr<const hinted_paragraph_generation> empty;
    require(try_layout_context_hinted_paragraph(font.context.value, empty_shape, empty_layout, {}, {}, {}, empty,
        diagnostic.value) == PROGPU_NATIVE_STATUS_SUCCESS && empty != nullptr && empty->source_input.empty() &&
        empty->logical_glyphs.empty() && empty->glyphs.empty() && empty->lines.empty() && diagnostic.tail == saved_tail);
    const auto empty_interaction = create_hinted_paragraph_interaction(empty);
    require(empty_interaction.status == PROGPU_NATIVE_STATUS_SUCCESS && empty_interaction.generation->boxes().empty() &&
        empty_interaction.generation->carets().empty()); // no manufactured empty row/stop
}
#endif
} // namespace

int main() {
    try {
#if defined(PROGPU_NATIVE_FONT_HINTING)
        actual_paragraph_controls(); original_source_policy_controls(); original_pair_boundary_controls();
        original_source_line_width_controls();
        source_soft_wrap_writer_controls(); source_soft_wrap_fitting_controls();
        original_mark_boundary_controls(); l1_and_rtl_origin_controls();
        mutation_and_retirement_controls(); atomic_failure_and_alias_controls();
#else
        const auto bytes = progpu::native::tests::make_hinted_shape_font();
        progpu_native_text_context* context = nullptr;
        require(progpu_native_text_context_create(PROGPU_NATIVE_ABI_VERSION,
            reinterpret_cast<const std::uint8_t*>(bytes.data()), bytes.size(), 0U, nullptr, 0U, &context) == PROGPU_NATIVE_STATUS_SUCCESS);
        progpu_native_text_shape_request shaping{}; shaping.struct_size = sizeof(shaping); shaping.abi_version = PROGPU_NATIVE_ABI_VERSION;
        progpu_native_text_layout_options layout{}; layout.struct_size = sizeof(layout); layout.scale = 1.0F;
        std::shared_ptr<const hinted_paragraph_generation> result;
        progpu_native_text_paragraph_result diagnostic{}; diagnostic.struct_size = sizeof(diagnostic);
        const auto status = try_layout_context_hinted_paragraph(context, shaping, layout, {}, {}, {}, result, diagnostic);
        progpu_native_text_context_destroy(context);
        require(status == PROGPU_NATIVE_STATUS_UNSUPPORTED && result == nullptr);
#endif
        std::cout << "retained hinted paragraph CPU controls passed\n"; return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n'; return 1;
    }
}
