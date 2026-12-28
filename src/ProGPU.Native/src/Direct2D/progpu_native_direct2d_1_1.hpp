#pragma once

#include "progpu_native_direct2d_compat.hpp"

#include <cstdint>
#include <span>

namespace progpu::native::direct2d::compat::detail {

[[nodiscard]] com::result create_device(
    factory* owner,
    device** value) noexcept;

[[nodiscard]] com::result create_device_context_for_scene(
    device* owner,
    const scene_render_target_properties* properties,
    const pixel_format* format,
    device_context** value) noexcept;

[[nodiscard]] std::span<const com::guid> builtin_effect_clsids() noexcept;

[[nodiscard]] bool is_builtin_effect_clsid(com::guid_ref effect_id) noexcept;

[[nodiscard]] com::result create_builtin_effect_properties(
    com::guid_ref effect_id,
    properties** value) noexcept;

} // namespace progpu::native::direct2d::compat::detail
