//! Original light-first visual traversal and layered material mesh lowering.
use super::{
    math::{Matrix, normalize},
    packet::{Light, Material, MaterialKind, Model, Value},
    *,
};
use crate::native_scene::mil::{TYPE_COLOR, TYPE_SOLID_BRUSH, color};

const PATH_SIZE: usize = MAX_VISUAL_DEPTH + 1;
const IDENTITY_2D: [f64; 6] = [1.0, 0.0, 0.0, 1.0, 0.0, 0.0];

#[derive(Clone, Copy)]
enum Pass {
    Lights,
    Meshes,
}

struct Traversal {
    visuals: [u32; PATH_SIZE],
    models: [u32; PATH_SIZE],
}

impl ResourceGraph {
    pub(super) fn build_canonical_viewport3d_scene(&self, root: u32) -> Result<Scene> {
        let mut scene = Scene::default();
        let mut traversal = Traversal {
            visuals: [0; PATH_SIZE],
            models: [0; PATH_SIZE],
        };
        for pass in [Pass::Lights, Pass::Meshes] {
            self.walk_visual_3d(root, Matrix::IDENTITY, 0, pass, &mut traversal, &mut scene)?;
        }
        Ok(scene)
    }

    fn walk_visual_3d(
        &self,
        handle: u32,
        parent: Matrix,
        depth: usize,
        pass: Pass,
        traversal: &mut Traversal,
        scene: &mut Scene,
    ) -> Result<()> {
        enter(&mut traversal.visuals, depth, handle)?;
        let visual = self
            .three_d
            .visuals
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        let effective = self.transform_3d(visual.transform)?.compose(parent);
        if visual.content != 0 {
            self.walk_model_3d(
                visual.content,
                effective,
                depth + 1,
                0,
                pass,
                &mut traversal.models,
                scene,
            )?;
        }
        for &child in &visual.children {
            self.walk_visual_3d(child, effective, depth + 1, pass, traversal, scene)?;
        }
        Ok(())
    }

    fn walk_model_3d(
        &self,
        handle: u32,
        parent: Matrix,
        depth: usize,
        model_depth: usize,
        pass: Pass,
        active: &mut [u32; PATH_SIZE],
        scene: &mut Scene,
    ) -> Result<()> {
        use super::packet::{TYPE_GEOMETRY_MODEL, TYPE_MODEL_GROUP, is_light};
        if depth > MAX_VISUAL_DEPTH {
            return Err(MilStatus::InvalidGraph);
        }
        enter(active, model_depth, handle)?;
        let kind = self
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?
            .kind;
        match (kind, pass) {
            (TYPE_MODEL_GROUP, _) => {
                let Value::ModelGroup {
                    transform,
                    children,
                } = self.source_3d(handle)?
                else {
                    return Err(MilStatus::InvalidHandle);
                };
                let effective = self.transform_3d(*transform)?.compose(parent);
                for &child in children {
                    self.walk_model_3d(
                        child,
                        effective,
                        depth + 1,
                        model_depth + 1,
                        pass,
                        active,
                        scene,
                    )?;
                }
            }
            (TYPE_GEOMETRY_MODEL, Pass::Meshes) => {
                let Value::Model(model) = self.source_3d(handle)? else {
                    return Err(MilStatus::InvalidHandle);
                };
                self.append_geometry_model_3d(model, parent, scene)?;
            }
            (TYPE_GEOMETRY_MODEL, Pass::Lights) => {}
            (kind, Pass::Lights) if is_light(kind) => {
                if scene.lights.len() >= SCENE_MAX_3D_LIGHTS_PER_MESH as usize {
                    return Err(MilStatus::UnsupportedCommand);
                }
                let Value::Light(light) = self.source_3d(handle)? else {
                    return Err(MilStatus::InvalidHandle);
                };
                let light = self.resolve_light_3d(light, parent)?;
                reserve(&mut scene.lights, 1)?;
                scene.lights.push(light);
            }
            (kind, Pass::Meshes) if is_light(kind) => {}
            _ => return Err(MilStatus::InvalidHandle),
        }
        Ok(())
    }

    fn resolve_light_3d(&self, light: &Light, parent: Matrix) -> Result<wire::Light3d> {
        let animations = light.animations;
        let mut rgba = light.color;
        if animations[0] != 0 {
            rgba = self.record(animations[0], TYPE_COLOR)?.view().floats(8)?;
        }
        if !rgba.into_iter().all(f32::is_finite) {
            return Err(MilStatus::InvalidGraph);
        }
        let transform = self.transform_3d(light.transform)?.compose(parent);
        let mut native = wire::Light3d {
            struct_size: wire::Light3d::WIRE_SIZE as u32,
            kind: light.kind,
            color: color(rgba),
            ..Default::default()
        };
        if matches!(light.kind, LIGHT_3D_DIRECTIONAL | LIGHT_3D_SPOT) {
            let mut direction =
                transform.vector(self.animated_xyz(light.direction, animations[6], false)?)?;
            if !normalize(&mut direction) {
                return Err(MilStatus::InvalidGraph);
            }
            native.direction_inner_cos = float4(direction, 0.0);
        }
        if matches!(light.kind, LIGHT_3D_POINT | LIGHT_3D_SPOT) {
            let position =
                transform.point(self.animated_xyz(light.position, animations[1], true)?)?;
            let [range, constant, linear, quadratic] = [
                self.animated_double(light.attenuation[0], animations[2])?,
                self.animated_double(light.attenuation[1], animations[3])?,
                self.animated_double(light.attenuation[2], animations[4])?,
                self.animated_double(light.attenuation[3], animations[5])?,
            ];
            let coefficients = [constant, linear, quadratic];
            let infinite_range = range == f64::INFINITY;
            if (!infinite_range && !finite_f32(&[range]))
                || range <= 0.0
                || !finite_f32(&coefficients)
                || coefficients
                    .into_iter()
                    .any(|coefficient| coefficient < 0.0)
                || coefficients == [0.0; 3]
            {
                return Err(MilStatus::InvalidGraph);
            }
            let range = if infinite_range {
                f32::MAX
            } else {
                range as f32
            };
            native.position_range = float4(position, range);
            native.attenuation_outer_cos = float4(coefficients.map(|value| value as f32), 0.0);
        }
        if light.kind == LIGHT_3D_SPOT {
            let outer = self.animated_double(light.cones[0], animations[7])?;
            let inner = self.animated_double(light.cones[1], animations[8])?;
            if !(0.0..=180.0).contains(&outer) || !(0.0..=180.0).contains(&inner) {
                return Err(MilStatus::InvalidGraph);
            }
            let inner = inner.min(outer);
            native.direction_inner_cos.w = (inner * std::f64::consts::PI / 360.0).cos() as f32;
            native.attenuation_outer_cos.w = (outer * std::f64::consts::PI / 360.0).cos() as f32;
        }
        if values::light_3d(&native) {
            Ok(native)
        } else {
            Err(MilStatus::InvalidGraph)
        }
    }

    fn append_geometry_model_3d(
        &self,
        model: &Model,
        parent: Matrix,
        scene: &mut Scene,
    ) -> Result<()> {
        if model.mesh == 0 || model.materials == [0; 2] {
            return Ok(());
        }
        let Value::Mesh(source) = self.source_3d(model.mesh)? else {
            return Err(MilStatus::InvalidHandle);
        };
        let mut vertex_count = source.positions.len();
        if vertex_count == 0 {
            return Ok(());
        }
        let mut indices = Vec::new();
        if source.indices.is_empty() {
            vertex_count -= vertex_count % 3;
            reserve(&mut indices, vertex_count)?;
            indices.extend(0..vertex_count as u32);
        } else {
            let valid = source
                .indices
                .iter()
                .position(|&index| index as usize >= vertex_count)
                .unwrap_or(source.indices.len());
            let complete = valid - valid % 3;
            indices = copy_slice(&source.indices[..complete])?;
        }
        if vertex_count < 3 || indices.len() < 3 {
            return Ok(());
        }
        let mut materials = [Vec::new(), Vec::new()];
        let mut active = [0; PATH_SIZE];
        for (materials, handle) in materials.iter_mut().zip(model.materials) {
            self.collect_materials_3d(handle, materials, &mut active, 0)?;
        }
        if materials.iter().all(Vec::is_empty) {
            return Ok(());
        }

        let model_transform = self.transform_3d(model.transform)?.compose(parent);
        let normal_transform = model_transform.inverse()?.transpose();
        let mut normals = Vec::new();
        reserve(&mut normals, vertex_count)?;
        normals.resize(vertex_count, [0.0; 3]);
        if source.normals.len() < vertex_count {
            for triangle in indices.chunks_exact(3) {
                let first = source.positions[triangle[0] as usize];
                let second = source.positions[triangle[1] as usize];
                let third = source.positions[triangle[2] as usize];
                let [a, b, c] = std::array::from_fn(|i| first[i] - second[i]);
                let [x, y, z] = std::array::from_fn(|i| first[i] - third[i]);
                let mut face = [b * z - c * y, c * x - a * z, a * y - b * x];
                normalize(&mut face);
                for &vertex in triangle {
                    for (normal, value) in normals[vertex as usize].iter_mut().zip(face) {
                        *normal += value;
                    }
                }
            }
        }
        let supplied = source.normals.len().min(vertex_count);
        normals[..supplied].copy_from_slice(&source.normals[..supplied]);
        for normal in &mut normals {
            normalize(normal);
        }

        let vertex_offset = count_u32(scene.vertices.len())?;
        let index_offset = count_u32(scene.indices.len())?;
        reserve(&mut scene.vertices, vertex_count)?;
        reserve(&mut scene.indices, indices.len())?;
        for (index, ([x, y, z], [nx, ny, nz])) in
            source.positions.iter().copied().zip(normals).enumerate()
        {
            let [u, v] = source
                .texture_coordinates
                .get(index)
                .copied()
                .unwrap_or([0.0; 2]);
            scene.vertices.push(wire::Mesh3dVertex {
                position: wire::Point3d {
                    x,
                    y,
                    z,
                    reserved: 0.0,
                },
                normal: wire::Point3d {
                    x: nx,
                    y: ny,
                    z: nz,
                    reserved: 0.0,
                },
                texture_coordinate: wire::Point {
                    x: u as f32,
                    y: v as f32,
                },
                ..Default::default()
            });
        }
        let index_count = count_u32(indices.len())?;
        scene.indices.extend(indices);
        let mesh = wire::Mesh3d {
            struct_size: wire::Mesh3d::WIRE_SIZE as u32,
            topology: MESH_3D_TRIANGLES,
            render_mode: MESH_3D_SOLID,
            vertex_offset,
            vertex_count: count_u32(vertex_count)?,
            index_offset,
            index_count,
            model_transform: model_transform.wire(),
            normal_transform: normal_transform.wire(),
            light_direction: float4([0.0, 0.0, -1.0], 0.0),
            specular_color: float4([0.0; 3], 1.0),
            material_ambient: float4([0.0; 3], 1.0),
            opacity: 1.0,
            shading_mode: 1,
            light_count: count_u32(scene.lights.len())?,
            ..Default::default()
        };
        for (side, handles) in materials.into_iter().enumerate() {
            for handle in handles {
                let Value::Material(material) = self.source_3d(handle)? else {
                    return Err(MilStatus::InvalidHandle);
                };
                self.append_material_3d_pass(material, side == 1, mesh, scene)?;
            }
        }
        Ok(())
    }

    fn collect_materials_3d(
        &self,
        handle: u32,
        handles: &mut Vec<u32>,
        active: &mut [u32; PATH_SIZE],
        depth: usize,
    ) -> Result<()> {
        use super::packet::{TYPE_MATERIAL_GROUP, is_material};
        if handle == 0 {
            return Ok(());
        }
        enter(active, depth, handle)?;
        let kind = self
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?
            .kind;
        if !is_material(kind) {
            return Err(MilStatus::InvalidHandle);
        }
        if kind == TYPE_MATERIAL_GROUP {
            let Value::MaterialGroup(children) = self.source_3d(handle)? else {
                return Err(MilStatus::InvalidHandle);
            };
            for &child in children {
                self.collect_materials_3d(child, handles, active, depth + 1)?;
            }
        } else {
            reserve(handles, 1)?;
            handles.push(handle);
        }
        Ok(())
    }

    fn append_material_3d_pass(
        &self,
        material: &Material,
        back: bool,
        mut mesh: wire::Mesh3d,
        scene: &mut Scene,
    ) -> Result<()> {
        if material.brush == 0 {
            return Ok(());
        }
        mesh.flags = if back {
            MESH_3D_BACK_FACE
        } else {
            MESH_3D_FRONT_FACE
        };
        mesh.color = color([0.0, 0.0, 0.0, 1.0]);
        let [red, green, blue, alpha] = material.color;
        let (brush, tint) = match self.resources.get(&material.brush) {
            Some(resource)
                if resource.kind == TYPE_SOLID_BRUSH
                    && matches!(&resource.body, Body::Record(_)) =>
            {
                let (brush, opacity) = self.solid_brush(material.brush)?;
                mesh.opacity = opacity as f32 * brush.a * alpha;
                let mut white = wire::Brush {
                    kind: SCENE_BRUSH_SOLID,
                    opacity: 1.0,
                    coordinate_transform0: [1.0, 0.0, 0.0, 0.0],
                    coordinate_transform1: [0.0, 1.0, 0.0, 0.0],
                    ..Default::default()
                };
                white.colors[0] = color([1.0; 4]);
                (white, [brush.r * red, brush.g * green, brush.b * blue])
            }
            _ => {
                let (mut brush, stops) =
                    self.gradient_brush(material.brush, [0.0, 0.0, 1.0, 1.0], IDENTITY_2D)?;
                brush.stop_offset = brush
                    .stop_offset
                    .checked_add(count_u32(scene.gradient_stops.len())?)
                    .ok_or(MilStatus::CapacityExceeded)?;
                reserve(&mut scene.gradient_stops, stops.len())?;
                scene.gradient_stops.extend(stops);
                mesh.opacity = alpha;
                (brush, [red, green, blue])
            }
        };
        match material.kind {
            MaterialKind::Specular(power) => {
                mesh.flags |= MESH_3D_SPECULAR_MATERIAL;
                mesh.specular_color = float4(tint, power.max(0.001) as f32);
            }
            MaterialKind::Diffuse([r, g, b, _]) => {
                mesh.color = color([tint[0], tint[1], tint[2], 1.0]);
                mesh.material_ambient = float4([r, g, b], 1.0);
            }
            MaterialKind::Emissive => {
                mesh.color = color([tint[0], tint[1], tint[2], 1.0]);
                mesh.shading_mode = 0;
            }
        }
        if !values::mesh_3d(
            &mesh,
            scene.vertices.len(),
            scene.indices.len(),
            scene.lights.len(),
        ) {
            return Err(MilStatus::InvalidGraph);
        }
        reserve(&mut scene.meshes, 1)?;
        reserve(&mut scene.materials, 1)?;
        scene.meshes.push(mesh);
        scene.materials.push(brush);
        Ok(())
    }
}

fn enter(active: &mut [u32; PATH_SIZE], depth: usize, handle: u32) -> Result<()> {
    if depth >= active.len() || active[..depth].contains(&handle) {
        return Err(MilStatus::InvalidGraph);
    }
    active[depth] = handle;
    Ok(())
}

fn count_u32(count: usize) -> Result<u32> {
    u32::try_from(count).map_err(|_| MilStatus::CapacityExceeded)
}

fn float4([x, y, z]: [f32; 3], w: f32) -> wire::Float4 {
    wire::Float4 { x, y, z, w }
}
