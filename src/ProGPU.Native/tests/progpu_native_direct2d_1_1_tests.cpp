#include "progpu_native_direct2d_adapters.hpp"
#include "progpu_native_direct2d_compat.hpp"
#include "progpu_native_direct2d_sdk_shim.hpp"
#include "progpu_native_image.hpp"
#include "progpu_native.h"

#if defined(_WIN32)
#include <d2d1_1.h>
#endif

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <iostream>
#include <string>
#include <vector>

namespace {

namespace com = progpu::native::com;
namespace compat = progpu::native::direct2d::compat;

[[nodiscard]] bool approx(float a, float b, float eps = 1e-3F) noexcept
{
    return std::fabs(a - b) <= eps;
}

class counting_command_sink final : public compat::command_sink {
public:
    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) return com::pointer_error;
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, compat::command_sink_interface_id)) {
            *value = static_cast<compat::command_sink*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }
    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef() noexcept override
    {
        return ref_count_.add_ref();
    }
    com::reference_count_value PROGPU_NATIVE_COM_CALL Release() noexcept override
    {
        return ref_count_.release(this);
    }

    com::result PROGPU_NATIVE_COM_CALL BeginDraw() noexcept override { ++begins; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL EndDraw() noexcept override { ++ends; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL SetAntialiasMode(compat::antialias_mode) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL SetTags(std::uint64_t, std::uint64_t) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL SetTextAntialiasMode(compat::text_antialias_mode) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL SetTextRenderingParams(compat::rendering_parameters*) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL SetTransform(const compat::matrix_3x2_f*) noexcept override { ++transforms; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL SetPrimitiveBlend(compat::primitive_blend) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL SetUnitMode(compat::unit_mode) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL Clear(const compat::color_f*) noexcept override { ++clears; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL DrawGlyphRun(compat::point_2f, const compat::glyph_run*, const compat::glyph_run_description*, compat::brush*, compat::measuring_mode) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL DrawLine(compat::point_2f, compat::point_2f, compat::brush*, float, compat::stroke_style*) noexcept override { ++lines; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL DrawGeometry(compat::geometry*, compat::brush*, float, compat::stroke_style*) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL DrawRectangle(const compat::rectangle_f*, compat::brush*, float, compat::stroke_style*) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL DrawBitmap(compat::bitmap*, const compat::rectangle_f*, float, compat::interpolation_mode, const compat::rectangle_f*, const compat::matrix_4x4_f*) noexcept override { ++bitmaps; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL DrawImage(compat::image*, const compat::point_2f*, const compat::rectangle_f*, compat::interpolation_mode, compat::composite_mode) noexcept override { ++images; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL DrawGdiMetafile(com::unknown*, const compat::point_2f*) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL FillMesh(compat::mesh*, compat::brush*) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL FillOpacityMask(compat::bitmap*, compat::brush*, const compat::rectangle_f*, const compat::rectangle_f*) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL FillGeometry(compat::geometry*, compat::brush*, compat::brush*) noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL FillRectangle(const compat::rectangle_f*, compat::brush*) noexcept override { ++fill_rects; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL PushAxisAlignedClip(const compat::rectangle_f*, compat::antialias_mode) noexcept override { ++clips; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL PushLayer(const compat::layer_parameters1*, compat::layer*) noexcept override { ++layers; return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL PopAxisAlignedClip() noexcept override { return com::ok; }
    com::result PROGPU_NATIVE_COM_CALL PopLayer() noexcept override { return com::ok; }

    std::uint32_t begins = 0U;
    std::uint32_t ends = 0U;
    std::uint32_t transforms = 0U;
    std::uint32_t clears = 0U;
    std::uint32_t lines = 0U;
    std::uint32_t fill_rects = 0U;
    std::uint32_t bitmaps = 0U;
    std::uint32_t images = 0U;
    std::uint32_t clips = 0U;
    std::uint32_t layers = 0U;

private:
    friend class com::atomic_reference_count<counting_command_sink>;
    ~counting_command_sink() = default;
    com::atomic_reference_count<counting_command_sink> ref_count_;
};

// Builds a minimal valid TrueType SFNT font containing glyph 0 (.notdef) and
// glyph 1 (a simple 600x700 triangle for ASCII 'A'..'Z' and 'a'..'z').
std::vector<std::byte> build_minimal_truetype_font()
{
    auto append_u16 = [](std::vector<std::byte>& b, std::uint16_t v) {
        b.push_back(static_cast<std::byte>((v >> 8U) & 0xFFU));
        b.push_back(static_cast<std::byte>(v & 0xFFU));
    };
    auto append_i16 = [&](std::vector<std::byte>& b, std::int16_t v) {
        append_u16(b, static_cast<std::uint16_t>(v));
    };
    auto append_u32 = [](std::vector<std::byte>& b, std::uint32_t v) {
        b.push_back(static_cast<std::byte>((v >> 24U) & 0xFFU));
        b.push_back(static_cast<std::byte>((v >> 16U) & 0xFFU));
        b.push_back(static_cast<std::byte>((v >> 8U) & 0xFFU));
        b.push_back(static_cast<std::byte>(v & 0xFFU));
    };

    // head (54 bytes)
    std::vector<std::byte> head(54U, std::byte{0});
    auto put_u16 = [](std::vector<std::byte>& b, std::size_t off, std::uint16_t v) {
        b[off] = static_cast<std::byte>((v >> 8U) & 0xFFU);
        b[off + 1U] = static_cast<std::byte>(v & 0xFFU);
    };
    auto put_u32 = [](std::vector<std::byte>& b, std::size_t off, std::uint32_t v) {
        b[off] = static_cast<std::byte>((v >> 24U) & 0xFFU);
        b[off + 1U] = static_cast<std::byte>((v >> 16U) & 0xFFU);
        b[off + 2U] = static_cast<std::byte>((v >> 8U) & 0xFFU);
        b[off + 3U] = static_cast<std::byte>(v & 0xFFU);
    };
    put_u32(head, 0U, 0x00010000U); // version
    put_u32(head, 12U, 0x5F0F3CF5U); // magic
    put_u16(head, 18U, 1000U); // unitsPerEm
    put_u16(head, 36U, 0U); // xMin
    put_u16(head, 38U, 0U); // yMin
    put_u16(head, 40U, 600U); // xMax
    put_u16(head, 42U, 700U); // yMax
    put_u16(head, 50U, 1U); // indexToLocFormat = long (32-bit)

    // hhea (36 bytes)
    std::vector<std::byte> hhea(36U, std::byte{0});
    put_u32(hhea, 0U, 0x00010000U);
    put_u16(hhea, 4U, 800U); // ascender
    put_u16(hhea, 6U, static_cast<std::uint16_t>(static_cast<std::int16_t>(-200))); // descender
    put_u16(hhea, 8U, 0U); // lineGap
    put_u16(hhea, 10U, 600U); // advanceWidthMax
    put_u16(hhea, 34U, 2U); // numberOfHMetrics = 2

    // maxp (6 bytes v0.5 or 32 bytes v1.0 -> use 32 bytes v1.0)
    std::vector<std::byte> maxp(32U, std::byte{0});
    put_u32(maxp, 0U, 0x00010000U);
    put_u16(maxp, 4U, 2U); // numGlyphs = 2
    put_u16(maxp, 6U, 4U); // maxPoints
    put_u16(maxp, 8U, 1U); // maxContours

    // hmtx: 2 glyphs * 4 bytes (advanceWidth, lsb)
    std::vector<std::byte> hmtx;
    append_u16(hmtx, 500U); append_i16(hmtx, 0);
    append_u16(hmtx, 600U); append_i16(hmtx, 50);

    // glyf: glyph 0 empty; glyph 1 simple 3-point triangle (0,0)-(600,0)-(300,700)
    std::vector<std::byte> glyf;
    append_i16(glyf, 1);   // numberOfContours = 1
    append_i16(glyf, 0);   // xMin
    append_i16(glyf, 0);   // yMin
    append_i16(glyf, 600); // xMax
    append_i16(glyf, 700); // yMax
    append_u16(glyf, 2U);  // endPtsOfContours[0] = 2 (3 points)
    append_u16(glyf, 0U);  // instructionLength = 0
    // flags: 3 points all on-curve (0x01), 16-bit signed dx/dy
    glyf.push_back(std::byte{0x01});
    glyf.push_back(std::byte{0x01});
    glyf.push_back(std::byte{0x01});
    // x deltas: 0, +600, -300
    append_i16(glyf, 0);
    append_i16(glyf, 600);
    append_i16(glyf, -300);
    // y deltas: 0, 0, +700
    append_i16(glyf, 0);
    append_i16(glyf, 0);
    append_i16(glyf, 700);
    while ((glyf.size() % 4U) != 0U) {
        glyf.push_back(std::byte{0});
    }

    // loca (long format, 3 uint32 offsets: glyph 0 [0..0], glyph 1 [0..glyf.size()])
    std::vector<std::byte> loca;
    append_u32(loca, 0U);
    append_u32(loca, 0U);
    append_u32(loca, static_cast<std::uint32_t>(glyf.size()));

    // cmap: format 4 mapping 0x0021..0x007E -> glyph 1 (using idDelta = 1 - start)
    std::vector<std::byte> cmap_sub;
    append_u16(cmap_sub, 4U);  // format
    append_u16(cmap_sub, 32U); // length
    append_u16(cmap_sub, 0U);  // language
    append_u16(cmap_sub, 4U);  // segCountX2 (2 segments)
    append_u16(cmap_sub, 4U);  // searchRange
    append_u16(cmap_sub, 1U);  // entrySelector
    append_u16(cmap_sub, 0U);  // rangeShift
    append_u16(cmap_sub, 0x007EU); // endCode[0]
    append_u16(cmap_sub, 0xFFFFU); // endCode[1]
    append_u16(cmap_sub, 0U);      // reservedPad
    append_u16(cmap_sub, 0x0021U); // startCode[0]
    append_u16(cmap_sub, 0xFFFFU); // startCode[1]
    // idDelta[0]: (0x0021 + delta) == 1 -> delta = 1 - 0x21 (mod 65536) for '!' -> 1,
    // actually format 4 maps c -> (c + idDelta) & 0xFFFF, so map only 'A'..'A' -> glyph 1!
    cmap_sub.clear();
    append_u16(cmap_sub, 4U);  // format
    append_u16(cmap_sub, 32U); // length
    append_u16(cmap_sub, 0U);  // language
    append_u16(cmap_sub, 4U);  // segCountX2 (2 segments)
    append_u16(cmap_sub, 4U);  // searchRange
    append_u16(cmap_sub, 1U);  // entrySelector
    append_u16(cmap_sub, 0U);  // rangeShift
    append_u16(cmap_sub, 0x0041U); // endCode[0] = 'A'
    append_u16(cmap_sub, 0xFFFFU); // endCode[1]
    append_u16(cmap_sub, 0U);      // reservedPad
    append_u16(cmap_sub, 0x0041U); // startCode[0] = 'A'
    append_u16(cmap_sub, 0xFFFFU); // startCode[1]
    append_i16(cmap_sub, static_cast<std::int16_t>(1 - 0x0041)); // idDelta[0]
    append_i16(cmap_sub, 1);       // idDelta[1]
    append_u16(cmap_sub, 0U);      // idRangeOffset[0]
    append_u16(cmap_sub, 0U);      // idRangeOffset[1]

    std::vector<std::byte> cmap;
    append_u16(cmap, 0U);  // version
    append_u16(cmap, 1U);  // numTables
    append_u16(cmap, 3U);  // platformID = Windows
    append_u16(cmap, 1U);  // encodingID = Unicode BMP
    append_u32(cmap, 12U); // offset
    cmap.insert(cmap.end(), cmap_sub.begin(), cmap_sub.end());

    struct table_entry {
        const char* tag;
        std::vector<std::byte> data;
    };
    std::vector<table_entry> tables{
        {"cmap", std::move(cmap)},
        {"glyf", std::move(glyf)},
        {"head", std::move(head)},
        {"hhea", std::move(hhea)},
        {"hmtx", std::move(hmtx)},
        {"loca", std::move(loca)},
        {"maxp", std::move(maxp)}};

    std::vector<std::byte> font;
    append_u32(font, 0x00010000U); // sfntVersion
    append_u16(font, static_cast<std::uint16_t>(tables.size()));
    append_u16(font, 64U); // searchRange
    append_u16(font, 2U);  // entrySelector
    append_u16(font, 48U); // rangeShift

    std::uint32_t offset = static_cast<std::uint32_t>(12U + tables.size() * 16U);
    for (const auto& t : tables) {
        for (int i = 0; i < 4; ++i) {
            font.push_back(static_cast<std::byte>(t.tag[i]));
        }
        append_u32(font, 0U); // checksum
        append_u32(font, offset);
        append_u32(font, static_cast<std::uint32_t>(t.data.size()));
        offset += static_cast<std::uint32_t>((t.data.size() + 3U) & ~3U);
    }
    for (const auto& t : tables) {
        font.insert(font.end(), t.data.begin(), t.data.end());
        while ((font.size() % 4U) != 0U) {
            font.push_back(std::byte{0});
        }
    }
    return font;
}

com::result PROGPU_NATIVE_COM_CALL dummy_effect_factory(com::unknown** out) noexcept
{
    if (out != nullptr) *out = nullptr;
    return com::ok;
}

} // namespace

int main()
{
#if defined(_WIN32)
    if (!com::guid_equal(compat::multithread_interface_id, __uuidof(ID2D1Multithread)) ||
        !com::guid_equal(compat::image_interface_id, __uuidof(ID2D1Image)) ||
        !com::guid_equal(compat::color_context_interface_id, __uuidof(ID2D1ColorContext)) ||
        !com::guid_equal(compat::bitmap1_interface_id, __uuidof(ID2D1Bitmap1)) ||
        !com::guid_equal(compat::bitmap_brush1_interface_id, __uuidof(ID2D1BitmapBrush1)) ||
        !com::guid_equal(compat::image_brush_interface_id, __uuidof(ID2D1ImageBrush)) ||
        !com::guid_equal(compat::gradient_stop_collection1_interface_id, __uuidof(ID2D1GradientStopCollection1)) ||
        !com::guid_equal(compat::path_geometry1_interface_id, __uuidof(ID2D1PathGeometry1)) ||
        !com::guid_equal(compat::properties_interface_id, __uuidof(ID2D1Properties)) ||
        !com::guid_equal(compat::effect_interface_id, __uuidof(ID2D1Effect)) ||
        !com::guid_equal(compat::command_sink_interface_id, __uuidof(ID2D1CommandSink)) ||
        !com::guid_equal(compat::command_list_interface_id, __uuidof(ID2D1CommandList)) ||
        !com::guid_equal(compat::device_context_interface_id, __uuidof(ID2D1DeviceContext)) ||
        !com::guid_equal(compat::device_interface_id, __uuidof(ID2D1Device)) ||
        !com::guid_equal(compat::factory1_interface_id, __uuidof(ID2D1Factory1))) {
        std::cerr << "Windows Direct2D 1.1 GUID mismatch\n";
        return 1;
    }
#endif

    // 1. Factory1 + Multithread + Effect registration
    com::pointer<compat::factory1> factory1;
    if (compat::create_factory1(factory1.put()) != com::ok || !factory1) {
        return 10;
    }
    com::pointer<compat::multithread> mt;
    if (factory1.as(compat::multithread_interface_id, mt) != com::ok ||
        !mt || mt->GetMultithreadProtected() != 1) {
        return 11;
    }
    mt->Enter();
    mt->Leave();

    std::uint32_t returned = 0U;
    std::uint32_t registered = 0U;
    std::array<com::guid, 32U> effect_ids{};
    if (factory1->GetRegisteredEffects(
            effect_ids.data(), static_cast<std::uint32_t>(effect_ids.size()),
            &returned, &registered) != com::ok ||
        registered < 25U || returned < 25U) {
        return 12;
    }
    com::pointer<compat::properties> blur_props;
    if (factory1->GetEffectProperties(
            compat::clsid_d2d1_gaussian_blur, blur_props.put()) != com::ok ||
        !blur_props || blur_props->GetPropertyCount() < 3U) {
        return 13;
    }
    constexpr com::guid custom_effect_id{
        0x11223344U, 0x5566U, 0x7788U,
        {0x99U, 0xAAU, 0xBBU, 0xCCU, 0xDDU, 0xEEU, 0xFFU, 0x01U}};
    if (factory1->RegisterEffectFromString(
            custom_effect_id, L"<Effect/>", nullptr, 0U,
            &dummy_effect_factory) != com::ok ||
        factory1->UnregisterEffect(custom_effect_id) != com::ok) {
        return 14;
    }

    // 2. Non-rectangle transformed geometry Compare / Combine / Widen
    {
        const compat::ellipse ell{{20.0F, 20.0F}, 10.0F, 8.0F};
        com::pointer<compat::ellipse_geometry> ell_geom;
        if (factory1->CreateEllipseGeometry(&ell, ell_geom.put()) != com::ok) {
            return 20;
        }
        const compat::matrix_3x2_f rot_translate{
            0.8660254F, 0.5F, -0.5F, 0.8660254F, 15.0F, 10.0F};
        com::pointer<compat::transformed_geometry> tx_ell;
        if (factory1->CreateTransformedGeometry(
                ell_geom.get(), &rot_translate, tx_ell.put()) != com::ok) {
            return 21;
        }
        compat::geometry_relation rel = compat::geometry_relation::unknown;
        if (tx_ell->CompareWithGeometry(
                tx_ell.get(), nullptr, 0.25F, &rel) != com::ok ||
            rel != compat::geometry_relation::is_contained) {
            return 22;
        }
        com::pointer<compat::path_geometry> combined_path;
        com::pointer<compat::geometry_sink> combined_sink;
        if (factory1->CreatePathGeometry(combined_path.put()) != com::ok ||
            combined_path->Open(combined_sink.put()) != com::ok ||
            tx_ell->CombineWithGeometry(
                ell_geom.get(), compat::combine_mode::union_value,
                nullptr, 0.25F, combined_sink.get()) != com::ok ||
            combined_sink->Close() != com::ok) {
            return 23;
        }
        std::uint32_t fig_count = 0U;
        if (combined_path->GetFigureCount(&fig_count) != com::ok ||
            fig_count == 0U) {
            return 24;
        }
        com::pointer<compat::path_geometry> widened_path;
        com::pointer<compat::geometry_sink> widened_sink;
        if (factory1->CreatePathGeometry(widened_path.put()) != com::ok ||
            widened_path->Open(widened_sink.put()) != com::ok ||
            tx_ell->Widen(3.0F, nullptr, nullptr, 0.25F, widened_sink.get()) != com::ok ||
            widened_sink->Close() != com::ok ||
            widened_path->GetFigureCount(&fig_count) != com::ok ||
            fig_count == 0U) {
            return 25;
        }
    }

    // 3. PathGeometry1::ComputePointAndSegmentAtLength
    {
        com::pointer<compat::path_geometry1> path1;
        com::pointer<compat::geometry_sink> sink;
        if (factory1->CreatePathGeometry1(path1.put()) != com::ok ||
            path1->Open(sink.put()) != com::ok) {
            return 30;
        }
        sink->BeginFigure({0.0F, 0.0F}, compat::figure_begin::hollow);
        sink->AddLine({10.0F, 0.0F});
        sink->AddLine({10.0F, 20.0F});
        sink->EndFigure(compat::figure_end::open);
        if (sink->Close() != com::ok) {
            return 31;
        }
        compat::point_description desc{};
        if (path1->ComputePointAndSegmentAtLength(
                15.0F, 0U, nullptr, 0.25F, &desc) != com::ok ||
            !approx(desc.point.x, 10.0F) || !approx(desc.point.y, 5.0F) ||
            !approx(desc.unit_tangent_vector.x, 0.0F) ||
            !approx(desc.unit_tangent_vector.y, 1.0F) ||
            desc.end_figure != 0U || desc.end_segment != 1U ||
            !approx(desc.length_to_end_segment, 30.0F)) {
            return 32;
        }
        compat::point_description desc_from_seg1{};
        if (path1->ComputePointAndSegmentAtLength(
                5.0F, 1U, nullptr, 0.25F, &desc_from_seg1) != com::ok ||
            !approx(desc_from_seg1.point.x, 10.0F) ||
            !approx(desc_from_seg1.point.y, 5.0F) ||
            desc_from_seg1.end_segment != 1U) {
            return 33;
        }
    }

    // 4. Device + DeviceContext + Bitmap1 Map/Unmap + CommandList + Effects + ImageBrush
    com::pointer<compat::device> dev;
    if (factory1->CreateDevice(nullptr, dev.put()) != com::ok || !dev) {
        return 40;
    }
    dev->SetMaximumTextureMemory(64ULL * 1024ULL * 1024ULL);
    if (dev->GetMaximumTextureMemory() != 64ULL * 1024ULL * 1024ULL) {
        return 41;
    }
    const compat::scene_render_target_properties rt_props{
        128U, 128U, 96.0F, 96.0F, 9001U, 1U};
    com::pointer<compat::device_context> dc;
    if (compat::create_scene_device_context(
            dev.get(), &rt_props, nullptr, dc.put()) != com::ok ||
        !dc) {
        return 42;
    }
    com::pointer<compat::scene_render_target_native> dc_scene;
    if (dc.as(compat::scene_render_target_native_interface_id, dc_scene) != com::ok ||
        !dc_scene) {
        return 43;
    }

    // Zero stroke_width no-op on DrawRoundedRectangle & DrawEllipse
    {
        const compat::color_f red{1.0F, 0.0F, 0.0F, 1.0F};
        com::pointer<compat::solid_color_brush> brush;
        if (dc->CreateSolidColorBrush(&red, nullptr, brush.put()) != com::ok) {
            return 44;
        }
        const compat::rounded_rectangle rr{{10.0F, 10.0F, 50.0F, 40.0F}, 4.0F, 4.0F};
        const compat::ellipse el{{30.0F, 30.0F}, 12.0F, 8.0F};
        dc->BeginDraw();
        dc->DrawRoundedRectangle(&rr, brush.get(), 0.0F, nullptr);
        dc->DrawEllipse(&el, brush.get(), 0.0F, nullptr);
        if (dc->EndDraw(nullptr, nullptr) != com::ok) {
            return 45;
        }
        compat::scene_render_target_summary summary{};
        dc_scene->GetSummary(&summary);
        if (summary.draw_count != 2U) {
            return 46;
        }
    }

    // ColorContext + Bitmap1 + Map/Unmap
    com::pointer<compat::color_context> srgb_ctx;
    if (dc->CreateColorContext(
            compat::color_space::srgb, nullptr, 0U, srgb_ctx.put()) != com::ok ||
        srgb_ctx->GetColorSpace() != compat::color_space::srgb) {
        return 50;
    }
    const compat::bitmap_properties1 bmp1_props{
        {28U, compat::alpha_mode::premultiplied},
        96.0F,
        96.0F,
        static_cast<compat::bitmap_options>(
            static_cast<std::uint32_t>(compat::bitmap_options::cpu_read) |
            static_cast<std::uint32_t>(compat::bitmap_options::target)),
        srgb_ctx.get()};
    std::array<std::uint8_t, 4U * 4U * 4U> initial_pixels{};
    initial_pixels.fill(0x80U);
    com::pointer<compat::bitmap1> bmp1;
    if (dc->CreateBitmap1(
            {4U, 4U}, initial_pixels.data(), 16U, &bmp1_props, bmp1.put()) != com::ok ||
        !bmp1) {
        return 51;
    }
    compat::mapped_rect mapped{};
    if (bmp1->Map(
            static_cast<compat::map_options>(
                static_cast<std::uint32_t>(compat::map_options::read) |
                static_cast<std::uint32_t>(compat::map_options::write)),
            &mapped) != com::ok ||
        mapped.bits == nullptr || mapped.pitch != 16U ||
        mapped.bits[0] != 0x80U) {
        return 52;
    }
    mapped.bits[0] = 0xFFU;
    if (bmp1->Unmap() != com::ok) {
        return 53;
    }
    com::pointer<compat::image> bmp_as_image;
    if (bmp1.as(compat::image_interface_id, bmp_as_image) != com::ok ||
        !bmp_as_image) {
        return 54;
    }

    // GradientStopCollection1 + BitmapBrush1
    const std::array<compat::gradient_stop, 2U> stops{{
        {0.0F, {1.0F, 0.0F, 0.0F, 1.0F}},
        {1.0F, {0.0F, 0.0F, 1.0F, 1.0F}}}};
    com::pointer<compat::gradient_stop_collection1> gsc1;
    if (dc->CreateGradientStopCollection1(
            stops.data(), 2U, compat::color_space::scrgb,
            compat::color_space::srgb,
            compat::buffer_precision::precision_16bpc_float,
            compat::extend_mode::mirror,
            compat::color_interpolation_mode::straight,
            gsc1.put()) != com::ok ||
        gsc1->GetPreInterpolationSpace() != compat::color_space::scrgb ||
        gsc1->GetBufferPrecision() !=
            compat::buffer_precision::precision_16bpc_float ||
        gsc1->GetColorInterpolationMode() !=
            compat::color_interpolation_mode::straight) {
        return 55;
    }
    const compat::bitmap_brush_properties1 bbp1{
        compat::extend_mode::wrap,
        compat::extend_mode::mirror,
        compat::interpolation_mode::high_quality_cubic};
    com::pointer<compat::bitmap_brush1> bb1;
    if (dc->CreateBitmapBrush1(bmp1.get(), &bbp1, nullptr, bb1.put()) != com::ok ||
        bb1->GetInterpolationMode1() !=
            compat::interpolation_mode::high_quality_cubic) {
        return 56;
    }

    // CommandList record -> Stream -> DrawImage
    com::pointer<compat::command_list> cmd_list;
    if (dc->CreateCommandList(cmd_list.put()) != com::ok || !cmd_list) {
        return 60;
    }
    const compat::color_f green{0.0F, 0.8F, 0.2F, 1.0F};
    com::pointer<compat::solid_color_brush> green_brush;
    if (dc->CreateSolidColorBrush(&green, nullptr, green_brush.put()) != com::ok) {
        return 61;
    }
    dc->SetTarget(cmd_list.get());
    dc->BeginDraw();
    const compat::rectangle_f r1{4.0F, 6.0F, 34.0F, 26.0F};
    dc->FillRectangle(&r1, green_brush.get());
    dc->DrawLine({0.0F, 0.0F}, {30.0F, 20.0F}, green_brush.get(), 2.0F, nullptr);
    dc->DrawBitmap1(bmp1.get(), &r1, 0.75F, compat::interpolation_mode::linear, nullptr, nullptr);
    if (dc->EndDraw(nullptr, nullptr) != com::ok ||
        cmd_list->Close() != com::ok) {
        return 62;
    }
    auto* raw_counter = new counting_command_sink();
    com::pointer<counting_command_sink> counter;
    counter.attach(raw_counter);
    if (cmd_list->Stream(counter.get()) != com::ok ||
        counter->begins != 1U || counter->ends != 1U ||
        counter->fill_rects != 1U || counter->lines != 1U ||
        counter->bitmaps != 1U) {
        return 63;
    }
    dc->SetTarget(nullptr);

    // Effect graph (GaussianBlur + Flood + Composite) + ImageBrush + DrawImage
    com::pointer<compat::effect> blur_eff;
    com::pointer<compat::effect> flood_eff;
    com::pointer<compat::effect> comp_eff;
    if (dc->CreateEffect(compat::clsid_d2d1_gaussian_blur, blur_eff.put()) != com::ok ||
        dc->CreateEffect(compat::clsid_d2d1_flood, flood_eff.put()) != com::ok ||
        dc->CreateEffect(compat::clsid_d2d1_composite, comp_eff.put()) != com::ok) {
        return 70;
    }
    const float sigma = 5.0F;
    if (blur_eff->SetValueByName(
            L"StandardDeviation", compat::property_type::float_value,
            reinterpret_cast<const std::uint8_t*>(&sigma), sizeof(sigma)) != com::ok) {
        return 71;
    }
    blur_eff->SetInput(0U, bmp1.get(), 1);
    com::pointer<compat::image> blur_out;
    blur_eff->GetOutput(blur_out.put());
    compat::rectangle_f blur_bounds{};
    if (!blur_out ||
        dc->GetImageLocalBounds(blur_out.get(), &blur_bounds) != com::ok ||
        !approx(blur_bounds.left, -15.0F) || !approx(blur_bounds.right, 19.0F)) {
        return 72;
    }
    const compat::vector_4f flood_color{0.2F, 0.4F, 0.9F, 1.0F};
    if (flood_eff->SetValue(
            0U, compat::property_type::vector4,
            reinterpret_cast<const std::uint8_t*>(&flood_color),
            sizeof(flood_color)) != com::ok) {
        return 73;
    }
    com::pointer<compat::image> flood_out;
    flood_eff->GetOutput(flood_out.put());
    comp_eff->SetInput(0U, flood_out.get(), 1);
    comp_eff->SetInput(1U, blur_out.get(), 1);
    com::pointer<compat::image> comp_out;
    comp_eff->GetOutput(comp_out.put());

    const compat::image_brush_properties ib_props{
        {0.0F, 0.0F, 34.0F, 26.0F},
        compat::extend_mode::clamp,
        compat::extend_mode::clamp,
        compat::interpolation_mode::linear};
    com::pointer<compat::image_brush> img_brush;
    if (dc->CreateImageBrush(cmd_list.get(), &ib_props, nullptr, img_brush.put()) != com::ok) {
        return 74;
    }

    dc->BeginDraw();
    const compat::point_2f offset{8.0F, 8.0F};
    dc->DrawImage(
        cmd_list.get(), &offset, nullptr,
        compat::interpolation_mode::linear, compat::composite_mode::source_over);
    dc->DrawImage(
        comp_out.get(), &offset, nullptr,
        compat::interpolation_mode::linear, compat::composite_mode::source_over);
    const compat::rectangle_f brush_rect{40.0F, 40.0F, 90.0F, 80.0F};
    dc->FillRectangle(&brush_rect, img_brush.get());
    if (dc->EndDraw(nullptr, nullptr) != com::ok ||
        dc_scene->GetRequiredSceneSize() < sizeof(progpu_native_scene_header)) {
        return 75;
    }

    // 5. UTF-16 / UTF-8 helpers + Portable WIC PNG decode + WIC RenderTarget
    {
        const std::string utf8_sample = "Hello \xF0\x9F\x98\x80 Direct2D";
        const std::wstring wide = compat::utf8_to_wide(utf8_sample);
        const std::u16string utf16 = compat::wide_to_utf16(wide);
        const std::wstring wide_rt = compat::utf16_to_wide(utf16);
        const std::string utf8_rt = compat::wide_to_utf8(wide_rt);
        if (utf8_rt != utf8_sample || wide_rt != wide) {
            return 80;
        }

        std::array<std::byte, 4U * 4U * 4U> rgba{};
        for (std::size_t i = 0U; i < rgba.size(); i += 4U) {
            rgba[i] = std::byte{200};
            rgba[i + 1U] = std::byte{100};
            rgba[i + 2U] = std::byte{50};
            rgba[i + 3U] = std::byte{255};
        }
        std::vector<std::byte> png_bytes;
        if (!progpu::native::image::try_encode_png_rgba(
                rgba, 4U, 4U, progpu::native::image::png_compression::fastest,
                png_bytes)) {
            return 81;
        }
        com::pointer<compat::wic_bitmap_source> wic;
        if (compat::create_portable_wic_bitmap_from_encoded_image(
                png_bytes, wic.put()) != com::ok ||
            !wic) {
            return 82;
        }
        com::pointer<compat::bitmap1> decoded_bmp;
        if (dc->CreateBitmapFromWicBitmap1(
                wic.get(), nullptr, decoded_bmp.put()) != com::ok ||
            decoded_bmp->GetPixelSize().width != 4U ||
            decoded_bmp->GetPixelSize().height != 4U) {
            return 83;
        }
        com::pointer<compat::render_target> wic_rt;
        if (factory1->CreateWicBitmapRenderTarget(
                wic.get(), nullptr, wic_rt.put()) != com::ok ||
            !wic_rt || wic_rt->GetPixelSize().width != 4U) {
            return 84;
        }
    }

    // 6. Portable DirectWrite SFNT FontFace + TextFormat + TextLayout + Vertical Decorations
    {
        const auto font_bytes = build_minimal_truetype_font();
        com::pointer<compat::font_face> face;
        if (compat::create_portable_font_face_from_bytes(
                font_bytes, 0U, face.put()) != com::ok ||
            !face || face->GetGlyphCount() != 2U) {
            return 90;
        }
        const std::uint32_t cp_a = static_cast<std::uint32_t>('A');
        std::uint16_t gid = 0U;
        if (face->GetGlyphIndices(&cp_a, 1U, &gid) != com::ok || gid != 1U) {
            return 91;
        }
        compat::portable_text_format_options opts{};
        opts.underline = true;
        opts.strikethrough = true;
        compat::text_format* fmt = nullptr;
        if (compat::create_portable_text_format(
                face.get(), 24.0F, &opts, &fmt) != com::ok ||
            fmt == nullptr) {
            return 92;
        }
        const compat::rectangle_f text_box{4.0F, 4.0F, 120.0F, 60.0F};
        dc->BeginDraw();
        dc->DrawText(
            L"AAA", 3U, fmt, &text_box, green_brush.get(),
            compat::draw_text_options::none, compat::measuring_mode::natural);
        reinterpret_cast<com::unknown*>(fmt)->Release();
        if (dc->EndDraw(nullptr, nullptr) != com::ok ||
            dc_scene->GetRequiredSceneSize() < sizeof(progpu_native_scene_header)) {
            return 93;
        }

        // Vertical reading direction underline/strikethrough check
        compat::portable_text_format_options vert_opts{};
        vert_opts.underline = true;
        vert_opts.reading_direction = 2U; // TopToBottom
        vert_opts.flow_direction = 3U;    // RightToLeft
        compat::text_layout* vert_layout = nullptr;
        if (compat::create_portable_text_layout(
                L"AA", 2U, face.get(), 20.0F, 100.0F, 100.0F,
                &vert_opts, &vert_layout) != com::ok ||
            vert_layout == nullptr) {
            return 94;
        }
        dc->BeginDraw();
        dc->DrawTextLayout(
            {40.0F, 10.0F}, vert_layout, green_brush.get(),
            compat::draw_text_options::none);
        reinterpret_cast<com::unknown*>(vert_layout)->Release();
        if (dc->EndDraw(nullptr, nullptr) != com::ok) {
            return 95;
        }
    }

#if !defined(_WIN32)
    // 7. Cross-platform SDK compatibility shim compile & runtime check
    {
        ID2D1Factory1* shim_factory = nullptr;
        const HRESULT hr = D2D1CreateFactory(
            D2D1_FACTORY_TYPE_MULTI_THREADED,
            compat::factory1_interface_id,
            nullptr,
            reinterpret_cast<void**>(&shim_factory));
        if (com::failed(hr) || shim_factory == nullptr) {
            return 100;
        }
        const D2D1_COLOR_F c = D2D1::ColorF(0x336699U, 0.5F);
        const D2D1_MATRIX_3X2_F rot = D2D1::Matrix3x2F::Rotation(90.0F);
        if (!approx(c.alpha, 0.5F) || !approx(rot.m12, 1.0F)) {
            shim_factory->Release();
            return 101;
        }
        shim_factory->Release();
    }
#endif

    return 0;
}
