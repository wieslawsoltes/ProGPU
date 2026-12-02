//! Immutable MIL bitmap leases, process-local packet admission and DrawingImage ownership.
use super::*;
use crate::native_scene::engine_resources::NativeExternalImageInfo;

const MAX_IMAGE_EXTENT: u32 = 16_384;

/// Original bitmap dimensions, physical DPI and source row layout.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct MilBitmapMetadata {
    /// Width and height in source pixels.
    pub size: [u32; 2],
    /// Original dots per inch on each axis.
    pub dpi: [f64; 2],
    /// Byte distance between adjacent source rows.
    pub row_bytes: u32,
}

impl MilBitmapMetadata {
    fn admit_dpi(size: [u32; 2], dpi: [f64; 2]) -> Result<()> {
        if dpi.into_iter().zip(size).all(|(dpi, pixels)| {
            dpi.is_finite() && dpi > 0.0 && (f64::from(pixels) * 96.0 / dpi).is_finite()
        }) {
            Ok(())
        } else {
            Err(MilStatus::InvalidArgument)
        }
    }

    /// Compute the logical width and height from the original per-axis DPI.
    pub fn natural_size(self) -> [f64; 2] {
        [
            f64::from(self.size[0]) * 96.0 / self.dpi[0],
            f64::from(self.size[1]) * 96.0 / self.dpi[1],
        ]
    }

    fn external(size: [u32; 2], dpi: [f64; 2]) -> Result<Self> {
        admit_extent(size)?;
        Ok(Self {
            size,
            dpi,
            row_bytes: size[0] * 4,
        })
    }
}

/// A predeclared external frame in a frozen scene and the source identity its
/// actual view must satisfy. The owned device view is bound at submission.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct MilExternalImageRequirement {
    /// Typed MIL image producer handle used by the binding callback.
    pub handle: u32,
    /// Resource generation that declared the external image.
    pub source_generation: u64,
    /// Optional original content version for versioned D3DImage frames.
    pub content_version: Option<u64>,
    /// Frozen scene slot, pixel size and sampling role for the actual texture view.
    pub image: NativeExternalImageInfo,
}

#[derive(Clone)]
pub(super) enum ImageSource {
    Bitmap {
        metadata: MilBitmapMetadata,
        pixels: Option<Arc<[u8]>>,
    },
    D3d(Option<(MilBitmapMetadata, u64)>),
    Media(MilBitmapMetadata),
}

impl ImageSource {
    pub(super) fn metadata(&self) -> Option<MilBitmapMetadata> {
        match self {
            Self::Bitmap { metadata, .. } | Self::Media(metadata) => Some(*metadata),
            Self::D3d(frame) => frame.map(|(metadata, _)| metadata),
        }
    }

    pub(super) fn external(&self) -> Option<(MilBitmapMetadata, Option<u64>)> {
        match self {
            Self::Bitmap {
                metadata,
                pixels: None,
            }
            | Self::Media(metadata) => Some((*metadata, None)),
            Self::D3d(Some((metadata, version))) => Some((*metadata, Some(*version))),
            _ => None,
        }
    }
}

#[derive(Clone, Copy)]
pub(super) struct DrawingImage {
    pub drawing: u32,
    pub empty_source: u32,
    pub bounds: Option<[f64; 4]>,
}

impl ResourceGraph {
    pub(super) fn drawing_image(&self, handle: u32) -> Result<DrawingImage> {
        match self.require(handle, TYPE_DRAWING_IMAGE)?.body {
            Body::DrawingImage(source) => Ok(source),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    pub(super) fn apply_image_packet(&mut self, view: MilCommandView<'_>) -> Result<bool> {
        use MilCommand::*;
        let kind = match view.kind {
            BitmapSource | BitmapInvalidate => TYPE_BITMAP_SOURCE,
            DoubleBufferedBitmap | DoubleBufferedBitmapCopyForward => TYPE_DOUBLE_BUFFERED_BITMAP,
            D3dImage | D3dImagePresent => TYPE_D3D_IMAGE,
            MediaPlayer => TYPE_MEDIA_PLAYER,
            DrawingImage => TYPE_DRAWING_IMAGE,
            _ => return Ok(false),
        };
        let view = view.exact()?;
        let handle = view.word(4)?;
        let source = self.require(handle, kind)?;
        match view.kind {
            BitmapSource | DoubleBufferedBitmap | DoubleBufferedBitmapCopyForward | MediaPlayer => {
                if view.long(8)? != 0 {
                    return Err(MilStatus::InvalidArgument);
                }
                if matches!(view.kind, DoubleBufferedBitmap | MediaPlayer) && view.word(16)? > 1 {
                    return Err(MilStatus::MalformedBatch);
                }
            }
            BitmapInvalidate => match view.word(8)? {
                0 => {}
                1 => {
                    let [left, top, right, bottom] =
                        [12, 16, 20, 24].map(|offset| view.word(offset).map(|value| value as i32));
                    let [left, top, right, bottom] = [left?, top?, right?, bottom?];
                    if left < 0 || top < 0 || right <= left || bottom <= top {
                        return Err(MilStatus::MalformedBatch);
                    }
                    if let Body::Image(ImageSource::Bitmap { metadata, .. }) = &source.body {
                        if right as u32 > metadata.size[0] || bottom as u32 > metadata.size[1] {
                            return Err(MilStatus::MalformedBatch);
                        }
                    }
                }
                _ => return Err(MilStatus::MalformedBatch),
            },
            D3dImage => {
                if view.long(8)? != 0 || view.long(16)? != 0 {
                    return Err(MilStatus::InvalidArgument);
                }
                if !matches!(source.body, Body::Image(ImageSource::D3d(_))) {
                    self.update(handle, Body::Image(ImageSource::D3d(None)))?;
                    return Ok(true);
                }
            }
            D3dImagePresent => {
                if !matches!(source.body, Body::Image(ImageSource::D3d(_))) {
                    return Err(MilStatus::InvalidHandle);
                }
                if view.long(8)? != 0 {
                    return Err(MilStatus::InvalidArgument);
                }
            }
            DrawingImage => {
                let drawing = view.word(8)?;
                self.require_optional(drawing, is_drawing)?;
                let bounds = match source.body {
                    Body::DrawingImage(previous) => previous.bounds,
                    _ => None,
                };
                self.update(
                    handle,
                    Body::DrawingImage(self::DrawingImage {
                        drawing,
                        empty_source: 0,
                        bounds,
                    }),
                )?;
                return Ok(true);
            }
            _ => unreachable!("admitted image packet"),
        }
        self.invalidate_resource(handle)?;
        Ok(true)
    }
}

impl MilChannel {
    /// Read dimensions and DPI from an initialized bitmap resource.
    pub fn bitmap_metadata(&self, handle: u32) -> Result<MilBitmapMetadata> {
        match &self
            .graph
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?
            .body
        {
            Body::Image(ImageSource::Bitmap { metadata, .. }) => Ok(*metadata),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    /// Copy an RGBA8 BitmapSource and preserve its original row stride and DPI.
    pub fn set_bitmap_source_rgba8(
        &mut self,
        handle: u32,
        metadata: MilBitmapMetadata,
        pixels: &[u8],
    ) -> Result<()> {
        self.set_copied_bitmap(handle, TYPE_BITMAP_SOURCE, metadata, pixels)
    }

    /// Copy an RGBA8 double-buffered bitmap generation with the supplied row layout.
    pub fn set_double_buffered_bitmap_rgba8(
        &mut self,
        handle: u32,
        metadata: MilBitmapMetadata,
        pixels: &[u8],
    ) -> Result<()> {
        self.set_copied_bitmap(handle, TYPE_DOUBLE_BUFFERED_BITMAP, metadata, pixels)
    }

    fn set_copied_bitmap(
        &mut self,
        handle: u32,
        kind: u32,
        metadata: MilBitmapMetadata,
        pixels: &[u8],
    ) -> Result<()> {
        MilBitmapMetadata::admit_dpi(metadata.size, metadata.dpi)?;
        self.graph.require(handle, kind)?;
        admit_extent(metadata.size)?;
        let [width, height] = metadata.size;
        let row = u64::from(width) * 4;
        let required = u64::from(metadata.row_bytes) * u64::from(height - 1) + row;
        if u64::from(metadata.row_bytes) < row || required != pixels.len() as u64 {
            return Err(MilStatus::InvalidArgument);
        }
        self.publish_image(
            handle,
            Body::Image(ImageSource::Bitmap {
                metadata,
                pixels: Some(owned(pixels)?),
            }),
        )
    }

    /// Declare a BitmapSource whose actual view will be bound at submission.
    pub fn set_bitmap_source_external_image(
        &mut self,
        handle: u32,
        size: [u32; 2],
        dpi: [f64; 2],
    ) -> Result<()> {
        self.set_external_bitmap(handle, TYPE_BITMAP_SOURCE, size, dpi)
    }

    /// Declare an externally bound double-buffered bitmap with its original DPI.
    pub fn set_double_buffered_bitmap_external_image(
        &mut self,
        handle: u32,
        size: [u32; 2],
        dpi: [f64; 2],
    ) -> Result<()> {
        self.set_external_bitmap(handle, TYPE_DOUBLE_BUFFERED_BITMAP, size, dpi)
    }

    fn set_external_bitmap(
        &mut self,
        handle: u32,
        kind: u32,
        size: [u32; 2],
        dpi: [f64; 2],
    ) -> Result<()> {
        MilBitmapMetadata::admit_dpi(size, dpi)?;
        self.graph.require(handle, kind)?;
        let metadata = MilBitmapMetadata::external(size, dpi)?;
        self.publish_image(
            handle,
            Body::Image(ImageSource::Bitmap {
                metadata,
                pixels: None,
            }),
        )
    }

    /// Publish the dimensions for an external 96-DPI MediaPlayer frame.
    pub fn set_media_player_external_image(&mut self, handle: u32, size: [u32; 2]) -> Result<()> {
        self.graph.require(handle, TYPE_MEDIA_PLAYER)?;
        let metadata = MilBitmapMetadata::external(size, [96.0; 2])?;
        self.publish_image(handle, Body::Image(ImageSource::Media(metadata)))
    }

    /// Publish a nonzero external D3DImage content version and its pixel dimensions.
    pub fn set_d3d_image_external_image(
        &mut self,
        handle: u32,
        size: [u32; 2],
        content_version: u64,
    ) -> Result<()> {
        if !matches!(
            self.graph.require(handle, TYPE_D3D_IMAGE)?.body,
            Body::Image(ImageSource::D3d(_))
        ) {
            return Err(MilStatus::InvalidHandle);
        }
        if content_version == 0 {
            return Err(MilStatus::InvalidArgument);
        }
        let metadata = MilBitmapMetadata::external(size, [96.0; 2])?;
        self.publish_image(
            handle,
            Body::Image(ImageSource::D3d(Some((metadata, content_version)))),
        )
    }

    /// Publish explicit positive logical DrawingImage bounds for its current source.
    pub fn set_drawing_image_bounds(&mut self, handle: u32, bounds: [f64; 4]) -> Result<()> {
        let mut source = self.graph.drawing_image(handle)?;
        admit_positive_bounds(bounds)?;
        if source.empty_source != 0 {
            return Err(MilStatus::InvalidArgument);
        }
        source.bounds = Some(bounds);
        self.publish_image(handle, Body::DrawingImage(source))
    }

    /// Retain the typed drawing behind a proven-empty DrawingImage and clear old bounds.
    pub fn set_drawing_image_empty_source(&mut self, handle: u32, drawing: u32) -> Result<()> {
        let mut source = self.graph.drawing_image(handle)?;
        self.graph.typed_record(drawing, is_drawing)?;
        if source.drawing != 0 {
            return Err(MilStatus::InvalidArgument);
        }
        source.empty_source = drawing;
        source.bounds = None;
        self.publish_image(handle, Body::DrawingImage(source))
    }

    /// Publish the explicit positive logical bounds of a DrawingGroup capture source.
    pub fn set_drawing_group_bounds(&mut self, handle: u32, bounds: [f64; 4]) -> Result<()> {
        self.graph.record(handle, TYPE_DRAWING_GROUP)?;
        admit_positive_bounds(bounds)?;
        self.graph
            .drawing_group_bounds
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.graph.drawing_group_bounds.insert(handle, bounds);
        self.graph.invalidate_resource(handle)?;
        self.build_cache = None;
        Ok(())
    }

    fn publish_image(&mut self, handle: u32, body: Body) -> Result<()> {
        let external = matches!(&body, Body::Image(source) if source.external().is_some());
        if external && !self.graph.external_image_handles.contains(&handle) {
            self.graph
                .external_image_handles
                .try_reserve(1)
                .map_err(|_| MilStatus::CapacityExceeded)?;
        }
        self.graph.update(handle, body)?;
        if external {
            self.graph.external_image_handles.insert(handle);
        } else {
            self.graph.external_image_handles.remove(&handle);
        }
        self.build_cache = None;
        Ok(())
    }
}

pub(super) fn is_drawing(kind: u32) -> bool {
    (TYPE_GEOMETRY_DRAWING..=TYPE_DRAWING_GROUP).contains(&kind)
}

fn admit_positive_bounds(bounds: [f64; 4]) -> Result<()> {
    if finite_f32(&bounds) && bounds[2] > 0.0 && bounds[3] > 0.0 {
        Ok(())
    } else {
        Err(MilStatus::InvalidArgument)
    }
}

fn admit_extent(size: [u32; 2]) -> Result<()> {
    if size
        .into_iter()
        .all(|value| (1..=MAX_IMAGE_EXTENT).contains(&value))
    {
        Ok(())
    } else {
        Err(MilStatus::InvalidArgument)
    }
}
