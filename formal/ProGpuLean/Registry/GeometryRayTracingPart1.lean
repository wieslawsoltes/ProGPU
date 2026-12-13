import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsGeometryRayTracingPart1 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.pdSrcOver_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L270-L304"
    summary     := "Porter-Duff SrcOver universally preserves bounds and premultiplied invariant (rgb <= a <= 255)." },
  { theoremName := "ProGpuLean.Shaders.pdSrcOver_transparent_src"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L270-L304"
    summary     := "SrcOver with transparent source (0, 0) is the exact identity on any valid destination pixel." },
  { theoremName := "ProGpuLean.Shaders.pdSrcOver_opaque_src"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L270-L304"
    summary     := "SrcOver with opaque source (c, 255) equals source regardless of destination." },
  { theoremName := "ProGpuLean.Shaders.arithmeticComposite_enforces_premul"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ArithmeticComposite.wgsl"
    sourceLines := "L1-L60"
    summary     := "ArithmeticComposite premultiplied enforcement guarantees rgb <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.gaussianBlur_recurrence_exact"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl"
    sourceLines := "L59-L72"
    summary     := "GaussianBlurHorizontal O(R) multiplicative recurrence satisfies E(k) = k^2 by induction." },
  { theoremName := "ProGpuLean.Text.maxRectsSplit_sound"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/path/managed_atlas/packing.rs"
    sourceLines := "L1-L180"
    summary     := "Every residual sub-rect from PathAtlas MaxRects::split is contained in free and disjoint from placed." },
  { theoremName := "ProGpuLean.Text.rectsIncompatible_symm"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/path/managed_atlas/packing.rs"
    sourceLines := "L280-L380"
    summary     := "PathAtlas pairwise bin incompatibility relation is symmetric." },
  { theoremName := "ProGpuLean.Shaders.w3c_separable_commutative"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L50-L150"
    summary     := "W3C separable blends (Multiply, Screen, Darken, Lighten, Difference, Exclusion) are strictly commutative." },
  { theoremName := "ProGpuLean.Shaders.w3c_separable_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L50-L150"
    summary     := "All 6 W3C separable blend modes preserve the [0, 255] unit channel interval without overflow." },
  { theoremName := "ProGpuLean.Shaders.w3c_multiply_screen_identities"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L50-L150"
    summary     := "Multiply and Screen satisfy exact white/black identity and annihilator laws on [0, 255]." },
  { theoremName := "ProGpuLean.Vector.bvh_aabb_union_sound"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl"
    sourceLines := "L1-L120"
    summary     := "BVH AABB union containment soundness proves hierarchical culling never drops a true hit." },
  { theoremName := "ProGpuLean.Shaders.shadowPack_roundtrip"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ShadowBlurHorizontal.wgsl"
    sourceLines := "L1-L65"
    summary     := "ShadowBlur 4-lane RGBA8 packing (x/4, x%4) is an exact round-trip bijection." },
  { theoremName := "ProGpuLean.Shaders.morphDilate_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/Morphology.wgsl"
    sourceLines := "L1-L38"
    summary     := "Morphology dilate (componentwise max) universally preserves premultiplied alpha invariant c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.morphErode_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/Morphology.wgsl"
    sourceLines := "L1-L38"
    summary     := "Morphology erode (componentwise min) universally preserves premultiplied alpha invariant c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.morph_erode_le_self_le_dilate"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/Morphology.wgsl"
    sourceLines := "L1-L38"
    summary     := "Morphology satisfies exact lattice sandwich ordering erode <= center <= dilate." },
  { theoremName := "ProGpuLean.Shaders.colorTableIndex_in_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ColorTable.wgsl"
    sourceLines := "L12-L36"
    summary     := "ColorTable 4x256 LUT lookup always lands strictly inside [0, 1024)." },
  { theoremName := "ProGpuLean.Shaders.colorTableIndex_channels_disjoint"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ColorTable.wgsl"
    sourceLines := "L12-L36"
    summary     := "Distinct RGBA channels map to disjoint 256-entry slices of ColorTable LUT." },
  { theoremName := "ProGpuLean.Shaders.overdrawBucket_in_palette"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/OverdrawColorFilter.wgsl"
    sourceLines := "L1-L52"
    summary     := "OverdrawColorFilter maps non-zero overdraw counts strictly into palette indices [0, 6)." },
  { theoremName := "ProGpuLean.Shaders.tileAddress_in_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/MatrixConvolution.wgsl"
    sourceLines := "L31-L52"
    summary     := "All four MatrixConvolution tile modes (Clamp, Repeat, Mirror, Decal) only yield in-bounds indices < size." },
  { theoremName := "ProGpuLean.Shaders.dispOffset_neutral"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/DisplacementMap.wgsl"
    sourceLines := "L17-L63"
    summary     := "DisplacementMap neutral 0.5 channel value produces exact zero pixel displacement." },
  { theoremName := "ProGpuLean.Shaders.dropShadow_buggy_div_zero_on_negative_radius"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/DropShadow.wgsl"
    sourceLines := "L27-L41"
    summary     := "Bug witness: negative blurRadius causes 0 loop iterations and count = 0 division by zero." },
  { theoremName := "ProGpuLean.Shaders.dropShadow_fixed_always_positive"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/DropShadow.wgsl"
    sourceLines := "L27-L41"
    summary     := "Clamping DropShadow blurRadius >= 0 guarantees positive tap count >= 1 (never div-by-0)." },
  { theoremName := "ProGpuLean.Shaders.imageLighting_buggy_pow_zero_zero"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageLighting.wgsl"
    sourceLines := "L49-L52"
    summary     := "Bug witness: eager WGSL select evaluates pow(0, 0) UB outside spotlight cone when spotExponent <= 0." },
  { theoremName := "ProGpuLean.Shaders.imageLighting_fixed_always_safe"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageLighting.wgsl"
    sourceLines := "L49-L52"
    summary     := "Branched spotlight attenuation only invokes pow on strictly positive bases (100% UB-free)." },
  { theoremName := "ProGpuLean.Shaders.boxBlur_avg_preserves_premul"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl"
    sourceLines := "L40-L50"
    summary     := "Box/Gaussian averaging over valid premultiplied samples preserves c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.gpuHitTesting_ellipses_may_intersect_false_negative"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl"
    sourceLines := "L503-L513"
    summary     := "Bug witness: ellipses_may_intersect falsely rejects intersecting perpendicular ellipses (10,1) and (1,10)." },
  { theoremName := "ProGpuLean.Shaders.gpuHitTesting_endpoint_cap_rejects_u_shape"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl"
    sourceLines := "L1603-L1658"
    summary     := "Bug witness: point_passes_path_endpoint_caps falsely rejects interior segments of U-shaped flat-capped strokes." },
  { theoremName := "ProGpuLean.Shaders.segLenSq_zero_iff"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Compute/Shaders/Wavefront.wgsl"
    sourceLines := "L260-L265"
    summary     := "Wavefront segment squared length is zero iff endpoints coincide (exact zero-div precondition)." },
  { theoremName := "ProGpuLean.Shaders.opentype_glyphState_pack_roundtrip"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L216-L243"
    summary     := "OpenTypeShaping GlyphState 3-field ligature/multiple bitfield packing is a lossless 32-bit bijection." },
  { theoremName := "ProGpuLean.Shaders.hangul_compose_decompose_roundtrip"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L1771-L1789"
    summary     := "OpenTypeShaping Hangul algorithmic composition/decomposition is a bijection on 19x21x28 = 11172 syllables." },
  { theoremName := "ProGpuLean.Shaders.opentype_minstd_u32_overflow_bug"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L3252-L3255"
    summary     := "Bug witness: (state * 48271u) % 2147483647u overflows u32 and diverges from true MINSTD." },
  { theoremName := "ProGpuLean.Shaders.minstdSchrage_no_u32_overflow"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L3252-L3255"
    summary     := "Schrage's 32-bit MINSTD intermediates (48271*(s%44488) and 3399*(s/44488)) stay strictly < 2^31-1." },
  { theoremName := "ProGpuLean.Shaders.minstdSchrage_exact"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L3252-L3255"
    summary     := "Schrage's 32-bit MINSTD method equals exact mathematical (s * 48271) mod (2^31 - 1) for all 1 <= s < m." },
  { theoremName := "ProGpuLean.Text.lookup_plan_preserves_required"
    subsystem   := "Text/Compute"
    sourceFile  := "src/ProGPU.Compute/GpuOpenTypeLookupPlanCompiler.cs"
    sourceLines := "L233-L285"
    summary     := "Merging shared lookup indices in GpuOpenTypeLookupPlanCompiler preserves LangSys required=true status." },
  { theoremName := "ProGpuLean.Text.lookup_plan_preserves_global"
    subsystem   := "Text/Compute"
    sourceFile  := "src/ProGPU.Compute/GpuOpenTypeLookupPlanCompiler.cs"
    sourceLines := "L270-L285"
    summary     := "Merging shared lookup indices preserves global feature scope against ranged feature overwrites." },
  { theoremName := "ProGpuLean.Text.ivd_null_offset_rejected"
    subsystem   := "Text/Compute"
    sourceFile  := "src/ProGPU.Compute/GpuOpenTypeShapingPlan.cs"
    sourceLines := "L246-L268"
    summary     := "ItemVariationStore NULL ItemVariationData offset (0) is rejected before reading inner delta rows." },
  { theoremName := "ProGpuLean.Geometry.path_bool_step_in_bounds"
    subsystem   := "Geometry/PathBool"
    sourceFile  := "src/ProGPU.Rust/src/path/program.rs"
    sourceLines := "L1-L120"
    summary     := "Validated Path Boolean RPN stack steps remain strictly within [1, 16] without underflow/overflow." },
  { theoremName := "ProGpuLean.Geometry.align16_multiple_and_ge"
    subsystem   := "Geometry/HitTest"
    sourceFile  := "src/ProGPU.Rust/src/mask/clip.rs"
    sourceLines := "L1-L60"
    summary     := "16-byte page alignment always rounds upward to a multiple of 16." }
]

end ProGpuLean.Registry
