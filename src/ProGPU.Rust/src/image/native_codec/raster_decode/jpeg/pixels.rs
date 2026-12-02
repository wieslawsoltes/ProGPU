//! Native fixed-point transform, centred chroma interpolation and RGBA pixels.
use super::{E, Frame, Shape, filled};

const CONST_BITS: u32 = 13;
const PASS1_BITS: u32 = 2;

fn transform([f0, f1, f2, f3, f4, f5, f6, f7]: [i64; 8]) -> [i64; 8] {
    let z1 = (f2 + f6) * 4433;
    let even2 = z1 + f6 * -15137;
    let even3 = z1 + f2 * 6270;
    let even0 = (f0 + f4) * (1 << CONST_BITS);
    let even1 = (f0 - f4) * (1 << CONST_BITS);
    let t10 = even0 + even3;
    let t13 = even0 - even3;
    let t11 = even1 + even2;
    let t12 = even1 - even2;

    let p1 = f7 + f1;
    let p2 = f5 + f3;
    let p3 = f7 + f3;
    let p4 = f5 + f1;
    let p5 = (p3 + p4) * 9633;
    let q1 = p1 * -7373;
    let q2 = p2 * -20995;
    let p3 = p3 * -16069 + p5;
    let p4 = p4 * -3196 + p5;
    let o0 = f7 * 2446 + (q1 + p3);
    let o1 = f5 * 16819 + (q2 + p4);
    let o2 = f3 * 25172 + (q2 + p3);
    let o3 = f1 * 12299 + (q1 + p4);
    [
        t10 + o3,
        t11 + o2,
        t12 + o1,
        t13 + o0,
        t13 - o0,
        t12 - o1,
        t11 - o2,
        t10 - o3,
    ]
}

fn rounded_shift(value: i64, shift: u32) -> i64 {
    (value + (1 << (shift - 1))) >> shift
}

fn inverse_dct(
    coefficients: &[i16; 64],
    quantization: &[u16; 64],
    output: &mut [u8],
    stride: usize,
) {
    // Dequantized signed 16-bit bounds require the original 64-bit intermediates.
    let mut work = [[0; 8]; 8];
    for column in 0..8 {
        let frequency = std::array::from_fn(|row| {
            let at = row * 8 + column;
            i64::from(coefficients[at]) * i64::from(quantization[at])
        });
        for (row, value) in work.iter_mut().zip(transform(frequency)) {
            row[column] = rounded_shift(value, CONST_BITS - PASS1_BITS);
        }
    }
    for (row, data) in work.into_iter().enumerate() {
        let at = row * stride;
        for (sample, value) in output[at..at + 8].iter_mut().zip(transform(data)) {
            *sample = (rounded_shift(value, CONST_BITS + PASS1_BITS + 3) + 128).clamp(0, 255) as u8;
        }
    }
}

struct SamplePlane {
    samples: Vec<u8>,
    shape: Shape,
}
impl SamplePlane {
    fn new(shape: Shape, coefficients: &[[i16; 64]], table: &[u16; 64]) -> Result<Self, E> {
        let [wide, high] = shape.blocks;
        let stride = wide * 8;
        let mut samples = filled(stride.checked_mul(high * 8).ok_or(E::OutOfMemory)?, 0)?;
        for (y, blocks) in coefficients.chunks_exact(wide).enumerate() {
            for (x, block) in blocks.iter().enumerate() {
                let at = y * 8 * stride + x * 8;
                inverse_dct(block, table, &mut samples[at..], stride);
            }
        }
        Ok(Self { samples, shape })
    }

    fn row(&self, y: usize) -> &[u8] {
        let start = y.min(self.shape.sample_size[1] - 1) * self.shape.blocks[0] * 8;
        &self.samples[start..start + self.shape.sample_size[0]]
    }

    fn upsample(&self, maximum: [usize; 2], y: usize, output: &mut [u8], wide: &mut [i32]) {
        let [horizontal, vertical] = self.shape.sampling;
        let [max_x, max_y] = maximum;
        let scale_x = max_x / horizontal;
        let scale_y = max_y / vertical;
        if scale_x * horizontal == max_x && scale_y * vertical == max_y {
            match (scale_x, scale_y) {
                (1, 1) => {
                    output.copy_from_slice(self.row(y));
                    return;
                }
                (1, 2) => {
                    let source = y / 2;
                    let near = self.row(source);
                    let far = self.row(neighbor(source, y));
                    let round = if y & 1 == 0 { 1 } else { 2 };
                    for ((pixel, &near), &far) in output.iter_mut().zip(near).zip(far) {
                        *pixel = ((3 * i32::from(near) + i32::from(far) + round) >> 2) as u8;
                    }
                    return;
                }
                (2, 1 | 2) => {
                    let width = self.shape.sample_size[0];
                    let wide = &mut wide[..width];
                    let divisor = if scale_y == 2 {
                        let source = y / 2;
                        let near = self.row(source);
                        let far = self.row(neighbor(source, y));
                        for ((value, &near), &far) in wide.iter_mut().zip(near).zip(far) {
                            *value = 3 * i32::from(near) + i32::from(far);
                        }
                        16
                    } else {
                        for (value, &sample) in wide.iter_mut().zip(self.row(y)) {
                            *value = i32::from(sample);
                        }
                        4
                    };
                    for (x, pixel) in output.iter_mut().enumerate() {
                        let source = x / 2;
                        let other = neighbor(source, x).min(width - 1);
                        let round = divisor / 2 - i32::from(x & 1 == 0);
                        *pixel = ((3 * wide[source] + wide[other] + round) / divisor).clamp(0, 255)
                            as u8;
                    }
                    return;
                }
                _ => {}
            }
        }
        let row = self.row(y * vertical / max_y);
        for (x, pixel) in output.iter_mut().enumerate() {
            *pixel = row[(x * horizontal / max_x).min(row.len() - 1)];
        }
    }
}

fn neighbor(index: usize, full: usize) -> usize {
    if full & 1 == 0 {
        index.saturating_sub(1)
    } else {
        index + 1
    }
}

fn ycc([luma, blue, red]: [u8; 3]) -> [u8; 3] {
    let cb = i32::from(blue) - 128;
    let cr = i32::from(red) - 128;
    let scaled = i32::from(luma) * 65536 + 32768;
    [
        (scaled + 91881 * cr) >> 16,
        (scaled - 22554 * cb - 46802 * cr) >> 16,
        (scaled + 116130 * cb) >> 16,
    ]
    .map(|value| value.clamp(0, 255) as u8)
}

fn scale_by(value: u8, by: u8) -> u8 {
    let product = u32::from(value) * u32::from(by) + 128;
    ((product + (product >> 8)) >> 8) as u8
}

#[derive(Clone, Copy)]
enum Colors {
    Gray,
    Ycc,
    Rgb,
    Cmyk { inverted: bool },
    Ycck,
}
impl Colors {
    fn of(frame: &Frame, adobe: Option<u8>, jfif: bool) -> Self {
        match frame.header.count {
            1 => Self::Gray,
            3 => {
                let named_rgb = frame.header.components[..3]
                    .iter()
                    .map(|p| p.id)
                    .eq(*b"RGB");
                if adobe.map_or(jfif || !named_rgb, |value| value != 0) {
                    Self::Ycc
                } else {
                    Self::Rgb
                }
            }
            4 if adobe == Some(2) => Self::Ycck,
            4 => Self::Cmyk {
                inverted: adobe.is_some(),
            },
            _ => unreachable!("admitted JPEG component count"),
        }
    }

    fn convert(self, rows: &[Vec<u8>; 4], at: usize) -> [u8; 3] {
        let first = rows[0][at];
        if matches!(self, Self::Gray) {
            return [first; 3];
        }
        let rgb = [first, rows[1][at], rows[2][at]];
        match self {
            Self::Gray => unreachable!(),
            Self::Ycc => ycc(rgb),
            Self::Rgb => rgb,
            Self::Ycck => ycc(rgb).map(|value| scale_by(value, rows[3][at])),
            Self::Cmyk { inverted: true } => rgb.map(|value| scale_by(value, rows[3][at])),
            Self::Cmyk { inverted: false } => {
                rgb.map(|value| scale_by(255 - value, 255 - rows[3][at]))
            }
        }
    }
}

pub(super) fn write_pixels(
    image: Frame,
    quantization: &[Option<[u16; 64]>; 4],
    adobe: Option<u8>,
    jfif: bool,
    rgba: &mut [u8],
) -> Result<(), E> {
    let mode = Colors::of(&image, adobe, jfif);
    let [width, _] = image.header.size;
    let count = image.header.count;
    let mut planes = Vec::new();
    planes
        .try_reserve_exact(count)
        .map_err(|_| E::OutOfMemory)?;
    for (shape, part) in image
        .header
        .components
        .into_iter()
        .zip(image.parts)
        .take(count)
    {
        let table = quantization[shape.quantization]
            .as_ref()
            .ok_or(E::InvalidChunk)?;
        // The coefficient owner retires as soon as its sample plane is written.
        planes.push(SamplePlane::new(shape, &part.coefficients, table)?);
    }
    let mut rows: [Vec<u8>; 4] = std::array::from_fn(|_| Vec::new());
    for row in &mut rows[..count] {
        *row = filled(width, 0)?;
    }
    let mut wide = filled(width, 0)?;
    for (y, target) in rgba.chunks_exact_mut(width * 4).enumerate() {
        for (plane, row) in planes.iter().zip(&mut rows) {
            plane.upsample(image.header.maximum_sampling, y, row, &mut wide);
        }
        for (x, pixel) in target.chunks_exact_mut(4).enumerate() {
            pixel[..3].copy_from_slice(&mode.convert(&rows, x));
            pixel[3] = 255;
        }
    }
    Ok(())
}
