//! Original shader sampler source selection and current-generation admission.
use super::{
    super::{images::is_drawing, visuals::VisualBounds},
    *,
};

/// Typed original ShaderEffect sampler source.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum MilShaderSampler {
    /// Sample the effect's original implicit input.
    Implicit,
    /// Sample the image owned by this ImageBrush handle.
    ImageBrush(u32),
    /// Capture the visual owned by this VisualBrush handle.
    VisualBrush(u32),
    /// Sample the raw cache texture selected by this BitmapCacheBrush handle.
    BitmapCacheBrush(u32),
}

impl ResourceGraph {
    pub(in crate::native_scene::mil) fn validate_shader_sampler(
        &self,
        handle: u32,
        require_pixels: bool,
    ) -> Result<MilShaderSampler> {
        let resource = self
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        match resource.kind {
            TYPE_IMPLICIT_INPUT_BRUSH => {
                if !matches!(resource.body, Body::ImplicitInputBrush) {
                    return Err(MilStatus::InvalidHandle);
                }
                Ok(MilShaderSampler::Implicit)
            }
            TYPE_BITMAP_CACHE_BRUSH => {
                self.validate_bitmap_cache_shader_source(handle, require_pixels)?;
                Ok(MilShaderSampler::BitmapCacheBrush(handle))
            }
            TYPE_IMAGE_BRUSH | TYPE_VISUAL_BRUSH => {
                let brush = self.tile_brush(handle)?;
                let [
                    source,
                    transform,
                    relative,
                    opacity_animation,
                    viewport_animation,
                    viewbox_animation,
                ] = tile_dependencies(brush);
                self.require_optional(opacity_animation, |kind| kind == TYPE_DOUBLE)?;
                self.require_optional(viewport_animation, |kind| kind == TYPE_RECT)?;
                self.require_optional(viewbox_animation, |kind| kind == TYPE_RECT)?;
                if require_pixels {
                    let opacity = self.animated_double(brush.opacity, opacity_animation)?;
                    if !(0.0..=1.0).contains(&opacity) {
                        return Err(MilStatus::InvalidGraph);
                    }
                    for animation in [viewport_animation, viewbox_animation] {
                        if animation != 0 {
                            self.record(animation, TYPE_RECT)?;
                        }
                    }
                }
                self.validate_sampler_transforms([transform, relative], require_pixels)?;
                if resource.kind == TYPE_VISUAL_BRUSH {
                    self.validate_visual_shader_source(source, require_pixels)?;
                    Ok(MilShaderSampler::VisualBrush(handle))
                } else {
                    self.validate_image_shader_source(source, require_pixels)?;
                    Ok(MilShaderSampler::ImageBrush(handle))
                }
            }
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    fn validate_visual_shader_source(&self, handle: u32, require_pixels: bool) -> Result<()> {
        if handle == 0 {
            return Ok(());
        }
        let source = self
            .require(handle, TYPE_VISUAL)
            .map_err(|_| MilStatus::UnsupportedCommand)?;
        match &source.body {
            Body::Visual(visual) => {
                if require_pixels && matches!(visual.source_bounds, VisualBounds::Unspecified) {
                    return Err(MilStatus::UnsupportedCommand);
                }
                Ok(())
            }
            _ if !require_pixels => Ok(()),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    fn validate_image_shader_source(&self, handle: u32, require_pixels: bool) -> Result<()> {
        if let Ok(resource) = self.require(handle, TYPE_DRAWING_IMAGE) {
            return match &resource.body {
                Body::DrawingImage(source) => self.require_optional(source.drawing, is_drawing),
                _ if !require_pixels => Ok(()),
                _ => Err(MilStatus::InvalidHandle),
            };
        }
        let resource = self
            .require(handle, TYPE_BITMAP_SOURCE)
            .map_err(|_| MilStatus::UnsupportedCommand)?;
        match &resource.body {
            Body::Image(images::ImageSource::Bitmap {
                pixels: Some(pixels),
                ..
            }) if !pixels.is_empty() => Ok(()),
            Body::Image(images::ImageSource::Bitmap { .. }) => Err(MilStatus::UnsupportedCommand),
            _ if !require_pixels => Ok(()),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    fn validate_sampler_transforms(&self, handles: [u32; 2], require_current: bool) -> Result<()> {
        let mut metadata = TransformAdmission::default();
        for handle in handles {
            self.inspect_sampler_transform(handle, &mut [0; 64], 0, &mut metadata)?;
        }
        if metadata.animated && metadata.named_angle {
            return Err(MilStatus::UnsupportedCommand);
        }
        if require_current && metadata.animated {
            for handle in handles {
                if handle != 0 && !finite_f32(&self.transform(handle)?.0) {
                    return Err(MilStatus::InvalidGraph);
                }
            }
        }
        Ok(())
    }

    fn inspect_sampler_transform(
        &self,
        handle: u32,
        active: &mut [u32; 64],
        depth: usize,
        metadata: &mut TransformAdmission,
    ) -> Result<()> {
        if handle == 0 {
            return Ok(());
        }
        if depth >= active.len() || active[..depth].contains(&handle) {
            return Err(MilStatus::InvalidGraph);
        }
        let record = self.typed_record(handle, is_transform)?;
        let view = record.view();
        metadata.named_angle |= matches!(
            view.kind,
            MilCommand::RotateTransform | MilCommand::SkewTransform
        );
        let animation_type = if view.kind == MilCommand::MatrixTransform {
            TYPE_MATRIX
        } else {
            TYPE_DOUBLE
        };
        let animations = transform_animations(view)?;
        for animation in animations {
            if animation != 0 {
                metadata.animated = true;
                self.require(animation, animation_type)?;
            }
        }
        active[depth] = handle;
        if view.kind == MilCommand::TransformGroup {
            for &child in record.dependencies.iter() {
                self.inspect_sampler_transform(child, active, depth + 1, metadata)?;
            }
        }
        Ok(())
    }
}

#[derive(Default)]
struct TransformAdmission {
    animated: bool,
    named_angle: bool,
}

pub(super) fn tile_dependencies(brush: tiles::TileBrush) -> [u32; 6] {
    [
        brush.source,
        brush.transform,
        brush.relative_transform,
        brush.opacity_animation,
        brush.viewport_animation,
        brush.viewbox_animation,
    ]
}

pub(super) fn transform_animations(view: MilCommandView<'_>) -> Result<[u32; 4]> {
    use MilCommand::*;
    Ok(match view.kind {
        TransformGroup => [0; 4],
        MatrixTransform => [view.word(56)?, 0, 0, 0],
        TranslateTransform => [view.word(24)?, view.word(28)?, 0, 0],
        RotateTransform => [view.word(32)?, view.word(36)?, view.word(40)?, 0],
        ScaleTransform | SkewTransform => [
            view.word(40)?,
            view.word(44)?,
            view.word(48)?,
            view.word(52)?,
        ],
        _ => return Err(MilStatus::InvalidHandle),
    })
}
