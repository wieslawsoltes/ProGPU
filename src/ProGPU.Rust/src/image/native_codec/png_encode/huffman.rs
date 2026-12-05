//! Original canonical deflate code construction and block encoding.
use super::{E, reserve};
use std::{cmp::Reverse, collections::BinaryHeap};

const LITERAL_CODES: usize = 286;
const DISTANCE_CODES: usize = 30;
const END_OF_BLOCK: usize = 256;
const LENGTH_BASE: [u16; 29] = [
    3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131,
    163, 195, 227, 258,
];
const LENGTH_EXTRA: [u8; 29] = [
    0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0,
];
const DISTANCE_BASE: [u16; DISTANCE_CODES] = [
    1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537,
    2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577,
];
const DISTANCE_EXTRA: [u8; DISTANCE_CODES] = [
    0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13,
    13,
];
const CODE_ORDER: [usize; 19] = [
    16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15,
];

pub(super) enum Token {
    Literal(u8),
    Match { length: u16, distance: u16 },
}

pub(super) struct BitWriter<'a> {
    output: &'a mut Vec<u8>,
    bits: u64,
    count: u8,
}
impl<'a> BitWriter<'a> {
    pub(super) fn new(output: &'a mut Vec<u8>) -> Self {
        Self {
            output,
            bits: 0,
            count: 0,
        }
    }

    fn reserve_bits(&mut self, bits: u64) -> Result<(), E> {
        let bytes = usize::try_from((bits + u64::from(self.count)).div_ceil(8))
            .map_err(|_| E::OutOfMemory)?;
        reserve(self.output, bytes)
    }

    fn put(&mut self, value: u32, count: u8) {
        self.bits |= u64::from(value) << self.count;
        self.count += count;
        while self.count >= 8 {
            self.output.push(self.bits as u8);
            self.bits >>= 8;
            self.count -= 8;
        }
    }

    pub(super) fn align(&mut self) {
        if self.count > 0 {
            self.output.push(self.bits as u8);
            self.bits = 0;
            self.count = 0;
        }
    }
}

fn assign_codes<const N: usize>(lengths: &[u8; N]) -> [u16; N] {
    let mut count = [0; 16];
    for &length in lengths {
        count[usize::from(length)] += 1;
    }
    count[0] = 0;
    let mut next = [0u32; 16];
    for width in 1..16 {
        next[width] = (next[width - 1] + count[width - 1]) << 1;
    }
    std::array::from_fn(|symbol| {
        let length = usize::from(lengths[symbol]);
        if length == 0 {
            return 0;
        }
        let code = next[length];
        next[length] += 1;
        (code.reverse_bits() >> (32 - length)) as u16
    })
}

fn build_lengths<const N: usize>(frequencies: &[u32; N], limit: u8) -> Result<[u8; N], E> {
    let mut lengths = [0; N];
    let mut symbols = [0; N];
    let mut leaves = 0;
    for (symbol, &frequency) in frequencies.iter().enumerate() {
        if frequency != 0 {
            symbols[leaves] = symbol;
            leaves += 1;
        }
    }
    let symbols = &symbols[..leaves];
    if leaves == 0 {
        return Ok(lengths);
    }
    if leaves == 1 {
        lengths[symbols[0]] = 1;
        return Ok(lengths);
    }

    let mut children = Vec::new();
    reserve(&mut children, leaves * 2 - 1)?;
    children.resize(leaves, None);
    let mut heap = BinaryHeap::new();
    heap.try_reserve_exact(leaves).map_err(|_| E::OutOfMemory)?;
    for (index, &symbol) in symbols.iter().enumerate() {
        heap.push(Reverse((u64::from(frequencies[symbol]), index)));
    }
    while heap.len() > 1 {
        let Reverse((weight_a, a)) = heap.pop().expect("two nodes remain");
        let Reverse((weight_b, b)) = heap.pop().expect("one node remains");
        heap.push(Reverse((weight_a + weight_b, children.len())));
        children.push(Some([a, b]));
    }

    let mut depths = [0u8; N];
    let mut stack = Vec::new();
    reserve(&mut stack, leaves)?;
    stack.push((heap.pop().expect("one root remains").0.1, 0usize));
    while let Some((index, depth)) = stack.pop() {
        if let Some([a, b]) = children[index] {
            stack.push((a, depth + 1));
            stack.push((b, depth + 1));
        } else {
            depths[index] = depth.min(usize::from(limit)) as u8;
        }
    }

    // Original repair order: cheapest symbol first, lower symbol wins a tie.
    let mut order: [usize; N] = std::array::from_fn(|index| index);
    let order = &mut order[..leaves];
    order.sort_unstable_by_key(|&index| {
        let symbol = symbols[index];
        (frequencies[symbol], symbol)
    });
    let full = 1u32 << limit;
    let mut kraft: u32 = depths[..leaves].iter().map(|&depth| full >> depth).sum();
    let mut at = 0;
    while kraft > full {
        let depth = &mut depths[order[at]];
        if *depth < limit {
            kraft -= full >> (*depth + 1);
            *depth += 1;
        }
        at = (at + 1) % leaves;
    }
    for &leaf in order.iter().rev() {
        let depth = &mut depths[leaf];
        while *depth > 1 && kraft + (full >> *depth) <= full {
            kraft += full >> *depth;
            *depth -= 1;
        }
    }
    for (index, &symbol) in symbols.iter().enumerate() {
        lengths[symbol] = depths[index];
    }
    Ok(lengths)
}

#[derive(Clone, Copy)]
struct Run {
    symbol: u8,
    extra: u8,
}
impl Run {
    fn bits(self) -> u8 {
        match self.symbol {
            16 => 2,
            17 => 3,
            18 => 7,
            _ => 0,
        }
    }
}
fn encode_lengths(lengths: &[u8]) -> Result<Vec<Run>, E> {
    let mut runs = Vec::new();
    reserve(&mut runs, lengths.len())?;
    let mut at = 0;
    while at < lengths.len() {
        let value = lengths[at];
        let mut run = 1;
        while at + run < lengths.len() && lengths[at + run] == value {
            run += 1;
        }
        at += run;
        if value == 0 {
            while run >= 11 {
                let take = run.min(138);
                runs.push(Run {
                    symbol: 18,
                    extra: (take - 11) as u8,
                });
                run -= take;
            }
            if run >= 3 {
                runs.push(Run {
                    symbol: 17,
                    extra: (run - 3) as u8,
                });
                run = 0;
            }
        } else {
            runs.push(Run {
                symbol: value,
                extra: 0,
            });
            run -= 1;
            while run >= 3 {
                let take = run.min(6);
                runs.push(Run {
                    symbol: 16,
                    extra: (take - 3) as u8,
                });
                run -= take;
            }
        }
        for _ in 0..run {
            runs.push(Run {
                symbol: value,
                extra: 0,
            });
        }
    }
    Ok(runs)
}

fn length_symbol(length: u16) -> usize {
    LENGTH_BASE.partition_point(|&base| base <= length) - 1
}
fn distance_symbol(distance: u16) -> usize {
    DISTANCE_BASE.partition_point(|&base| base <= distance) - 1
}

fn write_tokens<const N: usize>(
    bits: &mut BitWriter<'_>,
    tokens: &[Token],
    literal_lengths: &[u8; N],
    distance_lengths: &[u8; DISTANCE_CODES],
) {
    let literals = assign_codes(literal_lengths);
    let distances = assign_codes(distance_lengths);
    for token in tokens {
        match *token {
            Token::Literal(value) => {
                let at = usize::from(value);
                bits.put(u32::from(literals[at]), literal_lengths[at]);
            }
            Token::Match { length, distance } => {
                let l = length_symbol(length);
                let d = distance_symbol(distance);
                bits.put(u32::from(literals[257 + l]), literal_lengths[257 + l]);
                bits.put(u32::from(length - LENGTH_BASE[l]), LENGTH_EXTRA[l]);
                bits.put(u32::from(distances[d]), distance_lengths[d]);
                bits.put(u32::from(distance - DISTANCE_BASE[d]), DISTANCE_EXTRA[d]);
            }
        }
    }
    bits.put(
        u32::from(literals[END_OF_BLOCK]),
        literal_lengths[END_OF_BLOCK],
    );
}

pub(super) fn write_stored(bits: &mut BitWriter<'_>, raw: &[u8], last: bool) -> Result<(), E> {
    let blocks = raw.len().div_ceil(65535).max(1);
    reserve(
        bits.output,
        raw.len()
            .checked_add(blocks * 5 + 1)
            .ok_or(E::OutOfMemory)?,
    )?;
    let mut at = 0;
    loop {
        let size = (raw.len() - at).min(65535);
        let end = at + size;
        bits.put(u32::from(last && end == raw.len()), 3);
        bits.align();
        let size = size as u16;
        bits.output.extend_from_slice(&size.to_le_bytes());
        bits.output.extend_from_slice(&(!size).to_le_bytes());
        bits.output.extend_from_slice(&raw[at..end]);
        if end == raw.len() {
            return Ok(());
        }
        at = end;
    }
}

pub(super) fn write_block(
    bits: &mut BitWriter<'_>,
    tokens: &[Token],
    raw: &[u8],
    last: bool,
) -> Result<(), E> {
    let mut literal_count = [0; LITERAL_CODES];
    let mut distance_count = [0; DISTANCE_CODES];
    let mut extra_bits = 0u64;
    for token in tokens {
        match *token {
            Token::Literal(value) => literal_count[usize::from(value)] += 1,
            Token::Match { length, distance } => {
                let l = length_symbol(length);
                let d = distance_symbol(distance);
                literal_count[257 + l] += 1;
                distance_count[d] += 1;
                extra_bits += u64::from(LENGTH_EXTRA[l] + DISTANCE_EXTRA[d]);
            }
        }
    }
    literal_count[END_OF_BLOCK] = 1;
    let literal_lengths = build_lengths(&literal_count, 15)?;
    let distance_lengths = build_lengths(&distance_count, 15)?;
    let literal_used = literal_lengths
        .iter()
        .rposition(|&n| n != 0)
        .map_or(257, |n| n + 1)
        .max(257);
    let distance_used = distance_lengths
        .iter()
        .rposition(|&n| n != 0)
        .map_or(1, |n| n + 1);
    let mut joined = [0; LITERAL_CODES + DISTANCE_CODES];
    joined[..literal_used].copy_from_slice(&literal_lengths[..literal_used]);
    joined[literal_used..literal_used + distance_used]
        .copy_from_slice(&distance_lengths[..distance_used]);
    let runs = encode_lengths(&joined[..literal_used + distance_used])?;
    let mut code_count = [0; CODE_ORDER.len()];
    for run in &runs {
        code_count[usize::from(run.symbol)] += 1;
    }
    let code_lengths = build_lengths(&code_count, 7)?;
    let code_used = CODE_ORDER
        .iter()
        .rposition(|&n| code_lengths[n] != 0)
        .map_or(4, |n| n + 1)
        .max(4);

    let mut dynamic_bits = 14 + (code_used as u64) * 3 + extra_bits;
    for run in &runs {
        dynamic_bits += u64::from(code_lengths[usize::from(run.symbol)] + run.bits());
    }
    let fixed_literal: [u8; 288] = std::array::from_fn(|symbol| match symbol {
        0..144 => 8,
        144..256 => 9,
        256..280 => 7,
        _ => 8,
    });
    let mut fixed_bits = extra_bits;
    for symbol in 0..LITERAL_CODES {
        dynamic_bits += u64::from(literal_count[symbol]) * u64::from(literal_lengths[symbol]);
        fixed_bits += u64::from(literal_count[symbol]) * u64::from(fixed_literal[symbol]);
    }
    for symbol in 0..DISTANCE_CODES {
        dynamic_bits += u64::from(distance_count[symbol]) * u64::from(distance_lengths[symbol]);
        fixed_bits += u64::from(distance_count[symbol]) * 5;
    }
    // Preserve the original estimate, including its extra block on exact multiples.
    let stored_bits = raw.len() as u64 * 8 + (raw.len() as u64 / 65535 + 1) * 40;
    if stored_bits <= dynamic_bits && stored_bits <= fixed_bits {
        return write_stored(bits, raw, last);
    }
    let final_bit = u32::from(last);
    if fixed_bits <= dynamic_bits {
        bits.reserve_bits(fixed_bits + 3)?;
        bits.put(final_bit | 2, 3);
        write_tokens(bits, tokens, &fixed_literal, &[5; DISTANCE_CODES]);
        return Ok(());
    }

    bits.reserve_bits(dynamic_bits + 3)?;
    bits.put(final_bit | 4, 3);
    bits.put((literal_used - 257) as u32, 5);
    bits.put((distance_used - 1) as u32, 5);
    bits.put((code_used - 4) as u32, 4);
    for &symbol in &CODE_ORDER[..code_used] {
        bits.put(u32::from(code_lengths[symbol]), 3);
    }
    let codes = assign_codes(&code_lengths);
    for run in runs {
        let symbol = usize::from(run.symbol);
        bits.put(u32::from(codes[symbol]), code_lengths[symbol]);
        bits.put(u32::from(run.extra), run.bits());
    }
    write_tokens(bits, tokens, &literal_lengths, &distance_lengths);
    Ok(())
}
