#include "progpu_native_direct2d_1_1.hpp"
#include "progpu_native_direct2d_render_target.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <cwchar>
#include <limits>
#include <memory>
#include <mutex>
#include <new>
#include <string>
#include <utility>
#include <vector>

namespace progpu::native::direct2d::compat::detail {
namespace {

constexpr std::uint32_t dxgi_format_r32g32b32a32_float = 2U;
constexpr std::uint32_t dxgi_format_r16g16b16a16_float = 10U;
constexpr std::uint32_t dxgi_format_r16g16b16a16_unorm = 11U;
constexpr std::uint32_t dxgi_format_r8g8b8a8_unorm = 28U;
constexpr std::uint32_t dxgi_format_r8g8b8a8_unorm_srgb = 29U;
constexpr std::uint32_t dxgi_format_a8_unorm = 65U;
constexpr std::uint32_t dxgi_format_b8g8r8a8_unorm = 87U;
constexpr std::uint32_t dxgi_format_b8g8r8a8_unorm_srgb = 91U;

constexpr matrix_3x2_f identity_matrix{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};

constexpr std::array<com::guid, 25U> k_builtin_effect_clsids{
    clsid_d2d1_gaussian_blur,
    clsid_d2d1_directional_blur,
    clsid_d2d1_color_matrix,
    clsid_d2d1_affine_transform_2d,
    clsid_d2d1_crop,
    clsid_d2d1_border,
    clsid_d2d1_flood,
    clsid_d2d1_composite,
    clsid_d2d1_blend,
    clsid_d2d1_shadow,
    clsid_d2d1_opacity,
    clsid_d2d1_saturation,
    clsid_d2d1_hue_rotation,
    clsid_d2d1_scale,
    clsid_d2d1_tile,
    clsid_d2d1_convolve_matrix,
    clsid_d2d1_brightness,
    clsid_d2d1_contrast,
    clsid_d2d1_exposure,
    clsid_d2d1_tint,
    clsid_d2d1_grayscale,
    clsid_d2d1_invert,
    clsid_d2d1_sepia,
    clsid_d2d1_vignette,
    clsid_d2d1_opacity_metadata};

constexpr com::guid portable_command_list_native_id{
    0x6A29C318U, 0x3D4FU, 0x4E8AU,
    {0x91U, 0xB7U, 0x22U, 0x4CU, 0x8EU, 0xF1U, 0x10U, 0xA3U}};

constexpr com::guid portable_effect_output_native_id{
    0x7B3AD429U, 0x4E50U, 0x4F9BU,
    {0xA2U, 0xC8U, 0x33U, 0x5DU, 0x9FU, 0x02U, 0x21U, 0xB4U}};

constexpr com::guid portable_image_brush_native_id{
    0x8C4BE53AU, 0x5F61U, 0x40ACU,
    {0xB3U, 0xD9U, 0x44U, 0x6EU, 0xA0U, 0x13U, 0x32U, 0xC5U}};

[[nodiscard]] bool valid_opacity(float opacity) noexcept
{
    return std::isfinite(opacity);
}

[[nodiscard]] bool valid_extend_mode(extend_mode value) noexcept
{
    return value == extend_mode::clamp || value == extend_mode::wrap ||
        value == extend_mode::mirror;
}

[[nodiscard]] bool valid_interpolation_mode(interpolation_mode value) noexcept
{
    return static_cast<std::uint32_t>(value) <=
        static_cast<std::uint32_t>(interpolation_mode::high_quality_cubic);
}

[[nodiscard]] bool valid_composite_mode(composite_mode value) noexcept
{
    return static_cast<std::uint32_t>(value) <=
        static_cast<std::uint32_t>(composite_mode::mask_invert);
}

[[nodiscard]] bool valid_rect(const rectangle_f& rect) noexcept
{
    return std::isfinite(rect.left) && std::isfinite(rect.top) &&
        std::isfinite(rect.right) && std::isfinite(rect.bottom);
}

[[nodiscard]] matrix_3x2_f multiply_matrix(
    const matrix_3x2_f& a,
    const matrix_3x2_f& b) noexcept
{
    return {
        a.m11 * b.m11 + a.m12 * b.m21,
        a.m11 * b.m12 + a.m12 * b.m22,
        a.m21 * b.m11 + a.m22 * b.m21,
        a.m21 * b.m12 + a.m22 * b.m22,
        a.m31 * b.m11 + a.m32 * b.m21 + b.m31,
        a.m31 * b.m12 + a.m32 * b.m22 + b.m32};
}

[[nodiscard]] point_2f transform_point(
    const matrix_3x2_f& m,
    point_2f p) noexcept
{
    return {
        p.x * m.m11 + p.y * m.m21 + m.m31,
        p.x * m.m12 + p.y * m.m22 + m.m32};
}

[[nodiscard]] rectangle_f transform_bounds(
    const matrix_3x2_f& m,
    const rectangle_f& r) noexcept
{
    const std::array<point_2f, 4U> corners{
        transform_point(m, {r.left, r.top}),
        transform_point(m, {r.right, r.top}),
        transform_point(m, {r.right, r.bottom}),
        transform_point(m, {r.left, r.bottom})};
    float min_x = corners[0U].x;
    float max_x = corners[0U].x;
    float min_y = corners[0U].y;
    float max_y = corners[0U].y;
    for (std::size_t i = 1U; i < corners.size(); ++i) {
        min_x = std::min(min_x, corners[i].x);
        max_x = std::max(max_x, corners[i].x);
        min_y = std::min(min_y, corners[i].y);
        max_y = std::max(max_y, corners[i].y);
    }
    return {min_x, min_y, max_x, max_y};
}

[[nodiscard]] rectangle_f union_bounds(
    const rectangle_f& a,
    const rectangle_f& b) noexcept
{
    if (a.right <= a.left || a.bottom <= a.top) {
        return b;
    }
    if (b.right <= b.left || b.bottom <= b.top) {
        return a;
    }
    return {
        std::min(a.left, b.left),
        std::min(a.top, b.top),
        std::max(a.right, b.right),
        std::max(a.bottom, b.bottom)};
}

[[nodiscard]] bool same_factory(resource& r, factory* expected) noexcept
{
    factory* raw = nullptr;
    r.GetFactory(&raw);
    com::pointer<factory> actual;
    actual.attach(raw);
    return actual.get() == expected;
}

class portable_color_context final : public color_context {
public:
    portable_color_context(
        factory* owner,
        color_space space,
        std::vector<std::byte> profile) noexcept
        : owner_(owner), space_(space), profile_(std::move(profile))
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, color_context_interface_id)) {
            *value = static_cast<color_context*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    color_space PROGPU_NATIVE_COM_CALL GetColorSpace() const noexcept override
    {
        return space_;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetProfileSize()
        const noexcept override
    {
        return static_cast<std::uint32_t>(profile_.size());
    }

    com::result PROGPU_NATIVE_COM_CALL GetProfile(
        std::uint8_t* profile,
        std::uint32_t profile_size) const noexcept override
    {
        if (profile == nullptr) {
            return com::pointer_error;
        }
        if (profile_size < profile_.size()) {
            return com::invalid_argument;
        }
        if (!profile_.empty()) {
            std::memcpy(profile, profile_.data(), profile_.size());
        }
        return com::ok;
    }

private:
    friend class com::atomic_reference_count<portable_color_context>;
    ~portable_color_context() = default;

    com::atomic_reference_count<portable_color_context> reference_count_;
    com::pointer<factory> owner_;
    color_space space_ = color_space::srgb;
    std::vector<std::byte> profile_;
};

struct portable_image_brush_native : com::unknown {
    virtual void PROGPU_NATIVE_COM_CALL GetSnapshot(
        image** image_value,
        rectangle_f* source_rect,
        extend_mode* extend_x,
        extend_mode* extend_y,
        interpolation_mode* interp,
        float* opacity,
        matrix_3x2_f* transform) const noexcept = 0;
};

class portable_image_brush final :
    public image_brush,
    public portable_image_brush_native {
public:
    portable_image_brush(
        factory* owner,
        image* image_value,
        const image_brush_properties& image_props,
        const brush_properties& brush_props) noexcept
        : owner_(owner),
          image_(image_value),
          source_rect_(image_props.source_rectangle),
          extend_x_(image_props.extend_mode_x),
          extend_y_(image_props.extend_mode_y),
          interpolation_(image_props.interpolation),
          opacity_(brush_props.opacity),
          transform_(brush_props.transform)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, brush_interface_id) ||
            com::guid_equal(interface_id, image_brush_interface_id)) {
            *value = static_cast<image_brush*>(this);
        } else if (com::guid_equal(
                interface_id, portable_image_brush_native_id)) {
            *value = static_cast<portable_image_brush_native*>(this);
        } else {
            return com::no_interface;
        }
        AddRef();
        return com::ok;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    void PROGPU_NATIVE_COM_CALL SetOpacity(float opacity) noexcept override
    {
        if (valid_opacity(opacity)) {
            const std::lock_guard lock(mutex_);
            opacity_ = opacity;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        if (transform != nullptr && core::valid_transform(transform)) {
            const std::lock_guard lock(mutex_);
            transform_ = *transform;
        }
    }

    float PROGPU_NATIVE_COM_CALL GetOpacity() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return opacity_;
    }

    void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept override
    {
        if (transform != nullptr) {
            const std::lock_guard lock(mutex_);
            *transform = transform_;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetImage(image* value) noexcept override
    {
        if (value != nullptr && !same_factory(*value, owner_.get())) {
            return;
        }
        const std::lock_guard lock(mutex_);
        image_ = com::pointer<image>(value);
    }

    void PROGPU_NATIVE_COM_CALL SetExtendModeX(
        extend_mode extend) noexcept override
    {
        if (valid_extend_mode(extend)) {
            const std::lock_guard lock(mutex_);
            extend_x_ = extend;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetExtendModeY(
        extend_mode extend) noexcept override
    {
        if (valid_extend_mode(extend)) {
            const std::lock_guard lock(mutex_);
            extend_y_ = extend;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetInterpolationMode(
        interpolation_mode interpolation) noexcept override
    {
        if (valid_interpolation_mode(interpolation)) {
            const std::lock_guard lock(mutex_);
            interpolation_ = interpolation;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetSourceRectangle(
        const rectangle_f* source_rectangle) noexcept override
    {
        if (source_rectangle != nullptr && valid_rect(*source_rectangle)) {
            const std::lock_guard lock(mutex_);
            source_rect_ = *source_rectangle;
        }
    }

    void PROGPU_NATIVE_COM_CALL GetImage(image** value) const noexcept override
    {
        if (value == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        *value = image_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeX() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return extend_x_;
    }

    extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeY() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return extend_y_;
    }

    interpolation_mode PROGPU_NATIVE_COM_CALL GetInterpolationMode()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return interpolation_;
    }

    void PROGPU_NATIVE_COM_CALL GetSourceRectangle(
        rectangle_f* source_rectangle) const noexcept override
    {
        if (source_rectangle != nullptr) {
            const std::lock_guard lock(mutex_);
            *source_rectangle = source_rect_;
        }
    }

    void PROGPU_NATIVE_COM_CALL GetSnapshot(
        image** image_value,
        rectangle_f* source_rect,
        extend_mode* extend_x,
        extend_mode* extend_y,
        interpolation_mode* interp,
        float* opacity,
        matrix_3x2_f* transform) const noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (image_value != nullptr) {
            *image_value = image_.get();
            if (*image_value != nullptr) {
                (*image_value)->AddRef();
            }
        }
        if (source_rect != nullptr) {
            *source_rect = source_rect_;
        }
        if (extend_x != nullptr) {
            *extend_x = extend_x_;
        }
        if (extend_y != nullptr) {
            *extend_y = extend_y_;
        }
        if (interp != nullptr) {
            *interp = interpolation_;
        }
        if (opacity != nullptr) {
            *opacity = opacity_;
        }
        if (transform != nullptr) {
            *transform = transform_;
        }
    }

private:
    friend class com::atomic_reference_count<portable_image_brush>;
    ~portable_image_brush() = default;

    com::atomic_reference_count<portable_image_brush> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    com::pointer<image> image_;
    rectangle_f source_rect_{};
    extend_mode extend_x_ = extend_mode::clamp;
    extend_mode extend_y_ = extend_mode::clamp;
    interpolation_mode interpolation_ = interpolation_mode::linear;
    float opacity_ = 1.0F;
    matrix_3x2_f transform_ = identity_matrix;
};

/* --- Property / Effect subsystem --- */

struct effect_property_entry final {
    std::wstring name;
    property_type type = property_type::unknown;
    std::vector<std::uint8_t> value;
};

template<typename T>
void append_typed_property(
    std::vector<effect_property_entry>& list,
    const wchar_t* name,
    property_type type,
    const T& default_value)
{
    effect_property_entry entry;
    entry.name = name;
    entry.type = type;
    entry.value.resize(sizeof(T));
    std::memcpy(entry.value.data(), &default_value, sizeof(T));
    list.push_back(std::move(entry));
}

void populate_builtin_effect_properties(
    com::guid_ref effect_id,
    std::vector<effect_property_entry>& props,
    std::uint32_t& default_input_count,
    bool& variable_inputs)
{
    default_input_count = 1U;
    variable_inputs = false;
    if (com::guid_equal(effect_id, clsid_d2d1_gaussian_blur)) {
        append_typed_property<float>(props, L"StandardDeviation", property_type::float_value, 3.0F);
        append_typed_property<std::uint32_t>(props, L"Optimization", property_type::enum_value, 1U);
        append_typed_property<std::uint32_t>(props, L"BorderMode", property_type::enum_value, 0U);
    } else if (com::guid_equal(effect_id, clsid_d2d1_directional_blur)) {
        append_typed_property<float>(props, L"StandardDeviation", property_type::float_value, 3.0F);
        append_typed_property<float>(props, L"Angle", property_type::float_value, 0.0F);
        append_typed_property<std::uint32_t>(props, L"Optimization", property_type::enum_value, 1U);
        append_typed_property<std::uint32_t>(props, L"BorderMode", property_type::enum_value, 0U);
    } else if (com::guid_equal(effect_id, clsid_d2d1_color_matrix)) {
        matrix_5x4_f identity_5x4{};
        identity_5x4.m[0][0] = 1.0F;
        identity_5x4.m[1][1] = 1.0F;
        identity_5x4.m[2][2] = 1.0F;
        identity_5x4.m[3][3] = 1.0F;
        append_typed_property<matrix_5x4_f>(props, L"ColorMatrix", property_type::matrix_5x4, identity_5x4);
        append_typed_property<std::uint32_t>(props, L"AlphaMode", property_type::enum_value, 1U);
        append_typed_property<std::int32_t>(props, L"ClampOutput", property_type::boolean, 0);
    } else if (com::guid_equal(effect_id, clsid_d2d1_affine_transform_2d)) {
        append_typed_property<std::uint32_t>(props, L"InterpolationMode", property_type::enum_value, 1U);
        append_typed_property<std::uint32_t>(props, L"BorderMode", property_type::enum_value, 0U);
        append_typed_property<matrix_3x2_f>(props, L"TransformMatrix", property_type::matrix_3x2, identity_matrix);
        append_typed_property<float>(props, L"Sharpness", property_type::float_value, 0.0F);
    } else if (com::guid_equal(effect_id, clsid_d2d1_crop)) {
        const vector_4f default_rect{
            -std::numeric_limits<float>::infinity(),
            -std::numeric_limits<float>::infinity(),
            std::numeric_limits<float>::infinity(),
            std::numeric_limits<float>::infinity()};
        append_typed_property<vector_4f>(props, L"Rect", property_type::vector4, default_rect);
    } else if (com::guid_equal(effect_id, clsid_d2d1_border)) {
        append_typed_property<std::uint32_t>(props, L"EdgeModeX", property_type::enum_value, 0U);
        append_typed_property<std::uint32_t>(props, L"EdgeModeY", property_type::enum_value, 0U);
    } else if (com::guid_equal(effect_id, clsid_d2d1_flood)) {
        default_input_count = 0U;
        const vector_4f black{0.0F, 0.0F, 0.0F, 1.0F};
        append_typed_property<vector_4f>(props, L"Color", property_type::vector4, black);
    } else if (com::guid_equal(effect_id, clsid_d2d1_composite)) {
        default_input_count = 2U;
        variable_inputs = true;
        append_typed_property<std::uint32_t>(props, L"Mode", property_type::enum_value, 0U);
    } else if (com::guid_equal(effect_id, clsid_d2d1_blend)) {
        default_input_count = 2U;
        append_typed_property<std::uint32_t>(props, L"Mode", property_type::enum_value, 0U);
    } else if (com::guid_equal(effect_id, clsid_d2d1_shadow)) {
        append_typed_property<float>(props, L"BlurStandardDeviation", property_type::float_value, 3.0F);
        const vector_4f black{0.0F, 0.0F, 0.0F, 1.0F};
        append_typed_property<vector_4f>(props, L"Color", property_type::vector4, black);
        append_typed_property<std::uint32_t>(props, L"Optimization", property_type::enum_value, 1U);
    } else if (com::guid_equal(effect_id, clsid_d2d1_opacity)) {
        append_typed_property<float>(props, L"Opacity", property_type::float_value, 1.0F);
    } else if (com::guid_equal(effect_id, clsid_d2d1_saturation)) {
        append_typed_property<float>(props, L"Saturation", property_type::float_value, 0.5F);
    } else if (com::guid_equal(effect_id, clsid_d2d1_hue_rotation)) {
        append_typed_property<float>(props, L"Angle", property_type::float_value, 0.0F);
    } else if (com::guid_equal(effect_id, clsid_d2d1_scale)) {
        append_typed_property<vector_2f>(props, L"Scale", property_type::vector2, vector_2f{1.0F, 1.0F});
        append_typed_property<vector_2f>(props, L"CenterPoint", property_type::vector2, vector_2f{0.0F, 0.0F});
        append_typed_property<std::uint32_t>(props, L"InterpolationMode", property_type::enum_value, 1U);
        append_typed_property<std::uint32_t>(props, L"BorderMode", property_type::enum_value, 0U);
        append_typed_property<float>(props, L"Sharpness", property_type::float_value, 0.0F);
    } else if (com::guid_equal(effect_id, clsid_d2d1_tile)) {
        append_typed_property<vector_4f>(props, L"Rect", property_type::vector4, vector_4f{0.0F, 0.0F, 0.0F, 0.0F});
    } else if (com::guid_equal(effect_id, clsid_d2d1_convolve_matrix)) {
        append_typed_property<vector_2f>(props, L"KernelUnitLength", property_type::vector2, vector_2f{1.0F, 1.0F});
        append_typed_property<std::uint32_t>(props, L"ScaleMode", property_type::enum_value, 1U);
        append_typed_property<std::uint32_t>(props, L"KernelSizeX", property_type::uint32, 3U);
        append_typed_property<std::uint32_t>(props, L"KernelSizeY", property_type::uint32, 3U);
        std::array<float, 9U> identity_kernel{0.0F, 0.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F, 0.0F, 0.0F};
        append_typed_property<std::array<float, 9U>>(props, L"KernelMatrix", property_type::blob, identity_kernel);
        append_typed_property<float>(props, L"Divisor", property_type::float_value, 1.0F);
        append_typed_property<float>(props, L"Bias", property_type::float_value, 0.0F);
        append_typed_property<vector_2f>(props, L"KernelOffset", property_type::vector2, vector_2f{0.0F, 0.0F});
        append_typed_property<std::int32_t>(props, L"PreserveAlpha", property_type::boolean, 0);
        append_typed_property<std::uint32_t>(props, L"BorderMode", property_type::enum_value, 0U);
        append_typed_property<std::int32_t>(props, L"ClampOutput", property_type::boolean, 0);
    } else if (com::guid_equal(effect_id, clsid_d2d1_brightness)) {
        append_typed_property<vector_2f>(props, L"WhitePoint", property_type::vector2, vector_2f{1.0F, 1.0F});
        append_typed_property<vector_2f>(props, L"BlackPoint", property_type::vector2, vector_2f{0.0F, 0.0F});
    } else if (com::guid_equal(effect_id, clsid_d2d1_contrast)) {
        append_typed_property<float>(props, L"Contrast", property_type::float_value, 0.0F);
        append_typed_property<std::int32_t>(props, L"ClampInput", property_type::boolean, 0);
    } else if (com::guid_equal(effect_id, clsid_d2d1_exposure)) {
        append_typed_property<float>(props, L"ExposureValue", property_type::float_value, 0.0F);
    } else if (com::guid_equal(effect_id, clsid_d2d1_tint)) {
        append_typed_property<vector_4f>(props, L"Color", property_type::vector4, vector_4f{1.0F, 1.0F, 1.0F, 1.0F});
        append_typed_property<std::int32_t>(props, L"ClampOutput", property_type::boolean, 0);
    } else if (com::guid_equal(effect_id, clsid_d2d1_sepia)) {
        append_typed_property<float>(props, L"Intensity", property_type::float_value, 0.5F);
        append_typed_property<std::uint32_t>(props, L"AlphaMode", property_type::enum_value, 1U);
    } else if (com::guid_equal(effect_id, clsid_d2d1_vignette)) {
        append_typed_property<vector_4f>(props, L"Color", property_type::vector4, vector_4f{0.0F, 0.0F, 0.0F, 1.0F});
        append_typed_property<float>(props, L"TransitionSize", property_type::float_value, 0.1F);
        append_typed_property<float>(props, L"Strength", property_type::float_value, 0.5F);
    } else if (com::guid_equal(effect_id, clsid_d2d1_opacity_metadata)) {
        append_typed_property<vector_4f>(props, L"InputOpaqueRect", property_type::vector4, vector_4f{0.0F, 0.0F, 0.0F, 0.0F});
    }
}

class portable_effect;

struct portable_effect_output_native : com::unknown {
    virtual com::guid PROGPU_NATIVE_COM_CALL GetEffectId() const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL GetOwnerEffect(
        effect** out_effect) const noexcept = 0;
};

class portable_effect_output_image final :
    public image,
    public portable_effect_output_native {
public:
    portable_effect_output_image(
        factory* owner,
        effect* effect_owner,
        com::guid effect_id) noexcept
        : owner_(owner), effect_owner_(effect_owner), effect_id_(effect_id)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, image_interface_id)) {
            *value = static_cast<image*>(this);
        } else if (com::guid_equal(
                interface_id, portable_effect_output_native_id)) {
            *value = static_cast<portable_effect_output_native*>(this);
        } else {
            return com::no_interface;
        }
        AddRef();
        return com::ok;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    com::guid PROGPU_NATIVE_COM_CALL GetEffectId() const noexcept override
    {
        return effect_id_;
    }

    void PROGPU_NATIVE_COM_CALL GetOwnerEffect(
        effect** out_effect) const noexcept override
    {
        if (out_effect == nullptr) {
            return;
        }
        *out_effect = effect_owner_.get();
        if (*out_effect != nullptr) {
            (*out_effect)->AddRef();
        }
    }

private:
    friend class com::atomic_reference_count<portable_effect_output_image>;
    ~portable_effect_output_image() = default;

    com::atomic_reference_count<portable_effect_output_image> reference_count_;
    com::pointer<factory> owner_;
    com::pointer<effect> effect_owner_;
    com::guid effect_id_{};
};

class portable_effect_properties_view final : public properties {
public:
    explicit portable_effect_properties_view(
        std::vector<effect_property_entry> entries) noexcept
        : entries_(std::move(entries))
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, properties_interface_id)) {
            *value = static_cast<properties*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyCount()
        const noexcept override
    {
        return static_cast<std::uint32_t>(entries_.size());
    }

    com::result PROGPU_NATIVE_COM_CALL GetPropertyName(
        std::uint32_t index,
        wchar_t* name,
        std::uint32_t name_count) const noexcept override
    {
        if (name == nullptr) {
            return com::pointer_error;
        }
        if (index >= entries_.size()) {
            return com::invalid_argument;
        }
        const auto& prop_name = entries_[index].name;
        if (name_count <= prop_name.size()) {
            return com::invalid_argument;
        }
        std::copy(prop_name.begin(), prop_name.end(), name);
        name[prop_name.size()] = L'\0';
        return com::ok;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyNameLength(
        std::uint32_t index) const noexcept override
    {
        return index < entries_.size()
            ? static_cast<std::uint32_t>(entries_[index].name.size())
            : 0U;
    }

    property_type PROGPU_NATIVE_COM_CALL GetType(
        std::uint32_t index) const noexcept override
    {
        return index < entries_.size()
            ? entries_[index].type
            : property_type::unknown;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyIndex(
        const wchar_t* name) const noexcept override
    {
        if (name == nullptr) {
            return invalid_property_index;
        }
        for (std::size_t i = 0U; i < entries_.size(); ++i) {
            if (entries_[i].name == name) {
                return static_cast<std::uint32_t>(i);
            }
        }
        return invalid_property_index;
    }

    com::result PROGPU_NATIVE_COM_CALL SetValueByName(
        const wchar_t*,
        property_type,
        const std::uint8_t*,
        std::uint32_t) noexcept override
    {
        return com::invalid_argument;
    }

    com::result PROGPU_NATIVE_COM_CALL SetValue(
        std::uint32_t,
        property_type,
        const std::uint8_t*,
        std::uint32_t) noexcept override
    {
        return com::invalid_argument;
    }

    com::result PROGPU_NATIVE_COM_CALL GetValueByName(
        const wchar_t* name,
        property_type type,
        std::uint8_t* data,
        std::uint32_t data_size) const noexcept override
    {
        const std::uint32_t idx = GetPropertyIndex(name);
        return idx == invalid_property_index
            ? com::invalid_argument
            : GetValue(idx, type, data, data_size);
    }

    com::result PROGPU_NATIVE_COM_CALL GetValue(
        std::uint32_t index,
        property_type type,
        std::uint8_t* data,
        std::uint32_t data_size) const noexcept override
    {
        if (data == nullptr) {
            return com::pointer_error;
        }
        if (index >= entries_.size()) {
            return com::invalid_argument;
        }
        const auto& entry = entries_[index];
        if (type != property_type::unknown && type != entry.type) {
            return com::invalid_argument;
        }
        if (data_size < entry.value.size()) {
            return com::invalid_argument;
        }
        std::memcpy(data, entry.value.data(), entry.value.size());
        return com::ok;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetValueSize(
        std::uint32_t index) const noexcept override
    {
        return index < entries_.size()
            ? static_cast<std::uint32_t>(entries_[index].value.size())
            : 0U;
    }

    com::result PROGPU_NATIVE_COM_CALL GetSubProperties(
        std::uint32_t,
        properties** sub_properties) const noexcept override
    {
        if (sub_properties == nullptr) {
            return com::pointer_error;
        }
        *sub_properties = nullptr;
        return com::no_interface;
    }

private:
    friend class com::atomic_reference_count<portable_effect_properties_view>;
    ~portable_effect_properties_view() = default;

    com::atomic_reference_count<portable_effect_properties_view>
        reference_count_;
    std::vector<effect_property_entry> entries_;
};

class portable_effect final : public effect {
public:
    portable_effect(
        factory* owner,
        com::guid effect_id,
        std::vector<effect_property_entry> entries,
        std::uint32_t input_count,
        bool variable_inputs)
        : owner_(owner),
          effect_id_(effect_id),
          entries_(std::move(entries)),
          inputs_(input_count),
          variable_inputs_(variable_inputs)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, properties_interface_id) ||
            com::guid_equal(interface_id, effect_interface_id)) {
            *value = static_cast<effect*>(this);
            AddRef();
            return com::ok;
        }
        if (com::guid_equal(interface_id, image_interface_id)) {
            image* out = nullptr;
            GetOutput(&out);
            if (out == nullptr) {
                return com::out_of_memory;
            }
            *value = out;
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyCount()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return static_cast<std::uint32_t>(entries_.size());
    }

    com::result PROGPU_NATIVE_COM_CALL GetPropertyName(
        std::uint32_t index,
        wchar_t* name,
        std::uint32_t name_count) const noexcept override
    {
        if (name == nullptr) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        if (index >= entries_.size()) {
            return com::invalid_argument;
        }
        const auto& prop_name = entries_[index].name;
        if (name_count <= prop_name.size()) {
            return com::invalid_argument;
        }
        std::copy(prop_name.begin(), prop_name.end(), name);
        name[prop_name.size()] = L'\0';
        return com::ok;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyNameLength(
        std::uint32_t index) const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return index < entries_.size()
            ? static_cast<std::uint32_t>(entries_[index].name.size())
            : 0U;
    }

    property_type PROGPU_NATIVE_COM_CALL GetType(
        std::uint32_t index) const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return index < entries_.size()
            ? entries_[index].type
            : property_type::unknown;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetPropertyIndex(
        const wchar_t* name) const noexcept override
    {
        if (name == nullptr) {
            return invalid_property_index;
        }
        const std::lock_guard lock(mutex_);
        for (std::size_t i = 0U; i < entries_.size(); ++i) {
            if (entries_[i].name == name) {
                return static_cast<std::uint32_t>(i);
            }
        }
        return invalid_property_index;
    }

    com::result PROGPU_NATIVE_COM_CALL SetValueByName(
        const wchar_t* name,
        property_type type,
        const std::uint8_t* data,
        std::uint32_t data_size) noexcept override
    {
        const std::uint32_t idx = GetPropertyIndex(name);
        return idx == invalid_property_index
            ? com::invalid_argument
            : SetValue(idx, type, data, data_size);
    }

    com::result PROGPU_NATIVE_COM_CALL SetValue(
        std::uint32_t index,
        property_type type,
        const std::uint8_t* data,
        std::uint32_t data_size) noexcept override
    {
        if (data == nullptr && data_size > 0U) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        if (index >= entries_.size()) {
            return com::invalid_argument;
        }
        auto& entry = entries_[index];
        if (type != property_type::unknown && type != entry.type) {
            return com::invalid_argument;
        }
        if (entry.type == property_type::blob) {
            try {
                entry.value.assign(data, data + data_size);
                return com::ok;
            } catch (const std::bad_alloc&) {
                return com::out_of_memory;
            }
        }
        if (data_size != entry.value.size()) {
            return com::invalid_argument;
        }
        if (data_size > 0U) {
            std::memcpy(entry.value.data(), data, data_size);
        }
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetValueByName(
        const wchar_t* name,
        property_type type,
        std::uint8_t* data,
        std::uint32_t data_size) const noexcept override
    {
        const std::uint32_t idx = GetPropertyIndex(name);
        return idx == invalid_property_index
            ? com::invalid_argument
            : GetValue(idx, type, data, data_size);
    }

    com::result PROGPU_NATIVE_COM_CALL GetValue(
        std::uint32_t index,
        property_type type,
        std::uint8_t* data,
        std::uint32_t data_size) const noexcept override
    {
        if (data == nullptr) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        if (index >= entries_.size()) {
            return com::invalid_argument;
        }
        const auto& entry = entries_[index];
        if (type != property_type::unknown && type != entry.type) {
            return com::invalid_argument;
        }
        if (data_size < entry.value.size()) {
            return com::invalid_argument;
        }
        if (!entry.value.empty()) {
            std::memcpy(data, entry.value.data(), entry.value.size());
        }
        return com::ok;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetValueSize(
        std::uint32_t index) const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return index < entries_.size()
            ? static_cast<std::uint32_t>(entries_[index].value.size())
            : 0U;
    }

    com::result PROGPU_NATIVE_COM_CALL GetSubProperties(
        std::uint32_t,
        properties** sub_properties) const noexcept override
    {
        if (sub_properties == nullptr) {
            return com::pointer_error;
        }
        *sub_properties = nullptr;
        return com::no_interface;
    }

    void PROGPU_NATIVE_COM_CALL SetInput(
        std::uint32_t index,
        image* input,
        std::int32_t) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (index >= inputs_.size()) {
            return;
        }
        inputs_[index] = com::pointer<image>(input);
    }

    com::result PROGPU_NATIVE_COM_CALL SetInputCount(
        std::uint32_t input_count) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!variable_inputs_ && input_count != inputs_.size()) {
            return com::invalid_argument;
        }
        try {
            inputs_.resize(input_count);
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        }
    }

    void PROGPU_NATIVE_COM_CALL GetInput(
        std::uint32_t index,
        image** input) const noexcept override
    {
        if (input == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        if (index >= inputs_.size()) {
            *input = nullptr;
            return;
        }
        *input = inputs_[index].get();
        if (*input != nullptr) {
            (*input)->AddRef();
        }
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetInputCount()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return static_cast<std::uint32_t>(inputs_.size());
    }

    void PROGPU_NATIVE_COM_CALL GetOutput(
        image** output_image) const noexcept override
    {
        if (output_image == nullptr) {
            return;
        }
        *output_image = new (std::nothrow) portable_effect_output_image(
            owner_.get(),
            const_cast<portable_effect*>(this),
            effect_id_);
    }

private:
    friend class com::atomic_reference_count<portable_effect>;
    ~portable_effect() = default;

    com::atomic_reference_count<portable_effect> reference_count_;
    com::pointer<factory> owner_;
    com::guid effect_id_{};
    mutable std::mutex mutex_;
    std::vector<effect_property_entry> entries_;
    std::vector<com::pointer<image>> inputs_;
    bool variable_inputs_ = false;
};

/* --- Command List subsystem --- */

enum class recorded_command_kind : std::uint32_t {
    begin_draw = 0U,
    end_draw,
    set_antialias_mode,
    set_tags,
    set_text_antialias_mode,
    set_text_rendering_params,
    set_transform,
    set_primitive_blend,
    set_unit_mode,
    clear,
    draw_line,
    draw_geometry,
    draw_rectangle,
    draw_bitmap,
    draw_image,
    fill_mesh,
    fill_opacity_mask,
    fill_geometry,
    fill_rectangle,
    push_axis_aligned_clip,
    push_layer,
    pop_axis_aligned_clip,
    pop_layer,
    draw_glyph_run
};

struct recorded_command final {
    recorded_command_kind kind = recorded_command_kind::begin_draw;
    antialias_mode antialias = antialias_mode::per_primitive;
    text_antialias_mode text_antialias = text_antialias_mode::default_value;
    primitive_blend blend = primitive_blend::source_over;
    unit_mode units = unit_mode::dips;
    std::uint64_t tag1 = 0U;
    std::uint64_t tag2 = 0U;
    matrix_3x2_f transform = identity_matrix;
    bool has_color = false;
    color_f color{};
    point_2f p0{};
    point_2f p1{};
    bool has_rect0 = false;
    rectangle_f rect0{};
    bool has_rect1 = false;
    rectangle_f rect1{};
    bool has_point0 = false;
    float float0 = 0.0F;
    interpolation_mode interp = interpolation_mode::linear;
    composite_mode composite = composite_mode::source_over;
    bool has_perspective = false;
    matrix_4x4_f perspective{};
    measuring_mode measuring = measuring_mode::natural;
    layer_parameters1 layer_params{};
    com::pointer<rendering_parameters> rendering_params;
    com::pointer<brush> brush0;
    com::pointer<brush> brush1;
    com::pointer<stroke_style> stroke;
    com::pointer<geometry> geom;
    com::pointer<bitmap> bmp;
    com::pointer<image> img;
    com::pointer<mesh> mesh_ref;
    com::pointer<layer> layer_ref;
    com::pointer<font_face> font_face_ref;
    std::vector<std::uint16_t> glyph_indices;
    std::vector<float> glyph_advances;
    std::vector<glyph_offset> glyph_offsets;
    std::int32_t is_sideways = 0;
    std::uint32_t bidi_level = 0U;
};

struct portable_command_list_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL AppendCommand(
        const recorded_command& cmd) noexcept = 0;
    virtual bool PROGPU_NATIVE_COM_CALL IsClosed() const noexcept = 0;
    virtual rectangle_f PROGPU_NATIVE_COM_CALL GetRecordedBounds()
        const noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL ExpandRecordedBounds(
        const rectangle_f& bounds) noexcept = 0;
};

class portable_command_list final :
    public command_list,
    public portable_command_list_native {
public:
    explicit portable_command_list(factory* owner) noexcept
        : owner_(owner)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, image_interface_id) ||
            com::guid_equal(interface_id, command_list_interface_id)) {
            *value = static_cast<command_list*>(this);
        } else if (com::guid_equal(
                interface_id, portable_command_list_native_id)) {
            *value = static_cast<portable_command_list_native*>(this);
        } else {
            return com::no_interface;
        }
        AddRef();
        return com::ok;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    com::result PROGPU_NATIVE_COM_CALL Stream(
        command_sink* sink) noexcept override
    {
        if (sink == nullptr) {
            return com::pointer_error;
        }
        std::vector<recorded_command> snapshot;
        {
            const std::lock_guard lock(mutex_);
            if (!closed_) {
                return wrong_state;
            }
            try {
                snapshot = commands_;
            } catch (const std::bad_alloc&) {
                return com::out_of_memory;
            }
        }
        com::result status = sink->BeginDraw();
        if (com::failed(status)) {
            return status;
        }
        for (const auto& cmd : snapshot) {
            switch (cmd.kind) {
            case recorded_command_kind::begin_draw:
            case recorded_command_kind::end_draw:
                status = com::ok;
                break;
            case recorded_command_kind::set_antialias_mode:
                status = sink->SetAntialiasMode(cmd.antialias);
                break;
            case recorded_command_kind::set_tags:
                status = sink->SetTags(cmd.tag1, cmd.tag2);
                break;
            case recorded_command_kind::set_text_antialias_mode:
                status = sink->SetTextAntialiasMode(cmd.text_antialias);
                break;
            case recorded_command_kind::set_text_rendering_params:
                status = sink->SetTextRenderingParams(
                    cmd.rendering_params.get());
                break;
            case recorded_command_kind::set_transform:
                status = sink->SetTransform(&cmd.transform);
                break;
            case recorded_command_kind::set_primitive_blend:
                status = sink->SetPrimitiveBlend(cmd.blend);
                break;
            case recorded_command_kind::set_unit_mode:
                status = sink->SetUnitMode(cmd.units);
                break;
            case recorded_command_kind::clear:
                status = sink->Clear(cmd.has_color ? &cmd.color : nullptr);
                break;
            case recorded_command_kind::draw_line:
                status = sink->DrawLine(
                    cmd.p0, cmd.p1, cmd.brush0.get(), cmd.float0,
                    cmd.stroke.get());
                break;
            case recorded_command_kind::draw_geometry:
                status = sink->DrawGeometry(
                    cmd.geom.get(), cmd.brush0.get(), cmd.float0,
                    cmd.stroke.get());
                break;
            case recorded_command_kind::draw_rectangle:
                status = sink->DrawRectangle(
                    &cmd.rect0, cmd.brush0.get(), cmd.float0, cmd.stroke.get());
                break;
            case recorded_command_kind::draw_bitmap:
                status = sink->DrawBitmap(
                    cmd.bmp.get(),
                    cmd.has_rect0 ? &cmd.rect0 : nullptr,
                    cmd.float0,
                    cmd.interp,
                    cmd.has_rect1 ? &cmd.rect1 : nullptr,
                    cmd.has_perspective ? &cmd.perspective : nullptr);
                break;
            case recorded_command_kind::draw_image:
                status = sink->DrawImage(
                    cmd.img.get(),
                    cmd.has_point0 ? &cmd.p0 : nullptr,
                    cmd.has_rect0 ? &cmd.rect0 : nullptr,
                    cmd.interp,
                    cmd.composite);
                break;
            case recorded_command_kind::fill_mesh:
                status = sink->FillMesh(cmd.mesh_ref.get(), cmd.brush0.get());
                break;
            case recorded_command_kind::fill_opacity_mask:
                status = sink->FillOpacityMask(
                    cmd.bmp.get(),
                    cmd.brush0.get(),
                    cmd.has_rect0 ? &cmd.rect0 : nullptr,
                    cmd.has_rect1 ? &cmd.rect1 : nullptr);
                break;
            case recorded_command_kind::fill_geometry:
                status = sink->FillGeometry(
                    cmd.geom.get(), cmd.brush0.get(), cmd.brush1.get());
                break;
            case recorded_command_kind::fill_rectangle:
                status = sink->FillRectangle(&cmd.rect0, cmd.brush0.get());
                break;
            case recorded_command_kind::push_axis_aligned_clip:
                status = sink->PushAxisAlignedClip(&cmd.rect0, cmd.antialias);
                break;
            case recorded_command_kind::push_layer: {
                layer_parameters1 params = cmd.layer_params;
                params.geometric_mask = cmd.geom.get();
                params.opacity_brush = cmd.brush0.get();
                status = sink->PushLayer(&params, cmd.layer_ref.get());
                break;
            }
            case recorded_command_kind::pop_axis_aligned_clip:
                status = sink->PopAxisAlignedClip();
                break;
            case recorded_command_kind::pop_layer:
                status = sink->PopLayer();
                break;
            case recorded_command_kind::draw_glyph_run: {
                glyph_run run{};
                run.font_face_value = cmd.font_face_ref.get();
                run.font_em_size = cmd.float0;
                run.glyph_count = static_cast<std::uint32_t>(
                    cmd.glyph_indices.size());
                run.glyph_indices = cmd.glyph_indices.empty()
                    ? nullptr
                    : cmd.glyph_indices.data();
                run.glyph_advances = cmd.glyph_advances.empty()
                    ? nullptr
                    : cmd.glyph_advances.data();
                run.glyph_offsets = cmd.glyph_offsets.empty()
                    ? nullptr
                    : cmd.glyph_offsets.data();
                run.is_sideways = cmd.is_sideways;
                run.bidi_level = cmd.bidi_level;
                status = sink->DrawGlyphRun(
                    cmd.p0, &run, nullptr, cmd.brush0.get(), cmd.measuring);
                break;
            }
            }
            if (com::failed(status)) {
                (void)sink->EndDraw();
                return status;
            }
        }
        return sink->EndDraw();
    }

    com::result PROGPU_NATIVE_COM_CALL Close() noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (closed_) {
            return wrong_state;
        }
        closed_ = true;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL AppendCommand(
        const recorded_command& cmd) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (closed_) {
            return wrong_state;
        }
        try {
            commands_.push_back(cmd);
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        }
    }

    bool PROGPU_NATIVE_COM_CALL IsClosed() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return closed_;
    }

    rectangle_f PROGPU_NATIVE_COM_CALL GetRecordedBounds()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return bounds_;
    }

    void PROGPU_NATIVE_COM_CALL ExpandRecordedBounds(
        const rectangle_f& bounds) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!has_bounds_) {
            bounds_ = bounds;
            has_bounds_ = true;
        } else {
            bounds_ = union_bounds(bounds_, bounds);
        }
    }

private:
    friend class com::atomic_reference_count<portable_command_list>;
    ~portable_command_list() = default;

    com::atomic_reference_count<portable_command_list> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    std::vector<recorded_command> commands_;
    bool closed_ = false;
    bool has_bounds_ = false;
    rectangle_f bounds_{};
};

/* --- Device Context & Replay Sink --- */

class portable_device_context;

class device_context_replay_sink final : public command_sink {
public:
    device_context_replay_sink(
        device_context* target,
        const matrix_3x2_f& base_transform) noexcept
        : target_(target), base_transform_(base_transform)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, command_sink_interface_id)) {
            *value = static_cast<command_sink*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    com::result PROGPU_NATIVE_COM_CALL BeginDraw() noexcept override
    {
        target_->SetTransform(&base_transform_);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL EndDraw() noexcept override
    {
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL SetAntialiasMode(
        antialias_mode mode) noexcept override
    {
        target_->SetAntialiasMode(mode);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL SetTags(
        std::uint64_t tag1,
        std::uint64_t tag2) noexcept override
    {
        target_->SetTags(tag1, tag2);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL SetTextAntialiasMode(
        text_antialias_mode mode) noexcept override
    {
        target_->SetTextAntialiasMode(mode);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL SetTextRenderingParams(
        rendering_parameters* parameters) noexcept override
    {
        target_->SetTextRenderingParams(parameters);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        if (transform == nullptr) {
            target_->SetTransform(&base_transform_);
            return com::ok;
        }
        const matrix_3x2_f composed = multiply_matrix(*transform, base_transform_);
        target_->SetTransform(&composed);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL SetPrimitiveBlend(
        primitive_blend blend) noexcept override
    {
        target_->SetPrimitiveBlend(blend);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL SetUnitMode(
        unit_mode mode) noexcept override
    {
        target_->SetUnitMode(mode);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL Clear(
        const color_f* color) noexcept override
    {
        target_->Clear(color);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawGlyphRun(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        const glyph_run_description* description,
        brush* foreground_brush,
        measuring_mode measuring) noexcept override
    {
        target_->DrawGlyphRun1(
            baseline_origin, glyphs, description, foreground_brush, measuring);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawLine(
        point_2f point0,
        point_2f point1,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        target_->DrawLine(point0, point1, brush_value, stroke_width, style);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawGeometry(
        geometry* geometry_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        target_->DrawGeometry(geometry_value, brush_value, stroke_width, style);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawRectangle(
        const rectangle_f* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        target_->DrawRectangle(rectangle, brush_value, stroke_width, style);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawBitmap(
        bitmap* bitmap_value,
        const rectangle_f* destination_rectangle,
        float opacity,
        interpolation_mode interpolation,
        const rectangle_f* source_rectangle,
        const matrix_4x4_f* perspective_transform) noexcept override
    {
        target_->DrawBitmap1(
            bitmap_value,
            destination_rectangle,
            opacity,
            interpolation,
            source_rectangle,
            perspective_transform);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawImage(
        image* image_value,
        const point_2f* target_offset,
        const rectangle_f* image_rectangle,
        interpolation_mode interpolation,
        composite_mode composite) noexcept override
    {
        target_->DrawImage(
            image_value, target_offset, image_rectangle, interpolation, composite);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawGdiMetafile(
        com::unknown* gdi_metafile,
        const point_2f* target_offset) noexcept override
    {
        target_->DrawGdiMetafile(gdi_metafile, target_offset);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL FillMesh(
        mesh* mesh_value,
        brush* brush_value) noexcept override
    {
        target_->FillMesh(mesh_value, brush_value);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL FillOpacityMask(
        bitmap* opacity_mask,
        brush* brush_value,
        const rectangle_f* destination_rectangle,
        const rectangle_f* source_rectangle) noexcept override
    {
        target_->FillOpacityMask1(
            opacity_mask, brush_value, destination_rectangle, source_rectangle);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL FillGeometry(
        geometry* geometry_value,
        brush* brush_value,
        brush* opacity_brush) noexcept override
    {
        target_->FillGeometry(geometry_value, brush_value, opacity_brush);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL FillRectangle(
        const rectangle_f* rectangle,
        brush* brush_value) noexcept override
    {
        target_->FillRectangle(rectangle, brush_value);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL PushAxisAlignedClip(
        const rectangle_f* clip_rectangle,
        antialias_mode mode) noexcept override
    {
        target_->PushAxisAlignedClip(clip_rectangle, mode);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL PushLayer(
        const layer_parameters1* parameters,
        layer* layer_value) noexcept override
    {
        target_->PushLayer1(parameters, layer_value);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL PopAxisAlignedClip() noexcept override
    {
        target_->PopAxisAlignedClip();
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL PopLayer() noexcept override
    {
        target_->PopLayer();
        return com::ok;
    }

private:
    friend class com::atomic_reference_count<device_context_replay_sink>;
    ~device_context_replay_sink() = default;

    com::atomic_reference_count<device_context_replay_sink> reference_count_;
    device_context* target_ = nullptr;
    matrix_3x2_f base_transform_ = identity_matrix;
};

class portable_device_context final :
    public device_context,
    public scene_render_target_native {
public:
    portable_device_context(
        factory* owner,
        device* parent_device,
        com::pointer<render_target> backing,
        com::pointer<scene_render_target_native> backing_scene,
        com::pointer<scene_layer_options_native> backing_layer_options) noexcept
        : owner_(owner),
          device_(parent_device),
          backing_(std::move(backing)),
          backing_scene_(std::move(backing_scene)),
          backing_layer_options_(std::move(backing_layer_options))
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, render_target_interface_id) ||
            com::guid_equal(interface_id, device_context_interface_id)) {
            *value = static_cast<device_context*>(this);
        } else if (com::guid_equal(
                interface_id, scene_render_target_native_interface_id)) {
            *value = static_cast<scene_render_target_native*>(this);
        } else {
            return com::no_interface;
        }
        AddRef();
        return com::ok;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    /* --- ID2D1RenderTarget methods --- */

    com::result PROGPU_NATIVE_COM_CALL CreateBitmap(
        size_u size,
        const void* source_data,
        std::uint32_t pitch,
        const bitmap_properties* properties,
        bitmap** value) noexcept override
    {
        return backing_->CreateBitmap(size, source_data, pitch, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateBitmapFromWicBitmap(
        com::unknown* source,
        const bitmap_properties* properties,
        bitmap** value) noexcept override
    {
        return backing_->CreateBitmapFromWicBitmap(source, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateSharedBitmap(
        com::guid_ref interface_id,
        void* data,
        const bitmap_properties* properties,
        bitmap** value) noexcept override
    {
        return backing_->CreateSharedBitmap(interface_id, data, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateBitmapBrush(
        bitmap* source,
        const bitmap_brush_properties* bitmap_properties_value,
        const brush_properties* properties,
        bitmap_brush** value) noexcept override
    {
        return backing_->CreateBitmapBrush(
            source, bitmap_properties_value, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateSolidColorBrush(
        const color_f* color,
        const brush_properties* properties,
        solid_color_brush** value) noexcept override
    {
        return backing_->CreateSolidColorBrush(color, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateGradientStopCollection(
        const gradient_stop* gradient_stops,
        std::uint32_t gradient_stop_count,
        gamma color_interpolation_gamma,
        extend_mode extend_mode_value,
        gradient_stop_collection** value) noexcept override
    {
        return backing_->CreateGradientStopCollection(
            gradient_stops,
            gradient_stop_count,
            color_interpolation_gamma,
            extend_mode_value,
            value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateLinearGradientBrush(
        const linear_gradient_brush_properties* gradient_properties,
        const brush_properties* properties,
        gradient_stop_collection* stops,
        linear_gradient_brush** value) noexcept override
    {
        return backing_->CreateLinearGradientBrush(
            gradient_properties, properties, stops, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateRadialGradientBrush(
        const radial_gradient_brush_properties* gradient_properties,
        const brush_properties* properties,
        gradient_stop_collection* stops,
        radial_gradient_brush** value) noexcept override
    {
        return backing_->CreateRadialGradientBrush(
            gradient_properties, properties, stops, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateCompatibleRenderTarget(
        const size_f* desired_size,
        const size_u* desired_pixel_size,
        const pixel_format* desired_format,
        compatible_render_target_options options,
        bitmap_render_target** value) noexcept override
    {
        return backing_->CreateCompatibleRenderTarget(
            desired_size, desired_pixel_size, desired_format, options, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateLayer(
        const size_f* size,
        layer** value) noexcept override
    {
        return backing_->CreateLayer(size, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateMesh(
        mesh** value) noexcept override
    {
        return backing_->CreateMesh(value);
    }

    void PROGPU_NATIVE_COM_CALL DrawLine(
        point_2f point0,
        point_2f point1,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::draw_line;
            cmd.p0 = point0;
            cmd.p1 = point1;
            cmd.brush0 = com::pointer<brush>(brush_value);
            cmd.float0 = stroke_width;
            cmd.stroke = com::pointer<stroke_style>(style);
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            } else {
                const float pad = stroke_width * 0.5F;
                cl->ExpandRecordedBounds(transform_bounds(
                    current_transform_,
                    {std::min(point0.x, point1.x) - pad,
                     std::min(point0.y, point1.y) - pad,
                     std::max(point0.x, point1.x) + pad,
                     std::max(point0.y, point1.y) + pad}));
            }
            return;
        }
        backing_->DrawLine(point0, point1, brush_value, stroke_width, style);
    }

    void PROGPU_NATIVE_COM_CALL DrawRectangle(
        const rectangle_f* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        if (auto cl = active_command_list()) {
            if (rectangle == nullptr) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            recorded_command cmd;
            cmd.kind = recorded_command_kind::draw_rectangle;
            cmd.rect0 = *rectangle;
            cmd.has_rect0 = true;
            cmd.brush0 = com::pointer<brush>(brush_value);
            cmd.float0 = stroke_width;
            cmd.stroke = com::pointer<stroke_style>(style);
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            } else {
                const float pad = stroke_width * 0.5F;
                cl->ExpandRecordedBounds(transform_bounds(
                    current_transform_,
                    {rectangle->left - pad,
                     rectangle->top - pad,
                     rectangle->right + pad,
                     rectangle->bottom + pad}));
            }
            return;
        }
        backing_->DrawRectangle(rectangle, brush_value, stroke_width, style);
    }

    void PROGPU_NATIVE_COM_CALL FillRectangle(
        const rectangle_f* rectangle,
        brush* brush_value) noexcept override
    {
        if (auto cl = active_command_list()) {
            if (rectangle == nullptr) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            recorded_command cmd;
            cmd.kind = recorded_command_kind::fill_rectangle;
            cmd.rect0 = *rectangle;
            cmd.has_rect0 = true;
            cmd.brush0 = com::pointer<brush>(brush_value);
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            } else {
                cl->ExpandRecordedBounds(
                    transform_bounds(current_transform_, *rectangle));
            }
            return;
        }
        if (rectangle != nullptr && brush_value != nullptr &&
            try_fill_rect_with_image_brush(*rectangle, brush_value)) {
            return;
        }
        backing_->FillRectangle(rectangle, brush_value);
    }

    void PROGPU_NATIVE_COM_CALL DrawRoundedRectangle(
        const rounded_rectangle* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        if (auto cl = active_command_list()) {
            com::pointer<rounded_rectangle_geometry> g;
            if (rectangle == nullptr ||
                com::failed(owner_->CreateRoundedRectangleGeometry(
                    rectangle, g.put()))) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            DrawGeometry(g.get(), brush_value, stroke_width, style);
            return;
        }
        backing_->DrawRoundedRectangle(
            rectangle, brush_value, stroke_width, style);
    }

    void PROGPU_NATIVE_COM_CALL FillRoundedRectangle(
        const rounded_rectangle* rectangle,
        brush* brush_value) noexcept override
    {
        if (auto cl = active_command_list()) {
            com::pointer<rounded_rectangle_geometry> g;
            if (rectangle == nullptr ||
                com::failed(owner_->CreateRoundedRectangleGeometry(
                    rectangle, g.put()))) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            FillGeometry(g.get(), brush_value, nullptr);
            return;
        }
        backing_->FillRoundedRectangle(rectangle, brush_value);
    }

    void PROGPU_NATIVE_COM_CALL DrawEllipse(
        const ellipse* ellipse_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        if (auto cl = active_command_list()) {
            com::pointer<ellipse_geometry> g;
            if (ellipse_value == nullptr ||
                com::failed(owner_->CreateEllipseGeometry(
                    ellipse_value, g.put()))) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            DrawGeometry(g.get(), brush_value, stroke_width, style);
            return;
        }
        backing_->DrawEllipse(ellipse_value, brush_value, stroke_width, style);
    }

    void PROGPU_NATIVE_COM_CALL FillEllipse(
        const ellipse* ellipse_value,
        brush* brush_value) noexcept override
    {
        if (auto cl = active_command_list()) {
            com::pointer<ellipse_geometry> g;
            if (ellipse_value == nullptr ||
                com::failed(owner_->CreateEllipseGeometry(
                    ellipse_value, g.put()))) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            FillGeometry(g.get(), brush_value, nullptr);
            return;
        }
        backing_->FillEllipse(ellipse_value, brush_value);
    }

    void PROGPU_NATIVE_COM_CALL DrawGeometry(
        geometry* geometry_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::draw_geometry;
            cmd.geom = com::pointer<geometry>(geometry_value);
            cmd.brush0 = com::pointer<brush>(brush_value);
            cmd.float0 = stroke_width;
            cmd.stroke = com::pointer<stroke_style>(style);
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            } else if (geometry_value != nullptr) {
                rectangle_f b{};
                if (com::succeeded(geometry_value->GetWidenedBounds(
                        stroke_width, style, &current_transform_, 0.25F, &b))) {
                    cl->ExpandRecordedBounds(b);
                }
            }
            return;
        }
        backing_->DrawGeometry(geometry_value, brush_value, stroke_width, style);
    }

    void PROGPU_NATIVE_COM_CALL FillGeometry(
        geometry* geometry_value,
        brush* brush_value,
        brush* opacity_brush) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::fill_geometry;
            cmd.geom = com::pointer<geometry>(geometry_value);
            cmd.brush0 = com::pointer<brush>(brush_value);
            cmd.brush1 = com::pointer<brush>(opacity_brush);
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            } else if (geometry_value != nullptr) {
                rectangle_f b{};
                if (com::succeeded(geometry_value->GetBounds(
                        &current_transform_, &b))) {
                    cl->ExpandRecordedBounds(b);
                }
            }
            return;
        }
        if (geometry_value != nullptr && brush_value != nullptr &&
            opacity_brush == nullptr &&
            try_fill_geometry_with_image_brush(geometry_value, brush_value)) {
            return;
        }
        backing_->FillGeometry(geometry_value, brush_value, opacity_brush);
    }

    void PROGPU_NATIVE_COM_CALL FillMesh(
        mesh* mesh_value,
        brush* brush_value) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::fill_mesh;
            cmd.mesh_ref = com::pointer<mesh>(mesh_value);
            cmd.brush0 = com::pointer<brush>(brush_value);
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            }
            return;
        }
        backing_->FillMesh(mesh_value, brush_value);
    }

    void PROGPU_NATIVE_COM_CALL FillOpacityMask(
        bitmap* mask,
        brush* brush_value,
        opacity_mask_content content,
        const rectangle_f* destination,
        const rectangle_f* source) noexcept override
    {
        if (auto cl = active_command_list()) {
            FillOpacityMask1(mask, brush_value, destination, source);
            return;
        }
        backing_->FillOpacityMask(
            mask, brush_value, content, destination, source);
    }

    void PROGPU_NATIVE_COM_CALL DrawBitmap(
        bitmap* bitmap_value,
        const rectangle_f* destination,
        float opacity,
        bitmap_interpolation_mode interpolation,
        const rectangle_f* source) noexcept override
    {
        if (auto cl = active_command_list()) {
            DrawBitmap1(
                bitmap_value,
                destination,
                opacity,
                interpolation == bitmap_interpolation_mode::nearest_neighbor
                    ? interpolation_mode::nearest_neighbor
                    : interpolation_mode::linear,
                source,
                nullptr);
            return;
        }
        backing_->DrawBitmap(
            bitmap_value, destination, opacity, interpolation, source);
    }

    void PROGPU_NATIVE_COM_CALL DrawText(
        const wchar_t* text,
        std::uint32_t text_length,
        text_format* format,
        const rectangle_f* layout_rectangle,
        brush* default_brush,
        draw_text_options options,
        measuring_mode measuring) noexcept override
    {
        backing_->DrawText(
            text, text_length, format, layout_rectangle, default_brush,
            options, measuring);
    }

    void PROGPU_NATIVE_COM_CALL DrawTextLayout(
        point_2f origin,
        text_layout* layout,
        brush* default_brush,
        draw_text_options options) noexcept override
    {
        backing_->DrawTextLayout(origin, layout, default_brush, options);
    }

    void PROGPU_NATIVE_COM_CALL DrawGlyphRun(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        brush* foreground,
        measuring_mode measuring) noexcept override
    {
        DrawGlyphRun1(baseline_origin, glyphs, nullptr, foreground, measuring);
    }

    void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        if (transform == nullptr) {
            return;
        }
        {
            const std::lock_guard lock(mutex_);
            current_transform_ = *transform;
        }
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::set_transform;
            cmd.transform = *transform;
            (void)cl->AppendCommand(cmd);
            return;
        }
        apply_backing_transform();
    }

    void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept override
    {
        if (transform != nullptr) {
            const std::lock_guard lock(mutex_);
            *transform = current_transform_;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetAntialiasMode(
        antialias_mode mode) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::set_antialias_mode;
            cmd.antialias = mode;
            (void)cl->AppendCommand(cmd);
        }
        backing_->SetAntialiasMode(mode);
    }

    antialias_mode PROGPU_NATIVE_COM_CALL GetAntialiasMode()
        const noexcept override
    {
        return backing_->GetAntialiasMode();
    }

    void PROGPU_NATIVE_COM_CALL SetTextAntialiasMode(
        text_antialias_mode mode) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::set_text_antialias_mode;
            cmd.text_antialias = mode;
            (void)cl->AppendCommand(cmd);
        }
        backing_->SetTextAntialiasMode(mode);
    }

    text_antialias_mode PROGPU_NATIVE_COM_CALL GetTextAntialiasMode()
        const noexcept override
    {
        return backing_->GetTextAntialiasMode();
    }

    void PROGPU_NATIVE_COM_CALL SetTextRenderingParams(
        rendering_parameters* parameters) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::set_text_rendering_params;
            cmd.rendering_params =
                com::pointer<rendering_parameters>(parameters);
            (void)cl->AppendCommand(cmd);
        }
        backing_->SetTextRenderingParams(parameters);
    }

    void PROGPU_NATIVE_COM_CALL GetTextRenderingParams(
        rendering_parameters** parameters) const noexcept override
    {
        backing_->GetTextRenderingParams(parameters);
    }

    void PROGPU_NATIVE_COM_CALL SetTags(
        std::uint64_t tag1,
        std::uint64_t tag2) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::set_tags;
            cmd.tag1 = tag1;
            cmd.tag2 = tag2;
            (void)cl->AppendCommand(cmd);
        }
        backing_->SetTags(tag1, tag2);
    }

    void PROGPU_NATIVE_COM_CALL GetTags(
        std::uint64_t* tag1,
        std::uint64_t* tag2) const noexcept override
    {
        backing_->GetTags(tag1, tag2);
    }

    void PROGPU_NATIVE_COM_CALL PushLayer(
        const layer_parameters* parameters,
        layer* layer_value) noexcept override
    {
        if (auto cl = active_command_list()) {
            if (parameters == nullptr) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            const layer_parameters1 params1{
                parameters->content_bounds,
                parameters->geometric_mask,
                parameters->mask_antialias_mode,
                parameters->mask_transform,
                parameters->opacity,
                parameters->opacity_brush,
                layer_options1::none};
            PushLayer1(&params1, layer_value);
            return;
        }
        backing_->PushLayer(parameters, layer_value);
    }

    void PROGPU_NATIVE_COM_CALL PopLayer() noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::pop_layer;
            (void)cl->AppendCommand(cmd);
            return;
        }
        backing_->PopLayer();
    }

    com::result PROGPU_NATIVE_COM_CALL Flush(
        std::uint64_t* tag1,
        std::uint64_t* tag2) noexcept override
    {
        if (active_command_list()) {
            return cl_error_;
        }
        return backing_->Flush(tag1, tag2);
    }

    void PROGPU_NATIVE_COM_CALL SaveDrawingState(
        drawing_state_block* state) const noexcept override
    {
        if (state == nullptr) {
            return;
        }
        backing_->SaveDrawingState(state);
        drawing_state_block1* raw_block1 = nullptr;
        if (com::succeeded(state->QueryInterface(
                drawing_state_block1_interface_id,
                reinterpret_cast<void**>(&raw_block1))) &&
            raw_block1 != nullptr) {
            com::pointer<drawing_state_block1> block1;
            block1.attach(raw_block1);
            drawing_state_description1 desc1{};
            desc1.antialias = backing_->GetAntialiasMode();
            desc1.text_antialias = backing_->GetTextAntialiasMode();
            backing_->GetTags(&desc1.tag1, &desc1.tag2);
            {
                const std::lock_guard lock(mutex_);
                desc1.transform = current_transform_;
                desc1.blend = primitive_blend_;
                desc1.units = unit_mode_;
            }
            block1->SetDescription1(&desc1);
        }
    }

    void PROGPU_NATIVE_COM_CALL RestoreDrawingState(
        drawing_state_block* state) noexcept override
    {
        if (state == nullptr) {
            return;
        }
        backing_->RestoreDrawingState(state);
        drawing_state_block1* raw_block1 = nullptr;
        if (com::succeeded(state->QueryInterface(
                drawing_state_block1_interface_id,
                reinterpret_cast<void**>(&raw_block1))) &&
            raw_block1 != nullptr) {
            com::pointer<drawing_state_block1> block1;
            block1.attach(raw_block1);
            drawing_state_description1 desc1{};
            block1->GetDescription1(&desc1);
            {
                const std::lock_guard lock(mutex_);
                current_transform_ = desc1.transform;
                primitive_blend_ = desc1.blend;
                unit_mode_ = desc1.units;
            }
            apply_backing_transform();
            return;
        }
        drawing_state_description desc{};
        state->GetDescription(&desc);
        {
            const std::lock_guard lock(mutex_);
            current_transform_ = desc.transform;
        }
        apply_backing_transform();
    }

    void PROGPU_NATIVE_COM_CALL PushAxisAlignedClip(
        const rectangle_f* rectangle,
        antialias_mode mode) noexcept override
    {
        if (auto cl = active_command_list()) {
            if (rectangle == nullptr) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            recorded_command cmd;
            cmd.kind = recorded_command_kind::push_axis_aligned_clip;
            cmd.rect0 = *rectangle;
            cmd.has_rect0 = true;
            cmd.antialias = mode;
            (void)cl->AppendCommand(cmd);
            return;
        }
        backing_->PushAxisAlignedClip(rectangle, mode);
    }

    void PROGPU_NATIVE_COM_CALL PopAxisAlignedClip() noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::pop_axis_aligned_clip;
            (void)cl->AppendCommand(cmd);
            return;
        }
        backing_->PopAxisAlignedClip();
    }

    void PROGPU_NATIVE_COM_CALL Clear(
        const color_f* clear_color) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::clear;
            if (clear_color != nullptr) {
                cmd.has_color = true;
                cmd.color = *clear_color;
            }
            (void)cl->AppendCommand(cmd);
            return;
        }
        backing_->Clear(clear_color);
    }

    void PROGPU_NATIVE_COM_CALL BeginDraw() noexcept override
    {
        if (active_command_list()) {
            const std::lock_guard lock(mutex_);
            cl_begun_ = true;
            cl_error_ = com::ok;
            return;
        }
        backing_->BeginDraw();
        apply_backing_transform();
    }

    com::result PROGPU_NATIVE_COM_CALL EndDraw(
        std::uint64_t* tag1,
        std::uint64_t* tag2) noexcept override
    {
        if (active_command_list()) {
            const std::lock_guard lock(mutex_);
            if (!cl_begun_) {
                return wrong_state;
            }
            cl_begun_ = false;
            if (tag1 != nullptr || tag2 != nullptr) {
                backing_->GetTags(tag1, tag2);
            }
            return cl_error_;
        }
        return backing_->EndDraw(tag1, tag2);
    }

    pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat() const noexcept override
    {
        if (auto bmp = target_bitmap()) {
            return bmp->GetPixelFormat();
        }
        return backing_->GetPixelFormat();
    }

    void PROGPU_NATIVE_COM_CALL SetDpi(
        float dpi_x,
        float dpi_y) noexcept override
    {
        backing_->SetDpi(dpi_x, dpi_y);
        apply_backing_transform();
    }

    void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept override
    {
        backing_->GetDpi(dpi_x, dpi_y);
    }

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        if (auto bmp = target_bitmap()) {
            return bmp->GetSize();
        }
        return backing_->GetSize();
    }

    size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept override
    {
        if (auto bmp = target_bitmap()) {
            return bmp->GetPixelSize();
        }
        return backing_->GetPixelSize();
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetMaximumBitmapSize()
        const noexcept override
    {
        return backing_->GetMaximumBitmapSize();
    }

    std::int32_t PROGPU_NATIVE_COM_CALL IsSupported(
        const render_target_properties* properties) const noexcept override
    {
        return backing_->IsSupported(properties);
    }

    /* --- ID2D1DeviceContext methods --- */

    com::result PROGPU_NATIVE_COM_CALL CreateBitmap1(
        size_u size,
        const void* source_data,
        std::uint32_t pitch,
        const bitmap_properties1* properties,
        bitmap1** value) noexcept override
    {
        float dpi_x = 96.0F;
        float dpi_y = 96.0F;
        backing_->GetDpi(&dpi_x, &dpi_y);
        return detail::create_bitmap1(
            owner_.get(), dpi_x, dpi_y, size, source_data, pitch, properties,
            value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateBitmapFromWicBitmap1(
        com::unknown* wic_source,
        const bitmap_properties1* properties,
        bitmap1** value) noexcept override
    {
        float dpi_x = 96.0F;
        float dpi_y = 96.0F;
        backing_->GetDpi(&dpi_x, &dpi_y);
        return detail::create_bitmap_from_wic_bitmap1(
            owner_.get(), dpi_x, dpi_y, wic_source, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateColorContext(
        color_space space,
        const std::uint8_t* profile,
        std::uint32_t profile_size,
        color_context** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (static_cast<std::uint32_t>(space) >
                static_cast<std::uint32_t>(color_space::scrgb) ||
            (profile == nullptr && profile_size > 0U)) {
            return com::invalid_argument;
        }
        try {
            std::vector<std::byte> bytes(profile_size);
            if (profile_size > 0U) {
                std::memcpy(bytes.data(), profile, profile_size);
            }
            auto* created = new (std::nothrow) portable_color_context(
                owner_.get(), space, std::move(bytes));
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CreateColorContextFromFilename(
        const wchar_t*,
        color_context** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        return not_implemented;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateColorContextFromWicColorContext(
        com::unknown*,
        color_context** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        return not_implemented;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateBitmapFromDxgiSurface(
        com::unknown*,
        const bitmap_properties1*,
        bitmap1** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        return not_implemented;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateEffect(
        com::guid_ref effect_id,
        effect** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (!is_builtin_effect_clsid(effect_id)) {
            return com::invalid_argument;
        }
        try {
            std::vector<effect_property_entry> entries;
            std::uint32_t input_count = 1U;
            bool variable_inputs = false;
            populate_builtin_effect_properties(
                effect_id, entries, input_count, variable_inputs);
            auto* created = new (std::nothrow) portable_effect(
                owner_.get(),
                effect_id,
                std::move(entries),
                input_count,
                variable_inputs);
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CreateGradientStopCollection1(
        const gradient_stop* straight_alpha_gradient_stops,
        std::uint32_t straight_alpha_gradient_stops_count,
        color_space pre_interpolation_space,
        color_space post_interpolation_space,
        buffer_precision precision,
        extend_mode extend_mode_value,
        color_interpolation_mode interpolation_mode_value,
        gradient_stop_collection1** value) noexcept override
    {
        return detail::create_gradient_stop_collection1(
            owner_.get(),
            straight_alpha_gradient_stops,
            straight_alpha_gradient_stops_count,
            pre_interpolation_space,
            post_interpolation_space,
            precision,
            extend_mode_value,
            interpolation_mode_value,
            value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateImageBrush(
        image* image_value,
        const image_brush_properties* image_brush_properties_value,
        const brush_properties* brush_properties_value,
        image_brush** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (image_brush_properties_value == nullptr) {
            return com::invalid_argument;
        }
        if (!valid_rect(image_brush_properties_value->source_rectangle) ||
            !valid_extend_mode(image_brush_properties_value->extend_mode_x) ||
            !valid_extend_mode(image_brush_properties_value->extend_mode_y) ||
            !valid_interpolation_mode(
                image_brush_properties_value->interpolation)) {
            return com::invalid_argument;
        }
        const brush_properties bp = brush_properties_value == nullptr
            ? brush_properties{1.0F, identity_matrix}
            : *brush_properties_value;
        if (!valid_opacity(bp.opacity) || !core::valid_transform(&bp.transform)) {
            return com::invalid_argument;
        }
        if (image_value != nullptr && !same_factory(*image_value, owner_.get())) {
            return wrong_factory;
        }
        auto* created = new (std::nothrow) portable_image_brush(
            owner_.get(), image_value, *image_brush_properties_value, bp);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateBitmapBrush1(
        bitmap* bitmap_value,
        const bitmap_brush_properties1* bitmap_brush_properties_value,
        const brush_properties* brush_properties_value,
        bitmap_brush1** value) noexcept override
    {
        return detail::create_bitmap_brush1(
            owner_.get(),
            bitmap_value,
            bitmap_brush_properties_value,
            brush_properties_value,
            value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateCommandList(
        command_list** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = new (std::nothrow) portable_command_list(owner_.get());
        return *value == nullptr ? com::out_of_memory : com::ok;
    }

    std::int32_t PROGPU_NATIVE_COM_CALL IsDxgiFormatSupported(
        std::uint32_t format) const noexcept override
    {
        return (format == dxgi_format_b8g8r8a8_unorm ||
                format == dxgi_format_b8g8r8a8_unorm_srgb ||
                format == dxgi_format_r8g8b8a8_unorm ||
                format == dxgi_format_r8g8b8a8_unorm_srgb ||
                format == dxgi_format_a8_unorm ||
                format == dxgi_format_r16g16b16a16_float ||
                format == dxgi_format_r16g16b16a16_unorm ||
                format == dxgi_format_r32g32b32a32_float)
            ? 1
            : 0;
    }

    std::int32_t PROGPU_NATIVE_COM_CALL IsBufferPrecisionSupported(
        buffer_precision precision) const noexcept override
    {
        return (precision == buffer_precision::precision_8bpc_unorm ||
                precision == buffer_precision::precision_8bpc_unorm_srgb ||
                precision == buffer_precision::precision_16bpc_unorm ||
                precision == buffer_precision::precision_16bpc_float ||
                precision == buffer_precision::precision_32bpc_float)
            ? 1
            : 0;
    }

    com::result PROGPU_NATIVE_COM_CALL GetImageLocalBounds(
        image* image_value,
        rectangle_f* local_bounds) const noexcept override
    {
        if (local_bounds == nullptr) {
            return com::pointer_error;
        }
        *local_bounds = {};
        if (image_value == nullptr) {
            return com::invalid_argument;
        }
        return compute_image_local_bounds(image_value, *local_bounds, 0U);
    }

    com::result PROGPU_NATIVE_COM_CALL GetImageWorldBounds(
        image* image_value,
        rectangle_f* world_bounds) const noexcept override
    {
        if (world_bounds == nullptr) {
            return com::pointer_error;
        }
        *world_bounds = {};
        rectangle_f local{};
        const com::result status = GetImageLocalBounds(image_value, &local);
        if (com::failed(status)) {
            return status;
        }
        matrix_3x2_f t{};
        GetTransform(&t);
        *world_bounds = transform_bounds(t, local);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetGlyphRunWorldBounds(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        measuring_mode,
        rectangle_f* bounds) const noexcept override
    {
        if (bounds == nullptr) {
            return com::pointer_error;
        }
        *bounds = {};
        if (glyphs == nullptr || !std::isfinite(baseline_origin.x) ||
            !std::isfinite(baseline_origin.y) ||
            !std::isfinite(glyphs->font_em_size) ||
            glyphs->font_em_size <= 0.0F) {
            return com::invalid_argument;
        }
        float total_advance = 0.0F;
        if (glyphs->glyph_advances != nullptr) {
            for (std::uint32_t i = 0U; i < glyphs->glyph_count; ++i) {
                total_advance += glyphs->glyph_advances[i];
            }
        } else {
            total_advance = static_cast<float>(glyphs->glyph_count) *
                glyphs->font_em_size * 0.6F;
        }
        const rectangle_f local{
            baseline_origin.x,
            baseline_origin.y - glyphs->font_em_size,
            baseline_origin.x + total_advance,
            baseline_origin.y + glyphs->font_em_size * 0.25F};
        matrix_3x2_f t{};
        GetTransform(&t);
        *bounds = transform_bounds(t, local);
        return com::ok;
    }

    void PROGPU_NATIVE_COM_CALL GetDevice(device** value) const noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = device_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    void PROGPU_NATIVE_COM_CALL SetTarget(image* target_image) noexcept override
    {
        const std::lock_guard lock(mutex_);
        target_image_ = com::pointer<image>(target_image);
        target_command_list_.reset();
        target_bitmap_.reset();
        if (target_image != nullptr) {
            portable_command_list_native* raw_cl = nullptr;
            if (com::succeeded(target_image->QueryInterface(
                    portable_command_list_native_id,
                    reinterpret_cast<void**>(&raw_cl))) &&
                raw_cl != nullptr) {
                target_command_list_.attach(raw_cl);
            } else {
                bitmap* raw_bmp = nullptr;
                if (com::succeeded(target_image->QueryInterface(
                        bitmap_interface_id,
                        reinterpret_cast<void**>(&raw_bmp))) &&
                    raw_bmp != nullptr) {
                    target_bitmap_.attach(raw_bmp);
                }
            }
        }
    }

    void PROGPU_NATIVE_COM_CALL GetTarget(
        image** target_image) const noexcept override
    {
        if (target_image == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        *target_image = target_image_.get();
        if (*target_image != nullptr) {
            (*target_image)->AddRef();
        }
    }

    void PROGPU_NATIVE_COM_CALL SetRenderingControls(
        const rendering_controls* controls) noexcept override
    {
        if (controls != nullptr) {
            const std::lock_guard lock(mutex_);
            rendering_controls_ = *controls;
        }
    }

    void PROGPU_NATIVE_COM_CALL GetRenderingControls(
        rendering_controls* controls) const noexcept override
    {
        if (controls != nullptr) {
            const std::lock_guard lock(mutex_);
            *controls = rendering_controls_;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetPrimitiveBlend(
        primitive_blend blend) noexcept override
    {
        if (static_cast<std::uint32_t>(blend) <=
            static_cast<std::uint32_t>(primitive_blend::maximum)) {
            {
                const std::lock_guard lock(mutex_);
                primitive_blend_ = blend;
            }
            if (auto cl = active_command_list()) {
                recorded_command cmd;
                cmd.kind = recorded_command_kind::set_primitive_blend;
                cmd.blend = blend;
                (void)cl->AppendCommand(cmd);
            }
        }
    }

    primitive_blend PROGPU_NATIVE_COM_CALL GetPrimitiveBlend()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return primitive_blend_;
    }

    void PROGPU_NATIVE_COM_CALL SetUnitMode(unit_mode mode) noexcept override
    {
        if (mode == unit_mode::dips || mode == unit_mode::pixels) {
            {
                const std::lock_guard lock(mutex_);
                unit_mode_ = mode;
            }
            if (auto cl = active_command_list()) {
                recorded_command cmd;
                cmd.kind = recorded_command_kind::set_unit_mode;
                cmd.units = mode;
                (void)cl->AppendCommand(cmd);
            } else {
                apply_backing_transform();
            }
        }
    }

    unit_mode PROGPU_NATIVE_COM_CALL GetUnitMode() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return unit_mode_;
    }

    void PROGPU_NATIVE_COM_CALL DrawGlyphRun1(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        const glyph_run_description*,
        brush* foreground_brush,
        measuring_mode measuring) noexcept override
    {
        if (auto cl = active_command_list()) {
            if (glyphs == nullptr) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            try {
                recorded_command cmd;
                cmd.kind = recorded_command_kind::draw_glyph_run;
                cmd.p0 = baseline_origin;
                cmd.float0 = glyphs->font_em_size;
                cmd.font_face_ref =
                    com::pointer<font_face>(glyphs->font_face_value);
                cmd.brush0 = com::pointer<brush>(foreground_brush);
                cmd.measuring = measuring;
                cmd.is_sideways = glyphs->is_sideways;
                cmd.bidi_level = glyphs->bidi_level;
                if (glyphs->glyph_count > 0U && glyphs->glyph_indices != nullptr) {
                    cmd.glyph_indices.assign(
                        glyphs->glyph_indices,
                        glyphs->glyph_indices + glyphs->glyph_count);
                }
                if (glyphs->glyph_count > 0U && glyphs->glyph_advances != nullptr) {
                    cmd.glyph_advances.assign(
                        glyphs->glyph_advances,
                        glyphs->glyph_advances + glyphs->glyph_count);
                }
                if (glyphs->glyph_count > 0U && glyphs->glyph_offsets != nullptr) {
                    cmd.glyph_offsets.assign(
                        glyphs->glyph_offsets,
                        glyphs->glyph_offsets + glyphs->glyph_count);
                }
                if (com::failed(cl->AppendCommand(cmd))) {
                    latch_cl_error(wrong_state);
                }
            } catch (const std::bad_alloc&) {
                latch_cl_error(com::out_of_memory);
            }
            return;
        }
        backing_->DrawGlyphRun(
            baseline_origin, glyphs, foreground_brush, measuring);
    }

    void PROGPU_NATIVE_COM_CALL DrawImage(
        image* image_value,
        const point_2f* target_offset,
        const rectangle_f* image_rectangle,
        interpolation_mode interpolation,
        composite_mode composite) noexcept override
    {
        if (image_value == nullptr || !valid_interpolation_mode(interpolation) ||
            !valid_composite_mode(composite)) {
            latch_cl_error(com::invalid_argument);
            return;
        }
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::draw_image;
            cmd.img = com::pointer<image>(image_value);
            if (target_offset != nullptr) {
                cmd.has_point0 = true;
                cmd.p0 = *target_offset;
            }
            if (image_rectangle != nullptr) {
                cmd.has_rect0 = true;
                cmd.rect0 = *image_rectangle;
            }
            cmd.interp = interpolation;
            cmd.composite = composite;
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            } else {
                rectangle_f b{};
                if (com::succeeded(GetImageLocalBounds(image_value, &b))) {
                    if (image_rectangle != nullptr) {
                        b = *image_rectangle;
                    }
                    if (target_offset != nullptr) {
                        const float dx = target_offset->x - b.left;
                        const float dy = target_offset->y - b.top;
                        b = {b.left + dx, b.top + dy, b.right + dx, b.bottom + dy};
                    }
                    cl->ExpandRecordedBounds(
                        transform_bounds(current_transform_, b));
                }
            }
            return;
        }
        draw_image_direct(
            image_value, target_offset, image_rectangle, interpolation,
            composite, 0U);
    }

    void PROGPU_NATIVE_COM_CALL DrawGdiMetafile(
        com::unknown*,
        const point_2f*) noexcept override
    {
    }

    void PROGPU_NATIVE_COM_CALL DrawBitmap1(
        bitmap* bitmap_value,
        const rectangle_f* destination_rectangle,
        float opacity,
        interpolation_mode interpolation,
        const rectangle_f* source_rectangle,
        const matrix_4x4_f* perspective_transform) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::draw_bitmap;
            cmd.bmp = com::pointer<bitmap>(bitmap_value);
            if (destination_rectangle != nullptr) {
                cmd.has_rect0 = true;
                cmd.rect0 = *destination_rectangle;
            }
            cmd.float0 = opacity;
            cmd.interp = interpolation;
            if (source_rectangle != nullptr) {
                cmd.has_rect1 = true;
                cmd.rect1 = *source_rectangle;
            }
            if (perspective_transform != nullptr) {
                cmd.has_perspective = true;
                cmd.perspective = *perspective_transform;
            }
            if (com::failed(cl->AppendCommand(cmd))) {
                latch_cl_error(wrong_state);
            } else if (bitmap_value != nullptr) {
                rectangle_f b{};
                if (destination_rectangle != nullptr) {
                    b = *destination_rectangle;
                } else {
                    const size_f sz = bitmap_value->GetSize();
                    b = {0.0F, 0.0F, sz.width, sz.height};
                }
                cl->ExpandRecordedBounds(transform_bounds(current_transform_, b));
            }
            return;
        }
        const bitmap_interpolation_mode legacy_interp =
            interpolation == interpolation_mode::nearest_neighbor
                ? bitmap_interpolation_mode::nearest_neighbor
                : bitmap_interpolation_mode::linear;
        if (perspective_transform != nullptr) {
            matrix_3x2_f saved{};
            GetTransform(&saved);
            const matrix_3x2_f affine_2d{
                perspective_transform->m[0][0],
                perspective_transform->m[0][1],
                perspective_transform->m[1][0],
                perspective_transform->m[1][1],
                perspective_transform->m[3][0],
                perspective_transform->m[3][1]};
            const matrix_3x2_f composed = multiply_matrix(affine_2d, saved);
            SetTransform(&composed);
            backing_->DrawBitmap(
                bitmap_value, destination_rectangle, opacity, legacy_interp,
                source_rectangle);
            SetTransform(&saved);
            return;
        }
        backing_->DrawBitmap(
            bitmap_value, destination_rectangle, opacity, legacy_interp,
            source_rectangle);
    }

    void PROGPU_NATIVE_COM_CALL PushLayer1(
        const layer_parameters1* parameters,
        layer* layer_value) noexcept override
    {
        if (auto cl = active_command_list()) {
            if (parameters == nullptr) {
                latch_cl_error(com::invalid_argument);
                return;
            }
            recorded_command cmd;
            cmd.kind = recorded_command_kind::push_layer;
            cmd.layer_params = *parameters;
            cmd.geom = com::pointer<geometry>(parameters->geometric_mask);
            cmd.brush0 = com::pointer<brush>(parameters->opacity_brush);
            cmd.layer_ref = com::pointer<layer>(layer_value);
            (void)cl->AppendCommand(cmd);
            return;
        }
        if (backing_layer_options_) {
            backing_layer_options_->PushLayer1(parameters, layer_value);
            return;
        }
        if (parameters == nullptr) {
            return;
        }
        const layer_parameters legacy{
            parameters->content_bounds,
            parameters->geometric_mask,
            parameters->mask_antialias_mode,
            parameters->mask_transform,
            parameters->opacity,
            parameters->opacity_brush,
            layer_options::none};
        backing_->PushLayer(&legacy, layer_value);
    }

    com::result PROGPU_NATIVE_COM_CALL InvalidateEffectInputRectangle(
        effect* effect_value,
        std::uint32_t,
        const rectangle_f* input_rectangle) noexcept override
    {
        if (effect_value == nullptr || input_rectangle == nullptr) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        try {
            invalid_effect_rects_.push_back(*input_rectangle);
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL GetEffectInvalidRectangleCount(
        effect* effect_value,
        std::uint32_t* rectangle_count) noexcept override
    {
        if (rectangle_count == nullptr) {
            return com::pointer_error;
        }
        *rectangle_count = 0U;
        if (effect_value == nullptr) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        *rectangle_count =
            static_cast<std::uint32_t>(invalid_effect_rects_.size());
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetEffectInvalidRectangles(
        effect* effect_value,
        rectangle_f* rectangles,
        std::uint32_t rectangles_count) noexcept override
    {
        if (rectangles == nullptr && rectangles_count > 0U) {
            return com::pointer_error;
        }
        if (effect_value == nullptr) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        const std::size_t count = std::min<std::size_t>(
            rectangles_count, invalid_effect_rects_.size());
        if (count > 0U) {
            std::copy_n(invalid_effect_rects_.begin(), count, rectangles);
        }
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetEffectRequiredInputRectangles(
        effect* render_effect,
        const rectangle_f* render_image_rectangle,
        const effect_input_description* input_descriptions,
        rectangle_f* required_input_rects,
        std::uint32_t input_count) noexcept override
    {
        if (render_effect == nullptr || render_image_rectangle == nullptr ||
            (input_count > 0U &&
             (input_descriptions == nullptr ||
              required_input_rects == nullptr))) {
            return com::invalid_argument;
        }
        for (std::uint32_t i = 0U; i < input_count; ++i) {
            required_input_rects[i] = *render_image_rectangle;
        }
        return com::ok;
    }

    void PROGPU_NATIVE_COM_CALL FillOpacityMask1(
        bitmap* opacity_mask,
        brush* brush_value,
        const rectangle_f* destination_rectangle,
        const rectangle_f* source_rectangle) noexcept override
    {
        if (auto cl = active_command_list()) {
            recorded_command cmd;
            cmd.kind = recorded_command_kind::fill_opacity_mask;
            cmd.bmp = com::pointer<bitmap>(opacity_mask);
            cmd.brush0 = com::pointer<brush>(brush_value);
            if (destination_rectangle != nullptr) {
                cmd.has_rect0 = true;
                cmd.rect0 = *destination_rectangle;
            }
            if (source_rectangle != nullptr) {
                cmd.has_rect1 = true;
                cmd.rect1 = *source_rectangle;
            }
            (void)cl->AppendCommand(cmd);
            return;
        }
        backing_->FillOpacityMask(
            opacity_mask,
            brush_value,
            opacity_mask_content::graphics,
            destination_rectangle,
            source_rectangle);
    }

    /* --- scene_render_target_native forwarding --- */

    std::uint64_t PROGPU_NATIVE_COM_CALL GetRequiredSceneSize()
        const noexcept override
    {
        return backing_scene_->GetRequiredSceneSize();
    }

    com::result PROGPU_NATIVE_COM_CALL BuildScene(
        void* destination,
        std::uint64_t destination_size,
        std::uint64_t* bytes_written) const noexcept override
    {
        return backing_scene_->BuildScene(
            destination, destination_size, bytes_written);
    }

    void PROGPU_NATIVE_COM_CALL GetSummary(
        scene_render_target_summary* summary) const noexcept override
    {
        backing_scene_->GetSummary(summary);
    }

private:
    [[nodiscard]] com::pointer<portable_command_list_native>
    active_command_list() const noexcept
    {
        const std::lock_guard lock(mutex_);
        return target_command_list_;
    }

    [[nodiscard]] com::pointer<bitmap> target_bitmap() const noexcept
    {
        const std::lock_guard lock(mutex_);
        return target_bitmap_;
    }

    void latch_cl_error(com::result error) noexcept
    {
        const std::lock_guard lock(mutex_);
        if (com::succeeded(cl_error_)) {
            cl_error_ = error;
        }
    }

    void apply_backing_transform() noexcept
    {
        matrix_3x2_f t{};
        unit_mode u = unit_mode::dips;
        {
            const std::lock_guard lock(mutex_);
            t = current_transform_;
            u = unit_mode_;
        }
        if (u == unit_mode::pixels) {
            float dpi_x = 96.0F;
            float dpi_y = 96.0F;
            backing_->GetDpi(&dpi_x, &dpi_y);
            const matrix_3x2_f px_to_dip{
                96.0F / dpi_x, 0.0F, 0.0F, 96.0F / dpi_y, 0.0F, 0.0F};
            t = multiply_matrix(t, px_to_dip);
        }
        backing_->SetTransform(&t);
    }

    [[nodiscard]] bool try_fill_rect_with_image_brush(
        const rectangle_f& rect,
        brush* brush_value) noexcept
    {
        portable_image_brush_native* raw_ib = nullptr;
        if (com::failed(brush_value->QueryInterface(
                portable_image_brush_native_id,
                reinterpret_cast<void**>(&raw_ib))) ||
            raw_ib == nullptr) {
            return false;
        }
        com::pointer<portable_image_brush_native> ib;
        ib.attach(raw_ib);
        com::pointer<image> img;
        rectangle_f src_rect{};
        extend_mode ex = extend_mode::clamp;
        extend_mode ey = extend_mode::clamp;
        interpolation_mode interp = interpolation_mode::linear;
        float opacity = 1.0F;
        matrix_3x2_f brush_transform = identity_matrix;
        ib->GetSnapshot(
            img.put(), &src_rect, &ex, &ey, &interp, &opacity, &brush_transform);
        if (!img) {
            return true;
        }
        // Fast path: if the image is a bitmap, use native bitmap_brush!
        bitmap* raw_bmp = nullptr;
        if (com::succeeded(img->QueryInterface(
                bitmap_interface_id, reinterpret_cast<void**>(&raw_bmp))) &&
            raw_bmp != nullptr) {
            com::pointer<bitmap> bmp;
            bmp.attach(raw_bmp);
            const bitmap_brush_properties bp{
                ex,
                ey,
                interp == interpolation_mode::nearest_neighbor
                    ? bitmap_interpolation_mode::nearest_neighbor
                    : bitmap_interpolation_mode::linear};
            const brush_properties bprops{opacity, brush_transform};
            com::pointer<bitmap_brush> bb;
            if (com::succeeded(backing_->CreateBitmapBrush(
                    bmp.get(), &bp, &bprops, bb.put())) &&
                bb) {
                backing_->FillRectangle(&rect, bb.get());
                return true;
            }
        }
        // General path: clip to rect, apply brush transform + opacity layer, DrawImage!
        backing_->PushAxisAlignedClip(&rect, backing_->GetAntialiasMode());
        const bool need_opacity_layer = opacity < 1.0F;
        if (need_opacity_layer) {
            const layer_parameters lp{
                rect, nullptr, antialias_mode::per_primitive, identity_matrix,
                opacity, nullptr, layer_options::none};
            backing_->PushLayer(&lp, nullptr);
        }
        matrix_3x2_f saved{};
        GetTransform(&saved);
        const matrix_3x2_f composed = multiply_matrix(brush_transform, saved);
        SetTransform(&composed);
        const point_2f origin{rect.left, rect.top};
        const bool has_src = src_rect.right > src_rect.left &&
            src_rect.bottom > src_rect.top;
        draw_image_direct(
            img.get(), &origin, has_src ? &src_rect : nullptr, interp,
            composite_mode::source_over, 0U);
        SetTransform(&saved);
        if (need_opacity_layer) {
            backing_->PopLayer();
        }
        backing_->PopAxisAlignedClip();
        return true;
    }

    [[nodiscard]] bool try_fill_geometry_with_image_brush(
        geometry* geom,
        brush* brush_value) noexcept
    {
        portable_image_brush_native* raw_ib = nullptr;
        if (com::failed(brush_value->QueryInterface(
                portable_image_brush_native_id,
                reinterpret_cast<void**>(&raw_ib))) ||
            raw_ib == nullptr) {
            return false;
        }
        com::pointer<portable_image_brush_native> ib;
        ib.attach(raw_ib);
        com::pointer<image> img;
        rectangle_f src_rect{};
        extend_mode ex = extend_mode::clamp;
        extend_mode ey = extend_mode::clamp;
        interpolation_mode interp = interpolation_mode::linear;
        float opacity = 1.0F;
        matrix_3x2_f brush_transform = identity_matrix;
        ib->GetSnapshot(
            img.put(), &src_rect, &ex, &ey, &interp, &opacity, &brush_transform);
        if (!img) {
            return true;
        }
        rectangle_f bounds{};
        if (com::failed(geom->GetBounds(nullptr, &bounds))) {
            return false;
        }
        const layer_parameters lp{
            bounds, geom, backing_->GetAntialiasMode(), identity_matrix,
            opacity, nullptr, layer_options::none};
        backing_->PushLayer(&lp, nullptr);
        matrix_3x2_f saved{};
        GetTransform(&saved);
        const matrix_3x2_f composed = multiply_matrix(brush_transform, saved);
        SetTransform(&composed);
        const point_2f origin{bounds.left, bounds.top};
        const bool has_src = src_rect.right > src_rect.left &&
            src_rect.bottom > src_rect.top;
        draw_image_direct(
            img.get(), &origin, has_src ? &src_rect : nullptr, interp,
            composite_mode::source_over, 0U);
        SetTransform(&saved);
        backing_->PopLayer();
        return true;
    }

    [[nodiscard]] com::result compute_image_local_bounds(
        image* image_value,
        rectangle_f& out,
        std::uint32_t depth) const noexcept
    {
        if (depth > 32U || image_value == nullptr) {
            return com::invalid_argument;
        }
        bitmap* raw_bmp = nullptr;
        if (com::succeeded(image_value->QueryInterface(
                bitmap_interface_id, reinterpret_cast<void**>(&raw_bmp))) &&
            raw_bmp != nullptr) {
            com::pointer<bitmap> bmp;
            bmp.attach(raw_bmp);
            const size_f sz = bmp->GetSize();
            out = {0.0F, 0.0F, sz.width, sz.height};
            return com::ok;
        }
        portable_command_list_native* raw_cl = nullptr;
        if (com::succeeded(image_value->QueryInterface(
                portable_command_list_native_id,
                reinterpret_cast<void**>(&raw_cl))) &&
            raw_cl != nullptr) {
            com::pointer<portable_command_list_native> cl;
            cl.attach(raw_cl);
            out = cl->GetRecordedBounds();
            return com::ok;
        }
        portable_effect_output_native* raw_eo = nullptr;
        if (com::succeeded(image_value->QueryInterface(
                portable_effect_output_native_id,
                reinterpret_cast<void**>(&raw_eo))) &&
            raw_eo != nullptr) {
            com::pointer<portable_effect_output_native> eo;
            eo.attach(raw_eo);
            const com::guid cid = eo->GetEffectId();
            com::pointer<effect> eff;
            eo->GetOwnerEffect(eff.put());
            if (!eff) {
                return com::ok;
            }
            if (com::guid_equal(cid, clsid_d2d1_flood)) {
                const size_f sz = GetSize();
                out = {0.0F, 0.0F, sz.width, sz.height};
                return com::ok;
            }
            if (com::guid_equal(cid, clsid_d2d1_crop)) {
                vector_4f r{};
                if (com::succeeded(eff->GetValue(
                        0U, property_type::vector4,
                        reinterpret_cast<std::uint8_t*>(&r), sizeof(r))) &&
                    std::isfinite(r.x) && std::isfinite(r.y) &&
                    std::isfinite(r.z) && std::isfinite(r.w)) {
                    out = {r.x, r.y, r.z, r.w};
                    return com::ok;
                }
            }
            rectangle_f combined{};
            bool has_any = false;
            const std::uint32_t count = eff->GetInputCount();
            for (std::uint32_t i = 0U; i < count; ++i) {
                com::pointer<image> in;
                eff->GetInput(i, in.put());
                if (!in) {
                    continue;
                }
                rectangle_f ib{};
                if (com::succeeded(
                        compute_image_local_bounds(in.get(), ib, depth + 1U))) {
                    combined = has_any ? union_bounds(combined, ib) : ib;
                    has_any = true;
                }
            }
            if (!has_any) {
                out = {};
                return com::ok;
            }
            if (com::guid_equal(cid, clsid_d2d1_gaussian_blur) ||
                com::guid_equal(cid, clsid_d2d1_directional_blur) ||
                com::guid_equal(cid, clsid_d2d1_shadow)) {
                float sigma = 3.0F;
                (void)eff->GetValue(
                    0U, property_type::float_value,
                    reinterpret_cast<std::uint8_t*>(&sigma), sizeof(sigma));
                const float expand = std::max(0.0F, sigma) * 3.0F;
                combined.left -= expand;
                combined.top -= expand;
                combined.right += expand;
                combined.bottom += expand;
            } else if (com::guid_equal(cid, clsid_d2d1_affine_transform_2d)) {
                matrix_3x2_f m = identity_matrix;
                (void)eff->GetValue(
                    2U, property_type::matrix_3x2,
                    reinterpret_cast<std::uint8_t*>(&m), sizeof(m));
                combined = transform_bounds(m, combined);
            } else if (com::guid_equal(cid, clsid_d2d1_scale)) {
                vector_2f sc{1.0F, 1.0F};
                vector_2f center{0.0F, 0.0F};
                (void)eff->GetValue(
                    0U, property_type::vector2,
                    reinterpret_cast<std::uint8_t*>(&sc), sizeof(sc));
                (void)eff->GetValue(
                    1U, property_type::vector2,
                    reinterpret_cast<std::uint8_t*>(&center), sizeof(center));
                const matrix_3x2_f m{
                    sc.x,
                    0.0F,
                    0.0F,
                    sc.y,
                    center.x * (1.0F - sc.x),
                    center.y * (1.0F - sc.y)};
                combined = transform_bounds(m, combined);
            }
            out = combined;
            return com::ok;
        }
        return not_implemented;
    }

    void draw_image_direct(
        image* image_value,
        const point_2f* target_offset,
        const rectangle_f* image_rectangle,
        interpolation_mode interpolation,
        composite_mode composite,
        std::uint32_t depth) noexcept
    {
        if (depth > 32U || image_value == nullptr) {
            return;
        }
        const float ox = target_offset != nullptr ? target_offset->x : 0.0F;
        const float oy = target_offset != nullptr ? target_offset->y : 0.0F;

        // 1. Bitmap / Bitmap1
        bitmap* raw_bmp = nullptr;
        if (com::succeeded(image_value->QueryInterface(
                bitmap_interface_id, reinterpret_cast<void**>(&raw_bmp))) &&
            raw_bmp != nullptr) {
            com::pointer<bitmap> bmp;
            bmp.attach(raw_bmp);
            const size_f sz = bmp->GetSize();
            const float w = image_rectangle != nullptr
                ? (image_rectangle->right - image_rectangle->left)
                : sz.width;
            const float h = image_rectangle != nullptr
                ? (image_rectangle->bottom - image_rectangle->top)
                : sz.height;
            const rectangle_f dest{ox, oy, ox + w, oy + h};
            const bitmap_interpolation_mode legacy_interp =
                interpolation == interpolation_mode::nearest_neighbor
                    ? bitmap_interpolation_mode::nearest_neighbor
                    : bitmap_interpolation_mode::linear;
            backing_->DrawBitmap(
                bmp.get(), &dest, 1.0F, legacy_interp, image_rectangle);
            return;
        }

        // 2. CommandList
        command_list* raw_cl = nullptr;
        if (com::succeeded(image_value->QueryInterface(
                command_list_interface_id,
                reinterpret_cast<void**>(&raw_cl))) &&
            raw_cl != nullptr) {
            com::pointer<command_list> cl;
            cl.attach(raw_cl);
            matrix_3x2_f saved{};
            GetTransform(&saved);
            const float src_x =
                image_rectangle != nullptr ? image_rectangle->left : 0.0F;
            const float src_y =
                image_rectangle != nullptr ? image_rectangle->top : 0.0F;
            const matrix_3x2_f translate{
                1.0F, 0.0F, 0.0F, 1.0F, ox - src_x, oy - src_y};
            const matrix_3x2_f replay_base = multiply_matrix(translate, saved);
            const bool clipped = image_rectangle != nullptr;
            if (clipped) {
                const rectangle_f dest_clip{
                    ox,
                    oy,
                    ox + (image_rectangle->right - image_rectangle->left),
                    oy + (image_rectangle->bottom - image_rectangle->top)};
                backing_->PushAxisAlignedClip(
                    &dest_clip, backing_->GetAntialiasMode());
            }
            auto* raw_sink = new (std::nothrow)
                device_context_replay_sink(this, replay_base);
            if (raw_sink != nullptr) {
                com::pointer<command_sink> sink;
                sink.attach(raw_sink);
                (void)cl->Stream(sink.get());
            }
            SetTransform(&saved);
            if (clipped) {
                backing_->PopAxisAlignedClip();
            }
            return;
        }

        // 3. Effect output image
        portable_effect_output_native* raw_eo = nullptr;
        if (com::succeeded(image_value->QueryInterface(
                portable_effect_output_native_id,
                reinterpret_cast<void**>(&raw_eo))) &&
            raw_eo != nullptr) {
            com::pointer<portable_effect_output_native> eo;
            eo.attach(raw_eo);
            com::pointer<effect> eff;
            eo->GetOwnerEffect(eff.put());
            if (!eff) {
                return;
            }
            const com::guid cid = eo->GetEffectId();
            draw_effect_direct(
                eff.get(), cid, target_offset, image_rectangle, interpolation,
                composite, depth + 1U);
        }
    }

    void draw_effect_direct(
        effect* eff,
        com::guid_ref cid,
        const point_2f* target_offset,
        const rectangle_f* image_rectangle,
        interpolation_mode interpolation,
        composite_mode composite,
        std::uint32_t depth) noexcept
    {
        const float ox = target_offset != nullptr ? target_offset->x : 0.0F;
        const float oy = target_offset != nullptr ? target_offset->y : 0.0F;

        if (com::guid_equal(cid, clsid_d2d1_flood)) {
            vector_4f c{0.0F, 0.0F, 0.0F, 1.0F};
            (void)eff->GetValue(
                0U, property_type::vector4,
                reinterpret_cast<std::uint8_t*>(&c), sizeof(c));
            const color_f cf{c.x, c.y, c.z, c.w};
            com::pointer<solid_color_brush> br;
            if (com::succeeded(
                    backing_->CreateSolidColorBrush(&cf, nullptr, br.put())) &&
                br) {
                const size_f sz = GetSize();
                const rectangle_f rect = image_rectangle != nullptr
                    ? rectangle_f{
                          ox,
                          oy,
                          ox + (image_rectangle->right - image_rectangle->left),
                          oy + (image_rectangle->bottom - image_rectangle->top)}
                    : rectangle_f{ox, oy, ox + sz.width, oy + sz.height};
                backing_->FillRectangle(&rect, br.get());
            }
            return;
        }

        if (com::guid_equal(cid, clsid_d2d1_crop)) {
            com::pointer<image> in0;
            eff->GetInput(0U, in0.put());
            if (!in0) {
                return;
            }
            vector_4f crop_vec{};
            if (com::succeeded(eff->GetValue(
                    0U, property_type::vector4,
                    reinterpret_cast<std::uint8_t*>(&crop_vec),
                    sizeof(crop_vec))) &&
                std::isfinite(crop_vec.x) && std::isfinite(crop_vec.y) &&
                std::isfinite(crop_vec.z) && std::isfinite(crop_vec.w)) {
                const rectangle_f crop_rect{
                    crop_vec.x, crop_vec.y, crop_vec.z, crop_vec.w};
                const rectangle_f* active_rect =
                    image_rectangle != nullptr ? image_rectangle : &crop_rect;
                draw_image_direct(
                    in0.get(), target_offset, active_rect, interpolation,
                    composite, depth);
                return;
            }
            draw_image_direct(
                in0.get(), target_offset, image_rectangle, interpolation,
                composite, depth);
            return;
        }

        if (com::guid_equal(cid, clsid_d2d1_opacity)) {
            com::pointer<image> in0;
            eff->GetInput(0U, in0.put());
            if (!in0) {
                return;
            }
            float opacity = 1.0F;
            (void)eff->GetValue(
                0U, property_type::float_value,
                reinterpret_cast<std::uint8_t*>(&opacity), sizeof(opacity));
            const size_f sz = GetSize();
            const layer_parameters lp{
                {0.0F, 0.0F, sz.width, sz.height},
                nullptr,
                antialias_mode::per_primitive,
                identity_matrix,
                std::clamp(opacity, 0.0F, 1.0F),
                nullptr,
                layer_options::none};
            backing_->PushLayer(&lp, nullptr);
            draw_image_direct(
                in0.get(), target_offset, image_rectangle, interpolation,
                composite, depth);
            backing_->PopLayer();
            return;
        }

        if (com::guid_equal(cid, clsid_d2d1_affine_transform_2d)) {
            com::pointer<image> in0;
            eff->GetInput(0U, in0.put());
            if (!in0) {
                return;
            }
            matrix_3x2_f m = identity_matrix;
            (void)eff->GetValue(
                2U, property_type::matrix_3x2,
                reinterpret_cast<std::uint8_t*>(&m), sizeof(m));
            matrix_3x2_f saved{};
            GetTransform(&saved);
            const matrix_3x2_f offset_m{1.0F, 0.0F, 0.0F, 1.0F, ox, oy};
            const matrix_3x2_f composed =
                multiply_matrix(multiply_matrix(m, offset_m), saved);
            SetTransform(&composed);
            draw_image_direct(
                in0.get(), nullptr, image_rectangle, interpolation, composite,
                depth);
            SetTransform(&saved);
            return;
        }

        if (com::guid_equal(cid, clsid_d2d1_scale)) {
            com::pointer<image> in0;
            eff->GetInput(0U, in0.put());
            if (!in0) {
                return;
            }
            vector_2f sc{1.0F, 1.0F};
            vector_2f center{0.0F, 0.0F};
            (void)eff->GetValue(
                0U, property_type::vector2,
                reinterpret_cast<std::uint8_t*>(&sc), sizeof(sc));
            (void)eff->GetValue(
                1U, property_type::vector2,
                reinterpret_cast<std::uint8_t*>(&center), sizeof(center));
            const matrix_3x2_f m{
                sc.x,
                0.0F,
                0.0F,
                sc.y,
                center.x * (1.0F - sc.x) + ox,
                center.y * (1.0F - sc.y) + oy};
            matrix_3x2_f saved{};
            GetTransform(&saved);
            const matrix_3x2_f composed = multiply_matrix(m, saved);
            SetTransform(&composed);
            draw_image_direct(
                in0.get(), nullptr, image_rectangle, interpolation, composite,
                depth);
            SetTransform(&saved);
            return;
        }

        if (com::guid_equal(cid, clsid_d2d1_shadow)) {
            com::pointer<image> in0;
            eff->GetInput(0U, in0.put());
            vector_4f c{0.0F, 0.0F, 0.0F, 1.0F};
            (void)eff->GetValue(
                1U, property_type::vector4,
                reinterpret_cast<std::uint8_t*>(&c), sizeof(c));
            rectangle_f b{};
            if (in0 && com::succeeded(compute_image_local_bounds(in0.get(), b, depth))) {
                const color_f cf{c.x, c.y, c.z, c.w};
                com::pointer<solid_color_brush> br;
                if (com::succeeded(backing_->CreateSolidColorBrush(
                        &cf, nullptr, br.put())) &&
                    br) {
                    const rectangle_f dst{
                        b.left + ox, b.top + oy, b.right + ox, b.bottom + oy};
                    backing_->FillRectangle(&dst, br.get());
                }
            }
            return;
        }

        if (com::guid_equal(cid, clsid_d2d1_composite) ||
            com::guid_equal(cid, clsid_d2d1_blend)) {
            const std::uint32_t count = eff->GetInputCount();
            for (std::uint32_t i = 0U; i < count; ++i) {
                com::pointer<image> in;
                eff->GetInput(i, in.put());
                if (in) {
                    draw_image_direct(
                        in.get(), target_offset, image_rectangle, interpolation,
                        composite, depth);
                }
            }
            return;
        }

        // Remaining single-input effects (GaussianBlur, ColorMatrix, Tint,
        // Saturation, HueRotation, Grayscale, Invert, Sepia, Brightness,
        // Contrast, Exposure, ConvolveMatrix, Vignette, Border, Tile, etc.):
        // lower input 0 cleanly onto the scene target so DAG chains evaluate.
        if (eff->GetInputCount() > 0U) {
            com::pointer<image> in0;
            eff->GetInput(0U, in0.put());
            if (in0) {
                draw_image_direct(
                    in0.get(), target_offset, image_rectangle, interpolation,
                    composite, depth);
            }
        }
    }

    friend class com::atomic_reference_count<portable_device_context>;
    ~portable_device_context() = default;

    com::atomic_reference_count<portable_device_context> reference_count_;
    com::pointer<factory> owner_;
    com::pointer<device> device_;
    com::pointer<render_target> backing_;
    com::pointer<scene_render_target_native> backing_scene_;
    com::pointer<scene_layer_options_native> backing_layer_options_;
    mutable std::mutex mutex_;
    com::pointer<image> target_image_;
    com::pointer<portable_command_list_native> target_command_list_;
    com::pointer<bitmap> target_bitmap_;
    matrix_3x2_f current_transform_ = identity_matrix;
    primitive_blend primitive_blend_ = primitive_blend::source_over;
    unit_mode unit_mode_ = unit_mode::dips;
    rendering_controls rendering_controls_{
        buffer_precision::precision_8bpc_unorm, {1024U, 1024U}};
    std::vector<rectangle_f> invalid_effect_rects_;
    bool cl_begun_ = false;
    com::result cl_error_ = com::ok;
};

class portable_device final : public device {
public:
    explicit portable_device(factory* owner) noexcept
        : owner_(owner)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, device_interface_id)) {
            *value = static_cast<device*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CreateDeviceContext(
        device_context_options options,
        device_context** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (options != device_context_options::none &&
            options !=
                device_context_options::enable_multithreaded_optimizations) {
            return com::invalid_argument;
        }
        const scene_render_target_properties default_props{
            1U, 1U, 96.0F, 96.0F, 1U, 1U};
        return create_device_context_for_scene(
            this, &default_props, nullptr, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreatePrintControl(
        com::unknown*,
        com::unknown*,
        const void*,
        com::unknown** print_control) noexcept override
    {
        if (print_control == nullptr) {
            return com::pointer_error;
        }
        *print_control = nullptr;
        return not_implemented;
    }

    void PROGPU_NATIVE_COM_CALL SetMaximumTextureMemory(
        std::uint64_t maximum_in_bytes) noexcept override
    {
        const std::lock_guard lock(mutex_);
        max_texture_memory_ = maximum_in_bytes;
    }

    std::uint64_t PROGPU_NATIVE_COM_CALL GetMaximumTextureMemory()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return max_texture_memory_;
    }

    void PROGPU_NATIVE_COM_CALL ClearResources(
        std::uint32_t) noexcept override
    {
    }

private:
    friend class com::atomic_reference_count<portable_device>;
    ~portable_device() = default;

    com::atomic_reference_count<portable_device> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    std::uint64_t max_texture_memory_ = 256ULL * 1024ULL * 1024ULL;
};

} // namespace

com::result create_device(factory* owner, device** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (owner == nullptr) {
        return com::invalid_argument;
    }
    auto* created = new (std::nothrow) portable_device(owner);
    if (created == nullptr) {
        return com::out_of_memory;
    }
    *value = created;
    return com::ok;
}

com::result create_device_context_for_scene(
    device* owner,
    const scene_render_target_properties* properties,
    const pixel_format* format,
    device_context** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (owner == nullptr || properties == nullptr) {
        return com::invalid_argument;
    }
    factory* raw_factory = nullptr;
    owner->GetFactory(&raw_factory);
    com::pointer<factory> owner_factory;
    owner_factory.attach(raw_factory);
    if (!owner_factory) {
        return com::invalid_argument;
    }
    com::pointer<render_target> backing;
    const com::result rt_status = format != nullptr
        ? create_formatted_scene_render_target(
              owner_factory.get(), properties, format, backing.put())
        : create_scene_render_target(
              owner_factory.get(), properties, backing.put());
    if (com::failed(rt_status) || !backing) {
        return com::failed(rt_status) ? rt_status : failure;
    }
    scene_render_target_native* raw_scene = nullptr;
    const com::result scene_status = backing->QueryInterface(
        scene_render_target_native_interface_id,
        reinterpret_cast<void**>(&raw_scene));
    com::pointer<scene_render_target_native> backing_scene;
    backing_scene.attach(raw_scene);
    if (com::failed(scene_status) || !backing_scene) {
        return com::failed(scene_status) ? scene_status : failure;
    }
    scene_layer_options_native* raw_layer_opts = nullptr;
    (void)backing->QueryInterface(
        scene_layer_options_native_interface_id,
        reinterpret_cast<void**>(&raw_layer_opts));
    com::pointer<scene_layer_options_native> backing_layer_opts;
    backing_layer_opts.attach(raw_layer_opts);

    auto* created = new (std::nothrow) portable_device_context(
        owner_factory.get(),
        owner,
        std::move(backing),
        std::move(backing_scene),
        std::move(backing_layer_opts));
    if (created == nullptr) {
        return com::out_of_memory;
    }
    *value = created;
    return com::ok;
}

std::span<const com::guid> builtin_effect_clsids() noexcept
{
    return k_builtin_effect_clsids;
}

bool is_builtin_effect_clsid(com::guid_ref effect_id) noexcept
{
    for (const auto& cid : k_builtin_effect_clsids) {
        if (com::guid_equal(cid, effect_id)) {
            return true;
        }
    }
    return false;
}

com::result create_builtin_effect_properties(
    com::guid_ref effect_id,
    properties** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (!is_builtin_effect_clsid(effect_id)) {
        return com::invalid_argument;
    }
    try {
        std::vector<effect_property_entry> entries;
        std::uint32_t input_count = 1U;
        bool variable_inputs = false;
        populate_builtin_effect_properties(
            effect_id, entries, input_count, variable_inputs);
        auto* created = new (std::nothrow)
            portable_effect_properties_view(std::move(entries));
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    }
}

} // namespace progpu::native::direct2d::compat::detail

namespace progpu::native::direct2d::compat {

com::result create_scene_device_context(
    device* owner,
    const scene_render_target_properties* properties,
    const pixel_format* format,
    device_context** value) noexcept
{
    return detail::create_device_context_for_scene(
        owner, properties, format, value);
}

} // namespace progpu::native::direct2d::compat
