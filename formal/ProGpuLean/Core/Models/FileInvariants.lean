/-!
  # ProGpuLean Core Mathematical Invariant Primitives (`FileInvariants`)

  Reusable, zero-axiom constructive Lean 4.14.0 core models and theorems backing
  per-file formal proofs across ProGPU's Rust, C++, C#, WGSL, GLSL, and JS/TS
  production modules:
  - Power-of-two / arbitrary alignment & GPU workgroup dispatch coverage
  - Natural and integer interval clamping (bounds, idempotence, monotonicity)
  - Overflow-free geometric buffer capacity growth & slice containment
  - ABI struct layout byte-sum & alignment checks
  - Pairwise-distinct finite discriminants & pairwise-disjoint bitflag masks
  - Resource lifecycle fail-closed disposal, generation monotonicity, property slots
  - Premultiplied 8-bit color channel bounds & non-negative rect extents
-/

namespace ProGpuLean.Core.Models.FileInvariants

/-- Round `n` up to the next multiple of `a` (identity when `a = 0`). -/
def alignUp (n a : Nat) : Nat :=
  if a = 0 then n else ((n + a - 1) / a) * a

/-- Ceiling division `ceil(n / d)` (0 when `d = 0`). -/
def divCeil (n d : Nat) : Nat :=
  if d = 0 then 0 else (n + d - 1) / d

theorem align_up_ge {n a : Nat} (ha : 0 < a) : n ≤ alignUp n a := by
  unfold alignUp
  have hne : a ≠ 0 := Nat.ne_of_gt ha
  simp only [hne, ite_false]
  have hdm := Nat.div_add_mod (n + a - 1) a
  have hml := Nat.mod_lt (n + a - 1) ha
  have hmul : a * ((n + a - 1) / a) = ((n + a - 1) / a) * a := Nat.mul_comm _ _
  omega

theorem align_up_dvd {n a : Nat} (ha : 0 < a) : alignUp n a % a = 0 := by
  unfold alignUp
  have hne : a ≠ 0 := Nat.ne_of_gt ha
  simp [hne]

theorem align_up_idempotent {n a : Nat} (ha : 0 < a) :
    alignUp (alignUp n a) a = alignUp n a := by
  unfold alignUp
  have hne : a ≠ 0 := Nat.ne_of_gt ha
  simp only [hne, ite_false]
  generalize (n + a - 1) / a = q
  have hsub : q * a + a - 1 = a * q + (a - 1) := by
    rw [Nat.mul_comm q a]; omega
  rw [hsub, Nat.mul_add_div ha]
  have hlt : (a - 1) / a = 0 := Nat.div_eq_of_lt (by omega)
  rw [hlt, Nat.add_zero]

theorem div_ceil_mul_ge {n d : Nat} (hd : 0 < d) : n ≤ divCeil n d * d := by
  unfold divCeil
  have hne : d ≠ 0 := Nat.ne_of_gt hd
  simp only [hne, ite_false]
  have hdm := Nat.div_add_mod (n + d - 1) d
  have hml := Nat.mod_lt (n + d - 1) hd
  have hmul : d * ((n + d - 1) / d) = ((n + d - 1) / d) * d := Nat.mul_comm _ _
  omega

theorem workgroup_dispatch_covers {wx wy wz w h : Nat}
    (hx : 0 < wx) (hy : 0 < wy) (hz : 0 < wz) :
    0 < wx * wy * wz ∧ w ≤ divCeil w wx * wx ∧ h ≤ divCeil h wy * wy :=
  ⟨Nat.mul_pos (Nat.mul_pos hx hy) hz, div_ceil_mul_ge hx, div_ceil_mul_ge hy⟩

/-- Clamp a natural number into `[lo, hi]`. -/
def clampNat (lo hi x : Nat) : Nat :=
  if x < lo then lo else if hi < x then hi else x

theorem clamp_nat_bounds {lo hi x : Nat} (h : lo ≤ hi) :
    lo ≤ clampNat lo hi x ∧ clampNat lo hi x ≤ hi := by
  unfold clampNat
  by_cases h1 : x < lo
  · simp only [h1, ite_true]; omega
  · by_cases h2 : hi < x
    · simp only [h1, h2, ite_false, ite_true]; omega
    · simp only [h1, h2, ite_false]; omega

theorem clamp_nat_idempotent {lo hi x : Nat} (h : lo ≤ hi) :
    clampNat lo hi (clampNat lo hi x) = clampNat lo hi x := by
  unfold clampNat
  by_cases h1 : x < lo
  · simp only [h1, ite_true]
    have hnl : ¬ lo < lo := by omega
    have hnh : ¬ hi < lo := by omega
    simp only [hnl, hnh, ite_false]
  · by_cases h2 : hi < x
    · simp only [h1, h2, ite_false, ite_true]
      have hnl : ¬ hi < lo := by omega
      have hnh : ¬ hi < hi := by omega
      simp only [hnl, hnh, ite_false]
    · simp only [h1, h2, ite_false]

theorem clamp_nat_mono {lo hi x y : Nat} (h : lo ≤ hi) (hxy : x ≤ y) :
    clampNat lo hi x ≤ clampNat lo hi y := by
  unfold clampNat
  by_cases hx1 : x < lo <;> by_cases hx2 : hi < x <;>
    by_cases hy1 : y < lo <;> by_cases hy2 : hi < y <;>
    simp only [hx1, hx2, hy1, hy2, ite_true, ite_false] <;> omega

/-- Clamp a signed integer into `[lo, hi]`. -/
def clampInt (lo hi x : Int) : Int :=
  if x < lo then lo else if hi < x then hi else x

theorem clamp_int_bounds {lo hi x : Int} (h : lo ≤ hi) :
    lo ≤ clampInt lo hi x ∧ clampInt lo hi x ≤ hi := by
  unfold clampInt
  by_cases h1 : x < lo
  · simp only [h1, ite_true]; omega
  · by_cases h2 : hi < x
    · simp only [h1, h2, ite_false, ite_true]; omega
    · simp only [h1, h2, ite_false]; omega

theorem clamp_int_idempotent {lo hi x : Int} (h : lo ≤ hi) :
    clampInt lo hi (clampInt lo hi x) = clampInt lo hi x := by
  unfold clampInt
  by_cases h1 : x < lo
  · simp only [h1, ite_true]
    have hnl : ¬ lo < lo := by omega
    have hnh : ¬ hi < lo := by omega
    simp only [hnl, hnh, ite_false]
  · by_cases h2 : hi < x
    · simp only [h1, h2, ite_false, ite_true]
      have hnl : ¬ hi < lo := by omega
      have hnh : ¬ hi < hi := by omega
      simp only [hnl, hnh, ite_false]
    · simp only [h1, h2, ite_false]

theorem clamp_int_mono {lo hi x y : Int} (h : lo ≤ hi) (hxy : x ≤ y) :
    clampInt lo hi x ≤ clampInt lo hi y := by
  unfold clampInt
  by_cases hx1 : x < lo <;> by_cases hx2 : hi < x <;>
    by_cases hy1 : y < lo <;> by_cases hy2 : hi < y <;>
    simp only [hx1, hx2, hy1, hy2, ite_true, ite_false] <;> omega

/-- Capped geometric buffer capacity growth. -/
def growCap (cur req maxCap : Nat) : Nat :=
  min maxCap (max req (cur * 2))

theorem grow_cap_bounds {cur req maxCap : Nat} (hreq : req ≤ maxCap) :
    req ≤ growCap cur req maxCap ∧ growCap cur req maxCap ≤ maxCap := by
  unfold growCap; omega

/-- Slice containment predicate. -/
def sliceSafe (offset len total : Nat) : Prop :=
  offset + len ≤ total

theorem subslice_safe {off len total subOff subLen : Nat}
    (h1 : sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    sliceSafe (off + subOff) subLen total := by
  unfold sliceSafe at *; omega

/-- ABI struct byte-size sum. -/
def structBytes (fields : List Nat) : Nat :=
  fields.foldl (· + ·) 0

/-- Decidable pairwise distinctness for natural-number discriminants/IDs. -/
def allDistinctNat : List Nat → Bool
  | [] => true
  | x :: xs => !(xs.any (· == x)) && allDistinctNat xs

/-- Decidable pairwise distinctness for signed discriminants. -/
def allDistinctInt : List Int → Bool
  | [] => true
  | x :: xs => !(xs.any (· == x)) && allDistinctInt xs

/-- Decidable pairwise disjointness for bitflag masks (`m_i &&& m_j = 0`). -/
def pairwiseDisjointMasks : List Nat → Bool
  | [] => true
  | x :: xs => xs.all (fun y => (x &&& y) == 0) && pairwiseDisjointMasks xs

/-- Monotone resource lifecycle (open -> closed latch with strictly increasing generation). -/
structure LifecycleState where
  isOpen     : Bool
  generation : Nat
  deriving DecidableEq

def closeLifecycle (s : LifecycleState) : LifecycleState :=
  { isOpen := false, generation := s.generation + 1 }

theorem close_lifecycle_laws (s : LifecycleState) :
    (closeLifecycle s).isOpen = false ∧
    s.generation < (closeLifecycle s).generation ∧
    (closeLifecycle (closeLifecycle s)).isOpen = false := by
  simp [closeLifecycle]

/-- Property / state slot with default fallback and local override. -/
structure PropSlot (α : Type) where
  defaultVal : α
  localVal   : Option α

def PropSlot.effective {α : Type} (s : PropSlot α) : α :=
  s.localVal.getD s.defaultVal

def PropSlot.setLocal {α : Type} (s : PropSlot α) (v : α) : PropSlot α :=
  { s with localVal := some v }

def PropSlot.clearLocal {α : Type} (s : PropSlot α) : PropSlot α :=
  { s with localVal := none }

theorem prop_slot_laws {α : Type} (s : PropSlot α) (v : α) :
    (s.setLocal v).effective = v ∧
    (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal := by
  simp [PropSlot.effective, PropSlot.setLocal, PropSlot.clearLocal]

/-- 8-bit premultiplied channel `floor(c * a / 255)`. -/
def premul8 (c a : Nat) : Nat :=
  (c * a) / 255

theorem premul8_bounds {c a : Nat} (hc : c ≤ 255) (ha : a ≤ 255) :
    premul8 c a ≤ a ∧ premul8 c a ≤ c ∧ premul8 c a ≤ 255 := by
  unfold premul8
  have h1 : c * a ≤ 255 * a := Nat.mul_le_mul_right a hc
  have h2 : c * a ≤ c * 255 := Nat.mul_le_mul_left c ha
  have h3 : c * a ≤ 255 * 255 := Nat.le_trans h1 (Nat.mul_le_mul_left 255 ha)
  omega

/-- Non-negative rectangle extent clamping. -/
def rectDim (v : Int) : Int :=
  if v < 0 then 0 else v

theorem rect_dim_laws (v : Int) :
    0 ≤ rectDim v ∧ rectDim (rectDim v) = rectDim v := by
  unfold rectDim
  by_cases h : v < 0
  · simp [h]
  · simp [h]; omega

end ProGpuLean.Core.Models.FileInvariants
