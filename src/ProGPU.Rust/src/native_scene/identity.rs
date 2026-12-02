//! Original native retained-page identities. Family dependencies retain actual
//! source owners; stream generation and serialization offsets are independent.
use super::*;
use wire::{WireRecord, constants::*};
mod commands;
mod content;
mod suffix;

/// Independent original native resource-family content identities for retained reuse.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeSceneContentHashes {
    /// Hash of the original brush and gradient inventory.
    pub brush: u64,
    /// Hash of the original text style inventory.
    pub text_style: u64,
    /// Hash of original analytic and other vector draw content.
    pub analytic: u64,
    /// Hash of original retained path draw content.
    pub path: u64,
    /// Hash of original glyph outline and placement draw content.
    pub glyph: u64,
    /// Hash of original image sources and sampling state.
    pub image: u64,
    /// Hash of original native 3D geometry, materials and placement.
    pub three_d: u64,
    /// Hash of the retained source hit-test input inventory.
    pub hit_test: u64,
}

/// Original uniform/full-target fast path leaves the family identity unchanged.
/// Nonuniform or subviewport presentation appends exact original float bits.
pub fn presentation_content_hash(
    hash: u64,
    frame_size: [u32; 2],
    frame_dpi: f32,
    p: &wire::Presentation,
) -> u64 {
    if p.viewport_x == 0
        && p.viewport_y == 0
        && p.viewport_width == frame_size[0]
        && p.viewport_height == frame_size[1]
        && p.dpi_scale_x == frame_dpi
        && p.dpi_scale_y == frame_dpi
    {
        return hash;
    }
    let identity = [
        p.viewport_x,
        p.viewport_y,
        p.viewport_width,
        p.viewport_height,
        p.dpi_scale_x.to_bits(),
        p.dpi_scale_y.to_bits(),
    ];
    finish(append_content_u32s(hash, &identity))
}

/// Exact alignment-safe independent byte lanes; only the final short tail is
/// scalar on the original supported ISAs. Other targets retain the standard
/// optimized slice comparison, matching the source's platform routine route.
pub fn scene_bytes_equal(left: &[u8], right: &[u8]) -> bool {
    if left.len() != right.len() {
        return false;
    }
    #[cfg(any(
        target_arch = "aarch64",
        target_arch = "x86_64",
        all(target_arch = "x86", target_feature = "sse2"),
        all(target_arch = "wasm32", target_feature = "simd128")
    ))]
    {
        let mut offset = 0;
        while left.len() - offset >= 16 {
            let a = wide::u8x16::new(
                left[offset..offset + 16]
                    .try_into()
                    .expect("complete SIMD lane"),
            );
            let b = wide::u8x16::new(
                right[offset..offset + 16]
                    .try_into()
                    .expect("complete SIMD lane"),
            );
            if !a.cmp_eq(b).all() {
                return false;
            }
            offset += 16;
        }
        left[offset..] == right[offset..]
    }
    #[cfg(not(any(
        target_arch = "aarch64",
        target_arch = "x86_64",
        all(target_arch = "x86", target_feature = "sse2"),
        all(target_arch = "wasm32", target_feature = "simd128")
    )))]
    {
        left == right
    }
}

impl NativeScene {
    /// Full-byte content identity, computed once for the admitted owner.
    pub fn raw_content_hash(&self) -> u64 {
        *self
            .raw_hash
            .get_or_init(|| content_hash64(self.envelope().bytes()))
    }
    /// A private nested-picture cache changes scope only on an actual owner or
    /// resource-generation collision. Missing prior capture has no collision.
    pub fn picture_capture_changes_resource_scope(&self, previous: Option<&Self>) -> bool {
        previous.is_some_and(|prior| {
            prior.envelope().header().scene_id != self.envelope().header().scene_id
                || self.admit_resource_generations_after(prior).is_err()
        })
    }
}

pub(crate) const CONTENT_HASH_SEED: u64 = 14695981039346656037;
/// A raw native content key preserves zero. Family and presentation wrappers
/// retain their independent nonzero normalization.
pub(crate) fn content_hash64(bytes: &[u8]) -> u64 {
    append_content_hash64(CONTENT_HASH_SEED, bytes)
}
/// Merged native content hash. Each call preserves its independent short tail;
/// callers must keep the original ordered inventory boundaries.
pub(crate) fn append_content_hash64(mut hash: u64, bytes: &[u8]) -> u64 {
    let mut words = bytes.chunks_exact(8);
    for word in &mut words {
        hash = mix_content_word(
            hash,
            u64::from_le_bytes(word.try_into().expect("complete hash word")),
        );
    }
    let tail = words.remainder();
    if !tail.is_empty() {
        let mut word = [0; 8];
        word[..tail.len()].copy_from_slice(tail);
        word[7] = tail.len() as u8;
        hash = mix_content_word(hash, u64::from_le_bytes(word));
    }
    hash
}
/// Hash one contiguous run of little-endian 32-bit words. Pairing adjacent
/// words here preserves the source's array append and its single final tail.
pub(crate) fn append_content_u32s(mut hash: u64, values: &[u32]) -> u64 {
    let mut pairs = values.chunks_exact(2);
    for pair in &mut pairs {
        hash = mix_content_word(hash, u64::from(pair[0]) | (u64::from(pair[1]) << 32));
    }
    if let Some(&tail) = pairs.remainder().first() {
        hash = mix_content_word(hash, u64::from(tail) | (4u64 << 56));
    }
    hash
}
fn mix_content_word(hash: u64, word: u64) -> u64 {
    let mixed = (hash ^ word).wrapping_mul(0x9E3779B97F4A7C15);
    mixed ^ (mixed >> 32)
}
fn finish(hash: u64) -> u64 {
    if hash == 0 { 1 } else { hash }
}
fn record<T: WireRecord>(hash: u64, value: T) -> u64 {
    // Only original scalar/prefix records of at most 64 bytes are hashed here.
    let mut bytes = [0_u8; 64];
    value
        .write_into(&mut bytes)
        .expect("fixed native hash record");
    append_content_hash64(hash, &bytes[..T::WIRE_SIZE])
}
fn read<T: WireRecord>(bytes: &[u8]) -> T {
    T::read(bytes).expect("admitted native prefix")
}
fn resource_identity(mut hash: u64, r: wire::Resource) -> u64 {
    hash = record(hash, r.kind);
    hash = record(hash, r.flags);
    hash = record(hash, r.resource_id);
    hash = record(hash, r.generation);
    hash = record(hash, r.payload_size);
    record(hash, r.auxiliary_size)
}
fn reference(hash: u64, scene: &NativeScene, index: u32) -> u64 {
    let resource = scene.envelope().resource(index);
    let marker = if index == NO_INDEX {
        0_u32
    } else if resource.is_some() {
        1
    } else {
        2
    };
    let hash = record(hash, marker);
    if marker == 1 {
        resource_identity(hash, resource.expect("selected original resource").record)
    } else {
        hash
    }
}
fn analytic_resource(kind: u32) -> bool {
    matches!(
        kind,
        SCENE_RESOURCE_ANALYTIC_BATCH
            | SCENE_RESOURCE_GEOMETRY_BATCH
            | SCENE_RESOURCE_POINT_BATCH
            | SCENE_RESOURCE_VERTEX_MESH
            | SCENE_RESOURCE_STROKE_BATCH
    )
}
fn analytic_command(kind: u32) -> bool {
    matches!(
        kind,
        SCENE_COMMAND_DRAW_ANALYTIC
            | SCENE_COMMAND_DRAW_GEOMETRY
            | SCENE_COMMAND_DRAW_POINT_BATCH
            | SCENE_COMMAND_DRAW_VERTEX_MESH
            | SCENE_COMMAND_DRAW_SOURCE_COVERAGE
            | SCENE_COMMAND_DRAW_STROKE_BATCH
    )
}
fn three_d_resource(kind: u32) -> bool {
    matches!(
        kind,
        SCENE_RESOURCE_LINE_3D_BATCH | SCENE_RESOURCE_MESH_3D_BATCH
    )
}
fn three_d_command(kind: u32) -> bool {
    matches!(
        kind,
        SCENE_COMMAND_DRAW_LINE_3D_BATCH | SCENE_COMMAND_DRAW_MESH_3D_BATCH
    )
}
