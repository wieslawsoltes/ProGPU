//! Safe ProGPU wrappers for wgpu 31 Bottom-Level (BLAS) and Top-Level (TLAS)
//! hardware ray tracing acceleration structures.

use crate::ray_tracing::RayTracingError;
use wgpu::util::DeviceExt;

/// Triangle geometry input for creating and building a hardware [`ProGpuBlas`].
#[derive(Clone, Debug)]
pub struct TriangleBlasInput<'a> {
    /// Debug label for the BLAS and backing buffers.
    pub label: Option<&'a str>,
    /// World/local-space vertex positions (`[f32; 3]`).
    pub positions: &'a [[f32; 3]],
    /// Triangle index triples (`indices.len() % 3 == 0`).
    pub indices: &'a [u32],
    /// Optional row-major 3x4 affine pre-transform baked into the BLAS via
    /// [`wgpu::AccelerationStructureFlags::USE_TRANSFORM`] and `transform_buffer`.
    pub transform: Option<[f32; 12]>,
    /// Geometry flags (e.g. [`wgpu::AccelerationStructureGeometryFlags::OPAQUE`]).
    pub geometry_flags: wgpu::AccelerationStructureGeometryFlags,
    /// Acceleration structure build flags (e.g. `PREFER_FAST_TRACE`, `ALLOW_COMPACTION`).
    pub flags: wgpu::AccelerationStructureFlags,
    /// Build or update mode.
    pub update_mode: wgpu::AccelerationStructureUpdateMode,
}

/// Procedural AABB geometry input for creating and building a hardware [`ProGpuBlas`].
///
/// Each AABB is packed as `[min_x, min_y, min_z, max_x, max_y, max_z]` (24 bytes,
/// matching [`wgpu::AABB_GEOMETRY_MIN_STRIDE`]).
#[derive(Clone, Debug)]
pub struct AabbBlasInput<'a> {
    /// Debug label for the BLAS and backing AABB buffer.
    pub label: Option<&'a str>,
    /// Packed AABB primitives `[min_x, min_y, min_z, max_x, max_y, max_z]`.
    pub aabbs: &'a [[f32; 6]],
    /// Geometry flags.
    pub geometry_flags: wgpu::AccelerationStructureGeometryFlags,
    /// Acceleration structure build flags.
    pub flags: wgpu::AccelerationStructureFlags,
    /// Build or update mode.
    pub update_mode: wgpu::AccelerationStructureUpdateMode,
}

/// Owned hardware Bottom-Level Acceleration Structure (BLAS) together with its
/// GPU input buffers and size descriptors so it can be built, compacted, or rebuilt safely.
#[derive(Debug)]
pub struct ProGpuBlas {
    blas: wgpu::Blas,
    geometry: OwnedBlasGeometry,
    flags: wgpu::AccelerationStructureFlags,
    compacted: bool,
}

#[derive(Debug)]
enum OwnedBlasGeometry {
    Triangles {
        vertex_buffer: wgpu::Buffer,
        index_buffer: wgpu::Buffer,
        transform_buffer: Option<wgpu::Buffer>,
        size_desc: wgpu::BlasTriangleGeometrySizeDescriptor,
    },
    Aabbs {
        aabb_buffer: wgpu::Buffer,
        size_desc: wgpu::BlasAABBGeometrySizeDescriptor,
    },
}

impl ProGpuBlas {
    /// Borrow the underlying [`wgpu::Blas`].
    pub fn raw(&self) -> &wgpu::Blas {
        &self.blas
    }

    /// Raw opaque device handle for advanced raw instance buffer workflows.
    pub fn handle(&self) -> Option<u64> {
        self.blas.handle()
    }

    /// Flags this BLAS was created with.
    pub fn flags(&self) -> wgpu::AccelerationStructureFlags {
        self.flags
    }

    /// Whether this BLAS was created with [`wgpu::AccelerationStructureFlags::ALLOW_COMPACTION`].
    pub fn allows_compaction(&self) -> bool {
        self.flags
            .contains(wgpu::AccelerationStructureFlags::ALLOW_COMPACTION)
    }

    /// Whether this BLAS has already been compacted via [`wgpu::Queue::compact_blas`].
    pub fn is_compacted(&self) -> bool {
        self.compacted
    }

    /// Whether this BLAS is ready to be compacted (when created with `ALLOW_COMPACTION`).
    pub fn ready_for_compaction(&self) -> bool {
        self.blas.ready_for_compaction()
    }

    /// Asynchronously prepare this BLAS for compaction after its initial build submission.
    pub fn prepare_compaction_async(
        &self,
        callback: impl FnOnce(Result<(), wgpu::BlasAsyncError>) + wgpu::WasmNotSend + 'static,
    ) {
        self.blas.prepare_compaction_async(callback);
    }

    /// Replace the backing [`wgpu::Blas`] with its compacted form when [`Self::ready_for_compaction`]
    /// is `true`. Returns `Ok(true)` if compacted, `Ok(false)` if already compacted or not ready.
    pub fn compact_in_place(&mut self, queue: &wgpu::Queue) -> Result<bool, RayTracingError> {
        if self.compacted || !self.allows_compaction() || !self.blas.ready_for_compaction() {
            return Ok(false);
        }
        let compacted = queue.compact_blas(&self.blas);
        self.blas = compacted;
        self.compacted = true;
        Ok(true)
    }

    /// Construct a [`wgpu::BlasBuildEntry`] referencing this BLAS and its owned geometry buffers.
    pub fn build_entry(&self) -> wgpu::BlasBuildEntry<'_> {
        let geometry = match &self.geometry {
            OwnedBlasGeometry::Triangles {
                vertex_buffer,
                index_buffer,
                transform_buffer,
                size_desc,
            } => wgpu::BlasGeometries::TriangleGeometries(vec![wgpu::BlasTriangleGeometry {
                size: size_desc,
                vertex_buffer,
                first_vertex: 0,
                vertex_stride: std::mem::size_of::<[f32; 3]>() as u64,
                index_buffer: Some(index_buffer),
                first_index: Some(0),
                transform_buffer: transform_buffer.as_ref(),
                transform_buffer_offset: transform_buffer.as_ref().map(|_| 0),
            }]),
            OwnedBlasGeometry::Aabbs {
                aabb_buffer,
                size_desc,
            } => wgpu::BlasGeometries::AabbGeometries(vec![wgpu::BlasAabbGeometry {
                size: size_desc,
                stride: wgpu::AABB_GEOMETRY_MIN_STRIDE,
                aabb_buffer,
                primitive_offset: 0,
            }]),
        };
        wgpu::BlasBuildEntry {
            blas: &self.blas,
            geometry,
        }
    }
}

/// Instance entry placed inside a [`ProGpuTlas`].
#[derive(Clone, Debug)]
pub struct TlasInstanceInput<'a> {
    /// Referenced BLAS.
    pub blas: &'a ProGpuBlas,
    /// Row-major 3x4 affine transform mapping BLAS local space into world space.
    pub transform: [f32; 12],
    /// Lower 24-bit custom data accessible in ray queries (`instance_custom_data`) and
    /// ray tracing pipelines (`@builtin(instance_custom_data)`).
    pub custom_data: u32,
    /// 8-bit ray cull mask (default `0xFF`).
    pub mask: u8,
    /// Lower 24-bit intersection shader group index for ray tracing pipelines (must be `0`
    /// unless `EXPERIMENTAL_RAY_TRACING_PIPELINES` is enabled).
    pub intersection_index: u32,
    /// Per-instance acceleration structure flags (wgpu 31 PR #11080).
    pub flags: wgpu::AccelerationStructureInstanceFlags,
}

impl<'a> TlasInstanceInput<'a> {
    /// Create an untransformed instance referencing `blas`.
    pub fn from_blas_untransformed(blas: &'a ProGpuBlas) -> Self {
        Self::from_blas_transformed(
            blas,
            [1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0],
        )
    }

    /// Create a transformed instance referencing `blas`.
    pub fn from_blas_transformed(blas: &'a ProGpuBlas, transform: [f32; 12]) -> Self {
        Self {
            blas,
            transform,
            custom_data: 0,
            mask: 0xFF,
            intersection_index: 0,
            flags: wgpu::AccelerationStructureInstanceFlags::empty(),
        }
    }
}

/// Owned hardware Top-Level Acceleration Structure (TLAS).
#[derive(Debug)]
pub struct ProGpuTlas {
    tlas: wgpu::Tlas,
    max_instances: u32,
}

impl ProGpuTlas {
    /// Borrow the underlying [`wgpu::Tlas`].
    pub fn raw(&self) -> &wgpu::Tlas {
        &self.tlas
    }

    /// Mutably borrow the underlying [`wgpu::Tlas`].
    pub fn raw_mut(&mut self) -> &mut wgpu::Tlas {
        &mut self.tlas
    }

    /// Maximum instance capacity configured at creation time.
    pub fn max_instances(&self) -> u32 {
        self.max_instances
    }

    /// Binding resource for attaching this TLAS to a [`wgpu::BindGroup`].
    pub fn as_binding(&self) -> wgpu::BindingResource<'_> {
        self.tlas.as_binding()
    }

    /// Update a single TLAS instance slot in place via [`wgpu::Tlas::get_mut_single`].
    pub fn set_instance(
        &mut self,
        slot: usize,
        input: Option<&TlasInstanceInput<'_>>,
    ) -> Result<(), RayTracingError> {
        if slot >= self.max_instances as usize {
            return Err(RayTracingError::InvalidInput(format!(
                "TLAS instance slot {slot} exceeds capacity {}",
                self.max_instances
            )));
        }
        let entry = match input {
            Some(input) => {
                if (input.custom_data >> 24) != 0 {
                    return Err(RayTracingError::InvalidInput(format!(
                        "TLAS instance {slot} custom_data exceeds 24-bit limit"
                    )));
                }
                if (input.intersection_index >> 24) != 0 {
                    return Err(RayTracingError::InvalidInput(format!(
                        "TLAS instance {slot} intersection_index exceeds 24-bit limit"
                    )));
                }
                Some(wgpu::TlasInstance::new(
                    input.blas.raw(),
                    input.transform,
                    input.custom_data,
                    input.mask,
                    input.intersection_index,
                    input.flags,
                ))
            }
            None => None,
        };
        if let Some(target) = self.tlas.get_mut_single(slot) {
            *target = entry;
        }
        Ok(())
    }

    /// Populate instance slots in this TLAS. Remaining slots up to `max_instances` are cleared.
    pub fn set_instances(
        &mut self,
        instances: &[TlasInstanceInput<'_>],
    ) -> Result<(), RayTracingError> {
        if instances.len() > self.max_instances as usize {
            return Err(RayTracingError::InvalidInput(format!(
                "TLAS instance count {} exceeds capacity {}",
                instances.len(),
                self.max_instances
            )));
        }
        for (slot, input) in instances.iter().enumerate() {
            if (input.custom_data >> 24) != 0 {
                return Err(RayTracingError::InvalidInput(format!(
                    "TLAS instance {slot} custom_data exceeds 24-bit limit"
                )));
            }
            if (input.intersection_index >> 24) != 0 {
                return Err(RayTracingError::InvalidInput(format!(
                    "TLAS instance {slot} intersection_index exceeds 24-bit limit"
                )));
            }
            self.tlas[slot] = Some(wgpu::TlasInstance::new(
                input.blas.raw(),
                input.transform,
                input.custom_data,
                input.mask,
                input.intersection_index,
                input.flags,
            ));
        }
        for slot in instances.len()..self.max_instances as usize {
            self.tlas[slot] = None;
        }
        Ok(())
    }
}

fn require_acceleration_structure_feature(device: &wgpu::Device) -> Result<(), RayTracingError> {
    let features = device.features();
    if features.contains(wgpu::Features::EXPERIMENTAL_RAY_QUERY)
        || features.contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES)
    {
        Ok(())
    } else {
        Err(RayTracingError::UnsupportedFeature(
            "Creating BLAS/TLAS acceleration structures requires EXPERIMENTAL_RAY_QUERY or EXPERIMENTAL_RAY_TRACING_PIPELINES on the wgpu::Device".to_string(),
        ))
    }
}

/// Create a triangle-mesh [`ProGpuBlas`] ready to be built on a command encoder.
pub fn create_triangle_blas(
    device: &wgpu::Device,
    input: &TriangleBlasInput<'_>,
) -> Result<ProGpuBlas, RayTracingError> {
    require_acceleration_structure_feature(device)?;
    if input.positions.is_empty()
        || input.indices.is_empty()
        || !input.indices.len().is_multiple_of(3)
    {
        return Err(RayTracingError::InvalidInput(
            "Triangle BLAS requires non-empty vertices and a multiple-of-3 index slice".to_string(),
        ));
    }

    let vertex_buffer = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
        label: input.label,
        contents: bytemuck::cast_slice(input.positions),
        usage: wgpu::BufferUsages::BLAS_INPUT,
    });
    let index_buffer = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
        label: input.label,
        contents: bytemuck::cast_slice(input.indices),
        usage: wgpu::BufferUsages::BLAS_INPUT,
    });

    let mut flags = input.flags;
    let transform_buffer = input.transform.map(|xf| {
        flags |= wgpu::AccelerationStructureFlags::USE_TRANSFORM;
        device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: input.label,
            contents: bytemuck::cast_slice(&xf),
            usage: wgpu::BufferUsages::BLAS_INPUT,
        })
    });

    let size_desc = wgpu::BlasTriangleGeometrySizeDescriptor {
        vertex_format: wgpu::VertexFormat::Float32x3,
        vertex_count: input.positions.len() as u32,
        index_format: Some(wgpu::IndexFormat::Uint32),
        index_count: Some(input.indices.len() as u32),
        flags: input.geometry_flags,
    };

    let blas = device.create_blas(
        &wgpu::CreateBlasDescriptor {
            label: input.label,
            flags,
            update_mode: input.update_mode,
        },
        wgpu::BlasGeometrySizeDescriptors::Triangles {
            descriptors: vec![size_desc.clone()],
        },
    );

    Ok(ProGpuBlas {
        blas,
        geometry: OwnedBlasGeometry::Triangles {
            vertex_buffer,
            index_buffer,
            transform_buffer,
            size_desc,
        },
        flags,
        compacted: false,
    })
}

/// Create a procedural AABB [`ProGpuBlas`] ready to be built on a command encoder.
pub fn create_aabb_blas(
    device: &wgpu::Device,
    input: &AabbBlasInput<'_>,
) -> Result<ProGpuBlas, RayTracingError> {
    require_acceleration_structure_feature(device)?;
    if input.aabbs.is_empty() {
        return Err(RayTracingError::InvalidInput(
            "AABB BLAS requires at least one AABB primitive".to_string(),
        ));
    }

    let aabb_buffer = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
        label: input.label,
        contents: bytemuck::cast_slice(input.aabbs),
        usage: wgpu::BufferUsages::BLAS_INPUT,
    });

    let size_desc = wgpu::BlasAABBGeometrySizeDescriptor {
        primitive_count: input.aabbs.len() as u32,
        flags: input.geometry_flags,
    };

    let blas = device.create_blas(
        &wgpu::CreateBlasDescriptor {
            label: input.label,
            flags: input.flags,
            update_mode: input.update_mode,
        },
        wgpu::BlasGeometrySizeDescriptors::AABBs {
            descriptors: vec![size_desc.clone()],
        },
    );

    Ok(ProGpuBlas {
        blas,
        geometry: OwnedBlasGeometry::Aabbs {
            aabb_buffer,
            size_desc,
        },
        flags: input.flags,
        compacted: false,
    })
}

/// Create an empty [`ProGpuTlas`] with capacity for `max_instances`.
pub fn create_tlas(
    device: &wgpu::Device,
    label: Option<&str>,
    max_instances: u32,
    flags: wgpu::AccelerationStructureFlags,
    update_mode: wgpu::AccelerationStructureUpdateMode,
) -> Result<ProGpuTlas, RayTracingError> {
    require_acceleration_structure_feature(device)?;
    if max_instances == 0 {
        return Err(RayTracingError::InvalidInput(
            "TLAS max_instances must be at least 1".to_string(),
        ));
    }
    let tlas = device.create_tlas(&wgpu::CreateTlasDescriptor {
        label,
        max_instances,
        flags,
        update_mode,
    });
    Ok(ProGpuTlas {
        tlas,
        max_instances,
    })
}

/// Record BLAS and TLAS builds onto `encoder`.
pub fn build_acceleration_structures(
    encoder: &mut wgpu::CommandEncoder,
    blases: &[&ProGpuBlas],
    tlases: &[&ProGpuTlas],
) {
    let blas_entries: Vec<wgpu::BlasBuildEntry<'_>> =
        blases.iter().map(|b| b.build_entry()).collect();
    let tlas_refs: Vec<&wgpu::Tlas> = tlases.iter().map(|t| t.raw()).collect();
    encoder.build_acceleration_structures(blas_entries.iter(), tlas_refs);
}

/// Record a TLAS-only build or incremental refit onto `encoder` (without rebuilding any BLAS).
pub fn build_tlas(encoder: &mut wgpu::CommandEncoder, tlas: &ProGpuTlas) {
    encoder.build_acceleration_structures(std::iter::empty(), [tlas.raw()]);
}

/// Prepare and compact all `ALLOW_COMPACTION` BLASes in `blases` in one synchronized pass
/// (`Blas::prepare_compaction_async` + `Device::poll` + `Queue::compact_blas`).
///
/// Returns the number of BLASes newly compacted.
#[cfg(not(target_arch = "wasm32"))]
pub fn compact_blases_blocking(
    device: &wgpu::Device,
    queue: &wgpu::Queue,
    blases: &mut [ProGpuBlas],
) -> Result<usize, RayTracingError> {
    use std::sync::{
        Arc,
        atomic::{AtomicUsize, Ordering},
    };

    let mut pending = 0usize;
    let completed = Arc::new(AtomicUsize::new(0));
    let failed = Arc::new(AtomicUsize::new(0));

    for blas in blases.iter() {
        if !blas.is_compacted() && blas.allows_compaction() && !blas.ready_for_compaction() {
            pending += 1;
            let done = Arc::clone(&completed);
            let err = Arc::clone(&failed);
            blas.prepare_compaction_async(move |res| {
                if res.is_err() {
                    err.fetch_add(1, Ordering::Relaxed);
                }
                done.fetch_add(1, Ordering::Release);
            });
        }
    }

    if pending > 0 {
        let _ = device.poll(wgpu::PollType::Wait {
            submission_index: None,
            timeout: Some(std::time::Duration::from_secs(10)),
        });
    }

    let mut compacted_count = 0usize;
    for blas in blases.iter_mut() {
        if blas.compact_in_place(queue)? {
            compacted_count += 1;
        }
    }
    Ok(compacted_count)
}
