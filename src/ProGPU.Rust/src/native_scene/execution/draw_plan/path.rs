use super::*;
use crate::{geometry::Affine, path::quantize_native_phase};
use engine_resources::path::{material, resource_counts, source_coverage_placement};
use std::collections::HashMap;

pub(crate) fn compute_path_raster_scale(
    raw_raster_scale: f32,
    physical: bool,
    browser_memory_profile: bool,
) -> f32 {
    let mut raster_scale = raw_raster_scale;
    if !physical {
        let nearest_16 = (raw_raster_scale * 16.0).round() * (1.0 / 16.0);
        if nearest_16 > 0.0 && (raw_raster_scale - nearest_16).abs() <= 1.0e-4 {
            raster_scale = nearest_16;
        } else if browser_memory_profile {
            let step = (raw_raster_scale.log2() * 8.0).ceil() * 0.125;
            let quantized = step.exp2();
            if quantized.is_finite() && quantized >= raw_raster_scale {
                raster_scale = quantized;
            }
        }
    }
    raster_scale
}

pub(crate) fn path_raster_bits(
    p: &wire::PathFill,
    raster_scale: f32,
    subpixel_x: f32,
    subpixel_y: f32,
) -> [u32; 9] {
    [
        p.min_x.to_bits(),
        p.min_y.to_bits(),
        p.max_x.to_bits(),
        p.max_y.to_bits(),
        raster_scale.to_bits(),
        subpixel_x.to_bits(),
        subpixel_y.to_bits(),
        p.fill_rule,
        p.sample_grid,
    ]
}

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

fn compute_geometry_hash(p: &wire::PathFill, seg_bytes: &[u8], node_bytes: &[u8]) -> u64 {
    let mut hash = 0x9E37_79B9_7F4A_7C15u64;
    let seg_start = p.segment_offset as usize * wire::PathSegment::WIRE_SIZE;
    let seg_len = p.segment_count as usize * wire::PathSegment::WIRE_SIZE;
    if let Some(slice) = seg_bytes.get(seg_start..seg_start + seg_len) {
        hash = hash_bytes(hash, slice);
    }
    hash = mix_word(hash, p.segment_count);
    hash = mix_word(hash, p.boolean_node_count);
    for i in 0..p.boolean_node_count as usize {
        let n_off = (p.boolean_node_offset as usize + i) * wire::PathBooleanNode::WIRE_SIZE;
        if let Some(node) = node_bytes
            .get(n_off..)
            .and_then(wire::PathBooleanNode::read)
        {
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
            let n_seg_start = node.segment_offset as usize * wire::PathSegment::WIRE_SIZE;
            let n_seg_len = node.segment_count as usize * wire::PathSegment::WIRE_SIZE;
            if let Some(slice) = seg_bytes.get(n_seg_start..n_seg_start + n_seg_len) {
                hash = hash_bytes(hash, slice);
            }
        }
    }
    if hash == 0 { 1 } else { hash }
}

#[derive(Clone, Copy)]
struct TileRef {
    bits: [u32; 9],
    resource_index: u32,
    segment_offset: u64,
    segment_count: u64,
    boolean_node_offset: u64,
    boolean_node_count: u64,
}

#[derive(Default)]
pub(super) struct PreflightPathTileTable {
    buckets: HashMap<u64, Vec<TileRef>>,
}

impl PreflightPathTileTable {
    fn entries_equal(scene: &NativeScene, a: TileRef, b: TileRef) -> bool {
        if a.bits != b.bits
            || a.segment_count != b.segment_count
            || a.boolean_node_count != b.boolean_node_count
        {
            return false;
        }
        if a.resource_index == b.resource_index
            && a.segment_offset == b.segment_offset
            && a.boolean_node_offset == b.boolean_node_offset
        {
            return true;
        }
        let Some(ra) = scene.envelope().resource(a.resource_index) else {
            return false;
        };
        let Some(rb) = scene.envelope().resource(b.resource_index) else {
            return false;
        };
        let Ok((_, segs_a, _)) = resource_counts(ra.payload, ra.auxiliary) else {
            return false;
        };
        let Ok((_, segs_b, _)) = resource_counts(rb.payload, rb.auxiliary) else {
            return false;
        };
        let seg_bytes_a = &ra.auxiliary[..segs_a * wire::PathSegment::WIRE_SIZE];
        let seg_bytes_b = &rb.auxiliary[..segs_b * wire::PathSegment::WIRE_SIZE];
        let sa = a.segment_offset as usize * wire::PathSegment::WIRE_SIZE;
        let sb = b.segment_offset as usize * wire::PathSegment::WIRE_SIZE;
        let slen = a.segment_count as usize * wire::PathSegment::WIRE_SIZE;
        if seg_bytes_a.get(sa..sa + slen) != seg_bytes_b.get(sb..sb + slen) {
            return false;
        }
        if a.boolean_node_count == 0 {
            return true;
        }
        let nodes_a = &ra.auxiliary[segs_a * wire::PathSegment::WIRE_SIZE..];
        let nodes_b = &rb.auxiliary[segs_b * wire::PathSegment::WIRE_SIZE..];
        for i in 0..a.boolean_node_count as usize {
            let oa = (a.boolean_node_offset as usize + i) * wire::PathBooleanNode::WIRE_SIZE;
            let ob = (b.boolean_node_offset as usize + i) * wire::PathBooleanNode::WIRE_SIZE;
            let (Some(na), Some(nb)) = (
                nodes_a.get(oa..).and_then(wire::PathBooleanNode::read),
                nodes_b.get(ob..).and_then(wire::PathBooleanNode::read),
            ) else {
                return false;
            };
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
            let nsa = na.segment_offset as usize * wire::PathSegment::WIRE_SIZE;
            let nsb = nb.segment_offset as usize * wire::PathSegment::WIRE_SIZE;
            let nlen = na.segment_count as usize * wire::PathSegment::WIRE_SIZE;
            if seg_bytes_a.get(nsa..nsa + nlen) != seg_bytes_b.get(nsb..nsb + nlen) {
                return false;
            }
        }
        true
    }

    #[allow(clippy::too_many_arguments)]
    pub(super) fn try_insert(
        &mut self,
        scene: &NativeScene,
        resource_index: u32,
        bits: [u32; 9],
        p: &wire::PathFill,
        seg_bytes: &[u8],
        node_bytes: &[u8],
        cached_geom_hash: Option<&mut u64>,
    ) -> Result<bool, Error> {
        let geom_hash = match cached_geom_hash {
            Some(slot) if *slot != 0 => *slot,
            Some(slot) => {
                let h = compute_geometry_hash(p, seg_bytes, node_bytes);
                *slot = h;
                h
            }
            None => compute_geometry_hash(p, seg_bytes, node_bytes),
        };
        let mut hash = geom_hash;
        for chunk in bits.chunks(2) {
            let word = if chunk.len() == 2 {
                u64::from(chunk[0]) | (u64::from(chunk[1]) << 32)
            } else {
                u64::from(chunk[0])
            };
            hash = mix_word(hash, word);
        }
        let candidate = TileRef {
            bits,
            resource_index,
            segment_offset: p.segment_offset,
            segment_count: p.segment_count,
            boolean_node_offset: p.boolean_node_offset,
            boolean_node_count: p.boolean_node_count,
        };
        if let Some(bucket) = self.buckets.get(&hash)
            && bucket
                .iter()
                .any(|&existing| Self::entries_equal(scene, existing, candidate))
        {
            return Ok(false);
        }
        self.buckets.try_reserve(1).map_err(|_| Error::Capacity)?;
        let bucket = self.buckets.entry(hash).or_default();
        push(bucket, candidate)?;
        Ok(true)
    }
}

#[allow(clippy::too_many_arguments)]
pub(super) fn preflight(
    frame: &NativeCommandFrame,
    materials: &NativeBrushPage,
    per_point: bool,
    engine_flags: u32,
    path_resources: &mut [u8],
    path_resource_geom_hash: &mut [u64],
    path_tiles: &mut PreflightPathTileTable,
    cost: &mut NativeDrawCommandCost,
    metrics: &mut NativeDrawPlanMetrics,
) -> Result<(), Error> {
    let command = frame.command();
    let res_idx = command.record.resource_index as usize;
    let resource = frame
        .scene
        .envelope()
        .resource(command.record.resource_index)
        .ok_or(Error::InvalidInput)?;
    let source = command.record.kind == SCENE_COMMAND_DRAW_SOURCE_PATH;
    if source {
        let at = command
            .payload
            .len()
            .checked_sub(wire::SourceCoverageFrame::WIRE_SIZE)
            .ok_or(Error::InvalidInput)?;
        let captured =
            wire::SourceCoverageFrame::read(&command.payload[at..]).ok_or(Error::InvalidInput)?;
        source_coverage_placement(
            &captured,
            &frame.source_state,
            frame.target,
            frame.presentation,
        )?;
    }
    let (paths, segments, nodes) = resource_counts(resource.payload, resource.auxiliary)?;
    if paths > 1 << 20 || segments > 1 << 24 || nodes > 1 << 22 || paths > u32::MAX as usize / 6 {
        return Err(Error::InvalidInput);
    }
    if per_point && nodes != 0 {
        return Err(Error::UnsupportedExecution);
    }
    let seg_bytes = &resource.auxiliary[..segments * wire::PathSegment::WIRE_SIZE];
    let raw_nodes = &resource.auxiliary[segments * wire::PathSegment::WIRE_SIZE..];
    cost.vertex_bytes = paths as u64 * 4 * 56;
    cost.index_bytes = paths as u64 * 6 * 4;
    let first_resource = path_resources[res_idx] & 1 == 0;
    let mut has_arc = path_resources[res_idx] & 2 != 0;
    if first_resource {
        for i in 0..segments {
            let s: wire::PathSegment = read(resource.auxiliary, i)?;
            if !values::segment(&s, true) {
                return Err(Error::InvalidInput);
            }
            if s.kind == PATH_SEGMENT_ARC {
                has_arc = true;
            }
        }
        path_resources[res_idx] |= 1 | if has_arc { 2 } else { 0 };
    }
    if per_point && has_arc {
        return Err(Error::UnsupportedExecution);
    }
    let browser_profile = (engine_flags & ENGINE_MEMORY_PROFILE_BROWSER) != 0;
    let mut end = 0u64;
    for i in 0..paths {
        let mut p: wire::PathFill = read(resource.payload, i)?;
        if let Some((_, brush)) = materials.draw_brush(frame.command_index, i as u32)? {
            if !source {
                apply_path_transform(&mut p, &frame.state);
            }
            material(&mut p, brush);
        } else {
            apply_path_state(&mut p, &frame.state);
        }
        let mut bytes = values::path_with(&p, segments as u64, nodes as u64, |index| {
            wire::PathBooleanNode::read(&raw_nodes[index * wire::PathBooleanNode::WIRE_SIZE..])
                .expect("complete admitted original Boolean slot")
        })
        .ok_or(Error::InvalidInput)?;
        if per_point {
            if p.segment_offset < end {
                return Err(Error::UnsupportedExecution);
            }
            end = p.segment_offset + p.segment_count;
        } else {
            let t = p.transform;
            if let Ok([max_scale, _]) = Affine([t.m11, t.m12, t.m21, t.m22, t.m31, t.m32]).scales()
            {
                let raw_scale = if source {
                    1.0
                } else {
                    max_scale * frame.dpi_scale
                };
                if raw_scale.is_finite() && raw_scale > 0.0 {
                    let raster_scale =
                        compute_path_raster_scale(raw_scale, source, browser_profile);
                    let (sub_x, sub_y) = if source {
                        (0.0, 0.0)
                    } else {
                        (
                            quantize_native_phase(t.m31 * frame.dpi_scale),
                            quantize_native_phase(t.m32 * frame.dpi_scale),
                        )
                    };
                    let bits = path_raster_bits(&p, raster_scale, sub_x, sub_y);
                    let cached = if paths == 1 {
                        Some(&mut path_resource_geom_hash[res_idx])
                    } else {
                        None
                    };
                    if !path_tiles.try_insert(
                        &frame.scene,
                        command.record.resource_index,
                        bits,
                        &p,
                        seg_bytes,
                        raw_nodes,
                        cached,
                    )? {
                        bytes = 0;
                    }
                }
            }
        }
        if bytes > MAX_COVERAGE_BYTES - cost.coverage_bytes {
            return Err(Error::Capacity);
        }
        cost.coverage_bytes += bytes;
    }
    metrics.path_draw_count += 1;
    add(&mut metrics.path_count, paths as u64)?;
    if per_point || (path_resources[res_idx] & 4 == 0) {
        add(&mut metrics.path_segment_count, segments as u64)?;
        if !per_point {
            path_resources[res_idx] |= 4;
        }
    }
    add(&mut metrics.path_boolean_node_count, nodes as u64)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::native_scene::{
        NativeScene, NativeSceneBuilder,
        engine_materials::{NativeBrushPage, NativeTextStylePage},
        engine_resources::{NativePathPage, NativePathRasterPage},
        execution::{NativeDrawExecutionPlan, NativeSceneFrame},
        wire,
    };
    use std::sync::Arc;

    fn rect_segments(x: f32, y: f32, w: f32, h: f32) -> [wire::PathSegment; 4] {
        let mk = |x0, y0, x1, y1| wire::PathSegment {
            p0: wire::Point { x: x0, y: y0 },
            p1: wire::Point { x: x1, y: y1 },
            p2: wire::Point::default(),
            p3: wire::Point::default(),
            kind: PATH_SEGMENT_LINE,
            pad0: 0,
            pad1: 0,
            pad2: 0,
        };
        [
            mk(x, y, x + w, y),
            mk(x + w, y, x + w, y + h),
            mk(x + w, y + h, x, y + h),
            mk(x, y + h, x, y),
        ]
    }

    fn clipped_large_path_scene(shared_resource: bool, slice_count: u32) -> Arc<NativeScene> {
        let mut b = NativeSceneBuilder::new(1, 1).expect("builder");
        let brush = b
            .add_solid_brush(
                wire::Color {
                    r: 0.96,
                    g: 0.96,
                    b: 0.96,
                    a: 1.0,
                },
                1.0,
            )
            .expect("brush");
        // Matches 1920x1080 @ 2x DPR NavigationViewContentGrid (~3320x2060 physical -> ~6.9 MB/tile).
        let segs = rect_segments(0.0, 0.0, 1660.0, 1030.0);
        let path = wire::PathFill {
            segment_offset: 0,
            segment_count: segs.len() as u64,
            boolean_node_offset: 0,
            boolean_node_count: 0,
            min_x: 0.0,
            min_y: 0.0,
            max_x: 1660.0,
            max_y: 1030.0,
            color: wire::Color {
                r: 1.0,
                g: 1.0,
                b: 1.0,
                a: 1.0,
            },
            transform: wire::Affine2d {
                m11: 1.0,
                m22: 1.0,
                ..Default::default()
            },
            fill_rule: FILL_RULE_NON_ZERO,
            sample_grid: 4,
        };
        let bounds = wire::ImageRect {
            x: 0.0,
            y: 0.0,
            width: 3320.0,
            height: 2060.0,
        };
        let mut shared_res = None;
        for slice in 0..slice_count {
            let state = wire::State {
                struct_size: wire::State::WIRE_SIZE as u32,
                flags: SCENE_STATE_CLIP_RECT,
                opacity: 1.0,
                reserved: 0,
                clip_rect: wire::ImageRect {
                    x: 0.0,
                    y: (slice as f32) * 18.0,
                    width: 3320.0,
                    height: 16.0,
                },
                transform: wire::Affine2d {
                    m11: 2.0,
                    m22: 2.0,
                    ..Default::default()
                },
                mask_resource_index: SCENE_NO_INDEX,
                guideline_resource_index: SCENE_NO_INDEX,
            };
            let state_idx = b.add_state(state).expect("state");
            if shared_resource {
                if let Some(res) = shared_res {
                    b.draw_path_resource(res, &[brush], bounds, state_idx)
                        .expect("draw_path_resource");
                } else {
                    b.draw_paths(&[path], &segs, &[brush], bounds, state_idx, &[])
                        .expect("draw_paths");
                    shared_res = b.last_path_resource();
                }
            } else {
                b.draw_paths(&[path], &segs, &[brush], bounds, state_idx, &[])
                    .expect("draw_paths");
            }
        }
        let (bytes, _) = b.build().expect("build");
        Arc::new(NativeScene::new(bytes).expect("decode"))
    }

    #[test]
    fn repeated_clipped_large_path_deduplicates_coverage_budget_and_atlas_tile() {
        for shared in [false, true] {
            let scene = clipped_large_path_scene(shared, 100);
            let mut frame = NativeSceneFrame::new([3840, 2160], 1.0);
            frame.scene_id = 1;
            frame.generation = 1;
            let materials = NativeBrushPage::compile(scene.clone(), 1).expect("materials");
            let styles = NativeTextStylePage::compile(scene.clone(), 1).expect("styles");
            let plan = NativeDrawExecutionPlan::compile(
                scene.clone(),
                frame,
                &[],
                &materials,
                &styles,
                0,
                256 * 1024 * 1024,
                1.5,
            )
            .expect("100 clipped slices of one 6.9 MB path must stay within the 256 MiB coverage budget");
            assert_eq!(plan.metrics().path_draw_count, 100);
            assert_eq!(plan.metrics().path_count, 100);
            if shared {
                assert_eq!(plan.metrics().path_segment_count, 4);
            }
            let single_tile_bytes = ((3328u64 + 255) & !255) * 2068;
            assert_eq!(plan.compilation_budget().coverage_bytes, single_tile_bytes);

            let page = Arc::new(
                NativePathPage::compile(scene, plan.path_frames(), &materials)
                    .expect("NativePathPage::compile"),
            );
            assert_eq!(page.metrics().coverage_bytes, single_tile_bytes);
            if shared {
                assert_eq!(page.segments().len(), 4);
            }
            let raster = NativePathRasterPage::compile(page, 4096, false)
                .expect("NativePathRasterPage::compile");
            assert_eq!(raster.rasters().len(), 1);
            assert_eq!(raster.indices().len(), 600);
        }
    }

    #[test]
    fn genuinely_distinct_paths_still_enforce_coverage_budget() {
        let mut b = NativeSceneBuilder::new(2, 1).expect("builder");
        let brush = b
            .add_solid_brush(
                wire::Color {
                    r: 0.2,
                    g: 0.4,
                    b: 0.8,
                    a: 1.0,
                },
                1.0,
            )
            .expect("brush");
        let state = b
            .add_state(wire::State {
                struct_size: wire::State::WIRE_SIZE as u32,
                flags: 0,
                opacity: 1.0,
                reserved: 0,
                clip_rect: wire::ImageRect::default(),
                transform: wire::Affine2d {
                    m11: 2.0,
                    m22: 2.0,
                    ..Default::default()
                },
                mask_resource_index: SCENE_NO_INDEX,
                guideline_resource_index: SCENE_NO_INDEX,
            })
            .expect("state");
        // 40 distinct 3320x2060+i paths => 40 * ~6.9 MB = ~276 MB > 256 MiB.
        for i in 0..40u32 {
            let w = 1660.0 + i as f32;
            let segs = rect_segments(0.0, 0.0, w, 1030.0);
            let path = wire::PathFill {
                segment_offset: 0,
                segment_count: segs.len() as u64,
                boolean_node_offset: 0,
                boolean_node_count: 0,
                min_x: 0.0,
                min_y: 0.0,
                max_x: w,
                max_y: 1030.0,
                color: wire::Color {
                    r: 1.0,
                    g: 1.0,
                    b: 1.0,
                    a: 1.0,
                },
                transform: wire::Affine2d {
                    m11: 1.0,
                    m22: 1.0,
                    ..Default::default()
                },
                fill_rule: FILL_RULE_NON_ZERO,
                sample_grid: 4,
            };
            let bounds = wire::ImageRect {
                x: 0.0,
                y: 0.0,
                width: w * 2.0,
                height: 2060.0,
            };
            b.draw_paths(&[path], &segs, &[brush], bounds, state, &[])
                .expect("draw_paths");
        }
        let (bytes, _) = b.build().expect("build");
        let scene = Arc::new(NativeScene::new(bytes).expect("decode"));
        let mut frame = NativeSceneFrame::new([3840, 2160], 1.0);
        frame.scene_id = 2;
        frame.generation = 1;
        let materials = NativeBrushPage::compile(scene.clone(), 1).expect("materials");
        let styles = NativeTextStylePage::compile(scene.clone(), 1).expect("styles");
        let err = NativeDrawExecutionPlan::compile(
            scene,
            frame,
            &[],
            &materials,
            &styles,
            0,
            256 * 1024 * 1024,
            1.5,
        )
        .expect_err("distinct paths exceeding 256 MiB must still fail closed");
        assert!(matches!(err, Error::Capacity), "unexpected error: {err:?}");
    }
}
