import ProGpuLean.Core.Models.AbiLayout
import ProGpuLean.Core.Models.PlacementAndCoverage

/-!
  # ProGpuLean.Src.ProGPURust.Text.Paint
-/

namespace ProGpuLean.Src.ProGPURust.Text.Paint
open ProGpuLean.Core.Models.AbiLayout
open ProGpuLean.Core.Models.PlacementAndCoverage

/-- Quarter-pixel atlas subpixel phase decomposition (`paint/placement.rs:138-151`):
    decomposes any quarter-pixel coordinate `x4` into `(floorPx, phase)` with `phase ∈ 0..=3`
    and exact reconstruction `4 * floorPx + phase = x4`. -/
def quarterPixelDecompose (x4 : Int) : Int × Nat :=
  (x4 / 4, (x4 % 4).toNat)

theorem quarter_pixel_phase_exact (x4 : Int) :
    let (px, phase) := quarterPixelDecompose x4
    phase < 4 ∧ 4 * px + (phase : Int) = x4 := by
  unfold quarterPixelDecompose
  have hmod_nonneg : 0 ≤ x4 % 4 := Int.emod_nonneg x4 (by decide)
  have hmod_lt : x4 % 4 < 4 := Int.emod_lt_of_pos x4 (by decide)
  have hdiv := Int.mul_ediv_add_emod x4 4
  omega

/-- Hardened `placement::flags` forcing `transfer = 0` unless `mode == Grayscale`
    (matches semantic validator `progpu_native_semantic_validation.cpp:302`). -/
def encodeFlagsGuarded (mvp : Bool) (mode : TextRenderingMode) (color : Bool) (transfer : Nat) : Int :=
  let effTransfer := match mode with
    | .grayscale => transfer
    | _          => 0
  encodeFlagsRaw mvp mode color effTransfer

private theorem decode_nonneg_code (k transfer : Nat) (hk : k < 16) :
    let raw : Int := ((k + 16 * transfer : Nat) : Int)
    (if raw ≤ 0 then (0 : Nat) else raw.toNat / 16) = transfer := by
  by_cases h0 : k + 16 * transfer = 0
  · have htr : transfer = 0 := by omega
    subst htr
    have hk0 : k = 0 := by omega
    subst hk0
    rfl
  · have hgt : ¬ (((k + 16 * transfer : Nat) : Int) ≤ 0) := by omega
    simp only [hgt, ↓reduceIte, Int.toNat]
    have hcomm : k + 16 * transfer = k + transfer * 16 := by rw [Nat.mul_comm]
    rw [hcomm]
    exact ProGpuLean.Core.Models.AbiLayout.div_pack_hi k transfer 16 hk

/-- **Codec Round-Trip Theorem (Exact Valid Domain)**:
    Whenever `transfer = 0` OR `mode = Grayscale`, `decodeFlagsWgsl (encodeFlagsRaw ...)`
    recovers `(mvp, mode, color, transfer)` with 100% fidelity for ALL `transfer : Nat`! -/
theorem flags_codec_roundtrip_valid_domain
    (mvp : Bool) (mode : TextRenderingMode) (color : Bool) (transfer : Nat)
    (hdom : transfer = 0 ∨ mode = .grayscale) :
    decodeFlagsWgsl (encodeFlagsRaw mvp mode color transfer) =
      { mvp := mvp, mode := mode, color := color, transfer := transfer } := by
  rcases hdom with rfl | rfl
  · cases mvp <;> cases mode <;> cases color <;> decide
  · cases mvp <;> cases color
    · have hraw : encodeFlagsRaw false .grayscale false transfer = ((0 + 16 * transfer : Nat) : Int) := by
        simp [encodeFlagsRaw]
      have hsub : ((0 + 16 * transfer : Nat) : Int) - 16 * (transfer : Int) = 0 := by omega
      unfold decodeFlagsWgsl; rw [hraw, decode_nonneg_code 0 transfer (by omega)]
      dsimp only; rw [Int.ofNat_eq_natCast, hsub]; rfl
    · have hraw : encodeFlagsRaw false .grayscale true transfer = ((8 + 16 * transfer : Nat) : Int) := by
        simp [encodeFlagsRaw]
      have hsub : ((8 + 16 * transfer : Nat) : Int) - 16 * (transfer : Int) = 8 := by omega
      unfold decodeFlagsWgsl; rw [hraw, decode_nonneg_code 8 transfer (by omega)]
      dsimp only; rw [Int.ofNat_eq_natCast, hsub]; rfl
    · have hraw : encodeFlagsRaw true .grayscale false transfer = ((1 + 16 * transfer : Nat) : Int) := by
        simp [encodeFlagsRaw]
      have hsub : ((1 + 16 * transfer : Nat) : Int) - 16 * (transfer : Int) = 1 := by omega
      unfold decodeFlagsWgsl; rw [hraw, decode_nonneg_code 1 transfer (by omega)]
      dsimp only; rw [Int.ofNat_eq_natCast, hsub]; rfl
    · have hraw : encodeFlagsRaw true .grayscale true transfer = ((9 + 16 * transfer : Nat) : Int) := by
        simp [encodeFlagsRaw]
      have hsub : ((9 + 16 * transfer : Nat) : Int) - 16 * (transfer : Int) = 9 := by omega
      unfold decodeFlagsWgsl; rw [hraw, decode_nonneg_code 9 transfer (by omega)]
      dsimp only; rw [Int.ofNat_eq_natCast, hsub]; rfl

/-- **Hardened `encodeFlagsGuarded` Universal Mode/Color/MVP Preservation Theorem**:
    For ALL `(mvp, mode, color, transfer)`, `encodeFlagsGuarded` ALWAYS round-trips
    `mvp`, `mode`, and `color` identically, and round-trips `transfer` for `Grayscale`! -/
theorem flags_codec_guarded_always_safe
    (mvp : Bool) (mode : TextRenderingMode) (color : Bool) (transfer : Nat) :
    let d := decodeFlagsWgsl (encodeFlagsGuarded mvp mode color transfer)
    d.mvp = mvp ∧ d.mode = mode ∧ d.color = color ∧
    (mode = .grayscale → d.transfer = transfer) := by
  cases mode with
  | grayscale =>
    have h := flags_codec_roundtrip_valid_domain mvp .grayscale color transfer (Or.inr rfl)
    simp only [encodeFlagsGuarded]
    rw [h]
    exact ⟨rfl, rfl, rfl, fun _ => rfl⟩
  | aliased =>
    have h := flags_codec_roundtrip_valid_domain mvp .aliased color 0 (Or.inl rfl)
    simp only [encodeFlagsGuarded]
    rw [h]
    exact ⟨rfl, rfl, rfl, fun hc => by cases hc⟩
  | clearType =>
    have h := flags_codec_roundtrip_valid_domain mvp .clearType color 0 (Or.inl rfl)
    simp only [encodeFlagsGuarded]
    rw [h]
    exact ⟨rfl, rfl, rfl, fun hc => by cases hc⟩

/-- Exact fixed-point quarter-pixel snap on 1/16-pixel coordinates (`x16` represents `x16 / 16`):
    snaps to nearest multiple of `4` (`1/4 px`), returning `(snapped16, phase ∈ 0..3)`. -/
def snapQuarterPx16 (x16 : Int) : Int × Nat :=
  let q : Int := (x16 + 2) / 4
  let snapped := q * 4
  let phase : Nat := (q % 4).toNat
  (snapped, phase)

/-- Quarter-pixel snapping always stays within `≤ 2/16 = 1/8 px` of the original position! -/
theorem snap_quarter_px16_error_bound (x16 : Int) :
    let snapped := (snapQuarterPx16 x16).1;
    -2 ≤ x16 - snapped ∧ x16 - snapped ≤ 2 := by
  simp only [snapQuarterPx16]
  omega

/-- Quarter-pixel snapping is strictly idempotent (`snap (snap x) = snap x`). -/
theorem snap_quarter_px16_idempotent (x16 : Int) :
    (snapQuarterPx16 (snapQuarterPx16 x16).1).1 = (snapQuarterPx16 x16).1 := by
  simp only [snapQuarterPx16]
  omega

end ProGpuLean.Src.ProGPURust.Text.Paint
