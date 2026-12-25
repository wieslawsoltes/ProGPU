//! Pure-Rust HDR compositing (scRGB `RGBA16_FLOAT` & HDR10 ST.2084 PQ BT.2020 `RGB10A2_UNORM`),
//! AMD FSR 4.1.2 / Lite & Frame-Gen HUD-less overlay policy, and Accessibility Color-Vision
//! Daltonization/Simulation parity module (Issue #1731, Epic E3.1-E3.5).

/// HDR target color space selector matching `progpu_native_hdr_color_space`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum HdrColorSpace {
    /// Standard 8-bit sRGB / SDR target.
    #[default]
    SdrSrgb = 0,
    /// Linear extended-range scRGB (`RGBA16_FLOAT`, where `1.0` = 80 nits).
    ScRgbLinear = 1,
    /// HDR10 SMPTE ST.2084 PQ with ITU-R BT.2020 primaries (`RGB10A2_UNORM`).
    Hdr10PqBt2020 = 2,
}

/// UI compositing placement relative to a host game engine's HDR tonemapper.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum HdrCompositeMode {
    /// Composite crisp HUD/menus after game tonemapping using `paper_white_nits`.
    #[default]
    PostTonemapOverlay = 0,
    /// Render diegetic/in-world UI before tonemapping into the scene linear buffer.
    PreTonemapDiegetic = 1,
}

/// HDR UI compositing parameters matching `progpu_native_hdr_options`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct HdrOptions {
    /// Active HDR color space.
    pub color_space: HdrColorSpace,
    /// Post-tonemap HUD vs pre-tonemap diegetic mode.
    pub composite_mode: HdrCompositeMode,
    /// SDR UI paper-white luminance in nits (`80.0..=1000.0`, default `200.0`).
    pub paper_white_nits: f32,
    /// Mastering/display peak luminance in nits (`80.0..=10000.0`, default `1000.0`).
    pub max_luminance_nits: f32,
    /// Display minimum black level in nits (`>= 0.0`, default `0.005`).
    pub min_luminance_nits: f32,
    /// Optional explicit scRGB white scale override (`0.0` derives `paper_white_nits / 80.0`).
    pub sdr_white_scale_override: f32,
}

impl Default for HdrOptions {
    fn default() -> Self {
        Self {
            color_space: HdrColorSpace::SdrSrgb,
            composite_mode: HdrCompositeMode::PostTonemapOverlay,
            paper_white_nits: 200.0,
            max_luminance_nits: 1000.0,
            min_luminance_nits: 0.005,
            sdr_white_scale_override: 0.0,
        }
    }
}

impl HdrOptions {
    /// Returns true if all luminance parameters are finite and in valid hardware bounds.
    #[must_use]
    pub fn is_valid(&self) -> bool {
        self.paper_white_nits.is_finite()
            && self.max_luminance_nits.is_finite()
            && self.min_luminance_nits.is_finite()
            && self.sdr_white_scale_override.is_finite()
            && (80.0..=1000.0).contains(&self.paper_white_nits)
            && (80.0..=10000.0).contains(&self.max_luminance_nits)
            && self.min_luminance_nits >= 0.0
            && self.min_luminance_nits < self.max_luminance_nits
            && self.sdr_white_scale_override >= 0.0
    }

    /// Computes the effective linear scRGB white multiplier (`paper_white_nits / 80.0`).
    #[must_use]
    pub fn effective_scrgb_white_scale(&self) -> f32 {
        if self.sdr_white_scale_override > 0.0 {
            self.sdr_white_scale_override
        } else {
            self.paper_white_nits.clamp(80.0, 1000.0) / 80.0
        }
    }
}

/// AMD FSR 4.1.2 / Lite & Frame-Generation UI overlay mode matching `progpu_native_fsr_mode`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum FsrUpscaleMode {
    /// Standard direct compositing without temporal upscaler coordination.
    #[default]
    Off = 0,
    /// Post-upscale full-resolution HUD overlay (`LoadOp::Load` over FSR 4.1.2 output).
    Fsr412PostUpscale = 1,
    /// Handheld RDNA 3.5 / Xbox Ally preset (FSR 4.1.2 Lite + aggressive reactive mask).
    Fsr412LiteHandheld = 2,
    /// Frame-Generation HUD-less overlay with dirty-generation skip on interpolated frames.
    FrameGenHudlessOverlay = 3,
}

/// Upscaling & Frame-Generation UI coordination options matching `progpu_native_upscale_options`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct UpscaleOptions {
    /// Active FSR / Frame-Gen compositing mode.
    pub mode: FsrUpscaleMode,
    /// Emit optional MRT `R8_UNORM` reactive mask via `NativeFsrReactiveMask.wgsl`.
    pub emit_reactive_mask: bool,
    /// Skip re-recording UI commands on interpolated frames when `hud_layer_generation` is unchanged.
    pub skip_clean_frames: bool,
    /// Preserve the host upscaled 3D target with `LoadOp::Load` (never clear).
    pub preserve_upscaled_target: bool,
    /// Reactive mask alpha multiplier in `0.0..=1.0`.
    pub reactive_mask_strength: f32,
    /// Monotonic generation token of the retained UI HUD surface.
    pub hud_layer_generation: u64,
}

impl Default for UpscaleOptions {
    fn default() -> Self {
        Self {
            mode: FsrUpscaleMode::Off,
            emit_reactive_mask: false,
            skip_clean_frames: false,
            preserve_upscaled_target: true,
            reactive_mask_strength: 1.0,
            hud_layer_generation: 0,
        }
    }
}

impl UpscaleOptions {
    /// Returns true if `reactive_mask_strength` is finite and within `[0.0, 1.0]`.
    #[must_use]
    pub fn is_valid(&self) -> bool {
        self.reactive_mask_strength.is_finite()
            && (0.0..=1.0).contains(&self.reactive_mask_strength)
    }

    /// Returns true when a Frame-Gen HUD-less overlay frame can reuse the previous HUD surface
    /// at ~0.0 ms GPU cost without re-rendering UI geometry.
    #[must_use]
    pub const fn should_skip_hudless_frame(&self, last_rendered_generation: u64) -> bool {
        matches!(self.mode, FsrUpscaleMode::FrameGenHudlessOverlay)
            && self.skip_clean_frames
            && self.hud_layer_generation != 0
            && self.hud_layer_generation == last_rendered_generation
    }
}

/// Color-vision deficiency accessibility filter mode matching `progpu_native_color_vision_mode`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum ColorVisionMode {
    /// No color-vision post-process filter.
    #[default]
    None = 0,
    /// Red-blindness (L-cone deficiency).
    Protanopia = 1,
    /// Green-blindness (M-cone deficiency).
    Deuteranopia = 2,
    /// Blue-yellow blindness (S-cone deficiency).
    Tritanopia = 3,
    /// Monochromacy (Rec.709 luminance).
    Achromatopsia = 4,
}

/// Color-vision post-process configuration matching `progpu_native_color_vision_options`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ColorVisionOptions {
    /// Active color-vision deficiency type.
    pub mode: ColorVisionMode,
    /// When true, renders a CVD simulation preview; when false, applies Daltonization correction.
    pub simulate: bool,
    /// Effect strength in `0.0..=1.0`.
    pub severity: f32,
}

impl Default for ColorVisionOptions {
    fn default() -> Self {
        Self {
            mode: ColorVisionMode::None,
            simulate: false,
            severity: 1.0,
        }
    }
}

impl ColorVisionOptions {
    /// Returns true if `severity` is finite and within `[0.0, 1.0]`.
    #[must_use]
    pub fn is_valid(&self) -> bool {
        self.severity.is_finite() && (0.0..=1.0).contains(&self.severity)
    }
}

/// Exact IEC 61966-2-1 sRGB EOTF matching `NativeHdrComposite.wgsl`.
#[must_use]
pub fn srgb_to_linear(c: f32) -> f32 {
    let clamped = c.max(0.0);
    if clamped <= 0.04045 {
        clamped / 12.92
    } else {
        ((clamped + 0.055) / 1.055).powf(2.4)
    }
}

/// Exact ITU-R BT.709 linear RGB to BT.2020 linear RGB gamut conversion matching `NativeHdrComposite.wgsl`.
#[must_use]
pub fn bt709_to_bt2020(rgb: [f32; 3]) -> [f32; 3] {
    [
        (0.627_403_9 * rgb[0] + 0.329_283_0 * rgb[1] + 0.043_313_1 * rgb[2]).max(0.0),
        (0.069_097_3 * rgb[0] + 0.919_540_4 * rgb[1] + 0.011_362_3 * rgb[2]).max(0.0),
        (0.016_391_4 * rgb[0] + 0.088_013_3 * rgb[1] + 0.895_595_3 * rgb[2]).max(0.0),
    ]
}

/// Exact SMPTE ST.2084 PQ OETF mapping absolute nits `[0, 10000]` into `[0, 1]`.
#[must_use]
pub fn linear_nits_to_st2084_pq(nits: f32) -> f32 {
    let y = (nits / 10_000.0).clamp(0.0, 1.0);
    const M1: f32 = 0.159_301_76;
    const M2: f32 = 78.843_75;
    const C1: f32 = 0.835_937_5;
    const C2: f32 = 18.851_562;
    const C3: f32 = 18.687_5;
    let ym1 = y.powf(M1);
    ((C1 + C2 * ym1) / (1.0 + C3 * ym1)).powf(M2)
}

/// Converts sRGB `[0, 1]` straight RGB into linear scRGB scaled by `paper_white_nits / 80.0`.
#[must_use]
pub fn scrgb_from_srgb_nits(
    srgb: [f32; 3],
    paper_white_nits: f32,
    max_luminance_nits: f32,
) -> [f32; 3] {
    let scale = paper_white_nits.clamp(80.0, 1000.0) / 80.0;
    let cap = max_luminance_nits.clamp(80.0, 10_000.0) / 80.0;
    [
        (srgb_to_linear(srgb[0]) * scale).min(cap),
        (srgb_to_linear(srgb[1]) * scale).min(cap),
        (srgb_to_linear(srgb[2]) * scale).min(cap),
    ]
}

/// Applies Vienot/Brettel color-vision simulation or Daltonization correction matching `NativeColorVisionPostProcess.wgsl`.
#[must_use]
pub fn apply_color_vision_rgb(rgb: [f32; 3], options: ColorVisionOptions) -> [f32; 3] {
    let sev = options.severity.clamp(0.0, 1.0);
    if options.mode == ColorVisionMode::None || sev <= 1e-5 {
        return rgb;
    }
    let s = [
        rgb[0].clamp(0.0, 1.0),
        rgb[1].clamp(0.0, 1.0),
        rgb[2].clamp(0.0, 1.0),
    ];
    let sim = match options.mode {
        ColorVisionMode::None => s,
        ColorVisionMode::Protanopia => [
            (0.152_286 * s[0] + 1.052_583 * s[1] - 0.204_868 * s[2]).clamp(0.0, 1.0),
            (0.114_503 * s[0] + 0.786_281 * s[1] + 0.099_216 * s[2]).clamp(0.0, 1.0),
            (-0.003_882 * s[0] - 0.048_116 * s[1] + 1.051_998 * s[2]).clamp(0.0, 1.0),
        ],
        ColorVisionMode::Deuteranopia => [
            (0.367_322 * s[0] + 0.860_646 * s[1] - 0.227_968 * s[2]).clamp(0.0, 1.0),
            (0.280_085 * s[0] + 0.672_501 * s[1] + 0.047_413 * s[2]).clamp(0.0, 1.0),
            (-0.011_820 * s[0] + 0.042_940 * s[1] + 0.968_881 * s[2]).clamp(0.0, 1.0),
        ],
        ColorVisionMode::Tritanopia => [
            (1.255_528 * s[0] - 0.076_749 * s[1] - 0.178_779 * s[2]).clamp(0.0, 1.0),
            (-0.078_411 * s[0] + 0.930_809 * s[1] + 0.147_602 * s[2]).clamp(0.0, 1.0),
            (0.004_733 * s[0] + 0.691_367 * s[1] + 0.303_900 * s[2]).clamp(0.0, 1.0),
        ],
        ColorVisionMode::Achromatopsia => {
            let luma = (0.2126 * s[0] + 0.7152 * s[1] + 0.0722 * s[2]).clamp(0.0, 1.0);
            [luma, luma, luma]
        }
    };
    let target = if options.simulate {
        sim
    } else {
        let err = [s[0] - sim[0], s[1] - sim[1], s[2] - sim[2]];
        [
            s[0],
            (s[1] + 0.7 * err[0] + err[1]).clamp(0.0, 1.0),
            (s[2] + 0.7 * err[0] + err[2]).clamp(0.0, 1.0),
        ]
    };
    [
        s[0] + (target[0] - s[0]) * sev,
        s[1] + (target[1] - s[1]) * sev,
        s[2] + (target[2] - s[2]) * sev,
    ]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hdr_scrgb_and_pq_math_matches_standards() {
        let scrgb = scrgb_from_srgb_nits([1.0, 1.0, 1.0], 200.0, 1000.0);
        assert!((scrgb[0] - 2.5).abs() < 1e-4);
        let bt2020_white = bt709_to_bt2020([1.0, 1.0, 1.0]);
        for ch in bt2020_white {
            assert!((ch - 1.0).abs() < 1e-4);
        }
        // ST.2084 PQ: 0 nits -> c1^m2 (~7.31e-7, quantizes to 0 in 10-bit), 200 nits -> ~0.5807, 10000 nits -> 1.0
        let pq0 = linear_nits_to_st2084_pq(0.0);
        assert!(pq0 < 1e-6 && (pq0 * 1023.0).round() == 0.0);
        assert!((linear_nits_to_st2084_pq(200.0) - 0.5807).abs() < 0.01);
        assert!((linear_nits_to_st2084_pq(10_000.0) - 1.0).abs() < 1e-4);
    }

    #[test]
    fn fsr_frame_gen_hudless_skips_unchanged_generation() {
        let opts = UpscaleOptions {
            mode: FsrUpscaleMode::FrameGenHudlessOverlay,
            emit_reactive_mask: true,
            skip_clean_frames: true,
            preserve_upscaled_target: true,
            reactive_mask_strength: 0.9,
            hud_layer_generation: 42,
        };
        assert!(opts.is_valid());
        assert!(opts.should_skip_hudless_frame(42));
        assert!(!opts.should_skip_hudless_frame(41));
    }

    #[test]
    fn color_vision_simulation_and_daltonization_stay_in_unit_range() {
        for mode in [
            ColorVisionMode::Protanopia,
            ColorVisionMode::Deuteranopia,
            ColorVisionMode::Tritanopia,
            ColorVisionMode::Achromatopsia,
        ] {
            for simulate in [false, true] {
                let out = apply_color_vision_rgb(
                    [0.9, 0.2, 0.1],
                    ColorVisionOptions {
                        mode,
                        simulate,
                        severity: 1.0,
                    },
                );
                assert!(out.iter().all(|c| (0.0..=1.0).contains(c)));
            }
        }
        let achrom = apply_color_vision_rgb(
            [1.0, 0.0, 0.0],
            ColorVisionOptions {
                mode: ColorVisionMode::Achromatopsia,
                simulate: true,
                severity: 1.0,
            },
        );
        assert!((achrom[0] - 0.2126).abs() < 1e-4);
        assert!((achrom[0] - achrom[1]).abs() < 1e-6);
    }
}
