//! Native baseline JPEG encoding and original Annex K table selection.
use super::{E, raster_bytes, reserve};

mod tables;
pub(super) use tables::ZIGZAG;
use tables::*;

struct HuffmanCode {
    codes: [u16; 256],
    lengths: [u8; 256],
}
impl HuffmanCode {
    fn new(counts: &[u8; 16], values: &[u8]) -> Self {
        let mut result = Self {
            codes: [0; 256],
            lengths: [0; 256],
        };
        let mut code = 0u32;
        let mut at = 0;
        for (index, &count) in counts.iter().enumerate() {
            for _ in 0..count {
                let symbol = usize::from(values[at]);
                result.codes[symbol] = code as u16;
                result.lengths[symbol] = (index + 1) as u8;
                code += 1;
                at += 1;
            }
            code <<= 1;
        }
        result
    }

    fn emit(&self, writer: &mut EntropyWriter<'_>, symbol: usize) {
        writer.put(u32::from(self.codes[symbol]), self.lengths[symbol]);
    }
}

struct EntropyWriter<'a> {
    output: &'a mut Vec<u8>,
    bits: u64,
    count: u8,
}
impl EntropyWriter<'_> {
    fn put(&mut self, value: u32, count: u8) {
        self.bits = (self.bits << count) | (u64::from(value) & ((1u64 << count) - 1));
        self.count += count;
        while self.count >= 8 {
            let byte = (self.bits >> (self.count - 8)) as u8;
            self.output.push(byte);
            if byte == 0xff {
                self.output.push(0);
            }
            self.count -= 8;
        }
    }

    fn put_value(&mut self, value: i32, bits: u8) {
        if bits != 0 {
            let coded = if value < 0 {
                value + (1 << bits) - 1
            } else {
                value
            };
            self.put(coded as u32, bits);
        }
    }

    fn finish(&mut self) {
        if self.count > 0 {
            self.put((1 << (8 - self.count)) - 1, 8 - self.count);
        }
    }
}

fn marker(output: &mut Vec<u8>, id: u8, payload: u16) {
    output.extend_from_slice(&[0xff, id]);
    output.extend_from_slice(&(payload + 2).to_be_bytes());
}

fn huffman_marker(output: &mut Vec<u8>, slot: u8, counts: &[u8; 16], values: &[u8]) {
    marker(output, 0xc4, 17 + values.len() as u16);
    output.push(slot);
    output.extend_from_slice(counts);
    output.extend_from_slice(values);
}

fn scaled_table(base: &[u8; 64], quality: u32) -> [u8; 64] {
    let scale = if quality < 50 {
        5000 / quality
    } else {
        200 - quality * 2
    };
    base.map(|value| ((u32::from(value) * scale + 50) / 100).clamp(1, 255) as u8)
}

fn dct_basis() -> [[f32; 8]; 8] {
    std::array::from_fn(|u| {
        let scale = if u == 0 { (1.0f64 / 8.0).sqrt() } else { 0.5 };
        std::array::from_fn(|x| {
            (scale * ((2.0 * x as f64 + 1.0) * u as f64 * std::f64::consts::PI / 16.0).cos()) as f32
        })
    })
}

fn forward_dct(samples: &[f32; 64], cosine: &[[f32; 8]; 8]) -> [f32; 64] {
    let mut rows = [[0.0; 8]; 8];
    for (row, samples) in rows.iter_mut().zip(samples.chunks_exact(8)) {
        for (value, basis) in row.iter_mut().zip(cosine) {
            let mut sum = 0.0;
            for (&sample, &weight) in samples.iter().zip(basis) {
                sum += sample * weight;
            }
            *value = sum;
        }
    }
    let mut output = [0.0; 64];
    for u in 0..8 {
        for (v, column_basis) in cosine.iter().enumerate() {
            let mut sum = 0.0;
            for (row, &weight) in rows.iter().zip(column_basis) {
                sum += row[u] * weight;
            }
            output[v * 8 + u] = sum;
        }
    }
    output
}

fn magnitude_bits(value: i32) -> u8 {
    (u32::BITS - value.unsigned_abs().leading_zeros()) as u8
}

struct BlockEncoder {
    quantization: [u8; 64],
    dc: HuffmanCode,
    ac: HuffmanCode,
}
impl BlockEncoder {
    fn encode(
        &self,
        writer: &mut EntropyWriter<'_>,
        samples: &[f32; 64],
        basis: &[[f32; 8]; 8],
        predictor: &mut i32,
    ) {
        let frequency = forward_dct(samples, basis);
        let quantized =
            ZIGZAG.map(|at| (frequency[at] / f32::from(self.quantization[at])).round() as i32);
        let difference = quantized[0] - *predictor;
        *predictor = quantized[0];
        let dc_bits = magnitude_bits(difference);
        self.dc.emit(writer, usize::from(dc_bits));
        writer.put_value(difference, dc_bits);
        let mut zero_run = 0usize;
        for &value in &quantized[1..] {
            if value == 0 {
                zero_run += 1;
                continue;
            }
            while zero_run >= 16 {
                self.ac.emit(writer, 0xf0);
                zero_run -= 16;
            }
            let bits = magnitude_bits(value);
            self.ac.emit(writer, (zero_run << 4) | usize::from(bits));
            writer.put_value(value, bits);
            zero_run = 0;
        }
        if zero_run != 0 {
            self.ac.emit(writer, 0);
        }
    }
}

fn pixel_components(pixel: &[u8]) -> [f32; 3] {
    let (r, g, b) = (
        f32::from(pixel[0]),
        f32::from(pixel[1]),
        f32::from(pixel[2]),
    );
    [
        0.299 * r + 0.587 * g + 0.114 * b - 128.0,
        -0.168736 * r - 0.331264 * g + 0.5 * b,
        0.5 * r - 0.418688 * g - 0.081312 * b,
    ]
}

fn plane_block(
    mcu: &[[[f32; 3]; 16]; 16],
    channel: usize,
    left: usize,
    top: usize,
    subsampled: bool,
) -> [f32; 64] {
    std::array::from_fn(|at| {
        let x = at % 8;
        let y = at / 8;
        if subsampled {
            let x = x * 2;
            let y = y * 2;
            (mcu[y][x][channel]
                + mcu[y][x + 1][channel]
                + mcu[y + 1][x][channel]
                + mcu[y + 1][x + 1][channel])
                * 0.25
        } else {
            mcu[top + y][left + x][channel]
        }
    })
}

/// Encode tightly packed straight-alpha RGBA8 as an original native baseline JPEG.
///
/// Alpha and trailing bytes are ignored. Quality is clamped to 1..=100. Chroma
/// uses 4:2:0 below quality 90 and 4:4:4 otherwise. Output is returned only after
/// the complete stream has been assembled.
pub fn encode_jpeg_rgba(rgba: &[u8], width: u32, height: u32, quality: u32) -> Result<Vec<u8>, E> {
    let bytes = raster_bytes(width, height).ok_or(E::InvalidArgument)?;
    if rgba.len() < bytes || width > u16::MAX as u32 || height > u16::MAX as u32 {
        return Err(E::InvalidArgument);
    }
    let quality = quality.clamp(1, 100);
    let subsampled = quality < 90;
    let luma = BlockEncoder {
        quantization: scaled_table(&BASE_LUMA, quality),
        dc: HuffmanCode::new(&DC_LUMA_COUNTS, &DC_VALUES),
        ac: HuffmanCode::new(&AC_LUMA_COUNTS, &AC_LUMA_VALUES),
    };
    let chroma = BlockEncoder {
        quantization: scaled_table(&BASE_CHROMA, quality),
        dc: HuffmanCode::new(&DC_CHROMA_COUNTS, &DC_VALUES),
        ac: HuffmanCode::new(&AC_CHROMA_COUNTS, &AC_CHROMA_VALUES),
    };
    let mut output = Vec::new();
    reserve(&mut output, 1024)?;
    output.extend_from_slice(&[0xff, 0xd8]);
    marker(&mut output, 0xe0, 14);
    output.extend_from_slice(b"JFIF\0\x01\x01\0\0\x01\0\x01\0\0");
    for (index, table) in [&luma.quantization, &chroma.quantization]
        .into_iter()
        .enumerate()
    {
        marker(&mut output, 0xdb, 65);
        output.push(index as u8);
        output.extend(ZIGZAG.map(|at| table[at]));
    }
    marker(&mut output, 0xc0, 15);
    output.push(8);
    output.extend_from_slice(&(height as u16).to_be_bytes());
    output.extend_from_slice(&(width as u16).to_be_bytes());
    output.extend_from_slice(&[
        3,
        1,
        if subsampled { 0x22 } else { 0x11 },
        0,
        2,
        0x11,
        1,
        3,
        0x11,
        1,
    ]);
    huffman_marker(&mut output, 0x00, &DC_LUMA_COUNTS, &DC_VALUES);
    huffman_marker(&mut output, 0x10, &AC_LUMA_COUNTS, &AC_LUMA_VALUES);
    huffman_marker(&mut output, 0x01, &DC_CHROMA_COUNTS, &DC_VALUES);
    huffman_marker(&mut output, 0x11, &AC_CHROMA_COUNTS, &AC_CHROMA_VALUES);
    marker(&mut output, 0xda, 10);
    output.extend_from_slice(&[3, 1, 0, 2, 0x11, 3, 0x11, 0, 63, 0]);

    let width = width as usize;
    let height = height as usize;
    let basis = dct_basis();
    let mut predictors = [0; 3];
    let step = if subsampled { 16 } else { 8 };
    let luma_origins = &[(0, 0), (8, 0), (0, 8), (8, 8)][..if subsampled { 4 } else { 1 }];
    let mut writer = EntropyWriter {
        output: &mut output,
        bits: 0,
        count: 0,
    };
    let mut mcu = [[[0.0; 3]; 16]; 16];
    for top in (0..height).step_by(step) {
        for left in (0..width).step_by(step) {
            // Reserve enough for full baseline symbol widths, stuffing and padding.
            reserve(writer.output, (luma_origins.len() + 2) * 512)?;
            for (y, row) in mcu[..step].iter_mut().enumerate() {
                let start = (top + y).min(height - 1) * width;
                for (x, pixel) in row[..step].iter_mut().enumerate() {
                    let at = (start + (left + x).min(width - 1)) * 4;
                    *pixel = pixel_components(&rgba[at..at + 4]);
                }
            }
            for &(x, y) in luma_origins {
                let block = plane_block(&mcu, 0, x, y, false);
                luma.encode(&mut writer, &block, &basis, &mut predictors[0]);
            }
            for (channel, predictor) in predictors.iter_mut().enumerate().skip(1) {
                let block = plane_block(&mcu, channel, 0, 0, subsampled);
                chroma.encode(&mut writer, &block, &basis, predictor);
            }
        }
    }
    writer.finish();
    reserve(&mut output, 2)?;
    output.extend_from_slice(&[0xff, 0xd9]);
    Ok(output)
}
