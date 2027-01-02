#include "progpu_native.h"
#include "progpu_native_group_tree.hpp"
#include "progpu_native_scene.hpp"
#include "progpu_native_scene_builder.hpp"
#include "progpu_native_semantic_group_pages.hpp"
#include "progpu_native_text.hpp"

#include <algorithm>
#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

void require(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "progpu_native_font_alias_and_group_tests failed: %s\n", message);
        std::exit(1);
    }
}

void write_u16_be(std::vector<std::byte>& data, std::size_t offset, std::uint16_t value) {
    data[offset] = static_cast<std::byte>((value >> 8U) & 0xFFU);
    data[offset + 1U] = static_cast<std::byte>(value & 0xFFU);
}

void write_u32_be(std::vector<std::byte>& data, std::size_t offset, std::uint32_t value) {
    data[offset] = static_cast<std::byte>((value >> 24U) & 0xFFU);
    data[offset + 1U] = static_cast<std::byte>((value >> 16U) & 0xFFU);
    data[offset + 2U] = static_cast<std::byte>((value >> 8U) & 0xFFU);
    data[offset + 3U] = static_cast<std::byte>(value & 0xFFU);
}

std::size_t align4(std::size_t value) noexcept {
    return (value + 3U) & ~std::size_t{3U};
}

struct sfnt_table final {
    std::uint32_t tag = 0U;
    std::vector<std::byte> bytes{};
};

constexpr std::uint32_t make_tag(char a, char b, char c, char d) noexcept {
    return (static_cast<std::uint32_t>(static_cast<unsigned char>(a)) << 24U) |
        (static_cast<std::uint32_t>(static_cast<unsigned char>(b)) << 16U) |
        (static_cast<std::uint32_t>(static_cast<unsigned char>(c)) << 8U) |
        static_cast<std::uint32_t>(static_cast<unsigned char>(d));
}

std::vector<std::byte> encode_utf16_be_ascii(std::string_view text) {
    std::vector<std::byte> out(text.size() * 2U, std::byte{0});
    for (std::size_t index = 0U; index < text.size(); ++index) {
        out[index * 2U + 1U] = static_cast<std::byte>(static_cast<unsigned char>(text[index]));
    }
    return out;
}

std::vector<std::byte> make_name_table(std::string_view family_name, std::string_view full_name) {
    const auto family_utf16 = encode_utf16_be_ascii(family_name);
    const auto full_utf16 = encode_utf16_be_ascii(full_name);
    constexpr std::uint16_t record_count = 2U;
    constexpr std::uint16_t string_offset = 6U + record_count * 12U;
    std::vector<std::byte> table(string_offset + family_utf16.size() + full_utf16.size(), std::byte{0});
    write_u16_be(table, 0U, 0U);
    write_u16_be(table, 2U, record_count);
    write_u16_be(table, 4U, string_offset);

    // Record 0: nameID 1 (Font Family name), platform 3 (Windows), encoding 1 (Unicode BMP), en-US (0x0409)
    write_u16_be(table, 6U, 3U);
    write_u16_be(table, 8U, 1U);
    write_u16_be(table, 10U, 0x0409U);
    write_u16_be(table, 12U, 1U);
    write_u16_be(table, 14U, static_cast<std::uint16_t>(family_utf16.size()));
    write_u16_be(table, 16U, 0U);

    // Record 1: nameID 4 (Full font name)
    write_u16_be(table, 18U, 3U);
    write_u16_be(table, 20U, 1U);
    write_u16_be(table, 22U, 0x0409U);
    write_u16_be(table, 24U, 4U);
    write_u16_be(table, 26U, static_cast<std::uint16_t>(full_utf16.size()));
    write_u16_be(table, 28U, static_cast<std::uint16_t>(family_utf16.size()));

    std::memcpy(table.data() + string_offset, family_utf16.data(), family_utf16.size());
    std::memcpy(table.data() + string_offset + family_utf16.size(), full_utf16.data(), full_utf16.size());
    return table;
}

// Format 4 cmap mapping [start_code, end_code] linearly to glyph IDs [1, end - start + 1].
std::vector<std::byte> make_cmap_table(std::uint16_t start_code, std::uint16_t end_code) {
    constexpr std::uint16_t seg_count = 2U;
    constexpr std::uint16_t seg_count_x2 = seg_count * 2U;
    constexpr std::uint16_t subtable_length = 14U + seg_count_x2 * 4U + 2U;
    constexpr std::uint32_t subtable_offset = 12U;
    std::vector<std::byte> table(subtable_offset + subtable_length, std::byte{0});

    write_u16_be(table, 0U, 0U);  // version
    write_u16_be(table, 2U, 1U);  // numTables
    write_u16_be(table, 4U, 3U);  // platformID = Windows
    write_u16_be(table, 6U, 1U);  // encodingID = Unicode BMP
    write_u32_be(table, 8U, subtable_offset);

    const std::size_t base = subtable_offset;
    write_u16_be(table, base + 0U, 4U);  // format 4
    write_u16_be(table, base + 2U, subtable_length);
    write_u16_be(table, base + 4U, 0U);
    write_u16_be(table, base + 6U, seg_count_x2);
    write_u16_be(table, base + 8U, 4U);   // searchRange
    write_u16_be(table, base + 10U, 1U);  // entrySelector
    write_u16_be(table, base + 12U, 0U);  // rangeShift

    // endCode[2]
    write_u16_be(table, base + 14U, end_code);
    write_u16_be(table, base + 16U, 0xFFFFU);
    // reservedPad
    write_u16_be(table, base + 18U, 0U);
    // startCode[2]
    write_u16_be(table, base + 20U, start_code);
    write_u16_be(table, base + 22U, 0xFFFFU);
    // idDelta[2]: (code + delta) mod 65536 == (code - start_code + 1)
    const auto delta = static_cast<std::uint16_t>(1U - start_code);
    write_u16_be(table, base + 24U, delta);
    write_u16_be(table, base + 26U, 1U);
    // idRangeOffset[2] = 0, 0
    write_u16_be(table, base + 28U, 0U);
    write_u16_be(table, base + 30U, 0U);
    return table;
}

std::vector<std::byte> make_synthetic_sfnt(
    std::string_view family_name,
    std::string_view full_name,
    std::uint16_t weight = 400U,
    bool italic = false,
    std::uint16_t cmap_start = 0x0041U,
    std::uint16_t cmap_end = 0x005AU) {
    std::vector<sfnt_table> tables;

    std::vector<std::byte> head(54U, std::byte{0});
    write_u32_be(head, 0U, 0x00010000U);
    write_u32_be(head, 12U, 0x5F0F3CF5U);
    write_u16_be(head, 18U, 1000U);
    write_u16_be(head, 44U, italic ? 0x0002U : 0x0000U);
    tables.push_back(sfnt_table{make_tag('h', 'e', 'a', 'd'), std::move(head)});

    std::vector<std::byte> os2(68U, std::byte{0});
    write_u16_be(os2, 0U, 4U);
    write_u16_be(os2, 4U, weight);
    write_u16_be(os2, 6U, 5U);
    write_u16_be(os2, 62U, italic ? 0x0001U : 0x0040U);
    tables.push_back(sfnt_table{make_tag('O', 'S', '/', '2'), std::move(os2)});

    tables.push_back(sfnt_table{make_tag('n', 'a', 'm', 'e'), make_name_table(family_name, full_name)});
    tables.push_back(sfnt_table{make_tag('c', 'm', 'a', 'p'), make_cmap_table(cmap_start, cmap_end)});

    std::sort(tables.begin(), tables.end(), [](const sfnt_table& a, const sfnt_table& b) {
        return a.tag < b.tag;
    });

    const std::size_t directory_size = 12U + tables.size() * 16U;
    std::size_t total_size = align4(directory_size);
    for (const auto& table : tables) {
        total_size = align4(total_size + table.bytes.size());
    }
    std::vector<std::byte> font(total_size, std::byte{0});
    write_u32_be(font, 0U, 0x00010000U);
    write_u16_be(font, 4U, static_cast<std::uint16_t>(tables.size()));

    std::size_t cursor = align4(directory_size);
    for (std::size_t index = 0U; index < tables.size(); ++index) {
        const std::size_t record = 12U + index * 16U;
        write_u32_be(font, record, tables[index].tag);
        write_u32_be(font, record + 4U, 0U);
        write_u32_be(font, record + 8U, static_cast<std::uint32_t>(cursor));
        write_u32_be(font, record + 12U, static_cast<std::uint32_t>(tables[index].bytes.size()));
        std::memcpy(font.data() + cursor, tables[index].bytes.data(), tables[index].bytes.size());
        cursor = align4(cursor + tables[index].bytes.size());
    }
    return font;
}

class temp_directory final {
public:
    explicit temp_directory(std::string_view prefix) {
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        path_ = std::filesystem::temp_directory_path() /
            (std::string(prefix) + "-" + std::to_string(stamp));
        std::filesystem::create_directories(path_);
    }

    ~temp_directory() {
        std::error_code ignored;
        std::filesystem::remove_all(path_, ignored);
    }

    temp_directory(const temp_directory&) = delete;
    temp_directory& operator=(const temp_directory&) = delete;

    const std::filesystem::path& path() const noexcept { return path_; }

    void write_font(
        std::string_view file_name,
        std::string_view family_name,
        std::string_view full_name,
        std::uint16_t weight = 400U,
        bool italic = false,
        std::uint16_t cmap_start = 0x0041U,
        std::uint16_t cmap_end = 0x005AU) const {
        const auto bytes = make_synthetic_sfnt(family_name, full_name, weight, italic, cmap_start, cmap_end);
        std::ofstream output(path_ / std::string(file_name), std::ios::binary);
        output.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
        require(output.good(), "failed to write synthetic font fixture");
    }

private:
    std::filesystem::path path_{};
};

std::string matched_family(
    const progpu::native::text::system_font_catalog& catalog,
    std::string_view request,
    progpu::native::text::font_style_request style = {},
    std::uint16_t* out_weight = nullptr) {
    std::uint32_t index = 0U;
    progpu::native::text::font_catalog_error error = progpu::native::text::font_catalog_error::invalid_font;
    require(catalog.try_match_family(request, style, index, &error), "expected font family match");
    require(error == progpu::native::text::font_catalog_error::none, "expected no catalog error");
    progpu::native::text::font_catalog_face_info info{};
    require(catalog.try_get_face_info(index, info), "expected valid face info");
    if (out_weight != nullptr) {
        *out_weight = info.weight;
    }
    return std::string(info.family_name);
}

void test_generic_and_cross_platform_font_aliases() {
    using namespace progpu::native::text;

    // 1. Cross-platform fallback when only a compact portable font set is installed.
    {
        temp_directory dir("progpu-font-aliases-minimal");
        dir.write_font("inter-regular.ttf", "Inter", "Inter Regular", 400U);
        dir.write_font("inter-bold.ttf", "Inter", "Inter Bold", 700U);
        dir.write_font("liberation-serif.ttf", "Liberation Serif", "Liberation Serif Regular", 400U);
        dir.write_font("liberation-mono.ttf", "Liberation Mono", "Liberation Mono Regular", 400U);
        dir.write_font("noto-emoji.ttf", "Noto Color Emoji", "Noto Color Emoji", 400U, false, 0x2600U, 0x2605U);

        system_font_catalog catalog;
        const std::string dir_str = dir.path().string();
        const std::array<std::string_view, 1U> dirs{dir_str};
        font_catalog_error error{};
        require(catalog.try_discover_fonts(dirs, nullptr, &error), "discover minimal alias catalog");
        require(catalog.face_count() == 5U, "minimal alias catalog face count");

        // Generic CSS / UI families (mixed case) resolve cleanly.
        require(matched_family(catalog, "sans-serif") == "Inter", "sans-serif -> Inter");
        require(matched_family(catalog, "Sans-Serif") == "Inter", "Sans-Serif -> Inter");
        require(matched_family(catalog, "system-ui") == "Inter", "system-ui -> Inter");
        require(matched_family(catalog, "ui-sans-serif") == "Inter", "ui-sans-serif -> Inter");
        require(matched_family(catalog, "serif") == "Liberation Serif", "serif -> Liberation Serif");
        require(matched_family(catalog, "ui-serif") == "Liberation Serif", "ui-serif -> Liberation Serif");
        require(matched_family(catalog, "monospace") == "Liberation Mono", "monospace -> Liberation Mono");
        require(matched_family(catalog, "UI-MONOSPACE") == "Liberation Mono", "UI-MONOSPACE -> Liberation Mono");
        require(matched_family(catalog, "emoji") == "Noto Color Emoji", "emoji -> Noto Color Emoji");

        // Cross-platform UI aliases resolve cleanly and preserve requested weight.
        std::uint16_t bold_weight = 0U;
        require(matched_family(catalog, "Segoe UI", font_style_request{700, 5, font_provider_slant::normal}, &bold_weight) == "Inter",
            "Segoe UI bold -> Inter");
        require(bold_weight == 700U, "Segoe UI bold selects weight 700");
        require(matched_family(catalog, "SEGOE UI") == "Inter", "SEGOE UI -> Inter");
        require(matched_family(catalog, "Helvetica Neue") == "Inter", "Helvetica Neue -> Inter");
        require(matched_family(catalog, "SF Pro") == "Inter", "SF Pro -> Inter");
        require(matched_family(catalog, "SF Pro Text") == "Inter", "SF Pro Text -> Inter");
        require(matched_family(catalog, "SF Pro Display") == "Inter", "SF Pro Display -> Inter");
        require(matched_family(catalog, ".appleSystemUIFont") == "Inter", ".appleSystemUIFont -> Inter");
        require(matched_family(catalog, "Consolas") == "Liberation Mono", "Consolas -> Liberation Mono");
        require(matched_family(catalog, "Menlo") == "Liberation Mono", "Menlo -> Liberation Mono");
        require(matched_family(catalog, "Times New Roman") == "Liberation Serif", "Times New Roman -> Liberation Serif");

        // Quoted and whitespace-padded aliases normalize cleanly (CSS font-family syntax).
        require(matched_family(catalog, "  'sans-serif'  ") == "Inter", "'sans-serif' -> Inter");
        require(matched_family(catalog, "\t\"Segoe UI\"\r\n") == "Inter", "\"Segoe UI\" -> Inter");
        require(matched_family(catalog, " 'Inter' ") == "Inter", "quoted exact 'Inter' -> Inter");
        require(matched_family(catalog, "-apple-system") == "Inter", "-apple-system -> Inter");
        require(matched_family(catalog, "BlinkMacSystemFont") == "Inter", "BlinkMacSystemFont -> Inter");
        require(matched_family(catalog, "'-apple-system'") == "Inter", "quoted '-apple-system' -> Inter");

        // All 16 FerroUI parity aliases resolve cleanly.
        for (const std::string_view sans_alias : std::array<std::string_view, 4>{
                 "Tahoma", "Verdana", "Ubuntu", "Cantarell"}) {
            require(matched_family(catalog, sans_alias) == "Inter", "new sans alias -> Inter");
        }
        for (const std::string_view serif_alias : std::array<std::string_view, 2>{
                 "Garamond", "Palatino"}) {
            require(matched_family(catalog, serif_alias) == "Liberation Serif",
                "new serif alias -> Liberation Serif");
        }
        for (const std::string_view mono_alias : std::array<std::string_view, 6>{
                 "JetBrains Mono", "Fira Code", "Ubuntu Mono",
                 "Droid Sans Mono", "Roboto Mono", "Lucida Console"}) {
            require(matched_family(catalog, mono_alias) == "Liberation Mono",
                "new mono alias -> Liberation Mono");
        }
        for (const std::string_view emoji_alias : std::array<std::string_view, 4>{
                 "Apple Color Emoji", "Segoe UI Emoji", "Noto Color Emoji", "Noto Emoji"}) {
            require(matched_family(catalog, emoji_alias) == "Noto Color Emoji",
                "new emoji alias -> Noto Color Emoji");
        }

        // Character matching also honors family aliases before generic fallback.
        std::uint32_t char_index = 0U;
        std::uint16_t glyph = 0U;
        require(catalog.try_match_character(
                    "Segoe UI", font_style_request{700, 5, font_provider_slant::normal}, {}, 'A', 0U,
                    char_index, glyph, &error),
            "try_match_character via Segoe UI alias");
        font_catalog_face_info char_info{};
        require(catalog.try_get_face_info(char_index, char_info), "char match info");
        require(char_info.family_name == "Inter" && char_info.weight == 700U && glyph != 0U,
            "try_match_character resolved aliased Inter bold");

        // Mismatched quotes and unknown family still fail cleanly.
        std::uint32_t missing_index = 99U;
        require(!catalog.try_match_family("'sans-serif\"", font_style_request{}, missing_index, &error),
            "mismatched quotes must not match");
        require(!catalog.try_match_family("NonexistentCustomFamilyXYZ", font_style_request{}, missing_index, &error),
            "unknown family must not match");
        require(error == font_catalog_error::none, "unknown family leaves error none");
    }

    // 2. Deterministic candidate priority ordering when multiple fallback candidates exist.
    {
        temp_directory dir("progpu-font-aliases-priority");
        dir.write_font("dejavu-sans.ttf", "DejaVu Sans", "DejaVu Sans");
        dir.write_font("liberation-sans.ttf", "Liberation Sans", "Liberation Sans");
        dir.write_font("inter.ttf", "Inter", "Inter");
        dir.write_font("dejavu-serif.ttf", "DejaVu Serif", "DejaVu Serif");
        dir.write_font("liberation-serif.ttf", "Liberation Serif", "Liberation Serif");
        dir.write_font("dejavu-mono.ttf", "DejaVu Sans Mono", "DejaVu Sans Mono");
        dir.write_font("liberation-mono.ttf", "Liberation Mono", "Liberation Mono");

        system_font_catalog catalog;
        const std::string dir_str = dir.path().string();
        const std::array<std::string_view, 1U> dirs{dir_str};
        require(catalog.try_discover_fonts(dirs), "discover priority alias catalog");

        // Explicit cross-platform chains hold deterministically.
        require(matched_family(catalog, "Helvetica Neue") == "Liberation Sans",
            "Helvetica Neue prefers Liberation Sans over DejaVu Sans");
        require(matched_family(catalog, "Times New Roman") == "Liberation Serif",
            "Times New Roman prefers Liberation Serif over DejaVu Serif");
        require(matched_family(catalog, "Consolas") == "DejaVu Sans Mono",
            "Consolas prefers DejaVu Sans Mono over Liberation Mono");
#if !defined(__APPLE__) && !defined(_WIN32) && !defined(__ANDROID__)
        require(matched_family(catalog, "sans-serif") == "DejaVu Sans",
            "Linux sans-serif prefers DejaVu Sans");
        require(matched_family(catalog, "system-ui") == "DejaVu Sans",
            "Linux system-ui prefers DejaVu Sans");
        require(matched_family(catalog, "-apple-system") == "DejaVu Sans",
            "Linux -apple-system maps to generic_sans (DejaVu Sans)");
        require(matched_family(catalog, "BlinkMacSystemFont") == "DejaVu Sans",
            "Linux BlinkMacSystemFont maps to generic_sans (DejaVu Sans)");
        require(matched_family(catalog, "serif") == "DejaVu Serif",
            "Linux serif prefers DejaVu Serif");
        require(matched_family(catalog, "monospace") == "DejaVu Sans Mono",
            "Linux monospace prefers DejaVu Sans Mono");
        require(matched_family(catalog, "ui-monospace") == "DejaVu Sans Mono",
            "Linux ui-monospace prefers DejaVu Sans Mono");
        require(matched_family(catalog, "Segoe UI") == "Inter",
            "Linux Segoe UI prefers Inter");
        require(matched_family(catalog, "\"Segoe UI\"") == "Inter",
            "Linux quoted \"Segoe UI\" prefers Inter");
#endif
    }

    // 3. Exact family match MUST ALWAYS take strictly highest priority over any alias.
    {
        temp_directory dir("progpu-font-aliases-exact-priority");
        dir.write_font("segoe-ui.ttf", "Segoe UI", "Segoe UI");
        dir.write_font("inter.ttf", "Inter", "Inter");
        dir.write_font("dejavu-sans.ttf", "DejaVu Sans", "DejaVu Sans");
        dir.write_font("helvetica-neue.ttf", "Helvetica Neue", "Helvetica Neue");
        dir.write_font("liberation-sans.ttf", "Liberation Sans", "Liberation Sans");
        dir.write_font("consolas.ttf", "Consolas", "Consolas");
        dir.write_font("dejavu-mono.ttf", "DejaVu Sans Mono", "DejaVu Sans Mono");
        dir.write_font("times-new-roman.ttf", "Times New Roman", "Times New Roman");
        dir.write_font("liberation-serif.ttf", "Liberation Serif", "Liberation Serif");
        dir.write_font("literal-sans-serif.ttf", "sans-serif", "sans-serif");

        system_font_catalog catalog;
        const std::string dir_str = dir.path().string();
        const std::array<std::string_view, 1U> dirs{dir_str};
        require(catalog.try_discover_fonts(dirs), "discover exact-priority catalog");

        require(matched_family(catalog, "Segoe UI") == "Segoe UI", "exact Segoe UI beats alias");
        require(matched_family(catalog, "segoe ui") == "Segoe UI", "exact case-folded segoe ui beats alias");
        require(matched_family(catalog, " \"Segoe UI\" ") == "Segoe UI", "quoted exact Segoe UI beats alias");
        require(matched_family(catalog, "Helvetica Neue") == "Helvetica Neue", "exact Helvetica Neue beats alias");
        require(matched_family(catalog, "Consolas") == "Consolas", "exact Consolas beats alias");
        require(matched_family(catalog, "Times New Roman") == "Times New Roman", "exact Times New Roman beats alias");
        require(matched_family(catalog, "sans-serif") == "sans-serif", "exact literal sans-serif beats generic alias");
    }
}

std::vector<std::byte> make_analytic_fragment(float x, float y, float size, bool include_hit_test, std::int32_t owner_id = 0) {
    using namespace progpu::native;
    semantic_scene_builder builder(0xA470U, 1U);
    if (include_hit_test) {
        require(builder.set_hit_test_owner(owner_id), "set_hit_test_owner");
    }
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_solid_brush({0.2F, 0.5F, 0.9F, 1.0F}, 1.0F, brush), "add_solid_brush");
    progpu_native_analytic_primitive shape{};
    shape.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
    shape.x = x;
    shape.y = y;
    shape.width = size;
    shape.height = size;
    shape.color = {1.0F, 1.0F, 1.0F, 1.0F};
    shape.transform = semantic_scene_builder::identity_transform();
    require(builder.draw_analytic({&shape, 1U}, {&brush, 1U}, {x, y, size, size}), "draw_analytic");
    if (include_hit_test) {
        std::uint32_t hit_test_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_recorded_hit_test_index(hit_test_resource), "add_recorded_hit_test_index");
        require(hit_test_resource != PROGPU_NATIVE_SCENE_NO_INDEX, "hit test resource index");
    }
    std::vector<std::byte> bytes;
    require(builder.build(bytes), "build fragment");
    return bytes;
}

void test_retained_group_property_updates_preserve_content_and_hash() {
    using namespace progpu::native;

    const auto content_bytes = make_analytic_fragment(2.0F, 3.0F, 24.0F, false);
    groups::tree tree;
    {
        groups::delta_writer delta;
        delta.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, groups::default_properties());
        delta.add(2U, 1U, PROGPU_NATIVE_GROUP_APPEND, groups::default_properties());
        delta.content(2U, content_bytes);
        const auto result = tree.apply(delta.build(101U, 1U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.contents_replaced == 1U,
            "initial tree build");
    }

    const auto* group2 = tree.find(2U);
    require(group2 != nullptr, "group 2 exists");
    const std::uint64_t original_hash = group2->content_hash;
    const std::byte* original_data = group2->content.data();
    const std::size_t original_size = group2->content.size();
    require(original_hash != 0U && original_data != nullptr && original_size == content_bytes.size(),
        "initial group content stored");

    // Translation-only update: in-place, no structure change, no content rebuild.
    tree.clear_changes();
    {
        groups::delta_writer delta;
        auto props = groups::default_properties();
        props.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        props.transform.m31 = 18.0F;
        props.transform.m32 = 9.0F;
        delta.properties(2U, props);
        const auto result = tree.apply(delta.build(101U, 2U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS, "translation update succeeds");
        require(result.contents_replaced == 0U && result.contents_unchanged == 0U, "no content replaced on translate");
        require(result.properties_updated == 1U && result.properties_unchanged == 0U, "translation counted");
        require(!tree.changes().structure, "translation does not trigger structural rebuild");
        require(tree.changes().contents.empty(), "translation does not dirty contents");
        require(tree.changes().transforms == std::vector<std::uint64_t>{2U}, "translation notes group 2");
        require(tree.find(2U)->content_hash == original_hash &&
                tree.find(2U)->content.data() == original_data &&
                tree.find(2U)->content.size() == original_size,
            "translation preserves compiled content bytes and hash");
    }

    // Repeating identical translation is a pure no-op.
    tree.clear_changes();
    {
        groups::delta_writer delta;
        auto props = groups::default_properties();
        props.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        props.transform.m31 = 18.0F;
        props.transform.m32 = 9.0F;
        delta.properties(2U, props);
        const auto result = tree.apply(delta.build(101U, 3U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS, "no-op translation succeeds");
        require(result.properties_updated == 0U && result.properties_unchanged == 1U, "no-op translation counted");
        require(tree.changes().empty(), "no-op translation leaves changes empty");
    }

    // Opacity-only update: updates opacity in-place while preserving transform and content identity.
    tree.clear_changes();
    {
        groups::delta_writer delta;
        auto props = groups::default_properties();
        props.mask = PROGPU_NATIVE_GROUP_PROPERTY_OPACITY;
        props.opacity = 0.625F;
        delta.properties(2U, props);
        const auto result = tree.apply(delta.build(101U, 4U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS, "opacity update succeeds");
        require(result.contents_replaced == 0U && result.properties_updated == 1U, "opacity update counters");
        require(tree.changes().contents.empty(), "opacity update never marks content dirty");
        const auto* updated = tree.find(2U);
        require(updated->properties.opacity == 0.625F, "opacity updated");
        require(updated->properties.transform.m31 == 18.0F && updated->properties.transform.m32 == 9.0F,
            "opacity update preserves transform");
        require(updated->content_hash == original_hash &&
                updated->content.data() == original_data &&
                updated->content == content_bytes,
            "opacity update preserves content bytes and hash");
    }

    // Clip-only update (rectangle, then rounded rectangle, then clear): preserves content and normalizes cleared clip.
    tree.clear_changes();
    {
        groups::delta_writer delta;
        auto props = groups::default_properties();
        props.mask = PROGPU_NATIVE_GROUP_PROPERTY_CLIP;
        props.clip_kind = PROGPU_NATIVE_GROUP_CLIP_RECTANGLE;
        props.clip_rect = {0.0F, 0.0F, 40.0F, 40.0F};
        props.clip_radius_x = 9.0F; // Unused for rectangle; normalized to 0.
        props.clip_radius_y = 9.0F;
        delta.properties(2U, props);
        const auto result = tree.apply(delta.build(101U, 5U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.contents_replaced == 0U &&
                result.properties_updated == 1U,
            "rect clip update succeeds");
        const auto* updated = tree.find(2U);
        require(updated->properties.clip_kind == PROGPU_NATIVE_GROUP_CLIP_RECTANGLE &&
                updated->properties.clip_radius_x == 0.0F && updated->properties.clip_radius_y == 0.0F &&
                updated->properties.opacity == 0.625F,
            "rect clip normalized and opacity preserved");
        require(updated->content_hash == original_hash && updated->content.data() == original_data,
            "rect clip preserves content");

        // Flattened scene with faded + clipped group validates and packs cleanly onto a group page.
        std::vector<groups::resource_identity> identities;
        const auto flattened = groups::flatten(tree, 101U, 5U, identities);
        const auto validated = scene::validate(flattened.data(), flattened.size());
        require(validated.status == PROGPU_NATIVE_STATUS_SUCCESS, "flattened faded/clipped tree validates");

        progpu_native_scene_presentation presentation{};
        presentation.struct_size = sizeof(presentation);
        presentation.viewport_width = 256U;
        presentation.viewport_height = 256U;
        presentation.dpi_scale_x = 1.0F;
        presentation.dpi_scale_y = 1.0F;
        semantic::group_page_plan plan{};
        semantic::build_group_page_plan(flattened.data(), validated.header, 256U, 256U, presentation, plan);
        require(plan.active() && plan.page_count == 1U, "faded clipped retained group fits on group page");
    }

    tree.clear_changes();
    {
        groups::delta_writer delta;
        auto props = groups::default_properties();
        props.mask = PROGPU_NATIVE_GROUP_PROPERTY_CLIP;
        props.clip_kind = PROGPU_NATIVE_GROUP_CLIP_NONE;
        props.clip_rect = {12.0F, 14.0F, 20.0F, 20.0F}; // Normalized away when clip_kind == NONE.
        delta.properties(2U, props);
        const auto result = tree.apply(delta.build(101U, 6U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.properties_updated == 1U,
            "clear clip succeeds");
        const auto* updated = tree.find(2U);
        require(updated->properties.clip_kind == PROGPU_NATIVE_GROUP_CLIP_NONE &&
                updated->properties.clip_rect.width == 0.0F && updated->properties.clip_rect.height == 0.0F,
            "cleared clip rect normalized");
        require(updated->content_hash == original_hash && updated->content.data() == original_data,
            "clear clip preserves content");
    }

    // Re-sending clip_kind == NONE with different ignored clip_rect is a no-op.
    tree.clear_changes();
    {
        groups::delta_writer delta;
        auto props = groups::default_properties();
        props.mask = PROGPU_NATIVE_GROUP_PROPERTY_CLIP;
        props.clip_kind = PROGPU_NATIVE_GROUP_CLIP_NONE;
        props.clip_rect = {99.0F, 88.0F, 77.0F, 66.0F};
        delta.properties(2U, props);
        const auto result = tree.apply(delta.build(101U, 7U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.properties_updated == 0U &&
                result.properties_unchanged == 1U && tree.changes().empty(),
            "repeated NONE clip is a no-op");
    }
}

void test_retained_group_hit_test_resource_and_metadata() {
    using namespace progpu::native;

    // HIT_TEST_INDEX resources store scene-wide BVH coordinates and require scene-wide
    // uniqueness, so group fragments MUST reject them instead of copying raw untransformed
    // or duplicated payloads during flattening or late translation.
    const auto hit_fragment = make_analytic_fragment(4.0F, 6.0F, 32.0F, true, 77);
    require(!groups::fragment_supported(hit_fragment), "fragment_supported rejects HIT_TEST_INDEX");
    require(!groups::compiled_alone(hit_fragment), "compiled_alone rejects HIT_TEST_INDEX");
    require(!groups::translates_late(hit_fragment), "translates_late rejects HIT_TEST_INDEX");

    const auto analytic_fragment = make_analytic_fragment(4.0F, 6.0F, 32.0F, false);
    require(groups::fragment_supported(analytic_fragment), "fragment_supported accepts plain analytic");
    require(groups::compiled_alone(analytic_fragment), "compiled_alone accepts plain analytic");
    require(groups::translates_late(analytic_fragment), "translates_late accepts plain analytic");

    groups::tree tree;
    {
        groups::delta_writer delta;
        auto props = groups::default_properties();
        props.transform.m31 = 10.0F;
        props.transform.m32 = 12.0F;
        props.opacity = 0.75F;
        props.clip_kind = PROGPU_NATIVE_GROUP_CLIP_RECTANGLE;
        props.clip_rect = {0.0F, 0.0F, 64.0F, 64.0F};
        delta.add(10U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, props);
        delta.content(10U, analytic_fragment);
        const auto result = tree.apply(delta.build(202U, 1U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.contents_replaced == 1U,
            "tree::apply accepts plain analytic group fragment");
    }

    // Default owner_id / hit_test_flags are 0 and can be updated cleanly via tree::set_hit_test_metadata.
    const auto* group10 = tree.find(10U);
    require(group10 != nullptr, "group 10 exists");
    require(group10->owner_id == 0U && group10->hit_test_flags == 0U, "default hit-test metadata is zero");
    const std::uint64_t hash_before = group10->content_hash;
    require(!tree.set_hit_test_metadata(groups::root_id, 1U, 1U), "root rejects hit-test metadata");
    require(!tree.set_hit_test_metadata(999U, 1U, 1U), "unknown group rejects hit-test metadata");
    require(tree.set_hit_test_metadata(10U, 77U, 0x5U), "set_hit_test_metadata succeeds");
    require(group10->owner_id == 77U && group10->hit_test_flags == 0x5U && group10->content_hash == hash_before,
        "hit-test metadata stored without altering content hash");

    // Applying a fragment carrying HIT_TEST_INDEX is rejected atomically as UNSUPPORTED.
    {
        groups::delta_writer hit_delta;
        hit_delta.content(10U, hit_fragment);
        const auto rejected = tree.apply(hit_delta.build(202U, 2U));
        require(rejected.status == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
                rejected.validation_error == PROGPU_NATIVE_SCENE_VALIDATION_UNSUPPORTED,
            "tree::apply rejects HIT_TEST_INDEX in group fragment as UNSUPPORTED");
        require(tree.find(10U)->content_hash == hash_before,
            "rejected HIT_TEST_INDEX delta preserves previous content");
    }

    // Both group_stream and flatten validate cleanly without HIT_TEST_INDEX resources.
    std::vector<groups::resource_identity> single_ids;
    const auto single_stream = groups::group_stream(*group10, group10->properties.transform, 202U, 1U, single_ids);
    require(scene::validate(single_stream.data(), single_stream.size()).status == PROGPU_NATIVE_STATUS_SUCCESS,
        "group_stream validates");

    std::vector<groups::resource_identity> flat_ids;
    const auto flat_stream = groups::flatten(tree, 202U, 1U, flat_ids);
    const auto flat_validated = scene::validate(flat_stream.data(), flat_stream.size());
    require(flat_validated.status == PROGPU_NATIVE_STATUS_SUCCESS, "flattened tree validates");

    // Group page planner accepts the flattened faded/clipped group and guards overflow/null/empty inputs.
    progpu_native_scene_presentation presentation{};
    presentation.struct_size = sizeof(presentation);
    presentation.viewport_width = 256U;
    presentation.viewport_height = 256U;
    presentation.dpi_scale_x = 1.0F;
    presentation.dpi_scale_y = 1.0F;
    semantic::group_page_plan plan{};
    semantic::build_group_page_plan(flat_stream.data(), flat_validated.header, 256U, 256U, presentation, plan);
    require(plan.active() && plan.page_count == 1U, "retained group stays eligible for group page");

    require(semantic::group_pages_fit(0U, 256U, 256U), "zero pages fit");
    require(!semantic::group_pages_fit(1U, 0x80000000U, 0x80000000U), "huge dimensions do not overflow fit check");
    semantic::build_group_page_plan(nullptr, flat_validated.header, 256U, 256U, presentation, plan);
    require(!plan.active(), "null stream resets plan");
    semantic::build_group_page_plan(flat_stream.data(), flat_validated.header, 0U, 256U, presentation, plan);
    require(!plan.active(), "zero width resets plan");

    // Corrupted HIT_TEST_INDEX resource in a group fragment is also rejected atomically.
    auto corrupted = hit_fragment;
    progpu_native_scene_header header{};
    std::memcpy(&header, corrupted.data(), sizeof(header));
    bool mutated = false;
    for (std::uint32_t index = 0U; index < header.resource_count; ++index) {
        progpu_native_scene_resource resource{};
        std::memcpy(
            &resource,
            corrupted.data() + header.resource_offset + static_cast<std::size_t>(index) * header.resource_stride,
            sizeof(resource));
        if (resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_HIT_TEST_INDEX) {
            progpu_native_scene_hit_test_index page{};
            std::memcpy(&page, corrupted.data() + resource.payload_offset, sizeof(page));
            page.node_count = 0U; // Invalid: a hit-test index requires at least one BVH node.
            std::memcpy(corrupted.data() + resource.payload_offset, &page, sizeof(page));
            mutated = true;
            break;
        }
    }
    require(mutated, "corrupted hit-test index payload");
    groups::delta_writer bad_delta;
    bad_delta.content(10U, corrupted);
    const auto rejected = tree.apply(bad_delta.build(202U, 3U));
    require(rejected.status != PROGPU_NATIVE_STATUS_SUCCESS, "corrupted HIT_TEST_INDEX rejected");
    require(tree.find(10U)->content_hash == hash_before, "rejected delta preserves previous content");
}

} // namespace

int main() {
    test_generic_and_cross_platform_font_aliases();
    test_retained_group_property_updates_preserve_content_and_hash();
    test_retained_group_hit_test_resource_and_metadata();
    return 0;
}
