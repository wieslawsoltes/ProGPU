//! Owned CPU packets for the original three direct vector entry points.
//!
//! Source inventories are deliberately admitted separately from compilation: a
//! retained group hit precedes raw primitive validation in the native API.
use super::{NativeDirectFrame, wire};
use crate::{Error, geometry::VectorVertex, path::ExecutionPreference};
use std::sync::Arc;
use wire::constants::*;
mod analytic;
mod compile;
mod source;
pub use source::{
    NativeDirectDashStyle, NativeDirectGeometry, NativeDirectPolyline, NativeDirectRect,
    NativeDirectSpline, NativeDirectVectorSource,
};

/// Original direct pipeline and group-cache family.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum NativeDirectVectorFamily {
    Solid = 1,
    Analytic = 2,
    Geometry = 3,
}
/// Selected CPU work for independent alpha lanes. Stroke/curve dependencies
/// always retain their original scalar visit order.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeDirectVectorExecution {
    CpuSimd,
    ScalarReference,
}

#[derive(Debug)]
struct GeometryBytes {
    vertices: Vec<VectorVertex>,
    indices: Vec<u32>,
}
#[derive(Debug)]
struct Payload {
    geometry: Arc<GeometryBytes>,
    brushes: Arc<Vec<u8>>,
    source: NativeDirectVectorSource,
    hash: u64,
    opacity: f32,
}
/// Immutable direct source and output generation. This is independent of any
/// scene owner, target allocation, submission or GPU cache validity.
#[derive(Clone, Debug)]
pub struct NativeDirectVectorPacket {
    payload: Arc<Payload>,
    compiled_cache_hit: bool,
    material_opacity_changed: bool,
    expose_hash: bool,
    execution: NativeDirectVectorExecution,
}
impl NativeDirectVectorPacket {
    pub fn vertices(&self) -> &[VectorVertex] {
        &self.payload.geometry.vertices
    }
    pub fn indices(&self) -> &[u32] {
        &self.payload.geometry.indices
    }
    pub fn brush_bytes(&self) -> &[u8] {
        &self.payload.brushes
    }
    pub fn source(&self) -> &NativeDirectVectorSource {
        &self.payload.source
    }
    pub fn family(&self) -> NativeDirectVectorFamily {
        self.source().family()
    }
    pub fn indexed(&self) -> bool {
        self.family() != NativeDirectVectorFamily::Solid
    }
    pub fn compiled_cache_hit(&self) -> bool {
        self.compiled_cache_hit
    }
    pub fn material_opacity_changed(&self) -> bool {
        self.material_opacity_changed
    }
    pub fn opacity(&self) -> f32 {
        self.payload.opacity
    }
    pub fn execution(&self) -> NativeDirectVectorExecution {
        self.execution
    }
    /// Zero unless the original geometry CAPTURE_PAYLOAD_HASH flag is selected.
    pub fn payload_hash(&self) -> u64 {
        if self.expose_hash {
            self.payload.hash
        } else {
            0
        }
    }
    /// Retained geometry equality proves identical actual vertex/index owners.
    pub fn same_geometry(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.payload.geometry, &other.payload.geometry)
    }
    pub fn same_materials(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.payload.brushes, &other.payload.brushes)
    }
}

/// Original revision-only geometry CPU cache. A revision is the caller's
/// explicit content promise; a hit does not inspect or substitute later inputs.
/// Old packets remain immutable when opacity or the selected revision changes.
pub struct NativeDirectVectorCompiler {
    retained: Option<(u32, Arc<Payload>)>,
    execution: NativeDirectVectorExecution,
}
impl Default for NativeDirectVectorCompiler {
    fn default() -> Self {
        Self::new()
    }
}
impl NativeDirectVectorCompiler {
    pub fn new() -> Self {
        Self {
            retained: None,
            execution: if simd_available() {
                NativeDirectVectorExecution::CpuSimd
            } else {
                NativeDirectVectorExecution::ScalarReference
            },
        }
    }
    pub fn with_execution(preference: ExecutionPreference) -> Result<Self, Error> {
        let execution = match preference {
            ExecutionPreference::Automatic => return Ok(Self::new()),
            ExecutionPreference::CpuSimd if simd_available() => {
                NativeDirectVectorExecution::CpuSimd
            }
            ExecutionPreference::ScalarReference => NativeDirectVectorExecution::ScalarReference,
            _ => return Err(Error::UnsupportedExecution),
        };
        Ok(Self {
            retained: None,
            execution,
        })
    }
    pub fn execution(&self) -> NativeDirectVectorExecution {
        self.execution
    }
    /// Solid/analytic calls invalidate the geometry cache before group lookup.
    /// The GPU entry point invokes this after direct state admission, including
    /// when that call is subsequently satisfied by a retained group texture.
    pub fn begin(&mut self, family: NativeDirectVectorFamily) {
        if family != NativeDirectVectorFamily::Geometry {
            self.retained = None;
        }
    }
    pub fn invalidate_geometry(&mut self) {
        self.retained = None;
    }
    /// Invoke only after a direct group-cache miss. This never mutates a GPU
    /// owner, and publishes no partial packet if a later source record rejects.
    pub fn compile(
        &mut self,
        source: &NativeDirectVectorSource,
        frame: NativeDirectFrame,
        opacity: f32,
    ) -> Result<NativeDirectVectorPacket, Error> {
        compile::compile(self, source, frame, opacity)
    }
}
fn simd_available() -> bool {
    cfg!(any(
        target_feature = "sse2",
        target_feature = "neon",
        target_feature = "simd128"
    ))
}
fn allocated<T>(count: usize) -> Result<Vec<T>, Error> {
    let mut values = Vec::new();
    values
        .try_reserve_exact(count)
        .map_err(|_| Error::Capacity)?;
    Ok(values)
}
fn zero_brushes(count: usize, opacity: f32) -> Result<Vec<u8>, Error> {
    let bytes = count.checked_mul(256).ok_or(Error::Capacity)?;
    let mut result = allocated(bytes)?;
    result.resize(bytes, 0);
    set_opacity(&mut result, opacity);
    Ok(result)
}
fn set_opacity(brushes: &mut [u8], opacity: f32) {
    for brush in brushes.chunks_exact_mut(256) {
        brush[4..8].copy_from_slice(&opacity.to_le_bytes());
    }
}
fn hash_payload(geometry: &GeometryBytes, brushes: &[u8]) -> u64 {
    let mut hash = 14695981039346656037u64;
    for bytes in [
        bytemuck::cast_slice(geometry.vertices.as_slice()),
        bytemuck::cast_slice(geometry.indices.as_slice()),
        brushes,
    ] {
        for byte in bytes {
            hash = (hash ^ u64::from(*byte)).wrapping_mul(1099511628211);
        }
    }
    hash
}
