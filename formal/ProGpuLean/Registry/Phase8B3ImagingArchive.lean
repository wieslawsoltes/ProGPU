import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase8B3ImagingArchive : List LawEntry := [
  { theoremName := "ProGpuLean.Image.Root.image_atlas_transform_anchor_maps_to_translation"
    subsystem   := "Rust Image"
    sourceFile  := "src/ProGPU.Rust/src/image/atlas.rs"
    sourceLines := "L17-L100"
    summary     := "ImageAtlasTransform anchored similarity transform maps anchor identically to target translation with non-negative determinant c^2+s^2 >= 0." },
  { theoremName := "ProGpuLean.Image.Encoded.rle_even_word_pad_and_bottom_up_flip_involution"
    subsystem   := "Rust Image"
    sourceFile  := "src/ProGPU.Rust/src/image/encoded/rle.rs"
    sourceLines := "L64-L106"
    summary     := "RLE4/RLE8 absolute-mode word padding is even and bounded in [bytes, bytes+1]; bottom-up row flip is an involution on [0, height)." },
  { theoremName := "ProGpuLean.Image.Texture.texture_readback_pitch_256_aligned_and_covers_rows"
    subsystem   := "Rust Image"
    sourceFile  := "src/ProGPU.Rust/src/image/texture/readback.rs"
    sourceLines := "L251-L260"
    summary     := "WebGPU RGBA8 readback row pitch is 256B-aligned in [4*w, 4*w+256) and total size covers width*4*height." },
  { theoremName := "ProGpuLean.Image.ColorFilter.color_filter_plan_dag_step_bounds_and_lerp_idem"
    subsystem   := "Rust Image"
    sourceFile  := "src/ProGPU.Rust/src/image/color_filter/plan.rs"
    sourceLines := "L50-L141"
    summary     := "ColorFilterPlan validates 1 <= max_steps <= u32::MAX, produces strictly topological step indices, and short-circuits Lerp(a,a)=a." },
  { theoremName := "ProGpuLean.Image.Surface.surface_premul_unpremul_u8_bounds_and_endpoints"
    subsystem   := "Rust Image"
    sourceFile  := "src/ProGPU.Rust/src/image/surface/pixels.rs"
    sourceLines := "L10-L48"
    summary     := "Surface integer premultiply (c*a+127)/255 stays <= min(c,a) with exact 0/255 endpoints, and unpremultiply stays <= 255." },
  { theoremName := "ProGpuLean.PictureArchive.Interaction.hit_node_repr_c_size_32_align16"
    subsystem   := "Picture Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/interaction/index.rs"
    sourceLines := "L5-L21"
    summary     := "PictureArchive HitNode #[repr(C)] layout sums 2*8B bounds + 4*4B indices = 32 bytes (16B-aligned)." },
  { theoremName := "ProGpuLean.PictureArchive.StaticDxf.static_dxf_clip_intersect_nonneg_and_idempotent"
    subsystem   := "Picture Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/static_dxf/clip.rs"
    sourceLines := "L31-L47"
    summary     := "Static DXF clip rectangle intersection yields non-negative extents, stays contained in both rects, and is idempotent." },
  { theoremName := "ProGpuLean.PictureArchive.Replay.coverage_scopes_push_pop_roundtrip_and_empty_iff"
    subsystem   := "Picture Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/replay/scopes.rs"
    sourceLines := "L5-L63"
    summary     := "CoverageScopes matched push/pop pairs restore exact clip and mask depths, and is_empty holds iff all three counters are zero." },
  { theoremName := "ProGpuLean.PictureArchive.GeometryDraw.direct_rounded_segment_count_clamped_8_to_128"
    subsystem   := "Picture Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/geometry_draw/rounded.rs"
    sourceLines := "L80-L99"
    summary     := "DirectRoundedPath::segment_count clamps corner arc tessellation strictly into [8, 128] across all branches." },
  { theoremName := "ProGpuLean.PictureArchive.StaticHatch.static_hatch_5_bindings_align16_sum_560"
    subsystem   := "Picture Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/static_hatch/gpu/pipeline.rs"
    sourceLines := "L35-L44"
    summary     := "Static hatch pipeline defines 5 consecutive bindings with positive 16B-aligned minimum sizes summing to 560 bytes." },
  { theoremName := "ProGpuLean.PictureArchive.Recorder.recorder_material_rect_cmd_count_in_1_or_2"
    subsystem   := "Picture Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/recorder/materials.rs"
    sourceLines := "L73-L108"
    summary     := "ArchiveRecorder::material_rectangle emits 2 commands iff intercepted && hasPen, else 1 command, always in {1,2}." },
  { theoremName := "ProGpuLean.Compat.SkiaSharpProperties.skiasharp_rsa1024_public_key_blob_160b"
    subsystem   := "SkiaSharp Compat"
    sourceFile  := "src/SkiaSharp/Properties/AssemblyInfo.cs"
    sourceLines := "L3-L9"
    summary     := "SkiaSharp InternalsVisibleTo RSA-1024 strong-name PublicKey blob sums 12B header + 20B RSAPUBKEY + 128B modulus = 160 bytes (320 hex chars)." }
]

end ProGpuLean.Registry
