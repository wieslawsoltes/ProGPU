//! Generated MIL layouts decoded into immutable, typed 3D source owners.
use super::*;
use crate::native_scene::mil::{
    MAX_PATH_RECORDS, TYPE_COLOR, TYPE_DOUBLE, TYPE_POINT_3D, TYPE_QUATERNION, TYPE_VECTOR_3D,
    is_brush,
};
use std::collections::HashSet;

const TYPE_AXIS_ANGLE: u32 = 3;
const TYPE_QUATERNION_ROTATION: u32 = 4;
const TYPE_PERSPECTIVE: u32 = 7;
const TYPE_ORTHOGRAPHIC: u32 = 8;
const TYPE_MATRIX_CAMERA: u32 = 9;
pub(super) const TYPE_MODEL_GROUP: u32 = 11;
const TYPE_AMBIENT: u32 = 13;
const TYPE_DIRECTIONAL: u32 = 14;
const TYPE_POINT_LIGHT: u32 = 16;
const TYPE_SPOT: u32 = 17;
pub(super) const TYPE_GEOMETRY_MODEL: u32 = 18;
const TYPE_MESH: u32 = 20;
pub(super) const TYPE_MATERIAL_GROUP: u32 = 22;
const TYPE_DIFFUSE: u32 = 23;
const TYPE_SPECULAR: u32 = 24;
const TYPE_EMISSIVE: u32 = 25;
const TYPE_TRANSFORM_GROUP: u32 = 27;
const TYPE_TRANSLATE: u32 = 29;
const TYPE_SCALE: u32 = 30;
const TYPE_ROTATE: u32 = 31;
const TYPE_MATRIX_TRANSFORM: u32 = 32;
const TYPE_VISUAL_3D: u32 = 41;

pub(super) struct Source {
    pub(super) value: Value,
    dependencies: Vec<u32>,
}

pub(super) enum Value {
    Rotation(Rotation),
    Transform(Transform),
    Camera { transform: u32, kind: Camera },
    ModelGroup { transform: u32, children: Vec<u32> },
    Light(Light),
    Model(Model),
    Mesh(Mesh),
    MaterialGroup(Vec<u32>),
    Material(Material),
}

#[derive(Clone, Copy)]
pub(super) enum Rotation {
    AxisAngle {
        axis: [f32; 3],
        angle: f64,
        animations: [u32; 2],
    },
    Quaternion {
        quaternion: [f32; 4],
        animation: u32,
    },
}

pub(super) enum Transform {
    Matrix(wire::Matrix4x4),
    Translate {
        values: [f64; 3],
        animations: [u32; 3],
    },
    Scale {
        values: [f64; 6],
        animations: [u32; 6],
    },
    Rotate {
        center: [f64; 3],
        animations: [u32; 3],
        rotation: u32,
    },
    Group(Vec<u32>),
}

#[derive(Clone, Copy)]
pub(super) enum Camera {
    Matrix {
        view: wire::Matrix4x4,
        projection: wire::Matrix4x4,
    },
    Projection {
        perspective: bool,
        values: [f64; 3],
        position: [f32; 3],
        look: [f32; 3],
        up: [f32; 3],
        animations: [u32; 6],
    },
}

#[derive(Default)]
pub(super) struct Light {
    pub(super) kind: u32,
    pub(super) color: [f32; 4],
    pub(super) position: [f32; 3],
    pub(super) direction: [f32; 3],
    pub(super) attenuation: [f64; 4],
    pub(super) cones: [f64; 2],
    pub(super) transform: u32,
    pub(super) animations: [u32; 9],
}

pub(super) struct Model {
    pub(super) transform: u32,
    pub(super) mesh: u32,
    pub(super) materials: [u32; 2],
}

pub(super) struct Mesh {
    pub(super) positions: Vec<[f32; 3]>,
    pub(super) normals: Vec<[f32; 3]>,
    pub(super) texture_coordinates: Vec<[f64; 2]>,
    pub(super) indices: Vec<u32>,
}

pub(super) struct Material {
    pub(super) kind: MaterialKind,
    pub(super) color: [f32; 4],
    pub(super) brush: u32,
}

#[derive(Clone, Copy)]
pub(super) enum MaterialKind {
    Diffuse([f32; 4]),
    Specular(f64),
    Emissive,
}

impl Source {
    pub(super) fn dependencies(&self) -> impl Iterator<Item = u32> + '_ {
        self.dependencies.iter().chain(self.children()).copied()
    }

    fn children(&self) -> &[u32] {
        match &self.value {
            Value::ModelGroup { children, .. }
            | Value::Transform(Transform::Group(children))
            | Value::MaterialGroup(children) => children,
            _ => &[],
        }
    }
}

impl ResourceGraph {
    pub(in crate::native_scene::mil) fn apply_three_d(
        &mut self,
        view: MilCommandView<'_>,
    ) -> Result<bool> {
        use MilCommand::*;
        let expected = match view.kind {
            Viewport3dVisualSetCamera
            | Viewport3dVisualSetViewport
            | Viewport3dVisualSet3dChild => {
                self.apply_viewport(view)?;
                return Ok(true);
            }
            Visual3dSetContent
            | Visual3dSetTransform
            | Visual3dRemoveAllChildren
            | Visual3dRemoveChild
            | Visual3dInsertChildAt => {
                self.apply_visual3d(view)?;
                return Ok(true);
            }
            AxisAngleRotation3d => TYPE_AXIS_ANGLE,
            QuaternionRotation3d => TYPE_QUATERNION_ROTATION,
            PerspectiveCamera => TYPE_PERSPECTIVE,
            OrthographicCamera => TYPE_ORTHOGRAPHIC,
            MatrixCamera => TYPE_MATRIX_CAMERA,
            Model3dGroup => TYPE_MODEL_GROUP,
            AmbientLight => TYPE_AMBIENT,
            DirectionalLight => TYPE_DIRECTIONAL,
            PointLight => TYPE_POINT_LIGHT,
            SpotLight => TYPE_SPOT,
            GeometryModel3d => TYPE_GEOMETRY_MODEL,
            MeshGeometry3d => TYPE_MESH,
            MaterialGroup => TYPE_MATERIAL_GROUP,
            DiffuseMaterial => TYPE_DIFFUSE,
            SpecularMaterial => TYPE_SPECULAR,
            EmissiveMaterial => TYPE_EMISSIVE,
            Transform3dGroup => TYPE_TRANSFORM_GROUP,
            TranslateTransform3d => TYPE_TRANSLATE,
            ScaleTransform3d => TYPE_SCALE,
            RotateTransform3d => TYPE_ROTATE,
            MatrixTransform3d => TYPE_MATRIX_TRANSFORM,
            _ => return Ok(false),
        };
        let (children, counts) = match view.kind {
            Model3dGroup => (group_frame(view, 12)?, [0; 4]),
            MaterialGroup | Transform3dGroup => (group_frame(view, 8)?, [0; 4]),
            MeshGeometry3d => (&[][..], mesh_frame(view)?),
            _ => {
                view.exact()?;
                (&[][..], [0; 4])
            }
        };
        let handle = view.word(4)?;
        self.require(handle, expected)?;
        let mut dependencies = Dependencies {
            graph: self,
            handles: Vec::new(),
        };
        let value = match view.kind {
            AxisAngleRotation3d => {
                let angle = view.double(8)?;
                let axis = view.floats(16)?;
                let [axis_animation, angle_animation] = words(view, 28)?;
                dependencies.optional_type(axis_animation, TYPE_VECTOR_3D)?;
                dependencies.optional_type(angle_animation, TYPE_DOUBLE)?;
                if axis_animation == 0 {
                    admit(finite_vector(axis))?;
                }
                if angle_animation == 0 {
                    admit(finite_f32(&[angle]))?;
                }
                Value::Rotation(Rotation::AxisAngle {
                    axis,
                    angle,
                    animations: [axis_animation, angle_animation],
                })
            }
            QuaternionRotation3d => {
                let quaternion = view.floats(8)?;
                let animation = view.word(24)?;
                dependencies.optional_type(animation, TYPE_QUATERNION)?;
                if animation == 0 {
                    admit(finite_vector(quaternion))?;
                }
                Value::Rotation(Rotation::Quaternion {
                    quaternion,
                    animation,
                })
            }
            PerspectiveCamera | OrthographicCamera => projection_camera(view, &mut dependencies)?,
            MatrixCamera => {
                let transform = view.word(136)?;
                dependencies.optional(transform, is_transform)?;
                let view_matrix = matrix(view, 8)?;
                let projection = matrix(view, 72)?;
                Value::Camera {
                    transform,
                    kind: Camera::Matrix {
                        view: view_matrix,
                        projection,
                    },
                }
            }
            Model3dGroup => {
                let transform = view.word(8)?;
                dependencies.optional(transform, is_transform)?;
                let children = self.three_d.group(children, handle, is_model, self)?;
                Value::ModelGroup {
                    transform,
                    children,
                }
            }
            AmbientLight | DirectionalLight | PointLight | SpotLight => {
                Value::Light(light(view, &mut dependencies)?)
            }
            GeometryModel3d => {
                let [transform, mesh, front, back] = words(view, 8)?;
                dependencies.optional(transform, is_transform)?;
                dependencies.optional_type(mesh, TYPE_MESH)?;
                dependencies.optional(front, is_material)?;
                dependencies.optional(back, is_material)?;
                Value::Model(Model {
                    transform,
                    mesh,
                    materials: [front, back],
                })
            }
            MeshGeometry3d => Value::Mesh(mesh(view, counts)?),
            MaterialGroup => {
                Value::MaterialGroup(self.three_d.group(children, handle, is_material, self)?)
            }
            DiffuseMaterial | SpecularMaterial | EmissiveMaterial => {
                Value::Material(material(view, &mut dependencies)?)
            }
            Transform3dGroup => Value::Transform(Transform::Group(self.three_d.group(
                children,
                handle,
                is_transform,
                self,
            )?)),
            TranslateTransform3d => {
                let values = view.doubles(8)?;
                let animations = words(view, 32)?;
                dependencies.static_scalars(&values, &animations)?;
                Value::Transform(Transform::Translate { values, animations })
            }
            ScaleTransform3d => {
                let values = view.doubles(8)?;
                let animations = words(view, 56)?;
                dependencies.static_scalars(&values, &animations)?;
                Value::Transform(Transform::Scale { values, animations })
            }
            RotateTransform3d => {
                let center = view.doubles(8)?;
                let animations = words(view, 32)?;
                let rotation = view.word(44)?;
                dependencies.optional(rotation, is_rotation)?;
                dependencies.static_scalars(&center, &animations)?;
                Value::Transform(Transform::Rotate {
                    center,
                    animations,
                    rotation,
                })
            }
            MatrixTransform3d => Value::Transform(Transform::Matrix(matrix(view, 8)?)),
            _ => unreachable!("only a typed MIL 3D source reaches this dispatch"),
        };
        let source = Arc::new(Source {
            value,
            dependencies: dependencies.handles,
        });
        insert_table(&mut self.three_d.sources, handle, source)?;
        self.advance_three_d(handle);
        Ok(true)
    }

    fn apply_viewport(&mut self, view: MilCommandView<'_>) -> Result<()> {
        use MilCommand::*;
        let view = view.exact()?;
        let handle = view.word(4)?;
        if !matches!(
            &self.require(handle, TYPE_VIEWPORT_3D_VISUAL)?.body,
            Body::Visual(_)
        ) {
            return Err(MilStatus::InvalidHandle);
        }
        let mut viewport = self
            .three_d
            .viewports
            .get(&handle)
            .copied()
            .unwrap_or_default();
        match view.kind {
            Viewport3dVisualSetCamera => {
                let camera = view.word(8)?;
                self.require_optional(camera, is_camera)?;
                viewport.camera = Some(camera);
            }
            Viewport3dVisualSetViewport => {
                let bounds = view.doubles::<4>(8)?;
                let empty = bounds
                    == [
                        f64::INFINITY,
                        f64::INFINITY,
                        f64::NEG_INFINITY,
                        f64::NEG_INFINITY,
                    ];
                admit(empty || (finite_f32(&bounds) && bounds[2] >= 0.0 && bounds[3] >= 0.0))?;
                viewport.viewport = Some(bounds);
            }
            Viewport3dVisualSet3dChild => {
                let child = view.word(8)?;
                self.require_optional(child, |kind| kind == TYPE_VISUAL_3D)?;
                if child != 0 && self.three_d.has_other_parent(handle, child) {
                    return Err(MilStatus::InvalidGraph);
                }
                viewport.child = Some(child);
            }
            _ => unreachable!("only viewport commands reach viewport mutation"),
        }
        insert_table(&mut self.three_d.viewports, handle, viewport)?;
        self.advance_three_d(handle);
        Ok(())
    }

    fn apply_visual3d(&mut self, view: MilCommandView<'_>) -> Result<()> {
        use MilCommand::*;
        let view = view.exact()?;
        let handle = view.word(4)?;
        self.require(handle, TYPE_VISUAL_3D)?;
        let mut visual = match self.three_d.visuals.get(&handle) {
            Some(v) => Visual3d {
                content: v.content,
                transform: v.transform,
                children: copy_slice(&v.children)?,
            },
            None => Visual3d::default(),
        };
        match view.kind {
            Visual3dSetContent => {
                visual.content = view.word(8)?;
                self.require_optional(visual.content, is_model)?;
            }
            Visual3dSetTransform => {
                visual.transform = view.word(8)?;
                self.require_optional(visual.transform, is_transform)?;
            }
            Visual3dRemoveAllChildren => visual.children.clear(),
            Visual3dRemoveChild => {
                let child = view.word(8)?;
                self.require(child, TYPE_VISUAL_3D)?;
                let index = visual
                    .children
                    .iter()
                    .position(|&entry| entry == child)
                    .ok_or(MilStatus::InvalidGraph)?;
                visual.children.remove(index);
            }
            Visual3dInsertChildAt => {
                let child = view.word(8)?;
                let index = view.word(12)? as usize;
                self.require(child, TYPE_VISUAL_3D)?;
                if index > visual.children.len()
                    || visual.children.contains(&child)
                    || self.three_d.reaches(child, handle)?
                    || self.three_d.has_other_parent(handle, child)
                {
                    return Err(MilStatus::InvalidGraph);
                }
                reserve(&mut visual.children, 1)?;
                visual.children.insert(index, child);
            }
            _ => unreachable!("only Visual3D commands reach visual mutation"),
        }
        insert_table(&mut self.three_d.visuals, handle, Arc::new(visual))?;
        self.advance_three_d(handle);
        Ok(())
    }

    fn advance_three_d(&mut self, handle: u32) {
        let generation = &mut self
            .resources
            .get_mut(&handle)
            .expect("validated 3D source stays owned during publication")
            .generation;
        *generation = generation.saturating_add(1);
    }
}

impl Graph {
    fn children(&self, handle: u32) -> &[u32] {
        if let Some(visual) = self.visuals.get(&handle) {
            &visual.children
        } else {
            self.sources
                .get(&handle)
                .map_or(&[], |source| source.children())
        }
    }

    fn has_other_parent(&self, parent: u32, child: u32) -> bool {
        self.visuals
            .iter()
            .any(|(&owner, v)| owner != parent && v.children.contains(&child))
            || self
                .viewports
                .iter()
                .any(|(&owner, v)| owner != parent && v.child == Some(child))
    }

    fn reaches(&self, start: u32, target: u32) -> Result<bool> {
        if start == target {
            return Ok(true);
        }
        if self.children(start).is_empty() {
            return Ok(false);
        }
        let mut visited = HashSet::new();
        let mut pending = Vec::new();
        reserve(&mut pending, 1)?;
        pending.push(start);
        while let Some(node) = pending.pop() {
            if node == target {
                return Ok(true);
            }
            let children = self.children(node);
            if children.is_empty() || visited.contains(&node) {
                continue;
            }
            visited
                .try_reserve(1)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            visited.insert(node);
            reserve(&mut pending, children.len())?;
            pending.extend(children.iter().rev().copied());
        }
        Ok(false)
    }

    fn group(
        &self,
        payload: &[u8],
        owner: u32,
        admits: fn(u32) -> bool,
        graph: &ResourceGraph,
    ) -> Result<Vec<u32>> {
        let mut children = Vec::new();
        reserve(&mut children, payload.len() / 4)?;
        for bytes in payload.chunks_exact(4) {
            let child = u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
            if child == 0 {
                return Err(MilStatus::InvalidHandle);
            }
            graph.require_optional(child, admits)?;
            if self.reaches(child, owner)? {
                return Err(MilStatus::InvalidGraph);
            }
            children.push(child);
        }
        Ok(children)
    }
}

struct Dependencies<'a> {
    graph: &'a ResourceGraph,
    handles: Vec<u32>,
}

impl Dependencies<'_> {
    fn optional(&mut self, handle: u32, accepts: impl FnOnce(u32) -> bool) -> Result<()> {
        if handle != 0 {
            self.graph.require_optional(handle, accepts)?;
            reserve(&mut self.handles, 1)?;
            self.handles.push(handle);
        }
        Ok(())
    }

    fn optional_type(&mut self, handle: u32, kind: u32) -> Result<()> {
        self.optional(handle, |candidate| candidate == kind)
    }

    fn static_scalars(&mut self, values: &[f64], animations: &[u32]) -> Result<()> {
        for (&value, &animation) in values.iter().zip(animations) {
            self.optional_type(animation, TYPE_DOUBLE)?;
            if animation == 0 {
                admit(finite_f32(&[value]))?;
            }
        }
        Ok(())
    }
}

fn projection_camera(
    view: MilCommandView<'_>,
    dependencies: &mut Dependencies<'_>,
) -> Result<Value> {
    let values = view.doubles::<3>(8)?;
    let position = view.floats(32)?;
    let transform = view.word(44)?;
    let look = view.floats(48)?;
    let up = view.floats(64)?;
    let animations = [
        view.word(60)?,
        view.word(76)?,
        view.word(80)?,
        view.word(84)?,
        view.word(88)?,
        view.word(92)?,
    ];
    dependencies.optional(transform, is_transform)?;
    for (animation, kind) in animations.into_iter().zip([
        TYPE_DOUBLE,
        TYPE_DOUBLE,
        TYPE_POINT_3D,
        TYPE_VECTOR_3D,
        TYPE_VECTOR_3D,
        TYPE_DOUBLE,
    ]) {
        dependencies.optional_type(animation, kind)?;
    }
    admit(
        (animations[0] != 0 || finite_f32(&[values[0]]))
            && (animations[1] != 0 || finite_f32(&[values[1]]) || values[1] == f64::INFINITY)
            && (animations[2] != 0 || finite_vector(position))
            && (animations[3] != 0 || finite_vector(look))
            && (animations[4] != 0 || finite_vector(up))
            && (animations[5] != 0 || finite_f32(&[values[2]])),
    )?;
    Ok(Value::Camera {
        transform,
        kind: Camera::Projection {
            perspective: view.kind == MilCommand::PerspectiveCamera,
            values,
            position,
            look,
            up,
            animations,
        },
    })
}

fn light(view: MilCommandView<'_>, dependencies: &mut Dependencies<'_>) -> Result<Light> {
    use MilCommand::*;
    let mut light = Light {
        color: view.floats(8)?,
        ..Default::default()
    };
    match view.kind {
        AmbientLight => {
            light.kind = LIGHT_3D_AMBIENT;
            light.transform = view.word(24)?;
            light.animations[0] = view.word(28)?;
        }
        DirectionalLight => {
            light.kind = LIGHT_3D_DIRECTIONAL;
            light.direction = view.floats(24)?;
            light.transform = view.word(36)?;
            light.animations[0] = view.word(40)?;
            light.animations[6] = view.word(44)?;
        }
        PointLight => {
            light.kind = LIGHT_3D_POINT;
            light.attenuation = view.doubles(24)?;
            light.position = view.floats(56)?;
            light.transform = view.word(68)?;
            light.animations[..6].copy_from_slice(&words::<6>(view, 72)?);
        }
        SpotLight => {
            light.kind = LIGHT_3D_SPOT;
            light.attenuation = view.doubles(24)?;
            light.cones = view.doubles(56)?;
            light.position = view.floats(72)?;
            light.transform = view.word(84)?;
            light.direction = view.floats(88)?;
            light.animations = words(view, 100)?;
        }
        _ => unreachable!("only the four original light kinds reach light decoding"),
    }
    dependencies.optional(light.transform, is_transform)?;
    for (animation, kind) in light.animations.into_iter().zip([
        TYPE_COLOR,
        TYPE_POINT_3D,
        TYPE_DOUBLE,
        TYPE_DOUBLE,
        TYPE_DOUBLE,
        TYPE_DOUBLE,
        TYPE_VECTOR_3D,
        TYPE_DOUBLE,
        TYPE_DOUBLE,
    ]) {
        dependencies.optional_type(animation, kind)?;
    }
    let animations = light.animations;
    admit(
        (animations[0] != 0 || finite_vector(light.color))
            && (animations[1] != 0 || finite_vector(light.position))
            && (animations[6] != 0 || finite_vector(light.direction)),
    )?;
    for (index, value) in light.attenuation.into_iter().chain(light.cones).enumerate() {
        let animation = if index < 4 {
            animations[index + 2]
        } else {
            animations[index + 3]
        };
        admit(animation != 0 || finite_f32(&[value]) || (index == 0 && value == f64::INFINITY))?;
    }
    Ok(light)
}

fn material(view: MilCommandView<'_>, dependencies: &mut Dependencies<'_>) -> Result<Material> {
    use MilCommand::*;
    let brush = view.word(match view.kind {
        DiffuseMaterial => 40,
        SpecularMaterial => 32,
        EmissiveMaterial => 24,
        _ => unreachable!("only original material leaves reach material decoding"),
    })?;
    dependencies.optional(brush, is_brush)?;
    let color = view.floats(8)?;
    let kind = match view.kind {
        DiffuseMaterial => {
            let ambient = view.floats(24)?;
            admit(finite_vector(ambient))?;
            MaterialKind::Diffuse(ambient)
        }
        SpecularMaterial => {
            let power = view.double(24)?;
            admit(finite_f32(&[power]) && power >= 0.0)?;
            MaterialKind::Specular(power)
        }
        EmissiveMaterial => MaterialKind::Emissive,
        _ => unreachable!("only original material leaves reach material decoding"),
    };
    admit(finite_vector(color))?;
    Ok(Material { kind, color, brush })
}

fn group_frame(view: MilCommandView<'_>, size_offset: usize) -> Result<&[u8]> {
    let header = view.kind.fixed_header_size();
    let size = view.word(size_offset)? as usize;
    let payload = view.packet.get(header..).ok_or(MilStatus::MalformedBatch)?;
    admit(size.is_multiple_of(4) && size / 4 <= MAX_PATH_RECORDS && size == payload.len())?;
    Ok(payload)
}

fn mesh_frame(view: MilCommandView<'_>) -> Result<[usize; 4]> {
    let header = view.kind.fixed_header_size();
    let sizes = words::<4>(view, 8)?.map(|v| v as usize);
    let strides = [12, 12, 16, 4];
    let payload: u64 = sizes.into_iter().map(|size| size as u64).sum();
    admit(
        view.packet
            .len()
            .checked_sub(header)
            .map(|size| size as u64)
            == Some(payload),
    )?;
    let mut counts = [0; 4];
    for (index, (size, stride)) in sizes.into_iter().zip(strides).enumerate() {
        admit(size % stride == 0)?;
        counts[index] = size / stride;
    }
    Ok(counts)
}

fn mesh(view: MilCommandView<'_>, counts: [usize; 4]) -> Result<Mesh> {
    if counts.into_iter().any(|count| count > MAX_PATH_RECORDS) {
        return Err(MilStatus::CapacityExceeded);
    }
    let [positions, normals, texture_coordinates, indices] = counts;
    let mut offset = view.kind.fixed_header_size();
    Ok(Mesh {
        positions: records(&mut offset, positions, 12, |offset| {
            let vector = view.floats(offset)?;
            admit(finite_vector(vector))?;
            Ok(vector)
        })?,
        normals: records(&mut offset, normals, 12, |offset| {
            let vector = view.floats(offset)?;
            admit(finite_vector(vector))?;
            Ok(vector)
        })?,
        texture_coordinates: records(&mut offset, texture_coordinates, 16, |offset| {
            let point = view.doubles(offset)?;
            admit(finite_f32(&point))?;
            Ok(point)
        })?,
        indices: records(&mut offset, indices, 4, |offset| view.word(offset))?,
    })
}

fn records<T>(
    offset: &mut usize,
    count: usize,
    stride: usize,
    mut read: impl FnMut(usize) -> Result<T>,
) -> Result<Vec<T>> {
    let mut records = Vec::new();
    reserve(&mut records, count)?;
    for _ in 0..count {
        records.push(read(*offset)?);
        *offset += stride;
    }
    Ok(records)
}

fn matrix(view: MilCommandView<'_>, offset: usize) -> Result<wire::Matrix4x4> {
    let matrix = wire::Matrix4x4::read(view.packet.get(offset..).ok_or(MilStatus::MalformedBatch)?)
        .ok_or(MilStatus::MalformedBatch)?;
    admit(math::finite_matrix(matrix))?;
    Ok(matrix)
}

fn words<const N: usize>(view: MilCommandView<'_>, offset: usize) -> Result<[u32; N]> {
    let mut words = [0; N];
    for (index, target) in words.iter_mut().enumerate() {
        *target = view.word(offset + index * 4)?;
    }
    Ok(words)
}

fn admit(condition: bool) -> Result<()> {
    if condition {
        Ok(())
    } else {
        Err(MilStatus::MalformedBatch)
    }
}

fn finite_vector<const N: usize>(value: [f32; N]) -> bool {
    value.into_iter().all(f32::is_finite)
}

fn is_rotation(kind: u32) -> bool {
    matches!(kind, TYPE_AXIS_ANGLE | TYPE_QUATERNION_ROTATION)
}
fn is_camera(kind: u32) -> bool {
    matches!(
        kind,
        TYPE_PERSPECTIVE | TYPE_ORTHOGRAPHIC | TYPE_MATRIX_CAMERA
    )
}
fn is_transform(kind: u32) -> bool {
    (TYPE_TRANSFORM_GROUP..=TYPE_MATRIX_TRANSFORM).contains(&kind)
}
fn is_model(kind: u32) -> bool {
    matches!(
        kind,
        TYPE_MODEL_GROUP
            | TYPE_AMBIENT
            | TYPE_DIRECTIONAL
            | TYPE_POINT_LIGHT
            | TYPE_SPOT
            | TYPE_GEOMETRY_MODEL
    )
}
pub(super) fn is_light(kind: u32) -> bool {
    matches!(
        kind,
        TYPE_AMBIENT | TYPE_DIRECTIONAL | TYPE_POINT_LIGHT | TYPE_SPOT
    )
}
pub(super) fn is_material(kind: u32) -> bool {
    (TYPE_MATERIAL_GROUP..=TYPE_EMISSIVE).contains(&kind)
}
