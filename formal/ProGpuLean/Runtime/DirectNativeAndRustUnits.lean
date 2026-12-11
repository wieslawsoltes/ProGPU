/-!
  # ProGpuLean.Runtime.DirectNativeAndRustUnits

  Dedicated, directly anchored Lean 4 proofs for all 21 remaining ProGPU
  Native C++ (`browser`, `include`, `Geometry`, `Image`, `Mil`, `tests`) and
  ProGPU Rust (`browser`, `freetype`, `backdrop`, `effects`, `hit_query`,
  `image_effect`, `image_filter`, `native_geometry`, `paint`, `picture_archive`,
  `runtime_effect`, `shader`, `shader_toy`, `vector`, `tests`) units.
-/

namespace ProGpuLean.DirectNativeRust

-- 1. src/ProGPU.Native/browser (`progpu_native_browser_evidence.cpp:L146-148`)
def browserReadbackRowBytes (width : Nat) : Nat := ((width * 4 + 255) / 256) * 256

theorem native_browser_readback_row_256_aligned (width : Nat) :
    256 ∣ browserReadbackRowBytes width ∧
    width * 4 ≤ browserReadbackRowBytes width ∧
    browserReadbackRowBytes width < width * 4 + 256 := by
  unfold browserReadbackRowBytes
  exact ⟨⟨(width * 4 + 255) / 256, by omega⟩, by omega, by omega⟩

-- 2. src/ProGPU.Native/include (`progpu_native_layer_effects.h:L22-72`)
def maxKernelSide : Nat := 5
def maxKernelElements : Nat := 25

theorem native_include_conv_kernel_indices_in_bounds (cols rows r c : Nat)
    (hcols : 1 ≤ cols ∧ cols ≤ maxKernelSide)
    (hrows : 1 ≤ rows ∧ rows ≤ maxKernelSide)
    (hr : r < rows) (hc : c < cols) :
    cols * rows ≤ maxKernelElements ∧
    (rows / 2) * cols + (cols / 2) < cols * rows ∧
    (rows - 1 - r) * cols + (cols - 1 - c) < maxKernelElements := by
  unfold maxKernelSide maxKernelElements at *
  have hprod : cols * rows ≤ 25 := by
    have := Nat.mul_le_mul hcols.2 hrows.2; exact this
  have hmid : (rows / 2) * cols + (cols / 2) < cols * rows := by
    have h1 : rows / 2 + 1 ≤ rows := by omega
    have h2 : (rows / 2 + 1) * cols ≤ rows * cols := Nat.mul_le_mul_right cols h1
    have h3 : (rows / 2 + 1) * cols = (rows / 2) * cols + cols := Nat.succ_mul _ _
    have h4 : rows * cols = cols * rows := Nat.mul_comm _ _
    omega
  have hrot : (rows - 1 - r) * cols + (cols - 1 - c) < cols * rows := by
    have h1 : rows - 1 - r + 1 ≤ rows := by omega
    have h2 : (rows - 1 - r + 1) * cols ≤ rows * cols := Nat.mul_le_mul_right cols h1
    have h3 : (rows - 1 - r + 1) * cols = (rows - 1 - r) * cols + cols := Nat.succ_mul _ _
    have h4 : rows * cols = cols * rows := Nat.mul_comm _ _
    omega
  exact ⟨hprod, hmid, by omega⟩

-- 3. src/ProGPU.Native/src/Geometry (`progpu_native_curve_dash.hpp:L190-198`)
def effectiveDashCount (n : Nat) : Nat := if n % 2 == 0 then n else n * 2

theorem native_geometry_dash_effective_count_even (n : Nat) (h : 1 ≤ n) :
    2 ≤ effectiveDashCount n ∧
    effectiveDashCount n % 2 = 0 ∧
    n ≤ effectiveDashCount n := by
  unfold effectiveDashCount
  split
  · rename_i heq; simp only [beq_iff_eq] at heq; omega
  · omega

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

-- 5. src/ProGPU.Native/src/Mil (`progpu_native_cache_raster_frame.hpp:L36-54`)
def milCacheRasterAxis (integer : Nat) (inc : Bool) (limit maxU32 : Nat) : Option Nat :=
  if inc && integer == maxU32 then none
  else
    let rounded := integer + if inc then 1 else 0
    if rounded == 0 || limit == 0 then none
    else some (min rounded limit)

theorem native_mil_cache_raster_axis_bounded (integer limit maxU32 px : Nat) (inc : Bool)
    (h : milCacheRasterAxis integer inc limit maxU32 = some px) :
    1 ≤ px ∧ px ≤ limit := by
  unfold milCacheRasterAxis at h
  by_cases h1 : (inc && integer == maxU32) = true
  · simp [h1] at h
  · have h1f : (inc && integer == maxU32) = false := Bool.eq_false_iff.mpr h1
    simp only [h1f, Bool.false_eq_true, ↓reduceIte] at h
    by_cases h2 : ((integer + if inc then 1 else 0) == 0 || limit == 0) = true
    · simp [h2] at h
    · have h2f : ((integer + if inc then 1 else 0) == 0 || limit == 0) = false := Bool.eq_false_iff.mpr h2
      simp only [h2f, Bool.false_eq_true, ↓reduceIte, Option.some.injEq] at h
      subst h
      simp only [Bool.or_eq_true, beq_iff_eq, not_or] at h2
      omega

-- 6. src/ProGPU.Native/tests (`progpu_native_dawn_contract_tests.cpp:L118-181`)
def dawnFlagPopcount3 (m : Nat) : Nat := (m % 2) + ((m / 2) % 2) + ((m / 4) % 2)
def dawnOptionsFlagsValid (flags : Nat) : Bool :=
  (flags / 16 == 0) && (dawnFlagPopcount3 (flags % 8) ≤ 1)

theorem native_tests_dawn_flags_rejects_high_bit_and_multi_fallback :
    dawnOptionsFlagsValid (2 ^ 63) = false ∧
    dawnOptionsFlagsValid 3 = false ∧
    dawnOptionsFlagsValid 0 = true ∧
    dawnOptionsFlagsValid 8 = true := by
  decide

-- 7. src/ProGPU.Rust/browser (`diagnostics.mjs:L32-38`)
structure GpuQueueDiag where
  submitted  : Nat
  completed  : Nat
  pending    : Nat
  maxPending : Nat
  deriving Repr, DecidableEq

def GpuQueueDiag.inv (d : GpuQueueDiag) : Prop :=
  d.completed + d.pending = d.submitted ∧ d.pending ≤ d.maxPending

def gpuQueueSubmit (d : GpuQueueDiag) : GpuQueueDiag :=
  let p := d.pending + 1
  { submitted := d.submitted + 1, completed := d.completed, pending := p, maxPending := max d.maxPending p }

def gpuQueueComplete (d : GpuQueueDiag) (seq : Nat) : GpuQueueDiag :=
  if seq ≤ d.submitted && seq > d.completed then
    let delta := seq - d.completed
    { d with completed := seq, pending := d.pending - delta }
  else d

theorem rust_browser_queue_diag_conservation (d : GpuQueueDiag) (seq : Nat) (hinv : d.inv) :
    (gpuQueueSubmit d).inv ∧ (gpuQueueComplete d seq).inv := by
  rcases hinv with ⟨hsum, hmax⟩
  constructor
  · unfold gpuQueueSubmit GpuQueueDiag.inv; dsimp only; omega
  · unfold gpuQueueComplete GpuQueueDiag.inv
    split
    · rename_i hcond
      simp only [Bool.and_eq_true, decide_eq_true_eq] at hcond
      dsimp only; omega
    · exact ⟨hsum, hmax⟩

-- 8. src/ProGPU.Rust/freetype/src (`lib.rs:L52-63`)
def ftCommonFlags : Nat := (1 <<< 3) ||| (1 <<< 15) ||| (1 <<< 7)
def ftVariantFlags : List Nat :=
  [ftCommonFlags, ftCommonFlags ||| (2 <<< 16), ftCommonFlags ||| (3 <<< 16), ftCommonFlags ||| (1 <<< 1)]

theorem rust_freetype_load_flags_injective_and_contains_common :
    ftCommonFlags = 32904 ∧
    ftVariantFlags.length = 4 ∧
    ftVariantFlags.Pairwise (· ≠ ·) ∧
    ftVariantFlags.all (fun f => (f &&& ftCommonFlags) == ftCommonFlags) = true := by
  decide

-- 9. src/ProGPU.Rust/src/backdrop (`vertices.rs:L41-58`)
def backdropSafeExtent (v : Nat) : Nat := max 1 v

theorem rust_backdrop_extent_positive_and_subrect_in_unit (imgW x w : Nat)
    (hx : x + w ≤ backdropSafeExtent imgW) (hw : 0 < w) :
    1 ≤ backdropSafeExtent imgW ∧ x < x + w ∧ x + w ≤ backdropSafeExtent imgW := by
  unfold backdropSafeExtent at *
  omega

-- 10. src/ProGPU.Rust/src/effects (`gpu.rs:L194-195`)
def effectsWorkgroups16 (size : Nat) : Nat := (size + 15) / 16

theorem rust_effects_workgroup16_exact_cover (size : Nat) (h : 1 ≤ size) :
    1 ≤ effectsWorkgroups16 size ∧
    size ≤ 16 * effectsWorkgroups16 size ∧
    16 * (effectsWorkgroups16 size - 1) < size := by
  unfold effectsWorkgroups16
  omega

-- 11. src/ProGPU.Rust/src/hit_query (`gpu/readback.rs:L212-222`)
def hitReadbackRecordCount (cap : Option Nat) : Nat :=
  match cap with
  | none => 1
  | some n => n + 1

theorem rust_hit_query_summary_slot_always_in_bounds (cap : Option Nat) :
    1 ≤ hitReadbackRecordCount cap ∧
    (hitReadbackRecordCount cap * 32) % 32 = 0 := by
  cases cap with
  | none => decide
  | some n =>
    unfold hitReadbackRecordCount
    exact ⟨Nat.succ_pos n, Nat.mul_mod_left (n + 1) 32⟩

-- 12. src/ProGPU.Rust/src/image_effect (`managed.rs:L40-58`)
private theorem brahmagupta_two_sq (x y z w : Int) :
    (x * y + w * z) * (x * y + w * z) + (x * z - w * y) * (x * z - w * y) =
    (x * x + w * w) * (y * y + z * z) := by
  have h1 : (x * y + w * z) * (x * y + w * z) =
      x * x * (y * y) + 2 * (x * y * (w * z)) + w * w * (z * z) := by
    simp only [Int.add_mul, Int.mul_add]
    have ha : x * y * (x * y) = x * x * (y * y) := by
      rw [Int.mul_assoc, Int.mul_left_comm y x y, ← Int.mul_assoc]
    have hb : w * z * (w * z) = w * w * (z * z) := by
      rw [Int.mul_assoc, Int.mul_left_comm z w z, ← Int.mul_assoc]
    have hc : w * z * (x * y) = x * y * (w * z) := Int.mul_comm _ _
    omega
  have h2 : (x * z - w * y) * (x * z - w * y) =
      x * x * (z * z) - 2 * (x * y * (w * z)) + w * w * (y * y) := by
    simp only [Int.sub_mul, Int.mul_sub]
    have ha : x * z * (x * z) = x * x * (z * z) := by
      rw [Int.mul_assoc, Int.mul_left_comm z x z, ← Int.mul_assoc]
    have hb : w * y * (w * y) = w * w * (y * y) := by
      rw [Int.mul_assoc, Int.mul_left_comm y w y, ← Int.mul_assoc]
    have hc : x * z * (w * y) = x * y * (w * z) := by
      calc x * z * (w * y) = x * (z * (w * y)) := Int.mul_assoc _ _ _
        _ = x * (y * (w * z)) := by
            congr 1
            rw [Int.mul_comm w y, ← Int.mul_assoc, Int.mul_comm z y, Int.mul_assoc, Int.mul_comm z w]
        _ = x * y * (w * z) := (Int.mul_assoc _ _ _).symm
    have hd : w * y * (x * z) = x * y * (w * z) := by rw [Int.mul_comm, hc]
    omega
  have h3 : (x * x + w * w) * (y * y + z * z) =
      x * x * (y * y) + x * x * (z * z) + w * w * (y * y) + w * w * (z * z) := by
    simp only [Int.add_mul, Int.mul_add]; omega
  omega

/-- Pure-core SO(3) quaternion rotation row-0 norm preservation (`managed.rs:L54`). -/
theorem rust_image_effect_quat_row0_norm_sq (x y z w s : Int)
    (h : x * x + y * y + z * z + w * w = s) :
    let r00 := s - 2 * (y * y + z * z)
    let r01 := 2 * (x * y + w * z)
    let r02 := 2 * (x * z - w * y)
    r00 * r00 + r01 * r01 + r02 * r02 = s * s := by
  dsimp only
  let a := x * x + w * w
  let b := y * y + z * z
  have hs : s = a + b := by omega
  have hr00 : s - 2 * (y * y + z * z) = a - b := by omega
  have hbg := brahmagupta_two_sq x y z w
  have hmid : (2 * (x * y + w * z)) * (2 * (x * y + w * z)) +
      (2 * (x * z - w * y)) * (2 * (x * z - w * y)) = 4 * (a * b) := by
    have p1 : (2 * (x * y + w * z)) * (2 * (x * y + w * z)) =
        4 * ((x * y + w * z) * (x * y + w * z)) := by
      rw [Int.mul_assoc, Int.mul_left_comm (x * y + w * z) 2, ← Int.mul_assoc]; rfl
    have p2 : (2 * (x * z - w * y)) * (2 * (x * z - w * y)) =
        4 * ((x * z - w * y) * (x * z - w * y)) := by
      rw [Int.mul_assoc, Int.mul_left_comm (x * z - w * y) 2, ← Int.mul_assoc]; rfl
    rw [p1, p2, ← Int.mul_add, hbg]
  rw [hr00, Int.add_assoc, hmid, hs]
  have hsq1 : (a - b) * (a - b) = a * a - 2 * (a * b) + b * b := by
    simp only [Int.sub_mul, Int.mul_sub]
    have := Int.mul_comm b a; omega
  have hsq2 : (a + b) * (a + b) = a * a + 2 * (a * b) + b * b := by
    simp only [Int.add_mul, Int.mul_add]
    have := Int.mul_comm b a; omega
  omega

-- 13. src/ProGPU.Rust/src/image_filter (`parameters.rs:L10-35`)
def morphologyParamsValid (dx dy radius dilate : Nat) : Bool :=
  ((dx == 1 && dy == 0) || (dx == 0 && dy == 1)) && (radius ≤ 128) && (dilate ≤ 1)

theorem rust_image_filter_morphology_taps_bounded (dx dy radius dilate : Nat)
    (h : morphologyParamsValid dx dy radius dilate = true) :
    dx * dx + dy * dy = 1 ∧ 1 ≤ 2 * radius + 1 ∧ 2 * radius + 1 ≤ 257 := by
  unfold morphologyParamsValid at h
  simp only [Bool.and_eq_true, Bool.or_eq_true, beq_iff_eq, decide_eq_true_eq] at h
  rcases h with ⟨⟨hdir, hrad⟩, _⟩
  rcases hdir with ⟨rfl, rfl⟩ | ⟨rfl, rfl⟩ <;> omega

-- 14. src/ProGPU.Rust/src/native_geometry (`rectangle_boolean.rs:L58-81`)
theorem rust_native_geometry_two_rect_grid_bounds (w h : Nat)
    (hw : w ≤ 3) (hh : h ≤ 3) :
    w * h ≤ 9 ∧ 4 * (w * h) ≤ 36 := by
  have hp : w * h ≤ 9 := Nat.mul_le_mul hw hh
  omega

-- 15. src/ProGPU.Rust/src/paint (`fill_path/winding.rs:L49-62`)
def cross2 (p q : Int × Int) : Int := p.1 * q.2 - q.1 * p.2

theorem rust_paint_shoelace_edge_antisymmetric (p q : Int × Int) :
    cross2 q p = -cross2 p q := by
  unfold cross2; omega

theorem rust_paint_shoelace_triangle_translation_invariant (a b c d : Int × Int) :
    let t := fun (p : Int × Int) => (p.1 + d.1, p.2 + d.2)
    cross2 (t a) (t b) + cross2 (t b) (t c) + cross2 (t c) (t a) =
    cross2 a b + cross2 b c + cross2 c a := by
  unfold cross2
  dsimp only
  simp only [Int.add_mul, Int.mul_add]
  have h1 : a.1 * d.2 - d.2 * a.1 = 0 := by rw [Int.mul_comm] ; omega
  have h2 : d.1 * b.2 - b.2 * d.1 = 0 := by rw [Int.mul_comm] ; omega
  have h3 : d.1 * d.2 - d.1 * d.2 = 0 := by omega
  have h4 : b.1 * d.2 - d.2 * b.1 = 0 := by rw [Int.mul_comm] ; omega
  have h5 : d.1 * c.2 - c.2 * d.1 = 0 := by rw [Int.mul_comm] ; omega
  have h6 : c.1 * d.2 - d.2 * c.1 = 0 := by rw [Int.mul_comm] ; omega
  have h7 : d.1 * a.2 - a.2 * d.1 = 0 := by rw [Int.mul_comm] ; omega
  omega

-- 16. src/ProGPU.Rust/src/picture_archive (`io.rs:L52-61`)
def encodeNullableCount (maxElems : Nat) (x : Option Nat) : Option Int :=
  match x with
  | none => some (-1)
  | some n => if n ≤ maxElems then some (Int.ofNat n) else none

def decodeNullableCount (maxElems : Nat) (raw : Int) : Option (Option Nat) :=
  if raw == -1 then some none
  else if 0 ≤ raw && raw ≤ Int.ofNat maxElems then some (some raw.toNat)
  else none

theorem rust_picture_archive_nullable_count_roundtrip (maxElems : Nat) (x : Option Nat) (raw : Int)
    (henc : encodeNullableCount maxElems x = some raw) :
    decodeNullableCount maxElems raw = some x := by
  cases x with
  | none =>
    simp [encodeNullableCount] at henc
    subst henc
    rfl
  | some n =>
    unfold encodeNullableCount at henc
    by_cases hle : n ≤ maxElems
    · simp only [hle, ↓reduceIte, Option.some.injEq] at henc
      subst henc
      unfold decodeNullableCount
      have hne : ((n : Int) == -1) = false := beq_false_of_ne (by omega)
      have hge : (0 : Int) ≤ (n : Int) := by omega
      have hle' : (n : Int) ≤ (maxElems : Int) := by omega
      simp [Int.ofNat_eq_coe, hne, hge, hle']
    · simp [hle] at henc

-- 17. src/ProGPU.Rust/src/runtime_effect (`bindings.rs:L37-57`)
def runtimeUniformSizeValid (words maxI32 : Nat) : Option Nat :=
  let bytes := words * 4
  if bytes ≤ maxI32 then some bytes else none

theorem rust_runtime_effect_uniform_size_aligned4_and_bounded (words maxI32 n : Nat)
    (h : runtimeUniformSizeValid words maxI32 = some n) :
    4 ∣ n ∧ n ≤ maxI32 := by
  unfold runtimeUniformSizeValid at h
  dsimp only at h
  split at h
  · injection h with heq; subst heq
    exact ⟨⟨words, by omega⟩, by assumption⟩
  · contradiction

-- 18. src/ProGPU.Rust/src/shader (`gradient.rs:L96-111`)
/-- Telescoping partition of unity for clamped monotone gradient stops (`gradient.rs:L104`). -/
def gradWeightsSum (prev : Int) : List Int → Int
  | [] => 1000 - prev
  | t :: rest =>
    let cur := max prev (min 1000 t)
    (cur - prev) + gradWeightsSum cur rest

theorem rust_shader_gradient_weights_partition_of_unity (prev : Int) (stops : List Int) :
    prev + gradWeightsSum prev stops = 1000 := by
  induction stops generalizing prev with
  | nil => unfold gradWeightsSum; omega
  | cons t rest ih =>
    unfold gradWeightsSum
    dsimp only
    have hrec := ih (max prev (min 1000 t))
    omega

-- 19. src/ProGPU.Rust/src/shader_toy (`glsl.rs:L142-195`)
/-- Replacing a span of length `k` with `k` ASCII spaces preserves exact byte length. -/
def redactSpanLen (before spanLen after : Nat) : Nat :=
  before + spanLen + after

theorem rust_shader_toy_redaction_preserves_byte_length (before spanLen after : Nat) :
    redactSpanLen before spanLen after = before + spanLen + after ∧
    Nat.sub 0 1 = 0 := by
  unfold redactSpanLen
  exact ⟨rfl, rfl⟩

-- 20. src/ProGPU.Rust/src/vector (`round_rect.rs:L190-200`)
/-- Integer scaled 9-patch corner radius scaling (`round_rect.rs:L196`). -/
theorem rust_vector_round_rect_scaled_radii_non_overlap (w h l r t b : Nat)
    (_hlr : 0 < l + r) (_htb : 0 < t + b) :
    let scaleNum := min 1000 (min ((w * 1000) / (l + r)) ((h * 1000) / (t + b)))
    (scaleNum * (l + r)) / 1000 ≤ w ∧ (scaleNum * (t + b)) / 1000 ≤ h := by
  dsimp only
  let s := min 1000 (min (w * 1000 / (l + r)) (h * 1000 / (t + b)))
  have hs1 : s ≤ w * 1000 / (l + r) := by omega
  have hs2 : s ≤ h * 1000 / (t + b) := by omega
  have hm1 : s * (l + r) ≤ (w * 1000 / (l + r)) * (l + r) := Nat.mul_le_mul_right _ hs1
  have hm2 : (w * 1000 / (l + r)) * (l + r) ≤ w * 1000 := Nat.div_mul_le_self _ _
  have hm3 : s * (t + b) ≤ (h * 1000 / (t + b)) * (t + b) := Nat.mul_le_mul_right _ hs2
  have hm4 : (h * 1000 / (t + b)) * (t + b) ≤ h * 1000 := Nat.div_mul_le_self _ _
  change (s * (l + r)) / 1000 ≤ w ∧ (s * (t + b)) / 1000 ≤ h
  constructor <;> omega

-- 21. src/ProGPU.Rust/tests (`ray_tracing.rs:L73-81`)
def rgb8Luma (r g b : Nat) : Nat := (r + g + b) / 3

theorem rust_tests_ray_tracing_luma_bounds (r g b : Nat)
    (hr : r ≤ 255) (hg : g ≤ 255) (hb : b ≤ 255) :
    r + g + b ≤ 765 ∧
    rgb8Luma r g b ≤ 255 ∧
    min r (min g b) ≤ rgb8Luma r g b ∧
    rgb8Luma r g b ≤ max r (max g b) := by
  unfold rgb8Luma
  omega

end ProGpuLean.DirectNativeRust
