//! Same-device retained query resources; canonical GPU geometry is unchanged.
use super::*;
use crate::native_scene::engine_gpu::{GpuMemoryOwner, NativeGpuMemoryInventory};
use crate::{Error, picture_archive::ArchiveHitIndex};
use std::{
    collections::HashMap,
    sync::{Arc, Mutex},
};
use wgpu::util::DeviceExt;
mod native_readback;
mod pipeline;
mod readback;
use native_readback::NativeReadback;
pub use readback::{HitQueryOutput, HitQueryWork};

/// Recorded GPU allocation, upload and submission work for a retained index.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct HitQueryMetrics {
    /// Original index bytes uploaded to the GPU.
    pub index_upload_bytes: u64,
    /// Bytes reserved for retained index and query buffers.
    pub index_buffer_bytes: u64,
    /// Bytes written for submitted query parameters.
    pub query_upload_bytes: u64,
    /// Bytes copied into host-readable result storage.
    pub readback_bytes: u64,
    /// Actual compute passes dispatched.
    pub compute_passes: u64,
    /// Actual queue submissions.
    pub submissions: u64,
    /// Lazily created compute pipelines.
    pub pipeline_creations: u32,
}

/// One immutable original index and its actual creating device. Query parameter,
/// result and staged scratch buffers are reused in submission order. Distinct
/// pending readbacks own distinct buffers and retain the complete source index.
pub struct GpuHitIndex {
    device: wgpu::Device,
    queue: wgpu::Queue,
    resources: Arc<Resources>,
    path: HitQueryExecution,
    families: u32,
    layout: wgpu::BindGroupLayout,
    pipeline_layout: wgpu::PipelineLayout,
    point_group: wgpu::BindGroup,
    list_group: wgpu::BindGroup,
    shader: Option<wgpu::ShaderModule>,
    pipelines: HashMap<&'static str, wgpu::ComputePipeline>,
    metrics: HitQueryMetrics,
    native_readback: Option<NativeReadback>,
}
#[derive(Clone)]
struct Resources {
    index: Arc<ArchiveHitIndex>,
    query: wgpu::Buffer,
    nodes: wgpu::Buffer,
    indices: wgpu::Buffer,
    primitives: wgpu::Buffer,
    segments: wgpu::Buffer,
    point: wgpu::Buffer,
    list: wgpu::Buffer,
    candidates: Option<wgpu::Buffer>,
    arguments: Option<wgpu::Buffer>,
    counts: [u32; 4],
}
impl GpuHitIndex {
    /// Upload the original index into the creating device and select its query policy.
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        index: Arc<ArchiveHitIndex>,
        preference: HitQueryExecution,
        identity: HitQueryDeviceIdentity,
    ) -> Result<Self> {
        let path = preference.resolve(identity);
        Self::make(device, queue, index, path, false, None)
    }

    pub(crate) fn new_native(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        index: Arc<ArchiveHitIndex>,
        ordered: bool,
        previous: Option<&Self>,
    ) -> Result<Self> {
        let path = if ordered {
            HitQueryExecution::OrderedStages
        } else {
            HitQueryExecution::SinglePass
        };
        let reusable = previous.filter(|old| {
            old.device == *device
                && old.queue == *queue
                && old.path == path
                && old.native_readback.is_some()
        });
        Self::make(device, queue, index, path, true, reusable)
    }

    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The WebGPU query retains the same prepared index, readback leases and GPU buffers on its event loop"
        )
    )]
    fn make(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        index: Arc<ArchiveHitIndex>,
        path: HitQueryExecution,
        native: bool,
        prior: Option<&Self>,
    ) -> Result<Self> {
        let counts = [
            index.primitives().len(),
            index.nodes().len(),
            index.primitive_indices().len(),
            index.path_segments().len(),
        ]
        .map(|n| u32::try_from(n).map_err(|_| Error::Capacity));
        let [primitives, nodes, indices, segments] = counts;
        let counts = [primitives?, nodes?, indices?, segments?];
        if counts[1] == 0 || !native && counts[..3].contains(&0) {
            return Err(Error::InvalidInput.into());
        }
        let limits = device.limits();
        let compute = HitQueryComputeLimits {
            max_storage_buffer_binding_size: limits.max_storage_buffer_binding_size,
            max_storage_buffers_per_shader_stage: limits.max_storage_buffers_per_shader_stage,
            max_compute_invocations_per_workgroup: limits.max_compute_invocations_per_workgroup,
            max_compute_workgroup_size_x: limits.max_compute_workgroup_size_x,
            max_compute_workgroups_per_dimension: limits.max_compute_workgroups_per_dimension,
        };
        let ordered = path == HitQueryExecution::OrderedStages;
        if (ordered && !compute.admits_ordered(counts[2], limits.max_buffer_size))
            || (!ordered
                && (limits.max_storage_buffers_per_shader_stage < 6
                    || limits.max_compute_invocations_per_workgroup == 0
                    || limits.max_compute_workgroup_size_x == 0
                    || limits.max_compute_workgroups_per_dimension == 0))
        {
            return Err(Error::UnsupportedExecution.into());
        }
        let sizes = [
            40,
            u64::from(counts[1]) * 32,
            u64::from(counts[2].max(1)) * 4,
            u64::from(counts[0].max(1)) * 128,
            u64::from(counts[3].max(1)) * 48,
            32,
            (MAX_HIT_RESULTS as u64 + 1) * 32,
        ];
        if sizes.iter().any(|&bytes| {
            bytes > limits.max_buffer_size
                || bytes > limits.max_storage_buffer_binding_size
                || bytes > u64::from(u32::MAX)
        }) {
            return Err(Error::Capacity.into());
        }
        let families = index
            .primitives()
            .iter()
            .fold(0u32, |bits, p| bits | (1 << p.kind.min(8)));
        let storage = wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST;
        let query = prior.map_or_else(
            || buffer(device, "ProGPU hit query", sizes[0], storage),
            |old| old.resources.query.clone(),
        );
        let nodes = uploaded(
            device,
            "ProGPU hit nodes",
            bytemuck::cast_slice(index.nodes()),
        );
        let indices = uploaded_or_empty(
            device,
            "ProGPU hit primitive references",
            bytemuck::cast_slice(index.primitive_indices()),
            &[0; 4],
        );
        let primitives = uploaded_or_empty(
            device,
            "ProGPU hit primitives",
            bytemuck::cast_slice(index.primitives()),
            &[0; 128],
        );
        let segments = if index.path_segments().is_empty() {
            uploaded(device, "ProGPU empty hit path record", &[0; 48])
        } else {
            uploaded(
                device,
                "ProGPU hit paths",
                bytemuck::cast_slice(index.path_segments()),
            )
        };
        let list = prior.map_or_else(
            || {
                buffer(
                    device,
                    "ProGPU ordered hit results",
                    sizes[6],
                    storage | wgpu::BufferUsages::COPY_SRC,
                )
            },
            |old| old.resources.list.clone(),
        );
        let point = if native {
            list.clone()
        } else {
            buffer(
                device,
                "ProGPU hit result",
                sizes[5],
                storage | wgpu::BufferUsages::COPY_SRC,
            )
        };
        let candidates = ordered.then(|| {
            buffer(
                device,
                "ProGPU ordered hit candidates",
                32 + 8 * u64::from(counts[2]),
                wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
            )
        });
        let arguments = ordered.then(|| {
            buffer(
                device,
                "ProGPU hit indirect dispatch",
                12,
                wgpu::BufferUsages::INDIRECT | wgpu::BufferUsages::COPY_DST,
            )
        });
        let native_readback =
            if let Some(readback) = prior.and_then(|old| old.native_readback.clone()) {
                Some(readback)
            } else if native {
                Some(NativeReadback::new(device, &list)?)
            } else {
                None
            };
        let index_buffer_bytes = sizes.iter().sum::<u64>() - if native { sizes[5] } else { 0 }
            + candidates.as_ref().map_or(0, wgpu::Buffer::size)
            + arguments.as_ref().map_or(0, wgpu::Buffer::size);
        let resources = Arc::new(Resources {
            index,
            query,
            nodes,
            indices,
            primitives,
            segments,
            point,
            list,
            candidates,
            arguments,
            counts,
        });
        let (layout, pipeline_layout) = if let Some(old) = prior {
            (old.layout.clone(), old.pipeline_layout.clone())
        } else {
            let layout = pipeline::layout(device, ordered);
            let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("ProGPU retained hit query layout"),
                bind_group_layouts: &[Some(&layout)],
                immediate_size: 0,
            });
            (layout, pipeline_layout)
        };
        let list_group = pipeline::bindings(device, &layout, &resources, &resources.list);
        let point_group = if native {
            list_group.clone()
        } else {
            pipeline::bindings(device, &layout, &resources, &resources.point)
        };
        let (shader, pipelines) = prior.map_or_else(
            || (None, HashMap::new()),
            |old| (old.shader.clone(), old.pipelines.clone()),
        );
        Ok(Self {
            device: device.clone(),
            queue: queue.clone(),
            resources,
            path,
            families,
            layout,
            pipeline_layout,
            point_group,
            list_group,
            shader,
            pipelines,
            metrics: HitQueryMetrics {
                index_buffer_bytes,
                index_upload_bytes: sizes[1..5].iter().sum(),
                ..Default::default()
            },
            native_readback,
        })
    }
    /// Borrow the immutable original index generation retained by this owner.
    pub fn index(&self) -> &Arc<ArchiveHitIndex> {
        &self.resources.index
    }
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "A rebound query shares the original immutable hit index with completed results"
        )
    )]
    pub(crate) fn rebind_native_source(&mut self, scene: &crate::native_scene::NativeScene) {
        let index = Arc::new(self.resources.index.rebind_native_owner(scene));
        Arc::make_mut(&mut self.resources).index = index;
    }
    /// Resolved compute execution policy for this device and index.
    pub fn execution(&self) -> HitQueryExecution {
        self.path
    }
    /// Return the accumulated work recorded by this GPU index.
    pub fn metrics(&self) -> HitQueryMetrics {
        self.metrics
    }
    /// Check whether the candidate is the actual creating device.
    pub fn is_owned_by(&self, device: &wgpu::Device) -> bool {
        self.device == *device
    }

    /// Original best-point query (flags zero), distinct from a one-slot list.
    pub async fn query_point(&mut self, point: [f32; 2]) -> Result<HitQueryWork> {
        self.begin(HitQueryShape::Point(point), None).await
    }
    /// Original bounded list query, retaining all raw output slots and counters.
    /// Zero capacity returns the source's default summary without dispatch.
    pub async fn query_all(
        &mut self,
        shape: HitQueryShape,
        capacity: usize,
    ) -> Result<HitQueryWork> {
        let capacity = capacity.min(MAX_HIT_RESULTS);
        if capacity == 0 {
            return Ok(HitQueryWork::empty(self.resources.index.clone(), self.path));
        }
        self.begin(shape, Some(capacity)).await
    }
    async fn begin(
        &mut self,
        shape: HitQueryShape,
        capacity: Option<usize>,
    ) -> Result<HitQueryWork> {
        let (point, region_max, flags, mode) = shape.parameters();
        self.encode_query(point, region_max, 0, flags, mode, capacity)
            .await
    }
    pub(crate) async fn begin_native(
        &mut self,
        request: crate::native_scene::wire::HitTestQuery,
    ) -> Result<HitQueryWork> {
        use crate::native_scene::wire::constants::*;
        if self.native_readback.is_none() || request.root_node_index >= self.resources.counts[1] {
            return Err(Error::InvalidInput.into());
        }
        let flags = request.flags;
        let requested = (flags & HIT_TEST_RESULT_CAPACITY_MASK) as usize;
        let mode = if flags & HIT_TEST_BOUNDS_REGION == 0 {
            0
        } else if flags & HIT_TEST_ELLIPSE_REGION == 0 {
            1
        } else {
            2
        };
        self.encode_query(
            [request.point.x, request.point.y],
            [request.region_max.x, request.region_max.y],
            request.root_node_index,
            flags,
            mode,
            (requested != 0).then_some(requested),
        )
        .await
    }
    async fn encode_query(
        &mut self,
        point: [f32; 2],
        region_max: [f32; 2],
        root_node_index: u32,
        flags: u32,
        mode: usize,
        capacity: Option<usize>,
    ) -> Result<HitQueryWork> {
        let owner = self
            .native_readback
            .as_ref()
            .map(|_| std::thread::current().id());
        let mut entries = [("", false); 12];
        let mut entry_count = 0;
        if self.path == HitQueryExecution::OrderedStages {
            entries[entry_count] = ("cs_collect", false);
            entry_count += 1;
            for family in 0..10 {
                if family == 0 || self.families & (1 << (family - 1)) != 0 {
                    entries[entry_count] = (pipeline::STAGES[mode][family], true);
                    entry_count += 1;
                }
            }
            entries[entry_count] = ("cs_merge", false);
            entry_count += 1;
        } else {
            entries[entry_count] = (["cs_point", "cs_bounds", "cs_ellipse"][mode], false);
            entry_count += 1;
        }
        let entries = &entries[..entry_count];
        for &(entry, _) in entries {
            self.prepare_pipeline(entry).await?;
        }
        if owner.is_some_and(|thread| thread != std::thread::current().id()) {
            return Err(Error::ResourceDomain.into());
        }
        let r = &self.resources;
        let query = Query {
            point,
            region_max,
            root_node_index,
            primitive_count: r.counts[0],
            node_count: r.counts[1],
            primitive_index_count: r.counts[2],
            flags: flags | capacity.unwrap_or(0) as u32,
            path_segment_count: r.counts[3],
        };
        let elements = capacity.map_or(1, |n| n + 1);
        let bytes = elements as u64 * 32;
        let output = if capacity.is_some() {
            &r.list
        } else {
            &r.point
        };
        let group = if capacity.is_some() {
            &self.list_group
        } else {
            &self.point_group
        };
        let miss = if self.native_readback.is_some() {
            HitResult {
                z_index: -f32::MAX,
                ..HitResult::MISS
            }
        } else {
            HitResult::MISS
        };
        let initial = [miss; MAX_HIT_RESULTS + 1];
        let staging = self.native_readback.as_ref().map_or_else(
            || {
                buffer(
                    &self.device,
                    "ProGPU hit readback",
                    bytes,
                    wgpu::BufferUsages::MAP_READ | wgpu::BufferUsages::COPY_DST,
                )
            },
            |readback| readback.staging.clone(),
        );
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU original ordered hit query"),
            });
        for &(entry, indirect) in entries {
            {
                let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some(entry),
                    timestamp_writes: None,
                });
                pass.set_pipeline(self.pipelines.get(entry).ok_or(Error::ResourceDomain)?);
                pass.set_bind_group(0, group, &[]);
                if indirect {
                    pass.dispatch_workgroups_indirect(
                        r.arguments.as_ref().ok_or(Error::ResourceDomain)?,
                        0,
                    );
                } else {
                    pass.dispatch_workgroups(1, 1, 1);
                }
            }
            if entry == "cs_collect" {
                encoder.copy_buffer_to_buffer(
                    r.candidates.as_ref().ok_or(Error::ResourceDomain)?,
                    16,
                    r.arguments.as_ref().ok_or(Error::ResourceDomain)?,
                    0,
                    12,
                );
            }
        }
        self.queue
            .write_buffer(&r.query, 0, bytemuck::bytes_of(&query));
        self.queue
            .write_buffer(output, 0, bytemuck::cast_slice(&initial[..elements]));
        let (submission, submissions, extra_passes, mapped_bytes) =
            if let Some(readback) = &self.native_readback {
                readback.submit(&self.device, &self.queue, encoder, output, elements)
            } else {
                encoder.copy_buffer_to_buffer(output, 0, &staging, 0, bytes);
                (self.queue.submit([encoder.finish()]), 1, 0, bytes)
            };
        let submitted_owners = self.resources.clone();
        crate::submission::retain_submitted(&self.queue, submitted_owners);
        self.metrics.submissions += submissions;
        self.metrics.compute_passes += entries.len() as u64 + extra_passes;
        self.metrics.query_upload_bytes += 40 + bytes;
        self.metrics.readback_bytes += mapped_bytes;
        Ok(HitQueryWork::pending(
            self.device.clone(),
            staging,
            submission,
            self.resources.clone(),
            self.path,
            capacity,
            mapped_bytes,
        ))
    }
}
impl GpuMemoryOwner for GpuHitIndex {
    fn visit_gpu_memory(
        &self,
        inventory: &mut NativeGpuMemoryInventory,
    ) -> std::result::Result<(), Error> {
        self.resources.visit_gpu_memory(inventory)?;
        self.native_readback.visit_gpu_memory(inventory)
    }
}
impl GpuMemoryOwner for Resources {
    fn visit_gpu_memory(
        &self,
        inventory: &mut NativeGpuMemoryInventory,
    ) -> std::result::Result<(), Error> {
        for buffer in [
            &self.query,
            &self.nodes,
            &self.indices,
            &self.primitives,
            &self.segments,
            &self.point,
            &self.list,
        ] {
            inventory.buffer(buffer)?;
        }
        self.candidates.visit_gpu_memory(inventory)?;
        self.arguments.visit_gpu_memory(inventory)
    }
}
fn uploaded_or_empty(
    device: &wgpu::Device,
    label: &str,
    data: &[u8],
    empty: &[u8],
) -> wgpu::Buffer {
    uploaded(device, label, if data.is_empty() { empty } else { data })
}
fn uploaded(device: &wgpu::Device, label: &str, contents: &[u8]) -> wgpu::Buffer {
    device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
        label: Some(label),
        contents,
        usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
    })
}
fn buffer(
    device: &wgpu::Device,
    label: &str,
    size: u64,
    usage: wgpu::BufferUsages,
) -> wgpu::Buffer {
    device.create_buffer(&wgpu::BufferDescriptor {
        label: Some(label),
        size,
        usage,
        mapped_at_creation: false,
    })
}
