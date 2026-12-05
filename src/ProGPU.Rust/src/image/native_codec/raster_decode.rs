//! Native signature selection and original header-only raster admission.
use super::{E, filled, raster_bytes};
use crate::image::{EncodedRaster, Image, ImageAlpha};

mod bmp;
mod gif;
mod jpeg;

/// Original native file-format identifiers.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum NativeImageFormat {
    /// Signature outside the native inventory.
    #[default]
    Unknown = 0,
    /// PNG.
    Png = 1,
    /// JPEG.
    Jpeg = 2,
    /// GIF87a or GIF89a.
    Gif = 3,
    /// BMP.
    Bmp = 4,
}

/// Image dimensions and complete top-down, tightly packed straight RGBA8 size.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativeRasterImageSize {
    /// Pixel width.
    pub width: u32,
    /// Pixel height.
    pub height: u32,
    /// Complete tightly packed pixel byte count.
    pub rgba_bytes: usize,
    /// Original encoded source format.
    pub format: NativeImageFormat,
}
impl NativeRasterImageSize {
    /// Physical pixel dimensions in width, height order.
    pub const fn dimensions(self) -> [u32; 2] {
        [self.width, self.height]
    }
}

pub(super) fn le16(bytes: &[u8], at: usize) -> u16 {
    u16::from_le_bytes([bytes[at], bytes[at + 1]])
}
pub(super) fn le32(bytes: &[u8], at: usize) -> u32 {
    u32::from_le_bytes([bytes[at], bytes[at + 1], bytes[at + 2], bytes[at + 3]])
}
pub(super) fn be16(bytes: &[u8], at: usize) -> u16 {
    u16::from_be_bytes([bytes[at], bytes[at + 1]])
}

/// Detect the native file signature without reading the full header.
pub fn detect_image_format(input: &[u8]) -> NativeImageFormat {
    if input.starts_with(b"\x89PNG\r\n\x1a\n") {
        NativeImageFormat::Png
    } else if input.starts_with(b"\xff\xd8\xff") {
        NativeImageFormat::Jpeg
    } else if input.starts_with(b"GIF87a") || input.starts_with(b"GIF89a") {
        NativeImageFormat::Gif
    } else if input.starts_with(b"BM") {
        NativeImageFormat::Bmp
    } else {
        NativeImageFormat::Unknown
    }
}

enum Source<'a> {
    Jpeg(&'a [u8]),
    Gif(gif::Screen<'a>),
    Bmp(bmp::Header<'a>),
}

/// A borrowed, header-admitted JPEG, GIF, or BMP generation.
///
/// This is the native header/straight-RGBA contract. Native PNG retains the
/// separate caller-scratch API at [`crate::image::PngDecoder`].
pub struct NativeRasterDecoder<'a> {
    source: Source<'a>,
    size: NativeRasterImageSize,
}
impl std::fmt::Debug for NativeRasterDecoder<'_> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("NativeRasterDecoder")
            .field("size", &self.size)
            .finish_non_exhaustive()
    }
}
impl<'a> NativeRasterDecoder<'a> {
    /// Read the original headers, without allocating a pixel buffer.
    pub fn new(input: &'a [u8]) -> Result<Self, E> {
        let format = detect_image_format(input);
        let ([width, height], source) = match format {
            NativeImageFormat::Unknown => return Err(E::InvalidSignature),
            NativeImageFormat::Png => return Err(E::UnsupportedFormat),
            NativeImageFormat::Jpeg => (jpeg::read_size(input)?, Source::Jpeg(input)),
            NativeImageFormat::Gif => {
                let screen = gif::Screen::parse(input)?;
                (screen.size, Source::Gif(screen))
            }
            NativeImageFormat::Bmp => {
                let header = bmp::Header::parse(input)?;
                (header.size, Source::Bmp(header))
            }
        };
        let rgba_bytes = raster_bytes(width, height).ok_or(E::UnsupportedFormat)?;
        Ok(Self {
            source,
            size: NativeRasterImageSize {
                width,
                height,
                rgba_bytes,
                format,
            },
        })
    }

    /// The admitted native source dimensions and exact output extent.
    pub const fn size(&self) -> NativeRasterImageSize {
        self.size
    }

    /// Decode into caller storage. Capacity is checked before decoding. A
    /// rejected stream leaves the whole output and its trailing bytes intact.
    pub fn decode_rgba_into(&self, rgba: &mut [u8]) -> Result<NativeRasterImageSize, E> {
        let target = rgba
            .get_mut(..self.size.rgba_bytes)
            .ok_or(E::InsufficientBuffer)?;
        let decoded = self.decode_rgba()?;
        target.copy_from_slice(&decoded.rgba);
        Ok(self.size)
    }

    /// Return the complete owned straight RGBA8 generation. JPEG supports
    /// baseline, extended sequential and progressive Huffman scans without
    /// applying Exif orientation. GIF returns the first frame's logical canvas.
    /// BMP retains original core/Windows, bitfield and RLE policies.
    pub fn decode_rgba(&self) -> Result<EncodedRaster, E> {
        let mut rgba = filled(self.size.rgba_bytes, 0)?;
        match &self.source {
            Source::Jpeg(input) => jpeg::decode(input, &mut rgba)?,
            Source::Gif(screen) => screen.decode(&mut rgba)?,
            Source::Bmp(header) => header.decode(&mut rgba)?,
        }
        Ok(EncodedRaster {
            size: self.size.dimensions(),
            rgba,
        })
    }

    /// Publish an immutable Image using its original rendering extent bound.
    pub fn decode_image(&self) -> Result<Image, E> {
        let size = self.size.dimensions();
        if size.into_iter().any(|axis| axis > 16_384) {
            return Err(E::UnsupportedFormat);
        }
        let decoded = self.decode_rgba()?;
        Image::rgba8(size, ImageAlpha::Straight, decoded.rgba).map_err(|error| {
            if matches!(error, crate::Error::Capacity) {
                E::OutOfMemory
            } else {
                E::InvalidArgument
            }
        })
    }
}

/// Native header-only size query for JPEG, GIF, or BMP.
pub fn raster_image_size(input: &[u8]) -> Result<NativeRasterImageSize, E> {
    Ok(NativeRasterDecoder::new(input)?.size())
}

/// Native JPEG, GIF, or BMP decode with checked caller-owned output.
pub fn decode_raster_image_rgba(input: &[u8], rgba: &mut [u8]) -> Result<NativeRasterImageSize, E> {
    NativeRasterDecoder::new(input)?.decode_rgba_into(rgba)
}

impl Image {
    /// Decode an owned native JPEG, GIF, or BMP for rendering.
    pub fn decode_native_raster(input: &[u8]) -> Result<Self, E> {
        NativeRasterDecoder::new(input)?.decode_image()
    }
}
