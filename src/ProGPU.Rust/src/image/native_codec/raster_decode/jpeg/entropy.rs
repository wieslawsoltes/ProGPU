//! Native marker traversal and canonical Huffman scan bits.
use super::{E, be16};

pub(super) const SOI: u8 = 0xd8;
pub(super) const EOI: u8 = 0xd9;
pub(super) const SOS: u8 = 0xda;
pub(super) const DHT: u8 = 0xc4;
pub(super) const DQT: u8 = 0xdb;
pub(super) const DRI: u8 = 0xdd;

const FAST_BITS: u32 = 9;

pub(super) fn next_marker(input: &[u8], at: &mut usize) -> Option<u8> {
    while input.len().saturating_sub(*at) >= 2 {
        if input[*at] != 0xff {
            *at += 1;
            continue;
        }
        let marker = input[*at + 1];
        match marker {
            0 => *at += 2,
            0xff => *at += 1,
            _ => {
                *at += 2;
                return Some(marker);
            }
        }
    }
    None
}

pub(super) fn has_length(marker: u8) -> bool {
    !matches!(marker, SOI | EOI | 0x01 | 0xd0..=0xd7)
}
pub(super) fn is_sof(marker: u8) -> bool {
    matches!(marker, 0xc0..=0xcf) && !matches!(marker, DHT | 0xc8 | 0xcc)
}

pub(super) fn segment(input: &[u8], at: usize) -> Option<(&[u8], usize)> {
    let tail = input.get(at..)?;
    let len = usize::from(be16(tail.get(..2)?, 0));
    if len < 2 {
        return None;
    }
    Some((tail.get(2..len)?, at + len))
}

pub(super) type HuffmanTables = [[Option<Huffman>; 4]; 2];

pub(super) struct Huffman {
    fast: [i16; 1 << FAST_BITS],
    max_code: [i32; 17],
    value_offset: [i32; 17],
    values: [u8; 256],
}
impl Huffman {
    fn new(counts: &[u8], values: &[u8]) -> Result<Self, E> {
        let mut table = Self {
            fast: [-1; 1 << FAST_BITS],
            max_code: [-1; 17],
            value_offset: [0; 17],
            values: [0; 256],
        };
        table
            .values
            .get_mut(..values.len())
            .ok_or(E::InvalidChunk)?
            .copy_from_slice(values);
        let mut code = 0i32;
        let mut offset = 0;
        for (i, &count) in counts.iter().enumerate() {
            let length = i + 1;
            let count = i32::from(count);
            table.value_offset[length] = offset - code;
            if count > 0 {
                if code + count > 1 << length {
                    return Err(E::InvalidChunk);
                }
                if length <= FAST_BITS as usize {
                    let shift = FAST_BITS as usize - length;
                    for entry in 0..count {
                        let first = ((code + entry) as usize) << shift;
                        let symbol = usize::from(table.values[(offset + entry) as usize]);
                        table.fast[first..first + (1 << shift)]
                            .fill(((length << 8) | symbol) as i16);
                    }
                }
                code += count;
                offset += count;
                table.max_code[length] = code - 1;
            }
            code <<= 1;
        }
        Ok(table)
    }
}

/// A short tail after the complete DHT entries is ignored by the native parser.
pub(super) fn parse_huffman(mut payload: &[u8], tables: &mut HuffmanTables) -> Result<(), E> {
    while payload.len() >= 17 {
        let spec = payload[0];
        let counts = &payload[1..17];
        let total: usize = counts.iter().map(|&count| usize::from(count)).sum();
        let data = payload.get(17..17 + total).ok_or(E::InvalidChunk)?;
        let slot = tables
            .get_mut(usize::from(spec >> 4))
            .and_then(|kind| kind.get_mut(usize::from(spec & 15)))
            .ok_or(E::InvalidChunk)?;
        *slot = Some(Huffman::new(counts, data)?);
        payload = &payload[17 + total..];
    }
    Ok(())
}

pub(super) struct BitReader<'a> {
    input: &'a [u8],
    pub(super) at: usize,
    bits: u32,
    count: u32,
}
impl<'a> BitReader<'a> {
    pub(super) fn new(input: &'a [u8], at: usize) -> Self {
        Self {
            input,
            at,
            bits: 0,
            count: 0,
        }
    }

    fn fill(&mut self) {
        while self.count <= 24 {
            let next = match self.input.get(self.at) {
                Some(0xff) if self.input.get(self.at + 1) == Some(&0) => {
                    self.at += 2;
                    0xff
                }
                Some(&value) if value != 0xff => {
                    self.at += 1;
                    u32::from(value)
                }
                // A marker or truncated scan is followed by zero entropy bits.
                _ => 0,
            };
            self.bits |= next << (24 - self.count);
            self.count += 8;
        }
    }

    fn peek(&mut self, count: u32) -> u32 {
        if self.count < count {
            self.fill();
        }
        self.bits >> (32 - count)
    }

    fn drop_bits(&mut self, count: u32) {
        self.bits <<= count;
        self.count -= count;
    }

    pub(super) fn read(&mut self, count: u32) -> u32 {
        if count == 0 {
            return 0;
        }
        let value = self.peek(count);
        self.drop_bits(count);
        value
    }

    pub(super) fn receive_extend(&mut self, count: u32) -> i32 {
        if count == 0 {
            return 0;
        }
        let value = self.read(count) as i32;
        if value < 1 << (count - 1) {
            value - (1 << count) + 1
        } else {
            value
        }
    }

    pub(super) fn decode(&mut self, table: &Huffman) -> Option<u32> {
        let look = self.peek(FAST_BITS) as usize;
        let symbol = table.fast[look];
        if symbol >= 0 {
            self.drop_bits(u32::from(symbol as u16) >> 8);
            return Some(u32::from(symbol as u8));
        }
        let wide = self.peek(16) as i32;
        for length in 1..=16 {
            let code = wide >> (16 - length);
            if table.max_code[length] >= 0 && code <= table.max_code[length] {
                let index = code + table.value_offset[length];
                let &value = table.values.get(index as usize)?;
                self.drop_bits(length as u32);
                return Some(u32::from(value));
            }
        }
        None
    }
}
