//! Original native broad-phase index, retained independently of GPU replay.
use super::{B, reserve_append, wire};
use NativeHitTestBuildError as E;

const MAXIMUM_SUPPORTED_DEPTH: u32 = 64;
const MAXIMUM_PREALLOCATED_NODE_CAPACITY: u64 = 65_536;

/// Build options for the original native quadtree. Depth zero keeps a single
/// root, and the per-node limit determines when subdivision is attempted.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativeHitTestBuildOptions {
    /// Maximum subdivision depth. The original format admits zero through 64.
    pub maximum_depth: u32,
    /// Positive threshold at which a populated node stops subdividing.
    pub maximum_primitives_per_node: u32,
}

impl Default for NativeHitTestBuildOptions {
    fn default() -> Self {
        Self {
            maximum_depth: 8,
            maximum_primitives_per_node: 32,
        }
    }
}

/// Original broad-phase index construction error categories.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
#[repr(u32)]
pub enum NativeHitTestBuildError {
    /// Source bounds, option values or source inventory lengths were invalid.
    #[error("invalid native hit-test bounds or build options")]
    InvalidArgument = 1,
    /// The requested tree exceeds the index or address-space capacity.
    #[error("native hit-test index capacity exceeded")]
    CapacityExceeded = 2,
    /// An owned source or node allocation failed.
    #[error("native hit-test index allocation failed")]
    OutOfMemory = 3,
}

/// Immutable owned input and ordered broad-phase records. The scene writer
/// validates precise geometry, clip references and wire limits on publication.
#[derive(Debug)]
pub struct NativeHitTestIndex {
    primitives: Vec<wire::HitTestPrimitive>,
    path_segments: Vec<wire::PathSegment>,
    nodes: Vec<wire::HitTestNode>,
    primitive_indices: Vec<u32>,
}

impl NativeHitTestIndex {
    /// Copy the input inventories and build their ordered broad-phase nodes.
    pub fn build(
        primitives: &[wire::HitTestPrimitive],
        path_segments: &[wire::PathSegment],
        options: NativeHitTestBuildOptions,
    ) -> Result<Self, NativeHitTestBuildError> {
        validate(primitives, path_segments.len(), options)?;
        let mut owned_primitives = reserved(primitives.len())?;
        owned_primitives.extend_from_slice(primitives);
        let mut owned_segments = reserved(path_segments.len())?;
        owned_segments.extend_from_slice(path_segments);
        Self::build_owned(owned_primitives, owned_segments, options)
    }

    pub(super) fn from_owned(
        primitives: Vec<wire::HitTestPrimitive>,
        path_segments: Vec<wire::PathSegment>,
        options: NativeHitTestBuildOptions,
    ) -> Result<Self, NativeHitTestBuildError> {
        validate(&primitives, path_segments.len(), options)?;
        Self::build_owned(primitives, path_segments, options)
    }

    /// Borrow the original ordered hit primitives copied into this index.
    pub fn primitives(&self) -> &[wire::HitTestPrimitive] {
        &self.primitives
    }

    /// Borrow the exact original path segments selected by the primitives.
    pub fn path_segments(&self) -> &[wire::PathSegment] {
        &self.path_segments
    }

    /// Borrow all broad-phase nodes in the original serialized order.
    pub fn nodes(&self) -> &[wire::HitTestNode] {
        &self.nodes
    }

    /// Borrow the stable primitive index references addressed by the nodes.
    pub fn primitive_indices(&self) -> &[u32] {
        &self.primitive_indices
    }

    fn build_owned(
        primitives: Vec<wire::HitTestPrimitive>,
        path_segments: Vec<wire::PathSegment>,
        options: NativeHitTestBuildOptions,
    ) -> Result<Self, E> {
        let (nodes, primitive_indices) = Tree::build(&primitives, options)?;
        Ok(Self {
            primitives,
            path_segments,
            nodes,
            primitive_indices,
        })
    }
}

fn validate(
    primitives: &[wire::HitTestPrimitive],
    path_segment_count: usize,
    options: NativeHitTestBuildOptions,
) -> Result<(), E> {
    if options.maximum_primitives_per_node == 0
        || options.maximum_depth > MAXIMUM_SUPPORTED_DEPTH
        || path_segment_count > u32::MAX as usize
        || primitives.len() > u32::MAX as usize
        || primitives.iter().any(|primitive| {
            let min = primitive.bounds_min;
            let max = primitive.bounds_max;
            ![min.x, min.y, max.x, max.y].into_iter().all(f32::is_finite)
                || min.x > max.x
                || min.y > max.y
        })
    {
        return Err(E::InvalidArgument);
    }
    Ok(())
}

fn reserved<T>(count: usize) -> Result<Vec<T>, E> {
    if count > (isize::MAX as usize) / std::mem::size_of::<T>().max(1) {
        return Err(E::CapacityExceeded);
    }
    let mut values = Vec::new();
    values
        .try_reserve_exact(count)
        .map_err(|_| E::OutOfMemory)?;
    Ok(values)
}

fn push<T>(values: &mut Vec<T>, value: T) -> Result<(), E> {
    reserve_append(values, 1).map_err(|error| match error {
        B::OutOfMemory => E::OutOfMemory,
        _ => E::CapacityExceeded,
    })?;
    values.push(value);
    Ok(())
}

fn p2(x: f32, y: f32) -> wire::Point {
    wire::Point { x, y }
}

// Match the original comparison order, retaining the first equal float.
fn minimum(a: f32, b: f32) -> f32 {
    if b < a { b } else { a }
}

fn maximum(a: f32, b: f32) -> f32 {
    if a < b { b } else { a }
}

struct Tree<'a> {
    primitives: &'a [wire::HitTestPrimitive],
    options: NativeHitTestBuildOptions,
    nodes: Vec<wire::HitTestNode>,
    indices: Vec<u32>,
}

impl<'a> Tree<'a> {
    fn build(
        primitives: &'a [wire::HitTestPrimitive],
        options: NativeHitTestBuildOptions,
    ) -> Result<(Vec<wire::HitTestNode>, Vec<u32>), E> {
        let primitive_count = primitives.len() as u64;
        let estimated_leaves = primitive_count
            .div_ceil(u64::from(options.maximum_primitives_per_node))
            .max(1);
        let maximum_nodes = (2 * primitive_count + 1).min(MAXIMUM_PREALLOCATED_NODE_CAPACITY);
        let node_capacity = (2 * estimated_leaves + 1).clamp(1, maximum_nodes) as usize;
        let mut tree = Self {
            primitives,
            options,
            nodes: reserved(node_capacity)?,
            // A primitive belongs to one node, so this reservation covers every slot.
            indices: reserved(primitives.len())?,
        };
        tree.nodes.push(wire::HitTestNode::default());
        if let Some((first, rest)) = primitives.split_first() {
            let (mut min, mut max) = (first.bounds_min, first.bounds_max);
            for primitive in rest {
                min = p2(
                    minimum(min.x, primitive.bounds_min.x),
                    minimum(min.y, primitive.bounds_min.y),
                );
                max = p2(
                    maximum(max.x, primitive.bounds_max.x),
                    maximum(max.y, primitive.bounds_max.y),
                );
            }
            let mut root = reserved(primitives.len())?;
            root.extend(0..primitives.len() as u32);
            tree.fill(0, min, max, &root, 0)?;
        }
        Ok((tree.nodes, tree.indices))
    }

    fn leaf(&mut self, index: usize, min: wire::Point, max: wire::Point, values: &[u32]) {
        let first = self.indices.len() as u32;
        self.indices.extend_from_slice(values);
        self.nodes[index] = wire::HitTestNode {
            bounds_min: min,
            bounds_max: max,
            first_primitive: first,
            primitive_count: values.len() as u32,
            ..Default::default()
        };
    }
    fn fill(
        &mut self,
        index: usize,
        min: wire::Point,
        max: wire::Point,
        values: &[u32],
        depth: u32,
    ) -> Result<(), E> {
        if depth >= self.options.maximum_depth
            || values.len() <= self.options.maximum_primitives_per_node as usize
            || (min.x == max.x && min.y == max.y)
        {
            self.leaf(index, min, max, values);
            return Ok(());
        }
        let center = p2((min.x + max.x) * 0.5, (min.y + max.y) * 0.5);
        let mut retained = reserved(values.len())?;
        let mut children: [Vec<u32>; 4] = std::array::from_fn(|_| Vec::new());
        for &value in values {
            let p = self.primitives[value as usize];
            let left = p.bounds_max.x <= center.x;
            let right = p.bounds_min.x >= center.x;
            let top = p.bounds_max.y <= center.y;
            let bottom = p.bounds_min.y >= center.y;
            let child = if top && left {
                Some(0)
            } else if top && right {
                Some(1)
            } else if bottom && left {
                Some(2)
            } else if bottom && right {
                Some(3)
            } else {
                None
            };
            if let Some(child) = child {
                push(&mut children[child], value)?;
            } else {
                retained.push(value);
            }
        }
        let count = children.iter().filter(|v| !v.is_empty()).count();
        if count == 0 || (count == 1 && retained.is_empty()) {
            self.leaf(index, min, max, values);
            return Ok(());
        }
        let first_primitive = self.indices.len() as u32;
        self.indices.extend_from_slice(&retained);
        if count > u32::MAX as usize - self.nodes.len() {
            return Err(E::CapacityExceeded);
        }
        let first_child = self.nodes.len() as u32;
        let mut slots = [None; 4];
        for (i, c) in children.iter().enumerate() {
            if !c.is_empty() {
                slots[i] = Some(self.nodes.len());
                push(&mut self.nodes, wire::HitTestNode::default())?;
            }
        }
        self.nodes[index] = wire::HitTestNode {
            bounds_min: min,
            bounds_max: max,
            first_child,
            child_count: count as u32,
            first_primitive,
            primitive_count: retained.len() as u32,
        };
        let bounds = [
            (min, center),
            (p2(center.x, min.y), p2(max.x, center.y)),
            (p2(min.x, center.y), p2(center.x, max.y)),
            (center, max),
        ];
        for (i, c) in children.iter().enumerate() {
            if let Some(slot) = slots[i] {
                self.fill(slot, bounds[i].0, bounds[i].1, c, depth + 1)?;
            }
        }
        Ok(())
    }
}
