import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsShaders : List LawEntry := [
  { theoremName := "ProGpuLean.Core.gpuSolidBox_clipFlags_offset_60"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeSolidBox.wgsl"
    sourceLines := "L1-L40"
    summary     := "GpuSolidBoxInstance packs clipFlags directly after vec3 params at byte offset 60." },
  { theoremName := "ProGpuLean.Core.solidBoxClipFlags_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeSolidBox.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuSolidBoxInstance.clipFlags bit-packing is a lossless round-trip within 31 bits." },
  { theoremName := "ProGpuLean.Core.strokeCapsFlags_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeStroke.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuStrokeInstance.capsFlags bit-packing is lossless across caps, aliased, and useMvp." },
  { theoremName := "ProGpuLean.Core.u16Pair_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/TextUpright.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuUprightGlyphInstance atlasXY/atlasWH 16-bit pair packing is lossless." },
  { theoremName := "ProGpuLean.Core.uprightStyle_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/TextUpright.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuUprightGlyphInstance.stylePacked packs 20-bit style index + 8-bit coverageTransfer losslessly." },
  { theoremName := "ProGpuLean.Shaders.convBlockIndex_344_in_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeLayerEffectConvolution.wgsl"
    sourceLines := "L1-L40"
    summary     := "Convolution kernel tap index < 344 always indexes strictly inside uniform block[88]." },
  { theoremName := "ProGpuLean.Shaders.clipRange_roundtrip"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeAnalyticClipCommon.wgsl"
    sourceLines := "L1-L100"
    summary     := "NativeAnalyticClipCommon 24-bit base + 8-bit count clipPacked encoding round-trips losslessly." },
  { theoremName := "ProGpuLean.Shaders.scatter_byte_bijection"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/NativePathScatter.wgsl"
    sourceLines := "L1-L60"
    summary     := "NativePathScatter R8 coverage word/shift unpacking is a bijection with shift <= 24." },
  { theoremName := "ProGpuLean.Shaders.intervalOverlapCov_le_min"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl"
    sourceLines := "L115-L130"
    summary     := "True 1D interval overlap coverage clamp(cL + cR - 1, 0, 1) is always <= min(cL, cR)." },
  { theoremName := "ProGpuLean.Shaders.monotoneArea_min_overestimates_subpixel_sliver"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl"
    sourceLines := "L115-L130"
    summary     := "Counterexample: min(cLeft, cRight) overestimates subpixel sliver coverage by 3x vs interval overlap." },
  { theoremName := "ProGpuLean.Shaders.hitTestReadback_bounds"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/HitTestReadback.wgsl"
    sourceLines := "L1-L40"
    summary     := "HitTestReadback maps 130 RGBA32U texels strictly within 65 HitTestResult entries." },
  { theoremName := "ProGpuLean.Shaders.projectiveQ_buggy_flips_sign_when_negative"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeTextureRetainedUnmasked.wgsl"
    sourceLines := "L49-L241"
    summary     := "Bug witness: dividing signed texCoord*q by abs(q) flips UV sign whenever projectiveQ < 0." },
  { theoremName := "ProGpuLean.Shaders.projectiveQ_fixed_exact"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeTextureRetainedUnmasked.wgsl"
    sourceLines := "L49-L241"
    summary     := "Sign-preserving projective division recovers exact UVs for every non-zero projectiveQ." },
  { theoremName := "ProGpuLean.Shaders.euclid_fw_clamped_pos"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeSolidBox.wgsl"
    sourceLines := "L110-L130"
    summary     := "Clamped positive AA filter width (>= 0.0001) eliminates division-by-zero and preserves smoothstep ordering." },
  { theoremName := "ProGpuLean.Shaders.analytic_clip_interior_exact"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeAnalyticClipCommon.wgsl"
    sourceLines := "L50-L65"
    summary     := "NativeAnalyticClipCommon linear AA saturates to exact interior 1.0 when dist <= -0.5*fw and stays in [0,1]." },
  { theoremName := "ProGpuLean.Shaders.quad_abs_fold_vanishes_witness"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeStroke.wgsl"
    sourceLines := "L90-L145"
    summary     := "Counterexample witness proving dpdx/dpdy(abs(y)) collapses to 0 on odd-integer pixels and drops subpixel strokes." },
  { theoremName := "ProGpuLean.Shaders.analytic_grad_preserves_fw"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeStroke.wgsl"
    sourceLines := "L90-L145"
    summary     := "Hoisting dpdx/dpdy(localPos) before abs() and projecting the analytic unit SDF gradient preserves non-zero fw." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_shader_gradient_weights_partition_of_unity"
    subsystem   := "Rust/Shader"
    sourceFile  := "src/ProGPU.Rust/src/shader/gradient.rs"
    sourceLines := "L96-L111"
    summary     := "Clamped monotone gradient average_color stop intervals telescope to exact partition of unity." }
]

end ProGpuLean.Registry
