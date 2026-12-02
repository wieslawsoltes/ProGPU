//! Pointer-free parameter records for the native layer-effect entry points.
use super::*;

/// Maximum original light records in one lighting pass.
pub const LAYER_EFFECT_MAX_LIGHTS: usize = 8;
/// Fixed convolution element capacity.
pub const LAYER_EFFECT_MAX_KERNEL_ELEMENTS: usize = 25;
/// Maximum admitted convolution width or height.
pub const LAYER_EFFECT_MAX_KERNEL_SIDE: u32 = 5;
/// Maximum bound image inputs in a layer program.
pub const LAYER_EFFECT_MAX_PROGRAM_IMAGES: usize = 8;

/// Matrix flag indicating a premultiplied input color.
pub const LAYER_COLOR_MATRIX_PREMULTIPLIED_INPUT: u32 = 1;
/// Convolution flag retaining unfiltered center alpha.
pub const LAYER_CONVOLUTION_KEEP_ALPHA: u32 = 1;
/// Convolution flag extending the edge texels.
pub const LAYER_CONVOLUTION_REPEAT_EDGES: u32 = 2;
/// Composite operation using an original blend mode.
pub const LAYER_COMPOSITE_BLEND: u32 = 0;
/// Composite operation using the four original coefficients.
pub const LAYER_COMPOSITE_ARITHMETIC: u32 = 1;
/// Composite operation using inverted mask coverage.
pub const LAYER_COMPOSITE_MASK_INVERT: u32 = 2;
/// Layer composite blend mode for Dissolve.
pub const LAYER_BLEND_DISSOLVE: u32 = 4;
/// Layer composite blend mode for Linear Burn.
pub const LAYER_BLEND_LINEAR_BURN: u32 = 6;
/// Layer composite blend mode for Darker Color.
pub const LAYER_BLEND_DARKER_COLOR: u32 = 7;
/// Layer composite blend mode for Lighter Color.
pub const LAYER_BLEND_LIGHTER_COLOR: u32 = 8;
/// Layer composite blend mode for Vivid Light.
pub const LAYER_BLEND_VIVID_LIGHT: u32 = 14;
/// Layer composite blend mode for Linear Light.
pub const LAYER_BLEND_LINEAR_LIGHT: u32 = 15;
/// Layer composite blend mode for Pin Light.
pub const LAYER_BLEND_PIN_LIGHT: u32 = 16;
/// Layer composite blend mode for Hard Mix.
pub const LAYER_BLEND_HARD_MIX: u32 = 17;
/// Layer composite blend mode for Subtract.
pub const LAYER_BLEND_SUBTRACT: u32 = 24;
/// Layer composite blend mode for Division.
pub const LAYER_BLEND_DIVISION: u32 = 25;
/// Positional point-light record.
pub const LAYER_LIGHT_POINT: u32 = 1;
/// Positional spot-light record with directional cone falloff.
pub const LAYER_LIGHT_SPOT: u32 = 2;
/// Lighting output using the original fill policy.
pub const LAYER_LIGHTING_FILL: u32 = 0;
/// Lighting output multiplied by the original sampled color.
pub const LAYER_LIGHTING_MULTIPLY: u32 = 1;

record!(
    /// Each row contributes one input channel to all outputs. Row four adds offsets.
    LayerColorMatrix, 88, {
        struct_size: u32, flags: u32, rows: [[f32; 4]; 5],
    }
);
record!(
    /// Original fixed kernel inventory. The shader reverses the selected kernel.
    LayerConvolution, 128, {
        struct_size: u32, flags: u32, columns: u32, rows: u32, gain: f32, bias: f32,
        elements: [f32; LAYER_EFFECT_MAX_KERNEL_ELEMENTS], reserved: u32,
    }
);
record!(
    /// Composite two premultiplied inputs. The Dissolve grid is in drawing coordinates.
    LayerComposite, 80, {
        struct_size: u32, operation: u32, blend_mode: u32, grid_columns: u32, grid_rows: u32,
        reserved: u32, k: [f32; 4], grid: ImageRect, pixel_to_drawing: Affine2d,
    }
);
record!(
    /// A point or spot light. Each `to_light` row maps drawing coordinates to x, y or w.
    LayerLight, 120, {
        kind: u32, has_max_cutoff: u32, cos_inner_cone: f32, cos_outer_cone: f32,
        color: [f32; 3], outer_color: [f32; 3], position: [f32; 3], direction: [f32; 3],
        attenuation_constant: f32, attenuation_linear: f32, attenuation_quadratic: f32,
        min_cutoff: f32, max_cutoff: f32, to_light: [[f32; 3]; 3],
    }
);
record!(
    /// Original flat +Z lighting pass, with a selected prefix of the light array.
    LayerLighting, 1032, {
        struct_size: u32, output: u32, light_count: u32, origin_x: u32, origin_y: u32,
        constant_light: [f32; 3], diffuse: f32, specular: f32, shine: f32, max_factor: f32,
        pixel_to_drawing: Affine2d, lights: [LayerLight; LAYER_EFFECT_MAX_LIGHTS],
    }
);
record!(
    /// Multiply a layer by the second input's factors inside their unit square.
    LayerFactorMultiply, 32, {
        struct_size: u32, scale: f32, pixel_to_unit: Affine2d,
    }
);
record!(
    /// Original backdrop-material noise over an independently placed device frame.
    LayerMaterialNoise, 28, {
        struct_size: u32, opacity: f32, color: [f32; 3], origin_x: f32, origin_y: f32,
    }
);
