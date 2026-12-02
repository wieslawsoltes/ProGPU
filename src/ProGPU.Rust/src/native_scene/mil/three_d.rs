//! Original MIL camera-framed viewport content and owned source resources.
use super::{
    Body, MAX_VISUAL_DEPTH, MilChannel, MilCommand, MilCommandView, MilStatus, NativeSceneBuilder,
    ResourceGraph, Result, TYPE_VIEWPORT_3D_VISUAL, clone_table, finite_f32, wire,
};
use crate::native_scene::{
    MAX_STREAM_BYTES,
    semantic::{valid_brush_records, values},
    wire::{WireRecord, constants::*},
};
use std::{collections::HashMap, sync::Arc};

mod lower;
mod math;
mod packet;

/// One original, already resolved native viewport source generation.
#[derive(Clone, Copy, Debug)]
pub struct MilViewport3dScene<'a> {
    /// Original view and projection matrices and camera position.
    pub camera: wire::Camera3d,
    /// Viewport extent in logical coordinates.
    pub viewport: wire::ImageRect,
    /// Mesh descriptors in original draw order.
    pub meshes: &'a [wire::Mesh3d],
    /// Vertex records addressed by the mesh descriptors.
    pub vertices: &'a [wire::Mesh3dVertex],
    /// Index records addressed by the mesh descriptors.
    pub indices: &'a [u32],
    /// Source lights selected for this viewport.
    pub lights: &'a [wire::Light3d],
    /// Original retained material brushes.
    pub materials: &'a [wire::Brush],
    /// Gradient stops addressed by the retained materials.
    pub gradient_stops: &'a [wire::GradientStop],
}

#[derive(Default)]
struct Scene {
    generation: u64,
    camera: wire::Camera3d,
    viewport: wire::ImageRect,
    meshes: Vec<wire::Mesh3d>,
    vertices: Vec<wire::Mesh3dVertex>,
    indices: Vec<u32>,
    lights: Vec<wire::Light3d>,
    materials: Vec<wire::Brush>,
    gradient_stops: Vec<wire::GradientStop>,
}

#[derive(Clone, Copy, Default)]
struct Viewport {
    viewport: Option<[f64; 4]>,
    camera: Option<u32>,
    child: Option<u32>,
}

#[derive(Clone, Default)]
struct Visual3d {
    content: u32,
    transform: u32,
    children: Vec<u32>,
}

#[derive(Default)]
pub(super) struct Graph {
    viewports: HashMap<u32, Viewport>,
    visuals: HashMap<u32, Arc<Visual3d>>,
    sources: HashMap<u32, Arc<packet::Source>>,
    scenes: HashMap<u32, Arc<Scene>>,
}

impl Graph {
    pub(super) fn candidate(&self) -> Result<Self> {
        Ok(Self {
            viewports: clone_table(&self.viewports)?,
            visuals: clone_table(&self.visuals)?,
            sources: clone_table(&self.sources)?,
            scenes: clone_table(&self.scenes)?,
        })
    }

    pub(super) fn remove(&mut self, handle: u32) {
        self.viewports.remove(&handle);
        self.visuals.remove(&handle);
        self.sources.remove(&handle);
        self.scenes.remove(&handle);
    }

    pub(super) fn sideband_generation(&self, handle: u32) -> u64 {
        if self
            .viewports
            .get(&handle)
            .is_some_and(|v| v.child.is_some())
        {
            return 0;
        }
        self.scenes.get(&handle).map_or(0, |scene| scene.generation)
    }

    pub(super) fn revision_viewport(
        &self,
        handle: u32,
    ) -> Option<(Option<[f64; 4]>, Option<u32>, Option<u32>)> {
        self.viewports
            .get(&handle)
            .map(|viewport| (viewport.viewport, viewport.camera, viewport.child))
    }

    /// Original revision order includes every optional dependency slot.
    pub(super) fn visit_revision_dependencies(
        &self,
        handle: u32,
        mut visit: impl FnMut(u32) -> Result<()>,
    ) -> Result<()> {
        use packet::{Camera, Rotation, Transform, Value};
        if let Some(visual) = self.visuals.get(&handle) {
            visit(visual.content)?;
            visit(visual.transform)?;
            return visual.children.iter().copied().try_for_each(visit);
        }
        let source = self.sources.get(&handle).ok_or(MilStatus::InvalidHandle)?;
        match &source.value {
            Value::Rotation(Rotation::AxisAngle { animations, .. }) => {
                animations.iter().copied().try_for_each(visit)
            }
            Value::Rotation(Rotation::Quaternion { animation, .. }) => {
                [*animation, 0].into_iter().try_for_each(visit)
            }
            Value::Transform(transform) => {
                let mut animations = [0; 6];
                let (rotation, children): (u32, &[u32]) = match transform {
                    Transform::Matrix(_) => (0, &[]),
                    Transform::Translate {
                        animations: values, ..
                    } => {
                        animations[..3].copy_from_slice(values);
                        (0, &[])
                    }
                    Transform::Scale {
                        animations: values, ..
                    } => {
                        animations = *values;
                        (0, &[])
                    }
                    Transform::Rotate {
                        rotation,
                        animations: values,
                        ..
                    } => {
                        animations[..3].copy_from_slice(values);
                        (*rotation, &[])
                    }
                    Transform::Group(children) => (0, children),
                };
                visit(rotation)?;
                children.iter().copied().try_for_each(&mut visit)?;
                animations.into_iter().try_for_each(visit)
            }
            Value::Camera { transform, kind } => {
                visit(*transform)?;
                let animations = match kind {
                    Camera::Matrix { .. } => [0; 6],
                    Camera::Projection { animations, .. } => *animations,
                };
                animations.into_iter().try_for_each(visit)
            }
            Value::ModelGroup {
                transform,
                children,
            } => {
                visit(*transform)?;
                children.iter().copied().try_for_each(visit)
            }
            Value::Light(light) => {
                visit(light.transform)?;
                light.animations.into_iter().try_for_each(visit)
            }
            Value::Model(model) => [
                model.transform,
                model.mesh,
                model.materials[0],
                model.materials[1],
            ]
            .into_iter()
            .try_for_each(visit),
            Value::MaterialGroup(children) => children.iter().copied().try_for_each(visit),
            Value::Material(material) => visit(material.brush),
            Value::Mesh(_) => Ok(()),
        }
    }

    pub(super) fn admit_delete(&self, handle: u32) -> Result<()> {
        for &owner in self
            .viewports
            .keys()
            .chain(self.visuals.keys())
            .chain(self.sources.keys())
        {
            if owner != handle && self.dependencies(owner).any(|h| h == handle) {
                return Err(MilStatus::InvalidGraph);
            }
        }
        Ok(())
    }

    fn dependencies(&self, handle: u32) -> impl Iterator<Item = u32> + '_ {
        self.viewports
            .get(&handle)
            .into_iter()
            .flat_map(|v| [v.camera, v.child].into_iter().flatten())
            .chain(self.visuals.get(&handle).into_iter().flat_map(|v| {
                [v.content, v.transform]
                    .into_iter()
                    .chain(v.children.iter().copied())
            }))
            .chain(
                self.sources
                    .get(&handle)
                    .into_iter()
                    .flat_map(|source| source.dependencies()),
            )
            .filter(|&value| value != 0)
    }
}

impl MilChannel {
    /// Retain the complete resolved scene and advance the actual viewport
    /// generation only when its original wire bits change.
    pub fn set_viewport3d_scene(
        &mut self,
        handle: u32,
        source: MilViewport3dScene<'_>,
    ) -> Result<()> {
        let resource = self.graph.require(handle, TYPE_VIEWPORT_3D_VISUAL)?;
        if !matches!(&resource.body, Body::Visual(_)) {
            return Err(MilStatus::InvalidHandle);
        }
        source.admit_header()?;
        if self
            .graph
            .three_d
            .scenes
            .get(&handle)
            .is_some_and(|scene| scene.matches(source))
        {
            return Ok(());
        }
        source.admit_payload()?;
        let generation = resource.generation.saturating_add(1);
        let scene = Arc::new(Scene {
            generation,
            camera: source.camera,
            viewport: source.viewport,
            meshes: copy_slice(source.meshes)?,
            vertices: copy_slice(source.vertices)?,
            indices: copy_slice(source.indices)?,
            lights: copy_slice(source.lights)?,
            materials: copy_slice(source.materials)?,
            gradient_stops: copy_slice(source.gradient_stops)?,
        });
        insert_table(&mut self.graph.three_d.scenes, handle, scene)?;
        self.graph
            .resources
            .get_mut(&handle)
            .expect("validated viewport resource stays owned during publication")
            .generation = generation;
        self.build_cache = None;
        Ok(())
    }
}

impl MilViewport3dScene<'_> {
    fn admit_header(self) -> Result<()> {
        let payload = slice_bytes(self.meshes)
            + slice_bytes(self.vertices)
            + slice_bytes(self.indices)
            + slice_bytes(self.lights)
            + slice_bytes(self.materials)
            + slice_bytes(self.gradient_stops);
        if self.meshes.is_empty()
            || self.vertices.is_empty()
            || self.indices.is_empty()
            || (!self.materials.is_empty() && self.materials.len() != self.meshes.len())
            || (self.materials.is_empty() && !self.gradient_stops.is_empty())
            || u32::try_from(self.meshes.len()).is_err()
            || u32::try_from(self.vertices.len()).is_err()
            || u32::try_from(self.indices.len()).is_err()
            || payload > u64::from(MAX_STREAM_BYTES)
            || !self.viewport.x.is_finite()
            || !self.viewport.y.is_finite()
            || !self.viewport.width.is_finite()
            || !self.viewport.height.is_finite()
            || self.viewport.width <= 0.0
            || self.viewport.height <= 0.0
            || !values::camera_3d(&self.camera)
        {
            return Err(MilStatus::InvalidArgument);
        }
        Ok(())
    }

    fn admit_payload(self) -> Result<()> {
        if !self.vertices.iter().all(values::mesh_3d_vertex)
            || !self.lights.iter().all(values::light_3d)
            || self.materials.iter().any(|brush| {
                !matches!(
                    brush.kind,
                    SCENE_BRUSH_SOLID | SCENE_BRUSH_LINEAR_GRADIENT | SCENE_BRUSH_RADIAL_GRADIENT
                ) || !valid_brush_records(brush, self.gradient_stops)
            })
        {
            return Err(MilStatus::InvalidArgument);
        }
        for mesh in self.meshes {
            if !values::mesh_3d(
                mesh,
                self.vertices.len(),
                self.indices.len(),
                self.lights.len(),
            ) {
                return Err(MilStatus::InvalidArgument);
            }
            let start = mesh.index_offset as usize;
            let count = mesh.index_count as usize;
            if self.indices[start..start + count]
                .iter()
                .any(|&index| index >= mesh.vertex_count)
            {
                return Err(MilStatus::InvalidArgument);
            }
        }
        Ok(())
    }
}

impl Scene {
    fn matches(&self, input: MilViewport3dScene<'_>) -> bool {
        equal_wire(&[self.camera], &[input.camera])
            && equal_wire(&[self.viewport], &[input.viewport])
            && equal_wire(&self.meshes, input.meshes)
            && equal_wire(&self.vertices, input.vertices)
            && self.indices == input.indices
            && equal_wire(&self.lights, input.lights)
            && equal_wire(&self.materials, input.materials)
            && equal_wire(&self.gradient_stops, input.gradient_stops)
    }
}

impl ResourceGraph {
    pub(super) fn append_viewport3d_content(
        &self,
        handle: u32,
        transform: [f64; 6],
        opacity: f64,
        clip: Option<wire::ImageRect>,
        has_mask_or_guidelines: bool,
        builder: &mut NativeSceneBuilder,
    ) -> Result<()> {
        let [m11, m12, m21, m22, ..] = transform;
        if has_mask_or_guidelines || !((m12 == 0.0 && m21 == 0.0) || (m11 == 0.0 && m22 == 0.0)) {
            return Err(MilStatus::UnsupportedCommand);
        }
        let source = self
            .three_d
            .viewports
            .get(&handle)
            .copied()
            .unwrap_or_default();
        let canonical;
        let scene = match source.child {
            Some(0) => return Ok(()),
            Some(child) => {
                canonical = self.build_canonical_viewport3d_scene(child)?;
                &canonical
            }
            None => self
                .three_d
                .scenes
                .get(&handle)
                .ok_or(MilStatus::UnsupportedCommand)?
                .as_ref(),
        };
        let mut viewport = scene.viewport;
        if let Some(values) = source.viewport {
            if values[2] <= 0.0 || values[3] <= 0.0 || !finite_f32(&values) {
                return Ok(());
            }
            let [x, y, width, height] = values.map(|v| v as f32);
            viewport = wire::ImageRect {
                x,
                y,
                width,
                height,
            };
        }
        let camera = match source.camera {
            Some(0) => return Ok(()),
            Some(camera) => self.resolve_camera3d(
                camera,
                f64::from(viewport.width) / f64::from(viewport.height),
            )?,
            None if source.child.is_some() => return Ok(()),
            None => scene.camera,
        };
        let viewport = transform_bounds(viewport, transform)?;
        if scene.meshes.is_empty() {
            return Ok(());
        }
        let mut state = NativeSceneBuilder::identity_state();
        state.opacity = opacity as f32;
        if let Some(clip) = clip {
            state.flags |= SCENE_STATE_CLIP_RECT;
            state.clip_rect = clip;
        }
        let state = builder
            .add_state(state)
            .map_err(|_| MilStatus::InvalidGraph)?;
        builder
            .draw_meshes_3d_with_materials(
                &scene.meshes,
                &scene.vertices,
                &scene.indices,
                &scene.lights,
                &scene.materials,
                &scene.gradient_stops,
                &camera,
                viewport,
                state,
            )
            .map_err(|_| MilStatus::InvalidGraph)
    }
}

fn transform_bounds(viewport: wire::ImageRect, transform: [f64; 6]) -> Result<wire::ImageRect> {
    let [m11, m12, m21, m22, dx, dy] = transform;
    let [x, y, width, height] =
        [viewport.x, viewport.y, viewport.width, viewport.height].map(f64::from);
    let corners = [
        [x, y],
        [x + width, y],
        [x + width, y + height],
        [x, y + height],
    ];
    let xs = corners.map(|[x, y]| x * m11 + y * m21 + dx);
    let ys = corners.map(|[x, y]| x * m12 + y * m22 + dy);
    let bounds = |[first, second, third, fourth]: [f64; 4]| {
        let mut minimum = first;
        let mut maximum = first;
        for value in [second, third, fourth] {
            if value < minimum {
                minimum = value;
            }
            if value >= maximum {
                maximum = value;
            }
        }
        [minimum, maximum - minimum]
    };
    let [x, width] = bounds(xs);
    let [y, height] = bounds(ys);
    if !finite_f32(&[x, y, width, height]) || width < 0.0 || height < 0.0 {
        return Err(MilStatus::InvalidGraph);
    }
    let [x, y, width, height] = [x, y, width, height].map(|v| v as f32);
    Ok(wire::ImageRect {
        x,
        y,
        width,
        height,
    })
}

fn slice_bytes<T: WireRecord>(slice: &[T]) -> u64 {
    slice.len() as u64 * T::WIRE_SIZE as u64
}

fn equal_wire<T: WireRecord>(left: &[T], right: &[T]) -> bool {
    const MAX_RECORD: usize = wire::Mesh3d::WIRE_SIZE;
    if left.len() != right.len() {
        return false;
    }
    let mut left_bytes = [0; MAX_RECORD];
    let mut right_bytes = [0; MAX_RECORD];
    let left_bytes = &mut left_bytes[..T::WIRE_SIZE];
    let right_bytes = &mut right_bytes[..T::WIRE_SIZE];
    left.iter().zip(right).all(|(&left, &right)| {
        left.write_into(left_bytes).is_ok()
            && right.write_into(right_bytes).is_ok()
            && left_bytes == right_bytes
    })
}

fn insert_table<T>(table: &mut HashMap<u32, T>, key: u32, value: T) -> Result<()> {
    if !table.contains_key(&key) {
        table
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
    }
    table.insert(key, value);
    Ok(())
}

fn copy_slice<T: Copy>(values: &[T]) -> Result<Vec<T>> {
    let mut output = Vec::new();
    reserve(&mut output, values.len())?;
    output.extend_from_slice(values);
    Ok(output)
}

fn reserve<T>(output: &mut Vec<T>, count: usize) -> Result<()> {
    output
        .try_reserve(count)
        .map_err(|_| MilStatus::CapacityExceeded)
}
