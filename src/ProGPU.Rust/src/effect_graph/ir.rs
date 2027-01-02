//! Immutable DAG Intermediate Representation (IR) for the Unified WGSL Effect Graph.

use std::fmt;

/// Maximum number of nodes permitted in a single effect graph.
pub const MAX_NODES: usize = 256;
/// Maximum DAG depth permitted in a single effect graph.
pub const MAX_DEPTH: usize = 32;
/// Maximum number of extra/child texture inputs per pass (`@binding(3..10)`).
pub const MAX_EXTRA_INPUTS: usize = 8;
/// Maximum total texture inputs per pass (primary `@binding(2)` + 8 extra).
pub const MAX_PASS_INPUTS: usize = 1 + MAX_EXTRA_INPUTS;
/// Maximum Dual-Kawase pyramid iterations.
pub const MAX_DUAL_KAWASE_ITERATIONS: u32 = 5;
/// Number of kernel elements in a 5x5 convolution matrix.
pub const MAX_CONVOLVE_ELEMENTS: usize = 25;

/// Logical source kind for input leaves of an effect graph.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectSourceKind {
    /// Primary content layer texture.
    Content = 0,
    /// Captured backdrop behind the layer.
    Backdrop = 1,
    /// External child image texture bound at a slot `0..7`.
    Image = 2,
    /// Dual-plane Y/UV hardware video frame (NV12 / P010).
    PlanarYuv = 3,
    /// Solid RGBA color uniform source.
    ColorSource = 4,
    /// ShaderToy GLSL/WGSL procedural source.
    ShaderToyGlsl = 5,
}

/// Filterable sampler mode bound at `@group(0) @binding(1)`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectSamplerMode {
    /// Bilinear filtering with clamp-to-edge addressing.
    LinearClamp = 0,
    /// Bilinear filtering with repeat addressing.
    LinearRepeat = 1,
    /// Bilinear filtering with mirror-repeat addressing.
    LinearMirror = 2,
    /// Nearest-neighbor filtering with clamp-to-edge addressing.
    NearestClamp = 3,
    /// Nearest-neighbor filtering with repeat addressing.
    NearestRepeat = 4,
}

/// Target texture format for intermediate and final passes.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectPixelFormat {
    /// Standard 8-bit RGBA unsigned normalized format.
    Rgba8Unorm = 0,
    /// Standard 8-bit BGRA unsigned normalized format.
    Bgra8Unorm = 1,
    /// Extended/HDR 16-bit floating-point RGBA format.
    Rgba16Float = 2,
}

/// W3C Compositing and Direct2D blend modes supported by [`EffectNodeKind::Blend`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectBlendMode {
    /// Standard source-over normal blend.
    Normal = 0,
    /// Multiply blend.
    Multiply = 1,
    /// Screen blend.
    Screen = 2,
    /// Overlay blend.
    Overlay = 3,
    /// Darken blend.
    Darken = 4,
    /// Lighten blend.
    Lighten = 5,
    /// Color dodge blend.
    ColorDodge = 6,
    /// Color burn blend.
    ColorBurn = 7,
    /// Hard light blend.
    HardLight = 8,
    /// Soft light blend.
    SoftLight = 9,
    /// Difference blend.
    Difference = 10,
    /// Exclusion blend.
    Exclusion = 11,
    /// Non-separable Hue blend.
    Hue = 12,
    /// Non-separable Saturation blend.
    Saturation = 13,
    /// Non-separable Color blend.
    Color = 14,
    /// Non-separable Luminosity blend.
    Luminosity = 15,
    /// Direct2D Linear Burn blend.
    LinearBurn = 16,
    /// Direct2D Vivid Light blend.
    VividLight = 17,
    /// Direct2D Linear Light blend.
    LinearLight = 18,
    /// Direct2D Pin Light blend.
    PinLight = 19,
    /// Direct2D Hard Mix blend.
    HardMix = 20,
    /// Direct2D Darker Color blend.
    DarkerColor = 21,
    /// Direct2D Lighter Color blend.
    LighterColor = 22,
    /// Direct2D Subtract blend.
    Subtract = 23,
    /// Direct2D Division blend.
    Division = 24,
    /// Stochastic Dissolve blend.
    Dissolve = 25,
    /// Direct2D Linear Dodge (Add) blend.
    LinearDodge = 26,
}

/// YCbCr matrix coefficients for planar video decoding.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectYuvColorSpace {
    /// ITU-R BT.601 (SD video).
    Bt601 = 0,
    /// ITU-R BT.709 (HD video).
    Bt709 = 1,
    /// ITU-R BT.2020 non-constant luminance (UHD / HDR10).
    Bt2020 = 2,
}

/// Electro-optical transfer function for video and HDR pipelines.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectTransferFunction {
    /// Standard sRGB transfer curve.
    Srgb = 0,
    /// ITU-R BT.709 SDR curve.
    Bt709 = 1,
    /// SMPTE ST.2084 Perceptual Quantizer (HDR10).
    Pq = 2,
    /// Hybrid Log-Gamma (HLG).
    Hlg = 3,
    /// Linear light.
    Linear = 4,
}

/// Animated transition kinds supported by [`EffectNodeKind::ShaderTransition`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectTransitionKind {
    /// Smooth or stochastic dissolve crossfade.
    Dissolve = 0,
    /// Luma/alpha mask threshold wipe.
    Mask = 1,
    /// Directional wipe along an angle.
    Wipe = 2,
    /// Blur-weighted crossfade peaking at progress 0.5.
    BlurCrossFade = 3,
    /// Custom WGSL transition function `transition_main(uv, from_c, to_c, progress)`.
    CustomWgsl = 4,
}

/// Geometry shape mode for macOS 26 Liquid Glass refraction.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectGlassShapeKind {
    /// Per-corner rounded rectangle SDF.
    RoundedRect = 0,
    /// Full pill / capsule SDF.
    Capsule = 1,
    /// Grouped-glass smooth-minimum (`smin`) union of primary + up to 3 secondary shapes.
    MergedSdf = 2,
}

/// Operation kind of a node in an [`EffectGraphDefinition`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EffectNodeKind {
    // ---- Sources ----
    /// Primary content texture input.
    Content = 0,
    /// Backdrop texture input.
    Backdrop = 1,
    /// External child image slot `0..7`.
    Image = 2,
    /// Dual-plane NV12/P010 YUV video input.
    PlanarYuv = 3,
    /// Dynamic solid RGBA color source.
    ColorSource = 4,
    /// Procedural ShaderToy GLSL/WGSL source.
    ShaderToyGlsl = 5,

    // ---- Fusable Pointwise Ops ----
    /// 5x4 color matrix transform.
    ColorMatrix = 100,
    /// Color tint mix.
    Tint = 101,
    /// Rec.709 saturation adjustment.
    Saturation = 102,
    /// Sepia tone transform.
    Sepia = 103,
    /// Brightness and contrast adjustment.
    BrightnessContrast = 104,
    /// RGB inversion.
    Invert = 105,
    /// Per-channel linear slope + intercept transfer.
    LinearTransfer = 106,
    /// Rec.709 luminance to alpha mask.
    LuminanceToAlpha = 107,
    /// Premultiplied opacity scaling.
    Opacity = 108,
    /// Linear crossfade between two inputs.
    CrossFade = 109,
    /// W3C / Direct2D blend of source over destination.
    Blend = 110,
    /// Arithmetic composite `k1*A*B + k2*A + k3*B + k4`.
    ArithmeticComposite = 111,
    /// Alpha mask multiplication (optional inversion).
    AlphaMask = 112,
    /// Procedural per-pixel material grain noise.
    MaterialNoise = 113,
    /// Flat-surface Blinn-Phong scene lighting.
    SceneLighting = 114,
    /// YCbCr to RGB matrix conversion.
    YuvToRgb = 115,
    /// ST.2084 PQ EOTF + highlight tonemap to SDR or scRGB.
    PqTonemap = 116,
    /// Custom inline fusable WGSL expression.
    CustomWgslExpr = 117,

    // ---- Spatial Barrier Ops ----
    /// Separable horizontal + vertical Gaussian blur.
    GaussianBlur = 200,
    /// Multi-level Dual-Kawase downsample + upsample blur pyramid.
    DualKawaseBlur = 201,
    /// Separable horizontal + vertical box blur.
    BoxBlur = 202,
    /// Offset blurred drop shadow (with optional shadow-only mode).
    DropShadow = 203,
    /// 5x5 spatial convolution kernel.
    ConvolveMatrix = 204,
    /// UV displacement driven by a map input.
    DisplacementMap = 205,
    /// macOS 26 Liquid Glass SDF lens refraction, dispersion, Fresnel, specular rim, and fallback.
    LiquidGlassRefraction = 206,
    /// Animated transition between two textures (and optional mask).
    ShaderTransition = 207,
    /// Custom multi-texture WGSL fragment pass (content + up to 8 child textures + sampler).
    CustomWgslPass = 208,
}

impl EffectNodeKind {
    /// Returns `true` if this node is a graph source leaf.
    #[must_use]
    pub const fn is_source(self) -> bool {
        (self as u32) < 100
    }

    /// Returns `true` if this node is a fusable pointwise operation.
    #[must_use]
    pub const fn is_pointwise(self) -> bool {
        let v = self as u32;
        v >= 100 && v < 200
    }

    /// Returns `true` if this node introduces a spatial sampling pass barrier.
    #[must_use]
    pub const fn is_spatial_barrier(self) -> bool {
        (self as u32) >= 200
    }
}

/// Describes a dynamic uniform sub-range belonging to an IR node inside a compiled pass.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct EffectUniformBinding {
    /// Human-readable node name.
    pub name: String,
    /// Originating IR node identifier.
    pub node_id: u32,
    /// Index of the compiled pass owning this uniform slice.
    pub pass_index: usize,
    /// Index into `u_pass.p[..]` (`vec4<f32>` units).
    pub vec4_offset: usize,
    /// Number of `vec4<f32>` entries reserved for this node.
    pub vec4_count: usize,
    /// Float offset inside the full pass uniform buffer (after the leading `viewport` vec4).
    pub float_offset: usize,
    /// Number of `f32` elements reserved for this node.
    pub float_count: usize,
}

/// Structured validation diagnostic emitted by [`crate::effect_graph::compiler::validate`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct EffectValidationError {
    /// Stable diagnostic error code.
    pub code: &'static str,
    /// Optional offending node identifier.
    pub node_id: Option<u32>,
    /// Human-readable diagnostic message.
    pub message: String,
}

impl fmt::Display for EffectValidationError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        if let Some(id) = self.node_id {
            write!(f, "[{}] node {}: {}", self.code, id, self.message)
        } else {
            write!(f, "[{}] {}", self.code, self.message)
        }
    }
}

/// Immutable node in an [`EffectGraphDefinition`].
#[derive(Debug, Clone, PartialEq)]
pub struct EffectNode {
    /// Unique node identifier within the graph.
    pub id: u32,
    /// Operation kind.
    pub kind: EffectNodeKind,
    /// Diagnostic label.
    pub name: String,
    /// Input node identifiers.
    pub inputs: Vec<u32>,
    /// External child image slot (`0..7`) for [`EffectNodeKind::Image`].
    pub image_slot: u32,
    /// Filterable sampler mode for texture-reading nodes.
    pub sampler_mode: EffectSamplerMode,
    /// YCbCr matrix selection for planar video nodes.
    pub yuv_color_space: EffectYuvColorSpace,
    /// Transfer function for planar video / HDR nodes.
    pub transfer_function: EffectTransferFunction,
    /// Whether YUV samples use full `[0, 1]` range instead of studio limited range.
    pub yuv_full_range: bool,
    /// Maximum HDR luminance in nits for PQ tone mapping.
    pub hdr_max_nits: f32,
    /// SDR paper-white luminance in nits for PQ tone mapping.
    pub paper_white_nits: f32,
    /// Primary RGBA vector parameter.
    pub color: [f32; 4],
    /// Secondary RGBA vector parameter.
    pub secondary_color: [f32; 4],
    /// Dynamic scalar/matrix/kernel parameters.
    pub parameters: Vec<f32>,
    /// Blend mode for [`EffectNodeKind::Blend`].
    pub blend_mode: EffectBlendMode,
    /// Transition kind for [`EffectNodeKind::ShaderTransition`].
    pub transition_kind: EffectTransitionKind,
    /// Glass geometry shape for [`EffectNodeKind::LiquidGlassRefraction`].
    pub glass_shape_kind: EffectGlassShapeKind,
    /// Pyramid depth (`1..5`) for [`EffectNodeKind::DualKawaseBlur`].
    pub blur_iterations: u32,
    /// Node-specific boolean flag 0.
    pub flag0: bool,
    /// Node-specific boolean flag 1.
    pub flag1: bool,
    /// Custom WGSL or GLSL code snippet.
    pub custom_code: Option<String>,
    /// Number of extra child texture inputs (`0..8`) for [`EffectNodeKind::CustomWgslPass`].
    pub extra_texture_count: u32,
}

impl EffectNode {
    /// Creates a node with default fields for the specified id and kind.
    #[must_use]
    pub fn new(id: u32, kind: EffectNodeKind) -> Self {
        Self {
            id,
            kind,
            name: format!("{kind:?}_{id}"),
            inputs: Vec::new(),
            image_slot: 0,
            sampler_mode: EffectSamplerMode::LinearClamp,
            yuv_color_space: EffectYuvColorSpace::Bt709,
            transfer_function: EffectTransferFunction::Srgb,
            yuv_full_range: false,
            hdr_max_nits: 1000.0,
            paper_white_nits: 200.0,
            color: [0.0; 4],
            secondary_color: [0.0; 4],
            parameters: Vec::new(),
            blend_mode: EffectBlendMode::Normal,
            transition_kind: EffectTransitionKind::Dissolve,
            glass_shape_kind: EffectGlassShapeKind::RoundedRect,
            blur_iterations: 2,
            flag0: false,
            flag1: false,
            custom_code: None,
            extra_texture_count: 0,
        }
    }

    /// Creates a [`EffectNodeKind::Content`] source node.
    #[must_use]
    pub fn content(id: u32, sampler_mode: EffectSamplerMode) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Content);
        n.sampler_mode = sampler_mode;
        n
    }

    /// Creates a [`EffectNodeKind::Backdrop`] source node.
    #[must_use]
    pub fn backdrop(id: u32, sampler_mode: EffectSamplerMode) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Backdrop);
        n.sampler_mode = sampler_mode;
        n
    }

    /// Creates an [`EffectNodeKind::Image`] source node bound to child slot `0..7`.
    #[must_use]
    pub fn image(id: u32, slot: u32, sampler_mode: EffectSamplerMode) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Image);
        n.image_slot = slot;
        n.sampler_mode = sampler_mode;
        n
    }

    /// Creates a [`EffectNodeKind::PlanarYuv`] source node.
    #[must_use]
    pub fn planar_yuv(
        id: u32,
        color_space: EffectYuvColorSpace,
        transfer: EffectTransferFunction,
        full_range: bool,
        hdr_max_nits: f32,
        paper_white_nits: f32,
        is_p010: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::PlanarYuv);
        n.yuv_color_space = color_space;
        n.transfer_function = transfer;
        n.yuv_full_range = full_range;
        n.hdr_max_nits = hdr_max_nits;
        n.paper_white_nits = paper_white_nits;
        n.flag0 = is_p010;
        n
    }

    /// Creates a [`EffectNodeKind::ColorSource`] solid RGBA node.
    #[must_use]
    pub fn color_source(id: u32, rgba: [f32; 4]) -> Self {
        let mut n = Self::new(id, EffectNodeKind::ColorSource);
        n.color = rgba;
        n
    }

    /// Creates a [`EffectNodeKind::ShaderToyGlsl`] procedural source node.
    #[must_use]
    pub fn shader_toy_glsl(id: u32, source: impl Into<String>, time_seconds: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::ShaderToyGlsl);
        n.custom_code = Some(source.into());
        n.parameters = vec![time_seconds, 1.0 / 60.0, 0.0, 60.0, 0.0, 0.0, 0.0, 0.0];
        n
    }

    /// Creates a [`EffectNodeKind::ColorMatrix`] 5x4 color matrix node.
    #[must_use]
    pub fn color_matrix(
        id: u32,
        input: u32,
        matrix_5x4: [f32; 20],
        premultiplied_input: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::ColorMatrix);
        n.inputs = vec![input];
        n.parameters = matrix_5x4.to_vec();
        n.flag0 = premultiplied_input;
        n
    }

    /// Creates a [`EffectNodeKind::Tint`] node.
    #[must_use]
    pub fn tint(id: u32, input: u32, rgba: [f32; 4], amount: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Tint);
        n.inputs = vec![input];
        n.color = rgba;
        n.parameters = vec![amount];
        n
    }

    /// Creates a [`EffectNodeKind::Saturation`] node.
    #[must_use]
    pub fn saturation(id: u32, input: u32, amount: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Saturation);
        n.inputs = vec![input];
        n.parameters = vec![amount];
        n
    }

    /// Creates a [`EffectNodeKind::Sepia`] node.
    #[must_use]
    pub fn sepia(id: u32, input: u32, intensity: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Sepia);
        n.inputs = vec![input];
        n.parameters = vec![intensity];
        n
    }

    /// Creates a [`EffectNodeKind::BrightnessContrast`] node.
    #[must_use]
    pub fn brightness_contrast(id: u32, input: u32, brightness: f32, contrast: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::BrightnessContrast);
        n.inputs = vec![input];
        n.parameters = vec![brightness, contrast];
        n
    }

    /// Creates an [`EffectNodeKind::Invert`] node.
    #[must_use]
    pub fn invert(id: u32, input: u32, amount: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Invert);
        n.inputs = vec![input];
        n.parameters = vec![amount];
        n
    }

    /// Creates a [`EffectNodeKind::LinearTransfer`] node.
    #[must_use]
    pub fn linear_transfer(id: u32, input: u32, slope: [f32; 4], intercept: [f32; 4]) -> Self {
        let mut n = Self::new(id, EffectNodeKind::LinearTransfer);
        n.inputs = vec![input];
        n.color = slope;
        n.secondary_color = intercept;
        n
    }

    /// Creates a [`EffectNodeKind::LuminanceToAlpha`] node.
    #[must_use]
    pub fn luminance_to_alpha(id: u32, input: u32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::LuminanceToAlpha);
        n.inputs = vec![input];
        n
    }

    /// Creates an [`EffectNodeKind::Opacity`] node.
    #[must_use]
    pub fn opacity(id: u32, input: u32, opacity: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Opacity);
        n.inputs = vec![input];
        n.parameters = vec![opacity];
        n
    }

    /// Creates a [`EffectNodeKind::CrossFade`] node.
    #[must_use]
    pub fn cross_fade(id: u32, input_a: u32, input_b: u32, weight: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::CrossFade);
        n.inputs = vec![input_a, input_b];
        n.parameters = vec![weight];
        n
    }

    /// Creates a [`EffectNodeKind::Blend`] node.
    #[must_use]
    pub fn blend(id: u32, dst: u32, src: u32, mode: EffectBlendMode, opacity: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::Blend);
        n.inputs = vec![dst, src];
        n.blend_mode = mode;
        n.parameters = vec![opacity];
        n
    }

    /// Creates an [`EffectNodeKind::ArithmeticComposite`] node.
    #[must_use]
    pub fn arithmetic_composite(id: u32, a: u32, b: u32, k: [f32; 4], clamp_output: bool) -> Self {
        let mut n = Self::new(id, EffectNodeKind::ArithmeticComposite);
        n.inputs = vec![a, b];
        n.parameters = k.to_vec();
        n.flag0 = clamp_output;
        n
    }

    /// Creates an [`EffectNodeKind::AlphaMask`] node.
    #[must_use]
    pub fn alpha_mask(id: u32, input: u32, mask: u32, invert_mask: bool) -> Self {
        let mut n = Self::new(id, EffectNodeKind::AlphaMask);
        n.inputs = vec![input, mask];
        n.flag0 = invert_mask;
        n
    }

    /// Creates a [`EffectNodeKind::MaterialNoise`] node.
    #[must_use]
    pub fn material_noise(
        id: u32,
        input: u32,
        color: [f32; 4],
        opacity: f32,
        origin: [f32; 2],
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::MaterialNoise);
        n.inputs = vec![input];
        n.color = color;
        n.parameters = vec![opacity, origin[0], origin[1]];
        n
    }

    /// Creates a [`EffectNodeKind::SceneLighting`] node.
    #[must_use]
    pub fn scene_lighting(
        id: u32,
        input: u32,
        light_dir: [f32; 3],
        light_color: [f32; 4],
        coeffs: [f32; 4],
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::SceneLighting);
        n.inputs = vec![input];
        n.color = light_color;
        n.secondary_color = [light_dir[0], light_dir[1], light_dir[2], 0.0];
        n.parameters = coeffs.to_vec();
        n
    }

    /// Creates a [`EffectNodeKind::YuvToRgb`] node.
    #[must_use]
    pub fn yuv_to_rgb(
        id: u32,
        input: u32,
        color_space: EffectYuvColorSpace,
        full_range: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::YuvToRgb);
        n.inputs = vec![input];
        n.yuv_color_space = color_space;
        n.yuv_full_range = full_range;
        n
    }

    /// Creates a [`EffectNodeKind::PqTonemap`] node.
    #[must_use]
    pub fn pq_tonemap(
        id: u32,
        input: u32,
        paper_white_nits: f32,
        hdr_max_nits: f32,
        output_scrgb: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::PqTonemap);
        n.inputs = vec![input];
        n.paper_white_nits = paper_white_nits;
        n.hdr_max_nits = hdr_max_nits;
        n.flag0 = output_scrgb;
        n.parameters = vec![paper_white_nits, hdr_max_nits];
        n
    }

    /// Creates a [`EffectNodeKind::CustomWgslExpr`] fusable pointwise node.
    #[must_use]
    pub fn custom_wgsl_expr(
        id: u32,
        input: u32,
        expr: impl Into<String>,
        param0: [f32; 4],
        param1: [f32; 4],
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::CustomWgslExpr);
        n.inputs = vec![input];
        n.color = param0;
        n.secondary_color = param1;
        n.custom_code = Some(expr.into());
        n
    }

    /// Creates a [`EffectNodeKind::GaussianBlur`] separable H+V blur node.
    #[must_use]
    pub fn gaussian_blur(id: u32, input: u32, sigma: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::GaussianBlur);
        n.inputs = vec![input];
        n.parameters = vec![sigma];
        n
    }

    /// Creates a [`EffectNodeKind::DualKawaseBlur`] pyramid blur node.
    #[must_use]
    pub fn dual_kawase_blur(id: u32, input: u32, radius: f32, iterations: u32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::DualKawaseBlur);
        n.inputs = vec![input];
        n.blur_iterations = iterations;
        n.parameters = vec![radius];
        n
    }

    /// Creates a [`EffectNodeKind::BoxBlur`] separable H+V box blur node.
    #[must_use]
    pub fn box_blur(id: u32, input: u32, radius: f32) -> Self {
        let mut n = Self::new(id, EffectNodeKind::BoxBlur);
        n.inputs = vec![input];
        n.parameters = vec![radius];
        n
    }

    /// Creates a [`EffectNodeKind::DropShadow`] node.
    #[must_use]
    pub fn drop_shadow(
        id: u32,
        input: u32,
        sigma: f32,
        offset: [f32; 2],
        color: [f32; 4],
        shadow_only: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::DropShadow);
        n.inputs = vec![input];
        n.color = color;
        n.parameters = vec![sigma, offset[0], offset[1]];
        n.flag0 = shadow_only;
        n
    }

    /// Creates a [`EffectNodeKind::ConvolveMatrix`] 5x5 convolution node.
    #[must_use]
    pub fn convolve_matrix(
        id: u32,
        input: u32,
        kernel: [f32; 25],
        gain: f32,
        bias: f32,
        keep_alpha: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::ConvolveMatrix);
        n.inputs = vec![input];
        let mut packed = Vec::with_capacity(27);
        packed.extend_from_slice(&kernel);
        packed.push(gain);
        packed.push(bias);
        n.parameters = packed;
        n.flag0 = keep_alpha;
        n
    }

    /// Creates a [`EffectNodeKind::DisplacementMap`] node.
    #[must_use]
    pub fn displacement_map(id: u32, content: u32, map: u32, scale: [f32; 2]) -> Self {
        let mut n = Self::new(id, EffectNodeKind::DisplacementMap);
        n.inputs = vec![content, map];
        n.parameters = vec![scale[0], scale[1]];
        n
    }

    /// Creates a [`EffectNodeKind::LiquidGlassRefraction`] node.
    #[must_use]
    #[allow(clippy::too_many_arguments)]
    pub fn liquid_glass_refraction(
        id: u32,
        backdrop: u32,
        tint_color: [f32; 4],
        fallback_color: [f32; 4],
        corner_radii: [f32; 4],
        refraction_strength: f32,
        chromatic_dispersion: f32,
        fresnel_intensity: f32,
        specular_intensity: f32,
        specular_angle_rad: f32,
        vibrancy: f32,
        merge_smoothness: f32,
        shape_kind: EffectGlassShapeKind,
        reduce_transparency: bool,
        increase_contrast: bool,
        dark_mode: bool,
        secondary_rects: &[[f32; 4]],
        secondary_corner_radius: f32,
        opacity: f32,
        rim_thickness: f32,
        ior: f32,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::LiquidGlassRefraction);
        n.inputs = vec![backdrop];
        n.color = tint_color;
        n.secondary_color = fallback_color;
        n.glass_shape_kind = shape_kind;
        n.flag0 = reduce_transparency;
        n.flag1 = increase_contrast;
        let mut p = vec![0.0_f32; 32];
        p[0..4].copy_from_slice(&corner_radii);
        p[4] = refraction_strength;
        p[5] = chromatic_dispersion;
        p[6] = fresnel_intensity;
        p[7] = specular_intensity;
        p[8] = specular_angle_rad;
        p[9] = vibrancy;
        p[10] = merge_smoothness;
        p[11] = (shape_kind as u32) as f32;
        p[12] = if reduce_transparency { 1.0 } else { 0.0 };
        p[13] = if increase_contrast { 1.0 } else { 0.0 };
        p[14] = if dark_mode { 1.0 } else { 0.0 };
        let sec_count = secondary_rects.len().min(3);
        p[15] = sec_count as f32;
        for (i, rect) in secondary_rects.iter().take(3).enumerate() {
            let off = 16 + i * 4;
            p[off..off + 4].copy_from_slice(rect);
        }
        p[28] = secondary_corner_radius;
        p[29] = opacity;
        p[30] = rim_thickness;
        p[31] = ior;
        n.parameters = p;
        n
    }

    /// Creates a [`EffectNodeKind::ShaderTransition`] node.
    #[must_use]
    #[allow(clippy::too_many_arguments)]
    pub fn shader_transition(
        id: u32,
        from: u32,
        to: u32,
        kind: EffectTransitionKind,
        progress: f32,
        smoothness: f32,
        angle_rad: f32,
        blur_strength: f32,
        mask: Option<u32>,
        custom_wgsl: Option<String>,
        stochastic_dissolve: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::ShaderTransition);
        n.inputs = match mask {
            Some(m) => vec![from, to, m],
            None => vec![from, to],
        };
        n.transition_kind = kind;
        n.parameters = vec![
            progress,
            smoothness,
            angle_rad,
            blur_strength,
            if stochastic_dissolve { 1.0 } else { 0.0 },
        ];
        n.custom_code = custom_wgsl;
        n.flag0 = stochastic_dissolve;
        n
    }

    /// Creates a [`EffectNodeKind::CustomWgslPass`] node supporting primary + up to 8 extra textures.
    #[must_use]
    pub fn custom_wgsl_pass(
        id: u32,
        primary: u32,
        extra_inputs: &[u32],
        wgsl_code: impl Into<String>,
        uniform_floats: Vec<f32>,
        sampler_mode: EffectSamplerMode,
        is_complete_module: bool,
    ) -> Self {
        let mut n = Self::new(id, EffectNodeKind::CustomWgslPass);
        let mut all = Vec::with_capacity(1 + extra_inputs.len());
        all.push(primary);
        all.extend_from_slice(extra_inputs);
        n.inputs = all;
        n.extra_texture_count = extra_inputs.len() as u32;
        n.custom_code = Some(wgsl_code.into());
        n.parameters = uniform_floats;
        n.sampler_mode = sampler_mode;
        n.flag0 = is_complete_module;
        n
    }
}

/// Immutable DAG definition of a unified WGSL effect graph.
#[derive(Debug, Clone, PartialEq)]
pub struct EffectGraphDefinition {
    /// Nodes composing the DAG.
    pub nodes: Vec<EffectNode>,
    /// Terminal output node identifier.
    pub output_node_id: u32,
    /// Target output pixel format.
    pub output_format: EffectPixelFormat,
    /// Human-readable graph label.
    pub label: String,
}

impl EffectGraphDefinition {
    /// Creates a new immutable effect graph definition.
    #[must_use]
    pub fn new(
        nodes: Vec<EffectNode>,
        output_node_id: u32,
        output_format: EffectPixelFormat,
        label: impl Into<String>,
    ) -> Self {
        Self {
            nodes,
            output_node_id,
            output_format,
            label: label.into(),
        }
    }

    /// Validates this graph definition without compiling WGSL.
    #[must_use]
    pub fn validate(&self) -> Vec<EffectValidationError> {
        crate::effect_graph::compiler::validate(self)
    }
}

/// Ergonomic builder for constructing [`EffectGraphDefinition`] DAGs.
#[derive(Debug, Clone)]
pub struct EffectGraphBuilder {
    nodes: Vec<EffectNode>,
    next_id: u32,
    label: String,
    output_format: EffectPixelFormat,
}

impl EffectGraphBuilder {
    /// Starts a new builder with a diagnostic label and output format.
    #[must_use]
    pub fn new(label: impl Into<String>, output_format: EffectPixelFormat) -> Self {
        Self {
            nodes: Vec::new(),
            next_id: 1,
            label: label.into(),
            output_format,
        }
    }

    /// Allocates a fresh node id and adds the node produced by `factory`.
    pub fn add<F>(&mut self, factory: F) -> u32
    where
        F: FnOnce(u32) -> EffectNode,
    {
        let id = self.next_id;
        self.next_id += 1;
        let node = factory(id);
        self.nodes.push(node);
        id
    }

    /// Adds a pre-constructed node and returns its id.
    pub fn add_node(&mut self, node: EffectNode) -> u32 {
        let id = node.id;
        if id >= self.next_id {
            self.next_id = id + 1;
        }
        self.nodes.push(node);
        id
    }

    /// Finalizes the graph with the specified output node identifier.
    #[must_use]
    pub fn build(self, output_node_id: u32) -> EffectGraphDefinition {
        EffectGraphDefinition::new(self.nodes, output_node_id, self.output_format, self.label)
    }
}
