//! Persistent shelf-packed GPU atlases (glyph coverage, color glyph, content-keyed path atlas
//! with tiled compute + NativePathScatter) and content-keyed inline image texture cache.

use super::{
    pipelines::{NativeFrameCounters, PipelineKey, SharedPipelineCache},
    range_upload::{GrowBuffer, align_up_u64},
    records::*,
};
use crate::native_scene::wire;
use std::{
    collections::HashMap,
    hash::{BuildHasherDefault, Hasher},
    num::NonZeroU64,
};

/// Fast non-cryptographic FxHash for per-frame internal scene/atlas hash maps (zero SipHash).
#[derive(Default)]
pub(crate) struct FastHasher(u64);

impl Hasher for FastHasher {
    #[inline]
    fn finish(&self) -> u64 {
        self.0
    }
    #[inline]
    fn write(&mut self, bytes: &[u8]) {
        let mut h = self.0;
        let mut chunks = bytes.chunks_exact(8);
        for c in &mut chunks {
            let word = u64::from_ne_bytes([c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7]]);
            h = (h.rotate_left(5) ^ word).wrapping_mul(0x517C_C1B7_2722_0A95);
        }
        for &b in chunks.remainder() {
            h = (h.rotate_left(5) ^ u64::from(b)).wrapping_mul(0x517C_C1B7_2722_0A95);
        }
        self.0 = h;
    }
    #[inline]
    fn write_u32(&mut self, i: u32) {
        self.0 = (self.0.rotate_left(5) ^ u64::from(i)).wrapping_mul(0x517C_C1B7_2722_0A95);
    }
    #[inline]
    fn write_u64(&mut self, i: u64) {
        self.0 = (self.0.rotate_left(5) ^ i).wrapping_mul(0x517C_C1B7_2722_0A95);
    }
}

pub(crate) type FastHashMap<K, V> = HashMap<K, V, BuildHasherDefault<FastHasher>>;

const MAX_GLYPH_ATLAS_SIZE: u32 = 4096;
const MAX_PATH_ATLAS_SIZE: u32 = 8192;
const INITIAL_ATLAS_SIZE: u32 = 1024;
const ATLAS_GUTTER: u32 = 2;
const COPY_ROW_ALIGN: u32 = 256;
const COPY_OFFSET_ALIGN: u32 = 512;
const SCATTER_THRESHOLD: usize = 8;
/// Cap per-chunk path rasterization coverage staging and compute workgroups so huge cold frames
/// (e.g. 4K world maps with hundreds of polygons) keep `coverage_buf` bounded and stay well under
/// DX12's 2 s GPU TDR timeout.
const MAX_PATH_CHUNK_STAGING_BYTES: u32 = 16 * 1024 * 1024;
const MAX_PATH_CHUNK_WORKGROUPS: u32 = 4096;

/// Placed tile in an R8 coverage atlas.
#[derive(Clone, Copy, Debug, Default)]
pub(crate) struct AtlasTile {
    pub atlas_x: u32,
    pub atlas_y: u32,
    pub width: u32,
    pub height: u32,
    pub x_start: f32,
    pub y_start: f32,
    /// Frame-local atlas page index (`0` for the primary page; increments if the atlas
    /// overflows `MAX_ATLAS_SIZE` mid-frame so earlier draws keep sampling their page).
    pub page: u16,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) struct GlyphAtlasKey {
    pub face_id: u64,
    pub glyph_id: u32,
    pub scale_bits: u32,
    pub phase_x_bits: u32,
    pub binary: bool,
    pub content_hash: u64,
}

struct PendingGlyphRaster {
    tile: AtlasTile,
    record_index: u32,
    scale: f32,
    subpixel_x: f32,
    output_offset: u32,
    output_row_bytes: u32,
    binary: bool,
}

struct GlyphAtlasGpu {
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    _color_texture: wgpu::Texture,
    color_view: wgpu::TextureView,
    sampler: wgpu::Sampler,
    bind_group: wgpu::BindGroup,
}

struct ArchivedAtlasPage {
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    bind_group: wgpu::BindGroup,
}

/// Persistent GPU glyph coverage atlas + color bitmap atlas (allocated lazily on first glyph).
pub(crate) struct GlyphAtlas {
    size: u32,
    shelf_x: u32,
    shelf_y: u32,
    row_height: u32,
    epoch: u64,
    evictions: u64,
    growths: u64,
    gpu: Option<GlyphAtlasGpu>,
    archived_pages: Vec<ArchivedAtlasPage>,
    active_page: u16,
    tiles: FastHashMap<GlyphAtlasKey, AtlasTile>,
    // Pending raster staging (reused every frame)
    records: Vec<GpuGlyphRecord>,
    segments: Vec<GpuSegment>,
    pending: Vec<PendingGlyphRaster>,
    scatter_rasters: Vec<GpuScatterRaster>,
    uniform_bytes: Vec<u8>,
    staging_bytes: u32,
    record_buf: GrowBuffer,
    segment_buf: GrowBuffer,
    uniform_buf: GrowBuffer,
    coverage_buf: GrowBuffer,
    scatter_buf: GrowBuffer,
}

impl GlyphAtlas {
    pub fn new(initial_size: u32) -> Self {
        let size = initial_size.clamp(512, MAX_GLYPH_ATLAS_SIZE);
        Self {
            size,
            shelf_x: ATLAS_GUTTER,
            shelf_y: ATLAS_GUTTER,
            row_height: 0,
            epoch: 1,
            evictions: 0,
            growths: 0,
            gpu: None,
            archived_pages: Vec::new(),
            active_page: 0,
            tiles: FastHashMap::default(),
            records: Vec::new(),
            segments: Vec::new(),
            pending: Vec::new(),
            scatter_rasters: Vec::new(),
            uniform_bytes: Vec::new(),
            staging_bytes: 0,
            record_buf: GrowBuffer::new(
                "ProGPU glyph records",
                wgpu::BufferUsages::STORAGE,
                16 * 1024,
            ),
            segment_buf: GrowBuffer::new(
                "ProGPU glyph segments",
                wgpu::BufferUsages::STORAGE,
                64 * 1024,
            ),
            uniform_buf: GrowBuffer::new(
                "ProGPU glyph uniforms",
                wgpu::BufferUsages::UNIFORM,
                16 * 1024,
            ),
            coverage_buf: GrowBuffer::new(
                "ProGPU glyph coverage staging",
                wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
                64 * 1024,
            ),
            scatter_buf: GrowBuffer::new(
                "ProGPU glyph scatter rasters",
                wgpu::BufferUsages::STORAGE,
                8 * 1024,
            ),
        }
    }

    fn ensure_gpu<'a>(
        gpu: &'a mut Option<GlyphAtlasGpu>,
        size: u32,
        device: &wgpu::Device,
        pipelines: &SharedPipelineCache,
    ) -> &'a mut GlyphAtlasGpu {
        gpu.get_or_insert_with(|| {
            let (texture, view) = create_r8_atlas(device, size, "ProGPU glyph coverage atlas");
            let (color_texture, color_view) =
                create_rgba8_atlas(device, 64, "ProGPU color glyph atlas");
            let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
                label: Some("ProGPU glyph atlas sampler"),
                address_mode_u: wgpu::AddressMode::ClampToEdge,
                address_mode_v: wgpu::AddressMode::ClampToEdge,
                mag_filter: wgpu::FilterMode::Linear,
                min_filter: wgpu::FilterMode::Linear,
                mipmap_filter: wgpu::MipmapFilterMode::Nearest,
                ..Default::default()
            });
            let bind_group = build_text_atlas_bind_group(
                device,
                &pipelines.layouts.text_atlas,
                &sampler,
                &view,
                &color_view,
            );
            GlyphAtlasGpu {
                texture,
                view,
                _color_texture: color_texture,
                color_view,
                sampler,
                bind_group,
            }
        })
    }

    #[inline]
    pub fn bind_group_for_page(&self, page: u16) -> Option<&wgpu::BindGroup> {
        if let Some(archived) = self.archived_pages.get(usize::from(page)) {
            Some(&archived.bind_group)
        } else {
            self.gpu.as_ref().map(|g| &g.bind_group)
        }
    }

    #[allow(dead_code)]
    #[inline]
    pub fn size(&self) -> u32 {
        self.size
    }

    #[inline]
    pub fn last_staging_bytes(&self) -> u32 {
        self.staging_bytes
    }

    /// Approximate GPU memory currently held by glyph coverage/color atlases and staging buffers.
    pub fn gpu_memory_bytes(&self) -> u64 {
        let active = self.gpu.as_ref().map_or(0, |g| {
            let s = g.texture.size();
            let cs = g._color_texture.size();
            u64::from(s.width) * u64::from(s.height)
                + u64::from(cs.width) * u64::from(cs.height) * 4
        });
        let archived: u64 = self
            .archived_pages
            .iter()
            .map(|p| {
                let s = p.texture.size();
                u64::from(s.width) * u64::from(s.height)
            })
            .sum();
        active + archived + self.coverage_buf.capacity()
    }

    #[inline]
    pub fn stats(&self) -> (u64, u64, u64) {
        (
            u64::from(self.gpu.is_some()) + self.archived_pages.len() as u64,
            self.evictions,
            self.growths,
        )
    }

    pub fn begin_frame(&mut self) {
        self.archived_pages.clear();
        self.active_page = 0;
        self.records.clear();
        self.segments.clear();
        self.pending.clear();
        self.scatter_rasters.clear();
        self.staging_bytes = 0;
    }

    #[inline]
    pub fn get(&self, key: &GlyphAtlasKey) -> Option<AtlasTile> {
        self.tiles.get(key).map(|&tile| AtlasTile {
            page: self.active_page,
            ..tile
        })
    }

    /// Looks up or queues a glyph outline for rasterization into the persistent R8 atlas.
    #[allow(clippy::too_many_arguments)]
    pub fn resolve_or_queue(
        &mut self,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        key: GlyphAtlasKey,
        bounds: [f32; 4], // [min_x, min_y, max_x, max_y]
        segments: &[wire::PathSegment],
        scale: f32,
        subpixel_x: f32,
        binary: bool,
    ) -> AtlasTile {
        if let Some(&tile) = self.tiles.get(&key) {
            return AtlasTile {
                page: self.active_page,
                ..tile
            };
        }
        if segments.is_empty() || !scale.is_finite() || scale <= 0.0 {
            let empty = AtlasTile::default();
            self.tiles.insert(key, empty);
            return empty;
        }
        let pad = 4.0f32;
        let x0 = (bounds[0] * scale + subpixel_x).floor() - pad;
        let y0 = (-bounds[3] * scale).floor() - pad;
        let x1 = (bounds[2] * scale + subpixel_x).ceil() + pad;
        let y1 = (-bounds[1] * scale).ceil() + pad;
        let max_tile = MAX_GLYPH_ATLAS_SIZE.saturating_sub(ATLAS_GUTTER * 2);
        let w = ((x1 - x0).max(1.0) as u32).min(max_tile);
        let h = ((y1 - y0).max(1.0) as u32).min(max_tile);

        let (ax, ay) = self.allocate_slot(device, encoder, pipelines, w, h);
        let tile = AtlasTile {
            atlas_x: ax,
            atlas_y: ay,
            width: w,
            height: h,
            x_start: x0,
            y_start: y0,
            page: self.active_page,
        };
        let start_seg = self.segments.len() as u32;
        for seg in segments {
            self.segments.push(GpuSegment {
                p0: [seg.p0.x, seg.p0.y],
                p1: [seg.p1.x, seg.p1.y],
                p2: [seg.p2.x, seg.p2.y],
                p3: [seg.p3.x, seg.p3.y],
                segment_type: seg.kind,
                pad0: seg.pad0,
                pad1: seg.pad1,
                pad2: seg.pad2,
            });
        }
        let record_index = self.records.len() as u32;
        self.records.push(GpuGlyphRecord {
            start_segment: start_seg,
            segment_count: segments.len() as u32,
            min_x: bounds[0],
            min_y: bounds[1],
            max_x: bounds[2],
            max_y: bounds[3],
            pad0: 0,
            pad1: 0,
        });
        let row_bytes = w.div_ceil(COPY_ROW_ALIGN) * COPY_ROW_ALIGN;
        let offset = self.staging_bytes.div_ceil(COPY_OFFSET_ALIGN) * COPY_OFFSET_ALIGN;
        let byte_size = row_bytes.saturating_mul(h);
        self.staging_bytes = offset.saturating_add(byte_size);
        self.pending.push(PendingGlyphRaster {
            tile,
            record_index,
            scale,
            subpixel_x,
            output_offset: offset,
            output_row_bytes: row_bytes,
            binary,
        });
        self.tiles.insert(key, tile);
        tile
    }

    fn allocate_slot(
        &mut self,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        w: u32,
        h: u32,
    ) -> (u32, u32) {
        let gpu = Self::ensure_gpu(&mut self.gpu, self.size, device, pipelines);
        let need_w = w + ATLAS_GUTTER;
        let need_h = h + ATLAS_GUTTER;
        loop {
            if self.shelf_x + need_w > self.size && self.row_height > 0 {
                self.shelf_x = ATLAS_GUTTER;
                self.shelf_y += self.row_height + ATLAS_GUTTER;
                self.row_height = 0;
            }
            if self.shelf_x + need_w <= self.size && self.shelf_y + need_h <= self.size {
                break;
            }
            if self.size < MAX_GLYPH_ATLAS_SIZE {
                let new_size = (self.size * 2).min(MAX_GLYPH_ATLAS_SIZE);
                let (new_tex, new_view) =
                    create_r8_atlas(device, new_size, "ProGPU glyph coverage atlas");
                encoder.copy_texture_to_texture(
                    wgpu::TexelCopyTextureInfo {
                        texture: &gpu.texture,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::TexelCopyTextureInfo {
                        texture: &new_tex,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::Extent3d {
                        width: self.size,
                        height: self.size,
                        depth_or_array_layers: 1,
                    },
                );
                gpu.texture = new_tex;
                gpu.view = new_view;
                self.size = new_size;
                self.growths += 1;
                gpu.bind_group = build_text_atlas_bind_group(
                    device,
                    &pipelines.layouts.text_atlas,
                    &gpu.sampler,
                    &gpu.view,
                    &gpu.color_view,
                );
            } else {
                // Full at 4096x4096: archive the current page so draws already recorded earlier
                // in this frame (and pending rasters targeting it) stay intact, then start a
                // fresh clean page for subsequent draws.
                let (new_tex, new_view) =
                    create_r8_atlas(device, self.size, "ProGPU glyph coverage atlas");
                let new_bg = build_text_atlas_bind_group(
                    device,
                    &pipelines.layouts.text_atlas,
                    &gpu.sampler,
                    &new_view,
                    &gpu.color_view,
                );
                let old_tex = std::mem::replace(&mut gpu.texture, new_tex);
                let old_view = std::mem::replace(&mut gpu.view, new_view);
                let old_bg = std::mem::replace(&mut gpu.bind_group, new_bg);
                self.archived_pages.push(ArchivedAtlasPage {
                    texture: old_tex,
                    view: old_view,
                    bind_group: old_bg,
                });
                self.active_page = self.archived_pages.len() as u16;
                self.tiles.clear();
                self.shelf_x = ATLAS_GUTTER;
                self.shelf_y = ATLAS_GUTTER;
                self.row_height = 0;
                self.epoch += 1;
                self.evictions += 1;
                break;
            }
        }
        let x = self.shelf_x;
        let y = self.shelf_y;
        self.shelf_x += need_w;
        self.row_height = self.row_height.max(h);
        (x, y)
    }

    /// Encodes compute rasterization + atlas upload for any newly missed glyphs this frame.
    pub fn flush(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        counters: &mut NativeFrameCounters,
    ) {
        if self.pending.is_empty() {
            return;
        }
        let (_, rec_b) =
            self.record_buf
                .write_all(device, queue, bytemuck::cast_slice(&self.records));
        let (_, seg_b) =
            self.segment_buf
                .write_all(device, queue, bytemuck::cast_slice(&self.segments));
        counters.buffer_upload_bytes += rec_b + seg_b;
        counters.buffer_write_count += 2;
        self.coverage_buf
            .ensure(device, u64::from(self.staging_bytes.max(256)));

        let min_align = device.limits().min_uniform_buffer_offset_alignment.max(256) as usize;
        let stride = size_of::<GpuGlyphUniforms>().div_ceil(min_align) * min_align;
        let total_uniform_bytes = stride * self.pending.len();
        self.uniform_bytes.clear();
        self.uniform_bytes.resize(total_uniform_bytes, 0u8);
        for (i, p) in self.pending.iter().enumerate() {
            let u = GpuGlyphUniforms {
                x_start: p.tile.x_start,
                y_start: p.tile.y_start,
                scale: p.scale,
                glyph_index: p.record_index,
                output_offset_words: p.output_offset / 4,
                output_row_words: p.output_row_bytes / 4,
                width: p.tile.width,
                height: p.tile.height,
                subpixel_x: p.subpixel_x,
                atlas_x: p.tile.atlas_x as f32,
                atlas_y: p.tile.atlas_y as f32,
                pad2: 0.0,
            };
            let off = i * stride;
            self.uniform_bytes[off..off + size_of::<GpuGlyphUniforms>()]
                .copy_from_slice(bytemuck::bytes_of(&u));
        }
        let (_, uni_b) = self
            .uniform_buf
            .write_all(device, queue, &self.uniform_bytes);
        counters.buffer_upload_bytes += uni_b;
        counters.buffer_write_count += 1;

        let rec_buf = self.record_buf.buffer().expect("record_buf");
        let seg_buf = self.segment_buf.buffer().expect("segment_buf");
        let uni_buf = self.uniform_buf.buffer().expect("uniform_buf");
        let cov_buf = self.coverage_buf.buffer().expect("coverage_buf");

        let gray_pipe = pipelines.get_compute(PipelineKey::GlyphRaster, counters);
        let bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU glyph raster bg"),
            layout: &pipelines.layouts.glyph_compute,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                        buffer: uni_buf,
                        offset: 0,
                        size: NonZeroU64::new(size_of::<GpuGlyphUniforms>() as u64),
                    }),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: rec_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: seg_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: cov_buf.as_entire_binding(),
                },
            ],
        });
        {
            let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU glyph atlas compute"),
                timestamp_writes: None,
            });
            counters.compute_pass_count += 1;
            cpass.set_pipeline(&gray_pipe);
            for (i, p) in self.pending.iter().enumerate() {
                let _ = p.binary;
                cpass.set_bind_group(0, &bg, &[(i * stride) as u32]);
                let wg_x = p.tile.width.div_ceil(64).max(1);
                let wg_y = p.tile.height.div_ceil(16).max(1);
                cpass.dispatch_workgroups(wg_x, wg_y, 1);
                counters.dispatch_count += 1;
            }
        }

        // Copy rasterized glyphs into the R8 atlas (use single-draw NativePathScatter when >= 8!).
        let gpu = self.gpu.as_ref().expect("glyph atlas gpu initialized");
        let page_count = self.archived_pages.len() + 1;
        if self.pending.len() >= SCATTER_THRESHOLD {
            self.scatter_rasters.clear();
            let mut page_ranges: Vec<(usize, u32, u32)> = Vec::with_capacity(page_count);
            for page_idx in 0..page_count {
                let start = self.scatter_rasters.len() as u32;
                let page_u16 = page_idx as u16;
                for p in &self.pending {
                    if p.tile.page == page_u16 {
                        self.scatter_rasters.push(GpuScatterRaster {
                            atlas_x: p.tile.atlas_x,
                            atlas_y: p.tile.atlas_y,
                            width: p.tile.width,
                            height: p.tile.height,
                            offset: p.output_offset,
                            row_bytes: p.output_row_bytes,
                            atlas_size: self.size,
                            reserved: 0,
                        });
                    }
                }
                let end = self.scatter_rasters.len() as u32;
                if end > start {
                    page_ranges.push((page_idx, start, end));
                }
            }
            let (_, sc_b) = self.scatter_buf.write_all(
                device,
                queue,
                bytemuck::cast_slice(&self.scatter_rasters),
            );
            counters.buffer_upload_bytes += sc_b;
            counters.buffer_write_count += 1;
            let sc_buf = self.scatter_buf.buffer().expect("scatter_buf");
            let pipe = pipelines.get_render(PipelineKey::PathScatter, counters);
            let bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU glyph scatter bg"),
                layout: &pipelines.layouts.path_scatter,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: cov_buf.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: sc_buf.as_entire_binding(),
                    },
                ],
            });
            for (page_idx, start, end) in page_ranges {
                let target_view = if let Some(archived) = self.archived_pages.get(page_idx) {
                    &archived.view
                } else {
                    &gpu.view
                };
                let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("ProGPU glyph scatter pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: target_view,
                        depth_slice: None,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    ..Default::default()
                });
                rpass.set_pipeline(&pipe);
                rpass.set_bind_group(0, &bg, &[]);
                rpass.draw(0..6, start..end);
                counters.render_pass_count += 1;
                counters.draw_call_count += 1;
            }
        } else {
            for p in &self.pending {
                let target_tex =
                    if let Some(archived) = self.archived_pages.get(usize::from(p.tile.page)) {
                        &archived.texture
                    } else {
                        &gpu.texture
                    };
                encoder.copy_buffer_to_texture(
                    wgpu::TexelCopyBufferInfo {
                        buffer: cov_buf,
                        layout: wgpu::TexelCopyBufferLayout {
                            offset: u64::from(p.output_offset),
                            bytes_per_row: Some(p.output_row_bytes),
                            rows_per_image: Some(p.tile.height),
                        },
                    },
                    wgpu::TexelCopyTextureInfo {
                        texture: target_tex,
                        mip_level: 0,
                        origin: wgpu::Origin3d {
                            x: p.tile.atlas_x,
                            y: p.tile.atlas_y,
                            z: 0,
                        },
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::Extent3d {
                        width: p.tile.width,
                        height: p.tile.height,
                        depth_or_array_layers: 1,
                    },
                );
            }
        }
        counters.glyphs_rasterized += self.pending.len() as u64;
        self.pending.clear();
    }

    pub fn trim_staging(&mut self) {
        self.record_buf.trim();
        self.segment_buf.trim();
        self.uniform_buf.trim();
        self.coverage_buf.trim();
        self.scatter_buf.trim();
    }

    /// Releases the GPU glyph atlas texture, archived pages, cached tile table, and staging buffers.
    pub fn trim_memory(&mut self) {
        self.gpu = None;
        self.archived_pages.clear();
        self.archived_pages.shrink_to_fit();
        self.tiles.clear();
        self.tiles.shrink_to_fit();
        self.records.clear();
        self.records.shrink_to_fit();
        self.segments.clear();
        self.segments.shrink_to_fit();
        self.pending.clear();
        self.pending.shrink_to_fit();
        self.scatter_rasters.clear();
        self.scatter_rasters.shrink_to_fit();
        self.uniform_bytes.clear();
        self.uniform_bytes.shrink_to_fit();
        self.size = INITIAL_ATLAS_SIZE.min(MAX_GLYPH_ATLAS_SIZE);
        self.shelf_x = ATLAS_GUTTER;
        self.shelf_y = ATLAS_GUTTER;
        self.row_height = 0;
        self.active_page = 0;
        self.staging_bytes = 0;
        self.trim_staging();
    }
}

/// Content-keyed persistent path coverage atlas using tiled compute + `NativePathScatter.wgsl`.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) struct PathAtlasKey {
    pub content_hash: u64,
    pub seg_count: u32,
    pub fill_rule: u32,
    pub sample_grid: u32,
    pub scale_x_bits: u32,
    pub scale_y_bits: u32,
    pub subpixel_x_bits: u32,
    pub subpixel_y_bits: u32,
    pub min_x_bits: u32,
    pub min_y_bits: u32,
    pub max_x_bits: u32,
    pub max_y_bits: u32,
}

struct PendingPathRaster {
    tile: AtlasTile,
    pixel_x_start: f32,
    pixel_y_start: f32,
    record_index: u32,
    scale_x: f32,
    scale_y: f32,
    sample_grid: u32,
    output_offset: u32,
    output_row_bytes: u32,
    only_lines: bool,
    only_lines_or_cubics: bool,
}

struct PathAtlasGpu {
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    sampler: wgpu::Sampler,
    bind_group: wgpu::BindGroup,
    dummy_combine_buf: wgpu::Buffer,
}

pub(crate) struct PathAtlas {
    size: u32,
    shelf_x: u32,
    shelf_y: u32,
    row_height: u32,
    gpu: Option<PathAtlasGpu>,
    archived_pages: Vec<ArchivedAtlasPage>,
    active_page: u16,
    frame_live_tiles: u32,
    frame_live_area: u64,
    frame_new_area: u64,
    frame_hit_area: u64,
    tiles: FastHashMap<PathAtlasKey, AtlasTile>,
    records: Vec<GpuPathRecord>,
    segments: Vec<GpuSegment>,
    pending: Vec<PendingPathRaster>,
    scatter_rasters: Vec<GpuScatterRaster>,
    staging_bytes: u32,
    record_buf: GrowBuffer,
    segment_buf: GrowBuffer,
    uniform_buf: GrowBuffer,
    coverage_buf: GrowBuffer,
    scatter_buf: GrowBuffer,
}

impl PathAtlas {
    pub fn new(initial_size: u32) -> Self {
        let size = initial_size.clamp(512, MAX_PATH_ATLAS_SIZE);
        Self {
            size,
            shelf_x: ATLAS_GUTTER,
            shelf_y: ATLAS_GUTTER,
            row_height: 0,
            gpu: None,
            archived_pages: Vec::new(),
            active_page: 0,
            frame_live_tiles: 0,
            frame_live_area: 0,
            frame_new_area: 0,
            frame_hit_area: 0,
            tiles: FastHashMap::default(),
            records: Vec::new(),
            segments: Vec::new(),
            pending: Vec::new(),
            scatter_rasters: Vec::new(),
            staging_bytes: 0,
            record_buf: GrowBuffer::new(
                "ProGPU path records",
                wgpu::BufferUsages::STORAGE,
                16 * 1024,
            ),
            segment_buf: GrowBuffer::new(
                "ProGPU path segments",
                wgpu::BufferUsages::STORAGE,
                64 * 1024,
            ),
            uniform_buf: GrowBuffer::new(
                "ProGPU path uniforms",
                wgpu::BufferUsages::STORAGE,
                16 * 1024,
            ),
            coverage_buf: GrowBuffer::new(
                "ProGPU path coverage staging",
                wgpu::BufferUsages::STORAGE
                    | wgpu::BufferUsages::COPY_SRC
                    | wgpu::BufferUsages::COPY_DST,
                128 * 1024,
            ),
            scatter_buf: GrowBuffer::new(
                "ProGPU path scatter",
                wgpu::BufferUsages::STORAGE,
                8 * 1024,
            ),
        }
    }

    fn ensure_gpu<'a>(
        gpu: &'a mut Option<PathAtlasGpu>,
        size: u32,
        device: &wgpu::Device,
        pipelines: &SharedPipelineCache,
    ) -> &'a mut PathAtlasGpu {
        gpu.get_or_insert_with(|| {
            let (texture, view) = create_r8_atlas(device, size, "ProGPU path coverage atlas");
            let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
                label: Some("ProGPU path atlas sampler"),
                address_mode_u: wgpu::AddressMode::ClampToEdge,
                address_mode_v: wgpu::AddressMode::ClampToEdge,
                mag_filter: wgpu::FilterMode::Linear,
                min_filter: wgpu::FilterMode::Linear,
                mipmap_filter: wgpu::MipmapFilterMode::Nearest,
                ..Default::default()
            });
            let bind_group = build_texture_bind_group(
                device,
                &pipelines.layouts.texture_binding,
                &sampler,
                &view,
                "ProGPU path atlas bg",
            );
            let dummy_combine_buf = device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("ProGPU dummy combine"),
                size: 64,
                usage: wgpu::BufferUsages::STORAGE,
                mapped_at_creation: false,
            });
            PathAtlasGpu {
                texture,
                view,
                sampler,
                bind_group,
                dummy_combine_buf,
            }
        })
    }

    #[inline]
    pub fn bind_group_for_page(&self, page: u16) -> Option<&wgpu::BindGroup> {
        if let Some(archived) = self.archived_pages.get(usize::from(page)) {
            Some(&archived.bind_group)
        } else {
            self.gpu.as_ref().map(|g| &g.bind_group)
        }
    }

    #[allow(dead_code)]
    #[inline]
    pub fn size(&self) -> u32 {
        self.size
    }

    #[inline]
    pub fn last_staging_bytes(&self) -> u32 {
        self.staging_bytes
    }

    /// Approximate GPU memory currently held by path atlas textures, archived pages, and coverage staging.
    pub fn gpu_memory_bytes(&self) -> u64 {
        let active = self.gpu.as_ref().map_or(0, |g| {
            let s = g.texture.size();
            u64::from(s.width) * u64::from(s.height)
        });
        let archived: u64 = self
            .archived_pages
            .iter()
            .map(|p| {
                let s = p.texture.size();
                u64::from(s.width) * u64::from(s.height)
            })
            .sum();
        active + archived + self.coverage_buf.capacity()
    }

    pub fn begin_frame(&mut self) {
        // Reclaim stale tiles in-place before an animated frame overflows 4096x4096 (16 MiB)
        // into 8192x8192 (64 MiB). Static/mostly-cached UI frames keep all cached tiles.
        let atlas_area = u64::from(self.size) * u64::from(self.size);
        let used_rows = self.shelf_y.saturating_add(self.row_height);
        let remaining_area = u64::from(self.size) * u64::from(self.size.saturating_sub(used_rows));
        if self.size >= 4096
            && self.frame_new_area > 0
            && self.frame_new_area > self.frame_hit_area
            && self.frame_live_area.saturating_mul(2) < atlas_area
            && (used_rows >= (self.size / 2)
                || self.frame_new_area.saturating_mul(2) > remaining_area)
        {
            self.tiles.clear();
            self.shelf_x = ATLAS_GUTTER;
            self.shelf_y = ATLAS_GUTTER;
            self.row_height = 0;
        }
        self.archived_pages.clear();
        self.active_page = 0;
        self.frame_live_tiles = 0;
        self.frame_live_area = 0;
        self.frame_new_area = 0;
        self.frame_hit_area = 0;
        self.records.clear();
        self.segments.clear();
        self.pending.clear();
        self.scatter_rasters.clear();
        self.staging_bytes = 0;
    }

    #[allow(clippy::too_many_arguments)]
    pub fn resolve_or_queue(
        &mut self,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        segments: &[wire::PathSegment],
        bounds: [f32; 4],
        fill_rule: u32,
        scale_x: f32,
        scale_y: f32,
        subpixel_x: f32,
        subpixel_y: f32,
        sample_grid: u32,
    ) -> AtlasTile {
        if segments.is_empty()
            || !scale_x.is_finite()
            || scale_x <= 0.0
            || !scale_y.is_finite()
            || scale_y <= 0.0
        {
            return AtlasTile::default();
        }
        let content_hash = hash_segments(segments);
        let key = PathAtlasKey {
            content_hash,
            seg_count: segments.len() as u32,
            fill_rule,
            sample_grid,
            scale_x_bits: scale_x.to_bits(),
            scale_y_bits: scale_y.to_bits(),
            subpixel_x_bits: subpixel_x.to_bits(),
            subpixel_y_bits: subpixel_y.to_bits(),
            min_x_bits: bounds[0].to_bits(),
            min_y_bits: bounds[1].to_bits(),
            max_x_bits: bounds[2].to_bits(),
            max_y_bits: bounds[3].to_bits(),
        };
        if let Some(&tile) = self.tiles.get(&key) {
            let area = u64::from(tile.width + ATLAS_GUTTER) * u64::from(tile.height + ATLAS_GUTTER);
            self.frame_live_tiles = self.frame_live_tiles.saturating_add(1);
            self.frame_live_area = self.frame_live_area.saturating_add(area);
            self.frame_hit_area = self.frame_hit_area.saturating_add(area);
            return AtlasTile {
                page: self.active_page,
                ..tile
            };
        }
        let pad = 4.0f32;
        let x0 = (bounds[0] * scale_x + subpixel_x - pad).floor();
        let y0 = (bounds[1] * scale_y + subpixel_y - pad).floor();
        let x1 = (bounds[2] * scale_x + subpixel_x + pad).ceil();
        let y1 = (bounds[3] * scale_y + subpixel_y + pad).ceil();
        let max_atlas = device
            .limits()
            .max_texture_dimension_2d
            .clamp(512, MAX_PATH_ATLAS_SIZE);
        let max_tile = max_atlas.saturating_sub(ATLAS_GUTTER * 2);
        let w = ((x1 - x0).max(1.0) as u32).min(max_tile);
        let h = ((y1 - y0).max(1.0) as u32).min(max_tile);

        let (ax, ay) = self.allocate_slot(device, encoder, pipelines, w, h, max_atlas);
        let area = u64::from(w + ATLAS_GUTTER) * u64::from(h + ATLAS_GUTTER);
        self.frame_live_tiles = self.frame_live_tiles.saturating_add(1);
        self.frame_live_area = self.frame_live_area.saturating_add(area);
        self.frame_new_area = self.frame_new_area.saturating_add(area);
        let pixel_x_start = x0 - subpixel_x;
        let pixel_y_start = y0 - subpixel_y;
        let tile = AtlasTile {
            atlas_x: ax,
            atlas_y: ay,
            width: w,
            height: h,
            x_start: pixel_x_start / scale_x,
            y_start: pixel_y_start / scale_y,
            page: self.active_page,
        };
        let start_seg = self.segments.len() as u32;
        let mut only_lines = true;
        let mut only_lines_or_cubics = true;
        for seg in segments {
            if seg.kind != 0 {
                only_lines = false;
                if seg.kind != 2 {
                    only_lines_or_cubics = false;
                }
            }
            self.segments.push(GpuSegment {
                p0: [seg.p0.x, seg.p0.y],
                p1: [seg.p1.x, seg.p1.y],
                p2: [seg.p2.x, seg.p2.y],
                p3: [seg.p3.x, seg.p3.y],
                segment_type: seg.kind,
                pad0: seg.pad0,
                pad1: seg.pad1,
                pad2: seg.pad2,
            });
        }
        let record_index = self.records.len() as u32;
        self.records.push(GpuPathRecord {
            start_segment: start_seg,
            segment_count: segments.len() as u32,
            min_x: bounds[0],
            min_y: bounds[1],
            max_x: bounds[2],
            max_y: bounds[3],
            fill_rule,
            pad1: 0,
        });
        let row_bytes = w.div_ceil(COPY_ROW_ALIGN) * COPY_ROW_ALIGN;
        let offset = self.staging_bytes.div_ceil(COPY_OFFSET_ALIGN) * COPY_OFFSET_ALIGN;
        self.staging_bytes = offset.saturating_add(row_bytes.saturating_mul(h));
        self.pending.push(PendingPathRaster {
            tile,
            pixel_x_start,
            pixel_y_start,
            record_index,
            scale_x,
            scale_y,
            sample_grid: sample_grid.clamp(1, 8),
            output_offset: offset,
            output_row_bytes: row_bytes,
            only_lines,
            only_lines_or_cubics,
        });
        self.tiles.insert(key, tile);
        tile
    }

    fn allocate_slot(
        &mut self,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        w: u32,
        h: u32,
        max_atlas: u32,
    ) -> (u32, u32) {
        let gpu = Self::ensure_gpu(&mut self.gpu, self.size, device, pipelines);
        let need_w = w + ATLAS_GUTTER;
        let need_h = h + ATLAS_GUTTER;
        loop {
            if self.shelf_x + need_w > self.size && self.row_height > 0 {
                self.shelf_x = ATLAS_GUTTER;
                self.shelf_y += self.row_height + ATLAS_GUTTER;
                self.row_height = 0;
            }
            if self.shelf_x + need_w <= self.size && self.shelf_y + need_h <= self.size {
                break;
            }
            if self.frame_live_tiles == 0
                && !self.tiles.is_empty()
                && self.size >= 4096
                && need_w + ATLAS_GUTTER <= self.size
                && need_h + ATLAS_GUTTER <= self.size
            {
                self.tiles.clear();
                self.shelf_x = ATLAS_GUTTER;
                self.shelf_y = ATLAS_GUTTER;
                self.row_height = 0;
                break;
            }
            if self.size < max_atlas {
                let new_size = (self.size * 2).min(max_atlas);
                let (new_tex, new_view) =
                    create_r8_atlas(device, new_size, "ProGPU path coverage atlas");
                encoder.copy_texture_to_texture(
                    wgpu::TexelCopyTextureInfo {
                        texture: &gpu.texture,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::TexelCopyTextureInfo {
                        texture: &new_tex,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::Extent3d {
                        width: self.size,
                        height: self.size,
                        depth_or_array_layers: 1,
                    },
                );
                gpu.texture = new_tex;
                gpu.view = new_view;
                self.size = new_size;
                gpu.bind_group = build_texture_bind_group(
                    device,
                    &pipelines.layouts.texture_binding,
                    &gpu.sampler,
                    &gpu.view,
                    "ProGPU path atlas bg",
                );
            } else {
                // Full at max size: archive the current page so earlier draws in this frame
                // (and any pending rasters targeting it) remain intact, then allocate a clean
                // texture for subsequent tiles.
                let (new_tex, new_view) =
                    create_r8_atlas(device, self.size, "ProGPU path coverage atlas");
                let new_bg = build_texture_bind_group(
                    device,
                    &pipelines.layouts.texture_binding,
                    &gpu.sampler,
                    &new_view,
                    "ProGPU path atlas bg",
                );
                let old_tex = std::mem::replace(&mut gpu.texture, new_tex);
                let old_view = std::mem::replace(&mut gpu.view, new_view);
                let old_bg = std::mem::replace(&mut gpu.bind_group, new_bg);
                self.archived_pages.push(ArchivedAtlasPage {
                    texture: old_tex,
                    view: old_view,
                    bind_group: old_bg,
                });
                self.active_page = self.archived_pages.len() as u16;
                self.tiles.clear();
                self.shelf_x = ATLAS_GUTTER;
                self.shelf_y = ATLAS_GUTTER;
                self.row_height = 0;
                break;
            }
        }
        let x = self.shelf_x;
        let y = self.shelf_y;
        self.shelf_x += need_w;
        self.row_height = self.row_height.max(h);
        (x, y)
    }

    pub fn flush(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        counters: &mut NativeFrameCounters,
    ) {
        if self.pending.is_empty() {
            return;
        }
        let (_, rec_b) =
            self.record_buf
                .write_all(device, queue, bytemuck::cast_slice(&self.records));
        let (_, seg_b) =
            self.segment_buf
                .write_all(device, queue, bytemuck::cast_slice(&self.segments));
        counters.buffer_upload_bytes += rec_b + seg_b;
        counters.buffer_write_count += 2;

        // Partition pending path rasters into bounded staging/workgroup chunks so `coverage_buf`
        // stays small and massive cold frames never exceed DX12's 2 s GPU TDR timeout.
        // Normal frames fit in a single chunk with zero extra submits.
        let mut chunks: Vec<(usize, usize, u32)> = Vec::new();
        let mut chunk_start = 0usize;
        let mut chunk_bytes = 0u32;
        let mut chunk_wgs = 0u32;
        let mut max_chunk_bytes = 0u32;
        for (i, p) in self.pending.iter_mut().enumerate() {
            let item_bytes = p.output_row_bytes.saturating_mul(p.tile.height);
            let item_wgs = p
                .tile
                .width
                .div_ceil(64)
                .max(1)
                .saturating_mul(p.tile.height.div_ceil(16).max(1));
            let aligned_off = chunk_bytes.div_ceil(COPY_OFFSET_ALIGN) * COPY_OFFSET_ALIGN;
            let next_bytes = aligned_off.saturating_add(item_bytes);
            if i > chunk_start
                && (next_bytes > MAX_PATH_CHUNK_STAGING_BYTES
                    || chunk_wgs.saturating_add(item_wgs) > MAX_PATH_CHUNK_WORKGROUPS)
            {
                max_chunk_bytes = max_chunk_bytes.max(chunk_bytes);
                chunks.push((chunk_start, i, chunk_bytes));
                chunk_start = i;
                chunk_bytes = 0;
                chunk_wgs = 0;
            }
            let off = chunk_bytes.div_ceil(COPY_OFFSET_ALIGN) * COPY_OFFSET_ALIGN;
            p.output_offset = off;
            chunk_bytes = off.saturating_add(item_bytes);
            chunk_wgs = chunk_wgs.saturating_add(item_wgs);
        }
        if chunk_start < self.pending.len() {
            max_chunk_bytes = max_chunk_bytes.max(chunk_bytes);
            chunks.push((chunk_start, self.pending.len(), chunk_bytes));
        }

        self.coverage_buf
            .ensure(device, u64::from(max_chunk_bytes.max(256)));

        let align = device.limits().min_storage_buffer_offset_alignment.max(256) as usize;
        let page_count = self.archived_pages.len() + 1;
        let multi_chunk = chunks.len() > 1;
        let mut uniform_bytes: Vec<u8> = Vec::new();
        let mut order: Vec<usize> = Vec::new();
        let mut dispatches: Vec<(u8, u64, u64, [u32; 3])> = Vec::new();

        for (chunk_idx, &(c_start, c_end, c_bytes)) in chunks.iter().enumerate() {
            let chunk_slice = &self.pending[c_start..c_end];
            order.clear();
            order.extend(c_start..c_end);
            // Group paths by (kernel_kind, workgroup grid) so a single curved path never demotes
            // linear polygons from `PathTiledLinear` to the slower general shader.
            let kernel_rank = |p: &PendingPathRaster| -> u8 {
                if p.only_lines {
                    0
                } else if p.only_lines_or_cubics {
                    1
                } else {
                    2
                }
            };
            order.sort_unstable_by_key(|&i| {
                let p = &self.pending[i];
                (
                    kernel_rank(p),
                    p.tile.width.div_ceil(64).max(1),
                    p.tile.height.div_ceil(16).max(1),
                    i,
                )
            });

            uniform_bytes.clear();
            dispatches.clear();
            let mut start = 0usize;
            while start < order.len() {
                let p0 = &self.pending[order[start]];
                let k0 = kernel_rank(p0);
                let gx = p0.tile.width.div_ceil(64).max(1);
                let gy = p0.tile.height.div_ceil(16).max(1);
                let mut end = start + 1;
                while end < order.len() && end - start < 65535 {
                    let pe = &self.pending[order[end]];
                    if kernel_rank(pe) != k0
                        || pe.tile.width.div_ceil(64).max(1) != gx
                        || pe.tile.height.div_ceil(16).max(1) != gy
                    {
                        break;
                    }
                    end += 1;
                }
                let aligned_off = uniform_bytes.len().div_ceil(align) * align;
                uniform_bytes.resize(aligned_off, 0);
                let count = (end - start) as u32;
                for &idx in &order[start..end] {
                    let p = &self.pending[idx];
                    let u = GpuPathUniforms {
                        x_start: p.pixel_x_start,
                        y_start: p.pixel_y_start,
                        scale_x: p.scale_x,
                        scale_y: p.scale_y,
                        path_index: p.record_index,
                        output_offset_words: p.output_offset / 4,
                        output_row_words: p.output_row_bytes / 4,
                        width: p.tile.width,
                        height: p.tile.height,
                        sample_grid: p.sample_grid,
                        path_index_b: 0,
                        path_op_kind: 0,
                    };
                    uniform_bytes.extend_from_slice(bytemuck::bytes_of(&u));
                }
                let len = u64::from(count) * (size_of::<GpuPathUniforms>() as u64);
                dispatches.push((k0, aligned_off as u64, len, [gx, gy, count]));
                start = end;
            }
            let (_, uni_b) = self.uniform_buf.write_all(device, queue, &uniform_bytes);
            counters.buffer_upload_bytes += uni_b;
            counters.buffer_write_count += 1;

            let rec_buf = self.record_buf.buffer().expect("record_buf");
            let seg_buf = self.segment_buf.buffer().expect("segment_buf");
            let uni_buf = self.uniform_buf.buffer().expect("uniform_buf");
            let cov_buf = self.coverage_buf.buffer().expect("coverage_buf");
            let clear_bytes = (u64::from(c_bytes).max(256)).div_ceil(4) * 4;
            encoder.clear_buffer(cov_buf, 0, Some(clear_bytes));
            let gpu = self.gpu.as_ref().expect("path atlas gpu initialized");

            let mut pipe_linear = None;
            let mut pipe_cubic = None;
            let mut pipe_single = None;
            for &(k, _, _, _) in &dispatches {
                match k {
                    0 if pipe_linear.is_none() => {
                        pipe_linear =
                            Some(pipelines.get_compute(PipelineKey::PathTiledLinear, counters));
                    }
                    1 if pipe_cubic.is_none() => {
                        pipe_cubic =
                            Some(pipelines.get_compute(PipelineKey::PathTiledCubic, counters));
                    }
                    2 if pipe_single.is_none() => {
                        pipe_single =
                            Some(pipelines.get_compute(PipelineKey::PathTiledSingle, counters));
                    }
                    _ => {}
                }
            }

            {
                let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some("ProGPU tiled path compute"),
                    timestamp_writes: None,
                });
                counters.compute_pass_count += 1;
                let mut active_k = u8::MAX;
                for &(k, offset, len, [gx, gy, gz]) in &dispatches {
                    if k != active_k {
                        let pipe = match k {
                            0 => pipe_linear.as_ref().expect("linear pipe"),
                            1 => pipe_cubic.as_ref().expect("cubic pipe"),
                            _ => pipe_single.as_ref().expect("single pipe"),
                        };
                        cpass.set_pipeline(pipe);
                        active_k = k;
                    }
                    let bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU path compute bg"),
                        layout: &pipelines.layouts.path_compute,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                                    buffer: uni_buf,
                                    offset,
                                    size: NonZeroU64::new(len),
                                }),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: rec_buf.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: seg_buf.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 3,
                                resource: cov_buf.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 4,
                                resource: gpu.dummy_combine_buf.as_entire_binding(),
                            },
                        ],
                    });
                    cpass.set_bind_group(0, &bg, &[]);
                    cpass.dispatch_workgroups(gx, gy, gz);
                    counters.dispatch_count += 1;
                }
            }

            // Single-draw NativePathScatter for >= 8 rasters; copy_buffer_to_texture otherwise.
            if chunk_slice.len() >= SCATTER_THRESHOLD {
                self.scatter_rasters.clear();
                let mut page_ranges: Vec<(usize, u32, u32)> = Vec::with_capacity(page_count);
                for page_idx in 0..page_count {
                    let s0 = self.scatter_rasters.len() as u32;
                    let page_u16 = page_idx as u16;
                    for p in chunk_slice {
                        if p.tile.page == page_u16 {
                            self.scatter_rasters.push(GpuScatterRaster {
                                atlas_x: p.tile.atlas_x,
                                atlas_y: p.tile.atlas_y,
                                width: p.tile.width,
                                height: p.tile.height,
                                offset: p.output_offset,
                                row_bytes: p.output_row_bytes,
                                atlas_size: self.size,
                                reserved: 0,
                            });
                        }
                    }
                    let s1 = self.scatter_rasters.len() as u32;
                    if s1 > s0 {
                        page_ranges.push((page_idx, s0, s1));
                    }
                }
                let (_, sc_b) = self.scatter_buf.write_all(
                    device,
                    queue,
                    bytemuck::cast_slice(&self.scatter_rasters),
                );
                counters.buffer_upload_bytes += sc_b;
                counters.buffer_write_count += 1;
                let sc_buf = self.scatter_buf.buffer().expect("scatter_buf");
                let spipe = pipelines.get_render(PipelineKey::PathScatter, counters);
                let bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU path scatter bg"),
                    layout: &pipelines.layouts.path_scatter,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: cov_buf.as_entire_binding(),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: sc_buf.as_entire_binding(),
                        },
                    ],
                });
                for (page_idx, s0, s1) in page_ranges {
                    let target_view = if let Some(archived) = self.archived_pages.get(page_idx) {
                        &archived.view
                    } else {
                        &gpu.view
                    };
                    let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                        label: Some("ProGPU path scatter pass"),
                        color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                            view: target_view,
                            depth_slice: None,
                            resolve_target: None,
                            ops: wgpu::Operations {
                                load: wgpu::LoadOp::Load,
                                store: wgpu::StoreOp::Store,
                            },
                        })],
                        ..Default::default()
                    });
                    rpass.set_pipeline(&spipe);
                    rpass.set_bind_group(0, &bg, &[]);
                    rpass.draw(0..6, s0..s1);
                    counters.render_pass_count += 1;
                    counters.draw_call_count += 1;
                }
            } else {
                for p in chunk_slice {
                    let target_tex =
                        if let Some(archived) = self.archived_pages.get(usize::from(p.tile.page)) {
                            &archived.texture
                        } else {
                            &gpu.texture
                        };
                    encoder.copy_buffer_to_texture(
                        wgpu::TexelCopyBufferInfo {
                            buffer: cov_buf,
                            layout: wgpu::TexelCopyBufferLayout {
                                offset: u64::from(p.output_offset),
                                bytes_per_row: Some(p.output_row_bytes),
                                rows_per_image: Some(p.tile.height),
                            },
                        },
                        wgpu::TexelCopyTextureInfo {
                            texture: target_tex,
                            mip_level: 0,
                            origin: wgpu::Origin3d {
                                x: p.tile.atlas_x,
                                y: p.tile.atlas_y,
                                z: 0,
                            },
                            aspect: wgpu::TextureAspect::All,
                        },
                        wgpu::Extent3d {
                            width: p.tile.width,
                            height: p.tile.height,
                            depth_or_array_layers: 1,
                        },
                    );
                }
            }

            if multi_chunk && chunk_idx + 1 < chunks.len() {
                let finished = std::mem::replace(
                    encoder,
                    device.create_command_encoder(&wgpu::CommandEncoderDescriptor {
                        label: Some("ProGPU native frame encoder (chunk)"),
                    }),
                );
                queue.submit([finished.finish()]);
                counters.submit_count += 1;
            }
        }
        self.pending.clear();
    }

    pub fn trim_staging(&mut self) {
        self.record_buf.trim();
        self.segment_buf.trim();
        self.uniform_buf.trim();
        self.coverage_buf.trim();
        self.scatter_buf.trim();
    }

    /// Releases the GPU path atlas texture, archived pages, cached tiles, and staging buffers.
    pub fn trim_memory(&mut self) {
        self.gpu = None;
        self.archived_pages.clear();
        self.archived_pages.shrink_to_fit();
        self.tiles.clear();
        self.tiles.shrink_to_fit();
        self.records.clear();
        self.records.shrink_to_fit();
        self.segments.clear();
        self.segments.shrink_to_fit();
        self.pending.clear();
        self.pending.shrink_to_fit();
        self.scatter_rasters.clear();
        self.scatter_rasters.shrink_to_fit();
        self.size = INITIAL_ATLAS_SIZE.min(MAX_PATH_ATLAS_SIZE);
        self.shelf_x = ATLAS_GUTTER;
        self.shelf_y = ATLAS_GUTTER;
        self.row_height = 0;
        self.active_page = 0;
        self.frame_live_tiles = 0;
        self.frame_live_area = 0;
        self.frame_new_area = 0;
        self.frame_hit_area = 0;
        self.staging_bytes = 0;
        self.trim_staging();
    }
}

/// Content-keyed inline image texture cache with 2-frame TTL and cached bind groups (PR #513).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
struct CachedImageKey {
    hash: u64,
    width: u32,
    height: u32,
    row_bytes: u32,
    format: wgpu::TextureFormat,
}

struct CachedImageEntry {
    _texture: wgpu::Texture,
    _view: wgpu::TextureView,
    linear_bg: wgpu::BindGroup,
    nearest_bg: wgpu::BindGroup,
    last_frame: u64,
}

pub(crate) struct ImageTextureCache {
    entries: HashMap<CachedImageKey, CachedImageEntry>,
    linear_sampler: wgpu::Sampler,
    nearest_sampler: wgpu::Sampler,
}

impl ImageTextureCache {
    pub fn new(device: &wgpu::Device) -> Self {
        let linear_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("ProGPU image linear sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            mipmap_filter: wgpu::MipmapFilterMode::Nearest,
            ..Default::default()
        });
        let nearest_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("ProGPU image nearest sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Nearest,
            min_filter: wgpu::FilterMode::Nearest,
            mipmap_filter: wgpu::MipmapFilterMode::Nearest,
            ..Default::default()
        });
        Self {
            entries: HashMap::new(),
            linear_sampler,
            nearest_sampler,
        }
    }

    #[inline]
    pub fn linear_sampler(&self) -> &wgpu::Sampler {
        &self.linear_sampler
    }

    #[inline]
    pub fn nearest_sampler(&self) -> &wgpu::Sampler {
        &self.nearest_sampler
    }

    #[allow(clippy::too_many_arguments)]
    pub fn get_or_upload(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        pipelines: &SharedPipelineCache,
        frame_index: u64,
        width: u32,
        height: u32,
        row_bytes: u32,
        format: wgpu::TextureFormat,
        pixels: &[u8],
        nearest: bool,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::BindGroup {
        let max_dim = device.limits().max_texture_dimension_2d.max(1);
        let width = width.clamp(1, max_dim);
        let height = height.clamp(1, max_dim);
        let bpp: u32 = match format {
            wgpu::TextureFormat::R8Unorm => 1,
            _ => 4,
        };
        let min_row = width.saturating_mul(bpp);
        let row_bytes = row_bytes.max(min_row);
        let key = CachedImageKey {
            hash: hash_image_bytes(pixels),
            width,
            height,
            row_bytes,
            format,
        };
        if let Some(entry) = self.entries.get_mut(&key) {
            entry.last_frame = frame_index;
            return if nearest {
                entry.nearest_bg.clone()
            } else {
                entry.linear_bg.clone()
            };
        }
        let needed_bytes = (height as usize)
            .saturating_sub(1)
            .saturating_mul(row_bytes as usize)
            .saturating_add(min_row as usize);
        let padded_storage;
        let upload_slice: &[u8] = if pixels.len() >= needed_bytes {
            pixels
        } else {
            let mut buf = vec![0u8; needed_bytes];
            let copy_len = pixels.len().min(needed_bytes);
            buf[..copy_len].copy_from_slice(&pixels[..copy_len]);
            padded_storage = buf;
            &padded_storage
        };
        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ProGPU cached inline image"),
            size: wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        queue.write_texture(
            wgpu::TexelCopyTextureInfo {
                texture: &texture,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            upload_slice,
            wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(row_bytes),
                rows_per_image: Some(height),
            },
            wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
        );
        counters.texture_upload_bytes += upload_slice.len() as u64;
        counters.texture_write_count += 1;
        let view = texture.create_view(&Default::default());
        let linear_bg = build_texture_bind_group(
            device,
            &pipelines.layouts.texture_binding,
            &self.linear_sampler,
            &view,
            "ProGPU cached image linear bg",
        );
        let nearest_bg = build_texture_bind_group(
            device,
            &pipelines.layouts.texture_binding,
            &self.nearest_sampler,
            &view,
            "ProGPU cached image nearest bg",
        );
        let out = if nearest {
            nearest_bg.clone()
        } else {
            linear_bg.clone()
        };
        self.entries.insert(
            key,
            CachedImageEntry {
                _texture: texture,
                _view: view,
                linear_bg,
                nearest_bg,
                last_frame: frame_index,
            },
        );
        out
    }

    pub fn evict_stale(&mut self, current_frame: u64) {
        self.entries
            .retain(|_, e| current_frame.saturating_sub(e.last_frame) <= 2);
    }

    pub fn clear(&mut self) {
        self.entries.clear();
    }
}

fn create_r8_atlas(
    device: &wgpu::Device,
    size: u32,
    label: &str,
) -> (wgpu::Texture, wgpu::TextureView) {
    let tex = device.create_texture(&wgpu::TextureDescriptor {
        label: Some(label),
        size: wgpu::Extent3d {
            width: size,
            height: size,
            depth_or_array_layers: 1,
        },
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format: wgpu::TextureFormat::R8Unorm,
        usage: wgpu::TextureUsages::TEXTURE_BINDING
            | wgpu::TextureUsages::COPY_DST
            | wgpu::TextureUsages::COPY_SRC
            | wgpu::TextureUsages::RENDER_ATTACHMENT,
        view_formats: &[],
        texture_binding_view_dimension: None,
    });
    let view = tex.create_view(&Default::default());
    (tex, view)
}

fn create_rgba8_atlas(
    device: &wgpu::Device,
    size: u32,
    label: &str,
) -> (wgpu::Texture, wgpu::TextureView) {
    let tex = device.create_texture(&wgpu::TextureDescriptor {
        label: Some(label),
        size: wgpu::Extent3d {
            width: size,
            height: size,
            depth_or_array_layers: 1,
        },
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format: wgpu::TextureFormat::Rgba8Unorm,
        usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
        view_formats: &[],
        texture_binding_view_dimension: None,
    });
    let view = tex.create_view(&Default::default());
    (tex, view)
}

pub(crate) fn build_texture_bind_group(
    device: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    sampler: &wgpu::Sampler,
    view: &wgpu::TextureView,
    label: &str,
) -> wgpu::BindGroup {
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some(label),
        layout,
        entries: &[
            wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::Sampler(sampler),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: wgpu::BindingResource::TextureView(view),
            },
        ],
    })
}

fn build_text_atlas_bind_group(
    device: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    sampler: &wgpu::Sampler,
    coverage_view: &wgpu::TextureView,
    color_view: &wgpu::TextureView,
) -> wgpu::BindGroup {
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("ProGPU text atlas bg"),
        layout,
        entries: &[
            wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::Sampler(sampler),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: wgpu::BindingResource::TextureView(coverage_view),
            },
            wgpu::BindGroupEntry {
                binding: 2,
                resource: wgpu::BindingResource::TextureView(color_view),
            },
        ],
    })
}

fn hash_segments(segments: &[wire::PathSegment]) -> u64 {
    let mut h = 0x9E37_79B9_7F4A_7C15u64;
    for s in segments {
        let w0 = u64::from(s.p0.x.to_bits()) | (u64::from(s.p0.y.to_bits()) << 32);
        let w1 = u64::from(s.p1.x.to_bits()) | (u64::from(s.p1.y.to_bits()) << 32);
        let w2 = u64::from(s.p2.x.to_bits()) | (u64::from(s.p2.y.to_bits()) << 32);
        let w3 = u64::from(s.p3.x.to_bits()) | (u64::from(s.p3.y.to_bits()) << 32);
        let w4 = u64::from(s.kind) | (u64::from(s.pad0) << 32);
        for w in [w0, w1, w2, w3, w4] {
            h = (h ^ w).wrapping_mul(0xBF58_476D_1CE4_E5B9u64);
            h ^= h >> 31;
        }
    }
    h ^ (segments.len() as u64)
}

fn hash_image_bytes(bytes: &[u8]) -> u64 {
    let mut h = 0xCBF2_9CE4_8422_2325u64;
    for chunk in bytes.chunks_exact(8) {
        let w = u64::from_le_bytes([
            chunk[0], chunk[1], chunk[2], chunk[3], chunk[4], chunk[5], chunk[6], chunk[7],
        ]);
        h = (h ^ w).wrapping_mul(0x100_0000_01B3u64);
    }
    for &b in bytes.chunks_exact(8).remainder() {
        h = (h ^ u64::from(b)).wrapping_mul(0x100_0000_01B3u64);
    }
    h ^ (bytes.len() as u64)
}

#[allow(dead_code)]
fn _keep_align_import() -> u64 {
    align_up_u64(4, 4)
}
