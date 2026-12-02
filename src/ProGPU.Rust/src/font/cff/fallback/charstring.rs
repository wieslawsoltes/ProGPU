//! OpenFontSharp 1.0.0 CFF1 glyph compilation, before its outline evaluator.
use super::{FontError, Index, bytes};

const MAX_SUBROUTINE_DEPTH: u32 = 64;

#[derive(Clone, Copy, Debug)]
pub(super) enum Instruction {
    Integer(i32),
    Fixed(i32),
    Width,
    Clear,
    IgnoredArithmetic,
    Path(u8),
}

pub(super) fn compile(
    program: &[u8],
    global: Index<'_>,
    local: Index<'_>,
    local_bias: i32,
    budget: &mut usize,
    mut instructions: Vec<Instruction>,
) -> Result<Vec<Instruction>, FontError> {
    instructions.clear();
    let mut compiler = Compiler {
        global,
        local,
        local_bias,
        instructions,
        stems: 0,
        pending: 0,
        latest_stem: 0,
        found_stem: false,
        moved: false,
        count_stems: true,
        budget,
    };
    compiler.expand(program, 0)?;
    compiler.trim_pending_integers();
    Ok(compiler.instructions)
}

pub(super) fn bias(index: Index<'_>) -> i32 {
    match index.len() {
        0..1240 => 107,
        1240..33900 => 1131,
        _ => 32768,
    }
}

struct Compiler<'a, 'budget> {
    global: Index<'a>,
    local: Index<'a>,
    local_bias: i32,
    instructions: Vec<Instruction>,
    stems: usize,
    pending: usize,
    latest_stem: u8,
    found_stem: bool,
    moved: bool,
    count_stems: bool,
    budget: &'budget mut usize,
}

impl Compiler<'_, '_> {
    fn emit(&mut self, instruction: Instruction) -> Result<(), FontError> {
        *self.budget = self.budget.checked_sub(1).ok_or(FontError::Capacity)?;
        self.instructions
            .try_reserve(1)
            .map_err(|_| FontError::Capacity)?;
        self.instructions.push(instruction);
        Ok(())
    }

    fn expand(&mut self, program: &[u8], depth: u32) -> Result<(), FontError> {
        if depth > MAX_SUBROUTINE_DEPTH {
            return Err(FontError::InvalidFace);
        }
        let mut at = 0;
        while let Some(&op) = program.get(at) {
            *self.budget = self.budget.checked_sub(1).ok_or(FontError::Capacity)?;
            at += 1;
            match op {
                28 | 32..=254 => {
                    let value = crate::font::cff::read_number(program, &mut at, op)
                        .ok_or(FontError::InvalidFace)?;
                    self.emit(Instruction::Integer(value as i32))?;
                    self.pending += usize::from(self.count_stems);
                }
                255 => {
                    let value = bytes::u32(program, at).ok_or(FontError::InvalidFace)?;
                    at += 4;
                    self.emit(Instruction::Fixed(value as i32))?;
                    self.pending += usize::from(self.count_stems);
                }
                0 | 2 | 9 | 13 | 15 | 16 | 17 => {}
                1 | 3 | 18 | 23 => self.stem(op)?,
                19 | 20 => {
                    self.mask(program, &mut at, op == 19)?;
                    self.end_stem_count();
                }
                4 | 21 | 22 => {
                    if !self.found_stem
                        && !self.moved
                        && if op == 21 {
                            !self.instructions.len().is_multiple_of(2)
                        } else {
                            self.instructions.len() > 1
                        }
                    {
                        self.width()?;
                    }
                    self.moved = true;
                    self.path(op)?;
                }
                5..=8 | 24..=27 | 30 | 31 => self.path(op)?,
                10 | 29 => self.subroutine(op == 29, depth)?,
                // A return ends this buffer only. An expanded endchar also
                // ends only its own buffer and clears operands during replay.
                11 => return Ok(()),
                14 => {
                    if !self.found_stem && !self.moved && !self.instructions.is_empty() {
                        self.width()?;
                    }
                    return self.emit(Instruction::Clear);
                }
                12 => {
                    let escaped = *program.get(at).ok_or(FontError::InvalidFace)?;
                    at += 1;
                    match escaped {
                        34..=37 => self.emit(Instruction::Clear)?,
                        3..=5 | 9..=12 | 14 | 15 | 18 | 20..=24 | 26..=30 => {
                            self.emit(Instruction::IgnoredArithmetic)?;
                        }
                        0..=38 => return Ok(()),
                        _ => {}
                    }
                    self.end_stem_count();
                }
            }
        }
        Ok(())
    }

    fn width(&mut self) -> Result<(), FontError> {
        let Some(first @ Instruction::Integer(_)) = self.instructions.first_mut() else {
            return Err(FontError::InvalidFace);
        };
        *first = Instruction::Width;
        Ok(())
    }

    fn path(&mut self, op: u8) -> Result<(), FontError> {
        self.end_stem_count();
        self.emit(Instruction::Path(op))
    }

    fn end_stem_count(&mut self) {
        self.pending = 0;
        self.count_stems = false;
    }

    fn stem(&mut self, op: u8) -> Result<(), FontError> {
        if !self.pending.is_multiple_of(2) {
            if self.found_stem {
                return Err(FontError::InvalidFace);
            }
            self.width()?;
            self.pending -= 1;
        }
        self.stems += self.pending / 2;
        self.pending = 0;
        self.found_stem = true;
        self.latest_stem = op;
        self.emit(Instruction::Clear)
    }

    fn subroutine(&mut self, global: bool, depth: u32) -> Result<(), FontError> {
        let Some(Instruction::Integer(number)) = self.instructions.pop() else {
            return Err(FontError::InvalidFace);
        };
        if self.count_stems {
            self.pending = self.pending.checked_sub(1).ok_or(FontError::InvalidFace)?;
        }
        let (subroutines, bias) = if global {
            (self.global, bias(self.global))
        } else {
            (self.local, self.local_bias)
        };
        let index = u32::try_from(number.wrapping_add(bias)).map_err(|_| FontError::InvalidFace)?;
        self.expand(subroutines.get(index)?, depth + 1)
    }

    fn mask(&mut self, program: &[u8], at: &mut usize, hint: bool) -> Result<(), FontError> {
        if hint && self.found_stem && self.pending > 0 && self.count_stems {
            if !matches!(self.latest_stem, 1 | 18 | 23) {
                return Err(FontError::InvalidFace);
            }
            self.stems += self.pending / 2;
            self.pending = 0;
            self.latest_stem = 3;
            self.emit(Instruction::Clear)?;
        }
        if self.stems == 0 {
            if self.found_stem {
                return Err(FontError::InvalidFace);
            }
            self.stems = self.pending / 2;
            if hint && self.stems == 0 {
                return Ok(());
            }
            self.found_stem = true;
        } else if !hint {
            self.stems += self.pending / 2;
        }
        let count = self.stems.div_ceil(8);
        let end = at.checked_add(count).ok_or(FontError::InvalidFace)?;
        if count == 0 || end >= program.len() {
            return Err(FontError::InvalidFace);
        }
        if count > 4 {
            // The producer puts each encoded four-byte group on the same
            // operand stack before clearing it. Preserve its capacity checks.
            for group in program[*at..end].chunks(4) {
                let mut value = [0; 4];
                value[..group.len()].copy_from_slice(group);
                self.emit(Instruction::Integer(i32::from_be_bytes(value)))?;
            }
        }
        *at = end;
        self.emit(Instruction::Clear)
    }

    fn trim_pending_integers(&mut self) {
        // The pinned compacter flushes complete packs and operands followed by
        // an operator. Only its last incomplete integer pack is unpublished.
        let start = self
            .instructions
            .iter()
            .rposition(|instruction| !matches!(instruction, Instruction::Integer(_)))
            .map_or(0, |i| i + 1);
        let mut width = 0;
        let mut count = 0;
        for &instruction in &self.instructions[start..] {
            let Instruction::Integer(value) = instruction else {
                unreachable!()
            };
            let next_width = if (-127..127).contains(&value) {
                4
            } else if (-32767..32767).contains(&value) {
                2
            } else {
                0
            };
            if next_width != width {
                width = next_width;
                count = 0;
            }
            if width != 0 {
                count = (count + 1) % width;
            }
        }
        self.instructions.truncate(self.instructions.len() - count);
    }
}
