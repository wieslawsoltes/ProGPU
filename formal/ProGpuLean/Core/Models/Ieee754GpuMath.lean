/-!
# IEEE-754 Binary32 & Binary16 GPU Numerical Model (`ProGpuLean.Core.Models.Ieee754GpuMath`)

Bit-level formalization of IEEE-754 single-precision (`binary32`, `bits < 2^32`) and
half-precision (`binary16`, `bits < 2^16`) floating-point representations, classification,
exact `pack_f16` round-to-nearest-even with saturation and subnormals matching
`src/ProGPU.Rust/src/native_scene/engine/records.rs`, ULP distance metric, and bounded
decimal significand/exponent parsing matching `src/ProGPU.Rust/src/text/native_font_provider/svg/number.rs`.
-/

namespace ProGpuLean.Core.Models.Ieee754GpuMath

/-- IEEE-754 binary32 sign bit (`0` positive, `1` negative). -/
def f32Sign (bits : Nat) : Nat := (bits / 2147483648) % 2

/-- IEEE-754 binary32 8-bit biased exponent (`0..255`). -/
def f32Exp (bits : Nat) : Nat := (bits / 8388608) % 256

/-- IEEE-754 binary32 23-bit trailing significand (`0..8388607`). -/
def f32Frac (bits : Nat) : Nat := bits % 8388608

/-- IEEE-754 binary32 absolute-value bit pattern (clears sign bit). -/
def f32AbsBits (bits : Nat) : Nat := bits % 2147483648

/-- Reconstruct a binary32 bit pattern from `(sign, exp, frac)`. -/
def f32Pack (sign exp frac : Nat) : Nat :=
  (sign % 2) * 2147483648 + (exp % 256) * 8388608 + (frac % 8388608)

/-- Exhaustive IEEE-754 floating-point class. -/
inductive FloatClass where
  | zero
  | subnormal
  | normal
  | inf
  | nan
  deriving DecidableEq, Repr

/-- Classify a binary32 bit pattern into its exact IEEE-754 class. -/
def f32Classify (bits : Nat) : FloatClass :=
  let e := f32Exp bits
  let f := f32Frac bits
  if e == 255 then
    if f == 0 then .inf else .nan
  else if e == 0 then
    if f == 0 then .zero else .subnormal
  else
    .normal

def f32IsFinite (bits : Nat) : Bool := f32Exp bits < 255
def f32IsNaN (bits : Nat) : Bool := f32Exp bits == 255 && f32Frac bits != 0
def f32IsInf (bits : Nat) : Bool := f32Exp bits == 255 && f32Frac bits == 0
def f32IsZero (bits : Nat) : Bool := f32Exp bits == 0 && f32Frac bits == 0
def f32IsNegZero (bits : Nat) : Bool := f32Sign bits == 1 && f32IsZero bits

/-- IEEE-754 numerical equality for zeros: `+0.0` (`0x00000000`) equals `-0.0` (`0x80000000`). -/
def f32Eq (a b : Nat) : Bool :=
  if f32IsNaN a || f32IsNaN b then false
  else if f32IsZero a && f32IsZero b then true
  else (a % 4294967296) == (b % 4294967296)

/-- IEEE-754 binary16 sign bit (`0` or `1`). -/
def f16Sign (bits : Nat) : Nat := (bits / 32768) % 2

/-- IEEE-754 binary16 5-bit biased exponent (`0..31`). -/
def f16Exp (bits : Nat) : Nat := (bits / 1024) % 32

/-- IEEE-754 binary16 10-bit trailing significand (`0..1023`). -/
def f16Frac (bits : Nat) : Nat := bits % 1024

/-- Threshold constants matching `pack_f16` in `records.rs:76-102`. -/
def f16SatThreshold : Nat := 0x477FF000
def f16MinNormalThreshold : Nat := 0x38800000
def f16MinSubnormalThreshold : Nat := 0x33000000
def f16MaxFiniteMag : Nat := 0x7BFF

/-- Exact bit-level model of `pack_f16(value: f32) -> u16` in `records.rs:76-102`. -/
def packF16Exact (bits : Nat) : Nat :=
  let b := bits % 4294967296
  if f32Exp b == 255 then
    0
  else
    let sign := f32Sign b * 32768
    let absBits := f32AbsBits b
    if absBits >= f16SatThreshold then
      sign + f16MaxFiniteMag
    else if absBits < f16MinNormalThreshold then
      if absBits < f16MinSubnormalThreshold then
        sign
      else
        let exp := absBits / 8388608
        let shift := 113 - exp
        let mant := (absBits % 8388608) + 8388608
        let roundBit := 2 ^ (shift + 12)
        let lsb := (mant / (2 ^ (shift + 13))) % 2
        let rounded := mant + roundBit - 1 + lsb
        sign + (rounded / (2 ^ (shift + 13)))
    else
      let exp := ((absBits / 8388608) - 112) * 1024
      let mant := absBits % 8388608
      let lsb := (mant / 8192) % 2
      let rounded := mant + 4095 + lsb
      sign + exp + (rounded / 8192)

/-- ULP distance between two same-sign finite binary32 bit patterns. -/
def ulpDistance (a b : Nat) : Nat :=
  let aa := f32AbsBits a
  let bb := f32AbsBits b
  if aa >= bb then aa - bb else bb - aa

/-- Bounded decimal exponent classifier matching `svg/number.rs:23-29`. -/
inductive DecimalOutcome where
  | overflow
  | signedZero (neg : Bool)
  | inRange
  deriving DecidableEq, Repr

def svgDecimalClassify (exponent : Int) (neg : Bool) : DecimalOutcome :=
  if exponent > 10000 then .overflow
  else if exponent < -10000 then .signedZero neg
  else .inRange

theorem f32_pack_unpack_roundtrip (sign exp frac : Nat)
    (hs : sign < 2) (he : exp < 256) (hf : frac < 8388608) :
    f32Sign (f32Pack sign exp frac) = sign ∧
    f32Exp (f32Pack sign exp frac) = exp ∧
    f32Frac (f32Pack sign exp frac) = frac := by
  unfold f32Pack f32Sign f32Exp f32Frac
  omega

theorem f32_neg_zero_vs_pos_zero :
    f32IsZero 0x00000000 = true ∧
    f32IsZero 0x80000000 = true ∧
    f32IsNegZero 0x80000000 = true ∧
    f32IsNegZero 0x00000000 = false ∧
    f32Eq 0x00000000 0x80000000 = true := by
  decide

theorem f32_nan_is_never_equal_to_itself (bits : Nat) (h : f32IsNaN bits = true) :
    f32Eq bits bits = false := by
  unfold f32Eq
  simp [h]

theorem f32_finite_iff_not_inf_nan (bits : Nat) :
    f32IsFinite bits = true ↔ (f32IsInf bits = false ∧ f32IsNaN bits = false) := by
  unfold f32IsFinite f32IsInf f32IsNaN f32Exp f32Frac
  constructor
  · intro h
    have hlt : bits / 8388608 % 256 < 255 := by simpa using h
    have hne : (bits / 8388608 % 256 == 255) = false := by
      simp [Nat.ne_of_lt hlt]
    simp [hne]
  · intro ⟨hinf, hnan⟩
    have hlt256 : bits / 8388608 % 256 < 256 := Nat.mod_lt _ (by decide)
    by_cases he : bits / 8388608 % 256 = 255
    · by_cases hf : bits % 8388608 = 0
      · simp [he, hf] at hinf
      · simp [he, hf] at hnan
    · have : bits / 8388608 % 256 < 255 := by omega
      simpa using this

private theorem pack_f16_subnormal_mag_le_1024 (absBits : Nat)
    (hlo : f16MinSubnormalThreshold ≤ absBits)
    (hhi : absBits < f16MinNormalThreshold) :
    let exp := absBits / 8388608
    let shift := 113 - exp
    let mant := (absBits % 8388608) + 8388608
    let roundBit := 2 ^ (shift + 12)
    let lsb := (mant / (2 ^ (shift + 13))) % 2
    let rounded := mant + roundBit - 1 + lsb
    rounded / (2 ^ (shift + 13)) ≤ 1024 := by
  dsimp only
  unfold f16MinSubnormalThreshold at hlo
  unfold f16MinNormalThreshold at hhi
  have hexp_lo : 102 ≤ absBits / 8388608 := by omega
  have hexp_hi : absBits / 8388608 ≤ 112 := by omega
  have hshift_lo : 1 ≤ 113 - absBits / 8388608 := by omega
  have hmant_hi : absBits % 8388608 + 8388608 ≤ 16777215 := by omega
  have hpow : 2 ^ (113 - absBits / 8388608 + 13) = 2 * 2 ^ (113 - absBits / 8388608 + 12) := by
    rw [show 113 - absBits / 8388608 + 13 = (113 - absBits / 8388608 + 12) + 1 by omega,
        Nat.pow_succ, Nat.mul_comm]
  have hpow_ge : 16384 ≤ 2 ^ (113 - absBits / 8388608 + 13) := by
    have h1 : 2 ^ 14 ≤ 2 ^ (113 - absBits / 8388608 + 13) :=
      Nat.pow_le_pow_right (by decide) (by omega)
    simpa using h1
  have hlsb : ((absBits % 8388608 + 8388608) / 2 ^ (113 - absBits / 8388608 + 13)) % 2 ≤ 1 := by omega
  have hdiv : (absBits % 8388608 + 8388608) + 2 ^ (113 - absBits / 8388608 + 12) - 1 +
      ((absBits % 8388608 + 8388608) / 2 ^ (113 - absBits / 8388608 + 13)) % 2 <
      1025 * 2 ^ (113 - absBits / 8388608 + 13) := by
    omega
  exact Nat.lt_succ_iff.mp (Nat.div_lt_of_lt_mul (by omega))

private theorem f16_exp_bound_of_sign_mag (s mag : Nat) (hs : s < 2) (hmag : mag < 31744) :
    (s * 32768 + mag) / 1024 % 32 < 31 ∧ s * 32768 + mag < 65536 := by
  omega

theorem pack_f16_exact_never_inf_or_nan (bits : Nat) :
    f16Exp (packF16Exact bits) < 31 ∧ packF16Exact bits < 65536 := by
  unfold packF16Exact f16Exp f16SatThreshold f16MinNormalThreshold f16MinSubnormalThreshold f16MaxFiniteMag
  dsimp only
  have hsign : f32Sign (bits % 4294967296) < 2 := by unfold f32Sign; omega
  by_cases hnf : f32Exp (bits % 4294967296) == 255
  · simp [hnf]
  · simp only [hnf, Bool.false_eq_true, ↓reduceIte]
    by_cases hsat : f32AbsBits (bits % 4294967296) ≥ 0x477FF000
    · simp only [hsat, ↓reduceIte]
      exact f16_exp_bound_of_sign_mag _ _ hsign (by decide)
    · simp only [hsat, ↓reduceIte]
      by_cases hsub : f32AbsBits (bits % 4294967296) < 0x38800000
      · simp only [hsub, ↓reduceIte]
        by_cases hzero : f32AbsBits (bits % 4294967296) < 0x33000000
        · simp only [hzero, ↓reduceIte]
          omega
        · simp only [hzero, ↓reduceIte]
          have hmag := pack_f16_subnormal_mag_le_1024 (f32AbsBits (bits % 4294967296))
            (by unfold f16MinSubnormalThreshold; omega)
            (by unfold f16MinNormalThreshold; omega)
          dsimp only at hmag
          exact f16_exp_bound_of_sign_mag _ _ hsign (by omega)
      · simp only [hsub, ↓reduceIte]
        have hlo : 0x38800000 ≤ f32AbsBits (bits % 4294967296) := by omega
        have hhi : f32AbsBits (bits % 4294967296) < 0x477FF000 := by omega
        have hmag_lt : ((f32AbsBits (bits % 4294967296) / 8388608 - 112) * 1024 +
            (f32AbsBits (bits % 4294967296) % 8388608 + 4095 +
              (f32AbsBits (bits % 4294967296) % 8388608 / 8192) % 2) / 8192) < 31744 := by
          by_cases htop : f32AbsBits (bits % 4294967296) / 8388608 = 142
          · have hmant_top : f32AbsBits (bits % 4294967296) % 8388608 < 8384512 := by omega
            omega
          · omega
        rw [Nat.add_assoc]
        exact f16_exp_bound_of_sign_mag _ _ hsign hmag_lt

theorem pack_f16_exact_edge_vectors :
    packF16Exact 0x3F800000 = 0x3C00 ∧
    packF16Exact 0x80000000 = 0x8000 ∧
    packF16Exact 0x477FF000 = 0x7BFF ∧
    packF16Exact 0xC77FF000 = 0xFBFF ∧
    packF16Exact 0x7FC00000 = 0 ∧
    packF16Exact 0x7F800000 = 0 ∧
    packF16Exact 0x38800000 = 0x0400 ∧
    packF16Exact 0x33800000 = 0x0001 := by
  decide

theorem ulp_distance_metric (a b c : Nat) :
    ulpDistance a a = 0 ∧
    ulpDistance a b = ulpDistance b a ∧
    ulpDistance a c ≤ ulpDistance a b + ulpDistance b c := by
  unfold ulpDistance
  dsimp only
  refine ⟨by simp, ?_, ?_⟩
  · by_cases hab : f32AbsBits a ≥ f32AbsBits b
    · by_cases hba : f32AbsBits b ≥ f32AbsBits a
      · simp [hab, hba]; omega
      · simp [hab, hba]
    · have hba : f32AbsBits b ≥ f32AbsBits a := by omega
      simp [hab, hba]
  · by_cases hac : f32AbsBits a ≥ f32AbsBits c <;>
    by_cases hab : f32AbsBits a ≥ f32AbsBits b <;>
    by_cases hbc : f32AbsBits b ≥ f32AbsBits c <;>
    simp [hac, hab, hbc] <;> omega

theorem svg_decimal_19_digits_fits_u64 :
    10 ^ 19 - 1 < 2 ^ 64 ∧
    svgDecimalClassify 10001 false = .overflow ∧
    svgDecimalClassify (-10001) true = .signedZero true := by
  decide

end ProGpuLean.Core.Models.Ieee754GpuMath
