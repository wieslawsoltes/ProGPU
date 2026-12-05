//! Native BMP core and Windows headers, fields, row layouts and RLE.
use super::{E, le16, le32};

const FILE_HEADER: usize = 14;

#[derive(Clone, Copy, PartialEq, Eq)]
enum Compression {
    Rgb,
    Rle8,
    Rle4,
    Fields,
    AlphaFields,
}

#[derive(Clone, Copy, Default)]
struct ChannelMask {
    mask: u32,
    shift: u32,
    maximum: u32,
}
impl ChannelMask {
    fn new(mask: u32) -> Self {
        if mask == 0 {
            return Self::default();
        }
        let shift = mask.trailing_zeros();
        Self {
            mask,
            shift,
            maximum: mask >> shift,
        }
    }

    fn component(self, pixel: u32, absent: u8) -> u8 {
        if self.maximum == 0 {
            return absent;
        }
        let value = u64::from((pixel & self.mask) >> self.shift);
        ((value * 255 + u64::from(self.maximum / 2)) / u64::from(self.maximum)) as u8
    }
}

pub(super) struct Header<'a> {
    pub(super) size: [u32; 2],
    top_down: bool,
    bits: u16,
    compression: Compression,
    stream: &'a [u8],
    palette: &'a [u8],
    entry_bytes: usize,
    masks: [ChannelMask; 4],
}
impl<'a> Header<'a> {
    pub(super) fn parse(input: &'a [u8]) -> Result<Self, E> {
        if input.len() < FILE_HEADER + 12 {
            return Err(E::InvalidChunk);
        }
        if !input.starts_with(b"BM") {
            return Err(E::InvalidSignature);
        }
        let pixel_offset = le32(input, 10) as usize;
        let info = le32(input, FILE_HEADER) as usize;
        if info > input.len() - FILE_HEADER {
            return Err(E::InvalidChunk);
        }
        let (width, height, bits, compression, used, entry_bytes) = if info == 12 {
            if le16(input, 22) != 1 {
                return Err(E::InvalidChunk);
            }
            (
                u32::from(le16(input, 18)),
                i32::from(le16(input, 20)),
                le16(input, 24),
                Compression::Rgb,
                0,
                3,
            )
        } else if info >= 40 {
            let width = le32(input, 18) as i32;
            let height = le32(input, 22) as i32;
            if width <= 0 || le16(input, 26) != 1 || height == 0 || height == i32::MIN {
                return Err(E::InvalidChunk);
            }
            let compression = match le32(input, 30) {
                0 => Compression::Rgb,
                1 => Compression::Rle8,
                2 => Compression::Rle4,
                3 => Compression::Fields,
                6 => Compression::AlphaFields,
                _ => return Err(E::UnsupportedFormat),
            };
            (
                width as u32,
                height,
                le16(input, 28),
                compression,
                le32(input, 46),
                4,
            )
        } else {
            return Err(E::UnsupportedFormat);
        };
        if height == 0 {
            return Err(E::InvalidChunk);
        }
        let top_down = height < 0;
        let height = height.unsigned_abs();
        let valid = match compression {
            Compression::Rgb => matches!(bits, 1 | 4 | 8 | 16 | 24 | 32),
            Compression::Rle8 => bits == 8 && !top_down,
            Compression::Rle4 => bits == 4 && !top_down,
            Compression::Fields | Compression::AlphaFields => matches!(bits, 16 | 32),
        };
        if !valid {
            return Err(E::UnsupportedFormat);
        }

        let mut after_info = FILE_HEADER + info;
        let masks = if matches!(compression, Compression::Fields | Compression::AlphaFields) {
            let fields = if compression == Compression::AlphaFields {
                4
            } else {
                3
            };
            let mask_start = FILE_HEADER + 40;
            if info == 40 {
                after_info += fields * 4;
            } else if info < 40 + fields * 4 {
                return Err(E::InvalidChunk);
            }
            if input.len() < mask_start + fields * 4 {
                return Err(E::InvalidChunk);
            }
            [
                le32(input, mask_start),
                le32(input, mask_start + 4),
                le32(input, mask_start + 8),
                if fields == 4 || info >= 56 {
                    le32(input, mask_start + 12)
                } else {
                    0
                },
            ]
        } else if bits == 16 {
            [0x7c00, 0x03e0, 0x001f, 0]
        } else {
            [0x00ff0000, 0x0000ff00, 0x000000ff, 0]
        };
        let palette = if bits <= 8 {
            let maximum = 1u32 << bits;
            let entries = if used == 0 {
                maximum
            } else {
                used.min(maximum)
            } as usize;
            input
                .get(after_info..after_info + entries * entry_bytes)
                .ok_or(E::InvalidChunk)?
        } else {
            &[]
        };
        let stream = input
            .get(pixel_offset..)
            .filter(|stream| pixel_offset > 0 && !stream.is_empty())
            .ok_or(E::InvalidChunk)?;
        Ok(Self {
            size: [width, height],
            top_down,
            bits,
            compression,
            stream,
            palette,
            entry_bytes,
            masks: masks.map(ChannelMask::new),
        })
    }

    fn color(&self, index: u8) -> [u8; 4] {
        let start = usize::from(index) * self.entry_bytes;
        self.palette
            .get(start..start + 3)
            .map_or([0, 0, 0, 255], |c| [c[2], c[1], c[0], 255])
    }

    fn channel_color(&self, value: u32) -> [u8; 4] {
        std::array::from_fn(|i| self.masks[i].component(value, if i == 3 { 255 } else { 0 }))
    }

    pub(super) fn decode(&self, rgba: &mut [u8]) -> Result<(), E> {
        if matches!(self.compression, Compression::Rle8 | Compression::Rle4) {
            return self.decode_rle(rgba);
        }
        let [width, height] = self.size.map(|n| n as usize);
        let stride = (width as u64 * u64::from(self.bits)).div_ceil(32) * 4;
        let needed = stride * height as u64;
        if needed > self.stream.len() as u64 {
            return Err(E::InvalidCompressedData);
        }
        let stride = stride as usize;
        for (file_row, data) in self.stream[..needed as usize]
            .chunks_exact(stride)
            .enumerate()
        {
            let y = if self.top_down {
                file_row
            } else {
                height - 1 - file_row
            };
            let row = &mut rgba[y * width * 4..(y + 1) * width * 4];
            for (x, pixel) in row.chunks_exact_mut(4).enumerate() {
                let color = match self.bits {
                    1 => self.color((data[x / 8] >> (7 - (x & 7))) & 1),
                    4 => self.color(nibble(data[x / 2], x)),
                    8 => self.color(data[x]),
                    16 => self.channel_color(u32::from(le16(data, x * 2))),
                    24 => {
                        let p = x * 3;
                        [data[p + 2], data[p + 1], data[p], 255]
                    }
                    32 => self.channel_color(le32(data, x * 4)),
                    _ => unreachable!("admitted BMP pixel width"),
                };
                pixel.copy_from_slice(&color);
            }
        }
        Ok(())
    }

    fn decode_rle(&self, rgba: &mut [u8]) -> Result<(), E> {
        let [width, height] = self.size;
        let four = self.compression == Compression::Rle4;
        let mut at = 0;
        let mut x = 0u32;
        let mut y = 0u32;
        let mut write_run = |x: &mut u32, y: u32, length: usize, color: &dyn Fn(usize) -> u8| {
            for i in 0..length {
                if *x < width && y < height {
                    let p = ((height - 1 - y) as usize * width as usize + *x as usize) * 4;
                    rgba[p..p + 4].copy_from_slice(&self.color(color(i)));
                }
                *x = x.wrapping_add(1);
            }
        };
        while self.stream.len().saturating_sub(at) >= 2 {
            let count = usize::from(self.stream[at]);
            let value = self.stream[at + 1];
            at += 2;
            if count > 0 {
                write_run(&mut x, y, count, &|i| {
                    if four { nibble(value, i) } else { value }
                });
                continue;
            }
            match value {
                0 => {
                    x = 0;
                    y = y.wrapping_add(1);
                }
                1 => break,
                2 => {
                    let Some(delta) = self.stream.get(at..at + 2) else {
                        break;
                    };
                    x = x.wrapping_add(u32::from(delta[0]));
                    y = y.wrapping_add(u32::from(delta[1]));
                    at += 2;
                }
                _ => {
                    let count = usize::from(value);
                    let bytes = if four { count.div_ceil(2) } else { count };
                    let values = self
                        .stream
                        .get(at..at + bytes)
                        .ok_or(E::InvalidCompressedData)?;
                    write_run(&mut x, y, count, &|i| {
                        if four {
                            nibble(values[i / 2], i)
                        } else {
                            values[i]
                        }
                    });
                    at += bytes + (bytes & 1);
                }
            }
        }
        // The native route admits a missing end marker and a trailing short delta.
        Ok(())
    }
}

fn nibble(byte: u8, at: usize) -> u8 {
    if at & 1 == 0 { byte >> 4 } else { byte & 15 }
}
