//! Original programmable ShaderToy draw parameters and canonical WGSL assembly.

mod glsl;

use crate::{shader_effect::ManagedShaderQuad, shaders};
use bytemuck::{Pod, Zeroable};
use std::{hash::Hash, sync::Arc};

/// A ShaderToy GLSL body could not be lowered to WGSL.
#[derive(Debug, thiserror::Error)]
#[error("ShaderToy translation failed: {0}")]
pub struct ShaderToyTranslationError(String);

#[derive(Debug)]
struct Program {
    source: Arc<str>,
    key: Arc<str>,
    source_key: u64,
    wgsl: Arc<str>,
}

/// Immutable caller source and shader key shared by all recorded occurrences.
#[derive(Clone, Debug)]
pub struct ShaderToyProgram(Arc<Program>);

impl ShaderToyProgram {
    /// Accept a native `fn mainImage(vec2<f32>) -> vec4<f32>` WGSL body or
    /// lower a ShaderToy `void mainImage(out vec4, in vec2)` GLSL body once.
    /// An empty key keeps the original unselected, non-rendering program.
    pub fn new(
        source: impl Into<Arc<str>>,
        key: impl Into<Arc<str>>,
    ) -> Result<Self, ShaderToyTranslationError> {
        let source = source.into();
        let key = key.into();
        let wgsl =
            if !key.is_empty() && looks_like_glsl(&source) && !source.contains("fn mainImage") {
                glsl::translate(&source)?.into()
            } else {
                source.clone()
            };
        let source_key = source
            .encode_utf16()
            .fold(0xcbf2_9ce4_8422_2325, |hash, c| {
                (hash ^ u64::from(c)).wrapping_mul(0x0000_0100_0000_01b3)
            });
        Ok(Self(Arc::new(Program {
            source,
            key,
            source_key,
            wgsl,
        })))
    }

    /// Original retained source, before any GLSL lowering.
    pub fn source(&self) -> &str {
        &self.0.source
    }

    /// Original explicit program key. Empty keys draw nothing.
    pub fn key(&self) -> &str {
        &self.0.key
    }

    /// Original FNV-1a identity over UTF-16 code units.
    pub fn source_key(&self) -> u64 {
        self.0.source_key
    }

    /// Compose the original vertex and mask header, source and alpha wrapper.
    pub fn assemble(&self, premultiplied: bool) -> String {
        let wrapper = if premultiplied {
            shaders::SHADER_TOY_PREMULTIPLIED
        } else {
            shaders::SHADER_TOY_STRAIGHT
        };
        [shaders::SHADER_TOY_HEADER, &self.0.wgsl, wrapper].join("\n")
    }
}

impl PartialEq for ShaderToyProgram {
    fn eq(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.0, &other.0)
            || (self.source_key() == other.source_key()
                && self.key() == other.key()
                && self.source() == other.source())
    }
}

impl Eq for ShaderToyProgram {}

impl Hash for ShaderToyProgram {
    fn hash<H: std::hash::Hasher>(&self, state: &mut H) {
        self.key().hash(state);
        self.source_key().hash(state);
    }
}

fn looks_like_glsl(source: &str) -> bool {
    [
        "void mainImage",
        "vec3 ",
        "vec2 ",
        "vec4 ",
        "float ",
        "uniform ",
    ]
    .iter()
    .any(|token| source.contains(token))
}

/// Original 64-byte parameter record. The rendered frame index is signed.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct ShaderToyUniforms {
    /// `iResolution`, including the caller's independent Z component.
    pub resolution: [f32; 3],
    /// `iTime` in seconds.
    pub time: f32,
    /// `iTimeDelta` in seconds.
    pub time_delta: f32,
    /// `iFrame`, signed integer at byte offset 20.
    pub frame: i32,
    /// `iFrameRate` supplied by the recording host.
    pub frame_rate: f32,
    pad: f32,
    /// Original bottom-left oriented `iMouse` fields.
    pub mouse: [f32; 4],
    /// Original `iDate` fields.
    pub date: [f32; 4],
}

const _: () = assert!(size_of::<ShaderToyUniforms>() == 64);
const _: () = assert!(std::mem::offset_of!(ShaderToyUniforms, frame) == 20);

/// An immutable ShaderToy occurrence executed in painter order on the target.
#[derive(Clone, Debug)]
pub struct ShaderToyDraw {
    /// Original user program and caller-controlled shader key.
    pub program: ShaderToyProgram,
    /// Position, UVs and active output opacity of the original quad.
    pub quad: ManagedShaderQuad,
    /// Exact parameters for this occurrence, independent of other draws.
    pub uniforms: ShaderToyUniforms,
}

impl ShaderToyDraw {
    pub(crate) fn placed(&self, transform: crate::vector::Matrix4, opacity: f32) -> Self {
        let placed = (crate::vector::Matrix4::from_affine(self.quad.transform) * transform).0;
        let mut result = self.clone();
        result.quad.transform = crate::geometry::Affine([
            placed[0][0],
            placed[0][1],
            placed[1][0],
            placed[1][1],
            placed[3][0],
            placed[3][1],
        ]);
        result.quad.opacity *= opacity;
        result
    }
}
