//! Device-owned managed PathAtlas residency and atomic layout publication.

use super::raster::{AtlasCopy, AtlasMigration};
use super::{AtlasTile, CoverageAtlas, Path, PathRasterizer, RasterRequest, SignedWindingPolicy};
use crate::Error;
use crate::scene::{AtlasLayout, ScenePathRaster};
use std::collections::{HashMap, HashSet};
use std::hash::{DefaultHasher, Hash, Hasher};
use std::sync::atomic::{AtomicU64, Ordering};

mod packing;
use packing::Allocator;

pub(crate) const DEFAULT_MAXIMUM: u32 = 4096;
const SHRINK_DELAY: u64 = 240;

/// Managed coverage residency for the renderer's current GPU device.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct PathAtlasResidency {
    /// Atlas dimensions, or zero before the first path batch.
    pub size: [u32; 2],
    /// Number of completed reusable raster allocations.
    pub resident_paths: usize,
    /// Texture/layout generation in the currently owned renderer.
    pub generation: u64,
}

#[derive(Clone)]
struct Key {
    path: Path,
    content_hash: u64,
    origin: [u32; 2],
    scale: [u32; 2],
    phase: [u32; 2],
    size: [u32; 2],
    sampling: u32,
    staged_signed: bool,
}

impl Key {
    fn new(input: &ScenePathRaster, policy: SignedWindingPolicy) -> Self {
        let path = &input.path;
        let content_hash = *path.raster_content_hash.get_or_init(|| content_hash(path));
        Self {
            path: path.clone(),
            content_hash,
            origin: input.request.origin.map(f32::to_bits),
            scale: input.request.scale.map(f32::to_bits),
            phase: input.phase.map(f32::to_bits),
            size: input.request.size,
            sampling: input.request.sample_grid,
            staged_signed: policy == SignedWindingPolicy::Staged
                && path
                    .program
                    .as_ref()
                    .is_some_and(|program| program.operation & super::program::SIGNED != 0),
        }
    }

    fn request(&self) -> RasterRequest {
        RasterRequest {
            origin: self.origin.map(f32::from_bits),
            scale: self.scale.map(f32::from_bits),
            size: self.size,
            sample_grid: self.sampling,
        }
    }
}

impl Hash for Key {
    fn hash<H: Hasher>(&self, state: &mut H) {
        self.content_hash.hash(state);
        self.origin.hash(state);
        self.scale.hash(state);
        self.phase.hash(state);
        self.size.hash(state);
        self.sampling.hash(state);
        self.staged_signed.hash(state);
    }
}

impl PartialEq for Key {
    fn eq(&self, other: &Self) -> bool {
        self.content_hash == other.content_hash
            && self.origin == other.origin
            && self.scale == other.scale
            && self.phase == other.phase
            && self.size == other.size
            && self.sampling == other.sampling
            && self.staged_signed == other.staged_signed
            && same_source(&self.path, &other.path)
    }
}

impl Eq for Key {}

fn content_hash(path: &Path) -> u64 {
    let mut hash = DefaultHasher::new();
    path.bounds.map(f32::to_bits).hash(&mut hash);
    (path.fill_rule as u32).hash(&mut hash);
    bytemuck::cast_slice::<_, u8>(&path.segments).hash(&mut hash);
    if let Some(program) = &path.program {
        program.operation.hash(&mut hash);
        program.index_b.hash(&mut hash);
        program.split.hash(&mut hash);
        bytemuck::cast_slice::<_, u8>(&program.records).hash(&mut hash);
        bytemuck::cast_slice::<_, u8>(&program.tokens).hash(&mut hash);
    }
    hash.finish()
}

fn same_source(left: &Path, right: &Path) -> bool {
    if left.bounds.map(f32::to_bits) != right.bounds.map(f32::to_bits)
        || left.fill_rule != right.fill_rule
    {
        return false;
    }
    if left.raster_identity() == right.raster_identity() {
        return true;
    }
    if bytemuck::cast_slice::<_, u8>(&left.segments)
        != bytemuck::cast_slice::<_, u8>(&right.segments)
    {
        return false;
    }
    match (left.program.as_ref(), right.program.as_ref()) {
        (None, None) => true,
        (Some(left), Some(right)) => {
            left.operation == right.operation
                && left.index_b == right.index_b
                && left.split == right.split
                && bytemuck::cast_slice::<_, u8>(&left.records)
                    == bytemuck::cast_slice::<_, u8>(&right.records)
                && bytemuck::cast_slice::<_, u8>(&left.tokens)
                    == bytemuck::cast_slice::<_, u8>(&right.tokens)
        }
        _ => false,
    }
}

#[derive(Clone, Copy)]
struct Tile {
    origin: [u32; 2],
    last_used: u64,
}

pub(crate) struct Plan {
    allocator: Option<Allocator>,
    new_tiles: Vec<(Key, Tile)>,
    touches: Vec<Key>,
    frame: u64,
    replace: bool,
    shrink_probed: bool,
}

/// One managed coverage owner. Every cached source and texture belongs to the
/// actual creating device. Growing or moving tiles leaves earlier bindings live.
pub(crate) struct ManagedPathAtlas {
    device: wgpu::Device,
    maximum: u32,
    allocator: Allocator,
    paths: HashMap<Key, Tile>,
    texture: Option<wgpu::Texture>,
    generation: u64,
    submissions: AtomicU64,
    last_resize_or_probe: u64,
    stable_shrink_failure: Option<(u64, usize)>,
}

impl ManagedPathAtlas {
    pub fn new(device: &wgpu::Device) -> Self {
        let maximum = DEFAULT_MAXIMUM.min(device.limits().max_texture_dimension_2d);
        Self {
            device: device.clone(),
            maximum,
            allocator: Allocator::new(maximum),
            paths: HashMap::new(),
            texture: None,
            generation: 0,
            submissions: AtomicU64::default(),
            last_resize_or_probe: 0,
            stable_shrink_failure: None,
        }
    }

    pub fn maximum(&self) -> u32 {
        self.maximum
    }

    pub fn residency(&self) -> PathAtlasResidency {
        PathAtlasResidency {
            size: self
                .texture
                .as_ref()
                .map_or([0; 2], |_| self.allocator.size()),
            resident_paths: self.paths.len(),
            generation: self.generation,
        }
    }

    pub fn record_submission(&self) {
        self.submissions.fetch_add(1, Ordering::Relaxed);
    }

    pub fn configure(&mut self, maximum: u32) -> Result<(), Error> {
        if maximum <= 4 || maximum > self.device.limits().max_texture_dimension_2d {
            return Err(Error::InvalidInput);
        }
        if maximum != self.maximum {
            self.generation = self.generation.checked_add(1).ok_or(Error::Capacity)?;
            self.maximum = maximum;
            self.allocator = Allocator::new(maximum);
            self.paths = HashMap::new();
            self.texture = None;
            self.last_resize_or_probe = self.submissions.load(Ordering::Relaxed);
            self.stable_shrink_failure = None;
        }
        Ok(())
    }

    #[expect(
        clippy::mutable_key_type,
        reason = "Atlas equality uses immutable path bytes and raster parameters independently of the memoized hash"
    )]
    pub fn plan(
        &self,
        rasters: &[ScenePathRaster],
        policy: SignedWindingPolicy,
        frame: u64,
    ) -> Result<(AtlasLayout, Plan), Error> {
        let keys: Vec<_> = rasters
            .iter()
            .map(|raster| Key::new(raster, policy))
            .collect();
        if keys.iter().any(|key| {
            key.size
                .into_iter()
                .any(|side| side == 0 || side > self.maximum.saturating_sub(4))
        }) {
            return Err(Error::Capacity);
        }
        let mut plan = Plan {
            allocator: None,
            new_tiles: Vec::new(),
            touches: Vec::new(),
            frame,
            replace: false,
            shrink_probed: false,
        };
        let mut placements = HashMap::new();
        let mut origins = Vec::with_capacity(keys.len());
        for key in &keys {
            if let Some(&origin) = placements.get(key) {
                origins.push(origin);
                continue;
            }
            let origin = if let Some(tile) = self.paths.get(key) {
                plan.touches.push(key.clone());
                tile.origin
            } else {
                let allocator = plan.allocator.get_or_insert_with(|| self.allocator.clone());
                let Some(origin) = allocator.allocate(key.size) else {
                    // This is the only capacity retry. The compiler has collected
                    // the complete live set and has yet to emit any atlas vertices.
                    return self.recover(&keys, frame);
                };
                plan.new_tiles.push((
                    key.clone(),
                    Tile {
                        origin,
                        last_used: frame,
                    },
                ));
                origin
            };
            placements.insert(key, origin);
            origins.push(origin);
        }
        let size = plan.allocator.as_ref().unwrap_or(&self.allocator).size();
        if size == self.allocator.size()
            && self.allocator.can_shrink()
            && self
                .submissions
                .load(Ordering::Relaxed)
                .saturating_sub(self.last_resize_or_probe)
                >= SHRINK_DELAY
            && (self.stable_shrink_failure != Some((self.generation, self.paths.len()))
                || !plan.new_tiles.is_empty()
                || plan.touches.len() < self.paths.len())
        {
            let mut active = keys.clone();
            let current: HashSet<_> = keys.iter().collect();
            let mut earlier_targets: Vec<_> = self
                .paths
                .iter()
                .filter(|(key, tile)| tile.last_used == frame && !current.contains(*key))
                .map(|(key, _)| key.clone())
                .collect();
            earlier_targets.sort_unstable_by_key(key_order);
            active.extend(earlier_targets);
            if let Some((allocator, new_tiles)) = self.repack(active, frame, true) {
                return Ok(Self::replacement_plan(
                    allocator, new_tiles, &keys, frame, true,
                ));
            }
            plan.shrink_probed = true;
        }
        Ok((
            AtlasLayout {
                size: size[0].max(size[1]),
                origins,
            },
            plan,
        ))
    }

    #[expect(
        clippy::mutable_key_type,
        reason = "Atlas equality uses immutable path bytes and raster parameters independently of the memoized hash"
    )]
    fn recover(&self, keys: &[Key], frame: u64) -> Result<(AtlasLayout, Plan), Error> {
        let current: HashSet<_> = keys.iter().collect();
        let recent = self
            .paths
            .values()
            .map(|tile| tile.last_used)
            .filter(|&used| used < frame)
            .max();
        let mut required = keys.to_vec();
        let mut older = Vec::new();
        for (key, tile) in &self.paths {
            if current.contains(key) {
                continue;
            }
            if tile.last_used == frame {
                required.push(key.clone());
            } else if Some(tile.last_used) == recent {
                older.push(key.clone());
            }
        }
        // Recovery rectangle ordering is independent of HashMap enumeration.
        required[keys.len()..].sort_unstable_by_key(key_order);
        older.sort_unstable_by_key(key_order);
        let mut candidate = None;
        if !older.is_empty() {
            let mut complete = required.clone();
            complete.extend(older);
            candidate = self.repack(complete, frame, false);
        }
        let (allocator, new_tiles) = candidate
            .or_else(|| self.repack(required, frame, false))
            .ok_or(Error::Capacity)?;
        Ok(Self::replacement_plan(
            allocator, new_tiles, keys, frame, false,
        ))
    }

    #[expect(
        clippy::mutable_key_type,
        reason = "Atlas equality uses immutable path bytes and raster parameters independently of the memoized hash"
    )]
    fn replacement_plan(
        allocator: Allocator,
        new_tiles: Vec<(Key, Tile)>,
        keys: &[Key],
        frame: u64,
        shrink_probed: bool,
    ) -> (AtlasLayout, Plan) {
        let entries: HashMap<_, _> = new_tiles
            .iter()
            .map(|(key, tile)| (key, tile.origin))
            .collect();
        let origins = keys.iter().map(|key| entries[key]).collect();
        let [width, height] = allocator.size();
        (
            AtlasLayout {
                size: width.max(height),
                origins,
            },
            Plan {
                allocator: Some(allocator),
                new_tiles,
                touches: keys.to_vec(),
                frame,
                replace: true,
                shrink_probed,
            },
        )
    }

    #[expect(
        clippy::mutable_key_type,
        reason = "Atlas equality uses immutable path bytes and raster parameters independently of the memoized hash"
    )]
    fn repack(
        &self,
        mut keys: Vec<Key>,
        frame: u64,
        shrink: bool,
    ) -> Option<(Allocator, Vec<(Key, Tile)>)> {
        let mut seen = HashSet::new();
        keys.retain(|key| seen.insert(key.clone()));
        let sizes: Vec<_> = keys.iter().map(|key| key.size).collect();
        let (allocator, origins) = if shrink {
            self.allocator.shrink(&sizes)?
        } else {
            self.allocator.recover(&sizes)?
        };
        let entries = keys
            .into_iter()
            .zip(origins)
            .map(|(key, origin)| {
                let last_used = self.paths.get(&key).map_or(frame, |tile| tile.last_used);
                (key, Tile { origin, last_used })
            })
            .collect();
        Some((allocator, entries))
    }

    #[expect(
        clippy::mutable_key_type,
        reason = "Atlas equality uses immutable path bytes and raster parameters independently of the memoized hash"
    )]
    pub async fn realize(
        &mut self,
        rasterizer: &mut PathRasterizer,
        rasters: &[ScenePathRaster],
        layout: &AtlasLayout,
        plan: Plan,
    ) -> Result<CoverageAtlas, Error> {
        if rasterizer.device != self.device {
            return Err(Error::ResourceDomain);
        }
        let size = plan.allocator.as_ref().unwrap_or(&self.allocator).size();
        let replace_texture =
            plan.replace || self.texture.is_none() || size != self.allocator.size();
        let generation = self
            .generation
            .checked_add(u64::from(replace_texture))
            .ok_or(Error::Capacity)?;
        let tiles = rasters
            .iter()
            .zip(&layout.origins)
            .map(|(raster, &origin)| AtlasTile {
                origin,
                request: raster.request,
            })
            .collect();
        let mut work = Vec::new();
        let mut origins = Vec::new();
        let mut copies = Vec::new();
        for (key, tile) in &plan.new_tiles {
            if plan.replace
                && let Some(previous) = self.paths.get(key)
            {
                copies.push(AtlasCopy {
                    from: previous.origin,
                    to: tile.origin,
                    size: key.size,
                });
            } else {
                work.push((&key.path, key.request()));
                origins.push(tile.origin);
            }
        }
        let rasterized_tiles = u32::try_from(work.len()).map_err(|_| Error::Capacity)?;
        let mut replacement = HashMap::new();
        if !plan.new_tiles.is_empty() {
            let paths = if plan.replace {
                &mut replacement
            } else {
                &mut self.paths
            };
            paths
                .try_reserve(plan.new_tiles.len())
                .map_err(|_| Error::Capacity)?;
        }
        if !work.is_empty() {
            rasterizer.prepare_managed_programs(&work).await?;
        }
        let (texture, staging_bytes) = if replace_texture || !work.is_empty() {
            let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
            let result = (|| {
                let texture = if replace_texture {
                    rasterizer.create_atlas_texture(size)?
                } else {
                    self.texture.as_ref().ok_or(Error::ResourceDomain)?.clone()
                };
                let migration = if !copies.is_empty() {
                    Some(AtlasMigration::Repack(
                        self.texture.as_ref().ok_or(Error::ResourceDomain)?,
                        &copies,
                    ))
                } else if replace_texture && !plan.replace {
                    self.texture.as_ref().map(AtlasMigration::Grow)
                } else {
                    None
                };
                let staging_bytes = if !work.is_empty() || migration.is_some() {
                    rasterizer.rasterize_managed_atlas(&work, &origins, &texture, migration)?
                } else {
                    0
                };
                Ok::<_, Error>((texture, staging_bytes))
            })();
            let validation = scope.pop().await;
            let prepared = result?;
            if let Some(error) = validation {
                return Err(error.into());
            }
            prepared
        } else {
            (
                self.texture.as_ref().ok_or(Error::ResourceDomain)?.clone(),
                0,
            )
        };
        let stable_shrink = plan.shrink_probed
            && (plan.replace
                || (plan.new_tiles.is_empty() && plan.touches.len() == self.paths.len()));
        drop(work);
        if plan.replace {
            self.paths = replacement;
        }
        self.paths.extend(plan.new_tiles);
        for key in plan.touches {
            if let Some(tile) = self.paths.get_mut(&key) {
                tile.last_used = plan.frame;
            }
        }
        if let Some(allocator) = plan.allocator {
            self.allocator = allocator;
        }
        if replace_texture {
            self.texture = Some(texture.clone());
            self.generation = generation;
        }
        if replace_texture || plan.shrink_probed {
            self.last_resize_or_probe = self.submissions.load(Ordering::Relaxed);
            self.stable_shrink_failure = stable_shrink.then_some((generation, self.paths.len()));
        }
        Ok(CoverageAtlas {
            device: self.device.clone(),
            texture,
            tiles,
            rasterized_tiles,
            staging_bytes,
        })
    }
}

fn key_order(key: &Key) -> (u64, [u32; 2], [u32; 2], [u32; 2], u32, bool) {
    (
        key.content_hash,
        key.scale,
        key.phase,
        key.origin,
        key.sampling,
        key.staged_signed,
    )
}
