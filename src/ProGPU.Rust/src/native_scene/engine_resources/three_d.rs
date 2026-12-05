//! Original native retained 3D pages, independent of managed Viewport3D.
use super::*;
use crate::native_scene::execution::{NativeCommandFrame, NativeSceneFrame};
mod compile;
mod records;
pub use records::{NativeThreeDCamera, NativeThreeDEdge, NativeThreeDLine, NativeThreeDMesh};
#[cfg(feature = "gpu")]
mod gpu;
#[cfg(feature = "gpu")]
pub use gpu::{NativeThreeDDepthTarget, NativeThreeDPageEngine, PreparedNativeThreeDPage};

/// Resolved CPU record production; actual native drawing remains on the GPU.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeThreeDLoweringPath {
    /// Use the admitted native SIMD record lowering.
    CpuSimd,
    /// Use the explicit scalar source record lowering.
    ScalarReference,
}
impl NativeThreeDLoweringPath {
    fn select(preference: crate::path::ExecutionPreference) -> Result<Self, Error> {
        use crate::path::ExecutionPreference as P;
        let simd = cfg!(any(
            target_arch = "x86_64",
            target_arch = "aarch64",
            all(target_arch = "wasm32", target_feature = "simd128")
        ));
        match preference {
            P::Automatic => Ok(if simd {
                Self::CpuSimd
            } else {
                Self::ScalarReference
            }),
            P::CpuSimd if simd => Ok(Self::CpuSimd),
            P::ScalarReference => Ok(Self::ScalarReference),
            _ => Err(Error::UnsupportedExecution),
        }
    }
}
/// Original command batch, including its actual ordered source/target frame.
#[derive(Clone, Debug)]
pub struct NativeThreeDDraw {
    /// Original command and the actual source frame for this draw.
    pub frame: NativeCommandFrame,
    /// First packed line or mesh record selected by the command.
    pub first_record: u32,
    /// Number of consecutive original 3D records selected.
    pub record_count: u32,
}
/// Per-mesh original replay values, after triangle-strip expansion.
#[derive(Clone, Copy, Debug)]
pub struct NativeThreeDMeshDraw {
    /// Original mesh primitive topology.
    pub topology: u32,
    /// Original mesh options and native render flags.
    pub flags: u32,
    /// Number of original indices selected by this mesh.
    pub index_count: u32,
    /// First packed edge selected by the mesh.
    pub edge_offset: u32,
    /// Number of consecutive packed edges selected.
    pub edge_count: u32,
    /// Number of generated edge vertices submitted for this mesh.
    pub edge_vertex_count: u32,
    /// Exact selected primary image binding. None selects the original sentinel.
    pub material_image: Option<usize>,
}
/// Actual storage/upload costs, distinct from the original coarse admission estimate.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeThreeDMetrics {
    /// Number of original 3D draw commands.
    pub command_draws: u64,
    /// Number of actual native GPU 3D draws.
    pub gpu_draws: u64,
    /// Bytes charged to prepared native 3D storage buffers.
    pub storage_bytes: u64,
    /// Bytes uploaded for native 3D source records.
    pub upload_bytes: u64,
    /// Number of actual native 3D buffer allocations.
    pub buffer_allocations: u64,
    /// Texture storage bytes charged to selected 3D sources.
    pub texture_bytes: u64,
    /// Number of actual native 3D texture allocations.
    pub texture_allocations: u64,
    /// Number of native 3D bind groups created.
    pub bind_groups: u64,
    /// Number of new native 3D pipeline variants.
    pub pipelines_created: u64,
    /// Original native admission budget in bytes.
    pub native_admission_bytes: u64,
}
/// Immutable native records retain the admitted scene, exact frame and sideband
/// image generation. Constructing this page performs no GPU work.
#[derive(Clone, Debug)]
pub struct NativeThreeDPage {
    owner: Arc<NativeScene>,
    frame: NativeSceneFrame,
    draws: Arc<[NativeThreeDDraw]>,
    cameras: Arc<[NativeThreeDCamera]>,
    lines: Arc<[NativeThreeDLine]>,
    meshes: Arc<[NativeThreeDMesh]>,
    vertices: Arc<[wire::Mesh3dVertex]>,
    indices: Arc<[u32]>,
    lights: Arc<[wire::Light3d]>,
    materials: Arc<[wire::Brush]>,
    stops: Arc<[wire::GradientStop]>,
    edges: Arc<[NativeThreeDEdge]>,
    mesh_draws: Arc<[NativeThreeDMeshDraw]>,
    external: Arc<[NativeExternalImageInfo]>,
    metrics: NativeThreeDMetrics,
    lowering: NativeThreeDLoweringPath,
}
impl NativeThreeDPage {
    /// Return the selected scalar or native SIMD record lowering route.
    pub fn lowering_path(&self) -> NativeThreeDLoweringPath {
        self.lowering
    }
    /// Borrow the original scene generation owning the complete 3D source inventory.
    pub fn owner(&self) -> &Arc<NativeScene> {
        &self.owner
    }
    /// Return the actual selected root frame.
    pub fn frame(&self) -> NativeSceneFrame {
        self.frame
    }
    /// Borrow original ordered 3D draw ranges.
    pub fn draws(&self) -> &[NativeThreeDDraw] {
        &self.draws
    }
    /// Borrow prepared native 3D cameras in source draw order.
    pub fn cameras(&self) -> &[NativeThreeDCamera] {
        &self.cameras
    }
    /// Borrow packed original 3D line records.
    pub fn lines(&self) -> &[NativeThreeDLine] {
        &self.lines
    }
    /// Borrow packed original 3D mesh records.
    pub fn meshes(&self) -> &[NativeThreeDMesh] {
        &self.meshes
    }
    /// Borrow original retained mesh vertices.
    pub fn vertices(&self) -> &[wire::Mesh3dVertex] {
        &self.vertices
    }
    /// Borrow admitted packed mesh indices.
    pub fn indices(&self) -> &[u32] {
        &self.indices
    }
    /// Borrow the original selected light inventory.
    pub fn lights(&self) -> &[wire::Light3d] {
        &self.lights
    }
    /// Borrow original packed 3D material brushes.
    pub fn materials(&self) -> &[wire::Brush] {
        &self.materials
    }
    /// Borrow original material gradient stops.
    pub fn gradient_stops(&self) -> &[wire::GradientStop] {
        &self.stops
    }
    /// Borrow generated edge records for original edge draws.
    pub fn edges(&self) -> &[NativeThreeDEdge] {
        &self.edges
    }
    /// Borrow the exact topology and execution ranges for each mesh.
    pub fn mesh_draws(&self) -> &[NativeThreeDMeshDraw] {
        &self.mesh_draws
    }
    /// Borrow original external image declarations required by 3D materials.
    pub fn external_images(&self) -> &[NativeExternalImageInfo] {
        &self.external
    }
    /// Return native 3D source and GPU preparation counters.
    pub fn metrics(&self) -> NativeThreeDMetrics {
        self.metrics
    }
    /// Exact native family identity supplied by the shared original hash code.
    pub fn content_hash(&self, resource_scope: u64) -> u64 {
        self.owner.content_hashes(resource_scope).three_d
    }
    /// Return physical buffer capacity in bytes for each binding in the original storage order.
    pub fn storage_sizes(&self) -> [u64; 9] {
        if self.draws.is_empty() {
            return [0; 9];
        }
        let lengths = [
            self.cameras.len(),
            self.lines.len(),
            self.meshes.len(),
            self.vertices.len(),
            self.indices.len(),
            self.lights.len(),
            self.materials.len(),
            self.stops.len(),
            self.edges.len(),
        ];
        std::array::from_fn(|i| (lengths[i] as u64 * MINIMUM_SIZES[i]).max(MINIMUM_SIZES[i]))
    }
}
const MINIMUM_SIZES: [u64; 9] = [176, 128, 272, 48, 4, 80, 256, 32, 80];
fn read<T: WireRecord>(bytes: &[u8], offset: usize) -> Result<T, Error> {
    T::read(bytes.get(offset..).ok_or(Error::InvalidInput)?).ok_or(Error::InvalidInput)
}
fn count(value: usize) -> Result<u32, Error> {
    u32::try_from(value).map_err(|_| Error::Capacity)
}
fn add(a: usize, b: usize) -> Result<usize, Error> {
    a.checked_add(b).ok_or(Error::Capacity)
}
fn bytes(count: usize, stride: usize) -> Result<usize, Error> {
    count.checked_mul(stride).ok_or(Error::Capacity)
}
