/-!
  # ProGpuLean.Src.ProGPUBackend.ShadersPart02
-/

namespace ProGpuLean.Src.ProGPUBackend.ShadersPart02

/-- Manhattan (L1) filter width in integer-scaled derivative coordinates. -/
def l1FilterWidth (dx dy : Int) : Nat :=
  dx.natAbs + dy.natAbs

/-- Squared Euclidean (L2) filter width in integer-scaled derivative coordinates. -/
def euclidFilterWidthSq (dx dy : Int) : Nat :=
  dx.natAbs * dx.natAbs + dy.natAbs * dy.natAbs

/-- Exact axis-aligned reduction matching WGSL `select(select(length, |dx|, dy==0), |dy|, dx==0)`. -/
def axisReducedWidth (dx dy : Int) : Option Nat :=
  if dx == 0 then some dy.natAbs
  else if dy == 0 then some dx.natAbs
  else none

/-- Law 1: Axis-aligned horizontal gradient (`dy = 0`) reduces Euclidean AA to exact `|dx| = L1`. -/
theorem euclid_fw_axis_x (dx : Int) :
    euclidFilterWidthSq dx 0 = dx.natAbs * dx.natAbs ∧
    l1FilterWidth dx 0 = dx.natAbs := by
  unfold euclidFilterWidthSq l1FilterWidth
  simp

/-- Law 2: Axis-aligned vertical gradient (`dx = 0`) reduces Euclidean AA to exact `|dy| = L1`. -/
theorem euclid_fw_axis_y (dy : Int) :
    euclidFilterWidthSq 0 dy = dy.natAbs * dy.natAbs ∧
    l1FilterWidth 0 dy = dy.natAbs := by
  unfold euclidFilterWidthSq l1FilterWidth
  simp

/-- Law 3: Euclidean filter width never exceeds Manhattan L1 (`L2² ≤ L1²`). -/
theorem euclid_fw_sq_le_l1_sq (dx dy : Int) :
    euclidFilterWidthSq dx dy ≤ l1FilterWidth dx dy * l1FilterWidth dx dy := by
  unfold euclidFilterWidthSq l1FilterWidth
  generalize dx.natAbs = a
  generalize dy.natAbs = b
  have h1 : (a + b) * (a + b) = a * a + a * b + (b * a + b * b) := by
    simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
  omega

/-- Law 4: Manhattan L1 never exceeds `√2 · L2` (`L1² ≤ 2 · L2²`), bounding AA narrowing ratio. -/
theorem l1_sq_le_two_euclid_fw_sq (dx dy : Int) :
    l1FilterWidth dx dy * l1FilterWidth dx dy ≤ 2 * euclidFilterWidthSq dx dy := by
  unfold euclidFilterWidthSq l1FilterWidth
  generalize dx.natAbs = a
  generalize dy.natAbs = b
  have hsq : (a + b) * (a + b) = a * a + a * b + (b * a + b * b) := by
    simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
  have hba : b * a = a * b := Nat.mul_comm b a
  have hdiff : 2 * (a * b) ≤ a * a + b * b := by
    by_cases hle : a ≤ b
    · obtain ⟨k, rfl⟩ := Nat.exists_eq_add_of_le hle
      have h1 : (a + k) * (a + k) = a * a + a * k + (k * a + k * k) := by
        simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
      have h2 : a * (a + k) = a * a + a * k := Nat.mul_add a a k
      have h3 : k * a = a * k := Nat.mul_comm k a
      omega
    · have hlt : b ≤ a := by omega
      obtain ⟨k, rfl⟩ := Nat.exists_eq_add_of_le hlt
      have h1 : (b + k) * (b + k) = b * b + b * k + (k * b + k * k) := by
        simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
      have h2 : (b + k) * b = b * b + k * b := Nat.add_mul b k b
      have h3 : k * b = b * k := Nat.mul_comm k b
      omega
  omega

/-- `RayTracingComputeBvh.wgsl:160-165`:
    BUGGY `safe_dir` replaces ANY `|d| < eps` (including negative `-1`) with `+eps` (flipping ray sign!).
    FIXED `safe_dir` preserves the sign of `d`: negative tiny `d` maps to `-eps`, non-negative to `+eps`! -/
def rtSafeDirBuggy (d eps : Int) : Int :=
  if -eps < d ∧ d < eps then eps else d

def rtSafeDirFixed (d eps : Int) : Int :=
  if -eps < d ∧ d < eps then (if d < 0 then -eps else eps) else d

/-- **BUG WITNESS (`RayTracingComputeBvh.wgsl:160-164`)**:
    For tiny negative direction `d = -1` (with `eps = 10`), buggy `safe_dir` flips sign to `+10 > 0`! -/
theorem rt_safe_dir_buggy_flips_negative_sign :
    rtSafeDirBuggy (-1) 10 > 0 := by decide

/-- **FIXED GUARANTEE**: Fixed `safe_dir` is ALWAYS non-zero AND strictly preserves sign for all `d ≠ 0`! -/
theorem rt_safe_dir_fixed_nonzero_and_sign_preserving (d eps : Int) (heps : eps > 0) :
    rtSafeDirFixed d eps ≠ 0 ∧
    (d < 0 → rtSafeDirFixed d eps < 0) ∧
    (d ≥ 0 → rtSafeDirFixed d eps > 0) := by
  unfold rtSafeDirFixed
  split
  · split <;> omega
  · omega

/-- Ray-AABB slab intersection interval monotonicity: intersecting two slab intervals
    `[tmin1, tmax1] ∩ [tmin2, tmax2]` yields `[max tmin1 tmin2, min tmax1 tmax2]`,
    which is non-empty iff `max tmin1 tmin2 ≤ min tmax1 tmax2` (implies `tmin1 ≤ tmax1` and `tmin2 ≤ tmax2`). -/
def slabIntersect (a0 a1 b0 b1 : Int) : Int × Int := (max a0 b0, min a1 b1)

theorem slab_intersect_sound (a0 a1 b0 b1 : Int) :
    let (lo, hi) := slabIntersect a0 a1 b0 b1
    (lo ≤ hi) → (a0 ≤ a1 ∧ b0 ≤ b1 ∧ lo ≥ a0 ∧ lo ≥ b0 ∧ hi ≤ a1 ∧ hi ≤ b1) := by
  unfold slabIntersect; simp only; omega

/-- `RayTracingComputeBvh.wgsl:206-212`: pushing 2 children onto a 32-entry stack requires `sp + 2 ≤ 32`,
    i.e. `sp ≤ 30` (checking `sp < 31` rather than `sp < 32` prevents dropping the second child!). -/
def BVH_STACK_CAP : Nat := 32

theorem bvh_push2_requires_sp_le_30 (sp : Nat) (h : sp < 31) :
    sp < BVH_STACK_CAP ∧ sp + 1 < BVH_STACK_CAP := by
  unfold BVH_STACK_CAP; omega

/-- `GlyphRasterizer.wgsl`: `min(255, round(covered * 255 / 64))` where `covered ∈ [0, 64]`. -/
def glyph8x8Quantize (covered : Nat) : Nat :=
  min 255 ((covered * 255 + 32) / 64)

theorem glyph8x8_quantize_endpoints :
    glyph8x8Quantize 0 = 0 ∧ glyph8x8Quantize 64 = 255 := by decide

theorem glyph8x8_quantize_monotone (c1 c2 : Nat) (h : c1 ≤ c2) :
    glyph8x8Quantize c1 ≤ glyph8x8Quantize c2 := by
  unfold glyph8x8Quantize; omega

theorem glyph8x8_quantize_le_255 (c : Nat) : glyph8x8Quantize c ≤ 255 := by
  unfold glyph8x8Quantize; omega

def BINARY_GLYPH_MAX_EVENTS : Nat := 512

def BINARY_GLYPH_WG_SIZE : Nat := 256

/-- Each thread in `@workgroup_size(256)` loads 2 slots `lid` and `lid + 256` covering `[0, 512)`. -/
theorem binary_glyph_dual_load_covers_512 (lid : Nat) (h : lid < BINARY_GLYPH_WG_SIZE) :
    lid < BINARY_GLYPH_MAX_EVENTS ∧ lid + BINARY_GLYPH_WG_SIZE < BINARY_GLYPH_MAX_EVENTS := by
  unfold BINARY_GLYPH_MAX_EVENTS BINARY_GLYPH_WG_SIZE at *; omega

/-- Hillis-Steele inclusive prefix sum over 512 elements completes in `log2(512) = 9` steps (`2^9 = 512`). -/
theorem binary_glyph_hillis_steele_9_steps : (2 : Nat) ^ 9 = BINARY_GLYPH_MAX_EVENTS := by decide

/-- Exact byte-quantized per-channel blend (`GlyphRgbComposite.wgsl`):
    `floor((fg * amt + dst * (255 - amt) + 127) / 255)` for `fg, dst, amt ∈ [0, 255]`. -/
def rgbSubpixelBlend (fg dst amt : Nat) : Nat :=
  (fg * amt + dst * (255 - amt) + 127) / 255

theorem rgb_subpixel_blend_endpoints (fg dst : Nat) :
    rgbSubpixelBlend fg dst 0 = dst ∧ rgbSubpixelBlend fg dst 255 = fg := by
  unfold rgbSubpixelBlend; omega

theorem rgb_subpixel_blend_bounded (fg dst amt : Nat)
    (hf : fg ≤ 255) (hd : dst ≤ 255) (ha : amt ≤ 255) :
    rgbSubpixelBlend fg dst amt ≤ 255 := by
  unfold rgbSubpixelBlend
  have h1 : fg * amt ≤ 255 * amt := Nat.mul_le_mul_right amt hf
  have h2 : dst * (255 - amt) ≤ 255 * (255 - amt) := Nat.mul_le_mul_right (255 - amt) hd
  have h3 : 255 * amt + 255 * (255 - amt) = 255 * 255 := by
    rw [← Nat.mul_add]
    have : amt + (255 - amt) = 255 := by omega
    rw [this]
  omega

theorem rgb_subpixel_blend_const_preserved (c amt : Nat) (ha : amt ≤ 255) :
    rgbSubpixelBlend c c amt = c := by
  unfold rgbSubpixelBlend
  have h : c * amt + c * (255 - amt) = c * 255 := by
    rw [← Nat.mul_add]
    have : amt + (255 - amt) = 255 := by omega
    rw [this]
  omega

/-- **Glyph Cubic Row Winding Depends Only On The Ends (`GlyphRasterizer.wgsl`, cubic branch of
    `accumulate_winding_row`, and the C#, C++ and Rust CPU rasterizers)**:
    A cubic is split at its two turning parameters into at most three parts; a part adds `+1` when it
    starts below the sample row and ends above it, `-1` for the reverse and nothing otherwise.
    `below0 .. below3` are the sides of the four part ends. The sum equals the crossing of the line
    between the two ends of the curve, whatever rounding gave the inner ends, so the crossings of a
    closed glyph contour cancel in every sample row. -/
def glyphCubicPartCrossing (startBelow endBelow : Bool) : Int :=
  if startBelow = endBelow then 0 else if startBelow then 1 else -1

theorem glyph_cubic_row_winding_depends_only_on_ends (below0 below1 below2 below3 : Bool) :
    glyphCubicPartCrossing below0 below1 + glyphCubicPartCrossing below1 below2 +
      glyphCubicPartCrossing below2 below3 = glyphCubicPartCrossing below0 below3 := by
  cases below0 <;> cases below1 <;> cases below2 <;> cases below3 <;> decide

end ProGpuLean.Src.ProGPUBackend.ShadersPart02
