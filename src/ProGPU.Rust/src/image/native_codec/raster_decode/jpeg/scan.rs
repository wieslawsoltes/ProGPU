//! Native sequential and progressive scans over the actual coefficient blocks.
use super::{
    E, Frame, ZIGZAG,
    entropy::{BitReader, Huffman, HuffmanTables, next_marker},
};

pub(super) struct Scan {
    parts: [usize; 4],
    count: usize,
    spectral_start: usize,
    spectral_end: usize,
    approx_high: u8,
    approx_low: u8,
    end_of_band: u32,
}
impl Scan {
    pub(super) fn parse(
        payload: &[u8],
        image: &mut Frame,
        tables: &HuffmanTables,
    ) -> Result<Self, E> {
        let count = usize::from(*payload.first().ok_or(E::InvalidChunk)?);
        if count == 0 || count > image.header.count || payload.len() < 1 + count * 2 + 3 {
            return Err(E::InvalidChunk);
        }
        let mut parts = [0; 4];
        for (index, selected) in parts[..count].iter_mut().enumerate() {
            let id = payload[1 + index * 2];
            let spec = payload[2 + index * 2];
            let dc = usize::from(spec >> 4);
            let ac = usize::from(spec & 15);
            *selected = image.header.components[..image.header.count]
                .iter()
                .position(|part| part.id == id)
                .ok_or(E::InvalidChunk)?;
            if dc > 3 || ac > 3 {
                return Err(E::InvalidChunk);
            }
            // Duplicate IDs refer to the same part and leave its last selector.
            image.parts[*selected].dc = dc;
            image.parts[*selected].ac = ac;
        }
        let tail = 1 + count * 2;
        let mut scan = Self {
            parts,
            count,
            spectral_start: usize::from(payload[tail]),
            spectral_end: usize::from(payload[tail + 1]),
            approx_high: payload[tail + 2] >> 4,
            approx_low: payload[tail + 2] & 15,
            end_of_band: 0,
        };
        if image.header.progressive {
            if scan.spectral_end > 63
                || scan.spectral_start > scan.spectral_end
                || scan.approx_low > 13
                || scan.spectral_start == 0 && scan.spectral_end != 0
                || scan.spectral_start != 0 && count != 1
            {
                return Err(E::InvalidChunk);
            }
        } else {
            scan.spectral_start = 0;
            scan.spectral_end = 63;
            scan.approx_high = 0;
            scan.approx_low = 0;
        }
        let need_dc =
            !image.header.progressive || scan.spectral_start == 0 && scan.approx_high == 0;
        let need_ac = !image.header.progressive || scan.spectral_start != 0;
        for &part in &parts[..count] {
            let part = &image.parts[part];
            if need_dc && tables[0][part.dc].is_none() || need_ac && tables[1][part.ac].is_none() {
                return Err(E::InvalidChunk);
            }
        }
        Ok(scan)
    }

    fn reset(&mut self, image: &mut Frame) {
        for &index in &self.parts[..self.count] {
            image.parts[index].predictor = 0;
        }
        self.end_of_band = 0;
    }

    pub(super) fn decode(
        &mut self,
        input: &[u8],
        start: usize,
        image: &mut Frame,
        tables: &HuffmanTables,
        restart_interval: usize,
    ) -> usize {
        let mut bits = BitReader::new(input, start);
        self.reset(image);
        let single = self.count == 1;
        let first = &image.header.components[self.parts[0]];
        let [wide, high] = if single {
            first.sample_size.map(|size| size.div_ceil(8))
        } else {
            image.header.mcus
        };
        let mut until_restart = restart_interval;
        for y in 0..high {
            for x in 0..wide {
                if restart_interval != 0 && until_restart == 0 {
                    let mut resume = bits.at;
                    match next_marker(input, &mut resume) {
                        Some(0xd0..=0xd7) => {
                            bits = BitReader::new(input, resume);
                            self.reset(image);
                            until_restart = restart_interval;
                        }
                        Some(_) => return resume - 2,
                        None => return input.len(),
                    }
                }
                for at in 0..self.count {
                    let slot = self.parts[at];
                    let shape = image.header.components[slot];
                    let part = &mut image.parts[slot];
                    let [horizontal, vertical] = if single { [1, 1] } else { shape.sampling };
                    for v in 0..vertical {
                        for h in 0..horizontal {
                            let index = (y * vertical + v) * shape.blocks[0] + x * horizontal + h;
                            let block = &mut part.coefficients[index];
                            let dc = tables[0][part.dc].as_ref();
                            let ac = tables[1][part.ac].as_ref();
                            let valid = if !image.header.progressive {
                                sequential(&mut bits, block, &mut part.predictor, dc, ac)
                            } else if self.spectral_start == 0 {
                                progressive_dc(
                                    &mut bits,
                                    block,
                                    &mut part.predictor,
                                    dc,
                                    self.approx_high,
                                    self.approx_low,
                                )
                            } else if self.approx_high == 0 {
                                self.ac_first(&mut bits, block, ac)
                            } else {
                                self.ac_refine(&mut bits, block, ac)
                            };
                            // Tolerant original scan completion keeps coefficients already read.
                            if valid.is_none() {
                                return bits.at;
                            }
                        }
                    }
                }
                if restart_interval != 0 {
                    until_restart -= 1;
                }
            }
        }
        bits.at
    }

    fn ac_first(
        &mut self,
        bits: &mut BitReader<'_>,
        block: &mut [i16; 64],
        ac: Option<&Huffman>,
    ) -> Option<()> {
        if self.end_of_band != 0 {
            self.end_of_band -= 1;
            return Some(());
        }
        let ac = ac?;
        let mut k = self.spectral_start;
        while k <= self.spectral_end {
            let symbol = bits.decode(ac)?;
            let run = symbol >> 4;
            let size = symbol & 15;
            if size == 0 {
                if run < 15 {
                    self.end_of_band = (1 << run) - 1 + bits.read(run);
                    break;
                }
                k += 16;
                continue;
            }
            k += run as usize;
            if k > self.spectral_end {
                return None;
            }
            block[ZIGZAG[k]] = (bits.receive_extend(size) * (1 << self.approx_low)) as i16;
            k += 1;
        }
        Some(())
    }

    fn ac_refine(
        &mut self,
        bits: &mut BitReader<'_>,
        block: &mut [i16; 64],
        ac: Option<&Huffman>,
    ) -> Option<()> {
        let positive = 1i16 << self.approx_low;
        let refine = |bits: &mut BitReader<'_>, value: &mut i16| {
            if bits.read(1) != 0 && *value & positive == 0 {
                let correction = if *value >= 0 { positive } else { -positive };
                *value = value.wrapping_add(correction);
            }
        };
        let mut k = self.spectral_start;
        if self.end_of_band == 0 {
            let ac = ac?;
            while k <= self.spectral_end {
                let symbol = bits.decode(ac)?;
                let mut run = symbol >> 4;
                let mut placement = 0;
                match symbol & 15 {
                    0 if run < 15 => {
                        self.end_of_band = (1 << run) + bits.read(run);
                        break;
                    }
                    0 => {}
                    1 => {
                        placement = if bits.read(1) != 0 {
                            positive
                        } else {
                            -positive
                        }
                    }
                    _ => return None,
                }
                while k <= self.spectral_end {
                    let value = &mut block[ZIGZAG[k]];
                    k += 1;
                    if *value != 0 {
                        refine(bits, value);
                    } else if run == 0 {
                        if placement != 0 {
                            *value = placement;
                        }
                        break;
                    } else {
                        run -= 1;
                    }
                }
            }
        }
        if self.end_of_band != 0 {
            if k <= self.spectral_end {
                for &index in &ZIGZAG[k..=self.spectral_end] {
                    let value = &mut block[index];
                    if *value != 0 {
                        refine(bits, value);
                    }
                }
            }
            self.end_of_band -= 1;
        }
        Some(())
    }
}

fn read_dc(bits: &mut BitReader<'_>, predictor: &mut i32, dc: Option<&Huffman>) -> Option<i32> {
    let symbol = bits.decode(dc?)?;
    if symbol > 15 {
        return None;
    }
    *predictor = predictor.wrapping_add(bits.receive_extend(symbol));
    Some(*predictor)
}

fn sequential(
    bits: &mut BitReader<'_>,
    block: &mut [i16; 64],
    predictor: &mut i32,
    dc: Option<&Huffman>,
    ac: Option<&Huffman>,
) -> Option<()> {
    block[0] = read_dc(bits, predictor, dc)? as i16;
    let ac = ac?;
    let mut k = 1;
    while k < 64 {
        let symbol = bits.decode(ac)?;
        let run = symbol >> 4;
        let size = symbol & 15;
        if size == 0 {
            if run != 15 {
                break;
            }
            k += 16;
            continue;
        }
        k += run as usize;
        let index = *ZIGZAG.get(k)?;
        block[index] = bits.receive_extend(size) as i16;
        k += 1;
    }
    Some(())
}

fn progressive_dc(
    bits: &mut BitReader<'_>,
    block: &mut [i16; 64],
    predictor: &mut i32,
    dc: Option<&Huffman>,
    high: u8,
    low: u8,
) -> Option<()> {
    if high == 0 {
        block[0] = ((read_dc(bits, predictor, dc)? as u32) << low) as i16;
    } else if bits.read(1) != 0 {
        block[0] |= 1 << low;
    }
    Some(())
}
