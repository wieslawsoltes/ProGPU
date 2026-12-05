//! Submitted glyph coverage, by exact raster identity and original shelf order.
use super::NativeGlyphRaster;
use crate::{
    Error,
    native_scene::{identity::scene_bytes_equal, registered_glyphs::RegisteredRasterKey},
};
use std::{
    collections::HashMap,
    hash::{Hash, Hasher},
    sync::Arc,
};

/// A report of the source atlas decisions for the selected raster page. Kept
/// tiles count distinct coverages referenced by the frame, excluding aliases.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeGlyphAtlasMetrics {
    /// Distinct glyph coverage tiles reused from the submitted atlas.
    pub kept_tiles: u64,
    /// Bytes preserved by an actual atlas growth copy.
    pub growth_copy_bytes: u64,
    /// Whether placement restarted the retained atlas generation.
    pub restarted: bool,
    /// Whether the original scalar DPI forced a new glyph atlas generation.
    pub dpi_changed: bool,
}

#[derive(Clone, Copy, Debug)]
pub(super) struct Shelf {
    x: u32,
    y: u32,
    row: u32,
}
impl Default for Shelf {
    fn default() -> Self {
        Self { x: 2, y: 2, row: 0 }
    }
}
impl Shelf {
    pub(super) fn place(&mut self, width: u32, height: u32, size: &mut u32) -> Option<[u32; 2]> {
        while width + 4 > *size && *size < 4096 {
            *size *= 2;
        }
        if self.x + width + 2 > *size {
            self.x = 2;
            self.y += self.row + 2;
            self.row = 0;
        }
        while self.y + height + 2 > *size && *size < 4096 {
            *size *= 2;
        }
        if self.y + height + 2 > *size {
            return None;
        }
        let output = [self.x, self.y];
        self.x += width + 2;
        self.row = self.row.max(height);
        Some(output)
    }
}

#[derive(Clone, Copy, Debug)]
pub(crate) struct InlineRasterKey<'a> {
    pub bits: [u32; 6],
    pub segments: &'a [u8],
}
#[derive(Clone, Copy, Debug)]
pub(crate) struct HashedInlineRaster<'a> {
    pub key: InlineRasterKey<'a>,
    pub hash: u64,
}
impl PartialEq for HashedInlineRaster<'_> {
    fn eq(&self, other: &Self) -> bool {
        self.hash == other.hash
            && self.key.bits == other.key.bits
            && scene_bytes_equal(self.key.segments, other.key.segments)
    }
}
impl Eq for HashedInlineRaster<'_> {}
impl Hash for HashedInlineRaster<'_> {
    fn hash<H: Hasher>(&self, state: &mut H) {
        state.write_u64(self.hash);
    }
}
impl InlineRasterKey<'_> {
    pub fn content_hash(self) -> u64 {
        use crate::native_scene::identity::{
            CONTENT_HASH_SEED, append_content_hash64, append_content_u32s,
        };
        let hash = append_content_u32s(CONTENT_HASH_SEED, &self.bits);
        let hash = append_content_hash64(hash, &(self.segments.len() as u64).to_le_bytes());
        append_content_hash64(hash, self.segments)
    }
}

#[derive(Debug)]
struct NewInlineTile {
    hash: u64,
    bits: [u32; 6],
    segments: Arc<Vec<u8>>,
    raster: NativeGlyphRaster,
}
#[derive(Debug)]
struct InlineTile {
    tile: NewInlineTile,
    next: Option<usize>,
}
/// Per-engine history. Map capacity is reserved before encoding, and no new
/// tile becomes a lookup hit until the associated commands are submitted.
pub(crate) struct NativeGlyphAtlasHistory {
    owner: Arc<()>,
    revision: Option<Arc<()>>,
    dpi: Option<f32>,
    size: u32,
    shelf: Shelf,
    inline: Vec<InlineTile>,
    heads: HashMap<u64, usize>,
    registered: HashMap<RegisteredRasterKey, NativeGlyphRaster>,
}
impl Default for NativeGlyphAtlasHistory {
    fn default() -> Self {
        Self {
            owner: Arc::new(()),
            revision: None,
            dpi: None,
            size: 1024,
            shelf: Shelf::default(),
            inline: Vec::new(),
            heads: HashMap::new(),
            registered: HashMap::new(),
        }
    }
}
impl NativeGlyphAtlasHistory {
    pub fn size(&self) -> u32 {
        self.size
    }
    pub(super) fn is_empty(&self) -> bool {
        self.inline.is_empty() && self.registered.is_empty()
    }
    pub(super) fn inline_tile(
        &self,
        key: InlineRasterKey<'_>,
        hash: u64,
    ) -> Option<NativeGlyphRaster> {
        let mut cursor = self.heads.get(&hash).copied();
        while let Some(index) = cursor {
            let entry = &self.inline[index];
            if entry.tile.bits == key.bits && scene_bytes_equal(&entry.tile.segments, key.segments)
            {
                return Some(entry.tile.raster);
            }
            cursor = entry.next;
        }
        None
    }
    pub(super) fn registered_tile(&self, key: RegisteredRasterKey) -> Option<NativeGlyphRaster> {
        self.registered.get(&key).copied()
    }
    pub(super) fn candidate(&self, dpi: f32, restarted: bool) -> NativeGlyphAtlasUpdate {
        let dpi_changed = self.dpi.is_some_and(|previous| previous != dpi);
        let keeps_prior = self.revision.is_some() && !dpi_changed && !restarted;
        NativeGlyphAtlasUpdate {
            owner: self.owner.clone(),
            base: self.revision.clone(),
            next: Arc::new(()),
            dpi,
            original_size: self.size,
            size: self.size,
            shelf: if keeps_prior {
                self.shelf
            } else {
                Shelf::default()
            },
            keeps_prior,
            prior_has_tiles: !self.is_empty(),
            inline: Vec::new(),
            registered: Vec::new(),
            metrics: NativeGlyphAtlasMetrics {
                dpi_changed,
                restarted,
                ..Default::default()
            },
        }
    }
    /// True for a page already submitted against this engine. Other prepared
    /// pages can only submit while their captured starting generation matches.
    pub fn is_submitted(&self, update: &NativeGlyphAtlasUpdate) -> Result<bool, Error> {
        if !Arc::ptr_eq(&self.owner, &update.owner) {
            return Err(Error::ResourceDomain);
        }
        if self
            .revision
            .as_ref()
            .is_some_and(|revision| Arc::ptr_eq(revision, &update.next))
        {
            return Ok(true);
        }
        if match (&self.revision, &update.base) {
            (None, None) => true,
            (Some(current), Some(base)) => Arc::ptr_eq(current, base),
            _ => false,
        } {
            return Ok(false);
        }
        Err(Error::ResourceDomain)
    }
    pub fn reserve(&mut self, update: &NativeGlyphAtlasUpdate) -> Result<(), Error> {
        if !self.is_submitted(update)? {
            self.inline
                .try_reserve(update.inline.len())
                .map_err(|_| Error::Capacity)?;
            self.heads
                .try_reserve(update.inline.len())
                .map_err(|_| Error::Capacity)?;
            self.registered
                .try_reserve(update.registered.len())
                .map_err(|_| Error::Capacity)?;
        }
        Ok(())
    }
    pub fn submit(&mut self, update: &NativeGlyphAtlasUpdate) -> Result<(), Error> {
        if self.is_submitted(update)? {
            return Ok(());
        }
        if !update.keeps_prior {
            self.inline.clear();
            self.heads.clear();
            self.registered.clear();
        }
        for tile in &update.inline {
            let next = self.heads.insert(tile.hash, self.inline.len());
            self.inline.push(InlineTile {
                tile: NewInlineTile {
                    hash: tile.hash,
                    bits: tile.bits,
                    segments: tile.segments.clone(),
                    raster: tile.raster,
                },
                next,
            });
        }
        self.registered.extend(update.registered.iter().copied());
        self.shelf = update.shelf;
        self.size = update.size;
        self.dpi = Some(update.dpi);
        self.revision = Some(update.next.clone());
        Ok(())
    }
}

/// One privately placed frame. Existing texture positions stay valid only
/// when this update carries the preceding submitted tile contents forward.
#[derive(Debug)]
pub(crate) struct NativeGlyphAtlasUpdate {
    owner: Arc<()>,
    base: Option<Arc<()>>,
    next: Arc<()>,
    dpi: f32,
    original_size: u32,
    pub(super) size: u32,
    pub(super) shelf: Shelf,
    pub(crate) keeps_prior: bool,
    prior_has_tiles: bool,
    inline: Vec<NewInlineTile>,
    registered: Vec<(RegisteredRasterKey, NativeGlyphRaster)>,
    pub(super) metrics: NativeGlyphAtlasMetrics,
}
impl NativeGlyphAtlasUpdate {
    pub fn copy_extent(&self) -> Option<u32> {
        (self.keeps_prior && self.prior_has_tiles && self.size > self.original_size)
            .then_some(self.original_size)
    }
    pub(super) fn add_inline(
        &mut self,
        key: InlineRasterKey<'_>,
        hash: u64,
        mut raster: NativeGlyphRaster,
    ) -> Result<(), Error> {
        let mut bytes = Vec::new();
        bytes
            .try_reserve_exact(key.segments.len())
            .map_err(|_| Error::Capacity)?;
        bytes.extend_from_slice(key.segments);
        raster.output_offset = 0;
        self.inline.try_reserve(1).map_err(|_| Error::Capacity)?;
        self.inline.push(NewInlineTile {
            hash,
            bits: key.bits,
            segments: Arc::new(bytes),
            raster,
        });
        Ok(())
    }
    pub(super) fn add_registered(
        &mut self,
        key: RegisteredRasterKey,
        mut raster: NativeGlyphRaster,
    ) -> Result<(), Error> {
        raster.output_offset = 0;
        self.registered
            .try_reserve(1)
            .map_err(|_| Error::Capacity)?;
        self.registered.push((key, raster));
        Ok(())
    }
}
