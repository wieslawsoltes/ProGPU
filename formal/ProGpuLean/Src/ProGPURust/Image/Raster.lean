/-!
  # ProGpuLean.Src.ProGPURust.Image.Raster
-/

namespace ProGpuLean.Src.ProGPURust.Image.Raster

/-- Exact Rust/C++ SIMD premultiply approximation: `((n + 1 + (n / 256)) / 256)` for `n = v * a + 127`. -/
def premulFast (v a : Nat) : Nat :=
  let n := v * a + 127
  (n + 1 + n / 256) / 256

def premulExact (v a : Nat) : Nat := (v * a + 127) / 255

/-- **Universal Algebraic Equivalence & Premultiplied Bounds Theorem**:
    For ALL `v, a ≤ 255`:
    1. `premulFast v a = premulExact v a` (exact bit-for-bit SIMD/scalar parity),
    2. `premulExact v a ≤ a` (premultiplied invariant `rgb ≤ alpha`!),
    3. `premulExact v 255 = v` and `premulExact v 0 = 0`. -/
theorem premul_fast_exact_and_bounded (v a : Nat) (hv : v ≤ 255) (ha : a ≤ 255) :
    premulFast v a = premulExact v a ∧
    premulExact v a ≤ a ∧
    premulExact v 255 = v ∧
    premulExact v 0 = 0 := by
  unfold premulFast premulExact
  dsimp only
  have hProd : v * a ≤ 255 * a := Nat.mul_le_mul_right a hv
  have hMax : v * a ≤ 255 * 255 := Nat.le_trans hProd (Nat.mul_le_mul_left 255 ha)
  omega

/-- Bicubic premultiplied resize clamp: clamping each channel to `[0, alpha]` enforces `rgb ≤ alpha`. -/
theorem premul_bicubic_clamp_preserves_invariant (c alpha : Int) (ha : 0 ≤ alpha) :
    let clamped := max 0 (min c alpha)
    0 ≤ clamped ∧ clamped ≤ alpha := by
  omega

/-- Raster buffer size (last row excludes trailing row stride padding): `(h - 1) * rowBytes + w * bpp`. -/
def rasterByteCount (w h bpp rowBytes : Nat) : Nat :=
  if h = 0 then 0 else (h - 1) * rowBytes + w * bpp

theorem raster_byte_count_le_padded (w h bpp rowBytes : Nat) (hRow : w * bpp ≤ rowBytes) :
    rasterByteCount w h bpp rowBytes ≤ h * rowBytes := by
  unfold rasterByteCount
  split
  · simp
  · rename_i hne
    have h1 : 1 ≤ h := Nat.pos_of_ne_zero hne
    have hmul : (h - 1) * rowBytes + rowBytes = h * rowBytes := by
      cases h with
      | zero => contradiction
      | succ k => simp [Nat.succ_mul]
    omega

end ProGpuLean.Src.ProGPURust.Image.Raster
