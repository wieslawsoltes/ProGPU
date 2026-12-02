//! Original bounded decimal scanner and target-aware intermediate arithmetic.
use super::NativeSvgNumberArithmetic;
mod extended;

pub(super) const ARITHMETIC: NativeSvgNumberArithmetic = if cfg!(all(
    target_arch = "x86_64",
    any(target_os = "linux", target_os = "macos")
)) {
    NativeSvgNumberArithmetic::Binary80
} else if cfg!(any(
    target_arch = "wasm32",
    all(target_arch = "aarch64", target_os = "linux"),
    all(
        target_os = "android",
        any(target_arch = "x86_64", target_arch = "aarch64")
    )
)) {
    NativeSvgNumberArithmetic::Binary128
} else {
    NativeSvgNumberArithmetic::HostF64
};

fn convert(significand: u64, exponent: i64, negative: bool) -> Option<f32> {
    if exponent > 10_000 {
        return None;
    }
    if exponent < -10_000 {
        return Some(if negative { -0.0 } else { 0.0 });
    }
    let value = match ARITHMETIC {
        NativeSvgNumberArithmetic::HostF64 => {
            let mut value = significand as f64 * 10.0f64.powf(exponent as f64);
            if negative {
                value = -value;
            }
            let converted = value as f32;
            return (value.is_finite() && converted.is_finite()).then_some(converted);
        }
        NativeSvgNumberArithmetic::Binary80 => extended::binary80(significand, exponent)?,
        NativeSvgNumberArithmetic::Binary128 => extended::binary128(significand, exponent)?,
    };
    Some(if negative { -value } else { value })
}

pub(super) fn parse(text: &[u8], index: &mut usize) -> Option<f32> {
    let start = *index;
    let negative = text.get(*index) == Some(&b'-');
    if matches!(text.get(*index), Some(b'+' | b'-')) {
        *index += 1;
    }
    let mut significand = 0u64;
    let mut collected = 0i64;
    let mut combined = 0i64;
    let mut first = 0i64;
    let mut significant = false;
    let mut consume = |digit: u8| {
        if !significant && digit != b'0' {
            significant = true;
            first = combined;
        }
        if significant && collected < 19 {
            significand = significand * 10 + u64::from(digit - b'0');
            collected += 1;
        }
        combined += 1;
    };
    let integer_start = *index;
    while let Some(&digit) = text.get(*index).filter(|v| v.is_ascii_digit()) {
        consume(digit);
        *index += 1;
    }
    let integer_digits = (*index - integer_start) as i64;
    if text.get(*index) == Some(&b'.') {
        *index += 1;
        while let Some(&digit) = text.get(*index).filter(|v| v.is_ascii_digit()) {
            consume(digit);
            *index += 1;
        }
    }
    if combined == 0 {
        *index = start;
        return None;
    }
    let mut exponent = 0i64;
    if matches!(text.get(*index), Some(b'e' | b'E')) {
        let exponent_start = *index;
        *index += 1;
        let exponent_negative = text.get(*index) == Some(&b'-');
        if matches!(text.get(*index), Some(b'+' | b'-')) {
            *index += 1;
        }
        let digits = *index;
        while let Some(&digit) = text.get(*index).filter(|v| v.is_ascii_digit()) {
            if exponent < 1_000_000 {
                exponent = (exponent * 10 + i64::from(digit - b'0')).min(1_000_000);
            }
            *index += 1;
        }
        if digits == *index {
            *index = exponent_start;
            exponent = 0;
        } else if exponent_negative {
            exponent = -exponent;
        }
    }
    if !significant {
        return Some(if negative { -0.0 } else { 0.0 });
    }
    let exponent = integer_digits - first - collected + exponent;
    let converted = convert(significand, exponent, negative);
    if converted.is_none() {
        *index = start;
    }
    converted
}
pub(super) fn exact(text: &[u8]) -> Option<f32> {
    let mut index = 0;
    let value = parse(text, &mut index)?;
    (index == text.len()).then_some(value)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{font::FontError, path::Segment};

    #[test]
    fn extended_product_rounds_at_the_selected_native_precision() {
        let above_binary32_midpoint = 1_000_000_059_604_644_784;
        assert_eq!(
            extended::binary80(above_binary32_midpoint, -18).map(f32::to_bits),
            Some(0x3f80_0001)
        );
        assert_eq!(
            extended::binary128(above_binary32_midpoint, -18).map(f32::to_bits),
            Some(0x3f80_0001)
        );

        // The 64-bit product rounds to the binary32 midpoint. The 113-bit
        // product retains its positive distance above that midpoint.
        let native_product_tie = 1_000_183_403_491_973_877;
        assert_eq!(
            extended::binary80(native_product_tie, -18).map(f32::to_bits),
            Some(0x3f80_0602)
        );
        assert_eq!(
            extended::binary128(native_product_tie, -18).map(f32::to_bits),
            Some(0x3f80_0603)
        );
    }

    #[test]
    fn extended_float_boundary_inventory() {
        for (mantissa, exponent, expected) in [
            (9_999_999_999_999_999_999, -65, Some(0)),
            (7_000_000_000_000_000_000, -64, Some(0)),
            (7_010_000_000_000_000_000, -64, Some(1)),
            (1_175_494_350_822_287_508, -56, Some(0x0080_0000)),
            (3_402_823_466_385_288_598, 20, Some(0x7f7f_ffff)),
            (3_402_823_600_000_000_000, 20, None),
            (1, 39, None),
        ] {
            assert_eq!(
                extended::binary80(mantissa, exponent).map(f32::to_bits),
                expected
            );
            assert_eq!(
                extended::binary128(mantissa, exponent).map(f32::to_bits),
                expected
            );
        }
    }

    #[test]
    fn decimal_scanner_and_public_path_keep_original_publication_order() {
        use super::super::{NativeSvgPathRequirements, native_decode_svg_path};

        let mut cursor = 1;
        let with_tail = b"x1.234567890123456789987e2L";
        assert_eq!(
            parse(with_tail, &mut cursor).map(f32::to_bits),
            convert(1_234_567_890_123_456_789, -16, false).map(f32::to_bits)
        );
        assert_eq!(cursor, with_tail.len() - 1);
        cursor = 1;
        assert_eq!(parse(b"x-14e+L", &mut cursor), Some(-14.0));
        assert_eq!(cursor, 4);
        assert_eq!(
            exact(b"-0e999999999").map(f32::to_bits),
            Some((-0.0f32).to_bits())
        );
        assert_eq!(
            exact(b"-1e-10001").map(f32::to_bits),
            Some((-0.0f32).to_bits())
        );

        let source = b"M1.000000059604644784 -1e-10001 L2 0";
        let sentinel = Segment::line([11.0, 12.0], [13.0, 14.0]);
        let mut output = [sentinel; 3];
        let mut required = NativeSvgPathRequirements::default();
        assert_eq!(
            native_decode_svg_path(source, &mut output[..1], &mut required),
            Err(FontError::Capacity)
        );
        assert_eq!(required.segment_count, 2);
        assert_eq!(output, [sentinel; 3]);
        native_decode_svg_path(source, &mut output, &mut required).unwrap();
        assert_eq!(
            output[0].points[0].map(f32::to_bits),
            [
                convert(1_000_000_059_604_644_784, -18, false)
                    .unwrap()
                    .to_bits(),
                (-0.0f32).to_bits(),
            ]
        );
        assert_eq!(output[2], sentinel);
        let mut rejected = [sentinel; 3];
        assert_eq!(
            native_decode_svg_path(b"M0 0 L1e100 0", &mut rejected, &mut required),
            Err(FontError::InvalidGlyph)
        );
        assert_eq!(required, NativeSvgPathRequirements::default());
        assert_eq!(rejected, [sentinel; 3]);
    }
}
