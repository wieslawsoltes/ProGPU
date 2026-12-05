use crate::image::{
    PngDecodeError, PngDecoder,
    native_codec::{
        NativeImageError, NativeImageFormat, PngCompression, decode_raster_image_rgba,
        detect_image_format, encode_jpeg_rgba, encode_png_rgba, raster_image_size,
    },
};

const SENTINEL: u8 = 0xa5;

#[test]
fn original_native_png_bytes_and_scratch_capacity() {
    // The compressed form uses filter 0 on the first row and filter 2 on
    // the second. Its ten literals fit the original fixed-Huffman block.
    const STORED: &[u8] = b"\x89PNG\r\n\x1a\n\
        \0\0\0\x0dIHDR\0\0\0\x01\0\0\0\x02\x08\x06\0\0\0\x99\x81\xb6\x27\
        \0\0\0\x15IDAT\x78\x01\x01\x0a\0\xf5\xff\0\x01\x02\x03\x04\0\x20\x40\x80\xff\
        \x03\x8f\x01\xea\x14\xa2\x10\x7a\0\0\0\0IEND\xae\x42\x60\x82";
    const FIXED: &[u8] = b"\x89PNG\r\n\x1a\n\
        \0\0\0\x0dIHDR\0\0\0\x01\0\0\0\x02\x08\x06\0\0\0\x99\x81\xb6\x27\
        \0\0\0\x12IDAT\x78\x9c\x63\x60\x64\x62\x66\x61\x92\xb7\xab\xfd\x0d\0\
        \x03\x85\x01\xe2\xd1\x16\xc9\x11\0\0\0\0IEND\xae\x42\x60\x82";
    let pixels = [1, 2, 3, 4, 32, 64, 128, 255, SENTINEL];
    for (compression, expected) in [
        (PngCompression::None, STORED),
        (PngCompression::Fastest, FIXED),
        (PngCompression::Optimal, FIXED),
        (PngCompression::Smallest, FIXED),
    ] {
        let encoded = encode_png_rgba(&pixels, 1, 2, compression).unwrap();
        assert_eq!(encoded, expected, "{compression:?}");
        assert_eq!(detect_image_format(&encoded), NativeImageFormat::Png);
        assert_eq!(
            raster_image_size(&encoded),
            Err(NativeImageError::UnsupportedFormat)
        );

        let decoder = PngDecoder::new(&encoded).unwrap();
        let requirements = decoder.requirements();
        assert_eq!([requirements.width, requirements.height], [1, 2]);
        assert_eq!(requirements.filtered_bytes, 10);
        assert_eq!(requirements.rgba_bytes, 8);
        let mut compressed = [SENTINEL; 22];
        let mut filtered = [SENTINEL; 11];
        let mut output = [SENTINEL; 9];
        assert_eq!(
            decoder.decode_rgba_into(&mut compressed, &mut filtered[..9], &mut output),
            Err(PngDecodeError::InsufficientBuffer)
        );
        assert_eq!(compressed, [SENTINEL; 22]);
        assert_eq!(filtered, [SENTINEL; 11]);
        assert_eq!(output, [SENTINEL; 9]);
        decoder
            .decode_rgba_into(&mut compressed, &mut filtered, &mut output)
            .unwrap();
        assert_eq!(output, pixels);
        assert_eq!(filtered[10], SENTINEL);
        assert!(
            compressed[requirements.compressed_bytes..]
                .iter()
                .all(|&b| b == SENTINEL)
        );
    }
}

#[test]
fn original_native_jpeg_quality_boundary_and_scan_admission() {
    // A flat neutral sample quantizes to zero in every plane. These stream
    // hashes cover the original JFIF, DQT and Huffman marker bytes and the
    // zero-block entropy payload on either side of the subsampling boundary.
    for (quality, size, expected) in [
        (89, 629, 0xa417_7949_c1c7_ae3a_u64),
        (90, 627, 0x4748_e231_1d3a_1ca1_u64),
    ] {
        let encoded = encode_jpeg_rgba(&[128, 128, 128, 1, SENTINEL], 1, 1, quality).unwrap();
        let hash = encoded
            .iter()
            .fold(0xcbf2_9ce4_8422_2325_u64, |hash, &byte| {
                (hash ^ u64::from(byte)).wrapping_mul(0x0000_0100_0000_01b3)
            });
        assert_eq!(encoded.len(), size);
        assert_eq!(hash, expected);
        assert_raster(
            &encoded,
            NativeImageFormat::Jpeg,
            [1, 1],
            &[128, 128, 128, 255],
        );

        let scan = encoded
            .windows(2)
            .position(|bytes| bytes == [0xff, 0xda])
            .unwrap();
        assert_decode_failure(
            &encoded,
            &encoded[..scan],
            NativeImageError::InvalidCompressedData,
        );
    }
}

#[test]
fn original_native_bmp_stride_and_gif_transparent_canvas() {
    // A 24-bit BMP core header with bottom-up rows and nonzero row padding.
    const BMP: &[u8] = b"BM\x22\0\0\0\0\0\0\0\x1a\0\0\0\
        \x0c\0\0\0\x01\0\x02\0\x01\0\x18\0\x09\x14\x1e\x55\x4c\x2d\x0b\xaa";
    assert_raster(
        BMP,
        NativeImageFormat::Bmp,
        [1, 2],
        &[11, 45, 76, 255, 30, 20, 9, 255],
    );
    assert_decode_failure(
        BMP,
        &BMP[..BMP.len() - 1],
        NativeImageError::InvalidCompressedData,
    );

    // A 1x2 GIF frame at x=1 on a 2x2 logical canvas. Its first palette entry
    // paints the top pixel and the second entry is transparent.
    const GIF: &[u8] = b"GIF89a\x02\0\x02\0\x80\0\0\x0b\x21\x37\x09\x08\x07\
        \x21\xf9\x04\x01\0\0\x01\0\x2c\x01\0\0\0\x01\0\x02\0\0\x02\x02\x44\x0a\0\x3b";
    assert_raster(
        GIF,
        NativeImageFormat::Gif,
        [2, 2],
        &[0, 0, 0, 0, 11, 33, 55, 255, 0, 0, 0, 0, 0, 0, 0, 0],
    );
    assert_decode_failure(GIF, &GIF[..19], NativeImageError::InvalidChunk);
}

fn assert_raster(source: &[u8], format: NativeImageFormat, dimensions: [u32; 2], pixels: &[u8]) {
    assert_eq!(detect_image_format(source), format);
    let size = raster_image_size(source).unwrap();
    assert_eq!(size.format, format);
    assert_eq!(size.dimensions(), dimensions);
    assert_eq!(size.rgba_bytes, pixels.len());

    let mut output = vec![SENTINEL; pixels.len() + 2];
    assert_eq!(
        decode_raster_image_rgba(source, &mut output[..pixels.len() - 1]),
        Err(NativeImageError::InsufficientBuffer)
    );
    assert!(output.iter().all(|&b| b == SENTINEL));
    assert_eq!(decode_raster_image_rgba(source, &mut output).unwrap(), size);
    assert_eq!(&output[..pixels.len()], pixels);
    assert_eq!(&output[pixels.len()..], &[SENTINEL; 2]);
}

fn assert_decode_failure(source: &[u8], incomplete: &[u8], error: NativeImageError) {
    let admitted = raster_image_size(source).unwrap();
    assert_eq!(raster_image_size(incomplete).unwrap(), admitted);
    let mut output = vec![SENTINEL; admitted.rgba_bytes + 2];
    assert_eq!(
        decode_raster_image_rgba(incomplete, &mut output),
        Err(error)
    );
    assert!(output.iter().all(|&b| b == SENTINEL));
}
