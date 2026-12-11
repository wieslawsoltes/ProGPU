import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsBackendsRuntimePart2 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.chartScatter_buggy_smoothstep_ub_on_zero_fwidth"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/ChartScatter.wgsl"
    sourceLines := "L60-L62"
    summary     := "Bug witness: smoothstep(0, fwidth(dist), dist) triggers WGSL UB when fwidth(dist) = 0." },
  { theoremName := "ProGpuLean.Shaders.chartScatter_fixed_smoothstep_always_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/ChartScatter.wgsl"
    sourceLines := "L60-L62"
    summary     := "Guarding high = max(fwidth(dist), eps) ensures smoothstep(0, high, dist) always satisfies low < high." },
  { theoremName := "ProGpuLean.Shaders.dxNativeBinding_injective"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.DirectX/ProGpuDirectXNativeBindingMap.cs"
    sourceLines := "L11-L53"
    summary     := "DirectX-to-WGSL binding map is globally injective across all 4 stages x 4 resource kinds under slot limits." },
  { theoremName := "ProGpuLean.Shaders.dxNativeBinding_overflow_collides"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.DirectX/ProGpuDirectXNativeBindingMap.cs"
    sourceLines := "L11-L53"
    summary     := "Counterexample: unchecked CBV slot 64 collides with SRV slot 0 (@binding(64))." },
  { theoremName := "ProGpuLean.Shaders.browserMediaComposition_premul_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Browser/Shaders/BrowserMediaComposition.wgsl"
    sourceLines := "L1-L60"
    summary     := "BrowserMediaComposition clamped affine filter + premultiplication always satisfies c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.rtSafeDir_buggy_flips_negative_sign"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L160-L165"
    summary     := "Bug witness: RayTracingComputeBvh safe_dir flips tiny negative ray directions to +1e-8." },
  { theoremName := "ProGpuLean.Shaders.rtSafeDir_fixed_nonzero_and_sign_preserving"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L160-L165"
    summary     := "Fixed sign-preserving safe_dir is always non-zero and preserves ray direction sign." },
  { theoremName := "ProGpuLean.Shaders.slabIntersect_sound"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L165-L215"
    summary     := "Ray-AABB slab interval intersection is sound and monotone." },
  { theoremName := "ProGpuLean.Shaders.bvh_push2_requires_sp_le_30"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L206-L212"
    summary     := "Pushing 2 BVH child nodes onto a 32-entry stack requires sp < 31 to prevent dropping children." },
  { theoremName := "ProGpuLean.Runtime.webgpu_align4_sound"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuBuffer.cs"
    sourceLines := "L1-L80"
    summary     := "WebGPU 4-byte allocation alignment rounds upward to a multiple of 4 with < 4 bytes slack." },
  { theoremName := "ProGpuLean.Runtime.webgpu_align256_sound"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs"
    sourceLines := "L35-L55"
    summary     := "WebGPU 256-byte row-pitch alignment rounds upward to a multiple of 256 with < 256 bytes slack." },
  { theoremName := "ProGpuLean.Runtime.webgpu_checked_write_bounds"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuBuffer.cs"
    sourceLines := "L65-L80"
    summary     := "Checked WriteBytes guard offset <= size and dataLen <= size - offset prevents uint32 wraparound." },
  { theoremName := "ProGpuLean.Runtime.webgpu_aligned_readback_encloses"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuBuffer.cs"
    sourceLines := "L340-L360"
    summary     := "Aligned readback range is aligned to offsetAlignment and 4-byte size while strictly enclosing [off, off+sz)." },
  { theoremName := "ProGpuLean.Runtime.webgpu_mip_dimension_exact"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs"
    sourceLines := "L285-L298"
    summary     := "Guarding mip >= 31 makes GetMipDimension equal exact max(1, dim / 2^mip) without 5-bit shift wrap." },
  { theoremName := "ProGpuLean.Runtime.webgpu_mip_dimension_positive"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs"
    sourceLines := "L285-L298"
    summary     := "GetMipDimension always returns >= 1 for every dimension and mip level." },
  { theoremName := "ProGpuLean.Runtime.upload_ring_no_double_write"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuMappedUploadBufferRing.cs"
    sourceLines := "L1-L90"
    summary     := "Upload buffer ring slot FSM admits writes exclusively in the Mapped state." },
  { theoremName := "ProGpuLean.Runtime.directx_binding_map_injective"
    subsystem   := "Runtime/DirectX"
    sourceFile  := "src/ProGPU.DirectX/ProGpuDirectXNativeBindingMap.cs"
    sourceLines := "L1-L60"
    summary     := "DirectX native binding map stage*512 + kindBase + slot is injective across all valid stage/kind/slot bounds." },
  { theoremName := "ProGpuLean.Runtime.pixel_swizzle_rb_involution"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/PixelChannelSwizzler.cs"
    sourceLines := "L1-L80"
    summary     := "RGBA <-> BGRA channel swizzle is an exact self-inverse involution." },
  { theoremName := "ProGpuLean.Runtime.dawn_present_mode_in_inventory"
    subsystem   := "Runtime/Dawn"
    sourceFile  := "src/ProGPU.Backend.Dawn/DawnSurfacePresentModePolicy.cs"
    sourceLines := "L1-L60"
    summary     := "Dawn surface present mode selection always returns a mode advertised in the surface inventory." },
  { theoremName := "ProGpuLean.Runtime.win2d_dips_rejects_two_pow_31"
    subsystem   := "Runtime/Win2D"
    sourceFile  := "src/ProGPU.Win2D/CanvasContracts.cs"
    sourceLines := "L205-L218"
    summary     := "Win2D DIPs-to-pixels int32 guard strictly rejects 2^31 (2147483648) instead of wrapping to int.MinValue." },
  { theoremName := "ProGpuLean.Runtime.transpiler_escape_never_reserved"
    subsystem   := "Runtime/Transpiler"
    sourceFile  := "src/ProGPU.Transpiler/ShaderToyTranspiler.cs"
    sourceLines := "L1-L90"
    summary     := "ShaderToyTranspiler identifier escaping never emits any of the 10 reserved WGSL keywords." },
  { theoremName := "ProGpuLean.Shaders.euclid_fw_axis_x"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1081-L1088"
    summary     := "Horizontal axis-aligned Euclidean AA filter width reduces exactly to |dx| = Manhattan L1." },
  { theoremName := "ProGpuLean.Shaders.euclid_fw_axis_y"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1081-L1088"
    summary     := "Vertical axis-aligned Euclidean AA filter width reduces exactly to |dy| = Manhattan L1." },
  { theoremName := "ProGpuLean.Shaders.euclid_fw_sq_le_l1_sq"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1694-L1698"
    summary     := "Squared Euclidean AA filter width never exceeds squared Manhattan L1 width (L2 <= L1)." },
  { theoremName := "ProGpuLean.Shaders.l1_sq_le_two_euclid_fw_sq"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1694-L1698"
    summary     := "Manhattan L1 width never exceeds sqrt(2) times Euclidean L2 width (L1^2 <= 2 * L2^2)." },
  { theoremName := "ProGpuLean.Runtime.align8_ge"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter 8-byte arena align8(v) is always >= v." },
  { theoremName := "ProGpuLean.Runtime.align8_dvd"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter 8-byte arena align8(v) is always divisible by 8." },
  { theoremName := "ProGpuLean.Runtime.align8_minimal"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter align8(v) is the minimal 8-byte-aligned bound >= v." },
  { theoremName := "ProGpuLean.Runtime.align8_idempotent"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter align8 is idempotent." },
  { theoremName := "ProGpuLean.Runtime.sceneWriter_new_valid_iff"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L199-L225"
    summary     := "SceneWriter::new and reset require both scene_id and generation to be nonzero." },
  { theoremName := "ProGpuLean.Runtime.scope_save_restore_roundtrip"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L172-L195"
    summary     := "SceneWriter save followed by restore restores the exact scope stack when below MAX_STACK." },
  { theoremName := "ProGpuLean.Runtime.scope_layer_push_pop_roundtrip"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L172-L195"
    summary     := "SceneWriter push_layer followed by pop_layer restores the exact scope stack when below MAX_STACK." },
  { theoremName := "ProGpuLean.Runtime.scope_mismatch_rejected"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L34-L41"
    summary     := "Mismatched restore/pop_layer returns SceneWriteError::UnbalancedStack." },
  { theoremName := "ProGpuLean.Runtime.scope_empty_pop_rejected"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L34-L41"
    summary     := "Popping an empty scene scope stack returns SceneWriteError::UnbalancedStack." },
  { theoremName := "ProGpuLean.Runtime.scope_build_requires_empty"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L34-L41"
    summary     := "SceneWriter::build succeeds only when all open save/layer scopes are closed." },
  { theoremName := "ProGpuLean.Runtime.sdk_and_browser_libraries_valid"
    subsystem   := "Bindings/Sys"
    sourceFile  := "bindings/rust/progpu-native-sys/build.rs"
    sourceLines := "L38-L96"
    summary     := "SDK_LIBRARIES (9) and BROWSER_LIBRARIES (7) have unique archives sharing the 6 core engine archives in exact link order." },
  { theoremName := "ProGpuLean.Runtime.webgpu_header_pin_sha256_valid"
    subsystem   := "Bindings/Sys"
    sourceFile  := "bindings/rust/progpu-native-sys/build.rs"
    sourceLines := "L31-L35"
    summary     := "Pinned webgpu.h SHA-256 checksum is a well-formed 64-character lowercase hexadecimal digest." },
  { theoremName := "ProGpuLean.Runtime.win32Length_ok_iff"
    subsystem   := "Runtime/WindowsPath"
    sourceFile  := "src/ProGPU.Rust/windows-path/src/lib.rs"
    sourceLines := "L81-L83"
    summary     := "win32_length accepts lengths iff <= i32::MAX preventing native API truncation." }
]

end ProGpuLean.Registry
