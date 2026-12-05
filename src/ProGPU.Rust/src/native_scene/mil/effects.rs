//! Owned original MIL ShaderEffect records and GPU scene publication.
use super::*;
use crate::{native_scene::NO_INDEX, shader_effect::translate};

mod frame;
mod revisions;
mod sampler;
pub(super) use frame::{
    MilShaderCaptureConditions, MilShaderSampleConditions, MilShaderSamplePlan,
    MilShaderTransformHistory,
};
pub(super) use revisions::ShaderSamplerOwnership;
pub use sampler::MilShaderSampler;

pub(super) const TYPE_PIXEL_SHADER: u32 = 33;
pub(super) const TYPE_IMPLICIT_INPUT_BRUSH: u32 = 34;
pub(super) const TYPE_SHADER_EFFECT: u32 = 38;

const MAXIMUM_BYTECODE: usize = 65_536;
const CONSTANT_REGISTERS: u16 = 32;

/// Immutable original MIL pixel shader bytecode and producer settings.
#[derive(Clone, Debug)]
pub struct MilPixelShader {
    bytecode: Arc<[u8]>,
    source_sampler: u32,
    render_mode: u32,
    compile_software_shader: bool,
}

impl MilPixelShader {
    /// Borrow the original shader bytecode used to build the effect program.
    pub fn bytecode(&self) -> &[u8] {
        &self.bytecode
    }

    /// Return the raw original source sampler selection.
    pub fn source_sampler(&self) -> u32 {
        self.source_sampler
    }

    /// Return the original shader render-mode selection.
    pub fn render_mode(&self) -> u32 {
        self.render_mode
    }

    /// Report the original packet's request to compile a software shader.
    pub fn compile_software_shader(&self) -> bool {
        self.compile_software_shader
    }
}

/// Frozen MIL ShaderEffect declaration and its typed source dependencies.
#[derive(Clone, Debug)]
pub struct MilShaderEffect {
    pixel_shader: u32,
    sampler: u32,
    derivative: Option<u32>,
    // Raw top, bottom, left, right in the original MIL order.
    padding: [f64; 4],
    program: wire::ShaderEffect,
}

impl MilShaderEffect {
    /// Handle of the pixel shader resource selected by the effect.
    pub fn pixel_shader_handle(&self) -> u32 {
        self.pixel_shader
    }

    /// Handle of the selected sampler brush. Zero selects implicit input.
    pub fn sampler_handle(&self) -> u32 {
        self.sampler
    }

    /// Return the optional source register for the derivative payload.
    pub fn derivative_register(&self) -> Option<u32> {
        self.derivative
    }

    /// Return the four original padding values in top, bottom, left, right order.
    pub fn padding(&self) -> [f64; 4] {
        self.padding
    }

    /// Borrow the frozen native shader declaration and constant registers.
    pub fn declaration(&self) -> &wire::ShaderEffect {
        &self.program
    }

    pub(super) fn references(&self, handle: u32) -> bool {
        self.pixel_shader == handle || self.sampler == handle
    }
}

#[derive(Clone, Copy, Debug)]
pub(super) enum MilShaderFrame {
    Legacy,
    Capture(wire::ShaderCaptureFrame),
    Samples {
        input_picture: u32,
        frame: wire::ShaderSampleFrame,
    },
    Affine {
        input_picture: u32,
        frame: wire::ShaderAffineFrame,
    },
}

/// A descriptor and its exact current pixel and source brush generations.
#[derive(Clone, Copy)]
pub(super) struct ResolvedMilShader<'a> {
    pub effect: &'a MilShaderEffect,
    pub pixel: &'a MilPixelShader,
    pub sampler: MilShaderSampler,
}

impl ResolvedMilShader<'_> {
    pub fn publish(
        self,
        builder: &mut NativeSceneBuilder,
        revision: u64,
        sampler_picture: Option<u32>,
        frame: MilShaderFrame,
    ) -> Result<u32> {
        let sampler_picture = sampler_picture.unwrap_or(NO_INDEX);
        if matches!(self.sampler, MilShaderSampler::Implicit) != (sampler_picture == NO_INDEX) {
            return Err(MilStatus::InvalidGraph);
        }
        let bytes = self.pixel.bytecode.as_ref();
        let mut program = self.effect.program;
        program.bytecode_size = bytes.len() as u32;
        program.revision = folded_revision(revision);
        let derivative = self.effect.derivative.unwrap_or(NO_INDEX);
        let result = match frame {
            MilShaderFrame::Legacy => {
                if derivative != NO_INDEX {
                    builder.add_shader_effect_derivatives(
                        wire::ShaderEffectDerivatives {
                            struct_size: wire::ShaderEffectDerivatives::WIRE_SIZE as u32,
                            version: 3,
                            sampler_resource_index: sampler_picture,
                            derivative_register: derivative,
                            program,
                            ..Default::default()
                        },
                        bytes,
                    )
                } else if sampler_picture != NO_INDEX {
                    builder.add_shader_effect_with_sampler(program, bytes, sampler_picture)
                } else {
                    builder.add_shader_effect(program, bytes)
                }
            }
            MilShaderFrame::Capture(frame) => builder.add_shader_effect_capture(
                wire::ShaderEffectCapture {
                    struct_size: wire::ShaderEffectCapture::WIRE_SIZE as u32,
                    version: 4,
                    sampler_resource_index: sampler_picture,
                    derivative_register: derivative,
                    frame,
                    program,
                    ..Default::default()
                },
                bytes,
            ),
            MilShaderFrame::Samples {
                input_picture,
                frame,
            } => builder.add_shader_effect_samples(
                wire::ShaderEffectSamples {
                    struct_size: wire::ShaderEffectSamples::WIRE_SIZE as u32,
                    version: 5,
                    input_resource_index: input_picture,
                    sampler_resource_index: sampler_picture,
                    derivative_register: derivative,
                    frame,
                    program,
                    ..Default::default()
                },
                bytes,
            ),
            MilShaderFrame::Affine {
                input_picture,
                frame,
            } => builder.add_shader_effect_affine(
                wire::ShaderEffectAffine {
                    struct_size: wire::ShaderEffectAffine::WIRE_SIZE as u32,
                    version: 6,
                    input_resource_index: input_picture,
                    sampler_resource_index: sampler_picture,
                    derivative_register: derivative,
                    frame,
                    program,
                    ..Default::default()
                },
                bytes,
            ),
        };
        result.map_err(|_| MilStatus::InvalidGraph)
    }
}

impl ResourceGraph {
    pub(super) fn pixel_shader(&self, handle: u32) -> Result<&Arc<MilPixelShader>> {
        match &self.require(handle, TYPE_PIXEL_SHADER)?.body {
            Body::PixelShader(shader) => Ok(shader),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    pub(super) fn shader_effect(&self, handle: u32) -> Result<&Arc<MilShaderEffect>> {
        match &self.require(handle, TYPE_SHADER_EFFECT)?.body {
            Body::ShaderEffect(effect) => Ok(effect),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    pub(super) fn resolve_shader_effect(&self, handle: u32) -> Result<ResolvedMilShader<'_>> {
        let effect = self.shader_effect(handle)?;
        let pixel = self.pixel_shader(effect.pixel_shader)?;
        let sampler = self.validate_shader_sampler(effect.sampler, true)?;
        if pixel.source_sampler != effect.program.source_sampler {
            return Err(MilStatus::UnsupportedCommand);
        }
        Ok(ResolvedMilShader {
            effect,
            pixel,
            sampler,
        })
    }

    pub(super) fn apply_shader_packet(&mut self, view: MilCommandView<'_>) -> Result<bool> {
        let handle = match view.kind {
            MilCommand::PixelShader | MilCommand::ImplicitInputBrush | MilCommand::ShaderEffect => {
                view.word(4)?
            }
            _ => return Ok(false),
        };
        match view.kind {
            MilCommand::PixelShader => self.apply_pixel_shader(handle, view)?,
            MilCommand::ImplicitInputBrush => self.apply_implicit_input(handle, view)?,
            MilCommand::ShaderEffect => self.apply_shader_effect(handle, view)?,
            _ => unreachable!("selected shader command"),
        }
        Ok(true)
    }

    fn apply_pixel_shader(&mut self, handle: u32, view: MilCommandView<'_>) -> Result<()> {
        let header = view.kind.fixed_header_size();
        let render_mode = view.word(8)?;
        let byte_count = view.word(12)? as usize;
        let software = view.word(16)?;
        if byte_count > MAXIMUM_BYTECODE || view.packet.len() != header + byte_count {
            return Err(MilStatus::MalformedBatch);
        }
        self.require(handle, TYPE_PIXEL_SHADER)?;
        if !matches!(render_mode, 0 | 2) || software > 1 {
            return Err(MilStatus::UnsupportedCommand);
        }
        let bytes = &view.packet[header..];
        let source_sampler = (0..16)
            .find(|&sampler| translate(bytes, sampler).is_ok())
            .ok_or(MilStatus::UnsupportedCommand)?;
        let shader = MilPixelShader {
            bytecode: owned(bytes)?,
            source_sampler,
            render_mode,
            compile_software_shader: software != 0,
        };
        self.update(handle, Body::PixelShader(Arc::new(shader)))
    }

    fn apply_implicit_input(&mut self, handle: u32, view: MilCommandView<'_>) -> Result<()> {
        let view = view.exact()?;
        let opacity = view.double(8)?;
        let animations = [view.word(16)?, view.word(20)?, view.word(24)?];
        self.require(handle, TYPE_IMPLICIT_INPUT_BRUSH)?;
        if opacity != 1.0 || animations != [0; 3] {
            return Err(MilStatus::UnsupportedCommand);
        }
        self.update(handle, Body::ImplicitInputBrush)
    }

    fn apply_shader_effect(&mut self, handle: u32, view: MilCommandView<'_>) -> Result<()> {
        let header = view.kind.fixed_header_size();
        let padding = view.doubles(8)?;
        let pixel_shader = view.word(40)?;
        let derivative = view.word(44)?;
        let mut sizes = [0usize; 8];
        let mut total = header;
        for (i, size) in sizes.iter_mut().enumerate() {
            *size = view.word(48 + i * 4)? as usize;
            total = total
                .checked_add(*size)
                .filter(|v| *v <= view.packet.len())
                .ok_or(MilStatus::MalformedBatch)?;
        }
        let padded = total.checked_add(3).ok_or(MilStatus::MalformedBatch)? & !3;
        if padded != view.packet.len()
            || view.packet[total..].iter().any(|&v| v != 0)
            || sizes[0] % 2 != 0
            || sizes[0] > 64
            || sizes[1] != sizes[0] * 8
        {
            return Err(MilStatus::MalformedBatch);
        }
        self.require(handle, TYPE_SHADER_EFFECT)?;
        let source = self.pixel_shader(pixel_shader)?;
        if (derivative != NO_INDEX && derivative >= u32::from(CONSTANT_REGISTERS))
            || sizes[2..6] != [0; 4]
            || sizes[6] != 8
            || sizes[7] != 4
            || !finite_f32(&padding)
            || padding.iter().any(|v| *v < 0.0)
        {
            return Err(MilStatus::UnsupportedCommand);
        }

        let mut program = wire::ShaderEffect {
            struct_size: wire::ShaderEffect::WIRE_SIZE as u32,
            version: 1,
            bytecode_size: source.bytecode.len() as u32,
            revision: 1,
            ..Default::default()
        };
        let constant_offset = header + sizes[0];
        let mut previous = None;
        for index in 0..sizes[0] / 2 {
            let at = header + index * 2;
            let register = u16::from_le_bytes([view.packet[at], view.packet[at + 1]]);
            if register >= CONSTANT_REGISTERS || previous.is_some_and(|v| register <= v) {
                return Err(MilStatus::MalformedBatch);
            }
            let start = usize::from(register) * 4;
            program.constants[start..start + 4]
                .copy_from_slice(&view.floats::<4>(constant_offset + index * 16)?);
            previous = Some(register);
        }
        let sampler_offset = constant_offset + sizes[1];
        program.source_sampler = view.word(sampler_offset)?;
        let sampling_mode = view.word(sampler_offset + 4)?;
        let sampler = view.word(sampler_offset + 8)?;
        self.validate_shader_sampler(sampler, false)?;
        if sampling_mode > 2
            || program.constants.iter().any(|v| !v.is_finite())
            || translate(&source.bytecode, program.source_sampler).is_err()
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        program.sampling_mode = u32::from(sampling_mode != 1);
        let effect = MilShaderEffect {
            pixel_shader,
            sampler,
            derivative: (derivative != NO_INDEX).then_some(derivative),
            padding,
            program,
        };
        self.update(handle, Body::ShaderEffect(Arc::new(effect)))
    }
}

impl MilChannel {
    /// Borrow the owned pixel shader generation identified by the typed handle.
    pub fn pixel_shader(&self, handle: u32) -> Result<&Arc<MilPixelShader>> {
        self.graph.pixel_shader(handle)
    }

    /// Borrow the owned ShaderEffect generation identified by the typed handle.
    pub fn shader_effect(&self, handle: u32) -> Result<&Arc<MilShaderEffect>> {
        self.graph.shader_effect(handle)
    }
}

fn folded_revision(revision: u64) -> u32 {
    ((revision ^ (revision >> 32)) as u32).max(1)
}
