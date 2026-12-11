/-!
  # ProGpuLean.Geometry.GeometryPathAndRayTracing

  Formal Lean 4 proofs for ProGPU's path boolean RPN VM, hit-testing BVH page
  layout & DAG acyclicity, ray-tracing SAH-BVH structural & slab soundness,
  Möller–Trumbore barycentric validity, Mesh3D perspective frustum depth,
  WavefrontVectorEngine 16×16 tile grid & dispatch, BvhBuilder curve subdivisions,
  Canvas save/restore & non-perspective clip guard, Direct2D typed scope stack,
  and DXF SAB safe offset bounds.

  Covers:
  - `src/ProGPU.Rust/src/{native_geometry,path,paint,mask,hit_query,mesh3d,ray_tracing,canvas,geometry.rs}`
  - `src/ProGPU.Rust/src/native_scene/direct2d`
  - `src/ProGPU.Native/src/{Geometry,HitTesting,Direct2D}`
  - `src/ProGPU.Compute`, `src/ProGPU.Vector`, `src/ProGPU.Dxf`, `src/ProGPU.Direct2D`
-/

namespace ProGpuLean.Geometry

/-! ## 1. Path Boolean Postfix RPN VM Stack Safety (Rust & C++ Parity) -/

def pathBoolMaxInstructions : Nat := 63
def pathBoolMaxStackDepth : Nat := 16

inductive PathBoolOp
  | leaf
  | empty
  | winding
  | negate
  | binaryOp  -- diff, intersect, union, xor, revdiff, add
  deriving DecidableEq, Repr

def PathBoolOp.usesSigned (op : PathBoolOp) : Bool :=
  match op with | .winding | .negate => true | _ => false

def stepPathBoolDepth (depth : Nat) (op : PathBoolOp) : Option Nat :=
  match op with
  | .leaf | .empty | .winding =>
      if depth < pathBoolMaxStackDepth then some (depth + 1) else none
  | .negate =>
      if depth ≥ 1 then some depth else none
  | .binaryOp =>
      if depth ≥ 2 then some (depth - 1) else none

def validatePathBoolOps (ops : List PathBoolOp) : Bool :=
  if ops.isEmpty || ops.length > pathBoolMaxInstructions then false
  else
    let rec go (d : Nat) : List PathBoolOp → Bool
      | [] => d == 1
      | op :: rest =>
          match stepPathBoolDepth d op with
          | none => false
          | some d' => go d' rest
    go 0 ops

/-- Every single step accepted by `stepPathBoolDepth` stays strictly within `1..=16`. -/
theorem path_bool_step_in_bounds (d d' : Nat) (op : PathBoolOp)
    (hd : d ≤ pathBoolMaxStackDepth)
    (hStep : stepPathBoolDepth d op = some d') :
    1 ≤ d' ∧ d' ≤ pathBoolMaxStackDepth := by
  cases op <;> simp only [stepPathBoolDepth] at hStep <;> split at hStep <;>
    first | contradiction | (injection hStep with hEq; omega)

/-- Bit-packed path boolean descriptor (`PROGRAM | SIGNED | WINDING | index`) is injective for `index ≤ 63`. -/
def packPathBoolFlags (isSigned isWinding : Bool) (idx : Nat) : Nat :=
  0x80000000 + (if isSigned then 0x40000000 else 0) + (if isWinding then 0x20000000 else 0) + idx

theorem path_bool_flag_pack_injective (s1 w1 s2 w2 : Bool) (i1 i2 : Nat)
    (hi1 : i1 ≤ pathBoolMaxInstructions) (hi2 : i2 ≤ pathBoolMaxInstructions)
    (heq : packPathBoolFlags s1 w1 i1 = packPathBoolFlags s2 w2 i2) :
    s1 = s2 ∧ w1 = w2 ∧ i1 = i2 := by
  unfold packPathBoolFlags pathBoolMaxInstructions at *
  cases s1 <;> cases w1 <;> cases s2 <;> cases w2 <;> simp at heq ⊢ <;> omega

/-! ## 2. Hit-Testing 16-Byte Aligned Page Layout & BVH Acyclicity -/

def hitMaxResults : Nat := 256
def align16 (n : Nat) : Nat := ((n + 15) / 16) * 16

theorem align16_multiple_and_ge (n : Nat) :
    n ≤ align16 n ∧ align16 n % 16 = 0 := by
  unfold align16
  omega

/-- Auxiliary hit-test page offsets `(nodesOff, idxOff, segOff, totalAux)` are monotonically ordered and 16B-aligned. -/
def hitPageLayout (prims nodes primIdx segs : Nat) : Nat × Nat × Nat × Nat :=
  let nodesOff := align16 (prims * 112)
  let idxOff := align16 (nodesOff + nodes * 32)
  let segOff := align16 (idxOff + primIdx * 4)
  let totalAux := align16 (segOff + segs * 48)
  (nodesOff, idxOff, segOff, totalAux)

theorem hit_page_layout_non_overlapping (prims nodes primIdx segs : Nat) :
    let (nOff, iOff, sOff, tot) := hitPageLayout prims nodes primIdx segs
    prims * 112 ≤ nOff ∧
    nOff + nodes * 32 ≤ iOff ∧
    iOff + primIdx * 4 ≤ sOff ∧
    sOff + segs * 48 ≤ tot ∧
    nOff % 16 = 0 ∧ iOff % 16 = 0 ∧ sOff % 16 = 0 ∧ tot % 16 = 0 := by
  dsimp only [hitPageLayout]
  have h1 := align16_multiple_and_ge (prims * 112)
  have h2 := align16_multiple_and_ge (align16 (prims * 112) + nodes * 32)
  have h3 := align16_multiple_and_ge (align16 (align16 (prims * 112) + nodes * 32) + primIdx * 4)
  have h4 := align16_multiple_and_ge (align16 (align16 (align16 (prims * 112) + nodes * 32) + primIdx * 4) + segs * 48)
  omega

/-- Forward-index BVH child invariant (`firstChild > parent`) guarantees strict descent and zero cycles. -/
theorem hit_bvh_forward_child_acyclic (parent child : Nat) (hChild : parent < child) :
    child ≠ parent ∧ ¬(child < parent) := by
  omega

/-! ## 3. Ray-Tracing SAH-BVH Depth, Sign-Preserving Slab & Barycentric Soundness -/

def rtBvhMaxDepth : Nat := 28
def rtBvhStackCap : Nat := 32
def rtBvhLeafMax : Nat := 4

/-- Traversal stack capacity `32` strictly accommodates `MAX_DEPTH = 28` plus root/sibling headroom. -/
theorem rt_bvh_stack_accommodates_max_depth : rtBvhMaxDepth + 2 ≤ rtBvhStackCap := by decide

/-- Sign-preserving safe inverse direction (models the Rust CPU BVH fix matching WGSL `RayTracingComputeBvh.wgsl`):
    for `|d| < eps`, replaces with `+big` when `d ≥ 0` and `-big` when `d < 0` so slab ordering never flips sign! -/
def safeInvDirSign (dSignNonNeg : Bool) : Int :=
  if dSignNonNeg then 100000000 else -100000000

/-- For a ray starting at `origin > boxMax` moving negatively (`dSignNonNeg = false`),
    sign-preserving `safeInvDirSign false = -10^8` gives POSITIVE entry time `t_enter = (boxMax - origin) * (-10^8) > 0`,
    whereas dropping the sign (`+10^8`) gave a NEGATIVE slab interval causing a false-negative miss! -/
theorem rt_bvh_negative_tiny_dir_preserves_positive_hit_slab (origin boxMin boxMax : Int)
    (hBox : boxMin < boxMax) (hOrig : boxMax < origin) :
    let inv := safeInvDirSign false
    let tMin := (boxMin - origin) * inv
    let tMax := (boxMax - origin) * inv
    0 < tMax ∧ tMax < tMin := by
  simp only [safeInvDirSign, Bool.false_eq_true, ↓reduceIte]
  rw [Int.sub_mul, Int.sub_mul]
  omega

/-- Möller–Trumbore barycentric coordinate conservation: `u ≥ 0 ∧ v ≥ 0 ∧ u + v ≤ S → w = S - u - v ∈ [0, S]`. -/
theorem rt_barycentric_valid (u v scale : Int) (hu : 0 ≤ u) (hv : 0 ≤ v) (huv : u + v ≤ scale) :
    let w := scale - u - v
    0 ≤ w ∧ w ≤ scale ∧ u + v + w = scale := by
  omega

/-! ## 4. Mesh3D Perspective Frustum Depth `[0, 1]` Monotonicity -/

/-- Rational cross-multiplied perspective NDC depth `z_ndc(z) = far * (z - near) / ((far - near) * z)`.
    Exact endpoints: at `z = near` numerator is `0`, at `z = far` numerator equals denominator! -/
theorem mesh3d_perspective_depth_endpoints (near far : Int) (hn : 0 < near) (hf : near < far) :
    let denomNear := (far - near) * near
    let denomFar  := (far - near) * far
    far * (near - near) = 0 ∧
    far * (far - near) = denomFar ∧
    0 < denomNear ∧ 0 < denomFar := by
  have hfn : 0 < far - near := by omega
  have hfar : 0 < far := by omega
  refine ⟨by simp, Int.mul_comm far (far - near), Int.mul_pos hfn hn, Int.mul_pos hfn hfar⟩

/-- Perspective depth is strictly increasing for `near ≤ z1 < z2 ≤ far`. -/
theorem mesh3d_perspective_depth_strict_mono (near far z1 z2 : Int)
    (hn : 0 < near) (h1 : near ≤ z1) (h12 : z1 < z2) (h2 : z2 ≤ far) :
    far * (z1 - near) * ((far - near) * z2) < far * (z2 - near) * ((far - near) * z1) := by
  have hDiff : far * (z2 - near) * ((far - near) * z1) - far * (z1 - near) * ((far - near) * z2) =
      far * (far - near) * near * (z2 - z1) := by
    have hL : (z2 - near) * z1 - (z1 - near) * z2 = near * (z2 - z1) := by
      rw [Int.sub_mul, Int.sub_mul, Int.mul_comm z2 z1, Int.mul_sub]
      omega
    calc far * (z2 - near) * ((far - near) * z1) - far * (z1 - near) * ((far - near) * z2)
        = (far * (far - near)) * ((z2 - near) * z1) - (far * (far - near)) * ((z1 - near) * z2) := by
            congr 1
            · rw [Int.mul_assoc, Int.mul_left_comm (z2 - near) (far - near) z1, ← Int.mul_assoc]
            · rw [Int.mul_assoc, Int.mul_left_comm (z1 - near) (far - near) z2, ← Int.mul_assoc]
      _ = (far * (far - near)) * ((z2 - near) * z1 - (z1 - near) * z2) := (Int.mul_sub _ _ _).symm
      _ = (far * (far - near)) * (near * (z2 - z1)) := by rw [hL]
      _ = far * (far - near) * near * (z2 - z1) := (Int.mul_assoc (far * (far - near)) near (z2 - z1)).symm
  have hPos : 0 < far * (far - near) * near * (z2 - z1) := by
    have hfn : 0 < far - near := by omega
    have hz : 0 < z2 - z1 := by omega
    have hfar : 0 < far := by omega
    have h1p : 0 < far * (far - near) := Int.mul_pos hfar hfn
    have h2p : 0 < far * (far - near) * near := Int.mul_pos h1p hn
    exact Int.mul_pos h2p hz
  omega

/-! ## 5. WavefrontVectorEngine 16×16 Tile Grid, BvhBuilder & FillRule Encoding -/

def wavefrontGridDim (extent : Nat) : Nat := (extent + 15) / 16
def wavefrontDispatch (items wgSize : Nat) : Nat := (items + wgSize - 1) / wgSize

/-- Wavefront 16×16 tile grid covers every pixel `[0, extent)` with `gridDim * 16 ≥ extent`. -/
theorem wavefront_tile_grid_covers (extent : Nat) :
    extent ≤ wavefrontGridDim extent * 16 ∧ wavefrontGridDim extent * 16 < extent + 16 := by
  unfold wavefrontGridDim
  omega

/-- Workgroup dispatch count covers every item whenever `wgSize > 0`. -/
theorem wavefront_dispatch_covers (items wgSize : Nat) (hWg : wgSize > 0) :
    items ≤ wavefrontDispatch items wgSize * wgSize := by
  unfold wavefrontDispatch
  have h := Nat.div_add_mod (items + wgSize - 1) wgSize
  have hm := Nat.mod_lt (items + wgSize - 1) hWg
  have hmul : wgSize * ((items + wgSize - 1) / wgSize) = ((items + wgSize - 1) / wgSize) * wgSize := Nat.mul_comm _ _
  omega

/-- `GpuPathFillRuleEncoding`: `EvenOdd(0) ↔ 1`, `NonZero(1) ↔ 0` is an exact involution. -/
def encodeFillRule (r : Nat) : Nat := if r == 0 then 1 else 0

theorem vector_fill_rule_encoding_involution (r : Nat) (hr : r ≤ 1) :
    encodeFillRule (encodeFillRule r) = r := by
  have hCases : r = 0 ∨ r = 1 := by omega
  rcases hCases with rfl | rfl <;> decide

/-! ## 6. Canvas Save/Restore Stack, Non-Perspective Clip Guard & Direct2D Scopes -/

/-- Canvas `save_count = savedDepth + 1` is always `≥ 1`, and `restore` at base is a safe no-op. -/
def canvasSaveCount (savedDepth : Nat) : Nat := savedDepth + 1
def canvasRestore (savedDepth : Nat) : Nat := savedDepth - 1
def canvasRestoreToCount (savedDepth target : Nat) : Nat :=
  let clamped := max target 1
  if clamped - 1 < savedDepth then clamped - 1 else savedDepth

theorem canvas_save_restore_roundtrip (d : Nat) :
    canvasRestore (d + 1) = d ∧ canvasSaveCount (canvasRestore 0) = 1 := by
  simp [canvasRestore, canvasSaveCount]

theorem canvas_restore_to_count_never_underflows (d target : Nat) :
    canvasSaveCount (canvasRestoreToCount d target) ≥ 1 ∧
    canvasRestoreToCount d target ≤ d := by
  unfold canvasSaveCount canvasRestoreToCount
  dsimp only
  split <;> omega

/-- Fixed `canvas/clip.rs::axis` predicate requires zero perspective terms (`m6 = 0 ∧ m7 = 0 ∧ m8 = 1`)
    in addition to zero shear (`m1 = 0 ∧ m3 = 0`). -/
def canvasMatrixIsAxisAligned (m1 m3 m6 m7 m8 : Int) : Bool :=
  m1 == 0 && m3 == 0 && m6 == 0 && m7 == 0 && m8 == 1

theorem canvas_axis_clip_rejects_perspective (m1 m3 m6 m7 m8 : Int)
    (hPersp : m6 ≠ 0 ∨ m7 ≠ 0 ∨ m8 ≠ 1) :
    canvasMatrixIsAxisAligned m1 m3 m6 m7 m8 = false := by
  unfold canvasMatrixIsAxisAligned
  rcases hPersp with h | h | h <;> simp [h]

/-- Direct2D typed scope stack (`Clip` vs `Layer`) rejects mismatched pop operations. -/
inductive D2dScope | clip | layer deriving DecidableEq, Repr

def d2dPop (expected : D2dScope) (stack : List D2dScope) : Option (List D2dScope) :=
  match stack with
  | top :: rest => if top == expected then some rest else none
  | [] => none

theorem d2d_scope_rejects_mismatch (rest : List D2dScope) :
    d2dPop .clip (.layer :: rest) = none ∧ d2dPop .layer (.clip :: rest) = none := by
  simp [d2dPop]

/-- DXF SAB checked string advance: `pos + 5 + strLen ≤ total` prevents `int32` wraparound (`AcisSabParser.cs:159`). -/
def sabCheckedAdvance (pos strLen total : Nat) : Option Nat :=
  if strLen ≤ total ∧ pos + 5 ≤ total - strLen then some (pos + 5 + strLen) else none

theorem dxf_sab_checked_advance_in_bounds (pos strLen total next : Nat)
    (h : sabCheckedAdvance pos strLen total = some next) :
    pos + 5 ≤ next ∧ next ≤ total := by
  unfold sabCheckedAdvance at h
  split at h
  · cases h; omega
  · contradiction

end ProGpuLean.Geometry
