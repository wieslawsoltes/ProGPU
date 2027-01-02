//! DAG validation, pass-fusing optimizer, pooled texture lifetime planner,
//! canonical structural pipeline cache key, and WGSL code generator.

use std::collections::{HashMap, HashSet};
use std::fmt::Write as _;

use super::ir::{
    EffectGraphDefinition, EffectNode, EffectNodeKind, EffectPixelFormat, EffectSamplerMode,
    EffectTransitionKind, EffectUniformBinding, EffectValidationError, MAX_CONVOLVE_ELEMENTS,
    MAX_DEPTH, MAX_DUAL_KAWASE_ITERATIONS, MAX_EXTRA_INPUTS, MAX_NODES, MAX_PASS_INPUTS,
};

/// Texture source kind bound to `@group(0) @binding(2..10)`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum CompiledInputSourceKind {
    /// Primary content texture view.
    Content = 0,
    /// Captured backdrop texture view.
    Backdrop = 1,
    /// External child image texture at `slot_index` (`0..7`).
    ChildImage = 2,
    /// Pooled intermediate texture slot produced by an earlier pass.
    IntermediateSlot = 3,
    /// Planar video luma (Y) plane.
    PlanarLuma = 4,
    /// Planar video interleaved chroma (UV) plane.
    PlanarChroma = 5,
}

/// Binding entry for one sampled texture of a compiled pass.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct CompiledPassInput {
    /// WGSL `@binding(N)` index (`2..=10`).
    pub binding_index: u32,
    /// Logical texture source kind.
    pub source_kind: CompiledInputSourceKind,
    /// Slot index (child image slot or pooled intermediate slot).
    pub slot_index: u32,
}

/// Single compiled fullscreen-triangle WGSL render pass in a [`CompiledEffectGraph`].
#[derive(Debug, Clone, PartialEq)]
pub struct CompiledEffectPass {
    /// Zero-based pass execution order index.
    pub pass_index: usize,
    /// Diagnostic label.
    pub label: String,
    /// Complete valid WGSL shader module (`vs_main` + `fs_main`).
    pub wgsl_source: String,
    /// Uniform buffer byte size (16-byte aligned, >= 32 bytes).
    pub uniform_byte_size: usize,
    /// Initial packed `f32` uniform values (`viewport` vec4 + node parameter vec4s).
    pub initial_uniform_data: Vec<f32>,
    /// Per-node dynamic uniform bindings for zero-rebuild parameter updates.
    pub uniform_bindings: Vec<EffectUniformBinding>,
    /// Filterable sampler mode bound at `@binding(1)`.
    pub sampler_mode: EffectSamplerMode,
    /// Bound input textures (`@binding(2..)`).
    pub inputs: Vec<CompiledPassInput>,
    /// Pooled intermediate texture slot index, or `None` when writing the final render target.
    pub output_slot: Option<u32>,
    /// Resolution right-shift (`0` = full, `1` = 1/2, `2` = 1/4, ...).
    pub downsample_shift: u32,
    /// Required halo inflation radius in pixels.
    pub halo_pixels: u32,
    /// Render target pixel format.
    pub target_format: EffectPixelFormat,
    /// Original IR node IDs fused into this pass.
    pub fused_node_ids: Vec<u32>,
}

/// Compiled, validated, pass-fused multi-pass WGSL effect graph plan.
#[derive(Debug, Clone, PartialEq)]
pub struct CompiledEffectGraph {
    /// Canonical 128-bit structural cache key (hex), strictly independent of dynamic uniform values.
    pub pipeline_cache_key: String,
    /// 64-bit FNV-1a structural hash.
    pub structural_hash: u64,
    /// Ordered render passes to execute in a single command encoder.
    pub passes: Vec<CompiledEffectPass>,
    /// Minimal number of pooled intermediate textures assigned via interval coloring.
    pub intermediate_slot_count: u32,
    /// Maximum halo inflation radius required on input captures.
    pub total_halo_pixels: u32,
    /// Output pixel format.
    pub output_format: EffectPixelFormat,
    /// Topological evaluation order of reachable IR node IDs.
    pub topological_order: Vec<u32>,
}

impl CompiledEffectGraph {
    /// Allocates mutable per-pass `f32` uniform buffers initialized with each pass's defaults.
    #[must_use]
    pub fn create_mutable_uniform_buffers(&self) -> Vec<Vec<f32>> {
        self.passes
            .iter()
            .map(|p| p.initial_uniform_data.clone())
            .collect()
    }

    /// Updates dynamic uniform floats for `node_id` without triggering pipeline recompilation.
    pub fn update_node_uniforms(
        &self,
        pass_buffers: &mut [Vec<f32>],
        node_id: u32,
        values: &[f32],
        float_offset_within_node: usize,
    ) -> bool {
        if pass_buffers.len() != self.passes.len()
            || values.is_empty()
            || !values.iter().all(|v| v.is_finite())
        {
            return false;
        }
        let mut updated = false;
        for (p_idx, pass) in self.passes.iter().enumerate() {
            for binding in &pass.uniform_bindings {
                if binding.node_id != node_id {
                    continue;
                }
                if float_offset_within_node >= binding.float_count {
                    continue;
                }
                let dest = binding.float_offset + float_offset_within_node;
                let avail = binding.float_count - float_offset_within_node;
                let count = values.len().min(avail);
                if dest + count > pass_buffers[p_idx].len() {
                    return false;
                }
                for (i, &val) in values.iter().take(count).enumerate() {
                    pass_buffers[p_idx][dest + i] = val;
                }
                updated = true;
            }
        }
        updated
    }
}

/// Validates an [`EffectGraphDefinition`] against node count, depth, arity, cycle, and value invariants.
#[must_use]
pub fn validate(graph: &EffectGraphDefinition) -> Vec<EffectValidationError> {
    let mut errors = Vec::new();
    if graph.nodes.is_empty() {
        errors.push(EffectValidationError {
            code: "GRAPH_EMPTY",
            node_id: None,
            message: "Effect graph must contain at least one node.".to_string(),
        });
        return errors;
    }
    if graph.nodes.len() > MAX_NODES {
        errors.push(EffectValidationError {
            code: "MAX_NODES_EXCEEDED",
            node_id: None,
            message: format!(
                "Effect graph contains {} nodes, exceeding maximum {}.",
                graph.nodes.len(),
                MAX_NODES
            ),
        });
    }

    let mut by_id: HashMap<u32, &EffectNode> = HashMap::with_capacity(graph.nodes.len());
    for node in &graph.nodes {
        if by_id.insert(node.id, node).is_some() {
            errors.push(EffectValidationError {
                code: "DUPLICATE_NODE_ID",
                node_id: Some(node.id),
                message: format!("Duplicate node id {}.", node.id),
            });
        }
    }

    if !by_id.contains_key(&graph.output_node_id) {
        errors.push(EffectValidationError {
            code: "OUTPUT_NODE_NOT_FOUND",
            node_id: Some(graph.output_node_id),
            message: format!("Output node {} does not exist.", graph.output_node_id),
        });
    }

    for node in &graph.nodes {
        validate_node(node, &by_id, &mut errors);
    }

    if errors.is_empty() {
        validate_acyclic_and_depth(graph, &by_id, &mut errors);
    }

    errors
}

/// Compiles and optimizes an [`EffectGraphDefinition`] into a [`CompiledEffectGraph`].
pub fn compile(
    graph: &EffectGraphDefinition,
) -> Result<CompiledEffectGraph, Vec<EffectValidationError>> {
    let errors = validate(graph);
    if !errors.is_empty() {
        return Err(errors);
    }

    let by_id: HashMap<u32, &EffectNode> = graph.nodes.iter().map(|n| (n.id, n)).collect();
    let mut visited = HashSet::new();
    let mut topo = Vec::new();
    collect_topo(graph.output_node_id, &by_id, &mut visited, &mut topo);

    let node_halo = compute_halo_bounds(graph.output_node_id, &by_id, &topo);
    let total_halo_pixels = node_halo.values().copied().max().unwrap_or(0);
    let materialized = determine_materialized_nodes(graph.output_node_id, &by_id, &topo);

    let mut logical_passes: Vec<LogicalPass> = Vec::new();
    let mut node_to_pass: HashMap<u32, usize> = HashMap::new();

    for &node_id in &topo {
        if !materialized.contains(&node_id) {
            continue;
        }
        let node = by_id[&node_id];
        if node.kind.is_spatial_barrier() {
            emit_spatial_barrier_passes(
                node,
                &by_id,
                &mut node_to_pass,
                &node_halo,
                graph.output_format,
                &mut logical_passes,
            );
        } else {
            emit_fused_pointwise_pass(
                node,
                &by_id,
                &materialized,
                &mut node_to_pass,
                &node_halo,
                graph.output_format,
                &mut logical_passes,
            )?;
        }
    }

    let intermediate_slot_count = assign_pooled_slots(&mut logical_passes);
    let (pipeline_cache_key, structural_hash) = compute_structural_cache_key(
        graph,
        &by_id,
        &topo,
        &logical_passes,
        intermediate_slot_count,
    );

    let mut compiled_passes = Vec::with_capacity(logical_passes.len());
    for (i, lp) in logical_passes.iter().enumerate() {
        let mut inputs = Vec::with_capacity(lp.inputs.len());
        for (k, inp) in lp.inputs.iter().enumerate() {
            if let Some(prod_idx) = inp.producer_pass {
                let slot = logical_passes[prod_idx].assigned_slot.unwrap_or(0);
                inputs.push(CompiledPassInput {
                    binding_index: (2 + k) as u32,
                    source_kind: CompiledInputSourceKind::IntermediateSlot,
                    slot_index: slot,
                });
            } else {
                inputs.push(CompiledPassInput {
                    binding_index: (2 + k) as u32,
                    source_kind: inp.external_kind,
                    slot_index: inp.external_slot,
                });
            }
        }
        compiled_passes.push(CompiledEffectPass {
            pass_index: i,
            label: lp.label.clone(),
            wgsl_source: lp.wgsl_source.clone(),
            uniform_byte_size: lp.uniform_floats.len() * std::mem::size_of::<f32>(),
            initial_uniform_data: lp.uniform_floats.clone(),
            uniform_bindings: lp.uniform_bindings.clone(),
            sampler_mode: lp.sampler_mode,
            inputs,
            output_slot: lp.assigned_slot,
            downsample_shift: lp.downsample_shift,
            halo_pixels: lp.halo_pixels,
            target_format: lp.target_format,
            fused_node_ids: lp.fused_node_ids.clone(),
        });
    }

    Ok(CompiledEffectGraph {
        pipeline_cache_key,
        structural_hash,
        passes: compiled_passes,
        intermediate_slot_count,
        total_halo_pixels,
        output_format: graph.output_format,
        topological_order: topo,
    })
}

fn validate_node(
    node: &EffectNode,
    by_id: &HashMap<u32, &EffectNode>,
    errors: &mut Vec<EffectValidationError>,
) {
    for &inp in &node.inputs {
        if !by_id.contains_key(&inp) {
            errors.push(EffectValidationError {
                code: "INPUT_NOT_FOUND",
                node_id: Some(node.id),
                message: format!("Input node {} does not exist.", inp),
            });
        }
    }

    let finite_colors = node.color.iter().all(|v| v.is_finite())
        && node.secondary_color.iter().all(|v| v.is_finite())
        && node.hdr_max_nits.is_finite()
        && node.paper_white_nits.is_finite()
        && node.parameters.iter().all(|v| v.is_finite());
    if !finite_colors {
        errors.push(EffectValidationError {
            code: "NON_FINITE_PARAM",
            node_id: Some(node.id),
            message: "All float parameters must be finite.".to_string(),
        });
    }

    let expect_arity = |min: usize, max: usize, errs: &mut Vec<EffectValidationError>| {
        if node.inputs.len() < min || node.inputs.len() > max {
            errs.push(EffectValidationError {
                code: "INVALID_ARITY",
                node_id: Some(node.id),
                message: format!(
                    "Node {} ({:?}) expects {}..={} inputs, got {}.",
                    node.id,
                    node.kind,
                    min,
                    max,
                    node.inputs.len()
                ),
            });
        }
    };

    match node.kind {
        EffectNodeKind::Content
        | EffectNodeKind::Backdrop
        | EffectNodeKind::PlanarYuv
        | EffectNodeKind::ColorSource => expect_arity(0, 0, errors),
        EffectNodeKind::Image => {
            expect_arity(0, 0, errors);
            if (node.image_slot as usize) >= MAX_EXTRA_INPUTS {
                errors.push(EffectValidationError {
                    code: "INVALID_IMAGE_SLOT",
                    node_id: Some(node.id),
                    message: format!("Image slot {} out of range 0..7.", node.image_slot),
                });
            }
        }
        EffectNodeKind::ShaderToyGlsl => {
            expect_arity(0, 0, errors);
            if node
                .custom_code
                .as_deref()
                .is_none_or(|s| s.trim().is_empty())
            {
                errors.push(EffectValidationError {
                    code: "MISSING_CODE",
                    node_id: Some(node.id),
                    message: "ShaderToyGlsl requires source code.".to_string(),
                });
            }
        }
        EffectNodeKind::ColorMatrix => {
            expect_arity(1, 1, errors);
            if node.parameters.len() < 20 {
                errors.push(EffectValidationError {
                    code: "INVALID_COLOR_MATRIX",
                    node_id: Some(node.id),
                    message: "ColorMatrix requires 20 floats (5x4).".to_string(),
                });
            }
        }
        EffectNodeKind::Tint
        | EffectNodeKind::Saturation
        | EffectNodeKind::Sepia
        | EffectNodeKind::BrightnessContrast
        | EffectNodeKind::Invert
        | EffectNodeKind::LinearTransfer
        | EffectNodeKind::LuminanceToAlpha
        | EffectNodeKind::Opacity
        | EffectNodeKind::MaterialNoise
        | EffectNodeKind::SceneLighting
        | EffectNodeKind::YuvToRgb
        | EffectNodeKind::PqTonemap => expect_arity(1, 1, errors),
        EffectNodeKind::CustomWgslExpr => {
            expect_arity(1, 1, errors);
            if node
                .custom_code
                .as_deref()
                .is_none_or(|s| s.trim().is_empty())
            {
                errors.push(EffectValidationError {
                    code: "MISSING_CODE",
                    node_id: Some(node.id),
                    message: "CustomWgslExpr requires a WGSL expression.".to_string(),
                });
            }
        }
        EffectNodeKind::CrossFade
        | EffectNodeKind::Blend
        | EffectNodeKind::ArithmeticComposite
        | EffectNodeKind::AlphaMask
        | EffectNodeKind::DisplacementMap => expect_arity(2, 2, errors),
        EffectNodeKind::GaussianBlur | EffectNodeKind::BoxBlur | EffectNodeKind::DropShadow => {
            expect_arity(1, 1, errors);
            if node.parameters.first().copied().unwrap_or(0.0) < 0.0 {
                errors.push(EffectValidationError {
                    code: "NEGATIVE_BLUR",
                    node_id: Some(node.id),
                    message: "Blur radius/sigma must be >= 0.".to_string(),
                });
            }
        }
        EffectNodeKind::DualKawaseBlur => {
            expect_arity(1, 1, errors);
            if node.blur_iterations == 0 || node.blur_iterations > MAX_DUAL_KAWASE_ITERATIONS {
                errors.push(EffectValidationError {
                    code: "INVALID_ITERATIONS",
                    node_id: Some(node.id),
                    message: format!(
                        "DualKawase iterations {} must be in 1..={}.",
                        node.blur_iterations, MAX_DUAL_KAWASE_ITERATIONS
                    ),
                });
            }
            if node.parameters.first().copied().unwrap_or(0.0) < 0.0 {
                errors.push(EffectValidationError {
                    code: "NEGATIVE_BLUR",
                    node_id: Some(node.id),
                    message: "DualKawase radius must be >= 0.".to_string(),
                });
            }
        }
        EffectNodeKind::ConvolveMatrix => {
            expect_arity(1, 1, errors);
            if node.parameters.len() < MAX_CONVOLVE_ELEMENTS {
                errors.push(EffectValidationError {
                    code: "INVALID_KERNEL",
                    node_id: Some(node.id),
                    message: "ConvolveMatrix requires 25 kernel elements.".to_string(),
                });
            }
        }
        EffectNodeKind::LiquidGlassRefraction => expect_arity(1, 1, errors),
        EffectNodeKind::ShaderTransition => {
            expect_arity(2, 3, errors);
            if node.transition_kind == EffectTransitionKind::CustomWgsl
                && node
                    .custom_code
                    .as_deref()
                    .is_none_or(|s| s.trim().is_empty())
            {
                errors.push(EffectValidationError {
                    code: "MISSING_CODE",
                    node_id: Some(node.id),
                    message: "CustomWgsl transition requires WGSL code.".to_string(),
                });
            }
        }
        EffectNodeKind::CustomWgslPass => {
            if (node.extra_texture_count as usize) > MAX_EXTRA_INPUTS {
                errors.push(EffectValidationError {
                    code: "INVALID_EXTRA_TEXTURES",
                    node_id: Some(node.id),
                    message: format!(
                        "Extra texture count {} exceeds {}.",
                        node.extra_texture_count, MAX_EXTRA_INPUTS
                    ),
                });
            }
            expect_arity(1, MAX_PASS_INPUTS, errors);
            if node
                .custom_code
                .as_deref()
                .is_none_or(|s| s.trim().is_empty())
            {
                errors.push(EffectValidationError {
                    code: "MISSING_CODE",
                    node_id: Some(node.id),
                    message: "CustomWgslPass requires WGSL code.".to_string(),
                });
            }
        }
    }
}

fn validate_acyclic_and_depth(
    graph: &EffectGraphDefinition,
    by_id: &HashMap<u32, &EffectNode>,
    errors: &mut Vec<EffectValidationError>,
) {
    let mut state: HashMap<u32, u8> = HashMap::with_capacity(by_id.len());
    let mut depth: HashMap<u32, usize> = HashMap::with_capacity(by_id.len());
    let mut cycle_found = false;

    fn dfs(
        id: u32,
        by_id: &HashMap<u32, &EffectNode>,
        state: &mut HashMap<u32, u8>,
        depth: &mut HashMap<u32, usize>,
        cycle_found: &mut bool,
        errors: &mut Vec<EffectValidationError>,
    ) -> usize {
        if let Some(&s) = state.get(&id) {
            if s == 1 {
                *cycle_found = true;
                errors.push(EffectValidationError {
                    code: "CYCLE_DETECTED",
                    node_id: Some(id),
                    message: format!("Cycle detected involving node {}.", id),
                });
                return 0;
            }
            return depth.get(&id).copied().unwrap_or(0);
        }
        state.insert(id, 1);
        let mut max_child = 0;
        for &inp in &by_id[&id].inputs {
            let d = dfs(inp, by_id, state, depth, cycle_found, errors);
            max_child = max_child.max(d);
        }
        state.insert(id, 2);
        let d = max_child + 1;
        depth.insert(id, d);
        d
    }

    let mut max_depth = 0;
    for node in &graph.nodes {
        let d = dfs(
            node.id,
            by_id,
            &mut state,
            &mut depth,
            &mut cycle_found,
            errors,
        );
        max_depth = max_depth.max(d);
    }

    if !cycle_found && max_depth > MAX_DEPTH {
        errors.push(EffectValidationError {
            code: "MAX_DEPTH_EXCEEDED",
            node_id: Some(graph.output_node_id),
            message: format!("Graph depth {} exceeds maximum {}.", max_depth, MAX_DEPTH),
        });
    }
}

fn collect_topo(
    id: u32,
    by_id: &HashMap<u32, &EffectNode>,
    visited: &mut HashSet<u32>,
    topo: &mut Vec<u32>,
) {
    if !visited.insert(id) {
        return;
    }
    for &inp in &by_id[&id].inputs {
        collect_topo(inp, by_id, visited, topo);
    }
    topo.push(id);
}

fn compute_halo_bounds(
    output_node_id: u32,
    by_id: &HashMap<u32, &EffectNode>,
    topo: &[u32],
) -> HashMap<u32, u32> {
    let mut halo: HashMap<u32, u32> = topo.iter().map(|&id| (id, 0)).collect();
    halo.insert(output_node_id, 0);
    for &id in topo.iter().rev() {
        let node = by_id[&id];
        let self_halo = halo[&id];
        let added = local_halo(node);
        let upstream = self_halo.saturating_add(added);
        for &inp in &node.inputs {
            let entry = halo.entry(inp).or_insert(0);
            if upstream > *entry {
                *entry = upstream;
            }
        }
    }
    halo
}

fn local_halo(node: &EffectNode) -> u32 {
    let p = &node.parameters;
    match node.kind {
        EffectNodeKind::GaussianBlur => {
            (3.0 * p.first().copied().unwrap_or(0.0).max(0.0)).ceil() as u32
        }
        EffectNodeKind::DualKawaseBlur => {
            let r = p.first().copied().unwrap_or(0.0).max(0.0);
            let mult = (1u32 << node.blur_iterations.clamp(1, MAX_DUAL_KAWASE_ITERATIONS)) as f32;
            (r * mult).ceil() as u32
        }
        EffectNodeKind::BoxBlur => p.first().copied().unwrap_or(0.0).max(0.0).ceil() as u32,
        EffectNodeKind::DropShadow => {
            let b = (3.0 * p.first().copied().unwrap_or(0.0).max(0.0)).ceil() as u32;
            let dx = p.get(1).copied().unwrap_or(0.0).abs();
            let dy = p.get(2).copied().unwrap_or(0.0).abs();
            b + dx.max(dy).ceil() as u32
        }
        EffectNodeKind::ConvolveMatrix => 2,
        EffectNodeKind::DisplacementMap => {
            let sx = p.first().copied().unwrap_or(0.0).abs();
            let sy = p.get(1).copied().unwrap_or(0.0).abs();
            sx.max(sy).ceil() as u32
        }
        EffectNodeKind::LiquidGlassRefraction => {
            (p.get(4).copied().unwrap_or(0.5).abs() * 32.0).ceil() as u32
        }
        EffectNodeKind::ShaderTransition
            if node.transition_kind == EffectTransitionKind::BlurCrossFade =>
        {
            p.get(3).copied().unwrap_or(12.0).max(4.0).ceil() as u32
        }
        _ => 0,
    }
}

fn is_direct_texture_source(node: &EffectNode) -> bool {
    matches!(
        node.kind,
        EffectNodeKind::Content | EffectNodeKind::Backdrop | EffectNodeKind::Image
    )
}

fn determine_materialized_nodes(
    output_node_id: u32,
    by_id: &HashMap<u32, &EffectNode>,
    topo: &[u32],
) -> HashSet<u32> {
    let mut materialized = HashSet::new();
    materialized.insert(output_node_id);
    for &id in topo {
        let node = by_id[&id];
        if node.kind.is_spatial_barrier() {
            materialized.insert(id);
            for &inp in &node.inputs {
                if !is_direct_texture_source(by_id[&inp]) {
                    materialized.insert(inp);
                }
            }
        }
    }
    let toy_count = topo
        .iter()
        .filter(|&&id| by_id[&id].kind == EffectNodeKind::ShaderToyGlsl)
        .count();
    if toy_count > 1 {
        for &id in topo {
            if by_id[&id].kind == EffectNodeKind::ShaderToyGlsl {
                materialized.insert(id);
            }
        }
    }
    materialized
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct PassInputRef {
    external_kind: CompiledInputSourceKind,
    external_slot: u32,
    producer_pass: Option<usize>,
}

struct LogicalPass {
    label: String,
    wgsl_source: String,
    uniform_floats: Vec<f32>,
    uniform_bindings: Vec<EffectUniformBinding>,
    sampler_mode: EffectSamplerMode,
    inputs: Vec<PassInputRef>,
    downsample_shift: u32,
    halo_pixels: u32,
    target_format: EffectPixelFormat,
    fused_node_ids: Vec<u32>,
    assigned_slot: Option<u32>,
}

fn resolve_materialized_input(
    node_id: u32,
    by_id: &HashMap<u32, &EffectNode>,
    node_to_pass: &HashMap<u32, usize>,
) -> PassInputRef {
    if let Some(&prod) = node_to_pass.get(&node_id) {
        return PassInputRef {
            external_kind: CompiledInputSourceKind::IntermediateSlot,
            external_slot: 0,
            producer_pass: Some(prod),
        };
    }
    let node = by_id[&node_id];
    match node.kind {
        EffectNodeKind::Content => PassInputRef {
            external_kind: CompiledInputSourceKind::Content,
            external_slot: 0,
            producer_pass: None,
        },
        EffectNodeKind::Backdrop => PassInputRef {
            external_kind: CompiledInputSourceKind::Backdrop,
            external_slot: 0,
            producer_pass: None,
        },
        EffectNodeKind::Image => PassInputRef {
            external_kind: CompiledInputSourceKind::ChildImage,
            external_slot: node.image_slot,
            producer_pass: None,
        },
        _ => PassInputRef {
            external_kind: CompiledInputSourceKind::Content,
            external_slot: 0,
            producer_pass: None,
        },
    }
}

fn add_or_get_texture_input(inputs: &mut Vec<PassInputRef>, candidate: PassInputRef) -> usize {
    if let Some(pos) = inputs.iter().position(|x| x == &candidate) {
        return pos;
    }
    inputs.push(candidate);
    inputs.len() - 1
}

fn pack_uniforms(vecs: &[[f32; 4]]) -> Vec<f32> {
    let mut out = vec![0.0_f32; (1 + vecs.len()) * 4];
    for (i, v) in vecs.iter().enumerate() {
        let o = (1 + i) * 4;
        out[o..o + 4].copy_from_slice(v);
    }
    out
}

fn emit_standard_header(wgsl: &mut String, param_vec4_count: usize, texture_count: usize) {
    let safe_p = param_vec4_count.max(1);
    let safe_t = texture_count.clamp(1, MAX_PASS_INPUTS);
    let _ = writeln!(wgsl, "struct PassUniforms {{");
    let _ = writeln!(wgsl, "    viewport: vec4<f32>,");
    let _ = writeln!(wgsl, "    p: array<vec4<f32>, {safe_p}>,");
    let _ = writeln!(wgsl, "}};");
    let _ = writeln!(
        wgsl,
        "@group(0) @binding(0) var<uniform> u_pass: PassUniforms;"
    );
    let _ = writeln!(wgsl, "@group(0) @binding(1) var u_sampler: sampler;");
    for i in 0..safe_t {
        let _ = writeln!(
            wgsl,
            "@group(0) @binding({}) var u_tex{i}: texture_2d<f32>;",
            2 + i
        );
    }
    wgsl.push_str(
        "\nstruct VsOut {\n    @builtin(position) position: vec4<f32>,\n    @location(0) uv: vec2<f32>,\n};\n\n@vertex\nfn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {\n    let x = select(-1.0, 3.0, vid == 1u);\n    let y = select(-1.0, 3.0, vid == 2u);\n    var out: VsOut;\n    out.position = vec4<f32>(x, y, 0.0, 1.0);\n    out.uv = vec2<f32>(0.5 * x + 0.5, 0.5 - 0.5 * y);\n    return out;\n}\n\n",
    );
}

fn lower_shader_toy_source(node_id: u32, source: &str) -> Result<String, EffectValidationError> {
    let trimmed = source.trim();
    if trimmed.is_empty() {
        return Err(EffectValidationError {
            code: "MISSING_CODE",
            node_id: Some(node_id),
            message: "ShaderToyGlsl requires source code.".to_string(),
        });
    }
    if trimmed.contains("fn mainImage") {
        return Ok(trimmed.to_string());
    }
    #[cfg(feature = "gpu")]
    {
        let program =
            crate::shader_toy::ShaderToyProgram::new(trimmed, "effect_graph").map_err(|err| {
                EffectValidationError {
                    code: "SHADERTOY_TRANSLATION_FAILED",
                    node_id: Some(node_id),
                    message: format!("Failed to translate ShaderToy GLSL: {err}"),
                }
            })?;
        let assembled = program.assemble(true);
        let prefix = format!("{}\n", crate::shaders::SHADER_TOY_HEADER);
        let suffix = format!("\n{}", crate::shaders::SHADER_TOY_PREMULTIPLIED);
        let body = assembled
            .strip_prefix(&prefix)
            .and_then(|s| s.strip_suffix(&suffix))
            .unwrap_or(&assembled)
            .trim();
        if !body.contains("fn mainImage") {
            return Err(EffectValidationError {
                code: "SHADERTOY_TRANSLATION_FAILED",
                node_id: Some(node_id),
                message: "ShaderToy source must define void mainImage(out vec4, in vec2) in GLSL or fn mainImage(vec2<f32>) -> vec4<f32> in WGSL.".to_string(),
            });
        }
        Ok(body.to_string())
    }
    #[cfg(not(feature = "gpu"))]
    {
        Err(EffectValidationError {
            code: "SHADERTOY_UNSUPPORTED",
            node_id: Some(node_id),
            message: "ShaderToy GLSL transpilation requires the 'gpu' crate feature (or provide WGSL fn mainImage).".to_string(),
        })
    }
}

fn emit_fused_pointwise_pass(
    root: &EffectNode,
    by_id: &HashMap<u32, &EffectNode>,
    materialized: &HashSet<u32>,
    node_to_pass: &mut HashMap<u32, usize>,
    node_halo: &HashMap<u32, u32>,
    target_format: EffectPixelFormat,
    logical_passes: &mut Vec<LogicalPass>,
) -> Result<(), Vec<EffectValidationError>> {
    let pass_index = logical_passes.len();
    let mut sub_visited = HashSet::new();
    let mut sub_order = Vec::new();
    fn collect_sub(
        id: u32,
        root_id: u32,
        by_id: &HashMap<u32, &EffectNode>,
        materialized: &HashSet<u32>,
        visited: &mut HashSet<u32>,
        order: &mut Vec<u32>,
    ) {
        if !visited.insert(id) {
            return;
        }
        if id != root_id && materialized.contains(&id) {
            return;
        }
        for &inp in &by_id[&id].inputs {
            collect_sub(inp, root_id, by_id, materialized, visited, order);
        }
        order.push(id);
    }
    collect_sub(
        root.id,
        root.id,
        by_id,
        materialized,
        &mut sub_visited,
        &mut sub_order,
    );
    let sub_set: HashSet<u32> = sub_order.iter().copied().collect();

    let mut planar_to_yuv_rgb = HashSet::new();
    for &id in &sub_order {
        let n = by_id[&id];
        if n.kind == EffectNodeKind::YuvToRgb
            && n.inputs.len() == 1
            && by_id[&n.inputs[0]].kind == EffectNodeKind::PlanarYuv
        {
            planar_to_yuv_rgb.insert(n.inputs[0]);
        }
    }

    let mut pass_inputs: Vec<PassInputRef> = Vec::new();
    let mut uniform_vecs: Vec<[f32; 4]> = Vec::new();
    let mut bindings: Vec<EffectUniformBinding> = Vec::new();
    let mut helpers: HashSet<&'static str> = HashSet::new();
    let mut shadertoy_wgsl: Option<String> = None;
    let mut pass_sampler = EffectSamplerMode::LinearClamp;
    let mut sampler_picked = false;

    let mut alloc_u = |n: &EffectNode, vals: &[[f32; 4]]| -> usize {
        let vec_off = uniform_vecs.len();
        uniform_vecs.extend_from_slice(vals);
        bindings.push(EffectUniformBinding {
            name: n.name.clone(),
            node_id: n.id,
            pass_index,
            vec4_offset: vec_off,
            vec4_count: vals.len(),
            float_offset: 4 + vec_off * 4,
            float_count: vals.len() * 4,
        });
        vec_off
    };

    let mut body = String::new();
    for &id in &sub_order {
        let n = by_id[&id];
        if !sampler_picked
            && matches!(
                n.kind,
                EffectNodeKind::Content
                    | EffectNodeKind::Backdrop
                    | EffectNodeKind::Image
                    | EffectNodeKind::PlanarYuv
            )
        {
            pass_sampler = n.sampler_mode;
            sampler_picked = true;
        }

        let mut resolve_in = |inp_id: u32| -> String {
            if sub_set.contains(&inp_id) {
                format!("v_{inp_id}")
            } else {
                let r = resolve_materialized_input(inp_id, by_id, node_to_pass);
                let idx = add_or_get_texture_input(&mut pass_inputs, r);
                format!("textureSampleLevel(u_tex{idx}, u_sampler, uv, 0.0)")
            }
        };

        match n.kind {
            EffectNodeKind::Content => {
                let t = add_or_get_texture_input(
                    &mut pass_inputs,
                    PassInputRef {
                        external_kind: CompiledInputSourceKind::Content,
                        external_slot: 0,
                        producer_pass: None,
                    },
                );
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = textureSampleLevel(u_tex{t}, u_sampler, uv, 0.0);"
                );
            }
            EffectNodeKind::Backdrop => {
                let t = add_or_get_texture_input(
                    &mut pass_inputs,
                    PassInputRef {
                        external_kind: CompiledInputSourceKind::Backdrop,
                        external_slot: 0,
                        producer_pass: None,
                    },
                );
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = textureSampleLevel(u_tex{t}, u_sampler, uv, 0.0);"
                );
            }
            EffectNodeKind::Image => {
                let t = add_or_get_texture_input(
                    &mut pass_inputs,
                    PassInputRef {
                        external_kind: CompiledInputSourceKind::ChildImage,
                        external_slot: n.image_slot,
                        producer_pass: None,
                    },
                );
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = textureSampleLevel(u_tex{t}, u_sampler, uv, 0.0);"
                );
            }
            EffectNodeKind::PlanarYuv => {
                let yt = add_or_get_texture_input(
                    &mut pass_inputs,
                    PassInputRef {
                        external_kind: CompiledInputSourceKind::PlanarLuma,
                        external_slot: 0,
                        producer_pass: None,
                    },
                );
                let uvt = add_or_get_texture_input(
                    &mut pass_inputs,
                    PassInputRef {
                        external_kind: CompiledInputSourceKind::PlanarChroma,
                        external_slot: 1,
                        producer_pass: None,
                    },
                );
                let u = alloc_u(
                    n,
                    &[
                        [
                            (n.yuv_color_space as u32) as f32,
                            (n.transfer_function as u32) as f32,
                            if n.yuv_full_range { 1.0 } else { 0.0 },
                            if n.flag0 { 1.0 } else { 0.0 },
                        ],
                        [n.paper_white_nits, n.hdr_max_nits, 1.0, 0.0],
                    ],
                );
                let _ = writeln!(
                    body,
                    "    let y_raw_{id}: f32 = textureSampleLevel(u_tex{yt}, u_sampler, uv, 0.0).r;"
                );
                let _ = writeln!(
                    body,
                    "    let uv_raw_{id}: vec2<f32> = textureSampleLevel(u_tex{uvt}, u_sampler, uv, 0.0).rg;"
                );
                if planar_to_yuv_rgb.contains(&id) {
                    let _ = writeln!(
                        body,
                        "    let v_{id}: vec4<f32> = vec4<f32>(y_raw_{id}, uv_raw_{id}.x, uv_raw_{id}.y, 1.0);"
                    );
                } else {
                    helpers.insert("yuv");
                    let _ = writeln!(
                        body,
                        "    let rgb_{id}: vec3<f32> = eg_ycbcr_to_rgb(y_raw_{id}, uv_raw_{id}.x, uv_raw_{id}.y, u32(u_pass.p[{u}].x + 0.5), u32(u_pass.p[{u}].z + 0.5), u32(u_pass.p[{u}].w + 0.5));"
                    );
                    let _ = writeln!(
                        body,
                        "    let v_{id}: vec4<f32> = vec4<f32>(rgb_{id}, 1.0);"
                    );
                }
            }
            EffectNodeKind::ColorSource => {
                let u = alloc_u(n, &[n.color]);
                let _ = writeln!(body, "    let v_{id}: vec4<f32> = u_pass.p[{u}];");
            }
            EffectNodeKind::ShaderToyGlsl => {
                let src = n.custom_code.as_deref().unwrap_or("");
                let lowered = lower_shader_toy_source(n.id, src).map_err(|e| vec![e])?;
                let p = &n.parameters;
                let u = alloc_u(
                    n,
                    &[
                        [
                            p.first().copied().unwrap_or(0.0),
                            p.get(1).copied().unwrap_or(1.0 / 60.0),
                            p.get(2).copied().unwrap_or(0.0),
                            p.get(3).copied().unwrap_or(60.0),
                        ],
                        [
                            p.get(4).copied().unwrap_or(0.0),
                            p.get(5).copied().unwrap_or(0.0),
                            p.get(6).copied().unwrap_or(0.0),
                            p.get(7).copied().unwrap_or(0.0),
                        ],
                    ],
                );
                helpers.insert("shadertoy");
                shadertoy_wgsl = Some(lowered);
                let _ = writeln!(body, "    inputs.iResolution = vec3<f32>(dims, 1.0);");
                let _ = writeln!(body, "    inputs.iTime = u_pass.p[{u}].x;");
                let _ = writeln!(body, "    inputs.iTimeDelta = u_pass.p[{u}].y;");
                let _ = writeln!(body, "    inputs.iFrame = i32(u_pass.p[{u}].z);");
                let _ = writeln!(body, "    inputs.iFrameRate = u_pass.p[{u}].w;");
                let _ = writeln!(body, "    inputs.iMouse = u_pass.p[{}];", u + 1);
                let _ = writeln!(body, "    inputs.iDate = vec4<f32>(0.0);");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = mainImage(vec2<f32>(uv.x * dims.x, (1.0 - uv.y) * dims.y));"
                );
            }
            EffectNodeKind::ColorMatrix => {
                let src = resolve_in(n.inputs[0]);
                let p = &n.parameters;
                let u = alloc_u(
                    n,
                    &[
                        [p[0], p[1], p[2], p[3]],
                        [p[4], p[5], p[6], p[7]],
                        [p[8], p[9], p[10], p[11]],
                        [p[12], p[13], p[14], p[15]],
                        [p[16], p[17], p[18], p[19]],
                    ],
                );
                helpers.insert("color_matrix");
                let premul = if n.flag0 { "true" } else { "false" };
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_color_matrix({src}, u_pass.p[{u}], u_pass.p[{}], u_pass.p[{}], u_pass.p[{}], u_pass.p[{}], {premul});",
                    u + 1,
                    u + 2,
                    u + 3,
                    u + 4
                );
            }
            EffectNodeKind::Tint => {
                let src = resolve_in(n.inputs[0]);
                let amt = n.parameters.first().copied().unwrap_or(1.0);
                let u = alloc_u(n, &[n.color, [amt, 0.0, 0.0, 0.0]]);
                let _ = writeln!(body, "    let tint_in_{id}: vec4<f32> = {src};");
                let _ = writeln!(
                    body,
                    "    let tint_w_{id}: f32 = clamp(u_pass.p[{u}].a * u_pass.p[{}].x, 0.0, 1.0);",
                    u + 1
                );
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = vec4<f32>(mix(tint_in_{id}.rgb, u_pass.p[{u}].rgb * tint_in_{id}.a, tint_w_{id}), tint_in_{id}.a);"
                );
            }
            EffectNodeKind::Saturation => {
                let src = resolve_in(n.inputs[0]);
                let sat = n.parameters.first().copied().unwrap_or(1.0);
                let u = alloc_u(n, &[[sat, 0.0, 0.0, 0.0]]);
                helpers.insert("saturation");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_saturation({src}, u_pass.p[{u}].x);"
                );
            }
            EffectNodeKind::Sepia => {
                let src = resolve_in(n.inputs[0]);
                let amt = n.parameters.first().copied().unwrap_or(1.0);
                let u = alloc_u(n, &[[amt, 0.0, 0.0, 0.0]]);
                helpers.insert("sepia");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_sepia({src}, u_pass.p[{u}].x);"
                );
            }
            EffectNodeKind::BrightnessContrast => {
                let src = resolve_in(n.inputs[0]);
                let br = n.parameters.first().copied().unwrap_or(0.0);
                let ct = n.parameters.get(1).copied().unwrap_or(1.0);
                let u = alloc_u(n, &[[br, ct, 0.0, 0.0]]);
                helpers.insert("brightness_contrast");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_brightness_contrast({src}, u_pass.p[{u}].x, u_pass.p[{u}].y);"
                );
            }
            EffectNodeKind::Invert => {
                let src = resolve_in(n.inputs[0]);
                let amt = n.parameters.first().copied().unwrap_or(1.0);
                let u = alloc_u(n, &[[amt, 0.0, 0.0, 0.0]]);
                helpers.insert("invert");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_invert({src}, u_pass.p[{u}].x);"
                );
            }
            EffectNodeKind::LinearTransfer => {
                let src = resolve_in(n.inputs[0]);
                let u = alloc_u(n, &[n.color, n.secondary_color]);
                helpers.insert("linear_transfer");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_linear_transfer({src}, u_pass.p[{u}], u_pass.p[{}]);",
                    u + 1
                );
            }
            EffectNodeKind::LuminanceToAlpha => {
                let src = resolve_in(n.inputs[0]);
                let _ = writeln!(body, "    let lta_in_{id}: vec4<f32> = {src};");
                let _ = writeln!(
                    body,
                    "    let lta_a_{id}: f32 = clamp(dot(lta_in_{id}.rgb, vec3<f32>(0.2126, 0.7152, 0.0722)), 0.0, 1.0);"
                );
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = vec4<f32>(0.0, 0.0, 0.0, lta_a_{id});"
                );
            }
            EffectNodeKind::Opacity => {
                let src = resolve_in(n.inputs[0]);
                let op = n.parameters.first().copied().unwrap_or(1.0);
                let u = alloc_u(n, &[[op, 0.0, 0.0, 0.0]]);
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = {src} * clamp(u_pass.p[{u}].x, 0.0, 1.0);"
                );
            }
            EffectNodeKind::CrossFade => {
                let a = resolve_in(n.inputs[0]);
                let b = resolve_in(n.inputs[1]);
                let w = n.parameters.first().copied().unwrap_or(0.5);
                let u = alloc_u(n, &[[w, 0.0, 0.0, 0.0]]);
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = mix({a}, {b}, clamp(u_pass.p[{u}].x, 0.0, 1.0));"
                );
            }
            EffectNodeKind::Blend => {
                let dst = resolve_in(n.inputs[0]);
                let src = resolve_in(n.inputs[1]);
                let op = n.parameters.first().copied().unwrap_or(1.0);
                let u = alloc_u(n, &[[op, 0.0, 0.0, 0.0]]);
                helpers.insert("blend");
                let mode = n.blend_mode as u32;
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_blend({dst}, {src}, {mode}u, clamp(u_pass.p[{u}].x, 0.0, 1.0), frag_pos);"
                );
            }
            EffectNodeKind::ArithmeticComposite => {
                let a = resolve_in(n.inputs[0]);
                let b = resolve_in(n.inputs[1]);
                let p = &n.parameters;
                let u = alloc_u(
                    n,
                    &[[
                        p.first().copied().unwrap_or(0.0),
                        p.get(1).copied().unwrap_or(1.0),
                        p.get(2).copied().unwrap_or(1.0),
                        p.get(3).copied().unwrap_or(0.0),
                    ]],
                );
                let _ = writeln!(body, "    let ac_a_{id}: vec4<f32> = {a};");
                let _ = writeln!(body, "    let ac_b_{id}: vec4<f32> = {b};");
                let _ = writeln!(body, "    let ac_k_{id}: vec4<f32> = u_pass.p[{u}];");
                let _ = writeln!(
                    body,
                    "    let ac_raw_{id}: vec4<f32> = ac_k_{id}.x * ac_a_{id} * ac_b_{id} + ac_k_{id}.y * ac_a_{id} + ac_k_{id}.z * ac_b_{id} + vec4<f32>(ac_k_{id}.w);"
                );
                if n.flag0 {
                    let _ = writeln!(
                        body,
                        "    let v_{id}: vec4<f32> = clamp(ac_raw_{id}, vec4<f32>(0.0), vec4<f32>(1.0));"
                    );
                } else {
                    let _ = writeln!(body, "    let v_{id}: vec4<f32> = ac_raw_{id};");
                }
            }
            EffectNodeKind::AlphaMask => {
                let src = resolve_in(n.inputs[0]);
                let mask = resolve_in(n.inputs[1]);
                let _ = writeln!(body, "    let am_m_{id}: f32 = clamp({mask}.a, 0.0, 1.0);");
                if n.flag0 {
                    let _ = writeln!(
                        body,
                        "    let v_{id}: vec4<f32> = {src} * (1.0 - am_m_{id});"
                    );
                } else {
                    let _ = writeln!(body, "    let v_{id}: vec4<f32> = {src} * am_m_{id};");
                }
            }
            EffectNodeKind::MaterialNoise => {
                let src = resolve_in(n.inputs[0]);
                let p = &n.parameters;
                let u = alloc_u(
                    n,
                    &[
                        n.color,
                        [
                            p.first().copied().unwrap_or(0.02),
                            p.get(1).copied().unwrap_or(0.0),
                            p.get(2).copied().unwrap_or(0.0),
                            0.0,
                        ],
                    ],
                );
                helpers.insert("noise");
                let _ = writeln!(body, "    let mn_in_{id}: vec4<f32> = {src};");
                let _ = writeln!(
                    body,
                    "    let mn_op_{id}: f32 = clamp(u_pass.p[{}].x, 0.0, 1.0);",
                    u + 1
                );
                let _ = writeln!(
                    body,
                    "    let mn_val_{id}: f32 = eg_hash_noise(frag_pos + u_pass.p[{}].yz);",
                    u + 1
                );
                let _ = writeln!(
                    body,
                    "    let mn_src_{id}: vec4<f32> = vec4<f32>(u_pass.p[{u}].rgb * mn_val_{id} * mn_op_{id}, mn_op_{id});"
                );
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = mn_src_{id} + mn_in_{id} * (1.0 - mn_src_{id}.a);"
                );
            }
            EffectNodeKind::SceneLighting => {
                let src = resolve_in(n.inputs[0]);
                let p = &n.parameters;
                let u = alloc_u(
                    n,
                    &[
                        n.color,
                        n.secondary_color,
                        [
                            p.first().copied().unwrap_or(0.25),
                            p.get(1).copied().unwrap_or(0.75),
                            p.get(2).copied().unwrap_or(0.35),
                            p.get(3).copied().unwrap_or(24.0),
                        ],
                    ],
                );
                helpers.insert("lighting");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_scene_lighting({src}, u_pass.p[{u}].rgb, u_pass.p[{}].xyz, u_pass.p[{}]);",
                    u + 1,
                    u + 2
                );
            }
            EffectNodeKind::YuvToRgb => {
                let src = resolve_in(n.inputs[0]);
                let is_p010 = n.flag0
                    || (n.inputs.len() == 1
                        && by_id[&n.inputs[0]].kind == EffectNodeKind::PlanarYuv
                        && by_id[&n.inputs[0]].flag0);
                let u = alloc_u(
                    n,
                    &[[
                        (n.yuv_color_space as u32) as f32,
                        if n.yuv_full_range { 1.0 } else { 0.0 },
                        if is_p010 { 1.0 } else { 0.0 },
                        0.0,
                    ]],
                );
                helpers.insert("yuv");
                let _ = writeln!(body, "    let yuv_in_{id}: vec4<f32> = {src};");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = vec4<f32>(eg_ycbcr_to_rgb(yuv_in_{id}.r, yuv_in_{id}.g, yuv_in_{id}.b, u32(u_pass.p[{u}].x + 0.5), u32(u_pass.p[{u}].y + 0.5), u32(u_pass.p[{u}].z + 0.5)), yuv_in_{id}.a);"
                );
            }
            EffectNodeKind::PqTonemap => {
                let src = resolve_in(n.inputs[0]);
                let u = alloc_u(
                    n,
                    &[[
                        n.paper_white_nits,
                        n.hdr_max_nits,
                        if n.flag0 { 1.0 } else { 0.0 },
                        0.0,
                    ]],
                );
                helpers.insert("pq");
                let _ = writeln!(
                    body,
                    "    let v_{id}: vec4<f32> = eg_pq_tonemap({src}, u_pass.p[{u}].x, u_pass.p[{u}].y, u_pass.p[{u}].z > 0.5);"
                );
            }
            EffectNodeKind::CustomWgslExpr => {
                let src = resolve_in(n.inputs[0]);
                let u = alloc_u(n, &[n.color, n.secondary_color]);
                let expr = n.custom_code.as_deref().unwrap_or("src");
                if expr.contains("eg_rounded_rect_coverage") {
                    helpers.insert("rounded_rect");
                }
                let _ = writeln!(body, "    var v_{id}: vec4<f32> = vec4<f32>(0.0);");
                let _ = writeln!(body, "    {{");
                let _ = writeln!(body, "        let src: vec4<f32> = {src};");
                let _ = writeln!(body, "        let p0: vec4<f32> = u_pass.p[{u}];");
                let _ = writeln!(body, "        let p1: vec4<f32> = u_pass.p[{}];", u + 1);
                let _ = writeln!(body, "        v_{id} = ({expr});");
                let _ = writeln!(body, "    }}");
            }
            _ => {}
        }
    }

    if pass_inputs.is_empty() {
        pass_inputs.push(PassInputRef {
            external_kind: CompiledInputSourceKind::Content,
            external_slot: 0,
            producer_pass: None,
        });
    }
    if uniform_vecs.is_empty() {
        uniform_vecs.push([0.0; 4]);
    }

    let mut wgsl = String::new();
    emit_standard_header(&mut wgsl, uniform_vecs.len(), pass_inputs.len());
    emit_helpers(&mut wgsl, &helpers);
    if let Some(st_body) = shadertoy_wgsl {
        wgsl.push_str(&st_body);
        wgsl.push('\n');
    }
    wgsl.push_str("@fragment\nfn fs_main(in: VsOut) -> @location(0) vec4<f32> {\n");
    wgsl.push_str("    let uv: vec2<f32> = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));\n");
    wgsl.push_str("    let dims: vec2<f32> = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));\n");
    wgsl.push_str("    let frag_pos: vec2<f32> = in.position.xy;\n");
    wgsl.push_str(&body);
    let _ = writeln!(wgsl, "    return v_{};", root.id);
    wgsl.push_str("}\n");

    logical_passes.push(LogicalPass {
        label: format!("FusedPass_{pass_index}_{}", root.name),
        wgsl_source: wgsl,
        uniform_floats: pack_uniforms(&uniform_vecs),
        uniform_bindings: bindings,
        sampler_mode: pass_sampler,
        inputs: pass_inputs,
        downsample_shift: 0,
        halo_pixels: node_halo[&root.id],
        target_format,
        fused_node_ids: sub_order,
        assigned_slot: None,
    });
    node_to_pass.insert(root.id, pass_index);
    Ok(())
}

fn emit_spatial_barrier_passes(
    node: &EffectNode,
    by_id: &HashMap<u32, &EffectNode>,
    node_to_pass: &mut HashMap<u32, usize>,
    node_halo: &HashMap<u32, u32>,
    target_format: EffectPixelFormat,
    logical_passes: &mut Vec<LogicalPass>,
) {
    let halo = node_halo[&node.id];
    match node.kind {
        EffectNodeKind::GaussianBlur => {
            let sigma = node.parameters.first().copied().unwrap_or(3.0).max(0.0);
            let input_ref = resolve_materialized_input(node.inputs[0], by_id, node_to_pass);
            let wgsl = build_separable_gaussian_wgsl();

            let pass_h = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("GaussianBlurH_{}", node.name),
                wgsl_source: wgsl.clone(),
                uniform_floats: pack_uniforms(&[[sigma, 1.0, 0.0, 0.0]]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: pass_h,
                    vec4_offset: 0,
                    vec4_count: 1,
                    float_offset: 4,
                    float_count: 1,
                }],
                sampler_mode: node.sampler_mode,
                inputs: vec![input_ref],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });

            let pass_v = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("GaussianBlurV_{}", node.name),
                wgsl_source: wgsl,
                uniform_floats: pack_uniforms(&[[sigma, 0.0, 1.0, 0.0]]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: pass_v,
                    vec4_offset: 0,
                    vec4_count: 1,
                    float_offset: 4,
                    float_count: 1,
                }],
                sampler_mode: node.sampler_mode,
                inputs: vec![PassInputRef {
                    external_kind: CompiledInputSourceKind::IntermediateSlot,
                    external_slot: 0,
                    producer_pass: Some(pass_h),
                }],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, pass_v);
        }
        EffectNodeKind::DualKawaseBlur => {
            let radius = node.parameters.first().copied().unwrap_or(2.0).max(0.5);
            let iters = node.blur_iterations.clamp(1, MAX_DUAL_KAWASE_ITERATIONS);
            let mut current = resolve_materialized_input(node.inputs[0], by_id, node_to_pass);
            let wgsl = build_dual_kawase_wgsl();
            let mut last = 0;

            for level in 1..=iters {
                let idx = logical_passes.len();
                logical_passes.push(LogicalPass {
                    label: format!("DualKawaseDown{level}_{}", node.name),
                    wgsl_source: wgsl.clone(),
                    uniform_floats: pack_uniforms(&[[radius, 0.0, level as f32, 0.0]]),
                    uniform_bindings: vec![EffectUniformBinding {
                        name: node.name.clone(),
                        node_id: node.id,
                        pass_index: idx,
                        vec4_offset: 0,
                        vec4_count: 1,
                        float_offset: 4,
                        float_count: 1,
                    }],
                    sampler_mode: node.sampler_mode,
                    inputs: vec![current],
                    downsample_shift: level,
                    halo_pixels: halo,
                    target_format,
                    fused_node_ids: vec![node.id],
                    assigned_slot: None,
                });
                current = PassInputRef {
                    external_kind: CompiledInputSourceKind::IntermediateSlot,
                    external_slot: 0,
                    producer_pass: Some(idx),
                };
                last = idx;
            }

            for step in 0..iters {
                let dst_shift = iters - 1 - step;
                let idx = logical_passes.len();
                logical_passes.push(LogicalPass {
                    label: format!("DualKawaseUp{dst_shift}_{}", node.name),
                    wgsl_source: wgsl.clone(),
                    uniform_floats: pack_uniforms(&[[radius, 1.0, dst_shift as f32, 0.0]]),
                    uniform_bindings: vec![EffectUniformBinding {
                        name: node.name.clone(),
                        node_id: node.id,
                        pass_index: idx,
                        vec4_offset: 0,
                        vec4_count: 1,
                        float_offset: 4,
                        float_count: 1,
                    }],
                    sampler_mode: node.sampler_mode,
                    inputs: vec![current],
                    downsample_shift: dst_shift,
                    halo_pixels: halo,
                    target_format,
                    fused_node_ids: vec![node.id],
                    assigned_slot: None,
                });
                current = PassInputRef {
                    external_kind: CompiledInputSourceKind::IntermediateSlot,
                    external_slot: 0,
                    producer_pass: Some(idx),
                };
                last = idx;
            }

            node_to_pass.insert(node.id, last);
        }
        EffectNodeKind::BoxBlur => {
            let radius = node.parameters.first().copied().unwrap_or(2.0).max(0.0);
            let input_ref = resolve_materialized_input(node.inputs[0], by_id, node_to_pass);
            let wgsl = build_separable_box_blur_wgsl();

            let pass_h = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("BoxBlurH_{}", node.name),
                wgsl_source: wgsl.clone(),
                uniform_floats: pack_uniforms(&[[radius, 1.0, 0.0, 0.0]]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: pass_h,
                    vec4_offset: 0,
                    vec4_count: 1,
                    float_offset: 4,
                    float_count: 1,
                }],
                sampler_mode: node.sampler_mode,
                inputs: vec![input_ref],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            let pass_v = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("BoxBlurV_{}", node.name),
                wgsl_source: wgsl,
                uniform_floats: pack_uniforms(&[[radius, 0.0, 1.0, 0.0]]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: pass_v,
                    vec4_offset: 0,
                    vec4_count: 1,
                    float_offset: 4,
                    float_count: 1,
                }],
                sampler_mode: node.sampler_mode,
                inputs: vec![PassInputRef {
                    external_kind: CompiledInputSourceKind::IntermediateSlot,
                    external_slot: 0,
                    producer_pass: Some(pass_h),
                }],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, pass_v);
        }
        EffectNodeKind::DropShadow => {
            let sigma = node.parameters.first().copied().unwrap_or(4.0).max(0.0);
            let dx = node.parameters.get(1).copied().unwrap_or(0.0);
            let dy = node.parameters.get(2).copied().unwrap_or(4.0);
            let input_ref = resolve_materialized_input(node.inputs[0], by_id, node_to_pass);
            let blur_wgsl = build_separable_gaussian_wgsl();

            let pass_h = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("DropShadowBlurH_{}", node.name),
                wgsl_source: blur_wgsl.clone(),
                uniform_floats: pack_uniforms(&[[sigma, 1.0, 0.0, 0.0]]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: format!("{}_blur", node.name),
                    node_id: node.id,
                    pass_index: pass_h,
                    vec4_offset: 0,
                    vec4_count: 1,
                    float_offset: 4,
                    float_count: 1,
                }],
                sampler_mode: EffectSamplerMode::LinearClamp,
                inputs: vec![input_ref.clone()],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            let pass_v = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("DropShadowBlurV_{}", node.name),
                wgsl_source: blur_wgsl,
                uniform_floats: pack_uniforms(&[[sigma, 0.0, 1.0, 0.0]]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: format!("{}_blur", node.name),
                    node_id: node.id,
                    pass_index: pass_v,
                    vec4_offset: 0,
                    vec4_count: 1,
                    float_offset: 4,
                    float_count: 1,
                }],
                sampler_mode: EffectSamplerMode::LinearClamp,
                inputs: vec![PassInputRef {
                    external_kind: CompiledInputSourceKind::IntermediateSlot,
                    external_slot: 0,
                    producer_pass: Some(pass_h),
                }],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            let pass_c = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("DropShadowCompose_{}", node.name),
                wgsl_source: build_drop_shadow_compose_wgsl(),
                uniform_floats: pack_uniforms(&[
                    [sigma, 0.0, 0.0, 0.0],
                    node.color,
                    [dx, dy, if node.flag0 { 1.0 } else { 0.0 }, 0.0],
                ]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: pass_c,
                    vec4_offset: 0,
                    vec4_count: 3,
                    float_offset: 4,
                    float_count: 12,
                }],
                sampler_mode: EffectSamplerMode::LinearClamp,
                inputs: vec![
                    input_ref,
                    PassInputRef {
                        external_kind: CompiledInputSourceKind::IntermediateSlot,
                        external_slot: 0,
                        producer_pass: Some(pass_v),
                    },
                ],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, pass_c);
        }
        EffectNodeKind::ConvolveMatrix => {
            let input_ref = resolve_materialized_input(node.inputs[0], by_id, node_to_pass);
            let p = &node.parameters;
            let mut vecs = Vec::with_capacity(8);
            for g in 0..7 {
                let b = g * 4;
                vecs.push([
                    if b < 25 { p[b] } else { 0.0 },
                    if b + 1 < 25 { p[b + 1] } else { 0.0 },
                    if b + 2 < 25 { p[b + 2] } else { 0.0 },
                    if b + 3 < 25 { p[b + 3] } else { 0.0 },
                ]);
            }
            vecs.push([
                p.get(25).copied().unwrap_or(1.0),
                p.get(26).copied().unwrap_or(0.0),
                if node.flag0 { 1.0 } else { 0.0 },
                0.0,
            ]);
            let idx = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("Convolve5x5_{}", node.name),
                wgsl_source: build_convolve_5x5_wgsl(),
                uniform_floats: pack_uniforms(&vecs),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: idx,
                    vec4_offset: 0,
                    vec4_count: vecs.len(),
                    float_offset: 4,
                    float_count: vecs.len() * 4,
                }],
                sampler_mode: node.sampler_mode,
                inputs: vec![input_ref],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, idx);
        }
        EffectNodeKind::DisplacementMap => {
            let content_ref = resolve_materialized_input(node.inputs[0], by_id, node_to_pass);
            let map_ref = resolve_materialized_input(node.inputs[1], by_id, node_to_pass);
            let sx = node.parameters.first().copied().unwrap_or(16.0);
            let sy = node.parameters.get(1).copied().unwrap_or(16.0);
            let idx = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("DisplacementMap_{}", node.name),
                wgsl_source: build_displacement_map_wgsl(),
                uniform_floats: pack_uniforms(&[[sx, sy, 0.0, 0.0]]),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: idx,
                    vec4_offset: 0,
                    vec4_count: 1,
                    float_offset: 4,
                    float_count: 4,
                }],
                sampler_mode: node.sampler_mode,
                inputs: vec![content_ref, map_ref],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, idx);
        }
        EffectNodeKind::LiquidGlassRefraction => {
            let backdrop_ref = resolve_materialized_input(node.inputs[0], by_id, node_to_pass);
            let p = |i: usize, def: f32| node.parameters.get(i).copied().unwrap_or(def);
            let vecs = [
                node.color,
                node.secondary_color,
                [p(0, 20.0), p(1, 20.0), p(2, 20.0), p(3, 20.0)],
                [p(4, 0.65), p(5, 0.22), p(6, 0.85), p(7, 0.90)],
                [
                    p(8, -1.1),
                    p(9, 1.25),
                    p(10, 18.0),
                    p(11, (node.glass_shape_kind as u32) as f32),
                ],
                [
                    p(12, if node.flag0 { 1.0 } else { 0.0 }),
                    p(13, if node.flag1 { 1.0 } else { 0.0 }),
                    p(14, 0.0),
                    p(15, 0.0),
                ],
                [p(16, 0.0), p(17, 0.0), p(18, 0.0), p(19, 0.0)],
                [p(20, 0.0), p(21, 0.0), p(22, 0.0), p(23, 0.0)],
                [p(24, 0.0), p(25, 0.0), p(26, 0.0), p(27, 0.0)],
                [p(28, 14.0), p(29, 1.0), p(30, 18.0), p(31, 1.45)],
            ];
            let idx = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("LiquidGlass_{}", node.name),
                wgsl_source: build_liquid_glass_wgsl(),
                uniform_floats: pack_uniforms(&vecs),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: idx,
                    vec4_offset: 0,
                    vec4_count: vecs.len(),
                    float_offset: 4,
                    float_count: vecs.len() * 4,
                }],
                sampler_mode: node.sampler_mode,
                inputs: vec![backdrop_ref],
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, idx);
        }
        EffectNodeKind::ShaderTransition => {
            let mut inputs = vec![
                resolve_materialized_input(node.inputs[0], by_id, node_to_pass),
                resolve_materialized_input(node.inputs[1], by_id, node_to_pass),
            ];
            let has_mask = node.inputs.len() >= 3;
            if has_mask {
                inputs.push(resolve_materialized_input(
                    node.inputs[2],
                    by_id,
                    node_to_pass,
                ));
            }
            let p = &node.parameters;
            let vecs = [
                [
                    (node.transition_kind as u32) as f32,
                    p.first().copied().unwrap_or(0.0),
                    p.get(1).copied().unwrap_or(0.08),
                    p.get(2).copied().unwrap_or(0.0),
                ],
                [
                    p.get(3).copied().unwrap_or(12.0),
                    p.get(4)
                        .copied()
                        .unwrap_or(if node.flag0 { 1.0 } else { 0.0 }),
                    if has_mask { 1.0 } else { 0.0 },
                    0.0,
                ],
            ];
            let idx = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("Transition_{:?}_{}", node.transition_kind, node.name),
                wgsl_source: build_transition_wgsl(
                    node.transition_kind,
                    has_mask,
                    node.custom_code.as_deref(),
                ),
                uniform_floats: pack_uniforms(&vecs),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: idx,
                    vec4_offset: 0,
                    vec4_count: vecs.len(),
                    float_offset: 4,
                    float_count: vecs.len() * 4,
                }],
                sampler_mode: node.sampler_mode,
                inputs,
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, idx);
        }
        EffectNodeKind::CustomWgslPass => {
            let inputs: Vec<PassInputRef> = node
                .inputs
                .iter()
                .map(|&inp| resolve_materialized_input(inp, by_id, node_to_pass))
                .collect();
            let vec_count = node.parameters.len().div_ceil(4).max(1);
            let mut vecs = Vec::with_capacity(vec_count);
            for v in 0..vec_count {
                let b = v * 4;
                vecs.push([
                    node.parameters.get(b).copied().unwrap_or(0.0),
                    node.parameters.get(b + 1).copied().unwrap_or(0.0),
                    node.parameters.get(b + 2).copied().unwrap_or(0.0),
                    node.parameters.get(b + 3).copied().unwrap_or(0.0),
                ]);
            }
            let code = node.custom_code.as_deref().unwrap_or("");
            let wgsl = if node.flag0 {
                code.to_string()
            } else {
                let mut s = String::new();
                emit_standard_header(&mut s, vec_count, inputs.len());
                s.push_str(code);
                s.push_str("\n@fragment\nfn fs_main(in: VsOut) -> @location(0) vec4<f32> {\n    return effect_main(clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0)));\n}\n");
                s
            };
            let idx = logical_passes.len();
            logical_passes.push(LogicalPass {
                label: format!("CustomWgslPass_{}", node.name),
                wgsl_source: wgsl,
                uniform_floats: pack_uniforms(&vecs),
                uniform_bindings: vec![EffectUniformBinding {
                    name: node.name.clone(),
                    node_id: node.id,
                    pass_index: idx,
                    vec4_offset: 0,
                    vec4_count: vec_count,
                    float_offset: 4,
                    float_count: vec_count * 4,
                }],
                sampler_mode: node.sampler_mode,
                inputs,
                downsample_shift: 0,
                halo_pixels: halo,
                target_format,
                fused_node_ids: vec![node.id],
                assigned_slot: None,
            });
            node_to_pass.insert(node.id, idx);
        }
        _ => {}
    }
}

fn assign_pooled_slots(passes: &mut [LogicalPass]) -> u32 {
    if passes.is_empty() {
        return 0;
    }
    let final_idx = passes.len() - 1;
    passes[final_idx].assigned_slot = None;

    let mut last_use: Vec<Option<usize>> = vec![None; passes.len()];
    for (p, pass) in passes.iter().enumerate() {
        for inp in &pass.inputs {
            if let Some(prod) = inp.producer_pass {
                last_use[prod] = Some(last_use[prod].map_or(p, |cur| cur.max(p)));
            }
        }
    }

    let mut slot_shifts: Vec<u32> = Vec::new();
    let mut slot_formats: Vec<EffectPixelFormat> = Vec::new();
    let mut slot_free_after: Vec<usize> = Vec::new();

    for p in 0..final_idx {
        let shift = passes[p].downsample_shift;
        let fmt = passes[p].target_format;
        let mut chosen: Option<usize> = None;
        for s in 0..slot_shifts.len() {
            if slot_shifts[s] == shift && slot_formats[s] == fmt && slot_free_after[s] < p {
                chosen = Some(s);
                break;
            }
        }
        let life_end = last_use[p].unwrap_or(p).max(p);
        let slot = match chosen {
            Some(s) => {
                slot_free_after[s] = life_end;
                s
            }
            None => {
                let s = slot_shifts.len();
                slot_shifts.push(shift);
                slot_formats.push(fmt);
                slot_free_after.push(life_end);
                s
            }
        };
        passes[p].assigned_slot = Some(slot as u32);
    }

    slot_shifts.len() as u32
}

fn compute_structural_cache_key(
    graph: &EffectGraphDefinition,
    by_id: &HashMap<u32, &EffectNode>,
    topo: &[u32],
    passes: &[LogicalPass],
    slot_count: u32,
) -> (String, u64) {
    let mut sig = String::with_capacity(512);
    let _ = write!(
        sig,
        "EGv1|fmt={}|slots={}|passes={}|nodes=",
        graph.output_format as u32,
        slot_count,
        passes.len()
    );
    let topo_pos: HashMap<u32, usize> = topo.iter().enumerate().map(|(i, &id)| (id, i)).collect();
    for &id in topo {
        let n = by_id[&id];
        let struct_flag = matches!(
            n.kind,
            EffectNodeKind::ColorMatrix
                | EffectNodeKind::ArithmeticComposite
                | EffectNodeKind::AlphaMask
                | EffectNodeKind::ConvolveMatrix
                | EffectNodeKind::DropShadow
                | EffectNodeKind::CustomWgslPass
                | EffectNodeKind::PqTonemap
                | EffectNodeKind::PlanarYuv
        ) && n.flag0;
        let _ = write!(
            sig,
            "({},{},{},{},{},{},{},{},{},{},{},{},in=[",
            n.kind as u32,
            n.image_slot,
            n.sampler_mode as u32,
            n.yuv_color_space as u32,
            n.transfer_function as u32,
            u8::from(n.yuv_full_range),
            n.blend_mode as u32,
            n.transition_kind as u32,
            n.glass_shape_kind as u32,
            if n.kind == EffectNodeKind::DualKawaseBlur {
                n.blur_iterations
            } else {
                0
            },
            n.extra_texture_count,
            u8::from(struct_flag),
        );
        for (k, &inp) in n.inputs.iter().enumerate() {
            if k > 0 {
                sig.push(',');
            }
            let _ = write!(sig, "{}", topo_pos[&inp]);
        }
        sig.push(']');
        if let Some(code) = &n.custom_code {
            let _ = write!(sig, ",code={}:{code}", code.len());
        }
        sig.push(')');
    }
    sig.push_str("|plan=");
    for lp in passes {
        let _ = write!(
            sig,
            "[{:?},{},{},{},{},",
            lp.assigned_slot,
            lp.downsample_shift,
            lp.sampler_mode as u32,
            lp.target_format as u32,
            lp.uniform_floats.len()
        );
        for inp in &lp.inputs {
            let slot_id = inp
                .producer_pass
                .and_then(|pi| passes[pi].assigned_slot)
                .unwrap_or(inp.external_slot);
            let _ = write!(sig, "{}:{slot_id};", inp.external_kind as u32);
        }
        sig.push(']');
    }

    let bytes = sig.as_bytes();
    let mut h1: u64 = 0xcbf2_9ce4_8422_2325;
    let mut h2: u64 = 0x8422_2325_cbf2_9ce4;
    for &b in bytes {
        h1 ^= u64::from(b);
        h1 = h1.wrapping_mul(0x0000_0100_0000_01b3);
        h2 ^= u64::from(b).wrapping_add(0x9e37_79b9_7f4a_7c15);
        h2 = h2.rotate_left(13).wrapping_mul(0x0000_0100_0000_01b3);
    }
    (format!("{h1:016x}{h2:016x}"), h1)
}

fn emit_helpers(wgsl: &mut String, needed: &HashSet<&'static str>) {
    if needed.contains("color_matrix") {
        wgsl.push_str(
            r#"fn eg_color_matrix(c: vec4<f32>, r0: vec4<f32>, r1: vec4<f32>, r2: vec4<f32>, r3: vec4<f32>, off: vec4<f32>, premul_in: bool) -> vec4<f32> {
    var s = c;
    if (!premul_in && c.a > 0.00001) {
        s = vec4<f32>(c.rgb / c.a, c.a);
    }
    var out = s.r * r0 + s.g * r1 + s.b * r2 + s.a * r3 + off;
    out = clamp(out, vec4<f32>(0.0), vec4<f32>(1.0));
    if (!premul_in) {
        out = vec4<f32>(out.rgb * out.a, out.a);
    }
    return out;
}
"#,
        );
    }
    if needed.contains("saturation") {
        wgsl.push_str(
            r#"fn eg_saturation(c: vec4<f32>, sat: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let s = select(vec3<f32>(0.0), c.rgb / max(a, 0.00001), a > 0.00001);
    let l = dot(s, vec3<f32>(0.2126, 0.7152, 0.0722));
    let rgb = clamp(mix(vec3<f32>(l), s, max(sat, 0.0)), vec3<f32>(0.0), vec3<f32>(1.0)) * a;
    return vec4<f32>(rgb, a);
}
"#,
        );
    }
    if needed.contains("sepia") {
        wgsl.push_str(
            r#"fn eg_sepia(c: vec4<f32>, amt: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let s = select(vec3<f32>(0.0), c.rgb / max(a, 0.00001), a > 0.00001);
    let sep = vec3<f32>(
        dot(s, vec3<f32>(0.393, 0.769, 0.189)),
        dot(s, vec3<f32>(0.349, 0.686, 0.168)),
        dot(s, vec3<f32>(0.272, 0.534, 0.131))
    );
    let rgb = clamp(mix(s, sep, clamp(amt, 0.0, 1.0)), vec3<f32>(0.0), vec3<f32>(1.0)) * a;
    return vec4<f32>(rgb, a);
}
"#,
        );
    }
    if needed.contains("brightness_contrast") {
        wgsl.push_str(
            r#"fn eg_brightness_contrast(c: vec4<f32>, brightness: f32, contrast: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let s = select(vec3<f32>(0.0), c.rgb / max(a, 0.00001), a > 0.00001);
    let adj = clamp((s + vec3<f32>(brightness) - vec3<f32>(0.5)) * contrast + vec3<f32>(0.5), vec3<f32>(0.0), vec3<f32>(1.0));
    return vec4<f32>(adj * a, a);
}
"#,
        );
    }
    if needed.contains("invert") {
        wgsl.push_str(
            r#"fn eg_invert(c: vec4<f32>, amt: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let inv_rgb = vec3<f32>(a) - c.rgb;
    let rgb = clamp(mix(c.rgb, inv_rgb, clamp(amt, 0.0, 1.0)), vec3<f32>(0.0), vec3<f32>(a));
    return vec4<f32>(rgb, a);
}
"#,
        );
    }
    if needed.contains("linear_transfer") {
        wgsl.push_str(
            r#"fn eg_linear_transfer(c: vec4<f32>, slope: vec4<f32>, intercept: vec4<f32>) -> vec4<f32> {
    let a_in = clamp(c.a, 0.0, 1.0);
    let s = vec4<f32>(select(vec3<f32>(0.0), c.rgb / max(a_in, 0.00001), a_in > 0.00001), a_in);
    let out_s = clamp(s * slope + intercept, vec4<f32>(0.0), vec4<f32>(1.0));
    return vec4<f32>(out_s.rgb * out_s.a, out_s.a);
}
"#,
        );
    }
    if needed.contains("noise") || needed.contains("blend") {
        wgsl.push_str(
            r#"fn eg_hash_noise(pos: vec2<f32>) -> f32 {
    let v = dot(floor(pos), vec2<f32>(12.9898, 78.233));
    return fract(sin(v) * 43758.5453);
}
"#,
        );
    }
    if needed.contains("blend") {
        wgsl.push_str(
            r#"fn eg_lum(c: vec3<f32>) -> f32 { return dot(c, vec3<f32>(0.3, 0.59, 0.11)); }
fn eg_sat_val(c: vec3<f32>) -> f32 { return max(max(c.r, c.g), c.b) - min(min(c.r, c.g), c.b); }
fn eg_clip_color(in_c: vec3<f32>) -> vec3<f32> {
    var c = in_c;
    let l = eg_lum(c);
    let n = min(min(c.r, c.g), c.b);
    let x = max(max(c.r, c.g), c.b);
    if (n < 0.0 && l > n) { c = vec3<f32>(l) + (c - vec3<f32>(l)) * l / (l - n); }
    if (x > 1.0 && x > l) { c = vec3<f32>(l) + (c - vec3<f32>(l)) * (1.0 - l) / (x - l); }
    return c;
}
fn eg_set_lum(c: vec3<f32>, l: f32) -> vec3<f32> { return eg_clip_color(c + vec3<f32>(l - eg_lum(c))); }
fn eg_set_sat(in_c: vec3<f32>, s: f32) -> vec3<f32> {
    let cmin = min(min(in_c.r, in_c.g), in_c.b);
    let cmax = max(max(in_c.r, in_c.g), in_c.b);
    let span = cmax - cmin;
    if (span <= 0.00001) { return vec3<f32>(0.0); }
    return (in_c - vec3<f32>(cmin)) * (s / span);
}
fn eg_soft_light_ch(b: f32, s: f32) -> f32 {
    if (s <= 0.5) { return b - (1.0 - 2.0 * s) * b * (1.0 - b); }
    let d = select(sqrt(max(b, 0.0)), ((16.0 * b - 12.0) * b + 4.0) * b, b <= 0.25);
    return b + (2.0 * s - 1.0) * (d - b);
}
fn eg_dodge_ch(b: f32, s: f32) -> f32 {
    if (b <= 0.0) { return 0.0; }
    if (s >= 1.0) { return 1.0; }
    return min(1.0, b / max(1.0 - s, 0.00001));
}
fn eg_burn_ch(b: f32, s: f32) -> f32 {
    if (b >= 1.0) { return 1.0; }
    if (s <= 0.0) { return 0.0; }
    return 1.0 - min(1.0, (1.0 - b) / max(s, 0.00001));
}
fn eg_blend_ch(mode: u32, b: f32, s: f32) -> f32 {
    switch mode {
        case 1u { return b * s; }
        case 2u { return b + s - b * s; }
        case 3u { return select(1.0 - 2.0 * (1.0 - b) * (1.0 - s), 2.0 * b * s, b <= 0.5); }
        case 4u { return min(b, s); }
        case 5u { return max(b, s); }
        case 6u { return eg_dodge_ch(b, s); }
        case 7u { return eg_burn_ch(b, s); }
        case 8u { return select(1.0 - 2.0 * (1.0 - b) * (1.0 - s), 2.0 * b * s, s <= 0.5); }
        case 9u { return eg_soft_light_ch(b, s); }
        case 10u { return abs(b - s); }
        case 11u { return b + s - 2.0 * b * s; }
        case 16u { return max(b + s - 1.0, 0.0); }
        case 17u {
            if (s <= 0.5) { return eg_burn_ch(b, 2.0 * s); }
            return eg_dodge_ch(b, 2.0 * s - 1.0);
        }
        case 18u { return clamp(b + 2.0 * s - 1.0, 0.0, 1.0); }
        case 19u {
            if (s <= 0.5) { return min(b, 2.0 * s); }
            return max(b, 2.0 * s - 1.0);
        }
        case 20u { return select(0.0, 1.0, b + s >= 1.0); }
        case 23u { return max(b - s, 0.0); }
        case 24u {
            if (s <= 0.00001) { return select(1.0, 0.0, b <= 0.0); }
            return min(b / s, 1.0);
        }
        case 26u { return min(b + s, 1.0); }
        default { return s; }
    }
}
fn eg_blend(dst: vec4<f32>, src_in: vec4<f32>, mode: u32, opacity: f32, frag_pos: vec2<f32>) -> vec4<f32> {
    let sa = clamp(src_in.a * opacity, 0.0, 1.0);
    let da = clamp(dst.a, 0.0, 1.0);
    let s_rgb = select(vec3<f32>(0.0), clamp(src_in.rgb / max(src_in.a, 0.00001), vec3<f32>(0.0), vec3<f32>(1.0)), src_in.a > 0.00001);
    let d_rgb = select(vec3<f32>(0.0), clamp(dst.rgb / max(da, 0.00001), vec3<f32>(0.0), vec3<f32>(1.0)), da > 0.00001);
    if (mode == 25u) {
        if (sa > 0.0 && eg_hash_noise(frag_pos) < sa) { return vec4<f32>(s_rgb, 1.0); }
        return dst;
    }
    var mixed = s_rgb;
    if (mode == 12u) {
        mixed = eg_set_lum(eg_set_sat(s_rgb, eg_sat_val(d_rgb)), eg_lum(d_rgb));
    } else if (mode == 13u) {
        mixed = eg_set_lum(eg_set_sat(d_rgb, eg_sat_val(s_rgb)), eg_lum(d_rgb));
    } else if (mode == 14u) {
        mixed = eg_set_lum(s_rgb, eg_lum(d_rgb));
    } else if (mode == 15u) {
        mixed = eg_set_lum(d_rgb, eg_lum(s_rgb));
    } else if (mode == 21u) {
        mixed = select(d_rgb, s_rgb, eg_lum(s_rgb) < eg_lum(d_rgb));
    } else if (mode == 22u) {
        mixed = select(d_rgb, s_rgb, eg_lum(s_rgb) > eg_lum(d_rgb));
    } else if (mode != 0u) {
        mixed = vec3<f32>(eg_blend_ch(mode, d_rgb.r, s_rgb.r), eg_blend_ch(mode, d_rgb.g, s_rgb.g), eg_blend_ch(mode, d_rgb.b, s_rgb.b));
    }
    let out_a = sa + da - sa * da;
    let src_premul = s_rgb * sa;
    let out_rgb = src_premul * (1.0 - da) + dst.rgb * (1.0 - sa) + mixed * sa * da;
    return clamp(vec4<f32>(out_rgb, out_a), vec4<f32>(0.0), vec4<f32>(1.0));
}
"#,
        );
    }
    if needed.contains("yuv") {
        wgsl.push_str(
            r#"fn eg_ycbcr_to_rgb(y_raw: f32, cb_raw: f32, cr_raw: f32, matrix_id: u32, full_range: u32, is_p010: u32) -> vec3<f32> {
    let p010 = is_p010 != 0u;
    let y_lim_8 = (y_raw - (16.0 / 255.0)) * (255.0 / 219.0);
    let cb_lim_8 = (cb_raw - (128.0 / 255.0)) * (255.0 / 224.0);
    let cr_lim_8 = (cr_raw - (128.0 / 255.0)) * (255.0 / 224.0);
    let y_lim_10 = (y_raw - (4096.0 / 65535.0)) * (65535.0 / 56064.0);
    let cb_lim_10 = (cb_raw - (32768.0 / 65535.0)) * (65535.0 / 57344.0);
    let cr_lim_10 = (cr_raw - (32768.0 / 65535.0)) * (65535.0 / 57344.0);
    let y_lim = select(y_lim_8, y_lim_10, p010);
    let cb_lim = select(cb_lim_8, cb_lim_10, p010);
    let cr_lim = select(cr_lim_8, cr_lim_10, p010);
    let y_full = select(y_raw, y_raw * (65535.0 / 65472.0), p010);
    let cb_full = select(cb_raw - (128.0 / 255.0), (cb_raw - (32768.0 / 65535.0)) * (65535.0 / 65472.0), p010);
    let cr_full = select(cr_raw - (128.0 / 255.0), (cr_raw - (32768.0 / 65535.0)) * (65535.0 / 65472.0), p010);
    let y = select(y_lim, y_full, full_range == 1u);
    let cb = select(cb_lim, cb_full, full_range == 1u);
    let cr = select(cr_lim, cr_full, full_range == 1u);
    let rgb601 = vec3<f32>(y + 1.402 * cr, y - 0.344136 * cb - 0.714136 * cr, y + 1.772 * cb);
    let rgb709 = vec3<f32>(y + 1.5748 * cr, y - 0.187324 * cb - 0.468124 * cr, y + 1.8556 * cb);
    let rgb2020 = vec3<f32>(y + 1.4746 * cr, y - 0.164553 * cb - 0.571353 * cr, y + 1.8814 * cb);
    let m1 = select(rgb601, rgb709, matrix_id == 1u);
    return clamp(select(m1, rgb2020, matrix_id == 2u), vec3<f32>(0.0), vec3<f32>(1.0));
}
"#,
        );
    }
    if needed.contains("pq") {
        wgsl.push_str(
            r#"fn eg_pq_to_nits(pq: vec3<f32>) -> vec3<f32> {
    let v = clamp(pq, vec3<f32>(0.0), vec3<f32>(1.0));
    let vp = pow(v, vec3<f32>(1.0 / 78.84375));
    let num = max(vp - vec3<f32>(0.8359375), vec3<f32>(0.0));
    let den = max(vec3<f32>(18.8515625) - 18.6875 * vp, vec3<f32>(0.000001));
    return pow(num / den, vec3<f32>(1.0 / 0.1593017578125)) * 10000.0;
}
fn eg_linear_to_srgb(c: vec3<f32>) -> vec3<f32> {
    let cl = clamp(c, vec3<f32>(0.0), vec3<f32>(1.0));
    let low = cl * 12.92;
    let high = 1.055 * pow(cl, vec3<f32>(1.0 / 2.4)) - vec3<f32>(0.055);
    return select(high, low, cl <= vec3<f32>(0.0031308));
}
fn eg_pq_tonemap(c: vec4<f32>, paper_white: f32, max_nits: f32, output_scrgb: bool) -> vec4<f32> {
    let nits = min(eg_pq_to_nits(c.rgb), vec3<f32>(max(max_nits, 80.0)));
    if (output_scrgb) { return vec4<f32>(nits / 80.0, c.a); }
    let norm = nits / max(paper_white, 80.0);
    let mapped = norm / (vec3<f32>(1.0) + norm);
    return vec4<f32>(eg_linear_to_srgb(mapped), c.a);
}
"#,
        );
    }
    if needed.contains("lighting") {
        wgsl.push_str(
            r#"fn eg_scene_lighting(c: vec4<f32>, light_color: vec3<f32>, light_dir: vec3<f32>, coeffs: vec4<f32>) -> vec4<f32> {
    let n = vec3<f32>(0.0, 0.0, 1.0);
    let l = normalize(select(vec3<f32>(0.0, 0.0, 1.0), light_dir, length(light_dir) > 0.0001));
    let h = normalize(l + vec3<f32>(0.0, 0.0, 1.0));
    let diff = max(dot(n, l), 0.0) * coeffs.y;
    let spec = pow(max(dot(n, h), 0.0), max(coeffs.w, 1.0)) * coeffs.z;
    let factor = vec3<f32>(coeffs.x) + light_color * (diff + spec);
    return vec4<f32>(clamp(c.rgb * factor, vec3<f32>(0.0), vec3<f32>(1.0)), c.a);
}
"#,
        );
    }
    if needed.contains("rounded_rect") {
        wgsl.push_str(
            r#"fn eg_rounded_rect_coverage(uv: vec2<f32>, dims: vec2<f32>, r4: vec4<f32>) -> f32 {
    let half_size = dims * 0.5;
    let p = uv * dims - half_size;
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = clamp(select(rx.x, rx.y, p.y > 0.0), 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(r);
    let d = min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - r;
    return clamp(0.5 - d, 0.0, 1.0);
}
"#,
        );
    }
    if needed.contains("shadertoy") {
        wgsl.push_str(
            r#"struct ShaderToyInputs {
    iResolution: vec3<f32>,
    iTime: f32,
    iTimeDelta: f32,
    iFrame: i32,
    iFrameRate: f32,
    iMouse: vec4<f32>,
    iDate: vec4<f32>,
};
var<private> inputs: ShaderToyInputs;
"#,
        );
    }
}

fn build_separable_gaussian_wgsl() -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 1, 1);
    s.push_str(
        r#"@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let sigma = max(u_pass.p[0].x, 0.0);
    if (sigma <= 0.01) { return textureSampleLevel(u_tex0, u_sampler, uv, 0.0); }
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let step_uv = u_pass.p[0].yz / dims;
    let radius = min(i32(ceil(sigma * 3.0)), 16);
    let inv_2sigma2 = 0.5 / max(sigma * sigma, 0.0001);
    var acc = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    var wsum = 1.0;
    for (var i: i32 = 1; i <= 16; i = i + 1) {
        if (i > radius) { break; }
        let fi = f32(i);
        let w = exp(-(fi * fi) * inv_2sigma2);
        let off = step_uv * fi;
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * w;
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv - off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * w;
        wsum += 2.0 * w;
    }
    return acc / wsum;
}
"#,
    );
    s
}

fn build_dual_kawase_wgsl() -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 1, 1);
    s.push_str(
        r#"@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let offset = max(u_pass.p[0].x, 0.5);
    let hp = (vec2<f32>(1.0) / dims) * offset;
    if (u_pass.p[0].y < 0.5) {
        var acc = textureSampleLevel(u_tex0, u_sampler, uv, 0.0) * 4.0;
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv - hp, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + hp, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        return acc * 0.125;
    }
    var acc = textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x * 2.0, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, hp.y * 2.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x * 2.0, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, -hp.y * 2.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    return acc / 12.0;
}
"#,
    );
    s
}

fn build_separable_box_blur_wgsl() -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 1, 1);
    s.push_str(
        r#"@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let radius = min(i32(ceil(max(u_pass.p[0].x, 0.0))), 16);
    if (radius <= 0) { return textureSampleLevel(u_tex0, u_sampler, uv, 0.0); }
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let step_uv = u_pass.p[0].yz / dims;
    var acc = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    var count = 1.0;
    for (var i: i32 = 1; i <= 16; i = i + 1) {
        if (i > radius) { break; }
        let off = step_uv * f32(i);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv - off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        count += 2.0;
    }
    return acc / count;
}
"#,
    );
    s
}

fn build_drop_shadow_compose_wgsl() -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 3, 2);
    s.push_str(
        r#"@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let shadow_uv = uv - u_pass.p[2].xy / dims;
    let in_bounds = all(shadow_uv >= vec2<f32>(0.0)) && all(shadow_uv <= vec2<f32>(1.0));
    let blurred = textureSampleLevel(u_tex1, u_sampler, clamp(shadow_uv, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let shadow_a = select(0.0, blurred.a * u_pass.p[1].a, in_bounds);
    let shadow = vec4<f32>(u_pass.p[1].rgb * shadow_a, shadow_a);
    if (u_pass.p[2].z > 0.5) { return shadow; }
    let src = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    return src + shadow * (1.0 - src.a);
}
"#,
    );
    s
}

fn build_convolve_5x5_wgsl() -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 8, 1);
    s.push_str(
        r#"fn eg_kernel_val(idx: i32) -> f32 {
    let v = u_pass.p[idx / 4];
    let c = idx % 4;
    if (c == 0) { return v.x; }
    if (c == 1) { return v.y; }
    if (c == 2) { return v.z; }
    return v.w;
}
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let texel = vec2<f32>(1.0) / dims;
    var acc = vec4<f32>(0.0);
    for (var row: i32 = -2; row <= 2; row = row + 1) {
        for (var col: i32 = -2; col <= 2; col = col + 1) {
            let k = eg_kernel_val((row + 2) * 5 + (col + 2));
            let s_uv = clamp(uv + vec2<f32>(f32(col), f32(row)) * texel, vec2<f32>(0.0), vec2<f32>(1.0));
            acc += textureSampleLevel(u_tex0, u_sampler, s_uv, 0.0) * k;
        }
    }
    let gain = u_pass.p[7].x;
    let bias = u_pass.p[7].y;
    let keep_alpha = u_pass.p[7].z > 0.5;
    let center = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let out_c = clamp(acc * gain + vec4<f32>(bias), vec4<f32>(0.0), vec4<f32>(1.0));
    return select(out_c, vec4<f32>(out_c.rgb, center.a), keep_alpha);
}
"#,
    );
    s
}

fn build_displacement_map_wgsl() -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 1, 2);
    s.push_str(
        r#"@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let disp = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    let delta = (disp.rg - vec2<f32>(0.5)) * u_pass.p[0].xy / dims;
    return textureSampleLevel(u_tex0, u_sampler, clamp(uv + delta, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
}
"#,
    );
    s
}

fn build_liquid_glass_wgsl() -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 10, 1);
    s.push_str(
        r#"fn eg_smin_poly(a: f32, b: f32, k: f32) -> f32 {
    let kk = max(k, 0.001);
    let h = max(kk - abs(a - b), 0.0) / kk;
    return min(a, b) - h * h * kk * 0.25;
}
fn eg_sd_rounded_box(p: vec2<f32>, half_size: vec2<f32>, r4: vec4<f32>) -> f32 {
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = select(rx.x, rx.y, p.y > 0.0);
    let cr = clamp(r, 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(cr);
    return min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - cr;
}
fn eg_eval_glass_sdf(p_px: vec2<f32>, dims: vec2<f32>) -> f32 {
    let half_size = dims * 0.5;
    let centered = p_px - half_size;
    let shape_kind = u_pass.p[4].w;
    var radii = u_pass.p[2];
    if (shape_kind > 0.5 && shape_kind < 1.5) {
        radii = vec4<f32>(min(half_size.x, half_size.y));
    }
    var d = eg_sd_rounded_box(centered, half_size, radii);
    if (shape_kind >= 1.5) {
        let count = i32(clamp(u_pass.p[5].w + 0.5, 0.0, 3.0));
        let k = max(u_pass.p[4].z, 1.0);
        let sec_r = vec4<f32>(max(u_pass.p[9].x, 4.0));
        if (count >= 1) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[6].xy * dims, max(u_pass.p[6].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
        if (count >= 2) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[7].xy * dims, max(u_pass.p[7].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
        if (count >= 3) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[8].xy * dims, max(u_pass.p[8].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
    }
    return d;
}
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let dims = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
    let inv_dims = vec2<f32>(1.0) / dims;
    let p_px = in.uv * dims;
    let d = eg_eval_glass_sdf(p_px, dims);
    let coverage = clamp(0.5 - d, 0.0, 1.0);
    let opacity = clamp(select(1.0, u_pass.p[9].y, u_pass.p[9].y >= 0.0), 0.0, 1.0);
    let reduce_t = clamp(u_pass.p[5].x, 0.0, 1.0);
    let contrast_t = clamp(u_pass.p[5].y, 0.0, 1.0);
    let dark_mode = clamp(u_pass.p[5].z, 0.0, 1.0);
    let gx = eg_eval_glass_sdf(p_px + vec2<f32>(1.0, 0.0), dims) - eg_eval_glass_sdf(p_px - vec2<f32>(1.0, 0.0), dims);
    let gy = eg_eval_glass_sdf(p_px + vec2<f32>(0.0, 1.0), dims) - eg_eval_glass_sdf(p_px - vec2<f32>(0.0, 1.0), dims);
    let grad = vec2<f32>(gx, gy);
    let normal2d = grad / max(length(grad), 0.0001);
    let rim_width = max(select(18.0, u_pass.p[9].z, u_pass.p[9].z > 0.5), 2.0);
    let dist_inside = max(-d, 0.0);
    let rim_u = clamp(1.0 - dist_inside / rim_width, 0.0, 1.0);
    let bevel = rim_u * rim_u * (3.0 - 2.0 * rim_u);
    let normal3d = normalize(vec3<f32>(normal2d * bevel, sqrt(max(1.0 - bevel * bevel, 0.05))));
    let ior = clamp(select(1.45, u_pass.p[9].w, u_pass.p[9].w > 1.0), 1.01, 2.5);
    let refracted = refract(vec3<f32>(0.0, 0.0, -1.0), normal3d, 1.0 / ior);
    let base_off = refracted.xy * rim_width * u_pass.p[3].x * (0.25 + 0.75 * bevel) * inv_dims;
    let disp = clamp(u_pass.p[3].y, 0.0, 1.0) * bevel;
    let sr = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off * (1.0 + disp * 0.35), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let sg = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let sb = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off * (1.0 - disp * 0.35), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    var rgb = vec3<f32>(sr.r, sg.g, sb.b);
    let luma = dot(rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
    rgb = clamp(mix(vec3<f32>(luma), rgb, max(u_pass.p[4].y, 0.0)), vec3<f32>(0.0), vec3<f32>(1.0));
    let adaptive_tint = mix(u_pass.p[0].rgb, u_pass.p[0].rgb * 0.65 + vec3<f32>(0.04), dark_mode * 0.5);
    let tint_a = clamp(u_pass.p[0].a, 0.0, 1.0);
    rgb = mix(rgb, adaptive_tint, tint_a);
    let fresnel = (0.04 + 0.96 * pow(1.0 - clamp(normal3d.z, 0.0, 1.0), 4.0)) * clamp(u_pass.p[3].z, 0.0, 2.0);
    let light_dir = normalize(vec3<f32>(cos(u_pass.p[4].x), sin(u_pass.p[4].x), 0.72));
    let half_vec = normalize(light_dir + vec3<f32>(0.0, 0.0, 1.0));
    let spec_pow = pow(max(dot(normal3d, half_vec), 0.0), 28.0);
    let top_rim = exp(-dist_inside * 0.45) * clamp(-normal2d.y * 0.7 + 0.45, 0.0, 1.0);
    let specular = (spec_pow * 0.65 + top_rim * 0.55) * clamp(u_pass.p[3].w, 0.0, 2.0);
    let rim_col = mix(vec3<f32>(1.0), vec3<f32>(0.88, 0.93, 1.0), dark_mode);
    rgb = clamp(rgb + rim_col * (fresnel * 0.55 + specular), vec3<f32>(0.0), vec3<f32>(1.0));
    let border_band = clamp(1.0 - abs(d + 0.75), 0.0, 1.0) * contrast_t;
    let contrast_border = mix(vec3<f32>(0.12), vec3<f32>(0.96), dark_mode);
    rgb = mix(rgb, contrast_border, border_band * 0.85);
    var final_c = vec4<f32>(rgb, max(sg.a, clamp(tint_a + fresnel + specular, 0.85, 1.0)));
    if (reduce_t > 0.0) {
        final_c = mix(final_c, vec4<f32>(u_pass.p[1].rgb, 1.0), reduce_t);
        if (contrast_t > 0.0) {
            final_c = vec4<f32>(mix(final_c.rgb, contrast_border, border_band * 0.9), final_c.a);
        }
    }
    let out_a = clamp(final_c.a * coverage * opacity, 0.0, 1.0);
    return vec4<f32>(clamp(final_c.rgb, vec3<f32>(0.0), vec3<f32>(1.0)) * out_a, out_a);
}
"#,
    );
    s
}

fn build_transition_wgsl(
    kind: EffectTransitionKind,
    has_mask: bool,
    custom_wgsl: Option<&str>,
) -> String {
    let mut s = String::new();
    emit_standard_header(&mut s, 2, if has_mask { 3 } else { 2 });
    if let Some(code) = custom_wgsl.filter(|_| kind == EffectTransitionKind::CustomWgsl) {
        s.push_str(code);
        s.push_str(
            r#"
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let from_c = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    return transition_main(uv, from_c, to_c, clamp(u_pass.p[0].y, 0.0, 1.0));
}
"#,
        );
        return s;
    }

    s.push_str(
        r#"fn eg_tr_blur_from(uv: vec2<f32>, r: vec2<f32>) -> vec4<f32> {
    var a = textureSampleLevel(u_tex0, u_sampler, uv, 0.0) * 0.25;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(r.x, -r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-r.x, r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    return a;
}
fn eg_tr_blur_to(uv: vec2<f32>, r: vec2<f32>) -> vec4<f32> {
    var a = textureSampleLevel(u_tex1, u_sampler, uv, 0.0) * 0.25;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(r.x, -r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(-r.x, r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    return a;
}
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let kind = u32(clamp(u_pass.p[0].x + 0.5, 0.0, 3.0));
    let progress = clamp(u_pass.p[0].y, 0.0, 1.0);
    let smooth_w = clamp(u_pass.p[0].z, 0.001, 0.5);
    if (kind == 3u) {
        let dims = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
        let r = vec2<f32>(max(u_pass.p[1].x, 4.0) * sin(progress * 3.14159265)) / dims;
        return mix(eg_tr_blur_from(uv, r), eg_tr_blur_to(uv, r), progress);
    }
    let from_c = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
"#,
    );
    if has_mask {
        s.push_str(
            r#"    if (kind == 1u) {
        let mask_c = textureSampleLevel(u_tex2, u_sampler, uv, 0.0);
        let mask_luma = dot(mask_c.rgb, vec3<f32>(0.299, 0.587, 0.114));
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, mask_luma);
        return mix(from_c, to_c, t);
    }
"#,
        );
    } else {
        s.push_str(
            r#"    if (kind == 1u) {
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, to_c.a);
        return mix(from_c, to_c, t);
    }
"#,
        );
    }
    s.push_str(
        r#"    if (kind == 2u) {
        let dir = vec2<f32>(cos(u_pass.p[0].w), sin(u_pass.p[0].w));
        let proj = dot(uv - vec2<f32>(0.5), dir) + 0.5;
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, proj);
        return mix(from_c, to_c, t);
    }
    if (u_pass.p[1].y > 0.5) {
        let h = fract(sin(dot(floor(in.position.xy), vec2<f32>(12.9898, 78.233))) * 43758.5453);
        return mix(from_c, to_c, select(0.0, 1.0, h < progress));
    }
    return mix(from_c, to_c, progress);
}
"#,
    );
    s
}
