//! Owned native image codecs. The managed raster providers remain separate.

mod adapters;
mod jpeg_encode;
mod png_encode;
mod raster_decode;
#[cfg(test)]
mod tests;
pub use adapters::{NativeRasterCodec, NativeRasterEncoder};
pub use jpeg_encode::encode_jpeg_rgba;
pub use png_encode::{PngCompression, encode_png_rgba};
pub use raster_decode::{
    NativeImageFormat, NativeRasterDecoder, NativeRasterImageSize, decode_raster_image_rgba,
    detect_image_format, raster_image_size,
};

/// Original native image error codes. Successful operations return `Ok`.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
#[repr(u32)]
pub enum NativeImageError {
    /// Dimensions, source pixels or another call argument are outside the contract.
    #[error("invalid image argument")]
    InvalidArgument = 1,
    /// No complete supported signature is present.
    #[error("invalid image signature")]
    InvalidSignature = 2,
    /// A format-specific header, marker or chunk is invalid.
    #[error("invalid image header or chunk")]
    InvalidChunk = 3,
    /// The stored checksum differs from the computed checksum.
    #[error("image checksum mismatch")]
    ChecksumMismatch = 4,
    /// The format or layout is outside this codec's supported inventory.
    #[error("unsupported image format")]
    UnsupportedFormat = 5,
    /// Caller storage is shorter than the complete output.
    #[error("insufficient image buffer")]
    InsufficientBuffer = 6,
    /// An admitted stream's compressed payload is invalid.
    #[error("invalid compressed image data")]
    InvalidCompressedData = 7,
    /// Required storage cannot be allocated.
    #[error("image storage allocation failed")]
    OutOfMemory = 8,
}

use NativeImageError as E;

fn raster_bytes(width: u32, height: u32) -> Option<usize> {
    let pixels = u64::from(width) * u64::from(height);
    if pixels == 0 || pixels > i32::MAX as u64 / 4 {
        return None;
    }
    // The source's signed 32-bit byte bound fits both wasm32 and native usize.
    Some(pixels as usize * 4)
}

fn reserve<T>(output: &mut Vec<T>, additional: usize) -> Result<(), E> {
    output.try_reserve(additional).map_err(|_| E::OutOfMemory)
}

fn filled<T: Clone>(count: usize, value: T) -> Result<Vec<T>, E> {
    let mut output = Vec::new();
    output
        .try_reserve_exact(count)
        .map_err(|_| E::OutOfMemory)?;
    output.resize(count, value);
    Ok(output)
}
