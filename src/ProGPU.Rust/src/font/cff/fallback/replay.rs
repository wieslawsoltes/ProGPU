//! Path callbacks of the pinned legacy evaluator, including its release stack.
use super::{
    FontError,
    charstring::Instruction,
    type2::{ManagedWriter, OutlineWriter},
};
use crate::font::ManagedOutlineFigure;

const STACK_SIZE: usize = 50;

pub(super) fn outline(
    instructions: &[Instruction],
) -> Result<Option<Vec<ManagedOutlineFigure>>, FontError> {
    let mut replay = Replay {
        writer: ManagedWriter::default(),
        operands: [0.0; STACK_SIZE],
        len: 0,
        point: [0.0; 2],
    };
    let complete = replay.run(instructions).is_some();
    replay.writer.finish(complete, FontError::InvalidGlyph)
}

struct Replay {
    writer: ManagedWriter,
    operands: [f64; STACK_SIZE],
    len: usize,
    point: [f64; 2],
}

impl Replay {
    fn run(&mut self, instructions: &[Instruction]) -> Option<()> {
        for &instruction in instructions {
            match instruction {
                Instruction::Integer(value) => self.push(f64::from(value))?,
                Instruction::Fixed(bits) => {
                    // This producer narrows and adds two signed halves in f32.
                    // Its fractional half differs from a signed 32-bit / 65536.
                    let integer = (bits >> 16) as i16;
                    let fraction = bits as i16;
                    self.push(f64::from(
                        f32::from(integer) + f32::from(fraction) / 65536.0,
                    ))?;
                }
                Instruction::Width | Instruction::IgnoredArithmetic => {}
                Instruction::Clear => self.len = 0,
                Instruction::Path(op) => {
                    self.path(op)?;
                    self.len = 0;
                }
            }
        }
        Some(())
    }

    fn push(&mut self, value: f64) -> Option<()> {
        *self.operands.get_mut(self.len)? = value;
        self.len += 1;
        Some(())
    }

    fn path(&mut self, op: u8) -> Option<()> {
        // The released producer clears its cursor but retains the previous
        // values in all 50 slots. Reads are bounded by that physical inventory.
        match op {
            4 => {
                self.point[1] += self.operands[0];
                self.writer.move_to(self.point)?;
            }
            21 | 22 => {
                self.point[0] += self.operands[0];
                if op == 21 {
                    self.point[1] += self.operands[1];
                }
                self.writer.move_to(self.point)?;
            }
            5 => {
                for at in (0..self.len).step_by(2) {
                    self.line_at(at)?;
                }
            }
            6 | 7 => {
                let mut axis = usize::from(op == 7);
                for at in 0..self.len {
                    let start = self.point;
                    self.point[axis] += self.operands[at];
                    self.writer.line(start, self.point)?;
                    axis ^= 1;
                }
            }
            8 => {
                for at in (0..self.len).step_by(6) {
                    self.curve_at(at)?;
                }
            }
            24 => {
                for at in (0..self.len).step_by(6) {
                    if at != 0 && self.len - at == 2 {
                        self.line_at(at)?;
                        break;
                    }
                    self.curve_at(at)?;
                }
            }
            25 => {
                for at in (0..self.len).step_by(2) {
                    if at != 0 && self.len - at == 6 {
                        self.curve_at(at)?;
                        break;
                    }
                    self.line_at(at)?;
                }
            }
            26 | 27 => self.parallel(op == 27)?,
            30 | 31 => self.alternating(op == 31)?,
            _ => return None,
        }
        Some(())
    }

    fn values<const N: usize>(&self, at: usize) -> Option<[f64; N]> {
        self.operands.get(at..at + N)?.try_into().ok()
    }

    fn line_at(&mut self, at: usize) -> Option<()> {
        let [dx, dy] = self.values(at)?;
        let start = self.point;
        self.point = [self.point[0] + dx, self.point[1] + dy];
        self.writer.line(start, self.point)
    }

    fn curve_at(&mut self, at: usize) -> Option<()> {
        let [a, b, c, d, e, f] = self.values(at)?;
        self.curve([[Some(a), Some(b)], [Some(c), Some(d)], [Some(e), Some(f)]])
    }

    fn curve(&mut self, deltas: [[Option<f64>; 2]; 3]) -> Option<()> {
        let mut points = [self.point; 4];
        for (target, delta) in points[1..].iter_mut().zip(deltas) {
            for (coordinate, operand) in self.point.iter_mut().zip(delta) {
                if let Some(value) = operand {
                    *coordinate += value;
                }
            }
            *target = self.point;
        }
        self.writer.curve(points)
    }

    fn parallel(&mut self, horizontal: bool) -> Option<()> {
        let mut at = 0;
        if !self.len.is_multiple_of(2) {
            let [a, b, c, d, e] = self.values(0)?;
            let start = if horizontal {
                [Some(b), Some(a)]
            } else {
                [Some(a), Some(b)]
            };
            let end = if horizontal {
                [Some(e), None]
            } else {
                [None, Some(e)]
            };
            self.curve([start, [Some(c), Some(d)], end])?;
            at = 5;
        }
        for at in (at..self.len).step_by(4) {
            let [a, b, c, d] = self.values(at)?;
            let start = if horizontal {
                [Some(a), None]
            } else {
                [None, Some(a)]
            };
            let end = if horizontal {
                [Some(d), None]
            } else {
                [None, Some(d)]
            };
            self.curve([start, [Some(b), Some(c)], end])?;
        }
        Some(())
    }

    fn alternating(&mut self, horizontal: bool) -> Option<()> {
        let single_first = match self.len % 8 {
            0 | 1 => false,
            4 | 5 => true,
            _ => return None,
        };
        let mut at = 0;
        if single_first {
            let final_operand = self.len == 5;
            self.axis_curve(0, horizontal, final_operand, false)?;
            at = 4 + usize::from(final_operand);
        }
        let first = horizontal != single_first;
        while at < self.len {
            self.axis_curve(at, first, false, false)?;
            let final_operand = self.len - at == 9;
            // Legacy HV with an initial single curve visits an unpaired final
            // X delta on its second curve when no optional delta follows.
            let horizontal_end = horizontal && single_first && !final_operand;
            self.axis_curve(at + 4, !first, final_operand, horizontal_end)?;
            at += 8 + usize::from(final_operand);
        }
        Some(())
    }

    fn axis_curve(
        &mut self,
        at: usize,
        horizontal: bool,
        final_operand: bool,
        horizontal_end: bool,
    ) -> Option<()> {
        let [a, b, c, d] = self.values(at)?;
        let extra = if final_operand {
            Some(*self.operands.get(at + 4)?)
        } else {
            None
        };
        let (start, end) = if horizontal {
            let end = if horizontal_end {
                [Some(d), None]
            } else {
                [extra, Some(d)]
            };
            ([Some(a), None], end)
        } else {
            ([None, Some(a)], [Some(d), extra])
        };
        self.curve([start, [Some(b), Some(c)], end])
    }
}
