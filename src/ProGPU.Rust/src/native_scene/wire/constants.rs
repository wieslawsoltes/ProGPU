//! Exact original numeric header inventory; no native ABI pointers are admitted.
/// Version of the original native ProGPU ABI.
pub const ABI_VERSION: u32 = 5;
/// Provider identifier for the pinned wgpu-native ABI.
pub const BACKEND_ABI_WGPU_NATIVE_2024_05: u32 = 1;
/// Provider identifier for the original Dawn WebScene ABI.
pub const BACKEND_ABI_DAWN_WEBSCENE_2026_07: u32 = 2;
/// Provider identifier for the browser WebGPU ABI.
pub const BACKEND_ABI_BROWSER_WEBGPU_2025_10: u32 = 3;
/// Provider identifier for the native DirectX 12 (PC Agility SDK / Xbox d3d12_x) RHI ABI.
pub const BACKEND_ABI_D3D12_2026_12: u32 = 4;
/// Provider identifier for the native Vulkan external command-buffer RHI ABI.
pub const BACKEND_ABI_VULKAN_2026_12: u32 = 5;
/// Provider identifier for the native Metal external command-buffer RHI ABI.
pub const BACKEND_ABI_METAL_2026_12: u32 = 6;
/// Provider identifier for the NDA-free Closed-Console Partner Custom RHI SPI.
pub const BACKEND_ABI_CUSTOM_SPI_2026_12: u32 = 7;
/// Adapter ABI version for `progpu_native_dx12.h`.
pub const DX12_ADAPTER_ABI_VERSION: u32 = 1;
/// Adapter ABI version for `progpu_native_rhi_interop.h`.
pub const RHI_INTEROP_ABI_VERSION: u32 = 1;
/// Closed-console partner custom RHI SPI version.
pub const RHI_CUSTOM_SPI_VERSION: u32 = 1;
/// Capability bitmask for native DirectX 12 execution.
pub const CAPABILITY_D3D12_NATIVE: u64 = 1u64 << 55;
/// Capability bitmask for inline host engine command-list / command-buffer injection.
pub const CAPABILITY_EXTERNAL_COMMAND_LIST: u64 = 1u64 << 56;
/// Capability bitmask for Xbox Series X|S `d3d12_x` / `PresentX` shim support.
pub const CAPABILITY_XBOX_GDKX_SHIM: u64 = 1u64 << 57;
/// Capability bitmask for VRAM memory budget governance and suspend trimming.
pub const CAPABILITY_MEMORY_BUDGET_GOVERNANCE: u64 = 1u64 << 58;
/// Capability bitmask for zero-allocation steady-state frame ring mode.
pub const CAPABILITY_ZERO_ALLOC_FRAME_MODE: u64 = 1u64 << 59;
/// Capability bitmask for closed-console partner custom RHI SPI support.
pub const CAPABILITY_CUSTOM_RHI_SPI: u64 = 1u64 << 60;
/// Profiler backend constant: disabled.
pub const PROFILER_NONE: u32 = 0;
/// Profiler backend constant: PIX for Windows / Xbox.
pub const PROFILER_PIX: u32 = 1;
/// Profiler backend constant: RenderDoc.
pub const PROFILER_RENDERDOC: u32 = 2;
/// Profiler backend constant: Tracy.
pub const PROFILER_TRACY: u32 = 3;
/// Profiler backend constant: custom host callback.
pub const PROFILER_CUSTOM: u32 = 4;
/// Magic word at the beginning of a native scene stream.
pub const SCENE_STREAM_MAGIC: u32 = 827541328;
/// Version in the canonical scene stream header.
pub const SCENE_STREAM_VERSION: u32 = 1;
/// Header marker identifying the little-endian wire representation.
pub const SCENE_STREAM_ENDIAN_MARKER: u32 = 16909060;
/// Wire admission limit for stack depth.
pub const SCENE_MAX_STACK_DEPTH: u32 = 64;
/// Wire admission limit for stream bytes.
pub const SCENE_MAX_STREAM_BYTES: u32 = 536870912;
/// Wire admission limit for commands.
pub const SCENE_MAX_COMMANDS: u32 = 1048576;
/// Wire admission limit for resources.
pub const SCENE_MAX_RESOURCES: u32 = 1048576;
/// Wire admission limit for materialized layers.
pub const SCENE_MAX_MATERIALIZED_LAYERS: u32 = 16;
/// Wire admission limit for picture mask depth.
pub const SCENE_MAX_PICTURE_MASK_DEPTH: u32 = 16;
/// Wire admission limit for layer bytes.
pub const SCENE_MAX_LAYER_BYTES: u32 = 268435456;
/// Wire admission limit for brushes.
pub const SCENE_MAX_BRUSHES: u32 = 1048576;
/// Wire admission limit for gradient stops.
pub const SCENE_MAX_GRADIENT_STOPS: u32 = 65536;
/// Wire admission limit for guidelines per axis.
pub const SCENE_MAX_GUIDELINES_PER_AXIS: u32 = 65535;
/// Wire admission limit for draw brush indices.
pub const SCENE_MAX_DRAW_BRUSH_INDICES: u32 = 1048576;
/// Wire admission limit for image patches.
pub const SCENE_MAX_IMAGE_PATCHES: u32 = 65536;
/// Wire admission limit for text styles.
pub const SCENE_MAX_TEXT_STYLES: u32 = 1048576;
/// Sentinel for an absent optional index in a scene record.
pub const SCENE_NO_INDEX: u32 = 4294967295;
/// Record flag that requires the reader to recognize and admit the record.
pub const SCENE_RECORD_REQUIRED: u32 = 1;
/// Glyph resource flag for a separate text style index per glyph.
pub const SCENE_GLYPH_STYLED: u32 = 2;
/// Glyph resource flag for associated color bitmap records.
pub const SCENE_COLOR_GLYPH_BITMAPS: u32 = 4;
/// Image resource flag for an explicitly provided texture owner.
pub const SCENE_EXTERNAL_IMAGE: u32 = 8;
/// Image resource flag for BGRA8 storage order.
pub const SCENE_IMAGE_BGRA8: u32 = 16;
/// Image resource flag for one-channel R8 storage.
pub const SCENE_IMAGE_R8: u32 = 32;
/// Image resource flag for an owned nested-picture source.
pub const SCENE_IMAGE_PICTURE: u32 = 64;
/// Glyph resource flag for explicit immutable outline keys.
pub const SCENE_GLYPH_OUTLINE_KEYS: u32 = 128;
/// Styled glyph run command flag for 12-byte compact positioned glyph records.
pub const SCENE_GLYPH_COMPACT: u32 = 256;
/// Picture-image flag admitting the original presentation policy.
pub const SCENE_PICTURE_IMAGE_PRESENTATION: u32 = 1;
/// Picture-mask flag for the retained source extent.
pub const SCENE_PICTURE_MASK_SOURCE_EXTENT: u32 = 1;
/// Metrics flag reporting reuse of the recorded scene generation.
pub const SCENE_METRICS_SNAPSHOT_REUSED: u32 = 1;
/// Resource kind for analytic batch payloads.
pub const SCENE_RESOURCE_ANALYTIC_BATCH: u32 = 1;
/// Resource kind for path batch payloads.
pub const SCENE_RESOURCE_PATH_BATCH: u32 = 2;
/// Resource kind for glyph run payloads.
pub const SCENE_RESOURCE_GLYPH_RUN: u32 = 3;
/// Resource kind for image payloads.
pub const SCENE_RESOURCE_IMAGE: u32 = 4;
/// Resource kind for state payloads.
pub const SCENE_RESOURCE_STATE: u32 = 5;
/// Bit mask for the resource layer field in the scene descriptor.
pub const SCENE_RESOURCE_LAYER_MASK: u32 = 6;
/// Resource kind for effect chain payloads.
pub const SCENE_RESOURCE_EFFECT_CHAIN: u32 = 7;
/// Resource kind for brush table payloads.
pub const SCENE_RESOURCE_BRUSH_TABLE: u32 = 8;
/// Resource kind for text style table payloads.
pub const SCENE_RESOURCE_TEXT_STYLE_TABLE: u32 = 9;
/// Resource kind for geometry batch payloads.
pub const SCENE_RESOURCE_GEOMETRY_BATCH: u32 = 10;
/// Resource kind for point batch payloads.
pub const SCENE_RESOURCE_POINT_BATCH: u32 = 11;
/// Resource kind for vertex mesh payloads.
pub const SCENE_RESOURCE_VERTEX_MESH: u32 = 12;
/// Resource kind for stroke batch payloads.
pub const SCENE_RESOURCE_STROKE_BATCH: u32 = 13;
/// Resource kind for line 3D batch payloads.
pub const SCENE_RESOURCE_LINE_3D_BATCH: u32 = 14;
/// Resource kind for mesh 3D batch payloads.
pub const SCENE_RESOURCE_MESH_3D_BATCH: u32 = 15;
/// Resource kind for hit test index payloads.
pub const SCENE_RESOURCE_HIT_TEST_INDEX: u32 = 16;
/// Resource kind for guideline set payloads.
pub const SCENE_RESOURCE_GUIDELINE_SET: u32 = 17;
/// Resource kind for tile composite payloads.
pub const SCENE_RESOURCE_TILE_COMPOSITE: u32 = 18;
/// Resource kind for WPF shader effect payloads.
pub const SCENE_RESOURCE_WPF_SHADER_EFFECT: u32 = 19;
/// Resource kind for 3x3 projective homography composite payloads.
pub const SCENE_RESOURCE_PERSPECTIVE_COMPOSITE: u32 = 20;
/// Native text coverage mode for grayscale output.
pub const SCENE_TEXT_GRAYSCALE: u32 = 0;
/// Native text coverage mode for aliased output.
pub const SCENE_TEXT_ALIASED: u32 = 1;
/// Native text coverage mode for ClearType output.
pub const SCENE_TEXT_CLEARTYPE: u32 = 2;
/// Brush table kind for solid sampling.
pub const SCENE_BRUSH_SOLID: u32 = 0;
/// Brush table kind for linear gradient sampling.
pub const SCENE_BRUSH_LINEAR_GRADIENT: u32 = 1;
/// Brush table kind for radial gradient sampling.
pub const SCENE_BRUSH_RADIAL_GRADIENT: u32 = 2;
/// Brush table kind for hatch pattern sampling.
pub const SCENE_BRUSH_HATCH_PATTERN: u32 = 3;
/// Brush table kind for cross hatch sampling.
pub const SCENE_BRUSH_CROSS_HATCH: u32 = 4;
/// Brush table kind for two point conical gradient sampling.
pub const SCENE_BRUSH_TWO_POINT_CONICAL_GRADIENT: u32 = 5;
/// Brush table kind for sweep gradient sampling.
pub const SCENE_BRUSH_SWEEP_GRADIENT: u32 = 6;
/// Brush table kind for perlin noise sampling.
pub const SCENE_BRUSH_PERLIN_NOISE: u32 = 7;
/// Brush table kind for hatch pattern set sampling.
pub const SCENE_BRUSH_HATCH_PATTERN_SET: u32 = 8;
/// Brush table kind for tile pattern sampling.
pub const SCENE_BRUSH_TILE_PATTERN: u32 = 9;
/// Brush table kind for path gradient sampling.
pub const SCENE_BRUSH_PATH_GRADIENT: u32 = 10;
/// Fixed Perlin gradient and permutation table length.
pub const SCENE_PERLIN_TABLE_RECORDS: u32 = 512;
/// Wire admission limit for perlin octaves.
pub const SCENE_MAX_PERLIN_OCTAVES: u32 = 255;
/// Wire admission limit for path gradient boundary points.
pub const SCENE_MAX_PATH_GRADIENT_BOUNDARY_POINTS: u32 = 128;
/// Fixed number of records in each hatch pattern family.
pub const SCENE_HATCH_PATTERN_RECORDS_PER_FAMILY: u32 = 4;
/// Maximum explicit dash entries per hatch pattern.
pub const SCENE_HATCH_PATTERN_MAX_DASHES: u32 = 6;
/// Gradient spread method for pad addressing.
pub const SCENE_GRADIENT_PAD: u32 = 0;
/// Gradient spread method for reflect addressing.
pub const SCENE_GRADIENT_REFLECT: u32 = 1;
/// Gradient spread method for repeat addressing.
pub const SCENE_GRADIENT_REPEAT: u32 = 2;
/// Gradient spread method for decal addressing.
pub const SCENE_GRADIENT_DECAL: u32 = 3;
/// Gradient spread method for pad unit interval addressing.
pub const SCENE_GRADIENT_PAD_UNIT_INTERVAL: u32 = 4;
/// Selects the base spread method from the packed gradient flags.
pub const SCENE_GRADIENT_SPREAD_MASK: u32 = 1073741823;
/// Gradient flag selecting explicit outside pad colors.
pub const SCENE_GRADIENT_PAD_OUTSIDE_COLORS: u32 = 1073741824;
/// Conical gradient flag for an explicit outside color.
pub const SCENE_GRADIENT_CONICAL_OUTSIDE_COLOR: u32 = 2147483648;
/// Gradient stop interpolation in sRGB.
pub const SCENE_GRADIENT_INTERPOLATE_SRGB: u32 = 0;
/// Gradient stop interpolation in scRGB.
pub const SCENE_GRADIENT_INTERPOLATE_SCRGB: u32 = 1;
/// Layer mask payload kind for rounded rectangle coverage.
pub const SCENE_LAYER_MASK_ROUNDED_RECTANGLE: u32 = 1;
/// Layer mask payload kind for coverage bitmap coverage.
pub const SCENE_LAYER_MASK_COVERAGE_BITMAP: u32 = 2;
/// Layer mask payload kind for analytic chain coverage.
pub const SCENE_LAYER_MASK_ANALYTIC_CHAIN: u32 = 3;
/// Layer mask payload kind for vector clip chain coverage.
pub const SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN: u32 = 4;
/// Layer mask payload kind for brush coverage.
pub const SCENE_LAYER_MASK_BRUSH: u32 = 5;
/// Layer mask payload kind for composite coverage.
pub const SCENE_LAYER_MASK_COMPOSITE: u32 = 6;
/// Layer mask payload kind for geometry coverage.
pub const SCENE_LAYER_MASK_GEOMETRY: u32 = 7;
/// Layer mask payload kind for picture coverage.
pub const SCENE_LAYER_MASK_PICTURE: u32 = 8;
/// Wire admission limit for analytic masks.
pub const SCENE_MAX_ANALYTIC_MASKS: u32 = 4;
/// Mask flag selecting exact pixel overlap with unrounded axis-aligned edges.
pub const SCENE_LAYER_MASK_AXIS_CLIP_AREA: u32 = 1;
/// Scene command tag for save.
pub const SCENE_COMMAND_SAVE: u32 = 1;
/// Scene command tag for restore.
pub const SCENE_COMMAND_RESTORE: u32 = 2;
/// Scene command tag for push layer.
pub const SCENE_COMMAND_PUSH_LAYER: u32 = 3;
/// Scene command tag for pop layer.
pub const SCENE_COMMAND_POP_LAYER: u32 = 4;
/// Scene command tag for clear target.
pub const SCENE_COMMAND_CLEAR_TARGET: u32 = 5;
/// Scene command tag for draw analytic.
pub const SCENE_COMMAND_DRAW_ANALYTIC: u32 = 16;
/// Scene command tag for draw path.
pub const SCENE_COMMAND_DRAW_PATH: u32 = 17;
/// Scene command tag for draw glyph run.
pub const SCENE_COMMAND_DRAW_GLYPH_RUN: u32 = 18;
/// Scene command tag for draw image.
pub const SCENE_COMMAND_DRAW_IMAGE: u32 = 19;
/// Scene command tag for draw geometry.
pub const SCENE_COMMAND_DRAW_GEOMETRY: u32 = 20;
/// Scene command tag for draw point batch.
pub const SCENE_COMMAND_DRAW_POINT_BATCH: u32 = 21;
/// Scene command tag for draw vertex mesh.
pub const SCENE_COMMAND_DRAW_VERTEX_MESH: u32 = 22;
/// Scene command tag for draw stroke batch.
pub const SCENE_COMMAND_DRAW_STROKE_BATCH: u32 = 23;
/// Scene command tag for draw line 3D batch.
pub const SCENE_COMMAND_DRAW_LINE_3D_BATCH: u32 = 24;
/// Scene command tag for draw mesh 3D batch.
pub const SCENE_COMMAND_DRAW_MESH_3D_BATCH: u32 = 25;
/// Scene command tag for draw painted glyph run.
pub const SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN: u32 = 26;
/// Scene command tag for draw rgb glyph run.
pub const SCENE_COMMAND_DRAW_RGB_GLYPH_RUN: u32 = 27;
/// Scene command tag for draw source coverage.
pub const SCENE_COMMAND_DRAW_SOURCE_COVERAGE: u32 = 28;
/// Scene command tag for draw source path.
pub const SCENE_COMMAND_DRAW_SOURCE_PATH: u32 = 29;
/// Validation result identifying none.
pub const SCENE_VALIDATION_NONE: u32 = 0;
/// Validation result identifying header.
pub const SCENE_VALIDATION_HEADER: u32 = 1;
/// Validation result identifying range.
pub const SCENE_VALIDATION_RANGE: u32 = 2;
/// Validation result identifying record.
pub const SCENE_VALIDATION_RECORD: u32 = 3;
/// Validation result identifying ID.
pub const SCENE_VALIDATION_ID: u32 = 4;
/// Validation result identifying stack.
pub const SCENE_VALIDATION_STACK: u32 = 5;
/// Validation result identifying value.
pub const SCENE_VALIDATION_VALUE: u32 = 6;
/// Validation result identifying generation.
pub const SCENE_VALIDATION_GENERATION: u32 = 7;
/// Validation result identifying unsupported.
pub const SCENE_VALIDATION_UNSUPPORTED: u32 = 8;
/// Direct draw-state flag indicating an explicit clip rectangle.
pub const DRAW_STATE_CLIP_RECT: u32 = 1;
/// Retained draw-state flag indicating an explicit clip rectangle.
pub const SCENE_STATE_CLIP_RECT: u32 = 1;
/// Retained draw-state flag indicating a mask resource reference.
pub const SCENE_STATE_MASK: u32 = 2;
/// Retained draw-state flag selecting a source guideline set.
pub const SCENE_STATE_GUIDELINE_SET: u32 = 4;
/// Evaluates the explicit clip using binary pixel-center coverage.
pub const SCENE_STATE_CLIP_PIXEL_CENTERS: u32 = 8;
/// Native guideline flag for composite only.
pub const SCENE_GUIDELINE_COMPOSITE_ONLY: u32 = 1;
/// Native guideline flag for per point.
pub const SCENE_GUIDELINE_PER_POINT: u32 = 2;
/// Native guideline flag for explicit offsets.
pub const SCENE_GUIDELINE_EXPLICIT_OFFSETS: u32 = 4;
/// Image draw option for color matrix.
pub const SCENE_IMAGE_COLOR_MATRIX: u32 = 1;
/// Image draw option for effect.
pub const SCENE_IMAGE_EFFECT: u32 = 2;
/// Image draw option for snap to pixels.
pub const SCENE_IMAGE_SNAP_TO_PIXELS: u32 = 4;
/// Image draw option for source premultiplied.
pub const SCENE_IMAGE_SOURCE_PREMULTIPLIED: u32 = 8;
/// Image patch paint source selecting batch.
pub const SCENE_IMAGE_PATCH_BATCH: u32 = 16;
/// Bit position of the image address u field in the scene descriptor.
pub const SCENE_IMAGE_ADDRESS_U_SHIFT: u32 = 5;
/// Bit mask for the image address u field in the scene descriptor.
pub const SCENE_IMAGE_ADDRESS_U_MASK: u32 = 96;
/// Bit position of the image address v field in the scene descriptor.
pub const SCENE_IMAGE_ADDRESS_V_SHIFT: u32 = 7;
/// Bit mask for the image address v field in the scene descriptor.
pub const SCENE_IMAGE_ADDRESS_V_MASK: u32 = 384;
/// Image draw option for extended source rect.
pub const SCENE_IMAGE_EXTENDED_SOURCE_RECT: u32 = 512;
/// Image draw option for source alpha ignore.
pub const SCENE_IMAGE_SOURCE_ALPHA_IGNORE: u32 = 1024;
/// Image edge address mode for clamp sampling.
pub const IMAGE_ADDRESS_CLAMP: u32 = 0;
/// Image edge address mode for repeat sampling.
pub const IMAGE_ADDRESS_REPEAT: u32 = 1;
/// Image edge address mode for mirror repeat sampling.
pub const IMAGE_ADDRESS_MIRROR_REPEAT: u32 = 2;
/// Image draw option for color matrix luminance to alpha.
pub const SCENE_IMAGE_COLOR_MATRIX_LUMINANCE_TO_ALPHA: u32 = 1;
/// Point batch flag enabling edge aliased.
pub const POINT_BATCH_EDGE_ALIASED: u32 = 1;
/// Point batch flag enabling round.
pub const POINT_BATCH_ROUND: u32 = 2;
/// Point batch flag enabling hairline.
pub const POINT_BATCH_HAIRLINE: u32 = 4;
/// Point batch flag enabling fixed device radius.
pub const POINT_BATCH_FIXED_DEVICE_RADIUS: u32 = 8;
/// Vertex mesh descriptor value for triangles.
pub const VERTEX_MESH_TRIANGLES: u32 = 0;
/// Vertex mesh descriptor value for triangle strip.
pub const VERTEX_MESH_TRIANGLE_STRIP: u32 = 1;
/// Vertex mesh descriptor value for triangle fan.
pub const VERTEX_MESH_TRIANGLE_FAN: u32 = 2;
/// Vertex mesh descriptor value for edge aliased.
pub const VERTEX_MESH_EDGE_ALIASED: u32 = 1;
/// Retained layer flag for bounds.
pub const SCENE_LAYER_BOUNDS: u32 = 1;
/// Retained layer flag for backdrop.
pub const SCENE_LAYER_BACKDROP: u32 = 2;
/// Retained layer flag for force isolation.
pub const SCENE_LAYER_FORCE_ISOLATION: u32 = 4;
/// Retained layer flag for cache content.
pub const SCENE_LAYER_CACHE_CONTENT: u32 = 8;
/// Retained layer flag for cache local space.
pub const SCENE_LAYER_CACHE_LOCAL_SPACE: u32 = 16;
/// Retained layer flag for cache nearest.
pub const SCENE_LAYER_CACHE_NEAREST: u32 = 32;
/// Retained layer flag for cache Fant.
pub const SCENE_LAYER_CACHE_FANT: u32 = 64;
/// Retained layer flag for composite state.
pub const SCENE_LAYER_COMPOSITE_STATE: u32 = 128;
/// Retained layer flag for cache tile.
pub const SCENE_LAYER_CACHE_TILE: u32 = 256;
/// Retained layer flag for cache shared.
pub const SCENE_LAYER_CACHE_SHARED: u32 = 512;
/// Retained layer flag for aliased composite bounds.
pub const SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS: u32 = 1024;
/// Retained layer flag for initialize from background.
pub const SCENE_LAYER_INITIALIZE_FROM_BACKGROUND: u32 = 2048;
/// Retained layer flag for ignore alpha.
pub const SCENE_LAYER_IGNORE_ALPHA: u32 = 4096;
/// Retained layer flag for linear byte opacity.
pub const SCENE_LAYER_LINEAR_BYTE_OPACITY: u32 = 8192;
/// Retained layer flag for 3x3 projective homography composite.
pub const SCENE_LAYER_PERSPECTIVE: u32 = 16384;
/// Image sampling policy using nearest filtering.
pub const IMAGE_SAMPLING_NEAREST: u32 = 0;
/// Image sampling policy using linear filtering.
pub const IMAGE_SAMPLING_LINEAR: u32 = 1;
/// Image sampling policy using cubic filtering.
pub const IMAGE_SAMPLING_CUBIC: u32 = 2;
/// Image sampling policy using linear mipmap filtering.
pub const IMAGE_SAMPLING_LINEAR_MIPMAP: u32 = 3;
/// Image sampling policy using mag linear min linear mip nearest filtering.
pub const IMAGE_SAMPLING_MAG_LINEAR_MIN_LINEAR_MIP_NEAREST: u32 = 4;
/// Image sampling policy using mag linear min nearest mip linear filtering.
pub const IMAGE_SAMPLING_MAG_LINEAR_MIN_NEAREST_MIP_LINEAR: u32 = 5;
/// Image sampling policy using mag linear min nearest mip nearest filtering.
pub const IMAGE_SAMPLING_MAG_LINEAR_MIN_NEAREST_MIP_NEAREST: u32 = 6;
/// Image sampling policy using mag nearest min linear mip linear filtering.
pub const IMAGE_SAMPLING_MAG_NEAREST_MIN_LINEAR_MIP_LINEAR: u32 = 7;
/// Image sampling policy using mag nearest min linear mip nearest filtering.
pub const IMAGE_SAMPLING_MAG_NEAREST_MIN_LINEAR_MIP_NEAREST: u32 = 8;
/// Image sampling policy using mag nearest min nearest mip linear filtering.
pub const IMAGE_SAMPLING_MAG_NEAREST_MIN_NEAREST_MIP_LINEAR: u32 = 9;
/// Image sampling policy using Fant filtering.
pub const IMAGE_SAMPLING_FANT: u32 = 10;
/// Image patch paint source selecting texture.
pub const SCENE_IMAGE_PATCH_TEXTURE: u32 = 0;
/// Image patch paint source selecting fixed color.
pub const SCENE_IMAGE_PATCH_FIXED_COLOR: u32 = 1;
/// Image patch paint source selecting atlas color.
pub const SCENE_IMAGE_PATCH_ATLAS_COLOR: u32 = 2;
/// Native group mask kind for none.
pub const GROUP_MASK_NONE: u32 = 0;
/// Native group mask kind for texture.
pub const GROUP_MASK_TEXTURE: u32 = 1;
/// Native group mask kind for rounded rectangle.
pub const GROUP_MASK_ROUNDED_RECTANGLE: u32 = 2;
/// Native group mask kind for vector clip chain.
pub const GROUP_MASK_VECTOR_CLIP_CHAIN: u32 = 3;
/// Clip operation retaining the intersection with the current coverage.
pub const CLIP_INTERSECT: u32 = 0;
/// Clip operation removing the new coverage from the current clip.
pub const CLIP_DIFFERENCE: u32 = 1;
/// Native group effect kind for none.
pub const GROUP_EFFECT_NONE: u32 = 0;
/// Native group effect kind for gaussian blur.
pub const GROUP_EFFECT_GAUSSIAN_BLUR: u32 = 1;
/// Native group effect kind for drop shadow.
pub const GROUP_EFFECT_DROP_SHADOW: u32 = 2;
/// Native group effect kind for box blur.
pub const GROUP_EFFECT_BOX_BLUR: u32 = 3;
/// Native group effect kind for WPF shader.
pub const GROUP_EFFECT_WPF_SHADER: u32 = 4;
/// Native blend mode for the source over operator.
pub const BLEND_SRC_OVER: u32 = 0;
/// Native blend mode for the source operator.
pub const BLEND_SRC: u32 = 1;
/// Native blend mode for the destination operator.
pub const BLEND_DST: u32 = 2;
/// Native blend mode for the source in operator.
pub const BLEND_SRC_IN: u32 = 3;
/// Native blend mode for the destination in operator.
pub const BLEND_DST_IN: u32 = 4;
/// Native blend mode for the source out operator.
pub const BLEND_SRC_OUT: u32 = 5;
/// Native blend mode for the destination out operator.
pub const BLEND_DST_OUT: u32 = 6;
/// Native blend mode for the source atop operator.
pub const BLEND_SRC_ATOP: u32 = 7;
/// Native blend mode for the destination atop operator.
pub const BLEND_DST_ATOP: u32 = 8;
/// Native blend mode for the xor operator.
pub const BLEND_XOR: u32 = 9;
/// Native blend mode for the destination over operator.
pub const BLEND_DST_OVER: u32 = 10;
/// Native blend mode for the multiply operator.
pub const BLEND_MULTIPLY: u32 = 11;
/// Native blend mode for the screen operator.
pub const BLEND_SCREEN: u32 = 12;
/// Native blend mode for the darken operator.
pub const BLEND_DARKEN: u32 = 13;
/// Native blend mode for the lighten operator.
pub const BLEND_LIGHTEN: u32 = 14;
/// Native blend mode for the exclusion operator.
pub const BLEND_EXCLUSION: u32 = 15;
/// Native blend mode for the plus operator.
pub const BLEND_PLUS: u32 = 16;
/// Native blend mode for the clear operator.
pub const BLEND_CLEAR: u32 = 17;
/// Native blend mode for the overlay operator.
pub const BLEND_OVERLAY: u32 = 18;
/// Native blend mode for the color dodge operator.
pub const BLEND_COLOR_DODGE: u32 = 19;
/// Native blend mode for the color burn operator.
pub const BLEND_COLOR_BURN: u32 = 20;
/// Native blend mode for the hard light operator.
pub const BLEND_HARD_LIGHT: u32 = 21;
/// Native blend mode for the soft light operator.
pub const BLEND_SOFT_LIGHT: u32 = 22;
/// Native blend mode for the difference operator.
pub const BLEND_DIFFERENCE: u32 = 23;
/// Native blend mode for the hue operator.
pub const BLEND_HUE: u32 = 24;
/// Native blend mode for the saturation operator.
pub const BLEND_SATURATION: u32 = 25;
/// Native blend mode for the color operator.
pub const BLEND_COLOR: u32 = 26;
/// Native blend mode for the luminosity operator.
pub const BLEND_LUMINOSITY: u32 = 27;
/// Native blend mode for the modulate operator.
pub const BLEND_MODULATE: u32 = 28;
/// Maximum group effects admitted by the wire format.
pub const MAX_GROUP_EFFECTS: u32 = 8;
/// Texture-mask source format for R8 unorm storage.
pub const MASK_TEXTURE_R8_UNORM: u32 = 1;
/// Texture-mask source format for RGBA8 unorm storage.
pub const MASK_TEXTURE_RGBA8_UNORM: u32 = 2;
/// Texture-mask source format for BGRA8 unorm storage.
pub const MASK_TEXTURE_BGRA8_UNORM: u32 = 3;
/// Image source policy for upload RGBA8.
pub const IMAGE_SOURCE_UPLOAD_RGBA8: u32 = 0;
/// Image source policy for external view.
pub const IMAGE_SOURCE_EXTERNAL_VIEW: u32 = 1;
/// Requests a hash of the actual compiled geometric payload.
pub const GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH: u32 = 1;
/// Requests retention of the compiled geometric payload.
pub const GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD: u32 = 2;
/// Selects staged signed winding for the admitted path frame.
pub const PATH_FRAME_STAGED_SIGNED_WINDING: u32 = 4;
/// Selects staged signed winding for the admitted clip chain.
pub const CLIP_CHAIN_STAGED_SIGNED_WINDING: u32 = 1;
/// Original native function status for success.
pub const STATUS_SUCCESS: u32 = 0;
/// Original native function status for invalid argument.
pub const STATUS_INVALID_ARGUMENT: u32 = 1;
/// Original native function status for unsupported.
pub const STATUS_UNSUPPORTED: u32 = 2;
/// Original native function status for out of memory.
pub const STATUS_OUT_OF_MEMORY: u32 = 3;
/// Original native function status for wrong thread.
pub const STATUS_WRONG_THREAD: u32 = 4;
/// Original native function status for device lost.
pub const STATUS_DEVICE_LOST: u32 = 5;
/// Original native function status for internal error.
pub const STATUS_INTERNAL_ERROR: u32 = 6;
/// Shaping direction for unspecified layout.
pub const TEXT_DIRECTION_UNSPECIFIED: u32 = 0;
/// Shaping direction for left to right layout.
pub const TEXT_DIRECTION_LEFT_TO_RIGHT: u32 = 1;
/// Shaping direction for right to left layout.
pub const TEXT_DIRECTION_RIGHT_TO_LEFT: u32 = 2;
/// Shaping direction for top to bottom layout.
pub const TEXT_DIRECTION_TOP_TO_BOTTOM: u32 = 3;
/// Shaping direction for bottom to top layout.
pub const TEXT_DIRECTION_BOTTOM_TO_TOP: u32 = 4;
/// Shaping cluster policy for monotone graphemes.
pub const TEXT_CLUSTER_MONOTONE_GRAPHEMES: u32 = 0;
/// Shaping cluster policy for monotone characters.
pub const TEXT_CLUSTER_MONOTONE_CHARACTERS: u32 = 1;
/// Shaping cluster policy for characters.
pub const TEXT_CLUSTER_CHARACTERS: u32 = 2;
/// Shaping cluster policy for graphemes.
pub const TEXT_CLUSTER_GRAPHEMES: u32 = 3;
/// Shaping buffer flag for beginning of text.
pub const TEXT_BUFFER_BEGINNING_OF_TEXT: u32 = 1;
/// Shaping buffer flag for end of text.
pub const TEXT_BUFFER_END_OF_TEXT: u32 = 2;
/// Shaping buffer flag for preserve default ignorables.
pub const TEXT_BUFFER_PRESERVE_DEFAULT_IGNORABLES: u32 = 4;
/// Shaping buffer flag for remove default ignorables.
pub const TEXT_BUFFER_REMOVE_DEFAULT_IGNORABLES: u32 = 8;
/// Shaping buffer flag for do not insert dotted circle.
pub const TEXT_BUFFER_DO_NOT_INSERT_DOTTED_CIRCLE: u32 = 16;
/// Shaping buffer flag for verify.
pub const TEXT_BUFFER_VERIFY: u32 = 32;
/// Shaping buffer flag for produce unsafe to concat.
pub const TEXT_BUFFER_PRODUCE_UNSAFE_TO_CONCAT: u32 = 64;
/// Shaping buffer flag for produce safe to insert tatweel.
pub const TEXT_BUFFER_PRODUCE_SAFE_TO_INSERT_TATWEEL: u32 = 128;
/// Explicit shaping flag requesting zero advances for marks.
pub const TEXT_SHAPE_ZERO_MARK_ADVANCES: u32 = 1;
/// Line trimming policy for none.
pub const TEXT_TRIMMING_NONE: u32 = 0;
/// Line trimming policy for character ellipsis.
pub const TEXT_TRIMMING_CHARACTER_ELLIPSIS: u32 = 1;
/// Line trimming policy for word ellipsis.
pub const TEXT_TRIMMING_WORD_ELLIPSIS: u32 = 2;
/// Line alignment policy for left alignment.
pub const TEXT_ALIGNMENT_LEFT: u32 = 0;
/// Line alignment policy for center alignment.
pub const TEXT_ALIGNMENT_CENTER: u32 = 1;
/// Line alignment policy for right alignment.
pub const TEXT_ALIGNMENT_RIGHT: u32 = 2;
/// Line alignment policy for justify alignment.
pub const TEXT_ALIGNMENT_JUSTIFY: u32 = 3;
/// Resolved line breakpoint kind for prohibited breaks.
pub const TEXT_LINE_BREAK_PROHIBITED: u32 = 0;
/// Resolved line breakpoint kind for opportunity breaks.
pub const TEXT_LINE_BREAK_OPPORTUNITY: u32 = 1;
/// Resolved line breakpoint kind for mandatory breaks.
pub const TEXT_LINE_BREAK_MANDATORY: u32 = 2;
/// Positioned paragraph line flag for none.
pub const POSITIONED_TEXT_LINE_FLAG_NONE: u32 = 0;
/// Positioned paragraph line flag for right to left justified.
pub const POSITIONED_TEXT_LINE_FLAG_RIGHT_TO_LEFT_JUSTIFIED: u32 = 1;
/// Word-boundary result for the original EDIT policy, none.
pub const EDIT_WORD_BOUNDARY_NONE: u32 = 0;
/// Word-boundary result for the original EDIT policy, invalid encoding.
pub const EDIT_WORD_BOUNDARY_INVALID_ENCODING: u32 = 1;
/// Word-boundary result for the original EDIT policy, input too large.
pub const EDIT_WORD_BOUNDARY_INPUT_TOO_LARGE: u32 = 2;
/// Word-boundary result for the original EDIT policy, allocation failure.
pub const EDIT_WORD_BOUNDARY_ALLOCATION_FAILURE: u32 = 3;
/// Word-boundary result for the original EDIT policy, dependency unavailable.
pub const EDIT_WORD_BOUNDARY_DEPENDENCY_UNAVAILABLE: u32 = 4;
/// Word-boundary result for the original EDIT policy, dependency failure.
pub const EDIT_WORD_BOUNDARY_DEPENDENCY_FAILURE: u32 = 5;
/// Word-boundary result for the original EDIT policy, unqualified BMP symbol policy.
pub const EDIT_WORD_BOUNDARY_UNQUALIFIED_BMP_SYMBOL_POLICY: u32 = 6;
/// Word-boundary result for the original EDIT policy, unqualified joiner policy.
pub const EDIT_WORD_BOUNDARY_UNQUALIFIED_JOINER_POLICY: u32 = 7;
/// Word-boundary result for the original EDIT policy, unqualified complex script policy.
pub const EDIT_WORD_BOUNDARY_UNQUALIFIED_COMPLEX_SCRIPT_POLICY: u32 = 8;
/// Word-boundary result for the original EDIT policy, unqualified script item transition policy.
pub const EDIT_WORD_BOUNDARY_UNQUALIFIED_SCRIPT_ITEM_TRANSITION_POLICY: u32 = 9;
/// Word-boundary result for the original EDIT policy, invalid paragraph level.
pub const EDIT_WORD_BOUNDARY_INVALID_PARAGRAPH_LEVEL: u32 = 10;
/// Word-boundary result for the original EDIT policy, invalid buffer.
pub const EDIT_WORD_BOUNDARY_INVALID_BUFFER: u32 = 11;
/// Word-boundary result for the original EDIT policy, output too small.
pub const EDIT_WORD_BOUNDARY_OUTPUT_TOO_SMALL: u32 = 12;
/// Paragraph status stage reporting none.
pub const TEXT_PARAGRAPH_STAGE_NONE: u32 = 0;
/// Paragraph status stage reporting bidi.
pub const TEXT_PARAGRAPH_STAGE_BIDI: u32 = 1;
/// Paragraph status stage reporting line break.
pub const TEXT_PARAGRAPH_STAGE_LINE_BREAK: u32 = 2;
/// Paragraph status stage reporting shaping.
pub const TEXT_PARAGRAPH_STAGE_SHAPING: u32 = 3;
/// Paragraph status stage reporting cluster map.
pub const TEXT_PARAGRAPH_STAGE_CLUSTER_MAP: u32 = 4;
/// Paragraph status stage reporting layout.
pub const TEXT_PARAGRAPH_STAGE_LAYOUT: u32 = 5;
/// Native color target format for RGBA8 unorm storage.
pub const TEXTURE_FORMAT_RGBA8_UNORM: u32 = 1;
/// Native color target format for BGRA8 unorm storage.
pub const TEXTURE_FORMAT_BGRA8_UNORM: u32 = 2;
/// Native color target format for RGBA8 unorm sRGB storage.
pub const TEXTURE_FORMAT_RGBA8_UNORM_SRGB: u32 = 3;
/// Native color target format for BGRA8 unorm sRGB storage.
pub const TEXTURE_FORMAT_BGRA8_UNORM_SRGB: u32 = 4;
/// Explicit engine policy flag for glyph intrinsic SIMD CPU fallback.
pub const ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK: u32 = 1;
/// Explicit engine policy flag for glyph compute fallback.
pub const ENGINE_GLYPH_COMPUTE_FALLBACK: u32 = 1;
/// Explicit engine policy flag for glyph raster shader fallback.
pub const ENGINE_GLYPH_RASTER_SHADER_FALLBACK: u32 = 2;
/// Explicit engine policy flag for glyph scalar CPU fallback.
pub const ENGINE_GLYPH_SCALAR_CPU_FALLBACK: u32 = 4;
/// Explicit engine policy flag for image explicit shader sampling.
pub const ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING: u32 = 8;
/// Explicit engine policy flag for image require native sampling.
pub const ENGINE_IMAGE_REQUIRE_NATIVE_SAMPLING: u32 = 16;
/// Explicit engine policy flag for ordered hit queries.
pub const ENGINE_ORDERED_HIT_QUERIES: u32 = 32;
/// Explicit engine policy flag to render plain groups on pages before the root pass.
pub const ENGINE_GROUPS_BEFORE_ROOT_PASS: u32 = 64;
/// Explicit engine policy flag to skip redundant O(N) stream validation and full-stream hashing.
pub const ENGINE_TRUSTED_SCENE_STREAM: u32 = 128;
/// Explicit engine policy flag for compact browser memory budgets (512px initial atlases).
pub const ENGINE_MEMORY_PROFILE_BROWSER: u32 = 256;
/// Scene header flag marking a retained group-tree delta stream.
pub const SCENE_FLAG_GROUP_DELTA: u32 = 1;
/// Group delta command adding a new child group.
pub const SCENE_COMMAND_GROUP_ADD: u32 = 64;
/// Group delta command removing a group subtree.
pub const SCENE_COMMAND_GROUP_REMOVE: u32 = 65;
/// Group delta command replacing a group's scene fragment content.
pub const SCENE_COMMAND_GROUP_CONTENT: u32 = 66;
/// Group delta command updating a group's transform/clip/opacity properties.
pub const SCENE_COMMAND_GROUP_PROPERTIES: u32 = 67;
/// Group delta command moving a group to a new parent/index.
pub const SCENE_COMMAND_GROUP_MOVE: u32 = 68;
/// Group property mask bit for transform.
pub const GROUP_PROPERTY_TRANSFORM: u32 = 1;
/// Group property mask bit for clip.
pub const GROUP_PROPERTY_CLIP: u32 = 2;
/// Group property mask bit for opacity.
pub const GROUP_PROPERTY_OPACITY: u32 = 4;
/// Group clip kind: no clip.
pub const GROUP_CLIP_NONE: u32 = 0;
/// Group clip kind: axis-aligned rectangle.
pub const GROUP_CLIP_RECTANGLE: u32 = 1;
/// Group clip kind: rounded rectangle.
pub const GROUP_CLIP_ROUNDED_RECTANGLE: u32 = 2;
/// Group child index sentinel meaning append to end.
pub const GROUP_APPEND: u32 = 0xFFFF_FFFF;
/// External image plane or role for primary.
pub const SCENE_EXTERNAL_IMAGE_PRIMARY: u32 = 0;
/// External image plane or role for chroma.
pub const SCENE_EXTERNAL_IMAGE_CHROMA: u32 = 1;
/// Bit mask for the external image field in the scene descriptor.
pub const SCENE_EXTERNAL_IMAGE_MASK: u32 = 2;
/// Analytic primitive kind for rectangle geometry.
pub const PRIMITIVE_RECTANGLE: u32 = 0;
/// Analytic primitive kind for ellipse geometry.
pub const PRIMITIVE_ELLIPSE: u32 = 1;
/// Analytic primitive kind for rounded rectangle geometry.
pub const PRIMITIVE_ROUNDED_RECTANGLE: u32 = 2;
/// Analytic primitive kind for shadow geometry.
pub const PRIMITIVE_SHADOW: u32 = 3;
/// Analytic primitive flag for edge aliased.
pub const PRIMITIVE_FLAG_EDGE_ALIASED: u32 = 1;
/// Analytic primitive flag for hairline.
pub const PRIMITIVE_FLAG_HAIRLINE: u32 = 2;
/// Analytic primitive flag for fixed device stroke.
pub const PRIMITIVE_FLAG_FIXED_DEVICE_STROKE: u32 = 4;
/// Bit position of the start cap field in the primitive descriptor.
pub const PRIMITIVE_START_CAP_SHIFT: u32 = 3;
/// Bit mask for the start cap field in the primitive descriptor.
pub const PRIMITIVE_START_CAP_MASK: u32 = 24;
/// Bit position of the end cap field in the primitive descriptor.
pub const PRIMITIVE_END_CAP_SHIFT: u32 = 5;
/// Bit mask for the end cap field in the primitive descriptor.
pub const PRIMITIVE_END_CAP_MASK: u32 = 96;
/// Analytic primitive flag for clip miter at limit.
pub const PRIMITIVE_FLAG_CLIP_MITER_AT_LIMIT: u32 = 128;
/// Analytic primitive flag for WPF join semantics.
pub const PRIMITIVE_FLAG_WPF_JOIN_SEMANTICS: u32 = 256;
/// Native stroke termination style using a flat cap.
pub const STROKE_CAP_FLAT: u32 = 0;
/// Native stroke termination style using a square cap.
pub const STROKE_CAP_SQUARE: u32 = 1;
/// Native stroke termination style using a round cap.
pub const STROKE_CAP_ROUND: u32 = 2;
/// Native stroke termination style using a triangle cap.
pub const STROKE_CAP_TRIANGLE: u32 = 3;
/// Native stroke connection style using a miter join.
pub const STROKE_JOIN_MITER: u32 = 0;
/// Native stroke connection style using a bevel join.
pub const STROKE_JOIN_BEVEL: u32 = 1;
/// Native stroke connection style using a round join.
pub const STROKE_JOIN_ROUND: u32 = 2;
/// Native stroke connection style using a miter or bevel join.
pub const STROKE_JOIN_MITER_OR_BEVEL: u32 = 3;
/// Stroke polyline flag for edge aliased.
pub const POLYLINE_FLAG_EDGE_ALIASED: u32 = 1;
/// Stroke polyline flag for hairline.
pub const POLYLINE_FLAG_HAIRLINE: u32 = 2;
/// Stroke polyline flag for fixed device stroke.
pub const POLYLINE_FLAG_FIXED_DEVICE_STROKE: u32 = 4;
/// Bit position of the start cap field in the polyline descriptor.
pub const POLYLINE_START_CAP_SHIFT: u32 = 3;
/// Bit mask for the start cap field in the polyline descriptor.
pub const POLYLINE_START_CAP_MASK: u32 = 24;
/// Bit position of the end cap field in the polyline descriptor.
pub const POLYLINE_END_CAP_SHIFT: u32 = 5;
/// Bit mask for the end cap field in the polyline descriptor.
pub const POLYLINE_END_CAP_MASK: u32 = 96;
/// Bit position of the join field in the polyline descriptor.
pub const POLYLINE_JOIN_SHIFT: u32 = 7;
/// Bit mask for the join field in the polyline descriptor.
pub const POLYLINE_JOIN_MASK: u32 = 384;
/// Stroke polyline flag for closed.
pub const POLYLINE_FLAG_CLOSED: u32 = 512;
/// Stroke polyline flag for WPF join semantics.
pub const POLYLINE_FLAG_WPF_JOIN_SEMANTICS: u32 = 1024;
/// Stroke polyline flag for clip miter at limit.
pub const POLYLINE_FLAG_CLIP_MITER_AT_LIMIT: u32 = 2048;
/// Geometry batch instance kind for line.
pub const GEOMETRY_LINE: u32 = 0;
/// Geometry batch instance kind for triangle.
pub const GEOMETRY_TRIANGLE: u32 = 1;
/// Geometry batch instance kind for quadrilateral.
pub const GEOMETRY_QUADRILATERAL: u32 = 2;
/// Geometry batch instance kind for quadratic bezier.
pub const GEOMETRY_QUADRATIC_BEZIER: u32 = 3;
/// Geometry batch instance kind for cubic bezier.
pub const GEOMETRY_CUBIC_BEZIER: u32 = 4;
/// Geometry batch instance kind for dot grid.
pub const GEOMETRY_DOT_GRID: u32 = 5;
/// Geometry batch instance kind for arc.
pub const GEOMETRY_ARC: u32 = 6;
/// Geometry batch instance kind for path cap.
pub const GEOMETRY_PATH_CAP: u32 = 7;
/// Geometry batch instance kind for path join.
pub const GEOMETRY_PATH_JOIN: u32 = 8;
/// Image-effect flag requiring integer loads from unfilterable planar textures.
pub const SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR: u32 = 1;
/// Explicit per-channel RGB box coverage with an 8 by 8 sample grid.
pub const RGB_GLYPH_FULL_PIXEL_BOX_8X8: u32 = 1;
/// Explicit RGB five-tap filtered coverage on an 8 by 8 sample grid.
pub const RGB_GLYPH_FIR5_8X8: u32 = 2;
/// Painted glyph descriptor value for material.
pub const SCENE_GLYPH_PAINT_MATERIAL: u32 = 0;
/// Painted glyph descriptor value for texture.
pub const SCENE_GLYPH_PAINT_TEXTURE: u32 = 1;
/// Painted glyph descriptor value for premultiplied.
pub const SCENE_GLYPH_PAINT_PREMULTIPLIED: u32 = 1;
/// Painted glyph descriptor value for bounded.
pub const SCENE_GLYPH_PAINT_BOUNDED: u32 = 2;
/// Painted glyph descriptor value for cubic.
pub const SCENE_GLYPH_PAINT_CUBIC: u32 = 4;
/// Bit position of the glyph paint sampling field in the scene descriptor.
pub const SCENE_GLYPH_PAINT_SAMPLING_SHIFT: u32 = 8;
/// Bit mask for the glyph paint sampling field in the scene descriptor.
pub const SCENE_GLYPH_PAINT_SAMPLING_MASK: u32 = 65280;
/// Scene frame option for none.
pub const SCENE_FRAME_NONE: u32 = 0;
/// Scene frame option for preserve target.
pub const SCENE_FRAME_PRESERVE_TARGET: u32 = 1;
/// Scene frame option for damage rect.
pub const SCENE_FRAME_DAMAGE_RECT: u32 = 2;
/// Scene frame option for presentation.
pub const SCENE_FRAME_PRESENTATION: u32 = 4;
/// Scene frame option for capture CPU stages.
pub const SCENE_FRAME_CAPTURE_CPU_STAGES: u32 = 8;
/// Mesh descriptor value selecting triangles.
pub const MESH_3D_TRIANGLES: u32 = 0;
/// Mesh descriptor value selecting triangle strip.
pub const MESH_3D_TRIANGLE_STRIP: u32 = 1;
/// Mesh edge list kind for list edges.
pub const MESH_3D_EDGE_LIST: u32 = 2;
/// Mesh edge list kind for manifold edges.
pub const MESH_3D_EDGE_MANIFOLD: u32 = 0;
/// Mesh edge list kind for boundary edges.
pub const MESH_3D_EDGE_BOUNDARY: u32 = 1;
/// Mesh edge list kind for non manifold edges.
pub const MESH_3D_EDGE_NON_MANIFOLD: u32 = 2;
/// Mesh edge visibility flag for boundary edges.
pub const MESH_3D_EDGE_DISPLAY_BOUNDARY: u32 = 256;
/// Mesh edge visibility flag for crease edges.
pub const MESH_3D_EDGE_DISPLAY_CREASE: u32 = 512;
/// Mesh edge visibility flag for silhouette edges.
pub const MESH_3D_EDGE_DISPLAY_SILHOUETTE: u32 = 1024;
/// Mesh edge visibility flag for occluded edges.
pub const MESH_3D_EDGE_DISPLAY_OCCLUDED: u32 = 2048;
/// Bit mask for the 3D edge display field in the mesh descriptor.
pub const MESH_3D_EDGE_DISPLAY_MASK: u32 = 3840;
/// Mesh descriptor value selecting solid.
pub const MESH_3D_SOLID: u32 = 0;
/// Mesh descriptor value selecting wireframe.
pub const MESH_3D_WIREFRAME: u32 = 1;
/// Mesh descriptor value selecting solid wireframe.
pub const MESH_3D_SOLID_WIREFRAME: u32 = 2;
/// Mesh descriptor value selecting realistic.
pub const MESH_3D_REALISTIC: u32 = 0;
/// Mesh descriptor value selecting conceptual.
pub const MESH_3D_CONCEPTUAL: u32 = 1;
/// Mesh descriptor value selecting flat.
pub const MESH_3D_FLAT: u32 = 2;
/// Mesh descriptor value selecting hidden line.
pub const MESH_3D_HIDDEN_LINE: u32 = 3;
/// Mesh descriptor value selecting shades of gray.
pub const MESH_3D_SHADES_OF_GRAY: u32 = 4;
/// Mesh descriptor value selecting X-ray.
pub const MESH_3D_XRAY: u32 = 5;
/// Mesh descriptor value selecting normals.
pub const MESH_3D_NORMALS: u32 = 6;
/// Mesh descriptor value selecting WPF lighting.
pub const MESH_3D_WPF_LIGHTING: u32 = 7;
/// Mesh material option for image.
pub const MESH_3D_MATERIAL_IMAGE: u32 = 1;
/// Bit position of the 3D tiling field in the mesh descriptor.
pub const MESH_3D_TILING_SHIFT: u32 = 1;
/// Bit mask for the 3D tiling field in the mesh descriptor.
pub const MESH_3D_TILING_MASK: u32 = 6;
/// Mesh descriptor value selecting two sided.
pub const MESH_3D_TWO_SIDED: u32 = 0;
/// Mesh descriptor value selecting front face.
pub const MESH_3D_FRONT_FACE: u32 = 8;
/// Mesh descriptor value selecting back face.
pub const MESH_3D_BACK_FACE: u32 = 16;
/// Mesh descriptor value selecting specular material.
pub const MESH_3D_SPECULAR_MATERIAL: u32 = 32;
/// Mesh descriptor value selecting no tiling.
pub const MESH_3D_NO_TILING: u32 = 0;
/// Mesh descriptor value selecting tile.
pub const MESH_3D_TILE: u32 = 1;
/// Mesh descriptor value selecting crop.
pub const MESH_3D_CROP: u32 = 2;
/// Mesh descriptor value selecting clamp.
pub const MESH_3D_CLAMP: u32 = 3;
/// Mesh light record kind for a ambient light.
pub const LIGHT_3D_AMBIENT: u32 = 0;
/// Mesh light record kind for a directional light.
pub const LIGHT_3D_DIRECTIONAL: u32 = 1;
/// Mesh light record kind for a point light.
pub const LIGHT_3D_POINT: u32 = 2;
/// Mesh light record kind for a spot light.
pub const LIGHT_3D_SPOT: u32 = 3;
/// Wire admission limit for 3D lights per mesh.
pub const SCENE_MAX_3D_LIGHTS_PER_MESH: u32 = 16;
/// Scene stroke payload kind for polyline geometry.
pub const SCENE_STROKE_POLYLINE: u32 = 0;
/// Scene stroke payload kind for spline geometry.
pub const SCENE_STROKE_SPLINE: u32 = 1;
/// Native path segment record for line.
pub const PATH_SEGMENT_LINE: u32 = 0;
/// Native path segment record for quadratic.
pub const PATH_SEGMENT_QUADRATIC: u32 = 1;
/// Native path segment record for cubic.
pub const PATH_SEGMENT_CUBIC: u32 = 2;
/// Native path segment record for arc.
pub const PATH_SEGMENT_ARC: u32 = 3;
/// Native path segment record for rational quadratic.
pub const PATH_SEGMENT_RATIONAL_QUADRATIC: u32 = 4;
/// Native path segment record for rational cubic.
pub const PATH_SEGMENT_RATIONAL_CUBIC: u32 = 5;
/// Path fill rule using non zero winding.
pub const FILL_RULE_NON_ZERO: u32 = 0;
/// Path fill rule using even odd winding.
pub const FILL_RULE_EVEN_ODD: u32 = 1;
/// Original geometric comparison result for the unknown relation.
pub const GEOMETRY_RELATION_UNKNOWN: u32 = 0;
/// Original geometric comparison result for the disjoint relation.
pub const GEOMETRY_RELATION_DISJOINT: u32 = 1;
/// Original geometric comparison result for the is contained relation.
pub const GEOMETRY_RELATION_IS_CONTAINED: u32 = 2;
/// Original geometric comparison result for the contains relation.
pub const GEOMETRY_RELATION_CONTAINS: u32 = 3;
/// Original geometric comparison result for the overlap relation.
pub const GEOMETRY_RELATION_OVERLAP: u32 = 4;
/// Hit query shape or classification for axis aligned bounds.
pub const HIT_TEST_AXIS_ALIGNED_BOUNDS: u32 = 0;
/// Hit query shape or classification for rectangle fill.
pub const HIT_TEST_RECTANGLE_FILL: u32 = 1;
/// Hit query shape or classification for rectangle stroke.
pub const HIT_TEST_RECTANGLE_STROKE: u32 = 2;
/// Hit query shape or classification for ellipse fill.
pub const HIT_TEST_ELLIPSE_FILL: u32 = 3;
/// Hit query shape or classification for ellipse stroke.
pub const HIT_TEST_ELLIPSE_STROKE: u32 = 4;
/// Hit query shape or classification for line stroke.
pub const HIT_TEST_LINE_STROKE: u32 = 5;
/// Hit query shape or classification for path fill.
pub const HIT_TEST_PATH_FILL: u32 = 6;
/// Hit query shape or classification for path stroke.
pub const HIT_TEST_PATH_STROKE: u32 = 7;
/// MIL visual visibility state for visible content.
pub const MIL_VISIBILITY_VISIBLE: u32 = 0;
/// MIL visual visibility state for hidden content.
pub const MIL_VISIBILITY_HIDDEN: u32 = 1;
/// MIL visual visibility state for collapsed content.
pub const MIL_VISIBILITY_COLLAPSED: u32 = 2;
/// Index primitive flag for visible content.
pub const HIT_TEST_VISIBLE: u32 = 1;
/// Index primitive flag admitting input independently of paint visibility.
pub const HIT_TEST_VISIBLE_TO_INPUT: u32 = 2;
/// Index primitive admitted only to point queries.
pub const HIT_TEST_POINT_ONLY: u32 = 4;
/// Index primitive admitted only to region queries.
pub const HIT_TEST_REGION_ONLY: u32 = 8;
/// Maximum number of ordered results produced by a hit query.
pub const HIT_TEST_MAX_RESULT_COUNT: u32 = 256;
/// Low bits carrying the requested ordered output capacity.
pub const HIT_TEST_RESULT_CAPACITY_MASK: u32 = 65535;
/// High query flag selecting an ellipse region.
pub const HIT_TEST_ELLIPSE_REGION: u32 = 1073741824;
/// High query flag selecting a rectangular bounds region.
pub const HIT_TEST_BOUNDS_REGION: u32 = 2147483648;
/// Hit query shape or classification for not calculated.
pub const HIT_TEST_NOT_CALCULATED: u32 = 0;
/// Hit query shape or classification for empty.
pub const HIT_TEST_EMPTY: u32 = 1;
/// Hit query shape or classification for fully inside.
pub const HIT_TEST_FULLY_INSIDE: u32 = 2;
/// Hit query shape or classification for fully contains.
pub const HIT_TEST_FULLY_CONTAINS: u32 = 3;
/// Hit query shape or classification for intersects.
pub const HIT_TEST_INTERSECTS: u32 = 4;
/// Path Boolean expression node for leaf.
pub const PATH_BOOLEAN_LEAF: u32 = 0;
/// Path Boolean expression node for empty.
pub const PATH_BOOLEAN_EMPTY: u32 = 1;
/// Path Boolean expression node for difference.
pub const PATH_BOOLEAN_DIFFERENCE: u32 = 2;
/// Path Boolean expression node for intersect.
pub const PATH_BOOLEAN_INTERSECT: u32 = 3;
/// Path Boolean expression node for union.
pub const PATH_BOOLEAN_UNION: u32 = 4;
/// Path Boolean expression node for xor.
pub const PATH_BOOLEAN_XOR: u32 = 5;
/// Path Boolean expression node for reverse difference.
pub const PATH_BOOLEAN_REVERSE_DIFFERENCE: u32 = 6;
/// Path Boolean expression node for winding leaf.
pub const PATH_BOOLEAN_WINDING_LEAF: u32 = 7;
/// Path Boolean expression node for winding add.
pub const PATH_BOOLEAN_WINDING_ADD: u32 = 8;
/// Path Boolean expression node for winding negate.
pub const PATH_BOOLEAN_WINDING_NEGATE: u32 = 9;
/// Begin-frame availability flag for a valid damage rectangle.
pub const SCENE_FRAME_DAMAGE_RECT_AVAILABLE: u32 = 1;
/// Native target format identifier for linear extended-range scRGB (`RGBA16_FLOAT`).
pub const TEXTURE_FORMAT_RGBA16_FLOAT: u32 = 5;
/// Native target format identifier for HDR10 ST.2084 PQ BT.2020 (`RGB10A2_UNORM`).
pub const TEXTURE_FORMAT_RGB10A2_UNORM: u32 = 6;
/// Native engine capability mask for HDR compositing (`scRGB` & `HDR10 PQ`).
pub const CAPABILITY_HDR_COMPOSITING: u64 = 1u64 << 61;
/// Native engine capability mask for AMD FSR 4.1.2 / Lite & Frame-Gen HUD-less overlay.
pub const CAPABILITY_FSR_UPSCALING_OVERLAY: u64 = 1u64 << 62;
/// Native engine capability mask for zero-copy dual-plane NV12 & P010 HDR10 video import.
pub const CAPABILITY_NV12_P010_VIDEO_IMPORT: u64 = 1u64 << 63;
/// Scene image flag selecting dual-plane 8-bit 4:2:0 NV12 video sampling.
pub const SCENE_IMAGE_NV12: u32 = 1u32 << 9;
/// Scene image flag selecting dual-plane 10-bit HDR10 4:2:0 P010 video sampling.
pub const SCENE_IMAGE_P010: u32 = 1u32 << 10;
/// Magic word (`"PGFC"`) for canonical ProGPU Frame Capture v1 archives.
pub const FRAME_CAPTURE_MAGIC: u32 = 0x4346_4750;
/// Version for canonical ProGPU Frame Capture v1 archives.
pub const FRAME_CAPTURE_VERSION: u32 = 1;
/// Frame capture flag indicating resolved WebGPU hardware timestamps.
pub const FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS: u32 = 1u32 << 0;
/// Frame capture flag indicating an attached per-pixel overdraw heatmap grid.
pub const FRAME_CAPTURE_FLAG_HAS_OVERDRAW: u32 = 1u32 << 1;
/// Frame capture flag indicating an attached immutable batched command stream.
pub const FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM: u32 = 1u32 << 2;
/// Frame capture flag indicating a framebuffer pixel hash in the trailer.
pub const FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH: u32 = 1u32 << 3;
/// Frame capture flag indicating Lean 4 text and geometry proof attestation digests.
pub const FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION: u32 = 1u32 << 4;
/// Frame capture option bit enabling deterministic per-frame PGFC capture.
pub const FRAME_CAPTURE_OPT_ENABLE: u32 = 1u32 << 0;
/// Frame capture option bit enabling WebGPU timestamp query instrumentation.
pub const FRAME_CAPTURE_OPT_TIMESTAMPS: u32 = 1u32 << 1;
/// Frame capture option bit enabling overdraw heatmap accumulation.
pub const FRAME_CAPTURE_OPT_OVERDRAW: u32 = 1u32 << 2;
/// Frame capture option bit requiring Lean 4 formal proof attestation on replay.
pub const FRAME_CAPTURE_OPT_REQUIRE_FORMAL: u32 = 1u32 << 3;
