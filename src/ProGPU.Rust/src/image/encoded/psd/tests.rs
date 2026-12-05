use crate::image::{
    CodecError, EncodedImageDecoder, EncodedImageError, EncodedRasterDecoder, ImageCodec,
    ImageCrateRasterDecoder,
};

fn header(channels: u16, [width, height]: [u32; 2], depth: u16, compression: u16) -> Vec<u8> {
    let mut source = b"8BPS\0\x01\0\0\0\0\0\0".to_vec();
    source.extend(channels.to_be_bytes());
    source.extend(height.to_be_bytes());
    source.extend(width.to_be_bytes());
    source.extend(depth.to_be_bytes());
    source.extend(3u16.to_be_bytes());
    source.extend([0; 12]);
    source.extend(compression.to_be_bytes());
    source
}

#[test]
fn raw_planes_preserve_sixteen_bit_narrowing_and_white_matte_removal() {
    let planes = [
        [147, 8, 90, 0],
        [167, 12, 100, 64],
        [227, 14, 110, 127],
        [128, 0, 255, 128],
    ];
    for depth in [8, 16] {
        let mut source = header(4, [4, 1], depth, 0);
        source[26..30].copy_from_slice(&3u32.to_be_bytes());
        drop(source.splice(30..30, [42, 19, 83]));
        for sample in planes.into_iter().flatten() {
            source.push(sample);
            if depth == 16 {
                source.push(231);
            }
        }
        let decoded = EncodedImageDecoder::default().decode(&source).unwrap();
        assert_eq!(decoded.size(), [4, 1]);
        assert_eq!(
            decoded.pixels(),
            &[
                39, 79, 199, 128, 8, 12, 14, 0, 90, 100, 110, 255, 3, 131, 0, 128
            ]
        );
        assert!(decoded.color_space().is_none());
        assert!(matches!(
            ImageCodec::create(source),
            Err(CodecError::Unimplemented)
        ));
    }
}

#[test]
fn packbits_bounds_each_source_plane_and_keeps_original_eof_samples() {
    for depth in [8, 16] {
        let mut source = header(2, [2, 2], depth, 1);
        source.extend([0xff; 8]); // Two ignored row lengths per channel.
        source.extend([128, 3, 8, 9, 10, 11, 253, 20]);
        let decoded = ImageCrateRasterDecoder.decode_rgba(&source).unwrap();
        assert_eq!(decoded.size, [2, 2]);
        assert_eq!(
            decoded.rgba,
            [8, 20, 0, 255, 9, 20, 0, 255, 10, 20, 0, 255, 11, 20, 0, 255]
        );
        source[49] = 4;
        assert!(matches!(
            ImageCrateRasterDecoder.decode_rgba(&source),
            Err(EncodedImageError::Raster(_))
        ));
    }

    let mut source = header(1, [2, 1], 8, 1);
    source.extend([0, 0, 1, 42]);
    let decoded = ImageCrateRasterDecoder.decode_rgba(&source).unwrap();
    assert_eq!(decoded.rgba, [42, 0, 0, 255, 0, 0, 0, 255]);

    let mut source = header(4, [2, 1], 16, 0);
    source.push(7);
    let decoded = ImageCrateRasterDecoder.decode_rgba(&source).unwrap();
    assert_eq!(decoded.rgba, [7, 0, 0, 0, 0, 0, 0, 0]);
}

#[test]
fn rejects_original_unsupported_headers_and_signed_extent() {
    for (offset, value) in [(4, 2u16), (12, 17), (22, 32), (24, 4), (38, 2)] {
        let mut source = header(3, [1, 1], 8, 0);
        source[offset..offset + 2].copy_from_slice(&value.to_be_bytes());
        assert!(matches!(
            ImageCrateRasterDecoder.decode_rgba(&source),
            Err(EncodedImageError::Raster(_))
        ));
    }
    let source = header(1, [1 << 24, 32], 8, 0);
    assert!(matches!(
        ImageCrateRasterDecoder.decode_rgba(&source),
        Err(EncodedImageError::Raster(_))
    ));
    let mut source = header(1, [1, 1], 8, 0);
    source[26..30].copy_from_slice(&i32::MAX.to_be_bytes());
    assert!(matches!(
        ImageCrateRasterDecoder.decode_rgba(&source),
        Err(EncodedImageError::Raster(_))
    ));
}
