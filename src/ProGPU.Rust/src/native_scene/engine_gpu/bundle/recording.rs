//! Actual handle interning, compact span recording and pass/bundle replay.
use crate::{
    Error,
    native_scene::{
        engine_gpu::{GpuMemoryOwner, GpuOwner, NativeGpuMemoryInventory, NativeMaskBinding},
        engine_resources::NativeImageTexture,
        execution::span_commands::{
            BIND_GROUP_COUNT, SpanCommand, SpanWords, WHOLE_BUFFER, hash_span_words,
        },
    },
};
use std::{
    collections::{HashMap, HashSet},
    hash::{DefaultHasher, Hash, Hasher},
    ops::Range,
    sync::Arc,
};

/// One reference to each actual GPU handle across the candidate scene. The
/// finished spans retain only the shared handles they name.
#[derive(Default)]
pub(crate) struct SpanResourceTable {
    pipelines: HashMap<GpuOwner<wgpu::RenderPipeline>, u64>,
    groups: HashMap<GpuOwner<wgpu::BindGroup>, u64>,
    buffers: HashMap<GpuOwner<wgpu::Buffer>, u64>,
    last_id: u64,
}

fn intern<T: Clone + Eq + Hash>(
    table: &mut HashMap<GpuOwner<T>, u64>,
    last_id: &mut u64,
    handle: &T,
) -> Result<(u64, GpuOwner<T>), Error> {
    if let Some((held, &id)) = table.get_key_value(handle) {
        return Ok((id, held.clone()));
    }
    let id = last_id.checked_add(1).ok_or(Error::Capacity)?;
    table.try_reserve(1).map_err(|_| Error::Capacity)?;
    let handle = GpuOwner::new(handle.clone());
    table.insert(handle.clone(), id);
    *last_id = id;
    Ok((id, handle))
}

#[derive(PartialEq, Eq, Hash)]
enum Handle {
    Pipeline(GpuOwner<wgpu::RenderPipeline>),
    BindGroup(GpuOwner<wgpu::BindGroup>),
    Buffer(GpuOwner<wgpu::Buffer>),
}

#[derive(Default)]
pub(crate) struct SpanRecorder {
    words: SpanWords,
    handles: Vec<Handle>,
    local_ids: HashMap<u64, u64>,
    images: Vec<(NativeImageTexture, bool)>,
    image_ids: HashSet<(usize, bool)>,
    draws: usize,
}

impl SpanRecorder {
    pub fn pipeline(
        &mut self,
        table: &mut SpanResourceTable,
        pipeline: &wgpu::RenderPipeline,
    ) -> Result<(), Error> {
        let held = intern(&mut table.pipelines, &mut table.last_id, pipeline)?;
        let resource = self.retain(held, Handle::Pipeline)?;
        self.words.push(SpanCommand::Pipeline(resource))
    }

    pub fn bind_group(
        &mut self,
        table: &mut SpanResourceTable,
        slot: u32,
        group: &wgpu::BindGroup,
    ) -> Result<(), Error> {
        let held = intern(&mut table.groups, &mut table.last_id, group)?;
        let resource = self.retain(held, Handle::BindGroup)?;
        self.words.push(SpanCommand::BindGroup { slot, resource })
    }

    pub fn vertex(
        &mut self,
        table: &mut SpanResourceTable,
        buffer: &wgpu::Buffer,
    ) -> Result<(), Error> {
        let held = intern(&mut table.buffers, &mut table.last_id, buffer)?;
        let resource = self.retain(held, Handle::Buffer)?;
        self.words.push(SpanCommand::Vertex {
            resource,
            size: WHOLE_BUFFER,
        })
    }

    pub fn index(
        &mut self,
        table: &mut SpanResourceTable,
        buffer: &wgpu::Buffer,
    ) -> Result<(), Error> {
        let held = intern(&mut table.buffers, &mut table.last_id, buffer)?;
        let resource = self.retain(held, Handle::Buffer)?;
        self.words.push(SpanCommand::Index {
            resource,
            size: WHOLE_BUFFER,
        })
    }

    pub fn image_lease(&mut self, image: &NativeImageTexture, borrowed: bool) -> Result<(), Error> {
        let identity = (image.owner_identity(), borrowed);
        if self.image_ids.contains(&identity) {
            return Ok(());
        }
        self.images.try_reserve(1).map_err(|_| Error::Capacity)?;
        self.image_ids.try_reserve(1).map_err(|_| Error::Capacity)?;
        self.images.push((image.clone(), borrowed));
        self.image_ids.insert(identity);
        Ok(())
    }

    pub fn draw(&mut self, vertices: &Range<u32>, instances: &Range<u32>) -> Result<(), Error> {
        self.words.push(SpanCommand::Draw {
            vertex_count: vertices
                .end
                .checked_sub(vertices.start)
                .ok_or(Error::InvalidInput)?,
            instance_count: instances
                .end
                .checked_sub(instances.start)
                .ok_or(Error::InvalidInput)?,
            first_vertex: vertices.start,
            first_instance: instances.start,
        })?;
        self.draws += 1;
        Ok(())
    }

    pub fn draw_indexed(&mut self, indices: &Range<u32>, base_vertex: i32) -> Result<(), Error> {
        self.words.push(SpanCommand::Indexed {
            index_count: indices
                .end
                .checked_sub(indices.start)
                .ok_or(Error::InvalidInput)?,
            first_index: indices.start,
            base_vertex,
        })?;
        self.draws += 1;
        Ok(())
    }

    fn retain<T>(
        &mut self,
        (id, handle): (u64, GpuOwner<T>),
        wrap: impl FnOnce(GpuOwner<T>) -> Handle,
    ) -> Result<u64, Error> {
        if let Some(&local) = self.local_ids.get(&id) {
            return Ok(local);
        }
        self.local_ids.try_reserve(1).map_err(|_| Error::Capacity)?;
        self.handles.try_reserve(1).map_err(|_| Error::Capacity)?;
        let local = self.handles.len() as u64 + 1;
        self.handles.push(wrap(handle));
        self.local_ids.insert(id, local);
        Ok(local)
    }

    pub fn finish(
        self,
        expected_draws: usize,
        mask: Option<Arc<NativeMaskBinding>>,
    ) -> Result<GpuOwner<GpuSpanCommands>, Error> {
        if expected_draws == 0 || self.draws != expected_draws {
            return Err(Error::InvalidInput);
        }
        Ok(GpuOwner::new(GpuSpanCommands {
            words: self.words,
            handles: self.handles,
            images: self.images,
            mask,
            draws: self.draws,
        }))
    }
}

pub(crate) struct GpuSpanCommands {
    words: SpanWords,
    // Resources are numbered by first occurrence within this list. Unrelated
    // handles recorded earlier in the scene cannot change those numbers.
    handles: Vec<Handle>,
    // A bind group owns GPU storage. Original producer and pooled slot
    // reservations stay held independently for the lifetime of a kept list.
    images: Vec<(NativeImageTexture, bool)>,
    mask: Option<Arc<NativeMaskBinding>>,
    draws: usize,
}
impl GpuMemoryOwner for GpuSpanCommands {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for handle in &self.handles {
            if let Handle::Buffer(buffer) = handle {
                inventory.buffer(buffer)?;
            }
        }
        for (image, borrowed) in &self.images {
            if *borrowed {
                inventory.borrowed_view(image.view())?;
            } else {
                inventory.texture(image.texture())?;
            }
        }
        self.mask.visit_gpu_memory(inventory)
    }
}

impl GpuSpanCommands {
    pub fn draw_count(&self) -> usize {
        self.draws
    }

    pub fn content_eq(&self, other: &Self) -> bool {
        self.words.as_slice() == other.words.as_slice() && self.handles == other.handles
    }

    pub fn content_hash(&self, format: wgpu::TextureFormat) -> u64 {
        hash_span_words(
            hash(&format),
            self.words
                .as_slice()
                .iter()
                .copied()
                .chain(self.handles.iter().map(hash)),
        )
    }

    fn handle(&self, id: u64) -> Result<&Handle, Error> {
        id.checked_sub(1)
            .and_then(|index| usize::try_from(index).ok())
            .and_then(|index| self.handles.get(index))
            .ok_or(Error::InvalidInput)
    }
}

fn hash(value: &impl Hash) -> u64 {
    let mut hasher = DefaultHasher::new();
    value.hash(&mut hasher);
    hasher.finish()
}

/// Last state of the actual open pass. New passes, non-span drawing and bundle
/// execution clear this cache before the next direct span.
#[derive(Default)]
pub(crate) struct SpanReplayState {
    pipeline: Option<GpuOwner<wgpu::RenderPipeline>>,
    groups: [Option<GpuOwner<wgpu::BindGroup>>; BIND_GROUP_COUNT],
    vertex: Option<(GpuOwner<wgpu::Buffer>, u64)>,
    index: Option<(GpuOwner<wgpu::Buffer>, u64)>,
}

fn select<T: PartialEq>(current: &mut Option<GpuOwner<T>>, handle: &GpuOwner<T>) -> bool {
    if current.as_ref().is_some_and(|prior| prior == handle) {
        false
    } else {
        *current = Some(handle.clone());
        true
    }
}

fn select_buffer(
    current: &mut Option<(GpuOwner<wgpu::Buffer>, u64)>,
    buffer: &GpuOwner<wgpu::Buffer>,
    size: u64,
) -> bool {
    if current
        .as_ref()
        .is_some_and(|(prior, extent)| prior == buffer && *extent == size)
    {
        false
    } else {
        *current = Some((buffer.clone(), size));
        true
    }
}

fn binding_slice(buffer: &wgpu::Buffer, size: u64) -> Result<wgpu::BufferSlice<'_>, Error> {
    if size == WHOLE_BUFFER {
        Ok(buffer.slice(..))
    } else if size == 0 || size > buffer.size() {
        Err(Error::InvalidInput)
    } else {
        Ok(buffer.slice(..size))
    }
}

fn draw_range(first: u32, count: u32) -> Result<Range<u32>, Error> {
    Ok(first..first.checked_add(count).ok_or(Error::InvalidInput)?)
}

// Both sinks use the same validated word reader and state transitions.
macro_rules! encode_span {
    ($name:ident, $encoder:ty) => {
        pub fn $name<'a>(
            &'a self,
            encoder: &mut $encoder,
            state: &mut SpanReplayState,
        ) -> Result<(), Error> {
            self.words.visit(|command| {
                match command {
                    SpanCommand::Pipeline(resource) => {
                        let Handle::Pipeline(handle) = self.handle(resource)? else {
                            return Err(Error::InvalidInput);
                        };
                        if select(&mut state.pipeline, handle) {
                            encoder.set_pipeline(handle.as_ref());
                        }
                    }
                    SpanCommand::BindGroup { slot, resource } => {
                        let Handle::BindGroup(handle) = self.handle(resource)? else {
                            return Err(Error::InvalidInput);
                        };
                        if select(&mut state.groups[slot as usize], handle) {
                            encoder.set_bind_group(slot, handle.as_ref(), &[]);
                        }
                    }
                    SpanCommand::Vertex { resource, size } => {
                        let Handle::Buffer(handle) = self.handle(resource)? else {
                            return Err(Error::InvalidInput);
                        };
                        if select_buffer(&mut state.vertex, handle, size) {
                            encoder.set_vertex_buffer(0, binding_slice(handle, size)?);
                        }
                    }
                    SpanCommand::Index { resource, size } => {
                        let Handle::Buffer(handle) = self.handle(resource)? else {
                            return Err(Error::InvalidInput);
                        };
                        if select_buffer(&mut state.index, handle, size) {
                            encoder.set_index_buffer(
                                binding_slice(handle, size)?,
                                wgpu::IndexFormat::Uint32,
                            );
                        }
                    }
                    SpanCommand::Draw {
                        first_vertex,
                        vertex_count,
                        first_instance,
                        instance_count,
                    } => encoder.draw(
                        draw_range(first_vertex, vertex_count)?,
                        draw_range(first_instance, instance_count)?,
                    ),
                    SpanCommand::Indexed {
                        first_index,
                        index_count,
                        base_vertex,
                    } => encoder.draw_indexed(
                        draw_range(first_index, index_count)?,
                        base_vertex,
                        0..1,
                    ),
                }
                Ok(())
            })
        }
    };
}

impl GpuSpanCommands {
    encode_span!(encode_pass, wgpu::RenderPass<'_>);
    encode_span!(encode_bundle, wgpu::RenderBundleEncoder<'a>);
}
