//! Composed MIL path fill programs and retained source geometry clips.
use super::*;
use leaf::Source;
use program::Program;

mod leaf;
mod outline;
mod program;
mod stroke;

#[derive(Clone, Copy)]
pub(super) struct SourceClip {
    pub(super) resource: u32,
    paths: usize,
    segments: usize,
    nodes: usize,
}

#[derive(Default)]
pub(super) struct ClipInventory {
    paths: Vec<wire::ClipPath>,
    segments: Vec<wire::PathSegment>,
    nodes: Vec<wire::PathBooleanNode>,
}

impl ClipInventory {
    pub(super) fn source_clip_data(
        &self,
        source: SourceClip,
    ) -> Result<(
        &[wire::ClipPath],
        &[wire::PathSegment],
        &[wire::PathBooleanNode],
    )> {
        let paths = self
            .paths
            .get(..source.paths)
            .ok_or(MilStatus::InvalidGraph)?;
        let segments = self
            .segments
            .get(..source.segments)
            .ok_or(MilStatus::InvalidGraph)?;
        let nodes = self
            .nodes
            .get(..source.nodes)
            .ok_or(MilStatus::InvalidGraph)?;
        Ok((paths, segments, nodes))
    }
}

#[derive(Clone, Copy)]
enum ClipUse {
    Source,
    Sampled {
        transform: wire::Affine2d,
        sample_grid: u32,
    },
}

impl Compiler<'_> {
    pub(super) fn clip_source_geometry(&mut self, scope: &mut Scope, handle: u32) -> Result<()> {
        let transform = scope.transform;
        self.append_source_clip(scope, ClipUse::Source, |graph, inventory| {
            Program {
                graph,
                segments: &mut inventory.segments,
                nodes: &mut inventory.nodes,
                per_point_guidelines: false,
            }
            .clip(handle, transform)
        })
    }

    pub(super) fn clip_source_rectangle(
        &mut self,
        scope: &mut Scope,
        rectangle: [f64; 4],
        transform: Affine,
    ) -> Result<()> {
        if transform.axis_aligned() {
            scope.intersect(transform.bounds(rectangle)?);
            scope.source_clip.invalidate();
            return Ok(());
        }
        scope.source_mask_proven = false;
        self.append_source_clip(scope, ClipUse::Source, |_, inventory| {
            leaf::append_rectangle(rectangle, transform, &mut inventory.segments)
        })
    }

    pub(super) fn append_sampled_path_clip(
        &mut self,
        scope: &mut Scope,
        [x, y, width, height]: [f64; 4],
        transform: Affine,
        segments: &[wire::PathSegment],
        nodes: &[wire::PathBooleanNode],
        fill_rule: u32,
    ) -> Result<()> {
        if nodes.len() > 63 {
            return Err(MilStatus::UnsupportedCommand);
        }
        let edges = [x, y, x + width, y + height];
        if !finite_f32(&edges) {
            return Err(MilStatus::InvalidGraph);
        }
        let sample_grid = if scope.aliased { 1 } else { 8 };
        let use_case = ClipUse::Sampled {
            transform: transform.wire()?,
            sample_grid,
        };
        self.append_source_clip(scope, use_case, |_, inventory| {
            let segment_offset = inventory.segments.len();
            reserve(&mut inventory.segments, segments.len())?;
            reserve(&mut inventory.nodes, nodes.len())?;
            inventory.segments.extend_from_slice(segments);
            for mut node in nodes.iter().copied() {
                if matches!(node.kind, PATH_BOOLEAN_LEAF | PATH_BOOLEAN_WINDING_LEAF) {
                    node.segment_offset = node
                        .segment_offset
                        .checked_add(segment_offset as u64)
                        .ok_or(MilStatus::CapacityExceeded)?;
                }
                inventory.nodes.push(node);
            }
            Ok(Leaf {
                segment_offset,
                segment_count: segments.len(),
                fill_rule,
                bounds: Some(Bounds(edges)),
            })
        })
    }

    fn append_source_clip(
        &mut self,
        scope: &mut Scope,
        use_case: ClipUse,
        encode: impl FnOnce(&ResourceGraph, &mut ClipInventory) -> Result<Leaf>,
    ) -> Result<()> {
        let inventory = &mut self.geometry_clips;
        if let Some(parent) = scope.geometry_clip {
            inventory.paths.truncate(parent.paths);
            inventory.segments.truncate(parent.segments);
            inventory.nodes.truncate(parent.nodes);
        } else {
            inventory.paths.clear();
            inventory.segments.clear();
            inventory.nodes.clear();
        }
        let segment_offset = inventory.segments.len();
        let node_offset = inventory.nodes.len();
        let mut tree = match encode(self.graph, inventory) {
            Ok(tree) => tree,
            Err(error) => {
                inventory.segments.truncate(segment_offset);
                inventory.nodes.truncate(node_offset);
                return Err(error);
            }
        };
        let Some(bounds) = tree
            .bounds
            .filter(|bounds| bounds.has_area() && tree.segment_count != 0)
        else {
            inventory.segments.truncate(segment_offset);
            inventory.nodes.truncate(node_offset);
            scope.clip = Some(wire::ImageRect::default());
            return Ok(());
        };
        if matches!(use_case, ClipUse::Source)
            && let [leaf] = &inventory.nodes[node_offset..]
            && leaf.kind == PATH_BOOLEAN_LEAF
        {
            tree.fill_rule = leaf.fill_rule;
            inventory.nodes.truncate(node_offset);
        }
        let node_count = inventory.nodes.len() - node_offset;
        if inventory.paths.len() >= 64 || node_count > 63 {
            inventory.segments.truncate(segment_offset);
            inventory.nodes.truncate(node_offset);
            return Err(MilStatus::UnsupportedCommand);
        }

        if let Err(error) = reserve(&mut inventory.paths, 1) {
            inventory.segments.truncate(segment_offset);
            inventory.nodes.truncate(node_offset);
            return Err(error);
        }
        let [min_x, min_y, max_x, max_y] = bounds.narrowed();
        let (transform, sample_grid, source_geometry_clip) = match use_case {
            ClipUse::Source => (NativeSceneBuilder::identity_transform(), 8, true),
            ClipUse::Sampled {
                transform,
                sample_grid,
            } => (transform, sample_grid, false),
        };
        inventory.paths.push(wire::ClipPath {
            segment_offset: segment_offset as u64,
            segment_count: tree.segment_count as u64,
            boolean_node_offset: if node_count == 0 {
                0
            } else {
                node_offset as u64
            },
            boolean_node_count: node_count as u64,
            min_x,
            min_y,
            max_x,
            max_y,
            transform,
            fill_rule: tree.fill_rule,
            sample_grid,
            operation: CLIP_INTERSECT,
            ..Default::default()
        });
        let resource = match self.builder.add_vector_clip_mask(
            &inventory.paths,
            &inventory.segments,
            &inventory.nodes,
            1.0,
            source_geometry_clip,
        ) {
            Ok(resource) => resource,
            Err(_) => {
                inventory.paths.pop();
                inventory.segments.truncate(segment_offset);
                inventory.nodes.truncate(node_offset);
                return Err(MilStatus::InvalidGraph);
            }
        };
        scope.geometry_clip = Some(SourceClip {
            resource,
            paths: inventory.paths.len(),
            segments: inventory.segments.len(),
            nodes: inventory.nodes.len(),
        });
        Ok(())
    }

    pub(super) fn paint_geometry_tree(
        &mut self,
        handle: u32,
        brush: u32,
        pen_handle: u32,
        scope: Scope,
    ) -> Result<()> {
        let source = leaf::source(self.graph, handle)?;
        let transform_handle = match source {
            Source::Group(group) => group.transform,
            Source::Combined(combined) => combined.transform,
            _ => return Err(MilStatus::InvalidGraph),
        };
        let local = self.graph.transform(transform_handle)?;
        let pen = if pen_handle == 0 {
            None
        } else {
            self.pen(pen_handle)?
        };
        let effective = local.compose(scope.transform);
        if zero_area(scope.transform) {
            return Ok(());
        }
        if brush != 0 && !zero_area(effective) {
            let mut segments = Vec::new();
            let mut nodes = Vec::new();
            let mut program = Program {
                graph: self.graph,
                segments: &mut segments,
                nodes: &mut nodes,
                per_point_guidelines: scope.per_point_guidelines
                    && matches!(source, Source::Group(_)),
            };
            let tree = match source {
                Source::Group(group) => program.paint_group(group)?,
                Source::Combined(combined) => program.paint_combined(combined)?,
                _ => unreachable!("checked composite geometry was resolved"),
            };
            if let Some(bounds) = tree.bounds
                && !segments.is_empty()
            {
                if tree.fill_rule == FILL_RULE_EVEN_ODD
                    && let [leaf] = nodes.as_slice()
                    && leaf.kind == PATH_BOOLEAN_LEAF
                {
                    nodes.clear();
                }
                if nodes.len() > 63 {
                    return Err(MilStatus::UnsupportedCommand);
                }
                let area = bounds.rect();
                if self.is_sampled_brush(brush) {
                    self.paint_sampled_path(
                        brush,
                        area,
                        effective,
                        scope,
                        tile_masks::FillCoverage {
                            segments: &segments,
                            nodes: &nodes,
                            fill_rule: tree.fill_rule,
                        },
                    )?;
                } else {
                    let brush = self.material_brush(brush, area, effective)?;
                    let [min_x, min_y, max_x, max_y] = bounds.narrowed();
                    let path = wire::PathFill {
                        segment_count: segments.len() as u64,
                        boolean_node_count: nodes.len() as u64,
                        min_x,
                        min_y,
                        max_x,
                        max_y,
                        color: wire::Color {
                            r: 1.0,
                            g: 1.0,
                            b: 1.0,
                            a: 1.0,
                        },
                        transform: local.wire()?,
                        fill_rule: tree.fill_rule,
                        sample_grid: if scope.aliased { 1 } else { 8 },
                        ..Default::default()
                    };
                    self.builder
                        .draw_paths(
                            &[path],
                            &segments,
                            &[brush],
                            effective.bounds(area)?,
                            SCENE_NO_INDEX,
                            &nodes,
                        )
                        .map_err(builder_error)?;
                }
            }
        }
        if let Some(pen) = pen {
            self.stroke_geometry_tree(handle, &pen, scope)?;
        }
        Ok(())
    }
}

#[derive(Clone, Copy)]
struct Bounds([f64; 4]);

impl Bounds {
    fn from_rect(rect: wire::ImageRect) -> Self {
        Self([rect.x, rect.y, rect.x + rect.width, rect.y + rect.height].map(f64::from))
    }

    fn rect(self) -> [f64; 4] {
        let [left, top, right, bottom] = self.0;
        [left, top, right - left, bottom - top]
    }

    fn has_area(self) -> bool {
        let [left, top, right, bottom] = self.0;
        right > left && bottom > top
    }

    fn narrowed(self) -> [f32; 4] {
        self.0.map(|value| value as f32)
    }

    fn union(self, other: Self) -> Self {
        let [left, top, right, bottom] = self.0;
        let [x, y, r, b] = other.0;
        Self([
            if x < left { x } else { left },
            if y < top { y } else { top },
            if r > right { r } else { right },
            if b > bottom { b } else { bottom },
        ])
    }
}

#[derive(Clone, Copy)]
struct Leaf {
    segment_offset: usize,
    segment_count: usize,
    fill_rule: u32,
    bounds: Option<Bounds>,
}

impl Leaf {
    fn new(segment_offset: usize, fill_rule: u32) -> Self {
        Self {
            segment_offset,
            segment_count: 0,
            fill_rule,
            bounds: None,
        }
    }

    fn include(&mut self, bounds: Option<Bounds>) {
        if let Some(bounds) = bounds {
            self.bounds = Some(
                self.bounds
                    .map_or(bounds, |previous| previous.union(bounds)),
            );
        }
    }

    fn node(self, kind: u32) -> wire::PathBooleanNode {
        let Some(bounds) = self.bounds else {
            return wire::PathBooleanNode {
                kind: PATH_BOOLEAN_EMPTY,
                ..Default::default()
            };
        };
        let [min_x, min_y, max_x, max_y] = bounds.narrowed();
        wire::PathBooleanNode {
            segment_offset: self.segment_offset as u64,
            segment_count: self.segment_count as u64,
            min_x,
            min_y,
            max_x,
            max_y,
            fill_rule: self.fill_rule,
            kind,
            ..Default::default()
        }
    }
}

fn composed(graph: &ResourceGraph, handle: u32, parent: Affine) -> Result<Affine> {
    if handle == 0 {
        Ok(parent)
    } else {
        Ok(graph.transform(handle)?.compose(parent))
    }
}

fn determinant(transform: Affine) -> f64 {
    let [a, b, c, d, ..] = transform.0;
    a * d - b * c
}

fn zero_area(transform: Affine) -> bool {
    determinant(transform) == 0.0
}

fn reserve<T>(output: &mut Vec<T>, count: usize) -> Result<()> {
    output
        .try_reserve(count)
        .map_err(|_| MilStatus::CapacityExceeded)
}
