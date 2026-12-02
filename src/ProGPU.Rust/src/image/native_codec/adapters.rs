//! Explicit native codecs for the existing caller-selected raster providers.
use super::{
    E, NativeImageFormat, NativeRasterDecoder, PngCompression, detect_image_format,
    encode_jpeg_rgba, encode_png_rgba, filled,
};
use crate::image::{
    EncodedImageError, EncodedRaster, EncodedRasterDecoder, PngDecoder,
    raster::{RasterEncoder, RasterError},
};

/// Explicit provider for native PNG, JPEG, GIF and BMP pixels.
///
/// This provider can be selected by callers that accept an
/// [`EncodedRasterDecoder`]. Its format inventory, limits and byte policies
/// belong to the native image module.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeRasterCodec;
impl EncodedRasterDecoder for NativeRasterCodec {
    fn decode_rgba(&self, source: &[u8]) -> Result<EncodedRaster, EncodedImageError> {
        if detect_image_format(source) != NativeImageFormat::Png {
            return NativeRasterDecoder::new(source)
                .and_then(|decoder| decoder.decode_rgba())
                .map_err(decode_error);
        }
        let png_error =
            |error: crate::image::PngDecodeError| EncodedImageError::Raster(error.to_string());
        let decoder = PngDecoder::new(source).map_err(png_error)?;
        let requirements = decoder.requirements();
        let mut compressed = filled(requirements.compressed_bytes, 0).map_err(decode_error)?;
        let mut filtered = filled(requirements.filtered_bytes, 0).map_err(decode_error)?;
        let mut rgba = filled(requirements.rgba_bytes, 0).map_err(decode_error)?;
        decoder
            .decode_rgba_into(&mut compressed, &mut filtered, &mut rgba)
            .map_err(png_error)?;
        Ok(EncodedRaster {
            size: [requirements.width, requirements.height],
            rgba,
        })
    }
}

fn decode_error(error: E) -> EncodedImageError {
    if error == E::OutOfMemory {
        EncodedImageError::Capacity
    } else {
        EncodedImageError::Raster(error.to_string())
    }
}

/// Explicit native writer for prepared raster pixels. The selected compression
/// level is independent of the managed PNG metadata.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeRasterEncoder {
    /// The native PNG compression effort to use for this provider.
    pub png_compression: PngCompression,
}
impl RasterEncoder for NativeRasterEncoder {
    fn jpeg(
        &self,
        [width, height]: [u32; 2],
        rgba: &[u8],
        quality: u8,
    ) -> Result<Vec<u8>, RasterError> {
        encode_jpeg_rgba(rgba, width, height, u32::from(quality)).map_err(encode_error)
    }

    fn png(&self, [width, height]: [u32; 2], rgba: &[u8]) -> Result<Vec<u8>, RasterError> {
        encode_png_rgba(rgba, width, height, self.png_compression).map_err(encode_error)
    }
}

fn encode_error(error: E) -> RasterError {
    match error {
        E::OutOfMemory => RasterError::Capacity,
        E::InvalidArgument => RasterError::InvalidStorage,
        _ => RasterError::Transport(error.to_string()),
    }
}
