//! Original bounded directional, point, ambient and spot light records.
use super::*;
/// Original shader-supported light kinds.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum LightKind3D {
    /// Apply uniform ambient light.
    #[default]
    Ambient = 0,
    /// Apply light from a normalized direction.
    Directional = 1,
    /// Apply distance-attenuated light centered at a point.
    Point = 2,
    /// Apply distance-attenuated light inside the selected cone.
    Spot = 3,
}
/// Original light properties expressed in the viewport model frame.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Light3D {
    /// Light kind selecting the relevant source fields.
    pub kind: LightKind3D,
    /// Original RGBA light color.
    pub color: [f32; 4],
    /// Original point or spot position.
    pub position: [f32; 3],
    /// Source light direction, normalized during record preparation.
    pub direction: [f32; 3],
    /// Distance limit for distance-attenuated lights.
    pub range: f32,
    /// Coefficient independent of distance.
    pub constant_attenuation: f32,
    /// Coefficient multiplied by distance.
    pub linear_attenuation: f32,
    /// Coefficient multiplied by squared distance.
    pub quadratic_attenuation: f32,
    /// Cosine of the inner cone angle.
    pub inner_cone_cosine: f32,
    /// Cosine of the outer cone angle.
    pub outer_cone_cosine: f32,
}
impl Default for Light3D {
    fn default() -> Self {
        Self {
            kind: Default::default(),
            color: [1.0; 4],
            position: [0.0; 3],
            direction: [0.0, 0.0, -1.0],
            range: f32::MAX,
            constant_attenuation: 1.0,
            linear_attenuation: 0.0,
            quadratic_attenuation: 0.0,
            inner_cone_cosine: 0.0,
            outer_cone_cosine: 0.0,
        }
    }
}
impl Light3D {
    /// Validate properties required by this light kind and pack its exact shader record.
    pub fn record(self) -> Result<GpuLight3DRecord, Error> {
        if self.color.iter().any(|v| !v.is_finite()) {
            return Err(Error::InvalidInput);
        }
        let mut result = GpuLight3DRecord {
            metadata: [self.kind as u32 as f32, 0.0, 0.0, 0.0],
            color: self.color,
            ..Default::default()
        };
        if self.kind == LightKind3D::Ambient {
            return Ok(result);
        }
        let direction = || {
            let d =
                wide::f32x4::from([self.direction[0], self.direction[1], self.direction[2], 0.0]);
            let squared = (d * d).to_array();
            let length = squared[0] + squared[1] + squared[2];
            if self.direction.iter().any(|v| !v.is_finite()) || length <= 0.000001 {
                return Err(Error::InvalidInput);
            }
            let n = (d / wide::f32x4::splat(length.sqrt())).to_array();
            Ok([n[0], n[1], n[2]])
        };
        if self.kind == LightKind3D::Directional {
            result.direction_inner_cos = super::records::extend(direction()?, 0.0);
            return Ok(result);
        }
        let attenuation = [
            self.constant_attenuation,
            self.linear_attenuation,
            self.quadratic_attenuation,
        ];
        if self.position.iter().any(|v| !v.is_finite())
            || !self.range.is_finite()
            || self.range <= 0.0
            || attenuation.iter().any(|v| !v.is_finite() || *v < 0.0)
            || attenuation == [0.0; 3]
        {
            return Err(Error::InvalidInput);
        }
        result.position_range = super::records::extend(self.position, self.range);
        result.attenuation_outer_cos = super::records::extend(attenuation, 0.0);
        if self.kind == LightKind3D::Point {
            return Ok(result);
        }
        if !self.inner_cone_cosine.is_finite()
            || !self.outer_cone_cosine.is_finite()
            || !(-1.0..=1.0).contains(&self.inner_cone_cosine)
            || !(-1.0..=1.0).contains(&self.outer_cone_cosine)
            || self.inner_cone_cosine < self.outer_cone_cosine
        {
            return Err(Error::InvalidInput);
        }
        result.direction_inner_cos = super::records::extend(direction()?, self.inner_cone_cosine);
        result.attenuation_outer_cos[3] = self.outer_cone_cosine;
        Ok(result)
    }
}
