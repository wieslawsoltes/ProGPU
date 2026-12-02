//! Native PNG row filtering, block selection and chunk publication.
use super::{E, filled, raster_bytes, reserve};
use crate::image::png::{adler32, crc32, paeth};

mod huffman;
use huffman::{BitWriter, Token, write_block, write_stored};

/// Original native PNG match-search policy.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum PngCompression {
    /// Unfiltered rows in stored deflate blocks.
    None = 0,
    /// Short match chains with eager matching.
    Fastest = 1,
    /// Default match-chain effort with lazy matching.
    #[default]
    Optimal = 2,
    /// Longest match-chain search with lazy matching.
    Smallest = 3,
}

const WINDOW_LEN: usize = 32768;
const MIN_MATCH: usize = 3;
const MAX_MATCH: usize = 258;
const BLOCK_SYMBOLS: usize = 1 << 16;
const NO_POSITION: u32 = u32::MAX;

struct MatchSearch<'a> {
    input: &'a [u8],
    head: Vec<u32>,
    previous: Vec<u32>,
    chain: usize,
    good_len: usize,
    lazy: bool,
}
impl<'a> MatchSearch<'a> {
    fn new(input: &'a [u8], level: PngCompression) -> Result<Self, E> {
        let (chain, good_len, lazy) = match level {
            PngCompression::Fastest => (8, 16, false),
            PngCompression::Smallest => (1024, 258, true),
            _ => (128, 64, true),
        };
        Ok(Self {
            input,
            head: filled(1 << 15, NO_POSITION)?,
            previous: filled(WINDOW_LEN, NO_POSITION)?,
            chain,
            good_len,
            lazy,
        })
    }

    fn hash(&self, at: usize) -> usize {
        let a = u32::from(self.input[at]);
        let b = u32::from(self.input[at + 1]);
        let c = u32::from(self.input[at + 2]);
        (((a << 16) | (b << 8) | c).wrapping_mul(2654435761) >> 17) as usize
    }

    fn insert(&mut self, at: usize) {
        if self.input.len() - at >= MIN_MATCH {
            let hash = self.hash(at);
            self.previous[at & (WINDOW_LEN - 1)] = self.head[hash];
            self.head[hash] = at as u32;
        }
    }

    fn longest(&self, at: usize) -> (usize, usize) {
        if self.input.len() - at < MIN_MATCH {
            return (0, 0);
        }
        let limit = MAX_MATCH.min(self.input.len() - at);
        let mut best = 0;
        let mut distance = 0;
        let mut candidate = self.head[self.hash(at)];
        for _ in 0..self.chain {
            if candidate == NO_POSITION {
                break;
            }
            let from = candidate as usize;
            if from >= at || at - from >= WINDOW_LEN {
                break;
            }
            let mut length = 0;
            while length < limit && self.input[from + length] == self.input[at + length] {
                length += 1;
            }
            if length > best {
                best = length;
                distance = at - from;
                if length >= self.good_len || length == limit {
                    break;
                }
            }
            candidate = self.previous[from & (WINDOW_LEN - 1)];
        }
        if best >= MIN_MATCH {
            (best, distance)
        } else {
            (0, 0)
        }
    }
}

fn deflate(input: &[u8], level: PngCompression, output: &mut Vec<u8>) -> Result<(), E> {
    let mut bits = BitWriter::new(output);
    if level == PngCompression::None || input.is_empty() {
        write_stored(&mut bits, input, true)?;
        bits.align();
        return Ok(());
    }

    let mut search = MatchSearch::new(input, level)?;
    let mut tokens = Vec::new();
    reserve(&mut tokens, BLOCK_SYMBOLS)?;
    let mut block_start = 0;
    let mut at = 0;
    while at < input.len() {
        let (length, distance) = search.longest(at);
        let mut inserted_first = false;
        let skip_match =
            if length > 0 && search.lazy && length < search.good_len && at + 1 < input.len() {
                search.insert(at);
                inserted_first = true;
                search.longest(at + 1).0 > length
            } else {
                false
            };
        if length == 0 || skip_match {
            if !inserted_first {
                search.insert(at);
            }
            tokens.push(Token::Literal(input[at]));
            at += 1;
        } else {
            for step in usize::from(inserted_first)..length {
                search.insert(at + step);
            }
            tokens.push(Token::Match {
                length: length as u16,
                distance: distance as u16,
            });
            at += length;
        }
        if tokens.len() == BLOCK_SYMBOLS - 1 {
            write_block(
                &mut bits,
                &tokens,
                &input[block_start..at],
                at == input.len(),
            )?;
            tokens.clear();
            block_start = at;
        }
    }
    if !tokens.is_empty() || block_start == 0 {
        write_block(&mut bits, &tokens, &input[block_start..at], true)?;
    }
    bits.align();
    Ok(())
}

fn filter_rows(
    rgba: &[u8],
    row_bytes: usize,
    height: usize,
    compression: PngCompression,
) -> Result<Vec<u8>, E> {
    let filtered_bytes = (row_bytes + 1).checked_mul(height).ok_or(E::OutOfMemory)?;
    let mut filtered = filled(filtered_bytes, 0)?;
    if compression == PngCompression::None {
        for (row, target) in rgba
            .chunks_exact(row_bytes)
            .zip(filtered.chunks_exact_mut(row_bytes + 1))
        {
            target[1..].copy_from_slice(row);
        }
        return Ok(filtered);
    }

    // One scratch row suffices. Store each new winner in its final location,
    // preserving the source's tie rule (first filter wins).
    let mut residuals = filled(row_bytes, 0)?;
    for (y, (row, target)) in rgba
        .chunks_exact(row_bytes)
        .zip(filtered.chunks_exact_mut(row_bytes + 1))
        .enumerate()
    {
        let above = (y > 0).then(|| &rgba[(y - 1) * row_bytes..y * row_bytes]);
        let mut best_sum = u64::MAX;
        for kind in 0..=4 {
            let mut sum = 0u64;
            for (at, (value, residual)) in row.iter().zip(&mut residuals).enumerate() {
                let left = if at >= 4 { row[at - 4] } else { 0 };
                let up = above.map_or(0, |row| row[at]);
                let corner = if at >= 4 {
                    above.map_or(0, |row| row[at - 4])
                } else {
                    0
                };
                let prediction = match kind {
                    1 => left,
                    2 => up,
                    3 => ((u16::from(left) + u16::from(up)) / 2) as u8,
                    4 => paeth(left, up, corner),
                    _ => 0,
                };
                *residual = value.wrapping_sub(prediction);
                sum += u64::from((*residual as i8).unsigned_abs());
            }
            if sum < best_sum {
                best_sum = sum;
                target[0] = kind;
                target[1..].copy_from_slice(&residuals);
            }
        }
    }
    Ok(filtered)
}

fn put_chunk(output: &mut Vec<u8>, kind: &[u8; 4], bytes: &[u8]) -> Result<(), E> {
    let len = u32::try_from(bytes.len()).map_err(|_| E::OutOfMemory)?;
    reserve(output, bytes.len().checked_add(12).ok_or(E::OutOfMemory)?)?;
    output.extend_from_slice(&len.to_be_bytes());
    output.extend_from_slice(kind);
    output.extend_from_slice(bytes);
    let crc = !crc32(crc32(u32::MAX, kind), bytes);
    output.extend_from_slice(&crc.to_be_bytes());
    Ok(())
}

/// Encode tightly packed straight-alpha RGBA8 using the native PNG writer.
///
/// Input after the admitted extent is ignored. Every row uses the first of
/// equally scored filters. Deflate retains the original match-chain effort,
/// lazy selection, and cheapest stored/fixed/dynamic block policy.
pub fn encode_png_rgba(
    rgba: &[u8],
    width: u32,
    height: u32,
    compression: PngCompression,
) -> Result<Vec<u8>, E> {
    let bytes = raster_bytes(width, height).ok_or(E::InvalidArgument)?;
    let rgba = rgba.get(..bytes).ok_or(E::InvalidArgument)?;
    let filtered = filter_rows(rgba, width as usize * 4, height as usize, compression)?;
    let mut stream = Vec::new();
    reserve(&mut stream, filtered.len() / 2 + 64)?;
    stream.extend_from_slice(&[
        0x78,
        if compression == PngCompression::None {
            1
        } else {
            0x9c
        },
    ]);
    deflate(&filtered, compression, &mut stream)?;
    reserve(&mut stream, 4)?;
    stream.extend_from_slice(&adler32(&filtered).to_be_bytes());

    let mut output = Vec::new();
    reserve(
        &mut output,
        stream.len().checked_add(57).ok_or(E::OutOfMemory)?,
    )?;
    output.extend_from_slice(b"\x89PNG\r\n\x1a\n");
    let mut header = [0; 13];
    header[..4].copy_from_slice(&width.to_be_bytes());
    header[4..8].copy_from_slice(&height.to_be_bytes());
    header[8..].copy_from_slice(&[8, 6, 0, 0, 0]);
    put_chunk(&mut output, b"IHDR", &header)?;
    put_chunk(&mut output, b"IDAT", &stream)?;
    put_chunk(&mut output, b"IEND", &[])?;
    Ok(output)
}
