#include "progpu_native.h"
#include "progpu_native_text_flow.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <limits>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

namespace {

void require(bool condition) {
    if (!condition) throw std::runtime_error("native text interop assertion failed");
}

std::vector<std::uint8_t> read_file(const char* path) {
    std::ifstream stream(path, std::ios::binary);
    require(stream.good());
    return std::vector<std::uint8_t>(
        std::istreambuf_iterator<char>(stream),
        std::istreambuf_iterator<char>());
}

std::vector<std::uint8_t> read_font() {
    return read_file(PROGPU_NATIVE_TEST_INTER_FONT);
}

std::vector<progpu_native_text_scalar> ascii_scalars(std::string_view text) {
    std::vector<progpu_native_text_scalar> result;
    result.reserve(text.size());
    for (std::uint32_t index = 0U; index < text.size(); ++index) {
        result.push_back(progpu_native_text_scalar{
            static_cast<std::uint8_t>(text[index]), index, 1U, 0U, 0U, 0U});
    }
    return result;
}

void language_tags_use_the_native_open_type_resolver() {
    std::uint32_t language = 0U;
    require(progpu_native_text_resolve_language_tag(
                "pl", 2U, &language) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(language == 0x504C4B20U);
    require(progpu_native_text_resolve_language_tag(
                "ZH_hAnT-HK", 10U, &language) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(language == 0x5A484820U);
    require(progpu_native_text_resolve_language_tag(
                "unknown", 7U, &language) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(language == 0x64666C74U);
    require(progpu_native_text_resolve_language_tag(
                nullptr, 0U, &language) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(language == 0x64666C74U);
    require(progpu_native_text_resolve_language_tag(
                nullptr, 1U, &language) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(progpu_native_text_resolve_language_tag(
                "pl", 2U, nullptr) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    const char oversized[256]{};
    require(progpu_native_text_resolve_language_tag(
                oversized, sizeof(oversized), &language) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
}

void bulk_shape_is_deterministic_and_caller_owned() {
    const auto font = read_font();
    const auto input = ascii_scalars("AVATAR office 1/2");
    const progpu_native_text_shape_request request{
        sizeof(progpu_native_text_shape_request),
        PROGPU_NATIVE_ABI_VERSION,
        font.data(),
        font.size(),
        0U,
        PROGPU_NATIVE_TEXT_SHAPE_ZERO_MARK_ADVANCES,
        input.data(),
        static_cast<std::uint32_t>(input.size()),
        nullptr,
        0U,
        nullptr,
        0U,
        nullptr,
        0U,
        nullptr,
        0U,
        nullptr,
        0U,
        0U,
        0U,
        PROGPU_NATIVE_TEXT_DIRECTION_UNSPECIFIED,
        PROGPU_NATIVE_TEXT_CLUSTER_MONOTONE_GRAPHEMES,
        0U,
        1U,
        0U,
        0U};
    progpu_native_text_line_break_requirements break_requirements{};
    break_requirements.struct_size = sizeof(break_requirements);
    require(progpu_native_text_get_line_break_requirements(
                input.data(),
                static_cast<std::uint32_t>(input.size()),
                &break_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(break_requirements.break_capacity == input.size() &&
        break_requirements.scratch_alignment == 1U &&
        break_requirements.scratch_bytes != 0U);
    std::vector<std::uint8_t> resolved_breaks(
        break_requirements.break_capacity);
    std::vector<std::uint8_t> break_scratch(
        static_cast<std::size_t>(break_requirements.scratch_bytes));
    progpu_native_text_line_break_result break_result{};
    break_result.struct_size = sizeof(break_result);
    require(progpu_native_text_resolve_line_breaks(
                input.data(),
                static_cast<std::uint32_t>(input.size()),
                resolved_breaks.data(),
                static_cast<std::uint32_t>(resolved_breaks.size()),
                break_scratch.data(),
                break_scratch.size(),
                &break_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(break_result.break_count == input.size() &&
        break_result.error_code == 0U &&
        resolved_breaks[0U] == PROGPU_NATIVE_TEXT_LINE_BREAK_PROHIBITED &&
        resolved_breaks[6U] == PROGPU_NATIVE_TEXT_LINE_BREAK_OPPORTUNITY &&
        resolved_breaks[13U] == PROGPU_NATIVE_TEXT_LINE_BREAK_OPPORTUNITY &&
        resolved_breaks.back() == PROGPU_NATIVE_TEXT_LINE_BREAK_MANDATORY);

    progpu_native_text_bidi_requirements bidi_requirements{};
    bidi_requirements.struct_size = sizeof(bidi_requirements);
    require(progpu_native_text_get_bidi_requirements(
                input.data(),
                static_cast<std::uint32_t>(input.size()),
                &bidi_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(bidi_requirements.level_capacity == input.size() &&
        bidi_requirements.scratch_alignment == 1U &&
        bidi_requirements.scratch_bytes != 0U);
    std::vector<progpu_native_text_bidi_level> bidi_levels(
        bidi_requirements.level_capacity);
    std::vector<std::uint8_t> bidi_scratch(
        static_cast<std::size_t>(bidi_requirements.scratch_bytes));
    progpu_native_text_bidi_result bidi_result{};
    bidi_result.struct_size = sizeof(bidi_result);
    require(progpu_native_text_resolve_bidi(
                input.data(),
                static_cast<std::uint32_t>(input.size()),
                -1,
                bidi_levels.data(),
                static_cast<std::uint32_t>(bidi_levels.size()),
                bidi_scratch.data(),
                bidi_scratch.size(),
                &bidi_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(bidi_result.level_count == input.size() &&
        bidi_result.paragraph_level == 0 &&
        bidi_result.error_code == 0U &&
        bidi_levels.front().level == 0 &&
        bidi_levels.back().level == 0);
    bidi_result.struct_size = sizeof(bidi_result);
    require(progpu_native_text_resolve_bidi(
                input.data(),
                static_cast<std::uint32_t>(input.size()),
                1,
                bidi_levels.data(),
                static_cast<std::uint32_t>(bidi_levels.size()),
                bidi_scratch.data(),
                bidi_scratch.size(),
                &bidi_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(bidi_result.paragraph_level == 1 &&
        bidi_levels.front().level == 2);

    progpu_native_text_shape_requirements requirements{};
    requirements.struct_size = sizeof(requirements);
    require(progpu_native_text_get_shape_requirements(
                &request, &requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(requirements.error_code == 0U &&
        requirements.glyph_capacity >= input.size() &&
        requirements.scratch_alignment == 1U &&
        requirements.scratch_bytes != 0U);

    const std::uint8_t malformed_normalization[]{0U};
    auto malformed_request = request;
    malformed_request.normalization_data = malformed_normalization;
    malformed_request.normalization_data_size =
        sizeof(malformed_normalization);
    progpu_native_text_shape_requirements malformed_requirements{};
    malformed_requirements.struct_size = sizeof(malformed_requirements);
    require(progpu_native_text_get_shape_requirements(
                &malformed_request,
                &malformed_requirements) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(malformed_requirements.error_code == 1U);

    std::vector<progpu_native_text_shaping_glyph> first(
        requirements.glyph_capacity);
    std::vector<progpu_native_text_shaping_glyph> second(
        requirements.glyph_capacity);
    std::vector<std::uint8_t> scratch(
        static_cast<std::size_t>(requirements.scratch_bytes) + 1U);
    progpu_native_text_shape_result first_result{};
    first_result.struct_size = sizeof(first_result);
    require(progpu_native_text_shape(
                &request,
                first.data(),
                static_cast<std::uint32_t>(first.size()),
                scratch.data() + 1U,
                scratch.size() - 1U,
                &first_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(first_result.error_code == 0U &&
        first_result.glyph_count != 0U &&
        first_result.glyph_count <= requirements.glyph_capacity &&
        first_result.scratch_bytes_used <= requirements.scratch_bytes);

    progpu_native_text_shape_result second_result{};
    second_result.struct_size = sizeof(second_result);
    require(progpu_native_text_shape(
                &request,
                second.data(),
                static_cast<std::uint32_t>(second.size()),
                scratch.data(),
                static_cast<std::size_t>(requirements.scratch_bytes),
                &second_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(second_result.glyph_count == first_result.glyph_count);
    for (std::uint32_t index = 0U; index < first_result.glyph_count; ++index) {
        const auto& left = first[index];
        const auto& right = second[index];
        require(left.glyph_id == right.glyph_id &&
            left.code_point == right.code_point &&
            left.cluster == right.cluster &&
            left.flags == right.flags &&
            left.advance_x == right.advance_x &&
            left.advance_y == right.advance_y &&
            left.offset_x == right.offset_x &&
            left.offset_y == right.offset_y);
    }

    const std::vector<progpu_native_text_scalar> mark_input{
        progpu_native_text_scalar{0x61U, 0U, 1U, 0U, 0U, 0U},
        progpu_native_text_scalar{0x0315U, 1U, 1U, 0U, 0U, 0U}};
    auto mark_request = request;
    mark_request.input = mark_input.data();
    mark_request.input_count =
        static_cast<std::uint32_t>(mark_input.size());
    progpu_native_text_shape_requirements mark_requirements{};
    mark_requirements.struct_size = sizeof(mark_requirements);
    require(progpu_native_text_get_shape_requirements(
                &mark_request,
                &mark_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    std::vector<progpu_native_text_shaping_glyph> mark_glyphs(
        mark_requirements.glyph_capacity);
    std::vector<std::uint8_t> mark_scratch(
        static_cast<std::size_t>(mark_requirements.scratch_bytes));
    progpu_native_text_shape_result mark_result{};
    mark_result.struct_size = sizeof(mark_result);
    require(progpu_native_text_shape(
                &mark_request,
                mark_glyphs.data(),
                static_cast<std::uint32_t>(mark_glyphs.size()),
                mark_scratch.data(),
                mark_scratch.size(),
                &mark_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(mark_result.glyph_count == 2U &&
        mark_glyphs[1U].code_point == 0x0315U &&
        mark_glyphs[1U].advance_y == 0 &&
        mark_glyphs[1U].offset_y < 0);

    progpu_native_text_context* context = nullptr;
    require(progpu_native_text_context_create(
                PROGPU_NATIVE_ABI_VERSION,
                font.data(),
                font.size(),
                0U,
                nullptr,
                0U,
                &context) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(context != nullptr);
    auto retained_request = request;
    retained_request.font_data = nullptr;
    retained_request.font_size = 0U;
    progpu_native_text_shape_requirements retained_requirements{};
    retained_requirements.struct_size = sizeof(retained_requirements);
    require(progpu_native_text_context_get_shape_requirements(
                context,
                &retained_request,
                &retained_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(retained_requirements.glyph_capacity ==
            requirements.glyph_capacity &&
        retained_requirements.scratch_bytes == requirements.scratch_bytes);
    progpu_native_text_shape_result retained_result{};
    retained_result.struct_size = sizeof(retained_result);
    require(progpu_native_text_context_shape(
                context,
                &retained_request,
                second.data(),
                static_cast<std::uint32_t>(second.size()),
                scratch.data(),
                static_cast<std::size_t>(retained_requirements.scratch_bytes),
                &retained_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(retained_result.glyph_count == first_result.glyph_count);
    for (std::uint32_t index = 0U; index < first_result.glyph_count; ++index) {
        const auto& left = first[index];
        const auto& right = second[index];
        require(left.glyph_id == right.glyph_id &&
            left.code_point == right.code_point &&
            left.cluster == right.cluster &&
            left.flags == right.flags &&
            left.advance_x == right.advance_x &&
            left.advance_y == right.advance_y &&
            left.offset_x == right.offset_x &&
            left.offset_y == right.offset_y);
    }
    std::vector<std::uint8_t> breaks(first_result.glyph_count, 0U);
    breaks.back() = PROGPU_NATIVE_TEXT_LINE_BREAK_MANDATORY;
    const progpu_native_text_layout_request layout_request{
        sizeof(progpu_native_text_layout_request),
        PROGPU_NATIVE_ABI_VERSION,
        first.data(),
        first_result.glyph_count,
        breaks.data(),
        static_cast<std::uint32_t>(breaks.size()),
        16.0F / 2048.0F,
        1000.0F,
        20.0F,
        0U,
        PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT,
        PROGPU_NATIVE_TEXT_TRIMMING_NONE,
        PROGPU_NATIVE_TEXT_ALIGNMENT_CENTER,
        0U,
        0.0F,
        0U};
    progpu_native_text_layout_requirements layout_requirements{};
    layout_requirements.struct_size = sizeof(layout_requirements);
    require(progpu_native_text_layout_get_requirements(
                &layout_request,
                &layout_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(layout_requirements.glyph_capacity == first_result.glyph_count &&
        layout_requirements.line_capacity == first_result.glyph_count &&
        layout_requirements.scratch_alignment == 1U &&
        layout_requirements.scratch_bytes != 0U);
    std::vector<progpu_native_positioned_text_glyph> positioned(
        layout_requirements.glyph_capacity);
    std::vector<progpu_native_positioned_text_line> lines(
        layout_requirements.line_capacity);
    std::vector<std::uint8_t> layout_scratch(
        static_cast<std::size_t>(layout_requirements.scratch_bytes));
    progpu_native_text_layout_result layout_result{};
    layout_result.struct_size = sizeof(layout_result);
    require(progpu_native_text_layout(
                &layout_request,
                positioned.data(),
                static_cast<std::uint32_t>(positioned.size()),
                lines.data(),
                static_cast<std::uint32_t>(lines.size()),
                layout_scratch.data(),
                layout_scratch.size(),
                &layout_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(layout_result.error_code == 0U &&
        layout_result.glyph_count == first_result.glyph_count &&
        layout_result.line_count == 1U &&
        layout_result.content_width > 0.0F &&
        layout_result.content_height == 20.0F &&
        positioned[0].x > 0.0F &&
        lines[0].glyph_count == first_result.glyph_count &&
        lines[0].clipped == 0U);

    const std::vector<progpu_native_text_shaping_glyph> vertical_input{
        {1U, 0x41U, 0, 0U, 0, 100, 0, 0},
        {2U, 0x42U, 1, 0U, 0, 100, 0, 0}};
    const std::vector<std::uint8_t> vertical_breaks{
        PROGPU_NATIVE_TEXT_LINE_BREAK_PROHIBITED,
        PROGPU_NATIVE_TEXT_LINE_BREAK_MANDATORY};
    const progpu_native_text_layout_request vertical_request{
        sizeof(progpu_native_text_layout_request),
        PROGPU_NATIVE_ABI_VERSION,
        vertical_input.data(),
        static_cast<std::uint32_t>(vertical_input.size()),
        vertical_breaks.data(),
        static_cast<std::uint32_t>(vertical_breaks.size()),
        0.01F,
        100.0F,
        20.0F,
        0U,
        PROGPU_NATIVE_TEXT_DIRECTION_TOP_TO_BOTTOM,
        PROGPU_NATIVE_TEXT_TRIMMING_NONE,
        PROGPU_NATIVE_TEXT_ALIGNMENT_LEFT,
        0U,
        0.0F,
        0U};
    progpu_native_text_vertical_layout_requirements vertical_requirements{};
    vertical_requirements.struct_size = sizeof(vertical_requirements);
    require(progpu_native_text_vertical_layout_get_requirements(
                &vertical_request,
                &vertical_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(vertical_requirements.glyph_capacity == vertical_input.size() &&
        vertical_requirements.column_capacity == vertical_input.size() &&
        vertical_requirements.scratch_bytes != 0U);
    std::vector<progpu_native_positioned_text_glyph> vertical_positioned(
        vertical_requirements.glyph_capacity);
    std::vector<progpu_native_positioned_text_column> columns(
        vertical_requirements.column_capacity);
    std::vector<std::uint8_t> vertical_scratch(
        static_cast<std::size_t>(vertical_requirements.scratch_bytes));
    progpu_native_text_vertical_layout_result vertical_result{};
    vertical_result.struct_size = sizeof(vertical_result);
    require(progpu_native_text_vertical_layout(
                &vertical_request,
                vertical_positioned.data(),
                static_cast<std::uint32_t>(vertical_positioned.size()),
                columns.data(),
                static_cast<std::uint32_t>(columns.size()),
                vertical_scratch.data(),
                vertical_scratch.size(),
                &vertical_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(vertical_result.glyph_count == vertical_input.size() &&
        vertical_result.column_count == 1U &&
        vertical_positioned[0U].font_index == 0U &&
        vertical_positioned[0U].y == 0.0F &&
        vertical_positioned[1U].y == 1.0F &&
        columns[0U].glyph_count == vertical_input.size() &&
        columns[0U].height == 2.0F);

    const progpu_native_text_layout_options paragraph_options{
        sizeof(progpu_native_text_layout_options),
        16.0F / 2048.0F,
        1000.0F,
        20.0F,
        0U,
        PROGPU_NATIVE_TEXT_DIRECTION_UNSPECIFIED,
        PROGPU_NATIVE_TEXT_TRIMMING_NONE,
        PROGPU_NATIVE_TEXT_ALIGNMENT_CENTER,
        0U,
        0.0F,
        0U,
        0U};
    {
        auto continued_request = retained_request;
        auto options = paragraph_options;
        options.alignment = PROGPU_NATIVE_TEXT_ALIGNMENT_LEFT;
        progpu_native_text_paragraph_requirements needed{};
        needed.struct_size = sizeof(needed);
        require(progpu_native_text_context_get_flow_paragraph_requirements(context, &continued_request,
            &options, nullptr, 0, nullptr, &needed) == PROGPU_NATIVE_STATUS_SUCCESS);
        std::vector<progpu_native_positioned_text_glyph> output(needed.glyph_capacity);
        std::vector<progpu_native_positioned_text_line> output_lines(needed.line_capacity);
        std::vector<std::uint8_t> workspace(static_cast<std::size_t>(needed.scratch_bytes));
        progpu_native_text_paragraph_result result{};
        for (const auto direction : {PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT, PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT}) {
            continued_request.direction = direction;
            options.maximum_width = 1000;
            result.struct_size = sizeof(result);
            require(progpu_native_text_context_layout_configured_flow_paragraph(context, &continued_request,
                &options, nullptr, 0, nullptr, output.data(), static_cast<std::uint32_t>(output.size()),
                output_lines.data(), static_cast<std::uint32_t>(output_lines.size()), workspace.data(), workspace.size(),
                &result, 0, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS);
            const auto reference = output;
            const auto reference_count = result.glyph_count;
            auto continue_at = [&](std::int32_t start) {
                result.struct_size = sizeof(result);
                return progpu_native_text_context_layout_continued_flow_paragraph(context, &continued_request,
                    &options, nullptr, 0, nullptr, nullptr, nullptr, 0,
                    output.data(), static_cast<std::uint32_t>(output.size()), output_lines.data(),
                    static_cast<std::uint32_t>(output_lines.size()), workspace.data(), workspace.size(), &result, 0, start, -1.0F);
            };
            for (const float width : {40.0F, 80.0F}) {
                options.maximum_width = width;
                for (std::uint32_t source = 1; source < reference_count; ++source) {
                    const auto start = reference[source].cluster;
                    require(continue_at(start) == PROGPU_NATIVE_STATUS_SUCCESS);
                    require(result.line_count > 0 && output_lines[0].input_start == start);
                    for (std::uint32_t i = 0; i < result.glyph_count; ++i) {
                        const auto& glyph = output[i];
                        bool matched = false;
                        for (std::uint32_t r = 0; r < reference_count; ++r) {
                            const auto& original = reference[r];
                            if (original.glyph_index != glyph.glyph_index) continue;
                            require(glyph.cluster >= start && glyph.cluster == original.cluster &&
                                glyph.glyph_id == original.glyph_id && glyph.font_index == original.font_index &&
                                glyph.advance_x == original.advance_x);
                            matched = true;
                        }
                        require(matched);
                    }
                }
            }
            for (const auto invalid : {-1, static_cast<int>(continued_request.input_count) + 1}) {
                const auto before = output[0];
                require(continue_at(invalid) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
                require(result.glyph_count == 0 && result.line_count == 0 && output[0].glyph_id == before.glyph_id);
            }
        }
    }
    {
        auto inline_input = ascii_scalars("A#B");
        inline_input[1].code_point = 0xFFFC;
        auto inline_request = retained_request;
        inline_request.input = inline_input.data();
        inline_request.input_count = 3;
        inline_request.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
        progpu_native_text_style_run style{0, 3, 0, 16.0F / 2048.0F, 0, 0, 0, 0,
            0, 0, 0};
        progpu_native_text_style_metrics metric{12, 4};
        progpu_native_text_inline_object object{1, 30.25F, 35, 7};
        auto options = paragraph_options;
        options.alignment = PROGPU_NATIVE_TEXT_ALIGNMENT_LEFT;
        progpu_native_text_paragraph_requirements needed{};
        needed.struct_size = sizeof(needed);
        require(progpu_native_text_context_get_inline_flow_paragraph_requirements(context, &inline_request,
            &options, &style, 1, nullptr, &metric, &object, 1, &needed) == PROGPU_NATIVE_STATUS_SUCCESS);
        std::vector<progpu_native_positioned_text_glyph> inline_glyphs(needed.glyph_capacity);
        std::vector<progpu_native_positioned_text_line> measured_lines(needed.line_capacity);
        std::vector<std::uint8_t> workspace(static_cast<std::size_t>(needed.scratch_bytes));
        progpu_native_text_paragraph_result measured{};
        progpu_native_text_intrinsic_widths widths{};
        auto measure = [&]() {
            measured.struct_size = sizeof(measured);
            widths.struct_size = sizeof(widths);
            return progpu_native_text_context_layout_inline_flow_paragraph(context, &inline_request,
                &options, &style, 1, nullptr, &metric, &object, 1,
                inline_glyphs.data(), static_cast<std::uint32_t>(inline_glyphs.size()),
                measured_lines.data(), static_cast<std::uint32_t>(measured_lines.size()),
                workspace.data(), workspace.size(), &measured, 0, &widths);
        };
        require(measure() == PROGPU_NATIVE_STATUS_SUCCESS);
        require(measured.glyph_count == 3 && measured.line_count == 1 && measured.content_height == 42);
        const auto inline_reference = inline_glyphs;
        for (const std::int32_t start : {1, 2}) {
            measured.struct_size = sizeof(measured);
            require(progpu_native_text_context_layout_continued_flow_paragraph(context, &inline_request,
                &options, &style, 1, nullptr, &metric, &object, 1,
                inline_glyphs.data(), static_cast<std::uint32_t>(inline_glyphs.size()),
                measured_lines.data(), static_cast<std::uint32_t>(measured_lines.size()),
                workspace.data(), workspace.size(), &measured, 0, start, -1.0F) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(measured.glyph_count == 3U - static_cast<std::uint32_t>(start) && measured_lines[0].input_start == start);
            for (std::uint32_t i = 0; i < measured.glyph_count; ++i) {
                const auto& original = inline_reference[i + static_cast<std::uint32_t>(start)];
                require(inline_glyphs[i].glyph_index == original.glyph_index &&
                    inline_glyphs[i].font_index == original.font_index && inline_glyphs[i].cluster == original.cluster &&
                    inline_glyphs[i].advance_x == original.advance_x);
            }
        }
        require(measure() == PROGPU_NATIVE_STATUS_SUCCESS);
        {
            static_assert(sizeof(progpu_native_text_floating_item) == 16);
            static_assert(sizeof(progpu_native_text_floating_options) == 32);
            static_assert(sizeof(progpu_native_text_floating_placement) == 24);
            static_assert(sizeof(progpu_native_text_floating_result) == 32);
            progpu_native_text_floating_options floating_options{sizeof(floating_options), 64, 25, 12, 4, 0, 0};
            progpu_native_text_floating_item events[]{ {1, 100, 20, 0}, {1, 100, 20, 0} };
            progpu_native_text_paragraph_requirements floating_needed{};
            floating_needed.struct_size = sizeof(floating_needed);
            const auto get_floating_requirements = [&] {
                return progpu_native_text_context_get_floating_flow_paragraph_requirements(context,
                    &inline_request, &options, &style, 1, nullptr, &metric, &object, 1,
                    &floating_options, events, 2, nullptr, 0, &floating_needed);
            };
            require(get_floating_requirements() == PROGPU_NATIVE_STATUS_SUCCESS && floating_needed.scratch_bytes > needed.scratch_bytes);
            std::vector<std::uint8_t> floating_scratch(static_cast<std::size_t>(floating_needed.scratch_bytes));
            std::vector<progpu_native_positioned_text_glyph> floating_glyphs(floating_needed.glyph_capacity);
            std::vector<progpu_native_positioned_text_line> floating_lines(floating_needed.line_capacity);
            std::vector<progpu_native_text_fragment_placement> floating_frames(floating_needed.line_capacity);
            progpu_native_text_floating_placement placed[2]{};
            progpu_native_text_floating_result floating_result{};
            progpu_native_text_paragraph_result parent{};
            const auto layout_floats = [&](std::size_t bytes, progpu_native_text_floating_placement* output,
                std::uint32_t capacity) {
                parent.struct_size = sizeof(parent);
                floating_result.struct_size = sizeof(floating_result);
                return progpu_native_text_context_layout_floating_flow_paragraph(context,
                    &inline_request, &options, &style, 1, nullptr, &metric, &object, 1,
                    &floating_options, events, 2, nullptr, 0, floating_glyphs.data(), floating_needed.glyph_capacity,
                    floating_lines.data(), floating_needed.line_capacity, floating_frames.data(), floating_needed.line_capacity,
                    output, capacity, floating_scratch.data(), bytes, &parent, &floating_result, 0);
            };
            require(layout_floats(floating_scratch.size(), placed, 2) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(parent.glyph_count == 3 && parent.line_count == 1 && parent.content_height == 67 &&
                floating_result.float_count == 2 && floating_result.row_count == 1 && floating_result.content_height == 87);
            require(placed[0].source_row == 0 && placed[0].top == 67 && placed[0].left == 0 &&
                placed[1].top == 67 && placed[1].left == 100 && floating_frames[0].top == 25);
            require(floating_glyphs[1].glyph_id == UINT32_MAX - 1U && floating_glyphs[1].font_index == UINT32_MAX);
            require(parent.scratch_bytes_used <= floating_needed.scratch_bytes);
            inline_input[2].input_index = 7;
            events[1].scalar_index = 2;
            require(layout_floats(floating_scratch.size(), placed, 2) == PROGPU_NATIVE_STATUS_SUCCESS &&
                floating_glyphs[2].cluster == 7 && placed[1].source_row == 0 && placed[1].left == 100);
            inline_input[2].input_index = 2;
            events[1].scalar_index = 3;
            require(layout_floats(floating_scratch.size(), placed, 2) == PROGPU_NATIVE_STATUS_SUCCESS &&
                placed[1].source_row == 0 && placed[1].left == 100);
            events[1].scalar_index = 1;
            require(layout_floats(floating_scratch.size() - 1, placed, 2) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                parent.glyph_count == 0 && floating_result.float_count == 0);
            require(layout_floats(floating_scratch.size(), placed, 1) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            require(layout_floats(floating_scratch.size(), reinterpret_cast<progpu_native_text_floating_placement*>(events), 2)
                == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && events[0].width == 100);
            floating_options.maximum_attempts = 1;
            floating_glyphs[0].glyph_id = 9876;
            require(layout_floats(floating_scratch.size(), placed, 2) != PROGPU_NATIVE_STATUS_SUCCESS &&
                parent.glyph_count == 0 && floating_result.float_count == 0 && floating_glyphs[0].glyph_id == 9876);
            floating_options.maximum_attempts = 64;
            events[1].alignment = 256;
            require(get_floating_requirements() == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && floating_needed.glyph_capacity == 0);
            events[1].alignment = 0;
            events[1].scalar_index = 4;
            require(get_floating_requirements() == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            events[1].scalar_index = 2;
            inline_input[2].input_index = UINT32_MAX;
            require(get_floating_requirements() == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            inline_input[2].input_index = 2;
            events[1].scalar_index = 1;
            floating_options.reserved0 = 1;
            require(get_floating_requirements() == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            floating_options.reserved0 = 0;

            auto empty = inline_request; empty.input = nullptr; empty.input_count = 0;
            events[0].scalar_index = events[1].scalar_index = 0;
            require(progpu_native_text_context_get_floating_flow_paragraph_requirements(context,
                &empty, &options, nullptr, 0, nullptr, nullptr, nullptr, 0, &floating_options,
                events, 2, nullptr, 0, &floating_needed) == PROGPU_NATIVE_STATUS_SUCCESS &&
                floating_needed.glyph_capacity == 0 && floating_needed.line_capacity == 1);
            floating_scratch.resize(static_cast<std::size_t>(floating_needed.scratch_bytes));
            parent.struct_size = sizeof(parent); floating_result.struct_size = sizeof(floating_result);
            require(progpu_native_text_context_layout_floating_flow_paragraph(context,
                &empty, &options, nullptr, 0, nullptr, nullptr, nullptr, 0, &floating_options,
                events, 2, nullptr, 0, nullptr, 0, floating_lines.data(), 1, floating_frames.data(), 1,
                placed, 2, floating_scratch.data(), floating_scratch.size(), &parent, &floating_result, 0)
                == PROGPU_NATIVE_STATUS_SUCCESS);
            require(parent.glyph_count == 0 && parent.line_count == 1 && parent.content_height == 45 &&
                floating_result.float_count == 2 && placed[0].top == 45 && floating_result.content_height == 65);
        }
        {
            progpu_native_text_exclusion_options exclusion_options{sizeof(exclusion_options), 64, 0, 0};
            progpu_native_text_exclusion_rectangle rectangle{0, 0, 1000, 20};
            progpu_native_text_paragraph_requirements excluded_needed{};
            excluded_needed.struct_size = sizeof(excluded_needed);
            require(progpu_native_text_context_get_excluded_flow_paragraph_requirements(context, &inline_request,
                &options, &style, 1, nullptr, &metric, &object, 1, &exclusion_options, &rectangle, 1,
                &excluded_needed) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(excluded_needed.scratch_bytes > needed.scratch_bytes &&
                excluded_needed.glyph_capacity == needed.glyph_capacity);
            std::vector<std::uint8_t> excluded_scratch(static_cast<std::size_t>(excluded_needed.scratch_bytes));
            std::vector<progpu_native_text_fragment_placement> placements(excluded_needed.line_capacity);
            std::vector<progpu_native_positioned_text_glyph> excluded_glyphs(excluded_needed.glyph_capacity);
            std::vector<progpu_native_positioned_text_line> excluded_lines(excluded_needed.line_capacity);
            progpu_native_text_paragraph_result excluded_result{};
            const auto excluded_layout = [&](std::uint32_t count, std::uint32_t capacity, std::size_t bytes) {
                excluded_result.struct_size = sizeof(excluded_result);
                return progpu_native_text_context_layout_excluded_flow_paragraph(context, &inline_request,
                    &options, &style, 1, nullptr, &metric, &object, 1, &exclusion_options, &rectangle, count,
                    excluded_glyphs.data(), excluded_needed.glyph_capacity,
                    excluded_lines.data(), excluded_needed.line_capacity, placements.data(), capacity,
                    excluded_scratch.data(), bytes, &excluded_result, 0, nullptr);
            };
            require(excluded_layout(0, excluded_needed.line_capacity, excluded_scratch.size()) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(excluded_result.glyph_count == measured.glyph_count && excluded_result.line_count == measured.line_count &&
                excluded_result.content_height == measured.content_height && placements[0].top == 0);
            for (std::uint32_t i = 0; i < measured.glyph_count; ++i)
                require(excluded_glyphs[i].x == inline_glyphs[i].x && excluded_glyphs[i].y == inline_glyphs[i].y &&
                    excluded_glyphs[i].font_index == inline_glyphs[i].font_index && excluded_glyphs[i].cluster == inline_glyphs[i].cluster);
            require(excluded_layout(1, excluded_needed.line_capacity, excluded_scratch.size()) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(excluded_result.content_height == 62 && placements[0].top == 20 && placements[0].row_index == 0 &&
                placements[0].reserved == 0 && excluded_lines[0].baseline_y == 55);
            excluded_glyphs[0].x = 123; placements[0].top = 456;
            const auto at = [&](double origin) {
                excluded_result.struct_size = sizeof(excluded_result);
                return progpu_native_text_context_layout_excluded_flow_paragraph_at(context, &inline_request,
                    &options, &style, 1, nullptr, &metric, &object, 1, &exclusion_options, &rectangle, 1, origin,
                    excluded_glyphs.data(), excluded_needed.glyph_capacity,
                    excluded_lines.data(), excluded_needed.line_capacity, placements.data(), excluded_needed.line_capacity,
                    excluded_scratch.data(), excluded_scratch.size(), &excluded_result, 0, nullptr);
            };
            require(progpu_native_text_context_get_excluded_flow_paragraph_requirements_at(context, &inline_request,
                &options, &style, 1, nullptr, &metric, &object, 1, &exclusion_options, &rectangle, 1, 30.25,
                &excluded_needed) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(at(30.25) == PROGPU_NATIVE_STATUS_SUCCESS && placements[0].top == 30.25 &&
                excluded_result.content_height == 72.25 && excluded_lines[0].baseline_y == 65.25F);
            excluded_glyphs[0].x = 123; placements[0].top = 456;
            require(at(-1) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && excluded_result.glyph_count == 0 &&
                excluded_glyphs[0].x == 123 && placements[0].top == 456);
            require(at(std::numeric_limits<double>::infinity()) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            auto empty_request = inline_request;
            empty_request.input_count = 0;
            const auto empty_at = [&](double origin) {
                excluded_result.struct_size = sizeof(excluded_result);
                return progpu_native_text_context_layout_excluded_flow_paragraph_at(context, &empty_request,
                    &options, nullptr, 0, nullptr, nullptr, nullptr, 0, &exclusion_options, nullptr, 0, origin,
                    nullptr, 0, nullptr, 0, nullptr, 0, nullptr, 0, &excluded_result, 0, nullptr);
            };
            require(empty_at(30.1) == PROGPU_NATIVE_STATUS_SUCCESS &&
                excluded_result.content_height == static_cast<float>(30.1) &&
                excluded_result.line_count == 0 && excluded_result.glyph_count == 0);
            require(empty_at(std::numeric_limits<double>::max()) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                excluded_result.content_height == 0);
            require(excluded_layout(1, 0, excluded_scratch.size()) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                excluded_result.glyph_count == 0 && excluded_glyphs[0].x == 123 && placements[0].top == 456);
            require(excluded_layout(1, excluded_needed.line_capacity, excluded_scratch.size() - 1) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            exclusion_options.maximum_attempts = 1;
            require(excluded_layout(1, excluded_needed.line_capacity, excluded_scratch.size()) != PROGPU_NATIVE_STATUS_SUCCESS &&
                excluded_result.glyph_count == 0 && excluded_glyphs[0].x == 123 && placements[0].top == 456);
            exclusion_options.maximum_attempts = 64; exclusion_options.reserved0 = 1;
            require(excluded_layout(1, excluded_needed.line_capacity, excluded_scratch.size()) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
            exclusion_options.reserved0 = 0; rectangle.bottom = std::numeric_limits<float>::quiet_NaN();
            require(excluded_layout(1, excluded_needed.line_capacity, excluded_scratch.size()) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
        }
        require(inline_glyphs[1].glyph_id == UINT32_MAX - 1U && inline_glyphs[1].font_index == UINT32_MAX &&
            inline_glyphs[1].cluster == 1 && inline_glyphs[1].advance_x == 30.25F);
        require(measured_lines[0].height == 42 && measured_lines[0].baseline_y == 35 &&
            inline_glyphs[0].y == 35 && inline_glyphs[2].y == 35);
        require(widths.maximum == measured_lines[0].width && widths.minimum >= object.width);
        options.maximum_width = 31;
        require(measure() == PROGPU_NATIVE_STATUS_SUCCESS && measured.line_count == 3 && measured.content_height == 82);
        require(measured_lines[0].height == 20 && measured_lines[1].height == 42 &&
            measured_lines[2].height == 20 && measured_lines[2].baseline_y == 74);
        options.maximum_width = 1000;
        inline_request.direction = PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT;
        require(measure() == PROGPU_NATIVE_STATUS_SUCCESS && measured.line_count == 1);
        std::uint32_t object_items = 0;
        for (std::uint32_t i = 0; i < measured.glyph_count; ++i)
            if (inline_glyphs[i].font_index == UINT32_MAX) {
                ++object_items;
                require(inline_glyphs[i].cluster == 1 && inline_glyphs[i].advance_x == 30.25F);
            }
        require(object_items == 1);
        object.width = 0;
        require(measure() == PROGPU_NATIVE_STATUS_SUCCESS);
        inline_glyphs[0].x = 123; measured_lines[0].height = 456;
        object.scalar_index = 0;
        require(measure() == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && measured.glyph_count == 0 &&
            inline_glyphs[0].x == 123 && measured_lines[0].height == 456);
        object.scalar_index = 1;
        for (float invalid : {-1.0F, std::numeric_limits<float>::quiet_NaN(),
                std::numeric_limits<float>::infinity()}) {
            object.ascent = invalid;
            require(measure() == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && measured.glyph_count == 0 &&
                inline_glyphs[0].x == 123 && measured_lines[0].height == 456);
        }
        object.ascent = 35;
        options.trimming = PROGPU_NATIVE_TEXT_TRIMMING_CHARACTER_ELLIPSIS;
        require(measure() == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && inline_glyphs[0].x == 123);
    }
    progpu_native_text_paragraph_requirements paragraph_requirements{};
    paragraph_requirements.struct_size = sizeof(paragraph_requirements);
    require(progpu_native_text_context_get_paragraph_requirements(
                context,
                &retained_request,
                &paragraph_options,
                &paragraph_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(paragraph_requirements.glyph_capacity >= first_result.glyph_count &&
        paragraph_requirements.line_capacity ==
            paragraph_requirements.glyph_capacity &&
        paragraph_requirements.scratch_alignment == 1U &&
        paragraph_requirements.scratch_bytes != 0U);
    std::vector<progpu_native_positioned_text_glyph> paragraph_glyphs(
        paragraph_requirements.glyph_capacity);
    std::vector<progpu_native_positioned_text_line> paragraph_lines(
        paragraph_requirements.line_capacity);
    std::vector<std::uint8_t> paragraph_scratch(
        static_cast<std::size_t>(paragraph_requirements.scratch_bytes));
    progpu_native_text_paragraph_result paragraph_result{};
    paragraph_result.struct_size = sizeof(paragraph_result);
    require(progpu_native_text_context_layout_paragraph(
                context,
                &retained_request,
                &paragraph_options,
                paragraph_glyphs.data(),
                static_cast<std::uint32_t>(paragraph_glyphs.size()),
                paragraph_lines.data(),
                static_cast<std::uint32_t>(paragraph_lines.size()),
                paragraph_scratch.data(),
                paragraph_scratch.size(),
                &paragraph_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(paragraph_result.error_code == 0U &&
        paragraph_result.error_stage ==
            PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_NONE &&
        paragraph_result.paragraph_level == 0 &&
        paragraph_result.shaped_glyph_count == first_result.glyph_count &&
        paragraph_result.glyph_count == layout_result.glyph_count &&
        paragraph_result.line_count == layout_result.line_count &&
        paragraph_result.content_width == layout_result.content_width &&
        paragraph_result.content_height == layout_result.content_height);
    for (std::uint32_t index = 0U; index < paragraph_result.glyph_count;
        ++index) {
        require(paragraph_glyphs[index].glyph_id == positioned[index].glyph_id &&
            paragraph_glyphs[index].cluster == positioned[index].cluster &&
            paragraph_glyphs[index].x == positioned[index].x &&
            paragraph_glyphs[index].y == positioned[index].y &&
            paragraph_glyphs[index].advance_x == positioned[index].advance_x &&
            paragraph_glyphs[index].advance_y == positioned[index].advance_y);
    }

    auto trimmed_options = paragraph_options;
    trimmed_options.maximum_width = 1.0F;
    trimmed_options.maximum_lines = 1U;
    trimmed_options.trimming = PROGPU_NATIVE_TEXT_TRIMMING_CHARACTER_ELLIPSIS;
    trimmed_options.alignment = PROGPU_NATIVE_TEXT_ALIGNMENT_LEFT;
    trimmed_options.ellipsis_glyph_id = first[0U].glyph_id;
    trimmed_options.ellipsis_advance =
        static_cast<float>(first[0U].advance_x);
    paragraph_result.struct_size = sizeof(paragraph_result);
    require(progpu_native_text_context_layout_paragraph(
                context,
                &retained_request,
                &trimmed_options,
                paragraph_glyphs.data(),
                static_cast<std::uint32_t>(paragraph_glyphs.size()),
                paragraph_lines.data(),
                static_cast<std::uint32_t>(paragraph_lines.size()),
                paragraph_scratch.data(),
                paragraph_scratch.size(),
                &paragraph_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(paragraph_result.glyph_count == 1U &&
        paragraph_result.line_count == 1U &&
        paragraph_glyphs[0U].glyph_index ==
            std::numeric_limits<std::uint32_t>::max() &&
        paragraph_glyphs[0U].glyph_id == trimmed_options.ellipsis_glyph_id &&
        paragraph_glyphs[0U].font_index == 0U &&
        paragraph_lines[0U].clipped != 0U);

    progpu_native_text_paragraph_result short_paragraph_result{};
    short_paragraph_result.struct_size = sizeof(short_paragraph_result);
    require(progpu_native_text_context_layout_paragraph(
                context,
                &retained_request,
                &paragraph_options,
                paragraph_glyphs.data(),
                static_cast<std::uint32_t>(paragraph_glyphs.size()),
                paragraph_lines.data(),
                static_cast<std::uint32_t>(paragraph_lines.size()),
                paragraph_scratch.data(),
                paragraph_scratch.size() - 1U,
                &short_paragraph_result) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(short_paragraph_result.error_code == 7U &&
        short_paragraph_result.error_stage ==
            PROGPU_NATIVE_TEXT_PARAGRAPH_STAGE_LAYOUT);

    const std::vector<progpu_native_text_scalar> mixed_input{
        {0x61U, 0U, 1U, 0U, 0U, 0U},
        {0x62U, 1U, 1U, 0U, 0U, 0U},
        {0x63U, 2U, 1U, 0U, 0U, 0U},
        {0x20U, 3U, 1U, 0U, 0U, 0U},
        {0x05D0U, 4U, 1U, 0U, 0U, 0U},
        {0x05D1U, 5U, 1U, 0U, 0U, 0U},
        {0x05D2U, 6U, 1U, 0U, 0U, 0U}};
    auto mixed_request = retained_request;
    mixed_request.input = mixed_input.data();
    mixed_request.input_count = static_cast<std::uint32_t>(mixed_input.size());
    mixed_request.direction = PROGPU_NATIVE_TEXT_DIRECTION_UNSPECIFIED;
    const progpu_native_text_layout_options mixed_options{
        sizeof(progpu_native_text_layout_options),
        16.0F / 2048.0F,
        0.0F,
        20.0F,
        0U,
        PROGPU_NATIVE_TEXT_DIRECTION_UNSPECIFIED,
        PROGPU_NATIVE_TEXT_TRIMMING_NONE,
        PROGPU_NATIVE_TEXT_ALIGNMENT_LEFT,
        0U,
        0.0F,
        0U,
        0U};
    paragraph_requirements.struct_size = sizeof(paragraph_requirements);
    require(progpu_native_text_context_get_paragraph_requirements(
                context,
                &mixed_request,
                &mixed_options,
                &paragraph_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    paragraph_glyphs.resize(paragraph_requirements.glyph_capacity);
    paragraph_lines.resize(paragraph_requirements.line_capacity);
    paragraph_scratch.resize(
        static_cast<std::size_t>(paragraph_requirements.scratch_bytes));
    paragraph_result.struct_size = sizeof(paragraph_result);
    require(progpu_native_text_context_layout_paragraph(
                context,
                &mixed_request,
                &mixed_options,
                paragraph_glyphs.data(),
                static_cast<std::uint32_t>(paragraph_glyphs.size()),
                paragraph_lines.data(),
                static_cast<std::uint32_t>(paragraph_lines.size()),
                paragraph_scratch.data(),
                paragraph_scratch.size(),
                &paragraph_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(paragraph_result.paragraph_level == 0 &&
        paragraph_result.glyph_count == mixed_input.size() &&
        paragraph_result.line_count == 1U &&
        paragraph_result.shaping_run_count == 2U);
    constexpr std::uint32_t expected_clusters[]{0U, 1U, 2U, 3U, 6U, 5U, 4U};
    for (std::size_t index = 0U; index < mixed_input.size(); ++index) {
        require(paragraph_glyphs[index].cluster ==
            static_cast<std::int32_t>(expected_clusters[index]));
    }

    const std::vector<progpu_native_text_scalar> mixed_script_input{
        {0x61U, 0U, 1U, 0U, 0U, 0U},
        {0x62U, 1U, 1U, 0U, 0U, 0U},
        {0x03B1U, 2U, 1U, 0U, 0U, 0U},
        {0x03B2U, 3U, 1U, 0U, 0U, 0U}};
    mixed_request.input = mixed_script_input.data();
    mixed_request.input_count =
        static_cast<std::uint32_t>(mixed_script_input.size());
    paragraph_requirements.struct_size = sizeof(paragraph_requirements);
    require(progpu_native_text_context_get_paragraph_requirements(
                context,
                &mixed_request,
                &mixed_options,
                &paragraph_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    paragraph_glyphs.resize(paragraph_requirements.glyph_capacity);
    paragraph_lines.resize(paragraph_requirements.line_capacity);
    paragraph_scratch.resize(
        static_cast<std::size_t>(paragraph_requirements.scratch_bytes));
    paragraph_result.struct_size = sizeof(paragraph_result);
    require(progpu_native_text_context_layout_paragraph(
                context,
                &mixed_request,
                &mixed_options,
                paragraph_glyphs.data(),
                static_cast<std::uint32_t>(paragraph_glyphs.size()),
                paragraph_lines.data(),
                static_cast<std::uint32_t>(paragraph_lines.size()),
                paragraph_scratch.data(),
                paragraph_scratch.size(),
                &paragraph_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(paragraph_result.paragraph_level == 0 &&
        paragraph_result.glyph_count == mixed_script_input.size() &&
        paragraph_result.line_count == 1U &&
        paragraph_result.shaping_run_count == 2U);
    for (std::size_t index = 0U; index < mixed_script_input.size(); ++index) {
        require(paragraph_glyphs[index].cluster ==
            static_cast<std::int32_t>(index));
    }

    const auto fallback_font = read_file(PROGPU_NATIVE_TEST_NOTO_CFF_FONT);
    std::uint32_t fallback_font_index = 0U;
    require(progpu_native_text_context_add_fallback_font(
                context,
                fallback_font.data(),
                fallback_font.size(),
                0U,
                0x4E6F746F434A4BULL,
                &fallback_font_index) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(fallback_font_index == 1U);
    const std::vector<progpu_native_text_scalar> fallback_input{
        {0x61U, 0U, 1U, 0U, 0U, 0U},
        {0x65E5U, 1U, 1U, 0U, 0U, 0U},
        {0x62U, 2U, 1U, 0U, 0U, 0U}};
    mixed_request.input = fallback_input.data();
    mixed_request.input_count =
        static_cast<std::uint32_t>(fallback_input.size());
    paragraph_requirements.struct_size = sizeof(paragraph_requirements);
    require(progpu_native_text_context_get_paragraph_requirements(
                context,
                &mixed_request,
                &mixed_options,
                &paragraph_requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    paragraph_glyphs.resize(paragraph_requirements.glyph_capacity);
    paragraph_lines.resize(paragraph_requirements.line_capacity);
    paragraph_scratch.resize(
        static_cast<std::size_t>(paragraph_requirements.scratch_bytes));
    paragraph_result.struct_size = sizeof(paragraph_result);
    require(progpu_native_text_context_layout_paragraph(
                context,
                &mixed_request,
                &mixed_options,
                paragraph_glyphs.data(),
                static_cast<std::uint32_t>(paragraph_glyphs.size()),
                paragraph_lines.data(),
                static_cast<std::uint32_t>(paragraph_lines.size()),
                paragraph_scratch.data(),
                paragraph_scratch.size(),
                &paragraph_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(paragraph_result.glyph_count == fallback_input.size() &&
        paragraph_result.shaping_run_count == 3U &&
        paragraph_result.cached_plan_count >= 3U &&
        paragraph_result.plan_build_count >=
            paragraph_result.cached_plan_count &&
        paragraph_glyphs[0U].font_index == 0U &&
        paragraph_glyphs[1U].font_index == fallback_font_index &&
        paragraph_glyphs[1U].glyph_id != 0U &&
        paragraph_glyphs[2U].font_index == 0U);
    const std::uint32_t retained_plan_count =
        paragraph_result.cached_plan_count;
    const std::uint32_t retained_plan_builds =
        paragraph_result.plan_build_count;
    paragraph_result.struct_size = sizeof(paragraph_result);
    require(progpu_native_text_context_layout_paragraph(
                context,
                &mixed_request,
                &mixed_options,
                paragraph_glyphs.data(),
                static_cast<std::uint32_t>(paragraph_glyphs.size()),
                paragraph_lines.data(),
                static_cast<std::uint32_t>(paragraph_lines.size()),
                paragraph_scratch.data(),
                paragraph_scratch.size(),
                &paragraph_result) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(paragraph_result.cached_plan_count == retained_plan_count &&
        paragraph_result.plan_build_count == retained_plan_builds);

    progpu_native_text_layout_result short_layout_result{};
    short_layout_result.struct_size = sizeof(short_layout_result);
    require(progpu_native_text_layout(
                &layout_request,
                positioned.data(),
                static_cast<std::uint32_t>(positioned.size()),
                lines.data(),
                static_cast<std::uint32_t>(lines.size()),
                layout_scratch.data(),
                layout_scratch.size() - 1U,
                &short_layout_result) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(short_layout_result.error_code == 7U);

    progpu_native_text_shape_result short_result{};
    short_result.struct_size = sizeof(short_result);
    require(progpu_native_text_shape(
                &request,
                second.data(),
                static_cast<std::uint32_t>(second.size()),
                scratch.data(),
                static_cast<std::size_t>(requirements.scratch_bytes - 1U),
                &short_result) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(short_result.glyph_count == 0U && short_result.error_code == 7U);
    progpu_native_text_context_destroy(context);
}

std::vector<progpu_native_text_scalar> utf32_scalars(std::u32string_view text) {
    std::vector<progpu_native_text_scalar> result;
    result.reserve(text.size());
    for (std::uint32_t index = 0U; index < text.size(); ++index) {
        result.push_back(progpu_native_text_scalar{
            static_cast<std::uint32_t>(text[index]), index, 1U, 0U, 0U, 0U});
    }
    return result;
}

std::vector<progpu_native_text_shaping_glyph> shape_with_concat_flags(
    const std::vector<std::uint8_t>& font,
    std::u32string_view text) {
    const auto input = utf32_scalars(text);
    progpu_native_text_shape_request request{};
    request.struct_size = sizeof(request);
    request.abi_version = PROGPU_NATIVE_ABI_VERSION;
    request.font_data = font.data();
    request.font_size = font.size();
    request.input = input.data();
    request.input_count = static_cast<std::uint32_t>(input.size());
    request.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
    request.cluster_level = PROGPU_NATIVE_TEXT_CLUSTER_MONOTONE_GRAPHEMES;
    request.buffer_flags = PROGPU_NATIVE_TEXT_BUFFER_PRODUCE_UNSAFE_TO_CONCAT;
    request.alternate_value = 1U;
    progpu_native_text_shape_requirements requirements{};
    requirements.struct_size = sizeof(requirements);
    require(progpu_native_text_get_shape_requirements(
                &request, &requirements) == PROGPU_NATIVE_STATUS_SUCCESS);
    std::vector<progpu_native_text_shaping_glyph> glyphs(
        requirements.glyph_capacity);
    std::vector<std::uint8_t> scratch(
        static_cast<std::size_t>(requirements.scratch_bytes));
    progpu_native_text_shape_result result{};
    result.struct_size = sizeof(result);
    require(progpu_native_text_shape(
                &request,
                glyphs.data(),
                static_cast<std::uint32_t>(glyphs.size()),
                scratch.data(),
                scratch.size(),
                &result) == PROGPU_NATIVE_STATUS_SUCCESS);
    glyphs.resize(result.glyph_count);
    return glyphs;
}

bool same_glyph(
    const progpu_native_text_shaping_glyph& left,
    const progpu_native_text_shaping_glyph& right,
    std::int32_t cluster_shift) {
    return left.glyph_id == right.glyph_id &&
        left.cluster + cluster_shift == right.cluster &&
        left.advance_x == right.advance_x &&
        left.advance_y == right.advance_y &&
        left.offset_x == right.offset_x &&
        left.offset_y == right.offset_y;
}

bool is_clear_junction(
    const std::vector<progpu_native_text_shaping_glyph>& glyphs,
    std::size_t index) {
    // The glyph flags of the C ABI: unsafe to break (1), unsafe to concat (2).
    constexpr std::uint32_t unsafe = 0x01U | 0x02U;
    return index == glyphs.size() ||
        ((index == 0U || glyphs[index - 1U].cluster != glyphs[index].cluster) &&
            (glyphs[index].flags & unsafe) == 0U);
}

// An edit that deletes [first, last) of `old_text` keeps, as a text shaper
// reusing an earlier shaping does, the old glyphs before the last clear
// junction at or before `first` and from the first clear junction at or after
// `last`. They must be the glyphs of the edited text shaped whole: a glyph
// whose form depends on context it no longer has must not be clear.
void require_edit_reuses_only_safe_glyphs(
    const std::vector<std::uint8_t>& font,
    std::u32string_view old_text,
    std::size_t first,
    std::size_t last) {
    std::u32string new_text(old_text.substr(0U, first));
    new_text += old_text.substr(last);
    const auto old_glyphs = shape_with_concat_flags(font, old_text);
    const auto new_glyphs = shape_with_concat_flags(font, new_text);
    const auto shift = -static_cast<std::int32_t>(last - first);
    std::size_t head = 0U;
    for (std::size_t index = 0U; index <= old_glyphs.size(); ++index) {
        const std::size_t position = index < old_glyphs.size()
            ? static_cast<std::size_t>(old_glyphs[index].cluster)
            : old_text.size();
        if (position > first) break;
        if (is_clear_junction(old_glyphs, index)) head = index;
    }
    for (std::size_t index = 0U; index < head; ++index) {
        require(index < new_glyphs.size() &&
            same_glyph(old_glyphs[index], new_glyphs[index], 0));
    }
    std::size_t tail = old_glyphs.size();
    for (std::size_t index = 0U; index < old_glyphs.size(); ++index) {
        if (old_glyphs[index].cluster >= static_cast<std::int32_t>(last) &&
            is_clear_junction(old_glyphs, index)) {
            tail = index;
            break;
        }
    }
    const std::size_t kept = old_glyphs.size() - tail;
    require(kept <= new_glyphs.size());
    for (std::size_t index = 0U; index < kept; ++index) {
        require(same_glyph(
            old_glyphs[tail + index],
            new_glyphs[new_glyphs.size() - kept + index],
            shift));
    }
}

void unsafe_to_concat_covers_contexts_that_did_not_match() {
    const auto font = read_font();
    // The em dash takes another form between capitals ('AVATAR U+2014 A') than
    // after lowercase letters: the context was examined in 'first U+2014 A' and
    // did not match, so the dash must not be clear when the text before it
    // changes. The dash is escaped: compilers read sources in different
    // character sets, and the literal must hold one scalar for it.
    const auto between_capitals = shape_with_concat_flags(font, U"AVATAR \u2014 A");
    const auto after_lowercase = shape_with_concat_flags(font, U"first \u2014 A");
    require(between_capitals.size() == 10U && after_lowercase.size() == 9U &&
        between_capitals[7].glyph_id != after_lowercase[6].glyph_id);
    require_edit_reuses_only_safe_glyphs(
        font, U"Ta Ta Today AVATAR first \u2014 A", 19U, 25U);
    // Every word of a text of kerning pairs, ligatures, fractions and
    // contextual forms deleted in turn.
    const std::u32string_view text =
        U"fjord 1234 Yo efficient Kerning first AVATAR \u2014 Today 1/2 WAVE "
        U"office -> LT tt flow \u2014 x Ta (A) a:b A \u2014 B";
    std::size_t start = 0U;
    while (start < text.size()) {
        std::size_t end = text.find(U' ', start);
        end = end == std::u32string_view::npos ? text.size() : end + 1U;
        require_edit_reuses_only_safe_glyphs(font, text, start, end);
        start = end;
    }
}

void plain_ascii_fast_path_matches_full_shaper_bit_for_bit() {
    const auto font = read_font();
    progpu_native_text_context* context = nullptr;
    require(progpu_native_text_context_create(
                PROGPU_NATIVE_ABI_VERSION,
                font.data(),
                font.size(),
                0U,
                nullptr,
                0U,
                &context) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(context != nullptr);

    const std::array<std::u32string_view, 8U> samples{{
        U"Hello World!",
        U"AVATAR WAVE To Yo LT Va Te",
        U"123,456.78 ms (94.2%)",
        U"Card #42 - Ada Lovelace",
        U"office fjord efficient flow",
        U"1/2 + 3/4 = 5/4",
        U"by Ada Lovelace",
        U"0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ abcdefghijklmnopqrstuvwxyz",
    }};

    for (const auto sample : samples) {
        const auto input = utf32_scalars(sample);
        progpu_native_text_shape_request full_req{};
        full_req.struct_size = sizeof(full_req);
        full_req.abi_version = PROGPU_NATIVE_ABI_VERSION;
        full_req.font_data = font.data();
        full_req.font_size = font.size();
        full_req.input = input.data();
        full_req.input_count = static_cast<std::uint32_t>(input.size());
        full_req.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;

        progpu_native_text_shape_requirements full_reqs{};
        full_reqs.struct_size = sizeof(full_reqs);
        require(progpu_native_text_get_shape_requirements(&full_req, &full_reqs) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        std::vector<progpu_native_text_shaping_glyph> expected(full_reqs.glyph_capacity);
        std::vector<std::uint8_t> full_scratch(static_cast<std::size_t>(full_reqs.scratch_bytes));
        progpu_native_text_shape_result full_res{};
        full_res.struct_size = sizeof(full_res);
        require(progpu_native_text_shape(
                    &full_req,
                    expected.data(),
                    static_cast<std::uint32_t>(expected.size()),
                    full_scratch.empty() ? nullptr : full_scratch.data(),
                    full_scratch.size(),
                    &full_res) == PROGPU_NATIVE_STATUS_SUCCESS);
        expected.resize(full_res.glyph_count);

        progpu_native_text_shape_request ctx_req = full_req;
        ctx_req.font_data = nullptr;
        ctx_req.font_size = 0U;
        progpu_native_text_shape_requirements ctx_reqs{};
        ctx_reqs.struct_size = sizeof(ctx_reqs);
        require(progpu_native_text_context_get_shape_requirements(context, &ctx_req, &ctx_reqs) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        std::vector<progpu_native_text_shaping_glyph> actual(ctx_reqs.glyph_capacity);
        std::vector<std::uint8_t> ctx_scratch(static_cast<std::size_t>(ctx_reqs.scratch_bytes));
        progpu_native_text_shape_result ctx_res{};
        ctx_res.struct_size = sizeof(ctx_res);
        require(progpu_native_text_context_shape(
                    context,
                    &ctx_req,
                    actual.data(),
                    static_cast<std::uint32_t>(actual.size()),
                    ctx_scratch.empty() ? nullptr : ctx_scratch.data(),
                    ctx_scratch.size(),
                    &ctx_res) == PROGPU_NATIVE_STATUS_SUCCESS);
        actual.resize(ctx_res.glyph_count);

        require(actual.size() == expected.size());
        for (std::size_t i = 0U; i < actual.size(); ++i) {
            require(actual[i].glyph_id == expected[i].glyph_id &&
                actual[i].code_point == expected[i].code_point &&
                actual[i].cluster == expected[i].cluster &&
                actual[i].flags == expected[i].flags &&
                actual[i].advance_x == expected[i].advance_x &&
                actual[i].advance_y == expected[i].advance_y &&
                actual[i].offset_x == expected[i].offset_x &&
                actual[i].offset_y == expected[i].offset_y);
        }
    }

    // Verify zero-scratch fast path engages for plain non-ligature ASCII.
    const auto fast_input = utf32_scalars(U"AVATAR WAVE 123.45");
    progpu_native_text_shape_request fast_req{};
    fast_req.struct_size = sizeof(fast_req);
    fast_req.abi_version = PROGPU_NATIVE_ABI_VERSION;
    fast_req.input = fast_input.data();
    fast_req.input_count = static_cast<std::uint32_t>(fast_input.size());
    fast_req.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
    progpu_native_text_shape_requirements fast_reqs{};
    fast_reqs.struct_size = sizeof(fast_reqs);
    require(progpu_native_text_context_get_shape_requirements(context, &fast_req, &fast_reqs) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(fast_reqs.scratch_bytes == 0U && fast_reqs.glyph_capacity == fast_input.size());

    progpu_native_text_context_destroy(context);
}

void shared_font_context_releases_once_and_never_on_failure() {
    struct release_tracker {
        int calls = 0;
    };
    auto release_fn = [](void* owner) {
        auto* tracker = static_cast<release_tracker*>(owner);
        if (tracker != nullptr) {
            ++tracker->calls;
        }
    };

    const auto inter_bytes = read_file(PROGPU_NATIVE_TEST_INTER_FONT);
    const auto noto_bytes = read_file(PROGPU_NATIVE_TEST_NOTO_CFF_FONT);
    require(!inter_bytes.empty() && !noto_bytes.empty());

    // 1. Failing create_shared calls must NEVER invoke release.
    release_tracker fail_tracker{};
    progpu_native_text_context* bad_ctx = nullptr;
    require(progpu_native_text_context_create_shared(
                PROGPU_NATIVE_ABI_VERSION + 1U,
                inter_bytes.data(),
                inter_bytes.size(),
                0U,
                nullptr,
                0U,
                &fail_tracker,
                release_fn,
                &bad_ctx) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    require(bad_ctx == nullptr && fail_tracker.calls == 0);

    const std::array<std::uint8_t, 8U> corrupt_font{0U, 1U, 2U, 3U, 4U, 5U, 6U, 7U};
    require(progpu_native_text_context_create_shared(
                PROGPU_NATIVE_ABI_VERSION,
                corrupt_font.data(),
                corrupt_font.size(),
                0U,
                nullptr,
                0U,
                &fail_tracker,
                release_fn,
                &bad_ctx) != PROGPU_NATIVE_STATUS_SUCCESS);
    require(bad_ctx == nullptr && fail_tracker.calls == 0);

    require(progpu_native_text_context_create_shared(
                PROGPU_NATIVE_ABI_VERSION,
                inter_bytes.data(),
                inter_bytes.size(),
                99U,
                nullptr,
                0U,
                &fail_tracker,
                release_fn,
                &bad_ctx) != PROGPU_NATIVE_STATUS_SUCCESS);
    require(bad_ctx == nullptr && fail_tracker.calls == 0);

    // 2. Successful create_shared + add_shared_fallback_font shapes identically
    // to copying context and invokes each release callback exactly once on destroy.
    release_tracker primary_tracker{};
    release_tracker fallback_tracker{};
    release_tracker bad_fallback_tracker{};
    progpu_native_text_context* shared_ctx = nullptr;
    require(progpu_native_text_context_create_shared(
                PROGPU_NATIVE_ABI_VERSION,
                inter_bytes.data(),
                inter_bytes.size(),
                0U,
                nullptr,
                0U,
                &primary_tracker,
                release_fn,
                &shared_ctx) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(shared_ctx != nullptr && primary_tracker.calls == 0);

    std::uint32_t bad_index = 999U;
    require(progpu_native_text_context_add_shared_fallback_font(
                shared_ctx,
                corrupt_font.data(),
                corrupt_font.size(),
                0U,
                100U,
                &bad_fallback_tracker,
                release_fn,
                &bad_index) != PROGPU_NATIVE_STATUS_SUCCESS);
    require(bad_index == 0U && bad_fallback_tracker.calls == 0);

    std::uint32_t fallback_index = 0U;
    require(progpu_native_text_context_add_shared_fallback_font(
                shared_ctx,
                noto_bytes.data(),
                noto_bytes.size(),
                0U,
                200U,
                &fallback_tracker,
                release_fn,
                &fallback_index) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(fallback_index == 1U && fallback_tracker.calls == 0);

    // Compare shaping output against a standard copying context.
    progpu_native_text_context* copied_ctx = nullptr;
    require(progpu_native_text_context_create(
                PROGPU_NATIVE_ABI_VERSION,
                inter_bytes.data(),
                inter_bytes.size(),
                0U,
                nullptr,
                0U,
                &copied_ctx) == PROGPU_NATIVE_STATUS_SUCCESS);

    const auto input = utf32_scalars(U"Shared font bytes 123");
    progpu_native_text_shape_request req{};
    req.struct_size = sizeof(req);
    req.abi_version = PROGPU_NATIVE_ABI_VERSION;
    req.input = input.data();
    req.input_count = static_cast<std::uint32_t>(input.size());
    req.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;

    progpu_native_text_shape_requirements s_reqs{}, c_reqs{};
    s_reqs.struct_size = sizeof(s_reqs);
    c_reqs.struct_size = sizeof(c_reqs);
    require(progpu_native_text_context_get_shape_requirements(shared_ctx, &req, &s_reqs) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(progpu_native_text_context_get_shape_requirements(copied_ctx, &req, &c_reqs) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(s_reqs.glyph_capacity == c_reqs.glyph_capacity);

    std::vector<progpu_native_text_shaping_glyph> s_glyphs(s_reqs.glyph_capacity);
    std::vector<progpu_native_text_shaping_glyph> c_glyphs(c_reqs.glyph_capacity);
    std::vector<std::uint8_t> s_scratch(static_cast<std::size_t>(s_reqs.scratch_bytes));
    std::vector<std::uint8_t> c_scratch(static_cast<std::size_t>(c_reqs.scratch_bytes));
    progpu_native_text_shape_result s_res{}, c_res{};
    s_res.struct_size = sizeof(s_res);
    c_res.struct_size = sizeof(c_res);
    require(progpu_native_text_context_shape(
                shared_ctx, &req, s_glyphs.data(), static_cast<std::uint32_t>(s_glyphs.size()),
                s_scratch.empty() ? nullptr : s_scratch.data(), s_scratch.size(), &s_res) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(progpu_native_text_context_shape(
                copied_ctx, &req, c_glyphs.data(), static_cast<std::uint32_t>(c_glyphs.size()),
                c_scratch.empty() ? nullptr : c_scratch.data(), c_scratch.size(), &c_res) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    require(s_res.glyph_count == c_res.glyph_count && s_res.glyph_count > 0U);
    for (std::uint32_t i = 0U; i < s_res.glyph_count; ++i) {
        require(s_glyphs[i].glyph_id == c_glyphs[i].glyph_id &&
            s_glyphs[i].advance_x == c_glyphs[i].advance_x);
    }

    progpu_native_text_context_destroy(copied_ctx);
    require(primary_tracker.calls == 0 && fallback_tracker.calls == 0);
    progpu_native_text_context_destroy(shared_ctx);
    require(primary_tracker.calls == 1 && fallback_tracker.calls == 1);

    // 3. Null release callback is valid and safe to destroy.
    progpu_native_text_context* null_rel_ctx = nullptr;
    require(progpu_native_text_context_create_shared(
                PROGPU_NATIVE_ABI_VERSION,
                inter_bytes.data(),
                inter_bytes.size(),
                0U,
                nullptr,
                0U,
                nullptr,
                nullptr,
                &null_rel_ctx) == PROGPU_NATIVE_STATUS_SUCCESS);
    require(null_rel_ctx != nullptr);
    progpu_native_text_context_destroy(null_rel_ctx);
}

std::vector<std::uint8_t> build_multi_expansion_font(bool with_ligature) {
    auto push_be16 = [](std::vector<std::uint8_t>& out, std::uint16_t v) {
        out.push_back(static_cast<std::uint8_t>((v >> 8U) & 0xFFU));
        out.push_back(static_cast<std::uint8_t>(v & 0xFFU));
    };
    auto push_be32 = [](std::vector<std::uint8_t>& out, std::uint32_t v) {
        out.push_back(static_cast<std::uint8_t>((v >> 24U) & 0xFFU));
        out.push_back(static_cast<std::uint8_t>((v >> 16U) & 0xFFU));
        out.push_back(static_cast<std::uint8_t>((v >> 8U) & 0xFFU));
        out.push_back(static_cast<std::uint8_t>(v & 0xFFU));
    };
    std::vector<std::uint8_t> head(54U, 0U);
    head[18] = 0x03U; head[19] = 0xE8U; // unitsPerEm = 1000
    std::vector<std::uint8_t> hhea(36U, 0U);
    hhea[35] = 8U; // numberOfHMetrics = 8
    std::vector<std::uint8_t> maxp{0x00U, 0x00U, 0x50U, 0x00U, 0x00U, 0x08U};
    std::vector<std::uint8_t> hmtx;
    for (int i = 0; i < 8; ++i) { push_be16(hmtx, 500U); push_be16(hmtx, 0U); }

    std::vector<std::uint8_t> cmap;
    push_be16(cmap, 0U); push_be16(cmap, 1U);
    push_be16(cmap, 3U); push_be16(cmap, 1U); push_be32(cmap, 12U);
    std::vector<std::uint8_t> sub;
    push_be16(sub, 4U); push_be16(sub, 0U); push_be16(sub, 0U);
    push_be16(sub, 4U); push_be16(sub, 2U); push_be16(sub, 0U); push_be16(sub, 2U);
    push_be16(sub, 0x0061U); push_be16(sub, 0xFFFFU); push_be16(sub, 0U);
    push_be16(sub, 0x0061U); push_be16(sub, 0xFFFFU);
    push_be16(sub, static_cast<std::uint16_t>(1 - 0x0061)); push_be16(sub, 1U);
    push_be16(sub, 0U); push_be16(sub, 0U);
    const auto sub_len = static_cast<std::uint16_t>(sub.size());
    sub[2] = static_cast<std::uint8_t>(sub_len >> 8U);
    sub[3] = static_cast<std::uint8_t>(sub_len & 0xFFU);
    cmap.insert(cmap.end(), sub.begin(), sub.end());

    std::vector<std::uint8_t> gsub;
    const std::uint16_t lookup_list_off = with_ligature ? 46U : 44U;
    push_be16(gsub, 1U); push_be16(gsub, 0U);
    push_be16(gsub, 10U); push_be16(gsub, 30U); push_be16(gsub, lookup_list_off);
    push_be16(gsub, 1U);
    gsub.insert(gsub.end(), {'l', 'a', 't', 'n'});
    push_be16(gsub, 8U); push_be16(gsub, 4U); push_be16(gsub, 0U);
    push_be16(gsub, 0U); push_be16(gsub, 0xFFFFU); push_be16(gsub, 1U); push_be16(gsub, 0U);
    push_be16(gsub, 1U);
    gsub.insert(gsub.end(), {'l', 'i', 'g', 'a'});
    push_be16(gsub, 8U); push_be16(gsub, 0U);
    if (with_ligature) { push_be16(gsub, 2U); push_be16(gsub, 0U); push_be16(gsub, 1U); }
    else { push_be16(gsub, 1U); push_be16(gsub, 0U); }

    std::vector<std::uint8_t> l0;
    push_be16(l0, 2U); push_be16(l0, 0U); push_be16(l0, 1U); push_be16(l0, 8U);
    push_be16(l0, 1U); push_be16(l0, 8U); push_be16(l0, 1U); push_be16(l0, 14U);
    push_be16(l0, 1U); push_be16(l0, 1U); push_be16(l0, 1U);
    push_be16(l0, 4U); push_be16(l0, 2U); push_be16(l0, 3U); push_be16(l0, 4U); push_be16(l0, 5U);

    std::vector<std::uint8_t> l1;
    if (with_ligature) {
        push_be16(l1, 4U); push_be16(l1, 0U); push_be16(l1, 1U); push_be16(l1, 8U);
        push_be16(l1, 1U); push_be16(l1, 8U); push_be16(l1, 1U); push_be16(l1, 14U);
        push_be16(l1, 1U); push_be16(l1, 1U); push_be16(l1, 2U);
        push_be16(l1, 1U); push_be16(l1, 4U);
        push_be16(l1, 6U); push_be16(l1, 2U); push_be16(l1, 3U);
        push_be16(gsub, 2U); push_be16(gsub, 6U); push_be16(gsub, static_cast<std::uint16_t>(6U + l0.size()));
        gsub.insert(gsub.end(), l0.begin(), l0.end());
        gsub.insert(gsub.end(), l1.begin(), l1.end());
    } else {
        push_be16(gsub, 1U); push_be16(gsub, 4U);
        gsub.insert(gsub.end(), l0.begin(), l0.end());
    }

    struct table_entry { char tag[4]; std::vector<std::uint8_t> bytes; };
    std::vector<table_entry> tables{
        {{'G','S','U','B'}, std::move(gsub)},
        {{'c','m','a','p'}, std::move(cmap)},
        {{'h','e','a','d'}, std::move(head)},
        {{'h','h','e','a'}, std::move(hhea)},
        {{'h','m','t','x'}, std::move(hmtx)},
        {{'m','a','x','p'}, std::move(maxp)},
    };
    std::vector<std::uint8_t> sfnt;
    const auto count = static_cast<std::uint16_t>(tables.size());
    push_be32(sfnt, 0x00010000U);
    push_be16(sfnt, count); push_be16(sfnt, 64U); push_be16(sfnt, 2U);
    push_be16(sfnt, static_cast<std::uint16_t>(count * 16U - 64U));
    std::uint32_t offset = 12U + static_cast<std::uint32_t>(tables.size()) * 16U;
    for (const auto& t : tables) {
        sfnt.insert(sfnt.end(), t.tag, t.tag + 4);
        push_be32(sfnt, 0U);
        push_be32(sfnt, offset);
        push_be32(sfnt, static_cast<std::uint32_t>(t.bytes.size()));
        offset += (static_cast<std::uint32_t>(t.bytes.size()) + 3U) & ~3U;
    }
    for (const auto& t : tables) {
        sfnt.insert(sfnt.end(), t.bytes.begin(), t.bytes.end());
        while ((sfnt.size() & 3U) != 0U) sfnt.push_back(0U);
    }
    return sfnt;
}

void multi_glyph_gsub_expansion_past_3x_recovers_in_shape_core() {
    const progpu_native_text_scalar scalar{'a', 0U, 1U, 0U, 0U, 0U};

    // Case 1: 1 scalar expands to 4 glyphs mid-GSUB, then ligates back to 3 (fits caller buffer!).
    {
        const auto font = build_multi_expansion_font(true);
        progpu_native_text_shape_request req{};
        req.struct_size = sizeof(req);
        req.abi_version = PROGPU_NATIVE_ABI_VERSION;
        req.font_data = font.data();
        req.font_size = font.size();
        req.input = &scalar;
        req.input_count = 1U;
        req.unicode_script = 0x6C61746EU; // 'latn'
        req.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
        progpu_native_text_shape_requirements reqs{};
        reqs.struct_size = sizeof(reqs);
        require(progpu_native_text_get_shape_requirements(&req, &reqs) == PROGPU_NATIVE_STATUS_SUCCESS);
        require(reqs.glyph_capacity == 3U);
        std::vector<progpu_native_text_shaping_glyph> glyphs(reqs.glyph_capacity);
        std::vector<std::uint8_t> scratch(static_cast<std::size_t>(reqs.scratch_bytes));
        progpu_native_text_shape_result res{};
        res.struct_size = sizeof(res);
        require(progpu_native_text_shape(&req, glyphs.data(), static_cast<std::uint32_t>(glyphs.size()),
            scratch.data(), scratch.size(), &res) == PROGPU_NATIVE_STATUS_SUCCESS);
        require(res.glyph_count == 3U && glyphs[0].glyph_id == 6U && glyphs[1].glyph_id == 4U && glyphs[2].glyph_id == 5U);
    }

    // Case 2: 1 scalar expands to 4 final glyphs (> 3x caller buffer): reports required count 4 and succeeds on retry.
    {
        const auto font = build_multi_expansion_font(false);
        progpu_native_text_shape_request req{};
        req.struct_size = sizeof(req);
        req.abi_version = PROGPU_NATIVE_ABI_VERSION;
        req.font_data = font.data();
        req.font_size = font.size();
        req.input = &scalar;
        req.input_count = 1U;
        req.unicode_script = 0x6C61746EU;
        req.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
        progpu_native_text_shape_requirements reqs{};
        reqs.struct_size = sizeof(reqs);
        require(progpu_native_text_get_shape_requirements(&req, &reqs) == PROGPU_NATIVE_STATUS_SUCCESS);
        std::vector<progpu_native_text_shaping_glyph> small_glyphs(reqs.glyph_capacity);
        std::vector<std::uint8_t> scratch(static_cast<std::size_t>(reqs.scratch_bytes));
        progpu_native_text_shape_result res{};
        res.struct_size = sizeof(res);
        require(progpu_native_text_shape(&req, small_glyphs.data(), static_cast<std::uint32_t>(small_glyphs.size()),
            scratch.data(), scratch.size(), &res) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
        require(res.glyph_count == 4U);
        std::vector<progpu_native_text_shaping_glyph> exact_glyphs(res.glyph_count);
        res = {};
        res.struct_size = sizeof(res);
        require(progpu_native_text_shape(&req, exact_glyphs.data(), static_cast<std::uint32_t>(exact_glyphs.size()),
            scratch.data(), scratch.size(), &res) == PROGPU_NATIVE_STATUS_SUCCESS);
        require(res.glyph_count == 4U && exact_glyphs[0].glyph_id == 2U && exact_glyphs[3].glyph_id == 5U);
    }

    // Case 3: Real macOS NotoNastaliq.ttc U+063B/U+063C/U+063D/U+06B3 when installed.
    std::ifstream nastaliq_stream("/System/Library/Fonts/NotoNastaliq.ttc", std::ios::binary | std::ios::ate);
    if (nastaliq_stream.good()) {
        const std::streamoff size = nastaliq_stream.tellg();
        std::vector<std::uint8_t> font(size > 0 ? static_cast<std::size_t>(size) : 0U);
        nastaliq_stream.seekg(0, std::ios::beg);
        if (!font.empty()) {
            nastaliq_stream.read(reinterpret_cast<char*>(font.data()), size);
        }
        const std::array<std::uint32_t, 4U> cps{0x063BU, 0x063CU, 0x063DU, 0x06B3U};
        for (const std::uint32_t cp : cps) {
            const progpu_native_text_scalar s{cp, 0U, 1U, 0U, 0U, 0U};
            progpu_native_text_shape_request req{};
            req.struct_size = sizeof(req);
            req.abi_version = PROGPU_NATIVE_ABI_VERSION;
            req.font_data = font.data();
            req.font_size = font.size();
            req.input = &s;
            req.input_count = 1U;
            req.unicode_script = 0x61726162U; // 'arab'
            req.direction = PROGPU_NATIVE_TEXT_DIRECTION_RIGHT_TO_LEFT;
            progpu_native_text_shape_requirements reqs{};
            reqs.struct_size = sizeof(reqs);
            require(progpu_native_text_get_shape_requirements(&req, &reqs) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(reqs.glyph_capacity >= 8U);
            std::vector<progpu_native_text_shaping_glyph> glyphs(reqs.glyph_capacity);
            std::vector<std::uint8_t> scratch(static_cast<std::size_t>(reqs.scratch_bytes));
            progpu_native_text_shape_result res{};
            res.struct_size = sizeof(res);
            require(progpu_native_text_shape(&req, glyphs.data(), static_cast<std::uint32_t>(glyphs.size()),
                scratch.data(), scratch.size(), &res) == PROGPU_NATIVE_STATUS_SUCCESS);
            require(res.glyph_count > 0U);
        }
    }
}

} // namespace

int main() {
    language_tags_use_the_native_open_type_resolver();
    bulk_shape_is_deterministic_and_caller_owned();
    unsafe_to_concat_covers_contexts_that_did_not_match();
    plain_ascii_fast_path_matches_full_shaper_bit_for_bit();
    shared_font_context_releases_once_and_never_on_failure();
    multi_glyph_gsub_expansion_past_3x_recovers_in_shape_core();
    return 0;
}
