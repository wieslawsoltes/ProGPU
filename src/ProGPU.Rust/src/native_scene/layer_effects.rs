//! Native pixel-layer effects on submitted device work. This API acts on actual
//! attachments and can use existing pooled layer targets or caller-owned targets.
use super::wire::{
    Affine2d, LAYER_BLEND_DISSOLVE, LAYER_COLOR_MATRIX_PREMULTIPLIED_INPUT, LAYER_COMPOSITE_BLEND,
    LAYER_COMPOSITE_MASK_INVERT, LAYER_CONVOLUTION_KEEP_ALPHA, LAYER_CONVOLUTION_REPEAT_EDGES,
    LAYER_EFFECT_MAX_KERNEL_SIDE, LAYER_EFFECT_MAX_LIGHTS, LAYER_LIGHT_POINT, LAYER_LIGHT_SPOT,
    LAYER_LIGHTING_MULTIPLY, LayerColorMatrix, LayerComposite, LayerConvolution,
    LayerFactorMultiply, LayerLighting, LayerMaterialNoise,
};
use crate::Error;
const PARAMETER_VECTORS: usize = 88;

#[cfg(feature = "gpu")]
mod gpu;
#[cfg(feature = "gpu")]
pub use gpu::{
    NativeLayerEffectError, NativeLayerEffectProgram, NativeLayerEffectRenderer,
    NativeLayerEffectSubmission, NativeLayerEffectTarget,
};

/// Built-in operations implemented by the canonical LayerEffects shader.
#[derive(Clone, Copy, Debug)]
pub enum NativeLayerEffect<'a> {
    /// Apply the five source color transform rows to the sampled content.
    ColorMatrix(&'a LayerColorMatrix),
    /// Convolve the sampled content with the source kernel and edge policy.
    Convolution(&'a LayerConvolution),
    /// Composite two content inputs with the original operation and grid.
    Composite(&'a LayerComposite),
    /// Evaluate the source lights and optionally modulate the sampled content.
    Lighting(&'a LayerLighting),
    /// Multiply content by a second input's factors in the source unit frame.
    FactorMultiply(&'a LayerFactorMultiply),
    /// Produce material noise from the supplied color, opacity, and origin.
    MaterialNoise(&'a LayerMaterialNoise),
}

/// Exact parameter block shared by all six canonical fragment entry points.
#[derive(Clone, Debug)]
pub struct NativeLayerEffectParameters {
    vectors: [[f32; 4]; PARAMETER_VECTORS],
}

impl NativeLayerEffectParameters {
    /// Number of four-component vectors in the built-in shader uniform.
    pub const VECTOR_COUNT: usize = PARAMETER_VECTORS;
    /// Size in bytes of the uniform buffer binding.
    pub const BYTE_SIZE: usize = Self::VECTOR_COUNT * 16;
    const LIGHT_START: usize = 6;
    const LIGHT_VECTORS: usize = 10;

    /// Borrow the packed vectors in their shader binding order.
    pub fn vectors(&self) -> &[[f32; 4]; Self::VECTOR_COUNT] {
        &self.vectors
    }

    /// Encode the exact uniform bytes in little-endian component order.
    pub fn to_bytes(&self) -> [u8; Self::BYTE_SIZE] {
        let mut bytes = [0; Self::BYTE_SIZE];
        for (destination, value) in bytes.chunks_exact_mut(4).zip(self.vectors.iter().flatten()) {
            destination.copy_from_slice(&value.to_le_bytes());
        }
        bytes
    }

    fn put_rows(&mut self, start: usize, matrix: Affine2d) {
        self.vectors[start] = [matrix.m11, matrix.m21, matrix.m31, 0.0];
        self.vectors[start + 1] = [matrix.m12, matrix.m22, matrix.m32, 0.0];
    }
}

impl NativeLayerEffect<'_> {
    /// Admit the original descriptor and input-presence requirements without GPU work.
    pub fn parameters(
        &self,
        area: [u32; 2],
        has_input: [bool; 2],
    ) -> Result<NativeLayerEffectParameters, Error> {
        if area.contains(&0) {
            return Err(Error::InvalidInput);
        }
        let mut block = NativeLayerEffectParameters {
            vectors: [[0.0; 4]; NativeLayerEffectParameters::VECTOR_COUNT],
        };
        block.vectors[0][..2].copy_from_slice(&area.map(|value| value as f32));
        match *self {
            Self::ColorMatrix(matrix) => {
                if matrix.struct_size < LayerColorMatrix::WIRE_SIZE as u32
                    || !has_input[0]
                    || !matrix.rows.iter().copied().all(finite)
                {
                    return Err(Error::InvalidInput);
                }
                block.vectors[0][2] =
                    flag(matrix.flags & LAYER_COLOR_MATRIX_PREMULTIPLIED_INPUT != 0);
                block.vectors[1..6].copy_from_slice(&matrix.rows);
            }
            Self::Convolution(convolution) => {
                if convolution.struct_size < LayerConvolution::WIRE_SIZE as u32
                    || !has_input[0]
                    || !(1..=LAYER_EFFECT_MAX_KERNEL_SIDE).contains(&convolution.columns)
                    || !(1..=LAYER_EFFECT_MAX_KERNEL_SIDE).contains(&convolution.rows)
                    || !finite([convolution.gain, convolution.bias])
                    || !finite(convolution.elements)
                {
                    return Err(Error::InvalidInput);
                }
                block.vectors[0][2] = convolution.columns as f32;
                block.vectors[0][3] = convolution.rows as f32;
                block.vectors[1] = [
                    convolution.gain,
                    convolution.bias,
                    flag(convolution.flags & LAYER_CONVOLUTION_KEEP_ALPHA != 0),
                    flag(convolution.flags & LAYER_CONVOLUTION_REPEAT_EDGES != 0),
                ];
                for (index, &element) in convolution.elements.iter().enumerate() {
                    block.vectors[2 + index / 4][index % 4] = element;
                }
            }
            Self::Composite(composite) => {
                let grid = [
                    composite.grid.x,
                    composite.grid.y,
                    composite.grid.width,
                    composite.grid.height,
                ];
                if composite.struct_size < LayerComposite::WIRE_SIZE as u32
                    || has_input != [true, true]
                    || composite.operation > LAYER_COMPOSITE_MASK_INVERT
                    || !finite(composite.k)
                    || !finite_affine(composite.pixel_to_drawing)
                    || !finite(grid)
                {
                    return Err(Error::InvalidInput);
                }
                if composite.operation == LAYER_COMPOSITE_BLEND
                    && composite.blend_mode == LAYER_BLEND_DISSOLVE
                    && (composite.grid_columns == 0
                        || composite.grid_rows == 0
                        || grid[2] <= 0.0
                        || grid[3] <= 0.0)
                {
                    return Err(Error::InvalidInput);
                }
                block.vectors[0][2] = composite.operation as f32;
                block.vectors[0][3] = composite.blend_mode as f32;
                block.vectors[1] = composite.k;
                block.vectors[2] = grid;
                block.vectors[3] = [
                    composite.grid_columns as f32,
                    composite.grid_rows as f32,
                    0.0,
                    0.0,
                ];
                block.put_rows(4, composite.pixel_to_drawing);
            }
            Self::Lighting(lighting) => pack_lighting(&mut block, lighting, has_input[0])?,
            Self::FactorMultiply(factors) => {
                if factors.struct_size < LayerFactorMultiply::WIRE_SIZE as u32
                    || has_input != [true, true]
                    || !factors.scale.is_finite()
                    || !finite_affine(factors.pixel_to_unit)
                {
                    return Err(Error::InvalidInput);
                }
                block.vectors[0][2] = factors.scale;
                block.put_rows(1, factors.pixel_to_unit);
            }
            Self::MaterialNoise(noise) => {
                if noise.struct_size < LayerMaterialNoise::WIRE_SIZE as u32
                    || !(0.0..=1.0).contains(&noise.opacity)
                    || !finite(noise.color)
                    || !finite([noise.origin_x, noise.origin_y])
                {
                    return Err(Error::InvalidInput);
                }
                block.vectors[0][2] = noise.opacity;
                block.vectors[1] = extend(noise.color, 1.0);
                block.vectors[2] = [noise.origin_x, noise.origin_y, 0.0, 0.0];
            }
        }
        Ok(block)
    }
}

fn pack_lighting(
    block: &mut NativeLayerEffectParameters,
    lighting: &LayerLighting,
    has_input: bool,
) -> Result<(), Error> {
    let multiply = lighting.output == LAYER_LIGHTING_MULTIPLY;
    if lighting.struct_size < LayerLighting::WIRE_SIZE as u32
        || lighting.output > LAYER_LIGHTING_MULTIPLY
        || (multiply && !has_input)
        || lighting.light_count > LAYER_EFFECT_MAX_LIGHTS as u32
        || !finite(lighting.constant_light)
        || !finite([
            lighting.diffuse,
            lighting.specular,
            lighting.shine,
            lighting.max_factor,
        ])
        || !finite_affine(lighting.pixel_to_drawing)
    {
        return Err(Error::InvalidInput);
    }
    block.vectors[0][2] = flag(multiply);
    block.vectors[0][3] = lighting.light_count as f32;
    block.vectors[1] = extend(lighting.constant_light, lighting.max_factor);
    block.vectors[2] = [0.0, lighting.diffuse, lighting.specular, lighting.shine];
    block.put_rows(3, lighting.pixel_to_drawing);
    block.vectors[5] = [lighting.origin_x as f32, lighting.origin_y as f32, 0.0, 0.0];

    for (index, light) in lighting.lights[..lighting.light_count as usize]
        .iter()
        .enumerate()
    {
        let attenuation = [
            light.attenuation_constant,
            light.attenuation_linear,
            light.attenuation_quadratic,
            light.min_cutoff,
        ];
        if !matches!(light.kind, LAYER_LIGHT_POINT | LAYER_LIGHT_SPOT)
            || !finite([light.cos_inner_cone, light.cos_outer_cone, light.max_cutoff])
            || !finite(light.color)
            || !finite(light.outer_color)
            || !finite(light.position)
            || !finite(light.direction)
            || !finite(attenuation)
            || !light.to_light.iter().copied().all(finite)
        {
            return Err(Error::InvalidInput);
        }
        let at = NativeLayerEffectParameters::LIGHT_START
            + index * NativeLayerEffectParameters::LIGHT_VECTORS;
        block.vectors[at..at + NativeLayerEffectParameters::LIGHT_VECTORS].copy_from_slice(&[
            [
                light.kind as f32,
                light.cos_inner_cone,
                light.cos_outer_cone,
                0.0,
            ],
            extend(light.color, 0.0),
            extend(light.outer_color, 0.0),
            extend(light.position, 0.0),
            extend(light.direction, 0.0),
            attenuation,
            [light.max_cutoff, flag(light.has_max_cutoff != 0), 0.0, 0.0],
            extend(light.to_light[0], 0.0),
            extend(light.to_light[1], 0.0),
            extend(light.to_light[2], 0.0),
        ]);
    }
    Ok(())
}

fn finite<const N: usize>(values: [f32; N]) -> bool {
    values.into_iter().all(f32::is_finite)
}

fn finite_affine(value: Affine2d) -> bool {
    finite([
        value.m11, value.m12, value.m21, value.m22, value.m31, value.m32,
    ])
}

fn flag(value: bool) -> f32 {
    f32::from(u8::from(value))
}

fn extend([x, y, z]: [f32; 3], w: f32) -> [f32; 4] {
    [x, y, z, w]
}
