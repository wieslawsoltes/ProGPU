//! Shared bounded PathAtlas CPU fill and hit-query compilation.

use super::{CompiledPath, PathGeometry, PathSegmentKind};
use crate::{Error, path::Path};
use std::{
    collections::HashMap,
    hash::{DefaultHasher, Hash, Hasher},
    sync::{Arc, Mutex},
};

const DEFAULT_BUDGET: usize = 8 * 1024 * 1024;
const MAX_ENTRIES: usize = 4096;
const ENTRY_OVERHEAD: usize = 128;
const MAX_DEPTH: usize = 64;

/// Bounded immutable managed path compiler. Fill and hit records use
/// independent source keys and share the same byte/entry budget.
#[derive(Debug)]
pub struct PathCompilationCache {
    state: Mutex<Lru>,
    budget: usize,
}

impl Default for PathCompilationCache {
    fn default() -> Self {
        Self {
            state: Mutex::default(),
            budget: DEFAULT_BUDGET,
        }
    }
}

#[derive(Debug)]
pub(crate) struct CompiledHitPath {
    pub path: CompiledPath,
    pub complete_empty: bool,
}

#[derive(Clone, Copy, Debug, Hash, PartialEq, Eq)]
enum Kind {
    Fill,
    Hit,
}

#[derive(Clone, Debug)]
enum Value {
    Fill(Option<Path>),
    Hit(Arc<CompiledHitPath>),
}

impl Value {
    fn bytes(&self) -> usize {
        match self {
            Self::Fill(Some(path)) => path.raster_inventory_bytes(),
            Self::Fill(None) => 0,
            Self::Hit(hit) => {
                std::mem::size_of_val(hit.path.segments.as_slice())
                    + hit.path.record.as_ref().map_or(0, std::mem::size_of_val)
            }
        }
    }
}

impl PathCompilationCache {
    /// Create a compiler with the selected positive resident byte budget.
    /// The original 4,096-entry limit applies independently.
    pub fn new(byte_budget: usize) -> Result<Self, Error> {
        if byte_budget == 0 {
            return Err(Error::InvalidInput);
        }
        Ok(Self {
            state: Mutex::default(),
            budget: byte_budget,
        })
    }

    pub(crate) fn fill(&self, source: &Arc<PathGeometry>) -> Result<Option<Path>, Error> {
        let address = Arc::as_ptr(source) as usize;
        if let Some(Value::Fill(path)) = self.lock()?.get_generation(address) {
            return Ok(path);
        }
        let key = Key::new(Kind::Fill, source, self.budget);
        if let Some(key) = &key
            && let Some(Value::Fill(path)) = self.lock()?.get(key)
        {
            return Ok(path);
        }
        let mut path = source.compile_raster_path()?;
        if let Some(path) = &mut path {
            path.retain_source_owner(source.clone());
        }
        if let Some(key) = key
            && let Value::Fill(path) = self.lock()?.insert(
                key,
                Value::Fill(path.clone()),
                Some(source.clone()),
                self.budget,
            )
        {
            return Ok(path);
        }
        Ok(path)
    }

    pub(crate) fn hit(&self, source: &PathGeometry) -> Result<Arc<CompiledHitPath>, Error> {
        let key = Key::new(Kind::Hit, source, self.budget);
        if let Some(key) = &key
            && let Some(Value::Hit(hit)) = self.lock()?.get(key)
        {
            return Ok(hit);
        }
        let path = source.compile_path()?;
        let complete_empty = path.record.is_none()
            && path.segments.is_empty()
            && source.has_complete_hit_test_definition();
        let hit = Arc::new(CompiledHitPath {
            path,
            complete_empty,
        });
        if let Some(key) = key
            && let Value::Hit(hit) =
                self.lock()?
                    .insert(key, Value::Hit(hit.clone()), None, self.budget)
        {
            return Ok(hit);
        }
        Ok(hit)
    }

    fn lock(&self) -> Result<std::sync::MutexGuard<'_, Lru>, Error> {
        self.state.lock().map_err(|_| Error::ResourceDomain)
    }
}

#[derive(Clone, Debug)]
struct Key {
    kind: Kind,
    hash: u64,
    words: Arc<[u32]>,
}

impl Key {
    fn new(kind: Kind, source: &PathGeometry, budget: usize) -> Option<Self> {
        let mut words = Vec::new();
        append_source(
            &mut words,
            source,
            0,
            budget.saturating_sub(ENTRY_OVERHEAD) / size_of::<u32>(),
        )?;
        let mut hash = DefaultHasher::new();
        words.hash(&mut hash);
        Some(Self {
            kind,
            hash: hash.finish(),
            words: words.into(),
        })
    }
}

impl Hash for Key {
    fn hash<H: Hasher>(&self, state: &mut H) {
        self.kind.hash(state);
        self.hash.hash(state);
    }
}

impl PartialEq for Key {
    fn eq(&self, other: &Self) -> bool {
        self.kind == other.kind && self.hash == other.hash && self.words == other.words
    }
}
impl Eq for Key {}

fn append_source(
    words: &mut Vec<u32>,
    source: &PathGeometry,
    depth: usize,
    word_budget: usize,
) -> Option<()> {
    if depth > MAX_DEPTH || words.len() >= word_budget {
        return None;
    }
    words.extend([
        source.fill_rule as u32,
        u32::try_from(source.figures.len()).ok()?,
    ]);
    if let Some(deferred) = &source.deferred {
        words.extend([1, deferred.operation() as u32, deferred.query_kind() as u32]);
        let (a, b) = deferred.operands();
        append_source(words, a, depth + 1, word_budget)?;
        append_source(words, b, depth + 1, word_budget)?;
    } else {
        words.push(0);
    }
    for figure in &source.figures {
        if words.len() >= word_budget {
            return None;
        }
        words.extend(figure.start.map(f32::to_bits));
        words.extend([
            u32::from(figure.is_closed),
            u32::from(figure.is_filled),
            figure.start_cap.map_or(u32::MAX, |cap| cap as u32),
            figure.end_cap.map_or(u32::MAX, |cap| cap as u32),
            u32::try_from(figure.segments.len()).ok()?,
        ]);
        for segment in &figure.segments {
            if words.len() >= word_budget {
                return None;
            }
            words.extend([
                u32::from(segment.is_stroked),
                u32::from(segment.is_smooth_join),
            ]);
            match segment.kind {
                PathSegmentKind::Line(p) => words.extend([0, p[0].to_bits(), p[1].to_bits()]),
                PathSegmentKind::Quadratic(p) => append_points(words, 1, p),
                PathSegmentKind::Cubic(p) => append_points(words, 2, p),
                PathSegmentKind::Arc(arc) => words.extend([
                    3,
                    arc.end[0].to_bits(),
                    arc.end[1].to_bits(),
                    arc.size[0].to_bits(),
                    arc.size[1].to_bits(),
                    arc.rotation.to_bits(),
                    u32::from(arc.large),
                    arc.sweep as u32,
                ]),
                PathSegmentKind::RationalQuadratic { points, weight } => {
                    append_points(words, 4, points);
                    words.push(weight.to_bits());
                }
                PathSegmentKind::RationalCubic { points, weights } => {
                    append_points(words, 5, points);
                    words.extend(weights.map(f32::to_bits));
                }
            }
            if let Some(conic) = &segment.source_conic {
                append_points(words, 1, [conic.start(), conic.control(), conic.end()]);
                words.push(conic.weight().to_bits());
            } else {
                words.push(0);
            }
        }
    }
    Some(())
}

fn append_points<const N: usize>(words: &mut Vec<u32>, kind: u32, points: [[f32; 2]; N]) {
    words.push(kind);
    words.extend(points.into_iter().flatten().map(f32::to_bits));
}

#[derive(Debug)]
struct Entry {
    key: Key,
    source: Option<Arc<PathGeometry>>,
    value: Value,
    size: usize,
    newer: Option<usize>,
    older: Option<usize>,
}

#[derive(Debug, Default)]
struct Lru {
    indices: HashMap<Key, usize>,
    generations: HashMap<usize, usize>,
    entries: Vec<Option<Entry>>,
    free: Vec<usize>,
    newest: Option<usize>,
    oldest: Option<usize>,
    bytes: usize,
}

impl Lru {
    fn get(&mut self, key: &Key) -> Option<Value> {
        let index = *self.indices.get(key)?;
        Some(self.touch(index))
    }

    fn get_generation(&mut self, address: usize) -> Option<Value> {
        let index = *self.generations.get(&address)?;
        Some(self.touch(index))
    }

    fn insert(
        &mut self,
        key: Key,
        value: Value,
        source: Option<Arc<PathGeometry>>,
        budget: usize,
    ) -> Value {
        if let Some(old) = self.get(&key) {
            return old;
        }
        let size = value
            .bytes()
            .saturating_add(ENTRY_OVERHEAD + std::mem::size_of_val(key.words.as_ref()));
        if size > budget {
            return value;
        }
        while self.bytes > budget - size || self.indices.len() >= MAX_ENTRIES {
            self.evict();
        }
        let index = self.free.pop().unwrap_or_else(|| {
            self.entries.push(None);
            self.entries.len() - 1
        });
        self.indices.insert(key.clone(), index);
        if let Some(source) = &source {
            self.generations.insert(Arc::as_ptr(source) as usize, index);
        }
        self.entries[index] = Some(Entry {
            key,
            source,
            value: value.clone(),
            size,
            older: None,
            newer: None,
        });
        self.link_newest(index);
        self.bytes += size;
        value
    }

    fn touch(&mut self, index: usize) -> Value {
        if self.newest != Some(index) {
            self.unlink(index);
            self.link_newest(index);
        }
        self.entries[index]
            .as_ref()
            .expect("live path cache index")
            .value
            .clone()
    }

    fn link_newest(&mut self, index: usize) {
        if let Some(previous) = self.newest {
            self.entry_mut(previous).newer = Some(index);
        } else {
            self.oldest = Some(index);
        }
        let newest = self.newest;
        let entry = self.entry_mut(index);
        entry.newer = None;
        entry.older = newest;
        self.newest = Some(index);
    }

    fn unlink(&mut self, index: usize) {
        let entry = self.entry_mut(index);
        let (newer, older) = (entry.newer, entry.older);
        if let Some(newer) = newer {
            self.entry_mut(newer).older = older;
        } else {
            self.newest = older;
        }
        if let Some(older) = older {
            self.entry_mut(older).newer = newer;
        } else {
            self.oldest = newer;
        }
    }

    fn evict(&mut self) {
        let index = self.oldest.expect("nonempty path cache");
        self.unlink(index);
        let entry = self.entries[index].take().expect("live path cache index");
        self.indices.remove(&entry.key);
        if let Some(source) = &entry.source {
            self.generations.remove(&(Arc::as_ptr(source) as usize));
        }
        self.bytes -= entry.size;
        self.free.push(index);
    }

    fn entry_mut(&mut self, index: usize) -> &mut Entry {
        self.entries[index].as_mut().expect("live path cache index")
    }
}
