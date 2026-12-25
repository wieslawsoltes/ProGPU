//! Cross-platform Direct2D 1.1 device context, command lists, effects, and image brushes.
use super::{drawing::geometry_error, *};
use std::collections::BTreeMap;

/// Direct2D 1.1 composite blending modes for `draw_image`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dCompositeMode {
    /// Draw source over destination.
    #[default]
    SourceOver = 0,
    /// Draw destination over source.
    DestinationOver = 1,
    /// Keep source inside destination alpha.
    SourceIn = 2,
    /// Keep destination inside source alpha.
    DestinationIn = 3,
    /// Keep source outside destination alpha.
    SourceOut = 4,
    /// Keep destination outside source alpha.
    DestinationOut = 5,
    /// Composite source over destination constrained to destination alpha.
    SourceAtop = 6,
    /// Composite destination over source constrained to source alpha.
    DestinationAtop = 7,
    /// Exclusive-or composite of source and destination.
    Xor = 8,
    /// Additive composition.
    Plus = 9,
    /// Replace destination with source.
    SourceCopy = 10,
    /// Bounded source copy within image bounds.
    BoundedSourceCopy = 11,
    /// Invert mask composition.
    MaskInvert = 12,
}

/// Direct2D 1.1 sampling interpolation modes.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dInterpolationMode {
    /// Nearest-neighbor point sampling.
    NearestNeighbor = 0,
    /// Bilinear interpolation.
    #[default]
    Linear = 1,
    /// Bicubic interpolation.
    Cubic = 2,
    /// Multi-sample linear filtering.
    MultiSampleLinear = 3,
    /// Anisotropic texture filtering.
    Anisotropic = 4,
    /// High-quality bicubic filtering.
    HighQualityCubic = 5,
}

/// Canonical Direct2D 1.1 built-in effect identities.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
#[repr(u32)]
pub enum Direct2dEffectKind {
    /// Gaussian blur (`CLSID_D2D1GaussianBlur`).
    GaussianBlur = 0,
    /// Directional blur (`CLSID_D2D1DirectionalBlur`).
    DirectionalBlur = 1,
    /// 5x4 color matrix transform (`CLSID_D2D1ColorMatrix`).
    ColorMatrix = 2,
    /// 2D affine transform (`CLSID_D2D12DAffineTransform`).
    AffineTransform2D = 3,
    /// Axis-aligned image crop (`CLSID_D2D1Crop`).
    Crop = 4,
    /// Border edge extension (`CLSID_D2D1Border`).
    Border = 5,
    /// Constant-color flood generator (`CLSID_D2D1Flood`).
    Flood = 6,
    /// Multi-input Porter-Duff composite (`CLSID_D2D1Composite`).
    Composite = 7,
    /// Blend-mode compositor (`CLSID_D2D1Blend`).
    Blend = 8,
    /// Drop shadow generator (`CLSID_D2D1Shadow`).
    Shadow = 9,
    /// Uniform opacity multiplier (`CLSID_D2D1Opacity`).
    Opacity = 10,
    /// Color saturation adjustment (`CLSID_D2D1Saturation`).
    Saturation = 11,
    /// Hue rotation in degrees (`CLSID_D2D1HueRotation`).
    HueRotation = 12,
    /// Scale transform (`CLSID_D2D1Scale`).
    Scale = 13,
    /// Repeating tile effect (`CLSID_D2D1Tile`).
    Tile = 14,
    /// Spatial convolution kernel (`CLSID_D2D1ConvolveMatrix`).
    ConvolveMatrix = 15,
    /// Piecewise brightness adjustment (`CLSID_D2D1Brightness`).
    Brightness = 16,
    /// Contrast adjustment (`CLSID_D2D1Contrast`).
    Contrast = 17,
    /// Photographic exposure adjustment (`CLSID_D2D1Exposure`).
    Exposure = 18,
    /// Multiplicative tint color (`CLSID_D2D1Tint`).
    Tint = 19,
    /// Luminance grayscale conversion (`CLSID_D2D1Grayscale`).
    Grayscale = 20,
    /// Color channel inversion (`CLSID_D2D1Invert`).
    Invert = 21,
    /// Sepia toning (`CLSID_D2D1Sepia`).
    Sepia = 22,
    /// Vignette edge darkening (`CLSID_D2D1Vignette`).
    Vignette = 23,
    /// Opaque sub-rectangle metadata hint (`CLSID_D2D1OpacityMetadata`).
    OpacityMetadata = 24,
}

impl Direct2dEffectKind {
    /// Return the canonical Microsoft Direct2D CLSID in `(data1, data2, data3, data4)` form.
    pub const fn clsid(self) -> (u32, u16, u16, [u8; 8]) {
        match self {
            Self::GaussianBlur => (
                0x1FEB6D69,
                0x2FE6,
                0x4AC9,
                [0x8C, 0x58, 0x1D, 0x7F, 0x93, 0xE7, 0xA6, 0xA5],
            ),
            Self::DirectionalBlur => (
                0x174319A6,
                0x58E9,
                0x49B2,
                [0xBB, 0x63, 0xCA, 0xF2, 0xC8, 0x11, 0xA3, 0xDB],
            ),
            Self::ColorMatrix => (
                0x921F03D6,
                0x641C,
                0x47DF,
                [0x85, 0x2D, 0xB4, 0xBB, 0x61, 0x53, 0xAE, 0x11],
            ),
            Self::AffineTransform2D => (
                0x6AA97485,
                0x6354,
                0x4CFC,
                [0x90, 0x8C, 0xE4, 0xA7, 0x4F, 0x62, 0xC9, 0x6C],
            ),
            Self::Crop => (
                0xE23F7110,
                0x0E9A,
                0x4324,
                [0xAF, 0x47, 0x6A, 0x2C, 0x0C, 0x46, 0xF3, 0x5B],
            ),
            Self::Border => (
                0x2A2D49C0,
                0x4ACF,
                0x43C7,
                [0x8C, 0x6A, 0x7C, 0x4A, 0x27, 0x87, 0x4D, 0x27],
            ),
            Self::Flood => (
                0x61C23C20,
                0xAE69,
                0x4D8E,
                [0x94, 0xCF, 0x50, 0x07, 0x8D, 0xF6, 0x38, 0xF2],
            ),
            Self::Composite => (
                0x48FC9F51,
                0xF6AC,
                0x48F1,
                [0x8B, 0x58, 0x3B, 0x28, 0xAC, 0x46, 0xF7, 0x6D],
            ),
            Self::Blend => (
                0x81C5B77B,
                0x13F8,
                0x4CDD,
                [0xAD, 0x20, 0xC8, 0x90, 0x54, 0x7A, 0xC6, 0x5D],
            ),
            Self::Shadow => (
                0xC67EA361,
                0x1863,
                0x4E69,
                [0x89, 0xDB, 0x69, 0x5D, 0x3E, 0x9A, 0x5B, 0x6B],
            ),
            Self::Opacity => (
                0x811D79A4,
                0xDE28,
                0x4454,
                [0x80, 0x94, 0xC6, 0x46, 0x85, 0xF8, 0xBD, 0x4C],
            ),
            Self::Saturation => (
                0x5CB2D9CF,
                0x327D,
                0x459F,
                [0xA0, 0xCE, 0x40, 0xC0, 0xB2, 0x08, 0x6B, 0xF7],
            ),
            Self::HueRotation => (
                0x0F4458EC,
                0x4B32,
                0x491B,
                [0x9E, 0x85, 0xBD, 0x73, 0xF4, 0xD3, 0xEB, 0x60],
            ),
            Self::Scale => (
                0x9DAF9369,
                0x3846,
                0x4D0E,
                [0xA4, 0x4E, 0x0C, 0x60, 0x79, 0x34, 0xA5, 0xD7],
            ),
            Self::Tile => (
                0xB0784138,
                0x3B76,
                0x4BC5,
                [0xB1, 0x3B, 0x0F, 0xA2, 0xAD, 0x02, 0x65, 0x9F],
            ),
            Self::ConvolveMatrix => (
                0x407F8C08,
                0x5533,
                0x4331,
                [0xA3, 0x41, 0x23, 0xCC, 0x38, 0x77, 0x84, 0x3E],
            ),
            Self::Brightness => (
                0x8CEA8D1E,
                0x77B0,
                0x4986,
                [0xB3, 0xB9, 0x2F, 0x0C, 0x0E, 0xAE, 0x78, 0x87],
            ),
            Self::Contrast => (
                0xB648A78A,
                0x0ED5,
                0x4F80,
                [0xA9, 0x4A, 0x8E, 0x82, 0x5A, 0xCA, 0x6B, 0x77],
            ),
            Self::Exposure => (
                0xB56C8CFA,
                0xF634,
                0x41EE,
                [0xBE, 0xE0, 0xFF, 0xA6, 0x17, 0x10, 0x60, 0x04],
            ),
            Self::Tint => (
                0x36312B17,
                0xF7DD,
                0x4014,
                [0x91, 0x5D, 0xFF, 0xCA, 0x76, 0x8C, 0xF2, 0x11],
            ),
            Self::Grayscale => (
                0x36DDE0EB,
                0x3725,
                0x42E0,
                [0x83, 0x6D, 0x52, 0xFB, 0x20, 0xAE, 0xE6, 0x44],
            ),
            Self::Invert => (
                0xE0C3784D,
                0xCB39,
                0x4E84,
                [0xB6, 0xFD, 0x6B, 0x72, 0xF0, 0x81, 0x02, 0x63],
            ),
            Self::Sepia => (
                0x3A1AF410,
                0x5F1D,
                0x4DBE,
                [0x84, 0xDF, 0x91, 0x5D, 0xA7, 0x9B, 0x71, 0x53],
            ),
            Self::Vignette => (
                0xC00C40BE,
                0x5E67,
                0x4CA3,
                [0x95, 0xB4, 0xF4, 0xB0, 0x2C, 0x11, 0x51, 0x35],
            ),
            Self::OpacityMetadata => (
                0x6C53006A,
                0x4450,
                0x4199,
                [0xAA, 0x5B, 0xAD, 0x16, 0x56, 0xFE, 0xCE, 0x5E],
            ),
        }
    }

    /// Resolve a built-in effect kind from its canonical CLSID.
    pub fn from_clsid(clsid: (u32, u16, u16, [u8; 8])) -> Option<Self> {
        const ALL: [Direct2dEffectKind; 25] = [
            Direct2dEffectKind::GaussianBlur,
            Direct2dEffectKind::DirectionalBlur,
            Direct2dEffectKind::ColorMatrix,
            Direct2dEffectKind::AffineTransform2D,
            Direct2dEffectKind::Crop,
            Direct2dEffectKind::Border,
            Direct2dEffectKind::Flood,
            Direct2dEffectKind::Composite,
            Direct2dEffectKind::Blend,
            Direct2dEffectKind::Shadow,
            Direct2dEffectKind::Opacity,
            Direct2dEffectKind::Saturation,
            Direct2dEffectKind::HueRotation,
            Direct2dEffectKind::Scale,
            Direct2dEffectKind::Tile,
            Direct2dEffectKind::ConvolveMatrix,
            Direct2dEffectKind::Brightness,
            Direct2dEffectKind::Contrast,
            Direct2dEffectKind::Exposure,
            Direct2dEffectKind::Tint,
            Direct2dEffectKind::Grayscale,
            Direct2dEffectKind::Invert,
            Direct2dEffectKind::Sepia,
            Direct2dEffectKind::Vignette,
            Direct2dEffectKind::OpacityMetadata,
        ];
        ALL.into_iter().find(|kind| kind.clsid() == clsid)
    }
}

/// Typed property value stored on a `Direct2dEffect`.
#[derive(Clone, Debug, PartialEq)]
pub enum Direct2dEffectProperty {
    /// Boolean flag property.
    Bool(bool),
    /// Unsigned 32-bit integer or enum discriminant.
    UInt32(u32),
    /// Signed 32-bit integer property.
    Int32(i32),
    /// Scalar floating-point property.
    Float(f32),
    /// Two-component vector property.
    Vector2([f32; 2]),
    /// Four-component vector or RGBA color property.
    Vector4([f32; 4]),
    /// Rectangle property (`left`, `top`, `right`, `bottom`).
    Rect(Direct2dRect),
    /// 3x2 affine transform matrix property.
    Matrix3x2(Affine),
    /// 5x4 color matrix property.
    Matrix5x4([f32; 20]),
}

/// Result of `ID2D1PathGeometry1::ComputePointAndSegmentAtLength`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Direct2dPointDescription {
    /// Sampled point along the path.
    pub point: wire::Point,
    /// Unit tangent vector at the sampled point.
    pub unit_tangent: wire::Point,
    /// Zero-based segment index containing the point.
    pub end_segment: u32,
    /// Zero-based figure index containing the point.
    pub end_figure: u32,
    /// Remaining length to the end of `end_segment`.
    pub length_to_end_segment: f32,
}

impl Direct2dPathGeometry {
    /// Compute the point, unit tangent, figure index, and segment index at a given arc length.
    pub fn compute_point_and_segment_at_length(
        &self,
        length: f32,
        start_segment: u32,
        world_transform: Option<Affine>,
        flattening_tolerance: f32,
    ) -> Direct2dResult<Direct2dPointDescription> {
        if !length.is_finite()
            || length < 0.0
            || !flattening_tolerance.is_finite()
            || flattening_tolerance <= 0.0
        {
            return Err(D::InvalidArgument);
        }
        if world_transform.is_some_and(|t| !finite_transform(t)) {
            return Err(D::InvalidArgument);
        }
        let shape = self.snapshot()?;
        let recorded = shape.geometry().as_recorded_path().ok_or(D::Failure)?;
        let total_segments = recorded.segment_count();
        let clamped_start = start_segment.min(total_segments.saturating_sub(1));
        let world_wire = world_transform.map(wire_transform);
        let (point, unit_tangent) = recorded
            .compute_point_at_length(length, flattening_tolerance, world_wire)
            .map_err(geometry_error)?;
        let total_length = recorded
            .compute_length(flattening_tolerance, world_wire)
            .map_err(geometry_error)?;
        let end_segment = if total_segments == 0 {
            0
        } else if total_length <= 0.0 {
            clamped_start
        } else {
            let progress = (length / total_length).clamp(0.0, 1.0);
            let span = total_segments.saturating_sub(clamped_start);
            let offset = ((progress * span as f32).floor() as u32).min(span.saturating_sub(1));
            clamped_start + offset
        };
        let remaining = (total_length - length).max(0.0);
        Ok(Direct2dPointDescription {
            point,
            unit_tangent,
            end_segment,
            end_figure: 0,
            length_to_end_segment: remaining,
        })
    }
}

/// Polymorphic Direct2D 1.1 image node (`ID2D1Image`).
#[derive(Clone, Debug)]
pub enum Direct2dImage {
    /// A raster bitmap image.
    Bitmap(Direct2dBitmap),
    /// A recorded command list image.
    CommandList(Direct2dCommandList),
    /// An effect graph output image.
    Effect(Direct2dEffect),
}

impl Direct2dImage {
    /// Borrow the owning factory domain.
    pub fn factory(&self) -> &Direct2dFactory {
        match self {
            Self::Bitmap(bitmap) => bitmap.factory(),
            Self::CommandList(list) => list.factory(),
            Self::Effect(effect) => effect.factory(),
        }
    }

    /// Compute the local-space bounds of this image.
    pub fn local_bounds(&self) -> Direct2dResult<Direct2dRect> {
        self.local_bounds_inner(0)
    }

    fn local_bounds_inner(&self, depth: usize) -> Direct2dResult<Direct2dRect> {
        if depth > 64 {
            return Err(D::WrongState);
        }
        match self {
            Self::Bitmap(bitmap) => {
                let [w, h] = bitmap.size();
                Ok(Direct2dRect::new(0.0, 0.0, w, h))
            }
            Self::CommandList(list) => list.local_bounds(),
            Self::Effect(effect) => effect.local_bounds_inner(depth + 1),
        }
    }
}

#[derive(Clone, Debug)]
#[allow(dead_code)]
enum RecordedCommand {
    Clear(Option<wire::Color>),
    SetTransform(Affine),
    SetAntialias(Direct2dAntialiasMode),
    PushClip {
        rect: Direct2dRect,
        antialias: Direct2dAntialiasMode,
    },
    PopClip,
    FillRect {
        rect: Direct2dRect,
        brush: Direct2dBrush,
    },
    DrawRect {
        rect: Direct2dRect,
        width: f32,
        brush: Direct2dBrush,
        style: Option<Direct2dStrokeStyle>,
    },
    FillRoundedRect {
        rect: Direct2dRect,
        radii: [f32; 2],
        brush: Direct2dBrush,
    },
    DrawRoundedRect {
        rect: Direct2dRect,
        radii: [f32; 2],
        width: f32,
        brush: Direct2dBrush,
        style: Option<Direct2dStrokeStyle>,
    },
    FillEllipse {
        center: wire::Point,
        radii: [f32; 2],
        brush: Direct2dBrush,
    },
    DrawEllipse {
        center: wire::Point,
        radii: [f32; 2],
        width: f32,
        brush: Direct2dBrush,
        style: Option<Direct2dStrokeStyle>,
    },
    DrawLine {
        start: wire::Point,
        end: wire::Point,
        width: f32,
        brush: Direct2dBrush,
        style: Option<Direct2dStrokeStyle>,
    },
    FillGeometry {
        geometry: Direct2dGeometry,
        brush: Direct2dBrush,
        opacity_brush: Option<Direct2dBrush>,
    },
    DrawGeometry {
        geometry: Direct2dGeometry,
        width: f32,
        brush: Direct2dBrush,
        style: Option<Direct2dStrokeStyle>,
    },
    DrawBitmap {
        bitmap: Direct2dBitmap,
        destination: Option<Direct2dRect>,
        opacity: f32,
        interpolation: Direct2dBitmapInterpolation,
        source: Option<Direct2dRect>,
    },
    DrawImage {
        image: Direct2dImage,
        target_offset: Option<wire::Point>,
        image_rect: Option<Direct2dRect>,
        interpolation: Direct2dInterpolationMode,
        composite: Direct2dCompositeMode,
    },
}

#[derive(Debug, Default)]
struct CommandListState {
    closed: bool,
    commands: Vec<RecordedCommand>,
    bounds: Option<Direct2dRect>,
}

/// Direct2D 1.1 command list (`ID2D1CommandList`) recording device-independent draw ops.
#[derive(Clone, Debug)]
pub struct Direct2dCommandList {
    factory: Direct2dFactory,
    state: Arc<Mutex<CommandListState>>,
}

impl Direct2dCommandList {
    fn new(factory: Direct2dFactory) -> Self {
        Self {
            factory,
            state: Arc::new(Mutex::new(CommandListState::default())),
        }
    }

    /// Borrow the owning factory domain.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Finalize this command list so it can be drawn or streamed.
    pub fn close(&self) -> Direct2dResult<()> {
        let mut state = locked(&self.state)?;
        if state.closed {
            return Err(D::WrongState);
        }
        state.closed = true;
        Ok(())
    }

    /// Return whether `close()` has been called.
    pub fn is_closed(&self) -> Direct2dResult<bool> {
        Ok(locked(&self.state)?.closed)
    }

    /// Return the number of recorded commands.
    pub fn command_count(&self) -> Direct2dResult<usize> {
        Ok(locked(&self.state)?.commands.len())
    }

    /// Compute the local bounds accumulated from recorded drawing commands.
    pub fn local_bounds(&self) -> Direct2dResult<Direct2dRect> {
        let state = locked(&self.state)?;
        if !state.closed {
            return Err(D::WrongState);
        }
        Ok(state.bounds.unwrap_or_default())
    }

    fn record(&self, command: RecordedCommand, bounds: Option<Direct2dRect>) -> Direct2dResult<()> {
        let mut state = locked(&self.state)?;
        if state.closed {
            return Err(D::WrongState);
        }
        state.commands.push(command);
        if let Some(rect) = bounds {
            state.bounds = Some(match state.bounds {
                Some(existing) => union_rect(existing, rect),
                None => rect,
            });
        }
        Ok(())
    }

    /// Replay all recorded commands onto a target with an optional parent offset/transform.
    pub fn replay_into(
        &self,
        target: &Direct2dRenderTarget,
        base_transform: Affine,
    ) -> Direct2dResult<()> {
        self.replay_inner(target, base_transform, 0)
    }

    fn replay_inner(
        &self,
        target: &Direct2dRenderTarget,
        base_transform: Affine,
        depth: usize,
    ) -> Direct2dResult<()> {
        if depth > 64 {
            return Err(D::WrongState);
        }
        if !self.factory.same(target.factory()) {
            return Err(D::WrongFactory);
        }
        let commands = {
            let state = locked(&self.state)?;
            if !state.closed {
                return Err(D::WrongState);
            }
            state.commands.clone()
        };
        let saved_state = target.drawing_state()?;
        let mut local_transform = Affine::IDENTITY;
        target.set_transform(base_transform)?;
        let result = (|| -> Direct2dResult<()> {
            for command in &commands {
                match command {
                    RecordedCommand::Clear(color) => target.clear(*color)?,
                    RecordedCommand::SetTransform(transform) => {
                        local_transform = *transform;
                        target.set_transform(layers::compose_transform(
                            local_transform,
                            base_transform,
                        ))?;
                    }
                    RecordedCommand::SetAntialias(mode) => target.set_antialias_mode(*mode)?,
                    RecordedCommand::PushClip { rect, antialias } => {
                        target.push_axis_aligned_clip(*rect, *antialias)?
                    }
                    RecordedCommand::PopClip => target.pop_axis_aligned_clip()?,
                    RecordedCommand::FillRect { rect, brush } => {
                        target.fill_rectangle(*rect, brush)?
                    }
                    RecordedCommand::DrawRect {
                        rect,
                        width,
                        brush,
                        style,
                    } => {
                        if let Some(style) = style {
                            target.draw_rectangle_styled(*rect, *width, brush, style)?;
                        } else {
                            target.draw_rectangle(*rect, *width, brush)?;
                        }
                    }
                    RecordedCommand::FillRoundedRect { rect, radii, brush } => {
                        target.fill_rounded_rectangle(*rect, *radii, brush)?
                    }
                    RecordedCommand::DrawRoundedRect {
                        rect,
                        radii,
                        width,
                        brush,
                        style,
                    } => {
                        target.draw_rounded_rectangle(
                            *rect,
                            *radii,
                            *width,
                            brush,
                            style.as_ref(),
                        )?;
                    }
                    RecordedCommand::FillEllipse {
                        center,
                        radii,
                        brush,
                    } => target.fill_ellipse(*center, *radii, brush)?,
                    RecordedCommand::DrawEllipse {
                        center,
                        radii,
                        width,
                        brush,
                        style,
                    } => {
                        if let Some(style) = style {
                            target.draw_ellipse_styled(*center, *radii, *width, brush, style)?;
                        } else {
                            target.draw_ellipse(*center, *radii, *width, brush)?;
                        }
                    }
                    RecordedCommand::DrawLine {
                        start,
                        end,
                        width,
                        brush,
                        style,
                    } => {
                        if let Some(style) = style {
                            target.draw_line_styled(*start, *end, *width, brush, style)?;
                        } else {
                            target.draw_line(*start, *end, *width, brush)?;
                        }
                    }
                    RecordedCommand::FillGeometry {
                        geometry,
                        brush,
                        opacity_brush,
                    } => target.fill_geometry(geometry, brush, opacity_brush.as_ref())?,
                    RecordedCommand::DrawGeometry {
                        geometry,
                        width,
                        brush,
                        style,
                    } => target.draw_geometry(geometry, *width, brush, style.as_ref())?,
                    RecordedCommand::DrawBitmap {
                        bitmap,
                        destination,
                        opacity,
                        interpolation,
                        source,
                    } => target.draw_bitmap(
                        bitmap,
                        *destination,
                        *opacity,
                        *interpolation,
                        *source,
                    )?,
                    RecordedCommand::DrawImage {
                        image,
                        target_offset,
                        image_rect,
                        interpolation,
                        composite,
                    } => {
                        let current = target.drawing_state()?.transform;
                        draw_image_onto_target(
                            target,
                            image,
                            *target_offset,
                            *image_rect,
                            *interpolation,
                            *composite,
                            current,
                            depth + 1,
                        )?;
                    }
                }
            }
            Ok(())
        })();
        let _ = target.set_transform(saved_state.transform);
        let _ = target.set_antialias_mode(saved_state.antialias);
        result
    }
}

#[derive(Debug)]
struct EffectState {
    kind: Direct2dEffectKind,
    properties: BTreeMap<u32, Direct2dEffectProperty>,
    inputs: Vec<Option<Direct2dImage>>,
}

/// Direct2D 1.1 image effect DAG node (`ID2D1Effect`).
#[derive(Clone, Debug)]
pub struct Direct2dEffect {
    factory: Direct2dFactory,
    state: Arc<Mutex<EffectState>>,
}

impl Direct2dEffect {
    fn new(factory: Direct2dFactory, kind: Direct2dEffectKind) -> Self {
        let initial_inputs = match kind {
            Direct2dEffectKind::Flood => 0,
            Direct2dEffectKind::Composite | Direct2dEffectKind::Blend => 2,
            _ => 1,
        };
        Self {
            factory,
            state: Arc::new(Mutex::new(EffectState {
                kind,
                properties: BTreeMap::new(),
                inputs: vec![None; initial_inputs],
            })),
        }
    }

    /// Borrow the owning factory domain.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Return the built-in effect kind.
    pub fn kind(&self) -> Direct2dResult<Direct2dEffectKind> {
        Ok(locked(&self.state)?.kind)
    }

    /// Set a typed effect property by index.
    pub fn set_property(&self, index: u32, value: Direct2dEffectProperty) -> Direct2dResult<()> {
        locked(&self.state)?.properties.insert(index, value);
        Ok(())
    }

    /// Read a typed effect property by index.
    pub fn property(&self, index: u32) -> Direct2dResult<Option<Direct2dEffectProperty>> {
        Ok(locked(&self.state)?.properties.get(&index).cloned())
    }

    /// Attach or detach an input image slot.
    pub fn set_input(&self, index: usize, input: Option<Direct2dImage>) -> Direct2dResult<()> {
        if let Some(image) = &input
            && !self.factory.same(image.factory())
        {
            return Err(D::WrongFactory);
        }
        let mut state = locked(&self.state)?;
        if index >= state.inputs.len() {
            if index >= 64 {
                return Err(D::InvalidArgument);
            }
            state.inputs.resize(index + 1, None);
        }
        state.inputs[index] = input;
        Ok(())
    }

    /// Return the current input count.
    pub fn input_count(&self) -> Direct2dResult<usize> {
        Ok(locked(&self.state)?.inputs.len())
    }

    /// Clone the image currently connected to an input slot.
    pub fn input(&self, index: usize) -> Direct2dResult<Option<Direct2dImage>> {
        let state = locked(&self.state)?;
        Ok(state.inputs.get(index).cloned().flatten())
    }

    /// Return this effect as a `Direct2dImage` output node.
    pub fn output_image(&self) -> Direct2dImage {
        Direct2dImage::Effect(self.clone())
    }

    fn local_bounds_inner(&self, depth: usize) -> Direct2dResult<Direct2dRect> {
        if depth > 64 {
            return Err(D::WrongState);
        }
        let (kind, props, inputs) = {
            let state = locked(&self.state)?;
            (state.kind, state.properties.clone(), state.inputs.clone())
        };
        if kind == Direct2dEffectKind::Crop {
            if let Some(Direct2dEffectProperty::Rect(rect)) = props.get(&0) {
                return Ok(*rect);
            }
            if let Some(Direct2dEffectProperty::Vector4([l, t, r, b])) = props.get(&0) {
                return Ok(Direct2dRect::new(*l, *t, *r, *b));
            }
        }
        if kind == Direct2dEffectKind::Flood {
            return Ok(Direct2dRect::FULL_TARGET);
        }
        let mut acc: Option<Direct2dRect> = None;
        for input in inputs.into_iter().flatten() {
            let rect = input.local_bounds_inner(depth + 1)?;
            acc = Some(match acc {
                Some(existing) => union_rect(existing, rect),
                None => rect,
            });
        }
        let mut bounds = acc.unwrap_or_default();
        match kind {
            Direct2dEffectKind::GaussianBlur
            | Direct2dEffectKind::DirectionalBlur
            | Direct2dEffectKind::Shadow => {
                let sigma = match props.get(&0) {
                    Some(Direct2dEffectProperty::Float(v)) if v.is_finite() && *v > 0.0 => *v,
                    _ => 3.0,
                };
                let expand = sigma * 3.0;
                bounds = Direct2dRect::new(
                    bounds.left - expand,
                    bounds.top - expand,
                    bounds.right + expand,
                    bounds.bottom + expand,
                );
            }
            Direct2dEffectKind::AffineTransform2D => {
                if let Some(Direct2dEffectProperty::Matrix3x2(transform)) = props.get(&2) {
                    bounds = bounds.transformed_edges(*transform)?;
                }
            }
            Direct2dEffectKind::Scale => {
                if let Some(Direct2dEffectProperty::Vector2([sx, sy])) = props.get(&0) {
                    let scale = Affine([*sx, 0.0, 0.0, *sy, 0.0, 0.0]);
                    bounds = bounds.transformed_edges(scale)?;
                }
            }
            _ => {}
        }
        Ok(bounds)
    }

    fn render_into(
        &self,
        target: &Direct2dRenderTarget,
        base_transform: Affine,
        image_rect: Option<Direct2dRect>,
        interpolation: Direct2dInterpolationMode,
        composite: Direct2dCompositeMode,
        depth: usize,
    ) -> Direct2dResult<()> {
        if depth > 64 {
            return Err(D::WrongState);
        }
        let (kind, props, inputs) = {
            let state = locked(&self.state)?;
            (state.kind, state.properties.clone(), state.inputs.clone())
        };
        match kind {
            Direct2dEffectKind::Flood => {
                let color = match props.get(&0) {
                    Some(Direct2dEffectProperty::Vector4([r, g, b, a])) => wire::Color {
                        r: *r,
                        g: *g,
                        b: *b,
                        a: *a,
                    },
                    _ => wire::Color {
                        r: 0.0,
                        g: 0.0,
                        b: 0.0,
                        a: 1.0,
                    },
                };
                let [w, h] = target.size()?;
                let rect = image_rect.unwrap_or_else(|| Direct2dRect::new(0.0, 0.0, w, h));
                let brush =
                    target.create_solid_color_brush(color, Direct2dBrushProperties::default())?;
                let saved = target.drawing_state()?.transform;
                target.set_transform(base_transform)?;
                let res = target.fill_rectangle(rect, &brush);
                let _ = target.set_transform(saved);
                res
            }
            Direct2dEffectKind::Crop => {
                let crop_rect = match props.get(&0) {
                    Some(Direct2dEffectProperty::Rect(rect)) => Some(*rect),
                    Some(Direct2dEffectProperty::Vector4([l, t, r, b])) => {
                        Some(Direct2dRect::new(*l, *t, *r, *b))
                    }
                    _ => image_rect,
                };
                if let Some(Some(input)) = inputs.first() {
                    let saved = target.drawing_state()?.transform;
                    target.set_transform(base_transform)?;
                    if let Some(clip) = crop_rect {
                        target.push_axis_aligned_clip(clip, Direct2dAntialiasMode::PerPrimitive)?;
                    }
                    let res = draw_image_onto_target(
                        target,
                        input,
                        None,
                        crop_rect,
                        interpolation,
                        composite,
                        base_transform,
                        depth + 1,
                    );
                    if crop_rect.is_some() {
                        let _ = target.pop_axis_aligned_clip();
                    }
                    let _ = target.set_transform(saved);
                    res
                } else {
                    Ok(())
                }
            }
            Direct2dEffectKind::AffineTransform2D => {
                let effect_transform = match props.get(&2) {
                    Some(Direct2dEffectProperty::Matrix3x2(m)) => *m,
                    _ => Affine::IDENTITY,
                };
                let combined = layers::compose_transform(effect_transform, base_transform);
                if let Some(Some(input)) = inputs.first() {
                    draw_image_onto_target(
                        target,
                        input,
                        None,
                        image_rect,
                        interpolation,
                        composite,
                        combined,
                        depth + 1,
                    )
                } else {
                    Ok(())
                }
            }
            Direct2dEffectKind::Opacity => {
                let opacity = match props.get(&0) {
                    Some(Direct2dEffectProperty::Float(v)) if valid_opacity(*v) => *v,
                    _ => 1.0,
                };
                if let Some(Some(input)) = inputs.first() {
                    let layer_params = Direct2dLayerParameters {
                        opacity,
                        ..Default::default()
                    };
                    target.push_layer(layer_params, None)?;
                    let res = draw_image_onto_target(
                        target,
                        input,
                        None,
                        image_rect,
                        interpolation,
                        composite,
                        base_transform,
                        depth + 1,
                    );
                    let _ = target.pop_layer();
                    res
                } else {
                    Ok(())
                }
            }
            _ => {
                for input in inputs.into_iter().flatten() {
                    draw_image_onto_target(
                        target,
                        &input,
                        None,
                        image_rect,
                        interpolation,
                        composite,
                        base_transform,
                        depth + 1,
                    )?;
                }
                Ok(())
            }
        }
    }
}

/// Direct2D 1.1 image brush (`ID2D1ImageBrush`) sourcing a bitmap, command list, or effect.
#[derive(Clone, Debug)]
pub struct Direct2dImageBrush {
    factory: Direct2dFactory,
    image: Direct2dImage,
    source_rect: Direct2dRect,
    extend_x: Direct2dExtendMode,
    extend_y: Direct2dExtendMode,
    interpolation: Direct2dInterpolationMode,
    properties: Direct2dBrushProperties,
}

impl Direct2dImageBrush {
    /// Borrow the owning factory domain.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Borrow the source image painted by this brush.
    pub fn image(&self) -> &Direct2dImage {
        &self.image
    }

    /// Return the image-space source rectangle.
    pub fn source_rect(&self) -> Direct2dRect {
        self.source_rect
    }

    /// Return the horizontal and vertical extend modes.
    pub fn extend_modes(&self) -> [Direct2dExtendMode; 2] {
        [self.extend_x, self.extend_y]
    }

    /// Return the interpolation mode.
    pub fn interpolation(&self) -> Direct2dInterpolationMode {
        self.interpolation
    }

    /// Return the brush opacity and transform properties.
    pub fn properties(&self) -> Direct2dBrushProperties {
        self.properties
    }
}

#[derive(Debug)]
struct ContextState {
    unit_mode: Direct2dUnitMode,
    primitive_blend: Direct2dPrimitiveBlend,
    target_command_list: Option<Direct2dCommandList>,
    in_draw: bool,
    local_transform: Affine,
    antialias: Direct2dAntialiasMode,
}

/// Cross-platform Direct2D 1.1 device context (`ID2D1DeviceContext`).
#[derive(Clone, Debug)]
pub struct Direct2dDeviceContext {
    target: Direct2dRenderTarget,
    context: Arc<Mutex<ContextState>>,
}

impl Direct2dFactory {
    /// Create a Direct2D 1.1 scene device context in this factory domain.
    pub fn create_scene_device_context(
        &self,
        properties: Direct2dTargetProperties,
        format: Option<Direct2dPixelFormat>,
    ) -> Direct2dResult<Direct2dDeviceContext> {
        let target = match format {
            Some(fmt) => self.create_formatted_scene_target(properties, fmt)?,
            None => self.create_scene_target(properties)?,
        };
        Ok(Direct2dDeviceContext::from_render_target(target))
    }
}

impl Direct2dDeviceContext {
    /// Wrap an existing `Direct2dRenderTarget` with Direct2D 1.1 device context capabilities.
    pub fn from_render_target(target: Direct2dRenderTarget) -> Self {
        Self {
            target,
            context: Arc::new(Mutex::new(ContextState {
                unit_mode: Direct2dUnitMode::Dips,
                primitive_blend: Direct2dPrimitiveBlend::SourceOver,
                target_command_list: None,
                in_draw: false,
                local_transform: Affine::IDENTITY,
                antialias: Direct2dAntialiasMode::PerPrimitive,
            })),
        }
    }

    /// Borrow the underlying `Direct2dRenderTarget`.
    pub fn render_target(&self) -> &Direct2dRenderTarget {
        &self.target
    }

    /// Borrow the owning factory domain.
    pub fn factory(&self) -> &Direct2dFactory {
        self.target.factory()
    }

    /// Create a new open Direct2D 1.1 command list.
    pub fn create_command_list(&self) -> Direct2dCommandList {
        Direct2dCommandList::new(self.target.factory().clone())
    }

    /// Create a built-in Direct2D 1.1 effect node.
    pub fn create_effect(&self, kind: Direct2dEffectKind) -> Direct2dEffect {
        Direct2dEffect::new(self.target.factory().clone(), kind)
    }

    /// Create a Direct2D 1.1 image brush from any `Direct2dImage`.
    pub fn create_image_brush(
        &self,
        image: Direct2dImage,
        source_rect: Direct2dRect,
        extend_x: Direct2dExtendMode,
        extend_y: Direct2dExtendMode,
        interpolation: Direct2dInterpolationMode,
        properties: Direct2dBrushProperties,
    ) -> Direct2dResult<Direct2dImageBrush> {
        if !self.target.factory().same(image.factory()) {
            return Err(D::WrongFactory);
        }
        if !source_rect.valid()
            || !valid_opacity(properties.opacity)
            || !finite_transform(properties.transform)
        {
            return Err(D::InvalidArgument);
        }
        Ok(Direct2dImageBrush {
            factory: self.target.factory().clone(),
            image,
            source_rect,
            extend_x,
            extend_y,
            interpolation,
            properties,
        })
    }

    /// Set the active unit mode (`Dips` or `Pixels`).
    pub fn set_unit_mode(&self, mode: Direct2dUnitMode) -> Direct2dResult<()> {
        let mut ctx = locked(&self.context)?;
        ctx.unit_mode = mode;
        let current_transform = ctx.local_transform;
        let has_cmd = ctx.target_command_list.is_some();
        drop(ctx);
        if !has_cmd {
            self.apply_effective_transform(current_transform)?;
        }
        Ok(())
    }

    /// Query the active unit mode.
    pub fn unit_mode(&self) -> Direct2dResult<Direct2dUnitMode> {
        Ok(locked(&self.context)?.unit_mode)
    }

    /// Set the active primitive blend mode.
    pub fn set_primitive_blend(&self, blend: Direct2dPrimitiveBlend) -> Direct2dResult<()> {
        locked(&self.context)?.primitive_blend = blend;
        Ok(())
    }

    /// Query the active primitive blend mode.
    pub fn primitive_blend(&self) -> Direct2dResult<Direct2dPrimitiveBlend> {
        Ok(locked(&self.context)?.primitive_blend)
    }

    /// Target a `Direct2dCommandList` for recording, or `None` to restore the scene render target.
    pub fn set_target(&self, command_list: Option<Direct2dCommandList>) -> Direct2dResult<()> {
        if let Some(list) = &command_list {
            if !self.target.factory().same(list.factory()) {
                return Err(D::WrongFactory);
            }
            if list.is_closed()? {
                return Err(D::WrongState);
            }
        }
        let mut ctx = locked(&self.context)?;
        if ctx.in_draw {
            return Err(D::WrongState);
        }
        ctx.target_command_list = command_list;
        Ok(())
    }

    /// Save extended Direct2D 1.1 drawing state into a `Direct2dDrawingStateBlock`.
    pub fn save_drawing_state1(&self, block: &Direct2dDrawingStateBlock) -> Direct2dResult<()> {
        let drawing = self.target.drawing_state()?;
        let text = self.target.text_rendering_parameters()?;
        let ctx = locked(&self.context)?;
        let extended = Direct2dDrawingState1 {
            drawing: Direct2dDrawingState {
                transform: ctx.local_transform,
                ..drawing
            },
            blend: ctx.primitive_blend,
            units: ctx.unit_mode,
        };
        drop(ctx);
        block.set_description1(extended)?;
        block.set_text_rendering_parameters(text)?;
        Ok(())
    }

    /// Restore extended Direct2D 1.1 drawing state from a `Direct2dDrawingStateBlock`.
    pub fn restore_drawing_state1(&self, block: &Direct2dDrawingStateBlock) -> Direct2dResult<()> {
        let extended = block.description1()?;
        let text = block.text_rendering_parameters()?;
        {
            let mut ctx = locked(&self.context)?;
            ctx.unit_mode = extended.units;
            ctx.primitive_blend = extended.blend;
            ctx.local_transform = extended.drawing.transform;
            ctx.antialias = extended.drawing.antialias;
        }
        self.target.set_antialias_mode(extended.drawing.antialias)?;
        self.target
            .set_text_antialias_mode(extended.drawing.text_antialias)?;
        self.target.set_tags(extended.drawing.tags)?;
        self.target.set_text_rendering_parameters(text)?;
        self.apply_effective_transform(extended.drawing.transform)?;
        Ok(())
    }

    /// Begin a draw batch on either the targeted command list or the backing scene target.
    pub fn begin_draw(&self) -> Direct2dResult<()> {
        let mut ctx = locked(&self.context)?;
        if ctx.in_draw {
            return Err(D::WrongState);
        }
        let targeting_cmd = ctx.target_command_list.is_some();
        ctx.in_draw = true;
        drop(ctx);
        if !targeting_cmd {
            self.target.begin_draw()?;
        }
        Ok(())
    }

    /// End the active draw batch.
    pub fn end_draw(&self) -> Direct2dResult<Direct2dDrawReport> {
        let mut ctx = locked(&self.context)?;
        if !ctx.in_draw {
            return Ok(Direct2dDrawReport {
                status: Err(D::WrongState),
                tags: [0, 0],
            });
        }
        let targeting_cmd = ctx.target_command_list.is_some();
        ctx.in_draw = false;
        drop(ctx);
        if targeting_cmd {
            let state = self.target.drawing_state()?;
            Ok(Direct2dDrawReport {
                status: Ok(()),
                tags: state.tags,
            })
        } else {
            self.target.end_draw()
        }
    }

    /// Set the drawing transform (automatically honoring `Direct2dUnitMode`).
    pub fn set_transform(&self, transform: Affine) -> Direct2dResult<()> {
        if !finite_transform(transform) {
            return Err(D::InvalidArgument);
        }
        let cmd = {
            let mut ctx = locked(&self.context)?;
            ctx.local_transform = transform;
            ctx.target_command_list.clone()
        };
        if let Some(list) = cmd {
            list.record(RecordedCommand::SetTransform(transform), None)
        } else {
            self.apply_effective_transform(transform)
        }
    }

    /// Read the caller-specified transform.
    pub fn transform(&self) -> Direct2dResult<Affine> {
        Ok(locked(&self.context)?.local_transform)
    }

    /// Clear the active target.
    pub fn clear(&self, color: Option<wire::Color>) -> Direct2dResult<()> {
        if let Some(list) = self.active_command_list()? {
            list.record(RecordedCommand::Clear(color), None)
        } else {
            self.target.clear(color)
        }
    }

    /// Fill a rectangle on the active target or command list.
    pub fn fill_rectangle(&self, rect: Direct2dRect, brush: &Direct2dBrush) -> Direct2dResult<()> {
        if let Some(list) = self.active_command_list()? {
            let transform = self.transform()?;
            let bounds = rect.transformed_edges(transform)?;
            list.record(
                RecordedCommand::FillRect {
                    rect,
                    brush: brush.clone(),
                },
                Some(bounds),
            )
        } else {
            self.target.fill_rectangle(rect, brush)
        }
    }

    /// Fill a rectangle painted by a Direct2D 1.1 `Direct2dImageBrush`.
    pub fn fill_rectangle_with_image_brush(
        &self,
        rect: Direct2dRect,
        brush: &Direct2dImageBrush,
    ) -> Direct2dResult<()> {
        if !self.target.factory().same(brush.factory()) {
            return Err(D::WrongFactory);
        }
        if !rect.valid() {
            return Err(D::InvalidArgument);
        }
        let target_transform = self.effective_transform()?;
        let brush_transform =
            layers::compose_transform(brush.properties.transform, target_transform);
        self.target
            .push_axis_aligned_clip(rect, Direct2dAntialiasMode::PerPrimitive)?;
        let has_opacity = brush.properties.opacity < 1.0;
        if has_opacity {
            self.target.push_layer(
                Direct2dLayerParameters {
                    bounds: rect,
                    opacity: brush.properties.opacity,
                    ..Default::default()
                },
                None,
            )?;
        }
        let res = draw_image_onto_target(
            &self.target,
            &brush.image,
            Some(wire::Point {
                x: rect.left,
                y: rect.top,
            }),
            Some(brush.source_rect),
            brush.interpolation,
            Direct2dCompositeMode::SourceOver,
            brush_transform,
            0,
        );
        if has_opacity {
            let _ = self.target.pop_layer();
        }
        let _ = self.target.pop_axis_aligned_clip();
        res
    }

    /// Stroke a rectangle on the active target or command list.
    pub fn draw_rectangle(
        &self,
        rect: Direct2dRect,
        width: f32,
        brush: &Direct2dBrush,
        style: Option<&Direct2dStrokeStyle>,
    ) -> Direct2dResult<()> {
        if let Some(list) = self.active_command_list()? {
            let transform = self.transform()?;
            let pad = width.max(0.0) * 0.5;
            let bounds = Direct2dRect::new(
                rect.left - pad,
                rect.top - pad,
                rect.right + pad,
                rect.bottom + pad,
            )
            .transformed_edges(transform)?;
            list.record(
                RecordedCommand::DrawRect {
                    rect,
                    width,
                    brush: brush.clone(),
                    style: style.cloned(),
                },
                Some(bounds),
            )
        } else if let Some(style) = style {
            self.target.draw_rectangle_styled(rect, width, brush, style)
        } else {
            self.target.draw_rectangle(rect, width, brush)
        }
    }

    /// Fill an ellipse on the active target or command list.
    pub fn fill_ellipse(
        &self,
        center: wire::Point,
        radii: [f32; 2],
        brush: &Direct2dBrush,
    ) -> Direct2dResult<()> {
        if let Some(list) = self.active_command_list()? {
            let transform = self.transform()?;
            let bounds = Direct2dRect::new(
                center.x - radii[0],
                center.y - radii[1],
                center.x + radii[0],
                center.y + radii[1],
            )
            .transformed_edges(transform)?;
            list.record(
                RecordedCommand::FillEllipse {
                    center,
                    radii,
                    brush: brush.clone(),
                },
                Some(bounds),
            )
        } else {
            self.target.fill_ellipse(center, radii, brush)
        }
    }

    /// Draw a Direct2D 1.1 image (bitmap, command list, or effect graph).
    pub fn draw_image(
        &self,
        image: &Direct2dImage,
        target_offset: Option<wire::Point>,
        image_rect: Option<Direct2dRect>,
        interpolation: Direct2dInterpolationMode,
        composite: Direct2dCompositeMode,
    ) -> Direct2dResult<()> {
        if !self.target.factory().same(image.factory()) {
            return Err(D::WrongFactory);
        }
        if let Some(list) = self.active_command_list()? {
            let local = image_rect.unwrap_or(image.local_bounds()?);
            let offset = target_offset.unwrap_or_default();
            let shifted = Direct2dRect::new(
                local.left + offset.x,
                local.top + offset.y,
                local.right + offset.x,
                local.bottom + offset.y,
            );
            let bounds = shifted.transformed_edges(self.transform()?)?;
            list.record(
                RecordedCommand::DrawImage {
                    image: image.clone(),
                    target_offset,
                    image_rect,
                    interpolation,
                    composite,
                },
                Some(bounds),
            )
        } else {
            let base = self.effective_transform()?;
            draw_image_onto_target(
                &self.target,
                image,
                target_offset,
                image_rect,
                interpolation,
                composite,
                base,
                0,
            )
        }
    }

    /// Compute the local-space bounds of an image in this device context's domain.
    pub fn get_image_local_bounds(&self, image: &Direct2dImage) -> Direct2dResult<Direct2dRect> {
        if !self.target.factory().same(image.factory()) {
            return Err(D::WrongFactory);
        }
        image.local_bounds()
    }

    /// Compute the world-space bounds of an image using the current transform and unit mode.
    pub fn get_image_world_bounds(&self, image: &Direct2dImage) -> Direct2dResult<Direct2dRect> {
        let local = self.get_image_local_bounds(image)?;
        let transform = self.effective_transform()?;
        local.transformed_edges(transform)
    }

    /// Obtain the finalized immutable scene after `end_draw()`.
    pub fn scene(&self) -> Direct2dResult<Direct2dScene> {
        self.target.scene()
    }

    fn active_command_list(&self) -> Direct2dResult<Option<Direct2dCommandList>> {
        let ctx = locked(&self.context)?;
        if !ctx.in_draw {
            return Err(D::WrongState);
        }
        Ok(ctx.target_command_list.clone())
    }

    fn effective_transform(&self) -> Direct2dResult<Affine> {
        let ctx = locked(&self.context)?;
        let local = ctx.local_transform;
        let units = ctx.unit_mode;
        drop(ctx);
        if units == Direct2dUnitMode::Pixels {
            let [dpi_x, dpi_y] = self.target.dpi()?;
            let pixel_to_dip = Affine([96.0 / dpi_x, 0.0, 0.0, 96.0 / dpi_y, 0.0, 0.0]);
            Ok(layers::compose_transform(local, pixel_to_dip))
        } else {
            Ok(local)
        }
    }

    fn apply_effective_transform(&self, local: Affine) -> Direct2dResult<()> {
        let units = locked(&self.context)?.unit_mode;
        let effective = if units == Direct2dUnitMode::Pixels {
            let [dpi_x, dpi_y] = self.target.dpi()?;
            let pixel_to_dip = Affine([96.0 / dpi_x, 0.0, 0.0, 96.0 / dpi_y, 0.0, 0.0]);
            layers::compose_transform(local, pixel_to_dip)
        } else {
            local
        };
        self.target.set_transform(effective)
    }
}

#[allow(clippy::too_many_arguments)]
fn draw_image_onto_target(
    target: &Direct2dRenderTarget,
    image: &Direct2dImage,
    target_offset: Option<wire::Point>,
    image_rect: Option<Direct2dRect>,
    interpolation: Direct2dInterpolationMode,
    composite: Direct2dCompositeMode,
    base_transform: Affine,
    depth: usize,
) -> Direct2dResult<()> {
    let offset = target_offset.unwrap_or_default();
    if !brush::point_is_finite(offset) {
        return Err(D::InvalidArgument);
    }
    let translated = if offset.x != 0.0 || offset.y != 0.0 {
        layers::compose_transform(
            Affine([1.0, 0.0, 0.0, 1.0, offset.x, offset.y]),
            base_transform,
        )
    } else {
        base_transform
    };
    match image {
        Direct2dImage::Bitmap(bitmap) => {
            let [w, h] = bitmap.size();
            let src = image_rect.unwrap_or_else(|| Direct2dRect::new(0.0, 0.0, w, h));
            let dst = Direct2dRect::new(0.0, 0.0, src.right - src.left, src.bottom - src.top);
            let bmp_interp = if interpolation == Direct2dInterpolationMode::NearestNeighbor {
                Direct2dBitmapInterpolation::NearestNeighbor
            } else {
                Direct2dBitmapInterpolation::Linear
            };
            let saved = target.drawing_state()?.transform;
            target.set_transform(translated)?;
            let res = target.draw_bitmap(bitmap, Some(dst), 1.0, bmp_interp, Some(src));
            let _ = target.set_transform(saved);
            res
        }
        Direct2dImage::CommandList(list) => list.replay_inner(target, translated, depth + 1),
        Direct2dImage::Effect(effect) => effect.render_into(
            target,
            translated,
            image_rect,
            interpolation,
            composite,
            depth + 1,
        ),
    }
}

fn union_rect(a: Direct2dRect, b: Direct2dRect) -> Direct2dRect {
    Direct2dRect::new(
        a.left.min(b.left),
        a.top.min(b.top),
        a.right.max(b.right),
        a.bottom.max(b.bottom),
    )
}
