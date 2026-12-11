import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase8B3BackendsRuntime : List LawEntry := [
  { theoremName := "ProGpuLean.Renderer.Root.renderer_pipeline_bind_groups_within_wgpu_4"
    subsystem   := "Rust Renderer"
    sourceFile  := "src/ProGPU.Rust/src/renderer/layout.rs"
    sourceLines := "L47-L143"
    summary     := "Renderer pipeline_with_color uses 2 + b2n(mask) + b2n(color) bind groups in [2,4] with 16B-aligned 96B and 288B mask uniforms." },
  { theoremName := "ProGpuLean.Renderer.ImageFilter.gaussian_div_ceil_16_workgroups_cover_exact"
    subsystem   := "Rust Renderer"
    sourceFile  := "src/ProGPU.Rust/src/renderer/image_filter/gaussian.rs"
    sourceLines := "L25-L109"
    summary     := "Separable Gaussian 16x16 workgroup dispatch (dim + 15) / 16 covers all dim texels with strictly < 16 slack." },
  { theoremName := "ProGpuLean.Renderer.Visual.path_scope_mask_stack_nonempty_top_is_pushed"
    subsystem   := "Rust Renderer"
    sourceFile  := "src/ProGPU.Rust/src/renderer/visual/geometry.rs"
    sourceLines := "L109-L120"
    summary     := "Builder::path_scope mask-chain update resets to singleton on replaces_chain or appends, always leaving a non-empty stack topped by mask." },
  { theoremName := "ProGpuLean.Renderer.Text.hinted_paint_flags_bitfield_decomposition_unique"
    subsystem   := "Rust Renderer"
    sourceFile  := "src/ProGPU.Rust/src/renderer/text/hinted.rs"
    sourceLines := "L145-L160"
    summary     := "Validated HintedPaint flags decompose uniquely into disjoint low 3-bit field [0..7] and shifted high byte [0..10]." },
  { theoremName := "ProGpuLean.Renderer.Advanced.scissor_clamped_pixel_bounds_contained"
    subsystem   := "Rust Renderer"
    sourceFile  := "src/ProGPU.Rust/src/renderer/advanced/hinted.rs"
    sourceLines := "L51-L75"
    summary     := "Advanced hinted renderer scissor-clamped bounds keep left >= clipX, width <= clipW, and saturate to 0 when disjoint." },
  { theoremName := "ProGpuLean.Renderer.ImageEffect.image_effect_cache_ttl_hierarchy_120_lt_240"
    subsystem   := "Rust Renderer"
    sourceFile  := "src/ProGPU.Rust/src/renderer/image_effect/cache.rs"
    sourceLines := "L136-L170"
    summary     := "Image effect cache monotonic frame clock and hierarchical TTL (texture 120 < blur storage 240) guarantee retained textures imply retained storage." },
  { theoremName := "ProGpuLean.Browser.Root.browser_texture_limits_gen_fence_sound"
    subsystem   := "Browser Runtime"
    sourceFile  := "src/ProGPU.Browser/BrowserGpuRuntime.TextureLimits.cs"
    sourceLines := "L20-L58"
    summary     := "Browser texture-limits handshake accepts only positive safe-integer generations <= 2^53-1 and rejects stale/zero generations." },
  { theoremName := "ProGpuLean.Browser.Assets.browser_physical_canvas_dims_pos_and_resize_idem"
    subsystem   := "Browser Runtime"
    sourceFile  := "src/ProGPU.Browser/BrowserAssets/progpu-browser-host.js"
    sourceLines := "L5-L29"
    summary     := "Browser canvas measurement clamps scale >= 1 and physical width/height >= 1, and resize is idempotent on equal dimensions." },
  { theoremName := "ProGpuLean.DirectX.Shaders.heatmap_clamped_height_index_in_bounds"
    subsystem   := "DirectX Shaders"
    sourceFile  := "src/ProGPU.DirectX/Shaders/ShapedHeatmapPixel.wgsl"
    sourceLines := "L22-L33"
    summary     := "ShapedHeatmapPixel clamped coordinates in [0,W-1]x[0,H-1] guarantee linear index y*W + x < W*H." },
  { theoremName := "ProGpuLean.Bindings.NativeSysNative.native_png_decode_c_abi_buffer_capacity_guard"
    subsystem   := "Rust Bindings"
    sourceFile  := "bindings/rust/progpu-native-sys/native/progpu_native_image_c.cpp"
    sourceLines := "L77-L114"
    summary     := "C ABI progpu_native_image_png_decode_rgba enforces rgba_size >= required bytes prior to writing output buffer." },
  { theoremName := "ProGpuLean.Bindings.NativeSysHeaders.wgpu_native_stype_extension_range_disjoint"
    subsystem   := "Rust Bindings"
    sourceFile  := "bindings/rust/progpu-native-sys/headers/wgpu.h"
    sourceLines := "L17-L43"
    summary     := "All 11 WGPUNativeSType extension discriminants occupy contiguous 0x00030001..0x0003000B disjoint from core WebGPU STypes." },
  { theoremName := "ProGpuLean.NativeBrowser.Bridge.browser_bridge_packet_align8_inductive_invariant"
    subsystem   := "Native Browser"
    sourceFile  := "src/ProGPU.Native/browser/Bridge/progpu_native_browser_bridge.cpp"
    sourceLines := "L163-L257"
    summary     := "Browser bridge PGPU packet align8=(n+7)&~7 is 8B-aligned, idempotent, and preserves alignment from 16B header." },
  { theoremName := "ProGpuLean.NativeBrowser.Host.browser_window_host_dpi_clamp_and_reconfig_idem"
    subsystem   := "Native Browser"
    sourceFile  := "src/ProGPU.Native/browser/Host/progpu_native_browser_window_host.cpp"
    sourceLines := "L117-L153"
    summary     := "Browser window host enforces width/height >= 1, clamps dpi_scale in [1,4], and skips redundant reconfigure." },
  { theoremName := "ProGpuLean.NativeBrowser.Include.browser_webgpu_header_dispatch_total_exclusive"
    subsystem   := "Native Browser"
    sourceFile  := "src/ProGPU.Native/browser/include/webgpu.h"
    sourceLines := "L9-L16"
    summary     := "Browser webgpu.h preprocessor dispatch forms a total mutually exclusive 2-way partition based on PROGPU_NATIVE_BROWSER_BRIDGE." },
  { theoremName := "ProGpuLean.Win2D.Geometry.win2d_dash_presets_even_and_miter_ge_1"
    subsystem   := "Win2D"
    sourceFile  := "src/ProGPU.Win2D/Geometry/CanvasStrokeStyle.cs"
    sourceLines := "L39-L106"
    summary     := "Win2D built-in dash presets all have even length and positive period, and MiterLimit rejects values < 1." },
  { theoremName := "ProGpuLean.Win2D.Brushes.win2d_edge_behavior_bijection_and_matrix_embed"
    subsystem   := "Win2D"
    sourceFile  := "src/ProGPU.Win2D/Brushes/CanvasImageBrush.cs"
    sourceLines := "L247-L287"
    summary     := "CanvasImageBrush MapEdgeBehavior is a bijection on 3 address modes and Matrix3x2->Matrix4x4 preserves 2D determinant." },
  { theoremName := "ProGpuLean.Backend.NativeStub.browser_static_resolver_stub_always_null"
    subsystem   := "Backend"
    sourceFile  := "src/ProGPU.Backend/Native/progpu-static-resolver-stub.c"
    sourceLines := "L5-L9"
    summary     := "Browser link-only static resolver stub progpu_wgpu_get_proc_address unconditionally returns null for every symbol." },
  { theoremName := "ProGpuLean.BackendDx12.Root.dx12_payload_30_artifacts_and_forbids_warp"
    subsystem   := "DX12 Package"
    sourceFile  := "src/ProGPU.Backend.Dx12/ProGPU.Backend.Dx12.csproj"
    sourceLines := "L21-L43"
    summary     := "ProGPU.Backend.Dx12 packaging gate enforces 15 required files across 2 Windows RIDs (30 total) and forbids d3d10warp.dll." },
  { theoremName := "ProGpuLean.BinaryCompat.Root.binary_compat_nuget_suppresses_deps_and_packs_4_assets"
    subsystem   := "BinaryCompat"
    sourceFile  := "src/ProGPU.BinaryCompatibility/ProGPU.BinaryCompatibility.csproj"
    sourceLines := "L7-L34"
    summary     := "ProGPU.BinaryCompatibility suppresses transitive dependencies and packs symmetric 2-target + 2-assembly (4 asset) opt-in payload." },
  { theoremName := "ProGpuLean.BinaryCompat.BuildTransitive.binary_compat_transitive_forwards_direct_targets"
    subsystem   := "BinaryCompat"
    sourceFile  := "src/ProGPU.BinaryCompatibility/buildTransitive/ProGPU.BinaryCompatibility.targets"
    sourceLines := "L1-L3"
    summary     := "buildTransitive/ProGPU.BinaryCompatibility.targets forwards unconditionally to build/ProGPU.BinaryCompatibility.targets." }
]

end ProGpuLean.Registry
