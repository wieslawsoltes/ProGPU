//! Canonical Effect Graph builders for WinUI Acrylic, WinUI Mica / MicaAlt,
//! macOS 26 Liquid Glass, animated shader transitions, and planar/RGB video filters.

use super::ir::{
    EffectBlendMode, EffectGlassShapeKind, EffectGraphBuilder, EffectGraphDefinition, EffectNode,
    EffectPixelFormat, EffectSamplerMode, EffectTransferFunction, EffectTransitionKind,
    EffectYuvColorSpace, MAX_DUAL_KAWASE_ITERATIONS,
};

/// Configuration for [`create_winui_acrylic`].
#[derive(Debug, Clone)]
pub struct WinUiAcrylicOptions {
    /// Straight RGBA tint color.
    pub tint_color: [f32; 4],
    /// Straight RGBA luminosity color.
    pub luminosity_color: [f32; 4],
    /// Straight RGBA fallback color when inactive or reduced-transparency.
    pub fallback_color: [f32; 4],
    /// Straight RGBA noise grain color.
    pub noise_color: [f32; 4],
    /// Tint opacity multiplier.
    pub tint_opacity: f32,
    /// Luminosity opacity multiplier.
    pub luminosity_opacity: f32,
    /// Overall material opacity multiplier.
    pub material_opacity: f32,
    /// Procedural noise opacity.
    pub noise_opacity: f32,
    /// Blur radius in pixels.
    pub blur_radius: f32,
    /// Dual-Kawase pyramid iterations (`1..5`).
    pub blur_iterations: u32,
    /// When `true`, uses Dual-Kawase blur pyramid; otherwise separable Gaussian blur.
    pub use_dual_kawase_blur: bool,
    /// Backdrop saturation boost.
    pub saturation: f32,
    /// Per-corner radii `(tl, tr, br, bl)` in pixels.
    pub corner_radii: [f32; 4],
    /// Noise origin offset in pixels.
    pub noise_origin: [f32; 2],
    /// Enables opaque fallback crossfade.
    pub use_fallback: bool,
    /// Target output pixel format.
    pub output_format: EffectPixelFormat,
}

impl Default for WinUiAcrylicOptions {
    fn default() -> Self {
        Self {
            tint_color: [0.96, 0.96, 0.96, 0.58],
            luminosity_color: [0.94, 0.94, 0.94, 0.74],
            fallback_color: [0.96, 0.96, 0.96, 1.0],
            noise_color: [1.0, 1.0, 1.0, 1.0],
            tint_opacity: 1.0,
            luminosity_opacity: 1.0,
            material_opacity: 1.0,
            noise_opacity: 0.0225,
            blur_radius: 30.0,
            blur_iterations: 2,
            use_dual_kawase_blur: true,
            saturation: 1.25,
            corner_radii: [8.0, 8.0, 8.0, 8.0],
            noise_origin: [0.0, 0.0],
            use_fallback: false,
            output_format: EffectPixelFormat::Rgba8Unorm,
        }
    }
}

/// Configuration for [`create_winui_mica`] and [`create_winui_mica_alt`].
#[derive(Debug, Clone)]
pub struct WinUiMicaOptions {
    /// Selects dark-theme palette defaults.
    pub dark_theme: bool,
    /// Selects MicaAlt variant.
    pub is_alt: bool,
    /// Optional tint color override.
    pub tint_color_override: Option<[f32; 4]>,
    /// Optional luminosity color override.
    pub luminosity_color_override: Option<[f32; 4]>,
    /// Optional inactive fallback color override.
    pub fallback_color_override: Option<[f32; 4]>,
    /// Tint opacity multiplier.
    pub tint_opacity: f32,
    /// Luminosity opacity multiplier.
    pub luminosity_opacity: f32,
    /// Backdrop saturation multiplier.
    pub saturation: f32,
    /// Subtle backdrop blur radius.
    pub blur_radius: f32,
    /// Dual-Kawase pyramid iterations (`1..5`).
    pub blur_iterations: u32,
    /// Enables inactive solid fallback.
    pub use_fallback: bool,
    /// Target output pixel format.
    pub output_format: EffectPixelFormat,
}

impl Default for WinUiMicaOptions {
    fn default() -> Self {
        Self {
            dark_theme: false,
            is_alt: false,
            tint_color_override: None,
            luminosity_color_override: None,
            fallback_color_override: None,
            tint_opacity: 1.0,
            luminosity_opacity: 1.0,
            saturation: 0.85,
            blur_radius: 24.0,
            blur_iterations: 1,
            use_fallback: false,
            output_format: EffectPixelFormat::Rgba8Unorm,
        }
    }
}

/// Configuration for [`create_macos26_liquid_glass`].
#[derive(Debug, Clone)]
pub struct LiquidGlassOptions {
    /// Adaptive glass tint RGBA.
    pub tint_color: [f32; 4],
    /// Opaque fallback RGBA used under ReduceTransparency.
    pub fallback_color: [f32; 4],
    /// Per-corner radii `(tl, tr, br, bl)` in pixels.
    pub corner_radii: [f32; 4],
    /// Backdrop Dual-Kawase blur radius.
    pub blur_radius: f32,
    /// Dual-Kawase pyramid iterations (`1..5`).
    pub blur_iterations: u32,
    /// Snell lens refraction displacement strength.
    pub refraction_strength: f32,
    /// RGB chromatic dispersion intensity along curved rims.
    pub chromatic_dispersion: f32,
    /// Schlick Fresnel grazing reflection intensity.
    pub fresnel_intensity: f32,
    /// Directional top-edge specular rim highlight intensity.
    pub specular_intensity: f32,
    /// Specular light angle in radians.
    pub specular_angle_radians: f32,
    /// Vibrancy saturation boost.
    pub vibrancy: f32,
    /// Smooth-minimum merge radius (`smin` `k`) in pixels for grouped glass.
    pub merge_smoothness: f32,
    /// Glass silhouette SDF mode.
    pub shape_kind: EffectGlassShapeKind,
    /// Up to 3 secondary normalized shapes `(cx, cy, half_w, half_h)` for `MergedSdf`.
    pub secondary_glass_rects: Vec<[f32; 4]>,
    /// Corner radius of secondary merged shapes in pixels.
    pub secondary_corner_radius: f32,
    /// Curved glass rim bezel thickness in pixels.
    pub rim_thickness: f32,
    /// Optical index of refraction (default `1.45`).
    pub index_of_refraction: f32,
    /// Overall opacity in `[0, 1]`.
    pub opacity: f32,
    /// Enables dark-mode adaptive tint/rim tuning.
    pub dark_mode: bool,
    /// Accessibility ReduceTransparency opaque fallback flag.
    pub reduce_transparency: bool,
    /// Accessibility IncreaseContrast crisp rim border flag.
    pub increase_contrast: bool,
    /// Target output pixel format.
    pub output_format: EffectPixelFormat,
}

impl Default for LiquidGlassOptions {
    fn default() -> Self {
        Self {
            tint_color: [0.95, 0.97, 1.0, 0.16],
            fallback_color: [0.92, 0.94, 0.97, 1.0],
            corner_radii: [22.0, 22.0, 22.0, 22.0],
            blur_radius: 14.0,
            blur_iterations: 2,
            refraction_strength: 0.65,
            chromatic_dispersion: 0.22,
            fresnel_intensity: 0.85,
            specular_intensity: 0.90,
            specular_angle_radians: -1.1,
            vibrancy: 1.28,
            merge_smoothness: 18.0,
            shape_kind: EffectGlassShapeKind::RoundedRect,
            secondary_glass_rects: Vec::new(),
            secondary_corner_radius: 14.0,
            rim_thickness: 18.0,
            index_of_refraction: 1.45,
            opacity: 1.0,
            dark_mode: false,
            reduce_transparency: false,
            increase_contrast: false,
            output_format: EffectPixelFormat::Rgba8Unorm,
        }
    }
}

/// Configuration for [`create_transition`].
#[derive(Debug, Clone)]
pub struct TransitionOptions {
    /// Transition mode.
    pub kind: EffectTransitionKind,
    /// Animated progress in `[0, 1]`.
    pub progress: f32,
    /// Feather smoothness width.
    pub smoothness: f32,
    /// Wipe angle in radians.
    pub wipe_angle_radians: f32,
    /// Peak blur radius in pixels for `BlurCrossFade`.
    pub blur_strength: f32,
    /// Binds child image slot 1 as mask texture.
    pub has_mask_image: bool,
    /// Enables per-pixel hash dissolve when `kind == Dissolve`.
    pub stochastic_dissolve: bool,
    /// Custom WGSL function when `kind == CustomWgsl`.
    pub custom_wgsl: Option<String>,
    /// Target output pixel format.
    pub output_format: EffectPixelFormat,
}

impl Default for TransitionOptions {
    fn default() -> Self {
        Self {
            kind: EffectTransitionKind::Dissolve,
            progress: 0.5,
            smoothness: 0.08,
            wipe_angle_radians: 0.0,
            blur_strength: 12.0,
            has_mask_image: false,
            stochastic_dissolve: false,
            custom_wgsl: None,
            output_format: EffectPixelFormat::Rgba8Unorm,
        }
    }
}

/// Configuration for [`create_video_filter_graph`].
#[derive(Debug, Clone)]
pub struct VideoFilterGraphOptions {
    /// Selects dual-plane NV12/P010 YUV source instead of single RGB `Content`.
    pub is_planar_yuv: bool,
    /// Distinguishes 10-bit P010 from 8-bit NV12.
    pub is_p010: bool,
    /// YCbCr matrix coefficients.
    pub yuv_color_space: EffectYuvColorSpace,
    /// Transfer function.
    pub transfer_function: EffectTransferFunction,
    /// Full-range vs studio-limited YUV levels.
    pub full_range: bool,
    /// SDR paper-white nits for PQ tone mapping.
    pub paper_white_nits: f32,
    /// Maximum HDR luminance in nits.
    pub hdr_max_nits: f32,
    /// Appends a [`EffectNodeKind::PqTonemap`](super::ir::EffectNodeKind::PqTonemap) stage.
    pub apply_pq_tonemap: bool,
    /// Emits linear scRGB FP16 instead of SDR sRGB from `PqTonemap`.
    pub output_scrgb: bool,
    /// Texture sampler mode.
    pub sampler_mode: EffectSamplerMode,
    /// Target output pixel format.
    pub output_format: EffectPixelFormat,
}

impl Default for VideoFilterGraphOptions {
    fn default() -> Self {
        Self {
            is_planar_yuv: false,
            is_p010: false,
            yuv_color_space: EffectYuvColorSpace::Bt709,
            transfer_function: EffectTransferFunction::Bt709,
            full_range: false,
            paper_white_nits: 200.0,
            hdr_max_nits: 1000.0,
            apply_pq_tonemap: false,
            output_scrgb: false,
            sampler_mode: EffectSamplerMode::LinearClamp,
            output_format: EffectPixelFormat::Rgba8Unorm,
        }
    }
}

/// Builds the canonical WinUI Acrylic effect graph:
/// Backdrop -> DualKawase/Gaussian blur -> single fused Luminosity + Color tint + Noise + Fallback + RoundedRect SDF pass.
#[must_use]
pub fn create_winui_acrylic(opts: &WinUiAcrylicOptions) -> EffectGraphDefinition {
    let mut b = EffectGraphBuilder::new("WinUiAcrylic", opts.output_format);
    let backdrop = b.add(|id| EffectNode::backdrop(id, EffectSamplerMode::LinearClamp));
    let blurred = if opts.use_dual_kawase_blur {
        b.add(|id| {
            EffectNode::dual_kawase_blur(
                id,
                backdrop,
                (opts.blur_radius * 0.1).max(0.5),
                opts.blur_iterations.clamp(1, MAX_DUAL_KAWASE_ITERATIONS),
            )
        })
    } else {
        b.add(|id| EffectNode::gaussian_blur(id, backdrop, (opts.blur_radius * 0.35).max(0.0)))
    };

    let sat = b.add(|id| EffectNode::saturation(id, blurred, opts.saturation));
    let lum_color = b.add(|id| {
        let a = (opts.luminosity_color[3] * opts.luminosity_opacity).clamp(0.0, 1.0);
        EffectNode::color_source(
            id,
            [
                opts.luminosity_color[0] * a,
                opts.luminosity_color[1] * a,
                opts.luminosity_color[2] * a,
                a,
            ],
        )
    });
    let lum_blend =
        b.add(|id| EffectNode::blend(id, sat, lum_color, EffectBlendMode::Luminosity, 1.0));
    let tint_color = b.add(|id| {
        let a = (opts.tint_color[3] * opts.tint_opacity).clamp(0.0, 1.0);
        EffectNode::color_source(
            id,
            [
                opts.tint_color[0] * a,
                opts.tint_color[1] * a,
                opts.tint_color[2] * a,
                a,
            ],
        )
    });
    let tint_blend =
        b.add(|id| EffectNode::blend(id, lum_blend, tint_color, EffectBlendMode::Color, 1.0));
    let noisy = b.add(|id| {
        EffectNode::material_noise(
            id,
            tint_blend,
            opts.noise_color,
            opts.noise_opacity,
            opts.noise_origin,
        )
    });
    let fb_src = b.add(|id| {
        let a = opts.fallback_color[3];
        EffectNode::color_source(
            id,
            [
                opts.fallback_color[0] * a,
                opts.fallback_color[1] * a,
                opts.fallback_color[2] * a,
                a,
            ],
        )
    });
    let fb_mix = b.add(|id| {
        EffectNode::cross_fade(id, noisy, fb_src, if opts.use_fallback { 1.0 } else { 0.0 })
    });
    let rounded = b.add(|id| {
        EffectNode::custom_wgsl_expr(
            id,
            fb_mix,
            "src * (eg_rounded_rect_coverage(uv, dims, p0) * clamp(p1.x, 0.0, 1.0))",
            opts.corner_radii,
            [opts.material_opacity, 0.0, 0.0, 0.0],
        )
    });
    b.build(rounded)
}

/// Builds the canonical WinUI Mica effect graph.
#[must_use]
pub fn create_winui_mica(opts: &WinUiMicaOptions) -> EffectGraphDefinition {
    build_mica(
        opts,
        if opts.is_alt {
            "WinUiMicaAlt"
        } else {
            "WinUiMica"
        },
    )
}

/// Builds the canonical WinUI MicaAlt effect graph.
#[must_use]
pub fn create_winui_mica_alt(opts: &WinUiMicaOptions) -> EffectGraphDefinition {
    let mut alt = opts.clone();
    alt.is_alt = true;
    build_mica(&alt, "WinUiMicaAlt")
}

fn build_mica(opts: &WinUiMicaOptions, label: &str) -> EffectGraphDefinition {
    let default_tint = match (opts.dark_theme, opts.is_alt) {
        (true, true) => [0.04, 0.04, 0.04, 0.52],
        (true, false) => [0.08, 0.08, 0.08, 0.62],
        (false, true) => [0.92, 0.92, 0.92, 0.48],
        (false, false) => [0.96, 0.96, 0.96, 0.55],
    };
    let default_lum = match (opts.dark_theme, opts.is_alt) {
        (true, true) => [0.09, 0.09, 0.09, 0.74],
        (true, false) => [0.13, 0.13, 0.13, 0.82],
        (false, true) => [0.90, 0.90, 0.90, 0.68],
        (false, false) => [0.94, 0.94, 0.94, 0.76],
    };
    let default_fb = match (opts.dark_theme, opts.is_alt) {
        (true, true) => [0.08, 0.08, 0.08, 1.0],
        (true, false) => [0.13, 0.13, 0.13, 1.0],
        (false, true) => [0.91, 0.91, 0.91, 1.0],
        (false, false) => [0.94, 0.94, 0.94, 1.0],
    };

    let tint = opts.tint_color_override.unwrap_or(default_tint);
    let lum = opts.luminosity_color_override.unwrap_or(default_lum);
    let fb = opts.fallback_color_override.unwrap_or(default_fb);

    let mut b = EffectGraphBuilder::new(label, opts.output_format);
    let backdrop = b.add(|id| EffectNode::backdrop(id, EffectSamplerMode::LinearClamp));
    let blurred = b.add(|id| {
        EffectNode::dual_kawase_blur(
            id,
            backdrop,
            (opts.blur_radius * 0.125).max(0.5),
            opts.blur_iterations.clamp(1, MAX_DUAL_KAWASE_ITERATIONS),
        )
    });
    let sat = b.add(|id| EffectNode::saturation(id, blurred, opts.saturation));
    let lum_src = b.add(|id| {
        let a = (lum[3] * opts.luminosity_opacity).clamp(0.0, 1.0);
        EffectNode::color_source(id, [lum[0] * a, lum[1] * a, lum[2] * a, a])
    });
    let lum_blend =
        b.add(|id| EffectNode::blend(id, sat, lum_src, EffectBlendMode::Luminosity, 1.0));
    let tint_src = b.add(|id| {
        let a = (tint[3] * opts.tint_opacity).clamp(0.0, 1.0);
        EffectNode::color_source(id, [tint[0] * a, tint[1] * a, tint[2] * a, a])
    });
    let tint_blend =
        b.add(|id| EffectNode::blend(id, lum_blend, tint_src, EffectBlendMode::Color, 1.0));
    let fb_src = b.add(|id| {
        EffectNode::color_source(id, [fb[0] * fb[3], fb[1] * fb[3], fb[2] * fb[3], fb[3]])
    });
    let out = b.add(|id| {
        EffectNode::cross_fade(
            id,
            tint_blend,
            fb_src,
            if opts.use_fallback { 1.0 } else { 0.0 },
        )
    });
    b.build(out)
}

/// Builds the canonical macOS 26 Liquid Glass effect graph:
/// Backdrop -> DualKawase pyramid -> LiquidGlassRefraction (SDF/Snell/dispersion/Fresnel/specular/fallback).
#[must_use]
pub fn create_macos26_liquid_glass(opts: &LiquidGlassOptions) -> EffectGraphDefinition {
    let mut b = EffectGraphBuilder::new("MacOs26LiquidGlass", opts.output_format);
    let backdrop = b.add(|id| EffectNode::backdrop(id, EffectSamplerMode::LinearClamp));
    let blurred = b.add(|id| {
        EffectNode::dual_kawase_blur(
            id,
            backdrop,
            (opts.blur_radius * 0.14).max(0.5),
            opts.blur_iterations.clamp(1, MAX_DUAL_KAWASE_ITERATIONS),
        )
    });
    let glass = b.add(|id| {
        EffectNode::liquid_glass_refraction(
            id,
            blurred,
            opts.tint_color,
            opts.fallback_color,
            opts.corner_radii,
            opts.refraction_strength,
            opts.chromatic_dispersion,
            opts.fresnel_intensity,
            opts.specular_intensity,
            opts.specular_angle_radians,
            opts.vibrancy,
            opts.merge_smoothness,
            opts.shape_kind,
            opts.reduce_transparency,
            opts.increase_contrast,
            opts.dark_mode,
            &opts.secondary_glass_rects,
            opts.secondary_corner_radius,
            opts.opacity,
            opts.rim_thickness,
            opts.index_of_refraction,
        )
    });
    b.build(glass)
}

/// Builds a canonical animated transition effect graph (`Dissolve`, `Mask`, `Wipe`, `BlurCrossFade`, or `CustomWgsl`).
#[must_use]
pub fn create_transition(opts: &TransitionOptions) -> EffectGraphDefinition {
    let mut b = EffectGraphBuilder::new(format!("Transition_{:?}", opts.kind), opts.output_format);
    let from = b.add(|id| EffectNode::content(id, EffectSamplerMode::LinearClamp));
    let to = b.add(|id| EffectNode::image(id, 0, EffectSamplerMode::LinearClamp));
    let mask = if opts.has_mask_image || opts.kind == EffectTransitionKind::Mask {
        Some(b.add(|id| EffectNode::image(id, 1, EffectSamplerMode::LinearClamp)))
    } else {
        None
    };
    let tr = b.add(|id| {
        EffectNode::shader_transition(
            id,
            from,
            to,
            opts.kind,
            opts.progress,
            opts.smoothness,
            opts.wipe_angle_radians,
            opts.blur_strength,
            mask,
            opts.custom_wgsl.clone(),
            opts.stochastic_dissolve,
        )
    });
    b.build(tr)
}

/// Builds a planar NV12/P010 or RGB video filter graph with arbitrary composed filter stages.
#[must_use]
pub fn create_video_filter_graph<F>(
    opts: &VideoFilterGraphOptions,
    stages: impl IntoIterator<Item = F>,
) -> EffectGraphDefinition
where
    F: FnOnce(u32, u32) -> EffectNode,
{
    let mut b = EffectGraphBuilder::new("VideoFilterGraph", opts.output_format);
    let mut current = if opts.is_planar_yuv {
        let yuv = b.add(|id| {
            let mut n = EffectNode::planar_yuv(
                id,
                opts.yuv_color_space,
                opts.transfer_function,
                opts.full_range,
                opts.hdr_max_nits,
                opts.paper_white_nits,
                opts.is_p010,
            );
            n.sampler_mode = opts.sampler_mode;
            n
        });
        let mut rgb =
            b.add(|id| EffectNode::yuv_to_rgb(id, yuv, opts.yuv_color_space, opts.full_range));
        if opts.apply_pq_tonemap || opts.transfer_function == EffectTransferFunction::Pq {
            let prev = rgb;
            rgb = b.add(|id| {
                EffectNode::pq_tonemap(
                    id,
                    prev,
                    opts.paper_white_nits,
                    opts.hdr_max_nits,
                    opts.output_scrgb,
                )
            });
        }
        rgb
    } else {
        b.add(|id| EffectNode::content(id, opts.sampler_mode))
    };

    for stage in stages {
        let prev = current;
        current = b.add(|id| stage(id, prev));
    }

    b.build(current)
}
