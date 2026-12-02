use super::*;
use crate::native_scene::NativeSceneImageOptions;
use layers::Scope;
use std::sync::Weak;
mod brush_source;
mod lock_storage;
mod stroke;
pub(super) use brush_source::BitmapPaint;
pub use brush_source::*;
pub use lock_storage::Direct2dBitmapLock;
pub use stroke::*;

/// Integer bitmap rectangle expressed as pixel edges.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Direct2dPixelRect {
    /// Inclusive left pixel edge.
    pub left: u32,
    /// Inclusive top pixel edge.
    pub top: u32,
    /// Exclusive right pixel edge.
    pub right: u32,
    /// Exclusive bottom pixel edge.
    pub bottom: u32,
}

impl Direct2dPixelRect {
    /// Construct a rectangle from its left, top, right, and bottom edges.
    pub const fn new(left: u32, top: u32, right: u32, bottom: u32) -> Self {
        Self {
            left,
            top,
            right,
            bottom,
        }
    }

    fn whole([width, height]: [u32; 2]) -> Self {
        Self::new(0, 0, width, height)
    }

    fn extent(self, size: [u32; 2]) -> Direct2dResult<[u32; 2]> {
        if self.left >= self.right
            || self.top >= self.bottom
            || self.right > size[0]
            || self.bottom > size[1]
        {
            return Err(D::InvalidArgument);
        }
        Ok([self.right - self.left, self.bottom - self.top])
    }

    fn wire_rect(self, [width, height]: [u32; 2]) -> wire::ImageRect {
        wire::ImageRect {
            x: self.left as f32,
            y: self.top as f32,
            width: width as f32,
            height: height as f32,
        }
    }
}

/// Pixel representation and resolution of a Direct2D bitmap.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dBitmapProperties {
    /// Pixel channel layout and alpha interpretation.
    pub format: Direct2dPixelFormat,
    /// Horizontal and vertical resolution in dots per inch.
    pub dpi: [f32; 2],
}

/// Dimensions and properties of an owned bitmap.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Direct2dBitmapDescriptor {
    /// Width and height in pixels.
    pub pixel_size: [u32; 2],
    /// Pixel representation and resolution.
    pub properties: Direct2dBitmapProperties,
}

/// Sampling selection for bitmap draws and brushes.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dBitmapInterpolation {
    /// Choose a nearest source texel.
    NearestNeighbor = 0,
    /// Interpolate adjacent source texels linearly.
    #[default]
    Linear = 1,
}

/// Original Direct2D content selector for an aliased opacity-mask fill.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dOpacityMaskContent {
    /// Mask carries graphics coverage.
    #[default]
    Graphics = 0,
    /// Mask carries natural text coverage.
    TextNatural = 1,
    /// Mask carries GDI-compatible text coverage.
    TextGdiCompatible = 2,
}

impl Direct2dBitmapInterpolation {
    fn sampling(self) -> u32 {
        match self {
            Self::NearestNeighbor => IMAGE_SAMPLING_NEAREST,
            Self::Linear => IMAGE_SAMPLING_LINEAR,
        }
    }
}

/// A safe interface-query result retains any supplied owner until classified.
pub struct Direct2dBitmapQuery<T> {
    /// Original HRESULT returned by the interface query.
    pub hresult: i32,
    /// Interface returned by the provider, if any, including on failure.
    pub interface: Option<T>,
}

/// Typed replacement for the portable private bitmap and scene-source queries.
pub trait Direct2dSharedBitmapSource {
    /// Return the factory associated with this source's resource domain.
    fn factory(&self) -> &Direct2dFactory;
    /// Query for the native bitmap backing interface.
    fn query_bitmap_resource(&self) -> Direct2dBitmapQuery<Direct2dBitmap>;
    /// Query for a retained scene backing after the original no-interface result.
    fn query_scene_source(&self) -> Direct2dBitmapQuery<Direct2dRenderTarget>;
    /// Return the advertised bitmap dimensions and format.
    fn descriptor(&self) -> Direct2dResult<Direct2dBitmapDescriptor>;
}

/// Formats supported by the original decoded bitmap source route.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Direct2dSourcePixelFormat {
    /// Eight-bit alpha coverage.
    Alpha8,
    /// BGRA bytes with premultiplied alpha.
    PremultipliedBgra8,
    /// RGBA bytes with premultiplied alpha.
    PremultipliedRgba8,
    /// BGRA bytes with straight alpha.
    StraightBgra8,
    /// RGBA bytes with straight alpha.
    StraightRgba8,
}

/// Caller-owned decoder with the portable bitmap-source contract.
pub trait Direct2dBitmapPixelSource {
    /// Return the current source width and height in pixels.
    fn pixel_size(&self) -> Direct2dResult<[u32; 2]>;
    /// Return the source channel encoding and alpha interpretation.
    fn pixel_format(&self) -> Direct2dResult<Direct2dSourcePixelFormat>;
    /// Copy the requested source pixels into caller-owned rows at the supplied pitch.
    fn copy_pixels(&self, row_bytes: u32, destination: &mut [u8]) -> Direct2dResult<()>;
}

/// Owned bitmap with a stable resource domain and immutable published generations.
#[derive(Clone, Debug)]
pub struct Direct2dBitmap {
    factory: Direct2dFactory,
    descriptor: Direct2dBitmapDescriptor,
    storage: Storage,
}

#[derive(Clone, Debug)]
enum Storage {
    Memory(Arc<MemoryStorage>),
    Locked(lock_storage::LockedStorage),
    Scene(Direct2dRenderTarget),
}

#[derive(Debug)]
struct MemoryStorage {
    descriptor: Direct2dBitmapDescriptor,
    state: Mutex<MemoryState>,
}

#[derive(Debug)]
struct MemoryState {
    generation: u64,
    row_bytes: u32,
    content: MemoryContent,
    exported: Option<Direct2dScene>,
}

#[derive(Debug)]
enum MemoryContent {
    Raw(Arc<[u8]>),
    Retained(NativeSceneBuilder),
}

#[derive(Clone, Debug)]
enum ResourceOwner {
    Memory(Arc<MemoryStorage>),
    Locked(Direct2dBitmapLock),
    Scene(Weak<Mutex<Recorder>>),
}

impl ResourceOwner {
    fn same(&self, other: &Self) -> bool {
        match (self, other) {
            (Self::Memory(a), Self::Memory(b)) => Arc::ptr_eq(a, b),
            (Self::Locked(a), Self::Locked(b)) => a.same(b),
            (Self::Scene(a), Self::Scene(b)) => Weak::ptr_eq(a, b),
            _ => false,
        }
    }
}

#[derive(Debug)]
pub(super) struct ResourceEntry {
    owner: ResourceOwner,
    scene_id: u64,
    generation: u64,
    resource: u32,
}

struct Snapshot {
    owner: ResourceOwner,
    descriptor: Direct2dBitmapDescriptor,
    scene_id: u64,
    generation: u64,
    row_bytes: u32,
    content: Content,
    preserve_raw_alpha: bool,
}

enum Content {
    Raw(Arc<[u8]>),
    Picture(Direct2dScene),
}

impl Snapshot {
    fn append(&self, builder: &mut NativeSceneBuilder) -> Direct2dResult<u32> {
        let [width, height] = self.descriptor.pixel_size;
        match &self.content {
            Content::Raw(bytes) => match self.descriptor.properties.format.format {
                Direct2dPixelFormat::RGBA8_UNORM => {
                    builder.add_rgba8_image(width, height, self.row_bytes, bytes)
                }
                Direct2dPixelFormat::BGRA8_UNORM => {
                    builder.add_bgra8_image(width, height, self.row_bytes, bytes)
                }
                Direct2dPixelFormat::A8_UNORM => {
                    builder.add_r8_image(width, height, self.row_bytes, bytes)
                }
                _ => return Err(D::NotImplemented),
            }
            .map_err(builder_error),
            Content::Picture(scene) => append_picture(builder, scene),
        }
    }

    fn picture(&self) -> bool {
        matches!(self.content, Content::Picture(_))
    }

    fn copy_pixels(
        &self,
        rectangle: Direct2dPixelRect,
        destination: &mut [u8],
        row_bytes: u32,
    ) -> Direct2dResult<()> {
        let Content::Raw(pixels) = &self.content else {
            return Err(D::NotImplemented);
        };
        let format = self.descriptor.properties.format;
        let extent = rectangle.extent(self.descriptor.pixel_size)?;
        let length = byte_extent(extent, row_bytes, format)?;
        let destination = destination.get_mut(..length).ok_or(D::InvalidArgument)?;
        copy_rows(
            pixels,
            self.row_bytes,
            [rectangle.left, rectangle.top],
            destination,
            row_bytes,
            [0, 0],
            extent,
            format,
        );
        if !self.preserve_raw_alpha && format.alpha == Direct2dAlphaMode::Ignore {
            for row in 0..extent[1] as usize {
                let start = row * row_bytes as usize;
                for pixel in destination[start..start + extent[0] as usize * 4].chunks_exact_mut(4)
                {
                    pixel[3] = 255;
                }
            }
        }
        Ok(())
    }
}

impl Direct2dRenderTarget {
    /// Create an owned bitmap and copy the supplied initial rows when present.
    pub fn create_bitmap(
        &self,
        pixel_size: [u32; 2],
        source: Option<(&[u8], u32)>,
        mut properties: Direct2dBitmapProperties,
    ) -> Direct2dResult<Direct2dBitmap> {
        if !valid_image_size(pixel_size) {
            return Err(D::InvalidArgument);
        }
        properties.format = properties
            .format
            .with_defaults(Direct2dPixelFormat::BGRA8_UNORM);
        if !supported_bitmap_format(properties.format) {
            return Err(D::NotImplemented);
        }
        if properties.dpi == [0.0; 2] {
            properties.dpi = self.dpi()?;
        }
        if !valid_dpi(properties.dpi) {
            return Err(D::InvalidArgument);
        }
        let minimum = pixel_size[0] * pixel_bytes(properties.format);
        let row_bytes = source.map_or(minimum, |(_, pitch)| pitch);
        let length = byte_extent(pixel_size, row_bytes, properties.format)?;
        let mut bytes = allocate_bytes(length)?;
        if let Some((source, _)) = source {
            bytes.extend_from_slice(source.get(..length).ok_or(D::InvalidArgument)?);
        } else {
            bytes.resize(length, 0);
        }
        let descriptor = Direct2dBitmapDescriptor {
            pixel_size,
            properties,
        };
        Ok(Direct2dBitmap::new_raw(
            self.factory.clone(),
            descriptor,
            row_bytes,
            bytes,
        ))
    }

    /// Realize a bitmap by copying the provider's source pixels.
    pub fn create_bitmap_from_source(
        &self,
        query: Direct2dBitmapQuery<&dyn Direct2dBitmapPixelSource>,
        properties: Option<Direct2dBitmapProperties>,
    ) -> Direct2dResult<Direct2dBitmap> {
        if query.hresult < 0 {
            return Err(D::Provider(query.hresult));
        }
        let source = query.interface.ok_or(D::Failure)?;
        let pixel_size = source.pixel_size()?;
        if !valid_image_size(pixel_size) {
            return Err(D::InvalidArgument);
        }
        let (source_format, premultiply) = match source.pixel_format()? {
            Direct2dSourcePixelFormat::Alpha8 => (Direct2dPixelFormat::A8_UNORM, false),
            Direct2dSourcePixelFormat::PremultipliedBgra8 => {
                (Direct2dPixelFormat::BGRA8_UNORM, false)
            }
            Direct2dSourcePixelFormat::PremultipliedRgba8 => {
                (Direct2dPixelFormat::RGBA8_UNORM, false)
            }
            Direct2dSourcePixelFormat::StraightBgra8 => (Direct2dPixelFormat::BGRA8_UNORM, true),
            Direct2dSourcePixelFormat::StraightRgba8 => (Direct2dPixelFormat::RGBA8_UNORM, true),
        };
        let mut properties = properties.unwrap_or_default();
        properties.format = properties.format.with_defaults(source_format);
        if properties.format.format != source_format || !supported_bitmap_format(properties.format)
        {
            return Err(D::NotImplemented);
        }
        if properties.dpi == [0.0; 2] {
            properties.dpi = [96.0; 2];
        }
        if !valid_dpi(properties.dpi) {
            return Err(D::InvalidArgument);
        }
        let row_bytes = pixel_size[0] * pixel_bytes(properties.format);
        let length = byte_extent(pixel_size, row_bytes, properties.format)?;
        let mut pixels = allocate_bytes(length)?;
        pixels.resize(length, 0);
        source.copy_pixels(row_bytes, &mut pixels)?;
        if premultiply && properties.format.alpha == Direct2dAlphaMode::Premultiplied {
            for rgba in pixels.chunks_exact_mut(4) {
                let alpha = u16::from(rgba[3]);
                for channel in &mut rgba[..3] {
                    let value = u16::from(*channel) * alpha + 128;
                    *channel = ((value + (value >> 8)) >> 8) as u8;
                }
            }
        }
        let descriptor = Direct2dBitmapDescriptor {
            pixel_size,
            properties,
        };
        Ok(Direct2dBitmap::new_raw(
            self.factory.clone(),
            descriptor,
            row_bytes,
            pixels,
        ))
    }

    /// Return a bitmap alias of a compatible target's backing resource.
    pub fn bitmap(&self) -> Direct2dResult<Direct2dBitmap> {
        let recorder = locked(&self.recorder)?;
        if !recorder.compatible {
            return Err(D::NotImplemented);
        }
        Ok(self.scene_bitmap(&recorder))
    }

    fn scene_bitmap(&self, recorder: &Recorder) -> Direct2dBitmap {
        Direct2dBitmap {
            factory: self.factory.clone(),
            descriptor: Direct2dBitmapDescriptor {
                pixel_size: recorder.pixel_size,
                properties: Direct2dBitmapProperties {
                    format: recorder.pixel_format,
                    dpi: recorder.bitmap_dpi,
                },
            },
            storage: Storage::Scene(self.clone()),
        }
    }

    /// Create a shared bitmap using the provider's original backing query result.
    pub fn create_shared_bitmap(
        &self,
        source: &impl Direct2dSharedBitmapSource,
        properties: Option<Direct2dBitmapProperties>,
    ) -> Direct2dResult<Direct2dBitmap> {
        if !source.factory().same(&self.factory) {
            return Err(D::WrongFactory);
        }
        let query = source.query_bitmap_resource();
        let storage = if query.hresult >= 0 {
            let bitmap = query.interface.ok_or(D::NotImplemented)?;
            if !bitmap.factory.same(&self.factory) {
                return Err(D::WrongFactory);
            }
            bitmap.storage
        } else if query.hresult == D::NoInterface.hresult() && query.interface.is_none() {
            let alternative = source.query_scene_source();
            if alternative.hresult < 0 {
                return Err(D::Provider(alternative.hresult));
            }
            Storage::Scene(alternative.interface.ok_or(D::NotImplemented)?)
        } else {
            return Err(D::Provider(query.hresult));
        };
        let descriptor = source.descriptor()?;
        if descriptor.pixel_size.contains(&0)
            || !supported_bitmap_format(descriptor.properties.format)
        {
            return Err(D::NotImplemented);
        }
        if !storage.matches_descriptor(&self.factory, descriptor)? {
            return Err(D::InvalidArgument);
        }
        let actual = if let Some(mut properties) = properties {
            if properties.format.format == 0 {
                properties.format.format = descriptor.properties.format.format;
            }
            if properties.format.alpha == Direct2dAlphaMode::Unknown {
                properties.format.alpha = descriptor.properties.format.alpha;
            }
            if properties.dpi == [0.0; 2] {
                properties.dpi = self.dpi()?;
            }
            properties
        } else {
            descriptor.properties
        };
        if actual.format.format != descriptor.properties.format.format
            || !supported_bitmap_format(actual.format)
        {
            return Err(D::NotImplemented);
        }
        if !valid_dpi(actual.dpi) {
            return Err(D::InvalidArgument);
        }
        Ok(Direct2dBitmap {
            factory: self.factory.clone(),
            descriptor: Direct2dBitmapDescriptor {
                properties: actual,
                ..descriptor
            },
            storage,
        })
    }

    /// Record a sampled bitmap draw and retain the selected source generation.
    pub fn draw_bitmap(
        &self,
        bitmap: &Direct2dBitmap,
        destination: Option<Direct2dRect>,
        opacity: f32,
        interpolation: Direct2dBitmapInterpolation,
        source: Option<Direct2dRect>,
    ) -> Direct2dResult<()> {
        let generation = {
            let mut recorder = locked(&self.recorder)?;
            recorder.can_draw()?;
            if !valid_opacity(opacity) {
                return recorder.latch(D::InvalidArgument);
            }
            if !bitmap.factory.same(&self.factory) {
                return recorder.latch(D::WrongFactory);
            }
            if bitmap.storage.is_target(self) {
                return recorder.latch(D::WrongState);
            }
            recorder.builder.generation()
        };
        let capture = bitmap.snapshot();
        let mut recorder = locked(&self.recorder)?;
        if recorder.builder.generation() != generation {
            return Err(D::WrongState);
        }
        recorder.can_draw()?;
        capture
            .and_then(|capture| {
                recorder.draw_bitmap(capture, destination, opacity, interpolation, source)
            })
            .or_else(|error| recorder.latch(error))
    }

    /// Record an aliased opacity-mask fill using a material brush.
    pub fn fill_opacity_mask(
        &self,
        mask: &Direct2dBitmap,
        brush: &Direct2dBrush,
        _content: Direct2dOpacityMaskContent,
        destination: Option<Direct2dRect>,
        source: Option<Direct2dRect>,
    ) -> Direct2dResult<()> {
        let generation = {
            let mut recorder = locked(&self.recorder)?;
            recorder.can_draw()?;
            if recorder.state.description.antialias != Direct2dAntialiasMode::Aliased
                || mask.storage.is_target(self)
            {
                return recorder.latch(D::WrongState);
            }
            if !mask.factory.same(&self.factory) || !brush.factory().same(&self.factory) {
                return recorder.latch(D::WrongFactory);
            }
            recorder.builder.generation()
        };
        let size = mask.size();
        let capture = mask.snapshot();
        let mut recorder = locked(&self.recorder)?;
        if recorder.builder.generation() != generation {
            return Err(D::WrongState);
        }
        recorder.can_draw()?;
        if recorder.state.description.antialias != Direct2dAntialiasMode::Aliased {
            return recorder.latch(D::WrongState);
        }
        let result = capture.and_then(|capture| {
            let (destination, source) = opacity_rectangles(size, destination, source)?;
            recorder.fill_bitmap_mask(capture, brush, &self.factory, destination, source)
        });
        result.or_else(|error| recorder.latch(error))
    }

    /// Record an aliased opacity-mask fill using a retained bitmap brush.
    pub fn fill_opacity_mask_with_bitmap_brush(
        &self,
        mask: &Direct2dBitmap,
        brush: &Direct2dBitmapBrush,
        _content: Direct2dOpacityMaskContent,
        destination: Option<Direct2dRect>,
        source: Option<Direct2dRect>,
    ) -> Direct2dResult<()> {
        self.draw_from_source(
            || {
                if self.drawing_state()?.antialias != Direct2dAntialiasMode::Aliased
                    || mask.storage.is_target(self)
                {
                    return Err(D::WrongState);
                }
                if !mask.factory.same(&self.factory) {
                    return Err(D::WrongFactory);
                }
                Ok((mask.snapshot()?, brush.capture(self)?))
            },
            |recorder, (capture, paint)| {
                let state = recorder.state.description;
                if state.antialias != Direct2dAntialiasMode::Aliased {
                    return Err(D::WrongState);
                }
                let (destination, source) = opacity_rectangles(mask.size(), destination, source)?;
                let bounds = destination.transformed(state.transform)?;
                if layers::empty(bounds) {
                    return Ok(());
                }
                let count = recorder.next_draw_count()?;
                let mask =
                    recorder.add_bitmap_mask(&capture, destination, source, bounds, count)?;
                recorder.append_bitmap_brush_draw(&paint, destination, mask)
            },
        )
    }

    /// Copy caller-owned rows into the target's bitmap backing.
    pub fn copy_from_memory(
        &self,
        destination: Option<Direct2dPixelRect>,
        bytes: &[u8],
        row_bytes: u32,
    ) -> Direct2dResult<()> {
        let mut recorder = locked(&self.recorder)?;
        recorder.can_copy()?;
        let rectangle =
            destination.unwrap_or_else(|| Direct2dPixelRect::whole(recorder.pixel_size));
        let size = rectangle.extent(recorder.pixel_size)?;
        let format = recorder.pixel_format;
        let length = byte_extent(size, row_bytes, format)?;
        let bytes = bytes.get(..length).ok_or(D::InvalidArgument)?;
        let full = rectangle == Direct2dPixelRect::whole(recorder.pixel_size);
        let destination = pixel_destination([rectangle.left, rectangle.top], size, recorder.dpi);
        let image = copy_draw(
            size,
            row_bytes,
            Direct2dPixelRect::whole(size).wire_rect(size),
            destination,
            format,
            false,
        );
        let matrix = alpha_matrix(format, false);
        recorder.record_copy(full, |builder| {
            builder.copy_image_from_memory_outside_clips(
                image,
                storage_flags(format),
                bytes,
                matrix.as_ref(),
            )
        })
    }

    /// Copy a bitmap rectangle into the target's backing at the destination origin.
    pub fn copy_from_bitmap(
        &self,
        destination: Option<[u32; 2]>,
        source: &Direct2dBitmap,
        region: Option<Direct2dPixelRect>,
    ) -> Direct2dResult<()> {
        if !source.factory.same(&self.factory) {
            return Err(D::WrongFactory);
        }
        let capture = source.capture_for_copy()?;
        let mut recorder = locked(&self.recorder)?;
        recorder.can_copy()?;
        let (rectangle, extent, point) = copy_extent(
            capture.descriptor,
            recorder.pixel_size,
            recorder.pixel_format,
            destination,
            region,
        )?;
        if source.storage.is_target(self) && [rectangle.left, rectangle.top] == point {
            return if recorder.history_dpi_valid {
                Ok(())
            } else {
                Err(D::NotImplemented)
            };
        }
        let full = point == [0, 0] && extent == recorder.pixel_size;
        let destination = pixel_destination(point, extent, recorder.dpi);
        let format = recorder.pixel_format;
        let (image, matrix) = capture.image(rectangle, extent, destination, format);
        recorder.record_copy(full, |builder| {
            builder.copy_image_from_builder_outside_clips(
                capture.builder,
                capture.resource,
                image,
                matrix.as_ref(),
            )
        })
    }

    /// Copy a render-target rectangle into this target's bitmap backing.
    pub fn copy_from_render_target(
        &self,
        destination: Option<[u32; 2]>,
        source: &Direct2dRenderTarget,
        region: Option<Direct2dPixelRect>,
    ) -> Direct2dResult<()> {
        let source = {
            let recorder = locked(&source.recorder)?;
            source.scene_bitmap(&recorder)
        };
        self.copy_from_bitmap(destination, &source, region)
    }
}

impl Storage {
    fn is_target(&self, target: &Direct2dRenderTarget) -> bool {
        matches!(self, Self::Scene(source) if Arc::ptr_eq(&source.recorder, &target.recorder))
    }

    fn matches_descriptor(
        &self,
        factory: &Direct2dFactory,
        descriptor: Direct2dBitmapDescriptor,
    ) -> Direct2dResult<bool> {
        let (size, format) = match self {
            Self::Memory(memory) => (
                memory.descriptor.pixel_size,
                memory.descriptor.properties.format.format,
            ),
            Self::Locked(lock) => (
                lock.descriptor.pixel_size,
                lock.descriptor.properties.format.format,
            ),
            Self::Scene(target) => {
                if !target.factory.same(factory) {
                    return Err(D::WrongFactory);
                }
                let recorder = locked(&target.recorder)?;
                (recorder.pixel_size, recorder.pixel_format.format)
            }
        };
        Ok(size == descriptor.pixel_size && format == descriptor.properties.format.format)
    }
}

impl Direct2dSharedBitmapSource for Direct2dBitmap {
    fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    fn query_bitmap_resource(&self) -> Direct2dBitmapQuery<Self> {
        Direct2dBitmapQuery {
            hresult: 0,
            interface: Some(self.clone()),
        }
    }

    fn query_scene_source(&self) -> Direct2dBitmapQuery<Direct2dRenderTarget> {
        Direct2dBitmapQuery {
            hresult: D::NoInterface.hresult(),
            interface: None,
        }
    }

    fn descriptor(&self) -> Direct2dResult<Direct2dBitmapDescriptor> {
        Ok(self.descriptor)
    }
}

impl Direct2dBitmap {
    fn new_raw(
        factory: Direct2dFactory,
        descriptor: Direct2dBitmapDescriptor,
        row_bytes: u32,
        bytes: Vec<u8>,
    ) -> Self {
        Self {
            factory,
            descriptor,
            storage: Storage::Memory(Arc::new(MemoryStorage {
                descriptor,
                state: Mutex::new(MemoryState {
                    generation: 1,
                    row_bytes,
                    content: MemoryContent::Raw(bytes.into()),
                    exported: None,
                }),
            })),
        }
    }

    /// Borrow the factory that owns this bitmap's resource domain.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Return the bitmap's pixel dimensions and properties.
    pub fn descriptor(&self) -> Direct2dBitmapDescriptor {
        self.descriptor
    }

    /// Return the bitmap's width and height in device-independent units.
    pub fn size(&self) -> [f32; 2] {
        let desc = self.descriptor;
        std::array::from_fn(|axis| desc.pixel_size[axis] as f32 * 96.0 / desc.properties.dpi[axis])
    }

    fn snapshot(&self) -> Direct2dResult<Snapshot> {
        let (owner, generation, row_bytes, content) = match &self.storage {
            Storage::Memory(memory) => {
                let mut state = locked(&memory.state)?;
                let (row_bytes, content) = match &state.content {
                    MemoryContent::Raw(pixels) => (state.row_bytes, Content::Raw(pixels.clone())),
                    MemoryContent::Retained(builder) => {
                        let scene = if let Some(scene) = &state.exported {
                            scene.clone()
                        } else {
                            let scene = capture_bitmap_builder(builder, memory.descriptor)?;
                            state.exported = Some(scene.clone());
                            scene
                        };
                        (memory.descriptor.pixel_size[0] * 4, Content::Picture(scene))
                    }
                };
                (
                    ResourceOwner::Memory(memory.clone()),
                    state.generation,
                    row_bytes,
                    content,
                )
            }
            Storage::Scene(target) => {
                let mut recorder = locked(&target.recorder)?;
                recorder.admit_capture(false)?;
                let scene = recorder.completed_scene()?;
                (
                    ResourceOwner::Scene(Arc::downgrade(&target.recorder)),
                    scene.frame.generation,
                    recorder.pixel_size[0] * 4,
                    Content::Picture(scene),
                )
            }
            Storage::Locked(lock) => return lock.snapshot(self.descriptor),
        };
        let scene_id = match &content {
            Content::Raw(_) => 0,
            Content::Picture(scene) => scene.frame.scene_id,
        };
        Ok(Snapshot {
            owner,
            descriptor: self.descriptor,
            scene_id,
            generation,
            row_bytes,
            content,
            preserve_raw_alpha: false,
        })
    }

    /// Copy the current bitmap generation's pixel rows into an owned buffer.
    pub fn copy_pixels(
        &self,
        rectangle: Option<Direct2dPixelRect>,
        destination: &mut [u8],
        row_bytes: u32,
    ) -> Direct2dResult<()> {
        let capture = self.snapshot()?;
        let rectangle =
            rectangle.unwrap_or_else(|| Direct2dPixelRect::whole(capture.descriptor.pixel_size));
        capture.copy_pixels(rectangle, destination, row_bytes)
    }

    /// Copy caller-owned rows into this bitmap and publish the resulting generation.
    pub fn copy_from_memory(
        &self,
        destination: Option<Direct2dPixelRect>,
        bytes: &[u8],
        row_bytes: u32,
    ) -> Direct2dResult<()> {
        match &self.storage {
            Storage::Memory(memory) => memory.write(destination, bytes, row_bytes),
            Storage::Locked(lock) => lock.write(destination, bytes, row_bytes),
            Storage::Scene(target) => target.copy_from_memory(destination, bytes, row_bytes),
        }
    }

    /// Copy a region of another bitmap into this bitmap's backing.
    pub fn copy_from_bitmap(
        &self,
        destination: Option<[u32; 2]>,
        source: &Direct2dBitmap,
        region: Option<Direct2dPixelRect>,
    ) -> Direct2dResult<()> {
        if !source.factory.same(&self.factory) {
            return Err(D::WrongFactory);
        }
        let memory = match &self.storage {
            Storage::Memory(memory) => memory,
            Storage::Locked(lock) => {
                let capture = source.snapshot()?;
                let (rectangle, pixels, pitch) =
                    stage_bitmap_rows(&capture, lock.descriptor, destination, region)?;
                return lock.write(Some(rectangle), &pixels, pitch);
            }
            Storage::Scene(target) => return target.copy_from_bitmap(destination, source, region),
        };
        if !matches!(source.storage, Storage::Scene(_)) {
            let capture = source.snapshot()?;
            if matches!(capture.content, Content::Raw(_)) {
                let (rectangle, pixels, pitch) =
                    stage_bitmap_rows(&capture, memory.descriptor, destination, region)?;
                return memory.write(Some(rectangle), &pixels, pitch);
            }
        }
        memory.write_capture(source.capture_for_copy()?, destination, region)
    }

    /// Copy a render-target region into this bitmap's backing.
    pub fn copy_from_render_target(
        &self,
        destination: Option<[u32; 2]>,
        source: &Direct2dRenderTarget,
        region: Option<Direct2dPixelRect>,
    ) -> Direct2dResult<()> {
        if matches!(self.storage, Storage::Locked(_)) {
            return Err(D::NotImplemented);
        }
        let source = {
            let recorder = locked(&source.recorder)?;
            source.scene_bitmap(&recorder)
        };
        self.copy_from_bitmap(destination, &source, region)
    }

    fn capture_for_copy(&self) -> Direct2dResult<CopyCapture> {
        let mut staging = NativeSceneBuilder::new(1, 1).map_err(builder_error)?;
        match &self.storage {
            Storage::Locked(lock) => {
                let capture = lock.snapshot(self.descriptor)?;
                let resource = capture.append(&mut staging)?;
                Ok(CopyCapture::new(
                    staging,
                    resource,
                    capture.descriptor,
                    capture.row_bytes,
                    false,
                ))
            }
            Storage::Memory(memory) => {
                let state = locked(&memory.state)?;
                match &state.content {
                    MemoryContent::Raw(bytes) => {
                        let capture = Snapshot {
                            owner: ResourceOwner::Memory(memory.clone()),
                            descriptor: self.descriptor,
                            scene_id: 0,
                            generation: state.generation,
                            row_bytes: state.row_bytes,
                            content: Content::Raw(bytes.clone()),
                            preserve_raw_alpha: false,
                        };
                        let resource = capture.append(&mut staging)?;
                        Ok(CopyCapture::new(
                            staging,
                            resource,
                            capture.descriptor,
                            capture.row_bytes,
                            false,
                        ))
                    }
                    MemoryContent::Retained(builder) => {
                        if let Some(copy) = full_image_source(
                            builder,
                            self.descriptor,
                            memory.descriptor,
                            &mut staging,
                        )? {
                            return Ok(copy.finish(staging, self.descriptor));
                        }
                        let scene = capture_bitmap_builder(builder, memory.descriptor)?;
                        let resource = append_picture(&mut staging, &scene)?;
                        Ok(CopyCapture::new(
                            staging,
                            resource,
                            self.descriptor,
                            self.descriptor.pixel_size[0] * 4,
                            true,
                        ))
                    }
                }
            }
            Storage::Scene(source) => {
                let mut source = locked(&source.recorder)?;
                source.admit_capture(true)?;
                let descriptor = Direct2dBitmapDescriptor {
                    pixel_size: source.pixel_size,
                    properties: Direct2dBitmapProperties {
                        format: source.pixel_format,
                        dpi: source.dpi,
                    },
                };
                if let Some(copy) =
                    full_image_source(&source.builder, self.descriptor, descriptor, &mut staging)?
                {
                    return Ok(copy.finish(staging, self.descriptor));
                }
                let scene = if source.phase == Phase::Drawing {
                    source.capture_scene()?
                } else {
                    source.completed_scene()?
                };
                let resource = append_picture(&mut staging, &scene)?;
                Ok(CopyCapture::new(
                    staging,
                    resource,
                    self.descriptor,
                    self.descriptor.pixel_size[0] * 4,
                    true,
                ))
            }
        }
    }
}

fn stage_bitmap_rows(
    capture: &Snapshot,
    destination: Direct2dBitmapDescriptor,
    origin: Option<[u32; 2]>,
    region: Option<Direct2dPixelRect>,
) -> Direct2dResult<(Direct2dPixelRect, Vec<u8>, u32)> {
    let (rectangle, size, point) = copy_extent(
        capture.descriptor,
        destination.pixel_size,
        destination.properties.format,
        origin,
        region,
    )?;
    let pitch = size[0] * pixel_bytes(capture.descriptor.properties.format);
    let length = byte_extent(size, pitch, capture.descriptor.properties.format)?;
    let mut bytes = allocate_bytes(length)?;
    bytes.resize(length, 0);
    capture.copy_pixels(rectangle, &mut bytes, pitch)?;
    let destination =
        Direct2dPixelRect::new(point[0], point[1], point[0] + size[0], point[1] + size[1]);
    Ok((destination, bytes, pitch))
}

impl Recorder {
    fn admit_capture(&self, for_copy: bool) -> Direct2dResult<()> {
        if for_copy {
            if let Some(error) = self.failure {
                return Err(error);
            }
            if !self.scopes.is_empty() {
                return Err(D::TargetHasLayerOrClip);
            }
        }
        if self.pixel_format.format == 0 {
            return Err(D::NotImplemented);
        }
        if self.phase == Phase::New
            || self.phase == Phase::Drawing && !for_copy
            || self.failure.is_some()
            || !self.history_dpi_valid
        {
            return Err(D::WrongState);
        }
        Ok(())
    }

    fn can_copy(&self) -> Direct2dResult<()> {
        if !self.compatible {
            return Err(D::NotImplemented);
        }
        if let Some(error) = self.failure {
            return Err(error);
        }
        if self.glyph_capture.is_some()
            || self.scopes.iter().any(|scope| {
                !matches!(
                    scope,
                    Scope::Clip {
                        antialiased: false,
                        ..
                    }
                )
            })
        {
            return Err(D::WrongState);
        }
        Ok(())
    }

    fn record_copy(
        &mut self,
        full: bool,
        record: impl FnOnce(&mut NativeSceneBuilder) -> crate::native_scene::builder::BuildResult<()>,
    ) -> Direct2dResult<()> {
        if !self.history_dpi_valid && !full {
            return Err(D::NotImplemented);
        }
        let generation = self.builder.generation().checked_add(1).ok_or(D::Failure)?;
        let count = if full {
            1
        } else {
            self.draw_count.checked_add(1).ok_or(D::Failure)?
        };
        if full {
            let mut replacement =
                NativeSceneBuilder::new(self.builder.scene_id(), self.builder.generation())
                    .map_err(builder_error)?;
            record(&mut replacement).map_err(builder_error)?;
            for scope in &self.scopes {
                let Scope::Clip {
                    antialiased: false,
                    bounds,
                    ..
                } = scope
                else {
                    return Err(D::WrongState);
                };
                let mut state = NativeSceneBuilder::identity_state();
                state.flags = SCENE_STATE_CLIP_RECT | SCENE_STATE_CLIP_PIXEL_CENTERS;
                state.clip_rect = *bounds;
                let index = replacement.add_state(state).map_err(builder_error)?;
                replacement
                    .save(index, Default::default())
                    .map_err(builder_error)?;
            }
            replacement
                .advance_generation(generation)
                .map_err(builder_error)?;
            self.builder = replacement;
            self.bitmap_resources.clear();
            self.clear = Some(transparent_clear(self.pixel_format));
            self.history_dpi_valid = true;
        } else {
            record(&mut self.builder).map_err(builder_error)?;
            self.builder
                .advance_generation(generation)
                .map_err(builder_error)?;
        }
        self.draw_count = count;
        self.exported = None;
        if self.phase == Phase::New {
            self.phase = Phase::Ended;
            self.clear = Some(transparent_clear(self.pixel_format));
        }
        Ok(())
    }

    fn draw_bitmap(
        &mut self,
        capture: Snapshot,
        destination: Option<Direct2dRect>,
        opacity: f32,
        interpolation: Direct2dBitmapInterpolation,
        source: Option<Direct2dRect>,
    ) -> Direct2dResult<()> {
        let descriptor = capture.descriptor;
        let bitmap_dips = Direct2dRect::from_size(std::array::from_fn(|axis| {
            descriptor.pixel_size[axis] as f32 * 96.0 / descriptor.properties.dpi[axis]
        }));
        let resource = self.bitmap_resource(&capture)?;
        let source = source.unwrap_or(bitmap_dips);
        let destination = destination.unwrap_or_else(|| {
            Direct2dRect::from_size([source.right - source.left, source.bottom - source.top])
        });
        if !destination.finite()
            || !source.valid()
            || source.left < 0.0
            || source.top < 0.0
            || source.right > bitmap_dips.right
            || source.bottom > bitmap_dips.bottom
        {
            return Err(D::InvalidArgument);
        }
        if !destination.valid() {
            return Ok(());
        }
        let count = self.next_draw_count()?;
        let [x, y] = descriptor.properties.dpi.map(|value| value / 96.0);
        let format = descriptor.properties.format;
        let transform = self.state.description.transform;
        let bitmap = capture.picture();
        let mut image = copy_draw(
            descriptor.pixel_size,
            capture.row_bytes,
            wire::ImageRect {
                x: source.left * x,
                y: source.top * y,
                width: (source.right - source.left) * x,
                height: (source.bottom - source.top) * y,
            },
            destination.bounds()?,
            format,
            bitmap,
        );
        image.sampling = interpolation.sampling();
        image.transform = wire_transform(transform);
        image.opacity = opacity;
        let matrix = alpha_matrix(format, bitmap);
        self.builder
            .draw_image(
                resource,
                image,
                destination.transformed(transform)?,
                NO_INDEX,
                NativeSceneImageOptions {
                    color_matrix: matrix.as_ref(),
                    ..Default::default()
                },
            )
            .map_err(builder_error)?;
        self.draw_count = count;
        Ok(())
    }

    fn bitmap_resource(&mut self, capture: &Snapshot) -> Direct2dResult<u32> {
        if let Some(entry) = self.bitmap_resources.iter().find(|entry| {
            entry.generation == capture.generation
                && entry.scene_id == capture.scene_id
                && entry.owner.same(&capture.owner)
        }) {
            return Ok(entry.resource);
        }
        self.bitmap_resources
            .try_reserve(1)
            .map_err(|_| D::OutOfMemory)?;
        let resource = capture.append(&mut self.builder)?;
        self.bitmap_resources.push(ResourceEntry {
            owner: capture.owner.clone(),
            scene_id: capture.scene_id,
            generation: capture.generation,
            resource,
        });
        Ok(resource)
    }

    fn fill_bitmap_mask(
        &mut self,
        capture: Snapshot,
        brush: &Direct2dBrush,
        factory: &Direct2dFactory,
        destination: Direct2dRect,
        source: Direct2dRect,
    ) -> Direct2dResult<()> {
        let transform = self.state.description.transform;
        let bounds = destination.transformed(transform)?;
        if layers::empty(bounds) {
            return Ok(());
        }
        let count = self.next_draw_count()?;
        let local = destination.bounds()?;
        let mask = self.add_bitmap_mask(&capture, destination, source, bounds, count)?;
        let paint = brush
            .realize(factory, transform, false)?
            .append(&mut self.builder)?;
        let mut state = NativeSceneBuilder::identity_state();
        state.flags = SCENE_STATE_MASK;
        state.mask_resource_index = mask;
        let state = self.builder.add_state(state).map_err(builder_error)?;
        let primitive = wire::AnalyticPrimitive {
            kind: PRIMITIVE_RECTANGLE,
            flags: PRIMITIVE_FLAG_EDGE_ALIASED,
            x: local.x,
            y: local.y,
            width: local.width,
            height: local.height,
            color: drawing::WHITE,
            transform: wire_transform(transform),
            ..Default::default()
        };
        self.builder
            .draw_analytic(&[primitive], &[paint], bounds, state)
            .map_err(builder_error)?;
        self.draw_count = count;
        Ok(())
    }
    fn add_bitmap_mask(
        &mut self,
        capture: &Snapshot,
        destination: Direct2dRect,
        source: Direct2dRect,
        bounds: wire::ImageRect,
        count: u32,
    ) -> Direct2dResult<u32> {
        let transform = self.state.description.transform;
        let scene_id = self.builder.scene_id() ^ 0xD2D1_0000_0000_0000 ^ u64::from(count);
        let mut nested =
            NativeSceneBuilder::new(scene_id, self.builder.generation()).map_err(builder_error)?;
        let image_index = capture.append(&mut nested)?;
        let descriptor = capture.descriptor;
        let format = descriptor.properties.format;
        let [x, y] = descriptor.properties.dpi.map(|value| value / 96.0);
        let source = source.bounds()?;
        let source = wire::ImageRect {
            x: source.x * x,
            y: source.y * y,
            width: source.width * x,
            height: source.height * y,
        };
        let local = destination.bounds()?;
        let mut image = copy_draw(
            descriptor.pixel_size,
            capture.row_bytes,
            source,
            local,
            format,
            capture.picture(),
        );
        image.flags |= SCENE_IMAGE_EXTENDED_SOURCE_RECT;
        image.sampling = IMAGE_SAMPLING_LINEAR;
        image.transform = wire_transform(transform);
        let matrix = alpha_matrix(format, capture.picture());
        nested
            .draw_image(
                image_index,
                image,
                bounds,
                NO_INDEX,
                NativeSceneImageOptions {
                    color_matrix: matrix.as_ref(),
                    ..Default::default()
                },
            )
            .map_err(builder_error)?;
        let (bytes, _) = nested.build().map_err(builder_error)?;
        let mask = wire::LayerPictureMask {
            bounds,
            transform: NativeSceneBuilder::identity_transform(),
            opacity: 1.0,
            ..Default::default()
        };
        self.builder
            .add_picture_mask(mask, &bytes)
            .map_err(builder_error)
    }
}

struct CopyCapture {
    builder: NativeSceneBuilder,
    resource: u32,
    descriptor: Direct2dBitmapDescriptor,
    image_size: [u32; 2],
    source_origin: [u32; 2],
    row_bytes: u32,
    picture: bool,
    stored_alpha_ignore: bool,
}

impl CopyCapture {
    fn new(
        builder: NativeSceneBuilder,
        resource: u32,
        descriptor: Direct2dBitmapDescriptor,
        row_bytes: u32,
        picture: bool,
    ) -> Self {
        Self {
            builder,
            resource,
            descriptor,
            image_size: descriptor.pixel_size,
            source_origin: [0; 2],
            row_bytes,
            picture,
            stored_alpha_ignore: false,
        }
    }

    fn image(
        &self,
        rectangle: Direct2dPixelRect,
        extent: [u32; 2],
        destination: wire::ImageRect,
        format: Direct2dPixelFormat,
    ) -> (wire::ImageDraw, Option<wire::ImageColorMatrix>) {
        let mut source = rectangle.wire_rect(extent);
        source.x += self.source_origin[0] as f32;
        source.y += self.source_origin[1] as f32;
        let mut image = copy_draw(
            self.image_size,
            self.row_bytes,
            source,
            destination,
            format,
            self.picture,
        );
        if self.stored_alpha_ignore {
            image.flags |= SCENE_IMAGE_SOURCE_ALPHA_IGNORE;
        }
        (image, alpha_matrix(format, self.picture))
    }
}

struct FullCopy {
    resource: u32,
    image: wire::ImageDraw,
    picture: bool,
}

impl FullCopy {
    fn finish(
        self,
        builder: NativeSceneBuilder,
        descriptor: Direct2dBitmapDescriptor,
    ) -> CopyCapture {
        let image = self.image;
        CopyCapture {
            builder,
            resource: self.resource,
            descriptor,
            picture: self.picture,
            image_size: [image.image_width, image.image_height],
            row_bytes: image.row_bytes,
            source_origin: [image.source_rect.x as u32, image.source_rect.y as u32],
            stored_alpha_ignore: image.flags & SCENE_IMAGE_SOURCE_ALPHA_IGNORE != 0,
        }
    }
}

fn full_image_source(
    builder: &NativeSceneBuilder,
    selected: Direct2dBitmapDescriptor,
    actual: Direct2dBitmapDescriptor,
    staging: &mut NativeSceneBuilder,
) -> Direct2dResult<Option<FullCopy>> {
    let [width, height] = actual.pixel_size;
    let bounds = pixel_destination([0, 0], actual.pixel_size, actual.properties.dpi);
    let Some((copy, _)) = builder.full_image_copy_with_presentation(bounds, width, height) else {
        return Ok(None);
    };
    let picture = copy.resource_flags & SCENE_IMAGE_PICTURE != 0;
    let format = actual.properties.format;
    let raw_flags = if picture {
        SCENE_IMAGE_PICTURE
    } else {
        storage_flags(format)
    };
    let matrix = alpha_matrix(format, picture);
    if selected.properties.format != format
        || copy.resource_flags != SCENE_RECORD_REQUIRED | raw_flags
        || copy.image.flags != image_flags(format)
        || matrix.is_some_and(|matrix| matrix != copy.color_matrix)
    {
        return Ok(None);
    }
    let resource = staging
        .copy_image_resource_from(builder, copy.resource_index)
        .map_err(builder_error)?;
    Ok(Some(FullCopy {
        resource,
        image: copy.image,
        picture,
    }))
}

impl MemoryStorage {
    fn write(
        &self,
        destination: Option<Direct2dPixelRect>,
        bytes: &[u8],
        row_bytes: u32,
    ) -> Direct2dResult<()> {
        let descriptor = self.descriptor;
        let format = descriptor.properties.format;
        let rectangle =
            destination.unwrap_or_else(|| Direct2dPixelRect::whole(descriptor.pixel_size));
        let extent = rectangle.extent(descriptor.pixel_size)?;
        let length = byte_extent(extent, row_bytes, format)?;
        let bytes = bytes.get(..length).ok_or(D::InvalidArgument)?;
        let full = rectangle == Direct2dPixelRect::whole(descriptor.pixel_size);
        let mut state = locked(&self.state)?;
        let generation = state.generation.checked_add(1).ok_or(D::Failure)?;
        if let MemoryContent::Retained(builder) = &mut state.content {
            if !full {
                let dest = pixel_destination(
                    [rectangle.left, rectangle.top],
                    extent,
                    descriptor.properties.dpi,
                );
                let image = copy_draw(
                    extent,
                    row_bytes,
                    Direct2dPixelRect::whole(extent).wire_rect(extent),
                    dest,
                    format,
                    false,
                );
                builder
                    .copy_image_from_memory(
                        image,
                        storage_flags(format),
                        bytes,
                        alpha_matrix(format, false).as_ref(),
                    )
                    .map_err(builder_error)?;
                builder
                    .advance_generation(generation)
                    .map_err(builder_error)?;
                state.generation = generation;
                state.exported = None;
                return Ok(());
            }
        }
        let destination_stride = state.row_bytes;
        let length = byte_extent(descriptor.pixel_size, destination_stride, format)?;
        let mut new_bytes = allocate_bytes(length)?;
        if let MemoryContent::Raw(old) = &state.content {
            new_bytes.extend_from_slice(old);
        } else {
            new_bytes.resize(length, 0);
        }
        copy_rows(
            bytes,
            row_bytes,
            [0, 0],
            &mut new_bytes,
            destination_stride,
            [rectangle.left, rectangle.top],
            extent,
            format,
        );
        state.content = MemoryContent::Raw(new_bytes.into());
        state.generation = generation;
        state.exported = None;
        Ok(())
    }

    fn write_capture(
        &self,
        capture: CopyCapture,
        destination: Option<[u32; 2]>,
        region: Option<Direct2dPixelRect>,
    ) -> Direct2dResult<()> {
        let descriptor = self.descriptor;
        let format = descriptor.properties.format;
        let (rectangle, extent, point) = copy_extent(
            capture.descriptor,
            descriptor.pixel_size,
            format,
            destination,
            region,
        )?;
        let dest = pixel_destination(point, extent, descriptor.properties.dpi);
        let (image, matrix) = capture.image(rectangle, extent, dest, format);
        let full = point == [0, 0] && extent == descriptor.pixel_size;
        let mut state = locked(&self.state)?;
        let generation = state.generation.checked_add(1).ok_or(D::Failure)?;
        if !full {
            if let MemoryContent::Retained(builder) = &mut state.content {
                builder
                    .copy_image_from_builder(
                        capture.builder,
                        capture.resource,
                        image,
                        matrix.as_ref(),
                    )
                    .map_err(builder_error)?;
                builder
                    .advance_generation(generation)
                    .map_err(builder_error)?;
                state.generation = generation;
                state.exported = None;
                return Ok(());
            }
        }
        let scene_id = match &state.content {
            MemoryContent::Retained(builder) => builder.scene_id(),
            MemoryContent::Raw(_) => next_compatible_scene_id()?,
        };
        let mut replacement =
            NativeSceneBuilder::new(scene_id, generation).map_err(builder_error)?;
        if !full {
            let MemoryContent::Raw(pixels) = &state.content else {
                return Err(D::Failure);
            };
            let size = descriptor.pixel_size;
            let source = Direct2dPixelRect::whole(size).wire_rect(size);
            let dest = pixel_destination([0, 0], size, descriptor.properties.dpi);
            let image = copy_draw(size, state.row_bytes, source, dest, format, false);
            replacement
                .copy_image_from_memory(
                    image,
                    storage_flags(format),
                    pixels,
                    alpha_matrix(format, false).as_ref(),
                )
                .map_err(builder_error)?;
        }
        replacement
            .copy_image_from_builder(capture.builder, capture.resource, image, matrix.as_ref())
            .map_err(builder_error)?;
        state.content = MemoryContent::Retained(replacement);
        state.generation = generation;
        state.exported = None;
        Ok(())
    }
}

fn copy_extent(
    source: Direct2dBitmapDescriptor,
    destination_size: [u32; 2],
    destination_format: Direct2dPixelFormat,
    destination: Option<[u32; 2]>,
    region: Option<Direct2dPixelRect>,
) -> Direct2dResult<(Direct2dPixelRect, [u32; 2], [u32; 2])> {
    let rectangle = region.unwrap_or_else(|| Direct2dPixelRect::whole(source.pixel_size));
    let size = rectangle.extent(source.pixel_size)?;
    let point = destination.unwrap_or_default();
    if source.properties.format != destination_format
        || (0..2).any(|axis| {
            point[axis] > destination_size[axis]
                || size[axis] > destination_size[axis] - point[axis]
        })
    {
        return Err(D::InvalidArgument);
    }
    Ok((rectangle, size, point))
}

fn capture_bitmap_builder(
    builder: &NativeSceneBuilder,
    descriptor: Direct2dBitmapDescriptor,
) -> Direct2dResult<Direct2dScene> {
    let format = descriptor.properties.format;
    capture_scene(
        builder,
        descriptor.pixel_size,
        descriptor.properties.dpi,
        format,
        Some(transparent_clear(format)),
    )
}

fn append_picture(builder: &mut NativeSceneBuilder, scene: &Direct2dScene) -> Direct2dResult<u32> {
    let frame = scene.frame;
    let has_presentation = frame.flags & SCENE_FRAME_PRESENTATION != 0
        && frame.presentation.dpi_scale_x != frame.presentation.dpi_scale_y;
    let picture = wire::PictureImage {
        struct_size: wire::PictureImage::WIRE_SIZE as u32,
        flags: if has_presentation {
            SCENE_PICTURE_IMAGE_PRESENTATION
        } else {
            0
        },
        width: frame.width,
        height: frame.height,
        dpi_scale: frame.dpi_scale,
        clear_color: scene.clear_color().unwrap_or_default(),
        ..Default::default()
    };
    builder
        .add_picture_image(
            picture,
            has_presentation.then_some(frame.presentation),
            scene.scene.envelope().bytes(),
        )
        .map_err(builder_error)
}

fn transparent_clear(format: Direct2dPixelFormat) -> wire::Color {
    wire::Color {
        a: if format.alpha == Direct2dAlphaMode::Ignore {
            1.0
        } else {
            0.0
        },
        ..Default::default()
    }
}

fn pixel_destination(point: [u32; 2], size: [u32; 2], dpi: [f32; 2]) -> wire::ImageRect {
    let [x, y] = dpi.map(|dpi| 96.0 / dpi);
    wire::ImageRect {
        x: point[0] as f32 * x,
        y: point[1] as f32 * y,
        width: size[0] as f32 * x,
        height: size[1] as f32 * y,
    }
}

fn copy_draw(
    [width, height]: [u32; 2],
    row_bytes: u32,
    source_rect: wire::ImageRect,
    destination_rect: wire::ImageRect,
    format: Direct2dPixelFormat,
    _picture: bool,
) -> wire::ImageDraw {
    wire::ImageDraw {
        struct_size: wire::ImageDraw::WIRE_SIZE as u32,
        flags: image_flags(format),
        image_width: width,
        image_height: height,
        row_bytes,
        sampling: IMAGE_SAMPLING_NEAREST,
        source_rect,
        destination_rect,
        transform: NativeSceneBuilder::identity_transform(),
        opacity: 1.0,
        max_anisotropy: 1,
    }
}

fn image_flags(format: Direct2dPixelFormat) -> u32 {
    SCENE_IMAGE_SOURCE_PREMULTIPLIED
        | if format.alpha == Direct2dAlphaMode::Ignore {
            SCENE_IMAGE_SOURCE_ALPHA_IGNORE
        } else {
            0
        }
        | if format.format == Direct2dPixelFormat::A8_UNORM {
            SCENE_IMAGE_COLOR_MATRIX
        } else {
            0
        }
}

fn alpha_matrix(format: Direct2dPixelFormat, picture: bool) -> Option<wire::ImageColorMatrix> {
    if format.format != Direct2dPixelFormat::A8_UNORM {
        return None;
    }
    let mut matrix = wire::ImageColorMatrix {
        struct_size: wire::ImageColorMatrix::WIRE_SIZE as u32,
        ..Default::default()
    };
    matrix.alpha[if picture { 3 } else { 0 }] = 1.0;
    Some(matrix)
}

fn storage_flags(format: Direct2dPixelFormat) -> u32 {
    match format.format {
        Direct2dPixelFormat::BGRA8_UNORM => SCENE_IMAGE_BGRA8,
        Direct2dPixelFormat::A8_UNORM => SCENE_IMAGE_R8,
        _ => 0,
    }
}

fn supported_bitmap_format(format: Direct2dPixelFormat) -> bool {
    format.supported_target()
        || format.format == Direct2dPixelFormat::A8_UNORM
            && format.alpha == Direct2dAlphaMode::Straight
}

fn pixel_bytes(format: Direct2dPixelFormat) -> u32 {
    if format.format == Direct2dPixelFormat::A8_UNORM {
        1
    } else {
        4
    }
}

fn opacity_rectangles(
    size: [f32; 2],
    destination: Option<Direct2dRect>,
    source: Option<Direct2dRect>,
) -> Direct2dResult<(Direct2dRect, Direct2dRect)> {
    let bitmap = Direct2dRect::from_size(size);
    let source = source.unwrap_or(bitmap);
    let destination = destination.unwrap_or_else(|| {
        Direct2dRect::from_size([source.right - source.left, source.bottom - source.top])
    });
    if !source.valid()
        || !destination.valid()
        || source.left < 0.0
        || source.top < 0.0
        || source.right > bitmap.right
        || source.bottom > bitmap.bottom
    {
        return Err(D::InvalidArgument);
    }
    Ok((destination, source))
}

fn byte_extent(
    [width, height]: [u32; 2],
    row_bytes: u32,
    format: Direct2dPixelFormat,
) -> Direct2dResult<usize> {
    let minimum = u64::from(width) * u64::from(pixel_bytes(format));
    if height == 0 || u64::from(row_bytes) < minimum {
        return Err(D::InvalidArgument);
    }
    let length = u64::from(row_bytes) * u64::from(height - 1) + minimum;
    if length > u64::from(super::super::MAX_STREAM_BYTES) {
        return Err(D::InvalidArgument);
    }
    usize::try_from(length).map_err(|_| D::InvalidArgument)
}

fn allocate_bytes(length: usize) -> Direct2dResult<Vec<u8>> {
    let mut storage = Vec::new();
    storage
        .try_reserve_exact(length)
        .map_err(|_| D::OutOfMemory)?;
    Ok(storage)
}

#[allow(clippy::too_many_arguments)]
fn copy_rows(
    source: &[u8],
    source_pitch: u32,
    source_origin: [u32; 2],
    destination: &mut [u8],
    destination_pitch: u32,
    destination_origin: [u32; 2],
    [width, height]: [u32; 2],
    format: Direct2dPixelFormat,
) {
    let step = pixel_bytes(format) as usize;
    let count = width as usize * step;
    for row in 0..height {
        let start = (source_origin[1] + row) as usize * source_pitch as usize
            + source_origin[0] as usize * step;
        let end = (destination_origin[1] + row) as usize * destination_pitch as usize
            + destination_origin[0] as usize * step;
        destination[end..end + count].copy_from_slice(&source[start..start + count]);
    }
}
