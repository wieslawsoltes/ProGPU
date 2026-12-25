//! Owned portable Direct2D compatibility over the native scene producer.
use super::{NativeScene, builder::NativeSceneBuilder, execution::NativeSceneFrame, wire};
use crate::geometry::Affine;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex, MutexGuard};
use wire::constants::{SCENE_NO_INDEX as NO_INDEX, *};

mod bitmap;
mod brush;
mod device_context;
mod drawing;
mod geometry_objects;
mod glyph_outline_target;
mod glyph_target;
mod layers;
mod mesh;
mod state;
mod text;
mod text_layout;
pub use bitmap::*;
pub use brush::*;
pub use device_context::*;
pub use drawing::{Direct2dGeometry, Direct2dStrokeStyle};
pub use geometry_objects::*;
pub use layers::*;
pub use mesh::*;
pub use state::*;
pub use text::*;
pub use text_layout::*;

/// The portable provider result type with original HRESULT identities.
pub type Direct2dResult<T> = Result<T, Direct2dError>;

/// HRESULT identities used by the original portable provider.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
#[repr(i32)]
pub enum Direct2dError {
    /// The request contains an invalid source value.
    #[error("invalid Direct2D argument")]
    InvalidArgument = -2147024809,
    /// The operation is unavailable in the current drawing or recording phase.
    #[error("invalid Direct2D drawing state")]
    WrongState = -2003238911,
    /// A source resource belongs to another factory owner.
    #[error("the Direct2D resource belongs to another factory")]
    WrongFactory = -2003238894,
    /// The target has a layer or clip that prevents the requested operation.
    #[error("the render target has an active layer or clip")]
    TargetHasLayerOrClip = -2003238889,
    /// The original portable provider rejects this capability.
    #[error("the selected Direct2D route is unsupported")]
    NotImplemented = -2147467263,
    /// The allocation or retained resource capacity was exhausted.
    #[error("Direct2D allocation failed")]
    OutOfMemory = -2147024882,
    /// A provider reported that the selected interface is absent.
    #[error("the Direct2D provider has no selected interface")]
    NoInterface = -2147467262,
    /// The original provider reported an invalid input or output pointer.
    #[error("the Direct2D provider received an invalid pointer")]
    Pointer = -2147467261,
    /// A source operation failed without a more specific status.
    #[error("the Direct2D operation failed")]
    Failure = -2147467259,
    /// Preserve an external provider's exact HRESULT.
    #[error("Direct2D provider HRESULT {0:#010x}")]
    Provider(i32) = 1,
}

impl Direct2dError {
    /// Return the original signed HRESULT value.
    pub fn hresult(self) -> i32 {
        match self {
            Self::InvalidArgument => -2147024809,
            Self::WrongState => -2003238911,
            Self::WrongFactory => -2003238894,
            Self::TargetHasLayerOrClip => -2003238889,
            Self::NotImplemented => -2147467263,
            Self::OutOfMemory => -2147024882,
            Self::NoInterface => -2147467262,
            Self::Pointer => -2147467261,
            Self::Failure => -2147467259,
            Self::Provider(value) => value,
        }
    }
}

use Direct2dError as D;

fn locked<T>(value: &Mutex<T>) -> Direct2dResult<MutexGuard<'_, T>> {
    value.lock().map_err(|_| D::Failure)
}

fn builder_error(error: super::NativeSceneBuildError) -> Direct2dError {
    match error {
        super::NativeSceneBuildError::OutOfMemory
        | super::NativeSceneBuildError::CapacityExceeded => D::OutOfMemory,
        _ => D::Failure,
    }
}

/// Direct2D rectangle in independent edge coordinates.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dRect {
    /// The minimum horizontal edge.
    pub left: f32,
    /// The minimum vertical edge.
    pub top: f32,
    /// The maximum horizontal edge.
    pub right: f32,
    /// The maximum vertical edge.
    pub bottom: f32,
}

impl Direct2dRect {
    /// The original unbounded layer sentinel.
    pub const FULL_TARGET: Self = Self {
        left: -f32::MAX,
        top: -f32::MAX,
        right: f32::MAX,
        bottom: f32::MAX,
    };

    /// Construct a rectangle from its four source edges.
    pub const fn new(left: f32, top: f32, right: f32, bottom: f32) -> Self {
        Self {
            left,
            top,
            right,
            bottom,
        }
    }

    fn from_size([width, height]: [f32; 2]) -> Self {
        Self::new(0.0, 0.0, width, height)
    }

    fn finite(self) -> bool {
        [self.left, self.top, self.right, self.bottom]
            .into_iter()
            .all(f32::is_finite)
    }

    fn valid(self) -> bool {
        self.finite() && self.left <= self.right && self.top <= self.bottom
    }

    fn bounds(self) -> Direct2dResult<wire::ImageRect> {
        let width = self.right - self.left;
        let height = self.bottom - self.top;
        if !self.valid() || !width.is_finite() || !height.is_finite() {
            return Err(D::InvalidArgument);
        }
        Ok(wire::ImageRect {
            x: self.left,
            y: self.top,
            width,
            height,
        })
    }

    fn transformed(self, transform: Affine) -> Direct2dResult<wire::ImageRect> {
        self.transformed_edges(transform)?.bounds()
    }

    fn transformed_edges(self, transform: Affine) -> Direct2dResult<Self> {
        if !self.valid() || !finite_transform(transform) {
            return Err(D::InvalidArgument);
        }
        let [a, b, c, d, tx, ty] = transform.0.map(f64::from);
        let exact = [
            [self.left, self.top],
            [self.right, self.top],
            [self.right, self.bottom],
            [self.left, self.bottom],
        ]
        .map(|point| {
            let [x, y] = point.map(f64::from);
            [x * a + y * c + tx, x * b + y * d + ty]
        });
        if exact
            .into_iter()
            .flatten()
            .any(|value| !value.is_finite() || value.abs() > f64::from(f32::MAX))
        {
            return Err(D::InvalidArgument);
        }
        let corners = exact.map(|point| point.map(|value| value as f32));
        let [mut left, mut top] = corners[0];
        let (mut right, mut bottom) = (left, top);
        for [x, y] in corners.into_iter().skip(1) {
            left = left.min(x);
            top = top.min(y);
            right = right.max(x);
            bottom = bottom.max(y);
        }
        Ok(Self::new(left, top, right, bottom))
    }
}

fn wire_transform(value: Affine) -> wire::Affine2d {
    let [m11, m12, m21, m22, m31, m32] = value.0;
    wire::Affine2d {
        m11,
        m12,
        m21,
        m22,
        m31,
        m32,
    }
}

fn finite_transform(value: Affine) -> bool {
    value.0.into_iter().all(f32::is_finite)
}

fn finite_color(color: wire::Color) -> bool {
    [color.r, color.g, color.b, color.a]
        .into_iter()
        .all(f32::is_finite)
}

fn valid_opacity(value: f32) -> bool {
    (0.0..=1.0).contains(&value)
}

fn valid_dpi(dpi: [f32; 2]) -> bool {
    dpi.into_iter().all(|dpi| dpi.is_finite() && dpi > 0.0)
}

fn valid_image_size(size: [u32; 2]) -> bool {
    size.into_iter().all(|value| (1..=16384).contains(&value))
}

/// Original Direct2D alpha interpretation for target and bitmap formats.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dAlphaMode {
    /// Use the default interpretation selected by the creation route.
    #[default]
    Unknown = 0,
    /// Color channels already contain their alpha factor.
    Premultiplied = 1,
    /// Color and alpha are stored independently.
    Straight = 2,
    /// Treat all source samples as opaque.
    Ignore = 3,
}

/// Original DXGI format selector paired with the Direct2D alpha mode.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Direct2dPixelFormat {
    /// Original DXGI wire value. Zero requests the caller-specific default.
    pub format: u32,
    /// How rendering and sampling interpret the stored alpha channel.
    pub alpha: Direct2dAlphaMode,
}

impl Direct2dPixelFormat {
    /// The DXGI RGBA8 unorm format value.
    pub const RGBA8_UNORM: u32 = 28;
    /// The DXGI single-channel alpha8 unorm format value.
    pub const A8_UNORM: u32 = 65;
    /// The DXGI BGRA8 unorm format value.
    pub const BGRA8_UNORM: u32 = 87;
    const FORMATLESS: Self = Self {
        format: 0,
        alpha: Direct2dAlphaMode::Premultiplied,
    };

    fn supported_target(self) -> bool {
        matches!(
            self.format,
            Self::RGBA8_UNORM | Self::BGRA8_UNORM | Self::A8_UNORM
        ) && (self.alpha == Direct2dAlphaMode::Premultiplied
            || self.format != Self::A8_UNORM && self.alpha == Direct2dAlphaMode::Ignore)
    }

    fn with_defaults(mut self, format: u32) -> Self {
        if self.format == 0 {
            self.format = if format == 0 {
                Self::BGRA8_UNORM
            } else {
                format
            };
        }
        if self.alpha == Direct2dAlphaMode::Unknown {
            self.alpha = Direct2dAlphaMode::Premultiplied;
        }
        self
    }
}

/// The actual geometry frame and stream identity of a retained target.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Direct2dTargetProperties {
    /// Physical target extent in pixels.
    pub pixel_size: [u32; 2],
    /// Independent target DPI values in pixels per inch.
    pub dpi: [f32; 2],
    /// The scene identity carried into retained stream publication.
    pub scene_id: u64,
    /// Initial generation of the scene identity.
    pub generation: u64,
}

/// Sizing, format and compatibility selection for an owned bitmap target.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dCompatibleTargetOptions {
    /// Optional target size in device-independent units.
    pub logical_size: Option<[f32; 2]>,
    /// Optional target size in physical pixels.
    pub pixel_size: Option<[u32; 2]>,
    /// Optional format override for the resolved compatible target.
    pub pixel_format: Option<Direct2dPixelFormat>,
    /// Original compatibility flags, including GDI-compatible bit 0.
    pub flags: u32,
}

/// Original properties checked by the portable target support probe.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Direct2dTargetSupport {
    /// The source target-type selector.
    pub target_type: u32,
    /// The requested storage format and alpha interpretation.
    pub pixel_format: Direct2dPixelFormat,
    /// The original target usage flags.
    pub usage: u32,
    /// The requested minimum feature level.
    pub minimum_level: u32,
}

/// One portable Direct2D resource domain. Clones share factory identity.
#[derive(Clone, Debug, Default)]
pub struct Direct2dFactory(Arc<()>);

impl Direct2dFactory {
    /// Create an independent resource domain.
    pub fn new() -> Self {
        Self::default()
    }

    fn same(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.0, &other.0)
    }

    /// Create a formatless retained target for the specified frame.
    pub fn create_scene_target(
        &self,
        properties: Direct2dTargetProperties,
    ) -> Direct2dResult<Direct2dRenderTarget> {
        Direct2dRenderTarget::new(
            self.clone(),
            properties,
            Direct2dPixelFormat::FORMATLESS,
            false,
        )
    }

    /// Create a retained target with an explicit supported attachment format.
    pub fn create_formatted_scene_target(
        &self,
        properties: Direct2dTargetProperties,
        format: Direct2dPixelFormat,
    ) -> Direct2dResult<Direct2dRenderTarget> {
        if !valid_image_size(properties.pixel_size)
            || !valid_dpi(properties.dpi)
            || properties.scene_id == 0
            || properties.generation == 0
        {
            return Err(D::InvalidArgument);
        }
        if !format.supported_target() {
            return Err(D::NotImplemented);
        }
        Direct2dRenderTarget::new(self.clone(), properties, format, false)
    }
}

/// One owned target recorder. Clones have the same storage identity.
#[derive(Clone, Debug)]
pub struct Direct2dRenderTarget {
    factory: Direct2dFactory,
    identity: Arc<()>,
    recorder: Arc<Mutex<Recorder>>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Phase {
    New,
    Drawing,
    Ended,
}

#[derive(Debug)]
struct Recorder {
    builder: NativeSceneBuilder,
    state: state::State,
    phase: Phase,
    failure: Option<Direct2dError>,
    pixel_size: [u32; 2],
    dpi: [f32; 2],
    bitmap_dpi: [f32; 2],
    pixel_format: Direct2dPixelFormat,
    compatible: bool,
    history_dpi_valid: bool,
    clear: Option<wire::Color>,
    draw_count: u32,
    scopes: Vec<layers::Scope>,
    bitmap_resources: Vec<bitmap::ResourceEntry>,
    exported: Option<Direct2dScene>,
    glyph_capture: Option<u64>,
    glyph_serial: u64,
    glyph_prepared: bool,
}

/// Reported state of a draw, including its original diagnostic tags.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Direct2dDrawReport {
    /// The draw result or the first failure latched by the recording.
    pub status: Direct2dResult<()>,
    /// The tag pair recorded on the target.
    pub tags: [u64; 2],
}

impl Direct2dDrawReport {
    /// Return the draw status as its original HRESULT.
    pub fn hresult(self) -> i32 {
        self.status.map_or_else(Direct2dError::hresult, |()| 0)
    }
}

/// Completed scene bytes and the target policy that produced them.
#[derive(Clone, Debug)]
pub struct Direct2dScene {
    scene: Arc<NativeScene>,
    frame: NativeSceneFrame,
    leading_clear: Option<wire::Color>,
    format: Direct2dPixelFormat,
}

impl Direct2dScene {
    /// The exact retained scene generation published by this target.
    pub fn scene(&self) -> &Arc<NativeScene> {
        &self.scene
    }

    /// The actual logical-to-physical frame for this scene generation.
    pub fn frame(&self) -> NativeSceneFrame {
        self.frame
    }

    /// The published attachment clear color, when specified.
    pub fn clear_color(&self) -> Option<wire::Color> {
        self.leading_clear
    }

    /// The resolved storage format used by the published target.
    pub fn pixel_format(&self) -> Direct2dPixelFormat {
        self.format
    }

    /// Render this immutable generation through the selected device and attachment.
    #[cfg(feature = "gpu")]
    pub async fn render(
        &self,
        renderer: &mut super::engine_gpu::NativeSceneRenderer,
        resource_scope: u64,
        attachment: super::engine_gpu::NativeRenderAttachment,
    ) -> Result<super::engine_gpu::NativeSceneRenderMetrics, crate::Error> {
        use super::execution::NativeTargetFormat as F;
        let expected = match self.format.format {
            Direct2dPixelFormat::RGBA8_UNORM => Some(F::Rgba8Unorm),
            Direct2dPixelFormat::BGRA8_UNORM => Some(F::Bgra8Unorm),
            _ => None,
        };
        if expected.is_some_and(|format| format != attachment.format()) {
            return Err(crate::Error::ResourceDomain);
        }
        let external =
            super::engine_resources::NativeExternalImages::new(renderer.device(), Vec::new())?;
        renderer
            .render(
                self.scene.clone(),
                self.frame,
                resource_scope,
                attachment,
                external,
            )
            .await
    }
}

static NEXT_COMPATIBLE_SCENE_ID: AtomicU64 = AtomicU64::new(0xD2D1_0000_0000_0001);

fn next_compatible_scene_id() -> Direct2dResult<u64> {
    let mut current = NEXT_COMPATIBLE_SCENE_ID.load(Ordering::Relaxed);
    loop {
        let next = current.checked_add(1).ok_or(D::Failure)?;
        match NEXT_COMPATIBLE_SCENE_ID.compare_exchange_weak(
            current,
            next,
            Ordering::Relaxed,
            Ordering::Relaxed,
        ) {
            Ok(prev) => return Ok(prev),
            Err(actual) => current = actual,
        }
    }
}

impl Direct2dRenderTarget {
    fn new(
        factory: Direct2dFactory,
        properties: Direct2dTargetProperties,
        pixel_format: Direct2dPixelFormat,
        compatible: bool,
    ) -> Direct2dResult<Self> {
        if properties.pixel_size.contains(&0) || !valid_dpi(properties.dpi) {
            return Err(D::InvalidArgument);
        }
        let builder = NativeSceneBuilder::new(properties.scene_id, properties.generation)
            .map_err(|_| D::InvalidArgument)?;
        Ok(Self {
            factory,
            identity: Arc::new(()),
            recorder: Arc::new(Mutex::new(Recorder {
                builder,
                state: state::State::default(),
                phase: Phase::New,
                failure: None,
                pixel_size: properties.pixel_size,
                dpi: properties.dpi,
                bitmap_dpi: properties.dpi,
                pixel_format,
                compatible,
                history_dpi_valid: true,
                clear: None,
                draw_count: 0,
                scopes: Vec::new(),
                bitmap_resources: Vec::new(),
                exported: None,
                glyph_capture: None,
                glyph_serial: 0,
                glyph_prepared: false,
            })),
        })
    }

    /// The factory owner shared by this target and its resources.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Create an owned compatible bitmap target using the source size and DPI rules.
    pub fn create_compatible_target(
        &self,
        options: Direct2dCompatibleTargetOptions,
    ) -> Direct2dResult<Self> {
        if options.flags > 1 {
            return Err(D::InvalidArgument);
        }
        if options.flags == 1 {
            return Err(D::NotImplemented);
        }
        if options.logical_size.is_some_and(|size| !valid_dpi(size))
            || options
                .pixel_size
                .is_some_and(|size| !valid_image_size(size))
        {
            return Err(D::InvalidArgument);
        }
        let recorder = locked(&self.recorder)?;
        let format = options
            .pixel_format
            .unwrap_or_default()
            .with_defaults(recorder.pixel_format.format);
        if !format.supported_target() {
            return Err(D::NotImplemented);
        }
        let mut dpi = recorder.dpi;
        let mut pixel_size = options.pixel_size.unwrap_or(recorder.pixel_size);
        drop(recorder);
        if let Some(size) = options.logical_size {
            for axis in 0..2 {
                let dip = f64::from(size[axis]);
                let requested = dip * f64::from(dpi[axis]) / 96.0;
                let physical = options
                    .pixel_size
                    .map_or(requested.ceil(), |extent| f64::from(extent[axis]));
                if !(1.0..=16384.0).contains(&physical) {
                    return Err(D::InvalidArgument);
                }
                pixel_size[axis] = physical as u32;
                if options.pixel_size.is_some() || physical != requested {
                    dpi[axis] = (physical * 96.0 / dip) as f32;
                }
            }
        }
        let scene_id = next_compatible_scene_id()?;
        Self::new(
            self.factory.clone(),
            Direct2dTargetProperties {
                pixel_size,
                dpi,
                scene_id,
                generation: 1,
            },
            format,
            true,
        )
    }

    /// Return both target DPI values in pixels per inch.
    pub fn dpi(&self) -> Direct2dResult<[f32; 2]> {
        Ok(locked(&self.recorder)?.dpi)
    }

    /// Update the target DPI and apply the original compatible-history policy.
    pub fn set_dpi(&self, mut dpi: [f32; 2]) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.reject_glyph_mutation()?;
        if dpi == [0.0; 2] {
            dpi = [96.0; 2];
        }
        if !valid_dpi(dpi) {
            return recorder.latch(D::InvalidArgument);
        }
        if recorder.pixel_format.format != 0 && recorder.draw_count != 0 && dpi != recorder.dpi {
            recorder.history_dpi_valid = false;
        }
        if dpi != recorder.dpi {
            recorder.exported = None;
        }
        recorder.dpi = dpi;
        Ok(())
    }

    /// Query the physical target extent in pixels.
    pub fn pixel_size(&self) -> Direct2dResult<[u32; 2]> {
        Ok(locked(&self.recorder)?.pixel_size)
    }

    /// Query the target extent in device-independent units.
    pub fn size(&self) -> Direct2dResult<[f32; 2]> {
        Ok(locked(&self.recorder)?.logical_size())
    }

    /// Query the target's actual pixel format and alpha interpretation.
    pub fn pixel_format(&self) -> Direct2dResult<Direct2dPixelFormat> {
        Ok(locked(&self.recorder)?.pixel_format)
    }

    /// Return the original portable maximum bitmap-size report.
    pub const fn maximum_bitmap_size(&self) -> u32 {
        u32::MAX
    }

    /// Check whether this target admits the requested original properties.
    pub fn is_supported(&self, properties: Direct2dTargetSupport) -> Direct2dResult<bool> {
        let format = locked(&self.recorder)?.pixel_format.format;
        Ok(format != 0
            && properties.target_type == 0
            && properties.usage == 0
            && properties.minimum_level == 0
            && properties
                .pixel_format
                .with_defaults(format)
                .supported_target())
    }

    /// Open a draw generation and preserve compatible target history when admitted.
    pub fn begin_draw(&self) -> Direct2dResult<()> {
        locked(&self.recorder)?.begin()
    }

    /// Report the current draw status and tags while leaving the recording open.
    pub fn flush(&self) -> Direct2dResult<Direct2dDrawReport> {
        Ok(locked(&self.recorder)?.report(None))
    }

    /// Close the current generation and report its latched status and tags.
    pub fn end_draw(&self) -> Direct2dResult<Direct2dDrawReport> {
        let mut recorder = locked(&self.recorder)?;
        if recorder.reject_glyph_mutation().is_err() {
            return Ok(recorder.report(None));
        }
        if recorder.phase != Phase::Drawing {
            return Ok(recorder.report(Some(D::WrongState)));
        }
        if !recorder.scopes.is_empty() {
            let _: Direct2dResult<()> = recorder.latch(D::WrongState);
        }
        if recorder.compatible && !recorder.history_dpi_valid {
            let _: Direct2dResult<()> = recorder.latch(D::NotImplemented);
        }
        recorder.phase = Phase::Ended;
        Ok(recorder.report(None))
    }

    /// Obtain the complete immutable scene after a successful draw.
    pub fn scene(&self) -> Direct2dResult<Direct2dScene> {
        locked(&self.recorder)?.completed_scene()
    }

    fn draw(
        &self,
        operation: impl FnOnce(&mut Recorder) -> Direct2dResult<()>,
    ) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.can_draw()?;
        operation(&mut recorder).or_else(|error| recorder.latch(error))
    }

    fn draw_from_source<T>(
        &self,
        capture: impl FnOnce() -> Direct2dResult<T>,
        operation: impl FnOnce(&mut Recorder, T) -> Direct2dResult<()>,
    ) -> Direct2dResult<()> {
        let generation = {
            let mut recorder = locked(&self.recorder)?;
            recorder.can_draw()?;
            recorder.builder.generation()
        };
        let capture = capture();
        let mut recorder = locked(&self.recorder)?;
        if recorder.builder.generation() != generation {
            return Err(D::WrongState);
        }
        recorder.can_draw()?;
        capture
            .and_then(|source| operation(&mut recorder, source))
            .or_else(|error| recorder.latch(error))
    }
}

impl Recorder {
    fn logical_size(&self) -> [f32; 2] {
        std::array::from_fn(|axis| self.pixel_size[axis] as f32 * 96.0 / self.dpi[axis])
    }

    fn latch<T>(&mut self, error: Direct2dError) -> Direct2dResult<T> {
        let first = *self.failure.get_or_insert(error);
        Err(first)
    }

    fn can_draw(&mut self) -> Direct2dResult<()> {
        self.reject_glyph_mutation()?;
        if self.phase != Phase::Drawing {
            return self.latch(D::WrongState);
        }
        self.failure.map_or(Ok(()), Err)
    }

    fn report(&self, error: Option<Direct2dError>) -> Direct2dDrawReport {
        Direct2dDrawReport {
            status: error.or(self.failure).map_or(Ok(()), Err),
            tags: self.state.description.tags,
        }
    }

    fn begin(&mut self) -> Direct2dResult<()> {
        self.reject_glyph_mutation()?;
        if self.phase == Phase::Drawing {
            return self.latch(D::WrongState);
        }
        let generation = if self.phase == Phase::New {
            self.builder.generation()
        } else {
            let Some(generation) = self.builder.generation().checked_add(1) else {
                self.failure = Some(D::InvalidArgument);
                return Err(D::InvalidArgument);
            };
            generation
        };
        let preserve = self.compatible
            && self.phase == Phase::Ended
            && self.failure.is_none()
            && self.scopes.is_empty();
        self.scopes.clear();
        let builder_result = if preserve {
            self.builder.advance_generation(generation)
        } else {
            self.builder.reset(self.builder.scene_id(), generation)
        };
        if let Err(error) = builder_result {
            return self.latch(builder_error(error));
        }
        if !preserve {
            self.bitmap_resources.clear();
            self.draw_count = 0;
            self.clear = (self.pixel_format.format != 0).then_some(wire::Color {
                a: if self.pixel_format.alpha == Direct2dAlphaMode::Ignore {
                    1.0
                } else {
                    0.0
                },
                ..Default::default()
            });
            self.history_dpi_valid = true;
        }
        self.exported = None;
        self.failure = None;
        self.phase = Phase::Drawing;
        Ok(())
    }

    fn reject_glyph_mutation(&mut self) -> Direct2dResult<()> {
        if self.glyph_capture.is_some() {
            return self.latch(D::WrongState);
        }
        Ok(())
    }

    fn completed_scene(&mut self) -> Direct2dResult<Direct2dScene> {
        if self.phase != Phase::Ended
            || self.failure.is_some()
            || self.compatible && !self.history_dpi_valid
        {
            return Err(D::WrongState);
        }
        if let Some(scene) = &self.exported {
            return Ok(scene.clone());
        }
        let scene = self.capture_scene()?;
        self.exported = Some(scene.clone());
        Ok(scene)
    }

    fn capture_scene(&self) -> Direct2dResult<Direct2dScene> {
        capture_scene(
            &self.builder,
            self.pixel_size,
            self.dpi,
            self.pixel_format,
            self.clear,
        )
    }

    fn next_draw_count(&self) -> Direct2dResult<u32> {
        self.draw_count.checked_add(1).ok_or(D::OutOfMemory)
    }
}

fn capture_scene(
    builder: &NativeSceneBuilder,
    pixel_size: [u32; 2],
    dpi: [f32; 2],
    format: Direct2dPixelFormat,
    leading_clear: Option<wire::Color>,
) -> Direct2dResult<Direct2dScene> {
    let (bytes, _) = builder.build().map_err(builder_error)?;
    let scene = Arc::new(NativeScene::new(bytes).map_err(|error| {
        if error.error.out_of_memory {
            D::OutOfMemory
        } else {
            D::Failure
        }
    })?);
    let scales = dpi.map(|value| value / 96.0);
    let mut frame = NativeSceneFrame::new(pixel_size, scales[0]);
    frame.scene_id = builder.scene_id();
    frame.generation = builder.generation();
    if let Some(clear) = leading_clear {
        frame.clear_color = wire::Color {
            r: clear.r * clear.a,
            g: clear.g * clear.a,
            b: clear.b * clear.a,
            a: clear.a,
        };
    } else {
        frame.flags |= SCENE_FRAME_PRESERVE_TARGET;
    }
    if dpi[0] != dpi[1] {
        frame.flags |= SCENE_FRAME_PRESENTATION;
        frame.presentation = presentation(pixel_size, scales);
    }
    Ok(Direct2dScene {
        scene,
        frame,
        leading_clear,
        format,
    })
}

fn presentation(
    [width, height]: [u32; 2],
    [dpi_scale_x, dpi_scale_y]: [f32; 2],
) -> wire::Presentation {
    wire::Presentation {
        struct_size: wire::Presentation::WIRE_SIZE as u32,
        viewport_width: width,
        viewport_height: height,
        dpi_scale_x,
        dpi_scale_y,
        ..Default::default()
    }
}
