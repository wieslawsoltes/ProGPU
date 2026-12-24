import ProGpuLean.Core.Models.FontsHintingColorAndSubsetting

/-!
  # ProGpuLean.Src.ProGPURust.Font.Root
-/

namespace ProGpuLean.Src.ProGPURust.Font.Root
open ProGpuLean.Core.Models.FontsHintingColorAndSubsetting

def CMAP12_HEADER_BYTES : Nat := 16

def CMAP12_GROUP_BYTES  : Nat := 12

/-- Exact bounds check for OpenType `cmap` Format 12 before binary search:
    `16 + groupCount * 12 ≤ tableLen`. -/
def cmap12HeaderValid (groupCount tableLen : Nat) : Bool :=
  CMAP12_HEADER_BYTES + groupCount * CMAP12_GROUP_BYTES ≤ tableLen

def cmap12GroupOffset (mid : Nat) : Nat :=
  CMAP12_HEADER_BYTES + mid * CMAP12_GROUP_BYTES

/-- **OpenType `cmap` Format 12 Binary-Search Bounds Theorem**:
    Whenever `cmap12HeaderValid groupCount tableLen = true`, every probe `mid < groupCount`
    reads `[16 + mid*12, 16 + mid*12 + 12)` strictly within `[0, tableLen]`. -/
theorem cmap12_probe_in_bounds (groupCount tableLen mid : Nat)
    (hvalid : cmap12HeaderValid groupCount tableLen = true)
    (hmid : mid < groupCount) :
    cmap12GroupOffset mid + CMAP12_GROUP_BYTES ≤ tableLen := by
  unfold cmap12HeaderValid cmap12GroupOffset CMAP12_HEADER_BYTES CMAP12_GROUP_BYTES at *
  simp only [decide_eq_true_eq] at hvalid
  have hle : mid + 1 ≤ groupCount := hmid
  have hmul : (mid + 1) * 12 ≤ groupCount * 12 := Nat.mul_le_mul_right 12 hle
  omega

theorem avar_clamp_in_bounds (v : Int) :
    F2DOT14_MIN ≤ clampF2Dot14 v ∧ clampF2Dot14 v ≤ F2DOT14_MAX := by
  unfold clampF2Dot14 F2DOT14_MIN F2DOT14_MAX
  omega

/-- Exact `hmtx` metric index clamp (`font/horizontal.rs`):
    `min glyphId (numHMetrics - 1)` is always strictly `< numHMetrics` when `numHMetrics > 0`. -/
def hmtxIndex (glyphId numHMetrics : Nat) : Nat :=
  min glyphId (numHMetrics - 1)

theorem hmtx_index_in_bounds (glyphId numHMetrics : Nat) (hpos : numHMetrics > 0) :
    hmtxIndex glyphId numHMetrics < numHMetrics := by
  unfold hmtxIndex
  omega

end ProGpuLean.Src.ProGPURust.Font.Root
