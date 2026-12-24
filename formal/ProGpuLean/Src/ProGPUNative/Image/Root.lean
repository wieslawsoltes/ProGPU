/-!
  # ProGpuLean.Src.ProGPUNative.Image.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Image.Root

-- 4. src/ProGPU.Native/src/Image (`progpu_native_png_filter.cpp:L11-79`)
def nativePngPaeth (a b c : Int) : Int :=
  let p := a + b - c
  let pa := Int.natAbs (p - a)
  let pb := Int.natAbs (p - b)
  let pc := Int.natAbs (p - c)
  if pa ≤ pb && pa ≤ pc then a else if pb ≤ pc then b else c

theorem native_image_png_paeth_range_and_roundtrip (a b c raw : Int)
    (ha : 0 ≤ a ∧ a ≤ 255) (hb : 0 ≤ b ∧ b ≤ 255) (hc : 0 ≤ c ∧ c ≤ 255)
    (hraw : 0 ≤ raw ∧ raw < 256) :
    -255 ≤ a + b - c ∧ a + b - c ≤ 510 ∧
    0 ≤ nativePngPaeth a b c ∧ nativePngPaeth a b c ≤ 255 ∧
    ((raw - nativePngPaeth a b c) % 256 + nativePngPaeth a b c) % 256 = raw := by
  have hp_lo : -255 ≤ a + b - c := by omega
  have hp_hi : a + b - c ≤ 510 := by omega
  have hpb : 0 ≤ nativePngPaeth a b c ∧ nativePngPaeth a b c ≤ 255 := by
    unfold nativePngPaeth; dsimp only; split
    · exact ha
    · split
      · exact hb
      · exact hc
  refine ⟨hp_lo, hp_hi, hpb.1, hpb.2, ?_⟩
  let pred := nativePngPaeth a b c
  change ((raw - pred) % 256 + pred) % 256 = raw
  have hmod : ((raw - pred) % 256 + pred) % 256 = (raw - pred + pred) % 256 := by
    rw [Int.add_emod, Int.emod_emod, ← Int.add_emod]
  rw [hmod]
  have hcancel : raw - pred + pred = raw := by omega
  rw [hcancel]
  exact Int.emod_eq_of_lt hraw.1 hraw.2

end ProGpuLean.Src.ProGPUNative.Image.Root
