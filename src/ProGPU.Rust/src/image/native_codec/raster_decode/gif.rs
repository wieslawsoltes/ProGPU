//! Native GIF first-frame decode with the original tolerant LZW end policy.
use super::{E, le16};

const SCREEN_HEADER: usize = 13;
const MAX_CODES: usize = 4096;

pub(super) struct Screen<'a> {
    pub(super) size: [u32; 2],
    global_palette: &'a [u8],
    blocks: &'a [u8],
}
impl<'a> Screen<'a> {
    pub(super) fn parse(input: &'a [u8]) -> Result<Self, E> {
        let data = input.get(SCREEN_HEADER..).ok_or(E::InvalidChunk)?;
        let (global_palette, blocks) = palette(input[10], data)?;
        Ok(Self {
            size: [u32::from(le16(input, 6)), u32::from(le16(input, 8))],
            global_palette,
            blocks,
        })
    }

    pub(super) fn decode(&self, rgba: &mut [u8]) -> Result<(), E> {
        let mut data = self.blocks;
        let mut transparent = None;
        while let Some((&introducer, rest)) = data.split_first() {
            data = rest;
            match introducer {
                0x3b => return Ok(()),
                0x21 => {
                    let (&kind, rest) = data.split_first().ok_or(E::InvalidChunk)?;
                    if kind == 0xf9 && rest.len() >= 6 && rest[0] == 4 {
                        transparent = (rest[1] & 1 != 0).then_some(rest[4]);
                    }
                    data = skip_sub_blocks(rest)?;
                }
                0x2c => {
                    let frame = data.get(..9).ok_or(E::InvalidChunk)?;
                    let (left, top) = (usize::from(le16(frame, 0)), usize::from(le16(frame, 2)));
                    let (width, height) =
                        (usize::from(le16(frame, 4)), usize::from(le16(frame, 6)));
                    let flags = frame[8];
                    let (local_palette, rest) = palette(flags, &data[9..])?;
                    let colors = if local_palette.is_empty() {
                        self.global_palette
                    } else {
                        local_palette
                    };
                    let (&minimum_code_size, codes) = rest.split_first().ok_or(E::InvalidChunk)?;
                    if colors.is_empty() || width == 0 || height == 0 {
                        return Err(E::InvalidChunk);
                    }
                    if !(1..=11).contains(&minimum_code_size) {
                        return Err(E::InvalidCompressedData);
                    }
                    let mut lzw = Lzw::new(codes, minimum_code_size);
                    let [screen_width, screen_height] = self.size.map(|n| n as usize);
                    let unset = transparent.unwrap_or(0);
                    let visible_width = width.min(screen_width.saturating_sub(left));
                    let passes: &[(usize, usize)] = if flags & 0x40 != 0 {
                        &[(0, 8), (4, 8), (2, 4), (1, 2)]
                    } else {
                        &[(0, 1)]
                    };
                    for y in passes
                        .iter()
                        .flat_map(|&(start, step)| (start..height).step_by(step))
                    {
                        let y = y + top;
                        let visible = if y < screen_height { visible_width } else { 0 };
                        if visible > 0 {
                            let at = (y * screen_width + left) * 4;
                            for pixel in rgba[at..at + visible * 4].chunks_exact_mut(4) {
                                let index = lzw.next().unwrap_or(unset);
                                if transparent == Some(index) {
                                    continue;
                                }
                                let at = usize::from(index) * 3;
                                if let Some(color) = colors.get(at..at + 3) {
                                    pixel[..3].copy_from_slice(color);
                                    pixel[3] = 255;
                                }
                            }
                        }
                        if visible < width {
                            let _ = lzw.nth(width - visible - 1);
                        }
                    }
                    return Ok(());
                }
                _ => return Err(E::InvalidChunk),
            }
        }
        Err(E::InvalidChunk)
    }
}

fn palette(flags: u8, data: &[u8]) -> Result<(&[u8], &[u8]), E> {
    let count = if flags & 0x80 != 0 {
        (2 << (flags & 7)) * 3
    } else {
        0
    };
    data.split_at_checked(count).ok_or(E::InvalidChunk)
}

fn skip_sub_blocks(mut data: &[u8]) -> Result<&[u8], E> {
    while let Some((&count, rest)) = data.split_first() {
        if count == 0 {
            return Ok(rest);
        }
        data = rest.get(usize::from(count)..).ok_or(E::InvalidChunk)?;
    }
    Err(E::InvalidChunk)
}

struct CodeReader<'a> {
    data: &'a [u8],
    left: u8,
    bits: u32,
    count: u8,
}
impl CodeReader<'_> {
    fn read(&mut self, width: u8) -> Option<usize> {
        while self.count < width {
            if self.left == 0 {
                let (&len, rest) = self.data.split_first()?;
                self.data = rest;
                if len == 0 {
                    return None;
                }
                self.left = len;
            }
            let (&byte, rest) = self.data.split_first()?;
            self.bits |= u32::from(byte) << self.count;
            self.data = rest;
            self.left -= 1;
            self.count += 8;
        }
        let code = (self.bits & ((1 << width) - 1)) as usize;
        self.bits >>= width;
        self.count -= width;
        Some(code)
    }
}

struct Lzw<'a> {
    reader: CodeReader<'a>,
    clear: usize,
    width: u8,
    initial_width: u8,
    next_code: usize,
    previous: Option<usize>,
    first: u8,
    ended: bool,
    prefix: [u16; MAX_CODES],
    suffix: [u8; MAX_CODES],
    stack: [u8; MAX_CODES + 1],
    depth: usize,
}
impl<'a> Lzw<'a> {
    fn new(data: &'a [u8], min_size: u8) -> Self {
        let clear = 1 << min_size;
        let mut suffix = [0; MAX_CODES];
        for (code, entry) in suffix[..clear].iter_mut().enumerate() {
            *entry = code as u8;
        }
        Self {
            reader: CodeReader {
                data,
                left: 0,
                bits: 0,
                count: 0,
            },
            clear,
            width: min_size + 1,
            initial_width: min_size + 1,
            next_code: clear + 2,
            previous: None,
            first: 0,
            ended: false,
            prefix: [0; MAX_CODES],
            suffix,
            stack: [0; MAX_CODES + 1],
            depth: 0,
        }
    }

    fn refill(&mut self) -> Option<()> {
        loop {
            let code = self.reader.read(self.width)?;
            if code == self.clear {
                self.width = self.initial_width;
                self.next_code = self.clear + 2;
                self.previous = None;
                continue;
            }
            if code == self.clear + 1 {
                return None;
            }
            let Some(previous) = self.previous else {
                if code >= self.clear {
                    return None;
                }
                self.first = code as u8;
                self.stack[0] = self.first;
                self.depth = 1;
                self.previous = Some(code);
                return Some(());
            };
            let mut depth = 0;
            let mut current = code;
            if code >= self.next_code {
                if code != self.next_code {
                    return None;
                }
                self.stack[depth] = self.first;
                depth += 1;
                current = previous;
            }
            while current >= self.clear {
                if depth == MAX_CODES {
                    return None;
                }
                self.stack[depth] = self.suffix[current];
                depth += 1;
                current = usize::from(self.prefix[current]);
            }
            self.first = self.suffix[current];
            self.stack[depth] = self.first;
            self.depth = depth + 1;
            if self.next_code < MAX_CODES {
                self.prefix[self.next_code] = previous as u16;
                self.suffix[self.next_code] = self.first;
                self.next_code += 1;
                if self.next_code == (1 << self.width) && self.width < 12 {
                    self.width += 1;
                }
            }
            self.previous = Some(code);
            return Some(());
        }
    }
}
impl Iterator for Lzw<'_> {
    type Item = u8;
    fn next(&mut self) -> Option<u8> {
        if self.ended {
            return None;
        }
        if self.depth == 0 && self.refill().is_none() {
            self.ended = true;
            return None;
        }
        self.depth -= 1;
        Some(self.stack[self.depth])
    }
}
