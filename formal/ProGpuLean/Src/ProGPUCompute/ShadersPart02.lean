import ProGpuLean.Core.Models.BlendAndColor
import ProGpuLean.Core.Models.EffectsAndFilters

/-!
  # ProGpuLean.Src.ProGPUCompute.ShadersPart02
-/

namespace ProGpuLean.Src.ProGPUCompute.ShadersPart02
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Core.Models.EffectsAndFilters

/-- Componentwise dilate (max) on two premultiplied pixels. -/
def morphDilate (a b : PremulPixel) : PremulPixel :=
  ⟨max a.c b.c, max a.a b.a⟩

/-- Componentwise erode (min) on two premultiplied pixels. -/
def morphErode (a b : PremulPixel) : PremulPixel :=
  ⟨min a.c b.c, min a.a b.a⟩

/-- **Morphology Dilate Preserves Premultiplied Invariant (`c ≤ a ≤ 255`)**. -/
theorem morph_dilate_valid (a b : PremulPixel) (ha : a.Valid) (hb : b.Valid) :
    (morphDilate a b).Valid := by
  rcases ha with ⟨hac, haa⟩; rcases hb with ⟨hbc, hba⟩
  simp only [PremulPixel.Valid, morphDilate]; omega

/-- **Morphology Erode Preserves Premultiplied Invariant (`c ≤ a ≤ 255`)**. -/
theorem morph_erode_valid (a b : PremulPixel) (ha : a.Valid) (hb : b.Valid) :
    (morphErode a b).Valid := by
  rcases ha with ⟨hac, haa⟩; rcases hb with ⟨hbc, hba⟩
  simp only [PremulPixel.Valid, morphErode]; omega

/-- **Morphology Lattice Sandwich (`erode ≤ center ≤ dilate`)**. -/
theorem morph_erode_le_self_le_dilate (center neighbor : PremulPixel) :
    (morphErode center neighbor).c ≤ center.c ∧
    center.c ≤ (morphDilate center neighbor).c ∧
    (morphErode center neighbor).a ≤ center.a ∧
    center.a ≤ (morphDilate center neighbor).a := by
  simp only [morphErode, morphDilate]; omega

/-- **Morphology Idempotence** on constant fields. -/
theorem morph_idempotent (p : PremulPixel) :
    morphDilate p p = p ∧ morphErode p p = p := by
  cases p; simp [morphDilate, morphErode]

/-- `ColorTable.wgsl` computes `channelOffset + clamp(v, 0, 255)` for `channel ∈ {0,1,2,3}`. -/
def colorTableIndex (channel val : Nat) : Nat :=
  channel * 256 + min val 255

theorem color_table_index_in_bounds (channel val : Nat) (hc : channel < 4) :
    colorTableIndex channel val < 1024 := by
  unfold colorTableIndex; omega

/-- Distinct color channels map to disjoint slices of the 1024-entry LUT. -/
theorem color_table_index_channels_disjoint (c1 c2 v1 v2 : Nat)
    (hne : c1 ≠ c2) :
    colorTableIndex c1 v1 ≠ colorTableIndex c2 v2 := by
  unfold colorTableIndex; omega

/-- `OverdrawColorFilter.wgsl`: `count = 0` → transparent (`none`), `count ≥ 1` → `some (min (count - 1) 5)`. -/
def overdrawBucket (count : Nat) : Option Nat :=
  if count = 0 then none else some (min (count - 1) 5)

theorem overdraw_bucket_in_palette (count idx : Nat) (h : overdrawBucket count = some idx) :
    idx < 6 := by
  unfold overdrawBucket at h
  split at h
  · contradiction
  · injection h with hEq; omega

theorem overdraw_bucket_saturates_at_6 (count : Nat) (h : count ≥ 6) :
    overdrawBucket count = some 5 := by
  unfold overdrawBucket
  have h0 : count ≠ 0 := by omega
  simp [h0]; omega

def tileAddress (mode : Nat) (coord : Int) (size : Nat) : Option Nat :=
  if size = 0 then none
  else
    let s : Int := size
    match mode with
    | 0 => -- Clamp
      if coord < 0 then some 0
      else if coord ≥ s then some (size - 1)
      else some coord.toNat
    | 1 => -- Repeat
      some (positiveMod coord s).toNat
    | 2 => -- Mirror (`period = 2 * size`)
      let m := positiveMod coord (2 * s)
      if m < s then some m.toNat
      else some (2 * s - 1 - m).toNat
    | _ => -- Decal
      if coord < 0 ∨ coord ≥ s then none
      else some coord.toNat

/-- **Every `MatrixConvolution` Tile Mode Only Returns Valid In-Bounds Indices (`< size`)**! -/
theorem tile_address_in_bounds (mode : Nat) (coord : Int) (size idx : Nat)
    (h : tileAddress mode coord size = some idx) : idx < size := by
  unfold tileAddress at h
  split at h
  · contradiction
  · rename_i hne
    have hpos : size > 0 := Nat.pos_of_ne_zero hne
    match mode with
    | 0 =>
      simp only at h
      split at h
      · injection h with hEq; omega
      · split at h
        · injection h with hEq; omega
        · injection h with hEq; omega
    | 1 =>
      simp only at h
      injection h with hEq
      have hb := positive_mod_bounds coord size hpos
      omega
    | 2 =>
      simp only at h
      have h2pos : 2 * size > 0 := by omega
      have hb := positive_mod_bounds coord (2 * size) h2pos
      have hcast : (2 * (size : Int)) = ((2 * size : Nat) : Int) := by omega
      rw [hcast] at h
      split at h
      · injection h with hEq; omega
      · injection h with hEq; omega
    | mode + 3 =>
      simp only at h
      split at h
      · contradiction
      · injection h with hEq; omega

/-- Displacement map offset in half-pixel scaled units: `2 * ch - 255` (neutral at `127.5` / `ch2 = 255`). -/
def dispOffset (ch2x scale : Int) : Int := (ch2x - 255) * scale

theorem disp_offset_neutral (scale : Int) : dispOffset 255 scale = 0 := by
  unfold dispOffset; simp

/-- `DropShadow.wgsl` box loop tap count for signed `(rx, ry)`:
    BUGGY version executes `0` taps if `rx < 0 ∨ ry < 0` → division by `count = 0` (`NaN`)!
    FIXED version clamps `rx' = max rx 0`, `ry' = max ry 0`, guaranteeing `count ≥ 1`. -/
def dropShadowCountBuggy (rx ry : Int) : Nat :=
  if rx < 0 ∨ ry < 0 then 0 else ((2 * rx + 1) * (2 * ry + 1)).toNat

def dropShadowCountFixed (rx ry : Int) : Nat :=
  let rx' := max rx 0
  let ry' := max ry 0
  ((2 * rx' + 1) * (2 * ry' + 1)).toNat

theorem drop_shadow_buggy_div_zero_on_negative_radius :
    dropShadowCountBuggy (-1) 0 = 0 := by decide

theorem drop_shadow_fixed_always_positive (rx ry : Int) :
    dropShadowCountFixed rx ry ≥ 1 := by
  simp only [dropShadowCountFixed]
  have hx : (1 : Int) ≤ 2 * max rx 0 + 1 := by omega
  have hy : (1 : Int) ≤ 2 * max ry 0 + 1 := by omega
  have hmul : (1 : Int) * 1 ≤ (2 * max rx 0 + 1) * (2 * max ry 0 + 1) :=
    Int.mul_le_mul hx hy (by omega) (by omega)
  omega

/-- Models WGSL `pow(base, exp)` UB check: undefined when `base < 0 ∨ (base = 0 ∧ exp ≤ 0)`. -/
def powWellDefined (base exp : Int) : Bool :=
  base > 0 || (base == 0 && exp > 0)

/-- `ImageLighting.wgsl:49-52` buggy eager `select` always evaluates `pow(max(cone, 0), max(exp, 0))`! -/
def imageLightingSpotBuggySafe (coneCos spotExp : Int) : Bool :=
  powWellDefined (max coneCos 0) (max spotExp 0)

/-- Fixed branched version only invokes `pow` when `coneCos > 0` (guaranteed strictly positive base!). -/
def imageLightingSpotFixedSafe (coneCos spotExp : Int) : Bool :=
  if coneCos > 0 then powWellDefined coneCos (max spotExp 0) else true

/-- **Bug Witness**: outside spotlight cone (`coneCos ≤ 0`) with `spotExp = 0`, eager `select` triggers `pow(0, 0)` UB! -/
theorem image_lighting_buggy_pow_zero_zero :
    imageLightingSpotBuggySafe (-1) 0 = false := by decide

/-- `src/ProGPU.Compute/Shaders/FrameOverdrawAccumulate.wgsl` (L1-L115):
    `@workgroup_size(16, 16, 1)` launches 256 threads/group, ceil-dispatch covers any
    `(w, h)` viewport, saturating accumulation stays in `[0, 255]`, and every covered
    pixel maps strictly into `overdrawBucket`'s 6-tier palette `< 6`. -/
theorem frame_overdraw_accumulate_workgroup_and_saturation_sound (w h acc weight : Nat) :
    16 * 16 * 1 = 256 ∧
    w ≤ ((w + 15) / 16) * 16 ∧
    h ≤ ((h + 15) / 16) * 16 ∧
    min (acc + weight) 255 ≤ 255 ∧
    (weight ≥ 1 → ∃ idx, overdrawBucket (min (acc + weight) 255) = some idx ∧ idx < 6) := by
  refine ⟨rfl, by omega, by omega, by omega, ?_⟩
  intro hw
  refine ⟨min (min (acc + weight) 255 - 1) 5, ?_, by omega⟩
  unfold overdrawBucket
  have hne : min (acc + weight) 255 ≠ 0 := by omega
  simp [hne]

end ProGpuLean.Src.ProGPUCompute.ShadersPart02
