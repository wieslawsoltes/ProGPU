//! Bounded long-double precision for the original decimal powers and product.
use std::cmp::Ordering;

const MIN_EXPONENT: i64 = -64;
const MAX_EXPONENT: i64 = 38;
const POWER_COUNT: usize = (MAX_EXPONENT - MIN_EXPONENT + 1) as usize;

#[derive(Clone, Copy)]
struct BinaryValue {
    significand: u128,
    exponent: i32,
}

static POWERS_80: [BinaryValue; POWER_COUNT] = powers(64);
static POWERS_128: [BinaryValue; POWER_COUNT] = powers(113);

pub(super) fn binary80(significand: u64, exponent: i64) -> Option<f32> {
    narrow(significand, exponent, &POWERS_80, 64)
}

pub(super) fn binary128(significand: u64, exponent: i64) -> Option<f32> {
    narrow(significand, exponent, &POWERS_128, 113)
}

fn narrow(
    significand: u64,
    exponent: i64,
    powers: &[BinaryValue; POWER_COUNT],
    precision: u32,
) -> Option<f32> {
    // The scanner retains at most 19 digits. Smaller exponents always round
    // below half the smallest f32 subnormal. Larger exponents always overflow.
    if significand == 0 || exponent < MIN_EXPONENT {
        return Some(0.0);
    }
    if exponent > MAX_EXPONENT {
        return None;
    }
    if exponent == 0 {
        return Some(significand as f32);
    }
    let power = powers[(exponent - MIN_EXPONENT) as usize];
    let BinaryValue {
        significand,
        exponent,
    } = multiply(power, significand, precision);
    let leading_exponent = exponent + bit_length(significand) as i32 - 1;
    if leading_exponent > 127 {
        return None;
    }
    let quantum = (leading_exponent - 23).max(-149);
    let rounded = round_right(significand, (quantum - exponent) as u32) as u32;
    // The rounded integer includes the implicit leading bit. Adding it also
    // carries into the next exponent, including when a subnormal rounds normal.
    let exponent_base = if leading_exponent < -126 {
        0
    } else {
        ((leading_exponent + 126) as u32) << 23
    };
    let bits = exponent_base + rounded;
    (bits < f32::INFINITY.to_bits()).then(|| f32::from_bits(bits))
}

fn multiply(power: BinaryValue, significand: u64, precision: u32) -> BinaryValue {
    // A native mantissa has at most 113 effective bits. The exact product with
    // the retained decimal significand fits in 192 bits.
    let factor = u128::from(significand);
    let low_product = u128::from(power.significand as u64) * factor;
    let high = (power.significand >> 64) * factor + (low_product >> 64);
    let low = low_product as u64;
    let bits = if high == 0 {
        64 - low.leading_zeros()
    } else {
        64 + bit_length(high)
    };
    // Multiplying by the integer contributes at most 64 discarded bits.
    let shift = bits - precision;
    let rounded = if shift == 0 {
        (high << 64) | u128::from(low)
    } else {
        let quotient = if shift == 64 {
            high
        } else {
            (high << (64 - shift)) | u128::from(low >> shift)
        };
        let half = 1u64 << (shift - 1);
        let remainder = low & (half | (half - 1));
        quotient + u128::from(remainder > half || (remainder == half && quotient & 1 != 0))
    };
    BinaryValue {
        significand: rounded,
        exponent: power.exponent + shift as i32,
    }
}

const fn bit_length(value: u128) -> u32 {
    128 - value.leading_zeros()
}

const fn round_right(value: u128, shift: u32) -> u128 {
    if shift == 0 {
        return value;
    }
    if shift > 128 {
        return 0;
    }
    let quotient = if shift == 128 { 0 } else { value >> shift };
    let half = 1u128 << (shift - 1);
    let remainder = value & (half | (half - 1));
    quotient + (remainder > half || (remainder == half && quotient & 1 != 0)) as u128
}

const fn powers(precision: u32) -> [BinaryValue; POWER_COUNT] {
    let mut result = [BinaryValue {
        significand: 0,
        exponent: 0,
    }; POWER_COUNT];
    let zero = (-MIN_EXPONENT) as usize;
    let mut divisor = Divisor([1, 0, 0]);
    let mut exponent = 1;
    while exponent <= zero {
        divisor = divisor.times_five();
        result[zero - exponent] = reciprocal(divisor, exponent as i32, precision);
        exponent += 1;
    }
    let mut significand = 1u128;
    exponent = 0;
    while zero + exponent < POWER_COUNT {
        // 10^n = 5^n * 2^n, and 5^38 fits in u128.
        let shift = bit_length(significand) as i32 - precision as i32;
        result[zero + exponent] = BinaryValue {
            significand: if shift < 0 {
                significand << -shift
            } else {
                round_right(significand, shift as u32)
            },
            exponent: exponent as i32 + shift,
        };
        significand *= 5;
        exponent += 1;
    }
    result
}

// The largest reciprocal denominator is 5^64. It and each doubled remainder
// fit in three little-endian limbs during compile-time power generation.
#[derive(Clone, Copy)]
struct Divisor([u64; 3]);

impl Divisor {
    const fn times_five(self) -> Self {
        let low = self.0[0] as u128 * 5;
        let middle = self.0[1] as u128 * 5 + (low >> 64);
        let high = self.0[2] as u128 * 5 + (middle >> 64);
        Self([low as u64, middle as u64, high as u64])
    }

    const fn bit_length(self) -> u32 {
        let mut i = 3;
        while i != 0 {
            i -= 1;
            if self.0[i] != 0 {
                return (i as u32 + 1) * 64 - self.0[i].leading_zeros();
            }
        }
        0
    }

    const fn doubled(self) -> Self {
        let [lo, middle, high] = self.0;
        Self([
            lo << 1,
            (middle << 1) | (lo >> 63),
            (high << 1) | (middle >> 63),
        ])
    }

    const fn compare(self, other: Self) -> Ordering {
        let mut i = 3;
        while i != 0 {
            i -= 1;
            if self.0[i] > other.0[i] {
                return Ordering::Greater;
            }
            if self.0[i] < other.0[i] {
                return Ordering::Less;
            }
        }
        Ordering::Equal
    }

    const fn subtract(self, other: Self) -> Self {
        let mut result = [0; 3];
        let mut borrow = false;
        let mut i = 0;
        while i < 3 {
            let (word, first) = self.0[i].overflowing_sub(other.0[i]);
            let (word, second) = word.overflowing_sub(borrow as u64);
            result[i] = word;
            borrow = first || second;
            i += 1;
        }
        Self(result)
    }
}

const fn reciprocal(divisor: Divisor, decimal_exponent: i32, precision: u32) -> BinaryValue {
    // The normalized quotient for 1 / 5^n divides 2^(highest_bit + p)
    // by 5^n. Generate only the p needed bits from bounded remainders.
    let highest = divisor.bit_length() - 1;
    let mut remainder = Divisor([0; 3]);
    remainder.0[highest as usize / 64] = 1 << (highest % 64);
    let mut quotient = 0u128;
    let mut i = 0;
    while i < precision {
        quotient <<= 1;
        remainder = remainder.doubled();
        if !matches!(remainder.compare(divisor), Ordering::Less) {
            remainder = remainder.subtract(divisor);
            quotient |= 1;
        }
        i += 1;
    }
    let round_up = match remainder.doubled().compare(divisor) {
        Ordering::Greater => true,
        Ordering::Equal => quotient & 1 != 0,
        Ordering::Less => false,
    };
    BinaryValue {
        significand: quotient + round_up as u128,
        exponent: -decimal_exponent - (highest + precision) as i32,
    }
}
