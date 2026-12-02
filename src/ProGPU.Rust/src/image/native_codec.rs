//! Owned native image codecs. The managed raster providers remain separate.

mod jpeg_encode;
mod png_encode;
pub use jpeg_encode::encode_jpeg_rgba;
pub use png_encode::{PngCompression, encode_png_rgba};

/// Original native image error codes. Successful operations return `Ok`.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
#[repr(u32)]
pub enum NativeImageError {
    #[error("invalid image argument")]
    InvalidArgument = 1,
    #[error("invalid image signature")]
    InvalidSignature = 2,
    #[error("invalid image header or chunk")]
    InvalidChunk = 3,
    #[error("image checksum mismatch")]
    ChecksumMismatch = 4,
    #[error("unsupported image format")]
    UnsupportedFormat = 5,
    #[error("insufficient image buffer")]
    InsufficientBuffer = 6,
    #[error("invalid compressed image data")]
    InvalidCompressedData = 7,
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
