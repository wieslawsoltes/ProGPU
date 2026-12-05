//! Original MIL row-vector transform, rotation and camera arithmetic.
use super::{
    packet::{Camera, Rotation, Transform, Value},
    *,
};
use crate::native_scene::mil::{TYPE_POINT_3D, TYPE_QUATERNION, TYPE_VECTOR_3D};

#[derive(Clone, Copy)]
pub(super) struct Matrix(pub(super) [[f32; 4]; 4]);

impl Matrix {
    pub(super) const IDENTITY: Self = Self([
        [1.0, 0.0, 0.0, 0.0],
        [0.0, 1.0, 0.0, 0.0],
        [0.0, 0.0, 1.0, 0.0],
        [0.0, 0.0, 0.0, 1.0],
    ]);

    fn from_wire(value: wire::Matrix4x4) -> Self {
        Self([
            [value.m11, value.m12, value.m13, value.m14],
            [value.m21, value.m22, value.m23, value.m24],
            [value.m31, value.m32, value.m33, value.m34],
            [value.m41, value.m42, value.m43, value.m44],
        ])
    }

    pub(super) fn wire(self) -> wire::Matrix4x4 {
        let [
            [m11, m12, m13, m14],
            [m21, m22, m23, m24],
            [m31, m32, m33, m34],
            [m41, m42, m43, m44],
        ] = self.0;
        wire::Matrix4x4 {
            m11,
            m12,
            m13,
            m14,
            m21,
            m22,
            m23,
            m24,
            m31,
            m32,
            m33,
            m34,
            m41,
            m42,
            m43,
            m44,
        }
    }

    fn finite(self) -> bool {
        self.0.into_iter().flatten().all(f32::is_finite)
    }

    pub(super) fn compose(self, right: Self) -> Self {
        let mut result = [[0.0; 4]; 4];
        for (row, values) in result.iter_mut().enumerate() {
            for (column, value) in values.iter_mut().enumerate() {
                for inner in 0..4 {
                    *value += self.0[row][inner] * right.0[inner][column];
                }
            }
        }
        Self(result)
    }

    pub(super) fn transpose(self) -> Self {
        Self(std::array::from_fn(|row| {
            std::array::from_fn(|column| self.0[column][row])
        }))
    }

    pub(super) fn inverse(self) -> Result<Self> {
        if !self.finite() {
            return Err(MilStatus::InvalidGraph);
        }
        let mut rows = [[0.0; 8]; 4];
        for (index, row) in rows.iter_mut().enumerate() {
            row[..4].copy_from_slice(&self.0[index].map(f64::from));
            row[4 + index] = 1.0;
        }
        for column in 0..4 {
            let mut pivot = column;
            let mut magnitude = rows[pivot][column].abs();
            for (index, row) in rows.iter().enumerate().skip(column + 1) {
                let candidate = row[column].abs();
                if candidate > magnitude {
                    pivot = index;
                    magnitude = candidate;
                }
            }
            if magnitude <= 0.0 || !magnitude.is_finite() {
                return Err(MilStatus::InvalidGraph);
            }
            rows.swap(column, pivot);
            let divisor = rows[column][column];
            for value in &mut rows[column] {
                *value /= divisor;
            }
            let normalized = rows[column];
            for (index, row) in rows.iter_mut().enumerate() {
                if index == column {
                    continue;
                }
                let factor = row[column];
                for (value, normalized) in row.iter_mut().zip(normalized) {
                    *value -= factor * normalized;
                }
            }
        }
        let mut inverse = [[0.0; 4]; 4];
        for (target, row) in inverse.iter_mut().zip(rows) {
            let values = &row[4..];
            if !finite_f32(values) {
                return Err(MilStatus::InvalidGraph);
            }
            for (target, &value) in target.iter_mut().zip(values) {
                *target = value as f32;
            }
        }
        Ok(Self(inverse))
    }

    pub(super) fn vector(self, [x, y, z]: [f32; 3]) -> Result<[f32; 3]> {
        admit_xyz(std::array::from_fn(|column| {
            x * self.0[0][column] + y * self.0[1][column] + z * self.0[2][column]
        }))
    }

    pub(super) fn point(self, [x, y, z]: [f32; 3]) -> Result<[f32; 3]> {
        let [x, y, z, w] = std::array::from_fn(|column| {
            x * self.0[0][column]
                + y * self.0[1][column]
                + z * self.0[2][column]
                + self.0[3][column]
        });
        if ![x, y, z, w].into_iter().all(f32::is_finite) || w == 0.0 {
            return Err(MilStatus::InvalidGraph);
        }
        admit_xyz([x / w, y / w, z / w])
    }

    fn origin(self) -> Result<[f32; 3]> {
        let [x, y, z, w] = self.0[3];
        if !w.is_finite() || w == 0.0 {
            return Err(MilStatus::InvalidGraph);
        }
        admit_xyz([x / w, y / w, z / w])
    }
}

pub(super) fn finite_matrix(value: wire::Matrix4x4) -> bool {
    Matrix::from_wire(value).finite()
}

pub(super) fn normalize(value: &mut [f32; 3]) -> bool {
    let [x, y, z] = *value;
    let squared = x * x + y * y + z * z;
    if squared <= f32::MIN_POSITIVE || !squared.is_finite() {
        *value = [0.0; 3];
        return false;
    }
    let inverse = 1.0 / squared.sqrt();
    *value = value.map(|component| component * inverse);
    value.iter().copied().all(f32::is_finite)
}

fn admit_xyz(value: [f32; 3]) -> Result<[f32; 3]> {
    if value.into_iter().all(f32::is_finite) {
        Ok(value)
    } else {
        Err(MilStatus::InvalidGraph)
    }
}

impl ResourceGraph {
    pub(super) fn resolve_camera3d(&self, handle: u32, aspect: f64) -> Result<wire::Camera3d> {
        let Value::Camera { transform, kind } = self.source_3d(handle)? else {
            return Err(MilStatus::InvalidHandle);
        };
        if !finite_f32(&[aspect]) || aspect <= 0.0 {
            return Err(MilStatus::InvalidGraph);
        }
        let (mut view, projection) = match *kind {
            Camera::Matrix { view, projection } => {
                (Matrix::from_wire(view), Matrix::from_wire(projection))
            }
            Camera::Projection {
                perspective,
                values: [near, far, size],
                position,
                look,
                up,
                animations,
            } => {
                let position = self.animated_xyz(position, animations[2], true)?;
                let look = self.animated_xyz(look, animations[3], false)?;
                let up = self.animated_xyz(up, animations[4], false)?;
                let view = look_at(position, look, up)?;
                let near = self.animated_double(near, animations[0])?;
                let far = self.animated_double(far, animations[1])?;
                let size = self.animated_double(size, animations[5])?;
                (view, projection(perspective, near, far, size, aspect)?)
            }
        };
        if !view.finite() || !projection.finite() {
            return Err(MilStatus::InvalidGraph);
        }
        if *transform != 0 {
            view = self.transform_3d(*transform)?.inverse()?.compose(view);
        }
        let [x, y, z] = view.inverse()?.origin()?;
        let camera = wire::Camera3d {
            struct_size: wire::Camera3d::WIRE_SIZE as u32,
            projection: projection.wire(),
            view: view.wire(),
            camera_position: wire::Point3d {
                x,
                y,
                z,
                reserved: 0.0,
            },
            ..Default::default()
        };
        if values::camera_3d(&camera) {
            Ok(camera)
        } else {
            Err(MilStatus::InvalidGraph)
        }
    }

    pub(super) fn source_3d(&self, handle: u32) -> Result<&Value> {
        self.three_d
            .sources
            .get(&handle)
            .map(|source| &source.value)
            .ok_or(MilStatus::InvalidHandle)
    }

    pub(super) fn transform_3d(&self, handle: u32) -> Result<Matrix> {
        if handle == 0 {
            return Ok(Matrix::IDENTITY);
        }
        self.transform_3d_core(handle, &mut [0; MAX_VISUAL_DEPTH], 0)
    }

    fn transform_3d_core(
        &self,
        handle: u32,
        active: &mut [u32; MAX_VISUAL_DEPTH],
        depth: usize,
    ) -> Result<Matrix> {
        if depth >= active.len() || active[..depth].contains(&handle) {
            return Err(MilStatus::InvalidGraph);
        }
        let Value::Transform(transform) = self.source_3d(handle)? else {
            return Err(MilStatus::InvalidHandle);
        };
        let mut result = Matrix::IDENTITY;
        match transform {
            Transform::Matrix(source) => return Ok(Matrix::from_wire(*source)),
            Transform::Translate { values, animations } => {
                let [x, y, z] = self.animated_scalars(*values, *animations)?;
                result.0[3] = [x, y, z, 1.0];
                return Ok(result);
            }
            Transform::Scale { values, animations } => {
                let [x, y, z, cx, cy, cz] = self.animated_scalars(*values, *animations)?;
                // Center displacement is evaluated in the original float frame.
                return Ok(Matrix([
                    [x, 0.0, 0.0, 0.0],
                    [0.0, y, 0.0, 0.0],
                    [0.0, 0.0, z, 0.0],
                    [cx - x * cx, cy - y * cy, cz - z * cz, 1.0],
                ]));
            }
            Transform::Rotate {
                center,
                animations,
                rotation,
            } => {
                let [cx, cy, cz] = self.animated_scalars(*center, *animations)?;
                result = self.rotation_3d(*rotation)?;
                let matrix = &mut result.0;
                matrix[3][0] = cx - matrix[0][0] * cx - matrix[1][0] * cy - matrix[2][0] * cz;
                matrix[3][1] = cy - matrix[0][1] * cx - matrix[1][1] * cy - matrix[2][1] * cz;
                matrix[3][2] = cz - matrix[0][2] * cx - matrix[1][2] * cy - matrix[2][2] * cz;
            }
            Transform::Group(children) => {
                active[depth] = handle;
                for &child in children {
                    result = result.compose(self.transform_3d_core(child, active, depth + 1)?);
                }
            }
        }
        if result.finite() {
            Ok(result)
        } else {
            Err(MilStatus::InvalidGraph)
        }
    }

    fn rotation_3d(&self, handle: u32) -> Result<Matrix> {
        if handle == 0 {
            return Ok(Matrix::IDENTITY);
        }
        let Value::Rotation(source) = self.source_3d(handle)? else {
            return Err(MilStatus::InvalidHandle);
        };
        let [x, y, z, w] = match *source {
            Rotation::Quaternion {
                quaternion,
                animation: 0,
            } => quaternion,
            Rotation::Quaternion { animation, .. } => {
                self.record(animation, TYPE_QUATERNION)?.view().floats(8)?
            }
            Rotation::AxisAngle {
                axis,
                angle,
                animations: [axis_animation, angle_animation],
            } => {
                let [x, y, z] = self.animated_xyz(axis, axis_animation, false)?;
                let mut angle = self.animated_double(angle, angle_animation)?;
                if !finite_f32(&[angle]) {
                    return Err(MilStatus::InvalidGraph);
                }
                let squared = x * x + y * y + z * z;
                if squared <= f32::MIN_POSITIVE {
                    return Ok(Matrix::IDENTITY);
                }
                let inverse = 1.0 / squared.sqrt();
                if !(-360.0..=360.0).contains(&angle) {
                    angle %= 360.0;
                }
                let half_radians = (angle as f32 * std::f32::consts::PI / 180.0) * 0.5;
                let sine = half_radians.sin();
                [
                    x * inverse * sine,
                    y * inverse * sine,
                    z * inverse * sine,
                    half_radians.cos(),
                ]
            }
        };
        if ![x, y, z, w].into_iter().all(f32::is_finite) {
            return Err(MilStatus::InvalidGraph);
        }
        let (x2, y2, z2) = (x + x, y + y, z + z);
        let (xx, xy, xz, yy, yz, zz) = (x * x2, x * y2, x * z2, y * y2, y * z2, z * z2);
        let (wx, wy, wz) = (w * x2, w * y2, w * z2);
        let rotation = Matrix([
            [1.0 - (yy + zz), xy + wz, xz - wy, 0.0],
            [xy - wz, 1.0 - (xx + zz), yz + wx, 0.0],
            [xz + wy, yz - wx, 1.0 - (xx + yy), 0.0],
            [0.0, 0.0, 0.0, 1.0],
        ]);
        if rotation.finite() {
            Ok(rotation)
        } else {
            Err(MilStatus::InvalidGraph)
        }
    }

    pub(super) fn animated_xyz(
        &self,
        mut initial: [f32; 3],
        handle: u32,
        point: bool,
    ) -> Result<[f32; 3]> {
        if handle != 0 {
            let kind = if point { TYPE_POINT_3D } else { TYPE_VECTOR_3D };
            initial = self.record(handle, kind)?.view().floats(8)?;
        }
        admit_xyz(initial)
    }

    fn animated_scalars<const N: usize>(
        &self,
        values: [f64; N],
        animations: [u32; N],
    ) -> Result<[f32; N]> {
        let mut result = [0.0; N];
        for ((target, value), animation) in result.iter_mut().zip(values).zip(animations) {
            let value = self.animated_double(value, animation)?;
            if !finite_f32(&[value]) {
                return Err(MilStatus::InvalidGraph);
            }
            *target = value as f32;
        }
        Ok(result)
    }
}

fn look_at(position: [f32; 3], look: [f32; 3], up: [f32; 3]) -> Result<Matrix> {
    fn normal(mut vector: [f64; 3]) -> Result<[f64; 3]> {
        let [x, y, z] = vector;
        let squared = x * x + y * y + z * z;
        if squared <= 0.0 || !squared.is_finite() {
            return Err(MilStatus::InvalidGraph);
        }
        let inverse = 1.0 / squared.sqrt();
        vector = vector.map(|component| component * inverse);
        if finite_f32(&vector) {
            Ok(vector)
        } else {
            Err(MilStatus::InvalidGraph)
        }
    }
    fn cross([x, y, z]: [f64; 3], [u, v, w]: [f64; 3]) -> [f64; 3] {
        [y * w - z * v, z * u - x * w, x * v - y * u]
    }
    let z = normal(look.map(|value| -f64::from(value)))?;
    let x = normal(cross(up.map(f64::from), z))?;
    let y = cross(z, x);
    let position = position.map(f64::from);
    let project = |axis: [f64; 3]| {
        -(axis[0] * position[0] + axis[1] * position[1] + axis[2] * position[2]) as f32
    };
    let view = Matrix([
        [x[0] as f32, y[0] as f32, z[0] as f32, 0.0],
        [x[1] as f32, y[1] as f32, z[1] as f32, 0.0],
        [x[2] as f32, y[2] as f32, z[2] as f32, 0.0],
        [project(x), project(y), project(z), 1.0],
    ]);
    if view.finite() {
        Ok(view)
    } else {
        Err(MilStatus::InvalidGraph)
    }
}

fn projection(perspective: bool, near: f64, far: f64, size: f64, aspect: f64) -> Result<Matrix> {
    let infinite_far = far == f64::INFINITY;
    if !finite_f32(&[near, size])
        || (!infinite_far && !finite_f32(&[far]))
        || far <= near
        || size <= 0.0
        || (perspective && (near <= 0.0 || size >= 180.0))
    {
        return Err(MilStatus::InvalidGraph);
    }
    let (near, far) = (near as f32, far as f32);
    let projection = if perspective {
        let radians = size * std::f64::consts::PI / 180.0;
        let half_width_depth_ratio = (radians * 0.5).tan();
        let m11 = (1.0 / half_width_depth_ratio) as f32;
        let m22 = (aspect / half_width_depth_ratio) as f32;
        let m33 = if infinite_far {
            -1.0
        } else {
            far / (near - far)
        };
        Matrix([
            [m11, 0.0, 0.0, 0.0],
            [0.0, m22, 0.0, 0.0],
            [0.0, 0.0, m33, -1.0],
            [0.0, 0.0, near * m33, 0.0],
        ])
    } else {
        let width = size as f32;
        let height = (size / aspect) as f32;
        let m33 = if infinite_far {
            -0.0
        } else {
            1.0 / (near - far)
        };
        Matrix([
            [2.0 / width, 0.0, 0.0, 0.0],
            [0.0, 2.0 / height, 0.0, 0.0],
            [0.0, 0.0, m33, 0.0],
            [0.0, 0.0, near * m33, 1.0],
        ])
    };
    Ok(projection)
}
