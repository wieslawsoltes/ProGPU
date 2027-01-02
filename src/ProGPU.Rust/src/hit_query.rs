//! Original GPU input queries and explicit execution policy.
//! Source geometry comes from an immutable retained index, not raster envelopes.
use bytemuck::{Pod, Zeroable};

#[cfg(feature = "gpu")]
mod gpu;
#[cfg(feature = "gpu")]
pub use gpu::{GpuHitIndex, HitQueryMetrics, HitQueryOutput, HitQueryWork};
pub mod spatial_index;

/// Maximum ordered output capacity, excluding the summary record.
pub const MAX_HIT_RESULTS: usize = 256;

/// Original region-intersection classification carried in a hit record.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum HitIntersectionDetail {
    /// The query did not request region classification.
    NotCalculated = 0,
    /// The tested regions do not intersect.
    Empty = 1,
    /// The tested primitive lies entirely inside the query region.
    FullyInside = 2,
    /// The tested primitive contains the query region.
    FullyContains = 3,
    /// The tested regions intersect with neither containing the other.
    Intersects = 4,
}

/// Admission, execution and readback failures for a hit query.
#[derive(Debug, thiserror::Error)]
pub enum HitQueryError {
    /// The original source or GPU draw domain could not be admitted.
    #[error(transparent)]
    Drawing(#[from] crate::Error),
    /// The requested explicit execution policy is unknown.
    #[error("invalid hit-query execution preference")]
    InvalidPreference,
    /// Staged candidate storage overflowed before result publication.
    #[error("GPU hit-query candidate capacity overflow; no results published")]
    CandidateOverflow,
    /// The submitted result could not be read from its original GPU owner.
    #[error("GPU hit-query readback failed: {0}")]
    Readback(String),
}
/// Result of an original retained hit-query operation.
pub type Result<T> = std::result::Result<T, HitQueryError>;

/// Original compute algorithms. Ordered stages preserve the single-pass order
/// and geometry; they never substitute a CPU or bounds-only query.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum HitQueryExecution {
    /// Resolve from the creating device's explicit compiler provenance.
    #[default]
    Automatic,
    /// Execute the original single compute pass.
    SinglePass,
    /// Execute ordered candidate collection and classification passes.
    OrderedStages,
}
impl std::str::FromStr for HitQueryExecution {
    type Err = HitQueryError;
    fn from_str(value: &str) -> Result<Self> {
        match value.trim().to_ascii_lowercase().as_str() {
            "" | "auto" => Ok(Self::Automatic),
            "single-pass" => Ok(Self::SinglePass),
            "ordered-stages" => Ok(Self::OrderedStages),
            _ => Err(HitQueryError::InvalidPreference),
        }
    }
}
impl HitQueryExecution {
    /// Explicit opt-in environment read; construction never changes process state.
    pub fn from_environment() -> Result<Self> {
        match std::env::var("PROGPU_HIT_TEST_EXECUTION") {
            Ok(value) => value.parse(),
            Err(std::env::VarError::NotPresent) => Ok(Self::Automatic),
            Err(_) => Err(HitQueryError::InvalidPreference),
        }
    }
    /// Resolve automatic execution and preserve an explicit caller selection.
    pub fn resolve(self, identity: HitQueryDeviceIdentity) -> Self {
        match self {
            Self::Automatic if identity.is_owned_d3d12() => Self::OrderedStages,
            Self::Automatic => Self::SinglePass,
            explicit => explicit,
        }
    }
}

/// Actual creator-supplied compiler provenance. Unknown/borrowed devices keep
/// the original automatic single-pass policy. Never infer these facts from OS,
/// adapter names or the success of a previous shader compilation.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum HitQueryDeviceIdentity {
    /// The renderer does not own the original backend/compiler selection.
    #[default]
    Unknown,
    /// The creator selected a backend outside the explicit D3D12 policies.
    OtherBackend,
    /// The creator owns the D3D12 device and its FXC compiler selection.
    OwnedD3d12Fxc,
    /// The creator owns the D3D12 device and its DXC compiler selection.
    OwnedD3d12Dxc,
}
impl HitQueryDeviceIdentity {
    fn is_owned_d3d12(self) -> bool {
        matches!(self, Self::OwnedD3d12Fxc | Self::OwnedD3d12Dxc)
    }
}

/// Actual device limits consulted by ordered candidate admission.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct HitQueryComputeLimits {
    /// Largest permitted storage binding, in bytes.
    pub max_storage_buffer_binding_size: u64,
    /// Storage bindings allowed in one compute stage.
    pub max_storage_buffers_per_shader_stage: u32,
    /// Total invocations allowed in one workgroup.
    pub max_compute_invocations_per_workgroup: u32,
    /// Workgroup invocations allowed along X.
    pub max_compute_workgroup_size_x: u32,
    /// Workgroups allowed in a single dispatch dimension.
    pub max_compute_workgroups_per_dimension: u32,
}
impl HitQueryComputeLimits {
    /// Check the full candidate-reference storage and dispatch against the actual device.
    pub fn admits_ordered(self, references: u32, max_buffer_size: u64) -> bool {
        let bytes = 32 + 8 * u64::from(references);
        references != 0
            && references != u32::MAX
            && bytes <= u64::from(u32::MAX)
            && bytes <= max_buffer_size
            && bytes <= self.max_storage_buffer_binding_size
            && self.max_storage_buffers_per_shader_stage >= 7
            && self.max_compute_invocations_per_workgroup >= 64
            && self.max_compute_workgroup_size_x >= 64
            && u64::from(references).div_ceil(64)
                <= u64::from(self.max_compute_workgroups_per_dimension)
    }
}

/// Query geometry in the retained index's coordinate system.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum HitQueryShape {
    /// Exact point in index coordinates.
    Point([f32; 2]),
    /// Closed axis-aligned rectangular region.
    Bounds {
        /// Lower corner of the original query rectangle.
        min: [f32; 2],
        /// Upper corner of the original query rectangle.
        max: [f32; 2],
    },
    /// Ellipse inscribed in the supplied axis-aligned bounds.
    Ellipse {
        /// Lower corner of the ellipse bounds.
        min: [f32; 2],
        /// Upper corner of the ellipse bounds.
        max: [f32; 2],
    },
}
impl HitQueryShape {
    #[cfg(feature = "gpu")]
    fn parameters(self) -> ([f32; 2], [f32; 2], u32, usize) {
        match self {
            Self::Point(point) => (point, point, 0, 0),
            Self::Bounds { min, max } => (min, max, 0x8000_0000, 1),
            Self::Ellipse { min, max } => (min, max, 0xc000_0000, 2),
        }
    }
}

/// Original exact 32-byte output. The summary's hit count can exceed retained
/// capacity and counts participating primitives, including duplicate owners.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct HitResult {
    /// Hit indicator for an entry, or original hit count for a list summary.
    pub hit: u32,
    /// Signed owner ID stored in the indexed primitive.
    pub id: i32,
    /// Original primitive slot used to resolve the retained source.
    pub primitive_index: u32,
    /// Original depth in painter-order comparison.
    pub z_index: f32,
    /// Candidate references observed by the query.
    pub candidate_count: u32,
    /// Index nodes visited during traversal.
    pub nodes_visited: u32,
    /// Exact primitive tests performed after bounds admission.
    pub precise_tests: u32,
    /// Raw original intersection classification.
    pub intersection_detail: u32,
}
impl HitResult {
    /// Canonical initialized miss with absent owner and primitive identifiers.
    pub const MISS: Self = Self {
        hit: 0,
        id: -1,
        primitive_index: u32::MAX,
        z_index: f32::NEG_INFINITY,
        candidate_count: 0,
        nodes_visited: 0,
        precise_tests: 0,
        intersection_detail: 0,
    };
    /// Whether this record reports at least one hit.
    pub fn has_hit(self) -> bool {
        self.hit != 0
    }
    /// Decode the original classification, returning no value for an unknown word.
    pub fn detail(self) -> Option<HitIntersectionDetail> {
        use HitIntersectionDetail as D;
        match self.intersection_detail {
            0 => Some(D::NotCalculated),
            1 => Some(D::Empty),
            2 => Some(D::FullyInside),
            3 => Some(D::FullyContains),
            4 => Some(D::Intersects),
            _ => None,
        }
    }
}
#[cfg(feature = "gpu")]
#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct Query {
    point: [f32; 2],
    region_max: [f32; 2],
    root_node_index: u32,
    primitive_count: u32,
    node_count: u32,
    primitive_index_count: u32,
    flags: u32,
    path_segment_count: u32,
}
#[cfg(feature = "gpu")]
const _: () = assert!(size_of::<Query>() == 40);
const _: () = assert!(size_of::<HitResult>() == 32);
