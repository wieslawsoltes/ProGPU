use super::*;
use crate::native_scene::identity::{
    CONTENT_HASH_SEED, append_content_hash64, append_content_u32s,
};

/// Upload/replacement decision against an actual retained texture, independently
/// of the content revision that controls the four source vertices.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeDirectImageUpload {
    /// Whether original selected inline pixels need an upload.
    pub upload: bool,
    /// Whether the existing allocation must be replaced for this request.
    pub replace: bool,
    /// Number of original pixel bytes selected for upload.
    pub upload_bytes: u64,
}
/// Immutable original direct image geometry, sampler and source identity.
#[derive(Clone, Debug)]
pub struct NativeDirectImagePacket<T> {
    source: Arc<NativeDirectImageSource<T>>,
    frame: NativeDirectFrame,
    sampler: NativeDirectImageSampler,
    vertices: Arc<[VectorVertex; 4]>,
    vertex_hash: u64,
    payload_hash: u64,
    draw_opacity: f32,
    engine_flags: u64,
    reused_vertices: bool,
}
impl<T> NativeDirectImagePacket<T> {
    /// Shared original six quad indices.
    pub const INDICES: [u32; 6] = [0, 1, 2, 0, 2, 3];
    /// Admit source and sampling state and compile the exact direct image quad.
    pub fn compile(
        source: Arc<NativeDirectImageSource<T>>,
        frame: NativeDirectFrame,
        draw_opacity: f32,
        engine_flags: u64,
        previous: Option<&Self>,
    ) -> Result<Self, Error> {
        let sampler = source.validate(frame)?;
        crate::native_scene::execution::validate_engine_flags(engine_flags)?;
        if !draw_opacity.is_finite() || !(0.0..=1.0).contains(&draw_opacity) {
            return Err(Error::InvalidInput);
        }
        let previous = previous.filter(|p| {
            p.engine_flags == engine_flags
                && p.source.content_revision == source.content_revision
                && p.source.sampling == source.sampling
                && (source.sampling != IMAGE_SAMPLING_CUBIC || p.sampler.cubic == sampler.cubic)
                && p.draw_opacity == draw_opacity
                && p.source.image_size == source.image_size
        });
        let (vertices, vertex_hash) = if let Some(previous) = previous {
            (previous.vertices.clone(), previous.vertex_hash)
        } else {
            let d = source.destination_rect;
            let s = source.source_rect;
            let x = [d.x, d.x + d.width];
            let y = [d.y, d.y + d.height];
            let u = [
                s.x / source.image_size[0] as f32,
                (s.x + s.width) / source.image_size[0] as f32,
            ];
            let v = [
                s.y / source.image_size[1] as f32,
                (s.y + s.height) / source.image_size[1] as f32,
            ];
            let cubic = source.sampling == IMAGE_SAMPLING_CUBIC;
            let coefficient = base_sampling(engine_flags, source.sampling);
            let t = source.transform;
            let vertices = [[0, 0], [1, 0], [1, 1], [0, 1]].map(|[ix, iy]| VectorVertex {
                position: [
                    x[ix] * t.m11 + y[iy] * t.m21 + t.m31,
                    x[ix] * t.m12 + y[iy] * t.m22 + t.m32,
                ],
                color: [
                    1.0,
                    0.0,
                    1.0,
                    if cubic {
                        -source.opacity * draw_opacity
                    } else {
                        source.opacity * draw_opacity
                    },
                ],
                texture_coordinate: [u[ix], v[iy]],
                brush_index: 0.0,
                shape_size: if cubic {
                    sampler.cubic
                } else {
                    [coefficient, 0.5]
                },
                corner_radius: 0.0,
                stroke_thickness: 0.0,
                shape_type: 0.0,
            });
            let hash = append_content_u32s(CONTENT_HASH_SEED, bytemuck::cast_slice(&vertices));
            (Arc::new(vertices), hash)
        };
        let mut hash = vertex_hash;
        hash = append_content_hash64(hash, &source.image_revision.to_le_bytes());
        hash = append_content_hash64(hash, &source.sampling.to_le_bytes());
        hash = append_content_hash64(hash, &sampler.max_anisotropy.to_le_bytes());
        if source.sampling == IMAGE_SAMPLING_CUBIC {
            hash = append_content_hash64(hash, &sampler.cubic[0].to_le_bytes());
            hash = append_content_hash64(hash, &sampler.cubic[1].to_le_bytes());
        }
        hash = append_content_hash64(hash, &source.mask.revision.to_le_bytes());
        Ok(Self {
            source,
            frame,
            sampler,
            vertices,
            vertex_hash,
            payload_hash: hash,
            draw_opacity,
            engine_flags,
            reused_vertices: previous.is_some(),
        })
    }
    /// Call only after the direct group cache misses. `previous` must describe
    /// the actual current submitted texture; absent storage cannot admit a warm
    /// source with missing pixels. Equality compares the selected source views.
    pub fn upload_plan(
        &self,
        previous: Option<&NativeDirectImageSource<T>>,
        same_view: impl Fn(&T, &T) -> bool,
    ) -> Result<NativeDirectImageUpload, Error> {
        let source = &self.source;
        let replace = previous.is_none_or(|p| {
            p.image_size != source.image_size
                || p.is_external() != source.is_external()
                || (source.is_external()
                    && match (&p.external_source, &source.external_source) {
                        (Some(a), Some(b)) => !same_view(a, b),
                        _ => true,
                    })
        });
        let upload = replace || previous.is_none_or(|p| p.image_revision != source.image_revision);
        let upload_bytes = if upload && !source.is_external() {
            let bytes = u64::from(source.row_bytes) * u64::from(source.image_size[1] - 1)
                + u64::from(source.image_size[0]) * 4;
            if source
                .pixels
                .as_ref()
                .is_none_or(|p| (p.len() as u64) < bytes)
            {
                return Err(Error::InvalidInput);
            }
            bytes
        } else {
            0
        };
        Ok(NativeDirectImageUpload {
            upload,
            replace,
            upload_bytes,
        })
    }
    /// Borrow the original frozen direct image source.
    pub fn source(&self) -> &Arc<NativeDirectImageSource<T>> {
        &self.source
    }
    /// Return the actual direct image frame.
    pub fn frame(&self) -> NativeDirectFrame {
        self.frame
    }
    /// Return the admitted original native sampler settings.
    pub fn sampler(&self) -> NativeDirectImageSampler {
        self.sampler
    }
    /// Borrow the exact original four image vertices.
    pub fn vertices(&self) -> &[VectorVertex; 4] {
        &self.vertices
    }
    /// Borrow the retained owner of the prepared image vertices.
    pub fn vertices_owner(&self) -> &Arc<[VectorVertex; 4]> {
        &self.vertices
    }
    /// Report whether the original packed vertex records were reused.
    pub fn reused_vertices(&self) -> bool {
        self.reused_vertices
    }
    /// Return the original direct image draw and source payload hash.
    pub fn payload_hash(&self) -> u64 {
        self.payload_hash
    }
    /// Return the selected original draw opacity.
    pub fn draw_opacity(&self) -> f32 {
        self.draw_opacity
    }
    /// Determine whether this admitted image draw emits original content.
    pub fn draws_content(&self, state: &NativeResolvedDirectState<T>, use_group: bool) -> bool {
        self.source.opacity != 0.0
            && self.draw_opacity != 0.0
            && (use_group || state.has_drawable_clip)
    }
}
fn base_sampling(flags: u64, sampling: u32) -> f32 {
    let explicit = flags & u64::from(ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING) != 0;
    if sampling == IMAGE_SAMPLING_FANT {
        return if explicit { -256.0 } else { -32.0 };
    }
    if !explicit {
        return 0.0;
    }
    match sampling {
        IMAGE_SAMPLING_NEAREST => -128.0,
        IMAGE_SAMPLING_LINEAR => -64.0,
        _ => 0.0,
    }
}
