//! Managed straight RGBA8 PSD decoding from the selected encoded bytes.
use super::{EncodedImageError, EncodedRaster, rgba_byte_count, zeros};

#[cfg(test)]
mod tests;

const MAX_DIMENSION: u32 = 1 << 24;

pub(super) fn decode(source: &[u8]) -> Result<EncodedRaster, EncodedImageError> {
    let mut reader = Reader {
        source,
        position: 4,
    };
    if reader.word() != 1 {
        return Err(rejected("unsupported version"));
    }
    reader.skip(6)?;
    let channels = usize::from(reader.word());
    if channels > 16 {
        return Err(rejected("invalid channel count"));
    }
    let height = reader.dword();
    let width = reader.dword();
    if width > MAX_DIMENSION || height > MAX_DIMENSION {
        return Err(rejected("dimensions exceed the decoder limit"));
    }
    let stride = match reader.word() {
        8 => 1,
        16 => 2,
        _ => return Err(rejected("unsupported bit depth")),
    };
    if reader.word() != 3 {
        return Err(rejected("unsupported color mode"));
    }
    // The original MemoryStream seeks over color mode data, image resources,
    // and layer/mask data using each length as a signed relative offset.
    for _ in 0..3 {
        let length = reader.dword() as i32;
        reader.skip(length)?;
    }
    let compression = reader.word();
    if compression > 1 {
        return Err(rejected("unsupported compression"));
    }
    let size = [width, height];
    let count = rgba_byte_count(size).map_err(|_| rejected("invalid pixel count"))?;
    let pixels = count / 4;
    if compression == 1 {
        // The source skips the entire row-length inventory. PackBits runs
        // are bounded by each complete output plane, so they may cross rows.
        reader.skip((height as i32) * channels as i32 * 2)?;
    }
    let mut rgba = zeros(count)?;
    for channel in 0..channels.min(4) {
        let samples = &mut rgba[channel..];
        if compression == 0 {
            let plane = reader.take(pixels * stride);
            for (output, &sample) in samples
                .iter_mut()
                .step_by(4)
                .zip(plane.iter().step_by(stride))
            {
                *output = sample;
            }
        } else {
            // The original compressed route decodes byte samples at either
            // declared precision. Only raw 16-bit input discards low bytes.
            unpack_plane(&mut reader, samples)?;
        }
    }
    if channels < 4 {
        rgba[3..]
            .iter_mut()
            .step_by(4)
            .for_each(|alpha| *alpha = 255);
    } else {
        remove_white_matte(&mut rgba);
    }
    Ok(EncodedRaster { size, rgba })
}

fn unpack_plane(reader: &mut Reader<'_>, output: &mut [u8]) -> Result<(), EncodedImageError> {
    let mut samples = output.iter_mut().step_by(4);
    // Original zero reads at EOF are equivalent to the initialized output
    // tail. An explicit control byte must still fit the remaining plane.
    while samples.len() != 0 && reader.position < reader.source.len() {
        let control = reader.byte();
        if control == 128 {
            continue;
        }
        let repeat = control > 128;
        let len = if repeat {
            257 - usize::from(control)
        } else {
            usize::from(control) + 1
        };
        if len > samples.len() {
            return Err(rejected("PackBits run exceeds its plane"));
        }
        let run = samples.by_ref().take(len);
        if repeat {
            let sample = reader.byte();
            run.for_each(|output| *output = sample);
        } else {
            for (output, &sample) in run.zip(reader.take(len)) {
                *output = sample;
            }
        }
    }
    Ok(())
}

fn remove_white_matte(rgba: &mut [u8]) {
    for pixel in rgba.chunks_exact_mut(4) {
        if matches!(pixel[3], 0 | 255) {
            continue;
        }
        let alpha = f32::from(pixel[3]) / 255.0;
        let reciprocal = 1.0 / alpha;
        let white = 255.0 * (1.0 - reciprocal);
        for component in &mut pixel[..3] {
            // The pinned managed cast narrows a truncated signed integer.
            *component = (f32::from(*component) * reciprocal + white) as i32 as u8;
        }
    }
}

struct Reader<'a> {
    source: &'a [u8],
    position: usize,
}

impl<'a> Reader<'a> {
    fn take(&mut self, length: usize) -> &'a [u8] {
        let Some(tail) = self.source.get(self.position..) else {
            return &[];
        };
        let bytes = &tail[..tail.len().min(length)];
        self.position += bytes.len();
        bytes
    }

    fn byte(&mut self) -> u8 {
        let Some(&value) = self.source.get(self.position) else {
            return 0;
        };
        self.position += 1;
        value
    }

    fn word(&mut self) -> u16 {
        u16::from_be_bytes([self.byte(), self.byte()])
    }

    fn dword(&mut self) -> u32 {
        u32::from_be_bytes([self.byte(), self.byte(), self.byte(), self.byte()])
    }

    fn skip(&mut self, count: i32) -> Result<(), EncodedImageError> {
        self.position = self
            .position
            .checked_add_signed(count as isize)
            .filter(|&position| position <= i32::MAX as usize)
            .ok_or_else(|| rejected("invalid section offset"))?;
        Ok(())
    }
}

fn rejected(reason: &str) -> EncodedImageError {
    EncodedImageError::Raster(format!("PSD {reason}"))
}
