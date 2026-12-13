import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase17Ieee754KernelsBridges : List LawEntry := [
  -- IEEE-754 binary32/binary16 exact GPU records (src/ProGPU.Rust/src/native_scene)
  LawEntry.mk "ProGpuLean.Src.ProGpuRust.NativeScene.Ieee754RecordsDeep.records_pack_f16_never_inf_or_nan" "Core/IEEE754" "src/ProGPU.Rust/src/native_scene/engine/records.rs" "L76-L102" "Universal bit-level proof over all 2^32 f32 bit patterns that pack_f16 never emits binary16 Inf/NaN across normal, subnormal, zero, and saturated branches.",
  LawEntry.mk "ProGpuLean.Src.ProGpuRust.NativeScene.Ieee754RecordsDeep.records_pack_f16_ieee_edge_vectors" "Core/IEEE754" "src/ProGPU.Rust/src/native_scene/engine/records.rs" "L76-L102" "Exact IEEE-754 edge vectors: -0.0 preserves sign (0x8000), NaN/+Inf map to 0, 65520.0 saturates to 0x7BFF, subnormal 2^-24 maps to 0x0001.",
  LawEntry.mk "ProGpuLean.Src.ProGpuRust.NativeScene.Ieee754RecordsDeep.records_pack_2x16_float_lanes_exact" "Core/IEEE754" "src/ProGPU.Rust/src/native_scene/engine/records.rs" "L105-L107" "pack_2x16_float encodes two independent finite binary16 lanes into one u32 with exact low/high extraction.",
  -- WGSL Compute Kernels (src/ProGPU.Backend & src/ProGPU.Compute)
  LawEntry.mk "ProGpuLean.Src.ProGPU.Backend.ComputeKernelsDeep.path_signed_winding_sample_grid_nonzero_and_bounded" "Shaders/Compute" "src/ProGPU.Backend/Shaders/PathSignedWindingCoverage.wgsl" "L30-L40" "PathSignedWindingCoverage clamps sampleGrid to [1, 8], guaranteeing 1 <= sampleGrid^2 <= 64 and eliminating division-by-zero.",
  LawEntry.mk "ProGpuLean.Src.ProGPU.Backend.ComputeKernelsDeep.path_signed_winding_coverage_and_pack_bijection" "Shaders/Compute" "src/ProGPU.Backend/Shaders/PathSignedWindingCoverage.wgsl" "L33-L63" "2-word popcount <= 64, quantized coverage <= 255, and 4-lane byte packing into u32 is bijective with zero lane overlap.",
  LawEntry.mk "ProGpuLean.Src.ProGPU.Backend.ComputeKernelsDeep.ray_tracing_pcg_and_slab_sound" "Shaders/Compute" "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl" "L79-L120" "RayTracingComputeBvh PCG hash stays in u32 and ray-AABB slab hits satisfy RAY_EPS <= t_near <= t_max.",
  LawEntry.mk "ProGpuLean.Src.ProGPU.Backend.ComputeKernelsDeep.ray_tracing_flags_pairwise_disjoint" "Shaders/Compute" "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl" "L56-L65" "RayTracingComputeBvh feature flags (1, 2, 4, 8) are pairwise disjoint and PCG seed 0 advances deterministically.",
  LawEntry.mk "ProGpuLean.Src.ProGPU.Compute.BlurKernelsDeep.gaussian_blur_radius_and_taps_bounded" "Shaders/Compute" "src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl" "L34-L56" "GaussianBlurHorizontal clamps radius <= 128 so tap count stays odd in [1, 257] with strictly positive normalization denominator.",
  LawEntry.mk "ProGpuLean.Src.ProGPU.Compute.BlurKernelsDeep.gaussian_blur_sample_in_bounds_safe" "Shaders/Compute" "src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl" "L17-L22" "sample_input bounds guard guarantees 0 <= x < width and 0 <= y < height before textureLoad.",
  -- Cross-Language C++ / C# / JS Bridges
  LawEntry.mk "ProGpuLean.Src.ProGpuNative.Browser.ScenePacketBridgeDeep.scene_packet_crossing_scopes_rejected" "Bridge/BrowserNpm" "src/ProGPU.Native/browser/npm/scene.js" "L129-L205" "SceneBuilder scope stack rejects crossed save/layer pops and empty-stack pops while admitting nested scopes.",
  LawEntry.mk "ProGpuLean.Src.ProGpuNative.Browser.ScenePacketBridgeDeep.scene_packet_unclosed_scope_cannot_build" "Bridge/BrowserNpm" "src/ProGPU.Native/browser/npm/scene.js" "L129-L205" "SceneBuilder.build() succeeds if and only if every save and pushLayer scope has been closed.",
  LawEntry.mk "ProGpuLean.Src.ProGpuNative.Browser.ScenePacketBridgeDeep.scene_packet_push_pop_inverse" "Bridge/BrowserNpm" "src/ProGPU.Native/browser/npm/scene.js" "L129-L205" "Matched pushSave/popSave and pushLayer/popLayer transitions are exact inverses on any stack.",
  LawEntry.mk "ProGpuLean.Src.ProGpuNative.Browser.ScenePacketBridgeDeep.scene_packet_header_and_gradient_bounds" "Bridge/BrowserNpm" "src/ProGPU.Native/browser/npm/scene.js" "L6-L54" "PGSP magic 0x50534750, 32-byte header, 64 MiB limit, and ordered gradient stops [2, 65536] hold.",
  LawEntry.mk "ProGpuLean.Src.ProGpuNative.Include.NativeAbiBridgeDeep.native_abi_capability_bits_fit_u64_and_distinct" "Bridge/CppAbi" "src/ProGPU.Native/include/progpu_native.h" "L22-L87" "All 55 ProGPU native capability masks (bits 0..54) fit strictly in u64 and are pairwise distinct powers of two.",
  LawEntry.mk "ProGpuLean.Src.ProGpuNative.Include.NativeAbiBridgeDeep.native_abi_constants_verified" "Bridge/CppAbi" "src/ProGPU.Native/include/progpu_native.h" "L22-L158" "C ABI version 5, scene stream magic 0x31534750, endian marker 0x01020304, stack/layer limits, and 20 resource kinds verified.",
  LawEntry.mk "ProGpuLean.Src.ProGPU.BackendNative.ManagedContractBridgeDeep.managed_contract_struct_sizes_match_cpp_abi" "Bridge/CSharpAbi" "src/ProGPU.Backend.Native/Generated/NativeContract.g.cs" "L74-L108" "C# sequential ABI structs NativeTextScalar (16B), NativeTextFeature (16B), and NativeTextShapingGlyph (32B) match C++ layout.",
  LawEntry.mk "ProGpuLean.Src.ProGPU.BackendNative.ManagedContractBridgeDeep.managed_contract_engine_flags_disjoint_and_sum_511" "Bridge/CSharpAbi" "src/ProGPU.Backend.Native/Generated/NativeContract.g.cs" "L12-L57" "All 9 C# NativeMethods engine flags (1..256) are pairwise disjoint powers of two summing to 511."
]

end ProGpuLean.Registry
