//! Native source inventory admission, material mapping and guideline deformation.
use super::*;
use crate::{geometry::Affine, path::quantize_native_phase};
use std::collections::HashMap;

fn mix_word(mut hash: u64, word: u64) -> u64 {
    hash ^= word;
    hash = hash.wrapping_mul(0xBF58_476D_1CE4_E5B9);
    hash ^ (hash >> 31)
}

fn hash_bytes(mut hash: u64, bytes: &[u8]) -> u64 {
    let mut chunks = bytes.chunks_exact(8);
    for chunk in &mut chunks {
        hash = mix_word(hash, u64::from_le_bytes(chunk.try_into().unwrap()));
    }
    let rem = chunks.remainder();
    if !rem.is_empty() {
        let mut tail = [0u8; 8];
        tail[..rem.len()].copy_from_slice(rem);
        hash = mix_word(hash, u64::from_le_bytes(tail));
    }
    hash
}

pub(super) fn content_hash_for_raster(
    p: &wire::PathFill,
    bits: [u32; 9],
    segments: &[wire::PathSegment],
    nodes: &[wire::PathBooleanNode],
) -> u64 {
    content_hash(p, bits, segments, nodes)
}

fn content_hash(
    p: &wire::PathFill,
    bits: [u32; 9],
    segments: &[wire::PathSegment],
    nodes: &[wire::PathBooleanNode],
) -> u64 {
    let mut hash = 0x9E37_79B9_7F4A_7C15u64;
    for chunk in bits.chunks(2) {
        let w = if chunk.len() == 2 {
            u64::from(chunk[0]) | (u64::from(chunk[1]) << 32)
        } else {
            u64::from(chunk[0])
        };
        hash = mix_word(hash, w);
    }
    let start = p.segment_offset as usize;
    let end = start + p.segment_count as usize;
    if let Some(slice) = segments.get(start..end) {
        for s in slice {
            let words = [
                s.p0.x.to_bits(),
                s.p0.y.to_bits(),
                s.p1.x.to_bits(),
                s.p1.y.to_bits(),
                s.p2.x.to_bits(),
                s.p2.y.to_bits(),
                s.p3.x.to_bits(),
                s.p3.y.to_bits(),
                s.kind,
                s.pad0,
                s.pad1,
                s.pad2,
            ];
            for pair in words.chunks_exact(2) {
                hash = mix_word(hash, u64::from(pair[0]) | (u64::from(pair[1]) << 32));
            }
        }
    }
    hash = mix_word(hash, p.segment_count);
    hash = mix_word(hash, p.boolean_node_count);
    for i in 0..p.boolean_node_count as usize {
        let node = nodes[p.boolean_node_offset as usize + i];
        let fields = [
            node.segment_count as u32,
            (node.segment_count >> 32) as u32,
            node.min_x.to_bits(),
            node.min_y.to_bits(),
            node.max_x.to_bits(),
            node.max_y.to_bits(),
            node.fill_rule,
            node.kind,
            node.reserved0,
            node.reserved1,
        ];
        for pair in fields.chunks_exact(2) {
            hash = mix_word(hash, u64::from(pair[0]) | (u64::from(pair[1]) << 32));
        }
        let ns = node.segment_offset as usize;
        let ne = ns + node.segment_count as usize;
        if let Some(slice) = segments.get(ns..ne) {
            for s in slice {
                hash = hash_bytes(
                    hash,
                    &[
                        s.p0.x.to_bits().to_le_bytes(),
                        s.p0.y.to_bits().to_le_bytes(),
                        s.p1.x.to_bits().to_le_bytes(),
                        s.p1.y.to_bits().to_le_bytes(),
                        s.p2.x.to_bits().to_le_bytes(),
                        s.p2.y.to_bits().to_le_bytes(),
                        s.p3.x.to_bits().to_le_bytes(),
                        s.p3.y.to_bits().to_le_bytes(),
                        s.kind.to_le_bytes(),
                        s.pad0.to_le_bytes(),
                        s.pad1.to_le_bytes(),
                        s.pad2.to_le_bytes(),
                    ]
                    .concat(),
                );
            }
        }
    }
    hash
}

fn segment_eq(a: &wire::PathSegment, b: &wire::PathSegment) -> bool {
    a.kind == b.kind
        && a.pad0 == b.pad0
        && a.pad1 == b.pad1
        && a.pad2 == b.pad2
        && a.p0.x.to_bits() == b.p0.x.to_bits()
        && a.p0.y.to_bits() == b.p0.y.to_bits()
        && a.p1.x.to_bits() == b.p1.x.to_bits()
        && a.p1.y.to_bits() == b.p1.y.to_bits()
        && a.p2.x.to_bits() == b.p2.x.to_bits()
        && a.p2.y.to_bits() == b.p2.y.to_bits()
        && a.p3.x.to_bits() == b.p3.x.to_bits()
        && a.p3.y.to_bits() == b.p3.y.to_bits()
}

pub(super) fn path_content_eq(
    a: &wire::PathFill,
    a_bits: [u32; 9],
    b: &wire::PathFill,
    b_bits: [u32; 9],
    segments: &[wire::PathSegment],
    nodes: &[wire::PathBooleanNode],
) -> bool {
    if a_bits != b_bits
        || a.segment_count != b.segment_count
        || a.boolean_node_count != b.boolean_node_count
    {
        return false;
    }
    if a.segment_offset == b.segment_offset && a.boolean_node_offset == b.boolean_node_offset {
        return true;
    }
    let sa = a.segment_offset as usize;
    let sb = b.segment_offset as usize;
    let sc = a.segment_count as usize;
    if !(0..sc).all(|i| segment_eq(&segments[sa + i], &segments[sb + i])) {
        return false;
    }
    for i in 0..a.boolean_node_count as usize {
        let na = nodes[a.boolean_node_offset as usize + i];
        let nb = nodes[b.boolean_node_offset as usize + i];
        if na.segment_count != nb.segment_count
            || na.min_x.to_bits() != nb.min_x.to_bits()
            || na.min_y.to_bits() != nb.min_y.to_bits()
            || na.max_x.to_bits() != nb.max_x.to_bits()
            || na.max_y.to_bits() != nb.max_y.to_bits()
            || na.fill_rule != nb.fill_rule
            || na.kind != nb.kind
            || na.reserved0 != nb.reserved0
            || na.reserved1 != nb.reserved1
        {
            return false;
        }
        let nsa = na.segment_offset as usize;
        let nsb = nb.segment_offset as usize;
        let nsc = na.segment_count as usize;
        if !(0..nsc).all(|j| segment_eq(&segments[nsa + j], &segments[nsb + j])) {
            return false;
        }
    }
    true
}

impl NativePathPage {
    /// Compile original path fills, clips and source placement into one admitted page.
    pub fn compile(
        scene: Arc<NativeScene>,
        frames: &[NativeCommandFrame],
        materials: &NativeBrushPage,
    ) -> Result<Self, Error> {
        if !Arc::ptr_eq(&scene, materials.scene()) {
            return Err(Error::InvalidInput);
        }
        let resource_count = scene.envelope().header().resource_count as usize;
        let mut shared_resource_segment_start = allocate(resource_count)?;
        shared_resource_segment_start.resize(resource_count, usize::MAX);
        let mut budgeted_tiles: HashMap<u64, Vec<(usize, [u32; 9])>> = HashMap::new();
        let (mut paths, mut segments, mut nodes, mut source_frames, mut brush_indices, mut draws) = (
            Vec::new(),
            Vec::new(),
            Vec::new(),
            Vec::new(),
            Vec::new(),
            Vec::new(),
        );
        let mut metrics = NativePathPageMetrics::default();
        let mut last = None;
        for frame in frames {
            if !Arc::ptr_eq(&scene, &frame.scene)
                || last.is_some_and(|previous| frame.command_index <= previous)
            {
                return Err(Error::InvalidInput);
            }
            last = Some(frame.command_index);
            let command = frame.command();
            if !matches!(
                command.record.kind,
                SCENE_COMMAND_DRAW_PATH | SCENE_COMMAND_DRAW_SOURCE_PATH
            ) {
                return Err(Error::InvalidInput);
            }
            let resource = scene
                .envelope()
                .resource(command.record.resource_index)
                .ok_or(Error::InvalidInput)?;
            if resource.record.kind != SCENE_RESOURCE_PATH_BATCH {
                return Err(Error::InvalidInput);
            }
            let (path_count, segment_count, node_count) =
                counts(resource.payload, resource.auxiliary)?;
            if path_count > 1 << 20
                || segment_count > 1 << 24
                || node_count > 1 << 22
                || path_count > u32::MAX as usize / 6
            {
                return Err(Error::InvalidInput);
            }
            let cursor = NativeStateCursor::new(scene.clone(), frame.source_state_dpi());
            let per_point = cursor.has_per_point_guidelines(&frame.source_state)?;
            if per_point && node_count != 0 {
                return Err(Error::UnsupportedExecution);
            }
            let mut source_frame = NativeSourcePathFrame::default();
            if command.record.kind == SCENE_COMMAND_DRAW_SOURCE_PATH {
                let captured = command
                    .payload
                    .len()
                    .checked_sub(wire::SourceCoverageFrame::WIRE_SIZE)
                    .and_then(|i| wire::SourceCoverageFrame::read(&command.payload[i..]))
                    .ok_or(Error::InvalidInput)?;
                let [x, y] = source_coverage_placement(
                    &captured,
                    &frame.source_state,
                    frame.target,
                    frame.presentation,
                )?;
                source_frame = NativeSourcePathFrame {
                    physical: true,
                    offset_x: x,
                    offset_y: y,
                    dpi_x: captured.dpi_scale_x,
                    dpi_y: captured.dpi_scale_y,
                };
            }
            let (path_start, node_start) = (paths.len(), nodes.len());
            let res_idx = command.record.resource_index as usize;
            let raw_nodes = &resource.auxiliary[segment_count * wire::PathSegment::WIRE_SIZE..];
            let mut local_nodes = allocate(node_count)?;
            for index in 0..node_count {
                local_nodes.push(read::<wire::PathBooleanNode>(raw_nodes, index)?);
            }
            let segment_start =
                if !per_point && shared_resource_segment_start[res_idx] != usize::MAX {
                    shared_resource_segment_start[res_idx]
                } else {
                    let start = segments.len();
                    for index in 0..segment_count {
                        let segment: wire::PathSegment = read(resource.auxiliary, index)?;
                        if !values::segment(&segment, true) {
                            return Err(Error::InvalidInput);
                        }
                        if per_point && segment.kind == PATH_SEGMENT_ARC {
                            return Err(Error::UnsupportedExecution);
                        }
                        push(&mut segments, segment)?;
                    }
                    if !per_point {
                        shared_resource_segment_start[res_idx] = start;
                    }
                    start
                };
            for original in &local_nodes {
                let mut node = *original;
                if matches!(node.kind, PATH_BOOLEAN_LEAF | PATH_BOOLEAN_WINDING_LEAF) {
                    node.segment_offset = node
                        .segment_offset
                        .checked_add(segment_start as u64)
                        .ok_or(Error::Capacity)?;
                }
                push(&mut nodes, node)?;
            }
            let mut per_point_end = 0u64;
            for index in 0..path_count {
                let mut path: wire::PathFill = read(resource.payload, index)?;
                let brush = materials.draw_brush(frame.command_index, count_u32(index)?)?;
                // Keep original preflight arithmetic independent of the subsequent
                // per-point deformation and explicit physical-source substitution.
                let mut admitted = path;
                if let Some((_, brush)) = brush {
                    if !source_frame.physical {
                        execution::apply_path_transform(&mut admitted, &frame.state);
                    }
                    material(&mut admitted, brush);
                } else {
                    execution::apply_path_state(&mut admitted, &frame.state);
                }
                let mut coverage = values::path(&admitted, segment_count as u64, &local_nodes)
                    .ok_or(Error::InvalidInput)?;
                if per_point {
                    if path.segment_offset < per_point_end {
                        return Err(Error::UnsupportedExecution);
                    }
                    per_point_end = path.segment_offset + path.segment_count;
                }
                if source_frame.physical {
                    path.transform = wire::Affine2d {
                        m31: source_frame.offset_x,
                        m32: source_frame.offset_y,
                        ..identity()
                    };
                    material(&mut path, brush.ok_or(Error::InvalidInput)?.1);
                } else if let Some((_, brush)) = brush {
                    if !per_point {
                        execution::apply_path_transform(&mut path, &frame.state);
                    }
                    material(&mut path, brush);
                } else if !per_point {
                    execution::apply_path_state(&mut path, &frame.state);
                } else {
                    path.color.a *= frame.state.opacity;
                }
                if per_point {
                    let transform =
                        execution::compose_affine(path.transform, frame.source_state.transform);
                    let mut min = [f32::INFINITY; 2];
                    let mut max = [f32::NEG_INFINITY; 2];
                    let mut deform = |point: &mut wire::Point| -> Result<(), Error> {
                        *point = execution::transform_point(transform, *point);
                        cursor.snap_draw_point(&frame.source_state, point)?;
                        *point = execution::localize_point(
                            *point,
                            frame.target,
                            frame.presentation,
                            frame.dpi_scale,
                        );
                        min[0] = min[0].min(point.x);
                        min[1] = min[1].min(point.y);
                        max[0] = max[0].max(point.x);
                        max[1] = max[1].max(point.y);
                        Ok(())
                    };
                    let first = segment_start + path.segment_offset as usize;
                    let end = first + path.segment_count as usize;
                    for segment in &mut segments[first..end] {
                        deform(&mut segment.p0)?;
                        deform(&mut segment.p1)?;
                        if matches!(segment.kind, PATH_SEGMENT_QUADRATIC | PATH_SEGMENT_CUBIC) {
                            deform(&mut segment.p2)?;
                        }
                        if segment.kind == PATH_SEGMENT_CUBIC {
                            deform(&mut segment.p3)?;
                        }
                    }
                    path.min_x = min[0];
                    path.min_y = min[1];
                    path.max_x = if max[0] == min[0] {
                        min[0].next_up()
                    } else {
                        max[0]
                    };
                    path.max_y = if max[1] == min[1] {
                        min[1].next_up()
                    } else {
                        max[1]
                    };
                    path.transform = identity();
                }
                path.segment_offset = path
                    .segment_offset
                    .checked_add(segment_start as u64)
                    .ok_or(Error::Capacity)?;
                if path.boolean_node_count != 0 {
                    path.boolean_node_offset = path
                        .boolean_node_offset
                        .checked_add(node_start as u64)
                        .ok_or(Error::Capacity)?;
                }
                if !per_point {
                    let t = admitted.transform;
                    if let Ok([max_scale, _]) =
                        Affine([t.m11, t.m12, t.m21, t.m22, t.m31, t.m32]).scales()
                    {
                        let raw_scale = if source_frame.physical {
                            1.0
                        } else {
                            max_scale * frame.dpi_scale
                        };
                        if raw_scale.is_finite() && raw_scale > 0.0 {
                            let nearest_16 = (raw_scale * 16.0).round() * (1.0 / 16.0);
                            let raster_scale = if !source_frame.physical
                                && nearest_16 > 0.0
                                && (raw_scale - nearest_16).abs() <= 1.0e-4
                            {
                                nearest_16
                            } else {
                                raw_scale
                            };
                            let (sub_x, sub_y) = if source_frame.physical {
                                (0.0, 0.0)
                            } else {
                                (
                                    quantize_native_phase(t.m31 * frame.dpi_scale),
                                    quantize_native_phase(t.m32 * frame.dpi_scale),
                                )
                            };
                            let bits = [
                                path.min_x.to_bits(),
                                path.min_y.to_bits(),
                                path.max_x.to_bits(),
                                path.max_y.to_bits(),
                                raster_scale.to_bits(),
                                sub_x.to_bits(),
                                sub_y.to_bits(),
                                path.fill_rule,
                                path.sample_grid,
                            ];
                            let h = content_hash(&path, bits, &segments, &nodes);
                            let duplicate = budgeted_tiles.get(&h).is_some_and(|bucket| {
                                bucket.iter().any(|&(prev_idx, prev_bits)| {
                                    path_content_eq(
                                        &paths[prev_idx],
                                        prev_bits,
                                        &path,
                                        bits,
                                        &segments,
                                        &nodes,
                                    )
                                })
                            });
                            if duplicate {
                                coverage = 0;
                            } else {
                                budgeted_tiles.try_reserve(1).map_err(|_| Error::Capacity)?;
                                let entry = budgeted_tiles.entry(h).or_default();
                                push(entry, (paths.len(), bits))?;
                            }
                        }
                    }
                }
                metrics.coverage_bytes = metrics
                    .coverage_bytes
                    .checked_add(coverage)
                    .filter(|v| *v <= 256 * 1024 * 1024)
                    .ok_or(Error::Capacity)?;
                push(&mut paths, path)?;
                push(&mut source_frames, source_frame)?;
                push(&mut brush_indices, brush.map_or(0, |v| v.0))?;
            }
            push(
                &mut draws,
                NativePathDrawRange {
                    command_index: frame.command_index,
                    draw: NativePathDraw {
                        first_index: count_u32(path_start.checked_mul(6).ok_or(Error::Capacity)?)?,
                        index_count: count_u32(path_count * 6)?,
                    },
                },
            )?;
        }
        metrics.draw_count = draws.len() as u64;
        metrics.path_count = paths.len() as u64;
        metrics.segment_count = segments.len() as u64;
        metrics.boolean_node_count = nodes.len() as u64;
        metrics.vertex_bytes = metrics
            .path_count
            .checked_mul(4 * 56)
            .filter(|v| *v <= 256 * 1024 * 1024)
            .ok_or(Error::Capacity)?;
        metrics.index_bytes = metrics
            .path_count
            .checked_mul(6 * 4)
            .filter(|v| *v <= 64 * 1024 * 1024)
            .ok_or(Error::Capacity)?;
        let mut retained = allocate(frames.len())?;
        retained.extend_from_slice(frames);
        Ok(Self {
            scene,
            frames: retained.into(),
            materials: materials.clone(),
            paths: paths.into(),
            segments: segments.into(),
            nodes: nodes.into(),
            source_frames: source_frames.into(),
            brush_indices: brush_indices.into(),
            draws: draws.into(),
            metrics,
        })
    }
}
pub(crate) fn counts(payload: &[u8], auxiliary: &[u8]) -> Result<(usize, usize, usize), Error> {
    if payload.is_empty() || !payload.len().is_multiple_of(wire::PathFill::WIRE_SIZE) {
        return Err(Error::InvalidInput);
    }
    let count = payload.len() / wire::PathFill::WIRE_SIZE;
    let (mut segments, mut nodes) = (0u64, 0u64);
    for index in 0..count {
        let path: wire::PathFill = read(payload, index)?;
        if path.segment_offset > segments
            || (path.boolean_node_count != 0 && path.boolean_node_offset != nodes)
        {
            return Err(Error::InvalidInput);
        }
        segments = segments.max(
            path.segment_offset
                .checked_add(path.segment_count)
                .ok_or(Error::InvalidInput)?,
        );
        nodes = nodes
            .checked_add(path.boolean_node_count)
            .ok_or(Error::InvalidInput)?;
    }
    let bytes = segments
        .checked_mul(wire::PathSegment::WIRE_SIZE as u64)
        .and_then(|n| {
            nodes
                .checked_mul(wire::PathBooleanNode::WIRE_SIZE as u64)
                .and_then(|m| n.checked_add(m))
        })
        .ok_or(Error::InvalidInput)?;
    if bytes != auxiliary.len() as u64 {
        return Err(Error::InvalidInput);
    }
    Ok((
        count,
        usize::try_from(segments).map_err(|_| Error::Capacity)?,
        usize::try_from(nodes).map_err(|_| Error::Capacity)?,
    ))
}
