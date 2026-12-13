import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsImagingArchive : List LawEntry := [
  { theoremName := "ProGpuLean.Imaging.zlib_standard_headers_valid"
    subsystem   := "Imaging/Compression"
    sourceFile  := "src/ProGPU.Native/src/Compression/progpu_native_zlib.cpp"
    sourceLines := "L1-L90"
    summary     := "RFC 1950 Zlib header validator accepts standard 0x789C/0x7801 and rejects FDICT and CINFO > 7." },
  { theoremName := "ProGpuLean.Imaging.adler32_step_in_bounds"
    subsystem   := "Imaging/Compression"
    sourceFile  := "src/ProGPU.Native/src/Compression/progpu_native_zlib.cpp"
    sourceLines := "L1-L90"
    summary     := "Adler-32 update keeps both accumulators strictly below prime modulus 65521." },
  { theoremName := "ProGpuLean.Imaging.deflate_empty_distance_admitted_for_literals"
    subsystem   := "Imaging/Compression"
    sourceFile  := "src/ProGPU.Rust/src/image/png/deflate.rs"
    sourceLines := "L80-L90"
    summary     := "RFC 1951 §3.2.7 literal-only dynamic DEFLATE blocks with HDIST=0 (distance lengths [0]) are admitted." },
  { theoremName := "ProGpuLean.Imaging.png_adam7_total_pixels_exact"
    subsystem   := "Imaging/PNG"
    sourceFile  := "src/ProGPU.Rust/src/image/png/layout.rs"
    sourceLines := "L1-L90"
    summary     := "Sum of pixels across all 7 PNG Adam7 interlacing passes equals w * h for every arbitrary (w, h)." },
  { theoremName := "ProGpuLean.Imaging.png_paeth_selects_input"
    subsystem   := "Imaging/PNG"
    sourceFile  := "src/ProGPU.Rust/src/image/png/filter.rs"
    sourceLines := "L1-L80"
    summary     := "RFC 2083 PNG Paeth predictor always returns one of its three byte neighbors {a, b, c}." },
  { theoremName := "ProGpuLean.Imaging.gif_lzw_min_code_size_invariant"
    subsystem   := "Imaging/GIF"
    sourceFile  := "src/ProGPU.Rust/src/image/native_codec/raster_decode/gif.rs"
    sourceLines := "L50-L185"
    summary     := "GIF89a LZW min_code_size in [2, 8] guarantees next_code < 2^width on init; min_code_size=1 breaks growth." },
  { theoremName := "ProGpuLean.Imaging.premul_fast_exact_and_bounded"
    subsystem   := "Imaging/Raster"
    sourceFile  := "src/ProGPU.Rust/src/image/raster/color.rs"
    sourceLines := "L1-L90"
    summary     := "Exhaustive 256x256 proof: SIMD premul equals exact (v*a + 127)/255 and always satisfies rgb <= alpha." },
  { theoremName := "ProGpuLean.Imaging.premul_bicubic_clamp_preserves_invariant"
    subsystem   := "Imaging/Raster"
    sourceFile  := "src/ProGPU.Rust/src/image/raster/resize.rs"
    sourceLines := "L220-L250"
    summary     := "Clamping bicubic premultiplied resize channels to [0, alpha] enforces rgb <= alpha." },
  { theoremName := "ProGpuLean.Imaging.raster_byte_count_le_padded"
    subsystem   := "Imaging/Raster"
    sourceFile  := "src/ProGPU.Rust/src/image/raster/info.rs"
    sourceLines := "L1-L90"
    summary     := "Unpadded-last-row raster byte size never exceeds full h * row_bytes padded allocation." },
  { theoremName := "ProGpuLean.Imaging.icc_parametric_type2_continuity"
    subsystem   := "Imaging/ColorSpace"
    sourceFile  := "src/ProGPU.Rust/src/image/color_space/icc.rs"
    sourceLines := "L215-L235"
    summary     := "ICC v4 Parametric Curve Type 2 continuity at knot d = -b/a holds iff power-branch offset e = f." },
  { theoremName := "ProGpuLean.Imaging.d3d9_reg_type_standard_vectors"
    subsystem   := "Imaging/ShaderEffect"
    sourceFile  := "src/ProGPU.Rust/src/shader_effect/bytecode.rs"
    sourceLines := "L1-L120"
    summary     := "D3D9 pixel-shader register type bit decoding matches temp/const/texcoord/color-out/sampler tokens." },
  { theoremName := "ProGpuLean.Imaging.d3d9_bytecode_len_valid"
    subsystem   := "Imaging/ShaderEffect"
    sourceFile  := "src/ProGPU.Rust/src/shader_effect/bytecode.rs"
    sourceLines := "L1-L90"
    summary     := "Validated D3D9 bytecode length in [8, 65536] mod 4 yields [2, 16384] DWORD tokens." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_skia_compat_forwards_complete_and_unique"
    subsystem   := "Compat/Avalonia"
    sourceFile  := "src/ProGPU.Avalonia.Skia.BinaryCompatibility/TypeForwards.cs"
    sourceLines := "L3-L5"
    summary     := "Avalonia Skia binary-compatibility shim forwards all 3 distinct lease interfaces." },
  { theoremName := "ProGpuLean.DirectManaged.skiasharp_hex_nibble_expand_exact_8bit"
    subsystem   := "Compat/SkiaSharp"
    sourceFile  := "src/SkiaSharp/SKColor.cs"
    sourceLines := "L109-L157"
    summary     := "SKColor short hex nibble expansion n*17 equals (n<<4)|n and stays <= 255." },
  { theoremName := "ProGpuLean.DirectManaged.skiasharp_nibble_sign_guard_iff"
    subsystem   := "Compat/SkiaSharp"
    sourceFile  := "src/SkiaSharp/SKColor.cs"
    sourceLines := "L109-L128"
    summary     := "SKColor bitwise-OR negative check accepts nibbles iff all 4 channels are non-negative." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_image_png_paeth_range_and_roundtrip"
    subsystem   := "Native/Image"
    sourceFile  := "src/ProGPU.Native/src/Image/progpu_native_png_filter.cpp"
    sourceLines := "L11-L79"
    summary     := "Native PNG Paeth predictor stays in [0,255] without int overflow and unfilters mod 256 losslessly." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_image_effect_quat_row0_norm_sq"
    subsystem   := "Rust/ImageEffect"
    sourceFile  := "src/ProGPU.Rust/src/image_effect/managed.rs"
    sourceLines := "L40-L58"
    summary     := "Spherical-projection quaternion-to-rotation row-0 preserves SO(3) squared norm s^2." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_image_filter_morphology_taps_bounded"
    subsystem   := "Rust/ImageFilter"
    sourceFile  := "src/ProGPU.Rust/src/image_filter/parameters.rs"
    sourceLines := "L10-L35"
    summary     := "MorphologyParams admits only unit axis directions with radius <= 128 (tap count 1..=257)." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_picture_archive_nullable_count_roundtrip"
    subsystem   := "Rust/PictureArchive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/io.rs"
    sourceLines := "L52-L61"
    summary     := "PictureArchive nullable count encoding (None=-1, Some(n)=n) round-trips losslessly." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_runtime_effect_uniform_size_aligned4_and_bounded"
    subsystem   := "Rust/RuntimeEffect"
    sourceFile  := "src/ProGPU.Rust/src/runtime_effect/bindings.rs"
    sourceLines := "L37-L57"
    summary     := "RuntimeUniformValue::size is 4-byte aligned and bounded by i32::MAX." }
]

end ProGpuLean.Registry
