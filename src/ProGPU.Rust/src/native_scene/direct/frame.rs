use super::*;

/// Common physical target metadata from the original direct-frame entry points.
/// Family-specific retention flags and revisions belong to their own inputs.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeDirectFrame {
    /// Width and height of the actual receiving attachment, in pixels.
    pub size: [u32; 2],
    /// Positive scalar physical pixels per logical unit.
    pub dpi_scale: f32,
    /// Original straight clear color for the receiving frame.
    pub clear_color: wire::Color,
}
impl NativeDirectFrame {
    /// Admit direct frame dimensions, DPI and clear color.
    pub fn validate(&self) -> Result<(), Error> {
        if self.size.contains(&0)
            || !self.dpi_scale.is_finite()
            || self.dpi_scale <= 0.0
            || [
                self.clear_color.r,
                self.clear_color.g,
                self.clear_color.b,
                self.clear_color.a,
            ]
            .into_iter()
            .any(|v| !v.is_finite())
        {
            return Err(Error::InvalidInput);
        }
        Ok(())
    }

    /// Original `create_uniforms` expressions, including independent negative
    /// physical viewport words. Target/device admission remains a renderer gate.
    #[cfg(feature = "gpu")]
    pub fn uniforms(&self) -> Result<super::super::engine_gpu::NativeGpuUniforms, Error> {
        self.validate()?;
        let identity = [
            1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0,
        ];
        let width = self.size[0] as f32 / self.dpi_scale;
        let height = self.size[1] as f32 / self.dpi_scale;
        let mut projection = identity;
        projection[0] = 2.0 / width;
        projection[5] = -2.0 / height;
        projection[10] = -1.0;
        projection[12] = -1.0;
        projection[13] = 1.0;
        Ok(super::super::engine_gpu::NativeGpuUniforms {
            projection,
            model_view_projection: identity,
            view: identity,
            canvas_size: [width, height],
            dpi_scale: self.dpi_scale,
            pad0: 0.0,
            render_origin: [0.0; 2],
            pad1: [-(self.size[0] as f32), -(self.size[1] as f32)],
        })
    }
}
