use super::*;

/// A shared, mutable source lock over its actual byte allocation. Bitmap
/// aliases retain this allocation and observe the same ordered writes.
#[derive(Clone, Debug)]
pub struct Direct2dBitmapLock(Arc<Backing>);

#[derive(Debug)]
struct Backing {
    size: [u32; 2],
    source_format: Direct2dSourcePixelFormat,
    row_bytes: u32,
    required: usize,
    data: Mutex<StorageState>,
}

#[derive(Debug)]
struct StorageState {
    pixels: Vec<u8>,
    generation: u64,
    captured: Option<Arc<[u8]>>,
}

#[derive(Clone, Debug)]
pub(super) struct LockedStorage {
    pub descriptor: Direct2dBitmapDescriptor,
    lock: Direct2dBitmapLock,
}

impl Direct2dSourcePixelFormat {
    pub(super) const fn storage(self) -> (u32, bool) {
        use Direct2dPixelFormat as F;
        match self {
            Self::Alpha8 => (F::A8_UNORM, false),
            Self::PremultipliedBgra8 => (F::BGRA8_UNORM, false),
            Self::PremultipliedRgba8 => (F::RGBA8_UNORM, false),
            Self::StraightBgra8 => (F::BGRA8_UNORM, true),
            Self::StraightRgba8 => (F::RGBA8_UNORM, true),
        }
    }
}

impl Direct2dBitmapLock {
    /// Transfer the provider's storage into a lock without repacking its rows.
    pub fn from_bytes(
        pixel_size: [u32; 2],
        source_format: Direct2dSourcePixelFormat,
        row_bytes: u32,
        pixels: Vec<u8>,
    ) -> Direct2dResult<Self> {
        if !valid_image_size(pixel_size) {
            return Err(D::InvalidArgument);
        }
        let format = Direct2dPixelFormat {
            format: source_format.storage().0,
            alpha: Direct2dAlphaMode::Premultiplied,
        };
        let required = byte_extent(pixel_size, row_bytes, format)?;
        if required > pixels.len() || pixels.len() > u32::MAX as usize {
            return Err(D::InvalidArgument);
        }
        Ok(Self(Arc::new(Backing {
            size: pixel_size,
            source_format,
            row_bytes,
            required,
            data: Mutex::new(StorageState {
                pixels,
                generation: 1,
                captured: None,
            }),
        })))
    }

    /// Return the width and height of this lock-backed bitmap in pixels.
    pub fn pixel_size(&self) -> [u32; 2] {
        self.0.size
    }

    /// Return the byte stride of the backing rows, including provider padding.
    pub fn row_bytes(&self) -> u32 {
        self.0.row_bytes
    }

    /// Return the source byte encoding of the backing store.
    pub fn pixel_format(&self) -> Direct2dSourcePixelFormat {
        self.0.source_format
    }

    /// Return the revision of the current immutable pixel generation.
    pub fn generation(&self) -> Direct2dResult<u64> {
        Ok(locked(&self.0.data)?.generation)
    }

    /// The immutable original image extent, including every selected row's pitch.
    pub fn snapshot_pixels(&self) -> Direct2dResult<Arc<[u8]>> {
        self.capture().map(|(_, pixels)| pixels)
    }

    /// Modify the actual shared allocation using physical pixel coordinates.
    pub fn copy_from_memory(
        &self,
        rectangle: Option<Direct2dPixelRect>,
        pixels: &[u8],
        row_bytes: u32,
    ) -> Direct2dResult<()> {
        let format = Direct2dPixelFormat {
            format: self.0.source_format.storage().0,
            alpha: Direct2dAlphaMode::Premultiplied,
        };
        let rectangle = rectangle.unwrap_or_else(|| Direct2dPixelRect::whole(self.0.size));
        let extent = rectangle.extent(self.0.size)?;
        let required = byte_extent(extent, row_bytes, format)?;
        let pixels = pixels.get(..required).ok_or(D::InvalidArgument)?;
        let mut data = locked(&self.0.data)?;
        let generation = data.generation.checked_add(1).ok_or(D::Failure)?;
        copy_rows(
            pixels,
            row_bytes,
            [0, 0],
            &mut data.pixels,
            self.0.row_bytes,
            [rectangle.left, rectangle.top],
            extent,
            format,
        );
        data.generation = generation;
        data.captured = None;
        Ok(())
    }

    fn capture(&self) -> Direct2dResult<(u64, Arc<[u8]>)> {
        let mut data = locked(&self.0.data)?;
        if let Some(pixels) = &data.captured {
            return Ok((data.generation, pixels.clone()));
        }
        let mut bytes = allocate_bytes(self.0.required)?;
        bytes.extend_from_slice(&data.pixels[..self.0.required]);
        let pixels: Arc<[u8]> = bytes.into();
        data.captured = Some(pixels.clone());
        Ok((data.generation, pixels))
    }

    pub(super) fn same(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.0, &other.0)
    }
}

impl LockedStorage {
    pub(super) fn write(
        &self,
        destination: Option<Direct2dPixelRect>,
        pixels: &[u8],
        row_bytes: u32,
    ) -> Direct2dResult<()> {
        self.lock.copy_from_memory(destination, pixels, row_bytes)
    }

    pub(super) fn snapshot(
        &self,
        descriptor: Direct2dBitmapDescriptor,
    ) -> Direct2dResult<Snapshot> {
        let (generation, pixels) = self.lock.capture()?;
        Ok(Snapshot {
            owner: ResourceOwner::Locked(self.lock.clone()),
            descriptor,
            scene_id: 0,
            generation,
            row_bytes: self.lock.0.row_bytes,
            content: Content::Raw(pixels),
            preserve_raw_alpha: true,
        })
    }
}

impl Direct2dRenderTarget {
    /// Select a live lock using the original no-conversion format rules.
    pub fn create_shared_bitmap_from_lock(
        &self,
        source: &Direct2dBitmapLock,
        properties: Option<Direct2dBitmapProperties>,
    ) -> Direct2dResult<Direct2dBitmap> {
        let (source_format, requires_premultiplication) = source.0.source_format.storage();
        let mut properties = properties.unwrap_or_default();
        properties.format = properties.format.with_defaults(source_format);
        if properties.format.format != source_format
            || !supported_bitmap_format(properties.format)
            || requires_premultiplication
                && properties.format.alpha == Direct2dAlphaMode::Premultiplied
        {
            return Err(D::NotImplemented);
        }
        if properties.dpi == [0.0; 2] {
            properties.dpi = self.dpi()?;
        }
        if !valid_dpi(properties.dpi) {
            return Err(D::InvalidArgument);
        }
        let descriptor = Direct2dBitmapDescriptor {
            pixel_size: source.0.size,
            properties,
        };
        Ok(Direct2dBitmap {
            factory: self.factory.clone(),
            descriptor,
            storage: Storage::Locked(LockedStorage {
                descriptor,
                lock: source.clone(),
            }),
        })
    }
}
