//! Original engine-owned registered glyph outlines and frame-local key remaps.
use super::{
    semantic::{glyph_scan, values},
    wire,
};
use crate::Error;
use std::{
    collections::{HashMap, HashSet, hash_map::Entry},
    ops::Range,
    sync::{
        Arc, Mutex, MutexGuard,
        atomic::{AtomicBool, AtomicU64, Ordering},
    },
};

/// Original native outline registry admission and lifetime errors.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
pub enum NativeGlyphRegistrationError {
    /// The renderer owner thread is required for this operation.
    #[error("glyph outline registration must run on the engine's owner thread")]
    WrongThread,
    /// The original outline bounds, record or segment inventory is invalid.
    #[error("invalid registered glyph outline inventory, bounds, or segment")]
    InvalidOutline,
    /// The original face key has been permanently retired.
    #[error("the glyph face was released")]
    ReleasedFace,
    /// The same glyph key already owns different outline bytes.
    #[error("the glyph key is already registered with different outline bytes")]
    OtherContent,
    /// The requested inventory exceeds registry capacity.
    #[error("glyph outline registry capacity exceeded")]
    Capacity,
    /// The actual registry state is unavailable.
    #[error("glyph outline registry state is unavailable")]
    State,
}
impl NativeGlyphRegistrationError {
    /// Return the original native glyph registration status.
    pub fn status(self) -> u32 {
        use wire::constants::*;
        match self {
            Self::WrongThread => STATUS_WRONG_THREAD,
            Self::Capacity => STATUS_OUT_OF_MEMORY,
            Self::State => STATUS_INTERNAL_ERROR,
            _ => STATUS_INVALID_ARGUMENT,
        }
    }
}
type RegistryResult<T> = Result<T, NativeGlyphRegistrationError>;
use NativeGlyphRegistrationError as RegistrationError;

#[derive(Debug)]
pub(crate) struct RegisteredOutline {
    pub serial: u64,
    pub(crate) bounds: [f32; 4],
    pub segments: Vec<wire::PathSegment>,
    released: AtomicBool,
}
impl RegisteredOutline {
    fn same_content(&self, bounds: [f32; 4], segments: &[wire::PathSegment]) -> bool {
        self.bounds.map(f32::to_bits) == bounds.map(f32::to_bits)
            && self.segments.len() == segments.len()
            && self.segments.iter().zip(segments).all(|(a, b)| {
                let mut first = [0; wire::PathSegment::WIRE_SIZE];
                let mut second = [0; wire::PathSegment::WIRE_SIZE];
                a.write_into(&mut first).expect("fixed segment record");
                b.write_into(&mut second).expect("fixed segment record");
                first == second
            })
    }
}

type Face = HashMap<u64, Arc<RegisteredOutline>>;
#[derive(Debug, Default)]
struct RegistryState {
    faces: HashMap<u64, Face>,
    released_faces: HashSet<u64>,
    last_serial: u64,
}

/// Device-independent ownership of original outline bytes. Registration is
/// atomic, face retirement is permanent, and each accepted outline receives one
/// serial for the registry's lifetime. Renderer entry points enforce the native
/// owner-thread rule around this CPU storage.
#[derive(Debug, Default)]
pub struct NativeGlyphOutlineRegistry {
    state: Arc<Mutex<RegistryState>>,
    epoch: Arc<AtomicU64>,
}
impl NativeGlyphOutlineRegistry {
    /// Start an empty owned registry of original source outlines.
    pub fn new() -> Self {
        Self::default()
    }
    pub(crate) fn share(&self) -> Self {
        Self {
            state: self.state.clone(),
            epoch: self.epoch.clone(),
        }
    }
    pub(crate) fn lookup(&self, key: wire::GlyphOutlineKey) -> Option<Arc<RegisteredOutline>> {
        let state = self.state.lock().ok()?;
        let composite = (u64::from(key.variant) << 32) | u64::from(key.glyph);
        state
            .faces
            .get(&key.face)
            .and_then(|entries| entries.get(&composite))
            .cloned()
    }
    /// Atomically register the selected complete original outline and path inventory.
    pub fn register(
        &mut self,
        outlines: &[wire::RegisteredGlyphOutline],
        segments: &[wire::PathSegment],
    ) -> RegistryResult<()> {
        if outlines.len() > 1 << 20 || segments.len() > 1 << 24 {
            return Err(RegistrationError::InvalidOutline);
        }
        let mut state = self.state.lock().map_err(|_| RegistrationError::State)?;
        let mut pending = HashMap::<u64, Face>::new();
        let mut serial = state.last_serial;
        for descriptor in outlines {
            let start = usize::try_from(descriptor.segment_offset).ok();
            let count = usize::try_from(descriptor.segment_count).ok();
            let selected = start
                .zip(count)
                .and_then(|(start, count)| segments.get(start..start.checked_add(count)?))
                .ok_or(RegistrationError::InvalidOutline)?;
            let bounds = [
                descriptor.min_x,
                descriptor.min_y,
                descriptor.max_x,
                descriptor.max_y,
            ];
            if selected.is_empty()
                || !bounds.into_iter().all(f32::is_finite)
                || bounds[2] <= bounds[0]
                || bounds[3] <= bounds[1]
                || !selected
                    .iter()
                    .all(|segment| segment.pad0 == 0 && glyph_scan::segment(segment))
            {
                return Err(RegistrationError::InvalidOutline);
            }
            let face = descriptor.key.face;
            let glyph = glyph_word(descriptor.key);
            if state.released_faces.contains(&face) {
                return Err(RegistrationError::ReleasedFace);
            }
            let existing = state
                .faces
                .get(&face)
                .and_then(|entries| entries.get(&glyph))
                .or_else(|| pending.get(&face).and_then(|entries| entries.get(&glyph)));
            if let Some(existing) = existing {
                if !existing.same_content(bounds, selected) {
                    return Err(RegistrationError::OtherContent);
                }
                continue;
            }
            serial = serial.checked_add(1).ok_or(RegistrationError::Capacity)?;
            let mut owned = Vec::new();
            owned
                .try_reserve_exact(selected.len())
                .map_err(|_| RegistrationError::Capacity)?;
            owned.extend_from_slice(selected);
            pending
                .try_reserve(1)
                .map_err(|_| RegistrationError::Capacity)?;
            let staged = pending.entry(face).or_default();
            staged
                .try_reserve(1)
                .map_err(|_| RegistrationError::Capacity)?;
            staged.insert(
                glyph,
                Arc::new(RegisteredOutline {
                    serial,
                    bounds,
                    segments: owned,
                    released: AtomicBool::new(false),
                }),
            );
        }

        let new_faces = pending
            .keys()
            .filter(|face| !state.faces.contains_key(*face))
            .count();
        state
            .faces
            .try_reserve(new_faces)
            .map_err(|_| RegistrationError::Capacity)?;
        for (face, staged) in &pending {
            if let Some(entries) = state.faces.get_mut(face) {
                entries
                    .try_reserve(staged.len())
                    .map_err(|_| RegistrationError::Capacity)?;
            }
        }
        // All fallible allocation and content checks precede publication.
        for (face, staged) in pending {
            match state.faces.entry(face) {
                Entry::Occupied(mut bucket) => bucket.get_mut().extend(staged),
                Entry::Vacant(slot) => {
                    slot.insert(staged);
                }
            }
        }
        state.last_serial = serial;
        Ok(())
    }
    /// Retire the given original face key and preserve leases already selected by replay.
    pub fn release_face(&mut self, face: u64) -> RegistryResult<()> {
        let mut state = self.state.lock().map_err(|_| RegistrationError::State)?;
        if state.released_faces.contains(&face) {
            return Ok(());
        }
        let changed = state.faces.contains_key(&face);
        let next_epoch = if changed {
            self.epoch
                .load(Ordering::Relaxed)
                .checked_add(1)
                .ok_or(RegistrationError::Capacity)?
        } else {
            0
        };
        state
            .released_faces
            .try_reserve(1)
            .map_err(|_| RegistrationError::Capacity)?;
        state.released_faces.insert(face);
        if let Some(removed) = state.faces.remove(&face) {
            for entry in removed.values() {
                entry.released.store(true, Ordering::Release);
            }
            self.epoch.store(next_epoch, Ordering::Release);
        }
        Ok(())
    }
}
fn glyph_word(key: wire::GlyphOutlineKey) -> u64 {
    (u64::from(key.variant) << 32) | u64::from(key.glyph)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) struct RegisteredRasterKey {
    pub serial: u64,
    pub scale_bits: u32,
    pub phase_bits: u32,
}

#[derive(Debug)]
pub(crate) struct ResolvedOutline {
    pub outline: wire::GlyphOutline,
    pub owner: Arc<RegisteredOutline>,
}

/// The first-visit order and complete remap of keys in the frame. Resolved
/// entries keep their bytes alive even after the engine retires a face.
#[derive(Debug)]
pub(crate) struct ResolvedGlyphKeys {
    epoch: Arc<AtomicU64>,
    release_epoch: u64,
    pub outlines: Vec<ResolvedOutline>,
    pub coverage_bytes: u64,
    resources: HashMap<u32, Range<usize>>,
    remap: Vec<u32>,
}
impl ResolvedGlyphKeys {
    pub fn remap(&self, resource: u32) -> Option<&[u32]> {
        self.remap.get(self.resources.get(&resource)?.clone())
    }
    pub fn admit(&self, registry: &NativeGlyphOutlineRegistry) -> Result<(), Error> {
        if !Arc::ptr_eq(&self.epoch, &registry.epoch) {
            return Err(Error::ResourceDomain);
        }
        if self.epoch.load(Ordering::Acquire) != self.release_epoch
            && self
                .outlines
                .iter()
                .any(|entry| entry.owner.released.load(Ordering::Acquire))
        {
            return Err(Error::InvalidInput);
        }
        Ok(())
    }
}

/// Holds one registry snapshot through synchronous whole-frame preflight. There
/// are no provider callbacks or GPU waits while the registry is locked.
pub(crate) struct GlyphKeyResolver<'a> {
    registry: Option<&'a NativeGlyphOutlineRegistry>,
    state: Option<MutexGuard<'a, RegistryState>>,
    plan: Option<ResolvedGlyphKeys>,
    lookup: HashMap<RegisteredRasterKey, u32>,
}
impl<'a> GlyphKeyResolver<'a> {
    pub fn new(registry: Option<&'a NativeGlyphOutlineRegistry>) -> Self {
        Self {
            registry,
            state: None,
            plan: None,
            lookup: HashMap::new(),
        }
    }
    pub fn add_resource(
        &mut self,
        resource: u32,
        bytes: &[u8],
        maximum_coverage: u64,
    ) -> Result<(u64, u64), Error> {
        let registry = self.registry.ok_or(Error::InvalidInput)?;
        if self.state.is_none() {
            self.state = Some(registry.state.lock().map_err(|_| Error::ResourceDomain)?);
        }
        let state = self.state.as_ref().ok_or(Error::ResourceDomain)?;
        let plan = self.plan.get_or_insert_with(|| ResolvedGlyphKeys {
            epoch: registry.epoch.clone(),
            release_epoch: registry.epoch.load(Ordering::Acquire),
            outlines: Vec::new(),
            coverage_bytes: 0,
            resources: HashMap::new(),
            remap: Vec::new(),
        });
        let before = plan.outlines.len();
        let start = plan.remap.len();
        let mut budget = 0;
        let mut records = bytes.chunks_exact(wire::GlyphKey::WIRE_SIZE);
        if bytes.is_empty() || !records.remainder().is_empty() {
            return Err(Error::InvalidInput);
        }
        plan.resources.try_reserve(1).map_err(|_| Error::Capacity)?;
        plan.remap
            .try_reserve(records.len())
            .map_err(|_| Error::Capacity)?;
        let mut face = None;
        for bytes in &mut records {
            let key = wire::GlyphKey::read(bytes)
                .filter(values::glyph_key)
                .ok_or(Error::InvalidInput)?;
            if face.is_none_or(|(id, _)| id != key.outline.face) {
                face = Some((
                    key.outline.face,
                    state
                        .faces
                        .get(&key.outline.face)
                        .ok_or(Error::InvalidInput)?,
                ));
            }
            let owner = face
                .and_then(|(_, entries)| entries.get(&glyph_word(key.outline)))
                .ok_or(Error::InvalidInput)?;
            let raster_key = RegisteredRasterKey {
                serial: owner.serial,
                scale_bits: key.raster_scale.to_bits(),
                phase_bits: key.subpixel_x.to_bits(),
            };
            let index = if let Some(&index) = self.lookup.get(&raster_key) {
                index
            } else {
                if plan.outlines.len() == 1 << 20 {
                    return Err(Error::Capacity);
                }
                let [min_x, min_y, max_x, max_y] = owner.bounds;
                let outline = wire::GlyphOutline {
                    min_x,
                    min_y,
                    max_x,
                    max_y,
                    raster_scale: key.raster_scale,
                    subpixel_x: key.subpixel_x,
                    ..Default::default()
                };
                let coverage = values::glyph_raster(&outline).ok_or(Error::InvalidInput)?;
                if coverage > maximum_coverage - budget {
                    return Err(Error::Capacity);
                }
                budget += coverage;
                let index = plan.outlines.len() as u32;
                plan.outlines.try_reserve(1).map_err(|_| Error::Capacity)?;
                self.lookup.try_reserve(1).map_err(|_| Error::Capacity)?;
                plan.outlines.push(ResolvedOutline {
                    outline,
                    owner: owner.clone(),
                });
                self.lookup.insert(raster_key, index);
                index
            };
            plan.remap.push(index);
        }
        plan.resources.insert(resource, start..plan.remap.len());
        plan.coverage_bytes = plan
            .coverage_bytes
            .checked_add(budget)
            .ok_or(Error::Capacity)?;
        Ok(((plan.outlines.len() - before) as u64, budget))
    }
    pub fn finish(self) -> Option<Arc<ResolvedGlyphKeys>> {
        self.plan.map(Arc::new)
    }
}
